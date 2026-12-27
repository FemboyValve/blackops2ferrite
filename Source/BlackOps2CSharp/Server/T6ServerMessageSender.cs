using System.Diagnostics;

namespace T6.Game;

// ============================================================================
// The server -> client message BUILDER of one client, shared by every transport that sends the retail wire (task A6 factored it out of
// SerializingLoopbackTransport.Channel; the loopback and T6RemoteSnapshotTransport differ only in how the finished message travels).
//
// One message is (SV_BeginClientSnapshot 006984c0 / SV_SendMessageToClient 00698340 / SV_WriteSnapshotToClient 0069be60):
//   header long (client_t.lastClientCommand)
//   [svc_gamestate while the client has not acknowledged the gamestate]       NOT RETAIL placement, see SerializingLoopbackTransport
//   svc_serverCommand x N: every command from client_t.reliableAcknowledge + 1 to client_t.reliableSequence (SV_UpdateServerCommandsToClient
//                          00697cf0, the 128-entry ring MAX_RELIABLE_COMMANDS; SV_UpdateServerCommandsToClient_PreventOverflow 00697e60)
//   svc_snapshot ... svc_EOF  (or a bare svc_EOF, SV_EndClientSnapshot 00698580)
//
// This class owns the state that outlives a message: the reliable command ring and its two counters, the gamestate that is resent
// until acknowledged, the delta frames (T6WireSender) and the acknowledgement bookkeeping (client_t.messageAcknowledge / deltaMessage /
// reliableAcknowledge / gamestateMessageNum). It does NOT transmit: <see cref="Compose"/> leaves the raw message in
// <see cref="Tx"/>.Buffer[0..Raw] and the caller packs (T6Netchan.PackMessage) and sends it.
// ============================================================================

internal sealed class T6ServerMessageSender
{
    /// <summary>MAX_RELIABLE_COMMANDS.</summary>
    internal const int MaxReliableCommands = 128;

    /// <summary>The raw message under construction, the delta frames and the svc writers.</summary>
    public readonly T6WireSender Tx = new();

    /// <summary>True: a full command ring grows instead of wrapping (a clean in-process path loses nothing; NOT RETAIL). False (a real
    /// network): the ring wraps over an unacknowledged command, counted in <see cref="ReliableOverflows"/> (retail drops the client).</summary>
    public bool GrowRing { get; init; }

    string?[] commands = new string?[MaxReliableCommands];
    string[] gamestateTable = [], carriedCommands = [];
    int carriedFirst, gamestateServerCommandSequence, gamestateId;
    T6ClientFieldLayout gamestateLayout;

    public bool Connected, PendingGamestate, HasGamestate, GamestateAcknowledged;
    public int PendingId, LastSequence, LastClientCommand, ReliableSequence, ReliableAcknowledge;
    /// <summary>Counters (tests / the comparator): gamestates sent again inside a snapshot message, commands lost to a ring wrap.</summary>
    public int GamestatesInlined, ReliableOverflows;
    public int GamestateId => gamestateId;
    /// <summary>Snapshots in a row that overflowed the message and went out as command-only recovery messages (reset by a snapshot that fit). While it is non-zero <see cref="LaneRoom"/> shrinks (to 0 from the third in a row) and the game keeps its port-only presentation lane inside it: it derives the players it can, and omits the lane from the snapshot when what remains still does not fit, so the retail sections always fit and a client is never starved of snapshots by that lane.</summary>
    public int SnapshotOverflowStreak { get; private set; }

    // ---- the room the port-only presentation lane may use (issue 1213) ----
    /// <summary>Bytes the message keeps free for what is not the presentation lane (head, gamestate, commands, the retail sections, the
    /// other extension lanes): a safety margin on top of the measured <see cref="OtherPeak"/>.</summary>
    internal const int LaneMargin = 6144;
    /// <summary>The bytes of the last sent snapshot messages that were not the t6.player-models lane (decays slowly, so a gamestate that rode
    /// in one message still counts for a while). Starts at the command guard (24000) until a snapshot message was measured.</summary>
    public int OtherPeak { get; private set; } = 24000;
    /// <summary>Fraction (1/64 steps) of <see cref="LaneRoom"/> in use: halved by an overflow (0 from the third in a row), regained one step per
    /// snapshot that fit, so a state near the limit does not overflow again every second.</summary>
    public int LaneScale64 { get; private set; } = 64;

    /// <summary>The bytes the presentation lane (raw blob) may take in a snapshot message: what the 64 KiB limit leaves after the other
    /// sections plus the margin, scaled by what recent overflows taught.</summary>
    public int LaneRoom => Math.Max(0, (T6SnapshotWire.MaxMessage - OtherPeak - LaneMargin) * LaneScale64 / 64);

    int LaneEncodedBytes()
    {
        int sum = 0;
        foreach (var (id, _, encoded) in Tx.LaneSizes) if (id == T6ServerGame.PlayerPresentationExtension) sum += encoded;
        return sum;
    }

    void NoteSnapshotResult(bool overflow, int rawLength)
    {
        if (overflow)
        {
            ++SnapshotOverflowStreak;
            LaneScale64 = SnapshotOverflowStreak >= 3 ? 0 : LaneScale64 / 2;
            return;
        }
        SnapshotOverflowStreak = 0;
        LaneScale64 = Math.Min(64, LaneScale64 + 1);
        int other = rawLength - LaneEncodedBytes();
        OtherPeak = Math.Max(other, OtherPeak - 512);
    }

    /// <summary>The result of <see cref="Compose"/>. <paramref name="SnapshotDropped"/>: the message with the snapshot overflowed
    /// and holds only the pending commands. <paramref name="Overflowed"/>: no message fits; retail disconnects the client
    /// (<see cref="OverflowDropReason"/>) and there is nothing to send.</summary>
    internal readonly record struct Composed(int Raw, bool InlineGamestate, long EncodeTicks, long AllocBytes,
        bool SnapshotDropped = false, bool Overflowed = false);

    /// <summary>SV_EndClientSnapshot 00698580's SV_DropClient reason.</summary>
    internal const string OverflowDropReason = "EXE_SERVERMESSAGEOVERFLOW";

    /// <summary>A new connection (SV_DirectConnect / the first send / a restarted numbering): no message was sent yet and no gamestate is held.</summary>
    public void StartConnection()
    {
        SnapshotOverflowStreak = 0;
        LaneScale64 = 64;
        OtherPeak = 24000;
        LastSequence = 0;
        HasGamestate = false;
        Connected = true;
    }

    /// <summary>SV_SendClientGameState 006891b0's message state: the table, the sequence of the commands queued before it, its id and layout.</summary>
    public void NewGamestate(IReadOnlyList<string> configstrings, int serverCommandSequence, int id, T6ClientFieldLayout layout)
    {
        // Commands queued in the ring that no message carried yet (or the client may not have acknowledged) go out in FRONT of the new
        // gamestate, as retail's SV_SendClientGameState does (SV_UpdateServerCommandsToClient before svc_gamestate): the cgame sees
        // them, then the gamestate, exactly as when each command was delivered the moment it was flushed.
        if (HasGamestate && ReliableSequence > ReliableAcknowledge)
        {
            carriedFirst = ReliableAcknowledge + 1;
            carriedCommands = new string[ReliableSequence - ReliableAcknowledge];
            for (int n = carriedFirst; n <= ReliableSequence; ++n) carriedCommands[n - carriedFirst] = commands[n & (commands.Length - 1)] ?? "";
        }
        else
            carriedCommands = [];
        gamestateTable = new string[configstrings.Count];
        for (int i = 0; i < gamestateTable.Length; ++i) gamestateTable[i] = configstrings[i] ?? "";
        gamestateServerCommandSequence = serverCommandSequence;
        gamestateId = id;
        gamestateLayout = layout;
        HasGamestate = true;
        GamestateAcknowledged = false;
        Tx.Reset(serverCommandSequence);                // no frame is a valid delta base; commands count from the gamestate's sequence
        ReliableSequence = ReliableAcknowledge = serverCommandSequence;
        Array.Clear(commands);
    }

    /// <summary>SV_SendServerCommand 00691860 / SV_AddServerCommand: the command joins client_t.reliableCommandInfo; it travels with the next message.</summary>
    public void AddReliableCommand(string text)
    {
        if (ReliableSequence + 1 - ReliableAcknowledge > commands.Length && GrowRing)
        {
            // NOT RETAIL: a clean in-process path loses nothing, so the ring grows instead of wrapping (retail drops the client); the
            // old record transport queued without a bound too.
            var bigger = new string?[commands.Length * 2];
            for (int n = ReliableAcknowledge + 1; n <= ReliableSequence; ++n) bigger[n & (bigger.Length - 1)] = commands[n & (commands.Length - 1)];
            commands = bigger;
        }
        commands[++ReliableSequence & (commands.Length - 1)] = text;
        if (ReliableSequence - ReliableAcknowledge > commands.Length)
        {
            // SV_SendServerCommand: the ring wrapped over an unacknowledged command (retail drops the client: EXE_SERVERCOMMANDOVERFLOW)
            int lost = ReliableSequence - commands.Length - ReliableAcknowledge;
            ReliableAcknowledge += lost;
            ReliableOverflows += lost;
        }
    }

    /// <summary>The text of server command <paramref name="sequence"/> still in the ring (client_t.reliableCommandInfo[sequence &amp; 127]): the
    /// key of the client's usercmd XOR (Com_HashKey of it, see Net/T6Uplink.cs). Null when nothing was stored there.</summary>
    public string? CommandText(int sequence) => commands[sequence & (commands.Length - 1)];

    /// <summary>SV_ExecuteClientMessage 0068b5a0 / SV_PacketEvent 00692c20: messageAcknowledge moves the delta base (client_t.deltaMessage), reliableAcknowledge the
    /// command window, and an acknowledged message at or past the gamestate ends its resend (client_t.gamestateMessageNum &lt; messageAcknowledge).</summary>
    public void Acknowledge(in T6ClientAck ack)
    {
        // client_t.messageAcknowledge -> deltaMessage: only a message that was sent counts
        if (ack.MessageAcknowledge > 0 && ack.MessageAcknowledge <= LastSequence && ack.MessageAcknowledge > Tx.Ack)
            Tx.Ack = ack.MessageAcknowledge;
        // client_t.reliableAcknowledge: only a command that was queued counts, and never backwards
        if (ack.ReliableAcknowledge > ReliableAcknowledge && ack.ReliableAcknowledge <= ReliableSequence)
            ReliableAcknowledge = ack.ReliableAcknowledge;
        // SV_ExecuteClientMessage 0068b5a0: gamestateMessageNum < messageAcknowledge ends the resend
        if (HasGamestate && !GamestateAcknowledged && ack.MessageAcknowledge >= gamestateId)
            GamestateAcknowledged = true;
    }

    /// <summary>SV_SendClientSnapshot / SV_SendClientGameState: builds ONE message (a snapshot, or only the gamestate and commands when
    /// <paramref name="snapshot"/> is null) into <see cref="Tx"/>.Buffer. The caller packs it, transmits it and then calls <see cref="Sent"/>.</summary>
    public Composed Compose(ServerSnapshot? snapshot)
    {
        bool inlineGamestate = HasGamestate && (snapshot is null || !GamestateAcknowledged);
        long allocBefore = System.GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        bool dropped = false, overflowed = false, appendedNone = false;
        using (T6Profile.Scope(T6ProfileScopes.NetWireEncode))
        {
            BeginWithGamestate(inlineGamestate);
            bool commandsCut = false;
            for (int n = ReliableAcknowledge + 1; n <= ReliableSequence; ++n)      // SV_UpdateServerCommandsToClient 00697cf0
            {
                if (Tx.CurrentSize > 24000) { commandsCut = true; break; }      // SV_UpdateServerCommandsToClient_PreventOverflow 00697e60: the rest follows in the next message
                Tx.AppendServerCommand(n, commands[n & (commands.Length - 1)] ?? "");
            }
            // D1: a snapshot names the newest command it needs (serverCommandSequence); the client's CG_ExecuteNewServerCommands traps (EXE_ERR_NOT_RECEIVED) when
            // that is past the commands it received. A message whose commands were cut by the size guard (the big gamestate leaves little room, and the gamestate is
            // inlined in every message until the client acknowledges it) therefore carries NO snapshot: the commands go first, the snapshot follows once they fit.
            appendedNone = snapshot is null || commandsCut;
            if (snapshot is null || commandsCut)
                Tx.AppendEof();                                                   // SV_EndClientSnapshot 00698580
            else
                Tx.AppendSnapshot(snapshot);                                      // SV_WriteSnapshotToClient 0069be60
            if (!Tx.TryFinishMessage())
            {
                // SV_EndClientSnapshot 00698580: only a CS_ACTIVE / CS_ZOMBIE client recovers (the ones sent snapshots); the
                // message is rebuilt with the pending commands alone. A second overflow, or an overflow of a message
                // without a snapshot, disconnects.
                if (snapshot is not null)
                {
                    Tx.DiscardSnapshot(snapshot.TransportSequence);
                    BeginWithGamestate(inlineGamestate);     // NOT RETAIL: an unacknowledged inline gamestate stays, the ack ends its resend
                    for (int n = ReliableAcknowledge + 1; n <= ReliableSequence; ++n)  // SV_UpdateServerCommandsToClient_PreventOverflow 00697e60
                    {
                        string text = commands[n & (commands.Length - 1)] ?? "";
                        if (Tx.CurrentSize + System.Text.Encoding.UTF8.GetByteCount(text) + 6 >= T6SnapshotWire.MaxMessage) break;
                        Tx.AppendServerCommand(n, text);
                    }
                    Tx.AppendEof();
                    dropped = Tx.TryFinishMessage();
                }
                overflowed = !dropped;
            }
        }
        // only a message that carried (or tried to carry) a snapshot says anything about its size; a cut-commands message has none
        if (snapshot is null || appendedNone)
        {
            Tx.ClearSizes();
            snapshot?.NotSent();                        // the commands went out alone: what the snapshot's lanes recorded as sent is owed again
        }
        else
        {
            NoteSnapshotResult(dropped || overflowed, Tx.Length);
            if (dropped || overflowed) snapshot.NotSent();
            if (!dropped && !overflowed)
            {
                Tx.CommitLaneStats();
                if (inlineGamestate)
                {
                    ++GamestatesInlined;      // counted when the snapshot goes out, not when it is discarded
                    ++T6SnapshotWire.Stats.GamestateResends;
                }
            }
        }
        long t1 = Stopwatch.GetTimestamp();
        return new Composed(overflowed ? 0 : Tx.Length, inlineGamestate, t1 - t0, System.GC.GetAllocatedBytesForCurrentThread() - allocBefore,
            dropped, overflowed);
    }

    // SV_BeginClientSnapshot 006984c0, then the gamestate section while it is resent.
    void BeginWithGamestate(bool inlineGamestate)
    {
        Tx.BeginMessage(LastClientCommand);
        if (!inlineGamestate) return;
        // the commands the client may not hold yet from before this gamestate (retail: SV_SendClientGameState puts SV_UpdateServerCommandsToClient first)
        for (int c = 0; c < carriedCommands.Length; ++c) Tx.AppendServerCommand(carriedFirst + c, carriedCommands[c]);
        Tx.AppendGamestate(gamestateTable, gamestateServerCommandSequence, gamestateId, gamestateLayout);
    }

    /// <summary>The message numbered <paramref name="sequence"/> went out.</summary>
    public void Sent(int sequence) => LastSequence = sequence;

    /// <summary>The global wire statistics of a sent snapshot message.</summary>
    public void RecordStats(in Composed composed, int packedBytes) =>
        T6SnapshotWire.Stats.RecordSnapshot(composed.Raw, packedBytes, Tx.LastDeltaNum != 0, composed.EncodeTicks, 0, composed.AllocBytes, 0);
}
