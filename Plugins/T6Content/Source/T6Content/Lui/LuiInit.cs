using System.Runtime.InteropServices;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_init.cpp: LUI start-up (unit S7-INIT): LUI::LUI_Init (t6mp 005501e0), LUI_InitLuaStructures (0096d880),
// LUI_CreateWeakRefTable (0096ab20), the error / module-load / event helpers, the root functions (LUI_Resize
// 00430660, LUI_CreateRoot 006aa8f0, LUI_GetRootUserData 00969ce0, LUI_AddMenu 0050d4f0), and the few HKS C API entry
// points LUI needs that hks_pc does not transcribe (newuserdata, touserdata, luaL_ref / luaL_unref).
//
// Retail names are the Xbox 360 prototype's (LUI.obj), adopted only where the t6mp body matches the prototype body
// (the evidence is in each banner). Retail control flow and stack arithmetic are kept, including the places where
// retail writes L->top directly instead of calling an API function.
//
// The LUI globals are mapped at their t6mp addresses (Lui.cs, LUI_MapGlobals); LUI_CoD_whiteMaterial_desc /
// LUI_CoD_defaultFont_desc (03426370 / 03426540) are LUI_CoD.obj data owned by the LuiCod layer, read here through
// the two properties below.
// ============================================================================

internal static partial class Lui
{
    // t6mp addresses of the LUI_CoD.obj globals LUI core reads (defined and mapped by the LuiCod layer, S8-REG
    // lui_cod_init.cpp; set by LUI_CoD_Init 006bbf80 before LUI_Init).
    public const uint T6_LUI_CoD_whiteMaterial_desc = 0x03426370;   // 006bbfbd: 00734000("white", 3, 1, -1)
    public const uint T6_LUI_CoD_defaultFont_desc = 0x03426540;     // 006bc000

    /// <summary>LUI_CoD_whiteMaterial_desc (03426370, LUI_CoD.obj): read by ConstructLUIElement, setImage, DrawRectangle
    /// and the new animation states.</summary>
    public static uint LUI_CoD_whiteMaterial_desc => M.U32(T6_LUI_CoD_whiteMaterial_desc);

    /// <summary>LUI_CoD_defaultFont_desc (03426540, LUI_CoD.obj).</summary>
    public static uint LUI_CoD_defaultFont_desc => M.U32(T6_LUI_CoD_defaultFont_desc);

    // t6mp addresses of the functions LUI_Init stores by pointer.
    public const uint T6_LUI_Interface_HKSLog = 0x00909e90;          // = Hks.T6_hks_emptyLog (one bare-RET body)
    public const uint T6_LUI_Panic = 0x00461d60;

    // ===========================================================================
    // HKS C API entry points (descriptive Lua 5.1 names; hks_pc has no copy).
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 0044d700: lua_touserdata (desc). The index resolution is index2adr's, with two validity checks retail makes
    // here: a positive index at or beyond top and a negative index below base yield 0; index 0 yields 0. Full userdata
    // (tag 7) returns the payload (+0x10), light userdata (tag 2) the pointer.
    // ---------------------------------------------------------------------------
    public static uint hksi_lua_touserdata(uint L, int idx)
    {
        var m = M;
        uint o;
        if (idx < -9999)
        {
            o = hks_index2adr(L, idx);
        }
        else if (idx < 1)
        {
            if (idx >= 0)
                return 0;
            o = (uint)(L_top(L) + idx * HL.HksObject.Size);
            if (o < L_stackBase(L))
                return 0;
        }
        else
        {
            o = (uint)(L_stackBase(L) + (idx - 1) * HL.HksObject.Size);
            if (L_top(L) <= o)
                return 0;
        }
        uint tag = m.U32(o) & 0xf;
        if (tag == HKS_TUSERDATA)
            return m.U32(o + 4) + (uint)HL.HksUserData.Size;
        if (tag != HKS_TLIGHTUSERDATA)
            return 0;
        return m.U32(o + 4);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00471000 + 0059e2a0: lua_newuserdata (desc). 0059e2a0 allocates size + 0x10 bytes through hksi_luaM_malloc
    // 00413f10 (category 0x1b, which also writes the header word), clears the metatable, takes the environment of the
    // running function (the globals table outside any call; the same selection as hks_curenv) and links the block at
    // the head of g->udataList. 00471000 pushes it (tag 7) and, while the collector is finalizing (state 3 with a
    // userdata cursor at gc+0xd8) or sweeping strings (state 4), clears the mark bit so the new object survives the
    // running sweep. Returns the payload address.
    // ---------------------------------------------------------------------------
    public static uint hksi_lua_newuserdata(uint L, uint size)
    {
        uint g = L_G(L);
        uint u = hksM_alloc(L, size + 0x10, 0x1b);
        var m = M;
        m.W32(u + HL.HksUserData.gch, ((((size + 0x10) << 8) | 0x1b) * 4) | m.U32(g + HL.global_State.currentwhite));
        m.W32(u + HL.HksUserData.metatable, 0u);
        m.W32(u + HL.HksUserData.env, hks_curenv(L));
        m.W32(u + HL.HksUserData.next, m.U32(g + HL.global_State.udataList));
        m.W32(g + HL.global_State.udataList, u);
        L_push(L, HksObject.Of(HKS_TUSERDATA, u));
        uint gc = L_G(L) + HL.global_State.gc;
        int st = m.I32(gc + HL.HksGarbageCollector.state);
        if ((st == 3 && m.U32(gc + HL.HksGarbageCollector.udataPrev) != 0) || st == 4)
            m.W32(u + HL.HksUserData.gch, m.U32(u + HL.HksUserData.gch) & 0xfffffffeu);
        return u + (uint)HL.HksUserData.Size;
    }

    // t6mp 006b0fd0: {tag 4, hksS_intern(L, 0, s, len, hash)} (desc). The retail callers pass the precomputed string
    // hash.
    public static HksObject hksi_obj_newlstringhashed_desc(uint L, ReadOnlySpan<byte> s, uint hash) =>
        HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, s, hash));

    // t6mp 00643b10: t[n] = lightuserdata(p) through the array-part setter 0049dc70 (desc; the ENVIRONINDEX case writes
    // L->env first, as index2adr).
    static void hks_rawsetiLightUserdata(uint L, int t, int n, uint p)
    {
        uint o = hks_index2adr(L, t);
        hksH_setarrayvalue(M.U32(o + 4), L, (uint)n, HksObject.Of(HKS_TLIGHTUSERDATA, p));
    }

    // t6mp 005a5380: the light-userdata value of t[n] if n is inside the ARRAY part and tagged 2, else 0 (desc; the
    // hash part is not consulted).
    static uint hks_rawgetiLightUserdata(uint L, int t, int n)
    {
        var m = M;
        uint o = hks_index2adr(L, t);
        uint tbl = m.U32(o + 4);
        uint i = (uint)(n - 1);
        if (i < m.U32(tbl + HL.HksTable.sizearray))
        {
            uint slot = m.U32(tbl + HL.HksTable.array) + i * (uint)HL.HksObject.Size;
            if ((m.U32(slot) & 0xf) == HKS_TLIGHTUSERDATA)
                return m.U32(slot + 4);
        }
        return 0;
    }

    // t6mp 004ec0d0: objlen of the value at t, 0 for an invalid stack index (desc).
    static uint hks_objlenIdx(uint L, int t)
    {
        if (t < -9999)
            return hks_objlen(L, getobj(hks_index2adr(L, t)));
        if (t < 1)
        {
            uint o = (uint)(L_top(L) + t * HL.HksObject.Size);
            if (t < 0 && L_stackBase(L) <= o)
                return hks_objlen(L, getobj(o));
        }
        else
        {
            uint o = (uint)(L_stackBase(L) + (t - 1) * HL.HksObject.Size);
            if (o < L_top(L))
                return hks_objlen(L, getobj(o));
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005f66a0 (reached through the thunk 00421b20): luaL_ref (desc). HKS keeps the free-reference list in t[1]
    // as a light userdata:
    //   * nil on top: pop, return -1 (LUA_REFNIL);
    //   * t[1] (array slot 0) not a light userdata: t[1] = lightuserdata(0);
    //   * head = t[1] value; 0 = empty list -> ref = objlen(t) (004ec0d0); otherwise ref = head and t[1] = t[head + 1]
    //     (a relative index is made absolute first);
    //   * t[++ref] = top, pop (00647ee0).
    // The array-part read of t[1] happens even when the array part is empty; the value is then never used because the
    // tag reads as 0 (005f6732).
    // ---------------------------------------------------------------------------
    public static int hksi_luaL_ref(uint L, int t)
    {
        var m = M;
        uint top1 = L_top(L) - 8;
        if (L_stackBase(L) <= top1 && (m.U32(top1) & 0xf) == HKS_TNIL)
        {
            L_settop(L, top1);
            return -1;
        }
        uint tbl = m.U32(hks_index2adr(L, t) + 4);
        uint tag = 0;
        uint head = 0;
        if (m.U32(tbl + HL.HksTable.sizearray) != 0)
        {
            uint array = m.U32(tbl + HL.HksTable.array);
            tag = m.U32(array);
            head = m.U32(array + 4);
        }
        int @ref;
        if ((tag & 0xf) == HKS_TLIGHTUSERDATA)
        {
            @ref = (int)head;
        }
        else
        {
            @ref = 0;
            hks_rawsetiLightUserdata(L, t, 1, 0);
        }
        if (@ref == 0)
        {
            @ref = (int)hks_objlenIdx(L, t);
        }
        else
        {
            if ((uint)(t + 0x270f) <= 0x270f)
                t = t + 1 + (int)((L_top(L) - L_stackBase(L)) / HL.HksObject.Size);
            hks_rawsetiLightUserdata(L, t, 1, hks_rawgetiLightUserdata(L, t, @ref + 1));
        }
        @ref++;
        // 00647ee0: t[ref] = top; pop.
        hksH_setarrayvalue(M.U32(hks_index2adr(L, t) + 4), L, (uint)@ref, getobj(L_top(L) - 8));
        L_settop(L, L_top(L) - 8);
        return @ref;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00671c30: luaL_unref (desc): for ref >= 0, t[ref] = t[1] and t[1] = lightuserdata(ref - 1) (relative indices
    // made absolute first).
    // ---------------------------------------------------------------------------
    public static void hksi_luaL_unref(uint L, int t, int @ref)
    {
        if (@ref >= 0)
        {
            if (t < 1 && t > -10000)
                t = (int)((L_top(L) - L_stackBase(L)) / HL.HksObject.Size) + 1 + t;
            hks_rawsetiLightUserdata(L, t, @ref, hks_rawgetiLightUserdata(L, t, 1));
            hks_rawsetiLightUserdata(L, t, 1, (uint)(@ref - 1));
        }
    }

    // ===========================================================================
    // LUI
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 0063e670: LUI::LUI_Error (retail name: prototype LUI.obj 82905ae8 prints the message, ":\n", the error string
    // on top of the stack and "\n" through LUI_Interface_*, then pops it; the t6mp body does exactly that with
    // LUI_Interface_HKSLog). What follows is PC-only: with lui_error_report set (registered default TRUE) the error is
    // hashed (djb2 over every OTHER byte, signed chars), recorded through dwRecordEventFormat(primary controller, 0x31,
    // "%u,%s", hash % 100000, text), the thread spins for lui_error_report_delay ms, and the error becomes fatal:
    // Com_Error(ERR_FATAL, "\x14EXE_UI_ERROR\x15 %u", hash % 100000). The spin loop body calls 00603450(primary
    // controller) before each Sleep(100); 00603450 is a Demonware frame pump and is NOT called (Demonware is out of
    // scope, as in the reference), so the delay is a plain sleep. Everything else is retail.
    // The log lines pass the strings as the format (retail's empty logger never reads them); the port's logger gets
    // them through "%s" so a '%' in a Lua error cannot be misread. PORT ADDITION (contract: a real log sink for LUI
    // errors behind a flag): Lui.ErrorSink receives (message, text) before the report path; off by default.
    // ---------------------------------------------------------------------------
    public static void LUI_Error(ReadOnlySpan<byte> message, uint L)
    {
        uint errObj = L_top(L) - 8;
        uint text = errObj < L_stackBase(L) ? 0 : hks_tolstring(L, errObj, out _);
        LUI_Interface_HKSLog("%s"u8, HksPrintfArg.Str(message));
        LUI_Interface_HKSLog(":\n"u8);
        LUI_Interface_HKSLog("%s"u8, HksPrintfArg.CStr(text));
        LUI_Interface_HKSLog("\n"u8);
        ErrorSink?.Invoke(System.Text.Encoding.Latin1.GetString(message),
                          text != 0 ? System.Text.Encoding.Latin1.GetString(M.CString(text)) : null);
        L_settop(L, L_top(L) - 8);
        var engine = RequireEngine();
        if (engine.Dvar_GetBool("lui_error_report"u8))
        {
            Sys_EnterCriticalSection(CRITSECT_LUI_ERROR_REPORT);
            // strlen(text) on a NULL text faults in retail; M.CString(0) faults the same way (HksMemoryException).
            var bytes = M.CString(text);
            uint len = (uint)bytes.Length;
            uint hash = 0x1505;
            for (uint i = 0; i < len; i += 2)
                hash = hash * 0x21 + (uint)(int)(sbyte)bytes[(int)i];
            hash %= 100000;
            engine.dwRecordEventFormat(engine.Com_ControllerIndexes_GetPrimary(), 0x31,
                                       $"{hash},{System.Text.Encoding.Latin1.GetString(bytes)}");
            int start = Sys_Milliseconds();
            while (Sys_Milliseconds() < engine.Dvar_GetInt("lui_error_report_delay"u8) + start)
            {
                // 0063e760: 00603450(Com_ControllerIndexes_GetPrimary()) -- Demonware frame pump, out of scope.
                engine.Sys_Sleep(100);
            }
            Sys_LeaveCriticalSection(CRITSECT_LUI_ERROR_REPORT);
            Com_Error(ERR_FATAL, $"\x14EXE_UI_ERROR\x15 {hash}");
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00461d60: LUI::LUI_Panic (retail name: prototype 82905b88 is exactly LUI_Error("LUI Panic", L); return 0 --
    // so is t6mp).
    // ---------------------------------------------------------------------------
    public static int LUI_Panic(uint L)
    {
        LUI_Error("LUI Panic"u8, L);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004406d0: LUI::LUI_LoadLuaFile (retail name: prototype 82905bb8 -- critical section, `require` from the
    // globals, the module name or nil, lua_pcall(L, 1, 0, 0), LUI_Error("Failed to load file") on failure; t6mp
    // matches with CRITSECT_LUI 0x28 where the prototype uses 0x2a).
    // ---------------------------------------------------------------------------
    public static int LUI_LoadLuaFile(ReadOnlySpan<byte> module, uint L)
    {
        Sys_EnterCriticalSection(CRITSECT_LUI);
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "require"u8);
        var k = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, gt.t, gt.v, k.t, k.v);
        L_settop(L, L_top(L) - 8);
        L_push(L, r);
        LUI_PushStringOrNil(L, module);
        if (hksi_lua_pcall(L, 1, 0, 0) != 0)
        {
            LUI_Error("Failed to load file"u8, L);
            Sys_LeaveCriticalSection(CRITSECT_LUI);
            return 0;
        }
        Sys_LeaveCriticalSection(CRITSECT_LUI);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0059ace0: LUI::LUI_EndEvent (retail name: the prototype has LUI_EndEvent(int, L) 82907e28 -- pcall(2, 0, 0),
    // LUI_Error("Error processing event"), pop, count the event -- and LUI_EndEvent(L) 82907ec8, which calls it with 3
    // and leaves the LUI critical section. t6mp inlines the pair: pops 3 slots (0x18), increments 03271540, leaves
    // CRITSECT_LUI).
    // ---------------------------------------------------------------------------
    public static void LUI_EndEvent(uint L)
    {
        if (hksi_lua_pcall(L, 2, 0, 0) != 0)
            LUI_Error("Error processing event"u8, L);
        L_settop(L, L_top(L) - 0x18);
        LUI_eventCount = LUI_eventCount + 1;
        Sys_LeaveCriticalSection(CRITSECT_LUI);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006d39d0: LUI::LUI_SetTableInt (retail name, prototype 82907f38 / 8290e618: push the number, setfield(-2,
    // key)). The int is converted with cvtsi2ss.
    // ---------------------------------------------------------------------------
    public static void LUI_SetTableInt(ReadOnlySpan<byte> key, int value, uint L)
    {
        L_push(L, HksObject.Number(value));
        hks_setfield(L, -2, key);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00408540: LUI::LUI_BeginTable. Retail pushes the field key followed by a child table sized with the supplied
    // array/hash hints.
    // ---------------------------------------------------------------------------
    public static void LUI_BeginTable(ReadOnlySpan<byte> key, int arrayCount, int hashCount, uint L)
    {
        LUI_PushStringOrNil(L, key);
        hks_createtable(L, arrayCount, hashCount);
    }

    /// <summary>LUI::LUI_BeginTable with an integer key (t6zm 004f90e0): the number key, then a new table.</summary>
    public static void LUI_BeginTableIndexed(int key, uint L)
    {
        uint top = L_top(L);
        setobj(top, HksObject.Number(key));
        L_settop(L, top + 8);
        hks_createtable(L, 0, 0);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006d7540: LUI::LUI_SetTableInt(int key, int value, lua_State *L) (the integer-key overload).
    // ---------------------------------------------------------------------------
    public static void LUI_SetTableIntIndexed(int key, int value, uint L)
    {
        uint top = L_top(L);
        setobj(top, HksObject.Number(key));
        setobj(top + 8, HksObject.Number(value));
        L_settop(L, top + 16);
        hks_settable(L, getobj(top - 8), getobj(top), getobj(top + 8));
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------
    // t6mp 004ccfb0: LUI::LUI_EndTable. Retail assigns child table top[-1] to parent top[-3] at key top[-2], then leaves
    // the parent table on the stack.
    // ---------------------------------------------------------------------------
    public static void LUI_EndTable(uint L)
    {
        uint top = L_top(L);
        hks_settable(L, getobj(top - 24), getobj(top - 16), getobj(top - 8));
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0066afa0: LUI::LUI_SetTableString (retail name, prototype 82908058 / 8290e6a8): push the string (nil for
    // NULL), setfield(-2, key).
    // ---------------------------------------------------------------------------
    public static void LUI_SetTableString(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value, uint L)
    {
        LUI_PushStringOrNil(L, value);
        hks_setfield(L, -2, key);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0050d4f0: LUI::LUI_AddMenu (retail name, prototype 82911588: begin an "addmenu" event, set "menu", end the
    // event). t6mp adds the G_ExitAfterConnectPaths guard, the optional "controller" field and "immediate" = true. The
    // controller and immediate fields are written on LUI_luaVM (03271530), the rest on the L argument, exactly as
    // retail does.
    // ---------------------------------------------------------------------------
    public static void LUI_AddMenu(ReadOnlySpan<byte> rootName, ReadOnlySpan<byte> menuName, int controllerIndex, uint L)
    {
        if (RequireEngine().G_ExitAfterConnectPaths())
            return;
        if (LUI_BeginEvent(rootName, "addmenu"u8, L) == 0)
            return;
        if (controllerIndex != -1)
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableString("menu"u8, menuName, L);
        uint vm = LUI_luaVM;
        L_push(vm, HksObject.Bool(true));
        hks_setfield(vm, -2, "immediate"u8);
        LUI_EndEvent(L);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096ab20: LUI::LUI_CreateWeakRefTable (retail name, prototype 82905cb8: createtable(0, N), createtable(0, 0),
    // rawset "__mode" = "v", setmetatable, luaL_ref(REGISTRY); t6mp matches with N = 0xc00 and its own string hashes).
    // L arrives in ESI.
    // ---------------------------------------------------------------------------
    public static void LUI_CreateWeakRefTable(uint L)
    {
        hks_createtable(L, 0, 0xc00);
        hks_createtable(L, 0, 0);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "__mode"u8, 0x2b2c634e));
        L_push(L, hksi_obj_newlstringhashed_desc(L, "v"u8, 0x5d5d59d6));
        LUI_RawsetTop3(L);
        L_settop(L, L_top(L) - 16);
        if (L_stackBase(L) <= L_top(L) - 16)
        {
            // 00556de0: setmetatable(top-2, top-1) through 0068a4f0.
            hks_setmetatable(L, getobj(L_top(L) - 16), getobj(L_top(L) - 8));
            L_settop(L, L_top(L) - 8);
        }
        LUI_weakRefTable = hksi_luaL_ref(L, HKS_REGISTRYINDEX);
    }

    // 0063f5f0: rawset(t = top-3, key = top-2, value = top-1) through 005977e0 (lui_globals.cpp LUI_RawsetTop3).
    static void LUI_RawsetTop3(uint L)
    {
        uint top = L_top(L);
        hksH_set(M.U32(top - 24 + 4), L, getobj(top - 16), getobj(top - 8));
    }

    // ---------------------------------------------------------------------------
    // t6mp 009683f0: register an element in the weak table (desc; L in ESI, the element on the stack; the prototype
    // does this inline in its ConstructLUIElement). weak = registry[LUI_weakRefTable] (rawgeti through 005a3f50 /
    // 0054b8f0), then weak[lightuserdata(element)] = the userdata just below the stack top, through the full settable
    // 0045f060. No stack check.
    // ---------------------------------------------------------------------------
    public static void LUI_RegisterElementUserData_desc(uint L, uint element)
    {
        uint top = L_top(L);
        uint registry = M.U32(L_G(L) + HL.global_State.registry + 4);
        setobj(top, hksH_getint(registry, (uint)LUI_weakRefTable));
        setobj(top + 8, HksObject.Of(HKS_TLIGHTUSERDATA, element));
        L_settop(L, top + 16);
        setobj(top + 16, getobj(top - 8));
        L_settop(L, top + 24);
        hks_settable(L, getobj(top), getobj(top + 8), getobj(top + 16));
        L_settop(L, L_top(L) - 16);
        L_settop(L, L_top(L) - 8);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096d880: LUI::LUI_InitLuaStructures (retail name, prototype 8290f090; L in ESI). Methods of LUI.UIElement:
    // its metatable is a fresh table whose __index is a second fresh table holding the 131 C methods of 00c8dba0
    // (luaL_register with a NULL library name). Then the AnimationState metatable with __gc =
    // LUI_LuaCall_AnimationState_GC; its closure debug name is "LUI_LuaCall_AnimationState_GC" (00c0f6dc, no
    // parentheses, unlike the LUI_Init globals).
    // ---------------------------------------------------------------------------
    public static void LUI_InitLuaStructures(uint L)
    {
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "LUI"u8);
        var k = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, gt.t, gt.v, k.t, k.v);
        L_settop(L, L_top(L) - 8);
        L_push(L, r);
        HksObject lui = getobj(L_top(L) - 8);
        hks_pushlstring(L, "UIElement"u8);
        k = getobj(L_top(L) - 8);
        r = hks_gettable(L, lui.t, lui.v, k.t, k.v);
        uint top = L_top(L);
        setobj(top - 8, r);
        L_settop(L, top);
        hks_createtable(L, 0, 0);
        hks_createtable(L, 0, 0);
        hks_luaL_register(L, null, LUI_UIElementMethods);
        hks_setfield(L, -2, "__index"u8);
        if (L_stackBase(L) <= L_top(L) - 16)
        {
            hks_setmetatable(L, getobj(L_top(L) - 16), getobj(L_top(L) - 8));
            L_settop(L, L_top(L) - 8);
        }
        L_settop(L, L_top(L) - 16);
        hks_luaL_newmetatable(L, LUI_animationStateTypeName_desc);
        hks_pushlstring(L, "__gc"u8);
        hks_pushcclosure(L, T6_LUI_LuaCall_AnimationState_GC, 0, "LUI_LuaCall_AnimationState_GC"u8.ToArray(), 0);
        top = L_top(L);
        hks_settable(L, getobj(top - 24), getobj(top - 16), getobj(top - 8));
        L_settop(L, L_top(L) - 16);
        L_settop(L, L_top(L) - 8);
    }

    // ---------------------------------------------------------------------------
    // LUI_Init's 15 global registrations (005503b5..0055066d), split out of LUI_Init as the reference does
    // (descriptive). Each is pushcclosure(fn, 0, "(LUI_LuaCall_X)", 0) + setfield(GLOBALSINDEX, name), in retail order;
    // DebugPrint and print share LUI_LuaCall_Print (00968300), and Zoom's name is the string at 00c04730.
    // ---------------------------------------------------------------------------
    static void LUI_RegisterGlobal(uint L, uint fn, ReadOnlySpan<byte> debugName, ReadOnlySpan<byte> name)
    {
        hks_pushcclosure(L, fn, 0, debugName.ToArray(), 0);
        hks_setfield(L, HKS_GLOBALSINDEX, name);
    }

    public static void LUI_RegisterInitGlobals(uint L)
    {
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_ConstructLUIElement, "(LUI_LuaCall_ConstructLUIElement)"u8, "ConstructLUIElement"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_Print, "(LUI_LuaCall_Print)"u8, "DebugPrint"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_Print, "(LUI_LuaCall_Print)"u8, "print"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_Rotate, "(LUI_LuaCall_Rotate)"u8, "Rotate"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_Zoom, "(LUI_LuaCall_Zoom)"u8, "Zoom"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_UndoLastTransformation, "(LUI_LuaCall_UndoLastTransformation)"u8, "UndoLastTransformation"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_RegisterMaterial, "(LUI_LuaCall_RegisterMaterial)"u8, "RegisterMaterial"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_RegisterFont, "(LUI_LuaCall_RegisterFont)"u8, "RegisterFont"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_RegisterOpenedMenu, "(LUI_LuaCall_RegisterOpenedMenu)"u8, "RegisterOpenedMenu"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_UnregisterOpenedMenu, "(LUI_LuaCall_UnregisterOpenedMenu)"u8, "UnregisterOpenedMenu"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_ProjectRootCoordinate, "(LUI_LuaCall_ProjectRootCoordinate)"u8, "ProjectRootCoordinate"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_GetTextDimensions, "(LUI_LuaCall_GetTextDimensions)"u8, "GetTextDimensions"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_DrawRectangle, "(LUI_LuaCall_DrawRectangle)"u8, "DrawRectangle"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_DrawText, "(LUI_LuaCall_DrawText)"u8, "DrawText"u8);
        LUI_RegisterGlobal(L, T6_LUI_LuaCall_UseStencil, "(LUI_LuaCall_UseStencil)"u8, "UseStencil"u8);
    }

    // ---------------------------------------------------------------------------
    // t6mp 005501e0: LUI::LUI_Init (retail name, prototype 8290f240 -- same sequence: log, pools, VM settings,
    // newstate, atpanic, openlibs, GC stop, weak table, globals, require "LUI.LUI", LUI_InitLuaStructures; t6mp differs
    // in capacities, the fixed heap and the absence of debugger hooks). LUI_CoD_Init (006bbf80) calls LUI_Init(LUI_alloc
    // 0096e110, LUI::LUI_NeedMoreMemory 0096ef60, 0). The three arguments are t6mp addresses (HksNatives.RegisterAlloc /
    // RegisterGrowLimit / RegisterHighWater bodies); 0 = none.
    // 005501f7 zeroes the 0x98-byte block at 03271498, the VM's per-category allocation counters (00477980 / 00521070):
    // the port's counters are Hks.g_hksMemCategory (hks_state), cleared here as retail clears them (the reference
    // could not reach its file-static copy and skipped the write).
    // The host creates the VM's HksMemory / HksVm and enters it before calling (HksVm.Enter); LUI_Init maps the LUI
    // globals (LUI_MapGlobals) and registers LUI core's C functions (LUI_RegisterNatives).
    // ---------------------------------------------------------------------------
    public static void LUI_Init(uint alloc, uint growLimit, uint highWater)
    {
        var mem = M;
        LUI_MapGlobals(mem);
        LUI_RegisterNatives();

        LUI_Interface_HKSLog("LUI: Starting up...\n"u8);
        LUI_initialized = 1;
        Array.Clear(g_hksMemCategory);
        LUI_elementCount = 0;
        LUI_animationStateCount = 0;
        LUI_quadCacheCount = 0;
        LUI_quadCacheBytes = 0;
        mem.Fill(LUI_openedMenuData(0), 0, 0x240);
        mem.Fill(T6_LUI_elementPool + HL.LUIElementPool.data, 0, 0xf6000);
        ushort i = 0;
        do
        {
            i++;
            mem.W16(T6_LUI_elementPool + HL.LUIElementPool.next + (uint)(i - 1) * 2, i);
        } while (i < 0xc00);
        // 0055026f: one dword write, head = 0, generation = 0x0c01.
        mem.W16(T6_LUI_elementPool + HL.LUIElementPool.freeHead, 0);
        mem.W16(T6_LUI_elementPool + HL.LUIElementPool.generation, 0xc01);
        mem.Fill(T6_LUI_animationStatePool + HL.LUIAnimationStatePool.data, 0, 0xbb800);
        i = 0;
        do
        {
            i++;
            mem.W16(T6_LUI_animationStatePool + HL.LUIAnimationStatePool.next + (uint)(i - 1) * 2, i);
        } while (i < 0xf00);
        mem.W16(T6_LUI_animationStatePool + HL.LUIAnimationStatePool.freeHead, 0);
        mem.W16(T6_LUI_animationStatePool + HL.LUIAnimationStatePool.generation, 0xf01);
        LUI_renderImmediately = 0;
        for (int m = 0; m < 32; ++m)
            LUI_Matrix_LoadIdentity(Mat(LUI_matrixStack(m)));

        var settings = new HksStateSettings();   // HksStateSettings_ctor 00470bf0
        // The HksStateSettings log slot is typed (L, fmt, ...); 00909e90 is a bare RET, so the differing first
        // parameter is never read.
        settings.logFn = T6_LUI_Interface_HKSLog;
        settings.gcPause = 100;
        settings.gcStepMul = 1000;
        settings.registrySizeHash = 0x2700;
        settings.registrySizeArray = 0x20;
        settings.globalsSizeHash = 0x200;
        settings.stringTableSize = 0x8000;
        settings.gcEmergencySize = 0x8000;
        settings.outOfMemory = T6_LUI_EmergencyGCFailure;
        if (alloc != 0)
        {
            uint mark = CStackMark();
            try
            {
                uint heapSettings = CStackAlloc((uint)HL.HksFixedHeapSettings.Size);
                HksHeap.HksFixedHeapSettings_ctor(mem, heapSettings);
                mem.W32(heapSettings + HL.HksFixedHeapSettings.size, 0x600000u);
                mem.W32(heapSettings + HL.HksFixedHeapSettings.alloc, alloc);
                mem.W32(heapSettings + HL.HksFixedHeapSettings.allocUd, 0u);
                if (growLimit != 0)
                    mem.W32(heapSettings + HL.HksFixedHeapSettings.growLimit, growLimit);
                if (highWater != 0)
                {
                    mem.W32(heapSettings + HL.HksFixedHeapSettings.highWater, highWater);
                    mem.W32(heapSettings + HL.HksFixedHeapSettings.highWaterPercent, 0x4bu);
                }
                settings.allocUd = HksHeap.hks_fixedheapcreate(mem, heapSettings);
                settings.alloc = HksHeap.hks_fixedheapallocator_Address;
            }
            finally
            {
                CStackRelease(mark);
            }
        }
        LUI_luaVM = hksi_lua_newstate(settings);
        hks_lua_atpanic(LUI_luaVM, T6_LUI_Panic);
        hks_luaL_openlibs(LUI_luaVM);
        hks_lua_gc(LUI_luaVM, 0, 0);
        uint L = LUI_luaVM;
        LUI_CreateWeakRefTable(L);
        LUI_RegisterInitGlobals(LUI_luaVM);
        LUI_LoadLuaFile("LUI.LUI"u8, LUI_luaVM);
        LUI_InitLuaStructures(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969ce0: LUI::LUI_GetRootUserData (retail name, prototype 82903d88: LUI.roots[name].m_userData; full
    // userdata -> payload, light userdata -> pointer, else NULL; four slots popped on every path). L in ESI.
    // ---------------------------------------------------------------------------
    static HksObject LUI_GetFieldOfTop(uint L, ReadOnlySpan<byte> k)
    {
        HksObject t = getobj(L_top(L) - 8);
        hks_pushlstring(L, k);
        var key = getobj(L_top(L) - 8);
        return hks_gettable(L, t.t, t.v, key.t, key.v);
    }

    // `r = ...; L->top--; *L->top++ = r;` (the result replaces the key slot).
    static void LUI_ReplaceTop(uint L, HksObject r) => setobj(L_top(L) - 8, r);

    public static uint LUI_GetRootUserData(uint L, ReadOnlySpan<byte> rootName)
    {
        var m = M;
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "LUI"u8);
        var k = getobj(L_top(L) - 8);
        LUI_ReplaceTop(L, hks_gettable(L, gt.t, gt.v, k.t, k.v));
        LUI_ReplaceTop(L, LUI_GetFieldOfTop(L, "roots"u8));
        HksObject t = getobj(L_top(L) - 8);
        LUI_PushStringOrNil(L, rootName);
        k = getobj(L_top(L) - 8);
        LUI_ReplaceTop(L, hks_gettable(L, t.t, t.v, k.t, k.v));
        LUI_ReplaceTop(L, LUI_GetFieldOfTop(L, "m_userData"u8));
        uint o = L_top(L) - 8;
        if (L_stackBase(L) <= o)
        {
            uint tag = m.U32(o) & 0xf;
            if (tag == HKS_TUSERDATA)
            {
                L_settop(L, L_top(L) - 32);
                return m.U32(o + 4) + (uint)HL.HksUserData.Size;
            }
            if (tag == HKS_TLIGHTUSERDATA)
            {
                L_settop(L, L_top(L) - 32);
                return m.U32(o + 4);
            }
        }
        L_settop(L, L_top(L) - 32);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00430660: LUI::LUI_Resize (retail name, prototype 8290dbf8; the prototype's map signature (name, 4 floats,
    // vec4_t[4]&, L) matches the seven t6mp stack words). LUI.roots[name] is resolved, its element (or that element's
    // current animation state) gets flags |= 0xc0 and the four bounds, the element loses flag 2, and a fresh 0xa4-byte
    // RootUserData becomes root.m_userData:
    //   ud->transform = matrix (identity when matrix is NULL);
    //   ud->inverse = inverse(matrix)  -- the inverse is computed into a local and copied even when it failed (then the
    //     identity just written is overwritten by the partial result, as in retail);
    //   (x, y, z) = inverse * (1, -1, 0.5, 1) / w; units = (2x, -2y), depth = z;
    //   ud->transform = matrix * (T(0,0,depth) * (S(unitsX/width, -unitsY/height, unitsY/height) * T(-width/2,
    //     -height/2, 0)));
    //   matrix = ud->transform; ud->inverse = inverse(matrix) or identity.
    // LUI_Matrix_Invert is called on the matrix pointer even when it is NULL (retail does, and faults; every t6mp
    // caller passes one): a null matrix is a loud fault here too. `matrix` is the caller's 16 floats (written back).
    // ---------------------------------------------------------------------------
    public static void LUI_Resize(ReadOnlySpan<byte> rootName, float left, float top, float right, float bottom,
                                  float[]? matrix, uint L)
    {
        var m = M;
        Span<float> inverse = stackalloc float[16];    // ESP+0xb0
        Span<float> scale = stackalloc float[16];      // ESP+0x70
        Span<float> trans = stackalloc float[16];      // ESP+0x30
        Span<float> combined = stackalloc float[16];   // ESP+0xf0
        Span<float> @in = stackalloc float[4];         // ESP+0x20
        Span<float> @out = stackalloc float[4];        // ESP+0x10

        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "LUI"u8);
        var k = getobj(L_top(L) - 8);
        LUI_ReplaceTop(L, hks_gettable(L, gt.t, gt.v, k.t, k.v));
        LUI_ReplaceTop(L, LUI_GetFieldOfTop(L, "roots"u8));
        HksObject t = getobj(L_top(L) - 8);
        LUI_PushStringOrNil(L, rootName);
        k = getobj(L_top(L) - 8);
        LUI_ReplaceTop(L, hks_gettable(L, t.t, t.v, k.t, k.v));

        uint element = LUI_ToElement(L, -1);
        uint state = m.U32(element + HL.LUIElement.currentAnimationState);
        if (state == 0)
            state = element;
        m.W32(state + HL.LUIAnimationState.flags, m.U32(state + HL.LUIAnimationState.flags) | 0xc0);
        m.WF32(state + HL.LUIAnimationState.left, left);
        m.WF32(state + HL.LUIAnimationState.top, top);
        m.WF32(state + HL.LUIAnimationState.right, right);
        m.WF32(state + HL.LUIAnimationState.bottom, bottom);
        m.W32(element + HL.LUIElement.flags, m.U32(element + HL.LUIElement.flags) & 0xfffffffdu);

        uint ud = hksi_lua_newuserdata(L, (uint)HL.RootUserData.Size);
        m = M;
        m.WF32(ud + HL.RootUserData.left, left);
        m.WF32(ud + HL.RootUserData.top, top);
        m.WF32(ud + HL.RootUserData.right, right);
        m.W32(ud + HL.RootUserData.raw9c, 0);
        m.W32(ud + HL.RootUserData.rawa0, 0);
        m.WF32(ud + HL.RootUserData.bottom, bottom);
        if (matrix != null)
            LUI_Matrix_Copy(matrix, Mat(ud + HL.RootUserData.transform));
        else
            LUI_Matrix_LoadIdentity(Mat(ud + HL.RootUserData.transform));
        if (!LUI_Matrix_Invert(RequireMatrix(matrix), inverse))
        {
            LUI_Matrix_LoadIdentity(Mat(ud + HL.RootUserData.inverse));
            LUI_Interface_HKSLog("Projection matrix not invertible!\n"u8);
        }
        uint udInverse = ud + HL.RootUserData.inverse;
        LUI_Matrix_Copy(inverse, Mat(udInverse));
        hks_setfield(L, -2, "m_userData"u8);
        L_settop(L, L_top(L) - 24);

        @in[0] = 1.0f;
        @in[1] = -1.0f;
        @in[2] = 0.5f;
        @in[3] = 1.0f;
        LUI_Matrix_MultiplyVector(inverse, @in, @out);
        float w = 1.0f / @out[3];
        @out[0] = w * @out[0];
        m.WF32(ud + HL.RootUserData.unitsX, @out[0] * 2.0f);
        @out[2] = w * @out[2];
        @out[1] = w * @out[1];
        m.WF32(ud + HL.RootUserData.unitsY, @out[1] * -2.0f);
        m.WF32(ud + HL.RootUserData.depth, @out[2]);

        float halfH = (m.F32(ud + HL.RootUserData.bottom) - m.F32(ud + HL.RootUserData.top)) * -0.5f;
        float halfW = (m.F32(ud + HL.RootUserData.right) - m.F32(ud + HL.RootUserData.left)) * -0.5f;
        LUI_Matrix_BuildTranslationMatrix(halfW, halfH, 0.0f, trans);
        float sy = m.F32(ud + HL.RootUserData.unitsY) / (m.F32(ud + HL.RootUserData.bottom) - m.F32(ud + HL.RootUserData.top));
        LUI_Matrix_BuildScaleMatrix(m.F32(ud + HL.RootUserData.unitsX) / (m.F32(ud + HL.RootUserData.right) - m.F32(ud + HL.RootUserData.left)),
                                    -sy, sy, scale);
        LUI_Matrix_Multiply(scale, trans, combined);
        LUI_Matrix_BuildTranslationMatrix(0.0f, 0.0f, m.F32(ud + HL.RootUserData.depth), trans);
        LUI_Matrix_Multiply(trans, combined, scale);
        LUI_Matrix_Multiply(RequireMatrix(matrix), scale, Mat(ud + HL.RootUserData.transform));
        LUI_Matrix_Copy(Mat(ud + HL.RootUserData.transform), RequireMatrix(matrix));
        if (!LUI_Matrix_Invert(RequireMatrix(matrix), Mat(udInverse)))
        {
            LUI_Matrix_LoadIdentity(Mat(udInverse));
            LUI_Interface_HKSLog("Projection matrix not invertible!\n"u8);
        }
    }

    // A NULL matrix dereferenced by LUI_Matrix_Invert / Multiply: retail faults.
    static float[] RequireMatrix(float[]? matrix) =>
        matrix ?? throw new HksMemoryException("LUI_Resize: NULL matrix dereferenced (t6mp 00430660 faults)");

    // ---------------------------------------------------------------------------
    // t6mp 006aa8f0: LUI::LUI_CreateRoot (retail name, prototype 8290e430: LUI.CoDRoot.new(name) under pcall, "Error
    // creating root", pop the two tables, LUI_Resize with the same seven arguments).
    // ---------------------------------------------------------------------------
    public static void LUI_CreateRoot(ReadOnlySpan<byte> rootName, float left, float top, float right, float bottom,
                                      float[]? matrix, uint L)
    {
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "LUI"u8);
        var k = getobj(L_top(L) - 8);
        LUI_ReplaceTop(L, hks_gettable(L, gt.t, gt.v, k.t, k.v));
        LUI_ReplaceTop(L, LUI_GetFieldOfTop(L, "CoDRoot"u8));
        LUI_ReplaceTop(L, LUI_GetFieldOfTop(L, "new"u8));
        LUI_PushStringOrNil(L, rootName);
        if (hksi_lua_pcall(L, 1, 0, 0) != 0)
            LUI_Error("Error creating root"u8, L);
        L_settop(L, L_top(L) - 16);
        LUI_Resize(rootName, left, top, right, bottom, matrix, L);
    }

    /// <summary>The 16 floats at <paramref name="address"/> in VM memory, as a writable span (LUIMatrix).</summary>
    public static Span<float> Mat(uint address) => MemoryMarshal.Cast<byte, float>(M.Bytes(address, 64));
}
