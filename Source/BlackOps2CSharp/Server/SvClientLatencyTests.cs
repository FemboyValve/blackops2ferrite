using System.Text.Json;

namespace T6.Game;

internal static class SvClientLatencyTests
{
    [HudSuite("client-latency")]
    static void OriginalReducer(T6HudRig rig)
    {
        string? file = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string candidate = Path.Combine(directory, "Tests", "LaneHOracle", "Data", "client_latency.json");
            if (File.Exists(candidate)) { file = candidate; break; }
        }
        using var data = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("Original client latency transactions")));
        foreach (var input in data.RootElement.GetProperty("Cases").EnumerateArray())
        {
            string name = input.GetProperty("Name").GetString()!;
            var latency = new T6ClientLatency();
            int[] before = input.GetProperty("Before").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            latency.Ping = before[0]; latency.Minimum = before[1]; latency.Maximum = before[2]; latency.Unacknowledged = before[3];
            int index = 0;
            foreach (var frame in input.GetProperty("Frames").EnumerateArray())
                latency.Frames[index++] = new T6ClientLatency.Frame { Sent = frame.GetProperty("Sent").GetInt32(), Acked = frame.GetProperty("Acked").GetInt32() };
            var retained = latency.Frames.ToArray();
            int slot = input.GetProperty("Slot").GetInt32();
            latency.Calculate(input.GetProperty("State").GetInt32(), input.GetProperty("HasEntity").GetBoolean(), input.GetProperty("AddressType").GetInt32(), latency.Frames[slot].Sent);
            int[] after = input.GetProperty("After").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            rig.Check(latency.Ping == after[0] && latency.Minimum == after[1] && latency.Maximum == after[2] && latency.Unacknowledged == after[3], $"{name}: complete paired reducer state");
            rig.Check(latency.Frames.SequenceEqual(retained), $"{name}: all source frame timestamps retained");
        }
    }

    [HudSuite("client-latency")]
    static void TransportReceiptOwner(T6HudRig rig)
    {
        var latency = new T6ClientLatency();
        var transport = new LoopbackSnapshotTransport();
        var delivery = new T6ClientDelivery(new T6UserCmdBuilder(), 0, () => null)
        { AcceptSnapshot = _ => new T6PlayerState() };
        int gamestate = latency.Sent(100);
        transport.SendGamestate(0, [], 0, gamestate, new T6ClientFieldLayout(0x13579bdf, 4));
        rig.Check(delivery.MessageAcknowledgment == 0 && latency.Frames[gamestate & 15].Acked == -1, "queueing packet does not forge server ACK");
        delivery.Deliver(transport);
        rig.Check(delivery.MessageAcknowledgment == gamestate && latency.Frames[gamestate & 15].Acked == -1, "client parse retains receipt without server ACK side effect");
        latency.Acknowledge(delivery.MessageAcknowledgment, 183);
        rig.Check(latency.Frames[gamestate & 15].Acked == 183, "next client packet returns actual successfully parsed message");
        int snapshot = latency.Sent(200);
        transport.SendSnapshot(0, new ServerSnapshot { TransportSequence = snapshot, PlayerState = [], MatchState = [], ClientStates = [] });
        delivery.Deliver(transport);
        rig.Check(delivery.MessageAcknowledgment == snapshot && latency.Frames[snapshot & 15].Acked == -1, "snapshot receipt has independent current transport sequence");
        delivery.Reset();
        rig.Check(delivery.MessageAcknowledgment == 0, "client connection reset discards retained ACK authority");
        var rejecting = new T6ClientDelivery(new T6UserCmdBuilder(), 0, () => null)
        { AcceptSnapshot = _ => throw new InvalidDataException("explicit rejected packet fixture") };
        transport.SendSnapshot(0, new ServerSnapshot { TransportSequence = snapshot, PlayerState = [], MatchState = [], ClientStates = [] });
        try { rejecting.Deliver(transport); } catch (InvalidDataException) { }
        rig.Check(rejecting.MessageAcknowledgment == 0, "failed client parse never acknowledges rejected packet");
    }

    [HudSuite("client-latency")]
    static void RealAcknowledgmentLifetime(T6HudRig rig)
    {
        var latency = new T6ClientLatency();
        int sent = latency.Sent(100);
        rig.Check(latency.Frames[sent & 15].Acked == -1, "send leaves real receipt unacknowledged");
        rig.Check(latency.Acknowledge(sent, 183), "client's returned receipt acknowledges transmitted message");
        latency.Calculate(5, true, 0, latency.Frames[0].Sent);
        rig.Check(latency.Ping == 83, "actual send/ACK clock difference supplies latency");
        rig.Check(latency.Acknowledge(sent, 240) && latency.Frames[sent & 15].Acked == 183, "duplicate ACK retains first positive timestamp");
        rig.Check(!latency.Acknowledge(sent + 1, 300), "unsent ACK is rejected");
        for (int i = 0; i < 16; ++i) latency.Sent(200 + i);
        rig.Check(!latency.Acknowledge(sent, 400), "overwritten packet ring rejects stale ACK");
        latency.Reset();
        rig.Check(latency.OutgoingSequence == 1 && latency.LastAcknowledgedSequence == 0 && latency.Frames.All(f => f.Sent == 0 && f.Acked == 0), "new connection clears all old timestamps and message sequence");
        latency.Calculate(5, true, 0, 0);
        rig.Check(latency.Ping == 0, "source local zero exists only when no positive ACK samples exist");
        latency.Calculate(5, true, 3, 0);
        rig.Check(latency.Ping == 999, "receiverless remote/test client has source unavailable latency");
        latency.Calculate(5, true, 3, null);
        rig.Check(latency.Unacknowledged is null && latency.Ping == 999, "unported out-of-ring telemetry is explicit without inventing ping");
    }
}
