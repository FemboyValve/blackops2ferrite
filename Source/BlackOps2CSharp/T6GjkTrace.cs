using System.Numerics;

namespace T6.Game;

/// <summary>
/// phys_heap_gjk_cache_system_avl_tree: the per-player GJK warm-start cache, keyed by the (smaller, larger) geom id
/// pair. Entries a Pmove did not use are dropped at its epilog (update_cache).
/// </summary>
internal sealed class T6GjkCacheSystem
{
    readonly Dictionary<(uint, uint), T6GjkCacheInfo> entries = [];
    /// <summary>m_max_num_gjk_ci: 0x100 for any nonzero gjkcc id (create_gjkcc_info 0x00852880).</summary>
    public int MaxEntries = 0x100;
    public int Count => entries.Count;

    /// <summary>phys_heap_gjk_cache_system_avl_tree::get_gjk_cache_info (server 0x00741330).</summary>
    internal T6GjkCacheInfo? Get(uint id1, uint id2)
    {
        bool swapped = id2 < id1;
        (uint, uint) key = swapped ? (id2, id1) : (id1, id2);
        if (entries.TryGetValue(key, out T6GjkCacheInfo? info))
        {
            UpdateSwapped(info, swapped);
            return info;
        }
        if (entries.Count >= MaxEntries)
            return null;
        info = new T6GjkCacheInfo { Id1 = key.Item1, Id2 = key.Item2, Flags = swapped ? 2u : 0u };
        entries.Add(key, info);
        return info;
    }

    /// <summary>phys_gjk_cache_info::update_swapped (server 0x007411e0).</summary>
    static void UpdateSwapped(T6GjkCacheInfo info, bool swapped)
    {
        uint flags = info.Flags;
        if (swapped == ((flags >> 1 & 1) != 0))
            return;
        flags = swapped ? flags | 2 : flags & 0xfffffffd;
        info.Flags = flags;
        if ((flags & 4) != 0)
            info.SupportDir = -info.SupportDir;
        if ((flags & 8) != 0)
            for (int i = 0; i < 3; ++i)
                (info.SupportA[i], info.SupportB[i]) = (info.SupportB[i], info.SupportA[i]);
    }

    readonly List<(uint, uint)> unusedScratch_ = [];

    /// <summary>phys_heap_gjk_cache_system_avl_tree::update_cache (server 0x008524d0).</summary>
    internal void UpdateCache()
    {
        if (entries.Count == 0) return;
        unusedScratch_.Clear();
        foreach (var (key, info) in entries)
        {
            if ((info.Flags & 1) == 0)
                unusedScratch_.Add(key);
            else
                info.Flags &= 0xfffffffe;
        }
        foreach (var key in unusedScratch_)
            entries.Remove(key);
    }
}

/// <summary>
/// gjkcc_info plus the pmove_t proximity visitor: the per-player state the retail GJK player traces keep between
/// Pmoves (gjkcc id = &amp;g_pmove[clientNum], one per client on the server).
/// </summary>
internal sealed class T6GjkContext
{
    internal static readonly Vector3 AcEpsVec = new(0.125f, 0.125f, 0.125f); // PT_AC_EPS_VEC (0x00e917f0)
    internal const float AcEps = 0.125f;                                     // PT_AC_EPS (0x00ab6c2c)
    internal const int ProximityMask = 0x3818813;                            // setup_gjkcc_input (0x00846b90)
    internal const uint QueryFlags = 3;

    public readonly T6CollisionMap Map;
    public readonly T6ProximityVisitor Proximity;
    public readonly int InputProximityMask;
    public readonly T6GjkPolygonCylinder Cylinder = new();
    public Vector3 Mins, Maxs;                      // m_mins / m_maxs
    public Vector3 CgAabbMin, CgAabbMax;            // m_cg_aabb_min / max
    public T6PhysMat44 CgToWorld = T6PhysMat44.Identity;
    public readonly T6GjkQueryOutput QueryOutput;
    public readonly T6GjkCacheSystem Cache = new();
    public Vector3 LastOrigin;
    /// <summary>gjkcc_info::m_is_server_thread (+0x1e4): the database the info came from. setup_gjkcc_input (t6zm 0066ae80,
    /// t6mp 00406640) sets gjkcc_input_t.is_server_thread from pm->handler == 1, gjkcc_prolog takes the server database
    /// (00e91800) or the client's (0296cf90) by it, and setup_query_input (00853800) copies it into every query: a client
    /// thread's gjk_query visits the centities (gjk_query_cents) and the client glasses where the server visits the gentities.</summary>
    public readonly bool IsServerThread;
    uint uniqueId;                                  // g_gjk_unique_id_database
    // Native shape allocations share10273d8. WorldObject caches retain separate query
    // and warm-start owners but allocate their geom identities from one database.
    static uint zombieUniqueId = 1; // Actual initialized10273d8.

    /// <summary>gjkcc_info_database_t::create_gjkcc_info (server 0x00852880) for a player (no create_info).</summary>
    public T6GjkContext(T6CollisionMap map, Vector3 origin, T6ProximityVisitor? proximity = null,
        int proximityMask = ProximityMask)
        : this(map, origin, proximity, proximityMask, zombiesActor: false)
    { }

    /// <summary>create_gjkcc_info of the client database (0296cf90) for the predicting local player: setup_gjkcc_input with
    /// pm->handler 0 (gjkcc id -1, query flags 3, not the server thread).</summary>
    internal static T6GjkContext CreateClientPlayer(T6CollisionMap map, Vector3 origin) =>
        new(map, origin, null, ProximityMask, zombiesActor: false, isServerThread: false);

    // No-create-info branch of actual ZM0051c8b0, not an MP cache fallback.
    // 004d5700 creates type7;634bd0 and562cc0 are its setup and AABB owners.
    internal static T6GjkContext CreateZombiesActor(T6CollisionMap map, Vector3 origin,
        T6ProximityVisitor proximity, int proximityMask) =>
        new(map, origin, proximity, proximityMask, zombiesActor: true);

    T6GjkContext(T6CollisionMap map, Vector3 origin, T6ProximityVisitor? proximity,
        int proximityMask, bool zombiesActor, bool isServerThread = true)
    {
        Map = map;
        IsServerThread = isServerThread;
        Proximity = proximity ?? new(map);
        InputProximityMask = proximityMask;
        QueryOutput = new(map, zombiesActor ? NextZombieGeomId : () => ++uniqueId);
        Mins = new(-15f, -15f, 0f);      // (playerMins.x, playerMins.x, 0)
        Maxs = new(15f, 15f, 70f);       // (15, 15, playerMaxs.z)
        Cylinder.Setup(Mins, Maxs);      // gjk_polygon_cylinder_t::create
        Cylinder.GeomId = zombiesActor ? NextZombieGeomId() : ++uniqueId;
        UpdateCg(Mins, Maxs, force: true);
        LastOrigin = origin;
    }

    static uint NextZombieGeomId() => unchecked(zombieUniqueId++);

    /// <summary>gjkcc_info::update_cg (server 0x00852610) for the polygon cylinder.</summary>
    internal void UpdateCg(Vector3 mins, Vector3 maxs, bool force)
    {
        if (!force && mins == Mins && maxs == Maxs)
            return;
        Mins = mins;
        Maxs = maxs;
        Cylinder.Setup(mins, maxs);
        Cylinder.CalcAabb(T6PhysMat44.Identity, out Vector3 min, out Vector3 max);
        CgAabbMin = new(AcEpsVec.X + min.X, min.Y + AcEpsVec.Y, min.Z + AcEpsVec.Z);
        CgAabbMax = new(max.X - AcEpsVec.X, max.Y - AcEpsVec.Y, max.Z - AcEpsVec.Z);
    }

    /// <summary>gjkcc_prolog (server 0x00852ef0), at the start of Pmove.</summary>
    internal void Prolog(Vector3 origin) =>
        QueryOutput.CachedQueryProlog(IsServerThread, Proximity, InputProximityMask, origin);

    /// <summary>Pmove's inlined gjkcc_epilog (server 0x00852f70), after Pmove_1.</summary>
    internal void Epilog(Vector3 origin)
    {
        Cache.UpdateCache();
        QueryOutput.CachedQueryEpilog();
        LastOrigin = origin;
    }
}

/// <summary>gjk_trace_input_t.</summary>
internal sealed class T6GjkTraceInput
{
    public required T6GjkContext Gcci;
    public readonly T6GjkQueryInput QueryInput = new();
    public float ExtraTime;              // +0x0c
    public float SkipSentients;          // +0x10 (a float the server stores bools into)
    public bool KeepAllCollisions;       // +0x08
    public bool ExitOnPenetration;       // +0x09
    public float GjkAcEps;
    public T6GjkPolygonCylinder Cg => Gcci.Cylinder;
}

/// <summary>gjk_trace_output_t.</summary>
internal sealed class T6GjkTraceOutput
{
    public Vector3 HitNormal;            // +0x00
    public Vector3 HitPoint;             // +0x10
    public Vector3 Arm;                  // +0x20
    public float HitTime;                // +0x30
    public float HitDist;                // +0x34
    public bool IsFoot;                  // +0x38
    public T6GjkGeomInfo Gi = null!;     // +0x3c
}

/// <summary>list_gjk_trace_output: every hit in collide order, and the first (earliest) hit.</summary>
internal sealed class T6GjkTraceOutputList
{
    public readonly List<T6GjkTraceOutput> List = [];
    public T6GjkTraceOutput? FirstHit;
}

/// <summary>The trace_t fields the GJK player traces fill.</summary>
internal sealed class T6GjkTraceResult
{
    public Vector3 Normal;
    public float Fraction = 1f;
    public int Sflags;
    public int Cflags;
    public int HitType;
    public int HitId;
    public bool AllSolid, StartSolid, Walkable;

    public void CopyFrom(T6GjkTraceResult other)
    {
        Normal = other.Normal;
        Fraction = other.Fraction;
        Sflags = other.Sflags;
        Cflags = other.Cflags;
        HitType = other.HitType;
        HitId = other.HitId;
        AllSolid = other.AllSolid;
        StartSolid = other.StartSolid;
        Walkable = other.Walkable;
    }

    public T6Trace ToTrace() => new(Fraction, Normal, unchecked((uint)Sflags), HitType, HitId, AllSolid, StartSolid, Walkable, unchecked((uint)Cflags)); // G5a: Cflags
}

/// <summary>The GJK player traces of bg_slidemove / phys_gjk_collision_detection.</summary>
internal static class T6GjkTrace
{
    const float XDelta = 0.0625f;   // MY_XDELTA
    const float DeltaMin = 0.001f;  // delta_min (0x00ea2ac8)

    /// <summary>setup_trace_info (server 0x008538f0) with setup_query_input (0x00853800).</summary>
    internal static T6GjkTraceInput Setup(T6GjkContext gcci, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
        int passEntityNum, int contentMask)
    {
        var gti = new T6GjkTraceInput { Gcci = gcci };
        SetupInto(gti, gcci, start, mins, maxs, end, passEntityNum, contentMask);
        return gti;
    }

    static void SetupInto(T6GjkTraceInput gti, T6GjkContext gcci, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
        int passEntityNum, int contentMask)
    {
        gcci.UpdateCg(mins, maxs, force: false);
        gti.Gcci = gcci;
        gti.ExtraTime = 0f;
        gti.SkipSentients = 0f;
        gti.KeepAllCollisions = false;
        gti.ExitOnPenetration = true;
        gti.GjkAcEps = T6GjkContext.AcEps;
        gcci.CgToWorld.W = start;
        T6GjkQueryInput q = gti.QueryInput;
        q.CgAabbMin = gcci.CgAabbMin;
        q.CgAabbMax = gcci.CgAabbMax;
        q.CgPosition = start;
        q.CgTranslation = new(end.X - start.X, end.Y - start.Y, end.Z - start.Z);
        q.AcEpsVec = T6GjkContext.AcEpsVec;
        q.Contents = contentMask;
        // 0085387f..008538b6: the server thread reads the pass entity's r.ownerNum (a player entity has none, so -1); a
        // client thread's pass owner is always -1.
        q.PassOwnerNum = gcci.IsServerThread ? gcci.QueryOutput.EntitySource?.PassOwner(passEntityNum) ?? -1 : -1;
        q.PassEntityNum = passEntityNum;
        q.IsServerThread = gcci.IsServerThread;
        q.ProximityData = gcci.Proximity;
        q.ProximityMask = gcci.InputProximityMask;
        q.QueryFlags = T6GjkContext.QueryFlags;
        q.GeomSkipList.Clear();
    }

    /// <summary>init_pgi (server 0x00853370).</summary>
    static T6GjkInput InitPgi(T6GjkTraceInput gti, T6GjkInput pgi)
    {
        pgi.Cg1Translation = gti.QueryInput.CgTranslation;
        pgi.Cg2Translation = Vector3.Zero;
        pgi.StartTime = 0f;
        pgi.EndTime = 1f;
        pgi.Cg1Radius = gti.Cg.GeomRadius;
        pgi.Cg2Radius = 0f;
        pgi.Cg1 = gti.Cg;
        pgi.Cg2 = null!;
        pgi.Cg1ToWorld = gti.Gcci.CgToWorld;
        pgi.Cg2ToWorld = default;
        pgi.CacheInfo = null;
        pgi.SepThresh = gti.GjkAcEps;
        pgi.IntersectionTestOnly = false;
        pgi.ContinuousCollision = true;
        return pgi;
    }

    /// <summary>gjk_collide (server 0x008531c0).</summary>
    internal static bool Collide(T6GjkInfo info, T6GjkInput pgi, T6GjkTraceOutput gto, T6GjkTraceInput gti,
        T6GjkGeomInfo gi)
    {
        T6GjkPolygonCylinder cylinder = gti.Cg;
        cylinder.Mode = gi.Cg.HasBrush ? 0 : 1;
        pgi.Cg1Radius = cylinder.GeomRadius;
        if (!T6GjkSolver.DoGjkCollide(info, pgi))
            return false;
        Vector3 n = info.N, rt = info.Cg1RelativeTranslation;
        float lambda = info.ContinuousCollisionLambda;
        float dot = rt.Y * n.Y + rt.X * n.X;
        dot += rt.Z * n.Z;
        float dist = n.X * (info.P1.X - info.P2.X) + n.Y * (info.P1.Y - info.P2.Y);
        dist += n.Z * (info.P1.Z - info.P2.Z);
        dist += lambda * dot;
        dist += T6GjkContext.AcEps;
        if (!(0f > dot) && dist > XDelta && !gti.KeepAllCollisions)
            lambda = 1f;
        if (!(pgi.EndTime > lambda) && !(0f > dist))
            return false;
        gto.Arm = info.P1;
        Vector3 w = gti.Gcci.CgToWorld.W;
        gto.HitPoint = new(info.P2.X + w.X, w.Y + info.P2.Y, w.Z + info.P2.Z);
        gto.HitNormal = n;
        gto.HitTime = lambda;
        gto.HitDist = dist;
        gto.IsFoot = cylinder.IsFoot(gto.Arm);
        gto.Gi = gi;
        return true;
    }

    /// <summary>sort_gi_list (server 0x00853400): a recursive halving sort with an insertion merge.</summary>
    internal static void SortGiList(List<T6GjkGeomInfo> list, int first, int count)
    {
        if (count < 3)
        {
            if (count == 2 && list[first].HitTime > list[first + 1].HitTime)
                (list[first], list[first + 1]) = (list[first + 1], list[first]);
            return;
        }
        int half = count / 2;
        SortGiList(list, first, half);
        SortGiList(list, first + half, count - half);
        int end = first + count;
        int j = first + half, i = j - 1;
        while (j < end)
        {
            if (!(list[i].HitTime > list[j].HitTime))
                return;
            (list[i], list[j]) = (list[j], list[i]);
            int k = i;
            while (k > first)
            {
                int c = k - 1;
                if (!(list[c].HitTime > list[k].HitTime))
                    break;
                (list[c], list[k]) = (list[k], list[c]);
                k = c;
            }
            i = j;
            ++j;
        }
    }

    [ThreadStatic] static List<T6GjkGeomInfo>? traceGeomsScratch_;
    [ThreadStatic] static T6GjkTraceInput? traceInputScratch_;
    [ThreadStatic] static T6GjkInput? pgiScratch_;
    [ThreadStatic] static T6GjkInfo? gjkInfoScratch_;
    [ThreadStatic] static T6GjkTraceOutputList? outputListScratch_;
    [ThreadStatic] static List<T6GjkTraceOutput>? outputPoolScratch_;

    static T6GjkTraceOutput RentOutput(List<T6GjkTraceOutput> pool, int index)
    {
        if (index < pool.Count)
            return pool[index];
        var item = new T6GjkTraceOutput();
        pool.Add(item);
        return item;
    }

    /// <summary>gjk_trace (server 0x008534b0).</summary>
    internal static void Trace(T6GjkTraceInput gti, T6GjkTraceOutputList output) => TraceCore(gti, output, poolOutputs: false);

    static void TraceCore(T6GjkTraceInput gti, T6GjkTraceOutputList output, bool poolOutputs)
    {
        T6GjkQueryOutput query = gti.Gcci.QueryOutput;
        query.QueryProlog(gti.QueryInput);
        query.QueryCached(gti.QueryInput);
        output.List.Clear();
        output.FirstHit = null;
        if (query.ListGeomInfo.Count == 0)
            return;
        T6GjkInput pgi = InitPgi(gti, pgiScratch_ ??= new T6GjkInput());
        // World and regular server hulls share original trace ordering.
        var geoms = traceGeomsScratch_ ??= [];
        geoms.Clear();
        geoms.AddRange(query.ListGeomInfo);
        SortGiList(geoms, 0, geoms.Count);
        // One phys_gjk_info for the whole trace, as retail's single stack local.
        var info = gjkInfoScratch_ ??= new T6GjkInfo();
        info.Reset();
        var pool = poolOutputs ? (outputPoolScratch_ ??= []) : null;
        int poolIndex = 0;
        var gto = pool is not null ? RentOutput(pool, poolIndex++) : new T6GjkTraceOutput();
        foreach (T6GjkGeomInfo gi in geoms)
        {
            // t6zm gjk_trace 0058e5ae..0058e5f0: with skipSentients (UCOMISS: an unordered value counts as set) a geom whose
            // entity info is a gent with a sentient (ET_GENT) or a centity of eType 1 / 0x10 (ET_CENT, 0058e5d7..0058e5f0) is
            // left out; world geoms (no entity info) and glasses never are. The domain that added the entity info answers.
            if ((gti.SkipSentients != 0f || float.IsNaN(gti.SkipSentients)) && gi.EntityInfo is { IsGlass: false } source &&
                (query.EntitySource ?? throw new InvalidOperationException("gjk_trace: an entity geom has no entity source"))
                    .IsSentientSource(source))
                continue;
            if (!(pgi.EndTime >= gi.HitTime))
                return;
            pgi.StartTime = gi.HitTime;
            pgi.Cg2 = gi.Cg;
            pgi.Cg2ToWorld = gi.Transform;
            pgi.Cg2Radius = gi.Cg.GeomRadius;
            pgi.CacheInfo = gti.Gcci.Cache.Get(gti.Cg.GeomId, gi.Cg.GeomId);
            if (!Collide(info, pgi, gto, gti, gi))
                continue;
            output.List.Add(gto);
            if (pgi.EndTime > gto.HitTime)
            {
                float end = gti.ExtraTime + gto.HitTime;
                pgi.EndTime = end > 1f ? 1f : end;
            }
            T6GjkTraceOutput? first = output.FirstHit;
            if (first is null || first.HitTime > gto.HitTime || (gto.HitTime == 0f && first.HitDist > gto.HitDist))
                output.FirstHit = gto;
            gto = pool is not null ? RentOutput(pool, poolIndex++) : new T6GjkTraceOutput();
            if (gti.ExitOnPenetration && 0f > output.FirstHit!.HitDist)
                return;
        }
    }

    /// <summary>is_walkable(gjk_trace_output_t*) (server 0x00744890): world geoms test in world space, up +Z.</summary>
    internal static bool IsWalkable(T6GjkTraceOutput gto)
    {
        if (!gto.IsFoot)
            return false;
        if (gto.HitNormal.Z >= 0.7f)
            return true;
        if (gto.Gi.EntityInfo is { } entity)
            return gto.Gi.Cg.IsWalkable(entity.Mat.InvMultiply(gto.HitPoint - entity.Mat.W),
                entity.Mat.InvMultiply(Vector3.UnitZ));
        return gto.Gi.Cg.IsWalkable(gto.HitPoint, Vector3.UnitZ);
    }

    /// <summary>fill_results (server 0x007446e0) for a world geom.</summary>
    internal static void FillResults(T6GjkTraceOutput gto, bool walkable, T6GjkTraceResult results)
    {
        results.Fraction = gto.HitTime;
        results.AllSolid = false;
        results.StartSolid = gto.HitDist < 0f;
        results.Normal = gto.HitNormal;
        results.Walkable = walkable;
        // fill_results_type_and_id (server 00744810): a gent its s.number, a centity its nextState.number (cent +0x1dc), both
        // TRACE_HITTYPE_ENTITY; a glass TRACE_HITTYPE_GLASS and its index (Glass +0x14); the world 0x3fe.
        results.HitId = gto.Gi.EntityInfo is { } entity ? entity.Number : 0x3fe;
        results.HitType = gto.Gi.EntityInfo is { IsGlass: true } ? T6TraceHitType.Glass : T6TraceHitType.Entity;
        T6GjkGeom geom = gto.Gi.Cg;
        if (geom.HasBrush || geom.Type == 3)
        {
            results.Cflags = geom.ResultContents;
            results.Sflags = geom.ResultSurfaceFlags;
        }
        else
        {
            results.Cflags = 0;
            results.Sflags = 0;
        }
    }

    static void ClearResults(T6GjkTraceResult results)
    {
        results.Fraction = 1f;
        results.AllSolid = false;
        results.StartSolid = false;
        results.Normal = Vector3.Zero;
        results.Walkable = false;
        results.HitType = T6TraceHitType.None;
        results.Cflags = 0;
        results.Sflags = 0;
        results.HitId = 0;
    }

    /// <summary>gjk_player_trace (server 0x00853d20).</summary>
    internal static void PlayerTrace(T6GjkContext gcci, T6GjkTraceResult results, Vector3 start, Vector3 mins,
        Vector3 maxs, Vector3 end, int passEntityNum, int contentMask)
    {
        var gti = traceInputScratch_ ??= new T6GjkTraceInput { Gcci = gcci };
        SetupInto(gti, gcci, start, mins, maxs, end, passEntityNum, contentMask);
        var output = outputListScratch_ ??= new T6GjkTraceOutputList();
        TraceCore(gti, output, poolOutputs: true);
        if (output.FirstHit is { } first)
            FillResults(first, IsWalkable(first), results);
        else
            ClearResults(results);
    }

    /// <summary>
    /// PM_gjk_ground_trace (server 0x00855ba0): among the hits within half a unit of the first hit's height, prefer a
    /// walkable one, then the earliest (terrain partitions 0.001 earlier).
    /// </summary>
    internal static void GroundTrace(T6GjkContext gcci, T6GjkTraceResult results, Vector3 start, Vector3 mins,
        Vector3 maxs, Vector3 end, int passEntityNum, int contentMask, Action<float>? firstHitTime = null)
    {
        var gti = traceInputScratch_ ??= new T6GjkTraceInput { Gcci = gcci };
        SetupInto(gti, gcci, start, mins, maxs, end, passEntityNum, contentMask);
        float drop = start.Z - end.Z;
        gti.ExtraTime = 0.5f > drop ? 1f : 0.5f / drop;
        gti.ExitOnPenetration = false;
        gti.SkipSentients = 0f;
        var output = outputListScratch_ ??= new T6GjkTraceOutputList();
        TraceCore(gti, output, poolOutputs: true);
        if (output.FirstHit is not { } firstHit)
        {
            ClearResults(results);
            return;
        }
        firstHitTime?.Invoke(firstHit.HitTime);
        float firstZ = (end.Z - start.Z) * firstHit.HitTime + start.Z;
        T6GjkTraceOutput best = output.List[0];
        float bestTime = best.HitTime;
        bool walkable = IsWalkable(best);
        for (int i = 1; i < output.List.Count; ++i)
        {
            T6GjkTraceOutput gto = output.List[i];
            float time = gto.HitTime;
            float z = (end.Z - start.Z) * time + start.Z;
            if (gto.Gi.Cg.Type == 3)
                time -= DeltaMin;
            float below = firstZ - z;
            if (!(0.5f >= below))
                continue;
            if (walkable)
            {
                if (bestTime > time && IsWalkable(gto))
                {
                    best = gto;
                    bestTime = time;
                }
            }
            else
            {
                bool w = IsWalkable(gto);
                if (bestTime > time || w)
                {
                    walkable = w;
                    best = gto;
                    bestTime = time;
                }
            }
        }
        FillResults(best, walkable, results);
    }
}
