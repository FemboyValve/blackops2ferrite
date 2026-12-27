using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// The subsystem tail of CG_Respawn (recovered0046c930, paired client0045c3d0).
// Invoke Reset after direct prediction/stance/offhand stores, then Notify after
// the same admitted snapshot has populated cgame clientinfo and CSC entities.
internal static class T6ClientRespawnSubsystems
{
    internal static void Reset(T6ClientScriptWorld world, ReadOnlySpan<byte> snapshotImage)
    {
        world.RequireGameplayPhase();
        if (snapshotImage.Length != GL.playerState_s.Size)
            throw new InvalidDataException("Respawn subsystem requires the complete admitted playerState.");
        var engine = world.Engine;
        var cg = engine.cgArray ?? throw new InvalidOperationException("Respawn has no cgame owner.");
        if ((uint)cg.clientNum >= (uint)cg.clientEntities.Length)
            throw new InvalidDataException("Respawn local centity is outside the cgame player table.");
        var footstep = LuiCodEntityFootstepState.For(cg.clientEntities[cg.clientNum]);
        footstep.StepSound = 0; footstep.SurfaceOverride = 0;
        cg.holdBreathTime = -1; cg.holdBreathInTime = cg.holdBreathDelay = 0; cg.holdBreathFrac = 0;
        ResetFullscreen(world);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(snapshotImage[GL.playerState_s.otherFlags..]);
        bool thirdPerson = false;
        if ((flags & 10) != 0)
        {
            var state = engine.clientGameStates[0];
            int controller = state.localClientNum == 0 ? state.controllerIndex : -1;
            thirdPerson = engine.GamerProfile.GamerProfile_GetInt(65, controller) != 0;
            if (engine.GametypeSettings.Com_GametypeSettings_GetSettingUInt(8) != 0) thirdPerson = false;
        }
        cg.bThirdPerson = thirdPerson;
        bool predictedThirdPerson = snapshotImage[GL.playerState_s.bThirdPerson] != 0;
        var dvars = Dvars.Current;
        float defaultFov = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar(
            thirdPerson || predictedThirdPerson ? "cg_fov_default_thirdperson" : "cg_fov_default"));
        var fov = dvars.Dvar_FindVar("cg_fov");
        if (Dvars.Dvar_GetFloat(fov) != defaultFov)
            dvars.Dvar_SetFloatFromSource(fov, defaultFov, DvarSetSource.Internal);
    }

    internal static void ResetFullscreen(T6ClientScriptWorld world)
    {
        world.RequireGameplayPhase();
        var engine = world.Engine;
        var cg = engine.cgArray ?? throw new InvalidOperationException("Fullscreen reset has no cgame owner.");
        cg.healthOverlayPulseTime = cg.healthOverlayPulsePhase = 0;
        cg.healthOverlayHurt = false; cg.healthOverlayToAlpha = 0;
        cg.poisonFxAmount = cg.poisonFxTarget = 0;
        // visionSetLerpData[0].style = VISIONSETLERP_NONE (1) once the naked set reloads (cg_view_mp.cpp 1161).
        if (cg.visionNameNaked.Length != 0 && world.VisionSets.TryLoad(cg.visionNameNaked, cg.visionSetCurrent))
            cg.visionNakedLerpStyle = T6ClientVisionSets.StyleNone;
        // CG_ClearBurn (t6zm 00529e90, t6mp 005a3fd0): the burn record and CG_SetupFlameFX(0)'s fade start.
        cg.CG_ClearBurn(engine.primaryLocalClient);
        // The explicit stores follow SetupFlameFX(0); unrelated world effects
        // and cached vision records survive the fullscreen reset.
        cg.flameFxEnabled = cg.waterSheetingFxEnabled = false;
    }

    internal static void Notify(T6ClientScriptRuntime scripts, T6ClientScriptWorld world, ServerSnapshot source)
    {
        world.RequireGameplayPhase();
        world.RequireRespawnSnapshot(source);
        var cg = world.Engine.cgArray ?? throw new InvalidOperationException("Respawn notify has no cgame owner.");
        int team = cg.clientinfo[cg.clientNum].team;
        var instance = scripts.Instance;
        if (instance.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT || instance.gScrVarPub.levelId == 0)
            throw new InvalidOperationException("Respawn notification requires the active client script level.");
        if (cg.respawnTeam != team) Send("team_changed"u8);
        // team_changed waiters observe the prior team; respawn waiters see the
        // newly installed team, exactly as the source's store between notifies.
        cg.respawnTeam = team;
        Send("respawn"u8);
        void Send(ReadOnlySpan<byte> name)
        {
            GscVm.Scr_AddInt(instance, scripts.LocalClientNum);
            GscVm.CScr_NotifyLevel(instance, scripts.LocalClientNum, name);
        }
    }

    // CG's per-map allocation zeros these owners. The managed cgame may be
    // retained by the HUD during replacement, so retire only this owned slice.
    internal static void ClearLevel(LuiCodCgame cg)
    {
        cg.respawnTeam = 0;
        cg.holdBreathTime = 0; cg.holdBreathInTime = cg.holdBreathDelay = 0; cg.holdBreathFrac = 0;
        cg.bThirdPerson = false;
        cg.healthOverlayPulseTime = cg.healthOverlayPulsePhase = 0;
        cg.healthOverlayHurt = false; cg.healthOverlayToAlpha = cg.poisonFxAmount = cg.poisonFxTarget = 0;
        cg.poisoned = 0;
        cg.screenBurnStartTime = cg.screenBurnEndTime = cg.screenBurnLocalClient = 0;
        cg.flameFxEnabled = cg.waterSheetingFxEnabled = false;
        cg.flameFxDuration = cg.flameFxStartMSec = cg.flameFxCurrentTime = 0;
        cg.screenElectrifiedStartTime = cg.screenElectrifiedEndTime = cg.screenElectrifiedLocalClient = 0;
        cg.electrifiedFxEnabled = false;
        cg.electrifiedFxDuration = cg.electrifiedFxStartMSec = cg.electrifiedFxCurrentTime = 0;
        cg.electrifiedFxDistortionScaleX = cg.electrifiedFxDistortionScaleY = cg.electrifiedFxDistortionMagnitude = cg.electrifiedFxFrameRate = 0;
        cg.screenTransportedStartTime = cg.screenTransportedEndTime = cg.screenTransportedLocalClient = 0;
        cg.transportedFxEnabled = false;
        cg.transportedFxDuration = cg.transportedFxStartMSec = cg.transportedFxCurrentTime = 0;
        cg.transportedFxDistortionScaleX = cg.transportedFxDistortionScaleY = cg.transportedFxDistortionMagnitude = cg.transportedFxFrameRate = 0;
        cg.visionNameNaked = ""; Array.Clear(cg.visionSetCurrent); cg.visionNakedLerpStyle = 0;
        foreach (var entity in cg.clientEntities)
        {
            var footstep = LuiCodEntityFootstepState.For(entity);
            footstep.StepSound = 0; footstep.SurfaceOverride = 0;
        }
    }
}
