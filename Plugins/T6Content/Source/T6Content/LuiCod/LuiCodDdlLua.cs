using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// ddl_lua.obj as t6mp compiles it: the DDL userdata the front end reads and writes profile / stats buffers through
// (DDL_LUI_Init 004a8120 installs the metatables, LuiCodRegister.cs), and the Engine bindings that hand one out
// (Engine.GetPlayerExeGamerProfile 0097cec0 / GetPlayerCommonGamerProfile 0097cee0). Transcribed from the decrypted
// t6mp image (an address banner above every function); the reference's lui_cod_seam_client.cpp "RECOVERY FIX"
// bodies were read for orientation only (they differ from t6mp: e.g. the array metatable tests member->enumIndex,
// not externalIndex).
//
// The userdata (0x1c bytes, 004824b0): +0x00..+0x0c the first four dwords of a ddlState_t {absoluteOffset, arrayIndex,
// member, ddl}; +0x10 the state's returnCode (never initialised: the functions that take &ud->state write it);
// +0x14 the buffer size; +0x18 the buffer (a uchar *). The buffer word holds the retail address of the buffer (the
// gamer profile's s_gpGlob buffers: 024dbfc8 / 024dc3b0), and LuiCodEngine.ddlBuffers_desc maps it to the port's
// managed buffer: the userdata's bytes are retail's.
//
// Three metatables (registry names 00c0af64 / 00c3ce20 / 00c1bb8c): a struct / enum / enum-indexed array ("parent",
// __index by member name), an array with no index yet ("array", __index by number, __len), a leaf ("leaf",
// __index = {set, get, increment}); the global ddlpairs iterates an array.
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>The buffers a DDL userdata can name (userdata +0x18): the retail address of each (a .bss buffer) and the
    /// port's managed buffer for it. Registered by whoever hands the address to Lua.</summary>
    public readonly Dictionary<uint, byte[]> ddlBuffers_desc = new();
}

internal static partial class LuiCodFunctions
{
    // LUI_DDLUserData (004824b0).
    const uint DDLUD_absoluteOffset = 0x00, DDLUD_arrayIndex = 0x04, DDLUD_member = 0x08, DDLUD_ddl = 0x0c,
        DDLUD_returnCode = 0x10, DDLUD_size = 0x14, DDLUD_buffer = 0x18, DDLUD_Size = 0x1c;

    static readonly byte[] s_ddlParentMetatable = "ddlParentMetatable"u8.ToArray();   // 00c0af64
    static readonly byte[] s_ddlArrayMetatable = "ddlArrayMetatable"u8.ToArray();     // 00c3ce20
    static readonly byte[] s_ddlLeafMetatable = "ddlLeafMetatable"u8.ToArray();       // 00c1bb8c

    /// <summary>t6mp 007feb00: the ddlpairs iterator's C function (debug name "DDL_LUI_ArrayIteratorClosure",
    /// 00bcf690).</summary>
    public const uint DDL_LUI_ArrayIteratorClosure_Address = 0x007feb00;

    // ---- the userdata's state (&ud->state: its four dwords plus the returnCode word) ----------------------------------

    static LuiCodDdlState DDL_LUI_State(uint ud) => new()
    {
        absoluteOffset = M.I32(ud + DDLUD_absoluteOffset),
        arrayIndex = M.I32(ud + DDLUD_arrayIndex),
        member = M.U32(ud + DDLUD_member),
        ddl = M.U32(ud + DDLUD_ddl),
        returnCode = M.I32(ud + DDLUD_returnCode),
    };

    /// <summary>The returnCode a callee wrote through &amp;ud->state.</summary>
    static void DDL_LUI_StoreReturnCode(uint ud, in LuiCodDdlState state) => M.W32(ud + DDLUD_returnCode, (uint)state.returnCode);

    /// <summary>The managed buffer behind ud->buffer (a retail address the port registered).</summary>
    static byte[] DDL_LUI_Buffer(uint ud)
    {
        uint address = M.U32(ud + DDLUD_buffer);
        if (!LuiCodEngine.Current.ddlBuffers_desc.TryGetValue(address, out byte[]? buffer))
            throw new HksTrapException(0x004824cc, $"DDL userdata buffer {address:x8} is not a buffer the port registered");
        return buffer;
    }

    /// <summary>The prologue every DDL_LUI_* function shares after luaL_checkudata: a userdata with a buffer and a
    /// positive size.</summary>
    static bool DDL_LUI_Valid(uint ud) => ud != 0 && M.U32(ud + DDLUD_buffer) != 0 && M.I32(ud + DDLUD_size) > 0;

    /// <summary>Argument 1 is a userdata or a light userdata (tag 7 / 2).</summary>
    static bool DDL_LUI_IsUserData(uint L, uint o)
    {
        uint t = M.U32(o) & 0xf;
        return t == HKS_TUSERDATA || t == HKS_TLIGHTUSERDATA;
    }

    // ===========================================================================================================
    // t6mp 004824b0: DDL_LUI_CreateUserData_desc(L, state, buffer, size): newuserdata(L, 0x1c) (00471000); +0x18 =
    // buffer, +0x14 = size; the state's four dwords copied by 0068d790 (offset, arrayIndex, ddl, member; returnCode
    // left as the allocation holds it). The metatable: a member with arraySize > 1, arrayIndex -1 and enumIndex -1
    // (+0x24) -> "ddlArrayMetatable"; else a NULL member or a struct (8) / enum (9) -> "ddlParentMetatable"; else
    // 0040dcd0 (arraySize > 1, enumIndex != -1, arrayIndex -1: an enum-indexed array) -> "ddlParentMetatable"; else
    // "ddlLeafMetatable". luaL_getmetatable (006e7b40), then lua_setmetatable (00556de0) on top-2 / top-1 and pop 1,
    // only when top - 2 is not below base.
    // ===========================================================================================================
    public static void DDL_LUI_CreateUserData_desc(uint L, in LuiCodDdlState state, uint buffer, int size)
    {
        uint ud = Lui.Lui.hksi_lua_newuserdata(L, DDLUD_Size);
        M.W32(ud + DDLUD_buffer, buffer);
        M.W32(ud + DDLUD_size, (uint)size);
        M.W32(ud + DDLUD_absoluteOffset, (uint)state.absoluteOffset);
        M.W32(ud + DDLUD_arrayIndex, (uint)state.arrayIndex);
        M.W32(ud + DDLUD_ddl, state.ddl);
        M.W32(ud + DDLUD_member, state.member);
        byte[] metatable;
        uint member = state.member;
        if (member != 0 && MemberArraySize(member) > 1 && state.arrayIndex == -1 && MemberEnumIndex(member) == -1)
            metatable = s_ddlArrayMetatable;
        else if (member == 0 || MemberType(member) == DDL_STRUCT_TYPE || MemberType(member) == DDL_ENUM_TYPE ||
                 DDL_IsEnumIndexedArray_desc(state))
            metatable = s_ddlParentMetatable;
        else
            metatable = s_ddlLeafMetatable;
        lui_t0_getregistryfield(L, metatable);
        uint top = L_top(L);
        if (top - 16 >= L_base(L))
        {
            hks_setmetatable(L, top - 16, top - 8);
            L_settop(L, L_top(L) - 8);
        }
    }

    // t6mp 0040dcd0: member->arraySize > 1, member->enumIndex (+0x24) != -1 and state->arrayIndex == -1.
    static bool DDL_IsEnumIndexedArray_desc(in LuiCodDdlState state)
    {
        uint member = state.member;
        return MemberArraySize(member) > 1 && MemberEnumIndex(member) != -1 && state.arrayIndex == -1;
    }

    // ===========================================================================================================
    // t6mp 007fea10: DDL_LUI_ParentIndex (ddlParentMetatable.__index): exactly two arguments, the first a (light)
    // userdata, the second a string or a number; luaL_checkudata(1, "ddlParentMetatable") (005729f0) with a buffer
    // and a positive size; name = lua_tolstring(arg 2) (006a15c0: a number becomes its string in place), non-NULL and
    // non-empty; DDL_MoveTo(&ud->state, &child, 1, name) (005f3ae0; child is an uninitialised local that MoveTo
    // fills) -> a new userdata on the same buffer and size. Anything else pushes nil. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_ParentIndex_Address)]
    public static int DDL_LUI_ParentIndex(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 0x10 && @base < top && DDL_LUI_IsUserData(L, @base) && @base + 8 < top &&
            (M.U32(@base + 8) & 0xf) is HKS_TSTRING or HKS_TNUMBER)
        {
            uint ud = lui_t0_checkudata(L, 1, s_ddlParentMetatable);
            if (DDL_LUI_Valid(ud) && L_base(L) + 8 < L_top(L))
            {
                uint name = hks_tolstring(L, L_base(L) + 8, out _);
                if (name != 0 && M.U8(name) != 0)
                {
                    var from = DDL_LUI_State(ud);
                    var child = default(LuiCodDdlState);
                    if (DDL_MoveTo(from, ref child, LuiCStr.Vm(name).Bytes.ToArray()))
                    {
                        DDL_LUI_CreateUserData_desc(L, child, M.U32(ud + DDLUD_buffer), M.I32(ud + DDLUD_size));
                        return 1;
                    }
                }
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00698c40: DDL_LUI_ArrayIndex (ddlArrayMetatable.__index): exactly two arguments, a (light) userdata and a
    // number (00434d30); luaL_checkudata(1, "ddlArrayMetatable") with a buffer and a positive size; argument 2 still a
    // number; index = _ftol2(tonumber(arg 2)); index < member->arraySize (signed: no lower bound) ->
    // DDL_MoveToIndex(&ud->state, index, &child, 1) (00653580) -> a new userdata on the same buffer. Else nil.
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_ArrayIndex_Address)]
    public static int DDL_LUI_ArrayIndex(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 0x10 && @base < top && DDL_LUI_IsUserData(L, @base) && @base + 8 < top &&
            lui_cod_isnumber_obj(L, @base + 8))
        {
            uint ud = lui_t0_checkudata(L, 1, s_ddlArrayMetatable);
            if (DDL_LUI_Valid(ud) && L_base(L) + 8 < L_top(L) && lui_cod_isnumber_obj(L, L_base(L) + 8))
            {
                int index = lui_t0_tointeger(L, 2);
                var from = DDL_LUI_State(ud);
                var child = default(LuiCodDdlState);
                if (index < MemberArraySize(from.member) && DDL_MoveToIndex(from, index, ref child, true))
                {
                    DDL_LUI_CreateUserData_desc(L, child, M.U32(ud + DDLUD_buffer), M.I32(ud + DDLUD_size));
                    return 1;
                }
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 005cbd50: DDL_LUI_ArrayLen (ddlArrayMetatable.__len): exactly two arguments (Lua's __len passes the
    // operand twice), the first a (light) userdata; luaL_checkudata(1, "ddlArrayMetatable") with a buffer and a
    // positive size -> the number (float)member->arraySize. Else nil. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_ArrayLen_Address)]
    public static int DDL_LUI_ArrayLen(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 0x10 && @base < top && DDL_LUI_IsUserData(L, @base))
        {
            uint ud = lui_t0_checkudata(L, 1, s_ddlArrayMetatable);
            if (DDL_LUI_Valid(ud))
            {
                lui_t0_pushnumber(L, MemberArraySize(M.U32(ud + DDLUD_member)));
                return 1;
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00585a40: DDL_LUI_LeafGet (ddlLeafMetatable.get): exactly one argument, a (light) userdata;
    // luaL_checkudata(1, "ddlLeafMetatable") with a buffer and a positive size; DDL_GetValue(&ud->state, &value,
    // buffer) (0054e470) -> 007fedf0 pushes it. Else nil. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_LeafGet_Address)]
    public static int DDL_LUI_LeafGet(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 8 && @base < top && DDL_LUI_IsUserData(L, @base))
        {
            uint ud = lui_t0_checkudata(L, 1, s_ddlLeafMetatable);
            if (DDL_LUI_Valid(ud))
            {
                var state = DDL_LUI_State(ud);
                var value = default(LuiCodDdlValue);
                bool got = DDL_GetValue(ref state, ref value, DDL_LUI_Buffer(ud));
                DDL_LUI_StoreReturnCode(ud, state);
                if (got)
                {
                    DDL_LUI_PushValue_desc(L, state, value);
                    return 1;
                }
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0069a2e0: DDL_LUI_LeafSet (ddlLeafMetatable.set): exactly two arguments, a (light) userdata and a string,
    // a number, or a string lua_isnumber (00434d30) accepts; luaL_checkudata(1, "ddlLeafMetatable") with a buffer and
    // a positive size; 007fece0 converts argument 2 by the member's type (a failure writes nothing); then
    // DDL_SetValue(&ud->state, value, buffer) (00421a60). Returns 1 with nothing pushed (the call's result is the
    // top slot: argument 2).
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_LeafSet_Address)]
    public static int DDL_LUI_LeafSet(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) != 0x10 || @base >= top || !DDL_LUI_IsUserData(L, @base) || @base + 8 >= top)
            return 1;
        uint t = M.U32(@base + 8) & 0xf;
        if (t != HKS_TSTRING && t != HKS_TNUMBER && !lui_cod_isnumber_obj(L, @base + 8))
            return 1;
        uint ud = lui_t0_checkudata(L, 1, s_ddlLeafMetatable);
        if (!DDL_LUI_Valid(ud))
            return 1;
        var state = DDL_LUI_State(ud);
        var value = default(LuiCodDdlValue);
        if (!DDL_LUI_ToValue_desc(L, state, 2, ref value))
            return 1;
        DDL_SetValue(ref state, value, DDL_LUI_Buffer(ud));
        DDL_LUI_StoreReturnCode(ud, state);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 004fc370: DDL_LUI_LeafIncrement (ddlLeafMetatable.increment): exactly two arguments, a (light) userdata
    // and a number (00434d30); luaL_checkudata(1, "ddlLeafMetatable") with a buffer and a positive size; argument 2
    // still a number; DDL_Increment_desc(&ud->state, _ftol2(tonumber(arg 2)), buffer) (004259c0). Returns 1 with
    // nothing pushed.
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_LeafIncrement_Address)]
    public static int DDL_LUI_LeafIncrement(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) != 0x10 || @base >= top || !DDL_LUI_IsUserData(L, @base) || @base + 8 >= top ||
            !lui_cod_isnumber_obj(L, @base + 8))
            return 1;
        uint ud = lui_t0_checkudata(L, 1, s_ddlLeafMetatable);
        if (!DDL_LUI_Valid(ud) || L_base(L) + 8 >= L_top(L) || !lui_cod_isnumber_obj(L, L_base(L) + 8))
            return 1;
        int amount = lui_t0_tointeger(L, 2);
        var state = DDL_LUI_State(ud);
        DDL_Increment_desc(ref state, amount, DDL_LUI_Buffer(ud));
        DDL_LUI_StoreReturnCode(ud, state);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 007fec30: DDL_LUI_ArrayIterator (the global ddlpairs): exactly one argument, a (light) userdata;
    // luaL_checkudata(1, "ddlArrayMetatable") with a buffer and a positive size -> pushes the C closure 007feb00
    // ("DDL_LUI_ArrayIteratorClosure", no upvalues; 005b5ed0), a copy of argument 1 and the number 0; returns 3.
    // Else nil, 1.
    // ===========================================================================================================
    [LuiCodFunction(LuiCod.DDL_LUI_ArrayIterator_Address)]
    public static int DDL_LUI_ArrayIterator(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 8 && @base < top && DDL_LUI_IsUserData(L, @base))
        {
            uint ud = lui_t0_checkudata(L, 1, s_ddlArrayMetatable);
            if (ud != 0 && M.U32(ud + DDLUD_buffer) != 0 && M.I32(ud + DDLUD_size) > 0)
            {
                hks_pushcclosure(L, DDL_LUI_ArrayIteratorClosure_Address, 0, "DDL_LUI_ArrayIteratorClosure"u8.ToArray(), 0);
                uint slot = L_top(L);
                setobj(slot, getobj(L_base(L)));
                M.W32(slot + 8, HKS_TNUMBER);
                M.WF32(slot + 12, 0.0f);
                L_settop(L, slot + 16);
                return 3;
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 007feb00: DDL_LUI_ArrayIteratorClosure: exactly two arguments, a (light) userdata and a number;
    // luaL_checkudata(1, "ddlArrayMetatable") with a buffer and a positive size; index = _ftol2(tonumber(arg 2))
    // (0 when absent), not negative and below member->arraySize; DDL_MoveToIndex(&ud->state, index, &child, 1) ->
    // pushes the number index (as retail: the control value is returned unchanged, not advanced) and a new userdata
    // for the element; returns 2. Else nil, 1.
    // ===========================================================================================================
    [LuiCodFunction(DDL_LUI_ArrayIteratorClosure_Address)]
    public static int DDL_LUI_ArrayIteratorClosure(uint L)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 0x10 && @base < top && DDL_LUI_IsUserData(L, @base) && @base + 8 < top &&
            lui_cod_isnumber_obj(L, @base + 8))
        {
            uint ud = lui_t0_checkudata(L, 1, s_ddlArrayMetatable);
            if (DDL_LUI_Valid(ud))
            {
                int index = lui_t0_tointeger(L, 2);
                var from = DDL_LUI_State(ud);
                var child = default(LuiCodDdlState);
                if (index >= 0 && index < MemberArraySize(from.member) && DDL_MoveToIndex(from, index, ref child, true))
                {
                    lui_t0_pushnumber(L, index);
                    DDL_LUI_CreateUserData_desc(L, child, M.U32(ud + DDLUD_buffer), M.I32(ud + DDLUD_size));
                    return 2;
                }
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 007fedf0: DDL_LUI_PushValue_desc (value in EAX, state in ECX, L in ESI): no member or a type outside 0..7:
    // nil. By type (jump table 007feebc): BYTE / SHORT / INT (0, 1, 3) -> the number (float)(int)value (cvtdq2ps);
    // UINT (2) -> the number when value <= 0x7fffffff, else the string va("%u", value) (00bf6098); INT64 (4) -> the
    // string va("%llu", value); FLOAT / FIXEDPOINT (5, 6) -> the number; STRING (7) -> lua_pushstring(value)
    // (006c0ed0, NULL -> nil).
    // ===========================================================================================================
    static void DDL_LUI_PushValue_desc(uint L, in LuiCodDdlState state, in LuiCodDdlValue value)
    {
        if (state.member == 0)
        {
            lui_t0_pushnil(L);
            return;
        }
        switch (MemberType(state.member))
        {
            case 0:
            case 1:
            case DDL_INT_TYPE:
                lui_t0_pushnumber(L, (int)value.w0);
                return;
            case 2:
                if (value.w0 <= 0x7fffffffu)
                    lui_t0_pushnumber(L, (int)value.w0);
                else
                    lui_t0_pushstring(L, LuiCodSeam.va("%u"u8, value.w0));
                return;
            case 4:
                lui_t0_pushstring(L, LuiCodSeam.va("%llu"u8, (long)(((ulong)value.w1 << 32) | value.w0)));
                return;
            case DDL_FLOAT_TYPE:
            case DDL_FIXEDPOINT_TYPE:
                lui_t0_pushnumber(L, BitConverter.UInt32BitsToSingle(value.w0));
                return;
            case DDL_STRING_TYPE:
                lui_t0_pushstring(L, value.stringValue);
                return;
            default:
                lui_t0_pushnil(L);
                return;
        }
    }

    // ===========================================================================================================
    // t6mp 007fece0: DDL_LUI_ToValue_desc (state in EAX, L in EDI, index in ESI (2), value pushed): no member or a
    // type outside 0..7: 0. By type (jump table 007fedd0): BYTE / SHORT / INT (0, 1, 3): lua_isnumber (005190a0) ->
    // value = lua_tointeger (00660940); UINT (2): lua_isstring (005d1c10: a string or a number) -> value = 00479020
    // (lua_tostring (0065bf50)), else the BYTE path; INT64 (4): lua_isstring -> value = _atoi64(lua_tostring)
    // (00653bd0 -> _strtoi64 00a79f11); FLOAT / FIXEDPOINT (5, 6): lua_isnumber -> value = (float)lua_tonumber
    // (00559830); STRING (7): lua_isstring -> value = lua_tostring. 1 when converted, else 0.
    // ===========================================================================================================
    static bool DDL_LUI_ToValue_desc(uint L, in LuiCodDdlState state, int index, ref LuiCodDdlValue value)
    {
        if (state.member == 0)
            return false;
        switch (MemberType(state.member))
        {
            case 0:
            case 1:
            case DDL_INT_TYPE:
                return DDL_LUI_ToInteger(L, index, ref value);
            case 2:
                if (!DDL_LUI_IsString(L, index))
                    return DDL_LUI_ToInteger(L, index, ref value);
                value.w0 = DDL_LUI_ParseUnsigned_desc(lui_t0_tostring(L, index));
                return true;
            case 4:
            {
                if (!DDL_LUI_IsString(L, index))
                    return false;
                LuiCStr text = lui_t0_tostring(L, index);
                long v = CRuntime.Atoi64(text.IsNull ? default : text.Bytes);
                value.w0 = (uint)v;
                value.w1 = (uint)(v >> 32);
                return true;
            }
            case DDL_FLOAT_TYPE:
            case DDL_FIXEDPOINT_TYPE:
                if (hks_isnumber_idx(L, index) == 0)
                    return false;
                value.w0 = BitConverter.SingleToUInt32Bits(lui_t0_tonumber(L, index));
                return true;
            case DDL_STRING_TYPE:
                if (!DDL_LUI_IsString(L, index))
                    return false;
                value.stringValue = lui_t0_tostring(L, index);
                return true;
            default:
                return false;
        }
    }

    // 007fed16: lua_isnumber (005190a0) -> value = lua_tointeger (00660940), 1; else 0.
    static bool DDL_LUI_ToInteger(uint L, int index, ref LuiCodDdlValue value)
    {
        if (hks_isnumber_idx(L, index) == 0)
            return false;
        value.w0 = (uint)lui_t0_tointeger(L, index);
        return true;
    }

    // t6mp 005d1c10: lua_isstring for a positive index: the slot below top and a string or a number.
    static bool DDL_LUI_IsString(uint L, int index)
    {
        uint o = lui_t0_arg(L, index);
        if (o == 0)
            return false;
        uint t = M.U32(o) & 0xf;
        return t == HKS_TSTRING || t == HKS_TNUMBER;
    }

    // ===========================================================================================================
    // t6mp 00479020 (descriptive name): a NULL or empty text -> 0; else the decimal digits of the whole text
    // (strlen): a non-digit -> 0; value = value * 10 + digit, an unsigned wrap (the new value below the old one) ->
    // 0xffffffff.
    // ===========================================================================================================
    static uint DDL_LUI_ParseUnsigned_desc(LuiCStr text)
    {
        if (text.IsNull || text[0] == 0)
            return 0;
        ReadOnlySpan<byte> s = text.Bytes;
        uint value = 0;
        for (int i = 0; i < s.Length; ++i)
        {
            byte c = s[i];
            if (c < (byte)'0' || c > (byte)'9')
                return 0;
            uint old = value;
            value = unchecked(value * 10 + (uint)(sbyte)c - 0x30);
            if (old > value)
                return 0xffffffffu;
        }
        return value;
    }

    // ===========================================================================================================
    // t6mp 004422b0: GamerProfile_GetProfileBuffer_desc(controller, isExe): s_gpGlob.profiles[controller]'s
    // exeSettings (024dbfc8 + controller * 0x7d3) when isExe, else its commonSettings (024dc3b0 + ...). The port
    // registers the address with the managed buffer for the DDL userdata.
    // ===========================================================================================================
    static uint GamerProfile_GetProfileBuffer_desc(int controllerIndex, bool isExe)
    {
        if (controllerIndex != 0)
            throw new HksTrapException(0x004422b0, $"GamerProfile_GetProfileBuffer: controller {controllerIndex} (the PC has one profile)");
        var e = LuiCodEngine.Current;
        uint address = isExe ? 0x024dbfc8u : 0x024dc3b0u;
        e.ddlBuffers_desc[address] = isExe ? e.GamerProfile.exeSettings : e.GamerProfile.commonSettings;
        return address;
    }

    // ===========================================================================================================
    // t6mp 0097ce30 (EDI = isExe, ESI = L; the shared body of 0097cec0 / 0097cee0): exactly one argument, a number
    // (00434d30); controller = _ftol2(tonumber(arg 1)) in [0, 1); buffer = 004422b0(controller, isExe) (never NULL);
    // 004824b0(L, 0068c080(isExe) (the exe root state 024dc7b8, else the common root state 024dc7a0), buffer, 1000).
    // Anything else pushes nil. Returns 1.
    // ===========================================================================================================
    static int LUI_CoD_PushPlayerGamerProfile_desc(uint L, bool isExe)
    {
        uint @base = L_base(L), top = L_top(L);
        if (L_argbytes(L) == 8 && @base < top && lui_cod_isnumber_obj(L, @base))
        {
            int controller = lui_t0_tointeger(L, 1);
            if (controller >= 0 && controller < 1)
            {
                uint buffer = GamerProfile_GetProfileBuffer_desc(controller, isExe);
                var profile = LuiCodEngine.Current.GamerProfile;
                DDL_LUI_CreateUserData_desc(L, isExe ? profile.exeProfileRootState : profile.commonProfileRootState, buffer, 1000);
                return 1;
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }

    // t6mp 0097cec0: LUI_CoD_LuaCall_GetPlayerExeGamerProfile: 0097ce30 with isExe 1.
    [LuiCodFunction(0x0097cec0)]
    public static int LUI_CoD_LuaCall_GetPlayerExeGamerProfile(uint L) => LUI_CoD_PushPlayerGamerProfile_desc(L, true);

    // t6mp 0097cee0: LUI_CoD_LuaCall_GetPlayerCommonGamerProfile: 0097ce30 with isExe 0.
    [LuiCodFunction(0x0097cee0)]
    public static int LUI_CoD_LuaCall_GetPlayerCommonGamerProfile(uint L) => LUI_CoD_PushPlayerGamerProfile_desc(L, false);
}
