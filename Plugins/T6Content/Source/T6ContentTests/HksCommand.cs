using T6.Content.Hks;

/// <summary>
/// T6ContentTests hks: checks of the HavokScript VM foundation (T6HksPortContract.md).
///   hks layout         key HL sizes/offsets against the values the reference headers cite
///   hks heap-stress    the reference self-test's --heap-stress (tools/lui/hks_selftest/hks_selftest_main.cpp
///                      hks_heap_stress) on the transcribed hks::dlmalloc, run twice to prove the allocation
///                      addresses are deterministic
/// </summary>
internal static class HksCommand
{
    public static int Run(string[] args)
    {
        return args.Length == 0 ? Usage() : args[0] switch
        {
            "layout" => Layout(),
            "heap-stress" => HeapStress(),
            _ => Usage(),
        };
    }

    static int Usage()
    {
        Console.Error.WriteLine("usage: T6ContentTests hks layout|heap-stress");
        return 2;
    }

    static int Layout()
    {
        // Expected values: the reference headers' own comments / static_asserts (hks_types.h, lui.h, hks_heap.cpp).
        (string Name, int Actual, int Expected)[] checks =
        [
            ("HksObject", HL.HksObject.Size, 8),
            ("HksTable", HL.HksTable.Size, 0x20),
            ("HksTable.lastfree", HL.HksTable.lastfree, 0x1c),
            ("HksString.hash", HL.HksString.hash, 8),
            ("HksLClosure.k (packed)", HL.HksLClosure.k, 0x11),
            ("HksProto", HL.HksProto.Size, 0x30),
            ("HksGarbageCollector", HL.HksGarbageCollector.Size, 0xe0),
            ("global_State", HL.global_State.Size, 0x308),
            ("global_State.gc", HL.global_State.gc, 0x2c),
            ("global_State.strt", HL.global_State.strt, 0x10c),
            ("lua_State", HL.lua_State.Size, 0x80),
            ("lua_State.gt", HL.lua_State.gt, 0x38),
            ("HksStateSettings", HL.HksStateSettings.Size, 0x5c),
            ("HksFixedHeapSettings", HL.HksFixedHeapSettings.Size, 0x18),
            ("hks_malloc_state", HL.hks_malloc_state.Size, 0x1ec),
            ("hks_malloc_state.sysAlloc", HL.hks_malloc_state.sysAlloc, 0x1cc),
            ("LUIAnimationState", HL.LUIAnimationState.Size, 0xc8),
            ("LUIElement", HL.LUIElement.Size, 0x148),
            ("LUIElement.currentAnimationState", HL.LUIElement.currentAnimationState, 0xec),
            ("LUIElementPool", HL.LUIElementPool.Size, 0xf7804),
            ("LUIStacks", HL.LUIStacks.Size, 0x03271490 - 0x03270750),
            ("RootUserData", HL.RootUserData.Size, 0xa4),
            ("LUI_CoD_OperandStack", HL.LUI_CoD_OperandStack.Size, 0x13b4),
        ];
        int failures = 0;
        foreach (var (name, actual, expected) in checks)
        {
            bool ok = actual == expected;
            failures += ok ? 0 : 1;
            Console.WriteLine($"  {name,-36} 0x{actual:x}{(ok ? "" : $"  MISMATCH, reference cites 0x{expected:x}")}");
        }
        Console.WriteLine(failures == 0 ? "HKS LAYOUT PASSED" : $"HKS LAYOUT FAILED ({failures})");
        return failures == 0 ? 0 : 1;
    }

    // Host-only function address for the test's grow-limit callback (no t6mp function; outside the image).
    const uint StressGrowAddress = 0xf0000001;

    // hks_stress_grow: grants 64 KB at a time.
    static uint hks_stress_grow(HksMemory mem, uint heap, uint request) => request < 0x10000 ? 0x10000 : request;

    static int HeapStress()
    {
        HksHeap.RegisterNatives();
        HksNatives.RegisterGrowLimit(StressGrowAddress, hks_stress_grow, "hks_stress_grow");
        var first = StressOnce();
        var second = StressOnce();
        bool ok = first.Ok && second.Ok && first.Digest == second.Digest;
        Console.WriteLine($"address digest run 1 {first.Digest:x16}, run 2 {second.Digest:x16}: " +
                          (first.Digest == second.Digest ? "deterministic" : "NOT DETERMINISTIC"));
        Console.WriteLine(ok ? "HEAP STRESS PASSED" : "HEAP STRESS FAILED");
        return ok ? 0 : 1;
    }

    // tools/lui/hks_selftest/hks_selftest_main.cpp hks_heap_stress: exercise the dlmalloc paths the LUI corpus never
    // reaches in 6 MB (sys_alloc growth, add_segment, tree bins, realloc in place / into top / by copy,
    // release_unused_segments) on a small heap whose user allocator is the default one and whose grow limit grants
    // 64 KB at a time. Every live block carries a byte pattern that is checked before it is freed or reallocated; at
    // the end everything is freed and bytesInUse must be back at the 0x1f0 the state header accounts for.
    static (bool Ok, ulong Digest) StressOnce()
    {
        const int N = 2048;
        var mem = new HksMemory();
        var blk = new uint[N];
        var len = new uint[N];
        const uint stack = 0x00100000;           // the caller's frame (HksFixedHeapSettings fh lives on its stack)
        mem.Map(stack, 0x1000, "test stack");
        uint fh = stack + 0x100;
        uint seed = 12345;
        int it, bad = 0;
        ulong digest = 0xcbf29ce484222325;
        HksHeap.HksFixedHeapSettings_ctor(mem, fh);
        mem.W32(fh + HL.HksFixedHeapSettings.size, 0x20000u);
        mem.W32(fh + HL.HksFixedHeapSettings.growLimit, StressGrowAddress);
        uint heap = HksHeap.hks_fixedheapcreate(mem, fh);
        digest = (digest ^ heap) * 0x100000001b3;
        for (it = 0; it < 400000 && bad == 0; ++it)
        {
            uint k, n, j;
            seed = seed * 1103515245u + 12345u;
            k = (seed >> 8) % N;
            seed = seed * 1103515245u + 12345u;
            n = (seed >> 16) & 0x3ff;
            if ((seed & 0xf) == 0)
                n *= 64;                           // some large (tree-bin / multi-segment) requests
            if (n == 0)
                n = 1;
            if (blk[k] != 0)
            {
                var bytes = mem.Bytes(blk[k], (int)len[k]);
                for (j = 0; j < len[k]; ++j)
                    if (bytes[(int)j] != (byte)(k + j)) { bad = 1; break; }
            }
            if (bad != 0)
                break;
            if (blk[k] != 0 && (seed & 0x100) != 0)
            {
                HksHeap.hks_fixedheapallocator(mem, heap, blk[k], len[k], 0);
                blk[k] = 0;
                len[k] = 0;
            }
            else
            {
                uint p = HksHeap.hks_fixedheapallocator(mem, heap, blk[k], len[k], n);
                digest = (digest ^ p) * 0x100000001b3;
                if (p == 0)
                    continue;
                var bytes = mem.Bytes(p, (int)n);
                for (j = (blk[k] != 0 && len[k] < n) ? len[k] : 0; j < n; ++j)
                    bytes[(int)j] = (byte)(k + j);
                if (blk[k] != 0 && len[k] >= n)
                    for (j = 0; j < n; ++j)
                        bytes[(int)j] = (byte)(k + j);
                blk[k] = p;
                len[k] = n;
            }
        }
        for (int i = 0; i < N; ++i)
        {
            if (blk[i] != 0)
            {
                HksHeap.hks_fixedheapallocator(mem, heap, blk[i], len[i], 0);
                blk[i] = 0;
            }
        }
        uint inUse = HksHeap.hks_fixedheap_bytesInUse(mem, heap);
        Console.WriteLine($"heap stress: {(bad != 0 ? "CORRUPTION" : "ok")} after {it} ops, bytes in use {inUse}, " +
                          $"bytes reserved {HksHeap.hks_fixedheap_bytesReserved(mem, heap)}, heap at {heap:x8}");
        bad |= inUse != 0x1f0 ? 1 : 0;
        return (bad == 0, digest);
    }
}
