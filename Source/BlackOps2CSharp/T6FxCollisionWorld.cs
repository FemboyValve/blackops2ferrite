using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// Owned model0/nprims0 CM hierarchy. No native pointers or global query cache survive capture.
internal sealed partial class T6FxCollisionWorld : IDisposable
{
    T6ClipMap? clip;
    readonly CollisionQueryBrush[] brushes;
    readonly byte[] edgeBits;
    internal int BrushCount => brushes.Length;
    internal int TriangleCount => clip?.TriIndices.Length / 3 ?? 0;
    internal int SharedMaterialPartitions { get; }
    internal T6FxCollisionWorld(ReadOnlySpan<byte> blob, ReadOnlySpan<byte> authoredEdgeBits)
    {
        clip = T6ClipMap.Parse(blob);
        edgeBits = authoredEdgeBits.ToArray();
        if (edgeBits.Length != (clip.TriIndices.Length + 7) / 8)
            throw new InvalidDataException("FX CM authored triangle edge table is incomplete.");
        brushes = new CollisionQueryBrush[clip.Brushes.Length];
        for (int i = 0; i < brushes.Length; ++i)
        {
            var b = clip.Brushes[i];
            var planes = new List<CollisionQueryPlane>();
            for (int side = 0; side < 2; ++side)
                for (int axis = 0; axis < 3; ++axis)
                {
                    float sign = side == 0 ? -1 : 1;
                    Vector3 n = axis == 0 ? new(sign, 0, 0) : axis == 1 ? new(0, sign, 0) : new(0, 0, sign);
                    int slot = side * 3 + axis;
                    planes.Add(new(n, sign * A(side == 0 ? b.Mins : b.Maxs, axis),
                        (uint)b.AxialCFlags[slot], (uint)b.AxialSFlags[slot]));
                }
            for (int j = 0; j < b.NumSides; ++j)
            {
                var s = clip.Sides[b.FirstSide + j]; var plane = clip.Planes[s.Plane];
                planes.Add(new(plane.Normal, plane.Dist, (uint)s.CFlags, (uint)s.SFlags));
            }
            brushes[i] = new(b.Mins, b.Maxs, (CollisionObjectTypes)0, (uint)b.Contents,
                (uint)i, Array.AsReadOnly(planes.ToArray()));
        }
        ValidateHierarchy();
        var associations = new Dictionary<int, HashSet<int>>();
        foreach (var leaf in clip.Leafs)
            for (int i = 0; i < leaf.CollAabbCount; ++i)
            {
                var root = clip.AabbTrees[leaf.FirstCollAabbIndex + i];
                void Visit(int index)
                {
                    var t = clip.AabbTrees[index];
                    if (t.ChildCount == 0)
                    {
                        if (!associations.TryGetValue(t.U, out var material)) associations[t.U] = material = [];
                        material.Add(root.MaterialIndex);
                    }
                    else for (int j = 0; j < t.ChildCount; ++j) Visit(t.U + j);
                }
                Visit(leaf.FirstCollAabbIndex + i);
            }
        SharedMaterialPartitions = associations.Count(a => a.Value.Count > 1);
    }
    internal static T6FxCollisionWorld Capture(World world, T6LiveSession session)
    {
        var data = world.GetProviderQueryData(T6ClipMap.Key)
            ?? throw new InvalidDataException("FX CM requires the authored t6.clipmap hierarchy.");
        if (data.FormatVersion != T6ClipMap.FormatVersion) throw new InvalidDataException("FX CM clipmap version mismatch.");
        var zone = session.Database.LevelZone ?? throw new InvalidDataException("FX CM has no loaded level.");
        var entries = zone.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).ToArray();
        if (entries.Length == 0) throw new InvalidDataException("FX CM has no authored clipmap asset.");
        uint header = entries[0].Header;
        int count = zone.I32(header + L.clipMap_t.triCount);
        uint table = zone.U32(header + L.clipMap_t.triEdgeIsWalkable);
        if (count < 0 || (count != 0 && table == 0)) throw new InvalidDataException("FX CM edge table is invalid.");
        var capture = new T6FxCollisionWorld(data.Data, count == 0 ? [] : zone.Bytes(table, checked((count * 3 + 7) / 8)));
        if (capture.TriangleCount != count) { capture.Dispose(); throw new InvalidDataException("FX CM provider hierarchy does not match the loaded source map."); }
        return capture;
    }
    void ValidateHierarchy()
    {
        var c = clip!;
        static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
        if (c.Nodes.Length == 0 || c.Leafs.Length == 0 || c.Planes.Any(p => !Finite(p.Normal) || !float.IsFinite(p.Dist)) ||
            c.Verts.Any(p => !Finite(p)) || c.Brushes.Any(b => !Finite(b.Mins) || !Finite(b.Maxs)) ||
            c.Leafs.Any(l => !Finite(l.Mins) || !Finite(l.Maxs)) || c.AabbTrees.Any(t => !Finite(t.Origin) || !Finite(t.HalfSize)))
            throw new InvalidDataException("FX CM hierarchy is empty or contains nonfinite geometry.");
        static void Acyclic(int count, Action<int, Action<int>> children)
        {
            var color = new byte[count];
            void Visit(int i)
            {
                if ((uint)i >= (uint)count || color[i] == 1) throw new InvalidDataException("FX CM hierarchy is cyclic or out of range.");
                if (color[i] == 2) return;
                color[i] = 1; children(i, Visit); color[i] = 2;
            }
            for (int i = 0; i < count; ++i) Visit(i);
        }
        Acyclic(c.Nodes.Length, (i, visit) => { var n = c.Nodes[i]; if (n.Child0 >= 0) visit(n.Child0); if (n.Child1 >= 0) visit(n.Child1); });
        Acyclic(c.AabbTrees.Length, (i, visit) => { var n = c.AabbTrees[i]; for (int j = 0; j < n.ChildCount; ++j) visit(n.U + j); });
        var reached = new HashSet<int>();
        void BrushNode(int index)
        {
            if (!reached.Add(index)) return;
            var n = c.LeafBrushNodes[index];
            if (n.LeafBrushCount > 0) return;
            if (n.Axis > 2 || n.ChildOffset0 == 0 || n.ChildOffset1 == 0)
                throw new InvalidDataException("FX CM leaf-brush split is invalid.");
            if (n.LeafBrushCount < 0) BrushNode(index + 1);
            BrushNode(index + n.ChildOffset0); BrushNode(index + n.ChildOffset1);
        }
        foreach (var leaf in c.Leafs) if (leaf.LeafBrushNode != 0) BrushNode(leaf.LeafBrushNode);
    }
    static float A(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    static float A(Vector4 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    sealed class Work
    {
        internal Vector3 Start, End, Size, Bounds0, Bounds1;
        internal float Radius, OffsetZ, BoundingRadius;
        internal bool IsPoint, Stationary, AxialCullOnly;
        internal uint Contents;
        internal T6CmTrace.Result Hit = new(1, Vector3.Zero, 0, 0, false, false, false, uint.MaxValue, uint.MaxValue);
        internal readonly HashSet<int> VisitedPartitions = [];
    }
    internal T6FxCollision.Trace Trace(T6FxCollision.Query query)
    {
        var hit = TraceResult(query); return new(hit.Fraction, hit.Normal, hit.StartSolid, hit.AllSolid);
    }
    internal T6CmTrace.Result TraceResult(T6FxCollision.Query query)
    {
        ObjectDisposedException.ThrowIf(clip is null, this);
        if (query.ContextMask != 0x811) throw new NotSupportedException("FX CM context is not model0/nprims0.");
        static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
        if (!Finite(query.Start) || !Finite(query.End) || !Finite(query.Mins) || !Finite(query.Maxs) ||
            query.Mins.X > query.Maxs.X || query.Mins.Y > query.Maxs.Y || query.Mins.Z > query.Maxs.Z)
            throw new InvalidDataException("FX CM bounds or endpoints are invalid.");
        Vector3 center = (query.Mins + query.Maxs) * .5f, size = query.Maxs - center;
        float radius = MathF.Min(size.X, size.Z), offset = size.Z - radius;
        var w = new Work { Start = query.Start + center, End = query.End + center, Size = size,
            Radius = radius, OffsetZ = offset, BoundingRadius = MathF.Sqrt(size.Y * size.Y + size.X * size.X + size.Z * size.Z), Contents = query.ContentsMask,
            Stationary = query.Start == query.End, IsPoint = size.X + size.Y + size.Z == 0 };
        Vector3 lo = Vector3.Min(w.Start, w.End), hi = Vector3.Max(w.Start, w.End);
        w.Bounds0 = new(lo.X-radius, lo.Y-radius, (lo.Z-offset)-radius);
        w.Bounds1 = new(hi.X+radius, hi.Y+radius, (hi.Z+offset)+radius);
        Vector3 extent = w.Bounds1 - w.Bounds0;
        // Actual t6mp0055681e literal c77c9c is16.0f; this is a CM traversal heuristic.
        w.AxialCullOnly = extent.Y * extent.X * extent.Z < size.Y * size.X * size.Z * 16f * MathF.Sqrt((w.End.X-w.Start.X)*(w.End.X-w.Start.X) + (w.End.Y-w.Start.Y)*(w.End.Y-w.Start.Y) + (w.End.Z-w.Start.Z)*(w.End.Z-w.Start.Z));
        if (w.Stationary)
        {
            w.IsPoint = false;
            var leafs = new List<int>();
            BoxLeafnums(0, w.Start - size - Vector3.One, w.Start + size + Vector3.One, leafs);
            foreach (int leaf in leafs) { Leaf(w, leaf); if (w.Hit.AllSolid) break; }
        }
        else Tree(w, 0, new(w.Start, 0), new(w.End, 1));
        if (!w.Hit.Walkable && !w.Hit.StartSolid && w.Hit.Normal.Z >= .7f) w.Hit = w.Hit with { Walkable = true };
        return w.Hit;
    }
    // Source CM_PositionTest enumerates up to1024 BSP leaves, child0 then child1.
    // Reuse its plane-side arithmetic without constructing the unrelated GJK shape caches per particle.
    void BoxLeafnums(int index, Vector3 min, Vector3 max, List<int> leaves)
    {
        while (index >= 0)
        {
            var node = clip!.Nodes[index];
            int side = T6CollisionMap.BoxOnPlaneSide(min, max, clip.Planes[node.Plane]);
            if (side == 1) index = node.Child0;
            else { if (side != 2) BoxLeafnums(node.Child0, min, max, leaves); index = node.Child1; }
        }
        if (leaves.Count < 0x400) leaves.Add(-1-index);
    }
    // Original00885b00 split fractions only select candidates; primitive kernels always receive the full segment.
    void Tree(Work w, int index, Vector4 p1, Vector4 p2)
    {
        while (index >= 0)
        {
            var n = clip!.Nodes[index]; var plane = clip.Planes[n.Plane];
            float d1, d2, offset;
            if (plane.Type < 3) { d1 = A(p1, plane.Type) - plane.Dist; d2 = A(p2, plane.Type) - plane.Dist; offset = A(w.Size, plane.Type) + .125f; }
            else
            {
                var v = plane.Normal;
                d1 = (v.X * p1.X + v.Y * p1.Y + v.Z * p1.Z) - plane.Dist;
                d2 = (p2.Y * v.Y + v.X * p2.X + p2.Z * v.Z) - plane.Dist;
                offset = (w.IsPoint ? 0 : w.BoundingRadius) + .125f;
            }
            float delta = d2 - d1;
            if ((delta >= 0 ? d1 : d2) >= offset) { index = n.Child0; continue; }
            if ((delta >= 0 ? d2 : d1) <= -offset) { index = n.Child1; continue; }
            if (w.Hit.Fraction <= p1.W) return;
            float abs = MathF.Abs(delta), near, far; int side;
            if (abs <= BitConverter.UInt32BitsToSingle(0x35000000)) { near = 0; far = 1; side = 0; }
            else { if (delta >= 0) d1 = -d1; near = (d1 - offset) * (1 / abs); far = (d1 + offset) * (1 / abs); side = delta < 0 ? 0 : 1; }
            if (1 - far < 0) far = 1;
            Tree(w, side == 0 ? n.Child0 : n.Child1, p1, (p2 - p1) * far + p1);
            if (near < 0) near = 0;
            p1 = (p2 - p1) * near + p1; index = side == 0 ? n.Child1 : n.Child0;
        }
        Leaf(w, -1 - index);
    }
    void Leaf(Work w, int index)
        => Leaf(w, clip!.Leafs[index]);
    void Leaf(Work w, T6ClipMap.Leaf leaf)
    {
        if (w.Stationary ? w.Hit.AllSolid : w.Hit.Fraction == 0) return;
        if (((uint)leaf.BrushContents & w.Contents) != 0 && LeafBounds(w, leaf))
            BrushNode(w, leaf.LeafBrushNode, new(w.Start, 0), new(w.End, w.Hit.Fraction));
        if ((w.Stationary ? w.Hit.AllSolid : w.Hit.Fraction == 0) || ((uint)leaf.TerrainContents & w.Contents) == 0) return;
        for (int i = 0; i < leaf.CollAabbCount; ++i)
        {
            int root = leaf.FirstCollAabbIndex + i; var material = clip.Materials[clip.AabbTrees[root].MaterialIndex];
            if (((uint)material.ContentFlags & w.Contents) == 0) continue;
            var before = w.Hit; Aabb(w, root);
            if (w.Hit.Fraction < before.Fraction)
                w.Hit = w.Hit with { SurfaceFlags = (uint)material.SurfaceFlags, Contents = (uint)material.ContentFlags };
            else w.Hit = w.Hit with { SurfaceFlags = before.SurfaceFlags, Contents = before.Contents };
            if (w.Hit.Fraction == 0) return;
        }
    }
    static bool LeafBounds(Work w, T6ClipMap.Leaf leaf)
    {
        if (w.Stationary)
        {
            var mn = w.Bounds0; var mx = w.Bounds1;
            return mn.X < leaf.Maxs.X && mn.Y < leaf.Maxs.Y && mn.Z < leaf.Maxs.Z &&
                leaf.Mins.X < mx.X && leaf.Mins.Y < mx.Y && leaf.Mins.Z < mx.Z;
        }
        // Actual0046a440: signed axial tests, reciprocal start-end, strict entry/exit rejection.
        float enter = 0, leave = w.Hit.Fraction;
        for (int side = 0; side < 2; ++side)
        {
            float sign = side == 0 ? -1 : 1;
            Vector3 bound = side == 0 ? leaf.Mins - w.Size : leaf.Maxs + w.Size;
            for (int axis = 0; axis < 3; ++axis)
            {
                float start = A(w.Start, axis), end = A(w.End, axis);
                float d0 = (start - A(bound, axis)) * sign, d1 = (end - A(bound, axis)) * sign;
                float inverse = start - end == 0 ? 0 : 1 / (start - end);
                if (d0 <= 0)
                {
                    if (d1 > 0)
                    {
                        float fraction = d0 * inverse * sign;
                        if (fraction <= enter) return false;
                        if (fraction - leave < 0) leave = fraction;
                    }
                }
                else
                {
                    if (d1 > 0) return false;
                    float fraction = d0 * inverse * sign;
                    if (leave <= fraction) return false;
                    if (enter - fraction < 0) enter = fraction;
                }
            }
        }
        return true;
    }

    void BrushNode(Work w, int index, Vector4 p1, Vector4 p2)
    {
        while (true)
        {
            var n = clip!.LeafBrushNodes[index];
            if (((uint)n.Contents & w.Contents) == 0) return;
            if (n.LeafBrushCount > 0)
            {
                for (int i = 0; i < n.LeafBrushCount; ++i)
                {
                    var b = brushes[clip.LeafBrushes[n.FirstLeafBrush + i]];
                    if ((b.Contents & w.Contents) != 0) w.Hit = T6CmTrace.OrderedBrush(w.Start, w.End, w.Size,
                        w.Radius, w.OffsetZ, b, w.Hit, w.Stationary);
                    if (w.Stationary && w.Hit.AllSolid) return;
                }
                return;
            }
            if (n.LeafBrushCount < 0) { BrushNode(w, index + 1, p1, p2); if (w.Stationary && w.Hit.AllSolid) return; }
            int axis = n.Axis;
            if (w.Stationary)
            {
                float min = A(w.Bounds0, axis), max = A(w.Bounds1, axis);
                if (min <= n.Dist)
                {
                    if (n.Dist <= max) { BrushNode(w, index + n.ChildOffset0, p1, p2); if (w.Hit.AllSolid) return; }
                    index += n.ChildOffset1;
                }
                else index += n.ChildOffset0;
                continue;
            }
            float d1 = A(p1, axis) - n.Dist, d2 = A(p2, axis) - n.Dist;
            float offset = A(w.Size, axis) + .125f - n.Range, delta = d2 - d1;
            float minD = delta < 0 ? d2 : d1, maxD = delta >= 0 ? d2 : d1;
            if (minD >= offset) { if (maxD <= -offset) return; index += n.ChildOffset0; continue; }
            if (maxD <= -offset) { index += n.ChildOffset1; continue; }
            if (w.Hit.Fraction <= p1.W) return;
            float abs = MathF.Abs(delta), near, far; int side;
            if (abs <= BitConverter.UInt32BitsToSingle(0x35000000)) { near = 0; far = 1; side = 0; }
            else { if (delta >= 0) d1 = -d1; near = (d1 - offset) * (1 / abs); far = (d1 + offset) * (1 / abs); side = delta < 0 ? 0 : 1; }
            if (1 - far < 0) far = 1;
            BrushNode(w, index + (side == 0 ? n.ChildOffset0 : n.ChildOffset1), p1, (p2 - p1) * far + p1);
            if (near < 0) near = 0;
            p1 = (p2 - p1) * near + p1; index += side == 0 ? n.ChildOffset1 : n.ChildOffset0;
        }
    }
    void Aabb(Work w, int root)
    {
        if (!AabbRootOverlap(w, root)) return;
        var pending = new Stack<int>(); pending.Push(root);
        while (pending.Count > 0)
        {
            int index = pending.Pop(); var tree = clip!.AabbTrees[index];
            if (tree.ChildCount != 0)
            {
                for (int i = tree.ChildCount - 1; i >= 0; --i)
                    if (AabbChildOverlap(w, tree.U + i)) pending.Push(tree.U + i);
                continue;
            }
            if (!w.VisitedPartitions.Add(tree.U)) continue;
            var p = clip.Partitions[tree.U];
            for (int i = 0; i < p.TriCount; ++i)
            {
                int tri = p.FirstTri + i, first = tri * 3; byte mask = 0;
                for (int e = 0; e < 3; ++e) { int bit = tri * 3 + e; if ((edgeBits[bit >> 3] & (1 << (bit & 7))) != 0) mask |= (byte)(1 << e); }
                var t = new CollisionQueryTriangle(clip.Verts[clip.TriIndices[first]], clip.Verts[clip.TriIndices[first + 1]],
                    clip.Verts[clip.TriIndices[first + 2]], (CollisionObjectTypes)0, 0, 0, (uint)tree.U, (uint)tri,
                    T6WorldCollision.GenericEdgeFlags(mask));
                w.Hit = T6CmTrace.OrderedTriangle(w.Start, w.End, w.Radius, w.OffsetZ, t, w.Hit, w.IsPoint, w.Stationary);
                if (w.Stationary && w.Hit.StartSolid) return;
            }
        }
    }
    public void Dispose() => clip = null;
}
