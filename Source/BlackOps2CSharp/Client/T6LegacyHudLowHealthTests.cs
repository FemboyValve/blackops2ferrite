using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Lui;
using T6.Content.LuiCod;

namespace T6.Game;

// Owner draw 112 of the legacy HUD menus: the low-health overlay (server CG_DrawPlayerLowHealthOverlay 0045cfd0,
// CG_PulseLowHealthOverlay t6mp 007acea0) and the HUD dvar registrar (t6mp 005b95a0).
internal static class T6LegacyHudLowHealthTests
{
    [HudSuite("legacy-hud-lowhealth")]
    static void LowHealth(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        try
        {
            var dvars = Dvars.Current;
            dvars.CG_RegisterHudDvars_desc();
            float F(string name) => Dvars.Dvar_GetFloat(dvars.Dvar_FindVar(name));
            int I(string name) => Dvars.Dvar_GetInt(dvars.Dvar_FindVar(name));
            rig.Check(F("hud_healthOverlay_pulseStart") == 0.66f && F("hud_healthOverlay_pulseStop") == 0.9f &&
                I("hud_healthOverlay_regenPauseTime") == 8000 && I("hud_healthOverlay_phaseOne_pulseDuration") == 150 &&
                I("hud_healthOverlay_phaseTwo_pulseDuration") == 320 && I("hud_healthOverlay_phaseThree_pulseDuration") == 400 &&
                I("hud_healthOverlay_phaseEnd_pulseDuration") == 700 && F("hud_healthOverlay_phaseEnd_toAlpha") == 0.0f &&
                F("hud_fade_stance") == 1.7f && F("hud_health_startpulse_critical") == 0.33f,
                "005b95a0 registers the HUD dvars with the retail defaults");

            var cg = engine.cgArray = new LuiCodCgame { time = 10000 };
            cg.nextSnap = new LuiCodSnapshot();
            byte[] ps = cg.nextSnap.ps.image = new byte[GL.playerState_s.Size];
            rig.Check(GL.playerState_s.stats == 0x238, "ps.stats is at +0x238");
            void Health(int health, int max = 100)
            {
                BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.stats), health);
                BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.stats + 8), max);
            }
            var rect = new LuiCodHudDraw.Rect(0, 0, 640, 480, 4, 4);
            uint material = engine.Assets!.RegisterMaterial("overlay_low_health_splat").Header;
            int Draw()
            {
                sink.Clear();
                draw.CG_DrawPlayerLowHealthOverlay(0, rect, material, Vector4.One);
                return sink.Count(LuiRenderCommandKind.DrawUIQuads);
            }

            Health(100);
            rig.Check(Draw() == 0 && !cg.healthOverlayHurt, "at full health nothing is drawn");
            Health(0);
            rig.Check(Draw() == 0 && cg.healthOverlayOldHealth == 1.0f, "a dead player (health 0) resets the overlay");

            // A hit to 30 %: the first pulse starts (phase one: up to alpha 1 in 150 ms).
            Health(100); Draw();
            cg.time = 10100; Health(30);
            int first = Draw();
            rig.Check(cg.healthOverlayHurt && cg.healthOverlayLastHitTime == 10100 && cg.healthOverlayPulsePhase == 1 &&
                cg.healthOverlayPulseDuration == 150 && cg.healthOverlayToAlpha == 1.0f && cg.healthOverlayFromAlpha == 0.0f && first == 0,
                "below pulseStart the overlay turns hurt and phase one starts (alpha 0 at its first instant: not drawn)");
            cg.time = 10175;
            rig.Check(Draw() == 1, "half way up phase one the overlay is drawn");
            cg.time = 10250;
            Draw();
            rig.Check(cg.healthOverlayPulsePhase == 2 && cg.healthOverlayPulseDuration == 320 && cg.healthOverlayFromAlpha == 1.0f,
                "after 150 ms phase two holds (320 ms)");
            cg.time = 10570;
            Draw();
            rig.Check(cg.healthOverlayPulsePhase == 0 && cg.healthOverlayPulseDuration == 400 && cg.healthOverlayPulseIndex == 0,
                "then phase three (400 ms) and back to phase one; the pulse index holds while the regeneration pause runs");

            // Health back above pulseStop: the overlay fades out from where it is over 700 ms.
            cg.time = 10970; Health(95);
            Draw();
            rig.Check(!cg.healthOverlayHurt && cg.healthOverlayPulseDuration == 700 && cg.healthOverlayToAlpha == 0.0f,
                "above pulseStop a hurt overlay starts the end fade");
            cg.time = 10970 + 700;
            rig.Check(Draw() == 0, "at the end of the fade nothing is drawn");

            // The gates.
            cg.time = 20000; Health(100); Draw();
            cg.time = 20100; Health(20); Draw();
            cg.time = 20175;
            rig.Check(Draw() == 1, "hurt again: drawn");
            cg.inKillCam = 1; cg.killCamEntityType = 4;
            rig.Check(Draw() == 0, "not drawn in an entity killcam");
            cg.inKillCam = 0; cg.killCamEntityType = 0;
            cg.nextSnap.ps.eFlags2 = 0x10000000;
            rig.Check(Draw() == 0, "not drawn in a vehicle seat (eFlags2 0x10000000)");
            cg.nextSnap.ps.eFlags2 = 0;
            cg.nextSnap.ps.pm_type = 10;
            rig.Check(Draw() == 0 && !cg.healthOverlayHurt, "pm_type 10 (dead) resets the overlay whatever the stats say");
        }
        finally { engine.cgArray = savedCg; }
    }
}
