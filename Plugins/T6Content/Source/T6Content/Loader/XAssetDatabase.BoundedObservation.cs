namespace T6.Content.Loader;

internal readonly record struct T6RegistryObservation(uint Header, int ZoneIndex,
    string DefiningZone, LoadedZone? Owner)
{
    internal bool IsDefault => ZoneIndex == 0;
}

public sealed partial class XAssetDatabase
{
    // DB_FindXAssetEntry's exact bucket/chain/ASCII semantics, with a value observation
    // instead of CString/Describe allocations. Latin-1 bytes map one-to-one to chars.
    internal bool TryObserveBounded(XAssetType type, string name, out T6RegistryObservation observation)
    {
        lock (hashCritSect_)
        {
            int bucket = (int)(HashForName(name, type) % HashTableSize);
            for (int i = hashTable_[bucket]; i != 0; i = entries_[i]!.NextHash)
            {
                var entry = entries_[i]!;
                if (entry.Type != type || !NameEqualsBounded(type, entry.Header, name)) continue;
                var defining = zoneNames_[entry.ZoneIndex];
                observation = new(entry.Header, entry.ZoneIndex, defining.Name, defining.Zone);
                return true;
            }
            observation = default;
            return false;
        }
    }
    bool NameEqualsBounded(XAssetType type, uint header, string name)
    {
        if (type == XAssetType.EmblemSet) return AsciiEquals(EmblemSetName, name);
        uint pointer = GetNamePointer(type, header);
        if (pointer == 0) return name.Length == 0;
        try
        {
            var bytes = Memory.Tail(pointer);
            int count = bytes.IndexOf((byte)0);
            if (count < 0 || count != name.Length) return false;
            for (int i = 0; i < count; ++i)
                if (bytes[i] != name[i] && AsciiLower(bytes[i]) != AsciiLower(name[i])) return false;
            return true;
        }
        catch (ZoneMemoryException) { return false; }
    }
}
