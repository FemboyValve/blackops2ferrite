using System.Numerics;

namespace T6.Content.Hks;

// ============================================================================
// The math library (t6mp luaopen_math 00480e20, luaL_Reg table 00c8c518): the C# transcription of the BlackOps2
// reconstruction's hks_pc/hks_lib_math.cpp (t6mp address in every banner).
//
// Every t6mp body calls luaL_checknumber (00500640), works on the x87 stack and stores the result with an inline
// `top->v.number = (float)ST0; top->t = 3; ++top`. The port reproduces each x87 sequence's roundings where they are
// defined operations (FMUL/FADD under the default 53-bit precision control, FSQRT, FRNDINT, FSCALE, FSTP float, the
// x87 operand/stack rules: SNaN loads quieted, invalid operations yield the real indefinite 0xffc00000, FSIN/FCOS/
// FPTAN leave |x| >= 2^63 unreduced, their argument reduction by the 66-bit pi 0xC90FDAA22168C234C). The
// transcendental kernels (FSIN/FCOS/FPTAN/FPATAN/FYL2X/F2XM1 and the CRT's _CIacos/_CIasin/_CIcosh/_CIsinh/_CItanh/
// _CIpow) are .NET's double-precision functions: the float result equals retail's unless the exact value lies within
// about one double ulp of a float rounding boundary (DEVIATION, reported).
// math.random is the CRT's rand() (HksCrt.rand: the LCG *0x343fd + 0x269ec3, >> 16 & 0x7fff) and the SSE floor
// sequence of 0069cf90, bit-exact.
// ============================================================================

internal static partial class Hks
{
    const uint X87_INDEFINITE = 0xffc00000u;   // the x87 real indefinite stored as a float

    static float x87_indefinite() => BitConverter.UInt32BitsToSingle(X87_INDEFINITE);

    // FLD of a float: an SNaN becomes the corresponding QNaN.
    static float x87_load(float x)
    {
        uint b = BitConverter.SingleToUInt32Bits(x);
        if ((b & 0x7f800000) == 0x7f800000 && (b & 0x007fffff) != 0)
            b |= 0x00400000;
        return BitConverter.UInt32BitsToSingle(b);
    }

    // FSTP float of an x87 result computed in double here: a NaN produced by an invalid operation is the indefinite.
    static float x87_store(double r, bool invalidIfNaN)
    {
        if (double.IsNaN(r) && invalidIfNaN)
            return x87_indefinite();
        return (float)r;
    }

    // The inline `push number` every math body ends with.
    static int hks_math_push(uint L, float r)
    {
        L_push(L, HksObject.Number(r));
        return 1;
    }

    // The inline lua_tointeger + luaL_checkinteger of math_ldexp (argument 2) and math_randomseed (argument 1): the
    // same sequence as table_create's (CVTTSS2SI; "integer" when 0 and not a number).
    static int hks_math_checkinteger_inline(uint L, int narg) => hks_table_checkinteger_inline(L, narg);

    // ---- the 66-bit pi argument reduction of FSIN / FCOS / FPTAN -------------------------------------------------
    // x87 reduces by multiples of pi/2 using pi rounded to 66 significant bits (0xC90FDAA22168C234C * 2^-66).
    static readonly BigInteger s_pi66 = BigInteger.Parse("0C90FDAA22168C234C", System.Globalization.NumberStyles.HexNumber);

    /// <summary>x = k * (pi66 / 2) + r exactly, |r| &lt;= pi66 / 4; returns r (as a double) and k mod 4.</summary>
    static double x87_reduce(double x, out int quadrant)
    {
        quadrant = 0;
        if (Math.Abs(x) <= Math.PI / 4)
            return x;
        // x = mant * 2^exp exactly (x is a float value, |x| < 2^63)
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7ff);
        long mant = bits & 0xfffffffffffffL;
        if (exp == 0)
            exp = 1;
        else
            mant |= 1L << 52;
        exp -= 1075;
        // work in units of 2^-(66 + 2 + 64): X = x * 2^S, H = (pi66 / 2) * 2^S with pi66 = s_pi66 * 2^-66
        const int S = 132;
        BigInteger X = new BigInteger(mant) << (S + exp);
        BigInteger H = s_pi66 << (S - 66 - 1);
        BigInteger k = BigInteger.DivRem(X + (H >> 1), H, out _);
        BigInteger r = X - k * H;
        quadrant = (int)(k % 4);
        double rd = (double)r * Math.Pow(2, -S);
        if (neg)
        {
            rd = -rd;
            quadrant = (4 - quadrant) & 3;
        }
        return rd;
    }

    static double x87_fsin(double x)
    {
        double r = x87_reduce(x, out int q);
        return q switch { 0 => Math.Sin(r), 1 => Math.Cos(r), 2 => -Math.Sin(r), _ => -Math.Cos(r) };
    }

    static double x87_fcos(double x)
    {
        double r = x87_reduce(x, out int q);
        return q switch { 0 => Math.Cos(r), 1 => -Math.Sin(r), 2 => -Math.Cos(r), _ => Math.Sin(r) };
    }

    static double x87_fptan(double x)
    {
        double r = x87_reduce(x, out int q);
        return (q & 1) == 0 ? Math.Tan(r) : -1.0 / Math.Tan(r);
    }

    const double TWO63 = 9223372036854775808.0;

    // t6mp 0095d0a0: hks::math_abs (FABS).
    static int hks_math_abs(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) & 0x7fffffff));
    }

    // t6mp 0095d0d0: hks::math_acos (call _CIacos, 00a74450). Outside [-1, 1] the CRT's domain error: indefinite.
    static int hks_math_acos(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, float.IsNaN(x) ? x : x87_store(Math.Acos(x), true));
    }

    // t6mp 0095d100: hks::math_asin (call _CIasin, 00a75400).
    static int hks_math_asin(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, float.IsNaN(x) ? x : x87_store(Math.Asin(x), true));
    }

    // t6mp 0095d130: hks::math_atan (FLD1; FPATAN).
    static int hks_math_atan(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, float.IsNaN(x) ? x : (float)Math.Atan2(x, 1.0));
    }

    // t6mp 0095d160: hks::math_atan2. Argument 1 spilled as a double, argument 2 loaded; FLD arg2; FLD arg1; FXCH;
    // FPATAN = atan2(arg1, arg2).
    static int hks_math_atan2(uint L)
    {
        double y = x87_load(hks_luaL_checknumber(L, 1));
        float x = x87_load(hks_luaL_checknumber(L, 2));
        if (double.IsNaN(y))
            return hks_math_push(L, (float)y);
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        return hks_math_push(L, (float)Math.Atan2(y, x));
    }

    // t6mp 0095d1b0: hks::math_ceil (cdecl ceil, 00a75510).
    static int hks_math_ceil(uint L) => hks_math_push(L, (float)Math.Ceiling((double)hks_luaL_checknumber(L, 1)));

    // t6mp 0095d1f0: hks::math_cos (FCOS).
    static int hks_math_cos(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        if (float.IsInfinity(x))
            return hks_math_push(L, x87_indefinite());
        if (Math.Abs((double)x) >= TWO63)
            return hks_math_push(L, x);             // C2 set: the operand is left unchanged
        return hks_math_push(L, (float)x87_fcos(x));
    }

    // t6mp 0095d220: hks::math_cosh (call _CIcosh, 00a7dba2).
    static int hks_math_cosh(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, float.IsNaN(x) ? x : (float)Math.Cosh(x));
    }

    // t6mp 00664660: hks::math_deg: x * 57.29578f (float at 00c4de8c = 0x42652ee1): one float rounding.
    static int hks_math_deg(uint L) =>
        hks_math_push(L, hks_luaL_checknumber(L, 1) * BitConverter.UInt32BitsToSingle(0x42652ee1u));

    // log2(e) as FLDL2E loads it (round to nearest): 0xB8AA3B295C17F0BC * 2^-63.
    static readonly BigInteger s_l2e64 = BigInteger.Parse("0B8AA3B295C17F0BC", System.Globalization.NumberStyles.HexNumber);

    // x * FLDL2E rounded to 53 bits (FMULP under PC53); x is a finite float.
    static double x87_mul_l2e_pc53(float x)
    {
        if (x == 0)
            return (double)x;                       // +-0 * l2e keeps the sign
        int bits = BitConverter.SingleToInt32Bits(x);
        bool neg = bits < 0;
        int e = (bits >> 23) & 0xff;
        int m = bits & 0x7fffff;
        if (e == 0)
            e = 1;
        else
            m |= 0x800000;
        e -= 150;                                   // x = m * 2^e
        BigInteger p = new BigInteger(m) * s_l2e64; // x * l2e = p * 2^(e - 63)
        int exp2 = e - 63;
        // round p to 53 significant bits (nearest-even)
        long bitlen = (long)p.GetBitLength();
        if (bitlen > 53)
        {
            int shift = (int)(bitlen - 53);
            BigInteger q = p >> shift;
            BigInteger rem = p - (q << shift);
            BigInteger half = BigInteger.One << (shift - 1);
            if (rem > half || (rem == half && !q.IsEven))
                q += 1;
            p = q;
            exp2 += shift;
        }
        double r = Math.ScaleB((double)p, exp2);
        return neg ? -r : r;
    }

    // t6mp 0095d250: hks::math_exp: FLDL2E; FMULP; FLD ST0; FRNDINT; FXCH; FSUB ST0,ST1; F2XM1; FLD1; FADDP; FSCALE;
    // FSTP ST1. +-inf gives inf - inf in the FSUB: the indefinite.
    static int hks_math_exp(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        if (float.IsInfinity(x))
            return hks_math_push(L, x87_indefinite());
        double t = x87_mul_l2e_pc53(x);
        double n = Math.Round(t, MidpointRounding.ToEven);
        double f = t - n;
        double p = Math.Pow(2.0, f);                // F2XM1 + FLD1 + FADDP (rounded to 53 bits)
        return hks_math_push(L, (float)Math.ScaleB(p, (int)n));
    }

    // t6mp 0095d290: hks::math_floor (cdecl floor, 00a73aa0).
    static int hks_math_floor(uint L) => hks_math_push(L, (float)Math.Floor((double)hks_luaL_checknumber(L, 1)));

    // t6mp 0095d2d0: hks::math_fmod: arg1 spilled as a double, arg2 loaded; FLD arg1; FXCH; call _CIfmod
    // (fmod(arg1, arg2): the exact FPREM remainder; a zero divisor or an infinite dividend is invalid).
    static int hks_math_fmod(uint L)
    {
        double a = x87_load(hks_luaL_checknumber(L, 1));
        float b = x87_load(hks_luaL_checknumber(L, 2));
        if (double.IsNaN(a))
            return hks_math_push(L, (float)a);
        if (float.IsNaN(b))
            return hks_math_push(L, b);
        return hks_math_push(L, x87_store(a % b, true));
    }

    // t6mp 0062be30: hks::math_frexp: m = frexp((double)x, &e) (00a784c8); pushes (float)m then (float)e; returns 2.
    static int hks_math_frexp(uint L)
    {
        double x = hks_luaL_checknumber(L, 1);
        int e = 0;
        double m = x;
        if (x != 0 && double.IsFinite(x))
        {
            e = Math.ILogB(x) + 1;
            m = Math.ScaleB(x, -e);
        }
        L_push(L, HksObject.Number((float)m));
        L_push(L, HksObject.Number((float)e));
        return 2;
    }

    // t6mp 00464c90: hks::math_ldexp: x kept as a float, e = the inline truncating checkinteger of argument 2,
    // ldexp((double)x, e) (00a7af06).
    static int hks_math_ldexp(uint L)
    {
        float x = hks_luaL_checknumber(L, 1);
        int e = hks_math_checkinteger_inline(L, 2);
        return hks_math_push(L, (float)Math.ScaleB((double)x, e));
    }

    // t6mp 0095d320: hks::math_log (FLDLN2; FXCH; FYL2X): a negative operand is invalid, zero divides by zero.
    static int hks_math_log(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        return hks_math_push(L, x87_store(Math.Log(x), true));
    }

    // t6mp 0095d350: hks::math_log10 (FLDLG2; FXCH; FYL2X).
    static int hks_math_log10(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        return hks_math_push(L, x87_store(Math.Log10(x), true));
    }

    // t6mp 0041f670: hks::math_max. n = top - base; m = checknumber(1); for i = 2..n checknumber(i), kept when
    // v > m (COMISS; JBE).
    static int hks_math_max(uint L)
    {
        int n = hks_gettop(L);
        float m = hks_luaL_checknumber(L, 1);
        for (int i = 2; i <= n; ++i)
        {
            float v = hks_luaL_checknumber(L, i);
            if (v > m)
                m = v;
        }
        return hks_math_push(L, m);
    }

    // t6mp 0047f160: hks::math_min: as math_max with m > v.
    static int hks_math_min(uint L)
    {
        int n = hks_gettop(L);
        float m = hks_luaL_checknumber(L, 1);
        for (int i = 2; i <= n; ++i)
        {
            float v = hks_luaL_checknumber(L, i);
            if (m > v)
                m = v;
        }
        return hks_math_push(L, m);
    }

    // t6mp 006e7e40: hks::math_modf: f = modf((double)x, &ip) (00a78380); pushes (float)ip then (float)f; returns 2.
    static int hks_math_modf(uint L)
    {
        double x = hks_luaL_checknumber(L, 1);
        double ip = Math.Truncate(x);
        double f = double.IsInfinity(x) ? 0.0 * Math.Sign(x) : x - ip;
        if (x < 0 && f == 0)
            f = -0.0;
        L_push(L, HksObject.Number((float)ip));
        L_push(L, HksObject.Number((float)f));
        return 2;
    }

    // t6mp 0095d380: hks::math_pow: as math_fmod with _CIpow (00a75e30).
    static int hks_math_pow(uint L)
    {
        double a = x87_load(hks_luaL_checknumber(L, 1));
        float b = x87_load(hks_luaL_checknumber(L, 2));
        if (double.IsNaN(a))
            return hks_math_push(L, (float)a);
        if (float.IsNaN(b))
            return hks_math_push(L, b);
        return hks_math_push(L, x87_store(Math.Pow(a, b), true));
    }

    // t6mp 0057cab0: hks::math_rad: x * 0.017453292f (float at 00c2a258 = 0x3c8efa35).
    static int hks_math_rad(uint L) =>
        hks_math_push(L, hks_luaL_checknumber(L, 1) * BitConverter.UInt32BitsToSingle(0x3c8efa35u));

    // The SSE floor sequence inlined twice in math_random (0069d02f.. and 0069d0e0..): sign = x & 0x80000000;
    // magic = 2^23 when |x| < 2^23 else 0, OR sign; r = (x + magic) - magic; subtract 1.0 when r - x > sign
    // (CMPNLESS).
    static float hks_math_floor_sse(float x)
    {
        uint xb = BitConverter.SingleToUInt32Bits(x);
        uint sign = xb & 0x80000000u;
        float two23 = 8388608.0f;
        bool lt = BitConverter.UInt32BitsToSingle(xb ^ sign) < two23;
        float magic = BitConverter.UInt32BitsToSingle((lt ? BitConverter.SingleToUInt32Bits(two23) : 0u) | sign);
        float r = (x + magic) - magic;
        float d = r - x;
        float signf = BitConverter.UInt32BitsToSingle(sign);
        if (!(d <= signf))
            r -= 1.0f;
        return r;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0069cf90: hks::math_random. r = (float)(rand() % 0x7fff) * 3.0518509e-05f (00c43138 = 0x38000100).
    // n = top - base: 0 -> r; 1 -> u = checkinteger(1), "interval is empty" unless (float)u >= 1.0, floor(u * r) + 1;
    // >= 2 -> lo, hi = checkinteger(1), (2), "interval is empty" at 2 unless hi >= lo, floor((hi - lo + 1) * r) + lo.
    // ---------------------------------------------------------------------------
    static int hks_math_random(uint L)
    {
        float r = (float)(HksCrt.rand() % 0x7fff) * BitConverter.UInt32BitsToSingle(0x38000100u);
        int n = hks_gettop(L);
        float v;
        if (n == 0)
            return hks_math_push(L, r);
        if (n == 1)
        {
            float u = (float)hks_luaL_checkinteger(L, 1);
            if (!(u >= 1.0f))
                hksi_luaL_argerror(L, 1, "interval is empty"u8);
            v = hks_math_floor_sse(u * r) + 1.0f;
        }
        else
        {
            if (n < 2)
                return 1;
            float lo = (float)hks_luaL_checkinteger(L, 1);
            float hi = (float)hks_luaL_checkinteger(L, 2);
            if (!(hi >= lo))
                hksi_luaL_argerror(L, 2, "interval is empty"u8);
            v = hks_math_floor_sse(((hi - lo) + 1.0f) * r) + lo;
        }
        return hks_math_push(L, v);
    }

    // t6mp 006ce0d0: hks::math_randomseed: srand (00a75016) of the inline truncating checkinteger of argument 1.
    static int hks_math_randomseed(uint L)
    {
        HksCrt.srand((uint)hks_math_checkinteger_inline(L, 1));
        return 0;
    }

    // t6mp 0095d3d0: hks::math_sin (FSIN).
    static int hks_math_sin(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        if (float.IsInfinity(x))
            return hks_math_push(L, x87_indefinite());
        if (Math.Abs((double)x) >= TWO63)
            return hks_math_push(L, x);
        return hks_math_push(L, (float)x87_fsin(x));
    }

    // t6mp 0095d400: hks::math_sinh (call _CIsinh, 00a7db98).
    static int hks_math_sinh(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, float.IsNaN(x) ? x : (float)Math.Sinh(x));
    }

    // t6mp 0095d430: hks::math_sqrt (FSQRT under PC53, then FSTP float: equal to the float square root).
    static int hks_math_sqrt(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        return hks_math_push(L, x87_store(Math.Sqrt(x), true));
    }

    // t6mp 0095d460: hks::math_tan (FPTAN; FSTP ST0). |x| >= 2^63 leaves the operand without pushing 1.0, so the
    // second FSTP pops an empty register: the indefinite.
    static int hks_math_tan(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        if (float.IsNaN(x))
            return hks_math_push(L, x);
        if (float.IsInfinity(x) || Math.Abs((double)x) >= TWO63)
            return hks_math_push(L, x87_indefinite());
        return hks_math_push(L, (float)x87_fptan(x));
    }

    // t6mp 0095d490: hks::math_tanh (call _CItanh, 00a7dba9).
    static int hks_math_tanh(uint L)
    {
        float x = x87_load(hks_luaL_checknumber(L, 1));
        return hks_math_push(L, float.IsNaN(x) ? x : (float)Math.Tanh(x));
    }

    public const uint T6_luaopen_math = 0x00480e20;

    // t6mp 00c8c518.
    static readonly hks_luaL_Reg[] hks_math_funcs =
    [
        new("abs"u8.ToArray(), 0x0095d0a0), new("acos"u8.ToArray(), 0x0095d0d0), new("asin"u8.ToArray(), 0x0095d100),
        new("atan"u8.ToArray(), 0x0095d130), new("atan2"u8.ToArray(), 0x0095d160), new("ceil"u8.ToArray(), 0x0095d1b0),
        new("cos"u8.ToArray(), 0x0095d1f0), new("cosh"u8.ToArray(), 0x0095d220), new("deg"u8.ToArray(), 0x00664660),
        new("exp"u8.ToArray(), 0x0095d250), new("floor"u8.ToArray(), 0x0095d290), new("fmod"u8.ToArray(), 0x0095d2d0),
        new("frexp"u8.ToArray(), 0x0062be30), new("ldexp"u8.ToArray(), 0x00464c90), new("log"u8.ToArray(), 0x0095d320),
        new("log10"u8.ToArray(), 0x0095d350), new("max"u8.ToArray(), 0x0041f670), new("min"u8.ToArray(), 0x0047f160),
        new("modf"u8.ToArray(), 0x006e7e40), new("pow"u8.ToArray(), 0x0095d380), new("rad"u8.ToArray(), 0x0057cab0),
        new("random"u8.ToArray(), 0x0069cf90), new("randomseed"u8.ToArray(), 0x006ce0d0), new("sqrt"u8.ToArray(), 0x0095d430),
        new("sin"u8.ToArray(), 0x0095d3d0), new("sinh"u8.ToArray(), 0x0095d400), new("tan"u8.ToArray(), 0x0095d460),
        new("tanh"u8.ToArray(), 0x0095d490),
    ];

    static void hks_registerMathLib()
    {
        HksNatives.Register(0x0095d0a0, hks_math_abs, "hks::math_abs");
        HksNatives.Register(0x0095d0d0, hks_math_acos, "hks::math_acos");
        HksNatives.Register(0x0095d100, hks_math_asin, "hks::math_asin");
        HksNatives.Register(0x0095d130, hks_math_atan, "hks::math_atan");
        HksNatives.Register(0x0095d160, hks_math_atan2, "hks::math_atan2");
        HksNatives.Register(0x0095d1b0, hks_math_ceil, "hks::math_ceil");
        HksNatives.Register(0x0095d1f0, hks_math_cos, "hks::math_cos");
        HksNatives.Register(0x0095d220, hks_math_cosh, "hks::math_cosh");
        HksNatives.Register(0x00664660, hks_math_deg, "hks::math_deg");
        HksNatives.Register(0x0095d250, hks_math_exp, "hks::math_exp");
        HksNatives.Register(0x0095d290, hks_math_floor, "hks::math_floor");
        HksNatives.Register(0x0095d2d0, hks_math_fmod, "hks::math_fmod");
        HksNatives.Register(0x0062be30, hks_math_frexp, "hks::math_frexp");
        HksNatives.Register(0x00464c90, hks_math_ldexp, "hks::math_ldexp");
        HksNatives.Register(0x0095d320, hks_math_log, "hks::math_log");
        HksNatives.Register(0x0095d350, hks_math_log10, "hks::math_log10");
        HksNatives.Register(0x0041f670, hks_math_max, "hks::math_max");
        HksNatives.Register(0x0047f160, hks_math_min, "hks::math_min");
        HksNatives.Register(0x006e7e40, hks_math_modf, "hks::math_modf");
        HksNatives.Register(0x0095d380, hks_math_pow, "hks::math_pow");
        HksNatives.Register(0x0057cab0, hks_math_rad, "hks::math_rad");
        HksNatives.Register(0x0069cf90, hks_math_random, "hks::math_random");
        HksNatives.Register(0x006ce0d0, hks_math_randomseed, "hks::math_randomseed");
        HksNatives.Register(0x0095d430, hks_math_sqrt, "hks::math_sqrt");
        HksNatives.Register(0x0095d3d0, hks_math_sin, "hks::math_sin");
        HksNatives.Register(0x0095d400, hks_math_sinh, "hks::math_sinh");
        HksNatives.Register(0x0095d460, hks_math_tan, "hks::math_tan");
        HksNatives.Register(0x0095d490, hks_math_tanh, "hks::math_tanh");
        HksNatives.Register(T6_luaopen_math, luaopen_math, "luaopen_math");
    }

    // ---------------------------------------------------------------------------
    // t6mp 00480e20: luaopen_math: openlib "math" over 00c8c518; pi = the float at 00bf48ec (0x40490fdb); huge = the
    // double at 01052b90 (+inf) through CVTPD2PS; mod = gettable(math, "fmod") stored under "mod".
    // ---------------------------------------------------------------------------
    public static int luaopen_math(uint L)
    {
        hksI_openlib(L, "math"u8.ToArray(), hks_math_funcs, 0, 1);
        hks_pushnumber(L, BitConverter.UInt32BitsToSingle(0x40490fdbu));
        hks_setfield(L, -2, "pi"u8);
        hks_pushnumber(L, (float)double.PositiveInfinity);
        hks_setfield(L, -2, "huge"u8);
        hks_pushlstring(L, "fmod"u8);
        HksObject t = getobj(L_top(L) - 16);
        HksObject k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, t.t, t.v, k.t, k.v));
        hks_setfield(L, -2, "mod"u8);
        return 1;
    }
}
