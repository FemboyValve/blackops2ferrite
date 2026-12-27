using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// Paired t6mp operator table00d621e8: 008c3c70..008c5570. Recovered
// Engine/src/CIL_library/source_part115.cpp supplies the corresponding server
// organization; client transaction fixture is authoritative for numeric cases.
internal static class LegacyUiExpressionOperators
{
    internal static void Execute(int opcode, LUI_CoD_OperandStack stack)
    {
        if (opcode is 0 or 1 or 17)
            throw new HksTrapException(0x00d621e8u + (uint)opcode * 4, "invalid parser-only operator in legacy RPN");
        if (opcode == 18)
        {
            var right = new LUI_CoD_OperandList(); var left = new LUI_CoD_OperandList();
            if (!GetOperandList(stack, right) || !GetOperandList(stack, left)) return;
            int count = left.operandCount + right.operandCount;
            if (count > 10)
            {
                Expression_Error("UI Script error: No function takes %i parameters\n"u8, count);
                Push(stack, Integer(0)); return;
            }
            var destination = stack.stack[stack.numOperandLists++];
            Array.Copy(left.operands, destination.operands, left.operandCount);
            Array.Copy(right.operands, 0, destination.operands, left.operandCount, right.operandCount);
            destination.operandCount = count;
            return;
        }
        GetOperand(stack, out var rightOp, out _, false);
        if (opcode is 7 or 8 or 21)
        {
            if (opcode == 7)
            {
                if (rightOp.dataType == VAL_INT) rightOp.intVal = unchecked(-rightOp.intVal);
                else if (rightOp.dataType == VAL_FLOAT) rightOp.intVal ^= int.MinValue;
                else throw Unsupported(opcode, rightOp.dataType);
                Push(stack, rightOp); return;
            }
            if (rightOp.dataType == VAL_STRING)
            {
                Expression_Error(opcode == 8 ? "You cannot ! a 'String'\n"u8 : "You cannot ~ a 'String'\n"u8);
                Push(stack, Integer(0)); return; // genuine native string-error result
            }
            RequireNumber(opcode, rightOp);
            Push(stack, Integer(opcode == 8 ? (Truthy(rightOp) ? 0 : 1) : ~ToInt(rightOp)));
            return;
        }
        GetOperand(stack, out var leftOp, out _, false);
        LUI_CoD_Operand result;
        switch (opcode)
        {
            case 5:
                if (leftOp.dataType == VAL_STRING || rightOp.dataType == VAL_STRING)
                {
                    RequireScalar(opcode, leftOp); RequireScalar(opcode, rightOp);
                    result = AddString(leftOp, rightOp);
                }
                else
                {
                    RequireNumber(opcode, leftOp); RequireNumber(opcode, rightOp);
                    result = leftOp.dataType == VAL_INT && rightOp.dataType == VAL_INT
                        ? Integer(unchecked(leftOp.intVal + rightOp.intVal)) : Floating(ToFloat(leftOp) + ToFloat(rightOp));
                }
                break;
            case 2: case 6:
                leftOp = NumericString(leftOp); rightOp = NumericString(rightOp);
                RequireNumber(opcode, leftOp); RequireNumber(opcode, rightOp);
                result = leftOp.dataType == VAL_INT && rightOp.dataType == VAL_INT
                    ? Integer(opcode == 2 ? unchecked(leftOp.intVal * rightOp.intVal) : unchecked(leftOp.intVal - rightOp.intVal))
                    : Floating(opcode == 2 ? ToFloat(leftOp) * ToFloat(rightOp) : ToFloat(leftOp) - ToFloat(rightOp));
                break;
            case 3:
                RequireScalar(opcode, leftOp); RequireScalar(opcode, rightOp);
                float divisor = ToFloat(rightOp);
                result = Floating(ToFloat(leftOp) / (divisor == 0f ? 1f : divisor));
                break;
            case 4:
                RequireScalar(opcode, leftOp); RequireScalar(opcode, rightOp);
                int denominator = ModulusInt(rightOp), numerator = ModulusInt(leftOp);
                if (denominator == 0) denominator = 1;
                if (numerator == int.MinValue && denominator == -1)
                    throw new HksTrapException(0x008c41a0, "retail IDIV overflow in legacy modulus");
                result = Integer(numerator % denominator); break;
            case 9: case 10: case 11: case 12:
                leftOp = NumericString(leftOp); rightOp = NumericString(rightOp);
                RequireNumber(opcode, leftOp); RequireNumber(opcode, rightOp);
                bool compare;
                if (leftOp.dataType == VAL_INT && rightOp.dataType == VAL_INT)
                    compare = opcode switch { 9 => leftOp.intVal < rightOp.intVal, 10 => leftOp.intVal <= rightOp.intVal,
                        11 => leftOp.intVal > rightOp.intVal, _ => leftOp.intVal >= rightOp.intVal };
                else
                {
                    float left = ToFloat(leftOp), right = ToFloat(rightOp);
                    // Paired client COMISS predicates reject unordered values.
                    compare = opcode switch { 9 => left < right, 10 => left <= right,
                        11 => left > right, _ => left >= right };
                }
                result = Integer(compare ? 1 : 0); break;
            case 13: case 14:
                if (leftOp.dataType != rightOp.dataType)
                { leftOp = NumericString(leftOp); rightOp = NumericString(rightOp); }
                bool equal;
                if (leftOp.dataType == VAL_STRING && rightOp.dataType == VAL_STRING)
                    equal = I_stricmp(leftOp.@string.Bytes, rightOp.@string.Bytes) == 0;
                else
                {
                    RequireNumber(opcode, leftOp); RequireNumber(opcode, rightOp);
                    equal = leftOp.dataType == VAL_INT && rightOp.dataType == VAL_INT
                        ? leftOp.intVal == rightOp.intVal : ToFloat(leftOp) == ToFloat(rightOp);
                }
                result = Integer((opcode == 13 ? equal : !equal) ? 1 : 0); break;
            case 15: case 16:
                RequireScalar(opcode, leftOp); RequireScalar(opcode, rightOp);
                result = Integer((opcode == 15 ? Truthy(leftOp) && Truthy(rightOp) : Truthy(leftOp) || Truthy(rightOp)) ? 1 : 0); break;
            case 19: case 20: case 22: case 23:
                RequireScalar(opcode, leftOp); RequireScalar(opcode, rightOp);
                int a = ToInt(leftOp), b = ToInt(rightOp);
                result = Integer(opcode switch { 19 => a & b, 20 => a | b, 22 => a << (b & 31), _ => a >> (b & 31) }); break;
            default: throw new HksTrapException(0x00d621e8u + (uint)opcode * 4, "unknown legacy RPN operator");
        }
        Push(stack, result);
    }

    internal static void Push(LUI_CoD_OperandStack stack, in LUI_CoD_Operand value)
    {
        if ((uint)stack.numOperandLists >= 60) throw new HksTrapException(0x008c5c00, "legacy RPN stack overflow");
        var list = stack.stack[stack.numOperandLists++];
        list.operands[0] = value; list.operandCount = 1; list.operands[1].dataType = VAL_INT;
    }
    static LUI_CoD_Operand Integer(int value) { var op = new LUI_CoD_Operand(); op.SetInt(VAL_INT, value); return op; }
    static LUI_CoD_Operand Floating(float value) { var op = new LUI_CoD_Operand(); op.SetFloat(value); return op; }
    static float ToFloat(in LUI_CoD_Operand op) => op.dataType == VAL_FLOAT ? op.floatVal : op.dataType == VAL_INT
        ? op.intVal : (float)HksCrt.strtod(op.@string.Bytes, out _);
    static int ToInt(in LUI_CoD_Operand op) => op.dataType == VAL_FLOAT ? T6.Content.Hks.Hks.hks_ftoi_trunc(op.floatVal)
        : op.dataType == VAL_INT ? op.intVal : atoi(op.@string);
    static bool Truthy(in LUI_CoD_Operand op) => op.dataType == VAL_FLOAT ? op.floatVal != 0f
        : op.dataType == VAL_INT ? op.intVal != 0 : op.@string[0] != 0;
    static int ModulusInt(in LUI_CoD_Operand op)
    {
        if (op.dataType != VAL_FLOAT) return ToInt(op);
        // 008c41e2/008c4229 FLD converts the authored float exactly, then FADD
        // uses the DOUBLE 2^-30 at00c085f8 under the CRT's PC53 control word.
        // A float intermediate discards the bias at half-integers and changes
        // FISTP's round-to-nearest result (e.g.0.5 becomes0 ratherthan1).
        double biased = (double)op.floatVal + BitConverter.Int64BitsToDouble(0x3e10000000000000);
        double rounded = Math.Round(biased, MidpointRounding.ToEven);
        return double.IsFinite(rounded) && rounded >= int.MinValue && rounded <= int.MaxValue ? (int)rounded : int.MinValue;
    }
    static LUI_CoD_Operand NumericString(LUI_CoD_Operand op)
    {
        if (op.dataType != VAL_STRING) return op;
        float f = (float)HksCrt.strtod(op.@string.Bytes, out _); int i = atoi(op.@string);
        return f == (float)i ? Integer(i) : Floating(f);
    }
    static LUI_CoD_Operand AddString(in LUI_CoD_Operand left, in LUI_CoD_Operand right)
    {
        byte[] buffer = GetTempString();
        if (left.dataType == VAL_STRING)
        {
            var bytes = left.@string.Bytes; // native does not repair a NULL left pointer
            int length = Math.Min(bytes.Length, 255);
            bytes[..length].CopyTo(buffer); buffer[length] = 0;
            if (right.dataType == VAL_STRING)
            {
                // Client retains the recovered StringCopyZ remaining-size
                // convention: right bytes have capacity 255-length, not 256.
                if (length < 255)
                {
                    var tail = right.@string.Bytes;
                    int copied = Math.Min(tail.Length, 254 - length);
                    tail[..copied].CopyTo(buffer.AsSpan(length)); buffer[length + copied] = 0;
                }
            }
            else
            {
                int capacity = 255 - length;
                if (capacity == 0) throw new HksTrapException(0x008c42a0,
                    "native string-plus-number reaches a zero-size Com_sprintf destination");
                byte[] suffix = new byte[capacity];
                if (right.dataType == VAL_INT) Com_sprintf(suffix, capacity, "%i"u8, right.intVal);
                else Com_sprintf(suffix, capacity, "%f"u8, (double)right.floatVal);
                suffix.CopyTo(buffer, length);
            }
        }
        else
        {
            // The native number-prefix cases explicitly replace NULL right
            // strings with the empty literal before formatting.
            var suffix = right.@string.IsNull ? LuiCStr.Copy(""u8) : right.@string;
            if (left.dataType == VAL_INT) Com_sprintf(buffer, 256, "%i%s"u8, left.intVal, suffix.Arg);
            else Com_sprintf(buffer, 256, "%f%s"u8, (double)left.floatVal, suffix.Arg);
        }
        var result = new LUI_CoD_Operand(); result.SetString(LuiCStr.At(buffer)); return result;
    }
    static void RequireNumber(int opcode, in LUI_CoD_Operand op)
    { if (op.dataType is not (VAL_INT or VAL_FLOAT)) throw Unsupported(opcode, op.dataType); }
    static void RequireScalar(int opcode, in LUI_CoD_Operand op)
    { if (op.dataType is not (VAL_INT or VAL_FLOAT or VAL_STRING)) throw Unsupported(opcode, op.dataType); }
    static HksTrapException Unsupported(int opcode, int type) => new(0x00d621e8u + (uint)opcode * 4,
        $"legacy operator {opcode} cannot accept operand type {type}; no deterministic native value is authenticated");
}
