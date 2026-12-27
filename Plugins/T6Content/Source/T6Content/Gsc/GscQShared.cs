namespace T6.Content.Gsc;

// ============================================================================
// The q_shared string helpers the GSC code calls, transcribed from t6mp over NUL-terminated byte spans (a span ending
// early reads as NUL): I_strnicmp 006977b0 (and its I_stricmp wrapper 005b9a00), I_stristr 005f7b20, I_strncpyz
// 0049b6a0. Case folding is ASCII only ('A'..'Z'), as the retail code does it inline.
// ============================================================================

internal static class GscQShared
{
    static int At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : 0;

    // ===== t6mp 006977b0: I_strnicmp =====
    // Compare at most n characters, folding 'A'..'Z'; 0 when equal up to the first NUL, else -1 / 1 by the folded
    // characters (setge: 1 when the first is not below the second).
    public static int I_strnicmp(ReadOnlySpan<byte> s0, ReadOnlySpan<byte> s1, int n)
    {
        for (int i = 0; ; ++i)
        {
            int c1 = At(s0, i), c2 = At(s1, i);
            if (n-- == 0)
                return 0;
            if (c1 != c2)
            {
                if ((uint)(c1 - 'A') <= 0x19)
                    c1 += 0x20;
                if ((uint)(c2 - 'A') <= 0x19)
                    c2 += 0x20;
                if (c1 != c2)
                    return c1 >= c2 ? 1 : -1;
            }
            if (c1 == 0)
                return 0;
        }
    }

    // ===== t6mp 005b9a00: I_stricmp =====
    public static int I_stricmp(ReadOnlySpan<byte> s0, ReadOnlySpan<byte> s1) => I_strnicmp(s0, s1, 0x7fffffff);

    // ===== t6mp 005f7b20: I_stristr =====
    // The offset in s0 of the first case-insensitive occurrence of substr (CRT tolower of each signed char), or -1 (the
    // NULL retail returns). An empty s0 finds nothing.
    public static int I_stristr(ReadOnlySpan<byte> s0, ReadOnlySpan<byte> substr)
    {
        for (int start = 0; At(s0, start) != 0; ++start)
        {
            int i = 0;
            while (true)
            {
                if (At(substr, i) == 0)
                    return start;
                if (ToLower(At(s0, start + i)) != ToLower(At(substr, i)))
                    break;
                ++i;
            }
        }
        return -1;
    }

    // ===== t6mp 0049b6a0: I_strncpyz =====
    // Copy up to destsize characters of src, stopping after its NUL; dest[destsize - 1] = 0.
    public static void I_strncpyz(Span<byte> dest, ReadOnlySpan<byte> src, int destsize)
    {
        for (int i = 0; i < destsize; ++i)
        {
            byte c = (byte)At(src, i);
            dest[i] = c;
            if (c == 0)
                break;
        }
        dest[destsize - 1] = 0;
    }

    static int ToLower(int c) => (uint)(c - 'A') <= 0x19 ? c + 0x20 : c;
}

// ============================================================================
// The game's random stream (t6mp holdrand 00d51934: one process global, shared by the server game and every script
// instance). G_srand 00587b80 seeds it: G_InitGame (006a21a0) with its randomSeed argument, and 004a13e0 with 00536be0's
// value; until then it holds the image's initial 0x89abcdef. Each draw steps the MSVC LCG (* 0x343fd + 0x269ec3)
// and keeps the 15 bits above bit 16 (>> 17).
// ============================================================================

internal static class GscRandom
{
    static uint holdrand = 0x89abcdef;

    // ===== t6mp 00587b80: G_srand =====
    public static void G_srand(uint seed) => holdrand = seed;

    /// <summary>NOT RETAIL, diagnostics: the stream state (server match fingerprint).</summary>
    internal static uint State => holdrand;

    static uint Next()
    {
        holdrand = unchecked(holdrand * 0x343fd + 0x269ec3);
        return holdrand >> 17;
    }

    // ===== t6mp 004b2dd0: G_rand =====
    // One step of the stream: the 15 bits above bit 16 (SV_SpawnServer's checksum feed draws two).
    public static int G_rand() => (int)Next();

    // ===== t6mp 0067b260: G_irand =====
    // min + (int)((long)r * (max - min) >> 15) (imul edx, shrd 15: the low 32 bits of the shifted 64-bit product).
    public static int G_irand(int min, int max)
    {
        uint r = Next();
        long product = (long)(int)r * unchecked(max - min);
        return unchecked((int)(product >> 15) + min);
    }

    // ===== t6mp 00641670: G_flrand =====
    // x87 at 53-bit precision: ((max - min) * r) * (1 / 32768) + min, each step rounded to double; returned on the x87
    // stack (the callers store it as float).
    public static double G_flrand(float min, float max)
    {
        uint r = Next();
        double range = (double)max - min;
        return range * r * 3.0517578125e-05 + min;
    }
}
