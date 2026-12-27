using System.Numerics;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;

namespace T6.Game;

// ============================================================================
// hud suite "scorestreak-vtol-vehicle-player"
// (BlackOps2CSharpTests hud <install> <map> scorestreak-vtol-vehicle-player):
// Exercises CMD_VEH_UseVehicle (t6mp 005efd10), VEH_LinkPlayerImpl (server 00612310),
// VEH_UnlinkPlayerImpl (t6mp 00563d20 / server 00613320), and G_UpdateVehicleControlledEntity (t6mp 0081f960):
//   - VTOL Warship (heli_player_gunner_mp) remote-control driver/gunner seat link & unlink
//   - Physical seat link (driver seat 0 + gunner seat 1) with tagInfo link, eFlags, ownerNum, notifies, view clamps
//   - Switching vehicles via usevehicle (auto-unlinks prior vehicle)
//   - G_UpdateVehicleControlledEntity pose & physics sync
//   - Error paths (non-vehicle entref, invalid seat, occupied seat, missing seat bone, unlink when not in vehicle)
// ============================================================================

internal static class GVehiclePlayerTests
{
    const uint UseVehicleAddr = 0x005efd10;
    const uint EFlags2RemoteControl = 0x10000000u;

    [HudSuite("scorestreak-vtol-vehicle-player")]
    static void ScorestreakVtolVehiclePlayer(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolation = rig.Isolate();
        GVehicleSpawnTests.Prepare(rig);
        rig.RegisterServerDvars();
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 1);

        var mem = g.mem;
        XMemory z = g.Database.Memory;
        uint p0 = T6GameMemory.Ent(0), c0 = mem.U32(p0 + GE.client);
        uint p1 = T6GameMemory.Ent(1), c1 = mem.U32(p1 + GE.client);
        T6ServerGame.TestPlacePlayer(rig, 0, new Vector3(100, 200, 50));
        T6ServerGame.TestPlacePlayer(rig, 1, new Vector3(300, 400, 50));

        var notifies = new List<string>();
        g.VehicleNotifyHook = (entNum, name, count) => notifies.Add($"{entNum}:{name}/{count}");

        try
        {
            // ---- 1. VTOL Warship (heli_player_gunner_mp): remote-controlled driver seat 0 ----
            int vtolNum = T6ServerGame.TestSpawnHelicopter(rig, 0, GVehicleAimTests.GunnerDef, GVehicleAimTests.GunnerModel, new Vector3(0, 0, 2000));
            rig.Check(vtolNum >= 0x3e && vtolNum < 0x4e, $"spawned VTOL {GVehicleAimTests.GunnerDef}: ent {vtolNum}");
            if (vtolNum < 0)
                return;

            uint vtolEnt = T6GameMemory.Ent(vtolNum);
            uint vtolVeh = g.VehicleOf(vtolEnt);
            uint vtolDef = g.VehDefOf(vtolVeh);
            var vtolRef = new T6HudRig.EntityArg(vtolNum);
            bool vtolRemote = z.I32(vtolDef + VD.remoteControl) != 0;
            rig.Check(vtolRemote, "heli_player_gunner_mp has VehicleDef.remoteControl != 0");

            notifies.Clear();
            var useVtol = rig.CallMethod(UseVehicleAddr, vtolRef, new T6HudRig.EntityArg(0), 0);
            rig.CheckResult(useVtol, "none", "vtol usevehicle(player0, 0)");

            rig.CheckEqual(mem.I32(vtolVeh + VH.seats), 0, "VTOL seat 0 occupied by player 0");
            rig.CheckEqual((int)mem.U16(vtolEnt + GE.r_ownerNum), 1, "VTOL r.ownerNum = player0 + 1");
            rig.CheckEqual((int)mem.U16(p0 + GE.r_ownerNum), vtolNum + 1, "player0 r.ownerNum = VTOL + 1");
            rig.CheckEqual((int)mem.I16(c0 + GL.playerState_s.viewlocked_entNum), vtolNum, "ps.viewlocked_entNum = VTOL");
            rig.CheckEqual(mem.I32(c0 + GL.playerState_s.vehiclePos), 0, "ps.vehiclePos = 0");
            rig.CheckEqual(mem.I32(c0 + GL.playerState_s.vehicleType), g.VehDefType(vtolDef), "ps.vehicleType = VTOL def type");
            rig.Check((mem.U32(c0 + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0, "ps.eFlags sets InVehicle (0x4000)");
            rig.Check((mem.U32(vtolEnt + GE.s_eFlags) & EntityFlags.InVehicle) != 0, "VTOL s.eFlags sets InVehicle");
            rig.Check((mem.U32(c0 + GL.playerState_s.eFlags2) & EFlags2RemoteControl) != 0, "ps.eFlags2 sets remoteControl (0x10000000)");
            rig.Check((mem.U32(vtolEnt + GE.s_lerp + GL.LerpEntityState.eFlags2) & EFlags2RemoteControl) != 0, "VTOL s.eFlags2 sets remoteControl");
            rig.CheckEqual(mem.U32(p0 + GL.gentity_t.tagInfo), 0u, "remote-controlled vehicle does not attach tagInfo");
            rig.CheckEqual(mem.I32(c0 + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), vtolNum, "seat 0 sets ps.vehicleState.entity = VTOL");
            rig.Check((mem.U16(vtolEnt + GL.gentity_t.s + GL.entityState_s.un2) & 1) != 0, "seat 0 sets vehicle s.un2 bit 0");
            rig.CheckEqual(string.Join(",", notifies), $"0:enter_vehicle/3,{vtolNum}:enter_vehicle/3", "enter_vehicle notified on player and VTOL");

            // ---- 2. G_UpdateVehicleControlledEntity synchronises VTOL pose from ps.vehicleState ----
            uint vehState0 = c0 + GL.playerState_s.vehicleState;
            mem.F32(vehState0 + GL.PlayerVehicleState.origin) = 1234f;
            mem.F32(vehState0 + GL.PlayerVehicleState.origin + 4) = 5678f;
            mem.F32(vehState0 + GL.PlayerVehicleState.origin + 8) = 2100f;
            mem.F32(vehState0 + GL.PlayerVehicleState.angles) = 5f;
            mem.F32(vehState0 + GL.PlayerVehicleState.angles + 4) = 90f;
            mem.F32(vehState0 + GL.PlayerVehicleState.angles + 8) = -3f;
            mem.F32(vehState0 + GL.PlayerVehicleState.velocity) = 150f;
            g.G_UpdateVehicleControlledEntity(p0);
            rig.CheckEqual(mem.F32(vtolEnt + GE.r_currentOrigin), 1234f, "G_UpdateVehicleControlledEntity updates r.currentOrigin.x");
            rig.CheckEqual(mem.F32(vtolVeh + VH.phys + VP.origin + 4), 5678f, "G_UpdateVehicleControlledEntity updates phys.origin.y");
            rig.CheckEqual(mem.F32(vtolVeh + VH.phys + VP.vel), 150f, "G_UpdateVehicleControlledEntity updates phys.vel.x");

            // ---- 3. Unlink from remote-controlled VTOL emits "unlink" and clears state ----
            notifies.Clear();
            g.VEH_UnlinkPlayerImpl(p0, false, "test_vtol_exit");
            rig.CheckEqual(mem.I32(vtolVeh + VH.seats), T6ServerGame.VehicleSeatFree, "VTOL seat 0 freed on unlink");
            rig.CheckEqual((int)mem.U16(vtolEnt + GE.r_ownerNum), 0, "VTOL r.ownerNum cleared");
            rig.CheckEqual((int)mem.U16(p0 + GE.r_ownerNum), 0, "player0 r.ownerNum cleared");
            rig.CheckEqual((int)mem.I16(c0 + GL.playerState_s.viewlocked_entNum), T6GameMemory.ENTITYNUM_NONE, "ps.viewlocked_entNum cleared");
            rig.Check((mem.U32(c0 + GL.playerState_s.eFlags) & EntityFlags.InVehicle) == 0, "ps.eFlags clears InVehicle");
            rig.Check((mem.U32(c0 + GL.playerState_s.eFlags2) & EFlags2RemoteControl) == 0, "ps.eFlags2 clears remoteControl");
            rig.Check((mem.U32(vtolEnt + GE.s_eFlags) & EntityFlags.InVehicle) == 0, "unoccupied VTOL clears s.eFlags InVehicle");
            rig.CheckEqual(mem.I32(c0 + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), T6GameMemory.ENTITYNUM_NONE, "ps.vehicleState.entity cleared");
            rig.CheckEqual(string.Join(",", notifies), $"0:unlink/1,{vtolNum}:unlink/1", "remote-control exit notifies unlink on player and VTOL");

            // ---- 4. Non-remote vehicle (heli_guard_mp): physical seat link, gunner seat, and exit_vehicle ----
            int guardNum = T6ServerGame.TestSpawnHelicopter(rig, 0, GVehicleAimTests.GuardDef, GVehicleAimTests.GuardModel, new Vector3(500, 500, 1000));
            rig.Check(guardNum >= 0x3e && guardNum < 0x4e, $"spawned {GVehicleAimTests.GuardDef}: ent {guardNum}");
            if (guardNum >= 0)
            {
                uint guardEnt = T6GameMemory.Ent(guardNum);
                uint guardVeh = g.VehicleOf(guardEnt);
                uint guardDef = g.VehDefOf(guardVeh);
                var zmem = g.Database.Memory;
                uint savedDrivable = zmem.U32(guardDef + L.VehicleDef.isDrivable);
                uint savedGunners = zmem.U32(guardDef + L.VehicleDef.numberOfGunners);
                uint savedDriverGun = zmem.U32(guardDef + L.VehicleDef.driverControlledGunPos);
                zmem.W32(guardDef + L.VehicleDef.isDrivable, 1);
                zmem.W32(guardDef + L.VehicleDef.numberOfGunners, 2);
                zmem.W32(guardDef + L.VehicleDef.driverControlledGunPos, 0xffffffffu);
                try
                {
                var guardRef = new T6HudRig.EntityArg(guardNum);
                // Ensure driver & gunner1 seat bones exist (G_MakeVehicleUsable sets seat 0 fallback to tag_origin).
                g.G_MakeVehicleUsable(guardEnt, true);
                int tagOrigin = g.TestVehicleBoneIndex(guardEnt, "tag_origin");
                if (mem.I32(guardVeh + VH.boneIndex + VT.seats + 4) < 0 && tagOrigin >= 0)
                    mem.I32(guardVeh + VH.boneIndex + VT.seats + 4) = tagOrigin;

                notifies.Clear();
                rig.CheckResult(rig.CallMethod(UseVehicleAddr, guardRef, new T6HudRig.EntityArg(0), 0), "none", "guard usevehicle(player0, seat 0)");
                rig.Check(mem.U32(p0 + GL.gentity_t.tagInfo) != 0, "non-remote seat 0 attaches tagInfo");
                rig.CheckEqual(mem.I32(guardVeh + VH.seats), 0, "guard seat 0 occupied by player 0");

                // Find first present gunner seat (>= 1) on guard helicopter.
                int gunnerSeat = -1;
                for (int s = 1; s < T6ServerGame.VehicleSeatCount; ++s)
                    if (g.VEH_IsSeatPresent(guardEnt, s, 0)) { gunnerSeat = s; break; }
                rig.Check(gunnerSeat >= 1, $"guard helicopter has a present gunner seat (found {gunnerSeat})");
                if (gunnerSeat >= 1)
                {
                    rig.CheckResult(rig.CallMethod(UseVehicleAddr, guardRef, new T6HudRig.EntityArg(1), gunnerSeat), "none", $"guard usevehicle(player1, seat {gunnerSeat})");
                    rig.CheckEqual(mem.I32(guardVeh + VH.seats + (uint)gunnerSeat * 4), 1, $"guard seat {gunnerSeat} occupied by player 1");
                    rig.CheckEqual(mem.I32(c1 + GL.playerState_s.vehiclePos), gunnerSeat, $"player1 ps.vehiclePos = {gunnerSeat}");
                    rig.CheckEqual(mem.I32(c1 + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), T6GameMemory.ENTITYNUM_NONE, "gunner seat leaves vehicleState.entity = 0x3ff");
                    rig.CheckEqual((int)mem.U16(guardEnt + GE.r_ownerNum), 1, "gunner seat does not overwrite driver r.ownerNum");

                    // Occupied seat error: player 0 trying to enter seat occupied by player 1.
                    bool threwOccupied = false;
                    try { g.VEH_LinkPlayerImpl(guardEnt, p0, gunnerSeat, false); }
                    catch (Exception ex) when (ex.Message.Contains("already occupied")) { threwOccupied = true; }
                    rig.Check(threwOccupied, "VEH_LinkPlayerImpl rejects already-occupied seat");

                    // Invalid negative seat error.
                    bool threwInvalidSeat = false;
                    try { g.VEH_LinkPlayerImpl(guardEnt, p0, -1, false); }
                    catch (Exception ex) when (ex.Message.Contains("No valid seat")) { threwInvalidSeat = true; }
                    rig.Check(threwInvalidSeat, "VEH_LinkPlayerImpl rejects negative seat index");

                    // Exit gunner seat -> emits exit_vehicle; vehicle remains occupied by driver.
                    notifies.Clear();
                    g.VEH_UnlinkPlayerImpl(p1, false, "test_gunner_exit");
                    rig.CheckEqual(mem.I32(guardVeh + VH.seats + (uint)gunnerSeat * 4), T6ServerGame.VehicleSeatFree, $"guard seat {gunnerSeat} freed");
                    rig.CheckEqual(mem.U32(p1 + GL.gentity_t.tagInfo), 0u, "player1 tagInfo cleared on unlink");
                    rig.Check((mem.U32(guardEnt + GE.s_eFlags) & EntityFlags.InVehicle) != 0, "guard stays InVehicle while driver remains");
                    rig.CheckEqual(string.Join(",", notifies), $"1:exit_vehicle/2,{guardNum}:exit_vehicle/2", "physical seat exit notifies exit_vehicle");
                }

                // usevehicle on VTOL while player 0 is still in guard auto-unlinks guard first.
                rig.CheckResult(rig.CallMethod(UseVehicleAddr, vtolRef, new T6HudRig.EntityArg(0), 0), "none", "usevehicle on VTOL auto-unlinks guard");
                rig.CheckEqual(mem.I32(guardVeh + VH.seats), T6ServerGame.VehicleSeatFree, "guard seat 0 freed by auto-unlink");
                rig.CheckEqual(mem.I32(vtolVeh + VH.seats), 0, "VTOL seat 0 now occupied by player 0");

                g.VEH_UnlinkPlayerImpl(p0, false, "test_cleanup");
                }
                finally
                {
                    zmem.W32(guardDef + L.VehicleDef.isDrivable, savedDrivable);
                    zmem.W32(guardDef + L.VehicleDef.numberOfGunners, savedGunners);
                    zmem.W32(guardDef + L.VehicleDef.driverControlledGunPos, savedDriverGun);
                }
            }

            // ---- 5. Error paths: unlink when not in vehicle, non-vehicle entref ----
            bool threwNotUsing = false;
            try { g.VEH_UnlinkPlayerImpl(p0, false, "test_not_in_veh"); }
            catch (Exception ex) when (ex.Message.Contains("not using a vehicle")) { threwNotUsing = true; }
            rig.Check(threwNotUsing, "VEH_UnlinkPlayerImpl rejects player not in a vehicle");

            var badEnt = rig.CallMethod(UseVehicleAddr, new T6HudRig.EntityArg(0), new T6HudRig.EntityArg(0), 0);
            rig.Check(badEnt.Error != null && badEnt.Error.Contains("not a script_vehicle"), $"usevehicle on non-vehicle errors: {badEnt.Error}");

            // ---- 6. Nitrous vehicle (RC-XD): link, G_GetPlayerViewOrigin, client input, and unlink without trapping ----
            GVehicleSpawnTests.DefInfo? rcDef = null;
            foreach (var d in GVehicleSpawnTests.Defs(g))
            {
                if (!d.Nitrous || d.Model == null)
                    continue;
                if (string.Equals(d.Name, "rc_car_medium_mp", StringComparison.OrdinalIgnoreCase))
                {
                    rcDef = d;
                    break;
                }
                rcDef ??= d;
            }
            rig.Check(rcDef != null, "a Nitrous vehicle def with a model exists");
            if (rcDef is { } nitrousDef)
            {
                int rcNum = GVehicleSpawnTests.SpawnVehicle(rig, nitrousDef, 200, 200, 80, out string? rcErr);
                rig.Check(rcErr == null && rcNum >= 0x3e && rcNum < 0x4e, $"spawned Nitrous vehicle {nitrousDef.Name}: ent {rcNum} ({rcErr})");
                if (rcNum >= 0)
                {
                    uint rcEnt = T6GameMemory.Ent(rcNum);
                    uint rcVeh = g.VehicleOf(rcEnt);
                    rig.Check(mem.U32(rcVeh + VH.nitrousVehicle) != 0, $"Nitrous vehicle {nitrousDef.Name} has NitrousVehicle slot");

                    var rcRef = new T6HudRig.EntityArg(rcNum);
                    notifies.Clear();
                    var useRc = rig.CallMethod(UseVehicleAddr, rcRef, new T6HudRig.EntityArg(0), 0);
                    rig.CheckResult(useRc, "none", $"Nitrous {nitrousDef.Name} usevehicle(player0, 0) completes without trapping");

                    rig.CheckEqual(mem.I32(rcVeh + VH.seats), 0, "Nitrous seat 0 occupied by player 0");
                    rig.CheckEqual((int)mem.U16(rcEnt + GE.r_ownerNum), 1, "Nitrous r.ownerNum = player0 + 1");
                    rig.CheckEqual((int)mem.I16(c0 + GL.playerState_s.viewlocked_entNum), rcNum, "Nitrous ps.viewlocked_entNum = vehicle");
                    rig.CheckEqual(mem.I32(c0 + GL.playerState_s.vehiclePos), 0, "Nitrous ps.vehiclePos = 0");
                    rig.Check((mem.U32(c0 + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0, "Nitrous ps.eFlags sets InVehicle");
                    rig.CheckEqual(mem.I32(c0 + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), rcNum, "Nitrous ps.vehicleState.entity = vehicle");

                    // G_GetPlayerViewOrigin must delegate to G_GetPlayerVehicleViewOrigin instead of trapping at 0x00469dcc.
                    mem.I32(c0 + GL.playerState_s.deltaTime) = 0;
                    Vector3 rcView = g.G_GetPlayerViewOrigin(c0);
                    rig.Check(float.IsFinite(rcView.X) && float.IsFinite(rcView.Y) && float.IsFinite(rcView.Z),
                        $"G_GetPlayerViewOrigin while in Nitrous vehicle returns finite origin ({rcView})");

                    // Feeding forward/steer usercmd through VEH_UpdateClientImpl updates Nitrous driver inputs cleanly.
                    uint cmd0 = c0 + (uint)GC.sess_cmd;
                    mem.U8(cmd0 + GL.usercmd_s.forwardmove) = 127;
                    mem.U8(cmd0 + GL.usercmd_s.rightmove) = unchecked((byte)(sbyte)-64);
                    g.VEH_UpdateClientImpl(rcEnt);
                    var rcState = g.NitrousStateOf(rcEnt);
                    rig.Check(rcState != null && rcState.Throttle > 0.5f, "VEH_UpdateClientImpl forwards Nitrous throttle input");
                    g.VEH_UpdateNitrousPositionImpl(rcEnt);

                    // Clean unlink clears player/vehicle link state and zeroes Nitrous driver input.
                    g.VEH_UnlinkPlayerImpl(p0, false, "test_nitrous_exit");
                    rig.CheckEqual(mem.I32(rcVeh + VH.seats), T6ServerGame.VehicleSeatFree, "Nitrous seat 0 freed on unlink");
                    rig.Check((mem.U32(c0 + GL.playerState_s.eFlags) & EntityFlags.InVehicle) == 0, "Nitrous unlink clears ps.eFlags InVehicle");
                    rig.CheckEqual((int)mem.I16(c0 + GL.playerState_s.viewlocked_entNum), T6GameMemory.ENTITYNUM_NONE, "Nitrous unlink clears ps.viewlocked_entNum");
                    rig.Check(rcState != null && rcState.Throttle == 0.0f && rcState.SteerFactor == 0.0f, "Nitrous unlink zeroes driver input");
                }
            }
        }
        finally
        {
            g.VehicleNotifyHook = null;
        }
    }
}
