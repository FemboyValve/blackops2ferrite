using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// The local player's engine glue: it samples the input devices (or the probe), steps the engine-independent simulation
/// (<see cref="T6LocalPlayerSim"/>: usercmd builder + the shared retail pmove, the same code the dedicated server runs per
/// client), mirrors the resulting playerState onto the Ferrite actor, and hands the retail first-person view
/// (<see cref="T6CgViewDriver"/>) to the engine camera. It holds no movement rule of its own: stance, look, ladders, water,
/// jumps and prone all come out of the ported retail routines, which read only the command and the playerState.
/// </summary>
[FeClass(SchematicType = true, Schematicable = true, Category = "BlackOps2")]
public class WalkingCharacter : OCharacter
{
    /// <summary>
    /// T6 player hull: bg_pmove playerMins (-15,-15,0) / playerMaxs (15,15,70) (t6mp 0x00ab6c50 / 0x00ab6c5c), which
    /// the server traces as a capsule (G_TraceCapsule): radius 15, height 70. The hull's origin is its bottom.
    /// </summary>
    public const float HullRadius = 15f, HullHalfHeight = 35f;
    /// <summary>player_standingViewHeight (bg_misc dvar default 60): the standing camera height above the origin.</summary>
    public const float StandingViewHeight = 60f;

    public WalkingCharacter()
    {
        SetCapsuleSize(HullRadius, HullHalfHeight);
        // BaseEyeHeight is measured from the capsule centre, retail's view height from the hull bottom.
        BaseEyeHeight = StandingViewHeight - HullHalfHeight;
        view = new T6CgViewDriver(Log, T6LiveScopedViewDvars.Refresh);
    }

    // Input mapping (platform): degrees of view turn per unit of the look axis. The retail client scales its mouse by
    // m_yaw / m_pitch and the profile sensitivity; that mapping is the input layer's, not the pmove's.
    const float LookSensitivity = 0.12f;

    readonly T6MoveProbe? probe = T6MoveProbe.FromEnvironment();
    readonly bool profileFixture = Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1";
    int profileStatusSecond = -1;
    // The engine tick of the latest fixed step: World.TryGetTickContext answers NotInTick from the frame update.
    ulong? profileEngineTick;
    // NOT RETAIL, off by default: the combat benchmark's frame-step evidence (Server/T6ProfileCombatFixture.cs).
    readonly T6ProfileCombatView? combatView = T6ProfileCombatView.FromEnvironment();
    bool combatStarted;
    readonly T6CgViewDriver view;
    T6LocalPlayerSim? sim;
    // The Ferrite capsule mirrors the hull top the stance code set (retail's pm->maxs.z).
    float mirroredHullHeight = T6PlayerHull.StandMaxsZ;
    float mirroredHullRadius = HullRadius;
    int probeLogged = -1;
    // The rendered frame to client frame time base (T6ClientFrameClock): sub-millisecond frames carry over.
    T6ClientFrameClock frameClock;
    bool listenProbeDone, listenProbeSummary;
    int listenProbeCommandTime = -1, listenProbeCameraSlot = -1;
    bool probeSawSprint, probeSawDive, probeSawDiveAir, probeSawLanding, probeSawExit, probeSawStand;

    // T6_LISTEN_SERVER=1 (Server/T6ListenServerHost.cs): the game is a listen server; the local player is the server's client.
    FerritePmoveWorld? pmoveWorld;
    WaterPlaneSet? worldWaterPlanes;
    byte[]? clipMapBlob;
    IT6ClientSession? listenServer;   // the listen host (T6ListenServer) or a remote client (T6RemoteClientSession, task C1)
    T6EngineNavigationBridge? engineNavigation;
    T6EngineNavCrowd? engineNavCrowd;
    // The cgame half of the listen host: every client-side read below goes through it.
    T6ClientConnection? listen => listenServer?.Client;
    T6WeaponReticleFrame? weaponReticle;
    T6WeaponPresentation? weaponPresentation;
    T6ViewmodelPrefetch? viewmodelPrefetch;
    int classPredictionSnapshotTime = int.MinValue;
    T6ClientFxScene? clientFxScene;
    T6ClientGlassRenderer? clientGlassRenderer;
    T6ClientDestructibleCensus? destructibleCensus;
    T6ClientDebrisBodies? destructibleDebris;
    T6ClientDynEntOwner? clientDynEnts;
    T6ClientDestructiblePresentation? destructiblePresentation;
    T6ClientDestructibleSession? destructibleSession;
    T6ClientViewExposure? clientViewExposure;
    // The view's one PostProcessSettings (G-B2a): retail's exposure as the E1 scene colour encoding.
    T6ViewPostProcess? viewPostProcess;
    // Original retail DXBC world renderer owner (B8, active only when T6WorldProgramsConfig.IsOriginal).
    T6WorldOriginalProgramsHost? worldOriginalPrograms;
    T6ClientViewWorldFog? clientViewWorldFog;
    // The T6View collection (G-B2b): the frame's sky / HDR code constants.
    T6ClientViewCollection? clientViewCollection;
    // Live Zombies additional post-FX blendable pass (G-B8c/d: flame, electrified, transported, poison, revive, killcam DOF).
    T6AdditionalPostFxPass? additionalPostFx;
    float lastAppliedClockTimeScale = 1.0f;
    T6ClientPostEffects? filmPostFx;
    T6ClientFxaaPass? fxaaPostFx;
    T6RemotePlayerPresentation? remotePlayers;
    T6ReceivedCgameModelScene? receivedModels;
    T6ClientAudioPoseOwner? clientAudioPoses;
    T6ClientAudioEngine? clientAudioEngine;
    T6ClientHoldBreath.Effects? holdBreathEffects;
    readonly T6OverheadNameScanner overheadNameScanner = new();
    Action<T6ClientWeaponEvents.Fire, T6PlayerState?>? weaponFireAudioHandler;
    Action<T6ClientWeaponEvents.Fire, T6PlayerState?>? weaponFireCompassHandler;
    // The cgame's refdef.primaryLights as keyed overrides of the world-record lights (G-B6b, T6PrimaryLightPublication.cs).
    T6PrimaryLightPublication? primaryLightPublication;
    // Mounts the per-cgame owners above (receivedModels, clientAudioPoses, the CSC FX binding) on every cgame.
    T6CgameOwnerMount? cgameOwners;
    bool listenFailed;
    bool movementOnlyLogged;

    protected override void OnStart()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(T6.Content.T6ContentPlugin.StaticInspectionMapVariable)))
            throw new InvalidOperationException("WalkingCharacter cannot start in static map inspection.");
        MovementMode = Ferrite.Managed.MovementMode.Custom;
        CollisionQueryGeometry geometry = World.GetCollisionQueryGeometry();
        pmoveWorld = new FerritePmoveWorld(World, geometry);
        worldWaterPlanes = T6Water.TryRegisterWorldWater(World, geometry, Log);
        sim = new T6LocalPlayerSim(pmoveWorld);
        LoadClipMap();

        // Retail convention: ps->origin is the hull bottom and pm->mins/maxs are (-15,-15,0)/(15,15,70|50|30). The actor
        // Position is the capsule centre, a view synced from ps.Origin.
        sim.Spawn(Position - new Vector3(0, 0, HullHalfHeight), Velocity, ControlRotation.Pitch, ControlRotation.Yaw);
        T6.Content.T6ContentPlugin.PublishClientPlayerOrigin(sim.Ps.Origin);
        var (mouseSensitivity, invertPitch) = T6.Content.T6ContentPlugin.ClientLookSettings;
        SyncLookResponse(ComputeLookScale(mouseSensitivity), invertPitch);
        Log($"Black Ops II core player movement started (capsule {CapsuleRadius}/{CapsuleHalfHeight}, eye {BaseEyeHeight}, " +
            $"CM {geometry.Triangles.Count} triangles/{geometry.Brushes.Count} brushes).");
        // Weapon contract: retail has no weapons without a game (the playerState's weapon, ammo and loadout come from the server's
        // snapshots), so this local simulation is MOVEMENT ONLY. The weapon-enabled client is the server-backed one.
        Log(T6ListenServerHost.Requested
            ? "weapon client: server-backed; the weapon definitions, loadout and ammo come from the listen server's game."
            : "weapon client: none. This is the MOVEMENT-ONLY local simulation (no weapon definitions, loadout or ammo); " +
              "T6_LISTEN_SERVER=0 explicitly selected movement-only play.");
    }

    protected override void OnStop()
    {
        try { SyncWorldClockTimeScale(1.0f); } catch { }
        overheadNameScanner.Reset();
        // The session's weapon registry goes away with the session: the view releases it and the listen client stops.
        try
        {
            try
            {
                try { cgameOwners?.Dispose(); }
                finally
                {
                    cgameOwners = null;
                    if (listen is not null)
                    {
                        if (weaponFireAudioHandler is not null)
                        {
                            listen.WeaponEvents.Fired -= weaponFireAudioHandler;
                            weaponFireAudioHandler = null;
                        }
                        if (clientAudioEngine is not null) clientAudioEngine.WeaponSounds = null;
                        if (weaponFireCompassHandler is not null)
                        {
                            listen.WeaponEvents.Fired -= weaponFireCompassHandler;
                            weaponFireCompassHandler = null;
                        }
                        if (listen.ClientScriptWorld is { } stopGlassWorld && clientGlassRenderer is not null)
                        {
                            stopGlassWorld.GlassStateChanged -= clientGlassRenderer.OnGlassStateChanged;
                            stopGlassWorld.GlassReset -= clientGlassRenderer.OnGlassReset;
                        }
                        listen.LocalSoundCommand = null;
                    }
                    if (remotePlayers is not null) remotePlayers.OnMissileEvaluated = null;
                    if (T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine is { } ce)
                    {
                        ce.ClientLocalSound = null;
                        ce.CgPlayEntitySoundAlias = null;
                        ce.CgPlayEntitySoundAliasVolume = null;
                    }
                    var audio = clientAudioEngine;
                    clientAudioEngine = null;
                    audio?.ResetGameSounds();
                }
            }
            finally
            {
                try
                {
                    if (clientFxScene is not null)
                    {
                        clientFxScene.Destructibles = null;
                        clientFxScene.DebrisBodies = null;
                    }
                    try { destructibleSession?.Dispose(); }
                    finally
                    {
                        destructibleSession = null;
                        try { destructiblePresentation?.Dispose(); }
                        finally
                        {
                            destructiblePresentation = null;
                            try { destructibleDebris?.Dispose(); }
                            finally { destructibleDebris = null; destructibleCensus = null; }
                        }
                    }
                    clientGlassRenderer?.Dispose();
                    clientGlassRenderer = null;
                    clientFxScene?.Dispose();
                }
                finally
                {
                    try { additionalPostFx?.Dispose(); }
                    finally
                    {
                        additionalPostFx = null;
                        try { worldOriginalPrograms?.Dispose(); }
                        finally
                        {
                            worldOriginalPrograms = null;
                            try { viewPostProcess?.Dispose(); }
                            finally { clientViewExposure?.Dispose(); }
                        }
                    }
                }
            }
        }
        finally
        {
            try { weaponReticle?.Dispose(); viewmodelPrefetch?.Dispose(); weaponPresentation?.Dispose(); }
            finally
            {
                try { remotePlayers?.Dispose(); }
                finally
                {
                    try { view.Dispose(); }
                    finally
                    {
                        if (lookResponseActive)
                        {
                            lookResponseActive = false;
                            if (World.InputBindings.IsAvailable)
                            {
                                try { World.InputBindings.ClearResponse("IA_Look"); }
                                catch (Exception) { }
                            }
                        }
                        try { worldWaterPlanes?.Dispose(); }
                        finally { worldWaterPlanes = null; }
                        try
                        {
                            if (listenServer?.Client.Game is { } stopGame)
                            {
                                stopGame.EngineNavCrowd = null;
                                stopGame.EngineNavigation = null;
                            }
                            engineNavCrowd?.Dispose();
                            engineNavigation?.Dispose();
                        }
                        finally { engineNavCrowd = null; engineNavigation = null; }
                        try { listenServer?.Dispose(); }
                        finally { listenServer = null; }
                    }
                }
            }
        }
    }

    // Per-tick input impulses latched during fixed-step OnUpdate so OnFrameUpdate never loses mouse deltas or
    // single-tick button edges when 2+ fixed ticks run before a rendered frame (tick 2 zeroes accumulated_mouse_delta).
    Vector2 pendingLook;
    bool pendingJumpStarted, pendingCrouchStarted, pendingCrouchCompleted, pendingPronePressed;
    bool hadTickInput;
    bool lookResponseActive, lookResponseUnsupported, lastLookInvertY;
    float lastLookScale = float.NaN;

    static float ComputeLookScale(float mouseSensitivity) =>
        LookSensitivity * (Math.Clamp(mouseSensitivity, 0.1f, 30.0f) / 5.0f);

    bool SyncLookResponse(float lookScale, bool invertPitch)
    {
        if (lookResponseUnsupported)
            return false;
        if (lookResponseActive && lastLookScale == lookScale && lastLookInvertY == invertPitch)
            return false;
        var bindings = World.InputBindings;
        if (!bindings.IsAvailable)
        {
            lookResponseUnsupported = true;
            lookResponseActive = false;
            return false;
        }
        var support = bindings.QuerySupport();
        if (!support.Available ||
            (support.Families & (InputBindingFamilies.Response | InputBindingFamilies.HoldState)) !=
            (InputBindingFamilies.Response | InputBindingFamilies.HoldState))
        {
            lookResponseActive = false;
            return false;
        }
        if (!bindings.TryGetSettings("IA_Look", out var settings) || !settings.IsVector)
        {
            lookResponseActive = false;
            return false;
        }
        bindings.SetResponse("IA_Look", InputActionResponse.Identity with
        {
            Sensitivity = lookScale,
            InvertY = invertPitch,
        });
        lastLookScale = lookScale;
        lastLookInvertY = invertPitch;
        lookResponseActive = true;
        return true;
    }

    Vector2 SampleLookDegrees()
    {
        var (mouseSensitivity, invertPitch) = T6.Content.T6ContentPlugin.ClientLookSettings;
        float lookScale = ComputeLookScale(mouseSensitivity);
        bool changed = SyncLookResponse(lookScale, invertPitch);
        if (lookResponseActive && World.InputBindings.TryGetHoldState("IA_Look", out var holdState))
        {
            if (!changed)
                return holdState.Value;
            return (InputActionResponse.Identity with
            {
                Sensitivity = lookScale,
                InvertY = invertPitch,
            }).Apply(holdState.RawValue);
        }
        Vector2 raw = Input.GetAxis("IA_Look"u8);
        return new(raw.X * lookScale, raw.Y * lookScale * (invertPitch ? -1.0f : 1.0f));
    }

    // The fixed step (60 Hz, catch-up) drives the movement-only local simulation (T6_LISTEN_SERVER=0), and in
    // listen-server mode latches per-tick input impulses (IA_Look, Started/Completed/WasPressed) before subsequent
    // fixed ticks overwrite them with zero ahead of OnFrameUpdate.
    protected override void OnUpdate(double deltaSeconds)
    {
        // The engine answers the tick context only inside a fixed step; the profile lines report the latest one.
        if (profileFixture && World.TryGetTickContext(out var fixedTick) == SimulationTickStatus.Success)
            profileEngineTick = fixedTick.EngineTickIndex;
        if (T6ListenServerHost.Requested)
        {
            if (T6.Content.T6ContentPlugin.GameplayInputBlocked)
            {
                pendingLook = Vector2.Zero;
                pendingJumpStarted = pendingCrouchStarted = pendingCrouchCompleted = pendingPronePressed = false;
                hadTickInput = false;
                return;
            }
            pendingLook += SampleLookDegrees();
            Input.TryGetAction("IA_Jump"u8, out InputActionState tickJump);
            Input.TryGetAction("IA_Crouch"u8, out InputActionState tickCrouch);
            pendingJumpStarted |= tickJump.Started;
            pendingCrouchStarted |= tickCrouch.Started;
            pendingCrouchCompleted |= tickCrouch.Completed;
            pendingPronePressed |= Input.WasPressed("IA_Prone"u8);
            hadTickInput = true;
            return;
        }
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0 || sim is null)
            return;

        T6ProfileNativeCommandFixture.Update(listen, Log);

        // The input of this frame: the probe's synthetic input when a probe runs, else the devices.
        T6InputSample input;
        if (probe is not null)
        {
            T6ProbeFrame frame = probe.Next(deltaSeconds);
            if (probe.StepLog is { } stepLog)
                Log(stepLog);
            if (frame.Teleport is { } teleport)
                TeleportPlayer(teleport);
            input = frame.Input;
            LogProbe(frame.Done);
        }
        else
            using (T6Profile.Scope(T6ProfileScopes.ClientInput)) input = SampleInput();

        T6UserCmd cmd = sim.Step(input, deltaSeconds, view);
        SyncActor(sim.Ps, sim.Pm);
        view.PredictionFrame(sim.Pm, cmd.ServerTime);
    }

    // One client frame per rendered frame (retail CL_Frame -> CL_CreateNewCommands -> CG_DrawActiveFrame; the server runs at
    // sv_fps on its own clock inside T6ListenServer.Step by debt). The engine calls this once per rendered frame after the
    // fixed steps and before CalcCamera with the real frame time, so the usercmd, the prediction, the client script frame and
    // the presentation cost no longer multiply with the fixed-step catch-up at a low frame rate. SampleInput consumes the
    // press latches here: once per command.
    protected override void OnFrameUpdate(double deltaSeconds)
    {
        // NOT RETAIL, null outside a fixed-clock benchmark: the profile clock steps by the engine's frame delta (the same value
        // every rendered frame under --deterministic: 1/time_fixed_frame_hz, else the fixed step), never by a wall-time delta.
        T6.Content.T6ProfileFrameClock.Process?.NoteFrameSeconds(deltaSeconds);
        if (!T6ListenServerHost.Requested || sim is null)
            return;
        // Com_Frame's one-millisecond minimum: a shorter rendered frame is carried into the next client frame.
        if (!frameClock.TryBegin(deltaSeconds, out double clientFrameSeconds))
            return;

        T6ProfileNativeCommandFixture.Update(listen, Log);

        // A listen-server probe's synthetic input replaces this inside StepListenServer; the devices are still taken once per command.
        T6InputSample input;
        using (T6Profile.Scope(T6ProfileScopes.ClientInput)) input = SampleInput();
        StepListenServer(clientFrameSeconds, input);
    }

    // CL's SND_COMMAND_SET_GAME_STATE scales (source_part119.cpp 285-303): snd_menu_sfx / music / voice / cinematic of an
    // initialised profile (float bits), else 1. The master goes to the engine master volume (T6Client.ApplyAudioSettings).
    static T6SndVoiceMath.VolumeScales ProfileSoundScales(T6.Content.LuiCod.LuiCodGamerProfile? profile)
    {
        if (profile is not { isInitialized: true } || T6.Content.T6ContentPlugin.LiveSession is not { } session)
            return new(1f, 1f, 1f, 1f, 1f);
        // The profile settings are DDL reads of the client engine: only inside the client host's scope (LuiCodHost.Enter).
        using var scope = session.Client.Enter();
        static float Scale(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 1f;
        return new(Scale(profile.GamerProfile_GetFloat(0x12, 0)), Scale(profile.GamerProfile_GetFloat(0x11, 0)),
            Scale(profile.GamerProfile_GetFloat(0x10, 0)), Scale(profile.GamerProfile_GetFloat(0x14, 0)), 1f);
    }

    static bool Pressed(in InputActionState state) =>
        state.Type == InputActionValueType.Bool ? state.Boolean : state.Vector != Vector2.Zero;

    // The device layer: the project's input actions as a platform-neutral sample, plus what the retail client's key bindings
    // hold for this command (T6Content's CL_CmdButtons and the key-table state CL_CreateCmd reads: lean, the weapon buttons,
    // the ADS request inputs, the weapon-selection requests). Taking it consumes the press latches: once per command.
    T6InputSample SampleInput()
    {
        if (T6.Content.T6ContentPlugin.GameplayInputBlocked)
        {
            pendingLook = Vector2.Zero;
            pendingJumpStarted = pendingCrouchStarted = pendingCrouchCompleted = pendingPronePressed = false;
            hadTickInput = false;
            T6.Content.T6ContentPlugin.ResetClientInput();
            return default;
        }
        Vector2 move = Input.GetAxis("IA_Move"u8);
        Vector2 look;
        bool jumpStarted, crouchStarted, crouchCompleted, pronePressed;
        var commandInput = T6.Content.T6ContentPlugin.TakeClientCommandInput();
        var (clientBits, weapon) = T6ClientCommandBridge.Map(commandInput);
        // One boundary read per action: the phases of one input frame are consistent across the reads, and a missing action
        // reads as released.
        Input.TryGetAction("IA_Jump"u8, out InputActionState jump);
        Input.TryGetAction("IA_Crouch"u8, out InputActionState crouch);
        if (T6ListenServerHost.Requested)
        {
            if (hadTickInput)
            {
                look = pendingLook;
                jumpStarted = pendingJumpStarted;
                crouchStarted = pendingCrouchStarted;
                crouchCompleted = pendingCrouchCompleted;
                pronePressed = pendingPronePressed;
                pendingLook = Vector2.Zero;
                pendingJumpStarted = pendingCrouchStarted = pendingCrouchCompleted = pendingPronePressed = false;
                hadTickInput = false;
            }
            else
            {
                look = Vector2.Zero;
                jumpStarted = crouchStarted = crouchCompleted = pronePressed = false;
            }
        }
        else
        {
            look = SampleLookDegrees();
            jumpStarted = jump.Started;
            crouchStarted = crouch.Started;
            crouchCompleted = crouch.Completed;
            pronePressed = Input.WasPressed("IA_Prone"u8);
        }
        // NOT RETAIL: an unattended run's scripted player (T6_UI_SCRIPT) drives the same axes the headless flow does (its move
        // axes and per-frame view change), and reads the local player's pose and the diagnostic probes through the listen server.
        float scriptForward = 0f, scriptRight = 0f, scriptPitch = 0f, scriptYaw = 0f;
        if (T6.Content.T6ContentPlugin.CurrentUiScript is { } script)
        {
            if (listen is { } server)
            {
                script.PlayerPose ??= () => server.Prediction.Predicted is { } p
                    ? new T6.Content.LuiCod.LuiCodScriptedSession.Pose(p.Origin.X, p.Origin.Y, p.Origin.Z,
                        p.Origin.Z + p.ViewHeightCurrent, p.ViewanglesPitch, p.ViewanglesYaw)
                    : null;
                // O7: the net.* probes read the CURRENT session (a match after a match is another one); a remote client's content shell has no server entities for ProbePlayer.
                script.Probe ??= key => T6OnlineMatchNetwork.Probe(listenServer, key) ??
                    (listenServer is T6ListenServer ? T6ListenServerFlowHarness.ProbePlayer(server.Game, server.LocalClient, key) : null);
                script.Route ??= (x, y) => server.Prediction.Predicted is { } here
                    ? T6ListenServerFlowHarness.PathNodeRoute(server.Game, here.Origin, x, y) : null;
            }
            (scriptYaw, scriptPitch) = script.TakeLook();
            scriptForward = script.MoveForward;
            scriptRight = script.MoveRight;
        }
        return new(move.Y + scriptForward, move.X + scriptRight, look.Y + scriptPitch,
            -look.X + scriptYaw, Input.IsPressed("IA_Sprint"u8),
            jumpStarted, Pressed(jump), Pressed(crouch),
            crouchStarted, crouchCompleted, pronePressed, clientBits, weapon,
            commandInput.DirectStanceHeld);
    }

    // The actor and the camera follow the playerState: the capsule to the hull the stance chose, the position, velocity
    // and view of the Ferrite character to the simulated ones.
    void SyncActor(T6PlayerState ps, T6Pmove pm)
    {
        T6.Content.T6ContentPlugin.PublishClientPlayerOrigin(ps.Origin);
        // The capsule mirrors the hull top the stance code set for this command (retail's pm->maxs.z).
        // While diving (or mid-stance-lerp) that follows viewHeightCurrent (30/50/70 as the view
        // falls), not the already-targeted stance; recomputing from the target would snap.
        float hull = pm.Maxs.Z;
        if (!(hull > 0f))
            hull = T6PlayerHull.MaxsZ(T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel));
        float minimum = pm.Mins.Z;
        float radius = MathF.Max(MathF.Max(MathF.Abs(pm.Mins.X), MathF.Abs(pm.Mins.Y)),
            MathF.Max(MathF.Abs(pm.Maxs.X), MathF.Abs(pm.Maxs.Y)));
        if (!(radius > 0f)) radius = HullRadius;
        float height = hull - minimum;
        float center = (hull + minimum) * 0.5f;
        if (height != mirroredHullHeight || radius != mirroredHullRadius)
        {
            mirroredHullHeight = height;
            mirroredHullRadius = radius;
            SetCapsuleSize(radius, height * 0.5f);
        }
        TeleportTo(ps.Origin + new Vector3(0, 0, center));
        Velocity = ps.Velocity;
        ControlRotation = new EulerRotation(ps.ViewanglesPitch, ps.ViewanglesYaw, 0);
        BaseEyeHeight = ps.ViewHeightCurrent - center;
    }

    // The listen-server step: the input becomes the local client's usercmd, predicted on the shared pmove and sent to the in-process
    // server (T6ListenServer.Step); the actor and the camera follow the predicted playerState. False: no server yet (its boot waits for the
    // level's hand-over) or it failed to boot, the local simulation steps instead.
    bool StepListenServer(double deltaSeconds, in T6InputSample input)
    {
        if (listenFailed)
        {
            LogMovementOnlyFallback("the listen server failed to boot (see the log above)");
            return false;
        }
        if (listen is null)
        {
            // The listen server boots inside the first update that finds the level handed over (SV_SpawnServer, G_InitGame).
            using var boot = T6Profile.Scope(T6ProfileScopes.ListenBoot);
            if (pmoveWorld is null || clipMapBlob is null)
            {
                LogMovementOnlyFallback("the level carries no t6.clipmap provider query data");
                return false;
            }
            // A `connect` that loaded its level (T6RemoteClientHost.IsPending) joins its connection; every other session boots the listen server.
            bool retry;
            IT6ClientSession? startedServer = T6RemoteClientHost.IsPending
                ? T6RemoteClientHost.Start(pmoveWorld, () => clipMapBlob!, view, Log, out retry)
                : T6ListenServerHost.Start(pmoveWorld, () => clipMapBlob!, view, Log, out retry);
            if (startedServer is null)
            {
                listenFailed = !retry;
                return false;
            }
            T6ClientConnection started = startedServer.Client;
            // The registry the game filled in SV_SpawnServer is the cgame's bg_weaponVariantDefs: the view reads the same table.
            try
            {
                engineNavigation = new T6EngineNavigationBridge(World, Log);
                started.Game.EngineNavigation = engineNavigation;
                engineNavCrowd = new T6EngineNavCrowd(World);
                started.Game.EngineNavCrowd = engineNavCrowd;
                view.BindWeaponDefs(started.Game.WeaponDefs);
                pmoveWorld.BindMantleAnimations(() => started.Game.MantleAnimations ??
                    throw new InvalidOperationException("PLAYER_MANTLE bank was not initialized."));
                started.BindWeaponMotionCommandSource(view.Cg, () =>
                    T6.Content.LuiCod.Dvars.Dvar_GetBool(T6.Content.T6ContentPlugin.LiveSession!.Client.ClientDvars.Dvar_FindVar("bg_useClientDamageKick"u8)));
                started.Prediction.Host.BindShellShockParameters(
                    T6.Content.T6ContentPlugin.LiveSession!.Client.ClientEngine.ShellShockParameters);
                weaponPresentation = new T6WeaponPresentation(World, (T6ZoneWeaponDefs)started.Game.WeaponDefs, view.Cg, Log,
                    () => ScriptedHands(started), started.Game.LiveWeaponDvars.Values,
                    () => T6.Content.LuiCod.Dvars.Dvar_GetBool(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars.Dvar_FindVar("cg_drawGun"u8)),
                    () => T6.Content.LuiCod.Dvars.Dvar_GetFloat(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars.Dvar_FindVar("player_sprintCameraBob"u8)),
                    state => T6Mantle.IsWeaponEquipped(state, started.Prediction.Pm.Dvars)
                        ? T6Mantle.GetDuration(state, pmoveWorld.MantleAnims ??
                            throw new InvalidOperationException("Viewmodel mantle animation requires the shared PLAYER_MANTLE bank."), started.Prediction.Pm.Dvars)
                        : null, started.WeaponEvents);
                if (World.StreamableManager.IsAvailable)
                    viewmodelPrefetch = new T6ViewmodelPrefetch((T6ZoneWeaponDefs)started.Game.WeaponDefs,
                        new T6ViewmodelPrefetch.WorldSink(World), Log);
                remotePlayers = new T6RemotePlayerPresentation(World, Log);
                if (startedServer is T6RemoteClientSession retailSession && retailSession.RetailPlayerLane is { } retailLane)
                {
                    // Retail wire: the lane that owns the clientinfo also owns ci->hideWeapon (CG_UpdateWeaponVisibilityInternal 0046c020), fed by the presentation's posed DObjs.
                    remotePlayers.WeaponVisibility = retailLane;
                    if (retailLane is T6RetailPlayerPresentation clipLane)
                        clipLane.ClientTime = () => T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray?.time ?? 0;   // cgameGlob->time: the clock of dropWeaponClipTime
                    remotePlayers.WeaponViewOrigin = () => view.Cg.Vieworg;
                    remotePlayers.WeaponTrace = (traceStart, traceEnd, traceEntity) =>
                    {
                        if (started.ClientScriptWorld is not { } traceWorld) return 1f;
                        using var tracePhase = started.EnterGameplayPhase();
                        return traceWorld.CG_TraceCapsulePoint(traceStart, traceEnd, traceEntity, 0x1001).Fraction;   // no glass bit (0x10): the glass clip is not reached
                    };
                }
                var session = T6.Content.T6ContentPlugin.LiveSession ??
                    throw new InvalidOperationException("FX needs its live loaded client session.");
                weaponReticle = new T6WeaponReticleFrame(session, started.Game.WeaponDefs);
                clientViewExposure = T6ClientViewExposure.Capture(session);
                viewPostProcess = new T6ViewPostProcess(World);
                if (session.Client.ClientDvars.Dvar_FindVar("sm_sunQuality"u8) is { } initialSunQuality)
                    viewPostProcess.PublishSunShadows(T6.Content.LuiCod.Dvars.Dvar_GetInt(initialSunQuality));
                clientViewWorldFog = T6ClientViewWorldFog.Capture(session, viewPostProcess, Log);
                clientViewCollection = T6ClientViewCollection.Capture(session);
                additionalPostFx = new T6AdditionalPostFxPass(World, Log);
                clientFxScene = new T6ClientFxScene(World,
                    session, started.Game.WeaponDefs, started.WeaponEvents, weaponPresentation, remotePlayers,
                    clientViewExposure, Log);
                remotePlayers.OnMissileEvaluated = clientFxScene.PlayMissileFx;
                if ((GameInstance.Current as T6ClientGameInstance)?.AudioEngineFor(started.Game.Database) is { } engine)
                {
                    clientAudioEngine = engine;
                    clientFxScene.PlaySoundAlias = (alias, origin) => engine.PlayByName(alias, origin);
                    weaponPresentation.SoundNotetrack += (notifyName, weapon) =>
                        engine.PlayWeaponNotetrack(notifyName, weapon, started.Game.WeaponDefs, started.Game.Database);
                    // Retail LocalSound (00496530) / LocalSoundStop (004965c0): CG_DeployServerCommand 'B'/'C'
                    // parses the numeric alias hash and invokes ClientLocalSound on snapshot admission.
                    session.Client.ClientEngine.ClientLocalSound = req =>
                    {
                        if (req.Stop) engine.StopLocalSoundHash(req.ClientEntity, req.AliasId);
                        else engine.PlayLocalSoundHash(req.ClientEntity, req.AliasId, req.Volume);
                    };
                    session.Client.ClientEngine.CgPlayEntitySoundAlias = (_, entity, aliasBytes) =>
                        engine.PlayEntitySoundAlias(entity, aliasBytes);
                    session.Client.ClientEngine.CgPlayEntitySoundAliasVolume = (_, entity, aliasBytes, volume) =>
                        engine.PlayEntitySoundAlias(entity, aliasBytes, volume);
                    // CG_FireWeapon's sounds: CG_WeaponFireSingle / CG_SndWeaponFire / the autosim (Client/T6ClientWeaponSounds.cs).
                    var weaponSounds = engine.WeaponSounds = new T6ClientWeaponSoundsLive(started, engine, session, Log);
                    weaponFireAudioHandler = (fire, fireState) =>
                    {
                        int viewedClient = started.Prediction.Predicted?.ClientNum ?? started.LocalClient;
                        Vector3 pos = fireState?.Origin ?? (fire.Entity == viewedClient
                            ? started.Prediction.Predicted?.Origin ?? Vector3.Zero
                            : started.ClientScriptWorld?.CentPose(fire.Entity).Origin ?? Vector3.Zero);
                        weaponSounds.Fire(fire, pos);
                    };
                    started.WeaponEvents.Fired += weaponFireAudioHandler;
                }
                weaponFireCompassHandler = (fire, fireState) =>
                {
                    if (fire.EntityType != 1) return;
                    var def = started.Game.WeaponDefs.Def(fire.Weapon);
                    if (def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE)
                        return;
                    var cg = session.Client.ClientEngine.cgArray;
                    if (cg is null) return;
                    int viewedClient = started.Prediction.Predicted?.ClientNum ?? started.LocalClient;
                    Vector3 pos = fireState?.Origin ?? (fire.Entity == viewedClient
                        ? started.Prediction.Predicted?.Origin ?? Vector3.Zero
                        : started.ClientScriptWorld?.CentPose(fire.Entity).Origin ?? Vector3.Zero);
                    bool silenced = T6BgWeapons.IsSilenced(started.Game.WeaponDefs, fire.Weapon);
                    using var scope = session.Client.ClientEngine.Enter();
                    T6.Content.LuiCod.LuiCod.CG_CompassAddWeaponPingInfo(started.LocalClient, cg, fire.Entity, fire.EntityType, pos, 200, silenced);
                };
                started.WeaponEvents.Fired += weaponFireCompassHandler;
                var aimFx = clientFxScene;
                started.AimAssist.SightBlockingEffectsActive = () => aimFx.HasSightBlockingEffects;
                clientFxScene.AddVisBlocker = started.AimAssist.AddVisBlocker;
                clientFxScene.SwapVisState = started.AimAssist.SwapVisState;
                // The rendered frame's FX view inputs (FX camera, frame code constants, exposure, depth profile).
                var fxViewInputs = new T6ClientFxViewInputs(view.Cg, clientViewWorldFog, session.Client.ClientDvars, session.Client.ClientEngine);
                clientFxScene.CaptureViewInputs = (camera, _, exposure) => fxViewInputs.Capture(camera, exposure);
                clientGlassRenderer = new T6ClientGlassRenderer(World, session, clientViewExposure, Log)
                {
                    CaptureViewInputs = (camera, _, exposure) => fxViewInputs.Capture(camera, exposure),
                };
                if (started.ClientScriptWorld is { } glassWorld)
                {
                    glassWorld.GlassStateChanged += clientGlassRenderer.OnGlassStateChanged;
                    glassWorld.GlassReset += clientGlassRenderer.OnGlassReset;
                }
                // Retail CG_DestructibleUpdate (0072a6d0) / CG_DestructibleHitEvent (0072c650) /
                // CG_RestartDestructibles (00590e60): mount client destructible DObjs, debris, FX, audio and killcam rewind.
                var census = destructibleCensus = new T6ClientDestructibleCensus(Log);
                if (started.LastSnapshot is { } admitted) census.Admit(admitted);
                started.ActualSnapshotAdmitted += census.Admit;
                if (session.Database.LevelZone is { } levelZone)
                {
                    if (T6.Content.T6WorldProgramsConfig.IsOriginal)
                    {
                        uint gfxWorld = T6.Content.T6WorldSky.GfxWorldOf(levelZone);
                        worldOriginalPrograms = T6WorldOriginalProgramsHost.Publish(
                            World, session.Database, gfxWorld,
                            session.Database.PackRegistry as T6.Content.T6ImageSource, Log);
                    }
                    uint crtSeed = 1u;
                    int CrtRand()
                    {
                        crtSeed = unchecked(crtSeed * 214013u + 2531011u);
                        return (int)((crtSeed >> 16) & 0x7fff);
                    }
                    float DestructibleDvar(string name)
                    {
                        var dvar = session.Client.ClientDvars.Dvar_FindVar(System.Text.Encoding.ASCII.GetBytes(name));
                        if (dvar is not null) return T6.Content.LuiCod.Dvars.Dvar_GetFloat(dvar);
                        return name == "dynEnt_explodeForce" ? 12500f : 1000f;
                    }
                    var debrisBodies = destructibleDebris = new T6ClientDebrisBodies(World, levelZone,
                        source => T6ClientDebrisBodies.CaptureCompoundShape(World, source),
                        (body, preset, hit) => T6ClientDebrisBodies.ApplyDynEntForce(body, preset, hit, DestructibleDvar, CrtRand));
                    debrisBodies.Impacted += contact =>
                    {
                        if (clientAudioEngine is not { } audio) return;
                        var clientDvars = session.Client.ClientDvars;
                        bool fxEnabled = clientDvars.Dvar_FindVar("phys_impact_fx"u8) is { } fxDvar
                            ? T6.Content.LuiCod.Dvars.Dvar_GetBool(fxDvar) : true;
                        float intensityLimit = clientDvars.Dvar_FindVar("phys_impact_intensity_limit"u8) is { } intDvar
                            ? T6.Content.LuiCod.Dvars.Dvar_GetFloat(intDvar) : 50f;
                        float distanceCutoff = clientDvars.Dvar_FindVar("phys_impact_distance_cutoff"u8) is { } distDvar
                            ? T6.Content.LuiCod.Dvars.Dvar_GetFloat(distDvar) : 800f;
                        Vector3 listenerOrigin = started.Prediction.Predicted?.Origin ?? Position;
                        if (T6ClientDebrisBodies.TrySelectImpactSoundAlias(contact, listenerOrigin,
                                fxEnabled, intensityLimit, distanceCutoff, out string alias))
                            audio.PlayByName(alias, contact.Point);
                    };
                    var debrisStages = new T6ClientDestructibleDebrisStages(session.Database.Memory, debrisBodies, Log);
                    T6ClientDestructibleSession? activeDestructibleSession = null;
                    var destPresentation = destructiblePresentation = new T6ClientDestructiblePresentation(
                        World, levelZone, clientFxScene.Marks, debrisStages, clientFxScene.Runtime,
                        () => activeDestructibleSession?.Instances.Memory
                            ?? throw new InvalidOperationException("Destructible client memory is not mounted."),
                        () => session.Client.ClientEngine.cgArray?.time ?? started.Prediction.ClientTime,
                        sourceRandomSeed: 1u,
                        playSound: (ent, alias, pos) => clientAudioEngine?.PlayByName(alias, pos, ent),
                        damageSfxThreshold: () => DestructibleDvar("cg_vehicle_piece_damagesfx_threshold"));
                    clientFxScene.Destructibles = destPresentation;
                    clientFxScene.DebrisBodies = debrisBodies;
                    activeDestructibleSession = destructibleSession = new T6ClientDestructibleSession(
                        started, session.Client.ClientEngine, session.Database.Memory,
                        name => destPresentation.Prepare(session.Database.Find(T6.Content.Loader.XAssetType.DestructibleDef, name)?.Header ?? 0),
                        destPresentation, clientFxScene.Runtime);
                }
                // The killcam entity camera reads the poses the presentation composes (cg_entitiesArray's pose).
                started.KillcamEntities.PresentationPose = remotePlayers.EvaluateEntityPose;
                started.KillcamEntities.TagHeightOwner = remotePlayers.EntityTagHeight;
                if (destructibleSession is { } activeDestructibles)
                    started.KillcamEntities.BoundsHeightOwner = activeDestructibles.BoundsHeight;
                view.Killcam = started.KillcamCamera;
                view.KillcamCgame = () => T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray;
                view.ScriptCameraEntityPose = entNum => started.ClientScriptWorld?.CentPose(entNum) ?? (Vector3.Zero, Vector3.Zero);
                started.KillcamResetOwners = new(clientFxScene.RestartSmokeGrenades,
                    census.RestartOwner(destructiblePresentation, destructibleSession),
                    clientFxScene.Marks.ClearViewmodel, remotePlayers.ResetEntityLerp);
                // The per-cgame owners (client DObjs, cgame poses, audio poses, CSC FX) mount on this cgame and on every later one
                // (a non-fast map_restart such as the ctf / sd round switch makes a new cgame: CG_Shutdown, CG_Init), through
                // the same mount the flow harness uses (Server/T6CgameOwnerMount.cs).
                if (started.ClientScriptWorld is null)
                    throw new InvalidOperationException("Client FX requires its admitted script world.");
                cgameOwners = new T6CgameOwnerMount(started, scriptWorld => MountCgameOwners(scriptWorld, session));
            }
            catch
            {
                try
                {
                    try
                    {
                        try { cgameOwners?.Dispose(); }
                        finally { cgameOwners = null; }
                    }
                    finally
                    {
                        try
                        {
                            if (clientFxScene is not null)
                    {
                        clientFxScene.Destructibles = null;
                        clientFxScene.DebrisBodies = null;
                    }
                            try { destructibleSession?.Dispose(); }
                            finally
                            {
                                destructibleSession = null;
                                try { destructiblePresentation?.Dispose(); }
                                finally
                                {
                                    destructiblePresentation = null;
                                    try { destructibleDebris?.Dispose(); }
                                    finally { destructibleDebris = null; destructibleCensus = null; }
                                }
                            }
                            clientGlassRenderer?.Dispose();
                    clientGlassRenderer = null;
                    clientFxScene?.Dispose();
                        }
                        finally
                        {
                            try { additionalPostFx?.Dispose(); }
                            finally
                            {
                                additionalPostFx = null;
                                try { worldOriginalPrograms?.Dispose(); }
                                finally
                                {
                                    worldOriginalPrograms = null;
                                    try { viewPostProcess?.Dispose(); }
                                    finally { clientViewExposure?.Dispose(); }
                                }
                            }
                        }
                    }
                }
                finally
                {
                    try { weaponReticle?.Dispose(); viewmodelPrefetch?.Dispose(); weaponPresentation?.Dispose(); }
                    finally
                    {
                        try { remotePlayers?.Dispose(); }
                        finally
                        {
                            try
                            {
                                started.Game.EngineNavCrowd = null;
                                started.Game.EngineNavigation = null;
                                engineNavCrowd?.Dispose();
                                engineNavigation?.Dispose();
                            }
                            finally { engineNavCrowd = null; engineNavigation = null; }
                            try { view.Dispose(); }
                            finally { startedServer.Dispose(); }
                        }
                    }
                }
                // Retain failed disposal owners so OnStop can retry them.
                weaponPresentation = null; viewmodelPrefetch = null; remotePlayers = null;
                clientFxScene = null; clientGlassRenderer = null; clientViewExposure = null; viewPostProcess = null; clientViewWorldFog = null; clientViewCollection = null;
                cgameOwners = null; receivedModels = null; clientAudioPoses = null;
                throw;
            }
            listenServer = startedServer;
        }
        engineNavigation?.Tick();
        listen.Prediction.Pm.ViewChange = 0.0f;
        listen.Prediction.Pm.ViewChangeTime = view.StepViewStart;
        T6InputSample effectiveInput = input;
        if (probe is not null)
        {
            // Freeze probe time while the retail team/class menus own input or the authority is not spawned.
            // The fixture uses exactly the normal usercmd/prediction/server delivery path once play begins.
            var authority = listen.Prediction.ServerState;
            // Combat benchmark: probe time starts with the first spawn and then runs on whatever the local player is
            // (a spectator following a bot has another pm_type and the followed bot's weapon).
            bool spawned = authority is { PmType: 0, WeaponData: not 0 } && !T6.Content.T6ContentPlugin.GameplayInputBlocked;
            if (combatView is not null && !combatStarted && (spawned || listen.Game.ProfileCombatSpectating))
                combatStarted = true;
            if (combatView is not null ? combatStarted : spawned)
            {
                T6ProbeFrame frame = probe.Next(deltaSeconds);
                if (frame.Teleport != null)
                    throw new InvalidOperationException("Listen movement probes cannot use local-only tp; choose a real spawn and hold steps.");
                if (probe.StepLog is { } step) Log("listen-authoritative " + step);
                effectiveInput = frame.Input;
                listenProbeDone = frame.Done;
                if (combatView is not null)
                {
                    // The followed bot is the view: no scripted input reaches the spectator, and nothing is aimed or locked.
                    combatView.ClientFrame(deltaSeconds);
                    effectiveInput = default;
                }
            }
            else effectiveInput = default;
        }
        T6PlayerState? ps;
        // The diagnostic server observer receives the actual owner callback context, never a derived game clock.
        SimulationTickContext? botObservationTick = null;
        if (listen.Game.ObserveLiveBotsEnabled && World.TryGetTickContext(out var ownerTick) == SimulationTickStatus.Success)
            botObservationTick = ownerTick;
        using (T6Profile.Scope(T6ProfileScopes.ListenStep)) ps = listenServer!.Step(deltaSeconds, effectiveInput, botObservationTick);
        if (listen.SessionEnded)
        {
            SyncWorldClockTimeScale(1.0f);
            return true;
        }
        SyncWorldClockTimeScale(listen.SlowMotion.CodeTimeScale);
        worldOriginalPrograms?.UpdateFrame(listen.Prediction.ClientTime * 0.001f);
        LogListenProbe();
        using (T6Profile.Scope(T6ProfileScopes.ClientRemoteplayers)) remotePlayers?.Ragdolls?.Update(Math.Max(0, (int)(deltaSeconds * 1000.0)));
        using (T6Profile.Scope(T6ProfileScopes.ClientRemoteplayers)) remotePlayers?.Snapshot(listen.CgameSnapSource, listen.CgameNextSnapSource, listen.ClientGame.WeaponDefs, ps);
        clientDynEnts?.Frame();
        destructibleDebris?.Frame(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray?.time ?? listen.Prediction.ClientTime);
        if (ps is null)
        {
            // SND_Update runs every client frame: without a player state the loops nobody requests still expire and the
            // fades still run (the weapon loops expire in UpdateFrame when their owner skipped the frame).
            if (clientAudioEngine is { IsAvailable: true } idleAudio)
                idleAudio.UpdateFrame(null,
                    matureContent: T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.GamerProfile.isMatureContentEnabled ?? true,
                    volumeScales: ProfileSoundScales(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.GamerProfile));
            return true;
        }
        using (T6Profile.Scope(T6ProfileScopes.ClientSyncactor)) SyncActor(ps, listen.Prediction.Pm);
        // CG_CalcViewValues is cgame frame work: the turret camera asks the client DObjs (T6ClientTurretViewSource).
        using (T6Profile.Scope(T6ProfileScopes.ClientView))
        using (listen.EnterGameplayPhase())
        {
            if (listen.Prediction.ConsumePendingViewError(out var viewError, out bool viewTeleported))
                view.ApplyPredictionError(viewError, listen.Prediction.ClientTime, viewTeleported);
            view.PredictionFrame(listen.Prediction.Pm, listen.Prediction.ClientTime,
                listen.Prediction.PredictsCommands, listen.Prediction.ServerState?.PmType,
                listen.Prediction.SnapshotServerTime);
        }
        // CG_DrawActiveFrame after the view: the aim targets and the screen targets the next command's aim assist reads.
        using (T6Profile.Scope(T6ProfileScopes.ClientView)) listen.AimAssistFrame();
        using (T6Profile.Scope(T6ProfileScopes.ClientWeaponpresentation)) weaponPresentation?.PredictionFrame(ps, deltaSeconds);
        // The cgame half of the frame from here on (hold breath, the entity loop pump, the weapon sounds, SND_Update) reads the
        // client engine's state (dvars, LUI_CoD engine: perks, profile), which is current only inside the client host's scope
        // (LuiCodHost.Enter). Outside it Dvars.Current / LuiCodEngine.Current throw, and the throw aborted the rest of every
        // frame once a view weapon was up: no sound frame ran, so loops never ended and the per-frame sounds never started.
        using var clientScope = T6.Content.T6ContentPlugin.LiveSession?.Client.Enter();
        // HoldBreathUpdate (server 004b9af0) at the end of CG_AddPlayerWeapon's view-model arm (cg_weapons.cpp 318).
        if (weaponPresentation is { ViewWeaponAdded: true } &&
            T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray is { } breathCg)
            T6ClientHoldBreath.Update(breathCg, ps, T6.Content.LuiCod.Dvars.Current,
                holdBreathEffects ??= T6ClientHoldBreath.Bind(() => listen?.ClientScriptWorld, () => clientAudioEngine));
        if (clientAudioEngine is { IsAvailable: true } frameAudio)
        {
            listen.RunClientRandomSounds();
            if (listen.LastSnapshot is { } snap &&
                snap.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var entBytes))
            {
                foreach (var ent in T6MovementEntitySnapshot.Decode(entBytes))
                {
                    uint loopId = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                        ent.Image.AsSpan(GL.entityState_s.loopSoundId));
                    if (loopId == 0) continue;
                    short loopFade = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(
                        ent.Image.AsSpan(GL.entityState_s.loopSoundFade));
                    Vector3 entPos = listen.ClientScriptWorld is { } loopCw
                        ? loopCw.CentPose(ent.Slot).Origin
                        : Vector3.Zero;
                    frameAudio.PumpEntityLoop(ent.Slot, loopId, entPos, loopFade);
                }
            }
            // The cgame weapon loops and the autosim shots of this frame (CG_SndUpdateAutoSim, CG_Player, CG_Turret).
            frameAudio.WeaponSounds?.Frame();
            // CG_SightTracePoint of the sound occlusion: the world clip map of this game.
            if (frameAudio.SightTrace is not T6SndWorldSightTrace { } sight || !sight.Traces(listen.ClientGame))
                frameAudio.SightTrace = new T6SndWorldSightTrace(listen.ClientGame);
            frameAudio.UpdateFrame(ps,
                entity => listen.ClientScriptWorld is { } cw ? cw.CentPose(entity).Origin : null,
                listen.ClientGame.WeaponDefs,
                new T6ClientAudioEngine.ShellShockClock(view.Cg.Time, view.Cg.ShellShockStart, view.Cg.ShellShockDuration,
                    view.Cg.ShellShockParameters),
                gameTimescale: listen.SlowMotion.CodeTimeScale,   // Com_GetTimescaleForSnd: com_codeTimeScale (dev/com_timescale 1)
                // SND_COMMAND_SET_GAME_STATE is_paused (cl_scrn_client.cpp:593-596): Demo_IsTimeStopped (no demo playback
                // here) or cl_paused in a zombies session (sSessionModeState & 0x10).
                gamePaused: (listen.ClientGame.SessionModeStateForPmove & 0x10) != 0 &&
                    T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars.Dvar_FindVar("cl_paused"u8) is { } clPaused &&
                    T6.Content.LuiCod.Dvars.Dvar_GetInt(clPaused) != 0,
                matureContent: T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.GamerProfile.isMatureContentEnabled ?? true,
                volumeScales: ProfileSoundScales(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.GamerProfile));
        }
        // After the presentation: its on-demand request for the equipped weapon is queued before this frame's prefetches.
        using (T6Profile.Scope(T6ProfileScopes.ClientPrefetch)) PrefetchViewmodels(listen, ps);
        return true;
    }

    // CG_Init's presentation owners of one cgame (T6CgameOwnerMount calls this for the first cgame and for every later
    // one, before its CSC loads): the received model scene (Com_GetClientDObj of general entities, script movers, turrets,
    // actors; CG_General / CG_ScriptMover poses), the player / corpse character DObjs and poses, the audio poses and the
    // CSC FX owner. The returned owner is CG_Shutdown's half (t6mp 00459710): CG_FreeClientDObjInfo / CG_FreeEntityDObjInfo
    // (the scene and the DObj owner unbound), FX_KillAllEffects / FX_ShutdownSystem (T6ClientFxScene.ReleaseScriptFx).
    IDisposable MountCgameOwners(T6ClientScriptWorld scriptWorld, T6.Content.T6LiveSession session)
    {
        var weapons = weaponPresentation ?? throw new InvalidOperationException("Cgame owners require the weapon presentation.");
        var players = remotePlayers ?? throw new InvalidOperationException("Cgame owners require the player presentation.");
        var fxScene = clientFxScene ?? throw new InvalidOperationException("Cgame owners require the client FX scene.");
        T6ReceivedCgameModelScene? received = null;
        T6ClientDynEntOwner? dynEnts = null;
        T6ClientAudioPoseOwner? audioPoses = null;
        T6PrimaryLightPublication? primaryLights = null;
        T6ClientPostEffects? film = null;
        T6ClientFxaaPass? fxaa = null;
        T6GfxDebugTonemap? debugTonemap = null;
        var runtimeGump = session.Client.ClientEngine.RuntimeGump as T6.Content.LuiCod.LuiCodRuntimeGump;
        bool scriptFxBound = false;
        void Release()
        {
            try
            {
                try
                {
                    runtimeGump?.UnbindDefaultModelRefresh();
                    if (ReferenceEquals(primaryLightPublication, primaryLights)) primaryLightPublication = null;
                    try
                    {
                        try { debugTonemap?.Dispose(); }
                        finally
                        {
                            if (ReferenceEquals(fxaaPostFx, fxaa)) fxaaPostFx = null;
                            try { fxaa?.Dispose(); }
                            finally
                            {
                                if (ReferenceEquals(filmPostFx, film)) filmPostFx = null;
                                film?.Dispose();
                            }
                        }
                    }
                    finally
                    {
                        try { primaryLights?.Dispose(); }
                        finally { if (scriptFxBound) fxScene.ReleaseScriptFx(); }
                    }
                }
                finally
                {
                    if (received is not null && ReferenceEquals(fxScene.ReceivedModels, received)) fxScene.ReceivedModels = null;
                    scriptWorld.LaunchDynEntHandler = null;
                    scriptWorld.AudioContext.PlayOneShotHandler = null;
                    scriptWorld.AudioContext.PublishCommandHandler = null;
                    scriptWorld.AudioContext.PlaybackControl = null;
                    scriptWorld.AudioContext.PlayRandomHandler = null;
                    scriptWorld.AudioContext.StopEntitySoundsHandler = null;
                    scriptWorld.AudioContext.StopEntityAliasHandler = null;
                    scriptWorld.AudioContext.StopEntityLoopHandler = null;
                    scriptWorld.AudioContext.SetLoopStateHandler = null;
                    scriptWorld.AudioContext.PumpEntityLoopHandler = null;
                    scriptWorld.AudioContext.PlayWithNotifyHandler = null;
                    scriptWorld.AudioContext.PlayBattleChatterHandler = null;
                    scriptWorld.AudioContext.SetReverbHandler = null;
                    scriptWorld.AudioContext.DeactivateReverbHandler = null;
                    scriptWorld.AudioContext.SetGroupSnapshotHandler = null;
                    scriptWorld.AudioContext.PlayWhizbyHandler = null;
                    scriptWorld.AudioContext.SetEntContextHandler = null;
                    scriptWorld.AudioContext.UnknownEntContext = null;
                    clientAudioEngine?.ResetGameSounds();
                    try { audioPoses?.Dispose(); }
                    finally { received?.Dispose(); }
                }
            }
            finally
            {
                scriptWorld.DObjs.Unbind();
                for (int type = 1; type <= 4; ++type)
                    scriptWorld.CompletedEntityPoses.UnregisterOwner(type, players.CaptureEvaluatedEntityPose);
                if (ReferenceEquals(players.CompletedEntityPoses, scriptWorld.CompletedEntityPoses)) players.CompletedEntityPoses = null;
                players.MissileAnimation = null;
                received?.BindRagdolls(null, null);
                if (scriptWorld.EntityEvents is { } ragdollEvents) ragdollEvents.Ragdolls = null;
                players.Ragdolls = null; players.RagdollTrajectory = null; T6RagdollDefinitions.Set(null);
                players.WeaponClipDrop = null; scriptWorld.CreateDynEntHandler = null;
                try { dynEnts?.Dispose(); }
                finally { if (ReferenceEquals(clientDynEnts, dynEnts)) clientDynEnts = null; dynEnts = null; }
                players.ShaderConstants = null; weapons.ShaderConstants = null;
                if (ReferenceEquals(receivedModels, received)) receivedModels = null;
                if (ReferenceEquals(clientAudioPoses, audioPoses)) clientAudioPoses = null;
            }
        }
        try
        {
            film = filmPostFx = T6ClientPostEffects.Mount(World, session, scriptWorld, Log);
            debugTonemap = T6GfxDebugTonemap.Mount(World, Log);
            if (debugTonemap is null)
                fxaa = fxaaPostFx = new(World);
            if (runtimeGump is not null && !T6.Content.T6WorldProgramsConfig.IsOriginal)
            {
                var mapZone = session.Database.Zone(session.Map);
                runtimeGump.BindDefaultModelRefresh(
                    () =>
                    {
                        var recorded = T6.Content.T6WorldGeometry.DefaultPlacementsOf(session.Database);
                        return recorded.Count != 0 || mapZone is null
                            ? recorded
                            : T6.Content.T6WorldGeometry.CollectDefaultStaticModelPlacements(session.Database, mapZone);
                    },
                    (instanceIndex, meshIdentity, cullDistance) =>
                        World.SetStaticMeshInstanceMesh(instanceIndex, meshIdentity, cullDistance) == StaticMeshInstanceMeshResult.Accepted,
                    instanceIndex =>
                        World.ResetStaticMeshInstanceMesh(instanceIndex) == StaticMeshInstanceMeshResult.Accepted,
                    // A GUMP load runs from a console command of the frame (Com_Frame, T6Client.Frame), which is not a script lifecycle
                    // callback: Script.Log (an engine-object call) would throw there. The line goes to the process log directly.
                    line => Console.Error.WriteLine(line));
            }
            var scene = received = receivedModels = new(World, session, scriptWorld, request =>
            {
                if (request.Entity >= 0x700)
                {
                    var result = weapons.CaptureWeaponBolt(request.Tag, Vector3.Zero, out _, out var pose);
                    return new(result, pose);
                }
                if (request.Predicted)
                {
                    var captured = players.CaptureLocalFxBolt(0, request.Entity, request.Tag, requireExactTag: true);
                    return captured.Owner is T6WeaponBoltPose.Binding binding && players.ResolveWeaponBolt(binding, out var pose)
                        ? new(T6WeaponBoltPose.Result.Bone, pose) : default;
                }
                // CG_Player / CG_Corpse / CG_Item / CG_Missile posed the entity before any tag of it is read.
                players.EnsureEvaluated(request.Entity);
                var packetResult = players.CaptureWeaponBolt(request.Entity, request.Generation, request.Tag,
                    Vector3.Zero, out _, out var packetPose);
                return new(packetResult, packetPose);
            }, owner => players.HasDObj(owner.Entity, owner.Generation, owner.Predicted),
                owner => players.DObjModels(owner.Entity, owner.Generation, owner.Predicted));
            players.CompletedEntityPoses = scriptWorld.CompletedEntityPoses;
            // The player / corpse DObj DObjTraceline reads (CG_PointTraceToEntity's hit-location arm).
            scriptWorld.DObjs.BindCharacters(owner => players.CharacterDObj(owner.Entity, owner.Generation, owner.Predicted));
            // The cgame pose owner of players, corpses, items and missiles.
            for (int type = 1; type <= 4; ++type)
                scriptWorld.CompletedEntityPoses.RegisterOwner(type, players.CaptureEvaluatedEntityPose);
            players.MissileAnimation = (entity, generation, models) => scriptWorld.CentAnimLocals(entity, generation, 4, models);
            // The client ragdolls: ragdoll.cfg definition 1 (Ragdoll_Register's `exec ragdoll.cfg`) and the pool, on the
            // client's dvars; a player or corpse with a ragdoll trajectory gets one (T6RemotePlayerPresentation.RagdollDrives).
            T6RagdollDefinitions.Set(T6RagdollDefinitions.LoadClient(session.Database, Log));
            var ragdollDvars = new Dictionary<string, T6DvarHandle>(StringComparer.Ordinal);
            T6DvarHandle RagdollDvar(string name) => ragdollDvars.TryGetValue(name, out var handle) ? handle : ragdollDvars[name] = new(name);
            players.Ragdolls = new T6ClientRagdolls(
                name => RagdollDvar(name).GetFloat(session.Client.ClientDvars),
                name => name == "ragdoll_enable" ? (RagdollDvar(name).GetBool(session.Client.ClientDvars) ? 1 : 0)
                    : RagdollDvar(name).GetInt(session.Client.ClientDvars), Log);
            // The player presentation renders from CalcCamera, outside the client's gameplay phase: its query enters that
            // phase as the received model pass does (RunClientPresentation). The cgame scene's query runs inside its pass.
            players.RagdollTrajectory = (entity, generation) =>
            {
                bool ragdoll = false;
                if (listen is { } presentationListen)
                    presentationListen.RunClientPresentation(() => ragdoll = scriptWorld.HasRagdollTrajectory(entity, generation));
                return ragdoll;
            };
            scene.BindRagdolls(players.Ragdolls, scriptWorld.HasRagdollTrajectory);
            if (scriptWorld.EntityEvents is { } ragdollEvents) ragdollEvents.Ragdolls = players.Ragdolls;
            // G-B7a: pose.constantSet of the player / corpse models, the predicted player's of the view model.
            players.ShaderConstants = scriptWorld.FindCentityConstantSet;
            weapons.ShaderConstants = scriptWorld.FindPredictedPlayerConstantSet;
            fxScene.ReceivedModels = scene;
            scriptWorld.LaunchDynEntHandler = (modelHeader, origin, angles, launchOrigin, force, fxHeader) =>
            {
                if (destructibleDebris is not { } debris) return;
                int time = session.Client.ClientEngine.cgArray?.time ?? scriptWorld.ClientTime;
                var transform = T6ClientDestructibleDObjs.Transform(origin, angles);
                if (debris.SpawnLaunched(modelHeader, time, transform, launchOrigin, force, Log) is not int id)
                    return;
                if (fxHeader != 0)
                {
                    var fxHandle = fxScene.Runtime.PlayBolted(fxHeader, time, debris.CaptureFxBolt(id));
                    fxScene.Runtime.ReleaseCallerReference(fxHandle);
                }
            };
            // DynEntCl_CreateEntityModel's owner of this cgame (DynEntCl_Shutdown at its end): the 256 extra dynents, their spawned limit, fade and bodies.
            T6ClientDynEntOwner? DynEnts()
            {
                if (dynEnts is not null) return dynEnts;
                if (destructibleDebris is not { } debris || session.Database.LevelZone is not { } dynEntZone) return null;
                uint clipMap = dynEntZone.OfType(T6.Content.Loader.XAssetType.ClipMapPvs).Concat(dynEntZone.OfType(T6.Content.Loader.XAssetType.ClipMap)).First().Header;
                var memory = session.Database.Memory;
                var spawnedLimit = new T6DvarHandle("dynEnt_spawnedLimit");
                dynEnts = new T6ClientDynEntOwner(debris, memory, memory.U16(clipMap + (uint)T6.Content.Loader.L.clipMap_t.originalDynEntCount), fxScene.Runtime, 0,
                    () => session.Client.ClientEngine.cgArray?.time ?? scriptWorld.ClientTime,
                    () => spawnedLimit.GetInt(session.Client.ClientDvars), () => view.Cg.Vieworg, Log);
                return clientDynEnts = dynEnts;
            }
            // CG_DropWeaponClip 00469ee0: DynEntCl_CreateEntityModel(clip model, tag axis, tag origin, origin - playerMaxs.z, force, 0, &defaultPreset).
            players.WeaponClipDrop = drop =>
            {
                if (DynEnts() is not { } owner) return;
                var memory = session.Database.Memory;
                owner.CreateEntityModel(drop.ClipModel, drop.Transform, drop.HitPoint, drop.Force, 0,
                    () => T6ClientDropWeaponClip.DefaultPreset(memory, drop.ClipModel, drop.BodyModel));
            };
            // EV_CREATE_DYNENT (cg_event.cpp:1290-1320): DynEntCl_CreateEntityModel(model, quat, pos.trBase, pos.trDelta, apos.trDelta, 0, null), then DynEntCl_SetFadeOut
            // and, with un1.scale, DynEntCl_PlayBoltedFX.
            scriptWorld.CreateDynEntHandler = (modelHeader, origin, angles, hitPoint, force, fxHeader) =>
            {
                if (DynEnts() is not { } owner) return;
                ushort id = owner.CreateEntityModel(modelHeader, T6ClientDestructibleDObjs.Transform(origin, angles), hitPoint, force, 0);
                if (id == T6ClientDynEntOwner.Failed) return;
                owner.SetFadeOut(id);
                if (fxHeader != 0 && destructibleDebris is { } fxDebris && owner.TryDebrisId(id, out int debrisId))
                {
                    int fxTime = session.Client.ClientEngine.cgArray?.time ?? scriptWorld.ClientTime;
                    var fxHandle = fxScene.Runtime.PlayBolted(fxHeader, fxTime, fxDebris.CaptureFxBolt(debrisId));
                    fxScene.Runtime.ReleaseCallerReference(fxHandle);
                }
            };
            audioPoses = clientAudioPoses = new(scriptWorld.AudioContext, session.Client.ClientEngine.cgArray ??
                throw new InvalidOperationException("Sound pose publication requires the actual cgame owner."),
                entity => scriptWorld.CentPose(entity).Origin);
            if (clientAudioEngine is { IsAvailable: true } liveAudio)
            {
                scriptWorld.AudioContext.PlayOneShotHandler = liveAudio.PlayOneShot;
                scriptWorld.AudioContext.PublishCommandHandler = _ => { };
                scriptWorld.AudioContext.PlaybackControl = liveAudio;
                scriptWorld.AudioContext.PlayRandomHandler = liveAudio.PlayRandom;
                scriptWorld.AudioContext.StopEntitySoundsHandler = entity => liveAudio.StopEntitySounds(entity);
                scriptWorld.AudioContext.StopEntityAliasHandler = liveAudio.StopEntitySounds;
                scriptWorld.AudioContext.StopEntityLoopHandler = liveAudio.StopEntityLoop;
                scriptWorld.AudioContext.SetLoopStateHandler = liveAudio.SetEntityLoopState;
                scriptWorld.AudioContext.PumpEntityLoopHandler = liveAudio.PumpEntityLoop;
                scriptWorld.AudioContext.PlayWithNotifyHandler = liveAudio.PlayWithNotify;
                scriptWorld.AudioContext.PlayBattleChatterHandler = liveAudio.PlayBattleChatter;
                scriptWorld.AudioContext.SetReverbHandler = liveAudio.SetReverb;
                scriptWorld.AudioContext.DeactivateReverbHandler = liveAudio.DeactivateReverb;
                scriptWorld.AudioContext.SetGroupSnapshotHandler = liveAudio.SetGroupSnapshot;
                // SND_SetEntContext of CG_SoundUpdateAmbient's room contexts (T6ClientSoundAmbient.cs).
                scriptWorld.AudioContext.SetEntContextHandler = liveAudio.SetEntContext;
                scriptWorld.AudioContext.UnknownEntContext = Log;
                scriptWorld.AudioContext.PlayWhizbyHandler = (start, end, whiz, crack) =>
                {
                    bool uw = listen?.Prediction.Predicted is { Waterlevel: >= 3 };
                    liveAudio.PlayWhizby(start, end, whiz, crack, uw);
                };
            }
            fxScene.BindScriptFx(scriptWorld.ScriptFx, (entity, tag) =>
            {
                var packet = entity < 0x700 ? scriptWorld.FindCGameModelEntity(entity) : null;
                int type = packet == null ? -1 : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(
                    packet.Image.AsSpan(GL.entityState_s.eType));
                T6WeaponFxEmitter.CapturedBolt captured;
                // The received cgame scene's own entities (general, script mover, turret, zombie actor and actor corpse,
                // T6ClientScriptWorld.OwnsReceivedModel) bolt to the DObj that scene poses.
                if (T6ClientScriptWorld.OwnsReceivedModel(type))
                {
                    scene.Refresh();
                    int temporalBit = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                        packet!.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) >> 1 & 1);
                    captured = scene.CaptureFxBolt(entity, packet.Generation, tag, temporalBit);
                }
                else if (entity >= 0x700) captured = weapons.CaptureScriptFxBolt(0, entity, tag);
                else
                {
                    // Players, corpses, items and missiles. Retail processed the entity (pose and DObj) before the
                    // client scripts of the frame; CG_PlayBoltedEffect (0043c800) bolts to the root (bone 0x1ff)
                    // when the DObj has no such tag.
                    players.EnsureEvaluated(entity);
                    captured = entity == scriptWorld.ClientNum
                        ? players.CaptureLocalFxBolt(0, entity, tag)
                        : players.CaptureFxBolt(0, entity, scriptWorld.RequireEntity(entity).Generation, tag);
                }
                // playfxontag has already checked that the entity holds a DObj. What is left is a DObj this client
                // cannot pose right now (a hidden player or a missile outside its visible gates, whose components
                // are not evaluated): the effect is not started, and the log says so.
                if (!captured.Available)
                {
                    Log($"T6 client FX: tag '{tag}' of entity {entity} (type {type}) has a DObj without an evaluated pose; the bolted effect is not played");
                    return default;
                }
                return new(new(entity, captured.Bone, 0x3ff), T6FxScheduling.Frame.Identity,
                    captured.TemporalBit, captured.Owner);
            });
            scriptFxBound = true;
            // R_ChooseShadowedLights: at most sm_maxLights of the shadow capable lights draw a shadow (P4a).
            primaryLights = primaryLightPublication = new T6PrimaryLightPublication(World, scriptWorld, Log,
                () => T6ShadowedLightSelection.ReadSettings(session));
        }
        catch
        {
            Release();
            throw;
        }
        return new CgameOwners(Release);
    }

    // CG_Shutdown's release of one cgame's owners (once).
    sealed class CgameOwners(Action release) : IDisposable
    {
        bool released;
        public void Dispose()
        {
            if (released) return;
            released = true;
            release();
        }
    }

    // CG_GetHandViewmodel: the current server snapshot supplies the team's scripted hands (setviewmodel at spawn).
    static string? ScriptedHands(T6ClientConnection server)
    {
        if (server.LastSnapshot is not { } snapshot) return null;
        int index = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(
            snapshot.PlayerState.AsSpan(GL.playerState_s.viewmodelIndex, 4));
        return index > 0 ? server.Game.SV_GetConfigstring(0x436 + index) : null;
    }

    // The view model residency candidates of this frame (T6ViewmodelPrefetch): the held weapons, the custom classes' loadouts
    // (re-read once per snapshot while the local player can pick a class, i.e. is not playing) and the snapshot's weapon items.
    // The precached-item source (RegisteredItemsOutsideWeaponTable) is not fed: making those 70 killstreak / objective view
    // models resident reaches materials whose single dependency closure exceeds the renderer's 64 MiB candidate upload budget
    // (the hunter-killer drone), which the material residency admission treats as fatal; it is fed once that admits them.
    readonly List<uint> prefetchWorldItems = [];

    void PrefetchViewmodels(T6ClientConnection server, T6PlayerState ps)
    {
        if (viewmodelPrefetch is not { } prefetch) return;
        // The game's weapon registry and CAC tables are read in the client host's scope (LuiCodEngine.Current), as T6ListenServer
        // enters it for its own steps.
        using var scope = (T6.Content.T6ContentPlugin.LiveSession ??
            throw new InvalidOperationException("The view model prefetch needs its live loaded client session.")).Client.Enter();
        IReadOnlyList<uint>? classWeapons = null;
        if (server.LastSnapshot is { } snapshot && (ps.PmType != 0 || classPredictionSnapshotTime == int.MinValue) &&
            snapshot.ServerTime != classPredictionSnapshotTime)
        {
            classPredictionSnapshotTime = snapshot.ServerTime;
            classWeapons = server.Game.CustomClassLoadoutWeapons(server.LocalClient, 0);
        }
        var worldItems = prefetchWorldItems; // reused: Update neither retains nor mutates it
        worldItems.Clear();
        if (server.ClientScriptWorld is { } scriptWorld)
            foreach (var entity in scriptWorld.PacketEntities)
                // ET_ITEM (3): G_SpawnItem stores the item's weapon in entityState.weapon.
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)) == 3)
                    worldItems.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.weapon)));
        prefetch.Update(new(ps, ScriptedHands(server), classWeapons, worldItems, null));
    }

    // The local simulation has no weapons (see OnStart): when it steps instead of the requested listen server, say so once.
    void LogMovementOnlyFallback(string reason)
    {
        if (movementOnlyLogged)
            return;
        movementOnlyLogged = true;
        Log($"ERROR: {reason}: gameplay is waiting for the server session. See the preceding startup error.");
    }

    // A probe teleport: the simulation moves the player and its view; the Ferrite actor and the presentation follow.
    void TeleportPlayer(T6ProbeTeleport teleport)
    {
        sim!.Teleport(teleport);
        TeleportTo(sim.Ps.Origin + new Vector3(0, 0, mirroredHullHeight * 0.5f));
        view.MarkTeleported();
    }

    // The probes' log: the playerState every 50 ms (move probes) or the position every quarter second (collision probe).
    void LogProbe(bool done)
    {
        if (probe is null || done)
            return;
        T6PlayerState ps = sim!.Ps;
        if (probe.LogsPlayerState)
        {
            int slot = (int)(probe.Time * 20);
            if (slot == probeLogged)
                return;
            probeLogged = slot;
            Log(sim.ProbeLine(probe.Time));
        }
        else if (probe.Time < 3.0)
        {
            int quarter = (int)(probe.Time * 4);
            if (quarter == probeLogged)
                return;
            probeLogged = quarter;
            Log($"walk-probe t={probe.Time:F2} position={ps.Origin} grounded={ps.GroundEntityNum != 0x3ff}");
        }
    }

    void LogListenProbe()
    {
        if (probe is null || listenProbeSummary || listen?.Prediction.ServerState is not { } ps || probe.Time <= 0) return;
        if (profileFixture)
        {
            // Keep readiness evidence without the normal probe's per-command ammo/event
            // formatting and output, which would contaminate a timed allocation capture.
            int second = (int)probe.Time;
            if (second == profileStatusSecond) return;
            profileStatusSecond = second;
            int joinedBots = 0, playingBots = 0;
            for (int slot = 0; slot < listen.Game.svs_clients.Length; ++slot)
            {
                var client = listen.Game.svs_clients[slot];
                if (!client.bIsTestClient || client.state != 5) continue;
                ++joinedBots;
                var facts = listen.Game.Facts(slot);
                var play = listen.Game.BotPlayFacts(slot);
                if (facts.Connected == 2 && facts.SessionState == 0 && facts.Inuse &&
                    play.Health > 0 && play.Team is 1 or 2 && play.SpawnCount > 0 && play.Weapon.Length != 0)
                    ++playingBots;
            }
            string engineTick = profileEngineTick is { } lastTick
                ? lastTick.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unavailable";
            var localFacts = listen.Game.Facts(0);
            Log($"profile fixture: gameplay t={probe.Time:F3} engineTick={engineTick} cmdtime={ps.CommandTime} pmtype={ps.PmType} " +
                $"weapon=0x{ps.WeaponData:x} blocked={T6.Content.T6ContentPlugin.GameplayInputBlocked} " +
                $"origin={ps.Origin} velocity={ps.Velocity} joinedBots={joinedBots} playingBots={playingBots} " +
                $"snapshotTime={listen.Prediction.SnapshotServerTime} predictedOrigin={listen.Prediction.Predicted?.Origin} " +
                $"predictedPitch={listen.Prediction.Predicted?.ViewanglesPitch} predictedYaw={listen.Prediction.Predicted?.ViewanglesYaw} " +
                $"serverOrigin={localFacts.Origin} localSpawnCount={localFacts.SpawnCount}");
            if (combatView is not null)
                Log(listen.Game.ProfileCombatSample(probe.Time, engineTick, combatView));
            return;
        }
        if (ps.CommandTime != listenProbeCommandTime)
        {
            listenProbeCommandTime = ps.CommandTime;
            bool sprint = (ps.PmFlags & T6PmFlags.Sprint) != 0;
            bool dive = (ps.PmFlags & T6PmFlags.Dive) != 0;
            bool ground = ps.GroundEntityNum != 0x3ff;
            probeSawSprint |= sprint;
            probeSawDive |= dive;
            probeSawDiveAir |= dive && !ground;
            probeSawLanding |= probeSawDiveAir && ground;
            probeSawExit |= probeSawDive && !dive && ps.LastDtpEnd > 0;
            probeSawStand |= probeSawExit && ps.ViewHeightTarget == 60;
            Log($"listen-authoritative move-probe t={probe.Time:F3} cmdtime={ps.CommandTime} " +
                $"origin={ps.Origin} velocity={ps.Velocity} flags=0x{ps.PmFlags:x} ground={ps.GroundEntityNum:x} " +
                $"vh={ps.ViewHeightCurrent:F2} vht={ps.ViewHeightTarget} dtpEnd={ps.LastDtpEnd} " +
                $"weapon=0x{ps.WeaponData:x} weaponstate={ps.Weaponstate} anim={ps.WeapAnim} " +
                $"ads={ps.FWeaponPosFrac:F3} shots={ps.WeaponShotCount}/{ps.WeaponShotCountLeft} " +
                $"clips=[{string.Join(',', ps.AmmoInClip)}] reserve=[{string.Join(',', ps.AmmoNotInClip)}] " +
                $"grenadeTime={ps.GrenadeTimeLeft} eventSeq={ps.PredictableEventSequence} " +
                $"events=[{string.Join(',', ps.PredictableEvents)}]");
        }
        if (listenProbeDone && !listenProbeSummary)
        {
            listenProbeSummary = true;
            Log($"listen-authoritative move-probe completed sprint={probeSawSprint} dive={probeSawDive} " +
                $"airborneDive={probeSawDiveAir} landing={probeSawLanding} exit={probeSawExit} restoredStand={probeSawStand}. " +
                "These are server snapshot observations; camera/weapon visibility requires rendered-frame review.");
        }
    }

    /// <summary>The engine's per-rendered-frame camera (Object::CalcCamera): the retail view of <see cref="T6CgViewDriver"/>.</summary>
    protected override void CalcCamera(in CameraFrame frame, ref MinimalViewInfo viewInfo)
    {
        using (T6Profile.Scope(T6ProfileScopes.CameraView)) view.CalcCamera(frame, ref viewInfo);
        if (weaponPresentation is { } weapons)
            viewInfo.ViewModelFieldOfView = weapons.WeaponVerticalFieldOfView;
        using (T6Profile.Scope(T6ProfileScopes.CameraWeapon))
        {
            weaponPresentation?.Render(viewInfo);
            weaponPresentation?.ApplyCameraAnimation(ref viewInfo);
        }
        using (T6Profile.Scope(T6ProfileScopes.CameraRandomsounds)) listen?.RunClientRandomSounds();
        using (T6Profile.Scope(T6ProfileScopes.CameraRemoteplayers)) using (T6HitchTrace.Begin("camera.remoteplayers")) remotePlayers?.Render(view.Cg.RenderingThirdPerson);
        if (receivedModels is { } received && listen is { } modelListen)
            using (T6Profile.Scope(T6ProfileScopes.CameraReceivedmodels)) modelListen.RunClientPresentation(received.Refresh);
        // R_RenderScene exposure adaptation follows the final source camera,
        // independently of pending shots/effects and unchanged simulation time.
        // R_SetExposure's postFxInfo->exposureRemap becomes the view's scene colour pre-exposure (T6ViewPostProcess).
        T6FxViewExposure.Sample? exposureSample = null;
        if (clientViewExposure is { IsInitialized: true } exposure)
            using (T6Profile.Scope(T6ProfileScopes.CameraExposure))
            {
                var sample = exposure.Frame(viewInfo.Location);
                viewPostProcess?.Publish(sample);
                exposureSample = sample;
            }
        // R_RenderScene's world fog follows the same final source camera (T6ClientViewWorldFog): the T6WorldFog
        // collection and the view's height fog (T6ViewPostProcess) from one GfxFog record.
        clientViewWorldFog?.Frame(viewInfo.Location);
        if (worldOriginalPrograms is not null && clientViewWorldFog is { HasLatest: true })
            worldOriginalPrograms.UpdateSceneConstants(clientViewWorldFog.Latest, exposureSample?.ExposureRemap);
        // R_SetupRenderScene's per-view sky / HDR code constants (T6View: hdrControl0 from the same exposure sample).
        clientViewCollection?.Frame(viewInfo, exposureSample);
        // NOT RETAIL: a session that outlives its live client (a failed level load retired the client; the front end is back) has no dvar system to read: the post
        // effects pass wants the client's dvars, and with none the Dvars.Current fallback threw every frame ("no dvar system is current on this thread").
        if (T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars is { } dvars &&
            listen?.ClientScriptWorld is { } postFxScript &&
            postFxScript.Engine.cgArray is { } postFxCg)
        {
            if (dvars.Dvar_FindVar("sm_sunQuality"u8) is { } sunQualityDvar)
                viewPostProcess?.PublishSunShadows(T6.Content.LuiCod.Dvars.Dvar_GetInt(sunQualityDvar));
            filmPostFx?.Frame(viewInfo.Location, postFxCg);
            fxaaPostFx?.Frame(dvars);
            float dofNearClip = MathF.Max(1.0f, T6.Content.Lui.Lui.R_GetDefaultNearClip(dvars));
            additionalPostFx?.Frame(postFxCg, postFxScript.VisionSets.Refdef,
                postFxCg.time * 0.001f, dvars: dvars,
                depthOfField: view.Cg.Dof.IsActive ? view.Cg.Dof : null,
                nearClip: dofNearClip, farClip: 10000.0f);
        }
        // The R_ front end's per-frame copy of refdef.primaryLights (frontEndDataOut->shadowableLights).
        // R_ChooseShadowedLights chooses the frame's shadowed lights for this view at the scene (cg) time.
        primaryLightPublication?.PublishPrimaryLights(listen is { } shadowListen
            ? T6ShadowedLightSelection.ViewOf(viewInfo, shadowListen.Prediction.ClientTime) : null);
        if (clientFxScene is { } fx && listen is { } fxListen && fxListen.Prediction.ServerState is { } fxServer)
            using (T6Profile.Scope(T6ProfileScopes.CameraFx)) using (T6HitchTrace.Begin("camera.fx")) fx.Frame(viewInfo, fxListen.Prediction.Pm.Ps, fxServer.OtherFlags, fxServer.ClientNum, view.Cg.RenderingThirdPerson,
                fxListen.Prediction.ClientTime,
                T6.Content.LuiCod.Dvars.Dvar_GetBool(T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars.Dvar_FindVar("cg_drawGun"u8)));
        if (clientGlassRenderer is { } glassRenderer && listen is { } glassListen)
            glassRenderer.Frame(viewInfo, glassListen.ClientScriptWorld, glassListen.Prediction.ClientTime);
        // Only from combat start: loading/menu/wait-for-spawn camera frames vary run to run and must not shift the windows.
        if (combatView is not null && combatStarted)
            using (T6Profile.Scope(T6ProfileScopes.CameraStatehash)) HashClientState(viewInfo);
        if (probe is not null && listen is not null && probe.Time > 0 && !listenProbeSummary)
        {
            int slot = (int)(probe.Time * (profileFixture ? 1 : 10));
            if (slot != listenProbeCameraSlot)
            {
                listenProbeCameraSlot = slot;
                Log($"listen-probe rendered-camera t={probe.Time:F3} location={viewInfo.Location} " +
                    $"rotation={viewInfo.Rotation} fov={viewInfo.FieldOfView:F2} weaponFov={viewInfo.ViewModelFieldOfView:F2} " +
                    $"weaponPresentationBound={weaponPresentation is not null}");
            }
        }
        IReadOnlyList<T6.Content.LuiCod.LuiCodOverheadNameEntry>? overheadNames = null;
        if (weaponReticle is not null &&
            listen?.ClientScriptWorld is { } nameScript &&
            nameScript.Engine.cgArray is { } nameCg &&
            T6.Content.T6ContentPlugin.LiveSession?.Client.ClientDvars is { } nameDvars)
        {
            int viewedClient = listen.Prediction.Predicted?.ClientNum ?? listen.LocalClient;
            using var _ = listen.EnterGameplayPhase();
            overheadNames = overheadNameScanner.Capture(
                nameCg,
                nameDvars,
                view.Cg.Vieworg,
                view.Cg.RefdefAxis0,
                listen.LocalClient,
                viewedClient,
                view.Cg.RenderingThirdPerson != 0,
                slot => remotePlayers is not null && remotePlayers.TryGetEntityTagWorldPos(slot, "j_head", out var headPos) ? headPos : null,
                (start, end, passEnt) =>
                {
                    var tr = nameScript.CG_TracePoint(start, end, passEnt, 0x280b001u, locational: true, staticModels: true, checkRopes: false);
                    return (tr.HitType == 1 ? tr.HitId : -1, tr.Fraction);
                },
                (start, end, passEnt) =>
                {
                    var tr = nameScript.CG_TraceCapsulePoint(start, end, passEnt, 0x2803001u);
                    return tr.Fraction >= 1.0f || tr.HitType == 1;
                });
        }
        weaponReticle?.Capture(view.Cg, ref viewInfo, overheadNames);
    }

    void SyncWorldClockTimeScale(float codeTimeScale)
    {
        if (!World.Clock.IsAvailable) return;
        float clamped = float.IsFinite(codeTimeScale) && codeTimeScale >= 0.0f ? codeTimeScale : 1.0f;
        int maxScale = World.Clock.MaxTimeScale;
        if (maxScale > 0 && clamped > maxScale) clamped = maxScale;
        if (MathF.Abs(clamped - lastAppliedClockTimeScale) > 1e-4f)
        {
            World.Clock.SetTimeScale(clamped);
            lastAppliedClockTimeScale = clamped;
        }
    }

    /// <summary>
    /// NOT RETAIL, benchmark only (T6_PROFILE_COMBAT=1): the client-state fingerprint (T6ClientStateHash), fed once per camera
    /// frame at the end of CalcCamera, after remotePlayers.Render and the FX publication. A closed 600-frame window is logged.
    /// </summary>
    void HashClientState(in MinimalViewInfo viewInfo)
    {
        var cg = T6.Content.T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray;
        uint cgameHoldrand = 0;
        int snapshotTime = 0;
        if (listen is { } connection)
        {
            cgameHoldrand = connection.ClientGame.holdrand_d631f8;
            snapshotTime = connection.Prediction.SnapshotServerTime;
        }
        ulong viewWords = T6ClientStateHash.ViewWords(cg, snapshotTime, viewInfo.Location, viewInfo.Rotation.Pitch,
            viewInfo.Rotation.Yaw, viewInfo.Rotation.Roll, viewInfo.FieldOfView);
        int elements = 0;
        ulong fx = clientFxScene is { } scene ? scene.Runtime.StateHash(out elements) : 0;
        ulong pose = remotePlayers?.PoseStateHash() ?? 0;
        if (combatView!.State.Frame(viewWords, fx, T6ClientStateHash.RngWords(cgameHoldrand), pose,
                clientFxScene?.Runtime.ActiveEffects ?? 0, elements))
            Log(combatView.State.WindowLine());
    }

    /// <summary>
    /// The "t6.clipmap" provider query data (T6Content, Docs/T6ClipMapQueryData.md): the retail clipMap_t the GJK
    /// player traces walk. Without it the retail ground and slide routines cannot run, and they fail loudly.
    /// </summary>
    void LoadClipMap()
    {
        ProviderQueryData? data = World.GetProviderQueryData(T6ClipMap.Key);
        if (data is null)
        {
            Log("WARNING: the level carries no t6.clipmap provider query data; re-cook it with the current T6Content.");
            return;
        }
        if (data.FormatVersion != T6ClipMap.FormatVersion)
            throw new InvalidDataException($"t6.clipmap format {data.FormatVersion} is not {T6ClipMap.FormatVersion}");
        clipMapBlob = data.Data;
        T6CollisionMap map = sim!.LoadClipMap(data.Data);
        Log($"t6.clipmap: {map.Clip.Brushes.Length} brushes, {map.Clip.Partitions.Length} partitions, " +
            $"{map.Clip.Leafs.Length} leafs.");
    }

    /// <summary>PlayerCmd_SetSprintDuration (server 0x00588a70) on the local player.</summary>
    public void SetSprintDuration(float seconds) => sim!.SetSprintDuration(seconds);

    /// <summary>PlayerCmd_SetSprintCooldown (server 0x00588b70) on the local player.</summary>
    public void SetSprintCooldown(float seconds) => sim!.SetSprintCooldown(seconds);
}

[FeClass(SchematicType = true, Schematicable = true, Category = "BlackOps2")]
public class WalkingGameMode : GameMode
{
    /// <summary>GScr_PlaceSpawnPoint's upward probe (DCONSTcg_hudDamageIconWidth = 128).</summary>
    const float PlaceSpawnPointRise = 128f;
    /// <summary>GScr_PlaceSpawnPoint's drop (__real_48800000 = 262144).</summary>
    const float PlaceSpawnPointDrop = 262144f;
    /// <summary>
    /// GScr_PlaceSpawnPoint's G_TraceCapsule contents mask (0x2818011). T6Content publishes every world surface with
    /// its retail contents as the provider contents word, so the retail mask selects the retail surfaces.
    /// </summary>
    const uint PlaceSpawnPointMask = 0x2818011;

    protected override void OnStart() => Log("Black Ops II C# map session started.");
    protected override void OnPlayerSpawned(GameObject pawn) => Log($"Black Ops II C# player spawned at {pawn.Position}.");

    /// <summary>
    /// The MP gametypes drop every spawn point onto the floor before choosing one
    /// (maps\mp\gametypes\_spawnlogic::placeSpawnPoints -> placeSpawnPoint -> GScr_PlaceSpawnPoint), so the same
    /// placement runs here over every offered start; the engine order then picks one.
    /// </summary>
    protected override int ChoosePlayerStart(IReadOnlyList<PlayerStart> starts)
    {
        if (Environment.GetEnvironmentVariable("T6_COLLISION_PROBE") == "1")
            ProbeCollision(starts);
        foreach (PlayerStart start in starts)
            PlaceSpawnPoint(start);
        return -1;
    }

    /// <summary>
    /// Diagnostic (T6_COLLISION_PROBE=1): a vertical line through the surfaces of the retail player mask
    /// (<see cref="PlaceSpawnPointMask"/>) from 64 above each
    /// spawn's floor point to 64 below it, logged in the format of <c>T6ContentTests world &lt;install&gt; &lt;map&gt;
    /// --probe</c>, which computes the same lines offline from the extracted collision.
    /// </summary>
    void ProbeCollision(IReadOnlyList<PlayerStart> starts)
    {
        var every = new ObjectTypeQueryParams(CollisionObjectTypes.None, PlaceSpawnPointMask);
        foreach (Vector3 floor in starts.Select(s => s.Position - new Vector3(0, 0, PlayerStart.CapsuleHalfHeight))
                     .Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z))
        {
            string at = $"({floor.X:F1} {floor.Y:F1} {floor.Z:F1})";
            if (!World.LineTraceSingleByObjectType(floor + new Vector3(0, 0, 64), floor - new Vector3(0, 0, 64), every,
                    out HitResult hit, new CollisionQueryParams { IgnoreOwner = false }))
            {
                Log($"collision-probe {at} miss");
                continue;
            }
            Log($"collision-probe {at} z={hit.Location.Z:F1} type={hit.PhysMaterial}({hit.SurfaceType}) " +
                $"sflags=0x{hit.SurfaceFlags:X} contents=0x{hit.Contents:X}{(hit.StartPenetrating ? " startsolid" : "")}");
        }
    }

    /// <summary>
    /// GScr_PlaceSpawnPoint (t6mp 0x005e14b0): trace the player capsule up 128 from the spawn origin, then down 262144
    /// from where it stopped, and move the spawn to where the downward trace ended; a start-solid check of the result
    /// only warns. Retail origins are the hull bottom; T6Content emits each spawn as a PlayerStart standing on that
    /// point (PlayerStart.FromFloorPoint), and a PlayerStart's position is the spawned capsule's centre.
    /// </summary>
    void PlaceSpawnPoint(PlayerStart start)
    {
        var hull = CollisionShape.MakeCapsule(WalkingCharacter.HullRadius, WalkingCharacter.HullHalfHeight);
        Vector3 origin = start.Position - new Vector3(0, 0, PlayerStart.CapsuleHalfHeight);
        Vector3 centre = origin + new Vector3(0, 0, WalkingCharacter.HullHalfHeight);

        var mask = new ObjectTypeQueryParams(CollisionObjectTypes.None, PlaceSpawnPointMask);
        var noIgnore = new CollisionQueryParams { IgnoreOwner = false };
        Vector3 up = centre + new Vector3(0, 0, PlaceSpawnPointRise);
        centre = World.SweepSingleByObjectTypeCore(centre, up, hull, mask, out HitResultCore hit, noIgnore) ? hit.Location : up;
        Vector3 down = centre - new Vector3(0, 0, PlaceSpawnPointDrop);
        centre = World.SweepSingleByObjectTypeCore(centre, down, hull, mask, out hit, noIgnore) ? hit.Location : down;

        if (World.SweepSingleByObjectTypeCore(centre, centre, hull, mask, out hit, noIgnore) && hit.StartPenetrating)
            Log($"WARNING: Spawn point is in solid at ({(int)origin.X}, {(int)origin.Y}, {(int)origin.Z})");
        start.Position = centre;
    }
}
