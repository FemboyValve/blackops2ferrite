using System.Numerics;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>
/// Availability-gated bridge from the T6 server navigation layer to Ferrite Engine's
/// <see cref="PolygonNavigation"/>, <see cref="WorldNavigation"/>, and <see cref="WorldDebugDraw"/> APIs.
/// Headless oracle tests leave <see cref="T6ServerGame.EngineNavigation"/> null (or unavailable)
/// so retail <c>pathnode_t</c> behaviour stays untouched.
/// </summary>
internal interface IT6EngineNavigation : IDisposable
{
    bool IsAvailable { get; }
    bool SupportsCrowd { get; }
    bool SupportsCarving { get; }
    bool IsRuntimeBakeInProgress => false;
    bool IsDebugDrawEnabled => false;
    void Tick() { }
    bool TryProjectToSurface(Vector3 origin, out Vector3 projected);
    bool TryFindPath(Vector3 start, Vector3 goal, Span<Vector3> outPoints, out int pointCount);
    void SyncEntityObstacle(int entityNum, Vector3 center, Vector3 halfExtents, float yawDeg, bool block);
    bool TrySampleGoalDistances(ReadOnlySpan<Vector3> goals, ReadOnlySpan<Vector3> probes, Span<float> outDistances);
    void ClearObstacles();
    void DrawDebugLine(Vector3 start, Vector3 end, Color color, float duration = 0f, bool throughWalls = false) { }
    void DrawDebugBox(Vector3 center, Vector3 halfExtents, Color color, float duration = 0f, bool throughWalls = false) { }
    void DrawDebugText(Vector3 location, string text, Color color, float duration = 0f, bool throughWalls = false) { }
}

internal sealed class T6EngineNavigationBridge : IT6EngineNavigation
{
    static readonly Vector3 DefaultProjectExtent = new(192f, 192f, 128f);

    // T6 player/AI capsule dimensions in world units (inches: 15u = 0.381m, 70u = 1.778m, 18u = 0.457m).
    const float T6AgentRadius = 15f;
    const float T6AgentHeight = 70f;
    const float T6AgentMaxClimb = 18f;
    const float T6AgentMaxSlopeDegrees = 45f;
    static readonly NavigationBuildBounds DefaultRuntimeBakeBounds =
        new(new Vector3(-8192f, -8192f, -2048f), new Vector3(8192f, 8192f, 2048f));

    readonly World world_;
    readonly Action<string>? log_;
    readonly NavigationBuildBounds runtimeBakeBounds_;
    readonly Dictionary<int, PolyNavObstacleHandle> entityObstacles_ = new();
    CancellationTokenSource? runtimeBakeCts_;
    Task<NavigationBuildResult>? runtimeBakeTask_;
    bool runtimeBakeAttempted_;
    bool surfaceSnapUnsupported_;
    bool turnedObstaclesUnsupported_;
    bool distanceFieldsUnsupported_;
    bool obstacleLimitLogged_;
    bool disposed_;

    public T6EngineNavigationBridge(World world, Action<string>? log = null, NavigationBuildBounds? runtimeBakeBounds = null)
    {
        world_ = world ?? throw new ArgumentNullException(nameof(world));
        log_ = log;
        runtimeBakeBounds_ = runtimeBakeBounds ?? DefaultRuntimeBakeBounds;
    }

    public bool IsAvailable =>
        !disposed_ && (world_.PolygonNavigation.IsAvailable || world_.Navigation.IsAvailable);

    public bool SupportsCrowd =>
        !disposed_ && world_.PolygonNavigation.SupportsCrowd;

    public bool SupportsCarving =>
        !disposed_ && world_.PolygonNavigation.SupportsCarving;

    public bool IsRuntimeBakeInProgress =>
        !disposed_ && runtimeBakeTask_ is { IsCompleted: false };

    public bool IsDebugDrawEnabled =>
        !disposed_ && DebugFeatures.DebugDraw && world_.DebugDraw.IsEnabled;

    public void Tick()
    {
        if (disposed_)
            return;

        if (!runtimeBakeAttempted_)
        {
            runtimeBakeAttempted_ = true;
            TryStartRuntimeBake();
        }

        PollRuntimeBake();
    }

    void TryStartRuntimeBake()
    {
        PolygonNavigation polyNav = world_.PolygonNavigation;
        if (polyNav.IsAvailable)
            return;

        bool canBuild;
        try
        {
            canBuild = polyNav.CanBuild;
        }
        catch (NotSupportedException)
        {
            canBuild = false;
        }

        if (!canBuild)
        {
            log_?.Invoke("[T6Nav] Runtime navmesh build is not available on this world; continuing with retail pathnodes.");
            return;
        }

        var request = new NavigationBuildRequest
        {
            Agent = new NavigationBuildAgent(
                Radius: T6AgentRadius,
                Height: T6AgentHeight,
                StepHeight: T6AgentMaxClimb,
                SlopeDegrees: T6AgentMaxSlopeDegrees,
                ProfileId: 0),
            Geometry = new NavigationBuildGeometry { Bounds = [runtimeBakeBounds_] },
            IncludeStaticCollision = true,
            CarveLayers = false,
            Replace = false,
        };

        var cts = new CancellationTokenSource();
        try
        {
            runtimeBakeCts_ = cts;
            runtimeBakeTask_ = polyNav.BuildAsync(request, cts.Token);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            runtimeBakeCts_ = null;
            runtimeBakeTask_ = null;
            cts.Dispose();
            log_?.Invoke($"[T6Nav] Runtime navmesh build could not start: {ex.Message}");
        }
    }

    void PollRuntimeBake()
    {
        if (runtimeBakeTask_ is not { IsCompleted: true } completedTask)
            return;

        runtimeBakeTask_ = null;
        if (runtimeBakeCts_ != null)
        {
            runtimeBakeCts_.Dispose();
            runtimeBakeCts_ = null;
        }

        if (completedTask.IsFaulted)
        {
            string message = completedTask.Exception?.GetBaseException().Message ?? "unknown error";
            log_?.Invoke($"[T6Nav] Runtime navmesh build faulted: {message}");
            return;
        }

        if (completedTask.IsCanceled)
        {
            log_?.Invoke("[T6Nav] Runtime navmesh build was cancelled.");
            return;
        }

        NavigationBuildResult result = completedTask.Result;
        if (result.Succeeded)
        {
            log_?.Invoke($"[T6Nav] Runtime navmesh ready ({result.TilesBaked} baked tiles, {result.Bodies} static bodies).");
        }
        else
        {
            log_?.Invoke($"[T6Nav] Runtime navmesh build ended with {result.Outcome}: {result.Message}");
        }
    }

    public void DrawDebugLine(Vector3 start, Vector3 end, Color color, float duration = 0f, bool throughWalls = false)
    {
        if (disposed_ || !DebugFeatures.DebugDraw || !IsFinite(start) || !IsFinite(end))
            return;
        world_.DebugDraw.Line(start, end, color, duration, throughWalls);
    }

    public void DrawDebugBox(Vector3 center, Vector3 halfExtents, Color color, float duration = 0f, bool throughWalls = false)
    {
        if (disposed_ || !DebugFeatures.DebugDraw || !IsFinite(center) || !IsFinite(halfExtents))
            return;
        world_.DebugDraw.Box(center, Vector3.Max(halfExtents, Vector3.Zero), rotation: null, color, duration, throughWalls);
    }

    public void DrawDebugText(Vector3 location, string text, Color color, float duration = 0f, bool throughWalls = false)
    {
        if (disposed_ || !DebugFeatures.DebugDraw || string.IsNullOrEmpty(text) || !IsFinite(location))
            return;
        world_.DebugDraw.Text(location, text, color, WorldDebugDraw.DefaultTextSize, duration, throughWalls);
    }

    public bool TryProjectToSurface(Vector3 origin, out Vector3 projected)
    {
        projected = default;
        if (disposed_ || !IsFinite(origin))
            return false;

        PolygonNavigation polyNav = world_.PolygonNavigation;
        if (polyNav.IsAvailable)
        {
            if (!surfaceSnapUnsupported_)
            {
                try
                {
                    if (polyNav.ProjectPointToSurface(origin, default, out PolyNavSurfaceSnap snap) && snap.Found)
                    {
                        projected = snap.Position;
                        return true;
                    }
                }
                catch (NotSupportedException)
                {
                    surfaceSnapUnsupported_ = true;
                }
            }

            if (polyNav.ProjectPoint(origin, DefaultProjectExtent, out PolyNavProjectResult result) && result.Found)
            {
                projected = result.Position;
                return true;
            }
        }

        WorldNavigation areaNav = world_.Navigation;
        if (areaNav.IsAvailable && areaNav.ProjectPoint(origin, DefaultProjectExtent, out Vector3 onMesh, out _))
        {
            projected = onMesh;
            return true;
        }

        return false;
    }

    public bool TryFindPath(Vector3 start, Vector3 goal, Span<Vector3> outPoints, out int pointCount)
    {
        pointCount = 0;
        if (disposed_ || outPoints.IsEmpty || !IsFinite(start) || !IsFinite(goal))
            return false;

        PolygonNavigation polyNav = world_.PolygonNavigation;
        if (polyNav.IsAvailable)
        {
            int capacity = Math.Min(outPoints.Length, PolygonNavigation.MaxPathPoints);
            Span<PolyNavPathPoint> buffer = capacity <= 64
                ? stackalloc PolyNavPathPoint[capacity]
                : new PolyNavPathPoint[capacity];
            PolyNavPathResult result = polyNav.FindPath(start, goal, buffer);
            if (result.Status is PolyNavPathStatus.Complete or PolyNavPathStatus.Partial && result.PointCount > 0)
            {
                int count = Math.Min(result.PointCount, outPoints.Length);
                int offset = result.PointOffset;
                for (int i = 0; i < count; ++i)
                    outPoints[i] = buffer[offset + i].Position;
                pointCount = count;
                return true;
            }
        }

        WorldNavigation areaNav = world_.Navigation;
        if (areaNav.IsAvailable)
        {
            int capacity = Math.Min(outPoints.Length, WorldNavigation.MaxPathPoints);
            Span<NavPathPoint> buffer = capacity <= 64
                ? stackalloc NavPathPoint[capacity]
                : new NavPathPoint[capacity];
            NavPathStatus status = areaNav.FindPath(start, goal, buffer, out int count);
            if (status is NavPathStatus.Complete or NavPathStatus.Partial && count > 0)
            {
                int written = Math.Min(count, outPoints.Length);
                for (int i = 0; i < written; ++i)
                    outPoints[i] = buffer[i].Position;
                pointCount = written;
                return true;
            }
        }

        return false;
    }

    public void SyncEntityObstacle(int entityNum, Vector3 center, Vector3 halfExtents, float yawDeg, bool block)
    {
        if (disposed_)
            return;

        PolygonNavigation polyNav = world_.PolygonNavigation;
        if (!block)
        {
            if (entityObstacles_.Remove(entityNum, out PolyNavObstacleHandle existing) &&
                existing.IsValid && polyNav.IsAvailable)
            {
                try { polyNav.RemoveObstacle(existing); }
                catch (Exception) { }
            }
            return;
        }

        if (!polyNav.IsAvailable || !IsFinite(center) || !IsFinite(halfExtents) || !float.IsFinite(yawDeg))
            return;

        Vector3 clampedHalfExtents = Vector3.Max(halfExtents, Vector3.Zero);
        if (clampedHalfExtents == Vector3.Zero)
            return;

        float yawRad = yawDeg * (MathF.PI / 180f);
        if (entityObstacles_.TryGetValue(entityNum, out PolyNavObstacleHandle handle) && handle.IsValid)
        {
            bool moved = false;
            if (!turnedObstaclesUnsupported_)
            {
                try
                {
                    moved = polyNav.MoveObstacle(handle, center, clampedHalfExtents, yawRad);
                }
                catch (NotSupportedException)
                {
                    turnedObstaclesUnsupported_ = true;
                    try { moved = polyNav.MoveObstacle(handle, center); }
                    catch (InvalidOperationException) { moved = false; }
                }
                catch (InvalidOperationException)
                {
                    moved = false;
                }
            }
            else
            {
                try { moved = polyNav.MoveObstacle(handle, center); }
                catch (InvalidOperationException) { moved = false; }
            }

            if (moved)
                return;

            entityObstacles_.Remove(entityNum);
        }

        PolyNavObstacleDesc desc = PolyNavObstacleDesc.Box(center, clampedHalfExtents);
        if (!turnedObstaclesUnsupported_ && yawRad != 0f)
            desc = desc with { Yaw = yawRad };

        try
        {
            PolyNavObstacleHandle added = polyNav.AddObstacle(desc);
            if (added.IsValid)
                entityObstacles_[entityNum] = added;
        }
        catch (NotSupportedException)
        {
            turnedObstaclesUnsupported_ = true;
            try
            {
                PolyNavObstacleHandle added = polyNav.AddObstacle(PolyNavObstacleDesc.Box(center, clampedHalfExtents));
                if (added.IsValid)
                    entityObstacles_[entityNum] = added;
            }
            catch (InvalidOperationException) { }
        }
        catch (InvalidOperationException ex)
        {
            if (!obstacleLimitLogged_)
            {
                obstacleLimitLogged_ = true;
                log_?.Invoke($"[T6Nav] Failed to add dynamic obstacle for entity {entityNum}: {ex.Message}");
            }
        }
    }

    public bool TrySampleGoalDistances(ReadOnlySpan<Vector3> goals, ReadOnlySpan<Vector3> probes, Span<float> outDistances)
    {
        if (disposed_ || distanceFieldsUnsupported_ || goals.IsEmpty || probes.IsEmpty ||
            outDistances.Length < probes.Length ||
            goals.Length > PolygonNavigation.MaxFieldGoals ||
            probes.Length > PolygonNavigation.MaxBatch)
        {
            return false;
        }

        PolygonNavigation polyNav = world_.PolygonNavigation;
        if (!polyNav.IsAvailable)
            return false;

        foreach (Vector3 goal in goals)
            if (!IsFinite(goal)) return false;
        foreach (Vector3 probe in probes)
            if (!IsFinite(probe)) return false;

        Span<PolyNavDistance> results = probes.Length <= 64
            ? stackalloc PolyNavDistance[probes.Length]
            : new PolyNavDistance[probes.Length];

        int reached;
        PolyNavFieldSummary summary;
        try
        {
            reached = polyNav.SampleNavigationDistances(probes, goals, results, out summary);
        }
        catch (NotSupportedException)
        {
            distanceFieldsUnsupported_ = true;
            return false;
        }

        if (summary.State != PolyNavFieldState.Ready && reached == 0)
            return false;

        for (int i = 0; i < probes.Length; ++i)
            outDistances[i] = results[i].Status == PolyNavFieldStatus.Reached ? results[i].Distance : float.PositiveInfinity;
        return true;
    }

    public void ClearObstacles()
    {
        if (entityObstacles_.Count == 0)
            return;

        PolygonNavigation polyNav = world_.PolygonNavigation;
        if (polyNav.IsAvailable)
        {
            foreach (PolyNavObstacleHandle handle in entityObstacles_.Values)
            {
                if (!handle.IsValid) continue;
                try { polyNav.RemoveObstacle(handle); }
                catch (Exception) { }
            }
        }
        entityObstacles_.Clear();
    }

    public void Dispose()
    {
        if (disposed_)
            return;
        if (runtimeBakeCts_ != null)
        {
            try { runtimeBakeCts_.Cancel(); }
            catch (ObjectDisposedException) { }
            runtimeBakeCts_.Dispose();
            runtimeBakeCts_ = null;
        }
        runtimeBakeTask_ = null;
        ClearObstacles();
        disposed_ = true;
    }

    static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

internal sealed partial class T6ServerGame
{
    const float DebugNavNodeRadius = 1024f;
    const float DebugNavNodeRadiusSq = DebugNavNodeRadius * DebugNavNodeRadius;
    const int MaxDebugNavNodesPerFrame = 128;
    const int MaxDebugNavLinkEdgesPerFrame = 512;
    const int MaxDebugNavPathSegmentsPerFrame = 512;
    const int MaxRetailPathPoints = 32;

    static readonly Vector3 DebugNavNodeHalfExtents = new(12f, 12f, 12f);
    static readonly Vector3 DebugNavNodeZOffset = new(0f, 0f, 12f);
    static readonly Vector3 DebugNavPathZOffset = new(0f, 0f, 16f);
    static readonly Color DebugNavNodeColor = new(80, 180, 255);
    static readonly Color DebugNavConnectedLinkColor = new(40, 220, 60);
    static readonly Color DebugNavDisconnectedLinkColor = new(235, 50, 50);
    static readonly Color DebugNavBotPathColor = new(0, 235, 255);
    static readonly Color DebugNavAiPathColor = new(255, 230, 40);

    /// <summary>
    /// Optional Ferrite engine navigation bridge mounted by the live listen server.
    /// Null in headless oracle tests so retail pathnode behaviour stays untouched.
    /// </summary>
    internal IT6EngineNavigation? EngineNavigation { get; set; }

    /// <summary>
    /// Dvar-gated developer navigation overlay (<c>ai_showNodes</c> / <c>ai_showPaths</c>) backed by
    /// Ferrite's world-space debug draw. Bounded per frame so live play stays responsive.
    /// </summary>
    internal void Path_DrawDebug(IT6EngineNavigation nav)
    {
        if (nav is null || !nav.IsDebugDrawEnabled)
            return;

        bool showNodes = DvarBoolOrFalse("ai_showNodes");
        bool showPaths = DvarBoolOrFalse("ai_showPaths");
        if (!showNodes && !showPaths)
            return;

        if (showNodes)
            DrawDebugPathNodes(nav);

        if (showPaths)
            DrawDebugActivePaths(nav);
    }

    Vector3 ResolveDebugFocusOrigin()
    {
        Vector3 fallbackClient = default;
        bool hasFallbackClient = false;

        int maxClients = Math.Min(level_maxclients, T6GameMemory.MAX_CLIENTS);
        for (int i = 0; i < maxClients; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;

            Vector3 origin = ReadEntityOrigin(ent);
            if (!SV_IsBot(i))
                return origin;

            if (!hasFallbackClient)
            {
                fallbackClient = origin;
                hasFallbackClient = true;
            }
        }

        if (hasFallbackClient)
            return fallbackClient;

        if (PathNodes != 0 && PathNodesInUse > 0 && Database is not null)
            return BotNodePosition(PathNodeAt(PathNodes, 0));

        return Vector3.Zero;
    }

    Vector3 ReadEntityOrigin(uint ent) => new(
        mem.F32(ent + GE.r_currentOrigin),
        mem.F32(ent + GE.r_currentOrigin + 4),
        mem.F32(ent + GE.r_currentOrigin + 8));

    void DrawDebugPathNodes(IT6EngineNavigation nav)
    {
        if (PathNodes == 0 || PathNodesInUse <= 0 || Database is null)
            return;

        XMemory zone = Database.Memory;
        Vector3 focusOrigin = ResolveDebugFocusOrigin();
        int drawnNodes = 0;
        int drawnEdges = 0;

        for (int i = 0; i < PathNodesInUse && drawnNodes < MaxDebugNavNodesPerFrame; ++i)
        {
            uint node = PathNodeAt(PathNodes, i);
            Vector3 nodePos = BotNodePosition(node);
            if (Vector3.DistanceSquared(nodePos, focusOrigin) > DebugNavNodeRadiusSq)
                continue;

            Vector3 nodeCenter = nodePos + DebugNavNodeZOffset;
            nav.DrawDebugBox(nodeCenter, DebugNavNodeHalfExtents, DebugNavNodeColor);
            ++drawnNodes;

            uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            int totalLinks = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            if (links == 0 || totalLinks <= 0 || drawnEdges >= MaxDebugNavLinkEdgesPerFrame)
                continue;

            int liveLinks = Math.Clamp((int)zone.I16(node + PN_wLinkCount), 0, totalLinks);
            for (int l = 0; l < totalLinks && drawnEdges < MaxDebugNavLinkEdgesPerFrame; ++l)
            {
                uint link = links + (uint)(l * L.pathlink_s.Size);
                int targetIndex = zone.U16(link + (uint)L.pathlink_s.nodeNum);
                if (targetIndex < 0 || targetIndex >= PathNodesInUse)
                    continue;

                bool disconnected = l >= liveLinks || zone.U8(link + (uint)L.pathlink_s.disconnectCount) != 0;
                Vector3 targetCenter = BotNodePosition(PathNodeAt(PathNodes, targetIndex)) + DebugNavNodeZOffset;
                nav.DrawDebugLine(
                    nodeCenter,
                    targetCenter,
                    disconnected ? DebugNavDisconnectedLinkColor : DebugNavConnectedLinkColor);
                ++drawnEdges;
            }
        }
    }

    void DrawDebugActivePaths(IT6EngineNavigation nav)
    {
        int drawnSegments = 0;

        uint bots = LevelU32(GL.level_locals_t.bots);
        if (bots != 0)
        {
            int maxClients = Math.Min(level_maxclients, T6GameMemory.MAX_CLIENTS);
            for (int i = 0; i < maxClients && drawnSegments < MaxDebugNavPathSegmentsPerFrame; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) == 0 || !SV_IsBot(i))
                    continue;

                uint record = bots + (uint)i * BotRecordSize;
                DrawDebugPathSegments(nav, record + 0xb8u, DebugNavBotPathColor, ref drawnSegments);
            }
        }

        uint aiPool = LevelU32(GL.level_locals_t.actors);
        if (aiPool != 0)
        {
            for (uint i = 0; i < GameObjectCount && drawnSegments < MaxDebugNavPathSegmentsPerFrame; ++i)
            {
                uint aiRecord = aiPool + i * ActorSize;
                if ((mem.U8(aiRecord) & 1) == 0)
                    continue;

                DrawDebugPathSegments(nav, aiRecord + 0x540u, DebugNavAiPathColor, ref drawnSegments);
            }
        }
    }

    void DrawDebugPathSegments(IT6EngineNavigation nav, uint pathAddr, Color color, ref int drawnSegments)
    {
        int length = Math.Min((int)mem.I16(pathAddr + (uint)T6BotPath.Length), MaxRetailPathPoints);
        if (length < 2)
            return;

        for (int p = 0; p < length - 1 && drawnSegments < MaxDebugNavPathSegmentsPerFrame; ++p)
        {
            uint aAddr = pathAddr + (uint)(p * 28);
            uint bAddr = pathAddr + (uint)((p + 1) * 28);
            Vector3 a = new Vector3(mem.F32(aAddr), mem.F32(aAddr + 4), mem.F32(aAddr + 8)) + DebugNavPathZOffset;
            Vector3 b = new Vector3(mem.F32(bAddr), mem.F32(bAddr + 4), mem.F32(bAddr + 8)) + DebugNavPathZOffset;
            nav.DrawDebugLine(a, b, color);
            ++drawnSegments;
        }
    }
}
