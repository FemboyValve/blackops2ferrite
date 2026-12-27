using System.Numerics;
using Ferrite.Managed;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

// Source FX_DrawElem_Light publication. The authored graph controls brightness,
// radius, motion and lifetime; the engine owns world handles and scene snapshots.
internal sealed class T6FxLightScene(World world, T6FxGraph graph) : IDisposable
{
    readonly record struct Identity(int Effect, int Definition, byte Sequence, int Begin);
    readonly Dictionary<Identity, WorldLight> lights = [];
    readonly Dictionary<Identity, WorldLight> spotLights = [];
    internal Func<T6FxLightAdmission.Frame>? CaptureSourceFrame;
    internal Func<Vector3>? CaptureSourceCamera;
    // Already-faded effect visibility; never advance a shared query per element.
    internal Func<T6FxRuntime.ElementFrame, float>? CaptureOcclusionVisibility;
    bool disposed, retiring;
    // Per-frame scratch, cleared at each Update and never retained across calls.
    readonly List<(Identity Key, T6FxLight.Publication Value)> pendingScratch = [];
    readonly List<(Identity Key, T6FxLight.SpotPublication Value)> pendingSpotScratch = [];
    readonly HashSet<Identity> seenScratch = [];
    readonly HashSet<Identity> seenSpotScratch = [];
    readonly List<Identity> retireScratch = [];

    internal void Update(T6FxRuntime.Publication publication, ReadOnlySpan<Vector4> sourceCameraPlanes)
    {
        ObjectDisposedException.ThrowIf(disposed || retiring, this);
        var pending = pendingScratch; pending.Clear();
        var pendingSpots = pendingSpotScratch; pendingSpots.Clear();
        T6FxLightAdmission.Frame? sourceFrame = null;
        Vector3 camera = default;
        T6FxGraph.Effect? effect = null; // the elements of an effect are listed together
        foreach (ref readonly var frame in publication.ElementSpan)
        {
            if (effect is null || effect.Header != frame.Header) effect = graph[frame.Header];
            var definition = effect.Elements[frame.Definition];
            if (definition.Type is not (8 or 9) || frame.Life <= 0) continue;
            if (sourceFrame is null)
            {
                sourceFrame = (CaptureSourceFrame ?? throw new NotSupportedException("Source R_ClearScene light admission owner is unavailable."))();
                if (sourceFrame.Value.Enabled)
                    camera = (CaptureSourceCamera ?? throw new NotSupportedException("Source FX camera origin is unavailable."))();
            }
            if (!sourceFrame.Value.Enabled) continue;
            float visibility = 1;
            if ((definition.Flags & 0x8000) != 0)
                visibility = (CaptureOcclusionVisibility ?? throw new NotSupportedException("Source effect occlusion visibility owner is unavailable."))(frame);
            if (definition.Type == 8)
            {
                var value = Evaluate(effect, definition, frame, publication.Time, camera, visibility, sourceCameraPlanes);
                if (value is { } light)
                    pending.Add((new(frame.Effect, frame.Definition, frame.Sequence, frame.Begin), light));
            }
            else
            {
                var value = EvaluateSpot(effect, definition, frame, publication.Time, camera, visibility, sourceCameraPlanes);
                if (value is { } spot)
                    pendingSpots.Add((new(frame.Effect, frame.Definition, frame.Sequence, frame.Begin), spot));
            }
        }
        // All required source inputs are captured before renderer mutation.
        var seen = seenScratch; seen.Clear();
        for (int pendingIndex = 0; pendingIndex < pending.Count; ++pendingIndex)
        {
            var item = pending[pendingIndex];
            if (!sourceFrame!.Value.TryAdmit(item.Value.Radius)) continue;
            var description = new WorldLightDescription
            {
                Kind = WorldLightKind.Point,
                Position = item.Value.Origin,
                LinearColor = item.Value.LinearColor,
                IntensityUnits = WorldLightUnits.Unitless,
                AttenuationRadius = item.Value.Radius,
            };
            if (lights.TryGetValue(item.Key, out var resource))
            {
                resource.Update(description);
                seen.Add(item.Key);
            }
            else if (world.TryAddLight(description, out var added) && added is not null)
            {
                lights.Add(item.Key, added);
                seen.Add(item.Key);
            }
        }
        var seenSpots = seenSpotScratch; seenSpots.Clear();
        for (int pendingIndex = 0; pendingIndex < pendingSpots.Count; ++pendingIndex)
        {
            var item = pendingSpots[pendingIndex];
            if (!sourceFrame!.Value.TryAdmit(item.Value.Radius)) continue;
            var description = new WorldLightDescription
            {
                Kind = WorldLightKind.Spot,
                Position = item.Value.Origin,
                Direction = item.Value.Direction,
                LinearColor = item.Value.LinearColor,
                AttenuationRadius = item.Value.Radius,
                InnerConeAngle = item.Value.InnerConeDegrees,
                OuterConeAngle = item.Value.OuterConeDegrees
            };
            if (spotLights.TryGetValue(item.Key, out var resource))
            {
                resource.Update(description);
                seenSpots.Add(item.Key);
            }
            else if (world.TryAddLight(description, out var added) && added is not null)
            {
                spotLights.Add(item.Key, added);
                seenSpots.Add(item.Key);
            }
        }
        // Release(lights, not seen, Dispose) without a snapshot array and closures: nothing is retired in a steady frame.
        retireScratch.Clear();
        foreach (var key in lights.Keys)
            if (!seen.Contains(key)) retireScratch.Add(key);
        List<Exception>? errors = null;
        for (int i = 0; i < retireScratch.Count; ++i)
        {
            var key = retireScratch[i];
            try { lights[key].Dispose(); lights.Remove(key); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        retireScratch.Clear();
        foreach (var key in spotLights.Keys)
            if (!seenSpots.Contains(key)) retireScratch.Add(key);
        for (int i = 0; i < retireScratch.Count; ++i)
        {
            var key = retireScratch[i];
            try { spotLights[key].Dispose(); spotLights.Remove(key); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        retireScratch.Clear(); pending.Clear(); pendingSpots.Clear(); seen.Clear(); seenSpots.Clear();
        if (errors is { Count: not 0 }) throw new AggregateException("Light FX frame retirement failed.", errors);
    }

    internal static T6FxLight.SpotPublication? EvaluateSpot(T6FxGraph.Effect effect, T6FxGraph.Element definition,
        T6FxRuntime.ElementFrame frame, int time, Vector3 camera, float visibility, ReadOnlySpan<Vector4> planes)
    {
        if (definition.SpotLightDef is not { } spot) return null;
        float fade = DistanceFade(definition.FadeIn, definition.FadeOut, camera, frame.Origin);
        var visual = T6FxEvaluation.Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
            (float)(time - frame.Begin) / frame.Life, frame.Life, definition.InitialRotation,
            fade, visibility, effect.OcclusionSize);
        if (T6FxLight.Culled(frame.Origin, visual.Size.X, definition.Flags, planes)) return null;
        var orientation = T6FxMotion.Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed);
        uint rgba = visual.Color;
        var result = T6FxLight.EvaluateSpot(frame.Origin, orientation.Forward, visual.Size.X, spot,
            new((rgba & 255) / 255f, ((rgba >> 8) & 255) / 255f, ((rgba >> 16) & 255) / 255f, (rgba >> 24) / 255f));
        if (result is { } light && (!float.IsFinite(light.Radius) ||
            !float.IsFinite(light.Origin.X) || !float.IsFinite(light.Origin.Y) || !float.IsFinite(light.Origin.Z) ||
            !float.IsFinite(light.Direction.X) || !float.IsFinite(light.Direction.Y) || !float.IsFinite(light.Direction.Z) ||
            !float.IsFinite(light.LinearColor.X) || !float.IsFinite(light.LinearColor.Y) || !float.IsFinite(light.LinearColor.Z)))
            throw new InvalidDataException("Source spot light cannot cross the engine boundary with nonfinite values.");
        return result;
    }

    internal static T6FxLight.Publication? Evaluate(T6FxGraph.Effect effect, T6FxGraph.Element definition,
        T6FxRuntime.ElementFrame frame, int time, Vector3 camera, float visibility, ReadOnlySpan<Vector4> planes)
    {
        float fade = DistanceFade(definition.FadeIn, definition.FadeOut, camera, frame.Origin);
        var visual = T6FxEvaluation.Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags, frame.Seed,
            (float)(time - frame.Begin) / frame.Life, frame.Life, definition.InitialRotation,
            fade, visibility, effect.OcclusionSize);
        if (T6FxLight.Culled(frame.Origin, visual.Size.X, definition.Flags, planes)) return null;
        uint rgba = visual.Color;
        var result = T6FxLight.Evaluate(frame.Origin, visual.Size.X,
            new((rgba & 255) / 255f, ((rgba >> 8) & 255) / 255f, ((rgba >> 16) & 255) / 255f, (rgba >> 24) / 255f));
        if (result is { } light && (!float.IsFinite(light.Radius) ||
            !float.IsFinite(light.Origin.X) || !float.IsFinite(light.Origin.Y) || !float.IsFinite(light.Origin.Z) ||
            !float.IsFinite(light.LinearColor.X) || !float.IsFinite(light.LinearColor.Y) || !float.IsFinite(light.LinearColor.Z)))
            throw new InvalidDataException("Source light cannot cross the engine boundary with nonfinite values.");
        return result;
    }

    internal static List<Exception> Release<TKey, TValue>(Dictionary<TKey, TValue> resources,
        Func<TKey, bool> select, Action<TValue> release) where TKey : notnull
    {
        var errors = new List<Exception>();
        foreach (var item in resources.ToArray())
        {
            if (!select(item.Key)) continue;
            try { release(item.Value); resources.Remove(item.Key); }
            catch (Exception error) { errors.Add(error); }
        }
        return errors;
    }
    public void Dispose()
    {
        if (disposed) return;
        retiring = true;
        var errors = Release(lights, _ => true, resource => resource.Dispose());
        errors.AddRange(Release(spotLights, _ => true, resource => resource.Dispose()));
        disposed = lights.Count == 0 && spotLights.Count == 0;
        if (errors.Count != 0) throw new AggregateException("Light FX retirement failed.", errors);
    }
}

// Scene policy shared by all BO2 added-light publishers, not an engine limit.
internal sealed class T6FxLightAdmission
{
    readonly object sync = new();
    ulong generation;
    int count;
    bool registered, hasWorld;
    internal readonly record struct Frame(T6FxLightAdmission Owner, ulong Generation)
    {
        internal bool TryAdmit(float radius) => Owner.Admit(Generation, radius);
        internal bool Enabled => Owner.Enabled(Generation);
    }
    bool Enabled(ulong frame)
    {
        lock (sync)
        {
            if (frame != generation) throw new InvalidOperationException("Source light publication belongs to a retired scene.");
            return registered && hasWorld;
        }
    }
    internal Frame BeginFrame(ulong sequence, bool rendererRegistered, bool worldPresent)
    {
        lock (sync)
        {
            if (sequence == 0 || sequence <= generation)
                throw new InvalidOperationException("Source light scene sequence must advance at R_ClearScene.");
            generation = sequence; count = 0; registered = rendererRegistered; hasWorld = worldPresent;
            return new(this, sequence);
        }
    }
    bool Admit(ulong frame, float radius)
    {
        lock (sync)
        {
            if (frame != generation) throw new InvalidOperationException("Source light publication belongs to a retired scene.");
            // actual00726240 gates precede the shared atomic slot reservation.
            if (!registered || !hasWorld || radius <= 0 || count >= 32) return false;
            ++count;
            return true;
        }
    }
}
