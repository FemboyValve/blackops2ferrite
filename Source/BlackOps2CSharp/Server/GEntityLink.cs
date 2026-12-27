using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // tagInfo_t, retail server 00631850: one 0x74-byte record per linked entity.
    // The owned arena preserves the original pointer/field contract without script allocator ownership.
    const uint TagParent = 0, TagNext = 4, TagName = 8, TagBlend = 10,
        TagIndex = 16, TagAxis = 20, TagParentInvAxis = 68;

    // g_entityTypes, server 00bb5090 (ghidra_data_definitions.cpp relocation table).
    static readonly string[] LinkEntityTypeNames = ["ET_GENERAL", "ET_PLAYER", "ET_PLAYER_CORPSE", "ET_ITEM",
        "ET_MISSILE", "ET_INVISIBLE", "ET_SCRIPTMOVER", "ET_SOUND_BLEND", "ET_FX", "ET_LOOP_FX",
        "ET_PRIMARY_LIGHT", "ET_TURRET", "ET_HELICOPTER", "ET_PLANE", "ET_VEHICLE", "ET_VEHICLE_CORPSE",
        "ET_ACTOR", "ET_ACTOR_SPAWNER", "ET_ACTOR_CORPSE", "ET_STREAMER_HINT", "ET_ZBARRIER"];

    string LinkEntityDiagnostic(uint ent)
    {
        int type = mem.U16(ent + GE.s_eType);
        if (type >= LinkEntityTypeNames.Length) throw Trap(0x005c6e30, "entity-link diagnostic: invalid entity type.");
        ushort classname = mem.U16(ent + GE.classname);
        return $"entity (classname: '{(classname == 0 ? "(null)" : S(sl.SL_ConvertToString(classname)))}', type: '{LinkEntityTypeNames[type]}')";
    }

    void RegisterEntityLinkBuiltins()
    {
        Method(0x00443150, (g, e) => g.ScriptEnt_LinkTo(e, false));
        Method(0x0067de90, (g, e) => g.ScriptEnt_LinkTo(e, true));
        Method(0x008431e0, (g, e) => g.ScriptEnt_Unlink(e));
        Method(0x008434c0, (g, e) => g.ScriptEnt_EnableLinkTo(e));
        Method(0x00843550, (g, e) => g.ScriptEnt_LinkToUpdateOffset(e));
        Method(0x00849560, (g, e) =>
        {
            uint info = g.mem.U32(g.EntityOfEntref(e) + GL.gentity_t.tagInfo);
            if (info != 0) g.Scr_AddEntity(g.mem.U32(info + TagParent));
        });
    }

    // EntLinkTo_Internal 00631850 unlinks first, even when validation of the new parent fails.
    bool G_EntLinkTo(uint child, uint parent, ushort name)
    {
        if (mem.U32(child + GL.gentity_t.tagInfo) != 0) EntUnlink_Internal(child, true);
        int index = -1;
        if (name != 0)
        {
            if (Com_GetServerDObj(mem.I32(parent + GE.s_number)) == null) return false;
            index = SV_DObjGetBoneIndex(parent, name);
            if (index < 0)
            {
                var childObj = Com_GetServerDObj(mem.I32(child + GE.s_number));
                if (childObj == null || childObj.Models.Length == 0 ||
                    !Database.IsDefault(XAssetType.XModel, ZoneString(Database.Memory.U32(childObj.Models[0])))) return false;
            }
        }
        for (uint ancestor = parent; ;)
        {
            if (ancestor == child) return false;
            uint ancestorInfo = mem.U32(ancestor + GL.gentity_t.tagInfo);
            if (ancestorInfo == 0) break;
            ancestor = mem.U32(ancestorInfo + TagParent);
        }
        // Motion-bearing script movers use a separate inverse-axis motion integration contract.
        if (mem.U16(child + GE.s_eType) == 16 && mem.U32(child + 0x22c) != 0)
            throw Trap(0x00631850, "EntLinkTo_Internal: script mover motion-data linking is not ported.");
        uint info = T6GameMemory.TagInfoAddress + (uint)T6GameMemory.EntNum(child) * T6GameMemory.TagInfoSize;
        mem.Bytes(info, T6GameMemory.TagInfoSize).Clear();
        mem.U32(info + TagParent) = parent;
        mem.U32(info + TagNext) = mem.U32(parent + GL.gentity_t.tagChildren);
        sl.Scr_SetString(ref mem.U16(info + TagName), name);
        mem.I32(info + TagIndex) = index;
        mem.F32(info + TagAxis) = mem.F32(info + TagAxis + 16) = mem.F32(info + TagAxis + 32) = 1;
        mem.U32(parent + GL.gentity_t.tagChildren) = child;
        mem.U32(child + GL.gentity_t.tagInfo) = info;
        uint client = mem.U32(child + GE.client);
        if (client != 0)
        {
            mem.U32(client + GL.playerState_s.linkFlags) &= ~2u;
            if ((mem.U32(client + GL.playerState_s.linkFlags) & 4) == 0)
            {
                int type = mem.I32(client + GL.playerState_s.pm_type);
                if (type == 0)
                {
                    mem.I32(client + GL.playerState_s.pm_type) = 1;
                    if (mem.U32(parent + GL.gentity_t.vehicle) != 0 && mem.I32(client + GL.playerState_s.vehicleAnimStage) > 0)
                        mem.I32(client + GL.playerState_s.vehicleAnimBoneIndex) = index + 1;
                }
                else if (type == 10) mem.I32(client + GL.playerState_s.pm_type) = 11;
            }
        }
        G_UpdateClientLinkInfo(child);
        return true;
    }

    // EntUnlink_Internal 00630f10: freeze current world pose, unlink the sibling list, release the name.
    void EntUnlink_Internal(uint child, bool preserveClientRoll)
    {
        uint info = mem.U32(child + GL.gentity_t.tagInfo);
        if (info == 0) return;
        if (mem.U16(child + GE.s_eType) == 16 && mem.U32(child + 0x22c) != 0)
            throw Trap(0x00630f10, "EntUnlink_Internal: script mover motion-data unlinking is not ported.");
        mem.U32(child + GE.s_eFlags) ^= 2;
        G_SetOrigin(child, ReadVec(child + GE.r_currentOrigin));
        G_SetAngle(child, ReadVec(child + GE.r_currentAngles));
        uint client = mem.U32(child + GE.client);
        if (client != 0)
        {
            float[] view = ReadVec(client + GL.playerState_s.viewangles);
            SetClientViewAngle(child, view[0], view[1], preserveClientRoll ? view[2] : 0);
            mem.F32(child + GE.r_currentAngles) = 0;
        }
        uint parent = mem.U32(info + TagParent), current = mem.U32(parent + GL.gentity_t.tagChildren), previous = 0;
        while (current != child)
        {
            if (current == 0) throw Trap(0x00630f10, "EntUnlink_Internal: child is absent from its parent's list.");
            previous = current;
            current = mem.U32(mem.U32(current + GL.gentity_t.tagInfo) + TagNext);
        }
        uint next = mem.U32(info + TagNext);
        if (previous == 0) mem.U32(parent + GL.gentity_t.tagChildren) = next;
        else mem.U32(mem.U32(previous + GL.gentity_t.tagInfo) + TagNext) = next;
        mem.U32(child + GL.gentity_t.tagInfo) = 0;
        if (client != 0)
        {
            uint flags = client + GL.playerState_s.linkFlags;
            if ((mem.U32(flags) & 4) != 0)
            {
                float[] angles = ReadVec(child + GE.r_currentAngles);
                SetClientViewAngle(child, angles[0], angles[1], angles[2]);
                mem.U32(flags) &= ~4u;
                mem.I32(client + GL.playerState_s.viewlocked_entNum) = 1023;
            }
            if (!preserveClientRoll) mem.U32(flags) &= ~6u;
            int type = mem.I32(client + GL.playerState_s.pm_type);
            if (type == 1) mem.I32(client + GL.playerState_s.pm_type) = 0;
            else if (type == 11) mem.I32(client + GL.playerState_s.pm_type) = 10;
        }
        G_UpdateClientLinkInfo(child);
        sl.Scr_SetString(ref mem.U16(info + TagName), 0);
        mem.Bytes(info, T6GameMemory.TagInfoSize).Clear();
    }

    // G_CalcTagParentAxis 00631b30. MULSS/ADDSS associations match the recovered body.
    void G_CalcTagParentAxis(uint child, Span<float> result)
    {
        uint info = mem.U32(child + GL.gentity_t.tagInfo), parent = mem.U32(info + TagParent);
        Span<float> world = stackalloc float[12];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(parent + GE.r_currentAngles), world);
        for (int c = 0; c < 3; ++c) world[9 + c] = mem.F32(parent + GE.r_currentOrigin + (uint)c * 4);
        int index = mem.I32(info + TagIndex);
        uint client = mem.U32(child + GE.client);
        if (index < 0 || (client != 0 && mem.U8(LinkMember(client, GL.gclient_t.link_useBaseAnglesForViewClamp)) != 0))
        {
            world.CopyTo(result);
            return;
        }
        var bone = ServerDObjBoneSample(parent, index);
        var q = bone.Rotation;
        float xw = q.X * bone.TransWeight, yw = q.Y * bone.TransWeight, zw = q.Z * bone.TransWeight;
        float xx = q.X * xw, xy = q.Y * xw, xz = q.Z * xw, yy = q.Y * yw,
            yz = q.Z * yw, zz = q.Z * zw, wx = q.W * xw, wy = q.W * yw, wz = q.W * zw;
        Span<float> local = stackalloc float[12];
        local[0] = 1f - (zz + yy); local[1] = wz + xy; local[2] = xz - wy;
        local[3] = xy - wz; local[4] = 1f - (zz + xx); local[5] = yz + wx;
        local[6] = wy + xz; local[7] = yz - wx; local[8] = 1f - (yy + xx);
        local[9] = bone.Translation.X; local[10] = bone.Translation.Y; local[11] = bone.Translation.Z;
        LinkMultiply43(local, world, result);
    }

    static float LinkDotYXZ(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => (a[1] * b[1] + a[0] * b[0]) + a[2] * b[2];

    static void LinkMultiply43(ReadOnlySpan<float> local, ReadOnlySpan<float> parent, Span<float> result)
    {
        for (int r = 0; r < 4; ++r)
            for (int c = 0; c < 3; ++c)
            {
                float value = (parent[3 + c] * local[r * 3 + 1] + parent[c] * local[r * 3]) + parent[6 + c] * local[r * 3 + 2];
                result[r * 3 + c] = r == 3 ? value + parent[9 + c] : value;
            }
    }

    void G_CalcTagAxis(uint child, bool anglesOnly)
    {
        uint info = mem.U32(child + GL.gentity_t.tagInfo);
        Span<float> parent = stackalloc float[12], axis = stackalloc float[9], negativeOrigin = stackalloc float[3];
        G_CalcTagParentAxis(child, parent);
        GscBuiltinsCommon.AnglesToAxis(ReadVec(child + GE.r_currentAngles), axis);
        for (int r = 0; r < 3; ++r)
            for (int c = 0; c < 3; ++c)
                mem.F32(info + TagAxis + (uint)(r * 3 + c) * 4) = LinkDotYXZ(axis.Slice(r * 3, 3), parent.Slice(c * 3, 3));
        if (anglesOnly) return;
        for (int c = 0; c < 3; ++c) negativeOrigin[c] = -parent[9 + c];
        float[] origin = ReadVec(child + GE.r_currentOrigin);
        for (int c = 0; c < 3; ++c)
        {
            float inverseOrigin = LinkDotYXZ(negativeOrigin, parent.Slice(c * 3, 3));
            mem.F32(info + TagAxis + 36 + (uint)c * 4) = LinkDotYXZ(origin, parent.Slice(c * 3, 3)) + inverseOrigin;
        }
    }

    void G_GeneralLink(uint child)
    {
        uint info = mem.U32(child + GL.gentity_t.tagInfo);
        Span<float> parent = stackalloc float[12], local = stackalloc float[12], result = stackalloc float[12], angles = stackalloc float[3];
        G_CalcTagParentAxis(child, parent);
        for (int i = 0; i < 12; ++i) local[i] = mem.F32(info + TagAxis + (uint)i * 4);
        // G_CalcFixedLinkTargetAxis 00632630 differs from the parent-bone
        // multiply in its first-two-product order in several components.
        for (int r = 0; r < 4; ++r)
            for (int c = 0; c < 3; ++c)
            {
                float x = local[r * 3] * parent[c], y = parent[3 + c] * local[r * 3 + 1];
                bool yFirst = c == 0 && r != 0;
                float value = (yFirst ? y + x : x + y) + local[r * 3 + 2] * parent[6 + c];
                result[r * 3 + c] = r == 3 ? value + parent[9 + c] : value;
            }
        GscBuiltinsCommon.AxisToAngles(result, angles);
        G_SetOrigin(child, result.Slice(9, 3).ToArray());
        G_SetAngle(child, angles.ToArray());
        mem.U8(child + GE.s_pos + GL.trajectory_t.trType) = 1;
        mem.U8(child + GE.s_apos + GL.trajectory_t.trType) = 1;
        SV_LinkEntity(child);
    }

    void G_UpdateClientLinkInfo(uint child)
    {
        uint info = mem.U32(child + GL.gentity_t.tagInfo);
        if (mem.U16(child + GE.s_eType) == 16 && !((SessionModeStateForPmove & 16) != 0 && info != 0 && mem.U16(mem.U32(info) + GE.s_eType) == 16)) return;
        uint net = child + GL.entityState_s.clientLinkInfo;
        mem.U8(net + 3) = (byte)((mem.U8(net + 3) & ~1) | (mem.U32(child + GL.gentity_t.tagChildren) != 0 ? 1 : 0));
        if (info == 0 || mem.U32(child + GE.client) != 0)
        {
            mem.U16(net) = 0; mem.U8(net + 2) = 0; return;
        }
        uint parent = mem.U32(info + TagParent);
        if ((mem.U8(parent + GE.r_svFlags) & 1) != 0) { mem.U16(net) = 0; return; }
        int parentNum = mem.I32(parent + GE.s_number);
        if (parentNum == 1022) return;
        if (mem.U16(net) != parentNum + 1)
        {
            mem.U16(net) = (ushort)(parentNum + 1);
            ushort name = mem.U16(info + TagName);
            if (name == 0) { mem.U8(net + 3) |= 2; mem.U8(net + 2) = 0; }
            else { mem.U8(net + 3) &= 0xfd; mem.U8(net + 2) = (byte)G_TagIndex(S(sl.SL_ConvertToString(name))); }
        }
        for (uint c = 0; c < 3; ++c) mem.F32(child + GE.s_pos + GL.trajectory_t.trDelta + c * 4) = mem.F32(info + TagAxis + 36 + c * 4);
        Span<float> axis = stackalloc float[9], angles = stackalloc float[3];
        for (int i = 0; i < 9; ++i) axis[i] = mem.F32(info + TagAxis + (uint)i * 4);
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        WriteVec(child + GE.s_apos + GL.trajectory_t.trDelta, angles.ToArray());
        uint mask = parent + GL.entityState_s.clientMask;
        uint hidden = ~mem.U32(child + GL.entityState_s.clientMask) & mem.U32(mask);
        if (hidden != 0) mem.U32(mask) &= ~hidden;
    }

    void RelinkTagChildrenCore(uint parent)
    {
        bool hasDObj = Com_GetServerDObj(mem.I32(parent + GE.s_number)) != null;
        for (uint child = mem.U32(parent + GL.gentity_t.tagChildren); child != 0;)
        {
            uint info = mem.U32(child + GL.gentity_t.tagInfo), next = mem.U32(info + TagNext);
            ushort name = mem.U16(info + TagName);
            int index = name != 0 && hasDObj ? SV_DObjGetBoneIndex(parent, name) : -1;
            if (mem.I32(info + TagIndex) != index) { mem.I32(info + TagIndex) = index; G_UpdateClientLinkInfo(child); }
            child = next;
        }
    }

    // ScrLinkTo_Internal 005c6e30, client linkto thunk 00443150.
    void ScriptEnt_LinkTo(scr_entref_t entref, bool blendToTag)
    {
        uint child = EntityOfEntref(entref);
        mem.U32(child + GE.s_eFlags) |= 0x4000000;
        if (GscVm.Scr_GetType(inst, 0) != VarPointer || GscVm.Scr_GetPointerType(inst, 0) != VarEntity)
            GscVm.Scr_ParamError(inst, 0, "not an entity");
        if ((mem.U32(child + GE.flags) & EntityFlagLinkedChild) == 0)
            GscVm.Scr_ObjectError(inst, $"{LinkEntityDiagnostic(child)} does not currently support linkTo");
        uint parent = Scr_GetEntity(0), count = GscVm.Scr_GetNumParam(inst);
        ushort name = count > 1 ? (ushort)GscVm.Scr_GetConstLowercaseString(inst, 1) : (ushort)0;
        if (name == EmptyScrConst) name = 0;
        Span<float> offset = stackalloc float[3], angles = stackalloc float[3];
        offset.Clear(); angles.Clear();
        bool explicitOffset = count > 2 && !blendToTag;
        if (explicitOffset)
        {
            GscVm.Scr_GetVector(inst, 2, offset);
            if (count == 4) GscVm.Scr_GetVector(inst, 3, angles);
        }
        if (G_EntLinkTo(child, parent, name))
        {
            uint info = mem.U32(child + GL.gentity_t.tagInfo);
            if (explicitOffset)
            {
                Span<float> axis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis(angles, axis);
                for (int i = 0; i < 9; ++i) mem.F32(info + TagAxis + (uint)i * 4) = axis[i];
                for (int c = 0; c < 3; ++c) mem.F32(info + TagAxis + 36 + (uint)c * 4) = offset[c];
            }
            else { G_CalcTagAxis(child, false); mem.U8(info + TagBlend) = (byte)(blendToTag ? 1 : 0); }
            return;
        }
        ushort model = mem.U16(parent + GL.gentity_t.model);
        if (Com_GetServerDObj(mem.I32(parent + GE.s_number)) == null)
        {
            if (model == 0) GscVm.Scr_Error(inst, "failed to link entity since parent has no model", false);
            GscVm.Scr_Error(inst, $"failed to link entity since parent model '{SV_GetConfigstring(0x436 + model)}' is invalid", false);
        }
        if (name != 0 && SV_DObjGetBoneIndex(parent, name) < 0)
            GscVm.Scr_Error(inst, $"failed to link entity since tag '{S(sl.SL_ConvertToString(name))}' does not exist in parent model '{SV_GetConfigstring(0x436 + model)}'", false);
        GscVm.Scr_Error(inst, "failed to link entity", false);
    }

    void ScriptEnt_EnableLinkTo(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if ((mem.U32(ent + GE.flags) & EntityFlagLinkedChild) != 0) return;
        if (mem.U16(ent + GE.s_eType) != 0 || mem.U8(ent + GL.gentity_t.physicsObject) != 0)
            GscVm.Scr_ObjectError(inst, $"{LinkEntityDiagnostic(ent)} does not currently support enableLinkTo");
        mem.U32(ent + GE.flags) |= EntityFlagLinkedChild;
    }

    // Client 00843550 -> G_SetTagOriginAndAngles 00603c40; server 005c7290.
    void ScriptEnt_LinkToUpdateOffset(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        Span<float> offset = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, offset);
        G_SetOrigin(ent, offset.ToArray());
        bool hasAngles = GscVm.Scr_GetNumParam(inst) > 1;
        if (hasAngles)
        {
            GscVm.Scr_GetVector(inst, 1, angles);
            G_SetAngle(ent, angles.ToArray());
        }
        uint info = mem.U32(ent + GL.gentity_t.tagInfo);
        if (info == 0)
            return;
        if (hasAngles)
        {
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
            for (int i = 0; i < 9; ++i) mem.F32(info + TagAxis + (uint)i * 4) = axis[i];
        }
        for (int c = 0; c < 3; ++c) mem.F32(info + TagAxis + 36 + (uint)c * 4) = offset[c];
    }

    // ScrCmd_Unlink (server 005c6d70): unlinks a vehicle occupant via VEH_UnlinkPlayer (t6mp 00563d20 / server 00613320)
    // or a regular linked entity via EntUnlink_Internal, then clears player view-link controls.
    void ScriptEnt_Unlink(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref), client = mem.U32(ent + GE.client);
        if (client != 0 && (mem.U32(client + GL.playerState_s.eFlags) & 0x4000u) != 0)
            UnlinkPlayerFromVehicle(ent, 0, "ScrCmd_Unlink");
        else
            EntUnlink_Internal(ent, false);
        if (client != 0)
        {
            mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)) = 0;
            mem.U32(LinkMember(client, GL.gclient_t.flags)) &= ~4u;
            mem.U32(client + GL.playerState_s.linkFlags) &= ~1u;
        }
    }

    // ===== t6mp 00563d20 (server 00613320): VEH_UnlinkPlayer(player, unlinkReasonFlag, error_msg) =====
    void UnlinkPlayerFromVehicle(uint player, int unlinkReasonFlag, string errorMsg)
    {
        uint client = mem.U32(player + GE.client);
        uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
        if ((eFlags & 0x300u) != 0)
            return;
        if ((eFlags & 0x4000u) == 0)
            throw Com_Error(1, "VEH_UnlinkPlayer: Player is not using a vehicle or turret attached to vehicle\n");
        ushort ownerNum = mem.U16(player + GE.r_ownerNum);
        if (ownerNum == 0)
            throw Com_Error(1, $"VEH_UnlinkPlayer: Player {mem.I32(player + GE.s_number)} {CStr(client + (uint)(GC.sess_cs + GL.clientState_s.name), 32)} doesn't have an owner. Seat {mem.I32(client + GL.playerState_s.vehiclePos)}. {errorMsg}\n");
        uint vehicle = T6GameMemory.Ent(ownerNum - 1);
        ushort vehOwner = mem.U16(vehicle + GE.r_ownerNum);
        bool isVehicleOwner = vehOwner != 0 && T6GameMemory.Ent(vehOwner - 1) == player;
        bool remoteControlled = (mem.U32(vehicle + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000u) != 0;
        VehPlayerExit(vehicle, player, unlinkReasonFlag, remoteControlled);
        if (isVehicleOwner)
        {
            mem.U16(vehicle + VehUn2) &= 0xfffe;
            EntHandle_SetEnt(vehicle + GE.r_ownerNum, 0);
        }
        if (!VEH_IsOccupied(vehicle))
        {
            mem.U32(vehicle + GE.s_eFlags) &= ~0x4000u;
            mem.U32(vehicle + GE.clipmask) &= ~0x10000u;
        }
        mem.U32(vehicle + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~0x10000000u;
    }

    // ===== server 00613070: VEH_PlayerExit(vehicle, player, unlinkReasonFlag, remoteControlled) =====
    void VehPlayerExit(uint vehicle, uint player, int unlinkReasonFlag, bool remoteControlled)
    {
        uint client = mem.U32(player + GE.client);
        uint veh = VehicleOf(vehicle);
        uint def = veh != 0 ? VehDefOf(veh) : 0;
        float[] exitOrigin = new float[3];
        float[] exitAngles = ReadVec(client + GL.playerState_s.linkAngles);
        if (veh != 0)
        {
            // VEH_UnseatPlayer (server 00612f50)
            int seat = VEH_GetSeatPlayerOccupies(vehicle, player);
            if (VehDefType(def) != VEH_TYPE_PLANE && seat < 0)
                throw Com_Error(1, "VEH_UnlinkPlayer: Player is not in a vehicle seat\n");
            if (remoteControlled)
                exitOrigin = ReadVec(player + GE.r_currentOrigin);
            else
                VehGetSeatExitPositionAndAngles(vehicle, veh, player, seat, exitOrigin, exitAngles);
            if (seat >= 0)
                mem.I32(veh + GL.vehicle_t.seats + (uint)seat * 4) = VehicleSeatFree;
        }
        else
        {
            exitOrigin = ReadVec(player + GE.r_currentOrigin);
        }

        if (remoteControlled)
        {
            Scr_AddEntity(vehicle);
            GscVm.Scr_NotifyNum(inst, mem.I32(player + GE.s_number), 0, scr_const["unlink"], 1);
            Scr_AddEntity(player);
            GscVm.Scr_NotifyNum(inst, mem.I32(vehicle + GE.s_number), 0, scr_const["unlink"], 1);
        }
        else if (unlinkReasonFlag != 2 && unlinkReasonFlag != 1)
        {
            int vehPos = mem.I32(client + GL.playerState_s.vehiclePos);
            GscVm.Scr_AddInt(inst, vehPos);
            Scr_AddEntity(vehicle);
            GscVm.Scr_NotifyNum(inst, mem.I32(player + GE.s_number), 0, scr_const["exit_vehicle"], 2);
            GscVm.Scr_AddInt(inst, vehPos);
            Scr_AddEntity(player);
            GscVm.Scr_NotifyNum(inst, mem.I32(vehicle + GE.s_number), 0, scr_const["exit_vehicle"], 2);
            G_AddEvent(vehicle, 0xec, mem.I32(player + GE.s_number));
        }

        exitAngles[2] = 0f;
        if (mem.U32(player + GL.gentity_t.tagInfo) != 0)
            EntUnlink_Internal(player, false);
        if (def == 0 || Database.Memory.I32(def + L.VehicleDef.scriptedAnimationEntry) == 0)
            VehTeleportPlayer(player, exitOrigin, exitAngles);
        EntHandle_SetEnt(player + GE.r_ownerNum, 0);
        mem.U32(client + GL.playerState_s.eFlags) &= ~0x14000u;
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;
        mem.U32(client + GL.playerState_s.eFlags2) &= ~0x10000000u;
        mem.U32(player + GE.s_eFlags) &= ~0x4000u;
        mem.U32(player + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~0x10000000u;
        mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = 0x3ff;
    }

    // ===== server 00612de0: VEH_GetSeatExitPositionAndAngles =====
    void VehGetSeatExitPositionAndAngles(uint vehicle, uint veh, uint player, int seat, float[] exitOrigin, float[] exitAngles)
    {
        int preferred = seat >= 0 && seat < 5 ? seat : 0;
        uint entryBase = veh + GL.vehicle_t.boneIndex + GL.VehicleTags.entryPoints;
        if (mem.I32(entryBase + (uint)preferred * 4) < 0)
        {
            for (int i = 0; i < 5; ++i)
            {
                if (mem.I32(entryBase + (uint)i * 4) >= 0)
                {
                    preferred = i;
                    break;
                }
            }
        }
        float vehMaxZ = mem.F32(veh + GL.vehicle_t.phys + GL.vehicle_physic_t.maxs + 8);
        exitOrigin[0] = mem.F32(vehicle + GE.r_currentOrigin);
        exitOrigin[1] = mem.F32(vehicle + GE.r_currentOrigin + 4);
        exitOrigin[2] = mem.F32(vehicle + GE.r_currentOrigin + 8) + vehMaxZ;
        if (!VehExitPosOkay(vehicle, veh, player, preferred, exitOrigin))
        {
            bool found = false;
            for (int i = 0; i < 5; ++i)
            {
                if (i != preferred && VehExitPosOkay(vehicle, veh, player, i, exitOrigin))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                exitOrigin[0] = mem.F32(vehicle + GE.r_currentOrigin);
                exitOrigin[1] = mem.F32(vehicle + GE.r_currentOrigin + 4);
                exitOrigin[2] = mem.F32(vehicle + GE.r_currentOrigin + 8) + vehMaxZ;
            }
        }
        uint client = mem.U32(player + GE.client);
        int vehPos = mem.I32(client + GL.playerState_s.vehiclePos);
        if (seat >= 0 && (uint)(vehPos - 1) < 4u)
        {
            int barrelBone = mem.I32(veh + GL.vehicle_t.boneIndex + GL.VehicleTags.gunnerTags + (uint)((vehPos - 1) * GL.VehicleGunnerTags.Size) + GL.VehicleGunnerTags.barrel);
            if (barrelBone >= 0 && Com_GetServerDObj(mem.I32(vehicle + GE.s_number)) != null)
            {
                Span<float> mat = stackalloc float[12], angles = stackalloc float[3];
                G_DObjGetWorldBoneIndexMatrix(vehicle, barrelBone, mat);
                GscBuiltinsCommon.AxisToAngles(mat, angles);
                exitAngles[0] = angles[0];
                exitAngles[1] = angles[1];
                exitAngles[2] = 0f;
            }
        }
    }

    // ===== server 006129d0: VEH_ExitPosOkay =====
    bool VehExitPosOkay(uint vehicle, uint veh, uint player, int exitIndex, float[] exitOrigin)
    {
        int bone = mem.I32(veh + GL.vehicle_t.boneIndex + GL.VehicleTags.entryPoints + (uint)exitIndex * 4);
        if (bone < 0 || Com_GetServerDObj(mem.I32(vehicle + GE.s_number)) == null)
            return false;
        Span<float> exitMat = stackalloc float[12];
        G_DObjGetWorldBoneIndexMatrix(vehicle, bone, exitMat);
        Vector3 pMins = new(mem.F32(player + GE.r_mins), mem.F32(player + GE.r_mins + 4), mem.F32(player + GE.r_mins + 8));
        Vector3 pMaxs = new(mem.F32(player + GE.r_maxs), mem.F32(player + GE.r_maxs + 4), mem.F32(player + GE.r_maxs + 8));
        uint clipMask = (uint)mem.I32(player + GE.clipmask);
        const float ExitZOffset = 30f; // gunnerXYradius
        Vector3 candidate = new(exitMat[9], exitMat[10], exitMat[11] + ExitZOffset);
        Vector3 start = new(mem.F32(vehicle + GE.r_currentOrigin), mem.F32(vehicle + GE.r_currentOrigin + 4), mem.F32(vehicle + GE.r_currentOrigin + 8) + ExitZOffset);
        int vehNum = mem.I32(vehicle + GE.s_number);
        T6Trace trace = DeployTraceCapsule(start, pMins, pMaxs, candidate, vehNum, clipMask);
        if (trace.Fraction < 1f)
            return false;
        Vector3 downEnd = new(candidate.X, candidate.Y, candidate.Z - ExitZOffset);
        T6Trace downTrace = DeployTraceCapsule(candidate, pMins, pMaxs, downEnd, vehNum, clipMask);
        exitOrigin[0] = candidate.X;
        exitOrigin[1] = candidate.Y;
        exitOrigin[2] = candidate.Z + (downEnd.Z - candidate.Z) * downTrace.Fraction;
        return true;
    }

    // ===== server 005a62e0: TeleportPlayer(player, origin, angles) =====
    void VehTeleportPlayer(uint player, float[] origin, float[] angles)
    {
        bool wasLinked = mem.U8(player + GE.r_linked) != 0;
        SV_UnlinkEntity(player);
        uint client = mem.U32(player + GE.client);
        mem.F32(client + GL.playerState_s.origin) = origin[0];
        mem.F32(client + GL.playerState_s.origin + 4) = origin[1];
        mem.F32(client + GL.playerState_s.origin + 8) = origin[2] + 1f;
        mem.U32(client + GL.playerState_s.eFlags) ^= EntityFlags.Teleport;
        SetClientViewAngle(player, angles[0], angles[1], angles[2]);
        if (mem.U32(player + GL.gentity_t.tagInfo) == 0)
            mem.F32(player + GE.r_currentAngles) = 0f;
        BG_PlayerStateToEntityState(client, player, 1, 1);
        for (uint c = 0; c < 3; ++c)
            mem.F32(player + GE.r_currentOrigin + c * 4) = mem.F32(client + GL.playerState_s.origin + c * 4);
        if (wasLinked)
            SV_LinkEntity(player);
    }
}
