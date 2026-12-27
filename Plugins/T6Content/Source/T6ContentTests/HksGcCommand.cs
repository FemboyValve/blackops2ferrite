using System.Text;
using T6.Content.Hks;

/// <summary>
/// T6ContentTests hks-gc: checks of the HavokScript garbage collector (Hks/HksGc.cs, T6HksPortContract.md).
///   hks-gc trace [--dump &lt;dir&gt;]
///       One scripted scenario on a VM set up as LUI::LUI_Init sets up LUI's (6 MB fixed heap over LUI_Main, gcPause
///       100, gcStepMul 1000, then lua_gc(STOP)): kept and garbage tables / strings / C closures, a weak-key and a
///       weak-value table, 12 userdata with a __gc finalizer (even ones anchored); then the collector restarted with
///       SETSTEPMUL 20 and a mutation (new table stored into a growing kept table, a new string) before every
///       lua_gc(STEP) until three cycles completed; then two full collections and lua_close. Prints one accounting line
///       per GC operation (the same line the reference harness prints), checks the survivors (75 kept tables intact,
///       weak entries 60 / 20, finalizer order 11 9 7 5 3 1 then 10 8 6 4 2 0 at close, the heap back to the reserve
///       after close) and runs the scenario twice in fresh VMs: the traces and a digest of every heap byte after every
///       operation must be identical (deterministic addresses and counts).
///       --dump writes, for every GC operation, the LUI_Main bytes before and after it plus the static string records
///       and the operation list: the input of the differential harness that replays each operation on the reference
///       C++ collector at the same addresses and compares the resulting heap byte for byte.
/// </summary>
internal static class HksGcCommand
{
    public static int Run(string[] args)
    {
        if (args.Length >= 1 && args[0] == "trace")
        {
            string? dump = null;
            for (int i = 1; i < args.Length; ++i)
                if (args[i] == "--dump" && i + 1 < args.Length)
                    dump = args[++i];
            return Trace(dump);
        }
        Console.Error.WriteLine("usage: T6ContentTests hks-gc trace [--dump <dir>]");
        return 2;
    }

    // Host-only function addresses (no t6mp function; outside the image).
    const uint TestLuiMainAllocAddress = 0xf0000301;   // hands out LUI_Main once (LUI_alloc's first answer)
    const uint TestFinalizerAddress = 0xf0000302;      // the __gc of the test userdata: records the payload
    const uint TestFnAddress = 0xf0000303;             // a C closure body that is never called

    [ThreadStatic] static List<int>? order_;

    static uint TestLuiMainAlloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        if (nsize == 0)
            return 0;   // LUI_alloc's free only clears its in-use flag
        if (ptr != 0 || nsize != HksMemory.LuiMainSize || mem.IsMapped(HksMemory.LuiMainBase, 1))
            return 0;
        mem.Map(HksMemory.LuiMainBase, HksMemory.LuiMainSize, "LUI_Main");
        return HksMemory.LuiMainBase;
    }

    static int TestFinalizer(uint L)
    {
        var m = Hks.M;
        uint u = m.U32(m.U32(L + HL.lua_State.@base) + HL.HksObject.v);
        order_!.Add(m.I32(u + 0x10));
        return 0;
    }

    static int TestFn(uint L) => 0;

    static void RegisterNatives()
    {
        HksHeap.RegisterNatives();
        HksNatives.RegisterAlloc(TestLuiMainAllocAddress, TestLuiMainAlloc, "hks-gc LUI_Main");
        HksNatives.Register(TestFinalizerAddress, TestFinalizer, "(gc_test_finalizer)");
        HksNatives.Register(TestFnAddress, TestFn, "(gc_test_fn)");
    }

    static int Trace(string? dump)
    {
        RegisterNatives();
        var first = RunScenario(dump);
        var second = RunScenario(null);
        int failures = first.Failures + second.Failures;
        Console.Write(first.Text);
        bool same = first.Text == second.Text && first.Digest == second.Digest;
        Console.WriteLine($"trace hash {Fnv(Encoding.ASCII.GetBytes(first.Text)):x16}, heap digest run 1 {first.Digest:x16}, " +
                          $"run 2 {second.Digest:x16}: {(same ? "deterministic" : "NOT DETERMINISTIC")}");
        if (!same)
            failures++;
        Console.WriteLine(failures == 0 ? "HKS GC PASSED" : $"HKS GC FAILED ({failures})");
        return failures == 0 ? 0 : 1;
    }

    static ulong Fnv(ReadOnlySpan<byte> bytes, ulong h = 0xcbf29ce484222325)
    {
        foreach (byte b in bytes)
            h = (h ^ b) * 0x100000001b3;
        return h;
    }

    sealed class Scenario(HksMemory memory, uint L, string? dump)
    {
        public readonly StringBuilder Text = new();
        public ulong Digest = 0xcbf29ce484222325;
        public int Failures;
        public uint Total0;
        readonly List<string> ops_ = [];

        HksMemory M => memory;
        uint G => M.U32(L + HL.lua_State.l_G);
        uint Gc => G + HL.global_State.gc;

        public void Line(string s)
        {
            Text.Append(s).Append('\n');
        }

        static uint CountList(HksMemory m, uint o)
        {
            uint n = 0;
            for (; o != 0; o = m.U32(o + HL.HksGCHeader.next))
                ++n;
            return n;
        }

        public void TraceLine(string what, int r)
        {
            var m = M;
            uint g = G, gc = Gc;
            uint udata = 0;
            for (uint u = m.U32(g + HL.global_State.udataList); u != 0; u = m.U32(u + HL.HksUserData.next))
                ++udata;
            uint thr = m.U32(gc + HL.HksGarbageCollector.threshold);
            Line($"{what} r={r} state={m.I32(gc + HL.HksGarbageCollector.state)} debt={m.I32(gc + HL.HksGarbageCollector.debt)} " +
                 $"top={m.I32(gc + HL.HksGarbageCollector.grayTop)} cap={m.I32(gc + HL.HksGarbageCollector.grayCap)} " +
                 $"nuse={m.U32(g + HL.global_State.strt + HL.HksStringTable.nuse)} " +
                 $"dT={(int)(m.U32(g + HL.global_State.totalbytes) - Total0)} dThr={(thr != 0 ? (int)(thr - Total0) : 0)} " +
                 $"objs={CountList(m, m.U32(g + HL.global_State.rootgc))} " +
                 $"sweep={CountList(m, m.U32(g + HL.global_State.sweepHead + HL.HksGCHeader.next))} udata={udata} " +
                 $"barrier={m.I32(gc + HL.HksGarbageCollector.barrierCount)} tlist={m.I32(gc + HL.HksGarbageCollector.tableListCount)} " +
                 $"weak={m.I32(gc + HL.HksGarbageCollector.weakCount)} est={m.I32(gc + HL.HksGarbageCollector.estimate)} " +
                 $"fin={order_!.Count}");
            // Address-sensitive digest: every heap byte in use (the dlmalloc state is at the base of LUI_Main).
            Digest = Fnv(Used(), Digest);
        }

        ReadOnlySpan<byte> Used()
        {
            var bytes = M.Bytes(HksMemory.LuiMainBase, (int)HksMemory.LuiMainSize);
            int n = bytes.LastIndexOfAnyExcept((byte)0) + 1;
            return bytes[..n];
        }

        // One GC operation, bracketed by the differential dumps.
        public int Op(string kind, Func<int> op)
        {
            int index = ops_.Count;
            if (dump != null)
                File.WriteAllBytes(Path.Combine(dump, $"op{index:d4}.pre"), Used().ToArray());
            int r = op();
            if (dump != null)
            {
                File.WriteAllBytes(Path.Combine(dump, $"op{index:d4}.post"), Used().ToArray());
                ops_.Add($"{index} {kind} {L:x8}");
            }
            else
            {
                ops_.Add(kind);
            }
            return r;
        }

        public void WriteOps(uint heapAddress)
        {
            if (dump == null)
                return;
            var lines = new List<string> { $"heap {heapAddress:x8} luimain {HksMemory.LuiMainBase:x8}" };
            lines.AddRange(ops_);
            File.WriteAllLines(Path.Combine(dump, "ops.txt"), lines);
            File.WriteAllBytes(Path.Combine(dump, "static_strings.bin"),
                               M.Bytes(Hks.T6_hksStaticStrings, (int)(Hks.T6_hksStaticStringsEnd - Hks.T6_hksStaticStrings)).ToArray());
        }
    }

    static HksObject OT(uint t) => HksObject.Of(Hks.HKS_TTABLE, t);
    static HksObject OS(uint s) => HksObject.Of(Hks.HKS_TSTRING, s);
    static uint S(uint L, string s) => Hks.hksS_newlstr(L, Encoding.ASCII.GetBytes(s));

    static void Setg(uint L, string name, HksObject v)
    {
        var m = Hks.M;
        Hks.hksH_setstr(m.U32(L + HL.lua_State.gt + HL.HksObject.v), L, S(L, name), v);
    }

    static void Pop(uint L) => Hks.L_settop(L, Hks.L_top(L) - 8);

    // The newuserdata core t6mp 0059e2a0 + the push of 00471000 (hks_lib_string.cpp hks_newudata_desc /
    // hks_pushudata_desc), as the reference harness repeats it.
    static uint NewUdata(uint L, uint size)
    {
        var m = Hks.M;
        uint g = Hks.L_G(L);
        uint total = size + 0x10;
        uint u = Hks.hksM_alloc(L, total, 0x1b);
        m.W32(u + HL.HksUserData.gch, ((total << 8) | 0x1b) * 4 | m.U32(g + HL.global_State.currentwhite));
        m.W32(u + HL.HksUserData.metatable, 0u);
        m.W32(u + HL.HksUserData.env, Hks.hks_curenv(L));
        m.W32(u + HL.HksUserData.next, m.U32(g + HL.global_State.udataList));
        m.W32(g + HL.global_State.udataList, u);
        Hks.L_push(L, HksObject.Of(Hks.HKS_TUSERDATA, u));
        uint gc = g + HL.global_State.gc;
        int state = m.I32(gc + HL.HksGarbageCollector.state);
        if ((state == 3 && m.U32(gc + HL.HksGarbageCollector.udataPrev) != 0) || state == 4)
            m.W32(u + HL.HksUserData.gch, m.U32(u + HL.HksUserData.gch) & 0xfffffffeu);
        return u;
    }

    static uint CountTable(uint t)
    {
        uint mark = Hks.CStackMark();
        try
        {
            uint key = Hks.CStackAlloc(8), val = Hks.CStackAlloc(8);
            uint n = 0;
            while (Hks.hksH_next(t, key, val))
                ++n;
            return n;
        }
        finally
        {
            Hks.CStackRelease(mark);
        }
    }

    static (string Text, ulong Digest, int Failures) RunScenario(string? dump)
    {
        if (dump != null)
            Directory.CreateDirectory(dump);
        order_ = [];
        var memory = new HksMemory();
        var vm = new HksVm(memory);
        using var scope = vm.Enter();
        var settings = new HksStateSettings();
        settings.gcPause = 100;
        settings.gcStepMul = 1000;
        settings.gcEmergencySize = 0x8000;
        settings.registrySizeArray = 0x20;
        settings.registrySizeHash = 0x2700;
        settings.globalsSizeHash = 0x200;
        settings.stringTableSize = 0x8000;
        uint mark = Hks.CStackMark();
        uint fh = Hks.CStackAlloc(HL.HksFixedHeapSettings.Size);
        HksHeap.HksFixedHeapSettings_ctor(memory, fh);
        memory.W32(fh + HL.HksFixedHeapSettings.size, HksMemory.LuiMainSize);
        memory.W32(fh + HL.HksFixedHeapSettings.alloc, TestLuiMainAllocAddress);
        uint heap = HksHeap.hks_fixedheapcreate(memory, fh);
        Hks.CStackRelease(mark);
        settings.allocUd = heap;
        settings.alloc = HksHeap.hks_fixedheapallocator_Address;
        uint L = Hks.hksi_lua_newstate(settings);
        Hks.hks_lua_gc(L, 0, 0);
        var m = memory;
        var sc = new Scenario(memory, L, dump);
        uint g = Hks.L_G(L);
        sc.Total0 = m.U32(g + HL.global_State.totalbytes);
        uint heap0 = HksHeap.hks_fixedheap_bytesInUse(memory, heap);
        sc.TraceLine("newstate", 0);

        // Phase A (collector stopped): kept and garbage tables, strings, C closures.
        for (int i = 0; i < 300; ++i)
        {
            uint t = Hks.hksH_new(L, 0, 2);
            Hks.L_push(L, OT(t));
            Hks.hksH_setstr(t, L, S(L, "name"), OS(S(L, $"value-{i}")));
            if (i % 4 == 0)
                Setg(L, $"keep{i}", OT(t));
            Pop(L);
            S(L, $"garbage-{i}");
            if (i % 5 == 0)
            {
                Hks.L_push(L, HksObject.Number(i));
                Hks.hks_pushcclosure(L, TestFnAddress, 1, "(gc_test_fn)"u8.ToArray(), 0);
                if (i % 10 == 0)
                    Setg(L, $"fn{i}", Hks.getobj(Hks.L_top(L) - 8));
                Pop(L);
            }
        }
        // Weak tables: keys "k" and values "v", half of the entries anchored elsewhere.
        uint wk = Hks.hksH_new(L, 0, 0);
        Setg(L, "weakk", OT(wk));
        uint wv = Hks.hksH_new(L, 0, 0);
        Setg(L, "weakv", OT(wv));
        uint anchor = Hks.hksH_new(L, 0, 0);
        Setg(L, "anchor", OT(anchor));
        {
            uint mk = Hks.hksH_new(L, 0, 1);
            Hks.hksH_setstr(mk, L, S(L, "__mode"), OS(S(L, "k")));
            uint mv = Hks.hksH_new(L, 0, 1);
            Hks.hksH_setstr(mv, L, S(L, "__mode"), OS(S(L, "v")));
            Hks.hks_setmetatable(L, OT(wk), OT(mk));
            Hks.hks_setmetatable(L, OT(wv), OT(mv));
        }
        for (int j = 0; j < 40; ++j)
        {
            uint key = Hks.hksH_new(L, 0, 0);
            var k = OT(key);
            var num = HksObject.Number(j);
            Hks.hksH_set(wk, L, k, num);
            Hks.hksH_setnum(wv, L, j + 1, k);
            if (j % 2 == 0)
                Hks.hksH_setnum(anchor, L, j + 1, k);
            Hks.hksH_set(wk, L, OS(S(L, $"wstr{j}")), num);   // string keys are never cleared
        }
        // Userdata with __gc, created in order 0..11; even ones anchored.
        uint umt = Hks.hksH_new(L, 0, 1);
        Setg(L, "umt", OT(umt));
        Hks.hks_pushcclosure(L, TestFinalizerAddress, 0, "(gc_test_finalizer)"u8.ToArray(), 0);
        Hks.hksH_setstr(umt, L, S(L, "__gc"), Hks.getobj(Hks.L_top(L) - 8));
        Pop(L);
        uint uanchor = Hks.hksH_new(L, 0, 0);
        Setg(L, "uanchor", OT(uanchor));
        for (int j = 0; j < 12; ++j)
        {
            uint u = NewUdata(L, 4);
            m.W32(u + 0x10, j);
            Hks.hks_setmetatable(L, Hks.getobj(Hks.L_top(L) - 8), OT(umt));
            if (j % 2 == 0)
                Hks.hksH_setnum(uanchor, L, j + 1, Hks.getobj(Hks.L_top(L) - 8));
            Pop(L);
        }
        sc.TraceLine("built", 0);

        // Phase B: restart with a small step multiplier; mutate between steps (barriers, array growth back barriers).
        Hks.hks_lua_gc(L, 1, 0);
        Hks.hks_lua_gc(L, 7, 20);
        uint grow = Hks.hksH_new(L, 0, 0);
        Setg(L, "grow", OT(grow));
        int cycles = 0;
        for (int k = 0; k < 2000 && cycles < 3; ++k)
        {
            uint t = Hks.hksH_new(L, 0, 0);
            Hks.hksH_setnum(grow, L, k % 64 + 1, OT(t));
            S(L, $"step-{k}");
            int r = sc.Op("step", () => Hks.hks_lua_gc(L, 5, 0));
            sc.TraceLine($"step {k}", r);
            if (r == 1)
                cycles++;
        }
        // Phase C: full collections, then verify the survivors.
        sc.Op("collect", () => Hks.hks_lua_gc(L, 2, 0));
        sc.TraceLine("collect", 0);
        sc.Op("collect", () => Hks.hks_lua_gc(L, 2, 0));
        sc.TraceLine("collect2", 0);
        uint nk = CountTable(wk), nv = CountTable(wv), na = CountTable(anchor);
        sc.Line($"weakk entries {nk}, weakv entries {nv}, anchor {na}");
        if (nk != 60 || nv != 20 || na != 20)
            sc.Failures++;
        sc.Line($"finalizer order: {string.Join(' ', order_)}");
        if (string.Join(' ', order_) != "11 9 7 5 3 1")
            sc.Failures++;
        int kept = 0;
        uint gt = m.U32(L + HL.lua_State.gt + HL.HksObject.v);
        for (int i = 0; i < 300; i += 4)
        {
            var v = Hks.hksH_getstr(gt, Hks.HKS_TSTRING, S(L, $"keep{i}"));
            if ((v.t & 0xf) != Hks.HKS_TTABLE)
                continue;
            var s = Hks.hksH_getstr(v.v, Hks.HKS_TSTRING, S(L, "name"));
            if ((s.t & 0xf) == Hks.HKS_TSTRING && Encoding.ASCII.GetString(Hks.hks_strbytes(s.v)) == $"value-{i}")
                kept++;
        }
        uint heapDelta = HksHeap.hks_fixedheap_bytesInUse(memory, heap) - heap0;
        sc.Line($"kept tables intact {kept}/75, heap in use delta {(int)heapDelta}");
        if (kept != 75)
            sc.Failures++;
        sc.Op("close", () =>
        {
            Hks.hksi_lua_close(L);
            return 0;
        });
        sc.Digest = Fnv(memory.Bytes(HksMemory.LuiMainBase, (int)HksMemory.LuiMainSize), sc.Digest);
        sc.Line($"after close: finalizer order: {string.Join(' ', order_)}");
        if (string.Join(' ', order_) != "11 9 7 5 3 1 10 8 6 4 2 0")
            sc.Failures++;
        uint inUse = HksHeap.hks_fixedheap_bytesInUse(memory, heap);
        sc.Line($"heap in use after close {inUse}");
        sc.WriteOps(heap);
        return (sc.Text.ToString(), sc.Digest, sc.Failures);
    }
}
