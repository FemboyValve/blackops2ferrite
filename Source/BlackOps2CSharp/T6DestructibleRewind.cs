using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Game;

// Exact paired-client rewind policy. Production instance allocation, live event
// history, DObj hide-parts/marks and debris remain owned by the client world;
// this routine does not manufacture an empty reset owner for those resources.
internal static class T6DestructibleRewind
{
    internal readonly record struct State(uint Word0, uint Word1, uint Word2, int Time)
    {
        internal uint Word(int index) => index switch
        {
            0 => Word0, 1 => Word1, 2 => Word2,
            _ => throw new InvalidDataException("Destructible state exceeds its three packed model words.")
        };
        internal int Stage(int piece)
        {
            int bit = checked(piece * 3);
            return ReadBit(bit) | ReadBit(bit + 1) << 1 | ReadBit(bit + 2) << 2;
        }
        int ReadBit(int at) => (int)((Word(at >> 5) >> (at & 31)) & 1);
    }

    // Original tests five slots in array order and replaces its selection for
    // every eligible slot. Choosing the largest timestamp changes its behavior.
    internal static bool Select(ReadOnlySpan<State> history, int time, out State selected)
    {
        if (history.Length != 5) throw new ArgumentException("Destructible rewind requires the five source history slots.", nameof(history));
        selected = default;
        bool found = false;
        foreach (var state in history)
            if (state.Time != 0 && state.Time < time) { selected = state; found = true; }
        return found;
    }

    // Source SSE cvtdq2ps / mulss / cvttss2si / dec, then stores the low
    // signed word. The three-bit code 5 means absent. Codes 6/7 are not
    // sanitized into invented stages; valid authored states must be 0..5.
    internal static short Health(int fullHealth, int stage, ReadOnlySpan<float> breakHealth)
    {
        if (stage == 5) return -1;
        if (stage == 0) return unchecked((short)fullHealth);
        if (stage is < 1 or > 4 || breakHealth.Length != 5)
            throw new InvalidDataException("Invalid destructible stage or authored break-health array.");
        float product = fullHealth * breakHealth[stage - 1];
        int truncated = !float.IsFinite(product) || product >= 2147483648f || product < -2147483648f
            ? int.MinValue : (int)product;
        return unchecked((short)(truncated - 1));
    }

    // CG_DestructibleRewindToTime005d0920. Uses real client instance memory:
    // piece FX +8, not the reading edition's burnData.fx +4. Returns false
    // without modifying health or requesting DObj publication if no history
    // is eligible. Required shared FX owner performs the actual selective kill.
    internal static bool Apply(XMemory zone, XMemory client, uint instance,
        uint nextEntityState, int time, int localClient, T6FxRuntime effects)
    {
        Span<State> history = stackalloc State[5];
        for (int i = 0; i < 5; ++i)
        {
            uint slot = instance + 0x1c + (uint)i * 16;
            history[i] = new(client.U32(slot), client.U32(slot + 4), client.U32(slot + 8), client.I32(slot + 12));
        }
        if (!Select(history, time, out var state)) return false;
        if (localClient != 0) throw new ArgumentOutOfRangeException(nameof(localClient), "The current client FX pool owns local client zero.");
        uint definition = client.U32(instance + 0x14), pieces = zone.U32(definition + 0x10);
        int count = zone.I32(definition + 0xc);
        if (count is < 0 or > 32) throw new InvalidDataException("Destructible pieces exceed the source packed-state capacity.");
        bool overrideAbsent = (client.U32(nextEntityState + GL.entityState_s.lerp + GL.LerpEntityState.eFlags2) & 8) != 0;
        uint pieceStates = client.U32(instance + 4);
        Span<float> thresholds = stackalloc float[5];
        for (int piece = 0; piece < count; ++piece)
        {
            uint authored = pieces + (uint)piece * 0x138;
            for (int stage = 0; stage < 5; ++stage) thresholds[stage] = zone.F32(authored + (uint)stage * 48 + 4);
            short health = Health(zone.I32(authored + 0x110), state.Stage(piece), thresholds);
            uint mutable = pieceStates + (uint)piece * 24;
            if (overrideAbsent)
            {
                health = -1;
                int handle = unchecked((int)client.U32(mutable + 8));
                if (handle != 0) { effects.Kill(handle); effects.ReleaseCallerReference(handle); }
            }
            BinaryPrimitives.WriteInt16LittleEndian(client.Span(mutable, 2), health);
        }
        return true;
    }
}
