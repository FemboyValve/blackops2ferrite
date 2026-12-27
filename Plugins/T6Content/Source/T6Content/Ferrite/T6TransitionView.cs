using System.Numerics;
using Ferrite.Managed;

namespace T6.Content.FerriteUi;

// The recovery view deliberately owns no retail asset, database, VM, or system font: its glyphs live in a
// tiny procedural RGBA atlas uploaded through Engine.Textures and drawn with BitmapFont + CanvasText.DrawText.
internal static class T6TransitionView
{
    const int GlyphWidth = 5, GlyphHeight = 7, GlyphAdvance = 6, LineHeight = 8;
    const int AtlasPad = 1, CellWidth = GlyphWidth + AtlasPad * 2, CellHeight = GlyphHeight + AtlasPad * 2;
    static readonly SamplerState PointSampler = new(TextureFilter.Point, TextureAddress.Clamp, TextureAddress.Clamp);

    static readonly string[] Glyphs =
    [
        "01110/10001/10001/11111/10001/10001/10001", // A
        "11110/10001/10001/11110/10001/10001/11110",
        "01111/10000/10000/10000/10000/10000/01111",
        "11110/10001/10001/10001/10001/10001/11110",
        "11111/10000/10000/11110/10000/10000/11111",
        "11111/10000/10000/11110/10000/10000/10000",
        "01111/10000/10000/10111/10001/10001/01111",
        "10001/10001/10001/11111/10001/10001/10001",
        "11111/00100/00100/00100/00100/00100/11111",
        "00111/00010/00010/00010/10010/10010/01100",
        "10001/10010/10100/11000/10100/10010/10001",
        "10000/10000/10000/10000/10000/10000/11111",
        "10001/11011/10101/10101/10001/10001/10001",
        "10001/11001/10101/10011/10001/10001/10001",
        "01110/10001/10001/10001/10001/10001/01110",
        "11110/10001/10001/11110/10000/10000/10000",
        "01110/10001/10001/10001/10101/10010/01101",
        "11110/10001/10001/11110/10100/10010/10001",
        "01111/10000/10000/01110/00001/00001/11110",
        "11111/00100/00100/00100/00100/00100/00100",
        "10001/10001/10001/10001/10001/10001/01110",
        "10001/10001/10001/10001/10001/01010/00100",
        "10001/10001/10001/10101/10101/11011/10001",
        "10001/10001/01010/00100/01010/10001/10001",
        "10001/10001/01010/00100/00100/00100/00100",
        "11111/00001/00010/00100/01000/10000/11111",
    ];

    static Texture? cachedAtlas_;
    static BitmapFont? cachedFont_;

    static BitmapFont GetOrCreateFont()
    {
        if (cachedAtlas_ is { IsValid: true } && cachedFont_ is not null)
            return cachedFont_;

        int atlasWidth = Glyphs.Length * CellWidth;
        int atlasHeight = CellHeight;
        byte[] rgba = new byte[atlasWidth * atlasHeight * 4];
        var records = new GlyphRecord[Glyphs.Length * 2 + 1];
        float invW = 1f / atlasWidth, invH = 1f / atlasHeight;

        for (int i = 0; i < Glyphs.Length; ++i)
        {
            string glyph = Glyphs[i];
            int originX = i * CellWidth + AtlasPad;
            for (int y = 0; y < GlyphHeight; ++y)
            {
                for (int x = 0; x < GlyphWidth; ++x)
                {
                    if (glyph[y * (GlyphWidth + 1) + x] != '1') continue;
                    int offset = ((AtlasPad + y) * atlasWidth + originX + x) * 4;
                    rgba[offset] = 255;
                    rgba[offset + 1] = 255;
                    rgba[offset + 2] = 255;
                    rgba[offset + 3] = 255;
                }
            }
            var uvMin = new Vector2(originX * invW, AtlasPad * invH);
            var uvMax = new Vector2((originX + GlyphWidth) * invW, (AtlasPad + GlyphHeight) * invH);
            var size = new Vector2(GlyphWidth, GlyphHeight);
            records[i] = new GlyphRecord('A' + i, uvMin, uvMax, GlyphAdvance, Vector2.Zero, size);
            records[Glyphs.Length + i] = new GlyphRecord('a' + i, uvMin, uvMax, GlyphAdvance, Vector2.Zero, size);
        }

        // Space (also the fallback for any non-A..Z/a..z character) advances by one cell with no quad.
        records[Glyphs.Length * 2] = new GlyphRecord(' ', Vector2.Zero, Vector2.Zero, GlyphAdvance, Vector2.Zero, Vector2.Zero);

        Texture atlas = Engine.Textures.FromRgba(rgba, atlasWidth, atlasHeight, TextureAlpha.Premultiplied);
        cachedAtlas_ = atlas;
        cachedFont_ = new BitmapFont(atlas, LineHeight, records, fallbackCodepoint: ' ');
        return cachedFont_;
    }

    internal static void Paint(Canvas canvas, bool failed, bool retry, bool sourceUsable = false)
    {
        canvas.DrawQuad(Vector2.Zero, canvas.Size, new Color(12, 14, 18, sourceUsable ? (byte)235 : (byte)255));
        float scale = Math.Clamp(canvas.Size.X / 320f, 1f, 3f);
        Text(canvas, failed ? "UNABLE TO SWITCH MODES" : "SWITCHING MODES", new(24, 48), scale);
        if (sourceUsable) Text(canvas, "PRESS ESC TO RETURN", new(24, 100), scale);
        else if (failed)
        {
            if (retry) Text(canvas, "PRESS R TO RETRY", new(24, 100), scale);
            Text(canvas, "PRESS Q TO QUIT", new(24, 140), scale);
        }
    }

    internal static void Text(Canvas canvas, string text, Vector2 position, float scale, Color? color = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        BitmapFont font = GetOrCreateFont();
        SamplerState previous = canvas.Sampler;
        canvas.Sampler = PointSampler;
        try
        {
            canvas.DrawText(font, text, position, scale, color ?? Color.White);
        }
        finally
        {
            canvas.Sampler = previous;
        }
    }
}
