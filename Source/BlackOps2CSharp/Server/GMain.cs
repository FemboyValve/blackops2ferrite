using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// g_main_mp: G_InitGame and G_RunFrame, transcribed from t6mp (006a21a0 / 00647190) in its call order; the dedicated
// server's bodies (005a26c0 / 005a5190) name the callees. Subsystems the port has not transcribed are PortOmitted at
// their position with the reason; their state is read by nothing the port runs (a builtin that would read it traps).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The cgame process global holdrand (t6mp 00d631f8; T6CgameGlobals, task B3). G_InitGame stores the second random seed here (t6mp 004a0ac0; the server's 00bc6e7c); a remote client never runs G_InitGame.</summary>
    public ref uint holdrand_d631f8 => ref env_.CgameGlobals.holdrand_d631f8;

    // ===== t6mp 006a21a0: G_InitGame(levelTime, randomSeed, restart, registerDvars, savegame) (server 005a26c0) =====
    public void G_InitGame(int levelTime, int randomSeed, int restart, int registerDvars, int savegame)
    {
        ResetSnapshotArchive();
        PortOmitted(0x004fbbe0, "Rope_InitRopes", "ropes are not ported");                      // 006a21a9
        PortOmitted(0x0048aa80, "Swap_Init", "the swap-callback table is not ported");          // 006a21ae
        RegisterMissileDvars();                                                                 // 00596bd8 (GMissile.cs)
        entHandleLists_.Clear();                                                                // 006a21b3 0069b6f0: the EntHandle pool (GEntHandle.cs)
        PortOmitted(0x004f8ee0, "g_sentientsHandleList", "sentients are not ported");           // 006a21b8
        mem.Clear(T6GameMemory.LevelAddress, T6GameMemory.LEVEL_SIZE);                          // 006a21ca memset(level, 0, 0xa000)
        ResetXpTable();                                                                         // GStatsRank.cs: the rank script registers its XP types again
        level_initializing = 1;
        LevelI32(GL.level_locals_t.currentEntityThink) = -1;
        LevelI32(GL.level_locals_t.scriptPrintChannel) = 0x1d;
        SV_SetConfigstring(0xe, "0 0 0 1");                                                     // 006a2213 va("%i %i %g %g", 0, 0, 0.0, 1.0)
        GscRandom.G_srand((uint)randomSeed);                                                    // 006a2220 00587b80
        holdrand_d631f8 = (uint)randomSeed;                                                     // 006a2226 004a0ac0
        T6SessionRandom.Seed((uint)randomSeed);   // NOT RETAIL: the client presentation streams derive from the match seed
        if (registerDvars != 0)
            env_.RunDvarCatalogStage(Dvars.BG_RegisterServerDvars);                            // 006a2237 006a5410
        PortOmitted(0x00450d80, "Flame_System_Disable", "flames are not ported");               // 006a223c
        if (!DvarBool("sv_cheats") && restart == 0)
            PortOmitted(0x005a9330, "Dvar_SetCheatState", "the cheat dvars keep their values (every one is at its reset value on a fresh boot)");
        if (savegame != 0)
            throw Trap(0x004b5fe0, "G_PreLoadGame: save games are not ported");
        GscConsts.GScr_LoadConsts(sl, scr_const);                                               // 006a228a 00565f30
        PortOmitted(0x0065cc00, "leaderboardRegistered", "leaderboards are not ported");        // 006a228f memset(0x247a6e0, 0, 0x400)
        G_SetupWeaponDef();                                                                     // 006a22.. 00570370 (T6ServerGameWeapons.cs)
        PortOmitted(0x0067ac70, "G_ProcessIPBans", "IP bans of connecting clients (no remote clients)");
        PortOmitted(0x006a229e, "level_bgs anim / clientfield setup", "bg animation (G6) and clientfields are not ported");
        G_InitActorCorpses();                                                                   // t6zm 0063e3d3 0082ef40 (GActorCorpse.cs)
        G_InitDestructibles();                                                                  // 006a2360 005f5140 (GDestructible.cs)
        CM_ClearWorld();                                                                        // 00597a90 (GSvSectors.cs)
        level_time = levelTime;                                                                 // 006a2371
        LevelI32(GL.level_locals_t.startTime) = levelTime;                                      // 006a2376
        // 006a237b 0069dc50: a demo recording starts when enabled (the port records no demos).
        GscRandom.G_srand((uint)randomSeed);                                                    // 006a2393
        G_OpenLogFile();                                                                        // 006a2398..006a242a
        GscVm.Scr_InitSystem(inst);                                                            // 006a242d 0051a710
        inst.gScrVmGlob.loading = 1;                                                            // 006a2435 006e6970(0, 1)
        GscVariable.Scr_AllocGameVariable(inst);                                               // 006a243b 004a2690
        // 006a2449..006a2465: level.openScriptIOFileHandles[0] / Buffers[0] / currentScriptIOLineMark[0] = 0 (the
        // memset above already cleared them).
        CreateMantleAnimations(); // Mantle_CreateAnims005028f0: PLAYER_MANTLE root and ten authored leaves.
        LevelI32(GL.level_locals_t.actorCorpseCount) = DvarInt("ai_corpseCount");               // 006a2476 00441060
        PortOmitted(0x0057f3e0, "Dog_CreateAnims", "dog XAnims are G6");
        SpawnSystem_Init(restart == 1);                                                         // 006a2494 0067ef70 (GSpawnSystem.cs)
        PortOmitted(0x006fe700, "clVehAnimClients / svVehAnimClients", "vehicle anim clients are not ported");
        if (restart == 0)
            VehicleDefs.Reset();                                                                // 006a24a5 005949c0 (GVehicle.cs)
        if (savegame == 0)
            BG_InitClientFields();                                                             // 006a24c7 006a7cc0 (G4: GClientFields.cs)
        if (restart == 0)
        {
            PortOmitted(0x006a24e6, "bgs memset / SND_FindAlias / G_AnimScriptSound", "the bg anim system is G6");
            GScr_LoadScripts(savegame == 1);                                                   // 006a2542 0048b880
            LoadPlayerAnimationTree(); // BG_LoadAnim/BG_FindAnimTrees player tree identity
            GscAnimTree.Scr_EndLoadAnimTrees(inst);                                           // 006a2550 006c3080 -> 004ccc50
            // Cached player data uses compiled tree indices. The remaining
            // finalization is separate from this tree-binding/query phase.
            PortOmitted(0x0093c940, "BG_FinalizePlayerAnims", "duration/root-motion speeds, turn rates, loop flags and animation note types remain unported");
            PortOmitted(0x00830820, "G_LoadAnimTreeInstances", "anim tree instances are G6");
        }
        else
            GScr_RebuildLevelZBarrierArray();                                                  // 006a2559 00411730 -> 00847a20 (GScrLoad.cs)
        // 006a25ae..006a25e3: configstring 0x15 = its info string with "winner" "0" (Info_SetValueForKey 00406830).
        SV_SetConfigstring(0x15, Info_SetValueForKey(SV_GetConfigstring(0x15), "winner", "0"));
        mem.Clear(T6GameMemory.EntitiesAddress, T6GameMemory.MAX_GENTITIES * T6GameMemory.GENTITY_SIZE);
        mem.I32(T6GameMemory.Ent(0x3ff) + GE.flags) |= 0x4000000;                               // 006a25fe g_entities[0x3ff].flags
        LevelU32(GL.level_locals_t.gentities) = T6GameMemory.EntitiesAddress;
        level_maxclients = DvarInt("com_maxclients");                                           // 006a2613
        mem.Clear(T6GameMemory.ClientsAddress, T6GameMemory.MAX_CLIENTS * T6GameMemory.GCLIENT_SIZE); // 006a2628 0x62f70
        LevelU32(GL.level_locals_t.clients) = T6GameMemory.ClientsAddress;
        PortOmitted(0x0021ea748, "g_timed_radius_damage", "timed radius damage is G5");
        // 004af550: g_path (02e2ff80, 0x5080 bytes) and the path counter 02e35304 cleared, then Path_ClearBadPlaces.
        PortOmitted(0x004af550, "g_path clear", "the g_path search state belongs to AI path code that is not ported");
        Path_ClearBadPlaces();                                                                  // 004af56e 0054de00 (GBadPlace.cs)
        LevelU32(GL.level_locals_t.sentients) = T6GameMemory.SentientsAddress;                  // 006a2653 level.sentients = g_sentients
        G_InitSentients();                                                                      // 006162f0
        if ((env_.SessionModeState() & 0x10) != 0)
            G_InitActors();
        else
            PortOmitted(0x0043d680, "the actors' eState / g_enableZombies", "actors are not ported");
        LevelU32(GL.level_locals_t.bots) = T6GameMemory.BotsAddress;                              // 006a2671 level.bots = 02360ec8
        G_InitBots();                                                                             // 006a267b 0058ea70
        // 006a2691..006a26ae: g_entities[i].client = &level.clients[i] for i < maxclients.
        for (int i = 0; i < level_maxclients; ++i)
            mem.U32(T6GameMemory.Ent(i) + GE.client) = T6GameMemory.Client(i);
        level_num_entities = 0x6e;                                                              // 006a26cf
        LevelU32(GL.level_locals_t.firstFreeEnt) = 0;
        LevelU32(GL.level_locals_t.lastFreeEnt) = 0;
        // 006a26e5 00452060 SV_LocateGameData(g_entities, 0x6e, 0x31c, clients, 0x57f8, actors, 0x2720): the server
        // reads level's arrays directly.
        G_ParseHitLocDmgTable();                                                                // 00587a00 (GCombat.cs)
        PortOmitted(0x005bb1f0, "BG_LoadPenetrationDepthTable", "bullet penetration is G5");
        PortOmitted(0x004451c0, "path / vehicle path / custom path reset", "AI and vehicle paths are not ported");
        G_InitScrVehicles();                                                                    // 005af9e0 (GVehicleBuiltins.cs)
        G_InitTurrets();                                                                        // 004dfb40 (GTurret.cs)
        GlassesServer_Init();                                                                   // 006a2703 004d48c0 -> 0062cbd0 (t6zm 0062e3d0, GGlassServer.cs)
        PortOmitted(0x005cfa10, "DynEntSv_InitEntities", "dynamic entities are not ported");
        AvoidReset(); // actual client006a0d20, 96 vacant avoidance slots
        SvMoverInfoLevelInit();                                                                 // 006a0d20: g_sv_mover_info_map emptied (GMoverInfo.cs)
        PortOmitted(0x005201e0, "gjkcc_info_database destroy", "the server's per-entity GJK caches are the pmove port's (per client)");
        Path_ClearParentedNodes();                                                              // 0040d340 / 006a06e0 (GPathParented.cs)
        G_SpawnEntitiesFromString();                                                            // 006a2725 00559fa0
        PortOmitted(0x006d7960, "sentient melee attacker spots", "sentients are not ported");
        Path_InitBotNodes();                                                                    // GBotThink.cs: native mutable node/link reset
        if (restart == 0)
            G_DropPathnodesToFloor();                                                           // 004a3b50 (GPathParented.cs)
        ParentedPathnodeListsConstruct();                                                       // 00577590 (GPathParented.cs)
        G_SetFog("0");                                                                          // 005149c0 (server 0058c8c0, GFxBuiltins.cs)
        if ((env_.SessionModeState() & 0x10) != 0) G_DropActorSpawnersToFloor(); // paired ZM005c3f70
        else PortOmitted(0x00653840, "G_DropActorSpawnersToFloor", "MP actors are not ported");
        G_SetupVehiclePaths(restart: false);                                                    // 006a2780 (push ebx = 0) 0051f500 (GVehicleNodes.cs)
        G_SetupScrVehicles();                                                                   // 006a2786 00423c90 (GVehicleSpawn.cs)
        PortOmitted(0x006c82c0, "G_SetupScrVehicles", "vehicles are not ported");
        PortOmitted(0x006aa200, "objectives reset", "objectives are G4 (level.objectives were cleared with level)");
        Missile_InitAttractors();
        SV_SetConfigstring(0x16, DvarBool("g_redCrosshairs") ? "1" : "0");                     // 006a27b1
        GscVariable.Scr_FreeEntityList(inst);                                                  // 006a27b7 004014e0
        if (savegame != 0)
            throw Trap(0x0040dfc0, "G_LoadGame: save games are not ported");
        G_InitTargets();                                                                        // 006a2814 006eebf0
        if (g_loadScripts)
        {
            G_LoadStructs();                                                                    // 006a282c 004dd050
            Path_InitPaths();                                                                   // 006a2831 00579b00 (GPathDisconnect.cs)
            Actor_FinishSpawningAll(savegame != 0); // paired ZM0051d460: authored type precache and spawner callbacks
            Path_AutoDisconnectPaths();                                                         // 00676c00 (GPathDisconnect.cs)
            if ((env_.SessionModeState() & 0x10) != 0) LoadZombieAnimStateDefs();
            else PortOmitted(0x0048eb60, "BG_AnimStateDef_Load_Internal", "MP anim state defs are G6");
            G_ZBarrier_FinishSpawningAll(); // paired t6zm 0063e6b9 -> 006b42a0.
            G_RunGametypeMain();                                                                // 006a2853 00704a10
            G_RunLevelScripts();                                                                // 006a2858 004bdd30
            ExecThreadAndFree(g_scr_data.gametype_startupgametype);                            // 006a285d 006aaa70
            ExecThreadAndFree(g_scr_data.finalizeInitialization);                              // 006a2862 0058cb30
            BG_FinalizeClientFieldRegistration();                                              // 006a2867 00432060 (G4: GClientFields.cs)
        }
        ResetPlayerCorpses(); // 006a286c..006a288d: four playerCorpseInfo entries, entnum=-1.
        // 006a2893: the thread's bgs = NULL; 006a2899: g_timed_radius_damage_count = 0.
        level_initializing = 0;                                                                 // 006a289f
        SaveRegisteredWeapons();                                                                // 00413dc0 (T6ServerGameWeapons.cs)
        PortOmitted(0x005eac80, "SaveRegisteredItems", "items are G5");
        PortOmitted(0x00678670, "leaderboards configstring 0xaf3", "leaderboards are not ported");
        if (restart == 0)
            PortOmitted(0x00431800, "savedCommandCount = 0", "radiant live-update commands (developer tooling)");
        PortOmitted(0x0051ff90, "RunSavedRadiantCmds", "radiant live-update commands (developer tooling)");
    }

    // ===== t6mp 006a2398..006a242a: G_InitGame's log file =====
    // g_log's string (00006f53a0 Dvar_GetString) non-empty: FS_FOpenFileAppend-sync by g_logSync (level.logFile), and
    // when open, "------------------------------------------------------------\n", "InitGame: %s\n" of the serverinfo
    // and "InitGame: %s\g_logTimeStampInSeconds\%d\n" through G_LogPrintf; else "Not logging to disk.\n".
    void G_OpenLogFile()
    {
        byte[] log = DvarString("g_log");
        if (log.Length == 0 || env_.LogFile == null)
        {
            Com_Printf(0x1a, "Not logging to disk.\n");
            return;
        }
        LevelI32(GL.level_locals_t.logFile) = 1;
        string serverinfo = SV_GetServerinfo();                                                 // 006cf5e0 (server 0068cb40; SvSystemInfo.cs)
        G_LogPrintf("------------------------------------------------------------\n");
        G_LogPrintf($"InitGame: {serverinfo}\n");
        G_LogPrintf($"InitGame: {serverinfo}\\g_logTimeStampInSeconds\\{(DvarBool("g_logTimeStampInSeconds") ? 1 : 0)}\n");
    }

    // ===== t6mp 00704a10: the gamemode callback setup and the gametype main =====
    // g_scr_data.level_gamemode_callback_setup, when set and not the stub function (005cfe30(0): the instance's
    // gServerScriptStubFunction), then gametype.main: each Scr_ExecThread(0, handle, 0), Scr_FreeThread.
    void G_RunGametypeMain()
    {
        uint setup = g_scr_data.level_gamemode_callback_setup;
        if (setup != 0 && setup != scriptMemory_.gServerScriptStubFunction)
            ExecThreadAndFree(setup);
        ExecThreadAndFree(g_scr_data.gametype_main);
    }

    // ===== t6mp 004bdd30: the level script =====
    // When there is one: levelscript, then the allies and axis teamset mains when set, then Scr_AutoExecFunctions(0).
    void G_RunLevelScripts()
    {
        if (g_scr_data.levelscript == 0)
            return;
        ExecThreadAndFree(g_scr_data.levelscript);
        if (g_scr_data.allies != 0)
            ExecThreadAndFree(g_scr_data.allies);
        if (g_scr_data.axis != 0)
            ExecThreadAndFree(g_scr_data.axis);
        GscObjCompiler.Scr_AutoExecFunctions(inst);
    }

    /// <summary>How the game starts script threads (the level, gametype and player callbacks); the VM by default.</summary>
    public IServerScriptRunner Scripts { get; set; } = VmServerScriptRunner.Instance;

    void ExecThreadAndFree(uint handle) => Scripts.ExecThreadAndFree(this, handle);

    /// <summary>Scr_ExecEntThreadNum(entity, handle) and the thread's release (the script callbacks of a player).</summary>
    void ExecEntThreadAndFree(int entnum, uint handle) => Scripts.ExecEntThreadAndFree(this, entnum, handle);

    // ===== t6mp 00406830: Info_SetValueForKey(s, key, value) =====
    // The key removed (Info_RemoveKey), then "\key\value" appended when the value is not empty (a backslash, quote or
    // semicolon in either is refused with a print); the whole kept under 1024 bytes ("Info string length exceeded").
    static string Info_SetValueForKey(string s, string key, string value)
    {
        if (key.IndexOfAny(['\\', ';', '"']) >= 0 || value.IndexOfAny(['\\', ';', '"']) >= 0)
            throw Trap(0x00406830, "Info_SetValueForKey: a refused character (the print path)");
        s = Info_RemoveKey(s, key);
        if (value.Length == 0)
            return s;
        string pair = $"\\{key}\\{value}";
        if (pair.Length + s.Length >= 1024)
            throw Trap(0x00406830, "Info_SetValueForKey: Info string length exceeded");
        return s + pair;
    }

    static string Info_RemoveKey(string s, string key)
    {
        int i = 0;
        while (i < s.Length)
        {
            int start = i;
            if (s[i] == '\\')
                ++i;
            int k = i;
            while (i < s.Length && s[i] != '\\')
                ++i;
            string pkey = s[k..i];
            if (i >= s.Length)
                return s;
            ++i;
            int v = i;
            while (i < s.Length && s[i] != '\\')
                ++i;
            if (pkey == key)
                return s[..start] + s[i..];
            _ = v;
        }
        return s;
    }

    // ===== t6mp 00647190: G_RunFrame(levelTime) (server 005a5190) =====
    public void G_RunFrame(int levelTime)
    {
        ++LevelI32(GL.level_locals_t.framenum);                                                 // 006471a1
        // 006471a7..006471bc: gLastScrExecuteTime / ThreadCount / OpcodesRetired = the current ones.
        int frametime = levelTime - level_time;
        LevelI32(GL.level_locals_t.previousTime) = level_time;
        level_time = levelTime;
        LevelI32(GL.level_locals_t.frametime) = frametime;
        // 006471db..006471eb: level_bgs.time / latestSnapshotTime / frametime (the bg anim system, G6).
        inst.gScrThreadCount = 0;
        inst.gScrOpcodesRetired = 0;
        inst.gScrExecuteTime = 0;
        // 0064721e..006472cc: per client entity in use: G_DoTouchTriggers (005a1460), 00830ee0, G_UpdateWeapons
        // (006d58f0), the 0x10000 flag timeout, 00646740, 00830c00.
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameClients))
        {
            for (int i = 0; i < level_maxclients; ++i)
            {
                if (mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) == 0)
                    continue;
                G_RunFrameClient(T6GameMemory.Ent(i));                                              // 00647245..006472ba (GClientTimers.cs)
            }
        }
        PortOmitted(0x00670aa0, "SV_Flame_Age_All_Objects", "flames are not ported");
        PortOmitted(0x0046ab90, "IK_UpdateTimeAll", "IK is G6");
        // ZM004ba970..004ba9a8: old-time precedes trigger/script execution.
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) != 0) G_DObjInitActorServerTime(ent, frametime * 0.001f);
        }
        // 0064733a..00647468: the trigger list passes (the pending list copied, each pass notifies "trigger" once per
        // entity) and Scr_RunCurrentThreads after each pass, until a pass finds no re-notified entity.
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameTriggers)) using (T6HitchTrace.Begin("G_RunFrame.triggers"))
            G_RunTriggerPasses();                                                                   // 0064733a..00647468 (GTouch.cs), Scr_RunCurrentThreads in each pass
        // 0064746e..006474a1: native player script transitions before the VM time advances.
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) != 0 && mem.U32(ent + GE.client) != 0)
                G_ClientDoPerFrameNotifies(ent);
        }
        // ZM004bab20..004bab54: notetrack delivery precedes Scr_IncTime.
        for (int i = 0; i < level_num_entities; ++i)
            G_DObjUpdateActorServerTimeIfLive(T6GameMemory.Ent(i));
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameScrIncTime))
            GscVm.Scr_IncTime(inst);                                                                // 006474e7 00417c90
        PortOmitted(0x0050ca40, "sv.skelTimeStamp", "server skeletons are G5/G6");
        // 006474f4..00647538: level.currentEntityThink over the entities: G_RunFrameForEntity (00830c80) and
        // G_UpdateClientLinkInfo (004260c0) of each in use.
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameEntities))
        {
            LevelI32(GL.level_locals_t.currentEntityThink) = 0;
            for (; LevelI32(GL.level_locals_t.currentEntityThink) < level_num_entities; ++LevelI32(GL.level_locals_t.currentEntityThink))
            {
                uint ent = T6GameMemory.Ent(LevelI32(GL.level_locals_t.currentEntityThink));
                if (mem.U8(ent + GE.r_inuse) == 0)
                    continue;
                G_RunFrameForEntity(ent);
                if (mem.U8(ent + GE.r_inuse) != 0)
                    G_UpdateClientLinkInfo(ent);
            }
            LevelI32(GL.level_locals_t.currentEntityThink) = -1;
        }
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameHudObj))
        {
            G_UpdateObjectiveToClients();                                                           // 00647542 004fde40 (GObjectiveUpdate.cs)
            G_UpdateHudElemsToClients();                                                            // 00647547 00549220 (GHudUpdate.cs)
        }
        // 0064754c..006475cd: ClientEndFrame (00490790) of the client entities in use: the non-spectators, then the
        // spectators (sess.sessionState 2).
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameClientEnd))
        {
            for (int pass = 0; pass < 2; ++pass)
            {
                for (int i = 0; i < level_maxclients; ++i)
                {
                    uint ent = T6GameMemory.Ent(i);
                    if (mem.U8(ent + GE.r_inuse) == 0)
                        continue;
                    bool spectator = mem.I32(mem.U32(ent + GE.client) + GC.sess) == SESS_STATE_SPECTATOR;
                    if (spectator == (pass == 1))
                        ClientEndFrame(ent);
                }
            }
        }
        PortOmitted(0x0050db70, "CheckVote", "votes are not ported");
        if (LevelI32(GL.level_locals_t.registerWeapons) != 0)
            SaveRegisteredWeapons();                                                            // 00413dc0 (T6ServerGameWeapons.cs)
        if (LevelI32(GL.level_locals_t.bRegisterItems) != 0)
            PortOmitted(0x005eac80, "SaveRegisteredItems", "items are G5");
        using (T6Profile.Scope(T6ProfileScopes.SvGRunFrameTail))
        {
            SpawnSystem_RunFrame();                                                                 // 0045c800 (GSpawnInfluencer.cs)
            G_PopulateMatchState();                                                                 // 00830f60 (GMatchState.cs)
            PortOmitted(0x00553660, "G_ProcessRadiantCmds", "radiant live-update commands (developer tooling)");
            G_UpdateActorCorpses();                                                                 // t6zm 00587970 (GActorCorpse.cs)
            // 006966e0: the developer path drawing (ai_showNodes / ai_showPaths, 006ab880), then Path_UpdateBadPlaces.
            if (EngineNavigation is { } nav && (DvarBoolOrFalse("ai_showNodes") || DvarBoolOrFalse("ai_showPaths")))
                Path_DrawDebug(nav);
            Path_UpdateBadPlaces();                                                                 // 006966e5 0053e700 (t6zm 005a7a70, GBadPlace.cs)
            // 00647607..00647630: g_entinfo selected entity info (developer); 00647649 005a67e0 Bullet_ReportBBInfo;
            // 00647655 00909e90 (empty stub); the tail:
            GlassesServer_Update();                                                                 // 006551d0 (t6zm 006936b0, GGlassServer.cs)
        }
    }

    // ===== t6mp 00830c80: G_RunFrameForEntity(ent) (server 005a4a00) =====
    // Once per frame (processedFrame): the tag parent first; the loop sound fade; the sound-wait notify; a non-client
    // entity with eFlags 0x4000 (not eType 0xe / 0xc / 2) past its time2 is freed with "death"; 300 ms after its event
    // a freeAfterEvent entity is freed with "death" (an unlinkAfterEvent one unlinked); then by eType: 4 missile,
    // 0x14 zbarrier, 3 item, 2 corpse, 0x12 (think only), a physics object (item), 6 / 0xd / 10 mover, a client
    // (G_RunClient), else the tag link of eType 0 / 0x13, the flame damage and G_RunThink.
    void G_RunFrameForEntity(uint ent)
    {
        int framenum = LevelI32(GL.level_locals_t.framenum);
        if (mem.I32(ent + (uint)GL.gentity_t.processedFrame) == framenum)
            return;
        mem.I32(ent + (uint)GL.gentity_t.processedFrame) = framenum;
        uint tagInfo = mem.U32(ent + GL.gentity_t.tagInfo);
        if (tagInfo != 0)
            G_RunFrameForEntity(mem.U32(tagInfo));
        // 00830cb1..00830ce8: a loop sound fading out (stoploopsound with a fade stores the negative milliseconds):
        // the 16-bit fade takes the frame's milliseconds (level.time - level.previousTime); once it is no longer
        // negative the loop is over.
        uint loopSound = ent + (uint)(GL.gentity_t.s + GL.entityState_s.loopSoundId);
        uint loopFade = ent + (uint)(GL.gentity_t.s + GL.entityState_s.loopSoundFade);
        if (mem.U32(loopSound) != 0 && mem.I16(loopFade) < 0)
        {
            short fade = unchecked((short)(mem.U16(loopFade) - LevelI32(GL.level_locals_t.previousTime) + level_time));
            mem.I16(loopFade) = fade;
            if (fade >= 0)
            {
                mem.U32(loopSound) = 0;
                mem.I16(loopFade) = 0;
            }
        }
        // 00830cef..00830d32: snd_wait (notifyString +0, basetime +0xc, duration +0x10; a negative duration is 5000 ms):
        // once svs.time is past it the entity is notified and the string released.
        uint sndWait = ent + (uint)GL.gentity_t.snd_wait;
        ushort notify = mem.U16(sndWait);
        if (notify != 0)
        {
            int duration = mem.I32(sndWait + 0x10);
            if (duration < 0) duration = 5000;
            if (svs_time - mem.I32(sndWait + 0xc) - duration >= 0)
            {
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, notify, 0);
                sl.Scr_SetString(ref mem.U16(sndWait), 0);
            }
        }
        short eType = mem.I16(ent + GE.s_eType);
        if (mem.U32(ent + GE.client) == 0 && eType != 0xe && eType != 0xc && eType != 2
            && (mem.I32(ent + GE.s_eFlags) & 0x4000) != 0
            && level_time > mem.I32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.time2)))
        {
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);
            G_FreeEntity(ent);
            return;
        }
        if (level_time - mem.I32(ent + GE.eventTime) > 300)
        {
            if (mem.I32(ent + GE.freeAfterEvent) != 0)
            {
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);
                G_FreeEntity(ent);
                return;
            }
            if (mem.I32(ent + (uint)GL.gentity_t.unlinkAfterEvent) != 0)
            {
                mem.I32(ent + (uint)GL.gentity_t.unlinkAfterEvent) = 0;
                SV_UnlinkEntity(ent);                                                           // 00830dd0 (GSvSectors.cs)
            }
        }
        if (mem.I32(ent + GE.freeAfterEvent) != 0)
            return;
        switch (eType)
        {
            case 4:
                G_RunMissileInternal(ent);                                                      // 00830df3 006a29b0 -> 00690e70 (GMissile.cs)
                if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
                    G_GeneralLink(ent);
                return;
            case 0x14:
                G_RunZBarrier(ent);
                return;
            case 3:
                if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
                {
                    G_GeneralLink(ent);
                    G_RunThink(ent);
                }
                else
                    G_RunItem(ent);
                return;
            case 2:
                G_RunCorpse(ent);
                return;
            case 0x12:
                G_RunThink(ent);
                return;
        }
        if (mem.U8(ent + (uint)GL.gentity_t.physicsObject) != 0)
        {
            G_RunItem(ent);
            return;
        }
        if (eType is 6 or 0xd or 0xa)
        {
            G_RunMover(ent);                                                                    // 004193b0 (GMover.cs)
            return;
        }
        if (mem.U32(ent + GE.client) != 0)
        {
            G_RunClient(ent);
            return;
        }
        if ((eType == 0 || eType == 0x13) && mem.U32(ent + GL.gentity_t.tagInfo) != 0)
            G_GeneralLink(ent);
        PortOmitted(0x00703620, "SV_Flame_Apply_Damage", "flames are not ported");
        G_RunThink(ent);
    }

    /// <summary>The think function of each entity handler (the t6mp entityHandlers table 00d4d300, 0x30 per handler, +0): 0 is none.</summary>
    static readonly uint[] HandlerThink =
    [
        0, 0, 0x00420540, 0x004aeb40, 0, 0, 0, 0, 0, 0, 0x006864a0, 0x0066f7c0, 0x006864a0, 0, 0, 0, 0x004aeb40, 0x00677b70,
    ];

    // ===== t6mp 005d58b0: G_RunThink(ent) (server 005a4190) =====
    // A due think (0 < nextthink <= level.time): nextthink = 0, entityHandlers[handler].think (t6mp table 00d4d300,
    // 0x30 per handler; NULL: Com_Error(ERR_DROP, "NULL ent->think")).
    void G_RunThink(uint ent)
    {
        int nextthink = mem.I32(ent + GE.nextthink);
        if (nextthink <= 0 || nextthink > level_time)
            return;
        mem.I32(ent + GE.nextthink) = 0;
        int handler = mem.U8(ent + GE.handler);
        if (handler == 2)
        {
            Actor_Think(ent); // t6zm entityHandlers[2].think 00410d50 (GActorThink.cs).
            return;
        }
        if (handler == 32)
        {
            ZBarrier_Think(ent); // t6zm entityHandlers[32].think at00d437e0 ->004b1850.
            return;
        }
        if (handler is 3 or 16)
        {
            // entityHandlers[3 / 16].think 004aeb40 (an actor corpse / a player clone whose time is up): the corpse stays, it only
            // stops being a body: s.eFlags bit 4 cleared, contents 0x4000000 alone, svFlags 0. Its entity is released when its
            // slot is reused (G_SpawnPlayerClone 00602b00 / G_GetFreePlayerCorpseIndex).
            mem.U32(ent + GE.s_eFlags) &= 0xffffffef;                                 // 004aeb44
            mem.U32(ent + GE.r_contents) = 0x4000000;                                 // 004aeb48
            mem.U8(ent + GE.r_svFlags) = 0;                                           // 004aeb52
            return;
        }
        if (handler == 0x13)
        {
            mem.U8(ent + GL.entityState_s.clientNum) = 18; // DroppedItemClearOwner 0059a580.
            return;
        }
        if (handler == 0x18)
        {
            G_FreeEntity(ent); // G_AddPlayerMantleBlockage's temporary collision entity.
            return;
        }
        if (handler == TimedFxHandler)
        {
            TimedFx_Think(ent);                                                       // 0066f7c0
            return;
        }
        if (handler == VehicleInitHandler)
        {
            Scr_Vehicle_Init(ent);                                                    // entityHandlers[0x19].think 004520b0 (GVehicleThink.cs)
            return;
        }
        if (handler == VehicleHandler)
        {
            Scr_Vehicle_Think(ent);                                                   // entityHandlers[0x1a].think 004c73c0 (GVehicleThink.cs)
            return;
        }
        if (handler == TurretInitHandler)
        {
            turret_think_init(ent);                                                   // entityHandlers[0x11].think 00677b70 (GTurret.cs)
            return;
        }
        if (handler == TurretHandler)
        {
            turret_think(ent);                                                        // entityHandlers[0x12].think 0064f550 (GTurret.cs)
            return;
        }
        if (handler is 0xa or 0xc)
        {
            G_ExplodeMissile(ent);                                                    // entityHandlers[10 / 12].think 006864a0 (GMissileExplode.cs)
            return;
        }
        if (handler < HandlerThink.Length && HandlerThink[handler] == 0)
            throw Com_Error(1, "\u0015NULL ent->think");                                       // 005d58c7
        throw Trap(HandlerThink.Length > handler ? HandlerThink[handler] : 0x005d58c7, $"G_RunThink: entityHandlers[{handler}].think is not ported");
    }

}
