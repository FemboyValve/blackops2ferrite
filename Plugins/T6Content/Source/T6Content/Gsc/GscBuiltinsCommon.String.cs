using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the string builtins of common_functions, transcribed from t6mp. Retail builds each result in a 0x400-byte frame
// buffer and reports "string too long" through Scr_Error (005bf5e0) when it fills; the port stops at the same point
// (Scr_Error longjmps: nothing after it runs).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    static void RegisterString()
    {
        GscNatives.Register(0x00840ed0, GScr_IsSubStr);
        GscNatives.Register(0x00840f10, GScr_GetSubStr);
        GscNatives.Register(0x00840fb0, GScr_ToLower);
        GscNatives.Register(0x00841020, GScr_ToUpper);
        GscNatives.Register(0x00841090, GScr_StrTok);
    }

    // The CRT's tolower / toupper (00a73d5d / 00a77015) in the "C" locale over a signed char: only 'A'..'Z' / 'a'..'z'
    // change (a negative char passes through).
    static byte CrtToLower(byte c) => c is >= (byte)'A' and <= (byte)'Z' ? (byte)(c + 0x20) : c;
    static byte CrtToUpper(byte c) => c is >= (byte)'a' and <= (byte)'z' ? (byte)(c - 0x20) : c;

    static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;

    // ===== t6mp 00840ed0: GScr_IsSubStr =====
    // strstr(Scr_GetString(0), Scr_GetString(1)) != NULL (the CRT's strstr 00a74f90: an empty needle matches).
    static void GScr_IsSubStr(GscInstance inst)
    {
        ReadOnlySpan<byte> sub = CStringOf(Scr_GetString(inst, 1));
        ReadOnlySpan<byte> s = CStringOf(Scr_GetString(inst, 0));
        Scr_AddInt(inst, s.IndexOf(sub) >= 0 ? 1 : 0);
    }

    /// <summary>The characters of a NUL-terminated view (up to, not including, the NUL).</summary>
    static ReadOnlySpan<byte> CStringOf(ReadOnlySpan<byte> s)
    {
        int n = s.IndexOf((byte)0);
        return n < 0 ? s : s[..n];
    }

    // ===== t6mp 00840f10: GScr_GetSubStr =====
    // (s, start, [end]; end defaults to 0x7fffffff): copy s[start] onward while start < end and the character is not
    // the NUL, at most 0x3ff characters (the 0x400th: Scr_Error "string too long"); Scr_AddString of the copy. Retail
    // indexes the string's memory without a length check, so a start past the NUL (or a negative one) reads the memory
    // tree around it — stale bytes of freed strings included; the port reads the same bytes of its memory tree
    // (mt_buffer + value * 0x18 + 4 + i) and traps only outside mt_buffer.
    static void GScr_GetSubStr(GscInstance inst)
    {
        uint stringValue = Scr_GetConstString(inst, 0);
        int start = Scr_GetInt(inst, 1);
        int end = Scr_GetNumParam(inst) >= 3 ? Scr_GetInt(inst, 2) : 0x7fffffff;
        byte[] memory = inst.sl.mt.nodes;
        long origin = (long)stringValue * 0x18 + 4;
        var buffer = new byte[0x400];
        int n = 0;
        for (int i = start; i < end; ++i)
        {
            if (n >= 0x400)
                Scr_Error(inst, "string too long", false);
            long at = origin + i;
            if (at < 0 || at >= memory.Length)
                throw new GscTrapException(0x00840f7f, "getsubstr reads outside the memory tree: not modelled");
            byte c = memory[at];
            if (c == 0)
                break;
            buffer[n++] = c;
        }
        buffer[n] = 0;
        Scr_AddString(inst, buffer.AsSpan(0, n + 1));
    }

    // ===== t6mp 00840fb0: GScr_ToLower =====
    // tolower of each character into the buffer through the NUL; 0x400 characters without one: Scr_Error "string too
    // long".
    static void GScr_ToLower(GscInstance inst) => CaseMap(inst, lower: true);

    // ===== t6mp 00841020: GScr_ToUpper =====
    static void GScr_ToUpper(GscInstance inst) => CaseMap(inst, lower: false);

    static void CaseMap(GscInstance inst, bool lower)
    {
        ReadOnlySpan<byte> s = Scr_GetString(inst, 0);
        var buffer = new byte[0x400];
        for (int i = 0; ; ++i)
        {
            byte c = lower ? CrtToLower(At(s, i)) : CrtToUpper(At(s, i));
            buffer[i] = c;
            if (c == 0)
                break;
            if (i + 1 >= 0x400)
            {
                Scr_Error(inst, "string too long", false);
                return;
            }
        }
        Scr_AddString(inst, buffer);
    }

    // ===== t6mp 00841090: GScr_StrTok =====
    // (s, delimiters) as script strings (Scr_GetConstString), each holding a reference while the handler runs.
    // Scr_MakeArray; every run of non-delimiter characters becomes an element (Scr_AddString + Scr_AddArray) when a
    // delimiter or the end closes it; a token reaching 0x400 characters: both references released, then Scr_Error
    // "string too long". Both references released at the end.
    static void GScr_StrTok(GscInstance inst)
    {
        GscStringList sl = inst.sl;
        uint text = Scr_GetConstString(inst, 0);
        uint delimiters = Scr_GetConstString(inst, 1);
        ReadOnlySpan<byte> s = sl.SL_ConvertToString(text);
        ReadOnlySpan<byte> delims = sl.SL_ConvertToString(delimiters);
        sl.SL_AddRefToString(text);
        sl.SL_AddRefToString(delimiters);
        int delimLen = delims.Length;
        var token = new byte[0x400];
        int n = 0;
        Scr_MakeArray(inst);
        for (int i = 0; i < s.Length; ++i)
        {
            byte c = s[i];
            bool isDelimiter = false;
            for (int k = 0; k < delimLen; ++k)
            {
                if (c == delims[k])
                {
                    isDelimiter = true;
                    break;
                }
            }
            if (isDelimiter)
            {
                if (n != 0)
                {
                    token[n] = 0;
                    Scr_AddString(inst, token.AsSpan(0, n + 1));
                    Scr_AddArray(inst);
                    n = 0;
                }
                continue;
            }
            token[n++] = c;
            if (n >= 0x400)
            {
                sl.SL_RemoveRefToString(text);
                sl.SL_RemoveRefToString(delimiters);
                Scr_Error(inst, "string too long", false);
            }
        }
        if (n != 0)
        {
            token[n] = 0;
            Scr_AddString(inst, token.AsSpan(0, n + 1));
            Scr_AddArray(inst);
        }
        sl.SL_RemoveRefToString(text);
        sl.SL_RemoveRefToString(delimiters);
    }
}
