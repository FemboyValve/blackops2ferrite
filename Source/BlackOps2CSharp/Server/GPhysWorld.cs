using System.Runtime.CompilerServices;
using System.Text;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// SRV-PHYS / PHYS-WORLD: the one physics world of the process (P-12 plan item 3). t6mp addresses, t6zm twins in brackets;
// every routine below is instruction-identical to its twin once addresses are masked, and every constant behind them is
// equal (build/t6-PHYS-WORLD-20261011/twin_full.log, const_cmp.log).
//
//   Phys_Init                              005df320 [004bf470]  timeLast*, sound aliases, once: dvars + the world below
//   Phys_InitSoundAliases                  004cbdc0 [004dbd90]  "phy_impact_%s_%s" over the 8 impact surface names
//   Phys_EffectsInit                       00591520 [006de0a0]  phys_impact_* dvars (the boot catalog registers them)
//   phys_memory_manager_init               00a01910 [009fdfb0]  the manager at the 8-aligned buffer start
//   phys_memory_manager::ctor              00a01890 [009fdf30]
//   phys_memory_manager::allocate          00a015e0 [009fdc80]  linear bump, aligned, 0 past the end
//   phys_memory_manager::allocate_slot_pool 00a01640 [009fdce0] 28 preallocated headers, then 0x10 / 8 linear blocks
//   phys_memory_manager::get_slot_pool     00a016d0 [009fdd70]  hash lookup by (alignment << 16 | size)
//   minspec_hash_table<phys_slot_pool,64>::add 00a019c0 [009fe060] rehash, the modulus with the fewest collisions
//   phys_slot_pool::allocate_slot          00a01af0 [009fe190]  free list head, else a linear block
//   phys_slot_pool::free_slot              00a01950 [009fdff0]
//   PMM_PERM_ALLOCATE / PMM_ALLOC / PMM_FREE 00a017f0 / 00a01810 / 00a01830 [009fde90 / 009fdeb0 / 009fded0]
//   phys_task_manager_init                 00a0e480 [00a0ab20]
//   phys_sys::phys_init                    00a056a0 -> 00a0dcd0 [00a01d90 -> 00a0a380]  PMM_PERM_ALLOCATE(0x260, 0x10)
//   physics_system::physics_system         00a0dae0 [00a0a190]  12 free lists, contact buffers, delta 0.05128205
//   environment_rigid_body::set            00a0ad00 [00a073b0]
//   broad_phase_system_init                00a03f40 [00a005e0]
//   broad_phase_memory::allocate_buffer    00a05550 [00a01c40]  0xb0 / 8, then the surface-type table (n(n+1)/2 x 16)
//   broad_phase_memory::broad_phase_memory 00a04e70 [00a01560]
//   phys_sys::set_collision_callback / set_max_delta_t / set_v_tol 00a05670 / 00a05610 / 00a05630
//   the standard terrain query (G_BPM +0x6c) 006f5240 [006a0b90]; phys_set_debug_callback 00417c80 -> 00a0e300 [005cf850]
//   surface_type_info_database_set         0068b390 [006d1e10]; friction / bounce by surface 00555fc0 / 006cb130
//   PhysObjUserData allocation             008e9ed0 [t6zm by the same pattern] phys_free_list<PhysObjUserData>::add + memset
//   PhysObjUserData unlink + free          005438ec..00543908 (Phys_ObjDestroy's tail)
//   phys_free_list<PhysObjUserData>::remove_all 0049ddc0 (physGlob's atexit destructor 00b53190 calls it)
//
// Ownership (coordinator decision for P-12): retail has ONE physics world per process: the globals physGlob (00d67e58
// [00d5dd38]), g_physics_system, G_BPM and the memory manager inside the 0x380000-byte G_PHYSICS_TOTAL_MEMORY_BUFFER. The
// listen server and every cgame of the process use that same world. The port's process analogue is the client host
// (LuiCodHost: it owns the retail dvar system, the process's other globals), so the world is one object per host, reached
// through T6PhysWorld.ForHost(host) (a weak table keyed by the host: no static instance, and a test process that boots
// several hosts gets one world per host). T6ServerBoot.CreateEnvironment / T6HudRig put it in T6ServerEnvironment, so the
// server game (T6ServerGame.PhysWorld) and the cgame (which runs on the same environment's game) reach the same object;
// it outlives every T6ServerGame, every cgame and every map, as physGlob outlives them in retail.
//
// Lifecycle, as retail calls Phys_Init (005df320):
//   * CL_InitOnceForAllClients 00533bd8 (once per process): the world's creation in ForHost runs it; physInited is
//     clear, so it builds everything below. Its dvar registrations are the boot dvar catalog's (DvarCatalog.g.cs
//     Phys_Init / Phys_EffectsInit, run by LuiCodHost.ComInit at this same retail call), so here the world binds the
//     dvar_t handles retail keeps (phys_gravity 02be2df8 ...) to the registered dvars.
//   * CG_Init 00506aec (every cgame: a map load, a non-fast map_restart): T6ClientConnection.ReceiveClientGamestate calls it;
//     physInited is set, so only physGlob.timeLastSnapshot / timeLastUpdate return to 0 and the sound aliases re-hash.
//   * CG_MapRestart 006b02bb: only when 006186c0 (no active local client before this one) holds; for the connected local
//     client 0 it does not (its clientUIActive flag is set), so the port's restart arm calls nothing.
//   * Nothing tears the world down: retail never calls phys_sys::phys_shutdown / broad_phase_system_shutdown; at exit the
//     CRT runs physGlob's destructor (00b53190 -> remove_all). Bodies are destroyed one by one with their entities
//     (Phys_ObjDestroy), so a map change leaves the world as its last entity left it.
//   Stepping (Phys_RunToTime 00551c90 from the cgame's PhysicsSystem_Update, or the server frame under `dedicated`):
//   GPhysStep.cs (PHYS-STEP).
//
// Memory model: the world is an XMemory with retail's layout at retail's addresses: physGlob (0x54 bytes at t6mp
// 00d67e58) and the tlMemAlloc'd buffer at BufferBase (a placeholder for the heap address tlMemAlloc returns, the same
// in the oracle), so the pointers the pcf code stores (list links, physObjId = PhysObjUserData*) are retail's values for
// that base. Code addresses retail stores as data (callbacks) are kept as their t6mp addresses. tlMemAlloc does not clear
// the buffer in retail; the port's buffer is zero, and nothing reads a byte before the routines write it.
// Threads: retail guards this state with Sys_EnterCriticalSection(3) (Phys_ObjDestroy 00543823, Phys_ObjCreateAxis's
// 004e7a7f) / (4), the memory manager's minspec mutexes and lock cmpxchg; the port runs it on one thread, so the critical
// sections are no-ops and the mutex words keep their resting values (the read-write mutex count 1, the token 0).
// ============================================================================

internal sealed partial class T6PhysWorld
{
    /// <summary>physGlob (t6mp 00d67e58, t6zm 00d5dd38): objects (phys_free_list&lt;PhysObjUserData&gt;: dummy head
    /// m_prev +0 / m_next +4, m_list_count +8), userRigidBodies[16] +0xc, timeLastSnapshot +0x4c, timeLastUpdate +0x50.</summary>
    public const uint PhysGlob = 0x00d67e58;
    public const int PhysGlobSize = 0x54;
    const uint ObjectsNext = PhysGlob + 4, ObjectsCount = PhysGlob + 8;
    public const uint UserRigidBodies = PhysGlob + 0xc, TimeLastSnapshot = PhysGlob + 0x4c, TimeLastUpdate = PhysGlob + 0x50;
    public const int UserRigidBodyCount = 16;

    /// <summary>The heap address the port gives tlMemAlloc's G_PHYSICS_TOTAL_MEMORY_BUFFER (retail: whatever the heap
    /// returns; a placeholder, the same in the oracle).</summary>
    public const uint BufferBase = 0x60000000;
    /// <summary>tlMemAlloc(0x380000, 0x10, 0) (Phys_Init 005df698): the whole memory of the pcf library.</summary>
    public const uint TotalMemoryBufferSize = 0x380000;

    // Sizes / alignments retail passes to the memory manager.
    public const uint PhysicsSystemSize = 0x260, PhysicsSystemAlignment = 0x10;               // 00a0dcf3
    public const uint BroadPhaseMemorySize = 0xb0, BroadPhaseMemoryAlignment = 8;              // 00a05552
    public const uint SweepAndPruneSize = 0x28, SweepAndPruneAlignment = 4;                    // 00a03f54
    public const uint PhysObjNodeSize = 0x150, PhysObjNodeAlignment = 0x10;                    // 008e9ed1 (node: links +0, data +0x10)
    public const uint PhysObjUserDataOffset = 0x10, PhysObjUserDataSize = 0x140;
    /// <summary>broad_phase_memory_info Phys_Init passes (005df6c8..005df6df): 0x800 GJK cache infos, 0x800 SAP active
    /// pairs, 0x23 surface types (0x23 * 0x24 / 2 = 630 surface pair infos).</summary>
    public const int MaxNumGjkCi = 0x800, MaxNumSapActivePairs = 0x800, MaxNumSurfaceTypes = 0x23;

    // phys_memory_manager (0x2f0 bytes): m_buffer_start +0, m_buffer_end +4, m_buffer_cur +8, m_list_slot_pool_count +0xc,
    // m_slot_pool_map_mutex.m_count +0x10, m_slot_pool_map (minspec_hash_table<phys_slot_pool,64>: m_hash_table[64] +0x14,
    // m_mod +0x114, m_highest_collision +0x118, m_total_collisions +0x11c), m_slot_pool_allocate_mutex.m_token +0x120,
    // m_list_preallocated_slot_pools[28] +0x128 (phys_slot_pool, 0x10: m_first_free_slot {m_ptr +0, m_tag +4},
    // m_map_key +8, m_hash_next +0xc), m_list_preallocated_slot_pools_count +0x2e8.
    public const uint ManagerSize = 0x2f0;
    const uint MgrStart = 0, MgrEnd = 4, MgrCur = 8, MgrPoolCount = 0xc, MgrMapMutex = 0x10, MgrMap = 0x14,
        MapMod = 0x100, MapHighest = 0x104, MapTotal = 0x108, MgrAllocMutex = 0x120, MgrPrealloc = 0x128, MgrPreallocCount = 0x2e8;
    public const int PreallocatedSlotPools = 0x1c, SlotPoolHashSize = 0x40;
    const uint HashNoCollisions = 0x186a0;   // 100000 (00a01a10)

    /// <summary>The world's memory: physGlob and the pcf buffer at their retail addresses.</summary>
    public readonly XMemory Memory = new();

    // ---- globals (t6mp addresses) ----
    public bool physInited;                        // 02c02e29
    public bool BreakHereSurfaceDatabase;          // 02c02e28 (break_here: a null surface-type database)
    public bool BreakHereBroadPhase;               // 03438304 (broad_phase_system_init's break_here)
    public uint G_PHYSICS_TOTAL_MEMORY_BUFFER;     // 02c02e2c
    public uint g_phys_memory_buffer;              // 034382a0
    public uint g_phys_memory_buffer_size;         // 034382a4
    public uint g_phys_memory_manager;             // 034382a8
    public uint g_physics_system;                  // 03438500
    public uint G_BPM;                             // 03438318
    public uint g_axis_aligned_sweep_and_prune;    // 0343831c
    public int g_phys_task_manager_inited;         // 0343861c
    public uint g_phys_task_manager_batch_Module, g_phys_task_manager_batch_Input, g_phys_task_manager_batch_Output; // 03438610..18
    public uint phys_debug_callback;               // 03438560
    /// <summary>sound_aliases (t6mp 02be2aa0): the impact alias hash per surface pair, 8 * 9 / 2 = 36.</summary>
    public readonly uint[] sound_aliases = new uint[36];

    // Code addresses retail stores as data (the dispatch through them belongs to PHYS-BROAD / PHYS-STEP).
    public const uint Phys_CollisionCallbackAddress = 0x00480dd0;        // 005df6ec
    public const uint Phys_ShouldCollideCallbackAddress = 0x006ced10;    // 005df6d9
    public const uint g_standard_query = 0x00d67b14;                     // 006f5245
    public const uint Phys_DebugCallbackAddress = 0x00909e90;            // 00417c80 (a bare ret)

    /// <summary>The impact surface names (t6mp 00d67b74, the 8 of Phys_InitSoundAliases).</summary>
    static readonly string[] s_impactSurfaceNames = ["hard", "soft", "metal", "glass", "water", "wood", "foliage", "flesh"];

    // ---- dvar_t handles Phys_Init / Phys_EffectsInit keep ----
    public Dvar? phys_gravity, phys_gravity_dir, phys_vehicleGravityMultiplier, phys_vehicleDamageFroceScale,
        phys_vehicleWheelEntityCollision, phys_maxFloatTime, phys_buoyancyDistanceCutoff, phys_piecesSpawnDistanceCutoff,
        phys_buoyancyFloatHeightOffset, phys_buoyancy, phys_ragdoll_buoyancy, phys_disableEntsAndDynEntsCollision,
        g_debugRenderMask, g_debugRenderCollisionDistance, enable_moving_paths, enable_new_prone_check,
        tu8_script_mover_workaround, phys_impact_intensity_limit, phys_impact_distance_cutoff, phys_impact_fx;

    readonly Dvars? dvars_;

    static readonly ConditionalWeakTable<LuiCodHost, T6PhysWorld> s_byHost = new();

    /// <summary>The process's physics world (the client host is the port's process): created, and Phys_Init's first call
    /// run (CL_InitOnceForAllClients 00533bd8), the first time anything asks.</summary>
    public static T6PhysWorld ForHost(LuiCodHost host) => s_byHost.GetValue(host, static h =>
    {
        var world = new T6PhysWorld(h.Dvars);
        world.Phys_Init();
        world.BindProcessGlobals(h);                                                            // PHYS-STEP (GPhysStep.cs)
        return world;
    });

    /// <summary>A world in its process-start state (physGlob statically initialized: the dummy head links to itself;
    /// physInited clear). <paramref name="dvars"/> is the dvar system Phys_Init binds its handles in; null only for a
    /// world whose Phys_Init runs without dvars (the oracle replay).</summary>
    public T6PhysWorld(Dvars? dvars)
    {
        dvars_ = dvars;
        Memory.Map(PhysGlob, PhysGlobSize, "physGlob");
        W32(PhysGlob, PhysGlob);                                                                // .data: m_prev = &physGlob
        W32(ObjectsNext, PhysGlob);                                                             //        m_next = &physGlob
    }

    public uint U32(uint a) => Memory.U32(a);
    public void W32(uint a, uint v) => Memory.W32(a, v);
    void W8(uint a, byte v) => Memory.Span(a, 1)[0] = v;
    static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);

    /// <summary>physGlob.objects.m_list_count: the live PhysObjUserData.</summary>
    public int ObjectCount => (int)U32(ObjectsCount);
    public int timeLastSnapshot { get => (int)U32(TimeLastSnapshot); set => W32(TimeLastSnapshot, (uint)value); }
    public int timeLastUpdate { get => (int)U32(TimeLastUpdate); set => W32(TimeLastUpdate, (uint)value); }

    // ===== t6mp 00453100 / 00524a70: Sys_EnterCriticalSection / Sys_LeaveCriticalSection (3, 4: the physics ones) =====
    // EnterCriticalSection(&s_criticalSections[n]); the port's physics runs on one thread, so they guard nothing.
    public const int CRITSECT_PHYSICS = 3, CRITSECT_PHYSICS_UPDATE = 4;
    public static void Sys_EnterCriticalSection(int section) { }
    public static void Sys_LeaveCriticalSection(int section) { }

    // ===== t6mp 005df320: Phys_Init [t6zm 004bf470] =====
    // Every call: physGlob.timeLastSnapshot = timeLastUpdate = 0, Phys_InitSoundAliases. Once (physInited): the dvars,
    // Phys_EffectsInit, the 0x380000-byte buffer and its memory manager, the task manager, the physics system, the broad
    // phase (0x800 GJK infos, 0x800 SAP pairs, 0x23 surface types, the should-collide callback), the collision callback,
    // max delta_t 0.05, 8 velocity iterations, the standard terrain query, the debug callback, and the surface-type table:
    // (32,32) {0.4, 0.1, 0, true}, (32,33) and (33,33) {0.5, 0.1, 0, true}, then (i,32) and (i,33) for i < 32 {friction(i),
    // bounce(i), 1, false}.
    public void Phys_Init()
    {
        timeLastSnapshot = 0;                                                                   // 005df32f
        timeLastUpdate = 0;                                                                     // 005df335
        Phys_InitSoundAliases();                                                                // 005df33b 004cbdc0
        if (physInited)                                                                         // 005df340
            return;
        physInited = true;                                                                      // 005df38d
        BindDvars();                                                                            // 005df34d..005df686, 005df690 Phys_EffectsInit
        G_PHYSICS_TOTAL_MEMORY_BUFFER = tlMemAlloc(TotalMemoryBufferSize, 0x10);                // 005df69d 009fe0b0
        phys_memory_manager_init(G_PHYSICS_TOTAL_MEMORY_BUFFER, TotalMemoryBufferSize);         // 005df6ad 00a01910
        phys_task_manager_init();                                                               // 005df6b5 00a0e480
        phys_sys_phys_init();                                                                   // 005df6ba 00a056a0
        broad_phase_system_init(MaxNumGjkCi, MaxNumSapActivePairs, MaxNumSurfaceTypes,          // 005df6bf 00a02570 (zeroed info)
            Phys_ShouldCollideCallbackAddress);                                                 // 005df6e7 00a03f40
        RequirePhysicsSystem(0x005df6f1);
        W32(g_physics_system + 8, Phys_CollisionCallbackAddress);                               // 005df6f1 00a05670 m_collision_callback
        W32(g_physics_system + 0xc, Bits(0.05f));                                               // 005df706 00a05610 m_max_delta_t (c15a78, fld / fstp of a finite)
        W32(g_physics_system + 0x10, 8);                                                        // 005df70d 00a05630 m_max_vel_iters
        W32(G_BPM + 0x6c, g_standard_query);                                                    // 005df712 006f5240 g_broad_phase_terrain_query_callback
        phys_debug_callback = Phys_DebugCallbackAddress;                                        // 005df717 00417c80 -> 00a0e300
        surface_type_info_database_set(0x20, 0x20, 0.4f, 0.1f, 0, true);                        // 005df749 (c3b120, c6c0fc)
        surface_type_info_database_set(0x20, 0x21, 0.5f, 0.1f, 0, true);                        // 005df77b (c85208, c6c0fc)
        surface_type_info_database_set(0x21, 0x21, 0.5f, 0.1f, 0, true);                        // 005df7ad
        for (int i = 0; i < 0x20; ++i)                                                          // 005df7b7..005df8a4
        {
            float friction = Phys_SurfaceFriction(i);                                           // 005df7b8 00555fc0
            float bounce = Phys_SurfaceBounce(i);                                               // 005df7c2 006cb130
            surface_type_info_database_set(i, 0x20, friction, bounce, 1, false);                // 005df7e9..005df831 (inlined set)
            surface_type_info_database_set(i, 0x21, friction, bounce, 1, false);                // 005df859..005df89c
        }
    }

    // The dvar_t handles of Phys_Init's first call (005df34d..005df686) and Phys_EffectsInit's (00591520). Their
    // registrations ran in the boot catalog at this same retail call (CL_InitOnceForAllClients 00533bd8, DvarCatalog.g.cs);
    // a dvar the catalog did not register is a broken boot, not something to register here a second time.
    void BindDvars()
    {
        if (dvars_ is null)
            return;
        Dvar Find(string name, uint at) => dvars_.Dvar_FindVar(name) ??
            throw new T6GameTrap(at, $"Phys_Init: the boot catalog did not register {name}");
        phys_gravity = Find("phys_gravity", 0x005df393);
        phys_gravity_dir = Find("phys_gravity_dir", 0x005df3e2);
        phys_vehicleGravityMultiplier = Find("phys_vehicleGravityMultiplier", 0x005df42a);
        phys_vehicleDamageFroceScale = Find("phys_vehicleDamageFroceScale", 0x005df46d);
        phys_vehicleWheelEntityCollision = Find("phys_vehicleWheelEntityCollision", 0x005df487);
        phys_maxFloatTime = Find("phys_maxFloatTime", 0x005df4af);
        phys_buoyancyDistanceCutoff = Find("phys_buoyancyDistanceCutoff", 0x005df4f2);
        phys_piecesSpawnDistanceCutoff = Find("phys_piecesSpawnDistanceCutoff", 0x005df535);
        phys_buoyancyFloatHeightOffset = Find("phys_buoyancyFloatHeightOffset", 0x005df57d);
        phys_buoyancy = Find("phys_buoyancy", 0x005df597);
        phys_ragdoll_buoyancy = Find("phys_ragdoll_buoyancy", 0x005df5b1);
        phys_disableEntsAndDynEntsCollision = Find("phys_disableEntsAndDynEntsCollision", 0x005df5cb);
        g_debugRenderMask = Find("debugRenderMask", 0x005df5ed);
        g_debugRenderCollisionDistance = Find("debugRenderCollisionDistance", 0x005df635);
        enable_moving_paths = Find("enable_moving_paths", 0x005df64d);
        enable_new_prone_check = Find("enable_new_prone_check", 0x005df669);
        tu8_script_mover_workaround = Find("tu8_script_mover_workaround", 0x005df686);
        phys_impact_intensity_limit = Find("phys_impact_intensity_limit", 0x00591553);          // Phys_EffectsInit 005df690
        phys_impact_distance_cutoff = Find("phys_impact_distance_cutoff", 0x00591596);
        phys_impact_fx = Find("phys_impact_fx", 0x005915b1);
    }

    // ===== t6mp 004cbdc0: Phys_InitSoundAliases [t6zm 004dbd90] =====
    // For each surface pair i <= j of the 8 impact names: sound_aliases[pair index] = SND_HashName("phy_impact_<i>_<j>"),
    // and when that is 0, SND_HashName("phy_impact_<j>_<i>"). The pair index is the larger one's triangle number plus the
    // smaller (i < j: j(j+1)/2 + i, else i(i+1)/2 + j).
    void Phys_InitSoundAliases()
    {
        for (int i = 0; i < 8; ++i)                                                             // 004cbdd0
            for (int j = i; j < 8; ++j)                                                         // 004cbde0
            {
                int index = i < j ? j * (j + 1) / 2 + i : i * (i + 1) / 2 + j;                  // 004cbde0..004cbe02
                uint hash = T6SndHash.SND_HashName(Encoding.Latin1.GetBytes($"phy_impact_{s_impactSurfaceNames[i]}_{s_impactSurfaceNames[j]}"));
                sound_aliases[index] = hash;                                                    // 004cbe30
                if (hash == 0)                                                                  // 004cbe37
                    sound_aliases[index] = T6SndHash.SND_HashName(Encoding.Latin1.GetBytes($"phy_impact_{s_impactSurfaceNames[j]}_{s_impactSurfaceNames[i]}"));
            }
    }

    // ===== t6mp 009fe0b0: tlMemAlloc(0x380000, 0x10, 0) =====
    // The heap block of the pcf library: mapped once at the port's placeholder heap address.
    uint tlMemAlloc(uint size, uint alignment)
    {
        if ((BufferBase & (alignment - 1)) != 0)
            throw new T6GameTrap(0x005df69d, "tlMemAlloc: the placeholder buffer base is not aligned");
        Memory.Map(BufferBase, size, "G_PHYSICS_TOTAL_MEMORY_BUFFER");
        return BufferBase;
    }

    // ===== t6mp 00a01910: phys_memory_manager_init(buffer, size) [t6zm 009fdfb0] =====
    void phys_memory_manager_init(uint buffer, uint size)
    {
        uint manager = (buffer + 7) & 0xfffffff8;                                               // 00a01914
        g_phys_memory_buffer = buffer;                                                          // 00a01926
        g_phys_memory_buffer_size = size;                                                       // 00a0192c
        g_phys_memory_manager = manager;                                                        // 00a01932
        if (manager != 0)                                                                       // 00a01938
            phys_memory_manager_ctor(manager, manager + ManagerSize, buffer - (manager + ManagerSize) + size);   // 00a01942 00a01890
    }

    // ===== t6mp 00a01890: phys_memory_manager::phys_memory_manager(memory_buffer, size) [t6zm 009fdf30] =====
    // The read-write mutex count 1, the hash table empty (modulus 1), the allocate mutex free, the linear buffer
    // [memory_buffer, memory_buffer + size), no slot pool. (The preallocated headers are left as they are.)
    void phys_memory_manager_ctor(uint m, uint memoryBuffer, uint size)
    {
        W32(m + MgrMapMutex, 1);                                                                // 00a01892
        for (uint i = 0; i < SlotPoolHashSize; ++i) W32(m + MgrMap + 4 * i, 0);                 // 00a018a8 (twice: 00a018e5)
        W32(m + MgrMap + MapHighest, 0);                                                        // 00a018b2
        W32(m + MgrMap + MapTotal, 0);                                                          // 00a018b8
        W32(m + MgrMap + MapMod, 1);                                                            // 00a018be
        W32(m + MgrAllocMutex, 0);                                                              // 00a018c8
        W32(m + MgrStart, memoryBuffer);                                                        // 00a018d0
        W32(m + MgrCur, memoryBuffer);                                                          // 00a018d2
        W32(m + MgrEnd, memoryBuffer + size);                                                   // 00a018d5
        W32(m + MgrPoolCount, 0);                                                               // 00a018d8
        W32(m + MgrPreallocCount, 0);                                                           // 00a018ff
    }

    // ===== t6mp 00a015e0: phys_memory_manager::allocate(size, alignment) [t6zm 009fdc80] =====
    // The aligned current pointer; past the buffer's end (unsigned, 32-bit) 0, else the current pointer moves past the block.
    uint phys_memory_manager_allocate(uint m, uint size, uint alignment)
    {
        uint mask = alignment - 1;                                                              // 00a015e6
        uint block = unchecked((U32(m + MgrCur) + mask) & ~mask);                               // 00a015f6..00a015fb
        uint next = unchecked(size + block);                                                    // 00a01601
        if (next > U32(m + MgrEnd))                                                             // 00a01603 ja
            return 0;
        W32(m + MgrCur, next);                                                                  // 00a0160f lock cmpxchg
        return block;
    }

    // ===== t6mp 00a01640: phys_memory_manager::allocate_slot_pool [t6zm 009fdce0] =====
    uint phys_memory_manager_allocate_slot_pool(uint m)
    {
        uint count = U32(m + MgrPreallocCount);                                                 // 00a01673
        uint pool;
        if ((int)count < PreallocatedSlotPools)                                                 // 00a01679
        {
            pool = m + MgrPrealloc + count * 0x10;                                              // 00a01683
            W32(m + MgrPreallocCount, count + 1);                                               // 00a0168a
        }
        else
            pool = phys_memory_manager_allocate(m, 0x10, 8);                                    // 00a01698
        W32(m + MgrPoolCount, U32(m + MgrPoolCount) + 1);                                       // 00a0169f
        return pool;
    }

    // ===== t6mp 00a016d0: phys_memory_manager::get_slot_pool(slot_size, slot_alignment) [t6zm 009fdd70] =====
    // key = slot_alignment << 16 | slot_size; the pool of that key in the hash table, else a new one (its free list empty,
    // tag 0) added to the table. (The read lock and the write lock are taken and released around the two lookups.)
    uint phys_memory_manager_get_slot_pool(uint m, uint slotSize, uint slotAlignment)
    {
        uint key = (slotAlignment << 16) | slotSize;                                            // 00a016e0
        uint pool = HashFind(m, key);                                                           // 00a016f2..00a0171a
        if (pool != 0)
            return pool;                                                                        // 00a017e2
        pool = HashFind(m, key);                                                                // 00a01769 (under the write lock)
        if (pool == 0)
        {
            pool = phys_memory_manager_allocate_slot_pool(m);                                   // 00a01796
            if (pool == 0)
                throw new T6GameTrap(0x00a0179e, "get_slot_pool: no memory for a slot pool header (retail writes through null)");
            W32(pool, 0);                                                                       // 00a0179e m_first_free_slot.m_ptr
            W32(pool + 4, 0);                                                                   // 00a017a7 m_tag
            W32(pool + 8, key);                                                                 // 00a017ae m_map_key
            minspec_hash_table_add(m + MgrMap, pool);                                           // 00a017b1 00a019c0
        }
        return pool;
    }

    uint HashFind(uint m, uint key)
    {
        uint pool = U32(m + MgrMap + 4 * (key % U32(m + MgrMap + MapMod)));
        while (pool != 0 && U32(pool + 8) != key)
            pool = U32(pool + 0xc);
        return pool;
    }

    // ===== t6mp 00a019c0: minspec_hash_table<phys_slot_pool,64>::add(key, entry) [t6zm 009fe060] =====
    // Gathers the new entry and every chained entry (bucket order, chain order), empties the table, then picks the
    // modulus in [count, 64) with the fewest total collisions (the sum over entries of their bucket's running count; ties
    // keep the smaller modulus; with 64 or more entries the modulus is the count itself), and re-chains every entry in
    // gather order at the head of its bucket.
    void minspec_hash_table_add(uint table, uint entry)
    {
        var entries = new List<uint> { entry };                                                 // 00a019e2
        for (uint b = 0; b < SlotPoolHashSize; ++b)                                             // 00a019f0
        {
            for (uint e = U32(table + 4 * b); e != 0; e = U32(e + 0xc))
                entries.Add(e);
            W32(table + 4 * b, 0);                                                              // 00a01a03
        }
        if (entries.Count > SlotPoolHashSize)
            throw new T6GameTrap(0x00a019f7, "minspec_hash_table::add: more than 64 slot pools overflow retail's stack array");
        uint n = (uint)entries.Count;
        W32(table + MapMod, n);                                                                 // 00a01a15
        W32(table + MapHighest, HashNoCollisions);                                              // 00a01a1b
        W32(table + MapTotal, HashNoCollisions);                                                // 00a01a21
        if (n < SlotPoolHashSize)                                                               // 00a01a2d
        {
            uint best = HashNoCollisions;                                                       // 00a01a32
            var counts = new uint[SlotPoolHashSize];
            for (uint mod = n; mod < SlotPoolHashSize; ++mod)                                   // 00a01a36..00a01aad
            {
                Array.Clear(counts, 0, (int)mod);                                               // 00a01a45
                uint total = 0, highest = 0;
                foreach (uint e in entries)                                                     // 00a01a55
                {
                    uint c = ++counts[U32(e + 8) % mod];
                    if (c > highest) highest = c;
                    total += c;
                }
                if (total < best)                                                               // 00a01a89 jae
                {
                    W32(table + MapMod, mod);
                    W32(table + MapHighest, highest);
                    best = total;
                    W32(table + MapTotal, total);
                }
            }
        }
        uint modulus = U32(table + MapMod);
        foreach (uint e in entries)                                                             // 00a01ab5
        {
            uint bucket = table + 4 * (U32(e + 8) % modulus);
            W32(e + 0xc, U32(bucket));
            W32(bucket, e);
        }
    }

    // ===== t6mp 00a01af0: phys_slot_pool::allocate_slot [t6zm 009fe190] =====
    // The head of the free list (the next link is the slot's first word; the tag counts the changes); an empty list takes
    // a new block of the key's size / alignment from the linear buffer (0 when it is exhausted).
    uint phys_slot_pool_allocate_slot(uint pool)
    {
        uint slot = U32(pool);                                                                  // 00a01b08
        if (slot == 0)                                                                          // 00a01b19
        {
            uint key = U32(pool + 8);                                                           // 00a01b54
            return phys_memory_manager_allocate(g_phys_memory_manager, key & 0xffff, key >> 16);// 00a01b67
        }
        W32(pool, U32(slot));                                                                   // 00a01b3d lock cmpxchg8b
        W32(pool + 4, U32(pool + 4) + 1);
        return slot;
    }

    // ===== t6mp 00a01950: phys_slot_pool::free_slot(slot) [t6zm 009fdff0] =====
    void phys_slot_pool_free_slot(uint pool, uint slot)
    {
        W32(slot, U32(pool));                                                                   // 00a01983
        W32(pool, slot);                                                                        // 00a0199c lock cmpxchg8b
        W32(pool + 4, U32(pool + 4) + 1);
    }

    // ===== t6mp 00a017f0 / 00a01810 / 00a01830: PMM_PERM_ALLOCATE / PMM_ALLOC / PMM_FREE [t6zm 009fde90 / 009fdeb0 / 009fded0] =====
    public uint PMM_PERM_ALLOCATE(uint size, uint alignment) => phys_memory_manager_allocate(g_phys_memory_manager, size, alignment);
    public uint PMM_ALLOC(uint size, uint alignment) =>
        phys_slot_pool_allocate_slot(phys_memory_manager_get_slot_pool(g_phys_memory_manager, size, alignment));
    public void PMM_FREE(uint block, uint size, uint alignment) =>
        phys_slot_pool_free_slot(phys_memory_manager_get_slot_pool(g_phys_memory_manager, size, alignment), block);

    // ===== t6mp 00a0e480: phys_task_manager_init [t6zm 00a0ab20] =====
    void phys_task_manager_init()
    {
        g_phys_task_manager_inited = 1;                                                         // 00a0e482
        g_phys_task_manager_batch_Module = g_phys_task_manager_batch_Input = g_phys_task_manager_batch_Output = 0;
    }

    // ===== t6mp 00a056a0 -> 00a0dcd0: phys_sys::phys_init [t6zm 00a01d90 -> 00a0a380] =====
    void phys_sys_phys_init()
    {
        uint system = PMM_PERM_ALLOCATE(PhysicsSystemSize, PhysicsSystemAlignment);             // 00a0dcfa
        g_physics_system = system != 0 ? physics_system_ctor(system) : 0;                       // 00a0dd18 / 00a0dd34
    }

    void RequirePhysicsSystem(uint at)
    {
        if (g_physics_system == 0 || G_BPM == 0)
            throw new T6GameTrap(at, "Phys_Init: the physics memory could not hold the physics system (retail writes through null)");
    }

    // ===== t6mp 00a0dae0: physics_system::physics_system [t6zm 00a0a190] =====
    // m_flags 0 +0, m_outside_sub_delta_t 0 +4, m_collision_callback 0 +8, m_max_delta_t 0.051282052 +0xc (cc3428),
    // m_max_vel_iters 8 +0x10, m_max_vel_pos_iters 4 +0x14, m_environment_rigid_body +0x20 (set), the contact search tree
    // empty +0x180, twelve free lists (dummy head linked to itself, count 0) at +0x184 + 0xc i (user rigid bodies, rigid
    // bodies, contact / point / hinge / distance / ragdoll / wheel / custom orientation / custom path / angular actuator /
    // upright constraints), the two contact point buffers +0x214 / +0x22c (empty, their mutex count 1), the high waters 0.
    uint physics_system_ctor(uint s)
    {
        W32(s + 0x180, 0);                                                                      // 00a0db11
        for (uint list = s + 0x184; list <= s + 0x208; list += 0xc)                             // 00a0db0b..00a0dbba
        {
            W32(list + 4, list);
            W32(list, list);
            W32(list + 8, 0);
        }
        for (uint b = s + 0x214; b <= s + 0x22c; b += 0x18)                                     // 00a0dbbf..00a0dc06
        {
            W32(b, 0); W32(b + 4, 0); W32(b + 8, 0); W32(b + 0xc, 0);
            W32(b + 0x10, 1);
            W32(b + 0x14, 0);
        }
        W32(s + 4, Bits(0.0f));                                                                 // 00a0dc0c (fldz)
        W32(s, 0);                                                                              // 00a0dc14
        W32(s + 8, 0);                                                                          // 00a0dc16
        W32(s + 0xc, 0x3d520d21);                                                               // 00a0dc22 (cc3428)
        W32(s + 0x10, 8);                                                                       // 00a0dc25
        W32(s + 0x14, 4);                                                                       // 00a0dc2c
        environment_rigid_body_set(s + 0x20);                                                   // 00a0dc33 00a0ad00
        W32(s + 0x24c, 0);                                                                      // 00a0dc38
        W32(s + 0x250, 0);                                                                      // 00a0dc3e
        return s;
    }

    // ===== t6mp 00a0ad00: environment_rigid_body::set [t6zm 00a073b0] =====
    // The environment body: zero velocities / forces (PHYS_ZERO_VEC 03438460, never written: zero), the orientation the
    // rows of PHYS_IDENTITY_MATRIX (02be2750: x, y, z unit rows; its w row 02be2740 is never written, so the position is
    // the origin), 0.033898305 at +0xf8 (cc33f8) and flag 0x10 at +0xfc.
    void environment_rigid_body_set(uint b)
    {
        W32(b + 0xf0, Bits(0.0f));                                                              // 00a0ad05
        W32(b + 0xfc, 0);                                                                       // 00a0ad0b
        Zero3(b + 0x70);                                                                        // 00a0ad15..00a0ad31
        for (uint row = 0; row < 4; ++row)                                                      // 00a0ad34 004d27c0 (3 of 4 floats per row)
            for (uint c = 0; c < 3; ++c)
                W32(b + 0x30 + 0x10 * row + 4 * c, row == c ? Bits(1.0f) : 0);
        for (uint c = 0; c < 3; ++c) W32(b + 4 * c, U32(b + 0x60 + 4 * c));                    // 00a0ad39..00a0ad4a
        Zero3(b + 0x10);                                                                        // 00a0ad4d
        W32(b + 0x20, Bits(0.0f));                                                              // 00a0ad6a
        Zero3(b + 0x90); Zero3(b + 0xa0); Zero3(b + 0xb0); Zero3(b + 0xc0); Zero3(b + 0x80);    // 00a0ad6d..00a0ae1b
        W32(b + 0xfc, U32(b + 0xfc) | 0x10);                                                    // 00a0ae27
        W32(b + 0xf8, 0x3d0ad8f3);                                                              // 00a0ae2e (cc33f8)
        W32(b + 0x104, 0);                                                                      // 00a0ae34
        W32(b + 0x124, 0);                                                                      // 00a0ae3e
    }

    void Zero3(uint a) { W32(a, 0); W32(a + 4, 0); W32(a + 8, 0); }

    // ===== t6mp 00a03f40: broad_phase_system_init(info, should_collide) [t6zm 00a005e0] =====
    void broad_phase_system_init(int maxNumGjkCi, int maxNumSapActivePairs, int maxNumSurfaceTypes, uint shouldCollide)
    {
        BreakHereBroadPhase = true;                                                             // 00a03f48
        G_BPM = broad_phase_memory_allocate_buffer(maxNumGjkCi, maxNumSapActivePairs, maxNumSurfaceTypes);   // 00a03f4f 00a05550
        uint sap = PMM_PERM_ALLOCATE(SweepAndPruneSize, SweepAndPruneAlignment);                // 00a03f5d
        if (sap != 0)
        {
            W32(sap, 0);                                                                        // 00a03f6b m_sap_node_allocator.m_count
            W32(sap + 0x14, 0);                                                                 // 00a03f6d m_active_pair_allocator.m_count
        }
        g_axis_aligned_sweep_and_prune = sap;                                                   // 00a03f7a
        uint bpm = G_BPM;
        W32(bpm + 0x6c, 0);                                                                     // 00a03f82 g_broad_phase_terrain_query_callback
        W32(bpm + 0x70, 0);                                                                     // 00a03f85 g_list_bpb
        W32(bpm + 0x74, 0);                                                                     // 00a03f88 g_list_bpb_count
        phys_free_list_remove_all(bpm + 0x38, 0x80, 0x10);                            // 00a03f8b broad_phase_info
        phys_free_list_remove_all(bpm + 0x44, 0x70, 0x10);                            // 00a03f93 broad_phase_group
        phys_free_list_remove_all(bpm + 0x50, 0x14, 4);                               // 00a03f9b broad_phase_collision_pair
        bpei_database_purge(bpm + 0x5c);                                                        // 00a03fa3 00457d80
        W32(bpm + 0x78, 0);                                                                     // 00a03fa8 m_memory_high_water
        if (sap == 0)
            throw new T6GameTrap(0x00a03fb3, "broad_phase_system_init: no memory for the sweep and prune (retail writes through null)");
        W32(sap + 4, 0); W32(sap + 8, 0); W32(sap + 0xc, 0);                                    // 00a03fb3 the x / y / z lists
        W32(sap + 0x1c, 0); W32(sap + 0x20, 0); W32(sap + 0x24, 0);                             // 00a03fbc the active pair lists
        W32(sap + 0x18, (uint)maxNumSapActivePairs);                                            // 00a03fc5 m_max_num_active_pairs
        W32(sap + 0x10, shouldCollide);                                                         // 00a03fd4 m_should_collide_callback
    }

    // ===== t6mp 00a05550: broad_phase_memory::allocate_buffer(info) [t6zm 00a01c40] =====
    uint broad_phase_memory_allocate_buffer(int maxNumGjkCi, int maxNumSapActivePairs, int maxNumSurfaceTypes)
    {
        uint bpm = PMM_PERM_ALLOCATE(BroadPhaseMemorySize, BroadPhaseMemoryAlignment);          // 00a05559
        if (bpm == 0)
            throw new T6GameTrap(0x00a0557d, "broad_phase_memory::allocate_buffer: no memory (retail writes through null)");
        broad_phase_memory_ctor(bpm);                                                           // 00a05569 00a04e70
        W32(bpm + 0x34, 0);                                                                     // 00a0557d gjk cache m_list_head
        W32(bpm + 0x30, (uint)(maxNumSapActivePairs + maxNumGjkCi));                            // 00a05580 m_max_num_gjk_ci
        int infos = maxNumSurfaceTypes * (maxNumSurfaceTypes + 1) / 2;                          // 00a05586..00a0558f
        W32(bpm + 0xa4, (uint)maxNumSurfaceTypes);                                              // 00a05591
        W32(bpm + 0xa8, (uint)infos);                                                           // 00a05597
        if (infos <= 0)                                                                         // 00a0559f
        {
            W32(bpm + 0xa0, 0);
            return bpm;
        }
        uint table = PMM_PERM_ALLOCATE((uint)infos << 4, 4);                                    // 00a055a7
        W32(bpm + 0xa0, table);                                                                 // 00a055b1 g_surface_type_info_database
        if (table == 0)
            throw new T6GameTrap(0x00a055c9, "broad_phase_memory::allocate_buffer: no memory for the surface table (retail writes through null)");
        for (int i = 0; i < infos; ++i)                                                         // 00a055c3
        {
            uint info = table + (uint)i * 0x10;
            W32(info, Bits(0.0f));                                                              // 00a055c9 fst (fldz)
            W32(info + 4, Bits(0.0f));                                                          // 00a055cf
            W32(info + 8, 0);                                                                   // 00a055d2
            W8(info + 0xc, 0);                                                                  // 00a055d5
        }
        return bpm;
    }

    // ===== t6mp 00a04e70: broad_phase_memory::broad_phase_memory [t6zm 00a01560] =====
    void broad_phase_memory_ctor(uint m)
    {
        W32(m + 0xc, m);                                                                        // g_bp_auto_activate_mutex.ThisPtr
        W32(m, 0); W32(m + 4, 0); W32(m + 8, 0);
        W32(m + 0x10, 0); W32(m + 0x14, 0); W32(m + 0x18, 0); W32(m + 0x1c, 0);
        W32(m + 0x20, m + 0x10);                                                                // g_bp_gjk_cache_mutex.ThisPtr
        W32(m + 0x28, 0); W32(m + 0x2c, 0);                                                     // the gjk cache list count, tree root
        foreach (uint list in new[] { m + 0x38, m + 0x44, m + 0x50 })                           // info / group / collision pair lists
        {
            W32(list + 8, 0);
            W32(list + 4, list);
            W32(list, list);
        }
        W32(m + 0x5c, 0); W32(m + 0x60, 0); W32(m + 0x68, 1); W32(m + 0x64, 0);                 // bpei database
        W32(m + 0x7c, 0); W32(m + 0x84, 0); W32(m + 0x80, m + 0x7c);                            // g_list_phys_collide_data
        W32(m + 0x88, 0); W32(m + 0x8c, 0); W32(m + 0x90, 0); W32(m + 0x94, 0);                 // g_collision_memory_buffer
        W32(m + 0x98, 1); W32(m + 0x9c, 0);
    }

    // ===== t6mp 00a04cd0 / 00a07600 / 00a04d10 / 0049ddc0: phys_free_list<T>::remove_all =====
    // Unlinks the first node until the list is empty (count - 1 each), each freed to the slot pool of its node size.
    void phys_free_list_remove_all(uint list, uint nodeSize, uint nodeAlignment)
    {
        while (U32(list + 4) != list)
        {
            uint node = U32(list + 4);
            W32(list + 8, U32(list + 8) - 1);
            uint next = U32(node + 4), prev = U32(node);
            W32(prev + 4, next);
            W32(next, prev);
            PMM_FREE(node, nodeSize, nodeAlignment);
        }
    }

    // ===== t6mp 00457d80: bpei_database_t::purge_database [t6zm 00612b50] =====
    // Every environment info of the list (+8) is removed from the map (00511880) and freed (0x24 / 4); then the list is
    // empty. At Phys_Init the database is new, so the list is empty.
    void bpei_database_purge(uint database)
    {
        if (U32(database + 8) != 0)
            throw new T6GameTrap(0x00457d99, "bpei_database_t::purge_database over a non-empty database (PHYS-BROAD)");
        W32(database + 8, 0);                                                                   // 00457db5
    }

    // ===== t6mp 0068b390: surface_type_info_database_set(a, b, info) [t6zm 006d1e10] =====
    // The pair's 16-byte record: friction, bounce, solver priority, no-overflow-error (the record's 3 padding bytes are
    // the caller's stack, never read: the port's stay 0). A null database only sets break_here (then retail crashes).
    void surface_type_info_database_set(int a, int b, float friction, float bounce, uint solverPriority, bool noOverflowError)
    {
        uint database = U32(G_BPM + 0xa0);
        if (database == 0)                                                                      // 0068b398
        {
            BreakHereSurfaceDatabase = true;
            throw new T6GameTrap(0x0068b3a1, "surface_type_info_database_set: no surface-type database");
        }
        int index = a >= b ? a * (a + 1) / 2 + b : b * (b + 1) / 2 + a;                         // 0068b3b0..0068b3ce
        uint info = database + (uint)index * 0x10;
        W32(info, Bits(friction));                                                              // 0068b3e2 movq
        W32(info + 4, Bits(bounce));
        W32(info + 8, solverPriority);                                                          // 0068b3eb movq
        W8(info + 0xc, noOverflowError ? (byte)1 : (byte)0);
    }

    // ===== t6mp 00555fc0: the friction of a surface type [t6zm 00610240] =====
    // Jump table 00556038 over type - 6 (0..13): 0.9 (6, 10, 11), 0.75 (12), 0.8 (14, 19), else 1.0.
    public static float Phys_SurfaceFriction(int surfaceType) => (surfaceType - 6) switch
    {
        0 or 4 or 5 => 0.9f,                                                                    // 00556000 (c134ac)
        6 => 0.75f,                                                                             // 00555fda (d309dc)
        8 or 13 => 0.8f,                                                                        // 00555fed (c61854)
        _ => 1.0f,                                                                              // 00556013 (c6bca8)
    };

    // ===== t6mp 006cb130: the bounce of a surface type [t6zm 0067dae0] =====
    // Jump table 006cb1a8 over type - 6 (0..13): 0.3 (6, 10, 11), 0.1 (14), 0.2 (19), else 1.0.
    public static float Phys_SurfaceBounce(int surfaceType) => (surfaceType - 6) switch
    {
        0 or 4 or 5 => 0.3f,                                                                    // 006cb170 (c43474)
        8 => 0.1f,                                                                              // 006cb15d (c6c0fc)
        13 => 0.2f,                                                                             // 006cb14a (c5d35c)
        _ => 1.0f,                                                                              // 006cb183 (c6bca8)
    };

    // ===== t6mp 008e9ed0: a new PhysObjUserData (phys_free_list<PhysObjUserData>::add, then cleared) =====
    // A 0x150 / 0x10 node from the memory manager (0 when there is none): its +0x18 / +0x1c and +0xb0 words cleared, linked
    // at the head of physGlob.objects (m_prev = &physGlob, m_next = the old first; count + 1); the user data is the node +
    // 0x10, cleared whole (0x140 bytes). ("Create user data 0x%X" goes to the debug print 00909e90, a bare ret.)
    public uint PhysObjUserData_Add()
    {
        uint node = PMM_ALLOC(PhysObjNodeSize, PhysObjNodeAlignment);                           // 008e9ed8 00a01810
        if (node == 0)                                                                          // 008e9ee2
            return 0;
        W32(node + 0x18, 0);                                                                    // 008e9ee6
        W32(node + 0x1c, 0);                                                                    // 008e9ee9
        uint userData = node + PhysObjUserDataOffset;                                           // 008e9eec
        W32(userData + 0xa0, 0);                                                                // 008e9eef
        W32(node, PhysGlob);                                                                    // 008e9ef5
        W32(node + 4, U32(ObjectsNext));                                                        // 008e9f01
        W32(U32(ObjectsNext), node);                                                            // 008e9f0a the old first's m_prev
        W32(ObjectsCount, U32(ObjectsCount) + 1);                                               // 008e9f0c
        W32(ObjectsNext, node);                                                                 // 008e9f12
        if (userData == 0)                                                                      // 008e9f17
            return 0;
        Memory.Span(userData, (int)PhysObjUserDataSize).Clear();                                // 008e9f26 memset
        return userData;
    }

    // ===== t6mp 005438ec..00543908 (Phys_ObjDestroy's tail): a PhysObjUserData unlinked and freed =====
    public void PhysObjUserData_Remove(uint userData)
    {
        W32(ObjectsCount, U32(ObjectsCount) - 1);                                               // 005438ec
        uint node = userData - PhysObjUserDataOffset;
        uint next = U32(node + 4), prev = U32(node);                                            // 005438f2 / 005438f5
        W32(prev + 4, next);                                                                    // 00543902
        W32(next, prev);                                                                        // 00543906
        PMM_FREE(node, PhysObjNodeSize, PhysObjNodeAlignment);                                  // 00543908 00a01830
    }

    // ===== t6mp 0049ddc0: phys_free_list<PhysObjUserData>::remove_all (physGlob's destructor 00b53190) =====
    public void PhysObjUserData_RemoveAll() => phys_free_list_remove_all(PhysGlob, PhysObjNodeSize, PhysObjNodeAlignment);

    /// <summary>physGlob.userRigidBodies[i] (t6mp 00d67e64 + 4 i).</summary>
    public uint UserRigidBody(int i) => U32(UserRigidBodies + 4 * (uint)i);

    /// <summary>The memory manager's linear buffer: next free byte and end (what is left of the 0x380000 bytes).</summary>
    public uint BufferCurrent => U32(g_phys_memory_manager + MgrCur);
    public uint BufferEnd => U32(g_phys_memory_manager + MgrEnd);
}

internal sealed partial class T6ServerGame
{
    /// <summary>The process's physics world (physGlob, T6PhysWorld), shared with the cgame and every later server game.</summary>
    internal T6PhysWorld PhysWorld => env_.PhysWorld;
}
