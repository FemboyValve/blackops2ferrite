using System.Numerics;
using System.Buffers.Binary;

namespace T6.Game;

// ============================================================================
// The predicted-movement client: the consumer of the snapshot transport that runs the SAME Pmove as the server
// (T6PmoveDriver over T6PmoveHost) on the commands the player has sent and the server has not yet acknowledged
// (CG_PredictPlayerState_Internal, t6mp 004707xx). It keeps
//   * a usercmd ring (the last 128 commands, numbered: cl.cmds / cmdNumber),
//   * the predicted playerState (T6PlayerState, the managed model Pmove works on),
//   * the server correction: on every snapshot the playerState is taken from the snapshot, the commands the server has
//     already run (serverTime <= ps.commandTime) are dropped, the rest are replayed on it; the difference between the
//     replayed state and what the client had predicted is the prediction error (CG_PredictionOk's input), exposed for the
//     view code to smooth.
// It knows nothing about the transport's implementation: it takes ServerSnapshot images, so the loopback transport and the
// SDK replication / netchan transport of a later phase (G8) feed it identically. The world is the caller's
// (IT6PmoveWorld): the in-game client passes FerritePmoveWorld, a headless client the server's collision.
// ============================================================================

/// <summary>Client entity capsule tracer for Pmove (<see cref="T6ClientScriptWorld.TraceCapsuleEntities"/>).</summary>
internal interface IT6ClientEntityTracer
{
    void TraceCapsuleEntities(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum,
        uint contentMask, ref T6Trace trace);
}

internal sealed class T6PredictionClient : IDisposable
{
    /// <summary>cl.cmds[CMD_BACKUP]: the commands kept for replay.</summary>
    public const int CommandBackup = 128;

    readonly T6PmoveHost host;
    readonly T6UserCmd[] ring = new T6UserCmd[CommandBackup];
    readonly T6Pmove pm = new();
    // The snapshot images are read through the same bridge sections as the server's game memory (one offset table): a
    // private memory with one client slot.
    readonly T6GameMemory scratch = new();
    T6CollisionMap? map;
    readonly Func<byte[]> clipMapBlob;
    readonly IT6PmoveWorld world;
    byte[]? previousImage, nextImage;
    readonly T6PlayerState previousStateScratch = new();
    int previousSnapshotTime, nextSnapshotTime;
    readonly Dictionary<int, byte[]> entityImages = [];
    int clientTime;
    internal int ClientTime => clientTime;
    internal int SnapshotServerTime => nextSnapshotTime;
    internal int DemoType { get; set; }
    internal bool DemoPlaying { get; set; }
    internal bool SynchronousClients { get; set; }
    internal Func<int, (Vector3 Origin, Vector3 Angles)?>? CapturedEntityPose { get; set; }
    internal bool PredictsCommands => ServerState is { } state && DemoType == 0 && (state.OtherFlags & 2) == 0 && !SynchronousClients;

    int commandNumber;       // the number of the newest command added
    int lastCommandTime = int.MinValue;
    T6UserCmd previousCmd = new();

    public T6PredictionClient(IT6PmoveWorld world, Func<byte[]> clipMapBlob, int localClientNum = 0)
    {
        // pmoveHandlers[0]: the caller's world, with the client's mover services (handler 0) when a cgame owns them.
        world = new ClientHandlerWorld(world, this);
        host = new T6PmoveHost(world, new T6MovementDvars());
        this.world = world;
        this.clipMapBlob = clipMapBlob;
        LocalClientNum = localClientNum;
        pm.Dvars = host.Dvars;
        pm.LocalClientNum = localClientNum;
    }

    public int LocalClientNum { get; }

    T6LiveWeaponDvars? weaponDvars;

    /// <summary>Wires the weapon state machine over the client's weapon definitions and live dvars (refreshed before each command).</summary>
    public void AttachWeapons(IT6WeaponDefs defs, T6LiveWeaponDvars live)
    {
        live.Refresh();
        host.AttachWeapons(defs, live.Values);
        // CG_GetPlayerTurretWeapon (t6mp 004db970): nextState.weapon of the centity ps.viewlocked_entNum names, while
        // ps.viewlocked is set (pmove does not move either member: the snapshot's player state holds the predicted values).
        host.TurretWeapon = _ => nextImage is { } ps
            && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(GL.playerState_s.viewlocked)) != 0
            && entityImages.TryGetValue(System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(ps.AsSpan(GL.playerState_s.viewlocked_entNum)), out var turret)
                ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(turret.AsSpan(GL.entityState_s.weapon)) : 0;
        weaponDvars = live;
    }

    /// <summary>The pmove host the prediction runs on (the owner attaches the player animation script to it).</summary>
    internal T6PmoveHost Host => host;

    /// <summary>The pmove_t of the prediction (cg_pmove): the view code reads its stepping state (ViewChange / ViewChangeTime) and the player state it ran.</summary>
    internal T6Pmove Pm => pm;


    /// <summary>The predicted playerState (after the newest command), or null before the first snapshot.</summary>
    public T6PlayerState? Predicted { get; private set; }

    /// <summary>The playerState of the newest snapshot (the server's, before replay).</summary>
    public T6PlayerState? ServerState { get; private set; }

    /// <summary>The prediction error of the last snapshot: the replayed origin minus the origin predicted for the same command
    /// before the snapshot arrived (zero when the server agreed with the client).</summary>
    public Vector3 PredictionError { get; private set; }

    /// <summary>How many commands the last snapshot left to replay.</summary>
    public int PendingCommands { get; private set; }

    /// <summary>DIAGNOSTIC (the flow harness' prediction-error probe): the snapshots so far whose acknowledged command the
    /// client had predicted to a different origin (a nonzero <see cref="PredictionError"/>: CG_PredictionOk's correction),
    /// out of those compared; and the largest error's length.</summary>
    public int PredictionCorrections { get; private set; }
    public int PredictionComparisons { get; private set; }
    public float PredictionErrorMax { get; private set; }
    Vector3 pendingViewError;
    bool hasPendingViewError, pendingViewErrorTeleported;

    /// <summary>Consumes the visual origin jump produced by snapshot reconciliation so <see cref="T6CgViewDriver"/>
    /// can decay it smoothly over 100 ms (<c>cg.predictedError</c> / <c>cg_errordecay</c>).</summary>
    internal bool ConsumePendingViewError(out Vector3 delta, out bool teleported)
    {
        if (!hasPendingViewError)
        {
            delta = Vector3.Zero;
            teleported = false;
            return false;
        }
        delta = pendingViewError;
        teleported = pendingViewErrorTeleported;
        pendingViewError = Vector3.Zero;
        hasPendingViewError = false;
        pendingViewErrorTeleported = false;
        return true;
    }

    /// <summary>The centity domain the predicting player's GJK queries visit (gjk_query_cents, the client glasses): the
    /// client's cgame entities. Without one (a headless predictor with no cgame) the queries see the world only.</summary>
    internal T6GjkEntitySource? EntitySource { get; set; }

    /// <summary>The cgame's carrying movers (handler 0 of BG_AdjustPositionForMover / AdjustMovers / RestoreMovers:
    /// cl_get_mover_info, cg.movers, centity prevState; Client/T6ClientMovers.cs). Without one (a predictor with no cgame)
    /// the caller's world answers them.</summary>
    internal IT6ClientMoverHandler? Movers { get; set; }

    /// <summary>The cgame's entity capsule tracer (CG_TraceCapsule entity half) for Pmove traces such as ladder
    /// detection on moving/entity brushmodels and DObj collmaps.</summary>
    internal IT6ClientEntityTracer? EntityTracer { get; set; }

    /// <summary>NOT RETAIL. DIAGNOSTIC counterfactual of the mover probe (Tests/Flow/zm_town_predict_mover.txt): with
    /// T6_PREDICT_NO_CLIENT_MOVERS=1 the Pmove's mover services fall back to the caller's world (no handler-0 adjustment),
    /// so the probe's zero-corrections step must fail.</summary>
    static readonly bool noClientMovers = Environment.GetEnvironmentVariable("T6_PREDICT_NO_CLIENT_MOVERS") == "1";

    public int CommandNumber => commandNumber;
    /// <summary>The newest command's serverTime (cl.serverTime when CL_CreateCmd made it).</summary>
    internal int LastCommandTime => lastCommandTime;

    internal void ResetForRestart()
    {
        commandNumber = 0;
        lastCommandTime = int.MinValue;
        previousCmd = new();
        Array.Clear(ring);
        predictedOrigins.Clear();
        Predicted = ServerState = null;
        PredictionError = default;
        PendingCommands = 0;
        pendingViewError = Vector3.Zero;
        hasPendingViewError = false;
        pendingViewErrorTeleported = false;
        previousImage = nextImage = null;
        previousSnapshotTime = nextSnapshotTime = clientTime = 0;
        entityImages.Clear();
        if (EntitySource is T6ClientScriptWorld.ClientGjkSource clientGjk)
            clientGjk.ResetGlasses();
    }

    /// <summary>The state predicted after each command, by command number (the data CG_PredictionOk compares against).</summary>
    readonly Dictionary<int, Vector3> predictedOrigins = [];

    /// <summary>
    /// A command the player just generated (CL_CreateCmd): stored in the ring and run immediately on the predicted state, so
    /// the view does not wait for the server. Returns its number.
    /// </summary>
    public int AddCommand(T6UserCmd cmd)
    {
        // CL_CreateNewCommands stores a command every frame at cl.serverTime, which need not advance (the clock's floor
        // holds it while CL_AdjustTimeDelta pulls the delta back; its hard reset can move it back).
        // CG_PredictPlayerState_Internal (source_part23.cpp:1819..1822) runs only a command whose time lies after the
        // predicted commandTime.
        ++commandNumber;
        ring[commandNumber % CommandBackup] = cmd.Copy();
        lastCommandTime = cmd.ServerTime;
        if (Predicted is not null && PredictsCommands && cmd.ServerTime > Predicted.CommandTime)
        {
            Run(Predicted, cmd, previousCmd);
            predictedOrigins[commandNumber] = Predicted.Origin;
            predictedOrigins.Remove(commandNumber - CommandBackup);
        }
        previousCmd = cmd.Copy();
        if (!PredictsCommands) Update(clientTime);
        return commandNumber;
    }

    /// <summary>
    /// A snapshot arrived (CG_PredictPlayerState_Internal after CG_SetNextSnap): the server's playerState replaces the
    /// prediction's base, the acknowledged commands are dropped, the others replayed.
    /// </summary>
    public void OnSnapshot(ServerSnapshot snapshot, int? currentClientTime = null)
    {
        if (currentClientTime is { } time) clientTime = time;
        if (snapshot.PlayerState.Length != GL.playerState_s.Size)
            throw new InvalidDataException("Invalid prediction playerState image size.");
        if (EntitySource is T6ClientScriptWorld.ClientGjkSource clientGjk)
            clientGjk.AdmitGlassSnapshot(snapshot);
        var decodedEntities = snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var entities)
            ? T6MovementEntitySnapshot.Decode(entities) : [];
        T6PlayerState? previousServer = ServerState;
        // Own complete immutable images: reuse two 21 KiB buffers across snapshots to avoid per-snapshot allocations.
        byte[]? recycled = previousImage;
        previousImage = nextImage;
        previousSnapshotTime = nextSnapshotTime;
        if (recycled is null || recycled.Length != snapshot.PlayerState.Length)
            recycled = new byte[snapshot.PlayerState.Length];
        snapshot.PlayerState.CopyTo(recycled, 0);
        nextImage = recycled;
        nextSnapshotTime = snapshot.ServerTime;
        if (previousImage is null) { previousImage = (byte[])nextImage.Clone(); previousSnapshotTime = nextSnapshotTime; }
        entityImages.Clear();
        foreach (var state in decodedEntities) entityImages.Add(state.Slot, state.Image);
        uint slot = T6GameMemory.Client(LocalClientNum);
        nextImage.CopyTo(scratch.Bytes(slot, GL.playerState_s.Size));
        var server = new T6PlayerState();
        T6PlayerStateBridge.Load(scratch, slot, server);
        ServerState = server;
        bool viewDiscontinuity = false;
        if (previousServer is not null)
        {
            int previousSpawnCount = BinaryPrimitives.ReadInt32LittleEndian(previousImage.AsSpan(GL.playerState_s.stats + 16));
            int nextSpawnCount = BinaryPrimitives.ReadInt32LittleEndian(nextImage.AsSpan(GL.playerState_s.stats + 16));
            if (previousServer.ClientNum != server.ClientNum ||
                (previousServer.DeltaTime == 0) != (server.DeltaTime == 0) ||
                previousSpawnCount != nextSpawnCount)
            {
                viewDiscontinuity = true;
                nextImage.CopyTo(previousImage, 0);
                previousSnapshotTime = nextSnapshotTime;
                pendingViewError = Vector3.Zero;
                pendingViewErrorTeleported = true;
                hasPendingViewError = true;
            }
        }
        if (!PredictsCommands)
        {
            PendingCommands = 0;
            Update(clientTime);
            return;
        }

        T6PlayerState? preSnapshot = Predicted;
        Vector3? preSnapshotOrigin = preSnapshot?.Origin;
        uint preSnapshotEFlags = preSnapshot?.EFlags ?? 0;
        T6PlayerState replay = server.Clone();
        if (((server.PmType is 1 or 11) || (server.LinkFlags & 4) != 0) && (server.EFlags & 0x4000) == 0)
            replay = Interpolated(false);
        else
            T6PlayerStateInterpolation.ViewClamp(LoadImageInto(previousImage, previousStateScratch), server, replay,
                T6PlayerStateInterpolation.Fraction(previousSnapshotTime, nextSnapshotTime, clientTime));
        int acknowledged = server.CommandTime;
        int pending = 0;
        T6UserCmd? before = null;
        Vector3 comparedPredicted = default;
        bool haveCompared = false;
        for (int n = Math.Max(1, commandNumber - CommandBackup + 1); n <= commandNumber; ++n)
        {
            T6UserCmd? cmd = ring[n % CommandBackup];
            if (cmd is null)
                continue;
            if (cmd.ServerTime <= acknowledged)
            {
                before = cmd;
                // The command the server just acknowledged: the client's own prediction for it is what the server's state
                // is compared against.
                if (cmd.ServerTime == acknowledged && predictedOrigins.TryGetValue(n, out Vector3 was))
                {
                    comparedPredicted = was;
                    haveCompared = true;
                }
                continue;
            }
            if (cmd.ServerTime <= replay.CommandTime || cmd.ServerTime > lastCommandTime) continue;   // :1819..1821
            using (T6Profile.Scope(T6ProfileScopes.ClientPredictReplay)) Run(replay, cmd, before ?? previousCommandOf(n));
            before = cmd;
            ++pending;
            predictedOrigins[n] = replay.Origin;
        }
        if (haveCompared)
        {
            PredictionError = server.Origin - comparedPredicted;
            ++PredictionComparisons;
            if (PredictionError != Vector3.Zero)
            {
                ++PredictionCorrections;
                PredictionErrorMax = MathF.Max(PredictionErrorMax, PredictionError.Length());
            }
        }
        PendingCommands = pending;
        // DIAGNOSTIC (not retail): the profiler has no counter primitive, so the commands this snapshot left pending are
        // recorded as the calls of an empty scope (calls = PendingCommands per snapshot; compare client.predict.replay).
        for (int replayed = 0; replayed < pending; ++replayed)
            using (T6Profile.Scope(T6ProfileScopes.ClientPredictReplayCmds)) { }
        Predicted = replay;
        pm.Ps = replay;
        if (preSnapshotOrigin is { } oldOrigin)
        {
            bool eflagTeleport = ((preSnapshotEFlags ^ replay.EFlags) & 2u) != 0;
            Vector3 jump = oldOrigin - replay.Origin;
            if (viewDiscontinuity || eflagTeleport || jump.LengthSquared() > 256f * 256f)
            {
                pendingViewError = Vector3.Zero;
                pendingViewErrorTeleported = true;
                hasPendingViewError = true;
            }
            else if (jump.LengthSquared() > 1e-6f)
            {
                pendingViewError += jump;
                hasPendingViewError = true;
            }
        }
    }

    T6PlayerState LoadImage(byte[] image) => LoadImageInto(image, new T6PlayerState());

    T6PlayerState LoadImageInto(byte[] image, T6PlayerState state)
    {
        uint slot = T6GameMemory.Client(LocalClientNum);
        image.CopyTo(scratch.Bytes(slot, GL.playerState_s.Size));
        T6PlayerStateBridge.Load(scratch, slot, state);
        return state;
    }
    internal T6PlayerState DecodeSnapshotPlayerState(byte[] image)
    {
        if (image.Length != GL.playerState_s.Size) throw new InvalidDataException("Invalid source admission PS image.");
        return LoadImage(image);
    }

    T6PlayerState Interpolated(bool updateAngles)
    {
        var previous = LoadImage(previousImage!);
        return T6PlayerStateInterpolation.Interpolate(previous, ServerState!, previousSnapshotTime, nextSnapshotTime, clientTime,
            DemoPlaying, updateAngles ? UpdateViewAngles : null, CapturedEntityPose);
    }

    void UpdateViewAngles(T6PlayerState state)
    {
        pm.Ps = state; pm.Cmd = previousCmd.Copy(); pm.Handler = T6PmoveDriver.ClientHandler;
        T6ViewAngles.Update(pm, 0, host, host);
    }

    // CG time remains in the current transport domain; view helpers own deltaTime subtraction.
    internal void Update(int time)
    {
        clientTime = time;
        if (ServerState is null || nextImage is null || PredictsCommands) return;
        bool liveSynchronous = SynchronousClients && DemoType == 0 && (ServerState.OtherFlags & 2) == 0;
        var state = Interpolated(liveSynchronous);
        if (!liveSynchronous)
            AdjustInterpolatedForMover(state);
        Predicted = state;
        pm.Ps = state;
    }

    // ===== t6zm 007b88c5..007b8944: CG_PredictPlayerState_Internal's arm for a demo or a followed player (cg.demoType, or
    // nextSnap.ps.otherFlags & 2) =====
    // After CG_InterpolatePlayerState(lcn, 0) (007b88c7 007b7510): BG_AdjustPositionForMover(0, lcn, ps.moverEntityNum,
    // fromTime, cg.time, &ps.origin, angles) with fromTime = (int)((float)(nextSnap.ps.commandTime - snap.ps.commandTime) *
    // cg.frameInterpolation + (float)snap.ps.commandTime) (cvttss2si) and angles a copy of ps.viewangles (the full-matrix
    // arm; the turned copy is dropped).
    void AdjustInterpolatedForMover(T6PlayerState state)
    {
        int mover = state.MoverEntityNum;
        if (Movers is not { } movers)
        {
            bool capturedMover = entityImages.TryGetValue(mover, out var image) &&
                (BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)) & 0x80000000) != 0;
            if (capturedMover || world.EntityIsAMover(mover))
                throw new NotSupportedException("BG_AdjustPositionForMover (handler 0) has no cgame mover owner (cl_get_mover_info, centity prevState).");
            return;
        }
        if (mover is 0x3ff or 0x3fe) return;
        int snapCommandTime = LoadImage(previousImage!).CommandTime, nextCommandTime = ServerState!.CommandTime;
        float frameInterpolation = T6PlayerStateInterpolation.Fraction(previousSnapshotTime, nextSnapshotTime, clientTime);   // cg +0x48084
        int fromTime = T6PmoveMath.Cvttss2si((float)unchecked(nextCommandTime - snapCommandTime) * frameInterpolation + (float)snapCommandTime);   // 007b88cc..007b890d
        Span<float> origin = [state.Origin.X, state.Origin.Y, state.Origin.Z];
        Span<float> angles = [state.ViewanglesPitch, state.ViewanglesYaw, state.ViewanglesRoll];   // 007b8911..007b8939
        movers.BG_AdjustPositionForMover(mover, fromTime, clientTime, origin, angles);          // 007b893f 00655d90
        state.Origin = new(origin[0], origin[1], origin[2]);
    }

    // pmoveHandlers[0] over the caller's world: every service is the world's, except the three mover services, which are
    // the cgame's when one is bound (handler 0: T6ClientMovers.cs).
    sealed class ClientHandlerWorld(IT6PmoveWorld inner, T6PredictionClient owner) : IT6PmoveWorld
    {
        IT6ClientMoverHandler? Movers => noClientMovers ? null : owner.Movers;

        public bool GetEntityVelocity(int localClientNum, int entityNum, out Vector3 velocity) => inner.GetEntityVelocity(localClientNum, entityNum, out velocity);
        public void MeleeChargeRewind(T6Pmove pm) => inner.MeleeChargeRewind(pm);
        public void MeleeChargeRestore(T6Pmove pm) => inner.MeleeChargeRestore(pm);
        public bool GetEntityOriginAngles(int localClientNum, int entityNum, out Vector3 origin, out Vector3 angles) =>
            inner.GetEntityOriginAngles(localClientNum, entityNum, out origin, out angles);
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask)
        {
            T6Trace trace = inner.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);
            owner.EntityTracer?.TraceCapsuleEntities(start, mins, maxs, end, passEntityNum, contentMask, ref trace);
            return trace;
        }
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => inner.TracePointWorld(start, end, contentMask);
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => inner.TracePointToEntity(start, end, entityNum);
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => inner.IsEntWalkable(pm, entityNum);
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force) => inner.GetWaterForce(point, out direction, out force);
        public IT6MantleAnims? MantleAnims => inner.MantleAnims;
        public T6MoveWeaponDef WeaponDef(uint weaponData) => inner.WeaponDef(weaponData);
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => inner.WeaponAttachment(weaponData, index);
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => inner.DefaultWeaponAttachment();
        public int AmmoInClip(T6PlayerState ps, uint weaponData) => inner.AmmoInClip(ps, weaponData);
        public bool EntityIsAMover(int entityNum) => inner.EntityIsAMover(entityNum);
        public bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => inner.WeaponFreezeMovementWhenFiring(ps);
        public ref T6ClientInfoTurn ClientInfoTurn(int clientNum) => ref inner.ClientInfoTurn(clientNum);
        public void ClearFootstepState(int clientNum) => inner.ClearFootstepState(clientNum);
        public bool ClientInfoTurnAnimActive(int clientNum) => inner.ClientInfoTurnAnimActive(clientNum);
        public int MaxClients => inner.MaxClients;
        public int AnimationTime(T6Pmove pm) => inner.AnimationTime(pm);
        public bool PlayerTurnAnims => inner.PlayerTurnAnims;

        // Pmove's BG_AdjustPositionForMover(pm->handler 0, lcn, ps.moverEntityNum, ps.commandTime, cmd.serverTime,
        // &ps.origin, viewangles).
        public void AdjustPositionForMover(T6Pmove pm, ref Vector3 origin, ref Vector3 angles)
        {
            if (Movers is not { } movers)
            {
                inner.AdjustPositionForMover(pm, ref origin, ref angles);
                return;
            }
            Span<float> o = [origin.X, origin.Y, origin.Z], a = [angles.X, angles.Y, angles.Z];
            movers.BG_AdjustPositionForMover(pm.Ps.MoverEntityNum, pm.Ps.CommandTime, pm.Cmd.ServerTime, o, a);
            origin = new(o[0], o[1], o[2]);
            angles = new(a[0], a[1], a[2]);
        }

        // AdjustMovers(pm->handler 0, lcn, cmd.serverTime, false) / RestoreMovers(pm->handler 0, lcn, false).
        public void AdjustMovers(T6Pmove pm, int serverTime)
        {
            if (Movers is { } movers) movers.AdjustMovers(serverTime, false);
            else inner.AdjustMovers(pm, serverTime);
        }

        public void RestoreMovers(T6Pmove pm)
        {
            if (Movers is { } movers) movers.RestoreMovers(false);
            else inner.RestoreMovers(pm);
        }
    }

    // Overlay modeled fields on the full owned source copy, preserving every unmodeled byte.
    internal byte[]? CapturePredictedImage()
    {
        if (nextImage is null || Predicted is null) return null;
        uint slot = T6GameMemory.Client(LocalClientNum);
        nextImage.CopyTo(scratch.Bytes(slot, GL.playerState_s.Size));
        T6PlayerStateBridge.Store(scratch, slot, Predicted);
        return scratch.Bytes(slot, GL.playerState_s.Size).ToArray();
    }

    // Same as CapturePredictedImage, writing into a caller-owned reusable buffer to avoid a 21 KiB allocation per frame.
    internal bool CopyPredictedImageTo(ref byte[]? buffer)
    {
        if (nextImage is null || Predicted is null) return false;
        uint slot = T6GameMemory.Client(LocalClientNum);
        nextImage.CopyTo(scratch.Bytes(slot, GL.playerState_s.Size));
        T6PlayerStateBridge.Store(scratch, slot, Predicted);
        if (buffer is null || buffer.Length != GL.playerState_s.Size)
            buffer = new byte[GL.playerState_s.Size];
        scratch.Bytes(slot, GL.playerState_s.Size).CopyTo(buffer);
        return true;
    }

    T6UserCmd previousCommandOf(int n) => n > 1 && ring[(n - 1) % CommandBackup] is { } c ? c : new T6UserCmd();

    // One command through the shared Pmove, with the pmove_t the client thread builds (CG_PredictPlayerState_Internal):
    // handler 0, the tracemask, the playerState's own gravity and speed (T6PmoveDriver.RunCommand). Handler 0 makes the
    // GJK player query a client thread's (setup_gjkcc_input t6zm 0066ae80): the client gjkcc database's info, whose
    // entity domain is the centities (gjk_query_cents t6zm 00492f90, T6ClientGjkEntities.cs).
    void Run(T6PlayerState ps, T6UserCmd cmd, T6UserCmd oldcmd)
    {
        weaponDvars?.Refresh();
        map ??= new T6CollisionMap(T6ClipMap.Parse(clipMapBlob()));
        pm.Gjk ??= T6GjkContext.CreateClientPlayer(map, ps.Origin);
        pm.Gjk.QueryOutput.EntitySource = EntitySource;
        host.SessionModeState = 0;
        pm.SessionModeState = host.SessionModeState;
        T6PmoveDriver.RunCommand(pm, host, host, T6PmoveDriver.ClientHandler, ps, cmd, oldcmd);
    }

    public void Dispose() => scratch.Dispose();
}
