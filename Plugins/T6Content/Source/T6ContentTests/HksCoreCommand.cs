using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;

/// <summary>
/// T6ContentTests hkscore: checks of the HavokScript core data structures (HksState / HksString / HksTable / HksFunc /
/// HksUndump; T6HksPortContract.md).
///   hkscore hash                 hks_hashstring against the hashes t6mp bakes into its static string records
///                                (0104f328.., 01050388..) and the LUI call sites' literal hashes
///   hkscore table                a scripted insert / delete / rehash sequence on a VM table, checked node by node and
///                                in `next` order against an independent model of the reference algorithm, run in two
///                                fresh VMs to prove the order and the addresses are deterministic
///   hkscore printf               tostring's "%0.8g" and the pushfstring conversions against msvcr100-era CRT output
///                                (three-digit exponents, half-up digit rounding, 1.#INF / 1.#IND)
///   hkscore undump &lt;install&gt;   every UI Lua RawFile of patch_mp and patch_ui_mp (resident + front-end zones through
///                                the XAssetDatabase) through BytecodeReader::readBytecode: each must parse and consume
///                                exactly its length; the opcode histograms and proto count of the golden closure
///                                (tools/lui/golden) must match
/// </summary>
internal static class HksCoreCommand
{
    public static int Run(string[] args)
    {
        return args.Length == 0 ? Usage() : args[0] switch
        {
            "hash" => Hash(),
            "table" => Table(),
            "printf" => Printf(),
            "undump" when args.Length >= 2 => Undump(args[1], args.Length >= 3 ? args[2] : null),
            _ => Usage(),
        };
    }

    static int Usage()
    {
        Console.Error.WriteLine("usage: T6ContentTests hkscore hash | table | printf | undump <install> [<golden dir>]");
        return 2;
    }

    // =================================================================================================================
    // A VM set up as LUI::LUI_Init (t6mp 005501e0) sets up LUI's: the 6 MB fixed heap over the LUI_Main block, the
    // settings overrides, hksi_lua_newstate, then lua_gc(STOP). LUI_alloc / LUI_NeedMoreMemory / LUI_EmergencyGCFailure
    // belong to the LuiCod unit; the test gives the fixed heap a host-only allocator that hands out LUI_Main once.
    // =================================================================================================================

    const uint TestLuiMainAllocAddress = 0xf0000101;   // host-only (no t6mp function): the LUI_Main hand-out
    const uint TestChunkReaderAddress = 0xf0000102;    // host-only: the RawFile reader of this test
    const uint TestDebugReaderAddress = 0xf0000103;    // host-only: a debug reader serving a zero size (as 006443f0)
    const uint TestChunkBase = 0x08000000;             // where the test maps the chunk being read (retail: zone memory)
    const uint TestZeroWord = 0x07ff0000;              // the 4 zero bytes the debug reader serves

    static uint TestLuiMainAlloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        if (ptr != 0 || nsize != HksMemory.LuiMainSize)
            throw new InvalidOperationException("the test LUI_Main allocator only hands out the 6 MB block");
        mem.Map(HksMemory.LuiMainBase, HksMemory.LuiMainSize, "LUI_Main");
        return HksMemory.LuiMainBase;
    }

    sealed class TestVm : IDisposable
    {
        public readonly HksMemory Memory = new();
        public readonly HksVm Vm;
        public readonly uint L;
        public readonly uint Heap;
        readonly HksVm.Scope scope_;

        public TestVm()
        {
            HksHeap.RegisterNatives();
            HksNatives.RegisterAlloc(TestLuiMainAllocAddress, TestLuiMainAlloc, "test LUI_Main");
            Vm = new HksVm(Memory);
            scope_ = Vm.Enter();
            var settings = new HksStateSettings();
            settings.gcPause = 100;
            settings.gcStepMul = 1000;
            settings.registrySizeHash = 0x2700;
            settings.registrySizeArray = 0x20;
            settings.globalsSizeHash = 0x200;
            settings.stringTableSize = 0x8000;
            settings.gcEmergencySize = 0x8000;
            settings.outOfMemory = 0x0049e650;   // LUI_EmergencyGCFailure (LuiCod unit; a trap if ever reached here)
            uint mark = Hks.CStackMark();
            uint fh = Hks.CStackAlloc(HL.HksFixedHeapSettings.Size);
            HksHeap.HksFixedHeapSettings_ctor(Memory, fh);
            Memory.W32(fh + HL.HksFixedHeapSettings.size, HksMemory.LuiMainSize);
            Memory.W32(fh + HL.HksFixedHeapSettings.alloc, TestLuiMainAllocAddress);
            Memory.W32(fh + HL.HksFixedHeapSettings.allocUd, 0u);
            Heap = HksHeap.hks_fixedheapcreate(Memory, fh);
            Hks.CStackRelease(mark);
            settings.allocUd = Heap;
            settings.alloc = HksHeap.hks_fixedheapallocator_Address;
            L = Hks.hksi_lua_newstate(settings);
            Hks.hks_lua_gc(L, 0, 0);
        }

        public uint HeapInUse => HksHeap.hks_fixedheap_bytesInUse(Memory, Heap);

        public void Dispose() => scope_.Dispose();
    }

    static int failures_;

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"  FAIL {what}");
        }
    }

    // =================================================================================================================
    // hash
    // =================================================================================================================

    // Literal hashes the LUI call sites pass to hksi_obj_newlstringhashed_desc (lui_pc/lui_globals.cpp, from t6mp's
    // immediates), plus the empty string's seed-only hash (luaV_concat 0054ae40 interns "" with 0x6b6f7265).
    static readonly (string Text, uint Hash)[] LuiLiteralHashes =
    [
        ("m_references", 0xe2acc635), ("m_animationStates", 0xf6768ac0), ("m_eventHandlers", 0x34180026),
        ("root", 0x1d679996), ("v", 0x5d5d59d6), ("", 0x6b6f7265),
    ];

    static int Hash()
    {
        failures_ = 0;
        var seen = new HashSet<string>();
        int checkedCount = 0;
        foreach (var (record, text, hash) in Hks.hks_staticStringRecords)
        {
            uint h = Hks.hks_hashstring(Encoding.Latin1.GetBytes(text));
            Check(h == hash, $"\"{text}\" (record {record:x8}): hks_hashstring {h:x8}, t6mp {hash:x8}");
            if (seen.Add(text))
                ++checkedCount;
        }
        foreach (var (text, hash) in LuiLiteralHashes)
        {
            uint h = Hks.hks_hashstring(Encoding.Latin1.GetBytes(text));
            Check(h == hash, $"\"{text}\" (LUI literal): hks_hashstring {h:x8}, t6mp {hash:x8}");
            ++checkedCount;
        }
        // The 31-byte cut: strings that differ only after byte 31 hash alike when their lengths match, and a
        // different length changes the seed.
        byte[] a = Encoding.ASCII.GetBytes(new string('x', 31) + "A"), b = Encoding.ASCII.GetBytes(new string('x', 31) + "B");
        Check(Hks.hks_hashstring(a) == Hks.hks_hashstring(b), "bytes past the 31st do not enter the hash");
        Check(Hks.hks_hashstring(a) != Hks.hks_hashstring(a.AsSpan(0, 31)), "the full length seeds the hash");
        Console.WriteLine($"{checkedCount} distinct retail string hashes checked " +
                          $"({Hks.hks_staticStringRecords.Length} static records, {LuiLiteralHashes.Length} LUI literals)");
        Console.WriteLine(failures_ == 0 ? "HKS HASH PASSED" : $"HKS HASH FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }

    // =================================================================================================================
    // printf
    // =================================================================================================================

    static int Printf()
    {
        failures_ = 0;
        (string Fmt, HksPrintfArg[] Args, string Expected)[] cases =
        [
            ("%0.8g", [(double)1f], "1"),
            ("%0.8g", [(double)0.1f], "0.1"),
            ("%0.8g", [(double)(1f / 3f)], "0.33333334"),
            ("%0.8g", [(double)100f], "100"),
            ("%0.8g", [(double)12345678f], "12345678"),
            ("%0.8g", [(double)123456789f], "1.2345679e+008"),
            ("%0.8g", [(double)1e20f], "1e+020"),
            ("%0.8g", [(double)-0.5f], "-0.5"),
            ("%0.8g", [(double)2.44140625e-4f], "0.00024414063"),
            ("%0.8g", [(double)1.5e-5f], "1.5e-005"),
            ("%0.8g", [(double)float.PositiveInfinity], "1.#INF"),
            ("%0.8g", [(double)float.NegativeInfinity], "-1.#INF"),
            ("%0.8g", [BitConverter.UInt64BitsToDouble(0xfff8000000000000)], "-1.#IND"),
            ("%.2f", [double.PositiveInfinity], "1.#J"),
            ("%.0f", [0.5], "1"),
            ("%.0f", [2.5], "3"),
            ("%e", [1.0], "1.000000e+000"),
            ("%5.1f|%-6d|%05d|%x|%X|%p", [3.14159, 42, -42, 255u, 255u, 0x0104f328u], "  3.1|42    |-0042|ff|FF|0104F328"),
            ("%s: %s in precompiled chunk", [HksPrintfArg.Str("@ui/lui/lui.lua"u8), HksPrintfArg.Str("unexpected end"u8)],
             "@ui/lui/lui.lua: unexpected end in precompiled chunk"),
            ("%s", [HksPrintfArg.CStr(0)], "(null)"),
        ];
        foreach (var (fmt, args, expected) in cases)
        {
            string actual = Encoding.Latin1.GetString(Hks.hks_sprintf(Encoding.ASCII.GetBytes(fmt), args));
            Check(actual == expected, $"printf(\"{fmt}\") = \"{actual}\", expected \"{expected}\"");
        }
        Console.WriteLine($"{cases.Length} printf cases");
        Console.WriteLine(failures_ == 0 ? "HKS PRINTF PASSED" : $"HKS PRINTF FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }

    // =================================================================================================================
    // table
    // =================================================================================================================

    /// <summary>
    /// An independent managed model of the reference table algorithm (hks_table.cpp: 005fb9f0 create, 006dbab0 main
    /// position, 00696820 newkey with lastfree walking down, 006d8fa0 rehash, 006a4240 resize, 005977e0 rawset,
    /// 00455730 next), over indices instead of addresses. Keys hash by the same raw values the VM uses (string and
    /// table keys are VM addresses), so node placement and `next` order must agree slot for slot.
    /// </summary>
    sealed class ModelTable
    {
        public HksObject[] Array = [];
        public HksObject[] Keys = [];
        public HksObject[] Vals = [];
        public int[] Next = [];
        public int LastFree;           // index one past the last candidate (lastfree pointer)
        public bool HasNodes;

        public ModelTable(int narray, int nhash)
        {
            Array = new HksObject[narray];
            SetNodes(nhash == 0 ? 0 : 1 << CeilLog2((uint)nhash));
        }

        void SetNodes(int n)
        {
            HasNodes = n != 0;
            Keys = new HksObject[n];
            Vals = new HksObject[n];
            Next = Enumerable.Repeat(-1, n).ToArray();
            LastFree = n;
        }

        static int CeilLog2(uint x)
        {
            int l = 0;
            --x;
            while (x != 0) { ++l; x >>= 1; }
            return l;
        }

        int Mask => Keys.Length - 1;

        static int Trunc(float f) => Hks.hks_ftoi_trunc(f);

        int MainPosition(HksObject key)
        {
            uint mask = (uint)Mask;
            uint tag = key.t & 0xf;
            if (tag == Hks.HKS_TNUMBER)
                return (int)((uint)Hks.hks_ftoi_round(key.n) & mask);
            if (tag != Hks.HKS_TSTRING)
                return (int)((key.v >> 2) * 0x9e3779b1u & mask);
            uint h = key.v;
            return (int)(((h >> 3 ^ h) >> 5 ^ h) & mask);
        }

        static bool RawEqual(HksObject a, HksObject b) => Hks.hks_rawequalObj(a, b);

        int GetNode(HksObject key)
        {
            if (!HasNodes || (key.t & 0xf) == Hks.HKS_TNIL)
                return -1;
            int n;
            uint tag = key.t & 0xf;
            if (tag == Hks.HKS_TNUMBER && (float)Trunc(key.n) == key.n)
                n = (int)((uint)Trunc(key.n) & (uint)Mask);
            else if (tag == Hks.HKS_TSTRING)
            {
                uint h = key.v;
                n = (int)(((h >> 3 ^ h) >> 5 ^ h) & (uint)Mask);
                while (!(Keys[n].t == Hks.HKS_TSTRING && Keys[n].v == key.v))
                {
                    n = Next[n];
                    if (n < 0)
                        return -1;
                }
                return n;
            }
            else
                n = MainPosition(key);
            do
            {
                if ((Keys[n].t & 0xf) == tag && RawEqual(Keys[n], key))
                    return n;
                n = Next[n];
            } while (n >= 0);
            return -1;
        }

        public void Set(HksObject key, HksObject val)
        {
            if ((key.t & 0xf) == Hks.HKS_TNUMBER)
            {
                int i = Trunc(key.n);
                if ((float)i == key.n && i > 0 && i - 1 < Array.Length)
                {
                    Array[i - 1] = val;
                    return;
                }
            }
            int n = GetNode(key);
            if (n >= 0)
            {
                Vals[n] = val;
                return;
            }
            n = NewKey(key, out int arrayIndex);
            if (n < 0)
                Array[arrayIndex] = val;
            else
                Vals[n] = val;
        }

        int NewKey(HksObject key, out int arrayIndex)
        {
            arrayIndex = -1;
            for (; ; )
            {
                int mp = HasNodes ? MainPosition(key) : -1;
                int n;
                if (HasNodes && (Vals[mp].t & 0xf) == Hks.HKS_TNIL)
                    n = mp;
                else
                {
                    n = -1;
                    while (LastFree > 0)
                    {
                        --LastFree;
                        if ((Keys[LastFree].t & 0xf) == Hks.HKS_TNIL)
                        {
                            n = LastFree;
                            break;
                        }
                    }
                    if (n < 0)
                    {
                        Rehash(key);
                        if ((key.t & 0xf) == Hks.HKS_TNUMBER)
                        {
                            int i = Trunc(key.n);
                            if ((float)i == key.n && i > 0 && i - 1 < Array.Length)
                            {
                                arrayIndex = i - 1;
                                return -1;
                            }
                        }
                        continue;
                    }
                    int othern = MainPosition(Keys[mp]);
                    if (othern == mp)
                    {
                        Next[n] = Next[mp];
                        Next[mp] = n;
                    }
                    else
                    {
                        while (Next[othern] != mp)
                            othern = Next[othern];
                        Next[othern] = n;
                        Keys[n] = Keys[mp];
                        Vals[n] = Vals[mp];
                        Next[n] = Next[mp];
                        Next[mp] = -1;
                        Vals[mp] = default;
                        n = mp;
                    }
                }
                Keys[n] = key;
                return n;
            }
        }

        static int CountInt(HksObject key, int[] nums)
        {
            if ((key.t & 0xf) == Hks.HKS_TNUMBER)
            {
                int k = Trunc(key.n);
                if ((float)k == key.n && k > 0 && k < 0x1000001)
                {
                    nums[k == 1 ? 0 : CeilLog2((uint)k)]++;
                    return 1;
                }
            }
            return 0;
        }

        void Rehash(HksObject extra)
        {
            var nums = new int[25];
            int nasize = 0;
            // numusearray: slice lg covers (2^(lg-1), 2^lg]
            for (int i = 1; i <= Array.Length; ++i)
            {
                if ((Array[i - 1].t & 0xf) != Hks.HKS_TNIL)
                {
                    nums[i == 1 ? 0 : CeilLog2((uint)i)]++;
                    ++nasize;
                }
            }
            int totaluse = nasize;
            for (int i = Keys.Length - 1; i >= 0; --i)
            {
                if ((Vals[i].t & 0xf) != Hks.HKS_TNIL)
                {
                    nasize += CountInt(Keys[i], nums);
                    ++totaluse;
                }
            }
            nasize += CountInt(extra, nums);
            // computesizes: the largest n = 2^i with more than n/2 of the slots 1..n in use (Lua 5.1 luaH computesizes)
            int a = 0, na = 0, optimal = 0;
            for (int i = 0, twotoi = 1; twotoi / 2 < nasize && i < 25; ++i, twotoi *= 2)
            {
                if (nums[i] > 0)
                {
                    a += nums[i];
                    if (a > twotoi / 2)
                    {
                        optimal = twotoi;
                        na = a;
                    }
                }
                if (a == nasize)
                    break;
            }
            Resize(optimal, totaluse - na + 1);
        }

        void Resize(int nasize, int nhsize)
        {
            var oldArray = Array;
            var oldKeys = Keys;
            var oldVals = Vals;
            if (nasize > oldArray.Length)
            {
                Array = new HksObject[nasize];
                oldArray.CopyTo(Array, 0);
            }
            SetNodes(nhsize == 0 ? 0 : 1 << CeilLog2((uint)nhsize));
            if (nasize < oldArray.Length)
            {
                Array = oldArray[..nasize];
                for (int i = nasize; i < oldArray.Length; ++i)
                    if ((oldArray[i].t & 0xf) != Hks.HKS_TNIL)
                    {
                        int n = NewKey(HksObject.Number(i + 1), out _);
                        Vals[n] = oldArray[i];
                    }
            }
            for (int i = oldKeys.Length - 1; i >= 0; --i)
            {
                if ((oldVals[i].t & 0xf) == Hks.HKS_TNIL)
                    continue;
                var key = oldKeys[i];
                if ((key.t & 0xf) == Hks.HKS_TNUMBER)
                {
                    int k = Trunc(key.n);
                    if ((float)k == key.n && k > 0 && k - 1 < Array.Length)
                    {
                        Array[k - 1] = oldVals[i];
                        continue;
                    }
                }
                int nn = NewKey(key, out _);
                Vals[nn] = oldVals[i];
            }
        }

        /// <summary>`next` order: the array part, then the nodes in index order.</summary>
        public IEnumerable<(HksObject Key, HksObject Val)> Pairs()
        {
            for (int i = 0; i < Array.Length; ++i)
                if ((Array[i].t & 0xf) != Hks.HKS_TNIL)
                    yield return (HksObject.Number(i + 1), Array[i]);
            for (int i = 0; i < Keys.Length; ++i)
                if ((Vals[i].t & 0xf) != Hks.HKS_TNIL)
                    yield return (Keys[i], Vals[i]);
        }
    }

    static int Table()
    {
        failures_ = 0;
        var (digest1, pairs1) = TableRun(verbose: true);
        var (digest2, _) = TableRun(verbose: false);
        Check(digest1 == digest2, $"two fresh VMs give the same order and addresses ({digest1:x16} vs {digest2:x16})");
        Console.WriteLine($"{pairs1} pairs iterated; order/address digest {digest1:x16} (run 2: {digest2:x16})");
        Console.WriteLine(failures_ == 0 ? "HKS TABLE PASSED" : $"HKS TABLE FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }

    static (ulong Digest, int Pairs) TableRun(bool verbose)
    {
        using var vm = new TestVm();
        var m = vm.Memory;
        uint L = vm.L;
        ulong digest = 0xcbf29ce484222325;
        void Mix(uint x) => digest = (digest ^ x) * 0x100000001b3;

        uint t = Hks.hksH_new(L, 0, 0);
        var model = new ModelTable(0, 0);
        // A second table used as a table-valued key and an interned string set (their addresses are the hash keys).
        uint other = Hks.hksH_new(L, 4, 4);
        var keys = new List<HksObject>();
        for (int i = 0; i < 160; ++i)
            keys.Add(HksObject.Of(Hks.HKS_TSTRING, Hks.hksS_newlstr(L, Encoding.ASCII.GetBytes($"key{i * 7919 % 1000}"))));
        keys.Add(HksObject.Of(Hks.HKS_TSTRING, m.U32(Hks.L_G(L) + HL.global_State.tmname + 4)));   // "__index" (static record)
        int[] ints = [5, 1, 3, 2, 4, 8, 7, 6, 64, 9, 10, 33, 12, 11, 100, 16, 17, 15, 14, 13];
        foreach (int i in ints)
            keys.Add(HksObject.Number(i));
        foreach (float f in (float[])[0f, -1f, 0.5f, -2.25f, 1e9f, 3.75f, 1000000f, 16777216f])
            keys.Add(HksObject.Number(f));
        keys.Add(HksObject.Bool(true));
        keys.Add(HksObject.Bool(false));
        keys.Add(HksObject.Of(Hks.HKS_TTABLE, other));
        keys.Add(HksObject.Of(Hks.HKS_TLIGHTUSERDATA, 0x12345678));
        keys.Add(HksObject.Of(Hks.HKS_TCFUNCTION, 0x00968300));

        int step = 0;
        void Set(HksObject key, HksObject val)
        {
            Hks.hksH_set(t, L, key, val);
            model.Set(key, val);
            ++step;
            Compare($"step {step}");
        }

        void Compare(string when)
        {
            uint sizearray = m.U32(t + HL.HksTable.sizearray);
            Check(sizearray == model.Array.Length, $"{when}: sizearray {sizearray} vs model {model.Array.Length}");
            int hashmask = m.I32(t + HL.HksTable.hashmask);
            int nodes = hashmask + 1;
            Check(nodes == model.Keys.Length, $"{when}: {nodes} nodes vs model {model.Keys.Length}");
            if (failures_ != 0)
                return;
            uint node = m.U32(t + HL.HksTable.node);
            for (int i = 0; i < nodes; ++i)
            {
                uint n = node + (uint)i * 16;
                var key = Hks.getobj(n);
                var val = Hks.getobj(n + 8);
                bool same = key.t == model.Keys[i].t && key.v == model.Keys[i].v && val.t == model.Vals[i].t && val.v == model.Vals[i].v;
                uint next = m.U32(Hks.hks_node_next_slot(t, n));
                int nextIndex = next == 0 ? -1 : (int)((next - node) / 16);
                Check(same && nextIndex == model.Next[i], $"{when}: node {i} {key}={val} next {nextIndex} vs model " +
                      $"{model.Keys[i]}={model.Vals[i]} next {model.Next[i]}");
            }
            uint lastfree = m.U32(t + HL.HksTable.lastfree);
            Check(nodes == 0 || (lastfree - node) / 16 == model.LastFree, $"{when}: lastfree index {(lastfree - node) / 16} vs model {model.LastFree}");
        }

        // insert everything, overwrite some, delete a third, re-insert, force array growth by a dense run.
        for (int i = 0; i < keys.Count; ++i)
            Set(keys[i], HksObject.Number(i + 1));
        for (int i = 0; i < keys.Count; i += 5)
            Set(keys[i], HksObject.Of(Hks.HKS_TTABLE, other));
        for (int i = 0; i < keys.Count; i += 3)
            Set(keys[i], HksObject.Nil);
        for (int i = 0; i < 40; ++i)
            Set(HksObject.Of(Hks.HKS_TSTRING, Hks.hksS_newlstr(L, Encoding.ASCII.GetBytes($"late{i}"))), HksObject.Number(-i));
        for (int i = 1; i <= 70; ++i)
            Set(HksObject.Number(i), HksObject.Bool(i % 2 == 0));
        for (int i = 0; i < keys.Count; i += 3)
            Set(keys[i], HksObject.Number(1000 + i));

        // `next` order, walked with hksH_next through a key/value pair on the emulated C stack.
        uint mark = Hks.CStackMark();
        uint kv = Hks.CStackAlloc(16);
        var expected = model.Pairs().ToList();
        int count = 0;
        Hks.setobj(kv, HksObject.Nil);
        while (Hks.hksH_next(t, kv, kv + 8))
        {
            var key = Hks.getobj(kv);
            var val = Hks.getobj(kv + 8);
            bool match = count < expected.Count && expected[count].Key.t == key.t && expected[count].Key.v == key.v &&
                         expected[count].Val.t == val.t && expected[count].Val.v == val.v;
            Check(match, $"next #{count}: {key}={val}, model {(count < expected.Count ? expected[count].ToString() : "end")}");
            Mix(key.t); Mix(key.v); Mix(val.t); Mix(val.v);
            ++count;
            if (count > 10000)
                break;
        }
        Check(count == expected.Count, $"next visited {count} pairs, model {expected.Count}");
        // hksH_next_index (the hpairs walk) visits the same pairs in the same order.
        uint ctl = Hks.CStackAlloc(8);
        Hks.setobj(ctl, HksObject.Of(1, 0));
        int hcount = 0;
        for (; ; )
        {
            Hks.hksH_next_index(t, ctl, kv, kv + 8);
            if (m.U32(ctl) == 0)
                break;
            var key = Hks.getobj(kv);
            Check(hcount < expected.Count && expected[hcount].Key.v == key.v && expected[hcount].Key.t == key.t,
                  $"hpairs #{hcount}: {key}");
            ++hcount;
        }
        Check(hcount == expected.Count, $"hpairs visited {hcount} pairs, model {expected.Count}");
        Hks.CStackRelease(mark);
        // border (#t) of the dense run
        Check(Hks.hksH_getn(t) == 70, $"#t = {Hks.hksH_getn(t)}, expected 70");
        Mix(t);
        Mix(m.U32(t + HL.HksTable.node));
        Mix(m.U32(t + HL.HksTable.array));
        if (verbose)
            Console.WriteLine($"table {t:x8}: {step} rawsets, array {m.U32(t + HL.HksTable.sizearray)}, " +
                              $"nodes {m.I32(t + HL.HksTable.hashmask) + 1}, node part {m.U32(t + HL.HksTable.node):x8}, " +
                              $"heap in use {vm.HeapInUse}");
        return (digest, count);
    }

    // =================================================================================================================
    // undump
    // =================================================================================================================

    // The chunk the test reader serves (retail: hks_RawFileReader 005d1440 returns the RawFile buffer once).
    static uint readerChunkLength_;
    static bool readerServed_;

    static uint TestChunkReader(uint L, uint ud, out uint size)
    {
        if (readerServed_)
        {
            size = 0;
            return 0;
        }
        readerServed_ = true;
        size = readerChunkLength_;
        return size != 0 ? TestChunkBase : 0;
    }

    // As 006443f0: four bytes that decode as a zero debug-block size, every call.
    static uint TestDebugReader(uint L, uint ud, out uint size)
    {
        size = 4;
        return TestZeroWord;
    }

    sealed record Chunk(string Zone, string Name, byte[] Bytes);

    sealed record Loaded(bool Ok, uint Consumed, string Error, int Protos, Dictionary<int, int> Histogram, ConstantStats Constants);

    /// <summary>Order-independent digest of a chunk's constants and function hashes.</summary>
    sealed class ConstantStats
    {
        public int Nil, Bool, Number, String;
        public long StringBytes;
        public uint StringCrcSum, NumberBitsSum, ProtoHashSum;

        public void Add(ConstantStats o)
        {
            Nil += o.Nil; Bool += o.Bool; Number += o.Number; String += o.String; StringBytes += o.StringBytes;
            StringCrcSum += o.StringCrcSum; NumberBitsSum += o.NumberBitsSum; ProtoHashSum += o.ProtoHashSum;
        }

        public override string ToString() =>
            $"nil {Nil}, bool {Bool}, number {Number}, string {String} ({StringBytes} bytes), string-CRC sum " +
            $"{StringCrcSum:x8}, number-bits sum {NumberBitsSum:x8}, function-hash sum {ProtoHashSum:x8}";
    }

    static int Undump(string install, string? goldenDir)
    {
        failures_ = 0;
        goldenDir ??= @"E:\GitHub\BlackOps2\tools\lui\golden";
        string language = TestInstall.Language(install);
        var chunks = new List<Chunk>();
        using (var database = new XAssetDatabase(install, language))
        {
            // The client's zone order: startup zones (patch_mp among them), then DB_InitFrontendXAssets (patch_ui_mp
            // 0x8000000, ui_mp 0x2000000, en_ui_mp).
            database.LoadMpStartupZones();
            database.LoadMpFrontEnd();
            foreach (string zoneName in (string[])["patch_mp", "patch_ui_mp"])
            {
                var zone = database.Zone(zoneName) ?? throw new InvalidOperationException($"{zoneName} is not loaded");
                int n = 0;
                foreach (var asset in zone.OfType(XAssetType.RawFile))
                {
                    string name = zone.String(zone.U32(asset.Header + L.RawFile.name));
                    if (!name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        continue;
                    int len = zone.I32(asset.Header + L.RawFile.len);
                    uint buffer = zone.U32(asset.Header + L.RawFile.buffer);
                    chunks.Add(new Chunk(zoneName, name, zone.Bytes(buffer, len).ToArray()));
                    ++n;
                }
                Console.WriteLine($"{zoneName}: {n} Lua RawFiles");
            }
        }

        HksReaders.Register(TestChunkReaderAddress, TestChunkReader, "test RawFile reader");
        HksReaders.Register(TestDebugReaderAddress, TestDebugReader, "test debug reader");
        var results = new Dictionary<(string Zone, string Name), Loaded>();
        TestVm? vm = null;
        long bytes = 0;
        uint checksum = 0;
        try
        {
            foreach (var chunk in chunks)
            {
                // A fresh VM once the 6 MB fixed heap is half used (the collector is stopped, as after LUI_Init).
                if (vm == null || vm.HeapInUse > 0x300000)
                {
                    vm?.Dispose();
                    vm = new TestVm();
                    vm.Memory.Map(TestZeroWord, 0x1000, "test debug-reader zero word");
                }
                var loaded = LoadChunk(vm, chunk);
                results[(chunk.Zone, chunk.Name)] = loaded;
                bytes += chunk.Bytes.Length;
                checksum = Hks.LUI_ChecksumAccumulate_desc(chunk.Bytes, checksum);
                Check(loaded.Ok, $"{chunk.Zone}/{chunk.Name}: readBytecode failed: {loaded.Error}");
                Check(loaded.Consumed == chunk.Bytes.Length,
                      $"{chunk.Zone}/{chunk.Name}: consumed {loaded.Consumed} of {chunk.Bytes.Length} bytes");
            }
        }
        finally
        {
            vm?.Dispose();
        }
        Console.WriteLine($"{chunks.Count} chunks ({chunks.Select(c => c.Name).Distinct().Count()} distinct names), " +
                          $"{bytes} bytes, {results.Values.Count(r => r.Ok)} parsed, " +
                          $"{chunks.Count(c => results[(c.Zone, c.Name)].Ok && results[(c.Zone, c.Name)].Consumed == c.Bytes.Length)} " +
                          $"consumed exactly their length; CRC-32 of the concatenation {checksum:x8}");
        Check(chunks.Count == 479, $"479 UI Lua chunks expected in patch_mp + patch_ui_mp, found {chunks.Count}");

        // Golden closure (tools/lui/golden/modules.txt: asset, zone, bytes in require order) and opcode histograms.
        string modulesPath = Path.Combine(goldenDir, "modules.txt");
        string opcodesPath = Path.Combine(goldenDir, "opcodes.txt");
        if (File.Exists(modulesPath) && File.Exists(opcodesPath))
        {
            var closure = new Dictionary<int, int>();
            int closureProtos = 0, modules = 0;
            foreach (string line in File.ReadAllLines(modulesPath))
            {
                var f = line.Split('\t');
                if (f.Length < 3)
                    continue;
                ++modules;
                var chunk = chunks.FirstOrDefault(c => c.Zone == f[1] && string.Equals(c.Name, f[0], StringComparison.OrdinalIgnoreCase));
                if (chunk == null)
                {
                    Check(false, $"golden module {f[0]} ({f[1]}) not found");
                    continue;
                }
                Check(chunk.Bytes.Length == int.Parse(f[2]), $"golden module {f[0]}: {chunk.Bytes.Length} bytes, golden {f[2]}");
                var r = results[(chunk.Zone, chunk.Name)];
                closureProtos += r.Protos;
                foreach (var (op, n) in r.Histogram)
                    closure[op] = closure.GetValueOrDefault(op) + n;
            }
            // The corpus is the first occurrence of each name in patch_mp, then patch_ui_mp (lui_accept.extract).
            var corpus = new Dictionary<int, int>();
            var corpusConstants = new ConstantStats();
            foreach (var chunk in chunks.DistinctBy(c => c.Name))
            {
                foreach (var (op, n) in results[(chunk.Zone, chunk.Name)].Histogram)
                    corpus[op] = corpus.GetValueOrDefault(op) + n;
                corpusConstants.Add(results[(chunk.Zone, chunk.Name)].Constants);
            }
            // The same digest from the tools/lui/hksdis.py model over the same 467 chunks (measured 2026-09-25).
            string expectedConstants = "nil 1533, bool 2130, number 11398, string 105462 (1230544 bytes), string-CRC sum " +
                                       "134a7536, number-bits sum 143f8c04, function-hash sum 59d3f839";
            Console.WriteLine($"corpus constants: {corpusConstants}");
            Check(corpusConstants.ToString() == expectedConstants, $"corpus constants differ from the hksdis.py model: {expectedConstants}");
            int rows = 0;
            foreach (string line in File.ReadAllLines(opcodesPath))
            {
                if (line.StartsWith('#'))
                    continue;
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int op = int.Parse(f[0]);
                int goldClosure = int.Parse(f[2]), goldCorpus = int.Parse(f[3]);
                Check(closure.GetValueOrDefault(op) == goldClosure && corpus.GetValueOrDefault(op) == goldCorpus,
                      $"opcode {op} {f[1]}: closure {closure.GetValueOrDefault(op)} (golden {goldClosure}), " +
                      $"corpus {corpus.GetValueOrDefault(op)} (golden {goldCorpus})");
                ++rows;
            }
            Check(corpus.Count == rows, $"{corpus.Count} distinct opcodes in the corpus, golden lists {rows}");
            Console.WriteLine($"golden closure: {modules} modules, {closureProtos} functions, " +
                              $"{closure.Count} distinct opcodes in the closure, {corpus.Count} in the corpus; histograms " +
                              $"{(failures_ == 0 ? "match" : "checked")} ({rows} rows)");
            // tools/lui/hksdis.py (load + walk) over the same 324 chunks counts 4,603 protos (measured 2026-09-25;
            // docs/LUI_SCOPING.md's "4,598" predates the current golden module set).
            Check(closureProtos == 4603, $"closure has {closureProtos} functions, the hksdis.py model counts 4,603");
        }
        else
            Console.WriteLine($"golden files not found under {goldenDir}; histogram check skipped");

        Console.WriteLine(failures_ == 0 ? "HKS UNDUMP PASSED" : $"HKS UNDUMP FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }

    // hksL_loadfile_FastFile 005822c0 -> hksi_lua_load 00688860 -> f_parser 00967a20 -> readBytecode 00460080, minus
    // the protected call (hks_do's unit): the chunk name "@<file>" is pushed as retail pushes it, the 0x94-byte load
    // state (category 0x1e) is linked at g->loadStateList, the BytecodeReader (004ab200) is built on the emulated C stack
    // and linked at g+0xd0, readBytecode runs, the fixed-string pages are released (00687080) and everything unlinked.
    static Loaded LoadChunk(TestVm vm, Chunk chunk)
    {
        var m = vm.Memory;
        uint L = vm.L;
        uint g = Hks.L_G(L);
        uint topBefore = Hks.L_top(L);
        m.Map(TestChunkBase, (uint)chunk.Bytes.Length, "test chunk");
        m.Write(TestChunkBase, chunk.Bytes);
        readerChunkLength_ = (uint)chunk.Bytes.Length;
        readerServed_ = false;
        uint mark = Hks.CStackMark();
        try
        {
            uint chunkname = Hks.hks_pushfstring(L, "@%s"u8, HksPrintfArg.Str(Encoding.Latin1.GetBytes(chunk.Name)));
            uint st = Hks.hksM_alloc(L, 0x94, 0x1e);
            m.W32(st + 4, m.U32(g + HL.global_State.loadStateList));
            m.W32(st, L);
            m.W32(st + 0x8c, 0u);
            m.W32(st + 0x90, st + 0xc);
            m.W32(st + 8, st + 0xc);
            m.W32(g + HL.global_State.loadStateList, st);

            // f_parser: the first reader call, then the BytecodeReader ctor (004ab200).
            uint first = HksReaders.Get(TestChunkReaderAddress)(L, 0, out uint size);
            uint br = Hks.CStackAlloc(HL.HksBytecodeReader.Size);
            m.W32(br + HL.HksBytecodeReader.L, L);
            uint code = br + HL.HksBytecodeReader.code, debug = br + HL.HksBytecodeReader.debug;
            m.W32(code + HL.HksReader.owner, br);
            m.W32(code + HL.HksReader.L, L);
            m.W32(code + HL.HksReader.readfn, TestChunkReaderAddress);
            m.W32(code + HL.HksReader.p, first);
            m.W32(code + HL.HksReader.avail, size);
            m.W32(debug + HL.HksReader.owner, br);
            m.W32(debug + HL.HksReader.L, L);
            m.W32(debug + HL.HksReader.readfn, TestDebugReaderAddress);
            m.W32(br + HL.HksBytecodeReader.compilerSettings, g + HL.global_State.compilerSettings);
            uint readers = g + HL.global_State.gc + HL.HksGarbageCollector.readers;
            m.W32(br + HL.HksBytecodeReader.nextState, m.U32(readers));
            m.W32(readers, br);

            bool ok = Hks.hks_BytecodeReader_readBytecode(br, chunkname);
            uint consumed = m.U32(code + HL.HksReader.consumed);
            string error = "";
            if (!ok)
            {
                var top = Hks.getobj(Hks.L_top(L) - 8);
                error = top.Tag == (int)Hks.HKS_TSTRING ? Encoding.Latin1.GetString(Hks.hks_strbytes(top.v)) : $"(tag {top.Tag})";
            }
            int protos = 0;
            var histogram = new Dictionary<int, int>();
            var constants = new ConstantStats();
            if (ok)
                Walk(m, m.U32(br + HL.HksBytecodeReader.root), ref protos, histogram, constants);

            // 00638210: the reader's dtor; 00687080 + the load-state free (00688860).
            m.W32(readers, m.U32(br + HL.HksBytecodeReader.nextState));
            foreach (uint r in (uint[])[debug, code])
            {
                uint strbuf = m.U32(r + HL.HksReader.strbuf);
                if (strbuf != 0)
                    Hks.hksM_free(L, strbuf, m.U32(r + HL.HksReader.strbufSize), 0xc);
            }
            Hks.hks_loadStateRelease(st);
            m.W32(g + HL.global_State.loadStateList, m.U32(st + 4));
            Hks.hksM_free(L, st, 0x94, 0x1e);
            // Nothing may stay pinned by a released reader list.
            return new Loaded(ok, consumed, error, protos, histogram, constants);
        }
        finally
        {
            Hks.CStackRelease(mark);
            Hks.L_settop(L, topBefore);
            m.Unmap(TestChunkBase);
        }
    }

    // Every proto of the chunk (hksdis.walk order is irrelevant for counts): instruction words by op = ins >> 25.
    static void Walk(HksMemory m, uint p, ref int protos, Dictionary<int, int> histogram, ConstantStats constants)
    {
        ++protos;
        constants.ProtoHashSum += m.U32(p + HL.HksProto.hash);
        uint k = m.U32(p + HL.HksProto.k);
        for (int i = 0; i < m.I32(p + HL.HksProto.sizek); ++i)
        {
            var o = Hks.getobj(k + (uint)i * 8);
            switch ((uint)o.Tag)
            {
                case Hks.HKS_TNIL: ++constants.Nil; break;
                case Hks.HKS_TBOOLEAN: ++constants.Bool; break;
                case Hks.HKS_TNUMBER: ++constants.Number; constants.NumberBitsSum += o.v; break;
                case Hks.HKS_TSTRING:
                    ++constants.String;
                    var text = Hks.hks_strbytes(o.v);
                    constants.StringBytes += text.Length;
                    constants.StringCrcSum += Hks.LUI_ChecksumAccumulate_desc(text, 0);
                    break;
            }
        }
        uint code = m.U32(p + HL.HksProto.code);
        int n = m.I32(p + HL.HksProto.sizecode);
        for (int i = 0; i < n; ++i)
        {
            int op = (int)(m.U32(code + (uint)i * 4) >> 25) & 0x7f;
            histogram[op] = histogram.GetValueOrDefault(op) + 1;
        }
        int sizep = m.I32(p + HL.HksProto.sizep);
        for (int i = 0; i < sizep; ++i)
            Walk(m, m.U32(m.U32(p + HL.HksProto.p) + (uint)i * 4), ref protos, histogram, constants);
    }
}
