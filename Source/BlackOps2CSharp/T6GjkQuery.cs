using System.Numerics;

namespace T6.Game;

/// <summary>gjk_geom_info_t: one queried geom, its world aabb and the links of the query lists.</summary>
internal sealed class T6GjkGeomInfo
{
    public required T6GjkGeom Cg;            // +0x20 m_cg
    public T6GjkEntityInfo? EntityInfo;       // +0x24 m_ent_info
    public T6PhysMat44 Transform => EntityInfo?.Mat ?? T6PhysMat44.Identity;
    public Vector3 AabbMin, AabbMax;         // +0x00 / +0x10
    public float HitTime;                    // +0x2c: gjk_trace_aabb's entry time of the current query
    public int QueryVisitorCount = -1;       // +0x28
}

/// <summary>gjk_entity_info_t::m_ent_type (ENTITY_TYPE): which query added the entity info.</summary>
internal enum T6GjkEntityType
{
    /// <summary>ET_GENT: a server gentity (gjk_query_output::add(gentity_t*), t6zm 006c7700).</summary>
    Gent = 0,
    /// <summary>ET_CENT: a client centity (gjk_query_output::add(centity_t*), t6zm 004c17f0 / t6mp 00686090).</summary>
    Cent = 1,
    /// <summary>ET_GLASS: a glass of either thread (gjk_query_output::add(Glass*), t6zm 00404b10).</summary>
    Glass = 3,
}

internal sealed class T6GjkEntityInfo
{
    public T6PhysMat44 Mat;
    /// <summary>gjk_entity_info_t::m_ent: a gentity_t (game memory), a centity (<see cref="T6GjkEntityType.Cent"/>: its
    /// cg_entities slot) or a Glass (zone memory).</summary>
    public uint Entity;
    /// <summary>m_ent_type (+0x40).</summary>
    public T6GjkEntityType Type;
    public bool IsGlass => Type == T6GjkEntityType.Glass;
    public int Number, UseCount, BirthTime;
    public int QueryVisitorCount = -1;
}

// Shared query contract: the entity domain of gjk_query's flag 2. The production implementations are the sealed
// T6ServerGame.ServerGjkSource (the server thread: gjk_query_gents, t6zm 0046daf0) and T6ClientScriptWorld.ClientGjkSource
// (a client thread: gjk_query_cents, t6zm 00492f90 / t6mp 00454700); no candidate/shape delegates are accepted here.
// Keeping the contract in shared physics preserves the isolated world harness.
internal abstract class T6GjkEntitySource
{
    internal abstract int PassOwner(int number);
    internal abstract bool ShouldPass(T6GjkQueryInput input, uint entity);
    internal abstract void Validate(T6GjkEntityInfo info);
    internal abstract void PreflightAuxiliary(T6GjkQueryInput input);
    internal abstract void PreflightRegularDomain(T6GjkQueryInput input);
    internal abstract void Query(T6GjkQueryInput input, T6GjkQueryOutput output);
    /// <summary>gjk_trace's skip-sentients test of a gent entity info (t6zm 0058e5c3..0058e5d5): the gent has a sentient.</summary>
    internal abstract bool IsSentientSource(T6GjkEntityInfo info);
}

/// <summary>gjk_query_input shared world and server-gent fields.</summary>
internal sealed class T6GjkQueryInput
{
    public Vector3 CgAabbMin, CgAabbMax;     // the player geom's local aabb, inset by PT_AC_EPS_VEC
    public Vector3 CgPosition;
    public Vector3 CgTranslation;
    public Vector3 AcEpsVec;
    public int Contents;                     // +0x50
    public int PassEntityNum;
    public int PassOwnerNum;
    public bool IsServerThread;              // +0x5c
    public T6ProximityVisitor? ProximityData; // +0x60
    public int ProximityMask;                // +0x64
    public uint QueryFlags;                  // +0x68 m_gjk_query_flags
    /// <summary>m_geom_skip_list: geoms already hit by this slide/push-out, excluded from later queries.</summary>
    public readonly List<T6GjkGeomInfo> GeomSkipList = [];
}

/// <summary>cached_query_info_t.</summary>
internal struct T6CachedQueryInfo
{
    public Vector3 Min, Max;
    public int Contents;
    public uint Flags;

    /// <summary>cached_query_info_t::add_query (server 0x00741440).</summary>
    public void AddQuery(Vector3 queryMin, Vector3 queryMax, Vector3 extra, int contents, uint flags)
    {
        if (Contents == 0)
        {
            Min = new(queryMin.X - extra.X, queryMin.Y - extra.Y, queryMin.Z - extra.Z);
            Max = new(queryMax.X + extra.X, queryMax.Y + extra.Y, queryMax.Z + extra.Z);
            Contents = contents;
            Flags = flags;
            return;
        }
        float minZ = Min.Z + extra.Z, minY = extra.Y + Min.Y, minX = extra.X + Min.X;
        if (queryMin.Z < minZ) minZ = queryMin.Z;
        if (queryMin.Y < minY) minY = queryMin.Y;
        if (queryMin.X < minX) minX = queryMin.X;
        Min = new(minX - extra.X, minY - extra.Y, minZ - extra.Z);
        float maxZ = Max.Z - extra.Z, maxY = Max.Y - extra.Y, maxX = Max.X - extra.X;
        if (maxZ < queryMax.Z) maxZ = queryMax.Z;
        if (maxY < queryMax.Y) maxY = queryMax.Y;
        if (maxX < queryMax.X) maxX = queryMax.X;
        Max = new(extra.X + maxX, extra.Y + maxY, maxZ + extra.Z);
        Contents |= contents;
        Flags |= flags;
    }
}

/// <summary>
/// gjk_query_output: the per-player world geom cache of the GJK player traces (gjkcc_info::m_gjk_query_output). The
/// bpei database keeps each brush / partition's geom id alive across Pmoves while it keeps being queried; the total
/// list holds the geoms created since the last Pmove epilog, most recent first.
/// </summary>
internal sealed class T6GjkQueryOutput
{
    // CACHED_QUERY_RESIZE_EXTRA (0x00bddb80) and PHYS_ZERO_VEC (0x02673810).
    internal static readonly Vector3 ResizeExtra = new(10f, 10f, 10f);

    sealed class Bpei
    {
        public uint GeomId;
        public T6GjkGeomInfo? Data;
    }

    readonly T6CollisionMap map;
    internal T6CollisionMap Map => map;
    readonly Func<uint> nextGeomId;
    // bpei_database_id: world geoms by (kind, index); a gent's geoms by (entity, source) as retail keys them by
    // (gentity pointer, the geom's source pointer: the gent itself, a cbrush_t, a PhysGeomInfo or an XModel).
    readonly Dictionary<(int Kind, uint Id1, uint Id2), Bpei> bpeiMap = [];
    readonly Dictionary<uint, T6GjkEntityInfo?> entityMap = [];
    // The glasses' bpei (Glass*, 0): their own map, as a Glass lives in zone memory and a gent in game memory.
    readonly Dictionary<uint, T6GjkEntityInfo?> glassMap = [];
    // The centities' bpei (centity_t*, 0), by cg_entities slot: only a client thread's output holds any.
    readonly Dictionary<uint, T6GjkEntityInfo?> centMap = [];
    readonly T6StaticVisitor staticVisitor;
    /// <summary>The entity domain gjk_query's flag 2 visits: the server's gentities or a client's centities.</summary>
    internal T6GjkEntitySource? EntitySource;
    int gentQueryVisitorCount, centQueryVisitorCount;   // m_gent_query_visitor_count / m_cent_query_visitor_count (+0xbc)

    public Vector3 QueryAabbMin, QueryAabbMax;              // +0x10 / +0x20
    public T6CachedQueryInfo CachedQueryInfo;                // +0xd0
    public T6CachedQueryInfo AccumQueryInfo;                 // +0x110
    public Vector3 AccumStartOrigin;                         // +0x100
    public readonly List<T6GjkGeomInfo> ListGeomInfo = [];   // m_list_geom_info, in append order
    // m_total_list_geom_info, a prepend list: iterated from the end of this list.
    readonly List<T6GjkGeomInfo> totalList = [];
    /// <summary>The geoms created since the last reset, oldest first (read-only view of the total list).</summary>
    internal IReadOnlyList<T6GjkGeomInfo> TotalGeomInfos => totalList;
    public int QueryVisitorCount;
    public int TotalQueryCount, TotalCachedQueryCount;

    internal T6GjkQueryOutput(T6CollisionMap map, Func<uint> nextGeomId)
    {
        this.map = map;
        this.nextGeomId = nextGeomId;
        staticVisitor = new(map);
        ResetCache();
        AccumStartOrigin = Vector3.Zero;
        AccumQueryInfo.Contents = 0;
        AccumQueryInfo.Flags = 0;
    }

    readonly List<(int, uint, uint)> staleBpeiScratch_ = [];
    readonly List<uint> staleKeyScratch_ = [];

    /// <summary>gjk_query_output::reset_cache (server 0x00741700), with bpei_database_t::update_database.</summary>
    internal void ResetCache()
    {
        staleBpeiScratch_.Clear();
        foreach (var (key, bpei) in bpeiMap)
        {
            if (bpei.Data is null)
                staleBpeiScratch_.Add(key);
            else
                bpei.Data = null;
        }
        foreach (var key in staleBpeiScratch_)
            bpeiMap.Remove(key);
        ResetNullableMap(entityMap, staleKeyScratch_);
        ResetNullableMap(glassMap, staleKeyScratch_);
        ResetNullableMap(centMap, staleKeyScratch_);
        ListGeomInfo.Clear();
        QueryVisitorCount = 0;
        gentQueryVisitorCount = 0;
        centQueryVisitorCount = 0;
        totalList.Clear();
        CachedQueryInfo.Contents = 0;
        CachedQueryInfo.Flags = 0;
    }

    static void ResetNullableMap<TValue>(Dictionary<uint, TValue?> map, List<uint> scratch) where TValue : class
    {
        if (map.Count == 0) return;
        scratch.Clear();
        foreach (var key in map.Keys) scratch.Add(key);
        foreach (var key in scratch)
        {
            if (map[key] is null) map.Remove(key);
            else map[key] = null;
        }
    }

    /// <summary>gjk_query_output::calc_query_aabb (server 0x00741760).</summary>
    internal void CalcQueryAabb(T6GjkQueryInput input)
    {
        Vector3 min = new(input.CgAabbMin.X + input.CgPosition.X, input.CgAabbMin.Y + input.CgPosition.Y,
            input.CgAabbMin.Z + input.CgPosition.Z);
        Vector3 max = new(input.CgAabbMax.X + input.CgPosition.X, input.CgAabbMax.Y + input.CgPosition.Y,
            input.CgAabbMax.Z + input.CgPosition.Z);
        float z = min.Z + input.CgTranslation.Z, x = min.X + input.CgTranslation.X, y = min.Y + input.CgTranslation.Y;
        if (min.Z <= z) z = min.Z;
        if (min.Y <= y) y = min.Y;
        if (min.X <= x) x = min.X;
        QueryAabbMin = new(x - input.AcEpsVec.X, y - input.AcEpsVec.Y, z - input.AcEpsVec.Z);
        z = max.Z + input.CgTranslation.Z;
        x = max.X + input.CgTranslation.X;
        y = max.Y + input.CgTranslation.Y;
        if (z <= max.Z) z = max.Z;
        if (y <= max.Y) y = max.Y;
        if (x <= max.X) x = max.X;
        QueryAabbMax = new(x + input.AcEpsVec.X, y + input.AcEpsVec.Y, z + input.AcEpsVec.Z);
    }

    /// <summary>gjk_query_output::query_prolog (server 0x00741880).</summary>
    internal void QueryProlog(T6GjkQueryInput input)
    {
        ListGeomInfo.Clear();
        ++QueryVisitorCount;
        foreach (T6GjkGeomInfo skipped in input.GeomSkipList)
            skipped.QueryVisitorCount = QueryVisitorCount;
        CalcQueryAabb(input);
    }

    /// <summary>gjk_query_output::cached_query_prolog (server 0x00743040), called by gjkcc_prolog each Pmove.</summary>
    internal void CachedQueryProlog(bool isServerThread, T6ProximityVisitor? proximity, int proximityMask,
        Vector3 startOrigin)
    {
        if (AccumQueryInfo.Contents != 0)
        {
            CachedQueryInfo.Min = new(AccumQueryInfo.Min.X + startOrigin.X - ResizeExtra.X,
                AccumQueryInfo.Min.Y + startOrigin.Y - ResizeExtra.Y, AccumQueryInfo.Min.Z + startOrigin.Z - ResizeExtra.Z);
            CachedQueryInfo.Max = new(AccumQueryInfo.Max.X + startOrigin.X + ResizeExtra.X,
                AccumQueryInfo.Max.Y + startOrigin.Y + ResizeExtra.Y, AccumQueryInfo.Max.Z + startOrigin.Z + ResizeExtra.Z);
            CachedQueryInfo.Contents = AccumQueryInfo.Contents;
            CachedQueryInfo.Flags = AccumQueryInfo.Flags;
            CachedQueryResize(isServerThread, proximity, proximityMask);
        }
        AccumStartOrigin = startOrigin;
        AccumQueryInfo.Contents = 0;
        AccumQueryInfo.Flags = 0;
    }

    /// <summary>gjk_query_output::cached_query_epilog (server 0x007431a0), called at the end of each Pmove.</summary>
    internal void CachedQueryEpilog()
    {
        AccumQueryInfo.Min -= AccumStartOrigin;
        AccumQueryInfo.Max -= AccumStartOrigin;
        ResetCache();
    }

    /// <summary>gjk_query_output::cached_query_resize (server 0x00742f20): gjk_query over the cached box.</summary>
    internal void CachedQueryResize(bool isServerThread, T6ProximityVisitor? proximity, int proximityMask)
    {
        Vector3 savedMin = QueryAabbMin, savedMax = QueryAabbMax;
        QueryAabbMin = CachedQueryInfo.Min;
        QueryAabbMax = CachedQueryInfo.Max;
        var input = new T6GjkQueryInput
        {
            Contents = CachedQueryInfo.Contents,
            QueryFlags = CachedQueryInfo.Flags,
            PassEntityNum = 0x3ff,
            PassOwnerNum = 0x3ff,
            ProximityMask = proximityMask,
            IsServerThread = isServerThread,
            ProximityData = proximity,
        };
        Query(input);
        QueryAabbMin = savedMin;
        QueryAabbMax = savedMax;
    }

    /// <summary>
    /// gjk_query (server 0x00742e10). Flag 1 queries the world (the proximity prims, or the static walk when they
    /// overflowed), then flag2 visits the real bound server source. Legacy unbound
    /// world fixtures retain their existing isolated-world domain. Auxiliary and
    /// unsupported server shapes are preflighted before shared query mutation.
    /// </summary>
    internal void Query(T6GjkQueryInput input)
    {
        if ((input.QueryFlags & 2) != 0) EntitySource?.PreflightRegularDomain(input);
        else EntitySource?.PreflightAuxiliary(input);
        ++TotalQueryCount;
        if ((input.QueryFlags & 1) != 0)
        {
            bool visited = false;
            if (input.ProximityData is { } proximity)
            {
                proximity.Update(QueryAabbMin, QueryAabbMax, input.ProximityMask | input.Contents,
                    T6ProximityVisitor.Expand);
                if (!proximity.Overflow)
                {
                    QueryPrims(input, proximity);
                    visited = true;
                }
            }
            if (!visited) QueryTerrain(input);
        }
        if ((input.QueryFlags & 2) != 0) EntitySource?.Query(input, this);
    }

    /// <summary>gjk_query_prims (server 0x00742290).</summary>
    void QueryPrims(T6GjkQueryInput input, T6ProximityVisitor proximity)
    {
        T6ClipMap clip = map.Clip;
        Vector3 qmin = QueryAabbMin, qmax = QueryAabbMax;
        foreach (T6ColPrim prim in proximity.Prims)
        {
            if (prim.Type == 0)
            {
                T6ClipMap.AabbTree tree = clip.AabbTrees[prim.Index];
                if ((input.Contents & clip.Materials[tree.MaterialIndex].ContentFlags) != 0 &&
                    tree.Origin.X - tree.HalfSize.X <= qmax.X && tree.Origin.Y - tree.HalfSize.Y <= qmax.Y &&
                    tree.Origin.Z - tree.HalfSize.Z <= qmax.Z && qmin.X <= tree.HalfSize.X + tree.Origin.X &&
                    qmin.Y <= tree.HalfSize.Y + tree.Origin.Y && qmin.Z <= tree.HalfSize.Z + tree.Origin.Z)
                    AddPartition(prim.Index);
            }
            else
            {
                T6ClipMap.Brush brush = clip.Brushes[prim.Index];
                if ((input.Contents & brush.Contents) != 0 &&
                    brush.Mins.X <= qmax.X && brush.Mins.Y <= qmax.Y && brush.Mins.Z <= qmax.Z &&
                    qmin.X <= brush.Maxs.X && qmin.Y <= brush.Maxs.Y && qmin.Z <= brush.Maxs.Z)
                    AddBrush(prim.Index);
            }
        }
    }

    /// <summary>gjk_query_terrain (server 0x00742410): a fresh static walk of the query box itself.</summary>
    void QueryTerrain(T6GjkQueryInput input)
    {
        staticVisitor.Brushes.Clear();
        staticVisitor.Trees.Clear();
        staticVisitor.IntersectBox(QueryAabbMin, QueryAabbMax, input.Contents);
        foreach (int brush in staticVisitor.Brushes)
            AddBrush(brush);
        foreach (int tree in staticVisitor.Trees)
            AddPartition(tree);
    }

    Bpei FindOrCreateBpei(int kind, uint id1, uint id2 = 0)
    {
        var key = (kind, id1, id2);
        if (!bpeiMap.TryGetValue(key, out Bpei? bpei))
        {
            bpei = new Bpei { GeomId = nextGeomId() };
            bpeiMap.Add(key, bpei);
        }
        return bpei;
    }

    // The gent being added (m_local_ent_info +0x60, m_local_query_aabb +0x30 / +0x40, m_local_bpei).
    T6GjkEntityInfo? localEntity;
    Vector3 localQueryMin, localQueryMax;
    Bpei? localBpei;
    uint localSource;

    /// <summary>
    /// t6zm 006c7700 (gjk_query_output::add(gentity_t*)) up to create_gjk_geom: the gent's entity info, created with
    /// its transform once per cache lifetime (create_bpei for (entity, 0) consumes a unique id), at most once per gent
    /// query, then the query box in the entity's frame (phys_calc_local_aabb 00612e20). False: already added.
    /// </summary>
    internal bool BeginGent(T6GjkEntityInfo captured)
    {
        uint key = captured.Entity;
        if (!entityMap.TryGetValue(key, out var entity))
        {
            _ = nextGeomId();
            entityMap.Add(key, null);
        }
        if (entity is null) entityMap[key] = entity = captured;
        EntitySource!.Validate(entity);
        if (entity.QueryVisitorCount == gentQueryVisitorCount) return false;
        entity.QueryVisitorCount = gentQueryVisitorCount;
        CalcLocalAabb(QueryAabbMin, QueryAabbMax, entity.Mat, out localQueryMin, out localQueryMax);
        localEntity = entity;
        localBpei = null;
        return true;
    }

    /// <summary>
    /// gjk_query_output::add(input, Glass*) (server 00742060, t6zm 00404b10) up to create_brush_model_gjk_geom: the glass's
    /// bpei (glass, 0), created once per cache lifetime (create_bpei consumes a unique id) with an ET_GLASS entity info whose
    /// matrix is AnglesToAxis(glass angles) over the glass origin; at most once per gent query (m_gent_query_visitor_count)
    /// the query box in the glass's frame (phys_calc_local_aabb). False: already added this query.
    /// </summary>
    internal bool BeginGlass(uint glass, int index, in T6PhysMat44 mat)
    {
        if (!glassMap.TryGetValue(glass, out var info))
        {
            _ = nextGeomId();
            glassMap.Add(glass, null);
        }
        if (info is null) glassMap[glass] = info = new T6GjkEntityInfo { Mat = mat, Entity = glass, Number = index, Type = T6GjkEntityType.Glass };
        if (info.QueryVisitorCount == gentQueryVisitorCount) return false;
        info.QueryVisitorCount = gentQueryVisitorCount;
        CalcLocalAabb(QueryAabbMin, QueryAabbMax, info.Mat, out localQueryMin, out localQueryMax);
        localEntity = info;
        localBpei = null;
        return true;
    }

    /// <summary>
    /// gjk_query_output::add(input, centity_t*) (t6zm 004c17f0, t6mp 00686090, server 00741ec0) up to create_gjk_geom: the
    /// centity's bpei (cent, 0), created once per cache lifetime (create_bpei consumes a unique id) with the ET_CENT entity
    /// info the caller captured from cent->pose; at most once per cent query (m_cent_query_visitor_count, +0xbc) the query
    /// box in the entity's frame (phys_calc_local_aabb 00612e20). False: already added this query.
    /// </summary>
    internal bool BeginCent(T6GjkEntityInfo captured)
    {
        if (captured.Type != T6GjkEntityType.Cent)
            throw new InvalidOperationException("gjk_query_output::add(centity_t*) of an entity info that is not ET_CENT");
        uint key = captured.Entity;
        if (!centMap.TryGetValue(key, out var info))
        {
            _ = nextGeomId();
            centMap.Add(key, null);
        }
        if (info is null) centMap[key] = info = captured;
        if (info.QueryVisitorCount == centQueryVisitorCount) return false;
        info.QueryVisitorCount = centQueryVisitorCount;
        CalcLocalAabb(QueryAabbMin, QueryAabbMax, info.Mat, out localQueryMin, out localQueryMax);
        localEntity = info;
        localBpei = null;
        return true;
    }

    /// <summary>gjk_query_output::get_local_query_aabb (vtable +8).</summary>
    internal void GetLocalQueryAabb(out Vector3 min, out Vector3 max)
    {
        min = localQueryMin;
        max = localQueryMax;
    }

    /// <summary>
    /// gjk_query_output::query_create_prolog_1 (vtable +0x14): the source's local box must touch the local query box
    /// (comiss: an unordered lane fails); then query_create_prolog (+0xc) finds or creates the bpei of
    /// (entity, source). True: the source has no geom in this cache lifetime yet. A source is the gent itself (game
    /// memory) or a zone pointer (a cbrush_t, a PhysGeomInfo, an XModel); the two address spaces key apart.
    /// </summary>
    internal bool QueryCreateProlog(Vector3 min, Vector3 max, uint source, bool zoneSource = true)
    {
        if (!(localQueryMin.X <= max.X && localQueryMin.Y <= max.Y && localQueryMin.Z <= max.Z &&
            min.X <= localQueryMax.X && min.Y <= localQueryMax.Y && min.Z <= localQueryMax.Z))
            return false;
        // A glass's brushes key apart from a gent's (the Glass is a zone pointer, the gent a game-memory one), a centity's
        // (a cg_entities slot) apart from both.
        int kind = localEntity!.Type switch
        {
            T6GjkEntityType.Glass => 4,
            T6GjkEntityType.Cent => zoneSource ? 6 : 5,
            _ => zoneSource ? 3 : 2,
        };
        localBpei = FindOrCreateBpei(kind, localEntity.Entity, source);
        localSource = source;
        return localBpei.Data is null;
    }

    /// <summary>
    /// gjk_query_output::query_create_epilog (vtable +0x18): the geom takes the bpei's id and flag 4, and its geom info
    /// (create_geom_info without a box: the shape's calc_aabb under the entity transform) heads the total list.
    /// </summary>
    internal void QueryCreateEpilog(T6GjkGeom geom, uint source)
    {
        if (localBpei is null || localSource != source)
            throw new InvalidOperationException("query_create_epilog without the prolog of the same source");
        if ((geom.Flags & 8) != 0)
            throw new NotSupportedException("create_geom_info: a geom with its own transform (flag 8) is not reached");
        geom.Flags |= 4;
        geom.GeomId = localBpei.GeomId;
        geom.CalcAabb(localEntity!.Mat, out Vector3 worldMin, out Vector3 worldMax);
        var info = new T6GjkGeomInfo { Cg = geom, EntityInfo = localEntity, AabbMin = worldMin, AabbMax = worldMax };
        totalList.Add(info);
        localBpei.Data = info;
        localBpei = null;
    }

    // ===== t6zm 00612e20: phys_calc_local_aabb(mn, mx, xform, local_mn, local_mx) =====
    // The box's center less the origin through the transposed rotation, its half extents through |rotation|.
    internal static void CalcLocalAabb(Vector3 mn, Vector3 mx, in T6PhysMat44 m, out Vector3 min, out Vector3 max)
    {
        float hx = (mx.X - mn.X) * 0.5f, hy = (mx.Y - mn.Y) * 0.5f, hz = (mx.Z - mn.Z) * 0.5f;
        float ex = (MathF.Abs(m.X.Y) * hy + MathF.Abs(m.X.X) * hx) + MathF.Abs(m.X.Z) * hz;
        float ey = (MathF.Abs(m.Y.Y) * hy + MathF.Abs(m.Y.X) * hx) + MathF.Abs(m.Y.Z) * hz;
        float ez = (MathF.Abs(m.Z.Y) * hy + MathF.Abs(m.Z.X) * hx) + MathF.Abs(m.Z.Z) * hz;
        float cx = (mn.X + mx.X) * 0.5f - m.W.X, cy = (mn.Y + mx.Y) * 0.5f - m.W.Y, cz = (mn.Z + mx.Z) * 0.5f - m.W.Z;
        float lx = (m.X.Y * cy + m.X.X * cx) + m.X.Z * cz;
        float ly = (m.Y.Y * cy + m.Y.X * cx) + m.Y.Z * cz;
        float lz = (m.Z.X * cx + m.Z.Y * cy) + m.Z.Z * cz;
        min = new(lx - ex, ly - ey, lz - ez);
        max = new(lx + ex, ly + ey, lz + ez);
    }

    internal void BeginGentQuery() => ++gentQueryVisitorCount;
    /// <summary>gjk_query_cents' first statement (t6zm 00492fa9, t6mp 00454700): ++m_cent_query_visitor_count.</summary>
    internal void BeginCentQuery() => ++centQueryVisitorCount;

    // Actual005cd7f0: expand all three lanes before applying guarded 1/cos(pi/12).
    internal static void ExpandRegularHullBounds(ref Vector3 min, ref Vector3 max)
    {
        float scale = BitConverter.UInt32BitsToSingle(0x3f8483ee);
        min = new((min.X - 0.125f) * scale, (min.Y - 0.125f) * scale, (min.Z - 0.125f) * scale);
        max = new((max.X + 0.125f) * scale, (max.Y + 0.125f) * scale, (max.Z + 0.125f) * scale);
    }

    /// <summary>gjk_query_output::add(cbrush_t*) (server 0x00741c90), with gjk_brush_t::create (0x0073c6c0).</summary>
    void AddBrush(int index)
    {
        Bpei bpei = FindOrCreateBpei(1, (uint)index);
        if (bpei.Data is not null)
            return;
        T6ClipMap.Brush brush = map.Clip.Brushes[index];
        T6GjkGeom geom;
        if (brush.NumSides == 0)
        {
            Vector3 center = new((brush.Maxs.X + brush.Mins.X) * 0.5f, (brush.Mins.Y + brush.Maxs.Y) * 0.5f,
                (brush.Maxs.Z + brush.Mins.Z) * 0.5f);
            Vector3 dims = new((brush.Maxs.X - brush.Mins.X) * 0.5f, (brush.Maxs.Y - brush.Mins.Y) * 0.5f,
                (brush.Maxs.Z - brush.Mins.Z) * 0.5f);
            geom = new T6GjkAabb { CenterLocal = center, Dims = dims };
        }
        else
            geom = new T6GjkBrush
            {
                Vertices = map.BrushVerts[index],
                Mins = brush.Mins,
                Maxs = brush.Maxs,
                Sides = map.BrushSides[index],
            };
        geom.Contents = brush.Contents;
        geom.HasBrush = true;
        geom.ResultContents = brush.Contents;
        geom.ResultSurfaceFlags = brush.MaterialSurfaceFlags;
        geom.GeomId = bpei.GeomId;
        bpei.Data = CreateGeomInfo(geom, brush.Mins, brush.Maxs);
    }

    /// <summary>gjk_query_output::add(CollisionPartition*, CollisionAabbTree*) (server 0x00741bb0).</summary>
    void AddPartition(int treeIndex)
    {
        T6ClipMap clip = map.Clip;
        T6ClipMap.AabbTree tree = clip.AabbTrees[treeIndex];
        int partition = tree.U;
        Bpei bpei = FindOrCreateBpei(0, (uint)partition);
        if (bpei.Data is not null)
            return;
        T6ClipMap.Material material = clip.Materials[tree.MaterialIndex];
        var geom = new T6GjkPartition
        {
            Vertices = map.PartitionVerts[partition],
            Triangles = map.PartitionTriangles[partition],
            Contents = material.ContentFlags,
            ResultContents = material.ContentFlags,
            ResultSurfaceFlags = material.SurfaceFlags,
            GeomId = bpei.GeomId,
        };
        Vector3 min = new(tree.Origin.X - tree.HalfSize.X, tree.Origin.Y - tree.HalfSize.Y, tree.Origin.Z - tree.HalfSize.Z);
        Vector3 max = new(tree.HalfSize.X + tree.Origin.X, tree.HalfSize.Y + tree.Origin.Y, tree.HalfSize.Z + tree.Origin.Z);
        bpei.Data = CreateGeomInfo(geom, min, max);
    }

    /// <summary>gjk_query_output::create_geom_info (server 0x00741a90): prepended to the total list.</summary>
    T6GjkGeomInfo CreateGeomInfo(T6GjkGeom geom, Vector3 min, Vector3 max)
    {
        var info = new T6GjkGeomInfo { Cg = geom, AabbMin = min, AabbMax = max };
        totalList.Add(info);
        return info;
    }

    /// <summary>gjk_query_cached (server 0x00743280).</summary>
    internal void QueryCached(T6GjkQueryInput input)
    {
        if ((input.QueryFlags & 2) != 0) EntitySource?.PreflightRegularDomain(input);
        else EntitySource?.PreflightAuxiliary(input);
        ++TotalCachedQueryCount;
        int cachedContents = CachedQueryInfo.Contents;
        if (cachedContents == 0 ||
            LessOrUnordered(QueryAabbMin.X, CachedQueryInfo.Min.X) || LessOrUnordered(QueryAabbMin.Y, CachedQueryInfo.Min.Y) ||
            LessOrUnordered(QueryAabbMin.Z, CachedQueryInfo.Min.Z) || LessOrUnordered(CachedQueryInfo.Max.X, QueryAabbMax.X) ||
            LessOrUnordered(CachedQueryInfo.Max.Y, QueryAabbMax.Y) || LessOrUnordered(CachedQueryInfo.Max.Z, QueryAabbMax.Z) ||
            (cachedContents & input.Contents) != input.Contents ||
            (CachedQueryInfo.Flags & input.QueryFlags) != input.QueryFlags)
        {
            CachedQueryInfo.AddQuery(QueryAabbMin, QueryAabbMax, ResizeExtra, input.Contents, input.QueryFlags);
            CachedQueryResize(input.IsServerThread, input.ProximityData, input.ProximityMask);
        }
        AccumQueryInfo.AddQuery(QueryAabbMin, QueryAabbMax, Vector3.Zero, input.Contents, input.QueryFlags);
        for (int i = totalList.Count - 1; i >= 0; --i)
        {
            T6GjkGeomInfo info = totalList[i];
            if ((input.Contents & info.Cg.Contents) == 0 ||
                (input.QueryFlags & (info.EntityInfo is null ? 1u : 2u)) == 0)
                continue;
            // gjk_query_cached (server 00743280): only a gent (query_should_pass_gentity) or a centity
            // (query_should_pass_centity) is filtered, by the domain that added it; a glass (ET_GLASS) goes straight to the
            // visitor test.
            if (info.EntityInfo is { IsGlass: false } entity)
            {
                EntitySource!.Validate(entity);
                if (EntitySource.ShouldPass(input, entity.Entity)) continue;
            }
            if (info.QueryVisitorCount == QueryVisitorCount)
                continue;
            info.QueryVisitorCount = QueryVisitorCount;
            Vector3 mn = new(info.AabbMin.X - input.CgAabbMax.X, info.AabbMin.Y - input.CgAabbMax.Y,
                info.AabbMin.Z - input.CgAabbMax.Z);
            Vector3 mx = new(info.AabbMax.X - input.CgAabbMin.X, info.AabbMax.Y - input.CgAabbMin.Y,
                info.AabbMax.Z - input.CgAabbMin.Z);
            if (TraceAabb(input.CgPosition, input.CgTranslation, mn, mx, out float hitTime))
            {
                info.HitTime = hitTime;
                ListGeomInfo.Add(info);
            }
        }
    }

    const float AcEps = 0.125f;     // PT_AC_EPS (0x00ab6c2c)
    const float XDelta = 0.0625f;   // MY_XDELTA (0x00b82a80)

    static bool LessOrUnordered(float a, float b) => a < b || float.IsNaN(a) || float.IsNaN(b);

    /// <summary>gjk_trace_aabb (server 0x00741590): the entry time of a point swept into an expanded aabb.</summary>
    internal static bool TraceAabb(Vector3 p0, Vector3 dir, Vector3 aabbMin, Vector3 aabbMax, out float t)
    {
        float tmin = 0f, tmax = 1f;
        t = 0f;
        for (int axis = 0; axis < 3; ++axis)
        {
            float p = axis == 0 ? p0.X : axis == 1 ? p0.Y : p0.Z;
            float d = axis == 0 ? dir.X : axis == 1 ? dir.Y : dir.Z;
            float lo = axis == 0 ? aabbMin.X : axis == 1 ? aabbMin.Y : aabbMin.Z;
            float hi = axis == 0 ? aabbMax.X : axis == 1 ? aabbMax.Y : aabbMax.Z;
            if (!Slab(p - hi, d + (p - hi), ref tmin, ref tmax))
                return false;
            float a = -(p - lo);
            if (!Slab(a, a - d, ref tmin, ref tmax))
                return false;
        }
        t = tmin;
        return true;
    }

    // One face of gjk_trace_aabb: a is the start's distance outside the face, b the end's.
    static bool Slab(float a, float b, ref float tmin, ref float tmax)
    {
        if (a > 0f)
        {
            float limit = AcEps > a ? a : AcEps;
            if (b < limit || float.IsNaN(b) || float.IsNaN(limit))
            {
                float denominator = a - b;
                float numerator = a - AcEps;
                if (numerator > denominator * tmin)
                {
                    tmin = numerator / denominator;
                    return !(tmin >= tmax);
                }
                return true;
            }
            return !(a > XDelta);
        }
        if (b > 0f)
        {
            float numerator = a - XDelta;
            float denominator = a - b;
            if (denominator * tmax > numerator)
            {
                tmax = numerator / denominator;
                return !(tmin >= tmax);
            }
        }
        return true;
    }
}
