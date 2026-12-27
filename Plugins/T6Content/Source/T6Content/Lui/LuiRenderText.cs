using T6.Content.Hks;
using T6.Content.Loader;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// LUI text (retail t6mp LUI_CoD.obj / LUI.obj and the engine text helpers it calls): the token reader, the inline icon
// quads, LUI_Interface_DrawText (glyph quads built from Font_s) and R_TextWidth. C# transcription of the BlackOps2
// reconstruction's modules/lui_pc/lui_render.cpp (unit S7-RENDER, the "Text" half) plus the engine bodies it links
// (the recovered engine sources gfx_d3d_r_font.obj, stringed_hooks.obj; t6mp addresses verified in the t6mp image
// where the banner says so).
//
// Strings: a `const char *` arrives as a ReadOnlySpan<byte> (Lui.cs convention; NULL = default). The C code walks it
// with pointers and, for ^B names and multi-byte letters, reads a few bytes past a terminator; the port copies the
// text into a zero-padded buffer (LUI_TextBuffer) and walks it with an index, so every pointer step is the same step.
// ============================================================================

internal static partial class Lui
{
    /// <summary>Diagnostics, NOT RETAIL: when set, the text of every LUI_DrawText_desc call is appended (the tests list
    /// what a frame shows; the render walk draws every visible text element each frame).</summary>
    public static List<string>? DebugDrawnTexts;

    /// <summary>t6mp 03426378: LUI_CoD_iconName_desc, 00687330's ^B / ^H / ^I name buffer (0x40 bytes). It lives in the
    /// LUI_CoD .bss block the LuiCod layer maps; a 64-character ^B name puts its terminator on 034263b8, the first
    /// byte of the next block, exactly as retail does.</summary>
    public const uint T6_LUI_CoD_iconName_desc = 0x03426378;

    /// <summary>Bytes of zero padding after a copied text (covers every read past the terminator: a ^B name scans at
    /// most 64 bytes, a UTF-8 letter reads 2 more).</summary>
    const int LUI_TextPadding = 0x100;

    /// <summary>The text copied into a zero-padded buffer (NUL-terminated); NULL is a loud trap (retail
    /// dereferences it).</summary>
    static byte[] LUI_TextBuffer(ReadOnlySpan<byte> text, uint trapAddress)
    {
        if (IsNull(text))
            throw new HksTrapException(trapAddress, "NULL text dereferenced (retail faults)");
        var buffer = new byte[text.Length + 1 + LUI_TextPadding];
        text.CopyTo(buffer);
        return buffer;
    }

    // =========================================================================================================
    // Engine text helpers
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // engine 006a19d0: SEH_DecodeLetter (UTF-8: 110xxxxx 10xxxxxx -> 2 bytes, 1110xxxx 10xxxxxx 10xxxxxx -> 3 bytes,
    // anything else one byte; continuation bytes are not validated).
    // ---------------------------------------------------------------------------------------------------------
    public static uint SEH_DecodeLetter(byte firstChar, byte secondChar, byte thirdChar, out int usedCount)
    {
        uint c = firstChar;
        if ((sbyte)firstChar < 0)
        {
            if ((firstChar & 0xe0) == 0xc0)
            {
                usedCount = 2;
                return (uint)(secondChar & 0x3f) | (c & 0x1f) << 6;
            }
            if ((firstChar & 0xf0) == 0xe0)
            {
                usedCount = 3;
                return ((uint)(secondChar & 0x3f) | (c & 0xf) << 6) << 6 | (uint)(thirdChar & 0x3f);
            }
        }
        usedCount = 1;
        return c;
    }

    // engine 006a1a30 (t6mp 0046dfd0, the callee of 00687330): SEH_ReadCharFromString (decode, advance the cursor).
    public static uint SEH_ReadCharFromString(byte[] s, ref int cursor)
    {
        uint letter = SEH_DecodeLetter(s[cursor], s[cursor + 1], s[cursor + 2], out int used);
        cursor += used;
        return letter;
    }

    // ---------------------------------------------------------------------------------------------------------
    // engine 006a0970: SEH_GetCurrentLanguage (loc_language by type: INT / ENUM integer, BOOL enabled, FLOAT
    // truncated, else atoi; 0 with a warning before the dvar exists).
    // ---------------------------------------------------------------------------------------------------------
    public static int SEH_GetCurrentLanguage()
    {
        var dvar = LuiCod.Dvars.Current.loc_language;
        if (dvar == null)
            return 0;
        return dvar.Type switch
        {
            LuiCod.DvarType.Int or LuiCod.DvarType.Enum => dvar.Current.Integer,
            LuiCod.DvarType.Bool => dvar.Current.Enabled ? 1 : 0,
            LuiCod.DvarType.Float => (int)dvar.Current.Value,
            _ => throw new HksTrapException(0x006a0970, "loc_language is a string dvar (atoi path not reached by LUI)"),
        };
    }

    /// <summary>
    /// t6mp 00c6e870: g_color_table, the eight colours of ^0..^7 (read from the t6mp image: black, (1, .2, .2),
    /// green, (1, 1, .5), blue, cyan, (1, .36, 1), white; alpha 1).
    /// </summary>
    static readonly float[] g_color_table =
    [
        0.0f, 0.0f, 0.0f, 1.0f,
        1.0f, 0.2f, 0.2f, 1.0f,
        0.0f, 1.0f, 0.0f, 1.0f,
        1.0f, 1.0f, 0.5f, 1.0f,
        0.0f, 0.0f, 1.0f, 1.0f,
        0.0f, 1.0f, 1.0f, 1.0f,
        1.0f, 0.36f, 1.0f, 1.0f,
        1.0f, 1.0f, 1.0f, 1.0f,
    ];

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004ffef0: CL_LookupColor (disassembled from the t6mp image). ColorIndex (004017c0: c - '0' when below 10,
    // else 7); an index below 8 reads g_color_table; '8' reads color_allies (011a9e40), '9' color_axis (011a4e30);
    // any other character 1.0 in all four channels (00c6bca8).
    // ---------------------------------------------------------------------------------------------------------
    public static void CL_LookupColor(byte c, Span<float> color)
    {
        byte index = (byte)(c - 0x30);
        uint i = index < 10 ? index : 7u;
        if (i < 8)
        {
            g_color_table.AsSpan((int)i * 4, 4).CopyTo(color);
            return;
        }
        if (c == (byte)'8' || c == (byte)'9')
        {
            var v = RequireRenderHost().TeamColor(c == (byte)'8');
            color[0] = v.X;
            color[1] = v.Y;
            color[2] = v.Z;
            color[3] = v.W;
            return;
        }
        color[0] = 1.0f;
        color[1] = 1.0f;
        color[2] = 1.0f;
        color[3] = 1.0f;
    }

    // ---- Font_s (zone memory, loader layouts) ---------------------------------------------------------------------

    static int Font_PixelHeight(uint font) => RequireAssets().ZoneI32(font + L.Font_s.pixelHeight);

    static uint Font_Material(uint font) => RequireAssets().ZoneU32(font + L.Font_s.material);

    /// <summary>Material.info.gameFlags (+4).</summary>
    public static uint LUI_Material_GameFlags(uint material) =>
        RequireAssets().ZoneU32(material + L.Material.info + L.MaterialInfo.gameFlags);

    // ---------------------------------------------------------------------------------------------------------
    // engine 008a03b0: R_GetCharacterGlyph (glyphs[0..95] are 32..127 directly; else a binary search of the rest by
    // letter; glyphs[14] when absent). Returns the Glyph's zone address.
    // ---------------------------------------------------------------------------------------------------------
    public static uint R_GetCharacterGlyph(uint font, uint letter)
    {
        var a = RequireAssets();
        uint glyphs = a.ZoneU32(font + L.Font_s.glyphs);
        if (letter - 0x20 < 0x60)
            return glyphs + (letter - 0x20) * L.Glyph.Size;
        int high = a.ZoneI32(font + L.Font_s.glyphCount) - 1;
        int low = 0x60;
        if (0x5f < high)
        {
            do
            {
                int middle = (low + high) / 2;
                uint current = a.ZoneU16(glyphs + (uint)(middle * L.Glyph.Size) + L.Glyph.letter);
                if (current == letter)
                    return glyphs + (uint)(middle * L.Glyph.Size);
                if (current < letter)
                    low = middle + 1;
                else
                    high = middle - 1;
            } while (low <= high);
        }
        return glyphs + 0xe * L.Glyph.Size;
    }

    // ---------------------------------------------------------------------------------------------------------
    // engine 008a0420: R_GetKerningAmount (binary search of the kerning pairs; the listing's two-branch update,
    // where a first-letter match that does not settle the second letter still falls into the first-letter step).
    // ---------------------------------------------------------------------------------------------------------
    public static int R_GetKerningAmount(uint font, int previousLetter, int letter)
    {
        var a = RequireAssets();
        int high = a.ZoneI32(font + L.Font_s.kerningPairsCount);
        int low = 0;
        if (-1 < high)
        {
            uint pairs = a.ZoneU32(font + L.Font_s.kerningPairs);
            do
            {
                int middle = (low + high) / 2;
                uint pair = pairs + (uint)(middle * L.KerningPairs.Size);
                int first = a.ZoneU16(pair + L.KerningPairs.wFirst);
                int second = a.ZoneU16(pair + L.KerningPairs.wSecond);
                if (first == previousLetter)
                {
                    if (second == letter)
                        return a.ZoneI32(pair + L.KerningPairs.iKernAmount);
                    if (second < letter)
                        low = middle + 1;
                    else
                        high = middle - 1;
                }
                if (first < previousLetter)
                    low = middle + 1;
                else
                    high = middle - 1;
            } while (low <= high);
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // engine 008a04a0 (t6mp 007332e0): GetButtonProperties. The name after "^B" (at most 63 characters, up to the
    // closing '^'), buttonCharLength = name length + 2, buttonMaterialWidth = (int)(pixelHeight * width scale) of
    // R_GetFontIconEntryInfo(name, pixelHeight) (x87 product, _ftol2 truncation).
    // ---------------------------------------------------------------------------------------------------------
    static void GetButtonProperties(byte[] s, int text, uint font, out int buttonCharLength, out int buttonMaterialWidth)
    {
        int i = 1;
        while (s[text + i] != (byte)'^' && i < 0x40)
            i++;
        var name = s.AsSpan(text + 1, i - 1);
        buttonCharLength = i + 1;
        int pixelHeight = Font_PixelHeight(font);
        var info = RequireRenderHost().R_GetFontIconEntryInfo(name, pixelHeight);
        buttonMaterialWidth = LUI_ftol2((double)pixelHeight * (double)info.Width);
    }

    // ---------------------------------------------------------------------------------------------------------
    // FontTextMetrics::EscapeWidth (retail FontTextMetrics.cpp:114-120): pixel width of a ^H / ^I inline icon from
    // its encoded width byte: ((sbyte)argument - 0x10) * font->pixelHeight + 0x10, signed divide by 32 truncating
    // toward zero.
    // ---------------------------------------------------------------------------------------------------------
    public static int R_EscapeWidth(byte argument, uint font)
    {
        int scaled = ((sbyte)argument - 0x10) * Font_PixelHeight(font) + 0x10;
        return scaled / 32;
    }

    // ---------------------------------------------------------------------------------------------------------
    // engine 008a0520: R_TextWidth (t6mp 00733360 is the client's 4-argument copy with the unread local client
    // number; checked against the t6mp disassembly: one running maximum instead of the engine's two, same result). The widest line, in font pixels: UTF-8 letters, 0x14 / 0x15
    // skipped, CR / LF start a new line, "^0".."^9" / "^F" skipped, "^C<digit>" and "^L" skipped, "^B<name>^" adds
    // the icon width (GetButtonProperties), "^H"/"^I"<w><h><len><name> adds R_EscapeWidth(w, font) and skips
    // 4 + len bytes, any other '^' is a glyph; maxChars (<= 0 = unlimited) counts glyphs.
    // ---------------------------------------------------------------------------------------------------------
    static int R_TextWidth(byte[] s, int text, int maxChars, uint font)
    {
        int width = 0;
        int lineWidth = 0;
        int widest = 0;
        if (maxChars < 1)
            maxChars = 0x7fffffff;
        int count = 0;
        byte b = s[text];
        for (;;)
        {
            if (b == 0 || maxChars <= count)
                return width;
            uint letter = SEH_DecodeLetter(s[text], s[text + 1], s[text + 2], out int used);
            text += used;
            if (letter != 0x15 && letter != 0x14)
            {
                if (letter == 0xd || letter == 10)
                {
                    lineWidth = 0;
                }
                else if (letter == 0x5e)
                {
                    b = s[text];
                    if (b == 0x5e || (((sbyte)b < '0' || '9' < (sbyte)b) && b != 0x46))
                    {
                        b = s[text];
                        byte b2 = s[text + 1];
                        if (b == 0x43 && b2 != 0x5e && '/' < (sbyte)b2 && (sbyte)b2 < ':')
                        {
                            text += 2;
                        }
                        else if (b == 0x4c)
                        {
                            text += 1;
                        }
                        else if (b == 0x42)
                        {
                            GetButtonProperties(s, text, font, out int charLength, out int materialWidth);
                            lineWidth = lineWidth + materialWidth;
                            text = text + charLength;
                            if (width < lineWidth)
                            {
                                width = lineWidth;
                                widest = lineWidth;
                            }
                        }
                        else if (b == 0x48 || b == 0x49)
                        {
                            int nameLen = (sbyte)s[text + 3];
                            if (nameLen >= 0 && b2 != 0 && s[text + 2] != 0)
                            {
                                lineWidth += R_EscapeWidth(b2, font);
                                if (widest < lineWidth)
                                    widest = lineWidth;
                                if (width < lineWidth)
                                    width = lineWidth;
                                int advance = 4 + nameLen;
                                int skipped = 0;
                                while (skipped < advance && s[text + skipped] != 0)
                                    ++skipped;
                                text += skipped;
                            }
                            else
                            {
                                goto glyph;
                            }
                        }
                        else
                        {
                            goto glyph;
                        }
                    }
                    else
                    {
                        text += 1;
                    }
                    goto next;
                }
                else
                {
                    goto glyph;
                }
                goto next;
            glyph:
                uint g = R_GetCharacterGlyph(font, letter);
                lineWidth = lineWidth + RequireAssets().ZoneU8(g + L.Glyph.dx);
                if (widest < lineWidth)
                    widest = lineWidth;
                count = count + 1;
                width = widest;
            }
        next:
            b = s[text];
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // FontTextMetrics::WrapPosition (retail FontTextMetrics.cpp:184-251): byte offset in text where the current
    // line wraps for maxChars / pixelWidth * (1 / scale), handling ^0..^9/^F color escapes and ^H/^I inline icons
    // via R_EscapeWidth without measuring icon material names as text.
    // ---------------------------------------------------------------------------------------------------------
    public static int R_TextLineWrapPosition(ReadOnlySpan<byte> text, int maxChars, int pixelWidth, uint font, float scale = 1.0f)
    {
        byte[] s = LUI_TextBuffer(text, 0x00733360);
        int breakPos = -1;
        int last = 0;
        int cursor = 0;
        int width = 0;
        if (maxChars < 1)
            maxChars = 0x7fffffff;

        while (s[cursor] != 0)
        {
            uint letter = SEH_DecodeLetter(s[cursor], s[cursor + 1], s[cursor + 2], out int length);
            int next = cursor + length;
            last = cursor;
            if (letter == 0xd)
            {
                width = 0;
            }
            else
            {
                if (letter == 10)
                    return Math.Min(next, text.Length);

                bool drawGlyph = true;
                if (letter == 0x5e)
                {
                    byte escape = s[next];
                    if (escape != 0x5e && ((escape >= (byte)'0' && escape <= (byte)'9') || escape == (byte)'F'))
                    {
                        ++next;
                        drawGlyph = false;
                    }
                    else if (escape == (byte)'H' || escape == (byte)'I')
                    {
                        int nameLen = (sbyte)s[next + 3];
                        if (nameLen >= 0 && s[next + 1] != 0 && s[next + 2] != 0)
                        {
                            if (font != 0)
                                width += R_EscapeWidth(s[next + 1], font);
                            if (cursor != 0)
                                breakPos = cursor;
                            int advance = 4 + nameLen;
                            int skipped = 0;
                            while (skipped < advance && s[next + skipped] != 0)
                                ++skipped;
                            next += skipped;
                            drawGlyph = false;
                        }
                    }
                }
                if (drawGlyph)
                {
                    if (font != 0)
                        width += RequireAssets().ZoneU8(R_GetCharacterGlyph(font, letter) + L.Glyph.dx);
                    if (cursor != 0 && letter < 0x100 && LUI_isspace((int)letter))
                        breakPos = next;
                }

                if (breakPos >= 0 && (float)width * scale > (float)pixelWidth)
                    return Math.Min(breakPos, text.Length);
                if (maxChars < next)
                    return Math.Min(breakPos >= 0 ? breakPos : last, text.Length);
                if ((float)width * scale > (float)pixelWidth)
                    return Math.Min(cursor, text.Length);
            }
            cursor = next;
        }
        if (cursor == maxChars)
            return Math.Min(breakPos >= 0 ? breakPos : last, text.Length);
        return Math.Min(cursor, text.Length);
    }

    // t6mp 00733360: the client's 4-argument R_TextWidth(LocalClientNum_t, text, maxChars, font); the local client
    // number is only passed down to callees that never read it.
    public static int R_TextWidthLocal_desc(int localClientNum, ReadOnlySpan<byte> text, int maxChars, uint font) =>
        R_TextWidth(LUI_TextBuffer(text, 0x00733360), 0, maxChars, font);

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00579430: SEH_ReplaceDirectiveInStringWithBinding (lcn, text, finalString[0x400]). The recovered engine
    // body is truncated in the reference (stringed_hooks.obj: the listing stops after the leading copy). A text
    // without a "[{" directive leaves the text as it is either way (retail copies it unchanged or returns 0; both
    // draw the same bytes), which the port reproduces; a text WITH a directive needs the unrecovered body and the key
    // binding tables: a loud trap.
    // ---------------------------------------------------------------------------------------------------------
    static byte[] SEH_ReplaceDirectiveInStringWithBinding(int localClientNum, byte[] text)
    {
        for (int i = 0; text[i] != 0; ++i)
            if (text[i] == (byte)'[' && text[i + 1] == (byte)'{')
                throw new HksTrapException(0x00579430,
                    "SEH_ReplaceDirectiveInStringWithBinding: a [{binding}] directive (body not recovered)");
        return text;
    }

    // =========================================================================================================
    // The token reader
    // =========================================================================================================

    /// <summary>The optional out-parameters of 00687330 (null pointers in retail when absent).</summary>
    ref struct LuiTokenOut
    {
        public bool WantLetter;
        public uint Letter;
        public float[]? BaseColor;
        public byte[]? Color;          // the 4 GfxColor bytes, or null
        public bool WantIcon;
        public uint IconName;          // set to T6_LUI_CoD_iconName_desc when an icon is read
        public uint IconMaterial;
        public bool WantIconMaterial;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00687330 (descriptive; checked against the t6mp disassembly): reads the next drawable token of a LUI text.
    //   * 0x14 / 0x15 are skipped;
    //   * "^0".."^9" (with a colour to write): "^7" restores the base colour when one is given, any other digit sets
    //     the CL_LookupColor colour keeping the alpha byte;
    //   * "^B<name>^": the name (up to 64 characters) goes to 03426378; with an icon out-pointer the call returns 1
    //     with it set and the letter read at the cursor (the closing '^');
    //   * "^H" / "^I" + 2 size bytes + a length byte + a material name: registers the material, keeps the code and
    //     size bytes as the name, and returns 1 with both set when asked;
    //   * any other "^X" is skipped; otherwise one UTF-8 character is read.
    // Returns 0 at the end of the text.
    // ---------------------------------------------------------------------------------------------------------
    static bool LUI_ReadTextToken_desc(byte[] s, ref int cursor, ref LuiTokenOut o)
    {
        var mem = HksVm.Current.Memory;
        Span<float> lookup = stackalloc float[4];
        if (s[cursor] == 0)
            return false;
        do
        {
            int p = cursor;
            sbyte c = (sbyte)s[p];
            if (c < 0x14)
                goto read_char;
            if (c <= 0x15)
            {
                cursor = p + 1;
                continue;
            }
            if (c != (sbyte)'^')
                goto read_char;
            p = p + 1;
            cursor = p;
            c = (sbyte)s[p];
            if (c == 0)
                continue;
            if (o.Color != null && c != (sbyte)'^' && c >= (sbyte)'0' && c <= (sbyte)'9')
            {
                if (c == (sbyte)'7' && o.BaseColor != null)
                {
                    WriteColor(o.Color, R_ConvertColorToBytes(o.BaseColor));
                    cursor = cursor + 1;
                    continue;
                }
                byte alphaByte = o.Color[3];
                CL_LookupColor((byte)c, lookup);
                WriteColor(o.Color, R_ConvertColorToBytes(lookup));
                o.Color[3] = alphaByte;
                cursor = cursor + 1;
                continue;
            }
            if (c == (sbyte)'B')
            {
                cursor = p + 1;
                int i;
                for (i = 0; s[cursor] != (byte)'^' && i < 0x40; ++i)
                {
                    mem.W8(T6_LUI_CoD_iconName_desc + (uint)i, s[cursor]);
                    cursor = cursor + 1;
                }
                mem.W8(T6_LUI_CoD_iconName_desc + (uint)i, 0);
                if (o.WantIcon)
                {
                    o.IconName = T6_LUI_CoD_iconName_desc;
                    goto read_char;
                }
                cursor = cursor + 1;
                continue;
            }
            if (c == (sbyte)'H' || c == (sbyte)'I')
            {
                int len = (sbyte)s[p + 3];
                if (len < 0)
                    throw new HksTrapException(0x00687460, "^H/^I material name with a negative length (retail memcpy faults)");
                uint material = LUI_Material_RegisterHandle_desc(s.AsSpan(p + 4, len));
                int i;
                for (i = 0; s[cursor] != (byte)'^' && i < 3; ++i)
                {
                    mem.W8(T6_LUI_CoD_iconName_desc + (uint)i, s[cursor]);
                    cursor = cursor + 1;
                }
                cursor = cursor + len + 1;
                mem.W8(T6_LUI_CoD_iconName_desc + (uint)i, 0);
                if (o.WantIcon)
                {
                    if (!o.WantIconMaterial)
                        throw new HksTrapException(0x006874e9, "^H/^I icon read with a NULL material out-pointer (retail faults)");
                    o.IconName = T6_LUI_CoD_iconName_desc;
                    o.IconMaterial = material;
                    return true;
                }
            }
            cursor = cursor + 1;
        } while (s[cursor] != 0);
        return false;
    read_char:
        uint l = SEH_ReadCharFromString(s, ref cursor);
        if (o.WantLetter)
            o.Letter = l;
        return true;
    }

    static void WriteColor(byte[] color, uint packed)
    {
        color[0] = (byte)packed;
        color[1] = (byte)(packed >> 8);
        color[2] = (byte)(packed >> 16);
        color[3] = (byte)(packed >> 24);
    }

    static uint ReadColor(byte[] color) =>
        color[0] | (uint)color[1] << 8 | (uint)color[2] << 16 | (uint)color[3] << 24;

    // =========================================================================================================
    // Icons and glyph quads
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096ebf0: LUI::LUI_CoD_CacheIcon (colour in ECX, font in EAX). An inline icon of a text as one quad of
    // height font height * scale:
    //   * ^H / ^I icons (material given): width / height from the two size bytes, ((b - 16) * pixelHeight + 16) / 32
    //     / 32 * 1.3, with pixelHeight 17 for languages 11 and 13; ^I mirrors the quad horizontally;
    //   * ^B icons: material and scales from R_GetFontIconEntryInfo (007384e0);
    // the colour is white with the text's alpha; x advances past the icon. With a chain the quad becomes the next
    // cache of the chain (returned), else it is drawn now and 0 returned.
    // ---------------------------------------------------------------------------------------------------------
    static uint LUI_CoD_CacheIcon(float[] color, uint font, int localClientNum, uint element, uint L, uint iconName,
                                  uint iconMaterial, ref float x, float y, float scale, uint chain)
    {
        var mem = HksVm.Current.Memory;
        uint material = iconMaterial;
        uint packed = R_ConvertColorToBytes(1.0f, 1.0f, 1.0f, color[3]);
        Span<float> st = stackalloc float[8];
        Span<float> xyz = stackalloc float[12];
        LUI_UnitSt(st);
        float width;
        float height;
        if (iconMaterial != 0)
        {
            float pixelHeight = (float)Font_PixelHeight(font);
            if (SEH_GetCurrentLanguage() == 0xb || SEH_GetCurrentLanguage() == 0xd)
                pixelHeight = 17.0f;
            int bits = ((int)mem.I8(iconName + 1) - 0x10) * (int)pixelHeight + 0x10;
            width = (float)(bits / 32) * 0.03125f;
            pixelHeight = (float)Font_PixelHeight(font);
            if (SEH_GetCurrentLanguage() == 0xb || SEH_GetCurrentLanguage() == 0xd)
                pixelHeight = 17.0f;
            bits = ((int)mem.I8(iconName + 2) - 0x10) * (int)pixelHeight + 0x10;
            width = width * 1.3f;
            height = (float)(bits / 32) * 0.03125f * 1.3f;
            if (mem.U8(iconName) == (byte)'I')
            {
                (st[0], st[2]) = (st[2], st[0]);
                (st[1], st[3]) = (st[3], st[1]);
                (st[4], st[6]) = (st[6], st[4]);
                (st[5], st[7]) = (st[7], st[5]);
            }
        }
        else
        {
            var info = RequireRenderHost().R_GetFontIconEntryInfo(CStr(iconName), Font_PixelHeight(font));
            material = info.Material;
            width = info.Width;
            height = info.Height;
        }
        float ph = (float)Font_PixelHeight(font);
        float x0 = x;
        float x1 = ph * width * scale + x0;
        float y0 = y - ph * height * scale;
        x = x1;
        LUI_QuadCorners(xyz, x0, y0, x1, y);
        LUI_TransformQuad(xyz);
        ReadOnlySpan<uint> colors = [packed];
        if (chain != 0)
            return LUI_CoD_CacheQuads(element, L, 1, xyz, st, colors, material, chain, LUI_CoD_GetNextQuadCache(L, chain));
        R_AddCmdDrawUIQuads(material, 1, xyz, st, colors, LUI_CoD_stencilValue_desc);
        return 0;
    }

    // One glyph quad (shared by the glyph paths of 005ceb00): the four corners transformed by the current menu
    // transform, st from the glyph.
    static void LUI_TextGlyphQuad(uint glyph, float x0, float y0, float x1, float y1, Span<float> xyz, Span<float> st)
    {
        var a = RequireAssets();
        LUI_QuadCorners(xyz, x0, y0, x1, y1);
        LUI_TransformQuad(xyz);
        float s0 = a.ZoneF32(glyph + L.Glyph.s0), t0 = a.ZoneF32(glyph + L.Glyph.t0);
        float s1 = a.ZoneF32(glyph + L.Glyph.s1), t1 = a.ZoneF32(glyph + L.Glyph.t1);
        st[0] = s0; st[1] = t0; st[2] = s1; st[3] = t0;
        st[4] = s0; st[5] = t1; st[6] = s1; st[7] = t1;
    }

    // The glyph arm shared by the two draw loops of 005ceb00: kerning, the glyph rectangle, the quad written into the
    // cache (with the running colour) or drawn at once, the advance.
    static void LUI_DrawGlyph(uint font, uint letter, ref uint prevLetter, ref float xPos, float y, float scale,
                              uint cache, ref uint verts, ref uint st, ref uint colors, uint color)
    {
        var a = RequireAssets();
        uint glyph = R_GetCharacterGlyph(font, letter);
        int kern = R_GetKerningAmount(font, (int)prevLetter, (int)letter);
        xPos = (float)kern * scale + xPos;
        float gx0 = (float)a.ZoneI8(glyph + L.Glyph.x0) * scale + xPos;
        float gx1 = (float)a.ZoneU8(glyph + L.Glyph.pixelWidth) * scale + gx0;
        float gy0 = (float)a.ZoneI8(glyph + L.Glyph.y0) * scale + y;
        float gy1 = (float)a.ZoneU8(glyph + L.Glyph.pixelHeight) * scale + gy0;
        prevLetter = letter;
        Span<float> qxyz = stackalloc float[12];
        Span<float> qst = stackalloc float[8];
        LUI_TextGlyphQuad(glyph, gx0, gy0, gx1, gy1, qxyz, qst);
        if (cache != 0)
        {
            var mem = HksVm.Current.Memory;
            System.Runtime.InteropServices.MemoryMarshal.AsBytes((ReadOnlySpan<float>)qxyz).CopyTo(mem.Bytes(verts, 0x30));
            System.Runtime.InteropServices.MemoryMarshal.AsBytes((ReadOnlySpan<float>)qst).CopyTo(mem.Bytes(st, 0x20));
            mem.W32(colors, color);
            verts += 0x30;
            st += 0x20;
            colors += 4;
        }
        else
        {
            R_AddCmdDrawUIQuads(Font_Material(font), 1, qxyz, qst, [color], LUI_CoD_stencilValue_desc);
        }
        xPos = (float)a.ZoneU8(glyph + L.Glyph.dx) * scale + xPos;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 005ceb00: LUI::LUI_Interface_DrawText (LocalClientNum_t, LUIElement *, 6 floats, char const *, Font_s *,
    // float, float, LUIAlignment, lua_State *). LuaCall_DrawText passes -1 as the local client number.
    //   * A valid element cache is replayed as is.
    //   * The text is checked by SEH_LocalizeTextMessage when loc_warnings is on, its [{directive}]s replaced by key
    //     bindings (00579430), and its glyphs / icons counted to size the element cache (outside immediate
    //     rendering).
    //   * maxWidth < 0: one line from (x, y), kerned, advancing by glyph dx.
    //   * maxWidth >= 0: word wrap. Segments end at white space / newline (not at icons); a segment that does not fit
    //     starts a new line; a line is drawn left / centred (2) / right (3) aligned and the next starts height lower.
    //   * Glyph quads go into the cache (with the running colour) or are drawn at once; icons chain their own caches
    //     (LUI_CoD_CacheIcon), and the unused rest of an old chain is released.
    // The flow and every store follow the disassembly (005ceb00 .. 005cf747) as the reference transcribes it.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_DrawText_desc(int localClientNum, uint element, float x, float y, float r, float g, float b,
                                         float a, ReadOnlySpan<byte> textArg, uint font, float height, float maxWidth,
                                         int alignment, uint L)
    {
        if (DebugDrawnTexts is { } drawn)
        {
            int end = textArg.IndexOf((byte)0);
            drawn.Add(System.Text.Encoding.Latin1.GetString(end < 0 ? textArg : textArg[..end]));
        }
        uint cache = LUI_IsRenderingImmediately() ? 0 : QuadCache(element);
        float[] colorF = [r, g, b, a];
        byte[] color = new byte[4];
        WriteColor(color, R_ConvertColorToBytes(colorF));
        uint chain;
        if (cache != 0 && QcDirty(cache) == 0)
            goto draw_cache;
        {
            int glyphs = 0;
            int icons = 0;
            byte[] text = LUI_TextBuffer(textArg, 0x005ceb00);
            if (LuiDvarBool("loc_warnings"u8))
                throw new HksTrapException(0x005ceb00, "SEH_LocalizeTextMessage (loc_warnings) is not transcribed");
            int lcn = localClientNum;   // 0066c3b0(localClientNum, element): returns its first argument
            text = SEH_ReplaceDirectiveInStringWithBinding(lcn, text);
            int cursor = 0;
            uint letter = 0;
            while (text[cursor] != 0)
            {
                var count = new LuiTokenOut { WantLetter = true, Letter = 10, WantIcon = true, WantIconMaterial = true };
                bool read = LUI_ReadTextToken_desc(text, ref cursor, ref count);
                letter = count.Letter;
                if (read)
                {
                    if (count.IconName != 0)
                        icons++;
                    else if (count.Letter != 10)
                        glyphs++;
                }
            }
            if (!LUI_IsRenderingImmediately())
            {
                cache = LUI_CoD_CacheQuads(element, L, (short)glyphs, default, default, default, Font_Material(font), 0, cache);
                if (cache == 0)
                    return;
            }
            chain = cache;
            if ((short)glyphs == 0 && (short)icons == 0)
                goto end;
            uint verts = 0, st = 0, colors = 0;
            if (cache != 0)
            {
                verts = U(cache, HL.LUI_UIQuadCache.xyz);
                colors = U(cache, HL.LUI_UIQuadCache.colors);
                st = U(cache, HL.LUI_UIQuadCache.st);
            }
            float scale = height / (float)Font_PixelHeight(font);
            cursor = 0;
            uint prevLetter;
            float xPos;
            if (0.0f > maxWidth)
            {
                // ---- one line (005cecfb .. 005cf09e) ----
                xPos = x;
                prevLetter = 0;
                if (text[cursor] == 0)
                    goto end;
                do
                {
                    var t = new LuiTokenOut { WantLetter = true, Letter = 10, BaseColor = colorF, Color = color, WantIcon = true, WantIconMaterial = true };
                    bool read = LUI_ReadTextToken_desc(text, ref cursor, ref t);
                    letter = t.Letter;
                    if (!read)
                        goto end;
                    if (t.IconName != 0)
                        chain = LUI_CoD_CacheIcon(colorF, font, lcn, element, L, t.IconName, t.IconMaterial, ref xPos, y, scale, chain);
                    else if (t.Letter != 10)
                        LUI_DrawGlyph(font, t.Letter, ref prevLetter, ref xPos, y, scale, cache, ref verts, ref st, ref colors, ReadColor(color));
                } while (text[cursor] != 0);
                goto end;
            }

            // ---- word wrap (005cf0a3 .. 005cf707) ----
            float lineOffset = 0.0f;
            int lineStart = 0;
            int drawCursor = 0;
            int lineCount = 0;
            byte[] drawColor = (byte[])color.Clone();
            int quadsWritten = 0;
            int segChars = 0;
            float remaining = maxWidth;
            float lineY = y;
            uint segLetter = 0;
            for (;;)
            {
                int segStart = cursor;
                bool ended = false;
                var seg = new LuiTokenOut { WantLetter = true, WantIcon = true };
                seg.Letter = segLetter;
                bool ok = LUI_ReadTextToken_desc(text, ref cursor, ref seg);
                segLetter = seg.Letter;
                bool segIcon = seg.IconName != 0;
                if (ok)
                {
                    if (!(segLetter < 0x100 && (LUI_isspace((int)segLetter) || segLetter == 10) && !segIcon))
                    {
                        segChars++;
                        continue;
                    }
                }
                else
                {
                    ended = true;
                }
                bool wrapped = false;
                bool newline = false;
                float segWidth = segChars <= 0
                    ? 0.0f
                    : (float)R_TextWidth(text, lineStart, segChars, font) * scale;
                if (maxWidth > remaining && (int)(segWidth + 0.5f) > (int)(remaining + 0.5f))
                {
                    wrapped = true;
                    lineOffset = maxWidth - remaining;
                    remaining = maxWidth;
                    var skip = new LuiTokenOut { WantLetter = true };
                    LUI_ReadTextToken_desc(text, ref lineStart, ref skip);
                    segChars--;
                }
                else if (segChars != 0)
                {
                    lineCount += segChars;
                }
                else
                {
                    lineCount += segIcon ? 1 : 0;
                }
                remaining = remaining - segWidth;
                if (ended || segLetter == 10)
                {
                    newline = true;
                    if (wrapped)
                    {
                        cursor = segStart;
                    }
                    else
                    {
                        segChars = 0;
                        lineStart = segStart;
                        wrapped = true;
                        lineOffset = maxWidth - remaining;
                        var colorOnly = new LuiTokenOut { BaseColor = colorF, Color = color };
                        LUI_ReadTextToken_desc(text, ref lineStart, ref colorOnly);
                    }
                    remaining = maxWidth;
                }
                if (wrapped || ended)
                {
                    if (alignment == 2)
                        xPos = (maxWidth * 0.5f + x) - lineOffset * 0.5f;
                    else if (alignment == 3)
                        xPos = (x + maxWidth) - lineOffset;
                    else
                        xPos = x;
                    prevLetter = 0;
                    if (lineCount > 0)
                    {
                        int n = lineCount;
                        do
                        {
                            var d = new LuiTokenOut { WantLetter = true, Letter = letter, BaseColor = colorF, Color = drawColor, WantIcon = true, WantIconMaterial = true };
                            LUI_ReadTextToken_desc(text, ref drawCursor, ref d);
                            letter = d.Letter;
                            if (d.IconName != 0)
                            {
                                chain = LUI_CoD_CacheIcon(colorF, font, lcn, element, L, d.IconName, d.IconMaterial, ref xPos, lineY, scale, chain);
                            }
                            else
                            {
                                LUI_DrawGlyph(font, letter, ref prevLetter, ref xPos, lineY, scale, cache, ref verts, ref st, ref colors, ReadColor(drawColor));
                                quadsWritten++;
                            }
                        } while (--n != 0);
                    }
                    lineY = lineY + height;
                    drawCursor = lineStart;
                    drawColor = (byte[])color.Clone();
                    lineCount = newline ? 0 : segChars;
                }
                if (!newline)
                {
                    lineStart = segStart;
                    segChars = 1;
                }
                if (ended && segChars == 0)
                    break;
            }
            if (cache != 0)
                SetU16(cache, HL.LUI_UIQuadCache.quadCount, (ushort)(short)quadsWritten);
        }
    end:
        if (chain != 0)
            LUI_CoD_UnrefQuadCacheChain(L, chain);
    draw_cache:
        if (cache != 0)
            LUI_CoD_DrawFromCache(L, cache);
    }

    // isspace (the CRT's "C" locale table for 0..0xff: 0x09..0x0d and ' '; the letters >= 0x80 are not spaces).
    static bool LUI_isspace(int c) => c == ' ' || (c >= 0x09 && c <= 0x0d);
}
