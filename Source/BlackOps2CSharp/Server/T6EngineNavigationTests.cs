using System.Numerics;
using Ferrite.Managed;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed class FakeNavCrowdBackend : IT6NavCrowdBackend
    {
        ulong nextHandle = 1;
        public bool IsAvailable { get; set; } = true;
        public bool RejectNonAutomaticRouteSharing { get; set; }
        public readonly Dictionary<ulong, NavCrowdAgentParams> AddedParams = [];
        public readonly Dictionary<ulong, Vector3> Positions = [];
        public readonly Dictionary<ulong, Vector3> Targets = [];
        public readonly Dictionary<ulong, NavCrowdAgentSnapshot> Snapshots = [];
        public readonly List<ulong> RemovedHandles = [];
        public int SetPositionsCalls;
        public int RequestMoveTargetsCalls;
        public int ReadAgentsCalls;

        public NavCrowdAgentHandle AddAgent(Vector3 position, in NavCrowdAgentParams agentParams)
        {
            if (RejectNonAutomaticRouteSharing && agentParams.RouteSharing != NavRouteSharing.Automatic)
                throw new NotSupportedException("route sharing requires owner ABI v181");
            ulong id = nextHandle++;
            AddedParams[id] = agentParams;
            Positions[id] = position;
            Snapshots[id] = new NavCrowdAgentSnapshot(
                new NavCrowdAgentHandle(id), NavCrowdAgentState.Walking, NavCrowdTargetState.Valid,
                false, position, Vector3.Zero, Vector3.Zero, 0f, Vector3.Zero, 0, 0, 0, 0,
                Vector3.Zero, Vector3.Zero, 0f, agentParams.UserData);
            return new NavCrowdAgentHandle(id);
        }

        public bool RemoveAgent(NavCrowdAgentHandle handle)
        {
            if (!AddedParams.Remove(handle.Value)) return false;
            Positions.Remove(handle.Value);
            Targets.Remove(handle.Value);
            Snapshots.Remove(handle.Value);
            RemovedHandles.Add(handle.Value);
            return true;
        }

        public bool RemoveAgents(ReadOnlySpan<NavCrowdAgentHandle> handles)
        {
            foreach (var h in handles)
                if (!AddedParams.ContainsKey(h.Value)) return false;
            foreach (var h in handles) RemoveAgent(h);
            return true;
        }

        public bool SetPositions(ReadOnlySpan<NavCrowdAgentHandle> handles, ReadOnlySpan<Vector3> positions)
        {
            ++SetPositionsCalls;
            for (int i = 0; i < handles.Length; ++i)
            {
                if (!AddedParams.ContainsKey(handles[i].Value)) return false;
                Positions[handles[i].Value] = positions[i];
            }
            return true;
        }

        public bool RequestMoveTargets(ReadOnlySpan<NavCrowdAgentHandle> handles, ReadOnlySpan<Vector3> targets, Span<bool> accepted)
        {
            ++RequestMoveTargetsCalls;
            for (int i = 0; i < handles.Length; ++i)
            {
                if (!AddedParams.ContainsKey(handles[i].Value)) return false;
                Targets[handles[i].Value] = targets[i];
                accepted[i] = true;
            }
            return true;
        }

        public bool ReadAgents(ReadOnlySpan<NavCrowdAgentHandle> handles, Span<NavCrowdAgentSnapshot> snapshots)
        {
            ++ReadAgentsCalls;
            for (int i = 0; i < handles.Length; ++i)
            {
                if (!Snapshots.TryGetValue(handles[i].Value, out var snap)) return false;
                snapshots[i] = snap;
            }
            return true;
        }

        public bool TryGetAgent(NavCrowdAgentHandle handle, out NavCrowdAgentSnapshot snapshot) =>
            Snapshots.TryGetValue(handle.Value, out snapshot);

        public void SetGuidance(ulong handle, Vector3 desiredVelocity, bool goalUnreachable = false,
            NavCrowdAgentState state = NavCrowdAgentState.Walking)
        {
            var prev = Snapshots[handle];
            Snapshots[handle] = prev with
            {
                State = state,
                DesiredVelocity = desiredVelocity,
                GoalUnreachable = goalUnreachable,
            };
        }
    }

    sealed class FakeEngineNavCrowd : IT6EngineNavCrowd
    {
        public bool IsAvailable { get; set; } = true;
        public int SyncCalls;
        public int StepReadCalls;
        public int ClearCalls;
        public readonly List<int> RemovedEntities = [];
        public readonly Dictionary<int, (Vector2 Vel, bool Unreachable)> Guidance = [];

        public void SyncAgent(int entityNum, Vector3 position, Vector3 goal, float radius, float maxSpeed, bool shareRoute) =>
            ++SyncCalls;

        public void RemoveAgent(int entityNum) => RemovedEntities.Add(entityNum);

        public void StepRead() => ++StepReadCalls;

        public bool TryGetGuidance(int entityNum, out Vector2 desiredVelocity2D, out bool goalUnreachable)
        {
            if (Guidance.TryGetValue(entityNum, out var g))
            {
                desiredVelocity2D = g.Vel;
                goalUnreachable = g.Unreachable;
                return true;
            }
            desiredVelocity2D = Vector2.Zero;
            goalUnreachable = false;
            return false;
        }

        public void Clear() => ++ClearCalls;
        public void Dispose() => Clear();
    }

    sealed class FakeEngineNavigation : IT6EngineNavigation
    {
        public bool IsAvailable { get; set; } = true;
        public bool SupportsCrowd { get; set; } = true;
        public bool SupportsCarving { get; set; }
        public bool IsRuntimeBakeInProgress { get; set; }
        public bool IsDebugDrawEnabled { get; set; } = true;
        public int TickCalls;
        public int ProjectCalls;
        public Func<Vector3, (bool Ok, Vector3 Projected)>? ProjectHandler;
        public readonly List<(int EntityNum, Vector3 Center, Vector3 HalfExtents, float YawRadians, bool Block)> ObstacleSyncs = [];
        public readonly List<(Vector3 Start, Vector3 End, Color Color)> DebugLines = [];
        public readonly List<(Vector3 Center, Vector3 HalfExtents, Color Color)> DebugBoxes = [];
        public readonly List<(Vector3 Location, string Text, Color Color)> DebugTexts = [];
        public int ClearObstaclesCalls;

        public void Tick() => ++TickCalls;

        public bool TryProjectToSurface(Vector3 point, out Vector3 projected)
        {
            ++ProjectCalls;
            if (ProjectHandler != null)
            {
                var (ok, p) = ProjectHandler(point);
                projected = p;
                return ok;
            }
            projected = point;
            return false;
        }

        public bool TryFindPath(Vector3 start, Vector3 goal, Span<Vector3> outPoints, out int pointCount)
        {
            pointCount = 0;
            return false;
        }

        public void SyncEntityObstacle(int entityNum, Vector3 center, Vector3 halfExtents, float yawRadians, bool block) =>
            ObstacleSyncs.Add((entityNum, center, halfExtents, yawRadians, block));

        public bool TrySampleGoalDistances(ReadOnlySpan<Vector3> goals, ReadOnlySpan<Vector3> queryPoints, Span<float> outDistances) =>
            false;

        public void ClearObstacles() => ++ClearObstaclesCalls;

        public void DrawDebugLine(Vector3 start, Vector3 end, Color color, float duration = 0f, bool throughWalls = false) =>
            DebugLines.Add((start, end, color));

        public void DrawDebugBox(Vector3 center, Vector3 halfExtents, Color color, float duration = 0f, bool throughWalls = false) =>
            DebugBoxes.Add((center, halfExtents, color));

        public void DrawDebugText(Vector3 location, string text, Color color, float duration = 0f, bool throughWalls = false) =>
            DebugTexts.Add((location, text, color));

        public void Dispose() => ClearObstacles();
    }

    [HudSuite("engine-navigation")]
    static void CheckEngineNavigation(T6HudRig rig)
    {
        CheckNavCrowdWrapper(rig);
        CheckBotAvoidanceEngineCrowdIntegration(rig);
        CheckPathDisconnectEngineObstacles(rig);
        CheckNearestNodeAndPathEndpointFallback(rig);
        CheckRuntimeBakeAndPathDebugDraw(rig);
    }

    static void CheckNavCrowdWrapper(T6HudRig rig)
    {
        var backend = new FakeNavCrowdBackend();
        using var crowd = new T6EngineNavCrowd(backend);
        rig.Check(crowd.IsAvailable, "crowd wrapper reports available when backend is available");

        // Tick 1: register two agents (one shared route, one individual route) in GameMoves mode.
        crowd.SyncAgent(10, new Vector3(0, 0, 0), new Vector3(100, 0, 0), 15f, 190f, shareRoute: true);
        crowd.SyncAgent(11, new Vector3(50, 0, 0), new Vector3(150, 0, 0), 15f, 190f, shareRoute: false);
        rig.CheckEqual(crowd.ActiveAgentCount, 2, "two agents lazily registered");
        rig.CheckEqual(backend.AddedParams[1].Mode, NavCrowdAgentMode.GameMoves, "agent 1 uses GameMoves mode");
        rig.CheckEqual(backend.AddedParams[1].RouteSharing, NavRouteSharing.Shared, "shareRoute=true selects Shared");
        rig.CheckEqual(backend.AddedParams[2].RouteSharing, NavRouteSharing.Individual, "shareRoute=false selects Individual");

        backend.SetGuidance(1, new Vector3(0f, 120f, 0f), goalUnreachable: false);
        backend.SetGuidance(2, new Vector3(80f, 0f, 0f), goalUnreachable: true);
        crowd.StepRead();
        rig.CheckEqual(backend.RequestMoveTargetsCalls, 1, "initial goals batched into one RequestMoveTargets call");
        rig.CheckEqual(backend.ReadAgentsCalls, 1, "active agents read in one batched ReadAgents call");

        rig.Check(crowd.TryGetGuidance(10, out Vector2 vel10, out bool unreach10)
            && vel10 == new Vector2(0f, 120f) && !unreach10, "agent 10 reads desired 2D velocity and reachable state");
        rig.Check(crowd.TryGetGuidance(11, out Vector2 vel11, out bool unreach11)
            && vel11 == new Vector2(80f, 0f) && unreach11, "agent 11 propagates GoalUnreachable flag");

        // Tick 2: only sync agent 10 -> agent 11 must be pruned as stale on StepRead.
        crowd.SyncAgent(10, new Vector3(5, 0, 0), new Vector3(100, 0, 0), 15f, 190f, shareRoute: true);
        backend.SetGuidance(1, new Vector3(10f, 20f, 0f), state: NavCrowdAgentState.OffMesh);
        crowd.StepRead();
        rig.CheckEqual(crowd.ActiveAgentCount, 1, "stale agent 11 pruned after missed tick");
        rig.Check(backend.RemovedHandles.Contains(2UL), "pruned agent handle removed from backend");
        rig.Check(!crowd.TryGetGuidance(11, out _, out _), "pruned agent returns no guidance");
        rig.Check(crowd.TryGetGuidance(10, out Vector2 offMeshVel, out _) && offMeshVel == Vector2.Zero,
            "OffMesh snapshot zeroes desired velocity");
        rig.CheckEqual(backend.SetPositionsCalls, 1, "updated position flushed in batched SetPositions");
        rig.CheckEqual(backend.RequestMoveTargetsCalls, 1, "unchanged goal does not spam RequestMoveTargets");

        // Explicit RemoveAgent & Clear.
        crowd.RemoveAgent(10);
        rig.CheckEqual(crowd.ActiveAgentCount, 0, "RemoveAgent removes tracked entity");
        rig.Check(backend.RemovedHandles.Contains(1UL), "RemoveAgent removes backend handle");

        // Fallback when owner ABI < v181 rejects non-Automatic RouteSharing.
        var legacyBackend = new FakeNavCrowdBackend { RejectNonAutomaticRouteSharing = true };
        using var legacyCrowd = new T6EngineNavCrowd(legacyBackend);
        legacyCrowd.SyncAgent(20, Vector3.Zero, new Vector3(50, 0, 0), 15f, 190f, shareRoute: true);
        rig.CheckEqual(legacyCrowd.ActiveAgentCount, 1, "route sharing fallback registers agent with Automatic");
        rig.CheckEqual(legacyBackend.AddedParams[1].RouteSharing, NavRouteSharing.Automatic,
            "fallback uses NavRouteSharing.Automatic");
        legacyCrowd.Clear();
        rig.CheckEqual(legacyCrowd.ActiveAgentCount, 0, "Clear removes all agents");
        rig.Check(legacyBackend.RemovedHandles.Contains(1UL), "Clear removes handles from backend");
    }

    static void CheckBotAvoidanceEngineCrowdIntegration(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        T6ServerGame game = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint client = T6GameMemory.Client(0), entity = T6GameMemory.Ent(0);
        int entNum = game.mem.I32(entity + GE.s_number);
        const uint record = 0x7ff81000;
        game.mem.MapGlobal(record, 0x510, "engine-navigation bot avoidance fixture");

        IT6EngineNavCrowd? savedCrowd = game.EngineNavCrowd;
        try
        {
            game.mem.U8(entity + GL.gentity_t.avoidHandle) = game.AvoidAllocate(entNum, Vector3.Zero, 30f, 190f, false);
            game.mem.U32(record) = entity;
            game.mem.I16(record + 0x438) = 0;
            game.mem.I16(record + 0x43e) = 0;
            game.mem.U32(client + GL.playerState_s.pm_flags) = 0;
            game.mem.I32(client + GC.sess_cs + GL.clientState_s.team) = 1;
            game.WriteVec(client + GL.playerState_s.origin, [0f, 0f, 0f]);
            game.WriteVec(entity + GE.r_currentOrigin, [0f, 0f, 0f]);
            game.WriteVec(client + GL.playerState_s.velocity, [100f, 0f, 0f]);
            // Original lookahead along +X with length 10 (keeps trace admission within 225 sq threshold).
            game.WriteVec(record + 0x460, [1f, 0f, 0f]);
            game.mem.F32(record + 0x478) = 10f;

            // Baseline with EngineNavCrowd == null.
            game.EngineNavCrowd = null;
            bool baselineOk = game.BotUpdateAvoidance(record, out Vector3 baselineDir);
            rig.Check(baselineOk && MathF.Abs(baselineDir.X - 1f) < 1e-4f && MathF.Abs(baselineDir.Y) < 1e-4f,
                "baseline retail avoidance preserves +X lookahead");

            // Unavailable crowd must not be queried and must match retail baseline identically.
            var fakeCrowd = new FakeEngineNavCrowd { IsAvailable = false };
            fakeCrowd.Guidance[entNum] = (new Vector2(0f, 100f), false);
            game.EngineNavCrowd = fakeCrowd;
            bool unavailOk = game.BotUpdateAvoidance(record, out Vector3 unavailDir);
            rig.Check(unavailOk == baselineOk && unavailDir == baselineDir
                && fakeCrowd.SyncCalls == 0 && fakeCrowd.StepReadCalls == 0,
                "unavailable EngineNavCrowd falls back identically to retail T6Avoidance");

            // Available crowd with finite non-zero velocity steers bot along +Y.
            fakeCrowd.IsAvailable = true;
            game.LevelI32(GL.level_locals_t.time) = 100;
            bool crowdOk = game.BotUpdateAvoidance(record, out Vector3 crowdDir);
            rig.Check(crowdOk && fakeCrowd.StepReadCalls == 1 && fakeCrowd.SyncCalls == 1,
                "available EngineNavCrowd runs StepRead and SyncAgent");
            rig.Check(MathF.Abs(crowdDir.X) < 1e-4f && MathF.Abs(crowdDir.Y - 1f) < 1e-4f,
                "available EngineNavCrowd applies wall-aware desired velocity direction");

            // GoalUnreachable == true falls back to retail T6Avoidance (+X).
            fakeCrowd.Guidance[entNum] = (new Vector2(0f, 100f), true);
            game.LevelI32(GL.level_locals_t.time) = 150;
            bool unreachOk = game.BotUpdateAvoidance(record, out Vector3 unreachDir);
            rig.Check(unreachOk && MathF.Abs(unreachDir.X - 1f) < 1e-4f && MathF.Abs(unreachDir.Y) < 1e-4f,
                "GoalUnreachable falls back cleanly to retail T6Avoidance");

            // AvoidFreeEntity and AvoidReset propagate to EngineNavCrowd.
            game.AvoidFreeEntity(entity);
            rig.Check(fakeCrowd.RemovedEntities.Contains(entNum), "AvoidFreeEntity removes agent from EngineNavCrowd");
            game.AvoidReset();
            rig.CheckEqual(fakeCrowd.ClearCalls, 1, "AvoidReset clears EngineNavCrowd");
        }
        finally
        {
            game.EngineNavCrowd = savedCrowd;
        }
    }

    static void CheckPathDisconnectEngineObstacles(T6HudRig rig)
    {
        var game = rig.Game;
        game.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        game.CM_ClearWorldSectors([-65536, -65536, -65536], [65536, 65536, 65536]);

        IT6EngineNavigation? savedNav = game.EngineNavigation;
        int savedInUse = game.PathNodesInUse;
        try
        {
            // Keep retail link loop fast while exercising the full Path_DisconnectPathsForEntity / Connect path.
            game.PathNodesInUse = 0;
            game.Path_InitPaths();

            var fakeNav = new FakeEngineNavigation { IsAvailable = true };
            game.EngineNavigation = fakeNav;

            uint ent = game.G_Spawn();
            int entNum = game.mem.I32(ent + GE.s_number);
            game.WriteVec(ent + GE.r_currentOrigin, [100f, 200f, 30f]);
            game.WriteVec(ent + GE.r_mins, [-24f, -24f, -32f]);
            game.WriteVec(ent + GE.r_maxs, [24f, 24f, 32f]);
            game.mem.I32(ent + GE.r_contents) = 1;
            game.mem.I32(ent + GE.flags) |= 0x800;
            game.TestLinkEntity(ent);

            game.Path_DisconnectPathsForEntity(ent);
            rig.Check(fakeNav.ObstacleSyncs.Any(s => s.EntityNum == entNum && s.Block),
                "Path_DisconnectPathsForEntity syncs blocking engine obstacle");

            int countBeforeConnect = fakeNav.ObstacleSyncs.Count;
            game.Path_ConnectPathsForEntity(ent);
            rig.Check(fakeNav.ObstacleSyncs.Skip(countBeforeConnect).Any(s => s.EntityNum == entNum && !s.Block),
                "Path_ConnectPathsForEntity syncs unblocking engine obstacle");
        }
        finally
        {
            game.PathNodesInUse = savedInUse;
            game.EngineNavigation = savedNav;
        }
    }

    static void CheckNearestNodeAndPathEndpointFallback(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();

        XMemory zone = game.Database.Memory;
        int authoredCount = zone.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount);
        rig.Check(authoredCount > 0, "map has authored path nodes for fallback test");
        if (authoredCount <= 0) return;

        IT6EngineNavigation? savedNav = game.EngineNavigation;
        int savedInUse = game.PathNodesInUse;
        try
        {
            game.PathNodesInUse = authoredCount;
            uint realNode = PathNodeAt(game.PathNodes, 0);
            Vector3 realPos = game.BotNodePosition(realNode);

            // 1. Sentient_NearestNode: retail succeeds -> TryProjectToSurface must NOT be called.
            var fakeNav = new FakeEngineNavigation
            {
                IsAvailable = true,
                ProjectHandler = _ => (true, realPos),
            };
            game.EngineNavigation = fakeNav;

            uint entity = game.G_Spawn();
            uint sentient = game.Sentient_Alloc(entity);
            game.WriteVec(entity + GE.r_currentOrigin, [realPos.X, realPos.Y, realPos.Z]);
            game.mem.U8(sentient + 0x70) = 0;
            game.mem.U32(sentient + 0x6c) = 0;

            uint hitNode = game.Sentient_NearestNode(sentient,
                (float[] origin, PathSortEntry[] candidates, float radius, out int count, int ignore, float hr, float hh, uint flags) =>
                {
                    count = 0;
                    return realNode;
                });
            rig.CheckEqual(hitNode, realNode, "Sentient_NearestNode returns retail node when found");
            rig.CheckEqual(fakeNav.ProjectCalls, 0,
                "Sentient_NearestNode does NOT call TryProjectToSurface when retail already finds a node");

            // 2. Sentient_NearestNode: retail returns 0 on off-mesh origin -> calls TryProjectToSurface and retries.
            Vector3 offMesh = new(99999f, 99999f, 99999f);
            game.WriteVec(entity + GE.r_currentOrigin, [offMesh.X, offMesh.Y, offMesh.Z]);
            game.mem.U8(sentient + 0x70) = 0;
            game.mem.U32(sentient + 0x6c) = 0;

            uint fallbackNode = game.Sentient_NearestNode(sentient,
                (float[] origin, PathSortEntry[] candidates, float radius, out int count, int ignore, float hr, float hh, uint flags) =>
                {
                    count = 0;
                    Vector3 q = new(origin[0], origin[1], origin[2]);
                    return Vector3.DistanceSquared(q, realPos) < 1f ? realNode : 0u;
                });
            rig.Check(fakeNav.ProjectCalls > 0, "Sentient_NearestNode calls TryProjectToSurface when retail returns 0");
            rig.CheckEqual(fallbackNode, realNode, "Sentient_NearestNode resolves node via projected surface point");

            // 3. Path_CheckFromAndToNodes: retail finds both nodes -> TryProjectToSurface must NOT be called.
            const uint scratchPath = 0x7ff82000;
            const uint scratchStart = scratchPath + 0x420;
            const uint scratchGoal = scratchPath + 0x430;
            game.mem.MapGlobal(scratchPath, 0x440, "engine-navigation path endpoint fixture");
            game.mem.Clear(scratchPath, 0x440);

            fakeNav.ProjectCalls = 0;
            game.WriteVec(scratchStart, [realPos.X, realPos.Y, realPos.Z]);
            game.WriteVec(scratchGoal, [realPos.X, realPos.Y, realPos.Z]);
            var retailInput = new PathFindInput
            {
                Path = scratchPath,
                StartPosition = scratchStart,
                GoalPosition = scratchGoal,
                SearchEntity = 1023,
                Team = 1,
            };
            bool retailEndpointsOk = game.Path_CheckFromAndToNodes(ref retailInput);
            if (retailEndpointsOk)
            {
                rig.CheckEqual(fakeNav.ProjectCalls, 0,
                    "Path_CheckFromAndToNodes does NOT call TryProjectToSurface when retail resolves both endpoints");

                // 4. Path_CheckFromAndToNodes: off-mesh goal -> calls TryProjectToSurface and resolves.
                game.WriteVec(scratchGoal, [offMesh.X, offMesh.Y, offMesh.Z]);
                var fallbackInput = new PathFindInput
                {
                    Path = scratchPath,
                    StartPosition = scratchStart,
                    GoalPosition = scratchGoal,
                    SearchEntity = 1023,
                    Team = 1,
                };
                bool fallbackEndpointsOk = game.Path_CheckFromAndToNodes(ref fallbackInput);
                rig.Check(fakeNav.ProjectCalls > 0,
                    "Path_CheckFromAndToNodes calls TryProjectToSurface when retail returns 0 for an endpoint");
                rig.Check(fallbackEndpointsOk && fallbackInput.NodeTo != 0 && fallbackInput.NodeFrom != 0,
                    "Path_CheckFromAndToNodes resolves endpoints via projected surface point");
            }
        }
        finally
        {
            game.PathNodesInUse = savedInUse;
            game.EngineNavigation = savedNav;
        }
    }

    static void CheckRuntimeBakeAndPathDebugDraw(T6HudRig rig)
    {
        // 1. Bridge runtime-bake Tick() and debug draw calls are safe when the world has no nav build or debug draw host.
        var logs = new List<string>();
        using (var bridge = new T6EngineNavigationBridge(new World(null), logs.Add))
        {
            rig.Check(!bridge.IsAvailable, "unbacked bridge reports IsAvailable == false");
            rig.Check(!bridge.IsRuntimeBakeInProgress, "unbacked bridge has no in-flight bake before Tick");
            rig.Check(!bridge.IsDebugDrawEnabled, "unbacked bridge reports IsDebugDrawEnabled == false");

            bridge.Tick();
            bridge.Tick();
            rig.Check(!bridge.IsRuntimeBakeInProgress, "unbacked bridge does not stay in-progress after Tick");
            rig.CheckEqual(logs.Count, 1, "unbacked bridge logs unavailability once and does not retry every frame");

            bridge.DrawDebugLine(Vector3.Zero, Vector3.UnitX, new Color(0, 255, 0));
            bridge.DrawDebugBox(Vector3.Zero, Vector3.One, new Color(0, 128, 255));
            bridge.DrawDebugText(Vector3.Zero, "node", new Color(255, 255, 255));
        }

        // 2. Path_DrawDebug dvar gating and bounded node/link/path emission.
        using var isolate = rig.Isolate();
        T6ServerGame game = rig.Game;
        XMemory zone = game.Database.Memory;
        int authoredCount = zone.I32(game.GameWorldMpPath() + (uint)L.PathData.nodeCount);
        rig.Check(authoredCount > 0, "map has authored path nodes for Path_DrawDebug test");
        if (authoredCount <= 0)
            return;

        var showNodesDvar = game.Dvar("ai_showNodes") ?? game.Dvars.Dvar_RegisterBool("ai_showNodes"u8, false, 0, "");
        var showPathsDvar = game.Dvar("ai_showPaths") ?? game.Dvars.Dvar_RegisterBool("ai_showPaths"u8, false, 0, "");
        bool savedShowNodes = game.DvarBool("ai_showNodes");
        bool savedShowPaths = game.DvarBool("ai_showPaths");
        IT6EngineNavigation? savedNav = game.EngineNavigation;
        int savedInUse = game.PathNodesInUse;

        try
        {
            game.PathNodesInUse = authoredCount;
            var fakeNav = new FakeEngineNavigation { IsAvailable = true, IsDebugDrawEnabled = true };
            game.EngineNavigation = fakeNav;

            // ai_showNodes == false and ai_showPaths == false -> 0 draw calls.
            game.Dvars.Dvar_SetBoolFromSource(showNodesDvar, false, DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(showPathsDvar, false, DvarSetSource.Internal);
            game.Path_DrawDebug(fakeNav);
            rig.CheckEqual(fakeNav.DebugBoxes.Count, 0, "Path_DrawDebug emits 0 boxes when ai_showNodes is false");
            rig.CheckEqual(fakeNav.DebugLines.Count, 0, "Path_DrawDebug emits 0 lines when ai_showNodes and ai_showPaths are false");

            // ai_showNodes == true with debug draw disabled -> 0 draw calls.
            game.Dvars.Dvar_SetBoolFromSource(showNodesDvar, true, DvarSetSource.Internal);
            fakeNav.IsDebugDrawEnabled = false;
            game.Path_DrawDebug(fakeNav);
            rig.CheckEqual(fakeNav.DebugBoxes.Count, 0, "Path_DrawDebug emits 0 boxes when IsDebugDrawEnabled is false");

            // ai_showNodes == true with debug draw enabled -> bounded node boxes and link lines.
            fakeNav.IsDebugDrawEnabled = true;
            game.Path_DrawDebug(fakeNav);
            rig.Check(fakeNav.DebugBoxes.Count > 0 && fakeNav.DebugBoxes.Count <= 128,
                "Path_DrawDebug emits bounded node boxes (1..128) when ai_showNodes is true");
            rig.Check(fakeNav.DebugLines.Count <= 512,
                "Path_DrawDebug bounds link edge line emissions per frame");

            // ai_showPaths == true with an active AI path -> emits path segment lines.
            fakeNav.DebugBoxes.Clear();
            fakeNav.DebugLines.Clear();
            game.Dvars.Dvar_SetBoolFromSource(showNodesDvar, false, DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(showPathsDvar, true, DvarSetSource.Internal);
            game.G_InitActors();
            uint aiRecord = game.Actor_Alloc();
            if (aiRecord != 0)
            {
                uint aiPath = aiRecord + 0x540u;
                Span<byte> pathBytes = game.mem.Bytes(aiPath, 0x414);
                T6BotPath.V(pathBytes, 0, new Vector3(100f, 0f, 0f));
                T6BotPath.V(pathBytes, 28, new Vector3(50f, 0f, 0f));
                T6BotPath.V(pathBytes, 56, new Vector3(0f, 0f, 0f));
                T6BotPath.S(pathBytes, T6BotPath.Length, 3);

                game.Path_DrawDebug(fakeNav);
                rig.CheckEqual(fakeNav.DebugBoxes.Count, 0, "ai_showPaths alone emits 0 node boxes");
                rig.CheckEqual(fakeNav.DebugLines.Count, 2, "ai_showPaths emits 2 segments for a 3-point active path");
            }
        }
        finally
        {
            game.PathNodesInUse = savedInUse;
            game.EngineNavigation = savedNav;
            game.Dvars.Dvar_SetBoolFromSource(showNodesDvar, savedShowNodes, DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(showPathsDvar, savedShowPaths, DvarSetSource.Internal);
        }
    }
}
