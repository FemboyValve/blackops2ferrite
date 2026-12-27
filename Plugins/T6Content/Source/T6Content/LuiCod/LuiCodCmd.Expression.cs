using System.Globalization;
using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// Cmd_EvaluateExpression (t6mp 00888610): a console-command token that starts with '(' is a menu expression, e.g.
// `( dvarint( classVersionNumber ) )`. Retail (recomp label 006621d0 -> CommandTokenizer::EvaluateExpression, [recomp-unproven];
// the operator tables below were checked against the data section of the Steam t6mp.exe [t6mp-data]: g_expOperatorNames 00ca0c70 and
// s_operatorPrecedence 00ca0cd0, 24 entries each, identical to s_operatorNames / s_precedence) parses the text with Expression_Parse (006dcfa0) into RPN (MakeRPN 006dce20), evaluates it
// (ExpressionEvaluator::ResultString: INT "%i", FLOAT "%f", STRING "%s") and emits the result text as the token.
// This port REUSES the menu expression machinery: the RPN operators (LegacyUiExpressionOperators, rpnFunctions 0..23) and the functions
// (LUI_CoD_Seam_CallExpressionFunction over g_expFunctionNames, index + 24) that the menus already evaluate.
//
// Operators (name, precedence; a lower number binds tighter; [t6mp-data]): ')' 0, '*' '/' '%' 11, '+' '-' 13, negate '!' '~' 9,
// '<' '<=' '>' '>=' 15, '<<' '>>' 14, '==' '!=' 16, '&' 17, '|' 18, '&&' '||' 25, ',' 80, '(' 99.
// ============================================================================
internal static class LuiCodCmdExpression
{
    const int OpNoop = 0, OpRightParen = 1, OpSubtract = 6, OpNegate = 7, OpLeftParen = 17, OpComma = 18;

    static readonly string[] s_operatorNames =
        ["NOOP", ")", "*", "/", "%", "+", "-", "-", "!", "<", "<=", ">", ">=", "==", "!=", "&&", "||", "(", ",", "&", "|", "~", "<<", ">>"];
    static readonly int[] s_precedence =
        [int.MaxValue, 0, 11, 11, 11, 13, 13, 9, 9, 15, 15, 15, 15, 16, 16, 25, 25, 99, 80, 17, 18, 9, 14, 14];

    readonly record struct Entry(bool IsOperand, int Op, LUI_CoD_Operand Operand);

    /// <summary>The text of the expression starting at <paramref name="p"/> (a '('), advancing <paramref name="p"/> past it; "" on an error.</summary>
    public static byte[] Evaluate(byte[] text, ref int p, int localClientNum)
    {
        var entries = new List<Entry>();
        int lastKind = 2, lastOp = OpNoop, depth = 0;   // lastKind: 0 operator, 1 operand, 2 start
        while (true)
        {
            string? token = NextToken(text, ref p, out bool quoted);
            if (token == null || (!quoted && token == ";"))
                break;
            int op = quoted ? OpNoop : OperatorOf(token);
            if (op == OpNoop)
            {
                entries.Add(new Entry(true, 0, Operand(token, quoted)));
                lastKind = 1;
                continue;
            }
            if (op == OpSubtract && (lastKind == 2 || (lastKind == 0 && lastOp != OpRightParen)))
                op = OpNegate;
            else if (op == OpLeftParen)
            {
                ++depth;
                if (lastKind == 0 && lastOp > 0x17)
                {
                    lastOp = OpLeftParen;   // the '(' after a function name is the function's own: nothing recorded
                    continue;
                }
                if (lastKind == 1)
                    return Fail($"{token}(...");
            }
            else if (op == OpRightParen)
            {
                if (--depth < 0)
                    return Fail("a right parenthesis that does not match any left parenthesis");
                if (depth == 0)
                    break;
            }
            lastOp = op;
            entries.Add(new Entry(false, op, default));
            lastKind = 0;
        }
        var rpn = MakeRpn(entries);
        return Run(rpn, localClientNum);
    }

    static byte[] Fail(string why)
    {
        LuiCodSeam.Print("Expression Error: " + why + "\n");
        return [];
    }

    // Expression_ParseOperatorToken (006dcb60): an operator name, else a function name (g_expFunctionNames, case-insensitive; index + 24).
    static int OperatorOf(string token)
    {
        for (int i = 1; i < s_operatorNames.Length; ++i)
            if (i != OpNegate && string.Equals(s_operatorNames[i], token, StringComparison.OrdinalIgnoreCase))
                return i;
        for (int i = 0; i < LuiCod.g_expFunctionNames.Length; ++i)
            if (string.Equals(System.Text.Encoding.Latin1.GetString(LuiCod.g_expFunctionNames[i]), token, StringComparison.OrdinalIgnoreCase))
                return i + 24;
        return OpNoop;
    }

    // Expression_Parse's operand cases: a number (an int when it is integral), a string or a name (a string operand).
    static LUI_CoD_Operand Operand(string token, bool quoted)
    {
        var operand = new LUI_CoD_Operand();
        if (!quoted && token.Length > 0 && (char.IsDigit(token[0]) || (token[0] == '.' && token.Length > 1)))
        {
            double d = double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            int i = (int)d;
            if ((float)d == (float)i)
                operand.SetInt(VAL_INT, i);
            else
                operand.SetFloat((float)d);
            return operand;
        }
        operand.SetString(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(token)));
        return operand;
    }

    // The tokens of Com_ParseExt (space delimited off): quoted strings, numbers, names, one- and two-character operators.
    static string? NextToken(byte[] text, ref int p, out bool quoted)
    {
        quoted = false;
        while (p < text.Length && text[p] != 0 && text[p] <= 0x20)
            ++p;
        if (p >= text.Length || text[p] == 0)
            return null;
        byte c = text[p];
        if (c == '"')
        {
            ++p;
            int start = p;
            while (p < text.Length && text[p] != 0 && text[p] != '"')
                ++p;
            string s = System.Text.Encoding.Latin1.GetString(text, start, p - start);
            if (p < text.Length && text[p] == '"')
                ++p;
            quoted = true;
            return s;
        }
        if (char.IsLetterOrDigit((char)c) || c == '_' || c == '.')
        {
            int start = p;
            while (p < text.Length && (char.IsLetterOrDigit((char)text[p]) || text[p] == '_' || text[p] == '.'))
                ++p;
            return System.Text.Encoding.Latin1.GetString(text, start, p - start);
        }
        if (p + 1 < text.Length)
        {
            string two = System.Text.Encoding.Latin1.GetString(text, p, 2);
            if (two is "<=" or ">=" or "==" or "!=" or "&&" or "||" or "<<" or ">>")
            {
                p += 2;
                return two;
            }
        }
        ++p;
        return ((char)c).ToString();
    }

    // MakeRPN (006dce20): the operator stack pops while the incoming operator's precedence is >= the top's (never past a function name or '(').
    static List<Entry> MakeRpn(List<Entry> entries)
    {
        var output = new List<Entry>();
        var stack = new List<Entry>();
        foreach (var entry in entries)
        {
            if (entry.IsOperand)
            {
                output.Add(entry);
                continue;
            }
            int op = entry.Op;
            if (op == OpRightParen)
            {
                while (stack.Count > 0 && stack[^1].Op != OpLeftParen && stack[^1].Op <= 0x17)
                {
                    output.Add(stack[^1]);
                    stack.RemoveAt(stack.Count - 1);
                }
                if (stack.Count > 0)
                {
                    var top = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    if (top.Op != OpLeftParen)
                        output.Add(top);   // a function name closes with its ')'
                }
                continue;
            }
            if (op != OpLeftParen && op < 0x18)
            {
                while (stack.Count > 0 && stack[^1].Op <= 0x17 && s_precedence[op] >= s_precedence[stack[^1].Op])
                {
                    if (stack[^1].Op == OpLeftParen)
                        break;
                    output.Add(stack[^1]);
                    stack.RemoveAt(stack.Count - 1);
                }
            }
            stack.Add(entry);
        }
        while (stack.Count > 0)
        {
            if (stack[^1].Op != OpLeftParen)
                output.Add(stack[^1]);
            stack.RemoveAt(stack.Count - 1);
        }
        return output;
    }

    // ExpressionEvaluator::ResultString over the port's evaluator pieces (LegacyUiExpressionOwner.EvaluateCore's loop).
    static byte[] Run(List<Entry> rpn, int localClientNum)
    {
        var stack = new LUI_CoD_OperandStack();
        foreach (var entry in rpn)
        {
            if ((uint)stack.numOperandLists >= 60)
                return Fail("the expression is too deep");
            if (entry.IsOperand)
            {
                var alias = new LUI_CoD_OperandList();
                alias.operands[0] = entry.Operand;
                var top = stack.stack[stack.numOperandLists++];
                top.operands[0] = alias.operands[0];
                top.operandCount = 1;
                top.operands[1].dataType = VAL_ADDRESS;
                top.operands[1].address = new(alias, 0);
                continue;
            }
            if (entry.Op < 24)
                LegacyUiExpressionOperators.Execute(entry.Op, stack);
            else
                LUI_CoD_Seam_CallExpressionFunction(entry.Op, localClientNum, 0, stack);
        }
        if (stack.numOperandLists != 1 || stack.stack[0].operandCount != 1)
            return Fail("the expression does not leave one result");
        var result = stack.stack[0].operands[0];
        return result.dataType switch
        {
            VAL_INT => System.Text.Encoding.Latin1.GetBytes(result.intVal.ToString(CultureInfo.InvariantCulture)),
            VAL_FLOAT => System.Text.Encoding.Latin1.GetBytes(((double)result.floatVal).ToString("F6", CultureInfo.InvariantCulture)),
            VAL_STRING => result.@string.Bytes.ToArray(),
            _ => [],
        };
    }
}
