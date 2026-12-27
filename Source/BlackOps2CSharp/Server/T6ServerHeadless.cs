using System.Diagnostics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary>
/// The headless server boot (no renderer, no Ferrite session): the retail client boot (LuiCodHost.ComInit, the front
/// end), the retail `map &lt;level&gt;` command through the client's transition up to Com_LoadLevelFastFiles, the level's
/// zones, then SV_SpawnServer's server half (G_InitGame with the gametype's scripts) and N server frames. Everything
/// the server prints, every PortOmitted subsystem and the first trap go to the transcript.
///   BlackOps2CSharpTests server &lt;install&gt; [map] [--frames N] [--transcript FILE] [--standin DIR]
/// `--census` lists the classnames of the map's entities with what G_CallSpawn does with each; `--sweep` applies the map sweep's
/// host acceptance; `--steam-owns-dlc` gives the host a Steam client that owns every DLC (a test double, see DlcOwnerSteamUser).
/// </summary>
public static class T6ServerHeadless
{
    public static int Run(string[] args)
    {
        var positional = new List<string>();
        int frames = 20;
        string? transcriptPath = null;
        string? standin = null;
        bool census = false, sweep = false, steamOwnsDlc = false;
        int scriptBots = 0;
        int scriptBotFriends = 0;
        float? fullMatchMinutes = null;
        bool listenLoop = false, regressSpawn = false, fakeClient = false, realFrames = false, scriptsOff = false, collision = false, addBot = false;
        var stubs = new List<uint>();
        var methodStubs = new List<uint>();
        string? needsCalls = null, needsOut = null;
        string? gametype = null;
        int? netListenPort = null;
        bool netAny = false, framesGiven = false;
        var scriptAfter = new List<(int Tick, string Command, bool AfterJoin)>();
        float? timeLimitMinutes = null;
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i].StartsWith("--gametype=", StringComparison.Ordinal))
                gametype = args[i]["--gametype=".Length..];
            else if (args[i].StartsWith("--time-limit=", StringComparison.Ordinal))
            {
                // D1: the ordinary `gametype_setting timeLimit <minutes>` before `map` (the match ends by itself: intermission, exitlevel, EXE_MATCHENDED)
                timeLimitMinutes = float.Parse(args[i]["--time-limit=".Length..], System.Globalization.CultureInfo.InvariantCulture);
                if (!float.IsFinite(timeLimitMinutes.Value) || timeLimitMinutes <= 0f)
                    throw new ArgumentException("--time-limit requires a positive finite time in minutes");
            }
            else if (args[i] == "--frames" && i + 1 < args.Length)
            {
                frames = int.Parse(args[++i]);
                framesGiven = true;
            }
            else if (args[i].StartsWith("--net-listen=", StringComparison.Ordinal))
            {
                // Task A6: the listen host also serves REMOTE clients over UDP (port 0 = any free port; the bound port is printed). Runs the
                // listen loop (scripted local client, pending builtins stubbed) paced to the wall clock for --frames N 60 Hz client frames (default 3600).
                netListenPort = int.Parse(args[i]["--net-listen=".Length..], System.Globalization.CultureInfo.InvariantCulture);
                if (!listenLoop)
                {
                    listenLoop = true;
                    stubs.AddRange(T6ServerFlowRig.PendingFunctions);
                    methodStubs.AddRange(T6ServerFlowRig.PendingMethods);
                }
            }
            else if (args[i].StartsWith("--script-after=", StringComparison.Ordinal) || args[i].StartsWith("--script-after-join=", StringComparison.Ordinal))
            {
                // D1: a host console command at a listen-loop tick (60 Hz client frames, like --frames): --script-after=600:fast_restart,
                // --script-after=900:map_restart, --script-after=1200:map mp_nuketown_2020, --script-after=1500:killserver (quit is killserver). The
                // -join form counts ticks from the moment the first REMOTE client entered the world (--script-after-join=1800:fast_restart: 30 s after it
                // joined), which does not depend on how long the other process took to boot. Repeatable; needs --net-listen. The playing regression
                // asserts of the listen loop are skipped for such a run.
                bool afterJoin = args[i].StartsWith("--script-after-join=", StringComparison.Ordinal);
                string spec = args[i][(afterJoin ? "--script-after-join=".Length : "--script-after=".Length)..];
                int colon = spec.IndexOf(':');
                if (colon <= 0 || colon == spec.Length - 1 || !int.TryParse(spec[..colon], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int tick))
                    throw new ArgumentException($"--script-after[-join] expects <tick>:<console command>, got '{spec}'");
                scriptAfter.Add((tick, spec[(colon + 1)..], afterJoin));
            }
            else if (args[i] == "--net-any")
                netAny = true;                              // bind the UDP socket to every interface instead of loopback
            else if (args[i] == "--transcript" && i + 1 < args.Length)
                transcriptPath = args[++i];
            else if (args[i] == "--census")
                census = true;
            else if (args[i] == "--steam-owns-dlc")
                steamOwnsDlc = true;                        // TEST DOUBLE: the Steam client answers "owned and installed" for every DLC app
            else if (args[i] == "--sweep")
                sweep = true;                               // the map sweep's host acceptance (T6MapSweep) instead of --regress-spawn's
            else if (args[i] == "--collision")
                collision = true;
            else if (args[i] == "--regress-spawn")
            {
                // The CI-able regression: the full script-driven spawn flow with the pending builtins stubbed, asserting the player plays.
                regressSpawn = fakeClient = realFrames = true;
                T6ServerFlowRig.ScriptSpawn = true;
                stubs.AddRange(T6ServerFlowRig.PendingFunctions);
                methodStubs.AddRange(T6ServerFlowRig.PendingMethods);
                frames = Math.Max(frames, 700);
            }
            else if (args[i] == "--listen-loop")
            {
                // The listen-server loop regression (T6ListenServer): scripted input, the pending builtins stubbed.
                listenLoop = true;
                stubs.AddRange(T6ServerFlowRig.PendingFunctions);
                methodStubs.AddRange(T6ServerFlowRig.PendingMethods);
            }
            else if (args[i] == "--script-spawn")
                T6ServerFlowRig.ScriptSpawn = true;
            else if (args[i] == "--scope-profile")
                T6Profile.Sink = new T6ProfileAllocSink();   // DIAGNOSTIC: time and allocation per named scope, printed at the end
            else if (args[i] == "--real-frames")
                realFrames = true;
            else if (args[i] == "--compare-transports")
                T6ServerFlowRig.CompareTransports = true;       // G1b: record loopback vs retail wire bytes, per-snapshot equality (needs --fake-client)
            else if (args[i].StartsWith("--net-condition=", StringComparison.Ordinal))
                T6ServerFlowRig.NetCondition = SerializingLoopbackTransport.ParseConditions(args[i]["--net-condition=".Length..]);   // task A3: conditioned byte path (needs --compare-transports)
            else if (args[i] == "--fake-client")
                fakeClient = true;
            else if (args[i] == "--bot")
                addBot = true;
            else if (args[i] == "--full-match" || args[i].StartsWith("--full-match=", StringComparison.Ordinal))
            {
                fullMatchMinutes = args[i] == "--full-match" ? 1f : float.Parse(args[i]["--full-match=".Length..], System.Globalization.CultureInfo.InvariantCulture);
                if (!float.IsFinite(fullMatchMinutes.Value) || fullMatchMinutes <= 0f)
                    throw new ArgumentException("--full-match requires a positive finite time limit in minutes");
                T6ServerFlowRig.FullMatch = true;
            }
            else if (args[i] == "--bot-combat-probe")
                T6ServerFlowRig.BotCombatProbe = true;
            else if (args[i].StartsWith("--script-bot-friends=", StringComparison.Ordinal))
                scriptBotFriends = int.Parse(args[i]["--script-bot-friends=".Length..]);
            else if (args[i] == "--script-bots" || args[i].StartsWith("--script-bots=", StringComparison.Ordinal))
            {
                // Bots joined by the retail bot script (maps/mp/bots/_bot::init): the harness sets `bot_enemies` like a player's console and
                // answers only the host's menus. --script-bots (one bot) or --script-bots=N; implies the --regress-spawn host flow.
                scriptBots = args[i].Length > "--script-bots".Length ? int.Parse(args[i]["--script-bots=".Length..]) : 1;
                regressSpawn = fakeClient = realFrames = true;
                T6ServerFlowRig.ScriptSpawn = true;
                T6ServerFlowRig.ScriptBotCount = scriptBots;
                stubs.AddRange(T6ServerFlowRig.PendingFunctions);
                methodStubs.AddRange(T6ServerFlowRig.PendingMethods);
                frames = Math.Max(frames, 1000);
            }
            else if (args[i] == "--scripts-off")
                scriptsOff = true;
            else if (args[i] == "--stub-builtins" && i + 1 < args.Length)
            {
                // t6mp handler addresses; a leading "m" marks a method (--stub-builtins 0084dad0,m0084a640).
                foreach (string a in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (a[0] == 'm')
                        methodStubs.Add(Convert.ToUInt32(a[1..], 16));
                    else
                        stubs.Add(Convert.ToUInt32(a, 16));
                }
            }
            else if (args[i] == "--standin" && i + 1 < args.Length)
                standin = args[++i];
            else if (args[i].StartsWith("--needs=", StringComparison.Ordinal))
                needsCalls = args[i]["--needs=".Length..];
            else if (args[i].StartsWith("--needs-out=", StringComparison.Ordinal))
                needsOut = args[i]["--needs-out=".Length..];
            else
                positional.Add(args[i]);
        }
        // Friends are a subset of the total requested script-created bots.
        // The source script owns their teams and spawn/menu decisions.
        if (scriptBots < 0 || scriptBots > 17 || scriptBotFriends < 0 || scriptBotFriends > scriptBots)
            throw new ArgumentException("--script-bots must be 0..17; --script-bot-friends must be 0..the requested total");
        T6ServerFlowRig.ScriptBotFriendCount = scriptBotFriends;
        if ((T6ServerFlowRig.BotCombatProbe || T6ServerFlowRig.FullMatch) && scriptBots == 0)
        {
            Console.Error.WriteLine("--bot-combat-probe and --full-match require --script-bots");
            return 2;
        }
        if (scriptAfter.Count > 0 && !listenLoop)
        {
            Console.Error.WriteLine("--script-after needs --net-listen=<port> or --listen-loop (the host console runs inside the listen loop)");
            return 2;
        }
        if (T6ServerFlowRig.CompareTransports && !fakeClient)
        {
            Console.Error.WriteLine("--compare-transports needs --fake-client (an active, non-test client receives the snapshots)");
            return 2;
        }
        if (positional.Count is < 1 or > 2)
        {
            Console.Error.WriteLine("usage: server <install> [map] [--frames N] [--transcript FILE] [--standin DIR]");
            return 2;
        }
        string install = positional[0];
        string map = positional.Count > 1 ? positional[1] : "mp_raid";
        var lines = new List<string>();
        void Log(string line)
        {
            lines.Add(line);
            Console.WriteLine(line);
        }

        string language = T6.Content.T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        var watch = Stopwatch.StartNew();
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        using var host = new LuiCodHost(ui, new LuiRenderRecordingSink());
        host.Print = text => Log("client: " + text.TrimEnd('\n'));
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        var levelHost = new RecordingLevelHost();
        host.LevelHost = levelHost;
        host.LoadedFraction = () => 1.0f;
        host.Engine.ServerCommands = host;
        if (steamOwnsDlc)
            host.Engine.SteamUser = new DlcOwnerSteamUser();
        int time = 1000;
        host.SetTime(time);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        Log($"boot: {watch.ElapsedMilliseconds} ms");

        // The retail console's `map <level>` (the client transition: SV_Map_f, SV_SpawnServer's client statements, up to
        // Com_LoadLevelFastFiles).
        using (host.Enter())
        {
            // Ordinary private-match bot dvars; _bot::bot_local_think assigns
            // friends/enemies through its own team and class menu responses.
            if (scriptBots > 0)
            {
                host.Engine.Cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes(
                    $"set bot_friends {scriptBotFriends}\nset bot_enemies {scriptBots - scriptBotFriends}\n"));
                Log($"script bot configuration: total {scriptBots}, friends {scriptBotFriends}, enemies {scriptBots - scriptBotFriends}; script owns team assignment");
            }
            if (fullMatchMinutes is { } minutes)
            {
                host.Engine.Cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes($"gametype_setting timeLimit {minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n"));
                frames = Math.Max(frames, checked((int)(minutes * 1200f) + 1200));
                Log($"full match: ordinary gametype_setting timeLimit {minutes} before map; frame budget {frames}");
            }
            if (timeLimitMinutes is { } limitMinutes && fullMatchMinutes is null)
            {
                host.Engine.Cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes(
                    $"gametype_setting timeLimit {limitMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n"));
                Log($"time limit: ordinary gametype_setting timeLimit {limitMinutes} before map");
            }
            if (gametype != null)
            {
                // g_gametype is latched (a console set waits for the next registration): written as code does, before `map`
                // (the client VM startup probe's route, T6ClientVmStartupProbe.cs).
                T6.Content.LuiCod.Dvars.Current.Dvar_SetFromStringByNameFromSource("g_gametype"u8, System.Text.Encoding.Latin1.GetBytes(gametype), DvarSetSource.Internal);
                Log($"gametype: g_gametype {gametype} before map");
            }
            host.Engine.Cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes($"map {map}\n"));
        }
        host.ComFrame(time += 16);
        if (levelHost.Loaded.Count != 1 || levelHost.Loaded[0] != map)
        {
            Log($"FAIL: the `map` transition did not reach Com_LoadLevelFastFiles ({string.Join(",", levelHost.Loaded)})");
            return 1;
        }
        watch.Restart();
        database.LoadLevelFastFiles(map);
        Log($"level zones: {watch.ElapsedMilliseconds} ms");

        int realTime = 0;
        // The retail install has no maps/mp/gametypes/_globallogic.gsc (T6GameplayScope.md 1.4), so without the NOT RETAIL stand-in
        // every script that includes it fails the link ("Unresolved external" for its exports, e.g. totalplayercount in _rank).
        // Discovered as the live hosts do (T6_STANDIN, the game root's standin/, main/standin above the binaries) unless --standin.
        standin ??= T6ListenServerHost.StandinRoot();
        if (standin == null && !scriptsOff)
            Log("WARNING: no NOT RETAIL _globallogic stand-in found (--standin DIR, T6_STANDIN, main/standin): the script link will fail");
        var env = T6ServerBoot.CreateEnvironment(database, host, ui, standin, () => realTime,
            text => Log("server: " + text), line => Log("log: " + line));
        var game = new T6ServerGame(env);
        int result = 0;
        using (host.Enter())
        {
            try
            {
                if (census)
                {
                    // Diagnostic (not retail): the classnames of the map's entity string.
                    string text = System.Text.Encoding.Latin1.GetString(game.CM_EntityString());
                    foreach (var g in System.Text.RegularExpressions.Regex.Matches(text, @"""classname""\s+""([^""]*)""")
                                 .GroupBy(m => m.Groups[1].Value).OrderByDescending(g => g.Count()))
                        Log($"census {g.Count(),5} {g.Key} | {game.SpawnClassStatus(g.Key)}");
                }
                game.Scr_InitSystemBoot();
                if (needsCalls != null)
                {
                    // Diagnostic: the call-site lines of `T6ContentTests gsc <install> <map> --standin <file> --dump-calls=<file>`
                    // whose handler has no registration in this build (Tools/gsc_builtin_needs.py renders them).
                    var unported = File.ReadAllLines(needsCalls)
                        .Where(l => l.Length != 0)
                        .Where(l => { var f = l.Split('	'); return !GscNatives.IsRegistered(Convert.ToUInt32(f[2], 16), f[0] == "M"); });
                    File.WriteAllLines(needsOut ?? needsCalls + ".unported", unported);
                }
                if (scriptsOff)
                    game.Scripts = new NoServerScriptRunner();
                if (stubs.Count > 0 || methodStubs.Count > 0)
                    T6ServerFlowRig.NoOpBuiltins(stubs, Log, methodStubs);
                game.SV_SpawnServer(map, preloaded: false, migrate: 0);
                // Exercise the live model/pose payload through the same snapshot transport.
                game.RegisterSnapshotExtension(T6ServerGame.PlayerPresentationExtension, game.BuildPlayerPresentation);
                game.RegisterSnapshotExtension(T6ServerGame.MissileStateExtension, game.BuildMissileStates);
                game.RegisterSnapshotExtension(T6ServerGame.MovementEntityStateExtension, game.BuildMovementEntityStates);
                if (T6ServerFlowRig.CompareTransports)
                    game.RegisterSnapshotExtension(T6ServerGame.ActorStateExtension, game.BuildActorStates);   // the actor lane crosses the byte path too
                Log($"G_InitGame done: level.time {game.level_time}, {game.level_num_entities} entities");
                Log($"sv.gametype: {System.Text.Encoding.Latin1.GetString(game.sv_gametype).TrimEnd((char)0)}");
                Log($"path links cut by DYNAMICPATH entities at init: {0x9ff - game.PathFreeLinkInfos}");
                if (collision)
                {
                    var timer = Stopwatch.StartNew();
                    var c = game.LevelCollision;
                    Log($"level collision: {c.Triangles} triangles, {c.Brushes} brushes, t6.clipmap {c.ClipMapBlob.Length} bytes ({timer.ElapsedMilliseconds} ms)");
                }
                if (listenLoop)
                {
                    // The client's console: the LUI host's command buffer, executed by its frame; the connection state reads "in game" and
                    // the client command sink is the listen server (`cmd mr ...` reaches ClientCommand).
                    host.Engine.ConnectionStateProvider = () => 10;
                    T6ServerFlowRig.RunListenLoop(game, Log,
                        console: line =>
                        {
                            using (host.Enter())
                                host.Engine.Cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes(line + (char)10));
                            host.ComFrame(time += 16);
                        },
                        attachClientCommands: sink => host.Engine.ClientCommands = sink,
                        configure: netListenPort is null ? null : server =>
                        {
                            var udp = netAny ? T6UdpDatagram.BindAny(netListenPort.Value) : T6UdpDatagram.BindLoopback(netListenPort.Value);
                            server.EnableNetwork(udp, new T6SvNetConfig { ChallengeSeed = null }, udp);
                            Log($"net-listen: udp port {udp.LocalAddress.Port} ({(netAny ? "any interface" : "loopback")}), remote client slots {server.LocalClient + 1}..{game.level_maxclients - 1}");
                        },
                        ticks: netListenPort is null ? 2400 : (framesGiven ? frames : 3600),
                        realTime: netListenPort is not null,
                        scripted: scriptAfter,
                        loadLevel: next =>
                        {
                            // Com_LoadLevelFastFiles for the map rotation: the level's zones, and the dvar the serverinfo (configstring 0) is built from
                            database.LoadLevelFastFiles(next);
                            if (host.Dvars.Dvar_FindVar("mapname"u8) is { } mapnameDvar)
                                host.Dvars.Dvar_SetStringFromSource(mapnameDvar, System.Text.Encoding.Latin1.GetBytes(next));
                            Log($"map rotation: level zones of {next} loaded");
                        });
                    frames = 0;
                }
                if (fakeClient)
                    T6ServerFlowRig.ConnectAndSpawn(game, 0, [0f, 0f, 200f], 90f, Log);
                T6ServerFlowRig.DiagnosticLog = Log;
                if (addBot)
                    T6ServerFlowRig.AddBot(game, Log);
                int executedFrames = 0;
                // The behaviour fingerprint of a script-bot match (T6MatchStateHash: game state per frame, no log text).
                var stateHash = scriptBots > 0 ? new T6MatchStateHash() : null;
                for (int f = 0; f < frames; ++f)
                {
                    if (game.ShutdownRequested) break; // SV_Frame consumes killServer before another simulation tick.
                    realTime += 50;
                    ++executedFrames;
                    if (scriptBots > 0)
                    {
                        if (!T6ServerFlowRig.ScriptBotFrame(game))
                            break;
                    }
                    else if (fakeClient && realFrames)
                        T6ServerFlowRig.RealFrame(game, 0);
                    else if (fakeClient)
                        T6ServerFlowRig.Frame(game, 0, 50);
                    else
                        game.SV_RunFrame();
                    if (stateHash is not null)
                    {
                        stateHash.Frame(game);
                        if (stateHash.Frames % 250 == 0) Log($"state checkpoint frame {stateHash.Frames}: {stateHash.Current()}");
                    }
                }
                if (stateHash is not null)
                    Log($"state fingerprint v{T6MatchStateHash.Version}: {stateHash.Current()} over {stateHash.Frames} frames");
                Log($"{executedFrames} executed frames (budget {frames}): level.time {game.level_time}");
                if (T6ServerFlowRig.Comparator is { } comparator && comparator.Summarize() != 0)
                    result = 1;
                Log($"carrying movers: {game.SvMoversCount} in sv_movers, {game.SvMoverInfoCount} mover_info records");
                if (fakeClient && realFrames)
                {
                    var f = game.Facts(0);
                    Log($"client 0 after the frames: connected {f.Connected}, sessionState {f.SessionState}, origin {f.Origin}, ground {f.GroundEntityNum:x}, spawn count {f.SpawnCount}");
                }
                if (fakeClient && !realFrames)
                    T6ServerFlowRig.Verify(game, 0, [0f, 0f, 200f], Log);
                if (addBot)
                    T6ServerFlowRig.VerifyBot(game, Log);
                if (T6ServerFlowRig.FullMatch)
                    T6ServerFlowRig.VerifyFullMatch(game, Log);
                else if (scriptBots > 0)
                    T6ServerFlowRig.VerifyScriptBots(game, Log);
                if (T6ServerFlowRig.BotCombatProbe)
                    T6ServerFlowRig.VerifyBotCombat(game, Log);
                else if (sweep && !T6ServerFlowRig.FullMatch)
                    T6ServerFlowRig.VerifySweepHost(game, 0, Log);
                else if (regressSpawn && !T6ServerFlowRig.FullMatch)
                    T6ServerFlowRig.VerifyScriptSpawn(game, 0, Log);
            }
            catch (InvalidOperationException e) when (regressSpawn || listenLoop || addBot || scriptBots > 0)
            {
                Log("FAIL " + e.Message);
                Log(e.StackTrace ?? "");
                result = 1;
            }
            catch (Exception e) when (e is T6GameTrap or T6ComError or GscTrapException or GscComErrorException)
            {
                Log($"STOP {e.GetType().Name}: {e.Message}");
                Log(e.StackTrace ?? "");
                result = 1;
            }
            Log($"script: {game.inst.gScrVarPub.time} time steps, entities {game.level_num_entities}");
        }
        if (T6Profile.Sink is T6ProfileAllocSink profile)
        {
            T6Profile.Sink = null;
            foreach (string line in profile.Report())
                Log(line);
        }
        foreach (string o in game.Omissions)
            Log("omitted " + o);
        if (transcriptPath != null)
            File.WriteAllLines(transcriptPath, lines);
        return result;
    }

    /// <summary>
    /// TEST DOUBLE (`--steam-owns-dlc`, headless only): a Steam client with no user, as the headless host's, whose account owns
    /// and has installed every DLC app. Content_Init (t6mp 005cdf90) then registers every content pack, so the `map` command
    /// accepts the DLC maps of the install as it does for an owner. Without it the headless host has no Steam client at all
    /// and a DLC map is PLATFORM_MISSINGMAP, as on a retail account without the DLC.
    /// </summary>
    internal sealed class DlcOwnerSteamUser : IT6SteamUser
    {
        public bool LoggedOn => false;
        public ulong SteamId => 0;
        public ulong SteamIdBase => 0;
        public byte[]? PersonaName => null;
        public bool IsSubscribedApp(uint appId) => true;
        public bool IsDlcInstalled(uint appId) => true;
    }

    sealed class RecordingLevelHost : ILuiCodLevelHost
    {
        public readonly List<string> Loaded = [];
        public void LoadLevel(string mapName) => Loaded.Add(mapName);
    }
}
