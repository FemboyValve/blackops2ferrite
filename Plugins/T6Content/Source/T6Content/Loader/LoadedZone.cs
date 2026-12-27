namespace T6.Content.Loader;

/// <summary>
/// A zone walked into an <see cref="XAssetDatabase"/>: its name, g_zoneNames slot and flags, its asset list as
/// DB_AddXAsset left it (each entry's header is the live one, possibly registered by another zone for a ','
/// reference, an override or a default stub), its XAssetList.depends, and read access to the database's address
/// space. A zone whose <see cref="StoppedReason"/> is not empty stopped mid-stream and must not be treated as
/// complete. Reads fail once the zone is unloaded (its memory may hold another zone by then).
/// </summary>
public sealed class LoadedZone
{
    readonly XAssetDatabase db_;
    readonly XMemory memory_;
    readonly Dictionary<(XAssetType, string), XAssetEntry> byName_;
    bool unloaded_;

    internal LoadedZone(XAssetDatabase database, string name, byte index, uint flags, XAssetEntry[] assets,
        string[] depends, uint assetsDeclared, uint assetsLoaded, string stoppedReason, uint memoryStart)
    {
        db_ = database;
        memory_ = database.Memory;
        Name = name;
        Index = index;
        Flags = flags;
        Assets = assets;
        Depends = depends;
        AssetsDeclared = assetsDeclared;
        AssetsLoaded = assetsLoaded;
        StoppedReason = stoppedReason;
        MemoryStart = memoryStart;
        byName_ = new();
        foreach (var asset in assets)
            byName_.TryAdd((asset.Type, asset.Name.ToLowerInvariant()), asset);
    }

    public XAssetDatabase Database => db_;
    public string Name { get; }
    /// <summary>The g_zoneNames slot (1..64).</summary>
    public int Index { get; }
    /// <summary>The allocFlags the zone was loaded with (its priority is DB_GetZonePriority of them).</summary>
    public uint Flags { get; }
    public IReadOnlyList<XAssetEntry> Assets { get; }
    public IReadOnlyList<string> Depends { get; }
    public uint AssetsDeclared { get; }
    public uint AssetsLoaded { get; }
    public string StoppedReason { get; }
    public bool Complete => StoppedReason.Length == 0 && AssetsLoaded == AssetsDeclared;
    public bool IsLoaded => !unloaded_;
    /// <summary>Start of the zone's allocation in the database's address space.</summary>
    public uint MemoryStart { get; }

    internal void MarkUnloaded() => unloaded_ = true;

    public IEnumerable<XAssetEntry> OfType(XAssetType type) => Assets.Where(a => a.Type == type);

    /// <summary>The zone's own listing of that name (case-insensitive; a reference keeps its ',').</summary>
    public XAssetEntry? Find(XAssetType type, string name) =>
        byName_.GetValueOrDefault((type, name.ToLowerInvariant()));

    XMemory Memory
    {
        get
        {
            if (unloaded_)
                throw new InvalidOperationException($"zone '{Name}' has been unloaded");
            return memory_;
        }
    }

    internal ReadOnlySpan<byte> Bytes(uint address, int count) => Memory.Span(address, count);

    internal byte U8(uint a) => Memory.U8(a);
    internal ushort U16(uint a) => Memory.U16(a);
    internal short I16(uint a) => Memory.I16(a);
    internal uint U32(uint a) => Memory.U32(a);
    internal int I32(uint a) => Memory.I32(a);
    internal float F32(uint a) => Memory.F32(a);

    internal string String(uint a) => a == 0 ? "" : Memory.CString(a);

    internal string ScriptString(ushort handle) => db_.ScriptString(handle);
}
