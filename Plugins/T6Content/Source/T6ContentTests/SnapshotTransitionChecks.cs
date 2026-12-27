using T6.Content.LuiCod;
using System.Buffers.Binary;

internal static class SnapshotTransitionChecks
{
    internal static int Run(LuiCodEngine engine)
    {
        int passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Snapshot transition fixture: " + message);
            ++passed;
        }
        var old = new LuiCodSnapshotTransition.Player(0, 0, 2, 1);
        var next = old;
        var context = new LuiCodSnapshotTransition.Context(false, false, false, false, true, 0, 0);
        void Pair(string name, LuiCodSnapshotTransition.Player previous, LuiCodSnapshotTransition.Player current,
            LuiCodSnapshotTransition.Context input, bool teleported, int? reset, int? respawn, bool copy, bool detach)
        {
            var result = LuiCodSnapshotTransition.Evaluate(previous, current, input);
            Check(result.PlayerTeleported == teleported && result.ResetEntityMode == reset &&
                result.RespawnMode == respawn && result.CopyPlayerState == copy && result.DetachViewmodelMarks == detach,
                "original006493be/006495bb " + name);
        }
        Pair("ordinary", old,next,context,false,null,null,false,false);
        Pair("absent local entity", old,next,context with { PriorEntityPresent=false },true,1,null,true,false);
        Pair("lerp teleport", old,next,context with { NextLerpFlags=2 },true,0,null,true,false);
        Pair("unrelated entity flag", old,next,context with { NextLerpFlags=4 },false,null,null,false,false);
        Pair("map restart", old,next,context with { MapRestart=true },true,1,0,true,true);
        Pair("respawn counter", old,next with { RespawnCounter=2 },context,true,1,1,true,true);
        Pair("demo ignores counter", old,next with { RespawnCounter=2 },context with { DemoPlaying=true },false,null,null,false,false);
        Pair("demo counter fourteen", old,next with { RespawnCounter=14 },context with { DemoPlaying=true },true,1,1,true,true);
        Pair("client changes", old,next with { Client=1 },context,true,1,1,true,true);
        Pair("demo jump", old,next,context with { DemoJump=true },true,1,1,true,true);
        Pair("spectator leaves pm ten", old with { PmType=10 },next,context with { SpectatorOrDemoSpectator=true },true,1,1,true,true);
        Pair("playing team leaves pm ten", old with { PmType=10 },next,context,false,null,null,false,false);
        Pair("demo spectator leaves pm ten", old with { PmType=10 },next,context with { DemoPlaying=true, SpectatorOrDemoSpectator=true },true,1,1,true,true);
        Pair("non entity ordinary", old,next with { OtherFlags=0 },context,false,null,null,false,false);
        Pair("non entity pm five entry", old,next with { OtherFlags=0, PmType=5 },context,true,1,null,false,false);
        Pair("non entity pm five retained", old with { PmType=5 },next with { OtherFlags=0, PmType=5 },context,false,1,null,false,false);
        Pair("non entity respawn", old,next with { OtherFlags=0, RespawnCounter=2 },context,false,null,1,true,false);
        Pair("non entity restart", old,next with { OtherFlags=0 },context with { MapRestart=true },false,null,0,true,false);

        var cg = engine.cgArray!;
        var cgs = engine.cgsArray!;
        var feed = new LuiCodCgameHudState(engine);
        cgs.serverCommandSequence = 0;
        var actions = new List<(LuiCodSnapshotTransition.Action Action, int Time, int InstalledCounter)>();
        var admissionOrder = new List<string>();
        feed.SnapshotAdmitting = _ => admissionOrder.Add("admitting");
        feed.BeforeSnapshotCommands = _ => admissionOrder.Add("commands");
        feed.SnapshotAdmitted = _ => admissionOrder.Add("admitted");
        feed.TransitionConsumer = action =>
        {
            admissionOrder.Add(action.Kind.ToString());
            actions.Add((action, cg.nextSnap?.serverTime ?? -1,
                cg.snap?.ps.image is { Length: >= 0x248 } bytes
                    ? BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x244)) : -1));
        };
        LuiCodSnapshotMessage Snapshot(int time, int counter, uint flags, int sequence = 0)
        {
            var message = new LuiCodSnapshotMessage { serverTime=time, serverCommandSequence=sequence };
            message.ps.otherFlags = 2; message.ps.eFlags=flags; message.ps.image = new byte[0x2a08];
            BinaryPrimitives.WriteInt32LittleEndian(message.ps.image.AsSpan(0x244),counter);
            message.clients.Add(new() { clientIndex=0, team=1 });
            return message;
        }
        feed.ReceiveSnapshot(Snapshot(200000,1,0));
        feed.GetSnapshot(new(),cg,cgs);
        var initialAction = actions.Single(a => a.Action.Kind == LuiCodSnapshotTransition.ActionKind.InitialSnapshot);
        Check(initialAction.Time == 200000 && initialAction.InstalledCounter == 1 && cg.time == 200000 &&
            cg.clientNum == 0, "CG_SetInitialSnapshot installs its owned snap, time and client before consumers");
        Check(actions.Select(a => a.Action.Kind).SequenceEqual(new[] {
            LuiCodSnapshotTransition.ActionKind.InitialSnapshot, LuiCodSnapshotTransition.ActionKind.ResetEntity }),
            "CG_ProcessSnapshots runs genuine SetNextSnap after initial snapshot and resets absent local membership");
        Check(admissionOrder.SequenceEqual(new[] { "admitting", "InitialSnapshot", "commands", "ResetEntity", "admitted" }),
            "retained prior prediction precedes initial consumers, commands and real player transition precede replay/events");
        actions.Clear();
        feed.ReceiveSnapshot(Snapshot(200050,1,0));
        feed.ReceiveSnapshot(Snapshot(200100,2,0));
        feed.ReceiveSnapshot(Snapshot(200150,2,2));
        feed.GetSnapshot(new(),cg,cgs);
        Check(actions.Select(a => (a.Action.Kind,a.Action.Mode,a.Time)).SequenceEqual(new[]
        {
            (LuiCodSnapshotTransition.ActionKind.ResetEntity,1,200100),
            (LuiCodSnapshotTransition.ActionKind.Respawn,1,200100),
            (LuiCodSnapshotTransition.ActionKind.DetachViewmodelMarks,0,200100),
            (LuiCodSnapshotTransition.ActionKind.ResetEntity,0,200150),
        }), "all queued snapshots retain source action order and distinct reset modes");
        Check(actions.All(a => a.InstalledCounter==2), "snap PS is copied before reset and respawn consumers");
        Check(cg.playerTeleported && cg.nextSnap!.serverTime==200150 && cg.snap!.serverTime==200100,
            "final authority retains the last distinct snapshot and teleport flag");
        Check(cg.predictedError==System.Numerics.Vector3.Zero,"entity teleport clears predicted error");
        actions.Clear();
        feed.ReceiveServerCommand("J");
        feed.ReceiveSnapshot(Snapshot(200200,2,2,1));
        feed.GetSnapshot(new(),cg,cgs);
        Check(actions.Select(a => (a.Action.Kind,a.Action.Mode)).SequenceEqual(new[]
        {
            (LuiCodSnapshotTransition.ActionKind.MapRestart,0),
            (LuiCodSnapshotTransition.ActionKind.ResetEntity,1),
            (LuiCodSnapshotTransition.ActionKind.Respawn,0),
            (LuiCodSnapshotTransition.ActionKind.DetachViewmodelMarks,0),
        }), "J restart executes after nextSnap install and before teleport, reset and respawn");
        Check(actions.All(a=>a.Time==200200) && !cg.mapRestart,"pending restart authority is consumed once");
        var captured=actions[0].Action.PlayerState.image!;
        cg.nextSnap!.ps.image![0x244]=99;
        Check(captured[0x244]==2,"lifecycle callbacks own PS bytes independently of mutable client snapshot");
        actions.Clear();
        feed.ReceiveServerCommand("U");
        feed.ReceiveSnapshot(Snapshot(200250,2,2,2)); feed.GetSnapshot(new(),cg,cgs);
        Check(actions[0].Action.Kind==LuiCodSnapshotTransition.ActionKind.MapRestart && actions[0].Action.Mode==1,
            "actual007d0c9d U preserves savepersist argument one");
        var retainedCg = new LuiCodCgame(); retainedCg.refdefVieworg[0] = 11;
        retainedCg.ModifierVolumesLifecycle.Capture(retainedCg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
        retainedCg.refdefVieworg[0] = 22;
        retainedCg.ModifierVolumesLifecycle.Capture(retainedCg, LuiCodModifierVolumesLifecycle.Kind.MapRestart);
        retainedCg.refdefVieworg[0] = 999;
        var boundaries = new List<LuiCodModifierVolumesLifecycle.Boundary>();
        using (retainedCg.ModifierVolumesLifecycle.Bind(boundaries.Add))
        {
            Check(boundaries.Count == 2 && boundaries[0].Epoch == 1 && boundaries[0].Origin.X == 11 &&
                boundaries[1].Epoch == 2 && boundaries[1].Origin.X == 22,
                "late modifier owner consumes deeply owned original boundaries in order exactly once");
            retainedCg.ModifierVolumesLifecycle.Capture(retainedCg, LuiCodModifierVolumesLifecycle.Kind.MapRestart);
            Check(boundaries.Count == 3 && boundaries[2].Epoch == 3 && boundaries[2].Origin.X == 999,
                "bound modifier owner consumes each subsequent source boundary once");
        }
        Check(new LuiCodCgame().ModifierVolumesLifecycle.Latest is null, "new allocated world owns a separate modifier lifecycle");
        // Transport/UI callbacks are not gameplay callbacks. A retained native
        // adapter must only be reached while the explicit source owner admits.
        var savedCg = engine.cgArray; var savedCgs = engine.cgsArray;
        bool inOwnerPhase = false;
        var ownerOrder = new List<string>();
        var ownerCg = new LuiCodCgame(); var ownerCgs = new LuiCodCgs();
        engine.cgArray = ownerCg; engine.cgsArray = ownerCgs;
        try
        {
            var ownedFeed = new LuiCodCgameHudState(engine);
            using var owner = ownedFeed.BindSnapshotAdmissionOwner(() => inOwnerPhase, waitForFirstSnapshot: false);
            ownedFeed.SnapshotAdmitting = message =>
            {
                Check(inOwnerPhase, "native prediction adapter is never entered by UI receipt/paint");
                if (message.serverTime == 400000)
                {
                    Check(message.ps.origin[0] == 11 && message.ps.objective[0].origin[0] == 12 &&
                        message.ps.hudCurrent[0].x == 13 && BinaryPrimitives.ReadInt32LittleEndian(message.ps.image!.AsSpan(0x244)) == 1,
                        "queued player fields, nested objectives/HUD and raw PS image survive caller mutation before admission");
                    Check(message.matchState.teamScores[1] == 14 && message.matchState.image![0] == 15 &&
                        message.clients[0].team == 1 && message.clients[0].score.value == 16 && message.clients[0].score.columns[0] == 17,
                        "queued match image and client score/team own their caller-independent data");
                    Check(message.entityTypes.SequenceEqual(new[] { (0, (short)1) }) &&
                        message.entityLerpFlags.SequenceEqual(new[] { (0, 0u) }) && message.entityEvents.Count == 0,
                        "queued entity collections survive caller mutation before admission");
                }
                ownerOrder.Add("begin:" + message.serverTime);
            };
            ownedFeed.BeforeSnapshotCommands = message => ownerOrder.Add("commands:" + message.serverTime);
            ownedFeed.SnapshotAdmitted = message =>
            {
                Check(inOwnerPhase, "ACK reconciliation and retained actor consumers run in owner phase");
                ownerOrder.Add("replay:" + message.serverTime);
            };
            var queuedA = Snapshot(400000, 1, 0);
            queuedA.ps.origin[0] = 11; queuedA.ps.objective[0].origin[0] = 12; queuedA.ps.hudCurrent[0].x = 13;
            // The source MatchState record is 0x80 bytes; hydration also reads
            // its visibility and scoreboard words. Retain a full valid record
            // while testing that mutation of the caller's bytes is isolated.
            queuedA.matchState.teamScores[1] = 14; queuedA.matchState.image = new byte[0x80];
            queuedA.matchState.image[0] = 15;
            queuedA.matchState.image[0x34 + 0x28] = 2;   // unarchivedState.scoreboardColumnTypes[0] = score
            queuedA.clients[0].name = "Alpha"u8.ToArray(); queuedA.clients[0].clanAbbrev = "A"u8.ToArray();
            queuedA.clients[0].score.value = 16; queuedA.clients[0].score.columns[0] = 17;
            queuedA.entityTypes.Add((0, 1)); queuedA.entityLerpFlags.Add((0, 0));
            ownedFeed.ReceiveSnapshot(queuedA);
            queuedA.serverTime = 1; queuedA.ps.origin[0] = -1; queuedA.ps.objective[0].origin[0] = -1;
            queuedA.ps.hudCurrent[0].x = -1; queuedA.ps.image!.AsSpan().Clear();
            queuedA.matchState.teamScores[1] = -1; queuedA.matchState.image[0] = 0;
            queuedA.clients[0].team = 2; queuedA.clients[0].score.value = -1; queuedA.clients[0].score.columns[0] = -1;
            queuedA.clients[0].name[0] = (byte)'X'; queuedA.entityTypes.Clear(); queuedA.entityLerpFlags.Clear();
            queuedA.entityEvents.Add(new(0, 1, 0, 0, 0, 0, 0, 0));
            var queuedB = Snapshot(400050, 2, 0);
            queuedB.clients[0].team = 2; queuedB.clients[0].name = "Bravo"u8.ToArray(); queuedB.clients[0].clanAbbrev = "B"u8.ToArray();
            ownedFeed.ReceiveSnapshot(queuedB);
            queuedB.clients[0].name[0] = (byte)'X'; queuedB.clients[0].clanAbbrev[0] = (byte)'X'; queuedB.clients.Clear();
            Check(!ownedFeed.GetSnapshotForFrame(new(), ownerCg, ownerCgs) && ownerOrder.Count == 0 && ownerCg.nextSnap == null,
                "two snapshots received outside owner phase remain queued when UI paints");
            var hydrated = new LuiCodSnapshot();
            Check(ownedFeed.HydrateInitialSnapshot(hydrated, ownerCg, ownerCgs) && hydrated.serverTime == 400000 &&
                ownerCg.clientinfo[0].team == 1 && ownerCg.parseClientSnapshot[0].name.AsSpan().SequenceEqual("Bravo"u8) &&
                ownerCg.parseClientSnapshot[0].clanAbbrev.AsSpan().SequenceEqual("B"u8),
                "initial hydration retains queued A PS/team while latest parsed B names own receipt bytes");
            // CG_SetNextSnap (t6mp 00648670) rebuilds the scoreboard data (0042a540 at 00649d79) for the initial
            // snapshot, before first_snapshot creates the LUI scoreboard that reads the column types.
            Check(LuiCodEngine.Current.matchScoreBoardData[0].scoreboardColumnTypes[0] == 2 && ownerCg.clientinfo[0].score.value == 16,
                "initial hydration copies the client scores and the scoreboard column types before the HUD is created");
            var parsedImage = ownerCg.parseClientSnapshot;
            ownedFeed.HydrateInitialSnapshot(new(), ownerCg, ownerCgs);
            Check(ReferenceEquals(parsedImage, ownerCg.parseClientSnapshot), "repeated UI hydration reuses the owned parsed image");
            bool rejected = false;
            try { owner.Admit(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && ownerOrder.Count == 0, "calling admission outside gameplay phase cannot invoke native adapters");
            inOwnerPhase = true;
            Check(owner.Admit() && ownerCg.nextSnap!.serverTime == 400050,
                "owner admits all retained snapshots and publishes latest cgame state");
            Check(ownerOrder.SequenceEqual(new[] { "begin:400000", "commands:400000", "replay:400000",
                "begin:400050", "commands:400050", "replay:400050" }),
                "phase handover preserves full snapshot order and commands-before-reconciliation");
            Check(ReferenceEquals(parsedImage, ownerCg.parseClientSnapshot) && !owner.Admit() &&
                ReferenceEquals(parsedImage, ownerCg.parseClientSnapshot),
                "admitting the queued pair and repeated owner admission without new transport reuse parsed bytes");
            inOwnerPhase = false;
            Check(!ownedFeed.GetSnapshotForFrame(new(), ownerCg, ownerCgs) && ownerOrder.Count == 6,
                "UI reads published state without re-running gameplay consumers");
            inOwnerPhase = true;
            var queuedC = Snapshot(400100, 3, 0); queuedC.clients[0].name = "Charlie"u8.ToArray();
            ownedFeed.ReceiveSnapshot(queuedC); queuedC.clients[0].name[0] = (byte)'X';
            Check(owner.Admit() && !ReferenceEquals(parsedImage, ownerCg.parseClientSnapshot) &&
                ownerCg.parseClientSnapshot[0].name.AsSpan().SequenceEqual("Charlie"u8),
                "new transport invalidates the parsed cache and owns its names before admission");
            parsedImage = ownerCg.parseClientSnapshot;
            ownerCg.parseClientSnapshotValid = false;
            owner.Admit();
            Check(ownerCg.parseClientSnapshotValid && !ReferenceEquals(parsedImage, ownerCg.parseClientSnapshot),
                "invalid cgame parsed state is republished from the immutable receipt");
            var replacementCg = new LuiCodCgame();
            ownedFeed.HydrateInitialSnapshot(new(), replacementCg, ownerCgs);
            Check(replacementCg.parseClientSnapshotValid && !ReferenceEquals(ownerCg.parseClientSnapshot, replacementCg.parseClientSnapshot) &&
                replacementCg.parseClientSnapshot[0].name.AsSpan().SequenceEqual("Charlie"u8),
                "replacement cgame receives its own parsed image for the same transport receipt");
            owner.Admit();
            owner.Dispose();
            Check(!ownerCg.parseClientSnapshotValid && ownerCg.parseClientSnapshot.Length == 0,
                "lease retirement invalidates its published parsed image");
            rejected = false;
            try { owner.Admit(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "retained lease rejects use after source owner retirement");
            ownedFeed.GetSnapshot(new(), ownerCg, ownerCgs);
            ownedFeed.ReceiveGamestate([], 0);
            Check(!ownerCg.parseClientSnapshotValid && ownerCg.parseClientSnapshot.Length == 0,
                "new gamestate invalidates the cached parsed receipt");

            var initialFeed = new LuiCodCgameHudState(engine);
            using var initialOwner = initialFeed.BindSnapshotAdmissionOwner(() => inOwnerPhase, waitForFirstSnapshot: true);
            inOwnerPhase = true;
            Check(!initialOwner.Admit(), "live gameplay waits for source first_snapshot consumer creation");
            inOwnerPhase = false;
            bool completed = false;
            initialFeed.ExecuteInitialSnapshotCommands(() =>
            {
                Check(inOwnerPhase, "initial force HUD refresh completes in owner phase after source request");
                completed = true;
            });
            Check(!completed, "source UI first_snapshot queues initial command completion without executing gameplay");
            inOwnerPhase = true;
            initialOwner.Admit();
            Check(completed, "actor phase completes the initial source admission request exactly once");
            completed = false; initialOwner.Admit();
            Check(!completed, "initial command completion cannot replay on later owner frames");
        }
        finally { engine.cgArray = savedCg; engine.cgsArray = savedCgs; }
        return passed;
    }
}
