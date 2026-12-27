using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// SRV-PHYS: a server entity under rigid-body physics (pos.trType 0xa, set by physicslaunch, GPhysLaunch.cs). t6mp addresses,
// t6zm twins in brackets (instruction-identical once 6+ hex digit addresses are masked).
//
//   G_MoverTeam, the 0xa arm             004925cd [00403400]  GlassSv_PredictTouch, G_CalcEntityPhysicsPositions, SV_LinkEntity
//   G_CalcEntityPhysicsPositions         004be6c0 [005b1b30]  create the body on first use; pose back; asleep -> "stationary"
//   G_CreatePhysicsObject (ent in ESI)   00838570 [00836ce0]  preset + gjk geoms + Phys_ObjCreateAxis -> gentity.physObjId
//   G_UpdatePhysicsPose (ent in EAX)     00837d40 [008364b0]  Phys_ObjGetPosition -> currentOrigin, trBase, currentAngles
//
// gentity_t.physObjId (+0x308): 0 none yet, -1 creation failed, else the physics system's PhysObjUserData pointer.
//
// The physics system is retail's in-house "pcf" rigid-body library in the process's one world (T6PhysWorld: GPhysWorld.cs,
// shapes GPhysGeom.cs, bodies / queries GPhysBody.cs, stepping GPhysStep.cs). In a listen server the one physics world is
// shared with the cgame and stepped by the cgame's PhysicsSystem_Update (00652260, cg.physicsTime: T6ListenServer); only a
// dedicated server steps it from its own frame (0088cf7c, under the "dedicated" dvar). Bodies fly free: the collision
// callback (broad / narrow phase, contacts) is PORT-OMITTED until PHYS-BROAD .. PHYS-SOLVE-b (Docs/Status/P-12.md).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>physObjId of an entity whose body could not be created (G_CreatePhysicsObject 00838698 / 008387b9).</summary>
    const int PhysObjFailed = -1;
    /// <summary>The 2000 ms (t6mp 00d4db28) a physics missile (eType 4) keeps its body after launch.</summary>
    const int PhysMissileBodyLifetime = 2000;

    // ===== t6mp 004925c0, the trType 0xa arm (004925c8..004925e2) [t6zm 00403400] =====
    void G_MoverTeamPhysics(uint ent)
    {
        GlassSv_PredictTouch(ent);                                                              // 004925cd 004a8520 (GActorDoMove.cs)
        G_CalcEntityPhysicsPositions(ent);                                                      // 004925d3 004be6c0
        SV_LinkEntity(ent);                                                                     // 004925d9 004090a0
    }

    // ===== t6mp 004be6c0: G_CalcEntityPhysicsPositions(ent) [t6zm 005b1b30] =====
    // No body yet: create it (a body that exists clears its applied-launch count, PhysObjUserData +0xd8, and pos.trDuration).
    // Creation failed (-1): both trajectory types 0 and "stationary". Otherwise the pose comes back from the body
    // (G_UpdatePhysicsPose) and, but for a missile (eType 4), apos.trBase = currentAngles. A missile's body is destroyed
    // 2000 ms after its launch time (s.lerp.u.missile.launchTime, +0x54), taking its owner's groundEntityNum; any other
    // body is destroyed once asleep (groundEntityNum 0x3fe); either way the types go 0, trBase / apos.trBase take the
    // current pose and "stationary" is notified (an asleep missile, or one inside its 2000 ms, notifies without the rest).
    // Last, pos.trBase is truncated to whole units (cvttss2si / cvtsi2ss, every path but the failed one).
    void G_CalcEntityPhysicsPositions(uint ent)
    {
        uint physObjId = ent + (uint)GL.gentity_t.physObjId;
        if (mem.I32(physObjId) == 0)                                                            // 004be6c8
        {
            G_CreatePhysicsObject(ent);                                                         // 004be6d0 00838570
            int id = mem.I32(physObjId);
            if (id != PhysObjFailed)                                                            // 004be6db
            {
                PhysObj_SetAppliedLaunch(id, 0);                                                // 004be6e2 (PhysObjUserData +0xd8)
                mem.I32(ent + EntityPos + TrajectoryDuration) = 0;                              // 004be6e9
            }
        }
        if (mem.I32(physObjId) == PhysObjFailed)                                                // 004be6ec
        {
            mem.U8(ent + EntityPos) = TrStationary;                                             // 004be6f5
            mem.U8(ent + EntityApos) = TrStationary;                                            // 004be6f8
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 0);   // 004be705 00415b40
            return;
        }
        G_UpdatePhysicsPose(ent);                                                               // 004be712 00837d40
        if (mem.U16(ent + GE.s_eType) != 4)                                                     // 004be717
            CopyVec(ent + EntityApos + TrajectoryBase, ent + GE.r_currentAngles);               // 004be721..004be739 (x87 copies)
        bool stopped;
        ushort groundEntityNum = 0;
        if (mem.U16(ent + GE.s_eType) == 4 && mem.I32(physObjId) != 0)                          // 004be73c / 004be746
        {
            if (level_time - mem.I32(ent + GE.s_lerp + GL.LerpEntityState.u) <= PhysMissileBodyLifetime)   // 004be74e..004be75c
                stopped = false;
            else
            {
                Phys_ObjDestroy(mem.I32(physObjId));                                            // 004be762..004be77d (critical section 4)
                mem.I32(physObjId) = 0;
                mem.U8(ent + EntityPos) = TrStationary;                                         // 004be792
                mem.U8(ent + EntityApos) = TrStationary;                                        // 004be795
                // 004be782..004be798: g_entities[r.ownerNum.number - 1].s.groundEntityNum (word at 021ef57e + number * 0x31c).
                int owner = mem.U16(ent + GE.r_ownerNum);
                if (owner == 0)
                    throw Trap(0x004be798, "G_CalcEntityPhysicsPositions: a physics missile without an owner reads below g_entities");
                groundEntityNum = mem.U16(T6GameMemory.Ent(owner - 1) + GE.s_groundEntityNum);
                stopped = true;
            }
            if (stopped)
                StopPhysicsPose(ent, groundEntityNum);                                          // 004be7f8..004be832
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 0);   // 004be835 00415b40
        }
        else
        {
            int id = mem.I32(physObjId);                                                        // 004be7a1
            if (id != 0 && Phys_ObjIsAsleep(id))                                                // 004be7a9 / 004be7b0 00513ff0
            {
                if (mem.U16(ent + GE.s_eType) != 4)                                             // 004be7c0
                {
                    Phys_ObjDestroy(id);                                                        // 004be7ca..004be7e5 (critical section 4)
                    mem.I32(physObjId) = 0;
                    mem.U8(ent + EntityPos) = TrStationary;                                     // 004be7ed
                    mem.U8(ent + EntityApos) = TrStationary;                                    // 004be7f0
                    StopPhysicsPose(ent, 0x3fe);                                                // 004be7f3..004be832
                }
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 0);   // 004be835 00415b40
            }
        }
        for (uint i = 0; i < 3; ++i)                                                            // 004be847..004be875
        {
            uint p = ent + EntityPos + TrajectoryBase + i * 4;
            mem.F32(p) = T6GrenadeMath.Cvttss2si(mem.F32(p));                                   // cvttss2si (truncation) / cvtsi2ss
        }
    }

    // 004be7f8..004be832: s.groundEntityNum, then pos.trBase = currentOrigin and apos.trBase = currentAngles (x87 copies).
    void StopPhysicsPose(uint ent, ushort groundEntityNum)
    {
        mem.U16(ent + GE.s_groundEntityNum) = groundEntityNum;
        CopyVec(ent + EntityPos + TrajectoryBase, ent + GE.r_currentOrigin);
        CopyVec(ent + EntityApos + TrajectoryBase, ent + GE.r_currentAngles);
    }

    // ===== t6mp 00838570: G_CreatePhysicsObject(ent in ESI) [t6zm 00836ce0] =====
    // Under critical section 4 (00838578 / 008387ca, no-ops here): the creation inputs (G_PhysicsObjectInputs; none: physObjId
    // -1, 00838698). Then, under critical section 3, create_gjk_geom (00401600) builds the body's geoms
    // (create_gjk_geom_collision_visitor, vtable 00c339c4; brush mask 0x280ec93, fallback to the bounding box) and
    // Phys_ObjCreateAxis (005cfbd0) creates the body from the quaternion (QuatToAxis 0058d740, then 008e9f40): sixth argument
    // 1, id and owner the entity number, PHYS_OWNER_ENTITY; 0 -> physObjId -1 (008387b9).
    void G_CreatePhysicsObject(uint ent)
    {
        PhysObjectInputs? inputs = G_PhysicsObjectInputs(ent);
        if (inputs == null)
        {
            mem.I32(ent + GL.gentity_t.physObjId) = PhysObjFailed;                              // 00838698
            return;
        }
        T6PhysWorld world = PhysWorld;
        T6PhysWorld.Sys_EnterCriticalSection(T6PhysWorld.CRITSECT_PHYSICS);                     // 00838749
        T6PhysGeomList list = G_CreatePhysicsObjectGeoms(ent, world);                           // 0083877d 00401600
        int number = mem.I32(ent + GE.s_number);                                                // 00838782
        uint id = world.Phys_ObjCreateAxis(inputs.Origin, inputs.Quat, inputs.Velocity, inputs.Preset, list, 1, number,
            number, T6PhysWorld.PhysOwnerEntity, Database.Memory);                              // 008387a5 005cfbd0
        mem.I32(ent + GL.gentity_t.physObjId) = id == 0 ? PhysObjFailed : (int)id;              // 008387ad / 008387b9
        T6PhysWorld.Sys_LeaveCriticalSection(T6PhysWorld.CRITSECT_PHYSICS);                     // 008387c3
        T6PhysWorld.Sys_LeaveCriticalSection(T6PhysWorld.CRITSECT_PHYSICS_UPDATE);              // 008387ca
    }

    /// <summary>What G_CreatePhysicsObject hands Phys_ObjCreateAxis (00838782..008387a5): the start position (pos.trBase), the
    /// linear velocity (a missile's pos.trDelta, else 0), the orientation quaternion (AnglesToQuat of apos.trBase) and the
    /// preset: the model's own zone PhysPreset (<paramref name="ZonePreset"/> its address) or the stack preset
    /// Phys_CalcPreset filled (ZonePreset 0).</summary>
    internal sealed record PhysObjectInputs(float[] Origin, float[] Velocity, float[] Quat, PhysPreset Preset, uint ZonePreset);

    // ===== t6mp 0083857d..00838743: G_CreatePhysicsObject's inputs [t6zm 00836ced..00836eb3] =====
    // origin = pos.trBase; velocity 0, or pos.trDelta for a missile (eType 4); quat = AnglesToQuat(apos.trBase) (00560430); a
    // zeroed stack PhysPreset (memset 0x54, 008385fa). A script_brushmodel (classname == scr_const script_brushmodel) sizes a
    // preset from its clip model: dims = maxs - mins (CM_ModelBounds 00677210 of s.index, sign-extended) and the surface type
    // ((CM_ModelSurfaceFlags 0056c540 >> 20) & 0x3f, sar) into Phys_CalcPreset (006e6990). Any other entity needs a server
    // DObj (none: null, physObjId -1); its first model's bounds (DObjPhysicsGetBounds 005ca4d0) give dims, and its first
    // model's PhysPreset (XModel +0xd8, DObjGetPhysPreset 006c4500) is used as is. Without one, DObjGetModel(dobj, 0)
    // (004e0190; no model: null) gives the surface type (collSurfs[0].surfFlags, or 0xd00000 without collSurfs) of a
    // Phys_CalcPreset preset.
    internal PhysObjectInputs? G_PhysicsObjectInputs(uint ent)
    {
        float[] velocity = new float[3], origin = new float[3], quat = new float[4];
        for (uint i = 0; i < 3; ++i)
            origin[i] = mem.F32(ent + EntityPos + TrajectoryBase + i * 4);                       // 00838592..008385b8 (movss)
        if (mem.U16(ent + GE.s_eType) == 4)                                                     // 008385a5
            for (uint i = 0; i < 3; ++i)
                velocity[i] = mem.F32(ent + EntityPos + TrajectoryDelta + i * 4);               // 008385c0..008385db
        T6PhysMath.AnglesToQuat(ReadVec(ent + EntityApos + TrajectoryBase), quat);              // 008385ec 00560430
        PhysPreset preset = default;                                                            // 008385fa memset(0x54)
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3], dims = stackalloc float[3];
        XMemory z = Database.Memory;
        if (mem.U16(ent + GE.classname) == scr_const["script_brushmodel"])                      // 00838609
        {
            uint handle = (uint)(int)mem.I16(ent + GL.entityState_s.index);                     // 00838612 movsx
            uint clipMap = LevelClipMapHeader();
            T6PhysPreset.CM_ModelBounds(z, clipMap, handle, mins, maxs, 0x00838628);             // 00838628 00677210
            for (int i = 0; i < 3; ++i)
                dims[i] = maxs[i] - mins[i];                                                    // 0083862d..0083865e
            int surfaceFlags = T6PhysPreset.CM_ModelSurfaceFlags(z, clipMap, handle);           // 00838664 0056c540
            T6PhysPreset.Phys_CalcPreset(ref preset, dims, (surfaceFlags >> 20) & 0x3f);        // 00838669..00838678 006e6990
            return new(origin, velocity, quat, preset, 0);
        }
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));                    // 00838688 00459e30
        if (dobj == null)
            return null;                                                                        // 00838694
        if (dobj.Models.Length == 0)
            throw Trap(0x005ca4d4, "G_CreatePhysicsObject: a server DObj without models reads models[0] (DObjPhysicsGetBounds / DObjGetPhysPreset)");
        DObjPhysicsGetBounds(dobj, out Vector3 lo, out Vector3 hi);                             // 008386be 005ca4d0
        dims[0] = hi.X - lo.X;                                                                  // 008386c3..008386f4
        dims[1] = hi.Y - lo.Y;
        dims[2] = hi.Z - lo.Z;
        uint model = dobj.Models[0];
        uint zonePreset = z.U32(model + (uint)L.XModel.physPreset);                             // 008386fa 006c4500
        if (zonePreset != 0)
            return new(origin, velocity, quat, PhysPreset.Read(z, zonePreset), zonePreset);     // 00838706
        // DObjGetModel(dobj, 0) (00838709 004e0190): models[0] of a DObj with a model (the port's DObj has one here).
        uint collSurfs = z.U32(model + (uint)L.XModel.collSurfs);                               // 00838716
        int surfFlags = collSurfs != 0 ? z.I32(collSurfs + (uint)L.XModelCollSurf_s.surfFlags) : 0xd00000;   // 00838720 / 00838725
        T6PhysPreset.Phys_CalcPreset(ref preset, dims, (surfFlags >> 20) & 0x3f);               // 0083872a..0083873b 006e6990
        return new(origin, velocity, quat, preset, 0);
    }

    // ===== t6mp 00837d40: G_UpdatePhysicsPose(ent in EAX) [t6zm 008364b0] =====
    // Under critical section 3, Phys_ObjGetPosition (00642e90) writes r.currentOrigin and a quaternion; pos.trBase =
    // currentOrigin (x87 copies); r.currentAngles = UnitQuatToAngles(quat) (006ade50).
    void G_UpdatePhysicsPose(uint ent) => G_UpdatePhysicsPose(PhysWorld, ent);

    internal void G_UpdatePhysicsPose(T6PhysWorld world, uint ent)
    {
        T6PhysWorld.Sys_EnterCriticalSection(T6PhysWorld.CRITSECT_PHYSICS);                     // 00837d49
        Span<float> origin = stackalloc float[3], quat = stackalloc float[4], angles = stackalloc float[3];
        world.Phys_ObjGetPosition((uint)mem.I32(ent + GL.gentity_t.physObjId), origin, quat);   // 00837d61 00642e90
        for (uint i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentOrigin + i * 4) = origin[(int)i];
        T6PhysWorld.Sys_LeaveCriticalSection(T6PhysWorld.CRITSECT_PHYSICS);                     // 00837d68
        for (uint i = 0; i < 3; ++i)                                                            // 00837d6d..00837d8a (x87 copies)
            mem.F32(ent + EntityPos + TrajectoryBase + i * 4) = T6PhysPreset.X87CopyFloat(mem.F32(ent + GE.r_currentOrigin + i * 4));
        T6PhysMath.UnitQuatToAngles(quat, angles);                                              // 00837d90 006ade50
        for (uint i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentAngles + i * 4) = angles[(int)i];
    }

    // ===== The physics-system boundary the entity code calls (GPhysBody.cs) =====

    // ===== t6mp 00513ff0: Phys_ObjIsAsleep(id) [t6zm 0063cd30] =====
    bool Phys_ObjIsAsleep(int id) => PhysWorld.Phys_ObjIsAsleep((uint)id);

    // ===== t6mp 00543820: Phys_ObjDestroy(id) [t6zm 0057b6b0] =====
    void Phys_ObjDestroy(int id) => PhysWorld.Phys_ObjDestroy((uint)id);

    // ===== t6mp 00685130: Phys_ObjGetVelocities(id, tvel, avel) [t6zm 00565190] =====
    void Phys_ObjGetVelocities(int id, Span<float> translational, Span<float> angular) =>
        PhysWorld.Phys_ObjGetVelocities((uint)id, translational, angular);

    // 004be6e2: the PhysObjUserData's applied-launch count (word +0xd8; the cgame twin 0043a220 compares it with
    // pos.trDuration before applying a launch impulse).
    void PhysObj_SetAppliedLaunch(int id, ushort count) => PhysWorld.PhysObj_SetAppliedLaunch((uint)id, count);

    // ===== t6mp 0069a73b..0069a768 of G_FreeEntity [t6zm 005b8c2b..005b8c58]: a live body is destroyed with its entity =====
    // 0065ee70 / 006e7bd0 take and release the physics locks (critical sections 4 then 3; no-ops on one thread).
    void G_FreeEntityPhysics(uint ent)
    {
        int id = mem.I32(ent + GL.gentity_t.physObjId);
        if (id == 0 || id == PhysObjFailed)
            return;                                                                             // 0069a743 / 0069a748
        T6PhysWorld.Sys_EnterCriticalSection(T6PhysWorld.CRITSECT_PHYSICS_UPDATE);              // 0069a74a 0065ee70
        T6PhysWorld.Sys_EnterCriticalSection(T6PhysWorld.CRITSECT_PHYSICS);
        Phys_ObjDestroy(id);                                                                    // 0069a756 00543820
        mem.I32(ent + GL.gentity_t.physObjId) = 0;                                              // 0069a75e
        T6PhysWorld.Sys_LeaveCriticalSection(T6PhysWorld.CRITSECT_PHYSICS);                     // 0069a768 006e7bd0
        T6PhysWorld.Sys_LeaveCriticalSection(T6PhysWorld.CRITSECT_PHYSICS_UPDATE);
    }
}
