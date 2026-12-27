using System.Numerics;
using System.Runtime.CompilerServices;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// A broad phase for <see cref="T6CmTrace"/> over one immutable query geometry (NOT retail: retail walks its own leaf /
/// brush-node / collision-aabb trees; this replaces a walk over every primitive of the level). It selects the primitives
/// whose bounds meet the box of the trace, and hands them over in ascending index order, i.e. in the order the unindexed
/// walk visits them, so every primitive that can change the result is clipped in the same sequence with the same prior
/// result. The selection is conservative by <see cref="Reach"/> beyond the capsule: a brush or triangle it leaves out is
/// one CM_TraceThroughBrush / the triangle tests reject without touching the result (for a brush: both ends lie more
/// than the epsilon outside one of its axial planes; for a triangle: the capsule is farther than its radius from the
/// triangle and from the stray edge of the position test, see the constructor). Suite `cm-trace-index` checks indexed against unindexed traces
/// bit for bit.
/// </summary>
internal sealed class T6CmTraceIndex
{
    /// <summary>Slack added to the capsule's box on every side: PT_AC_EPS (0.125) plus a margin for float rounding.</summary>
    internal const float Reach = 0.125f + 2f;
    /// <summary>A geometry below this many primitives is walked directly.</summary>
    const int MinimumPrimitives = 64;
    const float CellSize = 128f;
    const int MaxCellsPerAxis = 256;

    static readonly ConditionalWeakTable<CollisionQueryGeometry, T6CmTraceIndex?> indices = new();
    [ThreadStatic] static CollisionQueryGeometry? lastGeometry;
    [ThreadStatic] static T6CmTraceIndex? lastIndex;

    /// <summary>TEST SEAM: false walks every primitive (the unindexed reference).</summary>
    internal static bool Enabled = true;

    internal readonly CollisionQueryBrush[] Brushes;
    internal readonly CollisionQueryTriangle[] Triangles;
    readonly Vector3[] triangleMin, triangleMax;
    readonly float originX, originY, inverseCell;
    readonly int cellsX, cellsY;
    readonly int[][] cellBrushes, cellTriangles;

    [ThreadStatic] static int[]? brushStamp;
    [ThreadStatic] static int[]? triangleStamp;
    [ThreadStatic] static int stamp;
    [ThreadStatic] static int[]? brushBuffer;
    [ThreadStatic] static int[]? triangleBuffer;

    /// <summary>The index of a geometry, built on first use; null for a geometry too small to be worth one.</summary>
    internal static T6CmTraceIndex? For(CollisionQueryGeometry geometry)
    {
        if (!Enabled) return null;
        if (ReferenceEquals(geometry, lastGeometry)) return lastIndex;
        T6CmTraceIndex? index = indices.GetValue(geometry, static g =>
            g.Brushes.Count + g.Triangles.Count < MinimumPrimitives ? null : new T6CmTraceIndex(g));
        lastGeometry = geometry; lastIndex = index;
        return index;
    }

    T6CmTraceIndex(CollisionQueryGeometry geometry)
    {
        Brushes = [.. geometry.Brushes];
        Triangles = [.. geometry.Triangles];
        triangleMin = new Vector3[Triangles.Length];
        triangleMax = new Vector3[Triangles.Length];
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        bool finite = true;
        foreach (CollisionQueryBrush brush in Brushes)
        {
            low = Vector3.Min(low, brush.BoundsMin); high = Vector3.Max(high, brush.BoundsMax);
            finite &= Finite(brush.BoundsMin) && Finite(brush.BoundsMax);
        }
        for (int i = 0; i < Triangles.Length; ++i)
        {
            ref readonly CollisionQueryTriangle t = ref Triangles[i];
            // CM_DoesCapsuleIntersectTriangle (00654a30) measures its second edge from B along C - A, not from A, so a
            // capsule near that segment counts as inside the triangle: its far end B + C - A is part of the bounds.
            Vector3 phantom = t.B + (t.C - t.A);
            triangleMin[i] = Vector3.Min(Vector3.Min(t.A, phantom), Vector3.Min(t.B, t.C));
            triangleMax[i] = Vector3.Max(Vector3.Max(t.A, phantom), Vector3.Max(t.B, t.C));
            low = Vector3.Min(low, triangleMin[i]); high = Vector3.Max(high, triangleMax[i]);
            finite &= Finite(triangleMin[i]) && Finite(triangleMax[i]);
        }
        if (!finite) throw new InvalidDataException("T6 query geometry has a non-finite primitive.");
        originX = low.X; originY = low.Y;
        float cell = MathF.Max(CellSize, MathF.Max(high.X - low.X, high.Y - low.Y) / MaxCellsPerAxis);
        inverseCell = 1f / cell;
        cellsX = Math.Max(1, (int)((high.X - low.X) * inverseCell) + 1);
        cellsY = Math.Max(1, (int)((high.Y - low.Y) * inverseCell) + 1);
        var brushLists = new List<int>?[cellsX * cellsY];
        var triangleLists = new List<int>?[cellsX * cellsY];
        for (int i = 0; i < Brushes.Length; ++i) Insert(brushLists, i, Brushes[i].BoundsMin, Brushes[i].BoundsMax);
        for (int i = 0; i < Triangles.Length; ++i) Insert(triangleLists, i, triangleMin[i], triangleMax[i]);
        cellBrushes = [.. brushLists.Select(list => list?.ToArray() ?? [])];
        cellTriangles = [.. triangleLists.Select(list => list?.ToArray() ?? [])];
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    // Primitives are inserted in ascending index order, so every cell list is ascending.
    void Insert(List<int>?[] lists, int index, Vector3 min, Vector3 max)
    {
        Cells(min, max, out int x0, out int y0, out int x1, out int y1);
        for (int y = y0; y <= y1; ++y)
            for (int x = x0; x <= x1; ++x)
                (lists[y * cellsX + x] ??= []).Add(index);
    }

    void Cells(Vector3 min, Vector3 max, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = (int)Math.Clamp(MathF.Floor((min.X - originX) * inverseCell), 0f, cellsX - 1);
        y0 = (int)Math.Clamp(MathF.Floor((min.Y - originY) * inverseCell), 0f, cellsY - 1);
        x1 = (int)Math.Clamp(MathF.Floor((max.X - originX) * inverseCell), 0f, cellsX - 1);
        y1 = (int)Math.Clamp(MathF.Floor((max.Y - originY) * inverseCell), 0f, cellsY - 1);
    }

    /// <summary>
    /// The brushes and triangles whose bounds meet [<paramref name="min"/>, <paramref name="max"/>] (the box of the
    /// trace, already widened by the capsule and <see cref="Reach"/>), each list ascending. False when the box is not
    /// finite: the caller walks everything, as the unindexed trace does. The spans are valid until the next query on
    /// this thread.
    /// </summary>
    internal bool Query(Vector3 min, Vector3 max, out ReadOnlySpan<int> brushes, out ReadOnlySpan<int> triangles)
    {
        brushes = default; triangles = default;
        if (!Finite(min) || !Finite(max)) return false;
        brushStamp ??= []; triangleStamp ??= [];
        if (brushStamp.Length < Brushes.Length) brushStamp = new int[Brushes.Length];
        if (triangleStamp.Length < Triangles.Length) triangleStamp = new int[Triangles.Length];
        if (brushBuffer is null || brushBuffer.Length < Brushes.Length) brushBuffer = new int[Brushes.Length];
        if (triangleBuffer is null || triangleBuffer.Length < Triangles.Length) triangleBuffer = new int[Triangles.Length];
        if (++stamp == int.MaxValue)
        {
            Array.Clear(brushStamp); Array.Clear(triangleStamp); stamp = 1;
        }
        int current = stamp;
        int[] bStamp = brushStamp, tStamp = triangleStamp, bOut = brushBuffer, tOut = triangleBuffer;
        Cells(min, max, out int x0, out int y0, out int x1, out int y1);
        int brushCount = 0, triangleCount = 0;
        for (int y = y0; y <= y1; ++y)
            for (int x = x0; x <= x1; ++x)
            {
                int cell = y * cellsX + x;
                foreach (int i in cellBrushes[cell])
                {
                    if (bStamp[i] == current) continue;
                    bStamp[i] = current;
                    CollisionQueryBrush brush = Brushes[i];
                    if (brush.BoundsMax.X >= min.X && brush.BoundsMin.X <= max.X && brush.BoundsMax.Y >= min.Y &&
                        brush.BoundsMin.Y <= max.Y && brush.BoundsMax.Z >= min.Z && brush.BoundsMin.Z <= max.Z)
                        bOut[brushCount++] = i;
                }
                foreach (int i in cellTriangles[cell])
                {
                    if (tStamp[i] == current) continue;
                    tStamp[i] = current;
                    ref readonly Vector3 low = ref triangleMin[i];
                    ref readonly Vector3 high = ref triangleMax[i];
                    if (high.X >= min.X && low.X <= max.X && high.Y >= min.Y && low.Y <= max.Y && high.Z >= min.Z && low.Z <= max.Z)
                        tOut[triangleCount++] = i;
                }
            }
        // One cell's list is ascending already; several cells interleave.
        if (x0 != x1 || y0 != y1)
        {
            Array.Sort(bOut, 0, brushCount);
            Array.Sort(tOut, 0, triangleCount);
        }
        brushes = bOut.AsSpan(0, brushCount);
        triangles = tOut.AsSpan(0, triangleCount);
        return true;
    }
}
