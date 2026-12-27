using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The Dvar table (unit S8-REG, 1:1 from the BlackOps2 reconstruction's lui_cod_pc/lui_cod_dvar.cpp): `Dvar.<name>`
// yields a userdata wrapping the engine dvar_t * whose metatable "DvarMetatable" has __index = {set, get, getString,
// getDomainEnumStrings}. LUI_CoD_RegisterDvarMetatable (t6mp 009823b0), the table builder 00982340 and the __index
// function LUI_CoD_LuaCall_DvarIndex (00982200). The four methods (00c8e024) are binding bodies ([LuiCodFunction]
// 0097eca0 / 00982130 / 00982190 / 0097ecf0, LuiCodRegister.cs); the userdata holds the Dvar's address
// (Dvars.FromAddress resolves it).
// ============================================================================
internal static partial class LuiCod
{
    // t6mp 004a0890: lua_getglobal (descriptive; prototype hksi_lua_getglobal at the same place in
    // LUI_CoD_LuaCall_DvarIndex): reads L->gt first, pushes the name (nil tag when NULL), gettable, the result
    // replaces the key.
    static void lui_cod_getglobal(uint L, ReadOnlySpan<byte> name)
    {
        HksObject gt = getobj(L + HL.lua_State.gt);
        if (Lui.Lui.IsNull(name))
        {
            M.W32(L_top(L), HKS_TNIL);
            L_settop(L, L_top(L) + 8);
        }
        else
        {
            hks_pushlstring(L, name);
        }
        HksObject k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, gt.t, gt.v, k.t, k.v));
    }

    // t6mp 006e7b40: luaL_getmetatable (descriptive): the same shape on the registry (g+0x120/+0x124).
    static void lui_cod_getmetatable(uint L, ReadOnlySpan<byte> tname)
    {
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        if (Lui.Lui.IsNull(tname))
        {
            M.W32(L_top(L), HKS_TNIL);
            L_settop(L, L_top(L) + 8);
        }
        else
        {
            hks_pushlstring(L, tname);
        }
        HksObject k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, reg.t, reg.v, k.t, k.v));
    }

    // ===========================================================================
    // t6mp 00982200: LUI_CoD_LuaCall_DvarIndex (retail name: the closure debug-name string
    // "( lua_CFunction )LUI_CoD_LuaCall_DvarIndex" at 00c1e36c, and prototype ?LUI_CoD_LuaCall_DvarIndex@LUI@@).
    //   (Dvar table, key): exactly two arguments (byte span & ~7 == 0x10), the key a STRING or NUMBER, tolstring
    //   non-empty; otherwise return 1 with nothing pushed. Dvar_FindVar(name) == NULL raises "Dvar %s doesn't exist"
    //   (the name passed twice; the pop after it is unreachable). Otherwise push Dvar (the global), a 4-byte userdata
    //   holding the dvar_t *, setmetatable DvarMetatable, Dvar[dvar name] = the userdata (cached), and leave the
    //   userdata as the one result.
    // ===========================================================================
    [LuiCodFunction(LUI_CoD_LuaCall_DvarIndex_Address)]
    static int LUI_CoD_LuaCall_DvarIndex(uint L)
    {
        uint top = L_top(L);
        uint b = L_base(L);
        uint arg2 = b + 8;
        if (((top - b) & ~7u) != 0x10)
            return 1;
        if (arg2 >= top)
            return 1;
        uint tag = M.U32(arg2) & 0xf;
        if (tag != HKS_TSTRING && tag != HKS_TNUMBER)
            return 1;
        uint name = hks_tolstring(L, arg2, out _);
        if (name == 0 || M.U8(name) == 0)
            return 1;
        uint s = b + 8 < L_top(L) ? hks_tolstring(L, b + 8, out _) : 0;
        var dvar = Dvars.Current.Dvar_FindVar(s == 0 ? default : Lui.Lui.CStr(s));
        if (dvar == null)
        {
            hks_luaL_error(L, "Dvar %s doesn't exist"u8, HksPrintfArg.CStr(name), HksPrintfArg.CStr(name));
            L_settop(L, L_top(L) - 16);
            return 0;
        }
        lui_cod_getglobal(L, "Dvar"u8);
        uint ud = Lui.Lui.hksi_lua_newuserdata(L, 4);
        M.W32(ud, dvar.Address);
        lui_cod_getmetatable(L, "DvarMetatable"u8);
        if (L_base(L) <= L_top(L) - 16)
        {
            // 00556de0 -> 0068a4f0 (lua_setmetatable on the object pair).
            hks_setmetatable(L, L_top(L) - 16, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
        }
        // 009822e6: pushvalue(-1) inline.
        top = L_top(L);
        setobj(top, getobj(top - 8));
        L_settop(L, top + 8);
        hks_setfield(L, -3, Dvars.Dvar_GetName(dvar));
        // 00982309: remove(-2) inline, copying the (popped) slot above top down.
        top = L_top(L);
        setobj(top - 16, getobj(top - 8));
        setobj(top - 8, getobj(top));
        L_settop(L, top - 8);
        return 1;
    }

    static readonly byte[] s_debugNameDvarIndex = "( lua_CFunction )LUI_CoD_LuaCall_DvarIndex"u8.ToArray();

    // t6mp 00c8e024: the DvarMetatable methods.
    static readonly hks_luaL_Reg[] s_dvarMetatableFunctions =
    [
        new("set"u8.ToArray(), LUI_Cod_LuaCall_DvarSet_Address),
        new("get"u8.ToArray(), LUI_Cod_LuaCall_DvarGet_Address),
        new("getString"u8.ToArray(), LUI_Cod_LuaCall_DvarGetString_Address),
        new("getDomainEnumStrings"u8.ToArray(), LUI_Cod_LuaCall_DvarGetDomainEnumStrings_Address),
    ];

    // ===========================================================================
    // t6mp 00982340: LUI_CoD_RegisterDvars (name: prototype ?LUI_CoD_RegisterDvars@LUI@@YAXXZ, validated by body: two
    // createtable, C closure 00982200 as mt.__index, setmetatable when top-2 >= base, setfield(globals, "Dvar")).
    // L arrives in ESI from 009823b0.
    // ===========================================================================
    static void lui_cod_register_dvars(uint L)
    {
        hks_createtable(L, 0, 0);
        hks_createtable(L, 0, 0);
        hks_pushcclosure(L, LUI_CoD_LuaCall_DvarIndex_Address, 0, s_debugNameDvarIndex, 0);
        hks_setfield(L, -2, "__index"u8);
        if (L_base(L) <= L_top(L) - 16)
        {
            hks_setmetatable(L, L_top(L) - 16, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
        }
        hks_setfield(L, HKS_GLOBALSINDEX, "Dvar"u8);
    }

    public static void LUI_CoD_RegisterDvars() => lui_cod_register_dvars(Lui.Lui.LUI_luaVM);

    // ===========================================================================
    // t6mp 009823b0: LUI_CoD_RegisterDvarMetatable (name: prototype ?LUI_CoD_RegisterDvarMetatable@LUI@@, validated:
    // newmetatable "DvarMetatable", "__index" = a new table luaL_register(NULL, 00c8e024), settable, pop 3. The
    // prototype's __tostring / __viz entries are not in t6mp; t6mp calls 00982340 first).
    // ===========================================================================
    public static void LUI_CoD_RegisterDvarMetatable()
    {
        uint L = Lui.Lui.LUI_luaVM;
        lui_cod_register_dvars(L);
        hks_luaL_newmetatable(L, "DvarMetatable"u8);
        hks_pushlstring(L, "__index"u8);
        hks_createtable(L, 0, 0);
        hks_luaL_register(L, null, s_dvarMetatableFunctions);
        SettableTop3Pop2(L);
        L_settop(L, L_top(L) - 8);
    }
}
