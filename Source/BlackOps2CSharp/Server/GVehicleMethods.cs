using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VHV = T6.Game.GL.VehicleHover;
using VJ = T6.Game.GL.VehicleJitter;
using VP = T6.Game.GL.vehicle_physic_t;
using VPP = T6.Game.GL.vehicle_pathpos_t;

namespace T6.Game;

// ============================================================================
// The vehicle script methods that set or read a vehicle's motion state (Docs/T6VehiclePort.md, group 4): the speed,
// goal, yaw, hover, jitter and physics setters / getters of scriptvehicle_methods (t6mp 00c771e0) and
// helicopter_methods (00c74b18), under their t6mp handler addresses and transcribed from the t6mp bodies (the dedicated
// server's Vehicle\g_vehicle_script_cmd.cpp names them CMD_VEH_*). The seat, use, avoidance, view clamp and helicopter
// methods are in GVehicleMethodsMisc.cs; the vehicle script fields in GVehicleFields.cs.
//
// Every method starts with the script_vehicle prologue (00558d70 inlined: a class other than 0 is the object error
// "not an entity", then 00868f80). A method that branches on veh->nitrousVehicle (vehicle_t +0x76c) is ported for a
// vehicle without one; the Nitrous arm is a loud trap until the wheeled physics exist (group 6).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Miles per hour to inches per second (t6mp 00bccbe4: 17.6f).</summary>
    const float VehicleMphToIps = 17.6f;

    /// <summary>Inches per second to miles per hour (t6mp 00c1a15c: 0.056818184f).</summary>
    const float VehicleIpsToMph = 0.056818184f;

    // vehicle_t.phys members (vehicle_t +0x1b0).
    const uint VehPhysOrigin = VH.phys + VP.origin, VehPhysAngles = VH.phys + VP.angles, VehPhysPrevAngles = VH.phys + VP.prevAngles,
        VehPhysMaxAngleVel = VH.phys + VP.maxAngleVel, VehPhysYawAccel = VH.phys + VP.yawAccel, VehPhysYawDecel = VH.phys + VP.yawDecel,
        VehPhysMins = VH.phys + VP.mins, VehPhysMaxs = VH.phys + VP.maxs, VehPhysVel = VH.phys + VP.vel, VehPhysBodyVel = VH.phys + VP.bodyVel,
        VehPhysRotVel = VH.phys + VP.rotVel, VehPhysAccel = VH.phys + VP.accel, VehPhysMaxPitchAngle = VH.phys + VP.maxPitchAngle,
        VehPhysMaxRollAngle = VH.phys + VP.maxRollAngle, VehPhysWheelSurfType = VH.phys + VP.wheelSurfType,
        VehPhysWorldTilt = VH.phys + VP.worldTilt, VehPhysWorldTiltVel = VH.phys + VP.worldTiltVel;

    /// <summary>Scr_GetFloat(index) * 17.6f as the x87 code computes it (fmul dword ptr [00bccbe4], fstp dword): the product
    /// of two floats is exact in a double, so one rounding to float, as in retail.</summary>
    float ScrGetMphAsIps(uint index) => (float)(GscVm.Scr_GetFloat(inst, index) * (double)VehicleMphToIps);

    Exception NitrousArm(uint address, string what) =>
        Trap(address, $"{what}: the vehicle has a NitrousVehicle (the wheeled physics, group 6, are not ported)");

    void RegisterVehicleMethods()
    {
        // ---- path ----
        Method(0x0066c4f0, (g, e) => g.CMD_VEH_AttachPath(e));                                   // attachpath
        Method(0x0064edb0, (g, e) => g.CMD_VEH_StartPath(e));                                    // startpath

        // ---- speed ----
        Method(0x0064a220, (g, e) => g.CMD_VEH_Script_SetSpeed(g.ScriptVehicleOfEntref(e)));     // setspeed
        Method(0x004c9150, (g, e) => g.CMD_VEH_SetSpeedImmediate(e));                            // setspeedimmediate
        // 00533830 getspeed(): veh->speed (+0x4f4). 006253e0 getspeedmph(): * 0.056818184f. 00676d50 getgoalspeedmph():
        // veh->manualSpeed (+0x4e8) * 0.056818184f.
        Method(0x00533830, (g, e) => GscVm.Scr_AddFloat(g.inst, g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.speed)));
        Method(0x006253e0, (g, e) => GscVm.Scr_AddFloat(g.inst, g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.speed) * VehicleIpsToMph));
        Method(0x00676d50, (g, e) => GscVm.Scr_AddFloat(g.inst, g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.manualSpeed) * VehicleIpsToMph));
        Method(0x005442c0, (g, e) => g.CMD_VEH_ResumeSpeed(e));                                  // resumespeed
        // 00546050 setacceleration(mph/s): veh->manualAccel (+0x4ec). 006dda80 setdeceleration(mph/s): veh->manualDecel (+0x4f0).
        Method(0x00546050, (g, e) => g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.manualAccel) = g.ScrGetMphAsIps(0));
        Method(0x006dda80, (g, e) => g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.manualDecel) = g.ScrGetMphAsIps(0));
        Method(0x00576270, (g, e) => g.CMD_VEH_SetVehMaxSpeed(e));                               // setvehmaxspeed
        Method(0x005043a0, (g, e) => g.CMD_VEH_GetMaxSpeed(e));                                  // getmaxspeed
        // 006b17b0 setairresistance(mph): veh->maxDragSpeed (+0x4fc).
        Method(0x006b17b0, (g, e) => g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.maxDragSpeed) = g.ScrGetMphAsIps(0));

        // ---- turning, hover, jitter ----
        Method(0x00628820, (g, e) => g.CMD_VEH_SetYawSpeed(e));                                  // setyawspeed
        Method(0x004ebc60, (g, e) => g.CMD_VEH_SetMaxPitchRoll(e));                              // setmaxpitchroll
        // 00525880 setturningability(value): veh->turningAbility (+0x500).
        Method(0x00525880, (g, e) => g.mem.F32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.turningAbility) = (float)GscVm.Scr_GetFloat(g.inst, 0));
        Method(0x005bf440, (g, e) => g.CMD_VEH_SetHoverParams(e));                               // sethoverparams
        Method(0x00677e60, (g, e) => g.CMD_VEH_SetJitterParams(e));                              // setjitterparams

        // ---- goals ----
        Method(0x0047cde0, (g, e) => g.CMD_VEH_NearGoalNotifyDist(e));                           // setneargoalnotifydist
        Method(0x00641ec0, (g, e) => g.CMD_VEH_SetGoalPos(e));                                   // setvehgoalpos
        Method(0x00598710, (g, e) => g.CMD_VEH_ClearGoalPos(e));                                 // clearvehgoalpos
        // 0043bed0 setgoalyaw(yaw): veh->goalYaw (+0x548), hasGoalYaw (+0x50c) = 1. 00472090 cleargoalyaw(): both 0.
        Method(0x0043bed0, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VH.goalYaw) = (float)GscVm.Scr_GetFloat(g.inst, 0);
            g.mem.I32(veh + VH.hasGoalYaw) = 1;
        });
        Method(0x00472090, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VH.goalYaw) = 0.0f;
            g.mem.I32(veh + VH.hasGoalYaw) = 0;
        });
        // 00405790 settargetyaw(yaw): veh->targetYaw (+0x538), hasTargetYaw (+0x508) = 1. 005eb410 cleartargetyaw(): both 0.
        Method(0x00405790, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VH.targetYaw) = (float)GscVm.Scr_GetFloat(g.inst, 0);
            g.mem.I32(veh + VH.hasTargetYaw) = 1;
        });
        Method(0x005eb410, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VH.targetYaw) = 0.0f;
            g.mem.I32(veh + VH.hasTargetYaw) = 0;
        });
        Method(0x005fbe60, (g, e) => g.CMD_VEH_SetLookAtEnt(e));                                 // setlookatent
        // 006b1760 clearlookatent(): veh->lookAtEnt (+0x51c) released (EntHandle::setEnt 004b6280).
        Method(0x006b1760, (g, e) => g.EntHandle_SetEnt(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.lookAtEnt, 0));
        Method(0x005bb6a0, (g, e) => g.CMD_VEH_CancelAIMove(e));                                 // cancelaimove
        // 00558cd0 setdefaultpitch(pitch): veh->defaultPitch (+0x57c), hasDefaultPitch (+0x578) = 1. 006595b0 cleardefaultpitch().
        Method(0x00558cd0, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VH.defaultPitch) = (float)GscVm.Scr_GetFloat(g.inst, 0);
            g.mem.I32(veh + VH.hasDefaultPitch) = 1;
        });
        Method(0x006595b0, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VH.defaultPitch) = 0.0f;
            g.mem.I32(veh + VH.hasDefaultPitch) = 0;
        });
        // 005f4dd0 setpathtransitiontime(seconds): veh->pathTransitionTime (+0x558) and maxPathTransitionTime (+0x55c).
        Method(0x005f4dd0, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            float time = (float)GscVm.Scr_GetFloat(g.inst, 0);
            g.mem.F32(veh + VH.pathTransitionTime) = time;
            g.mem.F32(veh + VH.maxPathTransitionTime) = time;
        });
        Method(0x0062d440, (g, e) => g.CMD_VEH_SetPlaneGoalPos(e));                              // setplanegoalpos
        Method(0x00493b10, (g, e) => g.CMD_VEH_SetPlaneBarrelRoll(e));                           // setplanebarrelroll

        // ---- physics state ----
        // 004d26a0 setvehvelocity(vec): phys.vel (+0x20c). 004a06f0 setangularvelocity(vec) / 00410890 getangularvelocity():
        // phys.rotVel (+0x224). 0041eff0 setphysacceleration(vec) / 0059d590 getphysacceleration(): phys.accel (+0x230).
        Method(0x004d26a0, (g, e) => g.ScrGetVectorInto(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VehPhysVel));
        Method(0x004a06f0, (g, e) => g.ScrGetVectorInto(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VehPhysRotVel));
        Method(0x00410890, (g, e) => g.ScrAddVectorFrom(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VehPhysRotVel));
        Method(0x0041eff0, (g, e) => g.ScrGetVectorInto(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VehPhysAccel));
        Method(0x0059d590, (g, e) => g.ScrAddVectorFrom(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VehPhysAccel));
        // 006baf70 setphysangles(angles): phys.prevAngles (+0x1d4) = phys.angles (+0x1c8), then the parameter into phys.angles
        // (the copy runs before Scr_GetVector: a bad parameter leaves prevAngles written).
        Method(0x006baf70, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            g.mem.F32(veh + VehPhysPrevAngles) = g.mem.F32(veh + VehPhysAngles);
            g.mem.F32(veh + VehPhysPrevAngles + 4) = g.mem.F32(veh + VehPhysAngles + 4);
            g.mem.F32(veh + VehPhysPrevAngles + 8) = g.mem.F32(veh + VehPhysAngles + 8);
            g.ScrGetVectorInto(veh + VehPhysAngles);
        });
        Method(0x0047cc60, (g, e) => g.CMD_VEH_SetRotorSpeed(e));                                // setrotorspeed

        // ---- brakes, steering, throttle: the NitrousVehicle's ----
        Method(0x004b7610, (g, e) => g.CMD_VEH_NitrousOnly(e, 0x004b7610, "SetBrake", readsParam: true));
        Method(0x00509860, (g, e) => g.CMD_VEH_NitrousOnly(e, 0x00509860, "GetBrake", readsParam: false));
        Method(0x005ffaa0, (g, e) => g.CMD_VEH_NitrousOnly(e, 0x005ffaa0, "GetHandBrake", readsParam: false));
        Method(0x00523f70, (g, e) => g.CMD_VEH_NitrousOnly(e, 0x00523f70, "GetScriptBrake", readsParam: false));
        // 004f8830 getsteering() / 004029d0 getthrottle(): 0 without a NitrousVehicle (m_steer / m_steer_max; m_throttle).
        Method(0x004f8830, (g, e) => g.CMD_VEH_NitrousOrZero(e, 0x004f8830, "getsteering"));
        Method(0x004029d0, (g, e) => g.CMD_VEH_NitrousOrZero(e, 0x004029d0, "getthrottle"));

        RegisterVehiclePathOffsetMethods();
        RegisterVehicleMiscMethods();                                                           // GVehicleMethodsMisc.cs
    }

    /// <summary>Scr_GetVector(0) (006be970) straight into three floats of game memory.</summary>
    void ScrGetVectorInto(uint address)
    {
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, v);
        mem.F32(address) = v[0];
        mem.F32(address + 4) = v[1];
        mem.F32(address + 8) = v[2];
    }

    /// <summary>Scr_AddVector (0052c450) of three floats of game memory.</summary>
    void ScrAddVectorFrom(uint address)
    {
        Span<float> v = [mem.F32(address), mem.F32(address + 4), mem.F32(address + 8)];
        GscVm.Scr_AddVector(inst, v);
    }

    // ===== t6mp 0066c4f0: CMD_VEH_AttachPath (server 0061fcd0): attachpath(node) =====
    // Sets up pathPos at the vehicle node (classnum 3), clears VEH_FLAG_PATH_GOAL and hasTargetYaw; without a path
    // transition teleports the vehicle onto the node pose and saves prevPose; resets wheels, ground-plants wheeled/tank
    // vehicles, applies position and saves prevPose.
    void CMD_VEH_AttachPath(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        uint phys = veh + VH.phys;
        short nodeIdx = VehicleNodeParam(0);
        G_VehSetUpPathPos(veh + VH.pathPos, nodeIdx);
        mem.I32(veh + VH.flags) &= ~VEH_FLAG_PATH_GOAL;
        bool noTransition = mem.F32(veh + VH.pathTransitionTime) == 0.0f;
        mem.I32(veh + VH.hasTargetYaw) = 0;
        if (noTransition)
        {
            for (uint i = 0; i < 3; ++i)
            {
                mem.F32(phys + VP.origin + i * 4) = mem.F32(veh + VH.pathPos + VPP.origin + i * 4);
                mem.F32(phys + VP.angles + i * 4) = mem.F32(veh + VH.pathPos + VPP.angles + i * 4);
            }
            Span<float> origin = [mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8)];
            Span<float> angles = [mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)];
            Span<float> vel = [mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8)];
            VEH_Teleport(ent, origin, angles, vel);
            VehCopyPrevPose(phys);
        }
        VEH_ResetWheels(ent, phys);
        if (VehDefType(def) is VEH_TYPE_WHEELS_4 or VEH_TYPE_TANK)
            VEH_GroundPlant(ent, phys, 0);
        VEH_SetPositionFromPhys(ent);
        VehCopyPrevPose(phys);
    }

    // ===== t6mp 0064edb0: CMD_VEH_StartPath (server 006200c0): startpath() =====
    // Requires an attached node (pathPos.nodeIdx >= 0) and (if isNitrous) an active NitrousVehicle; sets VEH_FLAG_ON_PATH
    // and initializes pathTransitionOffset / pathTransitionAngleOffset when pathTransitionTime != 0.
    void CMD_VEH_StartPath(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        if (mem.I16(veh + VH.pathPos + VPP.nodeIdx) < 0)
            GscVm.Scr_Error(inst, "Can't start path on a vehicle that hasn't been attached", false);
        if (Database.Memory.I32(def + VD.isNitrous) != 0 && mem.U32(veh + VH.nitrousVehicle) == 0)
            GscVm.Scr_Error(inst, "Can't start physics vehicles on path until the physics is setup", false);
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x0064edb0, "startpath");
        mem.I32(veh + VH.flags) |= VEH_FLAG_ON_PATH;
        if (mem.F32(veh + VH.pathTransitionTime) != 0.0f)
        {
            for (uint i = 0; i < 3; ++i)
            {
                mem.F32(veh + VH.pathTransitionOffset + i * 4) =
                    mem.F32(veh + VehPhysOrigin + i * 4) - mem.F32(veh + VH.pathPos + VPP.origin + i * 4);
                mem.F32(veh + VH.pathTransitionAngleOffset + i * 4) =
                    VehAngleNormalize180(mem.F32(veh + VehPhysAngles + i * 4) - mem.F32(veh + VH.pathPos + VPP.angles + i * 4));
            }
        }
    }

    // ===== t6mp 00869120: CMD_VEH_Script_SetSpeed(ent in eax) (server 00621000): setspeed(mph [, accel [, decel]]) =====
    // manualMode (+0x4e4) = 1; manualSpeed (+0x4e8) = parameter 0 in inches per second (a NitrousVehicle takes it too); a
    // negative speed on a vehicle without an AI path (pathPos.aiPath, +0x130) is the parameter error "Cannot set negative
    // speed on vehicle"; manualAccel (+0x4ec) = parameter 1 when there is one; manualDecel (+0x4f0) = parameter 2, else
    // half the acceleration; an acceleration or deceleration that is not positive is the parameter error
    // "Acceleration/deceleration must be > 0" on parameter 1.
    void CMD_VEH_Script_SetSpeed(uint ent)
    {
        uint veh = VehicleOf(ent);
        mem.I32(veh + VH.manualMode) = 1;
        float speed = ScrGetMphAsIps(0);
        mem.F32(veh + VH.manualSpeed) = speed;
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x00869158, "setspeed");
        if (0.0f > mem.F32(veh + VH.manualSpeed) && mem.U32(veh + VH.pathPos + VPP.aiPath) == 0)
        {
            GscVm.Scr_ParamError(inst, 0, "Cannot set negative speed on vehicle");              // 0086917b
            mem.F32(veh + VH.manualSpeed) = 0.0f;
        }
        if (GscVm.Scr_GetNumParam(inst) > 1)
            mem.F32(veh + VH.manualAccel) = ScrGetMphAsIps(1);
        if (GscVm.Scr_GetNumParam(inst) > 2)
            mem.F32(veh + VH.manualDecel) = ScrGetMphAsIps(2);
        else
            mem.F32(veh + VH.manualDecel) = mem.F32(veh + VH.manualAccel) * 0.5f;
        if (0.0f >= mem.F32(veh + VH.manualAccel) || 0.0f >= mem.F32(veh + VH.manualDecel))
        {
            GscVm.Scr_ParamError(inst, 1, "Acceleration/deceleration must be > 0");             // 00869214
            mem.F32(veh + VH.manualAccel) = VehicleMphToIps;
            mem.F32(veh + VH.manualDecel) = VehicleMphToIps;
        }
    }

    // ===== t6mp 004c9150: CMD_VEH_SetSpeedImmediate (server 006211a0): setspeedimmediate(mph [, accel [, decel]]) =====
    // setspeed, then the vehicle moves at that speed at once: the direction is towards the goal position (+0x53c) when the
    // vehicle moves or has a goal other than the origin (Vec3Normalize; a zero length divides by 1), else the entity's
    // forward (AngleVectors 0056bdc0 of r.currentAngles); speed (+0x4f4) and phys.bodyVel[0] (+0x218) = manualSpeed and
    // phys.vel (+0x20c) = direction * speed.
    void CMD_VEH_SetSpeedImmediate(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        CMD_VEH_Script_SetSpeed(ent);
        float dx = 0.0f, dy = 0.0f, dz = 0.0f;
        if (mem.F32(veh + VH.speed) > 0.0f || mem.F32(veh + VH.goalPosition) != 0.0f || mem.F32(veh + VH.goalPosition + 4) != 0.0f
            || mem.F32(veh + VH.goalPosition + 8) != 0.0f)
        {
            dx = mem.F32(veh + VH.goalPosition) - mem.F32(ent + GE.r_currentOrigin);
            dy = mem.F32(veh + VH.goalPosition + 4) - mem.F32(ent + GE.r_currentOrigin + 4);
            dz = mem.F32(veh + VH.goalPosition + 8) - mem.F32(ent + GE.r_currentOrigin + 8);
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);                             // 004c923e..004c925b
            if (-length >= 0.0f)
                length = 1.0f;
            float scale = 1.0f / length;
            dx *= scale;
            dy *= scale;
            dz *= scale;
        }
        if (dx == 0.0f && dy == 0.0f && dz == 0.0f)
        {
            T6View.AngleVectors(new Vector3(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)),
                out Vector3 forward, out _, out _);                                             // 004c92ca
            dx = forward.X;
            dy = forward.Y;
            dz = forward.Z;
        }
        float speed = mem.F32(veh + VH.manualSpeed);
        mem.F32(veh + VH.speed) = speed;
        mem.F32(veh + VehPhysBodyVel) = speed;
        mem.F32(veh + VehPhysVel) = dx * speed;
        mem.F32(veh + VehPhysVel + 4) = dy * speed;
        mem.F32(veh + VehPhysVel + 8) = dz * speed;
    }

    // ===== t6mp 005442c0: CMD_VEH_ResumeSpeed (server 006218f0): resumespeed(accel) =====
    // manualMode = 2; manualAccel = the parameter in inches per second; an acceleration that is not positive is the
    // parameter error "Cannot set negative or zero acceleration on vehicle".
    void CMD_VEH_ResumeSpeed(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        mem.I32(veh + VH.manualMode) = 2;
        mem.F32(veh + VH.manualAccel) = ScrGetMphAsIps(0);
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x0054431d, "resumespeed");
        if (0.0f >= mem.F32(veh + VH.manualAccel))
            GscVm.Scr_ParamError(inst, 0, "Cannot set negative or zero acceleration on vehicle");
    }

    // ===== t6mp 00576270: CMD_VEH_SetVehMaxSpeed (server 00625e00): setvehmaxspeed(mph) =====
    // maxSpeedOverride (+0x4f8) = the parameter in inches per second; a NitrousVehicle rescales its top speed.
    void CMD_VEH_SetVehMaxSpeed(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        float maxSpeedIps = ScrGetMphAsIps(0);
        mem.F32(veh + VH.maxSpeedOverride) = maxSpeedIps;
        if (NitrousStateOf(ent) is { } st)
            st.SpeedScale = maxSpeedIps > 0.0f && st.SpeedMax > 0.0f ? maxSpeedIps / st.SpeedMax : 1.0f;
    }

    // ===== t6mp 005043a0: CMD_VEH_GetMaxSpeed (server 00624e70): getmaxspeed([ignoreOverride]) -> 00601bb0 =====
    // With parameter 0 equal to 1 the def's maxSpeed (+0x114); else a positive maxSpeedOverride (+0x4f8), else the def's.
    void CMD_VEH_GetMaxSpeed(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        int which = 0;
        if (GscVm.Scr_GetNumParam(inst) != 0)
            which = GscVm.Scr_GetInt(inst, 0);
        GscVm.Scr_AddFloat(inst, VEH_GetMaxSpeed(ent, which == 1));
    }

    // ===== t6mp 00601bb0: the vehicle's top speed (ent, defOnly) =====
    float VEH_GetMaxSpeed(uint ent, bool defOnly)
    {
        uint veh = VehicleOf(ent);
        float defSpeed = Database.Memory.F32(VehDefOf(veh) + VD.maxSpeed);
        if (defOnly)
            return defSpeed;
        float over = mem.F32(veh + VH.maxSpeedOverride);
        return over > 0.0f ? over : defSpeed;
    }

    // ===== t6mp 00628820: CMD_VEH_SetYawSpeed (server 006219f0): setyawspeed(speed, accel [, decel [, overshoot]]) =====
    // phys.maxAngleVel[1] (+0x1e4) = parameter 0, phys.yawAccel (+0x1ec) = parameter 1, phys.yawDecel (+0x1f0) = parameter 2
    // or the acceleration; yawOverShoot (+0x550) = parameter 3, outside 0..1 the parameter error "Overshoot must be in 0 to 1
    // range"; a negative speed / acceleration is the parameter error on 0 / 1 (after the stores).
    void CMD_VEH_SetYawSpeed(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        mem.F32(veh + VehPhysMaxAngleVel + 4) = (float)GscVm.Scr_GetFloat(inst, 0);
        mem.F32(veh + VehPhysYawAccel) = (float)GscVm.Scr_GetFloat(inst, 1);
        mem.F32(veh + VehPhysYawDecel) = GscVm.Scr_GetNumParam(inst) > 2 ? (float)GscVm.Scr_GetFloat(inst, 2) : mem.F32(veh + VehPhysYawAccel);
        if (GscVm.Scr_GetNumParam(inst) > 3)
        {
            float overshoot = (float)GscVm.Scr_GetFloat(inst, 3);
            mem.F32(veh + VH.yawOverShoot) = overshoot;
            if (0.0f > overshoot || overshoot > 1.0f)
                GscVm.Scr_ParamError(inst, 3, "Overshoot must be in 0 to 1 range");
        }
        if (0.0f > mem.F32(veh + VehPhysMaxAngleVel + 4))
            GscVm.Scr_ParamError(inst, 0, "Cannot set negative yaw speed on vehicle");
        if (0.0f > mem.F32(veh + VehPhysYawAccel))
            GscVm.Scr_ParamError(inst, 1, "Cannot set negative yaw acceleration on vehicle");
    }

    // ===== t6mp 004ebc60: CMD_VEH_SetMaxPitchRoll (server 00621b40): setmaxpitchroll(pitch, roll) =====
    // Only a helicopter (def type 6) or a plane (3): else the script error "Max Pitch Roll only valid for helicopters and
    // planes."; phys.maxPitchAngle (+0x23c) / maxRollAngle (+0x240); a negative one is the parameter error on 0 / 1.
    void CMD_VEH_SetMaxPitchRoll(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        if (!G_IsVehicleAircraft(VehDefOf(veh)))
            GscVm.Scr_Error(inst, "Max Pitch Roll only valid for helicopters and planes.", false);
        mem.F32(veh + VehPhysMaxPitchAngle) = (float)GscVm.Scr_GetFloat(inst, 0);
        mem.F32(veh + VehPhysMaxRollAngle) = (float)GscVm.Scr_GetFloat(inst, 1);
        if (0.0f > mem.F32(veh + VehPhysMaxPitchAngle))
            GscVm.Scr_ParamError(inst, 0, "Cannot set negative max pitch");
        if (0.0f > mem.F32(veh + VehPhysMaxRollAngle))
            GscVm.Scr_ParamError(inst, 1, "Cannot set negative max roll");
    }

    // ===== t6mp 00636cb0: G_IsVehicleAircraft(def) (server 0061f360) =====
    // VehicleDef.type (a short at +4) 6 (helicopter) or 3 (plane).
    bool G_IsVehicleAircraft(uint def) => Database.Memory.U16(def + VD.type) is 6 or 3;

    // ===== t6mp 005bf440: CMD_VEH_SetHoverParams (server 00621fb0): sethoverparams(radius [, speed [, accel]]) =====
    // hover.hoverRadius (+0x340); hoverSpeed (+0x344) with a second parameter; hoverAccel (+0x348) with a third.
    void CMD_VEH_SetHoverParams(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        mem.F32(veh + VH.hover + VHV.hoverRadius) = (float)GscVm.Scr_GetFloat(inst, 0);
        if (GscVm.Scr_GetNumParam(inst) <= 1)
            return;
        mem.F32(veh + VH.hover + VHV.hoverSpeed) = (float)GscVm.Scr_GetFloat(inst, 1);
        if (GscVm.Scr_GetNumParam(inst) > 2)
            mem.F32(veh + VH.hover + VHV.hoverAccel) = (float)GscVm.Scr_GetFloat(inst, 2);
    }

    // ===== t6mp 00677e60: CMD_VEH_SetJitterParams (server 00621ed0): setjitterparams(range [, minPeriod [, maxPeriod]]) =====
    // jitter.jitterOffsetRange (+0x310) = the vector; jitterPeriodMin (+0x304) = (int)(parameter 1 or 0.5 seconds * 1000);
    // jitterPeriodMax (+0x308) = (int)(parameter 2 or 1 second * 1000) (cvttss2si); jitterEndTime (+0x30c) = 0.
    void CMD_VEH_SetJitterParams(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        ScrGetVectorInto(veh + VH.jitter + VJ.jitterOffsetRange);
        float min = GscVm.Scr_GetNumParam(inst) > 1 ? (float)GscVm.Scr_GetFloat(inst, 1) : 0.5f;
        mem.I32(veh + VH.jitter + VJ.jitterPeriodMin) = T6GrenadeMath.Cvttss2si(min * 1000.0f);
        float max = GscVm.Scr_GetNumParam(inst) > 2 ? (float)GscVm.Scr_GetFloat(inst, 2) : 1.0f;
        mem.I32(veh + VH.jitter + VJ.jitterPeriodMax) = T6GrenadeMath.Cvttss2si(max * 1000.0f);
        mem.I32(veh + VH.jitter + VJ.jitterEndTime) = 0;
    }

    // ===== t6mp 0047cde0: CMD_VEH_NearGoalNotifyDist (server 00622a80): setneargoalnotifydist(dist) =====
    // nearGoalNotifyDist (+0x644) = the parameter; at 30 or less on a vehicle WITH a NitrousVehicle it becomes 35 and the
    // script error "SetNearGoalNotifyDist set too small. May not get notify. Must be at least %g" (30) is raised.
    void CMD_VEH_NearGoalNotifyDist(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        float dist = (float)GscVm.Scr_GetFloat(inst, 0);
        mem.F32(veh + VH.nearGoalNotifyDist) = dist;
        if (30.0f < dist || mem.U32(veh + VH.nitrousVehicle) == 0)
            return;
        mem.F32(veh + VH.nearGoalNotifyDist) = 35.0f;
        GscVm.Scr_Error(inst, GscFormat.va("SetNearGoalNotifyDist set too small. May not get notify. Must be at least %g", 30.0), false);
    }

    // ===== t6mp 00641ec0: CMD_VEH_SetGoalPos (server 00622b50): setvehgoalpos(pos [, stopAtGoal [, usePath [, param3]]]) =====
    // goalPosition (+0x53c) = the vector; stopAtGoal (+0x510) = parameter 1 != 0; a vehicle without a NitrousVehicle must
    // have a manual speed, acceleration and deceleration ("Speed and acceleration must not be zero before setting goal
    // pos"); flags = (flags & ~6) | 1 (AI move), moveState (+0x2d8) = 1 (MOVE), stopping (+0x514) = 0.
    // Without usePath: 1 is pushed. With usePath: the path position is reset (0063a480) and a path is searched from
    // phys.origin to the goal: usePath 1 a custom path (VP_FindCustomPath 005d84b0), more an AI path (VP_FindAIPath
    // 00615ea0) for a body of the def's radius (+0x4bc; without one, or without parameter 3, 15 or the wider phys.maxs[1])
    // and a height from it and phys.maxs[2], an aircraft's ends dropped to the heli height mesh (CM_GetHeliHeight 0046ccd0,
    // radius 700); no path: flags &= ~7, moveState 0, 0 is pushed; a path: pathPos.flags |= 4, only aircraft, boats and
    // physics vehicles may ("SetVehGoalPos with 'usePath' can only be called on helicopters and physics vehicles"), flags
    // |= 6 when the position holds a custom or AI path, 1 is pushed.
    void CMD_VEH_SetGoalPos(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        ScrGetVectorInto(veh + VH.goalPosition);
        mem.I32(veh + VH.stopAtGoal) = GscVm.Scr_GetNumParam(inst) > 1 && GscVm.Scr_GetInt(inst, 1) != 0 ? 1 : 0;
        int usePath = GscVm.Scr_GetNumParam(inst) > 2 ? GscVm.Scr_GetInt(inst, 2) : 0;
        int useDefRadius = GscVm.Scr_GetNumParam(inst) > 3 ? GscVm.Scr_GetInt(inst, 3) : 0;
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x00641f94, "setvehgoalpos");
        if (mem.F32(veh + VH.manualSpeed) == 0.0f || mem.F32(veh + VH.manualAccel) == 0.0f || mem.F32(veh + VH.manualDecel) == 0.0f)
            GscVm.Scr_Error(inst, "Speed and acceleration must not be zero before setting goal pos", false);
        mem.I32(veh + VH.flags) = (mem.I32(veh + VH.flags) & ~(VEH_FLAG_ON_PATH | VEH_FLAG_PATH_GOAL)) | VEH_FLAG_AI_MOVE;
        mem.I32(veh + VH.moveState) = 1;
        mem.I32(veh + VH.stopping) = 0;
        if (usePath == 0)
        {
            GscVm.Scr_AddInt(inst, 1);
            return;
        }
        G_VehInitPathPos(veh + VH.pathPos);                                                     // 00642098 0063a480
        var z = Database.Memory;
        uint def = VehDefOf(veh);
        Span<float> start = [mem.F32(veh + VehPhysOrigin), mem.F32(veh + VehPhysOrigin + 4), mem.F32(veh + VehPhysOrigin + 8)];
        Span<float> goal = [mem.F32(veh + VH.goalPosition), mem.F32(veh + VH.goalPosition + 4), mem.F32(veh + VH.goalPosition + 8)];
        bool found;
        if (usePath > 1)
        {
            float radius = 15.0f;
            if (useDefRadius != 0)
            {
                float defRadius = z.F32(def + VD.radius);
                if (defRadius > 0.0f)
                    radius = defRadius;
                else
                {
                    float maxsY = mem.F32(veh + VehPhysMaxs + 4);
                    if (!(15.0f - maxsY >= 0.0f))
                        radius = maxsY;
                }
            }
            // 00692480: 18 + (radius * (1 / 15) - 1) * 18 * 0.5 in x87 (evaluated in double here), stored as a float.
            float layer = (float)(18.0 + ((double)radius * (double)0.06666667f - 1.0) * 18.0 * 0.5);
            float maxsZ = mem.F32(veh + VehPhysMaxs + 8);
            float minHeight = maxsZ - 20.0f >= 0.0f ? maxsZ : 20.0f;
            float height = radius * 2.0f + layer + 1.0f;
            if (!(height - minHeight >= 0.0f))
                height = minHeight;
            bool aircraft = G_IsVehicleAircraft(def);
            if (aircraft)
            {
                CM_GetHeliHeight(start, 700.0f, ref start[2], false);                           // 006421ba 0046ccd0
                CM_GetHeliHeight(goal, 700.0f, ref goal[2], false);                             // 006421da
                mem.F32(veh + VH.goalPosition + 8) = goal[2];
            }
            mem.I32(veh + VH.pathOffsetFlags) &= ~2;                                            // 006421ec
            found = VP_FindAIPath(start, goal, veh + VH.pathPos, ent, aircraft, radius, height);   // 00642210 00615ea0
        }
        else
            found = VP_FindCustomPath(start, goal, veh + VH.pathPos);                           // 00642225 005d84b0
        if (!found)
        {
            mem.I32(veh + VH.flags) &= ~(VEH_FLAG_AI_MOVE | VEH_FLAG_ON_PATH | VEH_FLAG_PATH_GOAL);
            mem.I32(veh + VH.moveState) = 0;
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        mem.I32(veh + VH.pathPos + VPP.flags) |= 4;                                             // 006422e6
        if (!G_IsVehicleAircraft(def) && z.U16(def + VD.type) != 4)                             // 005edaa0: a boat
            GscVm.Scr_Error(inst, "SetVehGoalPos with 'usePath' can only be called on helicopters and physics vehicles", false);
        if (mem.U32(veh + VH.pathPos + VPP.customPath) != 0 || mem.U32(veh + VH.pathPos + VPP.aiPath) != 0)
            mem.I32(veh + VH.flags) |= VEH_FLAG_ON_PATH | VEH_FLAG_PATH_GOAL;
        GscVm.Scr_AddInt(inst, 1);
    }

    // ===== t6mp 00598710: CMD_VEH_ClearGoalPos (server 00623040): clearvehgoalpos() =====
    // Without a NitrousVehicle: moveState (+0x2d8) = 0 (STOP), flags &= ~6.
    void CMD_VEH_ClearGoalPos(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x0059874b, "clearvehgoalpos");
        mem.I32(veh + VH.moveState) = 0;
        mem.I32(veh + VH.flags) &= ~(VEH_FLAG_ON_PATH | VEH_FLAG_PATH_GOAL);
    }

    // ===== t6mp 005fbe60: CMD_VEH_SetLookAtEnt (server 006249f0): setlookatent(ent) =====
    // A player-driven vehicle (s.un2 bit 1 at entity +0x90) that is not on a path: "Can't set target on player's vehicle";
    // no health: "Vehicle must have health to control"; parameter 0 (Scr_GetEntity 00443170) none: "Invalid entity";
    // veh->lookAtEnt (+0x51c) = the entity (EntHandle::setEnt 004b6280).
    void CMD_VEH_SetLookAtEnt(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        if ((mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2) & 1) != 0 && (mem.I32(veh + VH.flags) & VEH_FLAG_ON_PATH) == 0)
            GscVm.Scr_Error(inst, "Can't set target on player's vehicle", false);
        if (0.0f >= (float)mem.I32(ent + GE.health))
            GscVm.Scr_Error(inst, "Vehicle must have health to control", false);
        uint target = Scr_GetEntity(0);
        if (target == 0)
            GscVm.Scr_Error(inst, "Invalid entity", false);
        EntHandle_SetEnt(veh + VH.lookAtEnt, target);
    }

    // ===== t6mp 005bb6a0: CMD_VEH_CancelAIMove (server 00624bb0): cancelaimove() =====
    // flags &= ~1; a helicopter (def type 6) keeps its current tilt as its world tilt (HELI_CancelAIMove 005d80f0).
    void CMD_VEH_CancelAIMove(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        mem.I32(veh + VH.flags) &= ~VEH_FLAG_AI_MOVE;
        if (Database.Memory.U16(def + VD.type) == 6)
            HELI_CancelAIMove(ent);
    }

    // ===== t6mp 005d80f0: HELI_CancelAIMove(ent) (server 00593490) =====
    // The axes of (0, phys.angles yaw, 0) (AngleVectors 0056bdc0); with pitch = phys.angles[0] / the def's maxBodyPitch
    // (+0x12c; not positive: 1) and roll = phys.angles[2] / maxBodyRoll (+0x130; not positive: 1): phys.worldTilt (+0x298)
    // = right * roll + forward * pitch + up * 0, phys.worldTiltVel (+0x2a4) = 0.
    void HELI_CancelAIMove(uint ent)
    {
        uint veh = VehicleOf(ent);
        var z = Database.Memory;
        uint def = VehDefOf(veh);
        T6View.AngleVectors(new Vector3(0.0f, mem.F32(veh + VehPhysAngles + 4), 0.0f), out Vector3 forward, out Vector3 right, out Vector3 up);
        float maxPitch = z.F32(def + VD.maxBodyPitch);
        if (!(maxPitch > 0.0f))
            maxPitch = 1.0f;
        float maxRoll = z.F32(def + VD.maxBodyRoll);
        if (!(maxRoll > 0.0f))
            maxRoll = 1.0f;
        float pitch = mem.F32(veh + VehPhysAngles) / maxPitch;
        float roll = mem.F32(veh + VehPhysAngles + 8) / maxRoll;
        mem.F32(veh + VehPhysWorldTilt) = (right.X * roll + forward.X * pitch) + up.X * 0.0f;
        mem.F32(veh + VehPhysWorldTilt + 4) = (right.Y * roll + forward.Y * pitch) + up.Y * 0.0f;
        mem.F32(veh + VehPhysWorldTilt + 8) = (right.Z * roll + forward.Z * pitch) + up.Z * 0.0f;
        mem.F32(veh + VehPhysWorldTiltVel) = 0.0f;
        mem.F32(veh + VehPhysWorldTiltVel + 4) = 0.0f;
        mem.F32(veh + VehPhysWorldTiltVel + 8) = 0.0f;
    }

    // ===== t6mp 0062d440: CMD_VEH_SetPlaneGoalPos (server 006236d0): setplanegoalpos(point... [, speed]) =====
    // Up to ten points make a curve the plane flies (VEH_GenerateCurveForPlane 00869240 over the curve manager, 006150d0):
    // the curve code is not ported.
    void CMD_VEH_SetPlaneGoalPos(scr_entref_t entref)
    {
        ScriptVehicleOfEntref(entref);
        throw Trap(0x00869240, "setplanegoalpos: the plane curve (VEH_GenerateCurveForPlane, cCurveManager 006150d0) is not ported");
    }

    // ===== t6mp 00493b10: CMD_VEH_SetPlaneBarrelRoll (server 006239d0): setplanebarrelroll(rolls [, time]) =====
    // numRolls (+0x590) = parameter 0; hasGoalRoll (+0x580) = 1.0; goalRollTime (+0x588) = parameter 1 or 2 seconds;
    // currentRollTime (+0x58c) = 0; goalRoll (+0x584) = rolls * 360 towards the side the plane already rolls to
    // (prevAngles[1] - angles[1], +0x1d8 - +0x1cc): a negative difference -360 per roll, a positive one +360, no
    // difference a coin toss (G_irand(0, 1) 0067b260: non-zero is -360).
    void CMD_VEH_SetPlaneBarrelRoll(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        mem.I32(veh + VH.numRolls) = GscVm.Scr_GetInt(inst, 0);
        mem.F32(veh + VH.hasGoalRoll) = 1.0f;
        mem.F32(veh + VH.goalRollTime) = GscVm.Scr_GetNumParam(inst) > 1 ? (float)GscVm.Scr_GetFloat(inst, 1) : 2.0f;
        mem.F32(veh + VH.currentRollTime) = 0.0f;
        float turn = mem.F32(veh + VehPhysPrevAngles + 4) - mem.F32(veh + VehPhysAngles + 4);
        bool negative;
        if (0.0f > turn)
            negative = true;
        else if (turn > 0.0f)
            negative = false;
        else
            negative = GscRandom.G_irand(0, 1) != 0;                                               // 00493bd9
        mem.F32(veh + VH.goalRoll) = (float)mem.I32(veh + VH.numRolls) * (negative ? -360.0f : 360.0f);
    }

    // ===== t6mp 0047cc60: CMD_VEH_SetRotorSpeed (server 00624dc0): setrotorspeed(fraction) =====
    // s.lerp.u.vehicle.targetRotorSpeed (entity +0x72) = (byte)(clamp(fraction, 0, 1) * 255) (cvttss2si).
    void CMD_VEH_SetRotorSpeed(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        float value = (float)GscVm.Scr_GetFloat(inst, 0);
        float upper = (double)value - 1.0 < 0.0 ? value : 1.0f;                                 // 0047cc9a..0047ccbd
        float clamped = -value >= 0.0f ? 0.0f : upper;
        mem.U8(ent + GE.s_lerp + GL.LerpEntityState.u + GL.LerpEntityStateVehicle.targetRotorSpeed) = (byte)T6GrenadeMath.Cvttss2si(clamped * 255.0f);
    }

    // ===== t6mp 004b7610 / 00509860 / 005ffaa0 / 00523f70: setbrake(value) / getbrake() / gethandbrake() / getscriptbrake() =====
    // The NitrousVehicle's brake members; without one the script error "<Name> can only be called on nitrous physics
    // vehicles" (setbrake reads its parameter first).
    void CMD_VEH_NitrousOnly(scr_entref_t entref, uint address, string name, bool readsParam)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        float param = readsParam ? (float)GscVm.Scr_GetFloat(inst, 0) : 0.0f;
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
        {
            NitrousVehicleState? st = NitrousStateOf(ent);
            switch (address)
            {
                case 0x004b7610:
                    if (st != null)
                        st.ScriptBrake = Math.Clamp(param, 0.0f, 1.0f);
                    return;
                case 0x00509860:
                    GscVm.Scr_AddFloat(inst, st?.Brake ?? 0.0f);
                    return;
                case 0x005ffaa0:
                    GscVm.Scr_AddFloat(inst, st?.HandBrake ?? 0.0f);
                    return;
                case 0x00523f70:
                    GscVm.Scr_AddFloat(inst, st?.ScriptBrake ?? 0.0f);
                    return;
            }
            throw NitrousArm(address, name);
        }
        GscVm.Scr_Error(inst, $"{name} can only be called on nitrous physics vehicles", false);
    }

    void CMD_VEH_NitrousOrZero(scr_entref_t entref, uint address, string name)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
        {
            NitrousVehicleState? st = NitrousStateOf(ent);
            if (address == 0x004f8830)
            {
                GscVm.Scr_AddFloat(inst, st?.SteerFactor ?? 0.0f);
                return;
            }
            if (address == 0x004029d0)
            {
                GscVm.Scr_AddFloat(inst, st?.Throttle ?? 0.0f);
                return;
            }
            throw NitrousArm(address, name);
        }
        GscVm.Scr_AddFloat(inst, 0.0f);
    }
}
