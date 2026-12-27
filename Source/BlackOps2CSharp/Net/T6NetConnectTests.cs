using System.Diagnostics;
using System.Text;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the connectionless handshake and the connection lifetime (Net/T6NetConnect.cs = the client, Server/SvConnectionless.cs = the
// server endpoint over a test host): no game install.
//   BlackOps2CSharpTests net-connect [--seed N]
// Sections: the netfield checksum and the userinfo helpers, the handshake over the in-process pair and over UDP loopback (OS ports, the sockets closed),
// the refusals with the retail texts (protocol, netfieldchk, sessionmode, challenge, full server, password, the game's refusal), the platform authenticator
// (accept, reject, never answers, client that never replies), reconnect into a freed / reused slot, the sv_timeout / zombie timeouts, the disconnect both
// ways, a 10k connectionless fuzz of both endpoints, and the handshake with the stats upload under 20% loss in both directions. The run is capped at 60 s.
// ============================================================================

public static class T6NetConnectTests
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();

    // ------------------------------------------------------------------ test network

    sealed class Hub
    {
        readonly List<Queue<(byte[] Data, T6NetAddress From)>> queues = [];

        public Ep Create()
        {
            queues.Add(new Queue<(byte[], T6NetAddress)>());
            return new Ep(this, queues.Count - 1);
        }

        public sealed class Ep(Hub hub, int id) : IT6Datagram
        {
            public T6NetAddress LocalAddress { get; } = T6NetAddress.InProcess(id);

            public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
            {
                if (to.Kind != T6NetAddressKind.InProcess || to.Port >= hub.queues.Count)
                    return false;
                hub.queues[to.Port].Enqueue((data.ToArray(), LocalAddress));
                return true;
            }

            public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
            {
                Queue<(byte[] Data, T6NetAddress From)> q = hub.queues[id];
                while (q.Count > 0)
                {
                    var (data, f) = q.Dequeue();
                    if (data.Length > buffer.Length)
                        continue;
                    data.CopyTo(buffer);
                    length = data.Length;
                    from = f;
                    return true;
                }
                length = 0;
                from = default;
                return false;
            }
        }
    }

    sealed class NullTransport : IT6Datagram
    {
        public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data) => true;

        public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
        {
            length = 0;
            from = default;
            return false;
        }
    }

    // ------------------------------------------------------------------ test host

    sealed class Host : T6NetHostBase
    {
        public int Time = 100_000;
        public string? Refuse;
        public readonly List<(int Slot, string Info, bool Local)> Connects = [];
        public readonly List<(int Slot, string Reason)> Drops = [];
        public readonly List<(int Slot, byte[] Stats, int Count)> StatsDone = [];
        public readonly List<(int Slot, string Reason)> DisconnectCommands = [];
        public readonly List<int> Authorized = [], Freed = [];

        public override int ServerTimeMs => Time;

        public override string? DirectConnect(int slot, string userinfo, bool localAddress)
        {
            Connects.Add((slot, userinfo, localAddress));
            return Refuse;
        }

        public override void DropClient(int slot, string reason) => Drops.Add((slot, reason));
        public override void StatsReceived(int slot, byte[] stats, int packetCount) => StatsDone.Add((slot, (byte[])stats.Clone(), packetCount));
        public override void SendDisconnectCommand(int slot, string reason) => DisconnectCommands.Add((slot, reason));
        public override void ClientAuthorized(int slot) => Authorized.Add(slot);
        public override void ZombieFreed(int slot) => Freed.Add(slot);
    }

    enum NetKind { Pair, Hub, Udp }

    sealed class World : IDisposable
    {
        public readonly Host Host = new();
        public readonly T6NetServerEndpoint Server;
        public readonly List<T6NetClientEndpoint> Clients = [];
        public readonly List<IT6Datagram> ClientTransports = [];
        public readonly List<List<T6ClientConnectState>> Traces = [];
        public readonly HashSet<T6NetClientEndpoint> Muted = [];
        public readonly T6NetAddress ServerAddress;
        public int Time = 100_000;
        public IT6Datagram ServerTransport { get; }
        readonly NetKind kind;
        readonly double loss;
        readonly int seed;
        readonly Hub? hub;
        readonly T6InProcessDatagramPair? pair;
        readonly List<IDisposable> sockets = [];
        readonly Stopwatch sw = Stopwatch.StartNew();
        readonly int baseTime;

        public World(NetKind kind, int seed, double lossPercent = 0, T6SvNetConfig? cfg = null)
        {
            this.kind = kind;
            this.seed = seed;
            loss = lossPercent;
            baseTime = Time;
            IT6Datagram raw;
            switch (kind)
            {
                case NetKind.Pair:
                    pair = new T6InProcessDatagramPair(1024, 2048);
                    raw = pair.A;
                    ServerAddress = pair.A.LocalAddress;
                    break;
                case NetKind.Hub:
                    hub = new Hub();
                    Hub.Ep ep = hub.Create();
                    raw = ep;
                    ServerAddress = ep.LocalAddress;
                    break;
                default:
                    T6UdpDatagram udp = T6UdpDatagram.BindLoopback();
                    sockets.Add(udp);
                    raw = udp;
                    ServerAddress = udp.LocalAddress;
                    break;
            }
            ServerTransport = Condition(raw, seed);
            cfg ??= new T6SvNetConfig();
            cfg.ChallengeSeed ??= seed;
            Server = new T6NetServerEndpoint(ServerTransport, Host, cfg);
        }

        IT6Datagram Condition(IT6Datagram raw, int s) =>
            loss > 0 ? new T6ConditionedDatagram(raw, s, new T6NetConditions { LossPercent = loss }, () => 0) : raw;

        public T6NetClientEndpoint AddClient(out IT6Datagram transport)
        {
            IT6Datagram raw;
            switch (kind)
            {
                case NetKind.Pair:
                    if (Clients.Count > 0)
                        throw new InvalidOperationException("the pair has one client");
                    raw = pair!.B;
                    break;
                case NetKind.Hub:
                    raw = hub!.Create();
                    break;
                default:
                    T6UdpDatagram udp = T6UdpDatagram.BindLoopback();
                    sockets.Add(udp);
                    raw = udp;
                    break;
            }
            transport = Condition(raw, seed + 1 + Clients.Count);
            var c = new T6NetClientEndpoint();
            var trace = new List<T6ClientConnectState>();
            c.StateChanged += (_, n) => trace.Add(n);
            Clients.Add(c);
            ClientTransports.Add(transport);
            Traces.Add(trace);
            return c;
        }

        public T6NetClientEndpoint Connect(int n, T6ConnectIdentity? id = null, int attempts = 10)
        {
            T6NetClientEndpoint c = AddClient(out IT6Datagram t);
            c.ConnectionAttempts = attempts;
            c.Connect(t, ServerAddress, id ?? Id(n, seed), 1000 + n, Time);
            return c;
        }

        public void Step(int ms = 20)
        {
            if (kind == NetKind.Udp)
            {
                Thread.Sleep(1);
                Time = baseTime + (int)sw.ElapsedMilliseconds;
            }
            else
            {
                Time += ms;
            }
            Host.Time = Time;
            foreach (T6NetClientEndpoint c in Clients)
                if (!Muted.Contains(c))
                    c.Frame(Time);
            Server.Frame();
        }

        public bool RunUntil(Func<bool> cond, int maxMs, int stepMs = 20)
        {
            int end = Time + maxMs;
            while (!cond())
            {
                if (Time >= end)
                    return false;
                Step(stepMs);
            }
            return true;
        }

        public void Dispose()
        {
            foreach (IDisposable d in sockets)
                d.Dispose();
        }
    }

    static T6ConnectIdentity Id(int n, int seed)
    {
        var r = new Random(seed * 31 + n);
        var stats = new byte[T6StatsUplinkClient.BufferSize];
        r.NextBytes(stats.AsSpan(0, 29 * T6StatsUplinkClient.PacketSize)); // the 29 packets the identity announces
        var ticket = new byte[24 + n];
        r.NextBytes(ticket);
        ulong id = 0x0110000100000000UL + (ulong)n;
        return new T6ConnectIdentity
        {
            Xuid = id,
            SteamId = id,
            AuthTicket = ticket,
            UserInfo = "\\name\\Player" + n + "\\rate\\5000\\cg_predictItems\\1",
            Stats = stats,
            StatsPacketCount = 29,
        };
    }

    /// <summary>The server's view of the game entering the world: CS_ACTIVE (SV_ClientEnterWorld) and the client's cgame state.</summary>
    static void GoActive(World w, int i = 0, int slot = 0)
    {
        w.Server.Clients[slot].State = 5;
        w.Clients[i].Uplink.ServerId = w.Host.ServerId;
        w.Clients[i].SetCgameState(T6ClientConnectState.Active);
    }

    static bool Done(World w, int i, int expectedStats) =>
        w.Clients[i].State == T6ClientConnectState.Connected && w.Clients[i].Stats.Done && w.Host.StatsDone.Count >= expectedStats;

    // ------------------------------------------------------------------ checksum, info strings

    static void Keys(T6MsgDeltaTests.Rig r, int seed)
    {
        int a = T6NetProtocol.NetFieldChecksum;
        r.Check(a == T6NetProtocol.Compute(T6NetProtocol.RetailOrder()), "netfieldchk is deterministic");
        r.Check(a != 0, "netfieldchk is not zero");
        r.Check(T6NetProtocol.RetailOrder().Count() == 22, "the retail checksum covers 22 tables");
        // a changed field changes the value; a reordered table list changes it
        var lists = T6NetProtocol.RetailOrder().ToList();
        T6NetFieldList first = lists[0];
        T6NetField[] fields = (T6NetField[])first.Fields.Clone();
        T6NetField f0 = fields[0];
        fields[0] = new T6NetField(f0.Name, f0.Offset, f0.Size, f0.Bits + 1, f0.Hint);
        var mutated = new List<T6NetFieldList>(lists);
        mutated[0] = new T6NetFieldList(first.Name, fields, first.BitRows, first.RowSize, first.RowCount, first.MBits);
        r.Check(T6NetProtocol.Compute(mutated) != a, "a changed field changes the checksum");
        fields = (T6NetField[])first.Fields.Clone();
        fields[0] = new T6NetField(f0.Name, f0.Offset, f0.Size, f0.Bits, (byte)(f0.Hint + 1));
        mutated[0] = new T6NetFieldList(first.Name, fields, first.BitRows, first.RowSize, first.RowCount, first.MBits);
        r.Check(T6NetProtocol.Compute(mutated) != a, "a changed hint changes the checksum");
        var swapped = new List<T6NetFieldList>(lists);
        (swapped[0], swapped[1]) = (swapped[1], swapped[0]);
        r.Check(T6NetProtocol.Compute(swapped) != a, "a reordered list changes the checksum");
        r.Check(T6NetProtocol.Version == 0x82b, "protocol 0x82b");

        // info strings
        string info = T6InfoString.Set("", "name", "Bob");
        info = T6InfoString.Set(info, "rate", "5000");
        info = T6InfoString.Set(info, "NAME", "Alice");
        r.Check(T6InfoString.Value(info, "name") == "Alice" && T6InfoString.Value(info, "rate") == "5000", "Info_SetValueForKey replaces, Info_ValueForKey ignores case: " + info);
        info = T6InfoString.Set(info, "rate", "");
        r.Check(T6InfoString.Value(info, "rate") == "" && !info.Contains("rate"), "an empty value removes the key");
        string dirty = "\\name\\  ab\\rate\\50;00\\x\\a\"b\\\\\\evil\\bad;key\\q\\1\\Q\\2\\ctl\\a\u0001b";
        string clean = T6InfoString.SanitizeUserinfo(dirty, 3);
        r.Check(!clean.Contains(';') && !clean.Contains('"'), "no ; or \" survives: " + clean);
        r.Check(T6InfoString.Value(clean, "name") == "Unknown Soldier 3", "a name with fewer than four letters or digits is replaced: " + clean);
        r.Check(T6InfoString.Value(clean, "q") == "1" && T6InfoString.Value(clean, "ctl") == "ab", "the first duplicate wins, control characters go: " + clean);
        r.Check(T6InfoString.Value(clean, "rate") == "5000", "the refused character is dropped from the value: " + clean);
        string okName = T6InfoString.SanitizeUserinfo("\\name\\   Soldier99\\a\\b", 1);
        r.Check(T6InfoString.Value(okName, "name") == "Soldier99", "leading spaces of a good name go: " + okName);
        string longInfo = "\\name\\Playername" + string.Concat(Enumerable.Range(0, 300).Select(i => "\\k" + i + "\\vvvvvv"));
        r.Check(T6InfoString.SanitizeUserinfo(longInfo, 0).Length <= T6InfoString.MaxLength, "the userinfo is capped at 1023 bytes");
        r.Check(T6InfoString.Atoi("  -12abc") == -12 && T6InfoString.Atoi("x") == 0 && T6InfoString.ParseHex64("0xFF") == 255 && T6InfoString.ParseHex64("110000100000001") == 0x110000100000001UL, "atoi / strtoui64 semantics");
    }

    // ------------------------------------------------------------------ the handshake

    static void Handshake(T6MsgDeltaTests.Rig r, World w, int seed, string tag)
    {
        T6ConnectIdentity id = Id(1, seed);
        T6NetClientEndpoint c = w.Connect(1, id);
        int tStart = w.Time;
        bool prompt = w.RunUntil(() => c.State >= T6ClientConnectState.Connected, 1500);
        // CL_Connect_f forces the first getchallenge at once and the connect right after challengeResponse (connectTime = -99999): no 3 s resend wait
        r.Check(prompt && w.Time - tStart < 1000, tag + ": connected promptly, without waiting for a resend (" + (w.Time - tStart) + " ms)");
        bool ok = w.RunUntil(() => Done(w, 0, 1), 15_000);
        r.Check(ok, tag + ": handshake and stats upload complete (state " + c.State + ", error " + c.LastError + ", server stats " + w.Server.StatsPackets + ")");
        if (!ok)
            return;
        List<T6ClientConnectState> t = w.Traces[0];
        if (w.ServerTransport is not T6UdpDatagram && w.ServerTransport is not T6ConditionedDatagram)
        {
            var expect = new[] { T6ClientConnectState.Connecting, T6ClientConnectState.Challenging, T6ClientConnectState.Connected, T6ClientConnectState.SendingStats, T6ClientConnectState.Connected };
            r.Check(t.SequenceEqual(expect), tag + ": CA_CONNECTING -> CHALLENGING -> CONNECTED -> SENDINGSTATS -> CONNECTED, got " + string.Join(",", t));
        }
        r.Check(w.Host.Connects.Count >= 1 && w.Host.Connects[0].Slot == 0, tag + ": the game connected slot 0");
        string info = w.Host.Connects[0].Info;
        r.Check(T6InfoString.Value(info, "name") == "Player1" && T6InfoString.Value(info, "rate") == "5000", tag + ": userinfo reached the game: " + info);
        r.Check(T6InfoString.Atoi(T6InfoString.Value(info, "protocol")) == 0x82b, tag + ": protocol key");
        r.Check(T6InfoString.Atoi(T6InfoString.Value(info, "netfieldchk")) == T6NetProtocol.NetFieldChecksum, tag + ": netfieldchk key");
        r.Check(T6InfoString.ParseHex64(T6InfoString.Value(info, "xuid")) == id.Xuid, tag + ": xuid is hex");
        r.Check(T6InfoString.Value(info, "steamid") == id.SteamId.ToString(), tag + ": steamid is decimal");
        r.Check(T6InfoString.Atoi(T6InfoString.Value(info, "qport")) == 1001 && T6InfoString.Atoi(T6InfoString.Value(info, "challenge")) == c.Challenge, tag + ": qport and challenge keys");
        r.Check(!info.Contains("authTicket", StringComparison.OrdinalIgnoreCase), tag + ": no authTicket key (retail uses steamAuth)");
        T6RemoteClient rc = w.Server.Clients[0];
        r.Check(rc.State == 3 && rc.Xuid == id.Xuid && rc.SteamId == id.SteamId && rc.QPort == 1001 && rc.StatsComplete, tag + ": remote client record");
        r.Check(w.Host.StatsDone.Count >= 1 && w.Host.StatsDone[0].Stats.AsSpan().SequenceEqual(id.Stats), tag + ": the stats image arrived intact");
        r.Check(c.NetchanReady && c.Netchan.QPort == 1001 && rc.Netchan.QPort == 1001, tag + ": both netchans set up with the qport");
        r.Check(w.Server.InternalFaults == 0 && c.InternalFaults == 0, tag + ": no internal faults: " + w.Server.LastFault);

        // the netchan works both ways: a server message reaches the client, a client uplink message reaches the executor
        byte[]? got = null;
        c.ServerMessage = m => got = m.ToArray();
        var raw = new byte[40];
        for (int i = 0; i < raw.Length; ++i)
            raw[i] = (byte)(i * 7 + 1);
        r.Check(w.Server.SendMessage(0, raw), tag + ": SendMessage");
        w.RunUntil(() => got is not null, 2000);
        var back = new byte[raw.Length + 5];
        int n = got is null ? -1 : T6Netchan.UnpackMessage(got, back);
        r.Check(n == raw.Length && back.AsSpan(0, n).SequenceEqual(raw), tag + ": a server message round trips through the netchan and the Huffman step");
        GoActive(w);
        long before = w.Server.Executor.Packets;
        c.SendUplink(w.Time);
        w.RunUntil(() => w.Server.Executor.Packets > before, 2000);
        r.Check(w.Server.Executor.Packets > before && w.Server.Executor.Malformed == 0, tag + ": an uplink message is executed");
    }

    static void HandshakePair(T6MsgDeltaTests.Rig r, int seed)
    {
        using var w = new World(NetKind.Pair, seed);
        Handshake(r, w, seed, "pair");
    }

    static void HandshakeUdp(T6MsgDeltaTests.Rig r, int seed)
    {
        using var w = new World(NetKind.Udp, seed);
        Handshake(r, w, seed, "udp");
    }

    // ------------------------------------------------------------------ refusals

    static void Refusals(T6MsgDeltaTests.Rig r, int seed)
    {
        // protocol, netfieldchk, session mode
        foreach (var (name, mod) in new (string, Action<T6ConnectIdentity>)[]
        {
            ("protocol", i => i.Protocol = 0x82a),
            ("netfieldchk", i => i.NetFieldChecksum = T6NetProtocol.NetFieldChecksum + 1),
            ("sessionmode", i => i.OnlineSession = false),
        })
        {
            using var w = new World(NetKind.Pair, seed);
            T6ConnectIdentity id = Id(1, seed);
            mod(id);
            T6NetClientEndpoint c = w.Connect(1, id);
            string? failed = null;
            c.Failed += t => failed = t;
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 5000);
            r.Check(failed is not null && failed.StartsWith("EXE_SERVER_IS_DIFFERENT_VER\u0015", StringComparison.Ordinal), name + ": EXE_SERVER_IS_DIFFERENT_VER, got " + failed);
            r.Check(w.Host.Connects.Count == 0 && w.Server.Clients[0].State == 0, name + ": the game never saw the client");
        }

        // a connect without a challenge, and with a wrong one
        using (var w = new World(NetKind.Pair, seed))
        {
            T6NetClientEndpoint c = w.AddClient(out IT6Datagram t);
            w.Muted.Add(c);
            string connect = "connect \"\\protocol\\" + T6NetProtocol.Version + "\\netfieldchk\\" + T6NetProtocol.NetFieldChecksum + "\\sessionmode\\1\\challenge\\12345\\qport\\9\\xuid\\1abc\\name\\Tester1\"";
            r.Check(T6NetOob.Print(t, w.ServerAddress, connect), "raw connect sent");
            w.Step();
            string reply = RawReply(t);
            r.Check(reply == "error\nEXE_BAD_CHALLENGE", "no challenge asked for: " + reply);
            // a real challenge, then the wrong number
            T6NetOob.Print(t, w.ServerAddress, "getchallenge");
            w.Step();
            reply = RawReply(t);
            r.Check(reply.StartsWith("challengeResponse "), "challengeResponse: " + reply);
            int value = T6InfoString.Atoi(reply["challengeResponse ".Length..]);
            T6NetOob.Print(t, w.ServerAddress, connect.Replace("12345", (value + 1).ToString()));
            w.Step();
            reply = RawReply(t);
            r.Check(reply == "error\nEXE_BAD_CHALLENGE", "wrong challenge: " + reply);
            // asking again returns the same challenge (the entry of this address that is not connected)
            T6NetOob.Print(t, w.ServerAddress, "getchallenge");
            w.Step();
            reply = RawReply(t);
            r.Check(T6InfoString.Atoi(reply["challengeResponse ".Length..]) == value, "the same address gets the same challenge again");
            T6NetOob.Print(t, w.ServerAddress, connect.Replace("12345", value.ToString()));
            w.Step();
            reply = RawReply(t);
            r.Check(reply == "connectResponse", "the right challenge connects: " + reply);
            r.Check(RawReply(t) == "requeststats", "the server asks for the stats after connectResponse");
            r.Check(w.Host.Connects.Count == 1 && w.Server.Clients[0].State == 3, "the game saw the client");
            // sv_reconnectlimit: the same client connecting again within 3 s is ignored; after it the slot is reused
            string again = connect.Replace("12345", value.ToString());
            T6NetOob.Print(t, w.ServerAddress, again);
            w.Step();
            r.Check(RawReply(t) == "<none>" && w.Host.Connects.Count == 1, "a reconnect within sv_reconnectlimit is ignored without a reply");
            w.Time += 3500;
            T6NetOob.Print(t, w.ServerAddress, again);
            w.Step();
            r.Check(RawReply(t) == "connectResponse" && w.Host.Connects.Count == 2 && w.Host.Connects[1].Slot == 0, "after the limit the same client reconnects into its slot");
        }

        // an expired challenge
        using (var w = new World(NetKind.Pair, seed, cfg: new T6SvNetConfig { ChallengeTimeoutMs = 5000 }))
        {
            w.Muted.Add(w.AddClient(out IT6Datagram t));
            T6NetOob.Print(t, w.ServerAddress, "getchallenge");
            w.Step();
            int value = T6InfoString.Atoi(RawReply(t)["challengeResponse ".Length..]);
            w.Time += 10_000;
            string connect = "connect \"\\protocol\\" + T6NetProtocol.Version + "\\netfieldchk\\" + T6NetProtocol.NetFieldChecksum + "\\sessionmode\\1\\challenge\\" + value + "\\qport\\9\\xuid\\1abc\"";
            T6NetOob.Print(t, w.ServerAddress, connect);
            w.Step();
            r.Check(RawReply(t) == "error\nEXE_BAD_CHALLENGE", "an expired challenge is refused");
        }

        // a full server (two slots, three clients), and the freed slot afterwards
        using (var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { MaxClients = 2 }))
        {
            T6NetClientEndpoint c0 = w.Connect(1), c1 = w.Connect(2), c2 = w.Connect(3);
            w.RunUntil(() => c0.State == T6ClientConnectState.Connected && c1.State == T6ClientConnectState.Connected, 5000);
            // c2 asked in the same instant: whichever lost the race is refused; settle explicitly
            w.RunUntil(() => w.Server.ConnectedCount == 2 && (c0.State == T6ClientConnectState.Disconnected || c1.State == T6ClientConnectState.Disconnected || c2.State == T6ClientConnectState.Disconnected), 5000);
            int refusedCount = new[] { c0, c1, c2 }.Count(c => c.LastError == "EXE_SERVERISFULL");
            r.Check(w.Server.ConnectedCount == 2 && refusedCount == 1, "a full server refuses exactly one of three with EXE_SERVERISFULL (connected " + w.Server.ConnectedCount + ", refused " + refusedCount + ")");
        }

        // password, the game's own refusal
        using (var w = new World(NetKind.Pair, seed, cfg: new T6SvNetConfig { Password = "secret" }))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 5000);
            r.Check(c.LastError == "GAME_INVALIDPASSWORD", "wrong password: " + c.LastError);
        }
        using (var w = new World(NetKind.Pair, seed, cfg: new T6SvNetConfig { Password = "secret" }))
        {
            T6ConnectIdentity id = Id(1, seed);
            id.UserInfo += "\\password\\secret";
            T6NetClientEndpoint c = w.Connect(1, id);
            w.RunUntil(() => c.State == T6ClientConnectState.Connected, 5000);
            r.Check(c.State >= T6ClientConnectState.Connected, "the right password connects");
        }
        using (var w = new World(NetKind.Pair, seed))
        {
            w.Host.Refuse = "GAME_KICKEDFROMSERVER";
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 5000);
            r.Check(c.LastError == "GAME_KICKEDFROMSERVER" && w.Server.Clients[0].State == 0 && w.Host.Connects.Count == 1, "the game's refusal text reaches the client and the slot stays free: " + c.LastError);
        }
        using (var w = new World(NetKind.Pair, seed, cfg: new T6SvNetConfig { MinPing = 5000 }))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 5000);
            r.Check(c.LastError == "EXE_ERR_HIGH_PING_ONLY", "sv_minPing refusal text: " + c.LastError);
        }
    }

    static string RawReply(IT6Datagram t)
    {
        var buf = new byte[2048];
        if (!t.TryReceive(buf, out int n, out _) || !T6NetOob.TryGetPayload(buf.AsSpan(0, n), out ReadOnlySpan<byte> p))
            return "<none>";
        return Encoding.Latin1.GetString(p);
    }

    // ------------------------------------------------------------------ the platform authenticator

    static void Authenticator(T6MsgDeltaTests.Rig r, int seed)
    {
        // accept: the ticket and the claimed id reach the platform, the client becomes authorized
        {
            World? holder = null;
            T6ConnectIdentity id = Id(1, seed);
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (cid, ticket) => cid == id.SteamId && ticket.AsSpan().SequenceEqual(id.AuthTicket), 100);
            using var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { Authenticator = auth });
            holder = w;
            T6NetClientEndpoint c = w.Connect(1, id);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            T6RemoteClient rc = w.Server.Clients[0];
            r.Check(rc.Auth == T6RemoteAuthState.None && auth.Begins == 0, "no auth request before the client is active");
            GoActive(w);
            bool ok = w.RunUntil(() => rc.Auth == T6RemoteAuthState.Authorized, 10_000);
            r.Check(ok && w.Host.Authorized.SequenceEqual(new[] { 0 }), "auth accepted: the client is authorized (state " + rc.Auth + ")");
            r.Check(auth.LastId == id.SteamId && auth.LastTicket.AsSpan().SequenceEqual(id.AuthTicket), "the ticket bytes and the claimed id reached the authenticator");
            r.Check(c.SteamAuthSent >= 1 && rc.State == 5, "the client answered steamAuthReq with steamAuth");
            int begins = auth.Begins;
            w.RunUntil(() => false, 3000);
            r.Check(auth.Begins == begins && rc.State == 5, "an authorized client is left alone");
        }
        // reject: dropped with the platform reason, the client is told
        {
            World? holder = null;
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (_, _) => false, 100);
            using var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { Authenticator = auth });
            holder = w;
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            bool ok = w.RunUntil(() => w.Server.Clients[0].State == 1 && c.State == T6ClientConnectState.Disconnected, 10_000);
            r.Check(ok && w.Host.Drops.Count == 1 && w.Host.Drops[0].Reason == "PLATFORM_STEAM_CONNECT_FAIL", "auth rejected: dropped with PLATFORM_STEAM_CONNECT_FAIL");
            r.Check(c.LastDisconnectReason == "PLATFORM_STEAM_CONNECT_FAIL" && w.Host.DisconnectCommands.Count == 1, "the rejected client received the reason (connectionless + the reliable command of an active client)");
            r.Check(auth.Ends == 1, "the authenticator handle was released");
        }
        // the platform never answers: the pending check times out
        {
            World? holder = null;
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (_, _) => true, neverCompletes: true);
            using var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { Authenticator = auth, AuthPendingTimeoutMs = 3000 });
            holder = w;
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            w.RunUntil(() => auth.Begins == 1, 5000);
            int t0 = w.Time;
            bool ok = w.RunUntil(() => w.Server.Clients[0].State == 1, 10_000);
            r.Check(ok && w.Time - t0 >= 2900 && w.Time - t0 <= 4200, "auth timeout: dropped after AuthPendingTimeoutMs, took " + (w.Time - t0) + " ms");
            r.Check(w.Host.Drops.Count == 1 && w.Host.Drops[0].Reason == "PLATFORM_STEAM_CONNECT_FAIL" && auth.Ends == 1, "auth timeout: reason and handle released");
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 2000); // the disconnect datagram is still in flight when the server drops
            r.Check(c.State == T6ClientConnectState.Disconnected, "auth timeout: the client was told");
        }
        // the client never answers the request: the sixth miss kicks
        {
            World? holder = null;
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (_, _) => true);
            using var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { Authenticator = auth });
            holder = w;
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            w.Muted.Add(c);
            int t0 = w.Time;
            bool ok = w.RunUntil(() => w.Server.Clients[0].State == 1, 20_000);
            r.Check(ok && auth.Begins == 0 && w.Host.Drops.Count == 1 && w.Host.Drops[0].Reason == "PLATFORM_STEAM_CONNECT_FAIL", "a silent client is kicked at the sixth auth request (" + (w.Time - t0) + " ms)");
        }
        // a busy platform (Begin refuses): the request repeats and succeeds later
        {
            World? holder = null;
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (_, _) => true) { FailBegins = 2 };
            using var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { Authenticator = auth });
            holder = w;
            w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            bool ok = w.RunUntil(() => w.Server.Clients[0].Auth == T6RemoteAuthState.Authorized, 20_000);
            r.Check(ok && auth.Begins == 1, "a busy platform is retried until it takes the ticket");
        }
    }

    // ------------------------------------------------------------------ reconnect, slots

    static void Reconnect(T6MsgDeltaTests.Rig r, int seed)
    {
        // the same client connects again after leaving: its zombie slot is reused
        using (var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { MaxClients = 1 }))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            c.Disconnect(w.Time);
            bool ok = w.RunUntil(() => w.Server.Clients[0].State == 1, 2000);
            r.Check(ok && w.Host.Drops.Count == 1 && w.Host.Drops[0].Reason == "EXE_DISCONNECTED", "the client's disconnect command drops it with EXE_DISCONNECTED");
            // the same endpoint connects again (a new handshake over the same socket and qport)
            c.Connect(w.ClientTransports[0], w.ServerAddress, Id(1, seed), 1001, w.Time);
            w.RunUntil(() => Done(w, 0, 2), 15_000);
            r.Check(w.Host.Connects.Count >= 2 && w.Host.Connects[^1].Slot == 0 && w.Server.Clients[0].State == 3, "the zombie slot of the same xuid is reused");
            r.Check(c.State == T6ClientConnectState.Connected && w.Host.StatsDone.Count == 2, "the reconnected client is connected again and uploaded its stats again");
        }
        // a different client takes the slot only after the zombie became free
        using (var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { MaxClients = 1 }))
        {
            T6NetClientEndpoint a = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            a.Disconnect(w.Time);
            w.RunUntil(() => w.Server.Clients[0].State == 1, 2000);
            int dropTime = w.Time;
            T6NetClientEndpoint b = w.Connect(2);
            w.RunUntil(() => b.State == T6ClientConnectState.Disconnected, 3000);
            r.Check(b.LastError == "EXE_SERVERISFULL", "a zombie slot is not free for another client: " + b.LastError);
            r.Check(w.Server.Clients[0].State == 1, "the zombie is still a zombie before sv_zombietime");
            w.RunUntil(() => w.Server.Clients[0].State == 0, 8000);
            r.Check(w.Server.Clients[0].State == 0 && w.Host.Freed.SequenceEqual(new[] { 0 }) && w.Time - dropTime >= 3500, "the zombie became free after sv_zombietime (" + (w.Time - dropTime) + " ms)");
            T6NetClientEndpoint b2 = w.Connect(2);
            w.RunUntil(() => Done(w, 2, 2), 15_000);
            r.Check(b2.State == T6ClientConnectState.Connected && w.Host.Connects[^1].Slot == 0 && w.Server.Clients[0].Xuid == Id(2, seed).Xuid, "the other client got the freed slot");
        }
        // an in-use slot of the same xuid and address is taken over (retail's reconnect: SV_FreeClient, then the slot again); another address is refused
        using (var w = new World(NetKind.Hub, seed, cfg: new T6SvNetConfig { MaxClients = 2 }))
        {
            T6NetClientEndpoint a = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            int connects = w.Host.Connects.Count;
            w.Time += 4000;
            a.Connect(w.ClientTransports[0], w.ServerAddress, Id(1, seed), 1001, w.Time);
            w.RunUntil(() => a.State == T6ClientConnectState.Connected && a.Stats.Done || a.State == T6ClientConnectState.Disconnected, 15_000);
            r.Check(w.Host.Connects.Count > connects && w.Host.Connects[^1].Slot == 0, "a connected client connecting again keeps its slot");
            int n = 0;
            foreach (T6RemoteClient rc in w.Server.Clients)
                if (rc.State > 1)
                    ++n;
            r.Check(n == 1, "and does not take a second one");
            T6ConnectIdentity same = Id(1, seed);
            T6NetClientEndpoint other = w.Connect(1, same);
            w.Time += 4000;
            w.RunUntil(() => other.State == T6ClientConnectState.Disconnected, 5000);
            r.Check(other.LastError == "EXE_ERR_QPORT", "the same xuid from another address while connected is refused: " + other.LastError);
        }
    }

    // ------------------------------------------------------------------ timeouts

    static void Timeouts(T6MsgDeltaTests.Rig r, int seed)
    {
        using var w = new World(NetKind.Pair, seed);
        T6NetClientEndpoint c = w.Connect(1);
        w.RunUntil(() => Done(w, 0, 1), 10_000);
        T6RemoteClient rc = w.Server.Clients[0];
        // a connected (not yet active) client: sv_connectTimeout 90 s
        w.Muted.Add(c);
        w.Host.Time += 80_000;
        for (int i = 0; i < 8; ++i)
            w.Server.Frame();
        r.Check(rc.State == 3 && w.Host.Drops.Count == 0, "within sv_connectTimeout nothing happens");
        w.Host.Time += 20_000;
        for (int i = 0; i < 5; ++i)
            w.Server.Frame();
        r.Check(rc.State == 3 && w.Host.Drops.Count == 0, "five misses do not drop (six consecutive are needed)");
        w.Server.Frame();
        r.Check(rc.State == 1 && w.Host.Drops.Count == 1 && w.Host.Drops[0].Reason == "EXE_TIMEDOUT", "the sixth miss drops with EXE_TIMEDOUT and leaves a zombie");
        w.Host.Time += 5000;
        w.Server.Frame();
        r.Check(rc.State == 0 && w.Host.Freed.Count == 1, "the zombie becomes free after sv_zombietime: the slot is free again");

        // an active client: sv_timeout 60 s, a packet in between resets the count
        using var w2 = new World(NetKind.Pair, seed);
        T6NetClientEndpoint c2 = w2.Connect(1);
        w2.RunUntil(() => Done(w2, 0, 1), 10_000);
        GoActive(w2);
        T6RemoteClient rc2 = w2.Server.Clients[0];
        w2.Muted.Add(c2);
        w2.Host.Time += 61_000;
        for (int i = 0; i < 5; ++i)
            w2.Server.Frame();
        r.Check(rc2.State == 5 && rc2.TimeoutCount == 5, "five misses of an active client");
        // a packet arrives: the uplink message sets lastPacketTime, the count resets
        c2.SendUplink(w2.Host.Time);
        w2.Server.Frame();
        r.Check(rc2.State == 5 && rc2.TimeoutCount == 0, "a received message resets the timeout count");
        w2.Host.Time += 61_000;
        for (int i = 0; i < 6; ++i)
            w2.Server.Frame();
        r.Check(rc2.State == 1 && w2.Host.Drops.Count == 1 && w2.Host.Drops[0].Reason == "EXE_TIMEDOUT" && w2.Host.DisconnectCommands.Count == 1, "an active client times out after six passes and is told");

        // the client's own timeout: a silent server
        using var w3 = new World(NetKind.Pair, seed);
        T6NetClientEndpoint c3 = w3.Connect(1);
        w3.RunUntil(() => Done(w3, 0, 1), 10_000);
        string? failed = null;
        c3.Failed += t => failed = t;
        w3.Muted.Clear();
        int t0 = w3.Time;
        // no server frames: only the client runs
        for (int i = 0; i < 20_000 && c3.State != T6ClientConnectState.Disconnected; ++i)
        {
            w3.Time += 100;
            c3.Frame(w3.Time);
        }
        r.Check(failed == "EXE_ERR_SERVER_TIMEOUT" && w3.Time - t0 > 90_000, "a silent server times the client out with EXE_ERR_SERVER_TIMEOUT after cl_connectTimeout (" + (w3.Time - t0) + " ms)");

        // no server at all: cl_connectionAttempts
        using var w4 = new World(NetKind.Pair, seed);
        T6NetClientEndpoint c4 = w4.AddClient(out IT6Datagram t4);
        c4.Connect(t4, w4.ServerAddress, Id(1, seed), 1, w4.Time);
        string? failed4 = null;
        c4.Failed += t => failed4 = t;
        int sent = 0;
        for (int i = 0; i < 2000 && c4.State != T6ClientConnectState.Disconnected; ++i)
        {
            w4.Time += 100;
            c4.Frame(w4.Time);
            sent = c4.ConnectPacketCount;
        }
        r.Check(failed4 == "EXE_ERR_SERVER_TIMEOUT" && sent > 10, "no answer to getchallenge: the attempts run out (" + sent + " sent)");
    }

    // ------------------------------------------------------------------ disconnect

    static void Disconnects(T6MsgDeltaTests.Rig r, int seed)
    {
        // client -> server: the reliable command, written three times
        using (var w = new World(NetKind.Pair, seed))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            string? reason = null;
            c.Disconnected += t => reason = t;
            c.Disconnect(w.Time);
            r.Check(c.State == T6ClientConnectState.Disconnected && reason == "EXE_DISCONNECTED", "the client is disconnected locally");
            w.RunUntil(() => w.Server.Clients[0].State == 1, 2000);
            w.Step();
            w.Step();
            r.Check(w.Host.Drops.Count == 1 && w.Host.Drops[0] == (0, "EXE_DISCONNECTED") && w.Server.Clients[0].State == 1, "the server dropped it once (the repeated packets are ignored)");
            r.Check(c.Uplink.ReliableSequence == 1, "the command is the first reliable command");
        }
        // server -> client, active: the reliable command (host) plus the connectionless packet
        using (var w = new World(NetKind.Pair, seed))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            string? reason = null;
            c.Disconnected += t => reason = t;
            w.Server.DropClient(0, "EXE_PLAYERKICKED", true);
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 2000);
            r.Check(reason == "EXE_PLAYERKICKED" && c.LastDisconnectReason == "EXE_PLAYERKICKED", "the server's drop reaches the client: " + reason);
            r.Check(w.Host.DisconnectCommands.Count == 1 && w.Host.DisconnectCommands[0] == (0, "EXE_PLAYERKICKED"), "an active client's reason is also queued as the reliable server command");
            r.Check(w.Server.Clients[0].State == 1 && w.Host.Drops.Count == 1, "the slot is a zombie");
            w.Server.DropClient(0, "again", true);
            r.Check(w.Host.Drops.Count == 1, "dropping a zombie does nothing");
        }
        // server -> client below CS_ACTIVE: connectionless only
        using (var w = new World(NetKind.Pair, seed))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            w.Server.DropClient(0, "EXE_PLAYERKICKED_BAN", true);
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 2000);
            r.Check(c.LastDisconnectReason == "EXE_PLAYERKICKED_BAN" && w.Host.DisconnectCommands.Count == 0, "a connected client gets the connectionless disconnect only");
        }
        // a packet from a client the server does not know is answered with "disconnect"
        using (var w = new World(NetKind.Pair, seed))
        {
            T6NetClientEndpoint c = w.Connect(1);
            w.RunUntil(() => Done(w, 0, 1), 10_000);
            GoActive(w);
            w.Server.DropClient(0, "EXE_X", false);
            w.Host.Time = w.Time += 5000;
            w.Server.Frame();
            r.Check(w.Server.Clients[0].State == 0, "slot freed");
            string? reason = null;
            c.Disconnected += t => reason = t;
            c.SendUplink(w.Time);
            w.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 2000);
            r.Check(reason == "EXE_DISCONNECTED", "a client the server no longer has is told to disconnect: " + reason);
        }
    }

    // ------------------------------------------------------------------ fuzz

    static void Fuzz(T6MsgDeltaTests.Rig r, int seed)
    {
        var rng = new Random(seed ^ 0x5eed);
        string valid = "\\protocol\\" + T6NetProtocol.Version + "\\netfieldchk\\" + T6NetProtocol.NetFieldChecksum + "\\sessionmode\\1";
        string[] commands = ["getchallenge", "connect", "stats", "steamAuth", "disconnect", "rcon", "getstatus", "getinfo", "challengeResponse", "connectResponse", "requeststats", "statresponse", "steamAuthReq", "error", "print", ""];

        byte[] Make(bool bin)
        {
            using var ms = new MemoryStream();
            ms.Write([0xff, 0xff, 0xff, 0xff]);
            if (rng.Next(20) == 0)
            {
                var junk = new byte[rng.Next(0, 80)];
                rng.NextBytes(junk);
                ms.Write(junk);
                return ms.ToArray();
            }
            string cmd = commands[rng.Next(commands.Length)];
            string text = cmd;
            switch (rng.Next(4))
            {
                case 0: text += " " + rng.Next(); break;
                case 1: text += " \"" + valid + "\\challenge\\" + rng.Next(3) + "\\qport\\" + rng.Next(0, 70000) + "\\xuid\\" + rng.Next().ToString("x") + "\\name\\" + (char)rng.Next(32, 127) + "x\"" + (rng.Next(2) == 0 ? "" : "\\z\\" + (char)rng.Next(0, 256)); break;
                case 2: text += "\n" + (char)rng.Next(0, 256) + (char)rng.Next(0, 256); break;
                default: break;
            }
            ms.Write(Encoding.Latin1.GetBytes(text));
            if (bin || rng.Next(3) == 0)
            {
                ms.WriteByte(0);
                var tail = new byte[rng.Next(0, 90)];
                rng.NextBytes(tail);
                if (tail.Length >= 10 && rng.Next(2) == 0)
                {
                    tail[8] = (byte)rng.Next(0, 4); // plausible lengths
                    tail[9] = 0;
                }
                ms.Write(tail);
            }
            return ms.ToArray();
        }

        // the server, strict and with the challenge off (so the slot logic runs); fake clients from 12 addresses
        foreach (bool strict in new[] { true, false })
        {
            var host = new Host();
            var cfg = new T6SvNetConfig { MaxClients = 6, ChallengeSeed = seed, ChallengeForInProcess = strict, Authenticator = new T6ScriptedJoinAuthenticator(() => host.Time, (_, _) => true) };
            var server = new T6NetServerEndpoint(new NullTransport(), host, cfg);
            int active = 0;
            for (int i = 0; i < 10_000; ++i)
            {
                host.Time += rng.Next(0, 3000);
                byte[] pkt;
                if (rng.Next(10) == 0)
                {
                    pkt = new byte[rng.Next(0, 200)];
                    rng.NextBytes(pkt);
                    if (pkt.Length > 6 && rng.Next(2) == 0)
                    {
                        pkt[0] = 0;
                        pkt[1] = 0;
                        pkt[2] = 0;
                        pkt[3] = 0;
                    }
                }
                else
                {
                    pkt = Make(false);
                }
                T6NetAddress from = T6NetAddress.InProcess(rng.Next(12));
                server.ProcessDatagram(from, pkt);
                if (i % 50 == 0)
                {
                    foreach (T6RemoteClient c in server.Clients)
                        if (c.State == 3 && rng.Next(3) == 0)
                            c.State = 5;
                    server.Frame();
                }
                if (rng.Next(200) == 0)
                    server.DropClient(rng.Next(-1, 8), "fuzz", rng.Next(2) == 0);
            }
            foreach (T6RemoteClient c in server.Clients)
                if (c.State > 1)
                    ++active;
            r.Check(server.InternalFaults == 0, "fuzz server (" + (strict ? "strict" : "no challenge") + "): no internal fault, 10000 datagrams: " + server.LastFault);
            r.Check(server.Datagrams == 10_000 && server.Executor.InternalFaults == 0, "fuzz server: counters (accepted " + server.Accepted + ", refused " + server.Refused + ", clients " + active + ")");
            if (!strict)
                r.Check(server.Accepted > 0, "the connect fuzz without a challenge reached the slot logic (accepted " + server.Accepted + ")");
        }

        // the client: connect, feed junk and structured replies, reconnect whenever it gives up
        var client = new T6NetClientEndpoint { ConnectionAttempts = 1000 };
        var nul = new NullTransport();
        T6NetAddress server0 = T6NetAddress.InProcess(0);
        int time = 100_000, reconnects = 0;
        client.Connect(nul, server0, Id(1, seed), 5, time);
        for (int i = 0; i < 10_000; ++i)
        {
            time += rng.Next(0, 500);
            if (client.State == T6ClientConnectState.Disconnected)
            {
                ++reconnects;
                client.Connect(nul, server0, Id(1, seed), 5, time);
            }
            byte[] pkt = Make(rng.Next(4) == 0);
            if (rng.Next(6) == 0)
            {
                pkt = new byte[rng.Next(0, 3000)];
                rng.NextBytes(pkt);
            }
            if (rng.Next(5) == 0 && pkt.Length > 12)
            {
                // steer: plausible commands for the current state
                string[] good = ["challengeResponse 77", "connectResponse", "requeststats", "statresponse 0", "statresponse 5", "steamAuthReq\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008", "disconnect EXE_X", "error\nEXE_Y", "print\nhello"];
                pkt = [0xff, 0xff, 0xff, 0xff, .. Encoding.Latin1.GetBytes(good[rng.Next(good.Length)])];
            }
            T6NetAddress from = rng.Next(5) == 0 ? T6NetAddress.InProcess(rng.Next(1, 4)) : server0;
            client.ProcessDatagram(from, pkt);
            if (i % 7 == 0)
                client.Frame(time);
            if (i % 11 == 0)
                client.SendUplink(time);
        }
        r.Check(client.InternalFaults == 0, "fuzz client: no internal fault (reconnected " + reconnects + " times)");
    }

    // ------------------------------------------------------------------ resend under loss

    static void Loss(T6MsgDeltaTests.Rig r, int seed)
    {
        for (int run = 0; run < 4; ++run)
        {
            int s = seed + run * 101;
            using var w = new World(run % 2 == 0 ? NetKind.Pair : NetKind.Hub, s, 20);
            T6ConnectIdentity id = Id(1, s);
            T6NetClientEndpoint c = w.Connect(1, id, attempts: 60);
            bool ok = w.RunUntil(() => Done(w, 0, 1), 240_000);
            T6RemoteClient rc = w.Server.Clients[0];
            var cond = (T6ConditionedDatagram)w.ServerTransport;
            r.Check(ok, "loss run " + run + ": handshake + stats complete under 20% loss in both directions (client " + c.State + ", error " + c.LastError + ", server lost " + cond.Lost + "/" + cond.Sent + ", stats packets " + w.Server.StatsPackets + ")");
            if (!ok)
                continue;
            r.Check(w.Host.StatsDone.Count >= 1 && w.Host.StatsDone[^1].Stats.AsSpan().SequenceEqual(id.Stats), "loss run " + run + ": the stats image is intact");
            r.Check(w.Host.Connects.All(x => x.Slot == 0) && rc.State == 3 && rc.Xuid == id.Xuid, "loss run " + run + ": one slot, one client");
            r.Check(c.NetchanReady && cond.Lost > 0, "loss run " + run + ": packets were really lost (" + cond.Lost + ")");
            // the data path survives too
            GoActive(w);
            int got = 0;
            c.ServerMessage = m => ++got;
            var raw = new byte[32];
            for (int k = 0; k < 6; ++k)
            {
                w.Server.SendMessage(0, raw);
                w.RunUntil(() => false, 100);
            }
            r.Check(got >= 1, "loss run " + run + ": server messages still arrive (" + got + " of 6)");
        }
    }

    // ------------------------------------------------------------------ the command

    public static int Run(string[] args)
    {
        int seed = 20241203;
        for (int i = 0; i < args.Length - 1; ++i)
            if (args[i] == "--seed")
                seed = int.Parse(args[i + 1]);
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig, int> Run)[]
        {
            ("netfield checksum, info strings", Keys),
            ("handshake over the in-process pair", HandshakePair),
            ("handshake over UDP loopback", HandshakeUdp),
            ("refusals with the retail texts", Refusals),
            ("platform authenticator (steamAuthReq / steamAuth)", Authenticator),
            ("reconnect, slot reuse, zombies", Reconnect),
            ("timeouts", Timeouts),
            ("disconnect both ways", Disconnects),
            ("fuzz 10k connectionless", Fuzz),
            ("resend under 20% loss", Loss),
        };
        foreach (var (name, run) in steps)
        {
            long t0 = Clock.ElapsedMilliseconds;
            int before = rig.Failures;
            try
            {
                run(rig, seed);
            }
            catch (Exception e)
            {
                rig.Check(false, name + ": exception " + e);
            }
            Console.WriteLine("net-connect: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED") + " (" + (Clock.ElapsedMilliseconds - t0) + " ms)");
        }
        rig.Check(Clock.ElapsedMilliseconds < 60_000, "the whole run must end within 60 s");
        Console.WriteLine("net-connect: " + rig.Checks + " checks, " + rig.Failures + " failures, seed " + seed);
        return rig.Failures == 0 ? 0 : 1;
    }
}
