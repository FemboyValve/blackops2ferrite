using System.Numerics;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// Type6 has a separate particle-cloud frontend resource, not a sprite quad.
// Ordinary FxElem simulation remains in T6FxRuntime. These immutable packets
// are the FX_DrawElem_Cloud_Main frontend contract consumed by its renderer.
internal static class T6FxCloud
{
    internal readonly record struct Density(int Base, int Amplitude);
    internal readonly record struct Population(ushort Count, ushort Offset, bool Gaussian);
    internal sealed record Packet(uint Material, Frame Pose, float Scale, Vector3 VelocityDirection,
        uint BaseColor, Vector2 Radius, Population Population);

    // elem.u is a union: two signed integers for CLOUD, not billboard floats.
    // Capture before simulation; a render packet never retains a zone pointer.
    internal static Dictionary<(uint Header, int Index), Density> CaptureDensity(XMemory memory, T6FxGraph graph)
    {
        var result = new Dictionary<(uint, int), Density>();
        foreach (var effect in graph.Effects.Values)
        {
            uint first = memory.U32(effect.Header + L.FxEffectDef.field9_0x1c);
            foreach (var element in effect.Elements.Where(e => e.Type == 6))
            {
                uint union = first + (uint)(element.Index * L.FxElemDef.Size + L.FxElemDef.u);
                result.Add((effect.Header, element.Index), new(memory.I32(union), memory.I32(union + 4)));
            }
        }
        return result;
    }

    // Same low ushort bits as the actual client0080e050 integer sequence.
    internal static Population SelectPopulation(Density density, int seed, uint flags)
    {
        int random = T6FxRandom.Bits16(seed + 29);
        int count = unchecked((unchecked((density.Amplitude + 1) * random) >> 16) + density.Base);
        if (count > 1023) count = 1024;
        else if (count < 2) count = 1;
        int offset = unchecked((1025 - count) * random) >> 16;
        return new((ushort)count, (ushort)offset, (flags & 0x400000) != 0);
    }

    // Actual FX_CullElementForDraw_Cloud: signed scale remains valid and
    // flag0x800 selects the first five source frustum planes. No camera mocks.
    internal static bool Culled(uint flags, Vector3 origin, Vector2 radius, float scale,
        ReadOnlySpan<Vector4> frustum, int planeCount)
    {
        int count = (flags & 0x800) != 0 ? 5 : planeCount;
        if (count < 0 || count > frustum.Length)
            throw new InvalidDataException("Cloud draw requires the captured source frustum planes.");
        float maximum = radius.X;
        if (maximum - radius.Y < 0) maximum = radius.Y;
        float threshold = T6FxGeometry.Negative(maximum + scale);
        for (int i = 0; i < count; ++i)
        {
            var plane = frustum[i];
            if ((plane.X * origin.X + plane.Y * origin.Y + plane.Z * origin.Z) - plane.W <= threshold)
                return true;
        }
        return false;
    }

    // Draw setup owns visibility/color/size. In particular baseColor is the
    // genuine elemState baseColor, not a fabricated exposure-lit sprite color.
    internal static Packet Evaluate(T6FxGraph.Element definition, Density density,
        T6FxRuntime.ElementFrame frame, int time, int atRestFraction, VisualResult visual,
        uint baseColor, Vector3 worldVelocity)
    {
        if (definition.Type != 6) throw new ArgumentException("Cloud evaluator requires type6.", nameof(definition));
        if (frame.Life <= 0) throw new ArgumentException("Cloud draw requires a live authored element.", nameof(frame));
        if (definition.AssetVisuals.Length == 0) throw new InvalidDataException("Cloud has no authored material.");
        var orientation = T6FxMotion.Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed);
        var pose = T6FxModelScene.Pose(definition, frame.Seed, time - frame.Begin,
            frame.Life, atRestFraction, orientation, frame.Origin);
        // Source order is x*x+y*y+z*z (the generic sprite helper differs).
        float length = MathF.Sqrt(worldVelocity.X * worldVelocity.X + worldVelocity.Y * worldVelocity.Y +
            worldVelocity.Z * worldVelocity.Z);
        if (0 <= -length) length = 1;
        float reciprocal = 1 / length;
        Vector3 direction = new(reciprocal * worldVelocity.X, worldVelocity.Y * reciprocal,
            worldVelocity.Z * reciprocal);
        return new(definition.AssetVisuals[VisualIndex(frame.Seed, definition.AssetVisuals.Length)],
            pose, visual.Scale, direction, baseColor, visual.Size, SelectPopulation(density, frame.Seed, definition.Flags));
    }
}

// FX_CloudElemAllocParticleClouds owns 256 shared frontend slots. A sealed
// immutable frame can remain in flight while the next frontend frame starts.
internal sealed class T6FxCloudFrameOwner
{
    internal sealed class Reservation(int first, int count)
    {
        internal int First { get; } = first;
        internal int Count { get; } = count;
    }
    readonly object gate = new();
    readonly HashSet<Reservation> reservations = [];
    readonly T6FxCloud.Packet?[] packets = new T6FxCloud.Packet?[256];
    int count;
    bool sealedFrame;
    internal int Count { get { lock (gate) return count; } }
    internal void BeginFrame()
    {
        lock (gate) { Array.Clear(packets); reservations.Clear(); count = 0; sealedFrame = false; }
    }
    internal Reservation Reserve(int requested)
    {
        lock (gate)
        {
            if (sealedFrame) throw new InvalidOperationException("Cloud frontend frame is sealed.");
            if (requested < 0 || requested > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(requested));
            int admitted = Math.Min(requested, packets.Length - count);
            var result = new Reservation(count, admitted); count += admitted; reservations.Add(result); return result;
        }
    }
    internal void Write(Reservation reservation, int offset, T6FxCloud.Packet packet)
    {
        lock (gate)
        {
            if (sealedFrame) throw new InvalidOperationException("Cloud frontend frame is sealed.");
            if (!reservations.Contains(reservation)) throw new InvalidOperationException("Cloud reservation belongs to another frame or owner.");
            if (offset < 0 || offset >= reservation.Count) throw new ArgumentOutOfRangeException(nameof(offset));
            int slot = reservation.First + offset;
            if (packets[slot] is not null) throw new InvalidOperationException("Cloud resource was filled twice.");
            packets[slot] = packet ?? throw new ArgumentNullException(nameof(packet));
        }
    }
    internal IReadOnlyList<T6FxCloud.Packet> Seal()
    {
        lock (gate)
        {
            if (sealedFrame) throw new InvalidOperationException("Cloud frontend frame is already sealed.");
            var result = new T6FxCloud.Packet[count];
            for (int i = 0; i < count; ++i)
                result[i] = packets[i] ?? throw new InvalidOperationException("Reserved cloud resource has no authored packet.");
            sealedFrame = true;
            return Array.AsReadOnly(result);
        }
    }
}
