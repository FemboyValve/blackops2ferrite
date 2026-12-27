using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;

namespace T6.Game;

// ============================================================================
// Players-in-vehicles core (Docs/T6VehiclePort.md, lane L5): usevehicle (CMD_VEH_UseVehicle, t6mp 005efd10 / server
// 006226e0), VEH_ShouldLinkPlayer (server 006121c0), VEH_LinkPlayer (server 00612310), VEH_UnlinkPlayer (t6mp 00563d20 /
// server 00613320), VEH_PlayerExit (server 00613070), VEH_UnseatPlayer (server 00612f50), and
// G_UpdateVehicleControlledEntity (t6mp 0081f960 / server 00574bd0) with VEH_UpdatePhysics (server 00605910).
//
// Drives player linking and unlinking for scorestreak vehicles (VTOL Warship heli_player_gunner_mp, Dragonfire
// qrdrone_mp, RC-XD rcbomb_mp, AGR ai_tank_drone_mp) as well as standard multi-seat vehicles.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>eFlags2 bit 0x10000000: remote-controlled vehicle link (VEH_LinkPlayer 00612310 / VEH_UnlinkPlayer 00613320).</summary>
    const uint EntityFlags2VehicleRemoteControl = 0x10000000u;

    /// <summary>Entity events emitted on vehicle enter (0xeb) and exit (0xec) (VEH_LinkPlayer / VEH_PlayerExit).</summary>
    const int EventVehicleEnter = 0xeb, EventVehicleExit = 0xec;

    /// <summary>Registers the players-in-vehicles script methods (t6mp 005efd10 usevehicle).</summary>
    internal void RegisterVehiclePlayerBuiltins()
    {
        Method(0x005efd10, (g, e) => g.CMD_VEH_UseVehicle(e));                                  // usevehicle
    }

    // ===== t6mp 005efd10 (server 006226e0): CMD_VEH_UseVehicle: usevehicle(player, seatIndex) =====
    // Prologue: script_vehicle entity (entref.classnum == 0 -> GetScriptVehicleEntity, else "not an entity").
    // Parameter 0 is the player entity, parameter 1 is the seat index. Non-client entities are ignored.
    // If the player is already in a vehicle (ps.eFlags & 0x4000), unlinks them first before linking to the new vehicle/seat.
    void CMD_VEH_UseVehicle(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint player = Scr_GetEntity(0);
        int seatIndex = GscVm.Scr_GetInt(inst, 1);
        uint client = mem.U32(player + GE.client);
        if (client == 0)
            return;
        if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0)
            VEH_UnlinkPlayerImpl(player, false, "CMD_VEH_UseVehicle");
        VEH_LinkPlayerImpl(ent, player, seatIndex, false);
    }

    // ===== server 006121c0: VEH_ShouldLinkPlayer(ent, player, seatIndex) =====
    // Validates whether player may enter seatIndex of ent. Remote-control vehicles skip lastStand, seat bone, and
    // seat occupancy checks, only enforcing the "not already in a vehicle / no existing owner" check unless
    // eFlags 0x10000 is set. Non-remote vehicles reject lastStand players (returns false), already-seated players
    // in that exact seat (returns false), negative/out-of-range seats, missing seat bones, or occupied seats (ERR_DROP).
    bool VEH_ShouldLinkPlayer(uint ent, uint player, int seatIndex)
    {
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        uint client = mem.U32(player + GE.client);
        bool remoteControl = Database.Memory.I32(def + VD.remoteControl) != 0;

        if (!remoteControl)
        {
            if (mem.I32(client + (uint)ClientLastStandOffset) != 0)
                return false;

            if (seatIndex < 0 || seatIndex >= VehicleSeatCount)
                throw Com_Error(1, "VEH_LinkPlayer: No valid seat to attach player too\n");

            uint occupantEnt = VEH_GetSeatOccupantEntity(veh, seatIndex);
            if (occupantEnt == player)
                return false;

            if (mem.I32(veh + VH.boneIndex + VT.seats + (uint)seatIndex * 4) < 0)
                throw Com_Error(1, $"VEH_LinkPlayer: Trying to use vehicle without a bone [{s_vehSeatTags[seatIndex]}] \n");

            int occNum = mem.I32(veh + VH.seats + (uint)seatIndex * 4);
            if (occNum != VehicleSeatFree && occNum != mem.I32(player + GE.s_number))
                throw Com_Error(1, $"VEH_LinkPlayer: Trying to get in seat [{s_vehSeatTags[seatIndex]}] that is already occupied\n");
        }

        uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
        if ((eFlags & VehicleEntityFlagNoSeatSwitch) == 0)
        {
            if ((eFlags & EntityFlags.InVehicle) != 0)
                throw Com_Error(1, "VEH_LinkPlayer: Player is already using a vehicle\n");
            if (mem.U16(player + GE.r_ownerNum) != 0)
                throw Com_Error(1, "VEH_LinkPlayer: Player already has an owner\n");
        }
        return true;
    }

    // ===== server 00612310: VEH_LinkPlayer(ent, player, seatIndex, changingSeats) =====
    // Links a player into seatIndex of vehicle ent (remote-controlled or physical seat). Sets initial view angles from
    // the seat/barrel/player bone (or entity angles), clears quad-rotor physics on qrdrone, links via G_EntLinkTo for
    // non-remote vehicles, updates seat occupancy, eFlags, eFlags2, r.ownerNum, ps.viewlocked_entNum, ps.vehiclePos,
    // ps.vehicleType, ps.vehicleState, emits enter_vehicle notifies + event 0xeb (unless changingSeats), and applies
    // VEH_SetLinkAngleClamps.
    internal void VEH_LinkPlayerImpl(uint vehEnt, uint playerEnt, int seatIndex, bool changingSeats)
    {
        uint veh = VehicleOf(vehEnt);
        uint def = VehDefOf(veh);
        uint client = mem.U32(playerEnt + GE.client);
        XMemory z = Database.Memory;

        Span<float> entryOrigin =
        [
            mem.F32(playerEnt + GE.r_currentOrigin),
            mem.F32(playerEnt + GE.r_currentOrigin + 4),
            mem.F32(playerEnt + GE.r_currentOrigin + 8)
        ];

        if (!VEH_ShouldLinkPlayer(vehEnt, playerEnt, seatIndex))
            return;

        Span<float> playerAngles = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
        {
            float a = mem.F32(client + GL.playerState_s.viewangles + i * 4);
            mem.F32(client + GL.playerState_s.linkAngles + i * 4) = a;
            playerAngles[(int)i] = a;
        }

        bool remoteControl = z.I32(def + VD.remoteControl) != 0;
        bool hasDobj = Com_GetServerDObj(mem.I32(vehEnt + GE.s_number)) != null;
        Span<float> boneMat = stackalloc float[12];
        bool computeAnglesFromMat = false;

        if (!remoteControl)
        {
            if (hasDobj)
            {
                int bone = mem.I32(veh + VH.boneIndex + VT.seats + (uint)seatIndex * 4);
                if (seatIndex == 0)
                {
                    int barrel = mem.I32(veh + VH.boneIndex + VT.barrel);
                    if (barrel >= 0)
                        bone = barrel;
                }
                else if (seatIndex > 0 && seatIndex < 5)
                {
                    int gunnerBarrel = mem.I32(veh + VH.boneIndex + VT.gunnerTags + (uint)((seatIndex - 1) * GL.VehicleGunnerTags.Size) + GL.VehicleGunnerTags.barrel);
                    if (gunnerBarrel >= 0)
                        bone = gunnerBarrel;
                }
                if (bone >= 0)
                {
                    G_DObjGetWorldBoneIndexMatrix(vehEnt, bone, boneMat);
                    computeAnglesFromMat = true;
                }
            }
        }
        else
        {
            int playerBone = mem.I32(veh + VH.boneIndex + VT.player);
            if (playerBone < 0 || !hasDobj)
            {
                playerAngles[0] = mem.F32(vehEnt + GE.r_currentAngles);
                playerAngles[1] = mem.F32(vehEnt + GE.r_currentAngles + 4);
            }
            else
            {
                G_DObjGetWorldBoneIndexMatrix(vehEnt, playerBone, boneMat);
                computeAnglesFromMat = true;
            }
        }

        if (computeAnglesFromMat)
            GscBuiltinsCommon.AxisToAngles(boneMat, playerAngles);

        playerAngles[2] = 0.0f;
        playerAngles[0] = VehAngleNormalize180(playerAngles[0]);
        SetClientViewAngle(playerEnt, playerAngles[0], playerAngles[1], 0.0f);

        mem.U32(client + GL.playerState_s.linkFlags) &= ~(LinkFlagLinkedViewActive | LinkFlagDelta);

        if (z.I32(def + VD.vehHelicopterQuadRotor) != 0)
        {
            uint phys = veh + VH.phys;
            mem.Clear(phys + VP.bodyVel, 12);
            mem.Clear(phys + VP.bodyTilt, 12);
            mem.Clear(phys + VP.accel, 12);
            mem.Clear(phys + VP.vel, 12);
            mem.Clear(phys + VP.rotVel, 12);
            mem.Clear(phys + VP.worldTiltVel, 12);
            mem.Clear(phys + VP.worldTilt, 12);
            mem.F32(phys + VP.angles) = 0.0f;
            mem.F32(phys + VP.angles + 8) = 0.0f;
            mem.F32(phys + VP.prevAngles) = 0.0f;
            mem.F32(phys + VP.prevAngles + 8) = 0.0f;
        }

        if (!remoteControl)
        {
            ushort seatTag = (ushort)scr_const[s_vehSeatTags[seatIndex]];
            if (!G_EntLinkTo(playerEnt, vehEnt, seatTag))
            {
                if (!G_EntLinkTo(playerEnt, vehEnt, (ushort)scr_const["tag_origin"]))
                    throw Com_Error(1, $"VEH_LinkPlayer: Cannot link to vehicle bone [{s_vehSeatTags[seatIndex]}]\n");
            }
            G_CalcTagAxis(playerEnt, false);
        }

        int vehType = VehDefType(def);
        if (vehType == VEH_TYPE_HELICOPTER && (uint)(seatIndex - 5) < 6u)
            mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)) = 1.0f;

        int playerNum = mem.I32(playerEnt + GE.s_number);
        if (mem.I32(veh + VH.targetEnt) == playerNum)
        {
            mem.I32(veh + VH.hasTarget) = 0;
            mem.I32(veh + VH.targetEnt) = T6GameMemory.ENTITYNUM_NONE;
            EntHandle_SetEnt(veh + VH.lookAtEnt, 0);
        }

        if ((uint)seatIndex >= VehicleSeatCount)
            GscVm.Scr_Error(inst, "VEH_SetSeatOccupantEntNum(): Invalid vehicle/seat specification", false);
        else
            mem.I32(veh + VH.seats + (uint)seatIndex * 4) = playerNum;

        if (seatIndex == 0)
            mem.U16(vehEnt + VehUn2) |= 1;

        mem.U32(vehEnt + GE.s_eFlags) |= EntityFlags.InVehicle;
        mem.U32(playerEnt + GE.s_eFlags) |= EntityFlags.InVehicle;
        uint playerLerpU = playerEnt + GE.s_lerp + GL.LerpEntityState.u;
        mem.U8(playerLerpU + 0x1e) = (byte)vehType;                                             // lerp.u.player.vehicleType
        mem.U8(playerLerpU + 0x20) = (byte)seatIndex;                                           // lerp.u.player.vehicleSeat

        if (seatIndex == 0)
            EntHandle_SetEnt(vehEnt + GE.r_ownerNum, playerEnt);
        EntHandle_SetEnt(playerEnt + GE.r_ownerNum, vehEnt);

        int vehNum = mem.I32(vehEnt + GE.s_number);
        mem.I16(playerEnt + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = (short)vehNum;
        mem.U32(client + GL.playerState_s.eFlags) |= EntityFlags.InVehicle;

        if (remoteControl)
        {
            mem.U32(vehEnt + GE.s_lerp + GL.LerpEntityState.eFlags2) |= EntityFlags2VehicleRemoteControl;
            mem.U32(client + GL.playerState_s.eFlags2) |= EntityFlags2VehicleRemoteControl;
        }

        mem.I16(client + GL.playerState_s.viewlocked_entNum) = (short)vehNum;
        mem.I32(client + GL.playerState_s.vehiclePos) = seatIndex;
        mem.I32(client + GL.playerState_s.vehicleType) = vehType;

        if (mem.U32(veh + VH.nitrousVehicle) != 0 && seatIndex == 0)
        {
            NitrousPausePhysics(vehEnt, false);
            NitrousSetDriverInput(vehEnt, 0.0f, 0.0f, 0.0f, 0.0f);
        }

        if (remoteControl)
            mem.F32(playerEnt + GE.r_currentAngles + 4) = mem.F32(client + GL.playerState_s.linkAngles + 4);

        uint vehState = client + GL.playerState_s.vehicleState;
        mem.Clear(vehState, GL.PlayerVehicleState.Size);
        if (seatIndex == 0)
        {
            mem.I32(vehState + GL.PlayerVehicleState.entity) = vehNum;
            for (uint i = 0; i < 3; ++i)
            {
                mem.F32(vehState + GL.PlayerVehicleState.origin + i * 4) = mem.F32(vehEnt + GE.r_currentOrigin + i * 4);
                mem.F32(vehState + GL.PlayerVehicleState.angles + i * 4) = mem.F32(vehEnt + GE.r_currentAngles + i * 4);
            }
        }
        else
        {
            mem.I32(vehState + GL.PlayerVehicleState.entity) = T6GameMemory.ENTITYNUM_NONE;
        }

        if (!changingSeats)
        {
            GscVm.Scr_AddVector(inst, entryOrigin);
            GscVm.Scr_AddInt(inst, seatIndex);
            Scr_AddEntity(vehEnt);
            VehNotify(playerEnt, "enter_vehicle", 3);

            GscVm.Scr_AddVector(inst, entryOrigin);
            GscVm.Scr_AddInt(inst, seatIndex);
            Scr_AddEntity(playerEnt);
            VehNotify(vehEnt, "enter_vehicle", 3);

            G_AddEvent(vehEnt, EventVehicleEnter, playerNum);
        }

        VEH_SetLinkAngleClamps(def, playerEnt, seatIndex, client + GL.playerState_s.viewangles, veh + VehPhysAngles);
    }

    // ===== t6mp 00563d20 (server 00613320): VEH_UnlinkPlayer(player, unlinkReasonFlag, error_msg) =====
    // Signature matches GVehicleThinkPending.cs: `remoteControlled` is the retail unlinkReasonFlag (true when changing
    // seats, false for normal unlink); actual remote-control exit behaviour is driven by vehicle s.lerp.eFlags2 bit
    // 0x10000000 just as in retail 00613320.
    internal void VEH_UnlinkPlayerImpl(uint player, bool remoteControlled, string? errorMsg)
    {
        uint client = mem.U32(player + GE.client);
        uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
        if ((eFlags & EntityFlags.TurretMask) != 0)
            return;
        if ((eFlags & EntityFlags.InVehicle) == 0)
            throw Com_Error(1, "VEH_UnlinkPlayer: Player is not using a vehicle or turret attached to vehicle\n");
        ushort ownerNum = mem.U16(player + GE.r_ownerNum);
        if (ownerNum == 0)
            throw Com_Error(1, $"VEH_UnlinkPlayer: Player {mem.I32(player + GE.s_number)} {CStr(client + (uint)(GC.sess_cs + GL.clientState_s.name), 32)} doesn't have an owner. Seat {mem.I32(client + GL.playerState_s.vehiclePos)}. {errorMsg ?? ""}\n");

        uint vehicle = T6GameMemory.Ent(ownerNum - 1);
        ushort vehOwner = mem.U16(vehicle + GE.r_ownerNum);
        bool isVehicleOwner = vehOwner != 0 && T6GameMemory.Ent(vehOwner - 1) == player;
        uint veh = VehicleOf(vehicle);
        bool isRemoteControl = (mem.U32(vehicle + GE.s_lerp + GL.LerpEntityState.eFlags2) & EntityFlags2VehicleRemoteControl) != 0;
        int unlinkReasonFlag = remoteControlled ? 1 : 0;

        VEH_PlayerExitImpl(vehicle, player, unlinkReasonFlag, isRemoteControl);

        if (isVehicleOwner)
        {
            mem.U16(vehicle + VehUn2) &= 0xfffe;
            EntHandle_SetEnt(vehicle + GE.r_ownerNum, 0);
        }
        if (!VEH_IsOccupied(vehicle))
        {
            mem.U32(vehicle + GE.s_eFlags) &= ~EntityFlags.InVehicle;
            mem.U32(vehicle + GE.clipmask) &= ~0x10000u;
        }
        mem.U32(vehicle + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~EntityFlags2VehicleRemoteControl;

        if (veh != 0 && mem.U32(veh + VH.nitrousVehicle) != 0)
            NitrousSetDriverInput(vehicle, 0.0f, 0.0f, 0.0f, 0.0f);
    }

    // ===== server 00613070: VEH_PlayerExit + 00612f50 VEH_UnseatPlayer =====
    // Clears seat occupancy, emits either "unlink" (remote-control) or "exit_vehicle" + event 0xec (normal seat exit),
    // unlinks tagInfo, teleports player to the exit pose (unless scriptedAnimationEntry), clears player owner/eFlags/
    // viewlocked_entNum/vehicleState.
    void VEH_PlayerExitImpl(uint vehicle, uint player, int unlinkReasonFlag, bool remoteControlled)
    {
        uint client = mem.U32(player + GE.client);
        uint veh = VehicleOf(vehicle);
        uint def = veh != 0 ? VehDefOf(veh) : 0;
        float[] exitOrigin = new float[3];
        float[] exitAngles = ReadVec(client + GL.playerState_s.linkAngles);

        if (veh != 0)
        {
            int seat = VEH_GetSeatPlayerOccupies(vehicle, player);
            if (VehDefType(def) != VEH_TYPE_PLANE && seat < 0)
                throw Com_Error(1, "VEH_UnlinkPlayer: Player is not in a vehicle seat\n");
            if (remoteControlled)
                exitOrigin = ReadVec(player + GE.r_currentOrigin);
            else
                VehGetSeatExitPositionAndAngles(vehicle, veh, player, seat, exitOrigin, exitAngles);
            if (seat >= 0)
                mem.I32(veh + VH.seats + (uint)seat * 4) = VehicleSeatFree;
        }
        else
        {
            exitOrigin = ReadVec(player + GE.r_currentOrigin);
        }

        if (remoteControlled)
        {
            Scr_AddEntity(vehicle);
            VehNotify(player, "unlink", 1);
            Scr_AddEntity(player);
            VehNotify(vehicle, "unlink", 1);
        }
        else if (unlinkReasonFlag != 2 && unlinkReasonFlag != 1)
        {
            int vehPos = mem.I32(client + GL.playerState_s.vehiclePos);
            GscVm.Scr_AddInt(inst, vehPos);
            Scr_AddEntity(vehicle);
            VehNotify(player, "exit_vehicle", 2);

            GscVm.Scr_AddInt(inst, vehPos);
            Scr_AddEntity(player);
            VehNotify(vehicle, "exit_vehicle", 2);

            G_AddEvent(vehicle, EventVehicleExit, mem.I32(player + GE.s_number));
        }

        exitAngles[2] = 0.0f;
        if (mem.U32(player + GL.gentity_t.tagInfo) != 0)
            EntUnlink_Internal(player, false);
        if (def == 0 || Database.Memory.I32(def + VD.scriptedAnimationEntry) == 0)
            VehTeleportPlayer(player, exitOrigin, exitAngles);

        EntHandle_SetEnt(player + GE.r_ownerNum, 0);
        mem.U32(client + GL.playerState_s.eFlags) &= ~(EntityFlags.InVehicle | VehicleEntityFlagNoSeatSwitch);
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = T6GameMemory.ENTITYNUM_NONE;
        mem.U32(client + GL.playerState_s.eFlags2) &= ~EntityFlags2VehicleRemoteControl;
        mem.U32(player + GE.s_eFlags) &= ~EntityFlags.InVehicle;
        mem.U32(player + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~EntityFlags2VehicleRemoteControl;
        mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = T6GameMemory.ENTITYNUM_NONE;
    }

    // ===== t6mp 0081f960 (server 00574bd0): G_UpdateVehicleControlledEntity(player) =====
    // Synchronises a player-driven non-Nitrous vehicle entity's position, angles, velocity, and physics pose from
    // ps.vehicleState (called from ClientThink_real when ps.vehicleState.entity != 0x3ff and flags bit 4 is set).
    internal void G_UpdateVehicleControlledEntity(uint playerEnt)
    {
        uint client = mem.U32(playerEnt + GE.client);
        uint vehState = client + GL.playerState_s.vehicleState;
        int vehEntNum = mem.I32(vehState + GL.PlayerVehicleState.entity);
        if (vehEntNum < 0 || vehEntNum >= T6GameMemory.MAX_GENTITIES)
            return;

        uint ent = T6GameMemory.Ent(vehEntNum);
        uint veh = VehicleOf(ent);
        if (veh == 0)
        {
            EntHandle_SetEnt(playerEnt + GE.r_ownerNum, 0);
            mem.I32(vehState + GL.PlayerVehicleState.entity) = T6GameMemory.ENTITYNUM_NONE;
            return;
        }

        if (Database.Memory.I32(VehDefOf(veh) + VD.isNitrous) != 0)
            return;

        Span<float> origin =
        [
            mem.F32(vehState + GL.PlayerVehicleState.origin),
            mem.F32(vehState + GL.PlayerVehicleState.origin + 4),
            mem.F32(vehState + GL.PlayerVehicleState.origin + 8)
        ];
        Span<float> vel =
        [
            mem.F32(vehState + GL.PlayerVehicleState.velocity),
            mem.F32(vehState + GL.PlayerVehicleState.velocity + 4),
            mem.F32(vehState + GL.PlayerVehicleState.velocity + 8)
        ];
        Span<float> angles =
        [
            mem.F32(vehState + GL.PlayerVehicleState.angles),
            mem.F32(vehState + GL.PlayerVehicleState.angles + 4),
            mem.F32(vehState + GL.PlayerVehicleState.angles + 8)
        ];

        VEH_SetPosition(ent, origin, vel, angles);
        VEH_UpdatePhysics(ent, vehState);
    }

    // ===== server 00605910: VEH_UpdatePhysics(ent, vehicleState) =====
    void VEH_UpdatePhysics(uint ent, uint vehicleState)
    {
        uint phys = VehicleOf(ent) + VH.phys;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(phys + VP.prevOrigin + i * 4) = mem.F32(phys + VP.origin + i * 4);
            mem.F32(phys + VP.prevAngles + i * 4) = mem.F32(phys + VP.angles + i * 4);
            mem.F32(phys + VP.origin + i * 4) = mem.F32(vehicleState + GL.PlayerVehicleState.origin + i * 4);
            mem.F32(phys + VP.angles + i * 4) = mem.F32(vehicleState + GL.PlayerVehicleState.angles + i * 4);
            mem.F32(phys + VP.vel + i * 4) = mem.F32(vehicleState + GL.PlayerVehicleState.velocity + i * 4);
        }
    }
}
