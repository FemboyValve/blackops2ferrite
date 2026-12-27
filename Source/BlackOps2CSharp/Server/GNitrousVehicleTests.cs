using System.Numerics;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// hud suite "scorestreak-nitrous":
// Verifies RC-XD (`rc_car_medium_mp`) and AGR (`ai_tank_drone_mp`) Nitrous
// vehicle lifecycle, real VehicleDef.nitrousVehParams loading, raycast wheel
// ground contact + surface type, throttle/steering/tread motion, and the
// `launchvehicle` (0x005394f0) builtin + impulse application.
// ============================================================================

internal static class GNitrousVehicleTests
{
    static T6Trace FlatFloorTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntNum, uint mask, float floorZ, uint surfFlags)
    {
        float bottomStart = start.Z + mins.Z;
        float bottomEnd = end.Z + mins.Z;
        if (bottomStart < floorZ && bottomEnd < floorZ)
            return new T6Trace(0.0f, Vector3.UnitZ, surfFlags, T6TraceHitType.Entity, T6CmTrace.WorldEntityNum, false, true, true, 1u);
        if (bottomEnd < floorZ && bottomStart >= floorZ)
        {
            float dz = bottomStart - bottomEnd;
            float frac = dz > 1e-6f ? Math.Clamp((bottomStart - floorZ) / dz, 0.0f, 1.0f) : 0.0f;
            return new T6Trace(frac, Vector3.UnitZ, surfFlags, T6TraceHitType.Entity, T6CmTrace.WorldEntityNum, false, false, true, 1u);
        }
        return T6Trace.Clear;
    }

    static GVehicleSpawnTests.DefInfo? FindDef(List<GVehicleSpawnTests.DefInfo> defs, string preferredName, int fallbackType)
    {
        foreach (var d in defs)
        {
            if (string.Equals(d.Name, preferredName, StringComparison.OrdinalIgnoreCase))
                return d;
        }
        foreach (var d in defs)
        {
            if (d.Nitrous && d.Type == fallbackType)
                return d;
        }
        foreach (var d in defs)
        {
            if (d.Nitrous)
                return d;
        }
        return null;
    }

    [HudSuite("scorestreak-nitrous")]
    static void ScorestreakNitrous(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        T6ServerGame g = rig.Game;
        GVehicleSpawnTests.Prepare(rig);

        List<GVehicleSpawnTests.DefInfo> defs = GVehicleSpawnTests.Defs(g);
        var rcDef = FindDef(defs, "rc_car_medium_mp", T6ServerGame.VEH_TYPE_WHEELS_4);
        var agrDef = FindDef(defs, "ai_tank_drone_mp", T6ServerGame.VEH_TYPE_TANK);

        rig.Check(rcDef != null, "a Nitrous RC-XD vehicle def (rc_car_medium_mp) exists");
        rig.Check(agrDef != null, "a Nitrous AGR vehicle def (ai_tank_drone_mp) exists");
        if (rcDef is not { } rc || agrDef is not { } agr)
            return;

        Console.WriteLine($"scorestreak-nitrous using RC={rc.Name} (type {rc.Type}) AGR={agr.Name} (type {agr.Type})");

        const float floorZ = 0.0f;
        const uint concreteSurfFlags = 7u << 20; // surface type 7 in bits 20..25
        g.NitrousTraceOverride = (s, mn, mx, e, pass, mask) => FlatFloorTrace(s, mn, mx, e, pass, mask, floorZ, concreteSurfFlags);

        try
        {
            // ---- 1. RC-XD (rc_car_medium_mp) lifecycle, ground contact, throttle + steering, launchvehicle ----
            int rcEntNum = 0x3e;
            uint rcEnt = T6GameMemory.Ent(rcEntNum);
            g.mem.U8(rcEnt + GE.r_inuse) = 1;
            g.mem.I32(rcEnt + GE.s_number) = rcEntNum;
            g.mem.F32(rcEnt + GE.r_currentOrigin) = 0.0f;
            g.mem.F32(rcEnt + GE.r_currentOrigin + 4) = 0.0f;
            g.mem.F32(rcEnt + GE.r_currentOrigin + 8) = 10.0f;
            g.mem.F32(rcEnt + GE.r_currentAngles) = 0.0f;
            g.mem.F32(rcEnt + GE.r_currentAngles + 4) = 0.0f;
            g.mem.F32(rcEnt + GE.r_currentAngles + 8) = 0.0f;

            uint rcVeh = g.TestAllocVehicle(rcEnt, rc.Name);
            int rcDefIdx = g.VehicleDefs.VEH_GetDefFromName(rc.Name);
            uint rcNitrousAddr = g.NitrousAddVehicle(rcEnt, rcDefIdx);

            rig.Check(rcNitrousAddr != 0, "RC-XD NitrousAddVehicle allocates a non-zero NitrousVehicle slot");
            rig.CheckEqual(g.mem.U32(rcVeh + VH.nitrousVehicle), rcNitrousAddr, "RC-XD vehicle_t.nitrousVehicle points to slot");
            rig.CheckEqual(g.mem.U32(rcNitrousAddr + T6ServerGame.NitrousOffsetVehicleDef), g.VehDef(rcDefIdx), "RC-XD NitrousVehicle +0x25c holds VehicleDef");

            // Settle onto the flat floor and verify wheel ground contact + surface type.
            for (int f = 0; f < 10; ++f)
                g.VEH_UpdateNitrousPositionImpl(rcEnt);

            int rcGroundedWheels = 0;
            for (int w = 0; w < 4; ++w)
            {
                if (g.NitrousGetWheelState(rcEnt, w, out var ws) && ws.OnGround)
                {
                    ++rcGroundedWheels;
                    rig.CheckEqual(ws.SurfaceType, 7, $"RC-XD wheel {w} reports concrete surface type 7");
                    rig.CheckEqual(g.mem.I32(rcVeh + VH.phys + VP.wheelSurfType + (uint)w * 4), 7, $"RC-XD phys.wheelSurfType[{w}] synced");
                }
            }
            rig.Check(rcGroundedWheels >= 4, $"RC-XD has all 4 wheels grounded on flat floor (got {rcGroundedWheels})");

            // Throttle forward + steer left and verify forward displacement and yaw turn.
            float startX = g.mem.F32(rcEnt + GE.r_currentOrigin);
            float startYaw = g.mem.F32(rcEnt + GE.r_currentAngles + 4);
            g.NitrousSetDriverInput(rcEnt, throttle: 1.0f, steer: 0.75f);
            for (int f = 0; f < 15; ++f)
                g.VEH_UpdateNitrousPositionImpl(rcEnt);

            float startY = g.mem.F32(rcEnt + GE.r_currentOrigin + 4);
            float drivenX = g.mem.F32(rcEnt + GE.r_currentOrigin);
            float drivenY = g.mem.F32(rcEnt + GE.r_currentOrigin + 4);
            float drivenDist = MathF.Sqrt((drivenX - startX) * (drivenX - startX) + (drivenY - startY) * (drivenY - startY));
            float drivenYaw = g.mem.F32(rcEnt + GE.r_currentAngles + 4);
            float drivenSpeed = g.mem.F32(rcVeh + VH.speed);
            rig.Check(drivenX > startX + 3.0f && drivenDist > 4.0f, $"RC-XD advances forward under throttle ({startX:F1} -> {drivenX:F1}, dist={drivenDist:F1})");
            rig.Check(drivenSpeed > 10.0f, $"RC-XD forward speed rises under throttle ({drivenSpeed:F1})");
            rig.Check(MathF.Abs(drivenYaw - startYaw) > 2.0f, $"RC-XD turns under steering ({startYaw:F1} -> {drivenYaw:F1})");

            // launchvehicle( (0, 0, 50000) ) via script method 0x005394f0: verify temp entity & upward velocity impulse.
            float preLaunchVz = g.mem.F32(rcVeh + VH.phys + VP.vel + 8);
            var launchRes = rig.CallMethod(0x005394f0, new T6HudRig.EntityArg(rcEntNum),
                new T6HudRig.VectorArg(0.0f, 0.0f, 50000.0f),
                new T6HudRig.VectorArg(0.0f, 0.0f, 0.0f),
                1);
            rig.CheckResult(launchRes, "none", "RC-XD launchvehicle returns none without error");
            uint te = g.LastVehicleLaunchTempEntity;
            rig.Check(te != 0, "launchvehicle spawns an EV_VEHICLE_LAUNCH temp entity");
            rig.CheckEqual((int)g.mem.U16(te + GE.s_eType), 0x71, "launchvehicle temp entity has eType 0x71 (ET_EVENTS + 0x5c)");
            rig.CheckEqual((int)g.mem.U16(te + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)), rcEntNum, "launchvehicle temp entity targets RC-XD");
            rig.CheckEqual(g.mem.U32(te + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)), 1u, "launchvehicle eventParm preserves relative flag");
            float postLaunchVz = g.mem.F32(rcVeh + VH.phys + VP.vel + 8);
            rig.Check(postLaunchVz > preLaunchVz + 50.0f, $"RC-XD receives upward velocity from launchvehicle ({preLaunchVz:F1} -> {postLaunchVz:F1})");

            // Step a couple frames and verify RC-XD lifts off the ground.
            float preJumpZ = g.mem.F32(rcEnt + GE.r_currentOrigin + 8);
            g.VEH_UpdateNitrousPositionImpl(rcEnt);
            g.VEH_UpdateNitrousPositionImpl(rcEnt);
            float postJumpZ = g.mem.F32(rcEnt + GE.r_currentOrigin + 8);
            rig.Check(postJumpZ > preJumpZ + 2.0f, $"RC-XD lifts off after launchvehicle ({preJumpZ:F1} -> {postJumpZ:F1})");

            // Cleanup RC-XD.
            g.NitrousRemoveVehicle(rcEnt);
            rig.CheckEqual(g.mem.U32(rcVeh + VH.nitrousVehicle), 0u, "RC-XD NitrousRemoveVehicle clears vehicle_t.nitrousVehicle");
            g.mem.I32(rcVeh + VH.entNum) = T6ServerGame.VehicleSlotFree;
            g.mem.U32(rcEnt + (uint)GL.gentity_t.vehicle) = 0;

            // ---- 2. AGR (ai_tank_drone_mp) lifecycle, tank tread turning in place, forward motion, launchvehicle ----
            int agrEntNum = 0x3f;
            uint agrEnt = T6GameMemory.Ent(agrEntNum);
            g.mem.U8(agrEnt + GE.r_inuse) = 1;
            g.mem.I32(agrEnt + GE.s_number) = agrEntNum;
            g.mem.F32(agrEnt + GE.r_currentOrigin) = 200.0f;
            g.mem.F32(agrEnt + GE.r_currentOrigin + 4) = 0.0f;
            g.mem.F32(agrEnt + GE.r_currentOrigin + 8) = 12.0f;
            g.mem.F32(agrEnt + GE.r_currentAngles) = 0.0f;
            g.mem.F32(agrEnt + GE.r_currentAngles + 4) = 0.0f;
            g.mem.F32(agrEnt + GE.r_currentAngles + 8) = 0.0f;

            uint agrVeh = g.TestAllocVehicle(agrEnt, agr.Name);
            int agrDefIdx = g.VehicleDefs.VEH_GetDefFromName(agr.Name);
            uint agrNitrousAddr = g.NitrousAddVehicle(agrEnt, agrDefIdx);
            rig.Check(agrNitrousAddr != 0, "AGR NitrousAddVehicle allocates a non-zero NitrousVehicle slot");

            for (int f = 0; f < 10; ++f)
                g.VEH_UpdateNitrousPositionImpl(agrEnt);

            int agrGrounded = 0;
            for (int w = 0; w < 6; ++w)
            {
                if (g.NitrousGetWheelState(agrEnt, w, out var ws) && ws.OnGround)
                    ++agrGrounded;
            }
            rig.Check(agrGrounded >= 4, $"AGR wheels contact ground (got {agrGrounded})");

            // Tank tread pivot-in-place turning at zero forward throttle.
            float agrYaw0 = g.mem.F32(agrEnt + GE.r_currentAngles + 4);
            g.NitrousSetTankControls(agrEnt, forwardMove: 0, rightMove: 127);
            for (int f = 0; f < 10; ++f)
                g.VEH_UpdateNitrousPositionImpl(agrEnt);
            float agrYaw1 = g.mem.F32(agrEnt + GE.r_currentAngles + 4);
            rig.Check(MathF.Abs(agrYaw1 - agrYaw0) > 5.0f, $"AGR pivots in place via tank tread turning ({agrYaw0:F1} -> {agrYaw1:F1})");

            // Forward drive after turning.
            float agrPos0X = g.mem.F32(agrEnt + GE.r_currentOrigin);
            float agrPos0Y = g.mem.F32(agrEnt + GE.r_currentOrigin + 4);
            g.NitrousSetDriverInput(agrEnt, throttle: 1.0f, steer: 0.0f);
            for (int f = 0; f < 10; ++f)
                g.VEH_UpdateNitrousPositionImpl(agrEnt);
            float agrDx = g.mem.F32(agrEnt + GE.r_currentOrigin) - agrPos0X;
            float agrDy = g.mem.F32(agrEnt + GE.r_currentOrigin + 4) - agrPos0Y;
            float agrDist = MathF.Sqrt(agrDx * agrDx + agrDy * agrDy);
            rig.Check(agrDist > 5.0f, $"AGR moves forward under throttle ({agrDist:F1} units)");

            // World-space recoil impulse via launchvehicle (2 params, eventParm == 0).
            var agrLaunch = rig.CallMethod(0x005394f0, new T6HudRig.EntityArg(agrEntNum),
                new T6HudRig.VectorArg(-25000.0f, 0.0f, 5000.0f),
                new T6HudRig.VectorArg(g.mem.F32(agrEnt + GE.r_currentOrigin) + 10.0f, g.mem.F32(agrEnt + GE.r_currentOrigin + 4), g.mem.F32(agrEnt + GE.r_currentOrigin + 8) + 15.0f));
            rig.CheckResult(agrLaunch, "none", "AGR launchvehicle (2-param world-space recoil) succeeds");
            rig.CheckEqual(g.mem.U32(g.LastVehicleLaunchTempEntity + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)), 0u, "2-param launchvehicle sets eventParm = 0");

            g.NitrousRemoveVehicle(agrEnt);
            rig.CheckEqual(g.mem.U32(agrVeh + VH.nitrousVehicle), 0u, "AGR NitrousRemoveVehicle clears vehicle_t.nitrousVehicle");
            g.mem.I32(agrVeh + VH.entNum) = T6ServerGame.VehicleSlotFree;
            g.mem.U32(agrEnt + (uint)GL.gentity_t.vehicle) = 0;
        }
        finally
        {
            g.NitrousTraceOverride = null;
        }
    }
}
