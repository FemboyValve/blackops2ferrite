using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// cm_trace: the stationary box test the server game asks of a clip handle (SV_EntityContact: "does this box touch that
// entity's collision model?"). CM_TransformedBoxTraceExternal -> CM_TransformedBoxTrace -> CM_Trace with start == end:
// the tests of the box against the model (CM_TestInLeafBrushNode / CM_TestBoxInBrush for a brush model,
// CM_TestCapsuleInCapsule for the temp box model), read from the level's clipMap_t in zone memory (the structures
// CM_TestBoxInBrush & co. walk: cmodel leaf -> cLeafBrushNode_s tree -> cbrush_t / cplane_s).
//
// The physics collision map handle 0x4000 (an entity whose server DObj's first model has XModel collmaps, SV_ClipHandleForEntity
// 0060c480) tests the box against that PhysGeomList's brushes (CM_TestInPhysCollmap 00885170: T6PhysCollmapTrace).
//
// What is not ported traps loudly: the world model's CM_PositionTest (the BSP walk), a rotated model
// (CM_TransformedBoxTraceRotated) and terrain (CM_MeshTestInLeaf, aabb-tree triangles).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The model handle CM_TempBoxModel returns (an entity's own mins / maxs as a model).</summary>
    const uint TempBoxModelHandle = 0x3fff;

    /// <summary>The model handle SV_ClipHandleForEntity returns for a DObj's physics collision map (00605233).</summary>
    const uint PhysCollmapModelHandle = 0x4000;

    // The thread info's physics-collision-map cell (00605220 stores XModel.collmaps[0], a PhysGeomList, for handle 0x4000).
    uint tempPhysCollmap_;

    /// <summary>The PhysGeomList the handle-0x4000 traces walk (the cell's content, tw + 0xe0 -> cell in 008852eb / 00885179).</summary>
    uint PhysCollmapGeomList()
    {
        if (tempPhysCollmap_ == 0)
            throw Trap(0x008852eb, "CM_TraceThroughPhysCollmap: no physics collision map is selected (SV_ClipHandleForEntity 0060c480 did not run)");
        return tempPhysCollmap_;
    }

    // The thread info's box_model / box_brush (CM_TempBoxModel 00502710 fills them; retail keeps them per thread).
    readonly float[] tempBoxMins_ = new float[3], tempBoxMaxs_ = new float[3];
    uint tempBoxContents_;

    // ===== t6mp 00502710: CM_TempBoxModel(mins, maxs, contents) =====
    // box_model mins / maxs and box_brush mins / maxs / contents; the handle is 0x3fff.
    uint CM_TempBoxModel(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, uint contents)
    {
        mins.CopyTo(tempBoxMins_);
        maxs.CopyTo(tempBoxMaxs_);
        tempBoxContents_ = contents;
        return TempBoxModelHandle;
    }

    // ===== t6mp 006e99e0: CM_TransformedBoxTraceExternal(results, mins, maxs, model, origin, angles) =====
    // memset(results, 0), results->fraction = 1, then CM_TransformedBoxTrace(results, 0, 0, mins, maxs, model, -1, origin,
    // angles) (00481bb0). SV_EntityContact reads one member of the result, allsolid, which is what this returns.
    bool CM_TransformedBoxTraceExternal(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, uint model,
        ReadOnlySpan<float> origin, ReadOnlySpan<float> angles)
    {
        bool rotated = angles[0] != 0f || angles[1] != 0f || angles[2] != 0f;
        bool submodelTerrain = false;
        if (model != 0 && model != TempBoxModelHandle && model != PhysCollmapModelHandle)
        {
            uint header = LevelClipMapHeader(); var m = Database.Memory;
            if (model < m.U32(header+L.clipMap_t.numSubModels))
            {
                uint leaf = m.U32(header+L.clipMap_t.cmodels)+model*(uint)L.cmodel_t.Size+L.cmodel_t.leaf;
                submodelTerrain = m.U32(leaf+L.cLeaf_s.terrainContents)!=0 && m.U16(leaf+L.cLeaf_s.collAabbCount)!=0;
            }
        }
        // Unrotated brush-only contact retains the original direct zone-memory
        // position kernel below. Rotation or terrain uses the complete CM owner.
        if (model != 0 && model != TempBoxModelHandle && model != PhysCollmapModelHandle && (rotated || submodelTerrain))
        {
            var trace = new T6Trace(1f,System.Numerics.Vector3.Zero,0,T6TraceHitType.None,EntityNone,false,false,false,0);
            CM_TransformedSubmodelTrace(System.Numerics.Vector3.Zero,System.Numerics.Vector3.Zero,
                new(mins[0],mins[1],mins[2]),new(maxs[0],maxs[1],maxs[2]),model,0xffffffffu,
                new(origin[0],origin[1],origin[2]),new(angles[0],angles[1],angles[2]),ref trace);
            return trace.AllSolid;
        }
        // 00481bd0..00481c1b: angles all zero (ucomiss), else the rotated path (00481d77).
        if (angles[0] != 0f || angles[1] != 0f || angles[2] != 0f)
        {
            // 00481d77: AnglesToAxis (004d01f0), then CM_TransformedBoxTraceRotated (006b5260): the box is re-centred on its
            // middle and its position (start == end == 0) taken into the model's axes: start' = axis * ((mid + 0) - origin).
            // (The hit normal is rotated back only for a trace that moved: 006b5519; a contact test reads allsolid.)
            Span<float> axis = stackalloc float[9];
            Span<float> rotatedMins = stackalloc float[3], rotatedMaxs = stackalloc float[3], offset = stackalloc float[3], rotatedStart = stackalloc float[3];
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(angles, axis);                                    // 00481d7d
            for (int i = 0; i < 3; ++i)
            {
                float mid = (maxs[i] + mins[i]) * 0.5f;                                         // 006b52d7
                rotatedMaxs[i] = maxs[i] - mid;
                rotatedMins[i] = mins[i] - mid;
                offset[i] = (mid + 0f) - origin[i];
            }
            for (int i = 0; i < 3; ++i)
                rotatedStart[i] = offset[0] * axis[i * 3] + offset[1] * axis[i * 3 + 1] + offset[2] * axis[i * 3 + 2];   // 006b53ab..006b54ee
            return CM_TraceStationary(rotatedStart, rotatedMins, rotatedMaxs, model, 0xffffffffu);   // 006b550b 00556490
        }
        // The box is re-centred on its middle and moved into the model's space (start == end == 0):
        // mins' / maxs' = mins / maxs - mid, start' = (mid + 0) - origin.
        Span<float> localMins = stackalloc float[3], localMaxs = stackalloc float[3], start = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            float mid = (maxs[i] + mins[i]) * 0.5f;                                             // 00481c70
            localMaxs[i] = maxs[i] - mid;
            localMins[i] = mins[i] - mid;
            start[i] = (mid + 0f) - origin[i];
        }
        return CM_TraceStationary(start, localMins, localMaxs, model, 0xffffffffu);              // 00481d6a 00556490
    }

    // ===== t6mp 00556490 (server 00658dc0): CM_Trace with start == end =====
    // The traceWork_t members the stationary tests read (extents.start, size, radius, offsetZ, bounds, contents) and the
    // dispatch on the model handle. Returns trace->allsolid.
    bool CM_TraceStationary(ReadOnlySpan<float> start, ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs,
        uint model, uint brushmask)
    {
        var tw = new BoxTestWork { Contents = brushmask };
        for (int i = 0; i < 3; ++i)
        {
            float mid = (mins[i] + maxs[i]) * 0.5f;
            tw.Size[i] = maxs[i] - mid;
            tw.Start[i] = start[i] + mid;
        }
        tw.Radius = tw.Size[0] <= tw.Size[2] ? tw.Size[0] : tw.Size[2];
        tw.OffsetZ = tw.Size[2] - tw.Radius;
        // bounds: the start (== end) extents grown by the radius; z by the capsule's offset too.
        tw.Bounds0[0] = tw.Start[0] - tw.Radius;
        tw.Bounds1[0] = tw.Start[0] + tw.Radius;
        tw.Bounds0[1] = tw.Start[1] - tw.Radius;
        tw.Bounds1[1] = tw.Start[1] + tw.Radius;
        tw.Bounds0[2] = (tw.Start[2] - tw.OffsetZ) - tw.Radius;
        tw.Bounds1[2] = tw.Start[2] + tw.OffsetZ + tw.Radius;

        if (model == 0)
            throw Trap(0x00556ef0, "CM_PositionTest: a box against the world model (the BSP walk) is not ported");
        if (model == TempBoxModelHandle)
        {
            if ((tempBoxContents_ & tw.Contents) != 0)
                CM_TestCapsuleInCapsule(tw);                                                    // 00656cb0
            return tw.AllSolid;
        }
        if (model == PhysCollmapModelHandle)
        {
            // 0055690c..00556927: a fresh trace (not all-solid) -> CM_TestInPhysCollmap 00885170 over the box (start == end).
            var work = new T6PhysCollmapTrace.Work(tw.Start, tw.Start, tw.Radius, tw.OffsetZ, tw.Contents);
            var state = new T6EntityCapsuleTrace.State();
            T6PhysCollmapTrace.Test(Database.Memory, work, PhysCollmapGeomList(), state);
            return state.AllSolid;
        }

        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        if (model >= m.U32(clipMap + L.clipMap_t.numSubModels))
            throw Trap(0x00556490, $"CM_Trace: model {model} is out of range (retail tests the thread's box model)");
        uint leaf = m.U32(clipMap + L.clipMap_t.cmodels) + model * (uint)L.cmodel_t.Size + (uint)L.cmodel_t.leaf;
        // if (!allsolid && ((leaf.brushContents & contents) == 0 || CM_TestInLeafBrushNode(...) == 0)
        //     && (leaf.terrainContents & contents) != 0) CM_MeshTestInLeaf(...)
        if ((m.U32(leaf + L.cLeaf_s.brushContents) & tw.Contents) == 0 || !CM_TestInLeafBrushNode(tw, leaf))
        {
            // CM_MeshTestInLeaf (00655c00) starts with: no collision aabb trees in the leaf, nothing to test.
            if ((m.U32(leaf + L.cLeaf_s.terrainContents) & tw.Contents) != 0 && m.U16(leaf + L.cLeaf_s.collAabbCount) != 0)
                throw Trap(0x00655c00, "CM_MeshTestInLeaf: a box against a model's terrain (aabb tree) is not ported");
        }
        return tw.AllSolid;
    }

    /// <summary>The traceWork_t members of the stationary box tests, plus trace->allsolid.</summary>
    sealed class BoxTestWork
    {
        public uint Contents;
        public readonly float[] Start = new float[3], Size = new float[3], Bounds0 = new float[3], Bounds1 = new float[3];
        public float Radius, OffsetZ;
        public bool AllSolid;
    }

    // ===== t6mp 00656cb0 (server): CM_TestCapsuleInCapsule(tw, trace) =====
    // The box (a capsule: radius, offsetZ) against the temp box model taken as a capsule.
    void CM_TestCapsuleInCapsule(BoxTestWork tw)
    {
        float s0 = tw.Start[0], s1 = tw.Start[1], s2 = tw.Start[2];
        float fVar15 = tw.OffsetZ + s2;
        float fVar4 = s2 - tw.OffsetZ;
        float fVar10 = tempBoxMaxs_[2];
        float fVar6 = tempBoxMaxs_[0];
        float fVar5 = (fVar6 + tempBoxMins_[0]) * 0.5f;
        fVar6 -= fVar5;
        float fVar9 = (tempBoxMins_[2] + fVar10) * 0.5f;
        fVar10 -= fVar9;
        float fVar7 = (tempBoxMaxs_[1] + tempBoxMins_[1]) * 0.5f;
        if (fVar10 < fVar6)
            fVar6 = fVar10;
        fVar10 -= fVar6;
        fVar6 = tw.Radius + fVar6;
        float fVar12 = fVar5 - s0;
        float fVar13 = (fVar9 + fVar10) - fVar15;
        float fVar14 = fVar7 - s1;
        fVar6 *= fVar6;
        if (fVar6 <= fVar14 * fVar14 + fVar12 * fVar12 + fVar13 * fVar13)
        {
            fVar13 = fVar5 - s0;
            float fVar8 = fVar7 - s1;
            float fVar11 = (fVar9 + fVar10) - fVar4;
            if (fVar6 <= fVar8 * fVar8 + fVar13 * fVar13 + fVar11 * fVar11)
            {
                fVar15 = (fVar9 - fVar10) - fVar15;
                if (fVar6 <= fVar14 * fVar14 + fVar12 * fVar12 + fVar15 * fVar15)
                {
                    fVar4 = (fVar9 - fVar10) - fVar4;
                    if (fVar6 <= fVar8 * fVar8 + fVar13 * fVar13 + fVar4 * fVar4)
                    {
                        fVar4 = MathF.Abs(s2 - fVar9);
                        if ((tw.Size[2] + fVar10) - tw.Radius < fVar4)
                            return;
                        if (fVar6 <= (s1 - fVar7) * (s1 - fVar7) + (s0 - fVar5) * (s0 - fVar5))
                            return;
                    }
                }
            }
        }
        tw.AllSolid = true;
    }

    // cLeafBrushNodeChildren_t within the node data: dist, range (floats), childOffset[2] (ushorts at +8: t6mp 008843dd reads the
    // node + 0x10 / + 0x12).
    const uint CLBN_childOffset0 = 8;

    // ===== t6mp 00656b80 (server): CM_TestInLeafBrushNode(tw, leaf, trace) -> trace->allsolid =====
    bool CM_TestInLeafBrushNode(BoxTestWork tw, uint leaf)
    {
        XMemory m = Database.Memory;
        // the leaf's bounds against the box's: any axis apart ends it
        for (int i = 0; i < 3; ++i)
        {
            if (tw.Bounds1[i] <= m.F32(leaf + L.cLeaf_s.mins + (uint)(i * 4)) ||
                m.F32(leaf + L.cLeaf_s.maxs + (uint)(i * 4)) <= tw.Bounds0[i])
                return false;
        }
        uint clipMap = LevelClipMapHeader();
        uint nodes = m.U32(clipMap + L.clipMap_t.info + L.ClipInfo.leafbrushNodes);
        uint node = nodes + m.U32(leaf + L.cLeaf_s.leafBrushNode) * (uint)L.cLeafBrushNode_s.Size;
        if ((tw.Contents & m.U32(node + L.cLeafBrushNode_s.contents)) == 0)
            return tw.AllSolid;
        while (true)
        {
            short count = m.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            if (count != 0)
            {
                if (count > 0)
                {
                    TestLeafBrushes(tw, node, count);
                    return tw.AllSolid;
                }
                CM_TestInLeafBrushNode_r(tw, node + (uint)L.cLeafBrushNode_s.Size);
                if (tw.AllSolid)
                    return true;
            }
            int axis = m.U8(node + L.cLeafBrushNode_s.axis);
            float dist = m.F32(node + L.cLeafBrushNode_s.data);
            ushort offset;
            if (tw.Bounds0[axis] <= dist)
            {
                if (dist <= tw.Bounds1[axis])
                {
                    CM_TestInLeafBrushNode_r(tw, node + m.U16(node + L.cLeafBrushNode_s.data + CLBN_childOffset0) * (uint)L.cLeafBrushNode_s.Size);
                    if (tw.AllSolid)
                        return true;
                }
                offset = m.U16(node + L.cLeafBrushNode_s.data + CLBN_childOffset0 + 2);
            }
            else
            {
                offset = m.U16(node + L.cLeafBrushNode_s.data + CLBN_childOffset0);
            }
            node += offset * (uint)L.cLeafBrushNode_s.Size;
            if ((tw.Contents & m.U32(node + L.cLeafBrushNode_s.contents)) == 0)
                return tw.AllSolid;
        }
    }

    // ===== t6mp 00656a90 (server): CM_TestInLeafBrushNode_r(tw, node, trace) =====
    void CM_TestInLeafBrushNode_r(BoxTestWork tw, uint node)
    {
        XMemory m = Database.Memory;
        if ((tw.Contents & m.U32(node + L.cLeafBrushNode_s.contents)) == 0)
            return;
        while (true)
        {
            short count = m.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            if (count != 0)
            {
                if (count > 0)
                {
                    TestLeafBrushes(tw, node, count);
                    return;
                }
                CM_TestInLeafBrushNode_r(tw, node + (uint)L.cLeafBrushNode_s.Size);
                if (tw.AllSolid)
                    return;
            }
            int axis = m.U8(node + L.cLeafBrushNode_s.axis);
            float dist = m.F32(node + L.cLeafBrushNode_s.data);
            ushort offset;
            if (tw.Bounds0[axis] <= dist)
            {
                if (dist <= tw.Bounds1[axis])
                {
                    CM_TestInLeafBrushNode_r(tw, node + m.U16(node + L.cLeafBrushNode_s.data + CLBN_childOffset0) * (uint)L.cLeafBrushNode_s.Size);
                    if (tw.AllSolid)
                        return;
                }
                offset = m.U16(node + L.cLeafBrushNode_s.data + CLBN_childOffset0 + 2);
            }
            else
            {
                offset = m.U16(node + L.cLeafBrushNode_s.data + CLBN_childOffset0);
            }
            node += offset * (uint)L.cLeafBrushNode_s.Size;
            if ((tw.Contents & m.U32(node + L.cLeafBrushNode_s.contents)) == 0)
                return;
        }
    }

    // A leaf node's brushes (data.leaf.brushes: leafBrushCount ushort indices into cm.info.brushes): the first of the
    // box's contents that holds the box ends it.
    void TestLeafBrushes(BoxTestWork tw, uint node, int count)
    {
        XMemory m = Database.Memory;
        uint brushes = m.U32(LevelClipMapHeader() + L.clipMap_t.info + L.ClipInfo.brushes);
        uint list = m.U32(node + L.cLeafBrushNode_s.data);
        for (int i = 0; i < count; ++i)
        {
            uint brush = brushes + m.U16(list + (uint)(i * 2)) * (uint)L.cbrush_t.Size;
            if ((tw.Contents & m.U32(brush + L.cbrush_t.contents)) == 0)
                continue;
            CM_TestBoxInBrush(tw, brush);
            if (tw.AllSolid)
                return;
        }
    }

    // ===== t6mp 00656950 (server): CM_TestBoxInBrush(tw, brush, trace) =====
    // The brush's bounds hold the six axial planes; the sides are the others. The box is inside when it is behind
    // (dist + radius + |offsetZ * normal.z|) of every side.
    void CM_TestBoxInBrush(BoxTestWork tw, uint brush)
    {
        XMemory m = Database.Memory;
        if (!(tw.Bounds0[0] < m.F32(brush + L.cbrush_t.maxs) && tw.Bounds0[1] < m.F32(brush + L.cbrush_t.maxs + 4) &&
              tw.Bounds0[2] < m.F32(brush + L.cbrush_t.maxs + 8) && m.F32(brush + L.cbrush_t.mins) < tw.Bounds1[0] &&
              m.F32(brush + L.cbrush_t.mins + 4) < tw.Bounds1[1] && m.F32(brush + L.cbrush_t.mins + 8) < tw.Bounds1[2]))
            return;
        uint numSides = m.U32(brush + L.cbrush_t.numsides);
        uint side = m.U32(brush + L.cbrush_t.sides);
        for (; numSides != 0; --numSides, side += (uint)L.cbrushside_t.Size)
        {
            uint plane = m.U32(side + L.cbrushside_t.plane);
            float nx = m.F32(plane + L.cplane_s.normal), ny = m.F32(plane + L.cplane_s.normal + 4), nz = m.F32(plane + L.cplane_s.normal + 8);
            float dist = m.F32(plane + L.cplane_s.dist);
            float fVar12 = MathF.Abs(tw.OffsetZ * nz);
            if (0.0f < (nz * tw.Start[2] + tw.Start[0] * nx + ny * tw.Start[1]) - (dist + tw.Radius + fVar12))
                return;
        }
        tw.AllSolid = true;
    }
}
