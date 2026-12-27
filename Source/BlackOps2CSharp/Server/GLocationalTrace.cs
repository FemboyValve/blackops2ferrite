using System.Numerics;
using T6.Content.Loader;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G_LocationalTrace (t6mp 004a25f0 -> 00569500): the point trace the script bullet / world traces use.
//
//   1. the world pass: G_Trace (005cae50 -> CM_BoxTrace 00556490) of the static level, here the lane H trace over the
//      provider geometry (T6CmTrace); the result's hit type / id are then set from the fraction (1.0: none, else the world);
//   2. unless nothing was reached (fraction 0): the static-model pass (004eb460 -> 00887780 -> 00623280): the world sector
//      tree is walked along the segment up to the (live) trace fraction; a static model whose bounds the segment enters is
//      traced as its xmodel collision (00623280 / 006678f0, GStaticModelTrace.cs): a nearer hit replaces the world's;
//   3. the entity pass (00586380 -> 008881a0 -> 0046ff70): every entity along the segment that passes the pass-entity /
//      owner filters and whose bounds the segment enters is traced as its model: the same filters and the same trap as the
//      capsule trace's entity half (GSvTrace.cs);
//   4. the dynent model / brush pass (00467930 -> 00806b60): no dynents exist in the port; then the glass pass
//      (GlassSv_PointTrace 0047fc10, t6zm 0056bf20; GGlassServer.cs): a nearer unbroken glass becomes the hit (type 4).
//
// The context 004a25f0 builds has the pass entity as its ignore entity (the flags 0x1010001: the entity itself, and the
// entities owned by it or by its owner) and both the static-model and the locational flags on.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The trace fields the script traces read: fraction, normal, surface flags, hit type and id.</summary>
    /// <param name="priorityMap">The surface priority map of the context (+0x20, the clip's +0x3c): null for the script traces
    /// (004a25f0 -> 005704d0 clears it), the weapon's for Bullet_Trace (0058fc10 stores its sixth argument there).</param>
    internal T6Trace G_LocationalTrace(Vector3 start, Vector3 end, int passEntityNum, uint mask, bool priorityMap = false, bool riflePriority = false, bool allowChildren = false)
    {
        T6Trace world = T6CmTrace.StaticHandlerTrace(LevelCollision.Geometry, start, Vector3.Zero, Vector3.Zero, end, mask);   // 00569529 005cae50
        bool noHit = world.Fraction == 1.0f;                                                    // 0056953e: fraction against 1.0
        T6Trace trace = world with
        {
            HitType = noHit ? T6TraceHitType.None : T6TraceHitType.Entity,
            HitId = noHit ? 0 : T6CmTrace.WorldEntityNum,
        };
        if (trace.Fraction == 0.0f)
            return trace;                                                                       // 00569562..0056956d
        // The static-model pass writes into the same trace as the world pass (a hit nearer than the world's replaces it, and clears the solid flags).
        var state = new StaticModelTraceState
        {
            Fraction = trace.Fraction, Normal = trace.Normal, Sflags = trace.Sflags, Cflags = trace.Cflags ?? 0,
            HitType = trace.HitType, HitId = trace.HitId, AllSolid = trace.AllSolid, StartSolid = trace.StartSolid,
        };
        LocationalStaticModels(start, end, state, mask);                                        // 00569594 004eb460
        if (state.HitModel != 0)
            trace = trace with
            {
                Fraction = state.Fraction, Normal = state.Normal, Sflags = state.Sflags, Cflags = state.Cflags,
                HitType = state.HitType, HitId = state.HitId, AllSolid = state.AllSolid, StartSolid = state.StartSolid,
            };
        SV_TraceCapsuleEntities(start, Vector3.Zero, Vector3.Zero, end, passEntityNum, mask, ref trace, locational: true, priorityMap: priorityMap, riflePriority: riflePriority, allowChildren: allowChildren);   // 00569621 00586380 -> 008881a0
        // 0056962c 00467930: the dynent pass (no dynents exist); 00569637 0047fc10: the glass pass.
        GlassSv_PointTrace(start, end, mask, ref trace);
        return trace;
    }

    // ===== t6mp 004eb460: the static-model pass over the segment up to the trace fraction =====
    void LocationalStaticModels(Vector3 start, Vector3 end, StaticModelTraceState trace, uint mask)
    {
        EnsureWorldSectorsMapped();
        var tw = new SightWork { Contents = mask };
        Span<float> p1 = [start.X, start.Y, start.Z, 0.0f];
        Span<float> e = [end.X, end.Y, end.Z, 1.0f];
        for (int i = 0; i < 3; ++i)
        {
            tw.Start[i] = p1[i];
            tw.End[i] = e[i];
            float d = tw.Start[i] - tw.End[i];
            tw.InvDelta[i] = d != 0f ? 1.0f / d : 0f;                                           // 005772f0
        }
        LocationalStaticModels_r(tw, trace, mask, 1, p1, e);                            // 004eb543 00887780
    }

    // ===== t6mp 00887780: the sector walk; p1 / end carry the fraction of the segment as a fourth component =====
    void LocationalStaticModels_r(SightWork tw, StaticModelTraceState trace, uint mask, int sector, Span<float> p1, ReadOnlySpan<float> end)
    {
        XMemory m = Database.Memory;
        uint s = WSector(sector);
        if ((mask & mem.U32(s + WS_contentsStaticModels)) == 0)
            return;
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3], mid = stackalloc float[4];
        while (true)
        {
            uint modelList = m.U32(LevelClipMapHeader() + (uint)L.clipMap_t.staticModelList);
            for (int idx = mem.U16(s + WS_staticModels); idx != 0; idx = staticModelNext_[idx - 1])
            {
                uint model = modelList + (uint)((idx - 1) * L.cStaticModel_s.Size);
                bool contentsZero = m.U32(model + (uint)L.cStaticModel_s.contents) == 0;
                if (contentsZero && (mask & 1) != 0)
                    continue;                                                                   // 0088780b: mask & (contents == 0)
                for (int i = 0; i < 3; ++i)
                {
                    mins[i] = m.F32(model + (uint)L.cStaticModel_s.absmin + (uint)(i * 4));
                    maxs[i] = m.F32(model + (uint)L.cStaticModel_s.absmax + (uint)(i * 4));
                }
                float enter = 0f, leave = trace.Fraction;                                        // 00887828 0046a440 (the live fraction)
                if (SightSlabs(tw, mins, maxs, ref enter, ref leave))
                    StaticModelTrace(model, trace, tw.Start, tw.End, mask);                    // 00887842 00623280
            }
            int axis = mem.U16(s + WS_axis);
            float dist = mem.F32(s + WS_dist);
            float a = p1[axis] - dist;
            float b = end[axis] - dist;
            int next;
            if (a * b >= 0f)
            {
                float min = b - a >= 0f ? a : b;                                                // 008878a1
                next = min >= 0f ? mem.U16(s + WS_child0) : mem.U16(s + WS_child1);
            }
            else
            {
                if (p1[3] >= trace.Fraction)
                    return;                                                                     // 008882e6: the part beyond the hit is not walked
                float t = a / (a - b);
                for (int i = 0; i < 4; ++i)
                    mid[i] = (end[i] - p1[i]) * t + p1[i];
                int first = b < 0f ? 0 : 1;
                LocationalStaticModels_r(tw, trace, mask, mem.U16(s + (uint)(first == 0 ? WS_child0 : WS_child1)), p1, mid);   // 0088837f
                mid.CopyTo(p1);
                next = mem.U16(s + (uint)(first == 0 ? WS_child1 : WS_child0));
            }
            sector = next;
            s = WSector(sector);
            if ((mask & mem.U32(s + WS_contentsStaticModels)) == 0)
                return;
        }
    }
}
