using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>
/// One contiguous, non-overlapping distance band <c>[MinDrawDistance, MaxDrawDistance)</c> for a static-model LOD.
/// <c>MaxDrawDistance == 0</c> means unlimited distance.
/// </summary>
internal readonly record struct LodDistanceBand(int LodIndex, float MinDrawDistance, float MaxDrawDistance);

/// <summary>
/// Prepared multi-LOD draw plan for one static-model section (<c>GfxStaticModelDrawInst</c> + <c>XSurface</c>)
/// ready for publication through <see cref="T6WorldStaticModelPrograms.PublishStaticModels"/>.
/// </summary>
internal sealed class StaticModelSectionPlan
{
    /// <summary>0-based index into <c>GfxWorld.dpvs.smodelDrawInsts</c> (matches <c>T6StaticMeshInstance.SourceIndex</c>).</summary>
    public required int PlacementIndex { get; init; }
    /// <summary>0-based authored <c>XModel.lodInfo</c> index (<c>0..3</c>).</summary>
    public required int LodIndex { get; init; }
    public required uint StaticModelDrawInstPtr { get; init; }
    public required uint ModelPtr { get; init; }
    public required string ModelName { get; init; }
    public required bool IsDefaultModel { get; init; }
    public required uint XSurfacePtr { get; init; }
    public required uint MaterialPtr { get; init; }
    public required T6UiMaterial Material { get; init; }
    /// <summary>Selected world technique (<c>5</c> for sun-lit, <c>4</c> for non-sun lit, <c>3</c> for emissive fallback).</summary>
    public required int Technique { get; init; }
    /// <summary>Retail <c>MaterialPass.materialType</c> (<c>3</c> selects <see cref="T6VertexDeclType.PackedLmapVc"/>).</summary>
    public required byte MaterialType { get; init; }
    public bool UsesPackedLmapVc => MaterialType == T6WorldProgramGeometry.MaterialTypePackedLmapVc;
    public required byte PrimaryLightIndex { get; init; }
    public required byte Visibility { get; init; }
    public required byte ReflectionProbeIndex { get; init; }
    public required ushort ColorsIndex { get; init; }
    /// <summary>1-based handle into <c>$model_lighting</c> (<c>512x256x4</c> <c>Texture3D</c>).</summary>
    public required ushort StaticModelLightingHandle { get; init; }
    /// <summary>Row-vector placement world matrix (<c>R_DrawStaticModelDrawSurfPlacement</c>).</summary>
    public required Matrix4x4 WorldMatrix { get; init; }
    /// <summary>World-space placement origin for render-thread <c>CameraRelativeDrawOrigin</c> (<c>E6</c>).</summary>
    public required Vector3 WorldOrigin { get; init; }
    /// <summary>World-space origin (<c>placement.Origin</c>) used for engine distance-band LOD selection.</summary>
    public required Vector3 DistanceOrigin { get; init; }
    /// <summary>Transformed world-space AABB minimum for frustum culling (<c>E2</c>).</summary>
    public required Vector3 BoundsMin { get; init; }
    /// <summary>Transformed world-space AABB maximum for frustum culling (<c>E2</c>).</summary>
    public required Vector3 BoundsMax { get; init; }
    /// <summary>Minimum draw distance for this LOD band in world units (<c>0</c> for LOD0).</summary>
    public required float MinDrawDistance { get; init; }
    /// <summary>Maximum draw distance for this LOD band in world units (<c>0</c> = unlimited).</summary>
    public required float MaxDrawDistance { get; init; }
    /// <summary>Per-placement code constant inputs (world matrix, grid lighting <c>69..72</c>, probe SH <c>cb3+0x80</c>).</summary>
    public required T6ObjectCodeInputs ObjectInputs { get; init; }
    /// <summary>
    /// Deduplication key into <see cref="StaticModelWorldPlan.SharedGeometries"/> (<c>XSurfacePtr</c>) for
    /// <see cref="T6VertexDeclType.Packed"/> sections, or <c>0</c> for per-instance <see cref="T6VertexDeclType.PackedLmapVc"/>.
    /// </summary>
    public required uint SharedGeometryKey { get; init; }
    /// <summary>CPU-side geometry buffer (shared across instances when <see cref="SharedGeometryKey"/> != 0).</summary>
    public required WorldGeometryBufferData Geometry { get; init; }
}

/// <summary>
/// Complete CPU-side static-model world plan prepared from <c>GfxWorld.dpvs.smodelDrawInsts</c>,
/// with retail skip counters, multi-LOD distance bands, deduplicated <see cref="WorldGeometryBufferData"/>
/// per shared <c>XSurface</c>, and per-instance <c>PackedLmapVc</c> stream 2 vertex colors.
/// </summary>
internal sealed class StaticModelWorldPlan
{
    public required int TotalPlacements { get; init; }
    public required int DrawnPlacementCount { get; init; }
    public required int DrawnDefaultVoidPlacementCount { get; init; }
    public int MultiLodPlacementCount { get; init; }
    public int DrawnSectionCount => Sections.Count;
    public required int Technique3SectionCount { get; init; }
    public required int Technique4SectionCount { get; init; }
    public required int Technique5SectionCount { get; init; }
    public required int PackedSectionCount { get; init; }
    public required int PackedLmapVcSectionCount { get; init; }
    public required int SkippedNoDrawableLod0 { get; init; }
    public required int SkippedCullDist { get; init; }
    public required int SkippedCameraRegion { get; init; }
    public required int SkippedQuantizedOrEmpty { get; init; }
    public required int SkippedNoLitTechnique { get; init; }
    public required IReadOnlyList<StaticModelSectionPlan> Sections { get; init; }
    /// <summary>Deduplicated <see cref="T6VertexDeclType.Packed"/> geometries keyed by <c>XSurface</c> address.</summary>
    public required IReadOnlyDictionary<uint, WorldGeometryBufferData> SharedGeometries { get; init; }
}

/// <summary>
/// Owned GPU resources and publication accounting returned by
/// <see cref="T6WorldStaticModelPrograms.PublishStaticModels"/>.
/// </summary>
internal sealed class StaticModelPublishResult : IDisposable
{
    bool disposed_;

    public required IReadOnlyList<WorldIndexedDraw> Draws { get; init; }
    public required IReadOnlyList<WorldIndexedGeometry> Geometries { get; init; }
    public int PublishedDrawCount => Draws.Count;
    public required int PublishedSectionCount { get; init; }
    public required int PublishedPlacementCount { get; init; }
    public required int SharedGeometryUploadCount { get; init; }
    public required int PerInstanceGeometryUploadCount { get; init; }
    /// <summary>
    /// 0-based <c>smodelDrawInsts</c> placement indices where one or more sections were refused and rolled back
    /// so the caller can fall back to the converted path per placement without double-drawing or leaving holes.
    /// </summary>
    public required IReadOnlySet<int> RefusedPlacementIndices { get; init; }

    public void Dispose()
    {
        if (disposed_)
            return;
        disposed_ = true;
        for (int i = 0; i < Draws.Count; ++i)
            Draws[i].Dispose();
        for (int i = 0; i < Geometries.Count; ++i)
            Geometries[i].Dispose();
    }
}

/// <summary>
/// Retail T6 static-model LOD0 world planner and geometry publisher (task <c>B6</c>).
/// Enumerates <c>GfxWorld.dpvs.smodelDrawInsts</c>, enforces exact retail culling and skip rules,
/// shares GPU <see cref="WorldIndexedGeometry"/> buffers per <c>XSurface</c> for <c>Packed</c> sections,
/// extracts per-instance stream 2 <c>RGBA8</c> vertex colors for <c>PackedLmapVc</c> (<c>materialType == 3</c>),
/// and publishes draws through a caller-supplied section publisher delegate (wired by <c>B8</c> to <c>B2</c>).
/// </summary>
internal static class T6WorldStaticModelPrograms
{
    /// <summary>Retail <c>Material.cameraRegion</c> value skipped on static models (<c>CAMERA_REGION_NONE</c>).</summary>
    internal const byte SkippedCameraRegionValue = 10;

    /// <summary>Retail emissive technique index (fallback when neither lit nor lit_sun is present).</summary>
    internal const int TechniqueEmissive = T6MaterialPrograms.TechniqueEmissive;

    /// <summary>Retail lit technique index (non-sun primary light or fallback when technique 5 is absent).</summary>
    internal const int TechniqueLit = T6MaterialPrograms.TechniqueLit;

    /// <summary>Retail sun-lit technique index (used when <c>primaryLightIndex == sunPrimaryLightIndex</c>).</summary>
    internal const int TechniqueLitSun = T6MaterialPrograms.TechniqueLitSun;

    /// <summary>
    /// Selects the retail world technique for a static-model section: <c>5</c> when
    /// <paramref name="primaryLightIndex"/> matches <paramref name="sunPrimaryLightIndex"/> and the material
    /// has technique <c>5</c>, else <c>4</c> if present, else <c>3</c> (<c>emissive</c>) if present, else <c>-1</c> (skip).
    /// </summary>
    internal static int SelectLitTechnique(T6UiMaterial material, byte primaryLightIndex, uint sunPrimaryLightIndex)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (primaryLightIndex == sunPrimaryLightIndex && material.HasTechnique(TechniqueLitSun))
            return TechniqueLitSun;
        if (material.HasTechnique(TechniqueLit))
            return TechniqueLit;
        return material.HasTechnique(TechniqueEmissive) ? TechniqueEmissive : -1;
    }

    /// <summary>Authored LOD distance threshold at or above which distance is treated as unlimited (<c>MaxDrawDistance = 0</c>).</summary>
    internal const float UnlimitedLodDistanceThreshold = 1e9f;

    /// <summary>Returns the retail max draw distance, or <c>0</c> when the placement must be skipped.</summary>
    internal static float ComputeMaxDrawDistance(float cullDist, float lodCullOut, float scale) =>
        T6WorldGeometry.RetailCullDistance(cullDist, lodCullOut, scale);

    /// <summary>
    /// Computes contiguous, non-overlapping distance bands <c>[MinDrawDistance, MaxDrawDistance)</c> across
    /// authored model LODs (<c>0..3</c>), scaling retail <c>lodInfo[lod].dist</c> by effective placement scale
    /// (<c>max(scale, 1)</c>), clamping to <paramref name="placementMaxDrawDistance"/>, skipping empty/degenerate
    /// LODs cleanly without gaps or overlaps, and setting <c>MaxDrawDistance = 0</c> for unlimited final bands.
    /// </summary>
    internal static LodDistanceBand[] ComputeLodDistanceBands(
        IReadOnlyList<float> authoredDists,
        IReadOnlyList<bool> lodHasDrawableSections,
        float scale,
        float placementMaxDrawDistance)
    {
        ArgumentNullException.ThrowIfNull(authoredDists);
        ArgumentNullException.ThrowIfNull(lodHasDrawableSections);
        if (authoredDists.Count != lodHasDrawableSections.Count)
            throw new ArgumentException("authoredDists and lodHasDrawableSections must have the same length.");

        int count = authoredDists.Count;
        if (count == 0)
            return [];

        float s = float.IsFinite(scale) && scale > 1f ? scale : 1f;
        bool hasCap = float.IsFinite(placementMaxDrawDistance) &&
                      placementMaxDrawDistance > 0f &&
                      placementMaxDrawDistance < UnlimitedLodDistanceThreshold;
        float cap = hasCap ? placementMaxDrawDistance : 0f;

        int lastDrawableLod = -1;
        for (int lv = count - 1; lv >= 0; --lv)
        {
            if (lodHasDrawableSections[lv])
            {
                lastDrawableLod = lv;
                break;
            }
        }
        if (lastDrawableLod < 0)
            return [];

        var bands = new List<LodDistanceBand>(count);
        float cursor = 0f;

        for (int lv = 0; lv <= lastDrawableLod; ++lv)
        {
            if (!lodHasDrawableSections[lv])
                continue;

            float authored = authoredDists[lv];
            bool isLastDrawable = lv == lastDrawableLod;
            bool isUnlimitedAuthored = !float.IsFinite(authored) ||
                                       authored >= UnlimitedLodDistanceThreshold ||
                                       (isLastDrawable && authored <= 0f);

            if (isUnlimitedAuthored)
            {
                float bandMax = hasCap ? cap : 0f;
                if (bandMax > 0f && bandMax <= cursor)
                    break;
                bands.Add(new LodDistanceBand(lv, cursor, bandMax));
                break;
            }

            if (authored <= 0f)
                continue;

            float scaledEnd = authored * s;
            if (!float.IsFinite(scaledEnd) || scaledEnd >= UnlimitedLodDistanceThreshold)
            {
                float bandMax = hasCap ? cap : 0f;
                if (bandMax > 0f && bandMax <= cursor)
                    break;
                bands.Add(new LodDistanceBand(lv, cursor, bandMax));
                break;
            }

            if (hasCap && scaledEnd > cap)
                scaledEnd = cap;

            if (scaledEnd <= cursor)
                continue;

            bands.Add(new LodDistanceBand(lv, cursor, scaledEnd));
            cursor = scaledEnd;

            if (hasCap && cursor >= cap)
                break;
        }

        if (bands.Count == 0)
            return [];

        // Ensure the final emitted band covers up to the placement's cull cap (or unlimited if the final authored LOD was unlimited)
        // when trailing LODs were empty or skipped, leaving zero gaps.
        LodDistanceBand last = bands[^1];
        float finalAuthored = authoredDists[count - 1];
        bool finalAuthoredUnlimited = !float.IsFinite(finalAuthored) ||
                                      finalAuthored <= 0f ||
                                      finalAuthored >= UnlimitedLodDistanceThreshold;
        if (!hasCap && finalAuthoredUnlimited && last.MaxDrawDistance > 0f)
        {
            bands[^1] = last with { MaxDrawDistance = 0f };
        }
        else if (hasCap && last.MaxDrawDistance > 0f && last.MaxDrawDistance < cap)
        {
            bands[^1] = last with { MaxDrawDistance = cap };
        }

        return bands.ToArray();
    }

    /// <summary>Returns <see langword="true"/> when a static-model section material must be skipped by <c>cameraRegion</c>.</summary>
    internal static bool ShouldSkipCameraRegion(byte cameraRegion) => cameraRegion == SkippedCameraRegionValue;

    /// <summary>
    /// Builds the retail D3D row-vector placement world matrix (<c>R_DrawStaticModelDrawSurfPlacement</c> <c>0x008ee610</c>):
    /// <c>p_world = origin + scale * (p.x * axis0 + p.y * axis1 + p.z * axis2)</c>.
    /// </summary>
    internal static Matrix4x4 BuildPlacementWorldMatrix(
        Vector3 origin, Vector3 axis0, Vector3 axis1, Vector3 axis2, float scale) => new(
        axis0.X * scale, axis0.Y * scale, axis0.Z * scale, 0f,
        axis1.X * scale, axis1.Y * scale, axis1.Z * scale, 0f,
        axis2.X * scale, axis2.Y * scale, axis2.Z * scale, 0f,
        origin.X,        origin.Y,        origin.Z,        1f);

    /// <summary>
    /// Transforms a local-space AABB (<paramref name="localMin"/>, <paramref name="localMax"/>) by
    /// <paramref name="worldMatrix"/> into a tight world-space AABB (handles arbitrary rotation, scale, and mirroring).
    /// </summary>
    internal static (Vector3 Min, Vector3 Max) TransformBounds(
        Vector3 localMin, Vector3 localMax, in Matrix4x4 worldMatrix)
    {
        Vector3 center = (localMin + localMax) * 0.5f;
        Vector3 extents = (localMax - localMin) * 0.5f;
        Vector3 worldCenter = Vector3.Transform(center, worldMatrix);
        Vector3 worldExtents = new(
            MathF.Abs(worldMatrix.M11) * extents.X + MathF.Abs(worldMatrix.M21) * extents.Y + MathF.Abs(worldMatrix.M31) * extents.Z,
            MathF.Abs(worldMatrix.M12) * extents.X + MathF.Abs(worldMatrix.M22) * extents.Y + MathF.Abs(worldMatrix.M32) * extents.Z,
            MathF.Abs(worldMatrix.M13) * extents.X + MathF.Abs(worldMatrix.M23) * extents.Y + MathF.Abs(worldMatrix.M33) * extents.Z);
        return (worldCenter - worldExtents, worldCenter + worldExtents);
    }

    /// <summary>
    /// Enumerates all <c>GfxWorld.dpvs.smodelDrawInsts</c> LOD0 <c>XSurface</c> sections, applying retail skip
    /// and culling rules, deduplicating shared <c>Packed</c> geometries by <c>XSurface</c> pointer, extracting
    /// per-instance stream 2 <c>RGBA8</c> vertex colors for <c>PackedLmapVc</c> (<c>materialType == 3</c>), and
    /// building per-placement <see cref="T6ObjectCodeInputs"/> with grid lighting and reflection probe SH.
    /// </summary>
    internal static StaticModelWorldPlan PrepareStaticModels(
        XAssetDatabase database,
        uint gfxWorld,
        T6WorldCodeImages codeImages,
        T6UiAssets? uiAssets = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(codeImages);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld header address must be non-zero.", nameof(gfxWorld));

        XMemory mem = database.Memory;
        uiAssets ??= new T6UiAssets(database, database.PackRegistry as T6ImageSource);

        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint draw = gfxWorld + L.GfxWorld.draw;
        uint sunPrimaryLightIndex = mem.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint smodelCount = mem.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = mem.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);

        if (smodelCount > 0 && smodelDrawInsts == 0)
            throw new InvalidDataException($"GfxWorld has smodelCount={smodelCount} but null smodelDrawInsts.");

        int probeCount = mem.I32(draw + L.GfxWorldDraw.reflectionProbeCount);
        uint probesPtr = mem.U32(draw + L.GfxWorldDraw.field1_0x4);
        if (probeCount > 0 && probesPtr == 0)
            throw new InvalidDataException($"GfxWorld has reflectionProbeCount={probeCount} but null reflectionProbes array.");

        uint grid = gfxWorld + L.GfxWorld.lightGrid;
        uint coeffCount = mem.U32(grid + L.GfxLightGrid.coeffCount);
        uint colorCount = mem.U32(grid + L.GfxLightGrid.colorCount);
        uint maxLightGridBlocks = coeffCount != 0 ? coeffCount : colorCount;
        bool hasLightGrid = maxLightGridBlocks != 0;

        var matCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMaterial(uint matPtr) =>
            matCache.TryGetValue(matPtr, out var existing) ? existing : (matCache[matPtr] = uiAssets.MaterialAt(matPtr));

        var modelLodsCache = new Dictionary<uint, CachedModelLods>();
        var probeShCache = new Dictionary<byte, T6ShLightingInput>();
        var missingShIndexByColors = new Dictionary<ushort, int>();
        var missingShJobs = new List<(ushort ColorsIndex, uint Inst)>();
        var packedTaskIndexByXSurface = new Dictionary<uint, int>();
        var packedTasks = new List<(uint XSurfacePtr, byte MaterialType)>();
        var lmapVcTasks = new List<(uint XSurfacePtr, uint Inst, int Lod)>();
        var pendingPlacements = new List<PendingPlacementMeta>(checked((int)smodelCount));
        var pendingSections = new List<PendingSection>(checked((int)smodelCount) * 2);

        int drawnPlacementCount = 0;
        int drawnDefaultVoidPlacementCount = 0;
        int multiLodPlacementCount = 0;
        int tech3SectionCount = 0;
        int tech4SectionCount = 0;
        int tech5SectionCount = 0;
        int packedSectionCount = 0;
        int packedLmapVcSectionCount = 0;
        int skippedNoDrawableLod0 = 0;
        int skippedCullDist = 0;
        int skippedCameraRegion = 0;
        int skippedQuantizedOrEmpty = 0;
        int skippedNoLitTechnique = 0;

        for (uint i = 0; i < smodelCount; ++i)
        {
            uint inst = smodelDrawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint modelPtr = mem.U32(inst + L.GfxStaticModelDrawInst.model);
            if (modelPtr == 0)
                throw new InvalidDataException($"Static model placement {i} has null XModel.");

            if (!modelLodsCache.TryGetValue(modelPtr, out CachedModelLods? modelInfo))
            {
                modelInfo = ReadModelLods(database, mem, modelPtr, GetMaterial);
                modelLodsCache.Add(modelPtr, modelInfo);
            }

            if (modelInfo.Lods.Length == 0 || modelInfo.Lods[0].DrawableSections.Count == 0)
            {
                ++skippedNoDrawableLod0;
                if (modelInfo.Lods.Length > 0)
                {
                    skippedCameraRegion += modelInfo.Lods[0].SkippedCameraRegion;
                    skippedQuantizedOrEmpty += modelInfo.Lods[0].SkippedQuantizedOrEmpty;
                }
                continue;
            }

            float cullDist = mem.F32(inst + L.GfxStaticModelDrawInst.cullDist);
            uint placement = inst + L.GfxStaticModelDrawInst.placement;
            float scale = mem.F32(placement + L.GfxPackedPlacement.scale);
            float maxDrawDistance = ComputeMaxDrawDistance(cullDist, modelInfo.LodCullOut, scale);
            if (maxDrawDistance <= 0f)
            {
                ++skippedCullDist;
                continue;
            }

            Vector3 origin = ReadVec3(mem, placement + L.GfxPackedPlacement.origin);
            Vector3 axis0 = ReadVec3(mem, placement + L.GfxPackedPlacement.axis);
            Vector3 axis1 = ReadVec3(mem, placement + L.GfxPackedPlacement.axis + 12);
            Vector3 axis2 = ReadVec3(mem, placement + L.GfxPackedPlacement.axis + 24);
            Matrix4x4 worldMatrix = BuildPlacementWorldMatrix(origin, axis0, axis1, axis2, scale);

            byte primaryLightIndex = mem.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            byte visibility = mem.U8(inst + L.GfxStaticModelDrawInst.visibility);
            byte probeIndex = mem.U8(inst + L.GfxStaticModelDrawInst.reflectionProbeIndex);
            ushort colorsIndex = mem.U16(inst + L.GfxStaticModelDrawInst.colorsIndex);
            ushort lightingHandle = codeImages.GetStaticModelLightingHandle(colorsIndex);

            // Evaluate drawable sections for every authored LOD (0..numLods-1) before building distance bands.
            int numLods = modelInfo.Lods.Length;
            var authoredDists = new float[numLods];
            var lodHasDrawable = new bool[numLods];
            var resolvedByLod = new List<ResolvedLodSection>?[numLods];

            for (int lv = 0; lv < numLods; ++lv)
            {
                CachedModelLod lodInfo = modelInfo.Lods[lv];
                authoredDists[lv] = lodInfo.AuthoredDist;
                if (lv == 0)
                {
                    skippedCameraRegion += lodInfo.SkippedCameraRegion;
                    skippedQuantizedOrEmpty += lodInfo.SkippedQuantizedOrEmpty;
                }

                if (lodInfo.DrawableSections.Count == 0)
                    continue;

                var lodResolved = new List<ResolvedLodSection>(lodInfo.DrawableSections.Count);
                bool lowerLodMissingLmapVc = false;

                for (int s = 0; s < lodInfo.DrawableSections.Count; ++s)
                {
                    CachedLodSection sec = lodInfo.DrawableSections[s];
                    int technique = SelectLitTechnique(sec.Material, primaryLightIndex, sunPrimaryLightIndex);
                    if (technique < 0)
                    {
                        if (lv == 0)
                            ++skippedNoLitTechnique;
                        continue;
                    }

                    T6MaterialTechnique techObj = sec.Material.Technique(technique)!;
                    byte materialType = ResolveSectionMaterialType(techObj);
                    bool usesPackedLmapVc = materialType == T6WorldProgramGeometry.MaterialTypePackedLmapVc;

                    // Fail-open on lower LODs if per-instance lmapVertexColors is absent or too short for this LOD.
                    if (usesPackedLmapVc && lv > 0 && !HasValidLmapVertexColors(mem, inst, lv, sec.XSurfacePtr))
                    {
                        lowerLodMissingLmapVc = true;
                        break;
                    }

                    lodResolved.Add(new ResolvedLodSection(sec, technique, materialType, usesPackedLmapVc));
                }

                if (!lowerLodMissingLmapVc && lodResolved.Count > 0)
                {
                    resolvedByLod[lv] = lodResolved;
                    lodHasDrawable[lv] = true;
                }
            }

            LodDistanceBand[] bands = ComputeLodDistanceBands(authoredDists, lodHasDrawable, scale, maxDrawDistance);
            if (bands.Length == 0)
                continue;

            T6ShLightingInput? reflectionProbeSh = ReadReflectionProbeSh(
                mem, probesPtr, probeCount, probeIndex, probeShCache);

            bool hasResolvedSh;
            T6ShLightingInput resolvedSh = default;
            int missingShTaskIndex = -1;
            if (!hasLightGrid || colorsIndex >= maxLightGridBlocks || probeCount <= 0 || probeIndex >= probeCount)
            {
                hasResolvedSh = true;
            }
            else if (codeImages.TryGetModelLightingSh(colorsIndex, out T6ShLightingInput precomputedSh))
            {
                hasResolvedSh = true;
                resolvedSh = precomputedSh;
            }
            else
            {
                hasResolvedSh = false;
                if (!missingShIndexByColors.TryGetValue(colorsIndex, out missingShTaskIndex))
                {
                    missingShTaskIndex = missingShJobs.Count;
                    missingShIndexByColors.Add(colorsIndex, missingShTaskIndex);
                    missingShJobs.Add((colorsIndex, inst));
                }
            }

            int placementMetaIndex = pendingPlacements.Count;
            for (int b = 0; b < bands.Length; ++b)
            {
                LodDistanceBand band = bands[b];
                List<ResolvedLodSection> lodSections = resolvedByLod[band.LodIndex]!;
                for (int s = 0; s < lodSections.Count; ++s)
                {
                    ResolvedLodSection r = lodSections[s];
                    int geomTaskIndex;
                    if (r.UsesPackedLmapVc)
                    {
                        geomTaskIndex = lmapVcTasks.Count;
                        lmapVcTasks.Add((r.Section.XSurfacePtr, inst, band.LodIndex));
                        ++packedLmapVcSectionCount;
                    }
                    else
                    {
                        if (!packedTaskIndexByXSurface.TryGetValue(r.Section.XSurfacePtr, out geomTaskIndex))
                        {
                            geomTaskIndex = packedTasks.Count;
                            packedTaskIndexByXSurface.Add(r.Section.XSurfacePtr, geomTaskIndex);
                            packedTasks.Add((r.Section.XSurfacePtr, r.MaterialType));
                        }
                        ++packedSectionCount;
                    }

                    pendingSections.Add(new PendingSection(
                        PlacementMetaIndex: placementMetaIndex,
                        LodIndex: band.LodIndex,
                        MinDrawDistance: band.MinDrawDistance,
                        MaxDrawDistance: band.MaxDrawDistance,
                        XSurfacePtr: r.Section.XSurfacePtr,
                        MaterialPtr: r.Section.MaterialPtr,
                        Material: r.Section.Material,
                        Technique: r.Technique,
                        MaterialType: r.MaterialType,
                        UsesPackedLmapVc: r.UsesPackedLmapVc,
                        GeomTaskIndex: geomTaskIndex));

                    if (r.Technique == TechniqueLitSun)
                        ++tech5SectionCount;
                    else if (r.Technique == TechniqueLit)
                        ++tech4SectionCount;
                    else
                        ++tech3SectionCount;
                }
            }

            pendingPlacements.Add(new PendingPlacementMeta(
                PlacementIndex: (int)i,
                StaticModelDrawInstPtr: inst,
                ModelPtr: modelPtr,
                ModelName: modelInfo.Name,
                IsDefaultModel: modelInfo.IsDefault,
                PrimaryLightIndex: primaryLightIndex,
                Visibility: visibility,
                ReflectionProbeIndex: probeIndex,
                ColorsIndex: colorsIndex,
                StaticModelLightingHandle: lightingHandle,
                WorldMatrix: worldMatrix,
                WorldOrigin: origin,
                ReflectionProbeSh: reflectionProbeSh,
                HasResolvedSh: hasResolvedSh,
                ResolvedSh: resolvedSh,
                MissingShTaskIndex: missingShTaskIndex));
            ++drawnPlacementCount;
            if (modelInfo.IsDefault)
                ++drawnDefaultVoidPlacementCount;
            if (bands.Length >= 2)
                ++multiLodPlacementCount;
        }

        // Phase 2: Parallel CPU fallback lightgrid sampling (only when codeImages lacks precomputed SH)
        // and parallel XSurface geometry extraction into pre-sized arrays.
        T6ShLightingInput[] missingShResults = missingShJobs.Count == 0
            ? []
            : new T6ShLightingInput[missingShJobs.Count];
        if (missingShJobs.Count == 1)
        {
            var localGrid = new T6LightGrid(mem, gfxWorld);
            localGrid.SampleStaticModel(missingShJobs[0].Inst);
            ReadOnlySpan<Vector4> harmonics = localGrid.SphericalHarmonics;
            missingShResults[0] = new T6ShLightingInput(harmonics[0], harmonics[1], harmonics[2]);
        }
        else if (missingShJobs.Count > 1)
        {
            Parallel.For(
                0,
                missingShJobs.Count,
                () => new T6LightGrid(mem, gfxWorld),
                (idx, _, localGrid) =>
                {
                    localGrid.SampleStaticModel(missingShJobs[idx].Inst);
                    ReadOnlySpan<Vector4> harmonics = localGrid.SphericalHarmonics;
                    missingShResults[idx] = new T6ShLightingInput(harmonics[0], harmonics[1], harmonics[2]);
                    return localGrid;
                },
                static _ => { });
        }

        var packedResults = new WorldGeometryBufferData[packedTasks.Count];
        if (packedTasks.Count == 1)
        {
            var (xsurface, materialType) = packedTasks[0];
            packedResults[0] = T6WorldProgramGeometry.ExtractStaticModelGeometry(mem, xsurface, materialType);
        }
        else if (packedTasks.Count > 1)
        {
            Parallel.For(0, packedTasks.Count, idx =>
            {
                var (xsurface, materialType) = packedTasks[idx];
                packedResults[idx] = T6WorldProgramGeometry.ExtractStaticModelGeometry(mem, xsurface, materialType);
            });
        }

        var lmapVcResults = new WorldGeometryBufferData[lmapVcTasks.Count];
        if (lmapVcTasks.Count == 1)
        {
            var (xsurface, inst, lod) = lmapVcTasks[0];
            lmapVcResults[0] = T6WorldProgramGeometry.ExtractStaticModelGeometry(
                mem, xsurface, T6WorldProgramGeometry.MaterialTypePackedLmapVc, staticModelDrawInst: inst, lod: lod);
        }
        else if (lmapVcTasks.Count > 1)
        {
            Parallel.For(0, lmapVcTasks.Count, idx =>
            {
                var (xsurface, inst, lod) = lmapVcTasks[idx];
                lmapVcResults[idx] = T6WorldProgramGeometry.ExtractStaticModelGeometry(
                    mem, xsurface, T6WorldProgramGeometry.MaterialTypePackedLmapVc, staticModelDrawInst: inst, lod: lod);
            });
        }

        // Phase 3: Deterministic merge into SharedGeometries and Sections in exact placement/LOD/section order.
        var sharedGeometries = new Dictionary<uint, WorldGeometryBufferData>(packedTasks.Count);
        for (int idx = 0; idx < packedTasks.Count; ++idx)
            sharedGeometries.Add(packedTasks[idx].XSurfacePtr, packedResults[idx]);

        var objectInputsByPlacement = new T6ObjectCodeInputs[pendingPlacements.Count];
        for (int p = 0; p < pendingPlacements.Count; ++p)
        {
            PendingPlacementMeta pm = pendingPlacements[p];
            T6ShLightingInput lightingSh = pm.HasResolvedSh ? pm.ResolvedSh : missingShResults[pm.MissingShTaskIndex];
            objectInputsByPlacement[p] = T6CodeConstants.CreateRetailStaticModelObjectInputs(
                worldMatrix: pm.WorldMatrix,
                lightingHandle: pm.StaticModelLightingHandle,
                visibility: pm.Visibility,
                lightingSh: lightingSh,
                reflectionProbeSh: pm.ReflectionProbeSh);
        }

        var sections = new List<StaticModelSectionPlan>(pendingSections.Count);
        for (int s = 0; s < pendingSections.Count; ++s)
        {
            PendingSection ps = pendingSections[s];
            PendingPlacementMeta pm = pendingPlacements[ps.PlacementMetaIndex];
            WorldGeometryBufferData geometry = ps.UsesPackedLmapVc
                ? lmapVcResults[ps.GeomTaskIndex]
                : packedResults[ps.GeomTaskIndex];
            uint sharedKey = ps.UsesPackedLmapVc ? 0u : ps.XSurfacePtr;
            var (boundsMin, boundsMax) = TransformBounds(geometry.BoundsMin, geometry.BoundsMax, pm.WorldMatrix);

            sections.Add(new StaticModelSectionPlan
            {
                PlacementIndex = pm.PlacementIndex,
                LodIndex = ps.LodIndex,
                StaticModelDrawInstPtr = pm.StaticModelDrawInstPtr,
                ModelPtr = pm.ModelPtr,
                ModelName = pm.ModelName,
                IsDefaultModel = pm.IsDefaultModel,
                XSurfacePtr = ps.XSurfacePtr,
                MaterialPtr = ps.MaterialPtr,
                Material = ps.Material,
                Technique = ps.Technique,
                MaterialType = ps.MaterialType,
                PrimaryLightIndex = pm.PrimaryLightIndex,
                Visibility = pm.Visibility,
                ReflectionProbeIndex = pm.ReflectionProbeIndex,
                ColorsIndex = pm.ColorsIndex,
                StaticModelLightingHandle = pm.StaticModelLightingHandle,
                WorldMatrix = pm.WorldMatrix,
                WorldOrigin = pm.WorldOrigin,
                DistanceOrigin = pm.WorldOrigin,
                BoundsMin = boundsMin,
                BoundsMax = boundsMax,
                MinDrawDistance = ps.MinDrawDistance,
                MaxDrawDistance = ps.MaxDrawDistance,
                ObjectInputs = objectInputsByPlacement[ps.PlacementMetaIndex],
                SharedGeometryKey = sharedKey,
                Geometry = geometry,
            });
        }

        return new StaticModelWorldPlan
        {
            TotalPlacements = (int)smodelCount,
            DrawnPlacementCount = drawnPlacementCount,
            DrawnDefaultVoidPlacementCount = drawnDefaultVoidPlacementCount,
            MultiLodPlacementCount = multiLodPlacementCount,
            Technique3SectionCount = tech3SectionCount,
            Technique4SectionCount = tech4SectionCount,
            Technique5SectionCount = tech5SectionCount,
            PackedSectionCount = packedSectionCount,
            PackedLmapVcSectionCount = packedLmapVcSectionCount,
            SkippedNoDrawableLod0 = skippedNoDrawableLod0,
            SkippedCullDist = skippedCullDist,
            SkippedCameraRegion = skippedCameraRegion,
            SkippedQuantizedOrEmpty = skippedQuantizedOrEmpty,
            SkippedNoLitTechnique = skippedNoLitTechnique,
            Sections = sections,
            SharedGeometries = sharedGeometries,
        };
    }

    /// <summary>
    /// Uploads deduplicated shared <see cref="WorldIndexedGeometry"/> buffers (and per-instance
    /// <c>PackedLmapVc</c> geometries) into <paramref name="world"/> and publishes every planned section
    /// via <paramref name="publishSection"/>. Publication is atomic per placement: if any section of a
    /// placement returns <see langword="null"/> or an empty draw list, all draws already created for that
    /// placement are disposed and its <c>PlacementIndex</c> is added to
    /// <see cref="StaticModelPublishResult.RefusedPlacementIndices"/> for clean converted fallback.
    /// </summary>
    internal static StaticModelPublishResult PublishStaticModels(
        World world,
        StaticModelWorldPlan plan,
        Func<StaticModelSectionPlan, WorldIndexedGeometry, IReadOnlyList<WorldIndexedDraw>?> publishSection,
        Action<int, StaticModelSectionPlan, string>? onSectionRefused = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(publishSection);

        var uploadedShared = new Dictionary<uint, WorldIndexedGeometry>(plan.SharedGeometries.Count);
        var allGeometries = new List<WorldIndexedGeometry>(plan.SharedGeometries.Count + plan.PackedLmapVcSectionCount);
        var allDraws = new List<WorldIndexedDraw>(plan.Sections.Count);
        var refusedPlacements = new HashSet<int>();

        int publishedPlacementCount = 0;
        int publishedSectionCount = 0;
        int perInstanceUploadCount = 0;

        try
        {
            int index = 0;
            int total = plan.Sections.Count;
            while (index < total)
            {
                int placementIndex = plan.Sections[index].PlacementIndex;
                int groupEnd = index + 1;
                while (groupEnd < total && plan.Sections[groupEnd].PlacementIndex == placementIndex)
                    ++groupEnd;

                var placementDraws = new List<WorldIndexedDraw>(groupEnd - index);
                var placementPerInstanceGeoms = new List<WorldIndexedGeometry>();
                bool placementRefused = false;

                for (int s = index; s < groupEnd; ++s)
                {
                    StaticModelSectionPlan section = plan.Sections[s];
                    WorldIndexedGeometry geometry;

                    if (section.SharedGeometryKey != 0)
                    {
                        if (!uploadedShared.TryGetValue(section.SharedGeometryKey, out WorldIndexedGeometry? shared))
                        {
                            shared = T6WorldProgramGeometry.CreateIndexedGeometry(world, section.Geometry);
                            uploadedShared.Add(section.SharedGeometryKey, shared);
                            allGeometries.Add(shared);
                        }
                        geometry = shared;
                    }
                    else
                    {
                        geometry = T6WorldProgramGeometry.CreateIndexedGeometry(world, section.Geometry);
                        placementPerInstanceGeoms.Add(geometry);
                    }

                    IReadOnlyList<WorldIndexedDraw>? sectionDraws = null;
                    string? refusalReason = null;
                    try
                    {
                        sectionDraws = publishSection(section, geometry);
                        if (sectionDraws is null || sectionDraws.Count == 0)
                            refusalReason = "Section publisher refused or emitted zero draws.";
                    }
                    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException)
                    {
                        refusalReason = ex.Message;
                    }

                    if (refusalReason is not null)
                    {
                        placementRefused = true;
                        onSectionRefused?.Invoke(placementIndex, section, refusalReason);
                        break;
                    }

                    for (int d = 0; d < sectionDraws!.Count; ++d)
                        placementDraws.Add(sectionDraws[d]);
                }

                if (placementRefused)
                {
                    for (int d = 0; d < placementDraws.Count; ++d)
                        placementDraws[d].Dispose();
                    for (int g = 0; g < placementPerInstanceGeoms.Count; ++g)
                        placementPerInstanceGeoms[g].Dispose();
                    refusedPlacements.Add(placementIndex);
                }
                else
                {
                    allDraws.AddRange(placementDraws);
                    allGeometries.AddRange(placementPerInstanceGeoms);
                    perInstanceUploadCount += placementPerInstanceGeoms.Count;
                    ++publishedPlacementCount;
                    publishedSectionCount += groupEnd - index;
                }

                index = groupEnd;
            }
        }
        catch
        {
            for (int d = 0; d < allDraws.Count; ++d)
                allDraws[d].Dispose();
            for (int g = 0; g < allGeometries.Count; ++g)
                allGeometries[g].Dispose();
            throw;
        }

        return new StaticModelPublishResult
        {
            Draws = allDraws,
            Geometries = allGeometries,
            PublishedSectionCount = publishedSectionCount,
            PublishedPlacementCount = publishedPlacementCount,
            SharedGeometryUploadCount = uploadedShared.Count,
            PerInstanceGeometryUploadCount = perInstanceUploadCount,
            RefusedPlacementIndices = refusedPlacements,
        };
    }

    // =========================================================================
    // Internal Helpers
    // =========================================================================

    readonly record struct CachedLodSection(uint XSurfacePtr, uint MaterialPtr, T6UiMaterial Material);

    readonly record struct ResolvedLodSection(
        CachedLodSection Section,
        int Technique,
        byte MaterialType,
        bool UsesPackedLmapVc);

    readonly record struct PendingPlacementMeta(
        int PlacementIndex,
        uint StaticModelDrawInstPtr,
        uint ModelPtr,
        string ModelName,
        bool IsDefaultModel,
        byte PrimaryLightIndex,
        byte Visibility,
        byte ReflectionProbeIndex,
        ushort ColorsIndex,
        ushort StaticModelLightingHandle,
        Matrix4x4 WorldMatrix,
        Vector3 WorldOrigin,
        T6ShLightingInput? ReflectionProbeSh,
        bool HasResolvedSh,
        T6ShLightingInput ResolvedSh,
        int MissingShTaskIndex);

    readonly record struct PendingSection(
        int PlacementMetaIndex,
        int LodIndex,
        float MinDrawDistance,
        float MaxDrawDistance,
        uint XSurfacePtr,
        uint MaterialPtr,
        T6UiMaterial Material,
        int Technique,
        byte MaterialType,
        bool UsesPackedLmapVc,
        int GeomTaskIndex);

    sealed record CachedModelLod(
        int LodIndex,
        float AuthoredDist,
        List<CachedLodSection> DrawableSections,
        int SkippedCameraRegion,
        int SkippedQuantizedOrEmpty);

    sealed record CachedModelLods(
        string Name,
        bool IsDefault,
        float LodCullOut,
        CachedModelLod[] Lods);

    static bool HasValidLmapVertexColors(XMemory mem, uint inst, int lod, uint xsurface)
    {
        if (lod is < 0 or >= 4)
            return false;
        uint lmapInfo = inst + L.GfxStaticModelDrawInst.lmapVertexInfo +
                        (uint)lod * L.GfxStaticModelLmapVertexInfo.Size;
        uint lmapColorsPtr = mem.U32(lmapInfo + L.GfxStaticModelLmapVertexInfo.lmapVertexColors);
        ushort numLmapColors = mem.U16(lmapInfo + L.GfxStaticModelLmapVertexInfo.numLmapVertexColors);
        if (lmapColorsPtr == 0 || numLmapColors == 0)
            return false;
        ushort vertCount = mem.U16(xsurface + L.XSurface.vertCount);
        ushort baseVertIndex = mem.U16(xsurface + L.XSurface.baseVertIndex);
        return (long)baseVertIndex + vertCount <= numLmapColors;
    }

    static CachedModelLods ReadModelLods(
        XAssetDatabase database,
        XMemory mem,
        uint modelPtr,
        Func<uint, T6UiMaterial> getMaterial)
    {
        string modelName = mem.CString(mem.U32(modelPtr + L.XModel.name));
        bool isDefault = database.IsDefault(XAssetType.XModel, modelName);

        int numLods = Math.Clamp((int)mem.I16(modelPtr + L.XModel.numLods), 0, 4);
        int totalSurfs = mem.U8(modelPtr + L.XModel.numsurfs);
        uint xsurfs = mem.U32(modelPtr + L.XModel.surfs);
        uint matHandles = mem.U32(modelPtr + L.XModel.materialHandles);

        var authoredDists = new float[numLods];
        var lods = new CachedModelLod[numLods];

        for (int lv = 0; lv < numLods; ++lv)
        {
            uint lodAddr = modelPtr + L.XModel.lodInfo + (uint)lv * L.XModelLodInfo.Size;
            float dist = mem.F32(lodAddr + L.XModelLodInfo.dist);
            authoredDists[lv] = dist;

            int numSurfs = mem.U16(lodAddr + L.XModelLodInfo.numsurfs);
            int surfIndex = mem.U16(lodAddr + L.XModelLodInfo.surfIndex);

            var drawable = new List<CachedLodSection>();
            int skippedCam10 = 0;
            int skippedQuantOrEmpty = 0;

            bool surfRangeValid = numSurfs > 0 && xsurfs != 0 && matHandles != 0 &&
                                  (lv == 0 || totalSurfs == 0 || surfIndex + numSurfs <= totalSurfs);
            if (surfRangeValid)
            {
                for (int k = 0; k < numSurfs; ++k)
                {
                    uint matPtr = mem.U32(matHandles + (uint)(surfIndex + k) * 4);
                    if (matPtr == 0)
                        continue;

                    byte cameraRegion = mem.U8(matPtr + L.Material.cameraRegion);
                    if (ShouldSkipCameraRegion(cameraRegion))
                    {
                        ++skippedCam10;
                        continue;
                    }

                    uint xs = xsurfs + (uint)(surfIndex + k) * L.XSurface.Size;
                    if ((mem.U16(xs + L.XSurface.flags) & T6WorldProgramGeometry.XSurfaceQuantizedFlag) != 0 ||
                        mem.U32(xs + L.XSurface.verts0) == 0 ||
                        mem.U32(xs + L.XSurface.triIndices) == 0 ||
                        mem.U16(xs + L.XSurface.triCount) == 0)
                    {
                        ++skippedQuantOrEmpty;
                        continue;
                    }

                    drawable.Add(new CachedLodSection(xs, matPtr, getMaterial(matPtr)));
                }
            }

            lods[lv] = new CachedModelLod(lv, dist, drawable, skippedCam10, skippedQuantOrEmpty);
        }

        float lodCullOut = T6WorldGeometry.LodCullOutDistance(authoredDists);
        return new CachedModelLods(modelName, isDefault, lodCullOut, lods);
    }

    static byte ResolveSectionMaterialType(T6MaterialTechnique technique)
    {
        for (int p = 0; p < technique.Passes.Count; ++p)
        {
            if (technique.Passes[p].MaterialType == T6WorldProgramGeometry.MaterialTypePackedLmapVc)
                return T6WorldProgramGeometry.MaterialTypePackedLmapVc;
        }
        return technique.Passes.Count > 0 ? technique.Passes[0].MaterialType : (byte)0;
    }

    static T6ShLightingInput? ReadReflectionProbeSh(
        XMemory mem,
        uint probesPtr,
        int probeCount,
        byte probeIndex,
        Dictionary<byte, T6ShLightingInput> cache)
    {
        if (probeCount <= 0 || probesPtr == 0)
            return null;

        byte resolvedIndex = probeIndex < probeCount ? probeIndex : (byte)0;
        if (cache.TryGetValue(resolvedIndex, out T6ShLightingInput cached))
            return cached;

        uint probe = probesPtr + (uint)resolvedIndex * L.GfxReflectionProbe.Size;
        uint shBase = probe + L.GfxReflectionProbe.lightingSH;
        var sh = new T6ShLightingInput(
            ReadVec4(mem, shBase),
            ReadVec4(mem, shBase + 16),
            ReadVec4(mem, shBase + 32));
        cache.Add(resolvedIndex, sh);
        return sh;
    }

    static Vector3 ReadVec3(XMemory mem, uint address) =>
        new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8));

    static Vector4 ReadVec4(XMemory mem, uint address) =>
        new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8), mem.F32(address + 12));
}
