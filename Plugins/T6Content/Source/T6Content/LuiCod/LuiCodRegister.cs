using System.Collections.Concurrent;
using System.Reflection;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine table (unit S8-REG): LUI_CoD_RegisterFunction (t6mp 00981da0), LUI_CoD_RegisterFunctions (005f0710, the
// 608 registrations of LuiCodRegister.Table.g.cs in retail order), the bodies lui_cod_register.cpp transcribes (the
// shared return-constant bodies and Exec), DDL_LUI_Init (004a8120), and the registration shell every other binding
// body plugs into. 1:1 from the BlackOps2 reconstruction's lui_cod_pc/lui_cod_register.cpp.
//
// HOW A BINDING BODY PLUGS IN (the port's form of the reference's LUI_COD_TRAP + /alternatename): a static method of
// this assembly, in namespace T6.Content.LuiCod, with the HksCFunction signature `static int Name(uint L)` and the
// attribute [LuiCodFunction(0x<t6mp address>)] (the address column of the table: e.g. 0x0097f560 for
// Engine.Localize). Nobody edits the table. LUI_CoD_RegisterNatives registers, for every C function address the
// LUI_CoD layer installs (the Engine table, UIExpression's 00981b00, the Dvar table and metatable, the DDL
// metatables), the attributed body if there is one and otherwise a LOUD TRAP: the trap records the call in
// LuiCodCallReport, prints "<label> is not transcribed yet (t6mp XXXXXXXX)" to the LUI_CoD print sink and raises
// that text as a Lua error (hks_luaL_error, the reference trap's behaviour). An address someone already registered
// directly in HksNatives (e.g. LUI core's LUI_LuaCall_Print 00968300) is left alone.
// Every Engine call (body or trap) is counted in LuiCodCallReport, so a run can list which Engine.* functions fired.
// ============================================================================

/// <summary>Marks the body of the LUI_CoD C function at the t6mp address (see LuiCodRegister.cs).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
internal sealed class LuiCodFunctionAttribute(uint t6mpAddress) : Attribute
{
    public uint Address { get; } = t6mpAddress;
}

/// <summary>Which LUI_CoD C functions ran, and which of them were traps (process-wide; <see cref="Reset"/> between
/// runs).</summary>
internal static class LuiCodCallReport
{
    static readonly ConcurrentDictionary<string, int> calls_ = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, int> traps_ = new(StringComparer.Ordinal);

    // The last calls in order (diagnostics: what ran just before a fault, e.g. the Engine.* call whose answer an element's setText(nil) came from).
    static readonly string[] ring_ = new string[32];
    static int ringNext_;

    public static void Call(string label)
    {
        calls_.AddOrUpdate(label, 1, (_, n) => n + 1);
        lock (ring_)
        {
            ring_[ringNext_] = label;
            ringNext_ = (ringNext_ + 1) % ring_.Length;
        }
    }

    /// <summary>The last <paramref name="count"/> calls, oldest first, " | " separated.</summary>
    public static string Recent(int count)
    {
        lock (ring_)
        {
            var list = new List<string>();
            for (int i = Math.Min(count, ring_.Length); i >= 1; --i)
            {
                string? label = ring_[(ringNext_ - i + ring_.Length * 2) % ring_.Length];
                if (label != null)
                    list.Add(label);
            }
            return string.Join(" | ", list);
        }
    }

    /// <summary>Elements that were given setText(nil) -> the calls that ran just before (element address -> text).</summary>
    public static readonly Dictionary<uint, string> NilTextOrigins = new();

    public static void Trap(string label) => traps_.AddOrUpdate(label, 1, (_, n) => n + 1);

    /// <summary>Every C function that ran (label -> calls), sorted by label.</summary>
    public static IReadOnlyList<KeyValuePair<string, int>> Calls => [.. calls_.OrderBy(p => p.Key, StringComparer.Ordinal)];

    /// <summary>Every trap that fired (label -> calls), sorted by label.</summary>
    public static IReadOnlyList<KeyValuePair<string, int>> Traps => [.. traps_.OrderBy(p => p.Key, StringComparer.Ordinal)];

    public static void Reset()
    {
        calls_.Clear();
        traps_.Clear();
    }
}

internal static partial class LuiCod
{
    // t6mp addresses of the other C functions the LUI_CoD layer installs (their labels for the trap report).
    public const uint LUI_CoD_LuaCall_UIExpression_Address = 0x00981b00;
    public const uint LUI_CoD_LuaCall_DvarIndex_Address = 0x00982200;
    public const uint LUI_Cod_LuaCall_DvarSet_Address = 0x0097eca0;
    public const uint LUI_Cod_LuaCall_DvarGet_Address = 0x00982130;
    public const uint LUI_Cod_LuaCall_DvarGetString_Address = 0x00982190;
    public const uint LUI_Cod_LuaCall_DvarGetDomainEnumStrings_Address = 0x0097ecf0;
    public const uint DDL_LUI_ParentIndex_Address = 0x007fea10;
    public const uint DDL_LUI_ArrayIndex_Address = 0x00698c40;
    public const uint DDL_LUI_ArrayLen_Address = 0x005cbd50;
    public const uint DDL_LUI_LeafSet_Address = 0x0069a2e0;
    public const uint DDL_LUI_LeafGet_Address = 0x00585a40;
    public const uint DDL_LUI_LeafIncrement_Address = 0x004fc370;
    public const uint DDL_LUI_ArrayIterator_Address = 0x007fec30;
    public const uint LUI_LuaCall_Print_Address = 0x00968300;

    /// <summary>The non-Engine C functions and their trap labels (lui_cod_dvar.cpp, lui_cod_register.cpp).</summary>
    static readonly (uint Address, string Label)[] s_otherFunctions =
    [
        (LUI_CoD_LuaCall_UIExpression_Address, "UIExpression.* (LUI_CoD_LuaCall_UIExpression)"),
        (LUI_CoD_LuaCall_DvarIndex_Address, "Dvar.__index (LUI_CoD_LuaCall_DvarIndex)"),
        (LUI_Cod_LuaCall_DvarSet_Address, "DvarMetatable.set"),
        (LUI_Cod_LuaCall_DvarGet_Address, "DvarMetatable.get"),
        (LUI_Cod_LuaCall_DvarGetString_Address, "DvarMetatable.getString"),
        (LUI_Cod_LuaCall_DvarGetDomainEnumStrings_Address, "DvarMetatable.getDomainEnumStrings"),
        (DDL_LUI_ParentIndex_Address, "ddlParentMetatable.__index (DDL_LUI_ParentIndex)"),
        (DDL_LUI_ArrayIndex_Address, "ddlArrayMetatable.__index (DDL_LUI_ArrayIndex)"),
        (DDL_LUI_ArrayLen_Address, "ddlArrayMetatable.__len (DDL_LUI_ArrayLen)"),
        (DDL_LUI_LeafSet_Address, "ddlLeafMetatable.set (DDL_LUI_LeafSet)"),
        (DDL_LUI_LeafGet_Address, "ddlLeafMetatable.get (DDL_LUI_LeafGet)"),
        (DDL_LUI_LeafIncrement_Address, "ddlLeafMetatable.increment (DDL_LUI_LeafIncrement)"),
        (DDL_LUI_ArrayIterator_Address, "ddlpairs (DDL_LUI_ArrayIterator)"),
        (LuiCodFunctions.DDL_LUI_ArrayIteratorClosure_Address, "ddlpairs iterator (DDL_LUI_ArrayIteratorClosure)"),
    ];

    static bool s_nativesRegistered;
    static readonly Lock s_nativesLock = new();

    /// <summary>The labels of the addresses whose body is a trap (diagnostics: what is not transcribed yet).</summary>
    public static readonly ConcurrentDictionary<uint, string> TrappedFunctions = new();

    /// <summary>
    /// Registers every C function the LUI_CoD layer installs in <see cref="HksNatives"/>: the attributed body, or a
    /// loud trap (see the file header). Process-wide and idempotent (HksNatives is process-wide: an address names one
    /// retail function whichever VM calls it).
    /// </summary>
    public static void LUI_CoD_RegisterNatives()
    {
        lock (s_nativesLock)
        {
            if (s_nativesRegistered)
                return;
            var bodies = DiscoverFunctionBodies();
            var labels = new Dictionary<uint, string>();
            foreach (var e in s_engineFunctions)
                labels.TryAdd(e.Address, e.TrapLabel);
            foreach (var (address, label) in s_otherFunctions)
                labels.TryAdd(address, label);
            foreach (var address in bodies.Keys)
            {
                if (!labels.ContainsKey(address))
                    throw new InvalidOperationException(
                        $"[LuiCodFunction(0x{address:x8})] on {bodies[address].Method.Name}: not a C function LUI_CoD installs");
            }
            foreach (var (address, label) in labels)
            {
                if (HksNatives.IsRegistered(address))
                    continue;
                if (bodies.TryGetValue(address, out var body))
                {
                    HksNatives.Register(address, CountingBody(label, body), body.Method.Name);
                }
                else
                {
                    TrappedFunctions[address] = label;
                    HksNatives.Register(address, TrapBody(address, label), label + " (trap)");
                }
            }
            LUI_CoD_InstallSystemUpdates();
            LUI_CoD_RegisterVoipImageNatives();
            LUI_CoD_RegisterIngameTalkersNatives();
            LUI_CoD_RegisterGameMessagesNatives();
            s_nativesRegistered = true;
        }
    }

    static HksCFunction CountingBody(string label, HksCFunction body) => L =>
    {
        LuiCodCallReport.Call(label);
        return body(L);
    };

    // The reference's LUI_COD_TRAP body: hks_luaL_error(L, "%s is not transcribed yet (t6mp %08x)", luaname, addr),
    // plus the port's loud report (the Lua error itself is swallowed by LUI's pcall + LUI_Error in retail).
    static HksCFunction TrapBody(uint address, string label)
    {
        byte[] name = System.Text.Encoding.Latin1.GetBytes(label);
        return L =>
        {
            LuiCodCallReport.Call(label);
            LuiCodCallReport.Trap(label);
            LuiCodSeam.Print($"LUI_CoD trap: {label} is not transcribed yet (t6mp {address:x8})\n");
            if (CensusContinueOnMissingFunction)
            {
                // DIAGNOSTIC census (the flow harness's --trap-report): the call is recorded above and answers nil, so one run lists every
                // untranscribed Engine function the menus call. Never on in a normal run.
                uint top = L_top(L);
                M.W32(top, HKS_TNIL);
                L_settop(L, top + 8);
                return 1;
            }
            hks_luaL_error(L, "%s is not transcribed yet (t6mp %08x)"u8, HksPrintfArg.Str(name), address);
            return 0;
        };
    }

    /// <summary>DIAGNOSTIC (--trap-report): an untranscribed LUI_CoD C function is recorded and answers nil instead of raising a Lua error.</summary>
    public static bool CensusContinueOnMissingFunction;

    static Dictionary<uint, HksCFunction> DiscoverFunctionBodies()
    {
        var bodies = new Dictionary<uint, HksCFunction>();
        var methods = typeof(LuiCod).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(LuiCod).Namespace)
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.DeclaredOnly));
        foreach (var method in methods)
        {
            foreach (var attribute in method.GetCustomAttributes<LuiCodFunctionAttribute>())
            {
                var fn = (HksCFunction)Delegate.CreateDelegate(typeof(HksCFunction), method);
                if (!bodies.TryAdd(attribute.Address, fn))
                    throw new InvalidOperationException(
                        $"two bodies for t6mp {attribute.Address:x8}: {bodies[attribute.Address].Method.Name} and {method.Name}");
            }
        }
        return bodies;
    }

    static readonly byte[] s_debugNameFunc = "( lua_CFunction )func"u8.ToArray();

    static uint L_base(uint L) => M.U32(L + HL.lua_State.@base);

    // ===========================================================================
    // t6mp 00981da0: LUI_CoD_RegisterFunction (retail name: prototype
    // ?LUI_CoD_RegisterFunction@LUI@@YAXPBDP6A?AW4luiReturnCount_e@@PAUlua_State@@@Z@Z, validated: t6mp pushes
    // "Engine", gettable on the globals, pushes the name (nil when NULL) and a C closure with debug name
    // "( lua_CFunction )func", settable top-3/-2/-1, pops 3, as the prototype does). Retail reads LUI::luaVM once for
    // the Engine lookup and re-reads it for every later call; the reads are kept.
    // ===========================================================================
    public static void LUI_CoD_RegisterFunction(ReadOnlySpan<byte> name, uint fn)
    {
        uint L = Lui.Lui.LUI_luaVM;
        HksObject gt = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "Engine"u8);
        HksObject k = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, gt.t, gt.v, k.t, k.v);
        setobj(L_top(L) - 8, r);
        L = Lui.Lui.LUI_luaVM;
        if (Lui.Lui.IsNull(name))
        {
            // 00981de3: only the tag word is written.
            M.W32(L_top(L), HKS_TNIL);
            L_settop(L, L_top(L) + 8);
        }
        else
        {
            hks_pushlstring(Lui.Lui.LUI_luaVM, name);
        }
        hks_pushcclosure(Lui.Lui.LUI_luaVM, fn, 0, s_debugNameFunc, 0);
        L = Lui.Lui.LUI_luaVM;
        uint top = L_top(L);
        hks_settable(L, top - 24, top - 16, top - 8);
        L_settop(L, L_top(L) - 16);
        L_settop(Lui.Lui.LUI_luaVM, L_top(Lui.Lui.LUI_luaVM) - 8);
    }

    // ===========================================================================
    // t6mp 005f0710: LUI_CoD_RegisterFunctions. The 608 registrations in retail order, then
    // LUI_CoD_RegisterUIExpressions (005f2b94 CALL 00981e70), LUI_CoD_RegisterDvarMetatable (005f2b99 CALL 009823b0)
    // and DDL_LUI_Init (005f2b9e JMP 004a8120, tail call).
    // ===========================================================================
    public static void LUI_CoD_RegisterFunctions()
    {
        LUI_CoD_RegisterNatives();
        foreach (var e in s_engineFunctions)
            LUI_CoD_RegisterFunction(e.Name, e.Address);
        LUI_CoD_RegisterUIExpressions();
        LUI_CoD_RegisterDvarMetatable();
        DDL_LUI_Init();
    }

    // ===========================================================================
    // ddl_lua.obj: DDL_LUI_Init (t6mp 004a8120; retail name: prototype ?DDL_LUI_Init@@YAXXZ, validated: the three
    // metatable names, the closure debug names and "ddlpairs" are t6mp strings). The C bodies are traps until a DDL
    // binding is reached (s_otherFunctions); the leaf metatable's __index functions are the luaL_Reg at t6mp 00c6f344.
    // ===========================================================================
    static readonly hks_luaL_Reg[] s_ddlLeafFunctions =
    [
        new("set"u8.ToArray(), DDL_LUI_LeafSet_Address),
        new("get"u8.ToArray(), DDL_LUI_LeafGet_Address),
        new("increment"u8.ToArray(), DDL_LUI_LeafIncrement_Address),
    ];

    static void SettableTop3Pop2(uint L)
    {
        uint top = L_top(L);
        hks_settable(L, top - 24, top - 16, top - 8);
        L_settop(L, L_top(L) - 16);
    }

    public static void DDL_LUI_Init()
    {
        uint L = Lui.Lui.LUI_luaVM;
        hks_luaL_newmetatable(L, "ddlParentMetatable"u8);
        hks_pushlstring(L, "__index"u8);
        hks_pushcclosure(L, DDL_LUI_ParentIndex_Address, 0, "DDL_LUI_ParentIndex"u8.ToArray(), 0);
        SettableTop3Pop2(L);
        L_settop(L, L_top(L) - 8);
        hks_luaL_newmetatable(L, "ddlArrayMetatable"u8);
        hks_pushlstring(L, "__index"u8);
        hks_pushcclosure(L, DDL_LUI_ArrayIndex_Address, 0, "DDL_LUI_ArrayIndex"u8.ToArray(), 0);
        SettableTop3Pop2(L);
        // 004a81bc: the array metatable stays on the stack for __len.
        hks_pushlstring(L, "__len"u8);
        hks_pushcclosure(L, DDL_LUI_ArrayLen_Address, 0, "DDL_LUI_ArrayLen"u8.ToArray(), 0);
        SettableTop3Pop2(L);
        L_settop(L, L_top(L) - 8);
        hks_luaL_newmetatable(L, "ddlLeafMetatable"u8);
        hks_pushlstring(L, "__index"u8);
        hks_createtable(L, 0, 0);
        hks_luaL_register(L, null, s_ddlLeafFunctions);
        SettableTop3Pop2(L);
        L_settop(L, L_top(L) - 8);
        hks_pushcclosure(L, DDL_LUI_ArrayIterator_Address, 0, "DDL_LUI_ArrayIterator"u8.ToArray(), 0);
        hks_setfield(L, HKS_GLOBALSINDEX, "ddlpairs"u8);
    }

    // ===========================================================================
    // The return-constant bodies of lui_cod_register.cpp. Every one is a leaf with no call and no engine read; they
    // are transcribed because the transcription is the whole function.
    // ===========================================================================

    static uint PushSlot(uint L, uint t, uint v)
    {
        uint top = L_top(L);
        M.W32(top + 4, v);
        M.W32(top, t);
        L_settop(L, top + 8);
        return top;
    }

    // t6mp 00979670 (descriptive; registered as IsUsingCursor, FacebookPost, IsCodtvContentLoaded): top->v = 1;
    // top->t = BOOLEAN; top++; return 1.
    [LuiCodFunction(0x00979670)]
    static int LUI_CoD_LuaCall_ReturnTrue(uint L)
    {
        PushSlot(L, HKS_TBOOLEAN, 1);
        return 1;
    }

    // t6mp 0097d030 (descriptive; 13 names, IsPlayerUnderage ... IsDevelopmentBuild): push false, return 1.
    [LuiCodFunction(0x0097d030)]
    static int LUI_CoD_LuaCall_ReturnFalse(uint L)
    {
        PushSlot(L, HKS_TBOOLEAN, 0);
        return 1;
    }

    // t6mp 0097d480 (descriptive; GetWeaponOptionLocked, GetGeographicalRegion, ECACImport_ShouldShow,
    // InstallNeededFreeSpace, GetInstallSize): XORPS XMM0, MOVSS [top+4], tag NUMBER, return 1.
    [LuiCodFunction(0x0097d480)]
    static int LUI_CoD_LuaCall_ReturnZero(uint L)
    {
        PushSlot(L, HKS_TNUMBER, BitConverter.SingleToUInt32Bits(0.0f));
        return 1;
    }

    // t6mp 00978920 (descriptive; GetDLC0PublisherOfferId, IsOfferPurchased): only the tag word is written
    // (MOV [EAX],0), return 1.
    [LuiCodFunction(0x00978920)]
    static int LUI_CoD_LuaCall_ReturnNil(uint L)
    {
        uint top = L_top(L);
        M.W32(top, HKS_TNIL);
        L_settop(L, top + 8);
        return 1;
    }

    // t6mp 0097d880 (descriptive; GetConsoleProfiles, GetSwitchControllerPlayers, EnumerateControllers,
    // BeginControllerSelect): lua_createtable(L, 0, 0) (00702310), return 1.
    [LuiCodFunction(0x0097d880)]
    static int LUI_CoD_LuaCall_ReturnEmptyTable(uint L)
    {
        hks_createtable(L, 0, 0);
        return 1;
    }

    // t6mp 00977d60 (Engine.GetCurrentYearForElite): push the .rdata float at 00c54888 (0x44fb8000 = 2012.0f).
    [LuiCodFunction(0x00977d60)]
    static int LUI_CoD_LuaCall_GetCurrentYearForElite(uint L)
    {
        PushSlot(L, HKS_TNUMBER, 0x44fb8000u);
        return 1;
    }

    // t6mp 009788f0 (Engine.CheckDownloadStatusByOfferID): push the .rdata float at 00bcc788 (0x40400000 = 3.0f).
    [LuiCodFunction(0x009788f0)]
    static int LUI_CoD_LuaCall_CheckDownloadStatusByOfferID(uint L)
    {
        PushSlot(L, HKS_TNUMBER, 0x40400000u);
        return 1;
    }

    // t6mp 0097dbb0 (Engine.GetInstallStatus): push the .rdata float at 00d30a00 (0x40000000 = 2.0f).
    [LuiCodFunction(0x0097dbb0)]
    static int LUI_CoD_LuaCall_GetInstallStatus(uint L)
    {
        PushSlot(L, HKS_TNUMBER, 0x40000000u);
        return 1;
    }

    // t6mp 0097a110 (Engine.GetSocialCapabilities): push false, false; return 2.
    [LuiCodFunction(0x0097a110)]
    static int LUI_CoD_LuaCall_GetSocialCapabilities(uint L)
    {
        uint top = L_top(L);
        M.W32(top + 4, 0u);
        M.W32(top, HKS_TBOOLEAN);
        M.W32(top + 12, 0u);
        M.W32(top + 8, HKS_TBOOLEAN);
        L_settop(L, top + 16);
        return 2;
    }

    // t6mp 005d5fa0 (Engine.GetTextMessageInfo): MOV EAX,1; RET. A COMDAT-shared "return 1" body: nothing is pushed,
    // so the caller receives the top slot.
    [LuiCodFunction(0x005d5fa0)]
    static int LUI_CoD_LuaCall_GetTextMessageInfo(uint L)
    {
        _ = L;
        return 1;
    }

    // t6mp 0097e010 (Engine.WiiUGetDisplayConfiguration): MOV EAX,2; RET, nothing pushed.
    [LuiCodFunction(0x0097e010)]
    static int LUI_CoD_LuaCall_WiiUGetDisplayConfiguration(uint L)
    {
        _ = L;
        return 2;
    }

    // t6mp 0097d860 (Engine.GetWiiuControllerType): pushes 0.0f and then returns 0 (XOR EAX,EAX), so the pushed
    // value is not a result.
    [LuiCodFunction(0x0097d860)]
    static int LUI_CoD_LuaCall_GetWiiuControllerType(uint L)
    {
        PushSlot(L, HKS_TNUMBER, BitConverter.SingleToUInt32Bits(0.0f));
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00434d30: lua_isnumber on an object pointer (descriptive; lui_cod.h lui_cod_isnumber_obj): NUMBER, or a
    // STRING that hks_str2number (00697ce0) converts.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool lui_cod_isnumber_obj(uint L, uint o)
    {
        _ = L;
        uint t = M.U32(o) & 0xf;
        if (t == HKS_TNUMBER)
            return true;
        return t == HKS_TSTRING && hks_str2number(hks_strbytes(M.U32(o + 4)), out _);
    }

    // ===========================================================================
    // t6mp 00970eb0: LUI_CoD_LuaCall_Exec (retail name: prototype ?LUI_CoD_LuaCall_Exec@LUI@@, validated call for call:
    // 00576cc0 Com_ControllerIndexes_GetPrimary, 00434d30 isnumber(base) then 00438890 + _ftol2 00a74ee0, 006a15c0
    // tolstring(base + 1) when base + 1 < top, then 0042efe0 Com_ControllerIndex_GetLocalClientNum + 005bdf70
    // Cbuf_AddText twice, the second with "\n" (00c1f4b4); returns 0. The prototype's two asserts are not in t6mp).
    // ===========================================================================
    [LuiCodFunction(0x00970eb0)]
    static int LUI_CoD_LuaCall_Exec(uint L)
    {
        int controller = LuiCodSeam.LUI_CoD_Seam_GetPrimaryControllerIndex();
        uint b = L_base(L);
        if (b < L_top(L) && lui_cod_isnumber_obj(L, b))
            controller = b < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, b)) : 0;
        LuiCStr text = b + 8 < L_top(L) ? LuiCStr.Vm(hks_tolstring(L, b + 8, out _)) : LuiCStr.Null;
        if (T6RetailWire.Enabled && !text.IsNull)
            LuiCodParty.OnlineTrace("Engine.Exec", System.Text.Encoding.Latin1.GetString(text.Bytes));
        LuiCodSeam.LUI_CoD_Seam_CbufAddText(LuiCodSeam.LUI_CoD_Seam_ControllerIndexGetLocalClientNum(controller), text);
        LuiCodSeam.LUI_CoD_Seam_CbufAddText(LuiCodSeam.LUI_CoD_Seam_ControllerIndexGetLocalClientNum(controller),
                                            LuiCStr.Copy("\n"u8));
        return 0;
    }
}
