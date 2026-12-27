using System.Numerics;

namespace T6.Game;

/// <summary>
/// The world's collision map (retail <c>cm</c>) as the GJK player queries read it: T6ClipMap plus the per-brush
/// side planes and vertex lists and the per-partition hull vertices and triangles, resolved once at load.
/// </summary>
internal sealed class T6CollisionMap
{
    public readonly T6ClipMap Clip;
    /// <summary>cbrush_t sides as (normal, dist), in stored order.</summary>
    public readonly T6Walkability.Plane[][] BrushSides;
    /// <summary>cbrush_t verts in stored order.</summary>
    public readonly Vector3[][] BrushVerts;
    /// <summary>gjk_partition_t's vertices: cm.verts[cm.info.uinds[fuind .. fuind + nuinds)].</summary>
    public readonly Vector3[][] PartitionVerts;
    /// <summary>CollisionPartition triangles [firstTri, firstTri + triCount) for is_walkable(CollisionPartition*).</summary>
    public readonly T6Walkability.Triangle[][] PartitionTriangles;

    public T6CollisionMap(T6ClipMap clip)
    {
        Clip = clip;
        BrushSides = new T6Walkability.Plane[clip.Brushes.Length][];
        BrushVerts = new Vector3[clip.Brushes.Length][];
        for (int b = 0; b < clip.Brushes.Length; ++b)
        {
            T6ClipMap.Brush brush = clip.Brushes[b];
            var sides = new T6Walkability.Plane[brush.NumSides];
            for (int s = 0; s < sides.Length; ++s)
            {
                T6ClipMap.Plane plane = clip.Planes[clip.Sides[brush.FirstSide + s].Plane];
                sides[s] = new(plane.Normal, plane.Dist);
            }
            BrushSides[b] = sides;
            if (brush.NumVerts == 0 && brush.NumSides != 0)
            {
                // A brush with side planes and no vertices of its own (mp_pod has eleven: numsides 1..11, numverts 0, verts
                // pointing at the next brush's first vertex in cm.info.brushVerts). gjk_brush_t::create (server 0073c6c0)
                // takes such a brush as it is and gjk_brush_t::support (00738fe0) reads verts[0] before it looks at nverts,
                // as get_simplex (00739170) reads verts[index]: the one vertex the GJK ever sees of it is the vertex its
                // pointer addresses. A pointer at the end of the array would read whatever follows the array in the zone.
                if (brush.FirstVert >= clip.BrushVerts.Length)
                    throw new InvalidDataException($"t6.clipmap: brush {b} has sides, no vertices and a vertex pointer at the end of brushVerts (retail reads past the array)");
                BrushVerts[b] = [clip.BrushVerts[brush.FirstVert]];
                continue;
            }
            BrushVerts[b] = clip.BrushVerts.AsSpan(brush.FirstVert, brush.NumVerts).ToArray();
        }
        PartitionVerts = new Vector3[clip.Partitions.Length][];
        PartitionTriangles = new T6Walkability.Triangle[clip.Partitions.Length][];
        for (int p = 0; p < clip.Partitions.Length; ++p)
        {
            T6ClipMap.Partition partition = clip.Partitions[p];
            var verts = new Vector3[partition.NumUInds];
            for (int i = 0; i < verts.Length; ++i)
                verts[i] = clip.Verts[clip.UInds[partition.FirstUInd + i]];
            PartitionVerts[p] = verts;
            var triangles = new T6Walkability.Triangle[partition.TriCount];
            for (int t = 0; t < triangles.Length; ++t)
            {
                int first = (partition.FirstTri + t) * 3;
                triangles[t] = new(clip.Verts[clip.TriIndices[first]], clip.Verts[clip.TriIndices[first + 1]],
                    clip.Verts[clip.TriIndices[first + 2]]);
            }
            PartitionTriangles[p] = triangles;
        }
    }

    /// <summary>
    /// com_math::BoxOnPlaneSide (server 0x006f7b90): x87 with 53-bit precision control, so the float products are
    /// exact doubles and each sum rounds to double. 1 = the signbits corner is on or in front, 2 = the other corner
    /// is behind (or unordered), 3 = the box straddles.
    /// </summary>
    internal static int BoxOnPlaneSide(Vector3 mins, Vector3 maxs, in T6ClipMap.Plane plane)
    {
        byte signBits = plane.SignBits;
        Vector3 n = plane.Normal;
        float c1x = (signBits & 1) != 0 ? mins.X : maxs.X, c2x = (signBits & 1) != 0 ? maxs.X : mins.X;
        float c1y = (signBits & 2) != 0 ? mins.Y : maxs.Y, c2y = (signBits & 2) != 0 ? maxs.Y : mins.Y;
        float c1z = (signBits & 4) != 0 ? mins.Z : maxs.Z, c2z = (signBits & 4) != 0 ? maxs.Z : mins.Z;
        double dist1 = ((double)n.X * c1x + (double)n.Y * c1y) + (double)n.Z * c1z;
        double dist2 = ((double)n.X * c2x + (double)n.Y * c2y) + (double)n.Z * c2z;
        double dist = plane.Dist;
        int sides = dist1 >= dist ? 1 : 0;   // fcomp: C0 clear (not below, ordered)
        if (!(dist2 >= dist))                // C0 set: below or unordered
            sides += 2;
        return sides;
    }

    /// <summary>cm_test::CM_BoxLeafnums_r (server 0x006564b0), into a leaf list of at most <paramref name="max"/>.</summary>
    internal void BoxLeafnums(Vector3 mins, Vector3 maxs, List<int> leafs, int max, ref bool overflowed, int node = 0)
    {
        while (node >= 0)
        {
            T6ClipMap.Node n = Clip.Nodes[node];
            int side = BoxOnPlaneSide(mins, maxs, Clip.Planes[n.Plane]);
            if (side == 1)
                node = n.Child0;
            else
            {
                if (side != 2)
                    BoxLeafnums(mins, maxs, leafs, max, ref overflowed, n.Child0);
                node = n.Child1;
            }
        }
        if (leafs.Count < max)
            leafs.Add(-1 - node);
        else
            overflowed = true;
    }
}

/// <summary>
/// colgeom_visitor_t (phys_traverse): the box walk over the BSP leafs, each leaf's leaf-brush tree and its
/// collision aabb trees. Subclasses receive the brushes and partition trees in retail visit order.
/// </summary>
internal abstract class T6ColGeomVisitor
{
    // __real@7e967699 / __real@fe967699: the empty box of a fresh visitor.
    protected static readonly float EmptyMin = BitConverter.UInt32BitsToSingle(0x7e967699);
    protected static readonly float EmptyMax = BitConverter.UInt32BitsToSingle(0xfe967699);

    public Vector3 Mn = new(EmptyMin), Mx = new(EmptyMax);
    public int Mask;
    protected readonly T6CollisionMap Map;
    // TraceThreadInfo::checkcount: retail keeps per-thread ushort marks and a ushort global incremented per walk;
    // here the global is an int, so a mark 65536 walks old can never alias the current one (see the ledger).
    readonly int[] brushMarks;
    readonly int[] partitionMarks;
    int checkCount;
    readonly List<int> leafList = new(0x800);

    protected T6ColGeomVisitor(T6CollisionMap map)
    {
        Map = map;
        brushMarks = new int[map.Clip.Brushes.Length];
        partitionMarks = new int[map.Clip.Partitions.Length];
    }

    protected abstract void VisitBrush(int brush);
    protected abstract void VisitTree(int tree);

    /// <summary>colgeom_visitor_t::intersect_box (server 0x00748cc0).</summary>
    internal void IntersectBox(Vector3 mn, Vector3 mx, int mask)
    {
        Mn = mn;
        Mx = mx;
        Mask = mask;
        leafList.Clear();
        bool overflowed = false;
        Map.BoxLeafnums(Mn, Mx, leafList, 0x800, ref overflowed);
        if (leafList.Count == 0)
            return;
        ++checkCount;
        T6ClipMap clip = Map.Clip;
        foreach (int leafIndex in leafList)
        {
            T6ClipMap.Leaf leaf = clip.Leafs[leafIndex];
            if ((Mask & leaf.BrushContents) != 0 && leaf.LeafBrushNode != 0 &&
                leaf.Mins.X <= Mx.X && leaf.Mins.Y <= Mx.Y && leaf.Mins.Z <= Mx.Z &&
                Mn.X <= leaf.Maxs.X && Mn.Y <= leaf.Maxs.Y && Mn.Z <= leaf.Maxs.Z)
                IntersectBoxBrushNode(leaf.LeafBrushNode);
            if ((Mask & leaf.TerrainContents) != 0)
                IntersectBoxPartitions(leaf);
        }
    }

    static float Axis(Vector3 v, int axis) => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };

    /// <summary>colgeom_visitor_t::intersect_box_brushnode (server 0x00748fe0).</summary>
    void IntersectBoxBrushNode(int nodeIndex)
    {
        T6ClipMap clip = Map.Clip;
        if ((Mask & clip.LeafBrushNodes[nodeIndex].Contents) == 0)
            return;
        while (true)
        {
            T6ClipMap.LeafBrushNode node = clip.LeafBrushNodes[nodeIndex];
            if (node.LeafBrushCount != 0)
            {
                if (node.LeafBrushCount > 0)
                {
                    for (int i = 0; i < node.LeafBrushCount; ++i)
                    {
                        int b = clip.LeafBrushes[node.FirstLeafBrush + i];
                        if (brushMarks[b] == checkCount)
                            continue;
                        brushMarks[b] = checkCount;
                        T6ClipMap.Brush brush = clip.Brushes[b];
                        if ((Mask & brush.Contents) != 0 &&
                            brush.Mins.X <= Mx.X && brush.Mins.Y <= Mx.Y && brush.Mins.Z <= Mx.Z &&
                            Mn.X <= brush.Maxs.X && Mn.Y <= brush.Maxs.Y && Mn.Z <= brush.Maxs.Z)
                            VisitBrush(b);
                    }
                    return;
                }
                IntersectBoxBrushNode(nodeIndex + 1);
            }
            float dist = node.Dist;
            int next;
            if (Axis(Mn, node.Axis) <= dist)
            {
                if (dist <= Axis(Mx, node.Axis))
                    IntersectBoxBrushNode(nodeIndex + node.ChildOffset0);
                next = node.ChildOffset1;
            }
            else
                next = node.ChildOffset0;
            nodeIndex += next;
            if ((Mask & clip.LeafBrushNodes[nodeIndex].Contents) == 0)
                return;
        }
    }

    bool TreeOverlaps(in T6ClipMap.AabbTree tree) =>
        Mn.X <= tree.Origin.X + tree.HalfSize.X && Mn.Y <= tree.Origin.Y + tree.HalfSize.Y &&
        Mn.Z <= tree.Origin.Z + tree.HalfSize.Z && tree.Origin.X - tree.HalfSize.X <= Mx.X &&
        tree.Origin.Y - tree.HalfSize.Y <= Mx.Y && tree.Origin.Z - tree.HalfSize.Z <= Mx.Z;

    /// <summary>colgeom_visitor_t::intersect_box_partitions (server 0x00748ea0).</summary>
    void IntersectBoxPartitions(in T6ClipMap.Leaf leaf)
    {
        T6ClipMap clip = Map.Clip;
        for (int i = 0; i < leaf.CollAabbCount; ++i)
        {
            int index = leaf.FirstCollAabbIndex + i;
            T6ClipMap.AabbTree tree = clip.AabbTrees[index];
            if ((Mask & clip.Materials[tree.MaterialIndex].ContentFlags) != 0 && TreeOverlaps(tree))
                IntersectTreeChildren(index, tree);
        }
    }

    void IntersectTreeChildren(int index, in T6ClipMap.AabbTree tree)
    {
        if (tree.ChildCount == 0)
        {
            if (partitionMarks[tree.U] != checkCount)
            {
                partitionMarks[tree.U] = checkCount;
                VisitTree(index);
            }
            return;
        }
        for (int c = 0; c < tree.ChildCount; ++c)
            IntersectBoxPartitionsR(tree.U + c);
    }

    /// <summary>colgeom_visitor_t::intersect_box_partitions_r (server 0x00749190).</summary>
    void IntersectBoxPartitionsR(int index)
    {
        T6ClipMap.AabbTree tree = Map.Clip.AabbTrees[index];
        if (TreeOverlaps(tree))
            IntersectTreeChildren(index, tree);
    }
}

/// <summary>col_prim_t: type 0 a partition aabb tree, type 1 a brush.</summary>
internal readonly record struct T6ColPrim(int Type, int Index);

/// <summary>
/// colgeom_visitor_inlined_t&lt;300&gt; (pmove_t::proximity_data): the per-client proximity prims every player trace
/// shares. The server keeps one pmove_t per client (g_pmove[]) and ClientThink clears only its first 0x280 bytes, so
/// this visitor persists across commands, as it does here per player.
/// </summary>
internal sealed class T6ProximityVisitor(T6CollisionMap map) : T6ColGeomVisitor(map)
{
    public const int MaxPrims = 300;
    public readonly List<T6ColPrim> Prims = new(MaxPrims);
    public bool Overflow;

    // WorldObject physics0046bb50 copies the visitor value while preserving its
    // vtable/owner. GJK cache/query state is NOT part of this assignment.
    internal sealed record ActorPhysicsSnapshot(Vector3 Min, Vector3 Max, int Contents,
        bool Overflowed, T6ColPrim[] Primitives);
    internal ActorPhysicsSnapshot CaptureActorPhysics() => new(Mn, Mx, Mask, Overflow, Prims.ToArray());
    internal void RestoreActorPhysics(ActorPhysicsSnapshot snapshot)
    {
        Mn = snapshot.Min;
        Mx = snapshot.Max;
        Mask = snapshot.Contents;
        Overflow = snapshot.Overflowed;
        Prims.Clear();
        Prims.AddRange(snapshot.Primitives);
    }

    protected override void VisitBrush(int brush)
    {
        if (Prims.Count < MaxPrims)
            Prims.Add(new(1, brush));
    }

    protected override void VisitTree(int tree)
    {
        if (Prims.Count < MaxPrims)
            Prims.Add(new(0, tree));
    }

    /// <summary>colgeom_visitor_inlined_t&lt;300&gt;::update (server 0x004711e0, vtable slot 5).</summary>
    internal void Update(Vector3 mn, Vector3 mx, int mask, Vector3 expand)
    {
        float dz = Mn.Z - mn.Z;
        float dx = mx.X - Mx.X;
        float dx0 = Mn.X - mn.X;
        if (dx0 > dx)
            dx = dx0;
        float dy = Mn.Y - mn.Y;
        float dy1 = mx.Y - Mx.Y;
        if (!(dy > dy1))
            dy = dy1;
        float dz1 = mx.Z - Mx.Z;
        if (dz > dz1)
            dz1 = dz;
        bool cached = 0f > dx && 0f > dy && 0f > dz1;
        if ((Mask & mask) == mask && cached)
            return;
        Prims.Clear();
        Overflow = false;
        Mn = new(EmptyMin);
        Mx = new(EmptyMax);
        IntersectBox(new(mn.X - expand.X, mn.Y - expand.Y, mn.Z - expand.Z),
            new(expand.X + mx.X, expand.Y + mx.Y, expand.Z + mx.Z), mask);
        if (Prims.Count == MaxPrims)
        {
            Prims.Clear();
            Overflow = true;
        }
    }

    /// <summary>The query expansion both updates pass: (playerMaxs.z, playerMaxs.z, 20).</summary>
    internal static readonly Vector3 Expand = new(70f, 70f, 20f);

    /// <summary>
    /// colgeom_visitor_inlined_t&lt;300&gt;::update(start, end, mins, maxs, mask) (server 0x007a6870): PM_trace's call,
    /// the swept box of a trace padded by one unit, then the update above.
    /// </summary>
    internal void UpdateTrace(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs, int mask)
    {
        float cy = (mins.Y + maxs.Y) * 0.5f, cz = (mins.Z + maxs.Z) * 0.5f, cx = (maxs.X + mins.X) * 0.5f;
        float hy = maxs.Y - cy, hx = maxs.X - cx, hz = maxs.Z - cz;
        float sx = start.X + cx, ex = end.X + cx, sy = start.Y + cy, ey = end.Y + cy, sz = start.Z + cz, ez = end.Z + cz;
        // Retail picks the start only when strictly beyond the end; ties take the end.
        float minX = ex > sx ? sx : ex, maxX = sx > ex ? sx : ex;
        float minY = ey > sy ? sy : ey, maxY = sy > ey ? sy : ey;
        float minZ = ez > sz ? sz : ez, maxZ = sz > ez ? sz : ez;
        Update(new(minX - hx - 1f, minY - hy - 1f, minZ - hz - 1f),
            new(maxX + hx + 1f, maxY + hy + 1f, maxZ + hz + 1f), mask, Expand);
    }
}

/// <summary>static_colgeom_visitor_t: gjk_query_terrain's fallback walk when the proximity prims overflowed.</summary>
internal sealed class T6StaticVisitor(T6CollisionMap map) : T6ColGeomVisitor(map)
{
    public readonly List<int> Brushes = new(0x200);
    public readonly List<int> Trees = new(0x200);

    protected override void VisitBrush(int brush)
    {
        if (Brushes.Count < 0x200 && !Brushes.Contains(brush))
            Brushes.Add(brush);
    }

    protected override void VisitTree(int tree)
    {
        if (Trees.Count < 0x200)
            Trees.Add(tree);
    }
}
