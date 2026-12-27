using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// q_parse's CSV mode and the session helpers Com_SetRecommended's configure.csv evaluation uses (Dvars.Recommended.cs),
// transcribed from the decrypted t6mp image. Every one selects the thread's ParseThreadInfo as BgParse.cs describes
// (the port's client thread: g_parse[0]).
// ============================================================================
internal static partial class BgParse
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006a4860: Com_SetCSV(csv): the current session's csv (+0x40b) = arg != 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_SetCSV(bool csv)
    {
        var pti = E.g_parse;
        pti.parseInfo[pti.parseInfoNum].csv = csv;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005cb310: Com_SkipRestOfLine(data_p): *data_p NULL -> nothing. Else the bytes up to and including the next
    // '\n' are skipped (the session's lines + 1 for it); at a NUL *data_p stays on it.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_SkipRestOfLine(ref BgCharPtr data_p)
    {
        var pti = E.g_parse;
        var parse = pti.parseInfo[pti.parseInfoNum];
        var p = data_p;
        if (p.IsNull)
            return;
        while (true)
        {
            byte c = p[0];
            if (c == 0)
            {
                data_p = p;
                return;
            }
            p = p.Add(1);
            if (c == (byte)'\n')
            {
                ++parse.lines;
                data_p = p;
                return;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006faa60: Com_UngetToken: a session whose ungetToken is already set reports "UngetToken called twice"
    // (0067f840: not transcribed, a loud trap); ungetToken = 1, tokenPos = prevTokenPos.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_UngetToken()
    {
        var pti = E.g_parse;
        var parse = pti.parseInfo[pti.parseInfoNum];
        if (parse.ungetToken)
            throw new HksTrapException(0x0067f840, "Com_UngetToken: \"UngetToken called twice\" (0067f840) is not transcribed");
        parse.ungetToken = true;
        pti.tokenPos = pti.prevTokenPos;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008caa80: Com_ParseCSV(data_p, allowLineBreaks) (Com_ParseExt's csv arm, after its backup): token = "",
    // length 0. Without allowLineBreaks a '\r' / '\n' at the cursor returns the empty token (*data_p unchanged); with
    // it every leading '\r' / '\n' is skipped. prevTokenPos = tokenPos, tokenPos = the field start. A field runs to a
    // ',' or '\n' or NUL: '\r' is dropped, a '"' opens a quoted run (a doubled "" is one '"', anything else is kept,
    // the closing '"' ends it and the field goes on after it); at most 0x3ff bytes are kept. At a ',' the cursor
    // moves past it, at a '\n' it stays on it; a cursor on a NUL, or a field that ended at a NUL, gives *data_p = the
    // cursor when the token is not empty, else NULL. tokenType is left as Com_ParseExt set it (0).
    // Retail's quoted run reads on through a NUL (it keeps it and continues); the port's text ends there: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static BgParseInfo Com_ParseCSV(ref BgCharPtr data_p, bool allowLineBreaks)
    {
        var pti = E.g_parse;
        var parse = pti.parseInfo[pti.parseInfoNum];
        byte[] token = parse.token;
        token[0] = 0;
        int len = 0;
        var p = data_p;
        if (!allowLineBreaks)
        {
            if (p[0] == (byte)'\r' || p[0] == (byte)'\n')
                return parse;
        }
        else
        {
            while (p[0] == (byte)'\r' || p[0] == (byte)'\n')
                p = p.Add(1);
        }
        pti.prevTokenPos = pti.tokenPos;
        pti.tokenPos = p;
        byte c = p[0];
        if (c == 0)
        {
            data_p = BgCharPtr.Null;
            token[0] = 0;
            return parse;
        }
        while (true)
        {
            if (c == (byte)',' || c == (byte)'\n')
            {
                byte at = p[0];
                if (at != 0)
                {
                    if (at != (byte)'\n')
                        p = p.Add(1);
                    if (p[0] != 0)
                    {
                        data_p = p;
                        token[len] = 0;
                        return parse;
                    }
                }
                break;
            }
            if (c == (byte)'"')
            {
                // 008cab4d: the quoted run.
                p = p.Add(1);
                while (true)
                {
                    byte q = p[0];
                    if (q == (byte)'"')
                    {
                        if (p[1] != (byte)'"')
                            break;   // 008cab59 -> 008cab34: the byte after the closing quote
                        if (len < 0x3ff)
                            token[len++] = (byte)'"';
                        p = p.Add(2);
                        continue;
                    }
                    if (q == 0)
                        throw new HksTrapException(0x008cab6c, "Com_ParseCSV: an unterminated quoted field (retail reads on past the text's NUL)");
                    if (len < 0x3ff)
                        token[len++] = q;
                    p = p.Add(1);
                }
            }
            else if (c != (byte)'\r')
            {
                if (len < 0x3ff)
                    token[len++] = c;
            }
            // 008cab34: the next byte.
            p = p.Add(1);
            c = p[0];
            if (c == 0)
                break;
        }
        // 008cab8a
        data_p = len != 0 ? p : BgCharPtr.Null;
        token[len] = 0;
        return parse;
    }
}
