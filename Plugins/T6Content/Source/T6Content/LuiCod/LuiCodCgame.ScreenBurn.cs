namespace T6.Content.LuiCod;

// The screen burn (s_screenBurn, t6zm 01071f10: startTime, endTime, localClientNum per local client) and the refdef's
// flame effect (cg->refdef.flameFx, cg +0x4db80..+0x4dba8: distortionScale +0x4db80/+0x4db84, distortionMagnitude
// +0x4db8c, frameRate +0x4db90, startMSec +0x4db9c, currentTime +0x4dba0, duration +0x4dba4, enabled +0x4dba8).
// Writers: the server command 'W' (t6zm 007cfad0), the client script setburn (t6zm 007cdbe0), the burn expiry of
// CG_Draw2DInternal (t6zm 007987a0) and CG_ResetFullscreenFX (t6zm 006822f0, t6mp 004c5db0). The renderer reads the
// refdef's flame effect in RB_AdditionalPostFX; the port has no post-frame pass for it yet (Docs/T6ClientPostEffects.md).
internal sealed partial class LuiCodCgame
{
    internal float flameFxDistortionScaleX, flameFxDistortionScaleY;   // +0x4db80, +0x4db84
    internal float flameFxDistortionMagnitude;                          // +0x4db8c
    internal float flameFxFrameRate;                                    // +0x4db90

    // s_screenElectrified[lcn] (ScreenBurn) and cg->refdef.electrifiedFx (GfxCompositeFx, refdef +3600).
    // Writers: server command 'Y' (007d108a), client script setelectrified (00491f00 / canonical 007ce510),
    // the electrified expiry of CG_Draw2DInternal (0042b40e+), and CG_UpdateElectrifiedFX (004ac230).
    internal int screenElectrifiedStartTime, screenElectrifiedEndTime, screenElectrifiedLocalClient;
    internal bool electrifiedFxEnabled;
    internal int electrifiedFxDuration, electrifiedFxStartMSec, electrifiedFxCurrentTime;
    internal float electrifiedFxDistortionScaleX, electrifiedFxDistortionScaleY;
    internal float electrifiedFxDistortionMagnitude;
    internal float electrifiedFxFrameRate;

    // cg->refdef.transportedFx (GfxCompositeFx, refdef +3644; identical layout to flameFx / electrifiedFx).
    internal int screenTransportedStartTime, screenTransportedEndTime, screenTransportedLocalClient;
    internal bool transportedFxEnabled;
    internal int transportedFxDuration, transportedFxStartMSec, transportedFxCurrentTime;
    internal float transportedFxDistortionScaleX, transportedFxDistortionScaleY;
    internal float transportedFxDistortionMagnitude;
    internal float transportedFxFrameRate;

    // cg_t::poisoned (written by CScr_StartPoisoning 00485ec0 / CScr_StopPoisoning 00485ed0; read by
    // CScr_IsPoisoned 00485ee0 and CG_UpdatePoisonFX 004abbd0). poisonFxAmount / poisonFxTarget live in
    // LuiCodCgame.Respawn.cs.
    internal int poisoned;

    // ===== t6zm 006f8550: CG_SetupFlameFX(localClientNum, enable) (t6mp 00448950) =====
    // enable: enabled = 1, duration = 0, distortionMagnitude = Dvar_GetFloat(r_flameFX_magnitude) (0x342ada0),
    // distortionScale = Dvar_GetVec2(r_flameFX_distortionScaleFactor) (0x342ad10), frameRate =
    // (float)Dvar_GetInt(r_flameFX_FPS) (0x342b0f0). Disable: only while no fade runs (duration == 0), the fade starts:
    // startMSec = currentTime = cg.time, duration = _ftol2(Dvar_GetFloat(r_flameFX_fadeDuration) (0x342ad08) * 1000.0f)
    // (x87 fld / fmul dword 0c08c8c, then the truncation). enabled stays: CG_UpdateFlameFX clears it once the fade ends.
    internal void CG_SetupFlameFX(bool enable)
    {
        var dvars = Dvars.Current;
        if (enable)
        {
            flameFxEnabled = true;
            flameFxDuration = 0;
            flameFxDistortionMagnitude = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_flameFX_magnitude"u8));
            (flameFxDistortionScaleX, flameFxDistortionScaleY) = Dvars.Dvar_GetVec2(dvars.Dvar_FindVar("r_flameFX_distortionScaleFactor"u8));
            flameFxFrameRate = Dvars.Dvar_GetInt(dvars.Dvar_FindVar("r_flameFX_FPS"u8));
            return;
        }
        if (flameFxDuration != 0)
            return;
        flameFxStartMSec = flameFxCurrentTime = time;
        // The x87 product of the float dvar and 1000.0f (53-bit precision control), truncated by _ftol2.
        flameFxDuration = (int)((double)Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_flameFX_fadeDuration"u8)) * 1000.0);
    }

    // ===== t6zm 0048bba0: CG_SetBurn(localClientNum, milliseconds) =====
    // s_screenBurn[lcn] = { cg.time, cg.time + milliseconds, lcn }, then a tail jump to CG_SetupFlameFX(lcn, 1).
    internal void CG_SetBurn(int localClientNum, int milliseconds)
    {
        screenBurnStartTime = time;
        screenBurnEndTime = time + milliseconds;
        screenBurnLocalClient = localClientNum;
        CG_SetupFlameFX(true);
    }

    // ===== t6zm 00529e90: CG_ClearBurn(localClientNum) (t6mp 005a3fd0) =====
    // s_screenBurn[lcn]: startTime = endTime = 0, localClientNum = the primary local client (00533390 reads
    // 00d48a40); then CG_SetupFlameFX(lcn, 0): the flame effect fades out.
    internal void CG_ClearBurn(int primaryLocalClient)
    {
        screenBurnStartTime = screenBurnEndTime = 0;
        screenBurnLocalClient = primaryLocalClient;
        CG_SetupFlameFX(false);
    }

    // ===== t6zm 007987a0: the burn expiry of CG_Draw2DInternal (inlined, edi = lcn; called at 00799d2b after
    // CG_ScreenBlur, inside the CG_ShouldDrawIndicators block) =====
    // A burn whose endTime is set and already before cg.time is cleared as CG_ClearBurn does.
    internal void CG_ExpireBurn(int primaryLocalClient)
    {
        if (screenBurnEndTime != 0 && screenBurnEndTime < time)
            CG_ClearBurn(primaryLocalClient);
    }

    // ===== t6zm 007d76a0: CG_UpdateFlameFX(cg) (esi = cg; called by CG_DrawActiveFrame at 00542501) =====
    // A playing demo in either of its two free-camera states (0042f9e0 / 0064f470: the demo's view state 1 / 2) turns
    // the effect off. Else, while it is enabled and a fade runs (duration > 0): currentTime = cg.time, and the effect
    // is off once cg.time - startMSec exceeds the duration.
    internal void CG_UpdateFlameFX(bool demoFreeCamera)
    {
        if (demoFreeCamera)
        {
            flameFxEnabled = false;
            return;
        }
        if (!flameFxEnabled || flameFxDuration <= 0)
            return;
        flameFxCurrentTime = time;
        if (time - flameFxStartMSec > flameFxDuration)
            flameFxEnabled = false;
    }

    // ===== reference 004ac2b0: CG_SetupElectrifiedFX(enable) =====
    // Uses the same r_flameFX_* dvars as CG_SetupFlameFX (retail cg_view_mp.cpp:1240).
    internal void CG_SetupElectrifiedFX(bool enable)
    {
        var dvars = Dvars.Current;
        if (enable)
        {
            electrifiedFxEnabled = true;
            electrifiedFxDuration = 0;
            electrifiedFxDistortionMagnitude = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_flameFX_magnitude"u8));
            (electrifiedFxDistortionScaleX, electrifiedFxDistortionScaleY) = Dvars.Dvar_GetVec2(dvars.Dvar_FindVar("r_flameFX_distortionScaleFactor"u8));
            electrifiedFxFrameRate = Dvars.Dvar_GetInt(dvars.Dvar_FindVar("r_flameFX_FPS"u8));
            return;
        }
        if (electrifiedFxDuration != 0)
            return;
        electrifiedFxStartMSec = electrifiedFxCurrentTime = time;
        electrifiedFxDuration = (int)((double)Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_flameFX_fadeDuration"u8)) * 1000.0);
    }

    // ===== reference 00491f00 / CG_ElectrifiedServerCommand: CG_SetElectrified(localClientNum, milliseconds) =====
    internal void CG_SetElectrified(int localClientNum, int milliseconds)
    {
        screenElectrifiedStartTime = time;
        screenElectrifiedEndTime = time + milliseconds;
        screenElectrifiedLocalClient = localClientNum;
        CG_SetupElectrifiedFX(true);
    }

    // ===== reference 0042a250: CG_ClearElectrified(localClientNum) =====
    internal void CG_ClearElectrified(int primaryLocalClient)
    {
        screenElectrifiedStartTime = screenElectrifiedEndTime = 0;
        screenElectrifiedLocalClient = primaryLocalClient;
        CG_SetupElectrifiedFX(false);
    }

    // ===== reference 0042b280 (CG_Draw2DInternal): electrified expiry right after CG_ExpireBurn =====
    internal void CG_ExpireElectrified(int primaryLocalClient)
    {
        if (screenElectrifiedEndTime != 0 && screenElectrifiedEndTime < time)
            CG_ClearElectrified(primaryLocalClient);
    }

    // ===== reference 004ac230: CG_UpdateElectrifiedFX(cg) =====
    internal void CG_UpdateElectrifiedFX(bool demoFreeCamera)
    {
        if (demoFreeCamera)
        {
            electrifiedFxEnabled = false;
            return;
        }
        if (!electrifiedFxEnabled || electrifiedFxDuration <= 0)
            return;
        electrifiedFxCurrentTime = time;
        if (time - electrifiedFxStartMSec > electrifiedFxDuration)
            electrifiedFxEnabled = false;
    }

    // ===== transportedFx (GfxCompositeFx, refdef +3644): mirrors CG_SetupElectrifiedFX / CG_UpdateElectrifiedFX =====
    internal void CG_SetupTransportedFX(bool enable)
    {
        var dvars = Dvars.Current;
        if (enable)
        {
            transportedFxEnabled = true;
            transportedFxDuration = 0;
            transportedFxDistortionMagnitude = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_flameFX_magnitude"u8));
            (transportedFxDistortionScaleX, transportedFxDistortionScaleY) = Dvars.Dvar_GetVec2(dvars.Dvar_FindVar("r_flameFX_distortionScaleFactor"u8));
            transportedFxFrameRate = Dvars.Dvar_GetInt(dvars.Dvar_FindVar("r_flameFX_FPS"u8));
            return;
        }
        if (transportedFxDuration != 0)
            return;
        transportedFxStartMSec = transportedFxCurrentTime = time;
        transportedFxDuration = (int)((double)Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_flameFX_fadeDuration"u8)) * 1000.0);
    }

    internal void CG_SetTransported(int localClientNum, int milliseconds)
    {
        screenTransportedStartTime = time;
        screenTransportedEndTime = time + milliseconds;
        screenTransportedLocalClient = localClientNum;
        CG_SetupTransportedFX(true);
    }

    internal void CG_ClearTransported(int primaryLocalClient)
    {
        screenTransportedStartTime = screenTransportedEndTime = 0;
        screenTransportedLocalClient = primaryLocalClient;
        CG_SetupTransportedFX(false);
    }

    internal void CG_ExpireTransported(int primaryLocalClient)
    {
        if (screenTransportedEndTime != 0 && screenTransportedEndTime < time)
            CG_ClearTransported(primaryLocalClient);
    }

    internal void CG_UpdateTransportedFX(bool demoFreeCamera)
    {
        if (demoFreeCamera)
        {
            transportedFxEnabled = false;
            return;
        }
        if (!transportedFxEnabled || transportedFxDuration <= 0)
            return;
        transportedFxCurrentTime = time;
        if (time - transportedFxStartMSec > transportedFxDuration)
            transportedFxEnabled = false;
    }

    // ===== reference 004abbd0: CG_UpdatePoisonFX(cg) =====
    // Target is 1.0f when predictedPlayerState.poisoned != 0 or cg.poisoned != 0, unless the player has the gas-mask
    // perk (ps.perks byte 6 bit 0), the viewmodel weapon has perk 0x30, or a killcam entity is active.
    // ps.eFlags2 & 0x10000000, ps.linkFlags & 4, or a demo free camera immediately zeroes both target and curAmount.
    // Otherwise curAmount ramps toward curAmountTarget at (frametime * 0.001f * (2/3)) per frame.
    internal void CG_UpdatePoisonFX(
        int frametime,
        int psPoisoned,
        bool perkGasMask = false,
        bool weaponHasGasMaskPerk = false,
        uint psEFlags2 = 0,
        uint psLinkFlags = 0,
        bool demoFreeCamera = false)
    {
        if ((psPoisoned == 0 && poisoned == 0) || perkGasMask || weaponHasGasMaskPerk ||
            (inKillCam != 0 && killCamEntityType != 0))
        {
            poisonFxTarget = 0.0f;
        }
        else
        {
            poisonFxTarget = 1.0f;
        }

        if ((psEFlags2 & 0x10000000u) != 0 || (psLinkFlags & 4u) != 0 || demoFreeCamera)
        {
            poisonFxTarget = 0.0f;
            poisonFxAmount = 0.0f;
        }

        float target = poisonFxTarget;
        float current = poisonFxAmount;
        if (current != target)
        {
            // Retail 004abcb3: (float)frametime * delta_min (0.001f) * __real_3f2aaaab (2/3).
            float step = frametime * 0.001f * BitConverter.Int32BitsToSingle(0x3f2aaaab);
            if (target <= current)
            {
                current -= step;
                if (current <= target)
                    current = target;
            }
            else
            {
                current += step;
                if (current >= target)
                    current = target;
            }
            poisonFxAmount = current;
        }
    }
}
