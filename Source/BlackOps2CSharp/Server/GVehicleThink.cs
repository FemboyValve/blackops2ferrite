using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// The vehicle think handlers (Docs/T6VehiclePort.md, group 3): Scr_Vehicle_Init (entityHandlers[0x19].think),
// Scr_Vehicle_Think (entityHandlers[0x1a].think) with its whole dispatch, VEH_TouchEntities and Scr_Vehicle_Touch
// (the touch column of both handlers). Transcribed from the t6mp bodies. The motion models, the aim / weapon / body
// updates and the sentient sight are the neighbouring files' (called here by their retail names).
//
// The think runs every 50 ms per vehicle: nothing here allocates on the idle path (SV_AreaEntities' list is the one
// allocation, the world sector query's).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>s_backup (t6mp 0249d604, a vehicle_physic_t: the physics state at the start of the think) and s_phys
    /// (0249d720, 0x50 bytes of per-think scratch the motion code fills).</summary>
    public const uint VehBackupPhysAddress = 0x0249d604, VehScratchPhysAddress = 0x0249d720;

    bool vehScratchMapped_;
    readonly List<int> vehTouchList_ = new(64);
    Dvar? vehDefaultPitchDvar_, vehRidingDvar_, vehCollisionPredictionDvar_;

    void MapVehicleScratch()
    {
        if (vehScratchMapped_)
            return;
        mem.MapGlobal(VehBackupPhysAddress, (int)(VehScratchPhysAddress + 0x50 - VehBackupPhysAddress), "s_backup / s_phys (vehicle think scratch)");
        vehScratchMapped_ = true;
    }

    /// <summary>The dvar pointers the think reads every frame (vehHelicopterDefaultPitch 021c50b0, vehicle_riding 0324d698,
    /// vehicle_collision_prediction_time 0247ae54), looked up once.</summary>
    float VehDefaultPitchDvar() => Dvars.Dvar_GetFloat(vehDefaultPitchDvar_ ??= Dvar("vehHelicopterDefaultPitch"));
    bool VehRidingDvar() => Dvars.Dvar_GetBool(vehRidingDvar_ ??= Dvar("vehicle_riding"));
    float VehCollisionPredictionDvar() => Dvars.Dvar_GetFloat(vehCollisionPredictionDvar_ ??= Dvar("vehicle_collision_prediction_time"));

    // ===== t6mp 004156a0: VEH_GetSeatOccupantEntity(veh, seat) (server 00603c80) =====
    // The entity in the seat: 0 for a free seat (0x3ff) or one a script occupied (0x3fe).
    internal uint VEH_GetSeatOccupantEntity(uint veh, int seat)
    {
        int occupant = mem.I32(veh + VH.seats + (uint)seat * 4);
        return occupant is VehicleSeatFree or VehicleSeatScript ? 0 : T6GameMemory.Ent(occupant);
    }

    // ===== t6mp 004520b0: Scr_Vehicle_Init(ent) (entityHandlers[0x19].think; server 00615fe0) =====
    // A wheeled vehicle or a tank is planted on the ground (VEH_GroundPlant 006ea3f0); the entity takes the physics pose;
    // the previous pose is the pose; what it touches is notified; the handler becomes 0x1a.
    internal void Scr_Vehicle_Init(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint phys = veh + VH.phys;
        if (VehDefType(VehDefOf(veh)) is VEH_TYPE_WHEELS_4 or VEH_TYPE_TANK)
            VEH_GroundPlant(ent, phys, 0);                                                      // 004520e6 006ea3f0
        VEH_SetPositionFromPhys(ent);                                                           // 004520f8 005536c0
        VehCopyPrevPose(phys);
        VEH_TouchEntities(ent);                                                                 // 00452121 0085ea00
        G_DoTouchTriggers(ent);                                                                 // 00452127 005a1460
        mem.U8(ent + GE.handler) = VehicleHandler;
        mem.I32(ent + GE.nextthink) = level_time + 50;
    }

    void VehCopyPrevPose(uint phys)
    {
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(phys + VP.prevOrigin + i * 4) = mem.F32(phys + VP.origin + i * 4);
            mem.F32(phys + VP.prevAngles + i * 4) = mem.F32(phys + VP.angles + i * 4);
        }
    }

    // ===== t6mp 004c73c0: Scr_Vehicle_Think(ent) (entityHandlers[0x1a].think; server 00616c60) =====
    internal void Scr_Vehicle_Think(uint ent)
    {
        using var scope = T6Profile.Scope(T6ProfileScopes.VehThink);
        XMemory z = Database.Memory;
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        uint phys = veh + VH.phys;
        bool nitrous = z.I32(def + VD.isNitrous) != 0;                                          // def + 0x4b0
        ushort ownerNum = mem.U16(ent + GE.r_ownerNum);
        if (ownerNum != 0)
        {
            // 004c7401: the owner is a client whose vehicle state names this vehicle: a driver of a non-Nitrous vehicle
            // moves it from his own movement (ps.vehicleState.flags bit 4 says so); the think only keeps the weapons,
            // the aim and the body going.
            uint owner = T6GameMemory.Ent(ownerNum - 1);
            uint client = mem.U32(owner + GE.client);
            if (client == 0)
                throw Trap(0x004c7413, $"Scr_Vehicle_Think: the owner (entity {ownerNum - 1}) of vehicle {mem.I32(ent + GE.s_number)} is not a client (retail reads its NULL client)");
            uint vehState = client + GL.playerState_s.vehicleState;
            if (mem.I32(vehState + GL.PlayerVehicleState.entity) == mem.I32(ent + GE.s_number))
            {
                if (VEH_IsPlayerDriving(owner) && !nitrous)                                     // 004c741f 006e2860
                {
                    mem.I32(vehState + GL.PlayerVehicleState.flags) |= 4;
                    mem.I32(ent + GE.nextthink) = level_time + 50;
                    VEH_UpdateDriverWeapons(ent);                                               // 004c7451 00863670
                    VEH_UpdateAim(ent);                                                         // 004c7457 0085ef00
                    VEH_UpdateBody(ent, def);                                                   // 004c745f 00860270
                    GlassSv_PredictTouch(ent);                                                  // 004c7465 004a8520
                    G_DoTouchTriggers(ent);                                                     // 004c746b 005a1460
                    return;
                }
                mem.I32(vehState + GL.PlayerVehicleState.flags) &= ~4;
            }
        }
        if (nitrous && mem.U32(veh + VH.nitrousVehicle) == 0)
            NitrousAddVehicle(ent, mem.I16(veh + VH.defIndex));
        // 004c74c9: the previous pose; s_backup takes the physics state, s_phys is cleared.
        VehCopyPrevPose(phys);
        MapVehicleScratch();
        mem.Bytes(phys, VP.Size).CopyTo(mem.Bytes(VehBackupPhysAddress, VP.Size));              // 004c752a rep movsd (0x46 dwords)
        mem.Clear(VehScratchPhysAddress, 0x50);                                                 // 004c752c
        ownerNum = mem.U16(ent + GE.r_ownerNum);
        if (ownerNum != 0)
        {
            uint owner = T6GameMemory.Ent(ownerNum - 1);
            if (mem.I32(owner + GE.health) <= 0)
                EntUnlink_Internal(owner, false);                                               // 004c7556 004c87d0
        }
        int type = z.I16(def + VD.type);
        bool updateAvoid;
        if (mem.U32(ent + (uint)GL.gentity_t.tagInfo) != 0)
        {
            VEH_UpdateLinked(ent);                                                              // 004c756d 008627d0
            updateAvoid = true;
        }
        else if (type == VEH_TYPE_ARTILLERY)
            updateAvoid = true;                                                                 // 004c7613
        else
        {
            int flags = mem.I32(veh + VH.flags);
            if ((flags & 2) != 0)
            {
                VEH_UpdatePath(ent);                                                            // 004c766b 00866910
                updateAvoid = false;
            }
            else if ((flags & 1) != 0)
            {
                VEH_UpdateAIMove(ent);                                                          // 004c767e 00866850
                updateAvoid = false;
            }
            else if (type == VEH_TYPE_PLANE)
            {
                VEH_UpdateClientPlane(ent);                                                     // 004c768f 005e5000
                updateAvoid = false;
            }
            else if ((mem.U8(ent + VehUn2) & 1) != 0)
            {
                // 004c76a9: a player drives it: a plane (type 3 or the plane camera, cameraMode 7), a helicopter, or the
                // ground model.
                if (type == VEH_TYPE_PLANE || z.I16(def + VD.cameraMode) == 7)
                    VEH_UpdateClientPlane(ent);                                                 // 004c76dc 005e5000
                else if (type == VEH_TYPE_HELICOPTER)
                    VEH_UpdateClientChopper(ent);                                               // 004c76cb 0048ca20
                else
                    VEH_UpdateClient(ent);                                                      // 004c76d4 00863eb0
                updateAvoid = true;
            }
            else
            {
                VEH_Update(ent);                                                                // 004c7737 00866c60
                updateAvoid = true;
            }
        }
        if (updateAvoid)
        {
            byte handle = mem.U8(ent + (uint)GL.gentity_t.avoidHandle);
            if (handle != T6Avoidance.Invalid)
                avoidance.UpdateNoGoal(handle,                                                  // 004f54f0 (Avoid_UpdateNoGoal)
                    new Vector3(mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8)),
                    new Vector3(mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8)));
        }
        // 004c75be: an aircraft or a boat (types 6, 3, 4) flies with a default pitch (the vehicle's own, or the dvar's)
        // added to its pitch for the rest of the think.
        float defaultPitch = 0.0f;
        if (type is VEH_TYPE_HELICOPTER or VEH_TYPE_PLANE or VEH_TYPE_BOAT)
        {
            defaultPitch = mem.I32(veh + VH.hasDefaultPitch) != 0 ? mem.F32(veh + VH.defaultPitch) : VehDefaultPitchDvar();
            mem.F32(phys + VP.angles) += defaultPitch;
        }
        if (mem.U32(mem.U32(ent + (uint)GL.gentity_t.vehicle) + VH.nitrousVehicle) != 0)
            VEH_UpdateNitrousPositionImpl(ent);
        else
            VEH_SetPositionFromPhys(ent);                                                           // 004c77ef 005536c0
        if ((mem.U8(veh + VH.flags) & 1) != 0)
            VEH_MoveTrace(ent);                                                                 // 004c7802 0085df20
        VEH_TouchEntities(ent);                                                                 // 004c7809 0085ea00
        G_DoTouchTriggers(ent);                                                                 // 004c780f 005a1460
        // 004c7814: a sentient vehicle no client drives looks for itself.
        uint current = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (current == 0)
            GscVm.Scr_ParamError(inst, 0, "VEH_GetSeat(): Entity not a vehicle");               // 004c7825 (the think then goes on without a driver)
        uint driver = current == 0 ? 0 : VEH_GetSeatOccupantEntity(current, 0);
        if (mem.U32(ent + (uint)GL.gentity_t.sentient) != 0 && (driver == 0 || mem.U32(driver + GE.client) == 0))
        {
            Vehicle_UpdateSight(veh);                                                           // 004c784c 005e7290
            Vehicle_UpdateThreat(veh);                                                          // 004c7852 006261b0
        }
        mem.I32(veh + VH.turret + VTU.flags) &= ~1;
        VEH_UpdateDriverWeapons(ent);                                                           // 004c7862 00863670
        VEH_UpdateAim(ent);                                                                     // 004c7868 0085ef00
        for (int gunner = 0; gunner < 4; ++gunner)
            VEH_UpdateGunnerAim(ent, gunner);                                                   // 004c7873 0085f950 (gunner in esi)
        for (int gunner = 0; gunner < 4; ++gunner)
            VEH_UpdateGunnerWeapons(ent, gunner, 50);                                           // 004c7886 00863230 (gunner in edi)
        VEH_UpdateBody(ent, def);                                                               // 004c789b 00860270
        if (mem.U32(veh + VH.nitrousVehicle) == 0)
            VEH_UpdateSteering(ent);                                                            // 004c78ac 008603b0
        VEH_UpdateRotorArms(ent);                                                               // 004c78b3 00860550
        mem.I32(ent + GE.nextthink) = level_time + 50;
        if (VehRidingDvar())                                                                    // 004c78c7 00478710
        {
            G_MoverTeam_New(ent);                                                               // 004c78da 005b2c10
            SvMoversAdd(ent);                                                                   // 004c78eb (GMoverInfo.cs)
        }
        if (type is VEH_TYPE_HELICOPTER or VEH_TYPE_PLANE)
            mem.F32(phys + VP.angles) -= defaultPitch;                                          // 004c7912
    }

    // ===== t6mp 008627d0: the think of a vehicle linked to another entity (ent in edi; inlined in the server) =====
    // The entity takes its place on the parent (0042c0b0: G_CalcTagParentAxis 004bc0f0 and the fixed link's matrix
    // product 006bf3e0, the same pair as G_GeneralLink 00629c80); the physics pose is the entity's, its velocity and
    // angular velocity the pose change over the 50 ms frame (* 20).
    void VEH_UpdateLinked(uint ent)
    {
        uint info = mem.U32(ent + (uint)GL.gentity_t.tagInfo);
        Span<float> parent = stackalloc float[12], local = stackalloc float[12], result = stackalloc float[12], angles = stackalloc float[3];
        G_CalcTagParentAxis(ent, parent);
        for (int i = 0; i < 12; ++i)
            local[i] = mem.F32(info + TagAxis + (uint)i * 4);
        for (int r = 0; r < 4; ++r)
        {
            for (int c = 0; c < 3; ++c)
            {
                float x = local[r * 3] * parent[c], y = parent[3 + c] * local[r * 3 + 1];
                bool yFirst = c == 0 && r != 0;
                float value = (yFirst ? y + x : x + y) + local[r * 3 + 2] * parent[6 + c];
                result[r * 3 + c] = r == 3 ? value + parent[9 + c] : value;
            }
        }
        GscBuiltinsCommon.AxisToAngles(result, angles);
        uint phys = mem.U32(ent + (uint)GL.gentity_t.vehicle) + VH.phys;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(ent + GE.r_currentOrigin + i * 4) = result[9 + (int)i];
            mem.F32(ent + GE.r_currentAngles + i * 4) = angles[(int)i];
            mem.F32(phys + VP.origin + i * 4) = result[9 + (int)i];
            mem.F32(phys + VP.angles + i * 4) = angles[(int)i];
        }
        for (uint i = 0; i < 3; ++i)
        {
            float v = mem.F32(phys + VP.origin + i * 4) - mem.F32(phys + VP.prevOrigin + i * 4);
            mem.F32(phys + VP.vel + i * 4) = v * 20.0f;
        }
        for (uint i = 0; i < 3; ++i)
        {
            float v = mem.F32(phys + VP.angles + i * 4) - mem.F32(phys + VP.prevAngles + i * 4);
            mem.F32(phys + VP.rotVel + i * 4) = v * 20.0f;
        }
    }

    // ===== t6mp 0085ea00: VEH_TouchEntities(ent in ecx) (server 006087e0) =====
    // The entities in the vehicle's box swept over this frame's move and moved ahead by its velocity over
    // vehicle_collision_prediction_time: players, script movers, missiles, corpses and vehicles that do not stand on it
    // and whose box (taken back by the prediction; a script_model's is its model's physics box, any box at least as high
    // as it is wide) is in contact with it are notified "touch" both ways and both touch handlers run.
    internal void VEH_TouchEntities(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint phys = veh + VH.phys;
        uint selfTouch = EntityTouch(mem.U8(ent + GE.handler));
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3], prediction = stackalloc float[3];
        float t = VehCollisionPredictionDvar();                                                 // 0085eb01 005be6f0
        for (uint i = 0; i < 3; ++i)
        {
            float delta = mem.F32(phys + VP.origin + i * 4) - mem.F32(phys + VP.prevOrigin + i * 4);
            float lo = mem.F32(ent + GL.gentity_t.r + GL.entityShared_t.absmin + i * 4);
            float hi = mem.F32(ent + GL.gentity_t.r + GL.entityShared_t.absmax + i * 4);
            if (delta > 0.0f)                                                                   // 00470720
                hi += delta;
            else
                lo += delta;
            float p = mem.F32(phys + VP.vel + i * 4) * t;
            prediction[(int)i] = p;
            mins[(int)i] = p + lo;
            maxs[(int)i] = p + hi;
        }
        int mask = VehRidingDvar() ? 0x80e091 : 0x280e091;
        // 0085ebc9 005ea190 SV_AreaEntities (CM_AreaEntities_r from the root) into a list the think reuses: the handlers
        // called below do not come back here.
        if (!worldSectorsMapped_)
            throw Trap(0x008875d0, "VEH_TouchEntities before CM_ClearWorld: the world sector tree is not built");
        List<int> list = vehTouchList_;
        list.Clear();
        CM_AreaEntities_r(1, mins, maxs, mask, list, 0x400);
        int number = mem.I32(ent + GE.s_number);
        Span<float> bmins = stackalloc float[3], bmaxs = stackalloc float[3];
        for (int n = 0; n < list.Count; ++n)
        {
            uint other = T6GameMemory.Ent(list[n]);
            uint otherTouch = EntityTouch(mem.U8(other + GE.handler));
            if (mem.I32(other + GE.s_number) == number)
                continue;
            ushort eType = mem.U16(other + GE.s_eType);
            if (eType is not (1 or 6 or 4 or 0x10 or 0xe))
                continue;
            if (mem.I16(other + GE.s_groundEntityNum) == number)
                continue;
            if (mem.U16(other + GE.classname) == scr_const["script_model"])
            {
                if (mem.U16(other + GE.model) == 0)
                    continue;
                T6ServerDObj dobj = Com_GetServerDObj(mem.I32(other + GE.s_number))
                    ?? throw Trap(0x0085ec6a, "VEH_TouchEntities: a script_model with a model and no DObj (retail reads a NULL DObj)");
                DObjPhysicsGetBounds(dobj, out Vector3 pmins, out Vector3 pmaxs);               // 0085ec7a 005ca4d0
                bmins[0] = mem.F32(other + GE.r_currentOrigin) + pmins.X;
                bmins[1] = mem.F32(other + GE.r_currentOrigin + 4) + pmins.Y;
                bmins[2] = mem.F32(other + GE.r_currentOrigin + 8) + pmins.Z;
                bmaxs[0] = mem.F32(other + GE.r_currentOrigin) + pmaxs.X;
                bmaxs[1] = mem.F32(other + GE.r_currentOrigin + 4) + pmaxs.Y;
                bmaxs[2] = mem.F32(other + GE.r_currentOrigin + 8) + pmaxs.Z;
            }
            else
            {
                for (uint i = 0; i < 3; ++i)
                {
                    bmins[(int)i] = mem.F32(other + GL.gentity_t.r + GL.entityShared_t.absmin + i * 4);
                    bmaxs[(int)i] = mem.F32(other + GL.gentity_t.r + GL.entityShared_t.absmax + i * 4);
                }
            }
            // 00466c90: a box flatter than its larger horizontal extent grows evenly in z to that extent.
            float wx = bmaxs[0] - bmins[0], wy = bmaxs[1] - bmins[1], wz = bmaxs[2] - bmins[2];
            float width = wx - wy >= 0.0f ? wx : wy;
            if (width > wz)
            {
                float grow = (width - wz) * 0.5f;
                bmins[2] -= grow;
                bmaxs[2] = grow + bmaxs[2];
            }
            for (int i = 0; i < 3; ++i)
            {
                bmins[i] -= prediction[i];
                bmaxs[i] -= prediction[i];
            }
            if (!SV_EntityContact(bmins, bmaxs, ent))                                           // 0085edc7 004d8fc0
                continue;
            if (Scr_IsSystemActive())
            {
                Scr_AddEntity(ent);
                GscVm.Scr_NotifyNum(inst, mem.I32(other + GE.s_number), 0, scr_const["touch"], 1);
                Scr_AddEntity(other);
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["touch"], 1);
            }
            if (otherTouch != 0)
                EntityTouchCall(otherTouch, other, ent);                                        // 0085ee22
            if (selfTouch != 0)
                EntityTouchCall(selfTouch, ent, other);                                         // 0085ee33
            // 0085ee38: a client, or a live actor: a sticky missile standing on the vehicle is pushed (0085e9b0).
            uint actor = mem.U32(other + (uint)GL.gentity_t.actor);
            if (mem.U16(other + GE.s_eType) == 1 || (actor != 0 && mem.I32(actor + 0x1bc8) != 0))
                VEH_PushStickyMissile(ent, other);
        }
        GlassSv_PredictTouch(ent);                                                              // 0085ee69 004a8520
    }

    // ===== t6mp 0085e9b0: the sticky missile on a vehicle (other in eax, the vehicle in edi) =====
    // An unlinked missile (eType 4) standing on the vehicle whose weapon sticks to everything (stickiness 1 or 2) is
    // pushed along (PushAttachedStickyMissile 0085e690).
    void VEH_PushStickyMissile(uint ent, uint other)
    {
        if (mem.U32(other + (uint)GL.gentity_t.tagInfo) != 0 || mem.I16(other + GE.s_groundEntityNum) != mem.I32(ent + GE.s_number)
            || mem.U16(other + GE.s_eType) != 4)
            return;
        int stickiness = (int)WeaponDefs.Def(mem.U32(other + GL.gentity_t.s + GL.entityState_s.weapon)).stickiness;
        if (stickiness is 1 or 2)
            PushAttachedStickyMissile(ent, other);                                              // 0085e690 (server 00607c80)
    }

    // ===== t6mp 0085e690: PushAttachedStickyMissile(vehicle, missile) (server 00607c80) =====
    // Rigidly carries an unlinked sticky missile along the vehicle's frame-to-frame translation and rotation
    // (phys.prevOrigin/prevAngles -> phys.origin/angles), updating r.currentOrigin, s.lerp.pos.trBase,
    // r.currentAngles, and s.lerp.apos.trBase.
    void PushAttachedStickyMissile(uint vehicle, uint missile)
    {
        uint phys = mem.U32(vehicle + (uint)GL.gentity_t.vehicle) + VH.phys;
        float dx = mem.F32(missile + GE.r_currentOrigin) - mem.F32(phys + VP.prevOrigin);
        float dy = mem.F32(missile + GE.r_currentOrigin + 4) - mem.F32(phys + VP.prevOrigin + 4);
        float dz = mem.F32(missile + GE.r_currentOrigin + 8) - mem.F32(phys + VP.prevOrigin + 8);
        Span<float> newVehMat = stackalloc float[9], oldVehMat = stackalloc float[9], ang = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
            ang[(int)i] = mem.F32(phys + VP.angles + i * 4);
        GscBuiltinsCommon.AnglesToAxis(ang, newVehMat);
        for (uint i = 0; i < 3; ++i)
            ang[(int)i] = mem.F32(phys + VP.prevAngles + i * 4);
        GscBuiltinsCommon.AnglesToAxis(ang, oldVehMat);
        float m00 = newVehMat[3] * oldVehMat[3] + newVehMat[0] * oldVehMat[0] + newVehMat[6] * oldVehMat[6];
        float m01 = newVehMat[4] * oldVehMat[3] + newVehMat[1] * oldVehMat[0] + newVehMat[7] * oldVehMat[6];
        float m02 = newVehMat[5] * oldVehMat[3] + newVehMat[2] * oldVehMat[0] + newVehMat[8] * oldVehMat[6];
        float m10 = newVehMat[3] * oldVehMat[4] + newVehMat[0] * oldVehMat[1] + newVehMat[6] * oldVehMat[7];
        float m11 = newVehMat[4] * oldVehMat[4] + newVehMat[1] * oldVehMat[1] + newVehMat[7] * oldVehMat[7];
        float m12 = newVehMat[5] * oldVehMat[4] + newVehMat[2] * oldVehMat[1] + newVehMat[8] * oldVehMat[7];
        float m20 = newVehMat[3] * oldVehMat[5] + newVehMat[0] * oldVehMat[2] + newVehMat[6] * oldVehMat[8];
        float m21 = newVehMat[4] * oldVehMat[5] + newVehMat[1] * oldVehMat[2] + newVehMat[7] * oldVehMat[8];
        float m22 = newVehMat[5] * oldVehMat[5] + newVehMat[2] * oldVehMat[2] + newVehMat[8] * oldVehMat[8];
        float ox = mem.F32(phys + VP.origin) + m10 * dy + m00 * dx + m20 * dz;
        float oy = mem.F32(phys + VP.origin + 4) + m11 * dy + m01 * dx + m21 * dz;
        float oz = mem.F32(phys + VP.origin + 8) + m12 * dy + m02 * dx + m22 * dz;
        mem.F32(missile + GE.r_currentOrigin) = ox;
        mem.F32(missile + GE.r_currentOrigin + 4) = oy;
        mem.F32(missile + GE.r_currentOrigin + 8) = oz;
        uint posBase = missile + GE.s_pos + (uint)GL.trajectory_t.trBase;
        mem.F32(posBase) = ox;
        mem.F32(posBase + 4) = oy;
        mem.F32(posBase + 8) = oz;
        for (uint i = 0; i < 3; ++i)
            ang[(int)i] = mem.F32(missile + GE.r_currentAngles + i * 4);
        GscBuiltinsCommon.AnglesToAxis(ang, oldVehMat);
        newVehMat[0] = oldVehMat[1] * m10 + oldVehMat[0] * m00 + oldVehMat[2] * m20;
        newVehMat[2] = oldVehMat[1] * m12 + oldVehMat[0] * m02 + oldVehMat[2] * m22;
        newVehMat[1] = oldVehMat[1] * m11 + oldVehMat[0] * m01 + oldVehMat[2] * m21;
        newVehMat[3] = oldVehMat[4] * m10 + oldVehMat[3] * m00 + oldVehMat[5] * m20;
        newVehMat[5] = oldVehMat[4] * m12 + oldVehMat[3] * m02 + oldVehMat[5] * m22;
        newVehMat[6] = oldVehMat[7] * m10 + oldVehMat[6] * m00 + oldVehMat[8] * m20;
        newVehMat[4] = oldVehMat[4] * m11 + oldVehMat[3] * m01 + oldVehMat[5] * m21;
        newVehMat[7] = oldVehMat[7] * m11 + oldVehMat[6] * m01 + oldVehMat[8] * m21;
        newVehMat[8] = oldVehMat[7] * m12 + oldVehMat[6] * m02 + oldVehMat[8] * m22;
        GscBuiltinsCommon.AxisToAngles(newVehMat, ang);
        uint aposBase = missile + GE.s_apos + (uint)GL.trajectory_t.trBase;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(missile + GE.r_currentAngles + i * 4) = ang[(int)i];
            mem.F32(aposBase + i * 4) = ang[(int)i];
        }
    }

    /// <summary>The speed below which a vehicle's touch does no collision damage (t6mp 00d51aec, a float of the image: 88).</summary>
    const float VehCollisionDamageMinSpeed = 88.0f;

    // ===== t6mp 006debe0: Scr_Vehicle_Touch(self, other, touched) (entityHandlers[0x19 / 0x1a].touch; server 00617690) =====
    // The collision damage of a moving vehicle: to a player, a corpse, a script mover or a vehicle that takes damage, is
    // not linked, does not stand on the vehicle and (a player) is not carried by it (vehicle_riding). Not for a remote
    // controlled def, nor for a def without collision damage, nor against the driver's own team.
    internal void Scr_Vehicle_Touch(uint self, uint other)
    {
        XMemory z = Database.Memory;
        uint veh = mem.U32(self + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        ushort eType = mem.U16(other + GE.s_eType);
        if (eType is not (1 or 0x10 or 6 or 0xe))
            return;
        if (mem.U8(other + GE.takedamage) == 0 || mem.U32(other + (uint)GL.gentity_t.tagInfo) != 0)
            return;
        if (eType == 1 && VehRidingDvar())
            return;
        if (mem.I16(other + GE.s_groundEntityNum) == mem.I32(self + GE.s_number))
            return;
        if (z.I32(def + VD.remoteControl) != 0)                                                 // 006dec78: def + 8
            return;
        uint attacker = self;
        uint driver = VEH_GetSeatOccupantEntity(veh, 0);                                        // 006dec85 004156a0
        if (driver != 0)
        {
            uint otherClient = mem.U32(other + GE.client);
            if (otherClient != 0)
            {
                int team = mem.I32(mem.U32(driver + GE.client) + (uint)(GC.sess_cs + GL.clientState_s.team));
                if (team == mem.I32(otherClient + (uint)(GC.sess_cs + GL.clientState_s.team)) && team != 0)
                    return;
            }
            attacker = driver;
        }
        float collisionDamage = z.F32(def + VD.collisionDamage);                                // def + 0x134
        if (0.0f >= collisionDamage)
            return;
        // 006decdd: Vec3NormalizeTo (006d1f00) of the velocity: the direction, and the speed it had.
        float vx = mem.F32(veh + VH.phys + VP.vel), vy = mem.F32(veh + VH.phys + VP.vel + 4), vz = mem.F32(veh + VH.phys + VP.vel + 8);
        float length = MathF.Sqrt(vx * vx + vy * vy + vz * vz);
        float inverse = 1.0f / (-length >= 0.0f ? 1.0f : length);
        float dirX = vx * inverse, dirY = inverse * vy, dirZ = inverse * vz;
        if (0.001f > length)
            return;
        int damage;
        if (eType == 6 && (mem.U8(other + VehLerp + 0x1c) & 1) != 0)                            // 00683790: a script mover with bit 1 of [ent + 0x70]
            damage = 1;                                                                         // 006ded02..006ded14: both tests are the same function
        else
        {
            // 006ded4d: the direction to the other in the plane (Vec2Normalize 00534010).
            float tx = mem.F32(other + GE.r_currentOrigin) - mem.F32(self + GE.r_currentOrigin);
            float ty = mem.F32(other + GE.r_currentOrigin + 4) - mem.F32(self + GE.r_currentOrigin + 4);
            float tlen = MathF.Sqrt(tx * tx + ty * ty);
            float tinv = 1.0f / (-tlen >= 0.0f ? 1.0f : tlen);
            tx *= tinv;
            ty = tinv * ty;
            uint otherClient = mem.U32(other + GE.client);
            if (otherClient != 0 && (mem.U8(otherClient + GL.playerState_s.pm_flags) & 1) != 0)
                damage = 999999;                                                                // 006ded9b: a prone player is run over
            else
            {
                float dot = dirY * ty + dirX * tx;
                if (0.8f > dot)
                    return;
                float speed = MathF.Abs(mem.F32(veh + VH.speed));
                if (VehCollisionDamageMinSpeed > speed)
                    return;
                float fraction = (speed - VehCollisionDamageMinSpeed) / z.F32(def + VD.collisionSpeed);   // def + 0x138
                if (fraction > 1.0f)
                    fraction = 1.0f;
                damage = (int)((dot - 0.8f) * 5.0000005f * fraction * collisionDamage);
                if (damage <= 0)
                    return;
            }
        }
        float[] dir = [dirX, dirY, dirZ];
        float[] point = [mem.F32(other + GE.r_currentOrigin), mem.F32(other + GE.r_currentOrigin + 4), mem.F32(other + GE.r_currentOrigin + 8)];
        G_Damage(other, self, attacker, dir, point, damage, 0, 0xa, 0xff, 0, 0, 0, 0, 0);       // 004bb630
    }
}
