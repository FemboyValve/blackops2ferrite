using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VJ = T6.Game.GL.VehicleJitter;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// Player-controlled vehicle motion models:
//   - VEH_UpdateClientChopperImpl (t6mp 0048ca20 / server 00593de0, g_helicopter.cpp)
//   - VEH_UpdateClientPlaneImpl   (t6mp 005e5000 / server 00594f90, g_helicopter.cpp)
//   - VEH_UpdateClientImpl        (t6mp 00863eb0 / server 0060bf80, g_vehicle)
//
// Transcribed from the retail server bodies. Reuses existing vehicle helpers from
// GVehicleHeightLock.cs, GVehicleSlideMove.cs, GVehicleGroundPlant.cs, GVehicleMove.cs,
// GVehicleMoveGround.cs, and GPlayerLink.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const float VehInv127 = 0.0078740157f;    // __real_3c010204 (1 / 127)
    const float VehInv128 = 0.0078125f;       // __real_3c000000 (1 / 128)
    const float VehInvFrameTime = 20.0f;      // DCONSTturret_placement_feet_trace_dist_z (1 / 0.05)
    const float VehDeltaMin = 0.001f;         // delta_min (0x3A83126F)
    const float VehRandScale = 3.0517578125e-5f; // __real_38000000 (1 / 32768)

    /// <summary>s_correctSolidDeltas[26] (retail 0x4961332): unit offsets searched by VEH_CorrectAllSolid.</summary>
    static readonly Vector3[] s_vehCorrectSolidDeltas =
    [
        new(0, 0, 1), new(-1, 0, 1), new(0, -1, 1), new(1, 0, 1), new(0, 1, 1),
        new(-1, 0, 0), new(0, -1, 0), new(1, 0, 0), new(0, 1, 0),
        new(0, 0, -1), new(-1, 0, -1), new(0, -1, -1), new(1, 0, -1), new(0, 1, -1),
        new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1),
        new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0),
        new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
    ];

    bool vehPhysOnGround_;

    // ========================================================================
    // 1. VEH_UpdateClientChopper (t6mp 0x0048ca20 / server 0x00593de0)
    // ========================================================================

    internal void VEH_UpdateClientChopperImpl(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;

        Span<sbyte> move = stackalloc sbyte[4];
        move.Clear();
        Vector3 viewAngles = Vector3.Zero;

        uint driverEnt = VEH_GetSeatOccupantEntity(veh, 0);
        uint client = driverEnt == 0 ? 0 : mem.U32(driverEnt + GE.client);
        if (client != 0 && mem.I32(client + GL.playerState_s.vehiclePos) == 0)
        {
            mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)) = 0.0f;
            uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
            uint otherFlags = mem.U32(client + GL.playerState_s.otherFlags);
            uint cmd = client + (uint)GC.sess_cmd;
            uint btn0 = mem.U32(cmd + GL.usercmd_s.button_bits);
            uint btn1 = mem.U32(cmd + GL.usercmd_s.button_bits + 4);
            bool freeLook = ((btn0 >> 20) & 1) != 0 && DvarBoolOrFalse("vehHelicopterFreeLook");

            if ((pmFlags & 0xc00u) == 0 && (otherFlags & 0x400u) == 0)
            {
                move[0] = (sbyte)mem.U8(cmd + GL.usercmd_s.forwardmove);
                move[1] = (sbyte)mem.U8(cmd + GL.usercmd_s.rightmove);

                if (!freeLook)
                {
                    int altControls = Dvar("vehHelicopterYawAltitudeControls") is not null
                        ? DvarInt("vehHelicopterYawAltitudeControls")
                        : 0;
                    sbyte vert = 0;
                    if (altControls is 0 or 1)
                    {
                        vert = (sbyte)mem.U8(cmd + GL.usercmd_s.pitchmove);
                    }
                    else if (altControls == 2)
                    {
                        if (((btn1 >> 27) & 1) != 0)
                            vert = 127;
                        if (((btn1 >> 26) & 1) != 0)
                            vert = (sbyte)(vert - 127);
                    }
                    if (DvarBoolOrFalse("vehHelicopterInvertUpDown"))
                        vert = (sbyte)(-vert);
                    move[2] = vert;
                }
                else
                {
                    uint clamp = LinkMember(client, GL.gclient_t.link_viewClamp);
                    uint lim = def + VD.turretViewLimits;
                    mem.F32(clamp + ViewClampMinGoal1) = -z.F32(lim + 4);  // -horizSpanRight
                    mem.F32(clamp + ViewClampMaxGoal1) = z.F32(lim);       // +horizSpanLeft
                    mem.F32(clamp + ViewClampMinGoal0) = -z.F32(lim + 8);  // -vertSpanUp
                    mem.F32(clamp + ViewClampMaxGoal0) = z.F32(lim + 12);  // +vertSpanDown
                    LinkViewClampSnapToGoals(clamp);
                }

                float yawDiff = VehAngleSubtract(mem.F32(client + GL.playerState_s.viewangles + 4), mem.F32(phys + VP.angles + 4));
                uint steerGraph = z.U32(def + VD.steerGraph);
                if (steerGraph == 0)
                {
                    float yawRate = VehClamp(yawDiff * 2.0f - mem.F32(phys + VP.rotVel + 4) * 12.0f, -180.0f, 180.0f);
                    move[3] = (sbyte)(int)VehClamp(yawRate, -127.0f, 127.0f);
                }
                else
                {
                    throw Trap(0x00594019, "VEH_UpdateClientChopper: VehicleDef.steerGraph is not ported (no install VehicleDef names one)");
                }

                if (!freeLook)
                {
                    viewAngles = new Vector3(
                        mem.F32(client + GL.playerState_s.viewangles),
                        mem.F32(client + GL.playerState_s.viewangles + 4),
                        mem.F32(client + GL.playerState_s.viewangles + 8));
                }
                else
                {
                    move[3] = 0;
                }
            }

            // Height-lock mode (s.un2 bit 1, server 00594173..00594270).
            if ((mem.U8(ent + VehUn2) & 2) != 0)
            {
                float prevOffset = mem.F32(veh + VH.heliHeightLockOffset);
                float offset = prevOffset;
                if (((btn1 >> 27) & 1) != 0)
                    offset = prevOffset + 50.0f;
                else if (((btn1 >> 26) & 1) != 0)
                    offset = prevOffset - 50.0f;
                mem.F32(veh + VH.heliHeightLockOffset) = offset;

                float minOff = DvarFloatOrZero("vehHelicopterMinHeightLockOffset");
                float maxOff = DvarFloatOrZero("vehHelicopterMaxHeightLockOffset");
                if (prevOffset > minOff && offset <= minOff)
                    VehNotify(ent, "veh_heightmesh_min", 0);
                else if (prevOffset < maxOff && offset >= maxOff)
                    VehNotify(ent, "veh_heightmesh_max", 0);

                mem.F32(veh + VH.heliHeightLockOffset) = VehClamp(offset, minOff, maxOff);
                move[2] = (sbyte)VEH_HandleHeliLockHeight(ent);
            }
        }

        HELI_CalcAccel(ent, move, out Vector3 bodyAccel, out Vector3 rotAccel, viewAngles);

        // Yaw angular velocity integration with damping (server 0059428c..00594360).
        float rotVelY = rotAccel.Y * VehFrameTime + mem.F32(phys + VP.rotVel + 4);
        float rotDecel = DvarFloatOrZero("vehHelicopterRotDecel");
        rotVelY = rotVelY - rotVelY * VehFrameTime * rotDecel;
        mem.F32(phys + VP.rotVel + 4) = rotVelY;

        float newYaw = VehAngleNormalize180(rotVelY * VehFrameTime + mem.F32(phys + VP.prevAngles + 4));
        mem.F32(phys + VP.angles) = rotAccel.X;
        mem.F32(phys + VP.angles + 4) = newYaw;
        mem.F32(phys + VP.angles + 8) = rotAccel.Z;

        T6View.AngleVectors(new Vector3(0.0f, newYaw, 0.0f), out Vector3 forward, out Vector3 right, out Vector3 up);
        Vector3 worldAccel = new(
            right.X * bodyAccel.Y + forward.X * bodyAccel.X + up.X * bodyAccel.Z,
            right.Y * bodyAccel.Y + forward.Y * bodyAccel.X + up.Y * bodyAccel.Z,
            right.Z * bodyAccel.Y + forward.Z * bodyAccel.X + up.Z * bodyAccel.Z);

        if (DvarBoolOrFalse("vehHelicopterSoftCollisions"))
            HELI_SoftenCollisions(ent, ref worldAccel);

        float vx = worldAccel.X * VehFrameTime + mem.F32(phys + VP.vel);
        float vy = worldAccel.Y * VehFrameTime + mem.F32(phys + VP.vel + 4);
        float vz = worldAccel.Z * VehFrameTime + mem.F32(phys + VP.vel + 8);
        mem.F32(phys + VP.vel) = vx;
        mem.F32(phys + VP.vel + 4) = vy;
        mem.F32(phys + VP.vel + 8) = vz;

        if (vx != 0.0f || vy != 0.0f || vz != 0.0f)
            VEH_SlideMoveAndNotify(ent);

        VEH_CheckForPredictedCrash(ent);

        vx = mem.F32(phys + VP.vel);
        vy = mem.F32(phys + VP.vel + 4);
        vz = mem.F32(phys + VP.vel + 8);
        mem.F32(phys + VP.bodyVel) = vy * forward.Y + vx * forward.X + vz * forward.Z;
        mem.F32(phys + VP.bodyVel + 4) = vy * right.Y + vx * right.X + vz * right.Z;
        mem.F32(phys + VP.bodyVel + 8) = vy * up.Y + vx * up.X + vz * up.Z;

        VEH_UpdateVelocityWithRotation(ent);

        vx = mem.F32(phys + VP.vel);
        vy = mem.F32(phys + VP.vel + 4);
        vz = mem.F32(phys + VP.vel + 8);
        mem.F32(veh + VH.speed) = MathF.Sqrt(vy * vy + vx * vx + vz * vz);

        if (z.I32(def + VD.isDrivable) != 0 && DvarBoolOrFalse("vehHelicopterboundsOn"))
        {
            mem.F32(phys + VP.origin + 8) = DvarFloatOrZero("vehHelicopterboundMapHeight");
            float ulX = DvarFloatOrZero("vehHelicopterboundMapUpperLeftX");
            if (mem.F32(phys + VP.origin) < ulX)
                mem.F32(phys + VP.origin) = ulX;
            float lrX = DvarFloatOrZero("vehHelicopterboundMapLowerRightX");
            if (mem.F32(phys + VP.origin) > lrX)
                mem.F32(phys + VP.origin) = lrX;
            float ulY = DvarFloatOrZero("vehHelicopterboundMapUpperLeftY");
            if (mem.F32(phys + VP.origin + 4) < ulY)
                mem.F32(phys + VP.origin + 4) = ulY;
            float lrY = DvarFloatOrZero("vehHelicopterboundMapLowerRightY");
            if (mem.F32(phys + VP.origin + 4) > lrY)
                mem.F32(phys + VP.origin + 4) = lrY;
        }
    }

    // ===== server 005920a0: HELI_CmdScale(move, outFracs) =====
    void HELI_CmdScale(ReadOnlySpan<sbyte> move, Span<float> outFracs)
    {
        int m0 = move[0], m1 = move[1], m2 = move[2], m3 = move[3];
        outFracs[0] = m0 * VehInv127;
        outFracs[1] = m1 * VehInv127;
        outFracs[2] = m2 * VehInv127;
        outFracs[3] = m3 * VehInv127;
        if (m0 != 0 || m1 != 0)
        {
            float len = MathF.Sqrt((float)(m0 * m0 + m1 * m1));
            int maxAbs = Math.Max(Math.Abs(m0), Math.Abs(m1));
            if (maxAbs != 0)
            {
                float scale = maxAbs / len;
                outFracs[0] *= scale;
                outFracs[1] *= scale;
            }
            if (MathF.Abs(outFracs[1]) < DvarFloatOrZero("vehHelicopterStrafeDeadzone"))
                outFracs[1] = 0.0f;
            if (DvarBoolOrFalse("vehHelicopterScaleMovement"))
            {
                float ax = MathF.Abs(outFracs[0]);
                float ay = MathF.Abs(outFracs[1]);
                if (ax <= ay)
                    outFracs[0] *= 1.0f - (ay - ax);
                else
                    outFracs[1] *= 1.0f - (ax - ay);
            }
        }
        if (MathF.Abs(outFracs[2]) < DvarFloatOrZero("vehHelicopterRightStickDeadzone"))
            outFracs[2] = 0.0f;
    }

    // ===== server 00592580: HELI_CalcAccel(ent, move, bodyAccel, rotAccel, viewangles) =====
    void HELI_CalcAccel(uint ent, ReadOnlySpan<sbyte> move, out Vector3 bodyAccel, out Vector3 rotAccel, Vector3 viewangles)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;

        Span<float> maxAccel = stackalloc float[3];
        float maxSpeedFwd, maxSpeedSide, maxSpeedVert;
        if (mem.F32(veh + VH.joltTime) <= 0.0f)
        {
            if (mem.I32(veh + VH.manualMode) == 1)
            {
                maxSpeedSide = mem.F32(veh + VH.manualSpeed);
                maxSpeedVert = z.F32(def + VD.maxSpeedVertical);
                maxAccel[1] = mem.F32(veh + VH.manualAccel);
            }
            else
            {
                maxSpeedSide = mem.F32(veh + VH.maxSpeedOverride);
                if (maxSpeedSide <= 0.0f)
                    maxSpeedSide = z.F32(def + VD.maxSpeed);
                maxSpeedVert = z.F32(def + VD.maxSpeedVertical);
                maxAccel[1] = z.F32(def + VD.accel);
            }
            maxAccel[2] = z.F32(def + VD.accelVertical);
        }
        else
        {
            maxSpeedSide = mem.F32(veh + VH.joltSpeed);
            maxAccel[2] = mem.F32(veh + VH.joltDecel);
            maxAccel[1] = maxAccel[2];
            maxSpeedVert = maxSpeedSide;
        }
        maxAccel[0] = maxAccel[1];
        maxSpeedFwd = maxSpeedSide;

        Span<float> fracs = stackalloc float[4];
        HELI_CmdScale(move, fracs);

        Span<float> accelRatio = stackalloc float[3];
        accelRatio[0] = maxSpeedFwd == 0.0f ? 1.0f : maxAccel[0] / maxSpeedFwd;
        accelRatio[1] = maxSpeedSide == 0.0f ? 1.0f : maxAccel[1] / maxSpeedSide;
        accelRatio[2] = maxSpeedVert == 0.0f ? 1.0f : maxAccel[2] / maxSpeedVert;

        Span<float> desiredVel = stackalloc float[3];
        desiredVel[0] = fracs[0] * maxSpeedFwd;
        desiredVel[1] = fracs[1] * maxSpeedSide;
        desiredVel[2] = fracs[2] * maxSpeedVert;

        float horizSq = desiredVel[1] * desiredVel[1] + desiredVel[0] * desiredVel[0];
        float horizLen = MathF.Sqrt(horizSq);
        float invHoriz = 1.0f / (-horizLen >= 0.0f ? 1.0f : horizLen);
        float dirX = desiredVel[0] * invHoriz;
        float dirY = desiredVel[1] * invHoriz;
        float dirZ = maxSpeedVert == 0.0f ? 0.0f : desiredVel[2] / maxSpeedVert;
        float desiredMag = MathF.Sqrt(desiredVel[2] * desiredVel[2] + horizSq);

        Span<float> perpVel = stackalloc float[3];
        Span<float> parVel = stackalloc float[3];
        float parSpeed;
        if (desiredMag >= 1.0f)
        {
            float bvx = mem.F32(phys + VP.bodyVel);
            float bvy = mem.F32(phys + VP.bodyVel + 4);
            parSpeed = bvy * dirY + dirX * bvx;
            parVel[0] = dirX * parSpeed;
            parVel[1] = dirY * parSpeed;
            parVel[2] = dirZ * desiredVel[2];
            perpVel[0] = dirX * (-parSpeed) + bvx;
            perpVel[1] = dirY * (-parSpeed) + bvy;
            perpVel[2] = 0.0f;
        }
        else
        {
            perpVel[0] = mem.F32(phys + VP.bodyVel);
            perpVel[1] = mem.F32(phys + VP.bodyVel + 4);
            perpVel[2] = mem.F32(phys + VP.bodyVel + 8);
            desiredMag = 0.0f;
            parSpeed = 0.0f;
            parVel[0] = 0.0f;
            parVel[1] = 0.0f;
            parVel[2] = 0.0f;
        }

        Span<float> decelScale = [z.F32(def + VD.vehHelicopterDecelerationFwd), z.F32(def + VD.vehHelicopterDecelerationSide)];
        Span<float> decelOut = stackalloc float[2];
        Span<float> accelOut = stackalloc float[2];
        Span<float> bodyAccelArr = stackalloc float[3];

        for (int i = 0; i < 2; ++i)
        {
            float pv = perpVel[i];
            float ar = accelRatio[i];
            float dr = decelScale[i] * ar;

            // Damp perpendicular velocity toward 0.
            float stepPerp = (-pv) * dr * VehFrameTime;
            float absPerp = MathF.Abs(-pv);
            float nextPerp = (absPerp <= VehDeltaMin || MathF.Abs(stepPerp) > absPerp) ? 0.0f : stepPerp + pv;
            decelOut[i] = (nextPerp - pv) * VehInvFrameTime;

            // Accelerate or decelerate parallel velocity toward desiredVel[i].
            float target = desiredVel[i];
            float curPar = parVel[i];
            if (desiredMag <= parSpeed)
            {
                float step = (target - curPar) * dr * VehFrameTime;
                float absDelta = MathF.Abs(target - curPar);
                float next = (absDelta > VehDeltaMin && MathF.Abs(step) <= absDelta) ? step + curPar : target;
                decelOut[i] += (next - curPar) * VehInvFrameTime;
            }
            else
            {
                float step = (target - curPar) * ar * VehFrameTime;
                float absDelta = MathF.Abs(target - curPar);
                float next = (absDelta > VehDeltaMin && MathF.Abs(step) <= absDelta) ? step + curPar : target;
                accelOut[i] += (next - curPar) * VehInvFrameTime;
            }

            float limit = maxAccel[i];
            bodyAccelArr[i] = VehClamp(accelOut[i] + decelOut[i], -limit, limit);
            decelOut[i] = VehClamp(decelOut[i], -limit, limit);
            accelOut[i] = VehClamp(accelOut[i], -limit, limit);
        }

        // Vertical acceleration (server 00592b00..00592bd0).
        float bvz = mem.F32(phys + VP.bodyVel + 8);
        float zRate = accelRatio[2];
        if ((desiredVel[2] < bvz && bvz > 0.0f) || (bvz < desiredVel[2] && bvz < 0.0f))
            zRate = z.F32(def + VD.vehHelicopterDecelerationUp) * accelRatio[2];
        float zStep = zRate * (desiredVel[2] - bvz) * VehFrameTime;
        float zAbs = MathF.Abs(desiredVel[2] - bvz);
        float zNext = (zAbs > VehDeltaMin && MathF.Abs(zStep) <= zAbs) ? zStep + bvz : desiredVel[2];
        bodyAccelArr[2] = VehClamp((zNext - bvz) * VehInvFrameTime, -maxAccel[2], maxAccel[2]);

        bodyAccel = new Vector3(bodyAccelArr[0], bodyAccelArr[1], bodyAccelArr[2]);
        mem.F32(phys + VP.bodyTilt) = bodyAccel.X;
        mem.F32(phys + VP.bodyTilt + 4) = bodyAccel.Y;
        mem.F32(phys + VP.bodyTilt + 8) = bodyAccel.Z;

        // Yaw angular acceleration (server 00592bf0..00592d30).
        float rotRate = z.F32(def + VD.rotRate);
        float rotAccelDef = z.F32(def + VD.rotAccel);
        float rotRatio = rotRate == 0.0f ? 0.0f : rotAccelDef / rotRate;
        float yawOnLeft = DvarFloatOrZero("vehHelicopterYawOnLeftStick");
        float targetYawVel = VehClamp(fracs[3] * rotRate - fracs[1] * fracs[0] * yawOnLeft, -rotRate, rotRate);
        float curRotVelY = mem.F32(phys + VP.rotVel + 4);
        float yStep = rotRatio * (targetYawVel - curRotVelY) * VehFrameTime;
        float yAbs = MathF.Abs(targetYawVel - curRotVelY);
        float yNext = (yAbs > VehDeltaMin && MathF.Abs(yStep) <= yAbs) ? yStep + curRotVelY : targetYawVel;
        float rotAccelY = VehClamp((yNext - curRotVelY) * VehInvFrameTime, -rotAccelDef, rotAccelDef);

        // World tilt & pitch/roll angles (server 00592d40..00593480).
        if (maxSpeedFwd <= 0.0f) maxSpeedFwd = z.F32(def + VD.maxSpeed);
        if (maxAccel[0] <= 0.0f) maxAccel[0] = z.F32(def + VD.accel);
        if (maxSpeedSide <= 0.0f) maxSpeedSide = z.F32(def + VD.maxSpeed);
        if (maxAccel[1] <= 0.0f) maxAccel[1] = z.F32(def + VD.accel);

        T6View.AngleVectors(new Vector3(0.0f, mem.F32(phys + VP.angles + 4), 0.0f), out Vector3 forward, out Vector3 right, out _);

        float invMaxFwd = maxSpeedFwd == 0.0f ? 0.0f : 1.0f / maxSpeedFwd;
        float invAccelFwd = maxAccel[0] == 0.0f ? 0.0f : 1.0f / maxAccel[0];
        float tiltCtrl = z.F32(def + VD.vehHelicopterTiltFromControllerAxes);
        float pitchTilt =
            decelOut[0] * invAccelFwd * z.F32(def + VD.tiltFromDeceleration) +
            accelOut[0] * invAccelFwd * z.F32(def + VD.tiltFromAcceleration) +
            desiredVel[0] * invMaxFwd * tiltCtrl +
            mem.F32(phys + VP.bodyVel) * invMaxFwd * z.F32(def + VD.tiltFromVelocity);
        pitchTilt = VehClamp(pitchTilt, -1.0f, 1.0f);

        float tiltFromView = DvarFloatOrZero("vehHelicopterTiltFromViewangles");
        float viewPitchDiff = VehAngleNormalize180(viewangles.X - z.F32(def + VD.viewPitchOffset));
        // __real_3c360b61 = 1/90 (0.011111111f), __real_3f266666 = 0.65f.
        pitchTilt = (viewPitchDiff * tiltFromView * (1.0f / 90.0f) - pitchTilt) * 0.65f + pitchTilt;

        float invMaxSide = maxSpeedSide == 0.0f ? 0.0f : 1.0f / maxSpeedSide;
        float invAccelSide = maxAccel[1] == 0.0f ? 0.0f : 1.0f / maxAccel[1];
        float rollTilt =
            decelOut[1] * invAccelSide * z.F32(def + VD.tiltFromDeceleration + 4) +
            accelOut[1] * invAccelSide * z.F32(def + VD.tiltFromAcceleration + 4) +
            desiredVel[1] * invMaxSide * tiltCtrl +
            mem.F32(phys + VP.bodyVel + 4) * invMaxSide * z.F32(def + VD.tiltFromVelocity + 4);

        float curBvx = mem.F32(phys + VP.bodyVel);
        if (curBvx > 0.0f && MathF.Abs(mem.F32(phys + VP.rotVel + 4)) > 0.0f && rotRate != 0.0f)
        {
            float fwdFrac = curBvx * invMaxFwd;
            float velAtMax = z.F32(def + VD.vehHelicopterTiltFromFwdAndYaw_VelAtMaxTilt);
            float velScale = (velAtMax > 0.0f && fwdFrac < velAtMax) ? fwdFrac / velAtMax : 1.0f;
            rollTilt += (-1.0f / rotRate) * mem.F32(phys + VP.rotVel + 4) * z.F32(def + VD.vehHelicopterTiltFromFwdAndYaw) * velScale;
        }
        rollTilt = VehClamp(rollTilt, -1.0f, 1.0f);

        float momentum = z.F32(def + VD.vehHelicopterTiltMomentum);
        float invMomentum = momentum == 0.0f ? 0.0f : 1.0f / momentum;
        float negInvMomentum = -invMomentum;
        float wtX = mem.F32(phys + VP.worldTilt);
        float wtY = mem.F32(phys + VP.worldTilt + 4);
        float wtZ = mem.F32(phys + VP.worldTilt + 8);
        float wtvX = mem.F32(phys + VP.worldTiltVel);
        float wtvY = mem.F32(phys + VP.worldTiltVel + 4);

        float targetWtX = right.X * rollTilt + forward.X * pitchTilt;
        float targetWtY = right.Y * rollTilt + forward.Y * pitchTilt;

        float newWtvX = (negInvMomentum * wtvX + z.F32(def + VD.tiltSpeed) * invMomentum * (targetWtX - wtX)) * VehFrameTime + wtvX;
        float newWtvY = (negInvMomentum * wtvY + z.F32(def + VD.tiltSpeed + 4) * invMomentum * (targetWtY - wtY)) * VehFrameTime + wtvY;
        mem.F32(phys + VP.worldTiltVel) = newWtvX;
        mem.F32(phys + VP.worldTiltVel + 4) = newWtvY;

        float newWtX = (newWtvX + wtvX) * 0.5f * VehFrameTime + wtX;
        float newWtY = (wtvY + newWtvY) * 0.5f * VehFrameTime + wtY;
        mem.F32(phys + VP.worldTilt) = newWtX;
        mem.F32(phys + VP.worldTilt + 4) = newWtY;

        float outPitch = z.F32(def + VD.maxBodyPitch) * (newWtY * forward.Y + newWtX * forward.X + wtZ * forward.Z);
        float outRoll = z.F32(def + VD.maxBodyRoll) * (newWtY * right.Y + newWtX * right.X + wtZ * right.Z);

        // Hover jitter below vehHelicopterHoverSpeedThreshold.
        float horizVelSq = mem.F32(phys + VP.bodyVel) * mem.F32(phys + VP.bodyVel)
                         + mem.F32(phys + VP.bodyVel + 4) * mem.F32(phys + VP.bodyVel + 4);
        float hoverThreshold = DvarFloatOrZero("vehHelicopterHoverSpeedThreshold");
        if (hoverThreshold > 0.0f && horizVelSq < hoverThreshold * hoverThreshold)
        {
            float jitterScale = (hoverThreshold - MathF.Sqrt(horizVelSq)) / hoverThreshold;
            uint jitter = veh + VH.jitter;
            HELI_UpdateJitter(jitter);
            outPitch += mem.F32(jitter + VJ.jitterPos) * jitterScale;
            outRoll += mem.F32(jitter + VJ.jitterPos + 8) * jitterScale;
        }

        rotAccel = new Vector3(outPitch, rotAccelY, outRoll);
    }

    // ===== server 005922f0: HELI_UpdateJitter(jitter) =====
    void HELI_UpdateJitter(uint jitter)
    {
        int periodMin = mem.I32(jitter + VJ.jitterPeriodMin);
        int periodMax = mem.I32(jitter + VJ.jitterPeriodMax);
        if (periodMin == 0 && periodMax == 0)
            return;
        if (mem.I32(jitter + VJ.jitterEndTime) < level_time)
        {
            if (periodMin < 1)
            {
                periodMin = 50;
                mem.I32(jitter + VJ.jitterPeriodMin) = 50;
            }
            animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
            long prod = (long)(int)(animHoldrand_ >> 17) * (periodMax - periodMin);
            int period = periodMin + (int)(prod >> 15);
            if (period <= 0)
                period = 50;
            mem.I32(jitter + VJ.jitterEndTime) = level_time + period;

            Span<float> target = stackalloc float[3];
            for (uint i = 0; i < 3; ++i)
            {
                float range = mem.F32(jitter + VJ.jitterOffsetRange + i * 4);
                if (range != 0.0f)
                {
                    animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
                    target[(int)i] = (float)(animHoldrand_ >> 17) * (range - (-range)) * VehRandScale + (-range);
                }
            }
            float invSteps = 50.0f / period;
            for (uint i = 0; i < 3; ++i)
                mem.F32(jitter + VJ.jitterDeltaAccel + i * 4) = (target[(int)i] - mem.F32(jitter + VJ.jitterAccel + i * 4)) * invSteps;
        }
        for (uint i = 0; i < 3; ++i)
        {
            float acc = mem.F32(jitter + VJ.jitterAccel + i * 4) + mem.F32(jitter + VJ.jitterDeltaAccel + i * 4);
            mem.F32(jitter + VJ.jitterAccel + i * 4) = acc;
            float pos = mem.F32(jitter + VJ.jitterPos + i * 4);
            float diff = acc - pos;
            float step = diff * 0.3f * VehFrameTime;
            float absDiff = MathF.Abs(diff);
            mem.F32(jitter + VJ.jitterPos + i * 4) = (absDiff > VehDeltaMin && MathF.Abs(step) <= absDiff) ? step + pos : acc;
        }
    }

    // ===== server 005935e0: VEH_TestSlideMove(ent, outPos) =====
    bool VEH_TestSlideMove(uint ent, out Vector3 outPos)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        float ox = mem.F32(phys + VP.origin), oy = mem.F32(phys + VP.origin + 4), oz = mem.F32(phys + VP.origin + 8);
        float vx = mem.F32(phys + VP.vel), vy = mem.F32(phys + VP.vel + 4), vz = mem.F32(phys + VP.vel + 8);
        bool hit = VEH_SlideMove(ent, false, VehFrameTime, out _);
        outPos = new Vector3(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8));
        mem.F32(phys + VP.origin) = ox;
        mem.F32(phys + VP.origin + 4) = oy;
        mem.F32(phys + VP.origin + 8) = oz;
        mem.F32(phys + VP.vel) = vx;
        mem.F32(phys + VP.vel + 4) = vy;
        mem.F32(phys + VP.vel + 8) = vz;
        return hit;
    }

    // ===== server 005936c0: HELI_SoftenCollisions(ent, accel) =====
    void HELI_SoftenCollisions(uint ent, ref Vector3 accel)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        float vx = mem.F32(phys + VP.vel), vy = mem.F32(phys + VP.vel + 4), vz = mem.F32(phys + VP.vel + 8);
        if (vx == 0.0f && vy == 0.0f && vz == 0.0f)
            return;
        float lookahead = DvarFloatOrZero("vehHelicopterLookaheadTime");
        if (lookahead == 0.0f)
            return;
        float scale = lookahead * VehInvFrameTime;
        mem.F32(phys + VP.vel) = vx * scale;
        mem.F32(phys + VP.vel + 4) = vy * scale;
        mem.F32(phys + VP.vel + 8) = vz * scale;
        float svx = mem.F32(phys + VP.vel), svy = mem.F32(phys + VP.vel + 4), svz = mem.F32(phys + VP.vel + 8);
        float ox = mem.F32(phys + VP.origin), oy = mem.F32(phys + VP.origin + 4), oz = mem.F32(phys + VP.origin + 8);
        bool hit = VEH_TestSlideMove(ent, out Vector3 outPos);
        mem.F32(phys + VP.vel) = vx;
        mem.F32(phys + VP.vel + 4) = vy;
        mem.F32(phys + VP.vel + 8) = vz;
        if (!hit)
            return;
        float dx = (svx * VehFrameTime + ox) - outPos.X;
        float dy = (svy * VehFrameTime + oy) - outPos.Y;
        float dz = (svz * VehFrameTime + oz) - outPos.Z;
        float distSq = dy * dy + dx * dx + dz * dz;
        if (distSq < 1.0f)
            return;
        float proj = (accel.Y * dy + accel.X * dx + accel.Z * dz) / distSq;
        if (proj > 0.0f)
        {
            accel.X -= dx * proj;
            accel.Y -= dy * proj;
            accel.Z -= dz * proj;
        }
        float invLookahead = 1.0f / lookahead;
        accel.X += ((outPos.X - ox) * invLookahead - vx) * VehInvFrameTime;
        accel.Y += ((outPos.Y - oy) * invLookahead - vy) * VehInvFrameTime;
        accel.Z += ((outPos.Z - oz) * invLookahead - vz) * VehInvFrameTime;
    }

    // ========================================================================
    // 2. VEH_UpdateClientPlane (t6mp 0x005e5000 / server 0x00594f90)
    // ========================================================================

    internal void VEH_UpdateClientPlaneImpl(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;

        ushort ownerNum = mem.U16(ent + GE.r_ownerNum);
        if (ownerNum == 0)
            return;

        uint owner = T6GameMemory.Ent(ownerNum - 1);
        uint client = mem.U32(owner + GE.client);
        if (client == 0)
            return;

        float rollInput = 0.0f, pitchInput = 0.0f, yawInput = 0.0f, throttleInput = 0.0f;
        mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)) = 0.0f;

        if ((mem.U32(client + GL.playerState_s.pm_flags) & 0xc00u) == 0 &&
            (mem.U32(client + GL.playerState_s.otherFlags) & 0x400u) == 0)
        {
            uint cmd = client + (uint)GC.sess_cmd;
            uint btn0 = mem.U32(cmd + GL.usercmd_s.button_bits);
            if (((btn0 >> 20) & 1) == 0)
            {
                int altControls = Dvar("vehHelicopterYawAltitudeControls") is not null
                    ? DvarInt("vehHelicopterYawAltitudeControls")
                    : 0;
                if (altControls == 0)
                {
                    sbyte rightMove = (sbyte)mem.U8(cmd + GL.usercmd_s.rightmove);
                    sbyte fwdMove = (sbyte)mem.U8(cmd + GL.usercmd_s.forwardmove);
                    sbyte pitchMove = (sbyte)mem.U8(cmd + GL.usercmd_s.pitchmove);
                    yawInput = rightMove * (-VehInv128);
                    pitchInput = fwdMove * VehInv128;
                    throttleInput = pitchMove * (-VehInv128);
                    rollInput = Vehicle_AdjustRollForInputDeadZone(rightMove * VehInv128);
                }
            }
            else
            {
                mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)) = 1.0f;
                uint clamp = LinkMember(client, GL.gclient_t.link_viewClamp);
                uint lim = def + VD.turretViewLimits;
                mem.F32(clamp + ViewClampMinGoal1) = -z.F32(lim + 4);
                mem.F32(clamp + ViewClampMaxGoal1) = z.F32(lim);
                mem.F32(clamp + ViewClampMinGoal0) = -z.F32(lim + 8);
                mem.F32(clamp + ViewClampMaxGoal0) = z.F32(lim + 12);
            }
        }

        Span<float> angles = [mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)];
        Span<float> targetAxis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, targetAxis);

        float desiredPitch = z.F32(def + VD.maxBodyPitch) * VehFrameTime * pitchInput;
        float desiredRoll = z.F32(def + VD.maxBodyRoll) * VehFrameTime * rollInput;
        float desiredYaw = z.F32(def + VD.rotRate) * VehFrameTime * yawInput;

        float rollAccel = DvarFloatOrZero("vehPlaneRollAccel");
        float curRotZ = mem.F32(phys + VP.rotVel + 8);
        float rollStep = (desiredRoll - curRotZ) * rollAccel * VehFrameTime;
        float rollAbs = MathF.Abs(desiredRoll - curRotZ);
        if (rollAbs > VehDeltaMin && MathF.Abs(rollStep) <= rollAbs)
            desiredRoll = rollStep + curRotZ;

        float curRotY = mem.F32(phys + VP.rotVel + 4);
        float yawStep = z.F32(def + VD.rotRate) * (desiredYaw - curRotY) * VehFrameTime;
        float yawAbs = MathF.Abs(desiredYaw - curRotY);
        if (yawAbs > VehDeltaMin && MathF.Abs(yawStep) <= yawAbs)
            desiredYaw = yawStep + curRotY;

        desiredYaw -= DvarFloatOrZero("vehPlaneYawFromRollScale") * desiredRoll;

        float pitchAccel = DvarFloatOrZero("vehPlanePitchAccel");
        float curRotX = mem.F32(phys + VP.rotVel);
        float pitchStep = (desiredPitch - curRotX) * pitchAccel * VehFrameTime;
        float pitchAbs = MathF.Abs(desiredPitch - curRotX);
        if (pitchAbs > VehDeltaMin && MathF.Abs(pitchStep) <= pitchAbs)
            desiredPitch = pitchStep + curRotX;

        float fakeLift = Vehicle_GetFakeLift(new Vector3(targetAxis[6], targetAxis[7], targetAxis[8]));
        Vehicle_AddRotate(phys, desiredRoll, fakeLift + desiredPitch, desiredYaw);

        float bodyVelX = throttleInput * VehFrameTime * z.F32(def + VD.accel) + mem.F32(phys + VP.bodyVel);
        float lowSpeed = DvarFloatOrZero("vehPlaneLowSpeed");
        if (bodyVelX < lowSpeed)
            bodyVelX = lowSpeed;
        float maxSpeed = z.F32(def + VD.maxSpeed);
        if (bodyVelX > maxSpeed)
            bodyVelX = maxSpeed;
        mem.F32(phys + VP.bodyVel) = bodyVelX;

        float vx = targetAxis[0] * bodyVelX;
        float vy = targetAxis[1] * bodyVelX;
        float vz = targetAxis[2] * bodyVelX;
        mem.F32(phys + VP.vel) = vx;
        mem.F32(phys + VP.vel + 4) = vy;
        mem.F32(phys + VP.vel + 8) = vz;

        float grav = DvarFloatOrZero("vehPlaneGravityForce");
        float lift = DvarFloatOrZero("vehPlaneLiftForce");
        Vector3 newPos = new(
            vx * VehFrameTime + mem.F32(phys + VP.origin) + targetAxis[6] * lift * VehFrameTime,
            vy * VehFrameTime + mem.F32(phys + VP.origin + 4) + targetAxis[7] * lift * VehFrameTime,
            vz * VehFrameTime + mem.F32(phys + VP.origin + 8) - grav * VehFrameTime + targetAxis[8] * lift * VehFrameTime);

        VEH_CheckForCrash(ent, newPos);

        mem.F32(phys + VP.origin) = newPos.X;
        mem.F32(phys + VP.origin + 4) = newPos.Y;
        mem.F32(phys + VP.origin + 8) = newPos.Z;

        float bvx = mem.F32(phys + VP.bodyVel);
        float bvy = mem.F32(phys + VP.bodyVel + 4);
        float bvz = mem.F32(phys + VP.bodyVel + 8);
        mem.F32(veh + VH.speed) = MathF.Sqrt(bvx * bvx + bvy * bvy + bvz * bvz);
    }

    // ===== server 00594ab0: Vehicle_AdjustRollForInputDeadZone(rollPercent) =====
    float Vehicle_AdjustRollForInputDeadZone(float rollPercent)
    {
        float deadZone = DvarFloatOrZero("vehPlaneRollDeadZone");
        float negDeadZone = -deadZone;
        if (deadZone > rollPercent && rollPercent > negDeadZone)
            return 0.0f;
        if (rollPercent > deadZone)
            return (rollPercent - deadZone) / (1.0f - deadZone);
        if (negDeadZone > rollPercent)
            return (deadZone + rollPercent) / (1.0f - deadZone);
        return 0.0f;
    }

    // ===== server 00594a20: Vehicle_GetFakeLift(planeUp) =====
    float Vehicle_GetFakeLift(Vector3 planeUp)
    {
        float up = planeUp.Z;
        if (up < 0.0f)
            up = 0.0f;
        float force = DvarFloatOrZero("vehPlaneFakeLiftForce");
        return -((1.0f - up) * force);
    }

    // ===== server 00594b60: Vehicle_AddRotate(phys, fRoll, fPitch, fYaw) =====
    void Vehicle_AddRotate(uint phys, float fRoll, float fPitch, float fYaw)
    {
        Span<float> angles = [mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)];
        Span<float> axisIn = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axisIn);

        float cosR = MathF.Cos(fRoll * VehDegToRad), sinR = MathF.Sin(fRoll * VehDegToRad);
        float cosP = MathF.Cos(fPitch * VehDegToRad), sinP = MathF.Sin(fPitch * VehDegToRad);
        float cosY = MathF.Cos(fYaw * VehDegToRad), sinY = MathF.Sin(fYaw * VehDegToRad);

        Span<float> axisOut = stackalloc float[9];
        // Retail 00594c30..00594f37: additive small-angle rotation across the three local axes.
        for (int c = 0; c < 3; ++c)
        {
            float a0 = axisIn[c], a1 = axisIn[3 + c], a2 = axisIn[6 + c];
            axisOut[c] = (a1 * sinY + a0 * cosY) + (a0 * cosP - a2 * sinP) + a0;
            axisOut[3 + c] = (a1 * cosY - a0 * sinY) + (a2 * sinR + a1 * cosR) + a1;
            axisOut[6 + c] = (a2 * cosP + a0 * sinP) + (a2 * cosR - a1 * sinR) + a2;
        }

        Span<float> outAngles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axisOut, outAngles);
        mem.F32(phys + VP.angles) = outAngles[0];
        mem.F32(phys + VP.angles + 4) = outAngles[1];
        mem.F32(phys + VP.angles + 8) = outAngles[2];
    }

    // ========================================================================
    // 3. VEH_UpdateClient (t6mp 0x00863eb0 / server 0x0060bf80)
    // ========================================================================

    internal void VEH_UpdateClientImpl(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;

        if (mem.U32(veh + VH.nitrousVehicle) == 0)
        {
            Span<sbyte> move = stackalloc sbyte[3];
            move.Clear();
            uint driverEnt = VEH_GetSeatOccupantEntity(veh, 0);
            uint client = driverEnt == 0 ? 0 : mem.U32(driverEnt + GE.client);
            if (client != 0 &&
                (mem.U32(client + GL.playerState_s.pm_flags) & 0xc00u) == 0 &&
                (mem.U32(client + GL.playerState_s.otherFlags) & 0x400u) == 0)
            {
                uint cmd = client + (uint)GC.sess_cmd;
                move[0] = (sbyte)mem.U8(cmd + GL.usercmd_s.forwardmove);
                move[1] = (sbyte)mem.U8(cmd + GL.usercmd_s.rightmove);
                uint btn0 = mem.U32(cmd + GL.usercmd_s.button_bits);
                move[2] = ((btn0 >> 20) & 1) != 0 ? (sbyte)127 : (sbyte)0;
            }

            VEH_CalcAccel(ent, move, out Vector3 bodyAccel, out Vector3 rotAccel);

            mem.F32(phys + VP.rotVel) += rotAccel.X * VehFrameTime;
            mem.F32(phys + VP.rotVel + 4) += rotAccel.Y * VehFrameTime;
            mem.F32(phys + VP.rotVel + 8) += rotAccel.Z * VehFrameTime;

            float newYaw = VehAngleNormalize180(mem.F32(phys + VP.rotVel + 4) * VehFrameTime + mem.F32(phys + VP.prevAngles + 4));
            mem.F32(phys + VP.angles) = 0.0f;
            mem.F32(phys + VP.angles + 4) = newYaw;
            mem.F32(phys + VP.angles + 8) = 0.0f;

            Span<float> angles = [0.0f, newYaw, 0.0f];
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(angles, axis);

            float vx = (axis[3] * bodyAccel.Y + axis[0] * bodyAccel.X + axis[6] * bodyAccel.Z) * VehFrameTime + mem.F32(phys + VP.vel);
            float vy = (axis[4] * bodyAccel.Y + axis[1] * bodyAccel.X + axis[7] * bodyAccel.Z) * VehFrameTime + mem.F32(phys + VP.vel + 4);
            float vz = (axis[5] * bodyAccel.Y + axis[2] * bodyAccel.X + axis[8] * bodyAccel.Z) * VehFrameTime + mem.F32(phys + VP.vel + 8);
            mem.F32(phys + VP.vel) = vx;
            mem.F32(phys + VP.vel + 4) = vy;
            mem.F32(phys + VP.vel + 8) = vz;

            if (vx != 0.0f || vy != 0.0f || vz != 0.0f)
            {
                VEH_GroundTrace(ent);
                if (vehPhysOnGround_)
                    VEH_GroundMove(ent);
                else
                    VEH_AirMove(ent);
            }

            int type = z.I16(def + VD.type);
            if (type is VEH_TYPE_WHEELS_4 or VEH_TYPE_TANK)
                VEH_GroundPlant(ent, phys, 1);

            vx = mem.F32(phys + VP.vel);
            vy = mem.F32(phys + VP.vel + 4);
            vz = mem.F32(phys + VP.vel + 8);
            mem.F32(phys + VP.bodyVel) = vy * axis[1] + vx * axis[0] + vz * axis[2];
            mem.F32(phys + VP.bodyVel + 4) = vy * axis[4] + vx * axis[3] + vz * axis[5];
            mem.F32(phys + VP.bodyVel + 8) = vy * axis[7] + vx * axis[6] + vz * axis[8];
            mem.F32(veh + VH.speed) = MathF.Abs(mem.F32(phys + VP.bodyVel));
        }
        else
        {
            uint driverEnt = VEH_GetSeatOccupantEntity(veh, 0);
            uint client = driverEnt == 0 ? 0 : mem.U32(driverEnt + GE.client);
            if (client != 0 &&
                (mem.U32(client + GL.playerState_s.pm_flags) & 0xc00u) == 0 &&
                (mem.U32(client + GL.playerState_s.otherFlags) & 0x400u) == 0)
            {
                uint cmd = client + (uint)GC.sess_cmd;
                sbyte fwd = (sbyte)mem.U8(cmd + GL.usercmd_s.forwardmove);
                sbyte right = (sbyte)mem.U8(cmd + GL.usercmd_s.rightmove);
                if (z.I16(def + VD.type) == VEH_TYPE_TANK)
                    NitrousSetTankControls(ent, fwd, right);
                else
                    NitrousSetDriverInput(ent, fwd * VehInv127, -right * VehInv127, 0.0f, 0.0f);
            }
            else
            {
                NitrousSetDriverInput(ent, 0.0f, 0.0f, 0.0f, 0.0f);
            }
        }

        if (VEH_ShouldEjectOccupants(ent))
        {
            Scr_AddEntity(ent);
            VehNotify(ent, "veh_ejectoccupants", 1);
        }
    }

    // ===== server 00605b80: VEH_CalcAccel(ent, move, bodyAccel, rotAccel) =====
    void VEH_CalcAccel(uint ent, ReadOnlySpan<sbyte> move, out Vector3 bodyAccel, out Vector3 rotAccel)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;

        float maxSpeed, accel;
        if (mem.F32(veh + VH.joltTime) <= 0.0f)
        {
            maxSpeed = mem.F32(veh + VH.maxSpeedOverride);
            if (maxSpeed <= 0.0f)
                maxSpeed = z.F32(def + VD.maxSpeed);
            accel = z.F32(def + VD.accel);
        }
        else
        {
            maxSpeed = mem.F32(veh + VH.joltSpeed);
            accel = mem.F32(veh + VH.joltDecel);
        }

        sbyte mFwd = move[0], mRight = move[1], mLookSteer = move[2];
        float fwdFrac = MathF.Abs(mFwd) * VehInv127;
        float rightFrac = MathF.Abs(mRight) * VehInv127;

        float desiredX = mFwd > 0
            ? (accel * VehFrameTime + mem.F32(phys + VP.bodyVel)) * fwdFrac
            : mFwd < 0
                ? (mem.F32(phys + VP.bodyVel) - accel * VehFrameTime) * fwdFrac
                : 0.0f;
        desiredX = VehClamp(desiredX, -maxSpeed, maxSpeed);
        float ax = VehClamp((desiredX - mem.F32(phys + VP.bodyVel)) * VehInvFrameTime, -accel, accel);

        float desiredY = VehClamp(0.0f, -maxSpeed, maxSpeed);
        float ay = VehClamp((desiredY - mem.F32(phys + VP.bodyVel + 4)) * VehInvFrameTime, -accel, accel);

        float desiredZ = VehClamp(mem.F32(phys + VP.bodyVel + 8), -maxSpeed, maxSpeed);
        float az = VehClamp((desiredZ - mem.F32(phys + VP.bodyVel + 8)) * VehInvFrameTime, -accel, accel);
        bodyAccel = new Vector3(ax, ay, az);

        float rotRate = z.F32(def + VD.rotRate);
        float rotAccelDef = z.F32(def + VD.rotAccel);
        float ry;
        if (mLookSteer <= 0)
        {
            float desiredRotY = mRight < 0
                ? (rotAccelDef * VehFrameTime + mem.F32(phys + VP.rotVel + 4)) * rightFrac
                : mRight > 0
                    ? (mem.F32(phys + VP.rotVel + 4) - rotAccelDef * VehFrameTime) * rightFrac
                    : 0.0f;
            desiredRotY = VehClamp(desiredRotY, -rotRate, rotRate);
            ry = VehClamp((desiredRotY - mem.F32(phys + VP.rotVel + 4)) * VehInvFrameTime, -rotAccelDef, rotAccelDef);
        }
        else
        {
            ushort ownerNum = mem.U16(ent + GE.r_ownerNum);
            float viewYaw = ownerNum != 0 && mem.U32(T6GameMemory.Ent(ownerNum - 1) + GE.client) != 0
                ? mem.F32(mem.U32(T6GameMemory.Ent(ownerNum - 1) + GE.client) + GL.playerState_s.viewangles + 4)
                : mem.F32(phys + VP.prevAngles + 4);
            float yawRate = VehClamp(VehAngleNormalize180(viewYaw - mem.F32(phys + VP.prevAngles + 4)) * VehInvFrameTime, -rotRate, rotRate);
            ry = (yawRate - mem.F32(phys + VP.rotVel + 4)) * VehInvFrameTime;
        }

        float rx = VehClamp((-mem.F32(phys + VP.rotVel)) * VehInvFrameTime, -rotAccelDef, rotAccelDef);
        float rz = VehClamp((-mem.F32(phys + VP.rotVel + 8)) * VehInvFrameTime, -rotAccelDef, rotAccelDef);
        rotAccel = new Vector3(rx, ry, rz);
    }

    // ===== server 00606310: VEH_GroundTrace(ent) =====
    void VEH_GroundTrace(uint ent)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        Vector3 mins = new(mem.F32(phys + VP.mins), mem.F32(phys + VP.mins + 4), mem.F32(phys + VP.mins + 8));
        Vector3 maxs = new(mem.F32(phys + VP.maxs), mem.F32(phys + VP.maxs + 4), mem.F32(phys + VP.maxs + 8));
        Vector3 origin = new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8));
        Vector3 start = new(origin.X, origin.Y, origin.Z + 0.25f);
        Vector3 end = new(origin.X, origin.Y, origin.Z - 0.25f);
        T6Trace trace = GTraceWorld.HandlerTrace(start, mins, maxs, end, mem.I32(ent + GE.s_number), (uint)mem.I32(ent + GE.clipmask));
        vehPhysGroundNormal_ = trace.Normal;
        vehPhysHasGround_ = false;
        vehPhysOnGround_ = false;
        if (trace.AllSolid && !VEH_CorrectAllSolid(ent, ref trace))
            return;
        vehPhysGroundNormal_ = trace.Normal;
        if (trace.Fraction != 1.0f)
        {
            float vx = mem.F32(phys + VP.vel), vy = mem.F32(phys + VP.vel + 4), vz = mem.F32(phys + VP.vel + 8);
            if (vz <= 0.0f || vy * trace.Normal.Y + vx * trace.Normal.X + vz * trace.Normal.Z <= 10.0f)
            {
                vehPhysHasGround_ = true;
                if (trace.Normal.Z >= 0.7f)
                    vehPhysOnGround_ = true;
            }
        }
    }

    // ===== server 00606120: VEH_CorrectAllSolid(ent, trace) =====
    bool VEH_CorrectAllSolid(uint ent, ref T6Trace trace)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        Vector3 mins = new(mem.F32(phys + VP.mins), mem.F32(phys + VP.mins + 4), mem.F32(phys + VP.mins + 8));
        Vector3 maxs = new(mem.F32(phys + VP.maxs), mem.F32(phys + VP.maxs + 4), mem.F32(phys + VP.maxs + 8));
        Vector3 origin = new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8));
        int pass = mem.I32(ent + GE.s_number);
        uint mask = (uint)mem.I32(ent + GE.clipmask);

        for (int i = 0; i < s_vehCorrectSolidDeltas.Length; ++i)
        {
            Vector3 probe = origin + s_vehCorrectSolidDeltas[i];
            trace = GTraceWorld.HandlerTrace(probe, mins, maxs, probe, pass, mask);
            if (!trace.StartSolid)
            {
                Vector3 down = new(probe.X, probe.Y, probe.Z - 1.0f);
                trace = GTraceWorld.HandlerTrace(probe, mins, maxs, down, pass, mask);
                mem.F32(phys + VP.origin) = (down.X - probe.X) * trace.Fraction + probe.X;
                mem.F32(phys + VP.origin + 4) = (down.Y - probe.Y) * trace.Fraction + probe.Y;
                mem.F32(phys + VP.origin + 8) = (down.Z - probe.Z) * trace.Fraction + probe.Z;
                return true;
            }
        }
        return false;
    }

    // ===== server 00606aa0: VEH_GroundMove(ent) =====
    void VEH_GroundMove(uint ent)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        Vector3 vel = new(mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8));
        float speed = vel.Length();
        VEH_ClipVelocity(vel, vehPhysGroundNormal_, out Vector3 clipped);
        if (Vector3.Dot(clipped, vel) > 0.0f)
        {
            float clippedLen = clipped.Length();
            float scale = speed / (-clippedLen >= 0.0f ? 1.0f : clippedLen);
            clipped *= scale;
        }
        mem.F32(phys + VP.vel) = clipped.X;
        mem.F32(phys + VP.vel + 4) = clipped.Y;
        mem.F32(phys + VP.vel + 8) = clipped.Z;
        if (clipped.X != 0.0f || clipped.Y != 0.0f)
            VEH_StepSlideMove(ent, false);
    }

    // ===== server 00606d90: VEH_AirMove(ent) =====
    void VEH_AirMove(uint ent)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        if (vehPhysHasGround_)
        {
            Vector3 vel = new(mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8));
            VEH_ClipVelocity(vel, vehPhysGroundNormal_, out Vector3 clipped);
            mem.F32(phys + VP.vel) = clipped.X;
            mem.F32(phys + VP.vel + 4) = clipped.Y;
            mem.F32(phys + VP.vel + 8) = clipped.Z;
        }
        VEH_StepSlideMove(ent, true);
    }

    // ===== server 00606780: VEH_StepSlideMove(ent, gravity) -> G_StepSlideMove =====
    void VEH_StepSlideMove(uint ent, bool gravity)
    {
        const float stepSize = 18.0f;
        uint phys = VehicleOf(ent) + VH.phys;
        Vector3 startOrigin = new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8));
        Vector3 startVel = new(mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8));
        if (!VEH_SlideMove(ent, gravity, VehFrameTime, out _))
            return;

        Vector3 mins = new(mem.F32(phys + VP.mins), mem.F32(phys + VP.mins + 4), mem.F32(phys + VP.mins + 8));
        Vector3 maxs = new(mem.F32(phys + VP.maxs), mem.F32(phys + VP.maxs + 4), mem.F32(phys + VP.maxs + 8));
        int pass = mem.I32(ent + GE.s_number);
        uint mask = (uint)mem.I32(ent + GE.clipmask);

        Vector3 downEnd = new(startOrigin.X, startOrigin.Y, startOrigin.Z - stepSize);
        T6Trace downTrace = GTraceWorld.HandlerTrace(startOrigin, mins, maxs, downEnd, pass, mask);
        if (startVel.Z <= 0.0f || (downTrace.Fraction != 1.0f && downTrace.Normal.Z >= 0.7f))
        {
            Vector3 upEnd = new(startOrigin.X, startOrigin.Y, startOrigin.Z + stepSize);
            T6Trace upTrace = GTraceWorld.HandlerTrace(startOrigin, mins, maxs, upEnd, pass, mask);
            if (!upTrace.StartSolid)
            {
                float steppedZ = (upEnd.Z - startOrigin.Z) * upTrace.Fraction + startOrigin.Z;
                mem.F32(phys + VP.origin) = startOrigin.X;
                mem.F32(phys + VP.origin + 4) = startOrigin.Y;
                mem.F32(phys + VP.origin + 8) = steppedZ;
                mem.F32(phys + VP.vel) = startVel.X;
                mem.F32(phys + VP.vel + 4) = startVel.Y;
                mem.F32(phys + VP.vel + 8) = startVel.Z;
                VEH_SlideMove(ent, gravity, VehFrameTime, out _);

                Vector3 curOrigin = new(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8));
                Vector3 stepDownEnd = new(curOrigin.X, curOrigin.Y, (startOrigin.Z - steppedZ) + curOrigin.Z);
                T6Trace stepDownTrace = GTraceWorld.HandlerTrace(curOrigin, mins, maxs, stepDownEnd, pass, mask);
                if (!stepDownTrace.StartSolid)
                {
                    mem.F32(phys + VP.origin) = (stepDownEnd.X - curOrigin.X) * stepDownTrace.Fraction + curOrigin.X;
                    mem.F32(phys + VP.origin + 4) = (stepDownEnd.Y - curOrigin.Y) * stepDownTrace.Fraction + curOrigin.Y;
                    mem.F32(phys + VP.origin + 8) = (stepDownEnd.Z - curOrigin.Z) * stepDownTrace.Fraction + curOrigin.Z;
                }
                if (stepDownTrace.Fraction < 1.0f)
                {
                    Vector3 curVel = new(mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8));
                    VEH_ClipVelocity(curVel, stepDownTrace.Normal, out Vector3 clipped);
                    mem.F32(phys + VP.vel) = clipped.X;
                    mem.F32(phys + VP.vel + 4) = clipped.Y;
                    mem.F32(phys + VP.vel + 8) = clipped.Z;
                }
            }
        }
    }

}
