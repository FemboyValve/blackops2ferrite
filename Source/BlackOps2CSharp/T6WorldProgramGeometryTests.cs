using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6WorldProgramGeometryTests
{
    [HudSuite("world-program-geometry")]
    static void CheckWorldProgramGeometry(T6HudRig rig)
    {
        CheckLiveMpRaidVertexLayouts(rig);
        CheckLiveMpRaidBspExtractionAndBatching(rig);
        CheckLiveMpRaidStaticModelExtraction(rig);
        CheckSyntheticExtractionAndValidationFailures(rig);
    }

    static void CheckLiveMpRaidVertexLayouts(T6HudRig rig)
    {
        var db = rig.Game.Database;
        var M = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld).First().Header;
        var assets = new T6UiAssets(db);
        var matCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMat(uint ptr) => matCache.TryGetValue(ptr, out var m) ? m : (matCache[ptr] = assets.MaterialAt(ptr));

        CollectDrawnMpRaidDomains(M, gfxWorld, GetMat, out var bspMatTechs, out var staticMatTechs);

        var vsCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        byte[] GetVs(T6UiMaterial mat, int tech, int passIdx, string vsName)
        {
            if (!vsCache.TryGetValue(vsName, out byte[]? bytes))
            {
                bytes = mat.VertexShaderProgram(tech, passIdx)
                    ?? throw new InvalidDataException($"Missing VS '{vsName}' on '{mat.Name}' t{tech} p{passIdx}.");
                vsCache[vsName] = bytes;
            }
            return bytes;
        }

        int bspPassesChecked = 0, bspMultiStreamPasses = 0;
        foreach (var (matPtr, techs) in bspMatTechs)
        {
            var mat = GetMat(matPtr);
            byte vertFormat = mat.WorldVertFormat;
            T6VertexDeclType expectedDecl = T6WorldProgramGeometry.ResolveBspDeclType(vertFormat);
            int expectedStride0 = T6ShaderTables.WorldVertexDataStride0[(int)expectedDecl];
            int expectedStride1 = T6ShaderTables.WorldVertexDataStride1[(int)expectedDecl];

            foreach (int techType in techs)
            {
                var tech = mat.Technique(techType)!;
                for (int p = 0; p < tech.Passes.Count; ++p)
                {
                    var pass = tech.Passes[p];
                    byte[] vs = GetVs(mat, techType, p, pass.VertexShader);
                    T6VertexLayout layout = T6WorldProgramGeometry.BuildBspVertexLayout(pass.VertexDecl!, vertFormat, vs);

                    if (layout.DeclType != expectedDecl ||
                        layout.RetailStreamStrides[0] != expectedStride0 ||
                        layout.RetailStreamStrides[1] != expectedStride1 ||
                        layout.RetailStreamStrides[2] != 0 ||
                        layout.VertexStride != expectedStride0)
                    {
                        throw new InvalidDataException(
                            $"BSP stride mismatch on '{mat.Name}' t{techType} p{p} (vf={vertFormat}).");
                    }

                    int expectedStreams = expectedStride1 > 0 ? 2 : 1;
                    if (layout.VertexStreams.Count != expectedStreams)
                        throw new InvalidDataException($"BSP stream count mismatch on '{mat.Name}' t{techType} p{p}.");

                    if (expectedStride1 > 0)
                        ++bspMultiStreamPasses;
                    ++bspPassesChecked;
                }
            }
        }

        int staticPassesChecked = 0, staticPackedLmapVcPasses = 0;
        foreach (var (matPtr, techs) in staticMatTechs)
        {
            var mat = GetMat(matPtr);
            foreach (int techType in techs)
            {
                var tech = mat.Technique(techType)!;
                for (int p = 0; p < tech.Passes.Count; ++p)
                {
                    var pass = tech.Passes[p];
                    byte[] vs = GetVs(mat, techType, p, pass.VertexShader);
                    T6VertexLayout layout = T6WorldProgramGeometry.BuildStaticModelVertexLayout(pass.VertexDecl!, pass.MaterialType, vs);

                    bool isLmapVc = pass.MaterialType == T6WorldProgramGeometry.MaterialTypePackedLmapVc;
                    T6VertexDeclType expectedDecl = isLmapVc ? T6VertexDeclType.PackedLmapVc : T6VertexDeclType.Packed;
                    if (layout.DeclType != expectedDecl ||
                        layout.RetailStreamStrides[0] != T6WorldProgramGeometry.PackedVertexStride ||
                        layout.RetailStreamStrides[1] != 0 ||
                        layout.RetailStreamStrides[2] != (isLmapVc ? T6WorldProgramGeometry.LmapVertexColorStride : 0))
                    {
                        throw new InvalidDataException(
                            $"Static-model stride mismatch on '{mat.Name}' t{techType} p{p} (materialType={pass.MaterialType}).");
                    }

                    if (isLmapVc)
                    {
                        if (layout.VertexStreams.Count != 2 ||
                            layout.VertexStreams[0].Stride != 32 ||
                            layout.VertexStreams[1].Stride != 4 ||
                            layout.RetailToFerriteSlot[2] != 1)
                        {
                            throw new InvalidDataException(
                                $"PackedLmapVc compacted stream mismatch on '{mat.Name}' t{techType} p{p}.");
                        }
                        if (!layout.Attributes.Any(a => a.Stream == 1 && a.Format == WorldProgramFormat.Rgba8 && a.Offset == 0))
                        {
                            throw new InvalidDataException(
                                $"PackedLmapVc missing compacted stream 1 Rgba8 attribute on '{mat.Name}' t{techType} p{p}.");
                        }
                        ++staticPackedLmapVcPasses;
                    }
                    else if (layout.VertexStreams.Count != 1 || layout.VertexStreams[0].Stride != 32)
                    {
                        throw new InvalidDataException($"Packed stream count mismatch on '{mat.Name}' t{techType} p{p}.");
                    }

                    ++staticPassesChecked;
                }
            }
        }

        rig.Check(bspPassesChecked > 0 && bspMultiStreamPasses > 0,
            $"BuildVertexLayout validated all {bspPassesChecked} drawn mp_raid BSP passes ({bspMultiStreamPasses} multi-stream vd0+vd1, 0 unmatched VS ISGN)");
        rig.Check(staticPassesChecked > 0 && staticPackedLmapVcPasses > 0,
            $"BuildVertexLayout validated all {staticPassesChecked} drawn mp_raid static-model passes ({staticPackedLmapVcPasses} PackedLmapVc stream 2 -> slot 1, 0 unmatched VS ISGN)");
    }

    static void CheckLiveMpRaidBspExtractionAndBatching(T6HudRig rig)
    {
        var db = rig.Game.Database;
        var M = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld).First().Header;
        var assets = new T6UiAssets(db);
        var matCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMat(uint ptr) => matCache.TryGetValue(ptr, out var m) ? m : (matCache[ptr] = assets.MaterialAt(ptr));

        uint sunPrimaryLightIndex = M.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint models = M.U32(gfxWorld + L.GfxWorld.models);
        uint worldSurfaceCount = M.U32(models + L.GfxBrushModel.surfaceCount);
        uint surfaces = M.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        uint litBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin);
        uint litEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd);
        uint litTransBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin);
        uint litTransEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd);

        var drawnSurfaces = new List<(BspSurfaceBatchKey Key, uint SurfaceIndex)>();
        for (uint s = 0; s < worldSurfaceCount; ++s)
        {
            if (!((s >= litBegin && s < litEnd) || (s >= litTransBegin && s < litTransEnd)))
                continue;
            uint surf = surfaces + s * L.GfxSurface.Size;
            byte flags = M.U8(surf + L.GfxSurface.flags);
            if ((flags & 0xc) != 0)
                continue;
            if (M.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;
            uint mPtr = M.U32(surf + L.GfxSurface.material);
            var mat = GetMat(mPtr);
            byte primaryLight = M.U8(surf + L.GfxSurface.primaryLightIndex);
            int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                     : mat.HasTechnique(4) ? 4 : -1;
            if (tech < 0)
                continue;
            byte lmapIdx = M.U8(surf + L.GfxSurface.lightmapIndex);
            byte probeIdx = M.U8(surf + L.GfxSurface.reflectionProbeIndex);
            drawnSurfaces.Add((new BspSurfaceBatchKey(mPtr, tech, lmapIdx, probeIdx, mat.WorldVertFormat), s));
        }

        List<BspSurfaceBatch> batches = T6WorldProgramGeometry.BatchBspSurfaces(M, gfxWorld, drawnSurfaces);

        int multiSurfaceBatches = 0, singleStreamBatches = 0, dualStreamBatches = 0;
        long totalBspIndices = 0;
        foreach (BspSurfaceBatch batch in batches)
        {
            WorldGeometryBufferData geom = batch.Geometry;
            int stride0 = geom.Strides[0];
            int stride1 = geom.Strides[1];
            if (stride0 != 36 || geom.Stream0.Length == 0 || (geom.Stream0.Length % stride0) != 0)
                throw new InvalidDataException($"Invalid BSP Stream0 layout in batch {batch.Key}.");

            int vertCount = geom.VertexCount;
            if (stride1 > 0)
            {
                if (geom.Stream1.Length != vertCount * stride1)
                    throw new InvalidDataException($"BSP Stream1 length mismatch in batch {batch.Key}.");
                ++dualStreamBatches;
            }
            else
            {
                if (geom.Stream1.Length != 0)
                    throw new InvalidDataException($"Unexpected non-empty BSP Stream1 in batch {batch.Key}.");
                ++singleStreamBatches;
            }

            if (geom.Stream2.Length != 0)
                throw new InvalidDataException($"BSP batch {batch.Key} must have empty Stream2.");

            if (batch.SurfaceIndices.Length > 1)
                ++multiSurfaceBatches;

            int expectedTris = 0;
            foreach (uint s in batch.SurfaceIndices)
                expectedTris += M.U16(surfaces + s * L.GfxSurface.Size + L.GfxSurface.tris + L.srfTriangles_t.triCount);
            if (geom.IndicesUInt32.Length != expectedTris * 3)
                throw new InvalidDataException($"BSP batch index count {geom.IndicesUInt32.Length} != expected {expectedTris * 3}.");

            foreach (uint idx in geom.IndicesUInt32)
            {
                if (idx >= (uint)vertCount)
                    throw new InvalidDataException($"BSP batch index {idx} >= vertCount {vertCount}.");
            }

            if (!IsFiniteBounds(geom.BoundsMin, geom.BoundsMax))
                throw new InvalidDataException($"BSP batch {batch.Key} produced non-finite bounds.");

            WorldIndexedGeometryDescription desc = T6WorldProgramGeometry.ToIndexedGeometryDescription(geom);
            if (desc.AdditionalVertices.Count != geom.VertexStreams.Count - 1)
                throw new InvalidDataException($"BSP batch {batch.Key} AdditionalVertices count mismatch.");

            totalBspIndices += geom.IndicesUInt32.Length;
        }

        rig.Check(batches.Count > 0 && multiSurfaceBatches > 0 && singleStreamBatches > 0 && dualStreamBatches > 0 && totalBspIndices > 0,
            $"extracted & batched {drawnSurfaces.Count} mp_raid BSP surfaces into {batches.Count} batches ({multiSurfaceBatches} multi-surface, {singleStreamBatches} vd0-only, {dualStreamBatches} vd0+vd1, {totalBspIndices} UInt32 indices)");
    }

    static void CheckLiveMpRaidStaticModelExtraction(T6HudRig rig)
    {
        var db = rig.Game.Database;
        var M = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld).First().Header;
        var assets = new T6UiAssets(db);
        var matCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMat(uint ptr) => matCache.TryGetValue(ptr, out var m) ? m : (matCache[ptr] = assets.MaterialAt(ptr));

        uint sunPrimaryLightIndex = M.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint smodelCount = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);

        int packedExtracted = 0, lmapVcExtracted = 0, lmapVcNonZeroBaseVert = 0;

        for (uint i = 0; i < smodelCount; ++i)
        {
            uint inst = smodelDrawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint model = M.U32(inst + L.GfxStaticModelDrawInst.model);
            int numLods = Math.Clamp((int)M.I16(model + L.XModel.numLods), 0, 4);
            var authoredDists = new float[numLods];
            for (int lv = 0; lv < numLods; ++lv)
                authoredDists[lv] = M.F32(model + L.XModel.lodInfo + (uint)lv * L.XModelLodInfo.Size + L.XModelLodInfo.dist);
            float lodCullOut = T6WorldGeometry.LodCullOutDistance(authoredDists);
            float cullDist = M.F32(inst + L.GfxStaticModelDrawInst.cullDist);
            float scale = M.F32(inst + L.GfxStaticModelDrawInst.placement + L.GfxPackedPlacement.scale);
            if (T6WorldGeometry.RetailCullDistance(cullDist, lodCullOut, scale) <= 0f)
                continue;

            uint lod0 = model + L.XModel.lodInfo;
            int numSurfs = M.U16(lod0 + L.XModelLodInfo.numsurfs);
            int surfIndex = M.U16(lod0 + L.XModelLodInfo.surfIndex);
            uint xsurfs = M.U32(model + L.XModel.surfs);
            uint matHandles = M.U32(model + L.XModel.materialHandles);
            if (numSurfs == 0 || xsurfs == 0 || matHandles == 0)
                continue;

            byte primaryLight = M.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            for (int k = 0; k < numSurfs; ++k)
            {
                uint mPtr = M.U32(matHandles + (uint)(surfIndex + k) * 4);
                if (mPtr == 0 || M.U8(mPtr + L.Material.cameraRegion) == 10)
                    continue;
                uint xs = xsurfs + (uint)(surfIndex + k) * L.XSurface.Size;
                if ((M.U16(xs + L.XSurface.flags) & T6WorldProgramGeometry.XSurfaceQuantizedFlag) != 0 ||
                    M.U32(xs + L.XSurface.verts0) == 0 ||
                    M.U32(xs + L.XSurface.triIndices) == 0 ||
                    M.U16(xs + L.XSurface.triCount) == 0)
                {
                    continue;
                }

                var mat = GetMat(mPtr);
                int techType = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                             : mat.HasTechnique(4) ? 4 : -1;
                if (techType < 0)
                    continue;

                var tech = mat.Technique(techType)!;
                bool hasLmapVcPass = tech.Passes.Any(p => p.MaterialType == T6WorldProgramGeometry.MaterialTypePackedLmapVc);
                bool hasPackedPass = tech.Passes.Any(p => p.MaterialType != T6WorldProgramGeometry.MaterialTypePackedLmapVc);

                if (hasPackedPass && packedExtracted < 64)
                {
                    WorldGeometryBufferData geom = T6WorldProgramGeometry.ExtractStaticModelGeometry(M, xs, materialType: 1);
                    ushort vertCount = M.U16(xs + L.XSurface.vertCount);
                    ushort triCount = M.U16(xs + L.XSurface.triCount);
                    if (geom.DeclType != T6VertexDeclType.Packed ||
                        geom.Stream0.Length != vertCount * 32 ||
                        geom.Stream1.Length != 0 ||
                        geom.Stream2.Length != 0 ||
                        geom.IndicesUInt32.Length != triCount * 3 ||
                        !IsFiniteBounds(geom.BoundsMin, geom.BoundsMax))
                    {
                        throw new InvalidDataException($"Packed static-model extraction mismatch on instance {i} surf {k}.");
                    }
                    WorldIndexedGeometryDescription desc = T6WorldProgramGeometry.ToIndexedGeometryDescription(geom);
                    if (desc.AdditionalVertices.Count != 0)
                        throw new InvalidDataException("Packed static model should have 0 AdditionalVertices.");
                    ++packedExtracted;
                }

                if (hasLmapVcPass)
                {
                    WorldGeometryBufferData geom = T6WorldProgramGeometry.ExtractStaticModelGeometry(
                        M, xs, materialType: T6WorldProgramGeometry.MaterialTypePackedLmapVc, staticModelDrawInst: inst, lod: 0);
                    ushort vertCount = M.U16(xs + L.XSurface.vertCount);
                    ushort baseVertIndex = M.U16(xs + L.XSurface.baseVertIndex);
                    uint lmapInfo = inst + L.GfxStaticModelDrawInst.lmapVertexInfo;
                    uint lmapColorsPtr = M.U32(lmapInfo + L.GfxStaticModelLmapVertexInfo.lmapVertexColors);
                    ReadOnlySpan<byte> expectedColors = M.Span(lmapColorsPtr + (uint)baseVertIndex * 4u, vertCount * 4);

                    if (geom.DeclType != T6VertexDeclType.PackedLmapVc ||
                        geom.Stream0.Length != vertCount * 32 ||
                        geom.Stream1.Length != 0 ||
                        geom.Stream2.Length != vertCount * 4 ||
                        !geom.Stream2.AsSpan().SequenceEqual(expectedColors) ||
                        geom.VertexStreams.Count != 2 ||
                        geom.VertexStreams[0].Stride != 32 ||
                        geom.VertexStreams[1].Stride != 4)
                    {
                        throw new InvalidDataException($"PackedLmapVc stream 2 mismatch on instance {i} surf {k}.");
                    }

                    WorldIndexedGeometryDescription desc = T6WorldProgramGeometry.ToIndexedGeometryDescription(geom);
                    if (desc.AdditionalVertices.Count != 1 || desc.AdditionalVertices[0].Length != vertCount * 4)
                        throw new InvalidDataException("PackedLmapVc should publish Stream2 as AdditionalVertices[0].");

                    if (baseVertIndex > 0)
                        ++lmapVcNonZeroBaseVert;
                    ++lmapVcExtracted;
                }
            }
        }

        rig.Check(packedExtracted > 0 && lmapVcExtracted > 0,
            $"extracted mp_raid static-model XSurfaces ({packedExtracted} Packed + {lmapVcExtracted} PackedLmapVc with stream 2 RGBA8 colors, {lmapVcNonZeroBaseVert} with baseVertIndex > 0)");
    }

    static void CheckSyntheticExtractionAndValidationFailures(T6HudRig rig)
    {
        // 1. Synthetic BSP batching with shared vertex deduplication, vd0+vd1, UInt32 promotion, and bounds.
        const int stride0 = 36;
        const int stride1 = 4;
        byte[] vd0 = new byte[4 * stride0];
        byte[] vd1 = new byte[4 * stride1];
        WriteVertexXyz(vd0, 0 * stride0, new Vector3(-10f, 5f, 2f));
        WriteVertexXyz(vd0, 1 * stride0, new Vector3(20f, -4f, 8f));
        WriteVertexXyz(vd0, 2 * stride0, new Vector3(0f, 12f, -3f));
        WriteVertexXyz(vd0, 3 * stride0, new Vector3(30f, 15f, 25f));
        for (int i = 0; i < vd1.Length; ++i) vd1[i] = (byte)(0x10 + i);

        ushort[] rawIndices = [0, 1, 2, 1, 3, 2];
        byte[] indexBytes = new byte[rawIndices.Length * 2];
        for (int i = 0; i < rawIndices.Length; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(indexBytes.AsSpan(i * 2, 2), rawIndices[i]);

        BspSurfaceSlice[] slices =
        [
            new(VertexDataOffset0: 0, VertexDataOffset1: 0, BaseIndex: 0, TriCount: 1),
            new(VertexDataOffset0: 0, VertexDataOffset1: 0, BaseIndex: 3, TriCount: 1),
        ];

        WorldGeometryBufferData bspGeom = T6WorldProgramGeometry.ExtractBspGeometryFromRawBuffers(
            vd0, vd1, indexBytes, slices, T6VertexDeclType.PackedWorldT1N0);
        rig.CheckEqual(bspGeom.VertexCount, 4, "synthetic BSP batch deduplicates shared vertices to 4 unique vertices");
        rig.CheckEqual(bspGeom.Stream0.Length, 4 * stride0, "synthetic BSP Stream0 length == 4 * 36");
        rig.CheckEqual(bspGeom.Stream1.Length, 4 * stride1, "synthetic BSP Stream1 length == 4 * 4");
        rig.Check(bspGeom.IndicesUInt32.SequenceEqual(new uint[] { 0u, 1u, 2u, 1u, 3u, 2u }),
            "synthetic BSP promotes ushort indices to UInt32");
        rig.Check(bspGeom.BoundsMin == new Vector3(-10f, -4f, -3f) &&
                  bspGeom.BoundsMax == new Vector3(30f, 15f, 25f),
            "synthetic BSP computes exact AABB BoundsMin/BoundsMax");

        // 2. Synthetic PackedLmapVc static-model stream 2 slicing with non-zero baseVertIndex = 5.
        byte[] smVerts0 = new byte[3 * 32];
        WriteVertexXyz(smVerts0, 0 * 32, new Vector3(1f, 2f, 3f));
        WriteVertexXyz(smVerts0, 1 * 32, new Vector3(4f, 5f, 6f));
        WriteVertexXyz(smVerts0, 2 * 32, new Vector3(-2f, 8f, 1f));
        byte[] smIndices = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(smIndices.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(smIndices.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(smIndices.AsSpan(4, 2), 2);
        byte[] lmapColors = new byte[10 * 4];
        for (int i = 0; i < lmapColors.Length; ++i) lmapColors[i] = (byte)(i + 1);

        WorldGeometryBufferData smGeom = T6WorldProgramGeometry.ExtractStaticModelGeometryFromRawBuffers(
            smVerts0, smIndices, vertCount: 3, baseVertIndex: 5, T6VertexDeclType.PackedLmapVc, lmapColors);
        rig.Check(smGeom.Stream2.AsSpan().SequenceEqual(lmapColors.AsSpan(5 * 4, 3 * 4)),
            "synthetic PackedLmapVc slices stream 2 at baseVertIndex * 4 (offset 20, length 12)");
        rig.Check(smGeom.BoundsMin == new Vector3(-2f, 2f, 1f) &&
                  smGeom.BoundsMax == new Vector3(4f, 8f, 6f),
            "synthetic static-model extraction computes exact BoundsMin/BoundsMax");

        // 3. Synthetic validation failure: out-of-bounds BSP index range.
        ExpectInvalidData(rig, "BSP out-of-bounds index range throws InvalidDataException", () =>
            T6WorldProgramGeometry.ExtractBspGeometryFromRawBuffers(
                vd0, vd1, indexBytes, [new BspSurfaceSlice(0, 0, BaseIndex: 4, TriCount: 2)], T6VertexDeclType.PackedWorldT1N0));

        // 4. Synthetic validation failure: out-of-bounds BSP vertex offset in vd1.
        ExpectInvalidData(rig, "BSP vd1 vertex out-of-bounds throws InvalidDataException", () =>
            T6WorldProgramGeometry.ExtractBspGeometryFromRawBuffers(
                vd0, vd1.AsSpan(0, 8), indexBytes, slices, T6VertexDeclType.PackedWorldT1N0));

        // 5. Synthetic validation failure: out-of-bounds static-model triangle index.
        byte[] badSmIndices = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(badSmIndices.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(badSmIndices.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(badSmIndices.AsSpan(4, 2), 3); // >= vertCount (3)
        ExpectInvalidData(rig, "static-model out-of-bounds index (>= vertCount) throws InvalidDataException", () =>
            T6WorldProgramGeometry.ExtractStaticModelGeometryFromRawBuffers(
                smVerts0, badSmIndices, vertCount: 3, baseVertIndex: 0, T6VertexDeclType.Packed));

        // 6. Synthetic validation failure: missing stream 2 on PackedLmapVc.
        ExpectInvalidData(rig, "PackedLmapVc with missing stream 2 throws InvalidDataException", () =>
            T6WorldProgramGeometry.ExtractStaticModelGeometryFromRawBuffers(
                smVerts0, smIndices, vertCount: 3, baseVertIndex: 0, T6VertexDeclType.PackedLmapVc, lmapVertexColors: default));

        // 7. Synthetic validation failure: baseVertIndex + vertCount exceeds lmapVertexColors buffer.
        ExpectInvalidData(rig, "PackedLmapVc with baseVertIndex + vertCount overflow throws InvalidDataException", () =>
            T6WorldProgramGeometry.ExtractStaticModelGeometryFromRawBuffers(
                smVerts0, smIndices, vertCount: 3, baseVertIndex: 8, T6VertexDeclType.PackedLmapVc, lmapColors));

        // 8. Synthetic DXBC ISGN validation: SV_VertexID is ignored, unmatched TEXCOORD2 throws, invalid 0xFF source throws.
        byte[] okDxbc = BuildMinimalIsgnDxbc(("POSITION", 0, 0), ("SV_VertexID", 0, 6));
        T6VertexLayout okLayout = T6WorldProgramGeometry.BuildVertexLayout(
            new (byte, byte)[] { (0, 0) }, T6VertexDeclType.Packed, okDxbc);
        rig.CheckEqual(okLayout.Attributes.Count, 1,
            "BuildVertexLayout ignores SV_VertexID system value in VS ISGN");

        byte[] missingInputDxbc = BuildMinimalIsgnDxbc(("POSITION", 0, 0), ("TEXCOORD", 2, 0));
        ExpectInvalidData(rig, "BuildVertexLayout with unmatched VS ISGN input throws InvalidDataException", () =>
            T6WorldProgramGeometry.BuildVertexLayout(new (byte, byte)[] { (0, 0) }, T6VertexDeclType.Packed, missingInputDxbc));

        ExpectInvalidData(rig, "BuildVertexLayout with 0xFF invalid stream source throws InvalidDataException", () =>
            T6WorldProgramGeometry.BuildVertexLayout(new (byte, byte)[] { (0, 0), (5, 2) }, T6VertexDeclType.Packed, okDxbc));
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    static void CollectDrawnMpRaidDomains(
        XMemory M,
        uint gfxWorld,
        Func<uint, T6UiMaterial> getMat,
        out Dictionary<uint, SortedSet<int>> bspMatTechs,
        out Dictionary<uint, SortedSet<int>> staticMatTechs)
    {
        bspMatTechs = [];
        staticMatTechs = [];
        static void Add(Dictionary<uint, SortedSet<int>> dict, uint mPtr, int tech)
        {
            if (!dict.TryGetValue(mPtr, out var set))
                dict[mPtr] = set = [];
            set.Add(tech);
        }

        uint sunPrimaryLightIndex = M.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint models = M.U32(gfxWorld + L.GfxWorld.models);
        uint worldSurfaceCount = M.U32(models + L.GfxBrushModel.surfaceCount);
        uint surfaces = M.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        uint litBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin);
        uint litEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd);
        uint litTransBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin);
        uint litTransEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd);

        for (uint s = 0; s < worldSurfaceCount; ++s)
        {
            if (!((s >= litBegin && s < litEnd) || (s >= litTransBegin && s < litTransEnd)))
                continue;
            uint surf = surfaces + s * L.GfxSurface.Size;
            byte flags = M.U8(surf + L.GfxSurface.flags);
            if ((flags & 0xc) != 0)
                continue;
            if (M.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;
            uint mPtr = M.U32(surf + L.GfxSurface.material);
            var mat = getMat(mPtr);
            byte primaryLight = M.U8(surf + L.GfxSurface.primaryLightIndex);
            int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                     : mat.HasTechnique(4) ? 4 : -1;
            if (tech >= 0)
                Add(bspMatTechs, mPtr, tech);
        }

        uint smodelCount = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        var modelCache = new Dictionary<uint, (float LodCullOut, List<(uint MatPtr, T6UiMaterial Mat)> Sections)>();
        for (uint i = 0; i < smodelCount; ++i)
        {
            uint inst = smodelDrawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint model = M.U32(inst + L.GfxStaticModelDrawInst.model);
            if (!modelCache.TryGetValue(model, out var info))
            {
                int numLods = Math.Clamp((int)M.I16(model + L.XModel.numLods), 0, 4);
                var authoredDists = new float[numLods];
                for (int lv = 0; lv < numLods; ++lv)
                    authoredDists[lv] = M.F32(model + L.XModel.lodInfo + (uint)lv * L.XModelLodInfo.Size + L.XModelLodInfo.dist);
                float lodCullOut = T6WorldGeometry.LodCullOutDistance(authoredDists);
                uint lod0 = model + L.XModel.lodInfo;
                int numSurfs = M.U16(lod0 + L.XModelLodInfo.numsurfs);
                int surfIndex = M.U16(lod0 + L.XModelLodInfo.surfIndex);
                uint xsurfs = M.U32(model + L.XModel.surfs);
                uint matHandles = M.U32(model + L.XModel.materialHandles);
                var secs = new List<(uint, T6UiMaterial)>();
                if (numSurfs > 0 && xsurfs != 0 && matHandles != 0)
                {
                    for (int k = 0; k < numSurfs; ++k)
                    {
                        uint mPtr = M.U32(matHandles + (uint)(surfIndex + k) * 4);
                        if (mPtr == 0 || M.U8(mPtr + L.Material.cameraRegion) == 10)
                            continue;
                        uint xs = xsurfs + (uint)(surfIndex + k) * L.XSurface.Size;
                        if ((M.U16(xs + L.XSurface.flags) & T6WorldProgramGeometry.XSurfaceQuantizedFlag) != 0 ||
                            M.U32(xs + L.XSurface.verts0) == 0 ||
                            M.U32(xs + L.XSurface.triIndices) == 0 ||
                            M.U16(xs + L.XSurface.triCount) == 0)
                        {
                            continue;
                        }
                        secs.Add((mPtr, getMat(mPtr)));
                    }
                }
                modelCache[model] = info = (lodCullOut, secs);
            }

            if (info.Sections.Count == 0)
                continue;
            float cullDist = M.F32(inst + L.GfxStaticModelDrawInst.cullDist);
            float scale = M.F32(inst + L.GfxStaticModelDrawInst.placement + L.GfxPackedPlacement.scale);
            if (T6WorldGeometry.RetailCullDistance(cullDist, info.LodCullOut, scale) <= 0f)
                continue;
            byte primaryLight = M.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            foreach (var (mPtr, mat) in info.Sections)
            {
                int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                         : mat.HasTechnique(4) ? 4 : -1;
                if (tech >= 0)
                    Add(staticMatTechs, mPtr, tech);
            }
        }
    }

    static bool IsFiniteBounds(Vector3 min, Vector3 max) =>
        float.IsFinite(min.X) && float.IsFinite(min.Y) && float.IsFinite(min.Z) &&
        float.IsFinite(max.X) && float.IsFinite(max.Y) && float.IsFinite(max.Z) &&
        min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;

    static void WriteVertexXyz(byte[] buffer, int offset, Vector3 p)
    {
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset, 4), p.X);
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset + 4, 4), p.Y);
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset + 8, 4), p.Z);
    }

    static void ExpectInvalidData(T6HudRig rig, string description, Action action)
    {
        bool threw = false;
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        rig.Check(threw, description);
    }

    /// <summary>Builds a minimal valid DXBC container with a single <c>ISGN</c> chunk.</summary>
    static byte[] BuildMinimalIsgnDxbc(params (string Semantic, uint Index, uint SystemValue)[] inputs)
    {
        var isgn = new List<byte>(128);
        void WriteU32(uint v)
        {
            Span<byte> tmp = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(tmp, v);
            isgn.AddRange(tmp);
        }

        WriteU32((uint)inputs.Length);
        WriteU32(8u);

        int elemStart = isgn.Count;
        int nameTableStart = elemStart + inputs.Length * 24;
        var names = new List<byte>(64);
        var nameOffsets = new uint[inputs.Length];
        for (int i = 0; i < inputs.Length; ++i)
        {
            nameOffsets[i] = (uint)(nameTableStart + names.Count);
            names.AddRange(Encoding.ASCII.GetBytes(inputs[i].Semantic));
            names.Add(0);
            while ((names.Count & 3) != 0) names.Add(0);
        }

        for (int i = 0; i < inputs.Length; ++i)
        {
            WriteU32(nameOffsets[i]);
            WriteU32(inputs[i].Index);
            WriteU32(inputs[i].SystemValue);
            WriteU32(3u); // D3D_REGISTER_COMPONENT_FLOAT32
            WriteU32((uint)i);
            WriteU32(0x00000F0Fu); // mask = 0xF, rwMask = 0xF
        }
        isgn.AddRange(names);

        int totalSize = 36 + 8 + isgn.Count;
        byte[] dxbc = new byte[totalSize];
        "DXBC"u8.CopyTo(dxbc.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(20, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(24, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(28, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(32, 4), 36u);
        "ISGN"u8.CopyTo(dxbc.AsSpan(36, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(40, 4), (uint)isgn.Count);
        isgn.CopyTo(dxbc, 44);
        return dxbc;
    }
}
