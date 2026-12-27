using System.Numerics;

namespace T6.Game;

// ============================================================================
// sv_world: the entity half of G_TraceCapsule (t6mp 006a0610 -> SV_TraceCapsule 0069fdc0 -> CM_ClipMoveToEntities_r ->
// SV_TraceCapsuleToEntity 0069eb10). The static half (CM_Trace over the level) is the movement code's T6CmTrace.
//
// The sector candidates, owner/content filters and swept-bounds test precede the model trace (SV_ClipMoveToEntity 0046ff70).
// The clip handle is SV_ClipHandleForEntity's (0060c480): a DObj whose first model has physics collision maps traces the
// PhysGeomList's brushes (handle 0x4000: T6PhysCollmapTrace, 008852d0 / 00885170), every other unrotated entity, with or
// without a DObj, the temp box as a capsule (T6EntityCapsuleTrace), updating the shared fraction and entity identity.
// The DObj hitbox route of a locational trace (svFlags 2 / 4, 0046ff70 0047000d..) is gated exactly as retail gates it; what it
// needs past the gate (the DObj's bone pose, 0062c4c0, and the per-part collision traces, 00616500) is not in the server DObj
// yet and traps there. Moving brush submodels, dynents and glass remain explicit prerequisites.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int EntityNone = 0x3ff;

    // 00d5fb8c / 00d5fb98 and 00d5fb74 / 00d5fb80: the locational hitbox bounds of a non-client / client entity (0046ff70 00470117..00470168).
    static readonly float[] LocationalMins = [-36.0f, -36.0f, -10.0f], LocationalMaxs = [36.0f, 36.0f, 72.0f];
    static readonly float[] LocationalClientMins = [-54.0f, -54.0f, -32.0f], LocationalClientMaxs = [54.0f, 54.0f, 72.0f];

    /// <summary>The ignore parameters G_TraceCapsule derives from the pass entity: its owner's number, or -1.</summary>
    int TraceParentEntity(int passEntityNum)
    {
        if (passEntityNum == EntityNone)
            return -1;
        ushort owner = mem.U16(T6GameMemory.Ent(passEntityNum) + (uint)(GL.gentity_t.r + GL.entityShared_t.ownerNum));
        return owner == 0 ? -1 : owner - 1;
    }

    // Source IgnoreEntParams: Self and Siblings remain ignored for both
    // locational wrappers; AllowChildren changes only the child-owner filter.
    internal static bool TraceOwnerIgnored(int number, ushort owner, int passEntityNum, int passOwner, bool allowChildren)
    {
        if (passEntityNum == EntityNone) return false;
        return number == passEntityNum || owner != 0 &&
            (!allowChildren && owner - 1 == passEntityNum || owner - 1 == passOwner);
    }

    // ===== t6mp 0065f4d0: intersect_extents_aabb(extents, mins, maxs, fraction) =====
    // The trace segment (start, end, 1 / (start - end) per axis) against the box: two passes, the near planes (scale -1) then
    // the far planes (scale +1), narrowing the entry and exit fractions; false when the segment misses or enters after
    // `fraction`.
    static bool IntersectExtentsAabb(ReadOnlySpan<float> start, ReadOnlySpan<float> end, ReadOnlySpan<float> invDelta,
        ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, float fraction)
    {
        float enter = 0.0f;
        float scale = -1.0f;
        for (int pass = 0; pass < 2; ++pass)
        {
            ReadOnlySpan<float> box = pass == 0 ? mins : maxs;
            for (int axis = 0; axis < 3; ++axis)
            {
                float s = (start[axis] - box[axis]) * scale;
                float e = (end[axis] - box[axis]) * scale;
                if (s <= 0.0f)
                {
                    if (0.0f < e)
                    {
                        s = s * invDelta[axis] * scale;
                        if (s <= enter)
                            return false;
                        if (s - fraction < 0.0f)
                            fraction = s;
                    }
                }
                else
                {
                    if (0.0f < e)
                        return false;
                    s = s * invDelta[axis] * scale;
                    if (fraction <= s)
                        return false;
                    if (enter - s < 0.0f)
                        enter = s;
                }
            }
            scale = 1.0f;
        }
        return true;
    }

    /// <summary>
    /// The entity half of G_TraceCapsule for a trace that the static world stopped at its current fraction: every
    /// linked entity is traced into the same result as its clip handle's model; unsupported model geometry still traps.
    /// <paramref name="locational"/> / <paramref name="priorityMap"/> are the clip's +0x38 / +0x3c (the surface priority map being non-null).
    /// </summary>
    internal void SV_TraceCapsuleEntities(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask, ref T6Trace trace, bool locational = false, bool priorityMap = false, bool riflePriority = false, bool allowChildren = false, Func<int, bool>? collideEntity = null)
    {
        if (trace.Fraction == 0.0f)
            return;
        if (!worldSectorsMapped_)
        {
            PortOmitted(0x00887f90, "G_TraceCapsule entity half", "the world sector tree is not built in this host: no entity is traced");
            return;
        }
        int passOwner = TraceParentEntity(passEntityNum);
        // clip.maxs = half size, clip.mins = -half size, the extents centred on the box.
        Span<float> half = [(maxs.X - mins.X) * 0.5f, (maxs.Y - mins.Y) * 0.5f, (maxs.Z - mins.Z) * 0.5f];
        Span<float> negHalf = [half[0] * -1.0f, half[1] * -1.0f, half[2] * -1.0f];
        Span<float> centre = [(mins.X + maxs.X) * 0.5f, (mins.Y + maxs.Y) * 0.5f, (mins.Z + maxs.Z) * 0.5f];
        Span<float> a = [start.X + centre[0], start.Y + centre[1], start.Z + centre[2]];
        Span<float> b = [end.X + centre[0], end.Y + centre[1], end.Z + centre[2]];
        Span<float> inv = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
            inv[i] = a[i] - b[i] == 0.0f ? 0.0f : 1.0f / (a[i] - b[i]);
        // The swept box of the whole trace, one unit of slack (the sector scan is a superset; the extents test decides).
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            lo[i] = MathF.Min(a[i], b[i]) - half[i] - 1.0f;
            hi[i] = MathF.Max(a[i], b[i]) + half[i] + 1.0f;
        }
        foreach (int number in SV_AreaEntities(lo, hi, (int)contentMask))
        {
            uint ent = T6GameMemory.Ent(number);
            if ((contentMask & mem.U32(ent + GE.r_contents)) == 0)
                continue;
            ushort owner = mem.U16(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.ownerNum));
            if (TraceOwnerIgnored(number, owner, passEntityNum, passOwner, allowChildren))
                continue;
            // SV_TraceCapsuleToEntity (t6mp 0069eb10): the col_context_t collide_entity_func, after the contents and owner tests.
            if (collideEntity != null && !collideEntity(number))
                continue;
            byte svFlags = mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.svFlags));
            // 0046ff70 0047000d..00470033: a locational trace of an entity with svFlags 2 / 4 (2 only with a priority map) and a server
            // DObj takes the DObj hitbox route; without a DObj, or without those flags, it takes the clip-handle route below.
            T6ServerDObj? hitboxDObj = locational && (svFlags & 6) != 0 && ((svFlags & 2) == 0 || priorityMap) ? Com_GetServerDObj(number) : null;
            Span<float> boxMin = stackalloc float[3], boxMax = stackalloc float[3];
            if (hitboxDObj is not null)
            {
                // 00470048..0047005f: svFlags 4 needs a model whose contents meet the mask (004050f0), else no hit at all.
                if ((svFlags & 4) != 0 && (DObjGetContents(hitboxDObj) & contentMask) == 0)
                    continue;
                // 004700ed..0047018e / 0047006a..004700e8: the segment against the entity's box: its absolute box (svFlags 4), else the
                // origin plus the hitbox bounds (-54 -54 -32)..(54 54 72) of a client entity, (-36 -36 -10)..(36 36 72) otherwise.
                bool client = mem.U32(ent + (uint)GL.gentity_t.client) != 0;
                for (int i = 0; i < 3; ++i)
                {
                    if ((svFlags & 4) != 0)
                    {
                        boxMin[i] = mem.F32(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin) + (uint)i * 4);
                        boxMax[i] = mem.F32(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax) + (uint)i * 4);
                    }
                    else
                    {
                        float o = mem.F32(ent + GE.r_currentOrigin + (uint)i * 4);
                        boxMin[i] = o + (client ? LocationalClientMins[i] : LocationalMins[i]);
                        boxMax[i] = o + (client ? LocationalClientMaxs[i] : LocationalMaxs[i]);
                    }
                }
                if (!IntersectExtentsAabb(a, b, inv, boxMin, boxMax, trace.Fraction))
                    continue;                                                                   // 004701b1 0046a440
                if ((svFlags & 4) != 0)
                    TraceDObjGeometry(ent, hitboxDObj, new(a[0], a[1], a[2]), new(b[0], b[1], b[2]), contentMask, ref trace);
                else TracePlayerDObj(ent, hitboxDObj, new(a[0], a[1], a[2]), new(b[0], b[1], b[2]), ref trace, riflePriority);
                continue;
            }
            // 004703b0..004703d9: the segment against the entity's absolute box, grown by the trace box.
            for (int i = 0; i < 3; ++i)
            {
                boxMin[i] = negHalf[i] + mem.F32(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin) + (uint)i * 4);
                boxMax[i] = half[i] + mem.F32(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax) + (uint)i * 4);
            }
            if (!IntersectExtentsAabb(a, b, inv, boxMin, boxMax, trace.Fraction))
                continue;
            bool bmodel = mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) != 0;
            if (!bmodel && mem.I16(ent + GE.s_eType) == 6)
                continue;
            if (bmodel)
            {
                float previous = trace.Fraction;
                Vector3 brushOrigin = new(mem.F32(ent+GE.r_currentOrigin),mem.F32(ent+GE.r_currentOrigin+4),mem.F32(ent+GE.r_currentOrigin+8));
                Vector3 brushAngles = new(mem.F32(ent+GE.r_currentAngles),mem.F32(ent+GE.r_currentAngles+4),mem.F32(ent+GE.r_currentAngles+8));
                CM_TransformedSubmodelTrace(new(a[0],a[1],a[2]),new(b[0],b[1],b[2]),
                    new(negHalf[0],negHalf[1],negHalf[2]),new(half[0],half[1],half[2]),
                    SV_ClipHandleForEntity(ent),contentMask,brushOrigin,brushAngles,ref trace);
                if (trace.Fraction < previous)
                    trace = trace with { HitType=T6TraceHitType.Entity,HitId=number,Cflags=mem.U32(ent+GE.r_contents) };
                continue;
            }
            // SV_ClipHandleForEntity 0060c480 (004703dd): a DObj's physics collision map (0x4000), else the temp box (0x3fff).
            uint handle = SV_ClipHandleForEntity(ent);
            Vector3 origin = new(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
            Vector3 angles = handle == PhysCollmapModelHandle
                ? new(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8))
                : Vector3.Zero;
            Vector3 modelMin = new(mem.F32(ent + GE.r_mins), mem.F32(ent + GE.r_mins + 4), mem.F32(ent + GE.r_mins + 8));
            Vector3 modelMax = new(mem.F32(ent + GE.r_maxs), mem.F32(ent + GE.r_maxs + 4), mem.F32(ent + GE.r_maxs + 8));
            Vector3 localStart = new(a[0] - origin.X, a[1] - origin.Y, a[2] - origin.Z);
            Vector3 localEnd = new(b[0] - origin.X, b[1] - origin.Y, b[2] - origin.Z);
            bool rotated = handle == PhysCollmapModelHandle && !(angles.X == 0.0f && angles.Y == 0.0f && angles.Z == 0.0f);
            Span<float> axis = stackalloc float[9];
            if (rotated)
            {
                T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
                localStart = T6ClientScriptWorld.RotateIn(axis, localStart);
                localEnd = T6ClientScriptWorld.RotateIn(axis, localEnd);
            }
            var state = new T6EntityCapsuleTrace.State { Fraction = trace.Fraction, Normal = trace.Normal,
                SurfaceFlags = trace.Sflags, Contents = trace.Cflags ?? 0, AllSolid = trace.AllSolid,
                StartSolid = trace.StartSolid, Walkable = trace.Walkable };
            float before = trace.Fraction;
            if (start == end)
            {
                // 00556913: a stationary trace of the 0x4000 model is skipped once the trace is all-solid.
                if ((handle != PhysCollmapModelHandle || !state.AllSolid) &&
                    CM_TraceStationary([localStart.X, localStart.Y, localStart.Z], negHalf, half, handle, contentMask))
                {
                    state.AllSolid = state.StartSolid = true;
                    state.Fraction = 0f; state.SurfaceFlags = 0;
                }
            }
            else if (handle == PhysCollmapModelHandle)
            {
                // 00556a39..00556a4b: CM_TraceThroughPhysCollmap 008852d0 over the capsule (radius = min(half x, half z)).
                float radius = half[0] <= half[2] ? half[0] : half[2];
                var work = new T6PhysCollmapTrace.Work([localStart.X, localStart.Y, localStart.Z], [localEnd.X, localEnd.Y, localEnd.Z],
                    radius, half[2] - radius, contentMask);
                T6PhysCollmapTrace.Trace(Database.Memory, work, PhysCollmapGeomList(), state);
                if (rotated && state.Fraction < before)
                    state.Normal = T6ClientScriptWorld.RotateOut(axis, state.Normal);
            }
            else
                T6EntityCapsuleTrace.Clip(localStart, localEnd, new(half[0], half[1], half[2]), modelMin, modelMax, mem.U32(ent + GE.r_contents), state);
            // CM_Trace 00556b28: walkability fallback follows the model trace.
            if (!state.Walkable && !state.StartSolid && state.Normal.Z >= 0.7f) state.Walkable = true;
            trace = trace with { Fraction = state.Fraction, Normal = state.Normal, Sflags = state.SurfaceFlags,
                Cflags = state.Contents, AllSolid = state.AllSolid, StartSolid = state.StartSolid, Walkable = state.Walkable };
            // SV_Trace*ToEntity only changes identity when the fraction strictly decreases.
            if (state.Fraction < before)
                trace = trace with { HitType = T6TraceHitType.Entity, HitId = number, Cflags = mem.U32(ent + GE.r_contents) };
        }
    }
}
