using System.Runtime.InteropServices;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Path_NearestNodeNotCrossPlanes (t6mp 004eaef0) and what it stands on: Path_NodesInCylinder over
// gameWorldMp.path.nodeTree (the node tree is zone memory), the MSVC std::sort of the candidates (the instantiation that
// takes Path_CompareNodesIncreasing as a function: GSpawnSort.cs's generic introsort), SV_SightTraceCapsule (GCmSightBox.cs);
// getnearestnode and the 4-parameter getnodearraysorted use it.
//
// Not ported (loud): the heli-height variant (typeFlags 0x200000 / spawnFlags 0x200000).
// ============================================================================

[StructLayout(LayoutKind.Sequential)]
internal struct PathSortEntry
{
    public uint Node;
    public float Metric;
    public uint Unused;                  // pathsort_t's third dword: Path_NodesInCylinder_process never writes it
}

/// <summary>Path_CompareNodesIncreasing (t6mp 006ea240): a node with links sorts before one without, then the smaller metric.</summary>
internal readonly struct PathSortLess(T6ServerGame game) : ISpawnLess<PathSortEntry>
{
    public bool Less(in PathSortEntry a, in PathSortEntry b)
    {
        bool aLinks = game.PathNodeLinkCount(a.Node) != 0, bLinks = game.PathNodeLinkCount(b.Node) != 0;
        if (!aLinks)
        {
            if (bLinks)
                return false;
        }
        else if (!bLinks)
        {
            return true;
        }
        return b.Metric > a.Metric;
    }
}

internal sealed partial class T6ServerGame
{
    /// <summary>g_path.circle (t6mp 02e34f88): the query Path_NodesInCylinder runs.</summary>
    sealed class PathCircle
    {
        public readonly float[] Origin = new float[3];
        public readonly float[] Enemy = new float[2];
        public bool CheckEnemy;
        public float MaxDist, MaxDistSq, MaxHeight, MaxHeightSq;
        public uint TypeFlags, SpawnFlags;
        public PathSortEntry[] Nodes = [];
        public int MaxNodes, NodeCount;
    }

    readonly PathCircle pathCircle_ = new();

    /// <summary>pathnode_t.dynamic.wLinkCount.</summary>
    internal ushort PathNodeLinkCount(uint node) => Database.Memory.U16(node + (uint)L.pathnode_t.dynamic + 0x24);

    // ===== t6mp 0059a060: Path_NodesInCylinder(origin, enemyPos, maxDist, maxHeight, nodes, maxNodes, typeFlags, spawnFlags) =====
    internal int Path_NodesInCylinder(ReadOnlySpan<float> origin, ReadOnlySpan<float> enemyPos, bool hasEnemy, float maxDist, float maxHeight,
        PathSortEntry[] nodes, int maxNodes, uint typeFlags, uint spawnFlags)
    {
        PathCircle c = pathCircle_;
        if (Database.Memory.U32(GameWorldMpPath() + (uint)L.PathData.nodeTree) == 0)
            return 0;
        origin.CopyTo(c.Origin);
        if (hasEnemy)
        {
            c.Enemy[0] = enemyPos[0];
            c.Enemy[1] = enemyPos[1];
            c.CheckEnemy = true;
        }
        else
        {
            c.Enemy[0] = 0f;
            c.Enemy[1] = 0f;
            c.CheckEnemy = false;
        }
        c.MaxDist = maxDist;
        c.MaxDistSq = maxDist * maxDist;
        c.MaxHeight = maxHeight;
        c.MaxHeightSq = maxHeight * maxHeight;
        c.TypeFlags = typeFlags;
        c.SpawnFlags = spawnFlags;
        c.Nodes = nodes;
        c.MaxNodes = maxNodes;
        c.NodeCount = 0;
        Path_NodesInCylinder_r(Database.Memory.U32(GameWorldMpPath() + (uint)L.PathData.nodeTree));      // 0059a13a 0090eff0
        Path_MovingNodesInCylinder();                                                           // 0059a142 005c1650
        return c.NodeCount;
    }

    // ===== t6mp 0067ade0: the same without a height limit (maxHeight 1e9) or an enemy =====
    internal int Path_NodesInCylinderUnbounded(ReadOnlySpan<float> origin, float maxDist, PathSortEntry[] nodes, int maxNodes, uint typeFlags, uint spawnFlags)
    {
        PathCircle c = pathCircle_;
        if (Database.Memory.U32(GameWorldMpPath() + (uint)L.PathData.nodeTree) == 0)
            return 0;
        origin.CopyTo(c.Origin);
        c.Enemy[0] = 0f;
        c.Enemy[1] = 0f;
        c.CheckEnemy = false;
        c.MaxDist = maxDist;
        c.MaxDistSq = maxDist * maxDist;
        c.MaxHeight = 1000000000.0f;                                                            // 00c52328
        c.MaxHeightSq = BitConverter.UInt32BitsToSingle(0x5d5e0b6b);                            // 00bdac8c
        c.TypeFlags = typeFlags;
        c.SpawnFlags = spawnFlags;
        c.Nodes = nodes;
        c.MaxNodes = maxNodes;
        c.NodeCount = 0;
        Path_NodesInCylinder_r(Database.Memory.U32(GameWorldMpPath() + (uint)L.PathData.nodeTree));
        Path_MovingNodesInCylinder();
        return c.NodeCount;
    }

    // ===== t6mp 005c1650 (server 007b7fb0): Path_MovingNodesInCylinder =====
    // With enable_moving_paths 1 and nodes parented to movers (g_pathnode_parent_allocator.m_count > 0), queries the
    // world sector tree for entities overlapping the cylinder's expanded box and processes each entity's parented nodes.
    void Path_MovingNodesInCylinder()
    {
        if (DvarInt("enable_moving_paths") != 1 || pathnodeParentMap_.Count <= 0)
            return;
        if (!worldSectorsMapped_)
            return;
        PathCircle c = pathCircle_;
        // adjust_mins = (-17, -17, -2), adjust_maxs = (17, 17, 32)
        Span<float> mins =
        [
            c.Origin[0] - c.MaxDist - 17.0f,
            c.Origin[1] - c.MaxDist - 17.0f,
            c.Origin[2] - 2.0f,
        ];
        Span<float> maxs =
        [
            c.Origin[0] + c.MaxDist + 17.0f,
            c.Origin[1] + c.MaxDist + 17.0f,
            c.Origin[2] + c.MaxHeight + 32.0f,
        ];
        var entities = new List<int>(64);
        CM_AreaEntities_r(1, mins, maxs, 0x820011, entities, 0x400);
        for (int i = 0; i < entities.Count; ++i)
        {
            if (!parentedPathnodeListMap_.TryGetValue(entities[i], out PathnodeParent? head))
                continue;
            for (PathnodeParent? cur = head; cur != null && c.NodeCount < c.MaxNodes; cur = cur.Next)
                Path_NodesInCylinder_process(cur.Node);
        }
    }

    // ===== t6mp 0090eff0 (server 007b7ef0): Path_NodesInCylinder_r(tree) =====
    void Path_NodesInCylinder_r(uint tree)
    {
        XMemory m = Database.Memory;
        PathCircle c = pathCircle_;
        int axis = m.I32(tree);
        while (axis >= 0)
        {
            float d = c.Origin[axis] - m.F32(tree + 4);
            if (c.MaxDist < d)
            {
                tree = m.U32(tree + 0xc);
            }
            else
            {
                if (-c.MaxDist <= d)
                {
                    Path_NodesInCylinder_r(m.U32(tree + 8));
                    tree = m.U32(tree + 0xc);
                }
                else
                {
                    tree = m.U32(tree + 8);
                }
            }
            axis = m.I32(tree);
        }
        int count = m.I32(tree + 8);
        uint list = m.U32(tree + 0xc);
        uint nodes = PathNodes;
        for (int i = 0; i < count; ++i)
        {
            if (c.NodeCount >= c.MaxNodes)
                return;
            uint node = PathNodeAt(nodes, m.U16(list + (uint)(i * 2)));
            if (PathNodeParent(node) == 0x3fe)                                                  // 0090f08d
                Path_NodesInCylinder_process(node);
        }
    }

    // ===== t6mp 006e4e10 (server 007b4d20): get_pathnode_parent(node)->entnum =====
    // 0x3fe (the world) unless the node is parented to a mover (spawnflags 0x100, looked up in g_pathnode_parent_map).
    int PathNodeParent(uint node) => GetPathnodeParent(node).EntNum;

    // ===== t6mp 00677300 (server 007b7e00): Path_NodesInCylinder_process(node) =====
    void Path_NodesInCylinder_process(uint node)
    {
        XMemory m = Database.Memory;
        PathCircle c = pathCircle_;
        uint k = (uint)L.pathnode_constant_t.vOrigin;
        float ox = m.F32(node + k), oy = m.F32(node + k + 4), oz = m.F32(node + k + 8);
        float dx = ox - c.Origin[0], dy = oy - c.Origin[1];
        float distSq = dy * dy + dx * dx;
        if (c.MaxDistSq < distSq)
            return;
        if (c.CheckEnemy)
        {
            uint fwd = node + (uint)L.pathnode_constant_t.forward;
            if (0.0f > m.F32(fwd + 4) * (c.Enemy[1] - oy) + m.F32(fwd) * (c.Enemy[0] - ox))
                return;
        }
        uint type = m.U32(node + (uint)L.pathnode_constant_t.type);
        if ((c.TypeFlags & (1u << (int)(type & 0x1f))) == 0)
            return;
        uint spawnflags = m.U32(node + (uint)L.pathnode_constant_t.spawnflags);
        if (c.SpawnFlags != 0 && (spawnflags & c.SpawnFlags) == 0)
            return;
        if ((spawnflags & 1) != 0 && (c.TypeFlags & 1) == 0)
            return;
        float dz = oz - c.Origin[2];
        if (dz * dz > c.MaxHeightSq)
            return;
        c.Nodes[c.NodeCount].Node = node;
        c.Nodes[c.NodeCount].Metric = distSq;
        ++c.NodeCount;
    }

    /// <summary>g_nearestNodes (t6mp 02e35000): the 0x40-entry candidate buffer getnearestnode uses.</summary>
    readonly PathSortEntry[] nearestNodes_ = new PathSortEntry[0x400];

    /// <summary>PathBlockPlanes (the planes a node must be on the near side of): normals (x, y) 8 bytes each, distances at +0x28, count at +0x3c.</summary>
    internal readonly record struct PathBlockPlanes(float[] NormalX, float[] NormalY, float[] Dist);

    // ===== t6mp 004eaef0 (server 007b9f50): Path_NearestNodeNotCrossPlanes =====
    // The node nearest to `origin` that a player-sized capsule can see (or the origin stands in the box of), among the nodes of
    // the cylinder around it, sorted. Returns the node address or 0; `count` is the cylinder's node count.
    internal uint Path_NearestNodeNotCrossPlanes(ReadOnlySpan<float> origin, PathSortEntry[] nodes, uint typeFlags, float maxDist,
        PathBlockPlanes? planes, out int count, int maxNodes, bool heightCheck, int passEntityNum, float param10, float param11, uint spawnFlags)
    {
        var ctx = new SightContext(0x820011, passEntityNum, 0x3ff, StaticModels: false, Locational: false);
        int planeCount = planes?.Dist.Length ?? 0;
        XMemory m = Database.Memory;
        int n;
        if (heightCheck)                                                                        // param_8 == NEAREST_NODE_DO_HEIGHT_CHECK (0)
        {
            Span<float> shifted = [origin[0], origin[1], origin[2] - 120.0f];                   // 004eaf78 00c50af0
            n = Path_NodesInCylinder(shifted, default, false, maxDist, 184.0f, nodes, maxNodes, typeFlags, spawnFlags);   // 004eafae 0059a060 (maxHeight 120 + 64)
        }
        else
        {
            n = Path_NodesInCylinderUnbounded(origin, maxDist, nodes, maxNodes, typeFlags, spawnFlags);                   // 004eafd8 0067ade0
        }
        count = n;
        MsvcSort.Sort(nodes.AsSpan(), 0, n, n, new PathSortLess(this));                         // 004eb005 00674f20
        // the box the capsule is: (-15, -15, 17) .. (15, 15, 48), narrowed / widened by the parameters
        float minX = -15f, minY = -15f, minZ = 17f, maxX = 15f, maxY = 15f, maxZ = 48f;
        if ((spawnFlags & 0x200000) != 0)
            throw Trap(0x004eb07e, "Path_NearestNodeNotCrossPlanes: the heli-height variant (spawnFlags 0x200000) is not ported");
        if (param10 > 0f)
        {
            minX = minY = 5.0f - param10;                                                       // 004eb0d4
            maxX = maxY = param10 - 5.0f;
        }
        else
        {
            minX = -15f + 5.0f;
            minY = -15f + 5.0f;
            maxX = 15f - 5.0f;
            maxY = 15f - 5.0f;
        }
        if (param11 > 0f)
            maxZ = param11;
        Span<float> mins = [minX, minY, minZ], maxs = [maxX, maxY, maxZ];
        var unlinked = new List<uint>();
        for (int i = 0; i < n; ++i)                                                             // 004eb170
        {
            uint node = nodes[i].Node;
            uint nodeOrigin = node + (uint)L.pathnode_constant_t.vOrigin;
            if (PathNodeLinkCount(node) == 0)
            {
                unlinked.Add(node);
                continue;
            }
            float ox = m.F32(nodeOrigin), oy = m.F32(nodeOrigin + 4), oz = m.F32(nodeOrigin + 8);
            if (origin[0] > ox + -15.0f - 1.0f && ox + 15.0f + 1.0f > origin[0] &&
                origin[1] > oy + -15.0f - 1.0f && oy + 15.0f + 1.0f > origin[1] &&
                origin[2] > oz + 0.0f - 1.0f && oz + 48.0f + 1.0f > origin[2])
                return node;                                                                    // 004eb38f
            bool crossed = false;
            for (int p = 0; p < planeCount; ++p)
            {
                if (planes!.Value.NormalY[p] * oy + planes.Value.NormalX[p] * ox > planes.Value.Dist[p])
                {
                    crossed = true;
                    break;
                }
            }
            if (crossed)
            {
                unlinked.Add(node);                                                             // 004eb37d
                continue;
            }
            int hit = 0;
            if (SV_SightTraceCapsule(ref hit, origin, mins, maxs, [ox, oy, oz], ctx) || hit == 0)   // 004eb2ea 00522000
                return node;
        }
        foreach (uint node in unlinked)                                                         // 004eb330
        {
            int hit = 0;
            Span<float> end = [m.F32(node + (uint)L.pathnode_constant_t.vOrigin), m.F32(node + (uint)L.pathnode_constant_t.vOrigin + 4),
                m.F32(node + (uint)L.pathnode_constant_t.vOrigin + 8)];
            if (SV_SightTraceCapsule(ref hit, origin, mins, maxs, end, ctx) || hit == 0)
                return node;
        }
        return 0;
    }
}
