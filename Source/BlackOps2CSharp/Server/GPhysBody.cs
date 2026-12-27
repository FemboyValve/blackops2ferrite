using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// SRV-PHYS / PHYS-BODY (Docs/Status/P-12.md plan item 5): a rigid body in the process's one physics world -- its creation
// from a quaternion pose, its destruction, and the object queries the server reads back. t6mp addresses, t6zm twins in
// brackets; every routine below is instruction-identical to its twin once addresses are masked (whole function, every
// direct callee followed: build/t6-PHYS-BODY-20261011/twin_walk.log), and every constant behind them is equal (const_cmp.log;
// the only differing word is physGlob's self-pointer).
//
//   Phys_ObjCreateAxis                    005cfbd0 [004c1670]  QuatToAxis 0058d740, then the BodyState below
//   (BodyState from axis + preset)        008e9f40 [008e86c0]  the creation state; buoyancy int = _ftol2(gravity * -1.1 / -0.9)
//   Phys_CreateBodyFromState              004e7a70 [004b9a30]  rigid_body + PhysObjUserData + broad phase info
//   phys_sys::create_rigid_body           00a05b80 [00a02270]  PMM_ALLOC(0x170, 0x10) on the physics system's list +0x190
//   nuge::calc_box_inertia                00a0b9c0 [00a08070]  x87 (53-bit)
//   gjk_geom_list_t::comp_aabb_loc        0059f430 [00462540]  calc_aabb (vtable +0x24 006af250) of every shape, merged
//   gjk_base_t::calc_aabb                 006af250 [00621710]  once (flag 2): vtable +0x18 with PHYS_IDENTITY (02be2980)
//     gjk_aabb_t / brush / cylinder / obb / polygon cylinder (+0x18) 00592610 -> 005e2320, 00444030, 00477110, 00554470, 006dd180
//     [005e84b0 -> 00690a10, 004ddce0, 00643210, 00407f70, 00562cc0]
//   phys_mat44 assign / transpose3 / full_inverse / full_multiply_mat 00469260 / 00653940 / 006243a0 / 004d5370
//   rigid_body::set / set_inertia         00a0a790 / 00a0a720 [00a06e40 / 00a06dd0]; the sub-step pose 00a0a640 [00a06cf0]
//   Phys_PosAxisToNitrousMat              005c6710 [00564f00]
//   create_broad_phase_info               0066c830 [006c84e0]  one info (0x201), or a group (2) of infos (0x241); g_list_bpb
//   broad_phase_info / group alloc        00a03670 / 00a037f0 [009ffd10 / 009ffe90]
//   axis_aligned_sweep_and_prune insert   00a033e0 -> 00a04a60 [009ffa80 -> 00a01100]
//   Phys_ObjDestroy                       00543820 [0057b6b0]  refcount, wheel fixup, broad phase, rigid body, geoms, user data
//   fixup_wheel_constraints               004c7d60 [004f5590]
//   destroy_broad_phase_info              004cbea0 [005e3dd0]  -> 00a03400/00a04b70 (+00a04b00), 0050aeb0, 00a036b0, 00a03730, 00a03830
//   phys_sys::destroy (rigid / user)      00a071f0 / 00a07230 [00a038e0 / 00a03920] -> 00a068a0 [00a02f90] (constraints) -> 00a05800
//   (one gjk shape destroyed)             004f3460 [0058c5c0]  per get_type: 004fb4e0 / 00451500 / 00413ee0 / 00404e60 / 006ddde0 / 004f6860 / 0042c7a0
//   Phys_ObjGetPosition (pos + quat)      00642e90 [00480230]  0059a9e0 (m2w copies) + AxisToQuat 005de290
//   Phys_ObjGetVelocities                 00685130 [00565190]
//   Phys_ObjIsAsleep                      00513ff0 [0063cd30]  body flags & 0x84, or the body below z -10000
//
// Correction to the P-12 plan: Phys_ObjDestroy 00543820 and its t6zm twin 0057b6b0 ARE instruction-identical (76
// instructions, 254 bytes; the plan's twin tool compared a fixed window that ran past the function's tail jump).
//
// Memory: every structure lives in the world's 0x380000-byte buffer at retail's offsets (T6PhysWorld, GPhysWorld.cs), so the
// oracle (Tests/WeaponOracle/phys_body_oracle.py) compares buffer bytes. Shapes keep zone addresses (a brush's verts), read
// through the zone memory the caller passes. Float semantics as retail: SSE scalar float operations are C# float operations;
// x87 arithmetic is double (the CRT's 53-bit precision control) rounded once at each fstp; fld / fstp copies quiet a
// signalling NaN (X87Copy). The min / max merges keep comiss's operand order (MinKeep / MaxKeep: equal and unordered cases
// pick the side retail picks).
//
// Out of reach until the stepping exists (each a loud trap naming its address, PORT-OMITTED): the contact-constraint search
// tree removal (00a06cb8 -> 00a12b30 / 00a12b50; contacts exist only once the solver runs, PHYS-SOLVE), a geom list without
// shapes (comp_aabb_loc / create_broad_phase_info read through null: 0059f43d / 0066c901), a failed PMM_ALLOC where retail
// writes through null (00a04a85 SAP node, 0066c855 / 0066c885 / 0066c901 infos), a cylinder axis outside 0..2 (00477175,
// retail writes beside its stack vector), a dvar of another type than its registration (phys_gravity FLOAT 008ea01e).
// ============================================================================

internal sealed partial class T6PhysWorld
{
    // ---- the physics system (g_physics_system) free lists used here: dummy head {m_prev, m_next}, m_list_count +8 ----
    const uint SysFlags = 0, SysOutsideSubDeltaT = 4;
    const uint SysUserRigidBodies = 0x184, SysRigidBodies = 0x190, SysContacts = 0x19c, SysWheels = 0x1d8;
    public const uint RigidBodyNodeSize = 0x170, UserRigidBodyNodeSize = 0x1c0, ListNodeData = 0x10;

    // ---- broad phase memory (G_BPM) ----
    const uint BpmGjkCacheCount = 0x28, BpmInfos = 0x38, BpmGroups = 0x44, BpmListBpb = 0x70, BpmListBpbCount = 0x74;
    public const uint BroadPhaseInfoNodeSize = 0x80, BroadPhaseGroupNodeSize = 0x70, SapNodeSize = 0x7c;

    // ---- PhysObjUserData (the physObjId; node + 0x10) ----
    public const uint UdBody = 0, UdGeomList = 8, UdGeomCount = 0xc, UdCg2Rb = 0x20, UdM2W = 0x60, UdBroadPhase = 0xa0,
        UdVelocity = 0xa4, UdAngularVelocity = 0xb0, UdFriction = 0xbc, UdBounce = 0xc0, UdId = 0xc4, UdUnderwater = 0xc8,
        UdBuoyancy = 0xcc, UdTimeBuoyant = 0xd0, UdTimeRipple = 0xd4, UdAppliedLaunch = 0xd8, UdRefCount = 0xda,
        UdTimeSinceLastEvent = 0xdc, UdTimeSinceLastReeval = 0xe0, UdFlags = 0xe4, UdMass = 0xe8, UdBuoyancyBoxMin = 0xec,
        UdBuoyancyBoxMax = 0xf8, UdCenterOfMassOffset = 0x104, UdOwner = 0x110, UdOwnerType = 0x114;

    // ---- rigid_body ----
    public const uint RbFlags = 0xfc, RbUserData = 0x124, RbInvMass = 0xf0, RbPosition = 0x60;

    /// <summary>PHYS_OWNER_ENTITY (G_CreatePhysicsObject's owner type) and PHYS_OWNER_RAGDOLL (owner group 1).</summary>
    public const int PhysOwnerEntity = 1, PhysOwnerRagdoll = 4;

    /// <summary>PHYS_IDENTITY_MATRIX copies the CRT initializers fill: 02be2980 (00b4fca0; calc_aabb's frame) and 02c02ed0
    /// (00b4fe00; a user data's cg2rb / m2w). Both are the identity rows with a zero w row (02be2960 / 02c02e40, .bss).</summary>
    static readonly float[] s_identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0];

    float F32(uint a) => BitConverter.UInt32BitsToSingle(U32(a));
    ushort U16(uint a) => BitConverter.ToUInt16(Memory.Span(a, 2));
    void W16Full(uint a, ushort v) { var s = Memory.Span(a, 2); s[0] = (byte)v; s[1] = (byte)(v >> 8); }

    /// <summary>fld m32 / fstp m32: the bits, a signalling NaN quieted.</summary>
    static uint X87Bits(uint bits) => (bits & 0x7f800000u) == 0x7f800000u && (bits & 0x7fffffu) != 0 ? bits | 0x400000u : bits;
    static float X87(float f) => BitConverter.UInt32BitsToSingle(X87Bits(BitConverter.SingleToUInt32Bits(f)));
    void Copy87(uint destination, uint source) => W32(destination, X87Bits(U32(source)));
    void W87(uint destination, float value) => WF32(destination, X87(value));

    /// <summary>comiss new, cur; jae keep: the smaller, cur on a tie, new when unordered.</summary>
    static float MinKeep(float cur, float value) => value >= cur ? cur : value;
    /// <summary>comiss cur, new; jb take: the larger, cur on a tie, new when unordered.</summary>
    static float MaxKeep(float cur, float value) => cur >= value ? cur : value;

    // ===== t6mp 00a74ee0: _ftol2 (the SSE2 arm, __sse2_available 043c7bc8 set): cvttsd2si of the x87 value =====
    static int Ftol2(double value) => value >= -2147483648.0 && value < 2147483648.0 ? (int)value : int.MinValue;

    // ===== t6mp 005be6f0: Dvar_GetFloat on the x87 stack (null 0; FLOAT fld; INT fild; else atof) =====
    static double Dvar_GetFloatX87(Dvar? dvar, uint at) => dvar == null ? 0.0 : dvar.Type switch
    {
        DvarType.Float => dvar.Current.Value,
        DvarType.Int => dvar.Current.Integer,
        _ => throw new T6GameTrap(at, $"Dvar_GetFloat of {dvar.NameText} ({dvar.Type}): its registration is FLOAT; atof(current.string) on the x87 stack is not ported"),
    };

    // ===== a phys_free_list<T>::add over a slot pool (00a05b80, 00a03670, 00a037f0, 008e9ed0) =====
    // PMM_ALLOC(size, alignment); 0 -> 0. The node at the head: m_prev = &list, m_next = the old first, the old first's m_prev
    // = node, count + 1; the payload is node + 0x10.
    uint FreeListAdd(uint list, uint nodeSize, uint alignment)
    {
        uint node = PMM_ALLOC(nodeSize, alignment);
        if (node == 0)
            return 0;
        W32(node, list);
        W32(node + 4, U32(list + 4));
        W32(U32(list + 4), node);
        W32(list + 8, U32(list + 8) + 1);
        W32(list + 4, node);
        return node + ListNodeData;
    }

    // The matching unlink + free (00a071f0's tail, 00a036b0, 00a03830, ...): count - 1 (at the caller's place), the node
    // unlinked (prev.m_next = next, next.m_prev = prev), PMM_FREE(node, size, alignment).
    void FreeListRemove(uint node, uint nodeSize, uint alignment)
    {
        uint next = U32(node + 4), prev = U32(node);
        W32(prev + 4, next);
        W32(next, prev);
        PMM_FREE(node, nodeSize, alignment);
    }

    // ===== t6mp 005cfbd0: Phys_ObjCreateAxis(position, quat, velocity, preset, list, unused, id, owner, ownerType) [004c1670] =====
    // QuatToAxis (0058d740) of the quaternion, then the body (008e9f40). Returns the PhysObjUserData (the physObjId), 0 when
    // no body could be made (the shapes are destroyed then). <paramref name="unused"/> is the sixth argument (G_CreatePhysicsObject
    // passes 1): 008e9f40 hands it to 004e7a70, which never reads it.
    public uint Phys_ObjCreateAxis(ReadOnlySpan<float> position, ReadOnlySpan<float> quat, ReadOnlySpan<float> velocity,
        in PhysPreset preset, T6PhysGeomList list, int unused, int id, int owner, int ownerType, XMemory zone)
    {
        Span<float> axis = stackalloc float[9];
        T6ServerDObjMath.QuatToAxis(new System.Numerics.Quaternion(quat[0], quat[1], quat[2], quat[3]), axis);   // 005cfbdf 0058d740
        return Phys_CreateBodyFromAxis(position, axis, velocity, preset, list, id, owner, ownerType, zone);      // 005cfc0e 008e9f40
    }

    // The creation state 008e9f40 builds on its stack (0x90 bytes, as dwords): position +0, axis rows +0xc, velocity +0x30,
    // angular velocity +0x3c (0), center of mass offset +0x48, buoyancy box +0x54 / +0x60, mass +0x6c, friction +0x70, bounce
    // +0x74, physGlob.timeLastUpdate +0x78, id +0x7c, buoyancy +0x80, underwater +0x84 (0), owner +0x88, owner type +0x8c.
    const int StPos = 0, StAxis = 3, StVel = 0xc, StAngVel = 0xf, StCom = 0x12, StBoxMin = 0x15, StBoxMax = 0x18, StMass = 0x1b,
        StFriction = 0x1c, StBounce = 0x1d, StTime = 0x1e, StId = 0x1f, StBuoyancy = 0x20, StUnderwater = 0x21, StOwner = 0x22,
        StOwnerType = 0x23, StWords = 0x24;

    // ===== t6mp 008e9f40: the BodyState of an axis pose (ecx axis, edi velocity, esi preset) [008e86c0] =====
    uint Phys_CreateBodyFromAxis(ReadOnlySpan<float> position, ReadOnlySpan<float> axis, ReadOnlySpan<float> velocity,
        in PhysPreset preset, T6PhysGeomList list, int id, int owner, int ownerType, XMemory zone)
    {
        static uint B(float f) => BitConverter.SingleToUInt32Bits(f);
        Span<uint> st = stackalloc uint[StWords];
        for (int i = 0; i < 9; ++i)
            st[StAxis + i] = X87Bits(B(axis[i]));                                               // 008e9f54 0058c5e0 (x87 copies)
        for (int i = 0; i < 3; ++i)
        {
            st[StPos + i] = B(position[i]);                                                     // 008e9f59.. movss
            st[StVel + i] = B(velocity[i]);                                                     // 008e9f8d..
            st[StAngVel + i] = 0;                                                               // 008e9fad xorps
        }
        st[StMass] = B(preset.Mass);                                                            // 008e9fc2 preset +8
        st[StTime] = (uint)timeLastUpdate;                                                      // 008e9fd9 physGlob +0x50 (00d67ea8)
        st[StBounce] = B(preset.Bounce);                                                        // 008e9fe4 preset +0xc
        st[StFriction] = B(preset.Friction);                                                    // 008e9fef preset +0x10
        st[StUnderwater] = 0;                                                                   // 008e9ff5
        st[StId] = (uint)id;                                                                    // 008ea000
        st[StOwner] = (uint)owner;                                                              // 008ea007
        st[StOwnerType] = (uint)ownerType;                                                      // 008ea00e
        // 008ea016..008ea040: (int)(phys_gravity * (canFloat ? -1.1 : -0.9)) on the x87 stack, _ftol2.
        double gravity = Dvar_GetFloatX87(phys_gravity, 0x008ea01e);
        double scale = preset.CanFloat != 0 ? -1.100000023841858 : -0.8999999761581421;         // c085f4 / bedcfc
        st[StBuoyancy] = (uint)Ftol2(gravity * scale);                                          // 008ea093
        st[StBoxMin] = B(preset.BuoyancyBoxMin.X); st[StBoxMin + 1] = B(preset.BuoyancyBoxMin.Y); st[StBoxMin + 2] = B(preset.BuoyancyBoxMin.Z);
        st[StBoxMax] = B(preset.BuoyancyBoxMax.X); st[StBoxMax + 1] = B(preset.BuoyancyBoxMax.Y); st[StBoxMax + 2] = B(preset.BuoyancyBoxMax.Z);
        st[StCom] = B(preset.CenterOfMassOffset.X); st[StCom + 1] = B(preset.CenterOfMassOffset.Y); st[StCom + 2] = B(preset.CenterOfMassOffset.Z);
        return Phys_CreateBodyFromState(st, list, zone);                                        // 008ea0c4 004e7a70
    }

    // ===== t6mp 004e7a70: Phys_CreateBodyFromState(state, list, -) [004b9a30] =====
    // Under critical section 3. An id other than -1 that a live user data already has: the new shapes are destroyed and that
    // body is shared (refcount + 1). Else a rigid body (none: shapes destroyed, 0) and a user data (none: shapes and body
    // destroyed, 0): the body's inertia first from a 3-unit cube (scaled by mass / volume), the user data's shape list and its
    // local box, cg2rb = identity moved to -(box center + center of mass offset), the body set at pose * cg2rb^-1, gravity
    // phys_gravity_dir * phys_gravity, max angular velocity 16, drags 0.03 / 0.5; the user data's pose (m2w) and fields; the
    // inertia again from the box's dims scaled by mass / volume; the broad phase info with collision flags 0x1c7 (0x1c1 for
    // an owner other than an entity or a ragdoll under phys_disableEntsAndDynEntsCollision).
    uint Phys_CreateBodyFromState(ReadOnlySpan<uint> st, T6PhysGeomList list, XMemory zone)
    {
        static float Fl(uint b) => BitConverter.UInt32BitsToSingle(b);
        Sys_EnterCriticalSection(CRITSECT_PHYSICS);                                             // 004e7a81
        int stateId = (int)st[StId];
        if (stateId != -1)                                                                      // 004e7a8f
        {
            for (uint node = U32(ObjectsNext); node != PhysGlob; node = U32(node + 4))          // 004e7a94..004e7ab3
            {
                if ((int)U32(node + PhysObjUserDataOffset + UdId) != stateId)
                    continue;
                uint shared = node + PhysObjUserDataOffset;
                destroy_gjk_geom(list);                                                         // 004e7ae5 005c6930
                W16Full(shared + UdRefCount, (ushort)(U16(shared + UdRefCount) + 1));          // 004e7aea
                Sys_LeaveCriticalSection(CRITSECT_PHYSICS);                                     // 004e7af7 ("..." 00909e90: a bare ret)
                return shared;
            }
        }
        uint rb = FreeListAdd(g_physics_system + SysRigidBodies, RigidBodyNodeSize, 0x10);     // 004e7ab7 00a05b80
        if (rb == 0)
        {
            destroy_gjk_geom(list);                                                             // 004e7ac9
            Sys_LeaveCriticalSection(CRITSECT_PHYSICS);
            return 0;
        }
        uint ud = PhysObjUserData_Add();                                                        // 004e7b1d 008e9ed0
        if (ud == 0)
        {
            destroy_gjk_geom(list);                                                             // 004e7b2c
            phys_sys_destroy(rb);                                                               // 004e7b32 00a071f0
            Sys_LeaveCriticalSection(CRITSECT_PHYSICS);
            return 0;
        }
        // 004e7b55..004e7bc2: the inertia of a 3-unit cube (c85204) scaled by mass / volume (SSE).
        Span<float> inertia = stackalloc float[3], dims = stackalloc float[3];
        dims[0] = dims[1] = dims[2] = 3.0f;
        float volume = calc_box_inertia(dims, inertia);                                         // 004e7b7e 00a0b9c0
        float mass = Fl(st[StMass]);
        float s = mass / volume;                                                                // 004e7b88 divss
        inertia[0] *= s; inertia[1] *= s; inertia[2] *= s;
        int ownerGroup = (int)st[StOwnerType] == PhysOwnerRagdoll ? 1 : 3;                      // 004e7bb7..004e7bd2
        // 004e7bda..004e7cdd: the locals (movss: bits kept): velocities, the pose (axis rows, position as the w row).
        Span<float> vel = stackalloc float[3], angVel = stackalloc float[3], pose = stackalloc float[16];
        for (int i = 0; i < 3; ++i)
        {
            vel[i] = Fl(st[StVel + i]);
            angVel[i] = Fl(st[StAngVel + i]);
            for (int r = 0; r < 3; ++r)
                pose[r * 4 + i] = Fl(st[StAxis + r * 3 + i]);
            pose[12 + i] = Fl(st[StPos + i]);
        }
        W32(ud + UdGeomList, list.m_first_geom);                                                // 004e7cb9
        W32(ud + UdGeomCount, (uint)list.m_geom_count);                                         // 004e7cc2
        Span<float> min = stackalloc float[3], max = stackalloc float[3];
        gjk_geom_list_comp_aabb_loc(ud + UdGeomList, min, max, zone);                           // 004e7ce6 0059f430
        mat44_assign(ud + UdCg2Rb, s_identity);                                                 // 004e7cf3 00469260 (02c02ed0)
        mat44_assign(ud + UdM2W, s_identity);                                                   // 004e7d00
        // 004e7d05..004e7d7b: cg2rb.w = -((box center) + center of mass offset), SSE (0.5 at c85208, sign mask c15110).
        float cx = (max[0] + min[0]) * 0.5f + Fl(st[StCom]);
        float cy = Fl(st[StCom + 1]) + (min[1] + max[1]) * 0.5f;
        float cz = Fl(st[StCom + 2]) + (min[2] + max[2]) * 0.5f;
        WF32(ud + UdCg2Rb + 0x30, Neg(cx));
        WF32(ud + UdCg2Rb + 0x34, Neg(cy));
        WF32(ud + UdCg2Rb + 0x38, Neg(cz));
        Span<float> cg2rb = stackalloc float[16], inverse = stackalloc float[16], xform = stackalloc float[16];
        ReadMat(ud + UdCg2Rb, cg2rb);
        phys_full_inverse(inverse, cg2rb);                                                      // 004e7d80 006243a0
        phys_full_multiply_mat(xform, pose, inverse);                                           // 004e7d9d 004d5370
        rigid_body_set(rb, mass, inertia, xform, vel, angVel, ownerGroup);                      // 004e7dd1 00a0a790
        W32(rb + RbUserData, ud);                                                               // 004e7dda
        // 004e7de8 004c44a0 Dvar_GetVec3(phys_gravity_dir): null -> vec3_origin (movss), else x87 copies of current.
        Span<float> dir = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
            dir[i] = phys_gravity_dir == null ? 0f : X87(phys_gravity_dir.Current.Vector(i));
        float g = (float)Dvar_GetFloatX87(phys_gravity, 0x004e7e17);                            // 004e7e17 005be6f0, fstp m32
        WF32(rb + 0x80, dir[0] * g);                                                            // 004e7e3c m_gravity_acc_vec
        WF32(rb + 0x84, dir[1] * g);
        WF32(rb + 0x88, dir[2] * g);
        WF32(rb + 0xf4, 16.0f);                                                                 // 004e7e68 m_max_avel (c77c9c)
        WF32(rb + 0x11c, 0.03f);                                                                // 004e7e7b m_t_drag_coef (c85210)
        WF32(rb + 0x120, 0.5f);                                                                 // 004e7e8c m_a_drag_coef (c85208)
        W32(ud + UdBody, rb);                                                                   // 004e7e95
        Phys_PosAxisToNitrousMat(st, ud + UdM2W);                                               // 004e7e97 005c6710
        W32(ud + UdBounce, X87Bits(st[StBounce]));                                              // 004e7e9c
        W32(ud + UdBuoyancy, st[StBuoyancy]);                                                   // 004e7eab
        W32(ud + UdFriction, X87Bits(st[StFriction]));                                          // 004e7eb4
        W32(ud + UdUnderwater, st[StUnderwater]);                                               // 004e7ec0
        W32(ud + UdMass, X87Bits(st[StMass]));                                                  // 004e7ec9
        W32(ud + UdId, st[StId]);                                                               // 004e7ed2
        W16Full(ud + UdRefCount, 1);                                                            // 004e7ee0
        W32(ud + UdTimeBuoyant, 0xffffffff);                                                    // 004e7ee7
        W32(ud + UdTimeRipple, 0xffffffff);                                                     // 004e7eed
        W32(ud + UdOwner, st[StOwner]);                                                         // 004e7ef9
        WF32(ud + UdTimeSinceLastEvent, BitConverter.UInt32BitsToSingle(0x3e9eb852));           // 004e7f0d (c29a6c 0.31)
        WF32(ud + UdTimeSinceLastReeval, BitConverter.UInt32BitsToSingle(0x4000a3d7));          // 004e7f1d (c4cb14 2.01)
        W32(ud + UdOwnerType, st[StOwnerType]);                                                 // 004e7f25
        W32(ud + UdFlags, 0);                                                                   // 004e7f2b
        for (uint i = 0; i < 3; ++i)
        {
            W32(ud + UdBuoyancyBoxMin + 4 * i, X87Bits(st[StBoxMin + (int)i]));                 // 004e7f35..004e7f54
            W32(ud + UdBuoyancyBoxMax + 4 * i, X87Bits(st[StBoxMax + (int)i]));                 // 004e7f5e..004e7f74
            W32(ud + UdCenterOfMassOffset + 4 * i, X87Bits(st[StCom + (int)i]));                // 004e7f7a..004e7f8f
        }
        // 004e7f95..004e802d: the inertia again, from the shapes' box, scaled by (1 / inverse mass) / volume (SSE).
        uint body = U32(ud + UdBody);
        float invMass = F32(body + RbInvMass);
        for (int i = 0; i < 3; ++i)
            dims[i] = max[i] - min[i];
        volume = calc_box_inertia(dims, inertia);                                               // 004e7fdb
        float f = 1.0f / invMass / volume;                                                      // 004e7fe0..004e7fee (c6bca8)
        inertia[0] = f * inertia[0]; inertia[1] = inertia[1] * f; inertia[2] = inertia[2] * f;
        rigid_body_set_inertia(body, inertia);                                                  // 004e802d 00a0a720
        uint collisionFlags = 0x1c7;                                                            // 004e8039
        if (Dvars.Dvar_GetBool(phys_disableEntsAndDynEntsCollision))                            // 004e803e 00478710 (02be2c24)
        {
            int type = (int)U32(ud + UdOwnerType);
            if (type != PhysOwnerEntity && type != PhysOwnerRagdoll)
                collisionFlags = 0x1c1;                                                         // 004e805a
        }
        create_broad_phase_info(U32(ud + UdBody), collisionFlags);                              // 004e8063 0066c830
        Sys_LeaveCriticalSection(CRITSECT_PHYSICS);                                             // 004e806a
        return ud;
    }

    static float Neg(float f) => BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(f) ^ 0x80000000u);

    void ReadMat(uint a, Span<float> m)
    {
        for (uint i = 0; i < 16; ++i)
            m[(int)i] = F32(a + 4 * i);
    }

    // ===== t6mp 005c6710: Phys_PosAxisToNitrousMat(position, axis, m2w) [00564f00] =====
    // The w row the position, the x / y / z rows the axis rows (x87 copies; the fourth column untouched).
    void Phys_PosAxisToNitrousMat(ReadOnlySpan<uint> st, uint m)
    {
        for (uint i = 0; i < 3; ++i)
        {
            W32(m + 0x30 + 4 * i, X87Bits(st[StPos + (int)i]));
            W32(m + 4 * i, X87Bits(st[StAxis + (int)i]));
            W32(m + 0x10 + 4 * i, X87Bits(st[StAxis + 3 + (int)i]));
            W32(m + 0x20 + 4 * i, X87Bits(st[StAxis + 6 + (int)i]));
        }
    }

    // ===== t6mp 00469260: phys_mat44::operator= [00414900]: three floats of each of the four rows, x87 copies =====
    void mat44_assign(uint destination, ReadOnlySpan<float> source)
    {
        for (uint r = 0; r < 4; ++r)
            for (uint c = 0; c < 3; ++c)
                W87(destination + r * 0x10 + c * 4, source[(int)(r * 4 + c)]);
    }

    // ===== t6mp 00a0b9c0: nuge::calc_box_inertia(dims, inertia, volume) [00a08070] =====
    // x87 (53-bit): volume = x*y*z; f = x * (float)(1/12) (the double cc3410) * y * z; with xx / yy / zz the rounded squares of
    // the (x87-copied) dims: inertia = (yy*f + f*zz, f*xx + f*zz, f*xx + yy*f), each product and sum rounded to float.
    static float calc_box_inertia(ReadOnlySpan<float> d, Span<float> inertia)
    {
        float volume = (float)((double)d[0] * d[1] * d[2]);                                     // 00a0b9cc..00a0b9d7
        float x = X87(d[0]), y = X87(d[1]), z = X87(d[2]);                                      // 00a0b9d9..00a0b9e9
        float xx = (float)((double)x * x), yy = (float)((double)y * y), zz = (float)((double)z * z);
        double twelfth = BitConverter.Int64BitsToDouble(0x3fb5555560000000);                     // cc3410
        float f = (float)((double)d[0] * twelfth * d[1] * d[2]);                                // 00a0ba0b..00a0ba1c
        float a = (float)((double)f * xx), b = (float)((double)yy * f), c = (float)((double)f * zz);
        inertia[0] = (float)((double)b + c);                                                    // 00a0ba4c faddp
        inertia[1] = (float)((double)c + a);                                                    // 00a0ba5a
        inertia[2] = (float)((double)b + a);                                                    // 00a0ba62
        return volume;
    }

    // ===== t6mp 006243a0: phys_full_inverse(out, in) [004c67f0] (out != in here) =====
    // The transposed rotation (00653940, x87 copies), w = -(T * in.w) in SSE order.
    static void phys_full_inverse(Span<float> o, ReadOnlySpan<float> m)
    {
        for (int r = 0; r < 3; ++r)
            for (int c = 0; c < 3; ++c)
                o[r * 4 + c] = X87(m[c * 4 + r]);                                               // 006243bb 00653940
        float wx = m[12], wy = m[13], wz = m[14];
        for (int c = 0; c < 3; ++c)
            o[12 + c] = Neg((o[c] * wx + o[4 + c] * wy) + o[8 + c] * wz);                       // 006243c0..00624464
    }

    // ===== t6mp 004d5370: phys_full_multiply_mat(out, a, b) [005be570] (out != a here) =====
    // out.row(i) = a's rotation of b.row(i) for the three rows; out.w = a.w + a's rotation of b.w (SSE, the retail order).
    static void phys_full_multiply_mat(Span<float> o, ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        for (int r = 0; r < 4; ++r)
        {
            float x = b[r * 4], y = b[r * 4 + 1], z = b[r * 4 + 2];
            for (int c = 0; c < 3; ++c)
            {
                float v = (a[c] * x + a[4 + c] * y) + a[8 + c] * z;
                o[r * 4 + c] = r == 3 ? a[12 + c] + v : v;
            }
        }
    }

    // T(M, p) (every calc_aabb's point transform): ((M.x.c * p.x + M.y.c * p.y) + M.z.c * p.z) + M.w.c, SSE.
    static float Tr(ReadOnlySpan<float> m, int c, float x, float y, float z) => ((m[c] * x + m[4 + c] * y) + m[8 + c] * z) + m[12 + c];

    // ===== t6mp 00a0a790: rigid_body::set(mass, inertia, xform, vel, avel, owner group) [00a06e40] =====
    void rigid_body_set(uint rb, float mass, ReadOnlySpan<float> inertia, ReadOnlySpan<float> xform, ReadOnlySpan<float> vel,
        ReadOnlySpan<float> avel, int ownerGroup)
    {
        WF32(rb + RbInvMass, (float)(1.0 / mass));                                              // 00a0a7a7
        WF32(rb + 0x70, (float)(1.0 / inertia[0]));                                             // 00a0a7ad..00a0a7d8 m_inv_inertia
        WF32(rb + 0x74, (float)(1.0 / inertia[1]));
        WF32(rb + 0x78, (float)(1.0 / inertia[2]));
        for (uint r = 0; r < 4; ++r)                                                            // 00a0a7db..00a0a81f (x87 copies)
            for (uint c = 0; c < 3; ++c)
                W87(rb + 0x30 + r * 0x10 + c * 4, xform[(int)(r * 4 + c)]);
        for (uint c = 0; c < 3; ++c)
        {
            Copy87(rb + 4 * c, rb + RbPosition + 4 * c);                                        // 00a0a822..00a0a833
            W32(rb + 0x10 + 4 * c, 0);                                                          // 00a0a836 PHYS_ZERO_VEC (03438460)
        }
        W32(rb + 0x20, 0);                                                                      // 00a0a851 fldz / fst
        for (uint c = 0; c < 3; ++c)
        {
            W87(rb + 0x90 + 4 * c, vel[(int)c]);                                                // 00a0a856..00a0a86a
            W87(rb + 0xa0 + 4 * c, avel[(int)c]);                                               // 00a0a873..00a0a887
        }
        W32(rb + 0x110, (uint)ownerGroup);                                                      // 00a0a890
        for (uint c = 0; c < 3; ++c)
        {
            W32(rb + 0xd0 + 4 * c, 0);                                                          // 00a0a896..00a0a8b4
            W32(rb + 0xe0 + 4 * c, 0);                                                          // 00a0a8bc..00a0a8da
        }
        for (uint c = 0; c < 3; ++c)
        {
            Copy87(rb + 0xb0 + 4 * c, rb + 0x90 + 4 * c);                                       // 00a0a8e0..00a0a8fe
            Copy87(rb + 0xc0 + 4 * c, rb + 0xa0 + 4 * c);                                       // 00a0a904..00a0a922
        }
        W32(rb + 0x80, 0);                                                                      // 00a0a928 fst (the fldz)
        WF32(rb + 0x84, -9.8f);                                                                 // 00a0a92e (cc33fc)
        W32(rb + 0x88, 0);                                                                      // 00a0a93a
        W32(rb + RbFlags, 0);                                                                   // 00a0a940
        W32(rb + 0x100, 0);                                                                     // 00a0a94c
        W32(rb + 0xf8, 0x3d0ad8f3);                                                             // 00a0a952 (cc33f8)
        W32(rb + RbUserData, 0);                                                                // 00a0a958
        WF32(rb + 0xf4, 1000f);                                                                 // 00a0a964 (c163dc)
        WF32(rb + 0x118, 1000f);                                                                // 00a0a96a
        W32(rb + 0x114, 0);                                                                     // 00a0a970 (the fldz again)
        W32(rb + 0x11c, 0);                                                                     // 00a0a976
        W32(rb + 0x120, 0);                                                                     // 00a0a97c
        if ((U32(g_physics_system + SysFlags) & 1) != 0)                                        // 00a0a988
            rigid_body_sub_step_pose(rb, F32(g_physics_system + SysOutsideSubDeltaT));          // 00a0a99a 00a0a640
    }

    // ===== t6mp 00a0a640: the pose of a body set inside a sub-step (physics_system m_flags & 1) [00a06cf0] =====
    // x87: p = position + velocity * dt; +0x10 = p - previous position (+0); +0x20 = 1; the previous and current positions
    // exchange (the current becomes p's predecessor); +0x118 = 0.
    void rigid_body_sub_step_pose(uint rb, float dt)
    {
        Span<float> step = stackalloc float[3], p = stackalloc float[3];
        step[0] = (float)((double)dt * F32(rb + 0x90));                                         // 00a0a64c..00a0a670
        step[1] = (float)((double)F32(rb + 0x94) * dt);
        step[2] = (float)((double)dt * F32(rb + 0x98));
        p[0] = (float)((double)F32(rb + 0x60) + step[0]);                                       // 00a0a674..00a0a690
        p[1] = (float)((double)step[1] + F32(rb + 0x64));
        p[2] = (float)((double)step[2] + F32(rb + 0x68));
        for (uint c = 0; c < 3; ++c)
            WF32(rb + 0x10 + 4 * c, (float)((double)p[(int)c] - F32(rb + 4 * c)));             // 00a0a694..00a0a6c4
        uint o0 = U32(rb), o1 = U32(rb + 4), o2 = U32(rb + 8);                                  // 00a0a6c7..00a0a6ed (mov; +0xc too, unused)
        WF32(rb + 0x20, 1.0f);                                                                  // 00a0a6cc fld1
        Copy87(rb, rb + 0x60);                                                                  // 00a0a6d4..00a0a6f4
        Copy87(rb + 4, rb + 0x64);
        Copy87(rb + 8, rb + 0x68);
        W32(rb + 0x60, X87Bits(o0));                                                            // 00a0a6f7..00a0a708
        W32(rb + 0x64, X87Bits(o1));
        W32(rb + 0x68, X87Bits(o2));
        W32(rb + 0x118, 0);                                                                     // 00a0a70b
    }

    // ===== t6mp 00a0a720: rigid_body::set_inertia(inertia) [00a06dd0]: m_inv_inertia = 1 / inertia (x87) =====
    void rigid_body_set_inertia(uint rb, ReadOnlySpan<float> inertia)
    {
        WF32(rb + 0x70, (float)(1.0 / inertia[0]));
        WF32(rb + 0x74, (float)(1.0 / inertia[1]));
        WF32(rb + 0x78, (float)(1.0 / inertia[2]));
    }

    // ===== t6mp 0059f430: gjk_geom_list_t::comp_aabb_loc(min, max) [00462540] =====
    // The first shape's box (calc_aabb, its +0x10 / +0x20 copied as bits), then every next shape's merged in.
    void gjk_geom_list_comp_aabb_loc(uint list, Span<float> min, Span<float> max, XMemory zone)
    {
        uint geom = U32(list);
        if (geom == 0)
            throw new T6GameTrap(0x0059f43d, "gjk_geom_list_t::comp_aabb_loc of an empty list reads through null");
        gjk_calc_aabb(geom, zone);                                                              // 0059f445 [vtable +0x24]
        for (uint c = 0; c < 3; ++c)
        {
            min[(int)c] = F32(geom + 0x10 + 4 * c);                                             // 0059f449..0059f480
            max[(int)c] = F32(geom + 0x20 + 4 * c);                                             // 0059f485..0059f4b6
        }
        for (geom = U32(geom + GjkNextGeom); geom != 0; geom = U32(geom + GjkNextGeom))         // 0059f4bb / 0059f58c
        {
            gjk_calc_aabb(geom, zone);
            float lz = MinKeep(min[2], F32(geom + 0x18)), ly = MinKeep(min[1], F32(geom + 0x14)), lx = MinKeep(min[0], F32(geom + 0x10));
            min[1] = ly; min[0] = lx; min[2] = lz;                                              // 0059f4e5..0059f52b
            float hz = MaxKeep(max[2], F32(geom + 0x28)), hy = MaxKeep(max[1], F32(geom + 0x24)), hx = MaxKeep(max[0], F32(geom + 0x20));
            max[0] = hx; max[1] = hy; max[2] = hz;                                              // 0059f546..0059f587
        }
    }

    // ===== t6mp 006af250: gjk_base_t::calc_aabb [00621710] =====
    // Once per shape (flag 2): the type's local box (vtable +0x18) in the PHYS_IDENTITY frame (02be2980) into +0x10 / +0x20.
    void gjk_calc_aabb(uint geom, XMemory zone)
    {
        uint flags = U32(geom + GjkFlags);
        if ((flags & 2) != 0)
            return;                                                                             // 006af255
        W32(geom + GjkFlags, flags | 2);                                                        // 006af25e
        uint min = geom + 0x10, max = geom + 0x20;
        switch (GjkGeomType(geom))                                                              // [vtable +0x18]
        {
            case 1: gjk_aabb_calc_aabb(geom, s_identity, min, max); break;                      // 00592610
            case 2: gjk_brush_calc_aabb(geom, s_identity, min, max, zone); break;               // 00444030
            case 5: gjk_cylinder_calc_aabb(geom, s_identity, min, max); break;                  // 00477110
            case 6: gjk_obb_calc_aabb(geom, s_identity, min, max); break;                       // 00554470
            case 7: gjk_polygon_cylinder_calc_aabb(geom, s_identity, min, max); break;          // 006dd180
            default:
                throw new T6GameTrap(0x006af26f, $"gjk_base_t::calc_aabb of a shape of type {GjkGeomType(geom)} (partition 005a4e90 / double sphere 006f5c00: never in a body's list here)");
        }
    }

    // ===== t6mp 00592610 -> 005e2320: gjk_aabb_t's box: center +0x50, half dims +0x60 [005e84b0 -> 00690a10] =====
    // The extents through |transposed rotation| (00653940 x87 copies, andps), the center through the frame (SSE).
    void gjk_aabb_calc_aabb(uint geom, ReadOnlySpan<float> m, uint min, uint max)
    {
        float dx = F32(geom + 0x60), dy = F32(geom + 0x64), dz = F32(geom + 0x68);
        float cx = F32(geom + 0x50), cy = F32(geom + 0x54), cz = F32(geom + 0x58);
        // T = transpose(M); |T.r.c| = |M.c.r|.
        Span<float> t = stackalloc float[9];
        for (int r = 0; r < 3; ++r)
            for (int c = 0; c < 3; ++c)
                t[r * 3 + c] = MathF.Abs(X87(m[c * 4 + r]));                                    // 005e2333 00653940, andps
        float ex = (dy * t[1] + dx * t[0]) + dz * t[2];                                      // 005e23c3..005e23e5
        float ey = (dy * t[4] + dx * t[3]) + dz * t[5];                                      // 005e23e9..005e2439
        float ez = (dx * t[6] + dy * t[7]) + dz * t[8];                                      // 005e23f8..005e2414
        float px = Tr(m, 0, cx, cy, cz), py = Tr(m, 1, cx, cy, cz), pz = Tr(m, 2, cx, cy, cz);   // 005e2400..005e24ec
        WF32(min, px - ex); WF32(min + 4, py - ey); WF32(min + 8, pz - ez);                     // 005e24f0..005e2512
        WF32(max, px + ex); WF32(max + 4, py + ey); WF32(max + 8, pz + ez);                     // 005e251a..005e252b
    }

    // ===== t6mp 00444030: gjk_brush_t's box: the brush's verts (zone) through the frame [004ddce0] =====
    void gjk_brush_calc_aabb(uint geom, ReadOnlySpan<float> m, uint min, uint max, XMemory zone)
    {
        uint verts = U32(geom + 0x54);
        int count = (int)U32(geom + 0x50);
        if (verts == 0)
            throw new T6GameTrap(0x0044403f, "gjk_brush_t::calc_aabb reads verts[0] through a null vert pointer");
        float vx = zone.F32(verts), vy = zone.F32(verts + 4), vz = zone.F32(verts + 8);
        float x = Tr(m, 0, vx, vy, vz), y = Tr(m, 1, vx, vy, vz), z = Tr(m, 2, vx, vy, vz);
        WF32(min + 4, y); WF32(min, x); WF32(min + 8, z);                                       // 004440dd..004440ee
        WF32(max, x);                                                                           // 004440f3 movss
        Copy87(max + 4, min + 4);                                                               // 004440f7 x87
        Copy87(max + 8, min + 8);                                                               // 00444102
        for (int i = 1; i < count; ++i)                                                         // 0044410c jle (signed)
        {
            uint v = verts + (uint)i * 0xc;
            vx = zone.F32(v); vy = zone.F32(v + 4); vz = zone.F32(v + 8);
            x = Tr(m, 0, vx, vy, vz); y = Tr(m, 1, vx, vy, vz); z = Tr(m, 2, vx, vy, vz);
            float lz = MinKeep(F32(min + 8), z), ly = MinKeep(F32(min + 4), y), lx = MinKeep(F32(min), x);
            WF32(min, lx); WF32(min + 4, ly); WF32(min + 8, lz);                                // 004441e9..004441f2
            float hz = MaxKeep(F32(max + 8), z), hy = MaxKeep(F32(max + 4), y), hx = MaxKeep(F32(max), x);
            WF32(max, hx); WF32(max + 4, hy); WF32(max + 8, hz);                                // 00444222..0044422b
        }
    }

    // ===== t6mp 00477110: gjk_cylinder_t's box: its two axis ends (+-half height on m_axis +0x50) through its xform (+0x60) and
    // the frame, grown by radius + geom radius (+0x58 + +0x5c) [00643210] =====
    void gjk_cylinder_calc_aabb(uint geom, ReadOnlySpan<float> m, uint min, uint max)
    {
        int axis = (int)U32(geom + 0x50);
        if ((uint)axis > 2)
            throw new T6GameTrap(0x00477175, $"gjk_cylinder_t::calc_aabb with axis {axis} writes beside its stack vector");
        float h = F32(geom + 0x54);
        Span<float> g = stackalloc float[16];
        ReadMat(geom + 0x60, g);
        Span<float> p1 = stackalloc float[3], p2 = stackalloc float[3];
        p1[axis] = 0f + h;                                                                      // 0047716f addss
        p2[axis] = 0f - h;                                                                      // 00477187 subss
        float r = F32(geom + 0x58) + F32(geom + 0x5c);                                          // 0047726b
        float gx = Tr(g, 0, p1[0], p1[1], p1[2]), gy = Tr(g, 1, p1[0], p1[1], p1[2]), gz = Tr(g, 2, p1[0], p1[1], p1[2]);
        float tx = Tr(m, 0, gx, gy, gz), ty = Tr(m, 1, gx, gy, gz), tz = Tr(m, 2, gx, gy, gz);
        WF32(min + 4, ty - r); WF32(min, tx - r); WF32(min + 8, tz - r);                        // 004772d4..004772ef
        WF32(max + 4, ty + r); WF32(max, tx + r); WF32(max + 8, tz + r);                        // 004772f4..0047730d
        gx = Tr(g, 0, p2[0], p2[1], p2[2]); gy = Tr(g, 1, p2[0], p2[1], p2[2]); gz = Tr(g, 2, p2[0], p2[1], p2[2]);
        tx = Tr(m, 0, gx, gy, gz); ty = Tr(m, 1, gx, gy, gz); tz = Tr(m, 2, gx, gy, gz);
        float lz = MinKeep(F32(min + 8), tz - r), ly = MinKeep(F32(min + 4), ty - r), lx = MinKeep(F32(min), tx - r);
        WF32(min, lx); WF32(min + 4, ly); WF32(min + 8, lz);                                    // 0047748c..00477495
        float hz = MaxKeep(F32(max + 8), tz + r), hy = MaxKeep(F32(max + 4), ty + r), hx = MaxKeep(F32(max), tx + r);
        WF32(max, hx); WF32(max + 4, hy); WF32(max + 8, hz);                                    // 004774c8..004774d1
    }

    /// <summary>The OBB corner signs (t6mp 00d67a10, 8 x 16 bytes; t6zm 00d5d8d0, equal).</summary>
    static readonly float[] s_obbCorners =
        [1, 1, 1, 1, 1, -1, 1, -1, 1, 1, -1, -1, -1, 1, 1, -1, 1, -1, -1, -1, 1, -1, -1, -1];

    // ===== t6mp 00554470: gjk_obb_t's box: the eight corners (dims +0x50 times the signs) through frame * xform (+0x60) [00407f70] =====
    void gjk_obb_calc_aabb(uint geom, ReadOnlySpan<float> m, uint min, uint max)
    {
        Span<float> xf = stackalloc float[16], mm = stackalloc float[16];
        ReadMat(geom + 0x60, xf);
        phys_full_multiply_mat(mm, m, xf);                                                      // 00554489 004d5370
        float dx = F32(geom + 0x50), dy = F32(geom + 0x54), dz = F32(geom + 0x58);
        for (int k = 0; k < 8; ++k)
        {
            float cx = dx * s_obbCorners[k * 3], cy = dy * s_obbCorners[k * 3 + 1], cz = dz * s_obbCorners[k * 3 + 2];
            float x = Tr(mm, 0, cx, cy, cz), y = Tr(mm, 1, cx, cy, cz), z = Tr(mm, 2, cx, cy, cz);
            if (k == 0)
            {
                WF32(min + 4, y); WF32(min, x); WF32(min + 8, z);                               // 00554553..00554564
                WF32(max, x);                                                                   // 00554569
                Copy87(max + 4, min + 4);                                                       // 0055456d
                Copy87(max + 8, min + 8);                                                       // 00554576
                continue;
            }
            float lz = MinKeep(F32(min + 8), z), ly = MinKeep(F32(min + 4), y), lx = MinKeep(F32(min), x);
            WF32(min, lx); WF32(min + 4, ly); WF32(min + 8, lz);                                // 00554664..0055466d
            float hz = MaxKeep(F32(max + 8), z), hy = MaxKeep(F32(max + 4), y), hx = MaxKeep(F32(max), x);
            WF32(max, hx); WF32(max + 4, hy); WF32(max + 8, hz);                                // 0055469b..005546a4
        }
    }

    // ===== t6mp 006dd180: gjk_polygon_cylinder_t's box [00562cc0] =====
    // Along the frame's z row: the polygon radius (+0x60) disc's extents sqrt(1 - z_c^2) style (sqrtss of the other two squares),
    // plus the half height (+0x68) both ways; then the center (+0x50) through the frame, grown by the geom radius (+0x6c).
    void gjk_polygon_cylinder_calc_aabb(uint geom, ReadOnlySpan<float> m, uint min, uint max)
    {
        float zx = m[8], zy = m[9], zz = m[10];
        float r = F32(geom + 0x60);
        float sy = zy * zy, sz = zz * zz, sx = zx * zx;                                         // 006dd1a4..006dd1b3
        float ex = MathF.Sqrt(sz + sy) * r, ez = MathF.Sqrt(sy + sx) * r, ey = MathF.Sqrt(sz + sx) * r;
        WF32(max, ex); WF32(max + 8, ez); WF32(max + 4, ey);                                    // 006dd1ce..006dd1e3
        float nx = Neg(ex), ny = Neg(ey), nz = Neg(ez);
        WF32(min, nx); WF32(min + 4, ny); WF32(min + 8, nz);                                    // 006dd1fc..006dd20b
        float hh = F32(geom + 0x68), nh = Neg(hh);
        float bx = zx * hh, by = zy * hh, bz = zz * hh;                                         // 006dd224..006dd241
        float ax = zx * nh, ay = zy * nh, az = zz * nh;                                         // 006dd248..006dd253
        float mz = az >= bz ? bz : az, my = ay >= by ? by : ay, mx = ax >= bx ? bx : ax;        // 006dd24c..006dd283 (comiss a, b)
        WF32(min, mx + nx); WF32(min + 4, ny + my); WF32(min + 8, nz + mz);                     // 006dd286..006dd29f
        float hz = bz >= az ? bz : az, hy = by >= ay ? by : ay, hx = bx >= ax ? bx : ax;        // 006dd283..006dd2c5 (comiss b, a)
        WF32(max, F32(max) + hx); WF32(max + 4, F32(max + 4) + hy); WF32(max + 8, F32(max + 8) + hz);   // 006dd2c5..006dd2e8
        float cx = F32(geom + 0x50), cy = F32(geom + 0x54), cz = F32(geom + 0x58);
        float px = Tr(m, 0, cx, cy, cz), py = Tr(m, 1, cx, cy, cz), pz = Tr(m, 2, cx, cy, cz);
        float gr = F32(geom + 0x6c);
        WF32(min, (F32(min) + px) - gr); WF32(min + 4, (py + F32(min + 4)) - gr); WF32(min + 8, (F32(min + 8) + pz) - gr);   // 006dd3a4..006dd3cd
        WF32(max, (F32(max) + px) + gr); WF32(max + 4, (py + F32(max + 4)) + gr); WF32(max + 8, (F32(max + 8) + pz) + gr);   // 006dd3d2..006dd3fd
    }

    // ===== t6mp 0066c830: create_broad_phase_info(body, collision flags) [006c84e0] =====
    // More than one shape: a broad_phase_group (flags 2) heading one info (0x241) per shape; else one info (0x201) of the first
    // shape (its collision bit 1 cleared for a user rigid body, body flag 0x20). Linked on g_list_bpb (flag 0x20) and put in the
    // sweep and prune.
    void create_broad_phase_info(uint rb, uint collisionFlags)
    {
        uint ud = U32(rb + RbUserData);
        uint bpm = G_BPM;
        uint bp;
        if ((int)U32(ud + UdGeomCount) > 1)                                                     // 0066c83e
        {
            uint group = FreeListAdd(bpm + BpmGroups, BroadPhaseGroupNodeSize, 0x10);           // 0066c84c 00a037f0
            if (group == 0)
                throw new T6GameTrap(0x0066c855, "create_broad_phase_info: no memory for a broad_phase_group (retail writes through null)");
            W32(group + 0x50, 0); W32(group + 0x54, 0); W32(group + 0x58, 0); W32(group + 0x5c, 0);
            W32(group + 0x3c, 0); W32(group + 0x34, 0); W32(group + 0x40, 0);
            W32(group + 0x30, 2);
            W32(group + 0x44, 0); W32(group + 0x48, 0);
            for (uint geom = U32(ud + UdGeomList); geom != 0; geom = U32(geom + GjkNextGeom))   // 0066c877..0066c8e9
            {
                uint info = NewBroadPhaseInfo(0x0066c885);
                W32(info + 0x54, rb + 0x30);
                W32(info + 0x58, ud + UdM2W);
                W32(info + 0x64, U32(geom + GjkGeomId));
                W32(info + 0x34, 0);
                W32(info + 0x44, collisionFlags);
                W32(info + 0x48, 0);
                W32(info + 0x3c, 0);
                W32(info + 0x50, rb);
                W32(info + 0x5c, ud + UdCg2Rb);
                W32(info + 0x60, geom);
                W32(info + 0x68, 0x20);
                W32(info + 0x40, 0);
                W32(info + 0x30, 0x241);
                W32(info + 0x34, U32(group + 0x50));                                            // 0066c8cc
                W32(group + 0x54, U32(group + 0x54) + 1);
                W32(group + 0x50, info);
                W32(group + 0x44, U32(group + 0x44) | U32(info + 0x44));
                W32(group + 0x48, U32(group + 0x48) | U32(info + 0x48));
            }
            W32(ud + UdBroadPhase, group);                                                      // 0066c8ef
        }
        else
        {
            uint geom = U32(ud + UdGeomList);                                                   // 0066c8f9
            uint info = NewBroadPhaseInfo(0x0066c901);
            if (geom == 0)
                throw new T6GameTrap(0x0066c901, "create_broad_phase_info of a body without shapes reads through null");
            W32(info + 0x54, rb + 0x30);
            W32(info + 0x58, ud + UdM2W);
            W32(info + 0x64, U32(geom + GjkGeomId));
            W32(info + 0x34, 0);
            W32(info + 0x3c, 0);
            W32(info + 0x50, rb);
            W32(info + 0x5c, ud + UdCg2Rb);
            W32(info + 0x60, geom);
            W32(info + 0x30, 0x201);
            W32(info + 0x68, 0x20);
            W32(info + 0x40, 0);
            W32(info + 0x44, collisionFlags);
            W32(info + 0x48, 0);
            W32(ud + UdBroadPhase, info);                                                       // 0066c942
            if ((U32(rb + RbFlags) & 0x20) != 0)                                                // 0066c948
                W32(info + 0x44, U32(info + 0x44) & 0xfffffffe);
        }
        bp = U32(ud + UdBroadPhase);
        if ((U32(bp + 0x30) & 0x20) == 0)                                                       // 0066c95b
        {
            W32(bp + 0x34, U32(bpm + BpmListBpb));
            W32(bpm + BpmListBpbCount, U32(bpm + BpmListBpbCount) + 1);
            W32(bpm + BpmListBpb, bp);
            W32(bp + 0x30, U32(bp + 0x30) | 0x20);
        }
        sweep_and_prune_insert(g_axis_aligned_sweep_and_prune, bp);                             // 0066c97e 00a033e0
    }

    uint NewBroadPhaseInfo(uint at)
    {
        uint info = FreeListAdd(G_BPM + BpmInfos, BroadPhaseInfoNodeSize, 0x10);                // 00a03670
        if (info == 0)
            throw new T6GameTrap(at, "create_broad_phase_info: no memory for a broad_phase_info (retail writes through null)");
        return info;
    }

    // ===== t6mp 00a04a60: axis_aligned_sweep_and_prune::insert(bp) [00a01100] =====
    // A node (PMM_ALLOC(0x7c, 4), the sap's count + 1) with a min / max endpoint pair per axis (+4 / +0x18, +0x2c / +0x40,
    // +0x54 / +0x68: {node, 0 / 1}, the min's next the max), pushed at the head of the axis lists (+4, +8, +0xc).
    void sweep_and_prune_insert(uint sap, uint bp)
    {
        uint node = PMM_ALLOC(SapNodeSize, 4);                                                  // 00a04a6a
        if (node == 0)
            throw new T6GameTrap(0x00a04a85, "axis_aligned_sweep_and_prune::insert: no memory for a node (retail writes through null)");
        W32(sap, U32(sap) + 1);                                                                 // 00a04a7b
        W32(node, bp);
        for (uint axis = 0; axis < 3; ++axis)
        {
            uint lo = node + 4 + axis * 0x28, hi = lo + 0x14;
            W32(lo, node); W32(lo + 4, 0);
            W32(hi + 4, 1); W32(hi, node);
            W32(lo + 0x10, hi);
            W32(hi + 0x10, U32(sap + 4 + axis * 4));
            W32(sap + 4 + axis * 4, lo);
        }
        W32(bp + 0x3c, node);                                                                   // 00a04aeb
    }

    // ===== t6mp 00a04b70: axis_aligned_sweep_and_prune::remove(bp) [00a01210] =====
    // The node's active pairs (+0x1c / +0x20 / +0x24 lists, 00a04b00), its endpoints (at most two per axis list), the node.
    void sweep_and_prune_remove(uint sap, uint bp)
    {
        uint node = U32(bp + 0x3c);
        if (node == 0)
            return;
        for (uint l = 0x1c; l <= 0x24; l += 4)
            sweep_and_prune_remove_pairs(sap, sap + l, node);                                   // 00a04b89..00a04ba1 00a04b00
        for (uint l = 4; l <= 0xc; l += 4)                                                      // 00a04ba6..00a04c18
        {
            uint link = sap + l;
            int removed = 0;
            for (uint e = U32(link); e != 0 && removed < 2; e = U32(link))
            {
                if (U32(e) == node)
                {
                    W32(link, U32(e + 0x10));
                    ++removed;
                }
                else
                    link = e + 0x10;
            }
        }
        W32(sap, U32(sap) - 1);                                                                 // 00a04c1e
        PMM_FREE(node, SapNodeSize, 4);
        W32(bp + 0x3c, 0);                                                                      // 00a04c2d
    }

    // ===== t6mp 00a04b00: the pairs of a node removed from one active pair list [00a011a0] =====
    // pair {a +0, b +4, next +8, gjk cache +0xc}: unlinked; its cache (G_BPM +0x28 count - 1, PMM_FREE 0x90 / 0x10); the sap's
    // pair count (+0x14) - 1; PMM_FREE(pair, 0x10, 4).
    void sweep_and_prune_remove_pairs(uint sap, uint head, uint node)
    {
        uint link = head;
        for (uint pair = U32(link); pair != 0; pair = U32(link))
        {
            if (U32(pair) != node && U32(pair + 4) != node)
            {
                link = pair + 8;
                continue;
            }
            W32(link, U32(pair + 8));
            uint cache = U32(pair + 0xc);
            if (cache != 0)
            {
                W32(G_BPM + BpmGjkCacheCount, U32(G_BPM + BpmGjkCacheCount) - 1);
                PMM_FREE(cache, 0x90, 0x10);
            }
            W32(sap + 0x14, U32(sap + 0x14) - 1);
            PMM_FREE(pair, 0x10, 4);
        }
    }

    // ===== t6mp 0050aeb0 (and the head of 00a036b0 / 00a03830): unlink from g_list_bpb (flag 0x20) [00667000] =====
    void broad_phase_unlink_bpb(uint bp)
    {
        if ((U32(bp + 0x30) & 0x20) == 0)
            return;
        uint bpm = G_BPM;
        uint link = bpm + BpmListBpb;
        uint e = U32(link);
        while (e != bp)
        {
            if (e == 0)
                throw new T6GameTrap(0x0050aed3, "g_list_bpb does not hold the broad phase info (retail reads through null)");
            link = e + 0x34;
            e = U32(link);
        }
        W32(link, U32(e + 0x34));
        W32(bpm + BpmListBpbCount, U32(bpm + BpmListBpbCount) - 1);
        W32(bp + 0x30, U32(bp + 0x30) & 0xffffffdf);
        W32(bp + 0x34, 0);
    }

    // ===== t6mp 004cbea0: destroy_broad_phase_info(body) [005e3dd0] =====
    void destroy_broad_phase_info(uint rb)
    {
        uint ud = U32(rb + RbUserData);
        uint bp = U32(ud + UdBroadPhase);
        if (bp == 0)
            return;
        sweep_and_prune_remove(g_axis_aligned_sweep_and_prune, bp);                            // 004cbeb6 00a03400
        broad_phase_unlink_bpb(U32(ud + UdBroadPhase));                                         // 004cbec2 0050aeb0
        bp = U32(ud + UdBroadPhase);
        if ((U32(bp + 0x30) & 1) != 0)                                                          // 004cbed0
        {
            // 00a036b0: unlink (again), remove (again: no node), the info list's count - 1, the node freed.
            broad_phase_unlink_bpb(bp);
            sweep_and_prune_remove(g_axis_aligned_sweep_and_prune, bp);
            W32(G_BPM + BpmInfos + 8, U32(G_BPM + BpmInfos + 8) - 1);
            FreeListRemove(bp - ListNodeData, BroadPhaseInfoNodeSize, 0x10);
        }
        else
        {
            // 00a03730: every info of the group (+0x50, next +0x34) freed; 00a03830: the group.
            for (uint info = U32(bp + 0x50); info != 0;)
            {
                uint next = U32(info + 0x34);
                W32(G_BPM + BpmInfos + 8, U32(G_BPM + BpmInfos + 8) - 1);
                FreeListRemove(info - ListNodeData, BroadPhaseInfoNodeSize, 0x10);
                info = next;
            }
            broad_phase_unlink_bpb(bp);
            sweep_and_prune_remove(g_axis_aligned_sweep_and_prune, bp);
            W32(G_BPM + BpmGroups + 8, U32(G_BPM + BpmGroups + 8) - 1);
            FreeListRemove(bp - ListNodeData, BroadPhaseGroupNodeSize, 0x10);
        }
        W32(ud + UdBroadPhase, 0);                                                              // 004cbedf / 004cbf03
    }

    // ===== t6mp 00a09660: a wheel constraint's body released (m_flags &= ~1 at +0xb0, body2 +4 = 0) [00a05d10] =====
    void wheel_constraint_release(uint c)
    {
        W32(c + 0xb0, U32(c + 0xb0) & 0xfffffffe);
        W32(c + 4, 0);
    }

    // ===== t6mp 004c7d60: fixup_wheel_constraints(body) [004f5590] =====
    void fixup_wheel_constraints(uint rb)
    {
        uint list = g_physics_system + SysWheels;
        for (uint node = U32(list + 4); node != list; node = U32(node + 4))
        {
            uint c = node + ListNodeData;
            if (U32(c + 4) == rb)
                wheel_constraint_release(c);
        }
    }

    /// <summary>The constraint lists phys_sys 00a068a0 walks after 00a05800 (list, constraint offset in the node, node size,
    /// alignment), in its order; the contact list (+0x19c) comes last.</summary>
    static readonly (uint List, uint Data, uint Size, uint Align)[] s_constraintLists =
    [
        (0x1a8, 0x10, 0x60, 0x10), (0x1b4, 0x10, 0xe0, 0x10), (0x1c0, 0x10, 0x70, 0x10), (0x1cc, 0x10, 0x130, 0x10),
        (0x1d8, 0x10, 0xe0, 0x10), (0x1fc, 0x10, 0xd0, 0x10), (0x208, 0x10, 0xc0, 0x10), (0x1e4, 8, 0x3c, 4),
        (0x1f0, 0x10, 0x90, 0x10),
    ];

    // ===== t6mp 00a068a0: every constraint of a body destroyed [00a02f90] =====
    // 00a05800: the wheel constraints whose body2 is the body released; then each constraint list: a constraint whose body1
    // (+0) or body2 (+4) is the body is unlinked (count - 1) and freed; a contact constraint also leaves the contact search tree.
    void phys_sys_destroy_constraints(uint rb)
    {
        uint wheels = g_physics_system + SysWheels;                                             // 00a05800
        for (uint node = U32(wheels + 4); node != wheels;)
        {
            if (U32(node + 0x14) == rb)
                wheel_constraint_release(node + ListNodeData);                                  // the same node is looked at again
            else
                node = U32(node + 4);
        }
        foreach ((uint l, uint data, uint size, uint align) in s_constraintLists)
            DestroyConstraintsOf(g_physics_system + l, data, size, align, rb, 0);
        DestroyConstraintsOf(g_physics_system + SysContacts, 8, 0x34, 4, rb, 0x00a06cb8);
    }

    void DestroyConstraintsOf(uint list, uint data, uint size, uint align, uint rb, uint contactTrap)
    {
        for (uint node = U32(list + 4); node != list;)
        {
            uint c = node + data;
            uint b1 = U32(c), b2 = U32(c + 4);
            if ((b1 == 0 || b1 != rb) && (b2 == 0 || b2 != rb))
            {
                node = U32(node + 4);
                continue;
            }
            if (contactTrap != 0)
                throw new T6GameTrap(contactTrap, "phys_sys::destroy of a body with a contact constraint: the contact search tree removal (00a12b30 / 00a12b50) is not ported (PHYS-SOLVE)");
            uint next = U32(node + 4);
            W32(list + 8, U32(list + 8) - 1);
            FreeListRemove(node, size, align);
            node = next;
        }
    }

    // ===== t6mp 00a071f0: phys_sys::destroy(rigid_body) [00a038e0] =====
    void phys_sys_destroy(uint rb)
    {
        phys_sys_destroy_constraints(rb);                                                       // 00a071f6 00a068a0
        if (rb == 0)
            return;
        W32(g_physics_system + SysRigidBodies + 8, U32(g_physics_system + SysRigidBodies + 8) - 1);
        FreeListRemove(rb - ListNodeData, RigidBodyNodeSize, 0x10);
    }

    // ===== t6mp 00a07230: phys_sys::destroy(user_rigid_body) [00a03920] =====
    void phys_sys_destroy_user(uint rb)
    {
        phys_sys_destroy_constraints(rb);
        if (rb == 0)
            return;
        W32(g_physics_system + SysUserRigidBodies + 8, U32(g_physics_system + SysUserRigidBodies + 8) - 1);
        FreeListRemove(rb - ListNodeData, UserRigidBodyNodeSize, 0x10);
    }

    // ===== t6mp 004f3460: one gjk shape destroyed (by get_type: its pool count - 1, the base vtable, PMM_FREE) [0058c5c0] =====
    void gjk_geom_destroy(uint geom)
    {
        int type = GjkGeomType(geom);
        switch (type)
        {
            case 1: --aabb_pool_count; break;
            case 2: --brush_pool_count; break;
            case 3: --partition_pool_count; break;
            case 4: --double_sphere_pool_count; break;
            case 5: --cylinder_pool_count; break;
            case 6: --obb_pool_count; break;
            case 7: --polygon_cylinder_pool_count; break;
            default: return;
        }
        W32(geom, GjkBaseVftable);
        PMM_FREE(geom, GjkGeomSize(type), 0x10);
    }

    // ===== t6mp 00543820: Phys_ObjDestroy(id) [0057b6b0] =====
    // Under critical section 3: the refcount (word +0xda) - 1; at 0: the wheel constraints on the body released, the broad
    // phase info destroyed, the body destroyed (a user rigid body, flag 0x20, also leaves physGlob.userRigidBodies), the shapes
    // destroyed one by one, the user data unlinked and freed.
    public void Phys_ObjDestroy(uint id)
    {
        Sys_EnterCriticalSection(CRITSECT_PHYSICS);                                             // 00543823
        ushort refCount = (ushort)(U16(id + UdRefCount) + 0xffff);                              // 00543834 add word
        W16Full(id + UdRefCount, refCount);
        if (refCount != 0)
        {
            Sys_LeaveCriticalSection(CRITSECT_PHYSICS);                                         // 00543846
            return;
        }
        fixup_wheel_constraints(U32(id + UdBody));                                              // 0054384e 004c7d60
        destroy_broad_phase_info(U32(id + UdBody));                                             // 00543856 004cbea0
        uint rb = U32(id + UdBody);
        if ((U32(rb + RbFlags) & 0x20) != 0)                                                    // 00543860
        {
            for (int i = 0; i < UserRigidBodyCount; ++i)                                        // 00543869..00543882
                if (UserRigidBody(i) == id)
                    W32(UserRigidBodies + 4 * (uint)i, 0);
            phys_sys_destroy_user(U32(id + UdBody));                                            // 00543887 00a07230
        }
        else
            phys_sys_destroy(rb);                                                               // 00543897 00a071f0
        W32(id + UdBody, 0);                                                                    // 005438a9
        for (uint geom = U32(id + UdGeomList); geom != 0;)                                      // 005438af..005438d0
        {
            uint next = U32(geom + GjkNextGeom);
            gjk_geom_destroy(geom);                                                             // 005438c4 004f3460
            geom = next;
        }
        W32(id + UdGeomList, 0);                                                                // 005438d9
        W32(id + UdGeomCount, 0);                                                               // 005438e0
        PhysObjUserData_Remove(id);                                                             // 005438ec..00543908
        Sys_LeaveCriticalSection(CRITSECT_PHYSICS);                                             // 00543919
    }

    // ===== t6mp 00642e90: Phys_ObjGetPosition(id, position, quat) [00480230] =====
    // 0059a9e0: the position (m2w w row) and the axis (m2w rows) as x87 copies; AxisToQuat (005de290) of the axis.
    public void Phys_ObjGetPosition(uint id, Span<float> position, Span<float> quat)
    {
        Span<float> axis = stackalloc float[9];
        for (uint c = 0; c < 3; ++c)
        {
            position[(int)c] = X87(F32(id + UdM2W + 0x30 + 4 * c));                             // 0059a9e4..0059a9ff
            axis[(int)c] = X87(F32(id + UdM2W + 4 * c));                                        // 0059aa06..0059aa3b
            axis[3 + (int)c] = X87(F32(id + UdM2W + 0x10 + 4 * c));
            axis[6 + (int)c] = X87(F32(id + UdM2W + 0x20 + 4 * c));
        }
        T6.Content.Gsc.GscBuiltinsCommon.AxisToQuat(axis, quat);                                // 00642eb0 005de290
    }

    // ===== t6mp 00685130: Phys_ObjGetVelocities(id, translational, angular) [00565190]: x87 copies of +0xa4 / +0xb0 =====
    public void Phys_ObjGetVelocities(uint id, Span<float> translational, Span<float> angular)
    {
        for (uint c = 0; c < 3; ++c)
        {
            translational[(int)c] = X87(F32(id + UdVelocity + 4 * c));
            angular[(int)c] = X87(F32(id + UdAngularVelocity + 4 * c));
        }
    }

    // ===== t6mp 00513ff0: Phys_ObjIsAsleep(id) [0063cd30] =====
    // The body's flags & 0x84 (asleep / frozen), or -10000 (c454f0) > its position z (comiss: a NaN z is awake).
    public bool Phys_ObjIsAsleep(uint id)
    {
        uint rb = U32(id + UdBody);
        if ((U32(rb + RbFlags) & 0x84) != 0)
            return true;
        return -10000.0f > F32(rb + 0x68);
    }

    /// <summary>004be6e2: PhysObjUserData +0xd8, the launch serial the cgame's body last applied (a word).</summary>
    public void PhysObj_SetAppliedLaunch(uint id, ushort count) => W16Full(id + UdAppliedLaunch, count);
}
