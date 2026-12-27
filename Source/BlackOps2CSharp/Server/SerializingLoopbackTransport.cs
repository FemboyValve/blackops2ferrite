using System.Diagnostics;
using System.Globalization;

namespace T6.Game;

// ============================================================================
// The loopback transport that sends BYTES, over the retail netchan (G1b + task A3). Every send is one retail server->client message:
//
//   header long (SV_BeginClientSnapshot 006984c0: client_t.lastClientCommand)
//   [svc_gamestate section while the client has not acknowledged the gamestate]           NOT RETAIL placement, see below
//   svc_serverCommand x N: EVERY command from client_t.reliableAcknowledge + 1 to client_t.reliableSequence
//       (SV_UpdateServerCommandsToClient 00697cf0; the 128-entry ring, MAX_RELIABLE_COMMANDS)
//   svc_snapshot ... svc_EOF                                                              (SV_WriteSnapshotToClient 0069be60)
//
// The message is Huffman-packed after its first 4 bytes (SV_SendMessageToClient 00698340), handed to Netchan_Transmit (T6Netchan, fragments
// of 1232) and travels a T6InProcessDatagramPair per client; with T6_NET_CONDITION=loss%,lagms,jitterms,dup%,reorder% (or the
// constructor's conditions) the server end is a T6ConditionedDatagram. The client end is CL_PacketEvent: Netchan_Process, the Huffman
// pass undone (UnpackMessage), then CL_ParseServerMessage 004e7fe0 (T6WireReceiver.ParseMessage) into the receiver structures the
// cgame feed reads (Gamestate / ServerCommand / Snapshot records), so everything downstream of TryReceive is unchanged.
//
// Receiving is lazy: the datagrams wait in the pair until the client drains them (TryReceive = CL_ReadPackets), and each decoded
// snapshot lives in the receiver's 32-entry ring until its slot comes round again; one snapshot is decoded at a time and the client
// (T6ClientConnection.OwnSnapshot) copies it, so the ring is never read after it is refilled. Without conditions the path is lossless:
// nothing is resent, held back or dropped, and the gamestate message carries the commands flushed behind it (FlushCommands).
//
// ACKS: the client acknowledges (IT6ClientAckSink.ClientAcknowledged <- IT6ClientLink.CL_WritePacketAcknowledge) the newest message it
// parsed and the newest server command it holds. The ack moves the delta base (client_t.deltaMessage), the command window
// (client_t.reliableAcknowledge) and ends the gamestate resend (client_t.gamestateMessageNum < messageAcknowledge). Task A4's clc
// parser / A6's remote link call the same method with the numbers of the parsed packet: that is the seam.
//
// NOT RETAIL:
//  * The gamestate is resent INSIDE every message until acknowledged, placed BEFORE the server commands. Retail resends it on demand
//    when the next client packet shows a stale serverId (SV_ExecuteClientMessage 0068b5a0: "dropped gamestate, resending") and numbers
//    the commands in front of it into clc.serverCommandSequence; the port's gamestate carries the sequence of the commands queued BEFORE
//    it and the later commands follow it, so the gamestate must be processed first. The receiver processes each gamestate id once.
//  * A message that carries a gamestate is sent with reliable fragments (retail: SV_SendMessageToClient(msg, client, reliable=true) for
//    the gamestate); it is serviced from SendSnapshot / TryReceive (the server frame's TransmitNextFragment loop) every 50 ms until the
//    client acknowledged every fragment. While it is unfinished no snapshot is sent (SV_SendClientMessages 0069c8e0 sends the next
//    fragment instead of building a snapshot).
//  * The netchan sequence of a message is the server's message number (T6ClientLatency.OutgoingSequence): the port keeps that counter
//    apart from the netchan's, so the transport sets OutgoingSequence from it before each Transmit (retail has one counter).
//  * A reliable command ring overflow (retail: SV_DropClient EXE_SERVERCOMMANDOVERFLOW) drops the oldest unacknowledged commands and
//    counts them; the transport cannot drop a client.
//  * The header long is client_t.lastClientCommand, which the listen host does not have (client commands are direct calls): 0 unless
//    SetLastClientCommand is fed (task A4).
//  * No SV_AdjustRateForClient rate limiting, no packetBackup / demo recording, no empty message to a CS_PRIMED client.
// ============================================================================

internal sealed class SerializingLoopbackTransport : LoopbackSnapshotTransport, IT6ClientAckSink
{
    /// <summary>MAX_RELIABLE_COMMANDS.</summary>
    internal const int MaxReliableCommands = T6ServerMessageSender.MaxReliableCommands;
    /// <summary>Snapshots one drain decodes at most: unlimited, the client copies ring snapshots (T6ClientConnection.OwnSnapshot).</summary>
    internal const int MaxDecodePerDrain = int.MaxValue;

    readonly Channel?[] channels = new Channel?[T6GameMemory.MAX_CLIENTS];
    readonly T6NetConditions? conditions;
    readonly Func<long>? clock;
    readonly int seed;

    /// <summary>(slot, message number) -> true to lose that acknowledgement (tests, conditioning harnesses).</summary>
    public Func<int, int, bool>? LoseAck { get; set; }

    /// <summary>Where SV_EndClientSnapshot's overflow warnings go.</summary>
    public Action<string> Warn { get; set; } = Console.Error.WriteLine;

    /// <summary>The last wire size (Huffman-compressed bytes) of a snapshot, for tests.</summary>
    public int LastWireBytes { get; private set; }

    /// <summary>The conditions of the server end (null: a clean path).</summary>
    public T6NetConditions? Conditions => conditions;

    /// <summary>A transport conditioned by T6_NET_CONDITION (none when unset).</summary>
    public SerializingLoopbackTransport() : this(ConditionsFromEnvironment(), null, 20241202)
    {
    }

    /// <param name="conditions">Loss, lag, jitter, duplication and reordering of the server->client path (null or all zero: clean).</param>
    /// <param name="clock">Milliseconds for the conditioner and the fragment resend pacing; null = the machine clock.</param>
    public SerializingLoopbackTransport(T6NetConditions? conditions, Func<long>? clock = null, int seed = 20241202)
    {
        this.conditions = IsClean(conditions) ? null : conditions;
        this.clock = clock;
        this.seed = seed;
    }

    static bool IsClean(T6NetConditions? c) =>
        c is null || (c.LossPercent <= 0 && c.LagMs <= 0 && c.JitterMs <= 0 && c.DuplicatePercent <= 0 && c.ReorderPercent <= 0);

    static T6NetConditions? ConditionsFromEnvironment() => ParseConditions(Environment.GetEnvironmentVariable("T6_NET_CONDITION"));

    /// <summary>"loss%,lagms,jitterms,dup%,reorder%" (a prefix of the five is fine; empty = clean).</summary>
    public static T6NetConditions? ParseConditions(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length > 5) throw new ArgumentException("net condition: at most 5 values (loss%,lagms,jitterms,dup%,reorder%): " + text);
        var values = new double[5];
        for (int i = 0; i < parts.Length; ++i)
            if (parts[i].Length != 0 && !double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                throw new ArgumentException("net condition: '" + parts[i] + "' is not a number (loss%,lagms,jitterms,dup%,reorder%)");
        return new T6NetConditions { LossPercent = values[0], LagMs = values[1], JitterMs = values[2], DuplicatePercent = values[3], ReorderPercent = values[4] };
    }

    long Now => clock is not null ? clock() : Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    Channel Get(int slot)
    {
        if ((uint)slot >= (uint)channels.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        return channels[slot] ??= new Channel(this, slot);
    }

    /// <summary>The per-client state (tests and the comparator read counters from it).</summary>
    internal Channel ChannelOf(int slot) => Get(slot);

    /// <summary>The sender state of a client (tests inspect the ack and deltaNum).</summary>
    internal T6WireSender Sender(int slot) => Get(slot).Tx;

    /// <summary>What an honest client would acknowledge now: the newest message it parsed and the newest command it holds.</summary>
    public T6ClientAck ClientAckOf(int slot) => channels[slot] is { } ch ? new T6ClientAck(ch.LastParsed, ch.Rx.CommandSequence) : default;

    /// <summary>client_t.lastClientCommand for the header long (task A4 feeds it from the parsed uplink).</summary>
    public void SetLastClientCommand(int slot, int number) => Get(slot).LastClientCommand = number;

    int Queued(int slot) => base.Pending(slot);

    void DeliverTo(int slot, Message message) => Deliver(slot, message);

    // ------------------------------------------------------------------ ISnapshotTransport (the server's calls)

    public override void SendGamestate(int slot, IReadOnlyList<string> configstrings, int serverCommandSequence,
        int transportSequence, T6ClientFieldLayout clientFields)
    {
        Channel ch = Get(slot);
        ch.FlushPending();                      // an earlier gamestate not sent yet goes out first, with the commands queued for it
        if (!ch.Connected || transportSequence <= ch.LastSequence)
            ch.ResetChannels();                 // the first use, or the numbering restarted: a new connection
        else
            ch.AbandonUnsent();                 // a new gamestate supersedes a message still in fragments
        ch.NewGamestate(configstrings, serverCommandSequence, transportSequence, clientFields);
        // The message waits for the commands SV_SendClientGameState flushes right behind it (FlushCommands) so that, as before the netchan,
        // the client holds gamestate THEN those commands before its next frame; the commands travel in the same message, after the gamestate.
        ch.PendingGamestate = true;
        ch.PendingId = transportSequence;
        ++T6SnapshotWire.Stats.Gamestates;
    }

    /// <summary>SV_SendClientGameState's SV_UpdateServerCommandsToClient moment: the queued commands and a gamestate waiting for them go out now.</summary>
    public void FlushCommands(int slot) => channels[slot]?.FlushPending();
    public override int SnapshotOverflowStreak(int slot) => channels[slot]?.Snd.SnapshotOverflowStreak ?? 0;
    public override int SnapshotLaneRoom(int slot) => channels[slot]?.Snd.LaneRoom ?? -1;

    // SV_SendServerCommand 00691860 / SV_AddServerCommand: the command joins client_t.reliableCommandInfo; it travels with the next message.
    public override void SendServerCommand(int slot, string text)
    {
        Get(slot).AddReliableCommand(text);
        ++T6SnapshotWire.Stats.ServerCommands;
    }

    public override void SendSnapshot(int slot, ServerSnapshot snapshot)
    {
        Channel ch = Get(slot);
        ch.FlushPending();
        if (!ch.Connected || snapshot.TransportSequence <= ch.LastSequence)
            ch.ResetChannels();                 // numbering restarted without a gamestate (the sender starts a full snapshot)
        ch.Send(snapshot, snapshot.TransportSequence);
    }

    // ------------------------------------------------------------------ IT6ClientAckSink (the seam)

    public void ClientAcknowledged(int slot, in T6ClientAck ack)
    {
        if (channels[slot] is not { } ch) return;
        if (LoseAck is { } lose && lose(slot, ack.MessageAcknowledge)) return;
        ch.Acknowledge(ack);
    }

    // ------------------------------------------------------------------ the client's side (CL_ReadPackets)

    public override bool TryReceive(int slot, out Message? message)
    {
        Channel? ch = channels[slot];
        ch?.Poll();
        if (base.TryReceive(slot, out message)) return true;
        ch?.EndDrain();
        return false;
    }

    public override int Pending(int slot)
    {
        channels[slot]?.Poll();
        return base.Pending(slot);
    }

    /// <summary>One client's connection: the datagram pair, both netchan ends, the sender / receiver state and the reliable command ring.</summary>
    internal sealed class Channel : IT6ServerMessageSink
    {
        readonly SerializingLoopbackTransport owner;
        readonly int slot;
        readonly T6InProcessDatagramPair pair = new(1536, T6Netchan.PacketSize);
        readonly IT6Datagram serverEnd;
        internal readonly T6ConditionedDatagram? Conditioned;
        internal readonly T6Netchan ServerChan = new(), ClientChan = new();
        /// <summary>The message builder of this client (shared with the remote transport, Server/T6ServerMessageSender.cs).</summary>
        internal readonly T6ServerMessageSender Snd;
        internal T6WireSender Tx => Snd.Tx;
        internal readonly T6WireReceiver Rx = new();
        readonly byte[] serverOut = new byte[T6Netchan.MaxTransmit], clientIn = new byte[T6Netchan.MaxTransmit];
        readonly byte[] wire = new byte[T6SnapshotWire.MaxMessage + 8];
        readonly byte[] unpacked = new byte[T6SnapshotWire.MaxMessage + 32];
        readonly byte[] datagram = new byte[2048];
        readonly T6NetMessage rxMsg = new(T6Netchan.MaxTransmit + 8), srvMsg = new(2048);
        readonly byte[] ownAngles = new byte[T6SnapshotWire.PacketBackup * 12];
        readonly bool[] hasAngles = new bool[T6SnapshotWire.PacketBackup];
        readonly Snapshot?[] snapshotMessages = new Snapshot?[T6SnapshotWire.PacketBackup];

        // server side (the builder's state, forwarded)
        internal bool Connected => Snd.Connected;
        internal bool PendingGamestate { get => Snd.PendingGamestate; set => Snd.PendingGamestate = value; }
        internal int PendingId { get => Snd.PendingId; set => Snd.PendingId = value; }
        internal int LastSequence => Snd.LastSequence;
        internal int LastClientCommand { get => Snd.LastClientCommand; set => Snd.LastClientCommand = value; }
        internal bool HasGamestate => Snd.HasGamestate;
        internal bool GamestateAcknowledged => Snd.GamestateAcknowledged;
        internal int GamestatesInlined => Snd.GamestatesInlined;
        internal int ReliableOverflows => Snd.ReliableOverflows;
        long nextFragmentRound;

        // client side
        internal int LastParsed;
        int drainBudget, snapshotsParsed;

        // counters (tests / the comparator)
        internal int SnapshotsHeldBack, DecodeFailures, BadMessages, DatagramsRefused;

        internal Channel(SerializingLoopbackTransport owner, int slot)
        {
            this.owner = owner;
            this.slot = slot;
            Snd = new T6ServerMessageSender { GrowRing = owner.conditions is null };
            if (owner.conditions is not null)
            {
                Conditioned = new T6ConditionedDatagram(pair.A, owner.seed + slot, owner.conditions, owner.clock);
                serverEnd = Conditioned;
            }
            else
                serverEnd = pair.A;
            ResetChannels();
        }

        /// <summary>Netchan_Setup on both ends (SV_DirectConnect / CL_Connect) and the receiver's session.</summary>
        internal void ResetChannels()
        {
            while (pair.B.TryReceive(datagram, out _, out _)) { }
            while (pair.A.TryReceive(datagram, out _, out _)) { }
            ServerChan.Setup(T6NetSrc.Server, serverEnd, pair.B.LocalAddress, slot + 1, serverOut, [0]);
            ClientChan.Setup(T6NetSrc.Client1, pair.B, pair.A.LocalAddress, slot + 1, [0], clientIn);
            Rx.ResetSession();
            Snd.StartConnection();
            LastParsed = 0;
        }

        internal void FlushPending()
        {
            if (!PendingGamestate) return;
            PendingGamestate = false;
            Send(null, PendingId);
        }

        internal void AbandonUnsent()
        {
            ServerChan.UnsentFragments = false;
            ServerChan.ReliableFragments = false;
        }

        internal void NewGamestate(IReadOnlyList<string> configstrings, int serverCommandSequence, int id, T6ClientFieldLayout layout) =>
            Snd.NewGamestate(configstrings, serverCommandSequence, id, layout);

        internal void AddReliableCommand(string text) => Snd.AddReliableCommand(text);

        internal void Acknowledge(in T6ClientAck ack) => Snd.Acknowledge(ack);

        // ------------------------------------------------------------ server -> client

        /// <summary>SV_SendClientSnapshot / SV_SendClientGameState: one message, packed, through the netchan. False when a snapshot was held back.</summary>
        internal bool Send(ServerSnapshot? snapshot, int sequence)
        {
            ServiceServer();
            if (ServerChan.UnsentFragments)
            {
                // SV_SendClientMessages 0069c8e0: a client with unsent fragments gets the next fragment, not a new snapshot
                ++SnapshotsHeldBack;
                ++T6SnapshotWire.Stats.Dropped;
                snapshot?.NotSent();
                return false;
            }
            if (snapshot is not null)
            {
                int at = (sequence & T6SnapshotWire.PacketBackupMask);
                snapshot.PlayerState.AsSpan(GL.playerState_s.viewangles, 12).CopyTo(ownAngles.AsSpan(at * 12, 12));
                hasAngles[at] = true;   // NOT RETAIL stand-in for the client's own usercmd angles (see T6WireReceiver.OwnViewAngles)
            }
            T6ServerMessageSender.Composed composed = Snd.Compose(snapshot);
            if (composed.SnapshotDropped || composed.Overflowed)
                owner.Warn($"WARNING: msg overflowed for client {slot}, trying to recover ({Snd.Tx.DescribeSizes()})");
            // The in-process transport cannot drop its client: the unrecoverable overflow stays an error.
            if (composed.Overflowed)
                throw new InvalidOperationException($"WARNING: client disconnected for msg overflow: client {slot} ({T6ServerMessageSender.OverflowDropReason})");
            // A clean path (no conditions) cannot lose a datagram: fragments go out once, unreliably, and nothing is ever held back.
            bool reliable = composed.InlineGamestate && owner.conditions is not null;
            int packed = T6Netchan.PackMessage(Snd.Tx.Buffer.AsSpan(0, composed.Raw), wire);        // SV_SendMessageToClient 00698340
            ServerChan.OutgoingSequence = sequence;
            ServerChan.Transmit(wire.AsSpan(0, packed), reliable);      // SV_Netchan_Transmit 00697940
            if (ServerChan.UnsentFragments)
            {
                if (reliable)
                {
                    TransmitRound();
                    nextFragmentRound = owner.Now + 50;
                }
                else
                    for (int guard = 0; ServerChan.UnsentFragments && guard < T6Netchan.MaxFragments + 2; ++guard)
                        if (!ServerChan.TransmitNextFragment()) break;
            }
            Snd.Sent(sequence);
            if (snapshot is null && owner.conditions is null) Snd.GamestateAcknowledged = true;   // a clean path loses nothing: no resend
            owner.LastWireBytes = packed;
            if (snapshot is not null && !composed.SnapshotDropped)
                Snd.RecordStats(composed, packed);
            return !composed.SnapshotDropped;
        }

        void TransmitRound()
        {
            int round = ServerChan.LowestSendCount;
            for (int guard = 0; guard < 2 * T6Netchan.MaxFragments + 2 && ServerChan.UnsentFragments && ServerChan.LowestSendCount == round; ++guard)
                if (!ServerChan.TransmitNextFragment()) break;
        }

        /// <summary>The server frame's share: take the client's fragment acknowledgements, and send the next round of a reliable message.</summary>
        internal void ServiceServer()
        {
            bool received = false;
            while (serverEnd.TryReceive(datagram, out int length, out _))
            {
                datagram.AsSpan(0, length).CopyTo(srvMsg.Data);
                srvMsg.CurSize = length;
                ServerChan.Process(srvMsg);                 // fragment acks; a client packet's body belongs to the uplink codec (task A4)
                received = true;
            }
            if (ServerChan.UnsentFragments && ServerChan.ReliableFragments)
            {
                // SV_SendClientMessages 0069c8e0: a client with unsent fragments gets TransmitNextFragment every server frame (here: a round
                // every 50 ms, and one call as soon as acknowledgements arrive, which finishes the message when every fragment is acked)
                if (owner.Now >= nextFragmentRound)
                {
                    TransmitRound();
                    nextFragmentRound = owner.Now + 50;
                }
                else if (received)
                    ServerChan.TransmitNextFragment();
            }
        }

        // ------------------------------------------------------------ client side

        internal void Poll()
        {
            FlushPending();
            ServiceServer();
            while (owner.Queued(slot) == 0 && drainBudget < MaxDecodePerDrain)
                if (!ReceiveDatagram()) break;
        }

        internal void EndDrain() => drainBudget = 0;

        // CL_PacketEvent 004df960 -> Netchan_Process -> CL_ParseServerMessage 004e7fe0
        bool ReceiveDatagram()
        {
            if (!pair.B.TryReceive(datagram, out int length, out _)) return false;
            datagram.AsSpan(0, length).CopyTo(rxMsg.Data);
            rxMsg.CurSize = length;
            if (!ClientChan.Process(rxMsg)) return true;     // an ack, a partial message, a stale / duplicate / malformed packet
            int sequence = ClientChan.IncomingSequence;
            int raw = T6Netchan.UnpackMessage(rxMsg.Payload, unpacked);
            if (raw < 0)
            {
                ++BadMessages;
                return true;
            }
            long allocBefore = System.GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            int before = snapshotsParsed;
            try
            {
                using (T6Profile.Scope(T6ProfileScopes.NetWireDecode))
                {
                    int at = sequence & T6SnapshotWire.PacketBackupMask;
                    ownAngles.AsSpan(at * 12, 12).CopyTo(Rx.OwnViewAngles);
                    Rx.HasOwnViewAngles = hasAngles[at];
                    Rx.ParseMessage(unpacked, raw, sequence, this);
                }
                if (sequence > LastParsed) LastParsed = sequence;
            }
            catch (InvalidDataException)
            {
                ++DecodeFailures;                            // CL_ParseServerMessage: an illegible message is dropped
            }
            if (snapshotsParsed != before)
                T6SnapshotWire.Stats.RecordDecode(Stopwatch.GetTimestamp() - t0, System.GC.GetAllocatedBytesForCurrentThread() - allocBefore);
            return true;
        }

        void IT6ServerMessageSink.ServerCommand(int sequence, string text) =>
            owner.DeliverTo(slot, new ServerCommand(text));

        void IT6ServerMessageSink.Gamestate(in T6WireGamestate gamestate)
        {
            owner.DeliverTo(slot, new Gamestate(Array.AsReadOnly(gamestate.Configstrings), gamestate.ServerCommandSequence,
                gamestate.TransportSequence, gamestate.ClientFields));
        }

        void IT6ServerMessageSink.Snapshot(ServerSnapshot snapshot)
        {
            ++snapshotsParsed;
            ++drainBudget;
            int at = snapshot.TransportSequence & T6SnapshotWire.PacketBackupMask;
            Snapshot? message = snapshotMessages[at];
            if (message is null || !ReferenceEquals(message.Value, snapshot))
                snapshotMessages[at] = message = new Snapshot(snapshot);
            owner.DeliverTo(slot, message);
        }
    }
}
