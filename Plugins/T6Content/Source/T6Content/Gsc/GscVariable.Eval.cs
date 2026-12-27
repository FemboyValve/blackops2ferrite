using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_variable: the value casts and the binary operators the interpreter calls (Scr_Eval*). Floats are float32 with the
// retail instruction sequence: SSE for the arithmetic (addss / subss / mulss / divss, the operand order kept),
// cvtdq2ps / cvtsi2ss for int -> float (round to nearest), and x87 fld / fstp where retail copies a float through the
// x87 stack (a signalling NaN comes out quiet: X87Copy).
// ============================================================================

internal static partial class GscVariable
{
    /// <summary>A float32 copied through fld / fstp: a signalling NaN is quietened (the rest is exact).</summary>
    static uint X87Copy(uint bits) =>
        (bits & 0x7f800000) == 0x7f800000 && (bits & 0x007fffff) != 0 ? bits | 0x00400000 : bits;

    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
    static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);

    // The characters of a script string as retail reads them through SL_ConvertToString: NULL for the value 0, else
    // the bytes at the RefString up to the first NUL (read at the time of the call, as va() reads them).
    static byte[]? CString(GscInstance inst, uint stringValue)
    {
        if (stringValue == 0)
            return null;
        ReadOnlySpan<byte> chars = inst.sl.Chars(stringValue);
        return chars[..GscStringList.CLen(chars)].ToArray();
    }

    // I_strcmp (t6mp 00555a80): signed chars, -1 / 0 / 1; a NULL operand: s1 - s0 as pointers (a NULL string sorts
    // after every string; retail pointers are below 0x80000000).
    static int I_strcmp(byte[]? s0, byte[]? s1)
    {
        if (s0 == null || s1 == null)
            return s0 == null ? (s1 == null ? 0 : 1) : -1;
        for (int i = 0; ; ++i)
        {
            int c0 = i < s0.Length ? (sbyte)s0[i] : 0;
            int c1 = i < s1.Length ? (sbyte)s1[i] : 0;
            if (c0 != c1)
                return c0 >= c1 ? 1 : -1;
            if (c0 == 0)
                return 0;
        }
    }

    // ===== t6mp 00662690: Scr_CastBool_NonInteger (server 00776df0) =====
    // A float becomes int 0 / 1 (ucomiss against 0: NaN is true); another type: released, undefined, "cannot cast %s to
    // bool".
    public static int Scr_CastBool_NonInteger(GscInstance inst, ref VariableValue value)
    {
        int type = value.type;
        if (type == VAR_FLOAT)
        {
            bool nonZero = value.floatValue != 0.0f;
            value.type = VAR_INTEGER;
            value.u = nonZero ? 1u : 0u;
            return nonZero ? 1 : 0;
        }
        RemoveRefToValue(inst, type, value.u);
        value.type = VAR_UNDEFINED;
        Scr_Error(inst, va("cannot cast %s to bool", var_typename[type]), false);
        return 0;
    }

    // ===== t6mp 004b8180: Scr_CastString (server 00776e80) =====
    // To a string: int, float, vector (the vector released); a string as it is. Another type: error_message =
    // "cannot cast %s to string" (set directly, no Scr_Error), the value released and undefined, false.
    public static bool Scr_CastString(GscInstance inst, ref VariableValue value)
    {
        switch (value.type)
        {
            case VAR_STRING:
                return true;
            case VAR_INTEGER:
                value.type = VAR_STRING;
                value.u = inst.sl.SL_GetStringForInt(value.intValue);
                return true;
            case VAR_FLOAT:
                value.type = VAR_STRING;
                value.u = inst.sl.SL_GetStringForFloat(value.floatValue);
                return true;
            case VAR_VECTOR:
            {
                uint v = value.u;
                value.type = VAR_STRING;
                value.u = inst.sl.SL_GetStringForVector(VectorFloats(inst, v));
                RemoveRefToVector(inst, v);
                return true;
            }
        }
        inst.gScrVarPub.error_message = va("cannot cast %s to string", var_typename[value.type]);
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_UNDEFINED;
        return false;
    }

    static float[] VectorFloats(GscInstance inst, uint v) =>
        [VectorComponent(inst, v, 0), VectorComponent(inst, v, 1), VectorComponent(inst, v, 2)];

    // ===== t6mp 004ebba0: Scr_CastDebugString (server 00776f40) =====
    // For error texts: a string / vector / float / int through Scr_CastString; a localized string retagged string; an
    // object as its object type's name; an animation as its debug name (lane C); anything else its type name.
    public static void Scr_CastDebugString(GscInstance inst, ref VariableValue value)
    {
        byte[] text;
        switch (value.type)
        {
            case VAR_STRING:
            case VAR_VECTOR:
            case VAR_FLOAT:
            case VAR_INTEGER:
                Scr_CastString(inst, ref value);
                return;
            case VAR_ISTRING:
                value.type = VAR_STRING;
                return;
            case VAR_POINTER:
                text = System.Text.Encoding.Latin1.GetBytes(
                    var_typename[inst.gScrVarGlob.objectVariableValue[value.u].w & VAR_MASK]);
                break;
            case VAR_ANIMATION:
                text = (inst.XAnimGetAnimDebugNameHook ?? throw new GscTrapException(0x00493a90,
                    "XAnimGetAnimDebugName: the animtrees are not registered"))(inst, value.u);
                break;
            default:
                text = System.Text.Encoding.Latin1.GetBytes(var_typename[value.type]);
                break;
        }
        uint stringValue = inst.sl.SL_GetStringOfSize(Terminated(text), 0, (uint)text.Length + 1, 0xf);
        RemoveRefToValue(inst, value.type, value.u);
        value.u = stringValue;
        value.type = VAR_STRING;
    }

    static byte[] Terminated(ReadOnlySpan<byte> text)
    {
        var buffer = new byte[text.Length + 1];
        text.CopyTo(buffer);
        return buffer;
    }

    // ===== t6mp 00657ce0: Scr_CastVector (server 00777000) =====
    // value[0..2] -> a vector in value[0]: components[k] = value[2 - k] (float as it is through fld / fstp, int
    // converted). A non-number: error_index = its slot + 1, the three values released, value[0] undefined, "type %s is
    // not a float".
    public static void Scr_CastVector(GscInstance inst, Span<VariableValue> value)
    {
        Span<uint> components = stackalloc uint[3];
        for (int i = 2, k = 0; i >= 0; --i, ++k)
        {
            int type = value[i].type;
            if (type == VAR_FLOAT)
                components[k] = X87Copy(value[i].u);
            else if (type == VAR_INTEGER)
                components[k] = Bits(value[i].intValue);
            else
            {
                inst.gScrVarPub.error_index = i + 1;
                for (int j = 2; j >= 0; --j)
                    RemoveRefToValue(inst, value[j].type, value[j].u);
                value[0].type = VAR_UNDEFINED;
                Scr_Error(inst, va("type %s is not a float", var_typename[type]), false);
                return;
            }
        }
        value[0].type = VAR_VECTOR;
        value[0].u = Scr_AllocVector(inst, F(components[0]), F(components[1]), F(components[2]));
    }

    // ===== t6mp 00664da0: Scr_UnmatchingTypesError (server 007771b0) =====
    // "pair '%s' and '%s' has unmatching types '%s' and '%s'" (the debug strings of both values; no text when an error is
    // already pending), both values released and undefined, Scr_Error.
    public static void Scr_UnmatchingTypesError(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        string? error = null;
        if (inst.gScrVarPub.error_message == null)
        {
            int type1 = value1.type;
            int type2 = value2.type;
            Scr_CastDebugString(inst, ref value1);
            Scr_CastDebugString(inst, ref value2);
            error = va("pair '%s' and '%s' has unmatching types '%s' and '%s'", CString(inst, value1.u),
                CString(inst, value2.u), var_typename[type1], var_typename[type2]);
        }
        RemoveRefToValue(inst, value1.type, value1.u);
        value1.type = VAR_UNDEFINED;
        RemoveRefToValue(inst, value2.type, value2.u);
        value2.type = VAR_UNDEFINED;
        Scr_Error(inst, error, false);
    }

    // ===== t6mp 008f3a40: Scr_CastWeakerPair2 (server 00777280) =====
    // (eax = type1, ecx = type2, edi = value1, esi = value2; inst). int -> float against a float; float / int -> vector
    // (all three components) against a vector; otherwise Scr_UnmatchingTypesError.
    public static void Scr_CastWeakerPair2(GscInstance inst, ref VariableValue value1, ref VariableValue value2, int type1, int type2)
    {
        if (type1 == VAR_FLOAT)
        {
            if (type2 == VAR_INTEGER)
            {
                value2.type = type1;
                value2.floatValue = value2.intValue;
                return;
            }
        }
        else if (type1 == VAR_INTEGER)
        {
            if (type2 == VAR_FLOAT)
            {
                value1.type = type2;
                value1.floatValue = value1.intValue;
                return;
            }
        }
        else if (type1 == VAR_VECTOR)
        {
            if (type2 == VAR_FLOAT)
            {
                uint c = X87Copy(value2.u);
                value2.u = Scr_AllocVector(inst, F(c), F(c), F(c));
                value2.type = VAR_VECTOR;
                return;
            }
            if (type2 == VAR_INTEGER)
            {
                float c = value2.intValue;
                value2.u = Scr_AllocVector(inst, c, c, c);
                value2.type = VAR_VECTOR;
                return;
            }
        }
        if (type2 == VAR_VECTOR)
        {
            if (type1 == VAR_FLOAT)
            {
                uint c = X87Copy(value1.u);
                value1.u = Scr_AllocVector(inst, F(c), F(c), F(c));
                value1.type = VAR_VECTOR;
                return;
            }
            if (type1 == VAR_INTEGER)
            {
                float c = value1.intValue;
                value1.u = Scr_AllocVector(inst, c, c, c);
                value1.type = VAR_VECTOR;
                return;
            }
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 008f3b90: Scr_CastWeakerStringPair (server 007773c0) =====
    // (ecx = value1, eax = value2; inst). For '+': against a string or hash the other operand becomes a string (vector,
    // float, int, animation; a hash against a string stays), int -> float against a float; otherwise
    // Scr_UnmatchingTypesError.
    public static void Scr_CastWeakerStringPair(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        int type1 = value1.type;
        int type2 = value2.type;
        if (type1 == type2)
            return;
        if (type1 < type2)
        {
            if (type1 == VAR_STRING || type1 == VAR_HASH)
            {
                if (CastToString(inst, ref value2))
                    return;
            }
            else if (type1 == VAR_FLOAT && type2 == VAR_INTEGER)
            {
                value2.type = VAR_FLOAT;
                value2.floatValue = value2.intValue;
                return;
            }
        }
        else if (type2 == VAR_STRING)
        {
            if (type1 == VAR_HASH)
                return;
            if (CastToString(inst, ref value1))
                return;
        }
        else if (type2 == VAR_FLOAT && type1 == VAR_INTEGER)
        {
            value1.type = VAR_FLOAT;
            value1.floatValue = value1.intValue;
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // Scr_CastWeakerStringPair's conversion arms (t6mp 008f3bf1 / 008f3c11 / 008f3c31 / 008f3c4a and 008f3caf ..):
    // vector (then released), float, int, animation (its name) -> string.
    static bool CastToString(GscInstance inst, ref VariableValue value)
    {
        switch (value.type)
        {
            case VAR_VECTOR:
            {
                uint v = value.u;
                value.type = VAR_STRING;
                value.u = inst.sl.SL_GetStringForVector(VectorFloats(inst, v));
                RemoveRefToVector(inst, v);
                return true;
            }
            case VAR_FLOAT:
                value.type = VAR_STRING;
                value.u = inst.sl.SL_GetStringForFloat(value.floatValue);
                return true;
            case VAR_INTEGER:
                value.type = VAR_STRING;
                value.u = inst.sl.SL_GetStringForInt(value.intValue);
                return true;
            case VAR_ANIMATION:
            {
                uint anim = value.u;
                value.type = VAR_STRING;
                byte[] name = XAnimGetAnimName(inst, anim);
                value.u = inst.sl.SL_GetStringOfSize(Terminated(name), 0, (uint)name.Length + 1, 0xf);
                return true;
            }
        }
        return false;
    }

    // ===== t6mp 004de3a0: Scr_EvalEquality (server 007775c0) =====
    // value1 = (value1 == value2) as an int; unequal types first through Scr_CastWeakerPair2. undefined == undefined;
    // objects by id (not arrays, unless evaluate); strings by id (both released); vectors component-wise (ucomiss: NaN
    // unequal; both released); floats |a - b| &lt; 1e-6 (0x358637bd); functions, ints, animations by value. Else
    // Scr_UnmatchingTypesError.
    public static void Scr_EvalEquality(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type != value2.type)
            Scr_CastWeakerPair2(inst, ref value1, ref value2, value1.type, value2.type);
        switch (value1.type)
        {
            case VAR_UNDEFINED:
                value1.type = VAR_INTEGER;
                value1.u = 1;
                return;
            case VAR_POINTER:
            {
                ObjectVariableValue[] objects = inst.gScrVarGlob.objectVariableValue;
                uint id1 = value1.u;
                if (((objects[id1].w & VAR_MASK) == VAR_ARRAY || (objects[value2.u].w & VAR_MASK) == VAR_ARRAY) &&
                    !inst.gScrVarPub.evaluate)
                    break;
                value1.type = VAR_INTEGER;
                uint equal = id1 == value2.u ? 1u : 0u;
                RemoveRefToObject(inst, id1);
                RemoveRefToObject(inst, value2.u);
                value1.u = equal;
                return;
            }
            case VAR_STRING:
            case VAR_ISTRING:
            {
                uint s1 = value1.u;
                value1.type = VAR_INTEGER;
                uint equal = s1 == value2.u ? 1u : 0u;
                inst.sl.SL_RemoveRefToString(s1);
                inst.sl.SL_RemoveRefToString(value2.u);
                value1.u = equal;
                return;
            }
            case VAR_VECTOR:
            {
                uint v1 = value1.u;
                uint v2 = value2.u;
                value1.type = VAR_INTEGER;
                uint equal = VectorComponent(inst, v1, 0) == VectorComponent(inst, v2, 0) &&
                    VectorComponent(inst, v1, 1) == VectorComponent(inst, v2, 1) &&
                    VectorComponent(inst, v1, 2) == VectorComponent(inst, v2, 2) ? 1u : 0u;
                RemoveRefToVector(inst, v1);
                RemoveRefToVector(inst, v2);
                value1.u = equal;
                return;
            }
            case VAR_FLOAT:
                value1.type = VAR_INTEGER;
                value1.u = F(0x358637bd) > MathF.Abs(value1.floatValue - value2.floatValue) ? 1u : 0u;
                return;
            case VAR_INTEGER:
                value1.u = value1.u == value2.u ? 1u : 0u;
                return;
            case VAR_FUNCTION:
            case VAR_ANIMATION:
                value1.type = VAR_INTEGER;
                value1.u = value1.u == value2.u ? 1u : 0u;
                return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 0040ac30: Scr_EvalLess (server 00777830) =====
    // Strings by I_strcmp (both released), floats (comiss: NaN false), ints; else Scr_UnmatchingTypesError.
    public static void Scr_EvalLess(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type != value2.type)
            Scr_CastWeakerPair2(inst, ref value1, ref value2, value1.type, value2.type);
        switch (value1.type)
        {
            case VAR_STRING:
            case VAR_ISTRING:
            {
                value1.type = VAR_INTEGER;
                int cmp = I_strcmp(CString(inst, value1.u), CString(inst, value2.u));
                inst.sl.SL_RemoveRefToString(value1.u);
                inst.sl.SL_RemoveRefToString(value2.u);
                value1.u = cmp < 0 ? 1u : 0u;
                return;
            }
            case VAR_FLOAT:
                value1.type = VAR_INTEGER;
                value1.u = value2.floatValue > value1.floatValue ? 1u : 0u;
                return;
            case VAR_INTEGER:
                value1.u = value1.intValue < value2.intValue ? 1u : 0u;
                return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 00590350: Scr_EvalGreater (server 007779c0) =====
    public static void Scr_EvalGreater(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type != value2.type)
            Scr_CastWeakerPair2(inst, ref value1, ref value2, value1.type, value2.type);
        switch (value1.type)
        {
            case VAR_STRING:
            case VAR_ISTRING:
            {
                value1.type = VAR_INTEGER;
                int cmp = I_strcmp(CString(inst, value1.u), CString(inst, value2.u));
                inst.sl.SL_RemoveRefToString(value1.u);
                inst.sl.SL_RemoveRefToString(value2.u);
                value1.u = cmp > 0 ? 1u : 0u;
                return;
            }
            case VAR_FLOAT:
                value1.type = VAR_INTEGER;
                value1.u = value1.floatValue > value2.floatValue ? 1u : 0u;
                return;
            case VAR_INTEGER:
                value1.u = value1.intValue > value2.intValue ? 1u : 0u;
                return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 006f4060: Scr_EvalPlus (server 00777b50) =====
    // After Scr_CastWeakerStringPair: strings concatenated (the result's length + 1 above 0x2000: both released and
    // undefined, "cannot concat \"%s\" and \"%s\" - max string length exceeded"), a hash continued with the string's
    // characters (h * 33 + tolower(c)), vectors / floats (value2 + value1) / ints added.
    public static void Scr_EvalPlus(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        Scr_CastWeakerStringPair(inst, ref value1, ref value2);
        switch (value1.type)
        {
            case VAR_STRING:
            {
                uint s0 = value1.u;
                uint s1 = value2.u;
                int len0 = inst.sl.SL_GetStringLen(s0);
                int len = inst.sl.SL_GetStringLen(s1) + len0 + 1;
                if (len > 0x2000)
                {
                    inst.sl.SL_RemoveRefToString(s0);
                    inst.sl.SL_RemoveRefToString(s1);
                    value1.type = VAR_UNDEFINED;
                    value2.type = VAR_UNDEFINED;
                    // va reads both texts after the releases, from the freed nodes (as retail).
                    Scr_Error(inst, va("cannot concat \"%s\" and \"%s\" - max string length exceeded",
                        CString(inst, s0), CString(inst, s1)), false);
                    return;
                }
                byte[]? c0 = CString(inst, s0);
                byte[]? c1 = CString(inst, s1);
                var buffer = new byte[0x2000];
                c0.AsSpan().CopyTo(buffer);
                c1.AsSpan().CopyTo(buffer.AsSpan(len0));
                buffer[len0 + (c1?.Length ?? 0)] = 0;
                uint result = inst.sl.SL_GetStringOfSize(buffer, 0, (uint)len, 0xf);
                inst.sl.SL_RemoveRefToString(s0);
                inst.sl.SL_RemoveRefToString(s1);
                value1.u = result;
                return;
            }
            case VAR_VECTOR:
            {
                uint v1 = value1.u;
                uint v2 = value2.u;
                uint v = Scr_AllocVector(inst,
                    VectorComponent(inst, v1, 0) + VectorComponent(inst, v2, 0),
                    VectorComponent(inst, v1, 1) + VectorComponent(inst, v2, 1),
                    VectorComponent(inst, v1, 2) + VectorComponent(inst, v2, 2));
                RemoveRefToVector(inst, v1);
                RemoveRefToVector(inst, v2);
                value1.u = v;
                return;
            }
            case VAR_HASH:
            {
                byte[]? s = CString(inst, value2.u);
                uint hash = value1.u;
                if (s != null)
                {
                    foreach (byte c in s)
                        hash = hash * 33 + (uint)CrtToLower((sbyte)c);
                }
                value1.u = hash;
                inst.sl.SL_RemoveRefToString(value2.u);
                return;
            }
            case VAR_FLOAT:
                value1.floatValue = value2.floatValue + value1.floatValue;
                return;
            case VAR_INTEGER:
                value1.u += value2.u;
                return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // tolower (t6mp a73d5d, the CRT's in the "C" locale): 'A'..'Z' only.
    static int CrtToLower(int c) => c >= 'A' && c <= 'Z' ? c + ('a' - 'A') : c;

    // ===== t6mp 006382a0: Scr_EvalMinus (server 00777f30) =====
    public static void Scr_EvalMinus(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type != value2.type)
            Scr_CastWeakerPair2(inst, ref value1, ref value2, value1.type, value2.type);
        switch (value1.type)
        {
            case VAR_VECTOR:
            {
                uint v1 = value1.u;
                uint v2 = value2.u;
                uint v = Scr_AllocVector(inst,
                    VectorComponent(inst, v1, 0) - VectorComponent(inst, v2, 0),
                    VectorComponent(inst, v1, 1) - VectorComponent(inst, v2, 1),
                    VectorComponent(inst, v1, 2) - VectorComponent(inst, v2, 2));
                RemoveRefToVector(inst, v1);
                RemoveRefToVector(inst, v2);
                value1.u = v;
                return;
            }
            case VAR_FLOAT:
                value1.floatValue = value1.floatValue - value2.floatValue;
                return;
            case VAR_INTEGER:
                value1.u -= value2.u;
                return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 00476ab0: Scr_EvalMultiply (server 00778010) =====
    // (value2 * value1 per component / float, as retail's operand order.)
    public static void Scr_EvalMultiply(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type != value2.type)
            Scr_CastWeakerPair2(inst, ref value1, ref value2, value1.type, value2.type);
        switch (value1.type)
        {
            case VAR_VECTOR:
            {
                uint v1 = value1.u;
                uint v2 = value2.u;
                uint v = Scr_AllocVector(inst,
                    VectorComponent(inst, v2, 0) * VectorComponent(inst, v1, 0),
                    VectorComponent(inst, v2, 1) * VectorComponent(inst, v1, 1),
                    VectorComponent(inst, v2, 2) * VectorComponent(inst, v1, 2));
                RemoveRefToVector(inst, v1);
                RemoveRefToVector(inst, v2);
                value1.u = v;
                return;
            }
            case VAR_FLOAT:
                value1.floatValue = value2.floatValue * value1.floatValue;
                return;
            case VAR_INTEGER:
                value1.u = (uint)(value2.intValue * value1.intValue);
                return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 004c52e0: Scr_EvalDivide (server 00778100) =====
    // ints divide as floats (the result a float); a zero divisor (ucomiss equal: not NaN) gives 0.0 and "divide by 0";
    // a vector with any zero divisor component gives (0, 0, 0) and "divide by 0".
    public static void Scr_EvalDivide(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type != value2.type)
            Scr_CastWeakerPair2(inst, ref value1, ref value2, value1.type, value2.type);
        switch (value1.type)
        {
            case VAR_VECTOR:
            {
                uint v1 = value1.u;
                uint v2 = value2.u;
                uint v = Scr_AllocVector(inst);
                if (VectorComponent(inst, v2, 0) != 0.0f && VectorComponent(inst, v2, 1) != 0.0f &&
                    VectorComponent(inst, v2, 2) != 0.0f)
                {
                    SetVectorComponent(inst, v, 0, VectorComponent(inst, v1, 0) / VectorComponent(inst, v2, 0));
                    SetVectorComponent(inst, v, 1, VectorComponent(inst, v1, 1) / VectorComponent(inst, v2, 1));
                    SetVectorComponent(inst, v, 2, VectorComponent(inst, v1, 2) / VectorComponent(inst, v2, 2));
                    RemoveRefToVector(inst, v1);
                    RemoveRefToVector(inst, v2);
                    value1.u = v;
                    return;
                }
                SetVectorComponent(inst, v, 0, 0.0f);
                SetVectorComponent(inst, v, 1, 0.0f);
                SetVectorComponent(inst, v, 2, 0.0f);
                RemoveRefToVector(inst, v1);
                RemoveRefToVector(inst, v2);
                value1.u = v;
                Scr_Error(inst, "divide by 0", false);
                return;
            }
            case VAR_FLOAT:
            {
                float divisor = value2.floatValue;
                if (divisor != 0.0f)
                {
                    value1.floatValue = value1.floatValue / divisor;
                    return;
                }
                value1.u = 0;
                Scr_Error(inst, "divide by 0", false);
                return;
            }
            case VAR_INTEGER:
            {
                value1.type = VAR_FLOAT;
                int divisor = value2.intValue;
                if (divisor != 0)
                {
                    value1.floatValue = (float)value1.intValue / divisor;
                    return;
                }
                value1.u = 0;
                Scr_Error(inst, "divide by 0", false);
                return;
            }
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 005ed4c0: Scr_EvalSizeValue (server 00776c70) =====
    // size: an array's element count, 1 for another object (the reference released); a string's length (released);
    // else "size cannot be applied to %s" (the value released, undefined).
    public static void Scr_EvalSizeValue(GscInstance inst, ref VariableValue value)
    {
        switch (value.type)
        {
            case VAR_POINTER:
            {
                uint id = value.u;
                ref ObjectVariableValue obj = ref inst.gScrVarGlob.objectVariableValue[id];
                value.type = VAR_INTEGER;
                value.u = (obj.w & VAR_MASK) == VAR_ARRAY ? obj.u_f_next : 1u;
                RemoveRefToObject(inst, id);
                return;
            }
            case VAR_STRING:
            {
                uint s = value.u;
                value.type = VAR_INTEGER;
                byte[]? chars = CString(inst, s) ?? throw new GscTrapException(0x005ed52b,
                    "Scr_EvalSizeValue: strlen of the NULL string (retail dereferences 0)");
                value.u = (uint)chars.Length;
                inst.sl.SL_RemoveRefToString(s);
                return;
            }
        }
        string error = va("size cannot be applied to %s", var_typename[value.type]);
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_UNDEFINED;
        Scr_Error(inst, error, false);
    }
}
