using System.Numerics;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// hud suite "vehicle-heli-flight" (BlackOps2CSharpTests hud <install> <map> vehicle-heli-flight): a script-flown
// helicopter end to end, as maps/mp/killstreaks/_supplydrop flies its care package helicopter: spawnhelicopter, the
// first think, then the script methods the killstreak script calls (setspeed, setyawspeed, setmaxpitchroll,
// settargetyaw, setneargoalnotifydist, setvehgoalpos, by their t6mp handler addresses), server frames (G_RunThink)
// until the "goal" notify, freehelicopter.
// ============================================================================

internal static class GVehicleFlightTests
{
    static Vector3 Vec(T6ServerGame g, uint a) => new(g.mem.F32(a), g.mem.F32(a + 4), g.mem.F32(a + 8));

    [HudSuite("vehicle-heli-flight")]
    static void Flight(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        GVehicleSpawnTests.Prepare(rig);
        rig.ConnectPlayer(2, 1);
        GVehicleSpawnTests.DefInfo? found = null;
        foreach (GVehicleSpawnTests.DefInfo d in GVehicleSpawnTests.Defs(g))
        {
            if (d.Name == "heli_supplydrop_mp")
                found = d;
        }
        rig.Check(found?.Model != null, "heli_supplydrop_mp is a vehicle def of the level with a model");
        if (found is not { Model: not null } def)
            return;

        Vector3 start = new(0, 0, 6000), goal = new(1600, 1200, 6200);
        var r = rig.CallFn(0x008487e0, new T6HudRig.EntityArg(2), new T6HudRig.VectorArg(start.X, start.Y, start.Z), new T6HudRig.VectorArg(0, 0, 0), def.Name, def.Model);
        rig.Check(r.Error == null && r.Pushed == 1, $"spawnhelicopter returns the entity: {r}");
        int number = -1;
        for (int i = 0x3e; i < 0x4e; ++i)
        {
            if (g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0)
                number = i;
        }
        if (number < 0)
        {
            rig.Check(false, "the helicopter entity exists");
            return;
        }
        uint ent = T6GameMemory.Ent(number);
        uint veh = g.mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint phys = veh + VH.phys;
        Console.WriteLine($"vehicle-heli-flight: vehicle flags {g.mem.I32(veh + VH.flags):x}, phys box {Vec(g, phys + VP.mins)} .. {Vec(g, phys + VP.maxs)}, hover radius {g.mem.F32(veh + VH.hover)}");

        var notifies = new List<string>();
        g.VehicleNotifyHook = (_, name, _) => notifies.Add(name);
        try
        {
            // The first server frame after the spawn: Scr_Vehicle_Init.
            g.TestVehRunThink(ent);
            rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x1a, "the first think makes it handler 0x1a");
            // A few idle frames (no goal): VEH_Update; the helicopter stays where it is.
            for (int i = 0; i < 5; ++i)
                g.TestVehRunThink(ent);
            rig.Check(Vector3.Distance(Vec(g, phys + VP.origin), start) < 1.0f, $"an idle helicopter stays in place: {Vec(g, phys + VP.origin)}");

            var self = new T6HudRig.EntityArg(number);
            rig.CheckResult(rig.CallMethod(0x0064a220, self, 40.0f, 20.0f, 20.0f), "none", "setspeed(40, 20, 20)");
            rig.CheckEqual(g.mem.F32(veh + VH.manualSpeed), 40.0f * 17.6f, "setspeed stores inches per second (mph * 17.6)");
            rig.CheckResult(rig.CallMethod(0x00628820, self, 75.0f, 45.0f, 45.0f), "none", "setyawspeed(75, 45, 45)");
            rig.CheckResult(rig.CallMethod(0x004ebc60, self, 15.0f, 15.0f), "none", "setmaxpitchroll(15, 15)");
            rig.CheckResult(rig.CallMethod(0x00405790, self, 37.0f), "none", "settargetyaw(37)");
            rig.CheckResult(rig.CallMethod(0x0047cde0, self, 300.0f), "none", "setneargoalnotifydist(300)");
            rig.CheckResult(rig.CallMethod(0x00641ec0, self, new T6HudRig.VectorArg(goal.X, goal.Y, goal.Z), 1), "int:1", "setvehgoalpos(goal, 1)");
            rig.CheckEqual(g.mem.I32(veh + VH.flags) & 7, 1, "setvehgoalpos makes it a goal-driven vehicle (flags & 7 == 1)");
            rig.CheckEqual(g.mem.I32(veh + VH.moveState), 1, "move state 1");

            float distance = Vector3.Distance(Vec(g, phys + VP.origin), goal);
            float first = distance, peak = 0;
            bool monotonic = true, entityFollows = true;
            int ticks = 0;
            for (; ticks < 2000 && !notifies.Contains("goal"); ++ticks)
            {
                g.TestVehRunThink(ent);
                float now = Vector3.Distance(Vec(g, phys + VP.origin), goal);
                if (now > distance + 0.01f)
                    monotonic = false;
                distance = now;
                peak = MathF.Max(peak, g.mem.F32(veh + VH.speed));
                if (Vec(g, ent + GE.r_currentOrigin) != Vec(g, phys + VP.origin))
                    entityFollows = false;
            }
            rig.Check(notifies.Contains("goal"), $"the helicopter reaches its goal ({first} units) and notifies \"goal\": {ticks} frames, {distance} left");
            rig.Check(monotonic, "the distance to the goal never grows");
            rig.Check(entityFollows, "the entity's origin is the physics origin after every think");
            rig.Check(peak > 0.9f * 40.0f * 17.6f && peak <= 40.0f * 17.6f + 0.01f, $"it cruises at the script speed (704 units per second): peak {peak}");
            float hoverRadius = g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius);
            rig.Check(distance <= MathF.Max(hoverRadius, 2.0f) + 0.01f, $"it arrives inside its hover radius ({hoverRadius}): {distance}");
            rig.CheckEqual(g.mem.I32(veh + VH.moveState), 2, "a helicopter that stops at its goal hovers (move state 2)");
            rig.Check(notifies.IndexOf("near_goal") >= 0 && notifies.IndexOf("near_goal") < notifies.IndexOf("goal"), $"\"near_goal\" before \"goal\": {string.Join(", ", notifies)}");
            // The entity state the clients get.
            rig.CheckEqual((int)g.mem.I16(ent + GE.s_eType), 0xc, "eType 0xc");
            rig.CheckEqual((int)g.mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType), 1, "pos.trType 1 (linear)");
            rig.CheckEqual((int)g.mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType), 1, "apos.trType 1");
            rig.Check(Vec(g, ent + GE.s_pos + (uint)GL.trajectory_t.trBase) == Vec(g, phys + VP.origin), "pos.trBase is the physics origin");
            rig.Check(Vec(g, ent + GE.s_pos + (uint)GL.trajectory_t.trDelta) == Vec(g, phys + VP.vel), "pos.trDelta is the physics velocity");
            rig.Check(Vec(g, ent + GE.s_apos + (uint)GL.trajectory_t.trBase) == Vec(g, ent + GE.r_currentAngles), "apos.trBase is the entity's angles");
            rig.CheckEqual(g.mem.I32(ent + GE.nextthink), g.level_time + 50, "it keeps thinking");
            float yawOff = g.mem.F32(phys + VP.angles + 4) - 37.0f;
            yawOff -= 360.0f * MathF.Round(yawOff / 360.0f);
            rig.Check(MathF.Abs(yawOff) < 1.0f, $"it turned to the target yaw 37 on the way: {g.mem.F32(phys + VP.angles + 4)}");

            // Hovering: more frames without leaving the goal's surroundings.
            for (int i = 0; i < 100; ++i)
                g.TestVehRunThink(ent);
            rig.Check(Vector3.Distance(Vec(g, phys + VP.origin), goal) < 4.0f * MathF.Max(hoverRadius, 2.0f), $"it hovers around the goal: {Vector3.Distance(Vec(g, phys + VP.origin), goal)}");
        }
        finally
        {
            g.VehicleNotifyHook = null;
        }

        rig.CheckResult(rig.CallFn(0x006ebe70), "int:1", "getnumvehicles");
        rig.CheckResult(rig.CallMethod(0x0083c7f0, new T6HudRig.EntityArg(number)), "none", "freehelicopter");
        rig.CheckEqual(g.mem.I32(veh + VH.entNum), 0x3ff, "the vehicle slot is free");
        rig.CheckResult(rig.CallFn(0x006ebe70), "int:0", "getnumvehicles after freehelicopter");
        g.TestVehRunThink(ent);
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x1b, "the freed helicopter has no think");
    }
}
