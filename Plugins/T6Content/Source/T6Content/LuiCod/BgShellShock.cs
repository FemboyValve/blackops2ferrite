using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Ui;

namespace T6.Content.LuiCod;

// ============================================================================
// bg_misc's shellshock loader, shared by the client (CG_ConfigStringModified, configstrings 0x7fa..0x809) and the server
// (precacheshellshock): BG_LoadShellShockDvars (t6mp 00643bd0) exec-parses a rawfile "shock/<name>.shock" into the
// bg_shock_* dvars (627520) and BG_SetShellShockParmsFromDvars (004b8a50, server 00844350) copies the dvars into a
// shellshock_parms_t (0x204 bytes: screenBlend +0 .. visionSet +0x1dc, see ghidra_types.h), one per configstring index
// (bg_shellshockParms 0324d768, 16 entries of 0x204). The dvars are the catalog's (DvarCatalog.g.cs).
// ============================================================================

internal static class BgShellShock
{
    /// <summary>sizeof(shellshock_parms_t).</summary>
    public const int ParmsSize = 0x204;

    /// <summary>The first shellshock configstring (CS_SHELLSHOCKS 0x7fa + index, index 1..15).</summary>
    public const int ConfigstringBase = 0x7fa;

    /// <summary>The 32 dvar names BG_LoadShellShockDvars hands the parser (t6mp 010494c0): the ones a .shock file may set
    /// (bg_shock_soundSnapshot is among them but SetShellShockParmsFromDvars never copies it).</summary>
    static readonly byte[][] s_dvarNames = Names(
        "bg_shock_screenType", "bg_shock_screenBlurBlendTime", "bg_shock_screenBlurBlendFadeTime",
        "bg_shock_screenFlashWhiteFadeTime", "bg_shock_screenFlashShotFadeTime", "bg_shock_viewKickPeriod",
        "bg_shock_viewKickRadius", "bg_shock_viewKickFadeTime", "bg_shock_soundLoop", "bg_shock_soundLoopSilent",
        "bg_shock_soundEnd", "bg_shock_soundEndAbort", "bg_shock_sound", "bg_shock_soundFadeInTime",
        "bg_shock_soundFadeOutTime", "bg_shock_soundLoopFadeTime", "bg_shock_soundLoopEndDelay",
        "bg_shock_soundRoomType", "bg_shock_soundDryLevel", "bg_shock_soundWetLevel", "bg_shock_soundModEndDelay",
        "bg_shock_soundSnapshot", "bg_shock_lookControl", "bg_shock_lookControl_maxpitchspeed",
        "bg_shock_lookControl_maxyawspeed", "bg_shock_lookControl_mousesensitivityscale",
        "bg_shock_lookControl_fadeTime", "bg_shock_movement", "bg_shock_animation", "bg_shock_visionset_name",
        "bg_shock_visionset_inTime", "bg_shock_visionset_outTime");

    static byte[][] Names(params string[] names) => [.. names.Select(n => Encoding.Latin1.GetBytes(n))];

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00643bd0: BG_LoadShellShockDvars(name): "shock/<name>.shock" (Com_sprintf into 0x40 bytes, 41aa60) from the
    // rawfiles (88a370: DB_FindXAssetHeader rawfile 0x29, its buffer), else "shock/default.shock"; neither: 0. The parser
    // (6f8da0 -> 627520, ParseDvarFile below) runs over the 32 names and its result is the function's.
    // loadRawFile(name) is the database's rawfile read: the file's bytes with a trailing NUL, or null.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool BG_LoadShellShockDvars(Dvars dvars, string name, Func<string, byte[]?> loadRawFile)
    {
        string path = $"shock/{name}.shock";
        if (path.Length > 0x3f)
            path = path[..0x3f];
        byte[]? text = loadRawFile(path) ?? loadRawFile("shock/default.shock");
        if (text == null)
            return false;
        return ParseDvarFile(dvars, s_dvarNames, text, Encoding.Latin1.GetBytes(path));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 627520 (names, 0, count, text, filename): every named dvar is reset (Dvar_SetVariant(dvar, dvar.reset, source
    // INTERNAL), 8c9130; a name no dvar carries is a crash in retail: a loud trap); then Com_BeginParseSession(filename)
    // and per key token (Com_Parse): a key equal (I_stricmp) to a name sets that dvar, found via Com_HashString and
    // Dvar_FindMalleableVar, from the rest of the line's first token (Com_ParseOnLine 530eb0), Dvar_SetFromStringFromSource
    // (source INTERNAL); any key is followed by Com_SkipRestOfLine (5cb310). The function flags each name it set and
    // scans the flags at the end, but its second parameter (the constant 0 every caller passes) gates every check
    // (test esi, esi; je), so it returns 1 whatever the file holds.
    // ---------------------------------------------------------------------------------------------------------------
    static bool ParseDvarFile(Dvars dvars, byte[][] names, byte[] fileText, byte[] filename)
    {
        int count = names.Length;
        for (int i = 0; i < count; ++i)
        {
            Dvar dvar = dvars.Dvar_FindVar(names[i]) ??
                throw new GscTrapException(0x006275b3, $"BG_LoadShellShockDvars: dvar {Encoding.Latin1.GetString(names[i])} is not registered");
            dvars.Dvar_SetVariant(dvar, dvar.Reset, DvarSetSource.Internal);
        }
        var text = new BgCharPtr(fileText, 0);
        BgParse.Com_BeginParseSession(filename);
        try
        {
            byte[] key = BgParse.Com_Parse(ref text).Token.ToArray();
            while (key.Length != 0)
            {
                int index = 0;
                while (index < count && GscQShared.I_strnicmp(key, names[index], int.MaxValue) != 0)
                    ++index;
                if (index < count)
                {
                    Dvar? dvar = dvars.Dvar_FindMalleableVar(T6UiAssets.ComHashString(names[index]));
                    byte[] value = BgParse.Com_ParseOnLine(ref text).Token.ToArray();
                    dvars.Dvar_SetFromStringFromSource(dvar, value, DvarSetSource.Internal);
                }
                BgParse.Com_SkipRestOfLine(ref text);
                key = BgParse.Com_Parse(ref text).Token.ToArray();
            }
        }
        finally
        {
            BgParse.Com_EndParseSession();
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b8a50: BG_SetShellShockParmsFromDvars(parms) (server 00844350). Seconds-valued dvars become milliseconds:
    // (int)round((float)(value * 1000) + 9.3132257e-10) in x87 (fistp, nearest even), except the visionset times, which
    // truncate (_ftol2) the product. Strings are strncpy'd (NUL padded to the size, no terminator when full).
    // ---------------------------------------------------------------------------------------------------------------
    public static void BG_SetShellShockParmsFromDvars(Dvars dvars, byte[] parms)
    {
        Dvar? D(string name) => dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(name));
        float F(string name) => Dvars.Dvar_GetFloat(D(name));
        void I32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(parms.AsSpan(offset), value);
        void F32(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(parms.AsSpan(offset), value);
        void Ms(int offset, string name) => I32(offset, SecondsToMs(F(name)));
        void StrN(int offset, string name, int size)
        {
            ReadOnlySpan<byte> s = Dvars.Dvar_GetString(D(name));
            int n = Math.Min(size, s.IndexOf((byte)0) < 0 ? s.Length : s.IndexOf((byte)0));
            Span<byte> dest = parms.AsSpan(offset, size);
            dest.Clear();
            s[..n].CopyTo(dest);
        }

        Ms(4, "bg_shock_screenBlurBlendTime");
        Ms(0, "bg_shock_screenBlurBlendFadeTime");
        Ms(0xc, "bg_shock_screenFlashShotFadeTime");
        Ms(8, "bg_shock_screenFlashWhiteFadeTime");
        I32(0x10, Dvars.Dvar_GetInt(D("bg_shock_screenType")));
        I32(0x14, 3000);
        // kickRate: delta_min (0.001) / max(period, 0.001): 0.001 - period < 0 (or unordered) keeps the period.
        float period = F("bg_shock_viewKickPeriod");
        const float deltaMin = 0.001f;
        double diff = (double)deltaMin - period;
        float divisor = diff < 0.0 || double.IsNaN(diff) ? period : deltaMin;
        F32(0x18, deltaMin / divisor);
        F32(0x1c, F("bg_shock_viewKickRadius"));
        parms[0x20] = Dvars.Dvar_GetBool(D("bg_shock_sound")) ? (byte)1 : (byte)0;
        StrN(0x21, "bg_shock_soundLoop", 0x40);
        StrN(0x61, "bg_shock_soundLoopSilent", 0x40);
        StrN(0xa1, "bg_shock_soundEnd", 0x40);
        StrN(0xe1, "bg_shock_soundEndAbort", 0x40);
        Ms(0x124, "bg_shock_soundFadeInTime");
        Ms(0x128, "bg_shock_soundFadeOutTime");
        Ms(0x178, "bg_shock_soundLoopFadeTime");
        Ms(0x17c, "bg_shock_soundLoopEndDelay");
        StrN(0x134, "bg_shock_soundRoomType", 0x40);
        F32(0x12c, F("bg_shock_soundDryLevel"));
        F32(0x130, F("bg_shock_soundWetLevel"));
        Ms(0x174, "bg_shock_soundModEndDelay");
        parms[0x1c0] = Dvars.Dvar_GetBool(D("bg_shock_lookControl")) ? (byte)1 : (byte)0;
        Ms(0x1c4, "bg_shock_lookControl_fadeTime");
        F32(0x1cc, F("bg_shock_lookControl_maxpitchspeed"));
        F32(0x1d0, F("bg_shock_lookControl_maxyawspeed"));
        F32(0x1c8, F("bg_shock_lookControl_mousesensitivityscale"));
        F32(0x1d4, F("bg_shock_movement"));
        parms[0x1d8] = Dvars.Dvar_GetBool(D("bg_shock_animation")) ? (byte)1 : (byte)0;
        // visionSet.name: I_strncpyz(dest, Dvar_GetString, 0x20).
        GscQShared.I_strncpyz(parms.AsSpan(0x1dc, 0x20), Dvars.Dvar_GetString(D("bg_shock_visionset_name")), 0x20);
        I32(0x1fc, GscCrt._ftol2((double)F("bg_shock_visionset_inTime") * 1000.0));
        I32(0x200, GscCrt._ftol2((double)F("bg_shock_visionset_outTime") * 1000.0));
    }

    // fmul 1000.0 (x87, 53-bit), fstp dword (a float), fadd qword 0x3e10000000000000 (9.3132257e-10), fistp (nearest
    // even; out of range: the integer indefinite 0x80000000).
    static int SecondsToMs(float seconds)
    {
        float product = (float)((double)seconds * 1000.0);
        double sum = (double)product + BitConverter.Int64BitsToDouble(0x3e10000000000000L);
        double rounded = Math.Round(sum, MidpointRounding.ToEven);
        return rounded is >= -2147483648.0 and <= 2147483647.0 ? (int)rounded : int.MinValue;
    }
}
