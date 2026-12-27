using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// Com_SetRecommended's configure.csv evaluation (t6mp 00598280 and its callees 0088b510 / 0088b740 / 0088b850 /
// 0088b370 / 0088b400 / 0088b4d0 / 0088b250 / 0088b1b0), transcribed from the decrypted t6mp image. configure.csv
// (a RawFile) has three sections, parsed as CSV (Com_SetCSV): "cpu ghz","sys mb",<dvar>... rows (the best row the
// machine meets is kept; its values are applied after `exec configure.cfg`), then "cpu name",<dvar>... rows and
// "gpu",<dvar>... rows whose first column is a wildcard pattern (the first row matching sys_info's cpuName /
// gpuDescription is applied at once). Every value is set as an EXTERNAL set by name and the dvar gains
// DVAR_ARCHIVE. The machine facts are the host's (IT6HardwareFacts: sys_info's configureGHz, sysMB, cpuName,
// gpuDescription).
// ============================================================================
internal sealed partial class Dvars
{
    /// <summary>The SysInfo fields the evaluation reads (t6mp s_sysInfo 02b6c6a0, 0x260 bytes: configureGHz +0x08,
    /// sysMB +0x18, gpuDescription +0x1c, cpuName +0x229), as Sys_GetInfo (006dff20) copies them.</summary>
    sealed class RecommendedSysInfo
    {
        public double configureGHz;
        public int sysMB;
        public byte[] gpuDescription = [];
        public byte[] cpuName = [];
    }

    // t6mp 006dff20: Sys_GetInfo(info): the 0x98 dwords of s_sysInfo.
    RecommendedSysInfo Sys_GetInfo() => new()
    {
        configureGHz = Hardware.ConfigureGHz,
        sysMB = Hardware.SysMB,
        gpuDescription = CString(Encoding.Latin1.GetBytes(Hardware.GpuDescription), 0x200),
        cpuName = CString(Encoding.Latin1.GetBytes(Hardware.CpuName), 0x31),
    };

    /// <summary>A char[size] field: at most size - 1 bytes before its NUL.</summary>
    static byte[] CString(byte[] text, int size) => text.Length < size ? text : text[..(size - 1)];

    // t6mp 004ecfd0: Com_Error(ERR_FATAL (0), format, ...).
    static void RecommendedError(ReadOnlySpan<byte> format, params ReadOnlySpan<HksPrintfArg> args) =>
        Lui.Lui.Com_Error(0, Encoding.Latin1.GetString(Hks.Hks.hks_sprintf(format, args)));

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00598280: Com_SetRecommended(lc, restartSound), the part between Sys_GetInfo and Sys_ArchiveInfo: the local
    // info's configureGHz *= 1.02 (00c66c80), sysMB = sysMB < 128 ? 128 : sysMB + 8; DB_FindXAssetHeader(RAWFILE,
    // "configure.csv") (NULL: Com_Error "EXE_ERR_NOT_FOUND"); the checksum (the caller's ConfigureChecksum);
    // data = the RawFile's text; Com_BeginParseSession("configure.csv"), Com_SetCSV(1); 0088b510 (failure:
    // Com_Error(ERR_FATAL, "configure.csv: EXE_ERR_COULDNT_CONFIGURE %.0f GHz %i MB") with a fresh Sys_GetInfo's
    // unscaled values); 0088b740 and 0088b850 (failure: the same with "%s" of cpuName / gpuDescription);
    // Com_EndParseSession. (A local at +0x10 is zeroed and, when non-zero, freed by 004b9560: never.)
    // ---------------------------------------------------------------------------------------------------------------
    void Com_SetRecommended_Configure_desc(int localClientNum, byte[] configureCsv)
    {
        var info = Sys_GetInfo();
        info.configureGHz *= 1.02;
        info.sysMB = info.sysMB < 0x80 ? 0x80 : info.sysMB + 8;
        var data = new BgCharPtr(configureCsv, 0);
        BgParse.Com_BeginParseSession("configure.csv"u8.ToArray());
        BgParse.Com_SetCSV(true);
        if (!Com_SetRecommended_CpuGHzSysMB_desc(localClientNum, info, ref data))
        {
            var fresh = Sys_GetInfo();
            RecommendedError("\x15configure.csv: \x14EXE_ERR_COULDNT_CONFIGURE\x15 %.0f GHz %i MB\n"u8, fresh.configureGHz, fresh.sysMB);
        }
        if (!Com_SetRecommended_CpuName_desc(info, ref data))
            RecommendedError("\x15configure.csv: \x14EXE_ERR_COULDNT_CONFIGURE\x15 \"%s\"\n"u8, HksPrintfArg.Str(info.cpuName));
        if (!Com_SetRecommended_Gpu_desc(info, ref data))
            RecommendedError("\x15configure.csv: \x14EXE_ERR_COULDNT_CONFIGURE\x15 \"%s\"\n"u8, HksPrintfArg.Str(info.gpuDescription));
        BgParse.Com_EndParseSession();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b510: the "cpu ghz" / "sys mb" section (lc, info, data_p). best = {ghz -1.0 (00c101a0), sysMB 0}, no
    // columns yet, not found. Token by token (Com_Parse): an empty token or '#' skips the line (005cb310); "cpu name"
    // ends the section (Com_UngetToken 006faa60): not found -> 0, else `exec configure.cfg` (Cbuf_AddText 005bdf70),
    // Cbuf_Execute (0056d1b0) and the best row's values applied (0088b4d0) -> 1. With no columns yet the token must be
    // "cpu ghz" and the next (Com_ParseOnLine) "sys mb" (else Com_Error), then 0088b370 reads the dvar names. Else a row:
    // ghz = atof(token) (0 > ghz: Com_Error), sysMB = atoi(the next token on the line) (< 128: Com_Error); the row is a
    // candidate when info.configureGHz >= ghz (comisd: an unordered compare fails) and info.sysMB >= sysMB (signed); it
    // replaces the best when ghz > best.ghz, or ghz == best.ghz and sysMB > best.sysMB; its values are read into the
    // best values only then (0088b400 with a NULL destination otherwise). Retail loops forever when the text ends
    // before "cpu name": a loud trap here.
    // ---------------------------------------------------------------------------------------------------------------
    bool Com_SetRecommended_CpuGHzSysMB_desc(int localClientNum, RecommendedSysInfo info, ref BgCharPtr data_p)
    {
        double bestGHz = -1.0;
        int bestSysMB = 0;
        int count = 0;
        bool found = false;
        var names = new byte[0x40][];
        var bestValues = new byte[0x40][];
        byte[] token = BgParse.Com_Parse(ref data_p).Token.ToArray();
        while (true)
        {
            if (token.Length == 0 || token[0] == (byte)'#')
            {
                if (data_p.IsNull && token.Length == 0)
                    throw new HksTrapException(0x0088b6dc, "configure.csv: the text ended before the \"cpu name\" section (retail loops forever)");
                BgParse.Com_SkipRestOfLine(ref data_p);
                token = BgParse.Com_Parse(ref data_p).Token.ToArray();
                continue;
            }
            if (BgParse.I_stricmp(token, "cpu name"u8) == 0)
                break;
            if (count == 0)
            {
                if (BgParse.I_stricmp(token, "cpu ghz"u8) != 0)
                    RecommendedError("\x15configure.csv: \"cpu ghz\" should be the first column\n"u8);
                if (BgParse.I_stricmp(BgParse.Com_ParseOnLine(ref data_p).Token, "sys mb"u8) != 0)
                    RecommendedError("\x15configure.csv: \"sys mb\" should be the second column\n"u8);
                count = Com_SetRecommended_ReadDvarNames_desc(ref data_p, names);
                token = BgParse.Com_Parse(ref data_p).Token.ToArray();
                continue;
            }
            double ghz = CRuntime.Atof(token);
            if (0.0 > ghz)
                RecommendedError("\x15configure.csv: cpu ghz %g not allowed to be less than 0\n"u8, ghz);
            int sysMB = CRuntime.Atoi(BgParse.Com_ParseOnLine(ref data_p).Token);
            if (sysMB < 0x80)
                RecommendedError("\x15configure.csv: sys mb %i not allowed to be less than 128\n"u8, sysMB);
            bool take = false;
            if (info.configureGHz >= ghz && info.sysMB >= sysMB)
            {
                if (ghz > bestGHz || (ghz == bestGHz && bestSysMB < sysMB))
                {
                    bestGHz = ghz;
                    bestSysMB = sysMB;
                    found = true;
                    take = true;
                }
            }
            Com_SetRecommended_ReadDvarValues_desc(count, ref data_p, take ? bestValues : null);
            token = BgParse.Com_Parse(ref data_p).Token.ToArray();
        }
        BgParse.Com_UngetToken();
        if (!found)
            return false;
        BootHost.Cbuf_AddText(localClientNum, "exec configure.cfg"u8);
        BootHost.Cbuf_Execute();
        Com_SetRecommended_ApplyDvars_desc(names, bestValues, count);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b740 (data_p in ESI; info on the stack): the "cpu name" section. The first token (Com_Parse) must be
    // "cpu name" (else Com_UngetToken, 0). The dvar names (0088b370), then while *data_p: "gpu" ends the section
    // (Com_UngetToken, return found); an empty token or '#' skips the line; before a match, a row whose first column
    // matches sys_info's cpuName (0088b250) has its values read and applied at once (found); every other row's values
    // are read and dropped.
    // ---------------------------------------------------------------------------------------------------------------
    bool Com_SetRecommended_CpuName_desc(RecommendedSysInfo info, ref BgCharPtr data_p)
    {
        if (BgParse.I_stricmp(BgParse.Com_Parse(ref data_p).Token, "cpu name"u8) != 0)
        {
            BgParse.Com_UngetToken();
            return false;
        }
        return Com_SetRecommended_PatternSection_desc(info.cpuName, ref data_p, "gpu"u8.ToArray());
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b850 (data_p in ESI; info on the stack): the "gpu" section, as 0088b740 with gpuDescription and no end
    // token (it runs to the end of the text).
    // ---------------------------------------------------------------------------------------------------------------
    bool Com_SetRecommended_Gpu_desc(RecommendedSysInfo info, ref BgCharPtr data_p)
    {
        if (BgParse.I_stricmp(BgParse.Com_Parse(ref data_p).Token, "gpu"u8) != 0)
        {
            BgParse.Com_UngetToken();
            return false;
        }
        return Com_SetRecommended_PatternSection_desc(info.gpuDescription, ref data_p, null);
    }

    // The shared loop of 0088b740 / 0088b850 (their bodies are the same but for the end token).
    bool Com_SetRecommended_PatternSection_desc(byte[] subject, ref BgCharPtr data_p, byte[]? endToken)
    {
        var names = new byte[0x40][];
        var values = new byte[0x40][];
        int count = Com_SetRecommended_ReadDvarNames_desc(ref data_p, names);
        bool found = false;
        byte[] token = BgParse.Com_Parse(ref data_p).Token.ToArray();
        while (!data_p.IsNull)
        {
            if (endToken != null && BgParse.I_stricmp(token, endToken) == 0)
            {
                BgParse.Com_UngetToken();
                return found;
            }
            if (token.Length == 0 || token[0] == (byte)'#')
            {
                BgParse.Com_SkipRestOfLine(ref data_p);
            }
            else if (!found && Com_SetRecommended_MatchFind_desc(token, subject))
            {
                Com_SetRecommended_ReadDvarValues_desc(count, ref data_p, values);
                Com_SetRecommended_ApplyDvars_desc(names, values, count);
                found = true;
            }
            else
            {
                Com_SetRecommended_ReadDvarValues_desc(count, ref data_p, null);
            }
            token = BgParse.Com_Parse(ref data_p).Token.ToArray();
        }
        return found;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b370 (names in EAX; data_p on the stack): the dvar-name columns of a header line: Com_ParseOnLine until
    // an empty token (a NULL *data_p: Com_Error "unexpected end-of-file"); a name longer than 0x1f: Com_Error; the 0x41st:
    // Com_Error ("more than 64 dvars"); each copied (I_strncpyz, 0x20). Returns the count.
    // ---------------------------------------------------------------------------------------------------------------
    static int Com_SetRecommended_ReadDvarNames_desc(ref BgCharPtr data_p, byte[][] names)
    {
        int count = 0;
        while (true)
        {
            byte[] token = BgParse.Com_ParseOnLine(ref data_p).Token.ToArray();
            if (data_p.IsNull)
                RecommendedError("\x15configure.csv: unexpected end-of-file"u8);
            if (token.Length == 0)
                return count;
            if (token.Length > 0x1f)
                RecommendedError("\x15configure.csv: dvar name \"%s\" longer than %i\n"u8, HksPrintfArg.Str(token), 0x1f);
            if (count >= 0x40)
                RecommendedError("\x15configure.csv: more than %i dvars\n"u8, 0x40);
            names[count] = token;
            ++count;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b400(count, data_p, values): count value columns (Com_ParseOnLine each: a NULL *data_p is Com_Error
    // "unexpected end-of-file", an empty one "missing entry in dvar value column %i", one longer than 0x1f "entry
    // '%s' in dvar value column %i is longer than %i"), copied (I_strncpyz, 0x20) when values is not NULL; then one
    // more Com_ParseOnLine: a non-empty token is Com_Error "extra dvar value column(s): value = %s".
    // ---------------------------------------------------------------------------------------------------------------
    static void Com_SetRecommended_ReadDvarValues_desc(int count, ref BgCharPtr data_p, byte[][]? values)
    {
        for (int i = 0; i < count; ++i)
        {
            byte[] token = BgParse.Com_ParseOnLine(ref data_p).Token.ToArray();
            if (data_p.IsNull)
                RecommendedError("\x15configure.csv: unexpected end-of-file"u8);
            if (token.Length == 0)
                RecommendedError("\x15configure.csv: missing entry in dvar value column %i\n"u8, i);
            if (token.Length > 0x1f)
                RecommendedError("\x15configure.csv: entry '%s' in dvar value column %i is longer than %i\n"u8, HksPrintfArg.Str(token), i, 0x1f);
            if (values != null)
                values[i] = token;
        }
        byte[] extra = BgParse.Com_ParseOnLine(ref data_p).Token.ToArray();
        if (extra.Length != 0)
            RecommendedError("\x15configure.csv: extra dvar value column(s): value = %s\n"u8, HksPrintfArg.Str(extra));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b4d0 (names in EAX, values in ECX, count on the stack): for each column
    // Dvar_SetFromStringByNameFromSource(name, value, DVAR_SOURCE_EXTERNAL, 0) (00546a10), then
    // Dvar_AddFlags(Dvar_FindVar(name) (0042d410), DVAR_ARCHIVE) (004aabe0).
    // ---------------------------------------------------------------------------------------------------------------
    void Com_SetRecommended_ApplyDvars_desc(byte[][] names, byte[][] values, int count)
    {
        for (int i = 0; i < count; ++i)
        {
            Dvar_SetFromStringByNameFromSource(names[i], values[i], DvarSetSource.External);
            Dvar_AddFlags(Dvar_FindVar(names[i]), 1);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004aabe0: Dvar_AddFlags(dvar, flags): the refused bits are 0x240f0, or 0x40f0 when flags has 0x20000 and
    // the byte 02a7fc58 is set (not modelled: a loud trap for that arm); flags touching them add nothing, else
    // dvar->flags |= flags.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Dvar_AddFlags(Dvar? dvar, uint flags)
    {
        if ((flags & 0x20000) != 0)
            throw new HksTrapException(0x004aabf0, "Dvar_AddFlags with 0x20000 reads 02a7fc58 (not modelled)");
        if ((flags & 0x240f0) != 0)
            return;
        dvar!.Flags |= flags;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b250 (find in EAX, s on the stack): the pattern is '*', then find with every run of isspace (00a7729c)
    // characters collapsed into one ' ', then '*' unless it already ends with one (a 0x3ff-long pattern: Com_Error
    // "\"find\" string is too long"); the result is 0088b1b0(pattern, s) == 0 (the first level inlined).
    // ---------------------------------------------------------------------------------------------------------------
    static bool Com_SetRecommended_MatchFind_desc(ReadOnlySpan<byte> find, byte[] s)
    {
        var pattern = new List<byte> { (byte)'*' };
        foreach (byte c in find)
        {
            if (CrtIsSpace(c))
            {
                if (pattern[^1] == (byte)' ')
                    continue;
                pattern.Add((byte)' ');
            }
            else
            {
                pattern.Add(c);
            }
            if (pattern.Count == 0x3ff)
                RecommendedError("\x15configure.csv: \"find\" string is too long\n"u8);
        }
        if (pattern[^1] != (byte)'*')
            pattern.Add((byte)'*');
        pattern.Add(0);
        byte[] subject = [.. s, 0];
        return Com_SetRecommended_Wildcard_desc(pattern.ToArray(), 0, subject, 0) == 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0088b1b0: the recursive wildcard compare (0 = match). For each pattern character c:
    //   '*': the end of the pattern matches; at the end of s it is skipped; else when (the '*' again, s + 1) matches it
    //        matches, otherwise the '*' matches nothing and the pattern goes on;
    //   ' ': at the end of s, or before an isdigit (00a77197) character of s, it is skipped; else as '*' (a run of
    //        non-digits);
    //   else s advances; c equal to the character, or '?', continues (the pattern's NUL: a match); otherwise the
    //        tolower (00a73d5d) difference decides: >= 0 -> 1, < 0 -> -1.
    // ('?' against the end of s steps past its NUL, as retail; the port's subject reads NUL there.)
    // ---------------------------------------------------------------------------------------------------------------
    static int Com_SetRecommended_Wildcard_desc(byte[] pattern, int p, byte[] s, int i)
    {
        byte At(byte[] b, int k) => k < b.Length ? b[k] : (byte)0;
        while (true)
        {
            byte c = At(pattern, p++);
            byte a = At(s, i);
            if (c == (byte)'*')
            {
                if (At(pattern, p) == 0)
                    return 0;
                if (a == 0)
                    continue;
                if (Com_SetRecommended_Wildcard_desc(pattern, p - 1, s, i + 1) == 0)
                    return 0;
                continue;
            }
            if (c == (byte)' ')
            {
                if (a == 0 || CrtIsDigit(a))
                    continue;
                if (Com_SetRecommended_Wildcard_desc(pattern, p - 1, s, i + 1) == 0)
                    return 0;
                continue;
            }
            ++i;
            if (c == a || c == (byte)'?')
            {
                if (c != 0)
                    continue;
                return 0;
            }
            int d = BgParse.CrtToLower((sbyte)c) - BgParse.CrtToLower((sbyte)a);
            if (d == 0)
            {
                if (c != 0)
                    continue;
                return 0;
            }
            return d >= 0 ? 1 : -1;
        }
    }

    // MSVC isspace / isdigit ("C" locale ctype table 010533f0: _SPACE 8 is 0x09..0x0d and ' '; _DIGIT 4 is '0'..'9').
    // The argument is the sign-extended char: bytes >= 0x80 index the table's negative side (not modelled: a loud
    // trap).
    static bool CrtIsSpace(byte c)
    {
        if (c >= 0x80)
            throw new HksTrapException(0x00a7729c, "isspace of a negative char (the CRT table's negative side)");
        return c == (byte)' ' || (c >= 0x09 && c <= 0x0d);
    }

    static bool CrtIsDigit(byte c)
    {
        if (c >= 0x80)
            throw new HksTrapException(0x00a77197, "isdigit of a negative char (the CRT table's negative side)");
        return c >= (byte)'0' && c <= (byte)'9';
    }
}
