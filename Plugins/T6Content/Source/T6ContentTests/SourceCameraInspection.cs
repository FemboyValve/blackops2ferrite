using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

/// <summary>Caller-supplied camera input for real loaded-world inspection, with no
/// scene/portal/rendered acceptance inferred from the input file.</summary>
internal sealed class SourceCameraInspection
{
    T6WorldPlacementCatalog? retainedCatalog;
    public required float[] Origin { get; init; }
    public required float[][] Axes { get; init; }
    public required float TanHalfFovX { get; init; }
    public required float TanHalfFovY { get; init; }
    public required float ResolvedNearClip { get; init; }
    public required float[][] SidePlanes { get; init; }
    public required float[][] CameraOccluders { get; init; }
    public string? AuthoredTargetNamePrefix { get; init; }
    public PortalInspection? PortalWalk { get; init; }
    public bool SingleCellDiagnostic { get; init; }

    internal sealed class PortalInspection
    {
        public float[]? InverseViewProjectionMatrix { get; init; }
        public float[]? NearPlane { get; init; }
        public float[]? FarPlane { get; init; }
        public float? NearPlaneOffset { get; init; }
        public float? FarPlaneDistance { get; init; }
        public required float PortalMinClipArea { get; init; }
        public required float PortalBevels { get; init; }
        public required int PortalWalkLimit { get; init; }
        public required int PortalMinRecurseDepth { get; init; }
        public int[] ForceInvisibleCellIndices { get; init; } = [];
        internal T6DpvsPortalInputs Inputs(Vector3 origin, Vector3[] axes, float[] matrix)
        {
            if (InverseViewProjectionMatrix is null && NearPlane is null && NearPlaneOffset is { } offset)
                return T6DpvsPortalInputs.FromCamera(origin, axes[0], matrix, offset, FarPlaneDistance,
                    PortalMinClipArea, PortalBevels, PortalWalkLimit, PortalMinRecurseDepth)
                    with { ForceInvisibleCellIndices = ForceInvisibleCellIndices };
            if (InverseViewProjectionMatrix is not { Length: 16 } || NearPlane is not { Length: 4 } ||
                FarPlane is not null && FarPlane.Length != 4) throw new InvalidDataException("Malformed portal scene inputs");
            static Vector4 V(float[] p) => new(p[0], p[1], p[2], p[3]);
            return new(InverseViewProjectionMatrix, V(NearPlane), FarPlane is null ? null : V(FarPlane),
                PortalMinClipArea, PortalBevels, PortalWalkLimit, PortalMinRecurseDepth)
                { ForceInvisibleCellIndices = ForceInvisibleCellIndices };
        }
    }

    internal static SourceCameraInspection Read(string path)
    {
        var value = JsonSerializer.Deserialize<SourceCameraInspection>(File.ReadAllBytes(path))
            ?? throw new InvalidDataException("Empty source-camera input");
        if (value.Origin is not { Length: 3 } || value.Axes is not { Length: 3 } || value.Axes.Any(a => a is not { Length: 3 }) ||
            value.SidePlanes is null || value.SidePlanes.Length > 16 || value.SidePlanes.Any(a => a is not { Length: 4 }) ||
            value.CameraOccluders is null || value.CameraOccluders.Length % 5 != 0 || value.CameraOccluders.Any(a => a is not { Length: 4 }))
            throw new InvalidDataException("Malformed source-camera vectors/planes");
        return value;
    }

    internal void Write(LoadedZone zone, string path, string? composedEntityText = null,
        T6WorldPlacementCatalog? originalCatalog = null)
    {
        var catalog = originalCatalog ?? T6WorldExtractor.CreatePlacementCatalog(zone);
        retainedCatalog = catalog;
        static Vector3 Vec3(float[] a) => new(a[0], a[1], a[2]);
        static Vector4 Vec4(float[] a) => new(a[0], a[1], a[2], a[3]);
        T6DpvsPortalInputs? PortalInput(Vector3 point)
        {
            Vector3[] axes = Axes.Select(Vec3).ToArray();
            float[] matrix = T6DpvsCamera.ViewProjection(point, axes, TanHalfFovX, TanHalfFovY, ResolvedNearClip);
            if (SingleCellDiagnostic)
            {
                if (PortalWalk is not null) throw new InvalidDataException("Single-cell diagnostic cannot also request normal portal traversal");
                return null;
            }
            return PortalWalk?.Inputs(point, axes, matrix) ?? T6DpvsPortalInputs.FromCamera(point, axes[0], matrix);
        }
        var result = T6WorldExtractor.InspectSourceCameraCellResidency(zone, Vec3(Origin), Axes.Select(Vec3).ToArray(),
            TanHalfFovX, TanHalfFovY, ResolvedNearClip, SidePlanes.Select(Vec4).ToArray(), CameraOccluders.Select(Vec4).ToArray(), PortalInput(Vec3(Origin)));
        var demand = SingleCellDiagnostic ? null : T6WorldDrawDemand.Query(catalog, catalog.Generation,
            Vec3(Origin), Axes.Select(Vec3).ToArray(), TanHalfFovX, TanHalfFovY, ResolvedNearClip,
            SidePlanes.Select(Vec4).ToArray(), CameraOccluders.Select(Vec4).ToArray(), PortalInput(Vec3(Origin))!);
        if (demand is not null && (!demand.Visibility.ModelPlacementIndices.SequenceEqual(result.ModelPlacementIndices) ||
            !demand.SurfaceIndices.SequenceEqual(result.SurfaceIndices)))
            throw new InvalidDataException("Catalogue demand differs from actual source DPVS output");
        object? boundedDemandChecks = SingleCellDiagnostic ? null : BoundedDemandChecks.Verify(catalog,
            Vec3(Origin), Axes.Select(Vec3).ToArray(), TanHalfFovX, TanHalfFovY, ResolvedNearClip,
            SidePlanes.Select(Vec4).ToArray(), CameraOccluders.Select(Vec4).ToArray(), PortalInput(Vec3(Origin))!);
        bool staleGenerationRejected = false;
        try { catalog.ResolveDependency(checked(catalog.Generation + 1), 0); }
        catch (InvalidOperationException) { staleGenerationRejected = true; }
        if (!staleGenerationRejected) throw new InvalidDataException("Catalogue accepted a stale generation");
        // Sample real authored volumes/spawners without replacing their origins, choosing
        // a convenient clear cell or excluding a placement. Axes/FOV remain diagnostic
        // caller inputs; these samples cannot certify a captured player view.
        var authoredPointSamples = new List<object>();
        if (!string.IsNullOrEmpty(AuthoredTargetNamePrefix))
        {
            if (composedEntityText is null) throw new InvalidDataException("Authored camera samples require composed source entities");
            foreach (var entity in T6WorldEntities.Parse(composedEntityText))
            {
                if (!entity.TryGetValue("targetname", out string? targetname) ||
                    !targetname.StartsWith(AuthoredTargetNamePrefix, StringComparison.Ordinal) ||
                    !entity.TryGetValue("origin", out string? text)) continue;
                string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length != 3) throw new InvalidDataException($"Malformed authored origin for '{targetname}'");
                var point = tokens.Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var sample = T6WorldExtractor.InspectSourceCameraCellResidency(zone, Vec3(point), Axes.Select(Vec3).ToArray(),
                    TanHalfFovX, TanHalfFovY, ResolvedNearClip, SidePlanes.Select(Vec4).ToArray(), CameraOccluders.Select(Vec4).ToArray(), PortalInput(Vec3(point)));
                authoredPointSamples.Add(new { targetname, origin = point,
                    classname = entity.GetValueOrDefault("classname"), guid = entity.GetValueOrDefault("guid"), result = sample });
            }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            purpose = "caller-supplied-source-camera-cell", input = this,
            cameraCapturedFromOriginalAccepted = false, scenePostprocessingAccepted = false,
            portalWalkAccepted = false, cameraVisibilityAccepted = false,
            portalTraversalUsed = result.PortalTraversalUsed,
            occluderProductionAccepted = false, defaultAssetExclusionAccepted = false,
            rendered = false, gameplayAdmitted = false, result, authoredPointSamples, boundedDemandChecks
            , placementCatalog = new { catalog.Generation, catalog.SourceZone,
                sourcePlacementCount = catalog.Placements.Count, surfaceCount = catalog.SurfaceIndices.Count,
                placements = catalog.Placements, surfaceIndices = catalog.SurfaceIndices,
                completeSourceIndexSequence = catalog.Placements.Select(p => p.SourceIndex).SequenceEqual(Enumerable.Range(0, catalog.Placements.Count)),
                cellMembership = catalog.CellMembership, staleGenerationRejected,
                revisionIsPublicationEpoch = false, sourceOwnerPinned = false }, demand
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    internal bool RetiredDemandRejected()
    {
        if (retainedCatalog is null) return true;
        try { retainedCatalog.ReadBounded(retainedCatalog.Generation, () => true); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
