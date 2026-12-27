using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace T6.Content.Hks;

// ============================================================================
// HavokScript strings: hash, interning, pushlstring/pushfstring, tolstring, number formatting, concat. C# transcription
// of hks_pc/hks_string.cpp (t6mp.exe addresses in every banner), plus the MSVC CRT printf / strtod semantics the VM's
// formatting calls go through (_vsnprintf, _snprintf "%0.8g", strtod, strtoul).
// ============================================================================

/// <summary>
/// One argument of the port's printf (the <c>...</c> of <c>hks_pushfstring</c> / <c>_vsnprintf</c>): an integer, a
/// double, or a C string given either as managed bytes or as an address in the current VM's memory (read when the
/// format runs; 0 prints "(null)" as the MSVC CRT does).
/// </summary>
internal readonly struct HksPrintfArg
{
    public enum Kind : byte { Int, Double, Bytes, CString }

    public readonly Kind What;
    public readonly long I;
    public readonly double D;
    public readonly byte[]? B;

    HksPrintfArg(Kind what, long i, double d, byte[]? b)
    {
        What = what;
        I = i;
        D = d;
        B = b;
    }

    public static implicit operator HksPrintfArg(int v) => new(Kind.Int, v, 0, null);
    public static implicit operator HksPrintfArg(uint v) => new(Kind.Int, v, 0, null);
    public static implicit operator HksPrintfArg(long v) => new(Kind.Int, v, 0, null);
    public static implicit operator HksPrintfArg(double v) => new(Kind.Double, 0, v, null);

    /// <summary>A managed byte string (Latin-1/UTF-8 bytes exactly as retail).</summary>
    public static HksPrintfArg Str(ReadOnlySpan<byte> s) => new(Kind.Bytes, 0, 0, s.ToArray());

    /// <summary>A C string at an address in the current VM's memory (0 = NULL).</summary>
    public static HksPrintfArg CStr(uint address) => new(Kind.CString, address, 0, null);
}

internal static partial class Hks
{
    // ---------------------------------------------------------------------------
    // The string hash inlined in lua_pushlstring 005e1450, lua_pushfstring 0057f010, lua_tolstring 006a15c0, 006b48f0,
    // 006f3260, 00519210 and tostring 0095b920. Bob Jenkins' lookup3 hashlittle with three HavokScript changes, read
    // from the disassembly of 005e1450 (mix block at 005e1470.., tail cases through the jump table at 005e1630, final
    // mix at 005e15c8):
    //   1. a = b = c = 0x6b6f7265 + len ("kore" + length),
    //   2. only the first 31 bytes are hashed (the length in the seed is the full length),
    //   3. the tail adds the partial word big-endian style (byte[k]<<24, byte[k+1]<<16, byte[k+2]<<8) while full words
    //      are read little-endian.
    // Verified against the hashes t6mp stores in its static string records (Hks.hks_staticStringRecords; the check is
    // T6ContentTests hkscore hash).
    // ---------------------------------------------------------------------------
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint rol32(uint x, int n) => BitOperations.RotateLeft(x, n);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint rd32(ReadOnlySpan<byte> p, int k) => (uint)(p[k] | (p[k + 1] << 8) | (p[k + 2] << 16) | (p[k + 3] << 24));

    public static uint hks_hashstring(ReadOnlySpan<byte> s)
    {
        uint n = (uint)s.Length;
        uint a, b, c;
        int k = 0;
        a = b = c = 0x6b6f7265u + n;
        if (n > 0x1e)
            n = 0x1f;
        while (n > 12)
        {
            a += rd32(s, k);
            b += rd32(s, k + 4);
            c += rd32(s, k + 8);
            // HKS_MIX
            a -= c; a ^= rol32(c, 4); c += b;
            b -= a; b ^= rol32(a, 6); a += c;
            c -= b; c ^= rol32(b, 8); b += a;
            a -= c; a ^= rol32(c, 16); c += b;
            b -= a; b ^= rol32(a, 19); a += c;
            c -= b; c ^= rol32(b, 4); b += a;
            k += 12;
            n -= 12;
        }
        switch (n)   // jump table 005e1630, cases 0..12
        {
            case 12: c += rd32(s, k + 8); b += rd32(s, k + 4); a += rd32(s, k); break;
            case 11: c += (uint)s[k + 10] << 8; goto case 10;
            case 10: c += (uint)s[k + 9] << 16; goto case 9;
            case 9: c += (uint)s[k + 8] << 24; b += rd32(s, k + 4); a += rd32(s, k); break;
            case 8: b += rd32(s, k + 4); a += rd32(s, k); break;
            case 7: b += (uint)s[k + 6] << 8; goto case 6;
            case 6: b += (uint)s[k + 5] << 16; goto case 5;
            case 5: b += (uint)s[k + 4] << 24; a += rd32(s, k); break;
            case 4: a += rd32(s, k); break;
            case 3: a += (uint)s[k + 2] << 8; goto case 2;
            case 2: a += (uint)s[k + 1] << 16; goto case 1;
            case 1: a += (uint)s[k] << 24; break;
            case 0: return c;   // 005e160b: no final mix for an exact multiple
        }
        // HKS_FINAL
        c ^= b; c -= rol32(b, 14);
        a ^= c; a -= rol32(c, 11);
        b ^= a; b -= rol32(a, 25);
        c ^= b; c -= rol32(b, 16);
        a ^= c; a -= rol32(c, 4);
        b ^= a; b -= rol32(a, 14);
        c ^= b; c -= rol32(b, 24);
        return c;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00628cf0: StringTable::resize (this = &g->strt). Doubles the open addressing array, re-inserts by linear
    // probing.
    // ---------------------------------------------------------------------------
    public static void hksS_resize(uint strt, uint L)
    {
        var m = M;
        uint g = L_G(L);
        uint old = m.U32(strt + HL.HksStringTable.hash);
        uint oldsize = m.U32(strt + HL.HksStringTable.mask) + 1;
        uint bytes = oldsize * 8;
        uint nh = hks_gAlloc(g, 0, 0, bytes);
        if (nh != 0)
        {
            uint total = m.U32(g + HL.global_State.totalbytes) + bytes;
            m.W32(g + HL.global_State.totalbytes, total);
            if (total > m.U32(g + HL.global_State.peakbytes))
                m.W32(g + HL.global_State.peakbytes, total);
        }
        m.W32(strt + HL.HksStringTable.hash, nh);
        m.Fill(nh, 0, (int)bytes);
        uint mask = oldsize * 2 - 1;
        m.W32(strt + HL.HksStringTable.mask, mask);
        for (uint i = 0; i < oldsize; ++i)
        {
            uint s = m.U32(old + i * 4);
            if (s != 0)
            {
                uint h = m.U32(s + HL.HksString.hash);
                while (m.U32(nh + (mask & h) * 4) != 0)
                    ++h;
                m.W32(nh + (mask & h) * 4, s);
            }
        }
        m.W32(g + HL.global_State.totalbytes, m.U32(g + HL.global_State.totalbytes) - oldsize * 4);
        hks_gAlloc(g, old, oldsize * 4, 0);
    }

    // ---------------------------------------------------------------------------
    // t6mp 004c7230: intern (this = &g->strt): probe from hash & mask; on a hit compare hash, length and bytes and (if
    // the GC is between atomic and sweep, states 2..4) re-mark; on a miss grow at 50% load, allocate len+0xf bytes
    // (00413f10) with header {lenflags = len, hash}, and place it in the first free slot. `prebuilt` is a string that
    // already has its header (the static records, 006f3260's concat buffer).
    // ---------------------------------------------------------------------------
    public static uint hksS_intern(uint L, uint prebuilt, ReadOnlySpan<byte> s, uint hash)
    {
        var m = M;
        uint g = L_G(L);
        uint strt = g + HL.global_State.strt;
        uint len = (uint)s.Length;
        uint h = hash;
        uint e = m.U32(m.U32(strt + HL.HksStringTable.hash) + (m.U32(strt + HL.HksStringTable.mask) & h) * 4);
        for (; ; )
        {
            if (e == 0)
            {
                if ((m.U32(strt + HL.HksStringTable.mask) + 1u) >> 1 < m.U32(strt + HL.HksStringTable.nuse) + 1u)
                    hksS_resize(strt, L);
                uint ns = prebuilt;
                if (ns == 0)
                {
                    ns = hksM_alloc(L, len + 0xf, 0x1c);
                    m.W32(ns + HL.HksString.lenflags, len);
                    m.W32(ns + HL.HksString.hash, hash);
                    m.Write(ns + HL.HksString.data, s);
                    m.W8(ns + HL.HksString.data + len, 0);
                    // 00413f10 sets the header word (no rootgc link for strings).
                    m.W32(ns + HL.HksString.gch, (((len + 0xf) << 8) | 0x1c) * 4 | m.U32(g + HL.global_State.currentwhite));
                }
                m.W32(strt + HL.HksStringTable.nuse, m.U32(strt + HL.HksStringTable.nuse) + 1);
                uint table = m.U32(strt + HL.HksStringTable.hash);
                uint mask = m.U32(strt + HL.HksStringTable.mask);
                uint slot = m.U32(ns + HL.HksString.hash);
                while (m.U32(table + (mask & slot) * 4) != 0)
                    ++slot;
                m.W32(table + (mask & slot) * 4, ns);
                return ns;
            }
            if (m.U32(e + HL.HksString.hash) == hash && (m.U32(e + HL.HksString.lenflags) & 0x3fffffffu) == len)
            {
                if (len == 0 || m.Bytes(e + HL.HksString.data, (int)len).SequenceEqual(s))
                {
                    int st = m.I32(g + HL.global_State.gc + HL.HksGarbageCollector.state);
                    if (st >= 2 && st <= 4 && (m.U32(e + HL.HksString.lenflags) & HKS_STR_FIXED) == 0)
                        m.W32(e, m.U32(e) | 1);
                    return e;
                }
            }
            ++h;
            e = m.U32(m.U32(strt + HL.HksStringTable.hash) + (h & m.U32(strt + HL.HksStringTable.mask)) * 4);
        }
    }

    /// <summary>HKS_STR_LEN(s).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint hks_strlen(uint s) => M.U32(s + HL.HksString.lenflags) & 0x3fffffffu;

    /// <summary>The bytes of the string object <paramref name="s"/> (a view into VM memory).</summary>
    public static ReadOnlySpan<byte> hks_strbytes(uint s) => M.Bytes(s + HL.HksString.data, (int)hks_strlen(s));

    public static uint hksS_newlstr(uint L, ReadOnlySpan<byte> s) => hksS_intern(L, 0, s, hks_hashstring(s));

    // t6mp 006f3260: hash an already-built string buffer (from concat) and intern it; returns the interned string (the
    // caller frees its buffer if different).
    public static uint hksS_newfromhash(uint L, uint buf, uint len)
    {
        var m = M;
        uint h = hks_hashstring(m.Bytes(buf + HL.HksString.data, (int)len));
        m.W32(buf + HL.HksString.hash, h);
        m.W32(buf + HL.HksString.lenflags, len);
        return hksS_intern(L, buf, m.Bytes(buf + HL.HksString.data, (int)len), h);
    }

    // t6mp 005e1450: lua_pushlstring.
    public static void hks_pushlstring(uint L, ReadOnlySpan<byte> s)
    {
        uint str = hksS_intern(L, 0, s, hks_hashstring(s));
        L_push(L, HksObject.Of(HKS_TSTRING, str));
    }

    // t6mp 006c0ed0: pushstring of a C string in VM memory (NULL pushes nil).
    public static void hks_pushstring(uint L, uint s)
    {
        if (s == 0)
        {
            L_push(L, HksObject.Nil);
            return;
        }
        hks_pushlstring(L, M.CString(s));
    }

    // t6mp 006c0ed0 with a C string the port holds as managed bytes (retail: a literal in .rdata).
    public static void hks_pushstring(uint L, ReadOnlySpan<byte> s) => hks_pushlstring(L, s);

    // ---------------------------------------------------------------------------
    // t6mp 0057f010: pushvfstring: _vsnprintf into a 0x200 stack buffer (a truncated result, -1, is treated as 0x1ff
    // characters; buf[0x1ff] is always cleared), then intern + push. Returns the string's data address.
    // ---------------------------------------------------------------------------
    public static uint hks_pushvfstring(uint L, ReadOnlySpan<byte> fmt, ReadOnlySpan<HksPrintfArg> args)
    {
        Span<byte> buf = stackalloc byte[0x200];
        int n = hks_vsnprintf(buf, fmt, args);
        if (n == -1)
            n = 0x1ff;
        buf[0x1ff] = 0;
        var text = buf[..n];
        uint s = hksS_intern(L, 0, text, hks_hashstring(text));
        L_push(L, HksObject.Of(HKS_TSTRING, s));
        return s + HL.HksString.data;
    }

    // t6mp 004b6c50: lua_pushfstring.
    public static uint hks_pushfstring(uint L, ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args) =>
        hks_pushvfstring(L, fmt, args);

    // ---------------------------------------------------------------------------
    // t6mp 006a15c0: lua_tolstring on an object: numbers are converted IN PLACE with "%0.8g" (t6mp 006e7480 =
    // _snprintf into 0x100 bytes) and interned. Returns the data address (0 for a non-string) and the length.
    // ---------------------------------------------------------------------------
    public static uint hks_tolstring(uint L, uint o, out uint len)
    {
        var m = M;
        uint tag = m.U32(o) & 0xf;
        if (tag != HKS_TNUMBER)
        {
            if (tag != HKS_TSTRING)
            {
                len = 0;
                return 0;
            }
            uint str = m.U32(o + 4);
            len = hks_strlen(str);
            return str + HL.HksString.data;
        }
        uint s = hks_numberToString(L, m.F32(o + 4));
        len = hks_strlen(s);
        m.W32(o + 4, s);
        m.W32(o, HKS_TSTRING);
        return s + HL.HksString.data;
    }

    // The "_snprintf(buf, 0x100, "%0.8g", (double)n); if (n < 0) n = 0x100; intern" sequence of 006a15c0 / 0095b920.
    static uint hks_numberToString(uint L, float number)
    {
        Span<byte> buf = stackalloc byte[0x100];
        int n = hks_vsnprintf(buf, "%0.8g"u8, [(double)number]);
        if (n < 0)
            n = 0x100;
        var text = buf[..n];
        return hksS_intern(L, 0, text, hks_hashstring(text));
    }

    // t6mp 0095b920: the concat operand conversion: a number is formatted in place and its string returned; a string
    // returns itself; anything else 0.
    public static uint hks_tostringobj(uint L, uint o)
    {
        var m = M;
        uint tag = m.U32(o) & 0xf;
        if (tag == HKS_TNUMBER)
        {
            uint s = hks_numberToString(L, m.F32(o + 4));
            m.W32(o + 4, s);
            m.W32(o, HKS_TSTRING);
            return s;
        }
        if (tag != HKS_TSTRING)
            return 0;
        return m.U32(o + 4);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00697ce0: luaO_str2d (desc): strtod, then a hex retry with strtoul when strtod stopped at an 'x', then
    // trailing whitespace must reach exactly s+len. `s` is the string's bytes (NUL-terminated in memory: the scan stops
    // at an embedded NUL as the CRT's would).
    // ---------------------------------------------------------------------------
    public static bool hks_str2number(ReadOnlySpan<byte> s, out float result)
    {
        double d = HksCrt.strtod(s, out int end);   // _strtod 00a7dd3b (the LIBCMT transcription)
        result = (float)d;                          // fstp dword
        if (end == 0)
            return false;
        if (At(s, end) == 'x' || At(s, end) == 'X')
        {
            // 00697d27: FILD (int)u; FADD 4294967296.0f (00c0d670) when negative; FSTP dword. The x87 sum is exact in
            // the 53-bit precision the CRT sets, so the float is rounded once, from the exact value.
            uint u = HksCrt.strtoul(s, out end, 16);
            double t = (int)u;
            if ((int)u < 0)
                t += 4294967296.0;
            result = (float)t;
        }
        while (HksCrt.isspace(At(s, end)))
            ++end;
        return s.Length == end;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;

    // ---------------------------------------------------------------------------
    // t6mp 0059c140: l_strcmp (desc): strcoll segment by segment across embedded NULs. strcoll in the "C" locale is
    // strcmp (unsigned bytes).
    // ---------------------------------------------------------------------------
    public static int hks_strcmp(uint a, uint b)
    {
        if (a == b)
            return 0;
        var m = M;
        uint l = a + HL.HksString.data, r = b + HL.HksString.data;
        uint ll = hks_strlen(a), lr = hks_strlen(b);
        uint pl = 0, pr = 0;
        int temp = crt_strcmp(m.CString(l), m.CString(r));
        if (temp != 0)
            return temp > 0 ? 1 : -1;
        while (pl < ll && pr < lr)
        {
            uint sl = (uint)m.CString(l).Length;
            uint sr = (uint)m.CString(r).Length;
            pl += sl + 1;
            pr += sr + 1;
            l = a + HL.HksString.data + pl;
            r = b + HL.HksString.data + pr;
            if (pl < ll && pr < lr)
                temp = crt_strcmp(m.CString(l), m.CString(r));
            if (temp != 0)
                return temp > 0 ? 1 : -1;
        }
        if (temp == 0)
        {
            if (pl == pr)
                return ll < lr ? -1 : 1;   // retail: (-(uint)(ll < lr) & 0xfffffffe) + 1
            if (pl <= pr)
                return -(pl < pr ? 1 : 0);
            return 1;
        }
        return temp > 0 ? 1 : -1;
    }

    static int crt_strcmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => a.SequenceCompareTo(b);

    // ---------------------------------------------------------------------------
    // t6mp 0095bba0: the string-only concat of up to `total` values below top: sums the lengths (converting numbers in
    // place), allocates the result (category 0x1c, len+0xf), copies, interns (freeing the buffer when an equal string
    // already existed), and leaves the result in the first slot. Returns the number of operands merged minus one.
    // ---------------------------------------------------------------------------
    static int hks_concat_strings(uint L, int total)
    {
        var m = M;
        int n = 1;
        uint len = 0;
        if (total > 0)
        {
            for (; ; )
            {
                uint s = hks_tostringobj(L, L_top(L) - (uint)n * 8);
                if (s == 0)
                    break;
                ++n;
                len += hks_strlen(s);
                if (n > total)
                    break;
            }
        }
        uint first = L_top(L) - (uint)(n - 1) * 8;
        uint buf = hksM_alloc(L, len + 0xf, 0x1c);
        m.W32(buf + HL.HksString.gch, (((len + 0xf) << 8) | 0x1c) * 4 | m.U32(L_G(L) + HL.global_State.currentwhite));
        uint p = buf + HL.HksString.data;
        for (uint o = first; o < L_top(L); o += 8)
        {
            uint str = m.U32(o + 4);
            uint l = hks_strlen(str);
            m.Copy(p, str + HL.HksString.data, (int)l);
            p += l;
        }
        m.W8(p, 0);
        uint res = hksS_newfromhash(L, buf, len);
        if (buf != res)
            hksM_free(L, buf, hks_strlen(buf) + 0xf, 0x1c);
        L_settop(L, first + 8);
        setobj(first, HksObject.Of(HKS_TSTRING, res));
        return n - 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0054ae40: luaV_concat (desc). 0 operands pushes ""; 1 leaves it; else repeatedly merges string/number runs
    // (0095bba0) or calls __concat through callBinaryHandler (event 9) on the top pair.
    // ---------------------------------------------------------------------------
    public static void hks_concat(uint L, int total)
    {
        var m = M;
        if (total < 0)
            return;
        if (total == 0)
        {
            uint e = hksS_intern(L, 0, ReadOnlySpan<byte>.Empty, 0x6b6f7265u);
            L_push(L, HksObject.Of(HKS_TSTRING, e));
            return;
        }
        if (total == 1)
            return;
        do
        {
            int n;
            if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + 3 * 8)
                hksD_growstack(L, 3);
            uint top = L_top(L);
            uint ta = m.U32(top - 16) & 0xf;
            uint tb = m.U32(top - 8) & 0xf;
            if ((ta == HKS_TSTRING || ta == HKS_TNUMBER) && (tb == HKS_TSTRING || tb == HKS_TNUMBER))
            {
                n = 1 - hks_concat_strings(L, total);
            }
            else
            {
                callBinaryHandler(L, top - 16, top - 8, HKS_TM_CONCAT, ".."u8, 0);
                top = L_top(L);
                // rotate the result down over the two operands
                var r = getobj(top - 8);
                setobj(top - 8, getobj(top - 16));
                setobj(top - 16, getobj(top - 24));
                setobj(top - 24, r);
                L_settop(L, top - 16);
                n = -1;
            }
            total += n;
        } while (total > 1);
    }

    // =============================================================================================================
    // The MSVC CRT printf the VM formats through (_vsnprintf 0057f010's callee, _snprintf 006e7480): the statically
    // linked VS2010 LIBCMT, transcribed in HksLibCrt.cs (HksCrt._output: _output_l with the _cfltcvt / $I10_OUTPUT /
    // _fptostr chain). These two names are the VM's entry points to it.
    // =============================================================================================================

    /// <summary>MSVC <c>_vsnprintf(buffer, buffer.Length, fmt, args)</c>: the character count, or -1 when the output
    /// does not fit (the buffer then holds the first buffer.Length characters, unterminated).</summary>
    public static int hks_vsnprintf(Span<byte> buffer, ReadOnlySpan<byte> fmt, ReadOnlySpan<HksPrintfArg> args) =>
        HksCrt._vsnprintf(buffer, fmt, args);

    /// <summary>The complete output of MSVC printf(fmt, args) (_output_l).</summary>
    public static byte[] hks_sprintf(ReadOnlySpan<byte> fmt, ReadOnlySpan<HksPrintfArg> args) =>
        HksCrt._output(fmt, args, secure: false);
}
