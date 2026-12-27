using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// Non-Nitrous ground goal motion (VEH_UpdateMoveToGoal 00864df0 / server 0060e620 and its helpers
// VEH_UpdateYawAngularVel 00861840, VEH_UpdateMoveOrientation 00861060, VEH_UpdateVelocityWithRotation 00413c60),
// plus the remaining boat / plane-curve stubs that are not yet ported.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const float VehDegToRad = 0.017453292f;                                                     // __real_3c8efa35

    // ===== t6mp 00861840: VEH_UpdateYawAngularVel(ent, desiredYaw) (server 0060e560) =====
    void VEH_UpdateYawAngularVel(uint ent, float desiredYaw)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        float accel = mem.F32(phys + VP.yawAccel);
        float decel = mem.F32(phys + VP.yawDecel);
        if (desiredYaw != mem.F32(veh + VH.prevGoalYaw))
        {
            mem.I32(veh + VH.yawSlowDown) = 0;
            mem.F32(veh + VH.prevGoalYaw) = desiredYaw;
        }
        if (mem.I32(veh + VH.yawSlowDown) != 0)
        {
            accel *= VehYawSlowDownScale;
            decel *= VehYawSlowDownScale;
        }
        float overShoot = mem.I32(veh + VH.hasGoalYaw) == 0 && mem.I32(veh + VH.hasTargetYaw) == 0
            ? 0.0f
            : mem.F32(veh + VH.yawOverShoot);
        if (VehDefType(VehDefOf(veh)) == VEH_TYPE_TANK)
            overShoot = 0.0f;
        VEH_UpdateAngleAndAngularVel(phys, 1, desiredYaw, accel, decel, overShoot);
    }

    // ===== t6mp 00861060: VEH_UpdateMoveOrientation(ent, desiredDir) (server 0060d860) =====
    void VEH_UpdateMoveOrientation(uint ent, ReadOnlySpan<float> desiredDir)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        Span<float> dir = [desiredDir[0], desiredDir[1], desiredDir[2]];
        float desiredYaw = VEH_UpdateMove_GetDesiredYaw(veh, dir);
        VEH_UpdateYawAndNotify(ent, desiredYaw);
        float ax = mem.F32(phys + VP.accel);
        float ay = mem.F32(phys + VP.accel + 4);
        float az = mem.F32(phys + VP.accel + 8);
        float vx = mem.F32(phys + VP.vel);
        float vy = mem.F32(phys + VP.vel + 4);
        float maxDrag = mem.F32(veh + VH.maxDragSpeed);
        float vel2d = MathF.Sqrt(vy * vy + vx * vx);
        float clampedVel = maxDrag - vel2d < 0.0f ? maxDrag : vel2d;
        if (0.0f <= -vel2d)
            vel2d = 1.0f;
        float drag = (clampedVel / maxDrag) * (clampedVel / maxDrag) * 5.0f;                    // originCorrection = 5.0
        ay = vy * (1.0f / vel2d) * drag + ay;
        ax = vx * (1.0f / vel2d) * drag + ax;
        float horizSq = ay * ay + ax * ax;
        float horizAccel = MathF.Sqrt(horizSq) * 20.0f;                                         // DCONSTturret_placement_feet_trace_dist_z = 20.0
        float totalLen = MathF.Sqrt(az * az + horizSq);
        if (0.0f <= -totalLen)
            totalLen = 1.0f;
        ax *= 1.0f / totalLen;
        ay *= 1.0f / totalLen;
        float yawRad = mem.F32(phys + VP.angles + 4) * VehDegToRad;
        float cosY = MathF.Cos(yawRad);
        float sinY = MathF.Sin(yawRad);
        float defAccel = Database.Memory.F32(VehDefOf(veh) + VD.accel);
        float frac = horizAccel;
        if (0.0f <= horizAccel - defAccel)
            frac = defAccel;
        if (0.0f <= -horizAccel)
            frac = 0.0f;
        frac /= defAccel;
        float stopScale = 1.0f;
        if (mem.I32(veh + VH.stopping) != 0 && 0.0f < horizAccel)
        {
            float speed2d = MathF.Sqrt(vx * vx + vy * vy);
            float stopTime = (1.0f - (1.0f - frac)) * 2.5f + (1.0f - frac) * 3.5f;             // MYJAVELINOFFSET_RIGHT = 2.5, __real_40600000 = 3.5
            if (speed2d / horizAccel < stopTime)
                stopScale = (speed2d / horizAccel) / stopTime;
        }
        float pitchAccel = mem.F32(phys + VP.yawAccel);
        float pitchDecel = pitchAccel * 0.4f;                                                   // DCONSTr_fovScaleThresholdSkinned = 0.4
        float tiltScale = (1.0f - frac) * 0.1f + frac;                                          // MINIMUM_Z_NEAR_DEPTHHACK = 0.1
        VEH_UpdateAngleAndAngularVel(phys, 0, (sinY * ay + cosY * ax) * stopScale * mem.F32(phys + VP.maxPitchAngle) * tiltScale,
            pitchAccel, pitchDecel, 0.0f);
        VEH_UpdateAngleAndAngularVel(phys, 2, (-cosY * ay + sinY * ax) * stopScale * mem.F32(phys + VP.maxRollAngle) * tiltScale,
            pitchAccel, pitchDecel, 0.0f);
    }

    // ===== t6mp 00413c60: VEH_UpdateVelocityWithRotation(ent) (server 0060d6f0) =====
    void VEH_UpdateVelocityWithRotation(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        float prevRad = mem.F32(phys + VP.prevAngles + 4) * VehDegToRad;
        float cosP = MathF.Cos(prevRad);
        float sinP = MathF.Sin(prevRad);
        float vx = mem.F32(phys + VP.vel);
        float vy = mem.F32(phys + VP.vel + 4);
        float fwdSpeed = vy * sinP + vx * cosP;
        if (50.0f < fwdSpeed)                                                                   // DCONSTriotshield_placement_maxs = 50.0
        {
            float turnSpeed = mem.F32(veh + VH.turningAbility) * fwdSpeed;
            mem.F32(phys + VP.vel) = vx - cosP * turnSpeed;
            mem.F32(phys + VP.vel + 4) = vy - sinP * turnSpeed;
            float curRad = mem.F32(phys + VP.angles + 4) * VehDegToRad;
            float cosC = MathF.Cos(curRad);
            float sinC = MathF.Sin(curRad);
            mem.F32(phys + VP.vel) += cosC * turnSpeed;
            mem.F32(phys + VP.vel + 4) += sinC * turnSpeed;
        }
    }

    // ===== t6mp 00864df0: VEH_UpdateMoveToGoal(goalPos in eax, ent) (server 0060e620) =====
    // A Nitrous vehicle is not moved here (00864e1a: its body follows the script target).
    void VEH_UpdateMoveToGoal(uint ent, ReadOnlySpan<float> goalPos)
    {
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        var z = Database.Memory;
        if (z.I32(def + VD.isNitrous) != 0)
            return;
        Span<float> goal = [goalPos[0], goalPos[1], goalPos[2]];
        uint phys = veh + VH.phys;
        bool hovering = mem.I32(veh + VH.moveState) == VEH_MOVESTATE_HOVER;
        if ((mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2) & 2) != 0)
        {
            Span<float> point = stackalloc float[3];
            point[0] = mem.F32(phys + VP.origin) + mem.F32(phys + VP.vel);
            point[1] = mem.F32(phys + VP.vel + 4) + mem.F32(phys + VP.origin + 4);
            point[2] = mem.F32(phys + VP.vel + 8) + mem.F32(phys + VP.origin + 8) + mem.F32(phys + VP.mins + 8);
            uint lockHeight = phys + VP.heliLockHeight;
            if (!CM_GetHeliHeight(point, 200.0f, ref mem.F32(lockHeight), false))
                CM_GetHeliHeight(point, 3000.0f, ref mem.F32(lockHeight), false);
            goal[2] = mem.F32(lockHeight) - mem.F32(phys + VP.mins + 8);
        }
        Span<float> vecToGoal = stackalloc float[2];
        vecToGoal[0] = goal[0] - mem.F32(phys + VP.origin);
        vecToGoal[1] = goal[1] - mem.F32(phys + VP.origin + 4);
        int type = VehDefType(def);
        float zToGoal = type == VEH_TYPE_HELICOPTER ? goal[2] - mem.F32(phys + VP.origin + 8) : 0.0f;
        float dist = MathF.Sqrt(vecToGoal[1] * vecToGoal[1] + vecToGoal[0] * vecToGoal[0] + zToGoal * zToGoal);
        float invDist = 1.0f / dist;
        Span<float> dir = [vecToGoal[0] * invDist, vecToGoal[1] * invDist, zToGoal * invDist];
        float desiredYaw = VEH_UpdateMove_GetDesiredYaw(veh, dir);
        if (dist <= 0.0f)
        {
            mem.F32(phys + VP.vel) = 0.0f;
            mem.F32(phys + VP.vel + 4) = 0.0f;
            mem.F32(phys + VP.vel + 8) = 0.0f;
            if (type == VEH_TYPE_TANK)
                VEH_GroundPlant(ent, phys, 1);
            return;
        }
        float dt = VehFrameTime;
        float maxYawDiff = 30.0f;                                                               // gunnerXYradius = 30.0
        if (type == VEH_TYPE_TANK)
            VEH_UpdateYawAngularVel(ent, desiredYaw);
        float prevVx = mem.F32(phys + VP.vel);
        float prevVy = mem.F32(phys + VP.vel + 4);
        float prevVz = mem.F32(phys + VP.vel + 8);
        if (mem.I32(veh + VH.stopAtGoal) != 0)
            dt = VEH_UpdateMove_CheckStop(veh, dist);
        if ((mem.I32(veh + VH.flags) & 4) != 0 || type != VEH_TYPE_TANK)
            maxYawDiff = 90.0f;                                                                 // gunnerZheight = 90.0
        float yawDiff = VehAngleNormalize180(desiredYaw - mem.F32(phys + VP.angles + 4));
        float speedScale = MathF.Abs(yawDiff) >= maxYawDiff ? 0.0f : 1.0f - yawDiff / maxYawDiff;
        VEH_GetNewSpeedAndAccel(veh, dt, hovering, speedScale, out float newSpeed, out float accelMax);
        VEH_GetNewSpeedAndAccel(veh, dt, hovering, 0.5f, out float newVertSpeed, out accelMax);
        if (type == VEH_TYPE_HELICOPTER && z.F32(def + VD.maxSpeedVertical) < newVertSpeed)
            newVertSpeed = z.F32(def + VD.maxSpeedVertical);
        Span<float> accel = [dir[0] * newSpeed - prevVx, dir[1] * newSpeed - prevVy, dir[2] * newVertSpeed - prevVz];
        if (mem.I32(veh + VH.stopping) == 0 && mem.F32(veh + VH.speed) <= mem.F32(veh + VH.manualSpeed)
            && 0.0f < dir[1] * newSpeed * prevVy + dir[0] * newSpeed * prevVx
            && accel[1] * prevVy + accel[0] * prevVx < 0.0f)
        {
            float v2Len = MathF.Sqrt(prevVx * prevVx + prevVy * prevVy);
            float nx = v2Len > 0.0f ? prevVx / v2Len : 0.0f;
            float ny = v2Len > 0.0f ? prevVy / v2Len : 0.0f;
            float proj = ny * accel[1] + nx * accel[0];
            accel[0] -= nx * proj;
            accel[1] -= ny * proj;
        }
        float maxDeltaV = accelMax * dt;
        float horizAccelLen = MathF.Sqrt(accel[1] * accel[1] + accel[0] * accel[0]);
        if (maxDeltaV < horizAccelLen)
        {
            float s = maxDeltaV / horizAccelLen;
            accel[0] *= s;
            accel[1] *= s;
        }
        float maxVertDeltaV = maxDeltaV * 0.5f;
        if (maxVertDeltaV < accel[2])
            accel[2] = maxVertDeltaV;
        else if (accel[2] < -maxVertDeltaV)
            accel[2] = -maxVertDeltaV;
        if (!hovering)
        {
            VEH_CheckHorizontalVelocityToGoal(veh, vecToGoal, accelMax, accel);
            if (zToGoal != 0.0f)
                VEH_CheckVerticalVelocityToGoal(veh, zToGoal, accel);
        }
        mem.F32(phys + VP.vel) = accel[0] + prevVx;
        mem.F32(phys + VP.vel + 4) = accel[1] + prevVy;
        mem.F32(phys + VP.vel + 8) = accel[2] + prevVz;
        {
            float vx = mem.F32(phys + VP.vel), vy = mem.F32(phys + VP.vel + 4), vz = mem.F32(phys + VP.vel + 8);
            mem.F32(veh + VH.speed) = MathF.Sqrt(vx * vx + vy * vy + vz * vz);
        }
        if (type == VEH_TYPE_TANK)
        {
            Span<float> entAngles = [mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)];
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(entAngles, axis);
            float speed = mem.F32(veh + VH.speed);
            mem.F32(phys + VP.vel) = axis[0] * speed;
            mem.F32(phys + VP.vel + 4) = axis[1] * speed;
            mem.F32(phys + VP.vel + 8) = axis[2] * speed;
        }
        for (uint i = 0; i < 3; ++i)
        {
            float cur = mem.F32(phys + VP.accel + i * 4);
            mem.F32(phys + VP.accel + i * 4) = (accel[(int)i] - cur) * 0.5f + cur;
        }
        float smoothedAccelLen = MathF.Sqrt(
            mem.F32(phys + VP.accel) * mem.F32(phys + VP.accel)
            + mem.F32(phys + VP.accel + 4) * mem.F32(phys + VP.accel + 4)
            + mem.F32(phys + VP.accel + 8) * mem.F32(phys + VP.accel + 8));
        if (maxVertDeltaV < smoothedAccelLen && mem.I32(veh + VH.stopAtGoal) == 0)
        {
            float s = maxVertDeltaV / smoothedAccelLen;
            mem.F32(phys + VP.accel) *= s;
            mem.F32(phys + VP.accel + 4) *= s;
            mem.F32(phys + VP.accel + 8) *= s;
        }
        float avgVx = (prevVx + mem.F32(phys + VP.vel)) * 0.5f;
        float avgVy = (prevVy + mem.F32(phys + VP.vel + 4)) * 0.5f;
        float avgVz = (mem.F32(phys + VP.vel + 8) + prevVz) * 0.5f;
        if (dt < VehFrameTime)
        {
            float coast = VehFrameTime - dt;
            mem.F32(phys + VP.origin) = prevVx * coast + mem.F32(phys + VP.origin);
            mem.F32(phys + VP.origin + 4) = prevVy * coast + mem.F32(phys + VP.origin + 4);
            mem.F32(phys + VP.origin + 8) = prevVz * coast + mem.F32(phys + VP.origin + 8);
        }
        mem.F32(phys + VP.origin) = avgVx * dt + mem.F32(phys + VP.origin);
        mem.F32(phys + VP.origin + 4) = avgVy * dt + mem.F32(phys + VP.origin + 4);
        mem.F32(phys + VP.origin + 8) = avgVz * dt + mem.F32(phys + VP.origin + 8);
        if (type != VEH_TYPE_TANK)
            VEH_UpdateMoveOrientation(ent, dir);
        if (type == VEH_TYPE_HELICOPTER)
            VEH_UpdateVelocityWithRotation(ent);
        if (type == VEH_TYPE_TANK)
            VEH_GroundPlant(ent, phys, 1);
        if (!hovering)
            VEH_UpdateMove_CheckGoalAndNearGoal(ent, goal);
    }

    // ===== t6mp 00865fd0: VEH_UpdateMoveToGoalBoat(goalPos in eax, ent) (server 0060fa00) =====
    void VEH_UpdateMoveToGoalBoat(uint ent, ReadOnlySpan<float> goalPos) =>
        throw Trap(0x00865fd0, "VEH_UpdateMoveToGoalBoat: the goal step of a boat (def type 4) is not ported");

    // ===== t6mp 00861c00: VEH_UpdatePlaneOnCurve(ent) (server 00610490) =====
    void VEH_UpdatePlaneOnCurve(uint ent) =>
        throw Trap(0x00861c00, "VEH_UpdatePlaneOnCurve: the plane curve state (setplanegoalpos, cCurveManager) is not ported");

    // ===== t6mp 008620c0: VEH_UpdatePlaneFree(ent in eax) (server 00610970) =====
    void VEH_UpdatePlaneFree(uint ent) =>
        throw Trap(0x008620c0, "VEH_UpdatePlaneFree: the free plane state (after a plane curve) is not ported");
}
