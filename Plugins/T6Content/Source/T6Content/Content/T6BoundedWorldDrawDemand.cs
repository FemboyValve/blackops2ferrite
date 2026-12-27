using System.Numerics;
using System.Runtime.InteropServices;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>Disposable source demand whose variable-size result storage belongs to the
/// supplied actual source resource. Resolved source is separate from scene/GPU readiness.</summary>
public sealed class T6BoundedWorldDrawDemand : IDisposable
{
    readonly T6WorldPlacementCatalog catalog;
    T6DpvsBuffer<T6BoundedPlacementDemand>? placements;
    T6DpvsBuffer<int>? surfaces, cells;
    T6DpvsBuffer<float>? matrix;
    int placementCount, surfaceCount, cellCount;
    public long Generation { get; }
    public int CameraCellIndex { get; private set; }
    public bool PortalTraversalUsed { get; private set; }
    public ReadOnlySpan<T6BoundedPlacementDemand> Placements => placements!.Values[..placementCount];
    public ReadOnlySpan<int> SurfaceIndices => surfaces!.Values[..surfaceCount];
    public ReadOnlySpan<int> SubmittedCellIndices => cells!.Values[..cellCount];
    public ReadOnlySpan<float> ViewProjectionMatrix => matrix!.Values;
    public string Model(int sourceIndex)
    {
        if ((uint)sourceIndex >= (uint)catalog.Placements.Count) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        return catalog.Placements[sourceIndex].Model;
    }
    T6BoundedWorldDrawDemand(T6WorldPlacementCatalog catalog, IExternalContentSourceResource resource, int sourceCells)
    {
        this.catalog = catalog; Generation = catalog.Generation;
        try
        {
            placements = new(resource, catalog.Placements.Count, ExternalContentSourceAllocationClass.Decoded);
            surfaces = new(resource, catalog.SurfaceIndices.Count, ExternalContentSourceAllocationClass.Decoded);
            cells = new(resource, sourceCells, ExternalContentSourceAllocationClass.Decoded);
            matrix = new(resource, 16, ExternalContentSourceAllocationClass.Decoded);
        }
        catch { Dispose(); throw; }
    }
    internal static T6BoundedWorldDrawDemand Query(T6WorldPlacementCatalog catalog, long generation,
        IExternalContentSourceResource resource, Vector3 origin, ReadOnlySpan<Vector3> axes,
        float tanHalfFovX, float tanHalfFovY, float resolvedNearClip, ReadOnlySpan<Vector4> sidePlanes,
        ReadOnlySpan<Vector4> cameraOccluders, T6DpvsPortalInputs portalInputs, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog); ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(portalInputs);
        AdmitCamera(origin, axes, tanHalfFovX, tanHalfFovY, resolvedNearClip, sidePlanes,
            cameraOccluders, portalInputs);
        cancellation.ThrowIfCancellationRequested();
        using var copiedAxes = new T6DpvsBuffer<Vector3>(resource, 3, ExternalContentSourceAllocationClass.Temporary);
        using var copiedSides = new T6DpvsBuffer<Vector4>(resource, sidePlanes.Length, ExternalContentSourceAllocationClass.Temporary);
        using var copiedOccluders = new T6DpvsBuffer<Vector4>(resource, cameraOccluders.Length, ExternalContentSourceAllocationClass.Temporary);
        axes.CopyTo(copiedAxes.Values); sidePlanes.CopyTo(copiedSides.Values); cameraOccluders.CopyTo(copiedOccluders.Values);
        return catalog.ReadBounded(generation, () =>
        {
            cancellation.ThrowIfCancellationRequested();
            var memory = catalog.Source.Database.Memory; uint gfx = catalog.BoundedWorldHeader;
            int sourceCells = memory.I32(gfx + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
            if (sourceCells < 0) throw new InvalidDataException("Invalid source DPVS cell count");
            var result = new T6BoundedWorldDrawDemand(catalog, resource, sourceCells);
            try
            {
                Span<float> view = stackalloc float[16], projection = stackalloc float[16];
                T6DpvsCamera.View(origin, copiedAxes.Values, view);
                T6DpvsCamera.Projection(tanHalfFovX, tanHalfFovY, resolvedNearClip, projection);
                T6DpvsCamera.Multiply44(view, projection, result.matrix!.Values);
                int cameraCell = T6DpvsStaticVisibility.CellForPointBounded(memory, gfx, origin);
                if (cameraCell < -1 || cameraCell >= sourceCells) throw new InvalidDataException("Invalid source camera cell");
                Span<byte> planeBytes = stackalloc byte[16 * T6DpvsFrustum.PlaneSize];
                Span<Vector4> planes = stackalloc Vector4[16];
                T6DpvsFrustum.Write(result.matrix.Values, copiedSides.Values, planeBytes);
                for (int i = 0; i < copiedSides.Values.Length; ++i)
                {
                    var row = MemoryMarshal.Cast<byte, float>(planeBytes.Slice(i * T6DpvsFrustum.PlaneSize, 16));
                    planes[i] = new(row[0], row[1], row[2], row[3]);
                }
                using var walk = new T6BoundedDpvsPortalWalk(resource, memory, gfx, catalog.Placements.Count,
                    catalog.SurfaceIndices.Count, origin, result.matrix, copiedOccluders, portalInputs, cancellation);
                walk.Run(cameraCell, planes[..copiedSides.Values.Length]);
                using var fingerprint = new T6DpvsBuffer<byte>(resource, L.XModel.Size, ExternalContentSourceAllocationClass.Temporary);
                for (int i = 0; i < walk.ModelMask.Length; ++i)
                    if (walk.ModelMask[i] != 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        result.placements!.Values[result.placementCount++] = new(i, catalog.ObserveBounded(i, fingerprint.Values));
                    }
                for (int i = 0; i < walk.SurfaceMask.Length; ++i)
                    if (walk.SurfaceMask[i] != 0) result.surfaces!.Values[result.surfaceCount++] = i;
                walk.SubmittedCells.CopyTo(result.cells!.Values); result.cellCount = walk.SubmittedCells.Length;
                result.CameraCellIndex = cameraCell; result.PortalTraversalUsed = cameraCell >= 0;
                cancellation.ThrowIfCancellationRequested();
                return result;
            }
            catch { result.Dispose(); throw; }
        });
    }

    // Capability admission only. The original numerical leaves remain unchanged,
    // including their NaN behavior in original/oracle inspection. No source entry,
    // source observation or supplied-resource allocation precedes this check.
    static void AdmitCamera(Vector3 origin, ReadOnlySpan<Vector3> axes, float fovX, float fovY,
        float nearClip, ReadOnlySpan<Vector4> sides, ReadOnlySpan<Vector4> occluders, T6DpvsPortalInputs input)
    {
        static bool Finite3(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        static bool Plane(Vector4 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) &&
            float.IsFinite(p.Z) && float.IsFinite(p.W) && (p.X != 0 || p.Y != 0 || p.Z != 0);
        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        static void Reject() => throw new ArgumentException("Missing, nonfinite or degenerate bounded source camera/portal inputs");
        if (axes.Length != 3 || sides.Length == 0 || sides.Length > 16 || occluders.Length % 5 != 0 ||
            !Finite3(origin) || !float.IsFinite(fovX) || fovX <= 0 || !float.IsFinite(fovY) || fovY <= 0 ||
            !float.IsFinite(nearClip) || nearClip <= 0) Reject();
        foreach (var axis in axes) if (!Finite3(axis)) Reject();
        // Zero determinant, no epsilon, normalization or substitute basis. Double arithmetic
        // avoids overflow/underflow while testing the domain of the supplied floats.
        Vector3 a = axes[0], b = axes[1], c = axes[2];
        double determinant = (double)a.X * ((double)b.Y * c.Z - (double)b.Z * c.Y) -
            (double)a.Y * ((double)b.X * c.Z - (double)b.Z * c.X) +
            (double)a.Z * ((double)b.X * c.Y - (double)b.Y * c.X);
        if (determinant == 0) Reject();
        foreach (var side in sides) if (!Plane(side)) Reject();
        foreach (var occluder in occluders) if (!Plane(occluder)) Reject();
        if (!Plane(input.NearPlane) || (input.FarPlane is { } far && !Plane(far)) ||
            !float.IsFinite(input.PortalMinClipArea) || input.PortalMinClipArea < 0 ||
            !float.IsFinite(input.PortalBevels) || input.PortalBevels < -1 || input.PortalBevels > 1 ||
            input.PortalWalkLimit < 0 || input.PortalWalkLimit > 100 ||
            input.PortalMinRecurseDepth < 0 || input.PortalMinRecurseDepth > 100 ||
            input.InverseViewProjectionMatrix is not { Length: 16 } || input.ForceInvisibleCellIndices is null)
            Reject();
        foreach (int cell in input.ForceInvisibleCellIndices) if (cell < 0) Reject();
        if (!FiniteMatrix(input.InverseViewProjectionMatrix) || !Invertible(input.InverseViewProjectionMatrix)) Reject();
        Span<float> view = stackalloc float[16], projection = stackalloc float[16], product = stackalloc float[16];
        T6DpvsCamera.View(origin, axes, view);
        T6DpvsCamera.Projection(fovX, fovY, nearClip, projection);
        T6DpvsCamera.Multiply44(view, projection, product);
        if (!FiniteMatrix(view) || !FiniteMatrix(projection) || !FiniteMatrix(product) || !Invertible(product)) Reject();
        // This capability accepts the original camera owner's inverse, including
        // its exact rounding; an independently supplied arbitrary projective
        // matrix does not establish a compatible camera unprojection domain.
        Span<float> inverse = stackalloc float[16];
        T6DpvsPortalMatrix.Inverse(product, inverse);
        if (!FiniteMatrix(inverse)) Reject();
        for (int i = 0; i < 16; ++i)
            if (BitConverter.SingleToInt32Bits(inverse[i]) !=
                BitConverter.SingleToInt32Bits(input.InverseViewProjectionMatrix[i])) Reject();
        if (!T6BoundedDpvsPortalWalk.AdmitUnprojection(inverse)) Reject();
        Span<byte> bytes = stackalloc byte[16 * T6DpvsFrustum.PlaneSize];
        T6DpvsFrustum.Write(product, sides, bytes);
        for (int i = 0; i < sides.Length; ++i)
        {
            var row = MemoryMarshal.Cast<byte, float>(bytes.Slice(i * T6DpvsFrustum.PlaneSize, 16));
            if (!Plane(new(row[0], row[1], row[2], row[3]))) Reject();
        }
    }
    static bool FiniteMatrix(ReadOnlySpan<float> values)
    {
        foreach (float value in values) if (!float.IsFinite(value)) return false;
        return true;
    }
    static bool Invertible(ReadOnlySpan<float> m)
    {
        // Six 2x2 minors per half; all intermediate exponents of finite binary32
        // values fit binary64. Zero determinant is refused without a tolerance.
        double a = (double)m[0] * m[5] - (double)m[1] * m[4];
        double b = (double)m[0] * m[6] - (double)m[2] * m[4];
        double c = (double)m[0] * m[7] - (double)m[3] * m[4];
        double d = (double)m[1] * m[6] - (double)m[2] * m[5];
        double e = (double)m[1] * m[7] - (double)m[3] * m[5];
        double f = (double)m[2] * m[7] - (double)m[3] * m[6];
        double g = (double)m[8] * m[13] - (double)m[9] * m[12];
        double h = (double)m[8] * m[14] - (double)m[10] * m[12];
        double i = (double)m[8] * m[15] - (double)m[11] * m[12];
        double j = (double)m[9] * m[14] - (double)m[10] * m[13];
        double k = (double)m[9] * m[15] - (double)m[11] * m[13];
        double l = (double)m[10] * m[15] - (double)m[11] * m[14];
        return a * l - b * k + c * j + d * i - e * h + f * g != 0;
    }
    public void Dispose()
    {
        matrix?.Dispose(); cells?.Dispose(); surfaces?.Dispose(); placements?.Dispose();
        matrix = null; cells = surfaces = null; placements = null;
    }
}
