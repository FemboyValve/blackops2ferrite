namespace T6.Content;

/// <summary>Unclipped authored membership of one source cell. This is a residency
/// diagnostic; it supplies no camera visibility, default-asset exclusion or gameplay acceptance.</summary>
public sealed record T6DpvsCellResidency(int Index, float[] Mins, float[] Maxs, bool HasAabbTree,
    int[] ModelPlacementIndices, int[] SurfaceIndices, int[] DefaultPlacementIndices, string[] DefaultModelNames);
