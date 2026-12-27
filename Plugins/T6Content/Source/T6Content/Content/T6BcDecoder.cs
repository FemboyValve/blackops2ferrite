using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace T6.Content;

/// <summary>
/// Block-compressed (BC1, BC2, BC3, BC4-unorm channel, BC5-unorm) decoding to RGBA8.
/// </summary>
/// <remarks>
/// Reference: the Direct3D 10/11 block-compression rules as implemented by Microsoft DirectXTex
/// (DirectXTex/BC.cpp <c>D3DXDecodeBC1/BC2/BC3</c>, BC4BC5.cpp <c>D3DXDecodeBC4U/BC5U</c>): endpoints are expanded to
/// float (565 channels divided by 31/63/31, 8-bit endpoints by 255), the palette is interpolated in float, and
/// the result is stored with saturate, multiply by 255 and round-to-nearest-even (XMStoreUByteN4).
/// BC1 uses the 3-colour + transparent-black mode when color0 &lt;= color1; BC2/BC3 colour blocks always use the
/// 4-colour mode (D3D10+ rule). BC5_UNORM samples as (R, G, 0, 1) in D3D11, which is what is produced.
/// Blocks are 4x4 texels in row-major block order; texels outside the image of partial edge blocks are dropped.
/// </remarks>
internal static class T6BcDecoder
{
    static readonly byte[] Bc2AlphaTable = BuildBc2AlphaTable();

    static byte[] BuildBc2AlphaTable()
    {
        var table = new byte[16];
        for (int i = 0; i < 16; ++i)
            table[i] = Store(i * (1.0f / 15.0f));
        return table;
    }

    public static void DecodeBc1(ReadOnlySpan<byte> src, int width, int height, Span<byte> rgba,
        CancellationToken cancellation = default)
    {
        int blocksWide = (width + 3) >> 2;
        int blocksHigh = (height + 3) >> 2;
        if (src.Length < (long)blocksWide * blocksHigh * 8)
            throw new InvalidDataException("block-compressed mip is truncated");
        Span<uint> dstPixels = MemoryMarshal.Cast<byte, uint>(rgba);
        Span<uint> palette = stackalloc uint[4];
        for (int by = 0; by < blocksHigh; ++by)
        {
            cancellation.ThrowIfCancellationRequested();
            int yBase = by << 2;
            int yCount = Math.Min(4, height - yBase);
            int rowBlockOffset = by * blocksWide;
            for (int bx = 0; bx < blocksWide; ++bx)
            {
                ReadOnlySpan<byte> block = src.Slice((rowBlockOffset + bx) * 8, 8);
                BuildColorPalette(block, palette, isBc1: true);
                uint indices = (uint)(block[4] | (block[5] << 8) | (block[6] << 16) | (block[7] << 24));
                int xBase = bx << 2;
                int xCount = Math.Min(4, width - xBase);
                if (xCount == 4 && yCount == 4)
                {
                    int rowStart = yBase * width + xBase;
                    for (int y = 0; y < 4; ++y)
                    {
                        dstPixels[rowStart] = palette[(int)(indices & 3)];
                        dstPixels[rowStart + 1] = palette[(int)((indices >> 2) & 3)];
                        dstPixels[rowStart + 2] = palette[(int)((indices >> 4) & 3)];
                        dstPixels[rowStart + 3] = palette[(int)((indices >> 6) & 3)];
                        indices >>= 8;
                        rowStart += width;
                    }
                }
                else
                {
                    for (int y = 0; y < yCount; ++y)
                    {
                        int rowStart = (yBase + y) * width + xBase;
                        uint rowIndices = indices >> (y * 8);
                        for (int x = 0; x < xCount; ++x)
                            dstPixels[rowStart + x] = palette[(int)((rowIndices >> (x * 2)) & 3)];
                    }
                }
            }
        }
    }

    public static void DecodeBc2(ReadOnlySpan<byte> src, int width, int height, Span<byte> rgba,
        CancellationToken cancellation = default)
    {
        int blocksWide = (width + 3) >> 2;
        int blocksHigh = (height + 3) >> 2;
        if (src.Length < (long)blocksWide * blocksHigh * 16)
            throw new InvalidDataException("block-compressed mip is truncated");
        Span<uint> dstPixels = MemoryMarshal.Cast<byte, uint>(rgba);
        Span<uint> palette = stackalloc uint[4];
        byte[] alphaTable = Bc2AlphaTable;
        for (int by = 0; by < blocksHigh; ++by)
        {
            cancellation.ThrowIfCancellationRequested();
            int yBase = by << 2;
            int yCount = Math.Min(4, height - yBase);
            int rowBlockOffset = by * blocksWide;
            for (int bx = 0; bx < blocksWide; ++bx)
            {
                ReadOnlySpan<byte> block = src.Slice((rowBlockOffset + bx) * 16, 16);
                BuildColorPalette(block[8..], palette, isBc1: false);
                uint indices = (uint)(block[12] | (block[13] << 8) | (block[14] << 16) | (block[15] << 24));
                int xBase = bx << 2;
                int xCount = Math.Min(4, width - xBase);
                for (int y = 0; y < yCount; ++y)
                {
                    int rowStart = (yBase + y) * width + xBase;
                    uint rowIndices = indices >> (y * 8);
                    ushort alphaRow = (ushort)(block[y * 2] | (block[y * 2 + 1] << 8));
                    for (int x = 0; x < xCount; ++x)
                    {
                        uint rgb = palette[(int)((rowIndices >> (x * 2)) & 3)] & 0x00FFFFFFu;
                        uint a = alphaTable[(alphaRow >> (x * 4)) & 0xf];
                        dstPixels[rowStart + x] = rgb | (a << 24);
                    }
                }
            }
        }
    }

    public static void DecodeBc3(ReadOnlySpan<byte> src, int width, int height, Span<byte> rgba,
        CancellationToken cancellation = default)
    {
        int blocksWide = (width + 3) >> 2;
        int blocksHigh = (height + 3) >> 2;
        if (src.Length < (long)blocksWide * blocksHigh * 16)
            throw new InvalidDataException("block-compressed mip is truncated");
        Span<uint> dstPixels = MemoryMarshal.Cast<byte, uint>(rgba);
        Span<uint> palette = stackalloc uint[4];
        Span<byte> alphaPalette = stackalloc byte[8];
        for (int by = 0; by < blocksHigh; ++by)
        {
            cancellation.ThrowIfCancellationRequested();
            int yBase = by << 2;
            int yCount = Math.Min(4, height - yBase);
            int rowBlockOffset = by * blocksWide;
            for (int bx = 0; bx < blocksWide; ++bx)
            {
                ReadOnlySpan<byte> block = src.Slice((rowBlockOffset + bx) * 16, 16);
                BuildBc4Palette(block, alphaPalette);
                ulong alphaBits = Read48(block[2..]);
                BuildColorPalette(block[8..], palette, isBc1: false);
                uint indices = (uint)(block[12] | (block[13] << 8) | (block[14] << 16) | (block[15] << 24));
                int xBase = bx << 2;
                int xCount = Math.Min(4, width - xBase);
                if (xCount == 4 && yCount == 4)
                {
                    int rowStart = yBase * width + xBase;
                    for (int y = 0; y < 4; ++y)
                    {
                        dstPixels[rowStart] = (palette[(int)(indices & 3)] & 0x00FFFFFFu) | ((uint)alphaPalette[(int)(alphaBits & 7)] << 24);
                        dstPixels[rowStart + 1] = (palette[(int)((indices >> 2) & 3)] & 0x00FFFFFFu) | ((uint)alphaPalette[(int)((alphaBits >> 3) & 7)] << 24);
                        dstPixels[rowStart + 2] = (palette[(int)((indices >> 4) & 3)] & 0x00FFFFFFu) | ((uint)alphaPalette[(int)((alphaBits >> 6) & 7)] << 24);
                        dstPixels[rowStart + 3] = (palette[(int)((indices >> 6) & 3)] & 0x00FFFFFFu) | ((uint)alphaPalette[(int)((alphaBits >> 9) & 7)] << 24);
                        indices >>= 8;
                        alphaBits >>= 12;
                        rowStart += width;
                    }
                }
                else
                {
                    for (int y = 0; y < yCount; ++y)
                    {
                        int rowStart = (yBase + y) * width + xBase;
                        uint rowIndices = indices >> (y * 8);
                        ulong rowAlpha = alphaBits >> (y * 12);
                        for (int x = 0; x < xCount; ++x)
                        {
                            uint rgb = palette[(int)((rowIndices >> (x * 2)) & 3)] & 0x00FFFFFFu;
                            uint a = alphaPalette[(int)((rowAlpha >> (x * 3)) & 7)];
                            dstPixels[rowStart + x] = rgb | (a << 24);
                        }
                    }
                }
            }
        }
    }

    public static void DecodeBc5(ReadOnlySpan<byte> src, int width, int height, Span<byte> rgba,
        CancellationToken cancellation = default)
    {
        int blocksWide = (width + 3) >> 2;
        int blocksHigh = (height + 3) >> 2;
        if (src.Length < (long)blocksWide * blocksHigh * 16)
            throw new InvalidDataException("block-compressed mip is truncated");
        Span<uint> dstPixels = MemoryMarshal.Cast<byte, uint>(rgba);
        Span<byte> rPalette = stackalloc byte[8];
        Span<byte> gPalette = stackalloc byte[8];
        for (int by = 0; by < blocksHigh; ++by)
        {
            cancellation.ThrowIfCancellationRequested();
            int yBase = by << 2;
            int yCount = Math.Min(4, height - yBase);
            int rowBlockOffset = by * blocksWide;
            for (int bx = 0; bx < blocksWide; ++bx)
            {
                ReadOnlySpan<byte> block = src.Slice((rowBlockOffset + bx) * 16, 16);
                BuildBc4Palette(block, rPalette);
                ulong rBits = Read48(block[2..]);
                BuildBc4Palette(block[8..], gPalette);
                ulong gBits = Read48(block[10..]);
                int xBase = bx << 2;
                int xCount = Math.Min(4, width - xBase);
                if (xCount == 4 && yCount == 4)
                {
                    int rowStart = yBase * width + xBase;
                    for (int y = 0; y < 4; ++y)
                    {
                        dstPixels[rowStart] = 0xFF000000u | rPalette[(int)(rBits & 7)] | ((uint)gPalette[(int)(gBits & 7)] << 8);
                        dstPixels[rowStart + 1] = 0xFF000000u | rPalette[(int)((rBits >> 3) & 7)] | ((uint)gPalette[(int)((gBits >> 3) & 7)] << 8);
                        dstPixels[rowStart + 2] = 0xFF000000u | rPalette[(int)((rBits >> 6) & 7)] | ((uint)gPalette[(int)((gBits >> 6) & 7)] << 8);
                        dstPixels[rowStart + 3] = 0xFF000000u | rPalette[(int)((rBits >> 9) & 7)] | ((uint)gPalette[(int)((gBits >> 9) & 7)] << 8);
                        rBits >>= 12;
                        gBits >>= 12;
                        rowStart += width;
                    }
                }
                else
                {
                    for (int y = 0; y < yCount; ++y)
                    {
                        int rowStart = (yBase + y) * width + xBase;
                        ulong rowR = rBits >> (y * 12);
                        ulong rowG = gBits >> (y * 12);
                        for (int x = 0; x < xCount; ++x)
                            dstPixels[rowStart + x] = 0xFF000000u | rPalette[(int)((rowR >> (x * 3)) & 7)] | ((uint)gPalette[(int)((rowG >> (x * 3)) & 7)] << 8);
                    }
                }
            }
        }
    }

    // D3DXDecodeBC1 (DirectXTex BC.cpp DecodeBC1): pre-pack the 4 RGBA8 palette entries once per block.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void BuildColorPalette(ReadOnlySpan<byte> block, Span<uint> palette, bool isBc1)
    {
        ushort c0 = (ushort)(block[0] | (block[1] << 8));
        ushort c1 = (ushort)(block[2] | (block[3] << 8));

        float r0 = ((c0 >> 11) & 0x1f) * (1.0f / 31.0f);
        float g0 = ((c0 >> 5) & 0x3f) * (1.0f / 63.0f);
        float b0 = (c0 & 0x1f) * (1.0f / 31.0f);

        float r1 = ((c1 >> 11) & 0x1f) * (1.0f / 31.0f);
        float g1 = ((c1 >> 5) & 0x3f) * (1.0f / 63.0f);
        float b1 = (c1 & 0x1f) * (1.0f / 31.0f);

        palette[0] = PackRgba(Store(r0), Store(g0), Store(b0), 255);
        palette[1] = PackRgba(Store(r1), Store(g1), Store(b1), 255);
        if (!isBc1 || c0 > c1)
        {
            palette[2] = PackRgba(
                Store(Lerp(r0, r1, 1.0f / 3.0f)),
                Store(Lerp(g0, g1, 1.0f / 3.0f)),
                Store(Lerp(b0, b1, 1.0f / 3.0f)),
                255);
            palette[3] = PackRgba(
                Store(Lerp(r0, r1, 2.0f / 3.0f)),
                Store(Lerp(g0, g1, 2.0f / 3.0f)),
                Store(Lerp(b0, b1, 2.0f / 3.0f)),
                255);
        }
        else
        {
            palette[2] = PackRgba(
                Store(Lerp(r0, r1, 0.5f)),
                Store(Lerp(g0, g1, 0.5f)),
                Store(Lerp(b0, b1, 0.5f)),
                255);
            palette[3] = 0u;
        }
    }

    // D3DX_BC4U::Decode (DirectXTex BC4BC5.cpp): pre-pack the 8-entry byte palette once per block.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void BuildBc4Palette(ReadOnlySpan<byte> block, Span<byte> palette)
    {
        byte b0 = block[0];
        byte b1 = block[1];
        float r0 = b0 * (1.0f / 255.0f);
        float r1 = b1 * (1.0f / 255.0f);
        palette[0] = Store(r0);
        palette[1] = Store(r1);
        if (b0 > b1)
        {
            for (int i = 1; i < 7; ++i)
                palette[i + 1] = Store((r0 * (7 - i) + r1 * i) * (1.0f / 7.0f));
        }
        else
        {
            for (int i = 1; i < 5; ++i)
                palette[i + 1] = Store((r0 * (5 - i) + r1 * i) * (1.0f / 5.0f));
            palette[6] = 0;
            palette[7] = 255;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ulong Read48(ReadOnlySpan<byte> s) =>
        (ulong)s[0] | ((ulong)s[1] << 8) | ((ulong)s[2] << 16) |
        ((ulong)s[3] << 24) | ((ulong)s[4] << 32) | ((ulong)s[5] << 40);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint PackRgba(byte r, byte g, byte b, byte a) =>
        (uint)r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>XMStoreUByteN4 semantics: saturate, scale by 255, round to nearest even.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte Store(float v)
    {
        if (!(v > 0.0f))
            return 0;
        if (v >= 1.0f)
            return 255;
        return (byte)MathF.Round(v * 255.0f, MidpointRounding.ToEven);
    }
}
