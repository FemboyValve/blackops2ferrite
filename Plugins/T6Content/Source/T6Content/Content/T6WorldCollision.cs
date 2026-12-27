using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Collision of the world model (spec §4), gathered the way CM_Trace (0x00658dc0) reaches it for model 0:
/// CM_TraceThroughTree walks clipMap_t.nodes to cLeaf_s; CM_TraceThroughLeaf tests the leaf's brushes through the
/// cLeafBrushNode tree (CM_TraceThroughLeafBrushNode_r 0x00657460) and its terrain through collision aabb trees
/// (CM_TraceThroughAabbTree_r 0x006553b0 -> partitions -> triangle soup). Brush submodels (cmodels[n], n &gt; 0) are
/// entity collision and are not part of the world. Every contents class is gathered (a trace's mask selects them);
/// the provider publishes each surface with its retail contents and surface flags.
/// <para>
/// Brushes are published as convex hulls of cbrush_t.verts/numverts: player movement (PM_playerTrace 0x00846d50 ->
/// gjk_player_trace 0x00853d20) collides against gjk_brush_t built from them. Each hull face carries the surface flags
/// a trace hitting it straight on reports (CM_TraceThroughBrush's lead plane, server 0x006570a0), and the hull carries
/// the flags the player trace reports for the brush as a whole (get_material_from_brush, t6mp 0x0051fdf0).
/// </para>
/// </summary>
internal static class T6WorldCollision
{
    /// <summary>A trace mask of every contents bit: the leaf and brush-node gates admit any non-empty contents.</summary>
    const int AllContents = -1;
    /// <summary>Triangles whose unnormalised normal is this short are dropped (Ferrite rejects degenerate ones).</summary>
    const double DegenerateNormalLength = 1e-6;
    /// <summary>Distance from a hull face plane within which a brush vertex lies on that face.</summary>
    const double HullPlaneEpsilon = 0.01;
    /// <summary>A hull face lies on a brush plane when its normal is within this cosine and its points within
    /// <see cref="FacePlaneDistance"/> of the plane (statistics only).</summary>
    const double FacePlaneCosine = 0.9999;
    const double FacePlaneDistance = 0.05;
    /// <summary>How far outside a face the perpendicular probe trace of <see cref="FaceSurfaceFlags"/> starts.</summary>
    const double RayStandOff = 1024;

    public static void Add(LoadedZone zone, uint clipMap, T6World world, T6WorldStats stats)
    {
        uint info = clipMap + L.clipMap_t.info;
        var leafs = WorldLeafs(zone, clipMap);
        stats.CollisionLeafsReached = leafs.Count;

        var brushes = new SortedSet<int>();
        var partitions = new SortedDictionary<int, (int Contents, int SurfaceFlags)>();
        uint leafArray = zone.U32(clipMap + L.clipMap_t.leafs);
        uint trees = zone.U32(clipMap + L.clipMap_t.aabbTrees);
        int treeCount = zone.I32(clipMap + L.clipMap_t.aabbTreeCount);
        uint materials = zone.U32(info + L.ClipInfo.materials);
        int materialCount = zone.I32(info + L.ClipInfo.numMaterials);
        var visitedBrushNodes = new HashSet<int>();
        foreach (int leafIndex in leafs)
        {
            uint leaf = leafArray + (uint)leafIndex * L.cLeaf_s.Size;
            if ((zone.I32(leaf + L.cLeaf_s.brushContents) & AllContents) != 0)
                CollectLeafBrushes(zone, info, zone.I32(leaf + L.cLeaf_s.leafBrushNode), visitedBrushNodes, brushes);
            if ((zone.I32(leaf + L.cLeaf_s.terrainContents) & AllContents) == 0)
                continue;
            int first = zone.U16(leaf + L.cLeaf_s.firstCollAabbIndex);
            int count = zone.U16(leaf + L.cLeaf_s.collAabbCount);
            for (int r = first; r < first + count; ++r)
            {
                if (r >= treeCount)
                    throw new InvalidDataException($"leaf {leafIndex}: aabb tree {r} >= {treeCount}");
                uint root = trees + (uint)r * L.CollisionAabbTree.Size;
                int materialIndex = zone.U16(root + L.CollisionAabbTree.materialIndex);
                if (materialIndex >= materialCount)
                    throw new InvalidDataException($"aabb tree {r}: material {materialIndex} >= {materialCount}");
                // The root's ClipMaterial gates the whole tree and gives the hit contents and surface flags
                // (CM_TraceThroughLeaf; the GJK path reads the same material, phys_gjk_collision_detection).
                uint material = materials + (uint)materialIndex * L.ClipMaterial.Size;
                int contents = zone.I32(material + L.ClipMaterial.contentFlags);
                int surfaceFlags = zone.I32(material + L.ClipMaterial.surfaceFlags);
                if ((contents & AllContents) != 0)
                    CollectTreePartitions(zone, trees, treeCount, r, (contents, surfaceFlags), partitions);
            }
        }

        AddPartitionTriangles(zone, clipMap, partitions, world, stats);
        int caulk = CaulkSurfaceFlags(zone, info);
        AddBrushHulls(zone, info, brushes, caulk, world, stats);
        world.ClipMapQueryData = T6ClipMapBlob.Build(zone, clipMap, caulk);
    }

    /// <summary>Leafs reached from node 0 (CM_TraceThroughTree: child &lt; 0 is leaf -(child + 1)).</summary>
    static SortedSet<int> WorldLeafs(LoadedZone zone, uint clipMap)
    {
        int nodeCount = zone.I32(clipMap + L.clipMap_t.numNodes);
        int leafCount = zone.I32(clipMap + L.clipMap_t.numLeafs);
        uint nodes = zone.U32(clipMap + L.clipMap_t.nodes);
        if (nodeCount <= 0 || nodes == 0)
            throw new InvalidDataException("clipMap has no BSP nodes");
        var leafs = new SortedSet<int>();
        var stack = new Stack<int>();
        stack.Push(0);
        while (stack.Count > 0)
        {
            int index = stack.Pop();
            if (index < 0)
            {
                int leaf = -(index + 1);
                if (leaf >= leafCount)
                    throw new InvalidDataException($"BSP leaf {leaf} >= {leafCount}");
                leafs.Add(leaf);
                continue;
            }
            if (index >= nodeCount)
                throw new InvalidDataException($"BSP node {index} >= {nodeCount}");
            uint node = nodes + (uint)index * L.cNode_t.Size;
            stack.Push(zone.I16(node + L.cNode_t.children));
            stack.Push(zone.I16(node + L.cNode_t.children + 2));
        }
        return leafs;
    }

    /// <summary>
    /// CM_TraceThroughLeafBrushNode_r's reach: a node whose contents miss the mask is skipped; leafBrushCount &gt; 0
    /// is a leaf listing brushes; &lt; 0 also descends into node + 1; a split node continues at node + childOffset[k].
    /// </summary>
    static void CollectLeafBrushes(LoadedZone zone, uint info, int rootNode, HashSet<int> visited, SortedSet<int> brushes)
    {
        uint nodes = zone.U32(info + L.ClipInfo.leafbrushNodes);
        int nodeCount = zone.I32(info + L.ClipInfo.leafbrushNodesCount);
        uint brushArray = zone.U32(info + L.ClipInfo.brushes);
        int brushCount = zone.U16(info + L.ClipInfo.numBrushes);
        var stack = new Stack<int>();
        stack.Push(rootNode);
        while (stack.Count > 0)
        {
            int index = stack.Pop();
            if (index < 0 || index >= nodeCount)
                throw new InvalidDataException($"leaf brush node {index} outside [0, {nodeCount})");
            if (!visited.Add(index))
                continue;
            uint node = nodes + (uint)index * L.cLeafBrushNode_s.Size;
            if ((zone.I32(node + L.cLeafBrushNode_s.contents) & AllContents) == 0)
                continue;
            int leafBrushCount = zone.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            uint data = node + L.cLeafBrushNode_s.data;
            if (leafBrushCount > 0)
            {
                uint list = zone.U32(data + L.cLeafBrushNodeLeaf_t.brushes);
                for (int i = 0; i < leafBrushCount; ++i)
                {
                    int brush = zone.U16(list + (uint)i * 2);
                    if (brush >= brushCount)
                        throw new InvalidDataException($"leaf brush node {index}: brush {brush} >= {brushCount}");
                    if ((zone.I32(brushArray + (uint)brush * L.cbrush_t.Size + L.cbrush_t.contents) & AllContents) != 0)
                        brushes.Add(brush);
                }
                continue;
            }
            if (leafBrushCount < 0)
                stack.Push(index + 1);
            uint childOffsets = data + L.cLeafBrushNodeChildren_t.childOffset;
            stack.Push(index + zone.U16(childOffsets));
            stack.Push(index + zone.U16(childOffsets + 2));
        }
    }

    /// <summary>aabbTrees: childCount == 0 is a leaf whose u is a partition index, else children [u, u + childCount).
    /// A partition keeps the material of the first tree that reaches it.</summary>
    static void CollectTreePartitions(LoadedZone zone, uint trees, int treeCount, int root,
        (int Contents, int SurfaceFlags) material, SortedDictionary<int, (int Contents, int SurfaceFlags)> partitions)
    {
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            int index = stack.Pop();
            uint tree = trees + (uint)index * L.CollisionAabbTree.Size;
            int childCount = zone.U16(tree + L.CollisionAabbTree.childCount);
            int u = zone.I32(tree + L.CollisionAabbTree.u);
            if (childCount == 0)
            {
                partitions.TryAdd(u, material);
                continue;
            }
            if (u < 0 || u + childCount > treeCount)
                throw new InvalidDataException($"aabb tree {index}: children [{u}, {u + childCount}) outside {treeCount}");
            for (int c = 0; c < childCount; ++c)
                stack.Push(u + c);
        }
    }

    /// <summary>
    /// Partition triangles [firstTri, firstTri + triCount): triIndices u16 triples absolute into clipMap.verts
    /// (CM_TraceThroughPartition 0x00655880), in their stored order, with their tree material's contents and flags.
    /// </summary>
    static void AddPartitionTriangles(LoadedZone zone, uint clipMap,
        SortedDictionary<int, (int Contents, int SurfaceFlags)> partitions, T6World world, T6WorldStats stats)
    {
        int partitionCount = zone.I32(clipMap + L.clipMap_t.partitionCount);
        uint partitionArray = zone.U32(clipMap + L.clipMap_t.partitions);
        int triCount = zone.I32(clipMap + L.clipMap_t.triCount);
        uint triIndices = zone.U32(clipMap + L.clipMap_t.triIndices);
        uint triEdgeIsWalkable = zone.U32(clipMap + L.clipMap_t.triEdgeIsWalkable);
        int vertCount = zone.I32(clipMap + L.clipMap_t.vertCount);
        uint verts = zone.U32(clipMap + L.clipMap_t.verts);
        if (triCount > 0 && triEdgeIsWalkable == 0)
            throw new InvalidDataException("clipMap is missing triEdgeIsWalkable");
        ReadOnlySpan<byte> edgeBits = triCount > 0
            ? zone.Bytes(triEdgeIsWalkable, checked((triCount * 3 + 7) / 8))
            : ReadOnlySpan<byte>.Empty;
        foreach (var (index, material) in partitions)
        {
            if (index < 0 || index >= partitionCount)
                throw new InvalidDataException($"partition {index} >= {partitionCount}");
            uint partition = partitionArray + (uint)index * L.CollisionPartition.Size;
            int count = zone.U8(partition + L.CollisionPartition.triCount);
            int first = zone.I32(partition + L.CollisionPartition.firstTri);
            if (first < 0 || first + count > triCount)
                throw new InvalidDataException($"partition {index}: triangles [{first}, {first + count}) outside {triCount}");
            ++stats.CollisionPartitions;
            for (int t = first; t < first + count; ++t)
            {
                var corner = new Vector3[3];
                for (int k = 0; k < 3; ++k)
                {
                    int vertex = zone.U16(triIndices + (uint)(t * 3 + k) * 2);
                    if (vertex >= vertCount)
                        throw new InvalidDataException($"collision triangle {t}: vertex {vertex} >= {vertCount}");
                    corner[k] = T6WorldGeometry.Vec3(zone, verts + (uint)vertex * 12);
                }
                if (IsDegenerate(corner[0], corner[1], corner[2]))
                {
                    ++stats.CollisionTerrainDegenerate;
                    continue;
                }
                byte edgeMask = EdgeWalkableMask(edgeBits, t);
                stats.CollisionTerrainWalkableEdges += System.Numerics.BitOperations.PopCount((uint)edgeMask);
                world.Collision.Add(new T6CollisionTriangle(corner[0], corner[1], corner[2], (uint)material.Contents,
                    (uint)material.SurfaceFlags, index, t, edgeMask));
                ++stats.CollisionTerrainTriangles;
            }
        }
    }

    // CM_IsEdgeWalkable/CM_TraceSphereThroughTriangle use bit (triangle * 3 + edge).
    // Retail edge 0 is B-C, edge 1 is C-A, edge 2 is A-B (source_part30.cpp:2056,2073,2106).
    internal static byte EdgeWalkableMask(ReadOnlySpan<byte> edgeBits, int triangleIndex)
    {
        if (triangleIndex < 0 || checked(triangleIndex * 3 + 2) >> 3 >= edgeBits.Length)
            throw new ArgumentOutOfRangeException(nameof(triangleIndex));
        byte mask = 0;
        for (int edge = 0; edge < 3; ++edge)
        {
            int bit = triangleIndex * 3 + edge;
            if ((edgeBits[bit >> 3] & (1 << (bit & 7))) != 0)
                mask |= (byte)(1 << edge);
        }
        return mask;
    }

    // CM: bit 0 B-C, bit 1 C-A, bit 2 A-B. Neutral WJ01/COL7: A-B, B-C, C-A.
    internal static byte GenericEdgeFlags(byte cmEdgeMask) => (byte)(
        ((cmEdgeMask & 0b100) >> 2) |
        ((cmEdgeMask & 0b001) << 1) |
        ((cmEdgeMask & 0b010) << 1));

    /// <summary>
    /// s_caulk_sflags as get_material_from_brush (t6mp 0x0051fdf0) initialises it: the surfaceFlags of the first
    /// ClipMaterial named exactly "caulk", else 0x7ffffffe.
    /// </summary>
    internal static int CaulkSurfaceFlags(LoadedZone zone, uint info)
    {
        uint materials = zone.U32(info + L.ClipInfo.materials);
        int materialCount = zone.I32(info + L.ClipInfo.numMaterials);
        for (int i = 0; i < materialCount; ++i)
        {
            uint material = materials + (uint)i * L.ClipMaterial.Size;
            if (zone.String(zone.U32(material + L.ClipMaterial.name)) == "caulk")
                return zone.I32(material + L.ClipMaterial.surfaceFlags);
        }
        return 0x7ffffffe;
    }

    // ===== t6mp 0051fdf0: get_material_from_brush (server 007445b0) =====
    /// <summary>
    /// The surface flags the player (GJK) trace reports for a brush: its top face (axial_sflags[1][2]) unless that is
    /// caulk; then the non-caulk side whose plane normal points most upward (from -10); then the first non-caulk axial
    /// face in [i][j] order; else caulk.
    /// </summary>
    internal static int MaterialFromBrush(LoadedZone zone, uint brush, int caulk)
    {
        int result = zone.I32(brush + L.cbrush_t.axial_sflags + (1 * 3 + 2) * 4);
        if (result != caulk)
            return result;
        result = 0x7fffffff;
        float best = -10.0f;
        uint sideCount = zone.U32(brush + L.cbrush_t.numsides);
        uint sides = zone.U32(brush + L.cbrush_t.sides);
        if (sideCount != 0)
        {
            for (uint i = 0; i < sideCount; ++i)
            {
                uint side = sides + i * L.cbrushside_t.Size;
                int sflags = zone.I32(side + L.cbrushside_t.sflags);
                if (sflags == caulk)
                    continue;
                uint plane = zone.U32(side + L.cbrushside_t.plane);
                Vector3 normal = T6WorldGeometry.Vec3(zone, plane + L.cplane_s.normal);
                // Retail computes (normal.y + normal.x) * 0 + normal.z.
                float z = (normal.Y + normal.X) * 0.0f + normal.Z;
                if (best < z)
                {
                    result = sflags;
                    best = z;
                }
            }
            if (result != 0x7fffffff)
                return result;
        }
        for (int i = 0; i < 2; ++i)
            for (int j = 0; j < 3; ++j)
            {
                int sflags = zone.I32(brush + L.cbrush_t.axial_sflags + (uint)(i * 3 + j) * 4);
                if (sflags != caulk)
                    return sflags;
            }
        return caulk;
    }

    /// <summary>
    /// A brush's shape is the convex hull of cbrush_t.verts[0 .. numverts) (gjk_brush_t, created from brush->verts and
    /// brush->numverts in phys_colgeom; spec §4). Its faces are the hull's; each takes the lead plane's surface flags
    /// (<see cref="FaceSurfaceFlags"/>). Hull faces are wound counter-clockwise about their outward
    /// normal. A brush whose vertices do not bound a volume (flat, fewer than four faces) is published as its faces'
    /// triangles instead, with the triangle soup's facing, where (v2 - v0) x (v1 - v0) is the blocking side
    /// (CM_TracePointThroughTriangle 0x00653400).
    /// </summary>
    static void AddBrushHulls(LoadedZone zone, uint info, SortedSet<int> brushes, int caulk, T6World world,
        T6WorldStats stats)
    {
        uint brushArray = zone.U32(info + L.ClipInfo.brushes);
        foreach (int index in brushes)
        {
            uint brush = brushArray + (uint)index * L.cbrush_t.Size;
            uint contents = zone.U32(brush + L.cbrush_t.contents);
            world.CmBrushes.Add(ReadCmBrush(zone, brush, index, contents));
            uint count = zone.U32(brush + L.cbrush_t.numverts);
            uint verts = zone.U32(brush + L.cbrush_t.verts);
            if (count != 0 && verts == 0)
                throw new InvalidDataException($"brush {index}: {count} verts but no vertex array");
            var points = new Vector3D[count];
            for (uint v = 0; v < count; ++v)
            {
                Vector3 p = T6WorldGeometry.Vec3(zone, verts + v * 12);
                points[v] = new Vector3D(p.X, p.Y, p.Z);
            }

            ++stats.CollisionBrushes;
            if (count == 0)
            {
                // gjk_brush_t::calc_aabb/support (0x00739480/0x00738fe0) read verts[0] unconditionally; what retail
                // player movement does with a vertex-less brush is not established, so it contributes nothing.
                ++stats.CollisionBrushesWithoutVerts;
                continue;
            }
            uint brushSurfaceFlags = (uint)MaterialFromBrush(zone, brush, caulk);
            var used = new bool[points.Length];
            var faces = new List<T6CollisionHullFace>();
            foreach (var face in HullFaces(points))
            {
                foreach (int i in face)
                    used[i] = true;
                var polygon = face.Select(i => points[i]).ToArray();
                uint faceFlags = FaceSurfaceFlags(zone, brush, polygon, out bool onLeadPlane);
                if (!onLeadPlane)
                    ++stats.CollisionHullFacesWithoutPlane;
                faces.Add(new T6CollisionHullFace(polygon.Select(p => p.ToVector3()).ToArray(), faceFlags));
            }
            stats.CollisionBrushVerts += points.Length;
            stats.CollisionBrushVertsNotOnHull += used.Count(u => !u);
            if (faces.Count == 0)
            {
                ++stats.CollisionBrushesEmpty;
                continue;
            }
            bool volume = faces.Count >= 4 && points.Length >= 4 && faces.Any(f =>
                Vector3.Dot(Normal(f.Points), Normal(faces[0].Points)) < 1 - 1e-4f);
            if (volume)
            {
                world.CollisionHulls.Add(new T6CollisionHull(index, points.Select(p => p.ToVector3()).ToArray(),
                    contents, brushSurfaceFlags, faces));
                ++stats.CollisionBrushHulls;
                stats.CollisionHullFaces += faces.Count;
                continue;
            }
            // A flat brush: its polygon (once per side) as triangles.
            ++stats.CollisionBrushesFlat;
            bool any = false;
            foreach (var face in faces)
            {
                for (int i = 1; i + 1 < face.Points.Length; ++i)
                {
                    Vector3 a = face.Points[0], b = face.Points[i + 1], c = face.Points[i];
                    if (IsDegenerate(a, b, c))
                    {
                        ++stats.CollisionBrushDegenerate;
                        continue;
                    }
                    world.Collision.Add(new T6CollisionTriangle(a, b, c, contents, face.SurfaceFlags));
                    ++stats.CollisionBrushTriangles;
                    any = true;
                }
            }
            if (!any)
                ++stats.CollisionBrushesEmpty;
        }
    }

    static T6CmBrush ReadCmBrush(LoadedZone zone, uint brush, int index, uint contents)
    {
        Vector3 mins = T6WorldGeometry.Vec3(zone, brush + L.cbrush_t.mins);
        Vector3 maxs = T6WorldGeometry.Vec3(zone, brush + L.cbrush_t.maxs);
        var axial = new T6CmBrushPlane[6];
        for (int side = 0; side < 2; ++side)
        {
            for (int axis = 0; axis < 3; ++axis)
            {
                float sign = side == 0 ? -1f : 1f;
                Vector3 normal = axis switch
                {
                    0 => new(sign, 0, 0),
                    1 => new(0, sign, 0),
                    _ => new(0, 0, sign)
                };
                int slot = side * 3 + axis;
                float bound = axis switch
                {
                    0 => side == 0 ? mins.X : maxs.X,
                    1 => side == 0 ? mins.Y : maxs.Y,
                    _ => side == 0 ? mins.Z : maxs.Z
                };
                axial[slot] = new(normal, sign * bound,
                    zone.U32(brush + L.cbrush_t.axial_cflags + (uint)slot * 4),
                    zone.U32(brush + L.cbrush_t.axial_sflags + (uint)slot * 4));
            }
        }
        uint count = zone.U32(brush + L.cbrush_t.numsides);
        uint sides = zone.U32(brush + L.cbrush_t.sides);
        if (count != 0 && sides == 0)
            throw new InvalidDataException($"brush {index}: {count} side planes but no side array");
        var planes = new T6CmBrushPlane[checked((int)count)];
        for (int i = 0; i < planes.Length; ++i)
        {
            uint side = sides + (uint)i * L.cbrushside_t.Size;
            uint plane = zone.U32(side + L.cbrushside_t.plane);
            if (plane == 0)
                throw new InvalidDataException($"brush {index}: side {i} has no plane");
            planes[i] = new(T6WorldGeometry.Vec3(zone, plane + L.cplane_s.normal),
                zone.F32(plane + L.cplane_s.dist),
                zone.U32(side + L.cbrushside_t.cflags),
                zone.U32(side + L.cbrushside_t.sflags));
        }
        return new(index, mins, maxs, contents, axial, planes);
    }

    /// <summary>
    /// The surface flags CM_TraceThroughBrush (server 0x006570a0) reports for a trace that hits a hull face straight on
    /// (along its inward normal, through its centroid): the lead plane's. The brush's planes are the six axial ones,
    /// tested first in retail order (i = 0 mins then i = 1 maxs, each over axis j, with axial_sflags[i][j]), then
    /// sides[0..numsides) with their own sflags; the lead plane is the one whose crossing the trace enters last, and an
    /// equal enter fraction keeps the earlier plane. For a face lying on a brush plane that plane is the lead;
    /// <paramref name="onLeadPlane"/> is false when the lead plane does not hold the face (the brush's planes and its
    /// vertex hull differ there, e.g. a chamfer that sides[] does not list).
    /// </summary>
    static uint FaceSurfaceFlags(LoadedZone zone, uint brush, Vector3D[] polygon, out bool onLeadPlane)
    {
        Vector3D normal = Vector3D.Normalize(NewellNormal(polygon));
        var centroid = new Vector3D(0, 0, 0);
        foreach (var p in polygon)
            centroid += p;
        centroid /= polygon.Length;
        Vector3D start = centroid + normal * RayStandOff;
        Vector3D dir = normal * (-2 * RayStandOff);
        double lead = double.NegativeInfinity;
        uint flags = 0;
        Vector3D leadNormal = default;
        double leadDistance = 0;
        void Consider(Vector3D planeNormal, double distance, uint planeFlags)
        {
            double along = Vector3D.Dot(planeNormal, dir);
            if (along >= 0)
                return;
            double enter = (Vector3D.Dot(planeNormal, start) - distance) / -along;
            if (enter > lead)
            {
                lead = enter;
                flags = planeFlags;
                leadNormal = planeNormal;
                leadDistance = distance;
            }
        }
        for (int i = 0; i < 2; ++i)
            for (int j = 0; j < 3; ++j)
            {
                float bound = zone.F32(brush + (uint)(i == 0 ? L.cbrush_t.mins : L.cbrush_t.maxs) + (uint)j * 4);
                double sign = i == 0 ? -1 : 1;
                var axis = new Vector3D(j == 0 ? sign : 0, j == 1 ? sign : 0, j == 2 ? sign : 0);
                Consider(axis, sign * bound, zone.U32(brush + L.cbrush_t.axial_sflags + (uint)(i * 3 + j) * 4));
            }
        uint sideCount = zone.U32(brush + L.cbrush_t.numsides);
        uint sides = zone.U32(brush + L.cbrush_t.sides);
        for (uint k = 0; k < sideCount; ++k)
        {
            uint side = sides + k * L.cbrushside_t.Size;
            uint plane = zone.U32(side + L.cbrushside_t.plane);
            Vector3 planeNormal = T6WorldGeometry.Vec3(zone, plane + L.cplane_s.normal);
            Consider(new Vector3D(planeNormal.X, planeNormal.Y, planeNormal.Z), zone.F32(plane + L.cplane_s.dist),
                zone.U32(side + L.cbrushside_t.sflags));
        }
        onLeadPlane = Vector3D.Dot(leadNormal, normal) >= FacePlaneCosine &&
            polygon.All(p => Math.Abs(Vector3D.Dot(leadNormal, p) - leadDistance) <= FacePlaneDistance);
        return flags;
    }

    static Vector3D NewellNormal(Vector3D[] polygon)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < polygon.Length; ++i)
        {
            Vector3D a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            x += (a.Y - b.Y) * (a.Z + b.Z);
            y += (a.Z - b.Z) * (a.X + b.X);
            z += (a.X - b.X) * (a.Y + b.Y);
        }
        return new Vector3D(x, y, z);
    }

    static Vector3 Normal(Vector3[] polygon)
    {
        Vector3D n = NewellNormal(polygon.Select(p => new Vector3D(p.X, p.Y, p.Z)).ToArray());
        return Vector3D.Normalize(n).ToVector3();
    }

    /// <summary>
    /// Faces of the convex hull of a small point set: every plane through three points with all points on one side
    /// is a face plane; its points, reduced to their 2D convex hull, give the face polygon, counter-clockwise about
    /// the outward normal. A flat point set yields its polygon once per side.
    /// </summary>
    static List<List<int>> HullFaces(Vector3D[] points)
    {
        var faces = new List<List<int>>();
        var seen = new List<(HashSet<int> Points, Vector3D Normal)>();
        int n = points.Length;
        for (int i = 0; i < n; ++i)
            for (int j = i + 1; j < n; ++j)
                for (int k = j + 1; k < n; ++k)
                {
                    Vector3D cross = Vector3D.Cross(points[j] - points[i], points[k] - points[i]);
                    double length = cross.Length();
                    if (length <= DegenerateNormalLength)
                        continue;
                    Vector3D normal = cross / length;
                    double dist = Vector3D.Dot(normal, points[i]);
                    bool anyAbove = false, anyBelow = false;
                    for (int m = 0; m < n && !(anyAbove && anyBelow); ++m)
                    {
                        double side = Vector3D.Dot(normal, points[m]) - dist;
                        anyAbove |= side > HullPlaneEpsilon;
                        anyBelow |= side < -HullPlaneEpsilon;
                    }
                    if (anyAbove && anyBelow)
                        continue;
                    // Outward normal: every point lies behind it. A flat set has both.
                    var outward = new List<Vector3D>(2);
                    if (!anyAbove)
                        outward.Add(normal);
                    if (!anyBelow)
                        outward.Add(normal * -1);
                    foreach (var face in outward)
                    {
                        double faceDist = Vector3D.Dot(face, points[i]);
                        var onPlane = new HashSet<int>();
                        for (int m = 0; m < n; ++m)
                            if (Math.Abs(Vector3D.Dot(face, points[m]) - faceDist) <= HullPlaneEpsilon)
                                onPlane.Add(m);
                        if (seen.Any(s => Vector3D.Dot(s.Normal, face) > 0 && s.Points.SetEquals(onPlane)))
                            continue;
                        seen.Add((onPlane, face));
                        var polygon = ConvexPolygon(points, onPlane, face);
                        if (polygon.Count >= 3)
                            faces.Add(polygon);
                    }
                }
        return faces;
    }

    /// <summary>Andrew's monotone chain in the face plane: extreme points only, counter-clockwise about the normal.</summary>
    static List<int> ConvexPolygon(Vector3D[] points, HashSet<int> onPlane, Vector3D normal)
    {
        Vector3D reference = Math.Abs(normal.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);
        Vector3D u = Vector3D.Normalize(Vector3D.Cross(reference, normal));
        Vector3D v = Vector3D.Cross(normal, u);
        var projected = onPlane.Select(i => new Point2(i, Vector3D.Dot(points[i], u), Vector3D.Dot(points[i], v)))
            .OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (projected.Count < 3)
            return [];
        var hull = new List<Point2>();
        foreach (var pass in new[] { projected, Enumerable.Reverse(projected).ToList() })
        {
            int start = hull.Count;
            foreach (var p in pass)
            {
                // Strict left turns only: collinear boundary points are dropped.
                while (hull.Count >= start + 2 && Point2.Turn(hull[^2], hull[^1], p) <= DegenerateNormalLength)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return hull.Select(p => p.Index).ToList();
    }

    readonly record struct Point2(int Index, double X, double Y)
    {
        public static double Turn(Point2 o, Point2 a, Point2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
    }

    static bool IsDegenerate(Vector3 a, Vector3 b, Vector3 c) =>
        Vector3.Cross(c - a, b - a).Length() <= DegenerateNormalLength;

    readonly record struct Vector3D(double X, double Y, double Z)
    {
        public static Vector3D operator +(Vector3D a, Vector3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vector3D operator -(Vector3D a, Vector3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vector3D operator *(Vector3D a, double s) => new(a.X * s, a.Y * s, a.Z * s);
        public static Vector3D operator /(Vector3D a, double s) => new(a.X / s, a.Y / s, a.Z / s);
        public static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static Vector3D Cross(Vector3D a, Vector3D b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static Vector3D Normalize(Vector3D a) => a / a.Length();
        public double Length() => Math.Sqrt(Dot(this, this));
        public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
    }
}
