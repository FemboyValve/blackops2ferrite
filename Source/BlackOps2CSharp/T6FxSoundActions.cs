using System.Numerics;

namespace T6.Game;

// FX_AddPlaySoundAction/FX_ProcessActions: independent 128-entry client queue.
// Captured managed aliases outlive their zone and the FX particle/effect owner.
internal sealed class T6FxSoundActions
{
    internal const int Capacity = 128;
    readonly record struct Request(string Alias, Vector3 Origin);
    readonly Request[] requests = new Request[Capacity];
    uint active, published;
    bool processing;
    internal int Pending => (int)unchecked(published - active);

    internal bool Spawn(T6FxGraph.Element definition, Vector3 origin, int seed) =>
        definition.SoundVisuals.Length != 0 && Enqueue(
            definition.SoundVisuals[T6FxEvaluation.VisualIndex(seed, definition.SoundVisuals.Length)], origin);

    internal bool Enqueue(string alias, Vector3 origin)
    {
        ArgumentNullException.ThrowIfNull(alias);
        if (Pending >= Capacity) return false;
        requests[published & (Capacity - 1)] = new(alias, origin);
        published = unchecked(published + 1);
        return true;
    }

    internal void Process(bool initialized, Action<string, Vector3>? play)
    {
        if (processing) throw new InvalidOperationException("FX sound actions are already being consumed.");
        if (initialized && play is null)
            throw new InvalidOperationException("Initialized client sound has no real alias playback owner.");
        processing = true;
        try
        {
            while (active != published)
            {
                Request request = requests[active & (Capacity - 1)];
                if (initialized) play!(request.Alias, request.Origin);
                // Failed delivery keeps the request for explicit retry. Source
                // initialization false consumes without calling the sound engine.
                requests[active & (Capacity - 1)] = default;
                active = unchecked(active + 1);
            }
        }
        finally { processing = false; }
    }
}
