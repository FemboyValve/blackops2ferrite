using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// The Ferrite-world implementation of <see cref="IT6PmoveWorld"/> for the local single-process game. The static world is
/// the retail clip map as the T6 CM trace over the live provider geometry (<see cref="T6StaticPmoveWorld"/>); live actors,
/// which retail would clip as entities (SV_ClipMoveToEntity), come from the Ferrite world's sweeps and are merged in by the
/// earlier hit.
/// </summary>
internal sealed class FerritePmoveWorld(World world, CollisionQueryGeometry geometry) : T6StaticPmoveWorld(geometry)
{
    // A lease belongs to one query, including reentrant queries. Retain a bounded idle set;
    // exceptional nesting may allocate, but cannot overwrite an outer query's results.
    readonly Stack<List<HitResultCore>> queryLists = new();
    static readonly CollisionQueryParams queryParams = new() { IgnoreOwner = true, MaxHits = 256 };
    List<HitResultCore> BorrowHits()
    {
        lock (queryLists) return queryLists.Count == 0 ? new(256) : queryLists.Pop();
    }
    void ReturnHits(List<HitResultCore> hits)
    {
        hits.Clear();
        lock (queryLists) if (queryLists.Count < 4) queryLists.Push(hits);
    }
    readonly T6MantleAnimationBinding mantleAnimations = new();
    public void BindMantleAnimations(Func<IT6MantleAnims> animations) => mantleAnimations.Bind(animations);
    public override IT6MantleAnims? MantleAnims => mantleAnimations.Current;
    public override T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask)
    {
        T6Trace staticTrace = base.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);

        // The entity half of G_TraceCapsule: live actors, by the earliest hit.
        var dynamicObjects = new ObjectTypeQueryParams(CollisionObjectTypes.Moveable | CollisionObjectTypes.Monster);
        Vector3 centerOffset = (mins + maxs) * 0.5f;
        Vector3 size = maxs - centerOffset;
        Vector3 from = start + centerOffset;
        Vector3 to = end + centerOffset;
        var hits = BorrowHits();
        try
        {
            bool any;
            if (size.X + size.Y + size.Z == 0f)
                any = world.LineTraceMultiByObjectTypeCore(from, to, dynamicObjects, hits, queryParams);
            else
            {
                float radius = MathF.Min(size.X, size.Z);
                any = world.SweepMultiByObjectTypeCore(from, to, CollisionShape.MakeCapsule(radius, size.Z), dynamicObjects, hits,
                    queryParams);
            }
            if (!any)
                return staticTrace;

            HitResultCore dynamicHit = hits[0];
            foreach (HitResultCore candidate in hits)
                if (candidate.Time < dynamicHit.Time)
                    dynamicHit = candidate;
            bool allSolid = staticTrace.AllSolid || dynamicHit.AllSolid;
            bool startSolid = staticTrace.StartSolid || dynamicHit.StartPenetrating;
            if (staticTrace.Fraction <= dynamicHit.Time)
                return staticTrace with { AllSolid = allSolid, StartSolid = startSolid };
            return new(dynamicHit.Time, dynamicHit.Normal, 0, T6TraceHitType.Entity, WorldEntity, allSolid, startSolid,
                dynamicHit.Normal.Z >= WalkableNormalZ, dynamicHit.Contents);
        }
        finally { ReturnHits(hits); }
    }
}
