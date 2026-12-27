using System.Diagnostics;
using System.Net;

namespace T6.Game;

// ============================================================================
// `net-remote <install> [map] [--ticks N] [--baseline]` (task A6): the listen host serves remote clients.
//
// Without an install only the offline checks run (the shared message builder, the default usercmd, the composite datagram). With one, a headless
// server game boots (T6HeadlessServerBoot, the boot `server` uses) and runs the listen loop with the host's own client AND
//   * one fake remote client over an in-process datagram pair (T6FakeRemoteClient: connect, gamestate, menus, movement usercmds),
//   * one over UDP loopback,
// for N 60 Hz ticks of simulated time, then asserts: both remotes get the gamestate and snapshots (no decode failure), the in-process remote's received
// playerState origin moves after it sent movement, the host's own client is unaffected (its snapshots arrive on every server frame, strictly increasing;
// with --baseline the whole run is repeated WITHOUT the remote clients and the host client's delivered snapshot times must be identical), a remote
// client's T6_DIAG_* command is refused, a malformed packet from the UDP client drops only that client (the host, the in-process remote and the
// local client continue).
// ============================================================================

public static class T6RemoteLinkTests
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();

    sealed class Observed
    {
        public readonly List<int> LocalSnapshotTimes = [];
        public int LocalDecodeFailures, ServerFrames;
        public bool LocalSpawned;
        public T6FakeRemoteClient? Inproc, Udp;
        public int InprocSlot = -1, UdpSlot = -1;
        public T6NetServerHost? Host;
        public T6NetServerEndpoint? Endpoint;
        public int InprocSnapshotsAtDrop, UdpSnapshotsAtDrop, DiagRefusedBefore, DiagRefusedAfter;
        public bool UdpDroppedByServer, UdpClientSawEnd, InprocActiveAfterDrop;
        public string? UdpDropReason;
        public int DropsOfOthers;
        public string[] InprocTable = [], UdpTable = [];
        public string[]? ExpectedTable;
        public string FirstTableDifference = "";
        public int ServerConfigstrings;
        public bool ConfigstringsMatch;
        public bool InprocGamestateAcked;
        public int RemoteFaults, EndpointFaults;
        public bool Failed;
        public string? Exception;
    }

    // ------------------------------------------------------------------ offline checks

    sealed class RecordingSink : IT6ServerMessageSink
    {
        public readonly List<string> Commands = [];
        public int Gamestates, Snapshots;
        public int GamestateId = -1;
        public void ServerCommand(int sequence, string text) => Commands.Add(sequence + ":" + text);
        public void Gamestate(in T6WireGamestate gamestate)
        {
            ++Gamestates;
            GamestateId = gamestate.TransportSequence;
        }
        public void Snapshot(ServerSnapshot snapshot) => ++Snapshots;
    }

    static void SenderChecks(T6MsgDeltaTests.Rig rig)
    {
        var layout = new T6ClientFieldLayout(0x1234u, 7u);
        var sender = new T6ServerMessageSender { GrowRing = false };
        sender.StartConnection();
        rig.Check(sender.Connected && !sender.HasGamestate, "sender: a started connection holds no gamestate");
        sender.NewGamestate(["", "one", "", "9"], 0, 5, layout);
        sender.AddReliableCommand("a 1");
        sender.AddReliableCommand("b 2");
        sender.LastClientCommand = 11;
        T6ServerMessageSender.Composed first = sender.Compose(null);
        rig.Check(first.InlineGamestate && first.Raw > 4, "sender: a command message carries the gamestate until it is acknowledged");
        var rx = new T6WireReceiver();
        var sink = new RecordingSink();
        int header = rx.ParseMessage(sender.Tx.Buffer, first.Raw, 1, sink);
        rig.Check(header == 11 && sink.Gamestates == 1 && sink.GamestateId == 5 && sink.Commands.SequenceEqual(new[] { "1:a 1", "2:b 2" }),
            $"sender: the message parses as header {header}, gamestate {sink.Gamestates} (id {sink.GamestateId}), commands [{string.Join(",", sink.Commands)}]");
        rig.Check(sender.CommandText(2) == "b 2" && sender.CommandText(1) == "a 1", "sender: CommandText is the usercmd key's source");
        sender.Sent(1);
        sender.Acknowledge(new T6ClientAck(1, 1));
        rig.Check(!sender.GamestateAcknowledged, "sender: a message older than the gamestate does not acknowledge it");
        sender.Acknowledge(new T6ClientAck(5, 2));
        rig.Check(sender.GamestateAcknowledged && sender.ReliableAcknowledge == 2, "sender: the acknowledgement ends the gamestate resend and moves the command window");
        T6ServerMessageSender.Composed second = sender.Compose(null);
        var sink2 = new RecordingSink();
        rx.ParseMessage(sender.Tx.Buffer, second.Raw, 2, sink2);
        // a message without a snapshot (the gamestate message itself) always carries the gamestate; the resend inside SNAPSHOT messages stops at the ack
        rig.Check(second.InlineGamestate && sink2.Commands.Count == 0, "sender: acknowledged commands are not sent again");

        // the 128 entry ring: a client that never acknowledges loses the oldest commands (retail drops it: EXE_SERVERCOMMANDOVERFLOW)
        var ring = new T6ServerMessageSender { GrowRing = false };
        ring.StartConnection();
        ring.NewGamestate(["", ""], 0, 1, layout);
        for (int i = 1; i <= 130; ++i)
            ring.AddReliableCommand("c" + i);
        rig.Check(ring.ReliableOverflows == 2 && ring.ReliableSequence == 130 && ring.CommandText(130) == "c130", $"sender: a wrapped ring counts its overflow ({ring.ReliableOverflows})");
        var grow = new T6ServerMessageSender { GrowRing = true };
        grow.StartConnection();
        grow.NewGamestate(["", ""], 0, 1, layout);
        for (int i = 1; i <= 300; ++i)
            grow.AddReliableCommand("g" + i);
        rig.Check(grow.ReliableOverflows == 0 && grow.CommandText(1) == "g1" && grow.CommandText(300) == "g300", "sender: a clean in-process ring grows instead of wrapping");
    }

    static void DefaultChecks(T6MsgDeltaTests.Rig rig)
    {
        var ps = new byte[GL.playerState_s.Size];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), 0x1234);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.offHandWeapon), 0x56);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.eFlags), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), 4);
        var a = new byte[T6UsercmdWire.Size];
        var b = new byte[T6UsercmdWire.Size];
        T6RemoteUplinkDefaults.Fill(T6RemoteUplinkDefaults.FromPlayerState(ps), a);
        T6RemoteUplinkDefaults.Fill(T6RemoteUplinkDefaults.FromPlayerState(ps.AsSpan().ToArray()), b);
        rig.Check(a.AsSpan().SequenceEqual(b), "default usercmd: the same player state gives the same bytes on both ends");
        rig.Check(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(GL.usercmd_s.weapon)) == 0x34, "default usercmd: the weapon index");
        rig.Check((System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(GL.usercmd_s.button_bits)) & 0x800000) != 0, "default usercmd: the prone button");
        rig.Check(T6RemoteUplinkDefaults.FromPlayerState(new byte[8]).Weapon == 0, "default usercmd: a short image gives the zero default");
    }

    static void CompositeChecks(T6MsgDeltaTests.Rig rig)
    {
        var pair = new T6InProcessDatagramPair();
        using T6UdpDatagram udp = T6UdpDatagram.BindLoopback(0);
        using T6UdpDatagram peer = T6UdpDatagram.BindLoopback(0);
        var composite = new T6CompositeDatagram((T6NetAddressKind.InProcess, pair.A), (T6NetAddressKind.Udp, udp));
        var buffer = new byte[256];
        rig.Check(composite.Send(pair.B.LocalAddress, [1, 2, 3]) && pair.B.TryReceive(buffer, out int n, out _) && n == 3, "composite: an in-process destination goes to the pair");
        T6NetAddress udpPeer = T6NetAddress.Udp(IPAddress.Loopback, peer.LocalAddress.Port);
        rig.Check(composite.Send(udpPeer, [4, 5]), "composite: a UDP destination goes to the socket");
        int got = 0;
        for (int i = 0; i < 200 && got == 0; ++i)
        {
            if (peer.TryReceive(buffer, out int len, out _))
                got = len;
            else
                Thread.Sleep(1);
        }
        rig.Check(got == 2, "composite: the UDP peer received it");
        rig.Check(!composite.Send(T6NetAddress.Platform(new byte[64], 1), [1]), "composite: an address kind without a part is not sent");
        pair.B.Send(pair.A.LocalAddress, [9, 9, 9, 9]);
        bool recv = composite.TryReceive(buffer, out int rl, out T6NetAddress from);
        rig.Check(recv && rl == 4 && from.Kind == T6NetAddressKind.InProcess, "composite: a receive drains the in-process part");
    }

    // ------------------------------------------------------------------ the session

    static void Session(string install, string map, int ticks, bool withRemote, Observed o, Action<string> log)
    {
        const double Dt = 1.0 / 60.0;
        string? previousDiag = Environment.GetEnvironmentVariable(T6ServerGame.KillstreakGrantSwitch);
        Environment.SetEnvironmentVariable(T6ServerGame.KillstreakGrantSwitch, "1");   // armed: the host's own link would run the command, a remote link must refuse it
        try
        {
            using var boot = T6HeadlessServerBoot.Boot(install, map, line => log("  " + line));
            using (boot.Enter())
            {
                T6ServerGame game = boot.Game;
                using var server = new T6ListenServer(game, new ServerPmoveWorld(game), () => game.LevelCollision.ClipMapBlob);
                T6ClientConnection listen = server.Client;
                T6AnimScriptFactory.Attach(listen.Prediction.Host, game.Database, game.WeaponRegistry, game.WeaponDefs);

                T6InProcessDatagramPair? pair = null;
                T6UdpDatagram? udpServer = null, udpClientSocket = null;
                int simMs = 1000;
                try
                {
                    if (withRemote)
                    {
                        pair = new T6InProcessDatagramPair();
                        udpServer = T6UdpDatagram.BindLoopback(0);
                        udpClientSocket = T6UdpDatagram.BindLoopback(0);
                        var composite = new T6CompositeDatagram((T6NetAddressKind.InProcess, pair.A), (T6NetAddressKind.Udp, udpServer));
                        o.Endpoint = server.EnableNetwork(composite, new T6SvNetConfig { ChallengeSeed = 20241203 });
                        o.Host = server.NetworkHost;
                        o.Inproc = new T6FakeRemoteClient(pair.B, pair.A.LocalAddress, () => simMs, 1001, 0x0110000100000101UL, "RemoteA");
                        o.Udp = new T6FakeRemoteClient(udpClientSocket, T6NetAddress.Udp(IPAddress.Loopback, udpServer.LocalAddress.Port), () => simMs, 1002, 0x0110000100000102UL, "RemoteB");
                    }
                    listen.ConnectLocalClient(@"\name\Tester\cg_predictItems\1");
                    int play = 0, lastLocal = int.MinValue, diagTick = ticks / 2, dropTick = ticks * 3 / 4;
                    bool diagSent = false, dropSent = false;
                    for (int tick = 0; tick < ticks; ++tick)
                    {
                        simMs = 1000 + (int)(tick * 1000.0 / 60.0);
                        boot.RealTime = simMs;
                        if (withRemote)
                        {
                            if (tick == 5)
                            {
                                o.Inproc!.Connect();
                                o.Udp!.Connect();
                            }
                            if (tick >= 5)
                            {
                                o.Inproc!.Frame();
                                o.Udp!.Frame();
                            }
                            if (o.InprocSlot < 0 || o.UdpSlot < 0)
                                FindSlots(o);
                        }
                        if (tick == 20)
                            game.SendMenuResponse(listen.LocalClient, "team_marinesopfor", "autoassign");
                        if (tick == 40)
                            game.SendMenuResponse(listen.LocalClient, "changeclass", "class_smg");
                        bool playing = game.Facts(listen.LocalClient).SessionState == 0;
                        if (playing) ++play;
                        server.Step(Dt, playing ? T6ServerFlowRig.ListenInput(play) : default);
                        if (listen.LastSnapshot is { } snap && snap.ServerTime != lastLocal)
                        {
                            lastLocal = snap.ServerTime;
                            o.LocalSnapshotTimes.Add(snap.ServerTime);
                        }
                        // The table the server built when the remote's gamestate arrived: the server's configstrings keep changing during the
                        // run (flagged dvars, the match), so the end of the session is the wrong moment to compare against.
                        if (withRemote && o.ExpectedTable is null && o.Inproc!.Link.GamestatesReceived >= 1)
                            o.ExpectedTable = game.SV_BuildGamestateConfigstrings();
                        if (withRemote && o.Host is { } host)
                        {
                            if (!diagSent && tick >= diagTick && o.Inproc!.Link.InGame)
                            {
                                diagSent = true;
                                o.DiagRefusedBefore = host.DiagnosticsRefused;
                                o.Inproc.Link.CL_AddReliableCommand(0, ["t6diag_givekillstreak", "autoturret_mp"]);
                                o.Inproc.Link.SendPacket();
                            }
                            if (!dropSent && tick >= dropTick && o.Udp!.Link.InGame && o.UdpSlot >= 0)
                            {
                                dropSent = true;
                                o.DiagRefusedAfter = host.DiagnosticsRefused;
                                o.UdpSnapshotsAtDrop = (int)o.Udp.Link.SnapshotsReceived;
                                o.InprocSnapshotsAtDrop = (int)o.Inproc!.Link.SnapshotsReceived;
                                SendMalformed(o);
                            }
                        }
                    }
                    o.ServerFrames = server.ServerFrames;
                    o.LocalSpawned = game.Facts(listen.LocalClient).SessionState == 0;
                    if (server.Link.Transport is SerializingLoopbackTransport sl)
                        o.LocalDecodeFailures = sl.ChannelOf(listen.LocalClient).DecodeFailures;
                    if (withRemote)
                        Collect(o, game, server);
                }
                finally
                {
                    pair = null;
                    udpServer?.Dispose();
                    udpClientSocket?.Dispose();
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(T6ServerGame.KillstreakGrantSwitch, previousDiag);
        }
    }

    static void FindSlots(Observed o)
    {
        if (o.Endpoint is null)
            return;
        for (int slot = 0; slot < o.Endpoint.Clients.Length; ++slot)
        {
            T6RemoteClient rc = o.Endpoint.Clients[slot];
            if (rc.State < 3) continue;
            if (rc.Address.Kind == T6NetAddressKind.InProcess && o.InprocSlot < 0) o.InprocSlot = slot;
            if (rc.Address.Kind == T6NetAddressKind.Udp && o.UdpSlot < 0) o.UdpSlot = slot;
        }
    }

    // a packet that is a valid netchan message with an uplink body the executor must reject: it claims client command 1000 while the server
    // executed a handful (SV_ClientCommand: "client lost N client commands" -> SV_DropClient EXE_LOSTRELIABLECOMMANDS); before it, random bytes
    static void SendMalformed(Observed o)
    {
        T6NetClientEndpoint ep = o.Udp!.Link.Endpoint;
        var rng = new Random(99);
        var garbage = new byte[48];
        rng.NextBytes(garbage);
        ep.Netchan.Transmit(garbage, false);
        var bad = new T6UplinkClient { ServerId = ep.Uplink.ServerId };
        for (int i = 1; i <= 1000; ++i)
        {
            bad.ReliableAcknowledge = i - 1;
            bad.AddReliableCommand("lost");
        }
        var wire = new byte[2048];
        int len = bad.WritePacket(ep.Netchan.OutgoingSequence, 0, wire);
        if (len > 0)
            ep.Netchan.Transmit(wire.AsSpan(0, len), false);
    }

    static void Collect(Observed o, T6ServerGame game, T6ListenServer server)
    {
        T6NetServerHost host = server.NetworkHost!;
        T6NetServerEndpoint ep = server.Network!;
        o.RemoteFaults = host.Faults.Count;
        o.EndpointFaults = ep.InternalFaults;
        o.DiagRefusedAfter = host.DiagnosticsRefused;
        o.InprocTable = o.Inproc!.Link.GamestateConfigstrings;
        o.UdpTable = o.Udp!.Link.GamestateConfigstrings;
        o.UdpDroppedByServer = o.UdpSlot >= 0 && ep.Clients[o.UdpSlot].State <= 1;
        o.UdpDropReason = o.UdpSlot >= 0 ? ep.Clients[o.UdpSlot].DropReason : null;
        o.UdpClientSawEnd = o.Udp.Link.SessionEnded;
        o.InprocActiveAfterDrop = o.InprocSlot >= 0 && ep.Clients[o.InprocSlot].State == 5 && !o.Inproc.Link.SessionEnded;
        o.InprocGamestateAcked = o.InprocSlot >= 0 && host.Transport.GamestateAcknowledged(o.InprocSlot);
        foreach (var (slot, _) in host.DropLog)
            if (slot != o.UdpSlot)
                ++o.DropsOfOthers;
        o.ServerConfigstrings = game.sv_configstrings.Length;
        bool match = o.InprocTable.Length > 0;
        var expected = o.ExpectedTable ?? game.SV_BuildGamestateConfigstrings();   // slot 1 = the systeminfo, written live into the gamestate (SV_WriteConfigStrings 00686d30)
        match &= o.InprocTable.Length == expected.Length;
        for (int i = 0; i < o.InprocTable.Length && i < expected.Length; ++i)
            if (o.InprocTable[i] != expected[i])
            {
                match = false;
                o.FirstTableDifference = $"first difference at configstring {i} (0x{i:x}): remote '{o.InprocTable[i]}' vs server '{expected[i]}'";
                break;
            }
        o.ConfigstringsMatch = match;
    }

    // ------------------------------------------------------------------ entry

    public static int Run(string[] args)
    {
        var positional = new List<string>();
        int ticks = 2400;
        bool baseline = false;
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--ticks" && i + 1 < args.Length)
                ticks = int.Parse(args[++i]);
            else if (args[i] == "--baseline")
                baseline = true;
            else
                positional.Add(args[i]);
        }
        var rig = new T6MsgDeltaTests.Rig();
        foreach (var (name, run) in new (string, Action<T6MsgDeltaTests.Rig>)[]
        {
            ("message builder", SenderChecks), ("default usercmd", DefaultChecks), ("composite datagram", CompositeChecks),
        })
        {
            int before = rig.Failures;
            try { run(rig); }
            catch (Exception e) { rig.Check(false, name + ": exception " + e); }
            Console.WriteLine("net-remote: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        if (positional.Count == 0)
        {
            Console.WriteLine("net-remote: no install given: the server-game session was skipped (net-remote <install> [map] [--ticks N] [--baseline])");
            Console.WriteLine("net-remote: " + rig.Checks + " checks, " + rig.Failures + " failures");
            return rig.Failures == 0 ? 0 : 1;
        }
        string install = positional[0];
        string map = positional.Count > 1 ? positional[1] : "mp_raid";
        void Log(string line) => Console.WriteLine(line);

        var withRemote = new Observed();
        long t0 = Clock.ElapsedMilliseconds;
        try
        {
            Session(install, map, ticks, true, withRemote, Log);
        }
        catch (Exception e)
        {
            withRemote.Exception = e.ToString();
        }
        Console.WriteLine($"net-remote: session with remote clients: {Clock.ElapsedMilliseconds - t0} ms, {withRemote.ServerFrames} server frames");
        rig.Check(withRemote.Exception is null, "the session ran to its end: " + withRemote.Exception);
        if (withRemote.Exception is null)
            CheckSession(rig, withRemote);

        if (baseline && withRemote.Exception is null)
        {
            var without = new Observed();
            try
            {
                Session(install, map, ticks, false, without, Log);
            }
            catch (Exception e)
            {
                without.Exception = e.ToString();
            }
            rig.Check(without.Exception is null, "the baseline session (no remote clients) ran to its end: " + without.Exception);
            if (without.Exception is null)
            {
                int n = Math.Min(without.LocalSnapshotTimes.Count, withRemote.LocalSnapshotTimes.Count);
                bool same = n > 0 && without.LocalSnapshotTimes.Count == withRemote.LocalSnapshotTimes.Count;
                for (int i = 0; i < n && same; ++i)
                    same = without.LocalSnapshotTimes[i] == withRemote.LocalSnapshotTimes[i];
                rig.Check(same, $"the host's own client is unaffected: {withRemote.LocalSnapshotTimes.Count} snapshots with remote clients, {without.LocalSnapshotTimes.Count} without, times identical: {same}");
            }
        }
        Console.WriteLine("net-remote: " + rig.Checks + " checks, " + rig.Failures + " failures");
        return rig.Failures == 0 ? 0 : 1;
    }

    static void CheckSession(T6MsgDeltaTests.Rig rig, Observed o)
    {
        // the host's own client
        rig.Check(o.LocalSnapshotTimes.Count > 100, $"local client: {o.LocalSnapshotTimes.Count} snapshots delivered");
        bool increasing = true;
        for (int i = 1; i < o.LocalSnapshotTimes.Count; ++i)
            increasing &= o.LocalSnapshotTimes[i] > o.LocalSnapshotTimes[i - 1];
        rig.Check(increasing, "local client: the snapshot times are strictly increasing");
        rig.Check(o.LocalDecodeFailures == 0, $"local client: {o.LocalDecodeFailures} decode failures");
        // the host
        rig.Check(o.RemoteFaults == 0, $"host: no game exception while serving remote clients ({o.RemoteFaults})");
        rig.Check(o.EndpointFaults == 0, $"endpoint: no internal fault ({o.EndpointFaults})");
        rig.Check(o.InprocSlot > 0 && o.UdpSlot > 0 && o.InprocSlot != o.UdpSlot, $"two remote slots above the local client (in-process {o.InprocSlot}, udp {o.UdpSlot})");
        // the remote clients
        T6NetClientLink a = o.Inproc!.Link, b = o.Udp!.Link;
        rig.Check(a.GamestatesReceived >= 1 && b.GamestatesReceived >= 1, $"remote clients: gamestates {a.GamestatesReceived} / {b.GamestatesReceived}");
        rig.Check(a.SnapshotsReceived > 100, $"in-process remote: {a.SnapshotsReceived} snapshots");
        rig.Check(o.UdpSnapshotsAtDrop > 50, $"udp remote: {o.UdpSnapshotsAtDrop} snapshots before the malformed packet");
        rig.Check(a.DecodeFailures == 0 && b.DecodeFailures == 0 && a.BadMessages == 0 && b.BadMessages == 0, $"remote clients: no decode failure ({a.DecodeFailures} / {b.DecodeFailures})");
        rig.Check(o.InprocTable.Length > 0 && o.InprocTable.Length == o.UdpTable.Length && o.ConfigstringsMatch, "remote clients: the gamestate's configstring table is the server's " + o.FirstTableDifference);
        rig.Check(o.InprocGamestateAcked, "in-process remote: its acknowledgement ended the gamestate resend");
        rig.Check(o.Inproc.Spawned, $"in-process remote: spawned (health {o.Inproc.Health}, pm_type {o.Inproc.PmType})");
        rig.Check(o.Inproc.MovedDistance >= 10f, $"in-process remote: the received origin moved {o.Inproc.MovedDistance:F1} units after it sent movement (largest step {o.Inproc.MaxOriginStep:F1})");
        rig.Check(o.Inproc.CommandsSent > 100 && o.Host!.Thinks > 100, $"in-process remote: {o.Inproc.CommandsSent} usercmds sent, {o.Host!.Thinks} run by the host");
        // diagnostics
        rig.Check(o.DiagRefusedAfter >= 1 && o.DiagRefusedBefore == 0, $"remote diagnostics: the t6diag_ command was refused ({o.DiagRefusedAfter})");
        // the malformed packet
        rig.Check(o.UdpDroppedByServer, $"malformed packet: the UDP client was dropped by the server (reason {o.UdpDropReason})");
        rig.Check(o.UdpClientSawEnd, "malformed packet: the UDP client was told (its session ended: " + b.EndReason + ")");
        rig.Check(o.InprocActiveAfterDrop && a.SnapshotsReceived > o.InprocSnapshotsAtDrop + 20,
            $"malformed packet: the in-process remote is still active and receives snapshots ({o.InprocSnapshotsAtDrop} at the drop, {a.SnapshotsReceived} at the end)");
        rig.Check(o.DropsOfOthers == 0, $"malformed packet: no other client was dropped ({o.DropsOfOthers})");
        rig.Check(o.LocalSnapshotTimes.Count > 100, "malformed packet: the host and its own client continued");
        Console.WriteLine($"net-remote: in-process remote {a.SnapshotsReceived} snapshots, moved {o.Inproc.MovedDistance:F1}, down {a.BytesReceived} B, up {a.BytesSent} B; " +
            $"udp remote {b.SnapshotsReceived} snapshots (dropped: {o.UdpDropReason}); host {o.Host!.Thinks} usercmds, {o.Host.CommandsRun} commands, {o.Host.Drops} drops");
    }
}
