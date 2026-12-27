using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.Lui;

// ============================================================================
// LUI_GetNumTextLines_desc (t6mp 006d1fd0): the number of lines a text wraps to, the word wrap of the LUI text renderer
// (LUI_DrawText_desc 005ceb00) without the drawing. Transcribed from the t6mp disassembly 006d1fd0..006d22ea (the
// reference's lui_cod_local_seam_client.cpp transcription read alongside); Engine.GetNumTextLines (0096f1a0) is its
// binding (LuiCod/LuiCodFunctions.TextLines.cs).
// ============================================================================
internal static partial class Lui
{
    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006d1fd0: LUI_GetNumTextLines_desc(localClientNum, text, font, height, maxWidth).
    //   * maxWidth < 0 -> 1.
    //   * loc_warnings (0293c034) on: the text is SEH_LocalizeTextMessage(text, "UI string", 0) first (a loud trap
    //     here, as in LUI_DrawText_desc).
    //   * "" -> 0. A first pass of 00687330 counts letters other than '\n' and icons (the letter left at 10 with an
    //     icon name), both as 16-bit counts; neither -> 0.
    //   * scale = height / font->pixelHeight. Words end at a space or '\n' letter below 0x100 (isspace 00a7729c) that
    //     is not an icon; the word's width is R_TextWidth(lineStart, segChars) (00733360) * scale. A word wider than
    //     what is left of a partly used line wraps: one token of lineStart is dropped (00687330) and segChars - 1;
    //     else the line keeps it. '\n' or the end closes the line (a wrapped word re-reads from its start; else
    //     lineStart moves past the terminator). A closed or wrapped line re-reads its tokens from the previous line
    //     start (00687330) with R_GetCharacterGlyph / R_GetKerningAmount (icons without a material:
    //     R_GetFontIconEntryInfo 007384e0, not counted), whose results are discarded (pure lookups: not repeated
    //     here), and counts one line. The end with no pending word returns
    //     the count.
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_GetNumTextLines_desc(int localClientNum, ReadOnlySpan<byte> textArg, uint font, float height,
                                               float maxWidth)
    {
        if (0.0f > maxWidth)
            return 1;
        if (LuiDvarBool("loc_warnings"u8))
            throw new HksTrapException(0x006d2007, "SEH_LocalizeTextMessage (loc_warnings) in LUI_GetNumTextLines is not transcribed");
        int lineCount = 0;
        byte[] s = LUI_TextBuffer(textArg, 0x006d1fd0);
        if (s[0] == 0)
            return lineCount;
        short letters = 0, icons = 0;
        int cursor = 0;
        do
        {
            var first = new LuiTokenOut { WantLetter = true, Letter = 10, WantIcon = true, WantIconMaterial = true };
            if (LUI_ReadTextToken_desc(s, ref cursor, ref first))
            {
                if (first.Letter != 10)
                    ++letters;
                else if (first.IconName != 0)
                    ++icons;
            }
        } while (s[cursor] != 0);
        if (letters == 0 && icons == 0)
            return lineCount;

        float scale = height / (float)RequireAssets().ZoneI32(font + L.Font_s.pixelHeight);
        cursor = 0;
        int lineStart = 0;
        int drawCursor = 0;
        uint drawLetter = 0;
        int charsInLine = 0;
        int segChars = 0;
        float remaining = maxWidth;
        uint letter = 0;
        for (;;)
        {
            int segStart = cursor;
            bool ended = false;
            var token = new LuiTokenOut { WantLetter = true, Letter = letter, WantIcon = true };
            if (LUI_ReadTextToken_desc(s, ref cursor, ref token))
            {
                letter = token.Letter;
                bool isSpace = letter < 0x100 && (letter is 9 or 10 or 11 or 12 or 13 or 32);
                if (!(letter < 0x100 && (isSpace || letter == 10) && token.IconName == 0))
                {
                    ++segChars;
                    continue;
                }
            }
            else
            {
                letter = token.Letter;
                ended = true;
            }
            bool wrapped = false;
            bool newline = false;
            float segWidth = segChars <= 0 ? 0.0f : (float)R_TextWidth(s, lineStart, segChars, font) * scale;
            if (maxWidth > remaining && segWidth > remaining)
            {
                wrapped = true;
                remaining = maxWidth;
                var drop = new LuiTokenOut { WantLetter = true };
                LUI_ReadTextToken_desc(s, ref lineStart, ref drop);
                --segChars;
            }
            else
            {
                charsInLine += segChars;
            }
            remaining = remaining - segWidth;
            if (ended || letter == 10)
            {
                newline = true;
                if (wrapped)
                {
                    cursor = segStart;
                }
                else
                {
                    segChars = 0;
                    wrapped = true;
                    lineStart = segStart;
                    var skip = new LuiTokenOut();
                    LUI_ReadTextToken_desc(s, ref lineStart, ref skip);
                }
                remaining = maxWidth;
            }
            if (wrapped || ended)
            {
                for (int i = 0; i < charsInLine; ++i)
                {
                    var draw = new LuiTokenOut { WantLetter = true, Letter = drawLetter, WantIcon = true, WantIconMaterial = true };
                    LUI_ReadTextToken_desc(s, ref drawCursor, ref draw);
                    drawLetter = draw.Letter;
                    if (draw.IconName != 0 && draw.IconMaterial == 0)
                        --i;
                }
                drawCursor = lineStart;
                ++lineCount;
                charsInLine = newline ? 0 : segChars;
            }
            if (!newline)
            {
                lineStart = segStart;
                segChars = 1;
            }
            if (ended && segChars == 0)
                return lineCount;
        }
    }
}
