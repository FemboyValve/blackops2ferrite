using System.Numerics;
using Ferrite.Managed;

namespace T6.Content;

public sealed record T6PlacementDrawDemand(int SourceIndex, string Model, string TransformForm,
    T6PlacementDependency Dependency);

/// <summary>Actual normal-DPVS selected source identities, with observed current registry dependencies.
/// ResolvedSource describes source availability only; native scene/material/GPU readiness is separate.</summary>
public sealed record T6WorldDrawDemand(long Generation, T6DpvsCameraCellResidency Visibility,
    IReadOnlyList<T6PlacementDrawDemand> Placements, IReadOnlyList<int> SurfaceIndices)
{
    /// <summary>Actual same-catalogue query using supplied physical storage. The caller keeps
    /// the source resource admitted until the returned result has been disposed.</summary>
    public static T6BoundedWorldDrawDemand Query(T6WorldPlacementCatalog catalog, long generation,
        IExternalContentSourceResource resource, Vector3 origin, ReadOnlySpan<Vector3> axes,
        float tanHalfFovX, float tanHalfFovY, float resolvedNearClip, ReadOnlySpan<Vector4> sidePlanes,
        ReadOnlySpan<Vector4> cameraOccluders, T6DpvsPortalInputs portalInputs,
        CancellationToken cancellation = default) => T6BoundedWorldDrawDemand.Query(catalog, generation,
            resource, origin, axes, tanHalfFovX, tanHalfFovY, resolvedNearClip, sidePlanes,
            cameraOccluders, portalInputs, cancellation);

    public bool AllSubmittedSourceDependenciesResolved =>
        Placements.All(p => p.Dependency.State is "resolvedSource" or "noGeometry");

    public static T6WorldDrawDemand Query(T6WorldPlacementCatalog catalog, long generation,
        Vector3 origin, ReadOnlySpan<Vector3> axes, float tanHalfFovX, float tanHalfFovY,
        float resolvedNearClip, ReadOnlySpan<Vector4> sidePlanes, ReadOnlySpan<Vector4> cameraOccluders,
        T6DpvsPortalInputs portalInputs)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(portalInputs);
        // Copy caller spans before entering the source transition gate.
        Vector3[] copiedAxes = axes.ToArray();
        Vector4[] copiedSides = sidePlanes.ToArray(), copiedOccluders = cameraOccluders.ToArray();
        return catalog.Read(generation, () =>
        {
            var visibility = T6WorldExtractor.InspectSourceCameraCellResidency(catalog.Source, origin,
                copiedAxes, tanHalfFovX, tanHalfFovY, resolvedNearClip, copiedSides, copiedOccluders, portalInputs);
            var demands = new T6PlacementDrawDemand[visibility.ModelPlacementIndices.Length];
            for (int i = 0; i < demands.Length; ++i)
            {
                int sourceIndex = visibility.ModelPlacementIndices[i];
                if ((uint)sourceIndex >= (uint)catalog.Placements.Count)
                    throw new InvalidDataException("DPVS selected a placement outside its source catalogue");
                var row = catalog.Placements[sourceIndex];
                demands[i] = new(sourceIndex, row.Model, row.TransformForm, catalog.Observe(row.Model));
            }
            if (visibility.SurfaceIndices.Any(i => (uint)i >= (uint)catalog.SurfaceIndices.Count))
                throw new InvalidDataException("DPVS selected a surface outside its source catalogue");
            return new T6WorldDrawDemand(generation, visibility, Array.AsReadOnly(demands),
                Array.AsReadOnly(visibility.SurfaceIndices.ToArray()));
        });
    }
}
