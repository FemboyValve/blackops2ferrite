using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VPP = T6.Game.GL.vehicle_pathpos_t;
using VN = T6.Game.GL.vehicle_node_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// The vehicle entity (Docs/T6VehiclePort.md, group 3): G_SpawnVehicle and its init chain (VEH_InitEntity, VEH_InitVehicle,
// VEH_InitPhysics, VEH_InitFromInfo), the tag table, VEH_SetPosition, G_FreeVehicle, the level hooks and the spawn / free
// builtins. Transcribed from the t6mp bodies; the dedicated server's Vehicle\g_vehicle_part0*.cpp names them.
//
// vehicle_t is the server header's layout (GL.vehicle_t); every member written here is at the offset the t6mp bodies use
// (the constants are the generated ones, the t6mp offsets are in the comments where a body was read). A VehicleDef is the
// zone struct (L.VehicleDef): t6mp's def + 0x324 is the XModel pointer `model`.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>ET_HELICOPTER / ET_VEHICLE / ET_VEHICLE_CORPSE.</summary>
    const int ET_HELICOPTER = 0xc, ET_VEHICLE = 0xe, ET_VEHICLE_CORPSE = 0xf;

    /// <summary>The static entity range of vehicles: 0x10 slots from entity 0x3e (t6mp 00645db0).</summary>
    const int VehicleEntityFirst = 0x3e, VehicleEntityCount = 0x10;

    /// <summary>entityHandlers 0x19 (a vehicle's first think, Scr_Vehicle_Init 004520b0), 0x1a (Scr_Vehicle_Think 004c73c0)
    /// and 0x1b (a freed vehicle: no callbacks).</summary>
    const int VehicleInitHandler = 0x19, VehicleHandler = 0x1a, VehicleFreedHandler = 0x1b;

    /// <summary>The seats of a vehicle_t (t6mp 005b18b3: lea ecx, [edi + 0xb]).</summary>
    internal const int VehicleSeatCount = 11;

    /// <summary>A free seat / a seat a script occupied (setseatoccupied).</summary>
    internal const int VehicleSeatFree = 0x3ff, VehicleSeatScript = 0x3fe;

    /// <summary>s.lerp.u.vehicle (entityState +0x54): steerYaw, bodyRoll, gunnerAngles[4] (pitch / yaw shorts at +8),
    /// the throttle / bodyPitch short (+0x18), gunPitch (+0x1a), gunYaw (+0x1c), targetRotorSpeed (+0x1e).</summary>
    const uint VehLerp = (uint)(GE.s_lerp + GL.LerpEntityState.u);

    /// <summary>s.un2 (entityState +0x90): the vehicle state bits word and, at +2, the def index byte the clients read.</summary>
    const uint VehUn2 = (uint)(GL.gentity_t.s + GL.entityState_s.un2);

    // The scr_const tag tables of g_vehicle (t6mp 00d519cc ..): pointers to scr_const members, in this order.
    static readonly string[] s_vehWheelTags =
        ["tag_wheel_front_left", "tag_wheel_front_right", "tag_wheel_back_left", "tag_wheel_back_right", "tag_wheel_middle_left", "tag_wheel_middle_right"];
    static readonly string[] s_vehFlashTags = ["tag_flash", "tag_flash2", "tag_flash3", "tag_flash4"];
    static readonly string[] s_vehGunnerBarrelTags = ["tag_gunner_barrel1", "tag_gunner_barrel2", "tag_gunner_barrel3", "tag_gunner_barrel4"];
    static readonly string[] s_vehGunnerTurretTags = ["tag_gunner_turret1", "tag_gunner_turret2", "tag_gunner_turret3", "tag_gunner_turret4"];
    static readonly string[] s_vehGunnerFlashTags = ["tag_flash_gunner1", "tag_flash_gunner2", "tag_flash_gunner3", "tag_flash_gunner4"];
    static readonly string[] s_vehGunnerFlash2Tags = ["tag_flash_gunner1a", "tag_flash_gunner2a", "tag_flash_gunner3a", "tag_flash_gunner4a"];
    static readonly string[] s_vehSeatTags =
        ["tag_driver", "tag_gunner1", "tag_gunner2", "tag_gunner3", "tag_gunner4", "tag_passenger1", "tag_passenger2", "tag_passenger3",
         "tag_passenger4", "tag_passenger5", "tag_passenger6"];
    static readonly string[] s_vehEntryTags = ["tag_enter_left", "tag_enter_right", "tag_enter_back", "tag_enter_gunner3", "tag_enter_gunner4"];
    static readonly string[] s_vehEntryAltTags = ["tag_enter_driver", "tag_enter_gunner1", "tag_enter_gunner2", "tag_enter_gunner3", "tag_enter_gunner4"];

    /// <summary>bg_vehicleDefs[index] (t6mp 0044f950): the zone address of the def.</summary>
    internal uint VehDef(int index) => VehicleDefs.Def(index);

    /// <summary>bg_vehicleDefs[veh->defIndex].</summary>
    internal uint VehDefOf(uint veh) => VehicleDefs.Def(mem.I16(veh + VH.defIndex));

    /// <summary>VehicleDef.type (the short at def + 4).</summary>
    internal int VehDefType(uint def) => Database.Memory.I16(def + VD.type);

    // ===== t6mp 00645db0: the static vehicle entity =====
    // G_SpawnStaticEntity(0x3e, 0x10, "vehicle") (0085d770); the entity's useCount goes to s.lerp.useCount (+0x78).
    uint G_SpawnVehicleEntity()
    {
        uint ent = G_SpawnStaticEntity(VehicleEntityFirst, VehicleEntityCount, "vehicle");
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.useCount) = (ushort)mem.I32(ent + GE.useCount);
        return ent;
    }

    // ---- the bone queries of the init chain ----

    // ===== t6mp 0068dc10: G_DObjGetLocalBoneIndexMatrix(ent, boneIndex) =====
    // The bone's model-space matrix of the entity's server DObj (G_DObjCalcBone 00573d70, the skeleton 00495650). The
    // port's server DObj holds the authored pose of a non-player entity: a vehicle's bone controllers (the body tilt, the
    // turret and gunner angles: Scr_Vehicle_Controller 00579830) are not applied to it.
    T6DObjAnimMat G_DObjGetLocalBoneIndexMatrix(uint ent, int boneIndex) => ServerDObjBoneSample(ent, boneIndex);

    // ===== t6mp 00693470: G_DObjGetWorldBoneIndexPos(ent, boneIndex, pos) =====
    // The bone's translation through the entity's axis (AnglesToAxis 004d01f0) and origin (MatrixTransformVector43 005f0230).
    void G_DObjGetWorldBoneIndexPos(uint ent, int boneIndex, out Vector3 pos)
    {
        Vector3 t = ServerDObjBoneSample(ent, boneIndex).Translation;
        Span<float> angles = [mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        float x = axis[3] * t.Y + t.X * axis[0];                                                // 005f0238..005f024e
        x += axis[6] * t.Z;
        x += mem.F32(ent + GE.r_currentOrigin);
        float y = axis[1] * t.X + axis[4] * t.Y;                                                // 005f0269..005f027c
        y += axis[7] * t.Z;
        y += mem.F32(ent + GE.r_currentOrigin + 4);
        float z = axis[2] * t.X + axis[5] * t.Y;                                                // 005f0298..005f02ab
        z += axis[8] * t.Z;
        z += mem.F32(ent + GE.r_currentOrigin + 8);
        pos = new Vector3(x, y, z);
    }

    // ===== t6mp 00592400: DObjGetBasePoseMatrix(dobj, boneIndex, mat) (server 007163d0) =====
    // A bone of the first model: that model's base pose (XModelGetBasePose 0059dec0). A bone of a later model is composed
    // through the DObj hierarchy (DObjGetHierarchyBits 00714ca0 + DObjCalcBaseSkel 00717a10) over each model's base locals.
    T6DObjAnimMat DObjGetBasePoseMatrix(T6ServerDObj dobj, int boneIndex)
    {
        XMemory z = Database.Memory;
        if ((uint)boneIndex < z.U8(dobj.Models[0] + (uint)L.XModel.numBones))
        {
            uint m = z.U32(dobj.Models[0] + (uint)L.XModel.baseMat) + (uint)boneIndex * 32;
            return new T6DObjAnimMat(new Quaternion(z.F32(m), z.F32(m + 4), z.F32(m + 8), z.F32(m + 12)),
                new Vector3(z.F32(m + 16), z.F32(m + 20), z.F32(m + 24)), z.F32(m + 28));
        }
        var cache = DObjPoseStatics(dobj);
        var models = cache.Skeletons;
        int[][] duplicates = cache.Duplicates;
        var result = new T6DObjAnimMat[models.Length][];
        var flat = dobjFlatScratch_;
        int flatCount = 0;
        for (int m = 0; m < models.Length; ++m)
        {
            var local = PoseSampler.BaseLocals(dobj.Models[m]);
            result[m] = new T6DObjAnimMat[local.Length];
            for (int b = 0; b < local.Length; ++b)
            {
                T6DObjAnimMat composed;
                int duplicate = duplicates[m][b], parentBone = models[m].Bones[b].Parent;
                if (duplicate >= 0)
                    composed = flat[duplicate];
                else if (parentBone >= 0)
                    composed = T6DObjPose.Child(result[m][parentBone], local[b]);
                else if (m == 0 || dobj.ParentTags[m] == 0xff)
                    composed = T6DObjPose.Root(local[b]);
                else
                {
                    int parentModel = dobj.ParentModels[m], tag = dobj.ParentTags[m];
                    if (parentModel >= m || tag >= result[parentModel].Length)
                        throw Trap(0x00717a10, "DObjCalcBaseSkel: invalid authored model parent/tag.");
                    var adjusted = T6DObjPose.AdjustRoot(local[b], dobj.AttachmentRotations[m], dobj.AttachmentTranslations[m]);
                    composed = T6DObjPose.Child(result[parentModel][tag], adjusted);
                }
                result[m][b] = composed;
                flat[flatCount++] = composed;
                if (flatCount - 1 == boneIndex)
                    return composed;
            }
        }
        throw Trap(0x005b8730, $"DObjGetBasePoseMatrix: bone {boneIndex} is outside the DObj's {flatCount} bones");
    }

    // ===== t6mp 00664420 -> 006d0ae0: the parent of a DObj bone (-1: none, or no DObj) =====
    // The model that holds the bone; a root bone of a model (bone - numRootBones < 0) has no parent here; else
    // bone - parentList[bone - numRootBones], as a DObj-wide index.
    int G_DObjGetParentBoneIndex(uint ent, int boneIndex)
    {
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));
        if (dobj == null)
            return -1;
        XMemory z = Database.Memory;
        int offset = 0;
        foreach (uint model in dobj.Models)
        {
            int numBones = z.U8(model + (uint)L.XModel.numBones);
            int local = boneIndex - offset;
            if (local < numBones)
            {
                int numRootBones = z.U8(model + (uint)L.XModel.numRootBones);                   // 006d0b18
                if (local - numRootBones < 0)
                    return -1;
                int parentDelta = z.U8(z.U32(model + (uint)L.XModel.field6_0xc) + (uint)(local - numRootBones));   // 006d0b25: XModel.parentList
                return offset - parentDelta + local;
            }
            offset += numBones;
        }
        return -1;
    }

    // ===== t6mp 004b19d0: G_SpawnVehicle(ent, typeName, load) (server 00613ba0) =====
    // load: 1 for a vehicle of the map (SP_script_vehicle) and for a helicopter, 0 for spawnvehicle (the contents are then
    // set here; the map's vehicles get theirs in G_SetupScrVehicles).
    internal void G_SpawnVehicle(uint ent, string typeName, int load)
    {
        MapVehicleStore();
        int slot = 0;
        while (slot < MaxVehicles && mem.I32(VehicleAt(slot) + VH.entNum) != VehicleSlotFree)
            ++slot;
        if (slot == MaxVehicles)
            throw Com_Error(1, $"Hit max vehicle count [{MaxVehicles}]\n");                       // 004b1a3a
        uint veh = VehicleAt(slot);
        int defIndex = VehicleDefs.VEH_GetDefFromName(typeName);                                // 004b1a50 00491af0
        if (defIndex < 0)
            throw Com_Error(1, $"Can't find info for script vehicle [{typeName}]\n");             // 004b1a5e
        XMemory z = Database.Memory;
        uint def = VehDef(defIndex);
        if (level_initializing == 0)
        {
            // 004b1a86: the turret weapon must be registered (BG_GetWeaponForFullName 006f80f0, itemRegistered 0046fbf0).
            uint turretName = z.U32(def + VD.turretWeapon);
            uint weapon = turretName == 0 ? 0 : G_GetWeaponForFullName(z.CString(turretName));
            if (itemRegistered_[weapon & 0xff] == 0)
                GscVm.Scr_Error(inst, $"vehicle '{z.CString(z.U32(def + VD.name))}' not precached", false);
        }
        vehicleGroundVisitors.Remove(veh);
        mem.Clear(veh, VH.Size);                                                                // 004b1ac8
        // 004b1b89..004b1c33: the wheel proximity cache starts empty: the collision visitor's bounds are inverted
        // (+-1e38, t6mp 00c1bf90 / 00c0777c), no primitive, no hit, the last pose is "never" (FLT_MAX). The visitor's
        // vtable word (+0x840, 00c6c5f8 in the image) is an address of the retail image: left 0, the cache's reader
        // (the wheel traces of VEH_GroundPlant) is the motion code's.
        uint cache = veh + VH.vehicle_cache;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(cache + GL.vehicle_cache_t.proximity_data + 0x10 + i * 4) = 9.9999997e37f;
            mem.F32(cache + GL.vehicle_cache_t.proximity_data + 0x20 + i * 4) = -9.9999997e37f;
        }
        for (uint i = 0; i < 6; ++i)
        {
            mem.I32(cache + GL.vehicle_cache_t.hit_indices + i * 4) = -1;
            mem.F32(cache + GL.vehicle_cache_t.lastOrigin + i * 4) = float.MaxValue;            // lastOrigin, lastAngles
        }
        mem.I32(veh + VH.targetEnt) = 0x3ff;
        VEH_InitEntity(ent, veh, defIndex);                                                     // 004b1c46 00464db0
        VEH_InitVehicle(ent, veh, defIndex);                                                    // 004b1c4e 005b16b0
        int spawnflags = mem.I32(ent + GE.spawnflags);
        if ((spawnflags & 2) == 0)
        {
            mem.I16(ent + GE.s_eType) = ET_VEHICLE;
            G_DObjUpdate(ent);                                                                  // 004b1c6c 004bd5e0
            VEH_DObjHasRequiredTags(ent, defIndex);                                             // 004b1c74 0085db70 (the result is not read)
        }
        if (load == 0)
        {
            mem.I32(ent + GE.r_contents) = (spawnflags & 1) != 0 ? 0xa12080 : 0x812080;
            VehAddModelContents(ent, VehDefOf(mem.U32(ent + (uint)GL.gentity_t.vehicle)));      // 004b1ca0..004b1cde
        }
        G_UpdateVehicleTags(ent);                                                               // 004b1ce5 005129d0
        Span<float> origin = [mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)];
        Span<float> angles = [mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)];
        Span<float> zero = stackalloc float[3];
        VEH_SetPosition(ent, origin, zero, angles);                                             // 004b1cfe 005536c0
        if ((mem.I32(ent + GE.spawnflags) & 2) != 0)
        {
            G_FreeVehicle(ent);                                                                 // 004b1d11 004582d0
            mem.I16(ent + GE.s_eType) = ET_VEHICLE_CORPSE;
            return;
        }
        if (z.I32(def + VD.isSentient) != 0)                                                    // 004b1d2d: def + 0x824
        {
            Sentient_Alloc(ent);                                                                // 004b1d37 0057ae20
            uint sentient = mem.U32(ent + (uint)GL.gentity_t.sentient);
            if (sentient != 0)
            {
                mem.U32(veh + VH.sentient) = sentient;
                if (mem.I32(sentient + 4) != mem.I32(veh + VH.team))                           // 004b1d5b 006f3850
                    mem.I32(sentient + 4) = mem.I32(veh + VH.team);
                mem.F32(veh + VH.sight) = 0.574f;                                               // sight.fovDot (+0x1264)
                mem.F32(veh + VH.sight + 200) = 0.819f;                                         // sight.fovDotBusy (+0x132c)
                mem.F32(veh + VH.sight + 4) = 67108864.0f;                                      // sight.fMaxSightDistSqrd (+0x1268)
                mem.I32(veh + VH.sight + 204) = 100;                                            // sight.latency (+0x1330)
            }
        }
    }

    /// <summary>The contents of the def's model join the entity's (t6mp 004b1cb5..004b1cde, 00423d4d..: a model that is
    /// not the default asset: DB_IsXAssetDefault 005fae40, XModelGetContents 00471070).</summary>
    void VehAddModelContents(uint ent, uint def)
    {
        XMemory z = Database.Memory;
        uint model = z.U32(def + VD.model);
        if (model != 0 && !Database.IsDefault(XAssetType.XModel, z.CString(z.U32(model))))
            mem.U32(ent + GE.r_contents) |= XModelShape(model).Contents;
    }

    // ===== t6mp 00464db0: VEH_InitEntity(ent, veh, defIndex) (server 00604690) =====
    void VEH_InitEntity(uint ent, uint veh, int defIndex)
    {
        XMemory z = Database.Memory;
        uint def = VehDef(defIndex);
        mem.I32(ent + GE.flags) |= 0x1000;
        mem.U8(ent + GE.handler) = VehicleInitHandler;
        mem.U8(ent + GE.r_svFlags) = 4;
        mem.I32(ent + GE.r_contents) = (mem.I32(ent + GE.spawnflags) & 1) != 0 ? 0xa12080 : 0x812080;
        // 00464dff..00464e1c: s.lerp.eFlags bit 0x20000 is stored again when it is set (nothing changes).
        mem.I16(ent + GE.s_eType) = ET_VEHICLE;
        mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType) = 1;
        mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType) = 1;
        mem.I32(ent + GL.gentity_t.s + GL.entityState_s.time2) = 0;
        mem.I32(ent + GL.gentity_t.s + GL.entityState_s.loopSoundId) = 0;
        mem.U16(ent + GL.gentity_t.s + GL.entityState_s.loopSoundFade) = 0;
        if (DvarInt("g_connectpaths") == 0)                                                     // 00464e42 00441060
        {
            uint turretName = z.U32(def + VD.turretWeapon);
            mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon) = turretName == 0 ? 0 : G_GetWeaponForFullName(z.CString(turretName));
        }
        mem.U8(ent + GL.gentity_t.s + GL.entityState_s.weaponModel) = 0;
        // s.lerp.u.vehicle: steerYaw, bodyRoll, the four gunner angle pairs, the body pitch, gunPitch and gunYaw are 0
        // (the shorts are ANGLE2SHORT(0): 00464e6a..00464ecf), targetRotorSpeed 0xff.
        mem.F32(ent + VehLerp) = 0.0f;
        mem.F32(ent + VehLerp + 4) = 0.0f;
        for (uint i = 0; i < 8; ++i)
            mem.U16(ent + VehLerp + 8 + i * 2) = 0;
        mem.U16(ent + VehLerp + 0x18) = 0;
        mem.U16(ent + VehLerp + 0x1a) = 0;
        mem.U16(ent + VehLerp + 0x1c) = 0;
        mem.U8(ent + VehUn2 + 2) = (byte)defIndex;                                              // 00464f16: [ent + 0x92]
        mem.U8(ent + VehLerp + 0x1e) = 0xff;                                                    // 00464f1c: [ent + 0x72]
        mem.U32(ent + (uint)GL.gentity_t.vehicle) = veh;
        mem.I32(ent + GE.flags) |= 0x800;
        mem.I32(ent + GE.nextthink) = level_time + 50;
        mem.U8(ent + GE.takedamage) = 1;                                                        // 00464f3f: word [ent + 0x16f] = 0x101
        mem.U8(ent + (uint)GL.gentity_t.active) = 1;
        mem.I32(ent + GE.clipmask) = 0x800211;
        uint model = z.U32(def + VD.model);
        if (model != 0 && !Database.IsDefault(XAssetType.XModel, z.CString(z.U32(model))))
        {
            // 00464f69: the entity's bounds are the model's (XModelGetBounds 00463aa0), its contents gain the model's.
            T6XModelShape shape = XModelShape(model);
            WriteVector(ent + GE.r_mins, shape.Mins);
            WriteVector(ent + GE.r_maxs, shape.Maxs);
            mem.U32(ent + GE.r_contents) |= shape.Contents;
            SV_LinkEntity(ent);
            return;
        }
        // 00464fac: no model in the def: the entity's own DObj, linked with the box of its radius (0041ab40 -> 00679760).
        G_DObjUpdate(ent);
        T6ServerDObj dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number))
            ?? throw Trap(0x0041ab40, "VEH_InitEntity: a vehicle whose def has no model and whose entity has no DObj (retail reads a NULL DObj)");
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        DObjLinkBox(dobj, mins, maxs);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(ent + GE.r_mins + i * 4) = mins[(int)i];
            mem.F32(ent + GE.r_maxs + i * 4) = maxs[(int)i];
        }
        SV_LinkEntity(ent);
    }

    // ===== t6mp 005b16b0: VEH_InitVehicle(ent, veh, defIndex) (server 006055f0) =====
    void VEH_InitVehicle(uint ent, uint veh, int defIndex)
    {
        XMemory z = Database.Memory;
        uint def = VehDef(defIndex);
        mem.I16(veh + VH.defIndex) = (short)defIndex;
        mem.I32(veh + VH.entNum) = mem.I32(ent + GE.s_number);
        mem.I32(veh + VH.moveState) = 0;
        mem.I32(veh + VH.flags) = 0;
        mem.U16(ent + VehUn2) = 0;                                                              // 005b16eb: word [ent + 0x90]
        uint turret = veh + VH.turret;
        mem.F32(turret + VTU.barrelOffset) = 0.0f;
        mem.F32(turret + VTU.heatVal) = 0.0f;
        mem.I32(turret + VTU.fireTime) = 0;
        mem.I32(turret + VTU.fireBarrel) = 0;
        mem.I32(turret + VTU.turretState) = 0;
        mem.I32(turret + VTU.flags) = 0;
        mem.I32(turret + VTU.overheating) = 0;
        mem.F32(veh + VH.turretRotScale) = 1.0f;
        mem.Clear(veh + VH.jitter, GL.VehicleJitter.Size);                                      // 005b173a: memset 0x3c
        mem.F32(veh + VH.maxDragSpeed) = 1056.0f;
        mem.F32(veh + VH.turningAbility) = 0.5f;
        mem.I32(veh + VH.manualMode) = 0;
        mem.F32(veh + VH.speed) = 0.0f;
        mem.F32(veh + VH.maxSpeedOverride) = 0.0f;
        mem.F32(veh + VH.pathTransitionTime) = 0.0f;
        mem.I32(veh + VH.hasTarget) = 0;
        mem.I32(veh + VH.targetEnt) = 0x3ff;
        mem.I16(veh + VH.lookAtText0) = 0;                                                      // 005b179d: dword [veh + 0x4e0]
        mem.I16(veh + VH.lookAtText1) = 0;
        for (uint i = 0; i < 6; ++i)                                                            // targetOrigin, targetOffset
            mem.F32(veh + VH.targetOrigin + i * 4) = 0.0f;
        mem.F32(veh + VH.joltDir) = 0.0f;
        mem.F32(veh + VH.joltDir + 4) = 0.0f;
        uint hover = veh + VH.hover;
        mem.F32(hover + GL.VehicleHover.hoverRadius) = 30.0f;
        mem.F32(hover + GL.VehicleHover.hoverSpeed) = 176.0f;
        mem.F32(hover + GL.VehicleHover.hoverAccel) = 88.0f;
        mem.F32(veh + VH.yawOverShoot) = 0.1f;
        mem.F32(veh + VH.joltTime) = 0.0f;
        mem.F32(veh + VH.joltWave) = 0.0f;
        mem.F32(veh + VH.joltSpeed) = 0.0f;
        mem.F32(veh + VH.joltDecel) = 0.0f;
        mem.I32(veh + VH.turretHitNum) = 0;
        mem.I32(hover + GL.VehicleHover.useHoverAccelForAngles) = 0;
        mem.I32(veh + VH.yawSlowDown) = 0;
        mem.F32(veh + VH.prevGoalYaw) = -1.0f;
        mem.F32(veh + VH.nearGoalNotifyDist) = 0.0f;
        mem.F32(veh + VH.modelSwapDelay) = z.F32(def + VD.modelSwapDelay);                      // def + 0x334
        mem.I32(veh + VH.oneExhaust) = z.I32(def + VD.oneExhaust);                              // def + 0x33c
        mem.F32(veh + VH.deathQuakeScale) = z.F32(def + VD.deathQuakeScale);                    // def + 0x408
        mem.F32(veh + VH.deathQuakeDuration) = z.F32(def + VD.deathQuakeDuration);
        mem.F32(veh + VH.deathQuakeRadius) = z.F32(def + VD.deathQuakeRadius);
        mem.I32(veh + VH.addToCompass) = z.I32(def + VD.addToCompass);                          // def + 0x448
        for (uint i = 0; i < VehicleSeatCount; ++i)
            mem.I32(veh + VH.seats + i * 4) = VehicleSeatFree;
        // 005b18c6..005b194b: the four gunners. With g_connectpaths 0, a gunner weapon whose index is still 0 in the def
        // is resolved (BG_GetWeaponForFullName 006f80f0; its low byte, written into the def as the registry does); the
        // gunner's target entity is none, its turret is cool.
        bool connectPaths = DvarInt("g_connectpaths") != 0;
        for (uint i = 0; i < 4; ++i)
        {
            if (!connectPaths && z.U16(def + VD.gunnerWeaponIndex + i * 2) == 0)
            {
                uint name = z.U32(def + VD.gunnerWeapon + i * 4);
                uint weapon = name == 0 ? 0 : G_GetWeaponForFullName(z.CString(name));
                ZoneW16(def + VD.gunnerWeaponIndex + i * 2, (ushort)(weapon & 0xff));
            }
            mem.I32(veh + VH.gunnerTargets + 8 + i * 0x2c) = 0x3ff;                             // 005b192b: [veh + 0x59c + i * 0x2c]
            uint gunner = veh + VH.gunnerTurrets + i * VTU.Size;
            mem.F32(gunner + VTU.heatVal) = 0.0f;
            mem.I32(gunner + VTU.overheating) = 0;
        }
        G_DObjUpdate(ent);                                                                      // 005b1952 004bd5e0
        VEH_InitPhysics(ent, defIndex);                                                         // 005b195e 00862ac0
        VEH_InitFromInfo(ent, def);                                                             // 005b196e 008629f0
    }

    // ===== t6mp 008629f0: VEH_InitFromInfo(def in ecx, ent in edx) (server 00604940) =====
    // The def's team (also the low nibble of s.lerp.faction), body pitch / roll limits, turn rates (yaw at the def's rate,
    // pitch and roll at half of it; yaw deceleration 0.65 of the acceleration) and the manual speed / acceleration.
    void VEH_InitFromInfo(uint ent, uint def)
    {
        XMemory z = Database.Memory;
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        int team = z.I32(def + VD.eTeam);                                                       // def + 0x438
        mem.I32(veh + VH.team) = team;
        uint faction = (uint)(ent + GE.s_lerp + GL.LerpEntityState.faction);
        mem.U16(faction) = (ushort)((mem.U16(faction) & 0xfff0) | (ushort)team);
        uint phys = veh + VH.phys;
        mem.F32(phys + VP.maxPitchAngle) = z.F32(def + VD.maxBodyPitch);                        // def + 0x12c
        mem.F32(phys + VP.maxRollAngle) = z.F32(def + VD.maxBodyRoll);                          // def + 0x130
        float rotRate = z.F32(def + VD.rotRate);                                                // def + 0x124
        mem.F32(phys + VP.maxAngleVel + 4) = rotRate;
        mem.F32(phys + VP.maxAngleVel) = rotRate * 0.5f;
        mem.F32(phys + VP.maxAngleVel + 8) = rotRate * 0.5f;
        float rotAccel = z.F32(def + VD.rotAccel);                                              // def + 0x128
        mem.F32(phys + VP.yawAccel) = rotAccel;
        mem.F32(phys + VP.yawDecel) = rotAccel * 0.65f;
        mem.F32(veh + VH.manualSpeed) = z.F32(def + VD.maxSpeed);                               // def + 0x114
        mem.F32(veh + VH.manualAccel) = z.F32(def + VD.accel);                                  // def + 0x11c
        mem.F32(veh + VH.manualDecel) = z.F32(def + VD.accel);
    }

    // ===== t6mp 00862ac0: VEH_InitPhysics(ent in edi, defIndex in eax) (server 00604a10) =====
    void VEH_InitPhysics(uint ent, int defIndex)
    {
        XMemory z = Database.Memory;
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDef(defIndex);
        uint phys = veh + VH.phys;
        for (uint i = 0; i < 3; ++i)
        {
            float o = mem.F32(ent + GE.r_currentOrigin + i * 4), a = mem.F32(ent + GE.r_currentAngles + i * 4);
            mem.F32(phys + VP.origin + i * 4) = o;
            mem.F32(phys + VP.prevOrigin + i * 4) = o;
            mem.F32(phys + VP.angles + i * 4) = a;
            mem.F32(phys + VP.prevAngles + i * 4) = a;
            mem.F32(phys + VP.mins + i * 4) = 0.0f;
            mem.F32(phys + VP.maxs + i * 4) = 0.0f;
            mem.F32(phys + VP.vel + i * 4) = 0.0f;
            mem.F32(phys + VP.bodyVel + i * 4) = 0.0f;
            mem.F32(phys + VP.rotVel + i * 4) = 0.0f;
            mem.F32(phys + VP.worldTilt + i * 4) = 0.0f;
            mem.F32(phys + VP.worldTiltVel + i * 4) = 0.0f;
        }
        for (uint i = 0; i < 6; ++i)
        {
            mem.F32(phys + VP.wheelZVel + i * 4) = 0.0f;
            mem.F32(phys + VP.wheelZPos + i * 4) = 0.0f;
            mem.I32(phys + VP.wheelSurfType + i * 4) = 0;
        }
        if ((mem.I32(ent + GE.spawnflags) & 2) != 0)
            return;                                                                             // 00862c95
        uint model = z.U32(def + VD.model);
        int type = z.I16(def + VD.type);
        float radius = z.F32(def + VD.radius);
        uint wheels = veh + VH.boneIndex + VT.wheel;
        if (z.I32(def + VD.isNitrous) != 0 && model != 0)
            VehPhysBoundsFromModel(phys, model);                                                // 00862cb7 00463aa0
        else if (z.I32(def + VD.useCollmap) != 0)
        {
            mem.I32(veh + VH.flags) |= 0x200;
            VehPhysBoundsFromModel(phys, model);                                                // 00862cdf (the def's model, NULL or not)
        }
        else if (radius > 0.0f)
        {
            // 00862cf9 0050ec30: a cylinder flatter than it is wide (2 * radius > maxHeight - minHeight).
            float minHeight = z.F32(def + VD.minHeight), maxHeight = z.F32(def + VD.maxHeight);
            if (radius * 2.0f > maxHeight - minHeight)
                mem.I32(veh + VH.flags) |= 0x400;
            mem.F32(phys + VP.mins) = -radius;
            mem.F32(phys + VP.mins + 4) = -radius;
            mem.F32(phys + VP.mins + 8) = minHeight;
            mem.F32(phys + VP.maxs) = radius;
            mem.F32(phys + VP.maxs + 4) = radius;
            mem.F32(phys + VP.maxs + 8) = maxHeight;
        }
        else if (type is VEH_TYPE_WHEELS_4 or VEH_TYPE_TANK)
        {
            // 00862eb0: the farthest wheel bone (4, or 6 for a tank) in the model's xy plane, plus 1: a box of that radius,
            // twice as high, standing on the origin. The wheel indices are not tested (retail reads bone -1's slot).
            int count = type != 0 ? 6 : 4;
            float maxSq = 0.0f;
            for (uint i = 0; i < count; ++i)
            {
                int bone = mem.I32(wheels + i * 4);
                if (bone < 0)
                    throw Trap(0x00862edf, $"VEH_InitPhysics: wheel {i} of a wheeled vehicle has no bone (retail reads the matrix before the skeleton)");
                Vector3 t = G_DObjGetLocalBoneIndexMatrix(ent, bone).Translation;               // 00862edf 0068dc10
                float sq = t.X * t.X + t.Y * t.Y;
                if (sq > maxSq)
                    maxSq = sq;
            }
            float r = MathF.Sqrt(maxSq) + 1.0f;
            mem.F32(phys + VP.mins) = -r;
            mem.F32(phys + VP.mins + 4) = -r;
            mem.F32(phys + VP.mins + 8) = 0.0f;
            mem.F32(phys + VP.maxs) = r;
            mem.F32(phys + VP.maxs + 4) = r;
            mem.F32(phys + VP.maxs + 8) = r * 2.0f;
        }
        else if (type == VEH_TYPE_HELICOPTER)                                                        // 00862d74 006d7b70
        {
            // 00862d85: over the wheel bones the model has: the largest xy distance squared (at least 10), the lowest z
            // (at most 0) and the highest (at least 5). The box is that radius + 1, scaled by the def, and as high as the
            // bones span, grown evenly to the radius when flatter.
            float maxSq = 10.0f, zmin = 0.0f, zmax = 5.0f;
            for (uint i = 0; i < 6; ++i)
            {
                int bone = mem.I32(wheels + i * 4);
                if (bone < 0)
                    continue;
                Vector3 t = G_DObjGetLocalBoneIndexMatrix(ent, bone).Translation;
                float sq = t.X * t.X + t.Y * t.Y;
                if (zmin > t.Z)
                    zmin = t.Z;
                if (t.Z > zmax)
                    zmax = t.Z;
                if (sq > maxSq)
                    maxSq = sq;
            }
            if (maxSq > 0.0f)
            {
                float r = (MathF.Sqrt(maxSq) + 1.0f) * z.F32(def + VD.heliCollisionScalar);     // def + 0x140
                float height = zmax - zmin;
                if (r > height)
                {
                    float grow = (r - height) * 0.5f;
                    zmax = grow + zmax;
                    zmin -= grow;
                }
                mem.F32(phys + VP.mins) = -r;
                mem.F32(phys + VP.mins + 4) = -r;
                mem.F32(phys + VP.mins + 8) = zmin;
                mem.F32(phys + VP.maxs) = r;
                mem.F32(phys + VP.maxs + 4) = r;
                mem.F32(phys + VP.maxs + 8) = zmax;
            }
        }
        // 00862f5a: the world height of each wheel bone the model has.
        for (uint i = 0; i < 6; ++i)
        {
            int bone = mem.I32(wheels + i * 4);
            if (bone < 0)
                continue;
            G_DObjGetWorldBoneIndexPos(ent, bone, out Vector3 pos);                             // 00862f7d 00693470
            mem.F32(phys + VP.wheelZPos + i * 4) = pos.Z;
        }
        // 00862f9c: the turret's barrel offset: the distance from the barrel bone to the first flash bone.
        int flash = mem.I32(veh + VH.boneIndex + VT.flash), barrel = mem.I32(veh + VH.boneIndex + VT.barrel);
        if (flash >= 0 && barrel >= 0)
        {
            G_DObjGetWorldBoneIndexPos(ent, flash, out Vector3 flashPos);
            G_DObjGetWorldBoneIndexPos(ent, barrel, out Vector3 barrelPos);
            float dx = flashPos.X - barrelPos.X, dy = flashPos.Y - barrelPos.Y, dz = flashPos.Z - barrelPos.Z;
            mem.F32(veh + VH.turret + VTU.barrelOffset) = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        // 00863014: a ground vehicle (not type 6 / 3) without an avoidance agent gets one: the larger of its box's x and y
        // half extents (three quarters of it without a sentient), time horizon 2, the def's top speed.
        if (!G_IsVehicleAircraft(def) && mem.U8(ent + (uint)GL.gentity_t.avoidHandle) == T6Avoidance.Invalid)
        {
            float ax = MathF.Abs(mem.F32(phys + VP.maxs)), bx = MathF.Abs(mem.F32(phys + VP.mins));
            float x = ax - bx >= 0.0f ? ax : bx;
            float by = MathF.Abs(mem.F32(phys + VP.mins + 4)), ay = MathF.Abs(mem.F32(phys + VP.maxs + 4));
            float y = ay - by >= 0.0f ? ay : by;
            float r = x - y >= 0.0f ? x : y;
            if (r > 0.0f)
            {
                if (mem.U32(ent + (uint)GL.gentity_t.sentient) == 0)
                    r *= 0.75f;
                var origin = new Vector3(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
                mem.U8(ent + (uint)GL.gentity_t.avoidHandle) =
                    AvoidAllocate(mem.I32(ent + GE.s_number), origin, r, z.F32(def + VD.maxSpeed), false);   // 00863100 00485480
            }
        }
        if (z.I32(def + VD.isNitrous) != 0)
            NitrousAddVehicle(ent, defIndex);
    }

    void VehPhysBoundsFromModel(uint phys, uint model)
    {
        if (model == 0)
            throw Trap(0x00463aa0, "VEH_InitPhysics: a collmap vehicle whose def has no model (retail reads a NULL XModel)");
        T6XModelShape shape = XModelShape(model);
        WriteVector(phys + VP.mins, shape.Mins);
        WriteVector(phys + VP.maxs, shape.Maxs);
    }

    // ===== t6mp 0085db70: VEH_DObjHasRequiredTags(ent, defIndex in eax) (server 006044c0) =====
    // A wheeled vehicle (type 0: four wheels, type 2: six) must have every wheel tag. The seat tags are then looked up
    // for the types 0, 2, 4 and 1 (the lookups only warm the bone cache in retail: they decide nothing).
    bool VEH_DObjHasRequiredTags(uint ent, int defIndex)
    {
        int type = VehDefType(VehDef(defIndex));
        if (type is VEH_TYPE_WHEELS_4 or VEH_TYPE_TANK)
        {
            int count = type != 0 ? 6 : 4;
            for (int i = 0; i < count; ++i)
            {
                if (SV_DObjGetBoneIndex(ent, scr_const[s_vehWheelTags[i]]) < 0)
                    return false;
            }
        }
        return true;
    }

    // ===== t6mp 005129d0: G_UpdateVehicleTags(ent) (server 006146f0) =====
    internal void G_UpdateVehicleTags(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint tags = veh + VH.boneIndex;
        mem.I32(tags + VT.player) = SV_DObjGetBoneIndex(ent, scr_const["tag_player"]);
        mem.I32(tags + VT.popout) = SV_DObjGetBoneIndex(ent, scr_const["tag_popout"]);
        mem.I32(tags + VT.body) = SV_DObjGetBoneIndex(ent, scr_const["tag_body"]);
        mem.I32(tags + VT.turret) = SV_DObjGetBoneIndex(ent, scr_const["tag_turret"]);
        mem.I32(tags + VT.barrel) = SV_DObjGetBoneIndex(ent, scr_const["tag_barrel"]);
        int turretBase = SV_DObjGetBoneIndex(ent, scr_const["tag_turret_base"]);
        mem.I32(tags + VT.turret_base) = turretBase;
        if (turretBase == -1 && mem.I32(tags + VT.turret) != -1)
            mem.I32(tags + VT.turret_base) = G_DObjGetParentBoneIndex(ent, mem.I32(tags + VT.turret));   // 00512a70 00664420
        for (uint i = 0; i < 4; ++i)
            mem.I32(tags + VT.flash + i * 4) = SV_DObjGetBoneIndex(ent, scr_const[s_vehFlashTags[i]]);
        XMemory z = Database.Memory;
        for (uint i = 0; i < 4; ++i)
        {
            uint gunner = tags + VT.gunnerTags + i * GL.VehicleGunnerTags.Size;
            int barrel = SV_DObjGetBoneIndex(ent, scr_const[s_vehGunnerBarrelTags[i]]);
            mem.I32(gunner + GL.VehicleGunnerTags.barrel) = barrel;
            mem.I32(gunner + GL.VehicleGunnerTags.turret) = SV_DObjGetBoneIndex(ent, scr_const[s_vehGunnerTurretTags[i]]);
            mem.I32(gunner + GL.VehicleGunnerTags.flash) = SV_DObjGetBoneIndex(ent, scr_const[s_vehGunnerFlashTags[i]]);
            mem.I32(gunner + GL.VehicleGunnerTags.flash2) = SV_DObjGetBoneIndex(ent, scr_const[s_vehGunnerFlash2Tags[i]]);
            if (barrel == 0xfe || barrel <= 0)
                continue;                                                                       // 00512b11..00512b1e
            // 00512b24: the gunner's rest angles are those of its barrel bone in the base pose (DObjGetBasePoseMatrix
            // 00592400, QuatToAxis 0058d740, AxisToAngles 005f4590): written into the def (gunnerRestAngles, +0x1b8) and,
            // while the gunner's yaw short is still 0, into the entity state as ANGLE2SHORT of the pitch and the yaw.
            T6ServerDObj dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number))!;
            T6DObjAnimMat mat = DObjGetBasePoseMatrix(dobj, (byte)barrel);
            Span<float> axis = stackalloc float[9], angles = stackalloc float[3];
            T6ServerDObjMath.QuatToAxis(mat.Rotation, axis);
            GscBuiltinsCommon.AxisToAngles(axis, angles);
            uint def = VehDefOf(veh);
            ZoneWF32(def + VD.gunnerRestAngles + i * 8 + 4, angles[1]);
            ZoneWF32(def + VD.gunnerRestAngles + i * 8, angles[0]);
            uint gunnerAngles = ent + VehLerp + 8 + i * 4;                                      // pitch at +0, yaw at +2 ([ent + 0x5e + i * 4])
            if (mem.U16(gunnerAngles + 2) == 0)
            {
                mem.U16(gunnerAngles + 2) = (ushort)VehAngleToShort(angles[1]);
                mem.U16(gunnerAngles) = (ushort)VehAngleToShort(angles[0]);
            }
        }
        for (uint i = 0; i < 6; ++i)
            mem.I32(tags + VT.wheel + i * 4) = SV_DObjGetBoneIndex(ent, scr_const[s_vehWheelTags[i]]);
        for (uint i = 0; i < VehicleSeatCount; ++i)
            mem.I32(tags + VT.seats + i * 4) = SV_DObjGetBoneIndex(ent, scr_const[s_vehSeatTags[i]]);
        for (uint i = 0; i < 5; ++i)
        {
            // 00512d20: an entry point is its tag, else its alternative tag (the driver's and the gunners' doors).
            int bone = SV_DObjGetBoneIndex(ent, scr_const[s_vehEntryTags[i]]);
            mem.I32(tags + VT.entryPoints + i * 4) = bone;
            if (bone < 0)
                mem.I32(tags + VT.entryPoints + i * 4) = SV_DObjGetBoneIndex(ent, scr_const[s_vehEntryAltTags[i]]);
        }
        if ((mem.I32(ent + GE.r_contents) & 0x200000) != 0 || (mem.I32(ent + GE.spawnflags) & 1) != 0)
            G_MakeVehicleUsable(ent, true);                                                           // 00512d77 006b50c0
    }

    /// <summary>floor(angle * (65536 / 360) + 0.5) as an int (t6mp 00512bab..00512c22: the SSE2 floor of the double, cvttsd2si).</summary>
    static int VehAngleToShort(float angle) => (int)Math.Floor((double)(angle * AngleToShortScale + 0.5f));

    /// <summary>The image's ANGLE2SHORT factor (t6mp 00c0ffdc: 0x433609f5 = 182.03889).</summary>
    static readonly float AngleToShortScale = BitConverter.UInt32BitsToSingle(0x433609f5);

    /// <summary>Stores into a zone struct (a VehicleDef is live registry data: retail writes it in place).</summary>
    void ZoneW16(uint address, ushort value) => System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(Database.Memory.Span(address, 2), value);
    void ZoneWF32(uint address, float value) => System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(Database.Memory.Span(address, 4), value);

    // ===== t6mp 006f81e0: the vehicle's attachment table in the entity state (G_DObjUpdate 004bd6bc) =====
    // Only for eType 0xe / 0xf. The first two attachment slots: the model index word at +0x96 and the tag's index byte at
    // +0x9a (G_TagIndex inlined: configstrings 0xa41.., 0 for no / an empty name).
    void G_UpdateVehicleAttachedModels(uint ent)
    {
        if (mem.U16(ent + GE.s_eType) is not (ET_VEHICLE or ET_VEHICLE_CORPSE))
            return;
        for (int i = 0; i < 2; ++i)
        {
            ushort attached = mem.U16(ent + (uint)(GL.gentity_t.attachModelNames + i * 2));
            mem.U16(ent + 0x96 + (uint)(i * 2)) = attached;
            mem.U8(ent + 0x9a + (uint)i) = 0;
            if (attached == 0)
                continue;
            ushort tag = mem.U16(ent + (uint)(GL.gentity_t.attachTagNames + i * 2));
            string name = tag == 0 ? "" : S(sl.SL_ConvertToString(tag));
            mem.U8(ent + 0x9a + (uint)i) = (byte)G_TagIndex(name);
        }
    }

    // ===== t6mp 004bd71c..004bd7b6: the def's attachment models of a vehicle's DObj (G_DObjUpdate) =====
    // The def is the one the entity state names (006d08a0: bg_vehicleDefs[byte [ent + 0x92]]). A destroyed vehicle
    // (s.lerp.eFlags2 0x2000000) takes deathAttachmentModels / Tags (+0x304 / +0x314), else attachmentModels / Tags
    // (+0x2ec / +0x2fc): up to four, stopping at the first empty slot or at 0x20 models in all; collision on.
    void G_AddVehicleDObjModels(uint ent, List<uint> models, List<ushort> boneNames, List<bool> ignoreCollision)
    {
        XMemory z = Database.Memory;
        uint def = VehDef(mem.U8(ent + VehUn2 + 2));
        bool dead = (mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x2000000) != 0;
        uint modelTable = def + (uint)(dead ? VD.deathAttachmentModels : VD.attachmentModels);
        uint tagTable = def + (uint)(dead ? VD.deathAttachmentTags : VD.attachmentTags);
        for (uint i = 0; i < 4; ++i)
        {
            uint model = z.U32(modelTable + i * 4);
            if (model == 0 || models.Count >= 0x20)
                break;
            ushort tag = z.U16(tagTable + i * 2);
            models.Add(model);
            boneNames.Add(tag == 0 ? (ushort)0 : HitPartString(Database.ScriptString(tag)));
            ignoreCollision.Add(false);
        }
    }

    // ===== t6mp 004c90f0 / 004b5af0: VEH_ValidatePosition(ent, origin) (server 006040f0) =====
    // The height within 65536 of the map centre's (svs.mapCenter.z, 0292a4f8; both bounds truncated). Outside: the
    // vehicle stays where its entity is, at rest, and the caller does not move it.
    bool VEH_ValidatePosition(uint ent, ReadOnlySpan<float> origin)
    {
        float center = mapCenterBounds[2];
        int zi = (int)origin[2];
        if (zi <= (int)(center + 65536.0f) && zi >= (int)(center - 65536.0f))
            return true;
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            NitrousPausePhysics(ent, true);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(veh + VH.phys + VP.origin + i * 4) = mem.F32(ent + GE.r_currentOrigin + i * 4);
            mem.F32(veh + VH.phys + VP.vel + i * 4) = 0.0f;
        }
        return false;
    }

    // ===== t6mp 005536c0: VEH_SetPosition(ent, origin, vel, angles) (server 006041e0) =====
    // An entity already there (r.currentOrigin, s.lerp.pos.trBase, r.currentAngles and s.lerp.apos.trBase all equal) only
    // takes a changed velocity (s.lerp.pos.trDelta). Else the origin and angles are set (G_SetOrigin 006c4420, G_SetAngle
    // 00429a30), both trajectories become linear (trType 1) with the velocity as the position's delta, and the entity is
    // relinked. t6mp prints nothing for a vehicle out of the world (the dedicated server warns).
    internal void VEH_SetPosition(uint ent, ReadOnlySpan<float> origin, ReadOnlySpan<float> vel, ReadOnlySpan<float> angles)
    {
        float ox = origin[0], oy = origin[1], oz = origin[2];
        float vx = vel[0], vy = vel[1], vz = vel[2];
        uint pos = ent + GE.s_pos, apos = ent + GE.s_apos;
        float dx = mem.F32(pos + (uint)GL.trajectory_t.trDelta), dy = mem.F32(pos + (uint)GL.trajectory_t.trDelta + 4),
            dz = mem.F32(pos + (uint)GL.trajectory_t.trDelta + 8);
        if (!VEH_ValidatePosition(ent, origin))
            return;
        uint cur = ent + GE.r_currentOrigin, curAngles = ent + GE.r_currentAngles;
        uint trBase = pos + (uint)GL.trajectory_t.trBase, aBase = apos + (uint)GL.trajectory_t.trBase;
        if (mem.F32(cur) == ox && mem.F32(cur + 4) == oy && mem.F32(cur + 8) == oz
            && mem.F32(trBase) == ox && mem.F32(trBase + 4) == oy && mem.F32(trBase + 8) == oz
            && mem.F32(curAngles) == angles[0] && mem.F32(curAngles + 4) == angles[1] && mem.F32(curAngles + 8) == angles[2]
            && mem.F32(aBase) == angles[0] && mem.F32(aBase + 4) == angles[1] && mem.F32(aBase + 8) == angles[2])
        {
            if (dx == vx && dy == vy && dz == vz)
                return;                                                                         // 0055382c
            mem.F32(pos + (uint)GL.trajectory_t.trDelta) = vx;
            mem.F32(pos + (uint)GL.trajectory_t.trDelta + 4) = vy;
            mem.F32(pos + (uint)GL.trajectory_t.trDelta + 8) = vz;
            return;
        }
        // 00553855: G_SetOrigin / G_SetAngle (the trajectory made stationary at the value, the current value stored).
        VehSetStationary(pos, ox, oy, oz);
        mem.F32(cur) = ox;
        mem.F32(cur + 4) = oy;
        mem.F32(cur + 8) = oz;
        float a0 = angles[0], a1 = angles[1], a2 = angles[2];
        VehSetStationary(apos, a0, a1, a2);
        mem.F32(curAngles) = a0;
        mem.F32(curAngles + 4) = a1;
        mem.F32(curAngles + 8) = a2;
        mem.U8(pos + (uint)GL.trajectory_t.trType) = 1;
        mem.U8(apos + (uint)GL.trajectory_t.trType) = 1;
        mem.F32(pos + (uint)GL.trajectory_t.trDelta) = vx;
        mem.F32(pos + (uint)GL.trajectory_t.trDelta + 4) = vy;
        mem.F32(pos + (uint)GL.trajectory_t.trDelta + 8) = vz;
        SV_LinkEntity(ent);                                                                     // 00553891 004090a0
    }

    void VehSetStationary(uint tr, float x, float y, float z)
    {
        mem.F32(tr + (uint)GL.trajectory_t.trBase) = x;
        mem.F32(tr + (uint)GL.trajectory_t.trBase + 4) = y;
        mem.F32(tr + (uint)GL.trajectory_t.trBase + 8) = z;
        mem.U8(tr + (uint)GL.trajectory_t.trType) = 0;
        mem.I32(tr + (uint)GL.trajectory_t.trTime) = 0;
        mem.I32(tr + (uint)GL.trajectory_t.trDuration) = 0;
        mem.F32(tr + (uint)GL.trajectory_t.trDelta) = 0.0f;
        mem.F32(tr + (uint)GL.trajectory_t.trDelta + 4) = 0.0f;
        mem.F32(tr + (uint)GL.trajectory_t.trDelta + 8) = 0.0f;
    }

    /// <summary>VEH_SetPosition(ent, phys.origin, phys.vel, phys.angles): the call every think and init function makes
    /// (e.g. t6mp 004520f8, 004c77ef, 0083cab6).</summary>
    void VEH_SetPositionFromPhys(uint ent)
    {
        uint phys = mem.U32(ent + (uint)GL.gentity_t.vehicle) + VH.phys;
        Span<float> origin = [mem.F32(phys + VP.origin), mem.F32(phys + VP.origin + 4), mem.F32(phys + VP.origin + 8)];
        Span<float> vel = [mem.F32(phys + VP.vel), mem.F32(phys + VP.vel + 4), mem.F32(phys + VP.vel + 8)];
        Span<float> angles = [mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)];
        VEH_SetPosition(ent, origin, vel, angles);
    }

    // ===== t6mp 0062b400: VP_ClearNode(node) (server 00618ca0): the node's five strings are released =====
    void VP_ClearNode(uint node)
    {
        sl.Scr_SetString(ref mem.U16(node + VN.name), 0);
        sl.Scr_SetString(ref mem.U16(node + VN.target), 0);
        sl.Scr_SetString(ref mem.U16(node + VN.target2), 0);
        sl.Scr_SetString(ref mem.U16(node + VN.script_linkname), 0);
        sl.Scr_SetString(ref mem.U16(node + VN.script_noteworthy), 0);
    }

    // ===== t6mp 004582d0: G_FreeVehicle(ent) (server 00614060; G_FreeEntity 0069a733) =====
    internal void G_FreeVehicle(uint ent)
    {
        mem.I32(ent + GE.health) = 0;
        for (uint i = 0; i < VehicleSeatCount; ++i)
        {
            int occupant = mem.I32(mem.U32(ent + (uint)GL.gentity_t.vehicle) + VH.seats + i * 4);
            if (occupant is VehicleSeatFree or VehicleSeatScript)
                continue;
            uint player = T6GameMemory.Ent(occupant);
            if (mem.U32(player + GE.client) != 0)
                VEH_UnlinkPlayer(player, false, "Scr_Vehicle_Die B");                           // 0045831c 00563d20
        }
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            NitrousRemoveVehicle(ent);
        sl.Scr_SetString(ref mem.U16(veh + VH.lookAtText0), 0);
        sl.Scr_SetString(ref mem.U16(veh + VH.lookAtText1), 0);
        EntHandle_SetEnt(veh + VH.lookAtEnt, 0);                                                // 0045839e 004b6280
        mem.U8(ent + GE.handler) = VehicleFreedHandler;
        mem.I32(ent + GE.nextthink) = 0;
        mem.U8(ent + GE.takedamage) = 0;                                                        // 004583b6: word [ent + 0x16f] = 0
        mem.U8(ent + (uint)GL.gentity_t.active) = 0;
        mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType) = 0;
        mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType) = 0;
        if (mem.I32(veh + VH.moveState) == 3)
            throw Trap(0x006150d0, "G_FreeVehicle: a plane on a curve (the curve manager's release is the plane motion's)");
        VP_ClearNode(veh + VH.pathPos + VPP.switchNode);                                        // 00458424 0062b400
        VP_ClearNode(veh + VH.pathPos + VPP.switchNode + VN.Size);
        if (mem.U32(veh + VH.pathPos + VPP.customPath) != 0)
            throw Trap(0x006e4020, "G_FreeVehicle: releasing a custom vehicle path is the vehicle path code's");
        if (mem.U32(veh + VH.pathPos + VPP.aiPath) != 0)
            throw Trap(0x005c44a0, "G_FreeVehicle: releasing an AI vehicle path is the vehicle path code's");
        uint sentient = mem.U32(ent + (uint)GL.gentity_t.sentient);
        if (sentient != 0)
            Sentient_Free(sentient);                                                            // 0045847a 005ff1a0
        mem.U32(ent + (uint)GL.gentity_t.sentient) = 0;
        vehicleGroundVisitors.Remove(veh);
        mem.I32(veh + VH.entNum) = VehicleSlotFree;
        mem.U32(veh + VH.sentient) = 0;
        mem.U32(ent + (uint)GL.gentity_t.vehicle) = 0;
    }

    // ===== t6mp 00423c90: G_SetupScrVehicles (server 00613af0; G_InitGame 006a2786) =====
    // Every vehicle of the level gets its contents (0x812080, 0xa12080 when usable: spawnflags bit 1) and, in t6mp, the
    // contents of its def's model.
    void G_SetupScrVehicles()
    {
        if (!vehicleStoreMapped_)
            return;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            int entNum = mem.I32(VehicleAt(i) + VH.entNum);
            if (entNum == VehicleSlotFree)
                continue;
            uint ent = GetScriptVehicleEntity(entNum);                                          // 00423cbf: VEH_GetVehicle inlined
            mem.I32(ent + GE.r_contents) = (mem.I32(ent + GE.spawnflags) & 1) != 0 ? 0xa12080 : 0x812080;
            VehAddModelContents(ent, VehDefOf(mem.U32(ent + (uint)GL.gentity_t.vehicle)));
        }
    }

    // ===== t6mp 004f5240: G_FreeScrVehicles (server 00613b40; G_ShutdownGame) =====
    // Every slot (004070e0): the strings of its two switch nodes released, its custom path freed (inUse = 0) and its AI
    // path disowned (owner = 0x3ff).
    void G_FreeScrVehicles()
    {
        vehicleGroundVisitors.Clear();
        vehicleGroundCollision = null;
        if (!vehicleStoreMapped_)
            return;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            uint vpp = VehicleAt(i) + VH.pathPos;
            VP_ClearNode(vpp + VPP.switchNode);
            VP_ClearNode(vpp + VPP.switchNode + VN.Size);
            uint customPath = mem.U32(vpp + VPP.customPath);
            if (customPath != 0)
                mem.U8(customPath + 0x200) = 0;
            uint aiPath = mem.U32(vpp + VPP.aiPath);
            if (aiPath != 0)
                mem.I32(aiPath + 0x408) = 0x3ff;
            mem.U32(vpp + VPP.aiPath) = 0;
            mem.U32(vpp + VPP.customPath) = 0;
        }
    }

    // ===== t6mp 005bf9a0: SP_script_vehicle(ent, spawnVar) (the "script_vehicle" spawn function; server 00617e00) =====
    // The "vehicletype" spawn var (no default: a missing key passes NULL on, which is ERR_DROP in VEH_GetDefFromName's
    // caller); the vehicle of a map loads (load = 1). Without spawn vars (a dynamic spawn) nothing happens.
    void SP_script_vehicle(uint ent)
    {
        if (!spawnVarsValid)
            return;                                                                             // 005bf9a4: a NULL spawnVar
        G_SpawnString("vehicletype", null, out string? vehicletype);
        G_SpawnVehicle(ent, vehicletype ?? "", 1);
    }

    // ===== t6mp 00848380: GScr_SpawnVehicle(model, targetname, vehicletype, origin, angles [, destructibledef]) (server 005ce700) =====
    void GScr_SpawnVehicle()
    {
        string model = ParamString(0);
        ushort targetname = (ushort)GscVm.Scr_GetConstString(inst, 1);
        ushort vehicletype = (ushort)GscVm.Scr_GetConstString(inst, 2);
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 3, origin);
        GscVm.Scr_GetVector(inst, 4, angles);
        if (!Vec3InMapRange(origin))                                                            // 008483ce 00623a60
            Scr_MapRangeError("vehicle", origin);                                               // 008483e4 004ef350
        uint ent = G_SpawnVehicleEntity();                                                      // 008483ec 00645db0
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["script_vehicle"]);
        G_SetModel(ent, model);                                                                 // 00848409 004a8b40
        if (mem.U16(ent + GE.model) == 0)
            GscVm.Scr_ParamError(inst, 0, $"SpawnVehicle: Vehicle model name {model} is not valid.");
        sl.Scr_SetString(ref mem.U16(ent + GE.targetname), targetname);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(ent + GE.r_currentOrigin + i * 4) = origin[(int)i];
            mem.F32(ent + GE.r_currentAngles + i * 4) = angles[(int)i];
        }
        if (GscVm.Scr_GetNumParam(inst) > 5)
            G_SetVehicleDestructibleDef(ent, S(sl.SL_ConvertToString((ushort)GscVm.Scr_GetConstString(inst, 5))));   // 008484b4 005c6810
        G_SpawnVehicle(ent, S(sl.SL_ConvertToString(vehicletype)), 0);                          // 008484c9 004b19d0
        Scr_AddEntity(ent);
        G_MakeVehicleUsable(ent, true);                                                               // 008484d9 006b50c0
    }

    // ===== t6mp 005c6810: the destructible def of a spawned vehicle (ent, name) =====
    // Its index among configstrings 0xaa2.. (0x40 slots here: the first empty slot takes the name, a case-insensitive
    // match stops the scan; with neither the index is 0x40), s.lerp.eFlags |= 0x20000 and s.un1 = the index.
    void G_SetVehicleDestructibleDef(uint ent, string name)
    {
        int i = 0;
        for (; i < 0x40; ++i)
        {
            string existing = SV_GetConfigstring(0xaa2 + i);
            if (existing.Length == 0)
            {
                SV_SetConfigstring(0xaa2 + i, name);
                break;
            }
            if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
                break;
        }
        mem.I32(ent + GE.s_eFlags) |= 0x20000;
        mem.U8(ent + (uint)(GL.gentity_t.s + GL.entityState_s.un1)) = (byte)i;
    }

    // ===== t6mp 0062dbd0: CMD_VEH_FreeVehicle (the freevehicle method; server 00622270) =====
    // A vehicle a player uses (s.un2 bit 1) is the script error; G_FreeVehicle; the entity becomes a corpse
    // (eType 0xf, classname script_vehicle_corpse, flags |= 0x40000) and notifies "death".
    void CMD_VEH_FreeVehicle(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        if ((mem.U8(ent + VehUn2) & 1) != 0)
            GscVm.Scr_Error(inst, "Can't free vehicle that a player is using", false);
        G_FreeVehicle(ent);
        mem.I16(ent + GE.s_eType) = ET_VEHICLE_CORPSE;
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["script_vehicle_corpse"]);
        mem.I32(ent + GE.flags) |= 0x40000;
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);
    }

    /// <summary>Test seams (GVehicleSpawnTests.cs): the weapon registry of a level and a tag's DObj bone index.</summary>
    internal void TestVehSetupWeapons() => G_SetupWeaponDef();
    /// <summary>One server frame for the entity: level.time advances 50 ms and G_RunThink (00647470) runs its think when due.</summary>
    internal void TestVehRunThink(uint ent)
    {
        level_time += 50;
        G_RunThink(ent);
    }
    internal int TestVehBoneIndex(uint ent, string tag) => SV_DObjGetBoneIndex(ent, scr_const[tag]);

    void RegisterVehicleEntityBuiltins()
    {
        Fn(0x00848380, g => g.GScr_SpawnVehicle());
        Fn(0x008487e0, g => g.GScr_SpawnHelicopter());                                          // GHelicopter.cs
        Method(0x0062dbd0, (g, e) => g.CMD_VEH_FreeVehicle(e));
        Method(0x0083c7f0, (g, e) => g.CMD_Heli_FreeHelicopter(e));                             // GHelicopter.cs
    }
}
