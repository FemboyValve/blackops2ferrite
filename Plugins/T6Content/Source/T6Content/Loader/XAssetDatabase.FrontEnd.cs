namespace T6.Content.Loader;

// The retail t6mp client's front-end zone management and the zone steps it shares with the level load
// (Docs/T6ZoneLoadOrder.md, "Front end"). Paths are relative to E:\GitHub\BlackOps2; CLM = Game/Client/Executable/
// modules/cl_main_pc/cl_map_client.cpp, CUI = Game/Client/Executable/modules/cl_ui_pc/cl_ui_client.cpp,
// CINIT = Game/Client/Executable/client_com_init.cpp.
public sealed partial class XAssetDatabase
{
    // g_zoneNames flags of the zone types the client tests (DB_IsZoneTypeLoaded).
    const uint CommonZoneFlags = 0x80;
    const uint LevelZoneFlags = 0x8000;
    const uint UiZoneFlags = 0x2000000;
    const uint PatchUiZoneFlags = 0x8000000;

    /// <summary>
    /// knownContentPackData[i].loadFastfileLoaded for i = 0..10 (t6mp 00d52dd0 + i * 0x90 + 0x8c): set once
    /// DB_LoadLoadFastfilesForNewContent has queued the pack's load fastfile. Index 0 has no name (the base game);
    /// indices 1..10 are <see cref="KnownContentPacks"/>.
    /// </summary>
    readonly bool[] contentPackLoadFastfileLoaded_ = new bool[KnownContentPacks.Count + 1];

    /// <summary>
    /// Com_InitCodeXAssets (server 0x00669d20, CIL32:1263): code_pre_gfx_mp (1); then DB_LoadGraphicsAssetsForPC
    /// (t6mp 005262a0, called from R_InitGfxDevice once CL_InitRenderer brings the device up, CINIT:1308; server
    /// 0x0052eaf0, REG:842): patch_mp (2) and code_post_gfx_mp (8) with their companions en_patch_mp (4) and
    /// en_code_post_gfx_mp (0x10). The zones a t6mp client has loaded before its first frame, below the front end.
    /// </summary>
    public void LoadMpStartupZones() => LoadStartupZones();

    public void LoadStartupZones()
    {
        if (zones_.Count != 0)
            throw new InvalidOperationException("the startup zones load into an empty database");
        LoadXAssets([ModeProfile.StartupZones[0]]);
        LoadXAssets([ModeProfile.StartupZones[1], ModeProfile.StartupZones[2]]);
    }

    /// <summary>
    /// The zone statements of t6mp 00649f20's client arm (CUI:452-485, CL_Client_InitFrontendXAssets_desc; inlined
    /// by Com_StartHunkUsers' 005efaf0 at 0088dfb0, and run by Com_Init at 00563bef when sv_mapname is empty):
    /// DB_LoadXAssets({null, 0, 0x1c400}) unloads the level zones (freeFlags normalised to 0x3ffc00: every zone
    /// of flags 0x400..0x200000, so the map (0x8000), faction (0x8000) and en_ level (0x10000) zones, not the
    /// resident 1..0x200 zones), then <see cref="InitFrontendXAssets"/>(true). Its other statements (per-local-client
    /// memory, "WebM Playback", LUI_CoD_AllocExtraFrontendMemory, UI3D) are not database state.
    /// </summary>
    public void LoadMpFrontEnd() => LoadFrontEnd();

    public void LoadFrontEnd()
    {
        LoadXAssets([new XZoneInfo(null, 0, 0x1c400)]);
        InitFrontendXAssets(true);
    }

    /// <summary>
    /// DB_InitFrontendXAssets (t6mp 0051f880, server 0x0052eb50, REG:650-679): one DB_LoadXAssets of
    /// {patch_ui_mp, 0x8000000, 0} and {ui_mp, 0x2000000, 0}; DB_LoadXAssets adds en_ui_mp (0x4000000, the
    /// localized companion of 0x2000000). 0x8000000 has no companion rule, so en_patch_ui_mp is never loaded. With
    /// <paramref name="clientFrontendOnly"/> false (the dedicated server's Com_Init arm) it then loads
    /// {common_mp, 0x80, 0}; every t6mp client caller passes true (0088dfb0 inlines it with 1).
    /// </summary>
    public void InitFrontendXAssets(bool clientFrontendOnly)
    {
        LoadXAssets(ModeProfile.FrontendZones);
        if (!clientFrontendOnly)
            LoadXAssets([new XZoneInfo("common" + CommonFastFileSuffix, CommonZoneFlags, 0)]);
    }

    /// <summary>
    /// The zone statements of Com_UnloadFrontEnd (t6mp 0066cfd0, CLM:193-231, Com_Client_UnloadFrontEnd; also inlined
    /// by Com_ShutdownInternal 0088d17c..0088d1dc): DB_ReleaseXAssets, then DB_LoadXAssets({null, 0, 0x1e000000}),
    /// whose freeFlags normalise to 0x1f800000 and so free patch_ui_mp (0x8000000), ui_mp (0x2000000) and en_ui_mp
    /// (0x4000000). Every level load runs it first: t6mp 007f4e50 -> CL_AllocatePerLocalClientMemory (00651a50) ->
    /// AllocatePerLocalClientMemory (007ecc40) calls it on both of its paths (007ecc84 and the free half 004f91b5).
    /// Its other statements (WebM, Url_Load, fileshare, Menus_CloseAll, UI_SetActiveMenu, R_UI3D_Shutdown,
    /// LUI_CoD_FreeExtraFrontendMemory) are not database state.
    /// </summary>
    public void UnloadFrontEnd()
    {
        ReleaseXAssets();
        LoadXAssets([new XZoneInfo(null, 0, 0x1e000000)]);
    }

    /// <summary>DB_IsZoneTypeLoaded (t6mp 0065be00, server 0x0052b070): a g_zoneNames slot of exactly these flags in
    /// state 2 or 3.</summary>
    public bool IsZoneTypeLoaded(uint zoneFlags) => AnyZoneSlot(zoneFlags, XZoneState.Loaded, XZoneState.Complete);

    /// <summary>The front end is loaded: DB_IsZoneTypeLoaded(0x2000000), Com_LoadLevelFastFiles' ui_mp test (CLM:674).</summary>
    public bool IsFrontEndLoaded => IsZoneTypeLoaded(UiZoneFlags);

    bool AnyZoneSlot(uint zoneFlags, XZoneState a, XZoneState b)
    {
        for (int i = 1; i < ZoneNameCount; ++i)
        {
            var zn = zoneNames_[i];
            if (zn.Flags == zoneFlags && (zn.State == a || zn.State == b))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Com_LoadCommonFastFile (t6mp 0088d0b0, statement for statement server 0x0066c4a0, CIL32:2306-2345): returns
    /// when a zone of flags 0x80 is loaded (state 2/3) or loading (state 1); otherwise DB_ResetZoneSize(0) (not
    /// modelled: load-progress accounting), DB_ReleaseXAssets and, unless DB_IsZoneTypeLoaded(0x80),
    /// DB_LoadXAssets({common_mp, 0x80, 0}), which adds en_common_mp (0x200) and common_patch_mp (0x100).
    /// </summary>
    public void LoadCommonFastFile()
    {
        if (AnyZoneSlot(CommonZoneFlags, XZoneState.Loaded, XZoneState.Complete) ||
            AnyZoneSlot(CommonZoneFlags, XZoneState.Loading, XZoneState.Loading))
            return;
        ReleaseXAssets();
        if (!IsZoneTypeLoaded(CommonZoneFlags))
            LoadXAssets([new XZoneInfo("common" + CommonFastFileSuffix, CommonZoneFlags, 0)]);
    }

    /// <summary>
    /// DB_LoadLoadFastfilesForNewContent (t6mp 00665a70, server 0x0052b200, REG:865-915): only once a zone of flags
    /// 0x80 is loaded and no level zone (0x8000) is loaded or loading, one DB_LoadXAssets of
    /// {&lt;pack&gt;_load_mp, 0x80, 0x80000000} for every enabled pack whose load fastfile was not loaded yet, in
    /// knownContentPackData order; each such pack is marked loaded. A pack that is not enabled stays unmarked and is
    /// tested again on the next call (db_registry.cpp:748). Enabled is <see cref="ContentPackEnabled"/>. A pack whose
    /// zone file is absent is queued and skipped by DB_TryLoadXFileInternal. Returns whether it queued anything.
    /// </summary>
    public bool LoadLoadFastfilesForNewContent()
    {
        if (!IsZoneTypeLoaded(CommonZoneFlags))
            return false;
        if (IsZoneTypeLoaded(LevelZoneFlags) || AnyZoneSlot(LevelZoneFlags, XZoneState.Loading, XZoneState.Loading))
            return false;
        var batch = new List<XZoneInfo>();
        for (int i = 0; i < contentPackLoadFastfileLoaded_.Length; ++i)
        {
            if (contentPackLoadFastfileLoaded_[i] || !IsIndexedContentPackEnabled(i))
                continue;
            // knownContentPackData[0] (the base game) has no name.
            if (i != 0)
                batch.Add(new XZoneInfo(KnownContentPacks[i - 1] + "_load" + CommonFastFileSuffix, CommonZoneFlags, 0x80000000));
            contentPackLoadFastfileLoaded_[i] = true;
        }
        if (batch.Count == 0)
            return false;
        LoadXAssets(batch);
        return true;
    }

    /// <summary>t6mp 0052bfc0 (CLM:629-643): an enabled content pack's load fastfile is still pending.</summary>
    public bool ContentLoadFastfilePending
    {
        get
        {
            for (int i = 0; i < contentPackLoadFastfileLoaded_.Length; ++i)
            {
                if (!contentPackLoadFastfileLoaded_[i] && IsIndexedContentPackEnabled(i))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Content_IsIndexedContentPackEnabled (t6mp 00421cf0) for knownContentPackData index 0..10 (0 is the base game,
    /// 1..10 are <see cref="KnownContentPacks"/>). Set by the client that owns the content-pack registry (its Steam
    /// ownership). Null means every pack is enabled, which is a dedicated process's answer
    /// (Content_IsPackInstalled: `dedicated` owns every pack). Tools and headless hosts without a registry get that.
    /// </summary>
    public Func<int, bool>? ContentPackEnabled { get; set; }

    bool IsIndexedContentPackEnabled(int index) => index == 0 || ContentPackEnabled?.Invoke(index) != false;

    /// <summary>
    /// The head of t6mp's client Com_LoadLevelFastFiles (005b4790, CLM:661-693) for a map name that is neither
    /// "ui_mp" nor "ui_zm": Com_LoadCommonFastFile, then the wait loop that runs DB_LoadLoadFastfilesForNewContent
    /// while a content pack's load fastfile is pending (the database here is synchronous, so one pass either loads
    /// every pending pack or cannot load any: that state never occurs in retail's level load, and is a loud error).
    /// When this loads zones, no level is loaded (DB_LoadLoadFastfilesForNewContent requires it), so the resident zone
    /// memory ends at the zone cursor. The client runs it in its Com_LoadLevelFastFiles before
    /// UI_SetLoadingScreenMaterial (005b4809), as retail does, so a DLC map's loadscreen_&lt;map&gt; (in
    /// &lt;pack&gt;_load) resolves on the first load; the level batch then finds nothing left to do.
    /// </summary>
    public void LoadLevelCommonAndContentPacks()
    {
        int zonesBefore = ZoneCount;
        LoadCommonFastFile();
        if (ContentLoadFastfilePending && !LoadLoadFastfilesForNewContent())
            throw new XAssetDatabaseException(
                "Com_LoadLevelFastFiles: a content pack load fastfile is pending while it cannot load (a level zone is loaded)");
        if (ZoneCount != zonesBefore && !IsZoneTypeLoaded(LevelZoneFlags))
            ResidentZoneMemoryEnd = zoneCursor_;
    }
}
