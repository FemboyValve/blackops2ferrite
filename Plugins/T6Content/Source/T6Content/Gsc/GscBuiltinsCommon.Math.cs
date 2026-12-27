using static T6.Content.Gsc.GscVm;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E (Docs/T6GscVmContract.md, "Builtin interface"): the math builtins of common_functions, transcribed from
// t6mp (every handler's address from GscBuiltins.g.cs). All pass SCRIPTINSTANCE_SERVER in retail (the handlers push 0
// as the instance); the port uses the instance the call runs on.
//
// x87: retail keeps Scr_GetFloat's result on the FPU (80-bit) and runs fsin / fcos / fsincos / fpatan / fsqrt /
// fyl2x on it; the port computes those in double (Scr_GetFloat returns the exact double of the x87 value) and rounds
// to float where retail stores (fstp dword). The CRT's SSE2 asinf / acosf (00a7564f / 00a75a0c) and pow (00a75e30,
// _CIpow) are the .NET equivalents; T6ContentTests gsc-builtins compares the transcendental cases within one ulp.
// Constants (t6mp .rdata): deg2rad 0.0174532924f (00c2a258), rad2deg 57.2957764f (00c21dfc).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    internal const float DEG2RAD = 0.0174532924f;   // 0x3c8efa35
    const float RAD2DEG = 57.2957764f;      // 0x42652ee0

    static void RegisterMath()
    {
        GscNatives.Register(0x0083dd30, GScr_Sin);
        GscNatives.Register(0x0083dd60, GScr_Cos);
        GscNatives.Register(0x0083dd90, GScr_Tan);
        GscNatives.Register(0x0083de10, GScr_ASin);
        GscNatives.Register(0x0083de90, GScr_ACos);
        GscNatives.Register(0x0083df10, GScr_ATan);
        GscNatives.Register(0x0083df40, GScr_CastInt);
        GscNatives.Register(0x0083dfc0, GScr_CastFloat);
        GscNatives.Register(0x0083e0f0, GScr_Min);
        GscNatives.Register(0x0083e150, GScr_Max);
        GscNatives.Register(0x0083e1b0, GScr_Floor);
        GscNatives.Register(0x0083e230, GScr_Ceil);
        GscNatives.Register(0x0083e260, GScr_Sqrt);
        GscNatives.Register(0x0083e280, GScr_Pow);
        GscNatives.Register(0x0083dd10, GScr_Log);
        GscNatives.Register(0x0083e2c0, GScr_LerpFloat);
        GscNatives.Register(0x0083e540, GScr_GetMinBitCountForNum);
        GscNatives.Register(0x0083d580, GScr_IsString);
        GscNatives.Register(0x0083d540, GScr_IsInt);
        GscNatives.Register(0x0083d520, GScr_IsFloat);
        GscNatives.Register(0x0083d560, GScr_IsVec);
        GscNatives.Register(0x0083d5a0, GScr_IsArray);
    }

    // ===== t6mp 0083dd30: GScr_Sin =====
    // fsin(Scr_GetFloat(0) * deg2rad) (the product in 80 bits), stored as float.
    static void GScr_Sin(GscInstance inst) =>
        Scr_AddFloat(inst, (float)X87Sin(Scr_GetFloat(inst, 0) * DEG2RAD));

    // ===== t6mp 0083dd60: GScr_Cos =====
    static void GScr_Cos(GscInstance inst) =>
        Scr_AddFloat(inst, (float)X87Cos(Scr_GetFloat(inst, 0) * DEG2RAD));

    // fsin / fcos / fsincos accept |x| < 2^63 only: beyond, the silicon leaves the operand unchanged and sets C2
    // (Intel SDM, FSIN / FCOS / FSINCOS), which the handlers never test.
    const double X87_TRIG_LIMIT = 9223372036854775808.0;
    static double X87Sin(double x) => Math.Abs(x) >= X87_TRIG_LIMIT ? x : Math.Sin(x);
    static double X87Cos(double x) => Math.Abs(x) >= X87_TRIG_LIMIT ? x : Math.Cos(x);

    // ===== t6mp 0083dd90: GScr_Tan =====
    // The angle is rounded to float first (fstp); fsincos of it into float sin / cos; cos == 0 (ordered): Scr_Error
    // "divide by 0"; the result is the float division sin / cos.
    static void GScr_Tan(GscInstance inst)
    {
        float angle = (float)(Scr_GetFloat(inst, 0) * DEG2RAD);
        float sin, cos;
        if (Math.Abs(angle) >= X87_TRIG_LIMIT)
        {
            // Out of fsincos's range nothing is pushed: the first fstp (cos) stores the operand, the second pops the
            // empty register below it (stack underflow, masked: the real indefinite NaN) into sin.
            cos = angle;
            sin = float.NaN;
        }
        else
        {
            sin = (float)Math.Sin(angle);
            cos = (float)Math.Cos(angle);
        }
        if (cos == 0.0f)
            Scr_Error(inst, "divide by 0", false);
        Scr_AddFloat(inst, sin / cos);
    }

    // ===== t6mp 0083de10: GScr_ASin =====
    // x = Scr_GetFloat(0): below -1 (compared in 80 bits) or above 1 (the float, comiss: NaN passes): Scr_Error
    // va("%g out of range", x). Result asinf(x) * rad2deg in float.
    static void GScr_ASin(GscInstance inst)
    {
        double value = Scr_GetFloat(inst, 0);
        float x = (float)value;
        if (-1.0 > value || x > 1.0f)
            Scr_Error(inst, $"{GscCrt.FormatG(x)} out of range", false);
        Scr_AddFloat(inst, MathF.Asin(x) * RAD2DEG);
    }

    // ===== t6mp 0083de90: GScr_ACos =====
    static void GScr_ACos(GscInstance inst)
    {
        double value = Scr_GetFloat(inst, 0);
        float x = (float)value;
        if (-1.0 > value || x > 1.0f)
            Scr_Error(inst, $"{GscCrt.FormatG(x)} out of range", false);
        Scr_AddFloat(inst, MathF.Acos(x) * RAD2DEG);
    }

    // ===== t6mp 0083df10: GScr_ATan =====
    // fpatan(x, 1) * rad2deg in 80 bits, stored as float.
    static void GScr_ATan(GscInstance inst) =>
        Scr_AddFloat(inst, (float)(Math.Atan(Scr_GetFloat(inst, 0)) * RAD2DEG));

    // ===== t6mp 0083df40: GScr_CastInt =====
    // By Scr_GetType(0): a string -> atoi (00a7300a) of Scr_GetString; a float -> _ftol2 (00a74ee0, cvttsd2si: the
    // integer part, 0x80000000 when out of range); an int -> itself; anything else: Scr_ParamError(0, "cannot cast %s
    // to int", Scr_GetTypeName(0)).
    static void GScr_CastInt(GscInstance inst)
    {
        switch (Scr_GetType(inst, 0))
        {
            case VAR_STRING:
                Scr_AddInt(inst, GscCrt.atoi(Scr_GetString(inst, 0)));
                return;
            case VAR_FLOAT:
                Scr_AddInt(inst, GscCrt._ftol2(Scr_GetFloat(inst, 0)));
                return;
            case VAR_INTEGER:
                Scr_AddInt(inst, Scr_GetInt(inst, 0));
                return;
            default:
                Scr_ParamError(inst, 0, $"cannot cast {Scr_GetTypeName(inst, 0)} to int");
                return;
        }
    }

    // ===== t6mp 0083dfc0: GScr_CastFloat =====
    // A string -> atof (00a749b5) stored as float; a float -> itself (fstp); an int -> cvtsi2ss; anything else:
    // Scr_ParamError(0, "cannot cast %s to float", ...).
    static void GScr_CastFloat(GscInstance inst)
    {
        switch (Scr_GetType(inst, 0))
        {
            case VAR_STRING:
                Scr_AddFloat(inst, (float)GscCrt.atof(Scr_GetString(inst, 0)));
                return;
            case VAR_FLOAT:
                Scr_AddFloat(inst, (float)Scr_GetFloat(inst, 0));
                return;
            case VAR_INTEGER:
                Scr_AddFloat(inst, Scr_GetInt(inst, 0));
                return;
            default:
                Scr_ParamError(inst, 0, $"cannot cast {Scr_GetTypeName(inst, 0)} to float");
                return;
        }
    }

    // ===== t6mp 0083e0f0: GScr_Min =====
    // a = (float)param 0; b = param 1 in 80 bits; b - a < 0 (or unordered): b as float, else a.
    static void GScr_Min(GscInstance inst)
    {
        float a = (float)Scr_GetFloat(inst, 0);
        double b = Scr_GetFloat(inst, 1);
        double d = b - a;
        Scr_AddFloat(inst, d < 0.0 || double.IsNaN(d) ? (float)b : a);
    }

    // ===== t6mp 0083e150: GScr_Max =====
    // a - b < 0 (or unordered): b, else a.
    static void GScr_Max(GscInstance inst)
    {
        float a = (float)Scr_GetFloat(inst, 0);
        double b = Scr_GetFloat(inst, 1);
        double d = a - b;
        Scr_AddFloat(inst, d < 0.0 || double.IsNaN(d) ? (float)b : a);
    }

    // ===== t6mp 0083e1b0: GScr_Floor =====
    // The SSE floor of the float: t = |x| < 2^23 ? copysign(2^23, x) : sign(x); r = (x + t) - t; r - x > sign(x)
    // (cmpnless against the signed zero): r - 1.
    static void GScr_Floor(GscInstance inst) => Scr_AddFloat(inst, SseFloor((float)Scr_GetFloat(inst, 0)));

    // ===== t6mp 0083e230: GScr_Ceil =====
    // CRT ceil (00a75510) of the double, stored as float.
    static void GScr_Ceil(GscInstance inst) => Scr_AddFloat(inst, (float)Math.Ceiling(Scr_GetFloat(inst, 0)));

    // ===== t6mp 0083e260: GScr_Sqrt =====
    static void GScr_Sqrt(GscInstance inst) => Scr_AddFloat(inst, (float)Math.Sqrt(Scr_GetFloat(inst, 0)));

    // ===== t6mp 0083e280: GScr_Pow =====
    // _CIpow (00a75e30) of (float)param 0 and param 1, stored as float.
    static void GScr_Pow(GscInstance inst)
    {
        float a = (float)Scr_GetFloat(inst, 0);
        double b = Scr_GetFloat(inst, 1);
        Scr_AddFloat(inst, (float)Math.Pow(a, b));
    }

    // ===== t6mp 0083dd10: GScr_Log =====
    // fyl2x(ln 2, x): the natural log in 80 bits, stored as float.
    static void GScr_Log(GscInstance inst) => Scr_AddFloat(inst, (float)Math.Log(Scr_GetFloat(inst, 0)));

    // ===== t6mp 0083e2c0: GScr_LerpFloat =====
    // from = (float)param 0, to = (float)param 1, t = param 2 clamped to [0, 1] (t - 1 < 0 or unordered keeps t; then
    // -t < 0 or unordered keeps it, else 0); (to - from) * t + from in single precision.
    static void GScr_LerpFloat(GscInstance inst)
    {
        float from = (float)Scr_GetFloat(inst, 0);
        float to = (float)Scr_GetFloat(inst, 1);
        float frac = ClampLerpFraction(Scr_GetFloat(inst, 2));
        Scr_AddFloat(inst, (to - from) * frac + from);
    }

    // ===== t6mp 0083e540: GScr_GetMinBitCountForNum =====
    // n = Scr_GetInt(0) <= 0: Scr_Error("GScr_GetMinBitCountForNum: parm must be positive integer.\n"); else
    // 005dea80: 32 - (bsr(n) ^ 31) (the bit length).
    static void GScr_GetMinBitCountForNum(GscInstance inst)
    {
        int n = Scr_GetInt(inst, 0);
        if (n <= 0)
        {
            Scr_Error(inst, "GScr_GetMinBitCountForNum: parm must be positive integer.\n", false);
            return;
        }
        Scr_AddInt(inst, 32 - (31 - System.Numerics.BitOperations.Log2((uint)n)));
    }

    // ===== t6mp 0083d580 / 0083d540 / 0083d520 / 0083d560: GScr_IsString / IsInt / IsFloat / IsVec =====
    static void GScr_IsString(GscInstance inst) => Scr_AddInt(inst, Scr_GetType(inst, 0) == VAR_STRING ? 1 : 0);
    static void GScr_IsInt(GscInstance inst) => Scr_AddInt(inst, Scr_GetType(inst, 0) == VAR_INTEGER ? 1 : 0);
    static void GScr_IsFloat(GscInstance inst) => Scr_AddInt(inst, Scr_GetType(inst, 0) == VAR_FLOAT ? 1 : 0);
    static void GScr_IsVec(GscInstance inst) => Scr_AddInt(inst, Scr_GetType(inst, 0) == VAR_VECTOR ? 1 : 0);

    // ===== t6mp 0083d5a0: GScr_IsArray =====
    // A pointer whose object is an array (Scr_GetPointerType 004a2450 == VAR_ARRAY): 1; else 0.
    static void GScr_IsArray(GscInstance inst)
    {
        if (Scr_GetType(inst, 0) == VAR_POINTER)
            Scr_AddInt(inst, Scr_GetPointerType(inst, 0) == VAR_ARRAY ? 1 : 0);
        else
            Scr_AddInt(inst, 0);
    }
}
