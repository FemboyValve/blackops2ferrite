using System.Buffers.Binary;
using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The client's route to a REMOTE server (task A6): IT6ClientLink over the retail connection, the counterpart of T6LocalClientLink (the listen
// host's in-process calls). T6ClientConnection reaches the server only through IT6ClientLink, so it does not know which link it has.
//
//   CL_Connect            CL_Connect_f 004ddb10's state machine: T6NetClientEndpoint.Connect (getchallenge, connect, stats upload, netchan).
//                         Non-blocking: the handshake runs while <see cref="Frame"/> is called (CL_ReadPackets does it for every receive).
//   CL_AddReliableCommand CL_AddReliableCommand: the command joins the uplink's reliable ring (T6UplinkClient), re-sent in every packet until acknowledged.
//   CL_WritePacket        CL_WritePacket 004d7c40: the usercmd joins the ring and one clc packet goes out (the commands, cl_packetdup worth of
//                         usercmds, the predicted origin, the acknowledgements in its header).
//   acknowledgements      clc.serverMessageSequence = the newest message parsed, clc.serverCommandSequence = the newest server command held (the
//                         header of every packet); the server's header long is clc.reliableAcknowledge (the newest client command it executed).
//   server messages       Netchan_Process (the endpoint) -> UnpackMessage (the Huffman pass) -> CL_ParseServerMessage 004e7fe0 (T6WireReceiver) into the
//                         SAME Message stream (Gamestate / ServerCommand / Snapshot records) the loopback delivers, through <see cref="Transport"/>.
//   CL_Disconnect         T6NetClientEndpoint.Disconnect: the reliable "disconnect" command in three packets, then the state is reset.
//
// NOT RETAIL:
//  * <see cref="Transport"/> pumps the connection itself (TryReceive = CL_ReadPackets: endpoint frame, receive, parse) so a consumer that only drains
//    messages needs no extra call; <see cref="Frame"/> does the same for one that has nothing to drain.
//  * The serverId of the uplink header comes from configstring 3 of the gamestate, the checksum feed is 0 (the port's gamestate does not carry it).
//  * The default command of the first usercmd of a packet is T6RemoteUplinkDefaults' (zero angles).
//  * CL_RefreshMeleeMovementDvars is a no-op (the replicated dvars of a remote client are task B6); CL_MapRestart is a no-op (a remote client cannot
//    restart the host's map); a reliable command ring overflow disconnects with EXE_CLIENTCOMMANDOVERFLOW.
// ============================================================================

internal sealed class T6NetClientLink : IT6ClientLink
{
    /// <summary>A datagram that counts what it carries (the headless client's bytes/s).</summary>
    sealed class CountingDatagram(IT6Datagram inner) : IT6Datagram
    {
        public long BytesSent, BytesReceived, PacketsSent, PacketsReceived;

        public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
        {
            bool ok = inner.Send(to, data);
            if (ok)
            {
                BytesSent += data.Length;
                ++PacketsSent;
            }
            return ok;
        }

        public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
        {
            bool got = inner.TryReceive(buffer, out length, out from);
            if (got)
            {
                BytesReceived += length;
                ++PacketsReceived;
            }
            return got;
        }

        public int MaxPayloadFor(in T6NetAddress to) => inner.MaxPayloadFor(to);
        public int MaxPayload => inner.MaxPayload;
    }

    /// <summary>The message stream (one stream: every slot index reads it).</summary>
    sealed class NetTransport(T6NetClientLink link) : LoopbackSnapshotTransport
    {
        public void Enqueue(Message message)
        {
            Deliver(0, message);
            // The decoded snapshots are ring-owned objects (32 slots): the cgame that reads late (a level load) must not receive
            // a slot the ring has refilled, once as a stale entry and again in its own place.
            if (message is Snapshot) DropOverwrittenSnapshots(0, T6SnapshotWire.PacketBackup);
        }
        public override bool TryReceive(int slot, out Message? message)
        {
            link.Frame();
            return base.TryReceive(0, out message);
        }

        public override int Pending(int slot)
        {
            link.Frame();
            return base.Pending(0);
        }
    }

    sealed class Sink(T6NetClientLink link) : IT6ServerMessageSink
    {
        readonly LoopbackSnapshotTransport.Snapshot?[] snapshotMessages = new LoopbackSnapshotTransport.Snapshot?[T6SnapshotWire.PacketBackup];

        public void ServerCommand(int sequence, string text)
        {
            link.endpoint.Uplink.SetServerCommand(sequence, text);
            ++link.ServerCommandsReceived;
            // SV_ReconnectClients 00684280's reliable command: 'J' (a restart that drops the persistent state) or 'U' (savepersist), the cgame's CG_MapRestart
            if (text.Length == 1 && text[0] is 'J' or 'U')
                ++link.MapRestartCommands;
            var command = new LoopbackSnapshotTransport.ServerCommand(text);
            if (link.sinceGamestate.Count > 0)
                link.sinceGamestate.Add(command);
            if (!link.holdingLevelChange)
                link.transport.Enqueue(command);
        }

        public void Gamestate(in T6WireGamestate gamestate)
        {
            T6UplinkClient up = link.endpoint.Uplink;
            // configstring 3 is "%i" of sv.serverId (SV_SpawnServer): the byte every clc packet starts with
            if (T6RetailWire.Enabled)
                link.archive_.Reset();   // CL_ParseGamestate clears clientActive_t, clientArchive included
            up.ServerId = gamestate.Configstrings.Length > 3 ? T6InfoString.Atoi(gamestate.Configstrings[3]) & 0xff : 0;
            up.ChecksumFeed = 0;
            up.SnapshotValid = false;
            up.ServerCommandSequence = gamestate.ServerCommandSequence;
            ++link.GamestatesReceived;
            if (T6RetailWire.Enabled)
            {
                T6RetailGamestate? rg = link.retailWire_?.Gamestate;
                link.endpoint.Note("T6 connect: GAMESTATE #" + link.GamestatesReceived + " received (svc_gamestate, CA_" + link.endpoint.State + "): mapname '" + (rg?.MapName ?? "?") + "' gametype '" + (rg?.Gametype ?? "?") + "', clientNum " + (rg?.ClientNum.ToString() ?? "?")
                    + ", serverId " + up.ServerId + ", serverCommandSequence " + gamestate.ServerCommandSequence + ", checksumFeed " + (rg?.ChecksumFeed.ToString() ?? "?") + ", " + gamestate.Configstrings.Count(s => s.Length != 0) + " configstrings, "
                    + (rg?.Baselines.Count.ToString() ?? "?") + " baselines");
            }
            link.GamestateConfigstrings = gamestate.Configstrings;
            if (link.endpoint.State < T6ClientConnectState.Primed)
                link.endpoint.SetCgameState(T6ClientConnectState.Primed);
            var message = new LoopbackSnapshotTransport.Gamestate(Array.AsReadOnly(gamestate.Configstrings), gamestate.ServerCommandSequence,
                gamestate.TransportSequence, gamestate.ClientFields);
            link.sinceGamestate.Clear();
            link.sinceGamestate.Add(message);
            // A gamestate for ANOTHER level is not for the running cgame (the session decides, LevelChangeGate): it is held, with everything after it, until the
            // connection is handed to the next cgame (KeepForLevelChange replays it).
            link.holdingLevelChange = link.LevelChangeGate?.Invoke(gamestate.Configstrings) == true;
            if (!link.holdingLevelChange)
                link.transport.Enqueue(message);
        }

        public void Snapshot(ServerSnapshot snapshot)
        {
            T6UplinkClient up = link.endpoint.Uplink;
            ++link.SnapshotsReceived;
            if (T6RetailWire.Enabled && link.SnapshotsReceived == 1)
                link.endpoint.Note("T6 connect: FIRST SNAPSHOT received (CL_ParseSnapshot): serverTime " + snapshot.ServerTime + ", netchan sequence " + link.endpoint.Netchan.IncomingSequence + ", state " + link.endpoint.State + " -> Active");
            link.LastSnapshot = snapshot;
            link.defaults = T6RetailWire.Enabled ? T6RemoteUplinkDefaults.FromRetailPlayerState(snapshot.PlayerState) : T6RemoteUplinkDefaults.FromPlayerState(snapshot.PlayerState);
            up.SnapshotValid = true;
            up.SnapshotMessageNum = link.endpoint.Netchan.IncomingSequence;     // CL_ParseSnapshot: the message the snapshot arrived in
            if (link.endpoint.State < T6ClientConnectState.Active)
                link.endpoint.SetCgameState(T6ClientConnectState.Active);
            int at = snapshot.TransportSequence & T6SnapshotWire.PacketBackupMask;
            LoopbackSnapshotTransport.Snapshot? message = snapshotMessages[at];
            if (message is null || !ReferenceEquals(message.Value, snapshot))
                snapshotMessages[at] = message = new LoopbackSnapshotTransport.Snapshot(snapshot);
            if (!link.holdingLevelChange)
                link.transport.Enqueue(message);
        }
    }

    static readonly char[] QuoteChars = [' ', '\t', '\n', '"'];
    readonly CountingDatagram datagram;
    readonly T6NetAddress server;
    readonly Func<int> clock;
    readonly int qport;
    readonly T6NetClientEndpoint endpoint = new();
    readonly T6WireReceiver rx = new();
    readonly NetTransport transport;
    readonly Sink sink;
    readonly byte[] unpacked = new byte[T6SnapshotWire.MaxMessage + 32];
    readonly T6ConnectIdentity identity;
    T6UsercmdDefaultInputs defaults;
    bool ended, inFrame;
    int packetDup = 2;
    T6RetailClientWire? retailWire_;   // retail wire only (T6RetailWire.Enabled): CL_PacketEvent / CL_ParseServerMessage of a retail dedicated server
    T6PredictedSample predictedSample_;
    readonly T6ClientArchive archive_;   // retail wire only: cl->clientArchive (the prediction history the retail server relies on)

    /// <summary>Retail wire: cl->clientArchive.</summary>
    public T6ClientArchive RetailArchive => archive_;

    /// <summary>cl->cgameOrigin / cgameVelocity / cgameBobCycle / cgameMovementDir: what CL_WritePacket archives for the server time it sends (retail wire).</summary>
    public void SetPredictedSample(in T6PredictedSample sample) => predictedSample_ = sample;

    /// <summary>Retail wire only: the map data the retail gamestate / snapshot decoding needs (configstring table, ropes, glass). Without one a retail server message ends the session (fail closed).</summary>
    public IT6RetailWorld? RetailWorld { get; set; }

    /// <summary>Retail wire only: the client-side producer of the "t6.player-models" lane (the retail server sends no such lane). Null: other players are not drawn.</summary>
    public IT6RetailPlayerLane? RetailPlayerLane { get; set; }

    // ---- counters (the headless client's per-second report, tests)
    public long SnapshotsReceived, GamestatesReceived, ServerCommandsReceived, DecodeFailures, BadMessages, ReliableOverflows, PacketsWritten;
    /// <summary>The newest decoded snapshot (valid until its ring slot comes round again: 32 snapshots).</summary>
    public ServerSnapshot? LastSnapshot { get; private set; }
    /// <summary>The configstring table of the last gamestate.</summary>
    public string[] GamestateConfigstrings { get; private set; } = [];
    public string? EndReason { get; private set; }

    public long BytesSent => datagram.BytesSent;
    public long BytesReceived => datagram.BytesReceived;
    public long DatagramsSent => datagram.PacketsSent;
    public long DatagramsReceived => datagram.PacketsReceived;

    /// <param name="datagram">The client's datagram socket (UDP, or the client end of an in-process pair).</param>
    /// <param name="server">The server's address.</param>
    /// <param name="clock">Milliseconds (cls.realtime).</param>
    /// <param name="qport">The channel's 16 bit port (retail g_qport + localClientNum).</param>
    /// <param name="identity">Xuid, steam id, platform ticket, online flag and stats image; the userinfo and stats of CL_Connect are put into it.</param>
    public T6NetClientLink(IT6Datagram datagram, in T6NetAddress server, Func<int> clock, int qport, T6ConnectIdentity? identity = null)
    {
        this.datagram = new CountingDatagram(datagram);
        this.server = server;
        this.clock = clock;
        this.qport = qport;
        this.identity = identity ?? new T6ConnectIdentity();
        archive_ = new T6ClientArchive(() => predictedSample_);
        transport = new NetTransport(this);
        sink = new Sink(this);
        endpoint.ServerMessage = OnServerMessage;
        endpoint.Disconnected += reason => End(reason);
        endpoint.Failed += text => End(text);
    }

    /// <summary>The connection state machine (state, last error, challenge ...).</summary>
    public T6NetClientEndpoint Endpoint => endpoint;
    /// <summary>The receiver (the 32-entry snapshot ring, the newest message number, the command sequence).</summary>
    public T6WireReceiver Receiver => rx;
    public T6ClientConnectState State => endpoint.State;
    /// <summary>The client has the gamestate and receives snapshots.</summary>
    public bool InGame => endpoint.State >= T6ClientConnectState.Primed && SnapshotsReceived > 0;

    /// <summary>cl_packetdup: a packet carries the usercmds of this many packets back (retail default 2).</summary>
    public int PacketDup
    {
        get => packetDup;
        set
        {
            packetDup = Math.Clamp(value, 1, 5);
            endpoint.Uplink.PacketDup = packetDup;
        }
    }

    /// <summary>The client's own view angles (CL_PredictPlayerState takes them from its usercmds): the snapshot decoder fills the player state's viewangles with them.</summary>
    public void SetOwnViewAngles(float pitch, float yaw, float roll)
    {
        BinaryPrimitives.WriteSingleLittleEndian(rx.OwnViewAngles.AsSpan(0, 4), pitch);
        BinaryPrimitives.WriteSingleLittleEndian(rx.OwnViewAngles.AsSpan(4, 4), yaw);
        BinaryPrimitives.WriteSingleLittleEndian(rx.OwnViewAngles.AsSpan(8, 4), roll);
        rx.HasOwnViewAngles = true;
    }

    /// <summary>The uplink's predicted state (CL_WritePacket's origin / time members the server stores).</summary>
    public void SetPredicted(float x, float y, float z, int serverTime)
    {
        T6UplinkClient up = endpoint.Uplink;
        up.CgameOriginX = x;
        up.CgameOriginY = y;
        up.CgameOriginZ = z;
        up.PredictedDataServerTime = serverTime;
    }

    // ------------------------------------------------------------------ IT6ClientLink

    public LoopbackSnapshotTransport Transport => transport;

    /// <summary>The server ended the session (it sent "disconnect" / "error", the connection timed out, or <see cref="CL_Disconnect"/> ran).</summary>
    public bool SessionEnded => ended;

    void End(string reason)
    {
        ended = true;
        EndReason = reason;
    }

    /// <summary>CL_Connect_f: the handshake starts and runs with <see cref="Frame"/>. A refusal arrives as <see cref="SessionEnded"/> with <see cref="EndReason"/>
    /// (the server's "error" text); there is no exception.</summary>
    public void CL_Connect(int clientNum, string userinfo, byte[]? stats)
    {
        identity.UserInfo = userinfo;
        if (stats is not null)
            identity.Stats = stats;
        ended = false;
        EndReason = null;
        rx.ResetSession();
        retailWire_ = null;
        endpoint.Connect(datagram, server, identity, qport, clock());
        T6UplinkClient up = endpoint.Uplink;
        up.PacketDup = packetDup;
        up.DefaultCommand = FillDefaultCommand;
        if (T6RetailWire.Enabled)
        {
            archive_.Reset();
            up.Prediction = archive_;   // CL_SavePredictedPlayerInformationForServerTime / ...VehicleForServerTime of CL_WritePacket
        }
        defaults = default;
        LastSnapshot = null;
    }

    // MSG_SetDefaultUserCmd: from the newest snapshot while the packet is a delta packet, zero otherwise (the server mirrors it, T6NetServerHost.GetDefaultUsercmd)
    void FillDefaultCommand(Span<byte> cmd)
    {
        T6UplinkClient up = endpoint.Uplink;
        // retail: MSG_SetDefaultUserCmd(&cl->snap.ps) is unconditional (CL_WritePacket 004d7c40, cl_input_mp.cpp:100), noDelta only picks clc_moveNoDelta
        bool noDelta = !T6RetailWire.Enabled && (up.NoDelta || !up.SnapshotValid || up.ServerMessageSequence != up.SnapshotMessageNum);
        cmd[..T6UsercmdWire.Size].Clear();
        if (!noDelta)
            T6RemoteUplinkDefaults.Fill(in defaults, cmd);
    }

    public void CL_AddReliableCommand(int clientNum, string[] args)
    {
        if (endpoint.State < T6ClientConnectState.Connected || args.Length == 0)
            return;
        var line = new StringBuilder();
        for (int i = 0; i < args.Length; ++i)
        {
            if (i > 0)
                line.Append(' ');
            string a = args[i];
            if (a.Length == 0 || a.IndexOfAny(QuoteChars) >= 0)
                line.Append('"').Append(a.Replace("\"", "")).Append('"');
            else
                line.Append(a);
        }
        if (!T6RetailWire.AllowOutgoingClientCommand(line.ToString()))
            return;                       // retail wire: only the allowlisted commands leave (T6RetailWire)
        if (!endpoint.Uplink.AddReliableCommand(line.ToString()))
        {
            ++ReliableOverflows;
            endpoint.Disconnect(clock(), "EXE_CLIENTCOMMANDOVERFLOW");   // NOT RETAIL text: retail ends the connection with an ERR_DROP
        }
    }

    public void CL_WritePacket(int clientNum, T6UserCmd cmd)
    {
        // retail: after "loadingnewmap" the state is CA_CONNECTED until the new level reaches CA_PRIMED; the old cgame writes nothing more (CL_Frame sends only the keepalive, CL_SendCmd)
        if (endpoint.State < (T6RetailWire.Enabled ? T6ClientConnectState.Primed : T6ClientConnectState.Connected) || holdingLevelChange)
            return;                       // a held level-change gamestate: the old cgame sends nothing more (it would carry the NEW server id and enter the world)
        endpoint.Uplink.AddUserCmd(cmd);
        SendPacket();
    }

    /// <summary>One clc packet now (commands, usercmds, acknowledgements): CL_WritePacket + Netchan_Transmit. A packet without a new usercmd is how a client
    /// that has nothing to move keeps its acknowledgements and commands flowing.</summary>
    public bool SendPacket()
    {
        bool ok = endpoint.SendUplink(clock());
        if (ok)
            ++PacketsWritten;
        return ok;
    }

    /// <summary>CL_SendCmd 00414c90: a packet when CL_ReadyToSendPacket 004ccd20 allows it (<see cref="T6NetClientEndpoint.ReadyToSendPacket"/>). Retail wire pacing of CA_CONNECTED..CA_PRIMED.</summary>
    public bool SendPacketIfReady() => endpoint.ReadyToSendPacket(clock()) && SendPacket();

    /// <summary>(cgArray->predictedPlayerState.eFlags2 &gt;&gt; 18) &amp; 1, the forceSendAngles flag of MSG_WriteDeltaUsercmdKey (CL_WritePacket 004d7c40).</summary>
    public void SetForceSendAngles(bool force) => endpoint.Uplink.ForceSendAngles = force;

    public void CL_WritePacketAcknowledge(int clientNum, int messageAcknowledgment)
    {
        if (T6RetailWire.Enabled)
            return;                   // retail: clc.serverMessageSequence is set by CL_PacketEvent (T6RetailClientWire), never by the cgame
        T6UplinkClient up = endpoint.Uplink;
        if (messageAcknowledgment > up.ServerMessageSequence)
            up.ServerMessageSequence = messageAcknowledgment;
    }

    public void CL_WritePacketAcknowledge(int clientNum, in T6ClientAck ack)
    {
        if (T6RetailWire.Enabled)
            return;                   // retail: the sequences are the wire layer's (T6RetailClientWire.PushToUplink)
        CL_WritePacketAcknowledge(clientNum, ack.MessageAcknowledge);
        T6UplinkClient up = endpoint.Uplink;
        if (ack.ReliableAcknowledge > up.ServerCommandSequence)
            up.ServerCommandSequence = ack.ReliableAcknowledge;
    }

    public void CL_RefreshMeleeMovementDvars(T6MovementDvars dvars)
    {
        // the server's melee settings reach a remote client as replicated dvars (task B6)
    }

    public void CL_MapRestart(bool fast)
    {
        // a remote client cannot restart the host's map
    }

    public void Com_Shutdown(string reason) => endpoint.Disconnect(clock(), reason);

    public void CL_Disconnect()
    {
        if (keptForLevelChange)
            return;                       // the connection outlives the cgame that read it (a level change of the same server)
        endpoint.Disconnect(clock());
    }

    // ------------------------------------------------------------------ D1 / C3: a level change on the same connection

    /// <summary>"J" / "U" server commands received (CG_MapRestart of a fast_restart / map_restart), a scenario probe.</summary>
    public long MapRestartCommands;

    /// <summary>The serverId byte of the newest gamestate (the byte every uplink packet starts with); packets with an older one are ignored by the server.</summary>
    public int ServerId => endpoint.Uplink.ServerId;

    bool keptForLevelChange, holdingLevelChange;

    /// <summary>Asked for every gamestate: true when it names another level than the cgame that reads this link (the session's check). Such a gamestate and what follows it
    /// are held back from the cgame (<see cref="HoldingLevelChange"/>).</summary>
    public Func<string[], bool>? LevelChangeGate { get; set; }
    public bool HoldingLevelChange => holdingLevelChange;
    // The newest gamestate message and the server commands that followed it (replayed to the next cgame after a level change).
    readonly List<LoopbackSnapshotTransport.Message> sinceGamestate = [];

    /// <summary>The connection is being handed to the next cgame (the server moved to another level and sent a new gamestate): <see cref="CL_Disconnect"/> no longer
    /// ends it, and the messages queued BEHIND the previous gamestate stay (older snapshots of the left level are discarded, they would reach the new cgame before
    /// its gamestate).</summary>
    internal void KeepForLevelChange()
    {
        // Whatever the old cgame did not read yet is dropped (snapshots of the level that is left). The new cgame needs the NEW gamestate and the commands that
        // followed it, and the old cgame may already have consumed them (a Deliver reads everything that arrived, including the gamestate of the next level), so they
        // are replayed from the record the sink keeps of the newest gamestate and its commands.
        while (transport.TryReceive(0, out LoopbackSnapshotTransport.Message? message) && message is not null) { }
        foreach (LoopbackSnapshotTransport.Message replay in sinceGamestate)
            transport.Enqueue(replay);
        holdingLevelChange = false;
        LevelChangeGate = null;
        endpoint.Uplink.ForgetUsercmds();   // the keepalives of the level load must not repeat the old cgame's usercmds: they would enter the world on the new level at once
        keptForLevelChange = true;
    }

    /// <summary>The kept connection is taken over again (T6RemoteClientDriver.Resume): <see cref="CL_Disconnect"/> ends it as usual.</summary>
    internal void ResumeAfterLevelChange() => keptForLevelChange = false;

    /// <summary>The connection was kept for a level change and not yet resumed.</summary>
    public bool KeptForLevelChange => keptForLevelChange;

    // ------------------------------------------------------------------ CL_PacketEvent

    /// <summary>One client frame of the connection: CL_ReadPackets (receive, resend, time out). Re-entrancy safe.</summary>
    public void Frame()
    {
        if (inFrame)
            return;
        inFrame = true;
        try
        {
            endpoint.Frame(clock());
        }
        finally
        {
            inFrame = false;
        }
    }

    // Retail wire: the server message reader (T6RetailClientWire) takes the netchan message; it sets the uplink's acknowledgements itself. Ferrite play never reaches this.
    void OnRetailServerMessage(ReadOnlySpan<byte> payload)
    {
        if (retailWire_ is null)
        {
            if (RetailWorld is not { } world)
            {
                ++BadMessages;
                endpoint.Disconnect(clock(), "EXE_ERR_NO_RETAIL_WORLD");   // no map data to decode a retail gamestate with: never guess
                return;
            }
            retailWire_ = T6RetailClientWire.CreateIfEnabled(world, identity.Xuid, endpoint.Uplink);
            if (retailWire_ is not null)
            {
                retailWire_.Snapshots.Prediction = archive_;   // MSG_ReadDeltaPlayerstate: origin / velocity / vehicle the server left out
                retailWire_.PlayerLane = RetailPlayerLane;
            }
            if (retailWire_ is null)
                return;
        }
        try
        {
            if (!retailWire_.ProcessMessage(endpoint.Netchan.IncomingSequence, payload, sink))
                ++DecodeFailures;
        }
        catch (T6RetailWireDropException drop)
        {
            endpoint.Disconnect(clock(), drop.ExeCode);
        }
    }

    // CL_PacketEvent 004df960 after Netchan_Process: the Huffman pass undone, then CL_ParseServerMessage 004e7fe0
    void OnServerMessage(ReadOnlySpan<byte> payload)
    {
        if (T6RetailWire.Enabled)
        {
            OnRetailServerMessage(payload);
            return;
        }
        int raw = T6Netchan.UnpackMessage(payload, unpacked);
        if (raw < 0)
        {
            ++BadMessages;
            return;
        }
        int sequence = endpoint.Netchan.IncomingSequence;
        try
        {
            int lastClientCommand = rx.ParseMessage(unpacked, raw, sequence, sink);
            T6UplinkClient up = endpoint.Uplink;
            if (sequence > up.ServerMessageSequence)
                up.ServerMessageSequence = sequence;                              // clc.serverMessageSequence
            up.ServerCommandSequence = rx.CommandSequence;                        // clc.serverCommandSequence
            if (lastClientCommand > up.ReliableAcknowledge && lastClientCommand <= up.ReliableSequence)
                up.ReliableAcknowledge = lastClientCommand;                       // clc.reliableAcknowledge: the newest client command the server executed
        }
        catch (InvalidDataException)
        {
            ++DecodeFailures;                                                     // CL_ParseServerMessage: an illegible message is dropped
        }
    }
}
