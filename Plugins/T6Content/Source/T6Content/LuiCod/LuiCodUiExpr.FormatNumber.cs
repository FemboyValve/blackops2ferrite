using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// rpnFunctions[378 + 0x18] "FormatNumberWithCommas" (rpnFunctions[402]): recomp 006e71d0 (Engine/src/CIL_library/source_part52.cpp) and its helper
// UI_FormatStringWithCommas 006b1af0 (Game/Client/src/UI/ui_main.cpp). The body is the dedicated-server image's; no locale is read (the comma is a literal ',').
// ============================================================================
internal static partial class LuiCodUiExpr
{
    // ===== 006e71d0: outputString = GetTempString(); GetOperand; FLOAT -> (int) truncation, INT as is, else atoi(string);
    // UI_FormatStringWithCommas(outputString, (longlong)int); one STRING operand. =====
    static void FormatNumberWithCommas(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        byte[] output = GetTempString();
        GetOperand(stack, out var op, out _, wantAddress: false);
        long value = lui_t0_operand_int(op);
        UI_FormatStringWithCommas_desc(output, (ulong)value);
        lui_t0_expr_push_string(stack, LuiCStr.At(output));
    }

    static readonly LUI_CoD_ExpressionFunction s_FormatNumberWithCommas = FormatNumberWithCommas;

    // ===== 006b1af0 UI_FormatStringWithCommas(outputString, value): value % 10 digits are emitted least significant first (a ',' before every group of
    // three after the first), the loop runs at least once (0 -> "0"), then the NUL, then the text is reversed in place. The value is unsigned 64 bit:
    // the body's (longlong) argument is the sign-extended int, so a negative number prints as the 20 digit unsigned value, as in retail. =====
    internal static void UI_FormatStringWithCommas_desc(byte[] output, ulong value)
    {
        int start = 0, p = 0, group = 3;
        do
        {
            int next = group - 1;
            if (group == 0)
            {
                output[p++] = (byte)',';
                next = 2;
            }
            ulong quotient = value / 10;
            output[p++] = (byte)('0' + (int)(value - quotient * 10));
            group = next;
            value = quotient;
        }
        while (value != 0);
        output[p] = 0;
        for (int end = p; start < end - 1; ++start)
        {
            --end;
            (output[start], output[end]) = (output[end], output[start]);
        }
    }
}
