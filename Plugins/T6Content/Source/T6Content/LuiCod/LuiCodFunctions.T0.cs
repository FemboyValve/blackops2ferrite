using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// Unit S8-T0: the Engine bindings `require "T6.main"` reaches (golden/tiers.json T0) and DvarMetatable.get /
// getDomainEnumStrings, transcribed from the reference's lui_cod_functions_t0.cpp (t6mp.exe banners).
//
// T0 Engine bindings NOT here stay unregistered (a call is a loud HksNatives trap naming the address), exactly as the
// reference leaves them traps (lui_cod_functions_t0.cpp:566-593). None runs during `require "T6.main"` offline: all
// sit in ui_mp/t6/menus/checkclasses.lua behind UIExpression.AreStatsFetched(controller) == 1, which is 0 offline:
//   GetPlayerStats 0097c0e0, HasMTX 009719e0, GetProbationTime 0097c230, GetItemAttachmentLocked 00973e60,
//   GetItemOptionLocked 00973f00, GetChallengeInfoForImages 009779a0, GetDLCNameForItem 0097f880.
// Engine.Exec (00970eb0) is the registration unit's (lui_cod_register.cpp).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 00657490: Com_GametypeSettings_StopEditingPresetClass: the editing-preset-class global (00d52c10) = 10.
    // ===========================================================================================================
    static void Com_GametypeSettings_StopEditingPresetClass() => LuiCodEngine.Current.gametypeSettingsEditingPresetClass = 10;

    // ===========================================================================================================
    // t6mp 0097cb60: LUI_CoD_LuaCall_BeginEditingPresetClass: the first argument truncated (0 when absent) is stored
    // by 0060dab0 into the editing-preset-class global 00d52c10; return 0.
    // ===========================================================================================================
    [LuiCodFunction(0x0097cb60)]
    public static int LUI_CoD_LuaCall_BeginEditingPresetClass(uint L)
    {
        int presetClass = 0;
        if (L_base(L) < L_top(L))
            presetClass = hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L)));
        LuiCodEngine.Current.gametypeSettingsEditingPresetClass = presetClass;
        return 0;
    }

    // ===========================================================================================================
    // t6mp 0097cba0: LUI_CoD_LuaCall_StopEditingPresetClass: one call 00657490, return 0.
    // ===========================================================================================================
    [LuiCodFunction(0x0097cba0)]
    public static int LUI_CoD_LuaCall_StopEditingPresetClass(uint L)
    {
        Com_GametypeSettings_StopEditingPresetClass();
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00970f40: LUI_CoD_LuaCall_ExecNow: controller = 00576cc0 primary, or _ftol2(tonumber(arg 1)) when arg 1 is
    // a number (00434d30); text = tolstring(arg 2) or NULL; 004e78c0(lcn, controller, text) = Cbuf_ExecuteBuffer.
    // Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00970f40)]
    public static int LUI_CoD_LuaCall_ExecNow(uint L)
    {
        int controller = LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (L_base(L) < L_top(L) && lui_cod_isnumber_obj(L, L_base(L)))
            controller = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        LuiCStr text = lui_t0_tostring(L, 2);
        LUI_CoD_T0Seam_CbufExecuteBuffer(LUI_CoD_Seam_ControllerIndexGetLocalClientNum(controller), controller, text);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 0097f560: LUI_CoD_LuaCall_Localize (disassembly 0097f560-0097f6bc):
    //   s = tolstring(arg 1) or NULL.
    //   NULL           -> push "(NULL)" (00c2a780, length 6).
    //   s[0] == 0x15   -> push s unchanged (already localised).
    //   otherwise skip one leading '@'; t = SEH_StringEd_GetString(s) (00677bd0);
    //     t == NULL    -> text = s;
    //     t != NULL    -> text = t; with more than one argument, the extra ones become ConversionArguments
    //                     (argCount = nargs - 1): a number argument as its tostring, a string starting with 0x15
    //                     without that byte, any other string through SEH_StringEd_GetString (itself when not
    //                     found); then UI_ReplaceConversions(t, &args, buf, 0x400) and text = buf.
    //     Com_sprintf(out, 0x400, "\x15%s\x14" (00c20dec), text); push out.
    // Returns 1. As retail, a nil extra argument is dereferenced: a trap here.
    // ===========================================================================================================
    [LuiCodFunction(0x0097f560)]
    public static int LUI_CoD_LuaCall_Localize(uint L)
    {
        byte[] converted = new byte[0x400];
        byte[] output = new byte[0x400];
        int nargs = L_nargs(L);
        LuiCStr s = lui_t0_tostring(L, 1);
        if (s.IsNull)
        {
            hks_pushlstring(L, "(NULL)"u8);
            return 1;
        }
        if (s[0] == 0x15)
        {
            hks_pushlstring(L, s.Bytes);
            return 1;
        }
        if (T6RetailWire.Enabled && s.Bytes.Length > 8)
        {
            string key = System.Text.Encoding.Latin1.GetString(s.Bytes);
            // The error popups of the main lobby handlers (XBOXLIVE_*, PLATFORM_*, MENU_STATS_RESET, ...): which one the PUBLIC MATCH click raised.
            if (key.StartsWith("XBOXLIVE_", StringComparison.Ordinal) || key.StartsWith("PLATFORM_", StringComparison.Ordinal) || key.StartsWith("MENU_STATS", StringComparison.Ordinal) ||
                key.StartsWith("MENU_RESET", StringComparison.Ordinal) || key.StartsWith("MP_BETA", StringComparison.Ordinal))
                LuiCodParty.OnlineTrace("Engine.Localize(" + key + ")", "popup text");
        }
        if (s[0] == '@')
            s = s.Add(1);
        LuiCStr text = LUI_CoD_T0Seam_SEH_StringEdGetString(s);
        if (text.IsNull)
        {
            text = s;
        }
        else if (nargs > 1)
        {
            var args = new LUI_CoD_ConversionArguments { argCount = nargs - 1 };
            for (int i = 2; i - 2 < args.argCount; ++i)
            {
                LuiCStr a = lui_t0_tostring(L, i);
                if (hks_isnumber_idx(L, i) == 0)
                {
                    if (a.IsNull)
                        throw new HksTrapException(0x0097f560, "Engine.Localize: a nil conversion argument is dereferenced (NULL string)");
                    if (a[0] == 0x15)
                    {
                        a = a.Add(1);
                    }
                    else
                    {
                        LuiCStr t = LUI_CoD_T0Seam_SEH_StringEdGetString(a);
                        if (!t.IsNull)
                            a = t;
                    }
                }
                // args.args holds 9 pointers; retail writes past them for a tenth argument (UI_ReplaceConversions
                // then rejects argCount >= 10). Only the in-frame slots are kept.
                if (i - 2 < args.args.Length)
                    args.args[i - 2] = a;
            }
            LUI_CoD_T0Seam_UI_ReplaceConversions(text, args, converted, 0x400);
            text = LuiCStr.At(converted);
        }
        LUI_CoD_T0Seam_ComSprintfString(output, 0x400, "\x15%s\x14"u8, text);
        hks_pushlstring(L, LuiCStr.At(output).Bytes);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00972420: LUI_CoD_LuaCall_GetTableRowCount: table = StringTable_GetAsset(tolstring(arg 1)) (00519f20); NULL
    // -> push nil, else push (float)rowCount (table + 8). Returns 1. (DB_FindXAssetHeader gives a missing table its
    // default stub, so the table is never NULL.)
    // ===========================================================================================================
    [LuiCodFunction(0x00972420)]
    public static int LUI_CoD_LuaCall_GetTableRowCount(uint L)
    {
        T6StringTable table = LUI_CoD_T0Seam_StringTableGetAsset(lui_t0_tostring(L, 1));
        lui_t0_pushnumber(L, table.RowCount);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00454620: StringTable_FindRows_desc: up to maxResults row numbers whose column1 cell equals value1 (hash
    // 0049b6e0 + I_stricmp) and, when value2 != NULL, whose column2 cell equals value2. The table must have columns and
    // both columns must be below columnCount; the count found (maxResults when the array fills: retail returns on the
    // next match). The row walk is T6StringTable.FindRows (the Ui API's transcription of this function); a NULL value1
    // hashes to 0 and is compared with I_stricmp(NULL, ...) by retail: a cell with hash 0 makes that a trap.
    // ===========================================================================================================
    static int StringTable_FindRows_desc(T6StringTable table, int[] results, int maxResults, int column1, LuiCStr value1,
                                         int column2, LuiCStr value2)
    {
        int columns = table.ColumnCount;
        if (columns == 0 || column1 >= columns || column2 >= columns)
            return 0;
        if (value1.IsNull)
        {
            for (int row = 0; row < table.RowCount; ++row)
            {
                if (table.GetCellHash(row, column1) == 0)
                    throw new HksTrapException(0x00454620, "StringTable_FindRows_desc: I_stricmp(NULL, cell)");
            }
            return 0;
        }
        var rows = table.FindRows(maxResults, column1, Latin1Text(value1), column2, value2.IsNull ? null : Latin1Text(value2));
        for (int i = 0; i < rows.Count; ++i)
            results[i] = rows[i];
        return rows.Count;
    }

    static string Latin1Text(LuiCStr s) => System.Text.Encoding.Latin1.GetString(s.Bytes);

    // ===========================================================================================================
    // t6mp 009724a0: LUI_CoD_LuaCall_TableFindRows: (table name, column1, value1 [, column2, value2]); the second key is
    // read only when exactly five arguments were passed (byte span & ~7 == 0x28). No table, or no row found -> push
    // nil. Otherwise a new table {[1] = row, [2] = row, ...} of up to 0x20 rows, each set with 006d7540 (push number
    // key, number value, settable, pop 2) on LUI::luaVM. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009724a0)]
    public static int LUI_CoD_LuaCall_TableFindRows(uint L)
    {
        int[] rows = new int[0x20];
        LuiCStr name = lui_t0_tostring(L, 1);
        int column1 = lui_t0_tointeger(L, 2);
        LuiCStr value1 = lui_t0_tostring(L, 3);
        int column2 = 0;
        LuiCStr value2 = LuiCStr.Null;
        if (L_argbytes(L) == 0x28)
        {
            column2 = lui_t0_tointeger(L, 4);
            value2 = lui_t0_tostring(L, 5);
        }
        T6StringTable table = LUI_CoD_T0Seam_StringTableGetAsset(name);
        int count = StringTable_FindRows_desc(table, rows, 0x20, column1, value1, column2, value2);
        if (count < 1)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        hks_createtable(L, 0, 0);
        for (int i = 0; i < count; ++i)
        {
            // t6mp 006d7540(key, value, LUI::luaVM): pushes two numbers and settables them into top - 1 (the new
            // table).
            uint V = T6.Content.Lui.Lui.LUI_luaVM;
            uint top = L_top(V);
            setobj(top, HksObject.Number(i + 1));
            setobj(top + 8, HksObject.Number(rows[i]));
            L_settop(V, top + 16);
            hks_settable(V, top - 8, top, top + 8);
            L_settop(V, L_top(V) - 16);
        }
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00973d60: LUI_CoD_LuaCall_GetNumAttachments: push (float)006d7810(_ftol2(tonumber(arg 1))). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973d60)]
    public static int LUI_CoD_LuaCall_GetNumAttachments(uint L)
    {
        lui_t0_pushnumber(L, LUI_CoD_T0Seam_GetNumItemAttachments(lui_t0_tointeger(L, 1)));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00974150: LUI_CoD_LuaCall_ItemIndexValid: push boolean 00530d30(_ftol2(tonumber(arg 1))). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00974150)]
    public static int LUI_CoD_LuaCall_ItemIndexValid(uint L)
    {
        lui_t0_pushboolean(L, LUI_CoD_T0Seam_ItemIndexValid(lui_t0_tointeger(L, 1)));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097f800: LUI_CoD_LuaCall_GetLoadoutSlotForItem: slot 00651b70(item); -1 -> return 0 (nothing pushed); a
    // NULL name (006fda40) -> push nil; else push the name. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097f800)]
    public static int LUI_CoD_LuaCall_GetLoadoutSlotForItem(uint L)
    {
        int slot = LUI_CoD_T0Seam_GetItemLoadoutSlot(lui_t0_tointeger(L, 1));
        if (slot == -1)
            return 0;
        LuiCStr name = LUI_CoD_T0Seam_GetLoadoutSlotName(slot);
        if (name.IsNull)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        hks_pushlstring(L, name.Bytes);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 005729f0: luaL_checkudata: getmetatable(narg) (004692b0), registry[tname] (006e7b40), compare the two top
    // slots by tag (NIL equal; NUMBER by float; the rest by value word), pop 2, and return lua_touserdata(narg)
    // (0044d700) when equal. Otherwise argerror with "%s expected, got %s".
    // ===========================================================================================================
    static void lui_t0_getregistryfield(uint L, ReadOnlySpan<byte> tname)
    {
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        hks_pushlstring(L, tname);
        uint top = L_top(L);
        HksObject key = getobj(top - 8);
        HksObject r = hks_gettable(L, reg.t, reg.v, key.t, key.v);
        setobj(L_top(L) - 8, r);
    }

    /// <summary>t6mp 0044d700: lua_touserdata: a userdata's payload (+0x10), a light userdata's pointer, else 0.</summary>
    static uint lui_t0_touserdata(uint L, int narg)
    {
        uint o = lui_t0_arg(L, narg);
        if (o == 0)
            return 0;
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TUSERDATA)
            return v.v + (uint)HL.HksUserData.Size;
        if ((v.t & 0xf) != HKS_TLIGHTUSERDATA)
            return 0;
        return v.v;
    }

    static uint lui_t0_checkudata(uint L, int narg, ReadOnlySpan<byte> tname)
    {
        if (hks_getmetatable_idx(L, narg) != 0)
        {
            lui_t0_getregistryfield(L, tname);
            uint top = L_top(L);
            uint a = top - 8;
            uint b = top - 16;
            uint @base = L_base(L);
            bool equal;
            HksObject av = getobj(a), bv = getobj(b);
            if (a < @base || b < @base || (av.t & 0xf) != (bv.t & 0xf))
                equal = false;
            else if ((av.t & 0xf) == HKS_TNIL)
                equal = true;
            else if ((av.t & 0xf) == HKS_TNUMBER)
                equal = av.n == bv.n;
            else
                equal = av.v == bv.v;
            L_settop(L, L_top(L) - 16);
            if (equal)
                return lui_t0_touserdata(L, narg);
        }
        hksi_luaL_argerror(L, narg, hks_pushfstring(L, "%s expected, got %s"u8, HksPrintfArg.Str(tname), HksPrintfArg.Str(hks_typename_idx(L, narg))));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00981f10: LUI_CoD_PushDvarValue_desc (L in ESI, the dvar_t * in EDI). NULL dvar, or type - 1 above 0xb,
    // pushes nil. type (006e3030) and current (00454a80, 16 bytes at +0x18) are read first.
    //   1 bool     -> boolean (byte current.enabled)       returns 1
    //   2 float    -> number                               returns 1
    //   3 vec2     -> 2 numbers                            returns 2
    //   4, 11, 12  -> 3 numbers (vec3 / linear colour)     returns 3
    //   5 vec4     -> 4 numbers                            returns 4
    //   6, 7 int / enum -> number (float)integer           returns 1
    //   8 string   -> pushstring(current.string)           returns 1
    //   9 colour   -> 006d7850 Dvar_GetUnpackedColor, 4 numbers, returns 4
    //   10 int64   -> pushstring(va("%lli", current))      returns 1
    // ===========================================================================================================
    static int LUI_CoD_PushDvarValue_desc(uint L, uint dvar)
    {
        if (dvar == 0)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        int type = DvarType(dvar);
        Span<byte> current = stackalloc byte[16];
        DvarCurrent(dvar, current);
        int n;
        switch (type)
        {
            case LuiCodDvarType.BOOL:
                lui_t0_pushboolean(L, current[0]);
                return 1;
            case LuiCodDvarType.FLOAT:
                lui_t0_pushnumber(L, BitConverter.ToSingle(current));
                return 1;
            case LuiCodDvarType.FLOAT_2:
                n = 2;
                break;
            case LuiCodDvarType.FLOAT_3:
            case LuiCodDvarType.LINEAR_COLOR_RGB:
            case LuiCodDvarType.COLOR_XYZ_TO_RGB:
                n = 3;
                break;
            case LuiCodDvarType.FLOAT_4:
                n = 4;
                break;
            case LuiCodDvarType.INT:
            case LuiCodDvarType.ENUM:
                lui_t0_pushnumber(L, BitConverter.ToInt32(current));
                return 1;
            case LuiCodDvarType.STRING:
                lui_t0_pushstring(L, DvarCurrentString(dvar));
                return 1;
            case LuiCodDvarType.COLOR:
            {
                Span<float> v = stackalloc float[4];
                LUI_CoD_T0Seam_DvarGetUnpackedColor(dvar, v);
                uint top = L_top(L);
                for (int i = 0; i < 4; ++i)
                    setobj(top + (uint)i * 8, HksObject.Number(v[i]));
                L_settop(L, top + 32);
                return 4;
            }
            case LuiCodDvarType.INT64:
            {
                // t6mp 00981f97: va("%lli" (00c00d68), lo, hi).
                byte[] text = hks_sprintf("%lli"u8, [BitConverter.ToInt64(current)]);
                lui_t0_pushstring(L, LuiCStr.Copy(text));
                return 1;
            }
            default:
                lui_t0_pushnil(L);
                return 1;
        }
        uint t = L_top(L);
        for (int i = 0; i < n; ++i)
            setobj(t + (uint)i * 8, HksObject.Number(BitConverter.ToSingle(current[(i * 4)..])));
        L_settop(L, t + (uint)n * 8);
        return n;
    }

    // The argument test of DvarMetatable.get / getDomainEnumStrings: exactly one argument (byte span & ~7 == 8) that is
    // a userdata or a light userdata.
    static bool lui_t0_single_udata_arg(uint L)
    {
        uint @base = L_base(L);
        if (L_argbytes(L) != 8 || @base >= L_top(L))
            return false;
        uint tag = M.U32(@base) & 0xf;
        return tag == HKS_TUSERDATA || tag == HKS_TLIGHTUSERDATA;
    }

    // ===========================================================================================================
    // t6mp 00982130: DvarMetatable.get (luaL_Reg 00c8e024 entry "get"; LUI_Cod_LuaCall_DvarGet). Exactly one
    // argument that is a userdata or light userdata -> luaL_checkudata(1, "DvarMetatable") (00bee820); non-NULL ->
    // push the value of the dvar_t * it holds (00981f10). Anything else pushes nil. Returns what was pushed.
    // ===========================================================================================================
    [LuiCodFunction(0x00982130)]
    public static int LUI_Cod_LuaCall_DvarGet(uint L)
    {
        if (lui_t0_single_udata_arg(L))
        {
            uint ud = lui_t0_checkudata(L, 1, "DvarMetatable"u8);
            if (ud != 0)
                return LUI_CoD_PushDvarValue_desc(L, M.U32(ud));
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097eca0: DvarMetatable.set (luaL_Reg 00c8e024 entry "set"). At least two arguments whose first is a
    // userdata or light userdata -> luaL_checkudata(1, "DvarMetatable"); non-NULL -> 0097e660(the dvar_t * it holds).
    // Returns 1 whatever happened (nothing is pushed: the top slot, the last argument, is the result).
    // ===========================================================================================================
    [LuiCodFunction(0x0097eca0)]
    public static int LUI_Cod_LuaCall_DvarSet(uint L)
    {
        uint @base = L_base(L);
        if ((int)L_argbytes(L) >= 0x10 && @base < L_top(L))
        {
            uint tag = M.U32(@base) & 0xf;
            if (tag == HKS_TUSERDATA || tag == HKS_TLIGHTUSERDATA)
            {
                uint ud = lui_t0_checkudata(L, 1, "DvarMetatable"u8);
                if (ud != 0)
                    _ = LUI_CoD_SetDvarFromLua_desc(L, M.U32(ud));
            }
        }
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097e660 (descriptive LUI_CoD_SetDvarFromLua; L in ESI): by the dvar's type (006e3030; NULL or a type
    // outside 1..12 -> false), with the argument count counted from base (argument 1 is the dvar):
    //   BOOL (1): 2 arguments, argument 2 a number (00434d30) or a boolean -> Dvar_SetBool(toboolean) (0059d510);
    //   FLOAT (2): 2 arguments, argument 2 a number -> Dvar_SetFloat(tonumber) (00508300);
    //   FLOAT_2 (3): 3 arguments, 2..3 numbers -> Dvar_SetVec2 (006eca50);
    //   FLOAT_3 (4), LINEAR_COLOR_RGB (11), COLOR_XYZ_TO_RGB (12): 4 arguments, 2..4 numbers -> Dvar_SetVec3 (004060e0);
    //   FLOAT_4 (5): 5 arguments, 2..5 numbers -> Dvar_SetVec4 (004d9eb0);
    //   INT (6), ENUM (7), COLOR (9): 2 arguments, argument 2 a number -> Dvar_SetInt(_ftol2(tonumber)) (004100c0);
    //   STRING (8): 2 arguments, argument 2 a string or number -> Dvar_SetString(tolstring) (0047f0a0);
    //   INT64 (10): 2 arguments; a string or number -> Dvar_SetInt64(_atoi64(tolstring)) (00653bd0 -> 00a73015,
    //     00642760); otherwise a number (00434d30) -> Dvar_SetInt64(_ftol2 64-bit(tonumber)) (00a74f16).
    // A failed argument test returns false; a set returns true.
    // ===========================================================================================================
    static bool LUI_CoD_SetDvarFromLua_desc(uint L, uint dvar)
    {
        if (dvar == 0)
            return false;
        int type = DvarType(dvar);
        uint @base = L_base(L), top = L_top(L);
        uint argBytes = L_argbytes(L);
        var set = DvarSetters;

        bool Numbers(int count)
        {
            for (int i = 1; i < count; ++i)
            {
                uint o = @base + (uint)i * 8;
                if (o >= top || !lui_cod_isnumber_obj(L, o))
                    return false;
            }
            return true;
        }

        float Number(int i)
        {
            uint o = @base + (uint)i * 8;
            return o < L_top(L) ? hks_tonumber_obj(L, o) : 0.0f;
        }

        uint arg2 = @base + 8;
        uint arg2Tag = arg2 < top ? M.U32(arg2) & 0xf : HKS_TNIL;
        switch (type)
        {
            case LuiCodDvarType.BOOL:
            {
                if (argBytes != 0x10)
                    return false;
                if (!(arg2 < top && lui_cod_isnumber_obj(L, arg2)) && !(arg2 < top && arg2Tag == HKS_TBOOLEAN))
                    return false;
                // The inline toboolean: absent, nil or false -> 0.
                bool value = arg2 < top && arg2Tag != HKS_TNIL && !(arg2Tag == HKS_TBOOLEAN && M.U32(arg2 + 4) == 0);
                set.SetBool(dvar, value);
                return true;
            }
            case LuiCodDvarType.FLOAT:
                if (argBytes != 0x10 || !Numbers(2))
                    return false;
                set.SetFloat(dvar, Number(1));
                return true;
            case LuiCodDvarType.FLOAT_2:
                if (argBytes != 0x18 || !Numbers(3))
                    return false;
                set.SetVec(dvar, [Number(1), Number(2)]);
                return true;
            case LuiCodDvarType.FLOAT_3:
            case LuiCodDvarType.LINEAR_COLOR_RGB:
            case LuiCodDvarType.COLOR_XYZ_TO_RGB:
                if (argBytes != 0x20 || !Numbers(4))
                    return false;
                set.SetVec(dvar, [Number(1), Number(2), Number(3)]);
                return true;
            case LuiCodDvarType.FLOAT_4:
                if (argBytes != 0x28 || !Numbers(5))
                    return false;
                set.SetVec(dvar, [Number(1), Number(2), Number(3), Number(4)]);
                return true;
            case LuiCodDvarType.INT:
            case LuiCodDvarType.ENUM:
            case LuiCodDvarType.COLOR:
                if (argBytes != 0x10 || !Numbers(2))
                    return false;
                set.SetInt(dvar, hks_ftoi_trunc(Number(1)));
                return true;
            case LuiCodDvarType.STRING:
            {
                if (argBytes != 0x10 || arg2 >= top || (arg2Tag != HKS_TSTRING && arg2Tag != HKS_TNUMBER))
                    return false;
                LuiCStr text = LuiCStr.Vm(hks_tolstring(L, arg2, out _));
                set.SetString(dvar, text.IsNull ? default : text.Bytes);
                return true;
            }
            case LuiCodDvarType.INT64:
            {
                if (((top - @base) >> 3) != 2)
                    return false;
                if (arg2 < top && (arg2Tag == HKS_TSTRING || arg2Tag == HKS_TNUMBER))
                {
                    LuiCStr text = LuiCStr.Vm(hks_tolstring(L, arg2, out _));
                    set.SetInt64(dvar, CRuntime_atoi64(text.IsNull ? default : text.Bytes));
                    return true;
                }
                if (arg2 >= top || !lui_cod_isnumber_obj(L, arg2))
                    return false;
                set.SetInt64(dvar, (long)Number(1));
                return true;
            }
            default:
                return false;
        }
    }

    // ===========================================================================================================
    // t6mp 0097ecf0: DvarMetatable.getDomainEnumStrings. Exactly one userdata or light-userdata argument checked
    // against "DvarMetatable". For a valid wrapped dvar, 0042e560 reads stringCount (+0x48), 004e9810 the strings
    // (+0x4c), and 00589020 writes each string into a new table at 1..stringCount. Invalid arguments push nil. Both
    // paths return one result.
    // ===========================================================================================================
    [LuiCodFunction(0x0097ecf0)]
    public static int LUI_Cod_LuaCall_DvarGetDomainEnumStrings(uint L)
    {
        if (lui_t0_single_udata_arg(L))
        {
            uint ud = lui_t0_checkudata(L, 1, "DvarMetatable"u8);
            if (ud != 0)
            {
                uint dvar = M.U32(ud);
                int count = dvar != 0 ? DvarEnumStringCount(dvar) : 0;
                hks_createtable(L, 0, 0);
                for (int i = 0; i < count; ++i)
                {
                    lui_t0_pushnumber(L, i + 1);
                    lui_t0_pushstring(L, DvarEnumString(dvar, i));
                    uint top = L_top(L);
                    hks_settable(L, top - 24, top - 16, top - 8);
                    L_settop(L, L_top(L) - 16);
                }
                return 1;
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }
}
