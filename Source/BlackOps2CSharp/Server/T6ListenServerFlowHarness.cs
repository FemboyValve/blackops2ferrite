using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// The headless player: the whole client process without a window, driven by a scripted player (LuiCodScriptedSession, the same
// script language as the live process' T6_UI_SCRIPT). It boots the client as the live plugin does (the startup zones, Com_Init,
// the front end with SYSTEM LINK), lets the script walk the menus (lobby, SETUP GAME, START MATCH), follows the level hand-over
// (Com_LoadLevelFastFiles), boots the listen server and joins the local client when the client connects, runs the match with the
// client frame (Com_Frame, the screen field's LUI over a recording sink) and the listen step, and at the session's end returns to
// the front end as retail does (Com_Shutdown: the same client, its party and settings kept), for as many matches as the script plays.
//   BlackOps2CSharpTests flow <install> <script> [--product=mp|zm|multiplayer|zombies] [--cmdline=<text>] [--max-frames=N] [--verbose] [--steam-owns-dlc]
// --product=zm boots the Zombies product as the plugin's BootFrontendBundle does for it (the _zm startup and front-end zones,
// the Zombies session bit); its level hand-over carries the admitted request (LuiCodLevelRequest) to the t6zm level batch.
// In a match the script's gameplay steps (move / look / face / goto, NOT RETAIL scripted input) and the client's key
// bindings (CL_CmdButtons: a scripted `key` / `hold` of a bound key) make the local player's command, as the live device
// layer does (WalkingCharacter.SampleInput). T6_FLOW_ENTS=<text>[,<text>...] lists, at the first snapshot, the server
// entities whose classname, targetname or script_noteworthy contains one of the texts (positions for gameplay scripts);
// T6_FLOW_MAPENTS=<text>[,...] the level's entity-string blocks (base and Zombies addon) that contain one of the texts;
// T6_FLOW_GSC_DUMP=<file.gsc|.csc>::<function>[;...] the listing of linked script functions (T6GscListing; function "*": the file's export names).
// DIAGNOSTIC like client-vm-startup --match: there is no DObj scene (every entity is reported to hold a DObj, tag queries find
// no tag, bolted effects capture no bolt) and nothing is drawn; what it proves is the game flow, the menus, the scripts and the
// state a second match starts from. It stops at the first trap and prints it. Exit 0: the script ran to its end.
// ============================================================================
public static partial class T6ListenServerFlowHarness
{
    const int FrontEndFrameMs = 16;

    sealed class LevelTransition : ILuiCodLevelHost
    {
        internal string? Requested;
        internal LuiCodLevelRequest? Request;
        public void LoadLevel(string mapName)
        {
            Requested = mapName;
            Request = new LuiCodLevelRequest(T6ProductMode.Multiplayer, mapName, "", null, null);
        }
        public void LoadLevel(LuiCodLevelRequest request)
        {
            Requested = request.Map;
            Request = request;
        }
    }

    // DIAGNOSTIC: not a display context, nothing is drawn.
    sealed class DiagnosticUiContext(Func<int> time) : ILegacyUiAnimationContext
    {
        public int RealTime => time();
        public int SystemTime => time();
        public float SpeedScale => 1;
        public void RequireItemOwner(uint item, uint targetState) { }
        public float EvaluateExpression(uint item, uint expression) => 0;
        public void RunEventScript(uint item, uint script) { }
    }

    sealed class HostActions(Action quit) : ILuiCodHostActions
    {
        public byte[] GetModuleFileName() => Encoding.Latin1.GetBytes(Environment.ProcessPath ?? "");
        public void Shutdown() => quit();
        public void ShellExecuteOpen(byte[] url) { }
        public void ExitProcess(int code) => quit();
    }

    static readonly object DiagnosticBoltOwner = new();

    public static int Run(string[] args)
    {
        string? commandLine = null;
        int maxFrames = 400000;
        bool verbose = false, scopeProfile = false, steamOwnsDlc = false, trapReport = false, statsStandInReady = true;
        string? fakeOnline = null, connect = null;
        var profile = T6ModeProfile.Multiplayer;
        var positional = new List<string>();
        foreach (string a in args)
        {
            if (a.StartsWith("--cmdline=", StringComparison.Ordinal)) commandLine = a["--cmdline=".Length..];
            else if (a.StartsWith("--max-frames=", StringComparison.Ordinal)) maxFrames = int.Parse(a["--max-frames=".Length..]);
            else if (a == "--verbose") verbose = true;
            else if (a == "--scope-profile") scopeProfile = true;   // DIAGNOSTIC: per-scope time/allocation table (T6ProfileAllocSink) at the end
            else if (a.StartsWith("--product=", StringComparison.Ordinal) && T6.Content.FerriteUi.T6ProductChoice.Parse(a["--product=".Length..]) is { } namedProduct)
                profile = T6ModeProfile.For(namedProduct);   // mp|zm as always, and the live process's multiplayer|zombies
            else if (a.StartsWith("--product=", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("flow: --product expects mp|zm (multiplayer|zombies)");
                return 2;
            }
            else if (a == "--steam-owns-dlc") steamOwnsDlc = true;   // TEST DOUBLE: a Steam client that owns every DLC (T6ServerHeadless.DlcOwnerSteamUser)
            else if (a.StartsWith("--connect=", StringComparison.Ordinal)) connect = a["--connect=".Length..];   // CLIENT-ONLY: the script's `connect {connect}` joins the server of another process (task C1)
            else if (a.StartsWith("--fake-online=", StringComparison.Ordinal)) fakeOnline = a["--fake-online=".Length..];   // TEST DOUBLE: <hub>:<user>[:offline|:signedout] on an in-process fake online hub (T6FakeOnline)
            else if (a == "--trap-report") trapReport = true;   // DIAGNOSTIC: the C functions that ran and the traps that fired (LuiCodCallReport) at the end
            else if (a == "--online-stats-not-ready") statsStandInReady = false;   // DIAGNOSTIC: the signed-in stats stand-in stays unfetched (LuiCodEngine.liveStatsStandInReady)
            else positional.Add(a);
        }
        if (positional.Count != 2)
        {
            Console.Error.WriteLine("usage: flow <install> <script> [--product=mp|zm] [--connect=<host:port>] [--steam-owns-dlc] [--fake-online=<hub>:<user>[:offline|:signedout]] [--trap-report] [--online-stats-not-ready] [--cmdline=<text>] [--max-frames=N] [--verbose]");
            return 2;
        }
        IT6Online? fake = null;
        if (fakeOnline is not null)
        {
            // <hub>:<user>[:offline|:signedout]: the user's sign-in state (default SignedIn; SignedInOffline is the platform's offline mode).
            var signIn = Ferrite.Managed.SignInState.SignedIn;
            if (fakeOnline.EndsWith(":offline", StringComparison.Ordinal)) { signIn = Ferrite.Managed.SignInState.SignedInOffline; fakeOnline = fakeOnline[..^":offline".Length]; }
            else if (fakeOnline.EndsWith(":signedout", StringComparison.Ordinal)) { signIn = Ferrite.Managed.SignInState.SignedOut; fakeOnline = fakeOnline[..^":signedout".Length]; }
            int colon = fakeOnline.IndexOf(':');
            if (colon <= 0 || colon == fakeOnline.Length - 1)
            {
                Console.Error.WriteLine("flow: --fake-online expects <hub>:<user>[:offline|:signedout]");
                return 2;
            }
            var attached = T6FakeOnlineHub.Get(fakeOnline[..colon]).Attach(fakeOnline[(colon + 1)..]);
            if (signIn != Ferrite.Managed.SignInState.SignedIn) attached.SetSignInState(signIn);
            fake = attached;
            T6Online.Install(fake);
            Console.WriteLine($"flow: fake online {fake.Name} ({signIn})");
        }
        if (trapReport) { LuiCodCallReport.Reset(); LuiCodSeam.CensusContinueOnMissingExpression = true; LuiCodCmd.CensusContinueOnMissingCommand = true; LuiCod.CensusContinueOnMissingFunction = true; LuiCodFunctions.CensusProxyTables = true; }   // one run lists every untranscribed UIExpression the menus evaluate
        GscObjCompiler.FunctionHandleMiss = (inst, file, name) =>
            Console.WriteLine($"flow: {inst.inst} script function {file}::{name} is not exported (the stub function)");
        var script = new LuiCodScriptedSession(File.ReadAllText(positional[1]).Replace("{connect}", connect ?? ""), Console.WriteLine);
        // DIAGNOSTIC census: a LUI error is reported (Lui.ErrorSink prints message + Lua error text) but not fatal (retail dvar lui_error_report 0).
        if (trapReport) commandLine = (commandLine ?? "") + " +set lui_error_report 0";
        var run = new Session(positional[0], commandLine, script, verbose, maxFrames, profile, steamOwnsDlc, statsStandInReady);
        run.ConnectTarget = connect;
        var scopeSink = scopeProfile ? new T6ProfileAllocSink() : null;
        if (scopeSink is not null) T6Profile.Sink = scopeSink;
        try
        {
            run.Play();
        }
        catch (Exception error)
        {
            Console.WriteLine($"FAIL flow after {run.Frames} frames, {run.Matches} finished match(es): {error}");
            return 1;
        }
        finally
        {
            if (scopeSink is not null)
            {
                T6Profile.Sink = null;
                foreach (string line in scopeSink.Report())
                    Console.WriteLine(line);
            }
            if (trapReport)
            {
                // DIAGNOSTIC census (--trap-report): the Lua-side C functions that ran (labels with Live / party / stats / online
                // in them) and every trap that fired (a LUI_CoD C function that is not transcribed). A native trap (HksTrapException)
                // ends the flow instead and is printed by the FAIL line above with its t6mp address.
                var traps = LuiCodHost.TrapReport;
                Console.WriteLine($"flow: trap report: {traps.Count} LUI_CoD trap(s) fired, {LuiCod.TrappedFunctions.Count} untranscribed C function(s) registered");
                foreach (var (label, count) in traps)
                    Console.WriteLine($"flow: TRAP {count,5}x {label}");
                string[] interesting = ["Live", "Party", "Stats", "Online", "Demonware", "Sign", "Connect", "Playlist", "Elite", "Clan", "League", "Storage", "Steam", "DLC", "Session"];
                foreach (var (label, count) in LuiCodHost.CallReport)
                    if (label.StartsWith("UIExpression.", StringComparison.Ordinal) || label.StartsWith("Engine.", StringComparison.Ordinal) || label.StartsWith("proxy ", StringComparison.Ordinal) || interesting.Any(word => label.Contains(word, StringComparison.OrdinalIgnoreCase)))
                        Console.WriteLine($"flow: CALL {count,5}x {label}");
            }
            if (T6ReceivedSceneAskProbe.Current is { } report)
                foreach (string line in report.Report())
                    Console.WriteLine(line);
            run.Dispose();
            T6Online.Uninstall(fake);
        }
        if (script.Failed || !script.Done)
        {
            Console.WriteLine($"FAIL flow: the script did not finish ({run.Frames} frames, {run.Matches} finished match(es))");
            return 1;
        }
        Console.WriteLine($"PASS flow: {run.Frames} frames, {run.Matches} finished match(es)");
        return 0;
    }

    /// <summary>One client process: the client boots once and stays through every match, as the live client does.</summary>
    sealed partial class Session : IDisposable
    {
        readonly LuiCodScriptedSession script;
        readonly bool verbose;
        readonly int maxFrames;
        readonly T6ImageSource images;
        readonly XAssetDatabase database;
        readonly T6SndClientLifetime sound;
        readonly T6UiAssets assets;
        readonly LuiRenderRecordingSink sink = new();
        readonly LuiCodHost host;
        readonly LevelTransition level = new();
        bool levelLoaded, quit;
        int clock = 1000;
        internal int Frames, Matches;

        internal Session(string install, string? commandLine, LuiCodScriptedSession script, bool verbose, int maxFrames, T6ModeProfile profile,
            bool steamOwnsDlc = false, bool statsStandInReady = true)
        {
            this.script = script;
            this.verbose = verbose;
            this.maxFrames = maxFrames;
            string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
            images = new T6ImageSource(install, language, profile);
            database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
            sound = new T6SndClientLifetime(database, 0, false);
            assets = new T6UiAssets(database, images);
            database.LoadStartupZones();
            assets.InitFontIconHandles();
            host = new LuiCodHost(assets, sink, profile: profile);
            // Before ComInit: Content_Init (t6mp 005cdf90) registers the content packs from the Steam client.
            if (steamOwnsDlc) host.Engine.SteamUser = new T6ServerHeadless.DlcOwnerSteamUser();
            // TEST DOUBLE (--fake-online): the Steam client the Live code reads follows the fake online user, as T6Client's follows the
            // engine identity (T6PlatformSteamUser); a user that is only SignedInOffline is not logged on (retail PLATFORM_STEAM_OFFLINE).
            if (T6Online.Current is { } seam)
            {
                var seamUser = new T6.Content.FerriteUi.T6PlatformSteamUser(new T6.Content.FerriteUi.T6OnlineSeamIdentity(seam), install);
                host.Engine.SteamUser = seamUser;
                host.Engine.steamUserLoggedOn = seamUser.LoggedOn;
            }
            host.Engine.liveStatsStandInReady = statsStandInReady;
            var reported = new HashSet<string>(StringComparer.Ordinal);
            host.Print = text =>
            {
                string line = text.TrimEnd((char)10);
                if (verbose || reported.Add(line)) Console.WriteLine("client: " + line);
            };
            Lui.ErrorSink = (message, text) => Console.WriteLine($"LUI error: {message}: {text}");
            host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
            host.LevelHost = level;
            host.LoadedFraction = () => levelLoaded ? 1 : 0;
            host.Engine.ServerCommands = host;
            host.Engine.HostActions = new HostActions(() => quit = true);
            host.StartupCommandLine = commandLine;
            host.SystemLinkAlways = true;   // as the live client (T6Client)
            host.SetTime(clock);
            host.ComInit();
            host.PrepareFrontEnd();
            database.LoadFrontEnd();
            host.Init(frontEnd: true);
            host.ComFrameTail();   // Com_Frame's front-end menu: the main menu, before the command line's settings (as T6Client)
            if (commandLine is { } startup)
            {
                // The live client's host CLI bridge (T6Client): the gametype settings commands of the command line.
                foreach (string line in startup.Split('+', (char)10))
                {
                    string text = line.TrimStart(' ', (char)9);
                    int end = text.IndexOfAny([' ', (char)9]);
                    string name = end < 0 ? text : text[..end];
                    if (name.Equals("gametype_setting", StringComparison.OrdinalIgnoreCase) || name.Equals("gts", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("set_gametype", StringComparison.OrdinalIgnoreCase))
                        using (host.Enter()) host.Engine.Cmd.Cbuf_AddText(0, Encoding.Latin1.GetBytes(text + (char)10));
                }
            }
            Console.WriteLine($"flow: client booted ({profile.Mode}, session mode 0x{host.Engine.sessionModeState:x})");
        }

        public void Dispose()
        {
            host.Dispose();
            sound.Dispose();
            database.Dispose();
            images.Dispose();
        }

        bool Stop => quit || Frames >= maxFrames || (script.Done && script.Failed);

        internal void Play()
        {
            if (ConnectTarget is not null) host.RemoteClient = T6RemoteClientDriver.ForHost(host);   // `connect` is answered by a remote session (task C1)
            while (FrontEnd() && (ConnectTarget is null ? Match() : RemoteMatch()))
            {
                // Com_Shutdown's second half (the server and the world are gone): the client returns to the front end.
                host.CompleteLocalMatchShutdown();
                levelLoaded = false;
                level.Requested = null;
                level.Request = null;
                Console.WriteLine($"flow: back on the front end (frame {Frames}); {PartyState()}");
                if (remoteResume is { } resume)
                {
                    // C3: the server sent a gamestate for another level: the same connection loads it (CL_ParseGamestate's level change) and the next RemoteMatch joins it
                    remoteResume = null;
                    T6RemoteClientDriver.ForHost(host).Resume(resume);
                    Console.WriteLine($"flow: remote level change: loading {T6RemoteClientDriver.ForHost(host).LevelMap} on the open connection");
                }
            }
        }

        // The server spawns once the `map` command ran (SV_SpawnServer's client half): a lobby's START MATCH preloads the
        // level first (the hand-over, the client already connecting) and issues `map <name> 1 0` when it is loaded.
        bool MapCommandRan()
        {
            if (!host.TakeServerSpawnRequest(out string map)) return false;
            if (map != level.Requested) throw new InvalidOperationException($"The map command names '{map}', the hand-over '{level.Requested}'.");
            return true;
        }

        // DIAGNOSTIC (T6_FLOW_CSC_CENSUS=<file>): the static Zombies client-script closure's builtin call sites with their
        // registration state, unported first, as the census suite prints them. Static reach, not the executed route.
        void WriteZombiesClientScriptCensus(string path, LuiCodLevelRequest request)
        {
            var sites = T6ClientScriptBuiltinCensusTests.ZombiesClosure(database, request.Map, request.Gametype, out var missing, out _);
            var lines = new List<string> { $"# missing files: {string.Join(", ", missing)}" };
            lines.AddRange(sites.Where(site => !site.Dev).GroupBy(site => (site.Method, site.Name, site.Handler))
                .Select(group => (group.Key, Ported: GscNatives.IsRegistered(group.Key.Handler, group.Key.Method), Group: group))
                .OrderBy(group => group.Ported).ThenBy(group => group.Key.Name, StringComparer.Ordinal)
                .Select(group => $"{(group.Ported ? "ported" : "MISSING")}\t{(group.Key.Method ? "M" : "F")}\t{group.Key.Name}\t{group.Key.Handler:x8}\t" +
                    string.Join(' ', group.Group.Select(site => $"{site.File}:{site.Function}").Distinct().Take(12))));
            File.WriteAllLines(path, lines);
            Console.WriteLine($"flow: Zombies client-script census written to {path}");
        }

        string PartyState()
        {
            using (host.Enter())
            {
                var m = HksVm.Current.Memory;
                uint party = LuiCodParty.g_lobbyData;
                return $"lobby active {m.I32(party + 0x9590)} inParty {m.I32(party + 0x958c)} host {m.I32(party + 0x9584)} lobbyFlags 0x{m.U8(party + 0x9620):x2} " +
                    $"readyToStart {m.U8(party + 0x955d)} preloading {m.U8(party + 0x9559)} gameStartTime {m.I32(party + 0x9604)} interEndTime {m.I32(party + 0x960c)} " +
                    $"sv_running {T6.Content.LuiCod.Dvars.Dvar_GetBool(host.Dvars.Dvar_FindVar("sv_running"u8))} session 0x{host.Engine.sessionModeState:x} game 0x{host.Engine.gameModeState:x} state {host.ConnectionState}";
            }
        }

        /// <summary>The front end until the client connects to its own server. False: the script ended or the budget ran out.</summary>
        bool FrontEnd()
        {
            while (!(ConnectTarget is null ? MapCommandRan() : RemoteReady()))
            {
                if (script.Done || Stop)
                {
                    if (script.Failed) Console.WriteLine("flow: " + PartyState());
                    return false;
                }
                clock += FrontEndFrameMs;
                ++Frames;
                script.Tick(host, clock);
                if (Stop) return false;
                ClientFrame(host, sink, clock);
                if (ConnectTarget is not null)
                {
                    host.RemoteClientFrame(clock);   // CL_ReadPackets before the cgame: the handshake, the gamestate, the level change
                    if (T6RemoteClientDriver.ForHost(host).Current != T6RemoteClientDriver.Stage.Idle) Thread.Sleep(4);   // the server is another process on real time
                }
                if (level.Requested is { } requested && !levelLoaded)
                {
                    // Com_LoadLevelFastFiles: the host's level load (synchronous here; the live engine loads on its loading thread).
                    var request = level.Request!;
                    Console.WriteLine($"flow: level hand-over {requested} (frame {Frames}): {request}");
                    if (request.Product == T6ProductMode.Zombies)
                        database.LoadZombiesLevelFastFiles(request.Map, request.ZombiesGameModeGroup!);
                    else
                        database.LoadLevelFastFiles(requested);
                    levelLoaded = database.LevelZone != null;
                    if (!levelLoaded) throw new InvalidDataException("The level's zones did not load.");
                }
            }
            return true;
        }

        /// <summary>One match: the listen server boots, the local client joins, the session runs to its end. True when it ended.</summary>
        bool Match()
        {
            string map = level.Requested!;
            using var scope = host.Enter();
            int milliseconds = 0;
            string? standin = T6ListenServerHost.StandinRoot(Console.WriteLine);
            var env = T6ServerBoot.CreateEnvironment(database, host, assets, standin, () => milliseconds,
                text => { if (verbose) Console.WriteLine("server: " + text); }, line => Console.WriteLine("log: " + line));
            var game = new T6ServerGame(env);
            // The server borrows the client's dvar store: SV_Shutdown leaves com_sv_running clear (the live host restores it too).
            var runningDvar = host.Dvars.Dvar_FindVar("sv_running"u8);
            bool previouslyRunning = T6.Content.LuiCod.Dvars.Dvar_GetBool(runningDvar);
            T6ListenServer? server = null;
            T6ClientConnection? listen = null;
            T6ClientScriptFx? scriptFx = null;
            T6CgameOwnerMount? cgames = null;
            T6FxRuntime? fx = null;
            bool booted = false;
            T6CgViewDriver? matchView = null;
            try
            {
                Console.WriteLine($"flow: spawning the server: map {map}, g_gametype '{DvarString(game, "g_gametype")}', ui_gametype '{DvarString(game, "ui_gametype")}', session mode 0x{host.Engine.sessionModeState:x}, game mode 0x{host.Engine.gameModeState:x}, connection state {host.ConnectionState}");
                // SV_Map_f (t6mp 00891db9) emptied the weapon registry before this server start: G_SetupWeaponDef registers
                // the weapons again against this level's zones. A registry left over from the previous match is a failure.
                if (game.WeaponRegistry.bg_numWeapons != 0 || game.WeaponRegistry.weaponInfoSource != 0)
                    throw new InvalidOperationException($"The weapon registry was not reset before the server start (bg_numWeapons {game.WeaponRegistry.bg_numWeapons}, weaponInfoSource {game.WeaponRegistry.weaponInfoSource}).");
                game.Scr_InitSystemBoot();
                // DIAGNOSTIC: each distinct script runtime error (the VM reports them; without developer they stop only
                // their thread) once, with its position.
                var reportedErrors = new HashSet<(uint, string?)>();
                game.inst.RuntimeErrorObserver = (instance, position, index, message, dialog) =>
                {
                    if (reportedErrors.Count < 200 && reportedErrors.Add((position, message)))
                        Console.WriteLine($"flow: server script error '{message}' at " +
                            T6ClientScriptBuiltinCensusTests.DescribeCodePos(instance, database, position));
                };
                game.SV_SpawnServer(map, preloaded: false, migrate: 0);
                booted = true;
                if (game.WeaponRegistry.bg_numWeapons < 2 || game.WeaponRegistry.weaponInfoSource != 1)
                    throw new InvalidOperationException("G_SetupWeaponDef did not register the weapons for this server.");
                Console.WriteLine($"flow: weapon registry fresh: {game.WeaponRegistry.bg_numWeapons} weapons registered by this server");
                game.RegisterSnapshotExtension(T6ServerGame.PlayerPresentationExtension, game.BuildPlayerPresentation);
                game.RegisterSnapshotExtension(T6ServerGame.MissileStateExtension, game.BuildMissileStates);
                game.RegisterSnapshotExtension(T6ServerGame.MovementEntityStateExtension, game.BuildMovementEntityStates);
                game.RegisterSnapshotExtension(T6ServerGame.ActorStateExtension, game.BuildActorStates);
                game.SessionServices = new LuiCodServerSessionServices(host.Engine);
                var cg = matchView = new T6CgViewDriver(_ => { });
                host.Engine.hudDraw.Gates = new T6HudWeaponGates(game.WeaponDefs, () => cg.Cg, host.Engine);
                host.Engine.HudWeaponQueries = new T6HudWeaponQueries(game.WeaponDefs, game.LiveWeaponDvars.Values);
                var hud = new LuiCodCgameHudState(host.Engine);
                host.CgameSource = hud;
                string? endReason = null;
                server = new T6ListenServer(game, new ServerPmoveWorld(game), () => game.LevelCollision.ClipMapBlob, hud,
                    onSessionEnd: reason => endReason = reason);
                listen = server.Client;
                listen.ClientView = cg;
                // The live view provider (T6ListenServerHost.PublishView): CG_CalcViewValues' refdef of this frame's view (the
                // harness has no rendered camera: the live provider's own fallback before its first one).
                hud.ViewProvider = target => T6ListenServerHost.PublishView(cg.Cg, listen, target, renderedCamera: null);
                // The view's weapon fields read the session's definitions (WalkingCharacter binds the live view the same way).
                cg.BindWeaponDefs(game.WeaponDefs);
                // cgs.viewAspect of the headless client: its virtual screen (scrPlaceView realViewportSize, the size the
                // aim assist's screen regions divide by).
                cg.DisplayAspect = () => host.Engine.hudDraw.ScrPlace_GetView(0).realViewportSize.X / host.Engine.hudDraw.ScrPlace_GetView(0).realViewportSize.Y;
                host.Engine.ClientCommands = listen;
                host.ClientViewAngles = listen.CommandViewAngles;
                listen.BindSpectatorCommandStage((ref uint buttons0) => host.ProcessSpectatorCommand(0, ref buttons0));
                listen.BindClientScripts(env);
                T6AnimScriptFactory.Attach(listen.Prediction.Host, database, game.WeaponRegistry, game.WeaponDefs);
                // The prediction's bg_shellshockParms are the cgame's (the configstring handler's), as the live client binds them.
                listen.Prediction.Host.BindShellShockParameters(host.Engine.ShellShockParameters);
                host.ResetClientInput();
                // The received player / corpse / item DObj compositions (the live T6RemotePlayerPresentation's, without its
                // components), admitted after each step as the live host admits them (WalkingCharacter.StepListen).
                var playerDObjs = new T6PlayerDObjCompositions(Console.WriteLine);
                // T6_PLAYER_POSES=compare (Docs/T6ClientAnimation.md): this client also animates every other player itself and
                // compares it with the poses the server sent; the maxima are reported with each match line.
                if (T6ServerGame.PlayerPoseWireDefault == T6ServerGame.PlayerPoseWire.Compare)
                    playerDObjs.EnableDerivedPoses(database, new T6PlayerPoseSampler(database, game.WeaponRegistry));
                T6FxGraph? graph = null;
                // The CSC FX owner of one cgame. Its release is CG_Shutdown's FX half (t6mp 00459710: FX_KillAllEffects,
                // FX_ShutdownSystem): the owner is unbound and every effect of the runtime ends before the next cgame.
                IDisposable BindScriptFx(T6ClientScriptWorld created, T6FxGraph effects, T6FxRuntime runtime)
                {
                    var owner = scriptFx = created.ScriptFx;
                    owner.Bind(runtime, header =>
                    {
                        if (!effects.Effects.ContainsKey(header)) throw new InvalidDataException("CSC requested an uncaptured FX definition.");
                    }, (entity, tag) => new T6FxBoltLifecycle.Binding(new(entity, 0, 0x3ff), default, 0, DiagnosticBoltOwner));
                    // DIAGNOSTIC: each definition the CSC FX owner refuses (once), and with T6_FLOW_FX_PLAYS=1 every CSC
                    // playfx (its definition and origin). T6_FLOW_FX_DUMP=<name>[,...] lists the named definitions' elements.
                    owner.Blocked = error => Console.WriteLine("flow: FX not played: " + error.Message);
                    if (Environment.GetEnvironmentVariable("T6_FLOW_FX_PLAYS") == "1")
                        owner.Played = (header, frame, handle) => Console.WriteLine(
                            $"flow: playfx '{effects[header].Name}' at {frame.Origin} handle {handle} (frame {Frames})");
                    return new CgameRelease(() =>
                    {
                        if (ReferenceEquals(scriptFx, owner)) scriptFx = null;
                        try { owner.Unbind(); }
                        finally { runtime.Clear(); }
                    });
                }
                // Every cgame of this match (CG_Init on each gamestate: the connect, and a non-fast map_restart such as the
                // ctf / sd round switch) gets this host's presentation owners before its CSC runs, through the mount the live
                // host (WalkingCharacter) uses too. The FX graph is captured once the first gamestate has loaded the level's
                // effects (below, then Remount); a later cgame binds to it at once.
                cgames = new T6CgameOwnerMount(listen, created =>
                {
                    BindDiagnosticDObjs(created, game, playerDObjs);
                    return graph != null && fx != null ? BindScriptFx(created, graph, fx) : null;
                });
                listen.ConnectLocalClient(@"\name\Player\cg_predictItems\1", host.Engine.GamerProfile.exeSettings);
                if (cgames.World is not { } connected || !ReferenceEquals(connected, listen.ClientScriptWorld))
                    throw new InvalidOperationException("The gamestate did not create the client script owner.");
                graph = T6FxGraph.Capture(database.Memory, database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
                using var collision = CaptureCollision(game);
                var motion = new T6FxMotion(graph) { TraceSource = collision.Trace };
                fx = new T6FxRuntime(graph, HksCrt.rand, motion.Position) { ResetMotionForRewind = motion.ResetEffects };
                cgames.Remount();
                var mounts = cgames;
                if (Environment.GetEnvironmentVariable("T6_FLOW_FX_DUMP") is { Length: > 0 } fxNames)
                    foreach (string name in fxNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        foreach (string line in DescribeFx(database, assets, graph, name)) Console.WriteLine("flow: " + line);
                fx.ResolveBolt = (_, _) => default;
                var aimFx = fx;
                listen.AimAssist.SightBlockingEffectsActive = () => aimFx.HasSightBlockingEffects;
                // DIAGNOSTIC (PORT-DIVERGENCE, headless only): no client DObj is evaluated here, so the aim assist reads an
                // entity's tag from the server's DObj of the same entity (G_DObjGetWorldTagPos at the server's pose) instead
                // of the client's (CG_DObjGetWorldTagPos at the cgame pose). The live client reads its own DObjs.
                listen.AimAssist.TagSource = (entity, _, tag) => game.DiagnosticServerTagPos(entity, tag);
                listen.KillcamResetOwners = new((_, _) => { }, (_, _) => { }, () => { }, _ => { });
                host.Engine.BindLegacyUiAnimationContexts(new DiagnosticUiContext(() => milliseconds), new DiagnosticUiContext(() => milliseconds));
                Console.WriteLine($"flow: {map} booted, gametype {DvarString(game, "g_gametype")}, the local client joined (frame {Frames})");

                script.PlayerPose = () => listen.Prediction.Predicted is { } p
                    ? new LuiCodScriptedSession.Pose(p.Origin.X, p.Origin.Y, p.Origin.Z, p.Origin.Z + p.ViewHeightCurrent, p.ViewanglesPitch, p.ViewanglesYaw)
                    : null;
                script.GameState = filter => filter.Length == 0 ? DescribePlayer(game, listen.LocalClient)
                    : filter.StartsWith("gsc:", StringComparison.Ordinal) ? filter + " = " + T6GscProbe.Read(game.inst, filter[4..])
                    : filter.StartsWith("keys:", StringComparison.Ordinal) ? filter + " = " + T6GscProbe.Read(game.inst, filter[5..], keys: true)
                    // probe:<KEY>: logs what the until probe of KEY reads now (no wait).
                    : filter.StartsWith("probe:", StringComparison.Ordinal) ? filter + " = " + (script.Probe?.Invoke(filter[6..]) ?? "(no such probe)")
                    : string.Join('\n', DescribeEntities(game, filter).Prepend($"entities '{filter}':"));
                var fxStatSamples = new List<double>(); long fxStatRetain = 0; long fxStatTicks = 0, fxStatBytes = 0; int fxStatFrames = 0, fxStatElements = 0, fxStatEffects = 0;
                bool fxStatsEnabled = Environment.GetEnvironmentVariable("T6_FLOW_FX_STATS") == "1";
                var predictionBase = (Corrections: 0, Comparisons: 0);
                bool predictWithoutCents = Environment.GetEnvironmentVariable("T6_FLOW_PREDICT_NO_CENTS") == "1";
                script.Probe = key => ProbeCgames(mounts, listen, scriptFx, key) ?? ProbePrediction(listen, key, ref predictionBase) ??
                    ProbeClientEntities(mounts.World!, host, key) ??
                    ProbeHud(host, key) ?? ProbePlayer(game, listen.LocalClient, key);
                script.Route = (x, y) => listen.Prediction.Predicted is { } here ? PathNodeRoute(game, here.Origin, x, y) : null;
                bool firstSnapshot = false;
                int matchFrames = 0;
                while (!listen.SessionEnded)
                {
                    if (Stop) return false;
                    milliseconds += T6ListenServer.ServerFrameMs;
                    clock += T6ListenServer.ServerFrameMs;
                    ++Frames;
                    ++matchFrames;
                    script.Tick(host, clock);
                    // DIAGNOSTIC counterfactual (T6_FLOW_PREDICT_NO_CENTS=1): the prediction's GJK queries without the client
                    // centity domain (T6ClientGjkEntities.cs), as before it was ported.
                    if (predictWithoutCents) listen.Prediction.EntitySource = null;
                    // The live host's frame (WalkingCharacter.StepListen): the step smoothing input, the client step, the
                    // view (CG_CalcViewValues) and CG_DrawActiveFrame's aim work after it.
                    listen.Prediction.Pm.ViewChange = 0.0f;
                    listen.Prediction.Pm.ViewChangeTime = cg.StepViewStart;
                    server.Step(T6ListenServer.ServerFrameMs / 1000.0, ScriptedInput(host, script));
                    if (listen.SessionEnded) break;
                    playerDObjs.Snapshot(listen.LastSnapshot);
                    if (listen.Prediction.Predicted is not null)
                    {
                        cg.PredictionFrame(listen.Prediction.Pm, listen.Prediction.ClientTime, listen.Prediction.PredictsCommands,
                            listen.Prediction.ServerState?.PmType, listen.Prediction.SnapshotServerTime, damageFeedback: false);
                        listen.AimAssistFrame();
                    }
                    listen.RunClientRandomSounds();
                    // The host's CalcCamera: CameraReceivedmodels asks the scene once per rendered frame.
                    if (T6ReceivedSceneAskProbe.Current is { } askProbe) { using (T6Profile.Scope("camera.receivedmodels")) listen.RunClientPresentation(() => askProbe.Ask("calccamera")); askProbe.EndFrame(); }
                    if (!firstSnapshot && hud.HasSnapshot)
                    {
                        host.FirstSnapshot();
                        firstSnapshot = true;
                        Console.WriteLine($"flow: first snapshot (frame {Frames})");
                        if (Environment.GetEnvironmentVariable("T6_FLOW_ENTS") is { Length: > 0 } entityFilter)
                            foreach (string line in DescribeEntities(game, entityFilter))
                                Console.WriteLine("flow: entity " + line);
                        if (Environment.GetEnvironmentVariable("T6_FLOW_GSC_DUMP") is { Length: > 0 } dumps)
                            foreach (string request in dumps.Split(';', StringSplitOptions.RemoveEmptyEntries))
                            {
                                string[] parts = request.Split("::");
                                var vm = parts[0].EndsWith(".csc", StringComparison.OrdinalIgnoreCase) ? game.clientInst : game.inst;
                                string file = parts[0];
                                Console.WriteLine($"flow: listing {request}");
                                foreach (string line in T6GscListing.List(vm, database, file, parts[1]))
                                    Console.WriteLine(line);
                            }
                        if (Environment.GetEnvironmentVariable("T6_FLOW_NODES") is { Length: > 0 } nodeFilter)
                            foreach (string line in DescribePathNodes(game, nodeFilter))
                                Console.WriteLine("flow: node " + line);
                        if (Environment.GetEnvironmentVariable("T6_FLOW_MAPENTS") is { Length: > 0 } mapFilter)
                            foreach (byte[] text in game.CM_ClientEntityStrings())
                                foreach (string block in Encoding.Latin1.GetString(text).Split('}'))
                                    if (mapFilter.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(f => block.Contains(f, StringComparison.OrdinalIgnoreCase)))
                                        Console.WriteLine("flow: map entity " + string.Join(' ', block.Split((char)10,
                                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).TrimStart('{', ' ', (char)0));
                    }
                    if (matchFrames == 600 && database.ModeProfile.IsZombies)
                        Console.WriteLine("flow: loaded zones " + string.Join(", ", database.Zones.Select(zone => zone.Name)));
                    if (matchFrames == 1 && Environment.GetEnvironmentVariable("T6_FLOW_SV_CENSUS") is { Length: > 0 } svCensus)
                        T6ServerBuiltinCensus.Write(database, svCensus, (Environment.GetEnvironmentVariable("T6_FLOW_SV_CENSUS_FILTER") ?? "")
                            .Split(',', StringSplitOptions.RemoveEmptyEntries));
                    ClientFrame(host, sink, clock);
                    var cgame = mounts.World ?? throw new InvalidOperationException("No cgame is mounted.");
                    scriptFx!.Frame(cgame.ClientTime);
                    long fxStart = System.Diagnostics.Stopwatch.GetTimestamp(), fxCycles = T6ThreadCycles.Now();
                    long fxBytes = System.GC.GetAllocatedBytesForCurrentThread();
                    var fxPublication = fx.Update(cgame.ClientTime);
                    long retainCycles = T6ThreadCycles.Now();
                    motion.Retain(fxPublication);
                    fxStatRetain += T6ThreadCycles.Now() - retainCycles;
                    // DIAGNOSTIC (T6_FLOW_FX_STATS=1): the FX runtime's own cost under the flow's real client FX (map ambient effects,
                    // script playfx), headless: no weapon FX, no scene publish.
                    fxStatSamples.Add((T6ThreadCycles.Now() - fxCycles) / 1000.0); fxStatTicks += System.Diagnostics.Stopwatch.GetTimestamp() - fxStart; fxStatBytes += System.GC.GetAllocatedBytesForCurrentThread() - fxBytes;
                    fxStatElements += fxPublication.Elements.Count; fxStatEffects += fx.ActiveEffects; ++fxStatFrames;
                    if (fxStatsEnabled && fxStatFrames % 600 == 0)
                    {
                        Console.WriteLine($"flow: fxstats frames {fxStatFrames} update+retain {fxStatTicks * 1e6 / System.Diagnostics.Stopwatch.Frequency / 600:F1} us/frame " +
                            $"cpu kcycles median {fxStatSamples.Order().ElementAt(300):F0} p10 {fxStatSamples.Order().ElementAt(60):F0} mean {fxStatSamples.Average():F0} retain-only mean {fxStatRetain / 600 / 1000:F0} {fxStatBytes / 600} B/frame effects {fxStatEffects / 600.0:F1} elements {fxStatElements / 600.0:F1}");
                        fxStatSamples.Clear(); fxStatRetain = 0; fxStatTicks = 0; fxStatBytes = 0; fxStatElements = 0; fxStatEffects = 0;
                    }
                    sound.Pump(milliseconds);
                    if (matchFrames % 600 == 0 && playerDObjs.Comparison is { } derivedComparison)
                        Console.WriteLine("flow: " + derivedComparison);
                    if (matchFrames % 600 == 0)
                        Console.WriteLine($"flow: match frame {matchFrames} level.time {game.level_time} state {host.ConnectionState} catchers 0x{host.Engine.keyCatchers:x} local sessionState {game.Facts(listen.LocalClient).SessionState} team scores {game.LevelI32(GL.level_locals_t.teamScores + 4)} / {game.LevelI32(GL.level_locals_t.teamScores + 8)}" +
                            game.ZombieActorCensus());
                }
                ++Matches;
                foreach (string omission in game.Omissions)
                    Console.WriteLine("flow: omitted " + omission);
                Console.WriteLine($"flow: match {Matches} ended after {matchFrames} frames: {endReason}; team scores {game.LevelI32(GL.level_locals_t.teamScores + 4)} / {game.LevelI32(GL.level_locals_t.teamScores + 8)}");
                // Com_ShutdownInternal's client statements before SV_Shutdown (the live host: T6ContentPlugin.ProcessSessionExit).
                host.ShutdownLocalMatch();
                return true;
            }
            catch (Exception failure)
            {
                // The failure itself first: the shutdown in the finally can throw over it.
                Console.WriteLine("flow: match failed: " + failure);
                // Where the two script VMs stood (a trap names a builtin, not the script that called it).
                try
                {
                    if (level.Request is { Product: T6ProductMode.Zombies } census &&
                        Environment.GetEnvironmentVariable("T6_FLOW_CSC_CENSUS") is { Length: > 0 } censusPath)
                        WriteZombiesClientScriptCensus(censusPath, census);
                    Console.WriteLine("flow: server script at " + T6ClientScriptBuiltinCensusTests.DescribeCodePos(game.inst, database, game.inst.gFs.pos));
                    Console.WriteLine("flow: client script at " + T6ClientScriptBuiltinCensusTests.DescribeCodePos(game.clientInst, database, game.clientInst.gFs.pos));
                }
                catch (Exception describe) { Console.WriteLine("flow: no script position (" + describe.Message + ")"); }
                throw;
            }
            finally
            {
                script.PlayerPose = null;
                script.GameState = null;
                script.Probe = null;
                script.Route = null;
                try { server?.Dispose(); }
                finally
                {
                    try { cgames?.Dispose(); }
                    finally { scriptFx?.Unbind(); fx?.Clear(); }
                    host.Engine.ClientCommands = null;
                    host.ClientViewAngles = null;
                    host.CgameSource = null;
                    try { if (booted) game.G_ShutdownGame(complete: true); }
                    finally
                    {
                        host.Dvars.Dvar_SetBoolFromSource(runningDvar, previouslyRunning, DvarSetSource.Internal);
                        game.ReleaseHostResources();   // the script memory leaves the database, which the client keeps
                    }
                    matchView?.Dispose();
                }
            }
        }
    }

    // The device layer of a headless match (WalkingCharacter.SampleInput's shape): nothing while the UI key catcher owns
    // gameplay input; else the script's movement axes and view change with what the client's bindings hold for the command.
    static T6InputSample ScriptedInput(LuiCodHost host, LuiCodScriptedSession script)
    {
        var (yawLeft, pitchDown) = script.TakeLook();
        if (host.GameplayInputOwned)
        {
            host.ResetClientInput();
            return default;
        }
        var command = host.TakeCommandInput(0);
        var (clientBits, weapon) = T6ClientCommandBridge.Map(command);
        return new(script.MoveForward, script.MoveRight, pitchDown, yawLeft, false, false, false, false, false, false, false,
            clientBits, weapon, command.DirectStanceHeld);
    }

    // DIAGNOSTIC (the state verb): the local player's server-side facts.
    static string DescribePlayer(T6ServerGame game, int slot)
    {
        uint ent = T6GameMemory.Ent(slot), client = T6GameMemory.Client(slot);
        var mem = game.mem;
        float x = mem.F32(ent + GE.r_currentOrigin), y = mem.F32(ent + GE.r_currentOrigin + 4), z = mem.F32(ent + GE.r_currentOrigin + 8);
        uint weapon = mem.U32(client + GL.playerState_s.weapon);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"origin {x:F1} {y:F1} {z:F1} health {mem.I32(ent + GE.health)} score {ProbePlayer(game, slot, "score")} weapon {(weapon == 0 ? "none" : T6BgWeaponsAttach.GetWeaponName(game.WeaponDefs, weapon))} pm_type {mem.I32(client + GL.playerState_s.pm_type)} sessionState {game.Facts(slot).SessionState} level.time {game.level_time} cursorHint {mem.I32(client + GL.playerState_s.cursorHint)} ent {mem.I32(client + GL.playerState_s.cursorHintEntIndex)} string {mem.I32(client + GL.playerState_s.cursorHintString)} buttons 0x{mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits)):x} weaponstate {mem.I32(client + GL.playerState_s.weaponstate)} meleeChargeEnt {mem.I32(client + GL.playerState_s.meleeChargeEnt)} pm_flags 0x{mem.U32(client + GL.playerState_s.pm_flags):x}");
    }

    // DIAGNOSTIC (until probe): score (clientState score_s.score, the script field `score`), health, weapon, pm_type, cursorhint.
    static int scoreMark;
    static readonly Dictionary<string, (string? Last, int Changes)> cycles = [];

    // The entmodel probe's reading: the server entity a script path holds (T6GscProbe's "entity N class 0"), its
    // model (the CS_MODELS configstring of gentity_t.model) and its entity state's weapon; null without an entity.
    static string? ScriptEntityModel(T6ServerGame game, string path)
    {
        string value = T6GscProbe.Read(game.inst, path);
        if (!value.StartsWith("entity ", StringComparison.Ordinal) || !value.EndsWith(" class 0", StringComparison.Ordinal))
            return null;
        uint ent = T6GameMemory.Ent(int.Parse(value[7..^8], System.Globalization.CultureInfo.InvariantCulture));
        ushort model = game.mem.U16(ent + GE.model);
        uint weapon = game.mem.U32(ent + GL.entityState_s.weapon);
        string modelName = model == 0 ? "none" : Encoding.Latin1.GetString(game.sl.SL_ConvertToString(game.sv_configstrings[model + 0x436]));
        return modelName + "/" + (weapon == 0 ? "none" : T6BgWeaponsAttach.GetWeaponName(game.WeaponDefs, weapon));
    }

    internal static string? ProbePlayer(T6ServerGame game, int slot, string key)
    {
        uint ent = T6GameMemory.Ent(slot), client = T6GameMemory.Client(slot);
        var mem = game.mem;
        // The Zombies power-up probes (T6ListenServerFlowHarness.Powerups.cs).
        if (ProbePowerups(game, slot, key) is { } powerupProbe)
            return powerupProbe;
        // The Zombies mystery box move probes (T6ListenServerFlowHarness.MysteryBox.cs).
        if (ProbeMysteryBox(game, slot, key) is { } boxProbe)
            return boxProbe;
        // gsc:<path>: a script variable (T6GscProbe), its spaces as underscores (one word to compare).
        if (key.StartsWith("gsc:", StringComparison.Ordinal))
            return T6GscProbe.Read(game.inst, key[4..]).Replace(' ', '_');
        // configstring:<N>: the server configstring N (decimal or 0x hex; G-B14a: 0x424 CS_VISIONSET_NAKED, 0x425 NIGHT, 0xaf2
        // LASTSTAND) as one word (spaces as underscores, "empty" while unset). configstringset:<N>: "yes" once it is set.
        if (key.StartsWith("configstring:", StringComparison.Ordinal) || key.StartsWith("configstringset:", StringComparison.Ordinal))
        {
            string csNumber = key[(key.IndexOf(':') + 1)..];
            int index = csNumber.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? int.Parse(csNumber.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture)
                : int.Parse(csNumber, System.Globalization.CultureInfo.InvariantCulture);
            string value = game.SV_GetConfigstring(index);
            return key.StartsWith("configstringset:", StringComparison.Ordinal) ? (value.Length != 0 ? "yes" : "no")
                : value.Length == 0 ? "empty" : value.Replace(' ', '_');
        }
        // weaponregistry: "ok" when a registry built the way a remote client builds it (CG_SetupWeaponDef from the weapon configstrings
        // 0x92a.., T6ClientWeaponRegistry) equals the host's in every index, internal name and variant count; else "differs:<first
        // difference>" (G2 B6; Tests/Flow/zm_town_config.txt).
        if (key == "weaponregistry")
        {
            var diff = T6ConfigTests.WeaponRegistryDiff(game);
            return diff.Count == 0 ? "ok" : "differs:" + diff[0].Replace(' ', '_');
        }
        // xbelow:X: "yes" while the player's origin x is below X (which side of a door the player stands on).
        // csc:<path> / csckeys:<path>: the same read in the client script VM (the CSC's level).
        if (key.StartsWith("csc:", StringComparison.Ordinal))
            return T6GscProbe.Read(game.clientInst, key[4..]).Replace(' ', '_');
        if (key.StartsWith("csckeys:", StringComparison.Ordinal))
            return T6GscProbe.Read(game.clientInst, key[8..], keys: true);
        if (key.StartsWith("xbelow:", StringComparison.Ordinal))
            return mem.F32(ent + GE.r_currentOrigin) < float.Parse(key[7..], System.Globalization.CultureInfo.InvariantCulture) ? "yes" : "no";
        // yabove:Y: "yes" while the player's origin y is above Y.
        if (key.StartsWith("yabove:", StringComparison.Ordinal))
            return mem.F32(ent + GE.r_currentOrigin + 4) > float.Parse(key[7..], System.Globalization.CultureInfo.InvariantCulture) ? "yes" : "no";
        // collmap:<targetname>: how the player's hull stands against the DObj collmaps the player's GJK gent query builds for
        // the entities at the named entity's origin (T6ServerGame.DiagnosticCollmapGap): "inside" (overlapping by more than
        // a unit), "touching" (within 4 units), "clear", or "none" (no such entity, or none of them has an admitted collmap).
        // collmapgap:<targetname>: the gap itself.
        if (key.StartsWith("collmap:", StringComparison.Ordinal) || key.StartsWith("collmapgap:", StringComparison.Ordinal))
        {
            float? gap = game.DiagnosticCollmapGap(key[(key.IndexOf(':') + 1)..], slot);
            if (key[0..8] != "collmap:")
                return gap is { } g ? g.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "none";
            return gap switch { null => "none", < -1f => "inside", <= 4f => "touching", _ => "clear" };
        }
        // gjkents:<pad>: the entities of the player's GJK gent query box grown by pad (T6ServerGame.DiagnosticGjkAreaEntities).
        if (key.StartsWith("gjkents:", StringComparison.Ordinal))
            return game.DiagnosticGjkAreaEntities(slot, float.Parse(key[8..], System.Globalization.CultureInfo.InvariantCulture));
        // gjkgeoms:<entity>:<pad>: the entity's collmap geoms near the player (T6ServerGame.DiagnosticCollmapGeoms).
        if (key.StartsWith("gjkgeoms:", StringComparison.Ordinal) && key[9..].Split(':') is [var number, var pad])
            return game.DiagnosticCollmapGeoms(slot, int.Parse(number, System.Globalization.CultureInfo.InvariantCulture),
                float.Parse(pad, System.Globalization.CultureInfo.InvariantCulture));
        // sventity:<targetname>: "yes" while an in-use server entity carries the targetname.
        if (key.StartsWith("sventity:", StringComparison.Ordinal))
            return DescribeEntities(game, key[9..]).Any(line => line.Contains($" targetname '{key[9..]}' ", StringComparison.Ordinal)) ? "yes" : "no";
        // onplatform:<entity>: "yes" while the player stands on that entity: ps.groundEntityNum is it and ps.origin z is at
        // most 2 units below its bounds' top (r.currentOrigin z + r.maxs z, an unrotated brush model). The bounds stand a unit
        // above the top face (a player at rest on Town's lab hatch is 0.88 below them), and a rising platform runs up to a
        // unit (one server frame at 20 units / s) into the hull, as the listen host's commands do not lag level.time
        // (Status/Z-10c.md, F-MOVERFALL.md). Else a description (the ground and z against the top) that names why not.
        if (key.StartsWith("onplatform:", StringComparison.Ordinal))
        {
            int platformNumber = int.Parse(key[11..], System.Globalization.CultureInfo.InvariantCulture);
            uint platform = T6GameMemory.Ent(platformNumber);
            int ground = mem.I32(client + GL.playerState_s.groundEntityNum);
            float z = mem.F32(client + GL.playerState_s.origin + 8);
            float top = mem.F32(platform + GE.r_currentOrigin + 8) + mem.F32(platform + GE.r_maxs + 8);
            return ground == platformNumber && z >= top - 2f ? "yes"
                : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ground_{ground}_z_{z:F2}_top_{top:F2}");
        }
        // score>=N: "yes" once the score reaches N (a score that moves in steps of 10 / 50 can pass a value).
        // perk:<specialty name>: "yes" while the player's ps.perks carries the perk's bit (what setperk 008293b0 sets).
        if (key.StartsWith("perk:", StringComparison.Ordinal))
        {
            BgPerks.Perks_CalculateStringHashes();
            int perk = BgPerks.BG_GetPerkIndexForName(Encoding.Latin1.GetBytes(key[5..]));
            return perk != BgPerks.PERK_COUNT && (mem.U32(client + GL.playerState_s.perks + (uint)(perk >> 5) * 4) >> (perk & 31) & 1) != 0 ? "yes" : "no";
        }
        // scoremark: "yes", and remembers the score; scorespent: the points spent since (the mark minus the score now).
        if (key == "scoremark")
        {
            scoreMark = mem.I32(client + GC.sess_cs + GL.clientState_s.score + GL.score_s.score);
            Console.WriteLine($"flow: score marked at {scoreMark}");
            return "yes";
        }
        if (key == "scorespent")
            return (scoreMark - mem.I32(client + GC.sess_cs + GL.clientState_s.score + GL.score_s.score)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // entmodel:<gsc path>: the model and weapon of the script entity at the path ("<model configstring>/<s.weapon name>",
        // "none" when the path holds no entity): the mystery box's weapon model after useweaponmodel.
        if (key.StartsWith("entmodel:", StringComparison.Ordinal))
            return ScriptEntityModel(game, key[9..]) ?? "none";
        // entanim:<entity>: the server entity's eType, solid and the script-mover animation BG_ScriptMoverAnim_SetupServerEntity
        // (0040c0e0) packs into entityState_s.un2 (eType 6: tree +1, anim +2; eType 0xe: tree +3, anim +4).
        if (key.StartsWith("entanim:", StringComparison.Ordinal))
        {
            uint animEnt = T6GameMemory.Ent(int.Parse(key[8..], System.Globalization.CultureInfo.InvariantCulture));
            uint un2 = animEnt + (uint)(GL.gentity_t.s + GL.entityState_s.un2);
            ushort eType = mem.U16(animEnt + GE.s_eType);
            uint solid = mem.U32(animEnt + (uint)(GL.gentity_t.s + GL.entityState_s.solid));
            return System.FormattableString.Invariant(
                $"eType_{eType}_solid_0x{solid:x}_tree_{mem.U8(un2 + (eType == 6 ? 1u : 3u))}_anim_{mem.U16(un2 + (eType == 6 ? 2u : 4u))}") +
                "_names_" + game.DiagnosticScriptModelTreeNames(mem.U8(un2 + (eType == 6 ? 1u : 3u)));
        }
        // zbpiece:<gsc path>:<piece>: the zbarrier at the path, that piece's entity-state record (the packed flags byte at +0x58
        // and anim-time byte at +0x59, piece * 2: what the client's CG_ZBarrier reads; flag 0x10 is the box-rise logic) and its
        // server state byte (+0x22c, piece * 8): "flags_0xNN_anim_N_state_N", "none" without a zbarrier entity.
        // zbrise:<gsc path>:<piece>: "rising" while the piece runs the box-rise logic (flag 0x10) opening (state 1) with its
        // anim time between 1 and 254, "risen" once open (state 2) at 255, else "no".
        if (key.StartsWith("zbrise:", StringComparison.Ordinal) &&
            ProbePlayer(game, slot, "zbpiece:" + key[7..]) is { } record && record != "none")
        {
            string[] f = record.Split('_');
            int flags = Convert.ToInt32(f[1], 16), anim = int.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture), state = int.Parse(f[5], System.Globalization.CultureInfo.InvariantCulture);
            return (flags & 0x10) == 0 ? "no" : state == 1 && anim is > 0 and < 255 ? "rising" : state == 2 && anim == 255 ? "risen" : "no";
        }
        if (key.StartsWith("zbpiece:", StringComparison.Ordinal) && key.LastIndexOf(':') is var pieceColon and > 8)
        {
            string value = T6GscProbe.Read(game.inst, key[8..pieceColon]);
            if (!value.StartsWith("entity ", StringComparison.Ordinal) || !value.EndsWith(" class 0", StringComparison.Ordinal))
                return "none";
            uint barrier = T6GameMemory.Ent(int.Parse(value[7..^8], System.Globalization.CultureInfo.InvariantCulture));
            if (mem.U16(barrier + GE.s_eType) != 20)
                return "none";
            uint piece = uint.Parse(key[(pieceColon + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            return $"flags_0x{mem.U8(barrier + 0x58 + piece * 2):x2}_anim_{mem.U8(barrier + 0x59 + piece * 2)}_state_{mem.U8(barrier + 0x22c + piece * 8)}";
        }
        if (key.StartsWith("score>=", StringComparison.Ordinal))
            return mem.I32(client + GC.sess_cs + GL.clientState_s.score + GL.score_s.score) >= int.Parse(key[7..], System.Globalization.CultureInfo.InvariantCulture) ? "yes" : "no";
        // actorwithin:D: "yes" while the nearest live actor (the nearestactor probe's) is within D units of the player in 2D.
        if (key.StartsWith("actorwithin:", StringComparison.Ordinal))
        {
            string[] at = game.NearestLiveActorAimPoint(ent).Split(' ');
            if (at.Length != 3)
                return "no";
            float dx = float.Parse(at[0], System.Globalization.CultureInfo.InvariantCulture) - mem.F32(ent + GE.r_currentOrigin);
            float dy = float.Parse(at[1], System.Globalization.CultureInfo.InvariantCulture) - mem.F32(ent + GE.r_currentOrigin + 4);
            float limit = float.Parse(key[12..], System.Globalization.CultureInfo.InvariantCulture);
            return dx * dx + dy * dy <= limit * limit ? "yes" : "no";
        }
        return key switch
        {
            "score" => mem.I32(client + GC.sess_cs + GL.clientState_s.score + GL.score_s.score).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "health" => mem.I32(ent + GE.health).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "weapon" => mem.U32(client + GL.playerState_s.weapon) is var w && w != 0 ? T6BgWeaponsAttach.GetWeaponName(game.WeaponDefs, w) : "none",
            "pm_type" => mem.I32(client + GL.playerState_s.pm_type).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "weaponstate" => mem.I32(client + GL.playerState_s.weaponstate).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "cursorhint" => mem.I32(client + GL.playerState_s.cursorHint).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "nearestactor" => game.NearestLiveActorAimPoint(ent),
            // nearestactor3d: the same aim point for the nearest live actor in 3D (not a roof actor straight above).
            "nearestactor3d" => game.NearestLiveActorAimPoint(ent, spatial: true),
            // nearestplayer: the nearest other live player's aim point; svcorpses: the player corpses (T6ServerGame.DiagnosticPlayerCorpses).
            "nearestplayer" => game.NearestLivePlayerAimPoint(ent),
            "svcorpses" => game.DiagnosticPlayerCorpses(),
            _ => null,
        };
    }

    // DIAGNOSTIC (until probe): the client's LUI HUD. luimaterials:<text>: the materials of the visible LUI elements (alpha
    // above 0.01 down the tree, a non-empty rectangle) whose name contains the text, in tree order, joined by commas ("none").
    // perks: how many perk icons the Zombies HUD shows (visible elements drawing one of the specialty_*_zombies materials the
    // perk area's icons use).
    static string? ProbeHud(LuiCodHost host, string key)
    {
        if (key.StartsWith("luimaterials:", StringComparison.Ordinal))
            return VisibleLuiMaterials(host).Where(n => n.Contains(key[13..], StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } names
                ? string.Join(',', names) : "none";
        if (key == "perks")
            return VisibleLuiMaterials(host).Count(IsZombiePerkIcon).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    static bool IsZombiePerkIcon(string material) =>
        material.StartsWith("specialty_", StringComparison.Ordinal) && material.EndsWith("_zombies", StringComparison.Ordinal);

    // The material names (Material.info.name, the material's first word) of the visible LUI elements under UIRootFull and
    // UIRoot0, walked as LuiCodScriptedSession.VisibleTexts walks them.
    static List<string> VisibleLuiMaterials(LuiCodHost host)
    {
        var names = new List<string>();
        if (!host.IsRunning || T6.Content.Lui.Lui.Assets is not { } assets)
            return names;
        using (host.Enter())
        {
            var m = HksVm.Current.Memory;
            uint L = T6.Content.Lui.Lui.LUI_luaVM;
            if (L == 0)
                return names;
            void Walk(uint e, float alpha)
            {
                alpha *= m.F32(e + T6.Content.Hks.HL.LUIElement.alpha);
                if (alpha <= 0.01f)
                    return;
                uint material = m.U32(e + T6.Content.Hks.HL.LUIElement.material);
                float l = m.F32(e + T6.Content.Hks.HL.LUIElement.pixelLeft), t = m.F32(e + T6.Content.Hks.HL.LUIElement.pixelTop);
                float r = m.F32(e + T6.Content.Hks.HL.LUIElement.pixelRight), b = m.F32(e + T6.Content.Hks.HL.LUIElement.pixelBottom);
                if (material != 0 && r > l && b > t)
                    names.Add(Encoding.Latin1.GetString(assets.ZoneCString(assets.ZoneU32(material))));
                for (uint c = m.U32(e + T6.Content.Hks.HL.LUIElement.firstChild); c != 0; c = m.U32(c + T6.Content.Hks.HL.LUIElement.nextSibling))
                    Walk(c, alpha);
            }
            foreach (string rootName in (ReadOnlySpan<string>)["UIRootFull", "UIRoot0"])
            {
                uint root = T6.Content.Lui.Lui.LUI_GetRootElement(L, Encoding.ASCII.GetBytes(rootName));
                if (root != 0)
                    Walk(root, 1.0f);
            }
        }
        return names;
    }

    // DIAGNOSTIC (until probe): the client's view of the entities. clentat:X:Y: "yes" while the admitted snapshot carries an
    // entity whose origin is within 2 units of (X, Y) in 2D (the received model scene composes from these entities only).
    // clmodels:X:Y:R: the client script movers (the client script's fake entities of eType 6) within R of (X, Y) in 2D, as
    // "<entity>=<model configstring>" in entity order ("none"). clcycle>=N:X:Y:R: "yes" once that list has changed N times since
    // the key was first polled (each change is logged); polled every frame while an until waits, it counts what a client script
    // or the client engine cycles through there: the mystery box's weapon model, a fake entity zbarrier_piece_box_rise_logic
    // (t6zm 00578240) spawns and switches at each "switch" notetrack (SwitchZombieBoxWeapon 004f2d20). That client zbarrier owner
    // is not ported yet (Status/Z-04a.md): the probe reads "none" until it is.
    static string? ProbeClientEntities(T6ClientScriptWorld world, LuiCodHost host, string key)
    {
        if (key.StartsWith("clmodels:", StringComparison.Ordinal))
            return ClientModelsNear(world, host, key[9..]);
        // clcorpses: the client's actor corpse records, their DObj and tree leaves (T6ClientScriptWorld.DiagnosticActorCorpses).
        if (key == "clcorpses")
            return world.DiagnosticActorCorpses();
        // clentanim:<entity>: the client's script-model tree list, the packet's script-mover animation and cent->tree.
        if (key.StartsWith("clentanim:", StringComparison.Ordinal))
            return world.DiagnosticScriptMoverAnim(int.Parse(key[10..], System.Globalization.CultureInfo.InvariantCulture));
        if (key.StartsWith("clcycle>=", StringComparison.Ordinal) && key.IndexOf(':') is var colon and > 9)
        {
            string area = key[(colon + 1)..], now = ClientModelsNear(world, host, area);
            if (!cycles.TryGetValue("cl:" + area, out var seen))
                cycles["cl:" + area] = seen = (now, 0);
            else if (now != seen.Last)
            {
                cycles["cl:" + area] = seen = (now, seen.Changes + 1);
                Console.WriteLine($"flow: client models near {area} -> {now} (change {seen.Changes})");
            }
            return seen.Changes >= int.Parse(key[9..colon], System.Globalization.CultureInfo.InvariantCulture) ? "yes" : "no";
        }
        if (!key.StartsWith("clentat:", StringComparison.Ordinal))
            return null;
        string[] xy = key[8..].Split(':');
        var at = new System.Numerics.Vector2(float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture),
            float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
        return world.PacketEntities.Any(e => System.Numerics.Vector2.Distance(new(e.Origin.X, e.Origin.Y), at) <= 2f) ? "yes" : "no";
    }

    static string ClientModelsNear(T6ClientScriptWorld world, LuiCodHost host, string area)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        string[] xyr = area.Split(':');
        var at = new System.Numerics.Vector2(float.Parse(xyr[0], invariant), float.Parse(xyr[1], invariant));
        float radius = float.Parse(xyr[2], invariant);
        var names = new List<string>();
        for (int number = T6ClientFakeEntities.FirstEntity; number < T6ClientFakeEntities.FirstEntity + T6ClientFakeEntities.Capacity; ++number)
        {
            if (world.FakeEntities.FindEntity(number) is not { } entity ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)) != 6)
                continue;
            if (System.Numerics.Vector2.Distance(new(entity.Origin.X, entity.Origin.Y), at) > radius)
                continue;
            int index = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index));
            names.Add($"{number}={(index > 0 ? Encoding.Latin1.GetString(host.Engine.gameState.Get(0x436 + index)) : index.ToString(invariant))}");
        }
        return names.Count == 0 ? "none" : string.Join(',', names);
    }

    // DIAGNOSTIC (until probe): the client prediction against the server (CG_PredictionOk's input). predreset: "yes", and the
    // counts below start again; predcorrections: the snapshots since then whose acknowledged command the client had predicted
    // to another origin than the server's; predcompared: the snapshots compared since then (predcompared>=N: "yes" once N);
    // predmatch: "yes" while the last snapshot's prediction error is zero; predorigin: the predicted origin; prederrmax: the
    // largest error so far.
    // DIAGNOSTIC probes of the per-cgame owner mount (T6CgameOwnerMount): "cgames" is how many cgames this match mounted
    // (2 after a non-fast map_restart), "cgamemounted" whether the current cgame holds this host's DObj and CSC FX owners.
    static string? ProbeCgames(T6CgameOwnerMount mounts, T6ClientConnection listen, T6ClientScriptFx? scriptFx, string key) => key switch
    {
        "cgames" => mounts.Mounts.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "cgamemounted" => listen.ClientScriptWorld is { } current && mounts.IsMounted(current) &&
            ReferenceEquals(scriptFx, current.ScriptFx) && current.ScriptFx.Bound ? "yes" : "no",
        _ => null,
    };

    // CG_Shutdown's release of one cgame's harness owners (once).
    sealed class CgameRelease(Action release) : IDisposable
    {
        bool released;
        public void Dispose()
        {
            if (released) return;
            released = true;
            release();
        }
    }

    static string? ProbePrediction(T6ClientConnection listen, string key, ref (int Corrections, int Comparisons) since)
    {
        var prediction = listen.Prediction;
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (key.StartsWith("predcompared>=", StringComparison.Ordinal))
            return prediction.PredictionComparisons - since.Comparisons >= int.Parse(key[14..], invariant) ? "yes" : "no";
        switch (key)
        {
            case "predreset":
                since = (prediction.PredictionCorrections, prediction.PredictionComparisons);
                Console.WriteLine($"flow: prediction counts reset at {prediction.PredictionCorrections} corrections / {prediction.PredictionComparisons} compared");
                return "yes";
            case "predcorrections":
                return (prediction.PredictionCorrections - since.Corrections).ToString(invariant);
            case "predcompared":
                return (prediction.PredictionComparisons - since.Comparisons).ToString(invariant);
            case "predmatch":
                return prediction.PredictionError == System.Numerics.Vector3.Zero ? "yes" : "no";
            case "predorigin":
                return prediction.Predicted is { } p ? string.Create(invariant, $"{p.Origin.X:F3}_{p.Origin.Y:F3}_{p.Origin.Z:F3}") : null;
            case "prederrmax":
                return prediction.PredictionErrorMax.ToString("F4", invariant);
            default:
                return null;
        }
    }

    // NOT RETAIL (the route verb): a walking route over the level's pathnode graph (gameWorldMp.path: node origins and their
    // links' fDist), A* from the node nearest the player to the node nearest the point (3D, no visibility test), as the node
    // origins' (x, y). Navigation for the scripted player only; nothing of the game reads it.
    internal static IReadOnlyList<(float X, float Y)>? PathNodeRoute(T6ServerGame game, System.Numerics.Vector3 from, float x, float y)
    {
        var zone = game.Database.LevelZone;
        var world = zone?.OfType(XAssetType.GameWorldMp).FirstOrDefault();
        if (world == null)
            return null;
        var m = game.Database.Memory;
        uint path = world.Header + (uint)L.GameWorldMp.path;
        int count = m.I32(path + (uint)L.PathData.nodeCount);
        uint nodes = m.U32(path + (uint)L.PathData.nodes);
        if (count <= 0 || nodes == 0)
            return null;
        System.Numerics.Vector3 Origin(int n)
        {
            uint o = nodes + (uint)(n * L.pathnode_t.Size) + (uint)L.pathnode_constant_t.vOrigin;
            return new(m.F32(o), m.F32(o + 4), m.F32(o + 8));
        }
        int Nearest(System.Numerics.Vector3 p)
        {
            int best = -1;
            float bestDistance = float.MaxValue;
            for (int n = 0; n < count; ++n)
            {
                float d = System.Numerics.Vector3.DistanceSquared(Origin(n), p);
                if (d < bestDistance) { bestDistance = d; best = n; }
            }
            return best;
        }
        System.Numerics.Vector3 target = new(x, y, from.Z);
        int start = Nearest(from), goal = Nearest(target);
        var cost = new Dictionary<int, float> { [start] = 0 };
        var previous = new Dictionary<int, int>();
        var open = new PriorityQueue<int, float>();
        open.Enqueue(start, 0);
        while (open.TryDequeue(out int node, out _))
        {
            if (node == goal)
                break;
            uint constant = nodes + (uint)(node * L.pathnode_t.Size);
            int links = m.U16(constant + (uint)L.pathnode_constant_t.totalLinkCount);
            uint link = m.U32(constant + (uint)L.pathnode_constant_t.Links);
            for (int i = 0; i < links && link != 0; ++i)
            {
                uint l = link + (uint)(i * L.pathlink_s.Size);
                int next = m.U16(l + (uint)L.pathlink_s.nodeNum);
                if (next >= count)
                    continue;
                float c = cost[node] + m.F32(l + (uint)L.pathlink_s.fDist);
                if (cost.TryGetValue(next, out float known) && known <= c)
                    continue;
                cost[next] = c;
                previous[next] = node;
                open.Enqueue(next, c + System.Numerics.Vector3.Distance(Origin(next), Origin(goal)));
            }
        }
        if (!cost.ContainsKey(goal))
            return null;
        var waypoints = new List<(float X, float Y)>();
        for (int n = goal; ; n = previous[n])
        {
            var o = Origin(n);
            waypoints.Add((o.X, o.Y));
            if (n == start)
                break;
        }
        waypoints.Reverse();
        return waypoints;
    }

    // DIAGNOSTIC (T6_FLOW_NODES=X,Y,R): the level's pathnodes within R units of (X, Y) in 2D, with their origins and links
    // (where a gameplay script's route can lead: the route verb picks nodes by 3D distance from the player's height).
    static IEnumerable<string> DescribePathNodes(T6ServerGame game, string filter)
    {
        float[] f = filter.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var world = game.Database.LevelZone?.OfType(XAssetType.GameWorldMp).FirstOrDefault();
        if (world == null)
            yield break;
        var m = game.Database.Memory;
        uint path = world.Header + (uint)L.GameWorldMp.path;
        int count = m.I32(path + (uint)L.PathData.nodeCount);
        uint nodes = m.U32(path + (uint)L.PathData.nodes);
        for (int n = 0; n < count && nodes != 0; ++n)
        {
            uint constant = nodes + (uint)(n * L.pathnode_t.Size);
            uint o = constant + (uint)L.pathnode_constant_t.vOrigin;
            float x = m.F32(o), y = m.F32(o + 4), z = m.F32(o + 8);
            if ((x - f[0]) * (x - f[0]) + (y - f[1]) * (y - f[1]) > f[2] * f[2])
                continue;
            int links = m.U16(constant + (uint)L.pathnode_constant_t.totalLinkCount);
            uint link = m.U32(constant + (uint)L.pathnode_constant_t.Links);
            var linked = new List<int>();
            for (int i = 0; i < links && link != 0; ++i)
                linked.Add(m.U16(link + (uint)(i * L.pathlink_s.Size) + (uint)L.pathlink_s.nodeNum));
            yield return System.FormattableString.Invariant($"{n} {x:F0} {y:F0} {z:F0} links {string.Join(' ', linked)}");
        }
    }

    // DIAGNOSTIC (T6_FLOW_FX_DUMP): the captured definition of every FX asset whose name contains the filter, element by
    // element (type, flags, life, fades, visuals, sound, children). Read only.
    static IEnumerable<string> DescribeFx(XAssetDatabase database, T6UiAssets assets, T6FxGraph graph, string filter)
    {
        var memory = database.Memory;
        var described = new HashSet<uint>();
        IEnumerable<string> DescribeMaterial(uint material)
        {
            if (material == 0 || !described.Add(material)) yield break;
            T6FxMaterials? captured = null; string? failure = null;
            try { captured = T6FxMaterials.Capture(assets, [material], 3); }
            catch (Exception error) { failure = error.Message; }
            if (captured is null) { yield return $"    material '{MaterialName(material)}': capture failed: {failure}"; yield break; }
            if (!captured.Captured.TryGetValue(material, out var source))
            { yield return $"    material '{MaterialName(material)}': no emissive technique (retail skips its draw)"; yield break; }
            yield return $"    material '{source.Name}' techset '{source.TechniqueSet}' technique '{source.TechniqueName}' flags 0x{source.TechniqueFlags:x} gameFlags 0x{source.GameFlags:x} passes {source.Passes.Count}";
            foreach (var pass in source.Passes)
            {
                var arguments = pass.Dynamic.Concat(pass.Stable).ToArray();
                string codeConstants = string.Join(',', arguments.Where(a => a.Type is T6MaterialArgumentType.CodeVertexConst or T6MaterialArgumentType.CodePixelConst)
                    .Select(a => $"{(a.Type == T6MaterialArgumentType.CodeVertexConst ? "vs" : "ps")}{a.Value & 0xffff}"));
                string codeSamplers = string.Join(',', arguments.Where(a => a.Type == T6MaterialArgumentType.CodePixelSampler).Select(a => a.Value.ToString()));
                string images = string.Join(',', arguments.Where(a => a.Type == T6MaterialArgumentType.MaterialPixelSampler).Select(a => a.Texture?.ImageName ?? "?"));
                yield return $"      pass loadBits 0x{pass.LoadBits0:x8}/0x{pass.LoadBits1:x} vs {pass.Vertex.Name} ps {pass.Pixel.Name} codeConstants [{codeConstants}] codeSamplers [{codeSamplers}] images [{images}]";
            }
        }
        string MaterialName(uint material) => material == 0 ? "0" : memory.CString(memory.U32(material + (uint)L.Material.info + (uint)L.MaterialInfo.name));
        string Child(uint header) => header == 0 ? "-" : graph.Effects.TryGetValue(header, out var child) ? child.Name : $"0x{header:x}";
        int matched = 0;
        foreach (var effect in graph.Effects.Values.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name))
        {
            ++matched;
            yield return $"fx '{effect.Name}' flags 0x{effect.Flags:x} priority {effect.Priority} looping {effect.LoopingCount} oneShot {effect.OneShotCount} " +
                $"emission {effect.EmissionCount} loopingLife {effect.LoopingLife} nonLoopingLife {effect.NonLoopingLife} occlusion {effect.OcclusionSize} elements {effect.Elements.Length}";
            foreach (var element in effect.Elements)
            {
                string visuals = element.Type == 10 ? string.Join('|', element.SoundVisuals)
                    : element.Type == 12 ? string.Join('|', element.AssetVisuals.Select(Child))
                    : element.Type is 7 or 8 or 9 ? string.Join('|', element.AssetVisuals.Select(v => $"0x{v:x}"))
                    : string.Join('|', element.AssetVisuals.Select(MaterialName));
                yield return $"  element{element.Index} type {element.Type} flags 0x{element.Flags:x} sort {element.SortOrder} lighting {element.LightingFraction} " +
                    $"spawn {element.Spawn} delay {element.Delay} life {element.Life} spawnRange {element.SpawnRange} fadeIn {element.FadeIn} fadeOut {element.FadeOut} " +
                    $"gravity {element.Gravity} atlas {element.Atlas} velIntervals {element.VelocityIntervals} visIntervals {element.VisualIntervals} " +
                    $"emitDistance {element.EmitDistance} alphaFade {element.AlphaFadeTime} pivot {element.Pivot} widths {element.BillboardWidths} " +
                    $"visuals [{visuals}] sound '{element.SpawnSound}' onImpact {Child(element.OnImpact)} onDeath {Child(element.OnDeath)} " +
                    $"emitted {Child(element.Emitted)} attached {Child(element.Attached)}";
                foreach (var sample in element.Visuals)
                    yield return $"    visual base {sample.Base} amplitude {sample.Amplitude}";
                if (element.Type is <= 6 or 11)
                    foreach (uint material in element.AssetVisuals)
                        foreach (string line in DescribeMaterial(material)) yield return line;
            }
        }
        if (matched == 0) yield return $"fx '{filter}': no captured definition";
    }

    // DIAGNOSTIC (T6_FLOW_ENTS): every in-use entity whose classname, targetname or script_noteworthy contains the filter.
    static IEnumerable<string> DescribeEntities(T6ServerGame game, string filter)
    {
        var mem = game.mem;
        string Str(uint ent, int field) => mem.U16(ent + (uint)field) is var id && id != 0 ? Encoding.Latin1.GetString(game.sl.SL_ConvertToString(id)) : "";
        for (int i = 0; i < game.level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            string classname = Str(ent, GE.classname), targetname = Str(ent, GE.targetname), noteworthy = Str(ent, GE.script_noteworthy);
            if (!filter.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(f => classname.Contains(f, StringComparison.OrdinalIgnoreCase) ||
                    targetname.Contains(f, StringComparison.OrdinalIgnoreCase) || noteworthy.Contains(f, StringComparison.OrdinalIgnoreCase)))
                continue;
            yield return System.FormattableString.Invariant(
                $"{i} {classname} targetname '{targetname}' noteworthy '{noteworthy}' origin {mem.F32(ent + GE.r_currentOrigin):F1} {mem.F32(ent + GE.r_currentOrigin + 4):F1} {mem.F32(ent + GE.r_currentOrigin + 8):F1} angles {mem.F32(ent + GE.r_currentAngles):F1} {mem.F32(ent + GE.r_currentAngles + 4):F1} {mem.F32(ent + GE.r_currentAngles + 8):F1} contents 0x{mem.U32(ent + GE.r_contents):x} linked {mem.U8(ent + GE.r_linked)}");
        }
    }

    // One client frame as the live client runs it (T6Client.Frame): Com_Frame's commands and Live / party frames, the screen
    // field's LUI into the recording sink, then Com_Frame's front-end menu (the once-per-LUI-state UI_SetActiveMenu).
    static void ClientFrame(LuiCodHost host, LuiRenderRecordingSink sink, int clock)
    {
        T6Online.Pump();   // the online completions and events run inside the frame (T6Client.Frame)
        sink.Commands.Clear();
        host.ComFrame(clock);
        host.DrawScreenField(clock);
        host.ComFrameTail();
        host.CommandBuffer.Clear();
    }

    static string DvarString(T6ServerGame game, string name) =>
        Encoding.Latin1.GetString(T6.Content.LuiCod.Dvars.Dvar_GetString(game.Dvars.Dvar_FindVar(name)));

    // The DIAGNOSTIC DObj owner: an entity has a DObj when its composition is known (a client script entity's own models, a
    // missile's projectile model, the models the world describes to the received model scene, a player / corpse / item's
    // received composition as the live T6RemotePlayerPresentation holds it); no tag resolves.
    static void BindDiagnosticDObjs(T6ClientScriptWorld world, T6ServerGame game, T6PlayerDObjCompositions players)
    {
        Dictionary<int, (int Generation, uint[] Models)>? received = null;
        object? receivedSnapshot = null;
        uint[]? Models(T6ClientDObjDispatch.Owner owner)
        {
            if (world.FakeEntities.FindEntity(owner.Entity) != null) return world.ClientScriptEntityModels(owner.Entity);
            uint[]? models = null;
            // CG_Player / CG_Corpse / CG_Item's DObj (T6RemotePlayerPresentation.DObjModels' non-missile arm).
            if (players.DObjModels(owner.Entity, owner.Generation, owner.Predicted, game.Database) is { } presented) return presented;
            if (world.FindPacketEntity(owner.Entity) is { } missile &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(missile.Image.AsSpan(GL.entityState_s.eType)) == 4)
            {
                uint weapon = T6MissilePresentation.ResolveWeapon(new(owner.Entity, missile.Generation, missile.Image, false, 0, null), game.WeaponDefs);
                uint projectile = game.WeaponDefs.Def(weapon).projectileModel;
                if (projectile != 0) return [projectile];
            }
            // The received compositions of one admitted snapshot, captured once for it (their model lists change only
            // with the entity states a snapshot brings).
            if (!ReferenceEquals(receivedSnapshot, world.SnapshotIdentity) || received is null)
            {
                var captured = new Dictionary<int, (int Generation, uint[] Models)>();
                world.CaptureOwnedReceivedModels(description =>
                {
                    if (description.Models.Length != 0)
                        captured[description.Entity] = (description.Generation, description.Models.Select(model => model.Header).ToArray());
                }, _ => default);
                received = captured;
                receivedSnapshot = world.SnapshotIdentity;
            }
            if (received.TryGetValue(owner.Entity, out var composition) && composition.Generation == owner.Generation)
                models = composition.Models;
            return models;
        }
        // DIAGNOSTIC (T6_FLOW_ASKS=1): the received scene's validity ask at the places the live scene is asked (T6ReceivedSceneAskProbe).
        var probe = T6ReceivedSceneAskProbe.Enabled ? new T6ReceivedSceneAskProbe(world) : null;
        T6ClientCompletedEntityPoses.Pose? AskPose(int entity) { probe!.Ask("pose"); return null; }
        bool Owned(int entity, bool predicted) => !predicted && world.FindCGameModelEntity(entity) is { } owned &&
            T6ClientScriptWorld.OwnsReceivedModel(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(owned.Image.AsSpan(GL.entityState_s.eType)));
        if (probe is not null)
            foreach (int type in new[] { 0, 6, T6ClientTurret.EntityType, T6ClientScriptWorld.ActorEntityType, T6ClientScriptWorld.ActorCorpseEntityType })
                world.CompletedEntityPoses.RegisterOwner(type, (entity, generation) => world.EvaluateUnlinkedReceivedPose(entity, generation) ?? AskPose(entity));
        world.DObjs.Bind(request => { if (probe is not null && Owned(request.Entity, request.Predicted)) probe.Ask("capture"); return default; });
        // Client script entities, players, corpses, items and actors report a DObj when their composition is known, and so does an
        // entity whose composition the received model scene owns (general entities, script movers, turrets: the live
        // T6ReceivedCgameModelScene's Exists): a script model's collmap is in the client's GJK player query
        // (T6ClientGjkEntities.cs) and its DObjGeomTraceline arm in CG_PointTraceToEntity (T6ClientDObjTrace.cs), as live.
        // A missile reports none here: a locational client trace passes it as an entity without one.
        world.DObjs.BindExistence(owner =>
        {
            if (probe is not null && Owned(owner.Entity, owner.Predicted)) probe.Ask("exists");
            if (world.FakeEntities.FindEntity(owner.Entity) != null) return Models(owner) is { Length: > 0 };
            return world.FindPacketEntity(owner.Entity) is { } packet &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Image.AsSpan(GL.entityState_s.eType)) is var type &&
                (type is 1 or 2 or 3 or T6ClientScriptWorld.ActorEntityType or T6ClientScriptWorld.ActorCorpseEntityType ||
                    T6ClientScriptWorld.OwnsReceivedModel(type)) &&
                Models(owner) is { Length: > 0 };
        });
        world.DObjs.BindModels(owner =>
        {
            if (probe is not null && Owned(owner.Entity, owner.Predicted)) probe.Ask("models");
            return Models(owner);
        });
        // A player / corpse DObj's composition for its link bounds (DObjCalcBounds), as the presentation received it.
        world.DObjs.BindCompositions(owner => players.Composed(owner.Entity, owner.Generation, owner.Predicted, game.Database));
    }

    static T6FxCollisionWorld CaptureCollision(T6ServerGame game)
    {
        var zone = game.Database.LevelZone ?? throw new InvalidDataException("No authored level collision zone.");
        var entry = zone.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).FirstOrDefault()
            ?? throw new InvalidDataException("No authored source clipmap.");
        int triangles = zone.I32(entry.Header + L.clipMap_t.triCount);
        uint edgeTable = zone.U32(entry.Header + L.clipMap_t.triEdgeIsWalkable);
        if (triangles < 0 || (triangles != 0 && edgeTable == 0)) throw new InvalidDataException("Invalid source CM edge table.");
        return new T6FxCollisionWorld(game.LevelCollision.ClipMapBlob,
            triangles == 0 ? [] : zone.Bytes(edgeTable, checked((triangles * 3 + 7) / 8)));
    }
}
