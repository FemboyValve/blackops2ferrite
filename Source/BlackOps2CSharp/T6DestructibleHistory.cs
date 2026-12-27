namespace T6.Game;

// CG_StoreDestructibleState00673b70. Records real hit-event payloads; normal
// snapshot admission and killcam replay must not synthesize history records.
internal static class T6DestructibleHistory
{
    internal static void Store(Span<T6DestructibleRewind.State> history,
        T6DestructibleRewind.State incoming, bool hasNitrousVehicle, ref bool hasBeenHit)
    {
        if (history.Length != 5)
            throw new ArgumentException("Destructible history requires five source slots.", nameof(history));
        int index = 0;
        while (index < 5 && history[index].Time != 0 && history[index].Time != incoming.Time) ++index;
        if (index == 5)
        {
            history[1..].CopyTo(history);
            history[4] = incoming;
            // This original branch returns before setting bHasBeenHit.
            return;
        }
        if (!hasNitrousVehicle && index == 0)
        {
            hasBeenHit = true;
            history[0] = new(0, 0, 0, 1);
            return;
        }
        history[index] = incoming;
        hasBeenHit = true;
    }
}
