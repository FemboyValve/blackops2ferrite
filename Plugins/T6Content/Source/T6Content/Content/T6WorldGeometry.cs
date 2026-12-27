using System.Numerics;
using System.Runtime.CompilerServices;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Render geometry of a map: the world's drawable GfxSurfaces, and the static models as shared meshes placed by
/// instances (baked in at their placements where an instance cannot express the placement).
/// Every decode follows a retail reader; the citations are in docs/T6ExtractionSpec.md sections 1-3.
/// </summary>
internal static class T6WorldGeometry
{
    // GfxSurface.flags (spec §2).
    const byte SurfaceIsSky = 0x4;
    const byte SurfaceNoDraw = 0x8;
    // XSurface.flags bit 0: QUANTIZED, verts0 absent (spec §3).
    const ushort XSurfaceQuantized = 0x1;
    // Material.cameraRegion skipped by R_SkinStaticModelsCameraForLod (0x008b8920).
    const byte CameraRegionSkippedByStaticModels = 10;

    /// <summary>
    /// Retail default XModel asset name (<c>g_defaultAssetName[ASSET_TYPE_XMODEL]</c>,
    /// <c>DB_CreateDefaultEntry</c> 00529060). Unresolved GUMP static models resolve to a copy of this asset at level
    /// load and revert to it when their GUMP zone is flushed.
    /// </summary>
    internal const string DefaultModelName = "void";

    /// <summary>Neutral static mesh identity for the retail default ("void") placeholder XModel.</summary>
    internal static string VoidMeshIdentity => T6ContentPlugin.StaticMeshIdentity(DefaultModelName);

    /// <summary>
    /// One instanced static-model placement whose XModel resolved to the retail default ("void") placeholder at world
    /// extraction time (<c>DB_CreateDefaultEntry</c> 00529060). Retains the original XModel asset name, neutral
    /// identities, instance list index (<see cref="InstanceIndex"/>, matching <c>World.SetStaticMeshInstanceMesh</c>),
    /// and retail draw-inst cull inputs so GUMP load/flush can swap in the real XModel mesh and restore the placeholder
    /// without altering the serialized WJ01 format.
    /// </summary>
    internal readonly record struct DefaultStaticModelPlacement(
        int InstanceIndex,
        int SourceIndex,
        string ModelName,
        string MeshIdentity,
        string VoidIdentity,
        float DrawInstCullDist,
        float Scale,
        float AuthoredCullDistance);

    /// <summary>
    /// A previously-void static model XModel resolved from a loaded GUMP zone in <see cref="XAssetDatabase"/>.
    /// </summary>
    internal readonly record struct ResolvedDefaultModel(
        string ModelName,
        string MeshIdentity,
        string? DefiningZone,
        T6StaticMesh Mesh)
    {
        /// <summary>Retail draw distance for a placement of this resolved XModel.</summary>
        internal float CullDistanceFor(float drawInstCullDist, float scale) =>
            RetailCullDistance(drawInstCullDist, Mesh.LodCullOutDistance, scale);
    }

    static readonly ConditionalWeakTable<T6World, IReadOnlyList<DefaultStaticModelPlacement>> s_defaultPlacementsByWorld = new();
    static readonly ConditionalWeakTable<XAssetDatabase, IReadOnlyList<DefaultStaticModelPlacement>> s_defaultPlacementsByDatabase = new();

    /// <summary>Default/void static model placements recorded when <paramref name="world"/> was extracted.</summary>
    internal static IReadOnlyList<DefaultStaticModelPlacement> DefaultPlacementsOf(T6World world) =>
        s_defaultPlacementsByWorld.TryGetValue(world, out var list) ? list : [];

    /// <summary>Default/void static model placements recorded for the latest map extracted on <paramref name="database"/>.</summary>
    internal static IReadOnlyList<DefaultStaticModelPlacement> DefaultPlacementsOf(XAssetDatabase database) =>
        s_defaultPlacementsByDatabase.TryGetValue(database, out var list) ? list : [];

    /// <summary>
    /// World surfaces surfaces[0 .. models[0].surfaceCount) (R_SortWorldSurfaces 0x008bc740) that the camera draws:
    /// the lit, lit-translucent, emissive-opaque and emissive-translucent ranges of R_AddAllBspDrawSurfacesCamera
    /// (0x008d9ae0), without NO_DRAW (R_AddAllBspDrawSurfacesCameraNonlit tests flags &amp; 8) and without sky
    /// surfaces (a sky is not expressible in WJ01). Each surface keeps its retail primary light
    /// (GfxSurface.primaryLightIndex, resolved by <paramref name="lights"/>; without it no surface names a light).
    /// </summary>
    public static void AddWorldSurfaces(LoadedZone zone, uint gfxWorld, T6World world, T6WorldStats stats,
        T6WorldLightmaps? lightmaps = null, T6PrimaryLightAssignment? lights = null)
    {
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint draw = gfxWorld + L.GfxWorld.draw;
        uint models = zone.U32(gfxWorld + L.GfxWorld.models);
        if (models == 0 || zone.I32(gfxWorld + L.GfxWorld.modelCount) < 1)
            throw new InvalidDataException("GfxWorld has no world model");
        uint surfaceCount = zone.U32(models + L.GfxBrushModel.surfaceCount);
        uint totalSurfaces = zone.U32(gfxWorld + L.GfxWorld.surfaceCount);
        if (surfaceCount > totalSurfaces)
            throw new InvalidDataException($"world model has {surfaceCount} surfaces of {totalSurfaces}");
        uint surfaces = zone.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        if (surfaceCount != 0 && surfaces == 0)
            throw new InvalidDataException("GfxWorld.dpvs.surfaces is null");

        uint vertexData = zone.U32(draw + L.GfxWorldDraw.vd0 + L.GfxWorldVertexData0.data);
        uint vertexDataSize = zone.U32(draw + L.GfxWorldDraw.vertexDataSize0);
        uint indices = zone.U32(draw + L.GfxWorldDraw.indices);
        uint indexCount = zone.U32(draw + L.GfxWorldDraw.indexCount);

        var ranges = new (uint Begin, uint End)[]
        {
            (zone.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin), zone.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd)),
            (zone.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin), zone.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd)),
            (zone.U32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsBegin), zone.U32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsEnd)),
            (zone.U32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsBegin), zone.U32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsEnd)),
        };

        stats.WorldSurfaceCount = (int)surfaceCount;
        // Source surface -> emitted surface, for the static visibility export (-1: not emitted).
        int[] emittedOf = new int[totalSurfaces];
        Array.Fill(emittedOf, -1);
        world.SurfaceOrigins = new T6WorldSurfaceOrigins(emittedOf, []);
        // One global vertex per (vertexDataOffset0 base, local u16 index): surfaces sharing a base share vertices.
        var remap = new Dictionary<long, uint>();
        var bases = new HashSet<int>();
        for (uint s = 0; s < surfaceCount; ++s)
        {
            if (!ranges.Any(r => s >= r.Begin && s < r.End))
            {
                ++stats.WorldSurfacesOutsideDrawRanges;
                continue;
            }
            uint surface = surfaces + s * L.GfxSurface.Size;
            byte flags = zone.U8(surface + L.GfxSurface.flags);
            if ((flags & SurfaceNoDraw) != 0)
            {
                ++stats.WorldSurfacesSkippedNoDraw;
                continue;
            }
            if ((flags & SurfaceIsSky) != 0)
            {
                ++stats.WorldSurfacesSkippedSky;
                continue;
            }

            uint tris = surface + L.GfxSurface.tris;
            byte lightmapIndex = zone.U8(surface + L.GfxSurface.lightmapIndex);
            if (lightmapIndex != 31 && lightmaps is not null)
            {
                if (lightmapIndex >= lightmaps.Count)
                    throw new InvalidDataException($"world surface {s}: lightmap index {lightmapIndex} outside {lightmaps.Count}");
                ++stats.LightmappedSurfaces;
            }
            int vertexBase = zone.I32(tris + L.srfTriangles_t.vertexDataOffset0);
            int triCount = zone.U16(tris + L.srfTriangles_t.triCount);
            int baseIndex = zone.I32(tris + L.srfTriangles_t.baseIndex);
            if (triCount == 0)
            {
                ++stats.WorldSurfacesEmptyTris;
                continue;
            }
            if (vertexBase < 0 || baseIndex < 0 || (ulong)baseIndex + (ulong)triCount * 3 > indexCount)
                throw new InvalidDataException($"world surface {s}: index range {baseIndex}+{triCount * 3} outside {indexCount}");
            string material = MaterialName(zone, zone.U32(surface + L.GfxSurface.material), $"world surface {s}");

            bases.Add(vertexBase);
            uint firstIndex = (uint)world.Indices.Count;
            for (int i = 0; i < triCount * 3; ++i)
            {
                ushort local = zone.U16(indices + (uint)(baseIndex + i) * 2);
                long key = ((long)vertexBase << 24) | ((long)lightmapIndex << 16) | local;
                if (!remap.TryGetValue(key, out uint global))
                {
                    ulong offset = (ulong)vertexBase + (ulong)local * L.GfxPackedWorldVertex.Size;
                    if (offset + L.GfxPackedWorldVertex.Size > vertexDataSize)
                        throw new InvalidDataException($"world surface {s}: vertex {local} at +{vertexBase} outside vd0 ({vertexDataSize} bytes)");
                    global = (uint)world.Vertices.Count;
                    T6Vertex vertex = DecodeVertex(zone, vertexData + (uint)offset, L.GfxPackedWorldVertex.xyz,
                        L.GfxPackedWorldVertex.normal, L.GfxPackedWorldVertex.texCoord, stats);
                    if (lightmapIndex != 31 && lightmaps is not null)
                    {
                        uint packed = zone.U32(vertexData + (uint)offset + L.GfxPackedWorldVertex.lmapCoord);
                        // PackedLmapCoords is the R16G16_UNORM stream element used by the packed-world vertex
                        // declaration; unlike PackedTexCoords, its two words are not IEEE binary16 values.
                        var uv = new Vector2((ushort)(packed & 0xFFFF) / 65535f,
                            (ushort)(packed >> 16) / 65535f);
                        vertex = vertex with { LightmapCoord = lightmaps.AtlasCoord(lightmapIndex, uv), LightmapWeight = 1 };
                    }
                    world.Vertices.Add(vertex);
                    remap.Add(key, global);
                }
                world.Indices.Add(global);
            }
            emittedOf[s] = world.Surfaces.Count;
            // GfxSurface.primaryLightIndex (+54): the one primary light retail lights this surface with.
            uint primaryLight = lights?.Resolve(zone.U8(surface + L.GfxSurface.primaryLightIndex), stats.WorldSurfacePrimaryLights) ?? 0u;
            world.Surfaces.Add(new T6Surface(firstIndex, (uint)triCount * 3, material, PrimaryLight: primaryLight));
            ++stats.WorldSurfacesEmitted;
        }
        stats.WorldVertexBases = bases.Count;
        stats.WorldVertices = world.Vertices.Count;
    }

    /// <summary>
    /// Every dpvs.smodelDrawInsts[i], i &lt; smodelCount, at LOD 0 (R_SkinStaticModelsCameraForLod 0x008b8920),
    /// placed as R_DrawStaticModelDrawSurfPlacement (0x008ee610) does: the placement's axis rows scaled by its scale
    /// are the rows of the D3D row-vector world matrix and its origin the translation, so a model-space point p lands
    /// at <c>origin + scale * (p.x * axis[0] + p.y * axis[1] + p.z * axis[2])</c>. axis[0], axis[1] and axis[2] are
    /// therefore the model's +X, +Y and +Z in world space: forward, left and up. Each XModel's LOD 0 is extracted
    /// once as a <see cref="T6StaticMesh"/>; a placement the neutral instance form can express (see
    /// <see cref="Instanceable"/>) becomes a <see cref="T6StaticMeshInstance"/>, any other is baked into the world
    /// geometry at its placement.
    /// </summary>
    public static void AddStaticModels(LoadedZone zone, uint gfxWorld, T6World world, T6WorldStats stats,
        T6PrimaryLightAssignment? lights = null)
    {
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint count = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint drawInsts = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        if (count != 0 && drawInsts == 0)
            throw new InvalidDataException("GfxWorld.dpvs.smodelDrawInsts is null");
        stats.StaticModelInstances = (int)count;
        SceneShadowFlags shadowFlags = SceneShadowFlags.Read(zone, dpvs, count);
        // Each instanced placement's retail model lighting (R_SetAllStaticModelLighting 008cd6c0: the baked colorsIndex,
        // visibility and reflectionProbeIndex of its draw inst), WJ01 version 13 `lighting` (G-B14j).
        var lighting = new T6LightGrid(zone.Database.Memory, gfxWorld);
        var lightingCubes = new HashSet<string>(StringComparer.Ordinal);

        // The emitted surfaces each baked model occupies, for the static visibility export (Count 0: not baked).
        var baked = new (int First, int Count)[count];
        if (world.SurfaceOrigins is { } origins)
            world.SurfaceOrigins = origins with { StaticModelBaked = baked };

        // One mesh per XModel header (an asset's header is its identity in the database); null: LOD 0 draws nothing.
        // Pre-pass: collect unique XModel headers in encounter order so parallel extraction preserves deterministic stats.
        var uniqueModels = new List<(uint Model, string Name, bool IsDefault)>();
        var modelIndex = new Dictionary<uint, int>();
        var placements = new (uint Inst, uint Model, Placement Transform, PlacementForm Form)[count];
        for (uint i = 0; i < count; ++i)
        {
            uint inst = drawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint model = zone.U32(inst + L.GfxStaticModelDrawInst.model);
            if (model == 0)
                throw new InvalidDataException($"static model {i} has no XModel");
            uint placement = inst + L.GfxStaticModelDrawInst.placement;
            var transform = new Placement(Vec3(zone, placement + L.GfxPackedPlacement.origin),
                Vec3(zone, placement + L.GfxPackedPlacement.axis), Vec3(zone, placement + L.GfxPackedPlacement.axis + 12),
                Vec3(zone, placement + L.GfxPackedPlacement.axis + 24), zone.F32(placement + L.GfxPackedPlacement.scale));
            if (!modelIndex.ContainsKey(model))
            {
                string modelName = zone.String(zone.U32(model + L.XModel.name));
                bool isDefault = zone.Database.IsDefault(XAssetType.XModel, modelName);
                if (isDefault)
                    stats.DefaultModels.Add(modelName);
                modelIndex.Add(model, uniqueModels.Count);
                uniqueModels.Add((model, modelName, isDefault));
            }
            placements[i] = (inst, model, transform, Instanceable(transform.Axis0, transform.Axis1, transform.Axis2, transform.Scale));
        }

        // Extract unique XModels in parallel (read-only zone memory), then merge stats in encounter order.
        var extractedMeshes = new T6StaticMesh?[uniqueModels.Count];
        var meshStats = new T6WorldStats[uniqueModels.Count];
        if (uniqueModels.Count >= 8)
        {
            Parallel.For(0, uniqueModels.Count, idx =>
            {
                var localStats = new T6WorldStats();
                extractedMeshes[idx] = StaticMesh(zone, uniqueModels[idx].Model, uniqueModels[idx].Name, localStats);
                meshStats[idx] = localStats;
            });
            for (int idx = 0; idx < uniqueModels.Count; ++idx)
            {
                var local = meshStats[idx];
                stats.StaticSurfacesSkippedCameraRegion += local.StaticSurfacesSkippedCameraRegion;
                stats.StaticSurfacesSkippedQuantized += local.StaticSurfacesSkippedQuantized;
                stats.StaticSurfacesSkippedNoVerts += local.StaticSurfacesSkippedNoVerts;
                stats.StaticMeshVertices += local.StaticMeshVertices;
                stats.StaticMeshSections += local.StaticMeshSections;
                stats.ZeroLengthNormals += local.ZeroLengthNormals;
                stats.NaNTexCoords += local.NaNTexCoords;
            }
        }
        else
        {
            for (int idx = 0; idx < uniqueModels.Count; ++idx)
                extractedMeshes[idx] = StaticMesh(zone, uniqueModels[idx].Model, uniqueModels[idx].Name, stats);
        }

        // Pre-compute static model lighting in parallel for all instanced placements (thread-local T6LightGrid).
        var instancedLighting = new T6InstanceLighting[count];
        if (count >= 32)
        {
            Parallel.For(0, (int)count,
                () => new T6LightGrid(zone.Database.Memory, gfxWorld),
                (i, _, localLighting) =>
                {
                    ref var p = ref placements[i];
                    if (p.Form == PlacementForm.Instance && extractedMeshes[modelIndex[p.Model]] is not null)
                        instancedLighting[i] = localLighting.StaticModelLighting(p.Inst);
                    return localLighting;
                },
                _ => { });
        }
        else
        {
            for (int i = 0; i < count; ++i)
            {
                ref var p = ref placements[i];
                if (p.Form == PlacementForm.Instance && extractedMeshes[modelIndex[p.Model]] is not null)
                    instancedLighting[i] = lighting.StaticModelLighting(p.Inst);
            }
        }

        var defaultPlacements = new List<DefaultStaticModelPlacement>();
        string voidIdentity = VoidMeshIdentity;
        for (uint i = 0; i < count; ++i)
        {
            ref var p = ref placements[i];
            uint inst = p.Inst;
            Placement transform = p.Transform;
            int idx = modelIndex[p.Model];
            T6StaticMesh? mesh = extractedMeshes[idx];
            if (mesh is null)
            {
                ++stats.StaticModelsWithoutGeometry;
                continue;
            }

            // GfxStaticModelDrawInst.primaryLightIndex (+96): the placement's one primary light
            // (R_SkinStaticModelsCameraForLod 008b8920 puts it in the draw-surf key of every section it draws).
            uint retailLight = zone.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            switch (p.Form)
            {
                case PlacementForm.Instance:
                    world.StaticMeshes.TryAdd(mesh.Name, mesh);
                    float cullDist = zone.F32(inst + L.GfxStaticModelDrawInst.cullDist);
                    float published = RetailCullDistance(cullDist, mesh.LodCullOutDistance, transform.Scale);
                    if (published == 0f)
                        ++stats.StaticModelsCullNotPositive;
                    else if (published < cullDist)
                    {
                        ++stats.StaticModelsCullFromModelLods;
                        stats.StaticModelsCullTightened.Add((transform.Origin, cullDist, published));
                        if (uniqueModels[idx].IsDefault)
                            ++stats.StaticModelsCullFromDefaultModelLods;
                    }
                    else
                        ++stats.StaticModelsCullFromDrawInst;
                    T6InstanceLighting instanceLighting = instancedLighting[i];
                    ++stats.StaticModelsLit;
                    if (instanceLighting.PrimaryLightVisibility == 0f) ++stats.StaticModelsLitVisibilityZero;
                    else if (instanceLighting.PrimaryLightVisibility == 1f) ++stats.StaticModelsLitVisibilityOne;
                    if (instanceLighting.ReflectionCubeImage is { } cube) lightingCubes.Add(cube);
                    else ++stats.StaticModelsLitWithoutCube;
                    int instanceIndex = world.StaticMeshInstances.Count;
                    world.StaticMeshInstances.Add(new T6StaticMeshInstance(mesh.Name, transform.Origin, transform.Axis0,
                        transform.Axis1, transform.Axis2, transform.Scale, SourceIndex: (int)i,
                        CullDistance: published, CastShadow: shadowFlags.CastShadow((int)i),
                        PlacedStatic: true,
                        PrimaryLight: lights?.Resolve(retailLight, stats.StaticInstancePrimaryLights) ?? 0u,
                        Lighting: instanceLighting));
                    if (uniqueModels[idx].IsDefault)
                    {
                        defaultPlacements.Add(new DefaultStaticModelPlacement(
                            instanceIndex,
                            (int)i,
                            uniqueModels[idx].Name,
                            T6ContentPlugin.StaticMeshIdentity(uniqueModels[idx].Name),
                            voidIdentity,
                            cullDist,
                            transform.Scale,
                            published));
                    }
                    ++stats.StaticModelsInstanced;
                    continue;
                case PlacementForm.Mirrored:
                    ++stats.StaticModelsBakedMirrored;
                    break;
                case PlacementForm.NonRigid:
                    ++stats.StaticModelsBakedNonRigid;
                    break;
                case PlacementForm.ScaleOutOfRange:
                    ++stats.StaticModelsBakedScale;
                    break;
            }
            // The baked placement keeps its retail draw distance on every section it emits (WJ01 surfaces[].cullDistance).
            float bakedPublished = RetailCullDistance(zone.F32(inst + L.GfxStaticModelDrawInst.cullDist), mesh.LodCullOutDistance, transform.Scale);
            if (bakedPublished > 0f)
                ++stats.StaticModelsBakedCulled;
            else
                ++stats.StaticModelsBakedCullNotPositive;
            int firstBaked = world.Surfaces.Count;
            // ... and its primary light on every section (the placement keeps one light).
            Bake(mesh, transform, world, bakedPublished,
                lights?.Resolve(retailLight, stats.StaticBakedPrimaryLights) ?? 0u);
            baked[i] = (firstBaked, world.Surfaces.Count - firstBaked);
            stats.StaticVerticesBaked += mesh.Vertices.Count;
            ++stats.StaticModelsBaked;
        }
        IReadOnlyList<DefaultStaticModelPlacement> recordedDefaults = defaultPlacements.Count == 0
            ? []
            : defaultPlacements.AsReadOnly();
        s_defaultPlacementsByWorld.AddOrUpdate(world, recordedDefaults);
        s_defaultPlacementsByDatabase.AddOrUpdate(zone.Database, recordedDefaults);
        stats.StaticMeshes = extractedMeshes.Count(m => m is not null);
        stats.StaticMeshesPublished = world.StaticMeshes.Count;
        stats.StaticModelLightingCubes = lightingCubes.Count;
        stats.StaticModelLightingGrid = zone.U32(gfxWorld + L.GfxWorld.lightGrid + L.GfxLightGrid.coeffCount) != 0 ? "coefficient" :
            zone.U32(gfxWorld + L.GfxWorld.lightGrid + L.GfxLightGrid.colorCount) != 0 ? "colour" : "black (no coefficients or colours)";
    }

    /// <summary>
    /// Collects the instanced static-model placements in <paramref name="mapZone"/> whose XModel is currently a retail
    /// default ("void") entry (<c>DB_CreateDefaultEntry</c> 00529060), preserving the exact <see cref="T6World.StaticMeshInstances"/>
    /// numbering of <see cref="AddStaticModels"/>. Useful when a level was served from the derived-data cache without
    /// running <see cref="AddStaticModels"/> in the current process.
    /// </summary>
    internal static IReadOnlyList<DefaultStaticModelPlacement> CollectDefaultStaticModelPlacements(
        XAssetDatabase database, LoadedZone mapZone)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(mapZone);
        if (s_defaultPlacementsByDatabase.TryGetValue(database, out var cached))
            return cached;

        uint gfxWorld = 0;
        foreach (var entry in mapZone.OfType(XAssetType.GfxWorld))
        {
            string name = mapZone.String(mapZone.U32(entry.Header));
            gfxWorld = database.Find(XAssetType.GfxWorld, name)?.Header ?? entry.Header;
            break;
        }
        if (gfxWorld == 0)
            return [];

        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint count = mapZone.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint drawInsts = mapZone.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        if (count == 0 || drawInsts == 0)
            return [];

        var modelInfo = new Dictionary<uint, (string Name, bool IsDefault, bool HasGeometry, float LodCullOut)>();
        var defaults = new List<DefaultStaticModelPlacement>();
        string voidIdentity = VoidMeshIdentity;
        int instanceIndex = 0;
        for (uint i = 0; i < count; ++i)
        {
            uint inst = drawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint model = mapZone.U32(inst + L.GfxStaticModelDrawInst.model);
            if (model == 0)
                continue;
            if (!modelInfo.TryGetValue(model, out var info))
            {
                string modelName = mapZone.String(mapZone.U32(model + L.XModel.name));
                bool isDefault = database.IsDefault(XAssetType.XModel, modelName);
                bool hasGeometry = HasDrawableLod0(mapZone, model);
                float lodCullOut = hasGeometry ? ReadLodCullOutDistance(mapZone, model) : 0f;
                info = (modelName, isDefault, hasGeometry, lodCullOut);
                modelInfo.Add(model, info);
            }
            if (!info.HasGeometry)
                continue;

            uint placement = inst + L.GfxStaticModelDrawInst.placement;
            Vector3 axis0 = Vec3(mapZone, placement + L.GfxPackedPlacement.axis);
            Vector3 axis1 = Vec3(mapZone, placement + L.GfxPackedPlacement.axis + 12);
            Vector3 axis2 = Vec3(mapZone, placement + L.GfxPackedPlacement.axis + 24);
            float scale = mapZone.F32(placement + L.GfxPackedPlacement.scale);
            if (Instanceable(axis0, axis1, axis2, scale) != PlacementForm.Instance)
                continue;

            if (info.IsDefault)
            {
                float cullDist = mapZone.F32(inst + L.GfxStaticModelDrawInst.cullDist);
                float published = RetailCullDistance(cullDist, info.LodCullOut, scale);
                defaults.Add(new DefaultStaticModelPlacement(
                    instanceIndex,
                    (int)i,
                    info.Name,
                    T6ContentPlugin.StaticMeshIdentity(info.Name),
                    voidIdentity,
                    cullDist,
                    scale,
                    published));
            }
            ++instanceIndex;
        }
        IReadOnlyList<DefaultStaticModelPlacement> result = defaults.Count == 0 ? [] : defaults.AsReadOnly();
        s_defaultPlacementsByDatabase.AddOrUpdate(database, result);
        return result;
    }

    /// <summary>
    /// Resolves and extracts the replacement static mesh for a previously-void XModel name once its GUMP zone has
    /// loaded into <paramref name="database"/> (<c>DB_LoadGump</c> 006c2da0). Returns null while the asset still
    /// resolves to the default ("void") placeholder, has no loaded defining zone, or its LOD 0 draws nothing.
    /// </summary>
    internal static ResolvedDefaultModel? TryResolveDefaultModel(XAssetDatabase database, string modelName)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (string.IsNullOrEmpty(modelName))
            return null;
        if (database.Find(XAssetType.XModel, modelName) is not { } entry || entry.IsDefault)
            return null;
        if (entry.DefiningZone is not { } definingZoneName || database.Zone(definingZoneName) is not { IsLoaded: true } definingZone)
            return null;
        string liveName = definingZone.String(definingZone.U32(entry.Header + L.XModel.name));
        T6StaticMesh? mesh = StaticMesh(definingZone, entry.Header, liveName, new T6WorldStats());
        if (mesh is null)
            return null;
        return new ResolvedDefaultModel(liveName, T6ContentPlugin.StaticMeshIdentity(liveName), definingZoneName, mesh);
    }

    static bool HasDrawableLod0(LoadedZone zone, uint model)
    {
        uint lod = model + L.XModel.lodInfo;
        int numSurfs = zone.U16(lod + L.XModelLodInfo.numsurfs);
        int surfIndex = zone.U16(lod + L.XModelLodInfo.surfIndex);
        uint surfs = zone.U32(model + L.XModel.surfs);
        uint materialHandles = zone.U32(model + L.XModel.materialHandles);
        if (numSurfs == 0 || surfs == 0 || materialHandles == 0)
            return false;
        for (int k = 0; k < numSurfs; ++k)
        {
            uint materialPtr = zone.U32(materialHandles + (uint)(surfIndex + k) * 4);
            if (materialPtr == 0 || zone.U8(materialPtr + L.Material.cameraRegion) == CameraRegionSkippedByStaticModels)
                continue;
            uint surf = surfs + (uint)(surfIndex + k) * L.XSurface.Size;
            if ((zone.U16(surf + L.XSurface.flags) & XSurfaceQuantized) != 0)
                continue;
            if (zone.U32(surf + L.XSurface.verts0) == 0 || zone.U32(surf + L.XSurface.triIndices) == 0)
                continue;
            if (zone.U16(surf + L.XSurface.triCount) != 0)
                return true;
        }
        return false;
    }

    static float ReadLodCullOutDistance(LoadedZone zone, uint model)
    {
        int numLods = Math.Clamp((int)zone.I16(model + L.XModel.numLods), 0, MaximumStaticLods);
        var authored = new float[numLods];
        for (int level = 0; level < numLods; ++level)
            authored[level] = zone.F32(model + L.XModel.lodInfo + (uint)level * L.XModelLodInfo.Size + L.XModelLodInfo.dist);
        return LodCullOutDistance(authored);
    }

    /// <summary>
    /// The LOD 0 geometry of one XModel in model space, or null when LOD 0 draws nothing: for i &lt; lodInfo[0].numsurfs,
    /// <c>surfs[surfIndex + i]</c> with <c>materialHandles[surfIndex + i]</c>, skipping materials whose cameraRegion is
    /// 10 (R_SkinStaticModelsCameraForLod) and surfaces without a GfxPackedVertex array (QUANTIZED or absent verts0).
    /// Each drawn XSurface is one section; its triIndices are local to its verts0.
    /// </summary>
    internal static T6StaticMesh? StaticMesh(LoadedZone zone, uint model, string modelName, T6WorldStats stats)
    {
        var mesh = new T6StaticMesh { Name = modelName };
        FillLod(zone, model, modelName, 0, stats, mesh.Vertices, mesh.Indices, mesh.Sections);
        if (mesh.Sections.Count == 0)
            return null;
        AddLowerLods(zone, model, modelName, mesh);
        int numLods = Math.Clamp((int)zone.I16(model + L.XModel.numLods), 0, MaximumStaticLods);
        var authored = new float[numLods];
        for (int level = 0; level < numLods; ++level)
            authored[level] = zone.F32(model + L.XModel.lodInfo + (uint)level * L.XModelLodInfo.Size + L.XModelLodInfo.dist);
        mesh.LodCullOutDistance = LodCullOutDistance(authored);
        return mesh;
    }

    /// <summary>
    /// The view distance beyond which XModelGetLodForDist 00723750 finds no LOD of a model with these lodInfo[i].dist:
    /// it returns the first LOD whose dist exceeds the (scaled) distance, so one exists exactly while the distance is
    /// below the largest of them. 0 when none is positive and finite (the model is then never drawn).
    /// </summary>
    internal static float LodCullOutDistance(IReadOnlyList<float> authored)
    {
        float result = 0f;
        foreach (float dist in authored)
            if (float.IsFinite(dist) && dist > result)
                result = dist;
        return result;
    }

    /// <summary>
    /// The retail draw distance of one placed static model, in world units from the placement origin, as the neutral
    /// instance's cullDistance. R_AddStaticModelSurfacesCamera 008b9140 draws a placement while the adjusted distance
    /// A (distance * ramp scale + bias, rg.correctedLodParms ramp 0) is below <c>cullDist</c> AND
    /// XModelGetLodForDist(model, A / s, distance / s) finds a LOD, s = max(placement scale, 1), i.e. while the
    /// distance / s is below <paramref name="lodCullOut"/> (<see cref="LodCullOutDistance"/>). The cullDist the linker
    /// bakes is lodOutDist * s of the model it linked (R_FixupSmodelCullOutDists 008b9df0 recomputes it the same way),
    /// but the drawn model can differ: a non-resident GUMP model is the default "void" (DB_CreateDefaultEntry 00529060)
    /// whose single LOD ends at 7560.7. At the default ramp (scale 1, bias 0; r_lodScaleRigid 1, r_lodBiasRigid 0) A is
    /// the distance, so the placement draws below min(cullDist, lodCullOut * s); the ramp's view-dependent scale is not
    /// carried (the engine's r_cull_distance_scale is the one global factor). 0 (never culled) when either limit is not
    /// positive: retail never draws such a placement, which a neutral cull distance cannot say.
    /// </summary>
    internal static float RetailCullDistance(float cullDist, float lodCullOut, float scale)
    {
        if (!float.IsFinite(cullDist) || cullDist <= 0f || !float.IsFinite(lodCullOut) || lodCullOut <= 0f)
            return 0f;
        float s = float.IsFinite(scale) && scale > 1f ? scale : 1f;
        return Math.Min(cullDist, lodCullOut * s);
    }

    /// <summary>The XModel LOD count limit (XModel.lodInfo has four entries; the neutral static mesh takes 16).</summary>
    const int MaximumStaticLods = 4;

    /// <summary>
    /// The authored lodInfo distance of one LOD, or null when it is not a usable distance (zero, negative, not finite).
    /// T6 draws LOD i while the adjusted view distance is below <c>lodInfo[i].dist</c> (XModelGetLodForDist), so it is
    /// the largest distance at which that LOD is drawn.
    /// </summary>
    internal static float? LodDistanceOf(float dist) => float.IsFinite(dist) && dist > 0f ? dist : null;

    /// <summary>
    /// The per-LOD distances of a model as the neutral schema takes them: every distance while they are usable and
    /// strictly increasing; the last LOD keeps its distance only when it also exceeds its predecessor, else it is null.
    /// Any violation before the last LOD drops every distance (the engine then derives them). A single-LOD model has none.
    /// </summary>
    internal static float?[] NeutralLodDistances(IReadOnlyList<float> authored)
    {
        var result = new float?[authored.Count];
        if (authored.Count < 2)
            return result;
        float previous = 0f;
        for (int i = 0; i < authored.Count; ++i)
        {
            float? distance = LodDistanceOf(authored[i]);
            if (distance is not { } value || value <= previous)
                return i == authored.Count - 1 ? result : new float?[authored.Count];
            result[i] = value;
            previous = value;
        }
        return result;
    }

    // Lower LODs: lodInfo[1 .. numLods). Fail open: a LOD that cannot be decoded ends the chain (it and the LODs beyond
    // it are dropped, never the model).
    static void AddLowerLods(LoadedZone zone, uint model, string modelName, T6StaticMesh mesh)
    {
        int numLods = Math.Min((int)zone.I16(model + L.XModel.numLods), MaximumStaticLods);
        if (numLods < 2)
            return;
        int totalSurfs = zone.U8(model + L.XModel.numsurfs);
        var authored = new List<float> { zone.F32(model + L.XModel.lodInfo + L.XModelLodInfo.dist) };
        var lods = new List<T6StaticMeshLod>();
        for (int level = 1; level < numLods; ++level)
        {
            uint lod = model + L.XModel.lodInfo + (uint)level * L.XModelLodInfo.Size;
            int numSurfs = zone.U16(lod + L.XModelLodInfo.numsurfs);
            int surfIndex = zone.U16(lod + L.XModelLodInfo.surfIndex);
            if (numSurfs == 0 || surfIndex + numSurfs > totalSurfs)
                break;
            var lodMesh = new T6StaticMeshLod();
            try
            {
                FillLod(zone, model, modelName, level, new T6WorldStats(), lodMesh.Vertices, lodMesh.Indices, lodMesh.Sections);
            }
            catch (InvalidDataException)
            {
                break;
            }
            if (lodMesh.Sections.Count == 0)
                break;
            lods.Add(lodMesh);
            authored.Add(zone.F32(lod + L.XModelLodInfo.dist));
        }
        if (lods.Count == 0)
            return;
        float?[] distances = NeutralLodDistances(authored);
        mesh.Distance = distances[0];
        for (int i = 0; i < lods.Count; ++i)
        {
            lods[i].Distance = distances[i + 1];
            mesh.Lods.Add(lods[i]);
        }
    }

    /// <summary>
    /// dpvs.smodelCastsShadow: one byte per static model (smodelVisDataCount bytes). It is used only when present,
    /// covering every model and populated (at least one non-zero byte); otherwise nothing is known and every model
    /// keeps casting (fail open).
    /// </summary>
    readonly struct SceneShadowFlags
    {
        readonly byte[]? flags;
        SceneShadowFlags(byte[]? flags) => this.flags = flags;

        internal static SceneShadowFlags Read(LoadedZone zone, uint dpvs, uint modelCount)
        {
            uint address = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelCastsShadow);
            uint available = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelVisDataCount);
            if (address == 0 || modelCount == 0 || available < modelCount)
                return new SceneShadowFlags(null);
            byte[] bytes = zone.Bytes(address, checked((int)modelCount)).ToArray();
            return new SceneShadowFlags(bytes.Any(b => b != 0) ? bytes : null);
        }

        internal bool? CastShadow(int model) => flags is not null && flags[model] == 0 ? false : null;
    }

    // One LOD's geometry (see StaticMesh for the rules).
    static void FillLod(LoadedZone zone, uint model, string modelName, int lodIndex, T6WorldStats stats,
        List<T6Vertex> vertices, List<uint> indices, List<T6MeshSection> sections)
    {
        uint lod = model + L.XModel.lodInfo + (uint)lodIndex * L.XModelLodInfo.Size;
        int numSurfs = zone.U16(lod + L.XModelLodInfo.numsurfs);
        int surfIndex = zone.U16(lod + L.XModelLodInfo.surfIndex);
        uint surfs = zone.U32(model + L.XModel.surfs);
        uint materialHandles = zone.U32(model + L.XModel.materialHandles);
        if (numSurfs != 0 && (surfs == 0 || materialHandles == 0))
            throw new InvalidDataException($"XModel {modelName}: lod {lodIndex} has surfaces but no surface/material arrays");

        for (int k = 0; k < numSurfs; ++k)
        {
            uint materialPtr = zone.U32(materialHandles + (uint)(surfIndex + k) * 4);
            if (materialPtr == 0)
                throw new InvalidDataException($"XModel {modelName}: surface {surfIndex + k} has no material");
            if (zone.U8(materialPtr + L.Material.cameraRegion) == CameraRegionSkippedByStaticModels)
            {
                ++stats.StaticSurfacesSkippedCameraRegion;
                continue;
            }
            uint surf = surfs + (uint)(surfIndex + k) * L.XSurface.Size;
            if ((zone.U16(surf + L.XSurface.flags) & XSurfaceQuantized) != 0)
            {
                ++stats.StaticSurfacesSkippedQuantized;
                continue;
            }
            uint verts = zone.U32(surf + L.XSurface.verts0);
            uint triIndices = zone.U32(surf + L.XSurface.triIndices);
            int vertCount = zone.U16(surf + L.XSurface.vertCount);
            int triCount = zone.U16(surf + L.XSurface.triCount);
            if (verts == 0 || triIndices == 0)
            {
                ++stats.StaticSurfacesSkippedNoVerts;
                continue;
            }
            if (triCount == 0)
                continue;
            string material = MaterialName(zone, materialPtr, $"XModel {modelName} surface {surfIndex + k}");

            uint vertexBase = (uint)vertices.Count;
            for (int v = 0; v < vertCount; ++v)
                vertices.Add(DecodeStaticVertex(zone, verts + (uint)v * L.GfxPackedVertex.Size, stats));
            uint firstIndex = (uint)indices.Count;
            for (int t = 0; t < triCount * 3; ++t)
            {
                ushort local = zone.U16(triIndices + (uint)t * 2);
                if (local >= vertCount)
                    throw new InvalidDataException($"XModel {modelName}: index {local} >= {vertCount} vertices");
                indices.Add(vertexBase + local);
            }
            sections.Add(new T6MeshSection(firstIndex, (uint)triCount * 3, material));
            stats.StaticMeshVertices += vertCount;
            ++stats.StaticMeshSections;
        }
    }

    /// <summary>How a static-model placement can be published.</summary>
    internal enum PlacementForm { Instance, Mirrored, NonRigid, ScaleOutOfRange }

    // The neutral static-mesh instance (docs/neutral_static_mesh_instancing.md; convert_world static_mesh_instance)
    // takes a rigid, right-handed placement with a uniform scale in [0.001, 1024]: every axis unit length and the axes
    // pairwise orthogonal within 1e-3, and dot(cross(forward, left), up) > 0. The tests repeat the converter's
    // single-precision arithmetic on the same floats, so a placement accepted here is one the converter accepts.
    const float AxisTolerance = 1.0e-3f;
    const float MinimumInstanceScale = 0.001f;
    const float MaximumInstanceScale = 1024f;

    internal static PlacementForm Instanceable(Vector3 forward, Vector3 left, Vector3 up, float scale)
    {
        if (!(scale >= MinimumInstanceScale && scale <= MaximumInstanceScale))
            return scale < 0 ? PlacementForm.Mirrored : PlacementForm.ScaleOutOfRange;
        if (!Unit(forward) || !Unit(left) || !Unit(up))
            return PlacementForm.NonRigid;
        if (!(MathF.Abs(Dot(forward, left)) <= AxisTolerance && MathF.Abs(Dot(forward, up)) <= AxisTolerance &&
              MathF.Abs(Dot(left, up)) <= AxisTolerance))
            return PlacementForm.NonRigid;
        var cross = new Vector3(forward.Y * left.Z - forward.Z * left.Y, forward.Z * left.X - forward.X * left.Z,
            forward.X * left.Y - forward.Y * left.X);
        return Dot(cross, up) > 0 ? PlacementForm.Instance : PlacementForm.Mirrored;
    }

    static bool Unit(Vector3 axis) => MathF.Abs(MathF.Sqrt(Dot(axis, axis)) - 1f) <= AxisTolerance;

    static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    // A placement the instance form cannot express is baked at its placement, the matrix retail draws it with.
    // The baked world vertex intentionally drops the static mesh's colour: the world document has no colour
    // stream yet (WJ01 v8 is a separate task), so only instanced SJ01 meshes carry the tint.
    static void Bake(T6StaticMesh mesh, Placement placement, T6World world, float cullDistance, uint primaryLight = 0)
    {
        uint vertexBase = (uint)world.Vertices.Count;
        foreach (T6Vertex v in mesh.Vertices)
        {
            Vector3 normal = placement.Direction(v.Normal);
            float length = normal.Length();
            world.Vertices.Add(new T6Vertex(placement.Point(v.Position), length > 0 ? normal / length : normal, v.TexCoord));
        }
        foreach (T6MeshSection section in mesh.Sections)
        {
            uint firstIndex = (uint)world.Indices.Count;
            for (uint i = 0; i < section.IndexCount; ++i)
                world.Indices.Add(vertexBase + mesh.Indices[(int)(section.FirstIndex + i)]);
            world.Surfaces.Add(new T6Surface(firstIndex, section.IndexCount, section.Material, cullDistance, primaryLight));
        }
    }

    readonly record struct Placement(Vector3 Origin, Vector3 Axis0, Vector3 Axis1, Vector3 Axis2, float Scale)
    {
        public Vector3 Point(Vector3 v) => Origin + Scale * (v.X * Axis0 + v.Y * Axis1 + v.Z * Axis2);
        public Vector3 Direction(Vector3 n) => n.X * Axis0 + n.Y * Axis1 + n.Z * Axis2;
    }

    /// <summary>
    /// One XModel <c>GfxPackedVertex</c> (spec §1, §3) with its retail vertex colour: xyz float[3],
    /// texCoord IEEE half2 (s low, t high), normal PackedUnitVec DecN4 (sext10(v) / 511 per axis),
    /// and colour R8G8B8A8_UNORM at <c>+16</c> (<c>GfxColor</c>: <c>union { uint packed; uchar array[4]; }</c>,
    /// ghidra_types.h; memory bytes R, G, B, A, so <c>packed == R | G&lt;&lt;8 | B&lt;&lt;16 | A&lt;&lt;24</c>
    /// on little-endian). The lit rock kernel (<c>T6TileBlendShader.Hlsl</c>) multiplies its albedo by
    /// <c>input.VertexColor.rgb</c>, so the tint stream is part of the authenticated port.
    /// World vertices intentionally stay white: the WJ01 v8 colour stream is a separate task.
    /// </summary>
    internal static T6Vertex DecodeStaticVertex(LoadedZone zone, uint vertex, T6WorldStats stats)
    {
        T6Vertex decoded = DecodeVertex(zone, vertex, L.GfxPackedVertex.xyz,
            L.GfxPackedVertex.normal, L.GfxPackedVertex.texCoord, stats);
        (byte r, byte g, byte b, byte a) = DecodeVertexColor(zone, vertex);
        return decoded with { R = r, G = g, B = b, A = a,
            Tangent = DecodeStaticTangent(zone.U32(vertex + (uint)L.GfxPackedVertex.tangent),
                zone.F32(vertex + (uint)L.GfxPackedVertex.binormalSign)),
            SourcePackedTangent = zone.U32(vertex + (uint)L.GfxPackedVertex.tangent),
            SourceBinormalSign = zone.F32(vertex + (uint)L.GfxPackedVertex.binormalSign) };
    }

    /// <summary>Original static mlv tileblend VS CABB5FF9... emits +Sign(binormalSign).
    /// Its paired PS 1ED784F3... uses cross(normal, tangent) * sign, as does Ferrite.
    /// Preserve packed-vector magnitude; the shader normalises its transformed basis.</summary>
    internal static Vector4 DecodeStaticTangent(uint packed, float binormalSign)
    {
        if (binormalSign is not (-1f or 1f))
            throw new InvalidDataException("static source binormal sign must be exactly -1 or +1");
        Vector3 tangent = DecodeUnitVec(packed);
        if (tangent == Vector3.Zero)
            throw new InvalidDataException("static source tangent is zero");
        return new Vector4(tangent, MathF.Sign(binormalSign));
    }

    /// <summary>
    /// The retail colour bytes of one <c>GfxPackedVertex</c>: the four memory bytes at <c>+16</c> are
    /// R, G, B, A (spec §1: COLOR @16 R8G8B8A8_UNORM; <c>GfxColor.array[4]</c>). Reads both the bytes
    /// and the little-endian u32 so callers can authenticate the packing (<c>packed</c> must equal
    /// <c>R | G&lt;&lt;8 | B&lt;&lt;16 | A&lt;&lt;24</c>).
    /// </summary>
    internal static (byte R, byte G, byte B, byte A) DecodeVertexColor(LoadedZone zone, uint vertex)
    {
        uint packed = zone.U32(vertex + (uint)L.GfxPackedVertex.color);
        ReadOnlySpan<byte> bytes = zone.Bytes(vertex + (uint)L.GfxPackedVertex.color, 4);
        byte r = bytes[0], g = bytes[1], b = bytes[2], a = bytes[3];
        if (packed != (uint)(r | (g << 8) | (b << 16) | (a << 24)))
            throw new InvalidDataException(
                $"static mesh vertex colour bytes [{r}, {g}, {b}, {a}] disagree with packed 0x{packed:x8} (R8G8B8A8 order)");
        return (r, g, b, a);
    }

    /// <summary>
    /// One GfxPackedWorldVertex / GfxPackedVertex (spec §1): xyz float[3], texCoord IEEE half2 (s low, t high),
    /// normal PackedUnitVec DecN4 (sext10(v) / 511 per axis).
    /// </summary>
    static T6Vertex DecodeVertex(LoadedZone zone, uint vertex, int xyzOffset, int normalOffset, int texCoordOffset,
        T6WorldStats stats)
    {
        Vector3 position = Vec3(zone, vertex + (uint)xyzOffset);
        Vector3 normal = DecodeUnitVec(zone.U32(vertex + (uint)normalOffset));
        uint packedUv = zone.U32(vertex + (uint)texCoordOffset);
        var uv = new Vector2(DecodeTexCoord((ushort)(packedUv & 0xFFFF), stats), DecodeTexCoord((ushort)(packedUv >> 16), stats));
        float length = normal.Length();
        if (length > 0)
            normal /= length;
        else
            ++stats.ZeroLengthNormals;
        return new T6Vertex(position, normal, uv);
    }

    /// <summary>
    /// One R16_FLOAT texture coordinate. Retail XModel data holds a few NaN halves (0x7FFF / 0xFFFF, e.g.
    /// mp_nightclub p6_club_solar_pillar_base); the sampler turns a NaN coordinate into texel address 0 (D3D11
    /// float-to-fixed conversion maps NaN to 0), so it is decoded as 0. An infinite coordinate is not handled.
    /// </summary>
    internal static float DecodeTexCoord(ushort bits, T6WorldStats stats)
    {
        float value = (float)BitConverter.UInt16BitsToHalf(bits);
        if (float.IsNaN(value))
        {
            ++stats.NaNTexCoords;
            return 0;
        }
        if (float.IsInfinity(value))
            throw new InvalidDataException($"infinite texture coordinate (half 0x{bits:X4})");
        return value;
    }

    internal static Vector3 DecodeUnitVec(uint packed) =>
        new Vector3(SignExtend10(packed & 0x3FF), SignExtend10((packed >> 10) & 0x3FF), SignExtend10((packed >> 20) & 0x3FF)) / 511f;

    internal static int SignExtend10(uint v) => (int)(v ^ 0x200) - 512;

    internal static Vector3 Vec3(LoadedZone zone, uint address) =>
        new(zone.F32(address), zone.F32(address + 4), zone.F32(address + 8));

    internal static string MaterialName(LoadedZone zone, uint material, string owner)
    {
        if (material == 0)
            throw new InvalidDataException($"{owner} has no material");
        string name = zone.String(zone.U32(material + L.Material.info + L.MaterialInfo.name));
        if (name.Length == 0)
            throw new InvalidDataException($"{owner}: material has no name");
        return name;
    }
}
