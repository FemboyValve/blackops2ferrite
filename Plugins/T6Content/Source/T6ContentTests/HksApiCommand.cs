using System.Text;
using System.Text.RegularExpressions;
using T6.Content.Hks;
using T6.Content.Loader;

/// <summary>
/// T6ContentTests hksapi: checks of the HavokScript call machinery, C API and metamethods (HksDo / HksApi / HksTm;
/// T6HksPortContract.md).
///   hksapi core              stack manipulation, pseudo-indices, pcall status codes and the retail error strings
///                            (luaL_error / argerror / typeerror / traceback / "Attempt to call"), error handlers,
///                            C-stack overflow, metamethod dispatch (__index / __newindex / arithmetic / __unm /
///                            __call / comparison), tostring, the auxiliary library (newmetatable, findtable, openlib,
///                            checkoption, checkinteger truncation)
///   hksapi load &lt;install&gt;   every UI Lua RawFile of patch_mp + patch_ui_mp through hksi_lua_load (f_parser, the
///                            protected readBytecode, the load state) in a fresh LUI-configured VM: each must load with
///                            status 0 and leave exactly one Lua closure; then LUI.LUI runs unprotected by libraries
///                            under hksi_lua_pcall and its error must carry the retail "&lt;hash&gt;:&lt;pc&gt;: " prefix
/// </summary>
internal static class HksApiCommand
{
    public static int Run(string[] args)
    {
        return args.Length == 0 ? Usage() : args[0] switch
        {
            "core" => Core(),
            "load" when args.Length >= 2 => Load(args[1]),
            _ => Usage(),
        };
    }

    static int Usage()
    {
        Console.Error.WriteLine("usage: T6ContentTests hksapi core | load <install>");
        return 2;
    }

    // =================================================================================================================
    // A VM set up as LUI::LUI_Init (t6mp 005501e0) sets up LUI's (the same recipe as hkscore): 6 MB fixed heap over
    // LUI_Main, the settings overrides, hksi_lua_newstate, lua_gc(STOP). Host-only function addresses (no t6mp
    // function lives at 0xf00002xx) name the test's allocator, readers and C functions.
    // =================================================================================================================

    const uint TestLuiMainAllocAddress = 0xf0000201;
    const uint TestChunkReaderAddress = 0xf0000202;
    const uint TestDebugReaderAddress = 0xf0000203;
    const uint TestChunkBase = 0x08000000;
    const uint TestZeroWord = 0x07fe0000;
    static uint nextFunctionAddress_ = 0xf0000300;

    static uint TestLuiMainAlloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        if (ptr != 0 || nsize != HksMemory.LuiMainSize)
            throw new InvalidOperationException("the test LUI_Main allocator only hands out the 6 MB block");
        mem.Map(HksMemory.LuiMainBase, HksMemory.LuiMainSize, "LUI_Main");
        return HksMemory.LuiMainBase;
    }

    static bool registered_;

    sealed class TestVm : IDisposable
    {
        public readonly HksMemory Memory = new();
        public readonly HksVm Vm;
        public readonly uint L;
        public readonly uint Heap;
        readonly HksVm.Scope scope_;

        public TestVm()
        {
            if (!registered_)
            {
                registered_ = true;
                HksHeap.RegisterNatives();
                HksNatives.RegisterAlloc(TestLuiMainAllocAddress, TestLuiMainAlloc, "hksapi test LUI_Main");
                HksReaders.Register(TestChunkReaderAddress, TestChunkReader, "hksapi test RawFile reader");
                HksReaders.Register(TestDebugReaderAddress, TestDebugReader, "hksapi test debug reader");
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
            Memory.Map(TestZeroWord, 0x1000, "hksapi test debug-reader zero word");
        }

        public uint HeapInUse => HksHeap.hks_fixedheap_bytesInUse(Memory, Heap);

        public void Dispose() => scope_.Dispose();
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

    // A C closure over `body` at a fresh host-only address with the given debug name (hksi_lua_pushcclosure).
    static void PushC(uint L, HksCFunction body, string debugName, int nup = 0)
    {
        uint address = nextFunctionAddress_++;
        HksNatives.Register(address, body, debugName);
        Hks.hks_pushcclosure(L, address, nup, Encoding.Latin1.GetBytes(debugName), 0);
    }

    static string Str(uint L, int idx)
    {
        uint o = Hks.hks_index2adr_checked(L, idx);
        if (o == 0)
            return "<none>";
        uint s = Hks.hks_tolstring(L, o, out uint len);
        return s == 0 ? $"<{Hks.hks_lua_type(L, idx)}>" : Encoding.Latin1.GetString(Hks.M.Bytes(s, (int)len));
    }

    static float Num(uint L, int idx) => Hks.getobj(Hks.hks_index2adr(L, idx)).n;

    // pcall of the function below nargs arguments; returns the status and the error text (or "") and pops the
    // results / error.
    static (int Status, string Message) PCall(uint L, int nargs, int nresults = 0, int errfunc = 0)
    {
        int status = Hks.hksi_lua_pcall(L, nargs, nresults, errfunc);
        if (status != 0)
        {
            string msg = Str(L, -1);
            Hks.hks_settop(L, -2);
            return (status, msg);
        }
        return (0, "");
    }

    // =================================================================================================================
    // core
    // =================================================================================================================

    static int Core()
    {
        failures_ = 0;
        checks_ = 0;
        using var vm = new TestVm();
        uint L = vm.L;
        var m = vm.Memory;
        uint g = Hks.L_G(L);

        // ---- stack manipulation -------------------------------------------------------------------------------------
        Expect(Hks.hks_gettop(L), 0, "fresh state gettop");
        for (int i = 1; i <= 5; ++i)
            Hks.hks_pushnumber(L, i);
        Expect(Hks.hks_gettop(L), 5, "gettop after 5 pushes");
        Hks.hks_insert(L, 2);   // 1 5 2 3 4
        Expect((Num(L, 1), Num(L, 2), Num(L, 3), Num(L, 5)), (1f, 5f, 2f, 4f), "hks_insert(2) (the 005e87c0 store slot)");
        Hks.hks_insert(L, -3);  // 1 5 4 2 3
        Expect((Num(L, 3), Num(L, 4), Num(L, 5)), (4f, 2f, 3f), "hks_insert(-3)");
        Hks.hks_remove(L, 2);   // 1 4 2 3
        Expect((Hks.hks_gettop(L), Num(L, 2)), (4, 4f), "hks_remove(2)");
        Hks.hks_pushvalue(L, -4);
        Expect(Num(L, -1), 1f, "hks_pushvalue(-4)");
        Hks.hks_settop(L, -3);
        Expect(Hks.hks_gettop(L), 3, "hks_settop(-3)");
        Hks.hks_settop(L, 6);
        Expect((Hks.hks_gettop(L), Hks.hks_lua_type(L, 6), Hks.hks_isnil(L, 5)), (6, 0, 1), "hks_settop(6) nil-fills");
        Expect((Hks.hks_lua_type(L, 7), Hks.hks_isnone(L, 7), Hks.hks_isnone(L, 6), Hks.hks_isnone(L, -7)), (-1, 1, 0, 1),
               "type/isnone past top and below base");
        Expect(Hks.hks_index2adr_checked(L, 7), 0u, "index2adr_checked past top");
        Expect(Encoding.Latin1.GetString(Hks.hks_typename_idx(L, 9)), "no value", "typename of an empty index");
        Hks.hks_pushboolean(L, 5);
        Expect((Hks.hks_toboolean(L, -1), Hks.hks_toboolean(L, 6), Hks.hks_toboolean(L, 1)), (1, 0, 1), "toboolean");
        Hks.hks_settop(L, 0);

        // ---- pseudo-indices ---------------------------------------------------------------------------------------
        Expect(Hks.hks_index2adr(L, Hks.HKS_REGISTRYINDEX), g + (uint)HL.global_State.registry, "REGISTRYINDEX -> g+0x120");
        Expect(Hks.hks_index2adr(L, Hks.HKS_GLOBALSINDEX), L + (uint)HL.lua_State.gt, "GLOBALSINDEX -> L+0x38");
        Hks.hks_pushnumber(L, 12.5f);
        Hks.hks_setfield(L, Hks.HKS_GLOBALSINDEX, "gx"u8);
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "gx"u8);
        Expect(Num(L, -1), 12.5f, "setfield/getfield through GLOBALSINDEX");
        Hks.hks_pushlstring(L, "regval"u8);
        Hks.hks_setfield(L, Hks.HKS_REGISTRYINDEX, "rk"u8);
        Hks.hks_pushlstring(L, "rk"u8);
        Hks.hks_rawget(L, Hks.getobj(Hks.hks_index2adr(L, Hks.HKS_REGISTRYINDEX)), Hks.getobj(Hks.L_top(L) - 8), out var rv);
        Expect(rv.t == Hks.HKS_TSTRING ? Encoding.Latin1.GetString(Hks.hks_strbytes(rv.v)) : "?", "regval",
               "setfield through REGISTRYINDEX, rawget of the registry");
        Hks.hks_settop(L, 0);
        // setfield with a relative index (adjusted for the pushed key) and settable_idx
        Hks.hks_createtable(L, 0, 0);
        Hks.hks_pushnumber(L, 3);
        Hks.hks_setfield(L, -2, "three"u8);
        Hks.hks_getfield(L, 1, "three"u8);
        Expect(Num(L, -1), 3f, "setfield(-2) relative index adjustment");
        Hks.hks_settop(L, 0);
        // ENVIRONINDEX and upvalue indices inside a C closure
        uint globalsTable = m.U32(L + HL.lua_State.gt + 4);
        uint envSeen = 0;
        PushC(L, l => { envSeen = Hks.getobj(Hks.hks_index2adr(l, Hks.HKS_ENVIRONINDEX)).v; return 0; }, "test.env");
        Expect(PCall(L, 0).Status, 0, "pcall test.env");
        Expect(envSeen, globalsTable, "ENVIRONINDEX = the running C closure's env (the globals)");
        Hks.hks_pushnumber(L, 111);
        Hks.hks_pushlstring(L, "up2"u8);
        string upSeen = "";
        PushC(L, l => { Hks.hks_pushvalue(l, Hks.hks_upvalueindex(2)); upSeen = Str(l, -1) + "/" + Num(l, Hks.hks_upvalueindex(1)); return 0; },
              "test.upval", 2);
        Expect((PCall(L, 0).Status, upSeen, Hks.hks_gettop(L)), (0, "up2/111", 0), "upvalue pseudo-indices (closure + 0x18)");

        // ---- pcall: success, results, status codes, retail error strings ---------------------------------------------
        PushC(L, l =>
        {
            Hks.hks_pushnumber(l, Hks.hks_luaL_checknumber(l, 1) + Hks.hks_luaL_checknumber(l, 2));
            Hks.hks_pushlstring(l, "second"u8);
            return 2;
        }, "test.add");
        Hks.hks_pushnumber(L, 2);
        Hks.hks_pushlstring(L, "40"u8);   // string -> number coercion in checknumber
        Expect(Hks.hksi_lua_pcall(L, 2, 3, 0), Hks.HKS_OK, "pcall test.add status");
        Expect((Hks.hks_gettop(L), Num(L, 1), Str(L, 2), Hks.hks_isnil(L, 3)), (3, 42f, "second", 1),
               "pcall results adjusted to nresults 3");
        Hks.hks_settop(L, 0);
        Hks.hks_pushnumber(L, 99);   // a value below the call: the error must land exactly on the function slot
        PushC(L, l => { Hks.hks_luaL_error(l, "boom %d"u8, 7); return 0; }, "test.boom");
        Hks.hks_pushnil(L);
        int status = Hks.hksi_lua_pcall(L, 1, 0, 0);
        Expect(status, Hks.HKS_ERRRUN, "luaL_error status (-100)");
        Expect(Hks.hks_gettop(L), 2, "stack after a failed pcall: error object over the function slot");
        Expect(Str(L, 2), "boom 7\nstack traceback:\n\t[C]: in function 'test.boom'", "luaL_error message");
        Expect(Num(L, 1), 99f, "value below the call intact");
        Hks.hks_settop(L, 0);
        // argerror / typeerror (RETAIL FIX: the name, not the namewhat)
        PushC(L, l => { Hks.hks_luaL_checknumber(l, 1); return 0; }, "test.checknum");
        Hks.hks_pushlstring(L, "abc"u8);
        Expect(PCall(L, 1), (Hks.HKS_ERRRUN,
               "bad argument #1 to 'test.checknum' (number expected, got string)\nstack traceback:\n\t[C]: in function 'test.checknum'"),
               "checknumber typeerror");
        PushC(L, l => { Hks.hks_luaL_checklstring(l, 2, out _); return 0; }, "test.checkstr");
        Hks.hks_pushnumber(L, 1);
        Expect(PCall(L, 1).Message.Split('\n')[0], "bad argument #2 to 'test.checkstr' (string expected, got no value)",
               "checklstring typeerror of an absent argument");
        PushC(L, l => { Hks.hksi_luaL_argerror(l, 1, "custom"u8); return 0; }, "method");
        Hks.hks_pushnil(L);
        Expect(PCall(L, 1).Message.Split('\n')[0], "bad argument #0 to 'method' (custom)",
               "argerror: a function named \"method\" decrements narg (strcmp(ar.name, \"method\"), 005900af)");
        // checkinteger truncation (_ftol2_sse)
        float truncA = 0, truncB = 0;
        PushC(L, l => { truncA = Hks.hks_luaL_checkinteger(l, 1); truncB = Hks.hks_luaL_checkinteger(l, 2); return 0; }, "test.checkint");
        Hks.hks_pushnumber(L, 2.9f);
        Hks.hks_pushnumber(L, -2.9f);
        Expect((PCall(L, 2).Status, truncA, truncB), (0, 2f, -2f), "checkinteger truncates toward zero");
        PushC(L, l => { Hks.hks_luaL_checkinteger(l, 1); return 0; }, "test.checkint0");
        Hks.hks_pushlstring(L, "x"u8);
        Expect(PCall(L, 1).Message.Split('\n')[0], "bad argument #1 to 'test.checkint0' (integer expected, got string)",
               "checkinteger typeerror");
        // checkoption
        int opt = -1;
        PushC(L, l => { opt = Hks.hks_luaL_checkoption(l, 1, null, [Encoding.Latin1.GetBytes("alpha"), Encoding.Latin1.GetBytes("beta")]); return 0; },
              "test.opt");
        Hks.hks_pushlstring(L, "beta"u8);
        Expect((PCall(L, 1).Status, opt), (0, 1), "checkoption finds 'beta'");
        PushC(L, l => { Hks.hks_luaL_checkoption(l, 1, null, [Encoding.Latin1.GetBytes("alpha")]); return 0; }, "test.opt2");
        Hks.hks_pushlstring(L, "zz"u8);
        Expect(PCall(L, 1).Message.Split('\n')[0], "bad argument #1 to 'test.opt2' (invalid option 'zz')", "checkoption invalid");
        // call of a non-function
        Hks.hks_pushnil(L);
        Expect(PCall(L, 0), (Hks.HKS_ERRRUN, "Attempt to call a nil value\nstack traceback:"), "Attempt to call a nil value");
        Hks.hks_pushnumber(L, 1);
        Expect(PCall(L, 0).Message, "Attempt to call a number value\nstack traceback:", "Attempt to call a number value");
        // error handlers
        PushC(L, l => { Hks.hks_pushfstring(l, "handled: %s"u8, HksPrintfArg.CStr(Hks.hks_tolstring(l, Hks.hks_index2adr(l, 1), out _))); return 1; },
              "test.handler");
        PushC(L, l => { Hks.hks_luaL_error(l, "boom %d"u8, 8); return 0; }, "test.boom8");
        status = Hks.hksi_lua_pcall(L, 0, 0, 1);
        Expect((status, Hks.hks_gettop(L)), (Hks.HKS_ERRRUN, 2), "pcall with a working handler keeps -100");
        Expect(Str(L, 2).Split('\n')[0], "handled: boom 8", "handler result replaces the error");
        Hks.hks_settop(L, 0);
        PushC(L, l => { Hks.hks_luaL_error(l, "again"u8); return 0; }, "test.badhandler");
        PushC(L, l => { Hks.hks_luaL_error(l, "first"u8); return 0; }, "test.first");
        status = Hks.hksi_lua_pcall(L, 0, 0, -2);
        Expect(status, Hks.HKS_ERRERR, "failing handler -> HKS_ERRERR (-300)");
        Expect(Str(L, -1).Split('\n')[0], "again", "the handler's own error is left");
        Hks.hks_settop(L, 0);
        // C stack overflow (0x80 nested C calls)
        PushC(L, l =>
        {
            Hks.hks_getfield(l, Hks.HKS_GLOBALSINDEX, "recurse"u8);
            Hks.vm_call_internal(l, 0, 0, 0);
            return 0;
        }, "test.recurse");
        Hks.hks_pushvalue(L, -1);
        Hks.hks_setfield(L, Hks.HKS_GLOBALSINDEX, "recurse"u8);
        var overflow = PCall(L, 0);
        Expect((overflow.Status, overflow.Message.Split('\n')[0]),
               (Hks.HKS_ERRRUN, "C stack overflow: too many (128) nested C function calls."), "C stack overflow at 0x80");
        // "...calls.\n" + "\n" + "stack traceback:" + 10 frames (maxlevel 10)
        Expect(overflow.Message.Split('\n').Length, 3 + 10, "traceback stops at maxlevel 10");
        Expect((m.I32(L + HL.lua_State.nCcalls), Hks.hks_gettop(L)), (0, 0), "nCcalls and stack restored after the overflow");
        Expect(m.U32(L + HL.lua_State.errorJmp), 0u, "errorJmp chain unwound");
        // protected calls nest: an error inside an inner pcall does not reach the outer one
        int innerStatus = 1;
        PushC(L, l =>
        {
            PushC(l, l2 => { Hks.hks_luaL_error(l2, "inner"u8); return 0; }, "test.inner");
            innerStatus = Hks.hksi_lua_pcall(l, 0, 0, 0);
            Hks.hks_pushlstring(l, "outer ok"u8);
            return 1;
        }, "test.outer");
        Expect(Hks.hksi_lua_pcall(L, 0, 1, 0), 0, "outer pcall succeeds");
        Expect((innerStatus, Str(L, -1)), (Hks.HKS_ERRRUN, "outer ok"), "inner pcall caught its own error");
        Hks.hks_settop(L, 0);

        // ---- metamethods --------------------------------------------------------------------------------------------
        // __index function
        Hks.hks_createtable(L, 0, 0);                          // 1: t
        Hks.hks_createtable(L, 0, 0);                          // 2: mt
        PushC(L, l => { Hks.hks_pushfstring(l, "idx:%s"u8, HksPrintfArg.CStr(Hks.hks_tolstring(l, Hks.hks_index2adr(l, 2), out _))); return 1; },
              "test.index");
        Hks.hks_setfield(L, 2, "__index"u8);
        Hks.hks_setmetatable(L, Hks.L_top(L) - 16, Hks.L_top(L) - 8);
        Hks.hks_settop(L, 1);
        Hks.hks_getfield(L, 1, "foo"u8);
        Expect(Str(L, -1), "idx:foo", "__index function (gettable_event_outofline_tail)");
        Hks.hks_settop(L, 1);
        Hks.hks_pushlstring(L, "raw"u8);
        Hks.hks_setfield(L, 1, "foo"u8);                      // no __newindex: rawset
        Hks.hks_getfield(L, 1, "foo"u8);
        Expect(Str(L, -1), "raw", "raw hit wins over __index");
        Hks.hks_settop(L, 0);
        // __index table chain and a number key
        Hks.hks_createtable(L, 0, 0);                          // 1: base
        Hks.hks_pushnumber(L, 5);
        Hks.hks_setfield(L, 1, "five"u8);
        Hks.hks_pushnumber(L, 3);                              // base[3] = "three"
        Hks.hks_pushlstring(L, "three"u8);
        Hks.hks_settable_idx(L, 1);
        Hks.hks_createtable(L, 0, 0);                          // 2: derived
        Hks.hks_createtable(L, 0, 0);                          // 3: mt {__index = base}
        Hks.hks_pushvalue(L, 1);
        Hks.hks_setfield(L, 3, "__index"u8);
        Hks.hks_setmetatable(L, Hks.hks_index2adr(L, 2), Hks.hks_index2adr(L, 3));
        Hks.hks_getfield(L, 2, "five"u8);
        Expect(Num(L, -1), 5f, "__index table chain");
        HksObject derived = Hks.getobj(Hks.hks_index2adr(L, 2));
        HksObject viaNum = Hks.hks_gettable_num_table(L, derived.t, derived.v, 3f, 0, 0x20);
        Expect(viaNum.t == Hks.HKS_TSTRING ? Encoding.Latin1.GetString(Hks.hks_strbytes(viaNum.v)) : "?", "three",
               "number-key __index chain (006d72f0)");
        HksObject viaObj = Hks.hks_gettable_obj_table(L, derived.t, derived.v, HksObject.Number(4f), 0, 0x20);
        Expect(viaObj.t, 0u, "generic-key miss through the chain is {0, 0}");
        Hks.hks_settop(L, 0);
        // loop in gettable / settable (budget 0x20)
        PushC(L, l =>
        {
            Hks.hks_createtable(l, 0, 0);
            Hks.hks_pushvalue(l, -1);
            Hks.hks_setfield(l, -2, "__index"u8);
            Hks.hks_setmetatable(l, Hks.L_top(l) - 8, Hks.L_top(l) - 8);
            Hks.hks_getfield(l, -1, "missing"u8);
            return 0;
        }, "test.loopget");
        Expect(PCall(L, 0).Message, "loop in gettable\nstack traceback:\n\t[C]: in function 'test.loopget'", "loop in gettable");
        PushC(L, l =>
        {
            Hks.hks_createtable(l, 0, 0);
            Hks.hks_createtable(l, 0, 0);                    // the handler table has a metatable: the loop follows it
            Hks.hks_pushvalue(l, -1);
            Hks.hks_setfield(l, -2, "__newindex"u8);
            Hks.hks_setmetatable(l, Hks.L_top(l) - 8, Hks.L_top(l) - 8);
            Hks.hks_setmetatable(l, Hks.L_top(l) - 16, Hks.L_top(l) - 8);
            Hks.hks_pushnumber(l, 1);
            Hks.hks_setfield(l, 1, "k"u8);
            return 0;
        }, "test.loopset");
        Expect(PCall(L, 0).Message.Split('\n')[0], "loop in settable", "loop in settable");
        // __newindex function and __newindex table (rawset into a metatable-less handler)
        string newindexSeen = "";
        Hks.hks_createtable(L, 0, 0);                          // 1: t
        Hks.hks_createtable(L, 0, 0);                          // 2: mt
        PushC(L, l => { newindexSeen = Str(l, 2) + "=" + Str(l, 3); return 0; }, "test.newindex");
        Hks.hks_setfield(L, 2, "__newindex"u8);
        Hks.hks_setmetatable(L, Hks.hks_index2adr(L, 1), Hks.hks_index2adr(L, 2));
        Hks.hks_pushnumber(L, 9);
        Hks.hks_setfield(L, 1, "nk"u8);
        Expect(newindexSeen, "nk=9", "__newindex function (settable_event_outofline)");
        Hks.hks_createtable(L, 0, 0);                          // 3: sink (no metatable)
        Hks.hks_pushvalue(L, 3);
        Hks.hks_setfield(L, 2, "__newindex"u8);
        Hks.hks_pushnumber(L, 4);
        Hks.hks_setfield(L, 1, "sk"u8);
        Hks.hks_getfield(L, 3, "sk"u8);
        Expect(Num(L, -1), 4f, "__newindex table without metatable is rawset into");
        Hks.hks_pushlstring(L, "sk"u8);
        Hks.hks_rawget(L, Hks.getobj(Hks.hks_index2adr(L, 1)), Hks.getobj(Hks.L_top(L) - 8), out var rawsk);
        Expect(rawsk.t, 0u, "the original table stays empty");
        Hks.hks_settop(L, 0);
        // indexing a non-table
        PushC(L, l => { Hks.hks_pushnil(l); Hks.hks_getfield(l, -1, "x"u8); return 0; }, "test.indexnil");
        Expect(PCall(L, 0).Message.Split('\n')[0], "attempt to index a nil value", "attempt to index a nil value");
        PushC(L, l => { Hks.hks_pushnumber(l, 1); Hks.hks_pushnumber(l, 2); Hks.hks_setfield(l, -2, "x"u8); return 0; }, "test.newindexnum");
        Expect(PCall(L, 0).Message.Split('\n')[0], "attempt to index a number value", "settable on a number");
        // string metatable in the registry (per-type metatables, typeName[tag + 1] key)
        Hks.hks_pushlstring(L, "s"u8);
        Hks.hks_createtable(L, 0, 0);
        Hks.hks_createtable(L, 0, 0);
        Hks.hks_pushvalue(L, -1);
        Hks.hks_setfield(L, -3, "__index"u8);
        Hks.hks_pushnumber(L, 77);
        Hks.hks_setfield(L, -2, "len77"u8);
        Hks.hks_settop(L, -2);                                 // s, mt
        Hks.hks_setmetatable(L, Hks.hks_index2adr(L, 1), Hks.hks_index2adr(L, 2));
        Hks.hks_getfield(L, 1, "len77"u8);
        Expect(Num(L, -1), 77f, "string __index through the registry type metatable");
        Expect(Hks.hks_getmetatable_idx(L, 1), 1, "getmetatable of a string");
        Hks.hks_settop(L, 0);
        // arithmetic fallbacks
        HksObject sum = Hks.hks_arith_add(L, Hks.HKS_TNUMBER, BitConverter.SingleToUInt32Bits(1.5f), Hks.HKS_TSTRING,
                                          Hks.getobj(PushStr(L, "2")).v, 0);
        Expect((sum.t, sum.n), (Hks.HKS_TNUMBER, 3.5f), "arith add coerces a numeric string");
        Hks.hks_settop(L, 0);
        Expect(Hks.hks_fmod_retail(5.5f, 2f), 1.5f, "fmod 5.5 % 2");
        Expect(Hks.hks_fmod_retail(-5.5f, 2f), 0.5f, "fmod -5.5 % 2 (floor semantics)");
        Expect(Hks.hks_fmod_retail(5.5f, -2f), -0.5f, "fmod 5.5 % -2");
        Hks.hks_createtable(L, 0, 0);                          // 1: t with __add / __unm / __call / __lt
        Hks.hks_createtable(L, 0, 0);                          // 2: mt
        PushC(L, l => { Hks.hks_pushnumber(l, 42); return 1; }, "test.__add");
        Hks.hks_setfield(L, 2, "__add"u8);
        PushC(L, l => { Hks.hks_pushnumber(l, -7); return 1; }, "test.__unm");
        Hks.hks_setfield(L, 2, "__unm"u8);
        PushC(L, l => { Hks.hks_pushnumber(l, Num(l, 2) * 2); return 1; }, "test.__call");
        Hks.hks_setfield(L, 2, "__call"u8);
        PushC(L, l => { Hks.hks_pushboolean(l, 1); return 1; }, "test.__lt");
        Hks.hks_setfield(L, 2, "__lt"u8);
        Hks.hks_setmetatable(L, Hks.hks_index2adr(L, 1), Hks.hks_index2adr(L, 2));
        HksObject t1 = Hks.getobj(Hks.hks_index2adr(L, 1));
        HksObject add = Hks.hks_arith_add(L, Hks.HKS_TNUMBER, BitConverter.SingleToUInt32Bits(1), t1.t, t1.v, 0);
        Expect((add.t, add.n, Hks.hks_gettop(L)), (Hks.HKS_TNUMBER, 42f, 2), "__add from the second operand");
        HksObject unm = Hks.hks_arith_unm(L, t1.t, t1.v, t1.t, t1.v, 0);
        Expect(unm.n, -7f, "__unm");
        HksObject negated = Hks.hks_arith_unm(L, Hks.HKS_TNUMBER, BitConverter.SingleToUInt32Bits(2.5f),
                                              Hks.HKS_TNUMBER, BitConverter.SingleToUInt32Bits(2.5f), 0);
        Expect(negated.n, -2.5f, "unary minus of a number flips the sign bit");
        HksObject lt = Hks.Hks_ArithOpChecked(L, t1, t1, Hks.HKS_TM_LT, "<"u8);
        Expect(lt.t & 0xf, Hks.HKS_TCFUNCTION, "Hks_ArithOpChecked finds the shared __lt");
        Expect(Hks.hks_equal_tm(L, t1, HksObject.Number(1), Hks.HKS_TM_LT).t, 0u, "get_compTM of different types is nil");
        Hks.hks_pushvalue(L, 1);
        Hks.hks_pushnumber(L, 21);
        Expect(Hks.hksi_lua_pcall(L, 1, 1, 0), 0, "call of a table with __call (tryfuncTM)");
        Expect(Num(L, -1), 42f, "__call receives (self, 21)");
        Hks.hks_settop(L, 2);
        PushC(L, l =>
        {
            Hks.hks_arith_sub(l, Hks.HKS_TTABLE, Hks.getobj(Hks.hks_index2adr(l, 1)).v, Hks.HKS_TNUMBER, 0, 0);
            return 0;
        }, "test.sub");
        Hks.hks_createtable(L, 0, 0);
        Expect(PCall(L, 1).Message.Split('\n')[0], "operator - is not supported for table - number", "binary operator error");
        PushC(L, l => { Hks.hks_arith_unm(l, Hks.HKS_TBOOLEAN, 1, Hks.HKS_TBOOLEAN, 1, 0); return 0; }, "test.unmbool");
        Expect(PCall(L, 0).Message.Split('\n')[0], "operator - is not supported for - boolean", "unary operator error");
        PushC(L, l => { Hks.callBinaryHandler(l, HksObject.Nil, HksObject.Nil, Hks.HKS_TM_LEN, "#"u8, 0); return 0; }, "test.len");
        Expect(PCall(L, 0).Message.Split('\n')[0], "operator # is not supported for # nil", "__len error (event 10)");
        Hks.hks_settop(L, 0);

        // ---- tostring / objlen / topointer --------------------------------------------------------------------------
        Hks.hks_pushnil(L);
        Hks.hks_pushboolean(L, 0);
        Hks.hks_pushnumber(L, 1.5f);
        Hks.hks_createtable(L, 0, 0);
        string[] ts = new string[5];
        for (int i = 1; i <= 5; ++i)
        {
            Hks.hks_tostring_index(L, i);
            ts[i - 1] = Str(L, -1);
            Hks.hks_settop(L, -2);
        }
        uint tptr = Hks.hks_topointer(L, 4);
        Expect(ts[0], "nil", "tostring nil");
        Expect(ts[1], "false", "tostring false");
        Expect(ts[2], "1.5", "tostring 1.5");
        Expect(ts[3], $"table: {tptr:X8}", "tostring table (%p = 8 uppercase hex digits)");
        Expect(ts[4], "none", "tostring of an empty index");
        Check(tptr >= HksMemory.LuiMainBase && tptr < HksMemory.LuiMainBase + HksMemory.LuiMainSize, "the table lives in LUI_Main");
        Expect(Hks.hks_objlen(L, HksObject.Number(1.5f)), 3u, "objlen of a number = its %0.8g length");
        Expect(Hks.hks_objlen(L, Hks.getobj(PushStr(L, "hello"))), 5u, "objlen of a string");
        Hks.hks_settop(L, 0);

        // ---- auxiliary library -----------------------------------------------------------------------------------------
        Expect(Hks.hks_luaL_newmetatable(L, "TestMeta"u8), 1, "newmetatable creates");
        Expect(Hks.hks_luaL_newmetatable(L, "TestMeta"u8), 0, "newmetatable finds");
        Expect(Hks.hks_gettop(L), 2, "newmetatable leaves the table");
        Expect(Hks.getobj(Hks.hks_index2adr(L, 1)).v, Hks.getobj(Hks.hks_index2adr(L, 2)).v, "same metatable");
        Hks.hks_pushlstring(L, "field"u8);
        Hks.hks_setfield(L, 1, "mf"u8);
        Hks.hks_createtable(L, 0, 0);
        Hks.hks_setmetatable(L, Hks.L_top(L) - 8, Hks.hks_index2adr(L, 1));
        Expect(Hks.hks_luaL_getmetafield(L, 3, "mf"u8), 1, "getmetafield found");
        Expect(Str(L, -1), "field", "getmetafield value");
        Expect(Hks.hks_luaL_getmetafield(L, 3, "nope"u8), 0, "getmetafield missing");
        Hks.hks_settop(L, 0);
        Expect(Hks.hks_luaL_findtable(L, Hks.HKS_GLOBALSINDEX, "a.b.c"u8, 0), -1, "findtable creates a.b.c");
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "a"u8);
        Hks.hks_getfield(L, -1, "b"u8);
        Hks.hks_getfield(L, -1, "c"u8);
        Expect((Hks.hks_lua_type(L, -1), Hks.getobj(Hks.hks_index2adr(L, -1)).v, Hks.hks_gettop(L)),
               ((int)Hks.HKS_TTABLE, Hks.getobj(Hks.hks_index2adr(L, 1)).v, 4), "findtable left a.b.c on the stack");
        Hks.hks_settop(L, 0);
        Hks.hks_pushnumber(L, 1);
        Hks.hks_setfield(L, Hks.HKS_GLOBALSINDEX, "num"u8);
        Expect(Hks.hks_luaL_findtable(L, Hks.HKS_GLOBALSINDEX, "num.x"u8, 0), 0, "findtable stops at a non-table (offset of 'num')");
        Expect(Hks.hks_gettop(L), 0, "findtable pops on a non-table");
        uint libFn = nextFunctionAddress_++;
        HksNatives.Register(libFn, l => { Hks.hks_pushnumber(l, 5); return 1; }, "testlib.five");
        Hks.hks_luaL_register(L, "testlib"u8.ToArray(), [new hks_luaL_Reg("five"u8.ToArray(), libFn)]);
        Expect(Hks.hks_gettop(L), 1, "luaL_register leaves the library table");
        Hks.hks_getfield(L, Hks.HKS_GLOBALSINDEX, "testlib"u8);
        Hks.hks_getfield(L, -1, "five"u8);
        uint fiveCl = Hks.getobj(Hks.L_top(L) - 8).v;
        string debugName = Encoding.Latin1.GetString(Hks.hks_strbytes(m.U32(fiveCl + HL.HksCClosure.debugName)));
        Expect(debugName, "testlib.five", "openlib debug name \"<lib>.<fn>\"");
        Expect((Hks.hksi_lua_pcall(L, 0, 1, 0), Num(L, -1)), (0, 5f), "library function callable");
        Hks.hks_settop(L, 0);
        Hks.hks_luaL_findtable(L, Hks.HKS_REGISTRYINDEX, "_LOADED"u8, 1);
        Hks.hks_getfield(L, -1, "testlib"u8);
        Expect(Hks.hks_lua_type(L, -1), (int)Hks.HKS_TTABLE, "_LOADED.testlib registered");
        Hks.hks_settop(L, 0);
        PushC(L, l =>
        {
            uint fn2 = nextFunctionAddress_++;
            HksNatives.Register(fn2, _ => 0, "x");
            Hks.hks_luaL_register(l, "num"u8.ToArray(), [new hks_luaL_Reg("x"u8.ToArray(), fn2)]);
            return 0;
        }, "test.conflict");
        Expect(PCall(L, 0).Message.Split('\n')[0], "name conflict for module 'num'", "openlib name conflict");

        // ---- lua_getstack / lua_getinfo on C frames -----------------------------------------------------------------------
        string info = "";
        PushC(L, l =>
        {
            uint mark = Hks.CStackMark();
            uint ar = Hks.CStackAlloc(HL.hks_Debug.Size);
            var mm = Hks.M;
            int got = Hks.hks_lua_getstack(l, 0, ar);
            Hks.hksi_lua_getinfo(l, "nSlu"u8, ar);
            info = $"{got} {mm.I32(ar + HL.hks_Debug.i_ci)} {Encoding.Latin1.GetString(mm.CString(mm.U32(ar + HL.hks_Debug.what)))} " +
                   $"{Encoding.Latin1.GetString(mm.CString(mm.U32(ar + HL.hks_Debug.source)))} " +
                   $"{Encoding.Latin1.GetString(mm.CString(ar + HL.hks_Debug.short_src))} {mm.I32(ar + HL.hks_Debug.currentline)} " +
                   $"{Encoding.Latin1.GetString(mm.CString(mm.U32(ar + HL.hks_Debug.name)))} " +
                   $"[{Encoding.Latin1.GetString(mm.CString(mm.U32(ar + HL.hks_Debug.namewhat)))}] {mm.I32(ar + HL.hks_Debug.nups)} " +
                   $"{Hks.hks_lua_getstack(l, 1, ar)}";
            Hks.CStackRelease(mark);
            return 0;
        }, "test.info", 0);
        Expect(PCall(L, 0).Status, 0, "getinfo probe runs");
        Expect(info, "1 0 C =[C] [C] -1 test.info [] 0 0", "getstack(0)/getinfo(\"nSlu\") of a C frame; getstack(1) is empty");

        Expect(m.U32(L + HL.lua_State.errorJmp), 0u, "no protected call left linked");
        Console.WriteLine($"{checks_} checks");
        Console.WriteLine(failures_ == 0 ? "HKS API PASSED" : $"HKS API FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }

    // Pushes a string and returns its stack slot address.
    static uint PushStr(uint L, string s)
    {
        Hks.hks_pushlstring(L, Encoding.Latin1.GetBytes(s));
        return Hks.L_top(L) - 8;
    }

    // =================================================================================================================
    // load
    // =================================================================================================================

    static byte[] readerChunk_ = [];
    static bool readerServed_;

    // As hks_RawFileReader 005d1440: the RawFile buffer once, then 0.
    static uint TestChunkReader(uint L, uint ud, out uint size)
    {
        if (readerServed_)
        {
            size = 0;
            return 0;
        }
        readerServed_ = true;
        size = (uint)readerChunk_.Length;
        return size != 0 ? TestChunkBase : 0;
    }

    // As 006443f0: four bytes that decode as a zero debug-block size, every call.
    static uint TestDebugReader(uint L, uint ud, out uint size)
    {
        size = 4;
        return TestZeroWord;
    }

    sealed record Chunk(string Zone, string Name, byte[] Bytes);

    // hksi_lua_load of one chunk the way hksL_loadfile_FastFile 005822c0 calls it ("@<file>" chunk name,
    // &g->compilerSettings, the RawFile reader and the debug reader).
    static int LoadChunk(TestVm vm, Chunk chunk)
    {
        var m = vm.Memory;
        uint L = vm.L;
        m.Map(TestChunkBase, (uint)chunk.Bytes.Length, "hksapi test chunk");
        m.Write(TestChunkBase, chunk.Bytes);
        readerChunk_ = chunk.Bytes;
        readerServed_ = false;
        try
        {
            uint chunkname = Hks.hks_pushfstring(L, "@%s"u8, HksPrintfArg.Str(Encoding.Latin1.GetBytes(chunk.Name)));
            int status = Hks.hksi_lua_load(L, Hks.L_G(L) + (uint)HL.global_State.compilerSettings, TestChunkReaderAddress, 0,
                                           TestDebugReaderAddress, 0, chunkname);
            // hksL_loadfile_FastFile removes the name below the result (the 005822c0 memmove).
            Hks.hks_remove(L, -2);
            return status;
        }
        finally
        {
            m.Unmap(TestChunkBase);
        }
    }

    static int Load(string install)
    {
        failures_ = 0;
        checks_ = 0;
        string language = TestInstall.Language(install);
        var chunks = new List<Chunk>();
        using (var database = new XAssetDatabase(install, language))
        {
            database.LoadMpStartupZones();
            database.LoadMpFrontEnd();
            foreach (string zoneName in (string[])["patch_mp", "patch_ui_mp"])
            {
                var zone = database.Zone(zoneName) ?? throw new InvalidOperationException($"{zoneName} is not loaded");
                foreach (var asset in zone.OfType(XAssetType.RawFile))
                {
                    string name = zone.String(zone.U32(asset.Header + L.RawFile.name));
                    if (!name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        continue;
                    int len = zone.I32(asset.Header + L.RawFile.len);
                    uint buffer = zone.U32(asset.Header + L.RawFile.buffer);
                    chunks.Add(new Chunk(zoneName, name, zone.Bytes(buffer, len).ToArray()));
                }
            }
        }
        Console.WriteLine($"{chunks.Count} UI Lua RawFiles");

        TestVm? vm = null;
        int loaded = 0;
        try
        {
            foreach (var chunk in chunks)
            {
                if (vm == null || vm.HeapInUse > 0x300000)
                {
                    vm?.Dispose();
                    vm = new TestVm();
                }
                uint L = vm.L;
                int topBefore = Hks.hks_gettop(L);
                int status = LoadChunk(vm, chunk);
                string err = status != 0 ? Str(L, -1) : "";
                bool ok = status == 0 && Hks.hks_gettop(L) == topBefore + 1 && Hks.hks_lua_type(L, -1) == (int)Hks.HKS_TIFUNCTION;
                Check(ok, $"{chunk.Zone}/{chunk.Name}: status {status} {err}");
                if (ok)
                    ++loaded;
                Expect(vm.Memory.U32(Hks.L_G(L) + HL.global_State.loadStateList), 0u, $"{chunk.Name}: load state unlinked");
                Hks.hks_settop(L, topBefore);
            }
        }
        finally
        {
            vm?.Dispose();
        }
        Console.WriteLine($"{loaded}/{chunks.Count} loaded through hksi_lua_load");
        Expect(chunks.Count, 479, "UI Lua chunks in patch_mp + patch_ui_mp");

        // LUI.LUI (ui/lui/lui.lua) run with no libraries opened: it must fail inside Lua, and the message must carry the
        // retail where() prefix of a stripped chunk: "<T6 hash, %u>:<instruction index>: " (00962cf7 / 00962c5e).
        var lui = chunks.FirstOrDefault(c => c.Zone == "patch_mp" && c.Name.Equals("ui/lui/lui.lua", StringComparison.OrdinalIgnoreCase));
        Check(lui != null, "patch_mp ui/lui/lui.lua present");
        if (lui != null)
        {
            using var v = new TestVm();
            uint L = v.L;
            Expect(LoadChunk(v, lui), 0, "load ui/lui/lui.lua");
            uint cl = Hks.getobj(Hks.L_top(L) - 8).v;
            uint hash = v.Memory.U32(v.Memory.U32(cl + HL.HksLClosure.p) + HL.HksProto.hash);
            var r = PCall(L, 0);
            Console.WriteLine($"LUI.LUI without libraries: status {r.Status}: {r.Message.Replace("\n", "\\n").Replace("\t", "\\t")}");
            Expect(r.Status, Hks.HKS_ERRRUN, "LUI.LUI without libraries fails with -100");
            var match = Regex.Match(r.Message, @"^(\d+):(\d+): ");
            Check(match.Success, "error message starts with \"<hash>:<pc>: \"");
            if (match.Success)
                Expect(match.Groups[1].Value, hash.ToString(), "where() names the main proto's hash in decimal");
            Check(r.Message.Contains("\nstack traceback:\n\t" + hash + ":"), "traceback frame names the proto hash");
            Expect(Hks.hks_gettop(L), 0, "stack restored");
        }

        Console.WriteLine($"{checks_} checks");
        Console.WriteLine(failures_ == 0 ? "HKS API LOAD PASSED" : $"HKS API LOAD FAILED ({failures_})");
        return failures_ == 0 ? 0 : 1;
    }
}
