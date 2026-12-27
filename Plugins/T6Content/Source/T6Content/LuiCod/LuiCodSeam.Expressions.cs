using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The menu-expression (RPN) machinery the UIExpression bodies run on: the operand stack LUI_CoD_LuaCall_UIExpression
// (t6mp 00981b00) builds, and the engine's com_expressions_eval functions the bodies call (GetOperand 004782b0,
// GetOperandList 004b58f0, GetSourceString 00635290, Expression_Error 00476c20, GetTempString / CopyTempString
// 008b3630 / 008b3660), transcribed from the server bodies the reference's client seam links (same bodies by
// structure and strings: lui_cod_t0_seam_client.cpp:41-66, lui_cod_mp_seam_client.cpp:91-98).
//
// Layout (lui_cod.h:36-83, read from 00981b00): Operand 8 bytes {dataType, 4-byte union}, OperandList 0x54 bytes
// {operands[10], operandCount}, OperandStack 0x13b4 bytes {stack[60], numOperandLists}. The stack is a C local of the
// dispatcher that no Lua value ever points at, so it is a managed object here; the union keeps one field per member
// kind so a pointer member (a C string, an Operand *) keeps retail's aliasing.
// ============================================================================

/// <summary>expDataType (lui_cod.h:46-52).</summary>
internal static class LuiCodExpDataType
{
    public const int VAL_INT = 0;
    public const int VAL_FLOAT = 1;
    public const int VAL_STRING = 2;
    public const int VAL_ADDRESS = 3;
    public const int VAL_DVAR = 4;
}

/// <summary>An <c>Operand *</c>: one operand slot of an operand list (null list = NULL).</summary>
internal readonly struct LuiCodOperandRef(LUI_CoD_OperandList? list, int index)
{
    public readonly LUI_CoD_OperandList? List = list;
    public readonly int Index = index;

    public bool IsNull => List is null;

    public ref LUI_CoD_Operand Target =>
        ref (List ?? throw new NullReferenceException("dereference of a NULL Operand *")).operands[Index];
}

/// <summary>
/// Operand (8 bytes: dataType +0, internals +4). <see cref="intVal"/> is the union's 32-bit word (VAL_INT, the
/// VAL_FLOAT bits, the VAL_DVAR dvar handle); <see cref="@string"/> and <see cref="address"/> are the union read as a
/// <c>const char *</c> / <c>Operand *</c>. Copying an operand copies the whole union.
/// </summary>
internal struct LUI_CoD_Operand
{
    public int dataType;
    public int intVal;
    public LuiCStr @string;
    public LuiCodOperandRef address;

    public float floatVal
    {
        readonly get => BitConverter.Int32BitsToSingle(intVal);
        set => intVal = BitConverter.SingleToInt32Bits(value);
    }

    /// <summary>internals = {intVal} (the union written through its int member).</summary>
    public void SetInt(int dataType, int value)
    {
        this.dataType = dataType;
        intVal = value;
        @string = LuiCStr.Null;
        address = default;
    }

    public void SetFloat(float value)
    {
        dataType = LuiCodExpDataType.VAL_FLOAT;
        intVal = BitConverter.SingleToInt32Bits(value);
        @string = LuiCStr.Null;
        address = default;
    }

    public void SetString(LuiCStr value)
    {
        dataType = LuiCodExpDataType.VAL_STRING;
        intVal = 0;
        @string = value;
        address = default;
    }
}

/// <summary>OperandList (0x54 bytes).</summary>
internal sealed class LUI_CoD_OperandList
{
    public readonly LUI_CoD_Operand[] operands = new LUI_CoD_Operand[10];
    public int operandCount;

    /// <summary>The 0x54-byte copy (21 dwords) GetOperandList makes.</summary>
    public void CopyFrom(LUI_CoD_OperandList source)
    {
        Array.Copy(source.operands, operands, operands.Length);
        operandCount = source.operandCount;
    }
}

/// <summary>OperandStack (0x13b4 bytes); a new one is the dispatcher's memset.</summary>
internal sealed class LUI_CoD_OperandStack
{
    public readonly LUI_CoD_OperandList[] stack = new LUI_CoD_OperandList[60];
    public int numOperandLists;

    public LUI_CoD_OperandStack()
    {
        for (int i = 0; i < stack.Length; ++i)
            stack[i] = new LUI_CoD_OperandList();
    }

    // Clear every slot, including popped lists and their hidden union members:
    // callbacks can leave string/address references outside the active count.
    internal void Reset()
    {
        numOperandLists = 0;
        foreach (var list in stack)
        {
            Array.Clear(list.operands);
            list.operandCount = 0;
        }
    }
}

/// <summary>An rpnFunctions entry: <c>void (*)(LocalClientNum_t, itemDef_s *, OperandStack *)</c> (itemDef is NULL on
/// every LUI path; kept as its address).</summary>
internal delegate void LUI_CoD_ExpressionFunction(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack);

internal sealed partial class LuiCodEngine
{
    /// <summary>s_tempOperandValueAsString[32][0x100] and currentTempOperand (com_expressions_eval): the rotating
    /// buffers GetSourceString / GetTempString hand out.</summary>
    public readonly byte[][] tempOperandValueAsString = CreateTempStrings();
    public int currentTempOperand;

    static byte[][] CreateTempStrings()
    {
        var a = new byte[32][];
        for (int i = 0; i < a.Length; ++i)
            a[i] = new byte[0x100];
        return a;
    }
}

internal static partial class LuiCodSeam
{
    // =============================================================================================================
    // com_expressions_eval
    // =============================================================================================================

    /// <summary>
    /// t6mp 00476c20: Expression_Error (server 006f17f0, com_expressions_eval.obj:11-40). Unless Expression_Throttle
    /// vetoes it: "^1Expression Error: " (s_currentStatement is NULL on the LUI path) + the formatted message, printed
    /// with Com_PrintMessage(10, text, 3). Expression_Throttle (server 006f1780) vetoes only after more than 10 errors
    /// within 5 s; s_countErrorOutput has no writer in the recovered module, so it never vetoes.
    /// Every LUI call site passes at most one argument (lui_cod_t0.h:122).
    /// </summary>
    public static void Expression_Error(ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        var text = new byte[0x400];
        byte[] head = "^1Expression Error: "u8.ToArray();
        head.CopyTo(text, 0);
        hks_vsnprintf(text.AsSpan(head.Length, 0x400 - head.Length), fmt, args);
        text[0x3ff] = 0;
        int n = Array.IndexOf(text, (byte)0);
        Print(System.Text.Encoding.Latin1.GetString(text, 0, n < 0 ? 0x3ff : n));
    }

    /// <summary>
    /// t6mp 004782b0: GetOperand (server 006dd6a0, com_expressions_eval.obj:198-240). Pops the top operand list, which
    /// must hold one operand; its operands[1] is the write-back address when it is a VAL_ADDRESS. On an empty stack or
    /// a wrong count: Expression_Error, data = {VAL_INT, 0}, false (the empty case also resets the stack to one list of
    /// one operand).
    /// </summary>
    public static bool GetOperand(LUI_CoD_OperandStack dataStack, out LUI_CoD_Operand data, out LuiCodOperandRef address, bool wantAddress)
    {
        address = default;
        int n = dataStack.numOperandLists;
        if (n < 1)
        {
            Expression_Error(" Invalid operation - missing parameter inside function or parenthesis\n"u8);
            dataStack.numOperandLists = 1;
            dataStack.stack[0].operandCount = 1;
            data = default;
            data.SetInt(LuiCodExpDataType.VAL_INT, 0);
            return false;
        }
        var list = dataStack.stack[n - 1];
        if (list.operandCount != 1)
        {
            Expression_Error(" Invalid operand count - expected to find one operand but instead found %i\n"u8, list.operandCount);
            data = default;
            data.SetInt(LuiCodExpDataType.VAL_INT, 0);
            return false;
        }
        data = list.operands[0];
        if (wantAddress)
        {
            if (list.operands[1].dataType == LuiCodExpDataType.VAL_ADDRESS)
            {
                address = list.operands[1].address;
                dataStack.numOperandLists--;
                return true;
            }
            address = default;
        }
        dataStack.numOperandLists--;
        return true;
    }

    /// <summary>
    /// t6mp 004b58f0: GetOperandList (server 006dd750, com_expressions_eval.obj:244-276). Copies the top list (0x54
    /// bytes) and pops it. On an empty stack: Expression_Error, the stack reset to one list, the copy of stack[0] with
    /// operandCount 1 and operands[0] = {VAL_INT, 0}, false.
    /// </summary>
    public static bool GetOperandList(LUI_CoD_OperandStack stack, LUI_CoD_OperandList list)
    {
        if (stack.numOperandLists < 1)
        {
            Expression_Error(" Invalid operation - missing parameter inside function or parenthesis\n"u8);
            stack.numOperandLists = 1;
            list.CopyFrom(stack.stack[0]);
            list.operandCount = 1;
            list.operands[0].SetInt(LuiCodExpDataType.VAL_INT, 0);
            return false;
        }
        list.CopyFrom(stack.stack[stack.numOperandLists - 1]);
        stack.numOperandLists--;
        return true;
    }

    /// <summary>
    /// t6mp 008b3630: GetTempString (server 006dd8e0): the next of the 32 rotating 256-byte buffers
    /// (currentTempOperand = (currentTempOperand + 1) &amp; 0x1f).
    /// </summary>
    public static byte[] GetTempString()
    {
        var e = E;
        byte[] s = e.tempOperandValueAsString[e.currentTempOperand];
        e.currentTempOperand = (e.currentTempOperand + 1) & 0x1f;
        return s;
    }

    /// <summary>
    /// t6mp 008b3660: CopyTempString (server 006dd910, source_part34.cpp:951-970): a temp buffer holding the string
    /// cut to 255 bytes ("" for NULL).
    /// </summary>
    public static LuiCStr CopyTempString(LuiCStr s)
    {
        byte[] buffer = GetTempString();
        if (s.IsNull)
        {
            buffer[0] = 0;
            return LuiCStr.At(buffer);
        }
        int i = 0;
        for (byte c = s[0]; c != 0 && i != 0xff; c = s[i])
        {
            buffer[i] = c;
            ++i;
        }
        buffer[i] = 0;
        return LuiCStr.At(buffer);
    }

    /// <summary>
    /// t6mp 00635290: GetSourceString (server 006dd7d0, com_expressions_eval.obj:280-334; t6mp converts an int with
    /// 004f8510 where the server inlines the digit loop, same result). VAL_STRING: the string itself. Otherwise the
    /// next temp buffer: VAL_INT as its decimal digits (with '-'), VAL_FLOAT as Com_sprintf(buf, 0x100, "%f"); any
    /// other type leaves the buffer as it was.
    /// </summary>
    public static LuiCStr GetSourceString(in LUI_CoD_Operand op)
    {
        if (op.dataType == LuiCodExpDataType.VAL_STRING)
            return op.@string;
        var e = E;
        byte[] buffer = e.tempOperandValueAsString[e.currentTempOperand];
        e.currentTempOperand = (e.currentTempOperand + 1) & 0x1f;
        if (op.dataType == LuiCodExpDataType.VAL_INT)
        {
            int value = op.intVal;
            uint u = (uint)((value ^ (value >> 31)) - (value >> 31));
            int p = 0;
            do
            {
                buffer[p++] = (byte)('0' + u % 10);
                u /= 10;
            } while (u != 0);
            if (value < 0)
                buffer[p++] = (byte)'-';
            buffer[p] = 0;
            for (int a = 0, b = p - 1; a < b; ++a, --b)
                (buffer[a], buffer[b]) = (buffer[b], buffer[a]);
        }
        else if (op.dataType == LuiCodExpDataType.VAL_FLOAT)
        {
            Com_sprintf(buffer, 0x100, "%f"u8, (double)op.floatVal);
        }
        return LuiCStr.At(buffer);
    }

    // =============================================================================================================
    // rpnFunctions dispatch
    // =============================================================================================================

    /// <summary>
    /// t6mp 00981cf5: <c>CALL [index * 4 + 00d621e8]</c> = rpnFunctions[index](lcn, NULL, &amp;stack). As the
    /// reference's client seam (lui_cod_seam_client.cpp:284-313): t6mp's own entries transcribed by S8-T0, S8-T1 and
    /// S8-MP first, then the front-end navigation entries this port transcribed from t6mp's rpnFunctions (the
    /// reference falls back to the dedicated server's engine table there; LuiCodUiExpr.FrontEnd.cs). Every other entry is the engine's rpnFunctions table, which this port does not have: a loud trap
    /// naming the table slot (no NULL check, as retail).
    /// </summary>
    /// <summary>True when rpnFunctions[index] has a transcribed body (censuses).</summary>
    internal static bool ExpressionFunctionIsTranscribed(int index) =>
        (LuiCodUiExpr.LUI_CoD_T0_ExpressionFunction(index) ?? LuiCodUiExpr.LUI_CoD_T1_ExpressionFunction(index)
            ?? LuiCodUiExpr.LUI_CoD_MP_ExpressionFunction(index) ?? LuiCodUiExpr.LUI_CoD_FrontEnd_ExpressionFunction(index)
            ?? LuiCodUiExpr.LUI_CoD_LegacyHud_ExpressionFunction(index)) is not null;

    public static void LUI_CoD_Seam_CallExpressionFunction(int index, int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        // The port's report of the expressions Lua reached (not retail behaviour; the call itself is).
        int nameIndex = index - 0x18;
        LuiCodCallReport.Call((uint)nameIndex < (uint)LuiCod.g_expFunctionNames.Length
            ? "UIExpression." + System.Text.Encoding.Latin1.GetString(LuiCod.g_expFunctionNames[nameIndex])
            : $"rpnFunctions[{index}]");
        var fn = LuiCodUiExpr.LUI_CoD_T0_ExpressionFunction(index)
            ?? LuiCodUiExpr.LUI_CoD_T1_ExpressionFunction(index)
            ?? LuiCodUiExpr.LUI_CoD_MP_ExpressionFunction(index)
            ?? LuiCodUiExpr.LUI_CoD_FrontEnd_ExpressionFunction(index)
            ?? LuiCodUiExpr.LUI_CoD_LegacyHud_ExpressionFunction(index);
        if (fn == null)
        {
            // DIAGNOSTIC census (the flow harness's --trap-report): record the untranscribed expression and answer INT 0 so one run lists
            // every expression the menus evaluate. Never on in a normal run.
            if (CensusContinueOnMissingExpression)
            {
                LuiCodCallReport.Trap((uint)nameIndex < (uint)LuiCod.g_expFunctionNames.Length
                    ? $"UIExpression.{System.Text.Encoding.Latin1.GetString(LuiCod.g_expFunctionNames[nameIndex])} (rpnFunctions[{index}], untranscribed)"
                    : $"rpnFunctions[{index}] (untranscribed)");
                LuiCodUiExpr.lui_t0_expr_push(stack, LuiCodExpDataType.VAL_INT, 0);
                return;
            }
            throw new HksTrapException(0x00d621e8u + (uint)index * 4,
                $"rpnFunctions[{index}] (UIExpression name index {index - 0x18}) is not transcribed yet");
        }
        fn(localClientNum, itemDef, stack);
    }

    /// <summary>DIAGNOSTIC (the flow harness's --trap-report): an untranscribed rpnFunctions entry is recorded in LuiCodCallReport and answers 0
    /// instead of ending the run.</summary>
    public static bool CensusContinueOnMissingExpression;
}
