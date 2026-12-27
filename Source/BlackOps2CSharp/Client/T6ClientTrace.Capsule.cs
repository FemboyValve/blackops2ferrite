using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The cgame capsule trace of a point: CG_TraceCapsule (t6zm 00554df0, t6mp 00655450, server 004c7e20) with zero
// extents, as AimTarget_IsTargetVisible (t6zm 006f2640) calls it with an empty col_context_t (t6zm 00609920: no
// static models, not locational).
//
//   1. the world: CM_Trace (the clip map only), hit type / id from the fraction (1.0: none, else entity 0x3fe);
//   2. unless the fraction is 0: CG_ClipMoveToEntities_r (server 004c7350) over the client entity collision tree,
//      each candidate through CG_ClipMoveToEntity (t6zm 007e4410, server 004c7030);
//   3. the glass clip (GlassesClient::ClipMoveTrace) only for a mask with bit 0x10.
//
// The entity pass walks the admitted centities in entity-number order, as CG_TracePoint (T6ClientTrace.cs) does:
// retail walks its sector tree, and the two differ only in which of two entities hit at exactly the same fraction is
// reported (a later hit must be strictly nearer).
// ============================================================================
internal sealed partial class T6ClientScriptWorld : IT6ClientEntityTracer
{
    /// <summary>
    /// Client-side entity half of <c>CG_TraceCapsule</c> for Pmove (<see cref="T6Ladder.CheckLadderMove"/>, mantle,
    /// stance clearance, etc.): traces the swept capsule against admitted client brushmodels, DObj physics collision
    /// maps (rotated into <see cref="CentPoseInPmove"/>), and temp boxes so entity ladders (e.g. TranZit bus / buildable
    /// ladders) and moving brushmodels match the server's <c>SV_TraceCapsuleEntities</c>.
    /// </summary>
    public void TraceCapsuleEntities(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum,
        uint contentMask, ref T6Trace trace)
    {
        if (trace.Fraction == 0.0f || entityOrder_.Count == 0) return;
        Span<float> half = [(maxs.X - mins.X) * 0.5f, (maxs.Y - mins.Y) * 0.5f, (maxs.Z - mins.Z) * 0.5f];
        Span<float> negHalf = [-half[0], -half[1], -half[2]];
        Span<float> centre = [(mins.X + maxs.X) * 0.5f, (mins.Y + maxs.Y) * 0.5f, (mins.Z + maxs.Z) * 0.5f];
        Span<float> a = [start.X + centre[0], start.Y + centre[1], start.Z + centre[2]];
        Span<float> b = [end.X + centre[0], end.Y + centre[1], end.Z + centre[2]];
        Span<float> inv = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
            inv[i] = a[i] - b[i] == 0.0f ? 0.0f : 1.0f / (a[i] - b[i]);
        Vector3 aVec = new(a[0], a[1], a[2]), bVec = new(b[0], b[1], b[2]);
        Vector3 halfVec = new(half[0], half[1], half[2]), negHalfVec = new(negHalf[0], negHalf[1], negHalf[2]);
        float radius = half[0] <= half[2] ? half[0] : half[2];
        float offsetZ = half[2] - radius;
        bool stationary = start == end;
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        traceDescriptions = null;
        try
        {
            foreach (int number in entityOrder_)
            {
                if (number >= 0x400 || number == passEntityNum || !entities.TryGetValue(number, out var ent)) continue;
                byte[] image = ent.Image;
                int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
                uint flags2 = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));
                if (type == 4 || (flags & 1) != 0 || (flags2 & 0x1000000) != 0) continue;
                uint[]? dobj = GjkClientDObj(number);
                if (GjkClipsThroughDObj(image) && dobj is { } models)
                {
                    if (!DObjHasCollmap(models) || !DObjHasContents(models, unchecked((int)contentMask))) continue;
                    CentLinkBounds(number, image, models, lo, hi);
                    var pose = CentPoseInPmove(number);
                    if (adjustedMoverPoses_.ContainsKey(number))
                    {
                        var basePose = CentPose(number);
                        Vector3 shift = pose.Origin - basePose.Origin;
                        lo[0] += shift.X - 32f; lo[1] += shift.Y - 32f; lo[2] += shift.Z - 32f;
                        hi[0] += shift.X + 32f; hi[1] += shift.Y + 32f; hi[2] += shift.Z + 32f;
                    }
                    for (int i = 0; i < 3; ++i) { lo[i] -= half[i]; hi[i] += half[i]; }
                    if (!T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, trace.Fraction)) continue;
                    var memory = game.Database.Memory;
                    uint geomList = memory.U32(memory.U32(models[0] + (uint)T6.Content.Loader.L.XModel.collmaps));
                    if (geomList == 0) continue;
                    float before = trace.Fraction;
                    TransformedCollmapCapsuleTrace(memory, geomList, aVec, bVec, radius, offsetZ, stationary, contentMask,
                        pose.Origin, pose.Angles, ref trace);
                    if (trace.Fraction < before)
                        trace = trace with { HitType = T6TraceHitType.Entity, HitId = number };
                    if (trace.AllSolid || trace.Fraction == 0.0f) return;
                    continue;
                }
                uint solid = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.solid));
                if (solid == 0) continue;
                bool brush = solid == 0xffffff;
                uint bmodelContents = CG_GetEntityBModelContents(image);
                if ((contentMask & bmodelContents) == 0) continue;
                CentLinkBounds(number, image, dobj, lo, hi);
                var entityPose = CentPoseInPmove(number);
                if (adjustedMoverPoses_.ContainsKey(number))
                {
                    var basePose = CentPose(number);
                    Vector3 shift = entityPose.Origin - basePose.Origin;
                    lo[0] += shift.X - 32f; lo[1] += shift.Y - 32f; lo[2] += shift.Z - 32f;
                    hi[0] += shift.X + 32f; hi[1] += shift.Y + 32f; hi[2] += shift.Z + 32f;
                }
                for (int i = 0; i < 3; ++i) { lo[i] -= half[i]; hi[i] += half[i]; }
                if (!T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, trace.Fraction)) continue;
                float prior = trace.Fraction;
                if (brush)
                {
                    int model = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
                    game.CM_TransformedSubmodelTrace(aVec, bVec, negHalfVec, halfVec, (uint)model, contentMask,
                        entityPose.Origin, entityPose.Angles, ref trace);
                }
                else
                {
                    var (boxMins, boxMaxs) = CG_GetEntityBModelBounds(image);
                    var state = new T6EntityCapsuleTrace.State { Fraction = trace.Fraction, Normal = trace.Normal,
                        SurfaceFlags = trace.Sflags, Contents = trace.Cflags ?? 0, AllSolid = trace.AllSolid,
                        StartSolid = trace.StartSolid, Walkable = trace.Walkable };
                    T6EntityCapsuleTrace.Clip(aVec - entityPose.Origin, bVec - entityPose.Origin, halfVec,
                        boxMins, boxMaxs, bmodelContents, state);
                    if (!state.Walkable && !state.StartSolid && state.Normal.Z >= 0.7f) state.Walkable = true;
                    trace = trace with { Fraction = state.Fraction, Normal = state.Normal, Sflags = state.SurfaceFlags,
                        Cflags = state.Contents, AllSolid = state.AllSolid, StartSolid = state.StartSolid, Walkable = state.Walkable };
                }
                if (trace.Fraction < prior)
                    trace = trace with { HitType = T6TraceHitType.Entity, HitId = number };
                if (trace.AllSolid || trace.Fraction == 0.0f) return;
            }
        }
        finally { traceDescriptions = null; }
    }

    static void TransformedCollmapCapsuleTrace(XMemory memory, uint geomList, Vector3 start, Vector3 end,
        float radius, float offsetZ, bool stationary, uint contentMask, Vector3 origin, Vector3 angles, ref T6Trace trace) =>
        CM_TransformedPointTrace(start, end, origin, angles, (localStart, localEnd, state) =>
        {
            var work = new T6PhysCollmapTrace.Work([localStart.X, localStart.Y, localStart.Z], [localEnd.X, localEnd.Y, localEnd.Z],
                radius, offsetZ, contentMask);
            if (stationary)
            {
                if (!state.AllSolid)
                    T6PhysCollmapTrace.Test(memory, work, geomList, state);
            }
            else
            {
                T6PhysCollmapTrace.Trace(memory, work, geomList, state);
                if (!state.Walkable && !state.StartSolid && state.Normal.Z >= 0.7f) state.Walkable = true;
            }
        }, ref trace);

    internal T6Trace CG_TraceCapsulePoint(Vector3 start, Vector3 end, int passEntityNum, uint contentMask)
    {
        RequireGameplayPhase();
        T6Trace trace = game.CM_PointTraceWorld(start, end, contentMask);                       // CM_Trace, then the hit type
        if (trace.Fraction == 0.0f) return trace;
        Span<float> a = [start.X, start.Y, start.Z], b = [end.X, end.Y, end.Z], inv = stackalloc float[3];
        for (int i = 0; i < 3; ++i) inv[i] = a[i] - b[i] == 0.0f ? 0.0f : 1.0f / (a[i] - b[i]);
        traceDescriptions = null;   // the received compositions a link box reads are captured once for this trace
        try
        {
            foreach (int number in entities.Keys.OrderBy(number => number).ToArray())
            {
                if (number == passEntityNum) continue;                                          // 004c73f0
                ClipMoveToEntity(number, a, b, inv, start, end, contentMask, ref trace);
                if (trace.AllSolid || trace.Fraction == 0.0f) return trace;                     // 004c73f8..004c7408
            }
        }
        finally { traceDescriptions = null; }
        if ((contentMask & 0x10) != 0)
            throw new GscTrapException(0x00554df0, "CG_TraceCapsule: the glass clip (GlassesClient::ClipMoveTrace) is not ported");
        return trace;
    }

    // ===== t6zm 007e4410: CG_ClipMoveToEntity(clip, entIndex, results), for a point (clip mins = maxs = 0) =====
    // Both arms test the segment against cent->pose.absmin / absmax as CG_LinkEntity (0046cb10) left them
    // (CentLinkBounds: CG_CalcWorldBounds 007028a0 over every model of the DObj, else CG_GetEntityBModelBounds' world box),
    // then CM_TransformedBoxTrace (005035b0) at the pose origin: the DObj's collision map (CM_TempBrushModel 0045ca50,
    // handle 0x4000) and a brush model under the pose angles, the temp box (CM_TempBoxModel 004b9300) unrotated.
    void ClipMoveToEntity(int number, ReadOnlySpan<float> a, ReadOnlySpan<float> b, ReadOnlySpan<float> inv, Vector3 start,
        Vector3 end, uint contentMask, ref T6Trace trace)
    {
        if (number >= 0x400) return;                                                            // 007e441d
        byte[] image = entities[number].Image;
        int type = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        if (type == 4 || (flags & 1) != 0) return;                                              // 007e4462 / 007e447a
        uint solid = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.solid));
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        uint[]? dobj = GjkClientDObj(number);                                                   // Com_GetClientDObj 00612dd0
        // BG_ClipMoveToDobj (006dea00): vehicles (0xe / 0xf), loopFx.period 1, and every entity that is neither a brush
        // model, an actor nor a player.
        if (GjkClipsThroughDObj(image) && dobj is { } models)
        {
            if (!DObjHasCollmap(models)) return;                                                // 007e44b6 00543ed0
            if (!DObjHasContents(models, unchecked((int)contentMask))) return;                  // 007e44cb 0056bd40
            CentLinkBounds(number, image, models, lo, hi);
            if (!T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, trace.Fraction)) return;   // 007e4591 005ba8d0
            // DObjGetCollmap (00484c10): XModelGetCollmap(models[0], 0); CM_TempBrushModel (0045ca50) -> handle 0x4000.
            var memory = game.Database.Memory;
            uint geomList = memory.U32(memory.U32(models[0] + (uint)T6.Content.Loader.L.XModel.collmaps));
            if (geomList == 0) return;                                                          // 007e45ae
            var pose = CentPoseInPmove(number);                                                 // cent->pose (AdjustMovers' inside a Pmove)
            float previous = trace.Fraction;
            TransformedCollmapPointTrace(memory, geomList, start, end, contentMask, pose.Origin, pose.Angles, ref trace);   // 007e45e0
            if (!(trace.Fraction < previous)) return;                                           // 007e45ed comiss / jae
            trace = trace with { ModelIndex = 0, PartName = 0, PartGroup = 0, BoneIndex = 0xfe,
                HitType = T6TraceHitType.Entity, HitId = number };
            return;
        }
        // ---- the brush model or the temp box (007e4621..) ----
        if (solid == 0) return;                                                                 // 007e4629
        bool brush = solid == 0xffffff;
        int model = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
        uint bmodelContents = CG_GetEntityBModelContents(image);                                 // 007e4641 0047e4e0
        if ((contentMask & bmodelContents) == 0) return;
        CentLinkBounds(number, image, dobj, lo, hi);
        if (!T6ServerGame.CM_IntersectExtentsAabb(a, b, inv, lo, hi, trace.Fraction)) return;   // 007e470c 005ba8d0
        var entityPose = CentPoseInPmove(number);                                               // cent->pose (AdjustMovers' inside a Pmove)
        float before = trace.Fraction;
        if (brush)
            game.CM_TransformedSubmodelTrace(start, end, Vector3.Zero, Vector3.Zero, (uint)model, contentMask, entityPose.Origin, entityPose.Angles, ref trace);
        else
        {
            // CG_GetEntityBModelBounds (007e47a1 0045f080: the vehicle encoding for 0xc..0xf), CM_TempBoxModel(mins, maxs,
            // contents), traced unrotated (angles 0, 007e47ba) at the pose origin.
            var (boxMins, boxMaxs) = CG_GetEntityBModelBounds(image);
            var state = new T6EntityCapsuleTrace.State { Fraction = trace.Fraction, Normal = trace.Normal, SurfaceFlags = trace.Sflags,
                Contents = trace.Cflags ?? 0, AllSolid = trace.AllSolid, StartSolid = trace.StartSolid, Walkable = trace.Walkable };
            T6EntityCapsuleTrace.Clip(start - entityPose.Origin, end - entityPose.Origin, Vector3.Zero, boxMins, boxMaxs, bmodelContents, state);
            if (!state.Walkable && !state.StartSolid && state.Normal.Z >= 0.7f) state.Walkable = true;
            trace = trace with { Fraction = state.Fraction, Normal = state.Normal, Sflags = state.SurfaceFlags,
                Cflags = state.Contents, AllSolid = state.AllSolid, StartSolid = state.StartSolid, Walkable = state.Walkable };
        }
        if (!(trace.Fraction < before)) return;                                                 // 007e4804
        trace = trace with { ModelIndex = 0, PartName = 0, PartGroup = 0, BoneIndex = 0xfe,
            HitType = T6TraceHitType.Entity, HitId = number };
    }

    // ===== t6zm 005035b0: CM_TransformedBoxTrace(results, start, end, 0, 0, model, mask, origin, angles), a point =====
    // Zero angles (ucomiss; an unordered lane counts as non-zero): the segment moves by -origin. Else AnglesToAxis (00429360)
    // and CM_TransformedBoxTraceRotated (005d2ca0): each point minus the origin into the axes
    // (local_i = (axis_i0 * x + axis_i1 * y) + axis_i2 * z), the trace, and on a nearer fraction the normal back out
    // (n'_j = (axis_1j * ny + axis_0j * nx) + axis_2j * nz). <paramref name="trace"/>'s CM_Trace (00515250) of the model
    // runs on the local segment and the results state.
    internal delegate void LocalPointTrace(Vector3 localStart, Vector3 localEnd, T6EntityCapsuleTrace.State results);

    internal static void CM_TransformedPointTrace(Vector3 start, Vector3 end, Vector3 origin, Vector3 angles, LocalPointTrace local,
        ref T6Trace trace)
    {
        var state = new T6EntityCapsuleTrace.State { Fraction = trace.Fraction, Normal = trace.Normal, SurfaceFlags = trace.Sflags,
            Contents = trace.Cflags ?? 0, AllSolid = trace.AllSolid, StartSolid = trace.StartSolid, Walkable = trace.Walkable };
        bool rotated = !(angles.X == 0.0f && angles.Y == 0.0f && angles.Z == 0.0f);
        Span<float> m = stackalloc float[9];
        Vector3 localStart = start - origin, localEnd = end - origin;
        if (rotated)
        {
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], m);
            localStart = RotateIn(m, localStart);
            localEnd = RotateIn(m, localEnd);
        }
        float before = state.Fraction;
        local(localStart, localEnd, state);
        if (rotated && before > state.Fraction)                                                 // 005d2f59 comiss / jbe
            state.Normal = RotateOut(m, state.Normal);
        trace = trace with { Fraction = state.Fraction, Normal = state.Normal, Sflags = state.SurfaceFlags,
            Cflags = state.Contents, AllSolid = state.AllSolid, StartSolid = state.StartSolid, Walkable = state.Walkable };
    }

    // The point trace of the temp brush model 0x4000 (a DObj's collision map): CM_Trace's CM_TraceThroughPhysCollmap
    // (radius 0) and the walkable fallback from the local normal, under CM_TransformedBoxTrace's transform.
    internal static void TransformedCollmapPointTrace(XMemory memory, uint geomList, Vector3 start, Vector3 end, uint contentMask,
        Vector3 origin, Vector3 angles, ref T6Trace trace) =>
        CM_TransformedPointTrace(start, end, origin, angles, (localStart, localEnd, state) =>
        {
            var work = new T6PhysCollmapTrace.Work([localStart.X, localStart.Y, localStart.Z], [localEnd.X, localEnd.Y, localEnd.Z],
                0.0f, 0.0f, contentMask);
            T6PhysCollmapTrace.Trace(memory, work, geomList, state);
            if (!state.Walkable && !state.StartSolid && state.Normal.Z >= 0.7f) state.Walkable = true;
        }, ref trace);

    // 005d2dee..005d2f2e: one point (already minus the origin) into the axes, in retail's operand order.
    internal static Vector3 RotateIn(ReadOnlySpan<float> m, Vector3 p)
    {
        float x = p.X * m[0]; x += p.Y * m[1]; x += p.Z * m[2];
        float y = m[4] * p.Y; y += m[3] * p.X; y += m[5] * p.Z;
        float z = m[6] * p.X; z += m[7] * p.Y; z += m[8] * p.Z;
        return new(x, y, z);
    }

    // 005d2f63..005d3010: the local normal back into the world.
    internal static Vector3 RotateOut(ReadOnlySpan<float> m, Vector3 n)
    {
        float x = m[3] * n.Y; x += m[0] * n.X; x += m[6] * n.Z;
        float y = m[4] * n.Y; y += m[1] * n.X; y += m[7] * n.Z;
        float z = m[5] * n.Y; z += m[2] * n.X; z += m[8] * n.Z;
        return new(x, y, z);
    }

    /// <summary>cent->zbarrier (centity +0x310) of an admitted packet entity: CG_ZBarrier gives an ET_ZBARRIER entity one.</summary>
    internal bool HasZBarrier(int number) => FindPacketEntity(number) is { } packet &&
        BinaryPrimitives.ReadInt16LittleEndian(packet.Image.AsSpan(GL.entityState_s.eType)) == 20;
}
