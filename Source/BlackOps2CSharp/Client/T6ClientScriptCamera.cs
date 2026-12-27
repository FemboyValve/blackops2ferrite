using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Scripted / Game Over camera (CG_ScrCamCalcView, cg_camera.cpp:2280-2336;
// called from CG_DrawActiveFrame in cg_view_mp.cpp:397-399 right after
// CG_CalcViewValues / CG_LerpKillCamView whenever (cg.cameraData.scriptCam.flags & 1) != 0).
//
// Server commands ('X', GHudServerCommands.cs CG_ScrCamera) write cg.scriptCamera:
//   bit 0 (0x01): active (cameraactivate)
//   bit 1 (0x02): fixed origin + angles (camerasetposition(vec [, angles]))
//   bit 2 (0x04): entity origin (camerasetposition(ent))
//   bit 3 (0x08): fixed lookat vector (camerasetlookat(vec))
//   bit 4 (0x10): entity lookat (camerasetlookat(ent))
//   bit 5 (0x20): lookat cleared — use originCent's pose.angles (camerasetlookat())
// ============================================================================
internal static class T6ClientScriptCamera
{
    internal const int FlagActive = 1;
    internal const int FlagOriginEntity = 4;
    internal const int FlagLookAtVector = 8;
    internal const int FlagLookAtEntity = 0x10;
    internal const int FlagLookAtClear = 0x20;

    internal static bool IsActive(LuiCodCgame? cgame) => cgame is not null && (cgame.scriptCamera.flags & FlagActive) != 0;

    // ===== CG_ScrCamCalcView (cg_camera.cpp:2280-2336) =====
    internal static void CalcView(in LuiCodScriptCamera cam, T6CgView cg, Func<int, (Vector3 Origin, Vector3 Angles)>? entityPose)
    {
        static (Vector3 Origin, Vector3 Angles) Pose(Func<int, (Vector3 Origin, Vector3 Angles)>? lookup, int entity) =>
            lookup is not null ? lookup(entity) : (Vector3.Zero, Vector3.Zero);

        static void SetAngles(T6CgView view, Vector3 angles)
        {
            view.RefdefViewAngles = angles;
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
            view.RefdefAxis0 = new(axis[0], axis[1], axis[2]);
            view.RefdefAxis1 = new(axis[3], axis[4], axis[5]);
            view.RefdefAxis2 = new(axis[6], axis[7], axis[8]);
        }

        static Vector3 VecToAngles(Vector3 delta) => T6Angles.VecToAngles(delta);

        if ((cam.flags & FlagOriginEntity) == 0)
        {
            cg.Vieworg = new(cam.originX, cam.originY, cam.originZ);
            SetAngles(cg, new(cam.anglesX, cam.anglesY, cam.anglesZ));
        }
        else
        {
            cg.Vieworg = Pose(entityPose, cam.originCent).Origin;
        }

        int flags = cam.flags;
        if ((flags & FlagLookAtEntity) != 0)
        {
            Vector3 target = Pose(entityPose, cam.lookAtCent).Origin;
            SetAngles(cg, VecToAngles(target - cg.Vieworg));
            return;
        }
        if ((flags & FlagLookAtVector) != 0)
        {
            Vector3 target = new(cam.lookatX, cam.lookatY, cam.lookatZ);
            SetAngles(cg, VecToAngles(target - cg.Vieworg));
            return;
        }
        if ((flags & FlagLookAtClear) != 0)
        {
            SetAngles(cg, Pose(entityPose, cam.originCent).Angles);
        }
    }

    [HudSuite("client-script-camera")]
    static void Tests(T6HudRig rig)
    {
        var cg = new T6CgView();
        var poses = new Dictionary<int, (Vector3 Origin, Vector3 Angles)>
        {
            [40] = (new(100f, 200f, 300f), new(12f, 45f, 0f)),
            [41] = (new(100f, 300f, 300f), new(0f, 0f, 0f)),
        };
        (Vector3, Vector3) Lookup(int ent) => poses.TryGetValue(ent, out var p) ? p : (Vector3.Zero, Vector3.Zero);

        // Fixed origin + angles (flags = 1 | 2).
        var cam = new LuiCodScriptCamera { flags = 1 | 2, originX = 10f, originY = 20f, originZ = 30f, anglesX = 5f, anglesY = 90f, anglesZ = 0f };
        CalcView(cam, cg, Lookup);
        rig.Check(cg.Vieworg == new Vector3(10f, 20f, 30f), "script camera fixed origin");
        rig.Check(cg.RefdefViewAngles == new Vector3(5f, 90f, 0f), "script camera fixed angles");

        // Fixed origin + lookat vector (flags = 1 | 2 | 8): looking +X -> yaw 0, pitch 0.
        cam = new LuiCodScriptCamera { flags = 1 | 2 | 8, originX = 0f, originY = 0f, originZ = 50f, lookatX = 100f, lookatY = 0f, lookatZ = 50f };
        CalcView(cam, cg, Lookup);
        rig.Check(cg.Vieworg == new Vector3(0f, 0f, 50f) && MathF.Abs(cg.RefdefViewAngles.X) < 1e-4f && MathF.Abs(cg.RefdefViewAngles.Y) < 1e-4f,
            "script camera fixed lookat vector");

        // Entity origin + entity lookat (flags = 1 | 4 | 0x10): ent 40 -> ent 41 (+Y -> yaw 90).
        cam = new LuiCodScriptCamera { flags = 1 | 4 | 0x10, originCent = 40, lookAtCent = 41 };
        CalcView(cam, cg, Lookup);
        rig.Check(cg.Vieworg == new Vector3(100f, 200f, 300f) && MathF.Abs(cg.RefdefViewAngles.Y - 90f) < 1e-4f,
            "script camera entity origin + entity lookat");

        // Entity origin + lookat cleared (flags = 1 | 4 | 0x20): uses originCent's angles.
        cam = new LuiCodScriptCamera { flags = 1 | 4 | 0x20, originCent = 40 };
        CalcView(cam, cg, Lookup);
        rig.Check(cg.Vieworg == new Vector3(100f, 200f, 300f) && cg.RefdefViewAngles == new Vector3(12f, 45f, 0f),
            "script camera entity origin + cleared lookat uses entity angles");

        // Driver integration: RenderingThirdPerson == 1 while active, 0 when deactivated.
        using var driver = new T6CgViewDriver(_ => { });
        var luiCg = new LuiCodCgame { scriptCamera = new LuiCodScriptCamera { flags = 1 | 4 | 0x10, originCent = 40, lookAtCent = 41 } };
        driver.KillcamCgame = () => luiCg;
        driver.ScriptCameraEntityPose = Lookup;
        var pm = new T6Pmove { Ps = new T6PlayerState { Origin = new(1f, 2f, 3f), ViewHeightCurrent = 60f } };
        driver.PredictionFrame(pm, 1000, predictsCommands: false, damageFeedback: false);
        rig.Check(driver.Cg.RenderingThirdPerson == 1 && driver.Cg.Vieworg == new Vector3(100f, 200f, 300f),
            "driver applies CG_ScrCamCalcView and sets RenderingThirdPerson=1 while script camera is active");
        luiCg.scriptCamera.flags = 0;
        driver.PredictionFrame(pm, 1050, predictsCommands: false, damageFeedback: false);
        rig.Check(driver.Cg.RenderingThirdPerson == 0 && driver.Cg.Vieworg != new Vector3(100f, 200f, 300f),
            "driver restores normal view and RenderingThirdPerson=0 when script camera deactivates");
    }
}
