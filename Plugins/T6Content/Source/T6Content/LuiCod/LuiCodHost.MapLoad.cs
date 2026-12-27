using System.Text;
using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's level-load transition, from the `map` / `devmap` server command to the first snapshot, transcribed
// from the decrypted t6mp image (every function's address in its banner; the reference's cl_map_client.cpp /
// sv_map_client.cpp / cl_scrn_client.cpp transcriptions were checked against it):
//
//   SV_Map_f (00891d30) -> SV_SpawnServer (004a13e0), its client statements in order:
//     Com_SyncThreads, CL_Map_SetupLoadScreen (00638700: DB_ReleaseXAssets, UI_SetLoadingScreenMaterial 004c50e0),
//     CL_MapLoading_SetupDevmap (0059c0b0: the local client, the offline stats wait, ui_mapname and the gametype),
//     CL_Map_FixupLocalClients (00601cd0), CL_AllocatePerLocalClientMemory (00651a50: Com_UnloadFrontEnd 0066cfd0 ->
//     LUI_CoD_FreeExtraFrontendMemory(1) -> LUI_CoD_Init(false)), CL_InitLoad (004dbd00: UI_SetMap 0069fc20),
//     CL_MapLoading (0046fdd0: CA_CHALLENGING), CL_ShutdownAll (006830f0: CL_ShutdownUI), CL_StartHunkUsers
//     (004316a0: CL_InitUI -> LUI_CoD_Init(true), which is not the front end now), Com_LoadLevelFastFiles (005b4790).
//   every client frame: SCR_DrawScreenField (007ee870): the connecting states run UI_DrawConnectScreen (006dc610:
//     ls_mapname / ls_maplocation / ls_gametype / ls_status) and LUI_CoD_Layout / Render; in game CL_CGameRendering
//     (007ee410) runs LUI_CoD_Layout / Render.
//   CL_FirstSnapshot (00503ad0): CA_ACTIVE and the LUI event "first_snapshot" (HUD_FirstSnapshot removes the
//     loading screen).
//
// The game server, the network connection, the cgame, the renderer and the sound system are the Ferrite engine's:
// the statements that belong to them are named where they occur and not run. The level travel itself (the level's
// zones, which Com_LoadLevelFastFiles queues on the database thread, and the world the game server spawns) is the
// host's (ILuiCodLevelHost), and the host reports the world's arrival (FirstSnapshot) and the load progress
// (LoadedFraction, DB_GetLoadedFraction).
// ============================================================================

/// <summary>The host's side of the client's level load (the engine's level travel).</summary>
internal interface ILuiCodLevelHost
{
    /// <summary>Com_LoadLevelFastFiles (t6mp 005b4790) and the game server's spawn of the level: the host loads the
    /// level's zones on its database thread and spawns the world. The front end is already unloaded.</summary>
    void LoadLevel(string mapName);

    /// <summary>The same hand-over with the admitted request Com_LoadLevelFastFiles reads (product, map and, in a
    /// Zombies session, the ui_zm_gamemodegroup overlay group of t6zm 0052c040). A host that composes zones itself must
    /// take this overload; the map-only overload is the MP hand-over.</summary>
    void LoadLevel(LuiCodLevelRequest request)
    {
        if (request.Product != T6ProductMode.Multiplayer)
            throw new InvalidOperationException($"This level host has no {request.Product} level composition owner.");
        LoadLevel(request.Map);
    }
}

/// <summary>The level request the client's Com_LoadLevelFastFiles admits, read from the client dvars when the batch is
/// built: the product (sSessionModeState bit 0x10), the physical map and gametype (g_gametype), and for Zombies the
/// overlay group (ui_zm_gamemodegroup) and start location (ui_zm_mapstartlocation). Carried unchanged across the
/// level travel to every zone/server consumer.</summary>
internal sealed record LuiCodLevelRequest(T6ProductMode Product, string Map, string Gametype,
    string? ZombiesGameModeGroup, string? ZombiesStartLocation);

internal sealed partial class LuiCodHost : ILuiCodServerCommands
{
    /// <summary>The level travel; null: `map` stops at Com_LoadLevelFastFiles with a loud trap.</summary>
    public ILuiCodLevelHost? LevelHost { get; set; }

    // ---- client globals of the transition (t6mp addresses) -----------------------------------------------------------

    readonly byte[] clsServername_ = new byte[0x100];              // cls.servername (011c7d8c)
    readonly byte[] uiMapName_ = new byte[0x40];                   // g_mapname of UI_SetMap (0294e0c8)
    readonly byte[] uiGameType_ = new byte[0x40];                  // UI_SetMap's gametype copy (02986300)
    bool hunkUsersStarted_;                                         // cls.hunkUsersStarted (011c7d88)
    int perLocalClientMemoryFlags_;                                 // 011c7d70: the flags of the last allocation

    // Client state the transition writes that no transcribed code reads (kept for the checks):
    // 02986374 (UI_SetMap's "show the loading screen menu" byte; no reader in t6mp), 029862b0 (ui_loadScreenMaterial;
    // read by the legacy owner draw 0089fcf0 only), sv_migrate (028a227c), com_errorPrintsCount (02562b3c),
    // g_waitingForServer / cl_serverLoadingMap / cl_waitingOnServerToLoadMap (011c3630 / 011c3632 / 011c3631).
    internal bool showLoadingScreenMenu_;
    internal uint uiLoadScreenMaterial_;
    internal int svMigrate_, comErrorPrintsCount_;
    internal bool waitingForServer_, serverLoadingMap_, waitingOnServerToLoadMap_;

    /// <summary>The map of the level load in progress (UI_SetMap's g_mapname), empty when none.</summary>
    public string LoadingMapName => CText(uiMapName_);

    static string CText(ReadOnlySpan<byte> s)
    {
        int n = s.IndexOf((byte)0);
        return Encoding.Latin1.GetString(n < 0 ? s : s[..n]);
    }

    static ReadOnlySpan<byte> CStrOf(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s : s.AsSpan(0, n);
    }

    static void Strncpyz(byte[] dest, ReadOnlySpan<byte> src, int size) => LuiCodSeam.I_strncpyz(dest, LuiCStr.Copy(src), size);

    // =================================================================================================================
    // SV_Map_f
    // =================================================================================================================

    // t6mp 00c8a6a0: mapRichPresenceInfo (16 bytes each: name +0, mapPack +8), the table Live_GetMapIndex walks.
    static readonly (string Name, int MapPack)[] s_mapRichPresenceInfo =
    [
        ("unknown_mp", 1), ("unknown_zm", 1), ("mp_carrier", 2), ("mp_dockside", 2), ("mp_drone", 2), ("mp_express", 2),
        ("mp_hijacked", 2), ("mp_la", 2), ("mp_meltdown", 2), ("mp_nightclub", 2), ("mp_overflow", 2), ("mp_raid", 2),
        ("mp_slums", 2), ("mp_socotra", 2), ("mp_turbine", 2), ("mp_village", 2), ("mp_nuketown_2020", 4),
        ("mp_downhill", 16), ("mp_hydro", 16), ("mp_mirage", 16), ("mp_skate", 16), ("mp_concert", 32), ("mp_magma", 32),
        ("mp_studio", 32), ("mp_vertigo", 32), ("mp_bridge", 64), ("mp_castaway", 64), ("mp_paintball", 64),
        ("mp_uplink", 64), ("mp_dig", 128), ("mp_frostbite", 128), ("mp_pod", 128), ("mp_takeoff", 128),
        ("zm_transit", 2), ("zm_nuked", 8), ("zm_highrise", 16), ("zm_transit_dr", 16), ("zm_prison", 32),
        ("zm_buried", 64), ("zm_tomb", 128),
    ];

    // t6mp 005e1340: Live_GetMapIndex(name): the first mapRichPresenceInfo entry whose name equals it (I_strcmp
    // 00555a80, case-sensitive), walking until an empty name; -1 when none.
    static int Live_GetMapIndex(ReadOnlySpan<byte> name)
    {
        for (int i = 0; i < s_mapRichPresenceInfo.Length; ++i)
        {
            if (name.SequenceEqual(Encoding.Latin1.GetBytes(s_mapRichPresenceInfo[i].Name)))
                return i;
        }
        return -1;
    }

    /// <summary>t6mp 005e1340 (Live_GetMapIndex) for the party code.</summary>
    internal static int Live_GetMapIndex_desc(ReadOnlySpan<byte> name) => Live_GetMapIndex(name);

    /// <summary>t6mp 00702230: mapRichPresenceInfo[index].mapPack.</summary>
    internal static int MapRichPresenceMapPack_desc(int index) => s_mapRichPresenceInfo[index].MapPack;

    // t6mp 00509ba0: Content_DoWeHaveContentPack(pack) over the content-pack registry (ContentPacks.cs).
    internal static bool Content_DoWeHaveContentPack_desc(int pack) => LuiCodContent.Content_DoWeHaveContentPack(pack);

    static bool Content_DoWeHaveContentPack(int pack) => LuiCodContent.Content_DoWeHaveContentPack(pack);

    // t6mp 00667ea0: FS_GetMapBaseName(mapname): a "maps/mp/" prefix (I_strncmp 006977b0, 8) is skipped; a name
    // ending "bsp" (I_stricmp of the last three characters) loses its last 7 (".d3dbsp"); the rest is copied to the
    // static buffer 02651528 with every '%' made '_'.
    static byte[] FS_GetMapBaseName(ReadOnlySpan<byte> mapname)
    {
        if (mapname.Length >= 8 && CRuntime.StrnICmp(mapname, "maps/mp/"u8, 8) == 0)
            mapname = mapname[8..];
        int length = mapname.Length;
        if (length >= 3 && CRuntime.StrnICmp(mapname[(length - 3)..], "bsp"u8, 0x7fffffff) == 0)
            length -= 7;
        byte[] name = mapname[..Math.Max(0, length)].ToArray();
        for (int i = 0; i < name.Length; ++i)
        {
            if (name[i] == '%')
                name[i] = (byte)'_';
        }
        return name;
    }

    // t6mp 0065af10 (descriptive): the zone of the map exists: Sys_DefaultInstallPath()\zone\all\<name>.ff when its
    // attributes can be read (GetFileAttributesA), else \zone\<language>\<name>.ff (005a9250: localization.language,
    // "english" on a dedicated server), then Stream_OpenFile(path, 1) (004d6c40) must open it.
    bool SV_Map_ZoneExists_desc(ReadOnlySpan<byte> zoneName)
    {
        string name = Encoding.Latin1.GetString(zoneName) + ".ff";
        string path = Path.Combine(db_.InstallRoot, "zone", "all", name);
        if (!File.Exists(path) && !Directory.Exists(path))
            path = Path.Combine(db_.InstallRoot, "zone", db_.Language, name);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // t6mp 005e43c0 / 00441060 on the `dedicated` dvar (02562bc0): its latched and current integers (0 on a client).
    int DedicatedLatched() => Dvars.Dvar_FindVar("dedicated"u8) is { } d ? d.Latched.Integer : 0;
    int DedicatedValue() => Dvars.Dvar_GetInt(Dvars.Dvar_FindVar("dedicated"u8));

    // ===========================================================================
    // t6mp 00891d30: SV_Map_f (the `map` and `devmap` server command; disassembly 00891d30..00891ed8) over
    // sv_cmd_args: argc <= 1 or an empty map: nothing. preloaded = argc > 2 && atoi(argv[2]) != 0; sv_migrate =
    // argc > 3 ? atoi(argv[3]) : 0; com_errorPrintsCount = 0; BG_ShutdownWeaponDefFiles (005b8930) and the two
    // weaponInfoSource resets (006afec0(1), 006afec0(2)). A `dedicated` dvar whose latched value differs re-issues the command behind two waits
    // (Cbuf_InsertText, never on a client). name = I_strlwr(FS_GetMapBaseName(map)) (0x40); a zone that does not
    // exist: nothing (silent). The map's content pack must be owned (Live_GetMapIndex, mapRichPresenceInfo.mapPack
    // 00702230, Content_DoWeHaveContentPack): else Com_Error(ERR_DROP, "PLATFORM_MISSINGMAP"). A demo recording is
    // ended (the port records none). '\\' and ':' become '/' (0059ac80), then SV_SpawnServer(0, name, preloaded,
    // sv_migrate).
    // ===========================================================================
    // t6zm 00890420 is this body byte for byte (t6zm_match t6mp 00891d30, 1.0): the Zombies product runs the same command.
    // The Zombies level composition is Com_LoadLevelFastFiles' (t6zm 0052c040, the host's LuiCodLevelRequest overload).
    void ILuiCodServerCommands.SV_Map_f(LuiCodCmd cmd)
    {
        int argc = cmd.SV_Cmd_Argc();
        if (argc <= 1)
            return;
        byte[] map = cmd.SV_Cmd_Argv(1).ToArray();
        if (map.Length == 0)
            return;
        bool preloaded = argc > 2 && LuiCodSeam.atoi(LuiCStr.Copy(cmd.SV_Cmd_Argv(2))) != 0;
        svMigrate_ = cmd.SV_Cmd_Argc() > 3 ? LuiCodSeam.atoi(LuiCStr.Copy(cmd.SV_Cmd_Argv(3))) : 0;
        comErrorPrintsCount_ = 0;                                               // 00891daf
        // 00891db9..00891dc7: every server start empties the weapon registry (bg_numWeapons and the table counts), so the
        // new game's G_SetupWeaponDef (00570370, gated on bg_numWeapons == 0) registers the weapons again against the
        // zones this level loads. Without it a second `map` in one process kept the previous level's registry.
        Engine.Weapons.BG_ShutdownWeaponDefFiles();                             // 005b8930
        Engine.Weapons.BG_ShutdownWeaponDefFilesOfSource_desc(1);               // 006afec0(1)
        Engine.Weapons.BG_ShutdownWeaponDefFilesOfSource_desc(2);               // 006afec0(2)
        if (DedicatedLatched() != DedicatedValue())
            throw new HksTrapException(0x00891dcc, "SV_Map_f: the `dedicated` dvar's latched value changed (a dedicated server's re-issue)");
        byte[] name = new byte[0x40];
        Strncpyz(name, FS_GetMapBaseName(map), 0x40);
        for (int i = 0; i < name.Length && name[i] != 0; ++i)
        {
            if (name[i] >= 'A' && name[i] <= 'Z')
                name[i] += 0x20;
        }
        var zone = CStrOf(name);
        if (!SV_Map_ZoneExists_desc(zone))
            return;
        int mapIndex = Live_GetMapIndex(zone);
        int mapPack = mapIndex < 0 ? 2 : s_mapRichPresenceInfo[mapIndex].MapPack;
        if (!Content_DoWeHaveContentPack(mapPack))
            Com_Error(1, "PLATFORM_MISSINGMAP");
        for (int i = 0; i < name.Length && name[i] != 0; ++i)
        {
            if (name[i] == '\\' || name[i] == ':')
                name[i] = (byte)'/';
        }
        SV_SpawnServer(0, CStrOf(name).ToArray(), preloaded);
    }

    // ===========================================================================
    // t6mp 004a13e0: SV_SpawnServer(controller, map, preloaded, migrate): its client statements, in order
    // (disassembly 004a13e0..004a1676). The server statements between them (the game module shutdown, the server
    // clear, the "loadingnewmap" notices, the Steam game server, the script and string systems, Com_Restart's hunk,
    // CM_LoadMap / Com_LoadWorld / the game VM after 004a167e) spawn the level in the Ferrite engine.
    // ===========================================================================
    void SV_SpawnServer(int controller, byte[] map, bool preloaded)
    {
        _ = controller;
        // 004a13ea Com_SyncThreads (0051c9f0): the render thread's and the server's syncs (no server runs yet).
        // 004a13ef 006a6b10 (a dword 024277b0 = 0), 004a13f9 004fb190 (online session only): not the client's.
        if (!preloaded)
        {
            // 004a1412 0063fcf0(1): fs_game's pure-check flag (the file system's).
            CL_Map_SetupLoadScreen_desc(map);                                   // 004a1418 00638700
        }
        // 004a1426..004a143c: the server's sv_running test and gametype registration (0053424f "g_gametype").
        if (!preloaded && DedicatedValue() == 0)
        {
            CL_MapLoading_SetupDevmap(map);                                     // 004a145c 0059c0b0
            T6WindowPump.Service();   // the `map` command is seconds of synchronous retail steps on the engine's thread (see T6WindowPump)
            CL_Map_FixupLocalClients_desc();                                    // 004a1462 00601cd0
        }
        CL_AllocatePerLocalClientMemory(3);                                     // 004a146d 00651a50(map, 3)
        T6WindowPump.Service();
        byte[] gametype = Dvars.Dvar_GetString(Dvars.Dvar_FindVar("g_gametype"u8)).ToArray();   // 004a148a 006f53a0(028fb840)
        if (!preloaded)
        {
            CL_InitLoad(map, gametype);                                         // 004a149e 004dbd00
            T6WindowPump.Service();
            // 004a14a6 00479b10: DB_SyncXAssets (the database thread's sync): the database is synchronous here.
        }
        // 004a14ab..004a14c4: Party_StopParty(&g_lobbyData) when a lobby runs that we do not host (no party in the port).
        // 004a14cc..004a15a2: R_BeginRemoteScreenUpdate, the server's state, sv_mapname = map (0047f0a0(028fb850)),
        // the Steam game server (005181a0), R_EndRemoteScreenUpdate.
        if (Dvars.Dvar_FindVar("mapname"u8) is { } mapname)
            Dvars.Dvar_SetStringFromSource(mapname, map);
        if (!preloaded)
        {
            CL_MapLoading(map);                                                 // 004a15ad 0046fdd0(map, 0)
            T6WindowPump.Service();
            CL_ShutdownAll();                                                   // 004a15bf 006830f0
            T6WindowPump.Service();
        }
        // 004a15c4..004a165f: the script / string systems, Com_Restart (005a5170), the server init, FS_Restart.
        if (!preloaded)
        {
            // 004a166a 00513bb0: when a local client has UI flag 2 (006566e0): CL_InitRenderer (the Ferrite renderer
            // runs), CL_StartHunkUsers (004316a0), SCR_UpdateScreen (the host paints every frame).
            if ((Engine.clientUIActiveFlags >> 1 & 1) != 0)
                CL_StartHunkUsers();
            T6WindowPump.Service();
            Com_LoadLevelFastFiles(map);                                        // 004a1670 005b4790
            // 004a1676 006029a0(map): an addon map (Com_IsAddonMap 0050c730: so_ / zo_) syncs the database again.
        }
        // 004a167e..: the server half (CM_LoadMap, the game VM) is the host's: it boots its server game for this request.
        serverSpawnRequest_ = Encoding.Latin1.GetString(CStrOf(map));
    }

    string? serverSpawnRequest_;

    /// <summary>SV_SpawnServer's client half ran for a map (the `map` / `devmap` command) and the host has not booted its
    /// server game for it yet: answers the map once. A lobby's START MATCH preloads the level first and issues the command
    /// only when the zones are loaded, so the level hand-over alone is not the server start.</summary>
    internal bool TakeServerSpawnRequest(out string map)
    {
        map = serverSpawnRequest_ ?? "";
        if (serverSpawnRequest_ is null)
            return false;
        serverSpawnRequest_ = null;
        return true;
    }

    // ===========================================================================
    // t6mp 007f4e50 [ESI = map, EDI = gametype]: the sv map preload PartyHost_StartMatch runs under useSvMapPreloading
    // (disassembly 007f4e50..007f4ee4). The map's content pack (Live_GetMapIndex 005e1340, mapRichPresenceInfo.mapPack
    // 00702230, Content_DoWeHaveContentPack 00509ba0) missing: Party_StopParty(&g_lobbyData, 0) (00657160) and
    // Com_Error(ERR_DROP, "PLATFORM_MISSINGMAP"). Then, ahead of the `map %s 1 %i` Party_RunFrame issues once the zones
    // are loaded, the statements SV_SpawnServer skips for a preloaded map: Com_SyncThreads (0051c9f0, the host's
    // threads), the local-client fix-up (00601cd0), CL_AllocatePerLocalClientMemory(map, 3) (00651a50), CL_InitLoad
    // (004dbd00), the load screen (00638700), the database sync (00479b10: synchronous here), the dev-zone reload
    // (005547b0: only after the dev command 007fd130, which the port has not), UI_SetMap (0069fc20), 00909e90 (empty),
    // CL_MapLoading(map, 0) (0046fdd0), CL_ShutdownAll (006830f0), Com_Restart (005a6170: the host's hunk / script
    // restart), CL_InitRenderer (0048b220: the Ferrite renderer runs), CL_StartHunkUsers (004316a0), 00909e90, and
    // 007f4e30(map): Com_LoadLevelFastFiles (005b4790) and the addon-map database sync (006029a0).
    // ===========================================================================
    void CL_Client_LevelLoadRestart_desc(byte[] map, byte[] gametype)
    {
        int mapIndex = Live_GetMapIndex(map);
        int mapPack = mapIndex < 0 ? 2 : s_mapRichPresenceInfo[mapIndex].MapPack;
        if (!Content_DoWeHaveContentPack(mapPack))
        {
            LuiCodParty.Party_StopParty(LuiCodParty.g_lobbyData, false);
            Com_Error(1, "PLATFORM_MISSINGMAP");
        }
        CL_Map_FixupLocalClients_desc();
        CL_AllocatePerLocalClientMemory(3);
        CL_InitLoad(map, gametype);
        CL_Map_SetupLoadScreen_desc(map);
        UI_SetMap(map, gametype);
        CL_MapLoading(map);
        CL_ShutdownAll();
        CL_StartHunkUsers();
        preloadStarted_ = true;
        Com_LoadLevelFastFiles(map);
    }


    // ===========================================================================
    // CL_Client_PartyPreloadMap_desc (dump 005524d0, recomp Game/Client/src/PC/cl_main_pc/cl_map_client.cpp:829-857; its only caller is CL_ConnectFromParty 005525a0 at
    // 0055274e under !sv_running && useMapPreloading, recomp Game/Client/src/ClientCore/cl_main.cpp:700-703): the party client starts loading the level before the server's
    // gamestate arrives, so CL_ParseGamestate finds the map's configStrings table. The content-pack check, the load screen, UI_SetMap, CL_ShutdownAll, CL_StartHunkUsers and
    // Com_LoadLevelFastFiles (+ the addon-map sync, the host's database) run as in the host preload above; unlike it no local-client fix-up, CL_InitLoad or CL_MapLoading.
    // NOT RETAIL: the sound fade-out push, Sys_SyncDatabase, Com_Restart, CL_InitRenderer and Com_InitDObj are the host's (as in CL_Client_LevelLoadRestart_desc).
    // ===========================================================================
    void CL_Client_PartyPreloadMap_desc(byte[] map, byte[] gametype)
    {
        int mapIndex = Live_GetMapIndex(map);
        int mapPack = mapIndex < 0 ? 2 : s_mapRichPresenceInfo[mapIndex].MapPack;
        if (!Content_DoWeHaveContentPack(mapPack))
        {
            LuiCodParty.Party_StopParty(LuiCodParty.g_lobbyData, false);
            Com_Error(1, "PLATFORM_MISSINGMAP");
        }
        // CL_ConnectFromParty 005525a0 sets CA_CONNECTING and the connect flags BEFORE this preload (cl_main.cpp:664-693). The port's party code preloads first and connects after
        // (the handshake must not wait on the load), so the connecting state the level's UI init reads (CL_StartHunkUsers -> LUI_CoD_Init decides "front end" by "every local client
        // disconnected") is put in place here; CL_ConnectToServer(fromParty) then keeps it and sets CUI flag 8.
        if (ConnectionState == 0)
        {
            ConnectionState = 5;                                                // CA_CHALLENGING, as CL_ConnectToServer sets it
            Engine.clientUIActiveFlags |= 4;
        }
        // The owner-frame cost of each step is logged (a step that blocks the owner thread stalls the party / connect pumps: heartbeats, the handshake): the load below runs on the
        // owner thread through the client's own level-load statements, as every `map` / `connect` level load of this port does. Which step it is, is in these lines.
        var total = System.Diagnostics.Stopwatch.StartNew();
        var step = System.Diagnostics.Stopwatch.StartNew();
        void Lap(string what)
        {
            Print?.Invoke($"T6 preload: {what} took {step.ElapsedMilliseconds} ms (total {total.ElapsedMilliseconds} ms)\n");
            T6WindowPump.Service();
            step.Restart();
        }
        CL_Map_SetupLoadScreen_desc(map);
        Lap("CL_Map_SetupLoadScreen (DB_ReleaseXAssets, load screen)");
        UI_SetMap(map, gametype);
        Lap("UI_SetMap");
        CL_ShutdownAll();
        Lap("CL_ShutdownAll");
        CL_StartHunkUsers();
        Lap("CL_StartHunkUsers");
        preloadStarted_ = true;
        partyPreloadedMap_ = Encoding.Latin1.GetString(map);
        Com_LoadLevelFastFiles(map);
        Lap("Com_LoadLevelFastFiles (the level hand-over: Engine.OpenLevel)");
    }
    /// <summary>The preload's zones were handed to the host (Com_LoadLevelFastFiles from 007f4e50).</summary>
    bool preloadStarted_;

    // t6mp 0055ee50 inverted: g_loadingAssets (012c6f1c) != 0. The level's zones are the host's (ILuiCodLevelHost.LoadLevel):
    // its load progress (DB_GetLoadedFraction) reaching 1 is DB_LoadXAssets finishing, g_loadingAssets back to 0.
    bool DB_LoadingAssets_desc()
    {
        if (!preloadStarted_)
            return false;
        float loaded = (LoadedFraction ?? throw new HksTrapException(0x0055ee50, "g_loadingAssets: the host provides no level load"))();
        if (loaded < 1.0f)
            return true;
        preloadStarted_ = false;
        return false;
    }

    // t6mp 005b4790: Com_LoadLevelFastFiles(map): the level's zone batch on the database thread, then (the
    // SV_SpawnServer statements after it) the world: the host's level travel.
    // 005b4809 (t6zm's client compile the same, outside its overlay arm): UI_SetLoadingScreenMaterial(map) after the
    // content-pack load-fastfile wait and before the zone list. Not cosmetic: CL_StartHunkUsers just created the in-game
    // LUI "HUD" menu, whose script runs Engine.PlayMenuMusic("") (patch_mp ui_mp/t6/hud.lua) and so stops the
    // mus_load_<map> music CL_Map_SetupLoadScreen started; this second call restarts it for the rest of the loading
    // screen, and CL_FirstSnapshot (00503afa) ends it.
    void Com_LoadLevelFastFiles(byte[] map)
    {
        var host = LevelHost ?? throw new HksTrapException(0x005b4790, "Com_LoadLevelFastFiles: the host provides no level travel");
        // 005b47a0..005b4806: Com_LoadCommonFastFile, then the wait that runs DB_LoadLoadFastfilesForNewContent while an
        // owned pack's <pack>_load fastfile is pending (not for ui_mp / ui_zm). It precedes the material below: a DLC
        // map's loadscreen_<map> lives in its pack's load fastfile, which a first load after boot has not mounted yet.
        if (CRuntime.StrnICmp(map, "ui_mp"u8, 0x7fffffff) != 0 && CRuntime.StrnICmp(map, "ui_zm"u8, 0x7fffffff) != 0)
        {
            var common = System.Diagnostics.Stopwatch.StartNew();
            db_.LoadLevelCommonAndContentPacks();
            if (common.ElapsedMilliseconds > 250)
                Print?.Invoke($"T6 level load: the common and content-pack zones took {common.ElapsedMilliseconds} ms on the owner thread\n");
        }
        UI_SetLoadingScreenMaterial(map);                                       // 005b4809 004c50e0
        string name = Encoding.Latin1.GetString(map);
        if (!ModeProfile.IsZombies)
        {
            host.LoadLevel(name);
            return;
        }
        // t6zm 0052c040: the session's Zombies bit selects the overlay arm; the group is Dvar_GetString(ui_zm_gamemodegroup)
        // at batch construction (0052c1c9). The request carries it, the gametype and the start location to the host.
        if ((Engine.sessionModeState & 0x10) == 0)
            throw new HksTrapException(0x0052c040, "Com_LoadLevelFastFiles: a Zombies product client without the Zombies session bit");
        string Text(string dvar) => Dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(dvar)) is { } d
            ? Encoding.Latin1.GetString(Dvars.Dvar_GetString(d)) : throw new HksTrapException(0x0052c040, $"Com_LoadLevelFastFiles: dvar {dvar} is not registered");
        host.LoadLevel(new LuiCodLevelRequest(T6ProductMode.Zombies, name, Text("g_gametype"),
            Text("ui_zm_gamemodegroup"), Text("ui_zm_mapstartlocation")));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00638700 (descriptive CL_Map_SetupLoadScreen_desc): unless `dedicated`: DB_ResetZoneSize(0) (005fdf90, the
    // database's zone-size statistics), DB_ReleaseXAssets (00461490), then UI_SetLoadingScreenMaterial(map) (tail
    // jump 004c50e0).
    // ---------------------------------------------------------------------------------------------------------------
    void CL_Map_SetupLoadScreen_desc(byte[] map)
    {
        if (DedicatedValue() != 0)
            return;
        db_.ReleaseXAssets();
        UI_SetLoadingScreenMaterial(map);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004c50e0: UI_SetLoadingScreenMaterial(map) (disassembly 004c50e0..004c519c): nothing when `dedicated`; an
    // empty map clears ui_loadScreenMaterial (029862b0). Otherwise material = Material_RegisterHandle(va("loadscreen_%s",
    // map), 0x27, 1, -1) (00734000); the load music Com_sprintf(0x40, map == "zm_nuked" (I_stricmp) ?
    // "mus_load_%s_patch" : "mus_load_%s", map) goes to SND_SetFrontendMusic (00461d80); ui_loadScreenMaterial =
    // material unless it is a default material (00733ed0) or the map is "frontend" (I_stricmp), which clear it.
    // ---------------------------------------------------------------------------------------------------------------
    void UI_SetLoadingScreenMaterial(byte[] map)
    {
        if (DedicatedValue() != 0)
            return;
        if (map.Length == 0)
        {
            uiLoadScreenMaterial_ = 0;
            return;
        }
        uint material = db_.FindXAssetHeader(Loader.XAssetType.Material, "loadscreen_" + Encoding.Latin1.GetString(map));
        byte[] music = new byte[0x40];
        bool nuked = CRuntime.StrnICmp(map, "zm_nuked"u8, 0x7fffffff) == 0;
        LuiCodSeam.Com_sprintf(music, 0x40, nuked ? "mus_load_%s_patch"u8 : "mus_load_%s"u8, HksPrintfArg.Str(map));
        Engine.SndSetFrontendMusic?.Invoke(CStrOf(music).ToArray());
        bool isDefault = db_.IsDefault(Loader.XAssetType.Material, "loadscreen_" + Encoding.Latin1.GetString(map));   // 00733ed0
        if (!isDefault && CRuntime.StrnICmp(map, "frontend"u8, 0x7fffffff) != 0)
            uiLoadScreenMaterial_ = material;
        else
            uiLoadScreenMaterial_ = 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0059c0b0 (descriptive CL_MapLoading_SetupDevmap): the map started without a lobby. Nothing in an online
    // session (0043e970: sSessionModeState bit 2), a system link session (Com_SessionMode_IsMode(1)) or game mode 2
    // (Com_GameMode_IsMode 005b44c0: 02560890 bit 2). 0042e800 is `xor al, al; ret` (the guest-account error never
    // fires). used = 005d5fa0() > 0 (the COMDAT "return 1"): Com_LocalClient_SetBeingUsed(0, used) (00548b80),
    // CL_SetLocalClientActive(0, used) (00554840), clientGameStates[0].controllerIndex = 0 (005bc840),
    // LiveStorage_WaitOnStats (005916e0(0)), Com_SessionMode_SetMode(1, 1) (00525b60: system link), then 0062b2d0(map).
    // ---------------------------------------------------------------------------------------------------------------
    /// <summary>Admit a local map without a lobby through the normal map-loading owner.
    /// Call within Enter(). Returns the actual stats-wait result, or null when a session/game gate skips setup.</summary>
    public bool? SetupLocalMapLoading(byte[] map) => CL_MapLoading_SetupDevmap(map);

    // ZM 00663f40 authenticates the same local/controller admission, stats wait (0062c0a0),
    // session mode 1 producer (0045f5e0), and signed-in private-session tail (0059d720).
    bool? CL_MapLoading_SetupDevmap(byte[] map)
    {
        if ((Engine.sessionModeState & 4) != 0)
            return null;
        if ((Engine.sessionModeState & 2) != 0)
            return null;
        if ((Engine.gameModeState & 4) != 0)
            return null;
        Com_LocalClient_SetBeingUsed(0, true);
        CL_SetLocalClientActive_desc(0, true);
        Engine.clientGameStates[0].controllerIndex = 0;
        bool statsAvailable = LiveStorage_WaitOnStats_desc(0);
        Com_SessionMode_SetMode(1, true);
        CL_Map_StartDevmapSession_desc(map);
        return statsAvailable;
    }

    // t6mp 00525b60: Com_SessionMode_SetMode(mode, set): an asserting print when the modes are locked (02562ac0,
    // Com_Error level 0), then bit `mode` of sSessionModeState set or cleared.
    void Com_SessionMode_SetMode(int mode, bool set)
    {
        if (set)
            Engine.sessionModeState |= 1 << mode;
        else
            Engine.sessionModeState &= ~(1 << mode);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005916e0 (descriptive LiveStorage_WaitOnStats_desc(controller)): true at once with G_ExitAfterConnectPaths.
    // Else timeout = waitOnStatsTimeout (02f626c0, registered 15) * 1000 (10000 without the dvar); while the controller
    // is not signed in to a Demonware lobby (00672f20) the Live connection is pumped (005f4330, 004cd410) until the
    // timeout passes: false. Offline the sign-in never happens (Demonware is out of scope), so retail's `devmap`
    // without a lobby waits the whole timeout on the main thread; the pumps are inert here (cl_live_base_client.cpp).
    // ---------------------------------------------------------------------------------------------------------------
    bool LiveStorage_WaitOnStats_desc(int controller)
    {
        if (LuiCodGamerProfile.G_ExitAfterConnectPaths())
            return true;
        var timeoutDvar = Dvars.Dvar_FindVar("waitOnStatsTimeout"u8);
        int timeout = timeoutDvar != null ? Dvars.Dvar_GetInt(timeoutDvar) * 1000 : 10000;
        int start = Sys_Milliseconds();
        while (!LiveIsSignedInToDemonwareLobby_desc(controller))
        {
            // 005f4330 / 004cd410: the Live user connection pump and the Live frame (inert offline). Retail spins
            // while real time passes; the port yields a millisecond per turn (Sys_Sleep: the real clock on a live
            // host, the frame clock headless).
            if (Sys_Milliseconds() - start > timeout)
                return false;
            ((Lui.ILuiEngine)this).Sys_Sleep(1);
        }
        // 00591753: signed in to the lobby: the wait for the stats. NOT RETAIL: the stats are the local profile, fetched with the
        // connection (LiveOnline.cs), so the wait ends with that flag.
        return Engine.liveStorageHaveAllStats;
    }

    // t6mp 00672f20 (descriptive): signInState 2, connectionState 10 and a connected Demonware lobby; offline false.
    bool LiveIsSignedInToDemonwareLobby_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x00672f20, $"s_winUserData[{controller}]: PC has one Live user record");
        return Engine.liveSignInState == 2 && Engine.liveConnectionState == 10 && Engine.demonwareLobbyConnected;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0062b2d0 (descriptive CL_Map_StartDevmapSession_desc(map)): nothing with G_ExitAfterConnectPaths or when
    // the primary controller is signed out (005cbd30: signInState 0). ui_mapname = map (0047f0a0(0294e0bc));
    // Com_GametypeSettings_SetGametype(Dvar_GetString(g_gametype 028fb840), 0, 0) (00488f40); then the private party:
    // Party_StartLocalPrivateParty(primary local client, 1) (00658850: returns at its Demonware gate offline,
    // cl_party_local.cpp), CL_Live_StartPartyHost(primary controller, 1) (0066caf0: hosts the offline lobby),
    // Party_Sleep(&g_lobbyData) (00477b10), the lobby flags' state 4 (012b0620; the anti-tamper probe 0099b560 is not
    // transcribed), Session_WaitOnSessionTasks(g_lobbyData.session) (00517f90) and party_playerCount (012a69e0) =
    // splitscreen_playerCount (011c364c).
    // ---------------------------------------------------------------------------------------------------------------
    void CL_Map_StartDevmapSession_desc(byte[] map)
    {
        if (LuiCodGamerProfile.G_ExitAfterConnectPaths())
            return;
        if (LuiCodSeam.LUI_CoD_T1Seam_LiveSigninState(LuiCodSeam.Com_ControllerIndexes_GetPrimary()) == 0)
            return;
        Dvars.Dvar_SetStringFromSource(Dvars.ui_mapname, map);
        Engine.GametypeSettings.Com_GametypeSettings_SetGametype(Dvars.Dvar_GetString(Dvars.Dvar_FindVar("g_gametype"u8)), false, false);
        Party_StartLocalPrivateParty_desc(Engine.primaryLocalClient);
        LuiCodParty.CL_Live_StartPartyHost(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), true);   // 0062b33b 0066caf0
        LuiCodParty.Party_Sleep(LuiCodParty.g_lobbyData);                                          // 0062b34b 00477b10
        var m = Memory;                                                                             // 0062b350: state 4
        byte flags = m.U8(LuiCodParty.g_lobbyData + 0x9620);
        if (flags != ((flags & 7) | 4))
            m.W8(LuiCodParty.g_lobbyData + 0x9620, (byte)((flags & 3) | 4));
        LuiCodParty.Session_WaitOnSessionTasksNow(m.U32(LuiCodParty.g_lobbyData));                  // 0062b386 00517f90
        Dvars.Dvar_SetIntFromSource(Dvars.Dvar_FindVar("party_playerCount"u8),                       // 0062b39f 004100c0
            Dvars.Dvar_GetInt(Dvars.splitscreen_playerCount), DvarSetSource.Internal);
    }

    // t6mp 00658850: Party_StartLocalPrivateParty(lcn, arg): a local client in use (Com_LocalClient_IsBeingUsed) ->
    // 007e8030(controller, 0x21, 0x221, arg), which returns at once while LUI blocks input (0304f7e5) or the controller
    // is not signed in to a Demonware lobby (00672f20): always offline.
    void Party_StartLocalPrivateParty_desc(int localClientNum)
    {
        if (localClientNum == -1 || !LuiCodSeam.Com_LocalClient_IsBeingUsed(localClientNum))
            return;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LiveIsSignedInToDemonwareLobby_desc(controller) && Engine.inputBlocked == 0)
            throw new HksTrapException(0x007e8053, "Party_StartPartyHost (online) is out of scope");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00601cd0 (descriptive CL_Map_FixupLocalClients_desc): 0050dcc0 (the sort of the used local clients: one on
    // PC), 00534d40 (clientGameStates[0] +4 = 0), then 005c5420: the local client's CUI active bit follows
    // Com_LocalClient_IsBeingUsed(0); clearing it while connected (connectionState >= 4) disconnects first (004a2ee0),
    // and splitscreen_playerCount (011c364c) = the bit.
    // ---------------------------------------------------------------------------------------------------------------
    void CL_Map_FixupLocalClients_desc()
    {
        Engine.clientGameStates[0].uiContextIndex = 0;
        bool used = LuiCodSeam.Com_LocalClient_IsBeingUsed(0);
        if (((Engine.clientUIActiveFlags & 1) != 0) == used)
            return;
        if (used)
        {
            Engine.clientUIActiveFlags |= 1;
        }
        else
        {
            if (ConnectionState >= 4)
                throw new HksTrapException(0x004a2ee0, "CL_Disconnect of a connected client is not transcribed yet");
            Engine.clientUIActiveFlags &= ~1;
        }
        Dvars.Dvar_SetIntFromSource(Dvars.splitscreen_playerCount, Engine.clientUIActiveFlags & 1, DvarSetSource.Internal);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00651a50: CL_AllocatePerLocalClientMemory(map, flags): with one local client, the same client count and the
    // same flags as the last allocation (011c7d70) it returns false and keeps the memory. Otherwise
    // AllocatePerLocalClientMemory (007ecc40): both of its paths first free the front end (Com_UnloadFrontEnd(1)
    // 0066cfd0, directly at 007ecc8b or from the free half 004f91b5), then allocate the client, cgame and server
    // arrays (the Ferrite world's; of them LUI reads only cgsArray's scene viewport, zero until the cgame sets it).
    // The front end's allocation (UI_SetActiveMenu's 00651a50(map, 0)) had flags 0.
    // ---------------------------------------------------------------------------------------------------------------
    // t6zm 005720a0 (t6mp 00651a50): the client count is party_maxplayers (18 during demo playback, 0058f7b0: never on
    // PC); an unchanged count with the same flags keeps the memory, else it is reallocated and com_maxclients = count.
    bool CL_AllocatePerLocalClientMemory(int flags)
    {
        Dvar comMaxClients = Dvars.Dvar_FindVar("com_maxclients"u8) ?? throw new HksTrapException(0x005720a0, "com_maxclients is not registered");
        int count = Dvars.Dvar_GetInt(Dvars.Dvar_FindVar("party_maxplayers"u8) ??
            throw new HksTrapException(0x005720a0, "party_maxplayers is not registered"));
        if (perLocalClientMemoryFlags_ == flags && Engine.sceneViewport != null && Dvars.Dvar_GetInt(comMaxClients) == count)
            return false;
        Com_UnloadFrontEnd(true);
        Engine.sceneViewport = new float[4];
        Engine.cgsArray = new LuiCodCgs();
        Engine.cgArray = new LuiCodCgame();
        Engine.ClearLegacyHudMenus();
        Engine.ResetLegacyUiMenus();
        perLocalClientMemoryFlags_ = flags;
        Dvars.Dvar_SetIntFromSource(comMaxClients, count, DvarSetSource.Internal);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0066cfd0: Com_UnloadFrontEnd(reinitLui) (disassembly 0066cfd0..0066d03e): the WebM playback stop (006052c0),
    // the Url_Load shutdown (0044e710) and LiveFileshare_Mem_Shutdown (none of which the port runs), 005c4c80(0)
    // (Menus_CloseAll, UI_SetActiveMenu(0, 0)), Com_GameMode_IsMode(5) (unused), DB_ReleaseXAssets and
    // DB_LoadXAssets({null, 0, 0x1e000000}) (XAssetDatabase.UnloadFrontEnd), R_UI3D_Shutdown (007386b0, LuiUi3d.cs),
    // LUI_CoD_FreeExtraFrontendMemory(reinitLui) (006a7640: LUI shut down,
    // "LUIExtra" freed, LUI_CoD_Init(false)), the WebM stop again and PMem_Free("WebM Playback").
    // ---------------------------------------------------------------------------------------------------------------
    void Com_UnloadFrontEnd(bool reinitLui)
    {
        UI_SetActiveMenu(0, 0);
        renderSink_.ForgetMaterials();
        db_.UnloadFrontEnd();
        Lui.Lui.R_UI3D_Shutdown();
        LuiCod.LUI_CoD_FreeExtraFrontendMemory(reinitLui);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004dbd00: CL_InitLoad(map, gametype): nothing unless a local client has UI flag 2. The primary local client
    // (006b40f0); CL_InitRenderer when the renderer is not started (the Ferrite renderer always is); com_expectedHunkUsage
    // (02562b34) = 0; UI_SetMap(map, gametype) (0069fc20); the primary client's connectionState = state < 6 ? 0 : 6;
    // SCR_UpdateScreen (tail jump 00647050; the host paints every frame).
    // ---------------------------------------------------------------------------------------------------------------
    void CL_InitLoad(byte[] map, byte[] gametype)
    {
        if ((Engine.clientUIActiveFlags >> 1 & 1) == 0)
            return;
        UI_SetMap(map, gametype);
        ConnectionState = ConnectionState < 6 ? 0 : 6;
    }

    // t6mp 0069fc20: UI_SetMap(map, gametype): both copied (I_strncpyz, 0x40) to g_mapname (0294e0c8) and 02986300;
    // 02986374 = *map != 0, and with a map 1 unless G_ExitAfterConnectPaths (0043b6d0).
    internal void UI_SetMap(byte[] map, byte[] gametype)
    {
        Strncpyz(uiMapName_, map, 0x40);
        Strncpyz(uiGameType_, gametype, 0x40);
        showLoadingScreenMenu_ = map.Length != 0 && !LuiCodGamerProfile.G_ExitAfterConnectPaths();
    }

    // ===========================================================================
    // t6mp 0046fdd0: CL_MapLoading(map, 0) (disassembly 0046fdd0..0046ff6a): nothing unless a local client has UI flag
    // 2. g_waitingForServer = 0; fs_game's pure flag (0063fcf0(0)); Con_Close(0) (the port has no console);
    // clientUIActives[0].flags &= ~0x40; keyCatchers = 0; CL_MapLoading_SetupDevmap(map) again; cl_serverLoadingMap =
    // 1. A connected (>= 6) active client already on "localhost" goes back to CA_CONNECTED; otherwise nextmap = "",
    // servername = "localhost", and an active client disconnects (004a2ee0), becomes active (00554840), closes the
    // menus (005c4c80: UI_SetActiveMenu(0, 0)), CA_CHALLENGING, flags |= 4, and starts connecting to the server
    // (connectTime -3000, qport, NET_StringToAdr, the session's host info, CL_CheckForResend: the engine's
    // connection). Then the sound fade-out (006adfc0, the sound system's).
    // ===========================================================================
    void CL_MapLoading(byte[] map)
    {
        if ((Engine.clientUIActiveFlags >> 1 & 1) == 0)
            return;
        waitingForServer_ = false;
        Engine.clientUIActiveFlags &= unchecked((int)0xffffffbf);
        Engine.keyCatchers = 0;
        CL_MapLoading_SetupDevmap(map);
        serverLoadingMap_ = true;
        bool localhost = CRuntime.StrnICmp(CStrOf(clsServername_), "localhost"u8, 0x7fffffff) == 0;
        if ((Engine.clientUIActiveFlags & 1) != 0)
            localhost = localhost && ConnectionState >= 6;
        if (localhost)
        {
            if ((Engine.clientUIActiveFlags & 1) != 0)
            {
                ConnectionState = 6;   // CA_CONNECTED; the connection's message and gamestate are cleared (the engine's)
                waitingOnServerToLoadMap_ = false;
            }
        }
        else
        {
            if (Dvars.Dvar_FindVar("nextmap"u8) is { } nextmap)
                Dvars.Dvar_SetStringFromSource(nextmap, ""u8);
            Array.Clear(clsServername_);
            Strncpyz(clsServername_, "localhost"u8, 0x100);
            if ((Engine.clientUIActiveFlags & 1) != 0)
            {
                CL_Disconnect_desc(0);
                CL_SetLocalClientActive_desc(0, true);
                UI_SetActiveMenu(0, 0);
                ConnectionState = 5;   // CA_CHALLENGING
                Engine.clientUIActiveFlags |= 4;
                waitingOnServerToLoadMap_ = false;
            }
        }
    }

    // t6mp 004a2ee0, offline listen-client route. Native audio/dynents, render
    // skeletons and transport allocations retire with their Ferrite world owners.
    // Online reliable disconnect/history/session upload is a separate source route.
    void CL_Disconnect_desc(int localClientNum)
    {
        if ((Engine.clientUIActiveFlags >> 1 & 1) == 0)
            return;
        if (localClientNum != 0)
            throw new HksTrapException(0x004a2ee0, "CL_Disconnect: additional local clients require their own session owners");
        // Online (O7), a connected client: retail sends the reliable "disconnect" (CL_AddReliableCommand + three CL_WritePacket) only when the party host is a dedicated server or
        // g_serverSession has a handle -- neither is a party-hosted listen match; the port's remote session sends its own disconnect (T6RemoteClientDriver.Disconnect / the session's
        // end). At the end (connectionState > 3, the Demonware lobby connected): CL_FinishMatchHistoryForController, CL_UploadStatsForController and GamerProfile_SaveChanges are
        // Demonware's (no service in the port: the local profile is the stats store). NOT RETAIL: those three are skipped.
        int previous = ConnectionState;
        ConnectionState = 0;
        Engine.clientMigrationState = 0; // CL_Disconnect resets CMSTATE_INACTIVE.
        if (previous > 3) Engine.keyCatchers &= 1;
        if (Dvars.Dvar_FindVar("sv_disableClientConsole"u8) is { } console)
            Dvars.Dvar_SetBoolFromSource(console, false, DvarSetSource.Internal);
        ResetClientInput(); // playersKb and gAttackEdgeDetected reset, after state transition
    }

    internal void ShutdownLocalMatch()
    {
        CL_Disconnect_desc(0);
        CL_ShutdownAll(); // source Com_ShutdownInternal: client UI/CG before server/free
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006830f0: CL_ShutdownAll: R_SyncRenderThread; CL_ShutdownHunkUsers inlined (0045bf00): Com_SyncThreads and,
    // when cls.hunkUsersStarted, CL_ShutdownUI (0052ba50), the cgame shutdown (005e8af0) and the file-share cache,
    // hunkUsersStarted = 0; then the renderer's shutdown when started (the Ferrite renderer stays up).
    // ---------------------------------------------------------------------------------------------------------------
    void CL_ShutdownAll()
    {
        Engine.ClearLegacyHudMenus();
        Engine.ResetLegacyUiMenus();
        if (!hunkUsersStarted_)
            return;
        CL_ShutdownUI();
        hunkUsersStarted_ = false;
    }

    // t6mp 0052ba50: CL_ShutdownUI: nothing unless cls.uiStarted. LUI_CoD_Shutdown (005fd790), Key_RemoveCatcher(primary,
    // -9) (00499410), 00524a30(0): Menus_CloseAll, the white material handle, UILocalVar_Shutdown (no legacy UI in the
    // port) and Key_ClearStates(0) (00618850 -> 004584b0); cls.uiStarted = 0.
    void CL_ShutdownUI()
    {
        if (!UiStarted)
            return;
        LuiCod.LUI_CoD_Shutdown();
        LuiCodSeam.LUI_CoD_T1Seam_ClearKeyCatchers(Engine.primaryLocalClient, unchecked((uint)-9));
        Key_ClearStates(0);
        UiStarted = false;
    }

    // t6mp 004584b0: Key_ClearStates(lcn): playerKeys[lcn].anyKeyDown = 0; every key that is down gets its release
    // through 0056c8a0(lcn, controller, key, 0, 0, 0), then down = repeats = 0.
    // CL_GamepadButtonEvent (recovered cl_gamepad.cpp 004d77c0) dispatches only its
    // explicit button cases to gamepad handling. Tab, Enter and Escape use CL_KeyEvent.
    void Key_ClearStates(int localClientNum)
    {
        anyKeyDown_ = 0;
        for (int key = 0; key < 0x100; ++key)
        {
            if (keyDown_[key] != 0)
            {
                if (key is >= 1 and <= 6 or >= 0xe and <= 0x17 or >= 0x1c and <= 0x1f)
                    throw new HksTrapException(0x0056c8d9, $"Key_ClearStates: the gamepad button {key} release is not transcribed");
                CL_KeyEvent(localClientNum, key, 0);
            }
            keyDown_[key] = 0;
            keyRepeats_[key] = 0;
        }
    }

    // t6mp 004316a0: CL_StartHunkUsers: nothing unless a local client has UI flag 2; CL_InitUI (005e05e0) when
    // cls.uiStarted is 0; cls.hunkUsersStarted = 1.
    void CL_StartHunkUsers()
    {
        if ((Engine.clientUIActiveFlags >> 1 & 1) == 0)
            return;
        if (!UiStarted)
            CL_InitUI();
        hunkUsersStarted_ = true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005e05e0: CL_InitUI: UI_InitOnceForAllClients (005010c0: the UI dvars and lists), 005a5630(0), under
    // critical section 0x28 LUI_CoD_Shutdown and LUI_CoD_Init(true) (the front end only with every local client
    // disconnected), DB_SyncXAssets, cls.uiStarted = 1, the remote screen update's LUI flag (007121f0 / 00712190).
    // ---------------------------------------------------------------------------------------------------------------
    void CL_InitUI()
    {
        Dvars.Boot(this, Dvars.CL_InitUI);
        RegisterConnectScreenDvars_desc();
        Sys_EnterCriticalSection(CRITSECT_LUI);
        try
        {
            LuiCod.LUI_CoD_Shutdown();
            LuiCod.LUI_CoD_Init(true);
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_LUI);
        }
        UiStarted = true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The connect screen's dvars (t6mp globals 029867c8 ls_gametype, 029867c4 ls_mapname, 029867ec ls_maplocation,
    // 029867d4 ls_demotitle, 02986800 ls_demoduration; UI_DrawConnectScreen writes them). t6mp registers them in a
    // function whose body is CEG-encrypted in the image (neither the dvar globals nor the name strings have a
    // plaintext reference), so the registrations are the PDB build's UI_RegisterDvars ones (Game/Client/Modules/
    // ui_main_mp.obj: string "" flags 0, ls_demoduration int 0 [0, 0x7fffffff] flags 0), at CL_InitUI.
    // ---------------------------------------------------------------------------------------------------------------
    void RegisterConnectScreenDvars_desc()
    {
        Dvars.ls_gametype = Dvars.Dvar_RegisterString("ls_gametype"u8, ""u8, 0, "");
        Dvars.ls_mapname = Dvars.Dvar_RegisterString("ls_mapname"u8, ""u8, 0, "");
        Dvars.ls_maplocation = Dvars.Dvar_RegisterString("ls_maplocation"u8, ""u8, 0, "");
        Dvars.ls_demotitle = Dvars.Dvar_RegisterString("ls_demotitle"u8, ""u8, 0, "");
        Dvars.Dvar_RegisterInt("ls_demoduration"u8, 0, 0, 0x7fffffff, 0, "");
    }

    // =================================================================================================================
    // The client frame's LUI
    // =================================================================================================================

    /// <summary>
    /// One client frame's LUI at <paramref name="realTimeMs"/>, as SCR_DrawScreenField (t6mp 007ee870) and, in game,
    /// CL_CGameRendering (007ee410) run it: the front end (CA_DISCONNECTED) UI_Refresh -> LUI_CoD_RunFrame; the
    /// connecting states (CA_CONNECTING .. CA_PRIMED) UI_Refresh (LUI_CoD_RunFrame only with every local client
    /// disconnected), UI_DrawConnectScreen, LUI_CoD_Layout, LUI_CoD_Render and the LUI garbage collection; CA_ACTIVE
    /// LUI_CoD_Layout, LUI_CoD_Render and the collection (and UI_Refresh with the legacy menu catcher 8).
    /// </summary>
    string? buildNumberLogged_;

    public void DrawScreenField(int realTimeMs)
    {
        clock_ = realTimeMs;
        using (Enter())
        {
            // 007ee870..007ee892: R_AddCmdProjectionSet2D (00711f80, bracketed), then the UI3D stack and the six
            // windows' command counters reset (00738710).
            Lui.Lui.R_AddCmdProjectionSet2D();
            Lui.Lui.R_UI3D_BeginFrame_desc();
            // 007ee8ad: UI_UpdateTime (00533a20): uiInfo.uiDC.realTime = cls.realtime (the frame time and the FPS
            // ring it also keeps are read only by legacy menus).
            Engine.uiDcRealTime = realTimeMs;
            switch (ConnectionState)
            {
                case 0:
                    Lui.Lui.SCR_ClearScreenBlack_desc();   // 007ee939: 007ee5d0 (then Sys_IsMainThread, result unused)
                    Lui.Lui.LUI_CoD_RunFrame(Engine.primaryLocalClient);
                    // UI_Refresh's tail (006af3e0 via UI_ShouldDrawBuildNumber): ui_drawBuildNumber && all local clients
                    // disconnected && CA_DISCONNECTED. Retail also needs the legacy menu count > 0; the port has no menus.
                    if (Dvars.Dvar_FindVar("ui_drawBuildNumber"u8) is { } drawBuild && Dvars.Dvar_GetBool(drawBuild) &&
                        LuiCod.lui_cod_CL_AllLocalClientsDisconnected())
                    {
                        // CL_SetupViewport (t6mp 004dfc60; recomp Game/Client/src/ClientCore/cl_main.cpp:3621): the front end's
                        // scrPlaceView[uiContext] is the whole display (ScrPlace_SetupFloatViewport(0, 0, displayWidth,
                        // displayHeight, false)). The port only set it inside the in-game hud pass, so in the front end
                        // scaleVirtualToReal stayed 0 and UI_DrawBuildNumber's `0 < scaleVirtualToReal.x * scale` test dropped the label.
                        HudViewEnvironment ??= new HostViewEnvironment(this);
                        LuiCodHudDraw.ViewEnvironment env = HudViewEnvironment.Get();
                        Engine.hudDraw.ScrPlace_SetupFloatViewport(Engine.hudDraw.scrPlaceView[0], env, 0.0f, 0.0f,
                            (float)env.DisplayWidth, (float)env.DisplayHeight, false);
                        string buildNumberNow = Engine.hudDraw.BuildNumberText();
                        if (buildNumberLogged_ != buildNumberNow)
                        {
                            buildNumberLogged_ = buildNumberNow;
                            LuiCodSeam.Print($"INFO: front-end version label (ui_drawBuildNumber, t6mp 006af3e0): \"{buildNumberNow}\"\n");
                        }
                        Engine.hudDraw.UI_DrawBuildNumber(Engine.primaryLocalClient);
                    }
                    break;
                case >= 4 and <= 9:
                    Lui.Lui.SCR_ClearScreenBlack_desc();   // 007ee945: 007ee5d0
                    if (LuiCod.lui_cod_CL_AllLocalClientsDisconnected())
                        Lui.Lui.LUI_CoD_RunFrame(Engine.primaryLocalClient);
                    UI_DrawConnectScreen(Engine.primaryLocalClient);
                    Lui.Lui.LUI_CoD_Layout(Engine.primaryLocalClient);
                    Lui.Lui.LUI_CoD_Render(Engine.primaryLocalClient);
                    Lui.Lui.LUI_CoD_QueueCollectGarbage_desc();
                    break;
                case 10:
                {
                    CG_ProcessSnapshots_desc(Engine.primaryLocalClient);
                    if (Engine.cgArray is { } frameCg)
                    {
                        LuiCod.CG_SetFrameTime_desc(frameCg);   // CG_DrawActiveFrame's clock (0055ca91..0055cb3b)
                        if (frameCg.nextSnap is { ps.pm_type: not 6 })
                            LuiCod.CG_CompassUpdatePlayers(Engine.primaryLocalClient, frameCg);   // CG_Draw2DInternal: CG_CompassUpdateActors (00425100)
                        LuiCod.CG_CompassUpdateRadar(Engine.primaryLocalClient, frameCg);   // CG_DrawActiveFrame 0055d568: 00483af0
                    }
                    LuiCod.CG_UpdateVisibilityBits_desc(Engine.primaryLocalClient);   // CG_DrawActiveFrame 0055d56e: 006ad2f0
                    // CG_DrawActiveFrame (t6zm 00542501): CG_UpdateFlameFX (007d76a0). Its demo arm (0042f9e0 / 0064f470:
                    // the playing demo's free-camera states 1 / 2) has no demo playback to read here.
                    if (Engine.demoPlaying)
                        throw new HksTrapException(0x0042f9e0, "CG_UpdateFlameFX: the demo playback camera state is not ported");
                    Engine.cgArray?.CG_UpdateFlameFX(demoFreeCamera: false);
                    Engine.cgArray?.CG_UpdateElectrifiedFX(demoFreeCamera: false);
                    Engine.cgArray?.CG_UpdateTransportedFX(demoFreeCamera: false);
                    CG_DrawHudElems_desc(Engine.primaryLocalClient);   // CG_DrawActive 0079b910 / 007ee549: the native 2D hud elem passes (LuiCodHost.Hud.cs)
                    Lui.Lui.LUI_CoD_Layout(Engine.primaryLocalClient);
                    Lui.Lui.LUI_CoD_Render(Engine.primaryLocalClient);
                    Lui.Lui.LUI_CoD_QueueCollectGarbage_desc();
                    if ((Engine.keyCatchers & 8) != 0 && LuiCod.lui_cod_CL_AllLocalClientsDisconnected())
                        Lui.Lui.LUI_CoD_RunFrame(Engine.primaryLocalClient);
                    break;
                }
                default:
                    throw new HksTrapException(0x007ee870, $"SCR_DrawScreenField: connection state {ConnectionState} (cinematic / logo) is not transcribed");
            }
            // 007ee9e3: R_UI3D_SetupBackendData(&frontEndDataOut->rbUI3D) (007388d0), the frame's last statement.
            Lui.Lui.R_UI3D_SetupBackendData();
        }
    }

    // ===========================================================================
    // t6mp 006dc610: UI_DrawConnectScreen(lcn) (disassembly 006dc610..006dc89a): CL_GetClientState (006f5b00:
    // connState, connectPacketCount, servername, messageString, areTexturesLoaded). ls_gametype = ls_mapname = "".
    // With a map (g_mapname): ls_gametype = the online playlist's gametype name (an online, non-private session
    // 0040ca80 that is not playing a demo; the party's playlist, not the port's) or UI_GetGameTypeDisplayNameCaps(
    // UI_SetMap's gametype, NULL) (00678cb0); ls_mapname = UI_GetMapDisplayNameCaps(g_mapname) (007043e0);
    // ls_maplocation = UI_SafeTranslateString(UI_GetMapLocationName(g_mapname)) (00519020, 005e8830); a playing demo
    // sets the demo dvars (the port plays none). The status: DB_GetLoadedFraction() >= 1.0 selects, by connState,
    // EXE_AWAITINGCONNECTION / EXE_AWAITINGCHALLENGE (with connectPacketCount, UI_ReplaceConversionInts 005df300),
    // EXE_AWAITINGGAMESTATE, EXE_UPLOADINGSTATS, EXE_AWAITINGHOST, and for CA_PRIMED EXE_AWAITINGHOST or
    // EXE_AWAITINGTEXTURES; below 1.0 none. ls_status = the status or "". Then 004937c0(lcn) (the demo HUD's).
    // ===========================================================================
    void UI_DrawConnectScreen(int localClientNum)
    {
        Dvars.Dvar_SetStringFromSource(Dvars.ls_gametype, ""u8);
        Dvars.Dvar_SetStringFromSource(Dvars.ls_mapname, ""u8);
        if (uiMapName_[0] == 0)
        {
            UI_DrawConnectScreen_Demo_desc(localClientNum);
            return;
        }
        bool onlinePlaylist = (Engine.sessionModeState & 4) != 0 && (Engine.sessionModeState & 8) == 0 && !Engine.demoPlaying;
        string? playlistGametype = onlinePlaylist ? LuiCodParty.Playlist_ConnectScreenGametype_desc() : null;   // O2b [I]: the lobby's playlist entry
        LuiCStr gametype = UiLists.UI_GetGameTypeDisplayNameCaps(
            LuiCStr.Copy(playlistGametype != null ? System.Text.Encoding.Latin1.GetBytes(playlistGametype) : CStrOf(uiGameType_)), LuiCStr.Null);
        Dvars.Dvar_SetStringFromSource(Dvars.ls_gametype, gametype.Bytes);
        Dvars.Dvar_SetStringFromSource(Dvars.ls_mapname, UiLists.UI_GetMapDisplayNameCaps(LuiCStr.Copy(CStrOf(uiMapName_))).Bytes);
        Dvars.Dvar_SetStringFromSource(Dvars.ls_maplocation,
            LuiCodSeam.UI_SafeTranslateString(UiLists.UI_GetMapLocationName(LuiCStr.Copy(CStrOf(uiMapName_)))).Bytes);
        if (Engine.demoPlaying)
            throw new HksTrapException(0x006dc6ee, "UI_DrawConnectScreen: the demo title / duration / author (demo playback) is not transcribed");
        // 006dc77b..006dc78a: fld1; fcompi -- DB_GetLoadedFraction() >= 1.0.
        bool loaded = (LoadedFraction ?? throw new HksTrapException(0x007057b0, "DB_GetLoadedFraction: the host provides no level load"))() >= 1.0f;
        LuiCStr status = LuiCStr.Null;
        if (loaded)
        {
            switch (ConnectionState)
            {
                case 4:
                    status = UI_ReplaceConversionInt(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("EXE_AWAITINGCONNECTION"u8)), ConnectPacketCount);
                    break;
                case 5:
                    status = UI_ReplaceConversionInt(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("EXE_AWAITINGCHALLENGE"u8)), ConnectPacketCount);
                    break;
                case 6:
                    status = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("EXE_AWAITINGGAMESTATE"u8));
                    break;
                case 7:
                    status = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("EXE_UPLOADINGSTATS"u8));
                    break;
                case 8:
                    status = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("EXE_AWAITINGHOST"u8));
                    break;
                case 9:
                    status = LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(AreTexturesLoaded ? "EXE_AWAITINGHOST"u8 : "EXE_AWAITINGTEXTURES"u8));
                    break;
            }
        }
        Dvars.Dvar_SetStringFromSource(Dvars.ls_status, status.IsNull ? ""u8 : status.Bytes);
        UI_DrawConnectScreen_Demo_desc(localClientNum);
    }

    // t6mp 004937c0 (the tail of UI_DrawConnectScreen): 00623a50 (a demo is playing) selects the demo HUD's arms;
    // otherwise 005b6110(lcn, 0) and 007a7450 (the demo information screen's state), which only a playing demo reads.
    void UI_DrawConnectScreen_Demo_desc(int localClientNum)
    {
        _ = localClientNum;
        if (Engine.demoPlaying)
            throw new HksTrapException(0x004937c0, "UI_DrawConnectScreen: the demo HUD state is not transcribed");
    }

    // t6mp 005df300: UI_ReplaceConversionInts(text, 1, value): the value as "%d" is argument 1 of the "&&n"
    // replacement into a 0x400-byte buffer (the body at 005df9b0 is UI_ReplaceConversions' over its own arguments,
    // then UI_FilterStringForButtonAnimation), returned through va("%s").
    static LuiCStr UI_ReplaceConversionInt(LuiCStr text, int value)
    {
        var args = new LUI_CoD_ConversionArguments { argCount = 1 };
        args.args[0] = LuiCStr.Copy(Encoding.Latin1.GetBytes(value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        byte[] output = new byte[0x400];
        LuiCodSeam.LUI_CoD_T0Seam_UI_ReplaceConversions(text, args, output, 0x400);
        return LuiCodSeam.va("%s"u8, HksPrintfArg.Str(CStrOf(output)));
    }

    /// <summary>clc.connectPacketCount (the connection's, 0 without a network connection).</summary>
    public int ConnectPacketCount { get; set; }

    /// <summary>cl->areTexturesLoaded (the CA_PRIMED texture wait, the renderer's).</summary>
    public bool AreTexturesLoaded { get; set; }

    // ===========================================================================
    // t6mp 00503ad0: CL_FirstSnapshot(lcn): nothing for a demo client (clc +0x54 bit 1). SND_SetFrontendMusic("")
    // (00461d80), 00619dc0 (the cgame's), connectionState = CA_ACTIVE (10), cl +0x2434c = 0, 005c4c80(lcn)
    // (UI_SetActiveMenu(lcn, 0)), the server time bookkeeping, 004f9dd0 / 0044c200 (the cgame's first snapshot).
    // controller = Com_LocalClient_GetControllerIndex(lcn); the LUI event "first_snapshot" on the controller's root
    // (0057bcc0) with {controller, activateDemoStartScreen, openHighlightStartScreen} (both false unless a demo plays:
    // 00510790, 0062c6b0, 0057b080, 0041e770); then 00408ca0(controller) and, for a demo, 007ffec0.
    // ===========================================================================
    /// <summary>The host's world became live: CL_FirstSnapshot for the local client.</summary>
    public void FirstSnapshot()
    {
        using (Enter())
        {
            int localClientNum = Engine.primaryLocalClient;
            // CL_InitCGame's CG_Init (before the first snapshot in retail): its dvar registrars (DvarCatalog.CgInit.g.cs:
            // the HUD, game message, FX and aim assist dvars among them). The port runs no CG_Init; the registrations
            // run here, where the cgame has been initialised in retail.
            // CL_InitCGame (cl_cgame_mp.obj): clientUIActives flags |= 0x10 before CG_Init, |= 0x20 (the cgame runs) after.
            Engine.clientUIActiveFlags |= 0x10;
            Dvars.CG_Init_RegisterDvars();
            // CL_FirstSnapshot follows the initial parsed snapshot. Pull the authoritative gamestate,
            // clientinfo and queued commands before compass parsing and the first_snapshot Lua event;
            // merely having a message in the feed does not populate cg.nextSnap.
            Engine.clientUIActiveFlags |= 0x20;
            // End-of-CG_Init modifier volumes precede CG_SetInitialSnapshot.
            // Capture the retained refdef even when gameplay's view owner has
            // not yet bound. Repeated CL_FirstSnapshot does not re-run CG_Init.
            var initializedCg = Engine.cgArray ?? throw new HksTrapException(0x0113f18c, "CG_Init has no allocated cgame");
            if (initializedCg.ModifierVolumesLifecycle.Latest is null)
                initializedCg.ModifierVolumesLifecycle.Capture(initializedCg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
            CG_ProcessSnapshots_desc(localClientNum, publishHud: false);
            Engine.LoadLegacyHudMenus();
            Engine.LoadLegacyIngameUiMenus();
            Engine.MountLegacyUiDisplayContexts();   // cgDC / uiDC over the menus just registered
            LuiCod.CG_NorthDirectionChanged_desc();   // the gamestate pass's compass north (00610e10: 006832e0)
            LuiCod.CG_ParseMinimap_desc();   // CG_Init's minimap (00610e16: 004959f0)
            Engine.SndSetFrontendMusic?.Invoke([]);
            ConnectionState = 10;
            UI_SetActiveMenu(localClientNum, 0);
            int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
            if (Engine.demoPlaying)
                throw new HksTrapException(0x00503b82, "CL_FirstSnapshot: the demo start screens are not transcribed");
            if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "first_snapshot"u8, LUI_luaVM) != 0)
            {
                LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
                LUI_SetTableBool("activateDemoStartScreen"u8, false, LUI_luaVM);
                LUI_SetTableBool("openHighlightStartScreen"u8, false, LUI_luaVM);
                LUI_EndEvent(LUI_luaVM);
            }
            // Retail executes initial reliable commands in the active cgame frame after CL_FirstSnapshot.
            // Preserve their complete sequence; no selective N/D replay or early menu publication.
            if (CgameSource is LuiCodCgameHudState hud)
                hud.ExecuteInitialSnapshotCommands(PublishInitialHud);
            else PublishInitialHud();
            // The source first_snapshot event creates consumers before reliable
            // commands. Owner-driven admission preserves that order, including
            // this final force refresh, without running native prediction in UI.
            void PublishInitialHud()
            {
                if (Engine.cgArray?.nextSnap != null)
                    LuiCod.CG_UpdateHUD(localClientNum, false);
                LuiCod.LUIX_HUD_UpdateGameTimer(controller);   // 00503c17: 00408ca0(controller)
            }
        }
    }

    // ===========================================================================
    // The cgame's snapshot transition as far as the LUI reads it (CL_CGameRendering -> CG_DrawActiveFrame's snapshot
    // processing, before the frame's LUI): the host's game (CgameSource) supplies its current snapshot into the
    // snapshot buffer nextSnap does not use. The T6 feed (LuiCodCgameHudState) runs CG_ProcessSnapshots itself at the
    // cg.time its gameplay owner's clock (T6ClientClock, CL_SetCGameTime) installed. For the initial snapshot of any
    // source the buffer becomes both cg.snap and cg.nextSnap and cg.time its serverTime (CG_SetInitialSnapshot). A
    // source with no client clock (GameStateCgameSource: a host game without the T6 network model) moves nextSnap to
    // snap on each new serverTime and presents at it (PORT-DIVERGENCE: cl.serverTime with a zero delay); each transition
    // runs the LUI HUD hook (00580110, from 00649ee1).
    // ===========================================================================
    void CG_ProcessSnapshots_desc(int localClientNum, bool publishHud = true)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.HudSnapshotsProcess);
        var cg = Engine.cgArray ?? throw new HksTrapException(0x0113f18c, "CL_CGameRendering: cgArray is NULL in game");
        var cgs = Engine.cgsArray ?? throw new HksTrapException(0x0113f168, "CL_CGameRendering: cgsArray is NULL in game");
        if (CgameSource == null)
            return;
        float[] sceneViewport = Engine.sceneViewport ?? throw new HksTrapException(0x0113f168, "CL_CGameRendering: cgsArray is NULL in game");
        CgameSource.GetSceneViewport(sceneViewport);
        // CG_SetView (t6mp 006112a4): cgs.viewAspect = viewParams.width * aspectRatioWindow / viewParams.height.
        cgs.viewAspect = sceneViewport[2] * Engine.aspectRatioWindow / sceneViewport[3];
        LuiCodSnapshot buffer = ReferenceEquals(cg.nextSnap, cg.activeSnapshots[0]) ? cg.activeSnapshots[1] : cg.activeSnapshots[0];
        cg.Unsourced.Clear();
        bool received = !publishHud && CgameSource is LuiCodCgameHudState initialHud
            ? initialHud.HydrateInitialSnapshot(buffer, cg, cgs)
            : CgameSource is LuiCodCgameHudState frameHud
                ? frameHud.GetSnapshotForFrame(buffer, cg, cgs)
                : CgameSource.GetSnapshot(buffer, cg, cgs);
        if (!received)
        {
            CgameSource.GetView(cg);
            return;
        }
        if (CgameSource is LuiCodCgameHudState && publishHud)
        {
            // The ordered source feed has installed and transitioned every
            // admitted snapshot before returning its final HUD state.
        }
        else if (cg.nextSnap == null || CgameSource is LuiCodCgameHudState)
        {
            // CG_SetInitialSnapshot (004996a0): snap = nextSnap = the snapshot, cg.time = its serverTime (the T6 feed
            // reaches here only for CL_FirstSnapshot's hydration of a new cgame).
            cg.snap = buffer;
            cg.nextSnap = buffer;
            cg.time = buffer.serverTime;
            cg.CG_SetFrameInterpolation();   // 00487e80: an empty span, 0
        }
        else if (buffer.serverTime != cg.nextSnap.serverTime && CgameSource is not LuiCodCgameHudState)
        {
            cg.snap = cg.nextSnap;
            cg.nextSnap = buffer;
            cg.time = buffer.serverTime;     // the clockless source's presentation time (see above)
            cg.CG_SetFrameInterpolation();
        }
        else
        {
            CgameSource.GetView(cg);
            return;   // the same snapshot again: no transition
        }
        cg.predictedPlayerState.CopyFrom(cg.nextSnap.ps);   // no prediction: the predicted state is the snapshot's
        CgameSource.GetView(cg);   // publish client prediction after the authoritative copy
        if (publishHud && CgameSource is not LuiCodCgameHudState) LuiCod.CG_UpdateHUD(localClientNum, false);
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>sGameModeState (t6mp 02560890): the game mode bits (Com_GameMode_IsMode 005b44c0). The MP front end
    /// and the level load the port runs set none (theater, local split screen and zombies modes set them).</summary>
    public int gameModeState;
}
