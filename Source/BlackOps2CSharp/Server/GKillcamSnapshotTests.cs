using System.Buffers.Binary;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class GKillcamSnapshotTests
{
    [HudSuite("killcam-admission")]
    static void ReplayAdmission(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        var savedCg = engine.cgArray;
        var savedCgs = engine.cgsArray;
        // The server HUD rig does not run the client's map-load cgame boot.
        // This admission fixture owns its matching cgame/static snapshot state.
        engine.cgsArray = new LuiCodCgs();
        int sequence = engine.cgsArray.serverCommandSequence;
        var cg = new LuiCodCgame(); engine.cgArray = cg;
        try
        {
            var feed = new LuiCodCgameHudState(engine);
            var actions = new List<(LuiCodSnapshotTransition.ActionKind Kind, int State, int Time)>();
            feed.TransitionConsumer = action =>
            {
                if (action.Kind is LuiCodSnapshotTransition.ActionKind.KillcamBegin or LuiCodSnapshotTransition.ActionKind.KillcamEnd)
                    actions.Add((action.Kind, cg.inKillCam, cg.time));
            };
            void Admit(int time, int delta, int score)
            {
                var message = new LuiCodSnapshotMessage { serverTime = time, serverCommandSequence = sequence };
                message.ps.deltaTime = delta; message.ps.killCamEntity = 1023;
                message.ps.killCamTargetEntity = 7;
                message.clients.Add(new() { clientIndex = 0, team = 1,
                    clientUIVisibilityFlags = (uint)score, score = new() { value = score, place = 1 } });
                feed.ReceiveSnapshot(message);
                feed.GetSnapshot(new(), cg, engine.cgsArray!);
            }
            Admit(5000, 0, 10);
            Admit(5050, 1500, 20);
            rig.Check(cg.inKillCam == 1 && cg.wasInKillCam == 0 && cg.killCamEntity == 1023 &&
                cg.killCamLookAtEntity == 7 && cg.clearMarks, "retail deltaTime entry installs killcam state and target");
            rig.Check(!T6HudWeaponGates.KillcamEntityEnabled(cg),
                "ordinary archived player killcam keeps the weapon HUD view-lock path available");
            cg.killCamEntityType = 1;
            rig.Check(T6HudWeaponGates.KillcamEntityEnabled(cg),
                "a retained classified entity camera suppresses the TV-guided weapon HUD path");
            cg.killCamEntityType = 0;
            rig.Check(cg.clientinfo[0].score.value == 10 && cg.clientinfo[0].uiVisibilityFlags == 10,
                "entry transition freezes score and UI flags before archived score copy");
            Admit(5100, 1450, 30);
            rig.Check(cg.inKillCam == 1 && cg.wasInKillCam == 1 && actions.Count == 1,
                "continuing archive does not execute entry reset twice");
            Admit(5150, 0, 40);
            rig.Check(cg.inKillCam == 0 && cg.wasInKillCam == 1 && cg.clientinfo[0].score.value == 40 &&
                cg.clientinfo[0].uiVisibilityFlags == 40, "exit clears replay before copying live score and flags");
            cg.killCamEntityType = 1;
            rig.Check(!T6HudWeaponGates.KillcamEntityEnabled(cg),
                "retained classification alone cannot enable an entity camera outside killcam");
            cg.killCamEntityType = 0;
            Admit(5200, 0, 50);
            Admit(5250, 1000, 60);
            rig.Check(actions.Select(a => (a.Kind, a.State)).SequenceEqual(new[] {
                (LuiCodSnapshotTransition.ActionKind.KillcamBegin, 1),
                (LuiCodSnapshotTransition.ActionKind.KillcamEnd, 0),
                (LuiCodSnapshotTransition.ActionKind.KillcamBegin, 1) }),
                "admitted original entry, continuation, exit and reentry dispatch each owned boundary once");
        }
        finally { engine.cgArray = savedCg; engine.cgsArray = savedCgs; }
    }

    [HudSuite("killcam-snapshot")]
    static void ReplayFields(T6HudRig rig)
    {
        byte[] ps = new byte[GL.playerState_s.Size];
        void Set(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(at, 4), value);
        Set(GL.playerState_s.deltaTime, 1500);
        Set(GL.playerState_s.killCamEntity, 1023);
        Set(GL.playerState_s.killCamTargetEntity, 7);
        var wire = new ServerSnapshot
        {
            ServerTime = 5000, TimeDelta = 1500, ServerCommandSequence = 31,
            PlayerState = ps, MatchState = new byte[GL.MatchState.Size], ClientStates = [],
        };
        var parsed = CgameSnapshotFeed.Parse(wire);
        rig.Check(parsed.serverTime == 5000 && parsed.serverCommandSequence == 31,
            "replay parsing retains current transport time and reliable sequence");
        rig.Check(parsed.ps.deltaTime == 1500 && parsed.ps.killCamEntity == 1023 && parsed.ps.killCamTargetEntity == 7,
            "actual PS offsets carry replay admission and target independently of entity sentinel");
        var slot = new LuiCodPlayerState();
        slot.CopyFrom(parsed.ps);
        rig.Check(slot.deltaTime == 1500 && slot.killCamEntity == 1023 && slot.killCamTargetEntity == 7,
            "alternating snapshot slot copies all replay fields");
        Set(GL.playerState_s.deltaTime, 0);
        Set(GL.playerState_s.killCamTargetEntity, 1023);
        slot.CopyFrom(CgameSnapshotFeed.Parse(wire).ps);
        rig.Check(slot.deltaTime == 0 && slot.killCamTargetEntity == 1023,
            "live snapshot clears replay timing and stale target in reused slot");
    }
}
