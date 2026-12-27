namespace T6.Game;

// ============================================================================
// `server <install> [map] --fake-client --real-frames --frames N --compare-transports [--net-condition=loss%,lagms,jitterms,dup%,reorder%]`
// (T6ServerHeadless): the equality harness of the serializing loopback. Every message the server sends goes to BOTH transports: the
// record loopback (what the existing receivers and goldens read, unchanged) and a SerializingLoopbackTransport (the retail message
// layout over the netchan, task A3), whose output a perfect in-process client drains and acknowledges after every send. The decoded
// receiver-side state is compared with what the server sent: configstrings, server commands, playerState, matchState, client states,
// entity set (per member under the retail MSG_ValuesAreEqual criterion), actors and every lane extension (bytes).
//
// With a net condition the byte path loses, delays, duplicates and reorders datagrams, so the client sees some snapshots only: what it
// received is compared with the snapshot of the same sequence, and the cgame-visible stream is checked as a whole:
//   * server commands arrive in order, each once, as a prefix of what the server queued (a received snapshot's message carries every
//     command queued before it was built, so the count of commands delivered by then must cover them: nothing is skipped);
//   * a gamestate precedes the first snapshot and is delivered once per send;
//   * a snapshot received is identical to the one sent under the same message number (delta chains survive the loss).
// The conditioner runs on a fake clock (50 ms per snapshot sent) so the run is reproducible and as fast as the game.
// The first difference is reported with the frame it happened at; the run goes on and counts the rest.
// ============================================================================

internal sealed class T6TransportComparator : ISnapshotTransport
{
    sealed class SlotState
    {
        public readonly List<string> Commands = [];
        public int Delivered;
        public bool HasGamestate, GamestateAwaiting;
        public string[] Configstrings = [];
        public int GamestateSequence, GamestateTransport;
        public T6ClientFieldLayout GamestateLayout;
        public int GamestatesSent, GamestatesDelivered;
        public readonly Dictionary<int, (ServerSnapshot Snapshot, int[] Deferred, int Commands)> Sent = [];
        public int LastReceived = -1;
    }

    readonly ISnapshotTransport record;
    readonly SerializingLoopbackTransport wire;
    readonly Action<string> log;
    readonly bool conditioned;
    readonly SlotState?[] slots = new SlotState?[T6GameMemory.MAX_CLIENTS];
    long clockMs;
    int snapshots, messages, differences, received, commandsDelivered;

    public T6WireUnwiredCounts Unwired { get; } = new();
    public string? FirstDifference { get; private set; }
    public int Differences => differences;

    public T6TransportComparator(ISnapshotTransport record, Action<string> log, T6NetConditions? conditions = null)
    {
        this.record = record;
        this.log = log;
        conditions ??= SerializingLoopbackTransport.ParseConditions(Environment.GetEnvironmentVariable("T6_NET_CONDITION"));
        wire = new SerializingLoopbackTransport(conditions, () => clockMs);
        conditioned = wire.Conditions is not null;
        T6SnapshotWire.Stats.Reset();
        if (conditioned)
        {
            T6NetConditions c = wire.Conditions!;
            log($"compare-transports: net condition loss {c.LossPercent}% lag {c.LagMs} ms jitter {c.JitterMs} ms duplicate {c.DuplicatePercent}% reorder {c.ReorderPercent}% (fake clock, 50 ms per snapshot)");
        }
    }

    SlotState State(int slot) => slots[slot] ??= new SlotState();

    void Report(string what)
    {
        ++differences;
        if (FirstDifference is null)
        {
            FirstDifference = $"message {messages} (snapshot {snapshots}): {what}";
            log("COMPARE-TRANSPORTS FIRST DIFFERENCE: " + FirstDifference);
        }
    }

    public void SendGamestate(int slot, IReadOnlyList<string> configstrings, int serverCommandSequence, int transportSequence, T6ClientFieldLayout clientFields)
    {
        record.SendGamestate(slot, configstrings, serverCommandSequence, transportSequence, clientFields);
        SlotState st = State(slot);
        st.Commands.Clear();
        st.Delivered = 0;
        st.Sent.Clear();
        st.LastReceived = -1;
        st.HasGamestate = true;
        st.Configstrings = [.. configstrings.Select(c => c ?? "")];
        st.GamestateSequence = serverCommandSequence;
        st.GamestateTransport = transportSequence;
        st.GamestateLayout = clientFields;
        ++st.GamestatesSent;
        wire.SendGamestate(slot, configstrings, serverCommandSequence, transportSequence, clientFields);
        st.GamestateAwaiting = true;            // the byte path sends it with the commands SV_SendClientGameState flushes next (FlushCommands)
    }

    public void FlushCommands(int slot)
    {
        record.FlushCommands(slot);
        wire.FlushCommands(slot);
        SlotState st = State(slot);
        if (!st.GamestateAwaiting) return;
        st.GamestateAwaiting = false;
        Drain(slot);
        wire.ClientAcknowledged(slot, wire.ClientAckOf(slot));
        if (!conditioned && st.GamestatesDelivered != st.GamestatesSent)
            Report("gamestate did not come out of the byte path");
    }

    public void SendServerCommand(int slot, string text)
    {
        record.SendServerCommand(slot, text);
        State(slot).Commands.Add(text);
        wire.SendServerCommand(slot, text);     // rides with the next message (retail: SV_UpdateServerCommandsToClient), nothing to receive yet
    }

    // the byte path owns the message limit; the record path has none
    public int SnapshotOverflowStreak(int slot) => wire.SnapshotOverflowStreak(slot);
    public int SnapshotLaneRoom(int slot) => wire.SnapshotLaneRoom(slot);

    public void SendSnapshot(int slot, ServerSnapshot snapshot)
    {
        clockMs += 50;
        record.SendSnapshot(slot, snapshot);
        SlotState st = State(slot);
        wire.SendSnapshot(slot, snapshot);
        // the sender's deferral list belongs to THIS snapshot; a delayed message is compared long after the next one was encoded
        st.Sent[snapshot.TransportSequence] = (snapshot, wire.Sender(slot).Deferred.ToArray(), st.Commands.Count);
        st.Sent.Remove(snapshot.TransportSequence - 96);
        ++snapshots;
        int before = received;
        int sequenceBefore = st.LastReceived;
        Drain(slot);
        wire.ClientAcknowledged(slot, wire.ClientAckOf(slot));
        if (!conditioned && (received != before + 1 || st.LastReceived != snapshot.TransportSequence))
            Report($"snapshot {snapshot.TransportSequence} did not come out of the byte path (last received {sequenceBefore} -> {st.LastReceived})");
    }

    /// <summary>The perfect client: take everything the byte path delivers, in order, and check it against what the server sent.</summary>
    void Drain(int slot)
    {
        SlotState st = State(slot);
        for (bool any = true; any;)
        {
            any = false;
            while (wire.TryReceive(slot, out LoopbackSnapshotTransport.Message? m))
            {
                any = true;
                ++messages;
                switch (m)
                {
                    case LoopbackSnapshotTransport.Gamestate g:
                        CheckGamestate(st, g);
                        break;
                    case LoopbackSnapshotTransport.ServerCommand c:
                        ++commandsDelivered;
                        if (st.Delivered >= st.Commands.Count) Report($"server command '{c.Text}' was never sent (or arrived twice)");
                        else if (!string.Equals(st.Commands[st.Delivered], c.Text, StringComparison.Ordinal))
                            Report($"server command {st.Delivered}: sent '{st.Commands[st.Delivered]}', received '{c.Text}'");
                        ++st.Delivered;
                        break;
                    case LoopbackSnapshotTransport.Snapshot s:
                        CheckSnapshot(slot, st, s.Value);
                        break;
                }
            }
        }
    }

    void CheckGamestate(SlotState st, LoopbackSnapshotTransport.Gamestate g)
    {
        ++st.GamestatesDelivered;
        if (!st.HasGamestate || st.GamestatesDelivered > st.GamestatesSent) { Report("a gamestate was delivered that the server did not send (or twice)"); return; }
        if (g.ServerCommandSequence != st.GamestateSequence) Report($"gamestate serverCommandSequence {st.GamestateSequence} != {g.ServerCommandSequence}");
        if (g.TransportSequence != st.GamestateTransport) Report($"gamestate transportSequence {st.GamestateTransport} != {g.TransportSequence}");
        if (g.ClientFields != st.GamestateLayout) Report("gamestate client field layout");
        if (g.Configstrings.Count != st.Configstrings.Length) Report($"configstring table {st.Configstrings.Length} != {g.Configstrings.Count}");
        else
            for (int i = 0; i < st.Configstrings.Length; ++i)
                if (!string.Equals(st.Configstrings[i], g.Configstrings[i], StringComparison.Ordinal))
                {
                    Report($"configstring {i}");
                    break;
                }
    }

    void CheckSnapshot(int slot, SlotState st, ServerSnapshot got)
    {
        ++received;
        if (st.GamestatesDelivered == 0) Report($"snapshot {got.TransportSequence} arrived before any gamestate");
        if (!st.Sent.TryGetValue(got.TransportSequence, out var sent))
        {
            Report($"snapshot {got.TransportSequence} was never sent (or is too old to compare)");
            return;
        }
        if (got.TransportSequence <= st.LastReceived) Report($"snapshot {got.TransportSequence} delivered after {st.LastReceived} (the netchan drops old and duplicate packets)");
        st.LastReceived = Math.Max(st.LastReceived, got.TransportSequence);
        // every command queued before the snapshot was built rides in its message, ahead of it
        if (st.Delivered < sent.Commands)
            Report($"snapshot {got.TransportSequence}: {sent.Commands} commands were queued before it, only {st.Delivered} delivered");
        if (T6SnapshotWire.FirstDifference(sent.Snapshot, got, Unwired, sent.Deferred) is { } difference)
            Report(difference);
    }

    /// <summary>The end-of-run lines: the verdict, the unwired byte counts and the wire statistics.</summary>
    public int Summarize()
    {
        log($"compare-transports: {snapshots} snapshots sent / {received} received, {messages} messages compared, {commandsDelivered} server commands delivered, {differences} differences");
        for (int slot = 0; slot < slots.Length; ++slot)
        {
            if (slots[slot] is not { } st) continue;
            SerializingLoopbackTransport.Channel ch = wire.ChannelOf(slot);
            log($"compare-transports: slot {slot}: gamestates sent {st.GamestatesSent} delivered {st.GamestatesDelivered} (inlined into {ch.GamestatesInlined} snapshot messages), " +
                $"commands queued {st.Commands.Count} delivered {st.Delivered}, netchan sent {ch.ServerChan.PacketsSent} packets + {ch.ServerChan.FragmentsSent} fragments, " +
                $"client dropped {ch.ClientChan.TotalDropped} stale {ch.ClientChan.Stale} malformed {ch.ClientChan.Malformed}, decode failures {ch.DecodeFailures}, snapshots held back {ch.SnapshotsHeldBack}");
            if (ch.Conditioned is { } c)
                log($"compare-transports: slot {slot}: conditioner sent {c.Sent} lost {c.Lost} duplicated {c.Duplicated} delayed {c.Delayed}");
            if (ch.ClientChan.InternalFaults != 0 || ch.ServerChan.InternalFaults != 0)
                Report($"slot {slot}: a netchan bounds check was missed ({ch.ClientChan.InternalFaults + ch.ServerChan.InternalFaults} internal faults)");
        }
        log($"compare-transports: image bytes the wire does not carry (G2 coupling), summed over snapshots: playerState {Unwired.PlayerState}, clientState {Unwired.Client}, entityState {Unwired.Entity}");
        if (T6SnapshotWire.Stats.Summary() is { } summary) log(summary);
        if (snapshots == 0)
        {
            log("compare-transports: FAIL no snapshot was sent (needs --fake-client --real-frames and an active client)");
            return 1;
        }
        if (received == 0)
        {
            log("compare-transports: FAIL no snapshot was received through the byte path");
            return 1;
        }
        return differences == 0 ? 0 : 1;
    }
}
