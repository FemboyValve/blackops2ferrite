using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// sv_*: the server's half of SV_SpawnServer (t6mp 004a13e0 from 004a15c4; the client statements before and between
// them are the plugin's LuiCodHost.MapLoad.cs), the configstrings, the frame (SV_RunFrame) and the script system the
// retail boot creates. sv (sv_t, t6mp 028e5f48..) and svs (serverStatic_t, 0291b8f8..) are kept as the members the
// ported code reads.
// ============================================================================

internal enum serverState_t { SS_DEAD = 0, SS_LOADING = 1, SS_GAME = 2 }

internal sealed partial class T6ServerGame
{
    // ---- the script system (t6mp boot: SL_Init, Scr_Init, Scr_InitVariables of both instances, Scr_InitClassMap,
    //      Scr_VM_Init of the server instance) ----

    /// <summary>The memory tree and script strings (gScrMemTreePub / the string table: process-wide in retail; the host's T6ScriptProcess owns them, Scr_InitSystemBoot takes the references).</summary>
    public GscMemoryTree mt = null!;
    public GscStringList sl = null!;
    /// <summary>scr_const (t6mp 024e5588): GScr_LoadConsts fills it (G_InitGame).</summary>
    public readonly GscScrConst scr_const = new();
    /// <summary>The server script instance (SCRIPTINSTANCE_SERVER) and the client one (the cgame's, not run yet).</summary>
    public GscInstance inst = null!;
    public GscInstance clientInst = null!;
    GscScriptMemory scriptMemory_ = null!;
    /// <summary>The host process's script system owner (the client half reads it through IT6ClientScriptProcess).</summary>
    internal T6ScriptProcess ScriptProcess => env_.ScriptProcess;
    /// <summary>The host process's cgame globals (the CRT seed).</summary>
    internal T6CgameGlobals CgameGlobals => env_.CgameGlobals;
    T6ServerScriptHost scriptHost_ = null!;

    /// <summary>Host-side teardown of a whole server game object (not a retail routine: retail's game is the process): the game
    /// memory is unmapped and the script memory's regions leave the database's address space, so a new game can boot on the
    /// same database. The hud rig gives every suite a new game this way.</summary>
    internal void ReleaseHostResources()
    {
        RetireZBarrierPreloads();
        RetireServerScriptedAnimations();
        RetireZombieAnimStateDefs();
        RetireZombieAnimationTrees();
        ScriptProcess.ReleaseScriptMemory(scriptMemory_);   // only if this game's boot is still the process's (a later game on the host owns the new one)
        scriptMemory_ = null!;
        mem.Dispose();
    }

    /// <summary>The retail boot's script system (Com_Init: MT_Init / SL_Init (WinMain), Scr_Init 004336a0,
    /// Scr_InitVariables 00515480 per instance, Scr_InitClassMap, Scr_VM_Init 008f3db0 for the server instance).</summary>
    public void Scr_InitSystemBoot()
    {
        // MT_Init / SL_Init / the script memory / the canonical strings / the client instance are the process's (T6ScriptProcess).
        var process = ScriptProcess;
        process.Boot(Database, env_.StandinRoot, s => Com_Printf(0, s), scr_const, () => DvarBool("sv_running"));
        mt = process.mt;
        sl = process.sl;
        scriptMemory_ = process.scriptMemory;
        clientInst = process.clientInst;
        inst = process.CreateInstance(ScriptInstance.SCRIPTINSTANCE_SERVER);
        scriptHost_ = new T6ServerScriptHost(this, env_);
        // Com_Init initializes the client instance first (CL_InitOnceForAllClients),
        // then the server. Scr_Init owns the class map, VM and bInited together.
        // This host supplies the engine clock/dvars during boot; client entity
        // fields remain unavailable until the cgame binds its own host.
        GscVm.Attach(clientInst, scriptHost_, initializeVm: false);
        GscMain.Scr_Init(clientInst);
        GscVm.Attach(inst, scriptHost_, initializeVm: false);
        GscMain.Scr_Init(inst);
        GscBuiltinsCommon.Register();
        RegisterServerBuiltins();
    }

    // ---- sv_t / serverStatic_t ----

    public serverState_t sv_state;
    public int sv_restarting;
    /// <summary>sv.configstrings[0xaf6] (t6mp 028e67ac): script strings (MT type 0x13).</summary>
    public readonly ushort[] sv_configstrings = new ushort[0xaf6];
    public ushort sv_emptyConfigString;
    public byte[] sv_gametype = [];
    public int sv_checksumFeed;
    public int sv_levelTime;
    public int svs_time;
    public bool svs_initialized;
    bool gameInitialized;

    // ===== t6mp 00705200: SV_SetConfigstring(index, string) (server 0068d880) =====
    // Index 0..0xaf5 (else Com_Error(ERR_DROP, "SV_SetConfigstring: bad index %i\n")); nothing while the slot is empty
    // (0: before SV_SpawnServer); NULL is "". A different string: the old one released (lock xadd, 00536580 on the
    // last reference), the new one interned with SL_GetString (0x13; SL_GetLowercaseString from index 0x3f1). In game
    // (sv.state SS_GAME) or restarting, every client in state > 3 gets it as reliable server commands "%c %i %s":
    // 0x32 ('2') whole, or, when longer than 0x3fc - strlen("%i" of the index), split ('%' first, '&' middle, '\''
    // last) at pieces trimmed of trailing spaces.
    public void SV_SetConfigstring(int index, string? value)
    {
        if (index < 0 || index >= 0xaf6)
            throw Com_Error(1, $"SV_SetConfigstring: bad index {index}\n");
        ushort current = sv_configstrings[index];
        if (current == 0)
            return;
        byte[] bytes = B(value ?? "");
        if (sl.SL_ConvertToString(current).SequenceEqual(bytes))
            return;
        sl.SL_RemoveRefToString(current);
        sv_configstrings[index] = (ushort)(index >= 0x3f1
            ? sl.SL_GetLowercaseString(Z(value ?? ""), 0, 0x13)
            : sl.SL_GetString(Z(value ?? ""), 0, 0x13));
        if (sv_state != serverState_t.SS_GAME && sv_restarting == 0)
            return;
        int maxLen = 0x3fc - index.ToString().Length;
        for (int c = 0; c < svs_clients.Length; ++c)
        {
            client_t cl = svs_clients[c];
            if (cl.state <= 3)
                continue;
            if (bytes.Length <= maxLen)
            {
                SV_SendServerCommand(cl, 1, $"{(char)0x32} {index} {S(bytes)}");
                continue;
            }
            throw Trap(0x00705379, "SV_SetConfigstring: a configstring longer than one server command (the split path)");
        }
    }

    // ===== t6mp 0055a9a0: SV_GetConfigstring(index, buffer, size) (server 0068db50) =====
    public string SV_GetConfigstring(int index)
    {
        if (index < 0 || index >= 0xaf6)
            throw Com_Error(1, $"SV_GetConfigstring: bad index {index}\n");
        ushort s = sv_configstrings[index];
        return s == 0 ? "" : S(sl.SL_ConvertToString(s));
    }

    // ---- clients ----

    /// <summary>client_t (0x4e180 each; svs.clients t6mp [0291c0c0]): the members the ported code reads.</summary>
    internal sealed class client_t
    {
        /// <summary>header.state: 0 free, 1 zombie, 2 connected, 3 primed, 4 active (clientConnectState_t).</summary>
        public int state;
        public bool bIsTestClient;
        /// <summary>Native client_t +558c, populated by SV_ClientEnterWorld.</summary>
        internal uint gameEntity;
        // Retail client_t + 0x558c is the client's gentity (SV_ClientEnterWorld 00631baa); the bot wrappers read its s.number,
        // which is the slot. The managed port indexes level.bots by the physical slot ((client - svs.clients)/0x4e180), so no
        // synthetic bot index is stored here.
        /// <summary>client_t + 0x40288: the client joined as a split-screen player (issplitscreen 00825330, isplayeronsamemachine 008253d0).</summary>
        public bool bIsSplitscreenClient;
        public int scriptId;
        public byte[] name = new byte[32];
        /// <summary>The reliable server commands not yet delivered (the client's netchan).</summary>
        public readonly List<string> reliableCommands = [];
        public int gamestateMessageNum;
        /// <summary>client_t.reliableSequence: how many reliable server commands have been queued for this client.</summary>
        public int reliableSequence;
        /// <summary>userinfo (client_t + 0x730): \key\value pairs.</summary>
        public string userinfo = "";
        /// <summary>NET_IsLocalAddress(netchan.remoteAddress) (loopback or the local machine).</summary>
        public bool isLocalAddress;
        /// <summary>client_t.lastUsercmd, as the managed usercmd the transport delivered.</summary>
        public T6UserCmd lastCmd = new();
        public int nextSnapshotTime, lastSnapshotTime = -1;
        internal readonly T6ClientLatency latency = new();

        /// <summary>memset(client, 0, 0x4e180) of SV_DirectConnect.</summary>
        public void Reset()
        {
            state = 0;
            bIsTestClient = false;
            gameEntity = 0;
            bIsSplitscreenClient = false;
            scriptId = 0;
            Array.Clear(name);
            reliableCommands.Clear();
            gamestateMessageNum = 0;
            reliableSequence = 0;
            userinfo = "";
            isLocalAddress = false;
            lastCmd = new();
            nextSnapshotTime = 0;
            lastSnapshotTime = -1;
            latency.Reset();
        }
    }

    public readonly client_t[] svs_clients = [.. Enumerable.Range(0, T6GameMemory.MAX_CLIENTS).Select(_ => new client_t())];

    // ===== t6mp 00624fe0: SV_SendServerCommand(cl, type, fmt, ...) (server 00691860) =====
    // One client, or every client in state >= 2 (cl NULL). The port queues the text on the client's reliable stream;
    // the transport delivers it with the next snapshot (the loopback netchan).
    public void SV_SendServerCommand(client_t? cl, int type, string text)
    {
        _ = type;
        if (cl != null)
        {
            cl.reliableCommands.Add(text);
            ++cl.reliableSequence;
            return;
        }
        foreach (client_t c in svs_clients)
        {
            if (c.state < 2)
                continue;
            c.reliableCommands.Add(text);
            ++c.reliableSequence;
        }
    }

    // ===== t6mp 004a13e0 from 004a15c4: SV_SpawnServer's server statements (server 0068e340) =====
    // (map, the level's zones loaded.) The client statements before (up to Com_LoadLevelFastFiles) ran in the client's
    // transition; these follow once the zones are in (retail's CM_LoadMap waits for them). In t6mp order:
    /// <summary>The map the server loaded (sv_mapname).</summary>
    public string MapName { get; private set; } = "";

    public void SV_SpawnServer(string mapname, bool preloaded, int migrate)
    {
        bool wasRunning = svs_initialized;
        sv_state = serverState_t.SS_DEAD;
        if (gameInitialized)
        {
            G_ShutdownGame(complete: true);
            gameInitialized = false;
        }
        SV_ClearServer();
        MapName = mapname;
        _ = migrate;
        // 004a15c4 00415330 / 004a15c9 0055f5b0: the server's thread sync and state (Com_SyncThreads).
        // 004a15d2 005a6170 (not preloaded): Com_Restart's hunk / script restart -- nothing is loaded yet on a first map.
        // 004a15d7: com_sv_running was false (SV_Startup) or true (SV_ChangeMaxClients 005bde90).
        if (!wasRunning)
            SV_Startup();
        else
            SV_ChangeMaxClients();
        // 004a1606..004a1613: sv_privateClientsForClients = the private slot count (00968300).
        PortOmitted(0x00968300, "sv_privateClientsForClients", "the party's private slot count (no party in the port)");
        // 004a1618: I_strncpyz(sv.gametype, gametype, 0x40).
        sv_gametype = DvarString("g_gametype");
        // 004a1625..004a164f: G_srand(timeGetTime()), sv.checksumFeed = (G_rand() << 16) ^ G_rand() ^ Sys_Milliseconds().
        GscRandom.G_srand(env_.timeGetTime());
        int r0 = GscRandom.G_rand();                                                // 004a1633 004b2dd0
        int r1 = GscRandom.G_rand();
        sv_checksumFeed = ((r0 << 16) ^ r1) ^ env_.Sys_Milliseconds();
        // 004a1658..004a167b (not preloaded): FS_Restart, the renderer / hunk users, Com_LoadLevelFastFiles: the client's.
        // 004a167e..004a16be: zm_highrise_load (a zombies loading movie).
        // 004a16c1 00712070: R_BeginRemoteScreenUpdate (the renderer's).
        // 004a16c6..004a16fd: sv.emptyConfigString and every configstring = SL_GetString("", 0, 0x13).
        sv_emptyConfigString = (ushort)sl.SL_GetString(Z(""), 0, 0x13);
        for (int i = 0; i < sv_configstrings.Length; ++i)
            sv_configstrings[i] = (ushort)sl.SL_GetString(Z(""), 0, 0x13);
        // 004a16ff..004a1741: the snapshot ring counters (svs.nextSnapshotEntities ...) = 0.
        // 004a1747 00479b50: the server's events; 004a1752: svs.snapFlagServerBit ^= 4.
        // 004a1759: nextmap = "map_restart"; 004a1764: cl_paused 0.
        Dvars.Dvar_SetStringFromSource(Dvar("nextmap"), "map_restart"u8);
        // 004a1771..004a1792: "maps/mp/%s.d3dbsp" (006ad120 Com_GetBspFilename): CM_LoadMapData_FastFile (005ce5b0),
        // CM_InitAllThreadData / Com_LoadWorld_FastFile (00453da0): the collision map and the world are the level's
        // (the provider's t6.clipmap for pmove; the entity string is read from the clipMap below).
        // 004a1797..004a17f3: the addon-map overlay (zombies / so_ maps).
        // 004a17f9 004620a0 G_OnlyConnectingPaths, 004a17fe 00597a90 CM_ClearWorld + CM_LinkAllStaticModels.
        CM_ClearWorld();                                                                        // 004a17fe 00597a90 (GSvSectors.cs)
        // 004a1803: sv_mapcrc = cm.checksum; 004a1814..004a1832: sv_serverId_value = (byte)(value + 0x10), + 0x10 again
        // when its high nibble is 0.
        sv_serverId = (byte)(sv_serverId + 0x10);
        if ((sv_serverId & 0xf0) == 0)
            sv_serverId += 0x10;
        // 004a1838: sv.start_frameTime = com_frameTime; 004a183e: sv.state = SS_LOADING.
        sv_state = serverState_t.SS_LOADING;
        // 004a1848..004a1881: G_ExitAfterConnectPaths / skinnedVerts; 004a1884..004a18b2: configStrings_%s.csv
        // (StringTable_GetAsset_FastFile 00664690 / 00500d70), Live_SetCurrentMapname (004fe4e0).
        // 004a18c0 004a1fb0(migrate): the Live session (server-side matchmaking) -- no online session in the port.
        // 004a18c8..004a1950: the online session start (Session_StartHost) when online.
        // 004a1953..004a197d: sv_hostname = the first signed-in controller's gamertag.
        // 004a1980 00667c60: SV_SetXUIDConfigStrings; 004a1985..004a19a8: the gamer profile resets.
        // 004a19ab 006073e0(savepersist == 0, preloaded?): SV_InitGameVM.
        SV_InitGameVM(0, true);
        // 004a19bd..004a1a38: every client slot in state >= 3 reconnects (ClientConnect) or is kicked (a test client).
        for (int i = 0; i < level_maxclients; ++i)
        {
            client_t cl = svs_clients[i];
            if (cl.state <= 2) continue;
            if (cl.bIsTestClient)
            {
                SV_DropClient(i, "EXE_PLAYERKICKED", false);
                continue;
            }
            string? refused = ClientConnect(i, (ushort)cl.scriptId);
            if (refused is null) cl.state = CS_CONNECTED;
            else SV_DropClient(i, refused, true);
        }
        // 004a1a3a..004a1a56: SV_SetGametype when system link or game mode 2.
        // 004a1a5b..004a1b0e: sv_pure / iwd / fastfile reference dvars.
        // 004a1b23..004a1b71: modifiedFlags &= ~8; configstring 0 = Dvar_InfoString(primaryLocalClient, 4) (004cf090, the serverinfo);
        // &= ~4; SV_SetConfig (005f6960(0x17, 0x96, 0x100): the codinfo dvars); &= ~0x100; sv.state = SS_GAME; sv.restarting = 0
        // (server 0068e340 tail = SV_SaveSystemInfo 0068e2f0; SvSystemInfo.cs).
        SV_SaveSystemInfo();
        // 004a1b7b 005dadc0 AimAssist_RegisterDvars; 004a1b80 R_EndRemoteScreenUpdate; 004a1b85..004a1b8e Path_InitPaths
        // when G_OnlyConnectingPaths.
        _ = mapname;
        _ = preloaded;
    }

    // ===== t6mp ?: SV_Startup (server 0068e120) =====
    // SV_BoundMaxClients(1), svs.initialized, com_sv_running = true.
    void SV_Startup()
    {
        SV_BoundMaxClients(1);
        svs_initialized = true;
        Dvars.Dvar_SetBoolFromSource(Dvar("sv_running"), true, DvarSetSource.Internal);
    }

    // Recovered sv_init_mp.cpp: SV_BoundMaxClients / SV_ChangeMaxClients.
    // The managed store has fixed retail capacity; changing the active limit retains occupied slots.
    void SV_BoundMaxClients(int minimum)
    {
        var maxclients = Dvar("com_maxclients");
        int count = Math.Clamp(Math.Max(DvarInt("com_maxclients"), minimum), 1, svs_clients.Length);
        Dvars.Dvar_SetIntFromSource(maxclients, count, DvarSetSource.Internal);
        if (maxclients is not null) maxclients.Modified = false;
        if (Dvar("sv_maxclients") is null)
            Dvars.Dvar_RegisterInt("sv_maxclients"u8, count, 1, svs_clients.Length, 0x24,
                "The maximum number of clients that can connect to a server");
    }

    void SV_ChangeMaxClients()
    {
        int minimum = 1;
        for (int i = 0; i < svs_clients.Length; ++i)
            if (svs_clients[i].state > 2) minimum = i + 1;
        SV_BoundMaxClients(minimum);
    }

    // SV_ClearServer releases every interned configstring before resetting sv, retaining svs clients/time.
    void SV_ClearServer()
    {
        foreach (ushort value in sv_configstrings)
            if (value != 0) sl.SL_RemoveRefToString(value);
        if (sv_emptyConfigString != 0) sl.SL_RemoveRefToString(sv_emptyConfigString);
        Array.Clear(sv_configstrings);
        Array.Clear(cached_models);
        sv_emptyConfigString = 0;
        sv_gametype = [];
        sv_checksumFeed = sv_levelTime = sv_restarting = 0;   // NOT sv_serverId: sv_serverId_value (t6mp 028e5f48) is a global that SV_SpawnServer only advances (+0x10); resetting it here made a full restart reuse the first id, so a client could not tell the new server instance from the old
        SV_ClearClientsPositionArchive();
        sv_state = serverState_t.SS_DEAD;
    }

    // ===== t6mp 006073e0 -> 00892e90: SV_InitGameVM(restart, registerDvars, savegame) (server 0068d1b0) =====
    // t6mp: 006aed10 (g_entityBeginParsePoint = g_entityEndParsePoint = cm.mapEnts->entityString, addon parsing off),
    // sv.skelTimeStamp + 1 (1 on wrap), the skeleton memory reset, every client slot's +0x558c dword cleared,
    // Sys_LoadingKeepAlive (00480340), G_InitGame(svs.time, timeGetTime(), restart, registerDvars, savegame) through
    // the game module's dispatch (00537aa0), a dedicated server's extra step (dedicated only), sv.levelTime = svs.time,
    // configstring 3 = "%i" of sv.serverId (0x28e5f48), Sys_LoadingKeepAlive, 00708490 (two dwords 027d20c0/c4 = 0),
    // and on a dedicated server 006391d0(8, 0). The server's reference sets player_sprintTime here; t6mp does not.
    void SV_InitGameVM(int restart, bool registerDvars)
    {
        G_ResetEntityParsePoint();
        foreach (client_t client in svs_clients) client.gameEntity = 0;
        ClientPingSource = SV_GetClientPing;
        gameInitialized = true;
        G_InitGame(svs_time, (int)env_.timeGetTime(), restart, registerDvars ? 1 : 0, 0);
        sv_levelTime = svs_time;
        SV_SetConfigstring(3, sv_serverId.ToString());
    }

    /// <summary>sv_serverId_value (t6mp 028e5f48): SV_SpawnServer adds 0x10, keeping the high nibble non-zero.</summary>
    public int sv_serverId;

    // ===== t6mp ?: SV_RunFrame (server 00693980) =====
    // sv.skelTimeStamp + 1 (1 on wrap), svs.time += 50 (0x32), the skeleton memory and movers reset; unless a host
    // migration runs: G_RunFrame(svs.time) and the Steam game server's frame; the actor / vehicle antilag archives;
    // sv.physicsTime; the frame's perf counter.
    public void SV_RunFrame()
    {
        SV_UpdateReplicatedDvars();                                                             // 00693e30: serverinfo / codinfo dvars modified since the last frame (SvSystemInfo.cs)
        svs_time += 0x32;
        SvMoversReset();                                                                        // sv_moversCount = 0 (server 00693980; GMoverInfo.cs)
        SV_CalcPings(); // paired SV_Frame008938a2, before game damage feedback.
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrame)) G_RunFrame(svs_time);
        ProfileCombatSpectate();                                                                // opt-in combat benchmark only
        G_ArchiveActorAntilagFrame();                                                           // t6zm 00891f0c 00485c50 (GActorAntiLag.cs)
        using (T6Profile.Scope(T6ProfileScopes.SvSendClientMessages)) SV_SendClientMessages();
        using (T6Profile.Scope(T6ProfileScopes.SvUpdateBots)) SV_UpdateBots();                                                                          // 008939bf 00457b80
        G_ArchiveVehicleAntilagFrame();                                                         // 00693980 / 00629380 (GAntiLag.cs)
        ProfileCombatFrameEnd();                                                                // opt-in combat benchmark only
    }
}
