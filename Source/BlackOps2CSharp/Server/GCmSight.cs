using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// cm_trace / sv_world: the point sight trace (SV_SightTracePoint) the spawn visibility test uses. A segment is walked
// through the level's BSP (CM_SightTraceThroughTree), the leaf's brushes (CM_SightTraceThroughLeaf ->
// CM_SightTraceThroughLeafBrushNode_r -> CM_SightTraceThroughBrush) and then the static models and the entities of the
// world sector tree; the first brush of a hit is cached by the caller (`hit`) and tried first next time.
//
// Terrain (the leaf's collision aabb trees) is GCmSightTerrain.cs.
//
// Contents masks: the sight trace takes its mask from the caller (SightContext.Mask, tw+0xb8 in 004357d0), exactly as the world
// trace takes its own; the callers pass the same masks for both (e.g. 0x10001 for bullettrace / worldtrace), so a difference
// between the two is not a mask difference. Pinned by the `combat` suite (4000 random segments on mp_raid, mask 0x10001):
//  * sight blocked, world trace clear: 127 of 4000, ALL with world.StartSolid: the segment starts inside a solid brush. The
//    sight trace's slab test accepts an entry fraction of 0 and reports the brush; the point world trace reports startsolid and
//    leaves the fraction at 1. Legitimate.
//  * world blocked, sight clear: 2 of 4000, both hits within 0.5 units of the segment's end (the world trace's surface epsilon).
//  * everything else agrees (1447 blocked by both, 2424 clear by both).
//
// Static model sight uses authored XModel collision surfaces; entity sight uses
// the source locational/priority gate and posed DObj collision, or authored
// physics/submodel sight geometry. Unsupported animated poses retain their
// explicit traps in the shared DObj kernels. Point traces also consume ordered
// col_prim_t lists supplied by the real proximity owner.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>col_context_t as the spawn visibility test builds it (005704d0 mask, 0053a5a0 pass entity 0x3ff): the mask, no
    /// primitive list, and the flags that turn the static model / locational passes on.</summary>
    internal readonly record struct SightContext(uint Mask, int PassEntityNum0 = 0x3ff, int PassEntityNum1 = 0x3ff,
        bool StaticModels = true, bool Locational = true, ReadOnlyMemory<byte>? PriorityMap = null,
        IReadOnlyList<T6ColPrim>? Primitives = null);

    /// <summary>traceWork_t members the sight functions read: the segment, and the box (a point trace has size and radius 0).</summary>
    sealed class SightWork
    {
        public readonly float[] Start = new float[3], End = new float[3], InvDelta = new float[3];
        public readonly float[] Size = new float[3], RadiusOffset = new float[3];
        public float Radius, OffsetZ, BoundingRadius;
        public bool IsPoint = true;
        public uint Contents;
        public float TraceFraction = 1.0f;
        public uint TraceContents;
        /// <summary>The terrain partitions the trace has tested already (each is tested once per trace).</summary>
        public readonly HashSet<int> VisitedPartitions = new();
    }

    // ===== t6mp 00441c10: SV_SightTracePoint(hit, start, end, ctx) =====
    // hit = CM_SightTracePoint(hit, ...); a brush or terrain hit blocks; then the static models (when ctx has them) and the
    // entities; the result is "nothing blocks".
    internal bool SV_SightTracePoint(ref int hit, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in SightContext ctx)
    {
        ValidateSightPrimitives(ctx);
        hit = CM_SightTracePoint(hit, start, end, ctx);                                         // 00441c2e 004357d0
        if (hit != 0)
            return false;
        if (ctx.StaticModels && !CM_PointTraceStaticModelsComplete(start, end, ctx.Mask))       // 00441c52 00659860
            return false;
        hit = SV_SightTracePointToEntities(start, end, ctx);                                    // 00441cc5 004472a0
        return hit == 0;
    }

    /// <summary>The point trace's work record: the segment and its reciprocal deltas (t6mp 005772f0).</summary>
    static SightWork NewPointSightWork(ReadOnlySpan<float> start, ReadOnlySpan<float> end, uint mask)
    {
        var tw = new SightWork { Contents = mask };
        start.CopyTo(tw.Start);
        end.CopyTo(tw.End);
        for (int i = 0; i < 3; ++i)                                                             // 005772f0
        {
            float d = tw.Start[i] - tw.End[i];
            tw.InvDelta[i] = d != 0f ? 1.0f / d : 0f;
        }
        return tw;
    }

    // ===== t6mp 004357d0 (server 0065b400): CM_SightTracePoint(oldHitNum, start, end, ctx) =====
    // The brush number + 1 of what blocks (a leaf brush; numBrushes + 1 + aabb index for terrain), 0 for nothing.
    internal int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in SightContext ctx)
    {
        ValidateSightPrimitives(ctx);
        return CM_SightTracePoint(oldHitNum, NewPointSightWork(start, end, ctx.Mask), ctx);
    }

    // The same trace with the trace_t fraction CG_SightTracePoint hands its caller (SND_Trace's trim ray reads it): the
    // entry fraction of what blocks, 1 when nothing does.
    internal int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in SightContext ctx,
        out float fraction)
    {
        ValidateSightPrimitives(ctx);
        SightWork tw = NewPointSightWork(start, end, ctx.Mask);
        int hit = CM_SightTracePoint(oldHitNum, tw, ctx);
        fraction = hit != 0 ? tw.TraceFraction : 1.0f;
        return hit;
    }

    int CM_SightTracePoint(int oldHitNum, SightWork tw, in SightContext ctx)
    {
        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        uint info = clipMap + (uint)L.clipMap_t.info;
        uint brushes = m.U32(info + (uint)L.ClipInfo.brushes);
        int numBrushes = m.U16(info + (uint)L.ClipInfo.numBrushes);
        if (oldHitNum > 0 && oldHitNum - 1 < numBrushes &&
            CM_SightTracePointThroughBrush(tw, brushes + (uint)((oldHitNum - 1) * L.cbrush_t.Size)))
            return oldHitNum;                                                                   // 004358f3 006f1dc0
        if (ctx.Primitives is { Count: > 0 } primitives)
            return CM_SightTracePointThroughPrimitives(tw, primitives, clipMap, info, brushes, numBrushes);
        return CM_SightTraceThroughTree(tw, 0, tw.Start, tw.End);                               // 00435cfe 005d4c90
    }

    // Actual ZM005c1230: nprims==0 retains the BSP walk. Nonzero lists are
    // authoritative, ordered brush/tree records, not a hint to a second BSP walk.
    void ValidateSightPrimitives(in SightContext ctx)
    {
        if (ctx.Primitives is not { Count: > 0 } primitives) return;
        XMemory m = Database.Memory;
        uint map = LevelClipMapHeader();
        int brushes = m.U16(map + (uint)L.clipMap_t.info + (uint)L.ClipInfo.numBrushes);
        int trees = m.I32(map + (uint)L.clipMap_t.aabbTreeCount);
        foreach (T6ColPrim primitive in primitives)
            if (primitive.Index < 0 || primitive.Index >= (primitive.Type == 0 ? trees : brushes))
                throw Trap(0x005c1230, "CM_SightTracePoint: primitive belongs to no current clip-map tree/brush");
    }

    int CM_SightTracePointThroughPrimitives(SightWork tw, IReadOnlyList<T6ColPrim> primitives,
        uint map, uint info, uint brushes, int numBrushes)
    {
        XMemory m = Database.Memory;
        uint trees = m.U32(map + (uint)L.clipMap_t.aabbTrees);
        uint materials = m.U32(info + (uint)L.ClipInfo.materials);
        var trace = new SightTrace();
        foreach (T6ColPrim primitive in primitives)
        {
            if (primitive.Type != 0)
            {
                uint brush = brushes + (uint)(primitive.Index * L.cbrush_t.Size);
                if ((tw.Contents & m.U32(brush + (uint)L.cbrush_t.contents)) != 0)
                {
                    int hit = CM_SightTraceThroughBrush(tw, brush, primitive.Index);
                    if (hit != 0) return hit;
                }
                continue;
            }
            uint tree = trees + (uint)(primitive.Index * L.CollisionAabbTree.Size);
            uint material = materials + (uint)(m.U16(tree + (uint)L.CollisionAabbTree.materialIndex) * L.ClipMaterial.Size);
            if ((tw.Contents & m.U32(material + (uint)L.ClipMaterial.contentFlags)) == 0) continue;
            bool overlap = true;
            for (uint axis = 0; axis < 3; ++axis)
            {
                float center = m.F32(tree + axis * 4), half = m.F32(tree + 0x10 + axis * 4);
                float start = tw.Start[axis], end = tw.End[axis];
                float min = end <= start ? end : start, max = end <= start ? start : end;
                // Native COMISS/JB rejects unordered bounds as well as misses.
                overlap &= center + half >= min && max >= center - half;
            }
            if (!overlap) continue;
            CM_TraceThroughAabbTree(tw, tree, trace);
            if (trace.Fraction < 1f) return numBrushes + 1; // ZM005c1730, independent of tree index
        }
        return 0;
    }

    // ---- the ray / box slab test every sight function repeats ----
    // Two passes (the box minimum with scale -1, the maximum with +1) over the axes: the segment's entry / exit fractions.
    // Returns false when the segment misses the box (006f1dc0, 0046a440, 0067d870 share it; the radius offset is 0).
    static bool SightSlabs(SightWork tw, ReadOnlySpan<float> boxMins, ReadOnlySpan<float> boxMaxs, ref float enter, ref float leave,
        bool radiusOffset = false)
    {
        for (int side = 0; side < 2; ++side)
        {
            float scale = side == 0 ? -1.0f : 1.0f;
            ReadOnlySpan<float> box = side == 0 ? boxMins : boxMaxs;
            for (int i = 0; i < 3; ++i)
            {
                float d0 = (tw.Start[i] - box[i]) * scale;
                float d1 = (tw.End[i] - box[i]) * scale;
                if (radiusOffset)                                                               // 0067d8d7 subss [eax]
                {
                    d0 -= tw.RadiusOffset[i];
                    d1 -= tw.RadiusOffset[i];
                }
                if (d0 > 0f)
                {
                    if (d1 > 0f)
                        return false;
                    float t = tw.InvDelta[i] * d0 * scale;
                    if (t >= leave)
                        return false;
                    if (enter - t < 0f)
                        enter = t;
                }
                else if (d1 > 0f)
                {
                    float t = tw.InvDelta[i] * d0 * scale;
                    if (enter >= t)
                        return false;
                    if (t - leave < 0f)
                        leave = t;
                }
            }
        }
        return true;
    }

    /// <summary>The brush's planes against the segment (CM_SightTraceThroughBrush's second half): false when it misses; enter /
    /// leave narrowed.</summary>
    bool SightBrushPlanes(SightWork tw, uint brush, ref float enter, ref float leave)
    {
        XMemory m = Database.Memory;
        uint numSides = m.U32(brush + (uint)L.cbrush_t.numsides);
        uint side = m.U32(brush + (uint)L.cbrush_t.sides);
        for (; numSides != 0; --numSides, side += (uint)L.cbrushside_t.Size)
        {
            uint plane = m.U32(side + (uint)L.cbrushside_t.plane);
            float nx = m.F32(plane), ny = m.F32(plane + 4), nz = m.F32(plane + 8), dist = m.F32(plane + 12);
            dist = MathF.Abs(tw.OffsetZ * nz) + (dist + tw.Radius);                             // 0067da02 .. 0067da30
            float d0 = (nx * tw.Start[0] + tw.Start[1] * ny + tw.Start[2] * nz) - dist;
            float d1 = (tw.End[0] * nx + tw.End[1] * ny + tw.End[2] * nz) - dist;
            if (d0 > 0f)
            {
                if (d1 > 0f)
                    return false;
                float t = d0 - d1;
                if (d0 > t * enter)
                {
                    enter = d0 / t;
                    if (enter >= leave)
                        return false;
                }
            }
            else if (d1 > 0f)
            {
                float t = d0 - d1;
                if (d0 > t * leave)
                {
                    leave = d0 / t;
                    if (enter >= leave)
                        return false;
                }
            }
        }
        return true;
    }

    Span<float> BrushBounds(uint brush, Span<float> buffer)
    {
        XMemory m = Database.Memory;
        for (int i = 0; i < 3; ++i)
        {
            buffer[i] = m.F32(brush + (uint)L.cbrush_t.mins + (uint)(i * 4));
            buffer[3 + i] = m.F32(brush + (uint)L.cbrush_t.maxs + (uint)(i * 4));
        }
        return buffer;
    }

    // ===== t6mp 006f1dc0 (server 00659e00): CM_SightTracePointThroughBrush(extents, brush) =====
    bool CM_SightTracePointThroughBrush(SightWork tw, uint brush)
    {
        Span<float> b = stackalloc float[6];
        BrushBounds(brush, b);
        float enter = 0f, leave = 1.0f;
        if (!SightSlabs(tw, b[..3], b[3..], ref enter, ref leave))
            return false;
        return SightBrushPlanes(tw, brush, ref enter, ref leave);
    }

    // ===== t6mp 0067d870 (server 00659b50): CM_SightTraceThroughBrush(tw, brush, brushNum, trace) =====
    // brushNum + 1 when the segment goes through the brush (the trace gets the entry fraction and the brush contents), else 0.
    int CM_SightTraceThroughBrush(SightWork tw, uint brush, int brushNum)
    {
        Span<float> b = stackalloc float[6];
        BrushBounds(brush, b);
        float enter = 0f, leave = 1.0f;
        if (!SightSlabs(tw, b[..3], b[3..], ref enter, ref leave, radiusOffset: true))
            return 0;
        if (!SightBrushPlanes(tw, brush, ref enter, ref leave))
            return 0;
        tw.TraceContents = Database.Memory.U32(brush + (uint)L.cbrush_t.contents);              // 0067daf8
        tw.TraceFraction = enter;
        return brushNum + 1;
    }

    // ===== t6mp 005d4c90 (server): CM_SightTraceThroughTree(tw, num, p1, p2, trace) =====
    int CM_SightTraceThroughTree(SightWork tw, int num, ReadOnlySpan<float> start, ReadOnlySpan<float> end)
    {
        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        uint nodes = m.U32(clipMap + (uint)L.clipMap_t.nodes);
        Span<float> p1 = stackalloc float[3];
        start.CopyTo(p1);
        Span<float> mid = stackalloc float[3];
        while (num >= 0)                                                                        // 005d4cc3
        {
            uint node = nodes + (uint)(num * L.cNode_t.Size);
            uint plane = m.U32(node);
            float dist = m.F32(plane + 12);
            byte type = m.U8(plane + 16);
            float d1, d2, offset;
            if (type < 3)
            {
                d1 = p1[type] - dist;
                d2 = end[type] - dist;
                offset = tw.Size[type] + 0.125f;
            }
            else
            {
                float nx = m.F32(plane), ny = m.F32(plane + 4), nz = m.F32(plane + 8);
                d1 = (nx * p1[0] + ny * p1[1] + nz * p1[2]) - dist;
                d2 = (nx * end[0] + end[1] * ny + end[2] * nz) - dist;
                offset = tw.IsPoint ? 0.125f : tw.BoundingRadius + 0.125f;                      // 005d4d6b
            }
            float diff = d2 - d1;
            float min = diff >= 0f ? d1 : d2;
            if (min >= offset)
            {
                num = m.I16(node + 4);
                continue;
            }
            float max = d1 - d2 >= 0f ? d1 : d2;
            if (-offset >= max)
            {
                num = m.I16(node + 6);
                continue;
            }
            float frac1, frac2;
            int side;
            float absDiff = MathF.Abs(diff);
            if (absDiff > 4.76837158203125e-07f)
            {
                float a = diff >= 0f ? -d1 : d1;
                float inv = 1.0f / absDiff;
                frac1 = (a - offset) * inv;
                frac2 = (a + offset) * inv;
                side = diff < 0f ? 0 : 1;
            }
            else
            {
                frac1 = 0f;
                frac2 = 1.0f;
                side = 0;
            }
            if (1.0f - frac2 < 0f)
                frac2 = 1.0f;
            for (int i = 0; i < 3; ++i)
                mid[i] = (end[i] - p1[i]) * frac2 + p1[i];
            int r = CM_SightTraceThroughTree(tw, m.I16(node + 4 + (uint)(side * 2)), p1, mid);
            if (r != 0)
                return r;
            if (frac1 < 0f)
                frac1 = 0f;
            for (int i = 0; i < 3; ++i)
                p1[i] = (end[i] - p1[i]) * frac1 + p1[i];
            side ^= 1;
            num = m.I16(node + 4 + (uint)(side * 2));
        }
        uint leaf = m.U32(clipMap + (uint)L.clipMap_t.leafs) + (uint)((-1 - num) * L.cLeaf_s.Size);   // 005d4f3e
        return CM_SightTraceThroughLeaf(tw, leaf);                                              // 005d4f51 008864c0
    }

    // ===== t6mp 008864c0 (server): CM_SightTraceThroughLeaf(tw, leaf, trace) =====
    int CM_SightTraceThroughLeaf(SightWork tw, uint leaf)
    {
        XMemory m = Database.Memory;
        if ((tw.Contents & m.U32(leaf + (uint)L.cLeaf_s.brushContents)) != 0)
        {
            int hit = CM_SightTraceThroughLeafBrushes(tw, leaf);                                // 008864d6 008863f0
            if (hit != 0)
                return hit;
        }
        if ((tw.Contents & m.U32(leaf + (uint)L.cLeaf_s.terrainContents)) == 0)
            return 0;                                                                           // 008864ec
        uint clipMap = LevelClipMapHeader();
        uint trees = m.U32(clipMap + (uint)L.clipMap_t.aabbTrees);
        int first = m.U16(leaf + (uint)L.cLeaf_s.firstCollAabbIndex), count = m.U16(leaf + (uint)L.cLeaf_s.collAabbCount);
        var trace = new SightTrace { Fraction = tw.TraceFraction, Contents = tw.TraceContents };
        for (int k = 0; k < count; ++k)                                                         // 008864f2
        {
            CM_TraceThroughAabbTree(tw, trees + (uint)((first + k) * L.CollisionAabbTree.Size), trace);   // 0088650c 0065fa30
            if (trace.Fraction != 1.0f)                                                         // 00886519 (also true for a NaN)
            {
                tw.TraceFraction = trace.Fraction;
                tw.TraceContents = trace.Contents;
                return m.U16(clipMap + (uint)L.clipMap_t.info + (uint)L.ClipInfo.numBrushes) + first + k + 1;   // 00886543
            }
        }
        return 0;
    }

    // ===== t6mp 008863f0: the leaf's bounds against the segment, then its leaf brush nodes =====
    int CM_SightTraceThroughLeafBrushes(SightWork tw, uint leaf)
    {
        XMemory m = Database.Memory;
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            mins[i] = m.F32(leaf + (uint)L.cLeaf_s.mins + (uint)(i * 4)) - tw.Size[i];
            maxs[i] = m.F32(leaf + (uint)L.cLeaf_s.maxs + (uint)(i * 4)) + tw.Size[i];
        }
        float enter = 0f, leave = 1.0f;
        if (!SightSlabs(tw, mins, maxs, ref enter, ref leave))                                  // 00886476 0046a440
            return 0;
        uint nodes = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.info + (uint)L.ClipInfo.leafbrushNodes);
        uint node = nodes + m.U32(leaf + (uint)L.cLeaf_s.leafBrushNode) * (uint)L.cLeafBrushNode_s.Size;
        return CM_SightTraceThroughLeafBrushNode_r(tw, node, tw.Start, tw.End);                 // 008864a5 008860e0
    }

    // ===== t6mp 008860e0: CM_SightTraceThroughLeafBrushNode_r(tw, node, p1, p2, trace) =====
    int CM_SightTraceThroughLeafBrushNode_r(SightWork tw, uint node, ReadOnlySpan<float> start, ReadOnlySpan<float> end)
    {
        XMemory m = Database.Memory;
        Span<float> p1 = stackalloc float[3];
        start.CopyTo(p1);
        if ((tw.Contents & m.U32(node + (uint)L.cLeafBrushNode_s.contents)) == 0)
            return 0;
        uint brushes = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.info + (uint)L.ClipInfo.brushes);
        Span<float> mid = stackalloc float[3];
        while (true)
        {
            short count = m.I16(node + (uint)L.cLeafBrushNode_s.leafBrushCount);
            if (count > 0)
            {
                uint list = m.U32(node + (uint)L.cLeafBrushNode_s.data);
                for (int i = 0; i < count; ++i)
                {
                    ushort index = m.U16(list + (uint)(i * 2));
                    uint brush = brushes + (uint)(index * L.cbrush_t.Size);
                    if ((tw.Contents & m.U32(brush + (uint)L.cbrush_t.contents)) == 0)
                        continue;
                    int hit = CM_SightTraceThroughBrush(tw, brush, index);                      // 008863c7 0067d870
                    if (hit != 0)
                        return hit;
                }
                return 0;
            }
            if (count < 0)
            {
                int hit = CM_SightTraceThroughLeafBrushNode_r(tw, node + (uint)L.cLeafBrushNode_s.Size, p1, end);
                if (hit != 0)
                    return hit;
            }
            int axis = m.U8(node + (uint)L.cLeafBrushNode_s.axis);
            float dist = m.F32(node + (uint)L.cLeafBrushNode_s.data);
            float range = m.F32(node + (uint)L.cLeafBrushNode_s.data + 4);
            float a = p1[axis] - dist;
            float b = end[axis] - dist;
            float margin = (tw.Size[axis] + 0.125f) - range;
            float max = a - b >= 0f ? a : b;
            float diff = b - a;
            float min = diff >= 0f ? a : b;
            uint next;
            if (min >= margin)
            {
                if (-margin >= max)
                    return 0;
                next = node + m.U16(node + (uint)L.cLeafBrushNode_s.data + CLBN_childOffset0) * (uint)L.cLeafBrushNode_s.Size;
            }
            else if (-margin >= max)
            {
                next = node + m.U16(node + (uint)L.cLeafBrushNode_s.data + CLBN_childOffset0 + 2) * (uint)L.cLeafBrushNode_s.Size;
            }
            else
            {
                float absDiff = MathF.Abs(diff);
                float frac1, frac2;
                int side;
                if (absDiff > 4.76837158203125e-07f)
                {
                    float aa = diff >= 0f ? -a : a;
                    float inv = 1.0f / absDiff;
                    frac1 = (aa - margin) * inv;
                    frac2 = (aa + margin) * inv;
                    side = diff < 0f ? 0 : 1;
                }
                else
                {
                    frac1 = 0f;
                    frac2 = 1.0f;
                    side = 0;
                }
                if (1.0f - frac2 < 0f)
                    frac2 = 1.0f;
                for (int i = 0; i < 3; ++i)
                    mid[i] = (end[i] - p1[i]) * frac2 + p1[i];
                uint child = node + m.U16(node + (uint)L.cLeafBrushNode_s.data + CLBN_childOffset0 + (uint)(side * 2)) * (uint)L.cLeafBrushNode_s.Size;
                int hit = CM_SightTraceThroughLeafBrushNode_r(tw, child, p1, mid);
                if (hit != 0)
                    return hit;
                if (frac1 < 0f)
                    frac1 = 0f;
                for (int i = 0; i < 3; ++i)
                    p1[i] = (end[i] - p1[i]) * frac1 + p1[i];
                next = node + m.U16(node + (uint)L.cLeafBrushNode_s.data + CLBN_childOffset0 + (uint)((1 - side) * 2)) * (uint)L.cLeafBrushNode_s.Size;
            }
            node = next;
            if ((tw.Contents & m.U32(node + (uint)L.cLeafBrushNode_s.contents)) == 0)
                return 0;
        }
    }

    // ===== t6mp 00659860 (server): CM_PointTraceStaticModelsComplete(start, end, mask) =====
    // True when no static model blocks. The world sector tree's static model lists are walked along the segment.
    bool CM_PointTraceStaticModelsComplete(ReadOnlySpan<float> start, ReadOnlySpan<float> end, uint mask)
    {
        Span<float> p1 = stackalloc float[3];
        start.CopyTo(p1);
        return PointTraceStaticModels_r(start, end, mask, 1, p1);                               // 006598de 008879e0
    }

    bool PointTraceStaticModels_r(ReadOnlySpan<float> fullStart, ReadOnlySpan<float> end, uint mask, int sector, Span<float> p1)
    {
        EnsureWorldSectorsMapped();
        var tw = new SightWork { Contents = mask };
        fullStart.CopyTo(tw.Start);
        end.CopyTo(tw.End);
        for (int i = 0; i < 3; ++i)
        {
            float d = tw.Start[i] - tw.End[i];
            tw.InvDelta[i] = d != 0f ? 1.0f / d : 0f;
        }
        return PointTraceStaticModelsSector(tw, mask, sector, p1, end);
    }

    bool PointTraceStaticModelsSector(SightWork tw, uint mask, int sector, Span<float> p1, ReadOnlySpan<float> end)
    {
        XMemory m = Database.Memory;
        uint s = WSector(sector);
        if ((mask & mem.U32(s + WS_contentsStaticModels)) == 0)
            return true;
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3], mid = stackalloc float[3];
        while (true)
        {
            uint modelList = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.staticModelList);
            for (int idx = mem.U16(s + WS_staticModels); idx != 0; idx = staticModelNext_[idx - 1])
            {
                uint model = modelList + (uint)((idx - 1) * L.cStaticModel_s.Size);
                bool contentsZero = m.U32(model + (uint)L.cStaticModel_s.contents) == 0;
                if (contentsZero && (mask & 1) != 0)
                    continue;
                for (int i = 0; i < 3; ++i)
                {
                    mins[i] = m.F32(model + (uint)L.cStaticModel_s.absmin + (uint)(i * 4));
                    maxs[i] = m.F32(model + (uint)L.cStaticModel_s.absmax + (uint)(i * 4));
                }
                float enter = 0f, leave = 1.0f;
                if (SightSlabs(tw, mins, maxs, ref enter, ref leave) &&
                    !StaticModelSightComplete(m, model, tw.Start, tw.End, mask))
                    return false;
            }
            int axis = mem.U16(s + WS_axis);
            float dist = mem.F32(s + WS_dist);
            float a = p1[axis] - dist;
            float b = end[axis] - dist;
            int next;
            if (a * b >= 0f)
            {
                float min = b - a >= 0f ? a : b;
                next = min >= 0f ? mem.U16(s + WS_child0) : mem.U16(s + WS_child1);
            }
            else
            {
                float frac = a / (a - b);
                for (int i = 0; i < 3; ++i)
                    mid[i] = (end[i] - p1[i]) * frac + p1[i];
                int first = b < 0f ? 0 : 1;
                int firstChild = mem.U16(s + (uint)(first == 0 ? WS_child0 : WS_child1));
                if (!PointTraceStaticModelsSector(tw, mask, firstChild, p1, mid))
                    return false;
                mid.CopyTo(p1);
                next = mem.U16(s + (uint)(first == 0 ? WS_child1 : WS_child0));
            }
            sector = next;
            s = WSector(sector);
            if ((mask & mem.U32(s + WS_contentsStaticModels)) == 0)
                return true;
        }
    }

    // ===== t6mp 004472a0: SV_SightTracePointToEntities (8883f0) =====
    // The first entity along the segment that blocks (non-zero), 0 for none.
    int SV_SightTracePointToEntities(ReadOnlySpan<float> start, ReadOnlySpan<float> end, in SightContext ctx)
    {
        EnsureWorldSectorsMapped();
        return SightEntities_r(ctx, 1, start, end, start, end);
    }

    int SightEntities_r(in SightContext ctx, int sector, ReadOnlySpan<float> p1, ReadOnlySpan<float> p2,
        ReadOnlySpan<float> start, ReadOnlySpan<float> end)
    {
        uint s = WSector(sector);
        if ((ctx.Mask & mem.U32(s + WS_contentsEntities)) == 0)
            return 0;
        int axis = mem.U16(s + WS_axis);
        float dist = mem.F32(s + WS_dist);
        float a = p1[axis] - dist;
        float b = p2[axis] - dist;
        if (a * b >= 0f)
        {
            float min = b - a >= 0f ? a : b;
            int child = min >= 0f ? mem.U16(s + WS_child0) : mem.U16(s + WS_child1);
            int r = SightEntities_r(ctx, child, p1, p2, start, end);
            if (r != 0)
                return r;
        }
        else
        {
            Span<float> mid = stackalloc float[3];
            float frac = a / (a - b);
            for (int i = 0; i < 3; ++i)
                mid[i] = (p2[i] - p1[i]) * frac + p1[i];
            int first = b < 0f ? 0 : 1;
            int r = SightEntities_r(ctx, mem.U16(s + (uint)(first == 0 ? WS_child0 : WS_child1)), p1, mid, start, end);
            if (r != 0)
                return r;
            r = SightEntities_r(ctx, mem.U16(s + (uint)(first == 0 ? WS_child1 : WS_child0)), mid, p2, start, end);
            if (r != 0)
                return r;
        }
        for (int e = mem.U16(s + WS_entities); e != 0; e = mem.U16(SvEnt(e - 1) + SE_next))
        {
            int hit = SV_SightTracePointToEntity(ctx, e - 1, start, end);                       // 0088853b 004223a0
            if (hit != 0)
                return hit;
        }
        return 0;
    }

    // ===== t6mp 004223a0: SV_SightTracePointToEntity(ctx, entnum) =====
    // Source server 0069f5d0: the original segment, never the sector traversal's split segment.
    internal int SV_SightTracePointToEntity(in SightContext ctx, int entnum,
        ReadOnlySpan<float> start, ReadOnlySpan<float> end)
    {
        uint ent = T6GameMemory.Ent(entnum);
        if ((ctx.Mask & mem.U32(ent + GE.r_contents)) == 0)
            return 0;
        int[] pass = [ctx.PassEntityNum0, ctx.PassEntityNum1];
        foreach (int p in pass)
        {
            if (p == 0x3ff)
                continue;
            if (entnum == p)
                return 0;
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            if (owner != 0 && owner - 1 == p)
                return 0;
        }
        byte flags = mem.U8(ent + GE.r_svFlags);
        T6ServerDObj? obj = Com_GetServerDObj(mem.I32(ent + GE.s_number));
        if (ctx.Locational && (flags & 6) != 0 && ((flags & 2) == 0 || ctx.PriorityMap.HasValue) && obj != null)
        {
            if ((flags & 4) == 0 && ctx.PriorityMap!.Value.Length < HitLocCount)
                throw new ArgumentException("Sight priority map must contain every hit-location classification.", nameof(ctx));
            if ((flags & 4) != 0 && (DObjGetContents(obj) & ctx.Mask) == 0) return 0;
            Span<float> lo = stackalloc float[3], hi = stackalloc float[3], inv = stackalloc float[3];
            bool client = mem.U32(ent + GE.client) != 0;
            for (int i = 0; i < 3; ++i)
            {
                float origin = mem.F32(ent + GE.r_currentOrigin + (uint)i * 4);
                lo[i] = origin + ((flags & 4) != 0 ? -obj.Radius : client ? LocationalClientMins[i] : LocationalMins[i]);
                hi[i] = origin + ((flags & 4) != 0 ? obj.Radius : client ? LocationalClientMaxs[i] : LocationalMaxs[i]);
                inv[i] = start[i] == end[i] ? 0f : 1f / (start[i] - end[i]);
            }
            if (!IntersectExtentsAabb(start, end, inv, lo, hi, 1f)) return 0;
            var trace = T6Trace.Clear;
            System.Numerics.Vector3 a = new(start[0], start[1], start[2]), b = new(end[0], end[1], end[2]);
            if ((flags & 4) != 0) TraceDObjGeometry(ent, obj, a, b, ctx.Mask, ref trace);
            else TracePlayerDObj(ent, obj, a, b, ref trace, priorityMap: ctx.PriorityMap!.Value.Span);
            return trace.Fraction < 1f ? -1 : 0;
        }
        uint model;
        if (obj == null)
        {
            if (mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) == 0) return 0;
            model = SV_ClipHandleForEntity(ent);
        }
        else
        {
            // Point sight does not use the movement/capsule driver's temporary player hull.
            XMemory z = Database.Memory;
            if (obj.Models.Length == 0 || obj.Models[0] == 0 || z.U8(obj.Models[0] + L.XModel.numCollmaps) == 0) return 0;
            tempPhysCollmap_ = z.U32(z.U32(obj.Models[0] + L.XModel.collmaps));
            if (tempPhysCollmap_ == 0) return 0;
            model = PhysCollmapModelHandle;
        }
        Span<float> position = stackalloc float[3], angles = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            position[i] = mem.F32(ent + GE.r_currentOrigin + (uint)i * 4);
            angles[i] = mem.F32(ent + GE.r_currentAngles + (uint)i * 4);
        }
        return CM_TransformedBoxSightTrace(start, end, [0f, 0f, 0f], [0f, 0f, 0f], model, ctx.Mask, position, angles) != 0 ? -1 : 0;
    }
}
