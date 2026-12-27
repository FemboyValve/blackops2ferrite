namespace T6.Game;

// ============================================================================
// sv_snapshot / sv_client_mp: what the server sends a client, behind ONE transport interface. The messages carry
// t6mp-layout images of the game's structures (the playerState, the match state, the clients' clientState_s), the
// configstring table and the reliable server commands, so the transport knows nothing about its consumers: the
// loopback transport below hands them to an in-process client; the SDK replication / netchan transport of a later phase
// implements the same interface (G8). The receivers (the cgame's snapshot receiver, LuiCodCgameHudState, and later the
// predicted-movement client) parse the images.
//
// Not modelled (retail: SV_BuildClientSnapshot 00694xxx delta compression, rate limiting, packet backup / fragments,
// the entity visibility list): every snapshot is a full one, sent every 1000 / sv_fps ms to an active client.
// ============================================================================

/// <summary>A snapshot of the game for one client (clientSnapshot_t as the wire would carry it).</summary>
internal sealed class ServerSnapshot
{
    /// <summary>Actual outgoing transport packet number; independent of commands and presentation time.</summary>
    public int TransportSequence { get; internal set; }
    /// <summary>snapshot_s.snapFlags (bit 1: the client's usercmd stream is being dropped, ...). 0 for now.</summary>
    public int SnapFlags { get; internal set; }
    public int ServerTime { get; internal set; }
    /// <summary>Historical presentation delay; transport/reliable sequence remain current.</summary>
    public int TimeDelta { get; internal set; }
    public int PresentationTime => unchecked(ServerTime - TimeDelta);
    /// <summary>How many server commands had been queued for this client when the snapshot was built: the receiver runs
    /// commands up to it before it transitions to the snapshot (CG_ExecuteNewServerCommands).</summary>
    public int ServerCommandSequence { get; internal set; }
    /// <summary>The client's playerState_s (gclient_t.ps, <see cref="GL.playerState_s.Size"/> bytes, t6mp layout).</summary>
    public required byte[] PlayerState { get; init; }
    /// <summary>level.matchState (<see cref="GL.MatchState.Size"/> bytes).</summary>
    public required byte[] MatchState { get; init; }
    /// <summary>The clientState_s (<see cref="GL.clientState_s.Size"/> bytes each) of every connected client, in client order.</summary>
    public required IReadOnlyList<byte[]> ClientStates { get; init; }
    /// <summary>
    /// Lane-owned extra data (client fields, per-entity fields, ...): an opaque blob per registered extension id. A lane
    /// registers a provider (<see cref="T6ServerGame.RegisterSnapshotExtension"/>) and its client receiver decodes the id.
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> Extensions { get; init; } = new Dictionary<string, byte[]>();
    /// <summary>
    /// True for a snapshot SV_BuildClientSnapshot built: every array in it was made for this snapshot and the server
    /// keeps and changes none of them after the send, so the receiver may keep them as its own. False (the default) for
    /// a snapshot whose maker may reuse its arrays: a receiver copies those.
    /// </summary>
    internal bool OwnsArrays { get; init; }
    /// <summary>
    /// True for a snapshot the receiving end decoded into its own 32-entry ring (T6WireReceiver; retail cl.snapshots[PACKET_BACKUP]): the
    /// object and its arrays are refilled when the ring slot comes round again, 32 snapshots later. A holder that keeps one longer copies
    /// it (T6ClientConnection.CopyOwned). The numeric members are settable only so the ring can refill the object.
    /// </summary>
    internal bool RingOwned { get; set; }
    /// <summary>
    /// Set by the maker of a live snapshot: what to take back when the snapshot never reaches its recipient (the lanes recorded state for
    /// the recipient while they were built, e.g. the model definitions the presentation lane has already counted as sent). A transport calls
    /// <see cref="NotSent"/> for a snapshot it dropped (message overflow, held back, a failed send); a snapshot that went out never calls it.
    /// </summary>
    internal Action? OnNotSent { get; set; }

    /// <summary>The snapshot did not go out: runs <see cref="OnNotSent"/> once.</summary>
    internal void NotSent()
    {
        Action? undo = OnNotSent;
        OnNotSent = null;
        undo?.Invoke();
    }
}

/// <summary>The server end of the client connection: the one interface every transport implements.</summary>
internal readonly record struct T6ClientFieldLayout(uint Hash, uint HighestVersion);

internal interface ISnapshotTransport
{
    /// <summary>CL_ParseGamestate's source (SV_SendClientGameState): the whole configstring table, as text (index = slot).</summary>
    /// <param name="serverCommandSequence">client_t.reliableSequence at the gamestate (SV_SendClientGameState writes it): the number of
    /// server commands the client has been sent before this gamestate; commands queued after it follow as ServerCommands.</param>
    // SV_SendClientGameState sends both uint32 values after the world checksum.
    // A transport must preserve them; dropping them is not a supported client.
    void SendGamestate(int slot, IReadOnlyList<string> configstrings, int serverCommandSequence,
        int transportSequence, T6ClientFieldLayout clientFields);
    /// <summary>One reliable server command (SV_SendServerCommand), in order.</summary>
    void SendServerCommand(int slot, string text);
    /// <summary>One snapshot.</summary>
    void SendSnapshot(int slot, ServerSnapshot snapshot);
    /// <summary>SV_SendClientGameState's queued commands have all been handed over (SV_UpdateServerCommandsToClient): a transport that sends bytes puts the gamestate and these commands into one message now.</summary>
    void FlushCommands(int slot) { }
    /// <summary>How many snapshots in a row this client was sent as command-only recovery messages because the snapshot overflowed the message (0: the last one fit). The presentation lane shrinks while it is non-zero.</summary>
    int SnapshotOverflowStreak(int slot) => 0;
    /// <summary>The bytes the port-only t6.player-models lane may take in this client's snapshot message (the message limit minus what the other sections need, with a margin and what recent overflows taught); -1: this transport has no message limit.</summary>
    int SnapshotLaneRoom(int slot) => -1;
}

/// <summary>An in-process transport: per-client queues the receiving side drains in arrival order.</summary>
internal class LoopbackSnapshotTransport : ISnapshotTransport
{
    internal abstract record Message;
    /// <summary>ServerCommandSequence: clc.serverCommandSequence of the gamestate (the reliable commands queued before it); the transport fills it.</summary>
    internal sealed record Gamestate(IReadOnlyList<string> Configstrings, int ServerCommandSequence,
        int TransportSequence, T6ClientFieldLayout ClientFields) : Message;
    internal sealed record ServerCommand(string Text) : Message;
    internal sealed record Snapshot(ServerSnapshot Value) : Message;

    readonly Queue<Message>[] queues = [.. Enumerable.Range(0, T6GameMemory.MAX_CLIENTS).Select(_ => new Queue<Message>())];

    public virtual void SendGamestate(int slot, IReadOnlyList<string> configstrings, int serverCommandSequence,
        int transportSequence, T6ClientFieldLayout clientFields) =>
        queues[slot].Enqueue(new Gamestate(Array.AsReadOnly(configstrings.ToArray()), serverCommandSequence,
            transportSequence, clientFields));
    public virtual void SendServerCommand(int slot, string text) => queues[slot].Enqueue(new ServerCommand(text));
    public virtual void SendSnapshot(int slot, ServerSnapshot snapshot) => queues[slot].Enqueue(new Snapshot(snapshot));
    public virtual int SnapshotOverflowStreak(int slot) => 0;
    public virtual int SnapshotLaneRoom(int slot) => -1;

    /// <summary>The receive side queue a derived (serializing) transport fills with the messages it decoded.</summary>
    protected void Deliver(int slot, Message message) => queues[slot].Enqueue(message);

    /// <summary>
    /// CL_GetSnapshot refuses a snapshot its ring (cl.snapshots[PACKET_BACKUP]) has overwritten. A serializing transport that queues
    /// ring-owned snapshots (<see cref="ServerSnapshot.RingOwned"/>) by reference must drop the oldest queued ones once more than
    /// <paramref name="keep"/> wait: their objects were refilled with newer snapshots, so delivering them replays newer data out of order
    /// (the cgame's admission then finds a retained snapshot newer than the one it reads). Other messages (commands, gamestate) stay in order.
    /// </summary>
    protected void DropOverwrittenSnapshots(int slot, int keep)
    {
        var queue = queues[slot];
        int snapshots = 0;
        foreach (Message queued in queue)
            if (queued is Snapshot) ++snapshots;
        int drop = snapshots - keep;
        if (drop <= 0) return;
        var kept = new Queue<Message>(queue.Count);
        foreach (Message queued in queue)
        {
            if (drop > 0 && queued is Snapshot) { --drop; continue; }
            kept.Enqueue(queued);
        }
        queues[slot] = kept;
    }

    public virtual bool TryReceive(int slot, out Message? message) => queues[slot].TryDequeue(out message);
    public virtual int Pending(int slot) => queues[slot].Count;
}

internal sealed partial class T6ServerGame
{
    /// <summary>sv_fps (retail default 20): the snapshot interval is 1000 / sv_fps ms.</summary>
    const int DefaultSnapshotRate = 20;

    /// <summary>The transport clients receive through (none: nothing is sent).</summary>
    public ISnapshotTransport? Transport { get; set; }

    /// <summary>A transport's Com_PrintWarning (channel 0xb).</summary>
    internal void SV_TransportWarning(string text) => Com_Printf(0xb, text);

    readonly Dictionary<string, Func<int, byte[]?>> snapshotExtensions = [];

    /// <summary>Registers lane-owned snapshot data: <paramref name="build"/>(slot) returns the blob for that client (null: none).</summary>
    public void RegisterSnapshotExtension(string id, Func<int, byte[]?> build)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (!snapshotExtensions.TryAdd(id, build))
            throw new InvalidOperationException($"snapshot extension '{id}' is already registered");
    }

    // ===== t6mp 006891b0 (server): SV_SendClientGameState(cl) =====
    // The client is CS_PRIMED (4), its gamestate message number is the current one, and it receives the whole configstring
    // table. (The netchan fragments, the pure / checksum strings and the server id header belong to the transport.)
    public void SV_SendClientGameState(int slot)
    {
        client_t cl = svs_clients[slot];
        Com_Printf(0x1a, $"Client {slot} Going from CS_CONNECTED to CS_PRIMED\n");
        cl.state = CS_PRIMED;
        cl.gamestateMessageNum = cl.reliableSequence;
        if (Transport is null)
            return;
        var table = SV_BuildGamestateConfigstrings();   // configstring 1 = the systeminfo (Dvar_InfoString_Big) as SV_WriteConfigStrings 00686d30 writes it
        // The commands still queued are delivered after the gamestate, so the sequence it carries excludes them.
        int packet = cl.latency.Sent(env_.Sys_Milliseconds());
        var layout = new T6ClientFieldLayout(ClientFields.FieldHash, ClientFields.HighestVersionUsed);
        Transport.SendGamestate(slot, table, cl.reliableSequence - cl.reliableCommands.Count, packet, layout);
        SV_FlushReliableCommands(slot);
    }

    /// <summary>The queued reliable commands go out in order (SV_UpdateServerCommandsToClient).</summary>
    void SV_FlushReliableCommands(int slot)
    {
        client_t cl = svs_clients[slot];
        if (Transport is null)
            return;
        foreach (string command in cl.reliableCommands)
            Transport.SendServerCommand(slot, command);
        cl.reliableCommands.Clear();
        Transport.FlushCommands(slot);
    }

    // ===== t6mp (server 00694xxx): SV_SendClientMessages =====
    // Every active client whose snapshot time has come gets its reliable commands and a snapshot.
    internal void SV_SendClientMessages()
    {
        SV_ArchiveClientsPositions();                               // the lag compensation's frame (GAntiLag.cs)
        int interval = 1000 / DefaultSnapshotRate;
        try { SendSnapshotsAndArchive(interval); }
        finally { Array.Clear(sentExtensions_); }
    }

    /// <summary>The extension blobs of the live snapshots SV_SendClientMessages built in the current call, per recipient:
    /// SV_ArchiveSnapshot runs in the same call on the same game state and takes them instead of building them again.
    /// Empty outside that call.</summary>
    readonly IReadOnlyDictionary<string, byte[]>?[] sentExtensions_ = new IReadOnlyDictionary<string, byte[]>?[T6GameMemory.MAX_CLIENTS];

    void SendSnapshotsAndArchive(int interval)
    {
        for (int slot = 0; Transport is not null && slot < level_maxclients; ++slot)
        {
            client_t cl = svs_clients[slot];
            if (cl.state != CS_ACTIVE || svs_time < cl.nextSnapshotTime)
                continue;
            // 0069c8e0: a test client on a bot address (bIsTestClient with netchan.remoteAddress.type NA_BOT, which is
            // every SV_AddTestClient client) is skipped: no SV_BuildClientSnapshot, no message. Its reliable commands
            // are never transmitted (retail's 128-entry ring just wraps), so the queue is dropped here.
            if (cl.bIsTestClient)
            {
                cl.reliableCommands.Clear();
                continue;
            }
            SV_AddModifiedStats(slot);                                  // 0069e030 (SV_BeginClientSnapshot 006984c0): the changed stat bytes go first, as the "e" command
            SV_FlushReliableCommands(slot);
            ServerSnapshot snapshot;
            bool live;
            using (T6Profile.Scope(T6ProfileScopes.SnapBuild)) snapshot = SV_BuildClientSnapshot(slot, out live);
            if (live) sentExtensions_[slot] = snapshot.Extensions;
            cl.latency.Sent(env_.Sys_Milliseconds()); // send clock, never archived server time.
            Transport.SendSnapshot(slot, snapshot);
            if (observeRenderedBotIdentity) ObserveRenderedSnapshotSent(slot, snapshot, live);
            cl.lastSnapshotTime = svs_time;
            cl.nextSnapshotTime = svs_time + interval;
        }
        using (T6Profile.Scope(T6ProfileScopes.SnapArchive)) SV_ArchiveSnapshot(); // source archives once, after every client send has completed
    }

    /// <summary>The snapshot of the game for one client at the current server time.</summary>
    ServerSnapshot SV_BuildClientSnapshot(int slot) => SV_BuildClientSnapshot(slot, out _);

    /// <param name="live">True when the snapshot is the current game (its extensions were built now), false for an archived frame.</param>
    ServerSnapshot SV_BuildClientSnapshot(int slot, out bool live)
    {
        live = false;
        uint client = T6GameMemory.Client(slot);
        int delay = mem.I32(client + GC.sess_archiveTime);
        T6SnapshotArchive.Frame? archived = snapshotArchive.SelectWorld(ref delay, slot, archiveClientGenerations[slot]);
        // Source missing world history retries live and clears the session delay.
        if (archived is null && delay > 0) delay = 0;
        mem.I32(client + GC.sess_archiveTime) = delay;
        if (archived is not null && archived.Clients.Any(c => c.Slot == slot && c.Generation == archiveClientGenerations[slot]))
        {
            byte[] matchState = archived.MatchState;
            mem.Bytes(T6GameMemory.Level(GL.level_locals_t.matchState) + GL.MatchState.unarchivedState,
                GL.MatchState.Size - GL.MatchState.unarchivedState)
                .CopyTo(matchState.AsSpan(GL.MatchState.unarchivedState));
            return new ServerSnapshot
            {
                OwnsArrays = true,
                TransportSequence = svs_clients[slot].latency.OutgoingSequence,
                ServerTime = svs_time, TimeDelta = delay,
                ServerCommandSequence = svs_clients[slot].reliableSequence,
                PlayerState = mem.Bytes(client, GL.playerState_s.Size).ToArray(),
                MatchState = matchState,
                ClientStates = archived.Clients.Select(c => c.State).ToArray(),
                // GlassesServer::WriteSnapshotToClient writes svGlasses as it is now, for an archived frame too.
                Extensions = WithGlassSnapshot(archived.Extensions.TryGetValue(slot, out var historical)
                    ? T6ArchiveEntityTimes.RetimeWorld(historical, delay) : new Dictionary<string, byte[]>()),
            };
        }
        if (archived is not null) mem.I32(client + GC.sess_archiveTime) = 0;
        var states = new List<byte[]>();
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint other = T6GameMemory.Client(i);
            if (mem.I32(other + GC.sess_connected) == CON_CONNECTED)
                states.Add(mem.Bytes(other + (uint)GC.sess_cs, GL.clientState_s.Size).ToArray());
        }
        var extensions = new Dictionary<string, byte[]>();
        foreach (var (id, build) in snapshotExtensions)
            if (build(slot) is { } blob)
                extensions[id] = blob;
        // SV_WriteSnapshotToClient's glass section (0069c7xx GlassesServer::WriteSnapshotToClient(msg, 0): no delta base).
        if (GlassSv_BuildSnapshot() is { } glassSection)
            extensions[GlassStateExtension] = glassSection;
        live = true;
        var built = new ServerSnapshot
        {
            OwnsArrays = true,
            TransportSequence = svs_clients[slot].latency.OutgoingSequence,
            ServerTime = svs_time,
            ServerCommandSequence = svs_clients[slot].reliableSequence,
            PlayerState = mem.Bytes(client, GL.playerState_s.Size).ToArray(),
            MatchState = mem.Bytes(T6GameMemory.Level(GL.level_locals_t.matchState), GL.MatchState.Size).ToArray(),
            ClientStates = states,
            Extensions = extensions,
        };
        // The presentation lane counted its model definitions as sent when it was built: a snapshot that does not go out owes them again.
        if (extensions.ContainsKey(PlayerPresentationExtension))
            built.OnNotSent = () => presentationWire_.UndoFinish(slot);
        return built;
    }
}
