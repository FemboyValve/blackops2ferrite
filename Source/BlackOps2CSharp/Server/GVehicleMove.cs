using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// Script-driven vehicle motion (Docs/T6VehiclePort.md, group 3): what Scr_Vehicle_Think runs for a vehicle with a script
// goal (vehicle_t.flags & 1, VEH_UpdateAIMove) and for a free aircraft / boat (VEH_Update). Transcribed from the t6mp
// bodies (the dedicated server's source_part131..133.cpp name them); every float operation keeps t6mp's order and
// width (SSE single precision unless a comment says x87).
//
// Ported here: the dispatch, the aircraft goal step (helicopter / plane types 6 and 3), hover, the speed / stop / yaw
// helpers, the horizontal and vertical approach corrections, the yaw and pitch angle integrators, the goal notifies,
// the avoid-node detour and the acceleration tilt. The ground goal step (non-Nitrous types 0 / 1 / 2), the boat step and
// the plane curve states are loud traps (GVehicleMovePending.cs lists what they need).
//
// The frame time is the constant 0.05 (t6mp 00c15a78) everywhere, as in retail.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The server frame the vehicle code integrates over (t6mp 00c15a78).</summary>
    const float VehFrameTime = 0.05f;

    /// <summary>1 / 17.6: inches per second per mph (t6mp 00c1a15c, 0x3d68ba2f) and its inverse 17.6 (00bccbe4).</summary>
    const float VehMphScale = 0.05681818351149559f, VehInchesPerMph = 17.600000381469727f;

    // VehicleMoveState (vehicle_t +0x2d8).
    const int VEH_MOVESTATE_STOP = 0, VEH_MOVESTATE_MOVE = 1, VEH_MOVESTATE_HOVER = 2, VEH_MOVESTATE_PLANE_ONCURVE = 3,
        VEH_MOVESTATE_PLANE_FREE = 4;

    /// <summary>The yaw rate scale of the slow-down phase of a yaw to a goal (t6mp data 00d51adc, 0.2).</summary>
    const float VehYawSlowDownScale = 0.20000000298023224f;

    /// <summary>The smoothing rates of VEH_UpdateTiltForAcceleration (t6mp data 00d51d5c: the pitch, and a helicopter's
    /// roll; 00d51d60: the tilt fractions. 00d51d58 (2.0) is selected for the other types' roll and never read).</summary>
    const float VehTiltPitchRate = 1.0f, VehTiltFracRate = 3.0f;

    /// <summary>The velocity kept after a slide-move collision whose normal points up (t6mp data 00d51ad8).</summary>
    const float VehCollisionUpVelScale = 0.5f;

    /// <summary>Test seam: every notify of the vehicle motion code (entity number, name, parameter count) before it is sent.</summary>
    internal Action<int, string, int>? VehicleNotifyHook { get; set; }

    /// <summary>Scr_Notify (t6mp 00415b40) of a vehicle entity; the parameters were pushed by the caller.</summary>
    void VehNotify(uint ent, string name, int paramCount)
    {
        VehicleNotifyHook?.Invoke(mem.I32(ent + GE.s_number), name, paramCount);
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const[name], (uint)paramCount);
    }

    // ---- small readers ----

    /// <summary>
    /// AngleNormalize180 as the vehicle code inlines it (e.g. t6mp 00861974..008619b8): t = a * (1/360);
    /// (t - floor(t + 0.5)) * 360, all in single precision.
    /// </summary>
    static float VehAngleNormalize180(float angle)
    {
        float t = angle * T6PmoveShared.Inv360;
        return (t - MathF.Floor(t + 0.5f)) * 360.0f;
    }

    /// <summary>
    /// AngleSubtract (t6mp 006801b0) stored to a float: the chain stays on the x87 stack (53-bit), the float copy of
    /// (a1 - a2) / 360 is what the floor is subtracted from.
    /// </summary>
    static float VehAngleSubtract(float a1, float a2)
    {
        double p = ((double)a1 - (double)a2) * (double)T6PmoveShared.Inv360;
        float x = (float)p;
        return (float)(((double)x - Math.Floor(p + 0.5)) * 360.0);
    }

    /// <summary>vectoyaw (t6mp 005d9310): 0 for a vertical vector; atan2 in doubles, to degrees in singles, +360 when negative.</summary>
    static float VehVecToYaw(ReadOnlySpan<float> v)
    {
        if (v[1] == 0.0f && v[0] == 0.0f)
            return 0.0f;
        float yaw = (float)T6Sse2Atan2.Atan2((double)v[1], (double)v[0]);
        yaw = yaw * 180.0f;
        yaw = yaw * T6PmoveShared.InvPi;
        return (yaw >= 0.0f ? 0.0f : 360.0f) + yaw;
    }

    /// <summary>t6mp 00679250: val clamped to [min, max] (the max test first; a NaN val is returned).</summary>
    static float VehClamp(float val, float min, float max)
    {
        float r = val - max >= 0.0f ? max : val;
        return min - val >= 0.0f ? min : r;
    }

    /// <summary>t6mp 00647c00: a vector longer than max is scaled to that length.</summary>
    static void VehVec3ClampLength(Span<float> v, float max)
    {
        float len = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        if (len > max)
        {
            float s = max / len;
            v[0] = v[0] * s;
            v[1] = v[1] * s;
            v[2] = v[2] * s;
        }
    }

    /// <summary>Vec3Normalize (t6mp 004299a0): scaled by 1 / length, a zero length divides by 1.</summary>
    static void VehVec3Normalize(Span<float> v)
    {
        float len = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        float scale = 1.0f / (-len >= 0.0f ? 1.0f : len);
        v[0] = v[0] * scale;
        v[1] = scale * v[1];
        v[2] = scale * v[2];
    }

    /// <summary>
    /// t6mp 005e2100 with a zero origin row: out[i] = (axis[i].y * v.y + axis[i].x * v.x) + axis[i].z * v.z.
    /// </summary>
    static void VehAxisTransform(ReadOnlySpan<float> v, in Vector3 forward, in Vector3 right, in Vector3 up, Span<float> result)
    {
        float x = v[0] - 0.0f, y = v[1] - 0.0f, z = v[2] - 0.0f;
        result[0] = forward.Y * y + forward.X * x + forward.Z * z;
        result[1] = right.Y * y + right.X * x + right.Z * z;
        result[2] = up.Y * y + up.X * x + up.Z * z;
    }

    // ===== t6mp 00866850: VEH_UpdateAIMove(ent in eax) (server 00610a70) =====
    // The think of a vehicle with a script goal, by move state: MOVE runs the goal step of the def's kind (aircraft types
    // 6 / 3, boat type 4, else ground), HOVER the hover step, PLANE_ONCURVE / PLANE_FREE the plane curve states.
    void VEH_UpdateAIMove(uint ent)
    {
        using var scope = T6Profile.Scope(T6ProfileScopes.VehMove);
        uint veh = VehicleOf(ent);
        switch (mem.I32(veh + VH.moveState))
        {
            case VEH_MOVESTATE_MOVE:
            {
                uint def = VehDefOf(veh);
                Span<float> goal = stackalloc float[3];
                goal[0] = mem.F32(veh + VH.goalPosition);
                goal[1] = mem.F32(veh + VH.goalPosition + 4);
                goal[2] = mem.F32(veh + VH.goalPosition + 8);
                if (G_IsVehicleAircraft(def))
                {
                    Span<float> steered = stackalloc float[3];
                    VEH_UpdateMoveToGoalAircraft(steered, ent, goal);                           // 00866899
                }
                else if (VehDefType(def) == VEH_TYPE_BOAT)
                    VEH_UpdateMoveToGoalBoat(ent, goal);                                        // 008668bc 00865fd0
                else
                    VEH_UpdateMoveToGoal(ent, goal);                                            // 008668cb 00864df0
                break;
            }
            case VEH_MOVESTATE_HOVER:
                VEH_UpdateHover(ent);                                                           // 008668da 00866750
                break;
            case VEH_MOVESTATE_PLANE_ONCURVE:
                VEH_UpdatePlaneOnCurve(ent);                                                    // 00861c00
                break;
            case VEH_MOVESTATE_PLANE_FREE:
                VEH_UpdatePlaneFree(ent);
                break;
        }
    }

    // ===== t6mp 00707ac0: VEH_GetNewSpeedAndAccel(veh, dt, hovering, speedScale, newSpeed, accelMax) (server 0060e430) =====
    // The speed to hold and its acceleration / deceleration: hovering, the hover's; manual mode 1 the script's speed,
    // mode 2 the path's speed (both with the script's accel / decel); else the path speed (flags & 4) or the def's max
    // speed with the def's accel and half of it as deceleration. A stopping vehicle moves its speed toward 0 by decel * dt
    // (and reports decel), else toward the target by accel * dt. Manual mode 2 ends when the speed is reached.
    void VEH_GetNewSpeedAndAccel(uint veh, float dt, bool hovering, float speedScale, out float newSpeed, out float accelMax)
    {
        float target, accel, decel;
        if (hovering)
        {
            target = mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed);
            accel = mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel);
            decel = accel * 0.5f;
        }
        else
        {
            int manualMode = mem.I32(veh + VH.manualMode);
            if (manualMode == 1 || manualMode == 2)
            {
                target = manualMode == 1 ? mem.F32(veh + VH.manualSpeed) : mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.speed);
                accel = mem.F32(veh + VH.manualAccel);
                decel = mem.F32(veh + VH.manualDecel);
            }
            else
            {
                var z = Database.Memory;
                uint def = VehDefOf(veh);
                target = (mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) != 0
                    ? mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.speed)
                    : z.F32(def + VD.maxSpeed);
                accel = z.F32(def + VD.accel);
                decel = accel * 0.5f;
            }
        }
        target = target * speedScale;
        float speed = mem.F32(veh + VH.speed);
        float result;
        if (mem.I32(veh + VH.stopping) != 0)
        {
            float step = decel * dt;
            if (0.0f > speed)
            {
                result = step + speed;
                if (result > 0.0f)
                    result = 0.0f;
            }
            else
            {
                result = speed - step;
                if (0.0f > result)
                    result = 0.0f;
            }
            accelMax = decel;
        }
        else
        {
            float step = accel * dt;
            if (target > speed)
            {
                result = step + speed;
                if (result > target)
                    result = target;
            }
            else
            {
                result = speed - step;
                if (target > result)
                    result = target;
            }
            accelMax = accel;
        }
        newSpeed = result;
        if (mem.I32(veh + VH.manualMode) == 2 && mem.F32(veh + VH.speed) == result)
            mem.I32(veh + VH.manualMode) = 0;
    }

    // ===== t6mp 00861760: VEH_UpdateMove_CheckStop(veh in eax, dist) (server 0060e350) =====
    // Whether the vehicle must brake now to stop at the goal: with the speed it would have next frame (toward the script
    // speed by manualAccel), the braking distance v^2 / (2 * manualDecel) reaches the remaining distance. Sets
    // veh->stopping and returns the part of the frame still driven at speed: 0.05 unless the braking point lies inside
    // this frame, then 0.05 - (dist - brakeDist) / speed clamped to [0, 0.05].
    float VEH_UpdateMove_CheckStop(uint veh, float dist)
    {
        float speed = mem.F32(veh + VH.speed);
        float target = mem.F32(veh + VH.manualSpeed);
        float step = mem.F32(veh + VH.manualAccel) * VehFrameTime;
        float newSpeed;
        if (target > speed)
        {
            newSpeed = step + speed;
            if (newSpeed > target)
                newSpeed = target;
        }
        else
        {
            newSpeed = speed - step;
            if (target > newSpeed)
                newSpeed = target;
        }
        float stopDist = newSpeed / mem.F32(veh + VH.manualDecel);
        stopDist = stopDist * (newSpeed * 0.5f);
        float remaining = dist - newSpeed * VehFrameTime;
        if (!(stopDist >= remaining) || !(speed > 0.0f))
        {
            mem.I32(veh + VH.stopping) = 0;
            return VehFrameTime;
        }
        if (!(dist > stopDist))
        {
            mem.I32(veh + VH.stopping) = 1;
            return VehFrameTime;
        }
        float t = VehFrameTime - (dist - stopDist) / speed;
        float capped = t - VehFrameTime >= 0.0f ? VehFrameTime : t;
        mem.I32(veh + VH.stopping) = 1;
        return -t >= 0.0f ? 0.0f : capped;
    }

    // ===== t6mp 00860c80: VEH_UpdateMove_GetDesiredYaw(veh in eax, dir in edx) (server 0060d290) =====
    // The yaw to turn to this frame. A look-at entity (lookAtEnt): the yaw to it, and dir becomes the vector to it. A
    // goal yaw applies once the vehicle is stopping (or hovering) and the time to stop is no longer than the time the
    // yaw needs; else a target yaw; else, moving and not nearly vertical, the yaw of dir; else the current yaw.
    float VEH_UpdateMove_GetDesiredYaw(uint veh, Span<float> dir)
    {
        ushort lookAt = mem.U16(veh + VH.lookAtEnt);
        if (lookAt != 0)
        {
            uint target = T6GameMemory.Ent(lookAt - 1) + GE.r_currentOrigin;                    // 00860c95: g_entities[number - 1].r.currentOrigin
            dir[0] = mem.F32(target) - mem.F32(veh + VH.phys + VP.origin);
            dir[1] = mem.F32(target + 4) - mem.F32(veh + VH.phys + VP.origin + 4);
            dir[2] = mem.F32(target + 8) - mem.F32(veh + VH.phys + VP.origin + 8);
            return VehVecToYaw(dir);
        }
        int moveState = mem.I32(veh + VH.moveState);
        if (mem.I32(veh + VH.hasGoalYaw) != 0 && (mem.I32(veh + VH.stopping) != 0 || moveState == VEH_MOVESTATE_HOVER))
        {
            float maxYawVel = mem.F32(veh + VH.phys + VP.maxAngleVel + 4);
            float goalYaw = mem.F32(veh + VH.goalYaw);
            float stopTime = mem.F32(veh + VH.speed) / mem.F32(veh + VH.manualDecel);
            float yawTime = maxYawVel / mem.F32(veh + VH.phys + VP.yawAccel);
            yawTime = yawTime * 2.0f;
            float rampAngle = maxYawVel * 0.5f * yawTime;
            float remaining = MathF.Abs(VehAngleNormalize180(goalYaw - mem.F32(veh + VH.phys + VP.angles + 4)));
            if (stopTime > yawTime && remaining > rampAngle)
                yawTime = yawTime + (remaining - rampAngle) / maxYawVel;
            if (yawTime >= stopTime)
                return goalYaw;
        }
        if (mem.I32(veh + VH.hasTargetYaw) != 0)
            return mem.F32(veh + VH.targetYaw);
        if (moveState != VEH_MOVESTATE_HOVER)
        {
            float vertical = MathF.Abs((dir[1] + dir[0]) * 0.0f + dir[2]);                       // 00860e22: the dot with (0, 0, 1)
            if (0.98f > vertical)
                return VehVecToYaw(dir);
        }
        return mem.F32(veh + VH.phys + VP.angles + 4);
    }

    // ===== t6mp 008613b0: VEH_CheckHorizontalVelocityToGoal(accel in ecx, vecToGoal in edx, veh, accelMax) (server 0060dc20) =====
    // Closer than a unit: nothing. Stopping at the goal and still moving after this frame's acceleration: the speed is
    // held under the braking curve v^2 / (2 * dist) per frame (and the acceleration re-capped). Otherwise, when the
    // velocity misses the goal sideways by more than the distance, the velocity is bent toward it: the turn radius of
    // the miss gives a centripetal speed loss, applied to the velocity and added to the acceleration.
    void VEH_CheckHorizontalVelocityToGoal(uint veh, ReadOnlySpan<float> vecToGoal, float accelMax, Span<float> accel)
    {
        float dist = MathF.Sqrt(vecToGoal[0] * vecToGoal[0] + vecToGoal[1] * vecToGoal[1]);
        if (1.0f > dist)
            return;
        uint vel = veh + VH.phys + VP.vel;
        float velX = mem.F32(vel), velY = mem.F32(vel + 4);
        float speed = MathF.Sqrt(velX * velX + velY * velY);
        int stopAtGoal = mem.I32(veh + VH.stopAtGoal);
        if (stopAtGoal != 0)
        {
            float nx = velX + accel[0];
            float ny = accel[1] + velY;
            float newSpeed = MathF.Sqrt(ny * ny + nx * nx);
            if (newSpeed > 0.0f)
            {
                float current = MathF.Sqrt(velX * velX + velY * velY);
                float brake = speed * speed / (dist * 2.0f) * VehFrameTime;
                if (!(brake > MathF.Abs(newSpeed - current)))
                    return;
                float scale = (current - brake) / newSpeed;
                ny = ny * scale;
                nx = nx * scale;
                nx = nx - mem.F32(vel);
                accel[0] = nx;
                ny = ny - mem.F32(vel + 4);
                accel[1] = ny;
                float az = accel[2];
                float len = MathF.Sqrt(nx * nx + ny * ny + az * az);
                if (!(len > accelMax))
                    return;
                float cap = accelMax / len;
                accel[0] = nx * cap;
                accel[1] = accel[1] * cap;
                accel[2] = az * cap;
                return;
            }
        }
        float goalX = vecToGoal[0], goalY = vecToGoal[1];
        float cross = MathF.Abs(goalX * velY + goalY * -velX);
        if (!(cross > dist))
            return;
        float dot = velY * goalY + goalX * velX;
        float invSpeed = 1.0f / speed;
        float side = invSpeed * cross;
        float along = invSpeed * dot;
        float radius = (along * along + side * side) / (side * 2.0f);
        if (!(radius > 1.0f))
            return;
        float speedSq = speed * speed;
        if (!(speedSq > radius * accelMax))
            return;
        float centripetal = speedSq / radius;
        if (centripetal > speed)
            centripetal = speed;
        float ability = stopAtGoal != 0 ? 1.0f : mem.F32(veh + VH.turningAbility);
        float k = centripetal * ability * invSpeed * -VehFrameTime;
        float dx = velX * k;
        mem.F32(vel) = velX + dx;
        float dy = velY * k;
        mem.F32(vel + 4) = mem.F32(vel + 4) + dy;
        accel[0] = dx + accel[0];
        accel[1] = accel[1] + dy;
    }

    // ===== t6mp 00861650: VEH_CheckVerticalVelocityToGoal(accel in edi, veh in esi, zToGoal) (server 0060df70) =====
    // Braking vertically toward the goal height (the acceleration opposes a velocity that points at the goal): when the
    // braking would take longer than the time to the goal at half speed, the vertical acceleration becomes
    // -vel.z * dt / time, capped to 3 frames of manualAccel, and its change is applied to the velocity at once. The sum
    // is taken on the x87 stack (one rounding).
    void VEH_CheckVerticalVelocityToGoal(uint veh, float zToGoal, Span<float> accel)
    {
        float accelZ = accel[2];
        float velZ = mem.F32(veh + VH.phys + VP.vel + 8);
        if (0.001f > MathF.Abs(accelZ) || 0.001f > MathF.Abs(velZ))
            return;
        if (!(0.0f > accelZ * velZ))
            return;
        if (!(velZ * zToGoal > 0.0f))
            return;
        float time = zToGoal / (velZ * 0.5f);
        float brakeTime = velZ * VehFrameTime * (-1.0f / accelZ);
        if (!(brakeTime > time))
            return;
        float wanted = velZ * -VehFrameTime / time;
        if (!(wanted * wanted > accelZ * accelZ))
            return;
        float cap = mem.F32(veh + VH.manualAccel) * VehFrameTime * 3.0f;
        float clamped = VehClamp(wanted, -cap, cap);
        mem.F32(veh + VH.phys + VP.vel + 8) = (float)((double)clamped - (double)accelZ + (double)mem.F32(veh + VH.phys + VP.vel + 8));   // 0086173d: x87
        accel[2] = clamped;
    }

    // ===== t6mp 00861940: VEH_UpdateAngle(phys in eax, index in ecx, target, accel) (server 0060eec0) =====
    // One angle toward a target with an angular velocity accelerated by accel, capped by maxAngleVel[index] and by the
    // velocity that reaches the target in one frame (diff * 20). Within 0.01 degrees and nearly still: snapped.
    void VEH_UpdateAngle(uint phys, int index, float target, float accel)
    {
        uint angle = phys + VP.angles + (uint)index * 4, rotVel = phys + VP.rotVel + (uint)index * 4;
        float diff = VehAngleNormalize180(target - mem.F32(angle));
        if (0.0001f > diff * diff)
        {
            float v = mem.F32(rotVel);
            if (0.0025f > v * v)
            {
                mem.F32(rotVel) = 0.0f;
                mem.F32(angle) = target;
                return;
            }
        }
        float a = accel;
        if (0.0f > diff)
            a = -a;
        float vel = a * VehFrameTime + mem.F32(rotVel);
        mem.F32(rotVel) = vel;
        float max = mem.F32(phys + VP.maxAngleVel + (uint)index * 4);
        float capped = vel - max >= 0.0f ? max : vel;
        float limited = -max - vel >= 0.0f ? -max : capped;
        float reach = diff * 20.0f;
        mem.F32(rotVel) = limited;
        if (MathF.Abs(limited) > MathF.Abs(reach))
            mem.F32(rotVel) = reach;
        float next = mem.F32(rotVel) * VehFrameTime + mem.F32(angle);
        mem.F32(angle) = next;
        mem.F32(angle) = VehAngleNormalize180(next);
    }

    // ===== t6mp 00860970: VEH_UpdateAngleAndAngularVel(phys in eax, index in ecx, target, accel, decel, overShoot) (server 0060cf40) =====
    // One angle toward a target with an accelerate / decelerate profile: while the velocity points at the target and the
    // braking angle v^2 / (2 * decel) * (1 - overShoot) covers the remaining angle the velocity goes to 0 by decel, else
    // to the max velocity (signed toward the target) by accel. Arriving within the frame snaps the angle.
    void VEH_UpdateAngleAndAngularVel(uint phys, int index, float target, float accel, float decel, float overShoot)
    {
        uint angle = phys + VP.angles + (uint)index * 4, rotVel = phys + VP.rotVel + (uint)index * 4;
        float diff = VehAngleNormalize180(target - mem.F32(angle));
        if (0.0001f > diff * diff)
        {
            float v = mem.F32(rotVel);
            if (0.0025f > v * v)
            {
                mem.F32(rotVel) = 0.0f;
                mem.F32(angle) = target;
                return;
            }
        }
        float vel = mem.F32(rotVel);
        float wanted = mem.F32(phys + VP.maxAngleVel + (uint)index * 4);
        float speed = MathF.Abs(vel);
        float rate = accel;
        if (vel * diff >= 0.0f)
        {
            float brakeAngle = speed / decel * (speed * 0.5f) * (1.0f - overShoot);
            if (brakeAngle >= MathF.Abs(diff))
            {
                wanted = 0.0f;
                rate = decel;
            }
        }
        if (0.0f > diff)
            wanted = -wanted;
        float step = rate * VehFrameTime;
        if (step > speed && speed * VehFrameTime > MathF.Abs(diff))
        {
            mem.F32(angle) = target;
            mem.F32(rotVel) = 0.0f;
            return;
        }
        float next;
        if (wanted > vel)
        {
            next = vel + step;
            if (next > wanted)
                next = wanted;
        }
        else
        {
            next = vel - step;
            if (wanted > next)
                next = wanted;
        }
        mem.F32(rotVel) = next;
        float moved = next * VehFrameTime + mem.F32(angle);
        mem.F32(angle) = moved;
        mem.F32(angle) = VehAngleNormalize180(moved);
    }

    // ===== t6mp 00860e60: VEH_UpdateYawAndNotify(ent, yaw) (server 0060d4c0) =====
    // Turns the yaw toward `yaw` (the caller's desired yaw; a goal or target yaw only decides the notify and the
    // overshoot). A new desired yaw ends the slow-down phase; in that phase, or within 15 degrees without a goal / target
    // yaw still more than 1.5 degrees away, the yaw rates are scaled by 0.2. With a goal or target yaw more than 1.5
    // degrees away before the step: a reversal of the yaw velocity starts the slow-down phase, and crossing or reaching
    // (1.5 degrees) the yaw notifies "goal_yaw".
    void VEH_UpdateYawAndNotify(uint ent, float yaw)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        int hasGoalYaw = mem.I32(veh + VH.hasGoalYaw);
        float aim = hasGoalYaw != 0 ? mem.F32(veh + VH.goalYaw)
            : mem.I32(veh + VH.hasTargetYaw) != 0 ? mem.F32(veh + VH.targetYaw) : yaw;
        float away = MathF.Abs(VehAngleSubtract(mem.F32(phys + VP.angles + 4), aim));
        bool turning = (hasGoalYaw != 0 || mem.I32(veh + VH.hasTargetYaw) != 0) && away >= 1.5f;
        if (!(yaw == mem.F32(veh + VH.prevGoalYaw)))
        {
            mem.I32(veh + VH.yawSlowDown) = 0;
            mem.F32(veh + VH.prevGoalYaw) = yaw;
        }
        float oldRotVel = mem.F32(phys + VP.rotVel + 4);
        float decel = mem.F32(phys + VP.yawDecel);
        float accel = mem.F32(phys + VP.yawAccel);
        if (mem.I32(veh + VH.yawSlowDown) != 0 || (!turning && 15.0f > away))
        {
            decel = VehYawSlowDownScale * decel;
            accel = accel * VehYawSlowDownScale;
        }
        float overShoot = hasGoalYaw != 0 || mem.I32(veh + VH.hasTargetYaw) != 0 ? mem.F32(veh + VH.yawOverShoot) : 0.0f;
        VEH_UpdateAngleAndAngularVel(phys, 1, yaw, accel, decel, overShoot);                     // 00860fa8 00860970
        if (!turning)
            return;
        if (0.0f > mem.F32(phys + VP.rotVel + 4) * oldRotVel)
            mem.I32(veh + VH.yawSlowDown) = 1;
        float target = mem.I32(veh + VH.hasGoalYaw) != 0 ? mem.F32(veh + VH.goalYaw) : mem.F32(veh + VH.targetYaw);
        float left = VehAngleSubtract(mem.F32(phys + VP.angles + 4), target);
        if (0.0f > left * away || 1.5f >= MathF.Abs(left))
            VehNotify(ent, "goal_yaw", 0); // 00861047 00415b40
    }

    // ===== t6mp 00864b60: VEH_UpdateMove_CheckGoalAndNearGoal(goalPos in eax, ent) (server 0060e0a0) =====
    // The distance to the goal (3D for an aircraft, 2D else; on a custom / AI path the vehicle's goalPosition through
    // the path offset; a path goal without a path: nothing). Inside nearGoalNotifyDist plus one frame of travel:
    // "near_goal". Not stopping at the goal: inside one frame of travel "goal" (a non-Nitrous ground vehicle stops
    // moving). Stopping at the goal: inside the hover radius, or with no hover radius within 2 units (unless already
    // stopping) at 2 units per second or less: a helicopter starts to hover (unless on a path), the others stop; with no
    // hover radius the velocity and acceleration are zeroed; "near_goal" and "goal".
    bool VEH_UpdateMove_CheckGoalAndNearGoal(uint ent, ReadOnlySpan<float> goalPos)
    {
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        Span<float> goal = stackalloc float[3];
        if ((mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) != 0)
        {
            if (mem.U32(veh + VH.pathPos + GL.vehicle_pathpos_t.customPath) == 0 && mem.U32(veh + VH.pathPos + GL.vehicle_pathpos_t.aiPath) == 0)
                return false;
            goal[0] = mem.F32(veh + VH.goalPosition);
            goal[1] = mem.F32(veh + VH.goalPosition + 4);
            goal[2] = mem.F32(veh + VH.goalPosition + 8);
            VEH_UpdatePathOffset(veh, def, goal, default);                                      // 00864bd7 004929c0
        }
        else
        {
            goal[0] = goalPos[0];
            goal[1] = goalPos[1];
            goal[2] = goalPos[2];
        }
        bool aircraft = G_IsVehicleAircraft(def);
        float dx = goal[0] - mem.F32(veh + VH.phys + VP.origin);
        float dy = goal[1] - mem.F32(veh + VH.phys + VP.origin + 4);
        float distSq = dy * dy + dx * dx;
        if (aircraft)
        {
            float dz = goal[2] - mem.F32(veh + VH.phys + VP.origin + 8);
            distSq = distSq + dz * dz;
        }
        float nearDist = mem.F32(veh + VH.nearGoalNotifyDist);
        if (!(nearDist == 0.0f))
        {
            float reach = mem.F32(veh + VH.speed) * VehFrameTime + nearDist;
            if (reach * reach > distSq)
                VehNotify(ent, "near_goal", 0);   // 00864c8f
        }
        if (mem.I32(veh + VH.stopAtGoal) == 0)
        {
            float travel = mem.F32(veh + VH.speed) * VehFrameTime;
            if (!(travel * travel >= distSq))
                return false;
            if (!G_IsVehicleAircraft(def) && mem.U32(veh + VH.nitrousVehicle) == 0)
                mem.I32(veh + VH.moveState) = VEH_MOVESTATE_STOP;
            VehNotify(ent, "goal", 0);     // 00864dd5
            return true;
        }
        float hoverRadius = mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius);
        if (!(hoverRadius == 0.0f))
        {
            if (!(hoverRadius * hoverRadius >= distSq))
                return false;
        }
        else
        {
            if (mem.I32(veh + VH.stopping) == 0 && !(4.0f >= distSq))
                return false;
            if (!(2.0f >= mem.F32(veh + VH.speed)))
                return false;
        }
        if (VehDefType(def) == VEH_TYPE_HELICOPTER)
        {
            if ((mem.I32(veh + VH.flags) & VEH_FLAG_ON_PATH) == 0)
                mem.I32(veh + VH.moveState) = VEH_MOVESTATE_HOVER;
        }
        else
            mem.I32(veh + VH.moveState) = VEH_MOVESTATE_STOP;
        if (mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius) == 0.0f)
        {
            for (uint i = 0; i < 3; ++i)
            {
                mem.F32(veh + VH.phys + VP.accel + i * 4) = 0.0f;
                mem.F32(veh + VH.phys + VP.vel + i * 4) = 0.0f;
            }
        }
        VehNotify(ent, "near_goal", 0);     // 00864d6f
        VehNotify(ent, "goal", 0);          // 00864d7e
        return true;
    }

    // ---- the avoid nodes ----

    /// <summary>s_avoidNodes[150] (t6mp 024a7dc8, 0x14 bytes each: origin, radius, height; the array ends where the AI
    /// vehicle paths begin, 024a8980) and s_numAvoidNodes (024b4c48). The vehicle path code fills them (its reset is
    /// t6mp 004451c0); the detour of VEH_UpdateAvoidance reads them.</summary>
    internal const uint VehAvoidNodesAddress = 0x024a7dc8, VehNumAvoidNodesAddress = 0x024b4c48;
    internal const int VehAvoidNodeSize = 0x14, VehMaxAvoidNodes = 150;

    bool vehAvoidNodesMapped_;

    internal void MapVehicleAvoidNodes()
    {
        if (vehAvoidNodesMapped_)
            return;
        mem.MapGlobal(VehAvoidNodesAddress, VehMaxAvoidNodes * VehAvoidNodeSize, "s_avoidNodes (vehicle avoid nodes)");
        mem.MapGlobal(VehNumAvoidNodesAddress, 4, "s_numAvoidNodes");
        vehAvoidNodesMapped_ = true;
    }

    // ===== t6mp 00860630: VEH_UpdateAvoidance(goal in eax, pos in edi, newGoalPos in esi, radius, height) (server 0060c2d0) =====
    // For every avoid node (a vertical cylinder: origin, radius, height) the straight line from pos to the goal passes
    // through, nearest first: when the vehicle's bottom is above the node by more than `height` the new goal goes over it
    // (the node's top plus 10 * height, pushed one node radius along the line); else around it (the closest point of
    // the line pushed out to the combined radius, then the same distance beyond it along the new direction, which also
    // replaces the line's direction for the following nodes). Retail's z of the line is pos.z - pos.z (0).
    void VEH_UpdateAvoidance(uint pos, ReadOnlySpan<float> goal, float radius, float height, Span<float> newGoalPos)
    {
        if (!vehAvoidNodesMapped_)
            return;                                                                             // no node was ever stored (s_numAvoidNodes 0)
        int count = mem.I32(VehNumAvoidNodesAddress);
        if (count <= 0)
            return;
        float best = 9999999.0f;
        float dirX = goal[0] - mem.F32(pos);
        float dirY = goal[1] - mem.F32(pos + 4);
        float posZ = mem.F32(pos + 8);
        float dirZ = posZ - posZ;
        float len = MathF.Sqrt(dirY * dirY + dirX * dirX + dirZ * dirZ);
        float inv = 1.0f / len;
        dirX = dirX * inv;
        dirY = dirY * inv;
        dirZ = dirZ * inv;
        Span<float> v = stackalloc float[3];
        for (int i = 0; i < count; ++i)
        {
            uint node = VehAvoidNodesAddress + (uint)(i * VehAvoidNodeSize);
            float nodeX = mem.F32(node), nodeY = mem.F32(node + 4);
            float curZ = mem.F32(pos + 8);
            float t = (nodeY - mem.F32(pos + 4)) * dirY + (nodeX - mem.F32(pos)) * dirX + (posZ - curZ) * dirZ;
            float nodeHeight = mem.F32(node + 0x10);
            float zd = curZ - height - (nodeHeight + mem.F32(node + 8));
            if (0.0f > t || t > len || zd > 0.0f || -nodeHeight > zd)
                continue;
            float cx = dirX * t + mem.F32(pos) - nodeX;
            float cy = dirY * t + mem.F32(pos + 4) - nodeY;
            float cz = dirZ * t + mem.F32(pos + 8) - posZ;
            float dist = MathF.Sqrt(cy * cy + cx * cx + cz * cz);
            float reach = radius + mem.F32(node + 0xc);
            if (!(reach > dist) || !(best > t))
                continue;
            best = t;
            if (dist > MathF.Abs(zd) + height)
            {
                float push = mem.F32(node + 0xc);
                newGoalPos[0] = nodeX;
                newGoalPos[1] = nodeY;
                newGoalPos[2] = height * 10.0f + mem.F32(node + 0x10) + mem.F32(node + 8);
                newGoalPos[0] = dirX * push + newGoalPos[0];
                newGoalPos[1] = dirY * push + newGoalPos[1];
                newGoalPos[2] = dirZ * push + newGoalPos[2];
            }
            else
            {
                v[0] = cx;
                v[1] = cy;
                v[2] = cz;
                VehVec3Normalize(v);                                                            // 00860897 004299a0
                float ox = v[0] * reach + nodeX;
                float oy = v[1] * reach + nodeY;
                float oz = v[2] * reach + posZ;
                newGoalPos[0] = ox;
                newGoalPos[1] = oy;
                newGoalPos[2] = oz;
                v[0] = ox - mem.F32(pos);
                v[1] = oy - mem.F32(pos + 4);
                v[2] = oz - mem.F32(pos + 8);
                VehVec3Normalize(v);                                                            // 00860907
                dirX = v[0];
                dirY = v[1];
                dirZ = v[2];
                newGoalPos[0] = dirX * len + mem.F32(pos);
                newGoalPos[1] = dirY * len + mem.F32(pos + 4);
                newGoalPos[2] = dirZ * len + mem.F32(pos + 8);
            }
        }
    }

    // ---- the acceleration tilt ----

    /// <summary>t6mp 004ba190: `current` moved toward `target` by (target - current) * rate * dt; a difference of 0.001
    /// or less, or a step larger than the difference, lands on the target.</summary>
    static float VehApproach(float target, float current, float rate, float dt)
    {
        float diff = target - current;
        float step = diff * rate * dt;
        float size = MathF.Abs(diff);
        if (size > 0.001f && !(MathF.Abs(step) > size))
            return step + current;
        return target;
    }

    /// <summary>t6mp 006ec080: VehApproach for angles: the target is first brought within 180 degrees of the current
    /// angle, and the result is normalized to [-180, 180) on the x87 stack.</summary>
    static float VehApproachAngle(float target, float current, float rate, float dt)
    {
        if (target - current > 180.0f)
        {
            do
                target = target - 360.0f;
            while (target - current > 180.0f);
        }
        if (-180.0f > target - current)
        {
            do
                target = target + 360.0f;
            while (-180.0f > target - current);
        }
        float diff = target - current;
        float step = diff * rate * dt;
        float size = MathF.Abs(diff);
        float value = size > 0.001f && !(MathF.Abs(step) > size) ? step + current : target;
        double p = (double)value * (double)T6PmoveShared.Inv360;                                 // 006ec12b: x87
        float x = (float)p;
        return (float)(((double)x - Math.Floor(p + 0.5)) * 360.0);
    }

    /// <summary>t6mp 006c32d0: the pitch (atan2 of z over the horizontal length, negated, degrees) and yaw (atan2 of
    /// y over x, degrees, not wrapped) of a velocity; a vertical one is pitch 90 (down or zero) or -90, yaw 0.</summary>
    static void VehVelocityToPitchYaw(ReadOnlySpan<float> v, out float pitch, out float yaw)
    {
        if (v[1] == 0.0f && v[0] == 0.0f)
        {
            yaw = 0.0f;
            pitch = -v[2] >= 0.0f ? 90.0f : -90.0f;
            return;
        }
        yaw = (float)T6Sse2Atan2.Atan2((double)v[1], (double)v[0]) * 180.0f * T6PmoveShared.InvPi;
        float forward = MathF.Sqrt(v[0] * v[0] + v[1] * v[1]);
        pitch = (float)T6Sse2Atan2.Atan2((double)v[2], (double)forward) * -180.0f * T6PmoveShared.InvPi;
    }

    // ===== t6mp 004b6530: VEH_UpdateTiltForAcceleration(phys, def, vel, prevVel, maxAccel, scale) (server 0061edc0) =====
    // The body tilt an acceleration produces: the velocity change (vel - prevVel * scale, capped to maxAccel) in the
    // frame of the yaw (and pitch for a plane) gives a pitch fraction (helicopter: forward accel / maxAccel *
    // tiltFromAcceleration[0]; boat: -up accel ..., never positive; plane: the velocity's pitch over maxBodyPitch) and a
    // roll fraction (side accel / maxAccel * tiltFromAcceleration[1]), each within [-1, 1]. The fractions are smoothed
    // into phys.bodyTilt; helicopter and boat pitch = maxBodyPitch * tilt smoothed from the previous pitch; the roll
    // = maxBodyRoll * tilt, smoothed for a helicopter, rate limited (rotRate, rotAccel) for the others.
    void VEH_UpdateTiltForAcceleration(uint phys, uint def, ReadOnlySpan<float> vel, ReadOnlySpan<float> prevVel, float maxAccel, float scale)
    {
        var z = Database.Memory;
        int type = VehDefType(def);
        Vector3 angles = new(type == VEH_TYPE_PLANE ? mem.F32(phys + VP.angles) : 0.0f, mem.F32(phys + VP.angles + 4), 0.0f);
        T6View.AngleVectors(angles, out Vector3 forward, out Vector3 right, out Vector3 up);   // 004b657f 0056bdc0
        Span<float> change = stackalloc float[3];
        change[0] = mem.F32(phys + VP.vel) - prevVel[0] * scale;
        change[1] = mem.F32(phys + VP.vel + 4) - prevVel[1] * scale;
        change[2] = mem.F32(phys + VP.vel + 8) - prevVel[2] * scale;
        float len = MathF.Sqrt(change[1] * change[1] + change[0] * change[0] + change[2] * change[2]);
        if (len > maxAccel)
        {
            float cap = maxAccel / len;
            change[0] = change[0] * cap;
            change[1] = change[1] * cap;
            change[2] = change[2] * cap;
        }
        Span<float> body = stackalloc float[3];
        VehAxisTransform(change, forward, right, up, body);                                     // 004b6653 005e2100
        float pitchFrac;
        if (type == VEH_TYPE_HELICOPTER)
            pitchFrac = body[0] / maxAccel * z.F32(def + VD.tiltFromAcceleration);
        else if (type == VEH_TYPE_PLANE)
        {
            VehVelocityToPitchYaw(vel, out float velPitch, out _);                              // 004b668b 006c32d0
            pitchFrac = velPitch / z.F32(def + VD.maxBodyPitch);
        }
        else if (type == VEH_TYPE_BOAT)
        {
            pitchFrac = -(body[2] / maxAccel) * z.F32(def + VD.tiltFromAcceleration);
            if (pitchFrac > 0.0f)
                pitchFrac = 0.0f;
        }
        else
            throw Trap(0x004b66d1, "VEH_UpdateTiltForAcceleration: a ground vehicle reads an uninitialised stack float as its pitch fraction in retail");
        float pitchTilt = VehClamp(pitchFrac, -1.0f, 1.0f);
        float rollFrac = VehClamp(body[1] / maxAccel * z.F32(def + VD.tiltFromAcceleration + 4), -1.0f, 1.0f);
        if (type == VEH_TYPE_HELICOPTER)
            pitchTilt = VehApproach(pitchTilt, mem.F32(phys + VP.bodyTilt), VehTiltFracRate, VehFrameTime);
        mem.F32(phys + VP.bodyTilt) = pitchTilt;
        float rollTilt = VehApproach(rollFrac, mem.F32(phys + VP.bodyTilt + 4), VehTiltFracRate, VehFrameTime);
        mem.F32(phys + VP.bodyTilt + 4) = rollTilt;
        float pitch = type is VEH_TYPE_HELICOPTER or VEH_TYPE_BOAT
            ? z.F32(def + VD.maxBodyPitch) * mem.F32(phys + VP.bodyTilt)
            : mem.F32(phys + VP.angles);
        float roll = z.F32(def + VD.maxBodyRoll) * rollTilt;
        if (type is VEH_TYPE_HELICOPTER or VEH_TYPE_BOAT)
            pitch = VehApproachAngle(pitch, mem.F32(phys + VP.prevAngles), VehTiltPitchRate, VehFrameTime);   // 004b6887 006ec080
        mem.F32(phys + VP.angles) = pitch;
        if (type == VEH_TYPE_HELICOPTER)
        {
            mem.F32(phys + VP.angles + 8) = VehApproachAngle(roll, mem.F32(phys + VP.prevAngles + 8), VehTiltPitchRate, VehFrameTime);
            return;
        }
        float wanted = VehAngleNormalize180(roll - mem.F32(phys + VP.angles + 8)) * 20.0f;
        float rotRate = z.F32(def + VD.rotRate);
        float rollVel = VehClamp(wanted, -rotRate, rotRate);
        float rotAccel = z.F32(def + VD.rotAccel);
        float rollAccel = VehClamp((rollVel - mem.F32(phys + VP.rotVel + 8)) * 20.0f, -rotAccel, rotAccel);
        float newVel = rollAccel * VehFrameTime + mem.F32(phys + VP.rotVel + 8);
        mem.F32(phys + VP.rotVel + 8) = newVel;
        mem.F32(phys + VP.angles + 8) = VehAngleNormalize180(newVel * VehFrameTime + mem.F32(phys + VP.angles + 8));
    }

    // ---- avoidance agents (the Avoid_* system of the bots, T6Avoidance.cs) ----

    Func<int, int>? vehAvoidTeam_;
    Func<T6Avoidance.Agent, float, T6Avoidance.Plane[]>? vehAvoidPlanes_;

    /// <summary>Avoid_UpdateGoal (t6mp 00401810) for a vehicle: (handle, dt, pos, vel, goal, speed, team mask 0x1fe).</summary>
    void VehAvoidUpdateGoal(byte handle, uint pos, uint vel, Span<float> goal, ref float speed)
    {
        Vector3 g = new(goal[0], goal[1], goal[2]);
        avoidance.UpdateGoal(handle, new(mem.F32(pos), mem.F32(pos + 4), mem.F32(pos + 8)),
            new(mem.F32(vel), mem.F32(vel + 4), mem.F32(vel + 8)), ref g, ref speed, 0x1fe,
            vehAvoidTeam_ ??= AvoidTeam, vehAvoidPlanes_ ??= AvoidStaticPlanes);
        goal[0] = g.X;
        goal[1] = g.Y;
        goal[2] = g.Z;
    }

    // ===== t6mp 00865690: VEH_UpdateMoveToGoalAircraft(goalPos in eax, origin (out), ent) (server 0060f040) =====
    // One frame of a helicopter / plane toward a goal; the goal actually steered to is returned in `origin`.
    //   - the goal goes through the path offset, the avoid nodes and, for an avoidance agent with flags & 8, Avoid_UpdateGoal;
    //   - a helicopter on a path goal turns to the path's yaw; with the height lock (s.un2 bit 2) the goal's height is the
    //     height mesh under the predicted position plus the vehicle's bottom and heliHeightLockOffset;
    //   - the speed to hold (VEH_GetNewSpeedAndAccel, braking through VEH_UpdateMove_CheckStop when stopping at the
    //     goal) along the direction to the goal (a helicopter: its vertical part separately, capped by
    //     maxSpeedVertical; a plane: along its nose) gives a desired velocity; the change from the current velocity is
    //     capped to accelMax / 17.6 and corrected for the approach (horizontal, vertical);
    //   - not hovering and without flags & 1 the velocity is the desired one, else it is integrated from the
    //     acceleration (stored in phys.accel in inches);
    //   - the origin moves by the slide move (aircraft collision on a path goal or hovering) or by plain integration;
    //   - yaw (and a plane's pitch), body velocity, tilt; the avoidance agent, the path position, the goal notifies.
    void VEH_UpdateMoveToGoalAircraft(Span<float> origin, uint ent, ReadOnlySpan<float> goalPos)
    {
        var z = Database.Memory;
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        float desiredYaw = 0.0f;
        float dt = VehFrameTime;
        bool hovering = mem.I32(veh + VH.moveState) == VEH_MOVESTATE_HOVER;
        origin[0] = goalPos[0];
        origin[1] = goalPos[1];
        origin[2] = goalPos[2];
        VEH_UpdatePathOffset(veh, def, origin, default);                                        // 00865703 004929c0

        float absMinZ = MathF.Abs(mem.F32(phys + VP.mins + 8)), absMaxZ = MathF.Abs(mem.F32(phys + VP.maxs + 8));
        float height = absMaxZ - absMinZ >= 0.0f ? absMaxZ : absMinZ;
        float absMinX = MathF.Abs(mem.F32(phys + VP.mins)), absMaxX = MathF.Abs(mem.F32(phys + VP.maxs));
        float radiusX = absMaxX - absMinX >= 0.0f ? absMaxX : absMinX;
        float absMinY = MathF.Abs(mem.F32(phys + VP.mins + 4)), absMaxY = MathF.Abs(mem.F32(phys + VP.maxs + 4));
        float radius = absMaxY - absMinY >= 0.0f ? absMaxY : absMinY;
        if (radiusX - radius >= 0.0f)
            radius = radiusX;
        VEH_UpdateAvoidance(phys + VP.origin, origin, radius, height, origin);                  // 00865799 00860630

        uint vel = phys + VP.vel;
        byte avoidHandle = mem.U8(ent + (uint)GL.gentity_t.avoidHandle);
        float newSpeed, accelMax = 0.0f;
        if (avoidHandle != T6Avoidance.Invalid && (mem.I32(veh + VH.flags) & VEH_FLAG_AVOIDANCE) != 0)
        {
            float vx = mem.F32(vel), vy = mem.F32(vel + 4);
            mem.F32(veh + VH.speed) = MathF.Sqrt(vx * vx + vy * vy);
            VEH_GetNewSpeedAndAccel(veh, VehFrameTime, hovering, 1.0f, out newSpeed, out accelMax);   // 00865813
            VehAvoidUpdateGoal(avoidHandle, phys + VP.origin, vel, origin, ref newSpeed);       // 0086584c 00401810
            float vz = mem.F32(vel + 8);
            mem.F32(veh + VH.speed) = MathF.Sqrt(vz * vz + newSpeed * newSpeed);
        }
        bool helicopter = VehDefType(def) == VEH_TYPE_HELICOPTER;                               // 006d7b70
        if (helicopter && (mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) != 0)
        {
            mem.I32(veh + VH.hasTargetYaw) = 1;
            mem.F32(veh + VH.targetYaw) = mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.angles + 4);
        }
        if ((mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2) & 2) != 0)                     // 008658b7: the height lock
        {
            Span<float> point = stackalloc float[3];
            point[0] = mem.F32(phys + VP.origin) + mem.F32(vel);
            point[1] = mem.F32(vel + 4) + mem.F32(phys + VP.origin + 4);
            point[2] = mem.F32(phys + VP.mins + 8) + (mem.F32(vel + 8) + mem.F32(phys + VP.origin + 8));
            uint lockHeight = phys + VP.heliLockHeight;
            if (!CM_GetHeliHeight(point, 200.0f, ref mem.F32(lockHeight), false))
                CM_GetHeliHeight(point, 3000.0f, ref mem.F32(lockHeight), false);
            origin[2] = mem.F32(lockHeight) - mem.F32(phys + VP.mins + 8) + mem.F32(veh + VH.heliHeightLockOffset);
        }
        Span<float> vecToGoal = stackalloc float[3];
        vecToGoal[0] = origin[0] - mem.F32(phys + VP.origin);
        vecToGoal[1] = origin[1] - mem.F32(phys + VP.origin + 4);
        vecToGoal[2] = origin[2] - mem.F32(phys + VP.origin + 8);
        float dist = MathF.Sqrt(vecToGoal[1] * vecToGoal[1] + vecToGoal[0] * vecToGoal[0] + vecToGoal[2] * vecToGoal[2]);
        float invDist = 1.0f / dist;
        Span<float> dir = stackalloc float[3];
        dir[0] = vecToGoal[0] * invDist;
        dir[1] = vecToGoal[1] * invDist;
        dir[2] = vecToGoal[2] * invDist;
        if (dist > 0.0f)
        {
            float newVerticalSpeed = 0.0f;
            Span<float> prevVelocity = stackalloc float[3];
            prevVelocity[0] = mem.F32(vel);
            prevVelocity[1] = mem.F32(vel + 4);
            prevVelocity[2] = mem.F32(vel + 8);
            if (mem.I32(veh + VH.stopAtGoal) != 0)
                dt = VEH_UpdateMove_CheckStop(veh, dist);                                       // 00865a5a 00861760
            VEH_GetNewSpeedAndAccel(veh, dt, hovering, 1.0f, out newSpeed, out accelMax);        // 00865a8a
            Span<float> desired = stackalloc float[3];
            if (helicopter)
            {
                VEH_GetNewSpeedAndAccel(veh, dt, hovering, 1.0f, out newVerticalSpeed, out accelMax);   // 00865ac6
                float maxVertical = z.F32(def + VD.maxSpeedVertical);
                if (newVerticalSpeed > maxVertical)
                    newVerticalSpeed = maxVertical;
                desired[0] = dir[0] * newSpeed;
                desired[1] = dir[1] * newSpeed;
                desired[2] = dir[2] * newVerticalSpeed;
            }
            else
            {
                desiredYaw = VEH_UpdateMove_GetDesiredYaw(veh, dir);                            // 00865b54 00860c80
                T6View.AngleVectors(new(mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)),
                    out Vector3 nose, out _, out _);                                            // 00865b7b 0056bdc0
                desired[0] = nose.X * newSpeed;
                desired[1] = nose.Y * newSpeed;
                desired[2] = nose.Z * newSpeed;
            }
            Span<float> acceleration = stackalloc float[3];
            acceleration[2] = desired[2] - prevVelocity[2];
            acceleration[0] = desired[0] - prevVelocity[0];
            acceleration[1] = desired[1] - prevVelocity[1];
            float maxAccelScaled = accelMax * VehMphScale;
            VehVec3ClampLength(acceleration, maxAccelScaled);                                   // 00865c0d 00647c00
            VEH_CheckHorizontalVelocityToGoal(veh, vecToGoal, accelMax, acceleration);          // 00865c29 008613b0
            if (!(vecToGoal[2] == 0.0f))
                VEH_CheckVerticalVelocityToGoal(veh, vecToGoal[2], acceleration);               // 00865c4e 00861650
            if (!hovering && (mem.I32(veh + VH.flags) & VEH_FLAG_AI_MOVE) == 0)
            {
                mem.F32(vel) = desired[0];
                mem.F32(vel + 4) = desired[1];
                mem.F32(vel + 8) = desired[2];
            }
            else
            {
                mem.F32(phys + VP.accel + 4) = acceleration[1] * VehInchesPerMph;
                mem.F32(phys + VP.accel) = acceleration[0] * VehInchesPerMph;
                mem.F32(vel) = mem.F32(phys + VP.accel) * VehFrameTime + prevVelocity[0];
                mem.F32(phys + VP.accel + 8) = acceleration[2] * VehInchesPerMph;
                mem.F32(vel + 4) = mem.F32(phys + VP.accel + 4) * VehFrameTime + prevVelocity[1];
                mem.F32(vel + 8) = mem.F32(phys + VP.accel + 8) * VehFrameTime + prevVelocity[2];
            }
            {
                float vx = mem.F32(vel), vy = mem.F32(vel + 4), vz = mem.F32(vel + 8);
                mem.F32(veh + VH.speed) = MathF.Sqrt(vx * vx + vy * vy + vz * vz);
            }
            int flags = mem.I32(veh + VH.flags);
            if ((flags & VEH_FLAG_AIRCRAFT_COLLISION) != 0 && ((flags & VEH_FLAG_PATH_GOAL) != 0 || hovering))
                VEH_SlideMoveAndNotify(ent);                                                    // 00865d8e 0085e190
            else
            {
                if (VehFrameTime > dt)
                {
                    float coast = VehFrameTime - dt;
                    float ox = prevVelocity[0] * coast + mem.F32(phys + VP.origin);
                    float oy = prevVelocity[1] * coast + mem.F32(phys + VP.origin + 4);
                    float oz = prevVelocity[2] * coast + mem.F32(phys + VP.origin + 8);
                    mem.F32(phys + VP.origin) = ox;
                    mem.F32(phys + VP.origin + 4) = oy;
                    mem.F32(phys + VP.origin + 8) = oz;
                }
                mem.F32(phys + VP.origin) = mem.F32(vel) * dt + mem.F32(phys + VP.origin);
                mem.F32(phys + VP.origin + 4) = dt * mem.F32(vel + 4) + mem.F32(phys + VP.origin + 4);
                mem.F32(phys + VP.origin + 8) = mem.F32(vel + 8) * dt + mem.F32(phys + VP.origin + 8);
            }
            float yaw = helicopter ? VEH_UpdateMove_GetDesiredYaw(veh, dir) : desiredYaw;        // 00865e1c
            VEH_UpdateYawAndNotify(ent, yaw);                                                   // 00865e37 00860e60
            if (VehDefType(def) == VEH_TYPE_PLANE)                                              // 004e8660
            {
                Vector3 dirAngles = T6GrenadeMath.VecToAngles(new(dir[0], dir[1], dir[2]));     // 00865e53 005cd2a0
                VEH_UpdateAngle(phys, 0, dirAngles.X, z.F32(def + VD.rotAccel));                // 00865e75 00861940
            }
            T6View.AngleVectors(new(0.0f, mem.F32(phys + VP.angles + 4), 0.0f), out Vector3 forward, out Vector3 right, out Vector3 up);
            Span<float> current = stackalloc float[3];
            current[0] = mem.F32(vel);
            current[1] = mem.F32(vel + 4);
            current[2] = mem.F32(vel + 8);
            Span<float> bodyVel = stackalloc float[3];
            VehAxisTransform(current, forward, right, up, bodyVel);                             // 00865ee4 005e2100
            mem.F32(phys + VP.bodyVel) = bodyVel[0];
            mem.F32(phys + VP.bodyVel + 4) = bodyVel[1];
            mem.F32(phys + VP.bodyVel + 8) = bodyVel[2];
            float tiltAccel = hovering ? z.F32(def + VD.accel) * VehMphScale : maxAccelScaled;
            VEH_UpdateTiltForAcceleration(phys, def, current, prevVelocity, tiltAccel, 1.0f);   // 00865f29 004b6530
        }
        avoidHandle = mem.U8(ent + (uint)GL.gentity_t.avoidHandle);
        if (avoidHandle != T6Avoidance.Invalid && (mem.I32(veh + VH.flags) & VEH_FLAG_AVOIDANCE) == 0)
            avoidance.UpdateNoGoal(avoidHandle, new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8)),
                new(mem.F32(vel), mem.F32(vel + 4), mem.F32(vel + 8)));                         // 00865f7f 004f54f0
        if ((mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) != 0)
        {
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.origin) = mem.F32(phys + VP.origin);
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.origin + 4) = mem.F32(phys + VP.origin + 4);
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.origin + 8) = mem.F32(phys + VP.origin + 8);
        }
        if (!hovering)
            VEH_UpdateMove_CheckGoalAndNearGoal(ent, origin);                                   // 00865fac 00864b60
    }

    // ===== t6mp 00860ba0: VEH_SetHoverGoal(ent in eax) (server 0060d140) =====
    // A new point to drift to inside the hover radius: three G_flrand(-radius, radius) draws; x and y minus half the
    // previous offset, z half the draw minus half the previous offset. No radius: no offset.
    void VEH_SetHoverGoal(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint hover = veh + VH.hover;
        if (mem.F32(hover + GL.VehicleHover.hoverRadius) == 0.0f)
        {
            mem.F32(hover + GL.VehicleHover.hoverGoalPos) = 0.0f;
            mem.F32(hover + GL.VehicleHover.hoverGoalPos + 4) = 0.0f;
            mem.F32(hover + GL.VehicleHover.hoverGoalPos + 8) = 0.0f;
            return;
        }
        Span<float> r = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            float radius = mem.F32(hover + GL.VehicleHover.hoverRadius);
            r[i] = (float)GscRandom.G_flrand(-radius, radius);                                  // 00860bfd 00641670
        }
        mem.F32(hover + GL.VehicleHover.hoverGoalPos) = r[0] - mem.F32(hover + GL.VehicleHover.hoverGoalPos) * 0.5f;
        mem.F32(hover + GL.VehicleHover.hoverGoalPos + 4) = r[1] - mem.F32(hover + GL.VehicleHover.hoverGoalPos + 4) * 0.5f;
        mem.F32(hover + GL.VehicleHover.hoverGoalPos + 8) = r[2] * 0.5f - mem.F32(hover + GL.VehicleHover.hoverGoalPos + 8) * 0.5f;
    }

    // ===== t6mp 00866750: VEH_UpdateHover(ent in edi) (server 00610260) =====
    // The goal step toward goalPosition + the hover offset; within a quarter of the hover radius of the goal actually
    // steered to, a new hover offset is drawn.
    void VEH_UpdateHover(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        Span<float> goal = stackalloc float[3];
        goal[0] = mem.F32(veh + VH.goalPosition) + mem.F32(veh + VH.hover + GL.VehicleHover.hoverGoalPos);
        goal[1] = mem.F32(veh + VH.goalPosition + 4) + mem.F32(veh + VH.hover + GL.VehicleHover.hoverGoalPos + 4);
        goal[2] = mem.F32(veh + VH.goalPosition + 8) + mem.F32(veh + VH.hover + GL.VehicleHover.hoverGoalPos + 8);
        if (G_IsVehicleAircraft(def))
        {
            Span<float> steered = stackalloc float[3];
            VEH_UpdateMoveToGoalAircraft(steered, ent, goal);                                   // 008667c0 00865690
            goal[0] = steered[0];
            goal[1] = steered[1];
            goal[2] = steered[2];
        }
        else
            VEH_UpdateMoveToGoal(ent, goal);                                                    // 008667db 00864df0
        float dx = goal[0] - mem.F32(veh + VH.phys + VP.origin);
        float dy = goal[1] - mem.F32(veh + VH.phys + VP.origin + 4);
        float dz = goal[2] - mem.F32(veh + VH.phys + VP.origin + 8);
        float quarter = mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius) * 0.25f;
        if (quarter * quarter > dy * dy + dx * dx + dz * dz)
            VEH_SetHoverGoal(ent);                                                              // 00866840 00860ba0
    }

    // ===== t6mp 00866c60: VEH_Update(ent in eax) (server 00611a80) =====
    // The free motion of an aircraft or boat without a goal or a driver: a plane faster than a unit per second pitches
    // along its velocity; the angles integrate their velocities from the previous angles (not while a Nitrous body is
    // paused); the velocity integrates phys.accel and moves through the slide move; leaving +-40000 units of height
    // notifies "veh_collision" with an up normal; the predicted crash check (flags & 0x1000); body velocity and speed.
    void VEH_Update(uint ent)
    {
        using var scope = T6Profile.Scope(T6ProfileScopes.VehMove);
        var z = Database.Memory;
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        if (!G_IsVehicleAircraft(def) && VehDefType(def) != VEH_TYPE_BOAT)
            return;
        uint vel = phys + VP.vel;
        Span<float> v = stackalloc float[3];
        if (VehDefType(def) == VEH_TYPE_PLANE)
        {
            float vx = mem.F32(vel), vy = mem.F32(vel + 4), vz = mem.F32(vel + 8);
            if (MathF.Sqrt(vx * vx + vy * vy + vz * vz) > 1.0f)
            {
                Vector3 velAngles = T6GrenadeMath.VecToAngles(new(vx, vy, vz));                 // 00866cec 005cd2a0
                VEH_UpdateAngle(phys, 0, velAngles.X, z.F32(def + VD.rotAccel));                // 00866d0e 00861940
            }
        }
        float dt = VehFrameTime;
        uint nitrous = mem.U32(veh + VH.nitrousVehicle);
        if (nitrous != 0 && (mem.U32(nitrous + NitrousOffsetFlags) & NitrousFlagPaused) == 0)
            return;
        mem.F32(phys + VP.angles + 4) = VehAngleNormalize180(mem.F32(phys + VP.rotVel + 4) * dt + mem.F32(phys + VP.prevAngles + 4));
        mem.F32(phys + VP.angles) = VehAngleNormalize180(mem.F32(phys + VP.rotVel) * dt + mem.F32(phys + VP.prevAngles));
        mem.F32(phys + VP.angles + 8) = VehAngleNormalize180(mem.F32(phys + VP.rotVel + 8) * dt + mem.F32(phys + VP.prevAngles + 8));
        T6View.AngleVectors(new(0.0f, mem.F32(phys + VP.angles + 4), 0.0f), out Vector3 forward, out Vector3 right, out Vector3 up);
        mem.F32(vel) = mem.F32(phys + VP.accel) * VehFrameTime + mem.F32(vel);
        mem.F32(vel + 4) = mem.F32(phys + VP.accel + 4) * VehFrameTime + mem.F32(vel + 4);
        mem.F32(vel + 8) = mem.F32(phys + VP.accel + 8) * VehFrameTime + mem.F32(vel + 8);
        VEH_SlideMoveAndNotify(ent);                                                            // 00866f3a 0085e190
        float height = mem.F32(phys + VP.origin + 8);
        if (-40000.0f > height || height > 40000.0f)
        {
            v[0] = 0.0f;
            v[1] = 0.0f;
            v[2] = 1.0f;
            GscVm.Scr_AddVector(inst, v);                                                       // 00866f7e 0052c450
            v[0] = mem.F32(vel);
            v[1] = mem.F32(vel + 4);
            v[2] = mem.F32(vel + 8);
            GscVm.Scr_AddVector(inst, v);
            VehNotify(ent, "veh_collision", 2);   // 00866f96
        }
        if ((mem.I32(veh + VH.flags) & VEH_FLAG_PREDICTED_CRASH) != 0)
            VEH_CheckForPredictedCrash(ent);                                                    // 00866fab 0054ecf0
        v[0] = mem.F32(vel);
        v[1] = mem.F32(vel + 4);
        v[2] = mem.F32(vel + 8);
        Span<float> bodyVel = stackalloc float[3];
        VehAxisTransform(v, forward, right, up, bodyVel);                                       // 00866fbd 005e2100
        mem.F32(phys + VP.bodyVel) = bodyVel[0];
        mem.F32(phys + VP.bodyVel + 4) = bodyVel[1];
        mem.F32(phys + VP.bodyVel + 8) = bodyVel[2];
        mem.F32(veh + VH.speed) = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
    }
}
