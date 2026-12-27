using System.Text;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the retail-wire safety guards (T6RetailWire, Plugins/T6Content/Source/T6Content/Ferrite/T6RetailWire.cs): no game install.
//   BlackOps2CSharpTests net-retail
// Each guard is checked with the gate ON (the retail behaviour) and OFF (Ferrite-to-Ferrite behaviour unchanged):
//   gate         Configure from a platform name, Override scopes, default off
//   C2           a missing / zero / wrong-length stats image never reaches the wire; the retail image type's factory
//   C3           the raw UDP connect and non-retail platform endpoints are refused
//   H7           the platform cap (1262) is used, a 1238 byte datagram goes out whole, an oversize one fails and never fragments (FE FF FF FF)
//   M7           the retail stats upload stand-in sends nothing and logs once
//   H4           the outgoing connectionless / client command allowlists
// ============================================================================

public static class T6RetailGuardTests
{
    static readonly byte[] Marker = [0xff, 0xff, 0xff, 0xff];

    // ------------------------------------------------------------------ helpers

    /// <summary>A datagram that records what leaves (nothing is delivered).</summary>
    sealed class Recorder : IT6Datagram
    {
        public readonly List<byte[]> Sent = [];
        public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
        {
            Sent.Add(data.ToArray());
            return true;
        }

        public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
        {
            length = 0;
            from = default;
            return false;
        }

        public bool Any(string commandWord) => Sent.Any(d => d.Length >= 4 + commandWord.Length && d.AsSpan(0, 4).SequenceEqual(Marker)
            && Encoding.Latin1.GetString(d, 4, commandWord.Length).Equals(commandWord, StringComparison.OrdinalIgnoreCase));
    }

    static byte[] Oob(string text)
    {
        byte[] b = new byte[4 + text.Length];
        Marker.CopyTo(b, 0);
        Encoding.Latin1.GetBytes(text).CopyTo(b, 4);
        return b;
    }

    static byte[] ValidImage()
    {
        byte[] image = new byte[T6RetailStatsImage.Size];
        new Random(7).NextBytes(image.AsSpan(0, 3 * T6StatsUplinkClient.PacketSize));
        return image;
    }

    /// <summary>Drives a client endpoint to "requeststats" over a recorder; returns it with its log.</summary>
    static T6NetClientEndpoint ClientAtRequestStats(Recorder rec, T6ConnectIdentity id, List<string> log, ref int time)
    {
        var server = T6NetAddress.InProcess(1);
        var c = new T6NetClientEndpoint();
        // The retail connect computes msg_NetFieldChecksum itself (T6RetailChecksums); a supplied value that differs is refused, so none is set here.
        T6NetClientEndpoint.Trace = text => log.Add(text);
        c.Connect(rec, server, id, 1001, time);
        c.Frame(time);                                  // getchallenge
        c.ProcessDatagram(server, Oob("challengeResponse 12345"));
        time += 4000;
        c.Frame(time);                                  // connect "<info>"
        c.ProcessDatagram(server, Oob("requeststats 0"));
        return c;
    }

    // ------------------------------------------------------------------ the gate

    static void Gate(T6MsgDeltaTests.Rig r)
    {
        r.Check(!T6RetailWire.Enabled, "the gate is off by default");
        T6RetailWire.Configure("DEMONWARE");
        r.Check(T6RetailWire.Enabled, "Configure(DEMONWARE) switches it on");
        T6RetailWire.Configure("demonware");
        r.Check(T6RetailWire.Enabled, "the platform name compares case-insensitively");
        T6RetailWire.Configure("STEAM");
        r.Check(!T6RetailWire.Enabled, "Configure(STEAM) switches it off");
        T6RetailWire.Configure("DEMONWARE");
        T6RetailWire.Configure("");
        r.Check(!T6RetailWire.Enabled, "an empty / unrouted platform is never retail");
        T6RetailWire.Configure(null);
        r.Check(!T6RetailWire.Enabled, "null is never retail");
        using (T6RetailWire.Override(true))
        {
            r.Check(T6RetailWire.Enabled, "Override(true) forces it on");
            T6RetailWire.Configure("STEAM");
            r.Check(T6RetailWire.Enabled, "Configure is ignored while an override is active");
        }
        r.Check(!T6RetailWire.Enabled, "the override restores the previous value");
    }

    // ------------------------------------------------------------------ C2: the stats image

    static void StatsImage(T6MsgDeltaTests.Rig r)
    {
        r.Check(T6RetailStatsImage.FromDemonwareRead(new byte[100], out string e1) is null && e1.Length > 0, "a wrong-length image is refused");
        r.Check(T6RetailStatsImage.FromDemonwareRead(new byte[T6RetailStatsImage.Size], out string e2) is null && e2.Contains("zero"), "an all-zero image is refused");
        r.Check(T6RetailStatsImage.FromDemonwareRead(ValidImage(), out _) is { } ok && ok.Bytes.Length == T6RetailStatsImage.Size, "a full non-zero image is accepted");
        r.Check(T6RetailStatsImage.Size == T6StatsUplinkClient.BufferSize, "the image size is the uplink buffer size");

        // gate ON, no retail image: the connect aborts and no stats packet leaves
        foreach (bool withLocalImage in new[] { false, true })
        {
            using var gate = T6RetailWire.Override(true);
            var rec = new Recorder();
            var log = new List<string>();
            int t = 100_000;
            var id = new T6ConnectIdentity { Xuid = 1, SteamId = 1, Stats = withLocalImage ? ValidImage() : null, StatsPacketCount = 5, RetailStats = null };
            T6NetClientEndpoint c = ClientAtRequestStats(rec, id, log, ref t);
            for (int i = 0; i < 5; ++i)
                c.Frame(t += 100);
            string what = withLocalImage ? "a local image" : "no image";
            r.Check(c.State == T6ClientConnectState.Disconnected, "retail, " + what + ": the connect is aborted (state " + c.State + ")");
            r.Check(!rec.Any("stats"), "retail, " + what + ": no stats packet is sent");
            r.Check(c.LastDisconnectReason == "EXE_ERR_NO_STATS_IMAGE", "retail, " + what + ": the disconnect reason names the missing image (" + c.LastDisconnectReason + ")");
            r.Check(log.Any(l => l.Contains("ABORT")), "retail, " + what + ": a clear log line says why");
        }

        // gate ON with a Demonware image: stats packets leave
        using (T6RetailWire.Override(true))
        {
            var rec = new Recorder();
            int t = 100_000;
            T6RetailStatsImage image = T6RetailConnectTests.DemonwareImage();   // a real (deflated) download: the retail upload rebuilds the stats from it
            var id = new T6ConnectIdentity { Xuid = 1, SteamId = 1, StatsPacketCount = 5, RetailStats = image };
            T6NetClientEndpoint c = ClientAtRequestStats(rec, id, [], ref t);
            for (int i = 0; i < 5; ++i)
                c.Frame(t += 100);
            r.Check(c.State == T6ClientConnectState.SendingStats && rec.Any("stats"), "retail with a Demonware image: the stats upload runs (state " + c.State + ")");
        }

        // gate OFF: Ferrite-to-Ferrite is unchanged, a missing image still sends the zero image and never aborts
        {
            var rec = new Recorder();
            int t = 100_000;
            var id = new T6ConnectIdentity { Xuid = 1, SteamId = 1, Stats = null, StatsPacketCount = 5 };
            T6NetClientEndpoint c = ClientAtRequestStats(rec, id, [], ref t);
            for (int i = 0; i < 5; ++i)
                c.Frame(t += 100);
            r.Check(c.State == T6ClientConnectState.SendingStats && rec.Any("stats"), "gate off: a missing image still uploads the default image (Ferrite behaviour, state " + c.State + ")");
        }
        T6NetClientEndpoint.Trace = null;
    }

    // ------------------------------------------------------------------ C3: the raw UDP connect

    static void RawConnect(T6MsgDeltaTests.Rig r)
    {
        OnlineUserId steam = OnlineUserId.LocalFor("x", "y");
        r.Check(T6RemoteClientDriver.RetailRefusalForUdp("1.2.3.4:28960") is null, "gate off: the raw ip:port connect is allowed");
        r.Check(T6RemoteClientDriver.RetailRefusalForPlatform("LOCAL:ab", steam) is null, "gate off: a LOCAL endpoint is allowed");
        using (T6RetailWire.Override(true))
        {
            string? text = T6RemoteClientDriver.RetailRefusalForUdp("1.2.3.4:28960");
            r.Check(text is not null && text.Contains("matchmaking"), "gate on: the raw ip:port connect is refused with the matchmaking message");
            r.Check(T6RemoteClientDriver.RetailRefusalForPlatform("LOCAL:ab", steam) is not null, "gate on: a non-retail platform endpoint is refused");
            Span<byte> id = stackalloc byte[8];
            id[0] = 1;
            r.Check(T6RemoteClientDriver.RetailRefusalForPlatform("DEMONWARE:01", new OnlineUserId("DEMONWARE", id, "01")) is null, "gate on: a DEMONWARE endpoint passes this guard");
        }
    }

    // ------------------------------------------------------------------ H7: the datagram cap

    /// <summary>A channel that reports what the retail platform reports: 1262 bytes, no reliable lane. Everything else is the fake channel's.</summary>
    sealed class DwLikeChannel(IT6OnlineChannel inner, int cap) : IT6OnlineChannel
    {
        public string Purpose => inner.Purpose;
        public uint ReceiveGroup => inner.ReceiveGroup;
        public bool SupportsReliable => false;
        public int MaxUnreliableBytes => cap;
        public OnlineResult Listen() => inner.Listen();
        public OnlineResult StopListening() => inner.StopListening();
        public Func<T6OnlineIncoming, bool>? AcceptPolicy { get => inner.AcceptPolicy; set => inner.AcceptPolicy = value; }
        public T6OnlineOp<OnlineConnectionId> Connect(OnlineEndpoint remote) => inner.Connect(remote);
        public OnlineResult Accept(OnlineConnectionId connection) => inner.Accept(connection);
        public OnlineResult Reject(OnlineConnectionId connection, uint reason = 0) => inner.Reject(connection, reason);
        public void Close(OnlineConnectionId connection, uint reason = 0, string text = "") => inner.Close(connection, reason, text);
        public OnlineRemoteIdentity GetRemoteIdentity(OnlineConnectionId connection) => inner.GetRemoteIdentity(connection);
        public OnlineConnectionStatus? GetStatus(OnlineConnectionId connection) => inner.GetStatus(connection);
        public bool Send(OnlineConnectionId connection, ReadOnlyMemory<byte> data, bool reliable = false) => !reliable && inner.Send(connection, data, false);
        public int Receive(Span<T6OnlineDatagram> into) => inner.Receive(into);
        public event Action<T6OnlineConnectionEvent>? IncomingConnection { add => inner.IncomingConnection += value; remove => inner.IncomingConnection -= value; }
        public event Action<T6OnlineConnectionEvent>? Connected { add => inner.Connected += value; remove => inner.Connected -= value; }
        public event Action<T6OnlineConnectionEvent>? Closed { add => inner.Closed += value; remove => inner.Closed -= value; }
        public void Dispose() => inner.Dispose();
    }

    sealed class Pair : IDisposable
    {
        public readonly T6FakeOnlineHub Hub;
        public readonly T6FakeOnline HostOnline, ClientOnline;
        public readonly T6PlatformDatagram Server, Client;
        public readonly T6NetAddress ServerAddress;
        public int Time = 100_000;

        public Pair(int seed)
        {
            Hub = new T6FakeOnlineHub("retail-guard-" + seed, (uint)seed) { AutoStepOnPump = false, AcceptMembersOnly = false, TransportAuthenticated = true, MaxUnreliableBytes = 1262 };
            HostOnline = Hub.Attach("host");
            ClientOnline = Hub.Attach("client");
            Server = T6PlatformDatagram.Open(HostOnline, listen: true).Value!;
            Server.AcceptAnyone = true;
            var channel = new DwLikeChannel(ClientOnline.OpenChannel(T6PlatformDatagram.Purpose, T6PlatformDatagram.ReceiveGroup).Value!, 1262);
            Client = new T6PlatformDatagram(ClientOnline, channel, listen: false);
            Server.ClockMs = Client.ClockMs = () => Time;
            T6PlatformAddress.TryEncode(HostOnline.UserId!.Value, T6PlatformAddress.GamePurpose, out ServerAddress);
        }

        public void Step()
        {
            Time += 20;
            Hub.Step();
            HostOnline.Pump();
            ClientOnline.Pump();
        }

        public void Dispose()
        {
            Server.Dispose();
            Client.Dispose();
            HostOnline.Dispose();
            ClientOnline.Dispose();
        }
    }

    static void DatagramCap(T6MsgDeltaTests.Rig r)
    {
        // gate OFF: the 1200 clamp and the FE fragments of a platform without a reliable lane (unchanged)
        using (var p = new Pair(1))
        {
            r.Check(p.Client.MaxPayload == 1200, "gate off: MaxPayload keeps the 1200 clamp (" + p.Client.MaxPayload + ")");
        }

        using (T6RetailWire.Override(true))
        using (var p = new Pair(2))
        {
            r.Check(p.Client.MaxPayload == 1262, "gate on: MaxPayload is the platform cap (" + p.Client.MaxPayload + ")");

            // a 1238 byte stats packet is ONE datagram (no fragments)
            byte[] stats = new byte[1238];
            Marker.CopyTo(stats, 0);
            Encoding.Latin1.GetBytes("stats").CopyTo(stats, 4);
            r.Check(p.Client.Send(p.ServerAddress, stats), "gate on: a 1238 byte datagram is accepted");
            byte[] buffer = new byte[4096];
            int got = 0, gotLength = 0;
            for (int i = 0; i < 100 && got == 0; ++i)
            {
                p.Step();
                if (p.Server.TryReceive(buffer, out int length, out _))
                {
                    ++got;
                    gotLength = length;
                }
            }
            r.Check(got == 1 && gotLength == 1238, "gate on: it arrives as one 1238 byte datagram (" + got + " datagram(s), " + gotLength + " bytes)");
            r.Check(buffer[0] == 0xff && p.Client.Fragmented == 0, "gate on: nothing was fragmented");

            // an oversize datagram fails with an error and never fragments
            long failuresBefore = p.Client.SendFailures;
            long blockedBefore = T6RetailWire.BlockedOversize;
            string? logged = null;
            p.Client.Log = text => logged = text;
            byte[] big = new byte[3000];
            Marker.CopyTo(big, 0);
            r.Check(!p.Client.Send(p.ServerAddress, big), "gate on: a 3000 byte datagram is refused");
            r.Check(p.Client.Fragmented == 0 && p.Client.ReliableSent == 0, "gate on: it is neither fragmented nor sent reliably");
            r.Check(p.Client.SendFailures == failuresBefore + 1 && T6RetailWire.BlockedOversize == blockedBefore + 1 && logged is not null, "gate on: the failure is counted and logged");
            for (int i = 0; i < 20; ++i)
                p.Step();
            r.Check(!p.Server.TryReceive(buffer, out _, out _), "gate on: nothing of it reached the peer");
        }
    }

    // ------------------------------------------------------------------ M7: the stats upload stand-in

    static void UploadStandIn(T6MsgDeltaTests.Rig r)
    {
        var lines = new List<string>();
        Action<string>? previous = T6RetailWire.Log;
        T6RetailWire.Log = lines.Add;
        long before = T6RetailWire.StatsUploadSuppressedCount;
        try
        {
            using (T6RetailWire.Override(true))
            {
                LuiCodParty.LiveStorage_UploadStats_desc();
                LuiCodParty.LiveStorage_UploadStats_desc();
                LuiCodParty.LiveStorage_UploadStats_desc();
            }
        }
        finally
        {
            T6RetailWire.Log = previous;
        }
        r.Check(T6RetailWire.StatsUploadSuppressedCount == before + 3, "gate on: the stand-in is a counted no-op");
        r.Check(lines.Count(l => l.Contains("stats upload")) <= 1, "gate on: it logs at most once (" + lines.Count + " line(s))");
    }

    // ------------------------------------------------------------------ H4: the outgoing allowlist

    static void Allowlist(T6MsgDeltaTests.Rig r)
    {
        var lines = new List<string>();
        Action<string>? previous = T6RetailWire.Log;
        T6RetailWire.Log = lines.Add;
        try
        {
            // gate OFF: everything passes
            r.Check(T6RetailWire.AllowOutgoingOob(Encoding.Latin1.GetBytes("rcon x")), "gate off: any connectionless command passes");
            r.Check(T6RetailWire.AllowOutgoingClientCommand("statset 1 2"), "gate off: any client command passes");

            using (T6RetailWire.Override(true))
            {
                foreach (string ok in new[] { "getchallenge", "connect \"\\name\\x\"", "STATS\0\u0001", "steamAuth\0" })
                    r.Check(T6RetailWire.AllowOutgoingOob(Encoding.Latin1.GetBytes(ok)), "gate on: allowed connectionless '" + ok.Split('\0', ' ')[0] + "'");
                foreach (string bad in new[] { "rcon pw", "getstatus", "statresponse 0", "storage upload", "" })
                    r.Check(!T6RetailWire.AllowOutgoingOob(Encoding.Latin1.GetBytes(bad)), "gate on: blocked connectionless '" + bad + "'");
                foreach (string ok in new[] { "disconnect", "mr 3 5 autoassign", "userinfo \"\\name\\x\"", "follownext", "FOLLOWPREV" })
                    r.Check(T6RetailWire.AllowOutgoingClientCommand(ok), "gate on: allowed client command '" + ok + "'");
                foreach (string bad in new[] { "say hello", "callvote kick 1", "statset 1 2", "cp 5", "setstat 1 2", "" })
                    r.Check(!T6RetailWire.AllowOutgoingClientCommand(bad), "gate on: blocked client command '" + bad + "'");
                r.Check(lines.Count > 0 && lines.All(l => l.Contains("retail guard")), "gate on: every block is logged");

                // end to end: a client in Connecting state under the gate sends getchallenge only; a disallowed word never leaves
                var rec = new Recorder();
                var c = new T6NetClientEndpoint();
                c.Connect(rec, T6NetAddress.InProcess(1), new T6ConnectIdentity { Xuid = 1, SteamId = 1 }, 1001, 100_000);
                c.Frame(100_000);
                r.Check(rec.Any("getchallenge") && rec.Sent.Count == 1, "gate on: the handshake's getchallenge is on the allowlist and leaves");
            }
        }
        finally
        {
            T6RetailWire.Log = previous;
        }
    }

    // ------------------------------------------------------------------ the command

    public static int Run(string[] args)
    {
        _ = args;
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig> Run)[]
        {
            ("the gate", Gate),
            ("C2 stats image", StatsImage),
            ("C3 raw connect", RawConnect),
            ("H7 datagram cap", DatagramCap),
            ("M7 upload stand-in", UploadStandIn),
            ("H4 allowlist", Allowlist),
        };
        foreach (var (name, run) in steps)
        {
            int before = rig.Failures;
            try
            {
                run(rig);
            }
            catch (Exception e)
            {
                rig.Check(false, name + ": exception " + e);
            }
            Console.WriteLine("net-retail: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        rig.Check(!T6RetailWire.Enabled, "the gate is left off");
        Console.WriteLine("net-retail: " + rig.Checks + " checks, " + rig.Failures + " failures");
        return rig.Failures == 0 ? 0 : 1;
    }
}
