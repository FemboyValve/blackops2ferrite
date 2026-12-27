using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;

/// <summary>
/// T6ContentTests hkslib: checks of the HavokScript standard libraries (HksLib*.cs, HksCrt).
///   hkslib printf             the MSVC CRT printf (HksCrt._output / _vsnprintf / _vsnprintf_s) against reference
///                             strings produced by the legacy MSVC CRT (msvcrt.dll _snprintf, whose $I10_OUTPUT digits
///                             match the retail LIBCMT's emulated code on 20k random floats): 45 single cases, and CRC32
///                             digests of 238776 float and 320000 integer conversions over LCG-generated arguments
///   hkslib libs               a LUI-configured VM with hks_luaL_openlibs: the library tables, string (find / match /
///                             gsub / gmatch / format / byte / sub / rep / upper / lower / reverse, retail pattern quirks),
///                             table (sort with and without comparator, insert, remove, concat, maxn, getn), math.random
///                             sequences (CRT rand), tostring / tonumber / select / unpack
///   hkslib patterns           6000 generated string.find / string.match cases whose results digest must equal the one
///                             t6mp's own parse_pattern (00558f00) + rg_find (0044d7e0) produce under x86 emulation
///   hkslib require &lt;install&gt;  require resolution through package.loaders of LUI.LUI, T6.CoDRoot and T6.main against the
///                             plugin's patch_mp + patch_ui_mp RawFiles (vm_loader, getNextFile over package.path,
///                             hksL_loadfile_FastFile), and the lui_checksum_enabled CRC of the LUI.LUI + T6.CoDRoot load
///                             set (golden: 22 files, aab960f7)
/// </summary>
internal static class HksLibCommand
{
    public static int Run(string[] args)
    {
        return args.Length == 0 ? Usage() : args[0] switch
        {
            "printf" => Printf(),
            "libs" => Libs(),
            "patterns" => Patterns(),
            "require" when args.Length >= 2 => Require(args[1]),
            _ => Usage(),
        };
    }

    static int Usage()
    {
        Console.Error.WriteLine("usage: T6ContentTests hkslib printf | libs | patterns | require <install>");
        return 2;
    }

    static int failures_;
    static int checks_;

    static void Check(bool ok, string what)
    {
        ++checks_;
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"  FAIL {what}");
        }
    }

    static void Expect<T>(T actual, T expected, string what) =>
        Check(EqualityComparer<T>.Default.Equals(actual, expected), $"{what}: got {Show(actual)}, expected {Show(expected)}");

    static string Show<T>(T v) => v is string s ? "\"" + s.Replace("\n", "\\n").Replace("\t", "\\t") + "\"" : $"{v}";

    static int Finish(string name)
    {
        Console.WriteLine($"{checks_} checks");
        Console.WriteLine(failures_ == 0 ? $"{name} PASSED" : $"{name} FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }

    // =================================================================================================================
    // printf
    // =================================================================================================================

    static string Fmt(string format, HksPrintfArg arg) =>
        Encoding.Latin1.GetString(HksCrt._output(Encoding.Latin1.GetBytes(format), [arg], secure: true));

    static int Printf()
    {
        failures_ = 0;
        checks_ = 0;
        // (format, double bits, legacy MSVC CRT output)
        (string F, string Bits, string Expected)[] doubles =
        [
            ("%0.8g", "9a9999999999b93f", "0.1"), ("%0.8g", "408cb5781daf1544", "1e+020"),
            ("%0.8g", "77be9f1a2fdd5e40", "123.456"), ("%0.8g", "0000000000000080", "-0"),
            ("%0.8g", "000000000000f07f", "1.#INF"), ("%0.8g", "000000000000f0ff", "-1.#INF"),
            ("%0.8g", "000000000000f8ff", "-1.#IND"), ("%0.8g", "000000000000f87f", "1.#QNAN"),
            ("%.2f", "000000000000f07f", "1.#J"), ("%.1f", "000000000000f07f", "1.$"),
            ("%f", "000000000000f07f", "1.#INF00"), ("%e", "000000000000f83f", "1.500000e+000"),
            ("%E", "59f3f8c21f6ea501", "1.000000E-300"), ("%g", "00000000006af840", "100000"),
            ("%g", "0000000080842e41", "1e+006"), ("%g", "2d431cebe2361a3f", "0.0001"),
            ("%g", "f168e388b5f8e43e", "1e-005"), ("%.0f", "0000000000000440", "3"),
            ("%.0f", "000000000000e03f", "1"), ("%.3f", "355eba490c02f03f", "1.000"),
            ("%#.0f", "0000000000000840", "3."), ("%#g", "000000000000f03f", "1.00000"),
            ("%010.3f", "6e861bf0f92109c0", "-00003.142"), ("%+g", "0000000000000040", "+2"),
            ("% g", "0000000000000040", " 2"), ("%-10.2f|", "000000000000f83f", "1.50      |"),
            ("%.14g", "000000403333d33f", "0.30000001192093"), ("%0.8g", "0000001000007041", "16777217"),
            ("%0.8g", "000000e0ffffef47", "3.4028235e+038"), ("%0.8g", "000000000000a036", "1.4012985e-045"),
            ("%.0e", "0000000000002340", "1e+001"),
        ];
        foreach (var (f, bits, expected) in doubles)
        {
            double v = BitConverter.Int64BitsToDouble(BitConverter.ToInt64(Convert.FromHexString(bits)));
            Expect(Fmt(f, v), expected, $"printf(\"{f}\", {bits})");
        }
        (string F, int V, string Expected)[] ints =
        [
            ("%d", int.MinValue, "-2147483648"), ("%x", -1, "ffffffff"), ("%#o", 8, "010"), ("%#o", 0, "0"),
            ("%.0d", 0, ""), ("%5.3d", -7, " -007"), ("%c", 65, "A"), ("%02x", 10, "0a"), ("%08X", -559038737, "DEADBEEF"),
            ("%p", 0x1234ab, "001234AB"),
        ];
        foreach (var (f, v, expected) in ints)
            Expect(Fmt(f, v), expected, $"printf(\"{f}\", {v})");
        (string F, string V, string Expected)[] strings =
        [
            ("%s", "hello", "hello"), ("%10s", "abc", "       abc"), ("%-10s|", "abc", "abc       |"), ("%.2s", "hello", "he"),
            ("%05s", "ab", "000ab"),
        ];
        foreach (var (f, v, expected) in strings)
            Expect(Fmt(f, HksPrintfArg.Str(Encoding.Latin1.GetBytes(v))), expected, $"printf(\"{f}\", \"{v}\")");
        Expect(Fmt("%s", HksPrintfArg.CStr(0)), "(null)", "printf(\"%s\", NULL)");

        // String sinks.
        Span<byte> b4 = stackalloc byte[4];
        Expect(HksCrt._vsnprintf(b4, "abcd"u8, []), 4, "_vsnprintf exact fit returns the length (no NUL)");
        Expect(HksCrt._vsnprintf(b4, "abcde"u8, []), -1, "_vsnprintf overflow returns -1");
        Expect(HksCrt._vsnprintf_s(b4, "abcd"u8, []), -1, "_vsnprintf_s(_TRUNCATE) exact fit truncates");
        Expect(Encoding.Latin1.GetString(b4), "abc\0", "_vsnprintf_s(_TRUNCATE) keeps size - 1 characters and a NUL");
        Expect(HksCrt._vsnprintf_s(b4, "abc"u8, []), 3, "_vsnprintf_s fit");

        // Bulk digests (the reference values from msvcrt.dll _snprintf over the same arguments).
        string[] ff = ["%0.8g", "%.2f", "%g", "%e", "%.14g", "%5.1f", "%.3f", "%#g", "%010.4f", "%-12.5E", "%+.0f", "%.20f"];
        uint x = 0x12345678;
        uint crc = 0;
        int count = 0;
        for (int k = 0; k < 20000; ++k)
        {
            x = unchecked(x * 1664525 + 1013904223);
            if ((x & 0x7f800000) == 0x7f800000 && (x & 0x7fffff) != 0)
                continue;
            double v = BitConverter.UInt32BitsToSingle(x);
            foreach (var f in ff)
            {
                crc = Hks.LUI_ChecksumAccumulate_desc(HksCrt._output(Encoding.Latin1.GetBytes(f), [v], secure: true), crc);
                crc = Hks.LUI_ChecksumAccumulate_desc("\n"u8, crc);
                count++;
            }
        }
        Expect((crc, count), (0x237d9843u, 238776), "float conversions digest");
        string[] fi = ["%d", "%5d", "%-5d", "%05d", "%x", "%X", "%#x", "%o", "%#o", "%u", "%+d", "% d", "%.3d", "%8.3d", "%c", "%3c"];
        x = 0x9e3779b9;
        crc = 0;
        count = 0;
        for (int k = 0; k < 20000; ++k)
        {
            x = unchecked(x * 1664525 + 1013904223);
            int v = (int)x;
            foreach (var f in fi)
            {
                crc = Hks.LUI_ChecksumAccumulate_desc(HksCrt._output(Encoding.Latin1.GetBytes(f), [v], secure: true), crc);
                crc = Hks.LUI_ChecksumAccumulate_desc("\n"u8, crc);
                count++;
            }
        }
        Expect((crc, count), (0x1af15968u, 320000), "integer conversions digest");

        // strtod: 20000 generated strings; the reference digest is t6mp's own __strtod_l (00a7dc18: _fltin2,
        // __strgtold12_l, _ld12tod) executed under x86 emulation over the t6mp image (line "<s>|<double LE hex>|<end>").
        (string S, string Hex, int End)[] strtods =
        [
            ("12.5", "0000000000002940", 4), (" 40.e-84", "1aa9367c3b6dd32e", 8), ("1e400", "000000000000f07f", 5),
            (".5", "000000000000e03f", 2), ("-599418", "00000000f44a22c1", 7), ("46.e21", "011c737a547ba344", 6),
            ("abc", "0000000000000000", 0), ("-0", "0000000000000080", 2), ("1e-400", "0000000000000000", 6),
        ];
        foreach (var (s, hex, end) in strtods)
        {
            double d = HksCrt.strtod(Encoding.Latin1.GetBytes(s), out int e);
            Expect((Convert.ToHexString(BitConverter.GetBytes(d)).ToLowerInvariant(), e), (hex, end), $"strtod(\"{s}\")");
        }
        {
            var r = new PatternRng(0x51de7e2a);
            string[] specials = ["0x1A", ".", "-.", "1e", "1e+", "  12  ", "inf", "1.5d3", "0.0000001", "1e400", "1e-400", "-0", "abc",
                new string('9', 40)];
            string Ds(uint n)
            {
                var sb = new StringBuilder();
                for (uint i = 0; i < n; ++i)
                    sb.Append((char)('0' + r.Next() % 10));
                return sb.ToString();
            }
            crc = 0;
            for (int i = 0; i < 20000; ++i)
            {
                uint k = r.Next() % 10;
                var s = new StringBuilder();
                if (r.Next() % 3 == 0)
                    s.Append(' ');
                if (r.Next() % 4 == 0)
                    s.Append('-');
                if (k < 3)
                {
                    s.Append(Ds(1 + r.Next() % 8));
                }
                else if (k < 6)
                {
                    s.Append(Ds(r.Next() % 6));
                    s.Append('.');
                    s.Append(Ds(1 + r.Next() % 9));
                }
                else if (k < 8)
                {
                    s.Append(Ds(1 + r.Next() % 3));
                    s.Append('.');
                    s.Append(Ds(r.Next() % 4));
                    s.Append('e');
                    if (r.Next() % 2 != 0)
                        s.Append('-');
                    s.Append(Ds(1 + r.Next() % 2));
                }
                else if (k == 8)
                {
                    s.Append(Ds(1 + r.Next() % 30));
                    s.Append('.');
                    s.Append(Ds(r.Next() % 30));
                }
                else
                {
                    s.Append(specials[r.Next() % 14]);
                }
                string text = s.ToString();
                double d = HksCrt.strtod(Encoding.Latin1.GetBytes(text), out int e);
                string line = $"{text}|{Convert.ToHexString(BitConverter.GetBytes(d)).ToLowerInvariant()}|{e}\n";
                crc = Hks.LUI_ChecksumAccumulate_desc(Encoding.Latin1.GetBytes(line), crc);
            }
            Expect(crc.ToString("x8"), "ec929a35", "strtod digest (t6mp __strtod_l under emulation)");
        }
        return Finish("HKS PRINTF");
    }

    // =================================================================================================================
    // A LUI-configured VM (LUI_Init 005501e0's settings, the 6 MB fixed heap over LUI_Main) with the standard
    // libraries opened. Host-only function addresses 0xf00006xx name the test's allocator and C functions.
    // =================================================================================================================

    const uint TestLuiMainAllocAddress = 0xf0000601;
    static uint nextFunctionAddress_ = 0xf0000700;
    static bool registered_;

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
        readonly HksVm.Scope scope_;

        public TestVm(IHksRawFileSource? rawFiles = null)
        {
            if (!registered_)
            {
                registered_ = true;
                HksHeap.RegisterNatives();
                HksNatives.RegisterAlloc(TestLuiMainAllocAddress, TestLuiMainAlloc, "hkslib test LUI_Main");
            }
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
            settings.outOfMemory = 0x0049e650;
            uint mark = Hks.CStackMark();
            uint fh = Hks.CStackAlloc(HL.HksFixedHeapSettings.Size);
            HksHeap.HksFixedHeapSettings_ctor(Memory, fh);
            Memory.W32(fh + HL.HksFixedHeapSettings.size, HksMemory.LuiMainSize);
            Memory.W32(fh + HL.HksFixedHeapSettings.alloc, TestLuiMainAllocAddress);
            Memory.W32(fh + HL.HksFixedHeapSettings.allocUd, 0u);
            uint heap = HksHeap.hks_fixedheapcreate(Memory, fh);
            Hks.CStackRelease(mark);
            settings.allocUd = heap;
            settings.alloc = HksHeap.hks_fixedheapallocator_Address;
            L = Hks.hksi_lua_newstate(settings);
            Hks.hks_lua_gc(L, 0, 0);
            Hks.hks_bindRawFileSource(Memory, rawFiles);
            Hks.hks_luaL_openlibs(L);
        }

        public void Dispose() => scope_.Dispose();
    }

    // A C closure over `body` at a fresh host-only address.
    static void PushC(uint L, HksCFunction body, string debugName)
    {
        uint address = nextFunctionAddress_++;
        HksNatives.Register(address, body, debugName);
        Hks.hks_pushcclosure(L, address, 0, Encoding.Latin1.GetBytes(debugName), 0);
    }

    // One result slot rendered: s:<text>, n:<%0.8g>, b:true, nil, or the type name.
    static string Val(uint L, int idx)
    {
        uint o = Hks.hks_index2adr_checked(L, idx);
        if (o == 0)
            return "none";
        var v = Hks.getobj(o);
        switch (v.t & 0xf)
        {
            case Hks.HKS_TNIL:
                return "nil";
            case Hks.HKS_TBOOLEAN:
                return v.v != 0 ? "true" : "false";
            case Hks.HKS_TNUMBER:
                return "n:" + Fmt("%0.8g", (double)v.n);
            case Hks.HKS_TSTRING:
                return "s:" + Encoding.Latin1.GetString(Hks.hks_strbytes(v.v));
            default:
                return Encoding.Latin1.GetString(Hks.hks_typename_idx(L, idx));
        }
    }

    // Calls lib.fn(args) under hksi_lua_pcall; returns the results joined with ',' (or "ERR:<message>").
    static string Call(uint L, string lib, string fn, params object?[] args)
    {
        int top = Hks.hks_gettop(L);
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(lib));
        Hks.hks_getfield(L, -1, Encoding.Latin1.GetBytes(fn));
        Hks.hks_remove(L, -2);
        foreach (var a in args)
            Push(L, a);
        int status = Hks.hksi_lua_pcall(L, args.Length, -1, 0);
        string r;
        if (status != 0)
        {
            r = "ERR:" + Val(L, -1);
        }
        else
        {
            var parts = new List<string>();
            for (int i = top + 1; i <= Hks.hks_gettop(L); ++i)
                parts.Add(Val(L, i));
            r = string.Join(",", parts);
        }
        Hks.hks_settop(L, top);
        return r;
    }

    static void Push(uint L, object? a)
    {
        switch (a)
        {
            case null:
                Hks.hks_pushnil(L);
                break;
            case string s:
                Hks.hks_pushlstring(L, Encoding.Latin1.GetBytes(s));
                break;
            case bool b:
                Hks.hks_pushboolean(L, b ? 1 : 0);
                break;
            case int i:
                Hks.hks_pushnumber(L, i);
                break;
            case float f:
                Hks.hks_pushnumber(L, f);
                break;
            case double d:
                Hks.hks_pushnumber(L, (float)d);
                break;
            case HksCFunction fn:
                PushC(L, fn, "hkslib test function");
                break;
            case Dictionary<string, object> t:
                Hks.hks_createtable(L, 0, t.Count);
                foreach (var (k, v) in t)
                {
                    Push(L, v);
                    Hks.hks_setfield(L, -2, Encoding.Latin1.GetBytes(k));
                }
                break;
            case object[] arr:
                Hks.hks_createtable(L, arr.Length, 0);
                for (int i = 0; i < arr.Length; ++i)
                {
                    Hks.hks_pushnumber(L, i + 1);
                    Push(L, arr[i]);
                    Hks.hks_settable_idx(L, -3);
                }
                break;
            default:
                throw new ArgumentException($"cannot push {a.GetType()}");
        }
    }

    // Leaves the table built from `arr` in the globals as `name` (for the table library checks).
    static void SetGlobal(uint L, string name, object value)
    {
        Push(L, value);
        Hks.hks_setfield(L, Hks.HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(name));
    }

    // table.concat(global `name`, ",") rendered.
    static string Contents(uint L, string name)
    {
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(name));
        int n = (int)Hks.hks_objlen(L, Hks.getobj(Hks.hks_index2adr(L, -1)));
        var parts = new List<string>();
        for (int i = 1; i <= n; ++i)
        {
            Hks.hks_pushnumber(L, i);
            Hks.hks_rawget(L, Hks.getobj(Hks.hks_index2adr(L, -2)), Hks.getobj(Hks.hks_index2adr(L, -1)), out var v);
            Hks.setobj(Hks.hks_index2adr(L, -1), v);
            parts.Add(Val(L, -1).Replace("n:", "").Replace("s:", ""));
            Hks.hks_settop(L, -2);
        }
        Hks.hks_settop(L, -2);
        return string.Join(",", parts);
    }

    static string CallOn(uint L, string lib, string fn, string global, params object?[] extra)
    {
        int top = Hks.hks_gettop(L);
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(lib));
        Hks.hks_getfield(L, -1, Encoding.Latin1.GetBytes(fn));
        Hks.hks_remove(L, -2);
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(global));
        foreach (var a in extra)
            Push(L, a);
        int status = Hks.hksi_lua_pcall(L, 1 + extra.Length, -1, 0);
        string r;
        if (status != 0)
        {
            r = "ERR:" + Val(L, -1);
        }
        else
        {
            var parts = new List<string>();
            for (int i = top + 1; i <= Hks.hks_gettop(L); ++i)
                parts.Add(Val(L, i));
            r = string.Join(",", parts);
        }
        Hks.hks_settop(L, top);
        return r;
    }

    static int Libs()
    {
        failures_ = 0;
        checks_ = 0;
        using var vm = new TestVm();
        uint L = vm.L;
        Expect(Hks.hks_gettop(L), 0, "openlibs leaves the stack empty");

        // ---- globals and library tables ----
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "_VERSION"u8);
        Expect(Val(L, -1), "s:2011.3.1 r10778", "_VERSION");
        Hks.hks_settop(L, 0);
        foreach (var lib in (string[])["string", "table", "math", "debug", "os", "io", "package", "coroutine", "serialize", "profile", "havokscript"])
        {
            Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(lib));
            Expect(Val(L, -1), "table", $"global {lib}");
            Hks.hks_settop(L, 0);
        }
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "package"u8);
        Hks.hks_getfield(L, -1, "path"u8);
        Expect(Val(L, -1), "s:ui_mp/?.lua; ui/?.lua;", "package.path");
        Hks.hks_settop(L, 0);
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "io"u8);
        Hks.hks_getfield(L, -1, "stdout"u8);
        Expect(Val(L, -1), "userdata", "io.stdout");
        Hks.hks_settop(L, 0);
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "math"u8);
        Hks.hks_getfield(L, -1, "pi"u8);
        Expect(Val(L, -1), "n:3.1415927", "math.pi");
        Hks.hks_getfield(L, -2, "huge"u8);
        Expect(Val(L, -1), "n:1.#INF", "math.huge");
        Hks.hks_settop(L, 0);

        // ---- string: the retail pattern engine (parse_pattern 00558f00 / rg_find 0044d7e0) ----
        (string S, string P, object[] Extra, string Expected)[] finds =
        [
            ("hello world", "wor", [], "n:7,n:9"),
            ("hello", "l+", [], "n:3,n:4"),
            ("hello", "xyz", [], "nil"),
            ("a.b", ".", [1, true], "n:2,n:2"),
            ("^abc", "^a", [1, true], "nil"),                 // retail: a leading '^' anchors even when plain
            ("abcabc", "^b", [2], "nil"),                     // retail: an anchored pattern never matches at init > 1
            ("abcabc", "b", [-2], "n:5,n:5"),
            ("abc", "b", [10], "nil"),
            ("f(a(b)c)d", "%b()", [], "n:2,n:8"),
            ("key = val", "(%w+)%s*=%s*(%w+)", [], "n:1,n:9,s:key,s:val"),
            ("abc", "()", [], "n:1,n:0,n:1"),
            ("a$b", "$b", [], "n:2,n:3"),
        ];
        foreach (var (s, p, extra, expected) in finds)
            Expect(Call(L, "string", "find", [s, p, .. extra]), expected, $"string.find(\"{s}\", \"{p}\")");
        (string S, string P, string Expected)[] matches =
        [
            ("key=value", "(%w+)=(%w+)", "s:key,s:value"),
            ("  trim  ", "^%s*(.-)%s*$", "s:trim"),
            ("abc", "()b()", "n:2,n:3"),
            ("abab", "(ab)%1", "s:ab"),
            ("<a><b>", "<(.-)>", "s:a"),
            ("color colour", "colou?r", "s:color"),
            ("abc123", "[%a]+", "s:abc"),
            ("abc123", "[^%a]+", "s:123"),
            ("2024-09-25", "(%d+)-(%d+)-(%d+)", "s:2024,s:09,s:25"),
            ("hello", ".-", "s:"),
            ("hello", "l*", "s:"),
            ("$100", "%$(%d+)", "s:100"),
            ("a+b", "a%+b", "s:a+b"),
            ("aaa", "a-$", "s:aaa"),
            ("test.lua", "^(.+)%.lua$", "s:test"),
            ("x = 10, y = 20", "y = (%d+)", "s:20"),
            ("[tag]", "%[(.*)%]", "s:tag"),
            ("a1b2c3", "%a%d%a", "s:a1b"),
            ("ABCdef", "%u+", "s:ABC"),
            ("  x", "%S", "s:x"),
            ("m_foo_bar", "_(.*)_", "s:foo"),
            ("m_foo_bar", "_(.-)_", "s:foo"),
            ("aXb", "[A-Z]", "s:X"),
            ("a-b", "[%-]", "s:-"),
            ("hello", "(h)(e)(l)(l)(o)", "s:h,s:e,s:l,s:l,s:o"),
        ];
        foreach (var (s, p, expected) in matches)
            Expect(Call(L, "string", "match", s, p), expected, $"string.match(\"{s}\", \"{p}\")");
        Check(Call(L, "string", "match", "abc", "((").StartsWith("ERR:s:pattern parsing error\n"), "string.match malformed pattern");

        HksCFunction upper = static l =>
        {
            uint s = Hks.hks_luaL_checklstring(l, 1, out uint len);
            var bytes = Hks.M.Bytes(s, (int)len).ToArray();
            for (int i = 0; i < bytes.Length; ++i)
                bytes[i] = (byte)HksCrt.toupper(bytes[i]);
            Hks.hks_pushlstring(l, bytes);
            return 1;
        };
        (string S, string P, object R, object[] Extra, string Expected)[] gsubs =
        [
            ("hello world", "o", "0", [], "s:hell0 w0rld,n:2"),
            ("abc", "%w", "%0%0", [], "s:aabbcc,n:3"),
            ("hello world", "(%w+)", "<%1>", [], "s:<hello> <world>,n:2"),
            ("abc", "", "-", [], "s:-a-b-c-,n:4"),
            ("x=1, y=2", "(%w+)=(%w+)", "%2=%1", [], "s:1=x, 2=y,n:2"),
            ("hello", "l", "L", [1], "s:heLlo,n:1"),
            ("$name is $age", "%$(%w+)", new Dictionary<string, object> { ["name"] = "Bob", ["age"] = 7 }, [], "s:Bob is 7,n:2"),
            ("abc", "b", upper, [], "s:aBc,n:1"),
            ("abc def", "%w+", upper, [], "s:ABC DEF,n:2"),
            ("abc", "%w", "%%", [], "s:%%%,n:3"),
            ("abc", "x*", "-", [], "s:-a-b-c-,n:4"),
            ("one two", "(%w+)", 5, [], "s:5 5,n:2"),
        ];
        foreach (var (s, p, r, extra, expected) in gsubs)
            Expect(Call(L, "string", "gsub", [s, p, r, .. extra]), expected, $"string.gsub(\"{s}\", \"{p}\")");
        Check(Call(L, "string", "gsub", "abc", "b", "%").StartsWith("ERR:s:") &&
              Call(L, "string", "gsub", "abc", "b", "%").Contains("invalid Capture index"), "gsub trailing '%' is \"invalid Capture index\"");

        // gmatch: call the iterator until nil
        {
            Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "string"u8);
            Hks.hks_getfield(L, -1, "gmatch"u8);
            Hks.hks_remove(L, -2);
            Push(L, "one two  three");
            Push(L, "%a+");
            Expect(Hks.hksi_lua_pcall(L, 2, 1, 0), 0, "string.gmatch");
            var got = new List<string>();
            for (int k = 0; k < 10; ++k)
            {
                Hks.hks_pushvalue(L, -1);
                Expect(Hks.hksi_lua_pcall(L, 0, 1, 0), 0, "gmatch iterator call");
                string v = Val(L, -1);
                Hks.hks_settop(L, -2);
                if (v == "nil")
                    break;
                got.Add(v);
            }
            Expect(string.Join(",", got), "s:one,s:two,s:three", "gmatch iteration");
            Hks.hks_settop(L, 0);
        }

        (string F, object[] Args, string Expected)[] formats =
        [
            ("%d items", [3], "s:3 items"),
            ("%5.2f", [3.14159], "s: 3.14"),
            ("%s|%5s|%-5s|", ["a", "b", "c"], "s:a|    b|c    |"),
            ("%q", ["a\"b\n\0c"], "s:\"a\\\"b\\\n\\000c\""),
            ("%x", [255], "s:ff"),
            ("%3d%%", [50], "s: 50%"),
            ("%c%c", [72, 105], "s:Hi"),
            ("%.3s", ["abcdef"], "s:abc"),
            ("%g", [1e20], "s:1e+020"),
            ("%0.8g", [0.1], "s:0.1"),
            ("%5.1f", ["2.25"], "s:  2.3"),
            ("%d", [3.7], "s:3"),
            ("%d", [-3.7], "s:-3"),
            ("%5s", [12], "s:   12"),
            ("[%-8s]", ["ab"], "s:[ab      ]"),
            ("%02d:%02d", [5, 7], "s:05:07"),
        ];
        foreach (var (f, a, expected) in formats)
            Expect(Call(L, "string", "format", [f, .. a]), expected, $"string.format(\"{f}\")");
        Check(Call(L, "string", "format", "%d").Contains("more arguments expected in string.format"), "format missing argument");
        Check(Call(L, "string", "format", "%y", 1).Contains("Illegal %y at the end of the format"), "format illegal conversion");

        Expect(Call(L, "string", "byte", "ABC", 1, 3), "n:65,n:66,n:67", "string.byte");
        Expect(Call(L, "string", "char", 72, 105), "s:Hi", "string.char");
        Expect(Call(L, "string", "sub", "hello", 2, 4), "s:ell", "string.sub(2, 4)");
        Expect(Call(L, "string", "sub", "hello", -3), "s:llo", "string.sub(-3)");
        Expect(Call(L, "string", "rep", "ab", 3), "s:ababab", "string.rep");
        Expect(Call(L, "string", "upper", "abc\u00ff"), "s:ABC\u00ff", "string.upper (C locale)");
        Expect(Call(L, "string", "lower", "ABC"), "s:abc", "string.lower");
        Expect(Call(L, "string", "reverse", "abc"), "s:cba", "string.reverse");
        Expect(Call(L, "string", "len", "hello"), "n:5", "string.len");

        // ---- table ----
        SetGlobal(L, "t", new object[] { 5, 2, 8, 1, 9, 3 });
        Expect(CallOn(L, "table", "sort", "t"), "", "table.sort");
        Expect(Contents(L, "t"), "1,2,3,5,8,9", "table.sort numbers");
        SetGlobal(L, "t", new object[] { "pear", "apple", "fig", "banana" });
        CallOn(L, "table", "sort", "t");
        Expect(Contents(L, "t"), "apple,banana,fig,pear", "table.sort strings");
        HksCFunction greater = static l =>
        {
            Hks.hks_pushboolean(l, Hks.hks_luaL_checknumber(l, 1) > Hks.hks_luaL_checknumber(l, 2) ? 1 : 0);
            return 1;
        };
        SetGlobal(L, "t", new object[] { 4, 7, 1, 9, 3, 3, 8 });
        CallOn(L, "table", "sort", "t", greater);
        Expect(Contents(L, "t"), "9,8,7,4,3,3,1", "table.sort with a comparator");
        {
            uint x = 0x2545f491;
            var list = new object[200];
            var values = new List<int>();
            for (int i = 0; i < list.Length; ++i)
            {
                x = unchecked(x * 1664525 + 1013904223);
                int v = (int)(x >> 20);
                list[i] = v;
                values.Add(v);
            }
            values.Sort();
            SetGlobal(L, "t", list);
            CallOn(L, "table", "sort", "t");
            Expect(Contents(L, "t"), string.Join(",", values.Select(v => Fmt("%0.8g", (double)(float)v))), "table.sort 200 numbers");
        }
        SetGlobal(L, "t", new object[] { "a", "b", "c" });
        CallOn(L, "table", "insert", "t", "d");
        CallOn(L, "table", "insert", "t", 1, "z");
        Expect(Contents(L, "t"), "z,a,b,c,d", "table.insert");
        Expect(CallOn(L, "table", "remove", "t"), "s:d", "table.remove (last)");
        Expect(CallOn(L, "table", "remove", "t", 1), "s:z", "table.remove (first)");
        Expect(Contents(L, "t"), "a,b,c", "table.remove result");
        Expect(CallOn(L, "table", "concat", "t", "-"), "s:a-b-c", "table.concat");
        Expect(CallOn(L, "table", "concat", "t", ", ", 2, 3), "s:b, c", "table.concat(i, j)");
        Expect(CallOn(L, "table", "getn", "t"), "n:3", "table.getn");
        Expect(CallOn(L, "table", "maxn", "t"), "n:3", "table.maxn");
        Check(CallOn(L, "table", "insert", "t").Contains("inserted value must be specified") ||
              CallOn(L, "table", "insert", "t").StartsWith("ERR:"), "table.insert without a value");

        // ---- math ----
        Call(L, "math", "randomseed", 1);
        var rnd = new List<string>();
        for (int k = 0; k < 8; ++k)
        {
            Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "math"u8);
            Hks.hks_getfield(L, -1, "random"u8);
            Hks.hks_remove(L, -2);
            Hks.hksi_lua_pcall(L, 0, 1, 0);
            rnd.Add(BitConverter.SingleToUInt32Bits(Hks.getobj(Hks.hks_index2adr(L, -1)).n).ToString("x8"));
            Hks.hks_settop(L, 0);
        }
        Expect(string.Join(" ", rnd), "3aa40148 3f104721 3e45f18c 3f4f099e 3f15c32c 3ef5b1eb 3eb35967 3f655dcb", "math.random() after randomseed(1)");
        var r10 = new List<string>();
        for (int k = 0; k < 8; ++k)
            r10.Add(Call(L, "math", "random", 10).Replace("n:", ""));
        Expect(string.Join(",", r10), "9,8,2,9,8,6,4,1", "math.random(10)");
        var r58 = new List<string>();
        for (int k = 0; k < 8; ++k)
            r58.Add(Call(L, "math", "random", 5, 8).Replace("n:", ""));
        Expect(string.Join(",", r58), "5,6,5,5,8,6,5,5", "math.random(5, 8)");
        Call(L, "math", "randomseed", 42);
        rnd.Clear();
        for (int k = 0; k < 4; ++k)
        {
            Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "math"u8);
            Hks.hks_getfield(L, -1, "random"u8);
            Hks.hks_remove(L, -2);
            Hks.hksi_lua_pcall(L, 0, 1, 0);
            rnd.Add(BitConverter.SingleToUInt32Bits(Hks.getobj(Hks.hks_index2adr(L, -1)).n).ToString("x8"));
            Hks.hks_settop(L, 0);
        }
        Expect(string.Join(" ", rnd), "3baf015e 3c480190 3f0b9b17 3f6ad1d6", "math.random() after randomseed(42)");
        Check(Call(L, "math", "random", 0).Contains("interval is empty"), "math.random(0)");
        Expect(Call(L, "math", "floor", -2.5), "n:-3", "math.floor");
        Expect(Call(L, "math", "ceil", 2.1), "n:3", "math.ceil");
        Expect(Call(L, "math", "max", 3, 7, 5), "n:7", "math.max");
        Expect(Call(L, "math", "min", 3, 7, 5), "n:3", "math.min");
        Expect(Call(L, "math", "abs", -2), "n:2", "math.abs");
        Expect(Call(L, "math", "sqrt", 2), "n:1.4142135", "math.sqrt");
        Expect(Call(L, "math", "fmod", 7, 3), "n:1", "math.fmod");
        Expect(Call(L, "math", "mod", 7, 3), "n:1", "math.mod");
        Expect(Call(L, "math", "pow", 2, 10), "n:1024", "math.pow");
        Expect(Call(L, "math", "sin", 0), "n:0", "math.sin");
        Expect(Call(L, "math", "cos", 0), "n:1", "math.cos");
        Expect(Call(L, "math", "exp", 1), "n:2.7182817", "math.exp");
        Expect(Call(L, "math", "exp", 0), "n:1", "math.exp(0)");
        Expect(Call(L, "math", "log", 1), "n:0", "math.log");
        Expect(Call(L, "math", "log10", 1000), "n:3", "math.log10");
        Expect(Call(L, "math", "deg", 3.14159274f), "n:180", "math.deg");
        Expect(Call(L, "math", "modf", 3.7), "n:3,n:0.70000005", "math.modf");
        Expect(Call(L, "math", "frexp", 8), "n:0.5,n:4", "math.frexp");
        Expect(Call(L, "math", "ldexp", 0.5, 4), "n:8", "math.ldexp");
        Expect(Call(L, "math", "sqrt", -1), "n:-1.#IND", "math.sqrt(-1) is the x87 indefinite");

        // ---- base ----
        Expect(Call(L, "_G", "tostring", 12.5), "s:12.5", "tostring(12.5)");
        Expect(Call(L, "_G", "tostring", (object?)null), "s:nil", "tostring(nil)");
        Expect(Call(L, "_G", "tostring", true), "s:true", "tostring(true)");
        Expect(Call(L, "_G", "tonumber", "0x10"), "n:16", "tonumber(\"0x10\")");
        Expect(Call(L, "_G", "tonumber", "  12  "), "n:12", "tonumber(\"  12  \")");
        Expect(Call(L, "_G", "tonumber", "z", 36), "n:35", "tonumber(\"z\", 36)");
        Expect(Call(L, "_G", "tonumber", "ff", 16), "n:255", "tonumber(\"ff\", 16)");
        Expect(Call(L, "_G", "tonumber", "8", 8), "nil", "tonumber(\"8\", 8)");
        Expect(Call(L, "_G", "tonumber", "abc"), "nil", "tonumber(\"abc\")");
        Expect(Call(L, "_G", "select", "#", 1, 2, 3), "n:3", "select('#')");
        Expect(Call(L, "_G", "select", 2, "a", "b", "c"), "s:b,s:c", "select(2)");
        Expect(Call(L, "_G", "select", -1, "a", "b"), "s:b", "select(-1)");
        Expect(Call(L, "_G", "unpack", (object)new object[] { 1, 2, 3 }), "n:1,n:2,n:3", "unpack");
        Expect(Call(L, "_G", "type", 1), "s:number", "type(1)");
        Expect(Call(L, "_G", "type", "x"), "s:string", "type(\"x\")");
        Expect(Call(L, "_G", "rawequal", "a", "a"), "true", "rawequal");
        Check(Call(L, "_G", "error", "boom").Contains("boom"), "error(\"boom\")");
        Expect(Call(L, "_G", "pcall", upper, "x"), "true,s:X", "pcall(f, ...)");
        Expect(Call(L, "_G", "assert", true, "m"), "true,s:m", "assert(true, msg)");
        Check(Call(L, "_G", "assert", false, "went wrong").Contains("went wrong"), "assert(false, msg)");
        return Finish("HKS LIBS");
    }

    // =================================================================================================================
    // patterns: string.find / string.match over generated (subject, pattern, init, plain) cases against the retail
    // engine: the reference digest comes from t6mp's own hks::parse_pattern (00558f00) and hks::rg_find (0044d7e0)
    // executed in an x86 emulator over the t6mp image (the same generator, the same line format).
    // =================================================================================================================

    sealed class PatternRng(uint seed)
    {
        uint x_ = seed;

        public uint Next()
        {
            x_ = unchecked(x_ * 1664525 + 1013904223);
            return x_ >> 8;
        }
    }

    static readonly string[] s_patternAtoms =
        ["a", "b", "c", ".", "%a", "%d", "%s", "%w", "[ab]", "[^a]", "[a-c]", "[%d.]", "%.", "%%", "1", " ", "("];
    static readonly string[] s_patternQuants = ["", "", "", "*", "+", "-", "?"];

    static string PatternItem(PatternRng r)
    {
        string a = s_patternAtoms[r.Next() % (uint)(s_patternAtoms.Length - 1)];
        return a + s_patternQuants[r.Next() % (uint)s_patternQuants.Length];
    }

    static string PatternSeq(PatternRng r)
    {
        var sb = new StringBuilder();
        uint n = 1 + r.Next() % 2;
        for (uint i = 0; i < n; ++i)
            sb.Append(PatternItem(r));
        return sb.ToString();
    }

    static string GenPattern(PatternRng r)
    {
        string p = "";
        if (r.Next() % 5 == 0)
            p += "^";
        p += r.Next() % 4 != 0 ? PatternSeq(r) : "";
        uint k = r.Next() % 6;
        bool closed = false;
        if (k == 0)
        {
            p += "(" + PatternSeq(r) + ")";
            closed = true;
        }
        else if (k == 1)
        {
            p += "()";
        }
        else if (k == 2)
        {
            p += "(" + PatternSeq(r) + ")";
            p += PatternSeq(r);
            closed = true;
        }
        else if (k == 3)
        {
            p += "%b()";
        }
        if (closed && r.Next() % 3 == 0)
            p += "%1";
        if (r.Next() % 6 == 0)
            p += PatternSeq(r);
        if (r.Next() % 6 == 0)
            p += "$";
        return p;
    }

    static string GenSubject(PatternRng r)
    {
        const string alpha = "abc1 .%()a";
        var sb = new StringBuilder();
        uint n = r.Next() % 13;
        for (uint i = 0; i < n; ++i)
            sb.Append(alpha[(int)(r.Next() % (uint)alpha.Length)]);
        return sb.ToString();
    }

    static int Patterns()
    {
        failures_ = 0;
        checks_ = 0;
        using var vm = new TestVm();
        uint L = vm.L;
        var r = new PatternRng(0x1234abcd);
        uint crc = 0;
        int matched = 0;
        const int N = 6000;
        for (int i = 0; i < N; ++i)
        {
            string p = GenPattern(r);
            string s = GenSubject(r);
            int init = (int)(1 + r.Next() % 3);
            int plain = r.Next() % 8 == 0 ? 1 : 0;
            int mode = (int)(r.Next() % 2);
            string res;
            if (mode == 0)
            {
                res = Call(L, "string", "find", s, p, init, plain != 0);
            }
            else
            {
                plain = 0;
                res = Call(L, "string", "match", s, p, init);
            }
            if (res.StartsWith("ERR:"))
                res = "ERR";
            if (res != "nil" && res != "ERR")
                matched++;
            string line = $"{mode}|{s}|{p}|{init}|{plain}|{res}\n";
            crc = Hks.LUI_ChecksumAccumulate_desc(Encoding.Latin1.GetBytes(line), crc);
        }
        Console.WriteLine($"{N} generated find/match cases, {matched} with a match");
        Expect(crc.ToString("x8"), "4a14d7bb", "digest of the results (t6mp parse_pattern + rg_find under emulation)");
        return Finish("HKS PATTERNS");
    }

    // =================================================================================================================
    // require
    // =================================================================================================================

    sealed class ZoneRawFiles(Dictionary<string, byte[]> files) : IHksRawFileSource
    {
        public readonly List<(string Name, int Length)> Served = [];

        public byte[]? Find(string lowercasedPath)
        {
            if (!files.TryGetValue(lowercasedPath, out var bytes))
                return null;
            Served.Add((lowercasedPath, bytes.Length));
            return bytes;
        }

        public bool ChecksumEnabled => true;
    }

    static Dictionary<string, byte[]> LoadUiRawFiles(string install)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var database = new XAssetDatabase(install, TestInstall.Language(install));
        database.LoadMpStartupZones();
        database.LoadMpFrontEnd();
        foreach (string zoneName in (string[])["patch_mp", "patch_ui_mp"])
        {
            var zone = database.Zone(zoneName) ?? throw new InvalidOperationException($"{zoneName} is not loaded");
            foreach (var asset in zone.OfType(XAssetType.RawFile))
            {
                string name = zone.String(zone.U32(asset.Header + L.RawFile.name)).ToLowerInvariant();
                int len = zone.I32(asset.Header + L.RawFile.len);
                uint buffer = zone.U32(asset.Header + L.RawFile.buffer);
                files[name] = zone.Bytes(buffer, len).ToArray();      // a later zone's copy replaces an earlier one
            }
        }
        return files;
    }

    static int Require(string install)
    {
        failures_ = 0;
        checks_ = 0;
        var files = LoadUiRawFiles(install);
        Console.WriteLine($"{files.Count} RawFiles in patch_mp + patch_ui_mp");

        // Resolution: package.loaders[2] (hks::vm_loader 00967f30) must find and load each module through
        // package.path "ui_mp/?.lua; ui/?.lua;" (lower-cased, '.' -> '/').
        (string Module, string File)[] modules =
        [
            ("LUI.LUI", "ui/lui/lui.lua"), ("T6.CoDRoot", "ui/t6/codroot.lua"), ("T6.main", "ui_mp/t6/main.lua"),
        ];
        foreach (var (module, file) in modules)
        {
            var source = new ZoneRawFiles(files);
            using var vm = new TestVm(source);
            uint L = vm.L;
            Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "package"u8);
            Hks.hks_getfield(L, -1, "loaders"u8);
            Hks.hks_pushnumber(L, 2);
            Hks.hks_rawget(L, Hks.getobj(Hks.hks_index2adr(L, -2)), Hks.getobj(Hks.hks_index2adr(L, -1)), out var loader);
            Hks.setobj(Hks.hks_index2adr(L, -1), loader);
            Push(L, module);
            int status = Hks.hksi_lua_pcall(L, 1, 1, 0);
            Expect((status, Val(L, -1)), (0, "function"), $"package.loaders[2](\"{module}\")");
            Expect(string.Join(";", source.Served.Select(s => s.Name).Distinct()), file, $"{module} resolves to {file}");
            Hks.hks_settop(L, 0);
        }
        {
            using var vm = new TestVm(new ZoneRawFiles(files));
            string r = Call(vm.L, "_G", "require", "No.Such.Module");
            Check(r.Contains("unable to load module \"no.such.module\":") &&
                  r.Contains("cannot read") == false, $"require of a missing module: {r}");
        }

        // The lui_checksum_enabled CRC of the LUI.LUI + T6.CoDRoot load set (reference self-test --checksum: 22 files,
        // first ui/lui/lui.lua 4413 bytes CRC 4b796a25, ends at aab960f7; LUI.LUI alone 21 files, 8637cb86).
        {
            var source = new ZoneRawFiles(files);
            using var vm = new TestVm(source);
            uint L = vm.L;
            Hks.LUI_ResetLuaChecksum_desc();
            string r1 = Call(L, "_G", "require", "LUI.LUI");
            uint afterLui = Hks.LUI_GetLuaChecksum_desc();
            int luiFiles = source.Served.Count;
            string r2 = Call(L, "_G", "require", "T6.CoDRoot");
            uint afterRoot = Hks.LUI_GetLuaChecksum_desc();
            Console.WriteLine($"require LUI.LUI -> {r1.Replace("\n", "\\n")}");
            Console.WriteLine($"require T6.CoDRoot -> {r2.Replace("\n", "\\n")}");
            Console.WriteLine($"load set: {string.Join(" ", source.Served.Select(s => $"{s.Name}({s.Length})"))}");
            if (source.Served.Count > 0)
                Expect((source.Served[0].Name, source.Served[0].Length), ("ui/lui/lui.lua", 4413), "first file of the load set");
            Expect((luiFiles, afterLui.ToString("x8")), (21, "8637cb86"), "LUI.LUI load set (files, checksum)");
            Expect((source.Served.Count, afterRoot.ToString("x8")), (22, "aab960f7"), "LUI.LUI + T6.CoDRoot load set (files, checksum)");
        }
        return Finish("HKS REQUIRE");
    }
}
