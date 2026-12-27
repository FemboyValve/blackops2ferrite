using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "vehicle" (BlackOps2CSharpTests hud <install> vehicle): the vehicle builtins of GVehicle.cs / GVehicleBuiltins.cs
// against t6mp's behaviour (docs/T6VehicleDefs.md): precachevehicle's gates and registrations, the queries over a world
// without vehicles, isvehicle, getvehicletreadfxarray, and spawnvehicle's loud trap.
// ============================================================================

internal static class GVehicleTests
{
    [HudSuite("vehicle-occupied")]
    static void Occupied(T6HudRig rig)
    {
        var g = rig.Game;
        rig.ConnectPlayer(0,1);
        var player = new T6HudRig.EntityArg(0);
        uint ent = T6GameMemory.Ent(0), client = T6GameMemory.Client(0), owner = T6GameMemory.Ent(40);
        uint oldFlags = g.mem.U32(client + GL.playerState_s.eFlags);
        ushort oldOwner = g.mem.U16(ent + GE.r_ownerNum);
        int oldNumber = g.mem.I32(owner + GE.s_number);
        try
        {
            g.mem.U32(client + GL.playerState_s.eFlags) = oldFlags & ~0x4000u;
            g.mem.U16(ent + GE.r_ownerNum) = 0;
            rig.CheckResult(rig.CallMethod(0x00825830,player),"none","unoccupied player returns native undefined");
            g.mem.U16(ent + GE.r_ownerNum) = 41;
            rig.CheckResult(rig.CallMethod(0x00825830,player),"none","owner alone does not establish vehicle occupancy");
            g.mem.U32(client + GL.playerState_s.eFlags) |= 0x4000;
            g.mem.I32(owner + GE.s_number) = 40;
            var result = rig.CallMethod(0x00825830,player);
            rig.Check(result.Error == null && result.Pushed == 1 && result.Value.StartsWith("object",StringComparison.Ordinal),"occupied player returns actual owner entity handle");
            g.mem.U16(ent + GE.r_ownerNum) = 0;
            var missing = rig.CallMethod(0x00825830,player);
            rig.Check(missing.Error?.Contains("is attached to a vehicle but has no owner",StringComparison.Ordinal) == true,"occupied player missing owner raises native script error");
            rig.CheckResult(rig.CallMethod(0x00825830,new T6HudRig.EntityArg(40)),"error:entity 40 is not a player","occupancy getter validates player entity");
        }
        finally
        {
            g.mem.U32(client + GL.playerState_s.eFlags) = oldFlags;
            g.mem.U16(ent + GE.r_ownerNum) = oldOwner;
            g.mem.I32(owner + GE.s_number) = oldNumber;
        }
    }

    [HudSuite("vehicle")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        var player = new T6HudRig.EntityArg(0);
        var other = new T6HudRig.EntityArg(40);

        // precachevehicle: only while the level initializes (the rig starts after the load).
        g.VehicleDefs.Reset();
        g.level_initializing = 0;
        rig.CheckResult(rig.CallFn(0x00592300, "qrdrone_mp"),
            "error:precacheVehicle must be called before any wait statements in the level script\n", "precachevehicle outside the level script");
        rig.CheckEqual(g.VehicleDefs.Count, 0, "a refused precachevehicle registers nothing");

        g.level_initializing = 1;
        rig.CheckResult(rig.CallFn(0x00592300, "qrdrone_mp"), "none", "precachevehicle(qrdrone_mp)");
        rig.CheckEqual(g.VehicleDefs.Count, 1, "qrdrone_mp is bg_vehicleDefs[0]");
        rig.CheckEqual(g.SV_GetConfigstring(T6VehicleDefs.ConfigstringBase), "qrdrone_mp", "configstring 0xa82 names it");
        rig.Check(g.WeaponRegistry.FindWeaponForName("qrdrone_turret_mp"u8) != 0, "its turret weapon qrdrone_turret_mp is registered");
        rig.CheckResult(rig.CallFn(0x00592300, "QRDRONE_MP"), "none", "precachevehicle again, other case");
        rig.CheckEqual(g.VehicleDefs.Count, 1, "a known def is not registered twice");
        rig.CheckResult(rig.CallFn(0x00592300, "heli_guard_mp"), "none", "precachevehicle(heli_guard_mp)");
        rig.CheckEqual(g.SV_GetConfigstring(T6VehicleDefs.ConfigstringBase + 1), "heli_guard_mp", "configstring 0xa83");
        rig.CheckResult(rig.CallFn(0x00592300, ""), "error:Cannot find vehicle info for []\n", "precachevehicle of an empty name");
        g.level_initializing = 0;

        // isvehicle: an entity object whose vehicle pointer is set; a player is not one.
        rig.CheckResult(rig.CallFn(0x00856230, player), "int:0", "isvehicle(player)");
        rig.CheckResult(rig.CallFn(0x00856230, 5), "int:0", "isvehicle(5)");

        // the queries over a world without vehicles.
        rig.CheckResult(rig.CallFn(0x006ebe70), "int:0", "getnumvehicles");
        rig.CheckResult(rig.CallFn(0x00856280), "int:16", "getmaxvehicles");
        Check(rig, rig.CallFn(0x008421f0), "getvehiclearray()");
        Check(rig, rig.CallFn(0x008421f0, "allies", "axis"), "getvehiclearray(allies, axis)");
        Check(rig, rig.CallFn(0x008421f0, "all"), "getvehiclearray(all)");
        Check(rig, rig.CallFn(0x008421d0), "getvehiclespawnerarray()");
        rig.CheckResult(rig.CallFn(0x008421f0, "bogus"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.",
            "getvehiclearray with an illegal team");

        // getvehicletreadfxarray: the def by name; 32 effect names.
        Check(rig, rig.CallFn(0x00489ff0, "qrdrone_mp"), "getvehicletreadfxarray(qrdrone_mp)");

        // spawnvehicle: a model name that is no model is the parameter error (the entity suites are GVehicleSpawnTests.cs).
        g.TestInitVehicles();
        rig.Check(rig.CallFn(0x00848380, "", "veh_name", "qrdrone_mp", new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 0, 0)).Error
            ?.Contains("SpawnVehicle: Vehicle model name  is not valid.", StringComparison.Ordinal) == true, "spawnvehicle of an empty model name");
    }

    static void Check(T6HudRig rig, T6HudRig.Result r, string what) =>
        rig.Check(r.Error == null && r.Pushed == 1 && r.Value.StartsWith("object", StringComparison.Ordinal), $"{what} returns an array: {r}");
}
