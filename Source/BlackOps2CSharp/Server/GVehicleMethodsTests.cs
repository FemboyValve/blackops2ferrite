using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// hud suites "vehicle-methods-motion", "vehicle-methods-misc" and "vehicle-methods-seats" (BlackOps2CSharpTests hud
// <install> <map> ...): the vehicle script methods of GVehicleMethods.cs / GVehicleMethodsMisc.cs against the t6mp bodies
// named there. The vehicles are zeroed vehicle_t slots bound to entities (TestAllocVehicle): the methods only read and
// write vehicle_t / entity state. Expected values are the bodies' arithmetic, not the port's output.
// ============================================================================

internal static class GVehicleMethodsTests
{
    const float Mph = 17.6f;

    /// <summary>The name of a loaded VehicleDef whose type is one of <paramref name="types"/> (the first by name).</summary>
    internal static string? DefOfType(T6ServerGame g, params int[] types)
    {
        var z = g.Database.Memory;
        return g.Database.AssetsOfType(XAssetType.VehicleDef)
            .Where(a => !a.IsReference && !a.IsDefault && a.Header != 0 && types.Contains((int)z.U16(a.Header + VD.type)))
            .Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>Entity <paramref name="number"/> as a script_vehicle of the def with a zeroed vehicle_t; the entity and the vehicle_t.</summary>
    internal static (uint Ent, uint Veh) Vehicle(T6HudRig rig, int number, string def)
    {
        T6ServerGame g = rig.Game;
        uint ent = T6GameMemory.Ent(number);
        g.mem.U8(ent + GE.r_inuse) = 1;
        g.mem.I32(ent + GE.s_number) = number;
        g.mem.I32(ent + GE.health) = 100;
        if (number >= g.level_num_entities)
            g.level_num_entities = number + 1;
        uint veh = g.TestAllocVehicle(ent, def);
        g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2 + 2) = (byte)g.mem.I16(veh + VH.defIndex);   // VEH_InitEntity 00464f16
        return (ent, veh);
    }

    static float F(double value) => (float)value;
    static float Ips(float mph) => (float)((double)mph * (double)Mph);
    static string Fl(float value) => "float:" + value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    [HudSuite("vehicle-methods-motion")]
    static void Motion(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var mem = g.mem;
        rig.ConnectPlayer(0, 1);
        string? heliDef = DefOfType(g, 6, 3);
        string? groundDef = DefOfType(g, 0, 1, 2, 4, 5);
        rig.Check(heliDef != null, $"a helicopter / plane VehicleDef is loaded: {heliDef}");
        rig.Check(groundDef != null, $"a ground VehicleDef is loaded: {groundDef}");
        if (heliDef == null || groundDef == null)
            return;
        var (ent, veh) = Vehicle(rig, 62, heliDef);
        var (ground, groundVeh) = Vehicle(rig, 63, groundDef);
        var self = new T6HudRig.EntityArg(62);
        var groundSelf = new T6HudRig.EntityArg(63);
        var z = g.Database.Memory;
        uint def = g.VehicleDefs.Def(mem.I16(veh + VH.defIndex));

        // The prologue: a non-vehicle entity, a hud element.
        rig.CheckResult(rig.CallMethod(0x00533830, new T6HudRig.EntityArg(0)), "error:entity 0 is not a script_vehicle\n", "getspeed on a player");
        rig.CheckResult(rig.CallMethod(0x00533830, new T6HudRig.EntityArg(0, 1)), "error:not an entity", "getspeed on a hud element");

        // ---- setspeed (00869120) ----
        rig.CheckResult(rig.CallMethod(0x0064a220, self, 10.0f), "error:Acceleration/deceleration must be > 0", "setspeed without an acceleration on a fresh vehicle");
        rig.CheckEqual(mem.I32(veh + VH.manualMode), 1, "setspeed: manualMode 1 (stored before the error)");
        rig.CheckEqual(mem.F32(veh + VH.manualSpeed), Ips(10.0f), "setspeed: manualSpeed = mph * 17.6");
        rig.CheckResult(rig.CallMethod(0x0064a220, self, 30.0f, 20.0f), "none", "setspeed(30, 20)");
        rig.CheckEqual(mem.F32(veh + VH.manualSpeed), Ips(30.0f), "manualSpeed 30 mph");
        rig.CheckEqual(mem.F32(veh + VH.manualAccel), Ips(20.0f), "manualAccel 20 mph/s");
        rig.CheckEqual(mem.F32(veh + VH.manualDecel), Ips(20.0f) * 0.5f, "manualDecel defaults to half the acceleration");
        rig.CheckResult(rig.CallMethod(0x0064a220, self, 40.0f, 10.0f, 5.0f), "none", "setspeed(40, 10, 5)");
        rig.CheckEqual(mem.F32(veh + VH.manualDecel), Ips(5.0f), "manualDecel from parameter 2");
        rig.CheckResult(rig.CallMethod(0x0064a220, self, -1.0f, 10.0f, 5.0f), "error:Cannot set negative speed on vehicle", "a negative speed");
        rig.CheckResult(rig.CallMethod(0x0064a220, self, 40.0f, 0.0f, 5.0f), "error:Acceleration/deceleration must be > 0", "a zero acceleration");
        rig.CheckResult(rig.CallMethod(0x0064a220, self, 40.0f, 10.0f, 5.0f), "none", "setspeed again");

        // ---- getspeed / getspeedmph / getgoalspeedmph ----
        mem.F32(veh + VH.speed) = 352.0f;
        rig.CheckResult(rig.CallMethod(0x00533830, self), Fl(352.0f), "getspeed");
        rig.CheckResult(rig.CallMethod(0x006253e0, self), Fl(352.0f * 0.056818184f), "getspeedmph = speed * 0.056818184");
        rig.CheckResult(rig.CallMethod(0x00676d50, self), Fl(Ips(40.0f) * 0.056818184f), "getgoalspeedmph = manualSpeed * 0.056818184");

        // ---- setspeedimmediate (004c9150) ----
        mem.F32(veh + VH.speed) = 0.0f;
        mem.F32(ent + GE.r_currentAngles) = 0.0f;
        mem.F32(ent + GE.r_currentAngles + 4) = 90.0f;
        mem.F32(ent + GE.r_currentAngles + 8) = 0.0f;
        rig.CheckResult(rig.CallMethod(0x004c9150, self, 10.0f, 10.0f), "none", "setspeedimmediate(10, 10) at rest without a goal");
        rig.CheckEqual(mem.F32(veh + VH.speed), Ips(10.0f), "speed = manualSpeed at once");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.bodyVel), Ips(10.0f), "phys.bodyVel[0] = manualSpeed");
        T6View.AngleVectors(new System.Numerics.Vector3(0, 90, 0), out var fwd, out _, out _);
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.vel + 4), fwd.Y * Ips(10.0f), "phys.vel along the entity's forward (yaw 90)");
        mem.F32(veh + VH.speed) = 0.0f;
        mem.F32(veh + VH.goalPosition) = 300.0f;
        mem.F32(veh + VH.goalPosition + 4) = 0.0f;
        mem.F32(veh + VH.goalPosition + 8) = 400.0f;
        for (uint i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentOrigin + i * 4) = 0.0f;
        rig.CheckResult(rig.CallMethod(0x004c9150, self, 10.0f, 10.0f), "none", "setspeedimmediate towards a goal");
        {
            float len = MathF.Sqrt(0.0f * 0.0f + 300.0f * 300.0f + 400.0f * 400.0f), scale = 1.0f / len;
            rig.CheckEqual(mem.F32(veh + VH.phys + VP.vel), 300.0f * scale * Ips(10.0f), "phys.vel[0] = normalized goal direction * speed");
            rig.CheckEqual(mem.F32(veh + VH.phys + VP.vel + 8), 400.0f * scale * Ips(10.0f), "phys.vel[2]");
        }

        // ---- resumespeed / setacceleration / setdeceleration / setairresistance / setvehmaxspeed / getmaxspeed ----
        rig.CheckResult(rig.CallMethod(0x005442c0, self, 3.0f), "none", "resumespeed(3)");
        rig.CheckEqual(mem.I32(veh + VH.manualMode), 2, "resumespeed: manualMode 2");
        rig.CheckEqual(mem.F32(veh + VH.manualAccel), Ips(3.0f), "resumespeed: manualAccel");
        rig.CheckResult(rig.CallMethod(0x005442c0, self, 0.0f), "error:Cannot set negative or zero acceleration on vehicle", "resumespeed(0)");
        rig.CheckResult(rig.CallMethod(0x00546050, self, 7.0f), "none", "setacceleration(7)");
        rig.CheckEqual(mem.F32(veh + VH.manualAccel), Ips(7.0f), "setacceleration");
        rig.CheckResult(rig.CallMethod(0x006dda80, self, 9.0f), "none", "setdeceleration(9)");
        rig.CheckEqual(mem.F32(veh + VH.manualDecel), Ips(9.0f), "setdeceleration");
        rig.CheckResult(rig.CallMethod(0x006b17b0, self, 60.0f), "none", "setairresistance(60)");
        rig.CheckEqual(mem.F32(veh + VH.maxDragSpeed), Ips(60.0f), "setairresistance: maxDragSpeed");
        float defMax = z.F32(def + VD.maxSpeed);
        rig.CheckResult(rig.CallMethod(0x005043a0, self), Fl(defMax), "getmaxspeed without an override is the def's");
        rig.CheckResult(rig.CallMethod(0x00576270, self, 25.0f), "none", "setvehmaxspeed(25)");
        rig.CheckEqual(mem.F32(veh + VH.maxSpeedOverride), Ips(25.0f), "setvehmaxspeed: maxSpeedOverride");
        rig.CheckResult(rig.CallMethod(0x005043a0, self), Fl(Ips(25.0f)), "getmaxspeed is the override");
        rig.CheckResult(rig.CallMethod(0x005043a0, self, 0), Fl(Ips(25.0f)), "getmaxspeed(0) is the override");
        rig.CheckResult(rig.CallMethod(0x005043a0, self, 1), Fl(defMax), "getmaxspeed(1) is the def's");

        // ---- setyawspeed ----
        rig.CheckResult(rig.CallMethod(0x00628820, self, 100.0f, 50.0f), "none", "setyawspeed(100, 50)");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.maxAngleVel + 4), 100.0f, "phys.maxAngleVel[1]");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.yawAccel), 50.0f, "phys.yawAccel");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.yawDecel), 50.0f, "phys.yawDecel defaults to the acceleration");
        rig.CheckResult(rig.CallMethod(0x00628820, self, 100.0f, 50.0f, 25.0f, 0.5f), "none", "setyawspeed(100, 50, 25, 0.5)");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.yawDecel), 25.0f, "phys.yawDecel");
        rig.CheckEqual(mem.F32(veh + VH.yawOverShoot), 0.5f, "yawOverShoot");
        rig.CheckResult(rig.CallMethod(0x00628820, self, 100.0f, 50.0f, 25.0f, 1.5f), "error:Overshoot must be in 0 to 1 range", "an overshoot above 1");
        rig.CheckResult(rig.CallMethod(0x00628820, self, 100.0f, 50.0f, 25.0f, -0.5f), "error:Overshoot must be in 0 to 1 range", "a negative overshoot");
        rig.CheckResult(rig.CallMethod(0x00628820, self, -1.0f, 50.0f), "error:Cannot set negative yaw speed on vehicle", "a negative yaw speed");
        rig.CheckResult(rig.CallMethod(0x00628820, self, 1.0f, -50.0f), "error:Cannot set negative yaw acceleration on vehicle", "a negative yaw acceleration");

        // ---- setmaxpitchroll ----
        rig.CheckResult(rig.CallMethod(0x004ebc60, self, 30.0f, 40.0f), "none", "setmaxpitchroll(30, 40) on an aircraft");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.maxPitchAngle), 30.0f, "phys.maxPitchAngle");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.maxRollAngle), 40.0f, "phys.maxRollAngle");
        rig.CheckResult(rig.CallMethod(0x004ebc60, self, -1.0f, 40.0f), "error:Cannot set negative max pitch", "a negative max pitch");
        rig.CheckResult(rig.CallMethod(0x004ebc60, self, 1.0f, -40.0f), "error:Cannot set negative max roll", "a negative max roll");
        rig.CheckResult(rig.CallMethod(0x004ebc60, groundSelf, 30.0f, 40.0f), "error:Max Pitch Roll only valid for helicopters and planes.", "setmaxpitchroll on a ground vehicle");

        // ---- setturningability / sethoverparams / setjitterparams ----
        rig.CheckResult(rig.CallMethod(0x00525880, self, 0.9f), "none", "setturningability(0.9)");
        rig.CheckEqual(mem.F32(veh + VH.turningAbility), 0.9f, "turningAbility");
        mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed) = -7.0f;
        mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel) = -8.0f;
        rig.CheckResult(rig.CallMethod(0x005bf440, self, 64.0f), "none", "sethoverparams(64)");
        rig.CheckEqual(mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius), 64.0f, "hoverRadius");
        rig.CheckEqual(mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed), -7.0f, "one parameter leaves hoverSpeed");
        rig.CheckResult(rig.CallMethod(0x005bf440, self, 32.0f, 10.0f), "none", "sethoverparams(32, 10)");
        rig.CheckEqual(mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed), 10.0f, "hoverSpeed");
        rig.CheckEqual(mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel), -8.0f, "two parameters leave hoverAccel");
        rig.CheckResult(rig.CallMethod(0x005bf440, self, 32.0f, 10.0f, 5.0f), "none", "sethoverparams(32, 10, 5)");
        rig.CheckEqual(mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel), 5.0f, "hoverAccel");
        mem.I32(veh + VH.jitter + GL.VehicleJitter.jitterEndTime) = 99;
        rig.CheckResult(rig.CallMethod(0x00677e60, self, new T6HudRig.VectorArg(1, 2, 3)), "none", "setjitterparams((1, 2, 3))");
        rig.CheckEqual(mem.F32(veh + VH.jitter + GL.VehicleJitter.jitterOffsetRange + 4), 2.0f, "jitterOffsetRange");
        rig.CheckEqual(mem.I32(veh + VH.jitter + GL.VehicleJitter.jitterPeriodMin), 500, "jitterPeriodMin defaults to 0.5 s");
        rig.CheckEqual(mem.I32(veh + VH.jitter + GL.VehicleJitter.jitterPeriodMax), 1000, "jitterPeriodMax defaults to 1 s");
        rig.CheckEqual(mem.I32(veh + VH.jitter + GL.VehicleJitter.jitterEndTime), 0, "jitterEndTime reset");
        rig.CheckResult(rig.CallMethod(0x00677e60, self, new T6HudRig.VectorArg(1, 2, 3), 0.25f, 2.5f), "none", "setjitterparams with periods");
        rig.CheckEqual(mem.I32(veh + VH.jitter + GL.VehicleJitter.jitterPeriodMin), (int)(0.25f * 1000.0f), "jitterPeriodMin in ms");
        rig.CheckEqual(mem.I32(veh + VH.jitter + GL.VehicleJitter.jitterPeriodMax), (int)(2.5f * 1000.0f), "jitterPeriodMax in ms");

        // ---- setneargoalnotifydist ----
        rig.CheckResult(rig.CallMethod(0x0047cde0, self, 10.0f), "none", "setneargoalnotifydist(10) without a NitrousVehicle");
        rig.CheckEqual(mem.F32(veh + VH.nearGoalNotifyDist), 10.0f, "nearGoalNotifyDist");
        mem.U32(veh + VH.nitrousVehicle) = 0x12345678;
        rig.CheckResult(rig.CallMethod(0x0047cde0, self, 30.0f), "error:SetNearGoalNotifyDist set too small. May not get notify. Must be at least 30", "a small distance on a physics vehicle");
        rig.CheckEqual(mem.F32(veh + VH.nearGoalNotifyDist), 35.0f, "which becomes 35");
        rig.CheckResult(rig.CallMethod(0x0047cde0, self, 31.0f), "none", "31 is accepted");
        mem.U32(veh + VH.nitrousVehicle) = 0;

        // ---- setvehgoalpos / clearvehgoalpos ----
        mem.I32(veh + VH.flags) = 6 | 0x100;
        mem.I32(veh + VH.stopping) = 1;
        rig.CheckResult(rig.CallMethod(0x00641ec0, self, new T6HudRig.VectorArg(100, 200, 300)), "int:1", "setvehgoalpos(pos)");
        rig.CheckEqual(mem.F32(veh + VH.goalPosition + 4), 200.0f, "goalPosition");
        rig.CheckEqual(mem.I32(veh + VH.stopAtGoal), 0, "stopAtGoal defaults to 0");
        rig.CheckEqual(mem.I32(veh + VH.flags), 0x101, "flags = (flags & ~6) | 1");
        rig.CheckEqual(mem.I32(veh + VH.moveState), 1, "moveState MOVE");
        rig.CheckEqual(mem.I32(veh + VH.stopping), 0, "stopping cleared");
        rig.CheckResult(rig.CallMethod(0x00641ec0, self, new T6HudRig.VectorArg(1, 2, 3), 5), "int:1", "setvehgoalpos(pos, 5)");
        rig.CheckEqual(mem.I32(veh + VH.stopAtGoal), 1, "stopAtGoal is a boolean");
        mem.F32(groundVeh + VH.manualSpeed) = 0.0f;
        rig.CheckResult(rig.CallMethod(0x00641ec0, groundSelf, new T6HudRig.VectorArg(1, 2, 3)), "error:Speed and acceleration must not be zero before setting goal pos", "setvehgoalpos without a speed");
        rig.CheckEqual(mem.I32(groundVeh + VH.moveState), 0, "the error leaves the move state");
        string? trap = null;
        try
        {
            rig.CallMethod(0x00641ec0, self, new T6HudRig.VectorArg(1, 2, 3), 1, 1);
        }
        catch (T6GameTrap e)
        {
            trap = $"{e.Address:x8}";
        }
        rig.CheckEqual(trap, "005d84b0", "usePath 1 reaches the custom path search (pending)");
        rig.CheckEqual((int)mem.I16(veh + VH.pathPos + GL.vehicle_pathpos_t.nodeIdx), -1, "usePath resets the path position first");
        mem.I32(veh + VH.flags) = 7;
        rig.CheckResult(rig.CallMethod(0x00598710, self), "none", "clearvehgoalpos()");
        rig.CheckEqual(mem.I32(veh + VH.flags), 1, "flags &= ~6");
        rig.CheckEqual(mem.I32(veh + VH.moveState), 0, "moveState STOP");

        // ---- goal yaw, target yaw, default pitch, path transition time ----
        rig.CheckResult(rig.CallMethod(0x0043bed0, self, 45.0f), "none", "setgoalyaw(45)");
        rig.Check(mem.F32(veh + VH.goalYaw) == 45.0f && mem.I32(veh + VH.hasGoalYaw) == 1, "goalYaw / hasGoalYaw");
        rig.CheckResult(rig.CallMethod(0x00472090, self), "none", "cleargoalyaw()");
        rig.Check(mem.F32(veh + VH.goalYaw) == 0.0f && mem.I32(veh + VH.hasGoalYaw) == 0, "goal yaw cleared");
        rig.CheckResult(rig.CallMethod(0x00405790, self, 135.0f), "none", "settargetyaw(135)");
        rig.Check(mem.F32(veh + VH.targetYaw) == 135.0f && mem.I32(veh + VH.hasTargetYaw) == 1, "targetYaw / hasTargetYaw");
        rig.CheckResult(rig.CallMethod(0x005eb410, self), "none", "cleartargetyaw()");
        rig.Check(mem.F32(veh + VH.targetYaw) == 0.0f && mem.I32(veh + VH.hasTargetYaw) == 0, "target yaw cleared");
        rig.CheckResult(rig.CallMethod(0x00558cd0, self, -12.0f), "none", "setdefaultpitch(-12)");
        rig.Check(mem.F32(veh + VH.defaultPitch) == -12.0f && mem.I32(veh + VH.hasDefaultPitch) == 1, "defaultPitch / hasDefaultPitch");
        rig.CheckResult(rig.CallMethod(0x006595b0, self), "none", "cleardefaultpitch()");
        rig.Check(mem.F32(veh + VH.defaultPitch) == 0.0f && mem.I32(veh + VH.hasDefaultPitch) == 0, "default pitch cleared");
        rig.CheckResult(rig.CallMethod(0x005f4dd0, self, 1.5f), "none", "setpathtransitiontime(1.5)");
        rig.Check(mem.F32(veh + VH.pathTransitionTime) == 1.5f && mem.F32(veh + VH.maxPathTransitionTime) == 1.5f, "pathTransitionTime and its maximum");

        // ---- look-at entity ----
        rig.CheckResult(rig.CallMethod(0x005fbe60, self, new T6HudRig.EntityArg(0)), "none", "setlookatent(player)");
        rig.CheckEqual((int)mem.U16(veh + VH.lookAtEnt), 1, "lookAtEnt handle = entity number + 1");
        rig.CheckResult(rig.CallMethod(0x006b1760, self), "none", "clearlookatent()");
        rig.CheckEqual((int)mem.U16(veh + VH.lookAtEnt), 0, "lookAtEnt released");
        mem.I32(ent + GE.health) = 0;
        rig.CheckResult(rig.CallMethod(0x005fbe60, self, new T6HudRig.EntityArg(0)), "error:Vehicle must have health to control", "setlookatent on a dead vehicle");
        mem.I32(ent + GE.health) = 100;
        mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2) |= 1;
        rig.CheckResult(rig.CallMethod(0x005fbe60, self, new T6HudRig.EntityArg(0)), "error:Can't set target on player's vehicle", "setlookatent on a player-driven vehicle");
        mem.I32(veh + VH.flags) |= 2;
        rig.CheckResult(rig.CallMethod(0x005fbe60, self, new T6HudRig.EntityArg(0)), "none", "... unless it is on a path");
        mem.I32(veh + VH.flags) &= ~2;
        mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2) &= 0xfe;
        rig.CallMethod(0x006b1760, self);

        // ---- cancelaimove / HELI_CancelAIMove ----
        mem.I32(veh + VH.flags) = 7;
        mem.F32(veh + VH.phys + VP.angles) = 10.0f;
        mem.F32(veh + VH.phys + VP.angles + 4) = 90.0f;
        mem.F32(veh + VH.phys + VP.angles + 8) = -20.0f;
        mem.F32(veh + VH.phys + VP.worldTiltVel) = 5.0f;
        rig.CheckResult(rig.CallMethod(0x005bb6a0, self), "none", "cancelaimove()");
        rig.CheckEqual(mem.I32(veh + VH.flags), 6, "flags &= ~1");
        if (z.U16(def + VD.type) == 6)
        {
            T6View.AngleVectors(new System.Numerics.Vector3(0, 90, 0), out var f, out var r, out var u);
            float maxPitch = z.F32(def + VD.maxBodyPitch) > 0 ? z.F32(def + VD.maxBodyPitch) : 1.0f;
            float maxRoll = z.F32(def + VD.maxBodyRoll) > 0 ? z.F32(def + VD.maxBodyRoll) : 1.0f;
            float pitch = 10.0f / maxPitch, roll = -20.0f / maxRoll;
            rig.CheckEqual(mem.F32(veh + VH.phys + VP.worldTilt), (r.X * roll + f.X * pitch) + u.X * 0.0f, "a helicopter's worldTilt[0] from its pitch and roll");
            rig.CheckEqual(mem.F32(veh + VH.phys + VP.worldTilt + 4), (r.Y * roll + f.Y * pitch) + u.Y * 0.0f, "worldTilt[1]");
            rig.CheckEqual(mem.F32(veh + VH.phys + VP.worldTiltVel), 0.0f, "worldTiltVel cleared");
        }
        else
            rig.CheckEqual(mem.F32(veh + VH.phys + VP.worldTiltVel), 5.0f, "a plane keeps its tilt state");

        // ---- physics vectors ----
        rig.CheckResult(rig.CallMethod(0x004d26a0, self, new T6HudRig.VectorArg(1, 2, 3)), "none", "setvehvelocity");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.vel + 8), 3.0f, "phys.vel");
        rig.CheckResult(rig.CallMethod(0x004a06f0, self, new T6HudRig.VectorArg(4, 5, 6)), "none", "setangularvelocity");
        rig.CheckResult(rig.CallMethod(0x00410890, self), "vector:(4, 5, 6)", "getangularvelocity");
        rig.CheckResult(rig.CallMethod(0x0041eff0, self, new T6HudRig.VectorArg(7, 8, 9)), "none", "setphysacceleration");
        rig.CheckResult(rig.CallMethod(0x0059d590, self), "vector:(7, 8, 9)", "getphysacceleration");
        rig.CheckResult(rig.CallMethod(0x006baf70, self, new T6HudRig.VectorArg(1, 2, 3)), "none", "setphysangles");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.prevAngles + 4), 90.0f, "prevAngles = the old angles");
        rig.CheckEqual(mem.F32(veh + VH.phys + VP.angles + 4), 2.0f, "phys.angles");

        // ---- setrotorspeed ----
        uint rotor = ent + GE.s_lerp + GL.LerpEntityState.u + GL.LerpEntityStateVehicle.targetRotorSpeed;
        rig.CheckEqual((int)(rotor - ent), 0x72, "targetRotorSpeed is entity + 0x72 (0047ccde)");
        rig.CheckResult(rig.CallMethod(0x0047cc60, self, 0.5f), "none", "setrotorspeed(0.5)");
        rig.CheckEqual((int)mem.U8(rotor), (int)(0.5f * 255.0f), "half speed");
        rig.CallMethod(0x0047cc60, self, 2.0f);
        rig.CheckEqual((int)mem.U8(rotor), 255, "above 1 is 1");
        rig.CallMethod(0x0047cc60, self, -1.0f);
        rig.CheckEqual((int)mem.U8(rotor), 0, "below 0 is 0");

        // ---- the NitrousVehicle's brake / steering / throttle on a vehicle without one ----
        rig.CheckResult(rig.CallMethod(0x004b7610, self, 1.0f), "error:SetBrake can only be called on nitrous physics vehicles", "setbrake");
        rig.CheckResult(rig.CallMethod(0x00509860, self), "error:GetBrake can only be called on nitrous physics vehicles", "getbrake");
        rig.CheckResult(rig.CallMethod(0x005ffaa0, self), "error:GetHandBrake can only be called on nitrous physics vehicles", "gethandbrake");
        rig.CheckResult(rig.CallMethod(0x00523f70, self), "error:GetScriptBrake can only be called on nitrous physics vehicles", "getscriptbrake");
        rig.CheckResult(rig.CallMethod(0x004f8830, self), "float:0", "getsteering");
        rig.CheckResult(rig.CallMethod(0x004029d0, self), "float:0", "getthrottle");

        // ---- setplanebarrelroll ----
        mem.F32(veh + VH.phys + VP.prevAngles + 4) = 10.0f;
        mem.F32(veh + VH.phys + VP.angles + 4) = 20.0f;
        rig.CheckResult(rig.CallMethod(0x00493b10, self, 2), "none", "setplanebarrelroll(2) while turning one way");
        rig.CheckEqual(mem.I32(veh + VH.numRolls), 2, "numRolls");
        rig.CheckEqual(mem.F32(veh + VH.hasGoalRoll), 1.0f, "hasGoalRoll 1.0");
        rig.CheckEqual(mem.F32(veh + VH.goalRollTime), 2.0f, "goalRollTime defaults to 2");
        rig.CheckEqual(mem.F32(veh + VH.goalRoll), 2.0f * -360.0f, "a negative yaw difference rolls -360 per roll");
        mem.F32(veh + VH.phys + VP.prevAngles + 4) = 30.0f;
        rig.CheckResult(rig.CallMethod(0x00493b10, self, 3, 4.0f), "none", "setplanebarrelroll(3, 4) the other way");
        rig.CheckEqual(mem.F32(veh + VH.goalRollTime), 4.0f, "goalRollTime");
        rig.CheckEqual(mem.F32(veh + VH.goalRoll), 3.0f * 360.0f, "a positive yaw difference rolls +360 per roll");

        // ---- setplanegoalpos: the curve code is a loud trap ----
        trap = null;
        try
        {
            rig.CallMethod(0x0062d440, self, new T6HudRig.VectorArg(1, 2, 3));
        }
        catch (T6GameTrap e)
        {
            trap = $"{e.Address:x8}";
        }
        rig.CheckEqual(trap, "00869240", "setplanegoalpos traps at the curve generator");
        _ = ground;
    }

    [HudSuite("vehicle-methods-misc")]
    static void Misc(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var mem = g.mem;
        rig.ConnectPlayer(0, 1);
        string? heliDef = DefOfType(g, 6, 3);
        string? wheelDef = DefOfType(g, 0);
        rig.Check(heliDef != null, $"a helicopter / plane VehicleDef is loaded: {heliDef}");
        if (heliDef == null)
            return;
        var (ent, veh) = Vehicle(rig, 62, heliDef);
        var self = new T6HudRig.EntityArg(62);
        var z = g.Database.Memory;

        // ---- setvehicletype ----
        if (wheelDef != null)
        {
            int was = g.level_initializing;
            g.level_initializing = 1;
            int wheelIndex = g.VehicleDefs.VEH_GetDefFromName(wheelDef);
            g.level_initializing = was;
            short heliIndex = mem.I16(veh + VH.defIndex);
            rig.CheckResult(rig.CallMethod(0x00536140, self, wheelDef), "none", $"setvehicletype({wheelDef})");
            rig.CheckEqual((int)mem.I16(veh + VH.defIndex), wheelIndex, "veh->defIndex");
            rig.CheckEqual((int)mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2 + 2), wheelIndex, "the entity's def index byte (+0x92)");

            // ---- getwheelsurface on the four wheel def ----
            rig.CheckResult(rig.CallMethod(0x00600b80, self, "front_left"), "string:none", "getwheelsurface(front_left) with no surface");
            mem.I32(veh + VH.phys + VP.wheelSurfType + 3 * 4) = 1;
            rig.CheckResult(rig.CallMethod(0x00600b80, self, "back_right"), "string:" + T6BulletTables.SurfaceTypeNames[1], "getwheelsurface(back_right) names the surface type");
            mem.I32(veh + VH.phys + VP.wheelSurfType + 2 * 4) = 99;
            rig.CheckResult(rig.CallMethod(0x00600b80, self, "back_left"), "string:default", "an unknown surface type is \"default\"");
            rig.CheckResult(rig.CallMethod(0x00600b80, self, "middle_left"), "error:Vehicle has no middle wheels\n", "a four wheel vehicle has no middle wheels");
            rig.CheckResult(rig.CallMethod(0x00600b80, self, "rear_left"),
                "error:Valid wheel names are: [front_left, front_right, back_left, back_right, middle_left, middle_right]\n", "a bad wheel name");
            rig.CallMethod(0x00536140, self, heliDef);
            rig.CheckEqual((int)mem.I16(veh + VH.defIndex), (int)heliIndex, "setvehicletype back");
        }
        rig.CheckResult(rig.CallMethod(0x00600b80, self, "front_left"), $"error:Vehicle type [{heliDef}] has no wheels\n", "getwheelsurface on an aircraft");

        // ---- vehgetmodel / getvehicleowner ----
        rig.CheckResult(rig.CallMethod(0x005b73a0, self), "error:Incorrect usage of GetModelName()", "vehgetmodel without a NitrousVehicle");
        rig.CheckResult(rig.CallMethod(0x006f7480, self), "none", "getvehicleowner without an owner");
        g.EntHandle_SetEnt(ent + GE.r_ownerNum, T6GameMemory.Ent(0));
        var owner = rig.CallMethod(0x006f7480, self);
        rig.Check(owner.Error == null && owner.Pushed == 1 && owner.Value.StartsWith("object", StringComparison.Ordinal), $"getvehicleowner pushes the owner: {owner}");

        // ---- returnplayercontrol: an owned vehicle cancels its AI move; flags &= ~6 ----
        mem.I32(veh + VH.flags) = 7;
        rig.CheckResult(rig.CallMethod(0x006fcb00, self), "none", "returnplayercontrol() of an owned vehicle");
        rig.CheckEqual(mem.I32(veh + VH.flags), 0, "flags: the AI move bit and the path bits cleared");
        g.EntHandle_SetEnt(ent + GE.r_ownerNum, 0);
        mem.I32(veh + VH.flags) = 7;
        rig.CallMethod(0x006fcb00, self);
        rig.CheckEqual(mem.I32(veh + VH.flags), 1, "without an owner only the path bits are cleared");

        // ---- usable ----
        for (uint i = 0; i < 5; ++i)
            mem.I32(veh + VH.boneIndex + GL.VehicleTags.entryPoints + i * 4) = -1;
        mem.I32(veh + VH.boneIndex + GL.VehicleTags.seats) = -1;
        mem.I32(ent + GE.r_contents) = 0x812080;
        rig.CheckResult(rig.CallMethod(0x0043b720, self), "int:0", "isvehicleusable() of a fresh vehicle");
        rig.CheckResult(rig.CallMethod(0x00677120, self), "none", "makevehicleusable()");
        rig.CheckEqual(mem.I32(ent + GE.spawnflags) & 1, 1, "spawnflags bit 1");
        rig.CheckEqual(mem.I32(ent + GE.r_contents), 0x812080 | 0x200000, "contents |= 0x200000");
        rig.CheckResult(rig.CallMethod(0x0043b720, self), "int:1", "isvehicleusable()");
        // Without a server DObj the tag_origin lookup answers -1 (SV_DObjGetBoneIndex): the indices stay -1.
        rig.CheckEqual(mem.I32(veh + VH.boneIndex + GL.VehicleTags.entryPoints), g.TestVehicleBoneIndex(ent, "tag_origin"), "entryPoints[0] = the tag_origin bone");
        rig.CheckEqual(mem.I32(veh + VH.boneIndex + GL.VehicleTags.seats), g.TestVehicleBoneIndex(ent, "tag_origin"), "seats[0] = the tag_origin bone");
        mem.I32(veh + VH.boneIndex + GL.VehicleTags.entryPoints + 8) = 4;
        mem.I32(veh + VH.boneIndex + GL.VehicleTags.entryPoints) = -1;
        mem.I32(veh + VH.boneIndex + GL.VehicleTags.seats) = 7;
        rig.CallMethod(0x00677120, self);
        rig.CheckEqual(mem.I32(veh + VH.boneIndex + GL.VehicleTags.entryPoints), -1, "an existing entry point tag leaves entryPoints[0]");
        rig.CheckEqual(mem.I32(veh + VH.boneIndex + GL.VehicleTags.seats), 7, "an existing driver seat tag stays");
        rig.CheckResult(rig.CallMethod(0x0052ddb0, self), "none", "makevehicleunusable()");
        rig.CheckEqual(mem.I32(ent + GE.spawnflags) & 1, 0, "spawnflags bit 1 cleared");
        rig.CheckEqual(mem.I32(ent + GE.r_contents), 0x812080, "contents bit cleared");

        // ---- look-at text, mantle ----
        rig.CheckResult(rig.CallMethod(0x0059f180, self, "hello"), "none", "setvehiclelookattext(\"hello\")");
        rig.CheckEqual(g.TestScriptString(mem.U16(veh + VH.lookAtText0)), "hello", "lookAtText0");
        rig.CheckResult(rig.CallMethod(0x0059f180, self, "hello", "plain"), "error:type string is not a localized string", "a second parameter must be a localized string");
        rig.CheckResult(rig.CallMethod(0x0051aee0, self, 1), "none", "setmantleenabled(1)");
        rig.CheckEqual(mem.I32(veh + VH.flags) & 0x10, 0x10, "flags bit 0x10");
        rig.CallMethod(0x0051aee0, self, 0);
        rig.CheckEqual(mem.I32(veh + VH.flags) & 0x10, 0, "flags bit 0x10 cleared");

        // ---- avoidance ----
        mem.U8(ent + (uint)GL.gentity_t.avoidHandle) = T6Avoidance.Invalid;
        mem.F32(veh + VH.phys + VP.mins) = -40.0f;
        mem.F32(veh + VH.phys + VP.maxs) = 30.0f;
        mem.F32(veh + VH.phys + VP.mins + 4) = -10.0f;
        mem.F32(veh + VH.phys + VP.maxs + 4) = 20.0f;
        rig.CheckResult(rig.CallMethod(0x00664fd0, self), "int:0", "getvehicleavoidance() off");
        rig.CheckResult(rig.CallMethod(0x004154f0, self, 1), "none", "setvehicleavoidance(1)");
        rig.CheckResult(rig.CallMethod(0x00664fd0, self), "int:1", "getvehicleavoidance() on");
        byte handle = mem.U8(ent + (uint)GL.gentity_t.avoidHandle);
        if (g.TestAvoidAgent(handle) is T6Avoidance.Agent agent)
        {
            rig.CheckEqual(agent.Radius, 40.0f, "the agent's radius is the widest horizontal extent (above 15)");
            rig.CheckEqual(agent.MaxSpeed, z.F32(g.VehicleDefs.Def(mem.I16(veh + VH.defIndex)) + VD.maxSpeed), "its max speed the def's");
            rig.CheckEqual(agent.Flags & 1, 1, "stubborn");
            rig.CheckEqual(agent.Entity, 62, "bound to the entity");
            rig.CallMethod(0x004154f0, self, 1, 77.0f, 3);
            rig.CheckEqual(agent.Radius, 77.0f, "parameter 1 sets the radius");
            rig.CheckEqual(agent.Priority, 3, "parameter 2 sets the priority");
            rig.CheckEqual(mem.U8(ent + (uint)GL.gentity_t.avoidHandle), handle, "an existing handle is kept");
        }
        else
            rig.Check(handle == T6Avoidance.Invalid && !g.TestAvoidEnabled, "without g_avoidEnabled no handle is allocated");
        rig.CheckResult(rig.CallMethod(0x004154f0, self, 0), "none", "setvehicleavoidance(0)");
        rig.CheckEqual((int)mem.U8(ent + (uint)GL.gentity_t.avoidHandle), (int)T6Avoidance.Invalid, "the handle is freed");
        rig.CheckEqual(mem.I32(veh + VH.flags) & 8, 0, "flags bit 8 cleared");
        rig.CheckEqual(g.VEH_GetPhysRadius(veh + VH.phys), 40.0f, "0053a750: the widest of |mins| / |maxs| in x and y");

        // ---- makesentient ----
        g.TestInitializeSentientPool();
        mem.I32(veh + VH.team) = 2;
        rig.CheckResult(rig.CallMethod(0x00579fb0, self), "none", "makesentient()");
        uint sentient = mem.U32(ent + (uint)GL.gentity_t.sentient);
        rig.Check(sentient != 0 && mem.U32(veh + VH.sentient) == sentient, "veh->sentient is the entity's new sentient");
        rig.CheckEqual(mem.I32(sentient + 4), 2, "the sentient takes the vehicle's team");
        rig.CheckEqual(mem.F32(veh + 0x1264), 0.574f, "sight.fovDot");
        rig.CheckEqual(mem.F32(veh + 0x132c), 0.819f, "sight.fovDotBusy");
        rig.CheckEqual(mem.F32(veh + 0x1268), 8192.0f * 8192.0f, "sight.fMaxSightDistSqrd");
        rig.CheckEqual(mem.I32(veh + 0x1330), 100, "sight.latency");

        // ---- setviewclamp(player [, right, left, top, bottom]) ----
        uint client = T6GameMemory.Client(0);
        uint clamp = client + 0x5700;
        mem.F32(clamp + 0x14) = -30.0f;
        mem.F32(clamp + 0x2c) = 31.0f;
        mem.F32(clamp + 0x10) = -32.0f;
        mem.F32(clamp + 0x28) = 33.0f;
        rig.CheckResult(rig.CallMethod(0x00586040, self, new T6HudRig.EntityArg(0), 45.0f, 200.0f, -5.0f, 60.0f), "none", "setviewclamp(player, 45, 200, -5, 60)");
        rig.CheckEqual(mem.F32(clamp + 0x14), -45.0f, "right arc: the minimum yaw goal, negated");
        rig.CheckEqual(mem.F32(clamp + 0x2c), 180.0f, "left arc limited to 180");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(mem.F32(clamp + 0x10)), 0x80000000u, "a negative top arc is 0, stored negated (-0.0)");
        rig.CheckEqual(mem.F32(clamp + 0x28), 60.0f, "bottom arc");
        rig.CheckResult(rig.CallMethod(0x00586040, self, new T6HudRig.EntityArg(0)), "none", "setviewclamp(player) re-applies the current goals");
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(mem.F32(clamp + 0x14)), 0x80000000u, "the current (negative) right goal read as an arc is 0");
        rig.CheckEqual(mem.F32(clamp + 0x2c), 180.0f, "the left goal stays");
        rig.CheckResult(rig.CallMethod(0x00586040, self, self), "none", "setviewclamp(non-player) does nothing");

        // ---- resetviewclamp ----
        rig.CheckResult(rig.CallMethod(0x005890a0, self, new T6HudRig.EntityArg(0)), "error:ResetViewClamp: Player not on vehicle.", "resetviewclamp of a player outside the vehicle");
        rig.CheckResult(rig.CallMethod(0x005890a0, self, self), "none", "resetviewclamp(non-player) does nothing");

        // ---- helicopter height lock ----
        rig.CheckResult(rig.CallMethod(0x0083c810, self, 1), "none", "setheliheightlock(1)");
        rig.CheckEqual(mem.U16(ent + GL.gentity_t.s + GL.entityState_s.un2) & 2, 2, "s.un2 bit 2");
        rig.CallMethod(0x0083c810, self, 0);
        rig.CheckEqual(mem.U16(ent + GL.gentity_t.s + GL.entityState_s.un2) & 2, 0, "s.un2 bit 2 cleared");
        // The level's height lock patches (GVehicleHeightLock.cs): the methods read them; an entity far outside every patch
        // is in none, a point's lock height is a float, an unknown patch name enables nothing.
        rig.Check(g.TestSpawnHeliHeightLocks() >= 0, "the level's heli_height_lock entities are parsed");
        rig.Check(rig.CallMethod(0x0083c9c0, self, new T6HudRig.VectorArg(1, 2, 3)).Value.StartsWith("float:", StringComparison.Ordinal), "getheliheightlockheight pushes a height");
        float keepX = mem.F32(ent + GE.r_currentOrigin);
        mem.F32(ent + GE.r_currentOrigin) = 1.0e6f;
        rig.CheckResult(rig.CallMethod(0x0083c850, self), "int:0", "isinsideheliheightlock outside every patch");
        rig.CheckResult(rig.CallMethod(0x00858d70, self), "int:0", "isinsideheightlock outside every patch");
        mem.F32(ent + GE.r_currentOrigin) = keepX;
        rig.CheckResult(rig.CallFn(0x006bbe80, "no_such_patch", 1), "none", "setheliheightpatchenabled of an unknown patch name");

        // ---- the methods that are loud traps ----
        foreach (var (address, name) in new (uint, string)[]
        {
            (0x00674d50, "getvehicleavoidancenodes"),
        })
        {
            bool trapped = false;
            try
            {
                rig.CallMethod(address, self);
            }
            catch (T6GameTrap)
            {
                trapped = true;
            }
            rig.Check(trapped, $"{name} is a loud trap");
        }
    }

    [HudSuite("vehicle-methods-seats")]
    static void Seats(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var mem = g.mem;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(3, 2);
        var z = g.Database.Memory;
        string? defName = g.Database.AssetsOfType(XAssetType.VehicleDef)
            .Where(a => !a.IsReference && !a.IsDefault && a.Header != 0)
            .OrderByDescending(a => z.I32(a.Header + VD.numberOfGunners)).ThenBy(a => a.Name, StringComparer.Ordinal).Select(a => a.Name).FirstOrDefault();
        rig.Check(defName != null, $"a VehicleDef is loaded: {defName}");
        if (defName == null)
            return;
        var (ent, veh) = Vehicle(rig, 62, defName);
        var self = new T6HudRig.EntityArg(62);
        uint def = g.VehicleDefs.Def(mem.I16(veh + VH.defIndex));
        int drivable = z.I32(def + VD.isDrivable), remote = z.I32(def + VD.remoteControl), gunners = z.I32(def + VD.numberOfGunners),
            seats = z.I32(def + VD.numberOfSeats), drivenGun = z.I32(def + VD.driverControlledGunPos);

        // VEH_IsSeatPresent (00571020) against the def.
        for (int seat = 0; seat < 11; ++seat)
        {
            bool expected = seat < 1 ? drivable != 0 || remote != 0
                : seat < gunners + 1 ? drivenGun + 1 != seat
                : seat >= 5 && seat < seats - drivable - gunners + 5;
            rig.CheckEqual(g.VEH_IsSeatPresent(ent, seat, 0), expected, $"VEH_IsSeatPresent({defName}, {seat})");
        }
        int first = Enumerable.Range(0, 11).FirstOrDefault(s => g.VEH_IsSeatPresent(ent, s, 0), -1);
        rig.Check(first >= 0, $"{defName} has a seat ({first})");

        // An empty vehicle.
        rig.CheckEqual(g.VEH_IsOccupied(ent), false, "VEH_IsOccupied of an empty vehicle");
        var none = rig.CallMethod(0x007056e0, self);
        rig.Check(none.Error == null && none.Pushed == 1 && none.Value.StartsWith("object", StringComparison.Ordinal), $"getvehoccupants() is an array: {none}");
        rig.CheckResult(rig.CallMethod(0x00542910, self, 0), "none", "getseatoccupant(0) of an empty seat");
        rig.CheckResult(rig.CallMethod(0x0040c270, self, new T6HudRig.EntityArg(0)), "none", "getoccupantseat(player) outside the vehicle");
        rig.CheckEqual(g.VEH_GetSeatPlayerOccupies(T6GameMemory.Ent(0), T6GameMemory.Ent(3)), -1, "VEH_GetSeatPlayerOccupies on a non-vehicle is -1");

        if (first >= 0)
        {
            // A player in the first present seat.
            mem.I32(veh + VH.seats + (uint)first * 4) = 3;
            rig.CheckEqual(g.VEH_IsOccupied(ent), true, "VEH_IsOccupied with a player in a seat");
            rig.CheckEqual(g.VEH_GetSeatPlayerOccupies(ent, T6GameMemory.Ent(3)), first, "VEH_GetSeatPlayerOccupies");
            rig.CheckResult(rig.CallMethod(0x0040c270, self, new T6HudRig.EntityArg(3)), $"int:{first}", "getoccupantseat(player)");
            var occupant = rig.CallMethod(0x00542910, self, first);
            rig.Check(occupant.Error == null && occupant.Pushed == 1 && occupant.Value.StartsWith("object", StringComparison.Ordinal), $"getseatoccupant pushes the player: {occupant}");
            rig.CheckEqual(g.VEH_GetSeatOccupantEntityOfEnt(ent, first), T6GameMemory.Ent(3), "VEH_GetSeatOccupantEntity");
            rig.CheckResult(rig.CallMethod(0x00569270, self, first), "error:SetSeatOccupied already has an occupant so you can't call set occupied.", "setseatoccupied on a taken seat");
            rig.CheckResult(rig.CallMethod(0x00569270, self, first, 0), "error:SetSeatOccupied is either occupied by a player or not set occupied by the script.", "releasing a player's seat");
            mem.I32(veh + VH.seats + (uint)first * 4) = 0x3ff;

            // The script's own occupancy.
            rig.CheckResult(rig.CallMethod(0x00569270, self, first), "none", "setseatoccupied(seat)");
            rig.CheckEqual(mem.I32(veh + VH.seats + (uint)first * 4), 0x3fe, "the seat holds 0x3fe");
            rig.CheckEqual(g.VEH_IsOccupied(ent), true, "a script-occupied seat counts as occupied");
            rig.CheckEqual(g.VEH_GetSeatOccupantEntityOfEnt(ent, first), 0u, "but has no occupant entity");
            rig.CheckResult(rig.CallMethod(0x00569270, self, first, 0), "none", "setseatoccupied(seat, 0)");
            rig.CheckEqual(mem.I32(veh + VH.seats + (uint)first * 4), 0x3ff, "the seat is empty again");
            rig.CheckResult(rig.CallMethod(0x00569270, self, first, 0), "error:SetSeatOccupied is either occupied by a player or not set occupied by the script.", "releasing an empty seat");
        }
        _ = ent;
    }
}
