using System.Numerics;

namespace T6.Content;

/// <summary>Source-camera cell sampling through original point-cell, camera matrices,
/// frustum and static-tree owners. PortalTraversalUsed distinguishes the normal
/// queued/clipped producer from an explicit single-cell diagnostic. Scene postprocessing
/// is separate. Outside BSP cameras submit every cell, as the original
/// dispatcher does. Unresolved placements remain in the result.</summary>
public sealed record T6DpvsCameraCellResidency(int CellIndex, float[] ViewProjectionMatrix,
    int[] ModelPlacementIndices, int[] SurfaceIndices, int[] DefaultPlacementIndices, string[] DefaultModelNames)
{
    /// <summary>Cells submitted to the original static-cell owner. Outside BSP cameras
    /// submit every cell. PortalTraversalUsed records the inside-camera scheduling branch.</summary>
    public int[] SubmittedCellIndices { get; init; } = [];
    public bool PortalTraversalUsed { get; init; }
}
