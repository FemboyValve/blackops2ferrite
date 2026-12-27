using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VN = T6.Game.GL.vehicle_node_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VPP = T6.Game.GL.vehicle_pathpos_t;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ===== server 00615870: VEH_Teleport(ent, origin, angles, vel) =====
    // Toggles eFlags teleport bit (2) when the jump exceeds 3 * maxSpeed; writes physics pose and sets entity position.
    void VEH_Teleport(uint ent, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles, ReadOnlySpan<float> vel, bool hasVel = true)
    {
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        float dx = mem.F32(ent + GE.r_currentOrigin) - origin[0];
        float dy = mem.F32(ent + GE.r_currentOrigin + 4) - origin[1];
        float dz = mem.F32(ent + GE.r_currentOrigin + 8) - origin[2];
        float thresh = Database.Memory.F32(def + VD.maxSpeed) * 3.0f;
        if (dy * dy + dx * dx + dz * dz > thresh * thresh)
            mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) ^= 2u;
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x00615870, "VEH_Teleport");
        uint phys = veh + VH.phys;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(phys + VP.origin + i * 4) = origin[(int)i];
            mem.F32(phys + VP.angles + i * 4) = angles[(int)i];
            mem.F32(phys + VP.vel + i * 4) = hasVel ? vel[(int)i] : 0.0f;
        }
        VEH_SetPositionFromPhys(ent);
    }

    // ===== server 0061f490: VEH_ResetWheels(ent, phys) =====
    void VEH_ResetWheels(uint ent, uint phys)
    {
        uint veh = VehicleOf(ent);
        Span<float> curAngles = [mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(curAngles, axis);
        float curZ = mem.F32(ent + GE.r_currentOrigin + 8);
        for (int i = 0; i < 6; ++i)
        {
            int bone = mem.I32(veh + VH.boneIndex + GL.VehicleTags.wheel + (uint)i * 4);
            if (bone < 0)
                continue;
            Vector3 t = G_DObjGetLocalBoneIndexMatrix(ent, bone).Translation;
            mem.F32(phys + VP.wheelZPos + (uint)i * 4) = t.Y * axis[5] + t.X * axis[2] + t.Z * axis[8] + curZ;
        }
    }

    // ===== server 00611640: VEH_DoAutoTilt(veh) =====
    bool VEH_DoAutoTilt(uint veh)
    {
        int flags = mem.I32(veh + VH.flags);
        if ((flags & VEH_FLAG_PATH_GOAL) == 0 && (flags & VEH_FLAG_ON_PATH) != 0
            && mem.U32(veh + VH.pathPos + VPP.customPath) == 0)
        {
            uint node = VP_GetNode(mem.I16(veh + VH.pathPos + VPP.nodeIdx));
            if ((mem.I32(node + VN.flags) & VN_FLAG_ROTATE) != 0)
                return false;
        }
        return true;
    }

    // ===== server 0060cd70: VEH_CheckPathEnd(ent) =====
    void VEH_CheckPathEnd(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint vpp = veh + VH.pathPos;
        if (mem.I16(vpp + VPP.endOfPath) == 0)
            return;
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["reached_end_node"], 0);
        if (mem.U32(vpp + VPP.aiPath) == 0)
        {
            short nodeIdx = mem.I16(vpp + VPP.nodeIdx);
            uint customPath = mem.U32(vpp + VPP.customPath);
            if (customPath != 0)
                nodeIdx = mem.I16(customPath + (uint)(nodeIdx * 2));
            uint id = GscVariable.Scr_GetEntityId(inst, nodeIdx, 3, 0);
            GscVm.Scr_AddObject(inst, id);
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["reached_node"], 1);
        }
        if ((mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) != 0)
        {
            if (mem.U32(veh + VH.nitrousVehicle) != 0)
                throw NitrousArm(0x0060cd70, "VEH_CheckPathEnd");
            uint customPath = mem.U32(vpp + VPP.customPath);
            if (customPath != 0)
            {
                mem.U8(customPath + 0x200) = 0;
                mem.U32(vpp + VPP.customPath) = 0;
            }
            uint aiPath = mem.U32(vpp + VPP.aiPath);
            if (aiPath != 0)
            {
                mem.I32(aiPath + 0x408) = 0x3ff;
                mem.U32(vpp + VPP.aiPath) = 0;
            }
            mem.I32(veh + VH.flags) = (mem.I32(veh + VH.flags) & ~(VEH_FLAG_ON_PATH | VEH_FLAG_PATH_GOAL)) | VEH_FLAG_AI_MOVE;
            mem.I32(veh + VH.moveState) = VEH_MOVESTATE_MOVE;
            mem.I32(veh + VH.stopping) = 0;
            if (VehDefType(VehDefOf(veh)) == VEH_TYPE_HELICOPTER)
            {
                mem.I32(veh + VH.hasTargetYaw) = 0;
                mem.I32(veh + VH.moveState) = VEH_MOVESTATE_HOVER;
                for (uint i = 0; i < 3; ++i)
                    mem.F32(veh + VH.goalPosition + i * 4) = mem.F32(veh + VehPhysOrigin + i * 4);
            }
        }
    }

    // ===== server 0060c680: VEH_UpdatePathPosition(ent, vpp, origin, angles) =====
    void VEH_UpdatePathPosition(uint ent, uint vpp, Span<float> origin, Span<float> angles)
    {
        uint veh = VehicleOf(ent);
        if (mem.U32(vpp + VPP.aiPath) != 0)
            throw Trap(0x0061a9b0, "VP_UpdateAIPath: vehicle AI paths are not ported");
        int manualMode = mem.I32(veh + VH.manualMode);
        int flags = mem.I32(veh + VH.flags);
        if (manualMode == 0 && (flags & VEH_FLAG_PATH_GOAL) == 0)
            mem.F32(veh + VH.speed) = mem.F32(vpp + VPP.speed);
        else
        {
            VEH_GetNewSpeedAndAccel(veh, VehFrameTime, false, 1.0f, out float newSpeed, out _);
            mem.F32(veh + VH.speed) = newSpeed;
        }
        if (mem.I32(vpp + VPP.path_type) == PT_SPLINE)
        {
            if (mem.I32(veh + VH.manualMode) == 1)
            {
                mem.I32(vpp + VPP.use_spline_speed) = 0;
                mem.F32(vpp + VPP.speed) = mem.F32(veh + VH.speed);
            }
            short prevNodeIdx = mem.I16(vpp + VPP.nodeIdx);
            G_VehUpdatePathPos(vpp);
            for (uint i = 0; i < 3; ++i)
            {
                origin[(int)i] = mem.F32(vpp + VPP.origin + i * 4);
                angles[(int)i] = mem.F32(vpp + VPP.angles + i * 4);
            }
            if (prevNodeIdx != mem.I16(vpp + VPP.nodeIdx))
            {
                short cur = mem.I16(VP_GetNode(prevNodeIdx) + VN_nextIdx);
                while (cur >= 0)
                {
                    uint id = GscVariable.Scr_GetEntityId(inst, cur, 3, 0);
                    GscVm.Scr_AddObject(inst, id);
                    GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["reached_node"], 1);
                    if (cur == mem.I16(vpp + VPP.nodeIdx))
                        break;
                    cur = mem.I16(VP_GetNode(cur) + VN_nextIdx);
                }
            }
            return;
        }
        float vppSpeed = mem.F32(vpp + VPP.speed);
        float time;
        if ((flags & VEH_FLAG_PATH_GOAL) == 0)
        {
            float step = vppSpeed > 0.0f ? mem.F32(veh + VH.speed) / vppSpeed : 0.0f;
            time = step + mem.F32(vpp + VPP.manualTime);
        }
        else
        {
            time = 1.0f;
            if (vppSpeed > 0.0f)
            {
                float ratio = mem.F32(veh + VH.speed) / vppSpeed;
                if (ratio >= 1.0f)
                    time = ratio;
            }
        }
        short startNodeIdx = mem.I16(vpp + VPP.nodeIdx);
        while (time >= 1.0f)
        {
            G_VehUpdatePathPos(vpp);
            time -= 1.0f;
            short curNodeIdx = mem.I16(vpp + VPP.nodeIdx);
            if (startNodeIdx != curNodeIdx)
            {
                short notifyIdx = curNodeIdx;
                uint customPath = mem.U32(vpp + VPP.customPath);
                if (customPath != 0)
                    notifyIdx = mem.I16(customPath + (uint)(curNodeIdx * 2));
                uint id = GscVariable.Scr_GetEntityId(inst, notifyIdx, 3, 0);
                GscVm.Scr_AddObject(inst, id);
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["reached_node"], 1);
            }
        }
        Span<float> nextOrigin = stackalloc float[3], nextAngles = stackalloc float[3], nextLookPos = stackalloc float[3];
        short nextNodeIdx = mem.I16(vpp + VPP.nodeIdx);
        short nextPrevIdx = mem.I16(vpp + VPP.prevIdx);
        float nextFrac = mem.F32(vpp + VPP.frac);
        float nextDist = mem.F32(vpp + VPP.distanceTraveled);
        float nextWidth = mem.F32(vpp + VPP.width);
        uint nextCustomPath = mem.U32(vpp + VPP.customPath);
        if (time > 0.0f)
        {
            Span<byte> saved = stackalloc byte[VPP.Size];
            mem.Bytes(vpp, VPP.Size).CopyTo(saved);
            G_VehUpdatePathPos(vpp);
            for (uint i = 0; i < 3; ++i)
            {
                nextOrigin[(int)i] = mem.F32(vpp + VPP.origin + i * 4);
                nextAngles[(int)i] = mem.F32(vpp + VPP.angles + i * 4);
                nextLookPos[(int)i] = mem.F32(vpp + VPP.lookPos + i * 4);
            }
            nextNodeIdx = mem.I16(vpp + VPP.nodeIdx);
            nextPrevIdx = mem.I16(vpp + VPP.prevIdx);
            nextFrac = mem.F32(vpp + VPP.frac);
            nextDist = mem.F32(vpp + VPP.distanceTraveled);
            nextWidth = mem.F32(vpp + VPP.width);
            nextCustomPath = mem.U32(vpp + VPP.customPath);
            saved.CopyTo(mem.Bytes(vpp, VPP.Size));
        }
        else
        {
            for (uint i = 0; i < 3; ++i)
            {
                nextOrigin[(int)i] = mem.F32(vpp + VPP.origin + i * 4);
                nextAngles[(int)i] = mem.F32(vpp + VPP.angles + i * 4);
                nextLookPos[(int)i] = mem.F32(vpp + VPP.lookPos + i * 4);
            }
        }
        if (mem.I16(vpp + VPP.endOfPath) != 0 && (mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) == 0)
            mem.F32(veh + VH.speed) = 0.0f;
        for (uint i = 0; i < 3; ++i)
        {
            float baseO = mem.F32(vpp + VPP.origin + i * 4);
            origin[(int)i] = (nextOrigin[(int)i] - baseO) * time + baseO;
            float baseA = mem.F32(vpp + VPP.angles + i * 4);
            angles[(int)i] = VehAngleNormalize180(nextAngles[(int)i] - baseA) * time + baseA;
        }
        if (mem.I32(veh + VH.manualMode) != 0 || (mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) != 0)
        {
            for (uint i = 0; i < 3; ++i)
            {
                float baseL = mem.F32(vpp + VPP.lookPos + i * 4);
                mem.F32(vpp + VPP.lookPos + i * 4) = (nextLookPos[(int)i] - baseL) * time + baseL;
            }
            float effNextFrac = nextNodeIdx != mem.I16(vpp + VPP.nodeIdx) ? nextFrac + 1.0f : nextFrac;
            float baseFrac = mem.F32(vpp + VPP.frac);
            float interpFrac = (effNextFrac - baseFrac) * time + baseFrac;
            mem.F32(vpp + VPP.frac) = interpFrac;
            if (interpFrac > 1.0f)
            {
                mem.F32(vpp + VPP.frac) = interpFrac - 1.0f;
                mem.I16(vpp + VPP.prevIdx) = nextPrevIdx;
                mem.F32(vpp + VPP.distanceTraveled) = nextDist;
                mem.I16(vpp + VPP.nodeIdx) = nextNodeIdx;
                mem.F32(vpp + VPP.width) = nextWidth;
                short notifyIdx = nextCustomPath != 0 ? mem.I16(nextCustomPath + (uint)(nextNodeIdx * 2)) : nextNodeIdx;
                uint id = GscVariable.Scr_GetEntityId(inst, notifyIdx, 3, 0);
                GscVm.Scr_AddObject(inst, id);
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["reached_node"], 1);
            }
        }
        mem.F32(vpp + VPP.manualTime) = time;
    }

    // ===== t6mp 00866910: VEH_UpdatePath(ent) (server 00611770) =====
    void VEH_UpdatePath(uint ent)
    {
        if (VehiclePendingTestHook is { } hook)
        {
            hook(0x00866910, ent);
            return;
        }
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        VEH_UpdatePathPosition(ent, veh + VH.pathPos, origin, angles);
        if ((mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) == 0)
        {
            if (mem.U32(veh + VH.nitrousVehicle) != 0)
            {
                VEH_UpdatePathOffset(veh, def, origin, angles);
                VEH_UpdatePathFollow(veh + VH.phys, def, origin, angles, false, 0.0f);
                VEH_CheckPathEnd(ent);
                return;
            }
            int type = VehDefType(def);
            bool autoTilt = type is VEH_TYPE_HELICOPTER or VEH_TYPE_PLANE or VEH_TYPE_BOAT && VEH_DoAutoTilt(veh);
            VEH_UpdatePathOffset(veh, def, origin, angles);
            ushort lookAt = mem.U16(veh + VH.lookAtEnt);
            if (lookAt == 0)
            {
                if (mem.I32(veh + VH.hasTargetYaw) != 0)
                    angles[1] = mem.F32(veh + VH.targetYaw);
            }
            else
            {
                uint target = T6GameMemory.Ent(lookAt - 1);
                Span<float> dir =
                [
                    mem.F32(target + GE.r_currentOrigin) - mem.F32(veh + VehPhysOrigin),
                    mem.F32(target + GE.r_currentOrigin + 4) - mem.F32(veh + VehPhysOrigin + 4),
                    mem.F32(target + GE.r_currentOrigin + 8) - mem.F32(veh + VehPhysOrigin + 8)
                ];
                angles[1] = VehVecToYaw(dir);
            }
            VEH_UpdatePathTransition(veh, origin, angles);
            float accel = mem.I32(veh + VH.manualMode) == 1 ? Database.Memory.F32(def + VD.accel) : mem.F32(veh + VH.manualAccel);
            uint phys = veh + VH.phys;
            VEH_UpdatePathFollow(phys, def, origin, angles, autoTilt, accel);
            if (type is VEH_TYPE_WHEELS_4 or VEH_TYPE_TANK && (mem.I32(veh + VH.flags) & VEH_FLAG_PATH_GOAL) == 0)
            {
                VEH_GroundPlant(ent, phys, 1);
                for (uint i = 0; i < 3; ++i)
                    mem.F32(phys + VP.vel + i * 4) = (mem.F32(phys + VP.origin + i * 4) - mem.F32(phys + VP.prevOrigin + i * 4)) * 20.0f;
            }
            byte handle = mem.U8(ent + (uint)GL.gentity_t.avoidHandle);
            if (handle != T6Avoidance.Invalid)
                avoidance.UpdateNoGoal(handle,
                    new Vector3(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8)),
                    new Vector3(mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8)));
        }
        else
        {
            int type = VehDefType(def);
            Span<float> lookPos =
            [
                mem.F32(veh + VH.pathPos + VPP.lookPos),
                mem.F32(veh + VH.pathPos + VPP.lookPos + 4),
                mem.F32(veh + VH.pathPos + VPP.lookPos + 8)
            ];
            if (type is VEH_TYPE_HELICOPTER or VEH_TYPE_PLANE)
            {
                Span<float> aircraftGoal = stackalloc float[3];
                VEH_UpdateMoveToGoalAircraft(aircraftGoal, ent, lookPos);
            }
            else if (type == VEH_TYPE_BOAT)
                VEH_UpdateMoveToGoalBoat(ent, lookPos);
        }
        VEH_CheckPathEnd(ent);
    }

    // ZM 006c1de0 / MP 005f7770, authenticated against the unchanged retail instructions.
    // This owns the pose/velocity integration, not path position selection or path-end notifications.
    void VEH_UpdatePathFollow(uint phys, uint def, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles,
        bool autoTilt, float overrideAccel)
    {
        Span<float> previousVelocity = stackalloc float[3], velocity = stackalloc float[3], body = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(phys + VP.prevAngles + i * 4) = mem.F32(phys + VP.angles + i * 4);
            mem.F32(phys + VP.prevOrigin + i * 4) = mem.F32(phys + VP.origin + i * 4);
        }
        for (uint i = 0; i < 3; ++i)
            mem.F32(phys + VP.origin + i * 4) = origin[(int)i];
        for (uint i = 0; i < 3; ++i)
            previousVelocity[(int)i] = mem.F32(phys + VP.vel + i * 4);
        for (uint i = 0; i < 3; ++i)
        {
            velocity[(int)i] = (mem.F32(phys + VP.origin + i * 4) - mem.F32(phys + VP.prevOrigin + i * 4)) * 20.0f;
            mem.F32(phys + VP.vel + i * 4) = velocity[(int)i];
        }
        // The body basis deliberately uses the OLD yaw, before tracking the new yaw.
        T6View.AngleVectors(new Vector3(0, mem.F32(phys + VP.angles + 4), 0),
            out Vector3 forward, out Vector3 right, out Vector3 up);
        VehAxisTransform(velocity, forward, right, up, body);
        for (uint i = 0; i < 3; ++i)
            mem.F32(phys + VP.bodyVel + i * 4) = body[(int)i];
        mem.F32(phys + VP.angles + 4) = VehApproachAngle(angles[1], mem.F32(phys + VP.prevAngles + 4), 4.0f, VehFrameTime);
        int type = VehDefType(def);
        if (type == VEH_TYPE_PLANE)
            mem.F32(phys + VP.angles) = VehApproachAngle(angles[0], mem.F32(phys + VP.prevAngles), 6.0f, VehFrameTime);
        bool canTilt = type is VEH_TYPE_HELICOPTER or VEH_TYPE_PLANE or VEH_TYPE_BOAT;
        if (autoTilt && canTilt)
        {
            // 006c1fba uses JA: unordered input also falls back to the definition's acceleration.
            float acceleration = overrideAccel > 0.0f ? overrideAccel : Database.Memory.F32(def + VD.accel);
            VEH_UpdateTiltForAcceleration(phys, def, velocity, previousVelocity, acceleration * VehMphScale,
                type == VEH_TYPE_PLANE ? 0.75f : 1.0f);
        }
        else
        {
            mem.F32(phys + VP.angles) = VehApproachAngle(angles[0], mem.F32(phys + VP.prevAngles), 6.0f, VehFrameTime);
            mem.F32(phys + VP.angles + 8) = VehApproachAngle(angles[2], mem.F32(phys + VP.prevAngles + 8), 6.0f, VehFrameTime);
            if (canTilt)
            {
                mem.F32(phys + VP.bodyTilt) = VehClamp(mem.F32(phys + VP.angles) / Database.Memory.F32(def + VD.maxBodyPitch), -1.0f, 1.0f);
                mem.F32(phys + VP.bodyTilt + 4) = VehClamp(mem.F32(phys + VP.angles + 8) / Database.Memory.F32(def + VD.maxBodyRoll), -1.0f, 1.0f);
            }
        }
        // AnglesSubtract is the single-precision normalize helper, not scalar AngleSubtract's x87 chain.
        for (uint i = 0; i < 3; ++i)
            mem.F32(phys + VP.rotVel + i * 4) = VehAngleNormalize180(mem.F32(phys + VP.angles + i * 4) - mem.F32(phys + VP.prevAngles + i * 4)) * 20.0f;
    }

    // ZM 00861040 / MP 00862190. Offset first, then decay the runtime producer's remaining time.
    void VEH_UpdatePathTransition(uint veh, Span<float> origin, Span<float> angles)
    {
        _ = VehDefOf(veh);
        float remaining = mem.F32(veh + VH.pathTransitionTime);
        if (!(remaining > 0.0f))
            return;
        float ratio = VehClamp(remaining / mem.F32(veh + VH.maxPathTransitionTime), 0.0f, 1.0f);
        for (uint i = 0; i < 3; ++i)
            origin[(int)i] = mem.F32(veh + VH.pathTransitionOffset + i * 4) * ratio + origin[(int)i];
        for (uint i = 0; i < 3; ++i)
            angles[(int)i] = mem.F32(veh + VH.pathTransitionAngleOffset + i * 4) * ratio + angles[(int)i];
        remaining = mem.F32(veh + VH.pathTransitionTime) - VehFrameTime;
        mem.F32(veh + VH.pathTransitionTime) = remaining <= 0.0f ? 0.0f : remaining;
    }
}
