using T6.Content.Loader;

namespace T6.Content.Ui;

/// <summary>One Glyph (24 bytes): letter u16 @0, x0 s8 @2, y0 s8 @3, dx u8 @4, pixelWidth u8 @5, pixelHeight u8 @6,
/// s0/t0/s1/t1 float @8..20. <see cref="Index"/> is its index in Font_s.glyphs.</summary>
public readonly record struct T6Glyph(int Index, ushort Letter, sbyte X0, sbyte Y0, byte Dx, byte PixelWidth,
    byte PixelHeight, float S0, float T0, float S1, float T1);

/// <summary>
/// A live Font_s (36 bytes: fontName @0, pixelHeight @4, isScalingAllowed @8, glyphCount @12, kerningPairsCount @16,
/// material @20, glowMaterial @24, glyphs @28, kerningPairs @32). Every member reads the header's current contents,
/// as retail's renderer does through its Font_s pointer.
/// </summary>
public sealed class T6Font
{
    readonly T6UiAssets assets_;

    internal T6Font(T6UiAssets assets, uint header)
    {
        assets_ = assets;
        Header = header;
    }

    XMemory M => assets_.Memory;

    /// <summary>The Font_s header's address in the database's address space.</summary>
    public uint Header { get; }

    public string FontName => assets_.CString(M.U32(Header + L.Font_s.fontName));
    public int PixelHeight => M.I32(Header + L.Font_s.pixelHeight);
    public int IsScalingAllowed => M.I32(Header + L.Font_s.isScalingAllowed);
    public int GlyphCount => M.I32(Header + L.Font_s.glyphCount);
    public int KerningPairsCount => M.I32(Header + L.Font_s.kerningPairsCount);
    /// <summary>Font_s.kerningPairs (0 when the zone has none).</summary>
    public uint KerningPairs => M.U32(Header + L.Font_s.kerningPairs);

    /// <summary>Font_s.material: the atlas material LUI draws every glyph quad with.</summary>
    public T6UiMaterial Material => new(assets_, M.U32(Header + L.Font_s.material));

    /// <summary>Font_s.glowMaterial (LUI_DrawText does not draw it).</summary>
    public T6UiMaterial? GlowMaterial => M.U32(Header + L.Font_s.glowMaterial) is var h and not 0 ? new T6UiMaterial(assets_, h) : null;

    /// <summary>glyphs[index].</summary>
    public T6Glyph Glyph(int index)
    {
        if (index < 0 || index >= GlyphCount)
            throw new ArgumentOutOfRangeException(nameof(index), $"font '{FontName}' has {GlyphCount} glyphs");
        return ReadGlyph(index);
    }

    T6Glyph ReadGlyph(int index)
    {
        uint g = M.U32(Header + L.Font_s.glyphs) + (uint)(index * L.Glyph.Size);
        return new T6Glyph(index, M.U16(g + L.Glyph.letter), (sbyte)M.U8(g + L.Glyph.x0), (sbyte)M.U8(g + L.Glyph.y0),
            M.U8(g + L.Glyph.dx), M.U8(g + L.Glyph.pixelWidth), M.U8(g + L.Glyph.pixelHeight),
            M.F32(g + L.Glyph.s0), M.F32(g + L.Glyph.t0), M.F32(g + L.Glyph.s1), M.F32(g + L.Glyph.t1));
    }

    /// <summary>Every glyph, in table order.</summary>
    public IReadOnlyList<T6Glyph> Glyphs => [.. Enumerable.Range(0, GlyphCount).Select(ReadGlyph)];

    /// <summary>
    /// R_GetCharacterGlyph (server 0x008a03b0, gfx_d3d_r_font.obj:108-137; the reference LUI_DrawText_desc calls the
    /// engine's, lui_render.cpp:1025): letters 32..127 index glyphs[letter - 32] directly; any other letter is
    /// binary-searched over glyphs[96..glyphCount-1] by letter; not found -> glyphs[14].
    /// </summary>
    public T6Glyph GetCharacterGlyph(uint letter)
    {
        if (unchecked(letter - 0x20) < 0x60)
            return ReadGlyph((int)(letter - 0x20));
        int high = GlyphCount - 1;
        int low = 0x60;
        if (0x5f < high)
        {
            do
            {
                int middle = (low + high) / 2;
                uint current = M.U16(M.U32(Header + L.Font_s.glyphs) + (uint)(middle * L.Glyph.Size) + L.Glyph.letter);
                if (current == letter)
                    return ReadGlyph(middle);
                if (current < letter)
                    low = middle + 1;
                else
                    high = middle - 1;
            } while (low <= high);
        }
        return ReadGlyph(0xe);
    }

    /// <summary>
    /// R_GetKerningAmount (server 0x008a0420, gfx_d3d_r_font.obj:141-176), transcribed with its search as retail has
    /// it: high starts at kerningPairsCount (not count - 1) and the loop runs while low &lt;= high, so a font with no
    /// pairs still reads kerningPairs[0]; a matching wFirst with a different wSecond then also applies the wFirst
    /// comparison. A null kerningPairs is read as retail would (a loud zone-memory fault here).
    /// </summary>
    public int GetKerningAmount(int previousLetter, int letter)
    {
        int high = KerningPairsCount;
        int low = 0;
        if (-1 < high)
        {
            uint pairs = KerningPairs;
            do
            {
                int middle = (low + high) / 2;
                uint pair = pairs + (uint)(middle * L.KerningPairs.Size);
                int first = M.U16(pair + L.KerningPairs.wFirst);
                if (first == previousLetter)
                {
                    int second = M.U16(pair + L.KerningPairs.wSecond);
                    if (second == letter)
                        return M.I32(pair + L.KerningPairs.iKernAmount);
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
}

public sealed partial class T6UiAssets
{
    /// <summary>The r_fontResolution retail forces for the MP client's UI fonts ("fonts/720/...").</summary>
    public const int FontResolution = 720;

    /// <summary>
    /// R_GetFontPathFromName (server 0x008a1160, gfx_d3d_r_init.obj:74-104) for an integer r_fontResolution:
    /// "fonts/%d/%s".
    /// </summary>
    public static string FontPathFromName(string name, int fontResolution = FontResolution) => $"fonts/{fontResolution}/{name}";

    /// <summary>
    /// R_RegisterFont (t6mp 00733290, a wrapper) -> R_RegisterFont_FastFile (server 0x008a0480, CIL108:662):
    /// DB_FindXAssetHeader(ASSET_TYPE_FONT, name); a missing font becomes a default stub (a copy of
    /// fonts/720/consolefont).
    /// </summary>
    public T6Font RegisterFont(string name) => new(this, db_.FindXAssetHeader(XAssetType.Font, name));

    /// <summary>Every live Font_s, in registry hash order (no in-use mark).</summary>
    public IEnumerable<T6Font> Fonts => db_.AssetsOfType(XAssetType.Font).Select(e => new T6Font(this, e.Header));
}
