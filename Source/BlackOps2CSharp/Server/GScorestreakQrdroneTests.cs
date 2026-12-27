using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// hud suite "scorestreak-qrdrone": tests for canplayerplacevehicle (t6mp 0x00829c40 /
// GVehiclePlacement.cs) and player-controlled aircraft/vehicle motion models
// (VEH_UpdateClientChopperImpl, VEH_UpdateClientPlaneImpl, VEH_UpdateClientImpl in
// GVehicleClientControl.cs).
// ============================================================================

internal static class GScorestreakQrdroneTests
{
    static bool Near(float a, float b, float eps = 1e-2f) => MathF.Abs(a - b) <= eps;

    static T6Trace Hit(float fraction, Vector3 normal, int hitId = 0x3fe) =>
        new(fraction, normal, 0, T6TraceHitType.Entity, hitId, false, false, true);

    [HudSuite("scorestreak-qrdrone")]
    static void Run(T6HudRig rig)
    {
        TestPlacementInternal(rig);
        TestPlacementBuiltin(rig);
        TestClientChopperAndPlane(rig);
    }

    static void TestPlacementInternal(T6HudRig rig)
    {
        Vector3 mover = new(100, 200, 0);
        const float viewHeight = 60.0f;
        const float radius = 24.0f, height = 18.0f, forwardDist = 48.0f, upDist = 36.0f, sweepDist = 72.0f, minNormal = 0.7f;

        // 1. Valid flat ground: LOS clear, box sweep hits world at fraction 0.5 (z = 0), all 4 corners hit at 0.5.
        var calls = new List<(Vector3 Start, Vector3 Mins, Vector3 Maxs, Vector3 End, int Pass, uint Mask)>();
        T6TurretTraceHandler flat = (start, mins, maxs, end, pass, mask) =>
        {
            calls.Add((start, mins, maxs, end, pass, mask));
            if (calls.Count == 1)
                return T6Trace.Clear; // LOS trace from eye to front of placement volume
            return Hit(0.5f, Vector3.UnitZ);
        };
        int res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            flat, null, 3, mover, viewHeight, 0.0f,
            radius, height, forwardDist, upDist, sweepDist, minNormal,
            out Vector3 origin, out Vector3 angles);
        rig.CheckEqual(res, 1, "valid flat ground allows vehicle placement");
        rig.CheckEqual(calls.Count, 6, "1 LOS trace + 1 box sweep + 4 corner traces");
        if (calls.Count == 6)
        {
            rig.CheckEqual(calls[0].Mask, T6VehiclePlacement.LosTraceMask, "LOS trace uses mask 0x2818011");
            rig.CheckEqual(calls[1].Mask, T6VehiclePlacement.SweepTraceMask, "box sweep uses mask 0x2818211");
            rig.Check(calls[1].Mins == new Vector3(-radius, -radius, 0) && calls[1].Maxs == new Vector3(radius, radius, height * 2.0f),
                $"box sweep bounds match (-r,-r,0)..(r,r,2*h): {calls[1].Mins}..{calls[1].Maxs}");
            rig.Check(Near(origin.X, mover.X + forwardDist) && Near(origin.Y, mover.Y) && Near(origin.Z, 0.0f),
                $"flat ground origin at (148, 200, 0): {origin}");
            rig.Check(Near(angles.X, 0.0f) && Near(angles.Y, 0.0f) && Near(angles.Z, 0.0f),
                $"flat ground yaw 0 gives level angles: {angles}");
        }

        // 2. Obstructed LOS (wall between eye and placement spot).
        res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            (s, mi, ma, e, p, m) => Hit(0.4f, -Vector3.UnitX),
            null, 3, mover with { Z = 10.0f }, viewHeight, 0.0f,
            radius, height, forwardDist, upDist, sweepDist, minNormal,
            out origin, out angles);
        rig.Check(res == 0 && Near(origin.Z, 10.0f), $"obstructed LOS rejects placement and falls back to mover.Z: {res} {origin}");

        // 3. Obstructed box sweep (StartSolid).
        int step = 0;
        res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            (s, mi, ma, e, p, m) => step++ == 0 ? T6Trace.Clear : Hit(0.0f, Vector3.UnitZ) with { StartSolid = true },
            null, 3, mover with { Z = 12.0f }, viewHeight, 0.0f,
            radius, height, forwardDist, upDist, sweepDist, minNormal,
            out origin, out angles);
        rig.Check(res == 0 && Near(origin.Z, 12.0f), $"StartSolid sweep rejects placement with mover.Z: {res} {origin}");

        // 4. Steep slope: corners form a 60-degree slope (normal.Z = 0.5 < minNormal 0.7).
        // With radius = 24, deltaX = 48 between back (c0,c2) and front (c1,c3); a 48*sqrt(3) rise gives normal.Z = 0.5.
        // Keep height diff within 20 by testing with smaller radius = 5 (deltaX = 10, deltaZ = 17.32 < 20, normal.Z = 0.5).
        int cornerCall = 0;
        res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            (s, mi, ma, e, p, m) =>
            {
                int idx = cornerCall++;
                if (idx == 0) return T6Trace.Clear;
                if (idx == 1) return Hit(0.5f, Vector3.UnitZ);
                int c = idx - 2;
                // Back corners (c=0,2) lower by 18 units (fraction 0.75 -> z = -18), front corners (c=1,3) at z = 0 (fraction 0.5).
                float frac = (c & 1) == 0 ? 0.75f : 0.5f;
                return Hit(frac, Vector3.UnitZ);
            },
            null, 3, mover, viewHeight, 0.0f,
            5.0f, height, forwardDist, upDist, sweepDist, minNormal,
            out origin, out angles);
        rig.CheckEqual(res, 0, "steep slope (normal.Z < minNormal) rejects placement");

        // 5. Corner height variance > 20 rejects placement even on mild normal.
        cornerCall = 0;
        res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            (s, mi, ma, e, p, m) =>
            {
                int idx = cornerCall++;
                if (idx == 0) return T6Trace.Clear;
                if (idx == 1) return Hit(0.5f, Vector3.UnitZ);
                // Corner 0 drops 25 units below sweep origin (> 20).
                return Hit(idx == 2 ? 0.5f + 25.0f / sweepDist : 0.5f, Vector3.UnitZ);
            },
            null, 3, mover, viewHeight, 0.0f,
            radius, height, forwardDist, upDist, sweepDist, 0.1f,
            out origin, out angles);
        rig.CheckEqual(res, 0, "corner height difference > 20 rejects placement");

        // 6. Overlapping nearby player rejects placement.
        res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            flat,
            (mo, pb, r, fd, entNum) => true,
            3, mover with { Z = 7.0f }, viewHeight, 0.0f,
            radius, height, forwardDist, upDist, sweepDist, minNormal,
            out origin, out angles);
        rig.Check(res == 0 && Near(origin.Z, 7.0f), $"nearby player overlap rejects placement with mover.Z: {res} {origin}");

        // 7. sweepDist == 0 skips corner traces and succeeds if LOS & box are clear.
        int zeroCalls = 0;
        res = T6VehiclePlacement.VEH_CanPlayerPlaceVehicle_Internal(
            (s, mi, ma, e, p, m) => { zeroCalls++; return T6Trace.Clear; },
            null, 3, mover, viewHeight, 90.0f,
            radius, height, forwardDist, upDist, 0.0f, minNormal,
            out origin, out angles);
        rig.CheckEqual(res, 1, "sweepDist == 0 succeeds when LOS and box are clear");
        rig.CheckEqual(zeroCalls, 2, "sweepDist == 0 performs only LOS + box sweep (2 traces)");
        rig.Check(Near(angles.Y, 90.0f), $"sweepDist == 0 preserves player yaw 90: {angles}");
    }

    static void TestPlacementBuiltin(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.CM_ClearWorldSectors([-8192, -8192, -4096], [8192, 8192, 8192]);
        rig.ConnectPlayer(0, 1);
        uint ent = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
        g.mem.U32(ent + GE.client) = client;
        var self = new T6HudRig.EntityArg(0);

        // Wrong parameter count produces the retail usage error.
        var bad = rig.CallMethod(0x00829c40, self, 24.0f, 18.0f);
        rig.Check(bad.Error is not null && bad.Error.Contains("CanPlayerPlaceVehicle", StringComparison.Ordinal),
            $"canplayerplacevehicle with wrong arg count reports usage error: {bad.Error}");

        // Valid 6-parameter call returns a struct/array with fields result, origin, angles.
        g.mem.F32(client + GL.playerState_s.origin) = 0.0f;
        g.mem.F32(client + GL.playerState_s.origin + 4) = 0.0f;
        g.mem.F32(client + GL.playerState_s.origin + 8) = 0.0f;
        g.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 60.0f;
        g.mem.F32(client + GL.playerState_s.viewangles + 4) = 45.0f;

        var ok = rig.CallMethod(0x00829c40, self, 24.0f, 18.0f, 48.0f, 36.0f, 0.0f, 0.7f);
        rig.Check(ok.Error == null && ok.Pushed == 1 && ok.Value.StartsWith("object", StringComparison.Ordinal),
            $"canplayerplacevehicle(6 args) returns a struct/array object: {ok}");
    }

    static void TestClientChopperAndPlane(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        GVehicleSpawnTests.Prepare(rig);
        List<GVehicleSpawnTests.DefInfo> defs = GVehicleSpawnTests.Defs(g);
        if (defs.Count == 0)
        {
            Console.WriteLine("[scorestreak-qrdrone] no VehicleDef assets on map: skipping live chopper/plane motion checks");
            return;
        }

        // Prefer qrdrone_mp or any non-nitrous helicopter/aircraft def; fall back to the first def with a model.
        GVehicleSpawnTests.DefInfo? chosen = defs.FirstOrDefault(d => d.Name.Contains("qrdrone", StringComparison.OrdinalIgnoreCase) && d.Model != null);
        if (chosen is null || chosen.Value.Name == null)
            chosen = defs.FirstOrDefault(d => d.Type == 6 && !d.Nitrous && d.Model != null);
        if (chosen is null || chosen.Value.Name == null)
            chosen = defs.FirstOrDefault(d => !d.Nitrous && d.Model != null);
        if (chosen is null || chosen.Value.Name == null)
        {
            Console.WriteLine("[scorestreak-qrdrone] no non-nitrous modeled VehicleDef: skipping live motion checks");
            return;
        }

        int entNum = GVehicleSpawnTests.SpawnVehicle(rig, chosen.Value, 0.0f, 0.0f, 2000.0f, out string? spawnErr);
        rig.Check(entNum >= 0 && spawnErr == null, $"spawn vehicle '{chosen.Value.Name}' for client control tests: {spawnErr}");
        if (entNum < 0)
            return;

        uint vehEnt = T6GameMemory.Ent(entNum);
        uint veh = g.mem.U32(vehEnt + (uint)GL.gentity_t.vehicle);
        uint phys = veh + VH.phys;
        uint def = g.VehDefOf(veh);
        XMemory z = g.Database.Memory;

        // Ensure non-zero def speeds/accel for deterministic motion checks.
        if (z.F32(def + VD.maxSpeed) <= 0.0f) z.W32(def + VD.maxSpeed, BitConverter.SingleToUInt32Bits(500.0f));
        if (z.F32(def + VD.maxSpeedVertical) <= 0.0f) z.W32(def + VD.maxSpeedVertical, BitConverter.SingleToUInt32Bits(300.0f));
        if (z.F32(def + VD.accel) <= 0.0f) z.W32(def + VD.accel, BitConverter.SingleToUInt32Bits(400.0f));
        if (z.F32(def + VD.accelVertical) <= 0.0f) z.W32(def + VD.accelVertical, BitConverter.SingleToUInt32Bits(300.0f));
        if (z.F32(def + VD.rotRate) <= 0.0f) z.W32(def + VD.rotRate, BitConverter.SingleToUInt32Bits(90.0f));
        if (z.F32(def + VD.rotAccel) <= 0.0f) z.W32(def + VD.rotAccel, BitConverter.SingleToUInt32Bits(180.0f));

        // ---- VEH_UpdateClientPlaneImpl with no owner (mp_express train/plane case) must be a clean no-op ----
        g.mem.U16(vehEnt + GE.r_ownerNum) = 0;
        g.VEH_UpdateClientPlaneImpl(vehEnt);
        rig.Check(true, "VEH_UpdateClientPlaneImpl with ownerNum == 0 completes without trapping");

        // ---- Seat player 0 as driver ----
        rig.ConnectPlayer(0, 1);
        uint playerEnt = T6GameMemory.Ent(0);
        uint client = T6GameMemory.Client(0);
        g.mem.U32(playerEnt + GE.client) = client;
        g.mem.I32(client + GL.playerState_s.vehiclePos) = 0;
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
        g.mem.U32(client + GL.playerState_s.otherFlags) = 0;
        g.mem.I32(veh + VH.seats) = 0;
        g.mem.U16(vehEnt + GE.r_ownerNum) = 1; // ent 0 + 1

        // Reset physics state to yaw 0, zero vel, zero rotVel, clear collmap/cylinder GJK flags so box slide runs.
        g.mem.I32(veh + VH.flags) &= ~0x600;
        for (uint i = 0; i < 3; ++i)
        {
            g.mem.F32(phys + VP.vel + i * 4) = 0.0f;
            g.mem.F32(phys + VP.bodyVel + i * 4) = 0.0f;
            g.mem.F32(phys + VP.rotVel + i * 4) = 0.0f;
            g.mem.F32(phys + VP.angles + i * 4) = 0.0f;
            g.mem.F32(phys + VP.prevAngles + i * 4) = 0.0f;
        }
        g.mem.F32(phys + VP.origin) = 0.0f;
        g.mem.F32(phys + VP.origin + 4) = 0.0f;
        g.mem.F32(phys + VP.origin + 8) = 2000.0f;
        g.mem.F32(client + GL.playerState_s.viewangles) = 0.0f;
        g.mem.F32(client + GL.playerState_s.viewangles + 4) = 30.0f; // look 30 deg left
        g.mem.F32(client + GL.playerState_s.viewangles + 8) = 0.0f;

        uint cmd = client + (uint)GC.sess_cmd;
        g.mem.U32(cmd + GL.usercmd_s.button_bits) = 0;
        g.mem.U32(cmd + GL.usercmd_s.button_bits + 4) = 1u << 27; // climb button for retail default altControls == 2
        g.mem.U8(cmd + GL.usercmd_s.forwardmove) = 127;
        g.mem.U8(cmd + GL.usercmd_s.rightmove) = 0;
        g.mem.U8(cmd + GL.usercmd_s.pitchmove) = 127;

        // ---- VEH_UpdateClientChopperImpl: forward + climb + yaw toward viewangles ----
        g.VEH_UpdateClientChopperImpl(vehEnt);
        rig.Check(g.mem.F32(phys + VP.vel) > 0.0f, $"chopper forward input accelerates +X: vel.x={g.mem.F32(phys + VP.vel)}");
        rig.Check(g.mem.F32(phys + VP.vel + 8) > 0.0f, $"chopper pitchmove +127 climbs +Z: vel.z={g.mem.F32(phys + VP.vel + 8)}");
        rig.Check(g.mem.F32(phys + VP.rotVel + 4) > 0.0f && g.mem.F32(phys + VP.angles + 4) > 0.0f,
            $"chopper yaws toward player viewangles.y (30): rotVel.y={g.mem.F32(phys + VP.rotVel + 4)}, yaw={g.mem.F32(phys + VP.angles + 4)}");
        rig.Check(g.mem.F32(veh + VH.speed) > 0.0f, $"chopper speed updated: {g.mem.F32(veh + VH.speed)}");

        // ---- VEH_UpdateClientPlaneImpl with owner driving ----
        g.mem.F32(phys + VP.origin) = 0.0f;
        g.mem.F32(phys + VP.origin + 4) = 0.0f;
        g.mem.F32(phys + VP.origin + 8) = 2000.0f;
        g.mem.F32(phys + VP.angles) = 0.0f;
        g.mem.F32(phys + VP.angles + 4) = 0.0f;
        g.mem.F32(phys + VP.angles + 8) = 0.0f;
        g.mem.F32(phys + VP.bodyVel) = 0.0f;
        g.mem.U8(cmd + GL.usercmd_s.forwardmove) = 64;
        g.mem.U8(cmd + GL.usercmd_s.rightmove) = 64;
        g.mem.U8(cmd + GL.usercmd_s.pitchmove) = unchecked((byte)(sbyte)-127);

        g.VEH_UpdateClientPlaneImpl(vehEnt);
        rig.Check(g.mem.F32(phys + VP.bodyVel) > 0.0f && g.mem.F32(phys + VP.origin) > 0.0f,
            $"plane moves forward at >= lowSpeed: bodyVel.x={g.mem.F32(phys + VP.bodyVel)}, origin.x={g.mem.F32(phys + VP.origin)}");
        rig.Check(g.mem.F32(veh + VH.speed) > 0.0f, $"plane speed updated: {g.mem.F32(veh + VH.speed)}");

        // ---- VEH_UpdateClientImpl: driven ground vehicle ----
        for (uint i = 0; i < 3; ++i)
        {
            g.mem.F32(phys + VP.vel + i * 4) = 0.0f;
            g.mem.F32(phys + VP.bodyVel + i * 4) = 0.0f;
            g.mem.F32(phys + VP.rotVel + i * 4) = 0.0f;
            g.mem.F32(phys + VP.angles + i * 4) = 0.0f;
            g.mem.F32(phys + VP.prevAngles + i * 4) = 0.0f;
        }
        g.mem.U8(cmd + GL.usercmd_s.forwardmove) = 127;
        g.mem.U8(cmd + GL.usercmd_s.rightmove) = 0;
        g.VEH_UpdateClientImpl(vehEnt);
        rig.Check(g.mem.F32(phys + VP.bodyVel) > 0.0f && g.mem.F32(veh + VH.speed) > 0.0f,
            $"ground client vehicle accelerates forward: bodyVel.x={g.mem.F32(phys + VP.bodyVel)}, speed={g.mem.F32(veh + VH.speed)}");
    }
}
