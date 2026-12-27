using System.Runtime.CompilerServices;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The LUI_CoD Engine binding bodies (LUI_CoD_Functions.obj), the tiers T0 and T1 of tools/lui/golden/tiers.json plus
// the four the MainMenu's addmenu reaches (Engine.LockInput, SetUIActive, PlayMenuMusic, UIExpression.
// GetMaxControllerCount), transcribed from the reference's lui_cod_functions_t0.cpp / lui_cod_functions_t1.cpp.
//
// Each body is a HksCFunction marked [LuiCodFunction(t6mp address)] (LuiCodRegister.cs): LUI_CoD_RegisterFunctions
// (005f0710) stores the address in the Engine table and LUI_CoD_RegisterNatives registers the attributed body at it
// in HksNatives; an address with no body is the registration unit's loud trap.
//
// This file: the index-form accessors retail inlines in every binding (lui_cod_functions_t0.cpp:21-86,
// lui_cod_functions_t1.cpp:46-81).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // ---- lua_State fields ----------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint L_base(uint L) => M.U32(L + HL.lua_State.@base);

    /// <summary>top - base in slots (the byte span / 8).</summary>
    static int L_nargs(uint L) => (int)(L_top(L) - L_base(L)) >> 3;

    /// <summary>(top - base) &amp; ~7, the byte-span test retail makes (e.g. == 8 for exactly one argument).</summary>
    static uint L_argbytes(uint L) => unchecked(L_top(L) - L_base(L)) & ~7u;

    // ---- the index-form accessors (positive indices only) ----------------------------------------------------------

    /// <summary>base + idx - 1 when it is below top, else NULL (0).</summary>
    static uint lui_t0_arg(uint L, int idx)
    {
        uint o = unchecked(L_base(L) + (uint)((idx - 1) * 8));
        return o < L_top(L) ? o : 0;
    }

    /// <summary>`if (base + n &lt; top) { tonumber (00438890); _ftol2 (00a74ee0) } else 0` (a truncation).</summary>
    static int lui_t0_tointeger(uint L, int idx)
    {
        uint o = lui_t0_arg(L, idx);
        return o == 0 ? 0 : hks_ftoi_trunc(hks_tonumber_obj(L, o));
    }

    /// <summary>`if (base + n &lt; top) tolstring(slot, NULL) (006a15c0) else NULL`: numbers are converted in place.</summary>
    static LuiCStr lui_t0_tostring(uint L, int idx)
    {
        uint o = lui_t0_arg(L, idx);
        return o == 0 ? LuiCStr.Null : LuiCStr.Vm(hks_tolstring(L, o, out _));
    }

    /// <summary>tonumber of the slot, 0 when absent (the SetViewport / BlurWorld float reads).</summary>
    static float lui_t0_tonumber(uint L, int idx)
    {
        uint o = lui_t0_arg(L, idx);
        return o == 0 ? 0.0f : hks_tonumber_obj(L, o);
    }

    /// <summary>top->t = NIL; top++ (only the tag word is written).</summary>
    static void lui_t0_pushnil(uint L)
    {
        uint top = L_top(L);
        M.W32(top, HKS_TNIL);
        L_settop(L, top + 8);
    }

    static void lui_t0_pushnumber(uint L, float n) => L_push(L, HksObject.Number(n));

    /// <summary>t6mp 0046b4a0 (lua_pushboolean): tag 1, value (b != 0).</summary>
    static void lui_t0_pushboolean(uint L, int b) => L_push(L, HksObject.Bool(b != 0));

    /// <summary>t6mp 006c0ed0 (lua_pushstring): nil for NULL, else pushlstring(s, strlen(s)).</summary>
    static void lui_t0_pushstring(uint L, LuiCStr s)
    {
        if (s.IsNull)
        {
            lui_t0_pushnil(L);
            return;
        }
        hks_pushlstring(L, s.Bytes);
    }

    /// <summary>
    /// t6mp 00434d30: lua_isnumber on an object pointer (lui_cod.h:162-176): NUMBER, or a STRING that hks_str2number
    /// (00697ce0) converts.
    /// </summary>
    static bool lui_cod_isnumber_obj(uint L, uint o)
    {
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TNUMBER)
            return true;
        return (v.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(v.v), out _);
    }

    /// <summary>The "slot below top and neither nil nor false" test of LockInput / SetUIActive / the key-binding
    /// flags.</summary>
    static bool lui_t1_truthy(uint o, uint top)
    {
        if (o >= top)
            return false;
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TNIL)
            return false;
        return !((v.t & 0xf) == HKS_TBOOLEAN && v.v == 0);
    }
}
