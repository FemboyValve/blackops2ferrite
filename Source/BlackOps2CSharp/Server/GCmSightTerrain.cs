using T6.Content.Loader;
using T6.Content;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// Terrain in the sight trace (the leaf's collision aabb trees): CM_SightTraceThroughLeaf's terrain pass
// (t6mp 008864c0) -> CM_TraceThroughAabbTree (0065fa30) -> CM_TraceThroughAabbTree_r (008839c0, the tree walk with its
// segment-against-box separating-axis tests) -> CM_TraceThroughPartition (008838e0) -> CM_TracePointThroughTriangle
// (0043aec0). The two overlap tests are machine transcriptions of the retail SSE (tools asm2cs.py over the disassembly): every
// float operation in the order of the code, the comparisons with the retail NaN behaviour.
//
// Sized traces share the recovered CM_TraceCapsuleThroughTriangle kernel with the world collision trace.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The trace record (trace_t members the terrain pass reads and writes): the fraction (1.0 for no hit).</summary>
    sealed class SightTrace
    {
        public float Fraction = 1.0f;
        public uint SurfaceFlags, Contents;
        public int Partition = -1;
    }

    static float Abs32(float f) => BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(f) & 0x7fffffffu);

    /// <summary>The traceWork_t floats of the tree walk (offsets of the retail structure): delta 0x00, midpoint 0x10, half delta
    /// 0x20, |half delta| 0x30, size 0x40 (CM_SightTracePoint 004357d0 fills them from the segment).</summary>
    static float TwFloat(SightWork tw, int offset)
    {
        int axis = (offset & 0xf) >> 2;
        if (axis == 3) return 0f;                                                               // the unused fourth lane (zero in retail)
        switch (offset & ~0xf)
        {
            case 0x00: return tw.End[axis] - tw.Start[axis];
            case 0x10: return (tw.End[axis] + tw.Start[axis]) * 0.5f;
            case 0x20: return (tw.End[axis] - tw.Start[axis]) * 0.5f;
            case 0x30: return Abs32((tw.End[axis] - tw.Start[axis]) * 0.5f);
            case 0x40: return tw.Size[axis];
            default: throw new ArgumentOutOfRangeException(nameof(offset));
        }
    }

    // ===== t6mp 008839c0, the root test: does the segment (with the trace's box) meet the aabb tree node? =====
    // The retail node: center (+0x00), material (+0x0c), child count (+0x0e), half size (+0x10), first child / partition (+0x1c).
    bool AabbRootOverlap(SightWork tw, uint node)
    {
        XMemory m = Database.Memory;
        float N(int off) => m.F32((uint)((int)node + off));
        float T(int off) => TwFloat(tw, off);
        bool noCross = !tw.IsPoint;                                                             // tw+0xbd: skip the cross-axis tests
        int T8(int off) => noCross ? 1 : 0;
        float s_m228 = 0f, s_m22c = 0f, s_m230 = 0f, s_m234 = 0f, s_m24c = 0f, s_m250 = 0f, s_m258 = 0f, s_m25c = 0f, s_m260 = 0f, s_m264 = 0f, s_m26c = 0f, s_m274 = 0f, x0_0 = 0f, x0_1 = 0f, x0_2 = 0f, x0_3 = 0f, x1_0 = 0f, x1_1 = 0f, x1_2 = 0f, x1_3 = 0f, x2_0 = 0f, x2_1 = 0f, x2_2 = 0f, x2_3 = 0f, x3_0 = 0f, x3_1 = 0f, x3_2 = 0f, x3_3 = 0f, x4_0 = 0f, x5_0 = 0f, x5_1 = 0f, x5_2 = 0f, x5_3 = 0f, x6_0 = 0f, x6_1 = 0f, x6_2 = 0f, x6_3 = 0f, x7_0 = 0f, x7_1 = 0f, x7_2 = 0f, x7_3 = 0f, cmpA = 0f, cmpB = 0f;
        x0_0 = 0f;
        x0_1 = 0f;
        x0_2 = 0f;
        x0_3 = 0f;
        x1_0 = N(16);
        x1_1 = N(20);
        x1_2 = N(24);
        x1_3 = N(28);
        x5_0 = T(0x30);
        x7_0 = 0f /* the abs mask: only ever used as an andps mask */;
        x6_0 = T(0x14);
        x2_0 = T(0x44);
        x3_0 = T(0x18);
        x4_0 = T(0x48);
        x1_3 = 0f;
        s_m234 = x1_0;
        s_m230 = x1_1;
        s_m22c = x1_2;
        s_m228 = x1_3;
        x1_0 = N(0);
        x1_1 = N(4);
        x1_2 = N(8);
        x1_3 = N(12);
        x2_0 = x2_0 + s_m230;
        x4_0 = x4_0 + s_m22c;
        x1_3 = 0f;
        x0_0 = T(0x10);
        s_m264 = x1_0;
        s_m260 = x1_1;
        s_m25c = x1_2;
        s_m258 = x1_3;
        x0_0 = x0_0 - s_m264;
        x1_0 = s_m234;
        x1_0 = x1_0 + T(0x40);
        x6_0 = x6_0 - s_m260;
        x3_0 = x3_0 - s_m25c;
        s_m250 = x0_0;
        s_m274 = x5_0;
        x0_0 = Abs32(x0_0);
        x0_1 = Abs32(x0_1);
        x0_2 = Abs32(x0_2);
        x0_3 = Abs32(x0_3);
        x5_0 = x5_0 + x1_0;
        cmpA = x0_0; cmpB = x5_0;
        s_m24c = x6_0;
        s_m264 = x1_0;
        s_m260 = x2_0;
        if (cmpA > cmpB) return false;
        x5_0 = T(0x34);
        x0_0 = x6_0;
        x0_1 = x6_1;
        x0_2 = x6_2;
        x0_3 = x6_3;
        x1_0 = x5_0;
        x1_1 = x5_1;
        x1_2 = x5_2;
        x1_3 = x5_3;
        x0_0 = Abs32(x0_0);
        x0_1 = Abs32(x0_1);
        x0_2 = Abs32(x0_2);
        x0_3 = Abs32(x0_3);
        x1_0 = x1_0 + x2_0;
        cmpA = x0_0; cmpB = x1_0;
        if (cmpA > cmpB) return false;
        x2_0 = T(0x38);
        x0_0 = x3_0;
        x0_1 = x3_1;
        x0_2 = x3_2;
        x0_3 = x3_3;
        x1_0 = x2_0;
        x1_1 = x2_1;
        x1_2 = x2_2;
        x1_3 = x2_3;
        x0_0 = Abs32(x0_0);
        x0_1 = Abs32(x0_1);
        x0_2 = Abs32(x0_2);
        x0_3 = Abs32(x0_3);
        x1_0 = x1_0 + x4_0;
        cmpA = x0_0; cmpB = x1_0;
        if (cmpA > cmpB) return false;
        // 00883aa2 cmp byte [tw+0xbd], 0
        if (T8(0xbd) != 0) goto Lroot;
        x0_0 = T(0x24);
        x1_0 = T(0x28);
        s_m26c = x0_0;
        x0_0 = x0_0 * x3_0;
        x7_0 = x1_0;
        x7_1 = x1_1;
        x7_2 = x1_2;
        x7_3 = x1_3;
        x7_0 = x7_0 * x6_0;
        x0_0 = x0_0 - x7_0;
        x0_0 = Abs32(x0_0);
        x0_1 = Abs32(x0_1);
        x0_2 = Abs32(x0_2);
        x0_3 = Abs32(x0_3);
        x6_0 = x2_0;
        x6_1 = x2_1;
        x6_2 = x2_2;
        x6_3 = x2_3;
        x6_0 = x6_0 * s_m260;
        x7_0 = x5_0;
        x7_1 = x5_1;
        x7_2 = x5_2;
        x7_3 = x5_3;
        x7_0 = x7_0 * x4_0;
        x6_0 = x6_0 + x7_0;
        cmpA = x0_0; cmpB = x6_0;
        if (cmpA > cmpB) return false;
        x0_0 = T(0x20);
        x1_0 = x1_0 * s_m250;
        x7_0 = 0f /* the abs mask: only ever used as an andps mask */;
        x2_0 = x2_0 * s_m264;
        x6_0 = x0_0;
        x6_1 = x0_1;
        x6_2 = x0_2;
        x6_3 = x0_3;
        x6_0 = x6_0 * x3_0;
        x3_0 = s_m274;
        x1_0 = x1_0 - x6_0;
        x6_0 = x3_0;
        x6_1 = x3_1;
        x6_2 = x3_2;
        x6_3 = x3_3;
        x6_0 = x6_0 * x4_0;
        x1_0 = Abs32(x1_0);
        x1_1 = Abs32(x1_1);
        x1_2 = Abs32(x1_2);
        x1_3 = Abs32(x1_3);
        x2_0 = x2_0 + x6_0;
        cmpA = x1_0; cmpB = x2_0;
        if (cmpA > cmpB) return false;
        x0_0 = x0_0 * s_m24c;
        x1_0 = s_m26c;
        x1_0 = x1_0 * s_m250;
        x5_0 = x5_0 * s_m264;
        x3_0 = x3_0 * s_m260;
        x0_0 = x0_0 - x1_0;
        x0_0 = Abs32(x0_0);
        x0_1 = Abs32(x0_1);
        x0_2 = Abs32(x0_2);
        x0_3 = Abs32(x0_3);
        x5_0 = x5_0 + x3_0;
        cmpA = x0_0; cmpB = x5_0;
        if (cmpA > cmpB) return false;

    Lroot:;
        return true;
    }

    // ===== t6mp 008839c0, the child test (the loop body at 00883c08): `end` is the child's address + 0x20 =====
    bool AabbChildOverlap(SightWork tw, uint end)
    {
        XMemory m = Database.Memory;
        float N(int off) => m.F32((uint)((int)end + off));
        float T(int off) => TwFloat(tw, off);
        bool noCross = !tw.IsPoint;
        int T8(int off) => noCross ? 1 : 0;
        float s_m208 = 0f, s_m20c = 0f, s_m210 = 0f, s_m214 = 0f, s_m218 = 0f, s_m21c = 0f, s_m228 = 0f, s_m22c = 0f, s_m230 = 0f, s_m234 = 0f, s_m238 = 0f, s_m23c = 0f, s_m240 = 0f, s_m244 = 0f, s_m24c = 0f, s_m260 = 0f, s_m268 = 0f, s_m26c = 0f, s_m270 = 0f, s_m274 = 0f, x0_0 = 0f, x0_1 = 0f, x0_2 = 0f, x0_3 = 0f, x1_0 = 0f, x1_1 = 0f, x1_2 = 0f, x1_3 = 0f, x2_0 = 0f, x2_1 = 0f, x2_2 = 0f, x2_3 = 0f, x3_0 = 0f, x4_0 = 0f, x4_1 = 0f, x4_2 = 0f, x4_3 = 0f, x5_0 = 0f, x6_0 = 0f, x6_1 = 0f, x6_2 = 0f, x6_3 = 0f, x7_0 = 0f, x7_1 = 0f, x7_2 = 0f, x7_3 = 0f, cmpA = 0f, cmpB = 0f;
        x0_0 = 0f;
        s_m21c = T(0x10); s_m240 = T(0x14); s_m23c = T(0x18); s_m244 = T(0x40); s_m238 = T(0x44); s_m218 = T(0x48); s_m274 = T(0x30);   // 00883b9a..00883bf2
        x0_1 = 0f;
        x0_2 = 0f;
        x0_3 = 0f;
        x1_0 = N(-16);
        x1_1 = N(-12);
        x1_2 = N(-8);
        x1_3 = N(-4);
        x2_0 = s_m21c;
        x4_0 = s_m23c;
        x1_3 = 0f;
        s_m214 = x1_0;
        s_m210 = x1_1;
        s_m20c = x1_2;
        s_m208 = x1_3;
        x1_0 = N(-32);
        x1_1 = N(-28);
        x1_2 = N(-24);
        x1_3 = N(-20);
        x3_0 = s_m214;
        x3_0 = x3_0 + s_m244;
        x5_0 = s_m20c;
        x5_0 = x5_0 + s_m218;
        x1_3 = 0f;
        x0_0 = s_m240;
        s_m234 = x1_0;
        s_m230 = x1_1;
        s_m22c = x1_2;
        s_m228 = x1_3;
        x2_0 = x2_0 - s_m234;
        x1_0 = s_m210;
        x0_0 = x0_0 - s_m230;
        x1_0 = x1_0 + s_m238;
        x4_0 = x4_0 - s_m22c;
        x6_0 = x2_0;
        x6_1 = x2_1;
        x6_2 = x2_2;
        x6_3 = x2_3;
        x6_3 = 0f;
        x7_0 = s_m274;
        x7_0 = x7_0 + x3_0;
        cmpA = x6_0; cmpB = x7_0;
        s_m260 = x0_0;
        s_m24c = x1_0;
        if (cmpA > cmpB) goto Lskip;
        x6_0 = T(0x34);
        s_m270 = x6_0;
        x7_0 = s_m270;
        x6_0 = x0_0;
        x6_1 = x0_1;
        x6_2 = x0_2;
        x6_3 = x0_3;
        x6_0 = Abs32(x6_0);
        x6_1 = Abs32(x6_1);
        x6_2 = Abs32(x6_2);
        x6_3 = Abs32(x6_3);
        x7_0 = x7_0 + x1_0;
        cmpA = x6_0; cmpB = x7_0;
        if (cmpA > cmpB) goto Lskip;
        x1_0 = T(0x38);
        x7_0 = 0f /* the abs mask: only ever used as an andps mask */;
        s_m268 = x1_0;
        x6_0 = x4_0;
        x6_1 = x4_1;
        x6_2 = x4_2;
        x6_3 = x4_3;
        x6_0 = Abs32(x6_0);
        x6_1 = Abs32(x6_1);
        x6_2 = Abs32(x6_2);
        x6_3 = Abs32(x6_3);
        x1_0 = x1_0 + x5_0;
        cmpA = x6_0; cmpB = x1_0;
        if (cmpA > cmpB) goto Lskip;
        // 00883ce4 cmp byte [tw+0xbd], 0
        if (T8(0xbd) != 0) goto Lpush;
        x6_0 = T(0x24);
        x1_0 = T(0x28);
        s_m26c = x6_0;
        x6_0 = x6_0 * x4_0;
        x7_0 = x1_0;
        x7_1 = x1_1;
        x7_2 = x1_2;
        x7_3 = x1_3;
        x7_0 = x7_0 * x0_0;
        x0_0 = s_m268;
        x0_0 = x0_0 * s_m24c;
        x6_0 = x6_0 - x7_0;
        x7_0 = s_m270;
        x6_0 = Abs32(x6_0);
        x6_1 = Abs32(x6_1);
        x6_2 = Abs32(x6_2);
        x6_3 = Abs32(x6_3);
        x7_0 = x7_0 * x5_0;
        x0_0 = x0_0 + x7_0;
        cmpA = x6_0; cmpB = x0_0;
        if (cmpA > cmpB) goto Lskip;
        x0_0 = T(0x20);
        x1_0 = x1_0 * x2_0;
        x6_0 = x0_0;
        x6_1 = x0_1;
        x6_2 = x0_2;
        x6_3 = x0_3;
        x6_0 = x6_0 * x4_0;
        x4_0 = s_m268;
        x1_0 = x1_0 - x6_0;
        x6_0 = s_m274;
        x1_0 = Abs32(x1_0);
        x1_1 = Abs32(x1_1);
        x1_2 = Abs32(x1_2);
        x1_3 = Abs32(x1_3);
        x7_0 = x6_0;
        x7_1 = x6_1;
        x7_2 = x6_2;
        x7_3 = x6_3;
        x4_0 = x4_0 * x3_0;
        x7_0 = x7_0 * x5_0;
        x4_0 = x4_0 + x7_0;
        cmpA = x1_0; cmpB = x4_0;
        if (cmpA > cmpB) goto Lskip;
        x0_0 = x0_0 * s_m260;
        x1_0 = s_m26c;
        x6_0 = x6_0 * s_m24c;
        x1_0 = x1_0 * x2_0;
        x0_0 = x0_0 - x1_0;
        x1_0 = s_m270;
        x0_0 = Abs32(x0_0);
        x0_1 = Abs32(x0_1);
        x0_2 = Abs32(x0_2);
        x0_3 = Abs32(x0_3);
        x1_0 = x1_0 * x3_0;
        x1_0 = x1_0 + x6_0;
        cmpA = x0_0; cmpB = x1_0;
        if (cmpA > cmpB) goto Lskip;
    L883da5:;

    Lpush:;
        return true;
    Lskip:;
        return false;
    }

    // ===== t6mp 0065fa30: CM_TraceThroughAabbTree(tw, node, trace) =====
    // The node's material must have a content in the trace's mask; the tree walk may lower the trace's fraction, and the
    // material then supplies the hit's surface flags and contents.
    void CM_TraceThroughAabbTree(SightWork tw, uint node, SightTrace trace)
    {
        XMemory m = Database.Memory;
        uint materials = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.info + (uint)L.ClipInfo.materials);
        uint material = materials + (uint)(m.U16(node + (uint)L.CollisionAabbTree.materialIndex) * L.ClipMaterial.Size);
        if ((tw.Contents & m.U32(material + (uint)L.ClipMaterial.contentFlags)) == 0)
            return;                                                                             // 0065fa50
        float before = trace.Fraction;
        CM_TraceThroughAabbTree_r(tw, node, trace);                                             // 0065fa66 008839c0
        if (before > trace.Fraction)
        {
            trace.SurfaceFlags = m.U32(material + (uint)L.ClipMaterial.surfaceFlags);          // 0065fa7a
            trace.Contents = m.U32(material + (uint)L.ClipMaterial.contentFlags);
        }
    }

    // ===== t6mp 008839c0: CM_TraceThroughAabbTree_r(tw, node, trace) =====
    // The root is tested against the segment; then a stack of overlapping nodes: a node with children pushes each overlapping
    // child (last to first); a node without is a partition leaf (CM_TraceThroughPartition).
    void CM_TraceThroughAabbTree_r(SightWork tw, uint root, SightTrace trace)
    {
        XMemory m = Database.Memory;
        if (!AabbRootOverlap(tw, root))
            return;                                                                             // 00883a66..00883b5f
        uint trees = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.aabbTrees);
        var stack = new Stack<uint>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            uint node = stack.Pop();
            int childCount = m.U16(node + (uint)L.CollisionAabbTree.childCount);
            if (childCount == 0)
            {
                CM_TraceThroughPartition(tw, node, trace);                                      // 00883db9 008838e0
                continue;
            }
            uint first = trees + m.U32(node + (uint)L.CollisionAabbTree.u) * (uint)L.CollisionAabbTree.Size;
            for (uint child = first + (uint)(childCount * L.CollisionAabbTree.Size); child != first;)
            {
                child -= (uint)L.CollisionAabbTree.Size;
                if (AabbChildOverlap(tw, child + (uint)L.CollisionAabbTree.Size))
                    stack.Push(child);                                                          // 00883da5
            }
        }
    }

    // ===== t6mp 008838e0: CM_TraceThroughPartition(tw, node, trace) =====
    // Each triangle of the partition (visited once per trace) against the segment: a point trace by CM_TracePointThroughTriangle; a
    // sized trace is the capsule triangle test. A closer hit records the partition.
    void CM_TraceThroughPartition(SightWork tw, uint node, SightTrace trace)
    {
        XMemory m = Database.Memory;
        int index = (int)m.U32(node + (uint)L.CollisionAabbTree.u);
        if (!tw.VisitedPartitions.Add(index))
            return;                                                                             // 00883911: tested already in this trace
        float before = trace.Fraction;
        uint clip = LevelClipMapHeader();
        uint partition = m.U32(clip + (uint)L.clipMap_t.partitions) + (uint)(index * L.CollisionPartition.Size);
        int triCount = m.U8(partition + (uint)L.CollisionPartition.triCount);
        int firstTri = (int)m.U32(partition + (uint)L.CollisionPartition.firstTri);
        uint tris = m.U32(clip + (uint)L.clipMap_t.triIndices) + (uint)firstTri * 6;
        for (int i = 0; i < triCount; ++i, tris += 6)
        {
            if (tw.IsPoint)
                CM_TracePointThroughTriangle(tw, tris, trace);                                  // 00883957 0043aec0
            else
                CM_TraceCapsuleThroughTriangle(tw, firstTri + i, tris, trace);                  // 00882310
        }
        if (before > trace.Fraction)
            trace.Partition = index;                                                            // 008839b2
    }

    // Share the recovered capsule kernel, including signed vertical sphere offset,
    // one-sided plane, edge and endpoint tests, rather than inflating a point trace.
    void CM_TraceCapsuleThroughTriangle(SightWork tw, int triangleIndex, uint indices, SightTrace trace)
    {
        XMemory m = Database.Memory;
        uint clip = LevelClipMapHeader();
        uint verts = m.U32(clip + (uint)L.clipMap_t.verts);
        Vector3 Vertex(uint indexAddress)
        {
            uint address = verts + (uint)m.U16(indexAddress) * 12;
            return new(m.F32(address), m.F32(address + 4), m.F32(address + 8));
        }
        uint walkable = m.U32(clip + (uint)L.clipMap_t.triEdgeIsWalkable);
        byte edgeMask = 0;
        for (int edge = 0; edge < 3; ++edge)
        {
            int bit = triangleIndex * 3 + edge;
            if ((m.U8(walkable + (uint)(bit >> 3)) & (1 << (bit & 7))) != 0)
                edgeMask |= (byte)(1 << edge);
        }
        var triangle = new T6CollisionTriangle(Vertex(indices), Vertex(indices + 2), Vertex(indices + 4),
            0, TriangleIndex: triangleIndex, EdgeWalkableMask: edgeMask);
        var hit = T6CmSphereTriangleTrace.Clip(new(tw.Start[0], tw.Start[1], tw.Start[2]),
            new(tw.End[0], tw.End[1], tw.End[2]), tw.Radius, tw.OffsetZ, triangle, trace.Fraction);
        // The sight terrain pass consumes only fraction. Material and partition
        // ownership are assigned by the surrounding source traversal.
        if (hit is { } value)
            trace.Fraction = value.Fraction;
    }

    // ===== t6mp 0043aec0: CM_TracePointThroughTriangle(tw, tri, trace) =====
    // A segment against one triangle (vertex indices at tri): a back-facing hit (the segment direction against the triangle
    // normal) between the start and the current fraction lowers the fraction to its position.
    void CM_TracePointThroughTriangle(SightWork tw, uint tri, SightTrace trace)
    {
        XMemory m = Database.Memory;
        uint verts = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.verts);
        uint va = verts + (uint)(m.U16(tri) * 12), vb = verts + (uint)(m.U16(tri + 2) * 12), vc = verts + (uint)(m.U16(tri + 4) * 12);
        float e0x = m.F32(va) - m.F32(vb), e0y = m.F32(va + 4) - m.F32(vb + 4), e0z = m.F32(va + 8) - m.F32(vb + 8);   // xmm3, xmm4, xmm5
        float e1x = m.F32(va) - m.F32(vc), e1y = m.F32(va + 4) - m.F32(vc + 4), e1z = m.F32(va + 8) - m.F32(vc + 8);   // xmm0, xmm1, xmm2
        float nx = e1y * e0z - e1z * e0y;
        float ny = e1z * e0x - e1x * e0z;
        float nz = e1x * e0y - e1y * e0x;
        float dx = tw.End[0] - tw.Start[0], dy = tw.End[1] - tw.Start[1], dz = tw.End[2] - tw.Start[2];   // tw+0x00 (delta)
        float d = dx * nx + ny * dy + nz * dz;                                                  // 0043af6e..0043af86
        if (d >= 0.0f)
            return;                                                                             // 0043af8a
        float pvx = m.F32(va) - tw.Start[0], pvy = m.F32(va + 4) - tw.Start[1], pvz = m.F32(va + 8) - tw.Start[2];   // tw+0x80
        float t = pvy * ny + pvx * nx + pvz * nz;                                               // 0043afe7..0043b00c
        if (t > 0.0f)
            return;                                                                             // 0043b010
        if (trace.Fraction * d >= t)
            return;                                                                             // 0043b030
        float ax = dy * pvz - dz * pvy;                                                         // 0043b049..0043b05c
        float ay = dz * pvx - dx * pvz;
        float az = dx * pvy - dy * pvx;
        float u = ay * e0y + ax * e0x + az * e0z;                                               // 0043b08d..0043b0a3
        if (u > 0.0f)
            return;
        if (d > u)
            return;
        float v = ay * e1y + ax * e1x + az * e1z;                                               // 0043b0ba..0043b0d0
        if (0.0f > v)
            return;
        if (d > u - v)
            return;
        trace.Fraction = t / d;                                                                 // 0043b0f9
    }

    /// <summary>Test entry: a point sight trace through one leaf (CM_SightTraceThroughLeaf, 008864c0): the result of the leaf
    /// (0 for no hit) and the trace's fraction and hit contents.</summary>
    internal int CM_SightTraceLeafForTest(uint leaf, ReadOnlySpan<float> start, ReadOnlySpan<float> end, uint mask, out float fraction, out uint contents)
    {
        SightWork tw = NewPointSightWork(start, end, mask);
        int hit = CM_SightTraceThroughLeaf(tw, leaf);
        fraction = tw.TraceFraction;
        contents = tw.TraceContents;
        return hit;
    }

    internal int CM_SightTraceCapsuleLeafForTest(uint leaf, ReadOnlySpan<float> start, ReadOnlySpan<float> end,
        float radius, float offsetZ, uint mask, out float fraction, out uint contents)
    {
        SightWork tw = NewPointSightWork(start, end, mask);
        tw.IsPoint = false;
        tw.Radius = radius;
        tw.OffsetZ = offsetZ;
        tw.Size[0] = tw.Size[1] = radius;
        tw.Size[2] = radius + offsetZ;
        int hit = CM_SightTraceThroughLeaf(tw, leaf);
        fraction = tw.TraceFraction;
        contents = tw.TraceContents;
        return hit;
    }
}
