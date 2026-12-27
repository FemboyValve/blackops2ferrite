using System.Text;
using T6.Content;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;

// lui-bindings <install> [--verbose]: the LUI_CoD Engine binding bodies of tiers T0 + T1 (+ LockInput, SetUIActive,
// PlayMenuMusic) and the UIExpression bodies (T0, T1, MP), called through the VM exactly as Lua calls them (a C closure
// at the body's t6mp address, lua_pcall) against a retail t6mp client's front-end zone set, checked against the
// reference behaviour (Game/Client/Executable/modules/lui_cod_pc/lui_cod_functions_t0.cpp / _t1.cpp,
// lui_cod_uiexpr_t0.cpp / _mp.cpp and their seams). Every failed check prints FAIL and makes the exit code 1.
internal static class LuiBindingsCommand
{
    static int failures_;
    static bool verbose_;

    const uint TestLuiMainAllocAddress = 0xf0000201;   // host-only (no t6mp function): the LUI_Main hand-out

    static uint TestLuiMainAlloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        if (ptr != 0 || nsize != HksMemory.LuiMainSize)
            throw new InvalidOperationException("the test LUI_Main allocator only hands out the 6 MB block");
        mem.Map(HksMemory.LuiMainBase, HksMemory.LuiMainSize, "LUI_Main");
        return HksMemory.LuiMainBase;
    }

    /// <summary>The ILuiEngine services the bindings reach (Sys_Milliseconds for UI_FilterStringForButtonAnimation).</summary>
    sealed class TestLuiEngine : ILuiEngine
    {
        public int Milliseconds;
        public int Sys_Milliseconds() => Milliseconds;
        public void Sys_Sleep(int milliseconds) { }
        public bool Dvar_GetBool(ReadOnlySpan<byte> name) => false;
        public int Dvar_GetInt(ReadOnlySpan<byte> name) => 0;
        public bool G_ExitAfterConnectPaths() => false;
        public int Com_ControllerIndexes_GetPrimary() => LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        public int Com_ControllerIndex_GetLocalClientNum(int controllerIndex) => LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        public void dwRecordEventFormat(int controllerIndex, int eventType, string text) { }
    }

    /// <summary>The zone reads Engine.SetMouseCursor makes through Lui.Assets, over the test's database.</summary>
    sealed class TestLuiAssets(T6UiAssets ui) : ILuiAssets
    {
        XMemory Z => ui.Database.Memory;
        public uint DefaultMaterial => ui.Database.FindXAssetHeader(XAssetType.Material, "$default");
        public uint FindMaterial(ReadOnlySpan<byte> name) => ui.Database.FindXAssetHeader(XAssetType.Material, Encoding.Latin1.GetString(name));
        public uint FindFont(ReadOnlySpan<byte> name) => ui.Database.FindXAssetHeader(XAssetType.Font, Encoding.Latin1.GetString(name));
        public byte ZoneU8(uint address) => Z.U8(address);
        public sbyte ZoneI8(uint address) => (sbyte)Z.U8(address);
        public ushort ZoneU16(uint address) => Z.U16(address);
        public int ZoneI32(uint address) => Z.I32(address);
        public uint ZoneU32(uint address) => Z.U32(address);
        public float ZoneF32(uint address) => Z.F32(address);
        public ReadOnlySpan<byte> ZoneCString(uint address)
        {
            var tail = Z.Tail(address);
            int n = tail.IndexOf((byte)0);
            return tail[..n];
        }
    }

    /// <summary>A key-binding state with two keys on "+attack" (keys 0x80 / 0x81) and one on "+activate" (0x82).</summary>
    sealed class TestKeyBindings : ILuiCodKeyBindings
    {
        public int GetBindingForCmd(ReadOnlySpan<byte> command) =>
            command.SequenceEqual("+attack"u8) ? 1 : command.SequenceEqual("+activate"u8) ? 2 : 0;

        public int GetCommandAssignment(int localClientNum, int binding, Span<int> twoKeys, int bindIndex, bool gamePadOnly)
        {
            if (gamePadOnly || bindIndex != 0)
                return 0;
            if (binding == 1)
            {
                twoKeys[0] = 0x80;
                twoKeys[1] = 0x81;
                return 2;
            }
            if (binding == 2)
            {
                twoKeys[0] = 0x82;
                return 1;
            }
            return 0;
        }

        public byte[] KeynumToString(int keynum) => keynum switch
        {
            0x80 => "MOUSE1"u8.ToArray(),
            0x81 => "KEY_SPACE"u8.ToArray(),
            _ => "F"u8.ToArray(),
        };
    }

    static uint L_;

    public static int Run(string[] args)
    {
        var positional = new List<string>();
        foreach (string a in args)
        {
            if (a == "--verbose")
                verbose_ = true;
            else
                positional.Add(a);
        }
        if (positional.Count != 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests lui-bindings <install> [--verbose]");
            return 2;
        }
        string install = positional[0];
        string language = TestInstall.Language(install);
        failures_ = 0;

        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        database.LoadMpFrontEnd();
        Console.WriteLine($"front end loaded: {string.Join(", ", database.Zones.Select(z => z.Name))}");

        // The VM as LUI_Init (t6mp 005501e0) creates LUI's (the hkscore test's settings), the LUI / LUI_CoD globals
        // mapped at their t6mp addresses, LUI::luaVM = L.
        var memory = new HksMemory();
        var vm = new HksVm(memory);
        using var vmScope = vm.Enter();
        HksHeap.RegisterNatives();
        HksNatives.RegisterAlloc(TestLuiMainAllocAddress, TestLuiMainAlloc, "test LUI_Main");
        var settings = new HksStateSettings
        {
            gcPause = 100, gcStepMul = 1000, registrySizeHash = 0x2700, registrySizeArray = 0x20, globalsSizeHash = 0x200,
            stringTableSize = 0x8000, gcEmergencySize = 0x8000, outOfMemory = 0x0049e650,
        };
        uint mark = CStackMark();
        uint fh = CStackAlloc(HL.HksFixedHeapSettings.Size);
        HksHeap.HksFixedHeapSettings_ctor(memory, fh);
        memory.W32(fh + HL.HksFixedHeapSettings.size, HksMemory.LuiMainSize);
        memory.W32(fh + HL.HksFixedHeapSettings.alloc, TestLuiMainAllocAddress);
        memory.W32(fh + HL.HksFixedHeapSettings.allocUd, 0u);
        uint heap = HksHeap.hks_fixedheapcreate(memory, fh);
        CStackRelease(mark);
        settings.allocUd = heap;
        settings.alloc = HksHeap.hks_fixedheapallocator_Address;
        uint L = hksi_lua_newstate(settings);
        L_ = L;
        hks_lua_gc(L, 0, 0);
        hks_luaL_openlibs(L);
        Lui.LUI_MapGlobals(memory);
        LuiCod.LUI_CoD_MapGlobals(memory);
        Lui.LUI_luaVM = L;
        LuiCod.LUI_CoD_isFrontend_desc = true;
        var luiEngine = new TestLuiEngine { Milliseconds = 0 };
        Lui.Engine = luiEngine;
        Lui.Assets = new TestLuiAssets(ui);

        var dvars = new Dvars();
        using var dvarScope = dvars.Enter();
        dvars.RegisterLuiDvars(0);
        // The command system's boot dvars (Com_Init: 0088bf97 sv_running BOOL 0 flags 0x40, 0088c657
        // missingCommandWillError BOOL 0 flags 0x20000), read by ExecNow's unknown-command path.
        dvars.Dvar_RegisterBool("sv_running"u8, false, 0x40, "");
        dvars.Dvar_RegisterBool("missingCommandWillError"u8, false, 0x20000, "");
        var engine = new LuiCodEngine
        {
            Assets = ui,
            Dvars = dvars,
            Print = verbose_ ? t => Console.Write("  [print] " + t) : null,
        };
        using var engineScope = engine.Enter();
        var commands = new List<string>();
        var sounds = new List<string>();
        string? music = null;
        int cursorPosts = 0;
        engine.CbufExecuteBuffer = (lcn, ctl, text) => commands.Add($"{lcn}/{ctl}:{(text is null ? "(null)" : Encoding.Latin1.GetString(text))}");
        engine.UIPlaySound = (lcn, alias) => sounds.Add(alias is null ? "(null)" : Encoding.Latin1.GetString(alias));
        engine.SndSetFrontendMusic = name => music = Encoding.Latin1.GetString(name);
        engine.PostSetCursor = () => ++cursorPosts;
        engine.KeyBindings = new LuiCodNoKeyBindings();
        LuiCod.LUI_CoD_RegisterNatives();
        // The gamer profile the bindings read: GamerProfile_InitAllProfiles (006f1000), controller 0's flags as
        // Com_ResetControllerFlags (00420e10) stores them, and the common defaults (00495d20; the safe area 1.0 x 1.0).
        // (Com_ResetControllerFlags itself also runs the exe reset, whose SetupInitialClasses execs
        // mp/reset_classes_offline.cfg: that path is T6ContentTests unlockables'.)
        engine.GamerProfile.GamerProfile_InitAllProfiles();
        engine.GamerProfile.isInitialized = true;
        engine.GamerProfile.GamerProfile_ResetCommonVarsToDefault(0);

        Localize(ui);
        StringTables(ui);
        UIExpressions(ui, engine, dvars);
        GamerProfile(engine, install);
        EngineT1(ui, engine, luiEngine, commands, sounds, () => music, () => cursorPosts);
        LobbyLists(engine, memory);
        Dvar(dvars);

        Console.WriteLine(failures_ == 0 ? "lui-bindings: all checks passed" : $"lui-bindings: {failures_} check(s) FAILED");
        return failures_ == 0 ? 0 : 1;
    }

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"  FAIL {what}");
        }
        else if (verbose_)
        {
            Console.WriteLine($"  ok   {what}");
        }
    }

    // =============================================================================================================
    // Calling a C function as Lua does
    // =============================================================================================================

    /// <summary>A Lua value the test passes or reads: null (nil), bool, float, string (Latin-1 bytes), or a table
    /// read back as its array part (List).</summary>
    static void Push(object? v)
    {
        uint L = L_;
        switch (v)
        {
            case null: L_push(L, HksObject.Nil); break;
            case bool b: L_push(L, HksObject.Bool(b)); break;
            case int i: L_push(L, HksObject.Number(i)); break;
            case float f: L_push(L, HksObject.Number(f)); break;
            case string s: hks_pushlstring(L, Encoding.Latin1.GetBytes(s)); break;
            case byte[] bytes: hks_pushlstring(L, bytes); break;
            case HksObject o: L_push(L, o); break;
            default: throw new ArgumentException($"cannot push {v.GetType()}");
        }
    }

    static object? Read(uint o)
    {
        HksObject v = getobj(o);
        switch (v.t & 0xf)
        {
            case HKS_TNIL: return null;
            case HKS_TBOOLEAN: return v.v != 0;
            case HKS_TNUMBER: return v.n;
            case HKS_TSTRING: return Encoding.Latin1.GetString(hks_strbytes(v.v));
            case HKS_TTABLE:
            {
                var list = new List<object?>();
                for (int i = 1; ; ++i)
                {
                    HksObject e = hksH_getnum(v.v, i);
                    if ((e.t & 0xf) == HKS_TNIL)
                        break;
                    list.Add(e.t == HKS_TNUMBER ? e.n : e.ToString());
                }
                return list;
            }
            default: return v;
        }
    }

    /// <summary>Calls the C function at <paramref name="address"/> (a closure with the given upvalues) with the
    /// arguments; the results, or throws with the Lua error message.</summary>
    static List<object?> CallC(uint address, object?[] upvalues, params object?[] args)
    {
        uint L = L_;
        uint top0 = L_top(L);
        // A loud trap (HksTrapException) unwinds through the VM as a .NET exception, not a Lua error: the call frame
        // state is restored here so the next check starts from a clean state.
        var m = M;
        uint ci = m.U32(L + HL.lua_State.ci), @base = m.U32(L + HL.lua_State.@base), nCcalls = m.U32(L + HL.lua_State.nCcalls);
        uint savedpc = m.U32(L + HL.lua_State.savedpc);
        foreach (var u in upvalues)
            Push(u);
        hks_pushcclosure(L, address, upvalues.Length, Encoding.Latin1.GetBytes("test"), 0);
        foreach (var a in args)
            Push(a);
        int status;
        try
        {
            status = hksi_lua_pcall(L, args.Length, -1, 0);
        }
        catch (HksTrapException)
        {
            m.W32(L + HL.lua_State.ci, ci);
            m.W32(L + HL.lua_State.@base, @base);
            m.W32(L + HL.lua_State.nCcalls, nCcalls);
            m.W32(L + HL.lua_State.savedpc, savedpc);
            L_settop(L, top0);
            throw;
        }
        var results = new List<object?>();
        for (uint o = top0; o < L_top(L); o += 8)
            results.Add(Read(o));
        L_settop(L, top0);
        if (status != 0)
            throw new InvalidOperationException($"lua error {status}: {results.FirstOrDefault()}");
        return results;
    }

    static List<object?> Engine(uint address, params object?[] args) => CallC(address, [], args);

    /// <summary>UIExpression.&lt;name&gt;(controller, args...): the dispatcher 00981b00 with the rpnFunctions index.</summary>
    static object? Expr(string name, params object?[] args)
    {
        int index = Array.FindIndex(LuiCod.g_expFunctionNames, n => Encoding.Latin1.GetString(n) == name);
        if (index < 0)
            throw new ArgumentException($"no UIExpression {name}");
        var r = CallC(LuiCod.LUI_CoD_LuaCall_UIExpression_Address, [index + 0x18], args);
        return r.Count == 0 ? "(no result)" : r[0];
    }

    static string Show(object? v) => v switch
    {
        null => "nil",
        string s => "\"" + s.Replace("\x15", "\\x15").Replace("\x14", "\\x14") + "\"",
        List<object?> l => "{" + string.Join(", ", l.Select(Show)) + "}",
        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "?",
    };

    static bool Eq(List<object?> r, params object?[] expected) =>
        r.Count == expected.Length && r.Zip(expected).All(p => Equals(p.First, p.Second) ||
            (p.First is List<object?> a && p.Second is List<object?> b && a.SequenceEqual(b)));

    static void Expect(string what, List<object?> r, params object?[] expected) =>
        Check(Eq(r, expected), $"{what} -> {string.Join(", ", r.Select(Show))} (expected {string.Join(", ", expected.Select(Show))})");

    // =============================================================================================================
    // Engine.Localize (t6mp 0097f560)
    // =============================================================================================================

    static void Localize(T6UiAssets ui)
    {
        const uint Localize = 0x0097f560;
        Console.WriteLine("Engine.Localize");
        string platformSelect = ui.StringEdGetStringText("PLATFORM_SELECT") ?? throw new InvalidOperationException("PLATFORM_SELECT is not localized");
        Console.WriteLine($"  PLATFORM_SELECT = \"{platformSelect}\"");
        Expect("Localize(\"PLATFORM_SELECT\")", Engine(Localize, "PLATFORM_SELECT"), "\x15" + platformSelect + "\x14");
        Expect("Localize(\"@PLATFORM_SELECT\")", Engine(Localize, "@PLATFORM_SELECT"), "\x15" + platformSelect + "\x14");
        Expect("Localize()", Engine(Localize), "(NULL)");
        Expect("Localize(\"\\x15done\")", Engine(Localize, "\u0015done"), "\u0015done");
        Expect("Localize(\"NOT_A_LOCALIZED_REFERENCE\")", Engine(Localize, "NOT_A_LOCALIZED_REFERENCE"), "\x15NOT_A_LOCALIZED_REFERENCE\x14");
        Expect("Localize(\"^3x\") (a '^' reference is its own text)", Engine(Localize, "^3x"), "\x15^3x\x14");
        Expect("Localize(12)", Engine(Localize, 12), "\x15" + "12\x14");

        // &&1 conversions: the first live LocalizeEntry with "&&1" and no other conversion marker.
        var (name, value) = ui.LocalizeEntries.First(e =>
        {
            string t = Encoding.Latin1.GetString(e.Value);
            return t.Contains("&&1") && !t.Contains("&&2") && t.IndexOf("&&1", StringComparison.Ordinal) == t.LastIndexOf("&&1", StringComparison.Ordinal);
        });
        string text = Encoding.Latin1.GetString(value);
        Expect($"Localize(\"{name}\", 7)", Engine(Localize, name, 7), "\x15" + text.Replace("&&1", "7") + "\x14");
        Expect($"Localize(\"{name}\", \"PLATFORM_SELECT\") (a reference argument is localized)", Engine(Localize, name, "PLATFORM_SELECT"),
               "\x15" + text.Replace("&&1", platformSelect) + "\x14");
        Expect($"Localize(\"{name}\", \"\\x15raw\") (a localized argument loses its 0x15)", Engine(Localize, name, "\x15raw"),
               "\x15" + text.Replace("&&1", "raw") + "\x14");
        Expect($"Localize(\"{name}\") (no argument: the text as is)", Engine(Localize, name), "\x15" + text + "\x14");
        Expect($"Localize(\"{name}\", 1, 2) (argCount 2 > the one marker: fine)", Engine(Localize, name, 1, 2), "\x15" + text.Replace("&&1", "1") + "\x14");
        bool trapped = false;
        try
        {
            Engine(Localize, name, null);
        }
        catch (HksTrapException)
        {
            trapped = true;
        }
        Check(trapped, "Localize(ref, nil) dereferences NULL as retail (trap)");
    }

    // =============================================================================================================
    // Engine.GetTableRowCount (00972420) / Engine.TableFindRows (009724a0)
    // =============================================================================================================

    static void StringTables(T6UiAssets ui)
    {
        Console.WriteLine("Engine.GetTableRowCount / Engine.TableFindRows");
        var maps = ui.GetStringTable("mp/mapstable.csv");
        Console.WriteLine($"  mp/mapstable.csv: {maps.ColumnCount} columns x {maps.RowCount} rows");
        Expect("GetTableRowCount(\"mp/mapstable.csv\")", Engine(0x00972420, "mp/mapstable.csv"), (float)maps.RowCount);
        int raidRow = maps.LookupRowNumForValue(0, "mp_raid");
        Check(raidRow >= 0, "mp_raid is a row of mp/mapstable.csv");
        Expect("TableFindRows(\"mp/mapstable.csv\", 0, \"mp_raid\")", Engine(0x009724a0, "mp/mapstable.csv", 0, "mp_raid"),
               new List<object?> { (float)raidRow });
        Expect("TableFindRows(\"mp/mapstable.csv\", 0, \"no_such_map\")", Engine(0x009724a0, "mp/mapstable.csv", 0, "no_such_map"), (object?)null);
        Expect("TableFindRows(..., 99, \"mp_raid\") (column out of range)", Engine(0x009724a0, "mp/mapstable.csv", 99, "mp_raid"), (object?)null);
        // Two keys: rows whose column 0 is mp_raid and column 1 equals its own cell (read from the table).
        string raidCol1 = maps.GetColumnValueForRowText(raidRow, 1);
        Expect($"TableFindRows(..., 0, \"mp_raid\", 1, \"{raidCol1}\")", Engine(0x009724a0, "mp/mapstable.csv", 0, "mp_raid", 1, raidCol1),
               new List<object?> { (float)raidRow });
        Expect("TableFindRows(..., 0, \"mp_raid\", 1, \"x\") (second key mismatch)", Engine(0x009724a0, "mp/mapstable.csv", 0, "mp_raid", 1, "x"), (object?)null);
        // A second key is only read with exactly five arguments.
        Expect("TableFindRows(..., 0, \"mp_raid\", 1) (four arguments: one key)", Engine(0x009724a0, "mp/mapstable.csv", 0, "mp_raid", 1),
               new List<object?> { (float)raidRow });
        // Many rows: every row whose column 0 is empty in some table would be > 0x20; use the gametypes table's
        // column with repeated values when present, else only check the cap on a synthetic count.
        var gametypes = ui.GetStringTable("mp/gametypesTable.csv");
        Console.WriteLine($"  mp/gametypesTable.csv: {gametypes.ColumnCount} columns x {gametypes.RowCount} rows");
        Expect("GetTableRowCount(\"mp/gametypesTable.csv\")", Engine(0x00972420, "mp/gametypesTable.csv"), (float)gametypes.RowCount);
    }

    // =============================================================================================================
    // UIExpression (00981b00 -> rpnFunctions)
    // =============================================================================================================

    static void UIExpressions(T6UiAssets ui, LuiCodEngine engine, Dvars dvars)
    {
        Console.WriteLine("UIExpression (T0 / T1 / MP bodies)");
        var maps = ui.GetStringTable("mp/mapstable.csv");
        int raidRow = maps.LookupRowNumForValue(0, "mp_raid");
        string raidName = maps.GetColumnValueForRowText(raidRow, 3);
        Console.WriteLine($"  mp/mapstable.csv mp_raid column 3 = \"{raidName}\"");
        Check(Equals(Expr("TableLookup", 0, "mp/mapstable.csv", 0, "mp_raid", 3), raidName), $"TableLookup(0, mapstable, 0, \"mp_raid\", 3) = \"{raidName}\"");
        Check(Equals(Expr("TableLookup", 0, "mp/mapstable.csv", 0, "no_such_map", 3), ""), "TableLookup of a missing key = \"\"");
        Check(Equals(Expr("TableLookup", 0, "mp/mapstable.csv", 0, "mp_raid"), ""), "TableLookup with 3 operands = \"\" (Expression_Error)");
        string raidCol1 = maps.GetColumnValueForRowText(raidRow, 1);
        Check(Equals(Expr("TableLookup", 0, "mp/mapstable.csv", 0, "mp_raid", 1, raidCol1, 3), raidName), "TableLookup, two keys");
        Check(Equals(Expr("TableLookup", 0, "mp/mapstable.csv", 0, "mp_raid", 1, raidCol1, 0, "mp_raid", 3), raidName), "TableLookup, three keys");
        Check(Equals(Expr("TableLookupGetColumnValueForRow", 0, "mp/mapstable.csv", raidRow, 3), raidName), "TableLookupGetColumnValueForRow(row, 3)");
        Check(Equals(Expr("TableLookupGetColumnValueForRow", 0, "mp/mapstable.csv", 9999, 3), ""), "TableLookupGetColumnValueForRow out of range = \"\"");
        Check(Equals(Expr("TableLookupGetColumnValueForRow", 0, "mp/mapstable.csv", (float)raidRow + 0.75f, 3.9f), raidName),
              "TableLookupGetColumnValueForRow with float operands (CVTTSS2SI truncation)");
        Check(Equals(Expr("GetCurrentPlatform", 0), "pc"), "GetCurrentPlatform = \"pc\"");
        Check(Equals(Expr("GetCurrentExe", 0), "multiplayer"), "GetCurrentExe = \"multiplayer\"");
        Check(Equals(Expr("SessionMode_IsZombiesGame", 0), 0.0f), "SessionMode_IsZombiesGame = 0");
        Check(Equals(Expr("AreStatsFetched", 0), 0.0f), "AreStatsFetched = 0 (offline)");
        Check(Equals(Expr("IsSignedIn", 0), 1.0f), "IsSignedIn = 1 (signInState 1 after Com_Init's local sign-in)");
        Check(Equals(Expr("AnySignedInToLive", 0), 0.0f), "AnySignedInToLive = 0 (offline)");
        Check(Equals(Expr("GetMaxControllerCount", 0), 1.0f), "GetMaxControllerCount = 1");
        Check(Equals(Expr("IsSignedInToLive", 0), 0.0f), "IsSignedInToLive = 0 (offline)");
        Check(Equals(Expr("GetPrimaryController", 0), 0.0f), "GetPrimaryController = 0");
        Check(Equals(Expr("GetUsedControllerCount", 0), 0.0f), "GetUsedControllerCount = 0 (clientGameStates[0].flags bit 0 clear)");
        Check(Equals(Expr("SessionMode_IsOnlineGame", 0), 0.0f) && Equals(Expr("SessionMode_IsSystemlinkGame", 0), 0.0f),
              "SessionMode_IsOnlineGame / IsSystemlinkGame = 0");
        Check(Equals(Expr("InLobby", 0), 0.0f) && Equals(Expr("InPrivateParty", 0), 0.0f) && Equals(Expr("PrivatePartyHostInLobby", 0), 0.0f),
              "InLobby / InPrivateParty / PrivatePartyHostInLobby = 0 (no party)");
        Check(Equals(Expr("AloneInLobby", 0), 1.0f) && Equals(Expr("AloneInParty", 0), 1.0f), "AloneInLobby / AloneInParty = 1");
        Check(Equals(Expr("GetUserTier", 0), 0.0f) && Equals(Expr("GetIsSuperUser", 0), 0.0f), "GetUserTier / GetIsSuperUser = 0");
        Check(Equals(Expr("IsContentRatingAllowed", 0), 1.0f), "IsContentRatingAllowed = 1");
        Check(Equals(Expr("IsGuest", 0), 0.0f), "IsGuest = 0");

        // Dvar expressions over the registered front-end dvars (developer INT 0, ui_mapname STRING "").
        Check(Equals(Expr("DvarInt", 0, "developer"), 0.0f), "DvarInt(\"developer\") = 0");
        Check(Equals(Expr("DvarInt", 0, "no_such_dvar"), 0.0f), "DvarInt of an unregistered dvar = 0");
        dvars.Dvar_SetFromStringByName("ui_mapname"u8, "mp_raid"u8);
        Check(Equals(Expr("DvarString", 0, "ui_mapname"), "mp_raid"), "DvarString(\"ui_mapname\") = \"mp_raid\" (CopyTempString)");
        Check(Equals(Expr("DvarBool", 0, "lui_error_report"), 1.0f), "DvarBool(\"lui_error_report\") = 1");
        Check(Equals(Expr("DvarInt", 0, "lui_timescale"), 1.0f), "DvarInt(\"lui_timescale\") = 1 (_ftol2 of 1.0)");
        Check(Equals(Expr("DvarString", 0, 1.5f), ""), "DvarString(1.5) = \"\" (\"Must use a string as the name of a dvar, not a Float\")");

        // IsItemPurchased (t6mp 008bfef0) was a loud trap until BG_UnlockablesIsItemPurchased (0042f1c0) was transcribed (LuiCodUiExpr.Cac.cs):
        // it now evaluates to a number instead of trapping.
        bool trapped = false;
        object? purchased = null;
        try
        {
            purchased = Expr("IsItemPurchased", 0, 1);
        }
        catch (InvalidOperationException e) when (e.Message.Contains("not transcribed", StringComparison.Ordinal) || e.InnerException is HksTrapException)
        {
            trapped = true;
        }
        catch (HksTrapException)
        {
            trapped = true;
        }
        Check(!trapped && purchased is float, "UIExpression.IsItemPurchased evaluates (transcribed in LuiCodUiExpr.Cac.cs), got " + (trapped ? "a trap" : purchased?.ToString() ?? "null"));

        // Direct operand-stack checks of the com_expressions_eval helpers.
        var stack = new LUI_CoD_OperandStack { numOperandLists = 0 };
        LuiCodSeam.GetOperand(stack, out var op, out _, false);
        Check(op.dataType == LuiCodExpDataType.VAL_INT && op.intVal == 0 && stack.numOperandLists == 1,
              "GetOperand on an empty stack: {VAL_INT, 0}, the stack reset to one list");
        var neg = new LUI_CoD_Operand();
        neg.SetInt(LuiCodExpDataType.VAL_INT, -1234);
        Check(LuiCodSeam.GetSourceString(neg).Text == "-1234", "GetSourceString(VAL_INT -1234) = \"-1234\"");
        var fl = new LUI_CoD_Operand();
        fl.SetFloat(0.5f);
        Check(LuiCodSeam.GetSourceString(fl).Text == "0.500000", "GetSourceString(VAL_FLOAT 0.5) = \"0.500000\" (%f)");
    }

    // =============================================================================================================
    // Gamer profile (LuiCodGamerProfile: Engine.SetProfileVar / GetProfileVarInt / CommitProfileChanges,
    // UIExpression.Profile*)
    // =============================================================================================================

    static void GamerProfile(LuiCodEngine engine, string install)
    {
        Console.WriteLine("Gamer profile");
        var profile = engine.GamerProfile;
        Check(profile.exeProfileDef != 0 && profile.commonProfileDef != 0, "InitAllProfiles: ddl_mp/profile_mp.ddl and ddl/profile_common.ddl loaded");
        Check(profile.GamerProfile_GetSettingByName(LuiCStr.Copy("SAFEAREATWEAKABLE_HORIZONTAL"u8)) == 0x24, "GetSettingByName is case-insensitive (Com_HashString + I_stricmp)");
        Check(profile.GamerProfile_GetSettingByName(LuiCStr.Copy("no_such_setting"u8)) == -1, "GetSettingByName(unknown) = -1");
        Expect("GetProfileVarInt(0, \"party_privacyStatus\") (common default 3)", Engine(0x00971100, 0, "party_privacyStatus"), 3.0f);
        Expect("GetProfileVarInt(0, \"no_such_setting\")", Engine(0x00971100, 0, "no_such_setting"), 0.0f);
        Check(Equals(Expr("ProfileInt", 0, "party_privacyStatus"), 3.0f), "ProfileInt(\"party_privacyStatus\") = 3");
        Check(Equals(Expr("ProfileBool", 0, "gpad_rumble"), 1.0f), "ProfileBool(\"gpad_rumble\") = 1 (ProfileInt's body)");
        Check(Equals(Expr("ProfileFloat", 0, "r_gamma"), 0.9f), "ProfileFloat(\"r_gamma\") = 0.9");
        Check(Equals(Expr("ProfileString", 0, "inviteXuidDecimal"), "0"), "ProfileString(\"inviteXuidDecimal\") = \"0\"");
        Check(Equals(Expr("ProfileValueAsString", 0, "mouseSensitivity"), "5.000000"), "ProfileValueAsString(\"mouseSensitivity\") = \"5.000000\" (%f)");
        Check(Equals(Expr("ProfileValueAsString", 0, "party_privacyStatus"), "3"), "ProfileValueAsString(\"party_privacyStatus\") = \"3\" (%i)");
        Check(Equals(Expr("ProfileValueAsString", 0, "ui_menuCamoUnlocks"), "0"), "ProfileValueAsString(\"ui_menuCamoUnlocks\") = \"0\" (a string member)");
        Check(Equals(Expr("ProfileValueAsString", 0, "no_such_setting"), ""), "ProfileValueAsString(unknown) = \"\"");
        bool wasDirty = (profile.commonSettings[8] & 1) != 0;
        Engine(0x00971060, 0, "mouseSensitivity", "7.5");
        Check(Equals(Expr("ProfileValueAsString", 0, "mouseSensitivity"), "7.500000"), "SetProfileVar(0, \"mouseSensitivity\", \"7.5\") reads back 7.500000");
        Check(wasDirty && (profile.commonSettings[8] & 1) != 0, "the common buffer's header carries the modified bit");
        Engine(0x00971060, 0, "cg_blood", "0");
        Check(!profile.showBlood, "SetProfileVar(cg_blood, 0) runs the int callback (showBlood = 0)");
        Engine(0x00971060, 0, "cg_blood", "1");
        Check(profile.showBlood, "SetProfileVar(cg_blood, 1): showBlood = 1");
        Engine(0x00971060, 0, "mouseSensitivity", "5");

        // The profile commands (GamerProfile_InitOnce's: setprofile 00409020, setprofilelocclass 006e9e60).
        engine.Cmd.Cbuf_ExecuteBuffer(0, 0, "setprofile com_first_time 0\n"u8);
        Check(Equals(Expr("ProfileInt", 0, "com_first_time"), 0.0f), "setprofile com_first_time 0 -> ProfileInt(\"com_first_time\") = 0");
        engine.Cmd.Cbuf_ExecuteBuffer(0, 0, "setprofile com_first_time 1\n"u8);
        Check(Equals(Expr("ProfileInt", 0, "com_first_time"), 1.0f), "setprofile com_first_time 1 -> 1");
        engine.Cmd.Cbuf_ExecuteBuffer(0, 0, "setprofilelocclass 2 CLASS_SLOT3\n"u8);
        var classState = new LuiCodDdlState();
        bool found = LuiCodDdl.DDL_MoveTo(profile.exeProfileRootState, ref classState, "cacLoadouts"u8.ToArray(), "customClassName"u8.ToArray(), "2"u8.ToArray());
        string className = found ? LuiCodDdl.DDL_GetString(ref classState, profile.exeSettings).Text : "(not found)";
        Check(found && className == LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("CLASS_SLOT3"u8)).Text,
              $"setprofilelocclass 2 CLASS_SLOT3 -> cacLoadouts.customClassName[2] = \"{className}\"");

        // CommitProfileChanges: controller 0 is not logged in (no local sign-in ran), so GamerProfile_SaveChanges
        // returns before the write.
        Engine(0x00971170, 0);
        Check((profile.commonSettings[8] & 1) != 0, "CommitProfileChanges without a signed-in profile saves nothing");

        // DDL_ValidateBuffer (005a24a0) through HardwareProfile_Load (008d8240 -> 008d81c0): a players/hardware_mp.chp
        // of the current version validates; one whose header lost its code version is reset to the defaults.
        var hardware = engine.HardwareProfile;
        var players = new LuiCodMemoryPlayersFiles();
        engine.PlayersFiles = players;
        hardware.HardwareProfile_Init();
        players.Write("hardware_mp.chp", hardware.buffer.AsSpan(0, 0x1000).ToArray());
        Check(hardware.HardwareProfile_Load(), "DDL_ValidateBuffer: a hardware_mp.chp of the current DDL version validates");
        byte[] broken = hardware.buffer.AsSpan(0, 0x1000).ToArray();
        broken[0xb] = 0;
        players.Write("hardware_mp.chp", broken);
        Check(!hardware.HardwareProfile_Load() && hardware.buffer[0xb] == 2, "DDL_ValidateBuffer: a header without code version 2 fails and the buffer is reset");
        engine.PlayersFiles = new LuiCodMemoryPlayersFiles();

        // GamerProfile_SaveChanges with a signed-in profile (isLoggedIn, as the local sign-in 004cd1e0 sets it): both
        // initialised flags set, GamerProfile_WriteSettings writes players/user_mp.cgp and user_common.cgp (3DES of the
        // buffers), the modified bits are cleared.
        engine.PlayersFiles = players = new LuiCodMemoryPlayersFiles();
        profile.isLoggedIn = true;
        Engine(0x00971170, 0);
        Check(players.Files.ContainsKey("user_mp.cgp") && players.Files.ContainsKey("user_common.cgp"), "CommitProfileChanges (signed in) writes user_mp.cgp and user_common.cgp");
        Check((profile.exeSettings[8] & 1) == 0 && (profile.commonSettings[8] & 1) == 0, "SaveChanges clears both modified bits");
        Check(Equals(Expr("ProfileInt", 0, "commonInitialized"), 1.0f) && Equals(Expr("ProfileInt", 0, "exeInitialized"), 1.0f),
              "SaveChanges sets commonInitialized and exeInitialized");
        var (key, iv) = LuiCodGamerProfile.ProfileCipher;
        if (players.Files.TryGetValue("user_common.cgp", out byte[]? written))
        {
            byte[] plain = new byte[1000];
            LuiCodGamerProfile.bdCryptoUtils_decrypt(key, iv, written, plain, 1000);
            plain[8] &= 0xfe;
            Check(plain.AsSpan().SequenceEqual(profile.commonSettings), "user_common.cgp decrypts to the common buffer");
        }
        profile.isLoggedIn = false;
        engine.PlayersFiles = new LuiCodMemoryPlayersFiles();

        // The install's own player files (when present): the profiles decrypt and validate against this build's DDLs
        // (DDL_ValidateBuffer 005a24a0), as the hardware profile file does.
        string playersDir = Path.Combine(install, "players");
        foreach (var (file, def, ddlName) in new[]
                 {
                     ("user_mp.cgp", profile.exeProfileDef, "ddl_mp/profile_mp.ddl"),
                     ("user_common.cgp", profile.commonProfileDef, "ddl/profile_common.ddl"),
                 })
        {
            string path = Path.Combine(playersDir, file);
            if (!File.Exists(path))
                continue;
            byte[] data = File.ReadAllBytes(path);
            byte[] plain = new byte[1000];
            LuiCodGamerProfile.bdCryptoUtils_decrypt(key, iv, data, plain, 1000);
            var header = LuiCodDdl.DDL_ReadHeader(plain);
            bool valid = LuiCodDdl.DDL_ValidateBuffer(plain, 1000, def, Encoding.Latin1.GetBytes(ddlName), ""u8);
            Console.WriteLine($"  players/{file}: header version {header.version}, code version {header.codeVersion}, magic 0x{header.magic:x4}: {(valid ? "valid" : "INVALID")}");
            Check(valid, $"players/{file} validates against {ddlName}");
        }
    }

    // =============================================================================================================
    // T1 Engine bindings
    // =============================================================================================================

    static void EngineT1(T6UiAssets ui, LuiCodEngine engine, TestLuiEngine luiEngine, List<string> commands, List<string> sounds,
                         Func<string?> music, Func<int> cursorPosts)
    {
        Console.WriteLine("T1 Engine bindings");
        Expect("CheckNetConnection()", Engine(0x0097dbe0), true);
        Expect("GetAspectRatio() (1280 x 720)", Engine(0x009722e0), 1280.0f / 720.0f);
        // Profile safe area 1.0 x 1.0 (the common defaults), no cgsArray at the front end: the full-root rectangle.
        Expect("GetUserSafeAreaForController(0)", Engine(0x00972080, 0), -640.0f, -360.0f, 640.0f, 360.0f);
        Expect("GetUserSafeArea()", Engine(0x00972020), 1280.0f, 720.0f);
        Engine(0x00971060, 0, "safeAreaTweakable_horizontal", "0.9");
        Engine(0x00971060, 0, "safeAreaTweakable_vertical", "0.8");
        float sx = 1280.0f / 720.0f * 720.0f * 0.9f, sy = 0.8f * 720.0f;
        Expect("GetUserSafeAreaForController(0), profile 0.9 x 0.8", Engine(0x00972080, 0), sx * -0.5f, sy * -0.5f, sx * 0.5f, sy * 0.5f);
        engine.sceneViewport = [0.0f, 0.0f, 1.0f, 1.0f];
        Expect("GetUserSafeAreaForController(0), full scene viewport (clip path)", Engine(0x00972080, 0),
               ClipPath(0.9f, 0.8f, [0, 0, 1, 1])[0], ClipPath(0.9f, 0.8f, [0, 0, 1, 1])[1], ClipPath(0.9f, 0.8f, [0, 0, 1, 1])[2], ClipPath(0.9f, 0.8f, [0, 0, 1, 1])[3]);
        engine.sceneViewport = null;
        Engine(0x00971060, 0, "safeAreaTweakable_horizontal", "1");
        Engine(0x00971060, 0, "safeAreaTweakable_vertical", "1");

        Expect("LastInput_Gamepad() (boot: LAST_INPUT_GAMEPAD)", Engine(0x00970d50), true);
        engine.clientGameStates[0].lastInput = 1;
        Expect("LastInput_Gamepad() after keyboard input", Engine(0x00970d50), false);

        // GetKeyBindingLocalizedString: nothing bound -> UI_SafeTranslateString("KEY_UNBOUND").
        string unbound = ui.StringEdGetStringText("KEY_UNBOUND") ?? "KEY_UNBOUND";
        Expect("GetKeyBindingLocalizedString(0, \"+attack\") (no key bound)", Engine(0x00981400, 0, "+attack"), unbound);
        engine.KeyBindings = new TestKeyBindings();
        string keyOr = ui.StringEdGetStringText("KEY_OR") ?? "KEY_OR";
        string space = ui.StringEdGetStringText("KEY_SPACE") ?? "KEY_SPACE";
        Expect("GetKeyBindingLocalizedString(0, \"+attack\") (two keys)", Engine(0x00981400, 0, "+attack"), $"MOUSE1 {keyOr} {space}");
        Expect("GetKeyBindingLocalizedString(0, \"+activate\") (one key)", Engine(0x00981400, 0, "+activate"), "F");
        engine.clientGameStates[0].lastInput = 0;
        Expect("GetKeyBindingLocalizedString(0, \"+attack\") on the gamepad (gamePadOnly: none)", Engine(0x00981400, 0, "+attack"), unbound);
        engine.KeyBindings = new LuiCodNoKeyBindings();
        Expect("GetGestureBindingLocalizedString()", Engine(0x00981680), "");

        // Sound, music, cursor.
        Engine(0x00970e20, "uin_main_enter");
        Engine(0x00970e20);
        Check(sounds.SequenceEqual(["uin_main_enter", "(null)"]), $"PlaySound -> UI_PlaySound(0, alias) / (0, NULL): {string.Join(", ", sounds)}");
        Engine(0x00970e60, "mus_mp_frontend");
        Check(music() == "mus_mp_frontend", "PlayMenuMusic(\"mus_mp_frontend\") -> SND_SetFrontendMusic");
        Engine(0x00970e60, true);
        Check(music() == "mus_mp_frontend", "PlayMenuMusic(true) does nothing (only strings and numbers)");
        uint cursor = ui.Database.FindXAssetHeader(XAssetType.Material, "ui_cursor");
        Engine(0x0097d590, HksObject.Of(HKS_TLIGHTUSERDATA, cursor));
        Check(engine.mouseCursorType == 0 && engine.cursorMaterial == cursor && cursorPosts() == 1,
              "SetMouseCursor(ui_cursor) -> type 0, sharedUiInfo.assets.cursor, WM_SETCURSOR");

        // LockInput / SetUIActive / EventProcessed / BlurWorld on LUI_CoD_block_034263b8.
        uint block = LuiCod.T6_LUI_CoD_block_034263b8;
        Engine(0x00971e20, 0, true);
        Check(M.U8(block) == 1 && (engine.keyCatchers & 0x10) != 0, "LockInput(0, true): stick-events byte 1, key catcher 0x10");
        Engine(0x00971e20, 0, false);
        Check(M.U8(block) == 0 && (engine.keyCatchers & 0x10) != 0, "LockInput(0, false) on the frontend: byte 0, catcher kept");
        LuiCod.LUI_CoD_isFrontend_desc = false;
        Engine(0x00971e20, 0, false);
        Check((engine.keyCatchers & 0x10) == 0, "LockInput(0, false) in game: catcher 0x10 cleared");
        LuiCod.LUI_CoD_isFrontend_desc = true;
        Engine(0x00971ed0, 0, true);
        Check(M.U8(block + 1) == 1, "SetUIActive(0, true): byte 034263b9 = 1");
        Engine(0x00971ed0, 0, null);
        Check(M.U8(block + 1) == 0, "SetUIActive(0, nil): byte 034263b9 = 0");
        M.W8(block + 0x24, 1);
        Engine(0x0097d0d0);
        Check(M.U8(block + 0x24) == 0, "EventProcessed clears the LUI_CollectGarbage byte 034263dc");
        Engine(0x00971f40, 0, 0.25f);
        Check(M.F32(block + 4) == 0.25f, "BlurWorld(0, 0.25) stores the world blur");

        // ExecNow: Cbuf_ExecuteBuffer(lcn, controller, text).
        Engine(0x00970f40, 0, "set test 1");
        Engine(0x00970f40, "not a number", "x");
        Check(commands.SequenceEqual(["0/0:set test 1", "0/0:x"]), $"ExecNow -> Cbuf_ExecuteBuffer: {string.Join(" | ", commands)}");
        Check(Dvars.Dvar_GetString(Dvars.Current.Dvar_FindVar("test")).SequenceEqual("1"u8), "ExecNow \"set test 1\" ran Dvar_Set_f (an External Dvar \"1\")");

        // Begin / StopEditingPresetClass.
        Engine(0x0097cb60, 3);
        Check(engine.gametypeSettingsEditingPresetClass == 3, "BeginEditingPresetClass(3)");
        Engine(0x0097cba0);
        Check(engine.gametypeSettingsEditingPresetClass == 10, "StopEditingPresetClass -> 10");

        // SetViewport: CG_SetView is UNRESOLVED (t6mp 00611210): a loud trap unless the host provides it.
        bool trapped = false;
        try
        {
            Engine(0x00976e40, 0);
        }
        catch (HksTrapException)
        {
            trapped = true;
        }
        Check(trapped, "SetViewport(0) reaches CG_SetView (4-argument), a loud trap with no host cgame");
        var views = new List<string>();
        engine.CgSetView = (lcn, index, count, vp) => views.Add(vp is null ? $"{lcn},{index},{count},NULL" : $"{lcn},{index},{count},{string.Join(" ", vp)}");
        Engine(0x00976e40, 0);
        Engine(0x00976e40, 0, 0.1f, 0.2f, 0.5f);
        Check(views.Count == 2 && views[0] == "0,0,1,NULL" && views[1] == $"0,0,1,{0.1f} {0.2f} {0.5f} {0.5f} 1",
              $"SetViewport -> CG_SetView: {string.Join(" | ", views)}");
        engine.CgSetView = null;

        // Item bindings read s_unlockableItems as the retail boot builds it (Perks_CalculateStringHashes 005ca120, then
        // BG_UnlockableItemsInit 00481f60; BgUnlockables.cs).
        BgPerks.Perks_CalculateStringHashes();
        engine.Unlockables.BG_UnlockableItemsInit();
        var u = engine.Unlockables;
        int hk416 = u.BG_UnlockablesGetItemIndexFromRef("hk416"u8);
        string hk416Name = Encoding.Latin1.GetString(u.BG_UnlockablesGetColStringForItemIndex(hk416, 3)!);
        Expect("ItemIndexValid(hk416)", Engine(0x00974150, hk416), true);
        Expect("GetLoadoutSlotForItem(hk416)", Engine(0x0097f800, hk416), "primary");
        Check(Engine(0x0097f800, 0x100).Count == 0, "GetLoadoutSlotForItem(no item) returns nothing");
        Expect("GetNumAttachments(hk416)", Engine(0x00973d60, hk416), (float)u.BG_UnlockablesGetNumItemAttachments(hk416));
        Expect("GetClassIndexFromName(\"class_smg\")", Engine(0x009740b0, "class_smg"), 10.0f);
        Expect("GetDefaultClassName(0)", Engine(0x0097f790, 0), "CLASS_SMG");
        Expect("GetItemSortKey(-1)", Engine(0x00978f20, -1), -1.0f);
        Check(Equals(Expr("GetItemRef", 0, hk416), "hk416"), "UIExpression.GetItemRef(hk416) = \"hk416\"");
        Check(Equals(Expr("GetItemName", 0, hk416), hk416Name), $"UIExpression.GetItemName(hk416) = \"{hk416Name}\"");
        Check(Equals(Expr("GetItemIndex", 0, hk416Name), (float)hk416), "UIExpression.GetItemIndex(name) = hk416");
        Check(Equals(Expr("GetItemGroup", 0, hk416), "weapon_assault"), "UIExpression.GetItemGroup(hk416) = \"weapon_assault\"");
        int unnamed = Enumerable.Range(0, 0x100).First(i => !u.BG_UnlockablesItemIndexValid_desc(i));
        Check(Equals(Expr("GetItemRef", 0, unnamed), ""), $"UIExpression.GetItemRef({unnamed}, not a valid item) = \"\"");
        int smgPrimary = u.DefaultClassLoadout(10 * BgUnlockables.LOADOUTSLOT_COUNT);
        Check(Equals(Expr("GetDefaultClassSlot", 0, "CLASS_SMG", "primary"), (float)smgPrimary), $"UIExpression.GetDefaultClassSlot(CLASS_SMG, primary) = {smgPrimary}");
        trapped = false;
        try
        {
            Engine(0x00974150, -1);
        }
        catch (HksTrapException)
        {
            trapped = true;
        }
        Check(trapped, "ItemIndexValid(-1) reads outside itemTable in retail: a loud trap");
    }

    // The clip path of 00972080, computed independently in the same float order.
    static float[] ClipPath(float h, float v, float[] vp)
    {
        float x = vp[0], y = vp[1], w = vp[2], hh = vp[3];
        float left = MathF.Max(0.5f - h * 0.5f, x), right = MathF.Min(h * 0.5f + 0.5f, w + x);
        float top = MathF.Max(0.5f - v * 0.5f, y), bottom = MathF.Min(v * 0.5f + 0.5f, hh + y);
        float S = 1280.0f / 720.0f * 720.0f * w * (1.0f / hh);
        return [S * ((left - x) * (1.0f / w)) - S * 0.5f, (top - y) / hh * 720.0f - 360.0f,
                S * ((right - x) * (1.0f / w)) - S * 0.5f, (bottom - y) * (1.0f / hh) * 720.0f - 360.0f];
    }

    // =============================================================================================================
    // DvarMetatable.get / getDomainEnumStrings (00982130 / 0097ecf0) on Dvar userdata built as LUI_CoD_LuaCall_DvarIndex does
    // =============================================================================================================

    // =============================================================================================================
    // The online lobby bindings (LuiCodFunctions.LobbyLists.cs): search-session content packs, lobby lists, online player count, team
    // switching, the join-failure text, the match-record / quit-stats calls. Called through the VM at their table addresses.
    // =============================================================================================================

    /// <summary>Calls the C function at <paramref name="address"/> and returns "controller" / the type of "members" / its entry count of the table it returns.</summary>
    static (float Controller, uint MembersType, int Members) CallLobbyList(uint address, params object?[] args)
    {
        uint L = L_;
        uint top0 = L_top(L);
        hks_pushcclosure(L, address, 0, Encoding.Latin1.GetBytes("test"), 0);
        foreach (var a in args)
            Push(a);
        int status = hksi_lua_pcall(L, args.Length, 1, 0);
        Check(status == 0, $"lobby list call status {status}");
        Check(L_top(L) == top0 + 8 && (getobj(L_top(L) - 8).t & 0xf) == HKS_TTABLE, "the lobby list is one table");
        hks_getfield(L, -1, "controller"u8);
        float controller = getobj(L_top(L) - 8).n;
        L_settop(L, L_top(L) - 8);
        hks_getfield(L, -1, "members"u8);
        HksObject members = getobj(L_top(L) - 8);
        int count = 0;
        if ((members.t & 0xf) == HKS_TTABLE)
        {
            for (int i = 1; (hksH_getnum(members.v, i).t & 0xf) != HKS_TNIL; ++i)
                ++count;
        }
        L_settop(L, L_top(L) - 8);
        L_settop(L, top0);
        return (controller, members.t & 0xf, count);
    }

    static void LobbyLists(LuiCodEngine engine, HksMemory memory)
    {
        Console.WriteLine("online lobby bindings");
        LuiCodParty.PartyNet_MapGlobalsForTests(memory);
        const uint Party = LuiCodParty.g_partyData, Lobby = LuiCodParty.g_lobbyData;
        const uint AvailableMapPacks = 0x0097b090, CyclePacks = 0x0097b220, PartyList = 0x0097af30, GameList = 0x0097afc0, OnlineCount = 0x00972730;
        const uint NextTeam = 0x0096ff20, PrevTeam = 0x0096ff70, IsCycling = 0x0096ffc0;
        const uint GetError = 0x009810c0, AddError = 0x0097bbe0, ClearError = 0x0097bc50, ConnectionType = 0x0097bc60;
        const uint MatchRecord = 0x0097bfc0, QuitStats = 0x0097c060, GamerCard = 0x0097a8e0;
        engine.sessionModeState = 0;
        engine.gameModeState = 0;
        // _G.LUI.roots[<the root of controller 0>].processEvent: a harmless C function (GetConnectionType) that accepts the (root, event) call.
        uint LL = L_;
        string rootName = Encoding.Latin1.GetString(Lui.CStr(LuiCod.LUI_CoD_GetRootNameForController(0)));
        hks_createtable(LL, 0, 0);
        hks_createtable(LL, 0, 0);
        hks_createtable(LL, 0, 0);
        hks_pushcclosure(LL, ConnectionType, 0, Encoding.Latin1.GetBytes("test"), 0);
        hks_setfield(LL, -2, "processEvent"u8);
        hks_setfield(LL, -2, Encoding.Latin1.GetBytes(rootName));
        hks_setfield(LL, -2, "roots"u8);
        hks_setfield(LL, HKS_GLOBALSINDEX, "LUI"u8);
        var events = new List<string>();
        Lui.EventTap = events.Add;

        // Content packs: only the base pack is owned at first.
        foreach (var slot in engine.contentPacks) { slot.Pack = 1; slot.Mounted = false; slot.Enabled = false; }
        Expect("GetAvailableContentMapPacks() (base pack only)", Engine(AvailableMapPacks), 2.0f);
        int[] dlc = [4, 0x10, 0x20, 0x40, 0x80, 0x100];
        for (int i = 0; i < dlc.Length; ++i)
        {
            engine.contentPacks[i].Pack = dlc[i];
            engine.contentPacks[i].Mounted = true;
            engine.contentPacks[i].Enabled = true;
        }
        Expect("GetAvailableContentMapPacks() (dlc0..dlc5 installed)", Engine(AvailableMapPacks), (float)0x1f6);
        Expect("CycleAvailableContentPacksForSearchSessions(-1) (the full set)", Engine(CyclePacks, -1), (float)0x1f6);
        Expect("CycleAvailableContentPacksForSearchSessions(0x1f6)", Engine(CyclePacks, 0x1f6), (float)0x1e6);
        Expect("CycleAvailableContentPacksForSearchSessions(6) (the minimum: no more)", Engine(CyclePacks, 6), 0.0f);
        Expect("CycleAvailableContentPacksForSearchSessions() (no argument = 0: no entry is below it, the candidate stays)", Engine(CyclePacks), (float)0x1f6);
        var cycle = new List<float>();
        float cur = -1;
        for (int guard = 0; guard < 64; ++guard)
        {
            var r = Engine(CyclePacks, cur);
            float next = r.Count == 1 && r[0] is float f ? f : -2;
            if (next == 0 || next == -2)
                break;
            cycle.Add(next);
            cur = next;
        }
        Check(cycle.Count > 4 && cycle[0] == 0x1f6 && cycle[^1] == 6 && cycle.Zip(cycle.Skip(1)).All(p => p.First > p.Second) &&
              cycle.All(v => ((int)v & 6) == 6 && ((int)v & ~0x1f6) == 0), $"the search cycle walks the map-pack combinations downwards to the minimum ({cycle.Count}: {string.Join(",", cycle)})");
        // In a party the packs every member has bound the cycle (0055ea80).
        memory.W32(Party + 0x958c, 1);
        memory.W32(LuiCodParty.Member(Party, 0), 3);
        memory.W32(LuiCodParty.Member(Party, 0) + 0xd8, 0x16);
        Expect("CycleAvailableContentPacksForSearchSessions(-1) in a party whose member has 0x16", Engine(CyclePacks, -1), (float)0x16);
        memory.W32(Party + 0x958c, 0);
        memory.Fill(LuiCodParty.Member(Party, 0), 0, 0x148);

        // Lobby lists: the primary controller (0) unless argument 1 is a number; no members while the party system is not running.
        var pl = CallLobbyList(PartyList);
        Check(pl == (0f, HKS_TTABLE, 0), $"GetPartyLobbyList() = controller {pl.Controller}, members type {pl.MembersType} x{pl.Members}");
        var gl = CallLobbyList(GameList, 2);
        Check(gl == (2f, HKS_TTABLE, 0), $"GetGameLobbyList(2) = controller {gl.Controller}, members type {gl.MembersType} x{gl.Members}");
        gl = CallLobbyList(GameList, "3");
        Check(gl.Controller == 3f, $"GetGameLobbyList(\"3\") takes a numeric string as the controller ({gl.Controller})");
        gl = CallLobbyList(GameList, "x");
        Check(gl.Controller == 0f, $"GetGameLobbyList(\"x\") keeps the primary controller ({gl.Controller})");

        // GetOnlinePlayerCount: lists without data count 0; an unknown list type is Com_Error.
        foreach (int list in new[] { 0, 3, 4, 5, 9 })
            Expect($"GetOnlinePlayerCount(0, {list})", Engine(OnlineCount, 0, list), 0.0f);

        // Team switching of the local player in the game lobby (g_lobbyData): the party teams 0, 1 and 3 are open.
        engine.liveXuid = 0x0110000100001234UL;
        engine.sessionModeState = 1;   // mode 0
        memory.W32(Lobby + 0x958c, 1);
        memory.W32(Lobby + 0x95a0, 0b1011);
        uint me = LuiCodParty.Member(Lobby, 4);
        memory.W32(me, 3);
        memory.W32(me + 0x38, (uint)engine.liveXuid);
        memory.W32(me + 0x3c, (uint)(engine.liveXuid >> 32));
        Expect("LocalPlayerIsCyclingTeams(0) (switchTeam == team)", Engine(IsCycling, 0), false);
        Check(Engine(NextTeam, 0).Count == 0, "LocalPlayerPartyNextTeam(0) has no result");
        Check(events.Count(e => e == "party_member_team_cycle") == 1, $"NextTeam raises party_member_team_cycle ({string.Join(",", events)})");
        Check(memory.I32(me + 0xfc) == 1, $"NextTeam: switchTeam 0 -> 1 ({memory.I32(me + 0xfc)})");
        Expect("LocalPlayerIsCyclingTeams(0) after NextTeam", Engine(IsCycling, 0), true);
        Engine(NextTeam, 0);
        Check(memory.I32(me + 0xfc) == 3, $"NextTeam: 1 -> 3 (team 2 is closed) ({memory.I32(me + 0xfc)})");
        Engine(NextTeam, 0);
        Check(memory.I32(me + 0xfc) == 0, $"NextTeam: 3 -> 0 (the spectator team 9 is closed in session mode 0) ({memory.I32(me + 0xfc)})");
        Engine(PrevTeam, 0);
        Check(memory.I32(me + 0xfc) == 3, $"PrevTeam: 0 -> 3 ({memory.I32(me + 0xfc)})");
        memory.W32(me + 0xf8, 3);
        Expect("LocalPlayerIsCyclingTeams(0) once team == switchTeam", Engine(IsCycling, 0), false);
        memory.W32(Lobby + 0x95a0, 0);
        Engine(NextTeam, 0);
        Check(memory.I32(me + 0xfc) == 0, $"NextTeam with an empty team mask: only team 0 ({memory.I32(me + 0xfc)})");
        memory.W32(Lobby + 0x958c, 0);
        memory.W32(me + 0xfc, 5);
        Engine(NextTeam, 0);
        Check(memory.I32(me + 0xfc) == 5, "NextTeam outside a party changes nothing");
        memory.Fill(me, 0, 0x148);
        memory.W32(Lobby + 0x95a0, 0);
        engine.sessionModeState = 0;

        // The join-failure text.
        Expect("GetErrorString() (empty)", Engine(GetError), (object?)null);
        Check(Engine(AddError, "PLATFORM_").Count == 0 && Engine(AddError, "ERROR").Count == 0, "AddToErrorString has no result");
        Expect("GetErrorString() after two AddToErrorString", Engine(GetError), "PLATFORM_ERROR");
        Engine(AddError, new string('x', 0x4000));
        Expect("AddToErrorString(too long) is dropped", Engine(GetError), "PLATFORM_ERROR");
        Engine(AddError, 12);
        Expect("AddToErrorString(12) appends the number's text", Engine(GetError), "PLATFORM_ERROR12");
        Check(Engine(ClearError).Count == 0, "ClearErrorString has no result");
        Expect("GetErrorString() after ClearErrorString", Engine(GetError), (object?)null);
        Expect("GetConnectionType()", Engine(ConnectionType), 0.0f);
        bool trapped = false;
        try { Engine(AddError); }
        catch (HksTrapException) { trapped = true; }
        Check(trapped, "AddToErrorString() without a string is retail's strlen(NULL): a loud trap");

        // Match record / quit stats / gamer card.
        Expect("GetMatchRecordStats() (no argument)", Engine(MatchRecord), (object?)null);
        Expect("GetMatchRecordStats(\"x\") (not a number)", Engine(MatchRecord, "x"), (object?)null);
        Expect("GetMatchRecordStats(1) (not controller 0)", Engine(MatchRecord, 1), (object?)null);
        trapped = false;
        try { Engine(MatchRecord, 0); }
        catch (HksTrapException) { trapped = true; }
        Check(trapped, "GetMatchRecordStats(0): the match-record DDL userdata is a loud trap");
        Check(Engine(QuitStats, 0, true).Count == 0, "UpdateStatsForQuit (offline) has no result");
        Check(Engine(GamerCard, 0, 1).Count == 0, "ShowGamerCard has no result");
        Lui.EventTap = null;
    }

    static void Dvar(Dvars dvars)
    {
        Console.WriteLine("DvarMetatable.get");
        LuiCod.LUI_CoD_RegisterDvarMetatable();
        uint L = L_;
        uint top0 = L_top(L);
        // Dvar.<name> through the registered Dvar table's __index.
        hks_getfield(L, HKS_GLOBALSINDEX, "Dvar"u8);
        foreach (var (name, expected) in new (string, object?)[] { ("developer", 0.0f), ("loc_language", 0.0f), ("ui_mapname", "mp_raid") })
        {
            hks_getfield(L, -1, Encoding.Latin1.GetBytes(name));
            HksObject ud = getobj(L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
            Check((ud.t & 0xf) == HKS_TUSERDATA, $"Dvar.{name} is a userdata");
            var r = CallC(LuiCod.LUI_Cod_LuaCall_DvarGet_Address, [], ud);
            Expect($"Dvar.{name}:get()", r, expected);
            var e = CallC(LuiCod.LUI_Cod_LuaCall_DvarGetDomainEnumStrings_Address, [], ud);
            Check(e.Count == 1 && e[0] is List<object?> { Count: 0 }, $"Dvar.{name}:getDomainEnumStrings() = {{}} (not an enum)");
        }
        L_settop(L, top0);
        Expect("DvarMetatable.get(42) (not a userdata)", CallC(LuiCod.LUI_Cod_LuaCall_DvarGet_Address, [], 42), (object?)null);
    }
}
