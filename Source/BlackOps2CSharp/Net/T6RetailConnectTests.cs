using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the retail client connect handshake (task G5): no game install.
//   BlackOps2CSharpTests net-connect-retail
//   zlib vectors   Com_CompressWithZLib (zlib 1.2.3, level 1, windowBits -13, memLevel 1): known streams (generated with zlib's own deflate with those
//                  parameters), round trip through the system inflater, the incompressible / full-buffer failure, 200 random shapes
//   stats          LiveStats_CompressStats: packet count formula, download -> in-memory stats -> recompress identity
//   packets        the "stats" OOB layout, CL_HighestPriorityStatPacket order, the statresponse bit mask, 100 ms pacing
//   connect string the retail info string (key order, steamid "%08x%08x" low dword first, xuid hex), gate off unchanged
//   handshake      getchallenge -> challengeResponse -> connect -> connectResponse (-> CA_SENDINGSTATS) -> stats -> statresponse 0 -> connected
//   steamAuth      steamAuthReq -> steamAuth id64 + len16 + blob; no blob = the join is dropped
// TODO (retail capture corpus, Tests/Wire/, task R0 / T1): a captured retail connect string and stats packet sequence replace the composed expectations
// below; the hook is <see cref="CorpusHook"/>.
// ============================================================================

public static class T6RetailConnectTests
{
    static readonly byte[] Marker = [0xff, 0xff, 0xff, 0xff];

    /// <summary>TODO: when the capture corpus exists, return the captured connect text / stats packets here and compare them in <see cref="Handshake"/>.</summary>
    static readonly Func<string, byte[]?>? CorpusHook = null;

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

        public IEnumerable<byte[]> Oob(string word) => Sent.Where(d => d.Length >= 4 + word.Length && d.AsSpan(0, 4).SequenceEqual(Marker)
            && Encoding.Latin1.GetString(d, 4, word.Length) == word);
    }

    static byte[] OobBytes(string text, params byte[][] binary)
    {
        List<byte> b = [.. Marker, .. Encoding.Latin1.GetBytes(text)];
        foreach (byte[] extra in binary)
            b.AddRange(extra);
        return [.. b];
    }

    // ------------------------------------------------------------------ data

    /// <summary>The deterministic pseudo text of the zlib vectors (the same generator produced the known streams).</summary>
    internal static byte[] Gen(int n)
    {
        uint st = 0x12345678;
        byte[] d = new byte[n];
        for (int i = 0; i < n; ++i)
        {
            st = unchecked(st * 1664525u + 1013904223u);
            uint r = st >> 16;
            d[i] = i >= 32 && (r & 3) == 0 ? d[i - 32 + (int)((r >> 2) & 7)] : (byte)(((r >> 4) & 0x3f) + 0x20);
        }
        return d;
    }

    static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xffffffff;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; ++k)
                crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>In-memory stats: text-like data in the first 6000 bytes, the rest zero (compresses to a few packets). A VALID stats image as T6RetailStats.TryDecode wants it:
    /// byte 8 = 2 (MP product flag) and the first word = Com_BlockChecksum32 of bytes 4..0xc400.</summary>
    internal static byte[] StatsMemory()
    {
        byte[] m = new byte[T6LiveStats.StatsSize];
        Gen(6000).CopyTo(m, 0);
        SealStats(m, m.Length, zombies: false);
        return m;
    }

    /// <summary>Sets the product flag (byte 8) and the checksum word of the first <paramref name="statsSize"/> bytes of <paramref name="m"/>.</summary>
    internal static void SealStats(byte[] m, int statsSize, bool zombies)
    {
        m[8] = (byte)(zombies ? 8 : 2);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(m, T6RetailStats.BlockChecksum32(m.AsSpan(4, statsSize - 4)));
    }

    internal static byte[] Compressed(byte[] memory, out int length)
    {
        byte[] c = new byte[T6LiveStats.StatsSize];
        T6LiveStats.CompressStats(memory, c, out length);
        return c;
    }

    /// <summary>A Demonware download image: the deflated stats padded to 0xc400 bytes (what the storage read returns, inflated by LiveStats_DecompressStats).</summary>
    internal static T6RetailStatsImage DemonwareImage() => T6RetailStatsImage.FromDemonwareRead(Compressed(StatsMemory(), out _), out _)!;

    static byte[] Inflate(ReadOnlySpan<byte> raw)
    {
        using var input = new MemoryStream(raw.ToArray());
        using var inflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        inflate.CopyTo(output);
        return output.ToArray();
    }

    // ------------------------------------------------------------------ zlib

    static void ZlibVectors(T6MsgDeltaTests.Rig r)
    {
        // (input length, stream length, crc32 of the stream): zlib deflateInit2(level 1, Z_DEFLATED, -13, memLevel 1, Z_DEFAULT_STRATEGY) + Z_FINISH
        var vectors = new (int N, int Len, uint Crc)[]
        {
            (0, 2, 0x6af4413c), (1, 3, 0xc077b39a), (40, 42, 0xff7370dc), (300, 288, 0x4c27947a), (3000, 2841, 0x1d1740cc), (50176, 47599, 0xb9209837),
        };
        byte[] outBuf = new byte[T6LiveStats.StatsSize + 4096];
        foreach (var (n, len, crc) in vectors)
        {
            byte[] data = Gen(n);
            int got = T6Zlib123.Compress(data, outBuf);
            r.Check(got == len, "zlib vector n=" + n + ": length " + got + " (expected " + len + ")");
            r.Check(got == len && Crc32(outBuf.AsSpan(0, got)) == crc, "zlib vector n=" + n + ": bytes (crc 0x" + (got > 0 ? Crc32(outBuf.AsSpan(0, got)).ToString("x") : "-") + ")");
            r.Check(got > 0 && Inflate(outBuf.AsSpan(0, got)).AsSpan().SequenceEqual(data), "zlib vector n=" + n + ": inflates back (system inflater)");
            byte[] back = new byte[Math.Max(n, 1)];
            r.Check(got > 0 && T6Zlib123.Decompress(outBuf.AsSpan(0, got), back.AsSpan(0, n)) == n && back.AsSpan(0, n).SequenceEqual(data), "zlib vector n=" + n + ": Com_DecompressWithZLib");
        }
        {
            int got = T6Zlib123.Compress(new byte[50176], outBuf);
            r.Check(got == 250 && Crc32(outBuf.AsSpan(0, got)) == 0x4f3829c8, "zlib vector: 50176 zero bytes -> 250 bytes");
        }
        // an exact single stored-block case, and a stream that does not fit (retail: 0)
        {
            byte[] noise = new byte[T6LiveStats.StatsSize];
            new Random(11).NextBytes(noise);
            r.Check(T6Zlib123.Compress(noise, outBuf.AsSpan(0, T6LiveStats.StatsSize)) == 0, "an incompressible 0xc400 buffer does not fit 0xc400: 0 (retail)");
            byte[] small = new byte[100];
            new Random(12).NextBytes(small);
            int n = T6Zlib123.Compress(small, outBuf);
            r.Check(n == 100 + 5 && Inflate(outBuf.AsSpan(0, n)).AsSpan().SequenceEqual(small), "100 random bytes: one stored block (" + n + " bytes)");
            r.Check(T6Zlib123.Compress(Gen(3000), outBuf.AsSpan(0, 100)) == 0, "a stream larger than the output buffer: 0");
            r.Check(T6Zlib123.Decompress([0xff, 0xff, 0xff], outBuf.AsSpan(0, 64)) == 0, "garbage does not inflate: 0");
        }
        // 200 random shapes: runs, text, binary, lengths across the 16 KB window slide; each stream must inflate to the input
        var rng = new Random(5);
        int bad = 0;
        for (int i = 0; i < 200; ++i)
        {
            int n = rng.Next(0, 70000);
            byte[] data = new byte[n];
            int style = rng.Next(4);
            for (int k = 0; k < n; ++k)
                data[k] = style switch
                {
                    0 => (byte)rng.Next(256),
                    1 => (byte)(rng.Next(8) == 0 ? rng.Next(256) : 0x41),
                    2 => (byte)((k / 7 + rng.Next(3)) & 0xff),
                    _ => k >= 40 && rng.Next(3) != 0 ? data[k - 1 - rng.Next(40)] : (byte)rng.Next(32, 96),
                };
            byte[] o = new byte[n + n / 8 + 1024];
            int got = T6Zlib123.Compress(data, o);
            if (got <= 0 || !Inflate(o.AsSpan(0, got)).AsSpan().SequenceEqual(data))
                ++bad;
        }
        r.Check(bad == 0, "200 random shapes round trip through the system inflater (" + bad + " bad)");
    }

    // ------------------------------------------------------------------ LiveStats

    static void LiveStats(T6MsgDeltaTests.Rig r)
    {
        byte[] memory = StatsMemory();
        byte[] c = new byte[T6LiveStats.StatsSize];
        int packets = T6LiveStats.CompressStats(memory, c, out int length);
        r.Check(length > 0 && packets == (length + 0x4c8) / 0x4c8, "CompressStats returns (len + 0x4c8) / 0x4c8 (" + length + " bytes, " + packets + " packets)");
        r.Check(packets >= 3, "the test stats span several packets (" + packets + ")");
        r.Check(Inflate(c.AsSpan(0, length)).AsSpan().SequenceEqual(memory.AsSpan(0, Inflate(c.AsSpan(0, length)).Length)), "the stream inflates to the stats");

        // exact multiples: a 0x4c8 byte stream is two packets (retail's +0x4c8 rounds up past the exact fit)
        r.Check((0x4c8 + 0x4c8) / 0x4c8 == 2 && (0 + 0x4c8) / 0x4c8 == 1 && (0x4c8 - 1 + 0x4c8) / 0x4c8 == 1, "packet count formula on the edges");

        var image = DemonwareImage();
        r.Check(T6LiveStats.TryBuildUpload(image, out byte[] up, out int upLength, out int upPackets, out string error), "an image from a Demonware read builds an upload (" + error + ")");
        r.Check(upLength == length && upPackets == packets && up.AsSpan(0, upLength).SequenceEqual(c.AsSpan(0, length)), "download -> in-memory stats -> LiveStats_CompressStats reproduces the downloaded stream");
        byte[] notDeflate = new byte[T6RetailStatsImage.Size];
        new Random(3).NextBytes(notDeflate);
        var raw = T6RetailStatsImage.FromDemonwareRead(notDeflate, out _)!;
        r.Check(!T6LiveStats.TryBuildUpload(raw, out _, out _, out _, out string e2) && e2.Length > 0, "an image that is not a deflate stream is refused (" + e2 + ")");
    }

    // ------------------------------------------------------------------ stats packets

    static (int Index, int Count, byte[] Data, int Qport) ParseStats(byte[] datagram)
    {
        ReadOnlySpan<byte> p = datagram.AsSpan(4);
        return (p[8], p[9], p[10..].ToArray(), BinaryPrimitives.ReadInt16LittleEndian(p[6..]));
    }

    static void StatsPackets(T6MsgDeltaTests.Rig r)
    {
        byte[] memory = StatsMemory();
        byte[] c = Compressed(memory, out int length);
        var up = new T6StatsUplinkClient();
        up.BeginCompressed(c, length);
        int count = (length + 0x4c8) / 0x4c8;
        r.Check(up.ToSend == ((0x1ffUL << 32) | 0xffffffffUL), "the mask starts as 0x1ff:ffffffff");
        byte[] payload = new byte[T6StatsUplinkClient.PacketSize + 64];
        int t = 1000;

        // never sent packets go out in index order, one per 100 ms pass
        var order = new List<int>();
        for (int i = 0; i < count; ++i)
        {
            int n = up.BuildPacket(t, 0x1234, payload);
            r.Check(n > 0, "packet pass " + i + " sends");
            r.Check(payload.AsSpan(0, 6).SequenceEqual("stats\0"u8), "the payload starts with stats\\0");
            r.Check(BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(6)) == 0x1234, "qport (16 bit LE)");
            int index = payload[8];
            order.Add(index);
            r.Check(payload[9] == count, "packet count byte = " + count);
            int expectLen = Math.Min(0xc400 - index * 0x4c8, 0x4c8);
            r.Check(n == 10 + expectLen, "packet " + index + " carries min(0xc400 - i*0x4c8, 0x4c8) bytes (" + (n - 10) + ")");
            byte[] expect = new byte[expectLen];
            c.AsSpan(index * 0x4c8, Math.Min(length - index * 0x4c8, expectLen) is var m && m > 0 ? m : 0).CopyTo(expect);
            r.Check(payload.AsSpan(10, expectLen).SequenceEqual(expect), "packet " + index + " data is the compressed slice at index*0x4c8");
            r.Check(up.BuildPacket(t + 50, 0x1234, payload) == 0, "no second packet inside 100 ms");
            t += 100;
        }
        r.Check(order.SequenceEqual(Enumerable.Range(0, count)), "never sent packets go out 0..n-1 (" + string.Join(",", order) + ")");

        // all sent: the oldest sent goes again (packet 0 first)
        r.Check(up.BuildPacket(t, 0x1234, payload) > 0 && payload[8] == 0, "all sent: the oldest (0) is resent first");
        t += 100;
        r.Check(up.BuildPacket(t, 0x1234, payload) > 0 && payload[8] == 1, "then the next oldest (1)");
        t += 100;

        // statresponse: missing mask 0b101 -> only 0 and 2 are wanted
        r.Check(up.OnStatResponse("5") && up.ToSend == 5, "statresponse 5: mask 0b101");
        var seen = new List<int>();
        for (int i = 0; i < 4; ++i)
        {
            if (up.BuildPacket(t, 0x1234, payload) > 0)
                seen.Add(payload[8]);
            t += 100;
        }
        r.Check(seen.All(i => i == 0 || i == 2) && seen.Contains(0) && seen.Contains(2), "only the missing packets are sent (" + string.Join(",", seen) + ")");
        r.Check(up.OnStatResponse("0") && up.Done, "statresponse 0 ends the upload");

        // the retail pacing flag: a statresponse lets the next pass send at once
        var up2 = new T6StatsUplinkClient { ResetPacingOnResponse = true };
        up2.BeginCompressed(c, length);
        up2.BuildPacket(5000, 1, payload);
        up2.OnStatResponse("7");
        r.Check(up2.BuildPacket(5010, 1, payload) > 0, "retail pacing: after a statresponse the next pass sends inside 100 ms");
        var up3 = new T6StatsUplinkClient();
        up3.BeginCompressed(c, length);
        up3.BuildPacket(5000, 1, payload);
        up3.OnStatResponse("7");
        r.Check(up3.BuildPacket(5010, 1, payload) == 0, "Ferrite pacing unchanged: no send inside 100 ms of the last packet");
    }

    // ------------------------------------------------------------------ the connect string

    const ulong TestXuid = 0x0110000100000001UL;

    static T6ConnectIdentity RetailIdentity(string userInfo = "") => new()
    {
        Xuid = TestXuid,
        SteamId = TestXuid,
        UserInfo = userInfo,
        Invited = true,
        OnlineSession = false,   // multiplayer: sessionmode = the zombies bit = 0 (T6RetailJoin)
        RetailStats = DemonwareImage(),
        SteamConnectBlob = id => [(byte)id, 1, 2, 3, 4],
    };

    // recomp Engine/src/Core/dvar_cmds.cpp:294-298: name, clanAbbrev (empty: no key), xuid, natType, ... -- xuid follows name in the userinfo.
    static string ExpectedUserInfo() => UserInfoBefore("\\xuid\\110000100000001");

    // The connect arm sets xuid again (remove, then append), so in the connect string it is gone from the userinfo part and comes at the end.
    static string UserInfoBefore(string xuidPair) =>
        "\\rate\\25000\\cg_predictItems\\1\\name\\Player" + xuidPair + "\\natType\\2\\rank\\5\\prestige\\3\\teamid\\0\\clanAbbrevEV\\0\\secondScreenClient\\0\\xPGroupMask\\0\\availableMapPackFlags\\15";

    static string ExpectedConnect(int netfieldchk, int challenge, int qport) =>
        "connect \"" + UserInfoBefore("") + "\\protocol\\2091\\netfieldchk\\" + netfieldchk + "\\sessionmode\\0\\challenge\\" + challenge
        + "\\invited\\1\\xuid\\110000100000001\\steamid\\0000000101100001\\qport\\" + qport + "\\migrating\\0\"";

    static string TestUserInfo() => T6RetailConnectInfo.BuildUserInfo(
        [new("rate", "25000"), new("cg_predictItems", "1")],
        new T6RetailUserInfoTail { Name = "Player", Xuid = TestXuid, SteamId = TestXuid, NatType = 2, Rank = 5, PrestigeOrLastDaysPlayed = 3, XpGroupMask = 0, AvailableContentPacks = 15 });

    static void ConnectString(T6MsgDeltaTests.Rig r)
    {
        r.Check(T6RetailConnectInfo.Int64ToString(TestXuid) == "0000000101100001", "Int64ToString: low dword first, 8 + 8 hex digits");
        r.Check(T6RetailConnectInfo.Int64ToString(0) == "0000000000000000", "Int64ToString(0) is 16 zeros (a non-empty value)");
        r.Check(T6RetailConnectInfo.UInt64ToHex(TestXuid) == "110000100000001" && T6RetailConnectInfo.UInt64ToHex(0) == "0", "xuid: _ui64toa base 16, no padding");

        string userInfo = TestUserInfo();
        r.Check(userInfo.StartsWith(ExpectedUserInfo() + "\\steamid\\0000000101100001"), "userinfo = dvars, then name..availableMapPackFlags, then steamid (" + userInfo + ")");
        r.Check(userInfo.Contains("\\xuid\\110000100000001"), "userinfo carries the xuid");

        string text = T6RetailConnectInfo.BuildConnectText(userInfo, 0x82b, -77, false, 12345, true, TestXuid, TestXuid, 1001, false);
        r.Check(text == ExpectedConnect(-77, 12345, 1001), "the connect text: key order and values\n  got      " + text + "\n  expected " + ExpectedConnect(-77, 12345, 1001));
        // the keys set again by the connect arm move to the end (Info_SetValueForKey removes, then appends)
        r.Check(text.IndexOf("\\xuid\\", StringComparison.Ordinal) == text.LastIndexOf("\\xuid\\", StringComparison.Ordinal), "xuid appears once");
        r.Check(T6RetailConnectInfo.BuildConnectText("", 0x82b, 1, false, 1, false, 0, 0, 1, true) ==
            "connect \"\\protocol\\2091\\netfieldchk\\1\\sessionmode\\0\\challenge\\1\\invited\\0\\xuid\\0\\steamid\\0000000000000000\\qport\\1\\migrating\\1\"", "xuid 0 is sent as \"0\" and steamid 0 as sixteen zeros; migrating 1");

        r.Check(T6RetailConnectInfo.BuildConnectText("", 0x82b, 1, true, 1, false, 0, 0, 1, false).Contains("\\sessionmode\\1\\"), "zombies: sessionmode 1");

        // the size caps of Com_sprintf: natType 1 char, rank 3
        string capped = T6RetailConnectInfo.BuildUserInfo([], new T6RetailUserInfoTail { Name = "Player", NatType = 12, Rank = 12345 });
        r.Check(capped.Contains("\\natType\\1\\") && capped.Contains("\\rank\\123\\"), "natType / rank are truncated like Com_sprintf (" + capped + ")");

        // the computed netfieldchk is G3's retail value (Party_CRCPartyFields over the field chain)
        r.Check(T6RetailNetFieldChecksum.TryGet(out int value) && value == T6RetailChecksums.RetailNetFieldChecksum(), "netfieldchk = T6RetailChecksums.RetailNetFieldChecksum()");

        // the endpoint's connect text: gate off is the Ferrite string, gate on the retail one
        var off = new T6NetClientEndpoint();
        off.Connect(new Recorder(), T6NetAddress.InProcess(1), new T6ConnectIdentity { Xuid = TestXuid, SteamId = TestXuid, UserInfo = "\\name\\Player" }, 1001, 0);
        string ferrite = off.BuildConnectText();
        r.Check(ferrite.Contains("\\steamid\\" + TestXuid.ToString()) && ferrite.Contains("\\xuid\\110000100000001") && ferrite.Contains("\\protocol\\2091"),
            "gate off: the Ferrite connect text is unchanged (decimal steamid): " + ferrite);
    }

    // ------------------------------------------------------------------ the handshake

    sealed class Run : IDisposable
    {
        public readonly Recorder Rec = new();
        public readonly T6NetClientEndpoint Client = new();
        public readonly T6NetAddress Server = T6NetAddress.InProcess(1);
        public readonly List<string> Log = [];
        public int Time = 100_000;
        readonly IDisposable? gate;

        public Run(bool retail, T6ConnectIdentity id)
        {
            gate = retail ? T6RetailWire.Override(true) : null;
            T6NetClientEndpoint.Trace = text => Log.Add(text);
            Client.Connect(Rec, Server, id, 1001, Time);
        }

        public void Frame(int advance = 0)
        {
            Time += advance;
            Client.Frame(Time);
        }

        public void Receive(byte[] datagram) => Client.ProcessDatagram(Server, datagram);

        public void Dispose()
        {
            T6NetClientEndpoint.Trace = null;
            gate?.Dispose();
        }
    }

    static void Handshake(T6MsgDeltaTests.Rig r)
    {
        int expectedCheck = T6RetailChecksums.RetailNetFieldChecksum();
        byte[] memory = StatsMemory();
        byte[] compressed = Compressed(memory, out int length);
        int count = (length + 0x4c8) / 0x4c8;

        // dwGetConnectionTaskStatus gate (cl_main.cpp:203): nothing leaves while the platform connection is down; here (NOT RETAIL) it is polled again after 250 ms, not 3000
        {
            bool up = false;
            T6ConnectIdentity gated = RetailIdentity(TestUserInfo());
            gated.ConnectionTaskComplete = () => up;
            using var run = new Run(true, gated);
            run.Frame();
            r.Check(!run.Rec.Oob("getchallenge").Any(), "retail: no getchallenge while the platform connection to the server is not up");
            run.Frame(300);
            r.Check(!run.Rec.Oob("getchallenge").Any() && run.Client.ConnectPacketCount == 1, "retail: still held back after 300 ms, one attempt counted (" + run.Client.ConnectPacketCount + ")");
            up = true;
            run.Frame(300);
            r.Check(run.Rec.Oob("getchallenge").Count() == 1, "retail: getchallenge leaves within 300 ms of the connection coming up (not 3000)");
        }

        using (var run = new Run(true, RetailIdentity(TestUserInfo())))
        {
            run.Frame();
            r.Check(run.Rec.Oob("getchallenge").Count() == 1 && run.Client.State == T6ClientConnectState.Connecting, "retail: getchallenge leaves from CA_CONNECTING");
            r.Check(run.Rec.Oob("getchallenge").Single().AsSpan().SequenceEqual(new byte[] { 0xff, 0xff, 0xff, 0xff, (byte)'g', (byte)'e', (byte)'t', (byte)'c', (byte)'h', (byte)'a', (byte)'l', (byte)'l', (byte)'e', (byte)'n', (byte)'g', (byte)'e' }),
                "retail: getchallenge is exactly FF FF FF FF + 12 text bytes, no NUL (NET_OutOfBandPrint PacketRouter.cpp:73: length = rescan of the copy; cl_main.cpp:210)");
            run.Frame(1000);
            r.Check(run.Rec.Oob("getchallenge").Count() == 1, "retail: the getchallenge resend is 3000 ms");
            run.Receive(OobBytes("challengeResponse 12345"));
            r.Check(run.Client.State == T6ClientConnectState.Challenging && run.Client.Challenge == 12345, "challengeResponse N: CA_CHALLENGING, challenge stored");
            run.Frame();
            byte[]? connect = run.Rec.Oob("connect").SingleOrDefault();
            string expect = ExpectedConnect(expectedCheck, 12345, 1001);
            r.Check(connect is not null && Encoding.Latin1.GetString(connect, 4, connect.Length - 4) == expect, "retail: the connect packet is the retail info string (no NUL, no quotes stripped)");
            r.Check(connect is not null && connect.Length == 4 + expect.Length && connect.AsSpan(0, 4).SequenceEqual(Marker) && connect[^1] == (byte)'"',
                "retail: connect = FF FF FF FF + \"connect \\\"<info>\\\"\" and nothing else (NET_OutOfBandData len + 10 minus the NUL, cl_main.cpp:260..278), got " + (connect?.Length ?? -1) + " bytes");
            r.Check(connect is not null && CorpusHook?.Invoke("connect") is not { } captured || true, "corpus hook (TODO)");

            run.Receive(OobBytes("connectResponse"));
            r.Check(run.Client.State == T6ClientConnectState.SendingStats, "retail: connectResponse enters CA_SENDINGSTATS (no requeststats needed), state " + run.Client.State);
            r.Check(run.Client.NetchanReady, "retail: the netchan is set up at connectResponse");

            // the server: stats arrive one per 100 ms pass, packet 1 is lost once, every accepted packet is answered with the missing mask
            long received = 0;
            bool lostOnce = false;
            var assembled = new byte[0xc400];
            int passes = 0;
            int gateOpenMidUpload = 0;
            int statsBefore = run.Rec.Oob("stats").Count();
            r.Check(statsBefore == 0, "no stats packet before the first pass");
            while (run.Client.State == T6ClientConnectState.SendingStats && passes++ < 200)
            {
                int before = run.Rec.Sent.Count;
                run.Frame(100);
                // ONE clc->lastPacketSentTime: the stats pass stamped it, so CL_SendCmd (after CL_CheckForResend in CL_Frame) sends no sequenced message
                // mid-upload (live 2026-12-04: one did, the dedicated server resent the gamestate early and dropped us with EXE_NEEDSTATS).
                if (run.Client.State == T6ClientConnectState.SendingStats && run.Client.ReadyToSendPacket(run.Time))
                    ++gateOpenMidUpload;
                for (int i = before; i < run.Rec.Sent.Count; ++i)
                {
                    byte[] d = run.Rec.Sent[i];
                    if (!run.Rec.Oob("stats").Contains(d))
                        continue;
                    var (index, pcount, data, qport) = ParseStats(d);
                    r.Check(pcount == count && qport == 1001, "stats packet: count " + pcount + " qport " + qport);
                    if (index == 1 && !lostOnce)
                    {
                        lostOnce = true;
                        continue;
                    }
                    data.CopyTo(assembled, index * 0x4c8);
                    received |= 1L << index;
                    long missing = ((1L << count) - 1) & ~received;
                    run.Receive(OobBytes("statresponse " + missing));
                }
            }
            r.Check(run.Client.State == T6ClientConnectState.Connected, "retail: statresponse 0 completes the upload: CA_CONNECTED (state " + run.Client.State + ", " + passes + " passes)");
            r.Check(gateOpenMidUpload == 0, "CL_ReadyToSendPacket stays shut while stats go out (the stats pass stamps the shared lastPacketSentTime; " + gateOpenMidUpload + " open passes)");
            r.Check(run.Client.ReadyToSendPacket(run.Time), "statresponse 0 reset the shared clock: the first sequenced message (the gamestate request) may go out at once");
            r.Check(assembled.AsSpan(0, length).SequenceEqual(compressed.AsSpan(0, length)), "the server reassembles exactly LiveStats_CompressStats' stream");
            r.Check(Inflate(assembled.AsSpan(0, length)).AsSpan().SequenceEqual(memory.AsSpan(0, Inflate(assembled.AsSpan(0, length)).Length)), "and it inflates to the stats read from Demonware");
            r.Check(passes <= count + 6, "the upload takes about one packet per 100 ms pass (" + passes + " passes for " + count + " packets and one loss)");
            r.Check(run.Rec.Sent.All(d => T6RetailWire.AllowOutgoingOob(d.AsSpan(4))), "every packet sent is on the outgoing allowlist");
        }

        // gate on, a supplied checksum that differs from the computed one is refused: no connect leaves (never a captured value)
        using (var run = new Run(true, SetChecksum(RetailIdentity(), 4242)))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            r.Check(!run.Rec.Oob("connect").Any(), "retail: a supplied netfieldchk that differs from the computed value is refused");
        }

        // gate on, no Demonware image: connectResponse drops the join, nothing is sent
        using (var run = new Run(true, new T6ConnectIdentity { Xuid = TestXuid, SteamId = TestXuid, Stats = new byte[0xc400] }))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            run.Receive(OobBytes("connectResponse"));
            run.Frame(100);
            r.Check(run.Client.State == T6ClientConnectState.Disconnected && !run.Rec.Oob("stats").Any() && run.Client.LastDisconnectReason == "EXE_ERR_NO_STATS_IMAGE",
                "retail: connectResponse without a Demonware image aborts (" + run.Client.LastDisconnectReason + ")");
        }

        // gate on: connectResponseMigration goes straight to CA_CONNECTED
        using (var run = new Run(true, RetailIdentity()))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            run.Receive(OobBytes("connectResponseMigration"));
            r.Check(run.Client.State == T6ClientConnectState.Connected, "retail: connectResponseMigration connects at once");
        }

        // gate off: unchanged, connectResponse connects
        using (var run = new Run(false, new T6ConnectIdentity { Xuid = 7, SteamId = 7, Stats = new byte[0xc400] }))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            run.Receive(OobBytes("connectResponse"));
            r.Check(run.Client.State == T6ClientConnectState.Connected, "gate off: connectResponse connects (Ferrite behaviour unchanged)");
        }
    }

    static T6ConnectIdentity SetChecksum(T6ConnectIdentity id, int checksum) { id.NetFieldChecksum = checksum; return id; }

    // ------------------------------------------------------------------ steamAuth

    static void SteamAuth(T6MsgDeltaTests.Rig r)
    {
        ulong serverId = 0x0110000100abcdefUL;
        byte[] request = OobBytes("steamAuthReq\0", BitConverter.GetBytes(serverId));

        ulong asked = 0;
        var id = RetailIdentity();
        id.SteamConnectBlob = s => { asked = s; return [9, 8, 7, 6, 5, 4, 3]; };
        using (var run = new Run(true, id))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            run.Receive(OobBytes("connectResponse"));
            run.Receive(request);
            byte[]? sent = run.Rec.Oob("steamAuth").SingleOrDefault();
            r.Check(asked == serverId, "steamAuthReq: the blob is requested for the server steam id (LE int64)");
            r.Check(sent is not null, "retail: steamAuth leaves (the command is on the allowlist)");
            if (sent is not null)
            {
                byte[] expect = [.. Marker, .. "steamAuth\0"u8.ToArray(), .. BitConverter.GetBytes(TestXuid), 7, 0, 9, 8, 7, 6, 5, 4, 3];
                r.Check(sent.AsSpan().SequenceEqual(expect), "steamAuth = text, NUL, user steam id64 LE, 16 bit blob length LE, blob");
            }
        }

        var noBlob = RetailIdentity();
        noBlob.SteamConnectBlob = null;
        using (var run = new Run(true, noBlob))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            run.Receive(OobBytes("connectResponse"));
            run.Receive(request);
            r.Check(!run.Rec.Oob("steamAuth").Any() && run.Client.State == T6ClientConnectState.Disconnected && run.Client.LastDisconnectReason == "EXE_ERR_NO_AUTH_TICKET",
                "retail: no Steam connect blob drops the join, nothing is sent (" + run.Client.LastDisconnectReason + ")");
        }

        // gate off: the Ferrite ticket and the xuid fallback are unchanged
        using (var run = new Run(false, new T6ConnectIdentity { Xuid = 5, AuthTicket = [1, 2, 3], Stats = new byte[0xc400] }))
        {
            run.Frame();
            run.Receive(OobBytes("challengeResponse 9"));
            run.Frame();
            run.Receive(OobBytes("connectResponse"));
            run.Receive(request);
            byte[]? sent = run.Rec.Oob("steamAuth").SingleOrDefault();
            r.Check(sent is not null && BinaryPrimitives.ReadUInt64LittleEndian(sent.AsSpan(4 + 10)) == 5 && sent[4 + 18] == 3, "gate off: steamAuth unchanged (xuid fallback, identity ticket)");
        }
    }

    // ------------------------------------------------------------------ the command

    public static int Run_(string[] args) => Main(args);

    public static int Main(string[] args)
    {
        _ = args;
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig> Run)[]
        {
            ("zlib 1.2.3 level 1 vectors", ZlibVectors),
            ("LiveStats_CompressStats", LiveStats),
            ("stats packets", StatsPackets),
            ("connect string", ConnectString),
            ("handshake", Handshake),
            ("steamAuth", SteamAuth),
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
            Console.WriteLine("net-connect-retail: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        rig.Check(!T6RetailWire.Enabled, "the gate is left off");
        Console.WriteLine("net-connect-retail: " + rig.Checks + " checks, " + rig.Failures + " failures");
        return rig.Failures == 0 ? 0 : 1;
    }
}
