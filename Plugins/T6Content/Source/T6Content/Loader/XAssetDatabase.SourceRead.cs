namespace T6.Content.Loader;

public sealed partial class XAssetDatabase
{
    // Source consumers copy/query while the real load/unload and registry gates are held.
    // This is internal: no pointer or memory span may escape the operation.
    internal T ReadSource<T>(LoadedZone zone, Func<T> read)
    {
        lock (loadLock_)
        lock (hashCritSect_)
        {
            if (!ReferenceEquals(zone.Database, this) || !zone.IsLoaded || !zone.Complete ||
                !zones_.Any(i => ReferenceEquals(zoneNames_[i].Zone, zone)))
                throw new InvalidOperationException("Source catalogue owner is no longer loaded and complete");
            return read();
        }
    }
}
