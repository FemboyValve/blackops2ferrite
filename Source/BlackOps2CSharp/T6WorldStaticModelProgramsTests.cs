using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6WorldStaticModelProgramsTests
{
    [HudSuite("world-static-model-programs")]
    static void CheckWorldStaticModelPrograms(T6HudRig rig)
    {
        CheckRetailSkipAndCullRules(rig);
        CheckLodDistanceBandComputation(rig);
        CheckPlacementMatrixAndBoundsTransform(rig);
        CheckLiveMpRaidPrepareAndCodeConstants(rig);
    }

    static void CheckLodDistanceBandComputation(T6HudRig rig)
    {
        // 1. Standard 3-LOD model at scale 1.0, capped at 2400.
        LodDistanceBand[] std = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [400f, 1000f, 2400f], [true, true, true], scale: 1f, placementMaxDrawDistance: 2400f);
        rig.Check(std.Length == 3 &&
                  std[0] == new LodDistanceBand(0, 0f, 400f) &&
                  std[1] == new LodDistanceBand(1, 400f, 1000f) &&
                  std[2] == new LodDistanceBand(2, 1000f, 2400f),
            "ComputeLodDistanceBands emits contiguous [0,400), [400,1000), [1000,2400) bands");

        // 2. Scale > 1 scales transitions; scale < 1 clamps effective scale to 1.
        LodDistanceBand[] scaled = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [400f, 1000f], [true, true], scale: 2f, placementMaxDrawDistance: 2000f);
        rig.Check(scaled.Length == 2 &&
                  scaled[0] == new LodDistanceBand(0, 0f, 800f) &&
                  scaled[1] == new LodDistanceBand(1, 800f, 2000f),
            "ComputeLodDistanceBands scales transition distances by placement scale > 1");

        // 3. Unlimited last LOD (dist >= 1e9f or dist <= 0) with uncapped placement emits MaxDrawDistance = 0f.
        LodDistanceBand[] unlimitedHigh = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [500f, 1e10f], [true, true], scale: 1f, placementMaxDrawDistance: 1e10f);
        rig.Check(unlimitedHigh.Length == 2 &&
                  unlimitedHigh[0] == new LodDistanceBand(0, 0f, 500f) &&
                  unlimitedHigh[1] == new LodDistanceBand(1, 500f, 0f),
            "ComputeLodDistanceBands maps >= 1e9f final LOD distance to unlimited (MaxDrawDistance = 0)");

        LodDistanceBand[] unlimitedZero = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [500f, 0f], [true, true], scale: 1f, placementMaxDrawDistance: 0f);
        rig.Check(unlimitedZero.Length == 2 &&
                  unlimitedZero[0] == new LodDistanceBand(0, 0f, 500f) &&
                  unlimitedZero[1] == new LodDistanceBand(1, 500f, 0f),
            "ComputeLodDistanceBands maps <= 0 final LOD distance to unlimited (MaxDrawDistance = 0)");

        // 4. Empty middle LOD and duplicate distances are skipped with zero gaps or overlaps.
        LodDistanceBand[] skipMiddle = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [400f, 900f, 2000f], [true, false, true], scale: 1f, placementMaxDrawDistance: 2000f);
        rig.Check(skipMiddle.Length == 2 &&
                  skipMiddle[0] == new LodDistanceBand(0, 0f, 400f) &&
                  skipMiddle[1] == new LodDistanceBand(2, 400f, 2000f),
            "ComputeLodDistanceBands skips empty middle LOD without leaving a distance gap");

        LodDistanceBand[] skipTrailing = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [400f, 900f, 2000f], [true, true, false], scale: 1f, placementMaxDrawDistance: 2000f);
        rig.Check(skipTrailing.Length == 2 &&
                  skipTrailing[0] == new LodDistanceBand(0, 0f, 400f) &&
                  skipTrailing[1] == new LodDistanceBand(1, 400f, 2000f),
            "ComputeLodDistanceBands extends last drawable LOD to placement cull cap when trailing LOD is empty");

        LodDistanceBand[] tightened = T6WorldStaticModelPrograms.ComputeLodDistanceBands(
            [400f, 900f, 2000f], [true, true, true], scale: 1f, placementMaxDrawDistance: 600f);
        rig.Check(tightened.Length == 2 &&
                  tightened[0] == new LodDistanceBand(0, 0f, 400f) &&
                  tightened[1] == new LodDistanceBand(1, 400f, 600f),
            "ComputeLodDistanceBands clamps to placementMaxDrawDistance and omits unreachable higher LODs");
    }

    static void CheckRetailSkipAndCullRules(T6HudRig rig)
    {
        // RetailCullDistance: non-positive or non-finite cullDist / lodCullOut -> 0 (skip).
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(0f, 1000f, 1f), 0f,
            "cullDist == 0 returns 0 (placement skipped)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(-50f, 1000f, 1f), 0f,
            "cullDist < 0 returns 0 (placement skipped)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(float.NaN, 1000f, 1f), 0f,
            "NaN cullDist returns 0 (placement skipped)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(1000f, 0f, 1f), 0f,
            "lodCullOut == 0 returns 0 (placement skipped)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(1000f, -10f, 2f), 0f,
            "lodCullOut < 0 returns 0 (placement skipped)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(1000f, float.PositiveInfinity, 1f), 0f,
            "infinite lodCullOut returns 0 (placement skipped)");

        // Positive cullDist & lodCullOut: min(cullDist, lodCullOut * max(scale, 1)).
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(1200f, 800f, 0.5f), 800f,
            "scale < 1 clamps effective scale to 1 (min(1200, 800*1) == 800)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(1200f, 800f, 1f), 800f,
            "scale == 1 tightens to lodCullOut (min(1200, 800) == 800)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(1200f, 800f, 2f), 1200f,
            "scale > 1 scales lodCullOut and clamps to cullDist (min(1200, 1600) == 1200)");
        rig.CheckEqual(T6WorldStaticModelPrograms.ComputeMaxDrawDistance(2000f, 800f, 1.5f), 1200f,
            "scale == 1.5 yields lodCullOut * 1.5 when below cullDist (min(2000, 1200) == 1200)");

        // cameraRegion == 10 skip rule.
        rig.Check(T6WorldStaticModelPrograms.ShouldSkipCameraRegion(10),
            "cameraRegion == 10 is skipped on static models");
        bool anyOtherSkipped = false;
        for (int r = 0; r <= 255; ++r)
        {
            if (r != 10 && T6WorldStaticModelPrograms.ShouldSkipCameraRegion((byte)r))
                anyOtherSkipped = true;
        }
        rig.Check(!anyOtherSkipped, "no cameraRegion other than 10 is skipped");
    }

    static void CheckPlacementMatrixAndBoundsTransform(T6HudRig rig)
    {
        // 90-degree CCW rotation about Z, scale 2, translated to (100, -50, 25).
        var origin = new Vector3(100f, -50f, 25f);
        var axis0 = new Vector3(0f, 1f, 0f);
        var axis1 = new Vector3(-1f, 0f, 0f);
        var axis2 = new Vector3(0f, 0f, 1f);
        const float scale = 2f;

        Matrix4x4 world = T6WorldStaticModelPrograms.BuildPlacementWorldMatrix(origin, axis0, axis1, axis2, scale);
        var localPoint = new Vector3(3f, 4f, 5f);
        Vector3 transformed = Vector3.Transform(localPoint, world);
        Vector3 expectedPoint = origin + scale * (localPoint.X * axis0 + localPoint.Y * axis1 + localPoint.Z * axis2);
        rig.Check(Vector3.Distance(transformed, expectedPoint) < 1e-4f,
            "BuildPlacementWorldMatrix matches R_DrawStaticModelDrawSurfPlacement row-vector convention");

        var localMin = new Vector3(-2f, -3f, -4f);
        var localMax = new Vector3(5f, 7f, 9f);
        var (worldMin, worldMax) = T6WorldStaticModelPrograms.TransformBounds(localMin, localMax, world);

        // Compare against explicit 8-corner transform.
        Vector3 bruteMin = new(float.PositiveInfinity);
        Vector3 bruteMax = new(float.NegativeInfinity);
        for (int cx = 0; cx < 2; ++cx)
        for (int cy = 0; cy < 2; ++cy)
        for (int cz = 0; cz < 2; ++cz)
        {
            var corner = new Vector3(
                cx == 0 ? localMin.X : localMax.X,
                cy == 0 ? localMin.Y : localMax.Y,
                cz == 0 ? localMin.Z : localMax.Z);
            Vector3 wc = Vector3.Transform(corner, world);
            bruteMin = Vector3.Min(bruteMin, wc);
            bruteMax = Vector3.Max(bruteMax, wc);
        }
        rig.Check(Vector3.Distance(worldMin, bruteMin) < 1e-4f && Vector3.Distance(worldMax, bruteMax) < 1e-4f,
            "TransformBounds matches exact 8-corner AABB transform under rotation and scale");

        // Also verify mirrored (negative scale) placement keeps worldMin <= worldMax.
        Matrix4x4 mirrored = T6WorldStaticModelPrograms.BuildPlacementWorldMatrix(origin, axis0, axis1, axis2, -1.5f);
        var (mMin, mMax) = T6WorldStaticModelPrograms.TransformBounds(localMin, localMax, mirrored);
        rig.Check(IsFiniteBounds(mMin, mMax),
            "TransformBounds produces valid finite Min <= Max bounds under negative (mirrored) scale");
    }

    static void CheckLiveMpRaidPrepareAndCodeConstants(T6HudRig rig)
    {
        XAssetDatabase db = rig.Game.Database;
        XMemory M = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld).First().Header;

        using T6WorldCodeImages codeImages = T6WorldCodeImages.PrepareForWorld(db, gfxWorld);
        var uiAssets = new T6UiAssets(db, db.PackRegistry as T6ImageSource);
        StaticModelWorldPlan plan = T6WorldStaticModelPrograms.PrepareStaticModels(db, gfxWorld, codeImages, uiAssets);

        // 1. Cross-check drawn placement, section, and skip counts against the B0b MaterialShaderCommand walk.
        CountReferenceStaticModels(M, gfxWorld, uiAssets,
            out int refDrawnPlacements,
            out int refDrawnSections,
            out int refSkippedCullDist,
            out int refSkippedCam10,
            out int refSkippedNoLit);

        int lod0SectionCount = 0;
        for (int i = 0; i < plan.Sections.Count; ++i)
        {
            if (plan.Sections[i].LodIndex == 0)
                ++lod0SectionCount;
        }

        rig.CheckEqual(plan.DrawnPlacementCount, refDrawnPlacements,
            $"PrepareStaticModels drawn placement count ({plan.DrawnPlacementCount}) matches B0b reference ({refDrawnPlacements})");
        rig.CheckEqual(lod0SectionCount, refDrawnSections,
            $"PrepareStaticModels LOD0 section count ({lod0SectionCount}) matches B0b reference ({refDrawnSections})");
        rig.Check(plan.DrawnSectionCount > refDrawnSections && plan.MultiLodPlacementCount > 0,
            $"PrepareStaticModels emits multi-LOD sections on mp_raid ({plan.DrawnSectionCount} total sections vs {refDrawnSections} LOD0 sections across {plan.MultiLodPlacementCount} multi-LOD placements)");
        rig.CheckEqual(plan.SkippedCullDist, refSkippedCullDist,
            $"PrepareStaticModels SkippedCullDist ({plan.SkippedCullDist}) matches reference ({refSkippedCullDist})");
        rig.CheckEqual(plan.SkippedCameraRegion, refSkippedCam10,
            $"PrepareStaticModels SkippedCameraRegion ({plan.SkippedCameraRegion}) matches reference ({refSkippedCam10})");
        rig.CheckEqual(plan.SkippedNoLitTechnique, refSkippedNoLit,
            $"PrepareStaticModels SkippedNoLitTechnique ({plan.SkippedNoLitTechnique}) matches reference ({refSkippedNoLit})");
        rig.Check(plan.DrawnPlacementCount > 0 && plan.DrawnSectionCount >= plan.DrawnPlacementCount,
            $"mp_raid static models populated ({plan.DrawnPlacementCount} placements, {plan.DrawnSectionCount} sections; t3={plan.Technique3SectionCount}, t4={plan.Technique4SectionCount}, t5={plan.Technique5SectionCount})");
        rig.CheckEqual(plan.Technique3SectionCount + plan.Technique4SectionCount + plan.Technique5SectionCount, plan.DrawnSectionCount,
            "every drawn static-model section uses technique 3, 4, or 5");
        rig.Check(plan.Technique3SectionCount > 0,
            $"mp_raid static models include emissive (technique 3) sections ({plan.Technique3SectionCount})");
        rig.CheckEqual(plan.PackedSectionCount + plan.PackedLmapVcSectionCount, plan.DrawnSectionCount,
            "every drawn static-model section is classified as Packed or PackedLmapVc");

        // 2. Verify shared XSurface geometry deduplication (SharedGeometries.Count << DrawnSectionCount).
        rig.Check(plan.SharedGeometries.Count > 0 && plan.SharedGeometries.Count * 4 < plan.DrawnSectionCount,
            $"shared XSurface geometry deduplication ({plan.SharedGeometries.Count} unique Packed geometries << {plan.DrawnSectionCount} drawn sections)");
        rig.Check(plan.PackedLmapVcSectionCount > 0,
            $"mp_raid contains PackedLmapVc (materialType == 3) static-model sections ({plan.PackedLmapVcSectionCount})");

        // 3. Validate every section's geometry sharing, PackedLmapVc stream 2, world bounds, distance-band LODs, and ObjectInputs.
        bool allValid = true;
        int checkedSharedRefs = 0;
        int checkedLmapVc = 0;
        for (int i = 0; i < plan.Sections.Count; ++i)
        {
            StaticModelSectionPlan sec = plan.Sections[i];
            bool validDistanceBand = float.IsFinite(sec.MinDrawDistance) &&
                                     sec.MinDrawDistance >= 0f &&
                                     float.IsFinite(sec.MaxDrawDistance) &&
                                     sec.MaxDrawDistance >= 0f &&
                                     (sec.MaxDrawDistance == 0f || sec.MinDrawDistance < sec.MaxDrawDistance);
            if (!IsFiniteBounds(sec.BoundsMin, sec.BoundsMax) ||
                !validDistanceBand ||
                sec.DistanceOrigin != sec.WorldOrigin ||
                sec.LodIndex is < 0 or >= 4 ||
                sec.StaticModelLightingHandle == 0 ||
                sec.StaticModelLightingHandle > T6WorldCodeImages.ModelLightingMaxHandles ||
                sec.ObjectInputs.WorldMatrix != sec.WorldMatrix ||
                sec.ObjectInputs.GridLighting is null ||
                sec.ObjectInputs.ReflectionProbeSh is null)
            {
                allValid = false;
                break;
            }

            Vector4 expectedCoords = T6CodeConstants.EncodeStaticModelLightingCoordsAndVis(
                sec.StaticModelLightingHandle, sec.Visibility);
            if (sec.ObjectInputs.GridLighting.Value.CoordsAndVis != expectedCoords)
            {
                allValid = false;
                break;
            }

            if (sec.UsesPackedLmapVc)
            {
                if (sec.SharedGeometryKey != 0 ||
                    sec.Geometry.DeclType != T6VertexDeclType.PackedLmapVc ||
                    sec.Geometry.VertexStreams.Count != 2 ||
                    sec.Geometry.Stream2.Length != sec.Geometry.VertexCount * T6WorldProgramGeometry.LmapVertexColorStride)
                {
                    allValid = false;
                    break;
                }
                ++checkedLmapVc;
            }
            else
            {
                if (sec.SharedGeometryKey != sec.XSurfacePtr ||
                    !plan.SharedGeometries.TryGetValue(sec.SharedGeometryKey, out WorldGeometryBufferData? shared) ||
                    !ReferenceEquals(shared, sec.Geometry) ||
                    sec.Geometry.DeclType != T6VertexDeclType.Packed ||
                    sec.Geometry.VertexStreams.Count != 1 ||
                    sec.Geometry.Stream2.Length != 0)
                {
                    allValid = false;
                    break;
                }
                ++checkedSharedRefs;
            }
        }
        rig.Check(allValid && checkedSharedRefs == plan.PackedSectionCount && checkedLmapVc == plan.PackedLmapVcSectionCount,
            $"all {plan.DrawnSectionCount} static-model sections have finite bounds, valid [MinDrawDistance, MaxDrawDistance) bands, DistanceOrigin == WorldOrigin, valid ObjectInputs, shared Packed refs ({checkedSharedRefs}), and PackedLmapVc stream 2 ({checkedLmapVc})");

        // 3b. Verify every placement's emitted LOD bands are contiguous and non-overlapping starting from 0.
        bool allBandsContiguous = true;
        int checkedMultiLodPlacements = 0;
        int idx = 0;
        while (idx < plan.Sections.Count)
        {
            int placementIdx = plan.Sections[idx].PlacementIndex;
            int groupEnd = idx + 1;
            while (groupEnd < plan.Sections.Count && plan.Sections[groupEnd].PlacementIndex == placementIdx)
                ++groupEnd;

            var placementBands = new List<LodDistanceBand>(4);
            for (int s = idx; s < groupEnd; ++s)
            {
                StaticModelSectionPlan sec = plan.Sections[s];
                var band = new LodDistanceBand(sec.LodIndex, sec.MinDrawDistance, sec.MaxDrawDistance);
                if (placementBands.Count == 0 || placementBands[^1].LodIndex != sec.LodIndex)
                {
                    placementBands.Add(band);
                }
                else if (placementBands[^1] != band)
                {
                    allBandsContiguous = false;
                    break;
                }
            }

            if (placementBands.Count == 0 || placementBands[0].MinDrawDistance != 0f)
                allBandsContiguous = false;

            for (int b = 1; b < placementBands.Count; ++b)
            {
                if (placementBands[b].LodIndex <= placementBands[b - 1].LodIndex ||
                    placementBands[b - 1].MaxDrawDistance <= 0f ||
                    placementBands[b].MinDrawDistance != placementBands[b - 1].MaxDrawDistance)
                {
                    allBandsContiguous = false;
                    break;
                }
            }

            if (placementBands.Count >= 2)
                ++checkedMultiLodPlacements;
            if (!allBandsContiguous)
                break;

            idx = groupEnd;
        }
        rig.Check(allBandsContiguous && checkedMultiLodPlacements == plan.MultiLodPlacementCount && checkedMultiLodPlacements > 0,
            $"all {plan.DrawnPlacementCount} mp_raid placements ({checkedMultiLodPlacements} multi-LOD) emit contiguous, non-overlapping [MinDrawDistance, MaxDrawDistance) bands");

        // 4. Verify T6CodeConstants.Capture with CameraRelativeDrawOrigin patch on cb3 across every unique static-model (Material, Technique).
        var camOrigin = new Vector3(128f, -64f, 32f);
        var sceneConsts = T6CodeConstants.CreateRetailWorldDefaults(
            sunDirection: Vector3.Normalize(new Vector3(0.4f, -0.3f, 0.85f)),
            sunDiffuse: new Vector3(1.2f, 1.1f, 0.95f),
            cameraOrigin: camOrigin,
            exposureRemap: 1.5f,
            zNear: 4f,
            depthHackNearClip: 4f,
            fovXDegrees: 90f,
            gameTimeSeconds: 1.25f);
        var packer = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = camOrigin,
            AllowEngineViewPatches = true,
            CodeValues = sceneConsts,
        });

        var seenMatTech = new HashSet<(uint MaterialPtr, int Technique)>();
        int capturedPasses = 0;
        int cb3CameraRelativePatchPasses = 0;
        int packedLmapVcCapturedPasses = 0;

        for (int i = 0; i < plan.Sections.Count; ++i)
        {
            StaticModelSectionPlan sec = plan.Sections[i];
            if (!seenMatTech.Add((sec.MaterialPtr, sec.Technique)))
                continue;

            T6MaterialTechnique tech = sec.Material.Technique(sec.Technique)!;
            for (int p = 0; p < tech.Passes.Count; ++p)
            {
                var (layouts, data) = packer.Capture(sec.Material, sec.Technique, p, sec.ObjectInputs);
                if (layouts.Length != data.Length || layouts.Length == 0)
                    throw new InvalidDataException($"Empty constant capture on static model '{sec.Material.Name}' t{sec.Technique} p{p}.");

                bool hasCb3CameraRelative = false;
                for (int b = 0; b < layouts.Length; ++b)
                {
                    if (layouts[b].Stage == WorldProgramStage.Vertex && layouts[b].ShaderRegister == 3)
                    {
                        for (int vp = 0; vp < data[b].ViewPatches.Count; ++vp)
                        {
                            if (data[b].ViewPatches[vp].Semantic == WorldViewConstantSemantic.CameraRelativeDrawOrigin)
                            {
                                hasCb3CameraRelative = true;
                                break;
                            }
                        }
                    }
                }

                if (hasCb3CameraRelative)
                    ++cb3CameraRelativePatchPasses;
                if (sec.UsesPackedLmapVc)
                    ++packedLmapVcCapturedPasses;
                ++capturedPasses;
            }
        }

        rig.Check(capturedPasses > 0 && cb3CameraRelativePatchPasses == capturedPasses,
            $"T6CodeConstants.Capture succeeded on all {capturedPasses} unique mp_raid static-model passes ({packedLmapVcCapturedPasses} PackedLmapVc) with CameraRelativeDrawOrigin patch on VS cb3 ({cb3CameraRelativePatchPasses}/{capturedPasses})");
    }

    static void CountReferenceStaticModels(
        XMemory M,
        uint gfxWorld,
        T6UiAssets assets,
        out int drawnPlacements,
        out int drawnSections,
        out int skippedCullDist,
        out int skippedCam10,
        out int skippedNoLit)
    {
        drawnPlacements = 0;
        drawnSections = 0;
        skippedCullDist = 0;
        skippedCam10 = 0;
        skippedNoLit = 0;

        uint sunPrimaryLightIndex = M.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint smodelCount = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);

        var matCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMat(uint ptr) => matCache.TryGetValue(ptr, out var m) ? m : (matCache[ptr] = assets.MaterialAt(ptr));

        var modelCache = new Dictionary<uint, (float LodCullOut, List<T6UiMaterial> Sections, int SkCam10)>();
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
                var secs = new List<T6UiMaterial>();
                int sk10 = 0;
                if (numSurfs > 0 && xsurfs != 0 && matHandles != 0)
                {
                    for (int k = 0; k < numSurfs; ++k)
                    {
                        uint mPtr = M.U32(matHandles + (uint)(surfIndex + k) * 4);
                        if (mPtr == 0) continue;
                        if (M.U8(mPtr + L.Material.cameraRegion) == 10) { ++sk10; continue; }
                        uint xs = xsurfs + (uint)(surfIndex + k) * L.XSurface.Size;
                        if ((M.U16(xs + L.XSurface.flags) & T6WorldProgramGeometry.XSurfaceQuantizedFlag) != 0 ||
                            M.U32(xs + L.XSurface.verts0) == 0 ||
                            M.U32(xs + L.XSurface.triIndices) == 0 ||
                            M.U16(xs + L.XSurface.triCount) == 0)
                            continue;
                        secs.Add(GetMat(mPtr));
                    }
                }
                modelCache[model] = info = (lodCullOut, secs, sk10);
            }

            if (info.Sections.Count == 0)
            {
                skippedCam10 += info.SkCam10;
                continue;
            }

            float cullDist = M.F32(inst + L.GfxStaticModelDrawInst.cullDist);
            float scale = M.F32(inst + L.GfxStaticModelDrawInst.placement + L.GfxPackedPlacement.scale);
            if (T6WorldGeometry.RetailCullDistance(cullDist, info.LodCullOut, scale) <= 0f)
            {
                ++skippedCullDist;
                continue;
            }

            skippedCam10 += info.SkCam10;
            byte primaryLight = M.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            bool anyLit = false;
            for (int s = 0; s < info.Sections.Count; ++s)
            {
                T6UiMaterial mat = info.Sections[s];
                int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                         : mat.HasTechnique(4) ? 4
                         : mat.HasTechnique(3) ? 3 : -1;
                if (tech < 0)
                {
                    ++skippedNoLit;
                    continue;
                }
                anyLit = true;
                ++drawnSections;
            }
            if (anyLit)
                ++drawnPlacements;
        }
    }

    static bool IsFiniteBounds(Vector3 min, Vector3 max) =>
        float.IsFinite(min.X) && float.IsFinite(min.Y) && float.IsFinite(min.Z) &&
        float.IsFinite(max.X) && float.IsFinite(max.Y) && float.IsFinite(max.Z) &&
        min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;
}
