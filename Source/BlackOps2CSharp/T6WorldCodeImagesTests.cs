using System.Buffers.Binary;
using Ferrite.Managed;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6WorldCodeImagesTests
{
    [HudSuite("world-code-images")]
    static void CheckWorldCodeImages(T6HudRig rig)
    {
        CheckLinearDxgiFormatMapping(rig);
        CheckCubeTranspositionRgba8(rig);
        CheckCubeTranspositionBc1AndBc3(rig);
        CheckModelLightingVolumeAndPatchAddressing(rig);
        CheckBuiltinFallbacksAndLightmapFallback(rig);
        CheckLiveMpRaidExtractionAndDeduplication(rig);
    }

    static void CheckLinearDxgiFormatMapping(T6HudRig rig)
    {
        (int Dxgi, WorldProgramFormat Expected, bool Swizzle)[] expectedMappings =
        [
            (71, WorldProgramFormat.Bc1, false),
            (72, WorldProgramFormat.Bc1, false),
            (74, WorldProgramFormat.Bc2, false),
            (75, WorldProgramFormat.Bc2, false),
            (77, WorldProgramFormat.Bc3, false),
            (78, WorldProgramFormat.Bc3, false),
            (83, WorldProgramFormat.Bc5, false),
            (28, WorldProgramFormat.Rgba8, false),
            (29, WorldProgramFormat.Rgba8, false),
            (87, WorldProgramFormat.Rgba8, true),
            (91, WorldProgramFormat.Rgba8, true),
        ];

        foreach (var (dxgi, expected, swizzle) in expectedMappings)
        {
            bool mapped = T6WorldCodeImages.TryMapRetailDxgiToLinearFormat(dxgi, out var actual);
            rig.Check(mapped && actual == expected && !T6WorldCodeImages.IsSrgbFormat(actual) &&
                      T6WorldCodeImages.RequiresBgraToRgbaSwizzle(dxgi) == swizzle,
                $"DXGI {dxgi} maps strictly to linear {expected} (swizzle={swizzle}, never *Srgb)");
        }

        // Sweep DXGI format space 0..140 to guarantee no *Srgb variant is ever returned.
        bool anySrgb = false;
        for (int dxgi = 0; dxgi <= 140; ++dxgi)
        {
            if (T6WorldCodeImages.TryMapRetailDxgiToLinearFormat(dxgi, out var fmt) &&
                T6WorldCodeImages.IsSrgbFormat(fmt))
            {
                anySrgb = true;
            }
        }
        rig.Check(!anySrgb, "TryMapRetailDxgiToLinearFormat never returns any *Srgb WorldProgramFormat across DXGI 0..140");

        // Unsupported formats return false.
        int[] unsupported = [0, 2, 10, 40, 65, 84, 98, 99, -1];
        foreach (int dxgi in unsupported)
        {
            rig.Check(!T6WorldCodeImages.TryMapRetailDxgiToLinearFormat(dxgi, out _),
                $"unsupported DXGI format {dxgi} is rejected");
        }

        // PreparedTextureData itself must refuse *Srgb formats.
        bool rejectedSrgb = false;
        try
        {
            _ = new PreparedTextureData("bad_srgb", WorldProgramFormat.Bc3Srgb, WorldProgramTextureDimension.Texture2D,
                [new WorldProgramMip(4, 4, 16, new byte[16])]);
        }
        catch (InvalidDataException)
        {
            rejectedSrgb = true;
        }
        rig.Check(rejectedSrgb, "PreparedTextureData rejects *Srgb formats");

        // Verify BGRA -> RGBA in-place swizzle.
        byte[] bgra = [0x11, 0x22, 0x33, 0x44, 0xAA, 0xBB, 0xCC, 0xDD];
        T6WorldCodeImages.SwizzleBgraToRgba(bgra);
        rig.Check(bgra.SequenceEqual(new byte[] { 0x33, 0x22, 0x11, 0x44, 0xCC, 0xBB, 0xAA, 0xDD }),
            "SwizzleBgraToRgba swaps B and R channels while preserving G and A");
    }

    static void CheckCubeTranspositionRgba8(T6HudRig rig)
    {
        // 4x4 RGBA8 cube, 3 mips: mip 0 = 4x4 (64B), mip 1 = 2x2 (16B), mip 2 = 1x1 (4B). Face stride = 84B, total = 504B.
        int[] mipSizes = [4, 2, 1];
        int[] mipBytesPerFace = [64, 16, 4];
        int faceStride = 64 + 16 + 4;
        byte[] faceMajor = new byte[faceStride * 6];

        // Fill each (face, level, byteIndex) with a unique deterministic byte.
        for (int face = 0; face < 6; ++face)
        {
            int offset = face * faceStride;
            for (int level = 0; level < mipSizes.Length; ++level)
            {
                for (int b = 0; b < mipBytesPerFace[level]; ++b)
                    faceMajor[offset++] = unchecked((byte)((face * 41) ^ (level * 73) ^ (b * 7 + 3)));
            }
        }

        WorldProgramMip[] mips = T6WorldCodeImages.TransposeCubeFaceMajorToMipMajor(
            WorldProgramFormat.Rgba8, size: 4, mipCount: 3, faceMajor);

        rig.CheckEqual(mips.Length, 3, "RGBA8 cube transposition produces 3 mip levels");
        bool allBytesMatch = true;
        for (int level = 0; level < 3; ++level)
        {
            int s = mipSizes[level];
            int slice = mipBytesPerFace[level];
            rig.Check(mips[level].Width == s && mips[level].Height == s && mips[level].Depth == 6 &&
                      mips[level].RowPitch == s * 4 && mips[level].Bytes.Length == slice * 6,
                $"RGBA8 cube mip {level} descriptor is {s}x{s}x6 pitch={s * 4} bytes={slice * 6}");

            ReadOnlySpan<byte> span = mips[level].Bytes.Span;
            for (int face = 0; face < 6; ++face)
            {
                for (int b = 0; b < slice; ++b)
                {
                    byte expected = unchecked((byte)((face * 41) ^ (level * 73) ^ (b * 7 + 3)));
                    if (span[face * slice + b] != expected)
                        allBytesMatch = false;
                }
            }
        }
        rig.Check(allBytesMatch, "RGBA8 multi-mip cubemap face-major -> mip-major transposition matches byte-for-byte");

        // Also verify BGRA->RGBA swizzle option on 2x2 2-mip cube.
        byte[] bgraFaceMajor = new byte[(16 + 4) * 6];
        for (int face = 0; face < 6; ++face)
        {
            int baseOff = face * 20;
            for (int p = 0; p < 5; ++p)
            {
                bgraFaceMajor[baseOff + p * 4 + 0] = (byte)(10 + face); // B
                bgraFaceMajor[baseOff + p * 4 + 1] = (byte)(20 + p);    // G
                bgraFaceMajor[baseOff + p * 4 + 2] = (byte)(30 + face); // R
                bgraFaceMajor[baseOff + p * 4 + 3] = 255;               // A
            }
        }
        WorldProgramMip[] swizzled = T6WorldCodeImages.TransposeCubeFaceMajorToMipMajor(
            WorldProgramFormat.Rgba8, size: 2, mipCount: 2, bgraFaceMajor, swizzleBgraToRgba: true);
        ReadOnlySpan<byte> mip1 = swizzled[1].Bytes.Span;
        rig.Check(mip1[5 * 4 + 0] == 35 && mip1[5 * 4 + 1] == 24 && mip1[5 * 4 + 2] == 15 && mip1[5 * 4 + 3] == 255,
            "RGBA8 cubemap transposition applies BGRA->RGBA swizzle accurately");
    }

    static void CheckCubeTranspositionBc1AndBc3(T6HudRig rig)
    {
        // BC1 8x8, 4 mips: 8x8 -> 2x2 blocks (32B, pitch 16), 4x4 -> 1x1 (8B, pitch 8), 2x2 -> 1x1 (8B, pitch 8), 1x1 -> 1x1 (8B, pitch 8).
        CheckCompressedCubeTransposition(
            rig, WorldProgramFormat.Bc1, size: 8, mipCount: 4,
            expectedSizes: [8, 4, 2, 1],
            expectedPitches: [16, 8, 8, 8],
            expectedFaceBytes: [32, 8, 8, 8]);

        // BC3 8x8, 4 mips: 8x8 -> 2x2 blocks (64B, pitch 32), 4x4 -> 1x1 (16B, pitch 16), 2x2 -> 1x1 (16B, pitch 16), 1x1 -> 1x1 (16B, pitch 16).
        CheckCompressedCubeTransposition(
            rig, WorldProgramFormat.Bc3, size: 8, mipCount: 4,
            expectedSizes: [8, 4, 2, 1],
            expectedPitches: [32, 16, 16, 16],
            expectedFaceBytes: [64, 16, 16, 16]);

        // Truncated input throws InvalidDataException.
        bool rejectedTruncated = false;
        try
        {
            _ = T6WorldCodeImages.TransposeCubeFaceMajorToMipMajor(
                WorldProgramFormat.Bc3, size: 8, mipCount: 4, new byte[100]);
        }
        catch (InvalidDataException)
        {
            rejectedTruncated = true;
        }
        rig.Check(rejectedTruncated, "truncated face-major cubemap throws InvalidDataException");
    }

    static void CheckCompressedCubeTransposition(
        T6HudRig rig,
        WorldProgramFormat format,
        int size,
        int mipCount,
        int[] expectedSizes,
        int[] expectedPitches,
        int[] expectedFaceBytes)
    {
        int faceStride = 0;
        for (int i = 0; i < mipCount; ++i)
            faceStride += expectedFaceBytes[i];

        byte[] faceMajor = new byte[faceStride * 6];
        for (int face = 0; face < 6; ++face)
        {
            int offset = face * faceStride;
            for (int level = 0; level < mipCount; ++level)
            {
                for (int b = 0; b < expectedFaceBytes[level]; ++b)
                    faceMajor[offset++] = unchecked((byte)((face * 37) + (level * 59) + (b * 11) + 5));
            }
        }

        WorldProgramMip[] mips = T6WorldCodeImages.TransposeCubeFaceMajorToMipMajor(format, size, mipCount, faceMajor);
        rig.CheckEqual(mips.Length, mipCount, $"{format} cube transposition produces {mipCount} mip levels");

        bool exact = true;
        for (int level = 0; level < mipCount; ++level)
        {
            int s = expectedSizes[level];
            int pitch = expectedPitches[level];
            int slice = expectedFaceBytes[level];
            if (mips[level].Width != s || mips[level].Height != s || mips[level].Depth != 6 ||
                mips[level].RowPitch != pitch || mips[level].Bytes.Length != slice * 6)
            {
                exact = false;
            }
            ReadOnlySpan<byte> span = mips[level].Bytes.Span;
            for (int face = 0; face < 6; ++face)
            {
                for (int b = 0; b < slice; ++b)
                {
                    byte expected = unchecked((byte)((face * 37) + (level * 59) + (b * 11) + 5));
                    if (span[face * slice + b] != expected)
                        exact = false;
                }
            }
        }
        rig.Check(exact, $"{format} multi-mip cubemap face-major -> mip-major transposition matches byte-for-byte (including 2x2 and 1x1 block mips)");
    }

    static void CheckModelLightingVolumeAndPatchAddressing(T6HudRig rig)
    {
        PreparedTextureData ml = T6WorldCodeImages.CreateNeutralModelLightingData();
        rig.Check(ml.Name == "$model_lighting" &&
                  ml.Format == WorldProgramFormat.Rgba8 &&
                  ml.Dimension == WorldProgramTextureDimension.Texture3D &&
                  ml.Mips.Count == 1 &&
                  ml.Mips[0].Width == 512 &&
                  ml.Mips[0].Height == 256 &&
                  ml.Mips[0].Depth == 4 &&
                  ml.Mips[0].RowPitch == 2048 &&
                  ml.TotalBytes == 2_097_152 &&
                  ml.Mips[0].Bytes.Length == 2_097_152,
            "$model_lighting descriptor is 512x256x4 Rgba8 Texture3D (2,097,152 bytes, rowPitch=2048)");

        // Verify WriteModelLightingPatch places handle 130 at (bx=4, by=4, z=0..3), matching EncodeStaticModelLightingCoordsAndVis(130).
        byte[] volume = new byte[T6WorldCodeImages.ModelLightingTotalBytes];
        uint[] patch = new uint[64];
        for (int i = 0; i < 64; ++i)
            patch[i] = 0xFF000000u | (uint)(i * 0x010203);

        T6WorldCodeImages.WriteModelLightingPatch(volume, lightingHandle: 130, patch);
        // k=2, j=3, i=1 -> x = 4 + 1 = 5, y = 4 + 3 = 7, z = 2.
        int pixelIdx = (2 * 256 + 7) * 512 + 5;
        uint readBack = BinaryPrimitives.ReadUInt32LittleEndian(volume.AsSpan(pixelIdx * 4, 4));
        rig.CheckEqual(readBack, patch[2 * 16 + 3 * 4 + 1],
            "WriteModelLightingPatch writes 4x4x4 patch at exact 1-based handle coordinates matching EncodeStaticModelLightingCoordsAndVis");
    }

    static void CheckBuiltinFallbacksAndLightmapFallback(T6HudRig rig)
    {
        using var images = new T6WorldCodeImages();

        rig.Check(images.BlackPrepared.Format == WorldProgramFormat.Rgba8 &&
                  images.BlackPrepared.Dimension == WorldProgramTextureDimension.Texture2D &&
                  images.BlackPrepared.TotalBytes == 4 &&
                  images.BlackPrepared.Mips[0].Bytes.Span.SequenceEqual(new byte[] { 0, 0, 0, 255 }),
            "Black 1x1 fallback is RGBA8 (0, 0, 0, 255)");

        rig.Check(images.WhitePrepared.Format == WorldProgramFormat.Rgba8 &&
                  images.WhitePrepared.Dimension == WorldProgramTextureDimension.Texture2D &&
                  images.WhitePrepared.TotalBytes == 4 &&
                  images.WhitePrepared.Mips[0].Bytes.Span.SequenceEqual(new byte[] { 255, 255, 255, 255 }),
            "White 1x1 fallback is RGBA8 (255, 255, 255, 255)");

        rig.Check(images.IdentityNormalPrepared.Format == WorldProgramFormat.Rgba8 &&
                  images.IdentityNormalPrepared.Dimension == WorldProgramTextureDimension.Texture2D &&
                  images.IdentityNormalPrepared.TotalBytes == 4 &&
                  images.IdentityNormalPrepared.Mips[0].Bytes.Span.SequenceEqual(new byte[] { 128, 128, 255, 255 }),
            "IdentityNormal 1x1 fallback is RGBA8 (128, 128, 255, 255)");

        rig.Check(ReferenceEquals(images.GetLightmapSecondaryPrepared(31), images.WhitePrepared) &&
                  ReferenceEquals(images.GetLightmapSecondaryPrepared(-1), images.WhitePrepared) &&
                  ReferenceEquals(images.GetLightmapSecondaryPrepared(5), images.WhitePrepared),
            "lightmapIndex == 31 and out-of-range indices resolve to WhitePrepared fallback");
    }

    static void CheckLiveMpRaidExtractionAndDeduplication(T6HudRig rig)
    {
        XAssetDatabase db = rig.Game.Database;
        XMemory mem = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld).First(e => !db.IsDefault(XAssetType.GfxWorld, e.Name)).Header;

        using var worldImages = T6WorldCodeImages.PrepareForWorld(db, gfxWorld);

        // 1. Lightmap secondaries: mp_raid has 1x 512x3072 R8G8B8A8_UNORM (6,291,456 bytes).
        rig.CheckEqual(worldImages.LightmapSecondariesPrepared.Count, 1, "mp_raid has 1 lightmap secondary");
        PreparedTextureData lmap0 = worldImages.LightmapSecondariesPrepared[0];
        rig.Check(lmap0.Format == WorldProgramFormat.Rgba8 &&
                  lmap0.Dimension == WorldProgramTextureDimension.Texture2D &&
                  lmap0.Mips[0].Width == 512 &&
                  lmap0.Mips[0].Height == 3072 &&
                  lmap0.TotalBytes == 6_291_456,
            $"mp_raid lightmap secondary 0 is 512x3072 linear Rgba8 ({lmap0.TotalBytes} bytes)");
        rig.Check(ReferenceEquals(worldImages.GetLightmapSecondaryPrepared(0), lmap0) &&
                  ReferenceEquals(worldImages.GetLightmapSecondaryPrepared(31), worldImages.WhitePrepared),
            "mp_raid lightmap index 0 returns map lightmap; index 31 returns White fallback");

        // 2. Reflection probes: mp_raid has 29x BC3 Cube (28x 128x128 + 1x 4x4 = 3,674,784 bytes).
        rig.CheckEqual(worldImages.ReflectionProbesPrepared.Count, 29, "mp_raid has 29 reflection probe cubemaps");
        int count128 = 0, count4 = 0;
        long totalProbeBytes = 0;
        bool allValidCubes = true;
        foreach (var probe in worldImages.ReflectionProbesPrepared)
        {
            if (probe.Dimension != WorldProgramTextureDimension.Cube ||
                probe.Format != WorldProgramFormat.Bc3 ||
                T6WorldCodeImages.IsSrgbFormat(probe.Format))
            {
                allValidCubes = false;
            }
            foreach (var mip in probe.Mips)
            {
                if (mip.Depth != 6)
                    allValidCubes = false;
            }
            if (probe.Mips[0].Width == 128 && probe.Mips[0].Height == 128) ++count128;
            else if (probe.Mips[0].Width == 4 && probe.Mips[0].Height == 4) ++count4;
            totalProbeBytes += probe.TotalBytes;
        }
        rig.Check(allValidCubes && count128 == 28 && count4 == 1 && totalProbeBytes == 3_674_784,
            $"mp_raid reflection probes are 28x 128x128 + 1x 4x4 linear Bc3 Cubes totaling {totalProbeBytes} bytes");

        // 3. $model_lighting: 512x256x4 Texture3D (2,097,152 bytes) populated from mp_raid's light grid.
        PreparedTextureData ml = worldImages.ModelLightingPrepared;
        rig.Check(ml.Dimension == WorldProgramTextureDimension.Texture3D &&
                  ml.Format == WorldProgramFormat.Rgba8 &&
                  ml.Mips.Count == 1 &&
                  ml.Mips[0].Width == 512 &&
                  ml.Mips[0].Height == 256 &&
                  ml.Mips[0].Depth == 4 &&
                  ml.TotalBytes == 2_097_152 &&
                  worldImages.StaticModelLightingHandles.Count > 0,
            $"mp_raid $model_lighting is 512x256x4 Texture3D (2,097,152 bytes) with {worldImages.StaticModelLightingHandles.Count} populated static-model lighting handles");

        // 4. Deduplication: re-preparing the same lightmap & reflection probe headers returns identical references and adds 0 bytes.
        int countBefore = worldImages.PreparedCount;
        long bytesBefore = worldImages.TotalPreparedBytes;
        uint draw = gfxWorld + L.GfxWorld.draw;
        uint lightmapsPtr = mem.U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.lightmaps);
        uint secondary0Header = mem.U32(lightmapsPtr + L.GfxLightmapArray.secondary);
        uint probesPtr = mem.U32(draw + L.GfxWorldDraw.field1_0x4);
        uint probe0Header = mem.U32(probesPtr + L.GfxReflectionProbe.reflectionImage);

        bool okLmap = worldImages.TryPrepareImage(db, secondary0Header, null, out var lmapAgain, out _);
        bool okProbe = worldImages.TryPrepareImage(db, probe0Header, null, out var probeAgain, out _);
        rig.Check(okLmap && okProbe &&
                  ReferenceEquals(lmapAgain, lmap0) &&
                  ReferenceEquals(probeAgain, worldImages.ReflectionProbesPrepared[0]) &&
                  worldImages.PreparedCount == countBefore &&
                  worldImages.TotalPreparedBytes == bytesBefore,
            "TryPrepareImage deduplicates repeated GfxImage headers without allocating duplicate texture data");
    }
}
