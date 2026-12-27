using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static HksAsm;

/// <summary>
/// T6ContentTests hks-vm: acceptance checks of the HavokScript interpreter (hks::execute&lt;0&gt;, t6mp 00b69000;
/// Source/T6Content/Hks/HksVm.Execute.cs) against the reference VM (BlackOps2 Game/Client/Executable/modules/hks_pc,
/// driven by tools/lui/hks_selftest/hks_selftest_main.cpp).
///   hks-vm write &lt;dir&gt;                        writes the opcode test chunks (HksVmPrograms) as
///                                              &lt;dir&gt;/patch_mp/ui/vmtest/*.lua, the RawFile layout the reference
///                                              self-test's seam reads
///   hks-vm ops [--oracle &lt;exe&gt;] [--dump &lt;file&gt;] runs every test module through require in one LUI-configured
///                                              state and compares the transcript with the reference's: the embedded
///                                              digest, or (with --oracle) a reference self-test built with the
///                                              bit-exact print stub, line by line
///   hks-vm corpus &lt;luadir&gt; [module ...]      requires retail modules (default LUI.LUI, T6.CoDRoot) exactly as
///                                              hks_selftest does and prints its summary line
/// The host reproduces hks_selftest_main.cpp: LUI::LUI_Init's settings (t6mp 005501e0), openlibs, GC stop, the 15
/// LUI_Init globals as recording stubs, and LUI_RequireModule_desc's pushlstring("require") / pcall(1, 0, 0). The
/// `print` stub prints numbers as their float32 bits so transcripts compare bit-exactly.
/// </summary>
internal static class HksVmCommand
{
    public static int Run(string[] args) => args.Length == 0 ? Usage() : args[0] switch
    {
        "write" when args.Length == 2 => Write(args[1]),
        "ops" => Ops(args[1..]),
        "corpus" when args.Length >= 2 => Corpus(args[1], args[2..]),
        _ => Usage(),
    };

    static int Usage()
    {
        Console.Error.WriteLine("usage: T6ContentTests hks-vm write <dir> | ops [--oracle <exe>] [--dump <file>] | corpus <luadir> [module ...]");
        return 2;
    }

    // The golden transcript of `hks-vm ops` (tracebacks and the summary line left out): line count and SHA-256 of
    // the UTF-8 text. Recorded 2026-09-25 after a line-by-line comparison with the reference VM (the BlackOps2
    // hks_pc sources built with hks_selftest_main.cpp's bit-exact print stub): identical.
    const int GoldenLines = 547;
    const string GoldenSha256 = "a2ef926d130c239e82c52fd646865b263556a9e2c1bf3feca4901e3d9c6dad73";

    static int Write(string dir)
    {
        foreach (var (module, chunk) in HksVmPrograms.All())
        {
            string path = ModulePath(dir, module);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, chunk.Chunk());
            Console.WriteLine($"{module} -> {path}");
        }
        return 0;
    }

    // package.path "ui_mp/?.lua; ui/?.lua;" after '.' -> '/', lowercased (hks::vm_loader 00967f30), in patch_mp.
    static string ModulePath(string dir, string module) =>
        Path.Combine(dir, "patch_mp", "ui", module.ToLowerInvariant().Replace('.', '/') + ".lua");

    static int Ops(string[] args)
    {
        string? oracle = null, dump = null;
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--oracle" && i + 1 < args.Length)
                oracle = args[++i];
            else if (args[i] == "--dump" && i + 1 < args.Length)
                dump = args[++i];
            else
                return Usage();
        }
        string dir = Path.Combine(Path.GetTempPath(), $"hks-vm-ops-{Environment.ProcessId}");
        try
        {
            var programs = HksVmPrograms.All();
            foreach (var (module, chunk) in programs)
            {
                string path = ModulePath(dir, module);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, chunk.Chunk());
            }
            string[] modules = [.. programs.Select(p => p.Module)];
            var histogram = new long[128];
            hks_execute0_histogram = histogram;
            string mine;
            try
            {
                mine = SelfTest.Run(dir, modules, captureOnly: true);
            }
            finally
            {
                hks_execute0_histogram = null;
            }
            bool covered = ReportCoverage(histogram);
            mine = WithoutTraceback(mine);
            if (dump != null)
                File.WriteAllText(dump, mine);
            // The digest leaves out the summary line: its string / byte totals include every library's setup.
            string digested = string.Join('\n', mine.Split('\n').Where(l => !l.StartsWith("loaded modules:")));
            int lines = digested.Split('\n').Length - 1;
            string sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(digested)));
            Console.WriteLine($"transcript: {lines} lines, sha256 {sha}");
            bool ok;
            if (oracle != null)
            {
                string reference = string.Join('\n', WithoutTraceback(RunOracle(oracle, dir, modules)).Split('\n')
                    .Where(l => !l.StartsWith("loaded modules:")));
                int refLines = reference.Split('\n').Length - 1;
                string refSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(reference)));
                Console.WriteLine($"reference:  {refLines} lines, sha256 {refSha}");
                ok = Diff(reference, digested);
            }
            else if (GoldenSha256.Length != 0)
            {
                ok = lines == GoldenLines && sha == GoldenSha256;
                Console.WriteLine($"golden:     {GoldenLines} lines, sha256 {GoldenSha256}");
            }
            else
            {
                Console.WriteLine("no golden digest recorded; run with --oracle");
                ok = false;
            }
            ok &= covered;
            Console.WriteLine(ok ? "HKS VM OPS PASSED" : "HKS VM OPS FAILED");
            return ok ? 0 : 1;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // t6mp's opcode-info table (0104f670) names, index = opcode.
    static readonly string[] OpNames =
    [
        "GETFIELD", "TEST", "CALL_I", "CALL_C", "EQ", "EQ_BK", "GETGLOBAL", "MOVE", "SELF", "RETURN", "GETTABLE_S",
        "GETTABLE_N", "GETTABLE", "LOADBOOL", "TFORLOOP", "SETFIELD", "SETTABLE_S", "SETTABLE_S_BK", "SETTABLE_N",
        "SETTABLE_N_BK", "SETTABLE", "SETTABLE_BK", "TAILCALL_I", "TAILCALL_C", "TAILCALL_M", "LOADK", "LOADNIL",
        "SETGLOBAL", "JMP", "CALL_M", "CALL", "INTRINSIC_INDEX", "INTRINSIC_NEWINDEX", "INTRINSIC_SELF",
        "INTRINSIC_INDEX_LITERAL", "INTRINSIC_NEWINDEX_LITERAL", "INTRINSIC_SELF_LITERAL", "TAILCALL", "GETUPVAL",
        "SETUPVAL", "ADD", "ADD_BK", "SUB", "SUB_BK", "MUL", "MUL_BK", "DIV", "DIV_BK", "MOD", "MOD_BK", "POW", "POW_BK",
        "NEWTABLE", "UNM", "NOT", "LEN", "LT", "LT_BK", "LE", "LE_BK", "CONCAT", "TESTSET", "FORPREP", "FORLOOP",
        "SETLIST", "CLOSE", "CLOSURE", "VARARG", "TAILCALL_I_R1", "CALL_I_R1", "SETUPVAL_R1", "TEST_R1", "NOT_R1",
        "GETFIELD_R1", "SETFIELD_R1", "NEWSTRUCT", "DATA", "SETSLOTN", "SETSLOTI", "SETSLOT", "SETSLOTS", "SETSLOTMT",
        "CHECKTYPE", "CHECKTYPES", "GETSLOT", "GETSLOTMT", "SELFSLOT", "SELFSLOTMT", "GETFIELD_MM", "CHECKTYPE_D",
        "GETSLOT_D", "GETGLOBAL_MEM",
    ];

    // The 52 opcodes of the front-end closure (tools/lui/golden/opcodes.txt).
    static readonly int[] CorpusOpcodes =
    [
        0, 1, 2, 4, 6, 7, 8, 9, 10, 13, 14, 15, 16, 17, 22, 25, 26, 27, 28, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48,
        52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 66, 68, 69, 70, 71, 72, 73, 74, 76,
    ];

    // Prints which opcodes the run dispatched; every corpus opcode must have run.
    static bool ReportCoverage(long[] histogram)
    {
        var ran = new List<string>();
        var missing = new List<string>();
        for (int op = 0; op < OpNames.Length; ++op)
        {
            if (histogram[op] != 0)
                ran.Add($"{OpNames[op]}:{histogram[op]}");
            else
                missing.Add(OpNames[op]);
        }
        var corpusMissing = CorpusOpcodes.Where(op => histogram[op] == 0).Select(op => OpNames[op]).ToList();
        Console.WriteLine($"opcodes dispatched: {ran.Count}/{OpNames.Length}: {string.Join(' ', ran)}");
        Console.WriteLine($"not dispatched: {string.Join(' ', missing)}");
        Console.WriteLine(corpusMissing.Count == 0
            ? $"all {CorpusOpcodes.Length} corpus opcodes dispatched"
            : $"corpus opcodes NOT dispatched: {string.Join(' ', corpusMissing)}");
        return corpusMissing.Count == 0;
    }

    // The traceback lines luaL_error appends (tab-indented, hks_traceback 00617860) are compared out: their text is
    // the Do unit's (HksDo.cs carries documented RETAIL FIXes of getFunctionName / traceback against the reference),
    // not the interpreter's; the error message line itself is kept.
    static string WithoutTraceback(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.StartsWith('\t')));

    static string RunOracle(string exe, string dir, string[] modules)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("--lua-dir");
        psi.ArgumentList.Add(dir);
        foreach (string m in modules)
            psi.ArgumentList.Add(m);
        using var p = Process.Start(psi)!;
        string text = p.StandardOutput.ReadToEnd().Replace("\r\n", "\n");
        p.WaitForExit();
        // Drop the reference's NOT RETAIL error-site line (hks_do.cpp hks_luaL_error under BO2_NOT_RETAIL; the port
        // keeps it behind Hks.hks_logErrorSites, off, as retail's log callback is empty).
        return string.Join('\n', text.Split('\n').Where(l => !l.StartsWith("[client] hks error at proto")));
    }

    static bool Diff(string reference, string mine)
    {
        var a = reference.Split('\n');
        var b = mine.Split('\n');
        int shown = 0, differ = 0;
        for (int i = 0; i < Math.Max(a.Length, b.Length); ++i)
        {
            string x = i < a.Length ? a[i] : "<missing>";
            string y = i < b.Length ? b[i] : "<missing>";
            if (x == y)
                continue;
            ++differ;
            if (shown++ < 40)
            {
                Console.WriteLine($"  line {i + 1}:");
                Console.WriteLine($"    reference: {x}");
                Console.WriteLine($"    port:      {y}");
            }
        }
        Console.WriteLine(differ == 0 ? "transcripts identical" : $"{differ} lines differ");
        return differ == 0;
    }

    static int Corpus(string luaDir, string[] modules)
    {
        string text = SelfTest.Run(luaDir, modules.Length != 0 ? modules : ["LUI.LUI", "T6.CoDRoot"], captureOnly: false);
        return text.Contains("SELFTEST PASSED\n") ? 0 : 1;
    }

    /// <summary>
    /// The C# twin of tools/lui/hks_selftest/hks_selftest_main.cpp's main (without its optional modes): state
    /// creation as LUI::LUI_Init (005501e0), the 15 LUI_Init globals as recording stubs, requires, summary.
    /// </summary>
    sealed class SelfTest
    {
        readonly StringBuilder out_ = new();
        readonly bool echo_;
        int stubCalls_;

        SelfTest(bool echo) => echo_ = echo;

        void Emit(string s)
        {
            out_.Append(s);
            if (echo_)
                Console.Write(s);
        }

        // Host-only addresses for the test's C functions (no t6mp function; outside the image and every mapping).
        const uint StubBase = 0xf0001000;
        const uint PanicAddress = 0xf0000ff0;

        static readonly (string Name, string DebugName)[] LuiInitGlobals =
        [
            ("ConstructLUIElement", "(LUI_LuaCall_ConstructLUIElement)"), ("DebugPrint", "(LUI_LuaCall_Print)"),
            ("print", "(LUI_LuaCall_Print)"), ("Rotate", "(LUI_LuaCall_Rotate)"), ("Zoom", "(LUI_LuaCall_Zoom)"),
            ("UndoLastTransformation", "(LUI_LuaCall_UndoLastTransformation)"),
            ("RegisterMaterial", "(LUI_LuaCall_RegisterMaterial)"), ("RegisterFont", "(LUI_LuaCall_RegisterFont)"),
            ("RegisterOpenedMenu", "(LUI_LuaCall_RegisterOpenedMenu)"),
            ("UnregisterOpenedMenu", "(LUI_LuaCall_UnregisterOpenedMenu)"),
            ("ProjectRootCoordinate", "(LUI_LuaCall_ProjectRootCoordinate)"),
            ("GetTextDimensions", "(LUI_LuaCall_GetTextDimensions)"), ("DrawRectangle", "(LUI_LuaCall_DrawRectangle)"),
            ("DrawText", "(LUI_LuaCall_DrawText)"), ("UseStencil", "(LUI_LuaCall_UseStencil)"),
        ];

        [ThreadStatic] static SelfTest? current_;

        public static string Run(string luaDir, string[] modules, bool captureOnly)
        {
            var test = new SelfTest(!captureOnly);
            var vm = new HksVm(new HksMemory());
            var previous = current_;
            current_ = test;
            try
            {
                using (vm.Enter())
                    test.Main(vm, luaDir, modules);
            }
            finally
            {
                current_ = previous;
            }
            return test.out_.ToString();
        }

        static void RegisterNatives()
        {
            HksNatives.Register(PanicAddress, hks_test_panic, "hks_test_panic");
            HksNatives.Register(StubBase + 2, stub_print, "stub_print");
            for (int i = 0; i < LuiInitGlobals.Length; ++i)
                if (i != 2)
                    HksNatives.Register(StubBase + (uint)i, stub_record, "stub_" + LuiInitGlobals[i].Name);
        }

        // HKS_STUB(name): counted, returns nothing.
        static int stub_record(uint L)
        {
            current_!.stubCalls_++;
            return 0;
        }

        // The bit-exact print stub (strings raw, numbers as float32 bits, booleans, nil, <typename>).
        static int stub_print(uint L)
        {
            var self = current_!;
            var m = M;
            self.stubCalls_++;
            int n = hks_gettop(L);
            var sb = new StringBuilder("print(");
            for (int i = 1; i <= n; ++i)
            {
                uint o = hks_index2adr(L, i);
                uint tag = m.U32(o) & 0xf;
                uint v = m.U32(o + 4);
                if (i > 1)
                    sb.Append(", ");
                if (tag == HKS_TSTRING)
                    sb.Append('"').Append(Encoding.Latin1.GetString(m.Bytes(v + HL.HksString.data,
                        (int)(m.U32(v + HL.HksString.lenflags) & 0x3fffffff)))).Append('"');
                else if (tag == HKS_TNUMBER)
                    sb.Append($"n:{v:x8}");
                else if (tag == HKS_TBOOLEAN)
                    sb.Append(v != 0 ? "true" : "false");
                else if (tag == HKS_TNIL)
                    sb.Append("nil");
                else
                    sb.Append('<').Append(Encoding.Latin1.GetString(hks_typenames[tag])).Append('>');
            }
            sb.Append(")\n");
            self.Emit(sb.ToString());
            return 0;
        }

        static int hks_test_panic(uint L)
        {
            uint msg = L_top(L) - 8 >= M.U32(L + HL.lua_State.@base) ? hks_tolstring(L, L_top(L) - 8, out _) : 0;
            Console.Error.WriteLine($"PANIC: {(msg != 0 ? Encoding.Latin1.GetString(M.CString(msg)) : "(no message)")}");
            Environment.Exit(2);
            return 0;
        }

        void Main(HksVm vm, string luaDir, string[] modules)
        {
            RegisterNatives();
            hks_bindRawFileSource(vm.Memory, new DirectoryRawFiles(luaDir));
            var settings = new HksStateSettings
            {
                gcPause = 100,
                gcStepMul = 1000,
                gcEmergencySize = 0x8000,
                registrySizeArray = 0x20,
                registrySizeHash = 0x2700,
                globalsSizeHash = 0x200,
                stringTableSize = 0x8000,
            };
            uint L = hksi_lua_newstate(settings);
            hks_lua_atpanic(L, PanicAddress);
            hks_luaL_openlibs(L);
            hks_lua_gc(L, 0, 0);
            for (int i = 0; i < LuiInitGlobals.Length; ++i)
            {
                hks_pushcclosure(L, StubBase + (uint)i, 0, Encoding.Latin1.GetBytes(LuiInitGlobals[i].DebugName), 0);
                hks_setfield(L, HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(LuiInitGlobals[i].Name));
            }
            int failures = 0;
            foreach (string module in modules)
                if (!Require(L, module))
                    failures++;
            var m = vm.Memory;
            uint g = L_G(L);
            Emit($"loaded modules: {CountLoaded(L)}, stub calls: {stubCalls_}, string table: " +
                 $"{m.U32(g + HL.global_State.strt + HL.HksStringTable.nuse)} strings, total bytes: " +
                 $"{m.U32(g + HL.global_State.totalbytes)}\n");
            Emit(failures == 0 ? "SELFTEST PASSED\n" : "SELFTEST FAILED\n");
        }

        // LUI_RequireModule_desc (004406d0) as hks_test_require_body does it.
        bool Require(uint L, string module)
        {
            var m = M;
            hks_pushlstring(L, "require"u8);
            uint top = L_top(L);
            HksObject r = hks_gettable(L, m.U32(L + HL.lua_State.gt), m.U32(L + HL.lua_State.gt + 4), m.U32(top - 8),
                                       m.U32(top - 4));
            L_settop(L, top - 8);
            L_push(L, r);
            hks_pushstring(L, Encoding.Latin1.GetBytes(module));
            int status = hksi_lua_pcall(L, 1, 0, 0);
            if (status != 0)
            {
                top = L_top(L);
                uint msg = top - 8 >= m.U32(L + HL.lua_State.@base) ? hks_tolstring(L, top - 8, out _) : 0;
                Emit($"FAIL require \"{module}\": status {status}: " +
                     $"{(msg != 0 ? Encoding.Latin1.GetString(m.CString(msg)) : "(no message)")}\n");
                L_settop(L, L_top(L) - 8);
                return false;
            }
            Emit($"OK   require \"{module}\"\n");
            return true;
        }

        /// <summary>The standalone seam of tools/lui/hks_selftest/hks_engine_seam_standalone.cpp: RawFiles are
        /// &lt;dir&gt;/&lt;zone&gt;/&lt;asset path&gt;, searched in the client's zone order (patch_mp, then patch_ui_mp); the
        /// lui_checksum_enabled accumulator is off (the self-test's default).</summary>
        sealed class DirectoryRawFiles(string dir) : IHksRawFileSource
        {
            static readonly string[] Zones = ["patch_mp", "patch_ui_mp"];

            public byte[]? Find(string lowercasedPath)
            {
                foreach (string zone in Zones)
                {
                    string path = Path.Combine(dir, zone, lowercasedPath);
                    if (File.Exists(path))
                        return File.ReadAllBytes(path);
                }
                return null;
            }

            public bool ChecksumEnabled => false;
        }

        // hks_count_loaded: entries of registry._LOADED.
        static int CountLoaded(uint L)
        {
            var m = M;
            hks_pushlstring(L, "_LOADED"u8);
            uint top = L_top(L);
            uint g = L_G(L);
            HksObject r = hks_gettable(L, m.U32(g + HL.global_State.registry), m.U32(g + HL.global_State.registry + 4),
                                       m.U32(top - 8), m.U32(top - 4));
            L_settop(L, top - 8);
            uint mark = CStackMark();
            uint key = CStackAlloc(16);
            uint val = key + 8;
            int n = 0;
            while (hksH_next(r.v, key, val))
                n++;
            CStackRelease(mark);
            return n;
        }
    }
}

/// <summary>
/// A T6 HavokScript bytecode assembler for the interpreter tests (HksVmCommand): writes chunks in exactly the retail
/// format hks::BytecodeReader::readBytecode (t6mp 00460080 / 006c9d90) reads and tools/lui/hksdis.py documents
/// (14-byte header, the 13 type records, then the root function; code aligned to 4 in the stream; constants tagged
/// 0 nil, 1 boolean, 3 number (float32 bits), 4 string (u32 length including the NUL)). Instructions are encoded as
/// hks::execute&lt;0&gt; decodes them: op = ins &gt;&gt; 25, A = ins &amp; 0xff, C = ins &gt;&gt; 8 &amp; 0x1ff,
/// B = ins &gt;&gt; 17 &amp; 0xff (an RK B's constant bit is the opcode's low bit, the _BK variants), Bx = ins &gt;&gt; 8
/// &amp; 0x1ffff, sBx = Bx - 0xffff. The emitters write the generic forms the compiler emits (GETTABLE, SETTABLE, CALL,
/// TAILCALL); the loader's specialisation pass (00967530) turns them into the _S / _I / R1 forms as it does for the
/// retail corpus.
/// </summary>
internal sealed class HksAsm
{
    // Opcode numbers: t6mp's opcode-info table at 0104f670 (tools/lui/hksdis.py OPINFO).
    public const int GETFIELD = 0, TEST = 1, CALL_I = 2, CALL_C = 3, EQ = 4, EQ_BK = 5, GETGLOBAL = 6, MOVE = 7,
        SELF = 8, RETURN = 9, GETTABLE_S = 10, GETTABLE_N = 11, GETTABLE = 12, LOADBOOL = 13, TFORLOOP = 14,
        SETFIELD = 15, SETTABLE_S = 16, SETTABLE_S_BK = 17, SETTABLE_N = 18, SETTABLE_N_BK = 19, SETTABLE = 20,
        SETTABLE_BK = 21, TAILCALL_I = 22, TAILCALL_C = 23, TAILCALL_M = 24, LOADK = 25, LOADNIL = 26,
        SETGLOBAL = 27, JMP = 28, CALL_M = 29, CALL = 30, TAILCALL = 37, GETUPVAL = 38, SETUPVAL = 39, ADD = 40,
        SUB = 42, MUL = 44, DIV = 46, MOD = 48, POW = 50, NEWTABLE = 52, UNM = 53, NOT = 54, LEN = 55, LT = 56,
        LE = 58, CONCAT = 60, TESTSET = 61, FORPREP = 62, FORLOOP = 63, SETLIST = 64, CLOSE = 65, CLOSURE = 66,
        VARARG = 67, TAILCALL_I_R1 = 68, CALL_I_R1 = 69, SETUPVAL_R1 = 70, TEST_R1 = 71, NOT_R1 = 72,
        GETFIELD_R1 = 73, SETFIELD_R1 = 74, DATA = 76, GETFIELD_MM = 88, GETGLOBAL_MEM = 91;

    public int Nups;
    public int NumParams;
    public int IsVararg = 2;
    public int MaxStack = 250;
    public readonly List<uint> Code = [];
    public readonly List<HksAsm> Protos = [];

    readonly List<(byte Tag, uint Bits, byte[]? Str)> k_ = [];
    readonly List<int> labels_ = [];
    readonly List<(int At, int Label)> fixups_ = [];

    // ---- constants (index into K; RK operands use Rk(index) = 0x100 | index) ----------------------------------------

    int AddK(byte tag, uint bits, byte[]? str)
    {
        for (int i = 0; i < k_.Count; ++i)
        {
            var e = k_[i];
            if (e.Tag == tag && e.Bits == bits && (str == null ? e.Str == null : e.Str != null && e.Str.AsSpan().SequenceEqual(str)))
                return i;
        }
        k_.Add((tag, bits, str));
        if (k_.Count > 0x100)
            throw new InvalidOperationException("more than 256 constants");
        return k_.Count - 1;
    }

    public int Str(string s) => AddK(4, 0, Encoding.Latin1.GetBytes(s));
    public int Num(float f) => AddK(3, BitConverter.SingleToUInt32Bits(f), null);
    public int NumBits(uint bits) => AddK(3, bits, null);
    public int Bool(bool b) => AddK(1, b ? 1u : 0u, null);
    public int Nil() => AddK(0, 0, null);
    public static int Rk(int kindex) => 0x100 | kindex;

    // ---- raw encodings ---------------------------------------------------------------------------------------------

    public int Pc => Code.Count;

    public void Abc(int op, int a, int b, int c)
    {
        if ((uint)a > 0xff || (uint)b > 0xff || (uint)c > 0x1ff)
            throw new ArgumentException($"operand out of range: op {op} A {a} B {b} C {c}");
        Code.Add((uint)op << 25 | (uint)b << 17 | (uint)c << 8 | (uint)a);
    }

    public void Abx(int op, int a, int bx)
    {
        if ((uint)a > 0xff || (uint)bx > 0x1ffff)
            throw new ArgumentException($"operand out of range: op {op} A {a} Bx {bx}");
        Code.Add((uint)op << 25 | (uint)bx << 8 | (uint)a);
    }

    public void Raw(uint word) => Code.Add(word);
    public void Data(int a, int bx) => Abx(DATA, a, bx);

    // RK B: the 9th bit is the opcode's low bit (EQ/EQ_BK, ADD/ADD_BK, SETTABLE/SETTABLE_BK, ...).
    void AbcRkB(int op, int a, int rkb, int c) => Abc(op | (rkb >> 8), a, rkb & 0xff, c);

    // ---- labels --------------------------------------------------------------------------------------------------

    public int NewLabel()
    {
        labels_.Add(-1);
        return labels_.Count - 1;
    }

    public void Mark(int label) => labels_[label] = Pc;

    // Every jump form lands at `at + 1 + sBx` (JMP, the JMP after a test, FORPREP -> its FORLOOP, FORLOOP -> body).
    void JumpWord(int op, int a, int label)
    {
        fixups_.Add((Pc, label));
        Abx(op, a, 0);
    }

    // ---- instructions --------------------------------------------------------------------------------------------

    public void LoadK(int a, int kindex) => Abx(LOADK, a, kindex);
    public void LoadNil(int a, int b) => Abc(LOADNIL, a, b, 0);
    public void LoadBool(int a, int b, int c) => Abc(LOADBOOL, a, b, c);
    public void Move(int a, int b) => Abc(MOVE, a, b, 0);
    public void GetGlobal(int a, string name) => Abx(GETGLOBAL, a, Str(name));
    public void SetGlobal(int a, string name) => Abx(SETGLOBAL, a, Str(name));
    public void GetUpval(int a, int b) => Abc(GETUPVAL, a, b, 0);
    public void SetUpval(int a, int b) => Abc(SETUPVAL, a, b, 0);

    /// <summary>GETFIELD R(A) = R(B)[K(name)] and its two DATA words.</summary>
    public void GetField(int a, int b, string name, int op = GETFIELD)
    {
        Abc(op, a, b, Str(name));
        Data(0, 0);
        Data(0, 0);
    }

    /// <summary>The compiler's generic GETTABLE R(A) = R(B)[RK(C)] and its two DATA words.</summary>
    public void GetTable(int a, int b, int rkc)
    {
        Abc(GETTABLE, a, b, rkc);
        Data(0, 0);
        Data(0, 0);
    }

    public void SetField(int a, string name, int rkc) => Abc(SETFIELD, a, Str(name), rkc);
    public void SetTable(int a, int rkb, int rkc) => AbcRkB(SETTABLE, a, rkb, rkc);
    public void Self(int a, int b, int rkc) => Abc(SELF, a, b, rkc);
    public void Arith(int op, int a, int rkb, int rkc) => AbcRkB(op, a, rkb, rkc);
    public void Unm(int a, int b) => Abc(UNM, a, b, 0);
    public void Not(int a, int b) => Abc(NOT, a, b, 0);
    public void Len(int a, int b) => Abc(LEN, a, b, 0);
    public void Concat(int a, int b, int c) => Abc(CONCAT, a, b, c);
    public void NewTable(int a, int b, int c) => Abc(NEWTABLE, a, b, c);
    public void Call(int a, int b, int c, int op = CALL) => Abc(op, a, b, c);
    public void TailCall(int a, int b, int c, int op = TAILCALL) => Abc(op, a, b, c);
    public void Return(int a, int b) => Abc(RETURN, a, b, 0);
    public void Close(int a) => Abc(CLOSE, a, 0, 0);
    public void VarArg(int a, int b) => Abc(VARARG, a, b, 0);

    public void Jmp(int label) => JumpWord(JMP, 0, label);

    /// <summary>EQ/LT/LE (base opcode) A RK(B) RK(C) followed by the JMP taken when (RK(B) op RK(C)) == A.</summary>
    public void Cmp(int op, int a, int rkb, int rkc, int label)
    {
        AbcRkB(op, a, rkb, rkc);
        Jmp(label);
    }

    /// <summary>TEST A C, then the JMP taken when truthy(R(A)) == C.</summary>
    public void Test(int a, int c, int label)
    {
        Abc(TEST, a, 0, c);
        Jmp(label);
    }

    /// <summary>TESTSET A B C: when truthy(R(B)) == C, R(A) = R(B) and the JMP is taken.</summary>
    public void TestSet(int a, int b, int c, int label)
    {
        Abc(TESTSET, a, b, c);
        Jmp(label);
    }

    public void ForPrep(int a, int forloopLabel) => JumpWord(FORPREP, a, forloopLabel);
    public void ForLoop(int a, int bodyLabel) => JumpWord(FORLOOP, a, bodyLabel);

    /// <summary>TFORLOOP A C and the JMP back to the body taken while R(A+3) is not nil.</summary>
    public void TForLoop(int a, int c, int bodyLabel)
    {
        Abc(TFORLOOP, a, 0, c);
        Jmp(bodyLabel);
    }

    /// <summary>SETLIST A B C; a C above 0x1ff (or <paramref name="extended"/>) is C = 0 plus a DATA word.</summary>
    public void SetList(int a, int b, int c, bool extended = false)
    {
        if (extended || c > 0x1ff)
        {
            Abc(SETLIST, a, b, 0);
            Data(0, c);
        }
        else
        {
            Abc(SETLIST, a, b, c);
        }
    }

    /// <summary>CLOSURE R(A) = closure(P[index]) followed by one DATA per upvalue: A = 1 captures the local
    /// register Bx of this frame, A = 0 reuses this closure's upvalue Bx.</summary>
    public void Closure(int a, HksAsm proto, params (bool Local, int Index)[] upvalues)
    {
        if (proto.Nups != upvalues.Length)
            throw new ArgumentException("upvalue count mismatch");
        int index = Protos.IndexOf(proto);
        if (index < 0)
        {
            Protos.Add(proto);
            index = Protos.Count - 1;
        }
        Abx(CLOSURE, a, index);
        foreach (var (local, i) in upvalues)
            Data(local ? 1 : 0, i);
    }

    // ---- the compiler's specialised forms ----------------------------------------------------------------------
    // Retail chunks already carry the specialised forms (the RawFile loader, f_parser's bytecode branch, does not run
    // the specialisation pass 00967530; the corpus histogram has CALL_I, GETTABLE_S, the R1 forms, never CALL /
    // GETTABLE). The assembler therefore applies the compiler-side pass (hks_undump.cpp hks_specialise_code, t6mp
    // 0042f450, over the opcode-info table 0104f670) to what it emitted, except at the sites marked Generic(), which
    // keep the generic opcode so the interpreter's own runtime rewrites are exercised too.

    // (mode, bmode, makeR1, useR1, r1) per opcode, t6mp 0104f670 (tools/lui/hksdis.py OPINFO).
    static readonly (byte Mode, byte BMode, byte MakeR1, byte UseR1, byte R1)[] OpInfo = BuildOpInfo();

    static (byte, byte, byte, byte, byte)[] BuildOpInfo()
    {
        int[,] t =
        {
            {0,3,1,0,73},{0,0,0,0,71},{0,1,0,0,69},{0,1,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{1,5,1,0,92},{0,3,1,0,92},
            {0,3,1,0,92},{0,1,0,0,92},{0,3,0,0,92},{0,3,0,0,92},{0,3,0,0,92},{0,1,0,0,92},{0,0,0,0,92},{0,5,0,0,74},
            {0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,1,0,0,68},{0,1,0,0,92},
            {0,1,0,0,92},{1,5,0,0,92},{0,3,0,0,92},{1,5,0,0,92},{2,2,0,0,92},{0,1,0,0,92},{0,1,0,0,92},{0,1,0,0,92},
            {0,1,0,0,92},{0,1,0,0,92},{0,1,0,0,92},{0,1,0,0,92},{0,1,0,0,92},{0,1,0,0,92},{0,1,1,0,92},{0,1,0,0,70},
            {0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},
            {0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,1,1,0,92},{0,3,0,0,92},{0,3,0,0,72},{0,3,0,0,92},
            {0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,4,0,0,92},{0,1,0,0,92},{0,3,0,0,92},{2,2,0,0,92},{2,2,0,0,92},
            {0,1,0,0,92},{0,0,0,0,92},{1,1,0,0,92},{0,1,0,0,92},{0,1,0,1,92},{0,1,0,1,92},{0,1,1,1,92},{0,0,0,1,92},
            {0,3,0,2,92},{0,3,1,2,92},{0,5,0,1,92},{0,1,1,0,92},{1,2,0,0,92},{0,0,0,0,92},{0,1,0,0,92},{0,1,0,0,92},
            {0,1,0,0,92},{0,1,0,0,92},{1,1,0,0,92},{1,1,0,0,92},{0,3,0,0,92},{0,3,0,0,92},{0,3,0,0,92},{0,3,0,0,92},
            {0,3,1,0,92},{1,1,0,0,92},{0,3,0,0,92},{1,5,1,0,92},
        };
        var r = new (byte, byte, byte, byte, byte)[t.GetLength(0)];
        for (int i = 0; i < r.Length; ++i)
            r[i] = ((byte)t[i, 0], (byte)t[i, 1], (byte)t[i, 2], (byte)t[i, 3], (byte)t[i, 4]);
        return r;
    }

    readonly HashSet<int> generic_ = [];

    /// <summary>Keeps the instruction just emitted (at <see cref="Pc"/> - 1, or the GETTABLE before its two DATA
    /// words) in the generic form the compiler would have specialised.</summary>
    public void Generic(int at) => generic_.Add(at);

    // hks::SET_INSN_OPCODE_CHECKED (00688360): an ABC op with an RK/UK B keeps bit 25 (the _BK bit).
    static uint ReplaceOpcode(uint ins, int op)
    {
        var cur = OpInfo[ins >> 25];
        if (cur.Mode == 0 && (cur.BMode == 4 || cur.BMode == 2))
            return (((uint)op << 25 ^ ins) & 0x3ffffff) ^ ((uint)op << 25);
        return (ins & 0x1ffffff) | ((uint)op << 25);
    }

    void Specialise()
    {
        int n = Code.Count;
        for (int i = 0; i < n; ++i)
        {
            if (generic_.Contains(i))
                continue;
            uint ins = Code[i];
            int op = (int)(ins >> 25);
            if (op == GETTABLE)
            {
                uint c = ins >> 8 & 0x1ff;
                bool kstring = c >= 0x100 && k_[(int)(c & 0xff)].Tag == 4;
                Code[i] = kstring ? (ins & 0x1fe00ff) | ((c & 0xff) << 8) : ReplaceOpcode(ins, GETTABLE_S);
            }
            else if (op == SETTABLE || op == SETTABLE_BK)
            {
                uint b = ins >> 17 & 0x1ff;
                bool kstring = b >= 0x100 && k_[(int)(b & 0xff)].Tag == 4;
                Code[i] = kstring ? (((b & 0xff) | 0xf00) << 17) | (ins & 0xff) | (ins & 0x1ff00) : ReplaceOpcode(ins, SETTABLE_S);
            }
            else if (op == CALL)
                Code[i] = ReplaceOpcode(ins, CALL_I);
            else if (op == TAILCALL)
                Code[i] = ReplaceOpcode(ins, TAILCALL_I);
        }
        // t6mp 00959f60: jump targets.
        var marks = new bool[n + 2];
        for (int i = 0; i < n; ++i)
        {
            uint ins = Code[i];
            switch (ins >> 25)
            {
                case 1: case 4: case 5: case 0xe: case 0x38: case 0x39: case 0x3a: case 0x3b: case 0x3d:
                    marks[i + 1] = marks[i + 2] = true;
                    break;
                case 0xd:
                    if ((ins >> 8 & 0xff) != 0)
                        marks[i + 1] = marks[i + 2] = true;
                    break;
                case 0x1c: case 0x3e: case 0x3f:
                    marks[i + 1] = true;
                    marks[(int)(ins >> 8 & 0x1ffff) + i - 0xfffe] = true;
                    break;
            }
        }
        for (int i = 1; i < n; ++i)
        {
            if (marks[i] || generic_.Contains(i))
                continue;
            int j = i;
            while ((Code[j - 1] >> 25) == DATA && j - 1 > 0)
                j--;
            j--;
            if (OpInfo[Code[j] >> 25].MakeR1 == 0)
                continue;
            uint ins = Code[i];
            int r1 = OpInfo[ins >> 25].R1;
            if (r1 == 92)
                continue;
            byte use = OpInfo[r1].UseR1;
            if ((use == 1 && (byte)ins == (byte)Code[j]) || (use == 2 && (byte)(ins >> 17) == (byte)Code[j]))
                Code[i] = ReplaceOpcode(ins, r1);
        }
    }

    // ---- serialisation -------------------------------------------------------------------------------------------

    static readonly string[] TypeRecords =
    [
        "TNIL", "TBOOLEAN", "TLIGHTUSERDATA", "TNUMBER", "TSTRING", "TTABLE", "TFUNCTION", "TUSERDATA", "TTHREAD",
        "TIFUNCTION", "TCFUNCTION", "TUI64", "TSTRUCT",
    ];

    /// <summary>The chunk bytes with this function as the root prototype.</summary>
    public byte[] Chunk()
    {
        var o = new MemoryStream();
        o.Write([0x1b, 0x4c, 0x75, 0x61, 0x51, 0x0d, 0x01, 0x04, 0x04, 0x04, 0x04, 0x00, 0x00, 0x00]);
        WriteInt(o, TypeRecords.Length);
        for (int i = 0; i < TypeRecords.Length; ++i)
        {
            WriteInt(o, i);
            WriteInt(o, TypeRecords[i].Length + 1);
            o.Write(Encoding.ASCII.GetBytes(TypeRecords[i]));
            o.WriteByte(0);
        }
        WriteFunction(o);
        return o.ToArray();
    }

    static void WriteInt(Stream o, int v) => o.Write(BitConverter.GetBytes(v));

    void WriteFunction(MemoryStream o)
    {
        foreach (var (at, label) in fixups_)
        {
            int target = labels_[label];
            if (target < 0)
                throw new InvalidOperationException($"unmarked label {label}");
            uint bx = (uint)(target - (at + 1) + 0xffff);
            Code[at] = (Code[at] & ~(0x1ffffu << 8)) | bx << 8;
        }
        fixups_.Clear();
        Specialise();
        WriteInt(o, Nups);
        WriteInt(o, NumParams);
        o.WriteByte((byte)IsVararg);
        WriteInt(o, MaxStack);
        WriteInt(o, Code.Count);
        while ((o.Length & 3) != 0)
            o.WriteByte(0);
        foreach (uint w in Code)
            o.Write(BitConverter.GetBytes(w));
        WriteInt(o, k_.Count);
        foreach (var (tag, bits, str) in k_)
        {
            o.WriteByte(tag);
            if (tag == 1)
                o.WriteByte((byte)bits);
            else if (tag == 3)
                o.Write(BitConverter.GetBytes(bits));
            else if (tag == 4)
            {
                WriteInt(o, str!.Length + 1);
                o.Write(str);
                o.WriteByte(0);
            }
        }
        WriteInt(o, 0);                                // no debug hash
        WriteInt(o, Protos.Count);
        foreach (var p in Protos)
            p.WriteFunction(o);
    }
}

/// <summary>
/// The opcode-level test programs of HksVmCommand: hand-assembled chunks that drive hks::execute&lt;0&gt; (t6mp
/// 00b69000) through every opcode family, the self-specialising rewrites, the R1 forms the loader creates, the
/// metamethod fallbacks and the float32 edge cases of the S6-SPEC audit (NaN compares, FORPREP counts, LEN rounding,
/// MOD, SETLIST's extended C). Each program reports through the global <c>print</c>, whose recording body prints
/// numbers as their float32 bits, so the transcript compares bit-exactly with the reference VM's.
/// </summary>
internal static class HksVmPrograms
{
    const int S = 200;   // scratch window for print/pcall sequences (S .. S+49)

    /// <summary>(module name, chunk) in require order.</summary>
    public static (string Module, HksAsm Main)[] All() =>
    [
        ("VMTest.Basic", Basic()),
        ("VMTest.Arith", Arith()),
        ("VMTest.Compare", Compare()),
        ("VMTest.Tables", Tables()),
        ("VMTest.Calls", Calls()),
        ("VMTest.Loops", Loops()),
        ("VMTest.Misc", Misc()),
    ];

    // ---- helpers -------------------------------------------------------------------------------------------------

    static HksAsm Fn(int nparams, int nups, bool vararg, Action<HksAsm> body, int maxStack = 24)
    {
        var f = new HksAsm { NumParams = nparams, Nups = nups, IsVararg = vararg ? 2 : 0, MaxStack = maxStack };
        body(f);
        return f;
    }

    // An argument: a register (< 0x100) or a constant Rk(k) loaded with LOADK.
    static void Arg(HksAsm f, int target, int rk)
    {
        if (rk >= 0x100)
            f.LoadK(target, rk & 0xff);
        else
            f.Move(target, rk);
    }

    /// <summary>print(args...)</summary>
    static void Print(HksAsm f, params int[] args)
    {
        f.GetGlobal(S, "print");
        for (int i = 0; i < args.Length; ++i)
            Arg(f, S + 1 + i, args[i]);
        f.Call(S, args.Length + 1, 1);
    }

    /// <summary>print(label)</summary>
    static void Say(HksAsm f, string text) => Print(f, Rk(f.Str(text)));

    /// <summary>print(fn(args...)) with every result.</summary>
    static void PrintCall(HksAsm f, int fn, params int[] args)
    {
        f.GetGlobal(S, "print");
        Arg(f, S + 1, fn);
        for (int i = 0; i < args.Length; ++i)
            Arg(f, S + 2 + i, args[i]);
        f.Call(S + 1, args.Length + 1, 0);
        f.Call(S, 0, 1);
    }

    /// <summary>print(pcall(fn, args...)) with every result.</summary>
    static void PCall(HksAsm f, int fn, params int[] args)
    {
        f.GetGlobal(S, "print");
        f.GetGlobal(S + 1, "pcall");
        Arg(f, S + 2, fn);
        for (int i = 0; i < args.Length; ++i)
            Arg(f, S + 3 + i, args[i]);
        f.Call(S + 1, args.Length + 2, 0);
        f.Call(S, 0, 1);
    }

    /// <summary>setmetatable(t, mt)</summary>
    static void SetMetatable(HksAsm f, int t, int mt)
    {
        f.GetGlobal(S, "setmetatable");
        f.Move(S + 1, t);
        f.Move(S + 2, mt);
        f.Call(S, 3, 1);
    }

    // R(r) = (RK(b) op RK(c)) == a, as the compiler emits a comparison value: CMP a b c; JMP L; LOADBOOL r 0 1;
    // L: LOADBOOL r 1 0.
    static void CmpValue(HksAsm f, int op, int a, int r, int rkb, int rkc)
    {
        int l = f.NewLabel();
        f.Cmp(op, a, rkb, rkc, l);
        f.LoadBool(r, 0, 1);
        f.Mark(l);
        f.LoadBool(r, 1, 0);
    }

    // A Lua function `return K(value)`.
    static HksAsm ReturnsConst(string value) => Fn(0, 0, true, g =>
    {
        g.LoadK(0, g.Str(value));
        g.Return(0, 2);
    });

    // ---- VMTest.Basic: LOADK LOADNIL LOADBOOL MOVE GETGLOBAL SETGLOBAL JMP TEST(_R1) TESTSET NOT(_R1) ----------

    static HksAsm Basic()
    {
        var f = new HksAsm();
        Say(f, "basic");
        f.LoadK(0, f.Num(1.5f));
        f.LoadK(1, f.Str("str"));
        f.LoadNil(2, 3);
        f.LoadBool(4, 1, 0);
        f.LoadBool(5, 0, 1);                           // skips the next instruction
        f.LoadK(5, f.Num(99));
        f.Move(6, 0);
        Print(f, 0, 1, 2, 3, 4, 5, 6);
        f.SetGlobal(1, "vmtest_g1");
        f.GetGlobal(7, "vmtest_g1");
        f.GetGlobal(8, "vmtest_undefined");
        Print(f, 7, 8);
        f.LoadK(16, f.Num(0));
        f.LoadK(17, f.Str(""));
        foreach (int v in new[] { 4, 5, 2, 0, 1, 16, 17 })
        {
            for (int c = 0; c <= 1; ++c)
            {
                int l1 = f.NewLabel(), l2 = f.NewLabel();
                f.Test(v, c, l1);                      // TEST
                f.LoadK(9, f.Str("fall"));
                f.Jmp(l2);
                f.Mark(l1);
                f.LoadK(9, f.Str("jump"));
                f.Mark(l2);
                int l3 = f.NewLabel(), l4 = f.NewLabel();
                f.Move(10, v);
                f.Test(10, c, l3);                     // TEST_R1 (after a MOVE to the same register)
                f.LoadK(10, f.Str("fall"));
                f.Jmp(l4);
                f.Mark(l3);
                f.LoadK(10, f.Str("jump"));
                f.Mark(l4);
                int l5 = f.NewLabel(), l6 = f.NewLabel();
                f.LoadK(11, f.Str("keep"));
                f.TestSet(11, v, c, l5);               // TESTSET
                f.LoadK(12, f.Str("fall"));
                f.Jmp(l6);
                f.Mark(l5);
                f.LoadK(12, f.Str("jump"));
                f.Mark(l6);
                Print(f, 9, 10, 11, 12);
            }
            f.Not(13, v);                              // NOT
            f.Move(14, v);
            f.Not(15, 14);                             // NOT_R1 (B is the previous result)
            Print(f, 13, 15);
        }
        f.Return(0, 1);
        return f;
    }

    // ---- VMTest.Arith: ADD SUB MUL DIV MOD POW (+_BK, K operands) UNM, coercion and metamethod fallbacks -------------

    static HksAsm Arith()
    {
        var f = new HksAsm();
        Say(f, "arith");
        uint[] lhs =
        [
            0x40e00000, // 7
            0xc0e00000, // -7
            0x3dcccccd, // 0.1
            0x40400000, // 3
            0x7fc00000, // NaN
            0x7f800000, // inf
            0x80000000, // -0
            0x7149f2ca, // 1e30
            0x40200000, // 2.5
            0x4b800001, // 16777218
        ];
        uint[] rhs =
        [
            0x40000000, // 2
            0xc0000000, // -2
            0x3e99999a, // 0.3
            0x00000000, // 0
            0x7f800000, // inf
            0xffc00000, // -NaN
            0x3f000000, // 0.5
        ];
        int[] ops = [ADD, SUB, MUL, DIV, MOD, POW];
        foreach (uint a in lhs)
        {
            foreach (uint b in rhs)
            {
                int ka = f.NumBits(a), kb = f.NumBits(b);
                f.LoadK(0, ka);
                f.LoadK(1, kb);
                for (int i = 0; i < ops.Length; ++i)
                    f.Arith(ops[i], 2 + i, 0, 1);      // register operands
                Print(f, 2, 3, 4, 5, 6, 7);
                for (int i = 0; i < ops.Length; ++i)
                    f.Arith(ops[i], 2 + i, Rk(ka), 1); // _BK: constant B
                Print(f, 2, 3, 4, 5, 6, 7);
                for (int i = 0; i < ops.Length; ++i)
                    f.Arith(ops[i], 2 + i, 0, Rk(kb)); // constant C
                Print(f, 2, 3, 4, 5, 6, 7);
            }
            f.LoadK(0, f.NumBits(a));
            f.Unm(8, 0);
            Print(f, 8);
        }
        // string coercion through hks_arith_* (hks_str2number)
        string[] strings = ["10", " 0x1A ", "1e2", "-3.5", "  7  "];
        foreach (string s in strings)
        {
            f.LoadK(0, f.Str(s));
            f.LoadK(1, f.Num(4));
            for (int i = 0; i < ops.Length; ++i)
                f.Arith(ops[i], 2 + i, 0, 1);
            Print(f, 2, 3, 4, 5, 6, 7);
            for (int i = 0; i < ops.Length; ++i)
                f.Arith(ops[i], 2 + i, 1, 0);
            Print(f, 2, 3, 4, 5, 6, 7);
            f.Unm(8, 0);
            Print(f, 8);
        }
        // errors: "abc" + 1, nil - 1, {} * 2, -nil
        var bad = new (int Op, string? A, bool Table)[] { (ADD, "abc", false), (SUB, null, false), (MUL, null, true), (UNM, null, false) };
        foreach (var (op, s, table) in bad)
        {
            var g = Fn(0, 0, false, h =>
            {
                if (table)
                    h.NewTable(0, 0, 0);
                else if (s != null)
                    h.LoadK(0, h.Str(s));
                else
                    h.LoadNil(0, 0);
                h.LoadK(1, h.Num(1));
                if (op == UNM)
                    h.Unm(2, 0);
                else
                    h.Arith(op, 2, 0, 1);
                h.Return(2, 2);
            });
            f.Closure(20, g);
            PCall(f, 20);
        }
        // metamethods: __add/__sub/.../__unm on a table, both operand orders
        f.NewTable(30, 0, 0);
        f.NewTable(31, 0, 8);
        var mm = Fn(2, 0, false, h =>
        {
            h.GetGlobal(2, "type");
            h.Move(3, 0);
            h.Call(2, 2, 2);
            h.GetGlobal(3, "type");
            h.Move(4, 1);
            h.Call(3, 2, 2);
            h.LoadK(4, h.Str(":"));
            h.Concat(2, 2, 4);
            h.Return(2, 2);
        });
        f.Closure(32, mm);
        foreach (string e in new[] { "__add", "__sub", "__mul", "__div", "__mod", "__pow", "__unm" })
            f.SetField(31, e, 32);
        SetMetatable(f, 30, 31);
        f.LoadK(33, f.Num(5));
        for (int i = 0; i < ops.Length; ++i)
            f.Arith(ops[i], 2 + i, 30, 33);
        Print(f, 2, 3, 4, 5, 6, 7);
        for (int i = 0; i < ops.Length; ++i)
            f.Arith(ops[i], 2 + i, 33, 30);
        Print(f, 2, 3, 4, 5, 6, 7);
        f.Unm(8, 30);
        Print(f, 8);
        f.Return(0, 1);
        return f;
    }

    // ---- VMTest.Compare: EQ LT LE (+_BK, A = 0/1), NaN, strings, mixed types, __eq/__lt/__le --------------------------

    static HksAsm Compare()
    {
        var f = new HksAsm();
        Say(f, "compare");
        // (b, c) constant pairs: kind 'n' number bits, 's' string, 'b' boolean, 'z' nil
        var pairs = new (object B, object C)[]
        {
            (1f, 2f), (2f, 1f), (1f, 1f), (0x7fc00000u, 1f), (1f, 0x7fc00000u), (0x7fc00000u, 0x7fc00000u),
            (0x80000000u, 0f), (0x7f800000u, 0x7f800000u), (0xff800000u, 1f),
            ("a", "b"), ("b", "a"), ("a", "a"), ("", "a"), ("a", "ab"), ("abc", "abd"), ("ÿ", "a"), ("B", "a"),
            (true, true), (true, false), (false, false), ("nil", "nil!"), (1f, "1"),
        };
        foreach (var (b, c) in pairs)
        {
            int kb = K(f, b), kc = K(f, c);
            f.LoadK(0, kb);
            f.LoadK(1, kc);
            static int Kind(object o) => o is float or uint ? 0 : o is string ? 1 : 2;
            bool ordered = Kind(b) == Kind(c) && Kind(b) != 2;
            int[] cmps = ordered ? [EQ, LT, LE] : [EQ];
            int r = 2;
            foreach (int op in cmps)
            {
                CmpValue(f, op, 1, r++, 0, 1);                   // registers, A = 1
                CmpValue(f, op, 0, r++, 0, 1);                   // registers, A = 0
                CmpValue(f, op, 1, r++, Rk(kb), 1);              // _BK
                CmpValue(f, op, 1, r++, 0, Rk(kc));              // constant C
                CmpValue(f, op, 0, r++, Rk(kb), Rk(kc));         // _BK + constant C
            }
            var args = new int[r - 2];
            for (int i = 0; i < args.Length; ++i)
                args[i] = 2 + i;
            Print(f, args);
        }
        // nil == nil, nil == false
        f.LoadNil(0, 0);
        f.LoadNil(1, 1);
        CmpValue(f, EQ, 1, 2, 0, 1);
        f.LoadBool(1, 0, 0);
        CmpValue(f, EQ, 1, 3, 0, 1);
        Print(f, 2, 3);
        // ordering errors: 1 < "1", {} < {}, nil <= 1
        foreach (var (op, kind) in new[] { (LT, 0), (LT, 1), (LE, 2), (LE, 1) })
        {
            var g = Fn(0, 0, false, h =>
            {
                if (kind == 0)
                {
                    h.LoadK(0, h.Num(1));
                    h.LoadK(1, h.Str("1"));
                }
                else if (kind == 1)
                {
                    h.NewTable(0, 0, 0);
                    h.NewTable(1, 0, 0);
                }
                else
                {
                    h.LoadNil(0, 0);
                    h.LoadK(1, h.Num(1));
                }
                CmpValue(h, op, 1, 2, 0, 1);
                h.Return(2, 2);
            });
            f.Closure(20, g);
            PCall(f, 20);
        }
        // tables: identity, __eq (shared metamethod), __lt, __le, LE through __lt with swapped operands
        f.NewTable(30, 0, 0);
        f.NewTable(31, 0, 0);
        CmpValue(f, EQ, 1, 2, 30, 30);
        CmpValue(f, EQ, 1, 3, 30, 31);
        Print(f, 2, 3);
        var yes = Fn(2, 0, false, h =>
        {
            h.GetGlobal(2, "print");
            h.LoadK(3, h.Str("mm"));
            h.Move(4, 0);
            h.Move(5, 1);
            h.Call(2, 4, 1);
            h.LoadBool(2, 1, 0);
            h.Return(2, 2);
        });
        var no = Fn(2, 0, false, h =>
        {
            h.LoadBool(2, 0, 0);
            h.Return(2, 2);
        });
        f.NewTable(32, 0, 4);
        f.Closure(33, yes);
        f.Closure(34, no);
        f.SetField(32, "__eq", 33);
        f.SetField(32, "__lt", 33);
        SetMetatable(f, 30, 32);
        SetMetatable(f, 31, 32);
        CmpValue(f, EQ, 1, 2, 30, 31);                   // __eq -> true
        CmpValue(f, EQ, 0, 3, 30, 31);
        CmpValue(f, LT, 1, 4, 30, 31);                   // __lt -> true
        CmpValue(f, LE, 1, 5, 30, 31);                   // no __le: not (31 < 30) -> false
        Print(f, 2, 3, 4, 5);
        f.SetField(32, "__le", 34);
        CmpValue(f, LE, 1, 2, 30, 31);                   // __le -> false
        CmpValue(f, LE, 0, 3, 30, 31);
        f.SetField(32, "__eq", 34);
        CmpValue(f, EQ, 1, 4, 30, 31);
        Print(f, 2, 3, 4);
        f.Return(0, 1);
        return f;
    }

    static int K(HksAsm f, object o) => o switch
    {
        float x => f.Num(x),
        uint bits => f.NumBits(bits),
        string s => f.Str(s),
        bool b => f.Bool(b),
        _ => throw new ArgumentException("constant kind"),
    };

    // ---- VMTest.Tables: NEWTABLE GETFIELD(_R1/_MM) SETFIELD(_R1) GETTABLE_S/_N/generic SETTABLE_S/_N/generic (+_BK)
    //      SELF LEN SETLIST (B = 0, extended C) __index/__newindex, string methods ----------------------------------------

    static HksAsm Tables()
    {
        var f = new HksAsm();
        Say(f, "tables");
        f.NewTable(0, 0, 4);
        f.SetField(0, "x", Rk(f.Num(1)));               // SETFIELD_R1 after NEWTABLE
        f.SetField(0, "y", Rk(f.Str("why")));
        f.NewTable(1, 0, 1);
        f.SetField(1, "z", Rk(f.Num(26)));
        f.SetField(0, "sub", 1);
        f.GetField(2, 0, "x");
        f.GetField(3, 0, "sub");
        f.GetField(3, 3, "z");                          // GETFIELD_R1 (B is the previous result)
        f.GetField(4, 0, "missing");
        Print(f, 2, 3, 4);
        // one GETTABLE / SETTABLE site cycling through key kinds: string -> number -> other -> string
        f.NewTable(5, 4, 4);
        f.LoadK(10, f.Str("k"));
        f.LoadK(11, f.Num(2));
        f.LoadBool(12, 1, 0);
        f.LoadK(13, f.Str("k2"));
        f.LoadK(14, f.Num(2.5f));
        f.NewTable(15, 0, 0);                           // a table key
        foreach (int key in new[] { 10, 11, 12, 13, 14, 15, 10 })
        {
            // the loop body is emitted once per key so each site sees one kind; the cycle below reuses one site
            bool generic = key == 13 || key == 14;       // these two sites stay generic SETTABLE / GETTABLE
            f.SetTable(5, key, Rk(f.Str("v")));
            if (generic)
                f.Generic(f.Pc - 1);
            f.GetTable(6, 5, key);
            if (generic)
                f.Generic(f.Pc - 3);
            Print(f, 6);
        }
        {
            // one site, four executions with different key kinds (self-specialisation in place)
            int body = f.NewLabel(), loop = f.NewLabel();
            f.NewTable(16, 4, 0);
            f.LoadK(20, f.Num(1));
            f.SetTable(16, Rk(f.Num(1)), 10);
            f.SetTable(16, Rk(f.Num(2)), 11);
            f.SetTable(16, Rk(f.Num(3)), 12);
            f.SetTable(16, Rk(f.Num(4)), 13);
            f.LoadK(21, f.Num(4));
            f.LoadK(22, f.Num(1));
            f.ForPrep(20, loop);
            f.Mark(body);
            f.GetTable(24, 16, 23);                      // key = the i-th key
            f.SetTable(5, 24, 23);                       // t[key] = i
            f.GetTable(25, 5, 24);                       // read back
            Print(f, 23, 25);
            f.Mark(loop);
            f.ForLoop(20, body);
        }
        // _BK forms: constant keys that are not strings (SETTABLE_S_BK -> SETTABLE_N_BK -> SETTABLE_BK)
        f.SetTable(5, Rk(f.Num(7)), Rk(f.Str("seven")));
        f.SetTable(5, Rk(f.Bool(false)), Rk(f.Str("no")));
        f.GetTable(6, 5, Rk(f.Num(7)));
        f.GetTable(7, 5, Rk(f.Bool(false)));
        Print(f, 6, 7);
        // __index table chain and function, __newindex function and table
        f.NewTable(30, 0, 0);
        f.NewTable(31, 0, 2);
        f.NewTable(32, 0, 1);
        f.SetField(32, "inherited", Rk(f.Str("from base")));
        f.SetField(31, "__index", 32);
        SetMetatable(f, 30, 31);
        f.GetField(2, 30, "inherited");
        f.LoadK(8, f.Str("inherited"));
        f.GetTable(3, 30, 8);
        f.LoadK(8, f.Num(3));
        f.GetTable(4, 30, 8);
        Print(f, 2, 3, 4);
        var idx = Fn(2, 0, false, h =>
        {
            h.LoadK(2, h.Str("idx:"));
            h.GetGlobal(3, "tostring");
            h.Move(4, 1);
            h.Call(3, 2, 2);
            h.Concat(2, 2, 3);
            h.Return(2, 2);
        });
        f.Closure(33, idx);
        f.SetField(31, "__index", 33);
        f.GetField(2, 30, "a");
        f.LoadK(8, f.Num(4));
        f.GetTable(3, 30, 8);
        f.LoadBool(8, 1, 0);
        f.GetTable(4, 30, 8);
        f.Self(5, 30, Rk(f.Str("m")));
        Print(f, 2, 3, 4, 5, 6);
        var newidx = Fn(3, 0, false, h =>
        {
            h.GetGlobal(3, "rawset");
            h.Move(4, 0);
            h.Move(5, 1);
            h.LoadK(6, h.Str("set:"));
            h.Move(7, 2);
            h.Concat(6, 6, 7);
            h.Call(3, 4, 1);
            h.Return(0, 1);
        });
        f.Closure(34, newidx);
        f.SetField(31, "__newindex", 34);
        f.SetField(30, "p", Rk(f.Str("1")));
        f.SetTable(30, Rk(f.Num(9)), Rk(f.Str("2")));
        f.LoadK(8, f.Str("q"));
        f.SetTable(30, 8, Rk(f.Str("3")));
        f.SetField(30, "p", Rk(f.Str("4")));            // existing key: raw
        f.GetField(2, 30, "p");
        f.GetTable(3, 30, Rk(f.Num(9)));
        f.GetField(4, 30, "q");
        Print(f, 2, 3, 4);
        f.NewTable(35, 0, 0);
        f.SetField(31, "__newindex", 35);
        f.SetField(30, "r", Rk(f.Str("5")));
        f.GetField(2, 30, "r");
        f.GetField(3, 35, "r");
        Print(f, 2, 3);
        // metatable without __index/__newindex (the outofline paths with no metamethod)
        f.NewTable(36, 0, 0);
        f.NewTable(37, 0, 0);
        SetMetatable(f, 36, 37);
        f.SetField(36, "s", Rk(f.Str("plain")));
        f.GetField(2, 36, "s");
        f.GetField(3, 36, "none");
        f.GetTable(4, 36, Rk(f.Num(1)));
        Print(f, 2, 3, 4);
        // strings: GETFIELD / SELF / GETFIELD_MM through the string metatable
        f.LoadK(40, f.Str("Hello"));
        f.Self(41, 40, Rk(f.Str("upper")));
        f.Call(41, 2, 2);
        f.GetField(42, 40, "len");
        f.Move(43, 40);
        f.Call(42, 2, 2);
        f.GetField(44, 40, "lower", GETFIELD_MM);
        f.Move(45, 40);
        f.Call(44, 2, 2);
        f.GetField(46, 40, "sub", GETFIELD_MM);
        Print(f, 41, 42, 44);
        f.GetField(47, 0, "x", GETFIELD_MM);             // GETFIELD_MM on a table
        Print(f, 47);
        // index errors
        foreach (int kind in new[] { 0, 1, 2 })
        {
            var g = Fn(0, 0, false, h =>
            {
                if (kind == 0)
                    h.LoadNil(0, 0);
                else if (kind == 1)
                    h.LoadK(0, h.Num(1));
                else
                    h.LoadBool(0, 1, 0);
                h.GetField(1, 0, "f");
                h.Return(1, 2);
            });
            f.Closure(20, g);
            PCall(f, 20);
            var s = Fn(0, 0, false, h =>
            {
                if (kind == 0)
                    h.LoadNil(0, 0);
                else
                    h.LoadK(0, h.Num(1));
                h.SetField(0, "f", Rk(h.Num(1)));
                h.Return(0, 1);
            });
            f.Closure(20, s);
            PCall(f, 20);
        }
        // LEN: strings, tables (border), other types through __len / errors
        f.LoadK(8, f.Str("hello"));
        f.Len(2, 8);
        f.LoadK(8, f.Str(""));
        f.Len(3, 8);
        f.NewTable(9, 0, 0);
        f.Len(4, 9);
        f.LoadK(10, f.Num(10));
        f.LoadK(11, f.Num(20));
        f.LoadK(12, f.Num(30));
        f.SetList(9, 3, 1);
        f.Len(5, 9);
        f.SetTable(9, Rk(f.Num(5)), Rk(f.Num(50)));
        f.Len(6, 9);
        Print(f, 2, 3, 4, 5, 6);
        foreach (int kind in new[] { 0, 1 })
        {
            var g = Fn(0, 0, false, h =>
            {
                if (kind == 0)
                    h.LoadK(0, h.Num(5));
                else
                    h.LoadNil(0, 0);
                h.Len(1, 0);
                h.Return(1, 2);
            });
            f.Closure(20, g);
            PCall(f, 20);
        }
        // SETLIST: B = 0 from a multret call, extended C (C = 0 + DATA), > 50 elements
        var three = Fn(0, 0, false, h =>
        {
            h.LoadK(0, h.Str("a"));
            h.LoadK(1, h.Str("b"));
            h.LoadK(2, h.Str("c"));
            h.Return(0, 4);
        });
        f.Closure(50, three);
        f.NewTable(51, 0, 0);
        f.LoadK(52, f.Str("first"));
        f.Move(53, 50);
        f.Call(53, 1, 0);
        f.SetList(51, 0, 1);                            // t = {"first", three()}
        f.Len(2, 51);
        f.GetTable(3, 51, Rk(f.Num(4)));
        Print(f, 2, 3);
        f.NewTable(54, 0, 0);
        f.LoadK(55, f.Str("fifty-one"));
        f.LoadK(56, f.Str("fifty-two"));
        f.SetList(54, 2, 2, extended: true);            // t[51], t[52]
        f.Len(2, 54);
        f.GetTable(3, 54, Rk(f.Num(51)));
        f.GetTable(4, 54, Rk(f.Num(52)));
        f.GetTable(5, 54, Rk(f.Num(1)));
        Print(f, 2, 3, 4, 5);
        f.NewTable(60, 0, 0);
        for (int i = 0; i < 50; ++i)
            f.LoadK(61 + i, f.Num(i + 1));
        f.SetList(60, 50, 1);
        for (int i = 0; i < 10; ++i)
            f.LoadK(61 + i, f.Num(51 + i));
        f.SetList(60, 10, 2);
        f.Len(2, 60);
        f.GetTable(3, 60, Rk(f.Num(60)));
        Print(f, 2, 3);
        f.Return(0, 1);
        return f;
    }

    // ---- VMTest.Calls: CALL (I/C/M, R1) TAILCALL (I/C/M, R1) RETURN VARARG CLOSURE GETUPVAL SETUPVAL(_R1) CLOSE -------

    static HksAsm Calls()
    {
        var f = new HksAsm();
        Say(f, "calls");
        var f0 = Fn(2, 0, false, h =>
        {
            h.LoadK(2, h.Num(3));
            h.Return(0, 4);
        });
        f.Closure(0, f0);
        PrintCall(f, 0, Rk(f.Num(1)), Rk(f.Num(2)));
        f.Move(20, 0);
        f.LoadK(21, f.Num(1));
        f.LoadK(22, f.Num(2));
        f.Call(20, 3, 2);                               // one result
        f.Move(24, 0);
        f.LoadK(25, f.Num(1));
        f.Call(24, 2, 5);                               // four results: nil fill
        Print(f, 20, 24, 25, 26, 27);
        // upvalues: counter over an open upvalue, then CLOSE
        var counter = Fn(0, 1, false, h =>
        {
            h.GetUpval(0, 0);
            h.Arith(ADD, 0, 0, Rk(h.Num(1)));
            h.SetUpval(0, 0);
            h.Return(0, 2);
        });
        f.LoadK(1, f.Num(10));
        f.Closure(2, counter, (true, 1));
        for (int i = 0; i < 3; ++i)
        {
            f.Move(3, 2);
            f.Call(3, 1, 2);
            Print(f, 3, 1);
        }
        f.Close(1);
        f.LoadK(1, f.Num(99));
        f.Move(3, 2);
        f.Call(3, 1, 2);
        Print(f, 3, 1);
        // two closures sharing one open upvalue (the second CLOSURE finds it in L->openupval)
        f.LoadK(4, f.Num(0));
        f.Closure(5, counter, (true, 4));
        f.Closure(6, counter, (true, 4));
        f.Move(7, 5);
        f.Call(7, 1, 2);
        f.Move(8, 6);
        f.Call(8, 1, 2);
        Print(f, 7, 8, 4);
        f.Close(4);
        // an upvalue of an upvalue (DATA A = 0)
        var inner = Fn(0, 1, false, h =>
        {
            h.GetUpval(0, 0);
            h.Return(0, 2);
        });
        var outer = Fn(0, 1, false, h =>
        {
            h.Closure(0, inner, (false, 0));
            h.Return(0, 2);
        });
        f.LoadK(9, f.Str("outer value"));
        f.Closure(10, outer, (true, 9));
        f.Move(11, 10);
        f.Call(11, 1, 2);
        f.Call(11, 1, 2);
        Print(f, 11);
        // SETUPVAL_R1 (MOVE then SETUPVAL on the same register)
        var setter = Fn(1, 1, false, h =>
        {
            h.Move(1, 0);
            h.SetUpval(1, 0);
            h.Return(0, 1);
        });
        f.LoadK(12, f.Num(0));
        f.Closure(13, setter, (true, 12));
        f.Move(14, 13);
        f.LoadK(15, f.Str("set through R1"));
        f.Call(14, 2, 1);
        Print(f, 12);
        f.Close(12);
        // varargs
        var all = Fn(0, 0, true, h =>
        {
            h.VarArg(0, 0);
            h.Return(0, 0);
        });
        f.Closure(30, all);
        PrintCall(f, 30, Rk(f.Num(1)), Rk(f.Str("two")), Rk(f.Num(3)));
        PrintCall(f, 30);
        var two = Fn(1, 0, true, h =>
        {
            h.VarArg(1, 3);
            h.Return(0, 4);
        });
        f.Closure(31, two);
        PrintCall(f, 31, Rk(f.Num(1)));
        PrintCall(f, 31, Rk(f.Num(1)), Rk(f.Num(2)), Rk(f.Num(3)), Rk(f.Num(4)));
        var count = Fn(0, 0, true, h =>
        {
            h.GetGlobal(0, "select");
            h.LoadK(1, h.Str("#"));
            h.VarArg(2, 0);
            h.Call(0, 0, 0);
            h.Return(0, 0);
        });
        f.Closure(32, count);
        f.LoadNil(33, 34);
        PrintCall(f, 32, 33, 34);
        // tail calls: deep Lua recursion, to a C function, to a __call table, TAILCALL_I_R1
        var down = Fn(1, 0, false, h =>
        {
            int done = h.NewLabel();
            h.Cmp(EQ, 1, 0, Rk(h.Num(0)), done);
            h.GetGlobal(1, "vmtest_down");
            h.Arith(SUB, 2, 0, Rk(h.Num(1)));
            h.TailCall(1, 2, 0);
            h.Return(1, 0);
            h.Mark(done);
            h.LoadK(1, h.Str("done"));
            h.Return(1, 2);
        });
        f.Closure(35, down);
        f.SetGlobal(35, "vmtest_down");
        PrintCall(f, 35, Rk(f.Num(20000)));
        var toC = Fn(1, 0, false, h =>
        {
            h.GetGlobal(1, "tostring");
            h.Move(2, 0);
            h.TailCall(1, 2, 0);
            h.Return(1, 0);
        });
        f.Closure(36, toC);
        PrintCall(f, 36, Rk(f.Num(1.5f)));
        PrintCall(f, 36, Rk(f.Bool(true)));
        var callee = Fn(2, 0, false, h =>
        {
            h.LoadK(2, h.Str("called"));
            h.Move(3, 1);
            h.Return(2, 3);
        });
        f.NewTable(37, 0, 0);
        f.NewTable(38, 0, 1);
        f.Closure(39, callee);
        f.SetField(38, "__call", 39);
        SetMetatable(f, 37, 38);
        var toTable = Fn(1, 0, false, h =>
        {
            h.Move(1, 0);
            h.LoadK(2, h.Str("x"));
            h.TailCall(1, 2, 0);
            h.Return(1, 0);
        });
        f.Closure(40, toTable);
        PrintCall(f, 40, 37);                           // TAILCALL_M
        PrintCall(f, 37, Rk(f.Str("y")));               // CALL_M
        var leaf = ReturnsConst("leaf");
        f.Closure(41, leaf);
        f.SetGlobal(41, "vmtest_leaf");
        var r1 = Fn(0, 0, false, h =>
        {
            h.GetGlobal(0, "vmtest_leaf");
            h.TailCall(0, 1, 0);                        // TAILCALL_I_R1
            h.Return(0, 0);
        });
        f.Closure(42, r1);
        PrintCall(f, 42);
        var r2 = Fn(0, 0, false, h =>
        {
            h.GetGlobal(0, "vmtest_leaf");
            h.Call(0, 1, 2);                            // CALL_I_R1
            h.Return(0, 2);
        });
        f.Closure(43, r2);
        PrintCall(f, 43);
        // one CALL site and one TAILCALL site cycling through callee kinds: Lua, C, __call table, Lua, nil
        var site = Fn(1, 0, false, h =>
        {
            h.Move(1, 0);
            h.Call(1, 1, 0);
            h.Return(1, 0);
        });
        var tsite = Fn(1, 0, false, h =>
        {
            h.Move(1, 0);
            h.TailCall(1, 1, 0);
            h.Return(1, 0);
        });
        var gsite = Fn(1, 0, false, h =>
        {
            h.Move(1, 0);
            h.Call(1, 1, 0);
            h.Generic(h.Pc - 1);                        // the generic CALL (0x1e)
            h.Return(1, 0);
        });
        var gtsite = Fn(1, 0, false, h =>
        {
            h.Move(1, 0);
            h.TailCall(1, 1, 0);
            h.Generic(h.Pc - 1);                        // the generic TAILCALL (0x25)
            h.Return(1, 0);
        });
        f.Closure(44, site);
        f.Closure(45, tsite);
        f.GetGlobal(46, "print");
        f.Closure(48, gsite);
        f.Closure(49, gtsite);
        foreach (int s in new[] { 44, 45, 48, 49 })
        {
            foreach (int c in new[] { 41, 46, 37, 41, 46 })
                PrintCall(f, s, c);
            f.LoadNil(47, 47);
            PCall(f, s, 47);
            PrintCall(f, s, 41);
        }
        // recursion through CALL_I and RETURN (nexeccalls)
        var fib = Fn(1, 0, false, h =>
        {
            int small = h.NewLabel();
            h.Cmp(LT, 1, 0, Rk(h.Num(2)), small);
            h.GetGlobal(1, "vmtest_fib");
            h.Arith(SUB, 2, 0, Rk(h.Num(1)));
            h.Call(1, 2, 2);
            h.GetGlobal(2, "vmtest_fib");
            h.Arith(SUB, 3, 0, Rk(h.Num(2)));
            h.Call(2, 2, 2);
            h.Arith(ADD, 1, 1, 2);
            h.Return(1, 2);
            h.Mark(small);
            h.Return(0, 2);
        });
        f.Closure(51, fib);
        f.SetGlobal(51, "vmtest_fib");
        PrintCall(f, 51, Rk(f.Num(15)));
        // C stack depth: function f() return pcall(f) end
        var deep = Fn(0, 0, false, h =>
        {
            h.GetGlobal(0, "pcall");
            h.GetGlobal(1, "vmtest_deep");
            h.TailCall(0, 2, 0);
            h.Return(0, 0);
        });
        f.Closure(52, deep);
        f.SetGlobal(52, "vmtest_deep");
        f.GetGlobal(S, "select");
        f.LoadK(S + 1, f.Str("#"));
        f.Move(S + 2, 52);
        f.Call(S + 2, 1, 0);
        f.Call(S, 0, 2);
        f.Move(53, S);
        Print(f, 53);
        f.Return(0, 1);
        return f;
    }

    // ---- VMTest.Loops: FORPREP FORLOOP TFORLOOP (ipairs/next/hpairs fast paths, generic) CONCAT ------------------------

    static HksAsm Loops()
    {
        var f = new HksAsm();
        Say(f, "loops");
        var ranges = new (object Init, object Limit, object Step)[]
        {
            (1f, 5f, 1f), (10f, 1f, -3f), (1f, 0f, 1f), (1f, 1f, 0f), (1f, 2f, 0f), (0.1f, 1f, 0.1f),
            ("1", "3", "1"), (1f, 3.5f, 1f), (0f, 1e10f, 1f), (0f, 2147483648f, 536870912f), (-1f, -3f, -1f),
            (0x7fc00000u, 1f, 1f), (1f, 0x7f800000u, 1e38f), (3f, 1f, -0.5f),
        };
        foreach (var (init, limit, step) in ranges)
        {
            int body = f.NewLabel(), loop = f.NewLabel();
            f.LoadK(0, K(f, init));
            f.LoadK(1, K(f, limit));
            f.LoadK(2, K(f, step));
            f.ForPrep(0, loop);
            f.Mark(body);
            Print(f, 3);
            f.Mark(loop);
            f.ForLoop(0, body);
            f.Move(4, 1);
            Print(f, Rk(f.Str("end")), 0, 4, 2);
        }
        foreach (int kind in new[] { 0, 1, 2 })
        {
            var g = Fn(0, 0, false, h =>
            {
                int body = h.NewLabel(), loop = h.NewLabel();
                h.LoadK(0, h.Num(1));
                if (kind == 0)
                    h.LoadNil(1, 1);
                else
                    h.LoadK(1, h.Num(2));
                if (kind == 2)
                    h.LoadK(2, h.Str("x"));
                else
                    h.LoadK(2, h.Num(1));
                h.ForPrep(0, loop);
                h.Mark(body);
                h.Mark(loop);
                h.ForLoop(0, body);
                h.Return(0, 1);
            });
            f.Closure(20, g);
            PCall(f, 20);
        }
        // the table the iterators walk
        f.NewTable(10, 4, 8);
        f.LoadK(11, f.Num(10));
        f.LoadK(12, f.Num(20));
        f.LoadNil(13, 13);
        f.LoadK(14, f.Num(40));
        f.SetList(10, 4, 1);
        // Only value-hashed keys (numbers, booleans): string keys hash by their address (hks_table.cpp), which depends
        // on the absolute heap addresses, so their order is not comparable with a reference built on another heap.
        foreach (float key in new[] { 7f, 100f, -3f, 1e9f, 0.25f, 12345f, 6f })
            f.SetTable(10, Rk(f.Num(key)), Rk(f.Str($"k{key}")));
        f.SetTable(10, Rk(f.Num(2.5f)), Rk(f.Str("float key")));
        f.SetTable(10, Rk(f.Bool(false)), Rk(f.Str("false key")));
        f.SetTable(10, Rk(f.Bool(true)), Rk(f.Str("bool key")));
        // Iterator frames live at R20, above every live register: a CALL nil-fills its frame above the results up
        // to maxstacksize (hksD_poscallC_vm 00673db0), so compiled code never keeps live values above a call.
        // ipairs / pairs / hpairs: the hks_base_ipairs_aux / hks_base_next_aux / LUI_LuaCall_Print fast paths
        foreach (string iter in new[] { "ipairs", "pairs", "hpairs" })
        {
            int body = f.NewLabel(), check = f.NewLabel();
            Say(f, iter);
            f.GetGlobal(20, iter);
            f.Move(21, 10);
            f.Call(20, 2, 4);
            f.Jmp(check);
            f.Mark(body);
            Print(f, 23, 24);
            f.Mark(check);
            f.TForLoop(20, 2, body);
        }
        {
            // next directly: for k, v in next, t
            int body = f.NewLabel(), check = f.NewLabel();
            Say(f, "next");
            f.GetGlobal(20, "next");
            f.Move(21, 10);
            f.LoadNil(22, 22);
            f.Jmp(check);
            f.Mark(body);
            Print(f, 23, 24);
            f.Mark(check);
            f.TForLoop(20, 2, body);
        }
        {
            // ipairs' iterator with a float control value (hks_ftoi_trunc(1.5) + 1)
            int body = f.NewLabel(), check = f.NewLabel();
            Say(f, "ipairs 1.5");
            f.GetGlobal(20, "ipairs");
            f.Move(21, 10);
            f.Call(20, 2, 2);
            f.Move(21, 10);
            f.LoadK(22, f.Num(1.5f));
            f.Jmp(check);
            f.Mark(body);
            Print(f, 23, 24);
            f.Mark(check);
            f.TForLoop(20, 2, body);
        }
        {
            // three loop variables with a C iterator: the generic path
            int body = f.NewLabel(), check = f.NewLabel();
            Say(f, "ipairs c=3");
            f.GetGlobal(20, "ipairs");
            f.Move(21, 10);
            f.Call(20, 2, 4);
            f.Jmp(check);
            f.Mark(body);
            Print(f, 23, 24, 25);
            f.Mark(check);
            f.TForLoop(20, 3, body);
        }
        {
            // a Lua iterator: generic path
            var iter = Fn(2, 0, false, h =>
            {
                int more = h.NewLabel();
                h.Cmp(LT, 1, 1, Rk(h.Num(3)), more);
                h.Return(0, 1);
                h.Mark(more);
                h.Arith(ADD, 2, 1, Rk(h.Num(1)));
                h.Arith(MUL, 3, 2, Rk(h.Num(10)));
                h.Return(2, 3);
            });
            int body = f.NewLabel(), check = f.NewLabel();
            Say(f, "lua iterator");
            f.Closure(20, iter);
            f.LoadNil(21, 21);
            f.LoadK(22, f.Num(0));
            f.Jmp(check);
            f.Mark(body);
            Print(f, 23, 24);
            f.Mark(check);
            f.TForLoop(20, 2, body);
        }
        // CONCAT: strings and number formatting, errors, __concat
        // (no NaN / inf / exponent forms: their text is the C runtime's printf, which differs between retail's VS2010
        // LIBCMT, HksLibCrt.cs, and a modern reference build)
        uint[] numbers = [0x3fc00000, 0x42c80000, 0x3dcccccd, 0x80000000, 0x4b800001, 0x3eaaaaab, 0xc2f6e979, 0x3a83126f];
        f.LoadK(0, f.Str("<"));
        for (int i = 0; i < numbers.Length; ++i)
            f.LoadK(1 + i, f.NumBits(numbers[i]));
        f.LoadK(1 + numbers.Length, f.Str(">"));
        f.Concat(20, 0, 1 + numbers.Length);
        Print(f, 20);
        f.LoadK(0, f.Str("a"));
        f.LoadK(1, f.Str(""));
        f.LoadK(2, f.Str("b"));
        f.Concat(20, 0, 2);
        f.Concat(21, 2, 2);
        Print(f, 20, 21);
        foreach (int kind in new[] { 0, 1 })
        {
            var g = Fn(0, 0, false, h =>
            {
                h.LoadK(0, h.Str("x"));
                if (kind == 0)
                    h.NewTable(1, 0, 0);
                else
                    h.LoadBool(1, 1, 0);
                h.Concat(2, 0, 1);
                h.Return(2, 2);
            });
            f.Closure(20, g);
            PCall(f, 20);
        }
        var cat = Fn(2, 0, false, h =>
        {
            h.LoadK(2, h.Str("cat"));
            h.Return(2, 2);
        });
        f.NewTable(22, 0, 0);
        f.NewTable(23, 0, 1);
        f.Closure(24, cat);
        f.SetField(23, "__concat", 24);
        SetMetatable(f, 22, 23);
        f.LoadK(25, f.Str("s"));
        f.Move(26, 22);
        f.LoadK(27, f.Str("t"));
        f.Concat(28, 25, 27);
        Print(f, 28);
        f.Return(0, 1);
        return f;
    }

    // ---- VMTest.Misc: no-op opcodes, GETGLOBAL_MEM, environment metamethods (GETGLOBAL/SETGLOBAL tails) -------------

    static HksAsm Misc()
    {
        var f = new HksAsm();
        Say(f, "misc");
        // Opcodes retail's jump table sends straight back to the fetch (INTRINSIC_*, NEWSTRUCT, DATA, the SLOT and
        // CHECKTYPE families, 0x59, 0x5a). Each is followed by a LOADK (no R1 variant) so the load-time R1 pass does
        // not rewrite the next instruction.
        int[] noops = [0x1f, 0x20, 0x21, 0x22, 0x23, 0x24, 0x4b, 0x4c, 0x4d, 0x4e, 0x4f, 0x50, 0x51, 0x52, 0x53, 0x54,
                       0x55, 0x56, 0x57, 0x59, 0x5a];
        f.LoadK(0, f.Num(1));
        foreach (int op in noops)
        {
            f.Raw((uint)op << 25 | 0x00000000);
            f.LoadK(1, f.Num(op));
        }
        Print(f, 0, 1);
        // GETGLOBAL_MEM (0x5b)
        f.LoadK(2, f.Str("mem"));
        f.SetGlobal(2, "vmtest_mem");
        f.Abx(GETGLOBAL_MEM, 3, f.Str("vmtest_mem"));
        f.Abx(GETGLOBAL_MEM, 4, f.Str("vmtest_nothing"));
        Print(f, 3, 4);
        // the environment's metatable: GETGLOBAL's __index tail, SETGLOBAL's __newindex out-of-line path
        var envIndex = Fn(2, 0, false, h =>
        {
            h.Move(2, 1);
            h.LoadK(3, h.Str("?"));
            h.Concat(2, 2, 3);
            h.Return(2, 2);
        });
        var envNewIndex = Fn(3, 0, false, h =>
        {
            h.GetGlobal(3, "rawset");
            h.Move(4, 0);
            h.Move(5, 1);
            h.Move(6, 2);
            h.LoadK(7, h.Str("!"));
            h.Concat(6, 6, 7);
            h.Call(3, 4, 1);
            h.Return(0, 1);
        });
        f.GetGlobal(10, "_G");
        f.GetGlobal(11, "setmetatable");                  // keep the functions: after the metatable, globals change
        f.GetGlobal(12, "print");
        f.NewTable(13, 0, 2);
        f.Closure(14, envIndex);
        f.SetField(13, "__index", 14);
        f.Closure(15, envNewIndex);
        f.SetField(13, "__newindex", 15);
        f.Move(16, 11);
        f.Move(17, 10);
        f.Move(18, 13);
        f.Call(16, 3, 1);
        f.GetGlobal(20, "vmtest_absent");
        f.Abx(GETGLOBAL_MEM, 21, f.Str("vmtest_absent2"));
        f.LoadK(22, f.Str("value"));
        f.SetGlobal(22, "vmtest_new");
        f.GetGlobal(23, "vmtest_new");
        f.SetGlobal(22, "vmtest_new");                    // existing: raw
        f.GetGlobal(24, "vmtest_new");
        f.Move(25, 12);
        f.Move(26, 20);
        f.Move(27, 21);
        f.Move(28, 23);
        f.Move(29, 24);
        f.Call(25, 5, 1);
        f.Move(16, 11);
        f.Move(17, 10);
        f.LoadNil(18, 18);
        f.Call(16, 3, 1);
        f.GetGlobal(30, "vmtest_absent");
        Print(f, 30);
        f.Return(0, 1);
        return f;
    }
}
