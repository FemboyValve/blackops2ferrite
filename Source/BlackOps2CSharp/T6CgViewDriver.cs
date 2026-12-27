using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// The cgame half of the local player (Docs/ViewParity.md): the retail first-person view state (cg_t), one prediction
/// frame per fixed step and the engine camera hook. It reads the simulated playerState (<see cref="T6LocalPlayerSim"/>) and
/// produces the camera; it never writes the simulation. Moved out of <c>WalkingCharacter</c>, which keeps only the engine
/// glue (input devices, the actor and the camera hand-off).
/// </summary>
internal sealed class T6CgViewDriver(Action<string> log, Action<T6ViewDvars>? refreshScopedDvars = null) : IDisposable
{
    // cg_t view state; each client frame is one cgame prediction frame (a rendered frame in the listen-server game, a fixed step in the movement-only simulation), each rendered frame one CG_CalcViewValues.
    readonly T6CgView cg = new();
    readonly T6ClientRespawnState respawn = new();
    readonly T6ViewDvars viewDvars = T6ViewDvarOverrides.Apply(new T6ViewDvars(),
        Environment.GetEnvironmentVariable("T6_VIEW_DVARS"));
    // T6_VIEW_TRACE=1: one log line per rendered frame with the camera and the view state it came from.
    readonly bool viewTrace = Environment.GetEnvironmentVariable("T6_VIEW_TRACE") == "1";
    MinimalViewInfo? previousFrameView, currentFrameView;
    bool teleported;
    bool wasScriptCamActive;
    IDisposable? weaponDefsBinding;
    IT6WeaponDefs? sourceWeaponDefs;

    /// <summary>The killcam entity camera and the cgame it reads (the listen client's); null on a client without one.</summary>
    internal T6ClientKillcamCamera? Killcam { get; set; }
    internal Func<T6.Content.LuiCod.LuiCodCgame?>? KillcamCgame { get; set; }
    /// <summary>centity_t.pose lookup (cg_entitiesArray[0][ent].pose) for CG_ScrCamCalcView (Game Over / script camera).</summary>
    internal Func<int, (Vector3 Origin, Vector3 Angles)>? ScriptCameraEntityPose { get; set; }

    /// <summary>CG_VisionSetApplyToRefdef(localClientNum, false) (t6mp 00446240): CG_CalcViewValues calls it after its
    /// first CG_CalcFov and again after the killcam entity camera (T6View.CalcViewValues). The cgame vision set owner's;
    /// null on a client without one.</summary>
    internal Action? ApplyVisionSetToRefdef { get; set; }

    /// <summary>The cg_t view state (the HUD's weapon gates read its predicted player state).</summary>
    internal T6CgView Cg => cg;
    internal T6ClientRespawnState RespawnState => respawn;
    /// <summary>s_cameraShakeSet over the four records CG_Respawn clears (RespawnState.CameraShake).</summary>
    internal T6CameraShakeSet CameraShake => cg.CameraShake ??= new(respawn.CameraShake);

    /// <summary>CG_Respawn direct state stores. The source-selected mode saves
    /// the prior complete prediction before installing the new snapshot. Named
    /// subsystem calls remain the connected lifecycle consumer's responsibility.</summary>
    internal void RespawnFromSnapshot(T6PlayerState snapshot, ReadOnlySpan<byte> snapshotImage,
        ReadOnlySpan<byte> previousPredictionImage, int mode, int time) =>
        respawn.ResetDirect(cg, snapshot, snapshotImage, previousPredictionImage, mode, time);

    /// <summary>CG_ExtractTransPlayerState on the source client-switch boundary.</summary>
    internal void CopyOldTransitionState(ReadOnlySpan<byte> sourcePlayerState)
    {
        var copied = new T6ClientRespawnState.SavedPlayer(); copied.Save(sourcePlayerState);
        cg.OldTrans.CopyFrom(copied);
    }

    /// <summary>cg.stepViewStart: the step smoothing's start time, read by the prediction's pmove.</summary>
    public int StepViewStart => cg.StepViewStart;

    /// <summary>True once a live session's weapon definitions back the view's weapon fields.</summary>
    public bool HasWeaponDefs => weaponDefsBinding is not null;

    /// <summary>
    /// The view's weapon fields (bob cycle scales, ADS bob, reticle, weapon fov) read bg_weaponVariantDefs, which retail's cgame
    /// shares with the game that loaded it (listen server) or fills itself in CG_Init (0x0040dfc0 -> 0x00570370). The creator that
    /// owns the live registry binds it here once the registry is filled, before the first prediction frame; the binding lasts until
    /// <see cref="Dispose"/>. Without it the view knows only defaultweapon_mp and traps on any other held weapon.
    /// </summary>
    public void BindWeaponDefs(IT6WeaponDefs defs)
    {
        if (weaponDefsBinding is not null)
            throw new InvalidOperationException("the view's weapon definitions are already bound");
        weaponDefsBinding = T6ViewWeaponDef.Bind(defs);
        sourceWeaponDefs=defs;
    }

    /// <summary>Releases the weapon definitions (session shutdown): the view reads nothing from a registry that is going away.</summary>
    public void Dispose()
    {
        weaponDefsBinding?.Dispose();
        weaponDefsBinding = null;
        sourceWeaponDefs=null;
    }

    /// <summary>The landing events (event, parm) the entity event dispatcher found since the last view frame.</summary>
    internal Func<IReadOnlyList<(int Event, int Parm)>>? TakeLandingEvents { get; set; }

    /// <summary>A teleport starts the presentation afresh (the retail EF_TELEPORT_BIT toggle also restarts the view).</summary>
    public void MarkTeleported()
    {
        teleported = true;
        cg.PredictedError = Vector3.Zero;
        cg.PredictedErrorTime = 0;
    }

    /// <summary>
    /// Retail <c>CG_PredictPlayerState_Internal</c> error-decay accumulator (<c>cg.predictedError</c> /
    /// <c>cg.predictedErrorTime</c>): decays any prior error over 100 ms, adds <paramref name="errorDelta"/>
    /// (<c>oldOrigin - newOrigin</c>), and lets <see cref="T6View.CalcViewValues"/> smoothly converge the view.
    /// </summary>
    internal void ApplyPredictionError(Vector3 errorDelta, int time, bool isTeleport)
    {
        if (isTeleport || !float.IsFinite(errorDelta.X) || !float.IsFinite(errorDelta.Y) || !float.IsFinite(errorDelta.Z))
        {
            cg.PredictedError = Vector3.Zero;
            cg.PredictedErrorTime = 0;
            if (isTeleport) teleported = true;
            return;
        }
        float oldE = (100.0f - (float)(time - cg.PredictedErrorTime)) * 0.00999999978f;
        Vector3 decayed = oldE > 0f ? cg.PredictedError * MathF.Min(oldE, 1f) : Vector3.Zero;
        Vector3 combined = decayed + errorDelta;
        if (combined.LengthSquared() > 256f * 256f)
        {
            cg.PredictedError = Vector3.Zero;
            cg.PredictedErrorTime = 0;
            teleported = true;
            return;
        }
        if (combined.LengthSquared() > 1e-6f)
        {
            cg.PredictedError = combined;
            cg.PredictedErrorTime = time;
        }
    }

    /// <summary>
    /// Calculate the view from the prediction owner's current PS at the current client clock.
    /// Follow/demo/synchronous interpolation is already owned by that prediction client.
    /// Only ordinary prediction runs its step-smoothing tail; other admissions retain its history.
    /// </summary>
    /// <param name="damageFeedback">False on a headless host: CG_DamageFeedback needs the live client's HUD session; without it
    /// the frame's view has no damage kick (PORT-DIVERGENCE of the headless harness only).</param>
    public void PredictionFrame(T6Pmove pm, int time, bool predictsCommands = true, int? nextSnapshotPmType = null,int? snapshotServerTime=null,
        bool damageFeedback = true)
    {
        RefreshScopedDvars();
        cg.Time = time;
        if (predictsCommands && !viewDvars.GSynchronousClients)
            T6View.PredictStepSmoothing(cg, pm.ViewChange, pm.ViewChangeTime, nextSnapshotPmType ?? pm.Ps.PmType, viewDvars);
        if (damageFeedback) T6ClientDamageFeedback.Transition(sourceWeaponDefs,cg,pm.Ps,snapshotServerTime);
        // CG_EntityEvent's landing cases (cg.landChange / cg.landTime). A client with the entity event dispatcher takes
        // the events it found on the predicted player's rings; a stand-alone view walks the predictable ring itself.
        if (TakeLandingEvents is { } landings)
            foreach (var (landingEvent, landingParm) in landings()) T6View.EntityEventLanding(cg, landingEvent, landingParm);
        else
            T6View.CheckPlayerstateEvents(cg, pm.Ps, cg.OldTrans);
        cg.OldTrans.Extract(pm.Ps);
        cg.Frametime = time - cg.PredictedFrameTime;
        cg.PredictedFrameTime = time;
        cg.Predicted = pm.Ps.Clone();
        // CG_DrawActiveFrame's order around the view: CG_UpdateKillCamEntityCache, CG_CalcViewValues, CG_LerpKillCamView.
        // CG_UpdateThirdPerson's killcam arm (recovered 004aa7f0) first: an entity killcam renders the followed player in
        // third person (the arms of the unported cameras are absent, so the state is otherwise TP_OFF).
        _ = CameraShake;
        var killcam = Killcam;
        var cgame = KillcamCgame?.Invoke();
        bool scriptCamActive = T6ClientScriptCamera.IsActive(cgame);
        float aspect = ViewAspect();
        if (killcam is not null && cgame is not null)
        {
            bool entityCamera = T6ClientKillcamCamera.Enabled(cgame);
            cg.RenderingThirdPerson = (entityCamera || scriptCamActive) ? 1 : 0;
            killcam.UpdateEntityCache(cgame);
            T6View.CalcViewValues(cg, nextSnapshotPmType ?? pm.Ps.PmType, viewDvars, aspect,
                entityCamera ? () => killcam.UpdateEntity(cgame, cg, viewDvars, aspect) : null, ApplyVisionSetToRefdef);
            killcam.LerpView(cgame, cg);
        }
        else
        {
            cg.RenderingThirdPerson = scriptCamActive ? 1 : 0;
            T6View.CalcViewValues(cg, nextSnapshotPmType ?? pm.Ps.PmType, viewDvars, aspect, null, ApplyVisionSetToRefdef);
        }
        // cg_view_mp.cpp:397-399: right after CG_CalcViewValues / CG_LerpKillCamView, scriptCam overrides the view.
        if (scriptCamActive)
        {
            Vector3 priorOrg = currentFrameView?.Location ?? cg.Vieworg;
            T6ClientScriptCamera.CalcView(cgame!.scriptCamera, cg, ScriptCameraEntityPose);
            if (!wasScriptCamActive || Vector3.DistanceSquared(priorOrg, cg.Vieworg) > 128f * 128f)
                teleported = true;
        }
        else if (wasScriptCamActive)
        {
            teleported = true;
        }
        wasScriptCamActive = scriptCamActive;
        previousFrameView = teleported ? FrameView() : currentFrameView ?? FrameView();
        teleported = false;
        currentFrameView = FrameView();
        TraceView("predict");
    }

    // The frame's camera: refdef.vieworg, refdefViewAngles and the vertical field of view 2 * atan(tanHalfFovY)
    // (the Ferrite renderer's convention; retail's fov_x is the 4:3 horizontal field of view).
    MinimalViewInfo FrameView() => new(cg.Vieworg,
        new EulerRotation(cg.RefdefViewAngles.X, cg.RefdefViewAngles.Y, cg.RefdefViewAngles.Z),
        (float)(2.0 * Math.Atan(cg.TanHalfFovY) * (180.0 / Math.PI)));

    // cgs.viewAspect: the live client's display width / height (0 without a client, which takes CG_CalcFov's 4:3 branch).
    // Read from the plugin's client, not Ferrite.Managed.Engine.Viewport: this runs in the actor's step and camera
    // callbacks, where the engine's services are not available (they throw outside GameInstance / viewport-client calls).
    float ViewAspect() => DisplayAspect?.Invoke() ?? T6.Content.T6ContentPlugin.ClientDisplayAspect;

    /// <summary>cgs.viewAspect of a client without the plugin's display (a headless host's virtual screen); null: the
    /// plugin's client display.</summary>
    internal Func<float>? DisplayAspect { get; set; }

    /// <summary>
    /// The engine's per-rendered-frame camera (Object::CalcCamera). A fixed-step host renders between its steps;
    /// the retail client instead predicts a new state for every rendered frame, which fixed-step input and movement
    /// cannot. The rendered frame blends the two newest calculated camera locations by the engine's step alpha,
    /// retaining the newest angles and FOV. It does not reinterpret an already interpolated PS or its clock.
    /// </summary>
    public void CalcCamera(in CameraFrame frame, ref MinimalViewInfo view)
    {
        if (previousFrameView is not { } from || currentFrameView is not { } to) return;
        double alpha = Math.Clamp(frame.InterpolationAlpha, 0.0, 1.0);
        float a = (float)alpha;
        view = to with { Location = from.Location + (to.Location - from.Location) * a };
        if (viewTrace)
            log($"view-frame a={alpha:F3} org=({view.Location.X:F3} {view.Location.Y:F3} {view.Location.Z:F3})");
    }

    void RefreshScopedDvars()
    {
        refreshScopedDvars?.Invoke(viewDvars);
    }

    void TraceView(string kind)
    {
        if (!viewTrace)
            return;
        T6PlayerState ps = cg.Predicted;
        MinimalViewInfo v = FrameView();
        log($"view-trace {kind} t={cg.Time} f={cg.FrameInterpolation:F3} org=({cg.Vieworg.X:F3} {cg.Vieworg.Y:F3} " +
            $"{cg.Vieworg.Z:F3}) ang=({cg.RefdefViewAngles.X:F3} {cg.RefdefViewAngles.Y:F3} " +
            $"{cg.RefdefViewAngles.Z:F3}) fovx={cg.FovX:F2} vfov={v.FieldOfView:F3} ps.z={ps.Origin.Z:F3} " +
            $"vh={ps.ViewHeightCurrent:F3} bob={ps.BobCycle} fbob={cg.FBobCycle:F4} xy={cg.Xyspeed:F2} " +
            $"land={cg.LandChange:F0}@{cg.LandTime} step={cg.StepViewChange:F3}@{cg.StepViewStart} " +
            $"pmf=0x{ps.PmFlags:x} vht={ps.ViewHeightTarget} ground={ps.GroundEntityNum:x}");
    }
}
