using System.Text;
using T6.Content.LuiCod;

internal static class HudObituaryChecks
{
    internal static int Run(LuiCodEngine engine)
    {
        int passed = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Obituary fixture: " + message);
            ++passed;
        }
        var cg = engine.cgArray!;
        var cgs = engine.cgsArray!;
        var feed = new LuiCodCgameHudState(engine);
        foreach (var window in engine.gameMessageWindows) window.Clear();
        LuiCodSnapshotMessage Snap(int time, int generation, int attacker = 0, uint flags = 0)
        {
            var snap = new LuiCodSnapshotMessage { serverTime = time };
            snap.ps.clientNum = 0; snap.ps.otherFlags = flags;
            snap.clients.Add(new() { clientIndex = 0, team = 1, name = "Local"u8.ToArray() });
            snap.clients.Add(new() { clientIndex = 3, team = 2, name = "Bot"u8.ToArray() });
            snap.entityEvents.Add(new(22, generation, 0x8b, 3, attacker, 9, 0, 0));
            return snap;
        }
        feed.ReceiveSnapshot(Snap(100000, 1));
        feed.ReceiveSnapshot(Snap(100050, 1));
        feed.ReceiveSnapshot(Snap(100100, 2));
        feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        Check(engine.gameMessageWindows[0].Count == 2, "queued older temp event survives latest snapshot; duplicate lifetime skipped; recycled slot emits");
        Check(engine.gameMessageWindows[0][0].StartTime == 100000 && engine.gameMessageWindows[0][1].StartTime == 100100,
            "snapshot arrival order and event timestamps preserved");
        Check(Encoding.Latin1.GetString(engine.gameMessageWindows[0][0].Text).StartsWith("^8Local^7 "), "source local friendly team color");
        Check(cg.recentVictimClientNums[(cg.recentVictimIndex + 7) & 7] == 3, "local victim statistics ring updated");
        feed.ReceiveSnapshot(Snap(100150, 3, 3));
        feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        string suicide = Encoding.Latin1.GetString(engine.gameMessageWindows[0][^1].Text);
        Check(suicide.StartsWith("^H") && suicide.Contains("^9Bot"), "suicide drops attacker but retains victim enemy color and inline icon");
        int count = engine.gameMessageWindows[0].Count;
        feed.ReceiveSnapshot(Snap(100200, 4, flags: 0x40));
        feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        feed.ReceiveSnapshot(Snap(100250, 4));
        feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        Check(engine.gameMessageWindows[0].Count == count, "suppressed event lifetime cannot emit again after spectator flag clears");
        // A killcam is an archived playerState (ps.deltaTime != 0): CG_TransitionKillcam sets cg.inKillCam from the snapshot,
        // so the fixture delivers one instead of writing the flag (which the transition of a live snapshot clears).
        var replay = Snap(100300, 5); replay.ps.deltaTime = 1500; replay.ps.killCamEntity = 1023;
        feed.ReceiveSnapshot(replay); feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        Check(cg.inKillCam == 1 && engine.gameMessageWindows[0].Count == count, "killcam suppresses console output");
        var revive = Snap(100350, 6); revive.entityEvents.Clear(); revive.entityEvents.Add(new(23, 1, 0x8c, 0, 0, 0, 0, uint.MaxValue));
        feed.ReceiveSnapshot(revive); feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        Check(Encoding.Latin1.GetString(engine.gameMessageWindows[0][^1].Text).Contains("Local"), "revive invalid-client sentinel resolves local name");
        byte[] token = LuiCodCgameHudState.EncodeMessageIcon("icon", 1.4f, 0.7f, true);
        Check(token[2] == 0x3d && token[3] == 0x26, "actualclient007e9650 source dimension fixture1.4/.7");
        Check(token[1] == 'I' && LuiCod.GameMessageTokenLength(token, 0) == token.Length, "mirrored material icon remains an indivisible renderer token");
        byte[] wideToken = LuiCodCgameHudState.EncodeMessageIcon("hud_obit_death_suicide", 4.0f, 10.0f, false);
        Check(wideToken[2] == 127 && (sbyte)wideToken[2] > 0 && wideToken[3] == 127 && (sbyte)wideToken[3] > 0,
            "EncodeMessageIcon clamps wide icon dimensions (> 3.5) to non-negative signed-byte range <= 127");
        Check(LuiCodCgameHudState.ObituaryColor(1, 1) == '8' && LuiCodCgameHudState.ObituaryColor(2, 1) == '9' &&
            LuiCodCgameHudState.ObituaryColor(9, 1) == '7', "native team color boundaries");
        Check(Encoding.Latin1.GetString(LuiCodCgameHudState.ObituaryName(new()
            { name = "^1Player"u8.ToArray(), clanAbbrev = "TAG"u8.ToArray(), clanAbbrevEV = true })) == "[TAG]Player",
            "CL_GetClientName obituary uses clean plain clan name");
        count = engine.gameMessageWindows[0].Count;
        feed.ReceiveSnapshot(new() { serverTime = 100400 });
        feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        feed.ReceiveSnapshot(Snap(100450, 5));
        feed.GetSnapshot(new LuiCodSnapshot(), cg, cgs);
        Check(engine.gameMessageWindows[0].Count == count + 1,
            "absent slot resets admission before same-useCount reappearance");
        feed.ReceiveSnapshot(Snap(100450, 5));
        feed.ExecuteInitialSnapshotCommands();
        Check(engine.gameMessageWindows[0].Count == count + 1, "equal-time duplicate lifetime is deduplicated");
        feed.ReceiveSnapshot(Snap(100450, 6));
        feed.ExecuteInitialSnapshotCommands();
        Check(engine.gameMessageWindows[0].Count == count + 2,
            "equal-time source snapshot with a new useCount still dispatches through initial command admission");
        foreach (var window in engine.gameMessageWindows) window.Clear();
        var initialFeed = new LuiCodCgameHudState(engine);
        var initialOld = Snap(100500, 10);
        var initialNew = Snap(100550, 11);
        initialNew.clients[1].team = 1;
        initialFeed.ReceiveSnapshot(initialOld); initialFeed.ReceiveSnapshot(initialNew);
        initialFeed.HydrateInitialSnapshot(new LuiCodSnapshot(), cg, cgs);
        initialFeed.ExecuteInitialSnapshotCommands();
        Check(engine.gameMessageWindows[0].Count == 2 &&
            Encoding.Latin1.GetString(engine.gameMessageWindows[0][0].Text).Contains("^9Bot") &&
            Encoding.Latin1.GetString(engine.gameMessageWindows[0][1].Text).Contains("^9Bot") &&
            cg.clientinfo[3].team == 1 && cg.clientinfo[3].oldteam == 2,
            "initial newest UI hydration cannot replace older event team history or final prior-team color");
        int savedTime = cg.time;
        var savedDeathPosition = cg.compassObituaryPositions[3];
        int savedDeathTime = cg.compassObituaryTimes[3];
        var savedPose = cg.clientEntities[3].poseOrigin;
        bool savedPoseValid = cg.clientEntities[3].poseOriginValid;
        cg.time = 100575;
        cg.PublishRenderedEntityPose(3, new(17, -29, 53));
        var hiddenDeath = Snap(100600, 12, flags: 0x40);
        feed.DispatchObituary(cg, hiddenDeath, hiddenDeath.entityEvents[0]);
        Check(cg.compassObituaryPositions[3] == new System.Numerics.Vector2(17, -29) &&
            cg.compassObituaryTimes[3] == 100575,
            "CG_Obituary records actual rendered pose and cg.time before spectator suppression");
        cg.time = 100625; cg.inKillCam = 1;
        cg.PublishRenderedEntityPose(3, new(61, -73, 89));
        feed.DispatchObituary(cg, hiddenDeath, hiddenDeath.entityEvents[0]);
        Check(cg.compassObituaryTimes[3] == 100575 && cg.compassObituaryPositions[3].X == 17,
            "killcam leaves the previous compass death position unchanged");
        cg.inKillCam = 0; cg.clientEntities[3].poseOriginValid = false;
        feed.DispatchObituary(cg, hiddenDeath, hiddenDeath.entityEvents[0]);
        Check(cg.compassObituaryTimes[3] == 100575,
            "unavailable rendered pose cannot invent a compass position from snapshot origin");
        cg.time = savedTime;
        cg.compassObituaryPositions[3] = savedDeathPosition;
        cg.compassObituaryTimes[3] = savedDeathTime;
        cg.clientEntities[3].poseOrigin = savedPose;
        cg.clientEntities[3].poseOriginValid = savedPoseValid;
        foreach (var window in engine.gameMessageWindows) window.Clear();
        Array.Clear(engine.gameMessageWindowActiveLines);
        return passed;
    }
}
