using System.Text;
using T6.Content;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;

/// <summary>
/// T6ContentTests lui-core: checks of the LUI core port (Source/T6Content/Lui: LuiInit, LuiGlobals, LuiPool,
/// LuiElement*, the transcription of the reference's lui_pc/lui_init.cpp, lui_globals.cpp, lui_pool.cpp,
/// lui_element*.cpp).
///   lui-core &lt;install&gt; [--log]
///       Boots the retail client zone set (startup zones, then the front end), creates one LUI VM and runs the real
///       LUI::LUI_Init (t6mp 005501e0) as LUI_CoD_Init calls it (a fixed heap over LUI_Main): pools, the VM settings,
///       openlibs, the weak table, the 15 globals, require "LUI.LUI", LUI_InitLuaStructures. Then, from Lua (every
///       call goes through the VM's gettable / pcall): LUI.UIElement.new() elements, the tree methods (addElement,
///       getParent, getFirstChild / getNextSibling, getNumChildren, removeElement, removeAllChildren), the setters
///       (setLeftRight, setTopBottom, setRGB, setAlpha, setPriority ordering), the C globals (Rotate / Zoom /
///       UndoLastTransformation, RegisterMaterial, RegisterFont, RegisterOpenedMenu / UnregisterOpenedMenu), and the
///       pool release through __gc after three full collections. Every failed check prints FAIL and exits 1.
///       LUI_Error is retail (lui_error_report TRUE): a Lua error ends the run with the Com_Error and the error text.
/// The host plays LUI_CoD_Init's part (white material and default font at 03426370 / 03426540, LUI_alloc handing
/// out LUI_Main) with test addresses outside the t6mp image; nothing of LUI_CoD is run.
/// </summary>
internal static class LuiCoreCommand
{
    static int failures_;
    static bool log_;

    // Host-only function address (outside the t6mp image): the LUI_alloc stand-in (LUI_alloc 0096e110 is LuiCod's).
    const uint TestLuiMainAllocAddress = 0xf0000401;

    // LUI_CoD.obj data LUI core reads (LuiCod maps them in the product; the test maps them here).
    const uint LuiCodDataBase = 0x03426370;
    const uint LuiCodDataEnd = 0x03426560;

    public static int Run(string[] args)
    {
        var positional = new List<string>();
        foreach (string a in args)
        {
            if (a == "--log")
                log_ = true;
            else
                positional.Add(a);
        }
        if (positional.Count != 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests lui-core <install> [--log]");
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
        Console.WriteLine($"zones: {database.Zones.Count}, front end loaded: {database.IsFrontEndLoaded}");

        var vm = new HksVm(new HksMemory());
        if (log_)
            vm.LogSink = text => Console.Write($"[hks] {text}");
        Lui.Assets = new TestAssets(database);
        // The dvar system (LuiCod's Dvars): the LUI core dvars at their retail registrations (Dvars.Registrations.cs)
        // and the engine dvars LUI part 2 reads.
        var dvars = new Dvars();
        using var dvarScope = dvars.Enter();
        dvars.Dvar_RegisterBool("lui_error_report"u8, true, 0x20000, "Enable LUI error reporting");
        dvars.Dvar_RegisterInt("lui_error_report_delay"u8, 1000, 0, 0x7fffffff, 0x20000, "");
        Lui.LUI_RegisterPart2EngineDvars(dvars);
        Lui.Engine = new TestEngine(dvars);
        Lui.ErrorSink = (message, text) => Console.WriteLine($"LUI_Error: {message}: {text ?? "(no error string)"}");
        using (vm.Enter())
        {
            try
            {
                RunChecks(vm, ui, database);
            }
            catch (LuiComErrorException e)
            {
                Console.WriteLine($"FAIL {e.Message}");
                failures_++;
            }
        }
        Console.WriteLine(failures_ == 0 ? "LUI CORE PASSED" : $"LUI CORE FAILED ({failures_} failures)");
        return failures_ == 0 ? 0 : 1;
    }

    static void Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
        if (!ok)
            failures_++;
    }

    static uint TestLuiMainAlloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        if (nsize == 0)
            return 0;
        if (ptr != 0 || nsize != HksMemory.LuiMainSize || mem.IsMapped(HksMemory.LuiMainBase, 1))
            return 0;
        mem.Map(HksMemory.LuiMainBase, HksMemory.LuiMainSize, "LUI_Main");
        return HksMemory.LuiMainBase;
    }

    static void RunChecks(HksVm vm, T6UiAssets ui, XAssetDatabase database)
    {
        var m = vm.Memory;
        HksNatives.RegisterAlloc(TestLuiMainAllocAddress, TestLuiMainAlloc, "test LUI_alloc");
        hks_bindRawFileSource(m, new TestRawFiles(ui));

        // LUI_CoD_Init (006bbf80) before LUI_Init: the white material and the default font.
        m.Map(LuiCodDataBase, LuiCodDataEnd - LuiCodDataBase, "test: LUI_CoD.obj data 03426370");
        uint white = Lui.LUI_Material_RegisterHandle_desc("white"u8);
        uint font = Lui.R_RegisterFont("fonts/720/smallFont"u8, 3);
        m.W32(Lui.T6_LUI_CoD_whiteMaterial_desc, white);
        m.W32(Lui.T6_LUI_CoD_defaultFont_desc, font);
        Check(white != 0 && font != 0, $"white material 0x{white:X8}, default font 0x{font:X8}");

        Lui.LUI_Init(TestLuiMainAllocAddress, 0, 0);
        uint L = Lui.LUI_luaVM;
        Check(L != 0 && Lui.LUI_initialized == 1, $"LUI_Init: luaVM 0x{L:X8}, initialized {Lui.LUI_initialized}");
        Check(Lui.LUI_weakRefTable > 0, $"weak element table registry ref {Lui.LUI_weakRefTable}");
        foreach (string name in (string[])["ConstructLUIElement", "DebugPrint", "print", "Rotate", "Zoom",
                     "UndoLastTransformation", "RegisterMaterial", "RegisterFont", "RegisterOpenedMenu",
                     "UnregisterOpenedMenu", "ProjectRootCoordinate", "GetTextDimensions", "DrawRectangle", "DrawText",
                     "UseStencil"])
        {
            hks_getfield(L, HKS_GLOBALSINDEX, Encoding.ASCII.GetBytes(name));
            Check((m.U32(L_top(L) - 8) & 0xf) == HKS_TCFUNCTION, $"global {name} is a C function");
            L_settop(L, L_top(L) - 8);
        }
        hks_getfield(L, HKS_GLOBALSINDEX, "LUI"u8);
        Check((m.U32(L_top(L) - 8) & 0xf) == HKS_TTABLE, "require \"LUI.LUI\" defined the global LUI table");
        L_settop(L, L_top(L) - 8);
        int methods = CountUIElementMethods(L);
        Check(methods == 131, $"LUI.UIElement metatable __index holds {methods} C methods (00c8dba0: 131)");

        ElementTree(L);
        Globals(L);

        // Drop every reference and collect: the __gc handlers release the pool slots.
        int before = Lui.LUI_elementCount;
        hks_settop(L, 0);
        for (int i = 0; i < 3; ++i)
            hks_lua_gc(L, 2, 0);
        Console.WriteLine($"elements alive: {before} before the collections, {Lui.LUI_elementCount} after");
        Check(Lui.LUI_elementCount < before, "UIElement __gc (0096d2d0) released elements");
    }

    // The number of C functions in getmetatable(LUI.UIElement).__index (hksH_next over the table).
    static int CountUIElementMethods(uint L)
    {
        var m = M;
        hks_getfield(L, HKS_GLOBALSINDEX, "LUI"u8);
        hks_getfield(L, -1, "UIElement"u8);
        hks_getmetatable_idx(L, -1);
        hks_getfield(L, -1, "__index"u8);
        uint o = L_top(L) - 8;
        int n = 0;
        if ((m.U32(o) & 0xf) == HKS_TTABLE)
        {
            uint t = m.U32(o + 4);
            uint mark = CStackMark();
            uint key = CStackAlloc(16);
            uint val = key + 8;
            setobj(key, HksObject.Nil);
            while (hksH_next(t, key, val))
                if ((m.U32(val) & 0xf) == HKS_TCFUNCTION)
                    n++;
            CStackRelease(mark);
        }
        hks_settop(L, -5);
        return n;
    }

    // ---- Lua call helpers (gettable / pcall through the VM) --------------------------------------------------------

    static readonly List<HksObject> anchors_ = [];

    static void PushValue(uint L, object? v)
    {
        switch (v)
        {
            case null: L_push(L, HksObject.Nil); break;
            case bool b: L_push(L, HksObject.Bool(b)); break;
            case float f: L_push(L, HksObject.Number(f)); break;
            case int i: L_push(L, HksObject.Number(i)); break;
            case string s: hks_pushlstring(L, Encoding.Latin1.GetBytes(s)); break;
            case HksObject o: L_push(L, o); break;
            default: throw new ArgumentException($"unsupported argument {v}");
        }
    }

    // Calls fn(args...) under pcall and returns its results (nresults = results). Fails the run on a Lua error.
    static HksObject[] Call(uint L, HksObject fn, int results, params object?[] args)
    {
        uint baseTop = L_top(L);
        L_push(L, fn);
        foreach (var a in args)
            PushValue(L, a);
        int status = hksi_lua_pcall(L, args.Length, results, 0);
        if (status != 0)
        {
            uint msg = hks_tolstring(L, L_top(L) - 8, out _);
            throw new InvalidOperationException($"Lua error (status {status}): " +
                (msg != 0 ? Encoding.Latin1.GetString(M.CString(msg)) : "(no message)"));
        }
        var r = new HksObject[results];
        for (int i = 0; i < results; ++i)
            r[i] = getobj(baseTop + (uint)i * 8);
        L_settop(L, baseTop);
        return r;
    }

    // obj[name] through the VM's gettable (metatable __index chain included).
    static HksObject Get(uint L, HksObject obj, string name)
    {
        L_push(L, obj);
        hks_getfield(L, -1, Encoding.Latin1.GetBytes(name));
        var r = getobj(L_top(L) - 8);
        L_settop(L, L_top(L) - 16);
        return r;
    }

    // obj:name(args...)
    static HksObject[] Method(uint L, HksObject obj, string name, int results, params object?[] args)
    {
        var fn = Get(L, obj, name);
        return Call(L, fn, results, [obj, .. args]);
    }

    static HksObject Global(uint L, string name)
    {
        hks_getfield(L, HKS_GLOBALSINDEX, Encoding.Latin1.GetBytes(name));
        var r = getobj(L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return r;
    }

    // The LUIElement behind an element userdata (LUI_ToElement on a pushed copy).
    static uint ElementOf(uint L, HksObject ud)
    {
        L_push(L, ud);
        uint e = Lui.LUI_ToElement(L, -1);
        L_settop(L, L_top(L) - 8);
        return e;
    }

    // Keeps a value alive across collections (an array slot of a registry-anchored table would do the same; the
    // test keeps them on the VM stack below its working area).
    static HksObject Anchor(uint L, HksObject o)
    {
        anchors_.Add(o);
        L_push(L, o);
        return o;
    }

    // ---- element tree ------------------------------------------------------------------------------------------------

    static void ElementTree(uint L)
    {
        var m = M;
        var uiElement = Get(L, Global(L, "LUI"), "UIElement");
        var newFn = Get(L, uiElement, "new");
        Check((newFn.t & 0xf) == HKS_TFUNCTION || (newFn.t & 0xf) == HKS_TIFUNCTION || (newFn.t & 0xf) == HKS_TCFUNCTION,
              "LUI.UIElement.new is a function");
        int count0 = Lui.LUI_elementCount;
        var root = Anchor(L, Call(L, newFn, 1)[0]);
        var a = Anchor(L, Call(L, newFn, 1)[0]);
        var b = Anchor(L, Call(L, newFn, 1)[0]);
        var c = Anchor(L, Call(L, newFn, 1)[0]);
        Check((root.t & 0xf) == HKS_TUSERDATA, "LUI.UIElement.new() returned a userdata");
        Check(Lui.LUI_elementCount == count0 + 4, $"ConstructLUIElement counted 4 elements ({Lui.LUI_elementCount - count0})");
        uint eRoot = ElementOf(L, root), eA = ElementOf(L, a), eB = ElementOf(L, b), eC = ElementOf(L, c);
        Check(eRoot != 0 && eA != 0 && eB != 0 && eC != 0, $"LUI_ToElement: 0x{eRoot:X8} 0x{eA:X8} 0x{eB:X8} 0x{eC:X8}");
        uint pool = Lui.T6_LUI_elementPool;
        Check(eRoot >= pool && eRoot < pool + 0xc00 * 0x148 && (eRoot - pool) % 0x148 == 0, "elements live in LUI_elementPool (03271560, stride 0x148)");
        Check(m.U32(eA + HL.LUIElement.material) == Lui.LUI_CoD_whiteMaterial_desc
              && m.U32(eA + HL.LUIElement.font) == Lui.LUI_CoD_defaultFont_desc
              && m.F32(eA + HL.LUIElement.alpha) == 1.0f && m.I32(eA + HL.LUIElement.raw010) == -1,
              "construct defaults: white material, default font, alpha 1, ui3DWindow -1");

        // Priorities: b (5) must sort after a (0), c (-1) before both.
        Method(L, b, "setPriority", 0, 5);
        Method(L, c, "setPriority", 0, -1);
        Method(L, root, "addElement", 0, a);
        Method(L, root, "addElement", 0, b);
        Method(L, root, "addElement", 0, c);
        var n = Method(L, root, "getNumChildren", 1);
        Check(n[0].t == HKS_TNUMBER && n[0].n == 3.0f, $"getNumChildren = {n[0].n}");
        var first = Method(L, root, "getFirstChild", 1)[0];
        var second = Method(L, first, "getNextSibling", 1)[0];
        var third = Method(L, second, "getNextSibling", 1)[0];
        Check(ElementOf(L, first) == eC && ElementOf(L, second) == eA && ElementOf(L, third) == eB,
              "addElementToC keeps the children sorted by priority (c -1, a 0, b 5)");
        var parent = Method(L, a, "getParent", 1)[0];
        Check(parent.t == root.t && parent.v == root.v, "getParent returns the same userdata (weak table round trip)");
        Check(m.U32(eA + HL.LUIElement.parent) == eRoot && m.I32(eA + HL.LUIElement.parentReference) > 0,
              $"C links: a.parent = root, a.parentReference = {m.I32(eA + HL.LUIElement.parentReference)}");

        // Setters (no running animation: they write the element itself).
        Method(L, a, "setLeftRight", 0, true, false, 10.0f, 110.0f);
        Method(L, a, "setTopBottom", 0, false, true, -20.0f, 30.0f);
        Method(L, a, "setRGB", 0, 0.25f, 0.5f, 0.75f);
        Method(L, a, "setAlpha", 0, 0.5f);
        Check(m.F32(eA + HL.LUIElement.left) == 10.0f && m.F32(eA + HL.LUIElement.right) == 110.0f
              && m.F32(eA + HL.LUIElement.top) == -20.0f && m.F32(eA + HL.LUIElement.bottom) == 30.0f,
              "setLeftRight / setTopBottom wrote the bounds");
        Check((m.U32(eA + HL.LUIElement.anchors) & 0xf) == 0x9, $"anchors = 0x{m.U32(eA + HL.LUIElement.anchors) & 0xf:X} (left + bottom)");
        Check(m.F32(eA + HL.LUIElement.red) == 0.25f && m.F32(eA + HL.LUIElement.green) == 0.5f
              && m.F32(eA + HL.LUIElement.blue) == 0.75f && m.F32(eA + HL.LUIElement.alpha) == 0.5f, "setRGB / setAlpha");
        var rect = Method(L, a, "getLocalRect", 4);
        Check(rect[0].n == 10.0f && rect[1].n == -20.0f && rect[2].n == 110.0f && rect[3].n == 30.0f, "getLocalRect");

        // removeElement / removeAllChildren.
        Method(L, root, "removeElement", 0, a);
        n = Method(L, root, "getNumChildren", 1);
        Check(n[0].n == 2.0f && m.U32(eA + HL.LUIElement.parent) == 0 && m.I32(eA + HL.LUIElement.parentReference) == -2,
              "removeElement unlinked a and dropped its strong reference");
        Method(L, root, "removeAllChildren", 0);
        n = Method(L, root, "getNumChildren", 1);
        Check(n[0].n == 0.0f && m.U32(eRoot + HL.LUIElement.firstChild) == 0, "removeAllChildren");
    }

    // ---- the C globals -----------------------------------------------------------------------------------------------

    static void Globals(uint L)
    {
        var m = M;
        int depth = Lui.LUI_matrixDepth;
        Call(L, Global(L, "Rotate"), 0, 90.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f);
        var mr = Lui.Mat(Lui.LUI_matrixStack(Lui.LUI_matrixDepth)).ToArray();
        Call(L, Global(L, "Zoom"), 0, 5.0f);
        Check(Lui.LUI_matrixDepth == depth + 2, $"Rotate / Zoom pushed two matrix levels ({Lui.LUI_matrixDepth})");
        var mz = Lui.Mat(Lui.LUI_matrixStack(Lui.LUI_matrixDepth));
        // LUI_Matrix_Multiply(R, T(0, 0, -5)) row 2, column 3 in t6mp's operand order.
        float expected = mr[9] * 0.0f + mr[8] * 0.0f + mr[10] * -5.0f + mr[11] * 1.0f;
        Check(mz[11] == expected && mz[3] == mr[3], $"Zoom(5) = R * T(0, 0, -5): m[11] = {mz[11]} (R m[10] = {mr[10]})");
        Call(L, Global(L, "UndoLastTransformation"), 0);
        Call(L, Global(L, "UndoLastTransformation"), 0);
        Check(Lui.LUI_matrixDepth == depth, "UndoLastTransformation popped both levels");

        var mat = Call(L, Global(L, "RegisterMaterial"), 1, "white")[0];
        Check(mat.t == HKS_TLIGHTUSERDATA && mat.v == Lui.LUI_CoD_whiteMaterial_desc, $"RegisterMaterial(\"white\") = 0x{mat.v:X8}");
        var fnt = Call(L, Global(L, "RegisterFont"), 1, "fonts/720/bigFont")[0];
        Check(fnt.t == HKS_TLIGHTUSERDATA && fnt.v != 0, $"RegisterFont(\"fonts/720/bigFont\") = 0x{fnt.v:X8}");

        var menu = Anchor(L, Call(L, Get(L, Get(L, Global(L, "LUI"), "UIElement"), "new"), 1)[0]);
        Call(L, Global(L, "RegisterOpenedMenu"), 0, menu, "TestMenu");
        uint rec = Lui.LUI_openedMenuData(0);
        Check(Encoding.Latin1.GetString(m.CString(rec)) == "TestMenu", "RegisterOpenedMenu recorded the name in slot 0");
        Call(L, Global(L, "UnregisterOpenedMenu"), 0, menu, "TestMenu");
        Check(m.U8(rec) == 0 && m.U32(rec + HL.LUIOpenedMenuData.handleIndex) == 0, "UnregisterOpenedMenu cleared slot 0");
    }

    // ---- seams -------------------------------------------------------------------------------------------------------

    sealed class TestAssets(XAssetDatabase db) : ILuiAssets
    {
        readonly XMemory mem_ = db.Memory;
        public uint DefaultMaterial => db.FindXAssetHeader(XAssetType.Material, "$default");
        public uint FindMaterial(ReadOnlySpan<byte> name) => db.FindXAssetHeader(XAssetType.Material, Encoding.Latin1.GetString(name));
        public uint FindFont(ReadOnlySpan<byte> name) => db.FindXAssetHeader(XAssetType.Font, Encoding.Latin1.GetString(name));
        public byte ZoneU8(uint address) => mem_.U8(address);
        public sbyte ZoneI8(uint address) => (sbyte)mem_.U8(address);
        public ushort ZoneU16(uint address) => mem_.U16(address);
        public int ZoneI32(uint address) => mem_.I32(address);
        public uint ZoneU32(uint address) => mem_.U32(address);
        public float ZoneF32(uint address) => mem_.F32(address);
        public ReadOnlySpan<byte> ZoneCString(uint address)
        {
            var tail = mem_.Tail(address);
            return tail[..tail.IndexOf((byte)0)];
        }
    }

    // The zone RawFiles the package loader reads (LUI_CoD_GetRawFile's DB_FindXAssetHeader(0x29)); lui_checksum_enabled
    // at its MP front-end default (!(sessionModeState & 0x10) = TRUE).
    sealed class TestRawFiles(T6UiAssets ui) : IHksRawFileSource
    {
        public byte[]? Find(string lowercasedPath) => ui.FindRawFile(lowercasedPath)?.Bytes;
        public bool ChecksumEnabled => true;
    }

    // Deterministic clock; dvars through the dvar system.
    sealed class TestEngine(Dvars dvars) : ILuiEngine
    {
        int now_;
        public int Sys_Milliseconds() => now_;
        public void Sys_Sleep(int milliseconds) => now_ += milliseconds;
        Dvar Find(ReadOnlySpan<byte> name) => dvars.Dvar_FindVar(name)
            ?? throw new InvalidOperationException($"test engine: dvar {Encoding.Latin1.GetString(name)} is not registered");
        public bool Dvar_GetBool(ReadOnlySpan<byte> name) => Dvars.Dvar_GetBool(Find(name));
        public int Dvar_GetInt(ReadOnlySpan<byte> name) => Dvars.Dvar_GetInt(Find(name));
        public bool G_ExitAfterConnectPaths() => false;
        public int Com_ControllerIndexes_GetPrimary() => 0;
        public int Com_ControllerIndex_GetLocalClientNum(int controllerIndex) => 0;
        public void dwRecordEventFormat(int controllerIndex, int eventType, string text) { }
    }
}
