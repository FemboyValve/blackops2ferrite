using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The q_parse tokenizer and the CRT string helpers the bgame unlockables / attachment-table loaders run, transcribed
// from the decrypted t6mp image (an address banner above every function). Names follow the engine's recovered
// q_parse.obj (Engine/Modules/q_parse.obj_7889cb43, a different build: its addresses are not t6mp's); t6mp wins where
// the bodies differ.
//
// Threads: every entry point picks its ParseThreadInfo by thread (Sys_IsMainThread 006c0f10 -> g_parse[0] 02b00640,
// then the render / database / server-worker threads -> 02b04ccc / 02b09358 / 02b0d9e4, else NULL). The port runs the
// client on one thread: g_parse[0] only.
//
// C pointers into text are (buffer, offset) pairs (BgCharPtr): the parser advances them and stores them back, as
// retail's char ** arguments do.
// ============================================================================

/// <summary>A char * into an engine byte buffer (Buf null = NULL). Reads past the buffer's end read NUL.</summary>
internal readonly record struct BgCharPtr(byte[]? Buf, int Pos)
{
    public static readonly BgCharPtr Null = default;

    public bool IsNull => Buf is null;

    public byte this[int i] => Buf is { } b && Pos + i < b.Length ? b[Pos + i] : (byte)0;

    public BgCharPtr Add(int n) => new(Buf, Pos + n);

    /// <summary>A pointer to the start of a NUL-terminated copy of <paramref name="bytes"/>.</summary>
    public static BgCharPtr Of(byte[] bytes)
    {
        var b = new byte[bytes.Length + 1];
        bytes.CopyTo(b, 0);
        return new BgCharPtr(b, 0);
    }
}

/// <summary>parseInfo_t (ghidra_types.h, 0x428 bytes; the offsets are the ones the t6mp bodies use).</summary>
internal sealed class BgParseInfo
{
    public readonly byte[] token = new byte[1024];   // +0x000
    public int tokenType;                             // +0x400 (1 number, 2 string, 3 name, 4 0xff-quoted, 5 punctuation)
    public int lines;                                 // +0x404
    public bool ungetToken;                           // +0x408
    public bool spaceDelimited;                       // +0x409
    public bool keepStringQuotes;                     // +0x40a
    public bool csv;                                  // +0x40b
    public bool negativeNumbers;                      // +0x40c
    public bool numbers;                              // +0x40d
    public byte[]? extraWordCharacters;               // +0x410
    public byte[]? errorPrefix;                       // +0x414
    public byte[]? warningPrefix;                     // +0x418
    public int backup_lines;                          // +0x41c
    public BgCharPtr backup_text;                     // +0x420
    public byte[]? parseFile;                         // +0x424

    /// <summary>The token as the C string retail returns (the bytes before its NUL).</summary>
    public ReadOnlySpan<byte> Token
    {
        get
        {
            int n = Array.IndexOf(token, (byte)0);
            return token.AsSpan(0, n < 0 ? token.Length : n);
        }
    }
}

/// <summary>ParseThreadInfo (g_parse[0], t6mp 02b00640): 16 parseInfo_t, parseInfoNum +0x4280, tokenPos +0x4284,
/// prevTokenPos +0x4288.</summary>
internal sealed class BgParseThreadInfo
{
    public readonly BgParseInfo[] parseInfo = [.. Enumerable.Range(0, 16).Select(_ => new BgParseInfo())];
    public int parseInfoNum;
    public BgCharPtr tokenPos;
    public BgCharPtr prevTokenPos;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>g_parse[0] (t6mp 02b00640): the main thread's parse sessions.</summary>
    public readonly BgParseThreadInfo g_parse = new();

    /// <summary>The CRT strtok context (_tiddata._token, ptd + 0x18) of the client thread.</summary>
    public BgCharPtr strtokToken;
}

internal static partial class BgParse
{
    static LuiCodEngine E => LuiCodEngine.Current;

    /// <summary>""  (t6mp .rdata 00c18f98).</summary>
    static readonly byte[] s_empty = [];

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005b7060: Com_BeginParseSession(filename): a session already 0xf deep is Com_Error(ERR_FATAL, "\x15
    // Com_BeginParseSession: session overflow trying to parse %s\n") (004ecfd0). parseInfoNum + 1; the new session:
    // lines 1, parseFile = filename, backup_lines / backup_text 0, ungetToken 0, spaceDelimited 1, keepStringQuotes
    // 0, csv 0 (the dword 0x100 at +0x408), negativeNumbers 0, numbers 1 (the word 0x100 at +0x40c),
    // extraWordCharacters / errorPrefix / warningPrefix "" (00c18f98).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_BeginParseSession(byte[] filename)
    {
        var pti = E.g_parse;
        if (pti.parseInfoNum == 0xf)
            T6.Content.Lui.Lui.Com_Error(0, "\x15" + "Com_BeginParseSession: session overflow trying to parse " +
                                            System.Text.Encoding.Latin1.GetString(filename) + "\n");
        ++pti.parseInfoNum;
        var p = pti.parseInfo[pti.parseInfoNum];
        p.parseFile = filename;
        p.lines = 1;
        p.backup_lines = 0;
        p.backup_text = BgCharPtr.Null;
        p.ungetToken = false;
        p.spaceDelimited = true;
        p.keepStringQuotes = false;
        p.csv = false;
        p.negativeNumbers = false;
        p.numbers = true;
        p.extraWordCharacters = s_empty;
        p.errorPrefix = s_empty;
        p.warningPrefix = s_empty;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00582650: Com_InitParse (WinMain's second call, 0055d6c0): parseInfo[0] of each thread's ParseThreadInfo
    // (g_parse 02b00640 / 02b04ccc / 02b09358 / 02b0d9e4): lines 1, ungetToken / spaceDelimited / keepStringQuotes /
    // csv = 0 / 1 / 0 / 0 (the dword 0x100 at +0x408), negativeNumbers 0 and numbers 1 (the word 0x100 at +0x40c),
    // extraWordCharacters / errorPrefix / warningPrefix "" (00c18f98), backup_lines 0, backup_text NULL. The port's
    // client runs on one thread: g_parse[0].
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_InitParse()
    {
        var p = E.g_parse.parseInfo[0];
        p.lines = 1;
        p.ungetToken = false;
        p.spaceDelimited = true;
        p.keepStringQuotes = false;
        p.csv = false;
        p.negativeNumbers = false;
        p.numbers = true;
        p.extraWordCharacters = s_empty;
        p.errorPrefix = s_empty;
        p.warningPrefix = s_empty;
        p.backup_lines = 0;
        p.backup_text = BgCharPtr.Null;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006797a0: Com_Parse(data_p): the thread's current session; with ungetToken set it is cleared and the parse
    // rewinds (*data_p = backup_text, lines = backup_lines), whether or not the session is spaceDelimited; then
    // Com_ParseExt(data_p, allowLineBreaks 1) (008caba0).
    // ---------------------------------------------------------------------------------------------------------------
    public static BgParseInfo Com_Parse(ref BgCharPtr data_p)
    {
        var pti = E.g_parse;
        var parse = pti.parseInfo[pti.parseInfoNum];
        if (parse.ungetToken)
        {
            parse.ungetToken = false;
            data_p = parse.backup_text;
            parse.lines = parse.backup_lines;
        }
        return Com_ParseExt(ref data_p, true);
    }

    // t6mp 005952f0: Com_SetSpaceDelimited(spaceDelimited): the current session's spaceDelimited (+0x409) = arg != 0.
    public static void Com_SetSpaceDelimited(bool spaceDelimited)
    {
        var pti = E.g_parse;
        pti.parseInfo[pti.parseInfoNum].spaceDelimited = spaceDelimited;
    }

    // t6mp 00436bb0: Com_EndParseSession: parseInfoNum 0 is Com_Error(ERR_FATAL, "\x15Com_EndParseSession: session
    // underflow") (004ecfd0); parseInfoNum - 1.
    public static void Com_EndParseSession()
    {
        var pti = E.g_parse;
        if (pti.parseInfoNum == 0)
            T6.Content.Lui.Lui.Com_Error(0, "\x15" + "Com_EndParseSession: session underflow");
        --pti.parseInfoNum;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00530eb0: Com_ParseOnLine(data_p): with ungetToken set it is cleared, and a session that is not
    // spaceDelimited returns its current token as it is; a spaceDelimited one rewinds (*data_p = backup_text, lines =
    // backup_lines). Then Com_ParseExt(data_p, allowLineBreaks 0) (008caba0).
    // ---------------------------------------------------------------------------------------------------------------
    public static BgParseInfo Com_ParseOnLine(ref BgCharPtr data_p)
    {
        var pti = E.g_parse;
        var parse = pti.parseInfo[pti.parseInfoNum];
        if (parse.ungetToken)
        {
            parse.ungetToken = false;
            if (!parse.spaceDelimited)
                return parse;
            data_p = parse.backup_text;
            parse.lines = parse.backup_lines;
        }
        return Com_ParseExt(ref data_p, false);
    }

    /// <summary>s_punctuation (t6mp 00d64410, NULL-terminated): the multi-character punctuation Com_ParseExt matches
    /// first.</summary>
    static readonly byte[][] s_punctuation =
    [
        "+="u8.ToArray(), "-="u8.ToArray(), "*="u8.ToArray(), "/="u8.ToArray(), "&="u8.ToArray(), "|="u8.ToArray(),
        "++"u8.ToArray(), "--"u8.ToArray(), "&&"u8.ToArray(), "||"u8.ToArray(), "<="u8.ToArray(), ">="u8.ToArray(),
        "=="u8.ToArray(), "!="u8.ToArray(), "<<"u8.ToArray(), ">>"u8.ToArray(),
    ];

    static bool IsDigit(byte c) => c >= '0' && c <= '9';

    // MSVC strchr(extraWordCharacters, (int)(signed char)c) != NULL for a non-NUL c (the callers test c first).
    static bool IsExtraWordCharacter(BgParseInfo parse, byte c)
    {
        var extra = parse.extraWordCharacters;
        return extra != null && Array.IndexOf(extra, c) >= 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008caba0: Com_ParseExt(data_p, allowLineBreaks). token = "", tokenType 0. *data_p NULL: stays NULL, the
    // empty token. backup_lines = lines, backup_text = *data_p; a csv session then
    // returns 008caa80 (Com_ParseCSV). Skip white space: every char <= 0x20 as a SIGNED char (movsx: bytes >= 0x80 are white
    // space too), counting '\n'; a NUL on the way sets *data_p = NULL and returns the empty token; newlines without
    // allowLineBreaks return the empty token with *data_p unchanged; else lines += newlines. "//" skips to the '\n'
    // (or NUL), "/*" to the "*/" (counting '\n'; at a NUL the scan restarts), both then skip white space again. At the
    // token: prevTokenPos = tokenPos, tokenPos = data. A '"' string (keepStringQuotes keeps the quotes; \" and \\ are
    // escapes; the '\n' test looks at the byte AFTER the one read; at most 0x3ff bytes kept; ends at '"' or NUL with
    // data past it) is type 2. A 0xff-delimited run is type 4. spaceDelimited: the run of signed chars > 0x20 (type
    // unchanged, 0). numbers: a digit, "-digit" (negativeNumbers) or ".digit" starts a number (digits and '.', then
    // an e/E exponent with an optional sign: the byte after it is kept unconditionally, then digits) of type 1. A
    // letter, '_', '/', '\' or an extraWordCharacters byte starts a name (letters, '_', digits, extraWordCharacters)
    // of type 3. Anything else is type 5: the first s_punctuation entry that matches, else the single character.
    // A 0x400-long token is emptied (the 0x3ff cap makes that unreachable).
    // ---------------------------------------------------------------------------------------------------------------
    public static BgParseInfo Com_ParseExt(ref BgCharPtr data_p, bool allowLineBreaks)
    {
        var pti = E.g_parse;
        var parse = pti.parseInfo[pti.parseInfoNum];
        var data = data_p;
        var token = parse.token;
        token[0] = 0;
        parse.tokenType = 0;
        int len = 0;
        if (data.IsNull)
        {
            data_p = BgCharPtr.Null;
            return parse;
        }
        parse.backup_lines = parse.lines;
        parse.backup_text = data_p;
        if (parse.csv)
            return Com_ParseCSV(ref data_p, allowLineBreaks);   // 008cac37, after the backup (BgParse.Csv.cs)

        byte c;
        while (true)
        {
            int newlines = 0;
            while ((sbyte)data[0] <= 0x20)
            {
                if (data[0] == 0)
                {
                    data_p = BgCharPtr.Null;
                    return parse;
                }
                if (data[0] == '\n')
                    ++newlines;
                data = data.Add(1);
            }
            if (newlines > 0 && !allowLineBreaks)
                return parse;
            parse.lines += newlines;
            c = data[0];
            if (c == '/' && data[1] == '/')
            {
                while (c != 0 && c != '\n')
                {
                    c = data[1];
                    data = data.Add(1);
                }
                continue;
            }
            if (c == '/' && data[1] == '*')
            {
                while (true)
                {
                    byte b = data[0];
                    if (b == '*' && data[1] == '/')
                        break;
                    if (b == '\n')
                        parse.lines += 1;
                    data = data.Add(1);
                    if (data[0] == 0)
                        break;
                }
                if (data[0] == 0)
                    continue;
                data = data.Add(2);
                continue;
            }
            break;
        }

        pti.prevTokenPos = pti.tokenPos;
        pti.tokenPos = data;

        if (c == '"')
        {
            if (parse.keepStringQuotes)
            {
                token[0] = c;
                len = 1;
            }
            data = data.Add(1);
            while (true)
            {
                byte b = data[0];
                data = data.Add(1);
                if (b == '\\' && (data[0] == '"' || data[0] == '\\'))
                {
                    b = data[0];
                    data = data.Add(1);
                }
                else if (b == '"' || b == 0)
                {
                    break;
                }
                else if (data[0] == '\n')
                {
                    parse.lines += 1;
                }
                if (len < 0x3ff)
                    token[len++] = b;
            }
            if (parse.keepStringQuotes)
                token[len++] = (byte)'"';
            token[len] = 0;
            data_p = data;
            parse.tokenType = 2;
            return parse;
        }

        if (c == 0xff)
        {
            byte b = data[1];
            data = data.Add(2);
            while (b != c && b != 0)
            {
                if (len < 0x3ff)
                    token[len++] = b;
                b = data[0];
                data = data.Add(1);
                if (b == 0xff)
                    break;
            }
            token[len] = 0;
            data_p = data;
            parse.tokenType = 4;
            return parse;
        }

        if (parse.spaceDelimited)
        {
            do
            {
                if (len < 0x3ff)
                    token[len++] = c;
                data = data.Add(1);
                c = data[0];
            } while ((sbyte)c > 0x20);
            if (len == 0x400)
                len = 0;
            token[len] = 0;
            data_p = data;
            return parse;
        }

        bool number = false, word = false;
        if (parse.numbers)
        {
            if (IsDigit(c))
                number = true;
            else if (parse.negativeNumbers && c == '-')
                number = IsDigit(data[1]);
            else if (c == '.')
                number = IsDigit(data[1]);
            else
                word = IsWordStart(c);
            if (!number && !word && c != 0 && IsExtraWordCharacter(parse, c))
                word = true;
        }
        else
        {
            word = IsWordStart(c) || (c != 0 && IsExtraWordCharacter(parse, c));
        }

        if (number)
        {
            do
            {
                if (len < 0x3ff)
                    token[len++] = c;
                data = data.Add(1);
                c = data[0];
            } while (IsDigit(c) || c == '.');
            if (c == 'e' || c == 'E')
            {
                if (len < 0x3ff)
                    token[len++] = c;
                data = data.Add(1);
                byte b = data[0];
                if (b == '-' || b == '+')
                {
                    if (len < 0x3ff)
                        token[len++] = b;
                    data = data.Add(1);
                    b = data[0];
                }
                do
                {
                    if (len < 0x3ff)
                        token[len++] = b;
                    data = data.Add(1);
                    b = data[0];
                } while (IsDigit(b));
            }
            if (len == 0x400)
                len = 0;
            token[len] = 0;
            parse.tokenType = 1;
            data_p = data;
            return parse;
        }

        if (word)
        {
            do
            {
                if (len < 0x3ff)
                    token[len++] = c;
                data = data.Add(1);
                c = data[0];
            } while ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || IsDigit(c) ||
                     (c != 0 && IsExtraWordCharacter(parse, c)));
            if (len == 0x400)
                len = 0;
            token[len] = 0;
            parse.tokenType = 3;
            data_p = data;
            return parse;
        }

        parse.tokenType = 5;
        foreach (byte[] punc in s_punctuation)
        {
            int l = punc.Length;
            int k = 0;
            while (k < l && data[k] == punc[k])
                ++k;
            if (k == l)
            {
                punc.CopyTo(token, 0);
                token[l] = 0;
                data_p = data.Add(l);
                return parse;
            }
        }
        token[0] = data[0];
        token[1] = 0;
        data_p = data.Add(1);
        return parse;
    }

    // The word-start test of 008caeef: 'a'..'z', 'A'..'Z', '_', '/', '\'.
    static bool IsWordStart(byte c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c == '/' || c == '\\';

    // =============================================================================================================
    // CRT / q_shared string helpers
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00a77e2f: strtok(string, control) (LIBCMT): the control characters as a 256-bit map (NUL included, so a
    // NUL always ends a token); string NULL continues from the thread's _token (ptd + 0x18). Leading control
    // characters are skipped; the token runs to the next control character, which becomes NUL (the context moves past
    // it) or to the end. An empty token returns NULL.
    // ---------------------------------------------------------------------------------------------------------------
    public static BgCharPtr strtok(BgCharPtr @string, ReadOnlySpan<byte> control)
    {
        Span<byte> map = stackalloc byte[32];
        int ci = 0;
        byte cc;
        do
        {
            cc = ci < control.Length ? control[ci] : (byte)0;
            map[cc >> 3] |= (byte)(1 << (cc & 7));
            ++ci;
        } while (cc != 0);

        var str = @string.IsNull ? E.strtokToken : @string;
        if (str.IsNull)
            throw new HksTrapException(0x00a77e91, "strtok: continued with no saved context (NULL dereference in retail)");
        while ((map[str[0] >> 3] & (1 << (str[0] & 7))) != 0)
        {
            if (str[0] == 0)
                break;
            str = str.Add(1);
        }
        var start = str;
        while (str[0] != 0)
        {
            if ((map[str[0] >> 3] & (1 << (str[0] & 7))) != 0)
            {
                str.Buf![str.Pos] = 0;
                str = str.Add(1);
                break;
            }
            str = str.Add(1);
        }
        E.strtokToken = str;
        return start.Pos == str.Pos ? BgCharPtr.Null : start;
    }

    /// <summary>The C string at <paramref name="p"/> (the bytes before its NUL; the buffer's end is a NUL).</summary>
    public static ReadOnlySpan<byte> CStr(BgCharPtr p)
    {
        var b = p.Buf!;
        int e = p.Pos;
        while (e < b.Length && b[e] != 0)
            ++e;
        return b.AsSpan(p.Pos, e - p.Pos);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0049b6a0: I_strncpyz(dest, src, destsize): src NULL -> dest[0] = 0; else up to destsize bytes copied (a NUL
    // ends the copy) and dest[destsize - 1] = 0. A destsize of 0 writes dest[-1] in retail: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public static void I_strncpyz(byte[] dest, ReadOnlySpan<byte> src, bool srcIsNull, int destsize)
    {
        if (srcIsNull)
        {
            dest[0] = 0;
            return;
        }
        if (destsize <= 0)
            throw new HksTrapException(0x0049b6d6, $"I_strncpyz with destsize {destsize} (writes dest[destsize - 1])");
        for (int i = 0; i < destsize; ++i)
        {
            byte c = i < src.Length ? src[i] : (byte)0;
            dest[i] = c;
            if (c == 0)
                break;
        }
        dest[destsize - 1] = 0;
    }

    // t6mp 005b9a00: I_stricmp (I_strnicmp with 0x7fffffff): ASCII case-insensitive; 0 when equal.
    public static int I_stricmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int ca = i < a.Length ? a[i] : 0, cb = i < b.Length ? b[i] : 0;
            if (ca != cb)
            {
                if (ca >= 'A' && ca <= 'Z')
                    ca += 0x20;
                if (cb >= 'A' && cb <= 'Z')
                    cb += 0x20;
                if (ca != cb)
                    return ca < cb ? -1 : 1;
            }
            if (ca == 0)
                return 0;
        }
    }

    // t6mp 00555a80: strcmp over signed chars (0 when equal).
    public static int I_strcmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int ca = i < a.Length ? (sbyte)a[i] : 0, cb = i < b.Length ? (sbyte)b[i] : 0;
            if (ca != cb)
                return ca < cb ? -1 : 1;
            if (ca == 0)
                return 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005af580: I_stricmpwild(wild, s): '*' matches any run (a trailing '*' matches the rest; otherwise each
    // position of s is tried recursively), '?' any one character, other characters compare through tolower (00a73d5d
    // on the sign-extended char). Returns 0 on a match, else -1 / 1 by the tolower difference (a pattern exhausted
    // while s continues, or s exhausted at a '*' followed by more pattern, is 0 when both end together).
    // ---------------------------------------------------------------------------------------------------------------
    public static int I_stricmpwild(ReadOnlySpan<byte> wild, ReadOnlySpan<byte> s)
    {
        int w = 0, p = 0;
        byte At(ReadOnlySpan<byte> x, int i) => i < x.Length ? x[i] : (byte)0;
        while (true)
        {
            byte wc = At(wild, w);
            ++w;
            if (wc == '*')
            {
                if (At(wild, w) == 0)
                    return 0;
                if (At(s, p) != 0)
                {
                    if (I_stricmpwild(wild[(w - 1)..], s[(p + 1)..]) == 0)
                        return 0;
                }
                continue;
            }
            byte sc = At(s, p);
            ++p;
            if (wc != sc && wc != '?')
            {
                int d = CrtToLower((sbyte)wc) - CrtToLower((sbyte)sc);
                if (d != 0)
                    return d >= 0 ? 1 : -1;
            }
            if (wc == 0)
                return 0;
        }
    }

    // t6mp 00a73d5d: tolower ("C" locale: 'A'..'Z'; the sign-extended char unchanged otherwise).
    public static int CrtToLower(int c) => c >= 'A' && c <= 'Z' ? c + 0x20 : c;

    /// <summary>The name hash the bgame tables build with an explicit tolower loop (5381, * 33 + tolower(c) over
    /// sign-extended chars) and Com_HashString (t6mp 005baac0: NULL -> 0, the same loop).</summary>
    public static int HashLower(ReadOnlySpan<byte> s, bool isNull)
    {
        if (isNull)
            return 0;
        int h = 0x1505;
        foreach (byte b in s)
        {
            if (b == 0)
                break;
            h = unchecked(h * 33 + CrtToLower((sbyte)b));
        }
        return h;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00a730f0: qsort (LIBCMT, statically linked; the same body Hks/HksGc.cs transcribes: median-of-three
    // partition with CUTOFF 8, shortsort 00a73060 (the maximum swapped to the end), the 30-entry lo/hi stack, byte-wise
    // swaps skipped for equal pointers). Here over element offsets in a byte array; comp receives element offsets.
    // ---------------------------------------------------------------------------------------------------------------
    public static void qsort(byte[] mem, int @base, int num, int width, Func<int, int, int> comp)
    {
        if (width == 0)
            throw new HksTrapException(0x00a730f0, "qsort invalid parameter");
        if (num < 2)
            return;
        var lostk = new int[30];
        var histk = new int[30];
        int stkptr = 0;
        int lo = @base;
        int hi = @base + (num - 1) * width;
        void Swap(int a, int b)
        {
            if (a == b)
                return;
            for (int k = 0; k < width; ++k)
                (mem[a + k], mem[b + k]) = (mem[b + k], mem[a + k]);
        }
        while (true)
        {
            int size = (hi - lo) / width + 1;
            if (size <= 8)
            {
                int h = hi;
                while (h > lo)
                {
                    int max = lo;
                    for (int p = lo + width; p <= h; p += width)
                    {
                        if (comp(p, max) > 0)
                            max = p;
                    }
                    Swap(max, h);
                    h -= width;
                }
            }
            else
            {
                int mid = lo + (size / 2) * width;
                if (comp(lo, mid) > 0)
                    Swap(lo, mid);
                if (comp(lo, hi) > 0)
                    Swap(lo, hi);
                if (comp(mid, hi) > 0)
                    Swap(mid, hi);
                int loguy = lo;
                int higuy = hi;
                while (true)
                {
                    if (mid > loguy)
                    {
                        do
                        {
                            loguy += width;
                        } while (loguy < mid && comp(loguy, mid) <= 0);
                    }
                    if (mid <= loguy)
                    {
                        do
                        {
                            loguy += width;
                        } while (loguy <= hi && comp(loguy, mid) <= 0);
                    }
                    do
                    {
                        higuy -= width;
                    } while (higuy > mid && comp(higuy, mid) > 0);
                    if (higuy < loguy)
                        break;
                    Swap(loguy, higuy);
                    if (mid == higuy)
                        mid = loguy;
                }
                higuy += width;
                if (mid < higuy)
                {
                    do
                    {
                        higuy -= width;
                    } while (higuy > mid && comp(higuy, mid) == 0);
                }
                if (mid >= higuy)
                {
                    do
                    {
                        higuy -= width;
                    } while (higuy > lo && comp(higuy, mid) == 0);
                }
                if (higuy - lo >= hi - loguy)
                {
                    if (lo < higuy)
                    {
                        lostk[stkptr] = lo;
                        histk[stkptr] = higuy;
                        ++stkptr;
                    }
                    if (loguy < hi)
                    {
                        lo = loguy;
                        continue;
                    }
                }
                else
                {
                    if (loguy < hi)
                    {
                        lostk[stkptr] = loguy;
                        histk[stkptr] = hi;
                        ++stkptr;
                    }
                    if (lo < higuy)
                    {
                        hi = higuy;
                        continue;
                    }
                }
            }
            --stkptr;
            if (stkptr < 0)
                return;
            lo = lostk[stkptr];
            hi = histk[stkptr];
        }
    }
}
