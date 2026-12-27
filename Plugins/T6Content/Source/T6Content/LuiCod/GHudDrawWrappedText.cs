using System.Numerics;
using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// The legacy UI's wrapped text.
//
//   t6mp 0044aa20  UI_DrawWrappedText        (server 006ca410)
//   t6mp 008a55b0  _DrawWrappedText          (server 006c9950), the plain arm; the subtitle arm (00406340) is a trap
//   t6mp 008a5520  UI_PickWordWrapLineWidth  (server 006c96f0)
//   t6mp 007334b0  R_TextLineWrapPosition    (server 008a06b0)
//   t6mp 006dd470  CL_DrawStretchPic         (server CL_DrawStretchPicInternal 004cffa0)
// ============================================================================
internal sealed partial class LuiCodHudDraw
{
    /// <summary>The CRT's isspace in the C locale.</summary>
    static bool IsSpace(uint c) => c == 0x20 || (c >= 9 && c <= 13);

    // ===== t6mp 007334b0: R_TextLineWrapPosition(text, bufferSize, pixelsAvailable, font, scale) =====
    // The index the line starting at `start` ends at: after a line feed; at the last break (the character after a
    // space, or a font icon) once the line is wider than pixelsAvailable; at the character that overflowed when there
    // is no break; -1 for retail's NULL (a line of exactly bufferSize bytes with no break and no character).
    internal static int R_TextLineWrapPosition(byte[] text, int start, int bufferSize, int pixelsAvailable, uint font, float scale)
    {
        var assets = Lui.Lui.Assets!;
        int width = 0;
        if (bufferSize < 1)
            bufferSize = 0x7fffffff;
        int at = start, lastBreak = -1, previous = -1;
        while (text[at] != 0)
        {
            previous = at;
            uint letter = Lui.Lui.SEH_DecodeLetter(text[at], text[at + 1], text[at + 1] == 0 ? (byte)0 : text[at + 2], out int used);
            int next = at + used;
            if (letter == 0xd)
            {
                width = 0;
                at = next;
                continue;
            }
            if (letter == 0xa)
                return next;
            bool glyph = true;
            if (letter == 0x5e)
            {
                byte c = text[next];
                if (c != 0x5e && ((c >= 0x30 && c <= 0x39) || c == 0x46))
                {
                    next += 1;                                  // a colour code or the flash toggle
                    glyph = false;
                }
                else if (c is 0x48 or 0x49)
                {
                    // A font icon: its width byte scales with the font's pixel height; the icon is a break point.
                    if (font != 0)
                        width += (((sbyte)text[next + 1] - 0x10) * assets.ZoneI32(font + L.Font_s.pixelHeight) + 0x10) / 0x20;
                    if (previous != start)
                        lastBreak = previous;
                    next = next + (sbyte)text[next + 3] + 4;
                    glyph = false;
                }
            }
            if (glyph)
            {
                if (font != 0)
                    width += assets.ZoneU8(Lui.Lui.R_GetCharacterGlyph(font, letter) + L.Glyph.dx);
                if (previous != start && letter < 0x100 && IsSpace(letter))
                    lastBreak = next;
            }
            if (lastBreak >= 0 && (float)width * scale > (float)pixelsAvailable)
                return lastBreak;
            if (next - start > bufferSize)
                return lastBreak >= 0 ? lastBreak : previous;
            if ((float)width * scale > (float)pixelsAvailable)
                return previous;
            at = next;
        }
        if (at - start == bufferSize)
            return lastBreak >= 0 ? lastBreak : previous;
        return at;
    }

    // ===== t6mp 008a5520: UI_PickWordWrapLineWidth(text, 0x400, font, scale, targetLineCount, widthGuess, widthLimit) =====
    // The narrowest width, from the guess up in steps of 8, that wraps the text into the target number of lines.
    static int UI_PickWordWrapLineWidth(byte[] text, int start, uint font, float scale, int targetLineCount, int widthGuess,
        int widthLimit)
    {
        while (widthGuess < widthLimit)
        {
            int at = start, lines = 0;
            while (text[at] != 0)
            {
                at = R_TextLineWrapPosition(text, at, 0x400, widthGuess, font, scale);
                if (at < 0)
                    throw new HksTrapException(0x008a555b, "UI_PickWordWrapLineWidth: R_TextLineWrapPosition returned NULL (retail reads it)");
                while (IsSpace(text[at]))
                    ++at;
                ++lines;
            }
            if (lines == targetLineCount)
                return widthGuess;
            widthGuess += 8;
        }
        return widthLimit;
    }

    // ===== t6mp 0044aa20 -> 008a55b0: UI_DrawWrappedText(lcn, scrPlace, text, rect, font, x, y, scale, color, style,
    //      textAlignMode, textRect) =====
    // textAlignMode: bits 0..1 the horizontal mode (1 centre, 2 right: x moves by the rect's width and each line by its
    // own), bits 2..3 the vertical one (4: one line down, 8: the middle, 12: the bottom). A centred text wider than
    // the rect is wrapped into balanced lines (UI_PickWordWrapLineWidth). Returns textRect: the widest line's x and
    // width, the first line's y and the height drawn.
    internal Rect UI_DrawWrappedText(int localClientNum, LuiCodScreenPlacement p, ReadOnlySpan<byte> source, Rect rect, uint font,
        float x, float y, float scale, Vector4 color, int style, int textAlignMode)
    {
        byte[] text = new byte[source.Length + 4];              // terminated, with room for the look-ahead reads
        source.CopyTo(text);
        float textRectX = x + rect.W, textRectY = y, textRectW = 0.0f;
        float k = FontPixelScale(font, scale);
        float lineHeight = (float)R_FontHeightScaled(font, scale);
        float textWidth = (float)UI_TextWidthScaled(localClientNum, source, 0, font, scale);
        int horizontal = textAlignMode & 3;
        if (horizontal != 0)
            x += horizontal == 1 ? rect.W * 0.5f : rect.W;
        int vertical = textAlignMode & 0xc;
        if (vertical != 0)
            y += vertical == 4 ? lineHeight : vertical == 8 ? (rect.H + lineHeight) * 0.5f : rect.H;
        int wrapWidth;
        if (rect.W != 0.0f && textWidth > rect.W && horizontal == 1)
        {
            int targetLineCount = (int)Math.Ceiling((double)(textWidth / rect.W));
            int widthGuess = (int)Math.Ceiling((double)(textWidth / (float)targetLineCount));
            wrapWidth = UI_PickWordWrapLineWidth(text, 0, font, k, targetLineCount, widthGuess, (int)rect.W);
        }
        else
            wrapWidth = (int)rect.W;
        int at = 0;
        while (text[at] != 0)
        {
            int end = R_TextLineWrapPosition(text, at, 0x400, wrapWidth, font, k);
            int length = end < 0 ? -1 : end - at;
            if (length <= 0)
                break;
            ReadOnlySpan<byte> line = text.AsSpan(at, length);
            float lineWidth = (float)UI_TextWidthScaled(localClientNum, line, 0, font, scale);
            float lineX = horizontal == 1 ? x - lineWidth * 0.5f : horizontal == 2 ? x - lineWidth : x;
            UI_DrawText(localClientNum, p, line, 0x7fffffff, font, lineX, y, rect.HorzAlign, rect.VertAlign, scale, color, style);
            y += lineHeight;
            if (lineWidth > textRectW)
            {
                textRectX = lineX;
                textRectW = lineWidth;
            }
            at = end;
            while (text[at] != 0xa && IsSpace(text[at]))
                ++at;
        }
        return new(textRectX, textRectY, textRectW, y - textRectY, rect.HorzAlign, rect.VertAlign);
    }

    // ===== t6mp 006dd470: CL_DrawStretchPic(scrPlace, x, y, w, h, horzAlign, vertAlign, s0, t0, s1, t1, color, material) =====
    internal void CL_DrawStretchPic(LuiCodScreenPlacement p, float x, float y, float w, float h, int horzAlign, int vertAlign,
        float s0, float t0, float s1, float t1, Vector4 color, uint material)
    {
        if (color.W == 0.0f)
            return;
        LegacyUiDisplayContext.ScrPlace_ApplyRect(p, ref x, ref y, ref w, ref h, horzAlign, vertAlign);
        R_AddCmdDrawStretchPic(x, y, w, h, s0, t0, s1, t1, color, material);
    }
}
