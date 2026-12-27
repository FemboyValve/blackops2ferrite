using Ferrite.Managed;
using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Builds the neutral world of a loaded map zone (GfxWorld surfaces, static models as meshes and instances, clipMap,
/// map entities).
/// </summary>
public static class T6WorldExtractor
{
    /// <summary>Extracts render geometry, collision and entities; throws InvalidDataException for an unusable zone.</summary>
    public static T6World Extract(LoadedZone zone, string mapName) => Extract(zone, mapName, out _);

    public static T6World Extract(LoadedZone zone, string mapName, T6ImageSource images) =>
        Extract(zone, mapName, images, out _);

    /// <summary>
    /// <see cref="Extract(LoadedZone, string)"/> that also reports what was taken from each retail source.
    /// </summary>
    public static T6World Extract(LoadedZone zone, string mapName, out T6WorldStats stats)
        => ExtractCore(zone, mapName, null, out stats);

    public static T6World Extract(LoadedZone zone, string mapName, T6ImageSource images, out T6WorldStats stats)
        => ExtractCore(zone, mapName, images, out stats);

    /// <summary>Static editor inspection, without projecting MP gameplay spawn points.</summary>
    public static T6World ExtractInspection(LoadedZone zone, string mapName, T6ImageSource images, out T6WorldStats stats)
        => ExtractCore(zone, mapName, images, out stats, inspection: true);

    /// <summary>A Zombies gameplay level (t6zm 0052c040's batch: base, patch and so_&lt;group&gt;_&lt;map&gt; overlay, plus any
    /// resident GUMP area): the registry's winning GfxWorld / clipMap definitions and the overlay's addon entities
    /// (G_EntityParseToken t6zm 004e0a50) composed after the base ones, with the ordinary player-start projection.</summary>
    public static T6World ExtractComposedLevel(LoadedZone zone, string mapName, T6ImageSource images, out T6WorldStats stats)
        => ExtractCore(zone, mapName, images, out stats, composed: true);

    /// <summary>Complete base world and authored catalogue, without decoding or baking world static models.
    /// Genuine sky remains an eager product. Defaults in base materials still prohibit publication.</summary>
    public static T6World ExtractDeferredWorld(LoadedZone zone, string mapName, T6ImageSource images,
        out T6WorldStats stats, bool inspection = false) =>
        ExtractCore(zone, mapName, images, out stats, inspection, deferred: true);

    static T6World ExtractCore(LoadedZone zone, string mapName, T6ImageSource? images, out T6WorldStats stats, bool inspection = false,
        bool deferred = false, bool composed = false)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var result = zone.Database.ReadSource(zone, () =>
        {
            var world = ExtractCoreLocked(zone, mapName, images, out var capturedStats, inspection, deferred, composed || inspection);
            return (world, capturedStats);
        });
        stats = result.capturedStats;
        return result.world;
    }

    static T6World ExtractCoreLocked(LoadedZone zone, string mapName, T6ImageSource? images, out T6WorldStats stats, bool inspection, bool deferred,
        bool composed)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentException.ThrowIfNullOrEmpty(mapName);
        if (!zone.Complete)
            throw new InvalidDataException($"zone {zone.Name} is incomplete: {zone.StoppedReason}");

        uint gfxWorld = SingleHeader(zone, XAssetType.GfxWorld, "GfxWorld");
        uint clipMap = ClipMapHeader(zone);
        if (composed || deferred)
        {
            // The registry pool header holds the winning patch/overlay definition of the base asset name.
            gfxWorld = LiveHeader(zone, XAssetType.GfxWorld, gfxWorld);
            clipMap = LiveHeader(zone, XAssetType.ClipMapPvs, clipMap);
        }
        var composition = composed ? T6WorldSourceComposition.ResolveInspection(zone, mapName) : null;

        stats = new T6WorldStats();
        var world = new T6World { MapName = mapName, DeferredStaticPlacements = deferred };
        // Keep the complete authored identities before any mesh decoder can skip a no-geometry row.
        world.PlacementCatalog = T6WorldPlacementCatalog.Create(zone, gfxWorld);
        T6WorldLightmaps? lightmaps = images is null ? null : T6WorldLightmaps.Extract(zone, gfxWorld, images);
        world.LightmapAtlas = lightmaps?.Atlas;
        if (lightmaps is not null)
        {
            stats.Lightmaps = lightmaps.Count;
            stats.LightmapAtlasWidth = lightmaps.Atlas.Width;
            stats.LightmapAtlasHeight = lightmaps.Atlas.Height;
        }
        // Primary lights (R_InitPrimaryLights t6zm 008a8b80): comWorld.primaryLights as WJ01 world lights. Read before the
        // geometry: every surface and static-model placement names its one primary light (GfxSurface /
        // GfxStaticModelDrawInst .primaryLightIndex), resolved against the lights that were published.
        uint comWorld = T6WorldLights.ComWorldHeader(zone, composed || deferred);
        world.Lights.AddRange(T6WorldLights.Read(zone, gfxWorld, comWorld, stats.PrimaryLightsOmitted));
        stats.PrimaryLightCount = (int)zone.U32(gfxWorld + L.GfxWorld.primaryLightCount);
        stats.SunPrimaryLightIndex = (int)zone.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        stats.PrimaryLightsPublished = world.Lights.Count;
        foreach (string line in stats.PrimaryLightsOmitted)
            Console.Error.WriteLine($"T6Content: '{mapName}' {line}");
        var lightAssignment = new T6PrimaryLightAssignment((uint)stats.PrimaryLightCount, (uint)stats.SunPrimaryLightIndex, world.Lights);
        T6WorldGeometry.AddWorldSurfaces(zone, gfxWorld, world, stats, lightmaps, lightAssignment);
        if (!deferred)
        {
            T6WorldGeometry.AddStaticModels(zone, gfxWorld, world, stats, lightAssignment);
            // Static visibility refers to the instances just emitted (fails open: no block, a warning, no exception).
            int[] sourceToInstance = T6WorldVisibilityExport.SourceToInstance(world.StaticMeshInstances, stats.StaticModelInstances);
            world.Visibility = T6WorldVisibilityExport.Read(zone, gfxWorld, sourceToInstance, world.SurfaceOrigins, out string? visibilityProblem);
            if (world.Visibility is null && visibilityProblem is not null)
                Console.Error.WriteLine($"T6Content: warning: '{mapName}' static visibility not exported: {visibilityProblem}");
        }
        else
        {
            stats.StaticModelInstances = world.PlacementCatalog.Placements.Count;
            foreach (var row in world.PlacementCatalog.Placements)
                if (row.InitialDependency.IsDefault) stats.DefaultModels.Add(row.Model);
        }
        T6WorldCollision.Add(zone, clipMap, world, stats);
        stats.PrimaryLightAssignmentOmitted.AddRange(lightAssignment.OmittedLines());
        foreach (string line in stats.PrimaryLightAssignmentOmitted)
            Console.Error.WriteLine($"T6Content: '{mapName}' {line}");
        T6WorldEntities.Add(zone, clipMap, mapName, world, stats, inspection, composition);
        // The world sun, read once (GfxWorld.sunParse.initWorldSun): the WJ01 v22 directionalLight and the sky's exposure.
        world.Sun = T6WorldSky.ReadSun(zone, gfxWorld);
        if (world.Sun.Unsupported is { } sunUnsupported)
            Console.Error.WriteLine($"T6Content: '{mapName}' {sunUnsupported}; no directionalLight is published");
        world.Sky = T6WorldSky.Extract(zone, gfxWorld, world.Sun, out string? skyUnsupported);
        stats.SkyUnsupported = skyUnsupported;
        if (world.Sky is { } sky && world.Vertices.Count != 0)
        {
            // The skybox model is published like any static model: its mesh plus one instance, which encloses the
            // world bounds (T6WorldSky.Placement); its material is the IsSky material that draws it at infinity.
            var min = new System.Numerics.Vector3(float.MaxValue);
            var max = new System.Numerics.Vector3(float.MinValue);
            foreach (var vertex in world.Vertices)
            {
                min = System.Numerics.Vector3.Min(min, vertex.Position);
                max = System.Numerics.Vector3.Max(max, vertex.Position);
            }
            world.StaticMeshes[sky.Model] = sky.Mesh;
            world.StaticMeshInstances.Add(T6WorldSky.Placement(sky, min, max));
        }
        foreach (string material in world.DrawnMaterials)
        {
            if (zone.Database.IsDefault(XAssetType.Material, material))
                stats.DefaultMaterials.Add(material);
        }
        return world;
    }

    static uint LiveHeader(LoadedZone zone, XAssetType type, uint header)
    {
        string name = zone.String(zone.U32(header));
        return zone.Database.Find(type, name)?.Header
            ?? (type == XAssetType.ClipMapPvs ? zone.Database.Find(XAssetType.ClipMap, name)?.Header : null)
            ?? throw new InvalidDataException($"No live {type} owner for '{name}'");
    }

    /// <summary>Retain every authored placement independently of geometry extraction/publication.</summary>
    public static T6WorldPlacementCatalog CreatePlacementCatalog(LoadedZone zone) =>
        zone.Database.ReadSource(zone, () => T6WorldPlacementCatalog.Create(zone,
            LiveHeader(zone, XAssetType.GfxWorld, SingleHeader(zone, XAssetType.GfxWorld, "GfxWorld"))));

    /// <summary>Source census of every static placement, including unresolved models; no geometry is omitted.</summary>
    public static IReadOnlyList<T6StaticModelResidency> InspectStaticModelResidency(LoadedZone zone)
    {
        if (!zone.IsLoaded || !zone.Complete)
            throw new InvalidOperationException("Residency inspection requires a live, complete level owner");
        uint gfx = LiveHeader(zone, XAssetType.GfxWorld, SingleHeader(zone, XAssetType.GfxWorld, "GfxWorld"));
        uint dpvs = gfx + L.GfxWorld.dpvs;
        int count = zone.I32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint instances = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        if (count < 0 || (count != 0 && instances == 0))
            throw new InvalidDataException("Invalid static placement census");
        var rows = new T6StaticModelResidency[count];
        for (int i = 0; i < count; ++i)
        {
            uint instance = checked(instances + (uint)i * L.GfxStaticModelDrawInst.Size);
            uint model = zone.U32(instance + L.GfxStaticModelDrawInst.model);
            if (model == 0) throw new InvalidDataException($"static model {i} has no XModel");
            string name = zone.String(zone.U32(model + L.XModel.name));
            var owner = zone.Database.Find(XAssetType.XModel, name)
                ?? throw new InvalidDataException($"static model {i} has no registry owner");
            uint origin = instance + L.GfxStaticModelDrawInst.placement + L.GfxPackedPlacement.origin;
            rows[i] = new(i, name, owner.DefiningZone, owner.IsDefault,
                zone.F32(origin), zone.F32(origin + 4), zone.F32(origin + 8),
                T6DpvsStaticVisibility.CellForPoint(zone.Database.Memory, gfx, T6DpvsStaticVisibility.Vec3(zone.Database.Memory, origin)));
        }
        return rows;
    }

    /// <summary>Actual authored static-cell membership, through the original unclipped AABB
    /// visibility branch. A cell census is not a camera/portal-walk view or publication policy.</summary>
    public static IReadOnlyList<T6DpvsCellResidency> InspectDpvsCellResidency(LoadedZone zone)
    {
        if (!zone.IsLoaded || !zone.Complete)
            throw new InvalidOperationException("DPVS inspection requires a live, complete level owner");
        uint gfx = LiveHeader(zone, XAssetType.GfxWorld, SingleHeader(zone, XAssetType.GfxWorld, "GfxWorld"));
        uint dpvs = gfx + L.GfxWorld.dpvs;
        int count = zone.I32(gfx + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
        uint cells = zone.U32(gfx + L.GfxWorld.cells);
        if (count < 0 || (count != 0 && cells == 0)) throw new InvalidDataException("Invalid static DPVS cell census");
        var placements = InspectStaticModelResidency(zone);
        int surfaceCount = checked((int)zone.U32(gfx + L.GfxWorld.surfaceCount));
        var rows = new T6DpvsCellResidency[count];
        for (int i = 0; i < count; ++i)
        {
            uint cell = checked(cells + (uint)i * L.GfxCell.Size);
            uint tree = zone.U32(cell + L.GfxCell.aabbTree);
            byte[] models = new byte[placements.Count], surfaces = new byte[surfaceCount];
            // R_AddCellStaticSurfacesInFrustum tests aabbTree, then consumes its first
            // root. aabbTreeCount includes descendants, not a list of independent roots.
            if (tree != 0) T6DpvsStaticVisibility.MarkTree(zone.Database.Memory, dpvs, tree, [], models, surfaces);
            int[] modelIndexes = Enumerable.Range(0, models.Length).Where(j => models[j] != 0).ToArray();
            var unresolved = modelIndexes.Select(j => placements[j]).Where(p => p.IsDefault).ToArray();
            rows[i] = new(i,
                [zone.F32(cell), zone.F32(cell + 4), zone.F32(cell + 8)],
                [zone.F32(cell + 12), zone.F32(cell + 16), zone.F32(cell + 20)],
                tree != 0, modelIndexes, Enumerable.Range(0, surfaces.Length).Where(j => surfaces[j] != 0).ToArray(),
                unresolved.Select(p => p.Index).ToArray(), unresolved.Select(p => p.Model).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        }
        return rows;
    }

    /// <summary>Inspect the actual cell containing the supplied source camera, or every cell
    /// for an outside-BSP camera, with original
    /// viewer/projection/frustum owners. Near clip and clip-space planes must already belong
    /// to the caller. Supplying portal inputs selects normal queued/clipped traversal;
    /// omitting them selects the explicit single-cell diagnostic. This cannot
    /// authorize removing unresolved placements or publishing a rendered world.</summary>
    public static T6DpvsCameraCellResidency InspectSourceCameraCellResidency(LoadedZone zone,
        System.Numerics.Vector3 origin, ReadOnlySpan<System.Numerics.Vector3> axes,
        float tanHalfFovX, float tanHalfFovY, float resolvedNearClip,
        ReadOnlySpan<System.Numerics.Vector4> sidePlanes, ReadOnlySpan<System.Numerics.Vector4> cameraOccluders,
        T6DpvsPortalInputs? portalInputs = null)
    {
        ArgumentNullException.ThrowIfNull(zone);
        Vector3[] ownedAxes = axes.ToArray();
        Vector4[] ownedSides = sidePlanes.ToArray(), ownedOccluders = cameraOccluders.ToArray();
        return zone.Database.ReadSource(zone, () => InspectSourceCameraCellResidencyLocked(zone,
            origin, ownedAxes, tanHalfFovX, tanHalfFovY, resolvedNearClip, ownedSides, ownedOccluders, portalInputs));
    }

    static T6DpvsCameraCellResidency InspectSourceCameraCellResidencyLocked(LoadedZone zone,
        Vector3 origin, ReadOnlySpan<Vector3> axes, float tanHalfFovX, float tanHalfFovY,
        float resolvedNearClip, ReadOnlySpan<Vector4> sidePlanes, ReadOnlySpan<Vector4> cameraOccluders,
        T6DpvsPortalInputs? portalInputs)
    {
        if (!zone.IsLoaded || !zone.Complete)
            throw new InvalidOperationException("Source-camera inspection requires a live, complete level owner");
        if (sidePlanes.Length > 16) throw new ArgumentOutOfRangeException(nameof(sidePlanes));
        if (cameraOccluders.Length % 5 != 0) throw new ArgumentException("Each original camera occluder has five planes", nameof(cameraOccluders));
        float[] matrix = T6DpvsCamera.ViewProjection(origin, axes, tanHalfFovX, tanHalfFovY, resolvedNearClip);
        uint gfx = LiveHeader(zone, XAssetType.GfxWorld, SingleHeader(zone, XAssetType.GfxWorld, "GfxWorld"));
        var memory = zone.Database.Memory;
        int index = T6DpvsStaticVisibility.CellForPoint(memory, gfx, origin);
        int count = zone.I32(gfx + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
        if (count < 0 || index < -1 || index >= count) throw new InvalidDataException("Invalid source-camera DPVS cell");
        uint cells = zone.U32(gfx + L.GfxWorld.cells);
        if (count != 0 && cells == 0) throw new InvalidDataException("Source-camera world has no cells");
        var placements = InspectStaticModelResidency(zone);
        byte[] models = new byte[placements.Count], surfaces = new byte[checked((int)zone.U32(gfx + L.GfxWorld.surfaceCount))];
        // Original R_AddWorldSurfacesPortalWalk ZM007227b0/00722859: an outside
        // camera submits EVERY cell using the same frustum. Returning an empty sample
        // here loses genuine visible geometry and hides unresolved source placements.
        // Inside cameras retain the explicitly bounded one-cell sample; their normal
        // portal-walk branch is not claimed by this inspection consumer.
        int[] submitted = T6DpvsStaticVisibility.SourceCameraSubmittedCells(index, count);
        Vector4[] planes = T6DpvsFrustum.Planes(matrix, sidePlanes);
        Vector4[] occluders = cameraOccluders.ToArray();
        void Submit(int cellIndex, Vector4[] cellPlanes) => T6DpvsStaticVisibility.MarkCell(memory, gfx + L.GfxWorld.dpvs,
            checked(cells + (uint)cellIndex * L.GfxCell.Size), cellPlanes, models, surfaces, occluders);
        if (portalInputs is not null && index >= 0)
            submitted = T6DpvsPortalVisibility.Walk(memory, cells, count, index, origin, matrix, planes, portalInputs, occluders, Submit);
        else
            foreach (int cellIndex in submitted) Submit(cellIndex, planes);
        int[] selected = Enumerable.Range(0, models.Length).Where(i => models[i] != 0).ToArray();
        var unresolved = selected.Select(i => placements[i]).Where(p => p.IsDefault).ToArray();
        return new(index, matrix, selected, Enumerable.Range(0, surfaces.Length).Where(i => surfaces[i] != 0).ToArray(),
            unresolved.Select(p => p.Index).ToArray(), unresolved.Select(p => p.Model).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())
            { SubmittedCellIndices = submitted, PortalTraversalUsed = portalInputs is not null && index >= 0 };
    }

    /// <summary>
    /// The static mesh (LOD 0 in model space) of the database's live XModel of that name, as
    /// <see cref="Extract(LoadedZone, string)"/> publishes it; null when no loaded zone registered the name or its LOD 0
    /// draws nothing.
    /// </summary>
    public static T6StaticMesh? ExtractStaticMesh(LoadedZone zone, string modelName)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentException.ThrowIfNullOrEmpty(modelName);
        if (zone.Database.Find(XAssetType.XModel, modelName) is not { } entry)
            return null;
        string name = zone.String(zone.U32(entry.Header + L.XModel.name));
        return T6WorldGeometry.StaticMesh(zone, entry.Header, name, new T6WorldStats());
    }

    /// <summary>The level's single GfxWorld header (diagnostics and tests).</summary>
    internal static uint GfxWorldHeader(LoadedZone zone) => SingleHeader(zone, XAssetType.GfxWorld, "GfxWorld");

    static uint SingleHeader(LoadedZone zone, XAssetType type, string what)
    {
        var headers = zone.OfType(type).ToArray();
        if (headers.Length != 1)
            throw new InvalidDataException($"zone {zone.Name} has {headers.Length} {what} assets (a map zone has exactly one)");
        return headers[0].Header;
    }

    /// <summary>The level's collision for a process without an engine world (the server game): the provider query geometry
    /// (the CM trace inputs) and the "t6.clipmap" blob (the GJK player traces), built by the same code as the WJ01 document.</summary>
    internal sealed record CollisionData(CollisionQueryGeometry Geometry, byte[] ClipMapBlob, int Triangles, int Brushes);

    internal static CollisionData ExtractCollision(LoadedZone zone, string mapName)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (!zone.Complete)
            throw new InvalidDataException($"zone {zone.Name} is incomplete: {zone.StoppedReason}");
        var stats = new T6WorldStats();
        var world = new T6World { MapName = mapName };
        T6WorldCollision.Add(zone, ClipMapHeader(zone), world, stats);
        CollisionQueryGeometry geometry = T6QueryGeometry.Build(world);
        return new CollisionData(geometry, world.ClipMapQueryData ?? throw new InvalidDataException("the collision extraction produced no t6.clipmap data"),
            geometry.Triangles.Count, geometry.Brushes.Count);
    }

    // Load_clipMap_ptr (0051ae90) registers the loaded clipMap_t through DB_AddXAsset(ASSET_TYPE_CLIPMAP_PVS);
    // both clipMap asset types share the clipMap_t layout.
    static uint ClipMapHeader(LoadedZone zone)
    {
        var headers = zone.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).ToArray();
        if (headers.Length != 1)
            throw new InvalidDataException($"zone {zone.Name} has {headers.Length} clipMap assets (a map zone has exactly one)");
        return headers[0].Header;
    }
}

/// <summary>Winning source owner and authored origin for one GfxWorld static placement.</summary>
public sealed record T6StaticModelResidency(int Index, string Model, string? DefiningZone, bool IsDefault,
    float X, float Y, float Z, int OriginCellIndex);
