using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// Availability-gated local avoidance crowd facade for server bots and AI entities.
/// Implementations wrap Ferrite's <see cref="NavigationCrowd"/> in <see cref="NavCrowdAgentMode.GameMoves"/>
/// mode and return <see cref="IsAvailable"/> == false whenever no polygon navigation crowd is active.
/// </summary>
internal interface IT6EngineNavCrowd : IDisposable
{
    bool IsAvailable { get; }
    void SyncAgent(int entityNum, Vector3 position, Vector3 goal, float radius, float maxSpeed, bool shareRoute);
    void RemoveAgent(int entityNum);
    void StepRead();
    bool TryGetGuidance(int entityNum, out Vector2 desiredVelocity2D, out bool goalUnreachable);
    void Clear();
}

/// <summary>
/// Thin internal seam over <see cref="NavigationCrowd"/> so <see cref="T6EngineNavCrowd"/> can be
/// unit-tested deterministically without a live native world.
/// </summary>
internal interface IT6NavCrowdBackend
{
    bool IsAvailable { get; }
    NavCrowdAgentHandle AddAgent(Vector3 position, in NavCrowdAgentParams agentParams);
    bool RemoveAgent(NavCrowdAgentHandle handle);
    bool RemoveAgents(ReadOnlySpan<NavCrowdAgentHandle> handles);
    bool SetPositions(ReadOnlySpan<NavCrowdAgentHandle> handles, ReadOnlySpan<Vector3> positions);
    bool RequestMoveTargets(ReadOnlySpan<NavCrowdAgentHandle> handles, ReadOnlySpan<Vector3> targets, Span<bool> accepted);
    bool ReadAgents(ReadOnlySpan<NavCrowdAgentHandle> handles, Span<NavCrowdAgentSnapshot> snapshots);
    bool TryGetAgent(NavCrowdAgentHandle handle, out NavCrowdAgentSnapshot snapshot);
}

internal sealed class FerriteNavCrowdBackend : IT6NavCrowdBackend
{
    readonly PolygonNavigation polyNav;
    readonly uint profileId;
    NavigationCrowd? crowd;

    internal FerriteNavCrowdBackend(PolygonNavigation polyNav, uint profileId = 0)
    {
        ArgumentNullException.ThrowIfNull(polyNav);
        this.polyNav = polyNav;
        this.profileId = profileId;
    }

    NavigationCrowd? Resolve()
    {
        if (!polyNav.SupportsCrowd) return null;
        crowd ??= polyNav.Crowd(profileId);
        return crowd.IsAvailable ? crowd : null;
    }

    public bool IsAvailable => Resolve() != null;

    public NavCrowdAgentHandle AddAgent(Vector3 position, in NavCrowdAgentParams agentParams)
    {
        NavigationCrowd? active = Resolve();
        return active == null ? default : active.AddAgent(position, agentParams);
    }

    public bool RemoveAgent(NavCrowdAgentHandle handle) => Resolve()?.RemoveAgent(handle) ?? false;

    public bool RemoveAgents(ReadOnlySpan<NavCrowdAgentHandle> handles) => Resolve()?.RemoveAgents(handles) ?? false;

    public bool SetPositions(ReadOnlySpan<NavCrowdAgentHandle> handles, ReadOnlySpan<Vector3> positions) =>
        Resolve()?.SetPositions(handles, positions) ?? false;

    public bool RequestMoveTargets(ReadOnlySpan<NavCrowdAgentHandle> handles, ReadOnlySpan<Vector3> targets, Span<bool> accepted) =>
        Resolve()?.RequestMoveTargets(handles, targets, accepted) ?? false;

    public bool ReadAgents(ReadOnlySpan<NavCrowdAgentHandle> handles, Span<NavCrowdAgentSnapshot> snapshots) =>
        Resolve()?.ReadAgents(handles, snapshots) ?? false;

    public bool TryGetAgent(NavCrowdAgentHandle handle, out NavCrowdAgentSnapshot snapshot)
    {
        NavigationCrowd? active = Resolve();
        if (active == null) { snapshot = default; return false; }
        return active.TryGetAgent(handle, out snapshot);
    }
}

/// <summary>
/// Wraps Ferrite's <see cref="NavigationCrowd"/> in <see cref="NavCrowdAgentMode.GameMoves"/> mode with
/// batched zero-allocation per-tick sync/read and automatic stale-agent retirement.
/// </summary>
internal sealed class T6EngineNavCrowd : IT6EngineNavCrowd
{
    const int InitialCapacity = 64;
    const float GoalDirtyEpsilonSq = 1f;
    static readonly float DefaultMaxAcceleration = new NavCrowdAgentParams().MaxAcceleration;

    struct AgentSlot
    {
        public int EntityNum;
        public NavCrowdAgentHandle Handle;
        public Vector3 Position;
        public Vector3 Goal;
        public Vector3 LastSentGoal;
        public Vector2 DesiredVelocity2D;
        public ulong LastSyncEpoch;
        public bool PositionDirty;
        public bool GoalDirty;
        public bool HasSentGoal;
        public bool HasSnapshot;
        public bool GoalUnreachable;
    }

    readonly IT6NavCrowdBackend backend;
    readonly Dictionary<int, int> entityToSlot = new(InitialCapacity);
    AgentSlot[] slots = new AgentSlot[InitialCapacity];
    int activeCount;
    ulong syncEpoch = 1;
    bool routeSharingSupported = true;
    bool disposed;

    // Reusable batch buffers (zero per-tick allocations in steady state).
    readonly NavCrowdAgentHandle[] batchHandles = new NavCrowdAgentHandle[NavigationCrowd.MaxBatch];
    readonly Vector3[] batchVectors = new Vector3[NavigationCrowd.MaxBatch];
    readonly bool[] batchAccepted = new bool[NavigationCrowd.MaxBatch];
    readonly NavCrowdAgentSnapshot[] batchSnapshots = new NavCrowdAgentSnapshot[NavigationCrowd.MaxBatch];
    readonly NavCrowdAgentHandle[] removeBuffer = new NavCrowdAgentHandle[NavigationCrowd.MaxBatch];
    readonly int[] readSlotIndices = new int[NavigationCrowd.MaxBatch];

    internal T6EngineNavCrowd(World world, uint profileId = 0)
    {
        ArgumentNullException.ThrowIfNull(world);
        backend = new FerriteNavCrowdBackend(world.PolygonNavigation, profileId);
    }

    internal T6EngineNavCrowd(IT6NavCrowdBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        this.backend = backend;
    }

    public bool IsAvailable => !disposed && backend.IsAvailable;

    internal int ActiveAgentCount => activeCount;

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    static float SanitizeNonNegative(float value) => float.IsFinite(value) && value > 0f ? value : 0f;

    public void SyncAgent(int entityNum, Vector3 position, Vector3 goal, float radius, float maxSpeed, bool shareRoute)
    {
        if (disposed || !backend.IsAvailable) return;
        if (!IsFinite(position) || !IsFinite(goal)) return;

        if (entityToSlot.TryGetValue(entityNum, out int slotIndex))
        {
            ref AgentSlot slot = ref slots[slotIndex];
            slot.Position = position;
            slot.PositionDirty = true;
            if (!slot.HasSentGoal || Vector3.DistanceSquared(slot.LastSentGoal, goal) > GoalDirtyEpsilonSq)
            {
                slot.Goal = goal;
                slot.GoalDirty = true;
            }
            slot.LastSyncEpoch = syncEpoch;
            return;
        }

        float safeRadius = SanitizeNonNegative(radius);
        float safeMaxSpeed = SanitizeNonNegative(maxSpeed);
        NavCrowdAgentParams agentParams = new()
        {
            Radius = safeRadius,
            MaxSpeed = safeMaxSpeed,
            MaxAcceleration = MathF.Max(DefaultMaxAcceleration, safeMaxSpeed * 4f),
            Mode = NavCrowdAgentMode.GameMoves,
            LinkMode = NavCrowdLinkMode.GameControlled,
            RouteSharing = routeSharingSupported
                ? (shareRoute ? NavRouteSharing.Shared : NavRouteSharing.Individual)
                : NavRouteSharing.Automatic,
            UserData = unchecked((ulong)entityNum),
        };

        NavCrowdAgentHandle handle = TryAddAgent(position, agentParams);
        if (!handle.IsValid) return;

        if (activeCount == slots.Length)
            Array.Resize(ref slots, slots.Length * 2);

        int newIndex = activeCount++;
        slots[newIndex] = new AgentSlot
        {
            EntityNum = entityNum,
            Handle = handle,
            Position = position,
            Goal = goal,
            LastSyncEpoch = syncEpoch,
            PositionDirty = false,
            GoalDirty = true,
            HasSentGoal = false,
            HasSnapshot = false,
            GoalUnreachable = false,
        };
        entityToSlot[entityNum] = newIndex;
    }

    NavCrowdAgentHandle TryAddAgent(Vector3 position, NavCrowdAgentParams agentParams)
    {
        try
        {
            return backend.AddAgent(position, agentParams);
        }
        catch (NotSupportedException) when (agentParams.RouteSharing != NavRouteSharing.Automatic)
        {
            routeSharingSupported = false;
            try { return backend.AddAgent(position, agentParams with { RouteSharing = NavRouteSharing.Automatic }); }
            catch (InvalidOperationException) { return default; }
        }
        catch (InvalidOperationException)
        {
            return default;
        }
    }

    public void RemoveAgent(int entityNum)
    {
        if (disposed || !entityToSlot.TryGetValue(entityNum, out int slotIndex)) return;
        NavCrowdAgentHandle handle = slots[slotIndex].Handle;
        SwapRemoveSlot(slotIndex);
        if (handle.IsValid && backend.IsAvailable)
            backend.RemoveAgent(handle);
    }

    public void StepRead()
    {
        if (disposed || !backend.IsAvailable) return;

        // 1. Retire stale agents not synced in the current epoch.
        int removeCount = 0;
        for (int i = activeCount - 1; i >= 0; --i)
        {
            if (slots[i].LastSyncEpoch == syncEpoch) continue;
            NavCrowdAgentHandle handle = slots[i].Handle;
            SwapRemoveSlot(i);
            if (!handle.IsValid) continue;
            removeBuffer[removeCount++] = handle;
            if (removeCount == removeBuffer.Length)
            {
                FlushRemovals(removeCount);
                removeCount = 0;
            }
        }
        if (removeCount > 0)
            FlushRemovals(removeCount);

        // Advance epoch for the next tick's SyncAgent calls.
        ++syncEpoch;
        if (syncEpoch == 0) syncEpoch = 1;

        if (activeCount == 0) return;

        // 2. Batch SetPositions for dirty agents.
        int posCount = 0;
        for (int i = 0; i < activeCount; ++i)
        {
            if (!slots[i].PositionDirty) continue;
            batchHandles[posCount] = slots[i].Handle;
            batchVectors[posCount] = slots[i].Position;
            slots[i].PositionDirty = false;
            ++posCount;
            if (posCount == NavigationCrowd.MaxBatch)
            {
                backend.SetPositions(batchHandles.AsSpan(0, posCount), batchVectors.AsSpan(0, posCount));
                posCount = 0;
            }
        }
        if (posCount > 0)
            backend.SetPositions(batchHandles.AsSpan(0, posCount), batchVectors.AsSpan(0, posCount));

        // 3. Batch RequestMoveTargets for dirty goals.
        int goalCount = 0;
        for (int i = 0; i < activeCount; ++i)
        {
            if (!slots[i].GoalDirty) continue;
            batchHandles[goalCount] = slots[i].Handle;
            batchVectors[goalCount] = slots[i].Goal;
            slots[i].GoalDirty = false;
            slots[i].LastSentGoal = slots[i].Goal;
            slots[i].HasSentGoal = true;
            ++goalCount;
            if (goalCount == NavigationCrowd.MaxBatch)
            {
                backend.RequestMoveTargets(batchHandles.AsSpan(0, goalCount), batchVectors.AsSpan(0, goalCount), batchAccepted.AsSpan(0, goalCount));
                goalCount = 0;
            }
        }
        if (goalCount > 0)
            backend.RequestMoveTargets(batchHandles.AsSpan(0, goalCount), batchVectors.AsSpan(0, goalCount), batchAccepted.AsSpan(0, goalCount));

        // 4. Batch ReadAgents for all active agents.
        int offset = 0;
        while (offset < activeCount)
        {
            int count = Math.Min(NavigationCrowd.MaxBatch, activeCount - offset);
            for (int k = 0; k < count; ++k)
            {
                int slotIndex = offset + k;
                batchHandles[k] = slots[slotIndex].Handle;
                readSlotIndices[k] = slotIndex;
            }

            if (backend.ReadAgents(batchHandles.AsSpan(0, count), batchSnapshots.AsSpan(0, count)))
            {
                for (int k = 0; k < count; ++k)
                    ApplySnapshot(readSlotIndices[k], batchSnapshots[k]);
                offset += count;
            }
            else
            {
                // A handle in this chunk became stale (e.g. world reload); recover per agent.
                for (int k = count - 1; k >= 0; --k)
                {
                    int slotIndex = readSlotIndices[k];
                    if (backend.TryGetAgent(slots[slotIndex].Handle, out NavCrowdAgentSnapshot snapshot))
                        ApplySnapshot(slotIndex, snapshot);
                    else
                        SwapRemoveSlot(slotIndex);
                }
                break;
            }
        }
    }

    void ApplySnapshot(int slotIndex, in NavCrowdAgentSnapshot snapshot)
    {
        ref AgentSlot slot = ref slots[slotIndex];
        slot.HasSnapshot = true;
        slot.GoalUnreachable = snapshot.GoalUnreachable;
        if (snapshot.State == NavCrowdAgentState.Walking && IsFinite(snapshot.DesiredVelocity))
            slot.DesiredVelocity2D = new Vector2(snapshot.DesiredVelocity.X, snapshot.DesiredVelocity.Y);
        else
            slot.DesiredVelocity2D = Vector2.Zero;
    }

    public bool TryGetGuidance(int entityNum, out Vector2 desiredVelocity2D, out bool goalUnreachable)
    {
        if (!disposed && entityToSlot.TryGetValue(entityNum, out int slotIndex))
        {
            ref readonly AgentSlot slot = ref slots[slotIndex];
            if (slot.HasSnapshot)
            {
                desiredVelocity2D = slot.DesiredVelocity2D;
                goalUnreachable = slot.GoalUnreachable;
                return true;
            }
        }
        desiredVelocity2D = Vector2.Zero;
        goalUnreachable = false;
        return false;
    }

    public void Clear()
    {
        if (activeCount > 0 && !disposed && backend.IsAvailable)
        {
            int removeCount = 0;
            for (int i = 0; i < activeCount; ++i)
            {
                if (!slots[i].Handle.IsValid) continue;
                removeBuffer[removeCount++] = slots[i].Handle;
                if (removeCount == removeBuffer.Length)
                {
                    FlushRemovals(removeCount);
                    removeCount = 0;
                }
            }
            if (removeCount > 0)
                FlushRemovals(removeCount);
        }

        if (activeCount > 0)
            Array.Clear(slots, 0, activeCount);
        activeCount = 0;
        entityToSlot.Clear();
    }

    public void Dispose()
    {
        if (disposed) return;
        Clear();
        disposed = true;
    }

    void FlushRemovals(int count)
    {
        ReadOnlySpan<NavCrowdAgentHandle> span = removeBuffer.AsSpan(0, count);
        if (backend.RemoveAgents(span)) return;
        for (int i = 0; i < count; ++i)
            backend.RemoveAgent(removeBuffer[i]);
    }

    void SwapRemoveSlot(int slotIndex)
    {
        int last = activeCount - 1;
        entityToSlot.Remove(slots[slotIndex].EntityNum);
        if (slotIndex != last)
        {
            slots[slotIndex] = slots[last];
            entityToSlot[slots[slotIndex].EntityNum] = slotIndex;
        }
        slots[last] = default;
        activeCount = last;
    }
}

internal sealed partial class T6ServerGame
{
    internal IT6EngineNavCrowd? EngineNavCrowd { get; set; }
}
