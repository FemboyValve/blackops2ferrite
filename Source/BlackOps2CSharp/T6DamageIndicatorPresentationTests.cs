using System.Buffers.Binary;
using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6DamageIndicatorPresentationTests
{
    static T6DamageIndicatorPresentation.Placement StandardPlacement() => new(
        ScaleVirtualToReal: new(2.0f, 1.5f),
        ScaleRealToVirtual: new(0.5f, 1.0f / 1.5f),
        ViewportSize: new(1280.0f, 720.0f),
        ViewportBase: Vector2.Zero,
        HudSplitscreenScale: 1.0f,
        CgHudSplitscreenScale: 1.0f);

    static bool Near(float a, float b, float eps = 1e-3f) => MathF.Abs(a - b) <= eps;

    [HudSuite("damage-indicator-client")]
    static void DirectionAnglesAndFade(T6HudRig rig)
    {
        var cg = new T6CgView
        {
            Time = 1500,
            RefdefAxis0 = new(1, 0, 0), // facing East (viewYaw = 0)
            Predicted = new T6PlayerState { VehicleStateEntity = 0x3ff },
        };
        // Slot 0: bullet traveling East (from behind), dt = 500ms / 2000ms -> fade = 1.5 -> clamped to 1.0
        cg.ViewDamage[0] = new T6ViewDamage { Time = 1000, Duration = 2000, Yaw = 0.0f };
        // Slot 1: bullet traveling West (from front), dt = 1500ms / 2000ms -> fade = 0.5
        cg.ViewDamage[1] = new T6ViewDamage { Time = 0, Duration = 2000, Yaw = 180.0f };
        // Slot 2: bullet traveling North (from right), dt = 1000ms / 2000ms -> fade = 1.0
        cg.ViewDamage[2] = new T6ViewDamage { Time = 500, Duration = 2000, Yaw = 90.0f };
        // Slot 3: expired (dt == duration) -> skipped
        cg.ViewDamage[3] = new T6ViewDamage { Time = -500, Duration = 2000, Yaw = 0.0f };
        // Slot 4: future/same-tick (dt == 0) -> skipped
        cg.ViewDamage[4] = new T6ViewDamage { Time = 1500, Duration = 2000, Yaw = 0.0f };

        var quads = new List<LuiCodNativeQuadPic>();
        T6DamageIndicatorPresentation.BuildDirectionIndicators(
            cg, hasNextSnap: true, reticleZoomActive: false, Vector2.Zero,
            StandardPlacement(), dualPlayActive: false, damageMaterial: 0x1234, quads);

        rig.Check(quads.Count == 3, $"expected 3 active damage indicators, got {quads.Count}");

        // Slot 0 (behind -> bottom of screen, +Y from center 360: inner 360+128*1.5=552, outer 360+192*1.5=648)
        var q0 = quads[0];
        rig.Check(Near(q0.V0.X, 640.0f + 128.0f) && Near(q0.V0.Y, 648.0f), $"slot0 v0={q0.V0}");
        rig.Check(Near(q0.V1.X, 640.0f - 128.0f) && Near(q0.V1.Y, 648.0f), $"slot0 v1={q0.V1}");
        rig.Check(Near(q0.V2.X, 640.0f - 128.0f) && Near(q0.V2.Y, 552.0f), $"slot0 v2={q0.V2}");
        rig.Check(Near(q0.V3.X, 640.0f + 128.0f) && Near(q0.V3.Y, 552.0f), $"slot0 v3={q0.V3}");
        rig.Check(Near(q0.Color.X, 1.0f) && Near(q0.Color.Y, 1.0f) && Near(q0.Color.Z, 1.0f) && Near(q0.Color.W, 1.0f),
            $"slot0 color={q0.Color}");
        rig.Check(q0.Material == 0x1234 && q0.UV == new Vector4(0, 0, 1, 1), "slot0 material/UV");

        // Slot 1 (front -> top of screen, -Y from center 360: inner 360-192=168, outer 360-288=72; RGB faded to 0.5, A=1)
        var q1 = quads[1];
        rig.Check(Near(q1.V0.Y, 72.0f) && Near(q1.V2.Y, 168.0f), $"slot1 top Y: v0={q1.V0}, v2={q1.V2}");
        rig.Check(Near(q1.Color.X, 0.5f) && Near(q1.Color.Y, 0.5f) && Near(q1.Color.Z, 0.5f) && Near(q1.Color.W, 1.0f),
            $"slot1 fade color={q1.Color}");

        // Slot 2 (right -> +X from center 640: angle = -90 deg, outer X = 640 + 192*2 = 1024, inner X = 640 + 128*2 = 896)
        var q2 = quads[2];
        rig.Check(Near(q2.V0.X, 1024.0f) && Near(q2.V2.X, 896.0f), $"slot2 right X: v0={q2.V0}, v2={q2.V2}");

        // DualPlay halves Y coordinates
        var dual = new List<LuiCodNativeQuadPic>();
        T6DamageIndicatorPresentation.BuildDirectionIndicators(
            cg, hasNextSnap: true, reticleZoomActive: false, Vector2.Zero,
            StandardPlacement(), dualPlayActive: true, damageMaterial: 0x1234, dual);
        rig.Check(dual.Count == 3 && Near(dual[0].V0.Y, 324.0f), $"dualPlay Y halved: {dual[0].V0.Y}");
    }

    [HudSuite("damage-indicator-client")]
    static void DirectionIndicatorGates(T6HudRig rig)
    {
        T6CgView BaseCg() => new()
        {
            Time = 1500,
            RefdefAxis0 = new(1, 0, 0),
            Predicted = new T6PlayerState { VehicleStateEntity = 0x3ff },
        };

        rig.Check(T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(BaseCg(), false, true),
            "baseline allows damage direction indicators");
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(BaseCg(), false, false),
            "no nextSnap suppresses indicators");
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(BaseCg(), true, true),
            "scoped reticle zoom suppresses indicators");

        var linked = BaseCg(); linked.Predicted.LinkFlags = 4;
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(linked, false, true),
            "linkFlags 4 suppresses indicators");

        var ef1 = BaseCg(); ef1.Predicted.EFlags2 = 0x10000000;
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(ef1, false, true),
            "eFlags2 0x10000000 suppresses indicators");

        var ef2 = BaseCg(); ef2.Predicted.EFlags2 = 0x10;
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(ef2, false, true),
            "eFlags2 0x10 suppresses indicators");

        var veh = BaseCg(); veh.Predicted.VehicleStateEntity = 42;
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(veh, false, true),
            "vehicle entity != 0x3ff suppresses indicators");

        var flashed = BaseCg();
        flashed.ShellShockStart = 1000;
        flashed.ShellShockDuration = 1000;
        flashed.ShellShockParameters = new byte[0x20];
        BinaryPrimitives.WriteInt32LittleEndian(flashed.ShellShockParameters.AsSpan(0x10), 1); // SHELLSHOCK_VIEWTYPE_FLASHED
        rig.Check(!T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(flashed, false, true),
            "flashbanged suppresses indicators");

        // Blurred shellshock (type 0) does NOT suppress indicators
        BinaryPrimitives.WriteInt32LittleEndian(flashed.ShellShockParameters.AsSpan(0x10), 0);
        rig.Check(T6DamageIndicatorPresentation.ShouldDrawDirectionIndicators(flashed, false, true),
            "blurred shellshock does not suppress indicators");
    }

    [HudSuite("damage-indicator-client")]
    static void FlashDamageOverlay(T6HudRig rig)
    {
        var cg = new T6CgView
        {
            Time = 1250,
            VDmgTime = 1500, // 250ms remaining -> 250 * 0.002 = 0.5
            VDmgFlash = 4.0f, // 0.5 * 4 = 2.0 -> alpha = 2.0 * 0.2 * 0.7 = 0.28
            VDmgPitch = -12.0f, // 0.5 * 12 = 6.0 -> clamped to 5.0 -> alpha = 5.0 * 0.2 * 0.7 = 0.70
        };

        var isolated = T6DamageIndicatorPresentation.BuildFlashDamage(cg, true, true, 1280, 720, 0x5678);
        rig.Check(isolated is { } qIso &&
            Near(qIso.V0.X, -10.0f) && Near(qIso.V0.Y, -10.0f) &&
            Near(qIso.V2.X, 1280.0f) && Near(qIso.V2.Y, 720.0f) &&
            qIso.UV == Vector4.Zero && qIso.Material == 0x5678 &&
            Near(qIso.Color.X, 0.2f) && qIso.Color.Y == 0.0f && qIso.Color.Z == 0.0f &&
            Near(qIso.Color.W, 0.28f),
            $"isolated flash damage quad={isolated}");

        var legacy = T6DamageIndicatorPresentation.BuildFlashDamage(cg, true, false, 1280, 720, 0x5678);
        rig.Check(legacy is { } qLeg && Near(qLeg.Color.W, 0.7f), $"clamped pitch flash alpha={legacy?.Color.W}");

        cg.Time = 1500;
        rig.Check(T6DamageIndicatorPresentation.BuildFlashDamage(cg, true, true, 1280, 720, 0x5678) is null,
            "expired v_dmg_time draws no flash");
    }
}
