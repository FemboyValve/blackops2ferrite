using T6.Content.LuiCod;

namespace T6.Game;

// The client time model (T6ClientClock: CL_SetCGameTime / CL_AdjustTimeDelta / CL_FirstSnapshot) and the cgame's
// snapshot transitions (LuiCodCgameHudState.CG_ProcessSnapshots).
internal static class T6ClientClockTests
{
    static readonly T6ClientClock.Frame Mp = new(Zombies: false);   // the primary constructor (new() would zero TimeScale)

    // An oracle of each CL_AdjustTimeDelta / CL_SetCGameTime branch, every expected value worked from the retail body
    // (source_part27.cpp:1875..1949, cl_cgame_mp.cpp:1337..1562) with BIG = 1000, the fast threshold 100 and
    // s_ideal_time_behind = 5.
    [HudSuite("client-clock-oracle")]
    static void Oracle(T6HudRig rig)
    {
        var c = new T6ClientClock();
        rig.Check(c.SetCGameTime(0, Mp, out _) == T6ClientClock.SetResult.NotActive, "no snapshot: the connection stays primed");
        c.ParseSnapshot(1000, 0);
        rig.Check(c.SetCGameTime(0, Mp, out _) == T6ClientClock.SetResult.Running && c.Active,
            "the primed arm's first snapshot activates the connection in the same call");
        rig.Check(c.ServerTime == 1000 && c.ServerTimeDelta == 1000 && c.SnapServerTime == 1000,
            "CL_FirstSnapshot: serverTime = snapServerTime = snap.serverTime, delta = snap - realtime");
        rig.Check(c.ExtrapolatedSnapshot && !c.NewSnapshots && c.LastAdjustment == T6ClientClock.Adjustment.None,
            "a time within s_ideal_time_behind of the snapshot is extrapolated; the primed arm consumed newSnapshots");

        c.ParseSnapshot(1050, 0);
        c.SetCGameTime(50, Mp, out _);
        rig.Check(c.LastAdjustment == T6ClientClock.Adjustment.Extrapolated && c.ServerTimeDelta == 998 && !c.ExtrapolatedSnapshot,
            "|945 - 1000| = 55 <= 100 after an extrapolated snapshot: delta - 2, the flag cleared");
        rig.CheckEqual(c.ServerTime, 1050, "serverTime = realtime + the delta before the adjustment");

        c.ParseSnapshot(1100, 0);
        c.SetCGameTime(300, Mp, out _);
        rig.Check(c.LastAdjustment == T6ClientClock.Adjustment.Halve && c.ServerTimeDelta == (998 + 745) >> 1,
            "deltaDelta 253 > 100: the delta halves towards the target (998 + 745) >> 1");

        c.ParseSnapshot(1150, 0);
        c.SetCGameTime(3000, Mp, out _);
        rig.Check(c.LastAdjustment == T6ClientClock.Adjustment.HardReset && c.ServerTime == 1150 && c.OldServerTime == 1150 &&
            c.ServerTimeDelta == 1150 - 3000 - 5, "deltaDelta 2776 > BIG: the hard reset (no interval subtracted)");

        c.ParseSnapshot(1200, 0);
        c.SetCGameTime(3010, Mp, out _);
        rig.Check(c.ServerTime == 1155 && c.LastAdjustment == T6ClientClock.Adjustment.Extrapolated && c.ServerTimeDelta == -1857,
            "extrapolatedSnapshot set before the hard reset is still pending (only the -2 arm clears it): delta - 2");
        rig.Check(!c.ExtrapolatedSnapshot, "the -2 arm cleared extrapolatedSnapshot");

        c.ParseSnapshot(1400, 0);   // an interval of 200: a forward deadband of one interval
        c.SetCGameTime(3020, Mp, out _);
        rig.Check(c.LastAdjustment == T6ClientClock.Adjustment.Increment && c.ServerTimeDelta == -1856,
            "behind its target by 32 < the 200 interval: deltaDelta clamps to 0 and the delta steps forward by one");

        c.ParseSnapshot(1450, 0);
        c.SetCGameTime(3251, Mp, out _);
        rig.Check(c.LastAdjustment == T6ClientClock.Adjustment.Hold && c.ServerTimeDelta == -1856,
            "a delta on its target is left alone (LAB_004d105a)");

        c.ParseSnapshot(1500, 0);
        c.SetCGameTime(3311, Mp, out _);
        rig.Check(c.LastAdjustment == T6ClientClock.Adjustment.Decrement && c.ServerTimeDelta == -1857,
            "a delta 10 ms ahead of its target steps back by one");

        int before = c.ServerTime;
        c.SetCGameTime(3310, Mp, out _);
        rig.Check(c.ServerTime == before && c.LastAdjustment == T6ClientClock.Adjustment.None,
            "cl.serverTime never runs below oldServerTime; no new snapshot, no adjustment");

        c.ParseSnapshot(1300, 0);   // behind the last frame's snapshot: a listen client re-syncs
        c.SetCGameTime(3320, Mp, out _);
        rig.CheckEqual(c.SnapServerTime, 1300, "snap.serverTime < oldFrameServerTime on localhost: CL_FirstSnapshot re-bases");
        c.ParseSnapshot(1200, 0);
        bool dropped = false;
        try { c.SetCGameTime(3330, Mp with { Localhost = false }, out _); }
        catch (InvalidOperationException) { dropped = true; }
        rig.Check(dropped, "a remote client drops on a snapshot time behind the last frame's (ERR_DROP)");

        var paused = new T6ClientClock();
        paused.ParseSnapshot(500, 0);
        rig.Check(paused.SetCGameTime(0, Mp with { Paused = true }, out _) == T6ClientClock.SetResult.Paused,
            "a paused listen server stops the clock after the first snapshot");
        var inactive = new T6ClientClock();
        inactive.ParseSnapshot(500, 2);
        rig.Check(inactive.SetCGameTime(0, Mp, out _) == T6ClientClock.SetResult.NotActive && !inactive.Active,
            "CL_FirstSnapshot ignores an inactive snapshot (snapFlags & 2)");

        var zm = new T6ClientClock();
        var zFrame = new T6ClientClock.Frame(Zombies: true);
        zm.ParseSnapshot(1000, 0);
        zm.SetCGameTime(0, zFrame, out _);
        zm.ParseSnapshot(1050, 0);
        zm.SetCGameTime(50, zFrame, out _);
        rig.Check(zm.UnpausedTimeBehind == 5 && zm.IdealTimeBehind == 5, "Zombies: unpausedTimeBehind below 11 becomes 5");
        zm.ForceNewSnapshots = true;
        zm.ParseSnapshot(1100, 0);
        zm.SetCGameTime(100, zFrame, out _);
        rig.Check(!zm.ForceNewSnapshots && zm.UnpausedTimeBehind == 0x28 - 5 && zm.IdealTimeBehind == 0x23,
            "Zombies forced resync: CL_FirstSnapshot, unpausedTimeBehind 0x28, then the adjustment decays it by 5");
        zm.ParseSnapshot(1150, 0);
        zm.SetCGameTime(150, zFrame, out _);
        rig.CheckEqual(zm.IdealTimeBehind, 0x1e, "each adjustment decays the Zombies ideal lag by 5");
        var notZm = new T6ClientClock();
        notZm.ParseSnapshot(1000, 0);
        notZm.SetCGameTime(0, Mp, out _);
        notZm.ForceNewSnapshots = true;
        notZm.ParseSnapshot(1050, 0);
        notZm.SetCGameTime(50, Mp, out _);
        rig.Check(notZm.ForceNewSnapshots && notZm.IdealTimeBehind == 5, "the forced resync is the Zombies session's only");
        var scaled = new T6ClientClock();
        scaled.ParseSnapshot(1000, 0);
        scaled.SetCGameTime(0, Mp, out _);
        scaled.ParseSnapshot(1050, 0);
        scaled.SetCGameTime(900, Mp with { TimeScale = 2.0f, SlowMotionModified = true }, out bool consumed);
        rig.Check(consumed && scaled.LastAdjustment == T6ClientClock.Adjustment.Halve,
            "the time scale widens BIG (deltaDelta 905 halves under 2 x 1000); slowMotionModified is consumed");
    }

    // The steady state of a 20 Hz server feeding the clock in the listen server's frame order (the server frames the
    // frame's msec owes, then receipt, then CL_SetCGameTime), with up to two server frames per client frame.
    readonly record struct Run(int MinLag, int MaxLag, int Starved, int Frames, bool Monotonic, int RecoveredAfter);
    static Run Simulate(int frameMs, int stallAtMs = -1, int stallMs = 0, int seconds = 6, int settleMs = 2000)
    {
        var c = new T6ClientClock();
        int realtime = 0, serverTime = 1000, latest = int.MinValue, debt = 0;
        int minLag = int.MaxValue, maxLag = int.MinValue, starved = 0, frames = 0, last = int.MinValue, recovered = -1;
        bool monotonic = true, stalled = false;
        while (realtime < seconds * 1000)
        {
            int msec = !stalled && stallAtMs >= 0 && realtime >= stallAtMs ? stallMs : frameMs;
            if (msec == stallMs && stallMs != 0) stalled = true;
            realtime += msec;
            debt = Math.Min(debt + msec, 2 * T6ListenServer.ServerFrameMs);
            while (debt >= T6ListenServer.ServerFrameMs)
            {
                debt -= T6ListenServer.ServerFrameMs;
                serverTime += T6ListenServer.ServerFrameMs;
                latest = serverTime;
                c.ParseSnapshot(latest, 0);
            }
            if (latest == int.MinValue || c.SetCGameTime(realtime, Mp, out _) != T6ClientClock.SetResult.Running) continue;
            monotonic &= c.ServerTime >= last;
            last = c.ServerTime;
            int lag = latest - c.ServerTime;
            bool afterStall = stalled && realtime > stallAtMs + stallMs;
            if (realtime < settleMs) continue;
            if (stallMs != 0 && stalled && recovered < 0)
            {
                if (afterStall && lag >= 0 && lag <= 105 + frameMs) recovered = realtime - (stallAtMs + stallMs);
                continue;
            }
            ++frames;
            minLag = Math.Min(minLag, lag); maxLag = Math.Max(maxLag, lag);
            if (lag <= 0) ++starved;
        }
        return new(minLag, maxLag, starved, frames, monotonic, recovered);
    }

    [HudSuite("client-clock-steady-state")]
    static void SteadyState(T6HudRig rig)
    {
        foreach (int frameMs in new[] { 4, 16, 33 })
        {
            var run = Simulate(frameMs);
            Console.WriteLine($"client clock {frameMs} ms frames: lag {run.MinLag}..{run.MaxLag} ms behind the newest snapshot, " +
                $"{run.Starved} / {run.Frames} frames at or past it");
            rig.Check(run.Monotonic, $"{frameMs} ms frames: cl.serverTime never runs backwards");
            // Retail's equilibrium: the target is s_ideal_time_behind + one interval (55 ms) behind the newest snapshot at
            // its receipt, with a forward deadband of one more interval; between snapshots the lag shrinks by the frame time.
            rig.Check(run.MinLag >= 0 && run.MaxLag <= 105 + frameMs + T6ListenServer.ServerFrameMs,
                $"{frameMs} ms frames: the presented time stays behind the newest snapshot within the retail band ({run.MinLag}..{run.MaxLag})");
            rig.Check(run.Starved * 10 <= run.Frames, $"{frameMs} ms frames: the cgame is rarely without a next snapshot ({run.Starved} / {run.Frames})");
        }
        var stall = Simulate(16, stallAtMs: 3000, stallMs: 300);
        Console.WriteLine($"client clock 300 ms stall: recovered after {stall.RecoveredAfter} ms; lag {stall.MinLag}..{stall.MaxLag}");
        rig.Check(stall.Monotonic, "a 300 ms stall never moves cl.serverTime backwards (the halving, not the hard reset)");
        rig.Check(stall.RecoveredAfter is >= 0 and <= 2000, $"the clock re-converges within 2 s of a 300 ms stall ({stall.RecoveredAfter} ms)");
        var longStall = Simulate(16, stallAtMs: 3000, stallMs: 1500);
        rig.Check(longStall.RecoveredAfter is >= 0 and <= 2000,
            $"a stall beyond BIG re-converges through the hard reset ({longStall.RecoveredAfter} ms)");
    }

    // The transition model on the real feed: snapshots arrive in the ring as a 20 Hz server sends them, jittered and
    // with drops, and the cgame frame runs CL_SetCGameTime then CG_ProcessSnapshots through the admission owner.
    [HudSuite("client-snapshot-transition")]
    static void Transitions(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        var savedCg = engine.cgArray; var savedCgs = engine.cgsArray;
        var cg = new LuiCodCgame();
        try
        {
            engine.cgArray = cg; engine.cgsArray = new LuiCodCgs();
            var feed = new LuiCodCgameHudState(engine);
            using var owner = feed.BindSnapshotAdmissionOwner(() => true, waitForFirstSnapshot: false);
            var admitted = new List<(int ServerTime, int CgTime, int Frame)>();
            int frame = 0, transitions = 0;
            bool admittedOnNext = true;
            feed.SnapshotAdmitted = message =>
            {
                admitted.Add((message.serverTime, cg.time, frame));
                admittedOnNext &= cg.nextSnap?.serverTime == message.serverTime;
            };
            feed.SnapshotTransitioned = _ => ++transitions;
            var clock = new T6ClientClock();
            var random = new Random(1234);
            var inFlight = new List<(int Arrive, int ServerTime)>();
            var sent = new List<int>();
            int realtime = 0, serverTime = 10000, nextSend = 0, lastTime = int.MinValue, holds = 0, framesWithPair = 0;
            bool monotonic = true, inRange = true, continuous = true, clamped = true;
            float lastPresented = float.NaN;
            for (; realtime < 8000; realtime += 16, ++frame)
            {
                while (nextSend <= realtime)
                {
                    serverTime += 50; nextSend += 50;
                    // 1 in 10 snapshots lost; the rest delayed 20..80 ms (a remote client's jitter).
                    if (random.Next(10) != 0) inFlight.Add((realtime + 20 + random.Next(61), serverTime));
                }
                inFlight.Sort((a, b) => a.Arrive.CompareTo(b.Arrive));
                while (inFlight.Count != 0 && inFlight[0].Arrive <= realtime)
                {
                    int time = inFlight[0].ServerTime; inFlight.RemoveAt(0);
                    if (sent.Count != 0 && time <= sent[^1]) continue;   // CL_ParseSnapshot drops an out-of-order one
                    sent.Add(time);
                    feed.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = time, serverCommandSequence = 0 });
                    clock.ParseSnapshot(time, 0);
                }
                if (clock.SetCGameTime(realtime, Mp, out _) != T6ClientClock.SetResult.Running) continue;
                cg.time = clock.ServerTime;
                owner.Admit();
                if (cg.snap is null || cg.nextSnap is null) continue;
                monotonic &= cg.time >= lastTime;
                lastTime = cg.time;
                clamped &= cg.time >= cg.snap.serverTime;
                if (ReferenceEquals(cg.snap, cg.nextSnap)) { ++holds; continue; }
                ++framesWithPair;
                inRange &= cg.frameInterpolation is >= 0f and < 1f;
                // The presented time snap + f * span is cg.time itself: the motion it drives is continuous across
                // transitions (it never jumps when the pair moves on).
                float presented = cg.snap.serverTime + cg.frameInterpolation * (cg.nextSnap.serverTime - cg.snap.serverTime);
                continuous &= Math.Abs(presented - cg.time) < 0.01f;
                if (!float.IsNaN(lastPresented)) continuous &= presented >= lastPresented - 0.01f;
                lastPresented = presented;
            }
            rig.Check(admitted.Count >= sent.Count - 3 && admitted.Count > 100,
                $"the cgame admitted the received snapshots ({admitted.Count} of {sent.Count})");
            bool ordered = true, once = true;
            for (int i = 1; i < admitted.Count; ++i) ordered &= admitted[i].ServerTime > admitted[i - 1].ServerTime;
            once = admitted.Select(a => a.ServerTime).Distinct().Count() == admitted.Count;
            rig.Check(ordered && once, "each snapshot's CG_SetNextSnap work ran exactly once, in server order");
            rig.Check(admittedOnNext, "the SetNextSnap work runs while the snapshot is cg.nextSnap");
            int early = admitted.Skip(1).Count(a => a.CgTime < a.ServerTime);
            rig.Check(early * 10 >= (admitted.Count - 1) * 8,
                $"a snapshot is admitted (its commands and events run) before cg.time reaches it ({early} of {admitted.Count - 1})");
            rig.Check(monotonic && clamped, "cg.time is monotonic and never before cg.snap (the no-next clamp)");
            rig.Check(inRange && framesWithPair > 300, $"cg.frameInterpolation lies in [0, 1) for every interpolated frame ({framesWithPair})");
            rig.Check(continuous, "the presented time is continuous across transitions");
            rig.Check(transitions >= admitted.Count - 1, "every admitted snapshot is transitioned to (prevState <- nextState)");
            Console.WriteLine($"client snapshot transition: {admitted.Count} admitted of {sent.Count} received, {holds} held frames");

            // Starvation: no snapshot for 500 ms. The pair transitions to the newest snapshot and holds it.
            int heldAt = cg.nextSnap!.serverTime;
            int processedBefore = admitted.Count;
            for (int i = 0; i < 40; ++i)
            {
                realtime += 16;
                clock.SetCGameTime(realtime, Mp, out _);
                cg.time = clock.ServerTime;
                owner.Admit();
            }
            rig.Check(ReferenceEquals(cg.snap, cg.nextSnap) && cg.snap!.serverTime == heldAt && admitted.Count == processedBefore,
                "starved, the cgame holds snap == nextSnap at the newest snapshot");
            rig.CheckEqual(cg.frameInterpolation, 0.0f, "a held pair's frameInterpolation is 0 (an empty span)");
        }
        finally { engine.cgArray = savedCg; engine.cgsArray = savedCgs; }
    }

    // The client code reads its own clock, never the server's.
    [HudSuite("client-clock-static")]
    static void NoServerClockInClient(T6HudRig rig)
    {
        string root = Path.Combine("Source", "BlackOps2CSharp");
        if (!Directory.Exists(root))
        {
            rig.Check(false, $"the client sources are not under {Path.GetFullPath(root)} (run from the project directory)");
            return;
        }
        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "Client"), "*.cs")
            .Concat([Path.Combine(root, "T6RemotePlayerPresentation.cs"), Path.Combine(root, "T6MissilePresentation.cs")]))
        {
            if (file.EndsWith("Tests.cs", StringComparison.Ordinal)) continue;
            string text = File.ReadAllText(file);
            foreach (string name in new[] { "svs_time", "DisplayTimeMs", "AlphaAt(", "FrameAlpha(" })
                if (text.Contains(name, StringComparison.Ordinal)) offenders.Add($"{Path.GetFileName(file)}: {name}");
        }
        rig.Check(offenders.Count == 0, "client code references no server clock: " + string.Join(", ", offenders));
    }
}
