using System.Diagnostics;

namespace T6.Game;

// ============================================================================
// The snapshot transport of the REMOTE slots of a listen / dedicated host (task A6). Every slot a T6NetServerHost connected is a remote
// client: its messages are the retail server messages SerializingLoopbackTransport builds (the shared builder is T6ServerMessageSender:
// header long, the gamestate until acknowledged, every unacknowledged server command, the snapshot), handed to
// T6NetServerEndpoint.SendMessage (SV_SendMessageToClient 00698340's Huffman step + SV_Netchan_Transmit 00697940) instead of an in-process
// datagram pair. Every other slot (the host's own client) goes to <see cref="Local"/> unchanged, so the local path is byte-identical to a
// host without a network.
//
// The acknowledgements come from the parsed clc packets: T6NetServerHost.MessageAcknowledged (SV_ExecuteClientMessage 0068b5a0's
// messageAcknowledge, which T6SvClientMessage hands over after a whole packet parsed) calls <see cref="ClientAcknowledged"/>, the A3
// IT6ClientAckSink seam: delta base (client_t.deltaMessage), command window (client_t.reliableAcknowledge), end of the gamestate resend.
//
// NOT RETAIL:
//  * The gamestate is resent inside every message until acknowledged (as the loopback does, see SerializingLoopbackTransport); a message
//    that carries one is sent with reliable netchan fragments, serviced every 50 ms of server time (Clock) until acknowledged, and no
//    snapshot is built behind an unfinished fragmented message (SV_SendClientMessages 0069c8e0 sends the next fragment instead).
//  * The netchan sequence of a message is the server's message number (client_t.latency.OutgoingSequence), not the netchan's own counter
//    (retail has one counter; the port's snapshot numbering lives in T6ClientLatency).
//  * A command ring overflow (retail SV_DropClient EXE_SERVERCOMMANDOVERFLOW) is reported through <see cref="DropRequested"/> at the next
//    <see cref="Service"/> (never inside the game code that queued the command).
//  * No SV_AdjustRateForClient rate limiting, no packetBackup / demo recording, no empty message to a CS_PRIMED client.
// ============================================================================

internal sealed class T6RemoteSnapshotTransport : ISnapshotTransport, IT6ClientAckSink
{
    sealed class RemoteSlot
    {
        public readonly T6ServerMessageSender Snd = new() { GrowRing = false };
        public bool Active;
        public long NextFragmentRound;
        public long LastSequenced;
        public int OverflowReported;
        public string? PendingDrop;
        public int SnapshotsSent, SnapshotsHeldBack, MessagesSent, SendFailures, Gamestates;
        public long RawBytes, FullSnapshots, ExtensionBits, CoreBits, DeltaSum;
        public readonly T6UsercmdDefaultInputs[] Defaults = new T6UsercmdDefaultInputs[T6SnapshotWire.PacketBackup];
        public readonly int[] DefaultSequence = new int[T6SnapshotWire.PacketBackup];
    }

    readonly RemoteSlot?[] slots = new RemoteSlot?[T6GameMemory.MAX_CLIENTS];
    readonly Func<long>? clock;
    T6NetServerEndpoint? endpoint;

    /// <summary>The transport of the host's own client (null: that client left; its sends are dropped).</summary>
    public ISnapshotTransport? Local { get; set; }

    /// <summary>The network endpoint asks for a client to be dropped (slot, reason): a command ring overflow.</summary>
    public event Action<int, string>? DropRequested;

    /// <summary>Where SV_EndClientSnapshot's overflow warnings go.</summary>
    public Action<string> Warn { get; set; } = Console.Error.WriteLine;

    /// <summary>The last message-composition fault (D2): the client of that slot was dropped.</summary>
    public string? LastSendFault { get; private set; }

    /// <param name="clock">Milliseconds for the fragment resend pacing (the host passes its server time); null = the machine clock.</param>
    public T6RemoteSnapshotTransport(ISnapshotTransport? local, Func<long>? clock = null)
    {
        Local = local;
        this.clock = clock;
    }

    long Now => clock is not null ? clock() : Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    /// <summary>Binds the endpoint whose clients this transport sends to (the endpoint needs the host, the host needs this transport: created in that order).</summary>
    public void Attach(T6NetServerEndpoint serverEndpoint) => endpoint = serverEndpoint;

    public bool IsRemote(int slot) => (uint)slot < (uint)slots.Length && slots[slot] is { Active: true };

    /// <summary>SV_DirectConnect accepted a remote client in <paramref name="slot"/>: a fresh sender (client_t memset).</summary>
    public void Open(int slot)
    {
        var rs = new RemoteSlot { Active = true };
        rs.Snd.StartConnection();
        slots[slot] = rs;
    }

    /// <summary>The slot is free again (zombie time passed): its messages go to the local transport again.</summary>
    public void Release(int slot)
    {
        if ((uint)slot < (uint)slots.Length)
            slots[slot] = null;
    }

    // counters (tests, the headless report)
    public int SnapshotsSent(int slot) => slots[slot]?.SnapshotsSent ?? 0;
    public int SnapshotsHeldBack(int slot) => slots[slot]?.SnapshotsHeldBack ?? 0;
    public int MessagesSent(int slot) => slots[slot]?.MessagesSent ?? 0;
    public int SendFailures(int slot) => slots[slot]?.SendFailures ?? 0;
    public long RawBytes(int slot) => slots[slot]?.RawBytes ?? 0;
    /// <summary>Where a slot's snapshot bytes go: snapshots built without a delta base, the mean delta distance in messages, bytes of the retail sections, bytes of the extension block.</summary>
    public string Breakdown(int slot)
    {
        if (slots[slot] is not { } rs || rs.SnapshotsSent == 0) return "no snapshots";
        return $"{rs.FullSnapshots} without delta, mean deltaNum {(double)rs.DeltaSum / rs.SnapshotsSent:F2}, retail sections {rs.CoreBits / 8 / rs.SnapshotsSent} B/snapshot, extension block {rs.ExtensionBits / 8 / rs.SnapshotsSent} B/snapshot";
    }
    public int GamestatesInlined(int slot) => slots[slot]?.Snd.GamestatesInlined ?? 0;
    public bool GamestateAcknowledged(int slot) => slots[slot]?.Snd.GamestateAcknowledged ?? false;
    public int ReliableOverflows(int slot) => slots[slot]?.Snd.ReliableOverflows ?? 0;
    /// <summary>The builder of a slot (tests inspect the ack and delta state).</summary>
    internal T6ServerMessageSender? Sender(int slot) => slots[slot]?.Snd;

    /// <summary>SV_UserMove's ServerReliableCommand: the text of server command <paramref name="sequence"/> of the slot (the usercmd key).</summary>
    public string? CommandText(int slot, int sequence) => slots[slot]?.Snd.CommandText(sequence);

    /// <summary>MSG_SetDefaultUserCmd's source on the server: the inputs of the snapshot sent as message <paramref name="messageNumber"/> (false: none, the delta base is zero).</summary>
    public bool TryGetDefaultInputs(int slot, int messageNumber, out T6UsercmdDefaultInputs inputs)
    {
        inputs = default;
        if (slots[slot] is not { } rs || messageNumber < 0)
            return false;
        int at = messageNumber & T6SnapshotWire.PacketBackupMask;
        if (rs.DefaultSequence[at] != messageNumber)
            return false;
        inputs = rs.Defaults[at];
        return true;
    }

    // ------------------------------------------------------------------ ISnapshotTransport

    public void SendGamestate(int slot, IReadOnlyList<string> configstrings, int serverCommandSequence, int transportSequence, T6ClientFieldLayout clientFields)
    {
        if (slots[slot] is not { Active: true } rs || endpoint is null)
        {
            Local?.SendGamestate(slot, configstrings, serverCommandSequence, transportSequence, clientFields);
            return;
        }
        T6RemoteClient rc = endpoint.Clients[slot];
        FlushPending(slot, rs, rc);                  // an earlier gamestate not sent yet goes out first, with the commands queued for it
        if (!rs.Snd.Connected || transportSequence <= rs.Snd.LastSequence)
            rs.Snd.StartConnection();                // the numbering restarted: a new connection
        else
        {
            rc.Netchan.UnsentFragments = false;      // a new gamestate supersedes a message still in fragments
            rc.Netchan.ReliableFragments = false;
        }
        rs.Snd.NewGamestate(configstrings, serverCommandSequence, transportSequence, clientFields);
        rs.Snd.PendingGamestate = true;
        rs.Snd.PendingId = transportSequence;
        ++rs.Gamestates;
        rc.Uplink.GamestateMessageNum = transportSequence;
        rc.Uplink.ReliableSequence = rs.Snd.ReliableSequence;
        if (rc.State >= 3)
            rc.State = 4;                            // SV_SendClientGameState 006891b0: the client is CS_PRIMED (A5: the endpoint's executor enters the world at 4)
    }

    public void SendServerCommand(int slot, string text)
    {
        if (slots[slot] is not { Active: true } rs || endpoint is null)
        {
            Local?.SendServerCommand(slot, text);
            return;
        }
        rs.Snd.AddReliableCommand(text);
        endpoint.Clients[slot].Uplink.ReliableSequence = rs.Snd.ReliableSequence;
        if (rs.Snd.ReliableOverflows > rs.OverflowReported)
        {
            rs.OverflowReported = rs.Snd.ReliableOverflows;
            rs.PendingDrop ??= "EXE_SERVERCOMMANDOVERFLOW";
        }
    }

    public void FlushCommands(int slot)
    {
        if (slots[slot] is not { Active: true } rs || endpoint is null)
        {
            Local?.FlushCommands(slot);
            return;
        }
        FlushPending(slot, rs, endpoint.Clients[slot]);
    }

    public int SnapshotOverflowStreak(int slot) =>
        slots[slot] is { Active: true } rs && endpoint is not null ? rs.Snd.SnapshotOverflowStreak : Local?.SnapshotOverflowStreak(slot) ?? 0;

    public int SnapshotLaneRoom(int slot) =>
        slots[slot] is { Active: true } rs && endpoint is not null ? rs.Snd.LaneRoom : Local?.SnapshotLaneRoom(slot) ?? -1;

    public void SendSnapshot(int slot, ServerSnapshot snapshot)
    {
        if (slots[slot] is not { Active: true } rs || endpoint is null)
        {
            Local?.SendSnapshot(slot, snapshot);
            return;
        }
        T6RemoteClient rc = endpoint.Clients[slot];
        FlushPending(slot, rs, rc);
        if (!rs.Snd.Connected || snapshot.TransportSequence <= rs.Snd.LastSequence)
            rs.Snd.StartConnection();                // numbering restarted without a gamestate (the sender starts a full snapshot)
        int at = snapshot.TransportSequence & T6SnapshotWire.PacketBackupMask;
        rs.Defaults[at] = T6RemoteUplinkDefaults.FromPlayerState(snapshot.PlayerState);
        rs.DefaultSequence[at] = snapshot.TransportSequence;
        Send(slot, rs, rc, snapshot, snapshot.TransportSequence);
    }

    // ------------------------------------------------------------------ IT6ClientAckSink (the seam)

    public void ClientAcknowledged(int slot, in T6ClientAck ack)
    {
        if (slots[slot] is { Active: true } rs)
            rs.Snd.Acknowledge(ack);
    }

    // ------------------------------------------------------------------ the frame

    /// <summary>SV_SendClientMessages' fragment half (0069c8e0): the next round of a reliable message, once the client's acknowledgements arrived or 50 ms passed.
    /// Also hands the drops this transport wants (a command ring overflow) to <see cref="DropRequested"/>.</summary>
    public void Service()
    {
        if (endpoint is null)
            return;
        for (int slot = 0; slot < slots.Length; ++slot)
        {
            if (slots[slot] is not { Active: true } rs)
                continue;
            T6RemoteClient rc = endpoint.Clients[slot];
            FlushPending(slot, rs, rc);
            ServiceFragments(rs, rc);
            if (rs.PendingDrop is { } reason)
            {
                rs.PendingDrop = null;
                DropRequested?.Invoke(slot, reason);
            }
        }
    }

    void FlushPending(int slot, RemoteSlot rs, T6RemoteClient rc)
    {
        if (!rs.Snd.PendingGamestate)
            return;
        rs.Snd.PendingGamestate = false;
        Send(slot, rs, rc, null, rs.Snd.PendingId);
    }

    void ServiceFragments(RemoteSlot rs, T6RemoteClient rc)
    {
        if (!rc.Netchan.UnsentFragments || !rc.Netchan.ReliableFragments)
        {
            rs.LastSequenced = endpoint!.Sequenced;
            return;
        }
        long sequenced = endpoint!.Sequenced;
        if (Now >= rs.NextFragmentRound)
        {
            TransmitRound(rc);
            rs.NextFragmentRound = Now + 50;
        }
        else if (sequenced != rs.LastSequenced)
            rc.Netchan.TransmitNextFragment();      // acknowledgements arrived: sends the next fragment, or finishes the message when all are acknowledged
        rs.LastSequenced = sequenced;
    }

    static void TransmitRound(T6RemoteClient rc)
    {
        int round = rc.Netchan.LowestSendCount;
        for (int guard = 0; guard < 2 * T6Netchan.MaxFragments + 2 && rc.Netchan.UnsentFragments && rc.Netchan.LowestSendCount == round; ++guard)
            if (!rc.Netchan.TransmitNextFragment()) break;
    }

    /// <summary>SV_SendClientSnapshot / SV_SendClientGameState: one message through the endpoint. False when a snapshot was held back or the send failed.</summary>
    bool Send(int slot, RemoteSlot rs, T6RemoteClient rc, ServerSnapshot? snapshot, int sequence)
    {
        ServiceFragments(rs, rc);
        if (rc.Netchan.UnsentFragments)
        {
            // SV_SendClientMessages 0069c8e0: a client with unsent fragments gets the next fragment, not a new snapshot
            ++rs.SnapshotsHeldBack;
            snapshot?.NotSent();
            return false;
        }
        rs.Snd.LastClientCommand = rc.Uplink.LastClientCommand;   // client_t.lastClientCommand: the header long the client takes as reliableAcknowledge
        T6ServerMessageSender.Composed composed;
        try
        {
            composed = rs.Snd.Compose(snapshot);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // D2: an encoder fault on one remote client's state (a value the wire format cannot carry) must not leave the host's server frame: this
            // client is dropped at the next Service (NOT RETAIL; retail's SV_WriteSnapshotToClient has no failure path).
            ++rs.SendFailures;
            LastSendFault = $"slot {slot}: {e.GetType().Name}: {e.Message}";
            rs.PendingDrop ??= T6SvDrop.BadUplink;
            snapshot?.NotSent();
            return false;
        }
        if (composed.SnapshotDropped || composed.Overflowed)
        {
            Warn($"WARNING: msg overflowed for client {slot}, trying to recover ({rs.Snd.Tx.DescribeSizes()})");
            if (snapshot is not null)
                rs.DefaultSequence[sequence & T6SnapshotWire.PacketBackupMask] = -1;   // no snapshot went out as this message
        }
        if (composed.Overflowed)
        {
            Warn($"WARNING: client disconnected for msg overflow: client {slot}");
            ++rs.SendFailures;
            rs.PendingDrop ??= T6ServerMessageSender.OverflowDropReason;   // dropped at the next Service
            return false;
        }
        bool reliable = composed.InlineGamestate;   // a recovery message that carries the unacknowledged gamestate is reliable too (as on the loopback)
        rc.Netchan.OutgoingSequence = sequence;
        if (!endpoint!.SendMessage(slot, rs.Snd.Tx.Buffer.AsSpan(0, composed.Raw), reliable))
        {
            ++rs.SendFailures;
            snapshot?.NotSent();
            return false;
        }
        if (rc.Netchan.UnsentFragments)
        {
            if (reliable)
            {
                TransmitRound(rc);
                rs.NextFragmentRound = Now + 50;
            }
            else
                for (int guard = 0; rc.Netchan.UnsentFragments && guard < T6Netchan.MaxFragments + 2; ++guard)
                    if (!rc.Netchan.TransmitNextFragment()) break;
        }
        rs.Snd.Sent(sequence);
        ++rs.MessagesSent;
        rs.RawBytes += composed.Raw;
        if (snapshot is not null && !composed.SnapshotDropped)
        {
            ++rs.SnapshotsSent;
            int deltaNum = rs.Snd.Tx.LastDeltaNum;
            if (deltaNum == 0) ++rs.FullSnapshots;
            rs.DeltaSum += deltaNum;
            rs.CoreBits += rs.Snd.Tx.SectionEnds[6];                                       // header .. svc_EOF
            rs.ExtensionBits += rs.Snd.Tx.SectionEnds[7] - rs.Snd.Tx.SectionEnds[6];       // the NOT RETAIL extension block (poses, presentation, missiles)
        }
        return true;
    }
}
