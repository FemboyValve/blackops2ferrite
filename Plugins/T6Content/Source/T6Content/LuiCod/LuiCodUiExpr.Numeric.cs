using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

internal static partial class LuiCodUiExpr
{
    // Paired client callbacks 008c3400/008c3520. COMISS and JBE retain the
    // first operand on equality or an unordered comparison, including its
    // signed zero/NaN word; Math.Min/Max have different edge policies.
    static void NumericExtremum(LUI_CoD_OperandStack stack, bool maximum)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount < 1)
        {
            Expression_Error(maximum ? "UI Expression Error: Expected at least 1 parameter to max()\n"u8
                : "UI Expression Error: Expected at least 1 parameter to min()\n"u8);
            PushNumericFloat(stack, 0.0F);
            return;
        }
        if (list.operands[0].dataType is not (VAL_INT or VAL_FLOAT))
            // The retail first-string branch stores to the adjacent stack word,
            // leaving the comparison/result accumulator undefined. Do not invent
            // a deterministic result for an uninitialized native stack value.
            throw new HksTrapException(maximum ? 0x008c3585u : 0x008c3465u,
                "min/max first nonnumeric operand reads an undefined retail accumulator");
        float value = NumericArgument(list.operands[0]);
        for (int index = 1; index < list.operandCount; ++index)
        {
            float next = NumericArgument(list.operands[index]);
            if (maximum ? next > value : value > next) value = next;
        }
        PushNumericFloat(stack, value);
    }

    static float NumericArgument(in LUI_CoD_Operand operand) => operand.dataType switch
    {
        VAL_FLOAT => operand.floatVal,
        VAL_INT => operand.intVal,
        _ => (float)HksCrt.strtod(operand.@string.Bytes, out _),
    };

    static void PushNumericFloat(LUI_CoD_OperandStack stack, float value)
    {
        var list = stack.stack[stack.numOperandLists];
        list.operands[0].SetFloat(value);
        list.operandCount = 1;
        list.operands[1].dataType = VAL_INT;
        ++stack.numOperandLists;
    }

    static readonly LUI_CoD_ExpressionFunction s_NumericMin =
        (_, _, stack) => NumericExtremum(stack, false);
    static readonly LUI_CoD_ExpressionFunction s_NumericMax =
        (_, _, stack) => NumericExtremum(stack, true);
    // 008b36d0 calls the existing Sys_Milliseconds owner and pushes an INT;
    // this is the host clock, independent of cgame/simulation time.
    static readonly LUI_CoD_ExpressionFunction s_Milliseconds =
        (_, _, stack) => lui_t0_expr_push(stack, VAL_INT, T6.Content.Lui.Lui.Sys_Milliseconds());
}
