using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// SRV-PHYS / PHYS-STEP (Docs/Status/P-12.md plan item 6): stepping the process's one physics world. t6mp addresses, t6zm
// twins in brackets; every routine below is instruction-identical to its twin once addresses are masked (whole function, every
// direct callee followed: build/t6-PHYS-STEP-20261011/twin_walk.log, 123 functions), and the constants behind them are equal
// (const_cmp.log: only address-valued words differ -- imports, list self-pointers, CRT pointer tables).
//
//   Phys_RunToTime                         00551c90 [004fe0b0]  delta clamp 1..100 ms, * 0.001, UpdateRigidBody, Ragdoll / XDoll
//   UpdateRigidBody                        006c3cd0 [005bf220]  gravity change, cache impulses, Nitrous, frame advance, snapshots
//   Phys_AddCacheImpulses                  006c9b00 [005eceb0]
//   NitrousVehicle prolog / debug / epilog 004be880 / 006ff250 / 00403a80  over g_rb_vehicle_list (00d67eb8)
//   Phys_BodyGrabSnapshotNitrous           008e9de0 [008e8520]  m2w, velocities, drags, the impact eligibility (0063a300)
//   process_destructible_hits / dynent     00431ba0 / 0068c710
//   auto_rigid_body::update                0061ad70 (the list head 02be28d4)
//   Ragdoll_Update / XDoll_Update          005ce750 / 0051ce90
//   phys_sys::phys_frame_advance           00a05680 -> physics_system::frame_advance 00a0dd50 [00a01d70 -> 00a0a400]
//   physics_system::time_step              00a0d7f0             rbint::collision_prolog 00a0a640 (GPhysBody.cs), the collision
//                                                               callback, solver_priority_sort 00a0e0a0, generate_partitions_and_stuff
//                                                               00a0c7f0, constraint_solver_process 00a14d10, the buffer swap
//   rigid_body_island_qsort / IPN_merge    00a0c680 / 00a0c620
//   phys_jq_constraint_solver job          00a150b0             (table 010518e8) -> execute_constraint_solver 00a18940
//   pulse_sum_constraint_solver::solve_constraints 00a180a0, solve_iterative 00a14db0
//   nuge::tensor_transform_principle       00a13180;  phys_multiply 006b30f0;  phys_multiply_mat 00614930
//   rbint::euler_integrate_velocity        00a169c0;  rbint::add_vel 00a134a0;  rbint::euler_integrate_pos 00a16f30
//   make_rotate                            006bfc40;  orthonormalize 00a12db0;  rbint::update_stability 00a13580
//   phys_transient_allocator resize / reset / reset_to_state  00a0e380 / 00a0e3e0 / 00a0e430
//   PhysicsSystem_Update (the cgame owner) 00652260 [006ea5d0]  T6ClientConnection.PhysicsSystemUpdate
//
// Float semantics (as GPhysBody.cs): SSE scalar ops are C# float ops; x87 arithmetic runs at the CRT's 53-bit precision, so a
// chain kept on the x87 stack is double arithmetic rounded once at its fstp m32 (a single two-operand op on floats rounded at
// once equals the float op); fld / fstp copies quiet a signalling NaN (X87). The x87 stack keeps the 15-bit exponent: chains
// that overflow / underflow double are not modelled (finite physics ranges never reach them).
//
// The collision boundary (the next tasks PHYS-BROAD .. PHYS-SOLVE-b): physics_system::time_step calls m_collision_callback
// (Phys_CollisionCallback 00480dd0: the broad phase 006c62b0 / 00a03e10 -- every broad phase info's collision_prolog with
// calc_largest_vel_sq --, the GJK narrow phase jobs and contact constraints, the impact effects 004fa2c0, 00a02550). It is
// PORT-OMITTED here: the call is skipped (CollisionCallbacksSkipped counts it) and no contact exists, so every body is an
// island of its own and integrates in free flight. Retail control flow is kept around it; anything that can only exist
// after it (contact / joint constraints, pulse_sum lists, user rigid bodies, queued hits) is a loud trap naming its address.
// Consequence to remove with PHYS-BROAD: rigid_body::m_largest_vel_sq (+0x118) is only ever raised by calc_largest_vel_sq
// inside that callback, so it stays 0 and rbint::update_stability marks a free-falling body stable (flag 4) after 1 s of
// stepping; Phys_ObjIsAsleep then reports it asleep (G_CalcEntityPhysicsPositions destroys it and notifies "stationary").
//
// Threads: retail runs the solver islands as jobs (jq, at most 6 workers sharing an island counter, 034387d0); the port
// runs one worker inline, which takes every island in the array's order (the order one worker takes in retail). The
// transient allocators take 0x4000-byte blocks from the world's slot pool (0x4000 / 4) exactly as retail's do.
// ============================================================================

internal sealed partial class T6PhysWorld
{
    // ---- globals of the stepping (t6mp addresses) ----
    /// <summary>gravityChange (02c02e2a): re-applies phys_gravity_dir * phys_gravity to every body. Nothing in t6mp sets it
    /// (only UpdateRigidBody reads and clears it); kept for the arm.</summary>
    public bool gravityChange;
    /// <summary>The cached impulse count (02c02e30, entries 02be2c28 x 0x1c). Nothing in t6mp ever raises it.</summary>
    public int cacheImpulseCount;
    /// <summary>The queued destructible / dynent hits (02be2a34 / 02be2a30), raised by the collision callback only.</summary>
    public int destructibleHitCount, dynentHitCount;
    /// <summary>auto_rigid_body list head (02be28d4).</summary>
    public uint autoRigidBodyHead;
    /// <summary>g_rb_vehicle_list (00d67eb8) and the ragdoll body list (00d67ec4): no producer in the port.</summary>
    public int nitrousVehicleCount, ragdollBodyCount;
    /// <summary>XDoll_Update's time accumulator (02c129c4).</summary>
    public int xdollTime;
    /// <summary>constraint_solver_process' shared island counter (034387d0).</summary>
    public int constraintSolverIslandIndex;
    /// <summary>The jq batch of the solver job (03438610 module, 03438614 input, 03438620 the worker count).</summary>
    public uint jqBatchModule, jqBatchInput;
    public int jqBatchCount;
    /// <summary>PORT-OMITTED collision callbacks (Phys_CollisionCallback 00480dd0) skipped by time_step.</summary>
    public int CollisionCallbacksSkipped;
    /// <summary>The `dedicated` dvar (retail's handle 02562bc0); null reads 0.</summary>
    public Dvar? dedicated;

    /// <summary>CL_IsLocalClientActive (005630f0): clientUIActives[lcn].flags & 1.</summary>
    internal Func<int, bool> CL_IsLocalClientActive = static _ => false;
    /// <summary>cgArray->refdef.vieworg (cg +0x4d8c4), read by the impact eligibility for an active local client.</summary>
    internal Func<Vector3>? CgRefdefVieworg;
    /// <summary>demo.state == DEMO_STATE_PLAYING (00510790).</summary>
    internal Func<bool> Demo_IsPlaying = static () => false;

    /// <summary>The process globals the stepping reads besides the world: the `dedicated` dvar, the local client's
    /// clientUIActive flag, cgArray's view origin and the demo state (the client host is the port's process).</summary>
    void BindProcessGlobals(LuiCodHost host)
    {
        dedicated = host.Dvars.Dvar_FindVar("dedicated");
        var engine = host.Engine;
        CL_IsLocalClientActive = lcn => lcn == 0 && (engine.clientUIActiveFlags & 1) != 0;
        CgRefdefVieworg = () => engine.cgArray is { } cg
            ? new Vector3(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2])
            : throw new T6GameTrap(0x0063a35f, "the impact eligibility reads cgArray, which the active local client does not have");
        Demo_IsPlaying = () => engine.demoPlaying;
    }

    const uint SysUserRigidBodiesList = 0x184, SysIslands = 0x244, SysIslandCount = 0x248, SysContactCount = 0x1a4;
    const uint SysContactBuffer1 = 0x214, SysContactBuffer2 = 0x22c, SysContactHighWater = 0x250;
    public const uint JqConstraintSolverTable = 0x010518e8;
    const uint ConstraintSolverCounterAddress = 0x034387d0;

    // rigid_body
    const uint RbLastPosition = 0, RbMovedVec = 0x10, RbSmallestLambda = 0x20, RbMat = 0x30, RbInvInertia = 0x70,
        RbGravity = 0x80, RbTVel = 0x90, RbAVel = 0xa0, RbLastTVel = 0xb0, RbLastAVel = 0xc0, RbForceSum = 0xd0,
        RbTorqueSum = 0xe0, RbMaxAVel = 0xf4, RbMaxDeltaT = 0xf8, RbTick = 0x100, RbNode = 0x104, RbContactCount = 0x10c,
        RbStableMinContactCount = 0x110, RbStableEnergyTime = 0x114, RbLargestVelSq = 0x118, RbTDrag = 0x11c, RbADrag = 0x120,
        RbPartitionLists = 0x128, RbPartitionHead = 0x150, RbPartitionTail = 0x154, RbPartitionNext = 0x158, RbPartitionSize = 0x15c;
    // pulse_sum_node (0x80, 16-aligned in the solver's transient memory)
    const uint NodeNext = 0, NodeWorldInvInertia = 0x10, NodeTVel = 0x50, NodeAVel = 0x60, NodeInvMass = 0x70, NodeRb = 0x74;

    /// <summary>The constraint lists of the physics system (generate_partitions_and_stuff's merge order, its loop address).</summary>
    static readonly (uint List, uint At, string Name)[] s_partitionConstraintLists =
    [
        (0x1a8, 0x00a0c8c0, "point"), (0x1b4, 0x00a0c940, "hinge"), (0x1c0, 0x00a0ca59, "distance"), (0x1cc, 0x00a0cb8e, "ragdoll"),
        (0x1d8, 0x00a0ccbe, "wheel"), (0x1fc, 0x00a0ce0e, "angular actuator"), (0x208, 0x00a0cf3e, "upright"),
        (0x1e4, 0x00a0d06e, "custom orientation"), (0x1f0, 0x00a0d19e, "custom path"), (0x19c, 0x00a0d2ce, "contact"),
    ];

    bool ListEmpty(uint list) => U32(list + 4) == list;

    // ===== t6mp 00551c90: Phys_RunToTime(timeNow) [t6zm 004fe0b0] =====
    // The proftimer (QueryPerformanceCounter stamp, calls, value) and va("Physics update (obj=%d)") leave no state the port
    // keeps. delta = timeNow - timeLastUpdate; timeLastSnapshot = timeLastUpdate. A non-zero delta runs auto_rigid_body::update,
    // then (unless a playing demo is paused or jumping) UpdateRigidBody of the delta clamped to 1..100 ms times 0.001 and
    // timeLastUpdate = timeNow. Ragdoll_Update / XDoll_Update get the (clamped) msec, 0 for no delta.
    public void Phys_RunToTime(int timeNow)
    {
        int msec = timeNow - timeLastUpdate;                                                    // 00551cc0..00551cce
        timeLastSnapshot = timeLastUpdate;                                                      // 00551cd0
        if (msec != 0)                                                                          // 00551cd5
        {
            auto_rigid_body_update();                                                           // 00551cd7 0061ad70
            if (Demo_IsPlaying())                                                               // 00551cdc 00510790
                throw new T6GameTrap(0x00551ce5, "Phys_RunToTime in demo playback: Demo_IsPaused 004403f0 / the jump-time flag 0067f920 are not ported");
            if (msec >= 100)                                                                    // 00551cf7
                msec = 100;
            else if (msec <= 1)                                                                 // 00551d03
                msec = 1;
            UpdateRigidBody(msec * 0.001f);                                                     // 00551d0d..00551d22 cvtsi2ss, mulss c5693c
            timeLastUpdate = timeNow;                                                           // 00551d2a
        }
        Ragdoll_Update(msec);                                                                   // 00551d4e 005ce750
        XDoll_Update(msec);                                                                     // 00551d54 0051ce90
    }

    // ===== t6mp 0061ad70: auto_rigid_body::update =====
    void auto_rigid_body_update()
    {
        if (autoRigidBodyHead != 0)                                                             // 0061ad8a
            throw new T6GameTrap(0x0061ad92, "auto_rigid_body::update with live auto rigid bodies (no producer in the port)");
    }

    // ===== t6mp 005ce750: Ragdoll_Update(msec) =====
    // Gated on Ragdoll_Init's flag, ragdoll_enable and a non-dedicated server; then every body of the ragdoll list (00d67ec4).
    void Ragdoll_Update(int msec)
    {
        if (ragdollBodyCount != 0)
            throw new T6GameTrap(0x005ce795, "Ragdoll_Update with ragdoll bodies (no producer in the port)");
    }

    // ===== t6mp 0051ce90: XDoll_Update(msec) =====
    // The accumulator (02c129c4) += msec; then each of the 128 xdoll slots (02c09dc0, 0x118 each) with a body count: none in
    // the port (no xdoll producer).
    void XDoll_Update(int msec) => xdollTime = unchecked(xdollTime + msec);                    // 0051ce97

    // ===== t6mp 006c3cd0: UpdateRigidBody(delta) [t6zm 005bf220] =====
    public void UpdateRigidBody(float delta)
    {
        Sys_EnterCriticalSection(CRITSECT_PHYSICS_UPDATE);                                      // 006c3cdd
        if (gravityChange)                                                                      // 006c3ce5
        {
            // 006c3cfe 004c44a0 Dvar_GetVec3(phys_gravity_dir): null -> vec3_origin (c82934), else x87 copies.
            Span<float> dir = stackalloc float[3];
            for (int i = 0; i < 3; ++i)
                dir[i] = phys_gravity_dir == null ? 0f : X87(phys_gravity_dir.Current.Vector(i));
            uint list = g_physics_system + SysRigidBodies;
            for (uint node = U32(list + 4); node != list; node = U32(node + 4))                // 006c3d3b..006c3d94
            {
                float g = (float)Dvar_GetFloatX87(phys_gravity, 0x006c3d47);                    // 006c3d47 005be6f0, fstp m32
                uint rb = node + ListNodeData;
                WF32(rb + RbGravity, dir[0] * g);                                               // 006c3d68..006c3d84
                WF32(rb + RbGravity + 4, dir[1] * g);
                WF32(rb + RbGravity + 8, dir[2] * g);
            }
            gravityChange = false;                                                              // 006c3d96
        }
        if (!(0.1f > delta))                                                                    // 006c3d9d comiss c6c0fc, ja
            delta = 0.1f;
        Phys_AddCacheImpulses();                                                                // 006c3db0 006c9b00
        NitrousVehicle_frame_prolog_all_systems(delta);                                         // 006c3dc0 004be880
        phys_frame_advance(delta);                                                              // 006c3dcf 00a05680
        for (uint node = U32(ObjectsNextAddress); node != PhysGlob; node = U32(node + 4))       // 006c3dd4..006c3e05
            Phys_BodyGrabSnapshotNitrous(node + PhysObjUserDataOffset, delta);                  // 006c3df4 008e9de0
        // 006c3e07..006c3e1b: a second walk of the list that does nothing.
        NitrousVehicle_debug_render_all();                                                      // 006c3e1d 006ff250
        NitrousVehicle_frame_epilog_all_systems(delta);                                         // 006c3e2d 00403a80
        process_destructible_hits();                                                            // 006c3e32 00431ba0
        process_dynent_hits();                                                                  // 006c3e37 0068c710
        Sys_LeaveCriticalSection(CRITSECT_PHYSICS_UPDATE);                                      // 006c3e3e 00524a70
    }

    const uint ObjectsNextAddress = PhysGlob + 4;

    // ===== t6mp 006c9b00: Phys_AddCacheImpulses [t6zm 005eceb0] =====
    // Each cached impulse (body, point, impulse) goes to its body (00a0a9b0, scale 1.0); then the count is 0. No t6mp
    // instruction raises the count, so the loop never runs.
    void Phys_AddCacheImpulses()
    {
        if (cacheImpulseCount > 0)                                                              // 006c9b13
            throw new T6GameTrap(0x006c9b20, "Phys_AddCacheImpulses with cached impulses (00a0a9b0 is not ported; nothing in t6mp caches one)");
        cacheImpulseCount = 0;                                                                  // 006c9ba3
    }

    // ===== t6mp 004be880 / 006ff250 / 00403a80: NitrousVehicle frame prolog / debug render / frame epilog over g_rb_vehicle_list =====
    void NitrousVehicle_frame_prolog_all_systems(float delta)
    {
        if (nitrousVehicleCount != 0)
            throw new T6GameTrap(0x004be890, "NitrousVehicle::frame_prolog with Nitrous vehicles (no producer in the port)");
    }

    void NitrousVehicle_debug_render_all()
    {
        if (nitrousVehicleCount != 0)
            throw new T6GameTrap(0x006ff260, "NitrousVehicle::debug_render with Nitrous vehicles (no producer in the port)");
    }

    void NitrousVehicle_frame_epilog_all_systems(float delta)
    {
        if (nitrousVehicleCount != 0)
            throw new T6GameTrap(0x00403a94, "NitrousVehicle::frame_epilog with Nitrous vehicles (no producer in the port)");
    }

    // ===== t6mp 00431ba0 / 0068c710: process_destructible_hits / process_dynent_hits =====
    // Each queued hit is applied, then the count is 0. Only the collision callback queues them.
    void process_destructible_hits()
    {
        if (destructibleHitCount > 0)                                                           // 00431bae
            throw new T6GameTrap(0x00431bc0, "process_destructible_hits with queued hits (the collision callback's, PHYS-NARROW)");
        destructibleHitCount = 0;                                                               // 00431c70
    }

    void process_dynent_hits()
    {
        if (dynentHitCount > 0)                                                                 // 0068c716
            throw new T6GameTrap(0x0068c722, "process_dynent_hits with queued hits (the collision callback's, PHYS-NARROW)");
        dynentHitCount = 0;                                                                     // 0068c7ca
    }

    // ===== t6mp 008e9de0: Phys_BodyGrabSnapshotNitrous(user data, delta) [t6zm 008e8520] =====
    // m2w = rigid body xform * cg2rb; the velocities (x87 copies); for a rigid body (not a user one, flag 0x20): the drags of an
    // object off-view (user data flag 1 clear) doubled, unless +4 is set; the two timers + delta; the impact eligibility.
    void Phys_BodyGrabSnapshotNitrous(uint ud, float delta)
    {
        uint rb = U32(ud + UdBody);
        Span<float> mat = stackalloc float[16], cg2rb = stackalloc float[16], m2w = stackalloc float[16];
        ReadMat(rb + RbMat, mat);
        ReadMat(ud + UdCg2Rb, cg2rb);
        phys_full_multiply_mat(m2w, mat, cg2rb);                                                // 008e9dfd 004d5370
        for (uint r = 0; r < 4; ++r)
            for (uint c = 0; c < 3; ++c)
                WF32(ud + UdM2W + r * 0x10 + c * 4, m2w[(int)(r * 4 + c)]);
        for (uint c = 0; c < 3; ++c)
        {
            Copy87(ud + UdVelocity + 4 * c, rb + RbTVel + 4 * c);                               // 008e9e02..008e9e23
            Copy87(ud + UdAngularVelocity + 4 * c, rb + RbAVel + 4 * c);                        // 008e9e29..008e9e47
        }
        if ((U32(rb + RbFlags) & 0x20) != 0)                                                    // 008e9e4d
            return;
        float scale = (U32(ud + UdFlags) & 1) != 0 ? 1.0f : 2.0f;                               // 008e9e56..008e9e67 (c6bca8 / d30a00)
        if (U32(ud + 4) == 0)                                                                   // 008e9e6f
        {
            WF32(rb + RbTDrag, scale * 0.03f);                                                  // 008e9e78 (c85210)
            WF32(rb + RbADrag, scale * 0.5f);                                                   // 008e9e80 (c85208)
        }
        WF32(ud + UdTimeSinceLastEvent, F32(ud + UdTimeSinceLastEvent) + delta);                // 008e9e98
        WF32(ud + UdTimeSinceLastReeval, F32(ud + UdTimeSinceLastReeval) + delta);              // 008e9eae
        Phys_UpdateImpactEligibility(ud);                                                       // 008e9ec5 0063a300
    }

    // ===== t6mp 0063a300: the impact eligibility of a user data (flag 1: inside phys_impact_distance_cutoff of a view) =====
    // Not on a dedicated server; every 2 s (timeSinceLastReeval, reset): flag 1 when an active local client's view origin is
    // within the cutoff of the body, else cleared.
    void Phys_UpdateImpactEligibility(uint ud)
    {
        if (Dvars.Dvar_GetInt(dedicated) != 0)                                                  // 0063a307 00441060
            return;
        if (!(F32(ud + UdTimeSinceLastReeval) > 2.0f))                                          // 0063a324 comiss c851d8, jbe
            return;
        W32(ud + UdTimeSinceLastReeval, 0);                                                     // 0063a334
        float cutoff = (float)Dvar_GetFloatX87(phys_impact_distance_cutoff, 0x0063a344);        // 0063a344 005be6f0, fstp m32
        for (int lcn = 0; lcn < 1; ++lcn)                                                       // 0063a352..0063a3b4
        {
            if (!CL_IsLocalClientActive(lcn))                                                   // 0063a353 005630f0
                continue;
            Vector3 view = (CgRefdefVieworg ?? throw new T6GameTrap(0x0063a35f, "the impact eligibility needs cgArray (an active local client without a cgame)"))();
            uint rb = U32(ud + UdBody);
            float dx = view.X - F32(rb + RbPosition), dy = view.Y - F32(rb + RbPosition + 4), dz = view.Z - F32(rb + RbPosition + 8);
            float dist = (dy * dy + dx * dx) + dz * dz;                                         // 0063a38d..0063a3a3
            if (cutoff * cutoff > dist)                                                         // 0063a3a7 comiss, ja
            {
                W32(ud + UdFlags, U32(ud + UdFlags) | 1);                                       // 0063a3c1
                return;
            }
        }
        W32(ud + UdFlags, U32(ud + UdFlags) & 0xfffffffe);                                      // 0063a3b6
    }

    // ===== t6mp 00a05680 -> 00a0dd50: phys_sys::phys_frame_advance -> physics_system::frame_advance(delta) [t6zm 00a01d70 -> 00a0a400] =====
    // n = trunc(delta / m_max_delta_t), one more when n * m_max_delta_t (stored as float) < delta; n time steps of delta / n,
    // the last flagged. Around them the user rigid bodies' velocities and the distance / angular actuator constraints' outer
    // updates (no producer in the port: loud traps).
    void phys_frame_advance(float delta)
    {
        uint s = g_physics_system;
        float maxDelta = F32(s + 0xc);
        int n = Ftol2((double)delta / maxDelta);                                                // 00a0dd5e..00a0dd62 fdiv, _ftol2
        float whole = (float)((double)n * maxDelta);                                            // 00a0dd6d..00a0dd74 fild, fmul, fstp m32
        if (whole < delta)                                                                      // 00a0dd78..00a0dd83 (jp: not when >= / unordered)
            ++n;
        float step = (float)((double)delta / n);                                                // 00a0dd8a fidiv, 00a0dd9a fstp
        if (!ListEmpty(s + SysUserRigidBodiesList))                                             // 00a0dd9e
            throw new T6GameTrap(0x00a0ddb0, "frame_advance with user rigid bodies: nuge::calc_velocities 00a0c210 (no producer in the port)");
        if (!ListEmpty(s + 0x1c0))                                                              // 00a0de1a
            throw new T6GameTrap(0x00a0de20, "frame_advance with distance constraints: outer_prolog_update 00a07bf0 (PHYS-SOLVE)");
        if (!ListEmpty(s + 0x1fc))                                                              // 00a0de73
            throw new T6GameTrap(0x00a0de77, "frame_advance with angular actuators: outer_prolog_update 00a07cf0 (PHYS-SOLVE)");
        for (int i = 0; i < n; )                                                                // 00a0def0..00a0df13
        {
            ++i;
            physics_system_time_step(step, i == n);                                             // 00a0df0a 00a0d7f0
        }
        // 00a0df47 / 00a0dfa4: the epilog updates of the same two lists (empty, see above).
    }

    // ===== t6mp 00a0d7f0: physics_system::time_step(outside delta, last step) [t6zm (00a0a400's callee)] =====
    void physics_system_time_step(float delta, bool lastStep)
    {
        uint s = g_physics_system;
        W32(s + SysFlags, U32(s + SysFlags) | 1);                                               // 00a0d800
        W87(s + SysOutsideSubDeltaT, delta);                                                    // 00a0d803 fst
        uint bodies = s + SysRigidBodies;
        for (uint node = U32(bodies + 4); node != bodies; node = U32(node + 4))                // 00a0d807..00a0d82f
            rigid_body_sub_step_pose(node + ListNodeData, delta);                               // 00a0d81f 00a0a640 rbint::collision_prolog
        if (!ListEmpty(s + SysUserRigidBodiesList))                                             // 00a0d83d
            throw new T6GameTrap(0x00a0d843, "time_step with user rigid bodies (no producer in the port)");
        if (U32(s + 8) != 0)                                                                    // 00a0d888..00a0d893 call m_collision_callback
            ++CollisionCallbacksSkipped;                                                        // PORT-OMITTED: Phys_CollisionCallback 00480dd0 (PHYS-BROAD .. PHYS-NARROW)
        W32(s + SysFlags, U32(s + SysFlags) & 0xfffffffe);                                      // 00a0d89b
        if (!ListEmpty(s + SysContacts))                                                        // 00a0d8a4
            throw new T6GameTrap(0x00a0d8a8, "time_step with contact constraints: the stale-contact removal (00a12b30) is PHYS-SOLVE");
        var transient = new TransientAllocator();                                               // 00a0d8ff..00a0d91e
        solver_priority_sort(transient);                                                        // 00a0d922 00a0e0a0
        generate_partitions_and_stuff(transient);                                               // 00a0d92e 00a0c7f0
        constraint_solver_process(transient, delta);                                            // 00a0d947 00a14d10 (tlScratchpadLocked 0342ffc8 around)
        transient_reset(transient);                                                             // 00a0d95a 00a0e3e0
        W32(s + SysIslands, 0);                                                                 // 00a0d963
        W32(s + SysIslandCount, 0);                                                             // 00a0d969
        // 00a0d96f..00a0da08: the user rigid bodies' pose copy (last step) or take_next_step: none (checked above).
        int high = (int)U32(s + SysContactBuffer1 + 0xc);                                       // 00a0da0a
        if ((int)U32(s + SysContactHighWater) > high)
            high = (int)U32(s + SysContactHighWater);
        W32(s + SysContactHighWater, (uint)high);                                               // 00a0da22
        transient_reset_at(s + SysContactBuffer2);                                              // 00a0da28 00a0e3e0
        for (uint i = 0; i < 0x18; i += 4)                                                      // 00a0da2d..00a0dad0: swap the two buffers
        {
            uint a = U32(s + SysContactBuffer1 + i);
            W32(s + SysContactBuffer1 + i, U32(s + SysContactBuffer2 + i));
            W32(s + SysContactBuffer2 + i, a);
        }
    }

    // ===== t6mp 00a0e0a0: physics_system::solver_priority_sort(transient) =====
    // Four or more contact constraints are sorted by priority through a transient array (00a0c740 / 00a0e060).
    void solver_priority_sort(TransientAllocator transient)
    {
        if ((int)U32(g_physics_system + SysContactCount) >= 4)                                  // 00a0e0aa
            throw new T6GameTrap(0x00a0e0b3, "solver_priority_sort of four or more contacts (PHYS-SOLVE)");
    }

    // ===== t6mp 00a0c7f0: physics_system::generate_partitions_and_stuff(transient) =====
    // Every rigid body starts as an island of its own (partition head / tail itself, size 1); constraints would merge islands
    // (none without the collision callback: loud traps); the islands' constraint list heads are cleared; the island array
    // (the bodies with a partition size) is taken from the transient memory and sorted (rigid_body_island_qsort).
    void generate_partitions_and_stuff(TransientAllocator transient)
    {
        uint s = g_physics_system;
        uint env = s + 0x20;
        W32(env + RbFlags, U32(env + RbFlags) & 0xfffffeff);                                    // 00a0c7fc
        W32(env + 0x108, 0);                                                                    // 00a0c802
        W32(env + RbContactCount, 0);                                                           // 00a0c808
        W32(env + RbPartitionHead, 0);                                                          // 00a0c820
        uint users = s + SysUserRigidBodiesList;
        for (uint node = U32(users + 4); node != users; node = U32(node + 4))                  // 00a0c826..00a0c84d
        {
            W32(node + 0x10c, U32(node + 0x10c) & 0xfffffeff);
            W32(node + 0x118, 0);
            W32(node + 0x11c, 0);
            W32(node + 0x160, 0);
        }
        uint bodies = s + SysRigidBodies;
        for (uint node = U32(bodies + 4); node != bodies; node = U32(node + 4))                // 00a0c860..00a0c8a2
        {
            uint rb = node + ListNodeData;
            W32(rb + RbFlags, U32(rb + RbFlags) & 0xfffffeff);
            W32(rb + 0x108, 0);
            W32(rb + RbContactCount, 0);
            W32(rb + RbPartitionHead, rb);
            W32(rb + RbPartitionTail, rb);
            W32(rb + RbPartitionNext, 0);
            W32(rb + RbPartitionSize, 1);
        }
        W32(s + SysIslandCount, U32(bodies + 8));                                               // 00a0c8b6
        foreach ((uint list, uint at, string name) in s_partitionConstraintLists)               // 00a0c8bc..00a0d431: the merges
            if (!ListEmpty(s + list))
                throw new T6GameTrap(at, $"generate_partitions_and_stuff with {name} constraints: the island merge (IPN_merge 00a0c620) is PHYS-SOLVE");
        for (uint node = U32(bodies + 4); node != bodies; node = U32(node + 4))                // 00a0d437..00a0d490
        {
            uint rb = node + ListNodeData;
            if ((int)U32(rb + RbPartitionSize) <= 0)
                continue;
            for (uint o = RbPartitionLists; o <= RbPartitionSize; o += 4)                        // 00a0d44f..00a0d485 (+0x128..+0x15c)
                if (o < RbPartitionHead)
                    W32(rb + o, 0);
        }
        // 00a0d492..00a0d741: each constraint pushed on its island head's list (all lists are empty here).
        int count = (int)U32(s + SysIslandCount);                                               // 00a0d743
        if (count <= 0)
        {
            W32(s + SysIslands, 0);                                                             // 00a0d7e2
            return;
        }
        uint islands = transient_alloc(transient, (uint)count * 4, 4, 0x00a0d78c);              // 00a0d751..00a0d789
        W32(s + SysIslands, islands);                                                           // 00a0d78c
        uint k = 0;
        for (uint node = U32(bodies + 4); node != bodies; node = U32(node + 4))                // 00a0d792..00a0d7c0
        {
            uint rb = node + ListNodeData;
            if ((int)U32(rb + RbPartitionSize) <= 0)
                continue;
            W32(islands + k, rb);
            k += 4;
        }
        rigid_body_island_qsort(islands, count);                                                // 00a0d7d0 00a0c680
    }

    // ===== t6mp 00a0c680: rigid_body_island_qsort(array, count) =====
    // Recursive halves, then an insertion merge: a body with a larger partition size moves before a smaller one.
    void rigid_body_island_qsort(uint array, int count)
    {
        if (count < 3)                                                                          // 00a0c685
        {
            if (count == 2 && (int)U32(U32(array + 4) + RbPartitionSize) > (int)U32(U32(array) + RbPartitionSize))   // 00a0c68a..00a0c6a8
            {
                uint first = U32(array);
                W32(array, U32(array + 4));
                W32(array + 4, first);
            }
            return;
        }
        int half = count / 2;                                                                   // 00a0c6bd..00a0c6c6 (cdq / sar)
        rigid_body_island_qsort(array, half);                                                   // 00a0c6ca
        rigid_body_island_qsort(array + (uint)half * 4, count - half);                          // 00a0c6d8
        uint end = array + (uint)count * 4;
        uint prev = array + (uint)half * 4 - 4;
        for (uint cur = array + (uint)half * 4; cur < end; prev = cur, cur += 4)                // 00a0c6ea..00a0c738
        {
            uint a = U32(cur), b = U32(prev);
            if ((int)U32(a + RbPartitionSize) <= (int)U32(b + RbPartitionSize))                 // 00a0c700 jle: the merge ends
                return;
            W32(prev, a);
            W32(cur, b);
            for (uint p = prev; p > array; p -= 4)                                              // 00a0c706..00a0c72d
            {
                uint x = U32(p), y = U32(p - 4);
                if ((int)U32(x + RbPartitionSize) <= (int)U32(y + RbPartitionSize))
                    break;
                W32(p - 4, x);
                W32(p, y);
            }
        }
    }

    // ===== t6mp 00a14d10: constraint_solver_process(transient, physics system, delta) =====
    // The island counter is cleared and a 0x20-byte job input taken from the transient memory: islands, count, &counter, the
    // system's velocity / position iterations, delta. The jq batch phys_jq_constraint_solver (010518e8) is added with
    // min(count, 6) workers and waited for.
    void constraint_solver_process(TransientAllocator transient, float delta)
    {
        uint s = g_physics_system;
        int count = (int)U32(s + SysIslandCount);                                               // 00a14d17
        uint islands = U32(s + SysIslands);                                                     // 00a14d1d
        if (count > 0)                                                                          // 00a14d23
        {
            constraintSolverIslandIndex = 0;                                                    // 00a14d2c
            uint input = transient_alloc(transient, 0x20, 4, 0x00a14d6d);                       // 00a14d36..00a14d6a
            W32(input, islands);                                                                // 00a14d71
            W32(input + 4, (uint)count);                                                        // 00a14d73
            W32(input + 8, ConstraintSolverCounterAddress);                                     // 00a14d76
            W32(input + 0x14, U32(s + 0x10));                                                   // 00a14d81 m_max_vel_iters
            W32(input + 0x18, U32(s + 0x14));                                                   // 00a14d90 m_max_vel_pos_iters
            W87(input + 0x1c, delta);                                                           // 00a14d87 fstp
            jq_add_batch(JqConstraintSolverTable, input, count);                                // 00a14d93 00a0e4e0
        }
        if (jqBatchCount > 0)                                                                   // 00a14d9c 00a0e4b0 -> 00a0e4c0
            jqBatchCount = 0;                                                                   // 00a0e4c9 (then the wait 0052bc60)
    }

    // ===== t6mp 00a0e4e0: the jq batch add (module, input, count) =====
    // count (at most 6) workers each run the module's job (005001d0 -> 005dfbd0 -> 00441e70). The port runs them inline, in
    // order, on this thread: the first takes every island, the others find the counter spent.
    void jq_add_batch(uint module, uint input, int count)
    {
        if (count == 0)                                                                         // 00a0e4e4
            return;
        if (count > 6)                                                                          // 00a0e4e8
            count = 6;
        jqBatchCount = count;                                                                   // 00a0e4fa
        jqBatchModule = module;                                                                 // 00a0e4ff
        jqBatchInput = input;                                                                   // 00a0e505
        if (module != JqConstraintSolverTable)
            throw new T6GameTrap(0x00a0e517, $"jq batch of module {module:x8}: only phys_jq_constraint_solver is ported");
        for (int worker = 0; worker < count; ++worker)                                          // 00a0e510..00a0e520
            phys_jq_constraint_solver(input);                                                   // 010518f0 -> 00a150b0
    }

    // ===== t6mp 00a150b0: the phys_jq_constraint_solver job =====
    // A pulse_sum_constraint_solver on the job's stack (its transient memory empty, the slot pool not yet looked up): delta, the
    // two iteration counts; then islands by the shared counter until it passes the count.
    void phys_jq_constraint_solver(uint input)
    {
        var solver = new PulseSumConstraintSolver
        {
            OutsideDeltaT = X87(F32(input + 0x1c)),                                             // 00a15153 fld / fstp
            PsysMaxVelIters = (int)U32(input + 0x14),                                           // 00a15159
            PsysMaxVelPosIters = (int)U32(input + 0x18),                                        // 00a15156
        };
        if (U32(input + 8) != ConstraintSolverCounterAddress)
            throw new T6GameTrap(0x00a1516c, "the solver job's island counter is not constraint_solver_process'");
        for (int index = constraintSolverIslandIndex++; index < (int)U32(input + 4); index = constraintSolverIslandIndex++)   // 00a15174 lock xadd
            execute_constraint_solver(solver, U32(U32(input) + (uint)index * 4));               // 00a1518a 00a18940
    }

    /// <summary>pulse_sum_constraint_solver (the job's stack object): the fields the free-flight path reads and writes; the
    /// pulse_sum lists other than the node list stay empty without constraints.</summary>
    sealed class PulseSumConstraintSolver
    {
        public float OutsideDeltaT;                       // +0
        public int PsysMaxVelIters, PsysMaxVelPosIters;   // +4 / +8
        public int MaxVelIters, MaxVelPosIters;           // +0xc / +0x10 (m_si)
        public float MaxVelErrorSq, MaxVelPosErrorSq;     // +0x14 / +0x18
        public float DeltaT;                              // +0x1c
        public readonly TransientAllocator Memory = new();   // +0x20 m_solver_memory_allocator
        public int MemoryHighWater;                       // +0x44
        public uint NodeFirst, NodeLast;                  // +0x38 m_list_pulse_sum_node (first, the last node for m_last_next_ptr)
        public int NodeCount;                             // +0x40
    }

    // ===== t6mp 00a18940: pulse_sum_constraint_solver::execute_constraint_solver(island head) =====
    void execute_constraint_solver(PulseSumConstraintSolver solver, uint head)
    {
        // 00a1894d..00a18995: the smallest body max delta_t of the partition (x87 compare: a strictly smaller one replaces).
        float smallest = X87(F32(head + RbMaxDeltaT));
        for (uint rb = U32(head + RbPartitionNext); rb != 0; rb = U32(rb + RbPartitionNext))
            if (F32(rb + RbMaxDeltaT) < smallest)
                smallest = X87(F32(rb + RbMaxDeltaT));
        // 00a18997..00a189bd: n = _ftol2(outside / smallest); one more when n * smallest (x87, unrounded) < outside.
        float outside = solver.OutsideDeltaT;
        int steps = Ftol2((double)outside / smallest);
        if ((double)steps * smallest < outside)
            ++steps;
        float outsideCopy = X87(outside);                                                       // 00a189c1..00a189c7 [esp+0x24]
        float inverse = (float)(1.0 / outsideCopy);                                             // 00a189cf..00a189dd fld1, fdivrp, fstp
        for (uint rb = head; rb != 0; rb = U32(rb + RbPartitionNext))                           // 00a189ef..00a18a9a
        {
            for (uint c = 0; c < 3; ++c)
            {
                WF32(rb + RbForceSum + 4 * c, F32(rb + RbForceSum + 4 * c) * inverse);          // 00a189f7..00a18a21
                WF32(rb + RbTorqueSum + 4 * c, F32(rb + RbTorqueSum + 4 * c) * inverse);        // 00a18a27..00a18a4b
            }
            uint l0 = U32(rb), l1 = U32(rb + 4), l2 = U32(rb + 8);                               // 00a18a51..00a18a77 (mov; +0xc saved, unused)
            Copy87(rb, rb + RbPosition);                                                        // 00a18a56..00a18a7a
            Copy87(rb + 4, rb + RbPosition + 4);
            Copy87(rb + 8, rb + RbPosition + 8);
            W32(rb + RbPosition, X87Bits(l0));                                                  // 00a18a7d..00a18a8f
            W32(rb + RbPosition + 4, X87Bits(l1));
            W32(rb + RbPosition + 8, X87Bits(l2));
        }
        for (uint o = RbPartitionLists; o < RbPartitionHead; o += 4)                            // 00a18aa0..00a18c34: add_urb (00a14f90) per constraint
            if (U32(head + o) != 0)
                throw new T6GameTrap(0x00a18ab0 + (o - RbPartitionLists) * 0xa, "execute_constraint_solver of an island with constraints: add_urb 00a14f90 (PHYS-SOLVE)");
        var memory = solver.Memory;
        uint stateFirst = memory.First, stateCur = memory.Cur, stateEnd = memory.End;            // 00a18c36..00a18c58 allocator_state
        int stateTotal = memory.Total;
        solver.MaxVelIters = Math.Max(solver.PsysMaxVelIters / steps, 1);                        // 00a18c51..00a18c6d (idiv; <= 1 -> 1)
        solver.MaxVelPosIters = Math.Max(solver.PsysMaxVelPosIters / steps, 1);                  // 00a18c70..00a18c83
        solver.MaxVelErrorSq = BitConverter.UInt32BitsToSingle(0x3decbfb2);                     // 00a18c80 (cc3544, 0.1156)
        solver.MaxVelPosErrorSq = BitConverter.UInt32BitsToSingle(0x4038f5c3);                  // 00a18c94 (cc3540, 2.89)
        solver.DeltaT = (float)((double)outsideCopy / steps);                                   // 00a18c9d..00a18ca5 fidiv
        for (int step = 0; step < steps; ++step)                                                // 00a18ca8..00a18ff8
        {
            transient_reset_to_state(memory, stateFirst, stateCur, stateEnd, stateTotal);       // 00a18cbb 00a0e430
            solver.NodeFirst = solver.NodeLast = 0;                                             // 00a18cc5..00a18d08: the six lists cleared
            solver.NodeCount = 0;
            for (uint rb = head; rb != 0; rb = U32(rb + RbPartitionNext))                       // 00a18d14..00a18d96
            {
                uint node = transient_alloc(memory, 0x80, 0x10, 0x00a18d57);                    // 00a18d14..00a18d55
                W32(node + NodeNext, 0);                                                        // 00a18d57
                ++solver.NodeCount;                                                             // 00a18d60
                if (solver.NodeLast == 0) solver.NodeFirst = node; else W32(solver.NodeLast + NodeNext, node);   // 00a18d67 *m_last_next_ptr
                solver.NodeLast = node;                                                         // 00a18d71
                tensor_transform_principle(rb + RbInvInertia, rb + RbMat, node + NodeWorldInvInertia);   // 00a18d74 00a13180
                W32(rb + RbNode, node);                                                         // 00a18d79
                W32(node + NodeRb, rb);                                                         // 00a18d7f
                Copy87(node + NodeInvMass, rb + RbInvMass);                                     // 00a18d82
            }
            // 00a18d9c..00a18ee4: the constraints' setup_constraint (none: checked above).
            solve_constraints(solver, head);                                                    // 00a18ee9 00a180a0
            // 00a18eee..00a18fda: the temporary user rigid bodies' take_next_step and the constraints' inner updates (none).
            if (memory.Total > solver.MemoryHighWater)                                          // 00a18fdc..00a18fe8
                solver.MemoryHighWater = memory.Total;
        }
        // 00a18ffe..00a1914c: the temporary user bodies restored, the constraints' epilogs, the contact lambdas (none).
        for (uint rb = head; rb != 0; rb = U32(rb + RbPartitionNext))                           // 00a19150..00a191e4
        {
            for (uint c = 0; c < 3; ++c)
            {
                W32(rb + RbForceSum + 4 * c, 0);                                                // 00a19150..00a19192 PHYS_ZERO_VEC (034387e0)
                W32(rb + RbTorqueSum + 4 * c, 0);
            }
            float lambda = X87(F32(rb + RbSmallestLambda));                                     // 00a19198..00a1919b
            float mx = F32(rb + RbMovedVec) * lambda, my = F32(rb + RbMovedVec + 4) * lambda, mz = lambda * F32(rb + RbMovedVec + 8);
            WF32(rb + RbLastPosition, F32(rb + RbLastPosition) + mx);                           // 00a191c0..00a191d9
            WF32(rb + RbLastPosition + 4, my + F32(rb + RbLastPosition + 4));
            WF32(rb + RbLastPosition + 8, mz + F32(rb + RbLastPosition + 8));
        }
        transient_reset(memory);                                                                // 00a191ee 00a0e3e0
    }

    // ===== t6mp 00a180a0: pulse_sum_constraint_solver::solve_constraints(head) =====
    // Free flight: every node's body integrates its velocity (its node's velocity changes cleared), the two iterative passes
    // run over empty pulse lists, then each body takes the (zero) velocity changes, integrates its pose and updates its
    // stability; the island is stable (flag 8) when every body is (flag 4) and none has flag 0x40.
    void solve_constraints(PulseSumConstraintSolver solver, uint head)
    {
        for (uint node = solver.NodeFirst; node != 0; node = U32(node + NodeNext))              // 00a180ae..00a18102
        {
            rbint_euler_integrate_velocity(U32(node + NodeRb), solver.DeltaT);                  // 00a180c0 00a169c0
            for (uint c = 0; c < 3; ++c)
            {
                W32(node + NodeTVel + 4 * c, 0);                                                // 00a180c5..00a180fb PHYS_ZERO_VEC
                W32(node + NodeAVel + 4 * c, 0);
            }
        }
        // 00a18104..00a182c4: the normal / point / angular / wheel / contact prologs (empty lists), solve_iterative 00a14db0 over
        // empty lists (one pass that finds no error); 00a182d6..00a18446: the constraints' pulse caches (none); 00a18448..00a185f5:
        // the pulse sums back into their caches (empty lists); solve_iterative again (nothing).
        bool stable = true;
        for (uint node = solver.NodeFirst; node != 0; node = U32(node + NodeNext))              // 00a18609..00a18671
        {
            uint rb = U32(node + NodeRb);
            rbint_add_vel(rb, node + NodeTVel, node + NodeAVel);                                // 00a18621 00a134a0
            rbint_euler_integrate_pos(rb, solver.DeltaT);                                       // 00a18634 00a16f30
            rbint_update_stability(rb, solver.DeltaT);                                          // 00a18647 00a13580
            uint flags = U32(rb + RbFlags);
            stable = stable && (flags & 4) != 0 && (flags & 0x40) == 0;                         // 00a1864f..00a1866b
        }
        for (uint node = solver.NodeFirst; node != 0; node = U32(node + NodeNext))              // 00a18673..00a1869b
        {
            uint rb = U32(node + NodeRb);
            W32(rb + RbFlags, stable ? U32(rb + RbFlags) | 8 : U32(rb + RbFlags) & 0xfffffff7);
        }
    }

    // ===== t6mp 00a13180: nuge::tensor_transform_principle(inertia, xform, out) =====
    // A = I.x * row x, B = I.y * row y, C = I.z * row z; out row r = (A * M[0][r] + B * M[1][r]) + C * M[2][r]; every product
    // and sum stored as a float (x87 copies of the inputs).
    void tensor_transform_principle(uint inertia, uint m, uint o)
    {
        float i0 = X87(F32(inertia)), i1 = X87(F32(inertia + 4)), i2 = X87(F32(inertia + 8));
        Span<float> M = stackalloc float[9];
        for (uint r = 0; r < 3; ++r)
            for (uint c = 0; c < 3; ++c)
                M[(int)(r * 3 + c)] = X87(F32(m + r * 0x10 + c * 4));
        Span<float> A = stackalloc float[3], B = stackalloc float[3], C = stackalloc float[3];
        for (int c = 0; c < 3; ++c)
        {
            A[c] = M[c] * i0;                                                                   // 00a13192..00a131b4
            B[c] = M[3 + c] * i1;                                                               // 00a131b8..00a131dc
            C[c] = M[6 + c] * i2;                                                               // 00a131e0..00a13204
        }
        for (uint r = 0; r < 3; ++r)
            for (uint c = 0; c < 3; ++c)
            {
                float a = A[(int)c] * M[(int)r], b = B[(int)c] * M[3 + (int)r], cc = C[(int)c] * M[6 + (int)r];
                WF32(o + r * 0x10 + c * 4, (a + b) + cc);                                       // 00a13208..00a13498
            }
    }

    // ===== t6mp 006b30f0: phys_multiply(out, m, v): out.c = (m.x.c * v.x + m.y.c * v.y) + m.z.c * v.z (SSE) =====
    static Vector3 phys_multiply(ReadOnlySpan<float> m, Vector3 v) => new(
        (m[0] * v.X + m[4] * v.Y) + m[8] * v.Z,
        (m[1] * v.X + m[5] * v.Y) + m[9] * v.Z,
        (m[2] * v.X + m[6] * v.Y) + m[10] * v.Z);

    Vector3 V3(uint a) => new(F32(a), F32(a + 4), F32(a + 8));

    /// <summary>_CIsqrt (00a7feb0) of a non-negative float on the x87 stack (fsqrt at 53 bits), as its fstp m32 keeps it.</summary>
    static float CIsqrt(float x, uint at)
    {
        if (x < 0)
            throw new T6GameTrap(at, "_CIsqrt of a negative value takes the CRT's domain-error path (00a872d8), which is not ported");
        return (float)Math.Sqrt(x);
    }

    // ===== t6mp 00a169c0: rbint::euler_integrate_velocity(body, delta) =====
    void rbint_euler_integrate_velocity(uint rb, float dt)
    {
        for (uint c = 0; c < 3; ++c)
        {
            Copy87(rb + RbLastTVel + 4 * c, rb + RbTVel + 4 * c);                               // 00a169cd..00a169f7
            Copy87(rb + RbLastAVel + 4 * c, rb + RbAVel + 4 * c);                               // 00a169fd..00a16a1b
        }
        float im = X87(F32(rb + RbInvMass));                                                    // 00a16a21
        float fx = F32(rb + RbForceSum) * im, fy = F32(rb + RbForceSum + 4) * im, fz = im * F32(rb + RbForceSum + 8);
        float ax = F32(rb + RbGravity) + fx, ay = F32(rb + RbGravity + 4) + fy, az = F32(rb + RbGravity + 8) + fz;   // 00a16a55..00a16a7b
        float sx = ax * dt, sy = ay * dt, sz = dt * az;                                         // 00a16a7f..00a16a9e
        WF32(rb + RbTVel, sx + F32(rb + RbTVel));                                               // 00a16aa2..00a16acc
        WF32(rb + RbTVel + 4, F32(rb + RbTVel + 4) + sy);
        WF32(rb + RbTVel + 8, sz + F32(rb + RbTVel + 8));
        uint node = U32(rb + RbNode);
        Span<float> w = stackalloc float[12], m = stackalloc float[12];
        for (uint r = 0; r < 3; ++r)
            for (uint c = 0; c < 4; ++c)
            {
                w[(int)(r * 4 + c)] = F32(node + NodeWorldInvInertia + r * 0x10 + c * 4);
                m[(int)(r * 4 + c)] = F32(rb + RbMat + r * 0x10 + c * 4);
            }
        Vector3 local = phys_multiply(w, V3(rb + RbTorqueSum));                                 // 00a16add 006b30f0
        float lx = local.X * dt, ly = local.Y * dt, lz = local.Z * dt;                          // 00a16ae2..00a16aff
        WF32(rb + RbAVel, F32(rb + RbAVel) + lx);                                               // 00a16b03..00a16b30
        WF32(rb + RbAVel + 4, ly + F32(rb + RbAVel + 4));
        WF32(rb + RbAVel + 8, F32(rb + RbAVel + 8) + lz);
        double I0 = F32(rb + RbInvInertia), I1 = F32(rb + RbInvInertia + 4), I2 = F32(rb + RbInvInertia + 8);
        // 00a16b36..00a16b9a: the angular velocity in body space (x87, one rounding per component).
        float avx = F32(rb + RbAVel), avy = F32(rb + RbAVel + 4), avz = F32(rb + RbAVel + 8);
        float v1x = (float)(((double)m[1] * avy + (double)avx * m[0]) + (double)m[2] * avz);
        float v1y = (float)(((double)m[5] * avy + (double)avx * m[4]) + (double)m[6] * avz);
        float v1z = (float)(((double)m[9] * avy + (double)avx * m[8]) + (double)m[10] * avz);
        float m1x = (float)(v1x / I0), m1y = (float)(v1y / I1), m1z = (float)(v1z / I2);        // 00a16b9e..00a16bc1
        float ake1 = (float)(((double)m1x * v1x + (double)m1y * v1y) + (double)m1z * v1z);      // 00a16bc5..00a16bdd
        float cx = (float)((double)m1y * v1z - (double)m1z * v1y);                              // 00a16be1..00a16bef
        float cy = (float)((double)m1z * v1x - (double)m1x * v1z);                              // 00a16bf3..00a16c01
        float cz = (float)((double)m1x * v1y - (double)m1y * v1x);                              // 00a16c05..00a16c0f
        float m2x = (float)(I0 * cx), m2y = (float)(cy * I1), m2z = (float)(cz * I2);          // 00a16c13..00a16c30
        float wx = m2x * dt, wy = m2y * dt, wz = dt * m2z;                                      // 00a16c38..00a16c57
        Vector3 turn = phys_multiply(m, new Vector3(wx, wy, wz));                               // 00a16c5b 006b30f0
        WF32(rb + RbAVel, F32(rb + RbAVel) + turn.X);                                           // 00a16c60..00a16c89
        WF32(rb + RbAVel + 4, turn.Y + F32(rb + RbAVel + 4));
        WF32(rb + RbAVel + 8, turn.Z + F32(rb + RbAVel + 8));
        avx = F32(rb + RbAVel); avy = F32(rb + RbAVel + 4); avz = F32(rb + RbAVel + 8);
        float lengthSq = (float)(((double)avx * avx + (double)avy * avy) + (double)avz * avz);  // 00a16c8f..00a16cb3
        float maxAvel = X87(F32(rb + RbMaxAVel));                                               // 00a16cb7..00a16cc1
        float maxSq = maxAvel * maxAvel;                                                        // 00a16cc5..00a16ccf
        if (maxSq < lengthSq)                                                                   // 00a16cd3..00a16cde (C0 only)
        {
            double maxD = X87(F32(rb + RbMaxAVel));                                             // 00a16ce0 fstp qword
            float length = CIsqrt(lengthSq, 0x00a16cea);                                        // 00a16cea _CIsqrt, fstp m32
            float factor = (float)(maxD / length);                                              // 00a16cf3..00a16cfb fdivr qword
            WF32(rb + RbAVel, F32(rb + RbAVel) * factor);                                       // 00a16cff..00a16d29
            WF32(rb + RbAVel + 4, F32(rb + RbAVel + 4) * factor);
            WF32(rb + RbAVel + 8, factor * F32(rb + RbAVel + 8));
        }
        avx = F32(rb + RbAVel); avy = F32(rb + RbAVel + 4); avz = F32(rb + RbAVel + 8);
        float v2x = (float)(((double)m[1] * avy + (double)avx * m[0]) + (double)m[2] * avz);   // 00a16d33..00a16d97
        float v2y = (float)(((double)m[5] * avy + (double)m[4] * avx) + (double)m[6] * avz);
        float v2z = (float)(((double)m[9] * avy + (double)avx * m[8]) + (double)m[10] * avz);
        float n2x = (float)(v2x / I0), n2y = (float)(v2y / I1), n2z = (float)(v2z / I2);        // 00a16d9b..00a16dbe
        float ake2 = (float)(((double)n2x * v2x + (double)n2y * v2y) + (double)n2z * v2z);      // 00a16dc2..00a16dda
        float eps = BitConverter.UInt32BitsToSingle(0x3727c5ac);                                // c31aec (1e-5)
        if (ake1 < ake2 && eps < ake2)                                                          // 00a16de2..00a16dfc
        {
            float ratio = (float)((double)ake1 / ake2);                                         // 00a16dfe..00a16e00 fdivrp
            float factor = CIsqrt(ratio, 0x00a16e08);                                           // 00a16e08 _CIsqrt, fstp m32
            WF32(rb + RbAVel, F32(rb + RbAVel) * factor);                                       // 00a16e19..00a16e43
            WF32(rb + RbAVel + 4, F32(rb + RbAVel + 4) * factor);
            WF32(rb + RbAVel + 8, factor * F32(rb + RbAVel + 8));
        }
        double limit = BitConverter.Int64BitsToDouble(0x3fecccccc0000000);                      // cc3338 (0.9f as a qword)
        float limitF = BitConverter.UInt32BitsToSingle(0x3f666666);                             // c134ac
        float td = F32(rb + RbTDrag) * dt;                                                      // 00a16e4f..00a16e5e
        float tdrag = (double)td < limit ? td : limitF;                                         // 00a16e66..00a16e87
        float tk = 1.0f - tdrag;                                                                // 00a16e8d..00a16e99
        WF32(rb + RbTVel, tk * F32(rb + RbTVel));                                               // 00a16e9d..00a16ec3
        WF32(rb + RbTVel + 4, F32(rb + RbTVel + 4) * tk);
        WF32(rb + RbTVel + 8, tk * F32(rb + RbTVel + 8));
        float ad = F32(rb + RbADrag) * dt;                                                      // 00a16ec9..00a16ed3
        float adrag = (double)ad < limit ? ad : limitF;                                         // 00a16ed7..00a16eec
        float ak = 1.0f - adrag;                                                                // 00a16ef1..00a16ef5
        WF32(rb + RbAVel, F32(rb + RbAVel) * ak);                                               // 00a16ef9..00a16f23
        WF32(rb + RbAVel + 4, ak * F32(rb + RbAVel + 4));
        WF32(rb + RbAVel + 8, ak * F32(rb + RbAVel + 8));
    }

    // ===== t6mp 00a134a0: rbint::add_vel(body, t, a) =====
    // The velocity changes added; flag 0x80 when |a|^2 + |t|^2 (each stored as a float, added unrounded) exceeds 1e10-ish
    // (the qword c43c40).
    void rbint_add_vel(uint rb, uint t, uint a)
    {
        for (uint c = 0; c < 3; ++c)
            WF32(rb + RbTVel + 4 * c, F32(t + 4 * c) + F32(rb + RbTVel + 4 * c));               // 00a134a8..00a134d2
        for (uint c = 0; c < 3; ++c)
            WF32(rb + RbAVel + 4 * c, F32(rb + RbAVel + 4 * c) + F32(a + 4 * c));               // 00a134d8..00a134fe
        double ax = F32(rb + RbAVel), ay = F32(rb + RbAVel + 4), az = F32(rb + RbAVel + 8);
        double tx = F32(rb + RbTVel), ty = F32(rb + RbTVel + 4), tz = F32(rb + RbTVel + 8);
        float angular = (float)((ay * ay + ax * ax) + az * az);                                 // 00a13504..00a1353e
        float translational = (float)((ty * ty + tx * tx) + tz * tz);                           // 00a13542..00a13558
        if ((double)angular + translational > BitConverter.Int64BitsToDouble(0x4202a05f20000000))   // 00a1355c..00a1356b
            W32(rb + RbFlags, U32(rb + RbFlags) | 0x80);
    }

    // ===== t6mp 00a16f30: rbint::euler_integrate_pos(body, delta) =====
    // position += t_vel * delta; the rotation make_rotate(a_vel, delta, 1000) applied (phys_multiply_mat); every sixth step
    // the rotation is orthonormalized.
    void rbint_euler_integrate_pos(uint rb, float dt)
    {
        float sx = F32(rb + RbTVel) * dt, sy = F32(rb + RbTVel + 4) * dt, sz = F32(rb + RbTVel + 8) * dt;   // 00a16f3d..00a16f72
        WF32(rb + RbPosition, F32(rb + RbPosition) + sx);                                       // 00a16f76..00a16f91
        WF32(rb + RbPosition + 4, F32(rb + RbPosition + 4) + sy);
        WF32(rb + RbPosition + 8, F32(rb + RbPosition + 8) + sz);
        Span<float> rot = stackalloc float[16];
        make_rotate(rot, V3(rb + RbAVel), X87(dt), 1000.0f);                                    // 00a16fa3 006bfc40 (c163dc)
        phys_multiply_mat(rb + RbMat, rot);                                                     // 00a16fb2 00614930
        uint tick = U32(rb + RbTick) + 1;                                                       // 00a16fb7
        W32(rb + RbTick, tick);
        if (tick > 5)                                                                           // 00a16fc0 (unsigned)
        {
            W32(rb + RbTick, 0);
            orthonormalize(rb + RbMat);                                                         // 00a16fd4 00a12db0
        }
    }

    // ===== t6mp 006bfc40: make_rotate(out, angular velocity, delta, max angle) (SSE) =====
    // The axis-angle rotation of |w| * delta (at most max) about w / |w|; |w| below 1e-5: the identity (PHYS_IDENTITY_MATRIX
    // 02be2750, its rows only: the fourth column is left as it was).
    static void make_rotate(Span<float> o, Vector3 w, float dt, float maxAngle)
    {
        float lengthSq = (w.X * w.X + w.Y * w.Y) + w.Z * w.Z;                                   // 006bfc57..006bfc72
        float length = MathF.Sqrt(lengthSq);                                                    // 006bfc79 sqrtss
        if (BitConverter.UInt32BitsToSingle(0x3727c5ac) > length)                               // 006bfc7d comiss c31aec, jbe
        {
            for (int r = 0; r < 4; ++r)
                for (int k = 0; k < 3; ++k)
                    o[r * 4 + k] = r == k ? 1f : 0f;                                            // 006bfc86..006bfd1f
            return;
        }
        float inv = 1.0f / length;                                                              // 006bfd28 divss
        float angle = length * dt;                                                              // 006bfd34
        float x = w.X * inv, y = inv * w.Y, z = inv * w.Z;                                      // 006bfd39..006bfd4b
        if (angle > maxAngle)                                                                   // 006bfd5e comiss, jbe
            angle = maxAngle;
        float s = SpawnLibm.sinf(angle);                                                        // 006bfd78 00a742b4
        float c = SpawnLibm.cosf(angle);                                                        // 006bfd89 00a74613
        float t = 1.0f - c;                                                                     // 006bfdab
        float ys = y * s, zs = z * s, xs = x * s;                                               // 006bfdcb / 006bfde2 / 006bfdee
        float yxT = (y * x) * t, zxT = (z * x) * t, yzT = (y * z) * t;                          // 006bfe00 / 006bfe04 / 006bfe57
        o[0] = (x * x) * t + c;                                                                 // 006bfde6..006bfdfc
        o[4] = yxT - zs;                                                                        // 006bfe08..006bfe0f (+0x10)
        o[1] = zs + yxT;                                                                        // 006bfe1a (+4)
        o[2] = zxT - ys;                                                                        // 006bfe2d (+8)
        o[8] = ys + zxT;                                                                        // 006bfe29 / 006bfe46 (+0x20)
        o[5] = (y * y) * t + c;                                                                 // 006bfe3e..006bfe52 (+0x14)
        o[9] = yzT - xs;                                                                        // 006bfe6e..006bfe75 (+0x24)
        o[6] = xs + yzT;                                                                        // 006bfe7e (+0x18)
        o[10] = (z * z) * t + c;                                                                // 006bfe65..006bfe8b (+0x28)
        o[12] = o[13] = o[14] = 0f;                                                             // 006bfe5b..006bfe69
        o[3] = o[7] = o[11] = 0f;                                                               // 006bfe90..006bfe9a
        o[15] = 1f;                                                                             // 006bfea7
    }

    // ===== t6mp 00614930: phys_multiply_mat(out, a, b) with out == b (the body's rotation), SSE =====
    // out row r = (b.r.x * a.x + b.r.y * a.y) + b.r.z * a.z for the three rotation rows (the position row is untouched).
    void phys_multiply_mat(uint mat, ReadOnlySpan<float> a)
    {
        for (uint r = 0; r < 3; ++r)
        {
            float bx = F32(mat + r * 0x10), by = F32(mat + r * 0x10 + 4), bz = F32(mat + r * 0x10 + 8);
            for (int c = 0; c < 3; ++c)
                WF32(mat + r * 0x10 + (uint)c * 4, (a[c] * bx + a[4 + c] * by) + a[8 + c] * bz);
        }
    }

    // ===== t6mp 00a12db0: orthonormalize(m) =====
    // Row x normalized; row y minus its projection on x, normalized; row z = x cross y (x87, stored as floats at each step).
    void orthonormalize(uint m)
    {
        double x0 = F32(m), y0 = F32(m + 4), z0 = F32(m + 8);
        float l0 = (float)((y0 * y0 + x0 * x0) + z0 * z0);                                      // 00a12dbd..00a12dd5
        float s0 = CIsqrt(l0, 0x00a12ddd);                                                      // 00a12ddd
        float inv0 = (float)(1.0 / s0);                                                         // 00a12de6..00a12dee
        float nx = F32(m) * inv0, ny = inv0 * F32(m + 4), nz = inv0 * F32(m + 8);               // 00a12df2..00a12e27
        WF32(m, nx); WF32(m + 4, ny); WF32(m + 8, nz);
        float d = (float)(((double)ny * F32(m + 0x14) + (double)nx * F32(m + 0x10)) + (double)F32(m + 0x18) * nz);   // 00a12e2a..00a12e3d
        float px = nx * d, py = ny * d, pz = nz * d;                                            // 00a12e41..00a12e5b
        WF32(m + 0x10, F32(m + 0x10) - px);                                                     // 00a12e5f..00a12e7a
        WF32(m + 0x14, F32(m + 0x14) - py);
        WF32(m + 0x18, F32(m + 0x18) - pz);
        double x1 = F32(m + 0x10), y1 = F32(m + 0x14), z1 = F32(m + 0x18);
        float l1 = (float)((y1 * y1 + x1 * x1) + z1 * z1);                                      // 00a12e7d..00a12e98
        float s1 = CIsqrt(l1, 0x00a12ea0);
        float inv1 = (float)(1.0 / s1);
        WF32(m + 0x10, F32(m + 0x10) * inv1);                                                   // 00a12eb5..00a12ed0
        WF32(m + 0x14, F32(m + 0x14) * inv1);
        WF32(m + 0x18, inv1 * F32(m + 0x18));
        float cx = (float)((double)F32(m + 0x18) * F32(m + 4) - (double)F32(m + 8) * F32(m + 0x14));   // 00a12ed3..00a12ee1
        float cy = (float)((double)F32(m + 8) * F32(m + 0x10) - (double)F32(m + 0x18) * F32(m));       // 00a12ee5..00a12ef2
        float cz = (float)((double)F32(m + 0x14) * F32(m) - (double)F32(m + 0x10) * F32(m + 4));       // 00a12ef6..00a12f03
        W87(m + 0x20, cx); W87(m + 0x24, cy); W87(m + 0x28, cz);                                // 00a12f07..00a12f19
    }

    // ===== t6mp 00a13580: rbint::update_stability(body, delta) =====
    // A body moving faster than the threshold (141.61, or 29.59 for a body whose minimum contact count is 0) is unstable
    // (flag 4 cleared, stable time 0). Otherwise the stable time grows by delta: from 1 s on it is stable (flag 4); from 0.5 s
    // on when its contact count reached the minimum.
    void rbint_update_stability(uint rb, float dt)
    {
        int minContacts = (int)U32(rb + RbStableMinContactCount);
        float threshold = BitConverter.UInt32BitsToSingle(minContacts != 0 ? 0x430d9c28u : 0x41ecbfb2u);   // 00a13585..00a135a0 (cc3530 / cc352c)
        if (threshold < F32(rb + RbLargestVelSq))                                               // 00a135a4..00a135b5
        {
            W32(rb + RbFlags, U32(rb + RbFlags) & 0xfffffffb);                                  // 00a135b9
            W32(rb + RbStableEnergyTime, 0);                                                    // 00a135c0 fldz
            return;
        }
        uint flags = U32(rb + RbFlags);
        if ((flags & 4) != 0)                                                                   // 00a135cf
            return;
        float time = F32(rb + RbStableEnergyTime) + dt;                                         // 00a135d4..00a135de
        WF32(rb + RbStableEnergyTime, time);                                                    // 00a135e6
        if (1.0f <= time)                                                                       // 00a135ec..00a135f5 (1 < t or 1 == t)
        {
            W32(rb + RbFlags, flags | 4);                                                       // 00a13618
            return;
        }
        if (time >= 0.5f && (int)U32(rb + RbContactCount) >= minContacts)                       // 00a135f7..00a1360a (bd2234)
            W32(rb + RbFlags, flags | 4);                                                       // 00a1360c
    }

    // ===== phys_transient_allocator: {m_first_block, m_cur, m_end, m_total_memory_allocated, m_mutex, m_slot_pool} =====
    internal sealed class TransientAllocator
    {
        public uint First, Cur, End;
        public int Total;
        public uint Mutex = 1, SlotPool;
    }

    // ===== t6mp 00a0e380: phys_transient_allocator::resize =====
    // A 0x4000-byte block from the slot pool (0x4000 / 4, looked up once): its header {size 0x4000, alignment 4, next block},
    // linked first; cur just past the header, end the block's end. No block: nothing changes.
    void transient_resize(TransientAllocator t)
    {
        if (t.SlotPool == 0)                                                                    // 00a0e386
            t.SlotPool = phys_memory_manager_get_slot_pool(g_phys_memory_manager, 0x4000, 4);   // 00a0e391 00a01870
        uint block = phys_slot_pool_allocate_slot(t.SlotPool);                                  // 00a0e39d 00a01860
        if (block == 0)                                                                         // 00a0e3a7
            return;
        W32(block, 0x4000);                                                                     // 00a0e3a9
        W32(block + 4, 4);                                                                      // 00a0e3af
        W32(block + 8, t.First);                                                                // 00a0e3b8
        t.First = block;                                                                        // 00a0e3be
        t.Total += 0x4000;                                                                      // 00a0e3c5
        t.Cur = block + 0xc;                                                                    // 00a0e3cc
        t.End = block + 0x4000;                                                                 // 00a0e3cf
    }

    // The inline allocation every caller writes: aligned cur; past end (or a null result): resize once and retry; a second
    // failure is a null pointer retail writes through (a loud trap at the caller's address).
    uint transient_alloc(TransientAllocator t, uint size, uint alignment, uint at)
    {
        uint mask = alignment - 1;
        uint block = unchecked((t.Cur + mask) & ~mask);
        uint next = unchecked(block + size);
        if (next <= t.End)
        {
            t.Cur = next;
            if (block != 0)
                return block;
        }
        transient_resize(t);
        block = unchecked((t.Cur + mask) & ~mask);
        next = unchecked(block + size);
        if (next > t.End)
            throw new T6GameTrap(at, "phys_transient_allocator: no memory after resize (retail writes through null)");
        t.Cur = next;
        if (block == 0)
            throw new T6GameTrap(at, "phys_transient_allocator: a null block (retail writes through null)");
        return block;
    }

    // ===== t6mp 00a0e3e0: phys_transient_allocator::reset =====
    // Every block back to the slot pool (PSP_FREE, first to last); first / cur / end / total 0 (the mutex and the pool stay).
    void transient_reset(TransientAllocator t)
    {
        for (uint block = t.First; block != 0;)                                                 // 00a0e3f0..00a0e401
        {
            uint next = U32(block + 8);
            phys_slot_pool_free_slot(t.SlotPool, block);                                        // 00a0e3f5 00a015d0
            block = next;
        }
        t.First = t.Cur = t.End = 0;                                                            // 00a0e404..00a0e418
        t.Total = 0;
    }

    /// <summary>00a0e3e0 on an allocator in the physics system (the contact point buffers: +0 first, +4 cur, +8 end, +0xc total,
    /// +0x10 mutex, +0x14 slot pool).</summary>
    void transient_reset_at(uint a)
    {
        uint pool = U32(a + 0x14);
        for (uint block = U32(a); block != 0;)
        {
            uint next = U32(block + 8);
            phys_slot_pool_free_slot(pool, block);
            block = next;
        }
        W32(a, 0); W32(a + 4, 0); W32(a + 8, 0); W32(a + 0xc, 0);
    }

    // ===== t6mp 00a0e430: phys_transient_allocator::reset_to_state(state) =====
    // The blocks taken since the state go back to the pool (first to the state's first); then the state's fields.
    void transient_reset_to_state(TransientAllocator t, uint first, uint cur, uint end, int total)
    {
        uint block = t.First;
        if (block != first)                                                                     // 00a0e43e
            do
            {
                uint next = U32(block + 8);                                                     // 00a0e443
                phys_slot_pool_free_slot(t.SlotPool, block);                                    // 00a0e448
                block = next;
            } while (block != first);
        t.First = first;                                                                        // 00a0e457..00a0e46c
        t.Cur = cur;
        t.End = end;
        t.Total = total;
    }
}
