namespace T6.Content.Loader;

// The retail t6mp zone sequence up to a loaded multiplayer level (Docs/T6ZoneLoadOrder.md).
public sealed partial class XAssetDatabase
{
    /// <summary>
    /// knownContentPackData[1..10] names (server 0x00bcb660, ghidra_data_definitions.cpp:133071-133080), the order
    /// DB_LoadLoadFastfilesForNewContent walks.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownContentPacks =
        ["dlc0", "dlczm0", "dlc1", "dlc2", "dlc3", "dlc4", "dlc5", "dlc0dd", "seasonpass", "textures"];

    /// <summary>The zones <see cref="LoadMpResidentZones"/> keeps loaded (the map region starts above them).</summary>
    public uint ResidentZoneMemoryEnd { get; private set; }

    /// <summary>
    /// The multiplayer zones a retail t6mp client has resident before its first level, in load order:
    /// <list type="number">
    /// <item>Com_InitCodeXAssets (server 0x00669d20, CIL32:1263): code_pre_gfx_mp (1).</item>
    /// <item>DB_LoadGraphicsAssetsForPC (server 0x0052eaf0, REG:842): patch_mp (2), code_post_gfx_mp (8), plus the
    /// companions en_patch_mp (4) and en_code_post_gfx_mp (0x10).</item>
    /// <item>Com_LoadCommonFastFile (server 0x0066c4a0, CIL32:2306): DB_ReleaseXAssets, then common_mp (0x80) with
    /// en_common_mp (0x200) and common_patch_mp (0x100).</item>
    /// <item>DB_LoadLoadFastfilesForNewContent (server 0x0052b200, REG:865): &lt;pack&gt;_load_mp (0x80, freeFlags
    /// 0x80000000) for every <see cref="KnownContentPacks"/> entry; a pack whose zone file is absent is not owned and
    /// its load is skipped (DB_TryLoadXFileInternal).</item>
    /// </list>
    /// The front end (DB_InitFrontendXAssets: patch_ui_mp, ui_mp, en_ui_mp) is not loaded: a level load frees it
    /// again, and no MP map zone references it. A retail client boots differently (<see cref="LoadMpStartupZones"/>,
    /// then <see cref="LoadMpFrontEnd"/>; common_mp and the packs first load with the first level, see
    /// <see cref="LoadMpLevel"/>); the zone set a level sees is the same either way.
    /// </summary>
    public void LoadMpResidentZones()
    {
        if (zones_.Count != 0)
            throw new InvalidOperationException("the resident zones load into an empty database");
        LoadMpStartupZones();
        LoadCommonFastFile();
        LoadLoadFastfilesForNewContent();
        ResidentZoneMemoryEnd = zoneCursor_;
    }

    /// <summary>
    /// The team count of a default multiplayer gametype. Com_FactionLookup reads the gametype settings' teamCount
    /// (s_ddlStateCache[4], the value MatchRecorder records as "teamCount"); a value below 3 selects each team's
    /// faction from mp/mapsTable.csv, 3 or more the multiteam faction.
    /// </summary>
    public const int DefaultMpTeamCount = 2;

    const string MpMapsTable = "mp/mapsTable.csv";
    // Com_FactionLookup reads a map row's column 16 as the faction variant suffix ("snow", "wet", "sand", ...).
    const int MapsTableFactionSuffixColumn = 0x10;
    // Com_LoadLevelFastFiles formats each faction zone name into a 64-byte buffer (Com_sprintf).
    const int FactionZoneNameBufferSize = 64;

    /// <summary>
    /// A multiplayer level load, in t6mp's order (007f4e50 CL_Client_LevelLoadRestart_desc, cl_map_client.cpp:756-780):
    /// the front end is unloaded (<see cref="UnloadFrontEnd"/>, via AllocatePerLocalClientMemory), then
    /// CL_Map_SetupLoadScreen's DB_ReleaseXAssets (cl_map_client.cpp:583), then Com_LoadLevelFastFiles (client 005b4790):
    /// Com_LoadCommonFastFile and the content-pack wait (no-ops once the resident zones are loaded), then the batch
    /// it builds (server 0x0066c590, common.obj:809-941). The batch is {null, 0, 0xa000000}, then the level-shared
    /// zone {shared, 0x1000, 0} when level_dependencies.csv names one (Com_GetLevelSharedFastFile). For an addon map
    /// (Com_IsAddonMap: the <c>so_</c>/<c>zo_</c> prefixes) it continues {base, 0x8000, 0}, {map, 0x40000, 0} with no
    /// faction zones. For any other map it continues
    /// {map, 0x8000, 0x80018000} (freeing the previous level's 0x8000/0x10000 zones), then
    /// <c>faction_&lt;Com_FactionLookup(map, 1)&gt;_mp</c> and <c>faction_&lt;Com_FactionLookup(map, 2)&gt;_mp</c>
    /// (0x8000, freeFlags 0; see <see cref="MpFactionZones"/>). DB_LoadXAssets extends each 0x8000 zone with its
    /// <c>en_</c> companion (0x10000) and sorts the batch stably by flags, so the map loads first and the faction
    /// zones after it at the same priority (57): a definition they share with the map is swapped in and becomes the
    /// live one (DB_PostLoadXZone, equal priority, later zone wins). A zone missing on disk is skipped.
    /// </summary>
    /// <param name="teamCount">The gametype's team count (<see cref="DefaultMpTeamCount"/> for a default MP game).</param>
    public LoadedZone LoadMpLevel(string map, int teamCount = DefaultMpTeamCount)
    {
        if (ModeProfile.IsZombies)
            throw new InvalidOperationException("Use an explicit Zombies inspection request, not LoadMpLevel");
        ArgumentException.ThrowIfNullOrEmpty(map);
        UnloadFrontEnd();
        ReleaseXAssets();
        return LoadLevelFastFiles(map, teamCount);
    }

    /// <summary>
    /// Com_LoadLevelFastFiles (client 005b4790) alone: the level batch of <see cref="LoadMpLevel"/> without the steps
    /// the client's level-load transition runs before it on its own thread (Com_UnloadFrontEnd from
    /// CL_AllocatePerLocalClientMemory, CL_Map_SetupLoadScreen's DB_ReleaseXAssets). Its caller is the database thread:
    /// the UI thread keeps reading the registry while it runs.
    /// </summary>
    public LoadedZone LoadLevelFastFiles(string map, int teamCount = DefaultMpTeamCount)
    {
        if (ModeProfile.IsZombies)
            throw new InvalidOperationException("MP faction loading cannot load a Zombies level");
        ArgumentException.ThrowIfNullOrEmpty(map);
        LoadLevelCommonAndContentPacks();
        // common.cpp:838-877: {null, 0, 0xa000000}, the optional level-shared zone, then the addon map arm or the
        // map plus its faction zones.
        var batch = new List<XZoneInfo> { new(null, 0, 0xa000000) };
        if (LevelSharedFastFile(map) is { } shared)
            batch.Add(new(shared, 0x1000, 0));
        string levelZone = map;
        if (ComIsAddonMap(map, out string baseMap))
        {
            // common.cpp:849-858: {base, 0x8000, 0}, {map, 0x40000, 0}; no faction zones.
            batch.Add(new(baseMap, 0x8000, 0));
            batch.Add(new(map, 0x40000, 0));
            levelZone = baseMap;
        }
        else
        {
            batch.Add(new(map, 0x8000, 0x80018000));
            foreach (string faction in MpFactionZones(map, teamCount))
                batch.Add(new XZoneInfo(faction, 0x8000, 0));
        }
        LoadXAssets(batch);
        levelName_ = levelZone;
        return Zone(levelZone) ?? throw new XAssetDatabaseException($"level zone '{levelZone}' is not in zone/all");
    }

    string? levelName_;

    /// <summary>
    /// t6zm 0052c040 Com_LoadLevelFastFiles, the Zombies session arm (sSessionModeState bit 0x10): Com_LoadCommonFastFile
    /// and the content-pack wait (0052c06e..0052c0ad), then one DB_LoadXAssets batch {null, 0, 0xa000000}, the optional
    /// level-shared zone {shared, 0x1000, 0} (Com_GetLevelSharedFastFile 0088b6e0), and either an addon map
    /// (Com_IsAddonMap 005bed00: {base, 0x8000, 0}, {map, 0x40000, 0}) or {map, 0x8000, 0x80018000} followed, when the map
    /// is in the overlay whitelist (DB_ZoneLoadsOverlays 00429310, D40E2C), by
    /// {so_&lt;ui_zm_gamemodegroup&gt;_&lt;map&gt;, 0x40000, 0x80000000} (_snprintf 0x40). No MP faction zones. The
    /// loading-screen material and the tu6_startMovieEarly cinematic in that function are the client host's.
    /// GUMP areas are not part of this batch: authored client scripts request them at runtime (CL_LoadGump).
    /// </summary>
    public LoadedZone LoadZombiesLevelFastFiles(string map, string gameModeGroup)
    {
        if (!ModeProfile.IsZombies)
            throw new InvalidOperationException("The Zombies level batch requires the Zombies database profile");
        ArgumentException.ThrowIfNullOrEmpty(map);
        ArgumentNullException.ThrowIfNull(gameModeGroup);
        LoadLevelCommonAndContentPacks();
        var batch = new List<XZoneInfo> { new(null, 0, 0xa000000) };
        if (LevelSharedFastFile(map) is { } shared)
            batch.Add(new(shared, 0x1000, 0));
        string levelZone = map;
        if (ComIsAddonMap(map, out string? baseMap))
        {
            batch.Add(new(baseMap, 0x8000, 0));
            batch.Add(new(map, 0x40000, 0));
            levelZone = baseMap;
        }
        else
        {
            batch.Add(new(map, 0x8000, 0x80018000));
            if (ZombiesOverlayWhitelist.Contains(map, StringComparer.OrdinalIgnoreCase))
            {
                string overlay = $"so_{gameModeGroup}_{map}";
                if (overlay.Length >= 0x40)
                    throw new XAssetDatabaseException($"Overlay zone name '{overlay}' exceeds the original 64-byte _snprintf buffer");
                batch.Add(new(overlay, 0x40000, 0x80000000));
            }
        }
        LoadXAssets(batch);
        levelName_ = levelZone;
        return Zone(levelZone) ?? throw new XAssetDatabaseException($"level zone '{levelZone}' is not in zone/all");
    }

    // t6zm D40E2C: the DB_ZoneLoadsOverlays whitelist (I_stricmp, terminated by an empty name).
    static readonly string[] ZombiesOverlayWhitelist = ["zm_transit", "zm_prison", "zm_buried", "zm_tomb"];

    // t6zm 005bed00 Com_IsAddonMap over D58904 {"so_", 3, 1}, {"zo_", 3, 1}: a prefix match (I_strnicmp) with a '_' after
    // it; the base map is the text after that '_' unless the remainder already starts "mp_" / "zm_" (I_strnicmp, 3).
    static bool ComIsAddonMap(string map, out string baseMap)
    {
        baseMap = "";
        foreach (string prefix in (ReadOnlySpan<string>)["so_", "zo_"])
        {
            if (!map.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string rest = map[prefix.Length..];
            int underscore = rest.IndexOf('_');
            if (underscore < 0) continue;
            baseMap = rest.StartsWith("mp_", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("zm_", StringComparison.OrdinalIgnoreCase)
                ? rest : rest[(underscore + 1)..];
            return true;
        }
        return false;
    }

    /// <summary>Static inspection only: no server, scripts, player spawn or frontend travel.</summary>
    public LoadedZone LoadZombiesInspectionLevel(string map, string? group = null, string? location = null, string? gametype = null, bool allAreas = false)
    {
        if (!ModeProfile.IsZombies)
            throw new InvalidOperationException("Zombies inspection requires Zombies database and image owners");
        string? overlayName = ValidateZombiesInspectionRequest(map, group);
        ValidateZombiesInspectionAllAreas(map, location, gametype, allAreas);
        string? area = ZombiesInspectionArea(map, group, location, gametype);
        foreach (string required in new[] { map, map + "_patch", overlayName, area }.OfType<string>())
            if (!File.Exists(Path.Combine(installRoot_, "zone", "all", required + ".ff")))
                throw new FileNotFoundException($"Required Zombies inspection zone '{required}' is absent");
        LoadLevelCommonAndContentPacks();
        string? shared = LevelSharedFastFile(map);
        if (shared is not null && !File.Exists(Path.Combine(installRoot_, "zone", "all", shared + ".ff")))
            throw new FileNotFoundException($"Required shared zone '{shared}' is absent");
        UnloadFrontEnd();
        ReleaseXAssets();
        // A static viewer has no CL_AllocatePerLocalClientMemory owner. Retire its entire previous
        // inspection level explicitly, including lower-priority patches and shared/overlay companions.
        UnloadZombiesInspectionLevel();
        var batch = new List<XZoneInfo> { new(null, 0, 0xa000000) };
        if (shared is not null)
            batch.Add(new(shared, 0x1000, 0));
        batch.Add(new(map, 0x8000, 0x80018000));
        if (overlayName is not null)
            batch.Add(new(overlayName, 0x40000, 0x80000000));
        // t6zm 0052c0b8..0052c26d: shared, base, optional overlay; no MP factions.
        LoadXAssets(batch);
        // Static source snapshot of the CSC's single-area arm, not the four-slot runtime streamer.
        // t6zm DB_LoadGump 006c2ef5/006c2efd uses these allocation/free flags.
        if (area is not null)
        {
            LoadSelectedInspectionGump(area);
        }
        if (allAreas)
        {
            // Offline whole-world snapshot only: keep every authored area resident. This does not
            // emulate retail's four streaming slots, visibility masks or asynchronous notifications.
            var globals = Find(XAssetType.XGlobals, "xGlobalsSingleton");
            if (globals is null || globals.IsDefault || globals.DefiningZone != map)
                throw new InvalidDataException("Complete TranZit inspection requires the level's XGlobals owner");
            int count = Memory.I32(globals.Header + L.XGlobals.gumpsCount);
            int capacity = (L.XGlobals.bigestOverlaySize - L.XGlobals.gumps) / L.gump_info_t.Size;
            if (count <= 0 || count > capacity)
                throw new InvalidDataException("Invalid inline XGlobals GUMP count");
            var names = new List<string>();
            for (int i = 0; i < count; ++i)
            {
                uint entry = globals.Header + L.XGlobals.gumps + (uint)i * L.gump_info_t.Size;
                string name = Memory.CString(Memory.U32(entry + L.gump_info_t.name));
                if (name.StartsWith(map + "_gump_prealloc_", StringComparison.Ordinal)) continue;
                if (!name.StartsWith(map + "_gump_", StringComparison.Ordinal) ||
                    name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')) || names.Contains(name))
                    throw new InvalidDataException($"Invalid authored area '{name}'");
                if (!File.Exists(Path.Combine(installRoot_, "zone", "all", name + ".ff")))
                    throw new FileNotFoundException($"Required authored area '{name}' is absent");
                names.Add(name);
            }
            if (names.Count == 0) throw new InvalidDataException("No authored TranZit areas");
            // Authenticate the entire manifest before loading its first area. Ordinary zone memory
            // belongs to this inspection snapshot and UnloadZombiesInspectionLevel retires it.
            foreach (string name in names)
            {
                LoadXAssets([new(name, 0x200000, 0x80000000)]);
                if (Zone(name) is not { Complete: true })
                    throw new XAssetDatabaseException($"Authored area '{name}' was skipped or incomplete");
            }
            foreach (string name in names)
                foreach (var asset in Zone(name)!.Assets)
                {
                    var live = Find(asset.Type, asset.Name.TrimStart(','));
                    if (live is null || live.IsDefault)
                        throw new XAssetDatabaseException($"Authored area '{name}' requires unresolved {asset.Type} '{asset.Name}'");
                }
        }
        foreach (var loaded in Zones)
            foreach (string dependency in loaded.Depends)
                if (Zone(dependency) is null)
                    throw new XAssetDatabaseException($"Required dependency '{dependency}' of '{loaded.Name}' was skipped");
        levelName_ = map;
        return Zone(map) ?? throw new XAssetDatabaseException($"level zone '{map}' was not loaded");
    }

    internal static void ValidateZombiesInspectionAllAreas(string map, string? location, string? gametype, bool allAreas)
    {
        if (allAreas && (map != "zm_transit" || location is not null || gametype is not null))
            throw new ArgumentException("All-area inspection requires zm_transit with no gameplay location/gametype tuple");
    }

    /// <summary>Bounded, installed TranZit Survival tuples; initial CSC request, not gameplay admission.</summary>
    internal static string? ZombiesInspectionArea(string map, string? group, string? location, string? gametype)
    {
        if (location is null && gametype is null) return null;
        // Mounted maps/gametypes tables admit these three zstandard/zsurvival tuples.
        // clientscripts/mp/zm_transit_gump.csc's non-zclassic/non-zsurvival gametype arm
        // maps transit -> busstation and loads exactly one initial area in player slot zero.
        if (map != "zm_transit" || group != "zsurvival" || gametype != "zstandard" ||
            location is not ("transit" or "town" or "farm"))
            throw new ArgumentException("Selected-area inspection requires zm_transit/zstandard/zsurvival and location transit, town or farm");
        return "zm_transit_gump_" + (location == "transit" ? "busstation" : location);
    }

    internal static string? ValidateZombiesInspectionRequest(string map, string? group)
    {
        // Physical map names from t6zm's patch whitelist. Support/patch/GUMP zones are not worlds.
        if (!ZonePatchWhitelist.Contains(map, StringComparer.Ordinal) || !map.StartsWith("zm_", StringComparison.Ordinal))
            throw new ArgumentException($"Unsupported physical Zombies map '{map}'", nameof(map));
        bool overlay = map is "zm_transit" or "zm_prison" or "zm_buried" or "zm_tomb";
        if (overlay && (group is not ("zclassic" or "zsurvival" or "zencounter")))
            throw new ArgumentException($"'{map}' requires an explicit Zombies overlay group", nameof(group));
        if (!overlay && group is not null)
            throw new ArgumentException($"'{map}' does not load a group overlay", nameof(group));
        return overlay ? $"so_{group}_{map}" : null;
    }

    public void UnloadZombiesInspectionLevel()
    {
        if (!ModeProfile.IsZombies)
            throw new InvalidOperationException("Inspection retirement requires the Zombies profile");
        // Retire selected-area registry/pack references before its actual GUMP block backing.
        // All-area snapshots still own ordinary allocations; runtime slot sharing/PMem is separate.
        lock (loadLock_)
        lock (hashCritSect_)
        {
            if (gumpBlockZones_.Count != 0) FlushSourceGumps();
            var areas = zones_.Where(i => (zoneNames_[i].Flags & 0x200000) != 0).ToArray();
            foreach (int i in areas.Reverse()) UnloadXZoneInternal(i, true);
            if (areas.Length != 0)
            {
                FreeUnusedResources(false);
                for (int z = zones_.Count - 1; z >= 0; --z)
                    if ((zoneNames_[zones_[z]].Flags & 0x200000) != 0) UnloadXAssetsMemory(z);
            }
        }
        ReleaseXAssets();
        LoadXAssets([new(null, 0, 0x1000)]);
        levelName_ = null;
    }

    /// <summary>Mounted level_dependencies.csv; t6zm 0088b6e0 reads at most 16 pairs.</summary>
    public string? LevelSharedFastFile(string map)
    {
        var raw = new T6.Content.Ui.T6UiAssets(this).FindRawFile("level_dependencies.csv")
            ?? throw new XAssetDatabaseException("resident level_dependencies.csv is missing");
        string text = System.Text.Encoding.Latin1.GetString(raw.Bytes).TrimEnd('\0');
        if (text.Contains('"') || text.Contains(';'))
            throw new InvalidDataException("Invalid level_dependencies.csv");
        int count = 0;
        foreach (string line in text.Split('\n'))
        {
            string row = line.Trim();
            if (row.Length == 0 || row.StartsWith('/'))
                continue;
            string[] cells = row.Split(',');
            if (cells.Length != 2 || cells.Any(c => c.Trim().Length is 0 or > 63))
                throw new InvalidDataException($"Unsupported level dependency row '{row}'");
            if (++count > 16)
                break;
            if (cells[0].Trim().Equals(map, StringComparison.Ordinal))
                return cells[1].Trim();
        }
        return null;
    }

    /// <summary>The loaded level's map zone, or null.</summary>
    public LoadedZone? LevelZone => levelName_ is null ? null : Zone(levelName_);

    /// <summary>
    /// The faction zones Com_LoadLevelFastFiles adds to a multiplayer level batch, in batch order (team 1, team 2):
    /// <c>faction_%s_mp</c> of each non-null <see cref="FactionLookup"/> answer, formatted by Com_sprintf into a
    /// 64-byte buffer (MSVC _vsnprintf: a name longer than the buffer returns -1 and the team adds no zone; one exactly
    /// 64 characters long is cut to 63 by the terminator Com_sprintf writes). Resolved against the loaded database,
    /// as retail does before the batch loads (the previous level is still loaded then).
    /// </summary>
    public IReadOnlyList<string> MpFactionZones(string map, int teamCount = DefaultMpTeamCount)
    {
        var zones = new List<string>(2);
        for (int team = 1; team <= 2; ++team)
        {
            if (FactionLookup(map, team, teamCount) is not { } faction)
                continue;
            string name = "faction_" + faction + "_mp";
            if (name.Length > FactionZoneNameBufferSize)
                continue;
            zones.Add(name.Length == FactionZoneNameBufferSize ? name[..^1] : name);
        }
        return zones;
    }

    /// <summary>
    /// Com_FactionLookup (server 0x00663a90, CIL31:1774-1833) for a multiplayer session: with fewer than 3 teams, the
    /// map row's column <paramref name="team"/> of mp/mapsTable.csv, or the "default" row's when that is empty;
    /// with 3 or more, "multiteam" for team 1 and null for any other team. A non-empty column 16 of the map's row is
    /// then appended as "_&lt;suffix&gt;". The table is the live StringTable asset (StringTable_GetAsset_FastFile:
    /// DB_FindXAssetHeader); lookups are StringTable_Lookup / StringTable_LookupRowNumForValue over the table's
    /// hash-sorted cell index.
    /// </summary>
    public string? FactionLookup(string map, int team, int teamCount = DefaultMpTeamCount)
    {
        ArgumentNullException.ThrowIfNull(map);
        uint table = Find(XAssetType.StringTable, MpMapsTable)?.Header ??
            // DB_FindXAssetHeader(errorIfMissing) would hand back a default stub (a copy of mp/defaultStringTable.csv);
            // no retail MP install lacks the table, so that path is not modelled.
            throw new XAssetDatabaseException($"StringTable '{MpMapsTable}' is not registered by the loaded zones");
        string faction;
        if (teamCount < 3)
        {
            faction = StringTableLookup(table, 0, map, team);
            if (faction.Length == 0)
                faction = StringTableLookup(table, 0, "default", team);
        }
        else
        {
            if (team != 1)
                return null;
            faction = "multiteam";
        }
        int row = StringTableLookupRowNumForValue(table, 0, map);
        string suffix = StringTableCell(table, row, MapsTableFactionSuffixColumn);
        return suffix.Length == 0 ? faction : faction + "_" + suffix;
    }

    // StringTable_Lookup (server 0x006fb030): the value column of the first row whose comparison column matches, or "".
    string StringTableLookup(uint table, int comparisonColumn, string value, int valueColumn) =>
        StringTableCell(table, StringTableLookupRowNumForValue(table, comparisonColumn, value), valueColumn);

    // StringTable_GetColumnValueForRow (server 0x006fb000): "" outside the table or for a null cell string.
    string StringTableCell(uint table, int row, int column)
    {
        int columns = Memory.I32(table + L.StringTable.columnCount);
        int rows = Memory.I32(table + L.StringTable.rowCount);
        if (column >= columns || row >= rows || row < 0 || column < 0)
            return "";
        uint cell = Memory.U32(table + L.StringTable.values) + (uint)(columns * row + column) * L.StringTableCell.Size;
        uint text = Memory.U32(cell + L.StringTableCell.@string);
        return text == 0 ? "" : Memory.CString(text);
    }

    // StringTable_LookupRowNumForValue (server 0x006fad40): from StringTable_FirstHashIndex's lower bound of the value's
    // Com_HashString in the hash-sorted cellIndex, the first cell of that hash in the comparison column whose string
    // matches case-insensitively (I_strnicmp); -1 once the hash changes.
    int StringTableLookupRowNumForValue(uint table, int comparisonColumn, string value)
    {
        int columns = Memory.I32(table + L.StringTable.columnCount);
        if (columns == 0 || comparisonColumn >= columns)
            return -1;
        int hash = ComHashString(value);
        int total = Memory.I32(table + L.StringTable.rowCount) * columns;
        uint values = Memory.U32(table + L.StringTable.values);
        uint cellIndex = Memory.U32(table + L.StringTable.cellIndex);
        int CellHash(int index) => Memory.I32(values + (uint)index * L.StringTableCell.Size + L.StringTableCell.hash);
        int CellAt(int position) => Memory.I16(cellIndex + (uint)position * 2);

        // StringTable_FirstHashIndex (server 0x006fabd0).
        int low = 0, high = total;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (CellHash(CellAt(middle)) < hash)
                low = middle + 1;
            else
                high = middle;
        }
        for (int position = low; position < total; ++position)
        {
            int cell = CellAt(position);
            if (CellHash(cell) != hash)
                return -1;
            if (cell % columns != comparisonColumn)
                continue;
            uint text = Memory.U32(values + (uint)cell * L.StringTableCell.Size + L.StringTableCell.@string);
            if (text != 0 && AsciiEquals(value, Memory.CString(text)))
                return cell / columns;
        }
        return -1;
    }

    // Com_HashString (t6mp 0x004e4f90) with no length limit: h = h * 33 + tolower(c) from 5381 over the signed chars.
    internal static int ComHashString(string value)
    {
        int hash = 0x1505;
        foreach (char c in value)
        {
            int character = c is >= 'A' and <= 'Z' ? c + 0x20 : (sbyte)(byte)c;
            hash = unchecked(hash * 33 + character);
        }
        return hash;
    }
}
