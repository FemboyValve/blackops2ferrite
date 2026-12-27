using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The one C function of the UIExpression table: LUI_CoD_LuaCall_UIExpression (t6mp 00981b00), transcribed from the
// reference's lui_cod_uiexpression.cpp (S8-REG). LUI::LUI_CoD_RegisterUIExpressions (00981e70) creates the table: one
// C closure of this function per g_expFunctionNames entry (444 names, t6mp 00d60aa0, LuiCodRegister.ExpressionNames.g.cs),
// its single upvalue the number name index + 0x18 (the rpnFunctions index).
// ============================================================================

internal static partial class LuiCod
{
    static readonly byte[] s_debugNameUIExpression = "( lua_CFunction )LUI_CoD_LuaCall_UIExpression"u8.ToArray();

    // ===========================================================================================================
    // t6mp 00981e70: LUI::LUI_CoD_RegisterUIExpressions (prototype ?LUI_CoD_RegisterUIExpressions@LUI@@YAXXZ,
    // validated: t6mp creates one table, walks the NULL-terminated name array 00d60aa0 (bound 0x400), pushes the
    // number index + 0x18 as the single upvalue of a C closure 00981b00 named
    // "( lua_CFunction )LUI_CoD_LuaCall_UIExpression", setfield(-2, name), then setfield(globals, "UIExpression")).
    // The upvalue is pushed inline: tag word 3 then (float)(i + 0x18), no stack check.
    // ===========================================================================================================
    public static void LUI_CoD_RegisterUIExpressions()
    {
        hks_createtable(Lui.Lui.LUI_luaVM, 0, 0);
        int i = 0;
        do
        {
            uint L = Lui.Lui.LUI_luaVM;
            if (i >= g_expFunctionNames.Length)   // the NULL terminator
                break;
            L_push(L, HksObject.Number(i + 0x18));
            hks_pushcclosure(Lui.Lui.LUI_luaVM, LUI_CoD_LuaCall_UIExpression_Address, 1, s_debugNameUIExpression, 0);
            hks_setfield(Lui.Lui.LUI_luaVM, -2, g_expFunctionNames[i]);
            i = i + 1;
        } while (i < 0x400);
        hks_setfield(Lui.Lui.LUI_luaVM, HKS_GLOBALSINDEX, "UIExpression"u8);
    }
}
internal static class LuiCodUiExpression
{
    /// <summary>
    /// The index-form accessor 00981b00 inlines (index2adr with pseudo-indices, then base + idx - 1 &lt; top for
    /// positive and top + idx &gt;= base for negative indices; an empty slot yields NULL).
    /// </summary>
    static uint lui_cod_index2adr_or_null(uint L, int idx)
    {
        if (idx < -9999)
            return hks_index2adr(L, idx);
        uint @base = M.U32(L + HL.lua_State.@base);
        if (idx < 1)
        {
            if (idx < 0)
            {
                uint o = unchecked(L_top(L) + (uint)(idx * 8));
                if (@base <= o)
                    return o;
            }
            return 0;
        }
        uint p = unchecked(@base + (uint)((idx - 1) * 8));
        return p < L_top(L) ? p : 0;
    }

    // t6mp 00559830: lua_tonumber (00438890 on the slot, 0 when empty).
    static float lui_cod_tonumber_idx(uint L, int idx)
    {
        uint o = lui_cod_index2adr_or_null(L, idx);
        return o == 0 ? 0.0f : hks_tonumber_obj(L, o);
    }

    // t6mp 00660940: lua_tointeger (00438890 then _ftol2, a truncation; 0 when empty).
    static int lui_cod_tointeger_idx(uint L, int idx)
    {
        uint o = lui_cod_index2adr_or_null(L, idx);
        return o == 0 ? 0 : hks_ftoi_trunc(hks_tonumber_obj(L, o));
    }

    // t6mp 0065bf50: lua_tostring (tolstring(slot, NULL) 006a15c0; NULL when empty).
    static LuiCStr lui_cod_tostring_idx(uint L, int idx)
    {
        uint o = lui_cod_index2adr_or_null(L, idx);
        return o == 0 ? LuiCStr.Null : LuiCStr.Vm(hks_tolstring(L, o, out _));
    }

    // t6mp 00434d30 (lua_isnumber on an object): NUMBER, or a STRING hks_str2number converts.
    static bool lui_cod_isnumber_obj(uint L, uint o)
    {
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TNUMBER)
            return true;
        return (v.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(v.v), out _);
    }

    // ===========================================================================================================
    // t6mp 00981b00: LUI_CoD_LuaCall_UIExpression (transcribed from the disassembly; frame: result Operand at
    // ESP+0x14, the rpnFunctions index at ESP+0x20, the 0x13b4-byte OperandStack at ESP+0x24):
    //   * memset(stack, 0, 0x13b4); numOperandLists = 1; stack[0].operandCount = 0.
    //   * index = _ftol2(tonumber(closure upvalue 1)); nargs = (top - base).
    //   * controller = Com_ControllerIndexes_GetPrimary(); if argument 1 is a number (00434d30), controller =
    //     _ftol2(tonumber(argument 1)).
    //   * Arguments 2..nargs: a NUMBER becomes VAL_INT when the float equals its truncation exactly (FUCOMIP of the
    //     float against FILD of the truncated int), else VAL_FLOAT; a STRING becomes VAL_STRING (the string pointer);
    //     every other type (functions fold to tag 6) is skipped without taking an operand slot.
    //   * rpnFunctions[index](Com_ControllerIndex_GetLocalClientNum(controller), NULL, &stack); GetOperand(&stack,
    //     &result, NULL).
    //   * VAL_INT pushes (float)int (CVTDQ2PS), VAL_FLOAT the float, VAL_STRING the string (nil tag only when NULL);
    //     return 1. Any other type returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00981b00)]
    public static int LUI_CoD_LuaCall_UIExpression(uint L)
    {
        var stack = new LUI_CoD_OperandStack { numOperandLists = 1 };
        stack.stack[0].operandCount = 0;
        uint @base = M.U32(L + HL.lua_State.@base);
        uint closure = M.U32(@base - 8 + 4);
        int index = hks_ftoi_trunc(hks_tonumber_obj(L, closure + (uint)HL.HksCClosure.upvalue));
        int nargs = (int)(L_top(L) - @base) >> 3;
        int controller = LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (@base < L_top(L) && lui_cod_isnumber_obj(L, @base))
            controller = @base < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, @base)) : 0;
        var list0 = stack.stack[0];
        for (int i = 2; i <= nargs; ++i)
        {
            uint o = lui_cod_index2adr_or_null(L, i);
            int tag = o != 0 ? (int)(M.U32(o) & 0xf) : -1;
            if (tag == HKS_TIFUNCTION || tag == HKS_TCFUNCTION)
                tag = (int)HKS_TFUNCTION;
            if (tag == HKS_TNUMBER)
            {
                float f = lui_cod_tonumber_idx(L, i);
                int n = lui_cod_tointeger_idx(L, i);
                ref LUI_CoD_Operand op = ref list0.operands[list0.operandCount];
                if ((double)f == (double)n)
                    op.SetInt(VAL_INT, n);
                else
                    op.SetFloat(f);
                list0.operandCount++;
            }
            else if (tag == HKS_TSTRING)
            {
                ref LUI_CoD_Operand op = ref list0.operands[list0.operandCount];
                op.SetString(lui_cod_tostring_idx(L, i));
                list0.operandCount++;
            }
        }
        int localClientNum = LUI_CoD_Seam_ControllerIndexGetLocalClientNum(controller);
        LUI_CoD_Seam_CallExpressionFunction(index, localClientNum, 0, stack);
        GetOperand(stack, out var result, out _, wantAddress: false);
        switch (result.dataType)
        {
            case VAL_INT:
                L_push(L, HksObject.Number(result.intVal));
                return 1;
            case VAL_FLOAT:
                L_push(L, HksObject.Number(result.floatVal));
                return 1;
            case VAL_STRING:
                if (result.@string.IsNull)
                {
                    uint top = L_top(L);
                    M.W32(top, HKS_TNIL);
                    L_settop(L, top + 8);
                    return 1;
                }
                hks_pushlstring(L, result.@string.Bytes);
                return 1;
            default:
                return 0;
        }
    }
}
