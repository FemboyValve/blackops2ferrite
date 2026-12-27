using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// TEST DOUBLES for the headless server flow (`BlackOps2CSharpTests server ... --fake-client`). Everything here is a
// stand-in the retail game does not have; each one is named for what it replaces and is only reachable through the
// test command, never from the game:
//   * AdvanceCommandTimePmove  -- replaces bg_pmove::Pmove (lane H's retail hooks): it moves nothing, it only advances
//     ps.commandTime to the command, so connect / begin / think / spawn / end-frame run end to end.
//   * a fixed spawn origin and angles -- replaces the spawn point the gametype scripts choose (the spawn system's
//     results feed script spawn(); until the gametype runs that far, the rig calls ClientSpawn itself).
//   * NoOpBuiltins -- registers no-op script builtins by t6mp address, to let the gametype scripts get past builtins
//     of lanes that have not landed (weapons, ...); each address is reported when the rig runs.
// ============================================================================

internal sealed class AdvanceCommandTimePmove : IServerPmove
{
    public void Pmove(int clientNum, T6Pmove pm) => pm.Ps.CommandTime = pm.Cmd.ServerTime;

    /// <summary>TEST DOUBLE: no animation script (the forced duration -1).</summary>
    public int AnimScriptEvent(T6Pmove pm, int scriptEvent, int isContinue, int force, ref uint holdrand) => -1;
}

internal static class T6ServerFlowRig
{
    public static readonly LoopbackSnapshotTransport Loopback = new();
    /// <summary>`--compare-transports`: ConnectAndSpawn sends through a T6TransportComparator (record loopback + serializing loopback) instead of the bare loopback.</summary>
    public static bool CompareTransports;
    public static T6TransportComparator? Comparator;
    /// <summary>`--net-condition=loss%,lagms,jitterms,dup%,reorder%` (with `--compare-transports`): the byte path loses, delays, duplicates and reorders datagrams.</summary>
    public static T6NetConditions? NetCondition;
    /// <summary>`--script-spawn`: the client only connects and enters the world; the gametype script spawns it (no test-double spawn).</summary>
    public static bool ScriptSpawn;
    static int realFrameCount;
    /// <summary>Where the rig spawned its client (a map spawn entity, or the fixed fallback).</summary>
    public static float[] SpawnOrigin = [0f, 0f, 200f];

    public static void NoOpBuiltins(IEnumerable<uint> addresses, Action<string> log, IEnumerable<uint>? methods = null)
    {
        foreach (uint address in addresses)
        {
            if (GscNatives.IsRegistered(address, method: false))
                continue;
            GscNatives.Register(address, (GscBuiltinFunction)(inst => GscVm.Scr_AddUndefined(inst)));
            log($"TEST DOUBLE: script builtin t6mp {address:x8} pushes undefined");
        }
        foreach (uint address in methods ?? [])
        {
            if (GscNatives.IsRegistered(address, method: true))
                continue;
            GscNatives.Register(address, (GscBuiltinMethod)((inst, entref) => GscVm.Scr_AddUndefined(inst)));
            log($"TEST DOUBLE: script builtin method t6mp {address:x8} pushes undefined");
        }
    }

    /// <summary>
    /// One fake client through the host path in retail order: SV_DirectConnect (ClientConnect), SV_ClientEnterWorld
    /// (ClientBegin), then the rig's own spawn at <paramref name="origin"/> (TEST DOUBLE for the script's spawn()).
    /// </summary>
    public static void ConnectAndSpawn(T6ServerGame game, int slot, float[] origin, float yaw, Action<string> log)
    {
        if (game.FindEntityOrigin("mp_tdm_spawn") is { } spawnPoint && Environment.GetEnvironmentVariable("T6_RIG_FAKE_PMOVE") != "1")
        {
            log($"TEST DOUBLE: the spawn point is the first mp_tdm_spawn* entity of the map ({spawnPoint[0]}, {spawnPoint[1]}, {spawnPoint[2]})");
            SpawnOrigin = origin = spawnPoint;
        }
        else
            SpawnOrigin = origin;
        if (Environment.GetEnvironmentVariable("T6_RIG_FAKE_PMOVE") == "1")
            game.ServerPmove = new AdvanceCommandTimePmove();
        game.Transport = CompareTransports ? (ISnapshotTransport)(Comparator = new T6TransportComparator(Loopback, log, NetCondition)) : Loopback;
        log(CompareTransports ? "the transport sends both the record loopback and the serializing loopback (--compare-transports)" : "TEST DOUBLE: the transport is the in-process loopback queue");
        log(game.ServerPmove is AdvanceCommandTimePmove ? "TEST DOUBLE: Pmove is AdvanceCommandTimePmove" : "Pmove is the retail shared driver (T6ServerPmove)");
        string? refused = game.SV_DirectConnect(slot, "\\name\\Tester\\cg_predictItems\\1", localAddress: true, testClient: false);
        if (refused != null)
            throw new InvalidOperationException($"connect refused: {refused}");
        game.SV_SendClientGameState(slot);
        var cmd = new T6UserCmd { ServerTime = game.svs_time };
        game.SV_ClientEnterWorld(slot, cmd);
        Received.Clear();
        Predictor = game.ServerPmove is AdvanceCommandTimePmove ? null
            : new T6PredictionClient(new ServerPmoveWorld(game), () => game.LevelCollision.ClipMapBlob, slot);
        if (Predictor is not null)
            T6AnimScriptFactory.Attach(Predictor.Host, game.Database, game.WeaponRegistry, game.WeaponDefs);
        log($"client {slot}: connected {game.ClientConnectedState(slot)}");
        if (ScriptSpawn)
        {
            log($"client {slot}: left to the gametype script to spawn (--script-spawn)");
            return;
        }
        game.TestDoubleSessionPlaying(slot);
        log("TEST DOUBLE: self.sessionstate = \"playing\" (the script sets it before spawn())");
        log($"TEST DOUBLE: spawn at fixed origin ({origin[0]}, {origin[1]}, {origin[2]}) yaw {yaw}");
        game.ClientSpawn(T6GameMemory.Ent(slot), origin, [0f, yaw, 0f]);
        log($"client {slot}: spawned, ps.origin {game.PlayerOrigin(slot)}, commandTime {game.PlayerCommandTime(slot)}");
    }

    /// <summary>The invariants of the connect / begin / spawn / think / end-frame flow after the rig's frames.</summary>
    public static void Verify(T6ServerGame game, int slot, float[] origin, Action<string> log)
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        T6ServerGame.PlayerFacts f = game.Facts(slot);
        log($"player: origin {f.Origin}, ground {f.GroundEntityNum:x}, velocity {game.PlayerVelocity(slot)}, pm_flags 0x{f.PmFlags:x}");
        Check(f.Connected == 2, $"sess.connected is {f.Connected}, expected CON_CONNECTED (2)");
        Check(f.SessionState == 0, $"sess.sessionState is {f.SessionState}, expected playing (0)");
        Check(f.PsClientNum == slot && f.EntityNumber == slot, $"ps.clientNum {f.PsClientNum} / s.number {f.EntityNumber}");
        Check(f.SpawnCount == 1, $"stats[3] (spawn count) is {f.SpawnCount}, expected 1");
        origin = SpawnOrigin;
        if (game.ServerPmove is AdvanceCommandTimePmove)
            Check(f.Origin == new System.Numerics.Vector3(origin[0], origin[1], origin[2]), $"ps.origin {f.Origin}");
        else
        {
            // The retail Pmove ran: the player is where gravity and the ground put it, near the spawn point and on the world.
            Check(f.GroundEntityNum == 0x3fe, $"ps.groundEntityNum is {f.GroundEntityNum:x}, expected the world (0x3fe)");
            // The rig walks forward along its yaw (90: +y) at g_speed: it left the spawn point along +y and is on the floor.
            Check(MathF.Abs(f.Origin.Z - origin[2]) < 80f && MathF.Abs(f.Origin.X - origin[0]) < 1f && f.Origin.Y > origin[1] + 50f,
                $"ps.origin {f.Origin} is not a walk from the spawn point {origin[0]},{origin[1]},{origin[2]} along +y");
            Check(f.Velocity.Y > 100f, $"ps.velocity {f.Velocity} shows no forward motion");
        }
        Check(f.EntityOrigin == f.Origin, $"entity origin {f.EntityOrigin} differs from ps.origin {f.Origin}");
        Check(f.CommandTime == game.level_time, $"ps.commandTime {f.CommandTime} != level.time {game.level_time}");
        Check(f.Rank == 1, $"the only client's place is {f.Rank}, expected 1");
        Check(f.Inuse, "the player entity is not in use");
        VerifyTransport(slot, game, Check);
        VerifyPrediction(game, slot, Check, log);
        Check(game.EntityTraceGuardHolds(slot), "the entity half of G_TraceCapsule did not trap on a solid entity in the trace's way (or trapped for the pass entity)");
        Check(game.PhysCollmapDispatchGuardHolds(slot), "real zone DObj physics collision dispatch failed");
        VerifySpectator(game, slot, Check);
        VerifyFastRestart(game, slot, Check);
        if (failures.Count > 0)
            throw new InvalidOperationException("server flow check failed: " + string.Join("; ", failures));
        log("flow check passed (connect, begin, spawn, think, end frame)");
    }

    /// <summary>
    /// The client turns spectator (sessionState 2): a free spectator's think runs the spectator Pmove (pm_type 5, speed 400), its entity
    /// is unlinked and flagged (svFlags 1, no contents), and the end frame (no followable client: StopFollowing, free camera) leaves it
    /// not following (otherFlags 2 / 4 clear) with no followed client.
    /// </summary>
    static void VerifySpectator(T6ServerGame game, int slot, Action<bool, string> check)
    {
        game.TestDoubleSessionSpectator(slot);
        for (int i = 0; i < 3; ++i)
            Frame(game, slot, 50, new T6UserCmd { Forwardmove = 0 });
        T6ServerGame.SpectatorFacts f = game.SpectatorFactsOf(slot);
        check(f.PmType == 5, $"spectator ps.pm_type is {f.PmType}, expected 5");
        check(f.Speed == 400, $"spectator ps.speed is {f.Speed}, expected 400");
        check(!f.Linked && (f.SvFlags & 1) != 0 && f.Contents == 0, $"spectator entity linked {f.Linked}, svFlags 0x{f.SvFlags:x}, contents 0x{f.Contents:x}");
        check((f.OtherFlags & 6) == 0, $"spectator otherFlags 0x{f.OtherFlags:x} still has the follow / live-player bits");
        check(f.SpectatorClient == -1, $"spectator follows client {f.SpectatorClient}, expected none");
        // StopFollowing of a following spectator: a free camera within the 40-unit pull-back (+ 10 up) of its view origin, follow bits cleared.
        float distance = game.TestStopFollowing(slot);
        check(distance >= 0f && distance < 60f, $"StopFollowing moved the camera {distance} units from the followed view origin, expected within 60");
        T6ServerGame.SpectatorFacts after = game.SpectatorFactsOf(slot);
        check((after.OtherFlags & 2) == 0 && after.SpectatorClient == -1, $"StopFollowing left otherFlags 0x{after.OtherFlags:x}, spectatorClient {after.SpectatorClient}");
        // Intermission (sessionState 3): the think is only the button edges, the end frame makes the client a pm_type 6 non-solid camera.
        game.TestDoubleSessionIntermission(slot);
        Frame(game, slot, 50, new T6UserCmd { Forwardmove = 0 });
        T6ServerGame.SpectatorFacts inter = game.SpectatorFactsOf(slot);
        check(inter.PmType == 6, $"intermission ps.pm_type is {inter.PmType}, expected 6");
        check(inter.Contents == 0 && (inter.SvFlags & 1) != 0, $"intermission entity contents 0x{inter.Contents:x}, svFlags 0x{inter.SvFlags:x}");
    }

    /// <summary>
    /// map_restart (fast): the game shuts down and starts again with restart = 1, the connected client is run through ClientConnect /
    /// SV_ClientEnterWorld again and is back as a connected client with its entity in use (it is a spectator until the gametype script spawns it).
    /// </summary>
    static void VerifyFastRestart(T6ServerGame game, int slot, Action<bool, string> check)
    {
        game.SV_MapRestart(true);
        T6ServerGame.PlayerFacts f = game.Facts(slot);
        check(f.Connected == 2, $"after map_restart the client's sess.connected is {f.Connected}, expected CON_CONNECTED (2)");
        check(f.Inuse && f.PsClientNum == slot && f.EntityNumber == slot, $"after map_restart the client entity is not in use / wrong number (inuse {f.Inuse}, clientNum {f.PsClientNum}, s.number {f.EntityNumber})");
        check(f.SessionState == 2, $"after map_restart the client's sessionState is {f.SessionState}, expected spectator (2) until the gametype spawns it");
    }

    /// <summary>The loopback queue carries the gamestate first, then snapshots whose playerState image matches the game's.</summary>
    static void VerifyTransport(int slot, T6ServerGame game, Action<bool, string> check)
    {
        int gamestates = 0, snapshots = 0, lastTime = -1;
        byte[]? lastPs = null;
        bool ordered = true;
        Pump(slot);
        foreach (LoopbackSnapshotTransport.Message m in Received)
        {
            switch (m)
            {
                case LoopbackSnapshotTransport.Gamestate g:
                    ordered &= snapshots == 0;
                    ++gamestates;
                    check(g.Configstrings.Count == 0xaf6, $"gamestate has {g.Configstrings.Count} configstrings");
                    check(g.ClientFields is { } layout && game.clientFields is { Finalized: true } fields &&
                        layout.Hash == fields.FieldHash && layout.HighestVersion == fields.HighestVersionUsed,
                        "game-state carries the finalized server client-field hash and highest version");
                    break;
                case LoopbackSnapshotTransport.Snapshot s:
                    ++snapshots;
                    ordered &= s.Value.ServerTime > lastTime;
                    lastTime = s.Value.ServerTime;
                    lastPs = s.Value.PlayerState;
                    check(s.Value.ClientStates.Count == 1, $"snapshot carries {s.Value.ClientStates.Count} client states");
                    // The HUD feed's parse (CL_ParseSnapshot): the cgame message must carry the same player.
                    var parsed = CgameSnapshotFeed.Parse(s.Value);
                    check(parsed.ps.clientNum == slot, $"parsed ps.clientNum {parsed.ps.clientNum}");
                    check(parsed.clients.Count == 1 && parsed.clients[0].clientIndex == slot, "parsed client state index");
                    check(parsed.clients.Count == 1 && System.Text.Encoding.Latin1.GetString(parsed.clients[0].name).TrimEnd((char)0) == "Tester",
                        "parsed client name is not Tester");
                    check(parsed.serverTime == s.Value.ServerTime && parsed.ps.hudCurrent.Length == 31, "parsed snapshot shape");
                    break;
            }
        }
        check(gamestates == 1, $"{gamestates} gamestates received, expected 1");
        check(snapshots >= 1, "no snapshot was received");
        check(ordered, "messages arrived out of order");
        check(lastPs is { Length: GL.playerState_s.Size }, "the snapshot playerState image has the wrong size");
        if (lastPs is not null)
            check(BitConverter.ToInt32(lastPs, GL.playerState_s.clientNum) == slot, "the snapshot playerState is not this client's");
    }

    static int botSlot = -1;

    /// <summary>
    /// `--bot`: one bot through the retail path, SV_AddTestClient (addtestclient 00853620): SV_BotNameRandom, SV_DirectConnect as a test
    /// client, SV_ClientEnterWorld. The frames that follow run SV_UpdateBots (G_BotThink -> SV_ClientThink) from SV_RunFrame.
    /// </summary>
    public static void AddBot(T6ServerGame game, Action<string> log)
    {
        botSlot = game.SV_AddTestClient();
        log($"bot: SV_AddTestClient returned slot {botSlot}");
    }

    /// <summary>`--bot` after the frames: the lifecycle facts only (no navigation, aim or combat is expected of the bot).</summary>
    public static void VerifyBot(T6ServerGame game, Action<string> log)
    {
        var failures = new List<string>();
        void Check(bool ok, string what)
        {
            if (!ok)
                failures.Add(what);
        }
        Check(botSlot > 0, $"SV_AddTestClient returned slot {botSlot}, expected a free slot after the rig client's 0");
        if (botSlot > 0)
        {
            T6ServerGame.client_t cl = game.svs_clients[botSlot];
            Check(cl.bIsTestClient, "the bot's client_t is not a test client");
            Check(cl.state == 5, $"the bot's client state is {cl.state}, expected CS_ACTIVE (5)");
            string name = System.Text.Encoding.Latin1.GetString(cl.name).TrimEnd((char)0);
            Check(Array.IndexOf(T6ServerGame.BotNames, name) >= 0, $"the bot's name '{name}' is not in the image's botNames table");
            Check(game.mem.U32(game.LevelU32(GL.level_locals_t.bots) + (uint)botSlot * 0x510) == T6GameMemory.Ent(botSlot),
                "level.bots[slot].ent was not bound by G_BotThink");
            Check(cl.lastCmd.ServerTime > 0, "SV_UpdateBots never delivered a bot command (lastCmd.serverTime)");
            Check(game.Facts(botSlot).Connected == 2, $"the bot's sess.connected is {game.Facts(botSlot).Connected}, expected CON_CONNECTED (2)");
            log($"bot {botSlot} '{name}': state {cl.state}, lastCmd.serverTime {cl.lastCmd.ServerTime}, sessionState {game.Facts(botSlot).SessionState}");
        }
        if (failures.Count > 0)
            throw new InvalidOperationException("bot lifecycle check failed: " + string.Join("; ", failures));
        log("bot lifecycle check passed (SV_AddTestClient, name table, enter world, SV_UpdateBots -> G_BotThink -> SV_ClientThink)");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // `--script-bots N`: bots joined by the retail bot script, not by the harness. The harness only does what a player does: it sets the
    // retail dvar `bot_enemies` (console `set`, before `map`) and answers the HOST's own team / class menus. `maps/mp/bots/_bot::init`
    // (threaded by the _globallogic stand-in) then runs `bot_wait_for_host` (ishostforbots 00828860), `bot_local_think` (wait 5),
    // `spawn_bot` (addtestclient 00853620, pers["isBot"], `bot_spawn_think`), which waits for `pers["bot_loadout"]` (_bot_loadout
    // `on_bot_connect`) and sends the bot's own team and class menuresponse notifies. Nothing here calls SV_AddTestClient, ClientSpawn,
    // sets a team / class / session state for a bot, or answers a bot menu.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>`--script-bots N`: the value of `bot_enemies` (0 = not a script-bot run).</summary>
    public static int ScriptBotCount;
    /// <summary>Controlled human placement only; the bot keeps its ordinary scripts, goals, perception and commands.</summary>
    public static bool BotCombatProbe;
    public static int ScriptBotFriendCount;
    public static bool FullMatch;
    public static Action<string>? DiagnosticLog;
    static bool sawTimer, sawTimerClear, sawGameEnded, sawGameEndedDvar, sawIntermission;
    static int humanDeaths, humanRespawns, humanDeathSpawn = -1;
    static int fireEvents;
    static int combatBot = -1, combatPlacedFrame, combatFrames, combatLookFrames, combatAimFrames, combatAttackFrames, combatAdsFrames;
    static int combatInitialHealth, combatLastHealth, combatDamage;
    static Vector3 combatHumanOrigin;
    static float combatBestAim = 180f;

    sealed class ScriptBotRecord
    {
        public int Slot, JoinFrame = -1, PlayingFrame = -1, PlayingFrames;
        public T6ServerGame.ScriptBotFacts AtPlaying;
        public string[] LoadoutWeapons = [];
        public Vector3 InitialOrigin, LastOrigin;
        public float DistanceTravelled, MaxDisplacement, MaxGoalDistance;
        public int MoveCommandFrames, AttackCommandFrames, AdsCommandFrames, GoalFrames, Deaths, Respawns;
        public bool HadOrigin, WasPlaying;
        public int DeathSpawn = -1;
        public int PerceptionSamples, EligibleSamples, FacingSamples, SightSamples, PointClearSamples, LookAtSamples;
        public float NearestOpponent = float.PositiveInfinity;
    }

    static readonly Dictionary<int, ScriptBotRecord> scriptBots = [];
    static int scriptBotFrame;
    /// <summary>Retained reporting slot for historical runs. Ordinary bot runs now propagate every unexpected trap.</summary>
    public static GscTrapException? ScriptBotOpenGate { get; private set; }

    /// <summary>One real server frame of a script-bot run (the host's RealFrame), then the observation of the bots the scripts added.</summary>
    public static bool ScriptBotFrame(T6ServerGame game)
    {
        if (game.ShutdownRequested) return false;
        if (BotCombatProbe || FullMatch)
        {
            game.FireEventDiagnostic = (slot, ev, count) =>
            {
                ++fireEvents;
                DiagnosticLog?.Invoke(game.DescribeFireEvent(slot, ev, count));
            };
            game.BulletTraceDiagnostic = (slot, start, end, trace) => DiagnosticLog?.Invoke(
                $"bullet segment: t={game.level_time} slot={slot} start={start} end={end} range={Vector3.Distance(start, end):F2} fraction={trace.Fraction:F6} hit={trace.HitType}/{trace.HitId} surface=0x{trace.Sflags:x} partGroup={trace.PartGroup} partName={trace.PartName} bone={trace.BoneIndex} startSolid={trace.StartSolid}");
        }
        RealFrame(game, 0);
        ++scriptBotFrame;
        ObserveScriptBots(game);
        if (BotCombatProbe) ObserveBotCombat(game);
        if (FullMatch) ObserveMatch(game);
        return !game.ShutdownRequested;
    }

    static void ObserveMatch(T6ServerGame game)
    {
        string timer = game.SV_GetConfigstring(0xc);
        sawTimer |= int.TryParse(timer, out int endTime) && endTime > 0;
        sawTimerClear |= sawTimer && (timer.Length == 0 || timer == "0");
        sawGameEnded |= (game.LevelI32(0x2fd8) & 0x2000) != 0;
        sawGameEndedDvar |= game.MatchEndedDvar();
        sawIntermission |= game.Facts(0).SessionState == 3 && game.SpectatorFactsOf(0).PmType == 6;
        T6ServerGame.PlayerFacts human = game.Facts(0);
        if (humanDeathSpawn < 0 && game.IsCombatDeath(0)) { ++humanDeaths; humanDeathSpawn = human.SpawnCount; }
        if (humanDeathSpawn >= 0 && human.SessionState == 0 && game.BotPlayFacts(0).Health > 0 && human.SpawnCount > humanDeathSpawn)
        { ++humanRespawns; humanDeathSpawn = -1; }
    }

    public static void VerifyFullMatch(T6ServerGame game, Action<string> log)
    {
        var failures = new List<string>();
        void Check(bool ok, string message) { if (!ok) failures.Add(message); }
        log($"full match: timer published {sawTimer}, timer cleared {sawTimerClear}, script gameended {sawGameEnded}, g_gameEnded {sawGameEndedDvar}, intermission {sawIntermission}, outcome '{game.SV_GetConfigstring(0x15)}', team scores {game.TeamScore(1)}/{game.TeamScore(2)}, finished {game.LevelI32(GL.level_locals_t.finished)}, shutdown {game.ShutdownRequested} '{game.ShutdownReason}'; fire events {fireEvents}; human deaths {humanDeaths}, respawns {humanRespawns}");
        int hostTeam = game.BotPlayFacts(0).Team;
        int friends = scriptBots.Values.Count(b => b.PlayingFrame >= 0 && b.AtPlaying.Team == hostTeam);
        int enemies = scriptBots.Values.Count(b => b.PlayingFrame >= 0 && b.AtPlaying.Team is 1 or 2 && b.AtPlaying.Team != hostTeam);
        log($"full match teams: host {hostTeam}, friends {friends}/{ScriptBotFriendCount}, enemies {enemies}/{ScriptBotCount - ScriptBotFriendCount}");
        Check(hostTeam is 1 or 2 && friends == ScriptBotFriendCount && enemies == ScriptBotCount - ScriptBotFriendCount,
            "script-assigned bot teams did not match the requested friendly/enemy composition");
        Check(scriptBots.Count == ScriptBotCount, "script did not add all requested bots");
        foreach (ScriptBotRecord bot in scriptBots.Values)
        {
            log($"full match bot {bot.Slot}: playing frames {bot.PlayingFrames}, travel {bot.DistanceTravelled:F2}, movement commands {bot.MoveCommandFrames}, attack commands {bot.AttackCommandFrames}, genuine deaths {bot.Deaths}, spawn-count-confirmed respawns {bot.Respawns}");
            log($"bot {bot.Slot} perception samples {bot.PerceptionSamples}: eligible {bot.EligibleSamples}, front-hemisphere probe {bot.FacingSamples}, port sight {bot.SightSamples}, source-mask point-clear probe {bot.PointClearSamples}, lookAt {bot.LookAtSamples}, nearest eligible opponent {bot.NearestOpponent:F2}; spawn team {bot.AtPlaying.Team}");
            Check(bot.PlayingFrame >= 0 && bot.PlayingFrames > 0 && bot.MoveCommandFrames > 0 && bot.DistanceTravelled > 1f, $"bot {bot.Slot} did not play autonomously");
        }
        Check(sawTimer && sawTimerClear && sawGameEnded && sawGameEndedDvar && sawIntermission, "missing ordinary timer / gameended / intermission lifecycle");
        Check(game.LevelI32(GL.level_locals_t.finished) == 3 && game.ShutdownRequested && game.ShutdownReason == "EXE_MATCHENDED", "script exitlevel did not request the offline match shutdown");
        // A timer-only match is not combat/respawn acceptance.
        Check(fireEvents > 1 && humanDeaths + scriptBots.Values.Sum(b => b.Deaths) > 0 && humanRespawns + scriptBots.Values.Sum(b => b.Respawns) > 0, "missing genuine firing, death and script respawn evidence");
        Check(scriptBots.Values.Any(b => b.Deaths > 0 && b.Respawns > 0),
            "missing a script bot's genuine death and spawn-count-confirmed respawn");
        if (failures.Count != 0) throw new InvalidOperationException("full match acceptance failed: " + string.Join("; ", failures));
        log("full match acceptance passed (ordinary time limit, autonomous bot play, firing, death/respawn, intermission and script shutdown)");
    }

    static void ObserveBotCombat(T6ServerGame game)
    {
        if (combatBot < 0)
        {
            foreach (ScriptBotRecord bot in scriptBots.Values.OrderBy(b => b.Slot))
            {
                if (bot.PlayingFrames < 10 || game.BotPlayFacts(0).Health <= 0) continue;
                if (bot.AtPlaying.Team == game.BotPlayFacts(0).Team) continue;
                if (!game.PlaceCombatProbeHuman(bot.Slot, out combatHumanOrigin)) continue;
                combatBot = bot.Slot;
                combatPlacedFrame = scriptBotFrame;
                combatInitialHealth = combatLastHealth = game.BotPlayFacts(0).Health;
                return;
            }
            return;
        }
        // Intermission intentionally resets health and is not combat damage. Retain
        // actual lethal damage only when player_die has established the dead state.
        int health = game.BotPlayFacts(0).Health;
        bool humanPlaying = game.Facts(0).SessionState == 0 && health > 0;
        if (humanPlaying || game.IsCombatDeath(0))
            combatDamage += Math.Max(0, combatLastHealth - Math.Max(0, health));
        combatLastHealth = health;
        if (!humanPlaying || health <= 0 || game.Facts(combatBot).SessionState != 0 || game.BotPlayFacts(combatBot).Health <= 0)
            return;
        ++combatFrames;
        var observation = game.ObserveCombatProbeBot(combatBot);
        if (observation.LookAt) ++combatLookFrames;
        combatBestAim = Math.Min(combatBestAim, observation.AimError);
        if (observation.AimError < 10f) ++combatAimFrames;
        T6UserCmd cmd = game.svs_clients[combatBot].lastCmd;
        if ((cmd.ButtonBits0 & 0x80000080u) != 0) ++combatAttackFrames;
        if ((cmd.ButtonBits0 & 0x100000u) != 0) ++combatAdsFrames;
    }

    public static void VerifyBotCombat(T6ServerGame game, Action<string> log)
    {
        log($"controlled human combat probe: bot {combatBot}, human placed once at {combatHumanOrigin}, frame {combatPlacedFrame}; " +
            $"{combatFrames} observed frames, look-at {combatLookFrames}, aim within 10 degrees {combatAimFrames}, best aim error {combatBestAim:F2} degrees, " +
            $"attack commands {combatAttackFrames}, ADS commands {combatAdsFrames}, human health {combatInitialHealth} -> {combatLastHealth}, cumulative health lost {combatDamage}");
        if (combatBot < 0 || combatFrames < 100 || combatLookFrames == 0 || combatAimFrames == 0 || combatAttackFrames == 0 || combatDamage == 0)
            throw new InvalidOperationException("autonomous bot combat probe failed: requires valid human placement, 100 observed frames, natural look-at acquisition, aim, attack commands and human damage");
        log("autonomous bot combat probe passed (human placement is controlled; bot acquisition, aiming, firing and damage are autonomous)");
    }

    static void ObserveScriptBots(T6ServerGame game)
    {
        for (int slot = 1; slot < game.svs_clients.Length; ++slot)
        {
            T6ServerGame.client_t cl = game.svs_clients[slot];
            if (!cl.bIsTestClient || cl.state == 0)
                continue;
            if (!scriptBots.TryGetValue(slot, out ScriptBotRecord? record))
                scriptBots[slot] = record = new ScriptBotRecord { Slot = slot, JoinFrame = scriptBotFrame };
            T6ServerGame.PlayerFacts f = game.Facts(slot);
            T6ServerGame.ScriptBotFacts bot = game.BotPlayFacts(slot);
            bool playing = f.SessionState == 0 && f.Inuse && bot.Health > 0;
            if (record.DeathSpawn < 0 && game.IsCombatDeath(slot))
            { ++record.Deaths; record.DeathSpawn = bot.SpawnCount; }
            if (!playing)
            {
                record.WasPlaying = false;
                continue;
            }
            if (record.DeathSpawn >= 0 && bot.SpawnCount > record.DeathSpawn)
            { ++record.Respawns; record.DeathSpawn = -1; }
            if (!record.HadOrigin)
            {
                record.InitialOrigin = bot.Origin;
                record.HadOrigin = true;
            }
            else if (record.WasPlaying)
                record.DistanceTravelled += Vector3.Distance(record.LastOrigin, bot.Origin);
            record.MaxDisplacement = Math.Max(record.MaxDisplacement, Vector3.Distance(record.InitialOrigin, bot.Origin));
            record.LastOrigin = bot.Origin;
            record.WasPlaying = true;
            if (cl.lastCmd.Forwardmove != 0 || cl.lastCmd.Rightmove != 0) ++record.MoveCommandFrames;
            if ((cl.lastCmd.ButtonBits0 & 0x80000080u) != 0) ++record.AttackCommandFrames;
            if ((cl.lastCmd.ButtonBits0 & 0x100000u) != 0) ++record.AdsCommandFrames;
            uint botRecord = game.LevelU32(GL.level_locals_t.bots) + (uint)slot * 0x510;
            int goal = T6BotGoals.Current(game.mem.Bytes(botRecord, 0x510));
            if (goal >= 0)
            {
                ++record.GoalFrames;
                uint position = botRecord + (uint)goal;
                Vector3 target = new(game.mem.F32(position), game.mem.F32(position + 4), game.mem.F32(position + 8));
                record.MaxGoalDistance = Math.Max(record.MaxGoalDistance, Vector3.Distance(bot.Origin, target));
            }
            ++record.PlayingFrames;
            if (record.PlayingFrame < 0)
            {
                record.PlayingFrame = scriptBotFrame;
                record.AtPlaying = bot;
                record.LoadoutWeapons = game.BotLoadoutWeaponRefs(slot);
                DiagnosticLog?.Invoke($"natural bot spawn: t={game.level_time} slot={slot} team={bot.Team} hostTeam={game.BotPlayFacts(0).Team} clientState={cl.state} health={bot.Health} weapon='{bot.Weapon}' origin={bot.Origin}");
            }
            if (FullMatch && (record.PlayingFrames == 1 || scriptBotFrame % 100 == 0))
            {
                var perception = game.ObserveNaturalBotPerception(slot);
                ++record.PerceptionSamples;
                if (perception.Eligible > 0) ++record.EligibleSamples;
                if (perception.Facing > 0) ++record.FacingSamples;
                if (perception.Visible > 0) ++record.SightSamples;
                if (perception.PointClear > 0) ++record.PointClearSamples;
                if (perception.LookAt) ++record.LookAtSamples;
                record.NearestOpponent = Math.Min(record.NearestOpponent, perception.Nearest);
                DiagnosticLog?.Invoke(perception.Detail);
            }
        }
    }

    /// <summary>
    /// The `--script-bots` acceptance: the scripts (not the harness) joined N bots; each bot reached the playing state through the real
    /// gametype spawn on the requested friendly/enemy teams, armed with its own class loadout, and real server frames ran with it.
    /// This is join / spawn acceptance only: navigation, aim and combat are not asserted (the open gate is reported).
    /// </summary>
    public static void VerifyScriptBots(T6ServerGame game, Action<string> log)
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        Check(botSlot == -1, "the harness called SV_AddTestClient itself (--bot); the scripts must add the bots");
        Check(scriptBots.Count == ScriptBotCount, $"{scriptBots.Count} test clients joined, expected {ScriptBotCount} from bot_friends + bot_enemies");
        int hostTeam = game.BotPlayFacts(0).Team;
        int friends = scriptBots.Values.Count(b => b.PlayingFrame >= 0 && b.AtPlaying.Team == hostTeam);
        int enemies = scriptBots.Values.Count(b => b.PlayingFrame >= 0 && b.AtPlaying.Team is 1 or 2 && b.AtPlaying.Team != hostTeam);
        Check(friends == ScriptBotFriendCount, $"script assigned {friends} friendly bots, expected {ScriptBotFriendCount}");
        Check(enemies == ScriptBotCount - ScriptBotFriendCount, $"script assigned {enemies} enemy bots, expected {ScriptBotCount - ScriptBotFriendCount}");
        log($"script-assigned bot teams: friends {friends}, enemies {enemies}");
        log($"script bots: host team {hostTeam}, {scriptBots.Count} bot(s), {scriptBotFrame} frames");
        foreach (ScriptBotRecord record in scriptBots.Values.OrderBy(b => b.Slot))
        {
            T6ServerGame.client_t cl = game.svs_clients[record.Slot];
            string name = System.Text.Encoding.Latin1.GetString(cl.name).TrimEnd((char)0);
            T6ServerGame.PlayerFacts f = game.Facts(record.Slot);
            T6ServerGame.ScriptBotFacts at = record.AtPlaying;
            log($"bot {record.Slot} '{name}': joined at frame {record.JoinFrame} (t={record.JoinFrame * 50} ms), playing at frame {record.PlayingFrame}, " +
                $"{record.PlayingFrames} playing frames; at spawn: team {at.Team}, health {at.Health}, weapon '{at.Weapon}', spawn count {at.SpawnCount}, " +
                $"origin {at.Origin}, ground {at.GroundEntityNum:x}; now: sessionState {f.SessionState}, client state {cl.state}, lastCmd.serverTime {cl.lastCmd.ServerTime}");
            log($"bot {record.Slot} observed behaviour: first {record.InitialOrigin}, last {record.LastOrigin}, " +
                $"travel {record.DistanceTravelled:F2}, max displacement {record.MaxDisplacement:F2}, " +
                $"goal frames {record.GoalFrames}, max goal distance {record.MaxGoalDistance:F2}, " +
                $"move-command frames {record.MoveCommandFrames}, attack-command frames {record.AttackCommandFrames}, " +
                $"ADS-command frames {record.AdsCommandFrames}, genuine deaths {record.Deaths}, spawn-count-confirmed respawns {record.Respawns}");
            Check(Array.IndexOf(T6ServerGame.BotNames, name) >= 0, $"bot {record.Slot}: name '{name}' is not in the image's botNames table");
            Check(record.JoinFrame * 50 >= 5000, $"bot {record.Slot} joined at {record.JoinFrame * 50} ms, before bot_local_think's wait 5");
            Check(record.PlayingFrame >= 0, $"bot {record.Slot} never reached the playing state (sessionState 0 with health): last sessionState {f.SessionState}");
            if (record.PlayingFrame < 0)
                continue;
            Check(at.Team is 1 or 2 && hostTeam is 1 or 2,
                $"bot {record.Slot}: team {at.Team} vs host team {hostTeam}: source script must assign a playing team");
            Check(at.SpawnCount >= 1, $"bot {record.Slot}: spawn count {at.SpawnCount}");
            // The first Pmove of the bot's own command (SV_UpdateBots -> SV_ClientThink) has run after a few frames: it stands on the world.
            Check(record.PlayingFrames < 5 || f.GroundEntityNum == 0x3fe, $"bot {record.Slot}: ground {f.GroundEntityNum:x} after {record.PlayingFrames} playing frames, expected the world (3fe)");
            Check(record.LoadoutWeapons.Length > 0 && record.LoadoutWeapons.Any(r => at.Weapon.StartsWith(r + "_", StringComparison.Ordinal)),
                $"bot {record.Slot}: spawned with '{at.Weapon}', not a weapon of its own class loadouts ({string.Join(", ", record.LoadoutWeapons)})");
            Check(cl.state == 5 && cl.lastCmd.ServerTime > 0, $"bot {record.Slot}: client state {cl.state}, lastCmd.serverTime {cl.lastCmd.ServerTime}");
            Check(game.mem.U32(game.LevelU32(GL.level_locals_t.bots) + (uint)record.Slot * 0x510) == T6GameMemory.Ent(record.Slot),
                $"bot {record.Slot}: level.bots[slot].ent was not bound by G_BotThink");
            Check(record.PlayingFrames >= 1, $"bot {record.Slot}: no server frame ran with the bot playing");
        }
        if (ScriptBotOpenGate is { } gate)
            log($"OPEN GATE (not a pass of autonomous behaviour): the bot's own bot_main reached the unported native bot builtin: {gate.Message}");
        else
            log("no unported native bot builtin was reached within the run");
        if (failures.Count > 0)
            throw new InvalidOperationException("script bot join/spawn check failed: " + string.Join("; ", failures));
        log("script bot join/spawn check passed (script-added test client, script team + class menuresponse, gametype spawn, real frames)");
    }

    /// <summary>
    /// One server frame for the rig's client. TEST DOUBLE: G_RunFrame itself traps while a client entity is in use
    /// (G_DoTouchTriggers needs the entity sector tree, which SV_LinkEntity does not build yet), so the rig advances
    /// level.time and runs the client halves of the frame in G_RunFrame's order: the client's usercmd (SV_ClientThink ->
    /// ClientThink -> ClientThink_real) and ClientEndFrame.
    /// </summary>
    public static void Frame(T6ServerGame game, int slot, int frameMs, T6UserCmd? cmd = null)
    {
        game.TestDoubleAdvanceLevelTime(frameMs);
        cmd ??= new T6UserCmd { Forwardmove = Walk ? (sbyte)127 : (sbyte)0 };
        cmd.ServerTime = game.level_time;
        // The client side: the command is predicted at once (CL_CreateCmd -> prediction), the snapshot of the PREVIOUS frame is
        // taken now (one frame of latency, so the replay of unacknowledged commands is exercised).
        Predictor?.AddCommand(cmd);
        game.SV_ClientThink(slot, cmd);
        game.ClientEndFrame(T6GameMemory.Ent(slot));
        List<ServerSnapshot> earlier = [.. Pump(slot)];
        game.SV_SendClientMessages();
        foreach (ServerSnapshot s in earlier)
            Predictor?.OnSnapshot(s);
    }

    /// <summary>
    /// One REAL server frame with the rig's client: its command arrives (SV_ClientThink) and SV_RunFrame runs G_RunFrame (scripts, movers,
    /// triggers, ClientEndFrame, snapshots). Used by `--real-frames`; no test double advances time.
    /// </summary>
    public static void RealFrame(T6ServerGame game, int slot)
    {
        if (ScriptSpawn && ++realFrameCount == 5)
        {
            // The client UI answers the team menu: autoassign (the stand-in script picks the team).
            game.SendMenuResponse(slot, "team_marinesopfor", "autoassign");
        }
        else if (ScriptSpawn && realFrameCount == 10)
            game.SendMenuResponse(slot, "changeclass", "class_smg");        // the class menu answer; the gametype then spawns the player
        var cmd = new T6UserCmd { Forwardmove = Walk && !BotCombatProbe && !FullMatch ? (sbyte)127 : (sbyte)0 };
        if (ScriptSpawn && game.Facts(slot).SessionState == 0)
        {
            ++playingFrames;
            cmd.ButtonBits0 = BotCombatProbe || FullMatch ? 0 : ScriptedButtons(playingFrames);
        }
        cmd.ServerTime = game.svs_time + 50;
        Predictor?.AddCommand(cmd);
        game.SV_ClientThink(slot, cmd);
        game.SV_RunFrame();
        foreach (ServerSnapshot s in Pump(slot))
        {
            Predictor?.OnSnapshot(s);
            if (Predictor is not null && playingFrames > PredictionSettleFrames)
            {
                maxPredictionError = Math.Max(maxPredictionError, Predictor.PredictionError.Length());
                ++predictionSamples;
            }
            lastSnapshot = s;
        }
    }

    /// <summary>
    /// `--listen-loop`: the listen-server loop (<see cref="T6ListenServer"/>) driven at 60 Hz with scripted input -- connect, answer the team and
    /// class menus, then walk forward with a jump, a crouch tap, a prone toggle and a stand tap -- and the same asserts as the script-spawn regression
    /// (playing on the map, prediction error below 0.01 over >= 100 samples, health and team scores in the snapshot).
    /// </summary>
    /// <param name="configure">Task A6: called with the server before the local client connects (T6ListenServer.EnableNetwork: the host also serves remote clients).</param>
    /// <param name="ticks">The number of 60 Hz client frames the loop runs.</param>
    /// <param name="realTime">Pace the loop to the wall clock (a remote client in another process needs the host to run in real time).</param>
    public static void RunListenLoop(T6ServerGame game, Action<string> log, Action<string>? console = null, Action<ILuiCodClientCommands?>? attachClientCommands = null,
        Action<T6ListenServer>? configure = null, int ticks = 2400, bool realTime = false,
        IReadOnlyList<(int Tick, string Command, bool AfterJoin)>? scripted = null, Action<string>? loadLevel = null)
    {
        using var server = new T6ListenServer(game, new ServerPmoveWorld(game), () => game.LevelCollision.ClipMapBlob);
        configure?.Invoke(server);
        var listen = server.Client;
        T6AnimScriptFactory.Attach(listen.Prediction.Host, game.Database, game.WeaponRegistry, game.WeaponDefs);
        listen.ConnectLocalClient(@"\name\Tester\cg_predictItems\1");
        attachClientCommands?.Invoke(listen);
        log("listen loop: the local client connected; the gametype script spawns it after the menu answers");
        const double Dt = 1.0 / 60.0;
        int play = 0, samples = 0, commandMismatches = 0, minLag = int.MaxValue, maxLag = int.MinValue, lastCgTime = int.MinValue;
        bool cgMonotonic = true;
        float maxError = 0f;
        var paceClock = System.Diagnostics.Stopwatch.StartNew();
        int joinTick = -1;
        for (int tick = 0; tick < ticks; ++tick)
        {
            if (realTime)
            {
                long due = (long)(tick * Dt * 1000.0);
                while (paceClock.ElapsedMilliseconds < due)
                    Thread.Sleep(1);
            }
            // The menu answers go the client's way when the host's console is attached: "cmd mr <serverId> <menu> <response>" through the
            // command buffer, the `cmd` command and the client command sink; else straight into ClientCommand.
            if (tick == 20)
                AnswerMenu(game, listen, console, "team_marinesopfor", "autoassign");
            if (tick == 40)
                AnswerMenu(game, listen, console, "changeclass", "class_smg");
            if (scripted is not null)
            {
                if (joinTick < 0 && server.NetworkHost is { EnterWorlds: > 0 })
                    joinTick = tick;                       // the first remote client is in the world: --script-after-join counts from here
                RunScriptedHostCommands(game, server, scripted, tick, joinTick, console, loadLevel, log);
            }
            if (server.SessionEnded)
            {
                log($"listen loop: the session ended at tick {tick} ({game.ShutdownReason}); the host stops");
                Thread.Sleep(250);                        // the SV_FinalMessage datagrams are on the wire; let the remote clients read them
                break;
            }
            bool playing = game.Facts(listen.LocalClient).SessionState == 0;
            if (playing)
                ++play;
            T6InputSample input = playing ? ListenInput(play) : default;
            using (T6Profile.Scope(T6ProfileScopes.ListenStep)) server.Step(Dt, input);
            // CL_FinishMove: cmd.serverTime = cl.serverTime, the time CG_DrawActiveFrame presented (cg.time) unless the
            // no-next clamp raised it; the client presents behind the newest snapshot (CL_AdjustTimeDelta).
            int cgTime = LuiCodEngine.Current.cgArray?.time ?? listen.Clock.ServerTime;
            if (listen.Clock.Active && tick > 60)
            {
                if (listen.Prediction.LastCommandTime != cgTime && cgTime == listen.Clock.ServerTime) ++commandMismatches;
                if (listen.LastSnapshot is { } newest)
                {
                    minLag = Math.Min(minLag, newest.ServerTime - listen.Clock.ServerTime);
                    maxLag = Math.Max(maxLag, newest.ServerTime - listen.Clock.ServerTime);
                }
                cgMonotonic &= cgTime >= lastCgTime;
                lastCgTime = cgTime;
            }
            if (playing && play > PredictionSettleFrames)
            {
                maxError = Math.Max(maxError, listen.Prediction.PredictionError.Length());
                ++samples;
            }
        }
        T6ServerGame.PlayerFacts f = game.Facts(listen.LocalClient);
        log($"listen loop: {server.ServerFrames} server frames; sessionState {f.SessionState}, origin {f.Origin}, ground {f.GroundEntityNum:x}, spawn count {f.SpawnCount}, {play} ticks of play");
        log($"listen loop prediction: {samples} samples, max error {maxError}");
        log($"listen loop clock: cl.serverTime {minLag}..{maxLag} ms behind the newest admitted snapshot; {commandMismatches} commands off cg.time");
        if (server.NetworkHost is { } net && server.Network is { } ep)
        {
            log($"net-listen: {net.Connects} connects ({net.Refusals} refused), {net.GamestatesSent} gamestates, {net.EnterWorlds} enter-world, {net.Thinks} usercmds run, {net.CommandsRun} client commands, " +
                $"{net.Drops} drops, {net.DiagnosticsRefused} diagnostics refused, {net.Faults.Count} faults; endpoint: {ep.Datagrams} datagrams in ({ep.Connectionless} connectionless, {ep.Sequenced} sequenced), {ep.Accepted} accepted");
            log($"net-listen: lifecycle: {net.Respawns} full respawns, {net.FinalMessages} final messages, {net.StatsApplied} remote stats applied, {net.UnportedCommands.Count} unported commands refused, server id {game.ServerId}, map {game.MapName}");
            foreach (var (slot, command) in net.UnportedCommands)
                log($"net-listen: refused slot {slot}: {command}");
            foreach (var (slot, reason) in net.DropLog)
                log($"net-listen: dropped slot {slot}: {reason}");
            for (int slot = 0; slot < ep.Clients.Length; ++slot)
                if (net.Transport.IsRemote(slot))
                    log($"net-listen: slot {slot}: state {ep.Clients[slot].State}, {net.Transport.SnapshotsSent(slot)} snapshots sent ({net.Transport.RawBytes(slot)} raw bytes, {net.Transport.SnapshotsHeldBack(slot)} held back); {net.Transport.Breakdown(slot)}");
            foreach (var fault in net.Faults)
                log($"net-listen: fault slot {fault.Slot} in {fault.Where}: {fault.Text}");
        }
        if (scripted is { Count: > 0 } || server.SessionEnded)
        {
            // D1 lifecycle run: the host restarted, changed level or quit on purpose, so "the local player plays" and the prediction samples do not describe it
            log("listen loop: lifecycle run (--script-after): the playing regression asserts are skipped");
            return;
        }
        var failures = new List<string>();
        if (f.SessionState != 0 || f.GroundEntityNum != 0x3fe || f.SpawnCount < 2)
            failures.Add($"the player is not playing on the map (state {f.SessionState}, ground {f.GroundEntityNum:x}, spawns {f.SpawnCount})");
        if (commandMismatches != 0 || !cgMonotonic)
            failures.Add($"client clock: {commandMismatches} usercmds not at cg.time, cg.time monotonic {cgMonotonic}");
        if (samples < 100 || maxError >= 0.01f)
            failures.Add($"prediction: {samples} samples, max error {maxError}");
        if (listen.LastSnapshot is not { } s || BitConverter.ToInt32(s.PlayerState, GL.playerState_s.stats) <= 0)
            failures.Add("the snapshot player state carries no health");
        if (failures.Count > 0)
            throw new InvalidOperationException("listen loop regression failed: " + string.Join("; ", failures));
        log("listen loop regression passed");
    }

    /// <summary>
    /// D1: the headless host's `--script-after=&lt;tick&gt;:&lt;console command&gt;` triggers (a tick is one 60 Hz client frame of the listen loop, as --frames). The
    /// command is the host console's: `fast_restart` (SV_MapRestart fast: SD / DEM round switch), `map_restart` (the full restart: a new serverId, SV_SpawnServer of
    /// the same level), `killserver` / `quit` (Com_Shutdown "EXE_SERVERKILLED" -> SV_FinalMessage twice), `map &lt;level&gt;` (the map rotation: the level's zones load,
    /// SV_SpawnServer starts it on the same game, the remote clients get the new gamestate and reload), `cmd ...` / any other console line is passed through.
    /// </summary>
    static void RunScriptedHostCommands(T6ServerGame game, T6ListenServer server, IReadOnlyList<(int Tick, string Command, bool AfterJoin)> scripted, int tick, int joinTick,
        Action<string>? console, Action<string>? loadLevel, Action<string> log)
    {
        foreach (var (at, command, afterJoin) in scripted)
        {
            // --script-after: the host loop's tick; --script-after-join: ticks since the first remote client entered the world (joinTick, -1 until it did)
            if (afterJoin ? joinTick < 0 || tick - joinTick != at : at != tick)
                continue;
            string line = command.Trim();
            string verb = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();
            log($"net-script: tick {tick}: '{line}' (server id {game.ServerId}, {game.svs_time} ms)");
            if (verb == "quit")
                line = "killserver";                                   // Com_Quit_f with a running server is the host-migration arm (0068dc52, not ported): quit = killserver here
            if (verb is "map" or "devmap" or "map_rotate")
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || loadLevel is null)
                    throw new InvalidOperationException($"--script-after '{line}': a map change needs a level name and the headless host's level loader");
                server.RequestMapChange(parts[1], loadLevel);
            }
            else if (console is not null)
                console(line);
            else
                throw new InvalidOperationException($"--script-after '{line}': the host has no console");
        }
    }

    static void AnswerMenu(T6ServerGame game, T6ClientConnection listen, Action<string>? console, string menu, string response)
    {
        if (console is null)
        {
            game.SendMenuResponse(listen.LocalClient, menu, response);
            return;
        }
        int index = game.MenuIndex(menu);
        console($"cmd mr {game.ServerId} {index} {response}");
    }

    // The scripted input by ticks of play: walk forward; a jump, a crouch tap, a prone toggle and a stand tap.
    internal static T6InputSample ListenInput(int k) => new(
        MoveForward: 1f, MoveRight: 0f, LookPitchDown: 0f, LookYawLeft: k is >= 120 and < 180 ? 0.5f : 0f, Sprint: false,
        JumpPressed: k == 60, JumpHeld: k is >= 60 and < 64,
        StanceHeld: k is 200 or 400, StancePressed: k is 200 or 400, StanceReleased: k is 201 or 401,
        TogglePronePressed: k == 300);

    /// <summary>Frames of play before the prediction error is sampled (the spawn teleport and the first jump settle).</summary>
    const int PredictionSettleFrames = 10;
    static int playingFrames, predictionSamples;
    static float maxPredictionError;
    static ServerSnapshot? lastSnapshot;

    /// <summary>
    /// The scripted input of the regression run, by frames of play: walk, a jump, a crouch, a prone, a stand again, walk. The usercmd button
    /// bits are the client's (T6ButtonBits: Jump bit 21, Crouch bit 22, Prone bit 23).
    /// </summary>
    static uint ScriptedButtons(int frame) => frame switch
    {
        >= 20 and < 24 => T6ButtonBits.Jump,
        >= 45 and < 75 => T6ButtonBits.Crouch,
        >= 75 and < 110 => T6ButtonBits.Prone,
        _ => 0,
    };

    /// <summary>
    /// The regression asserts of `--regress-spawn` after the real frames: the gametype script spawned the player (playing, on the map's ground,
    /// spawned twice: the connect spectator and the script spawn), the prediction agreed with the server over the whole scripted input (error
    /// below 0.01 units, at least 100 samples) and the last snapshot carries the HUD's inputs (health from the player state, the team scores of
    /// the match state equal to the game's).
    /// </summary>
    /// <summary>
    /// The map sweep's host acceptance (`--sweep`): a bot match on any map, where the host fights and dies like everyone else. The
    /// script spawned the host at least once after its connect spawn and it played; the match advanced. Unlike
    /// <see cref="VerifyScriptSpawn"/> it does not ask the host to be alive at the last frame, nor for the exact prediction of an
    /// undisturbed walk (a hit pushes the player between two snapshots).
    /// </summary>
    public static void VerifySweepHost(T6ServerGame game, int slot, Action<string> log)
    {
        T6ServerGame.PlayerFacts f = game.Facts(slot);
        log($"sweep host: sessionState {f.SessionState}, spawn count {f.SpawnCount}, playing frames {playingFrames}, level.time {game.level_time}, team scores {game.TeamScore(1)}/{game.TeamScore(2)}");
        var failures = new List<string>();
        if (f.SpawnCount < 2) failures.Add($"spawn count {f.SpawnCount}: the script never spawned the host after the connect spawn");
        if (playingFrames < 100) failures.Add($"only {playingFrames} frames of play for the host");
        if (failures.Count > 0)
            throw new InvalidOperationException("sweep host acceptance failed: " + string.Join("; ", failures));
        log("sweep host acceptance passed (the script spawned the host and it played)");
    }

    public static void VerifyScriptSpawn(T6ServerGame game, int slot, Action<string> log)
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        T6ServerGame.PlayerFacts f = game.Facts(slot);
        log($"script spawn: sessionState {f.SessionState}, origin {f.Origin}, ground {f.GroundEntityNum:x}, spawn count {f.SpawnCount}, playing frames {playingFrames}");
        Check(f.SessionState == 0, $"the script did not spawn the player: sessionState {f.SessionState}");
        Check(f.SpawnCount >= 2, $"spawn count {f.SpawnCount}, expected the script spawn after the connect spawn");
        Check(f.GroundEntityNum == 0x3fe, $"ground {f.GroundEntityNum:x}: the player is not standing on the world");
        Check(playingFrames >= 100, $"only {playingFrames} frames of play");
        log($"prediction over the scripted input: {predictionSamples} samples, max error {maxPredictionError}");
        Check(predictionSamples >= 100, $"{predictionSamples} prediction samples");
        Check(maxPredictionError < 0.01f, $"prediction error {maxPredictionError} over the scripted jump / crouch / prone input");
        Check(game.EntityTraceGuardHolds(slot), "linked temp-box entity collision dispatch failed");
        Check(game.PhysCollmapDispatchGuardHolds(slot), "real zone DObj physics collision dispatch failed");
        if (lastSnapshot is { } s)
        {
            int health = BitConverter.ToInt32(s.PlayerState, GL.playerState_s.stats);
            log($"HUD feed: health {health}");
            Check(health > 0, $"the snapshot player state carries health {health}");
            for (int i = 0; i < 9; ++i)
            {
                int inSnapshot = BitConverter.ToInt32(s.MatchState, GL.MatchState.unarchivedState + i * 4);
                Check(inSnapshot == game.TeamScore(i), $"team {i} score {inSnapshot} in the snapshot, {game.TeamScore(i)} in the game");
            }
        }
        else
            Check(false, "no snapshot reached the client");
        if (failures.Count > 0)
            throw new InvalidOperationException("script spawn regression failed: " + string.Join("; ", failures));
        log("script spawn regression passed");
    }

    /// <summary>
    /// The builtins other lanes have not landed yet that the script-driven spawn calls (TEST DOUBLE: each pushes undefined while
    /// unregistered; NoOpBuiltins skips any that has landed, so this list shrinks by itself). Functions then methods.
    /// </summary>
    public static readonly uint[] PendingFunctions = [];
    public static readonly uint[] PendingMethods =
    [
        0x00821330, 0x008296f0, 0x008293b0, 0x00829480, 0x008546c0, 0x00534860, 0x00845010, 0x00822cb0, 0x00829990, 0x0041dd60, 0x006c1a30,
    ];

    /// <summary>The rig's client messages so far (the gamestate, reliable commands and snapshots in arrival order).</summary>
    public static readonly List<LoopbackSnapshotTransport.Message> Received = [];
    /// <summary>The predicted-movement client fed by the transport (null with the fake Pmove).</summary>
    public static T6PredictionClient? Predictor;
    /// <summary>The rig's client walks forward (forwardmove 127) in every command.</summary>
    public static bool Walk = true;

    /// <summary>Moves the loopback queue into <see cref="Received"/>; returns the snapshots among the new messages.</summary>
    static IEnumerable<ServerSnapshot> Pump(int slot)
    {
        var snapshots = new List<ServerSnapshot>();
        while (Loopback.TryReceive(slot, out LoopbackSnapshotTransport.Message? m))
        {
            Received.Add(m!);
            if (m is LoopbackSnapshotTransport.Snapshot s)
                snapshots.Add(s.Value);
        }
        return snapshots;
    }

    /// <summary>The predicted-movement client agrees with the server: after the last snapshot its replayed state is the server's.</summary>
    static void VerifyPrediction(T6ServerGame game, int slot, Action<bool, string> check, Action<string> log)
    {
        if (Predictor is null)
            return;
        check(Predictor.ServerState is not null && Predictor.Predicted is not null, "the predictor received no snapshot");
        if (Predictor.Predicted is null)
            return;
        var server = game.PlayerOrigin(slot);
        log($"prediction: server {server}, predicted {Predictor.Predicted.Origin}, error {Predictor.PredictionError}, pending {Predictor.PendingCommands}");
        check(Predictor.PredictionError.Length() < 0.01f, $"prediction error {Predictor.PredictionError}");
        check(Predictor.PendingCommands == 1, $"{Predictor.PendingCommands} commands pending, expected the 1 the one-frame latency leaves");
        // The newest command ran on the server too (the snapshot lags one frame): the predicted state is the server's.
        check((Predictor.Predicted.Origin - server).Length() < 0.01f, $"predicted origin {Predictor.Predicted.Origin} != server {server}");
        check(Predictor.ServerState!.CommandTime < Predictor.Predicted.CommandTime, "the predicted state is not ahead of the server's snapshot");
    }
}

internal sealed partial class T6ServerGame
{
    // Headless diagnostic only: observes the actual events consumed by ClientEvents.
    internal Action<int, int, int>? FireEventDiagnostic;
    internal Action<int, Vector3, Vector3, T6Trace>? BulletTraceDiagnostic;
    internal bool MatchEndedDvar() => DvarBoolOrFalse("g_gameEnded");

    internal bool IsCombatDeath(int slot)
    {
        uint client = T6GameMemory.Client(slot), ent = T6GameMemory.Ent(slot);
        return mem.I32(client + GL.playerState_s.pm_type) is 10 or 11
            && mem.I32(client + GL.playerState_s.stats) <= 0 && mem.I32(ent + GE.health) <= 0;
    }

    internal string DescribeFireEvent(int slot, int ev, int count)
    {
        uint ent = T6GameMemory.Ent(slot);
        T6PlayerState ps = LoadPlayerState(ent);
        int target = slot == 0 ? 1 : 0;
        Vector3 eye = BotEye(ent), targetEye = BotEye(T6GameMemory.Ent(target));
        T6Trace sight = GTraceWorld.HandlerTrace(eye, Vector3.Zero, Vector3.Zero, targetEye, slot, 0x2806833);
        return $"fire event: t={level_time} slot={slot} event=0x{ev:x} shotCount={count} weapon='{T6BgWeaponsAttach.GetWeaponName(WeaponDefs, ps.WeaponData)}' state={ps.Weaponstate} time={ps.WeaponTime} clip={T6BgWeaponsAmmo.GetAmmoInClip(WeaponDefs, ps, ps.WeaponData)} reserve={T6BgWeaponsAmmo.GetAmmoNotInClip(WeaponDefs, ps, ps.WeaponData)} referencePlayer={target} range={Vector3.Distance(eye, targetEye):F2} eyeTraceFraction={sight.Fraction:F4} hit={sight.HitType}/{sight.HitId} solid={sight.StartSolid}";
    }

    // Harness setup: find a standing hull on the actual map floor with clear eye sight
    // near the bot, then apply the recovered TeleportPlayer transition (g_misc_mp.cpp,
    // 005a62e0). This changes only the HUMAN; no bot state or health is manufactured.
    public bool PlaceCombatProbeHuman(int botSlot, out Vector3 placed)
    {
        placed = default;
        uint botEnt = T6GameMemory.Ent(botSlot), botClient = mem.U32(botEnt + GE.client);
        Vector3 botOrigin = PlayerOrigin(botSlot);
        float yaw = mem.F32(botClient + GL.playerState_s.viewangles + 4);
        Vector3 mins = new(-PlayerCollision.HalfWidth, -PlayerCollision.HalfWidth, 0f);
        Vector3 maxs = new(PlayerCollision.HalfWidth, PlayerCollision.HalfWidth, PlayerCollision.StandingHeight);
        foreach (float radius in new[] { 192f, 128f, 256f })
        foreach (float offset in new[] { 0f, 45f, -45f, 90f, -90f, 180f })
        {
            float angle = (yaw + offset) * MathF.PI / 180f;
            Vector3 xy = botOrigin + new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f) * radius;
            Vector3 top = xy + Vector3.UnitZ * 96f, bottom = xy - Vector3.UnitZ * 128f;
            T6Trace ground = GTraceWorld.HandlerTrace(top, mins, maxs, bottom, 0, 0x2806833);
            if (ground.StartSolid || ground.AllSolid || ground.Fraction >= 1f || ground.Normal.Z < 0.7f) continue;
            Vector3 origin = Vector3.Lerp(top, bottom, ground.Fraction);
            // TeleportPlayer raises the human one unit from the landing plane.
            Vector3 destination = origin + Vector3.UnitZ;
            T6Trace hull = GTraceWorld.HandlerTrace(destination, mins, maxs, destination, 0, 0x2806833);
            if (hull.StartSolid || hull.AllSolid) continue;
            Vector3 eye = destination + Vector3.UnitZ * 60f;
            T6Trace sight = GTraceWorld.HandlerTrace(BotEye(botEnt), Vector3.Zero, Vector3.Zero, eye, botSlot, 0x2806833);
            if (sight.StartSolid || sight.Fraction < 1f) continue;
            uint human = T6GameMemory.Ent(0), client = mem.U32(human + GE.client);
            bool linked = mem.U8(human + GE.r_linked) != 0;
            SV_UnlinkEntity(human);
            BotWriteVector(client + GL.playerState_s.origin, destination);
            mem.U32(client + GL.playerState_s.eFlags) ^= 2;
            SetClientViewAngle(human, 0f, yaw + offset + 180f, 0f);
            if (mem.U32(human + GL.gentity_t.tagInfo) == 0) mem.F32(human + GE.r_currentAngles) = 0f;
            BG_PlayerStateToEntityState(client, human, 1, 1);
            BotWriteVector(human + GE.r_currentOrigin, destination);
            if (linked) SV_LinkEntity(human);
            placed = destination;
            return true;
        }
        return false;
    }

    public (bool LookAt, float AimError) ObserveCombatProbeBot(int slot)
    {
        uint ent = T6GameMemory.Ent(slot), client = mem.U32(ent + GE.client);
        uint record = LevelU32(GL.level_locals_t.bots) + (uint)slot * 0x510;
        Vector3 toHuman = BotEye(T6GameMemory.Ent(0)) - BotEye(ent);
        float pitch = mem.F32(client + GL.playerState_s.viewangles) * MathF.PI / 180f;
        float yaw = mem.F32(client + GL.playerState_s.viewangles + 4) * MathF.PI / 180f;
        Vector3 forward = new(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch));
        float error = toHuman.LengthSquared() > 0f ? MathF.Acos(Math.Clamp(Vector3.Dot(forward, Vector3.Normalize(toHuman)), -1f, 1f)) * 180f / MathF.PI : 0f;
        return ((mem.U16(record + BotRecordButtons) & BotLookAtFlag) != 0, error);
    }

    // Observer only: no commands, script calls, targeting writes or placement. The fov=0
    // hemisphere is explicitly a probe, not the FindThreats argument supplied by GSC.
    // Bot_SightCheck 0056faa0 first uses mask 0x810001 with BOTH entities ignored;
    // the current port instead always performs the locational 0x280e823 trace.
    // The point result below is not a claim to reproduce the complete source target-table branch.
    internal (int Eligible, int Facing, int Visible, int PointClear, bool LookAt, float Nearest, string Detail)
        ObserveNaturalBotPerception(int slot)
    {
        uint ent = T6GameMemory.Ent(slot), client = mem.U32(ent + GE.client);
        uint record = BotRecordOfClient(slot);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        float pitch = mem.F32(client + GL.playerState_s.viewangles) * MathF.PI / 180f;
        float yaw = mem.F32(client + GL.playerState_s.viewangles + 4) * MathF.PI / 180f;
        Vector3 forward = new(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch));
        Vector3 origin = BotVector(ent + GE.r_currentOrigin), start = BotEye(ent);
        bool lookAt = (mem.U16(record + BotRecordButtons) & BotLookAtFlag) != 0;
        int eligible = 0, facing = 0, visible = 0, pointClear = 0;
        float nearest = float.PositiveInfinity;
        var details = new List<string>();
        int routeLength = mem.I16(record + 0x438), routeIndex = mem.U16(record + 0x440);
        string route = "none";
        if (routeIndex < routeLength)
        {
            Vector3 next = BotVector(record + 0xb8 + (uint)(routeIndex * 0x1c));
            Vector3 direction = next - origin;
            float wantedPitch = -MathF.Atan2(direction.Z, MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y)) * (180f / MathF.PI);
            route = $"{routeIndex}/{routeLength},next={next},origin={origin},direction={direction},pitch={wantedPitch:F2}";
        }
        details.Add($"steering desired={BotVector(record + 0x98)} averagePitchYaw={mem.F32(record + 0xa0):F2}/{mem.F32(record + 0xa4):F2} basePitchYaw={mem.F32(record + 0xa8):F2}/{mem.F32(record + 0xac):F2} deltaPitchYaw={mem.F32(client + GL.playerState_s.delta_angles):F2}/{mem.F32(client + GL.playerState_s.delta_angles + 4):F2} commandPitchYaw={svs_clients[slot].lastCmd.AnglesPitch}/{svs_clients[slot].lastCmd.AnglesYaw} kick={BotVector(record + 0x4f4)} route={route}");
        for (int other = 0; other < level_maxclients; ++other)
        {
            if (other == slot || svs_clients[other].state == 0) continue;
            uint enemy = T6GameMemory.Ent(other), ec = mem.U32(enemy + GE.client);
            int enemyTeam = ec == 0 ? -1 : mem.I32(ec + GC.sess_cs + GL.clientState_s.team);
            string reason = svs_clients[other].state != CS_ACTIVE ? "not-active" :
                mem.I32(enemy + GE.health) <= 0 ? "dead" : mem.U8(enemy + GE.r_inuse) == 0 ? "not-inuse" :
                mem.U8(enemy + GL.gentity_t.takedamage) == 0 ? "not-damageable" :
                mem.U32(enemy + GL.gentity_t.actor) != 0 ? "actor" : (mem.U32(enemy + GE.flags) & 0x20) != 0 ? "flag20" :
                mem.U16(enemy + GL.gentity_t.classname) == scr_const["trigger_damage"] ? "trigger-damage" :
                ec == 0 ? "no-client" : enemyTeam == TEAM_SPECTATOR ? "spectator" :
                team != 0 && enemyTeam == team ? "same-team" : "eligible";
            if (reason != "eligible")
            {
                details.Add($"target={other} team={enemyTeam} reject={reason}");
                continue;
            }
            ++eligible;
            Vector3 direction = BotVector(enemy + GE.r_currentOrigin) - origin;
            float distanceSquared = direction.LengthSquared(), distance = MathF.Sqrt(distanceSquared);
            nearest = Math.Min(nearest, distance);
            float horizontal = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            float dot = (direction.X * forward.X + direction.Y * forward.Y) / (horizontal > 0f ? horizontal : 1f);
            bool front = dot > (distanceSquared < 3025f ? -1f : 0f);
            if (front) ++facing;
            Vector3 end = BotEye(enemy), delta = end - start;
            float aimError = delta.LengthSquared() > 0f ? MathF.Acos(Math.Clamp(Vector3.Dot(forward, Vector3.Normalize(delta)), -1f, 1f)) * 180f / MathF.PI : 0f;
            float smoke = SV_FX_GetVisibility(start, end);
            string port = "smoke-blocked", point = "smoke-blocked";
            if (smoke >= 0.2f)
            {
                // Catch only these additional diagnostic queries. Production bot/script exceptions
                // still propagate from RealFrame; an unavailable comparison is never counted clear.
                try
                {
                    T6Trace trace = G_LocationalTrace(start, end, mem.I32(ent + GE.s_number), 0x280e823, priorityMap: true);
                    bool clear = trace.Fraction >= 1f || trace.HitId == mem.I32(enemy + GE.s_number);
                    if (clear) ++visible;
                    port = $"{clear}:fraction={trace.Fraction:F5},hit={trace.HitType}/{trace.HitId},startSolid={trace.StartSolid}";
                }
                catch (GscTrapException ex) { port = "unavailable:" + ex.Message; }
                try
                {
                    int hit = 0;
                    bool clear = SV_SightTracePoint(ref hit, new float[] { start.X, start.Y, start.Z },
                        new float[] { end.X, end.Y, end.Z }, new SightContext(0x810001, slot, other));
                    if (clear) ++pointClear;
                    point = $"{clear}:hit={hit}";
                }
                catch (GscTrapException ex) { point = "unavailable:" + ex.Message; }
            }
            details.Add($"target={other} team={enemyTeam} testClient={svs_clients[other].bIsTestClient} distance={distance:F2} dot={dot:F4} frontProbe={front} aimError={aimError:F2} smoke={smoke:F2} portSight={port} pointMask810001={point}");
        }
        return (eligible, facing, visible, pointClear, lookAt, nearest,
            $"natural perception: t={level_time} bot={slot} team={team} view={mem.F32(client + GL.playerState_s.viewangles):F2}/{mem.F32(client + GL.playerState_s.viewangles + 4):F2} buttons=0x{mem.U16(record + BotRecordButtons):x} lookAt={lookAt} lookTarget={BotVector(record + BotLookAt)}; " + string.Join("; ", details));
    }

    /// <summary>sess.connected of a slot (diagnostics for the rig).</summary>
    public int ClientConnectedState(int slot) => mem.I32(T6GameMemory.Client(slot) + GC.sess_connected);

    public System.Numerics.Vector3 PlayerOrigin(int slot)
    {
        uint c = T6GameMemory.Client(slot) + GL.playerState_s.origin;
        return new(mem.F32(c), mem.F32(c + 4), mem.F32(c + 8));
    }

    /// <summary>TEST DOUBLE for the script's self.sessionstate = "playing" before spawn().</summary>
    public void TestDoubleSessionPlaying(int slot) => mem.I32(T6GameMemory.Client(slot) + GC.sess) = SESS_STATE_PLAYING;

    /// <summary>TEST DOUBLE for the script's self.sessionstate = "spectator" (the client is already connected and spawned).</summary>
    public void TestDoubleSessionSpectator(int slot) => mem.I32(T6GameMemory.Client(slot) + GC.sess) = SESS_STATE_SPECTATOR;

    /// <summary>TEST DOUBLE: the spectator is marked as following, then StopFollowing runs; returns the distance from the view origin to the camera.</summary>
    internal float TestStopFollowing(int slot)
    {
        uint c = T6GameMemory.Client(slot);
        mem.U32(c + GL.playerState_s.otherFlags) |= OtherFlagFollowing;
        System.Numerics.Vector3 eye = G_GetPlayerViewOrigin(c);
        StopFollowing(T6GameMemory.Ent(slot));
        return System.Numerics.Vector3.Distance(eye, PlayerOrigin(slot));
    }

    public void TestDoubleSessionIntermission(int slot) => mem.I32(T6GameMemory.Client(slot) + GC.sess) = 3;

    internal readonly record struct SpectatorFacts(int PmType, int Speed, bool Linked, byte SvFlags, uint Contents, uint OtherFlags, int SpectatorClient);

    internal SpectatorFacts SpectatorFactsOf(int slot)
    {
        uint c = T6GameMemory.Client(slot), e = T6GameMemory.Ent(slot);
        return new(mem.I32(c + GL.playerState_s.pm_type), mem.I32(c + GL.playerState_s.speed), mem.U8(e + GE.r_linked) != 0, mem.U8(e + GE.r_svFlags),
            mem.U32(e + GE.r_contents), mem.U32(c + GL.playerState_s.otherFlags), mem.I32(CF(c, GL.gclient_t.spectatorClient)));
    }

    /// <summary>TEST DOUBLE: svs.time and level.time advance together (SV_RunFrame / G_RunFrame are not run).</summary>
    public void TestDoubleAdvanceLevelTime(int ms)
    {
        svs_time += ms;
        level_time = svs_time;
    }

    internal readonly record struct PlayerFacts(int Connected, int SessionState, int PsClientNum, int EntityNumber,
        int SpawnCount, System.Numerics.Vector3 Origin, System.Numerics.Vector3 EntityOrigin, int CommandTime, int Rank, bool Inuse,
        int GroundEntityNum, uint PmFlags, System.Numerics.Vector3 Velocity);

    /// <summary>TEST DOUBLE: a real linked temp-box model blocks traces, while pass-entity and clear-segment filters hold.</summary>
    internal bool EntityTraceGuardHolds(int slot)
    {
        if (!worldSectorsMapped_) return true;
        uint player = T6GameMemory.Ent(slot), e = G_Spawn();
        int number = mem.I32(e + GE.s_number);
        float[] o = ReadVec(player + GE.r_currentOrigin);
        WriteVec(e + GE.r_currentOrigin, [o[0] + 40f, o[1], o[2]]);
        WriteVec(e + GE.r_mins, [-10f, -10f, 0f]);
        WriteVec(e + GE.r_maxs, [10f, 10f, 70f]);
        mem.U32(e + GE.r_contents) = 0x2000000;
        SV_LinkEntity(e);
        System.Numerics.Vector3 mins = new(-15, -15, 0), maxs = new(15, 15, 70);
        T6Trace Probe(System.Numerics.Vector3 from, System.Numerics.Vector3 to, int pass)
        {
            T6Trace trace = T6Trace.Clear;
            SV_TraceCapsuleEntities(from, mins, maxs, to, pass, 0x2818011, ref trace);
            return trace;
        }
        bool ok;
        try
        {
            T6Trace hit = Probe(new(o[0], o[1], o[2]), new(o[0] + 80f, o[1], o[2]), slot);
            ok = hit.Fraction < 1f && hit.HitId == number && hit.HitType == T6TraceHitType.Entity;
            System.Numerics.Vector3 far = new(o[0] + 60f, o[1], o[2]), farTo = new(o[0] + 100f, o[1], o[2]);
            ok &= Probe(far, farTo, number).Fraction == 1f;
            hit = Probe(far, farTo, slot);
            ok &= hit.Fraction < 1f && hit.HitId == number;
            ok &= Probe(new(o[0] + 200f, o[1], o[2]), new(o[0] + 300f, o[1], o[2]), slot).Fraction == 1f;
        }
        finally { G_FreeEntity(e); }
        return ok;
    }

    internal System.Numerics.Vector3 PlayerVelocity(int slot)
    {
        uint c = T6GameMemory.Client(slot) + GL.playerState_s.velocity;
        return new(mem.F32(c), mem.F32(c + 4), mem.F32(c + 8));
    }

    /// <summary>The origin of the first in-use entity whose classname starts with <paramref name="prefix"/> (the flow rig's spawn point).</summary>
    internal float[]? FindEntityOrigin(string prefix)
    {
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint e = T6GameMemory.Ent(i);
            ushort cn = mem.U16(e + GE.classname);
            if (mem.U8(e + GE.r_inuse) != 0 && cn != 0 && S(sl.SL_ConvertToString(cn)).StartsWith(prefix, StringComparison.Ordinal))
                return ReadVec(e + GE.r_currentOrigin);
        }
        return null;
    }

    internal PlayerFacts Facts(int slot)
    {
        uint c = T6GameMemory.Client(slot), e = T6GameMemory.Ent(slot);
        return new PlayerFacts(mem.I32(c + GC.sess_connected), mem.I32(c + GC.sess), mem.I32(c + GL.playerState_s.clientNum),
            mem.I32(e + GE.s_number), mem.I32(c + GL.playerState_s.stats + 12), PlayerOrigin(slot),
            new(mem.F32(e + GE.r_currentOrigin), mem.F32(e + GE.r_currentOrigin + 4), mem.F32(e + GE.r_currentOrigin + 8)),
            mem.I32(c + GL.playerState_s.commandTime), mem.I32(c + CsScore + GL.score_s.place), mem.U8(e + GE.r_inuse) != 0,
            mem.I32(c + GL.playerState_s.groundEntityNum), mem.U32(c + GL.playerState_s.pm_flags), PlayerVelocity(slot));
    }

    internal readonly record struct ScriptBotFacts(int Team, int Health, string Weapon, int SpawnCount, System.Numerics.Vector3 Origin, int GroundEntityNum);

    /// <summary>The slot's team (clientState.team), health (ps.stats[0]), current weapon name and spawn count (stats[3]).</summary>
    internal ScriptBotFacts BotPlayFacts(int slot)
    {
        uint c = T6GameMemory.Client(slot);
        return new(mem.I32(c + (uint)GCH.ClientStateTeam), mem.I32(c + GL.playerState_s.stats), T6BgWeaponsAttach.GetWeaponName(WeaponDefs, mem.U32(c + GL.playerState_s.weapon)),
            mem.I32(c + GL.playerState_s.stats + 12), PlayerOrigin(slot), mem.I32(c + GL.playerState_s.groundEntityNum));
    }

    /// <summary>
    /// The item references of the slot's primary (loadout slot 0) and secondary (slot 10) weapons in its classes 0..9, read from the client's own
    /// CAC root (the one botsetdefaultclass / botclassadditem wrote), the way getloadoutweapon (008546c0) reads them.
    /// </summary>
    internal string[] BotLoadoutWeaponRefs(int slot)
    {
        uint ent = T6GameMemory.Ent(slot);
        var refs = new List<string>();
        T6.Content.LuiCod.BgUnlockables items = T6.Content.LuiCod.LuiCodEngine.Current.Unlockables;
        for (int cls = 0; cls < ClientCacInputs.ClassCount; ++cls)
        {
            BgCacRoot root = SV_GetClassLoadoutRoot(ent, cls);
            foreach (int loadoutSlot in new[] { 0, 10 })
            {
                int item = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, loadoutSlot);
                if (item == -1 || items.BG_UnlockablesGetColStringForItemIndex(item, 4) is not { } reference)
                    continue;
                int end = Array.IndexOf(reference, (byte)0);
                string text = System.Text.Encoding.Latin1.GetString(reference, 0, end < 0 ? reference.Length : end);
                if (text.Length != 0 && !refs.Contains(text))
                    refs.Add(text);
            }
        }
        return [.. refs];
    }

    public int PlayerCommandTime(int slot) => mem.I32(T6GameMemory.Client(slot) + GL.playerState_s.commandTime);
}
