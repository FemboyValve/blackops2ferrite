using T6.Content.LuiCod;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// The cgame half of the listen host (retail's client process): the client clock, snapshot admission, prediction, the client script
// world (CSC), the killcam, slow motion and the usercmd (CL_CreateCmd). It talks to the server ONLY through IT6ClientLink (the local
// link, T6LocalClientLink, makes today's direct in-process calls; a remote link will carry the retail wire). The server half
// (SV_Frame driving, map restart, bots) is T6ListenServer, which drives the client's frame pieces in Com_Frame order:
//   1. the server frames the elapsed time owes (SV_RunFrame every 50 ms: scripts, movers, ClientEndFrame, snapshots),
//   2. CL_ReadPackets: what the server sent (gamestate, server commands, snapshots) reaches the HUD receiver and the prediction,
//   3. CL_SetCGameTime / CG_DrawActiveFrame, 4. the usercmd (T6UserCmdBuilder, CL_CreateCmd) predicted on the local playerState
//      (T6PredictionClient, the shared Pmove) and handed over (CL_WritePacket: SV_ClientThink, a listen server's packet arrives at once).
// Everything is deterministic in the elapsed time, so the live host and the headless regression
// (`server <install> <map> --listen-loop`) run the same code.
// ============================================================================

internal sealed class T6ClientConnection : IDisposable, ILuiCodClientCommands
{
    /// <summary>The route to the server (CL_AddReliableCommand, CL_WritePacket, the received messages).</summary>
    readonly IT6ClientLink link;

    readonly T6UserCmdBuilder commands = new();
    internal ILuiCodClientViewAngles CommandViewAngles => commands;
    internal void BindSpectatorCommandStage(T6UserCmdBuilder.PostMovementCommand stage)
        => commands.SpectatorCommandStage = stage ?? throw new ArgumentNullException(nameof(stage));
    internal void BindWeaponMotionCommandSource(T6CgView cg,Func<bool> enabled)=>commands.BindDamageKick(cg,enabled);
    readonly T6ClientDelivery delivery;
    /// <summary>The client's aim assist (aaGlob / atGlob, Client/T6ClientAimAssist.cs): CL_MouseMove's auto-melee arm.</summary>
    internal T6ClientAimAssist AimAssist { get; }
    double frameSeconds;
    readonly LuiCodCgameHudState hud;
    readonly LuiCodEngine clientEngine;
    readonly bool headlessSource;
    readonly LuiCodCgameHudState.SnapshotAdmissionOwner snapshotAdmissionOwner;
    int gameplayPhaseDepth;
    T6ServerEnvironment? clientScriptEnvironment;
    T6ClientScriptRuntime? clientScripts;
    T6ClientScriptWorld? clientScriptWorld;
    internal event Action<ServerSnapshot>? ActualSnapshotAdmitted;
    (int PmType, uint OtherFlags, uint Weapon)? lastTracedPlayerState;
    // The presentation owners of CG_TransitionKillcam's resource resets (T6ClientKillcamReset): the smoke grenades, the
    // destructibles, the view model marks and the entity lerp must be reset before CSC observes a rewind. A host that runs
    // client scripts without them cannot acknowledge a killcam boundary; a host with neither has no client resource to reset.
    internal T6ClientKillcamReset.Owners? KillcamResetOwners { get; set; }
    /// <summary>The killcam entity camera (cg_killcam) and the cgame entity states it reads. The presentation owner adds
    /// the lerped poses and the DObj tags (<see cref="T6ClientKillcamEntities.PresentationPose"/>).</summary>
    internal T6ClientKillcamCamera KillcamCamera { get; }
    internal T6ClientKillcamEntities KillcamEntities { get; }
    internal Action<bool, string>? LocalSoundCommand { get; set; }

    internal static bool TryParseLocalSoundCommand(string text, out bool isStop, out string alias)
    {
        isStop = false;
        alias = "";
        if (string.IsNullOrEmpty(text) || text.Length < 3 || text[1] != ' ')
            return false;
        if (text[0] == 'B') isStop = false;
        else if (text[0] == 'C') isStop = true;
        else return false;
        alias = text[2..].Trim().Trim('"');
        return alias.Length != 0;
    }
    readonly Func<LuiCodCgame, int, int> ownedKillcamEntityUpdate;
    readonly Func<int, uint?> ownedEntityNextWeapon;
    readonly Func<int, uint> ownedEntityRetainedWeapon;
    readonly Func<int, short?> ownedEntityNextType;
    readonly Action<int, int>? ownedActionSlotSelectWeapon;
    readonly Action<int>? ownedSwitchToInventoryWeapon;
    Func<int, T6.Content.LuiCod.LuiCodCEntityPose>? ownedEntityPose;   // the HUD's CG_GetEntity (the compass objectives)
    (bool Begin, ServerSnapshot Snapshot, int Time)? pendingClientScriptKillcam;
    ServerSnapshot? pendingClientScriptRespawn;

    internal T6ClientScriptWorld? ClientScriptWorld => clientScriptWorld;
    /// <summary>CG_Init made a new cgame (every gamestate: the first connect, a map change, a non-fast map_restart such as a
    /// round switch). Raised once the world is the client script owner and before CGScr_LoadClientScriptsAndAnims runs its
    /// CSC, so the presentation owners (Com_GetClientDObj, the script FX, ...) mount on each cgame, not only on the first.</summary>
    internal event Action<T6ClientScriptWorld>? ClientScriptWorldCreated;

    /// <summary>CG_CalcViewValues' CG_VisionSetApplyToRefdef(localClientNum, false) (t6mp 00446240): the view's vision
    /// set mode from the predicted player state, with the weapon-dependent predicates of the HUD gates.</summary>
    internal void ApplyVisionSetToRefdef(T6HudWeaponGates gates)
    {
        if (clientScriptWorld is not { } world || clientEngine.cgArray is not { } cg) return;
        RunClientPresentation(() => world.ApplyVisionSetToRefdef(false, new(gates.IsInfrared(cg), gates.IsTvguided(cg),
            gates.IsAirborneKillstreak(cg, KillcamEntities.NextState, ClientGame.LiveWeaponDvars.Values,
                Prediction.Host.VehicleWeapon))));
    }
    internal void RunClientPresentation(Action action)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var scope = enterHost?.Invoke();
        using var phase = EnterGameplayPhase();
        action();
    }
    // CG_RunSoundRandoms is a cgame presentation phase, separate from CSC time.
    internal void RunClientRandomSounds()
    {
        if (clientScripts?.LocalClientNum == 0 && clientScriptWorld is { HasSnapshot: true } world)
            world.AudioContext.RunRandoms(world.ClientTime, publish: world.AudioContext.PlayRandomHandler);
    }

    // The live cgame binds its actual assets and VM before receiving a gamestate.
    // Server-only harnesses do not manufacture a cgame script owner.
    internal void BindClientScripts(T6ServerEnvironment environment)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (clientScriptEnvironment is not null || delivery.ClientFieldLayout is not null)
            throw new InvalidOperationException("Client script ownership must be bound once before gamestate delivery.");
        clientScriptEnvironment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    void RequireGameplayPhase()
    {
        if (gameplayPhaseDepth <= 0) throw new InvalidOperationException("Client scripts ran outside the gameplay phase.");
    }

    void StopClientScripts()
    {
        RequireGameplayPhase();
        // Release client strings before the VM's shared string/object references.
        clientScriptWorld?.ClearLevel();
        T6ClientScriptRuntime.UnbindClientSystemStateChange(hud);
        hud.VisionSetConfigString = null; hud.VisionSetServerCommand = null;
        clientScripts?.Dispose();
        if (ownedEntityPose != null && clientEngine.CgameEntityPose == ownedEntityPose) clientEngine.CgameEntityPose = null;
        ownedEntityPose = null;
        clientScriptWorld = null; clientScripts = null; pendingClientScriptKillcam = null;
        pendingClientScriptRespawn = null;
        Prediction.EntitySource = null;
        Prediction.Movers = null;
        Prediction.EntityTracer = null;
        if (clientEngine.cgArray is { } cg) T6ClientRespawnSubsystems.ClearLevel(cg);
    }

    void ReceiveClientGamestate(IReadOnlyList<string> configstrings, int sequence)
    {
        RequireGameplayPhase();
        StopClientScripts();
        hud.ReceiveGamestate(configstrings, sequence);
        // CL_ParseGamestate: the connection is primed again; the next snapshot runs CL_FirstSnapshot.
        clock.ParseGamestate();
        CgameSnapSource = CgameNextSnapSource = null;
        // CG_Init (t6mp 00506980): Phys_Init 00506aec on every cgame. The process's one physics world (GPhysWorld.cs) is
        // already built (CL_InitOnceForAllClients), so this puts physGlob.timeLastSnapshot / timeLastUpdate back to 0.
        ClientGame.PhysWorld.Phys_Init();
        if (clientScriptEnvironment is null) return;
        _ = CaptureClientFieldProtocol(); // Authenticated hash/version must already be delivered.
        var assets = clientEngine.Assets ?? throw new InvalidOperationException("Client scripts require the live material registry.");
        var world = new T6ClientScriptWorld(ClientGame, clientEngine, RequireGameplayPhase,
            CaptureClientFieldProtocol, () => ClientGame.level_time);
        world.CameraShakeOwner = () => (ClientView ?? headlessClientView).CameraShake;
        // The turret camera of each view reads this world (CG_CalcTurretViewValues 007d63f0, Client/T6ClientTurretView.cs).
        headlessClientView.Cg.TurretView = new(world.TurretViewSource);
        if (ClientView is { } mountedView) mountedView.Cg.TurretView = new(world.TurretViewSource);
        var runtime = new T6ClientScriptRuntime(ClientGame.clientInst, clientScriptEnvironment, world,
            name => assets.RegisterMaterial(name).Header);
        world.EntityEvents = WeaponEvents.Events;
        clientScriptWorld = world; clientScripts = runtime;
        // CG_GetEntity (0069d870) for the HUD's entity readers (the compass objective draw 004b4690).
        clientEngine.CgameEntityPose = ownedEntityPose = world.HudCentPose;
        // The predicting player's GJK queries collide with this cgame's centities (gjk_query_cents, T6ClientGjkEntities.cs).
        Prediction.EntitySource = world.GjkEntitySource;
        // ... and its Pmove (handler 0) rides the carrying movers this cgame records (Client/T6ClientMovers.cs).
        Prediction.Movers = world;
        Prediction.EntityTracer = world;
        // The presentation owners of this cgame's client DObjs and script FX mount on it before any CSC runs.
        ClientScriptWorldCreated?.Invoke(world);
        // CG_Init: AimTarget_Init (t6zm 0056dd70, 006aaf7b) and CG_InitClientEntityCaches (00662070, 006aaf87); aaGlob is
        // cleared with them (AimAssist_Init).
        // The cgame reads maxclients / mapname / gametype from the serverinfo (CG_ParseServerInfo: cgs.*), not from dvars of its own.
        var serverInfo = ClientGame.ServerInfo;
        AimAssist.CgInit(serverInfo.MaxClients);
        // CG_Init: CG_RegisterGraphics registers the effect configstrings before CGScr_LoadClientScriptsAndAnims.
        world.RegisterEffects();
        runtime.Load(serverInfo.MapName, serverInfo.Gametype);
        // CG_Init (server 004592d0): CG_InitVisionSets, then CG_SetConfigValues' three vision set configstrings, before
        // the gametype's main and CScr_LoadLevel run (runtime.Start).
        world.InitVisionSets();
        world.VisionSetConfigString(0x424);
        world.VisionSetConfigString(0x425);
        world.VisionSetConfigString(0xaf2);
        // CG_ConfigStringModified's cases 0x424 / 0x425 / 0xaf2 and the server command 'o'.
        hud.VisionSetConfigString = (index, _) => world.VisionSetConfigString(index);
        hud.VisionSetServerCommand = (name, duration) => world.VisionSetServerCommand(name, duration);
        runtime.Start();
        runtime.BindClientSystemStateChange(hud);
        // CG_Init's last statement (t6mp 004587b0 tail): R_InitModifierVolumes(&cg.refdef) (t6zm 0088de70), on every cgame.
        // It runs on the refdef CG_Init's memset (0x87700 bytes of cg_t) left zero, so vieworg is the origin; the view
        // owners (exposure, world fog) re-initialize from this boundary, and refdef.worldFogMode returns to bank 1 after the
        // CSC main above. PORT-OMITTED: the rest of that memset (the port's allocated cgame keeps its other fields).
        if (clientEngine.cgArray is { } initialized)
        {
            Array.Clear(initialized.refdefVieworg);
            world.FilmPass.InitModifierVolumes();
            initialized.ModifierVolumesLifecycle.Capture(initialized, T6.Content.LuiCod.LuiCodModifierVolumesLifecycle.Kind.Initialize);
        }
    }

    byte[]? scriptPredictedImage_;

    void FinalClientScriptFrame()
    {
        if (clientScripts is null) return;
        using (T6Profile.Scope(T6ProfileScopes.ClientScriptframeAdmit)) using (T6HitchTrace.Begin("client.scriptframe.admit"))
        {
            if (Prediction.CopyPredictedImageTo(ref scriptPredictedImage_))
                clientScriptWorld!.AdmitPrediction(scriptPredictedImage_!);
            // CG_DrawActiveFrame (server 004acdc0): CG_VisionSetsUpdate on a frame that has a snapshot, before the view and
            // CG_AddPacketEntities.
            if (clientEngine.cgArray is { snap.ps.image: not null })
                clientScriptWorld!.UpdateVisionSets();
        }
        // CG_UpdateEntInfo, CG_AddPacketEntities' entity processing and the frame's script step (t6zm 007d84d0, 00437ad0).
        using (T6HitchTrace.Begin("csc.Frame")) clientScripts.Frame();
        // CG_AddPacketEntities (t6zm 00437ad0): cg.movers and each carrying mover's client record (CG_CalcEntityLerpPositions'
        // CG_UpdateMoverRecord) and each packet entity's collision link (CG_LinkEntity), Client/T6ClientMovers.cs, before this
        // frame's CG_PredictPlayerState (cg_view_mp.cpp:275 / :332). PORT-DIVERGENCE (processing point): retail links an entity
        // inside its own CG_AddPacketEntity, ahead of the script step and the fake entities; the link reads the composed scene
        // (pose, DObj, link bounds), which this client evaluates lazily as one pass over every received entity. Its only
        // readers (cg.movers, the sector lists) are the Pmove / aim assist after this point, so linking after the frame's
        // writes gives them the same values and lets one pass serve the link and everything after it, instead of a pass
        // before and another after the animation / script / fake-entity writes of Frame().
        using (T6Profile.Scope(T6ProfileScopes.ClientMovers)) using (T6HitchTrace.Begin("client.movers")) clientScriptWorld!.CG_UpdatePacketEntityMovers();
        // CG_DrawActiveFrame: after CG_AddPacketEntities, the Zombies HUD's competitive scoreboard check (t6zm 00507230).
        LuiCod.CG_DrawActiveFrame_ZombieHUDHook(clientScripts.LocalClientNum, false);
    }

    // The hash/version come only from the received game-state packet. The other
    // two gates are the client's state at the actual CSC admission, matching
    // 0056d000; they are not fields invented in the server's wire message.
    internal T6ClientFieldProtocol CaptureClientFieldProtocol()
    {
        if (gameplayPhaseDepth <= 0)
            throw new InvalidOperationException("Client-field protocol capture requires the gameplay admission owner.");
        var layout = delivery.ClientFieldLayout ??
            throw new InvalidOperationException("Client scripts require an admitted client-field game-state layout.");
        return new(layout.Hash, layout.HighestVersion, (clientEngine.clientUIActiveFlags & 1) != 0,
            clientEngine.demoPlaying);
    }
    readonly Queue<string[]> pendingReliableCommands = new();
    // A struct, returned as itself (not as IDisposable): entering a phase on the per-frame path allocates nothing.
    internal readonly struct GameplayPhase(T6ClientConnection owner) : IDisposable
    {
        public void Dispose() => --owner.gameplayPhaseDepth;
    }
    internal GameplayPhase EnterGameplayPhase()
    {
        ++gameplayPhaseDepth;
        return new GameplayPhase(this);
    }
    readonly Queue<ServerSnapshot> pendingClientSnapshots = new();
    readonly T6CgViewDriver headlessClientView = new(_ => { });
    T6CgViewDriver? clientView;
    // The mounted view takes the landing events of CG_EntityEvent (cg.landChange / cg.landTime) at its frame.
    internal T6CgViewDriver? ClientView
    {
        get => clientView;
        set
        {
            if (clientView is not null) clientView.TakeLandingEvents = null;
            clientView = value;
            WeaponEvents.Events.QueueLandings = value is not null;
            if (value is not null) value.TakeLandingEvents = WeaponEvents.Events.TakeLandings;
            if (value is not null && clientScriptWorld is { } turretWorld) value.Cg.TurretView = new(turretWorld.TurretViewSource);
        }
    }
    internal bool InKillcam => clientEngine.cgArray is { inKillCam: not 0 };
    internal byte[]? LifecyclePriorPredictionImage { get; private set; }
    ServerSnapshot? admittingSnapshot;
    T6PlayerState? admittingPlayerState;
    readonly Action<LuiCodSnapshotTransition.Action>? priorLifecycleConsumer;
    readonly Action<LuiCodSnapshotTransition.Action> ownedLifecycleConsumer;
    readonly Action<LuiCodSnapshotMessage> ownedBeforeCommands;
    /// <summary>cls.realtime: the client process' millisecond clock (Com_Frame adds each frame's msec). It is not the server's
    /// time: cl.serverTime follows it through the clock's serverTimeDelta (T6ClientClock, CL_SetCGameTime).</summary>
    double clientClockMs;
    readonly T6ClientClock clock = new();
    /// <summary>The client's server-time model (CL_SetCGameTime / CL_AdjustTimeDelta).</summary>
    internal T6ClientClock Clock => clock;
    /// <summary>The transport snapshots behind cg.snap and cg.nextSnap (the cgame pair every presentation reads; null
    /// before the first snapshot). Equal while the pair is held.</summary>
    internal ServerSnapshot? CgameSnapSource { get; private set; }
    internal ServerSnapshot? CgameNextSnapSource { get; private set; }
    /// <summary>cg.physicsTime (cg +0x48094): the clock PhysicsSystem_Update steps the physics world to.</summary>
    int cgPhysicsTime;

    // ===== t6mp 00652260: PhysicsSystem_Update [t6zm 006ea5d0] =====
    // With a cgame that has a snapshot: the first active local client (clientUIActives[lcn].flags & 1) whose connection
    // (clientUIActives[0].connectionState) is at least 4 runs Phys_RunToTime(cg.physicsTime) (00551c90, GPhysStep.cs).
    void PhysicsSystemUpdate()
    {
        if (clientEngine.cgArray is not { snap: not null })                                    // 00652265..00652272
            return;
        for (int lcn = 0; lcn < 1; ++lcn)                                                       // 00652277..00652291
            if ((clientEngine.clientUIActiveFlags & 1) != 0 && clientEngine.ClientConnectionState >= 4)   // 005630f0, 011c7848
            {
                ClientGame.PhysWorld.Phys_RunToTime(cgPhysicsTime);                                   // 0065229e..006522a5
                return;
            }
    }

    readonly Func<IDisposable>? enterHost;
    readonly Action? onDispose;
    bool disposed;
    internal bool IsDisposed => disposed;
    byte[]? entityPoseSnapshot;
    int entityPoseSequence;
    readonly Dictionary<int, (Vector3 Origin, Vector3 Angles)> entityPoses = [];
    readonly Dictionary<int, Vector3> entityVelocities = [];
    readonly T6MovementEntitySnapshot movementEntities = new();

    void ResetEntitySnapshots()
    {
        pendingClientSnapshots.Clear(); admittingSnapshot = null; admittingPlayerState = null;
        pendingClientScriptRespawn = null;
        LifecyclePriorPredictionImage = null;
        movementEntities.Reset();
        KillcamEntities.Reset();
        WeaponEvents.Reset();
        LastSnapshot = null;
        entityPoseSnapshot = null;
        entityPoses.Clear();
        entityVelocities.Clear();
    }


    internal Vector3? SnapshotEntityVelocity(int entityNum)
    {
        _ = SnapshotEntityPose(entityNum);
        return entityVelocities.TryGetValue(entityNum, out var value) ? value : null;
    }

    int ViewlockedEntNum()
    {
        if (clientEngine.cgArray is { } cg && (cg.nextSnap ?? cg.snap) is { } snap)
            return snap.ps.viewlockedEntNum;
        if (LastSnapshot is { PlayerState.Length: >= GL.playerState_s.Size } last)
            return System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(last.PlayerState.AsSpan(GL.playerState_s.viewlocked_entNum));
        return 0x3ff;
    }

    uint ClientVehicleWeapon(T6PlayerState ps) =>
        T6ClientVehicle.GetPlayerVehicleWeapon(ClientGame, ps, ViewlockedEntNum(), KillcamEntities.NextState);

    internal (Vector3 Origin, Vector3 Angles)? SnapshotEntityPose(int entityNum)
    {
        if (LastSnapshot is null || !LastSnapshot.Extensions.TryGetValue(T6ServerGame.PlayerPresentationExtension, out byte[]? bytes))
            return null;
        if (!ReferenceEquals(bytes, entityPoseSnapshot) || LastSnapshot.TransportSequence != entityPoseSequence)   // a ring snapshot refills its arrays in place
        {
            entityPoses.Clear();
            entityVelocities.Clear();
            using var input = new BinaryReader(new MemoryStream(bytes, writable: false));
            T6PresentationWire.SkipPreamble(input);
            int count = input.ReadInt32();
            if (count is < 0 or > T6GameMemory.MAX_GENTITIES) throw new InvalidDataException("Invalid entity pose count.");
            for (int i = 0; i < count; ++i)
            {
                int slot = input.ReadInt32();
                _ = input.ReadInt32(); // generation
                Vector3 origin = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                Quaternion rotation = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                Vector3 velocity = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                _ = input.ReadUInt32(); // authoritative entity eFlags used by model lighting
                int entityType = input.ReadInt32();
                if (entityType is < 1 or > 4) throw new InvalidDataException("Invalid presentation entity type.");
                Matrix4x4 axis = Matrix4x4.CreateFromQuaternion(rotation);
                Vector3 angles = new(MathF.Atan2(-axis.M13, MathF.Sqrt(axis.M11 * axis.M11 + axis.M12 * axis.M12)),
                    MathF.Atan2(axis.M12, axis.M11), MathF.Atan2(axis.M23, axis.M33));
                angles *= 180f / MathF.PI;
                if (slot is < 0 or >= T6GameMemory.MAX_GENTITIES || !entityPoses.TryAdd(slot, (origin, angles)))
                    throw new InvalidDataException("Invalid or duplicate entity pose slot.");
                entityVelocities.Add(slot, velocity);
                for (int w = 0; w < 5; ++w) _ = input.ReadUInt32(); // hidePartBits
                T6PresentationWire.SkipModels(input, input.ReadInt32());
            }
            if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("Trailing entity pose snapshot bytes.");
            entityPoseSnapshot = bytes;
            entityPoseSequence = LastSnapshot.TransportSequence;
        }
        return entityPoses.TryGetValue(entityNum, out var pose) ? pose : null;
    }

    /// <param name="enterHost">Enters the client host's thread scope (LuiCodEngine.Current: the game code reads the host's dvars and engine
    /// state through it); the live host passes its client's scope, the headless harness runs inside one already (null).</param>
    /// <param name="link">The route to the server; <paramref name="game"/> is the local link's server object (the client half reads it only
    /// through <paramref name="clientGame"/>, which defaults to the listen host's adapter over it).</param>
    public T6ClientConnection(IT6ClientLink link, T6ServerGame game, IT6PmoveWorld clientWorld, Func<byte[]> clipMapBlob,
        LuiCodCgameHudState? hud = null, int localClient = 0, Func<IDisposable>? enterHost = null, Action? onDispose = null,
        IT6ClientGame? clientGame = null)
    {
        this.link = link;
        this.enterHost = enterHost;
        this.onDispose = onDispose;
        Game = game;
        ClientGame = clientGame ?? new T6ListenClientGame(game);
        LocalClient = localClient;
        WeaponEvents = new(ClientGame.WeaponDefs, localClient);
        // CG_EntityEvent's owners on this client (T6ClientEntityEvents): the script world, CL_SetStance, the clip map.
        AimAssist = new T6ClientAimAssist(ClientGame)
        {
            TurretWeapon = ps => Prediction!.Host.TurretWeapon?.Invoke(ps) ?? 0,
            VehicleWeapon = ps => Prediction!.Host.VehicleWeapon?.Invoke(ps) ?? 0
        };
        commands.AimAssistStage = MouseAim;
        commands.LocationSelectionStage = LocationSelectionCommand;
        WeaponEvents.Events.World = () => clientScriptWorld;
        WeaponEvents.Events.ForceStance = commands.ForceStanceEvent;
        WeaponEvents.Events.WeaponSelect = commands.Weapons;
        WeaponEvents.Events.PredictedPlayerState = () => Prediction?.Predicted;
        WeaponEvents.Events.CullPoint = AimAssist.R_CullPoint;   // Ragdoll_ExplosionEvent's R_CullPoint(-100) of the primary view
        WeaponEvents.Events.WaterHeight = (origin, up, down) => T6Water.GetWaterHeight(origin, up, down, Prediction!.Host);
        commands.ExternalStanceEvents = true;
        clientEngine = LuiCodEngine.Current;
        headlessSource = hud is null;
        this.hud = hud ?? new LuiCodCgameHudState(clientEngine);
        // CG_ConfigStringModified's CS_SLOWMOTION case (CG_ParseTimeScale, Client/T6ClientSlowMotion.cs).
        this.hud.ParseTimeScale = ParseTimeScale;
        Prediction = new T6PredictionClient(new T6WeaponPmoveWorld(clientWorld, ClientGame.WeaponDefs, SnapshotEntityPose, SnapshotEntityVelocity,
            movementEntities.IsEntWalkable), clipMapBlob, localClient);
        // Prediction and server movement consume the same definitions and live weapon settings.
        // The receive path also needs these definitions before it handles a weapon server command.
        Prediction.AttachWeapons(ClientGame.WeaponDefs, ClientGame.LiveWeaponDvars);
        Prediction.Host.VehicleWeapon = ClientVehicleWeapon;
        Prediction.CapturedEntityPose = SnapshotEntityPose;
        Prediction.Host.SessionModeState = ClientGame.SessionModeStateForPmove;
        if (this.hud != null)
        {
            // Delivery executes the weapon commands once. HUD dispatch only projects
            // the resulting selection; it must not generate another input transition.
            this.hud.ServerWeaponSelect = _ => commands.Weapons.WeaponSelect;
            this.hud.ServerOffHandSelect = _ => commands.Weapons.EquippedOffHand;
            // CG_SelectWeaponIndex / CG_CycleWeapon / CG_ActionSlotDown read and write this client's cgame.
            commands.Weapons.Cgame = new T6ListenWeaponSelectCgame(clientEngine, this.hud, localClient,
                () => Prediction.DemoPlaying, () => ClientGame.WeaponRegistry.g_playerAnimTypeIndex_briefcase,
                isZombies: (ClientGame.SessionModeStateForPmove & 0x10) != 0);
            ownedActionSlotSelectWeapon = (lcn, slot) =>
            {
                if (lcn == localClient && Prediction.Predicted is { } ps && Prediction.Host.Weapons?.Defs is { } defs)
                    commands.Weapons.ActionSlotSelectWeapon(slot, ps, defs);
            };
            ownedSwitchToInventoryWeapon = lcn =>
            {
                if (lcn == localClient && Prediction.Predicted is { } ps && Prediction.Host.Weapons?.Defs is { } defs)
                    commands.Weapons.SelectInventoryWeapon(ps, defs);
            };
            clientEngine.ActionSlotSelectWeapon = ownedActionSlotSelectWeapon;
            clientEngine.SwitchToInventoryWeapon = ownedSwitchToInventoryWeapon;
        }
        delivery = new T6ClientDelivery(commands, localClient, () => Prediction.Host.Weapons?.Defs)
        {
            OnGamestate = ReceiveClientGamestate,
            OnServerCommand = text =>
            {
                if (Environment.GetEnvironmentVariable("T6_MENU_TRACE") == "1")
                    Console.Error.WriteLine($"T6 menu trace: server command {text}");
                if (RecentServerCommands.Count >= 10)
                    RecentServerCommands.Dequeue();
                RecentServerCommands.Enqueue(text.Length > 160 ? text[..160] : text);
                if (TryParseLocalSoundCommand(text, out bool isStop, out string soundAlias))
                    LocalSoundCommand?.Invoke(isStop, soundAlias);
                this.hud.ReceiveServerCommand(text);
            },
            AcceptSnapshot = snapshot =>
            {
                var owned = OwnSnapshot(snapshot);
                // CL_ParseSnapshot: the snapshot joins the client's ring and becomes cl.snap (newSnapshots); the cgame
                // reads it from the ring at its own cg.time (CG_ProcessSnapshots), not on receipt.
                pendingClientSnapshots.Enqueue(owned);
                clock.ParseSnapshot(owned.ServerTime, owned.SnapFlags);
                return Prediction.DecodeSnapshotPlayerState(owned.PlayerState);
            },
            OnSnapshot = _ => this.hud.ReceiveSnapshot(CgameSnapshotFeed.Parse(pendingClientSnapshots.Last())),
        };
        this.hud.SnapshotAdmitting = BeginClientAdmission;
        ownedBeforeCommands = _ => delivery.ExecuteSnapshotCommands(admittingSnapshot!, admittingPlayerState!);
        this.hud.BeforeSnapshotCommands = ownedBeforeCommands;
        this.hud.SnapshotAdmitted = CompleteClientAdmission;
        this.hud.SnapshotTransitioned = TransitionClientSnapshot;
        this.hud.StopZombieVoxSounds = (_, clientIndex) => clientScriptWorld?.StopZombieVoxSounds(clientIndex);   // T6ClientZombieVox.cs
        this.hud.TimeClamped = ClampClientTime;
        KillcamEntities = new T6ClientKillcamEntities(
            () => clientEngine.cgArray?.time ?? throw new InvalidOperationException("The killcam camera has no cgame clock."),
            name =>
            {
                var dvars = clientEngine.Dvars ?? throw new InvalidOperationException("The killcam camera requires the client dvar owner.");
                return dvars.GetFloat(dvars.FindVar(System.Text.Encoding.Latin1.GetBytes(name)));
            },
            weapon => ClientGame.WeaponDefs.Def(weapon),
            (start, mins, maxs, end, pass, mask) =>
                ((IT6MoveEnvironment)Prediction.Host).HandlerTrace(start, mins, maxs, end, pass, mask))
        { SnapshotPose = SnapshotEntityPose, FrameLerp = () => T6CgameLerp.Of(clientEngine.cgArray) };
        KillcamEntities.VehicleDefOwner = entity =>
        {
            if (KillcamEntities.NextState(entity) is not { } state) return null;
            if (!T6ClientVehicle.TryGetVehicleDef(ClientGame, state, out uint def)) return null;
            var z = ClientGame.Database.Memory;
            return new T6KillcamVehicleDef(
                Dist: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamDist),
                ZDist: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamZDist),
                MinDist: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamMinDist),
                ZTargetOffset: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamZTargetOffset),
                Fov: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamFOV),
                NearBlur: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamNearBlur),
                NearBlurStart: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamNearBlurStart),
                NearBlurEnd: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamNearBlurEnd),
                FarBlur: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamFarBlur),
                FarBlurStart: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamFarBlurStart),
                FarBlurEnd: z.F32(def + (uint)T6.Content.Loader.L.VehicleDef.killcamFarBlurEnd));
        };
        KillcamCamera = new T6ClientKillcamCamera(KillcamEntities);
        headlessClientView.Killcam = KillcamCamera;
        headlessClientView.KillcamCgame = () => clientEngine.cgArray;
        headlessClientView.ScriptCameraEntityPose = entNum => clientScriptWorld?.CentPose(entNum) ?? (Vector3.Zero, Vector3.Zero);
        ownedKillcamEntityUpdate = KillcamCamera.UpdateKillcamForEntity;
        // cg_entitiesArray's nextState.weapon for the HUD's owner draws (the cursor hint).
        ownedEntityNextWeapon = entity => KillcamEntities.NextState(entity) is { } state
            ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(GL.entityState_s.weapon)) : null;
        clientEngine.CgameEntityNextWeapon = ownedEntityNextWeapon;
        ownedEntityRetainedWeapon = KillcamEntities.RetainedWeapon;
        clientEngine.CgameEntityRetainedWeapon = ownedEntityRetainedWeapon;
        ownedEntityNextType = entity => KillcamEntities.NextState(entity) is { } state
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(state.AsSpan(GL.entityState_s.eType)) : null;
        clientEngine.CgameEntityNextType = ownedEntityNextType;
        this.hud.KillcamEntityUpdate = ownedKillcamEntityUpdate;
        priorLifecycleConsumer = this.hud.TransitionConsumer;
        ownedLifecycleConsumer = action =>
        {
            ApplyClientInputLifecycle(action);
            priorLifecycleConsumer?.Invoke(action);
        };
        this.hud.TransitionConsumer = ownedLifecycleConsumer;
        snapshotAdmissionOwner = this.hud.BindSnapshotAdmissionOwner(() => gameplayPhaseDepth > 0,
            waitForFirstSnapshot: !headlessSource);
    }

    // A snapshot of the in-process server already owns its arrays (ServerSnapshot.OwnsArrays): no second copy. A snapshot decoded into
    // the receiving side's 32-entry ring (RingOwned) is copied here: the cgame side keeps snapshots (and caches decodes of their arrays by
    // identity) for longer than the ring holds them, so it must own fresh objects (the ring still saves the decode-side allocation).
    static ServerSnapshot OwnSnapshot(ServerSnapshot source) => source.RingOwned ? CopyOwned(source) : source.OwnsArrays ? source : new()
    {
        SnapFlags = source.SnapFlags, ServerTime = source.ServerTime, TimeDelta = source.TimeDelta,
        TransportSequence = source.TransportSequence,
        ServerCommandSequence = source.ServerCommandSequence, PlayerState = source.PlayerState.ToArray(),
        MatchState = source.MatchState.ToArray(), ClientStates = source.ClientStates.Select(s => s.ToArray()).ToArray(),
        Extensions = source.Extensions.ToDictionary(p => p.Key, p => p.Value.ToArray())
    };

    /// <summary>A heap copy of a ring snapshot (CL_ParseSnapshot's cl.snapshots slot is reused every 32 snapshots; a snapshot kept longer is copied).</summary>
    static ServerSnapshot CopyOwned(ServerSnapshot source) => new()
    {
        OwnsArrays = true,
        SnapFlags = source.SnapFlags, ServerTime = source.ServerTime, TimeDelta = source.TimeDelta,
        TransportSequence = source.TransportSequence,
        ServerCommandSequence = source.ServerCommandSequence, PlayerState = source.PlayerState.ToArray(),
        MatchState = source.MatchState.ToArray(), ClientStates = source.ClientStates.Select(s => s.ToArray()).ToArray(),
        Extensions = source.Extensions.ToDictionary(p => p.Key, p => p.Value.ToArray())
    };


    void BeginClientAdmission(LuiCodSnapshotMessage message)
    {
        // The feed discarded the inactive initial snapshots and the ones its ring overwrote (CG_ReadNextSnapshot):
        // the retained transport images before this one go with them.
        while (pendingClientSnapshots.TryPeek(out var skipped) && skipped.ServerTime != message.serverTime &&
            ((skipped.SnapFlags & 2) != 0 || skipped.ServerTime < message.serverTime)) pendingClientSnapshots.Dequeue();
        if (!pendingClientSnapshots.TryPeek(out var source) || source.ServerTime != message.serverTime ||
            source.ServerCommandSequence != message.serverCommandSequence)
            throw new InvalidDataException("Cgame admission does not match its retained transport snapshot.");
        LifecyclePriorPredictionImage = Prediction.CapturePredictedImage();
        // CG_SetNextSnap runs at the cg.time CG_DrawActiveFrame installed from cl.serverTime (CG_SetInitialSnapshot
        // replaces it with the snapshot's serverTime for the initial / restart forms).
        admittingSnapshot = source; admittingPlayerState = Prediction.DecodeSnapshotPlayerState(source.PlayerState);
        pendingClientScriptRespawn = null;
        movementEntities.Snapshot(source); LastSnapshot = source;
        KillcamEntities.Admit(source);          // CG_SetNextSnap: the entity states CG_TransitionKillcam classifies
    }

    void ApplyClientInputLifecycle(LuiCodSnapshotTransition.Action action)
    {
        if (admittingSnapshot is null || admittingPlayerState is null)
            throw new InvalidOperationException("Client lifecycle ran outside an owned snapshot admission.");
        var view = ClientView ?? headlessClientView;
        if (action.Kind == LuiCodSnapshotTransition.ActionKind.InitialSnapshot)
        {
            // CG_SetInitialSnapshot (t6mp 0068d7f4): bgs.time = cg.time = the snapshot's serverTime.
            if (clientScriptWorld is { } clockWorld && clientEngine.cgArray is { } initialCg)
                clockWorld.CG_SetInitialSnapshotClock(initialCg.time);
            commands.InitialSnapshot(admittingPlayerState);
            if (clientEngine.clientMigrationState == 0) Respawn(0);
            // CG_ProcessSnapshots (t6zm 00594f80): AimAssist_Setup (0064c540, 00595014) after the initial transition, on
            // cg.predictedPlayerState (the snapshot's).
            if (clientScriptWorld is { } aimWorld)
                AimAssist.Setup(aimWorld, view.Cg, view.RespawnState.AlternateAimAssist, admittingPlayerState);
        }
        else if (action.Kind == LuiCodSnapshotTransition.ActionKind.Respawn) Respawn(action.Mode);
        // ResetEntity_Internal(cg_entities[ps.clientNum], mode): CG_ResetPlayerEntity clears the client's animation tree.
        else if (action.Kind == LuiCodSnapshotTransition.ActionKind.ResetEntity)
            clientScriptWorld?.ResetPlayerAnim(action.Entity, action.Mode != 0, action.PlayerState.eFlags);
        else if (action.Kind == LuiCodSnapshotTransition.ActionKind.CopyOldTransitionState)
            view.CopyOldTransitionState(admittingSnapshot.PlayerState);
        else if (action.Kind == LuiCodSnapshotTransition.ActionKind.MapRestart)
        {
            // CG_MapRestart (cg_servercmds_mp.cpp:360..362): CL_FirstSnapshot while the connection is active, so the clock
            // re-bases on the restarted server's time.
            if (clock.Active) clock.FirstSnapshot((int)clientClockMs);
            // CG_MapRestart (server 004959b0; the server commands J / U), the client script owners' part in its order:
            // CG_ShutdownEntity(&cg.predictedPlayerEntity, true), the vision set configstrings (not in demo playback),
            // CG_StopAllRumbles.
            if (clientScriptWorld is { } restarted)
            {
                restarted.ShutdownPredictedPlayer();
                restarted.FilmPass.InitModifierVolumes();
                restarted.VisionSetConfigString(0x424);
                restarted.VisionSetConfigString(0x425);
                restarted.VisionSetConfigString(0xaf2);
                restarted.Rumble.StopAllRumbles();
                // t6mp 006b02a4..006b02bb: Phys_Init only when 006186c0 finds no UI-active local client before this one;
                // the connected local client 0 is UI-active itself, so retail skips it. An inactive client 0 would make
                // 006186c0 walk below clientUIActives[0]: not a state this listen client reaches.
                if (!restarted.LocalClientUiActive)
                    throw new T6GameTrap(0x006186c0, "CG_MapRestart for a local client that is not UI-active");
                // ZM006b0edf tests local client admission before005e7440;
                // the arrays reset after rumble retirement and before CSC startup.
                if (restarted.LocalClientUiActive) Prediction.Host.EntityAnimRates.Reset();
                restarted.ClMoverInfoLevelInit();                                                  // t6zm 006b104c 00700920
            }
        }
        else if (action.Kind is LuiCodSnapshotTransition.ActionKind.KillcamBegin or LuiCodSnapshotTransition.ActionKind.KillcamEnd)
        {
            bool begin = action.Kind == LuiCodSnapshotTransition.ActionKind.KillcamBegin;
            if (begin)
            {
                // 007d22ce writes nextSnap.ps.weapAnimLeft, not the predicted
                // or mutable server playerState. All projections share this
                // retained snapshot image through the admission transaction.
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
                    admittingSnapshot.PlayerState.AsSpan(GL.playerState_s.weapAnimLeft, 4), 0x58);
                admittingPlayerState.WeapAnimLeft = 0x58;
                view.Cg.WeaponIdleTime = admittingPlayerState.WeaponIdleTime;
                commands.Weapons.ServerEquipOffHand(0, ClientGame.WeaponDefs);
            }
            // The resource resets and the script callback run once the client script world owns this snapshot
            // (CompleteClientAdmission): CG_RestartDestructibles and the exit entity loop read the admitted nextSnap.
            pendingClientScriptKillcam = (begin, admittingSnapshot, clientEngine.cgArray!.time);
        }
        void Respawn(int mode)
        {
            view.RespawnFromSnapshot(admittingPlayerState, admittingSnapshot.PlayerState,
                LifecyclePriorPredictionImage ?? [], mode, clientEngine.cgArray!.time);
            commands.Respawn(admittingPlayerState);
            if (clientScriptWorld is { } world)
            {
                T6ClientRespawnSubsystems.Reset(world, admittingSnapshot.PlayerState);
                pendingClientScriptRespawn = admittingSnapshot;
            }
        }
    }

    void CompleteClientAdmission(LuiCodSnapshotMessage _)
    {
        var source = admittingSnapshot ?? throw new InvalidOperationException("No source snapshot admission is active.");
        try
        {
            clientScriptWorld?.AdmitSnapshot(source, SnapshotEntityPose);
            if (pendingClientScriptRespawn is { } respawn)
            {
                if (!ReferenceEquals(respawn, source))
                    throw new InvalidOperationException("Respawn callback belongs to a different snapshot transaction.");
                T6ClientRespawnSubsystems.Notify(clientScripts!, clientScriptWorld!, source);
                pendingClientScriptRespawn = null;
            }
            ActualSnapshotAdmitted?.Invoke(source);
            if (Environment.GetEnvironmentVariable("T6_MENU_TRACE") == "1" && admittingPlayerState is { } traced)
            {
                uint weapon = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source.PlayerState.AsSpan(GL.playerState_s.weapon, 4));
                var state = (traced.PmType, traced.OtherFlags, weapon);
                if (lastTracedPlayerState != state)
                {
                    lastTracedPlayerState = state;
                    Console.Error.WriteLine($"T6 menu trace: admitted player state pm_type={traced.PmType} otherFlags=0x{traced.OtherFlags:x} weapon=0x{weapon:x}");
                }
            }
            if (pendingClientScriptKillcam is { } transition)
            {
                if (!ReferenceEquals(transition.Snapshot, source))
                    throw new InvalidOperationException("Killcam callback belongs to a different snapshot transaction.");
                if (KillcamResetOwners is { } owners)
                    T6ClientKillcamReset.Transition(transition.Begin, source, transition.Time, owners, clientScriptWorld,
                        clientScripts is { } scripts ? scripts.KillcamTransition : null, AimAssist);
                else if (clientScripts is not null)
                    throw new T6.Content.Gsc.GscTrapException(0x007d22a0,
                        "Client killcam scripts require the smoke / destructible / mark / entity reset owners (T6ClientKillcamReset.Owners)");
                pendingClientScriptKillcam = null;
            }
            link.CL_RefreshMeleeMovementDvars(Prediction.Host.Dvars);
            RefreshPredictionAdmission();
            CgameNextSnapSource = source;
            if (CgameSnapSource is null) CgameSnapSource = source;
            Prediction.OnSnapshot(source, clientEngine.cgArray?.time ?? clock.ServerTime);
            WeaponEvents.Snapshot(source, Prediction.ServerState!);
            WeaponEvents.Prediction(Prediction.Predicted!);
            pendingClientSnapshots.Dequeue(); admittingSnapshot = null; admittingPlayerState = null;
        }
        finally { pendingClientScriptRespawn = null; pendingClientScriptKillcam = null; }
    }

    // ===== CG_TransitionSnapshot (0049a210), the client hosts' half =====
    // snap = nextSnap: every entity's prevState takes its nextState.lerp (the client script world's entity owners, the
    // killcam entity states); the presentations read the pair through CgameSnapSource / CgameNextSnapSource.
    void TransitionClientSnapshot(LuiCodCgame cg)
    {
        CgameSnapSource = CgameNextSnapSource;
        clientScriptWorld?.TransitionSnapshot();
        KillcamEntities.Transition();
    }

    // CG_ProcessSnapshots' exit clamp (cg_snapshot_mp.cpp:87..92): physicsTime = snap->physicsTime and bgs.time = cg.time.
    // Inference: the port's snapshot carries no separate physicsTime; the server stamps both with svs.time
    // (SV_BuildClientSnapshot), so snap.serverTime stands for it.
    void ClampClientTime(LuiCodCgame cg)
    {
        cgPhysicsTime = cg.time;
        clientScriptWorld?.CG_SetInitialSnapshotClock(cg.time);
    }

    /// <summary>The server object of the local link: the listen host's own server (diagnostics, the link's direct calls). The client half reads <see cref="ClientGame"/> instead.</summary>
    public T6ServerGame Game { get; }
    /// <summary>The client game context the cgame reads (the listen host: the adapter over <see cref="Game"/>).</summary>
    internal IT6ClientGame ClientGame { get; }
    public int LocalClient { get; }
    /// <summary>The message stream CL_ReadPackets drains (the link's: the loopback records or the serializing transport's decoded output).</summary>
    public LoopbackSnapshotTransport Transport => link.Transport;
    public T6PredictionClient Prediction { get; }
    internal T6ClientWeaponEvents WeaponEvents { get; }

    /// <summary>The newest snapshot delivered (the HUD feed's inputs in tests).</summary>
    public ServerSnapshot? LastSnapshot { get; internal set; }


    /// <summary>The session ended (the server's killServer handling consumed it).</summary>
    public bool SessionEnded => link.SessionEnded;

    void RefreshPredictionAdmission() => Prediction.SynchronousClients =
        T6.Content.LuiCod.Dvars.Dvar_GetBool(ClientGame.Dvars.Dvar_FindVar("g_synchronousClients"));

    /// <summary>The input reset the session-end teardown owes the client (SV_Frame killServer: commands.ResetInput).</summary>
    internal void ResetInput() => commands.ResetInput();

    /// <summary>
    /// The local client joins (CL_Connect / CL_ParseGamestate on the local link): the link connects, sends the gamestate and the
    /// client enters the world. The client clock starts at the server's time. The gametype script spawns the player once the menus are
    /// answered (<see cref="SendCommand"/>).
    /// </summary>
    public void ConnectLocalClient(string userinfo, byte[]? stats = null)
    {
        using var gameplayPhase = EnterGameplayPhase();
        pendingReliableCommands.Clear();
        commands.ResetInput();
        delivery.Reset();
        ResetEntitySnapshots();
        using var scope = enterHost?.Invoke();
        link.CL_Connect(LocalClient, userinfo, stats);
        Deliver();
        // The client frame that follows the first snapshot's receipt: CL_SetCGameTime (CL_FirstSnapshot) and the cgame's
        // CG_ProcessSnapshots (CG_SetInitialSnapshot), so the prediction holds the initial player state.
        ClientCgameFrame();
        commands.ResetInput(Prediction.Predicted);
    }

    /// <summary>
    /// A client that joined a server it does not host (task C1) enters CG_Init: the link's handshake already ran (T6NetClientLink.CL_Connect
    /// was called by the connect command's driver, not here) and its gamestate is queued on the link's transport, so this only does what
    /// <see cref="ConnectLocalClient"/> does after the link connected: the gamestate is delivered (CL_ParseGamestate -> CG_Init) and the
    /// first client frame runs. Snapshots that arrived while the level loaded are queued behind the gamestate.
    /// </summary>
    public void ConnectRemoteClient()
    {
        using var gameplayPhase = EnterGameplayPhase();
        pendingReliableCommands.Clear();
        commands.ResetInput();
        delivery.Reset();
        ResetEntitySnapshots();
        using var scope = enterHost?.Invoke();
        Deliver();
        ClientCgameFrame();
        commands.ResetInput(Prediction.Predicted);
    }

    /// <summary>cls.servername is "localhost" (CL_SetCGameTime's listen-client arm: a snapshot behind the last frame re-syncs instead of
    /// being an error). True for the in-process link; a remote client sets it false (retail: any other server name).</summary>
    internal bool ClockLocalhost { get; set; } = true;

    /// <summary>A client command (the console's "cmd ..." / a menu answer: <c>mr serverId menu response</c>).</summary>
    public void SendCommand(params string[] args)
    {
        if (disposed || link.SessionEnded) return;
        using var scope = enterHost?.Invoke();
        if (Environment.GetEnvironmentVariable("T6_MENU_TRACE") == "1")
            Console.Error.WriteLine($"T6 menu trace: client command {string.Join(' ', args)}");
        link.CL_AddReliableCommand(LocalClient, args);
    }

    /// <summary>
    /// CL_AddReliableCommand towards this server (the client's `cmd` console command and the LUI menu responses): the line is tokenized
    /// (Cmd_TokenizeString: blanks separate, double quotes group) and handed to the game's ClientCommand at once, as a listen server's
    /// packet.
    /// </summary>
    void ILuiCodClientCommands.AddReliableCommand(int localClientNum, string text)
    {
        if (disposed || link.SessionEnded) return;
        // NOT RETAIL, flow scripts only (T6ListenServerFlowHarness.Remote.cs sets it): `cmd cmd mr $serverid $menu(team_marinesopfor) spectator` names the
        // server id and the menu index a script cannot know in advance.
        if (FlowCommandExpander is { } expand && text.Contains('$'))
            text = expand(text);
        // UI receives commands; the actor-owned server phase executes them in
        // transport order. Never retain an actor logger/native query in UI.
        if (headlessSource || gameplayPhaseDepth > 0) SendCommand(Tokenize(text));
        else
        {
            // Bound the phase handover by the source reliable-command backup
            // (0x80 slots); admission failure never silently drops a menu response.
            if (pendingReliableCommands.Count >= 128)
                throw new InvalidOperationException("The source client reliable command handover is full.");
            pendingReliableCommands.Enqueue(Tokenize(text));
        }
    }

    /// <summary>The last ten server commands this cgame received (diagnostics: flow --verbose prints them at the first snapshot).</summary>
    internal Queue<string> RecentServerCommands { get; } = new();

    /// <summary>The flow harness' expansion of `$serverid` / `$menu(name)` in a client command (null in the game).</summary>
    internal Func<string, string>? FlowCommandExpander { get; set; }

    void ILuiCodClientCommands.MapRestart(bool fast) => link.CL_MapRestart(fast);

    void ILuiCodClientCommands.Shutdown(string reason)
    {
        if (disposed || link.SessionEnded) return;
        // Console killserver/disconnect run Com_Shutdown, without calling script
        // exitlevel or manufacturing an intermission. The shared frame gate owns teardown.
        link.Com_Shutdown(reason);
    }

    static string[] Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (!quoted && char.IsWhiteSpace(c))
            {
                if (any)
                    tokens.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any)
            tokens.Add(current.ToString());
        return [.. tokens];
    }

    // Com_Frame's first client piece: Com_UpdateSlowMotion, then the reliable commands the UI handed over during the last frame.
    internal void BeginComFrame(double deltaSeconds)
    {
        ComFrameSlowMotion(deltaSeconds);
        while (pendingReliableCommands.TryDequeue(out var reliable)) SendCommand(reliable);
    }

    // CL_MapRestart / CL_ParseGamestate for a restarted server: everything the client resets after SV_MapRestart and before the
    // restarted server's gamestate is sent.
    internal void ResetForRestart()
    {
        clientEngine.keyCatchers &= ~KeyCatchLocationSelection;
        clientEngine.locSelInputState = 0;
        Prediction.ResetForRestart();
        ResetEntitySnapshots();
        commands.ResetInput();
        // A full gamestate establishes a new reliable-command base and clears stale HUD commands.
        delivery.Reset();
    }

    // cls.realtime advances by the whole frame (Com_Frame). Server time that a stall dropped above is not owed to
    // the client: the clock's CL_AdjustTimeDelta pulls cl.serverTime back onto the snapshots (halving, hard reset).
    internal void AdvanceClock(double stepMs)
    {
        clientClockMs = Math.Min(clientClockMs + stepMs, int.MaxValue - 1.0);
        frameSeconds = stepMs * 0.001;
    }

    // CL_ReadPackets (CL_ParseSnapshot: the snapshots the server frames sent join the client's ring).
    internal void ReadPackets() => Deliver();

    /// <summary>
    /// CL_Frame after CL_ReadPackets with this frame's input. Returns the predicted playerState (null before the first snapshot reached
    /// the prediction).
    /// </summary>
    internal T6PlayerState? ClientFrame(in T6InputSample input, bool restarted)
    {
        // CL_SetCGameTime, then CG_DrawActiveFrame(cl.serverTime): the cgame clock and CG_ProcessSnapshots.
        if (!ClientCgameFrame()) return Prediction.Predicted;
        if (restarted) commands.ResetInput(Prediction.Predicted);
        // CG_AddPacketEntities (cg_view_mp.cpp:275; CG_UpdateEntInfo:270 before it): every centity's mover record, script
        // frame and composed DObj / pose for this cg.time, BEFORE CL_Input (:331) and CG_PredictPlayerState (:332) read them.
        // The Pmove below and the snapshot replay therefore read composed state instead of evaluating poses on demand.
        using (T6Profile.Scope(T6ProfileScopes.ClientScriptframe)) using (T6HitchTrace.Begin("client.scriptframe")) FinalClientScriptFrame();
        // CG_PredictPlayerState (cg_view_mp.cpp:332): from nextSnap.ps, the commands up to cl.serverTime.
        int cgTime = clientEngine.cgArray?.time ?? clock.ServerTime;
        using (T6Profile.Scope(T6ProfileScopes.ClientPrediction)) { RefreshPredictionAdmission(); Prediction.Update(cgTime); }
        T6UserCmd cmd;
        using (T6Profile.Scope(T6ProfileScopes.ClientCommand))
        {
            bool sprinting = Prediction.Predicted is { } p && (p.PmFlags & T6PmFlags.Sprint) != 0;
            // CL_FinishMove (004d7b80): cmd->serverTime = cl.serverTime.
            cmd = commands.Build(input, clock.ServerTime, sprinting, Prediction.Predicted, Prediction.Host.Weapons?.Defs);
            link.CL_RefreshMeleeMovementDvars(Prediction.Host.Dvars);
            link.CL_WritePacketAcknowledge(LocalClient, delivery.Acknowledgment);
        }
        using (T6Profile.Scope(T6ProfileScopes.ClientPredict)) Prediction.AddCommand(cmd);
        using (T6Profile.Scope(T6ProfileScopes.ClientWeaponevents)) if (Prediction.Predicted is { } predicted) WeaponEvents.Prediction(predicted);
        using (T6Profile.Scope(T6ProfileScopes.SvClientThinkLocal)) link.CL_WritePacket(LocalClient, cmd);
        return Prediction.Predicted;
    }

    /// <summary>
    /// CG_DrawActiveFrame's aim work, after the host's view frame (CG_CalcViewValues): AimAssist_BackupPlayerState,
    /// AimTarget_UpdateClientTargets, the scene's dpvs planes and AimAssist_UpdateScreenTargets. A host calls it after
    /// <see cref="T6CgViewDriver.PredictionFrame"/> on its client view.
    /// </summary>
    internal void AimAssistFrame()
    {
        if (disposed || link.SessionEnded || !AimAssist.Initialized || clientScriptWorld is not { HasSnapshot: true } world ||
            Prediction.Predicted is not { } predicted) return;
        var view = ClientView ?? headlessClientView;
        RunClientPresentation(() => AimAssist.DrawActiveFrame(world, view.Cg, view.RespawnState.AlternateAimAssist, predicted));
    }

    // ===== t6zm 004fbd20: CL_MouseMove's aim-assist arm (004fbdc8..004fbeff) =====
    // The early returns on cl->snap.ps (pm_flags 0x800, weaponstate 0x2c; eFlags2 0x40000 outside the pause zeroing),
    // then with a non-gamepad last input (005bd210) and CG_ShouldUpdateViewAngles (00528dd0): AimAssist_UpdateMouseInput on
    // the command's buttons and the view angles; its pitch / yaw replace cl->viewangles, its melee charge goes to the command.
    void MouseAim(T6UserCmd cmd, int lastInput, ref float pitch, ref float yaw)
    {
        if (!AimAssist.Initialized || Prediction.ServerState is not { } snap) return;
        bool demo = Prediction.DemoPlaying;
        if ((snap.PmFlags & 0x800) != 0 || snap.Weaponstate == 0x2c) return;
        bool zeroedForPause = (snap.OtherFlags & 0x400) != 0 && !demo;
        if (!zeroedForPause && !demo && (snap.EFlags2 & 0x40000) != 0) return;
        if (lastInput == 0) return;
        if (demo) throw new T6.Content.Gsc.GscTrapException(0x00469000, "CG_ShouldUpdateViewAngles: the demo-playback arm is not ported");
        if (clientEngine.keyCatchers != 0 && clientEngine.currentMenuType != 8) return;
        var output = AimAssist.UpdateMouseInput(cmd.ButtonBits0, cmd.ButtonBits1, pitch, yaw, AimDeltaTime);
        pitch = output.Pitch;
        yaw = output.Yaw;
        cmd.MeleeChargeEnt = output.MeleeChargeEnt;
        cmd.MeleeChargeDist = output.MeleeChargeDist;
        // NOT RETAIL: T6_AIM_TRACE=1 prints each command that carries a melee charge target.
        if (output.MeleeChargeEnt != 0x3ff && Environment.GetEnvironmentVariable("T6_AIM_TRACE") == "1")
            Console.WriteLine($"aim: auto-melee target {output.MeleeChargeEnt} dist {output.MeleeChargeDist} yaw {output.MeleeChargeYaw} " +
                $"(cmd {cmd.ServerTime}, screen targets {AimAssist.ScreenTargetCount}, aim targets {AimAssist.TargetCount})");
    }

    // t6zm 004d3bf0 at CL_CreateCmd 007e76ed: the client frame time in seconds through the view time-scale lerp, (scale *
    // (seconds * 1000)) * 0.001, at least 0.001 (T6SlowMotion.ViewFrameSeconds). The scale stays 1 until a CS_SLOWMOTION
    // (0xe) configstring starts a lerp.
    float AimDeltaTime() => SlowMotion.ViewFrameSeconds((float)frameSeconds);

    /// <summary>g_slowmoCommon / com_codeTimeScale / com_frameTime of the client process (Client/T6ClientSlowMotion.cs).</summary>
    internal T6SlowMotion SlowMotion { get; } = new();
    // com_frameTime's source: the host's real clock (the frames' unscaled sum).
    double processClockMs;

    // CG_ConfigStringModified case 0xe (t6zm 007cffce): CG_ParseTimeScale (004b9750) on this client's cgame.
    void ParseTimeScale(string configstring, int cgTime)
    {
        SlowMotion.CG_ParseTimeScale(configstring, cgTime);
        // CG_ParseTimeScale sets cg.slowMotionModified: the next CL_SetCGameTime (t6zm 00570860..00570872) runs
        // CL_AdjustTimeDelta (007e7bf0) and clears it.
        slowMotionModified = true;
    }
    bool slowMotionModified;

    // ===== t6zm 0088b304..0088b478: Com_Frame's slow motion =====
    // Com_UpdateSlowMotion (0088b304..0088b38d) with the frame's msec (com_frameTime's step); Com_TimeScaleMsec's
    // com_codeTimeScale then scales the listen server frame msec in T6ListenServer.Step (CL_Frame keeps real msec) and
    // is passed to T6ClientClock.SetCGameTime so CL_AdjustTimeDelta tracks the dilated snapshots.
    internal void ComFrameSlowMotion(double deltaSeconds)
    {
        processClockMs = Math.Min(processClockMs + deltaSeconds * 1000.0, int.MaxValue - 1.0);
        int frameTime = (int)processClockMs;
        int msec = unchecked(frameTime - SlowMotion.FrameTime);
        SlowMotion.FrameTime = frameTime;
        SlowMotion.UpdateSlowMotion(msec);
    }

    // CL_ParseSnapshot / CL_ParseGamestate: everything the server queued for the local client, in arrival order. Receipt
    // only: the cgame reads the snapshots from the ring in its own frame (ClientCgameFrame).
    internal void Deliver()
    {
        using (T6Profile.Scope(T6ProfileScopes.ClientDeliver)) delivery.Deliver(Transport);
    }

    // CL_Frame's cgame half: CL_SetCGameTime (T6ClientClock), then CG_DrawActiveFrame(cl.serverTime): bgs.time / oldTime =
    // the previous cg.time, cg.time = cg.physicsTime = cl.serverTime (cg_view_mp.cpp:115..123), CG_ProcessSnapshots
    // (:155; LuiCodCgameHudState.CG_ProcessSnapshots through the admission owner) and, for the first active local
    // client, PhysicsSystem_Update. False while the connection is not active (CL_SetCGameTime returned before
    // CL_FirstSnapshot): no cgame frame and no usercmd (PORT-DIVERGENCE: retail creates commands from CA_PRIMED on, at the
    // cl.serverTime of no snapshot; the server clamps those, so none is sent here).
    bool ClientCgameFrame()
    {
        var result = clock.SetCGameTime((int)clientClockMs, new T6ClientClock.Frame(
            Zombies: (ClientGame.SessionModeStateForPmove & 0x10) != 0, TimeScale: SlowMotion.CodeTimeScale, Localhost: ClockLocalhost,
            Paused: false, SlowMotionModified: slowMotionModified), out bool slowMotionConsumed);
        if (slowMotionConsumed) slowMotionModified = false;
        if (result != T6ClientClock.SetResult.Running) return false;
        // CG_DrawActiveFrame (t6mp 0055ca9d): bgs.time = the cg.time the previous client frame left (the client mover
        // clock, Client/T6ClientScriptMovers.cs), then the frame's clock.
        clientScriptWorld?.CG_DrawActiveFrameClock();
        if (clientEngine.cgArray is { } cg) cg.time = clock.ServerTime;
        cgPhysicsTime = clock.ServerTime;
        using (T6Profile.Scope(T6ProfileScopes.ClientAdmit))
        {
            try { snapshotAdmissionOwner.Admit(); }
            finally { pendingClientScriptRespawn = null; }
        }
        UpdateLocationSelectionCatcher();
        // CG_DrawActiveFrame (t6mp 0055cb97..0055cba4): after CG_ProcessSnapshots, CL_IsFirstActiveLocalClient (the one local
        // client) -> PhysicsSystem_Update: the listen server's physics world steps on the client's clock (GPhysStep.cs).
        PhysicsSystemUpdate();
        return true;
    }

    const uint KeyCatchLocationSelection = 4u;

    void UpdateLocationSelectionCatcher()
    {
        if (clientEngine.cgArray is not { } cg)
            return;
        var ps = cg.predictedPlayerState;
        bool shouldSelect = ps.locationSelectionInfo != 0 && (ps.otherFlags & 0x1a) == 0;
        bool wasSelecting = (clientEngine.keyCatchers & KeyCatchLocationSelection) != 0;
        if (shouldSelect && !wasSelecting)
        {
            clientEngine.keyCatchers |= KeyCatchLocationSelection;
            clientEngine.locSelInputState = 0;
            cg.ResetLocationSelection();
        }
        else if (!shouldSelect && wasSelecting)
        {
            clientEngine.keyCatchers &= ~KeyCatchLocationSelection;
            clientEngine.locSelInputState = 0;
            cg.ResetLocationSelection();
        }
    }

    bool LocationSelectionCommand(in T6InputSample input, T6UserCmd cmd) =>
        ApplyLocationSelection(clientEngine, input, cmd, frameSeconds);

    internal static bool ApplyLocationSelection(LuiCodEngine engine, in T6InputSample input, T6UserCmd cmd, double frameSeconds)
    {
        if ((engine.keyCatchers & KeyCatchLocationSelection) == 0 ||
            engine.cgArray is not { } cg ||
            cg.predictedPlayerState.locationSelectionInfo == 0)
            return false;

        float dt = (float)Math.Clamp(frameSeconds > 0.0 ? frameSeconds : 0.016, 0.001, 0.1);
        float dx = -input.LookYawLeft * (1f / 180f) + input.MoveRight * (dt * 0.8f);
        float dy = input.LookPitchDown * (1f / 180f) - input.MoveForward * (dt * 0.8f);

        int inputState = engine.locSelInputState;
        if (inputState == 2)
        {
            if (dx != 0f || dy != 0f)
            {
                var dir = new Vector2(cg.selectedYaw.X + dx * 4f, cg.selectedYaw.Y + dy * 4f);
                float len = dir.Length();
                if (len > 1e-4f)
                    cg.selectedYaw = new Vector3(dir.X / len, dir.Y / len, 0f);
            }
        }
        else
        {
            cg.selectedLocation[0] = Math.Clamp(cg.selectedLocation[0] + dx, 0f, 1f);
            cg.selectedLocation[1] = Math.Clamp(cg.selectedLocation[1] + dy, 0f, 1f);
        }

        cmd.SelectedLocationX = (sbyte)Math.Clamp((int)MathF.Round(cg.selectedLocation[0] * 255f) - 128, -128, 127);
        cmd.SelectedLocationY = (sbyte)Math.Clamp((int)MathF.Round(cg.selectedLocation[1] * 255f) - 128, -128, 127);
        float yawDeg = MathF.Atan2(cg.selectedYaw.Y, cg.selectedYaw.X) * (180f / MathF.PI);
        if (yawDeg < 0f)
            yawDeg += 360f;
        cmd.SelectedYaw = (byte)((int)(yawDeg * 0.5f) & 0xff);

        if (inputState == 1)
        {
            engine.locSelInputState = 0;
            cmd.ButtonBits0 |= 0x8000u;
            cg.lastTimeSelected = cg.time;
            if (cg.predictedPlayerState.locationSelectionType == 3)
            {
                for (int i = 0; i < cg.selectedLocations.Length; ++i)
                {
                    if (cg.selectedLocations[i].X == -1f && cg.selectedLocations[i].Y == -1f)
                    {
                        cg.selectedLocations[i] = new Vector2(cg.selectedLocation[0], cg.selectedLocation[1]);
                        break;
                    }
                }
            }
        }
        else if (inputState == 3)
        {
            engine.locSelInputState = 0;
            cmd.ButtonBits0 |= 0x4000u;
        }
        return true;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        using var scope = enterHost?.Invoke();
        using var gameplayPhase = EnterGameplayPhase();
        StopClientScripts();
        disposed = true;
        snapshotAdmissionOwner.Dispose();
        pendingReliableCommands.Clear();
        if (hud.SnapshotAdmitting == BeginClientAdmission) hud.SnapshotAdmitting = null;
        if (hud.BeforeSnapshotCommands == ownedBeforeCommands) hud.BeforeSnapshotCommands = null;
        if (hud.SnapshotAdmitted == CompleteClientAdmission) hud.SnapshotAdmitted = null;
        if (hud.TransitionConsumer == ownedLifecycleConsumer) hud.TransitionConsumer = priorLifecycleConsumer;
        if (hud.KillcamEntityUpdate == ownedKillcamEntityUpdate) hud.KillcamEntityUpdate = null;
        if (clientEngine.CgameEntityNextWeapon == ownedEntityNextWeapon) clientEngine.CgameEntityNextWeapon = null;
        if (clientEngine.CgameEntityRetainedWeapon == ownedEntityRetainedWeapon) clientEngine.CgameEntityRetainedWeapon = null;
        if (clientEngine.CgameEntityNextType == ownedEntityNextType) clientEngine.CgameEntityNextType = null;
        if (clientEngine.ActionSlotSelectWeapon == ownedActionSlotSelectWeapon) clientEngine.ActionSlotSelectWeapon = null;
        if (clientEngine.SwitchToInventoryWeapon == ownedSwitchToInventoryWeapon) clientEngine.SwitchToInventoryWeapon = null;
        clientEngine.keyCatchers &= ~KeyCatchLocationSelection;
        clientEngine.locSelInputState = 0;
        link.CL_Disconnect();
        pendingClientSnapshots.Clear(); admittingSnapshot = null; admittingPlayerState = null;
        LifecyclePriorPredictionImage = null;
        headlessClientView.Dispose();
        // T6_EVENT_STATS=1: the events this session dispatched, by number (Docs/T6ClientEntityEvents.md).
        if (Environment.GetEnvironmentVariable("T6_EVENT_STATS") == "1") Console.WriteLine(WeaponEvents.Events.Summary());
        // Map end: the serializing transport's bytes per snapshot and encode / decode cost (Net/T6SnapshotWire.cs T6WireStats).
        if (T6SnapshotWire.Stats.Summary() is { } wireSummary) { Console.WriteLine(wireSummary); T6SnapshotWire.Stats.Reset(); }
        WeaponEvents.Reset();
        try { Prediction.Dispose(); }
        finally
        {
            onDispose?.Invoke();
        }
    }
}
