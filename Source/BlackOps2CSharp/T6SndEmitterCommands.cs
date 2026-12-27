using System.Numerics;

namespace T6.Game;

// Source command admission is separate from bank readiness and playback IDs.
// Client004d2e00/00436a00/00516900/0044c540 inspect g_snd.init before
// acquiring one of the 1024 command records. No queued definition is a voice.
internal sealed class T6SndEmitterCommands(Func<bool> initialized)
{
    internal enum Kind { PlayLoop = 0x17, StopLoop = 0x18, PlayLine = 0x19, StopLine = 0x1a }
    internal readonly record struct Command(Kind Type, uint Alias, Vector3 First, Vector3 Second);
    readonly object gate = new();
    readonly Queue<Command> pending = new();
    bool closed;
    internal int Count { get { lock (gate) return pending.Count; } }
    internal bool Submit(Command command)
    {
        lock (gate)
        {
            // Original publisher leaves one sentinel slot in its 1024 ring.
            if (closed || !initialized() || pending.Count == 1023) return false;
            pending.Enqueue(command);
            return true;
        }
    }
    // The source audio worker must process these records after device admission.
    // This API does not synthesize completion, playback IDs, or sound output.
    internal bool TryTake(out Command command)
    {
        lock (gate)
        {
            if (closed || !initialized()) { command = default; return false; }
            return pending.TryDequeue(out command);
        }
    }
    internal void Close() { lock (gate) { closed = true; pending.Clear(); } }
    internal static uint HashName(ReadOnlySpan<byte> name)
    {
        if (name.IsEmpty || name[0] == 0) return 0;
        uint hash = 0x1505;
        foreach (byte raw in name)
        {
            if (raw == 0) break;
            // Retail uses the ordinary C locale's signed-char tolower input.
            int character = unchecked((sbyte)raw);
            if (character >= 'A' && character <= 'Z') character += 'a' - 'A';
            hash = unchecked(hash * 0x1003f + (uint)character);
        }
        return hash == 0 ? 1u : hash;
    }
}
