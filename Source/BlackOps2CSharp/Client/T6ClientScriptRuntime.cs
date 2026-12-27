using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// The cgame owns instance 1. These capabilities must refer to the admitted cgame
// snapshot/entity and clientfield owners; server entities are not client fields.
internal interface IT6ClientScriptWorld
{
    void RequireGameplayPhase();
    int ClientTime { get; }
    int ServerTime { get; }
    bool DemoPlaying { get; }
    // OP_GetTime at t6mp 008f8512 reads level.time even on instance 1.
    int ScriptLevelTime { get; }
    bool HasSnapshot { get; }
    int ClientNum { get; }
    // CL_LocalClient_GetActiveCount 004c9850: UI-active bit on client 0.
    bool LocalClientUiActive { get; }
    void GetEntityArray(GscInstance instance);
    void GetLocalPlayers(GscInstance instance);
    void SetMapLatLong(GscInstance instance);
    void SetLocalRadarEnabled(bool enabled) => throw new InvalidOperationException("Client script world has no local radar owner.");
    void SetLocalRadarPosition(System.Numerics.Vector2 position) => throw new InvalidOperationException("Client script world has no local radar owner.");
    T6ClientFakeEntities FakeEntities { get; }
    T6SndPlaybackState SoundPlaybacks { get; }
    T6ClientScriptFx ScriptFx { get; }
    T6SndEmitterCommands? SoundEmitters => throw new InvalidOperationException("Client script world has no sound command owner.");
    void LoadEffect(GscInstance instance);
    void LoadEntityScripts(T6ClientScriptRuntime runtime);
    void RegisterFields(T6ClientScriptRuntime runtime);
    void LoadAnimationTrees(GscInstance instance);
    // CScr_SetupClientZBarrierIndices (t6zm 0066a330 / t6mp 005dbaa0); a world without map entities has none.
    void SetupClientZBarrierIndices() { }
    void BuildClientsideAITypeList(T6ClientScriptRuntime runtime, bool reset) { }
    void LoadStructs(T6ClientScriptRuntime runtime, uint initstructs, uint createstruct);
    void FinalizeClientFieldRegistration();
    void ExecuteClientFieldCallbacks(int localClientNum);
    void GetEntityField(GscInstance instance, uint classnum, int entnum, int clientNum, int offset);
    bool SetEntityField(GscInstance instance, uint classnum, int entnum, int clientNum, int offset);
    string ConstructMessageString(GscInstance instance, int first, int last, string context, uint limit);
    // The script lifecycle of the client entities (T6ClientEntityScriptThreads.cs); a world without entities has none.
    void BindRuntime(T6ClientScriptRuntime runtime) { }
    void ProcessPacketEntityScripts(T6ClientScriptRuntime runtime) { }
    void ProcessPredictedPlayerScript(T6ClientScriptRuntime runtime) { }
    // The packet entity CG_AddPacketEntities left for after the player state (T6ClientTurret.cs).
    void ProcessPostPlayerStateEntityScript(T6ClientScriptRuntime runtime) { }
    // CG_RunMixerLights (T6ClientScriptMixerLights.cs).
    void RunMixerLights(T6ClientScriptRuntime runtime) { }
    // The client script entities (T6ClientScriptEntities.cs): CG_SpawnEntitiesFromString and CG_ProcessFakeEntity.
    void SpawnClientEntitiesFromMap(T6ClientScriptRuntime runtime) { }
    void ProcessClientScriptEntities(T6ClientScriptRuntime runtime) { }
    // CG_ProcessFootstepEvents (00449f50): the footstep events CG_EntityEvent queued (T6ClientEntityEvents).
    void ProcessFootstepEvents() { }
    // The cgame rumble owner (T6ClientRumble): CG_RegisterRumbles and CG_UpdateRumble; a world without a cgame has none.
    void RegisterRumbles() { }
    void UpdateRumble() { }
    // The animation trees of the client entities (T6ClientScriptWorld.XAnim.cs): CG_UpdateEntInfo and the viewed client's step.
    void UpdateEntInfo(T6ClientScriptRuntime runtime) { }
    /// <summary>CG_AddPacketEntities: cg_level.pendingTriggerList becomes currentTriggerList.</summary>
    void TransferClientTriggers() { }
    /// <summary>CG_AddPacketEntities: CG_NotifyTriggers until no pair waits.</summary>
    void NotifyClientTriggers(GscInstance instance) { }
    /// <summary>CG_AddPacketEntities: CG_SoundUpdateAmbient (0049f8b0) over the current trigger list (T6ClientSoundAmbient.cs).</summary>
    void UpdateSoundAmbient(T6ClientScriptRuntime runtime) { }
    void UpdatePredictedPlayerAnim(T6ClientScriptRuntime runtime) { }
    string XAnimGetAnimName(uint anims, int index);
    // CG_DrawActiveFrame's cg.bgs.time (T6ClientScriptMovers.cs): stepped at the frame's start unless the host already
    // did, and the frame's cg.time kept at its end; a world without client movers has no bgs clock.
    void CG_DrawActiveFrameClockOnce() { }
    void CG_EndActiveFrameClock() { }
}

internal sealed class T6ClientScriptRuntime : IDisposable
{
    readonly IT6ClientScriptWorld world;
    readonly Dictionary<string, uint> callbacks = new(StringComparer.Ordinal);
    bool initialized, started, needsConnectCallback, scriptsHaveRun, disposed;
    internal GscInstance Instance { get; }
    internal T6ClientMaterialMap Materials { get; }
    internal int LocalClientNum => 0;
    internal int ClientNum => world.ClientNum;
    internal int ClientTime => world.ClientTime;
    internal int ScriptLevelTime => world.ScriptLevelTime;
    internal IT6ClientScriptWorld World => world;

    internal T6ClientScriptRuntime(GscInstance instance, T6ServerEnvironment environment,
        IT6ClientScriptWorld world, Func<string, uint> registerMaterial)
    {
        if (instance.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT)
            throw new ArgumentException("The cgame requires the client script instance.", nameof(instance));
        this.world = world ?? throw new ArgumentNullException(nameof(world));
        Instance = instance;
        if (world is T6ClientScriptWorld gumpWorld) gumpWorld.PreflightGumpCompletion();
        Materials = new T6ClientMaterialMap(registerMaterial);
        // Process boot owns Scr_Init for both instances. Binding the admitted
        // cgame replaces the engine host without resetting or reallocating the VM.
        GscVm.Attach(instance, new T6ClientScriptHost(this, environment), initializeVm: false);
        RegisterBuiltins();
        world.BindRuntime(this);
        if (world is T6ClientScriptWorld receivedWorld) receivedWorld.BindGumpCompletion();
    }

    static readonly object builtinGate = new();
    static bool builtinsRegistered;
    static void RegisterBuiltins()
    {
        lock (builtinGate)
        {
            if (builtinsRegistered) return;
            T6ClientStartupBuiltins.Register();
            T6ClientRadarBuiltins.Register();
            T6ClientPlayerQueryBuiltins.Register();
            T6ClientDObjBuiltins.Register();
            T6ClientEntityQueryBuiltins.Register();
            T6ClientScriptCommonBuiltins.Register();
            T6ClientStateQueryBuiltins.Register();
            T6ClientScriptEntityBuiltins.Register();
            T6ClientScriptLoopSoundBuiltins.Register();
            T6ClientScriptLinkBuiltins.Register();
            T6ClientTriggerBuiltins.Register();
            T6ClientScriptMoverBuiltins.Register();
            T6ClientScriptEntityModelBuiltins.Register();
            T6ClientRumbleBuiltins.Register();
            T6ClientPlayerStateBuiltins.Register();
            T6ClientTraceBuiltins.Register();
            T6ClientFootstepBuiltins.Register();
            T6ClientMiscStateBuiltins.Register();
            T6ClientShaderConstantBuiltins.Register();
            T6ClientActorBuiltins.Register();
            T6ClientScriptLightBuiltins.Register();
            T6ClientScriptMixerLightBuiltins.Register();
            T6ClientCameraShakeBuiltins.Register();
            T6ClientObjectiveBuiltins.Register();
            T6ClientMiscWordBuiltins.Register();
            T6ClientEntityLookupBuiltins.Register();
            T6ClientUiAnimationBuiltins.Register();
            T6ClientScriptFxBuiltins.Register(instance =>
            {
                var owner = (instance.host as T6ClientScriptHost)?.Runtime.World ??
                    throw new GscTrapException(0x00628220, "client FX has no cgame script owner");
                owner.RequireGameplayPhase();
                return owner.ScriptFx;
            });
            T6ClientFakeEntityBuiltins.Register();
            T6ClientSoundPlayingBuiltin.Register();
            T6ClientSoundScriptBuiltins.Register();
            T6ClientSoundEmitterBuiltins.Register();
            T6ClientAudioContextBuiltins.Register();
            T6ClientSoundRandomBuiltins.Register();
            T6ClientOneShotSoundBuiltins.Register();
            T6ClientAmbientStartupBuiltins.Register();
            T6ClientGumpBuiltins.Register();
            T6ClientZombiesBuiltins.Register();
            T6ClientAdditionalPostFxBuiltins.Register();
            T6ClientMotionBuiltins.Register();
            T6ClientVisionBuiltins.Register();
            T6ClientFilmBuiltins.Register();
            T6ClientGenericFilterBuiltins.Register();
            T6ClientAnimBuiltins.Register();
            T6ClientVehicleBuiltins.Register();
            T6ClientMaterialMap.RegisterBuiltin(i =>
            {
                var owner = (i.host as T6ClientScriptHost)?.Runtime ??
                    throw new GscTrapException(0x007c6e20, "map_material has no cgame script owner");
                owner.world.RequireGameplayPhase();
                owner.Materials.ClientNum = owner.ClientNum;
                return owner.Materials;
            });
            // ===== t6mp 007c0fe0: getactivelocalclients =====
            // CL_LocalClient_GetActiveCount(004c9850) is flags&1, not the
            // server's connected-player count and not an entity array.
            GscNatives.Register(0x007c0fe0, (GscBuiltinFunction)(i =>
            {
                var owner = (i.host as T6ClientScriptHost)?.Runtime ??
                    throw new GscTrapException(0x007c0fe0, "getactivelocalclients has no cgame owner");
                owner.world.RequireGameplayPhase();
                GscVm.Scr_AddInt(i, owner.world.LocalClientUiActive ? 1 : 0);
            }));
            GscNatives.Register(0x004995e0, (GscBuiltinFunction)(i =>
            {
                var owner = (i.host as T6ClientScriptHost)?.Runtime ??
                    throw new GscTrapException(0x004995e0, "getentarray has no cgame owner");
                owner.world.GetEntityArray(i);
            }));
            GscNatives.Register(0x007bdf80, (GscBuiltinFunction)(i =>
            {
                var owner = (i.host as T6ClientScriptHost)?.Runtime ??
                    throw new GscTrapException(0x007bdf80, "loadfx has no cgame owner");
                owner.world.LoadEffect(i);
            }));
            builtinsRegistered = true;
        }
    }

    // ===== t6mp 00496c70: CScr_LoadScriptAndLabel (source 00449d00) =====
    internal uint LoadScriptAndLabel(string filename, string label, bool allowCreateDefault)
    {
        // 00496c70 reads010a8024. Its registration at00611394..006113b0
        // names g_loadScripts (00c29910); cg_usingClientScripts is the next
        // registration, written to011408a4. There is no cg_loadScripts dvar.
        if (!Dvars.Dvar_GetBool(Instance.host!.Dvars.Dvar_FindVar("g_loadScripts"))) return 0;
        if (GscMain.Scr_LoadScript(Instance, filename) == 0) return 0;
        // The third caller flag is not read by this retail helper. Its own
        // Scr_GetFunctionHandle call at 00496ca3 always pushes true.
        return GscObjCompiler.Scr_GetFunctionHandle(Instance, filename, label, out _, true);
    }

    // ===== t6mp 004859c0: CGScr_LoadClientScripts (source 00457370) =====
    // MP callback order and third caller flags are paired-client instructions.
    internal void Load(string map, string gametype)
    {
        world.RequireGameplayPhase();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (initialized) throw new InvalidOperationException("The client script level is already loaded.");
        // CGScr_LoadClientScriptsAndAnims (t6zm CG_Init 006aab5e): the session's Zombies bit selects
        // CGScr_LoadClientScriptsZombies (t6zm 005fe3f0) over CGScr_LoadClientScripts.
        bool zombies = (Instance.host!.sSessionModeState & 0x10) != 0;
        // CG_Init's CG_RegisterGraphics (004556e0) registers the rumbles the server precached before the scripts load.
        world.RegisterRumbles();
        GscVm.Scr_InitSystem(Instance);
        initialized = true;
        Instance.gScrVmGlob.loading = 1;
        GscVariable.Scr_AllocGameVariable(Instance);
        try
        {
            GscMain.Scr_BeginLoadScripts(Instance, 0);
            if (zombies)
            {
                LoadZombiesCallbacks(map, gametype);
                return;
            }
            Add("delete", "codescripts/delete", "main", true);
            foreach (string label in new[] { "initstructs", "createstruct", "findstruct" })
                Add(label, "codescripts/struct", label, true);
            foreach ((string label, bool allowDefault) in new (string, bool)[]
            {
                ("statechange", true), ("maprestart", true), ("localclientconnect", true),
                ("localclientdisconnect", true), ("entityspawned", true), ("playerspawned", true),
                ("client_flag_callback", true), ("client_flagasval_callback", true),
                ("CodeCallback_CreatingCorpse", true), ("CodeCallback_PlayerJump", true),
                ("CodeCallback_PlayerLand", true), ("CodeCallback_PlayerFoliage", true),
                ("callback_activate_exploder", false), ("callback_deactivate_exploder", false)
            }) Add(label, "clientscripts/mp/_callbacks", label, allowDefault);
            Add("soundNotify", "clientscripts/mp/_dogs", "soundNotify", true);
            Add("CodeCallback_SoundNotify", "clientscripts/mp/_callbacks", "CodeCallback_SoundNotify", true);
            Add("playLightLoopExploder", "clientscripts/mp/_fx", "playLightLoopExploder", false);
            Add("stopLightLoopExploder", "clientscripts/mp/_fx", "stopLightLoopExploder", false);
            foreach ((string label, bool allowDefault) in new (string, bool)[]
            {
                ("airsupport", true), ("demo_jump", true), ("player_switch", true),
                ("killcam_begin", true), ("killcam_end", true), ("entityshutdown_callback", true),
                ("localClientChanged_callback", true), ("glass_smash", false),
                ("CodeCallback_FinalizeInitialization", true), ("CodeCallback_GibEvent", false)
            }) Add(label, "clientscripts/mp/_callbacks", label, allowDefault);
            Add("playAIFootstep", "clientscripts/mp/_footsteps", "playAIFootstep", true);
            foreach (string label in new[] { "soundsetambientstate", "soundsetaiambientstate",
                "soundplayuidecodeloop", "CodeCallback_HostMigration" })
                Add(label, "clientscripts/mp/_callbacks", label, false);
            world.LoadEntityScripts(this);
            Add("gametype.main", $"clientscripts/mp/gametypes/{gametype}", "main", true);
            Add("CodeCallback_StartGameType", "clientscripts/mp/_callbacks", "CodeCallback_StartGameType", true);
            Add("CodeCallback_PrecacheGameType", "clientscripts/mp/_callbacks", "CodeCallback_PrecacheGameType", false);
            Add("level.main", $"clientscripts/mp/{map}", "main", true);
            EndLoad();
        }
        finally { Instance.gScrVmGlob.loading = 0; }
    }

    // ===== t6zm 005fe3f0: CGScr_LoadClientScriptsZombies (with CScr_LoadGameTypeScript 007a8b40) =====
    // The Zombies callbacks come from clientscripts/mp/zombies/_callbacks in this order. Globals the Zombies loader never
    // assigns (cg_scr_mp_data.soundNotifyCallback, cg_scr_data.soundplayuidecodeloop) keep their zero handles.
    // CScr_LoadScriptAndLabel (t6zm 006f0310) ignores its caller's default flag (always allows a default handle).
    void LoadZombiesCallbacks(string map, string gametype)
    {
        const string callbacksScript = "clientscripts/mp/zombies/_callbacks";
        Add("delete", "codescripts/delete", "main", true);
        foreach (string label in new[] { "initstructs", "createstruct", "findstruct" })
            Add(label, "codescripts/struct", label, true);
        foreach (string label in new[] { "statechange", "maprestart", "localclientconnect", "localclientdisconnect",
            "entityspawned", "playerspawned", "client_flag_callback", "client_flagasval_callback", "CodeCallback_CreatingCorpse",
            "CodeCallback_PlayerJump", "CodeCallback_PlayerLand", "CodeCallback_PlayerFoliage", "callback_activate_exploder",
            "callback_deactivate_exploder" })
            Add(label, callbacksScript, label, true);
        Add("soundNotify", "clientscripts/mp/_dogs", "soundNotify", true);
        Add("playLightLoopExploder", "clientscripts/mp/_fx", "playLightLoopExploder", true);
        Add("stopLightLoopExploder", "clientscripts/mp/_fx", "stopLightLoopExploder", true);
        foreach (string label in new[] { "airsupport", "demo_jump", "player_switch", "killcam_begin", "killcam_end",
            "chargeshotWeaponSoundNotify", "entityshutdown_callback", "localClientChanged_callback", "glass_smash",
            "CodeCallback_FinalizeInitialization", "CodeCallback_GibEvent" })
            Add(label, callbacksScript, label, true);
        Add("playAIFootstep", "clientscripts/mp/_footsteps", "playAIFootstep", true);
        foreach (string label in new[] { "soundsetambientstate", "soundsetaiambientstate", "CodeCallback_HostMigration" })
            Add(label, callbacksScript, label, true);
        callbacks.Add("CodeCallback_SoundNotify", 0);
        callbacks.Add("soundplayuidecodeloop", 0);
        world.LoadEntityScripts(this);
        // CScr_LoadGameTypeScript (t6zm 007a8b40): "%sgametypes/%s" over "clientscripts/mp/", then the Zombies callbacks.
        Add("gametype.main", $"clientscripts/mp/gametypes/{gametype}", "main", true);
        Add("CodeCallback_StartGameType", callbacksScript, "CodeCallback_StartGameType", true);
        Add("CodeCallback_PrecacheGameType", callbacksScript, "CodeCallback_PrecacheGameType", true);
        Add("level.main", $"clientscripts/mp/{map}", "main", true);
        EndLoad();
    }

    // The common tail: CScr_PostLoadScripts' class maps and fields (t6zm 005c8020), the animation trees
    // (Scr_PrecacheAnimTrees), then CGScr_LoadClientScriptsAndAnims' CScr_SetupClientZBarrierIndices (t6zm 0066a330,
    // t6mp 005dbaa0), Scr_EndLoadScripts and Scr_EndLoadAnimTrees.
    void EndLoad()
    {
        for (int n = 0; n < GscVariable.CLASS_NUM_COUNT; ++n)
        {
            Instance.gScrClassMap[n].entArrayId = GscVariable.Scr_AllocArray(Instance);
            Instance.gScrClassMap[n].id = GscVariable.Scr_AllocArray(Instance);
        }
        world.RegisterFields(this);
        world.LoadAnimationTrees(Instance);
        world.SetupClientZBarrierIndices();
        GscMain.Scr_EndLoadScripts(Instance);
        GscAnimTree.Scr_EndLoadAnimTrees(Instance);
    }

    void Add(string key, string file, string label, bool allowDefault) =>
        callbacks.Add(key, LoadScriptAndLabel(file, label, allowDefault));

    internal void Execute(uint handle, uint parameters = 0)
    {
        world.RequireGameplayPhase();
        if (handle != 0)
            GscVariable.RemoveRefToObject(Instance, GscVm.Scr_ExecThread(Instance, handle, parameters));
    }

    void Execute(string key) => Execute(callbacks[key]);

    internal bool Started => started && !disposed;
    // cg_scr_data.<callback> != 0.
    internal bool HasCallback(string key) => callbacks.TryGetValue(key, out uint handle) && handle != 0;

    // CG_ParseClientSystemStateChange (t6mp 00494d80, reference 00495060): the cgame's server-command owner reads
    // cg_scr_data.clientsysstatechange and gScrVarPub[CLIENT].timeArrayId and runs the handler with (localClientNum,
    // system name, state). Bound once the level's scripts have started; unbound with them.
    internal void BindClientSystemStateChange(LuiCodCgameHudState hud)
    {
        world.RequireGameplayPhase();
        if (!started) throw new InvalidOperationException("Client system state changes are bound to started client scripts.");
        hud.ClientSystemStateChangeScript = callbacks["statechange"];
        hud.ClientScriptTimeArrayId = Instance.gScrVarPub.timeArrayId;
        hud.ActivateExploderScript = callbacks.GetValueOrDefault("callback_activate_exploder");
        hud.DeactivateExploderScript = callbacks.GetValueOrDefault("callback_deactivate_exploder");
        hud.ExecuteExploderCommand = request =>
        {
            world.RequireGameplayPhase();
            ObjectDisposedException.ThrowIf(disposed, this);
            GscVm.Scr_AddInt(Instance, request.ExploderId);
            Execute(request.Script, 1);
        };
        hud.ExecuteClientSystemStateChange = request =>
        {
            world.RequireGameplayPhase();
            ObjectDisposedException.ThrowIf(disposed, this);
            GscVm.Scr_AddString(Instance, [.. request.State, 0]);
            GscVm.Scr_AddString(Instance, [.. request.SystemName, 0]);
            GscVm.Scr_AddInt(Instance, request.LocalClientNum);
            Execute(request.Script, 3);
        };
    }

    internal static void UnbindClientSystemStateChange(LuiCodCgameHudState hud)
    {
        hud.ClientSystemStateChangeScript = 0; hud.ClientScriptTimeArrayId = 0; hud.ExecuteClientSystemStateChange = null;
        hud.ActivateExploderScript = 0; hud.DeactivateExploderScript = 0; hud.ExecuteExploderCommand = null;
    }

    // A level callback of cg_scr_data whose parameters the caller has pushed (Scr_ExecThread + RemoveRefToObject).
    internal void ExecuteCallback(string key, uint parameters)
    {
        world.RequireGameplayPhase();
        uint handle = callbacks[key];
        if (handle == 0) throw new InvalidOperationException($"Client script callback {key} has no loaded function.");
        GscVariable.RemoveRefToObject(Instance, GscVm.Scr_ExecThread(Instance, handle, parameters));
    }

    // CScr_ExecEntThread (0048c730): an entity callback of cg_scr_data on local client 0, parameters pushed by the caller.
    internal void ExecuteEntityCallback(string key, int entity, uint parameters)
    {
        world.RequireGameplayPhase();
        uint handle = callbacks[key];
        if (handle == 0) throw new InvalidOperationException($"Client script callback {key} has no loaded function.");
        GscVariable.RemoveRefToObject(Instance, GscVm.Scr_ExecEntThreadNum(Instance, entity, 0, handle, parameters, LocalClientNum));
    }

    // CG_TransitionKillcam executes a two-parameter level callback. Stack
    // arguments are pushed in retail order (time, local client); the VM reads
    // the local client as argument zero. The owning world calls only during
    // the admitted snapshot transaction, after FX/destructible/mark resets.
    internal void KillcamTransition(bool begin)
    {
        world.RequireGameplayPhase();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!started) throw new InvalidOperationException("Killcam callback precedes client script startup.");
        uint callback = callbacks[begin ? "killcam_begin" : "killcam_end"];
        if (callback == 0) return;
        GscVm.Scr_AddInt(Instance, world.ClientTime);
        GscVm.Scr_AddInt(Instance, LocalClientNum);
        Execute(callback, 2);
    }

    // ===== t6mp 00507452..00507498: CG_Init script startup =====
    internal void Start()
    {
        world.RequireGameplayPhase();
        if (!initialized || started) throw new InvalidOperationException("Client script startup requires a fresh loaded level.");
        world.LoadStructs(this, callbacks["initstructs"], callbacks["createstruct"]);
        // CG_ShutdownFakeEntities, CG_SpawnEntitiesFromString (t6mp CG_Init, after CScr_LoadStructs).
        world.SpawnClientEntitiesFromMap(this);
        // CG_Init: CScr_BuildClientsideAITypeList(false) (t6zm 006aafe0, t6mp/reference cg_main_mp.cpp:898). A map without
        // actor_ entities runs nothing.
        world.BuildClientsideAITypeList(this, false);
        Execute("gametype.main");
        // CScr_LoadLevel(1), t6mp 004737a0.
        Execute("level.main");
        Execute("CodeCallback_PrecacheGameType");
        Execute("CodeCallback_FinalizeInitialization");
        world.FinalizeClientFieldRegistration();
        GscObjCompiler.Scr_AutoExecFunctions(Instance);
        Execute("CodeCallback_StartGameType");
        started = true;
        needsConnectCallback = true;
    }

    // CG_AddPacketEntities client scheduler: same VM_SetTime/free/time ordering
    // as Scr_IncTime. The cgame packet phase invokes this after entity admission.
    internal void Frame()
    {
        world.RequireGameplayPhase();
        if (!started) throw new InvalidOperationException("Client script frame precedes startup.");
        Materials.ClientNum = world.ClientNum;
        // CG_DrawActiveFrame (t6mp 0055ca9d): bgs.time = the previous frame's cg.time, ahead of everything below.
        world.CG_DrawActiveFrameClockOnce();
        // CG_UpdateEntInfo (007d84d0) steps the entities' animation trees ahead of CG_AddPacketEntities.
        using (T6Profile.Scope(T6ProfileScopes.CscAnimtrees)) using (T6HitchTrace.Begin("csc.animtrees")) world.UpdateEntInfo(this);
        // CG_AddPacketEntities: the trigger pairs the previous frame's players touched become the current list.
        world.TransferClientTriggers();
        // CG_AddPacketEntities (00437ad0): every packet entity is processed (entityspawned / playerspawned, the client
        // flag callbacks) before the script time step.
        using (T6Profile.Scope(T6ProfileScopes.CscEntities)) using (T6HitchTrace.Begin("csc.entities")) world.ProcessPacketEntityScripts(this);
        if (world.HasSnapshot)
        {
            // CG_SoundUpdateAmbient (0049f8b0, cg_ents_mp.cpp 159): the ambient package colliders of the current trigger
            // list, between the list transfer and CG_NotifyTriggers.
            world.UpdateSoundAmbient(this);
            // CG_NotifyTriggers (00459ca0): the "trigger" notifies, ahead of the script time step.
            using (T6Profile.Scope(T6ProfileScopes.CscTriggers)) using (T6HitchTrace.Begin("csc.triggers")) world.NotifyClientTriggers(Instance);
            using (T6Profile.Scope(T6ProfileScopes.CscVm)) using (T6HitchTrace.Begin("csc.vm")) GscVm.Scr_IncTime(Instance);
            scriptsHaveRun = true;
        }
        if (needsConnectCallback)
        {
            GscVm.Scr_AddInt(Instance, LocalClientNum);
            Execute(callbacks["localclientconnect"], 1);
            needsConnectCallback = false;
        }
        using (T6Profile.Scope(T6ProfileScopes.CscClientfields)) if (scriptsHaveRun) world.ExecuteClientFieldCallbacks(LocalClientNum);
        // CG_AddPacketEntities: CG_ProcessFakeEntity for every client script entity in use.
        using (T6Profile.Scope(T6ProfileScopes.CscScriptents)) using (T6HitchTrace.Begin("csc.scriptents")) world.ProcessClientScriptEntities(this);
        // CG_AddPacketEntities: CG_ProcessFootstepEvents follows the fake entities (cg_ents_mp.cpp 223).
        using (T6Profile.Scope(T6ProfileScopes.CscFootsteps)) world.ProcessFootstepEvents();
        // CG_DrawActiveFrame: CG_UpdateRumble follows CG_AddPacketEntities (cg_view_mp.cpp 278).
        world.UpdateRumble();
        // CG_DrawActiveFrame processes the predicted player entity after CG_AddPacketEntities.
        world.UpdatePredictedPlayerAnim(this);
        world.ProcessPredictedPlayerScript(this);
        // CG_DrawActiveFrame: CG_AddPacketEntity of the delayed entity follows (cg_view_mp.cpp 385).
        world.ProcessPostPlayerStateEntityScript(this);
        // CG_DrawActiveFrame: CG_RunMixerLights after the predicted player entity (cg_view_mp.cpp 392).
        world.RunMixerLights(this);
        // The cg.time this frame ran with is the next frame's bgs.time.
        world.CG_EndActiveFrameClock();
    }

    // ===== t6mp 0047924f..00479266: CG_ShutdownOnceForAllClients =====
    public void Dispose()
    {
        if (disposed) return;
        world.RequireGameplayPhase();
        if (world is T6ClientScriptWorld receivedWorld) receivedWorld.UnbindGumpCompletion();
        if (initialized) GscVm.Scr_ShutdownSystem(Instance, true);
        for (int n = 0; n < GscVariable.CLASS_NUM_COUNT; ++n)
        {
            ref var c = ref Instance.gScrClassMap[n];
            if (c.entArrayId != 0) GscVariable.RemoveRefToObject(Instance, c.entArrayId);
            if (c.id != 0) GscVariable.RemoveRefToObject(Instance, c.id);
            c.entArrayId = c.id = 0;
        }
        GscMain.Scr_FreeScripts(Instance, false);
        GscVariable.Scr_FreeEntityList(Instance);
        Materials.Clear();
        callbacks.Clear();
        initialized = started = scriptsHaveRun = needsConnectCallback = false;
        disposed = true;
    }
}
