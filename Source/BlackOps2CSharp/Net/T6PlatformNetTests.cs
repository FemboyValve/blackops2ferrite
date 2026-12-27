using System.Diagnostics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the game netchan over the engine's connections (task G2 E2): no game install, no engine host.
//   BlackOps2CSharpTests net-platform [--seed N]
// Two fake online users share one T6FakeOnlineHub (an in-process hub with the engine's connection semantics: connect needs a listener, the accept
// policy decides inside Pump, unreliable datagrams obey the 1200 byte limit and the seeded loss, the remote identity is transport proven). The
// server is a T6NetServerEndpoint over a listening T6PlatformDatagram, the client a T6NetClientEndpoint over a dialing one: the SAME handshake / netchan /
// uplink code the UDP and in-process tests run (net-connect, net-chan, net-uplink; net-remote runs it under a whole game).
// Sections: the platform address and the `connect` text form; the handshake with the stats upload (oversize OOB datagrams on the reliable lane), server
// messages, a 60000 byte message fragmented at the 1200 byte cap (also under loss) and an uplink command; the netchan's per-transport fragment size;
// the connect string's identity against the transport's (mismatch, unclaimed, unauthenticated); the accept policy (session members, AllowUser, the
// AcceptUser hook, the dev switch, the engine's own refusal); a transport-authenticated join that skips steamAuth; UDP and platform clients on one server.
// ============================================================================

public static class T6PlatformNetTests
{
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static int hubCounter;

    sealed class Host : T6NetHostBase
    {
        public int Time = 100_000;
        public readonly List<(int Slot, string Info, bool Local)> Connects = [];
        public readonly List<(int Slot, string Reason)> Drops = [];
        public readonly List<byte[]> StatsDone = [];
        public readonly List<int> Authorized = [];
        public readonly List<string> Commands = [];

        public override int ServerTimeMs => Time;

        public override string? DirectConnect(int slot, string userinfo, bool localAddress)
        {
            Connects.Add((slot, userinfo, localAddress));
            return null;
        }

        public override void DropClient(int slot, string reason) => Drops.Add((slot, reason));
        public override void StatsReceived(int slot, byte[] stats, int packetCount) => StatsDone.Add((byte[])stats.Clone());
        public override void ClientAuthorized(int slot) => Authorized.Add(slot);
        public override void ExecuteClientCommand(int slot, string line, bool clientOk, bool fromOldServer) => Commands.Add(line);
    }

    /// <summary>A server (host user) and one platform client (client user) over one fake hub, stepped in simulated time.</summary>
    sealed class PNet : IDisposable
    {
        public readonly T6FakeOnlineHub Hub;
        public readonly T6FakeOnline HostOnline, ClientOnline;
        public readonly Host Host = new();
        public readonly T6PlatformDatagram ServerDg, ClientDg;
        public readonly T6NetServerEndpoint Server;
        public readonly T6NetAddress ServerAddress;
        public readonly OnlineUserId ClientUser;
        public readonly T6ConnectIdentity Identity;
        public T6NetClientEndpoint? Client;
        public readonly List<T6NetClientEndpoint> Extra = [];
        public int Time = 100_000;
        public Action? OnStep;
        readonly T6UdpDatagram? udpServer;

        public PNet(int seed, T6SvNetConfig? cfg = null, bool members = true, bool acceptMembersOnly = true, bool authenticated = true,
            Action<T6PlatformDatagram>? serverSetup = null, T6UdpDatagram? udp = null)
        {
            udpServer = udp;
            Hub = new T6FakeOnlineHub("net-platform-" + ++hubCounter, (uint)seed) { AutoStepOnPump = false, AcceptMembersOnly = acceptMembersOnly, TransportAuthenticated = authenticated };
            HostOnline = Hub.Attach("host");
            ClientOnline = Hub.Attach("client");
            ClientUser = ClientOnline.UserId!.Value;
            ServerDg = T6PlatformDatagram.Open(HostOnline, listen: true).Value!;
            ClientDg = T6PlatformDatagram.Open(ClientOnline, listen: false).Value!;
            ServerDg.ClockMs = ClientDg.ClockMs = () => Time;
            if (members)
            {
                var session = HostOnline.CreateSession(OnlineSessionKind.Match, new OnlineSessionSettings()).Value!;
                ClientOnline.JoinSession(session.Id);
                ServerDg.AcceptSessionMembers(session.Id);
            }
            serverSetup?.Invoke(ServerDg);
            cfg ??= new T6SvNetConfig();
            cfg.ChallengeSeed ??= seed;
            cfg.MaxClients = 4;
            IT6Datagram transport = udp is null ? ServerDg : new T6CompositeDatagram((T6NetAddressKind.Platform, ServerDg), (T6NetAddressKind.Udp, udp));
            Server = new T6NetServerEndpoint(transport, Host, cfg);
            T6PlatformAddress.TryEncode(HostOnline.UserId!.Value, T6PlatformAddress.GamePurpose, out ServerAddress);
            var rng = new Random(seed * 17 + 3);
            var stats = new byte[T6StatsUplinkClient.BufferSize];
            rng.NextBytes(stats.AsSpan(0, 5 * T6StatsUplinkClient.PacketSize));
            ulong id = T6PlatformAddress.ToXuid(ClientUser);
            Identity = new T6ConnectIdentity
            {
                Xuid = id,
                SteamId = id,
                AuthTicket = [1, 2, 3, 4],
                UserInfo = "\\name\\PlatformPlayer\\rate\\5000",
                Stats = stats,
                StatsPacketCount = 5,
            };
        }

        public ulong ClientId => T6PlatformAddress.ToXuid(ClientUser);

        /// <summary>CL_Connect_f over the platform; the claimed ids default to the client user's own.</summary>
        public T6NetClientEndpoint ConnectClient(ulong? claimXuid = null, ulong? claimSteam = null, int qport = 1001)
        {
            Identity.Xuid = claimXuid ?? ClientId;
            Identity.SteamId = claimSteam ?? ClientId;
            Client = new T6NetClientEndpoint();
            Client.Connect(ClientDg, ServerAddress, Identity, qport, Time);
            return Client;
        }

        public void Step(int ms = 20)
        {
            Time += ms;
            if (udpServer is not null)
                Thread.Sleep(1);
            Hub.Step();
            HostOnline.Pump();
            ClientOnline.Pump();
            Host.Time = Time;
            Client?.Frame(Time);
            foreach (T6NetClientEndpoint extra in Extra)
                extra.Frame(Time);
            Server.Frame();
            OnStep?.Invoke();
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

        public bool Done() => Client is { State: T6ClientConnectState.Connected } c && c.Stats.Done && Host.StatsDone.Count >= 1;

        public void GoActive(int slot = 0)
        {
            Server.Clients[slot].State = 5;
            Client!.Uplink.ServerId = Host.ServerId;
            Client.SetCgameState(T6ClientConnectState.Active);
        }

        public void Dispose()
        {
            ServerDg.Dispose();
            ClientDg.Dispose();
            HostOnline.Dispose();
            ClientOnline.Dispose();
            udpServer?.Dispose();
        }
    }

    // ------------------------------------------------------------------ the address and its text form

    static void Addresses(T6MsgDeltaTests.Rig r, int seed)
    {
        OnlineUserId local = OnlineUserId.LocalFor("FAKE", "alice");
        r.Check(T6PlatformAddress.TryEncode(local, T6PlatformAddress.GamePurpose, out T6NetAddress a) && a.Kind == T6NetAddressKind.Platform && a.Purpose == T6PlatformAddress.GamePurpose, "a LOCAL user encodes to a platform address");
        r.Check(T6PlatformAddress.TryDecode(a, out OnlineUserId back) && back == local, "the address decodes to the same user");
        T6PlatformAddress.TryEncode(local, T6PlatformAddress.GamePurpose, out T6NetAddress a2);
        r.Check(a == a2 && a.GetHashCode() == a2.GetHashCode(), "the same user gives an equal address");
        Span<byte> eight = stackalloc byte[8];
        local.GetBytes().CopyTo(eight);
        var steamLike = new OnlineUserId("STEAM", eight, "x");
        T6PlatformAddress.TryEncode(steamLike, T6PlatformAddress.GamePurpose, out T6NetAddress s);
        r.Check(s != a && T6PlatformAddress.ToXuid(steamLike) == T6PlatformAddress.ToXuid(local), "the same id bytes on another platform are another address with the same xuid");
        r.Check(!T6PlatformAddress.TryDecode(T6NetAddress.InProcess(1), out _) && !T6PlatformAddress.TryDecode(T6NetAddress.Udp(System.Net.IPAddress.Loopback, 5), out _), "a non-platform address does not decode");

        ulong steamId = 76561198012345678UL;
        string text = "STEAM:" + steamId;
        r.Check(T6PlatformAddress.IsPlatformEndpoint(text) && T6PlatformAddress.TryParse(text, out OnlineUserId steam) && steam.Platform == "STEAM" && T6PlatformAddress.ToXuid(steam) == steamId, "STEAM:<decimal> parses to the steam id");
        r.Check(T6PlatformAddress.Format(steam) == text, "STEAM text round trip: " + T6PlatformAddress.Format(steam));
        string localText = T6PlatformAddress.Format(local);
        r.Check(localText.StartsWith("LOCAL:", StringComparison.Ordinal) && T6PlatformAddress.IsPlatformEndpoint(localText) && T6PlatformAddress.TryParse(localText, out OnlineUserId parsedLocal) && parsedLocal == local, "LOCAL:<hex> round trip: " + localText);
        r.Check(T6PlatformAddress.TryParse("local:" + Convert.ToHexString(local.GetBytes()).ToLowerInvariant(), out OnlineUserId lower) && lower == local, "the platform name and the hex are case insensitive");
        r.Check(!T6PlatformAddress.IsPlatformEndpoint("127.0.0.1:28960") && !T6PlatformAddress.IsPlatformEndpoint("localhost:28960") && !T6PlatformAddress.IsPlatformEndpoint("example.org:80") && !T6PlatformAddress.IsPlatformEndpoint("10.0.0.5"),
            "ip:port and host:port stay UDP");
        r.Check(!T6PlatformAddress.TryParse("STEAM:", out _) && !T6PlatformAddress.TryParse("STEAM:abc", out _) && !T6PlatformAddress.TryParse("LOCAL:zz", out _) && !T6PlatformAddress.TryParse("nocolon", out _) && !T6PlatformAddress.TryParse("STEAM:0", out _), "bad endpoint texts are refused");
        // The text <-> id round trip is exact for ids whose bytes are not a palindrome: LOCAL (an engine id with asymmetric bytes) and STEAM, in both digit orders.
        var engineLike = new OnlineUserId("LOCAL", new byte[] { 0x65, 0x6D, 0x01, 0x26, 0x17, 0x4E, 0xC2, 0xFE }, "FEC24E1726016D65");
        r.Check(T6PlatformAddress.Format(engineLike) == "LOCAL:656D0126174EC2FE" && T6PlatformAddress.TryParse(T6PlatformAddress.Format(engineLike), out OnlineUserId engineBack) &&
            engineBack.GetBytes().SequenceEqual(engineLike.GetBytes()) && T6PlatformAddress.ToXuid(engineBack) == 0xFEC24E1726016D65UL, "LOCAL:<hex> keeps the id bytes in order (the xuid of that id reads FEC24E1726016D65)");
        var steamBytes = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(steamBytes, 76561198012345678UL);
        var steamEngine = new OnlineUserId("STEAM", steamBytes);
        r.Check(T6PlatformAddress.TryParse(T6PlatformAddress.Format(steamEngine), out OnlineUserId steamBack) && steamBack.GetBytes().SequenceEqual(steamBytes), "STEAM:<decimal> keeps the id bytes");
        var other = new OnlineUserId("XBOX", Enumerable.Range(1, 20).Select(i => (byte)i).ToArray());
        r.Check(T6PlatformAddress.TryEncode(other, 1, out T6NetAddress ox) && T6PlatformAddress.TryDecode(ox, out OnlineUserId ob) && ob == other && T6PlatformAddress.ToXuid(other) != 0, "a longer id round trips and folds to a non-zero xuid");
        r.Check(!T6PlatformAddress.TryEncode(new OnlineUserId("LONGPLATFORMNAMEX", [1]), 1, out _) && !T6PlatformAddress.TryEncode(default, 1, out _), "an id that does not fit / an invalid id is refused");
    }

    // ------------------------------------------------------------------ handshake, messages, fragmentation, uplink

    /// <summary>The decoded message begins with <paramref name="expected"/> (the Huffman pass may pad the tail).</summary>
    static bool StartsWith(byte[] actual, byte[] expected) => actual.Length >= expected.Length && actual.AsSpan(0, expected.Length).SequenceEqual(expected);

    static byte[] RandomBytes(Random rng, int n)
    {
        var b = new byte[n];
        rng.NextBytes(b);
        return b;
    }

    /// <summary>Server -> client reliable fragmentation of <paramref name="payload"/>; true when the client got it byte for byte.</summary>
    static bool BigTransfer(PNet n, T6RemoteClient rc, byte[] payload, int maxMs, out int fragments)
    {
        byte[]? got = null;
        n.Client!.ServerMessage = m => got = m.ToArray();
        int before = rc.Netchan.FragmentsSent;
        n.OnStep = () =>
        {
            for (int i = 0; i < 4 && rc.Netchan.UnsentFragments; ++i)
                rc.Netchan.TransmitNextFragment();
        };
        bool sent = rc.Netchan.Transmit(payload, reliable: true);
        bool ok = n.RunUntil(() => got is not null && !rc.Netchan.UnsentFragments, maxMs);
        n.OnStep = null;
        n.Client.ServerMessage = null;
        fragments = rc.Netchan.FragmentsSent - before;
        return sent && ok && got!.AsSpan().SequenceEqual(payload);
    }

    static void Session(T6MsgDeltaTests.Rig r, int seed)
    {
        var rng = new Random(seed);
        using var n = new PNet(seed);
        T6NetClientEndpoint c = n.ConnectClient();
        bool ok = n.RunUntil(n.Done, 30_000);
        r.Check(ok, "handshake and stats upload complete over the platform (state " + c.State + ", error " + c.LastError + ", refusal " + n.Server.LastRefusal + ", policy refused " + n.ServerDg.PolicyRefused + ")");
        if (!ok)
            return;
        T6RemoteClient rc = n.Server.Clients[0];
        r.Check(n.Host.StatsDone[^1].AsSpan().SequenceEqual(n.Identity.Stats), "the stats image is intact (its 1238 byte packets travelled on the reliable lane)");
        r.Check(n.ClientDg.ReliableSent >= 5 && n.ClientDg.Oversize == n.ClientDg.ReliableSent, "only the stats packets were oversize: " + n.ClientDg.ReliableSent);
        r.Check(rc.Address.Kind == T6NetAddressKind.Platform && T6PlatformAddress.TryDecode(rc.Address, out OnlineUserId peer) && peer == n.ClientUser, "the slot's address is the client's platform address");
        r.Check(rc.Xuid == n.ClientId && rc.SteamId == n.ClientId && rc.VerifiedByTransport, "the claimed xuid / steamid equal the transport's: verified");
        r.Check(n.Server.IdentityRefused == 0 && n.Host.Connects.Count == 1 && !n.Host.Connects[0].Local, "one connect, not a local address");
        r.Check(rc.Netchan.FragmentBytes == 1188 && c.Netchan.FragmentBytes == 1188, $"both netchans fragment at 1200 - 12 = 1188 (server {rc.Netchan.FragmentBytes}, client {c.Netchan.FragmentBytes})");
        n.GoActive();

        // a small and a medium server message (the Huffman step like SV_SendMessageToClient), both directions of the pipe
        var received = new List<byte[]>();
        c.ServerMessage = m =>
        {
            var raw = new byte[T6SnapshotWire.MaxMessage + 32];
            int len = T6Netchan.UnpackMessage(m, raw);
            received.Add(len < 0 ? [] : raw.AsSpan(0, len).ToArray());
        };
        byte[] small = RandomBytes(rng, 40);
        byte[] medium = new byte[9000];
        medium[0] = 9; medium[1] = 8; medium[2] = 7; medium[3] = 6;
        for (int i = 4; i < medium.Length; ++i)
            medium[i] = rng.Next(5) == 0 ? (byte)rng.Next(256) : (byte)0;
        n.Server.SendMessage(0, small);
        n.Server.SendMessage(0, medium, reliable: true);
        n.OnStep = () =>
        {
            for (int i = 0; i < 4 && rc.Netchan.UnsentFragments; ++i)
                rc.Netchan.TransmitNextFragment();
        };
        n.RunUntil(() => received.Count >= 2, 5000);
        n.OnStep = null;
        r.Check(received.Count >= 2 && StartsWith(received[0], small) && StartsWith(received[1], medium), "a small and a fragmented 9000 byte server message arrive intact (" + received.Count + " messages)");
        c.ServerMessage = null;

        // the 60000 byte gamestate: 51 fragments at 1188, none above the cap (an oversize datagram would be counted)
        long oversizeBefore = n.ServerDg.Oversize;
        byte[] big = RandomBytes(rng, 60000);
        bool bigOk = BigTransfer(n, rc, big, 20_000, out int fragments);
        r.Check(bigOk, "a 60000 byte message crosses the platform byte for byte");
        r.Check(fragments >= (60000 + 1187) / 1188 && fragments <= 70, $"it took {fragments} fragments (>= 51: 1188 byte pieces)");
        r.Check(n.ServerDg.Oversize == oversizeBefore && n.ClientDg.Oversize == n.ClientDg.ReliableSent, "no netchan datagram exceeded the 1200 byte cap (the reliable-lane fallback was not used)");

        // the same under 10% loss of unreliable datagrams (the fragments are acknowledged and resent)
        n.Hub.DatagramLossPercent = 10;
        byte[] big2 = RandomBytes(rng, 60000);
        bool lossOk = BigTransfer(n, rc, big2, 120_000, out int lossFragments);
        r.Check(lossOk && n.Hub.DatagramsDropped > 0, $"60000 bytes under 10% loss: arrived={lossOk}, {lossFragments} fragments, {n.Hub.DatagramsDropped} datagrams dropped");
        n.Hub.DatagramLossPercent = 0;

        // the uplink: a reliable client command in a clc packet over the platform
        c.Uplink.AddReliableCommand("say platform hello");
        c.SendUplink(n.Time);
        bool cmd = n.RunUntil(() => n.Host.Commands.Contains("say platform hello"), 3000);
        r.Check(cmd && rc.State == 5, "the client's command reaches the host through the uplink (state " + rc.State + ", commands " + n.Host.Commands.Count + ")");
        r.Check(n.Server.InternalFaults == 0 && c.InternalFaults == 0 && n.Server.Dropped == 0, "no fault, no drop");

        // the client leaves: the reliable "disconnect" command (three packets) drops it once
        c.Disconnect(n.Time);
        n.RunUntil(() => rc.State == 1, 3000);
        r.Check(rc.State == 1 && n.Host.Drops.Count == 1 && n.Host.Drops[0].Reason == "EXE_DISCONNECTED", "the client's disconnect drops the slot once");
        r.Check(!n.ClientDg.Send(T6NetAddress.InProcess(1), [1, 2, 3]) && !n.ClientDg.Send(T6NetAddress.Udp(System.Net.IPAddress.Loopback, 9), [1]), "the platform datagram refuses other address kinds");
    }

    // ------------------------------------------------------------------ the netchan's fragment size follows the transport

    sealed class Capped(IT6Datagram inner, int max) : IT6Datagram
    {
        public int Violations, Largest;
        public int MaxPayload => max;
        public int MaxPayloadFor(in T6NetAddress to) => max;

        public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
        {
            Largest = Math.Max(Largest, data.Length);
            if (data.Length > max)
            {
                ++Violations;
                return false;
            }
            return inner.Send(to, data);
        }

        public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from) => inner.TryReceive(buffer, out length, out from);
    }

    static void FragmentSizes(T6MsgDeltaTests.Rig r, int seed)
    {
        var rng = new Random(seed + 5);
        foreach (int cap in new[] { 1200, 600, 300 })
        {
            var pair = new T6InProcessDatagramPair(1024, 2048);
            var sendSide = new Capped(pair.A, cap);
            var ackSide = new Capped(pair.B, cap);
            var s = new T6Netchan();
            var c = new T6Netchan();
            s.Setup(T6NetSrc.Server, sendSide, pair.B.LocalAddress, 7);
            c.Setup(T6NetSrc.Client1, ackSide, pair.A.LocalAddress, 7);
            int expect = cap - T6Netchan.FragmentHeaderBytes;
            r.Check(s.FragmentBytes == expect && c.FragmentBytes == expect, $"cap {cap}: fragment size {s.FragmentBytes} = {expect}");
            byte[] payload = RandomBytes(rng, 9000);
            var msg = new T6NetMessage(0x10000 + 64);
            byte[]? got = null;
            s.Transmit(payload, true);
            for (int round = 0; round < 2000 && got is null; ++round)
            {
                while (pair.B.TryReceive(msg.Data, out int len, out _))
                {
                    msg.CurSize = len;
                    if (c.Process(msg))
                        got = msg.Payload.ToArray();
                }
                while (pair.A.TryReceive(msg.Data, out int len, out _))
                {
                    msg.CurSize = len;
                    s.Process(msg);
                }
                if (s.UnsentFragments)
                    s.TransmitNextFragment();
            }
            r.Check(got is not null && got.AsSpan().SequenceEqual(payload), $"cap {cap}: 9000 bytes arrive intact");
            r.Check(sendSide.Violations == 0 && ackSide.Violations == 0 && sendSide.Largest <= cap, $"cap {cap}: the largest datagram was {sendSide.Largest}");

            // a packet that fits one fragment goes out whole (the unfragmented path is capped too)
            byte[] edge = RandomBytes(rng, expect - 1);
            var cap2 = new Capped(pair.A, cap);
            var t = new T6Netchan();
            t.Setup(T6NetSrc.Server, cap2, pair.B.LocalAddress, 7);
            r.Check(t.Transmit(edge, false) && cap2.Violations == 0 && !t.UnsentFragments, $"cap {cap}: a message below the fragment size is one datagram of {cap2.Largest}");
        }
        // UDP and the in-process pair keep the retail 1232
        var plain = new T6Netchan();
        plain.Setup(T6NetSrc.Server, new T6InProcessDatagramPair().A, T6NetAddress.InProcess(1), 3);
        r.Check(plain.FragmentBytes == T6Netchan.FragmentSize && T6Netchan.FragmentSize == 1232, "a transport without a limit keeps the retail fragment size 1232");
    }

    // ------------------------------------------------------------------ identity

    static void Identity(T6MsgDeltaTests.Rig r, int seed)
    {
        // a claimed xuid that is not the transport's
        using (var n = new PNet(seed))
        {
            T6NetClientEndpoint c = n.ConnectClient(claimXuid: 0x0110000100001234UL);
            bool ended = n.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 10_000);
            r.Check(ended && c.LastError == "PLATFORM_STEAM_CONNECT_FAIL", "a wrong xuid is refused: " + c.LastError);
            r.Check(n.Server.IdentityRefused == 1 && n.Host.Connects.Count == 0 && n.Server.ConnectedCount == 0, "nothing reached the game (refused " + n.Server.IdentityRefused + ")");
        }
        // a wrong steamid next to a right xuid
        using (var n = new PNet(seed))
        {
            T6NetClientEndpoint c = n.ConnectClient(claimSteam: 76561198000000001UL);
            n.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 10_000);
            r.Check(c.LastError == "PLATFORM_STEAM_CONNECT_FAIL" && n.Host.Connects.Count == 0, "a wrong steamid is refused too");
        }
        // no claim at all
        using (var n = new PNet(seed))
        {
            T6NetClientEndpoint c = n.ConnectClient(claimXuid: 0, claimSteam: 0);
            n.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 10_000);
            r.Check(c.LastError == "PLATFORM_STEAM_CONNECT_FAIL" && n.Host.Connects.Count == 0, "a connect that claims no id is refused");
        }
        // either id alone may be claimed, as long as it is the transport's
        using (var n = new PNet(seed))
        {
            n.ConnectClient(claimSteam: 0);
            bool ok = n.RunUntil(n.Done, 20_000);
            r.Check(ok && n.Server.Clients[0].VerifiedByTransport, "the xuid alone, equal to the transport's, is enough");
        }
        // a transport that proves nothing: refused, unless the config says dev
        using (var n = new PNet(seed, authenticated: false, serverSetup: dg => dg.AcceptAnyone = true))
        {
            T6NetClientEndpoint c = n.ConnectClient();
            n.RunUntil(() => c.State == T6ClientConnectState.Disconnected, 10_000);
            r.Check(c.LastError == "PLATFORM_STEAM_CONNECT_FAIL" && n.Server.IdentityRefused == 1 && n.Host.Connects.Count == 0, "an unauthenticated platform peer is refused by default");
        }
        using (var n = new PNet(seed, new T6SvNetConfig { RequireVerifiedPlatformIdentity = false }, authenticated: false, serverSetup: dg => dg.AcceptAnyone = true))
        {
            n.ConnectClient();
            bool ok = n.RunUntil(n.Done, 20_000);
            r.Check(ok && !n.Server.Clients[0].VerifiedByTransport && n.Server.IdentityRefused == 0, "with RequireVerifiedPlatformIdentity off (dev) the unauthenticated peer joins, unverified");
        }
        // the honest join after the refusals above: verified
        using (var n = new PNet(seed))
        {
            n.ConnectClient();
            r.Check(n.RunUntil(n.Done, 20_000) && n.ServerDg.TryGetVerifiedId(n.Server.Clients[0].Address, out ulong id) && id == n.ClientId, "the transport reports the verified id of the joined peer");
        }
    }

    // ------------------------------------------------------------------ accept policy

    static void Policy(T6MsgDeltaTests.Rig r, int seed)
    {
        // the engine's own rule first: a non-member the host did not vouch for cannot even connect
        using (var n = new PNet(seed, members: false))
        {
            T6NetClientEndpoint c = n.ConnectClient();
            n.RunUntil(() => n.ClientDg.ConnectFailures >= 1, 3000);
            r.Check(n.ClientDg.ConnectFailures >= 1 && n.Host.Connects.Count == 0, "the engine refuses a non-member before the game sees it: " + n.ClientDg.LastConnectError);
            n.ServerDg.AllowUser(n.ClientUser);   // vouches to the engine AND to the policy
            bool ok = n.RunUntil(n.Done, 30_000);
            r.Check(ok, "after AllowUser the client joins (state " + c.State + ")");
        }
        // the game's policy: the engine lets everybody through, the policy decides
        using (var n = new PNet(seed, members: false, acceptMembersOnly: false))
        {
            T6NetClientEndpoint c = n.ConnectClient();
            n.RunUntil(() => n.ServerDg.PolicyRefused >= 2, 9000);   // the client redials with every getchallenge resend
            r.Check(n.ServerDg.PolicyRefused >= 1 && n.Host.Connects.Count == 0 && c.State == T6ClientConnectState.Connecting, $"no member, no allowed user, no hook: refused {n.ServerDg.PolicyRefused} times, the client stays connecting");
            n.ServerDg.AllowUser(n.ClientUser);
            r.Check(n.RunUntil(n.Done, 30_000), "an allowed user is accepted on its next dial");
        }
        // the hook of the go flow
        using (var n = new PNet(seed, members: false, acceptMembersOnly: false))
        {
            int asked = 0;
            OnlineUserId? lastAsked = null;
            n.ServerDg.AcceptUser = u => { ++asked; lastAsked = u; return u == n.ClientUser; };
            n.ConnectClient();
            bool ok = n.RunUntil(n.Done, 30_000);
            r.Check(ok && asked >= 1 && lastAsked == n.ClientUser, "the AcceptUser hook decides (asked " + asked + " times)");
        }
        using (var n = new PNet(seed, members: false, acceptMembersOnly: false))
        {
            n.ServerDg.AcceptUser = _ => false;
            T6NetClientEndpoint c = n.ConnectClient();
            n.RunUntil(() => n.ServerDg.PolicyRefused >= 1, 5000);
            r.Check(n.ServerDg.PolicyRefused >= 1 && c.State == T6ClientConnectState.Connecting && n.Host.Connects.Count == 0, "a hook that says no keeps the peer out");
        }
        // the dev switch
        using (var n = new PNet(seed, members: false, acceptMembersOnly: false, serverSetup: dg => dg.AcceptAnyone = true))
        {
            n.ConnectClient();
            r.Check(n.RunUntil(n.Done, 30_000) && n.ServerDg.PolicyRefused == 0, "AcceptAnyone accepts a stranger");
        }
        // session members: a registered session admits its members, and only while it is registered
        using (var n = new PNet(seed))
        {
            n.ConnectClient();
            r.Check(n.RunUntil(n.Done, 30_000) && n.ServerDg.Accepted >= 1, "a member of the registered session is accepted");
        }
        using (var n = new PNet(seed, serverSetup: dg => { }))
        {
            var sessions = n.Hub.SessionIds;
            n.ServerDg.StopAcceptingSessionMembers(sessions[0]);
            T6NetClientEndpoint c = n.ConnectClient();
            n.RunUntil(() => n.ServerDg.PolicyRefused >= 1, 5000);
            r.Check(n.ServerDg.PolicyRefused >= 1 && n.Host.Connects.Count == 0 && c.State == T6ClientConnectState.Connecting, "a session no longer registered admits nobody");
        }
    }

    // ------------------------------------------------------------------ a transport-authenticated join skips steamAuth

    static void SkipAuth(T6MsgDeltaTests.Rig r, int seed)
    {
        // an authenticator that would reject everybody: the platform join never asks it
        {
            PNet? holder = null;
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (_, _) => false, 100);
            using var n = new PNet(seed, new T6SvNetConfig { Authenticator = auth });
            holder = n;
            T6NetClientEndpoint c = n.ConnectClient();
            bool ok = n.RunUntil(n.Done, 30_000);
            T6RemoteClient rc = n.Server.Clients[0];
            r.Check(ok && rc.VerifiedByTransport && rc.Auth == T6RemoteAuthState.Authorized, "a verified join is authorized at the connect (auth " + rc.Auth + ")");
            r.Check(n.Server.AuthSkipped == 1 && n.Host.Authorized.SequenceEqual(new[] { 0 }), "the host heard ClientAuthorized once, from the skip");
            n.GoActive();
            n.RunUntil(() => false, 8000);
            r.Check(auth.Begins == 0 && c.SteamAuthSent == 0 && rc.State == 5 && n.Host.Drops.Count == 0, "no steamAuthReq was sent, the authenticator was never asked, the client stays active");
        }
        // the same server with the skip switched off asks for the ticket, like a UDP client
        {
            PNet? holder = null;
            var auth = new T6ScriptedJoinAuthenticator(() => holder!.Time, (_, _) => true, 100);
            using var n = new PNet(seed, new T6SvNetConfig { Authenticator = auth, SkipAuthWhenVerifiedByTransport = false });
            holder = n;
            T6NetClientEndpoint c = n.ConnectClient();
            n.RunUntil(n.Done, 30_000);
            n.GoActive();
            bool ok = n.RunUntil(() => n.Server.Clients[0].Auth == T6RemoteAuthState.Authorized, 20_000);
            r.Check(ok && auth.Begins == 1 && c.SteamAuthSent >= 1 && n.Server.AuthSkipped == 0, "with the skip off the ticket step runs (begins " + auth.Begins + ")");
        }
    }

    // ------------------------------------------------------------------ platform and UDP clients on one server

    static void Composite(T6MsgDeltaTests.Rig r, int seed)
    {
        T6UdpDatagram udp = T6UdpDatagram.BindLoopback();
        using var n = new PNet(seed, udp: udp);
        using T6UdpDatagram udpClientSocket = T6UdpDatagram.BindLoopback();
        T6NetClientEndpoint platform = n.ConnectClient();
        var udpClient = new T6NetClientEndpoint();
        var udpIdentity = new T6ConnectIdentity
        {
            Xuid = 0x0110000100000042UL,
            SteamId = 0x0110000100000042UL,
            UserInfo = "\\name\\UdpPlayer\\rate\\5000",
            Stats = new byte[T6StatsUplinkClient.BufferSize],
            StatsPacketCount = 1,
        };
        udpClient.Connect(udpClientSocket, udp.LocalAddress, udpIdentity, 2002, n.Time);
        n.Extra.Add(udpClient);
        bool ok = n.RunUntil(() => n.Done() && udpClient.State == T6ClientConnectState.Connected && udpClient.Stats.Done && n.Host.StatsDone.Count >= 2, 30_000);
        r.Check(ok, $"a platform and a UDP client both join one server (platform {platform.State}, udp {udpClient.State}, error {udpClient.LastError})");
        if (!ok)
            return;
        T6RemoteClient? p = n.Server.Clients.FirstOrDefault(c => c.InUse && c.Address.Kind == T6NetAddressKind.Platform);
        T6RemoteClient? u = n.Server.Clients.FirstOrDefault(c => c.InUse && c.Address.Kind == T6NetAddressKind.Udp);
        r.Check(p is not null && u is not null && p.Slot != u.Slot, "two slots, one per address kind");
        r.Check(p is not null && p.Netchan.FragmentBytes == 1188 && u is not null && u.Netchan.FragmentBytes == 1232, $"each client's fragments follow its own transport (platform {p?.Netchan.FragmentBytes}, udp {u?.Netchan.FragmentBytes})");
        r.Check(p is not null && p.VerifiedByTransport && u is not null && !u.VerifiedByTransport, "only the platform client is verified by the transport");
        r.Check(platform.Netchan.FragmentBytes == 1188 && udpClient.Netchan.FragmentBytes == 1232, "the client ends agree");
    }

    // ------------------------------------------------------------------ the command

    public static int Run(string[] args)
    {
        int seed = 20241205;
        for (int i = 0; i < args.Length - 1; ++i)
            if (args[i] == "--seed")
                seed = int.Parse(args[i + 1]);
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig, int> Run)[]
        {
            ("platform address and connect text", Addresses),
            ("fragment size follows the transport cap", FragmentSizes),
            ("handshake, messages, 64 KB fragmentation, uplink", Session),
            ("connect string identity against the transport", Identity),
            ("accept policy", Policy),
            ("transport-authenticated join skips steamAuth", SkipAuth),
            ("platform and UDP clients on one server", Composite),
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
            Console.WriteLine("net-platform: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED") + " (" + (Clock.ElapsedMilliseconds - t0) + " ms)");
        }
        rig.Check(Clock.ElapsedMilliseconds < 120_000, "the whole run must end within 120 s");
        Console.WriteLine("net-platform: " + rig.Checks + " checks, " + rig.Failures + " failures, seed " + seed);
        return rig.Failures == 0 ? 0 : 1;
    }
}
