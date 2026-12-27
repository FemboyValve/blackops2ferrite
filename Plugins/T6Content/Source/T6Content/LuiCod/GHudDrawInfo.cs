using System.Numerics;
using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;

namespace T6.Content.LuiCod;

// ============================================================================
// G4 client: the native 2D hud elem pass's layout half (t6mp 007a4100..007a5030: GetHudElemInfo and the helpers it
// calls). The reference reconstruction (cg_hudelem.obj, source_part61 / 72 / 73 / 88 / 123) names the functions and its
// "RECOVERY FIX" comments quote t6mp addresses; every function here is checked against the t6mp instructions of its
// banner. The pass reads hud elems from the snapshot (LuiCodHudElem, GHudState.cs) and draws through LuiCodHudDraw's
// painter (GHudDrawPaint.cs).
//
// cg_hudelem_t (0x23c bytes; ghidra_types.h 90091, offsets read from t6mp): x +0x00, y +0x04, rotation +0x08, width
// +0x0c, height +0x10, hudElemLabel[256] +0x14, labelWidth +0x114, hudElemText[256] +0x118, textWidth +0x218, font
// +0x21c, fontScale +0x220, fontHeight +0x224, color (vec4) +0x228, timeNow +0x238.
// ============================================================================

/// <summary>cg_hudelem_t.</summary>
internal sealed class LuiCodCgHudElem
{
    public float x, y, rotation, width, height;
    public readonly byte[] label = new byte[256];
    public float labelWidth;
    public readonly byte[] text = new byte[256];
    public float textWidth;
    /// <summary>Font_s * (the zone header address).</summary>
    public uint font;
    public float fontScale, fontHeight;
    public Vector4 color;
    public int timeNow;
}

/// <summary>The BG (shared game / cgame) hud elem interpolations (t6mp 00553da0 and 00471c40). The cgame and the server game
/// (Server/GHudElem.cs) share this one transcription.</summary>
internal static class LuiCodBgHudElem
{
    // ===== t6mp 00553da0: BG_LerpHudColors(he, time, out) =====
    // fadeTime <= 0 or the fade over: the colour itself. Else t = max(time - fadeStartTime, 0) / fadeTime and each byte
    // is (to - from) * t + from in float, truncated. The one implementation: the cgame calls it with a snapshot hud
    // elem, the server game (Server/GHudElem.cs) with the members of its game memory.
    public static uint BG_LerpHudColors(short fadeTime, int fadeStartTime, uint color, uint fromColor, int time)
    {
        int t = time - fadeStartTime;
        if (fadeTime <= 0 || t >= fadeTime)
            return color;
        if (t < 0)
            t = 0;
        float frac = (float)t / (float)fadeTime;
        uint result = 0;
        for (int i = 0; i < 4; ++i)
        {
            int to = (int)((color >> (8 * i)) & 0xff);
            int from = (int)((fromColor >> (8 * i)) & 0xff);
            float v = (float)(to - from) * frac + (float)from;
            result |= (uint)(byte)(int)v << (8 * i);
        }
        return result;
    }

    public static uint BG_LerpHudColors(LuiCodHudElem he, int time) =>
        BG_LerpHudColors(he.fadeTime, he.fadeStartTime, he.color, he.fromColor, time);

    // ===== t6mp 00471c40: the font scale lerp (he, time) =====
    public static float BG_LerpHudFontScale(short fontScaleTime, int fontScaleStartTime, float fontScale, float fromFontScale, int time)
    {
        int t = time - fontScaleStartTime;
        if (fontScaleTime <= 0 || t >= fontScaleTime)
            return fontScale;
        if (t < 0)
            t = 0;
        float frac = (float)t / (float)fontScaleTime;
        float diff = fontScale - fromFontScale;
        return frac * diff + fromFontScale;
    }

    public static float BG_LerpHudFontScale(LuiCodHudElem he, int time) =>
        BG_LerpHudFontScale(he.fontScaleTime, he.fontScaleStartTime, he.fontScale, he.fromFontScale, time);
}

internal sealed partial class LuiCodHudDraw(LuiCodEngine engine)
{
    readonly LuiCodEngine engine_ = engine;

    /// <summary>s_alignScale (t6mp 00c6c33c): the fraction of the width / height an alignOrg step moves the origin by.</summary>
    static readonly float[] s_alignScale = [0.0f, 0.5f, 1.0f];

    // x87 `fld float; fadd qword 2^-30 (00c085f8); fistp`: the value plus 2^-30 in double, rounded to nearest even.
    static int RoundWithBias(float v) => (int)Math.Round((double)v + 9.313225746154785e-10, MidpointRounding.ToEven);

    static int CStrLen(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s.Length : n;
    }

    static ReadOnlySpan<byte> CStr(byte[] s) => s.AsSpan(0, CStrLen(s));

    // ===== t6mp 0049b6a0: I_strncpyz(dest, src, size) =====
    static void StrnCpyZ(byte[] dest, ReadOnlySpan<byte> src, int size)
    {
        int n = Math.Min(src.Length, size - 1);
        src[..n].CopyTo(dest);
        dest[n] = 0;
    }

    // ===== t6mp 004c7ef0: the view placement of a local client (cgame side) =====
    LuiCodScreenPlacement View(int localClientNum) => ScrPlace_GetView(localClientNum);

    Dvar? Dv(ReadOnlySpan<byte> name) => Dvars.Current.Dvar_FindVar(name);

    float DvarFloat(ReadOnlySpan<byte> name) =>
        Dvars.Dvar_GetFloat(Dv(name) ?? throw new InvalidOperationException($"dvar {Encoding.Latin1.GetString(name)} is not registered"));

    // ---------------------------------------------------------------------------------------------------------------
    // Timers (t6mp 007a4390 / 007a4460: eax = the hud elem, ecx = timeNow; the string is va()'s buffer)
    // ---------------------------------------------------------------------------------------------------------------

    // The elapsed / remaining milliseconds the timer types count (type - 9 jump table at 007a4448 / 007a4530): 9 counts
    // down (+999 rounds up), 10 / 12 / 14 count up, 11 counts down (+99), 13 counts down exactly; any other type 0;
    // a negative count is 0.
    static int TimerMilliseconds(LuiCodHudElem elem, int timeNow)
    {
        int v;
        switch (elem.type)
        {
            case 9: v = elem.time - timeNow + 0x3e7; break;
            case 10:
            case 12:
            case 14: v = timeNow - elem.time; break;
            case 11: v = elem.time - timeNow + 0x63; break;
            case 13: v = elem.time - timeNow; break;
            default: return 0;
        }
        return v < 0 ? 0 : v;
    }

    // ===== t6mp 007a4390: HudElemTimerString(elem, timeNow) (server 004424f0) =====
    // seconds = ms / 1000, hours = seconds / 3600, minutes = (seconds % 3600) / 60: "%02i:%02i:%02i" with hours, else
    // "%i:%02i".
    public static byte[] HudElemTimerString(LuiCodHudElem elem, int timeNow)
    {
        int seconds = TimerMilliseconds(elem, timeNow) / 1000;
        int hours = seconds / 3600;
        int rest = seconds % 3600;
        int minutes = rest / 60;
        int secs = rest - minutes * 60;
        string s = hours != 0 ? $"{hours:D2}:{minutes:D2}:{secs:D2}" : $"{minutes}:{secs:D2}";
        return Encoding.Latin1.GetBytes(s);
    }

    // ===== t6mp 007a4460: HudElemTenthsTimerString(elem, timeNow) (server 004425c0) =====
    // c = ms / 10: hours = c / 360000, minutes = (c / 6000) % 60, seconds = (c / 100) % 60, hundredths = c % 100:
    // "%02i:%02i:%02i.%02i" with hours, else "%02i:%02i.%02i".
    public static byte[] HudElemTenthsTimerString(LuiCodHudElem elem, int timeNow)
    {
        int c = TimerMilliseconds(elem, timeNow) / 10;
        int hours = c / 360000;
        int minutes = c / 6000 % 60;
        int seconds = c / 100 % 60;
        int hundredths = c % 100;
        string s = hours != 0 ? $"{hours:D2}:{minutes:D2}:{seconds:D2}.{hundredths:D2}"
            : $"{minutes:D2}:{seconds:D2}.{hundredths:D2}";
        return Encoding.Latin1.GetBytes(s);
    }

    // ===== t6mp 007a4c20: CopyStringToHudElemString(src, dest) =====
    // A string shorter than 0x100 is copied; a longer one leaves dest untouched.
    static void CopyStringToHudElemString(ReadOnlySpan<byte> src, byte[] dest)
    {
        if (src.Length < 0x100)
        {
            src.CopyTo(dest);
            dest[src.Length] = 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Text translation (t6mp 004066b0: CG_TranslateHudElemMessage(lcn, message, "hudelem string", dest); 007a42f0:
    // SafeTranslateHudElemString(lcn, text index, dest))
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 007a42f0: SafeTranslateHudElemString(localClientNum, textIndex, dest) (server 004423d0) =====
    // A zero index does nothing; else configstring 0x1e8 + index is translated with "hudelem string".
    void SafeTranslateHudElemString(int localClientNum, int textIndex, byte[] dest)
    {
        if (textIndex == 0)
            return;
        CG_TranslateHudElemMessage(localClientNum, engine_.gameState.Get(0x1e8 + textIndex), dest);
    }

    // ===== t6mp 004066b0: CG_TranslateHudElemMessage(localClientNum, message, "hudelem string", hudElemString) =====
    // The message localized (SEH_LocalizeTextMessage 0047a240, type "hudelem string", errType 0); a result of 0x100 bytes
    // or more is dropped (dest untouched); else it is copied to dest and every "[{directive}]" replaced by
    // GetHudelemDirective's text (ReplaceDirective: the replacement must keep the string under 0x400 bytes).
    void CG_TranslateHudElemMessage(int localClientNum, ReadOnlySpan<byte> message, byte[] dest) =>
        CG_TranslateMessage(localClientNum, message, "hudelem string"u8, dest);

    // The same function with the caller's message type name (the server command handlers pass "announcement message",
    // "game message", "bold game message"); dest is the caller's buffer.
    internal void CG_TranslateMessage(int localClientNum, ReadOnlySpan<byte> message, ReadOnlySpan<byte> typeName, byte[] dest)
    {
        LuiCStr localized = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(message), typeName, 0);
        ReadOnlySpan<byte> text = localized.IsNull ? default : localized.Bytes;
        if (!localized.IsNull && text.Length + 1 > 0x100)
            return;
        var work = new List<byte>(text.ToArray());
        int searchFrom = 0;
        while (true)
        {
            int start = IndexOf(work, "[{"u8, searchFrom);
            if (start < 0)
                break;
            int end = IndexOf(work, "}]"u8, start);
            if (end < 0)
                break;
            int directiveLength = end - start - 2;
            if (directiveLength == 0)
                break;
            byte[] directive = work.GetRange(start + 2, directiveLength).ToArray();
            byte[] replacement = GetHudelemDirective(localClientNum, directive);
            int total = work.Count - directiveLength - 4 + replacement.Length;
            if (total + 1 > 0x400)
                break;
            work.RemoveRange(start, directiveLength + 4);
            work.InsertRange(start, replacement);
            searchFrom = start + replacement.Length;
        }
        // The copy into dest is the 0x100-byte string the first copy produced; the replaced text is written over it
        // (ReplaceDirective writes into the caller's buffer up to 0x400 bytes in retail: dest is the 0x100-byte
        // hudElemText, so a longer replacement is the retail overrun and a loud trap here).
        if (work.Count + 1 > dest.Length)
            throw new HksTrapException(0x004066b0, "CG_TranslateHudElemMessage: a directive made the text longer than the caller's buffer (retail overruns it)");
        work.CopyTo(dest);
        dest[work.Count] = 0;
    }

    static int IndexOf(List<byte> list, ReadOnlySpan<byte> pattern, int from)
    {
        for (int i = from; i + pattern.Length <= list.Count; ++i)
        {
            bool match = true;
            for (int j = 0; j < pattern.Length && match; ++j)
                match = list[i + j] == pattern[j];
            if (match)
                return i;
        }
        return -1;
    }

    // ===== t6mp 007a41c0: GetHudelemDirective(edi = lcn, esi = out[0x100], directive, 0, 0, 0, 0) (server 004420e0) =====
    // The text a "[{directive}]" becomes, in retail's order:
    //   1. UI_GetSticksTranslatedString (004e8680): the stick / movement directives;
    //   2. UI_GetKeyBindingLocalizedString (00497250)(lcn, directive, out, 0, 0, 0, 0, 1, 0, 1): the keys bound to the
    //      command, then UI_FilterStringForButtonAnimation(out, 0x100) (005f68a0);
    //   3. ParseDirective (007a4150): "name:argument"; "FAKE_INTRO_SECONDS" is the countdown second (007a40e0);
    //   4. "gocrouch": the binding of "togglecrouch", else of "+movedown" (each filtered as in 2);
    //   5. "%s(%s)" of the translated KEY_UNBOUND and the directive.
    internal byte[] GetHudelemDirective(int localClientNum, ReadOnlySpan<byte> directive)
    {
        byte[] result = new byte[0x100];
        LuiCStr command = LuiCStr.Copy(directive);
        if (UI_GetSticksTranslatedString(localClientNum, directive, result))
            return Terminated(result);
        if (LuiCodSeam.UI_GetKeyBindingLocalizedString_t6(localClientNum, command, result, 0, false, false, false, true, false, true) != 0)
        {
            LuiCodSeam.UI_FilterStringForButtonAnimation(result, 0x100);
            return Terminated(result);
        }
        ParseDirective(directive, out byte[] name, out byte[] argument);
        if (LuiCodSeam.I_stricmp(name, "FAKE_INTRO_SECONDS"u8) == 0)
        {
            DirectiveFakeIntroSeconds(argument, result);
            return Terminated(result);
        }
        if (LuiCodSeam.I_stricmp(name, "gocrouch"u8) == 0)
        {
            foreach (byte[] crouch in (byte[][])["togglecrouch"u8.ToArray(), "+movedown"u8.ToArray()])
            {
                if (LuiCodSeam.UI_GetKeyBindingLocalizedString_t6(localClientNum, LuiCStr.Copy(crouch), result, 0, false, false, false,
                        true, false, true) == 0)
                    continue;
                LuiCodSeam.UI_FilterStringForButtonAnimation(result, 0x100);
                return Terminated(result);
            }
        }
        LuiCodSeam.Com_sprintf(result, 0x100, "%s(%s)"u8,
            HksPrintfArg.Str(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("KEY_UNBOUND"u8)).Bytes), HksPrintfArg.Str(directive));
        return Terminated(result);
    }

    static byte[] Terminated(byte[] buffer)
    {
        int end = Array.IndexOf(buffer, (byte)0);
        return end < 0 ? buffer : buffer[..end];
    }

    // ===== t6mp 007a4150: ParseDirective(directive, name, argument): split at the first ':' (strstr); without one the
    //      name is the directive (0x100) and the argument empty =====
    static void ParseDirective(ReadOnlySpan<byte> directive, out byte[] name, out byte[] argument)
    {
        int colon = directive.IndexOf((byte)':');
        if (colon < 0)
        {
            name = directive[..Math.Min(directive.Length, 0xff)].ToArray();
            argument = [];
            return;
        }
        name = directive[..colon].ToArray();
        ReadOnlySpan<byte> rest = directive[(colon + 1)..];
        argument = rest[..Math.Min(rest.Length, 0xff)].ToArray();
    }

    // ===== t6mp 007a40e0: DirectiveFakeIntroSeconds(ecx = argument, out): sscanf "%d" (0 when it does not parse); outside
    //      0..40 it is 0; plus cg.time / 1000; Com_sprintf(out, 4, "%02d") =====
    void DirectiveFakeIntroSeconds(ReadOnlySpan<byte> argument, byte[] result)
    {
        int seconds = CRuntime.Atoi(argument);
        if (seconds < 0 || seconds > 0x28)
            seconds = 0;
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x007a410d, "DirectiveFakeIntroSeconds: cgArray is NULL");
        seconds += cg.time / 1000;
        LuiCodSeam.Com_sprintf(result, 4, "%02d"u8, seconds);
    }

    // ===== t6mp 004e8680: UI_GetSticksTranslatedString(lcn, directive, out) (server 006cb4c0) =====
    // The directives whose text depends on the input device (Com_LocalClient_LastInput_Get == 0, 00423bd0: the gamepad)
    // and, on the gamepad, on the sticks layout (GamerProfile_GetInt(PROFILE_GPAD_STICKS_CONFIG 0xc, controller), 00521080).
    // False for any other directive, and for the four movement commands on the keyboard (they are ordinary bindings).
    bool UI_GetSticksTranslatedString(int localClientNum, ReadOnlySpan<byte> directive, byte[] result)
    {
        int sticks = engine_.GamerProfile.GamerProfile_GetInt(0xc, LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum));
        bool gamepad = LuiCodSeam.Com_LocalClient_LastInput_Get(localClientNum) == 0;
        bool Is(ReadOnlySpan<byte> name, ReadOnlySpan<byte> d) => LuiCodSeam.I_stricmp(d, name) == 0;
        byte[] Key(ReadOnlySpan<byte> command)
        {
            byte[] keys = new byte[0x100];
            LuiCodSeam.UI_GetKeyBindingLocalizedString_t6(localClientNum, LuiCStr.Copy(command), keys, 0, false, false, false, true,
                false, true);
            return Terminated(keys);
        }
        bool Raw(ReadOnlySpan<byte> text)
        {
            LuiCodSeam.I_strncpyz(result, LuiCStr.Copy(text), 0x100);
            return true;
        }
        bool Translated(ReadOnlySpan<byte> reference) =>
            Raw(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(reference)).Bytes);

        if (Is("+movestick"u8, directive))
        {
            if (!gamepad)
                return Raw(LuiCodSeam.va("%s,%s,%s,%s"u8, HksPrintfArg.Str(Key("+forward"u8)), HksPrintfArg.Str(Key("+back"u8)),
                    HksPrintfArg.Str(Key("+moveleft"u8)), HksPrintfArg.Str(Key("+moveright"u8))).Bytes);
            return Translated(sticks is 0 or 2 ? "PLATFORM_LEFT_STICK"u8 : "PLATFORM_RIGHT_STICK"u8);
        }
        if (Is("+strafestick"u8, directive))
        {
            if (!gamepad)
            {
                byte[] left = Key("+moveleft"u8), right = Key("+moveright"u8);
                return Raw(LuiCodSeam.va("%s,%s"u8, HksPrintfArg.Str(left), HksPrintfArg.Str(right)).Bytes);
            }
            return Translated(sticks is 0 or 3 ? "PLATFORM_LEFT_STICK"u8 : "PLATFORM_RIGHT_STICK"u8);
        }
        if (Is("+lookstick"u8, directive))
        {
            if (!gamepad)
                return Translated("MENU_MOUSE_LOOK"u8);
            return Translated(sticks is 0 or 2 ? "PLATFORM_RIGHT_STICK"u8 : "PLATFORM_LEFT_STICK"u8);
        }
        // The movement commands: on the gamepad the stick that moves; on the keyboard not a sticks directive.
        if (Is("+moveleft"u8, directive))
            return gamepad && Translated(sticks is 0 or 3 ? "^BBUTTON_LS_ANIM_LEFT^"u8 : "^BBUTTON_RS_ANIM_LEFT^"u8);
        if (Is("+moveright"u8, directive))
            return gamepad && Translated(sticks is 0 or 3 ? "^BBUTTON_LS_ANIM_RIGHT^"u8 : "^BBUTTON_RS_ANIM_RIGHT^"u8);
        if (Is("+forward"u8, directive))
            return gamepad && Translated(sticks is 0 or 3 ? "^BBUTTON_LS_ANIM_UP^"u8 : "^BBUTTON_RS_ANIM_UP^"u8);
        if (Is("+back"u8, directive))
            return gamepad && Translated(sticks is 0 or 3 ? "^BBUTTON_LS_ANIM_DOWN^"u8 : "^BBUTTON_RS_ANIM_DOWN^"u8);
        // The left stick: its animated glyph, or the movement key ("%s" of the binding).
        if (Is("+lsleft"u8, directive))
            return gamepad ? Raw("^BBUTTON_LS_ANIM_LEFT^"u8) : Raw(Key("+moveleft"u8));
        if (Is("+lsright"u8, directive))
            return gamepad ? Raw("^BBUTTON_LS_ANIM_RIGHT^"u8) : Raw(Key("+moveright"u8));
        if (Is("+lsup"u8, directive))
            return gamepad ? Raw("^BBUTTON_LS_ANIM_UP^"u8) : Raw(Key("+forward"u8));
        if (Is("+lsdown"u8, directive))
            return gamepad ? Raw("^BBUTTON_LS_ANIM_DOWN^"u8) : Raw(Key("+back"u8));
        // The right stick: its animated glyph, or the mouse's.
        if (Is("+rsleft"u8, directive))
            return Raw(gamepad ? "^BBUTTON_RS_ANIM_LEFT^"u8 : "^BMOUSE_ANIM_LEFT^"u8);
        if (Is("+rsright"u8, directive))
            return Raw(gamepad ? "^BBUTTON_RS_ANIM_RIGHT^"u8 : "^BMOUSE_ANIM_RIGHT^"u8);
        if (Is("+rsup"u8, directive))
            return Raw(gamepad ? "^BBUTTON_RS_ANIM_UP^"u8 : "^BMOUSE_ANIM_UP^"u8);
        if (Is("+rsdown"u8, directive))
            return Raw(gamepad ? "^BBUTTON_RS_ANIM_DOWN^"u8 : "^BMOUSE_ANIM_DOWN^"u8);
        if (Is("+actionslots"u8, directive))
        {
            if (gamepad)
                return Raw("^BBUTTON_LUI_DPAD_ALL^"u8);
            // 004e8ea6..004e8f4e: slots 1, 2, 4, 3, in that order.
            byte[] one = Key("+actionslot 1"u8), two = Key("+actionslot 2"u8), four = Key("+actionslot 4"u8),
                three = Key("+actionslot 3"u8);
            return Raw(LuiCodSeam.va("%s,%s,%s,%s"u8, HksPrintfArg.Str(one), HksPrintfArg.Str(two), HksPrintfArg.Str(four),
                HksPrintfArg.Str(three)).Bytes);
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Widths and heights
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 007332c0: the font's pixel scale: scale * 48 / pixelHeight (x87, returned in ST0) =====
    float FontPixelScale(uint font, float scale)
    {
        int pixelHeight = Lui.Lui.Assets!.ZoneI32(font + L.Font_s.pixelHeight);
        return (float)((double)scale * 48.0 / (double)pixelHeight);
    }

    // The SSE floor idiom (andps / cmpltss / addss / subss / cmpnless) on a float, then cvttss2si.
    static int FloorToInt(float v) => (int)MathF.Floor(v);

    // ===== t6mp 00434570: UI_TextWidth(lcn, text, maxChars, font, scale) =====
    // floor(R_TextWidth(text) * (scale * 48 / pixelHeight) + 0.5): the x87 scale stored as float, the product and sum
    // single precision.
    int UI_TextWidthScaled(int localClientNum, ReadOnlySpan<byte> text, int maxChars, uint font, float scale)
    {
        float k = FontPixelScale(font, scale);
        int width = Lui.Lui.R_TextWidthLocal_desc(localClientNum, text, maxChars, font);
        return FloorToInt((float)width * k + 0.5f);
    }

    // ===== t6mp 0089b790: R_FontHeight(font, scale) =====
    // floor(pixelHeight * (scale * 48 / pixelHeight) + 0.5).
    int R_FontHeightScaled(uint font, float scale)
    {
        float k = FontPixelScale(font, scale);
        int pixelHeight = Lui.Lui.Assets!.ZoneI32(font + L.Font_s.pixelHeight);
        return FloorToInt((float)pixelHeight * k + 0.5f);
    }

    // ===== t6mp 007a4320: HudElemStringWidth(lcn, elem, cghe, string) (server 004423f0) =====
    // A waypoint (type 0xf) measures the label (cghe + 0x14) with R_TextWidth, scaled by fontScale / the display pixel
    // aspect (550bb0); every other type measures the string with UI_TextWidth at the font scale, divided by the aspect.
    float HudElemStringWidth(int localClientNum, LuiCodHudElem elem, LuiCodCgHudElem cghe, ReadOnlySpan<byte> str)
    {
        float aspect = engine_.aspectRatioDisplayPixel;
        if (elem.type == 0xf)
        {
            int width = Lui.Lui.R_TextWidthLocal_desc(localClientNum, CStr(cghe.label), 0, cghe.font);
            return (float)((double)(float)((double)width * (double)cghe.fontScale) / (double)aspect);
        }
        int w = UI_TextWidthScaled(localClientNum, str, 0, cghe.font, cghe.fontScale);
        return (float)((double)(float)w / (double)aspect);
    }

    // ===== t6mp 007a4550: HudElemMaterialWidth(scrPlace, elem, cghe) (server 004426b0) =====
    // elem.width in real pixels: scaleVirtualToFull.x when the horizontal alignScreen is FULLSCREEN (0x40), else
    // cg_hudSplitscreenScale * the UI3D x factor * scaleVirtualToReal.x; fontHeight when 0; lerped from fromWidth
    // during scaleOverTime. x87 for the products, SSE for the lerp.
    internal float HudElemMaterialWidth(LuiCodScreenPlacement p, LuiCodHudElem elem, LuiCodCgHudElem cghe)
    {
        float to = MaterialExtent(elem.width, elem.alignScreen & 0xf0, 0x40, p.scaleVirtualToFull.X, p.scaleVirtualToReal.X,
            Ui3dScaleX(), cghe.fontHeight);
        if (elem.scaleTime <= 0)
            return to;
        int elapsed = cghe.timeNow - elem.scaleStartTime;
        if (elapsed >= elem.scaleTime)
            return to;
        float from = MaterialExtent(elem.fromWidth, elem.fromAlignScreen & 0xf0, 0x40, p.scaleVirtualToFull.X,
            p.scaleVirtualToReal.X, Ui3dScaleX(), cghe.fontHeight);
        if (elapsed <= 0)
            return from;
        return (float)elapsed / (float)elem.scaleTime * (to - from) + from;
    }

    // ===== t6mp 007a4680: HudElemMaterialHeight(scrPlace, elem, cghe) (server 00442780) =====
    internal float HudElemMaterialHeight(LuiCodScreenPlacement p, LuiCodHudElem elem, LuiCodCgHudElem cghe)
    {
        float to = MaterialExtent(elem.height, elem.alignScreen & 0xf, 4, p.scaleVirtualToFull.Y, p.scaleVirtualToReal.Y,
            Ui3dScaleY(), cghe.fontHeight);
        if (elem.scaleTime <= 0)
            return to;
        int elapsed = cghe.timeNow - elem.scaleStartTime;
        if (elapsed >= elem.scaleTime)
            return to;
        float from = MaterialExtent(elem.fromHeight, elem.fromAlignScreen & 0xf, 4, p.scaleVirtualToFull.Y,
            p.scaleVirtualToReal.Y, Ui3dScaleY(), cghe.fontHeight);
        if (elapsed <= 0)
            return from;
        return (float)elapsed / (float)elem.scaleTime * (to - from) + from;
    }

    // One of the two extents of the material helpers: 0 is the font height; the FULLSCREEN alignment multiplies by the
    // full-screen scale then the UI3D factor (x87: fild, fmul, fmulp, one rounding at the store); else size * cg_hudSplitscreenScale
    // is stored as a float (fstp), then multiplied by the UI3D factor and the virtual-to-real scale in x87.
    float MaterialExtent(short size, int alignBits, int fullscreenBits, float full, float virtualToReal, float ui3d,
        float fontHeight)
    {
        if (size == 0)
            return fontHeight;
        if (alignBits == fullscreenBits)
            return (float)((double)size * (double)full * (double)ui3d);
        float scaled = (float)((double)size * (double)cg_hudSplitscreenScale);
        return (float)((double)ui3d * (double)scaled * (double)virtualToReal);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Position (t6mp 007a47b0, 007a4840, 007a4a30)
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 007a47b0: GetHudElemOrg(scrPlace, x, y, width, height, &orgX, &orgY; eax = alignScreen, ecx = alignOrg)
    //      (server 004428e0) =====
    // x: ScrPlace_ApplyX(cg_hudSplitscreenScale * x, alignScreen >> 4 & 0xf) - alignScale[alignOrg >> 2 & 3] * width;
    // y the same with the low nibble and alignOrg & 3. The subtraction is x87 (the ScrPlace return is ST0): double,
    // rounded when stored.
    internal void GetHudElemOrg(LuiCodScreenPlacement p, int alignOrg, int alignScreen, float x, float y, float width, float height,
        out float orgX, out float orgY)
    {
        float ax = ScrPlace_ApplyX(p, cg_hudSplitscreenScale * x, alignScreen >> 4 & 0xf);
        orgX = (float)((double)ax - (double)s_alignScale[alignOrg >> 2 & 3] * (double)width);
        float ay = ScrPlace_ApplyY(p, cg_hudSplitscreenScale * y, alignScreen & 0xf);
        orgY = (float)((double)ay - (double)s_alignScale[alignOrg & 3] * (double)height);
    }

    // ===== t6mp 007a4a30: OffsetHudElemY(elem, cghe, offsetY) (server 00442d30) =====
    // cghe.y - alignScale[alignOrg & 3] * offsetY, lerped from the fromAlignOrg position while a moveOverTime runs
    // ((from - to) * t + from).
    internal static float OffsetHudElemY(LuiCodHudElem elem, LuiCodCgHudElem cghe, float offsetY)
    {
        short moveTime = elem.moveTime;
        if (moveTime > 0)
        {
            int elapsed = cghe.timeNow - elem.moveStartTime;
            float t = 0.0f;
            if (elapsed <= 0 || (elapsed < moveTime && (t = (float)elapsed / (float)moveTime) != 1.0f))
            {
                float from = cghe.y - s_alignScale[elem.fromAlignOrg & 3] * offsetY;
                float to = cghe.y - s_alignScale[elem.alignOrg & 3] * offsetY;
                return (from - to) * t + from;
            }
        }
        return cghe.y - s_alignScale[elem.alignOrg & 3] * offsetY;
    }

    // ===== t6mp 007a4840: SetHudElemPos(scrPlace, elem, cghe) (server 00442b40) =====
    // Without a moveOverTime (or past it) the origin of the elem's alignment; during it the lerp from the origin of the
    // from-alignment. At rest (no font scale change in progress) the result is rounded to a whole pixel
    // (x87 fld / fadd 2^-30 / fistp).
    internal void SetHudElemPos(LuiCodScreenPlacement p, LuiCodHudElem elem, LuiCodCgHudElem cghe)
    {
        float t = 0.0f;
        bool moving = false;
        short moveTime = elem.moveTime;
        if (moveTime > 0)
        {
            int elapsed = cghe.timeNow - elem.moveStartTime;
            if (elapsed <= 0)
            {
                moving = true;
            }
            else if (elapsed < moveTime)
            {
                t = (float)elapsed / (float)moveTime;
                moving = t != 1.0f;
            }
        }
        if (!moving)
        {
            GetHudElemOrg(p, elem.alignOrg, elem.alignScreen, elem.x, elem.y, cghe.width, cghe.height, out cghe.x, out cghe.y);
            short fontScaleTime = elem.fontScaleTime;
            if (fontScaleTime <= 0 || fontScaleTime <= cghe.timeNow - elem.fontScaleStartTime)
            {
                cghe.x = RoundWithBias(cghe.x);
                cghe.y = RoundWithBias(cghe.y);
            }
            return;
        }
        GetHudElemOrg(p, elem.fromAlignOrg, elem.fromAlignScreen, elem.fromX, elem.fromY, cghe.width, cghe.height,
            out float fromX, out float fromY);
        GetHudElemOrg(p, elem.alignOrg, elem.alignScreen, elem.x, elem.y, cghe.width, cghe.height, out float toX, out float toY);
        cghe.x = (toX - fromX) * t + fromX;
        cghe.y = (toY - fromY) * t + fromY;
    }

    // ===== t6mp 007a50c0: HudElemColorToVec4(color bytes, out) (server 004433f0) =====
    // Each byte times 1/255 (00bd2b2c); while the game is paused (cl_paused) the colour (not the alpha) is dimmed by the
    // hudElemPausedBrightness dvar.
    internal Vector4 HudElemColorToVec4(uint rgba)
    {
        const float k = 0.003921568859368563f;
        var v = new Vector4((float)(rgba & 0xff) * k, (float)(rgba >> 8 & 0xff) * k, (float)(rgba >> 16 & 0xff) * k,
            (float)(rgba >> 24 & 0xff) * k);
        if (Dvars.Dvar_GetInt(Dv("cl_paused"u8) ?? throw new InvalidOperationException("cl_paused is not registered")) != 0)
        {
            float b = DvarFloat("hudElemPausedBrightness"u8);
            v.X = v.X * b;
            v.Y = v.Y * b;
            v.Z = v.Z * b;
        }
        return v;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Fonts (t6mp 00533c20: UI_GetFontHandle(scrPlace, fontEnum, scale); 004ae590: the default font for a scale)
    // ---------------------------------------------------------------------------------------------------------------

    // The globals UI font registration fills (0089b580): "fonts/%d/%s" with r_fontResolution, names bigfont .. distfont.
    uint UiFont(string name)
    {
        int resolution = Dvars.Dvar_GetInt(Dv("r_fontResolution"u8) ?? throw new InvalidOperationException("r_fontResolution is not registered"));
        byte[] path = Encoding.Latin1.GetBytes($"fonts/{resolution}/{name}");
        return Lui.Lui.Assets!.FindFont(path);
    }

    // ===== t6mp 00533c20: UI_GetFontHandle(scrPlace, fontEnum, scale) =====
    // 2 -> bigfont (02959384), 3 -> smallfont (02959388), 1 -> normalfont (02959394), 5 -> consoleFont (0295938c),
    // 6 -> extrabigfont (02959398), 7 -> extrasmallfont (0295939c), 8 -> distfont (029593a0). The others scale first:
    // s = ScrPlace's 00 54d160 = (cg_hudSplitscreenScale * scale) * G * UI3D y factor * scaleVirtualToReal.y (x87),
    // then font 4 picks smallfont when ui_smallFont >= s, else (no ui_bigFont, or s < ui_bigFont) normalfont, else
    // boldfont (02959390); any other value takes the default pick of 004ae590.
    internal uint UI_GetFontHandle(LuiCodScreenPlacement p, int fontEnum, float scale) => UiFont(UI_GetFontName(p, fontEnum, scale));

    // The font name UI_GetFontHandle's choice registered (the UI font globals 02959384.. hold R_RegisterFont of these).
    internal string UI_GetFontName(LuiCodScreenPlacement p, int fontEnum, float scale)
    {
        switch (fontEnum)
        {
            case 2: return "bigfont";
            case 3: return "smallfont";
            case 1: return "normalfont";
            case 5: return "consoleFont";
            case 6: return "extrabigfont";
            case 7: return "extrasmallfont";
            case 8: return "distfont";
        }
        float arg = cg_hudSplitscreenScale * scale;
        float s = (float)((double)(float)((double)Ui3dScaleY() * (double)(float)((double)cg_hudSplitscreenScale * (double)arg))
            * (double)p.scaleVirtualToReal.Y);
        if (fontEnum == 4)
        {
            if (DvarFloat("ui_smallFont"u8) >= s)
                return "smallfont";
            if (s < DvarFloat("ui_bigFont"u8))
                return "normalfont";
            return "boldfont";
        }
        // ===== t6mp 004ae590: the default font for scale s (ui_smallFont / ui_bigFont; the third dvar pointer
        // 0294e18c is never registered: NULL) =====
        if (DvarFloat("ui_smallFont"u8) >= s)
            return "smallfont";
        if (s >= DvarFloat("ui_bigFont"u8))
            return "bigfont";
        return "normalfont";
    }

    // ---------------------------------------------------------------------------------------------------------------
    // ConsolidateHudElemText and GetHudElemInfo
    // ---------------------------------------------------------------------------------------------------------------

    // ===== t6mp 007a4ae0: ConsolidateHudElemText(lcn, elem, cghe; eax = the 0x100-byte scratch) (server 00442de0) =====
    // The label with its "&&1" replaced by the text (the text is appended at the marker; a label without the marker is
    // followed by the text), under 0xff characters, becomes the text; the label is emptied and its width zero. Retail
    // then measures the new text (the result is dead: GetHudElemInfo measures again).
    void ConsolidateHudElemText(int localClientNum, LuiCodHudElem elem, LuiCodCgHudElem cghe)
    {
        var scratch = new byte[0x100];
        int count = 0, index = 0;
        byte[] label = cghe.label;
        while (true)
        {
            byte c = label[index];
            if (c == 0)
                break;
            if (c == 0x26 && label[index + 1] == 0x26 && label[index + 2] == 0x31)
            {
                index += 3;
                break;
            }
            scratch[count++] = c;
            ++index;
            if (count >= 0xff)
                break;
        }
        if (count < 0xff)
        {
            int t = 0;
            while (cghe.text[t] != 0)
            {
                scratch[count++] = cghe.text[t++];
                if (count >= 0xff)
                    break;
            }
            if (cghe.text[t] == 0)
            {
                while (count < 0xff && label[index] != 0)
                    scratch[count++] = label[index++];
            }
        }
        scratch[count] = 0;
        Array.Copy(scratch, cghe.text, 0x100);
        if (elem.type == 0xf)
        {
            int width = Lui.Lui.R_TextWidthLocal_desc(localClientNum, CStr(cghe.label), 0, cghe.font);
            cghe.textWidth = (float)((double)(float)((double)width * (double)cghe.fontScale) / (double)engine_.aspectRatioDisplayPixel);
        }
        else
        {
            int w = UI_TextWidthScaled(localClientNum, CStr(cghe.text), 0, cghe.font, cghe.fontScale);
            cghe.textWidth = (float)((double)(float)w / (double)engine_.aspectRatioDisplayPixel);
        }
        cghe.label[0] = 0;
        cghe.labelWidth = 0.0f;
    }

    // ===== t6mp 007a4c60: GetHudElemInfo(localClientNum, elem, cghe, scratch) (server 00442ee0) =====
    // cghe.timeNow is set by the caller (DrawSingleHudElem2d).
    public void GetHudElemInfo(int localClientNum, LuiCodHudElem elem, LuiCodCgHudElem cghe)
    {
        LuiCodScreenPlacement p = View(localClientNum);
        // The font: the script's font index (+0x71) -> the UI font enum and the base scale.
        int fontEnum;
        float baseScale = 0.25f;
        switch (elem.font)
        {
            case 1: fontEnum = 4; baseScale = 0.5f; break;
            case 2: fontEnum = 5; baseScale = 0.3333333432674408f; break;
            case 3: fontEnum = 1; break;
            case 4: fontEnum = 2; break;
            case 5: fontEnum = 3; break;
            case 6: fontEnum = 6; break;
            case 7: fontEnum = 7; break;
            default: fontEnum = 0; break;
        }
        float lerped = LuiCodBgHudElem.BG_LerpHudFontScale(elem, cghe.timeNow);
        float stage = (float)((double)lerped * (double)baseScale * (double)cg_hudSplitscreenScale);
        float x87 = (float)((double)Ui3dScaleY() * (double)stage);
        cghe.fontScale = p.scaleVirtualToReal.Y * x87;
        cghe.font = UI_GetFontHandle(p, fontEnum, cghe.fontScale);
        cghe.fontHeight = R_FontHeightScaled(cghe.font, cghe.fontScale);
        cghe.label[0] = 0;
        if (elem.label != 0)
            CG_TranslateHudElemMessage(localClientNum, engine_.gameState.Get(0x1e8 + elem.label), cghe.label);
        cghe.text[0] = 0;
        switch (elem.type)
        {
            case 1:
                SafeTranslateHudElemString(localClientNum, elem.text, cghe.text);
                break;
            case 2:
            case 7:
            {
                LuiCodSeam.Com_sprintf(cghe.text, 0x100, "%g"u8, (double)elem.value);
                break;
            }
            case 3:
            {
                int index = RoundWithBias(elem.value);
                var cg = engine_.cgArray ?? throw new HksTrapException(0x007a4db8, "hud elem player name: cgArray is NULL");
                if (index >= 0 && index < Dvars.Dvar_GetInt(Dv("com_maxclients"u8)!))
                    StrnCpyZ(cghe.text, DisplayName(cg.clientinfo[index]), 0x100);
                break;
            }
            case 4:
                StrnCpyZ(cghe.text, engine_.gameState.Get(0x13), 0x100);
                break;
            case 5:
                StrnCpyZ(cghe.text, engine_.gameState.Get(0x14), 0x100);
                break;
            case 9:
            case 10:
                CopyStringToHudElemString(HudElemTimerString(elem, cghe.timeNow), cghe.text);
                break;
            case 11:
            case 12:
                CopyStringToHudElemString(HudElemTenthsTimerString(elem, cghe.timeNow), cghe.text);
                break;
        }
        if (cghe.label[0] != 0 && cghe.text[0] != 0)
            ConsolidateHudElemText(localClientNum, elem, cghe);
        cghe.labelWidth = cghe.label[0] != 0 ? HudElemStringWidth(localClientNum, elem, cghe, CStr(cghe.label)) : 0.0f;
        cghe.textWidth = cghe.text[0] != 0 ? HudElemStringWidth(localClientNum, elem, cghe, CStr(cghe.text)) : 0.0f;
        // The width of the elem by type (007a4f36..007a4f97).
        switch (elem.type)
        {
            case 1: case 2: case 3: case 4: case 5: case 7: case 9: case 10: case 11: case 12:
                cghe.width = cghe.textWidth + cghe.labelWidth;
                break;
            case 8:
            case 13:
            case 14:
                cghe.width = HudElemMaterialWidth(p, elem, cghe) + cghe.labelWidth;
                break;
            case 15:
            case 16:
                cghe.width = elem.width;
                break;
            default:
                cghe.width = 0.0f;
                break;
        }
        // The height (007a4f9c..007a5004): the font height for text, the material height for material / clock types, the
        // elem's own height for waypoints / perks, raised to the font height; 0 for the rest.
        float height;
        bool raise = true;
        switch (elem.type)
        {
            case 1: case 2: case 3: case 4: case 5: case 7: case 9: case 10: case 11: case 12:
                height = cghe.fontHeight;
                break;
            case 8:
            case 13:
            case 14:
                height = HudElemMaterialHeight(p, elem, cghe);
                break;
            case 15:
            case 16:
                height = elem.height;
                break;
            default:
                height = 0.0f;
                raise = false;
                break;
        }
        if (raise && cghe.fontHeight > height)
            height = cghe.fontHeight;
        cghe.height = height;
        SetHudElemPos(p, elem, cghe);
    }

    // ===== t6mp 00639a60 -> 0051d320: BG_DisplayName(clientInfo, 3) =====
    // "[clan]name" when the clan abbreviation is not empty, else the name.
    static byte[] DisplayName(LuiCodClientInfo info)
    {
        byte[] name = info.name;
        byte[] clan = info.clanAbbrev;
        if (clan.Length == 0 || clan[0] == 0)
            return name;
        var s = new List<byte> { (byte)'[' };
        s.AddRange(clan.TakeWhile(b => b != 0));
        s.Add((byte)']');
        s.AddRange(name.TakeWhile(b => b != 0));
        return [.. s];
    }
}
