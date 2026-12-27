using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>Decodes T6 3-layer directional lightmaps into Ferrite's generic LIT1 directional baked-light atlases (atlas A and B).</summary>
internal sealed class T6WorldLightmaps
{
    // Ferrite's LIT1 codec bounds each atlas dimension at 8192.
    const int MaximumAtlasDimension = 8192;
    const int Gutter = 1;
    // Rec.709 luma weights, matching shaders/surface/sh.slang ShLumaDirectionFromGradients.
    const float LumaR = 0.2126f;
    const float LumaG = 0.7152f;
    const float LumaB = 0.0722f;

    readonly Placement[] placements_;

    T6WorldLightmaps(T6LightmapAtlas atlas, Placement[] placements)
    {
        Atlas = atlas;
        placements_ = placements;
    }

    public T6LightmapAtlas Atlas { get; }
    public int Count => placements_.Length;

    public Vector2 AtlasCoord(int index, Vector2 uv)
    {
        if ((uint)index >= (uint)placements_.Length)
            throw new InvalidDataException($"lightmap index {index} is outside {placements_.Length} lightmaps");
        Placement p = placements_[index];
        return new((p.X + Gutter + uv.X * p.Width) / Atlas.Width,
            (p.Y + Gutter + uv.Y * p.Height) / Atlas.Height);
    }

    public static T6WorldLightmaps? Extract(LoadedZone zone, uint gfxWorld, T6ImageSource images)
    {
        uint draw = gfxWorld + L.GfxWorld.draw;
        int count = zone.I32(draw + L.GfxWorldDraw.lightmapCount);
        if (count == 0)
            return null;
        if (count < 0 || count > 31)
            throw new InvalidDataException($"GfxWorld has invalid lightmapCount {count}");
        uint arrays = zone.U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.lightmaps);
        if (arrays == 0)
            throw new InvalidDataException($"GfxWorld has {count} lightmaps but no GfxLightmapArray array");

        var names = new string[count];
        for (int i = 0; i < count; ++i)
        {
            uint image = zone.U32(arrays + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.secondary);
            if (image == 0)
                throw new InvalidDataException($"GfxWorld lightmap {i} has no secondary image");
            names[i] = zone.String(zone.U32(image + L.GfxImage.name));
        }

        var decoded = new DirectionalImage[count];
        if (count >= 2)
        {
            // Extract runs inside XAssetDatabase.ReadSource (holding loadLock_ and hashCritSect_).
            // Capture pinned descriptors on this thread so Parallel.For workers never re-enter
            // database.Find/TextureLoad (which would deadlock on hashCritSect_) and cap concurrency
            // below T6IPak.MaximumConcurrentReads.
            var prepared = new T6ImageSource.PreparedCapture?[count];
            try
            {
                for (int i = 0; i < count; ++i)
                    prepared[i] = images.PrepareCapture(zone.Database, names[i], cube: false);
                var profile = T6ContentLoadingProfile.Current;
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, Math.Max(1, T6IPak.MaximumConcurrentReads / 2)),
                };
                Parallel.For(0, count, options, i =>
                {
                    using var binding = profile?.Bind();
                    var source = T6ImageSource.DecodePrepared2D(prepared[i]!)
                        ?? throw new InvalidDataException($"GfxWorld lightmap {i} image '{names[i]}' has no decodable pixels");
                    decoded[i] = DecodeDirectionalEncoding(source, names[i]);
                });
            }
            finally
            {
                for (int i = 0; i < count; ++i)
                    prepared[i]?.Dispose();
            }
        }
        else
        {
            for (int i = 0; i < count; ++i)
            {
                var source = images.Decode(zone.Database, names[i])
                    ?? throw new InvalidDataException($"GfxWorld lightmap {i} image '{names[i]}' has no decodable pixels");
                decoded[i] = DecodeDirectionalEncoding(source, names[i]);
            }
        }

        Placement[] placements = Pack(decoded, out int width, out int height);
        // Atlas A: E0 = pi * (B + 0.5 * D * |t|) per channel, alpha = retail layer 2 primary-light/sun visibility in [0, 1].
        // Atlas B: world-space luma direction d = (luma(0.5 * D) / luma(B + 0.5 * D * |t|)) * t (clamped |d| <= 1),
        // stored as round((d * 0.5 + 0.5) * 255) per channel, alpha 255. Texels no lightmap covers stay E0 = 0, vis = 1, d = 0.
        var atlasA = new byte[checked(width * height * 8)];
        var atlasB = new byte[checked(width * height * 4)];
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(atlasA).Fill(0x3C00_0000_0000_0000UL);
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(atlasB).Fill(0xFF808080U);
        if (decoded.Length >= 2)
            Parallel.For(0, decoded.Length, i => WriteWithGutter(decoded[i], placements[i], width, atlasA, atlasB));
        else
            for (int i = 0; i < decoded.Length; ++i)
                WriteWithGutter(decoded[i], placements[i], width, atlasA, atlasB);
        return new T6WorldLightmaps(new T6LightmapAtlas(width, height, atlasA, atlasB), placements);
    }

    /// <summary>
    /// Numeric check of the extracted atlases against the retail source images, with its own formula (not the extractor's
    /// code path): E0 = pi * (B + 0.5 * D * |t|), alpha = layer 2 visibility in [0, 1], and atlas B = luma-weighted
    /// world-space direction d * 0.5 + 0.5. Samples <paramref name="samplesPerImage"/> texels per lightmap image, checks
    /// the whole of atlas A (alpha in [0, 1], finite, non-negative) and atlas B (alpha 255), and returns a report;
    /// <paramref name="failures"/> counts every violation.
    /// </summary>
    internal static string Verify(LoadedZone zone, uint gfxWorld, T6ImageSource images, T6World world, int samplesPerImage,
        out int failures)
    {
        failures = 0;
        var report = new System.Text.StringBuilder();
        T6LightmapAtlas atlas = world.LightmapAtlas ?? throw new InvalidDataException("world has no lightmap atlas");
        uint draw = gfxWorld + L.GfxWorld.draw;
        int count = zone.I32(draw + L.GfxWorldDraw.lightmapCount);
        uint arrays = zone.U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.lightmaps);
        var sources = new T6DecodedImage[count];
        var layout = new DirectionalImage[count];
        for (int i = 0; i < count; ++i)
        {
            uint image = zone.U32(arrays + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.secondary);
            string name = zone.String(zone.U32(image + L.GfxImage.name));
            sources[i] = images.Decode(zone.Database, name) ?? throw new InvalidDataException($"lightmap image '{name}' has no pixels");
            int height = sources[i].Height / 3;
            layout[i] = new DirectionalImage(sources[i].Width, height, [], [], []);
        }
        Placement[] placements = Pack(layout, out int width, out int atlasHeight);
        if (width != atlas.Width || atlasHeight != atlas.Height)
        {
            report.AppendLine($"  FAIL atlas size {atlas.Width}x{atlas.Height} differs from the repacked {width}x{atlasHeight}");
            ++failures;
        }
        int badAlpha = 0, badFinite = 0, badB = 0, litTexels = 0, dirTexels = 0;
        for (int texel = 0; texel < atlas.Width * atlas.Height; ++texel)
        {
            float alpha = (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(atlas.AtlasA, texel * 8 + 6));
            if (!float.IsFinite(alpha) || alpha < 0f || alpha > 1f) ++badAlpha;
            bool lit = false;
            for (int c = 0; c < 3; ++c)
            {
                float v = (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(atlas.AtlasA, texel * 8 + c * 2));
                if (!float.IsFinite(v) || v < 0f) ++badFinite;
                lit |= v > 0f;
            }
            if (lit) ++litTexels;
            if (atlas.AtlasB[texel * 4 + 3] != 255) ++badB;
            if (atlas.AtlasB[texel * 4] != 128 || atlas.AtlasB[texel * 4 + 1] != 128 || atlas.AtlasB[texel * 4 + 2] != 128)
                ++dirTexels;
        }
        failures += (badAlpha != 0 ? 1 : 0) + (badFinite != 0 ? 1 : 0) + (badB != 0 ? 1 : 0);
        report.AppendLine($"  atlas {atlas.Width}x{atlas.Height}: texels with alpha outside [0,1]: {badAlpha}, non-finite/negative E0: {badFinite}, " +
            $"atlas B texels with alpha != 255: {badB}, texels with nonzero E0: {litTexels}, directional texels: {dirTexels}");
        double maxRelative = 0, sumRelative = 0, maxAlphaError = 0;
        int maxDirByteError = 0;
        long samples = 0;
        var random = new Random(12345);
        for (int i = 0; i < count; ++i)
        {
            T6DecodedImage src = sources[i];
            int h = src.Height / 3, plane = src.Width * h * 4;
            for (int n = 0; n < samplesPerImage; ++n)
            {
                int x = random.Next(src.Width), y = random.Next(h);
                int a = (y * src.Width + x) * 4;
                int layer2 = 2 * plane + a;
                double tx = src.Rgba[layer2] / 255.0 * 2.0 - 1.0;
                double ty = src.Rgba[layer2 + 1] / 255.0 * 2.0 - 1.0;
                double tz = src.Rgba[layer2 + 2] / 255.0 * 2.0 - 1.0;
                double tLen = Math.Sqrt(tx * tx + ty * ty + tz * tz);
                double expectedVis = src.Rgba[layer2 + 3] / 255.0;
                double[] b = new double[3], d = new double[3];
                int texelIndex = (placements[i].Y + Gutter + y) * atlas.Width + placements[i].X + Gutter + x;
                for (int c = 0; c < 3; ++c)
                {
                    b[c] = src.Rgba[a + c] / 255.0 / (src.Rgba[a + 3] / 255.0 + 1e-6);
                    d[c] = src.Rgba[plane + a + c] / 255.0 / (src.Rgba[plane + a + 3] / 255.0 + 1e-6);
                    double expected = Math.PI * (b[c] + 0.5 * d[c] * tLen);
                    int target = texelIndex * 8 + c * 2;
                    double actual = (double)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(atlas.AtlasA, target));
                    double relative = Math.Abs(actual - expected) / Math.Max(Math.Abs(expected), 1e-3);
                    maxRelative = Math.Max(maxRelative, relative);
                    sumRelative += relative;
                    ++samples;
                    // binary16 rounds to 11 significant bits: 2^-11 relative, plus a floor for subnormal values.
                    if (Math.Abs(actual - expected) > 1.0 / 1024.0 * Math.Abs(expected) + 1e-4) ++failures;
                }
                double actualVis = (double)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(atlas.AtlasA, texelIndex * 8 + 6));
                double visErr = Math.Abs(actualVis - expectedVis);
                maxAlphaError = Math.Max(maxAlphaError, visErr);
                if (visErr > 1.0 / 512.0 + 1e-4) ++failures;
                double meanLuma = LumaR * (b[0] + 0.5 * d[0] * tLen) + LumaG * (b[1] + 0.5 * d[1] * tLen) + LumaB * (b[2] + 0.5 * d[2] * tLen);
                double halfDirLuma = 0.5 * (LumaR * d[0] + LumaG * d[1] + LumaB * d[2]);
                double dx = 0, dy = 0, dz = 0;
                if (meanLuma > 1e-6 && tLen > 1e-6)
                {
                    double scale = halfDirLuma / meanLuma;
                    dx = tx * scale; dy = ty * scale; dz = tz * scale;
                    double dLen = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (dLen > 1.0) { dx /= dLen; dy /= dLen; dz /= dLen; }
                }
                int expBx = Math.Clamp((int)Math.Round((dx * 0.5 + 0.5) * 255.0), 0, 255);
                int expBy = Math.Clamp((int)Math.Round((dy * 0.5 + 0.5) * 255.0), 0, 255);
                int expBz = Math.Clamp((int)Math.Round((dz * 0.5 + 0.5) * 255.0), 0, 255);
                int errB = Math.Max(Math.Abs(atlas.AtlasB[texelIndex * 4] - expBx),
                    Math.Max(Math.Abs(atlas.AtlasB[texelIndex * 4 + 1] - expBy), Math.Abs(atlas.AtlasB[texelIndex * 4 + 2] - expBz)));
                maxDirByteError = Math.Max(maxDirByteError, errB);
                if (errB > 1) ++failures;
            }
        }
        report.AppendLine($"  {samples} sampled channel values over {count} lightmap images: max relative error {maxRelative:E3}, " +
            $"mean {sumRelative / Math.Max(samples, 1):E3} (binary16 limit about 4.9E-4), max vis error {maxAlphaError:E3}, max dir byte error {maxDirByteError}");
        int weighted = 0, outside = 0;
        foreach (T6Vertex vertex in world.Vertices)
        {
            if (vertex.LightmapWeight > 0f) ++weighted;
            if (vertex.LightmapCoord.X < 0f || vertex.LightmapCoord.X > 1f || vertex.LightmapCoord.Y < 0f || vertex.LightmapCoord.Y > 1f) ++outside;
        }
        report.AppendLine($"  vertices: {world.Vertices.Count}, lightmap weight 1: {weighted}, coordinate outside [0,1]: {outside}");
        if (weighted == 0 || outside != 0) ++failures;
        return report.ToString();
    }

    // Retail world pixel shaders (verified on zm_transit wpc/ lit_sm_* PS 06F3301094E0EA47) evaluate
    //   L(N) = B + D * saturate(dot(t, N))
    // with world-space direction t = layer2.rgb * 2 - 1 and baked primary-light / sun visibility v = layer2.a.
    // Ferrite's LIT1 directional lightmap (shaders/surface/lightmap.slang, sh.slang) evaluates
    //   E(N) = E0 * max(1 + dot(d, N), 0)  (irradiance = pi * radiance),  sun_visibility = AtlasA.a.
    // Matching the two poles N = +t_hat (B + D*|t|) and N = -t_hat (B) gives:
    //   E0 = pi * (B + 0.5 * D * |t|),  d = (luma(0.5 * D) / luma(B + 0.5 * D * |t|)) * t  (length-clamped to 1).
    static void WriteWithGutter(DirectionalImage image, Placement placement, int atlasWidth, byte[] atlasA, byte[] atlasB)
    {
        for (int y = -Gutter; y < image.Height + Gutter; ++y)
        {
            int sourceY = Math.Clamp(y, 0, image.Height - 1);
            for (int x = -Gutter; x < image.Width + Gutter; ++x)
            {
                int sourceX = Math.Clamp(x, 0, image.Width - 1);
                int source = (sourceY * image.Width + sourceX) * 4;
                int texel = (placement.Y + Gutter + y) * atlasWidth + placement.X + Gutter + x;
                int targetA = texel * 8;
                int targetB = texel * 4;

                float tx = image.DirectionVis[source];
                float ty = image.DirectionVis[source + 1];
                float tz = image.DirectionVis[source + 2];
                float vis = image.DirectionVis[source + 3];
                float tLen = MathF.Sqrt(tx * tx + ty * ty + tz * tz);

                float b0 = image.Base[source], b1 = image.Base[source + 1], b2 = image.Base[source + 2];
                float d0 = image.Directional[source], d1 = image.Directional[source + 1], d2 = image.Directional[source + 2];
                float m0 = b0 + 0.5f * d0 * tLen;
                float m1 = b1 + 0.5f * d1 * tLen;
                float m2 = b2 + 0.5f * d2 * tLen;

                WriteHalf(atlasA, targetA, Math.Clamp(MathF.PI * m0, 0f, 65504f));
                WriteHalf(atlasA, targetA + 2, Math.Clamp(MathF.PI * m1, 0f, 65504f));
                WriteHalf(atlasA, targetA + 4, Math.Clamp(MathF.PI * m2, 0f, 65504f));
                WriteHalf(atlasA, targetA + 6, Math.Clamp(vis, 0f, 1f));

                float meanLuma = LumaR * m0 + LumaG * m1 + LumaB * m2;
                float halfDirLuma = 0.5f * (LumaR * d0 + LumaG * d1 + LumaB * d2);
                if (meanLuma > 1e-6f && tLen > 1e-6f)
                {
                    float scale = halfDirLuma / meanLuma;
                    float dx = tx * scale;
                    float dy = ty * scale;
                    float dz = tz * scale;
                    float dLen = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (dLen > 1f)
                    {
                        float inv = 1f / dLen;
                        dx *= inv;
                        dy *= inv;
                        dz *= inv;
                    }
                    atlasB[targetB] = (byte)Math.Clamp((int)MathF.Round((dx * 0.5f + 0.5f) * 255f), 0, 255);
                    atlasB[targetB + 1] = (byte)Math.Clamp((int)MathF.Round((dy * 0.5f + 0.5f) * 255f), 0, 255);
                    atlasB[targetB + 2] = (byte)Math.Clamp((int)MathF.Round((dz * 0.5f + 0.5f) * 255f), 0, 255);
                }
                else
                {
                    atlasB[targetB] = 128;
                    atlasB[targetB + 1] = 128;
                    atlasB[targetB + 2] = 128;
                }
                atlasB[targetB + 3] = 255;
            }
        }
    }

    static void WriteHalf(byte[] dst, int offset, float value)
    {
        ushort bits = BitConverter.HalfToUInt16Bits((Half)value);
        dst[offset] = (byte)bits;
        dst[offset + 1] = (byte)(bits >> 8);
    }

    // T6 source packing ends here. Ferrite receives decoded LIT1 directional irradiance + static visibility with no
    // knowledge of the retail three-layer texture layout:
    //   layer 0 (top):    RGBM base radiance B = rgb / (a + 1e-6)
    //   layer 1 (middle): RGBM directional radiance D = rgb / (a + 1e-6)
    //   layer 2 (bottom): rgb * 2 - 1 = world-space direction t, a = baked primary-light / sun visibility in [0, 1].
    static DirectionalImage DecodeDirectionalEncoding(T6DecodedImage source, string name)
    {
        if (source.Height % 3 != 0)
            throw new InvalidDataException($"GfxWorld lightmap image '{name}' height {source.Height} is not three equal layers");
        int height = source.Height / 3;
        var baseRadiance = new float[checked(source.Width * height * 4)];
        var directionalRadiance = new float[baseRadiance.Length];
        var directionVis = new float[baseRadiance.Length];
        int layerBytes = checked(source.Width * height * 4);
        int bottomOffset = checked(layerBytes * 2);
        for (int i = 0; i < baseRadiance.Length; i += 4)
        {
            int middle = i + layerBytes;
            int bottom = i + bottomOffset;
            float topAlpha = source.Rgba[i + 3] / 255f + 1e-6f;
            float middleAlpha = source.Rgba[middle + 3] / 255f + 1e-6f;
            for (int channel = 0; channel < 3; ++channel)
            {
                baseRadiance[i + channel] = source.Rgba[i + channel] / 255f / topAlpha;
                directionalRadiance[i + channel] = source.Rgba[middle + channel] / 255f / middleAlpha;
                directionVis[i + channel] = source.Rgba[bottom + channel] / 255f * 2f - 1f;
            }
            baseRadiance[i + 3] = 1f;
            directionalRadiance[i + 3] = 1f;
            directionVis[i + 3] = source.Rgba[bottom + 3] / 255f;
        }
        return new DirectionalImage(source.Width, height, baseRadiance, directionalRadiance, directionVis);
    }

    static Placement[] Pack(DirectionalImage[] images, out int atlasWidth, out int atlasHeight)
    {
        var result = new Placement[images.Length];
        int x = 0, y = 0, rowHeight = 0, usedWidth = 0;
        for (int i = 0; i < images.Length; ++i)
        {
            int width = checked(images[i].Width + Gutter * 2);
            int height = checked(images[i].Height + Gutter * 2);
            if (width > MaximumAtlasDimension || height > MaximumAtlasDimension)
                throw new InvalidDataException($"lightmap {i} is too large for the {MaximumAtlasDimension}-pixel atlas bound");
            if (x != 0 && x + width > MaximumAtlasDimension)
            {
                y = checked(y + rowHeight);
                x = 0;
                rowHeight = 0;
            }
            if (y + height > MaximumAtlasDimension)
                throw new InvalidDataException($"{images.Length} lightmaps do not fit in a {MaximumAtlasDimension}x{MaximumAtlasDimension} atlas");
            result[i] = new Placement(x, y, images[i].Width, images[i].Height);
            x += width;
            rowHeight = Math.Max(rowHeight, height);
            usedWidth = Math.Max(usedWidth, x);
        }
        atlasWidth = usedWidth;
        atlasHeight = checked(y + rowHeight);
        return result;
    }

    readonly record struct DirectionalImage(int Width, int Height, float[] Base, float[] Directional, float[] DirectionVis);
    readonly record struct Placement(int X, int Y, int Width, int Height);
}
