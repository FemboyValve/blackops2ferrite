using System.Buffers.Binary;

namespace T6.Content.Hks;

// ============================================================================
// The statically linked MSVC C runtime (LIBCMT, the Visual Studio 2010 CRT t6mp.exe carries) as the HavokScript
// standard libraries reach it: the printf core (_output_l / _output_s_l) with its floating-point conversion chain
// (_cfltcvt -> _cftoe / _cftof / _cftog -> _fltout2 -> __dtold + $I10_OUTPUT -> _fptostr), the _vsnprintf /
// _vsnprintf_s(_TRUNCATE) string sinks, rand / srand, strtoul and the C-locale ctype.
//
// Evidence: the recovered LIBCMT objects of the same CRT build in the BO2 reconstruction
// (E:\GitHub\BlackOps2\Engine\ThirdParty\LIBCMT_{_x10fout_,_cfout_,_fptostr,cvt,vsnprnc,strtol,rand,toupper}.obj_*,
// raw Ghidra bodies from CoDMPServer_s_PC.exe, which links the identical LIBCMT) and the disassembly of that exe:
//   * __output_s_l 009820a9: float precision default 6, 'g' precision 0 -> 1, cap 0x200 (MAXPRECISION), heap buffer
//     of precision + 0x15d (_CVTBUFSIZE) past 0xa3; integer precision cap 0x200, 'p' = precision 8 + 'X';
//     _forcdecpt when '#' and precision 0, _cropzeros for 'g' without '#'.
//   * _cftog_l 00973d8e: the structure's decpt is NOT modified (the Ghidra body's "local_30.decpt - 1" is a register
//     temporary); a rounding carry drops the last digit before the f-form.
//   * $I10_OUTPUT 009866b4: the 12-byte arithmetic with __ld12mul inlined; the power tables __pow10pos 00ba26d0 and
//     __pow10neg 00ba2830 (29 x 12 bytes each, read from the server image below) and the 0.1 constant
//     {cccc cccccccc cccccccc, 3ffb}.
// The CRT's own locale is never changed by t6mp (___locale_changed == 0): every ctype/toupper is the C locale.
// Names are the CRT's; the addresses in the banners are the server image's (CoDMPServer_s_PC.exe) unless stated.
// ============================================================================

/// <summary>The MSVC CRT entry points the HavokScript libraries call, with their retail semantics.</summary>
internal static class HksCrt
{
    // =============================================================================================================
    // C-locale ctype (the _ctype table's C-locale classification: ASCII only, nothing at or above 0x80)
    // =============================================================================================================

    public static bool isdigit(int c) => c >= '0' && c <= '9';
    public static bool isspace(int c) => c == ' ' || (c >= 0x09 && c <= 0x0d);
    public static bool isalpha(int c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    // 0096d5e2 toupper / tolower with ___locale_changed == 0: `c - 'a' < 26 (unsigned) ? c - 0x20 : c`.
    public static int toupper(int c) => (uint)(c - 'a') < 26 ? c - 0x20 : c;
    public static int tolower(int c) => (uint)(c - 'A') < 26 ? c + 0x20 : c;

    // =============================================================================================================
    // rand / srand (0096cdb8 / 0096cda6): the per-thread _tiddata._holdrand, 1 until srand. The HKS VM runs on one
    // thread, so the thread-static state is the main thread's ptd->_holdrand of retail.
    // =============================================================================================================

    [ThreadStatic] static uint holdrand_;
    [ThreadStatic] static bool holdrandInit_;

    /// <summary>NOT RETAIL, diagnostics: this thread's stream state (the value a first rand() would step from when unseeded is 1).</summary>
    internal static uint State => holdrandInit_ ? holdrand_ : 1;

    public static int rand()
    {
        if (!holdrandInit_)
        {
            holdrand_ = 1;
            holdrandInit_ = true;
        }
        holdrand_ = unchecked(holdrand_ * 0x343fd + 0x269ec3);
        return (int)(holdrand_ >> 16 & 0x7fff);
    }

    public static void srand(uint seed)
    {
        holdrand_ = seed;
        holdrandInit_ = true;
    }

    // =============================================================================================================
    // strtoul (0096dba7 -> strtoxl 0096d951, flags FL_UNSIGNED). `s` is the NUL-terminated subject (the span ends at
    // or before the terminator; reading past it yields 0 as the terminator would). `end` receives the index strtoxl
    // stores through endptr (0 when no digit was read).
    // =============================================================================================================

    public static uint strtoul(ReadOnlySpan<byte> s, out int end, int ibase)
    {
        static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;
        const int FL_UNSIGNED = 1, FL_NEG = 2, FL_OVERFLOW = 4, FL_READDIGIT = 8;
        int flags = FL_UNSIGNED;
        end = 0;
        if (ibase != 0 && (ibase < 2 || ibase > 36))
            return 0;      // EINVAL + _invalid_parameter_noinfo (the default handler returns)
        uint number = 0;
        int p = 0;
        byte c = At(s, p++);
        while (isspace(c))
            c = At(s, p++);
        if (c == '-')
        {
            flags |= FL_NEG;
            c = At(s, p++);
        }
        else if (c == '+')
        {
            c = At(s, p++);
        }
        if (ibase == 0)
        {
            if (c != '0')
                ibase = 10;
            else if (At(s, p) == 'x' || At(s, p) == 'X')
                ibase = 16;
            else
                ibase = 8;
        }
        if (ibase == 16 && c == '0' && (At(s, p) == 'x' || At(s, p) == 'X'))
        {
            ++p;
            c = At(s, p++);
        }
        uint maxval = 0xffffffffu / (uint)ibase;
        uint maxrem = 0xffffffffu % (uint)ibase;
        for (; ; )
        {
            uint digval;
            if (isdigit(c))
                digval = (uint)(c - '0');
            else if (isalpha(c))
                digval = (uint)(toupper(c) - 'A' + 10);
            else
                break;
            if (digval >= (uint)ibase)
                break;
            if (number < maxval || (number == maxval && digval <= maxrem))
            {
                number = number * (uint)ibase + digval;
                flags |= FL_READDIGIT;
            }
            else
            {
                flags |= FL_OVERFLOW | FL_READDIGIT;
            }
            c = At(s, p++);
        }
        --p;
        if ((flags & FL_READDIGIT) == 0)
        {
            p = 0;
            number = 0;
        }
        else if ((flags & FL_OVERFLOW) != 0)
        {
            number = 0xffffffffu;   // ERANGE, FL_UNSIGNED
        }
        end = p;
        if ((flags & FL_NEG) != 0)
            number = unchecked((uint)-(int)number);
        return number;
    }

    // =============================================================================================================
    // strtod (t6mp _strtod 00a7dd3b -> __strtod_l 00a7dc18 -> _fltin2 00a8763d -> __strgtold12_l 00a876e4 +
    // _ld12tod): the decimal string parsed into a 12-byte long double (__mtold12 of up to 24 significant digits, then
    // __multtenpow12 with the image's power tables), rounded to a double by _ld12tod. `s` is the NUL-terminated
    // subject (reads past the span yield the terminator); `end` receives the index strtod stores through endptr.
    // =============================================================================================================

    public static double strtod(ReadOnlySpan<byte> s, out int end)
    {
        static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;
        // __strtod_l: skip _SPACE characters, _fltin2, then the flag cases (00a7dcc2..00a7dd19)
        int ptr = 0;
        while (isspace(At(s, ptr)))
            ptr++;
        _fltin2(s, ptr, out uint flags, out int nbytes, out double dval);
        end = ptr + nbytes;
        if ((flags & 0x240) != 0)
        {
            end = 0;
            return 0.0;
        }
        if ((flags & 0x81) != 0)
            return At(s, ptr) == '-' ? double.NegativeInfinity : double.PositiveInfinity;   // ERANGE
        if ((flags & 0x100) != 0 && dval == 0.0)
            return 0.0;                                                                    // ERANGE, +0
        return dval;
    }

    // 00a8763d _fltin2: __strgtold12_l(&ld12, &end, str, 0, 0, 0, 0), _ld12tod unless no digits; flags 0x200 no
    // digits, 0x80 overflow, 0x100 underflow.
    static void _fltin2(ReadOnlySpan<byte> s, int start, out uint flags, out int nbytes, out double dval)
    {
        var ld12 = new byte[12];
        uint sld = __strgtold12_l(ld12, s, start, out int endIndex, 0, 0, 0, 0);
        flags = 0;
        if ((sld & 4) == 0)
        {
            int status = _ld12tod(ld12, out dval);
            if ((sld & 2) != 0 || status == 2)
                flags = 0x80;
            if ((sld & 1) != 0 || status == 1)
                flags |= 0x100;
        }
        else
        {
            flags = 0x200;
            dval = 0.0;
        }
        nbytes = endIndex - start;
    }

    // 00a876e4 __strgtold12_l: the state machine (INIT, EAT0L, SIGNM, GETL, GETR, POINT, E, EXPSIGN, EAT0E, GETE,
    // END, E_IMPLICIT) over at most 25 mantissa digits (the 25th only rounds the 24th), exponents clamped at 5201,
    // then __mtold12 and __multtenpow12; flags 1 underflow, 2 overflow, 4 no digits. The decimal point is the C
    // locale's '.'.
    static uint __strgtold12_l(byte[] pld12, ReadOnlySpan<byte> str, int start, out int pEnd, int mult12, int scale,
                               int decpt, int implicitE)
    {
        static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;
        static bool IsNzDigit(byte c) => (byte)(c - '1') < 9;
        static bool IsDigit(byte c) => c >= '0' && c <= '9';
        const int TMAX10 = 5200, TMIN10 = -5200;
        var buf = new byte[25];
        int manp = 0;
        ushort manSign = 0;
        int expSign = 1;
        int manlen = 0;
        bool foundDigit = false, foundDecpoint = false, foundExponent = false, overflow = false, underflow = false;
        int pow = 0;
        int expAdj = 0;
        uint resultFlags = 0;
        int p = start;
        while (At(str, p) is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
            p++;
        int savedp = p;
        int state = 0;
        const int S_INIT = 0, S_EAT0L = 1, S_SIGNM = 2, S_GETL = 3, S_GETR = 4, S_POINT = 5, S_E = 6, S_EXPSIGN = 7,
            S_EAT0E = 8, S_GETE = 9, S_END = 10, S_E_IMPLICIT = 11;
        int strStart = start;                         // `str` itself (before the blank skip)
        while (state != S_END)
        {
            byte c = At(str, p++);
            switch (state)
            {
                case S_INIT:
                    if (IsNzDigit(c))
                    {
                        state = S_GETL;
                        p--;
                    }
                    else if (c == '.')
                        state = S_POINT;
                    else if (c == '0')
                        state = S_EAT0L;
                    else if (c == '+')
                    {
                        state = S_SIGNM;
                        manSign = 0;
                    }
                    else if (c == '-')
                    {
                        state = S_SIGNM;
                        manSign = 0x8000;
                    }
                    else
                    {
                        state = S_END;
                        p--;
                    }
                    break;
                case S_EAT0L:
                    foundDigit = true;
                    if (IsNzDigit(c))
                    {
                        state = S_GETL;
                        p--;
                    }
                    else if (c == '.')
                        state = S_GETR;
                    else if (c == '0')
                        state = S_EAT0L;
                    else if (c is (byte)'E' or (byte)'e' or (byte)'D' or (byte)'d')
                        state = S_E;
                    else if (c is (byte)'+' or (byte)'-')
                    {
                        p--;
                        state = S_E_IMPLICIT;
                    }
                    else
                    {
                        state = S_END;
                        p--;
                    }
                    break;
                case S_SIGNM:
                    if (IsNzDigit(c))
                    {
                        state = S_GETL;
                        p--;
                    }
                    else if (c == '.')
                        state = S_POINT;
                    else if (c == '0')
                        state = S_EAT0L;
                    else
                    {
                        state = S_END;
                        p = strStart;
                    }
                    break;
                case S_GETL:
                    foundDigit = true;
                    for (; IsDigit(c); c = At(str, p++))
                    {
                        if (manlen < 25)
                        {
                            manlen++;
                            buf[manp++] = (byte)(c - '0');
                        }
                        else
                        {
                            expAdj++;
                        }
                    }
                    if (c == '.')
                        state = S_GETR;
                    else if (c is (byte)'E' or (byte)'e' or (byte)'D' or (byte)'d')
                        state = S_E;
                    else if (c is (byte)'+' or (byte)'-')
                    {
                        p--;
                        state = S_E_IMPLICIT;
                    }
                    else
                    {
                        state = S_END;
                        p--;
                    }
                    break;
                case S_GETR:
                    foundDigit = true;
                    foundDecpoint = true;
                    if (manlen == 0)
                    {
                        for (; c == '0'; c = At(str, p++))
                            expAdj--;
                    }
                    for (; IsDigit(c); c = At(str, p++))
                    {
                        if (manlen < 25)
                        {
                            manlen++;
                            buf[manp++] = (byte)(c - '0');
                            expAdj--;
                        }
                    }
                    if (c is (byte)'E' or (byte)'e' or (byte)'D' or (byte)'d')
                        state = S_E;
                    else if (c is (byte)'+' or (byte)'-')
                    {
                        p--;
                        state = S_E_IMPLICIT;
                    }
                    else
                    {
                        state = S_END;
                        p--;
                    }
                    break;
                case S_POINT:
                    foundDecpoint = true;
                    if (IsDigit(c))
                    {
                        state = S_GETR;
                        p--;
                    }
                    else
                    {
                        state = S_END;
                        p = strStart;
                    }
                    break;
                case S_E:
                    savedp = p - 2;
                    if (IsNzDigit(c))
                    {
                        state = S_GETE;
                        p--;
                    }
                    else if (c == '0')
                        state = S_EAT0E;
                    else if (c == '-')
                    {
                        expSign = -1;
                        state = S_EXPSIGN;
                    }
                    else if (c == '+')
                        state = S_EXPSIGN;
                    else
                    {
                        state = S_END;
                        p = savedp;
                    }
                    break;
                case S_EAT0E:
                    foundExponent = true;
                    for (; c == '0'; c = At(str, p++))
                    {
                    }
                    if (IsNzDigit(c))
                    {
                        state = S_GETE;
                        p--;
                    }
                    else
                    {
                        state = S_END;
                        p--;
                    }
                    break;
                case S_EXPSIGN:
                    if (IsNzDigit(c))
                    {
                        state = S_GETE;
                        p--;
                    }
                    else if (c == '0')
                        state = S_EAT0E;
                    else
                    {
                        state = S_END;
                        p = savedp;
                    }
                    break;
                case S_GETE:
                {
                    foundExponent = true;
                    int longpow = 0;
                    for (; IsDigit(c); c = At(str, p++))
                    {
                        longpow = longpow * 10 + (c - '0');
                        if (longpow > TMAX10)
                        {
                            longpow = TMAX10 + 1;
                            break;
                        }
                    }
                    pow = longpow;
                    for (; IsDigit(c); c = At(str, p++))
                    {
                    }
                    state = S_END;
                    p--;
                    break;
                }
                case S_E_IMPLICIT:
                    if (implicitE != 0)
                    {
                        savedp = p - 1;
                        if (c == '-')
                        {
                            expSign = -1;
                            state = S_EXPSIGN;
                        }
                        else if (c == '+')
                            state = S_EXPSIGN;
                        else
                        {
                            state = S_END;
                            p = savedp;
                        }
                    }
                    else
                    {
                        state = S_END;
                        p--;
                    }
                    break;
            }
        }
        pEnd = p;
        ushort u = 0;
        uint ul0 = 0, ul1 = 0;
        ushort uexp = 0;
        var tmp = new byte[12];
        if (foundDigit && !overflow && !underflow)
        {
            if (manlen > 24)
            {
                if (buf[23] >= 5)
                    buf[23]++;
                manlen = 24;
                manp--;
                expAdj++;
            }
            if (manlen > 0)
            {
                for (manp--; buf[manp] == 0; manp--)
                {
                    manlen--;
                    expAdj++;
                }
                __mtold12(buf, manlen, tmp);
                if (expSign < 0)
                    pow = -pow;
                pow += expAdj;
                if (!foundExponent)
                    pow += scale;
                if (!foundDecpoint)
                    pow -= decpt;
                if (pow > TMAX10)
                {
                    overflow = true;
                }
                else if (pow < TMIN10)
                {
                    underflow = true;
                }
                else
                {
                    if (mult12 == 0)
                        W16(tmp, 0, 0);
                    __multtenpow12_raw(tmp, pow);
                    u = U16(tmp, 0);
                    ul0 = U32(tmp, 2);
                    ul1 = U32(tmp, 6);
                    uexp = U16(tmp, 10);
                }
            }
        }
        if (!foundDigit)
        {
            resultFlags |= 4;
        }
        else if (overflow)
        {
            u = 0;
            ul0 = 0;
            ul1 = 0x80000000u;
            uexp = 0x7fff;
            resultFlags |= 2;
        }
        else if (underflow)
        {
            u = 0;
            ul0 = ul1 = 0;
            uexp = 0;
            resultFlags |= 1;
        }
        W16(pld12, 0, u);
        W32(pld12, 2, ul0);
        W32(pld12, 6, ul1);
        W16(pld12, 10, (ushort)(uexp | manSign));
        return resultFlags;
    }

    // 00984955 __mtold12 (server image): BCD digits to a 12-byte long double: ld = ld * 10 + digit over the 96-bit
    // mantissa, then normalised (16-bit word shifts, then bit shifts) with the exponent starting at 0x404e.
    static void __mtold12(byte[] man, int manlen, byte[] ld12)
    {
        ushort expn = 0x404e;
        Array.Clear(ld12);
        var tmp = new byte[12];
        for (int i = 0; i < manlen; ++i)
        {
            Array.Copy(ld12, tmp, 12);
            shl_12(ld12);
            shl_12(ld12);
            add_12(ld12, tmp);
            shl_12(ld12);
            Array.Clear(tmp);
            W32(tmp, 0, (uint)(sbyte)man[i]);
            add_12(ld12, tmp);
        }
        while (U32(ld12, 8) == 0)
        {
            W32(ld12, 8, U32(ld12, 4) >> 16);
            W32(ld12, 4, U32(ld12, 4) << 16 | U32(ld12, 0) >> 16);
            W32(ld12, 0, U32(ld12, 0) << 16);
            expn -= 16;
        }
        while ((U32(ld12, 8) & 0x8000) == 0)       // UL_HI_12 & 0x8000: the MSB at bit 79, below the exponent word
        {
            shl_12(ld12);
            expn--;
        }
        W16(ld12, 10, expn);
    }

    // The __multtenpow12 loop inlined in __strgtold12_l (the xt word already cleared when mult12 == 0).
    static void __multtenpow12_raw(byte[] pld12, int pow)
    {
        if (pow == 0)
            return;
        byte[][] table = s_pow10pos;
        if (pow < 0)
        {
            pow = -pow;
            table = s_pow10neg;
        }
        int block = -7;
        while (pow != 0)
        {
            block += 7;
            int last3 = pow & 7;
            pow >>= 3;
            if (last3 == 0)
                continue;
            byte[] py = table[block + last3 - 1];
            if (U16(py, 0) >= 0x8000)
            {
                var unround = (byte[])py.Clone();
                W32(unround, 2, U32(unround, 2) - 1);
                py = unround;
            }
            __ld12mul(pld12, py);
        }
    }

    // _ld12tod (server 00983eb3): rounds the 64-bit mantissa (+ the 16 extra bits) to 53 bits - up only when the
    // first dropped bit is set AND a later bit is set (an exact half is truncated) - then assembles the double;
    // exponents at or below -1021 take the denormal path (the saved mantissa words 0-1 shifted and rounded again),
    // below -1074 give zero, at or above 1024 infinity. Returns 0 ok, 1 underflow, 2 overflow.
    static int _ld12tod(byte[] ld12, out double result)
    {
        const int precision = 53, minExp = -1021, maxExp = 1024, bias = 1023, expWidth = 11;
        ushort expword = U16(ld12, 10);
        uint savedHi = U32(ld12, 6);
        uint savedLo = U32(ld12, 2);
        var man = new uint[3] { savedHi, savedLo, (uint)U16(ld12, 0) << 16 };
        int uexp = expword & 0x7fff;
        int exponent = uexp - 0x3fff;
        int bexp;
        int status;
        if (exponent == -0x3fff)
        {
            bexp = 0;
            status = 0;
            if (man[0] != 0 || man[1] != 0 || man[2] != 0)
            {
                man[0] = 0;
                man[1] = 0;
                status = 1;
            }
        }
        else
        {
            bool carry = RoundMan(man, precision);
            int e = carry ? uexp - 0x3ffe : exponent;
            if (e < minExp - precision)
            {
                man[0] = 0;
                man[1] = 0;
                bexp = 0;
                status = 1;
            }
            else if (e > minExp)
            {
                if (e < maxExp)
                {
                    bexp = e + bias;
                    man[0] &= 0x7fffffff;
                    ShrMan(man, expWidth);
                    status = 0;
                }
                else
                {
                    man[0] = 0x80000000;
                    man[1] = 0;
                    man[2] = 0;
                    ShrMan(man, expWidth);
                    bexp = maxExp + bias;
                    status = 2;
                }
            }
            else
            {
                int shift = minExp - exponent;
                man[0] = savedHi;
                man[1] = savedLo;
                ShrMan(man, shift);
                RoundMan(man, precision);
                ShrMan(man, expWidth + 1);
                bexp = 0;
                status = 1;
            }
        }
        man[0] = (uint)bexp << (31 - expWidth) | ((expword & 0x8000) != 0 ? 0x80000000u : 0) | man[0];
        result = BitConverter.UInt64BitsToDouble((ulong)man[0] << 32 | man[1]);
        return status;
    }

    // The rounding block of _ld12tod: when the first bit past `precision` is set and any later bit is set, add one
    // at bit precision-1 (carry propagating toward word 0); then clear everything past `precision`. Returns whether
    // the carry left word 0.
    static bool RoundMan(uint[] man, int precision)
    {
        bool carryOut = false;
        int rw = precision / 32;
        int rb = 31 - (precision & 31);
        if ((man[rw] & 1u << rb) != 0)
        {
            uint tail = man[rw] & ~(uint.MaxValue << rb);
            int w = rw;
            bool round = false;
            for (; ; )
            {
                if (tail != 0)
                {
                    round = true;
                    break;
                }
                w++;
                if (w > 2)
                    break;
                tail = man[w];
            }
            if (round)
            {
                int kw = (precision - 1) / 32;
                uint bit = 1u << (31 - ((precision - 1) & 31));
                ulong sum = (ulong)man[kw] + bit;
                man[kw] = (uint)sum;
                bool carry = sum > 0xffffffffu;
                for (int i = kw - 1; i >= 0 && carry; --i)
                {
                    sum = (ulong)man[i] + 1;
                    man[i] = (uint)sum;
                    carry = sum > 0xffffffffu;
                }
                carryOut = carry;
            }
        }
        man[rw] &= uint.MaxValue << rb;
        for (int i = rw + 1; i < 3; ++i)
            man[i] = 0;
        return carryOut;
    }

    // _ShrMan: the 96-bit word array shifted right by n bits (bits within words first, then whole words).
    static void ShrMan(uint[] man, int n)
    {
        int words = n / 32;
        int bits = n & 31;
        if (bits != 0)
        {
            uint carry = 0;
            for (int i = 0; i < 3; ++i)
            {
                uint v = man[i];
                man[i] = v >> bits | carry;
                carry = (v & ~(uint.MaxValue << bits)) << (32 - bits);
            }
        }
        for (int i = 2; i >= 0; --i)
            man[i] = i < words ? 0 : man[i - words];
    }

    // =============================================================================================================
    // The printf core
    // =============================================================================================================

    const int FL_SIGN = 0x1, FL_SIGNSP = 0x2, FL_LEFT = 0x4, FL_LEADZERO = 0x8, FL_LONG = 0x10, FL_SHORT = 0x20,
        FL_SIGNED = 0x40, FL_ALTERNATE = 0x80, FL_NEGATIVE = 0x100, FL_FORCEOCTAL = 0x200, FL_LONGDOUBLE = 0x400,
        FL_WIDECHAR = 0x800, FL_LONGLONG = 0x1000, FL_I64 = 0x8000;
    const int BUFFERSIZE = 0x200;          // also MAXPRECISION
    const int CVTBUFSIZE = 0x15d;          // _CVTBUFSIZE (309 + 40)

    static readonly byte[] s_nullstring = "(null)"u8.ToArray();

    /// <summary>
    /// The complete character stream <c>_output_l</c> (non-secure: <paramref name="secure"/> false) or
    /// <c>_output_s_l</c> produces for <paramref name="format"/> (read up to its first NUL) and
    /// <paramref name="args"/>. The stream sinks (<see cref="_vsnprintf"/>, <see cref="_vsnprintf_s"/>) cut it.
    /// </summary>
    public static byte[] _output(ReadOnlySpan<byte> format, ReadOnlySpan<HksPrintfArg> args, bool secure)
    {
        var o = new List<byte>(format.Length + 16);
        int ai = 0;
        int fi = 0;
        byte At(ReadOnlySpan<byte> f, int i) => i < f.Length ? f[i] : (byte)0;
        HksPrintfArg Next(ReadOnlySpan<HksPrintfArg> a)
        {
            if (ai >= a.Length)
                throw new HksTrapException(0, "printf: more conversions than arguments");
            return a[ai++];
        }
        for (; ; )
        {
            byte ch = At(format, fi++);
            if (ch == 0)
                break;
            if (ch != '%')
            {
                o.Add(ch);
                continue;
            }
            // ST_PERCENT .. ST_TYPE
            int flags = 0;
            int fldwidth = 0;
            int precision = -1;
            ch = At(format, fi++);
            if (ch == '%')
            {
                o.Add((byte)'%');
                continue;
            }
            for (; ; ch = At(format, fi++))
            {
                if (ch == '-') flags |= FL_LEFT;
                else if (ch == '+') flags |= FL_SIGN;
                else if (ch == ' ') flags |= FL_SIGNSP;
                else if (ch == '#') flags |= FL_ALTERNATE;
                else if (ch == '0') flags |= FL_LEADZERO;
                else break;
            }
            if (ch == '*')
            {
                fldwidth = (int)Next(args).I;
                if (fldwidth < 0)
                {
                    flags |= FL_LEFT;
                    fldwidth = -fldwidth;
                }
                ch = At(format, fi++);
            }
            else
            {
                while (isdigit(ch))
                {
                    fldwidth = fldwidth * 10 + (ch - '0');
                    ch = At(format, fi++);
                }
            }
            if (ch == '.')
            {
                precision = 0;
                ch = At(format, fi++);
                if (ch == '*')
                {
                    precision = (int)Next(args).I;
                    if (precision < 0)
                        precision = -1;
                    ch = At(format, fi++);
                }
                else
                {
                    while (isdigit(ch))
                    {
                        precision = precision * 10 + (ch - '0');
                        ch = At(format, fi++);
                    }
                }
            }
            for (; ; ch = At(format, fi++))
            {
                if (ch == 'h')
                {
                    flags |= FL_SHORT;
                }
                else if (ch == 'l')
                {
                    if (At(format, fi) == 'l')
                    {
                        ++fi;
                        flags |= FL_LONGLONG;
                    }
                    else
                    {
                        flags |= FL_LONG;
                    }
                }
                else if (ch == 'I')
                {
                    if (At(format, fi) == '6' && At(format, fi + 1) == '4')
                    {
                        fi += 2;
                        flags |= FL_I64;
                    }
                    else if (At(format, fi) == '3' && At(format, fi + 1) == '2')
                    {
                        fi += 2;
                        flags &= ~FL_I64;
                    }
                    else if (At(format, fi) is (byte)'d' or (byte)'i' or (byte)'o' or (byte)'u' or (byte)'x' or (byte)'X')
                    {
                        // 'I' alone: the pointer-sized integer, 32 bits on x86
                    }
                    else
                    {
                        throw new HksTrapException(0, "printf: invalid 'I' size prefix (_invalid_parameter)");
                    }
                }
                else if (ch == 'w')
                {
                    flags |= FL_WIDECHAR;
                }
                else
                {
                    break;
                }
            }
            if (ch == 0)
                break;

            // ST_TYPE
            byte[] text;
            int textStart;
            int textlen;
            byte[] prefix = new byte[2];
            int prefixlen = 0;
            switch ((char)ch)
            {
                case 'C':
                case 'c':
                {
                    if ((flags & (FL_LONG | FL_WIDECHAR)) != 0 || ch == 'C')
                        throw new HksTrapException(0, "printf: wide character conversions are not used by HavokScript");
                    text = [(byte)(ushort)Next(args).I];
                    textStart = 0;
                    textlen = 1;
                    break;
                }
                case 'S':
                case 's':
                {
                    if ((flags & (FL_LONG | FL_WIDECHAR)) != 0 || ch == 'S')
                        throw new HksTrapException(0, "printf: wide string conversions are not used by HavokScript");
                    int i = precision == -1 ? int.MaxValue : precision;
                    var a = Next(args);
                    byte[]? s = StringArg(a, i);
                    if (s == null)
                        s = s_nullstring;
                    int n = 0;
                    while (i-- != 0 && n < s.Length && s[n] != 0)
                        ++n;
                    text = s;
                    textStart = 0;
                    textlen = n;
                    break;
                }
                case 'n':
                    throw new HksTrapException(0, secure ? "printf: %n is invalid in the secure printf" : "printf: %n is not used by HavokScript");
                case 'E':
                case 'G':
                case 'A':
                case 'e':
                case 'f':
                case 'g':
                case 'a':
                {
                    bool capexp = false;
                    char lc = (char)ch;
                    if (ch is (byte)'E' or (byte)'G' or (byte)'A')
                    {
                        capexp = true;
                        lc = (char)(ch + ('a' - 'A'));
                    }
                    flags |= FL_SIGNED;
                    int buffersize = BUFFERSIZE;
                    if (precision < 0)
                        precision = 6;
                    else if (precision == 0 && lc == 'g')
                        precision = 1;
                    else if (precision > BUFFERSIZE)
                        precision = BUFFERSIZE;
                    if (precision > BUFFERSIZE - CVTBUFSIZE)
                        buffersize = CVTBUFSIZE + precision;   // _malloc_crt never fails here
                    var a = Next(args);
                    if (a.What != HksPrintfArg.Kind.Double)
                        throw new HksTrapException(0, "printf: floating-point conversion of a non-double argument");
                    byte[] buf = new byte[buffersize];
                    _cfltcvt(a.D, buf, buffersize, lc, precision, capexp);
                    if ((flags & FL_ALTERNATE) != 0 && precision == 0)
                        _forcdecpt(buf, 0);
                    if (lc == 'g' && (flags & FL_ALTERNATE) == 0)
                        _cropzeros(buf, 0);
                    int start = 0;
                    if (buf[0] == '-')
                    {
                        flags |= FL_NEGATIVE;
                        start = 1;
                    }
                    text = buf;
                    textStart = start;
                    textlen = StrLen(buf, start);
                    break;
                }
                case 'd':
                case 'i':
                case 'u':
                case 'o':
                case 'p':
                case 'X':
                case 'x':
                {
                    int radix;
                    int hexadd = 0;
                    if (ch == 'd' || ch == 'i')
                    {
                        flags |= FL_SIGNED;
                        radix = 10;
                    }
                    else if (ch == 'u')
                    {
                        radix = 10;
                    }
                    else if (ch == 'o')
                    {
                        radix = 8;
                        if ((flags & FL_ALTERNATE) != 0)
                            flags |= FL_FORCEOCTAL;
                    }
                    else
                    {
                        if (ch == 'p')
                            precision = 8;              // 2 * sizeof(void *)
                        hexadd = ch == 'x' ? 'a' - '9' - 1 : 'A' - '9' - 1;
                        radix = 16;
                        if ((flags & FL_ALTERNATE) != 0)
                        {
                            prefix[0] = (byte)'0';
                            prefix[1] = (byte)('x' - 'a' + '9' + 1 + hexadd);
                            prefixlen = 2;
                        }
                    }
                    var a = Next(args);
                    if (a.What != HksPrintfArg.Kind.Int)
                        throw new HksTrapException(0, "printf: integer conversion of a non-integer argument");
                    long number;
                    if ((flags & (FL_I64 | FL_LONGLONG)) != 0)
                        number = a.I;
                    else if ((flags & FL_SHORT) != 0)
                        number = (flags & FL_SIGNED) != 0 ? (short)a.I : (ushort)a.I;
                    else
                        number = (flags & FL_SIGNED) != 0 ? (int)a.I : (uint)a.I;
                    ulong number64;
                    if ((flags & FL_SIGNED) != 0 && number < 0)
                    {
                        number64 = unchecked((ulong)-number);
                        flags |= FL_NEGATIVE;
                    }
                    else
                    {
                        number64 = unchecked((ulong)number);
                    }
                    if ((flags & (FL_I64 | FL_LONGLONG)) == 0)
                        number64 &= 0xffffffffu;
                    if (precision < 0)
                    {
                        precision = 1;
                    }
                    else
                    {
                        flags &= ~FL_LEADZERO;
                        if (precision > BUFFERSIZE)
                            precision = BUFFERSIZE;
                    }
                    if (number64 == 0)
                        prefixlen = 0;
                    // digits written backwards from buffer[BUFFERSIZE - 1] (text.sz-- in the CRT)
                    byte[] buf = new byte[BUFFERSIZE];
                    int p = BUFFERSIZE - 1;
                    while (precision-- > 0 || number64 != 0)
                    {
                        int digit = (int)(number64 % (ulong)radix) + '0';
                        number64 /= (ulong)radix;
                        if (digit > '9')
                            digit += hexadd;
                        buf[p--] = (byte)digit;
                    }
                    textlen = BUFFERSIZE - 1 - p;
                    int first = p + 1;
                    if ((flags & FL_FORCEOCTAL) != 0 && (textlen == 0 || buf[first] != '0'))
                    {
                        buf[--first] = (byte)'0';
                        ++textlen;
                    }
                    text = buf;
                    textStart = first;
                    break;
                }
                default:
                    throw new HksTrapException(0, $"printf: conversion '%{(char)ch}' is not used by HavokScript");
            }

            if ((flags & FL_SIGNED) != 0)
            {
                if ((flags & FL_NEGATIVE) != 0)
                {
                    prefix[0] = (byte)'-';
                    prefixlen = 1;
                }
                else if ((flags & FL_SIGN) != 0)
                {
                    prefix[0] = (byte)'+';
                    prefixlen = 1;
                }
                else if ((flags & FL_SIGNSP) != 0)
                {
                    prefix[0] = (byte)' ';
                    prefixlen = 1;
                }
            }
            int padding = fldwidth - textlen - prefixlen;
            if ((flags & (FL_LEFT | FL_LEADZERO)) == 0)
                for (int k = 0; k < padding; ++k) o.Add((byte)' ');
            for (int k = 0; k < prefixlen; ++k) o.Add(prefix[k]);
            if ((flags & FL_LEADZERO) != 0 && (flags & FL_LEFT) == 0)
                for (int k = 0; k < padding; ++k) o.Add((byte)'0');
            for (int k = 0; k < textlen; ++k) o.Add(text[textStart + k]);
            if ((flags & FL_LEFT) != 0)
                for (int k = 0; k < padding; ++k) o.Add((byte)' ');
        }
        return [.. o];
    }

    // A %s argument's bytes: managed bytes, or the C string at an address of the current VM (read no further than
    // `limit` characters or its NUL, as the CRT's scan). Null for the C NULL.
    static byte[]? StringArg(in HksPrintfArg a, int limit)
    {
        switch (a.What)
        {
            case HksPrintfArg.Kind.Bytes:
                return a.B;
            case HksPrintfArg.Kind.CString:
            {
                uint address = (uint)a.I;
                if (address == 0)
                    return null;
                var m = Hks.M;
                var bytes = new List<byte>();
                for (uint k = 0; k < (uint)limit; ++k)
                {
                    byte b = m.U8(address + k);
                    if (b == 0)
                        break;
                    bytes.Add(b);
                }
                return [.. bytes];
            }
            default:
                throw new HksTrapException(0, "printf: %s of a non-string argument");
        }
    }

    static int StrLen(byte[] b, int start)
    {
        int n = start;
        while (n < b.Length && b[n] != 0)
            ++n;
        return n - start;
    }

    // =============================================================================================================
    // String sinks
    // =============================================================================================================

    /// <summary>
    /// <c>_vsnprintf</c> / <c>_snprintf</c> (non-secure, _output_l): writes at most <c>buffer.Length</c> characters;
    /// returns the length and appends a NUL when it fits, returns the length without a NUL when it fills the buffer
    /// exactly, and returns -1 (buffer holding the first buffer.Length characters, unterminated) when it does not fit.
    /// </summary>
    public static int _vsnprintf(Span<byte> buffer, ReadOnlySpan<byte> format, ReadOnlySpan<HksPrintfArg> args)
    {
        byte[] full = _output(format, args, secure: false);
        if (full.Length > buffer.Length)
        {
            full.AsSpan(0, buffer.Length).CopyTo(buffer);
            return -1;
        }
        full.CopyTo(buffer);
        if (full.Length < buffer.Length)
            buffer[full.Length] = 0;
        return full.Length;
    }

    /// <summary>
    /// <c>_vsnprintf_s(buffer, sizeInBytes, _TRUNCATE, ...)</c> / <c>_snprintf_s</c> (vsnprnc.obj 00975247 over
    /// _output_s_l): the length when the output and its NUL fit; otherwise the first sizeInBytes - 1 characters, a NUL
    /// in the last byte, and -1.
    /// </summary>
    public static int _vsnprintf_s(Span<byte> buffer, ReadOnlySpan<byte> format, ReadOnlySpan<HksPrintfArg> args)
    {
        int size = buffer.Length;
        byte[] full = _output(format, args, secure: true);
        if (full.Length < size)
        {
            full.CopyTo(buffer);
            buffer[full.Length] = 0;
            return full.Length;
        }
        full.AsSpan(0, size).CopyTo(buffer);
        buffer[size - 1] = 0;
        return -1;
    }

    // =============================================================================================================
    // Floating-point conversion (cvt.obj, _fptostr.obj, _cfout_.obj, _x10fout_.obj)
    // =============================================================================================================

    /// <summary>_strflt: sign ('-' or ' '), decpt, flag ($I10_OUTPUT's result) and the mantissa digits.</summary>
    sealed class StrFlt
    {
        public int sign;
        public int decpt;
        public int flag;
        public byte[] mantissa = new byte[0x16];
    }

    // 00973e7b _cfltcvt_l: e/E -> _cftoe_l, f -> _cftof_l, a/A -> _cftoa_l, anything else -> _cftog_l. The format
    // character arrives lower-cased from _output_l (capexp carries the case).
    static int _cfltcvt(double value, byte[] buf, int size, char fmt, int precision, bool caps)
    {
        if (fmt == 'e' || fmt == 'E')
            return _cftoe(value, buf, size, precision, caps);
        if (fmt == 'f')
            return _cftof(value, buf, size, precision);
        if (fmt == 'a' || fmt == 'A')
            throw new HksTrapException(0x00973854, "printf %a (_cftoa_l) is not reachable from HavokScript");
        return _cftog(value, buf, size, precision, caps);
    }

    // 0097376d _cftoe_l
    static int _cftoe(double value, byte[] buf, int size, int ndec, bool caps)
    {
        var pflt = _fltout2(value);
        int minus = pflt.sign == '-' ? 1 : 0;
        int dp = ndec > 0 ? 1 : 0;
        int e = _fptostr(buf, dp + minus, size - minus - dp, ndec + 1, pflt);
        if (e != 0)
        {
            buf[0] = 0;
            return e;
        }
        return _cftoe2(buf, size, ndec, caps, pflt, false);
    }

    // 0097360c _cftoe2_l
    static int _cftoe2(byte[] buf, int size, int ndec, bool caps, StrFlt pflt, bool gFmt)
    {
        int n = ndec < 1 ? 0 : ndec;
        if (!((uint)(n + 9) < (uint)size))
            return 0x22;   // ERANGE (+ _invalid_parameter_noinfo)
        int minus = pflt.sign == '-' ? 1 : 0;
        if (gFmt)
            _shift(buf, minus, ndec > 0 ? 1 : 0);
        int p = 0;
        if (pflt.sign == '-')
            buf[p++] = (byte)'-';
        if (ndec > 0)
        {
            buf[p] = buf[p + 1];
            ++p;
            buf[p] = (byte)'.';
        }
        p += (gFmt ? 0 : 1) + ndec;
        "e+000"u8.CopyTo(buf.AsSpan(p));
        buf[p + 5] = 0;
        if (caps)
            buf[p] = (byte)'E';
        if (pflt.mantissa[0] != '0')
        {
            int exp = pflt.decpt - 1;
            if (exp < 0)
            {
                exp = -exp;
                buf[p + 1] = (byte)'-';
            }
            if (exp > 99)
            {
                buf[p + 2] += (byte)(exp / 100);
                exp %= 100;
            }
            if (exp > 9)
            {
                buf[p + 3] += (byte)(exp / 10);
                exp %= 10;
            }
            buf[p + 4] += (byte)exp;
        }
        // (__outputformat & _TWO_DIGIT_EXPONENT) is never set by t6mp: three exponent digits.
        return 0;
    }

    // 00973ccd _cftof_l
    static int _cftof(double value, byte[] buf, int size, int ndec)
    {
        var pflt = _fltout2(value);
        int minus = pflt.sign == '-' ? 1 : 0;
        int e = _fptostr(buf, minus, size - minus, pflt.decpt + ndec, pflt);
        if (e != 0)
        {
            buf[0] = 0;
            return e;
        }
        return _cftof2(buf, size, ndec, pflt, false);
    }

    // 00973bca _cftof2_l
    static int _cftof2(byte[] buf, int size, int ndec, StrFlt pflt, bool gFmt)
    {
        int decpt = pflt.decpt - 1;
        int b = 0;
        if (gFmt && decpt == ndec)
        {
            int q = (pflt.sign == '-' ? 1 : 0) + decpt;
            buf[q] = (byte)'0';
            buf[q + 1] = 0;
        }
        if (pflt.sign == '-')
            buf[b++] = (byte)'-';
        int p;
        if (pflt.decpt < 1)
        {
            _shift(buf, b, 1);
            buf[b] = (byte)'0';
            p = b + 1;
        }
        else
        {
            p = b + pflt.decpt;
        }
        if (ndec > 0)
        {
            _shift(buf, p, 1);
            buf[p] = (byte)'.';
            if (pflt.decpt < 0)
            {
                int n = -pflt.decpt;
                if (gFmt || n <= ndec)
                    ndec = n;
                _shift(buf, p + 1, ndec);
                buf.AsSpan(p + 1, ndec).Fill((byte)'0');
            }
        }
        return 0;
    }

    // 00973d8e _cftog_l (see the file header for the decpt evidence)
    static int _cftog(double value, byte[] buf, int size, int ndec, bool caps)
    {
        var pflt = _fltout2(value);
        int magnitude = pflt.decpt - 1;
        int minus = pflt.sign == '-' ? 1 : 0;
        int e = _fptostr(buf, minus, size - minus, ndec, pflt);
        if (e != 0)
        {
            buf[0] = 0;
            return e;
        }
        int gMagnitude = pflt.decpt - 1;
        if (gMagnitude < -4 || gMagnitude >= ndec)
            return _cftoe2(buf, size, ndec, caps, pflt, true);
        if (magnitude < gMagnitude)
        {
            // rounding carried into a new digit: drop the last one
            int q = minus;
            while (buf[q] != 0)
                ++q;
            buf[q - 1] = 0;
        }
        return _cftof2(buf, size, ndec, pflt, true);
    }

    // 009735c7 _shift: memmove(s + dist, s, strlen(s) + 1) when dist != 0.
    static void _shift(byte[] b, int s, int dist)
    {
        if (dist == 0)
            return;
        int len = StrLen(b, s);
        Array.Copy(b, s, b, s + dist, len + 1);
    }

    // 009734cd _cropzeros_l: remove the trailing zeros of the fraction (and a bare decimal point), keeping the
    // exponent part.
    static void _cropzeros(byte[] b, int buf)
    {
        while (b[buf] != 0 && b[buf] != '.')
            ++buf;
        if (b[buf++] != 0)
        {
            while (b[buf] != 0 && b[buf] != 'e' && b[buf] != 'E')
                ++buf;
            int stop = buf--;
            while (b[buf] == '0')
                --buf;
            if (b[buf] == '.')
                --buf;
            byte c;
            do
            {
                c = b[stop++];
                b[++buf] = c;
            } while (c != 0);
        }
    }

    // 00973459 _forcdecpt_l: insert a decimal point after the leading digits (before an exponent).
    static void _forcdecpt(byte[] b, int buf)
    {
        if (tolower(b[buf]) != 'e')
        {
            do
            {
                ++buf;
            } while (isdigit(b[buf]));
        }
        if (tolower(b[buf]) == 'x')
            buf += 2;
        byte holdchar = b[buf];
        b[buf++] = (byte)'.';
        byte nextchar;
        do
        {
            nextchar = b[buf];
            b[buf] = holdchar;
            holdchar = nextchar;
        } while (b[buf++] != 0);
    }

    // 00982e91 _fptostr(buf + offset, sizeInBytes, digits, pflt): a guard '0', `digits` mantissa digits (zero padded),
    // rounded half-up on the next mantissa digit (signed char compare with '4'), a carry into the guard bumps decpt,
    // otherwise the guard is dropped.
    static int _fptostr(byte[] b, int buf, int sizeInBytes, int digits, StrFlt pflt)
    {
        if (sizeInBytes == 0)
            return 0x16;
        b[buf] = 0;
        int n = digits < 1 ? 0 : digits;
        if (!((uint)(n + 1) < (uint)sizeInBytes))
            return 0x22;
        int m = 0;
        b[buf] = (byte)'0';
        int p = buf + 1;
        for (; digits > 0; --digits)
        {
            byte c = pflt.mantissa[m];
            if (c == 0)
                c = (byte)'0';
            else
                ++m;
            b[p++] = c;
        }
        b[p] = 0;
        if (digits >= 0 && (sbyte)pflt.mantissa[m] > '4')
        {
            while (b[--p] == '9')
                b[p] = (byte)'0';
            b[p]++;
        }
        if (b[buf] == '1')
        {
            pflt.decpt++;
        }
        else
        {
            int len = StrLen(b, buf + 1);
            Array.Copy(b, buf + 1, b, buf, len + 1);
        }
        return 0;
    }

    // 00982ff7 _fltout2: __dtold, $I10_OUTPUT(ld, 17, 0), strcpy_s of the digits into the 0x16-byte result.
    static StrFlt _fltout2(double value)
    {
        byte[] ld = __dtold(value);
        var fos = new FloatOutStruct();
        int flag = I10_OUTPUT(ld, 0x11, 0, fos);
        var r = new StrFlt { flag = flag, sign = fos.sign, decpt = fos.exp };
        Array.Copy(fos.man, r.mantissa, fos.ManLen + 1 <= 0x16 ? fos.ManLen + 1 : 0x16);
        return r;
    }

    // 00982f44 __dtold: the double as an 80-bit long double {mantissa (8 bytes, explicit integer bit), sign|exponent}.
    static byte[] __dtold(double d)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(d);
        uint lo = (uint)bits;
        uint hi = (uint)(bits >> 32);
        ushort sign = (ushort)(hi >> 16 & 0x8000);
        int exp = (int)(hi >> 20 & 0x7ff);
        uint hi20 = hi & 0xfffff;
        var ld = new byte[10];
        uint man = 0x80000000u;
        if (exp == 0)
        {
            if (hi20 == 0 && lo == 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(ld.AsSpan(8), sign);
                return ld;
            }
            exp += 0x3c01;
            man = 0;
        }
        else if (exp == 0x7ff)
        {
            exp = 0x7fff;
        }
        else
        {
            exp += 0x3c00;
        }
        man = lo >> 21 | hi20 << 11 | man;
        uint low = lo << 11;
        while ((man & 0x80000000u) == 0)
        {
            man = man << 1 | low >> 31;
            low <<= 1;
            exp--;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(ld, low);
        BinaryPrimitives.WriteUInt32LittleEndian(ld.AsSpan(4), man);
        BinaryPrimitives.WriteUInt16LittleEndian(ld.AsSpan(8), (ushort)(sign | (ushort)exp));
        return ld;
    }

    /// <summary>_FloatOutStruct {short exp; char sign; char ManLen; char man[0x16]}.</summary>
    sealed class FloatOutStruct
    {
        public short exp;
        public byte sign;
        public int ManLen;
        public readonly byte[] man = new byte[0x16];
    }

    // ---- the 12-byte long double (_LDBL12): bytes 0-1 extra precision, 2-9 mantissa, 10-11 sign|exponent ----------

    static ushort U16(byte[] x, int o) => BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(o));
    static void W16(byte[] x, int o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(x.AsSpan(o), v);
    static uint U32(byte[] x, int o) => BinaryPrimitives.ReadUInt32LittleEndian(x.AsSpan(o));
    static void W32(byte[] x, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(o), v);

    // __shl_12 / __shr_12 / __add_12 (96-bit, carries out of the top bit dropped)
    static void shl_12(byte[] x)
    {
        uint lo = U32(x, 0), med = U32(x, 4), hi = U32(x, 8);
        W32(x, 8, hi << 1 | med >> 31);
        W32(x, 4, med << 1 | lo >> 31);
        W32(x, 0, lo << 1);
    }

    static void shr_12(byte[] x)
    {
        uint lo = U32(x, 0), med = U32(x, 4), hi = U32(x, 8);
        W32(x, 0, lo >> 1 | med << 31);
        W32(x, 4, med >> 1 | hi << 31);
        W32(x, 8, hi >> 1);
    }

    static void add_12(byte[] x, byte[] y)
    {
        ulong lo = (ulong)U32(x, 0) + U32(y, 0);
        ulong med = (ulong)U32(x, 4) + U32(y, 4) + (lo >> 32);
        ulong hi = (ulong)U32(x, 8) + U32(y, 8) + (med >> 32);
        W32(x, 0, (uint)lo);
        W32(x, 4, (uint)med);
        W32(x, 8, (uint)hi);
    }

    static bool iszero_12(byte[] x) => (U32(x, 8) & 0x7fffffff) == 0 && U32(x, 4) == 0 && U32(x, 0) == 0;

    static void put_inf_12(byte[] x, ushort sign)
    {
        W32(x, 8, sign != 0 ? 0xffff8000u : 0x7fff8000u);
        W32(x, 4, 0);
        W32(x, 0, 0);
    }

    static void put_zero_12(byte[] x)
    {
        W32(x, 8, 0);
        W32(x, 4, 0);
        W32(x, 0, 0);
    }

    // __ld12mul (inlined in $I10_OUTPUT 009866b4): *px *= *py, the 5x5 16-bit-word partial products of the upper
    // half into a 96-bit accumulator (carry out of each 32-bit add into the next 16-bit word only), normalisation,
    // round-half-even on the 16 extra bits, overflow to infinity, underflow to zero.
    static void __ld12mul(byte[] px, byte[] py)
    {
        var tempman = new byte[12];
        ushort expx = U16(px, 10);
        ushort expy = U16(py, 10);
        ushort sign = (ushort)((expx ^ expy) & 0x8000);
        expx &= 0x7fff;
        expy &= 0x7fff;
        ushort expsum = (ushort)(expx + expy);
        if (expx >= 0x7fff || expy >= 0x7fff || expsum > 0x7fff + 0x3ffe)
        {
            put_inf_12(px, sign);
            return;
        }
        if (expsum <= 0x3ffe - 63)
        {
            put_zero_12(px);
            return;
        }
        if (expx == 0)
        {
            expsum++;
            if (iszero_12(px))
            {
                W16(px, 10, 0);
                return;
            }
        }
        if (expy == 0)
        {
            expsum++;
            if (iszero_12(py))
            {
                put_zero_12(px);
                return;
            }
        }
        int roffs = 0;
        for (int i = 0; i < 5; i++)
        {
            int poffs = i << 1;
            int qoffs = 8;
            for (int j = 5 - i; j > 0; j--)
            {
                uint prod = (uint)U16(px, poffs) * U16(py, qoffs);
                uint r = U32(tempman, roffs);
                uint sum = unchecked(r + prod);
                W32(tempman, roffs, sum);
                if (sum < r || sum < prod)
                    W16(tempman, roffs + 4, (ushort)(U16(tempman, roffs + 4) + 1));
                poffs += 2;
                qoffs -= 2;
            }
            roffs += 2;
        }
        expsum = unchecked((ushort)(expsum - 0x3ffe));
        while ((short)expsum > 0 && (U32(tempman, 8) & 0x80000000u) == 0)
        {
            shl_12(tempman);
            expsum--;
        }
        if ((short)expsum <= 0)
        {
            expsum--;
            int sticky = 0;
            while ((short)expsum < 0)
            {
                if ((U16(tempman, 0) & 1) != 0)
                    sticky++;
                shr_12(tempman);
                expsum++;
            }
            if (sticky != 0)
                W16(tempman, 0, (ushort)(U16(tempman, 0) | 1));
        }
        if (U16(tempman, 0) > 0x8000 || (U32(tempman, 0) & 0x1ffff) == 0x18000)
        {
            if (U32(tempman, 2) == 0xffffffffu)
            {
                W32(tempman, 2, 0);
                if (U32(tempman, 6) == 0xffffffffu)
                {
                    W32(tempman, 6, 0);
                    if (U16(tempman, 10) == 0xffff)
                    {
                        W16(tempman, 10, 0x8000);
                        expsum++;
                    }
                    else
                    {
                        W16(tempman, 10, (ushort)(U16(tempman, 10) + 1));
                    }
                }
                else
                {
                    W32(tempman, 6, U32(tempman, 6) + 1);
                }
            }
            else
            {
                W32(tempman, 2, U32(tempman, 2) + 1);
            }
        }
        if (expsum >= 0x7fff)
        {
            put_inf_12(px, sign);
            return;
        }
        W16(px, 0, U16(tempman, 2));
        W32(px, 2, U32(tempman, 4));
        W32(px, 6, U32(tempman, 8));
        W16(px, 10, (ushort)(expsum | sign));
    }

    // __pow10pos 00ba26d0 / __pow10neg 00ba2830 (CoDMPServer_s_PC.exe .rdata, the tenpow.obj tables): 10^1..10^7,
    // 10^8..10^56 step 8, 10^64..10^448 step 64, 10^512..10^3584 step 512, 10^4096 (and the reciprocals).
    static readonly byte[][] s_pow10pos = Table(
        "000000000000000000a00240", "000000000000000000c80540", "000000000000000000fa0840", "0000000000000000409c0c40",
        "000000000000000050c30f40", "000000000000000024f41240", "000000000000008096981640", "0000000000000020bcbe1940",
        "000000000004bfc91b8e3440", "000000a1edccce1bc2d34e40", "20f09eb5702ba8adc59d6940", "d05dfd25e51a8e4f19eb8340",
        "7196d795430e058d29af9e40", "f9bfa044ed81128f8182b940", "bf3cd5a6cfff491f78c2d340", "6fc6e08ce980c947ba93a841",
        "bc856b5527398df770e07c42", "bcdd8edef99dfbeb7eaa5143", "a1e676e3ccf2292f84812644", "281017aaf8ae10e3c5c4fa44",
        "eba7d4f3f7ebe14a7a95cf45", "65ccc7910ea6aea019e3a346", "0d65170c7581867576c9484d", "5842e4a793393b35b8b2ed53",
        "4da7e55d3dc55d3b8b9e925a", "ff5da6f0a120c054a58c3761", "d1fd8b5a8bd8255d89f9db67", "aa95f8f327bfa2c85ddd806e",
        "4cc99b97208a025260c42575");
    static readonly byte[][] s_pow10neg = Table(
        "cdcccdccccccccccccccfb3f", "713d0ad7a3703d0ad7a3f83f", "5a643bdf4f8d976e1283f53f", "c3d32c6519e25817b7d1f13f",
        "d00f2384471b47acc5a7ee3f", "40a6b6696caf05bd3786eb3f", "333dbc427ae5d594bfd6e73f", "c2fdfdce61841177ccabe43f",
        "2f4c5be14dc4be9495e6c93f", "92c4533b7544cd14be9aaf3f", "de67ba943945ad1eb1cf943f", "2423c6e2bcba3b31618b7a3f",
        "615559c17eb1537c12bb5f3f", "d7ee2f8d06be928515fb443f", "243fa5e939a527ea7fa82a3f", "7daca1e4bc647c46d0dd553e",
        "637b06cc23547783ff91813d", "91fa3a197a63254331c0ac3c", "2189d138824797b800fdd73b", "dc8858081bb1e8e386a6033b",
        "c684454207b6997537db2e3a", "33711cd223db32ee49905a39", "a687bec057daa582a6a2b532", "e268b211a7529f4459b7102c",
        "2549e42d36344f53aece6b25", "8f5904a4c0dec27dfbe8c61e", "9ee7885a57913cbf50832218", "4e4b6562fd838faf06947d11",
        "e42dde9fced2c804dda6d80a");

    static byte[][] Table(params string[] hex) => [.. hex.Select(Convert.FromHexString)];

    // The 0.1 constant $I10_OUTPUT builds on its stack (local_34.. = cccccccc cccccccc cccc, exponent 3ffb).
    static readonly byte[] s_ld12OneTenth = Convert.FromHexString("ccccccccccccccccccccfb3f");

    // __multtenpow12(pld12, pow, 0) as inlined in $I10_OUTPUT: octal digits of |pow| select table entries; an entry
    // whose extra 16 bits are >= 0x8000 is "unrounded" (its low mantissa dword decremented) before the multiply.
    static void __multtenpow12(byte[] pld12, int pow)
    {
        if (pow == 0)
            return;
        byte[][] table = s_pow10pos;
        if (pow < 0)
        {
            pow = -pow;
            table = s_pow10neg;
        }
        int block = -7;
        while (pow != 0)
        {
            block += 7;
            int last3 = pow & 7;
            pow >>= 3;
            if (last3 == 0)
                continue;
            byte[] py = table[block + last3 - 1];
            if (U16(py, 0) >= 0x8000)
            {
                var unround = (byte[])py.Clone();
                W32(unround, 2, U32(unround, 2) - 1);
                py = unround;
            }
            __ld12mul(pld12, py);
        }
    }

    // 009866b4 $I10_OUTPUT(ld, ndigits, output_flags, fos): the decimal digits of an 80-bit long double.
    static int I10_OUTPUT(byte[] ld, int ndigits, uint outputFlags, FloatOutStruct fos)
    {
        ushort expn = BinaryPrimitives.ReadUInt16LittleEndian(ld.AsSpan(8));
        uint manhi = BinaryPrimitives.ReadUInt32LittleEndian(ld.AsSpan(4));
        uint manlo = BinaryPrimitives.ReadUInt32LittleEndian(ld);
        ushort sign = (ushort)(expn & 0x8000);
        expn &= 0x7fff;
        fos.sign = (byte)(sign != 0 ? '-' : ' ');
        if (expn == 0 && manhi == 0 && manlo == 0)
        {
            fos.exp = 0;
            fos.sign = (byte)(sign == 0x8000 ? '-' : ' ');
            fos.ManLen = 1;
            fos.man[0] = (byte)'0';
            fos.man[1] = 0;
            return 1;
        }
        if (expn == 0x7fff)
        {
            fos.exp = 1;
            ReadOnlySpan<byte> special;
            if ((manhi == 0x80000000u && manlo == 0) || (manhi & 0x40000000u) != 0)
            {
                if (sign == 0 || manhi != 0xc0000000u)
                    special = manhi != 0x80000000u || manlo != 0 ? "1#QNAN"u8 : "1#INF"u8;
                else
                    special = manlo != 0 ? "1#QNAN"u8 : "1#IND"u8;
            }
            else
            {
                special = "1#SNAN"u8;
            }
            special.CopyTo(fos.man);
            fos.man[special.Length] = 0;
            fos.ManLen = special.Length;
            return 0;
        }
        // r = the low estimate of 1 + log10(x): (expn * 0x4d10 + ((expn >> 8) + (manhi >> 24) * 2) * 0x4d - 0x134312f4) >> 16
        short r = (short)(unchecked((int)(((uint)(expn >> 8) + (manhi >> 24) * 2) * 0x4d - 0x134312f4u + (uint)expn * 0x4d10)) >> 16);
        var ld12 = new byte[12];
        W16(ld12, 0, 0);
        Array.Copy(ld, 0, ld12, 2, 8);
        W16(ld12, 10, expn);
        __multtenpow12(ld12, -r);
        if (U16(ld12, 10) >= 0x3fff)
        {
            r++;
            __ld12mul(ld12, s_ld12OneTenth);
        }
        fos.exp = r;
        if ((outputFlags & 1) != 0)
        {
            ndigits += r;
            if (ndigits <= 0)
            {
                fos.exp = 0;
                fos.ManLen = 1;
                fos.man[0] = (byte)'0';
                fos.sign = (byte)(sign == 0x8000 ? '-' : ' ');
                fos.man[1] = 0;
                return 1;
            }
        }
        if (ndigits > 0x15)
            ndigits = 0x15;
        int ubExp = U16(ld12, 10) - 0x3ffe;
        W16(ld12, 10, 0);
        for (int i = 0; i < 8; i++)
            shl_12(ld12);
        if (ubExp < 0)
        {
            int shiftCount = -ubExp & 0xff;
            for (; shiftCount > 0; shiftCount--)
                shr_12(ld12);
        }
        int p = 0;
        var tmp12 = new byte[12];
        for (int digcount = ndigits + 1; digcount > 0; digcount--)
        {
            Array.Copy(ld12, tmp12, 12);
            shl_12(ld12);
            shl_12(ld12);
            add_12(ld12, tmp12);
            shl_12(ld12);
            fos.man[p++] = (byte)(ld12[11] + '0');
            ld12[11] = 0;
        }
        p--;                         // the rounding digit
        byte round = fos.man[p];
        p--;
        if (round >= '5')
        {
            for (; p >= 0 && fos.man[p] == '9'; p--)
                fos.man[p] = (byte)'0';
            if (p < 0)
            {
                p++;
                fos.exp++;
            }
            fos.man[p]++;
        }
        else
        {
            for (; p >= 0 && fos.man[p] == '0'; p--)
            {
            }
            if (p < 0)
            {
                fos.exp = 0;
                fos.ManLen = 1;
                fos.sign = (byte)(sign == 0x8000 ? '-' : ' ');
                fos.man[0] = (byte)'0';
                fos.man[1] = 0;
                return 1;
            }
        }
        fos.ManLen = p + 1;
        fos.man[fos.ManLen] = 0;
        return 1;
    }
}
