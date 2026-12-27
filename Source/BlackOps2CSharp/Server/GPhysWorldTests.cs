using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // PHYS-WORLD (GPhysWorld.cs) against GPhysWorldOracle.g.cs (Tests/WeaponOracle/phys_world_oracle.py: t6mp's Phys_Init
    // 005df320 and the memory operations whole in unicorn): the dvar registrations, the world Phys_Init builds (every byte
    // retail writes into the 0x380000-byte buffer, physGlob, the globals, the sound aliases), a replay of 629 memory
    // operations (slot pools past the 28 preallocated headers, slot reuse, PhysObjUserData add / remove / remove_all, the
    // buffer run to exhaustion), and the lifecycle: one world per process, kept by every server game and cgame.
    [HudSuite("phys-world")]
    static void CheckPhysWorld(T6HudRig rig)
    {
        static string Hex(uint v) => v.ToString("x8");
        var g = rig.Game;
        T6PhysWorld world = g.PhysWorld;

        // ---- Phys_Init's registrations (005df34d..005df686, Phys_EffectsInit 00591520) in the process's dvar system
        int bad = 0;
        foreach (var d in PhysWorldOracleDvars)
        {
            Dvar? dvar = g.Dvars.Dvar_FindVar(d.Name);
            bool ok = dvar != null && (int)dvar.Type == d.Type && dvar.Flags == d.Flags && dvar.Reset.W0 == d.V0 &&
                (d.Type != (int)DvarType.Float3 || (dvar.Reset.W1 == d.V1 && dvar.Reset.W2 == d.V2)) &&
                d.Type switch
                {
                    (int)DvarType.Bool => true,
                    (int)DvarType.Enum => dvar.Domain.StringCount == (int)d.Min,
                    _ => dvar.Domain.W0 == d.Min && dvar.Domain.W1 == d.Max,
                };
            if (!ok && ++bad <= 5)
                Console.WriteLine($"[phys-world] {d.Name}: {(dvar == null ? "missing" : $"type {dvar.Type} flags {dvar.Flags:x} reset {Hex(dvar.Reset.W0)} {Hex(dvar.Reset.W1)} {Hex(dvar.Reset.W2)} domain {Hex(dvar.Domain.W0)} {Hex(dvar.Domain.W1)}")}");
        }
        rig.CheckEqual(bad, 0, $"the {PhysWorldOracleDvars.Length} registrations of Phys_Init / Phys_EffectsInit: type, default, domain, flags as t6mp registers them");
        rig.Check(ReferenceEquals(world.phys_gravity, g.Dvars.Dvar_FindVar("phys_gravity")) &&
            ReferenceEquals(world.phys_gravity_dir, g.Dvars.Dvar_FindVar("phys_gravity_dir")) &&
            ReferenceEquals(world.phys_impact_fx, g.Dvars.Dvar_FindVar("phys_impact_fx")),
            "the world keeps the dvar_t handles of the registered dvars (phys_gravity 02be2df8, phys_gravity_dir 02c02e18, ...)");

        // ---- the world a first Phys_Init builds, byte for byte where retail writes
        var fresh = new T6PhysWorld(null);
        rig.Check(!fresh.physInited && fresh.ObjectCount == 0 && fresh.U32(T6PhysWorld.PhysGlob) == T6PhysWorld.PhysGlob &&
            fresh.U32(T6PhysWorld.PhysGlob + 4) == T6PhysWorld.PhysGlob, "process start: physGlob's dummy head links to itself, physInited clear");
        fresh.Phys_Init();
        rig.CheckEqual(fresh.BufferCurrent, PhysWorldOracleBuffer + PhysWorldOracleUsedAfterInit, "Phys_Init's permanent blocks end where t6mp's do");
        bad = 0;
        for (int i = 0; i < PhysWorldOracleInit.Length; i += 3)
        {
            uint at = PhysWorldOracleBuffer + PhysWorldOracleInit[i], mask = PhysWorldOracleInit[i + 2];
            uint value = fresh.U32(at) & mask;
            if (value != PhysWorldOracleInit[i + 1] && ++bad <= 5)
                Console.WriteLine($"[phys-world] init +{PhysWorldOracleInit[i]:x}: {Hex(value)} expected {Hex(PhysWorldOracleInit[i + 1])} (mask {Hex(mask)})");
        }
        rig.CheckEqual(bad, 0, $"the {PhysWorldOracleInit.Length / 3} dwords t6mp writes into the buffer (manager, physics system, broad phase, surface table, sweep and prune)");
        rig.CheckEqual(GlobWords(fresh), string.Join(" ", PhysWorldOracleGlob.Select(Hex)), "physGlob after Phys_Init");
        bad = 0;
        for (int i = 0; i < PhysWorldOracleGlobals.Length; i += 3)
        {
            uint address = PhysWorldOracleGlobals[i], expected = PhysWorldOracleGlobals[i + 2];
            uint actual = address switch
            {
                0x02c02e29 => fresh.physInited ? 1u : 0u,
                0x02c02e28 => fresh.BreakHereSurfaceDatabase ? 1u : 0u,
                0x03438304 => fresh.BreakHereBroadPhase ? 1u : 0u,
                0x034382a0 => fresh.g_phys_memory_buffer,
                0x034382a4 => fresh.g_phys_memory_buffer_size,
                0x034382a8 => fresh.g_phys_memory_manager,
                0x03438500 => fresh.g_physics_system,
                0x03438318 => fresh.G_BPM,
                0x0343831c => fresh.g_axis_aligned_sweep_and_prune,
                0x0343861c => (uint)fresh.g_phys_task_manager_inited,
                0x03438610 => fresh.g_phys_task_manager_batch_Module,
                0x03438614 => fresh.g_phys_task_manager_batch_Input,
                0x03438618 => fresh.g_phys_task_manager_batch_Output,
                0x03438560 => fresh.phys_debug_callback,
                _ => 0xdeadbeef,
            };
            if (actual != expected && ++bad <= 5)
                Console.WriteLine($"[phys-world] global {Hex(address)}: {Hex(actual)} expected {Hex(expected)}");
        }
        rig.CheckEqual(bad, 0, $"the {PhysWorldOracleGlobals.Length / 3} globals Phys_Init sets");
        rig.CheckEqual(string.Join(" ", fresh.sound_aliases.Select(Hex)), string.Join(" ", PhysWorldOracleSoundAliases.Select(Hex)),
            "Phys_InitSoundAliases: the 36 impact alias hashes");
        // Capacities (the values the oracle's buffer already holds, named): 0x800 + 0x800 GJK cache infos, 0x23 surface
        // types (630 pair records), 0x800 SAP active pairs, 8 / 4 solver iterations, a 0.05 s step.
        rig.Check(fresh.U32(fresh.G_BPM + 0x30) == 0x1000 && fresh.U32(fresh.G_BPM + 0xa4) == 0x23 && fresh.U32(fresh.G_BPM + 0xa8) == 630 &&
            fresh.U32(fresh.g_axis_aligned_sweep_and_prune + 0x18) == 0x800 && fresh.U32(fresh.g_physics_system + 0x10) == 8 &&
            fresh.U32(fresh.g_physics_system + 0x14) == 4 && fresh.U32(fresh.g_physics_system + 0xc) == BitConverter.SingleToUInt32Bits(0.05f) &&
            fresh.BufferEnd == T6PhysWorld.BufferBase + T6PhysWorld.TotalMemoryBufferSize,
            "capacities: 0x1000 GJK infos, 0x23 surface types (630 pairs), 0x800 SAP pairs, 8 / 4 iterations, 0.05 s, 0x380000 bytes");

        // ---- the memory operations, replayed
        bad = 0;
        int ops = PhysWorldOracleOps.Length / 5;
        for (int i = 0; i < ops; ++i)
        {
            uint kind = PhysWorldOracleOps[5 * i], a = PhysWorldOracleOps[5 * i + 1], b = PhysWorldOracleOps[5 * i + 2],
                c = PhysWorldOracleOps[5 * i + 3], expected = PhysWorldOracleOps[5 * i + 4];
            uint actual = 0;
            switch (kind)
            {
                case 1: actual = fresh.PMM_ALLOC(a, b); break;
                case 2: fresh.PMM_FREE(a, b, c); break;
                case 3: actual = fresh.PMM_PERM_ALLOCATE(a, b); break;
                case 4: actual = fresh.PhysObjUserData_Add(); break;
                case 5: fresh.PhysObjUserData_Remove(a); break;
                case 6: fresh.PhysObjUserData_RemoveAll(); break;
            }
            if (actual != expected && ++bad <= 5)
                Console.WriteLine($"[phys-world] op {i} kind {kind} ({Hex(a)} {Hex(b)} {Hex(c)}): {Hex(actual)} expected {Hex(expected)}");
        }
        rig.CheckEqual(bad, 0, $"{ops} memory operations return t6mp's blocks (0 once the buffer is exhausted)");
        rig.CheckEqual(fresh.BufferCurrent, PhysWorldOracleBuffer + PhysWorldOracleUsedFinal, "the linear buffer ends where t6mp's does");
        var expectedWords = new Dictionary<uint, uint>();
        for (int i = 0; i < PhysWorldOracleFinal.Length; i += 2)
            expectedWords[PhysWorldOracleFinal[i]] = PhysWorldOracleFinal[i + 1];
        bad = 0;
        for (uint o = 0; o < PhysWorldOracleUsedFinal; o += 4)
        {
            uint actual = fresh.U32(PhysWorldOracleBuffer + o);
            uint expected = expectedWords.TryGetValue(o, out uint v) ? v : 0;
            if (actual != expected && ++bad <= 5)
                Console.WriteLine($"[phys-world] final +{o:x}: {Hex(actual)} expected {Hex(expected)}");
        }
        rig.CheckEqual(bad, 0, "the whole used buffer after the operations (slot pool headers, hash table, free lists, user data links)");
        rig.CheckEqual(GlobWords(fresh), string.Join(" ", PhysWorldOracleFinalGlob.Select(Hex)), "physGlob after the operations");

        // ---- lifecycle: one world per process, kept across server games and cgames
        rig.Check(world.physInited && world.g_physics_system == PhysWorldOracleBuffer + 0x2f0 && world.G_BPM == PhysWorldOracleBuffer + 0x550,
            "the process's world was built once at boot (CL_InitOnceForAllClients' Phys_Init)");
        uint current = world.BufferCurrent, system = world.g_physics_system;
        int objects = world.ObjectCount;
        world.timeLastSnapshot = 1234;
        world.timeLastUpdate = 5678;
        world.Phys_Init();                                                                      // a new cgame: CG_Init 00506aec
        rig.Check(world.timeLastSnapshot == 0 && world.timeLastUpdate == 0 && world.BufferCurrent == current &&
            world.g_physics_system == system && world.ObjectCount == objects,
            "a cgame's Phys_Init (CG_Init 00506aec) only zeroes physGlob.timeLastSnapshot / timeLastUpdate; the world stays");
        rig.NewWorld();                                                                         // a new server game (a new match)
        rig.Check(!ReferenceEquals(rig.Game, g) && ReferenceEquals(rig.Game.PhysWorld, world),
            "a new server game on the same client host reaches the same world (physGlob is the process's)");
    }

    static string GlobWords(T6PhysWorld world) =>
        string.Join(" ", Enumerable.Range(0, T6PhysWorld.PhysGlobSize / 4).Select(i => world.U32(T6PhysWorld.PhysGlob + 4 * (uint)i).ToString("x8")));
}
