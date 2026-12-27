using System.Buffers.Binary;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the retail JOIN WIRING (task G2/G4/G5/G6 wiring): no game install, no network.
//   BlackOps2CSharpTests retail-join-wiring
//   stats        the stats image and the in-memory stats come ONLY from a platform storage read (fake storage); the file names; a missing / short / zero file
//                aborts (no image, no identity); gate off: no read at all
//   identity     Xuid / SteamId from the platform ids, the retail userinfo, the stats image, the connect blob asked with the server id (pending, then ready), release
//   connection   dwGetConnectionTaskStatus equivalent: the platform connection to the server comes up
//   packet       T6PartyDatagram.MaxPacket: 1257 under the gate (0x4ee less the 5 byte Sys_SendPacket frame), 1200 off it
// ============================================================================

public static class T6RetailJoinTests
{
    const string FakePlatform = "LOCAL";   // the fake hub's users are LOCAL ids (8 byte ids); the identity builder is told so

    static long fakeNow_;

    static void Settle(T6FakeOnlineHub hub, params T6FakeOnline[] onlines)
    {
        for (int i = 0; i < 20; ++i)
        {
            hub.Step();
            foreach (var o in onlines)
                o.Pump();
        }
    }

    /// <summary>Runs the read set like the connected arm does: Update every frame, the fake clock 100 ms per frame, until it is complete / failed or <paramref name="frames"/> ran.</summary>
    static void Run(T6FakeOnlineHub hub, T6FakeOnline online, bool zombies, bool classSets, int frames, List<string>? log = null)
    {
        for (int i = 0; i < frames && !T6RetailStats.IsComplete && !T6RetailStats.Failed; ++i)
        {
            fakeNow_ += 100;
            T6RetailStats.Update(online, zombies, classSets, log is null ? null : log.Add);
            hub.Step();
            online.Pump();
        }
    }

    static byte[] ImageBytes() => T6RetailConnectTests.DemonwareImage().Bytes.ToArray();

    /// <summary>A raw deflate stream of a few bytes (a class sets stand-in).</summary>
    static byte[] DeflateBytes()
    {
        using var ms = new MemoryStream();
        using (var d = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            d.Write(Enumerable.Range(1, 64).Select(x => (byte)x).ToArray());
        return ms.ToArray();
    }

    static T6FakeOnline NewOnline(string seed, out T6FakeOnlineHub hub)
    {
        hub = new T6FakeOnlineHub("retail-join-" + seed, 77) { AutoStepOnPump = false, AcceptMembersOnly = false, TransportAuthenticated = true, MaxUnreliableBytes = 1262 };
        T6RetailStats.Reset();
        T6RetailStats.Clock = () => fakeNow_;
        T6RetailStats.RetryWindowMs = 90_000;
        T6RetailStats.AttemptTimeoutMs = 30_000;
        return hub.Attach("me");
    }

    static void Stats(T6MsgDeltaTests.Rig r)
    {
        // gate off: Update reads nothing and sets nothing
        {
            var online = NewOnline("off", out var hub);
            online.UserFiles!["mpstatsCompressed"] = ImageBytes();
            T6RetailStats.Update(online, false, false, null);
            Settle(hub, online);
            r.Check(online.UserFileReads.Count == 0 && T6RetailWire.CurrentStatsImage is null && T6RetailWire.CurrentStatsMemory is null && !T6RetailStats.IsReading,
                "gate off: no storage read, no image");
            online.Dispose();
        }

        using var gate = T6RetailWire.Override(true);

        // MP: the image comes from the read of mpstatsCompressed and nowhere else; the class sets (mpClassSets) follow while required
        {
            var online = NewOnline("mp", out var hub);
            byte[] file = ImageBytes();
            online.UserFiles!["mpstatsCompressed"] = file;
            online.UserFiles["mpClassSets"] = DeflateBytes();
            online.UserFiles["zmstatsCompressed"] = new byte[] { 1, 2, 3 };
            var log = new List<string>();
            Run(hub, online, false, true, 200, log);
            r.Check(online.UserFileReads.SequenceEqual(["mpstatsCompressed", "mpClassSets"]), "mp: exactly the stats file then mpClassSets were read (" + string.Join(",", online.UserFileReads) + ")");
            r.Check(T6RetailStats.IsComplete && T6RetailWire.CurrentStatsImage is { } image && image.Bytes.Span.SequenceEqual(file), "mp: complete, CurrentStatsImage is the file's bytes");
            var memory = T6RetailWire.CurrentStatsMemory;
            r.Check(memory is { Length: T6RetailStats.MemorySize } && memory.AsSpan(0, 6000).ContainsAnyExcept((byte)0), "mp: the in-memory stats are the inflated image");
            r.Check(T6RetailStats.ClassSetsResult == T6RetailStats.ClassSets.Found && T6RetailWire.CurrentClassSetsMemory is { Length: 64 }, "mp: the class sets were read and inflated");
            r.Check(log.Exists(l => l.Contains("every stats file is in")) && !log.Exists(l => l.Contains("FAILED")), "mp: the log says every file is in");
            int reads = online.UserFileReads.Count;
            Run(hub, online, false, true, 20);
            T6RetailStats.Update(online, false, true, null);
            r.Check(online.UserFileReads.Count == reads, "mp: a complete read set does not read again");
            T6RetailStats.Reset();
            r.Check(T6RetailWire.CurrentStatsImage is null && T6RetailWire.CurrentStatsMemory is null && T6RetailWire.CurrentClassSetsMemory is null && !T6RetailStats.IsComplete, "reset clears everything");
            online.Dispose();
        }

        // class sets not required / missing file (BD_NO_FILE) is accepted; zm name
        {
            var online = NewOnline("zm", out var hub);
            var zmMemory = T6RetailConnectTests.StatsMemory();
            T6RetailConnectTests.SealStats(zmMemory, zmMemory.Length, zombies: true);
            online.UserFiles!["zmstatsCompressed"] = T6RetailConnectTests.Compressed(zmMemory, out _);
            Run(hub, online, true, false, 100);
            r.Check(online.UserFileReads.SequenceEqual(["zmstatsCompressed"]) && T6RetailStats.IsComplete, "zm: zmstatsCompressed only, complete without class sets");
            online.Dispose();
            var online2 = NewOnline("missing-cs", out var hub2);
            online2.UserFiles!["mpstatsCompressed"] = ImageBytes();
            Run(hub2, online2, false, true, 200);
            r.Check(T6RetailStats.IsComplete && T6RetailStats.ClassSetsResult == T6RetailStats.ClassSets.Missing && T6RetailWire.CurrentClassSetsMemory is null, "class sets: a missing file is accepted (Missing)");
            online2.Dispose();
        }

        // the routed sign-in is late: reads made before it fail NotSignedIn and are retried; the stats arrive only after it
        {
            var online = NewOnline("late", out var hub);
            online.UserFiles!["mpstatsCompressed"] = ImageBytes();
            online.SetSignInState(Ferrite.Managed.SignInState.SignedOut);
            var log = new List<string>();
            Run(hub, online, false, false, 60, log);
            r.Check(T6RetailStats.IsReading && !T6RetailStats.Failed && T6RetailWire.CurrentStatsImage is null && T6RetailStats.Attempts >= 3, "late sign-in: still retrying, nothing set (" + T6RetailStats.Attempts + " attempts)");
            r.Check(log.Exists(l => l.Contains("retrying")), "late sign-in: the retries are logged");
            online.SetSignInState(Ferrite.Managed.SignInState.SignedIn);
            Run(hub, online, false, false, 300, log);
            r.Check(T6RetailStats.IsComplete && T6RetailWire.CurrentStatsImage is not null, "late sign-in: the stats load once the sign-in is up");
            online.Dispose();
        }

        // the platform never answers: the attempt is abandoned and retried, then the window ends visibly
        {
            var online = NewOnline("hang", out var hub);
            online.UserFiles!["mpstatsCompressed"] = ImageBytes();
            online.HangUserFileReads = true;
            T6RetailStats.AttemptTimeoutMs = 2_000;
            T6RetailStats.RetryWindowMs = 10_000;
            var log = new List<string>();
            Run(hub, online, false, false, 400, log);
            r.Check(T6RetailStats.Failed && T6RetailStats.LastError.Contains("did not answer") && log.Exists(l => l.Contains("abandoned")) && log.Exists(l => l.Contains("FAILED")),
                "hang: abandoned, retried, then failed visibly (" + T6RetailStats.LastError + ")");
            online.Dispose();
        }

        // aborts: short, zero, not a stream, a missing stats file, no storage
        (string Why, Action<Dictionary<string, byte[]>> Setup)[] bad =
        [
            ("short file", files => files["mpstatsCompressed"] = new byte[100]),
            ("zero file", files => files["mpstatsCompressed"] = new byte[T6RetailStatsImage.Size]),
            ("not a stream", files => { var b = new byte[T6RetailStatsImage.Size]; Array.Fill(b, (byte)0xff); files["mpstatsCompressed"] = b; }),
        ];
        foreach (var (why, setup) in bad)
        {
            var online = NewOnline("bad", out var hub);
            setup(online.UserFiles!);
            Run(hub, online, false, false, 50);
            r.Check(T6RetailStats.Failed && T6RetailWire.CurrentStatsImage is null && T6RetailWire.CurrentStatsMemory is null && T6RetailStats.LastError.Length != 0, "abort (" + why + "): no image, no stats, a reason");
            using var p = Open(online, hub, out var address);
            var blobs = new T6RetailBlobSource(online);
            bool ok = T6RetailJoin.TryBuildIdentity(online, 1, [], new T6RetailUserInfoTail(), p.Client, address, blobs, out _, out string error, FakePlatform);
            r.Check(!ok && error.Contains("stats image"), "abort (" + why + "): the identity is refused (" + error + ")");
            online.Dispose();
        }
        {
            var online = NewOnline("nofile", out var hub);
            Run(hub, online, false, false, 50);
            r.Check(T6RetailStats.HasNoStatsFile && !T6RetailStats.IsComplete && T6RetailWire.CurrentStatsImage is null, "no stats file: nothing loaded, not complete");
            online.Dispose();
        }
        {
            var online = NewOnline("nostorage", out var hub);
            online.UserFiles = null;
            Run(hub, online, false, false, 50);
            r.Check(T6RetailStats.Failed && T6RetailWire.CurrentStatsImage is null, "abort (no storage): NotSupported fails at once, no image");
            online.Dispose();
        }
        T6RetailStats.Reset();
    }

    sealed class Opened(T6PlatformDatagram client, T6PlatformDatagram server, T6FakeOnline host) : IDisposable
    {
        public T6PlatformDatagram Client => client;
        public readonly T6FakeOnline Host = host;
        public void Dispose()
        {
            client.Dispose();
            server.Dispose();
            Host.Dispose();
        }
    }

    static Opened Open(T6FakeOnline online, T6FakeOnlineHub hub, out T6NetAddress serverAddress)
    {
        var host = hub.Attach("server");
        var server = T6PlatformDatagram.Open(host, listen: true).Value!;
        server.AcceptAnyone = true;
        var client = T6PlatformDatagram.Open(online, listen: false).Value!;
        T6PlatformAddress.TryEncode(host.UserId!.Value, T6PlatformAddress.GamePurpose, out serverAddress);
        return new Opened(client, server, host);
    }

    static void Identity(T6MsgDeltaTests.Rig r)
    {
        using var gate = T6RetailWire.Override(true);
        var online = NewOnline("id", out var hub);
        T6RetailStats.Reset();
        online.UserFiles!["mpstatsCompressed"] = ImageBytes();
        Run(hub, online, false, false, 100);
        r.Check(T6RetailStats.IsComplete, "identity: the stats were read");

        using var opened = Open(online, hub, out var address);
        ulong steam = BinaryPrimitives.ReadUInt64LittleEndian(online.UserId!.Value.GetBytes());
        r.Check(T6RetailJoin.SteamIdOf(online) == 0 && T6RetailJoin.SteamIdOf(online, FakePlatform) == steam, "identity: only a STEAM user gives a steam id");
        var dvars = new List<KeyValuePair<string, string>> { new("name", "Tester"), new("rate", "25000") };
        var tail = new T6RetailUserInfoTail { Name = "Tester", Rank = 3, PrestigeOrLastDaysPlayed = 1 };
        var blobs = new T6RetailBlobSource(online);

        r.Check(!T6RetailJoin.TryBuildIdentity(online, 0, dvars, tail, opened.Client, address, blobs, out _, out string e0, FakePlatform) && e0.Contains("xuid"), "identity: a zero xuid is refused");
        r.Check(!T6RetailJoin.TryBuildIdentity(online, steam, dvars, tail, opened.Client, address, blobs, out _, out string e1) && e1.Contains("Steam"), "identity: a non-STEAM identity platform is refused");

        r.Check(T6RetailJoin.TryBuildIdentity(online, steam, dvars, tail, opened.Client, address, blobs, out var identity, out string e2, FakePlatform), "identity: built (" + e2 + ")");
        r.Check(identity.Xuid == steam && identity.SteamId == steam, "identity: xuid and steam id come from the platform id");
        r.Check(identity.UserInfo.Contains("\\xuid\\" + steam.ToString("x")) && identity.UserInfo.Contains("\\steamid\\") && identity.UserInfo.Contains("\\name\\Tester"), "identity: the retail userinfo carries xuid, steamid and name");
        r.Check(identity.RetailStats is { } img && ReferenceEquals(img, T6RetailWire.CurrentStatsImage), "identity: the stats image is the platform read");
        r.Check(identity.Stats is null, "identity: no local stats image");
        r.Check(!identity.OnlineSession && T6RetailConnectInfo.BuildConnectText(identity.UserInfo, 0x82b, 1, identity.OnlineSession, 1, true, steam, steam, 7, false).Contains("\\sessionmode\\0\\"),
            "identity: a multiplayer join sends sessionmode 0 (sSessionModeState bit 4 = zombies; the server refuses a mismatch)");
        {
            var zmTail = new T6RetailUserInfoTail { Name = "Tester", Zombies = true };
            r.Check(T6RetailJoin.TryBuildIdentity(online, steam, dvars, zmTail, opened.Client, address, blobs, out var zm, out _, FakePlatform) && zm.OnlineSession, "identity: a zombies join sends sessionmode 1");
        }
        {
            // Dvar_Sort order = I_strnicmp (fold to LOWER case): "_" (0x5f) sorts BEFORE letters, unlike an upper-case fold
            var names = new List<string> { "cgx", "cg_y", "CG_a", "cgA", "cg", "Rate", "rate2" };
            names.Sort(T6RetailJoin.CompareDvarNames);
            r.Check(string.Join(",", names) == "cg,CG_a,cg_y,cgA,cgx,Rate,rate2", "dvar order: lower-case fold, ordinal (" + string.Join(",", names) + ")");
        }

        // the connection task gate: false until the platform connection is up
        r.Check(identity.ConnectionTaskComplete is { } ready && !ready(), "connection: not complete before the platform connection is up");
        for (int i = 0; i < 20 && !identity.ConnectionTaskComplete!(); ++i)
            Settle(hub, online, opened.Host);
        r.Check(identity.ConnectionTaskComplete!(), "connection: complete once the platform connection is up");

        // the connect blob: asked with the server id, pending until the platform answers
        const ulong ServerId = 0x0110000100001234UL;
        // A real platform answers later (Steam: a call result); give the fake one step of lag so 'pending' is observable.
        hub.OperationLagSteps = 1;
        online.GameConnectionBlobSource = id => id.GetBytes().Length == 8 ? [9, 8, 7, 6] : null;
        r.Check(identity.SteamConnectBlob!(ServerId) is null && identity.SteamConnectBlobPending!(ServerId), "blob: pending right after the request");
        Settle(hub, online);
        byte[]? blob = identity.SteamConnectBlob!(ServerId);
        r.Check(blob is { Length: 4 } && !identity.SteamConnectBlobPending!(ServerId), "blob: ready after the platform answered");
        r.Check(online.GameConnectionBlobRequests.Count == 1 && BinaryPrimitives.ReadUInt64LittleEndian(online.GameConnectionBlobRequests[0].GetBytes()) == ServerId
            && online.GameConnectionBlobRequests[0].Platform == "STEAM", "blob: requested once, with the server's steam id");
        blobs.Release();
        r.Check(online.GameConnectionBlobReleases == 1, "blob: released");

        // a platform that cannot make blobs: not pending, no blob (the connect flow drops the join)
        var online2 = hub.Attach("other");
        var blobs2 = new T6RetailBlobSource(online2);
        r.Check(blobs2.Get(5) is null && blobs2.Pending(5), "blob (unsupported): pending first");
        Settle(hub, online2);
        r.Check(blobs2.Get(5) is null && !blobs2.Pending(5), "blob (unsupported): then neither blob nor pending");
        hub.OperationLagSteps = 0;
        T6RetailStats.Reset();
        online.Dispose();
    }

    // ------------------------------------------------------------------ the stats image decode (FinishStatsDownload + CheckStatsImage)

    static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var d = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            d.Write(data);
        return ms.ToArray();
    }

    /// <summary>An expanded image like a real account's: a sealed stats body of <paramref name="statsSize"/> bytes, other data, then [stats size][0x11292012].</summary>
    static byte[] WithTrailer(int statsSize, int extra, bool zombies, uint? sizeWord = null)
    {
        byte[] expanded = new byte[statsSize + extra + 8];
        T6RetailConnectTests.Gen(Math.Min(statsSize, 6000)).CopyTo(expanded, 0);
        for (int i = 6000; i < statsSize; ++i)
            expanded[i] = (byte)(i * 7);
        T6RetailConnectTests.SealStats(expanded, statsSize, zombies);
        for (int i = 0; i < extra; ++i)
            expanded[statsSize + i] = (byte)(0x55 + i);
        BinaryPrimitives.WriteUInt32LittleEndian(expanded.AsSpan(expanded.Length - 8), sizeWord ?? (uint)statsSize);
        BinaryPrimitives.WriteUInt32LittleEndian(expanded.AsSpan(expanded.Length - 4), T6RetailStats.ParityTrailerMagic);
        return expanded;
    }

    static void Decode(T6MsgDeltaTests.Rig r)
    {
        byte[] mem = new byte[T6RetailStats.MemorySize];
        // a trailer image (50968 = 49410 + 1550 + 8 on a real account; here 12000 + 100 + 8)
        byte[] expanded = WithTrailer(12000, 100, false);
        r.Check(T6RetailStats.TryDecode(Deflate(expanded), false, mem, out int size, out string e0) && size == 12000, "decode: a trailer image gives its stats size (" + e0 + ")");
        r.Check(mem.AsSpan(0, 12000).SequenceEqual(expanded.AsSpan(0, 12000)) && !mem.AsSpan(12000).ContainsAnyExcept((byte)0), "decode: the stats are the first statsSize bytes, zero padded to 0xc400 (the filler is cut)");
        // an expansion above 0xc400 is fine while the trailer says the stats are smaller
        r.Check(T6RetailStats.TryDecode(Deflate(WithTrailer(T6RetailStats.MemorySize - 20, 3000, false)), false, mem, out size, out _) && size == T6RetailStats.MemorySize - 20, "decode: an expansion larger than 0xc400 passes through the trailer");
        // a plain 0xc400 image (no trailer) is the whole expansion
        byte[] plain = T6RetailConnectTests.StatsMemory();
        r.Check(T6RetailStats.TryDecode(Deflate(plain), false, mem, out size, out _) && size == plain.Length && mem.AsSpan().SequenceEqual(plain), "decode: no trailer = the whole expansion");

        // refusals
        r.Check(!T6RetailStats.TryDecode(Deflate(WithTrailer(12000, 100, false)), true, mem, out _, out string eP) && eP.Contains("product"), "decode: the other product's flag is refused (MP stats in zombies)");
        r.Check(T6RetailStats.TryDecode(Deflate(WithTrailer(12000, 100, true)), true, mem, out size, out _) && size == 12000, "decode: zombies stats in zombies");
        byte[] badSum = WithTrailer(12000, 100, false);
        badSum[500] ^= 0xff;
        r.Check(!T6RetailStats.TryDecode(Deflate(badSum), false, mem, out _, out string eC) && eC.Contains("checksum"), "decode: a wrong checksum is refused");
        r.Check(!T6RetailStats.TryDecode(Deflate(WithTrailer(12000, 100, false, sizeWord: 99999)), false, mem, out _, out _), "decode: a stats size past the expansion is refused (size 0)");
        r.Check(!T6RetailStats.TryDecode(Deflate(WithTrailer(12000, 100, false, sizeWord: 8)), false, mem, out _, out _), "decode: a stats size under 9 is refused");
        byte[] huge = new byte[T6RetailStats.MemorySize + 4];
        T6RetailConnectTests.SealStats(huge, huge.Length, false);
        r.Check(!T6RetailStats.TryDecode(Deflate(huge), false, mem, out _, out _), "decode: no trailer and larger than the stats buffer is refused");
        r.Check(!T6RetailStats.TryDecode(Deflate(new byte[5]), false, mem, out _, out _), "decode: an expansion under 9 bytes is refused");
        r.Check(!T6RetailStats.TryDecode(new byte[] { 0xff, 0xff, 0xff }, false, mem, out _, out _), "decode: garbage is refused");

        // the connect upload takes the same path: the trailer image builds an upload that inflates to the stats
        using (T6RetailWire.Override(true))
        {
            var image = T6RetailStatsImage.FromDemonwareRead(Deflate(expanded), out _)!;
            r.Check(T6LiveStats.TryBuildUpload(image, out byte[] up, out int upLength, out _, out string e1), "upload: a trailer image builds an upload (" + e1 + ")");
            byte[] back = new byte[T6RetailStats.MemorySize];
            r.Check(upLength > 0 && T6Zlib123.Decompress(up.AsSpan(0, upLength), back) == T6RetailStats.MemorySize && back.AsSpan(0, 12000).SequenceEqual(expanded.AsSpan(0, 12000))
                && !back.AsSpan(12000).ContainsAnyExcept((byte)0), "upload: the compressed upload is the 0xc400 stats buffer (no trailer), as LiveStats_CompressStats");
        }

        // the real account's file, when it is on this machine (not part of the repository)
        const string RealFile = @"I:\github\BlackOps2\build\online-run\stats_dump_mpstats.z";
        if (File.Exists(RealFile))
        {
            byte[] real = File.ReadAllBytes(RealFile);
            r.Check(T6RetailStats.TryDecode(real, false, mem, out size, out string e2) && size == 49410, "real file: decodes to stats size 49410 (" + real.Length + " compressed; " + e2 + ")");
            r.Check(mem[8] == 2 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(mem.AsSpan(4)) == 244, "real file: MP product flag, stats DDL version 244");
        }
        else
            Console.WriteLine("retail-join-wiring: the real stats file is not on this machine; that check is skipped");
    }

    // The party preload (CL_ConnectFromParty 005525a0 -> CL_Client_PartyPreloadMap_desc 005524d0, CUI flag 8) and the remote session request: one load only, the session joins
    // once the gamestate has arrived whichever came last, another map falls back to the load, no preload is the connect as ever.
    static void Preload(T6MsgDeltaTests.Rig r)
    {
        var stage = T6RemoteClientDriver.Stage.Idle;
        const string map = "mp_overflow";
        // host: CL_ParseGamestate's level load
        r.Check(LuiCodHost.PlanRemoteLevelLoad(true, map, "mp_overflow") == LuiCodHost.RemoteLevelLoad.UsePreloaded, "preload: flag 8 and the same map: the gamestate does not load again");
        r.Check(LuiCodHost.PlanRemoteLevelLoad(true, map, "MP_Overflow") == LuiCodHost.RemoteLevelLoad.UsePreloaded, "preload: the map names compare ignoring case");
        r.Check(LuiCodHost.PlanRemoteLevelLoad(true, map, "mp_raid") == LuiCodHost.RemoteLevelLoad.ReloadOtherMap, "preload: another map than the preload loads the gamestate's map");
        r.Check(LuiCodHost.PlanRemoteLevelLoad(false, map, "mp_overflow") == LuiCodHost.RemoteLevelLoad.LoadLevel, "preload: no flag 8 (useMapPreloading off, plain connect): load as ever");
        r.Check(LuiCodHost.PlanRemoteLevelLoad(true, null, "mp_overflow") == LuiCodHost.RemoteLevelLoad.LoadLevel, "preload: flag 8 without a recorded preload: load");
        // session request: the level finished loading BEFORE the gamestate (driver still in Handshake)
        r.Check(T6RemoteSessionRequests.Classify(T6RemoteClientDriver.Stage.Handshake, map, "", "mp_overflow") == T6RemoteSessionRequest.WaitForGamestate, "preload: loaded before the gamestate: the request waits");
        r.Check(T6RemoteSessionRequests.Classify(T6RemoteClientDriver.Stage.Handshake, map, "", "mp_raid") == T6RemoteSessionRequest.NotRemote, "preload: another loaded world is not this connection's");
        // ... then the gamestate arrives for the same map: the single load's session joins
        r.Check(T6RemoteSessionRequests.Classify(T6RemoteClientDriver.Stage.Loading, null, "mp_overflow", "mp_overflow") == T6RemoteSessionRequest.Join, "preload: gamestate parsed, same map: join");
        // gamestate FIRST (the preload is still loading): the session request of the finished load joins at once
        r.Check(T6RemoteSessionRequests.Classify(T6RemoteClientDriver.Stage.Loading, null, "mp_overflow", "mp_overflow") == T6RemoteSessionRequest.Join, "preload: gamestate before the load finished: join when it is handed over");
        // mismatch: the gamestate's map was loaded after the preload's; the preloaded world's request is a mismatch, not a join
        r.Check(T6RemoteSessionRequests.Classify(T6RemoteClientDriver.Stage.Loading, null, "mp_raid", "mp_overflow") == T6RemoteSessionRequest.MapMismatch, "preload: server names another map: the preloaded world does not join");
        // no preload: Idle is not remote; Loading behaves as before
        r.Check(T6RemoteSessionRequests.Classify(stage, null, "", "mp_overflow") == T6RemoteSessionRequest.NotRemote, "no preload, no connection: listen server path");
        r.Check(T6RemoteSessionRequests.Classify(T6RemoteClientDriver.Stage.Handshake, null, "", "mp_overflow") == T6RemoteSessionRequest.NotRemote, "no preload: a handshake alone does not claim the world");
    }

    static void Packet(T6MsgDeltaTests.Rig r)
    {
        r.Check(T6PartyDatagram.MaxPacket == 1200, "packet: gate off keeps 1200");
        using (T6RetailWire.Override(true))
            r.Check(T6PartyDatagram.MaxPacket == T6PartyDatagram.RetailMaxPacket && 1223 <= T6PartyDatagram.MaxPacket, "packet: gate on is the platform cap, a 1223 byte pseg datagram passes");
        r.Check(T6PartyDatagram.MaxPacket == 1200, "packet: the gate is left off");
    }

    // ---- client connect state machine under the retail gate (recomp CL_DispatchConnectionlessPacket 004de7b0 / CL_DisconnectPacket 004de230 / CL_ReadyToSendPacket 004ccd20)
    static (T6InProcessDatagramPair Pair, T6NetClientEndpoint Client, List<string> Ended) Challenged()
    {
        var pair = new T6InProcessDatagramPair(64, 2048);
        var client = new T6NetClientEndpoint();
        var ended = new List<string>();
        client.Disconnected += ended.Add;
        client.Failed += ended.Add;
        client.Connect(pair.B, pair.A.LocalAddress, new T6ConnectIdentity(), 1234, 0);
        client.Frame(10);
        T6NetOob.Print(pair.A, pair.B.LocalAddress, "challengeResponse 55");
        client.Frame(20);
        return (pair, client, ended);
    }

    static void ClientPath(T6MsgDeltaTests.Rig r)
    {
        using var gate = T6RetailWire.Override(true);
        {
            var (pair, client, ended) = Challenged();
            r.Check(client.State == T6ClientConnectState.Challenging && client.Challenge == 55, "challengeResponse: CA_CHALLENGING with the challenge");
            r.Check(!client.ReadyToSendPacket(5000), "CL_ReadyToSendPacket: no packet before the netchan exists");
            T6NetOob.Print(pair.A, pair.B.LocalAddress, "disconnect EXE_PLAYERKICKED_BAN");
            client.Frame(30);
            r.Check(ended.Count == 1 && ended[0] == "EXE_PLAYERKICKED", "CL_DisconnectError: the ban reason is shown as EXE_PLAYERKICKED (" + string.Join(",", ended) + ")");
        }
        {
            var (pair, client, ended) = Challenged();
            T6NetOob.Print(pair.A, pair.B.LocalAddress, "disconnect");
            client.Frame(30);
            r.Check(ended.Count == 1 && ended[0] == "EXE_SERVER_DISCONNECTED", "CL_DisconnectPacket: no reason is EXE_SERVER_DISCONNECTED (" + string.Join(",", ended) + ")");
        }
        {
            var (pair, client, ended) = Challenged();
            T6NetOob.Print(pair.A, pair.B.LocalAddress, "disconnect EXE_MATCHENDED");
            client.Frame(30);
            r.Check(ended.Count == 1 && ended[0] == "EXE_DISCONNECTED", "CL_DisconnectError: EXE_MATCHENDED ends the connection cleanly (" + string.Join(",", ended) + ")");
        }
        r.Check(T6NetClientEndpoint.DisconnectErrorText("hostquit") == "EXE_DISCONNECTED" && T6NetClientEndpoint.DisconnectErrorText("EXE_BAD_STATS") == "EXE_BAD_STATS", "CL_DisconnectError: hostquit clean, other reasons kept");

        // usercmd default: the retail inputs carry the angles of cl.snap.ps, the Ferrite mirror does not
        byte[] ps = new byte[GL.playerState_s.Size];
        BinaryPrimitives.WriteSingleLittleEndian(ps.AsSpan(GL.playerState_s.viewangles + 4), 90f);
        BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), 0x1234);
        var retail = T6RemoteUplinkDefaults.FromRetailPlayerState(ps);
        var mirror = T6RemoteUplinkDefaults.FromPlayerState(ps);
        byte[] a = new byte[T6UsercmdWire.Size], b = new byte[T6UsercmdWire.Size];
        T6RemoteUplinkDefaults.Fill(retail, a);
        T6RemoteUplinkDefaults.Fill(mirror, b);
        r.Check(BinaryPrimitives.ReadInt32LittleEndian(a.AsSpan(GL.usercmd_s.angles + 4)) != 0 && BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(GL.usercmd_s.angles + 4)) == 0,
            "MSG_SetDefaultUserCmd: the retail inputs include the view yaw");
        r.Check(BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(GL.usercmd_s.weapon)) == 0x1234, "MSG_SetDefaultUserCmd: the full weaponData is kept");
    }

    // ---- the retail prediction archive (CL_Save/GetPredicted..ForServerTime) and the reliable connectionless layer ("R" bundles, "RA %i")
    static void ArchiveAndBundle(T6MsgDeltaTests.Rig r)
    {
        using var gate = T6RetailWire.Override(true);
        var sample = new T6PredictedSample(1f, 2f, 3f, 4f, 5f, 6f, 77, 3);
        var archive = new T6ClientArchive(() => sample);
        archive.SavePredictedPlayer(100);
        archive.SavePredictedPlayer(100);
        r.Check(archive.Index == 1, "archive: the same server time is stored once (index " + archive.Index + ")");
        sample = new T6PredictedSample(10f, 20f, 30f, 0f, 0f, 0f, 78, 4);
        archive.SavePredictedPlayer(150);
        byte[] ps = new byte[GL.playerState_s.Size];
        r.Check(archive.GetPredictedPlayer(120, ps) && BinaryPrimitives.ReadSingleLittleEndian(ps.AsSpan(GL.playerState_s.origin)) == 1f
            && BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(GL.playerState_s.bobCycle)) == 77, "archive: a time between two entries takes the older one");
        r.Check(archive.GetPredictedPlayer(150, ps) && BinaryPrimitives.ReadSingleLittleEndian(ps.AsSpan(GL.playerState_s.origin + 8)) == 30f
            && BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(GL.playerState_s.movementDir)) == 4, "archive: the exact entry");
        r.Check(!archive.VehicleArchiveIsStale(150), "archive: the vehicle test is false right after the player save (retail quirk)");
        archive.Reset();
        r.Check(archive.Index == 0 && archive.ServerTimeAt(0) == 0, "archive: the gamestate clears it");

        var (pair, client, ended) = Challenged();
        byte[] bundle = [(byte)'R', (byte)'\n', 7, 0, .. System.Text.Encoding.Latin1.GetBytes("disconnect EXE_MATCHENDED"), 0];
        byte[] datagram = new byte[4 + bundle.Length];
        datagram.AsSpan(0, 4).Fill(0xff);
        bundle.CopyTo(datagram.AsSpan(4));
        pair.A.Send(pair.B.LocalAddress, datagram);
        client.Frame(40);
        r.Check(ended.Count == 1 && ended[0] == "EXE_DISCONNECTED", "R bundle: its entry was dispatched (" + string.Join(",", ended) + ")");
        byte[] buffer = new byte[2048];
        string ack = "";
        while (pair.A.TryReceive(buffer, out int length, out _))
            if (length > 4 && buffer[4] == (byte)'R' && buffer[5] == (byte)'A')
                ack = System.Text.Encoding.Latin1.GetString(buffer.AsSpan(4, length - 4));
        r.Check(ack == "RA 7", "R bundle: the sender gets 'RA 7' back (" + ack + ")");
    }

    // ---- the lanes a retail snapshot hands the cgame (missiles, glass)
    static void Lanes(T6MsgDeltaTests.Rig r)
    {
        using var gate = T6RetailWire.Override(true);
        var snap = new T6RetailClSnapshot { Valid = true, ServerTime = 1000, MessageNum = 5 };
        byte[] Image(int number, short type, int link = 0, bool tagged = false)
        {
            byte[] image = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), number);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), type);
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.clientLinkInfo), (ushort)link);
            if (link != 0 && !tagged)
                image[GL.entityState_s.clientLinkInfo + 3] |= 2;
            return image;
        }
        snap.AppendEntity(3, Image(3, 1));                    // a player: not a missile, only a parent
        snap.AppendEntity(7, Image(7, 4));                    // a free missile
        snap.AppendEntity(9, Image(9, 4, link: 4, tagged: false)); // a missile linked to entity 3 without a tag
        snap.AppendEntity(11, Image(11, 4, link: 4, tagged: true)); // a missile linked to entity 3 through a tag: left out
        ServerSnapshot port = snap.ToServerSnapshot();
        r.Check(port.Extensions.TryGetValue(T6ServerGame.MissileStateExtension, out byte[]? lane), "lanes: a missile lane exists");
        if (lane is not null)
        {
            T6MissilePresentation.State[] states = T6MissilePresentation.Decode(lane);
            r.Check(states.Select(s => s.Slot).SequenceEqual([3, 7, 9]), "lanes: missiles 7 and 9 plus the parent 3, the tagged-linked 11 left out (" + string.Join(",", states.Select(s => s.Slot)) + ")");
            r.Check(states.Single(s => s.Slot == 9).ParentValid && !states.Single(s => s.Slot == 7).ParentValid, "lanes: the untagged link is kept, the free missile has none");
        }
        r.Check(T6RetailClSnapshot.BuildGlassLane(new T6RetailGlassUpdate(), 4) is null, "lanes: no glass change, no glass lane");
        var glass = new T6RetailGlassUpdate { Present = true };
        glass.Entries.Add(new T6RetailGlass(2, 1, 0, 0, 0, 0, 0, 0));
        byte[]? glassLane = T6RetailClSnapshot.BuildGlassLane(glass, 4);
        r.Check(glassLane is { Length: >= 4 } && BinaryPrimitives.ReadUInt16LittleEndian(glassLane.AsSpan(glassLane.Length - 2)) == T6RetailGlassUpdate.EndMarker, "lanes: the glass lane ends with the 0x75ca marker");
        r.Check(snap.ToServerSnapshot(glass, 4).Extensions.ContainsKey(T6ServerGame.GlassStateExtension), "lanes: the gamestate's glass joins the first snapshot");
        r.Check(!port.Extensions.ContainsKey(T6ServerGame.PlayerPresentationExtension), "lanes: without a client-side producer the player lane is absent (as before)");
        PlayerLane(r);
    }

    // The player presentation the retail client resolves itself (CG_SetNextSnap's clientinfo copy + BG_UpdatePlayerDObj), decoded by the existing readers.
    sealed class FakePlayerContent : IT6RetailPlayerContent
    {
        static readonly Dictionary<string, string[]> Models = new()
        {
            ["body_mp"] = ["j_mainroot", "j_spine4", "tag_weapon_right", "tag_hat", "tag_weapon_left"],
            ["gun_mp"] = ["tag_weapon", "tag_sight", "tag_clip"],
            ["hat_mp"] = ["j_hat"],
            ["hat2_mp"] = ["j_hat2"],
            ["knife_mp"] = ["tag_knife"],
            ["clip_mp"] = ["tag_clipbody"],
        };
        readonly Dictionary<string, uint> headers = [];
        public int Rev, ComposeCalls;
        public int Revision => Rev;
        public void ConditionState(int torsoAnim, uint offhandWeapon, bool offhandVisible, out bool usingKnife, out bool usingGrenade)
        {
            usingKnife = torsoAnim == 99;   // BG_IsKnifeMeleeAnim
            usingGrenade = false;
        }
        public bool ComposeItem(uint weapon, out T6RetailModelRef model, List<T6RetailModelSpec> attachments) => TryModel("gun_mp", out model);
        public (System.Numerics.Vector3 Translation, System.Numerics.Quaternion Rotation)[] BindPose(in T6RetailModelRef model) =>
            model.Bones.Select((_, i) => (new System.Numerics.Vector3(i, 0, 0), System.Numerics.Quaternion.Identity)).ToArray();
        public bool TryModel(string name, out T6RetailModelRef model)
        {
            if (!Models.TryGetValue(name, out string[]? bones)) { model = default; return false; }
            if (!headers.TryGetValue(name, out uint header)) headers[name] = header = 0x1000u + (uint)headers.Count * 0x100u;
            model = new T6RetailModelRef(header, name, bones);
            return true;
        }

        public T6RetailWeaponComposition ComposeWeapons(in T6RetailWeaponInputs inputs)
        {
            var composition = new T6RetailWeaponComposition();
            ++ComposeCalls;
            if (inputs.UsingKnife && TryModel("knife_mp", out var knife))
                composition.Models.Add(new T6RetailModelSpec(knife, "tag_weapon_left", 0, false, default, default));
            if ((inputs.Primary & 0xff) != 0 && TryModel("gun_mp", out var gun))
            {
                composition.Held = 1;
                composition.Models.Add(new T6RetailModelSpec(gun, inputs.LeftHandGun ? "tag_weapon_left" : "tag_weapon_right", 0, false, default, default));
                composition.HeldHideTags = ["tag_clip"];
                if (inputs.ShowClip && TryModel("clip_mp", out var clip))
                    composition.Models.Add(new T6RetailModelSpec(clip, "tag_weapon_left", 0, false, default, default));
            }
            composition.WeaponEnd = composition.Models.Count + 1;
            return composition;
        }

        static readonly (int Milliseconds, string Name)[] Notes = [(100, "anim_gunhand = \"left\""), (300, "attach clip left"), (500, "detach clip left"), (700, "drop clip")];
        public uint ClipWorldModel(uint weapon) => (weapon & 0xff) != 0 && TryModel("clip_mp", out var clipModel) ? clipModel.Header : 0;
        public bool RocketLauncher;
        public bool IsRocketLauncher(uint weapon) => RocketLauncher;
        public void CrossedNotetracks(uint bodyHeader, int animation, int fromMilliseconds, int toMilliseconds, bool fromStart, List<string> names)
        {
            if (animation != 33) return;
            foreach (var (milliseconds, name) in Notes)
                if ((fromStart ? milliseconds >= 0 : milliseconds > fromMilliseconds) && milliseconds <= toMilliseconds) names.Add(name);
        }

        public bool WeaponGeometry(uint weapon, byte weaponModel, bool leftHandGun, out float minsX, out float maxsX, out float baseTransX, out string tag)
        {
            minsX = -2f; maxsX = 6f; baseTransX = 0f;
            tag = leftHandGun ? "tag_weapon_left" : "tag_weapon_right";
            return (weapon & 0xff) != 0;
        }
    }

    static void PlayerLane(T6MsgDeltaTests.Rig r)
    {
        string[] configstrings = new string[T6RetailGamestate.MaxConfigstrings];
        Array.Fill(configstrings, "");
        configstrings[T6RetailPlayerPresentation.ModelConfigstring + 5] = "body_mp";
        configstrings[T6RetailPlayerPresentation.ModelConfigstring + 6] = "hat_mp";
        configstrings[T6RetailPlayerPresentation.TagConfigstring + 2] = "tag_hat";
        var content = new FakePlayerContent();
        var lane = new T6RetailPlayerPresentation(() => content);
        lane.Gamestate(configstrings);

        var snap = new T6RetailClSnapshot { Valid = true, ServerTime = 2000, MessageNum = 9 };
        byte[] Entity(int number, short type, int clientNum, uint primary = 0, int torso = 22)
        {
            byte[] image = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), number);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), type);
            image[GL.entityState_s.clientNum] = (byte)clientNum;
            int pos = GL.entityState_s.lerp + GL.LerpEntityState.pos;
            image[pos + GL.trajectory_t.trType] = 2;                                                    // TR_INTERPOLATE
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(pos + GL.trajectory_t.trBase), 10f + number);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(pos + GL.trajectory_t.trBase + 4), 20f);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(pos + GL.trajectory_t.trBase + 8), 30f);
            image[GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trType] = 2;
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 12), primary);   // lerp.u.player.primaryWeapon
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon), primary);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.un2), 11);              // un2.anim.legsAnim
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.un2 + 4), torso);          // torsoAnim
            return image;
        }
        snap.AppendEntity(0, Entity(0, 1, 0, 5));      // the recipient's own body: left out
        snap.AppendEntity(3, Entity(3, 1, 3, 5));      // another player holding weapon 5
        snap.AppendEntity(7, Entity(7, 4, 0));         // a missile: listed, no models
        snap.AppendEntity(9, Entity(9, 3, 0, 5));      // a dropped weapon (CG_Item)
        snap.AppendEntity(10, Entity(10, 1, 3, 5, 99)); // a player in a knife melee animation (usingKnife)
        snap.AppendEntity(11, Entity(11, 2, 3, 5));    // the corpse of client 3: no held weapon (BG_GetPlayerWeaponForDObj)
        byte[] client = new byte[GL.clientState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(client.AsSpan(GL.clientState_s.clientIndex), 3);
        BinaryPrimitives.WriteInt32LittleEndian(client.AsSpan(GL.clientState_s.modelindex), 5);
        BinaryPrimitives.WriteInt32LittleEndian(client.AsSpan(GL.clientState_s.attachModelIndex), 6);
        BinaryPrimitives.WriteInt32LittleEndian(client.AsSpan(GL.clientState_s.attachTagIndex), 2);
        snap.AppendClient(client);

        byte[]? bytes = lane.Build(snap, 0);
        r.Check(bytes is not null, "player lane: built");
        if (bytes is null) return;
        ServerSnapshot port = snap.ToServerSnapshot(null, 0, bytes);
        r.Check(port.Extensions.TryGetValue(T6ServerGame.PlayerPresentationExtension, out byte[]? carried) && ReferenceEquals(carried, bytes), "player lane: the snapshot carries it");

        // the existing composition decoder (T6PlayerDObjCompositions reads the t6.player-models lane as the live client does)
        var decoded = new T6PlayerDObjCompositions(_ => { });
        decoded.Snapshot(port);
        var player = decoded.Find(3);
        r.Check(decoded.Count == 5 && decoded.Find(0) is null, "player lane: two players, the corpse, the missile and the item (" + decoded.Count + ")");
        r.Check(decoded.Find(9) is { EntityType: 3 } item && item.Models.SequenceEqual(["gun_mp"]), "player lane: CG_Item draws the dropped weapon's world model");
        r.Check(decoded.Find(10) is { } knifing && knifing.Models.SequenceEqual(["body_mp", "knife_mp", "gun_mp", "hat_mp"]), "player lane: usingKnife adds the melee model (BG_IsKnifeMeleeAnim of the torso animation)");
        r.Check(player is { EntityType: 1 } && player.Models.SequenceEqual(["body_mp", "gun_mp", "hat_mp"]), "player lane: body, held weapon, attachment, in BG_UpdatePlayerDObj order");
        r.Check(player is not null && player.Parents.SequenceEqual(new byte[] { 0xff, 2, 3 }), "player lane: DObj-wide parent bones (tag_weapon_right = 2, tag_hat = 3)");
        r.Check(player is not null && player.HidePartBits[0] == 0x80000000u >> 7 && player.HidePartBits.Skip(1).All(w => w == 0), "player lane: the held weapon's hide tag (tag_clip = DObj bone 7)");
        r.Check(decoded.Find(11) is { EntityType: 2 } corpse && corpse.Models.SequenceEqual(["body_mp", "hat_mp"]), "player lane: a corpse holds no weapon");
        r.Check(decoded.Find(7) is { EntityType: 4, Models.Length: 0 }, "player lane: a missile is listed without models");

        // the derived records: animation numbers, no poses (what T6DerivedPlayerPoses animates)
        using var input = new BinaryReader(new MemoryStream(bytes, writable: false));
        var wire = new T6PresentationWireReader();
        r.Check(wire.ReadPreamble(input), "player lane: version 10 preamble");
        int count = input.ReadInt32();
        bool sawPlayer = false;
        for (int i = 0; i < count; ++i)
        {
            int slot = input.ReadInt32(), generation = input.ReadInt32();
            var origin = new System.Numerics.Vector3(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
            for (int n = 0; n < 7; ++n) _ = input.ReadSingle();                                         // rotation, trajectory delta
            uint eFlags = input.ReadUInt32();
            int type = input.ReadInt32();
            for (int w = 0; w < 5; ++w) _ = input.ReadUInt32();
            int modelCount = input.ReadInt32();
            wire.ReadModels(input, modelCount);
            if (slot == 9)
            {
                r.Check(modelCount == 1 && !wire.At(0).Derived && wire.At(0).HasPoses && wire.At(0).Count == 3 && wire.At(0).Positions[2].X == 2f, "player lane: an item carries its bind pose, no animation numbers");
                continue;
            }
            if (slot != 3) continue;
            sawPlayer = true;
            r.Check(generation == 0 && origin == new System.Numerics.Vector3(13f, 20f, 30f) && eFlags == 8 && type == 1 && modelCount == 3, "player lane: slot 3 pose, flags and model count");
            r.Check(wire.At(0).Derived && !wire.At(0).HasPoses && wire.At(0).Legs == 11 && wire.At(0).Torso == 22 && wire.At(1).Derived && wire.At(1).Legs == 11,
                "player lane: derived records with the entity's legs / torso animation numbers");
            r.Check(wire.At(1).Parent == 2 && wire.At(2).Parent == 3 && wire.At(0).Name == "body_mp", "player lane: the record parents and names");
        }
        r.Check(sawPlayer && input.BaseStream.Position == input.BaseStream.Length, "player lane: slot 3 present, no trailing bytes");

        // content not ready: no lane (the cgame keeps its last-known players)
        var notReady = new T6RetailPlayerPresentation(() => null);
        notReady.Gamestate(configstrings);
        r.Check(notReady.Build(snap, 0) is null, "player lane: none while the content is not loaded");

        // CL_ConfigstringModified: a "2" server command changes the table the next snapshot is resolved from
        lane.ServerCommand("2 " + (T6RetailPlayerPresentation.ModelConfigstring + 6) + " \"hat2_mp\"");
        snap.ServerTime = 2050;
        byte[]? changed = lane.Build(snap, 0);
        r.Check(changed is not null, "player lane: built again after a configstring change");
        if (changed is not null)
        {
            var again = new T6PlayerDObjCompositions(_ => { });
            again.Snapshot(snap.ToServerSnapshot(null, 0, changed));
            r.Check(again.Find(3) is { } moved && moved.Models.SequenceEqual(["body_mp", "gun_mp", "hat2_mp"]), "player lane: a configstring changed after the gamestate resolves the new attachment model");
        }
        lane.ServerCommand("2 99999 \"x\"");   // out of range: ignored here (retail: ERR_DROP in the cgame)
        lane.ServerCommand("3 " + (T6RetailPlayerPresentation.ModelConfigstring + 6) + " \"x\"");        // not a configstring command

        // the content moved on (the weapon registry filled): every cached composition is rebuilt
        int calls = content.ComposeCalls;
        snap.ServerTime = 2100;
        lane.Build(snap, 0);
        r.Check(content.ComposeCalls == calls, "player lane: unchanged inputs reuse the cached compositions (" + (content.ComposeCalls - calls) + " rebuilds)");
        content.Rev = 1;
        snap.ServerTime = 2150;
        lane.Build(snap, 0);
        r.Check(content.ComposeCalls > calls, "player lane: a new content revision rebuilds the compositions");

        // a configstring too big for one command: "%" starts the buffer, "&" appends, "'" appends and applies it (CL_CGameNeedsServerCommand)
        int hatIndex = T6RetailPlayerPresentation.ModelConfigstring + 6;
        lane.ServerCommand("% " + hatIndex + " \"hat\"");
        lane.ServerCommand("& 0 \"_\"");
        lane.ServerCommand("' 0 \"mp\"");
        snap.ServerTime = 3100;
        byte[]? assembled = lane.Build(snap, 0);
        var big = new T6PlayerDObjCompositions(_ => { });
        if (assembled is not null) big.Snapshot(snap.ToServerSnapshot(null, 0, assembled));
        r.Check(big.Find(3) is { } viaBig && viaBig.Models.SequenceEqual(["body_mp", "gun_mp", "hat_mp"]), "player lane: a big configstring assembled from fragments is applied");

        // CG_UpdateWeaponVisibilityInternal: the weapon is clipped into a wall: ci->hideWeapon hides the weapon model's bones in the next lane
        var forward = new System.Numerics.Vector3(1, 0, 0);
        float second = 0.5f;
        float Blocked(System.Numerics.Vector3 start, System.Numerics.Vector3 end) => start == System.Numerics.Vector3.Zero && end.X > 0 ? 0f : second;
        lane.UpdateWeaponVisibility(3, 3200, tag => tag == "tag_weapon_right" ? (System.Numerics.Vector3.Zero, forward) : null, new System.Numerics.Vector3(-50, 0, 0), Blocked);
        snap.ServerTime = 3250;
        byte[]? clipped = lane.Build(snap, 0);
        if (clipped is not null) big.Snapshot(snap.ToServerSnapshot(null, 0, clipped));
        // gun_mp bones sit at DObj bones 5, 6, 7: all hidden; hide tags of the weapon are not applied in this arm
        r.Check(big.Find(3) is { } hidden && hidden.HidePartBits[0] == (0x80000000u >> 5 | 0x80000000u >> 6 | 0x80000000u >> 7), "player lane: hideWeapon hides every bone of the held weapon's model");
        second = 1f;   // the view reaches the weapon: visible again (a hidden weapon is tested on every call)
        lane.UpdateWeaponVisibility(3, 3260, tag => (System.Numerics.Vector3.Zero, forward), new System.Numerics.Vector3(-50, 0, 0), Blocked);
        snap.ServerTime = 3300;
        byte[]? shown = lane.Build(snap, 0);
        if (shown is not null) big.Snapshot(snap.ToServerSnapshot(null, 0, shown));
        r.Check(big.Find(3) is { } visible && visible.HidePartBits[0] == 0x80000000u >> 7, "player lane: a weapon in view shows again with its hide tags");
        r.Check(T6RetailWeaponVisibility.IsWeaponVisible(default, forward, -2f, 6f, 0f, default, (a, b) => 1f), "weapon visibility: a clear box is visible");
        r.Check(!T6RetailWeaponVisibility.IsWeaponVisible(default, forward, -2f, 6f, 0f, default, (a, b) => a == default && b.X > 0 ? 0.5f : 0.25f),
            "weapon visibility: 4 units blocked and the view origin blocked: hidden");
        r.Check(T6RetailWeaponVisibility.IsWeaponVisible(default, forward, -2f, 6f, 0f, default, (a, b) => 0.75f),
            "weapon visibility: 2 units blocked (under 3): visible without the second trace");

        // notetracks of the animation the derived pose plays: anim_gunhand = "left", then the clip in hand, then it is put away
        var notes = new T6RetailPlayerPresentation(() => content);
        notes.Gamestate(configstrings);
        var noteSnap = new T6RetailClSnapshot { Valid = true, ServerTime = 4000, MessageNum = 20 };
        noteSnap.AppendEntity(4, Entity(4, 1, 3, 5, 33));
        noteSnap.AppendClient(client);
        var noteView = new T6PlayerDObjCompositions(_ => { });
        T6PlayerDObjCompositions.Composition? Step(int time)
        {
            noteSnap.ServerTime = time;
            byte[]? built = notes.Build(noteSnap, 0);
            if (built is null) return null;
            noteView.Snapshot(noteSnap.ToServerSnapshot(null, 0, built));
            return noteView.Find(4);
        }
        r.Check(Step(4000) is { } first && first.Models.SequenceEqual(["body_mp", "gun_mp", "hat_mp"]) && first.Parents[1] == 2, "notetracks: before any note the gun hangs on tag_weapon_right");
        r.Check(Step(4150) is { } left && left.Parents[1] == 4, "notetracks: anim_gunhand = \"left\" moves the gun to tag_weapon_left");
        r.Check(Step(4350) is { } clipIn && clipIn.Models.SequenceEqual(["body_mp", "gun_mp", "clip_mp", "hat_mp"]), "notetracks: attach clip left puts the reload clip in the hand");
        r.Check(Step(4550) is { } clipOut && clipOut.Models.SequenceEqual(["body_mp", "gun_mp", "hat_mp"]), "notetracks: detach clip left puts it away");

        // CG_ProcessClientNote "drop clip" stamps dropWeaponClipTime; CG_DropWeaponClip 00469ee0 then throws the clip model from tag_clip once, within 100 ms
        var axisX = new System.Numerics.Vector3(1, 0, 0);
        var axisY = new System.Numerics.Vector3(0, 1, 0);
        var axisZ = new System.Numerics.Vector3(0, 0, 1);
        (System.Numerics.Vector3 Origin, System.Numerics.Vector3 X, System.Numerics.Vector3 Y, System.Numerics.Vector3 Z)? ClipTag(string tag) =>
            tag == "tag_clip" ? (new System.Numerics.Vector3(1, 2, 3), axisX, axisY, axisZ) : null;
        r.Check(notes.DropWeaponClip(4, 4600, ClipTag, () => new System.Numerics.Vector3(100, 0, 0)) is null, "drop clip: nothing before the note");
        Step(4750);   // crosses the "drop clip" note at 700 ms into the animation
        var thrown = notes.DropWeaponClip(4, 4800, ClipTag, () => new System.Numerics.Vector3(100, 0, 0));
        r.Check(thrown is { } clipDrop && content.TryModel("clip_mp", out var clipRef) && clipDrop.ClipModel == clipRef.Header && clipDrop.BodyModel != 0
            && clipDrop.HitPoint == new System.Numerics.Vector3(1, 2, 3 - 70) && clipDrop.Transform.Translation == new System.Numerics.Vector3(1, 2, 3)
            && clipDrop.Force == new System.Numerics.Vector3(100 * 0.02f, 0, -1f), "drop clip: the clip model leaves tag_clip with velocity * 0.02 less the third axis, the hit point 70 below");
        r.Check(notes.DropWeaponClip(4, 4810, ClipTag, () => System.Numerics.Vector3.Zero) is null, "drop clip: dropWeaponClipTime is cleared by the throw");
        Step(4800);   // the note does not repeat in this animation pass
        r.Check(notes.DropWeaponClip(4, 4900, ClipTag, () => System.Numerics.Vector3.Zero) is null, "drop clip: no second throw without a second note");
        // a note older than 100 ms throws nothing, and still clears the stamp
        var stale = new T6RetailPlayerPresentation(() => content);
        stale.Gamestate(configstrings);
        var staleSnap = new T6RetailClSnapshot { Valid = true, ServerTime = 5000, MessageNum = 30 };
        staleSnap.AppendEntity(4, Entity(4, 1, 3, 5, 33));
        staleSnap.AppendClient(client);
        stale.Build(staleSnap, 0);
        staleSnap.ServerTime = 5750;
        stale.Build(staleSnap, 0);   // 700 ms into the animation: the note fires at cg.time 5750
        r.Check(stale.DropWeaponClip(4, 5850, ClipTag, () => System.Numerics.Vector3.Zero) is null, "drop clip: a note 100 ms old no longer throws the clip");
        r.Check(stale.DropWeaponClip(4, 5751, ClipTag, () => System.Numerics.Vector3.Zero) is null, "drop clip: the stale stamp was cleared");
        // a rocket launcher never stamps the time; an axis that is not a unit vector throws nothing
        content.RocketLauncher = true;
        var rocket = new T6RetailPlayerPresentation(() => content);
        rocket.Gamestate(configstrings);
        var rocketSnap = new T6RetailClSnapshot { Valid = true, ServerTime = 6000, MessageNum = 40 };
        rocketSnap.AppendEntity(4, Entity(4, 1, 3, 5, 33));
        rocketSnap.AppendClient(client);
        rocket.Build(rocketSnap, 0);
        rocketSnap.ServerTime = 6750;
        rocket.Build(rocketSnap, 0);
        r.Check(rocket.DropWeaponClip(4, 6760, ClipTag, () => System.Numerics.Vector3.Zero) is null, "drop clip: a rocket launcher does not drop its clip");
        content.RocketLauncher = false;
        var skewed = new T6RetailPlayerPresentation(() => content);
        skewed.Gamestate(configstrings);
        var skewedSnap = new T6RetailClSnapshot { Valid = true, ServerTime = 7000, MessageNum = 50 };
        skewedSnap.AppendEntity(4, Entity(4, 1, 3, 5, 33));
        skewedSnap.AppendClient(client);
        skewed.Build(skewedSnap, 0);
        skewedSnap.ServerTime = 7750;
        skewed.Build(skewedSnap, 0);
        r.Check(skewed.DropWeaponClip(4, 7760, tag => (System.Numerics.Vector3.Zero, new System.Numerics.Vector3(2, 0, 0), axisY, axisZ), () => System.Numerics.Vector3.Zero) is null,
            "drop clip: a tag whose first axis is not a unit vector throws nothing");

        // CG_GetPlayerVelocity 00469c80: the displacement over the snapshot interval as a direction clamped to g_speed
        r.Check((T6ClientDropWeaponClip.PlayerVelocity(default, new System.Numerics.Vector3(10, 0, 0), 1000, 1050, 190) - new System.Numerics.Vector3(190, 0, 0)).Length() < 0.01f,
            "player velocity: 200 units/s clamped to g_speed 190");
        r.Check((T6ClientDropWeaponClip.PlayerVelocity(default, new System.Numerics.Vector3(0, 3, 0), 1000, 1050, 190) - new System.Numerics.Vector3(0, 60, 0)).Length() < 0.01f,
            "player velocity: 60 units/s stays");
        r.Check(T6ClientDropWeaponClip.PlayerVelocity(default, default, 1000, 1050, 190) == System.Numerics.Vector3.Zero
            && T6ClientDropWeaponClip.PlayerVelocity(default, new System.Numerics.Vector3(5, 0, 0), 1000, 1000, 190) == System.Numerics.Vector3.Zero,
            "player velocity: no displacement and no interval are zero");
    }

    public static int Run(string[] args)
    {
        _ = args;
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig> Run)[]
        {
            ("stats", Stats),
            ("decode", Decode),
            ("identity", Identity),
            ("packet", Packet),
            ("preload", Preload),
            ("client-path", ClientPath),
            ("archive-rbundle", ArchiveAndBundle),
            ("lanes", Lanes),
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
            Console.WriteLine("retail-join-wiring: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        T6RetailStats.Reset();
        rig.Check(!T6RetailWire.Enabled, "the gate is left off");
        Console.WriteLine("retail-join-wiring: " + rig.Checks + " checks, " + rig.Failures + " failures");
        return rig.Failures == 0 ? 0 : 1;
    }
}
