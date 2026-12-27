using System.Numerics;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suite "turret-float-semantics": the float behaviour the reference decomp restored in its commit b3f0f64 ("Restore
// retail float semantics across gameplay"; its unit tests test_turret_target_arc.py and test_remote_turret_angles.py),
// checked on the port. The port was transcribed from the t6mp bodies, which have these semantics:
//   - turret_CanTargetPoint (t6mp 004f8890, 004f8a80..004f8aa3; server 0063d5d5..0063d5e2): two independent COMISS / JA
//     rejections per angle. Both arc limits apply to every angle, a limit is inclusive, and an unordered comparison (a
//     NaN limit) does not reject.
//   - remotecontrolturret (t6mp 006f4d30; server 00585c2b..00585c3a): the gun's pitch and yaw are the player's view
//     angles copied as FLOATS into s.lerp.u.turret.gunAngles (entity +0x54 / +0x58), bit for bit.
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("turret-float-semantics")]
    static void TurretFloatSemantics(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint turret = TurretFixture(rig, 0, 0, 3000, 0, 2, 0x3ff);
        uint info = g.TurretInfoOf(turret);
        rig.Check(g.G_DObjGetWorldTagPos(turret, g.turretConst.tag_flash, out Vector3 flash), "the fixture has tag_flash");
        Span<float> source = stackalloc float[3];
        Span<float> angles = stackalloc float[2];

        // ---- the arc admission ----
        void Arcs(float pitchMin, float pitchMax, float yawMin, float yawMax)
        {
            g.mem.F32(info + TI.arcmin) = pitchMin;
            g.mem.F32(info + TI.arcmax) = pitchMax;
            g.mem.F32(info + TI.arcmin + 4) = yawMin;
            g.mem.F32(info + TI.arcmax + 4) = yawMax;
        }
        // A point at yaw +30 (to the left), level with the muzzle.
        float r30 = 30.0f * 0.017453292f;
        float[] left30 = [flash.X + MathF.Cos(r30) * 400.0f, flash.Y + MathF.Sin(r30) * 400.0f, flash.Z];
        Arcs(-45, 45, -45, 45);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "yaw 30 inside [-45, 45]");
        float yaw = angles[1], pitch = angles[0];
        rig.Check(MathF.Abs(yaw - 30.0f) < 0.01f && MathF.Abs(pitch) < 0.01f, $"the local angles are (0, 30): ({pitch}, {yaw})");
        // Both limits apply to every angle (the pre-fix decomp looped on a single mixed condition).
        Arcs(-45, 45, -45, 20);
        rig.Check(!g.turret_CanTargetPoint(turret, left30, source, angles), "yaw 30 above arcmax[1] 20 is rejected");
        Arcs(-45, 45, 35, 45);
        rig.Check(!g.turret_CanTargetPoint(turret, left30, source, angles), "yaw 30 below arcmin[1] 35 is rejected");
        Arcs(10, 45, -45, 45);
        rig.Check(!g.turret_CanTargetPoint(turret, left30, source, angles), "pitch 0 below arcmin[0] 10 is rejected");
        Arcs(-45, -10, -45, 45);
        rig.Check(!g.turret_CanTargetPoint(turret, left30, source, angles), "pitch 0 above arcmax[0] -10 is rejected");
        // A limit is inclusive: JA rejects only a strictly greater value.
        Arcs(-45, 45, -45, yaw);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "yaw equal to arcmax[1] is admitted");
        Arcs(-45, 45, yaw, 45);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "yaw equal to arcmin[1] is admitted");
        Arcs(pitch, pitch, -45, 45);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "pitch equal to both pitch limits is admitted");
        // An unordered comparison does not reject (COMISS sets CF with an unordered operand: JA is not taken).
        Arcs(float.NaN, 45, -45, 45);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "a NaN arcmin[0] admits");
        Arcs(-45, float.NaN, -45, 45);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "a NaN arcmax[0] admits");
        Arcs(-45, 45, float.NaN, float.NaN);
        rig.Check(g.turret_CanTargetPoint(turret, left30, source, angles), "NaN yaw limits admit");
        Arcs(-45, 45, float.NaN, 20);
        rig.Check(!g.turret_CanTargetPoint(turret, left30, source, angles), "a NaN arcmin[1] does not hide the arcmax[1] rejection");

        // ---- the remote-controlled gun's angles are float copies ----
        uint client = T6GameMemory.Client(0);
        g.mem.U32(client + GL.playerState_s.weapon) = g.G_GetWeaponForFullName("fiveseven_mp");
        (float Pitch, float Yaw)[] cases = [(0f, 0f), (1f, -1f), (45.25f, -90.5f), (179.75f, 359.125f), (-0.0f, 0.0f), (0.00001f, -0.00001f)];
        var player = new T6HudRig.EntityArg(0);
        var turretArg = new T6HudRig.EntityArg(g.mem.I32(turret + GE.s_number));
        foreach (var (casePitch, caseYaw) in cases)
        {
            g.mem.F32(client + GL.playerState_s.viewangles) = casePitch;
            g.mem.F32(client + GL.playerState_s.viewangles + 4) = caseYaw;
            g.mem.F32(client + GL.playerState_s.viewangles + 8) = 13.0f;
            g.mem.F32(turret + TurretGunAngles + 8) = 7.0f;
            var on = rig.CallMethod(0x008266f0, player, turretArg);
            rig.Check(on.Error == null, $"remotecontrolturret: {on}");
            rig.CheckEqual(g.mem.U32(turret + TurretGunAngles), BitConverter.SingleToUInt32Bits(casePitch), $"gunAngles[0] holds the bits of pitch {casePitch}");
            rig.CheckEqual(g.mem.U32(turret + TurretGunAngles + 4), BitConverter.SingleToUInt32Bits(caseYaw), $"gunAngles[1] holds the bits of yaw {caseYaw}");
            rig.CheckEqual(g.mem.F32(turret + TurretGunAngles + 8), 0.0f, "gunAngles[2] is 0: turret_use (004085a0) clears it, the view roll is not copied");
            rig.Check((g.mem.U32(turret + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000) != 0, "the turret is remote controlled");
            var off = rig.CallMethod(0x00826790, player, turretArg);
            rig.Check(off.Error == null, $"remotecontrolturretoff: {off}");
        }
    }
}
