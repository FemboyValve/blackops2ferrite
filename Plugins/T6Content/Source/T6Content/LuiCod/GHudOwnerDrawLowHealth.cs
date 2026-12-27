using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// Owner draw 112 of the legacy HUD menus (menu "low health", item "healthoverlay"): the red low-health overlay.
// CG_OwnerDraw's case 0x70.
//
//   server 0045cfd0  CG_DrawPlayerLowHealthOverlay
//   t6mp   007acea0  CG_PulseLowHealthOverlay   (server 0045cc00)
//   t6mp   007ace40  CG_FadeLowHealthOverlay    (server 0045cba0)
//   server 0045cf50  CG_ResetLowHealthOverlay
//   t6mp   005b95a0  the HUD dvar registrar CG_Init calls (00506e61): hud_enable, hud_fade_stance, hud_health_* and
//                    hud_healthOverlay_*; it is not part of the boot catalog (DvarCatalog.g.cs).
// ============================================================================
internal sealed partial class LuiCodCgame
{
    /// <summary>cg.healthOverlayFromAlpha (+0x6963c), ToAlpha (+0x69640), PulseTime (+0x69644), PulseDuration (+0x69648),
    /// PulsePhase (+0x6964c), Hurt (+0x69650), LastHitTime (+0x69654), OldHealth (+0x69658), PulseIndex (+0x6965c). ToAlpha,
    /// PulseTime, PulsePhase and Hurt are declared with the respawn state (LuiCodCgame.Respawn.cs).</summary>
    public float healthOverlayFromAlpha, healthOverlayOldHealth;
    public int healthOverlayPulseDuration, healthOverlayLastHitTime, healthOverlayPulseIndex;
}

internal sealed partial class LuiCodHudDraw
{
    float HudFloat(ReadOnlySpan<byte> name) => Dvars.Dvar_GetFloat(Dv(name) ??
        throw new HksTrapException(0x005b95a0, $"{System.Text.Encoding.Latin1.GetString(name)} is not registered (the HUD dvar registrar has not run)"));
    int HudInt(ReadOnlySpan<byte> name) => Dvars.Dvar_GetInt(Dv(name) ??
        throw new HksTrapException(0x005b95a0, $"{System.Text.Encoding.Latin1.GetString(name)} is not registered (the HUD dvar registrar has not run)"));

    // ===== t6mp 007ace40: CG_FadeLowHealthOverlay =====
    static float CG_FadeLowHealthOverlay(LuiCodCgame cg)
    {
        int elapsed = cg.time - cg.healthOverlayPulseTime;
        if (elapsed < 0)
            elapsed = 0;
        if (0 < cg.healthOverlayPulseDuration && elapsed < cg.healthOverlayPulseDuration)
            return (float)elapsed / (float)cg.healthOverlayPulseDuration * (cg.healthOverlayToAlpha - cg.healthOverlayFromAlpha) +
                cg.healthOverlayFromAlpha;
        return cg.healthOverlayToAlpha;
    }

    // ===== server 0045cf50: CG_ResetLowHealthOverlay =====
    void CG_ResetLowHealthOverlay(LuiCodCgame cg)
    {
        cg.healthOverlayHurt = false;
        cg.healthOverlayToAlpha = HudFloat("hud_healthOverlay_phaseEnd_toAlpha"u8);
        cg.healthOverlayPulseDuration = 0;
        cg.healthOverlayPulsePhase = 0;
        cg.healthOverlayPulseIndex = 0;
        cg.healthOverlayOldHealth = 1.0f;
    }

    // ===== t6mp 007acea0: CG_PulseLowHealthOverlay(cg, healthRatio) =====
    // Below hud_healthOverlay_pulseStart the overlay beats in three phases (up, hold, down) per pulse, four pulses with
    // the peak alphas 1, 1, 1, 0.3; the pulse index advances once the regeneration pause after the last hit has
    // nearly passed. Above hud_healthOverlay_pulseStop a hurt overlay fades out.
    internal void CG_PulseLowHealthOverlay(LuiCodCgame cg, float healthRatio)
    {
        ReadOnlySpan<float> peaks = [1.0f, 1.0f, 1.0f, 0.3f];
        float pulseStart = HudFloat("hud_healthOverlay_pulseStart"u8);
        if (healthRatio < cg.healthOverlayOldHealth && healthRatio < pulseStart)
        {
            cg.healthOverlayLastHitTime = cg.time;
            cg.healthOverlayPulseIndex = 0;
        }
        cg.healthOverlayOldHealth = healthRatio;
        if (cg.time < cg.healthOverlayPulseTime + cg.healthOverlayPulseDuration)
            return;
        if (healthRatio < pulseStart || cg.healthOverlayHurt)
        {
            cg.healthOverlayHurt = true;
            cg.healthOverlayFromAlpha = cg.healthOverlayToAlpha;
            cg.healthOverlayPulseTime = cg.time;
            if ((uint)cg.healthOverlayPulseIndex < 4)
            {
                float peak = peaks[cg.healthOverlayPulseIndex];
                switch (cg.healthOverlayPulsePhase)
                {
                    case 0:
                        cg.healthOverlayToAlpha = Clamp01(peak);
                        cg.healthOverlayPulseDuration = HudInt("hud_healthOverlay_phaseOne_pulseDuration"u8);
                        cg.healthOverlayPulsePhase += 1;
                        break;
                    case 1:
                        cg.healthOverlayToAlpha = Clamp01(HudFloat("hud_healthOverlay_phaseTwo_toAlphaMultiplier"u8) * peak);
                        cg.healthOverlayPulseDuration = HudInt("hud_healthOverlay_phaseTwo_pulseDuration"u8);
                        cg.healthOverlayPulsePhase += 1;
                        break;
                    case 2:
                    {
                        cg.healthOverlayToAlpha = Clamp01(HudFloat("hud_healthOverlay_phaseThree_toAlphaMultiplier"u8) * peak);
                        int three = HudInt("hud_healthOverlay_phaseThree_pulseDuration"u8);
                        cg.healthOverlayPulseDuration = three;
                        cg.healthOverlayPulsePhase = 0;
                        int cycle = three + HudInt("hud_healthOverlay_phaseTwo_pulseDuration"u8) +
                            HudInt("hud_healthOverlay_phaseOne_pulseDuration"u8);
                        if (HudInt("hud_healthOverlay_regenPauseTime"u8) + (cg.healthOverlayLastHitTime - cycle * 3) <= cg.time)
                            cg.healthOverlayPulseIndex += 1;
                        break;
                    }
                }
            }
        }
        if (HudFloat("hud_healthOverlay_pulseStop"u8) < healthRatio && cg.healthOverlayHurt)
        {
            float alpha = CG_FadeLowHealthOverlay(cg);
            cg.healthOverlayPulseTime = cg.time;
            cg.healthOverlayFromAlpha = alpha;
            cg.healthOverlayHurt = false;
            cg.healthOverlayToAlpha = HudFloat("hud_healthOverlay_phaseEnd_toAlpha"u8);
            cg.healthOverlayPulseDuration = HudInt("hud_healthOverlay_phaseEnd_pulseDuration"u8);
            cg.healthOverlayPulsePhase = 0;
        }
    }

    // ===== server 0045cfd0: CG_DrawPlayerLowHealthOverlay(lcn, rect, material, color) =====
    // The ratio of ps.stats[0] (health) to stats[2] (maximum health) of the next snapshot, 0 for a dead player
    // (pm_type 10). Not drawn in an entity killcam, in zombies, in a vehicle seat (eFlags2 0x10000000) or with
    // eFlags2 0x10.
    internal void CG_DrawPlayerLowHealthOverlay(int localClientNum, Rect rect, uint material, Vector4 color)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x0045cfd0, "CG_DrawPlayerLowHealthOverlay: cgArray is NULL");
        var ps = cg.nextSnap!.ps;
        byte[] image = ps.image ?? throw new HksTrapException(0x0045cfd0, "CG_DrawPlayerLowHealthOverlay: the snapshot player state has no image");
        int health = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x238));          // ps.stats[0]
        int maxHealth = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x240));       // ps.stats[2]
        float ratio = 0.0f;
        if (health != 0 && maxHealth != 0 && ps.pm_type != 10)
        {
            float value = (float)health / (float)maxHealth;
            if (-value < 0.0f)
                ratio = value - 1.0f < 0.0f ? value : 1.0f;
        }
        if (ratio == 0.0f)
        {
            CG_ResetLowHealthOverlay(cg);
            return;
        }
        CG_PulseLowHealthOverlay(cg, ratio);
        color.W = CG_FadeLowHealthOverlay(cg);
        if (color.W == 0.0f)
            return;
        if (cg.inKillCam != 0 && cg.killCamEntityType != 0)                 // CG_KillCamEntityEnabled
            return;
        if ((engine_.sessionModeState & 0x10) != 0)
            return;
        if (engine_.demoPlaying)
            throw new HksTrapException(0x0045cfd0, "CG_DrawPlayerLowHealthOverlay: the demo camera tests are not transcribed");
        if ((ps.eFlags2 & 0x10000000) != 0 || (ps.eFlags2 & 0x10) != 0)
            return;
        // CL_DrawStretchPicInternal (server 004cffa0): the rectangle through ScrPlace_ApplyRect, the whole texture.
        float x = rect.X, y = rect.Y, w = rect.W, h = rect.H;
        LegacyUiDisplayContext.ScrPlace_ApplyRect(ScrPlace_GetView(localClientNum), ref x, ref y, ref w, ref h, rect.HorzAlign, rect.VertAlign);
        R_AddCmdDrawStretchPic(x, y, w, h, 0.0f, 0.0f, 1.0f, 1.0f, color, material);
    }
}
