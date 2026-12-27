using System.Text;

namespace T6.Content.Loader;

/// <summary>One requested zone of a DB_LoadXAssets batch (retail <c>XZoneInfo</c>: name, allocFlags, freeFlags).</summary>
public readonly record struct XZoneInfo(string? Name, uint AllocFlags, uint FreeFlags);

/// <summary>
/// Pack registration the database performs around zone loads: retail DB_LoadXFile calls IPak_AddPackfilesForZone
/// (t6mp 0x006fdad0) once a zone's assets are in memory, and DB_UnloadXZoneInternal (server 0x0052d580) calls
/// IPak_RemovePackfilesForZone (server 0x00826130) before it unlinks the zone's assets.
/// </summary>
public interface IXZonePackRegistry
{
    void AddPackfilesForZone(XAssetDatabase database, string zoneName);
    void RemovePackfilesForZone(XAssetDatabase database, string zoneName);
}

/// <summary>A retail Com_Error / Sys_Error raised by the asset database (the message is retail's).</summary>
public sealed class XAssetDatabaseException(string message) : Exception(message);

/// <summary>
/// The retail T6 XAsset database (db_registry.obj + the client's db_file_load): every zone loaded into one address
/// space (<see cref="XMemory"/>), one global (type, name) registry, zone flags and priorities, the ',' reference
/// rule, the override chain, default assets, and zone unloading. Transcribed from the recovered retail project
/// (paths relative to E:\GitHub\BlackOps2; CIL40/41 = Engine/Modules/CIL_library__CIL_module_6a6a5bf2/source_part40/41.cpp,
/// REG = Engine/Modules/db_registry.obj_b5be052c/source.cpp, CLI = Game/Client/Executable/modules/db_file_load_pc/
/// db_file_load_client.cpp); addresses are CoDMPServer_s_PC.exe unless marked t6mp. Docs/T6ZoneLoadOrder.md has the
/// evidence summary.
/// </summary>
/// <remarks>
/// Memory layout (the port's own; retail's PMem/pool addresses are not observable): 0 is null; zone allocations
/// (each zone's XBlocks, DB_AllocXBlocks) are stacked from <see cref="ZoneRegionStart"/> in load order, so freeing
/// the map zones returns the cursor to the end of the resident zones exactly as retail's PMem stack does; the asset
/// pools (DB_AllocXAssetHeader), script-string storage for default-entry names (SL_GetStringOfSize) are an arena
/// from <see cref="ArenaStart"/> that is never released while the database lives (retail's pools are static).
/// PORT-OMITTED: DB_DynamicCloneMenu (runtime
/// menu state; menus are not loaded by the MP world path), the per-type g_poolSize limits (the recovered values are
/// the dedicated server's, not t6mp's), runtime multi-slot GUMP loading/completion, and the renderer/physics Remove handlers other than
/// DB_RemoveKeyValuePairs.
/// <para>
/// Threads, as retail: one thread loads (retail's DB_Thread; here the caller of a DB_LoadXAssets batch, one batch at
/// a time) while another reads the registry (the main thread's UI). The registry (the hash table, the entries, the
/// zone list, the texture loads) is guarded by <c>db_hashCritSect</c> (retail CRITSECT_DBHASH, s_criticalSection +
/// 0x43, the section DB_FindXAssetHeader and the DB_LinkXAssetEntry callers enter), the zone memory is the
/// copy-on-write <see cref="XMemory"/>, and <c>databaseCompletedEvent2</c> is reset while a batch runs: a game-thread
/// DB_FindXAssetHeader that misses (or finds only a default stub) during a load waits for the batch, as retail's
/// does. The zone data itself is filled outside the section (retail's load thread writes it unlocked too).
/// </para>
/// </remarks>
public sealed partial class XAssetDatabase : IDisposable
{
    internal const uint ZoneRegionStart = 0x0100_0000;
    internal const uint ArenaStart = 0xC000_0000;
    const uint ArenaChunk = 0x0010_0000;
    const uint ZoneAlignment = 0x0001_0000;

    // g_assetEntryPool[38400] (entry 0 is the null index), db_hashTable[38400], g_copyInfo[3072], g_zoneNames[65],
    // g_zones[64], s_keyValuePairs[65] (ghidra_data_definitions.cpp:45579/47701/47771/48485/48486/52892).
    const int AssetEntryPoolSize = 38400;
    const int HashTableSize = 0x9600;
    const int CopyInfoSize = 0xc00;
    const int ZoneNameCount = 65;
    const int MaxZoneCount = 0x40;

    enum XZoneState { Empty = 0, Loading = 1, Loaded = 2, Complete = 3, Unloading = 4 }

    sealed class ZoneName
    {
        public string Name = "";
        public uint Flags;
        public XZoneState State;
        public LoadedZone? Zone;
        public uint MemoryStart;
        public uint MemoryEnd;
        public readonly List<uint> TextureHandles = [];
    }

    /// <summary>XAssetEntry: asset (type, header), zoneIndex, inuse, nextHash, nextOverride (pool indices).</summary>
    sealed class Entry
    {
        public XAssetType Type;
        public uint Header;
        public byte ZoneIndex;
        public bool InUse;
        public int NextHash;
        public int NextOverride;
        public int NextFree;
    }

    readonly string installRoot_;
    readonly string language_;
    readonly string languageAbbr_;
    readonly bool isolated_;
    internal readonly XMemory Memory = new();

    readonly Entry?[] entries_ = new Entry?[AssetEntryPoolSize];
    int freeEntryHead_;
    readonly int[] hashTable_ = new int[HashTableSize];
    readonly List<int> copyInfo_ = [];
    readonly ZoneName[] zoneNames_ = new ZoneName[ZoneNameCount];
    readonly List<int> zones_ = [];   // g_zones: indices into zoneNames_, in load order
    readonly uint[] keyValuePairs_ = new uint[ZoneNameCount];

    // Pool arena.
    readonly Dictionary<XAssetType, Stack<uint>> freeHeaders_ = [];
    uint arenaPos_ = ArenaStart, arenaEnd_ = ArenaStart;
    uint zoneCursor_ = ZoneRegionStart;

    // Script strings: SL handles (Load_ScriptStringArray) and the storage of names SL_GetStringOfSize gives default
    // entries (DB_CreateDefaultEntry). Reads via ScriptString(ushort) are lock-free against concurrent zone loads /
    // parallel animation decodes: writers hold scriptStringLock_, publish the grown backing array before writing the
    // slot, and publish scriptStringCount_ last with release semantics.
    readonly object scriptStringLock_ = new();
    string[] scriptStrings_ = CreateInitialScriptStrings();
    int scriptStringCount_ = 1;
    readonly Dictionary<string, uint> scriptStringHandles_ = new(StringComparer.Ordinal) { [""] = 0 };
    readonly Dictionary<string, uint> scriptStringStorage_ = new(StringComparer.Ordinal);

    static string[] CreateInitialScriptStrings()
    {
        var table = new string[256];
        table[0] = "";
        return table;
    }

    // Load_Texture's product per image, keyed by the handle the loader stores in GfxImage.texture (retail stores the
    // created texture there), owned by the zone that loaded it.
    readonly Dictionary<uint, T6TextureLoad> textureLoads_ = [];
    uint nextTextureHandle_ = 1;

    // db_hashCritSect (retail CRITSECT_DBHASH): the registry, the zone list and the texture loads.
    readonly object hashCritSect_ = new();
    // One DB_LoadXAssets batch at a time (retail's single DB_Thread consumes the queued zones in order).
    readonly object loadLock_ = new();
    // databaseCompletedEvent2: set while no batch runs.
    readonly ManualResetEventSlim databaseCompleted_ = new(true);
    int loadThreadId_;

    /// <summary>g_zoneIndex: the zone being loaded.</summary>
    internal byte CurrentZoneIndex { get; private set; }

    /// <summary>g_defaultAssetCount.</summary>
    public int DefaultAssetCount { get; private set; }

    /// <summary>s_XAssetEntryCount.</summary>
    public int AssetEntryCount { get; private set; }

    /// <summary>Called around every zone load/unload for IPAK registration.</summary>
    public IXZonePackRegistry? PackRegistry { get; set; }

    /// <summary>Bytes of the address space currently backed by memory.</summary>
    public long MappedBytes => Memory.MappedBytes;

    /// <summary>End of the zone allocations (the next zone is placed here).</summary>
    public uint ZoneMemoryEnd => zoneCursor_;

    public string InstallRoot => installRoot_;
    public string Language => language_;
    public string LanguageAbbr => languageAbbr_;
    public T6ModeProfile ModeProfile { get; }

    /// <param name="installRoot">Retail install root (contains zone/).</param>
    /// <param name="language">Localized zone directory (the first line of localization_mp.txt), e.g. "english".</param>
    public XAssetDatabase(string installRoot, string language) : this(installRoot, language, false)
    {
    }

    XAssetDatabase(string installRoot, string language, bool isolated)
        : this(installRoot, language, T6ModeProfile.Multiplayer, isolated)
    {
    }

    public XAssetDatabase(string installRoot, string language, T6ModeProfile profile)
        : this(installRoot, language, profile, false)
    {
    }

    XAssetDatabase(string installRoot, string language, T6ModeProfile profile, bool isolated)
    {
        ModeProfile = profile ?? throw new ArgumentNullException(nameof(profile));
        installRoot_ = installRoot;
        language_ = language;
        languageAbbr_ = T6Languages.Abbr(language);
        isolated_ = isolated;
        for (int i = 0; i < ZoneNameCount; ++i)
            zoneNames_[i] = new ZoneName();
        // DB_Init: g_freeAssetEntryHead = &g_assetEntryPool[1], each entry linked to the next.
        freeEntryHead_ = 1;
        for (int i = 1; i < AssetEntryPoolSize; ++i)
            entries_[i] = new Entry { NextFree = i + 1 < AssetEntryPoolSize ? i + 1 : 0 };
    }

    /// <summary>
    /// A database holding just one zone file, for the loader's stream-walk diagnostics. A ',' reference or FX
    /// reference whose asset and type default are both absent keeps the zone's name-only stub instead of raising the
    /// retail error (no other zone is loaded to resolve it). Not a retail configuration.
    /// </summary>
    internal static LoadedZone LoadIsolated(string path, string? zoneName)
    {
        string name = zoneName ?? Path.GetFileNameWithoutExtension(path);
        var db = new XAssetDatabase(Path.GetDirectoryName(path) ?? ".", "english", true);
        int slot = db.AllocZoneName(name, 0);
        using var file = FastFileStream.Open(path, name);
        var zone = DbLoad.LoadXFile(db, file, (byte)slot, 0);
        db.zoneNames_[slot].State = zone.Complete ? XZoneState.Loaded : XZoneState.Loading;
        db.PostLoadXZone();
        return zone;
    }

    // ---- zones -----------------------------------------------------------------------------------------------

    /// <summary>The loaded zones in load order (retail g_zones). A slot whose zone file is still being walked has no
    /// <see cref="LoadedZone"/> yet and is left out.</summary>
    public IReadOnlyList<LoadedZone> Zones
    {
        get
        {
            lock (hashCritSect_)
            {
                var zones = new List<LoadedZone>(zones_.Count);
                foreach (int i in zones_)
                {
                    if (zoneNames_[i].Zone is { } zone)
                        zones.Add(zone);
                }
                return zones;
            }
        }
    }

    /// <summary>The loaded zone of that name (I_stricmp), or null.</summary>
    public LoadedZone? Zone(string name)
    {
        lock (hashCritSect_)
        {
            foreach (int i in zones_)
            {
                if (AsciiEquals(zoneNames_[i].Name, name))
                    return zoneNames_[i].Zone;
            }
            return null;
        }
    }

    /// <summary>DB_IsZoneLoaded (ZoneCatalog::IsLoaded): a zone slot of that name in state XZONE_LOADED or
    /// XZONE_COMPLETE. A slot that is still loading or is being unloaded does not count.</summary>
    public bool IsZoneLoaded(string name)
    {
        lock (hashCritSect_)
        {
            for (int i = 1; i < ZoneNameCount; ++i)
            {
                if (zoneNames_[i].State is XZoneState.Loaded or XZoneState.Complete && AsciiEquals(zoneNames_[i].Name, name))
                    return true;
            }
            return false;
        }
    }

    internal string ZoneNameOf(int index) => zoneNames_[index].Name;
    internal uint ZoneFlagsOf(int index) => zoneNames_[index].Flags;

    /// <summary>
    /// DB_LoadXAssets (t6mp 0x0049f300, CLI:1721-1915) followed by the Sys_SyncDatabase + DB_PostLoadXZone every
    /// retail caller performs before it reads the database: unloads the zones the batch's freeFlags name, appends
    /// the localized and _patch companions, sorts (DB_CompareLoadXZoneInfos), and loads each zone
    /// (DB_TryLoadXFileInternal) with its dependencies.
    /// </summary>
    public void LoadXAssets(IReadOnlyList<XZoneInfo> zoneInfo)
    {
        lock (loadLock_)
        {
            databaseCompleted_.Reset();
            loadThreadId_ = Environment.CurrentManagedThreadId;
            try
            {
                LoadXAssetsBatch(zoneInfo);
            }
            finally
            {
                loadThreadId_ = 0;
                databaseCompleted_.Set();
            }
        }
    }

    void LoadXAssetsBatch(IReadOnlyList<XZoneInfo> zoneInfo)
    {
        PostLoadXZone();
        var infos = zoneInfo.ToArray();
        // The unloads relink and free registry entries: under db_hashCritSect.
        lock (hashCritSect_)
        {
            bool unloadedZone = false;
            for (int i = 0; i < infos.Length; ++i)
            {
                // 0049f3e1..0049f41d.
                uint allocFlags = infos[i].AllocFlags, flags = infos[i].FreeFlags;
                if (allocFlags == 0)
                {
                    if ((int)flags >= 0)
                        infos[i] = infos[i] with { FreeFlags = NormalizeFreeFlags(flags) };
                }
                else if ((flags & 0x80000000U) == 0)
                {
                    infos[i] = infos[i] with { FreeFlags = NormalizeFreeFlags(allocFlags) };
                }
                flags = infos[i].FreeFlags;
                for (int z = zones_.Count - 1; z >= 0; --z)
                {
                    if (!ShouldUnloadZone(zones_[z], flags))
                        continue;
                    unloadedZone = true;
                    UnloadXZoneInternal(zones_[z], true);
                }
            }
            if (unloadedZone)
            {
                // DB_FreeUnusedResources(g_gump_flush) while the unloaded zones' memory is still mapped; g_gump_flush is
                // set only inside DB_FlushGump(s) (db_gump.obj:28/78). Then the memory, in s_dbUnloadMemoryFlagOrder per
                // request.
                FreeUnusedResources(gumpFlush_);
                for (int i = 0; i < infos.Length; ++i)
                {
                    uint flags = infos[i].FreeFlags;
                    foreach (uint bit in ModeProfile.IsZombies ? ZombiesUnloadMemoryFlagOrder : UnloadMemoryFlagOrder)
                    {
                        if ((flags & bit) == 0)
                            continue;
                        for (int z = zones_.Count - 1; z >= 0; --z)
                        {
                            if (ShouldUnloadZone(zones_[z], bit))
                                UnloadXAssetsMemory(z);
                        }
                    }
                }
            }
        }

        // 0049fd64: the load list.
        var load = new List<XZoneInfo>();
        foreach (var info in infos)
        {
            load.Add(info);
            uint allocFlags = info.AllocFlags;
            // t6mp is not dedicated here (DB_DedicatedDvarValue() == 0).
            if ((allocFlags & 0x204908aU) != 0 && LocalizedCompanionFlags(allocFlags) is uint mapped)
                load.Add(new XZoneInfo(languageAbbr_ + info.Name, mapped, 0));
            if (IsZonePatchable(info))
            {
                uint patchFlags = info.AllocFlags switch { 0x80 => 0x100u, 0x8000 => 0x4000u, 0x40000 => 0x20000u, _ => 0u };
                if (patchFlags != 0)
                {
                    // 0049ff9c..0049ffc7: strlen(name) - strlen("_mp") characters, then "_patch_mp".
                    string name = info.Name!;
                    // t6zm 004d15aa..004d15b5 passes the entire name to "%s_patch".
                    string bare = name[..Math.Max(0, name.Length - CommonFastFileSuffix.Length)];
                    string patch = ModeProfile.IsZombies ? name + "_patch" : bare + "_patch" + CommonFastFileSuffix;
                    load.Add(new XZoneInfo(patch, patchFlags, 0));
                }
            }
        }
        if (load.Count > 1 && infos.Length < load.Count)
        {
            // std::sort over at most 20 XZoneInfos: MSVC's _Sort_unchecked runs _Insertion_sort_unchecked for ranges
            // of at most _ISORT_MAX (32) elements: an element that sorts before the first goes to the front,
            // otherwise it moves back while it sorts before its predecessor (equal keys keep their order).
            for (int mid = 1; mid < load.Count; ++mid)
            {
                var value = load[mid];
                if (CompareLoadXZoneInfos(value, load[0]))
                {
                    load.RemoveAt(mid);
                    load.Insert(0, value);
                    continue;
                }
                int hole = mid;
                while (CompareLoadXZoneInfos(value, load[hole - 1]))
                {
                    load[hole] = load[hole - 1];
                    --hole;
                }
                load[hole] = value;
            }
        }

        // DB_LoadXZone (CIL41:1073) queues every named zone; DB_Thread (CIL41:1949-1975) loads them in order.
        if (load.Count(z => z.Name != null) != 0 && ZoneCount == MaxZoneCount)
            throw new XAssetDatabaseException("Max zone count exceeded");
        foreach (var info in load)
        {
            T6WindowPump.Service();
            if (info.Name != null)
                TryLoadXFileInternal(info.Name, info.AllocFlags);
        }
        // DB_ProcessZoneIPaks / DB_LoadDelayedImages: the image source places streamed images on demand.
        PostLoadXZone();
    }

    string CommonFastFileSuffix => ModeProfile.ZoneSuffix;

    int ZoneCount
    {
        get
        {
            lock (hashCritSect_)
                return zones_.Count;
        }
    }

    // t6mp 0049f5a6..0049fcce: the order the second scan tests the freeFlags bits.
    static readonly uint[] UnloadMemoryFlagOrder =
    [
        0x100000, 0x80000, 0x40000, 0x20000, 0x10000, 0x8000, 0x4000, 0x2000, 0x1000,
        0x800, 0x400, 0x200, 0x100, 0x80, 0x40, 0x20, 0x10, 0x8,
        0x4, 0x2, 0x1000000, 0x2000000, 0x4000000, 0x8000000, 0x10000000,
    ];

    // ZM004d0b7b..004d0bc4 retires selected GUMP backing before the shared
    // 0x100000 and lower flag scans. MP has no corresponding first scan.
    static readonly uint[] ZombiesUnloadMemoryFlagOrder = [0x200000, .. UnloadMemoryFlagOrder];

    static uint? LocalizedCompanionFlags(uint allocFlags) => allocFlags switch
    {
        0x1000 => 0x2000,
        2 => 4,
        8 => 0x10,
        0x80 => 0x200,
        0x8000 => 0x10000,
        0x40000 => 0x80000,
        0x2000000 => 0x4000000,
        _ => null,
    };

    // 0049f3fa (CLI:1697): CMP EAX,0x400000; JLE.
    static uint NormalizeFreeFlags(uint value) =>
        (int)value < 0x400001 ? (~(value - 1) & 0x3fffff) | value : ((value - 1) & 0x3f800000) | value;

    bool ShouldUnloadZone(int zoneIndex, uint flags) =>
        (flags & zoneNames_[zoneIndex].Flags) != 0 &&
        ((zoneNames_[zoneIndex].Flags & 0x200000) == 0 || ShouldUnloadGump(zoneIndex));

    // server 0x0052b1c0 DB_CompareLoadXZoneInfos (CIL40): "a sorts before b".
    static bool CompareLoadXZoneInfos(XZoneInfo a, XZoneInfo b)
    {
        if (a.Name == null)
            return true;
        if ((int)a.AllocFlags < 0x400000 && (int)b.AllocFlags < 0x400000)
            return (int)a.AllocFlags < (int)b.AllocFlags;
        return (int)b.AllocFlags < (int)a.AllocFlags;
    }

    // server 0x0052b0d0 DB_IsZonePatchable (CIL41:224) with s_zonePatchWhitelist
    // (ghidra_data_definitions.cpp:143315-143324).
    static readonly string[] ZonePatchWhitelist =
    [
        "common_mp", "frontend", "zm_transit", "zm_nuked", "zm_highrise", "zm_transit_dr", "zm_prison", "zm_buried",
        "zm_transit_tm", "zm_tomb",
    ];

    /// <summary>A physical Zombies level: a zm_ name of the patch whitelist (support, patch and GUMP zones are not
    /// worlds).</summary>
    internal static bool IsPhysicalZombiesMap(string name) =>
        name.StartsWith("zm_", StringComparison.Ordinal) && ZonePatchWhitelist.Contains(name, StringComparer.Ordinal);

    static bool IsZonePatchable(XZoneInfo info)
    {
        if (info.AllocFlags is not (0x8000 or 0x80 or 0x1000 or 0x40000) || info.Name == null)
            return false;
        return ZonePatchWhitelist.Contains(info.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// DB_TryLoadXFileInternal (t6mp 0x007fd1b0, CLI:1314-1476): zone\all\ unless flags &amp; 0x4092214, then
    /// zone\&lt;language&gt;\; a missing file is skipped (the Com_Error arm needs the path to start with the language
    /// abbreviation, "so_" and "zo_" at once, so it never fires); the first empty g_zoneNames slot from 1; then
    /// every XAssetList.depends name that is not loaded, with the same flags.
    /// </summary>
    bool TryLoadXFileInternal(string name, uint flags)
    {
        string directory = (flags & 0x4092214U) == 0 ? "all" : language_;
        string path = Path.Combine(installRoot_, "zone", directory, name + ".ff");
        if (!File.Exists(path))
            return false;
        int slot = AllocZoneName(name, flags);
        LoadedZone zone;
        try
        {
            using (var file = FastFileStream.Open(path, name))
                zone = DbLoad.LoadXFile(this, file, (byte)slot, flags);
            if (!zone.Complete)
                throw new XAssetDatabaseException(
                    $"zone '{name}' stopped at {zone.AssetsLoaded}/{zone.AssetsDeclared}: {zone.StoppedReason}");
        }
        catch (Exception loadError)
        {
            try
            {
                DiscardFailedZone(slot);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException($"zone '{name}' failed to load and could not be discarded", loadError, cleanupError);
            }
            throw;
        }
        zoneNames_[slot].State = XZoneState.Loaded;
        foreach (string depend in zone.Depends)
        {
            if (!IsZoneLoaded(depend) && !TryLoadXFileInternal(depend, flags))
                return false;
        }
        return true;
    }

    int AllocZoneName(string name, uint flags)
    {
        lock (hashCritSect_)
            return AllocZoneNameLocked(name, flags);
    }

    int AllocZoneNameLocked(string name, uint flags)
    {
        int slot = 0;
        for (int i = 1; i < ZoneNameCount; ++i)
        {
            if (zoneNames_[i].State == XZoneState.Empty)
            {
                slot = i;
                break;
            }
        }
        if (slot == 0)
            throw new XAssetDatabaseException("Max zone count exceeded");
        var zn = zoneNames_[slot];
        zn.Name = name.Length > 0x3f ? name[..0x3f] : name;
        zn.Flags = flags;
        zn.State = XZoneState.Loading;
        zn.Zone = null;
        zn.TextureHandles.Clear();
        zones_.Add(slot);
        CurrentZoneIndex = (byte)slot;
        return slot;
    }

    /// <summary>Called by DbLoad once the zone's list is walked: records it and registers its packs (DB_LoadXFile).</summary>
    internal void ZoneLoaded(byte slot, LoadedZone zone)
    {
        lock (hashCritSect_)
            zoneNames_[slot].Zone = zone;
        BindGumpGeneration(slot, zone);
        // t6mp DB_LoadXFile: DB_CloseXFile, then DB_WaitForLoadingBanks (006bb960), then IPak_AddPackfilesForZone.
        WaitForLoadingBanks?.Invoke();
        PackRegistry?.AddPackfilesForZone(this, zoneNames_[slot].Name);
    }

    /// <summary>DB_WaitForLoadingBanks (t6mp 006bb960): the sound system's wait, after every zone file, until the banks it
    /// registered are loaded (SND_HasLoadingBanks false). Installed by the database's client sound owner; null (no wait) without a
    /// sound system (dedicated / no-sound hosts: SND_HasLoadingBanks is false while g_snd.init is 0).</summary>
    public Action? WaitForLoadingBanks { get; set; }

    /// <summary>DB_AllocXBlocks for the zone being loaded: <paramref name="size"/> bytes on top of the zone stack.</summary>
    internal uint AllocZoneMemory(byte slot, ulong size)
    {
        uint start = Align(zoneCursor_, ZoneAlignment);
        if (size > uint.MaxValue || (ulong)start + size > ArenaStart)
            throw new FastFileException("Excessive zone allocation");
        Memory.Map(start, (uint)size, zoneNames_[slot].Name);
        zoneNames_[slot].MemoryStart = start;
        zoneNames_[slot].MemoryEnd = start + (uint)size;
        zoneCursor_ = start + (uint)size;
        return start;
    }

    static uint Align(uint value, uint alignment) => (value + alignment - 1) & ~(alignment - 1);

    /// <summary>
    /// DB_ReleaseXAssets (REG:1155): clears every entry's in-use flag. Retail runs it before every level load
    /// (CL_Map_SetupLoadScreen, cl_map_client.cpp:583; Com_Restart, common.obj:1289).
    /// </summary>
    public void ReleaseXAssets()
    {
        lock (hashCritSect_)
        {
            for (int b = 0; b < HashTableSize; ++b)
            {
                for (int i = hashTable_[b]; i != 0; i = entries_[i]!.NextHash)
                    entries_[i]!.InUse = false;
            }
        }
    }

    /// <summary>DB_UnloadXZoneInternal (server 0x0052d580, CIL41:2065-2535).</summary>
    void UnloadXZoneInternal(int zoneIndex, bool createDefault)
    {
        var zn = zoneNames_[zoneIndex];
        PackRegistry?.RemovePackfilesForZone(this, zn.Name);
        zn.State = XZoneState.Unloading;
        for (int b = 0; b < HashTableSize; ++b)
        {
            // prev == 0 means the bucket head.
            int prev = 0;
            int current = hashTable_[b];
            while (current != 0)
            {
                var entry = entries_[current]!;
                if (entry.ZoneIndex == zoneIndex)
                {
                    if (entry.InUse && createDefault)
                        MarkEntry(entry);
                    if (entry.NextOverride != 0)
                    {
                        var next = entries_[entry.NextOverride]!;
                        // DB_DynamicCloneXAssetHandler (menus only): PORT-OMITTED.
                        if(!CopyClientAssetHeader(entry.Type,entry.Header,next.Header,next.ZoneIndex,entry.ZoneIndex))
                        {RemoveXAsset(entry);Memory.Copy(entry.Header, next.Header, RootSize(next.Type));}
                        entry.ZoneIndex = next.ZoneIndex;
                        int freed = entry.NextOverride;
                        entry.NextOverride = next.NextOverride;
                        FreeXAssetEntry(freed);
                    }
                    else if (createDefault && FindXAssetDefaultHeaderInternal(entry.Type) is uint def and not 0)
                    {
                        // The stub keeps the unloaded asset's name pointer (retail: into the freed zone memory).
                        uint name = GetNamePointer(entry.Type, entry.Header);
                        if(!CopyClientAssetHeader(entry.Type,entry.Header,def,0,entry.ZoneIndex,name))
                        {RemoveXAsset(entry);Memory.Copy(entry.Header, def, RootSize(entry.Type));SetName(entry.Type, entry.Header, name);}
                        ++DefaultAssetCount;
                        entry.ZoneIndex = 0;
                    }
                    else
                    {
                        RemoveXAsset(entry);
                        int removed = current;
                        current = entry.NextHash;
                        if (prev == 0)
                            hashTable_[b] = current;
                        else
                            entries_[prev]!.NextHash = current;
                        FreeXAssetEntry(removed);
                        if (createDefault && DefaultAssetName(entry.Type).Length != 0)
                            throw new XAssetDatabaseException(
                                $"Could not load default asset for asset type '{AssetTypeName(entry.Type)}' ({DefaultAssetName(entry.Type)})");
                        continue;
                    }
                }
                // LAB_0052dc54: drop this zone's entries from the override chain.
                int link = current;
                while (entries_[link]!.NextOverride != 0)
                {
                    int o = entries_[link]!.NextOverride;
                    var over = entries_[o]!;
                    if (over.ZoneIndex == zoneIndex)
                    {
                        RemoveXAsset(over);
                        entries_[link]!.NextOverride = over.NextOverride;
                        FreeXAssetEntry(o);
                    }
                    else
                    {
                        link = o;
                    }
                }
                prev = current;
                current = entry.NextHash;
            }
        }
    }

    /// <summary>DB_UnloadXAssetsMemory (server 0x0052df00, CIL41:2021): frees the zone's blocks and slot.</summary>
    void UnloadXAssetsMemory(int position)
    {
        int zoneIndex = zones_[position];
        var zn = zoneNames_[zoneIndex];
        foreach (uint handle in zn.TextureHandles)
            textureLoads_.Remove(handle);
        zn.TextureHandles.Clear();
        FreeSelectedGumpBlocks((byte)zoneIndex);
        if (zn.MemoryStart != 0)
            Memory.Unmap(zn.MemoryStart);
        zn.Zone?.MarkUnloaded();
        zn.Zone = null;
        zn.Name = "";
        zn.State = XZoneState.Empty;
        zn.MemoryStart = zn.MemoryEnd = 0;
        zones_.RemoveAt(position);
        // PMem is a stack: the cursor returns to the end of the highest zone still loaded.
        zoneCursor_ = ZoneRegionStart;
        foreach (int z in zones_)
            zoneCursor_ = Math.Max(zoneCursor_, zoneNames_[z].MemoryEnd);
        foreach (var allocation in gumpMappings_)
            zoneCursor_ = Math.Max(zoneCursor_, allocation.Key + allocation.Value);
    }

    /// <summary>
    /// Unloads a zone whose file walk threw or stopped early, the way DB_UnloadXZoneInternal + DB_UnloadXAssetsMemory
    /// unload a finished one. Its queued redundant definitions are dropped first, so DB_PostLoadXZone never relinks a
    /// header in unmapped memory. A default stub the zone had filled in becomes a stub again, so other zones that
    /// reference it keep a valid header. Without this the slot would stay XZONE_LOADING forever: its assets would stay
    /// half-registered and its memory mapped.
    /// </summary>
    void DiscardFailedZone(int slot)
    {
        lock (hashCritSect_)
        {
            int position = zones_.IndexOf(slot);
            if (position < 0)
                return;
            for (int pending = copyInfo_.Count - 1; pending >= 0; --pending)
            {
                int entry = copyInfo_[pending];
                if (entries_[entry]!.ZoneIndex != slot) continue;
                copyInfo_.RemoveAt(pending);
                FreeXAssetEntry(entry);
            }
            UnloadXZoneInternal(slot, true);
            FreeUnusedResources(gumpFlush_);
            UnloadXAssetsMemory(zones_.IndexOf(slot));
        }
    }

    // ---- registry --------------------------------------------------------------------------------------------

    /// <summary>DB_AddXAsset (server 0x0052a9c0, CIL40:1234): DB_LinkXAssetEntry(entry, 0), returns the header.</summary>
    internal uint AddXAsset(XAssetType type, uint header)
    {
        lock (hashCritSect_)
        {
            int entry = LinkXAssetEntry(0, type, header, false);
            return entries_[entry]!.Header;
        }
    }

    /// <summary>
    /// DB_LinkXAssetEntry (server 0x00529d90, CIL41:286-938). <paramref name="overridePass"/> is param_2: 0 while a
    /// zone loads (DB_AddXAsset), 1 when DB_PostLoadXZone relinks a queued redundant definition.
    /// </summary>
    int LinkXAssetEntry(int queued, XAssetType type, uint source, bool overridePass)
    {
        uint header = overridePass ? entries_[queued]!.Header : source;
        uint namePtr = GetNamePointer(type, header);
        string rawName = type == XAssetType.EmblemSet ? EmblemSetName : ReadName(namePtr);
        bool reference = rawName.Length > 0 && rawName[0] == ',';
        string name = reference ? rawName[1..] : rawName;
        int bucket = (int)(HashForName(name, type) % HashTableSize);
        int to = FindInBucket(bucket, type, name);

        int entry;
        if (!overridePass)
        {
            if (reference)
            {
                if (to != 0)
                    return to;
                return CreateDefaultEntry(type, name, source);
            }
            entry = AllocXAssetEntry(type, CurrentZoneIndex);
            Memory.Copy(entries_[entry]!.Header, source, RootSize(type));
        }
        else
        {
            entry = queued;
        }
        var e = entries_[entry]!;
        if (to != 0)
        {
            var t = entries_[to]!;
            if (t.ZoneIndex == 0)
            {
                if (overridePass)
                {
                    // A real definition of a default stub replaces it in place (pointers to the stub stay valid).
                    if (t.InUse)
                        MarkEntry(t);
                    if(!CopyClientAssetHeader(e.Type,t.Header,e.Header,e.ZoneIndex))Memory.Copy(t.Header, e.Header, RootSize(e.Type));
                    --DefaultAssetCount;
                    t.ZoneIndex = e.ZoneIndex;
                    FreeXAssetEntry(entry);
                    return to;
                }
            }
            else
            {
                if (DefaultAssetName(type).Length == 0 && !OverridableWithoutDefault(type))
                    throw new XAssetDatabaseException(
                        $"Attempting to override asset '{name}' from zone '{zoneNames_[t.ZoneIndex].Name}' with zone '{zoneNames_[e.ZoneIndex].Name}'");
                int newPriority = ZonePriority(e.ZoneIndex);
                if (newPriority < ZonePriority(t.ZoneIndex))
                {
                    // Lower priority: inactive, inserted in the override chain by descending priority.
                    int link = to;
                    while (entries_[link]!.NextOverride != 0 &&
                           ZonePriority(entries_[entries_[link]!.NextOverride]!.ZoneIndex) > newPriority)
                        link = entries_[link]!.NextOverride;
                    e.NextOverride = entries_[link]!.NextOverride;
                    entries_[link]!.NextOverride = entry;
                    return to;
                }
                if (overridePass)
                {
                    // Equal or higher priority: the new definition becomes active in the existing header.
                    if (t.InUse)
                        MarkEntry(t);
                    SwapXAsset(e, t);
                    e.NextOverride = t.NextOverride;
                    t.NextOverride = entry;
                    (t.ZoneIndex, e.ZoneIndex) = (e.ZoneIndex, t.ZoneIndex);
                    return to;
                }
            }
            if (copyInfo_.Count >= CopyInfoSize)
                throw new XAssetDatabaseException("g_copyInfo exceeded");
            copyInfo_.Add(entry);
            return to;
        }
        e.NextHash = hashTable_[bucket];
        hashTable_[bucket] = entry;
        return entry;
    }

    // DB_LinkXAssetEntry's override whitelist for types without a default name (CIL41:633-645).
    static bool OverridableWithoutDefault(XAssetType type) => type is XAssetType.MapEnts or XAssetType.AttachmentUnique
        or XAssetType.WeaponCamo or XAssetType.RawFile or XAssetType.Ddl or XAssetType.EmblemSet
        or XAssetType.ScriptParseTree or XAssetType.KeyValuePairs or XAssetType.Slug or XAssetType.FootstepTable
        or XAssetType.FootstepFxTable;

    /// <summary>DB_SwapXAsset (server 0x00528eb0, CIL41:1822): exchanges the two headers' contents.</summary>
    void SwapXAsset(Entry from, Entry to)
    {
        if(SwapClientAssetHeaders(from.Type,from.Header,to.Header))return;
        int size = RootSize(from.Type);
        byte[] temp = Memory.Span(to.Header, size).ToArray();
        Memory.Copy(to.Header, from.Header, size);
        temp.CopyTo(Memory.Span(from.Header, size));
    }

    /// <summary>DB_PostLoadXZone (server 0x0052acb0, CIL41:1212): relinks every queued redundant definition.</summary>
    internal void PostLoadXZone()
    {
        lock (hashCritSect_)
        {
            // DB_PostLoadPerXZone: XZONE_LOADED -> XZONE_COMPLETE.
            foreach (int z in zones_)
            {
                if (zoneNames_[z].State == XZoneState.Loaded)
                    zoneNames_[z].State = XZoneState.Complete;
            }
            int completed = 0;
            try
            {
                for (; completed < copyInfo_.Count; ++completed)
                {
                    int queued = copyInfo_[completed];
                    LinkXAssetEntry(queued, entries_[queued]!.Type, 0, true);
                }
            }
            finally
            {
                // A relink may free the queued pool entry or move it into a live override
                // chain. Never replay that index if a later relink throws; leave only the
                // unprocessed definitions pending for retirement or a subsequent pass.
                copyInfo_.RemoveRange(0, completed);
            }
        }
    }

    /// <summary>
    /// DB_CreateDefaultEntry (server 0x00529060, CIL40:1617): a new entry of zone 0 whose header is a copy of the
    /// type's default asset, named <paramref name="name"/> (an SL string).
    /// </summary>
    int CreateDefaultEntry(XAssetType type, string name, uint isolatedStub = 0)
    {
        uint def = FindXAssetDefaultHeaderInternal(type);
        int entry;
        if (def == 0)
        {
            if (!isolated_ || isolatedStub == 0)
            {
                if (type is XAssetType.ClipMap or XAssetType.ClipMapPvs)
                    throw new XAssetDatabaseException(
                        $"Couldn't find the bsp for this map.  Please build the fast file associated with {name} and try again.");
                throw new XAssetDatabaseException(
                    $"Could not load default asset '{DefaultAssetName(type)}' for asset type '{AssetTypeName(type)}'.\nTried to load asset '{name}'.");
            }
            // Isolated diagnostic database only: keep the zone's own name-only stub (see LoadIsolated).
            entry = AllocXAssetEntry(type, CurrentZoneIndex);
            Memory.Copy(entries_[entry]!.Header, isolatedStub, RootSize(type));
            ++UnresolvedReferenceCount;
        }
        else
        {
            ++DefaultAssetCount;
            entry = AllocXAssetEntry(type, 0);
            Memory.Copy(entries_[entry]!.Header, def, RootSize(type));
            entries_[entry]!.InUse = true;
        }
        int bucket = (int)(HashForName(name, type) % HashTableSize);
        entries_[entry]!.NextHash = hashTable_[bucket];
        hashTable_[bucket] = entry;
        SetName(type, entries_[entry]!.Header, ScriptStringStorage(name));
        return entry;
    }

    /// <summary>Isolated databases only: references kept as name-only stubs.</summary>
    internal int UnresolvedReferenceCount { get; private set; }

    /// <summary>
    /// DB_FindXAssetDefaultHeaderInternal (server 0x00528fc0, REG:120): the entry named g_defaultAssetName[type],
    /// followed to the end of its override chain.
    /// </summary>
    uint FindXAssetDefaultHeaderInternal(XAssetType type)
    {
        string name = DefaultAssetName(type);
        int i = FindInBucket((int)(HashForName(name, type) % HashTableSize), type, name);
        if (i == 0)
            return 0;
        while (entries_[i]!.NextOverride != 0)
            i = entries_[i]!.NextOverride;
        return entries_[i]!.Header;
    }

    /// <summary>
    /// DB_FindXAssetHeader(type, name, allowCreateDefault = true, -1) on the database thread (REG:163, the path a
    /// loader call takes): the entry's header (marked in use); for a missing name null for the types retail
    /// returns null, else DB_CreateDefaultEntry.
    /// </summary>
    internal uint FindXAssetHeaderForLoad(XAssetType type, uint namePtr)
    {
        lock (hashCritSect_)
            return FindXAssetHeaderForLoadLocked(type, namePtr);
    }

    uint FindXAssetHeaderForLoadLocked(XAssetType type, uint namePtr)
    {
        string name = namePtr == 0 ? "" : ReadName(namePtr);
        int i = FindXAssetEntryIndex(type, name);
        if (i != 0)
        {
            entries_[i]!.InUse = true;
            return entries_[i]!.Header;
        }
        if (type is XAssetType.LocalizeEntry or XAssetType.AttachmentUnique or XAssetType.RawFile or XAssetType.XGlobals
            or XAssetType.Glasses or XAssetType.Qdb or XAssetType.Slug)
            return 0;
        if (isolated_ && FindXAssetDefaultHeaderInternal(type) == 0)
        {
            // Isolated diagnostic database only: keep the reference's name pointer, as the per-zone loader did.
            ++UnresolvedReferenceCount;
            return namePtr;
        }
        return entries_[CreateDefaultEntry(type, name)]!.Header;
    }

    /// <summary>
    /// DB_FindXAssetHeader(type, name, allowCreateDefault, -1) (server 0x00529570, REG:163-330) from a game thread
    /// once the database is idle (databaseCompletedEvent2 signalled, which the synchronous database always is): the
    /// entry's live header, marked in use; for a missing name 0 for AddonMapEnts, LocalizeEntry, AttachmentUnique,
    /// RawFile, XGlobals, Glasses, Qdb and Slug, else DB_CreateDefaultEntry's new default stub (allowCreateDefault only
    /// selects the PrintWaitedError report, which needs a wait the synchronous database never has). Not modelled:
    /// the "maps/so_*.d3dbsp" name rewrite (a loud error).
    /// </summary>
    public uint FindXAssetHeader(XAssetType type, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.StartsWith("maps/so_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".d3dbsp", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"DB_FindXAssetHeader's specops level name rewrite (server 0x00529570) is not modelled: '{name}'");
        while (true)
        {
            // REG:222-229: DB_FindXAssetEntry under db_hashCritSect; a real definition, or any hit once the database is
            // complete (databaseCompletedEvent2 signalled), is returned marked in use (LAB_005298ff).
            lock (hashCritSect_)
            {
                int i = FindXAssetEntryIndex(type, name);
                if (i != 0 && (entries_[i]!.ZoneIndex != 0 || databaseCompleted_.IsSet))
                {
                    entries_[i]!.InUse = true;
                    return entries_[i]!.Header;
                }
            }
            // REG:260-282: a game thread waits while a batch loads (it may define the asset); the database thread
            // itself (threadId[0xb]) goes on.
            if (!databaseCompleted_.IsSet && Environment.CurrentManagedThreadId != loadThreadId_)
            {
                databaseCompleted_.Wait();
                continue;
            }
            // LAB_005298c6: find again; a miss is null for the listed types, else DB_CreateDefaultEntry.
            lock (hashCritSect_)
            {
                int i = FindXAssetEntryIndex(type, name);
                if (i == 0)
                {
                    if (type is XAssetType.AddonMapEnts or XAssetType.LocalizeEntry or XAssetType.AttachmentUnique or XAssetType.RawFile
                        or XAssetType.XGlobals or XAssetType.Glasses or XAssetType.Qdb or XAssetType.Slug)
                        return 0;
                    i = CreateDefaultEntry(type, name);
                }
                entries_[i]!.InUse = true;
                return entries_[i]!.Header;
            }
        }
    }

    /// <summary>DB_FindXAssetEntry (server 0x00528f40, CIL40:1791).</summary>
    int FindXAssetEntryIndex(XAssetType type, string name) =>
        FindInBucket((int)(HashForName(name, type) % HashTableSize), type, name);

    int FindInBucket(int bucket, XAssetType type, string name)
    {
        for (int i = hashTable_[bucket]; i != 0; i = entries_[i]!.NextHash)
        {
            var e = entries_[i]!;
            if (e.Type == type && NameEquals(e.Type, e.Header, name))
                return i;
        }
        return 0;
    }

    /// <summary>
    /// The registered asset of that type and name (DB_FindXAssetEntry: I_strnicmp, no default creation, no in-use
    /// mark), or null.
    /// </summary>
    public XAssetEntry? Find(XAssetType type, string name)
    {
        lock (hashCritSect_)
        {
            int i = FindXAssetEntryIndex(type, name);
            return i == 0 ? null : Describe(i, name);
        }
    }

    XAssetEntry Describe(int i, string name)
    {
        var e = entries_[i]!;
        return new XAssetEntry(e.Type, name, e.Header) { ZoneIndex = e.ZoneIndex, DefiningZone = zoneNames_[e.ZoneIndex].Name };
    }

    /// <summary>DB_IsXAssetDefault (server 0x00529ae0): the entry belongs to no zone (a default stub).</summary>
    public bool IsDefault(XAssetType type, string name)
    {
        lock (hashCritSect_)
        {
            // AssetRegistryView::IsDefault: a name with no entry at all is a default (the loop falls through to true).
            int i = FindXAssetEntryIndex(type, name);
            return i == 0 || entries_[i]!.ZoneIndex == 0;
        }
    }

    /// <summary>Every live (hash-linked) entry of a type, with its current name, in hash order.</summary>
    public IEnumerable<XAssetEntry> AssetsOfType(XAssetType type)
    {
        var assets = new List<XAssetEntry>();
        lock (hashCritSect_)
        {
            for (int b = 0; b < HashTableSize; ++b)
            {
                for (int i = hashTable_[b]; i != 0; i = entries_[i]!.NextHash)
                {
                    var e = entries_[i]!;
                    if (e.Type == type && TryReadName(e.Type, e.Header, out string name))
                        assets.Add(Describe(i, name));
                }
            }
        }
        return assets;
    }

    // ---- pools -----------------------------------------------------------------------------------------------

    /// <summary>DB_AllocXAssetEntry (server 0x00528c60, CIL40:1378).</summary>
    int AllocXAssetEntry(XAssetType type, byte zoneIndex)
    {
        int i = freeEntryHead_;
        if (i == 0)
            throw new XAssetDatabaseException("Could not allocate asset - increase XASSET_ENTRY_POOL_SIZE");
        var e = entries_[i]!;
        freeEntryHead_ = e.NextFree;
        ++AssetEntryCount;
        e.Type = type;
        e.Header = AllocXAssetHeader(type);
        e.ZoneIndex = zoneIndex;
        e.InUse = false;
        e.NextHash = 0;
        e.NextOverride = 0;
        return i;
    }

    void FreeXAssetEntry(int i)
    {
        var e = entries_[i]!;
        FreeXAssetHeader(e.Type, e.Header);
        --AssetEntryCount;
        e.NextFree = freeEntryHead_;
        freeEntryHead_ = i;
    }

    uint AllocXAssetHeader(XAssetType type)
    {
        if (freeHeaders_.TryGetValue(type, out var free) && free.Count != 0)
        {
            uint reused = free.Pop();
            Memory.Span(reused, RootSize(type)).Clear();
            return reused;
        }
        return ArenaAlloc((uint)RootSize(type), 16);
    }

    void FreeXAssetHeader(XAssetType type, uint header)
    {
        if (!freeHeaders_.TryGetValue(type, out var free))
            freeHeaders_.Add(type, free = new Stack<uint>());
        free.Push(header);
    }

    uint ArenaAlloc(uint size, uint alignment)
    {
        uint at = Align(arenaPos_, alignment);
        if ((ulong)at + size > arenaEnd_)
        {
            uint chunk = Math.Max(ArenaChunk, Align(size, ArenaChunk));
            if ((ulong)arenaEnd_ + chunk > uint.MaxValue)
                throw new XAssetDatabaseException("asset pool arena exhausted");
            Memory.Map(arenaEnd_, chunk, "asset pools");
            at = arenaEnd_;
            arenaEnd_ += chunk;
        }
        arenaPos_ = at + size;
        return at;
    }

    // DB_RemoveXAssetHandler: DB_RemoveKeyValuePairs (server 0x005287a0) is the only one with database state.
    void RemoveXAsset(Entry entry)
    {
        ClientAssetRemoving(entry.Type,entry.Header,entry.ZoneIndex);
        if (entry.Type != XAssetType.KeyValuePairs)
            return;
        for (int i = 0; i < ZoneNameCount; ++i)
        {
            if (keyValuePairs_[i] == entry.Header)
            {
                keyValuePairs_[i] = 0;
                return;
            }
        }
    }

    // ---- script strings, texture loads, key/value pairs --------------------------------------------------------

    /// <summary>SL_GetStringOfSize (0x007745c0): the script-string handle of the string.</summary>
    internal uint ScriptStringHandle(string value)
    {
        lock (scriptStringLock_)
        {
            if (scriptStringHandles_.TryGetValue(value, out uint handle))
                return handle;
            int index = scriptStringCount_;
            string[] table = scriptStrings_;
            if (index >= table.Length)
            {
                var grown = new string[table.Length * 2];
                Array.Copy(table, grown, index);
                table = grown;
                Volatile.Write(ref scriptStrings_, table);
            }
            table[index] = value;
            Volatile.Write(ref scriptStringCount_, index + 1);
            scriptStringHandles_[value] = (uint)index;
            return (uint)index;
        }
    }

    internal string ScriptString(ushort handle)
    {
        int count = Volatile.Read(ref scriptStringCount_);
        if (handle >= count) return "";
        return Volatile.Read(ref scriptStrings_)[handle];
    }

    // The storage SL_GetStringOfSize's handle names (gScrMemTreePub.mt_buffer + handle * 0x18 + 4).
    uint ScriptStringStorage(string value)
    {
        ScriptStringHandle(value);
        lock (scriptStringLock_)
        {
            if (scriptStringStorage_.TryGetValue(value, out uint address))
                return address;
            byte[] bytes = Encoding.Latin1.GetBytes(value);
            address = ArenaAlloc((uint)bytes.Length + 1, 4);
            bytes.CopyTo(Memory.Span(address, bytes.Length));
            scriptStringStorage_[value] = address;
            return address;
        }
    }

    /// <summary>Load_Texture's product for the image being loaded; the handle goes into GfxImage.texture.</summary>
    internal uint AddTextureLoad(T6TextureLoad load)
    {
        lock (hashCritSect_)
        {
            uint handle = nextTextureHandle_++;
            textureLoads_.Add(handle, load);
            zoneNames_[CurrentZoneIndex].TextureHandles.Add(handle);
            return handle;
        }
    }

    /// <summary>The load def Load_Texture consumed for the image whose (live) header is given, or null.</summary>
    public T6TextureLoad? TextureLoad(uint imageHeader)
    {
        uint handle = Memory.U32(imageHeader + L.GfxImage.texture);
        lock (hashCritSect_)
            return textureLoads_.GetValueOrDefault(handle);
    }

    /// <summary>Load_KeyValuePairsPtr's s_keyValuePairs[g_zoneIndex] = header.</summary>
    internal void RegisterKeyValuePairs(uint header) => keyValuePairs_[CurrentZoneIndex] = header;

    /// <summary>
    /// KeyValuePairs_GetNextValue (server 0x00671bf0, keyvaluepairs.obj:10): the next "ipak_read" value of the
    /// namespace across s_keyValuePairs[0..64] after <paramref name="cursor"/> (0 starts); 0 when done.
    /// </summary>
    public uint KeyValuePairsGetNextValue(string? namespaceKey, uint cursor)
    {
        namespaceKey ??= "GLOBAL";
        int keyHash = KvpHash("ipak_read");
        int nsHash = KvpHash(namespaceKey);
        foreach (uint kvp in keyValuePairs_)
        {
            if (kvp == 0)
                continue;
            bool found = false;
            int count = Memory.I32(kvp + L.KeyValuePairs.numVariables);
            uint pairs = Memory.U32(kvp + L.KeyValuePairs.keyValuePairs);
            for (int i = 0; i < count; ++i)
            {
                uint pair = pairs + (uint)(i * L.KeyValuePair.Size);
                if (Memory.I32(pair + L.KeyValuePair.keyHash) != keyHash || Memory.I32(pair + L.KeyValuePair.namespaceHash) != nsHash)
                    continue;
                uint value = Memory.U32(pair + L.KeyValuePair.value);
                if (found || cursor == 0)
                    return value;
                if (value == cursor)
                    found = true;
            }
        }
        return 0;
    }

    /// <summary>Every "ipak_read" value of the namespace, in KeyValuePairs_GetNextValue order.</summary>
    public IEnumerable<string> IpakReadValues(string namespaceKey)
    {
        uint cursor = 0;
        while ((cursor = KeyValuePairsGetNextValue(namespaceKey, cursor)) != 0)
            yield return Memory.CString(cursor);
    }

    // KeyValuePairs_GetNextValue's inlined string hash: h += (i + 0x77) * (signed char)c over at most 0x40 chars,
    // then ((h >> 10 ^ h) >> 10) ^ h with arithmetic shifts.
    internal static int KvpHash(string s)
    {
        uint h = 0;
        for (int i = 0; i < s.Length && i < 0x40; ++i)
        {
            if (s[i] == '\0')
                break;
            h += (uint)((i + 0x77) * (sbyte)(byte)s[i]);
        }
        int t = ((int)h >> 10) ^ (int)h;
        return (t >> 10) ^ (int)h;
    }

    // ---- names -----------------------------------------------------------------------------------------------

    const string EmblemSetName = "emblemset";

    // DB_XAssetGetNameHandler: GfxImage.name (DB_ImageGetName), LocalizeEntry.name (DB_LocalizeEntryGetName),
    // DB_GetEmblemSetName (a constant), every other type's name at offset 0.
    static uint NameOffset(XAssetType type) => type switch
    {
        XAssetType.Image => L.GfxImage.name,
        XAssetType.LocalizeEntry => L.LocalizeEntry.name,
        _ => 0,
    };

    uint GetNamePointer(XAssetType type, uint header) =>
        type == XAssetType.EmblemSet ? 0 : Memory.U32(header + NameOffset(type));

    // DB_XAssetSetNameHandler: DB_ImageSetName, DB_LocalizeEntrySetName, every other type at offset 0.
    void SetName(XAssetType type, uint header, uint name)
    {
        if (type != XAssetType.EmblemSet)
            Memory.W32(header + NameOffset(type), name);
    }

    string ReadName(uint ptr) => ptr == 0 ? "" : Memory.CString(ptr);

    internal string AssetName(XAssetType type, uint header) =>
        type == XAssetType.EmblemSet ? EmblemSetName : ReadName(GetNamePointer(type, header));

    // A name pointer may be stale (a default stub made at unload keeps the freed zone's pointer); retail reads
    // whatever memory is there, this reads it only while it is mapped.
    bool TryReadName(XAssetType type, uint header, out string name)
    {
        if (type == XAssetType.EmblemSet)
        {
            name = EmblemSetName;
            return true;
        }
        uint ptr = Memory.U32(header + NameOffset(type));
        name = "";
        if (ptr == 0)
            return true;
        try
        {
            name = Memory.CString(ptr);
            return true;
        }
        catch (ZoneMemoryException)
        {
            return false;
        }
    }

    // I_strnicmp(entry name, name, 0x7fffffff) == 0 (q_shared.obj 0x00706bc0): ASCII case folding only.
    // Compares the zone's Latin-1 bytes in place (a lookup probes every entry of a hash bucket: no string per probe).
    bool NameEquals(XAssetType type, uint header, string name)
    {
        if (type == XAssetType.EmblemSet)
            return AsciiEquals(EmblemSetName, name);
        uint ptr = Memory.U32(header + NameOffset(type));
        if (ptr == 0)
            return name.Length == 0;
        try
        {
            var tail = Memory.Tail(ptr);
            int n = tail.IndexOf((byte)0);
            if (n < 0 || n != name.Length)
                return false;   // unterminated reads as unmapped (TryReadName's failure); a different length never matches
            for (int i = 0; i < n; ++i)
            {
                int x = tail[i], y = name[i];
                if (x != y && AsciiLower(x) != AsciiLower(y))
                    return false;
            }
            return true;
        }
        catch (ZoneMemoryException)
        {
            return false;
        }
    }

    internal static bool AsciiEquals(string a, string b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; ++i)
        {
            int x = a[i], y = b[i];
            if (x != y && AsciiLower(x) != AsciiLower(y))
                return false;
        }
        return true;
    }

    static int AsciiLower(int c) => c is >= 'A' and <= 'Z' ? c + 0x20 : c;

    // Same original identity as the registry: ASCII folding only, including Latin-1
    // high bytes. Hash collisions for slash/backslash do not make them equal.
    internal static IEqualityComparer<string> AssetNameComparer { get; } = new OriginalAssetNameComparer();
    sealed class OriginalAssetNameComparer : IEqualityComparer<string>
    {
        public bool Equals(string? a, string? b) => ReferenceEquals(a, b) ||
            (a is not null && b is not null && AsciiEquals(a, b));
        public int GetHashCode(string name) => unchecked((int)HashForName(name, XAssetType.XModel));
    }

    /// <summary>DB_HashForName_Inline (server 0x00528450, CIL40:2438): tolower, '\\' hashed as '/'.</summary>
    static uint HashForName(string name, XAssetType type)
    {
        uint hash = (uint)type;
        foreach (char ch in name)
        {
            // tolower((int)(signed char)c): the "C" locale folds ASCII only.
            int c = (sbyte)(byte)ch;
            c = AsciiLower(c);
            if (c == 0x5c)
                c = 0x2f;
            hash = unchecked(hash * 0x1003f + (uint)c);
        }
        return hash;
    }

    // DB_GetZonePriority (server 0x00529bf0, REG:453) over g_zoneNames[i].flags & 0x3fffffff.
    int ZonePriority(int zoneIndex) => GetZonePriority(zoneNames_[zoneIndex].Flags & 0x3fffffff);

    internal static int GetZonePriority(uint zone) => zone switch
    {
        0x4000 => 0x3a,
        0x40 => 0x43,
        1 => 0x33,
        2 => 0x41,
        4 => 7,
        8 => 0x34,
        0x10 => 1,
        0x20 => 0x35,
        0x400 => 0x32,
        0x80 => 0x36,
        0x100 => 0x37,
        0x200 => 2,
        0x1000 => 0x38,
        0x2000 => 3,
        0x200000 => 0x40,
        0x40000 => 0x3b,
        0x8000 => 0x39,
        0x10000 => 4,
        0x20000 => 0x3c,
        0x80000 => 5,
        0x100000 => 0x3f,
        0x4000000 => 6,
        0x1000000 => 0x44,
        0x2000000 => 0x3d,
        0x8000000 => 0x3e,
        0x20000000 => 0x42,
        _ => 0,
    };

    /// <summary>
    /// g_defaultAssetName (server 0x00bd4ac0, ghidra_data_definitions.cpp:131191-131250).
    /// </summary>
    internal static string DefaultAssetName(XAssetType type) => type switch
    {
        XAssetType.PhysPreset or XAssetType.PhysConstraints or XAssetType.TechniqueSet or XAssetType.ImpactFx => "default",
        XAssetType.DestructibleDef => "defaultdestructible",
        XAssetType.XAnimParts or XAssetType.XModel => "void",
        XAssetType.Material => "$default",
        XAssetType.Image => "$white",
        XAssetType.LightDef => "light_dynamic",
        XAssetType.Font => "fonts/720/consolefont",
        XAssetType.FontIcon => "fonticon/defaultFontIcon.csv",
        XAssetType.MenuList => "ui/default.menu",
        XAssetType.Menu => "default_menu",
        XAssetType.LocalizeEntry => "CGAME_UNKNOWN",
        XAssetType.Weapon => "defaultweapon_mp",
        XAssetType.Attachment => "defaultattachment",
        XAssetType.WeaponCamo => "defaultcamo",
        XAssetType.Fx => "misc/missing_fx",
        XAssetType.StringTable => "mp/defaultStringTable.csv",
        XAssetType.Leaderboard => "DEFAULT_LB",
        XAssetType.ScriptParseTree => "common_scripts/default",
        XAssetType.VehicleDef => "defaultvehicle_mp",
        XAssetType.Tracer => "defaulttracer",
        _ => "",
    };

    /// <summary>g_assetNames (server 0x00bd50d0, ghidra_data_definitions.cpp:100861).</summary>
    internal static string AssetTypeName(XAssetType type) => (int)type < AssetTypeNames.Length ? AssetTypeNames[(int)type] : "";

    static readonly string[] AssetTypeNames =
    [
        "xmodelpieces", "physpreset", "physconstraints", "destructibledef", "xanim", "xmodel", "material", "techset",
        "image", "sound", "sound_patch", "col_map_sp", "col_map_mp", "com_map", "game_map_sp", "game_map_mp",
        "map_ents", "gfx_map", "lightdef", "ui_map", "font", "fonticon", "menufile", "menu", "localize", "weapon",
        "weapondef", "weaponvariant", "weaponfull", "attachment", "attachmentunique", "weaponcamo", "snddriverglobals",
        "fx", "impactfx", "aitype", "mptype", "mpbody", "mphead", "character", "xmodelalias", "rawfile", "stringtable",
        "leaderboarddef", "xGlobals", "ddl", "glasses", "emblemset", "scriptparsetree", "keyvaluepairs", "vehicle",
        "memoryblock", "addon_map_ents", "tracer", "skinnedverts", "qdb", "slug", "footsteptable", "footstepfxtable",
        "zbarrier",
    ];

    /// <summary>DB_GetXAssetSizeHandler: the size of the type's pool entry (the root struct DB_AddXAsset copies).</summary>
    internal static int RootSize(XAssetType type) => type switch
    {
        XAssetType.XModelPieces => L.XModelPieces.Size,
        XAssetType.PhysPreset => L.PhysPreset.Size,
        XAssetType.PhysConstraints => L.PhysConstraints.Size,
        XAssetType.DestructibleDef => L.DestructibleDef.Size,
        XAssetType.XAnimParts => L.XAnimParts.Size,
        XAssetType.XModel => L.XModel.Size,
        XAssetType.Material => L.Material.Size,
        XAssetType.TechniqueSet => L.MaterialTechniqueSet.Size,
        XAssetType.Image => L.GfxImage.Size,
        XAssetType.Sound => L.SndBank.Size,
        XAssetType.SoundPatch => L.SndPatch.Size,
        XAssetType.ClipMap or XAssetType.ClipMapPvs => L.clipMap_t.Size,
        XAssetType.ComWorld => L.ComWorld.Size,
        XAssetType.GameWorldSp => L.GameWorldSp.Size,
        XAssetType.GameWorldMp => L.GameWorldMp.Size,
        XAssetType.MapEnts => L.MapEnts.Size,
        XAssetType.GfxWorld => L.GfxWorld.Size,
        XAssetType.LightDef => L.GfxLightDef.Size,
        XAssetType.Font => L.Font_s.Size,
        XAssetType.FontIcon => L.FontIcon.Size,
        XAssetType.MenuList => L.MenuList.Size,
        XAssetType.Menu => L.menuDef_t.Size,
        XAssetType.LocalizeEntry => L.LocalizeEntry.Size,
        XAssetType.Weapon => L.WeaponVariantDef.Size,
        XAssetType.Attachment => L.WeaponAttachment.Size,
        XAssetType.AttachmentUnique => L.WeaponAttachmentUnique.Size,
        XAssetType.WeaponCamo => L.WeaponCamo.Size,
        XAssetType.SndDriverGlobals => L.SndDriverGlobals.Size,
        XAssetType.Fx => L.FxEffectDef.Size,
        XAssetType.ImpactFx => L.FxImpactTable.Size,
        XAssetType.RawFile => L.RawFile.Size,
        XAssetType.StringTable => L.StringTable.Size,
        XAssetType.Leaderboard => L.LeaderboardDef.Size,
        XAssetType.XGlobals => L.XGlobals.Size,
        XAssetType.Ddl => L.ddlRoot_t.Size,
        XAssetType.Glasses => L.Glasses.Size,
        // Load_EmblemSet (00522440) streams a 0x3c-byte count/pointer form; the PDB's EmblemSet is the
        // expanded inline-array runtime type, so its size is not the zone's.
        XAssetType.EmblemSet => 0x3c,
        XAssetType.ScriptParseTree => L.ScriptParseTree.Size,
        XAssetType.KeyValuePairs => L.KeyValuePairs.Size,
        XAssetType.VehicleDef => L.VehicleDef.Size,
        XAssetType.MemoryBlock => L.MemoryBlock.Size,
        XAssetType.AddonMapEnts => L.AddonMapEnts.Size,
        XAssetType.Tracer => L.TracerDef.Size,
        XAssetType.SkinnedVerts => L.SkinnedVertsDef.Size,
        XAssetType.Qdb => L.Qdb.Size,
        XAssetType.Slug => L.Slug.Size,
        XAssetType.FootstepTable => L.FootstepTableDef.Size,
        XAssetType.FootstepFxTable => L.FootstepFXTableDef.Size,
        XAssetType.ZBarrier => L.ZBarrierDef.Size,
        _ => throw new ZoneMemoryException($"asset type {type} has no pool"),
    };

    public void Dispose()
    {
        lock (loadLock_)
        lock (hashCritSect_)
        {
        ClientAssetsShutdown();
        // Retail DB_ShutdownXAssets: every zone unloaded without defaults, then DB_FreeDefaultEntries.
        for (int z = zones_.Count - 1; z >= 0; --z)
            PackRegistry?.RemovePackfilesForZone(this, zoneNames_[zones_[z]].Name);
        foreach (int z in zones_)
            zoneNames_[z].Zone?.MarkUnloaded();
        zones_.Clear();
        textureLoads_.Clear();
        gumpMemory_?.FreeAll();
        gumpBlockZones_.Clear();
        Memory.Clear();
        }
    }
}
