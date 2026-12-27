using T6.Content;
using T6.Content.LuiCod;
using Ferrite.Managed;

namespace T6.Game;

// ============================================================================
// The live listen server: boots the server game inside the running client process (the default play path) and joins the local client.
// It is the glue between the plugin's live client (T6ContentPlugin.LiveSession: the LUI host, the database with the level's zones) and
// T6ListenServer (the loop). T6_LISTEN_SERVER=0 explicitly opts into the movement-only diagnostic.
//
// Boot, in retail order (the same bootstrap as the headless server, Server/T6ServerHeadless.cs): the server environment over the host
// (T6ServerBoot), the game, Scr_InitSystemBoot, SV_SpawnServer(map) (G_InitGame: the level's entities, the gametype and level scripts);
// then the host-side wiring the HUD lane lists (Docs/T6ServerGame.md "Live loop / host checklist"): the session services, the cgame HUD
// receiver as the client's CgameSource, the weapon gates, the client command sink (`cmd` / menu responses), and the local client's
// join (SV_DirectConnect -> ClientConnect, the gamestate, SV_ClientEnterWorld -> ClientBegin) with its gamer profile as the stats
// buffer. The gametype scripts spawn the player when the UI's team and class menus are answered.
// ============================================================================

internal static class T6ListenServerHost
{
    static bool waitingLogged;
    static bool waitingForMapLogged;

    /// <summary>Normal play runs the server game. Set T6_LISTEN_SERVER=0 for an explicit movement-only probe.</summary>
    public static bool Requested => Environment.GetEnvironmentVariable("T6_LISTEN_SERVER") != "0";

    /// <summary>
    /// The frame's view the LUI reads (the compass map and icons: cg->refdef.vieworg +0x4d8c4, refdefViewAngles +0x648f0, the
    /// entity containers' projection): CG_CalcViewValues' refdef of <paramref name="view"/>, replaced by the engine's rendered
    /// camera (<paramref name="renderedCamera"/>) once one exists. The player marker uses client prediction. The live host and
    /// the headless flow harness (which has no rendered camera) publish through this one routine.
    /// </summary>
    internal static void PublishView(T6CgView view, T6ClientConnection? listen, LuiCodCgame target, MinimalViewInfo? renderedCamera)
    {
        if (listen is not null)
            CgameSnapshotFeed.PublishPredicted(listen.Prediction, target);
        target.refdefVieworg[0] = view.Vieworg.X;
        target.refdefVieworg[1] = view.Vieworg.Y;
        target.refdefVieworg[2] = view.Vieworg.Z;
        target.refdefViewAngles[0] = view.RefdefViewAngles.X;
        target.refdefViewAngles[1] = view.RefdefViewAngles.Y;
        target.refdefViewAngles[2] = view.RefdefViewAngles.Z;
        target.renderingThirdPersonMode = view.RenderingThirdPerson;   // cg.renderingThirdPerson (+0x480a0)
        if (renderedCamera is { } pov)
        {
            target.refdefVieworg[0] = pov.Location.X;
            target.refdefVieworg[1] = pov.Location.Y;
            target.refdefVieworg[2] = pov.Location.Z;
            target.refdefViewAngles[0] = pov.Rotation.Pitch;
            target.refdefViewAngles[1] = pov.Rotation.Yaw;
            target.refdefViewAngles[2] = pov.Rotation.Roll;
        }
        // cg.refdef.viewaxis (+0x4d8d4): AnglesToAxis of the frame's refdefViewAngles (the directional hit indicator).
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(target.refdefViewAngles, target.refdefViewaxis);
        // cg.refdef.tanHalfFovX / Y (+0x4d8b0 / +0x4d8b4) and fov_x (+0x4d8c0): CG_CalcFov's (the entity
        // container's projection 0058ad80 and distance scale 0098d210).
        target.refdefTanHalfFovX = view.TanHalfFovX;
        target.refdefTanHalfFovY = view.TanHalfFovY;
        target.refdefFovX = view.FovX;
        target.positionToAds = view.PositionToAds;
    }

    /// <summary>The NOT RETAIL _globallogic stand-in folder: T6_STANDIN, else standin/ in the project's GAME root (main/standin,
    /// main/README.md), else main/standin above the loaded gameplay assembly, then the application directory.</summary>
    internal static string? StandinRoot(Action<string>? log = null) => T6ScriptAssetDiscovery.StandinRoot(
        Environment.GetEnvironmentVariable("T6_STANDIN"), T6ContentPlugin.CurrentGameRoot,
        typeof(T6ListenServerHost).Assembly.Location, AppContext.BaseDirectory, log);

    /// <summary>
    /// Boots the server and joins the local client; null (reported) when no live client session exists yet (the level has not been handed
    /// over, retry is set) or the boot fails. <paramref name="clientWorld"/> is the world the local prediction traces (the Ferrite world),
    /// <paramref name="cg"/> the view driver whose cg_t the HUD gates read.
    /// </summary>
    public static T6ListenServer? Start(IT6PmoveWorld clientWorld, Func<byte[]> clipMapBlob, T6CgViewDriver cg, Action<string> log, out bool retry)
    {
        retry = false;
        T6LiveSession? session = T6ContentPlugin.LiveSession;
        if (session is null)
        {
            retry = true;
            if (!waitingLogged)
            {
                waitingLogged = true;
                log("listen server: waiting for the live client session (the level load has not reached the hand-over): " +
                    T6ContentPlugin.DescribeMissingLiveSession());
            }
            return null;
        }
        // SV_SpawnServer's server half runs after its client half (t6mp 004a13e0: sv_mapname is written at 004a14cc, before
        // the game VM is initialised). A lobby's START MATCH preloads the level first (PartyHost_StartMatch -> 007f4e50 ->
        // Com_LoadLevelFastFiles) and Party_RunFrame issues `map <name> 1 0` only once the zones are loaded, so the engine's
        // world can begin play before the client ran the command: the server waits for it. Booting earlier left sv_mapname
        // empty (GScr_LoadLevelScript loaded "maps/mp/", EXE_CLIENT_FIELD_MISMATCH at the gamestate) and ran before SV_Map_f's
        // weapon registry reset.
        if (!session.Client.TakeServerSpawnRequest(out string requested))
        {
            retry = true;
            if (!waitingForMapLogged)
            {
                waitingForMapLogged = true;
                log($"listen server: waiting for the client's map command (level '{session.Map}', connection state {session.Client.ConnectionState})");
            }
            return null;
        }
        if (!string.Equals(requested, session.Map, StringComparison.OrdinalIgnoreCase))
        {
            log($"listen server: the client's map command names '{requested}', the loaded level is '{session.Map}'");
            return null;
        }
        waitingForMapLogged = false;
        T6ServerGame? game = null;
        T6ListenServer? listen = null;
        bool booted = false;
        Action? restoreClient = null;
        var serverOwner = new object(); // unique even when two worlds borrow the same UI client
        var runningDvar = session.Client.ClientDvars.Dvar_FindVar("sv_running"u8);
        bool previouslyRunning = Dvars.Dvar_GetBool(runningDvar);
        void ReleaseGame()
        {
            using var scope = session.Client.Enter();
            restoreClient?.Invoke();
            bool shutdownComplete = false;
            try
            {
                if (booted)
                    game?.G_ShutdownGame(complete: true);
                shutdownComplete = true;
            }
            finally
            {
                // The live server borrows the client's dvar store. A new game must not inherit
                // SV_Startup's running bit from a disposed or failed listen server.
                session.Client.ClientDvars.Dvar_SetBoolFromSource(runningDvar, previouslyRunning, DvarSetSource.Internal);
                // The game memory and the script memory's regions in the database (the client keeps its database across matches).
                game?.ReleaseHostResources();
                if (shutdownComplete) T6ContentPlugin.SessionServerReleased(serverOwner);
            }
        }
        try
        {
            using var scope = session.Client.Enter();
            T6ServerEnvironment env = T6ServerBoot.CreateEnvironment(session.Database, session.Client.Host, session.Assets, StandinRoot(log),
                session.RealTimeMs, text => log("server: " + text), line => log("log: " + line),
                profileSeed: Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1" ? 7331u : null);
            game = new T6ServerGame(env);
            game.RendererFogSettings = () => (session.Client.ClientEngine.cgArray ??
                throw new T6.Content.Hks.HksTrapException(0x0074b670, "Draw-side fog has no current cgame owner")).Fog.GetSettings();
            game.Scr_InitSystemBoot();
            game.SV_SpawnServer(session.Map, preloaded: false, migrate: 0);
            booted = true;
            EnsureMapMinimap(game, session, log);
            game.RegisterSnapshotExtension(T6ServerGame.PlayerPresentationExtension, game.BuildPlayerPresentation);
            game.RegisterSnapshotExtension(T6ServerGame.MissileStateExtension, game.BuildMissileStates);
            game.RegisterSnapshotExtension(T6ServerGame.MovementEntityStateExtension, game.BuildMovementEntityStates);
            game.RegisterSnapshotExtension(T6ServerGame.ActorStateExtension, game.BuildActorStates);
            LuiCodEngine engine = session.Client.ClientEngine;
            game.SessionServices = new LuiCodServerSessionServices(engine);

            var hud = new LuiCodCgameHudState(engine);
            // The frame's view the LUI reads includes the engine's final interpolated camera and weapon camera animation.
            hud.ViewProvider = target => PublishView(cg.Cg, listen?.Client, target,
                Engine.GetPlayerCameraManager(0) is { HasCameraCache: true } camera ? camera.CameraCachePOV : null);
            var oldSource = session.Client.CgameSource;
            var oldCommands = session.Client.ClientCommands;
            var oldViewAngles = session.Client.ClientViewAngles;
            var oldGates = engine.hudDraw.Gates;
            var oldWeaponQueries = engine.HudWeaponQueries;
            var gates = new T6HudWeaponGates(game.WeaponDefs, () => cg.Cg, engine);
            var weaponQueries = new T6HudWeaponQueries(game.WeaponDefs, game.LiveWeaponDvars.Values);
            restoreClient = () =>
            {
                if (ReferenceEquals(session.Client.CgameSource, hud))
                    session.Client.CgameSource = oldSource;
                if (ReferenceEquals(session.Client.ClientCommands, listen?.Client))
                    session.Client.ClientCommands = oldCommands;
                if (listen is not null && ReferenceEquals(session.Client.ClientViewAngles, listen.Client.CommandViewAngles))
                    session.Client.ClientViewAngles = oldViewAngles;
                if (ReferenceEquals(engine.hudDraw.Gates, gates))
                    engine.hudDraw.Gates = oldGates;
                if (ReferenceEquals(engine.HudWeaponQueries, weaponQueries))
                    engine.HudWeaponQueries = oldWeaponQueries;
                T6ContentPlugin.ResetClientInput();
            };
            session.Client.CgameSource = hud;
            engine.hudDraw.Gates = gates;
            engine.HudWeaponQueries = weaponQueries;

            listen = new T6ListenServer(game, clientWorld, clipMapBlob, hud,
                enterHost: () => session.Client.Enter(), onDispose: ReleaseGame,
                onSessionEnd: reason => T6ContentPlugin.RequestSessionExit(session.Client, serverOwner, reason));
            // O7: an online lobby's match start (PartyHost_SendGo) also serves the party's remote members over the engine's connections.
            bool onlineMatch = T6OnlineMatchNetwork.TryEnable(listen, log);
            listen.Client.ClientView = cg;
            cg.ApplyVisionSetToRefdef = () => listen.Client.ApplyVisionSetToRefdef(gates);
            listen.Client.BindClientScripts(env);
            T6ContentPlugin.RegisterSessionServer(session.Client, serverOwner);
            T6AnimScriptFactory.Attach(listen.Client.Prediction.Host, game.Database, game.WeaponRegistry, game.WeaponDefs);
            session.Client.ClientCommands = listen.Client;
            session.Client.ClientViewAngles = listen.Client.CommandViewAngles;
            listen.Client.BindSpectatorCommandStage(session.Client.ProcessSpectatorCommand);
            // A new session starts with no held key, no half-pressed toggle and no queued weapon request (CL_ClearState).
            T6ContentPlugin.ResetClientInput();
            if (onlineMatch)
            {
                // NOT RETAIL (O7): with the platform network on, the local client's gamestate reaches the cgame while this boot still runs, before WalkingCharacter mounts the presentation owners that wire the
                // audio context's shared command consumer (a no-op there too, WalkingCharacter.cs). The CSC 's first sound calls would trap on the initialized context; give it the same no-op consumer at creation.
                listen.Client.ClientScriptWorldCreated += world => world.AudioContext.PublishCommandHandler ??= _ => { };
            }
            listen.ConnectLocalClient(@"\name\Player\cg_predictItems\1",
                T6ServerGame.LocalClientStatsImage((uint)engine.sessionModeState, (uint)engine.gameModeState, engine.GamerProfile.exeSettings));
            log($"listen server: {session.Map} booted, the local client joined (the gametype spawns it after the team and class menus)");
            // Opt-in rendered profiling fixture: answer through Cbuf -> reliable cmd ->
            // ClientCommand, exactly as menu input does. The movement probe still waits
            // for an armed authoritative spawn and released gameplay input catchers.
            if (Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1")
            {
                session.Client.AddConsoleCommand($"wait 120; cmd mr {game.ServerId} {game.MenuIndex("team_marinesopfor")} autoassign; " +
                    $"wait 120; cmd mr {game.ServerId} {game.MenuIndex("changeclass")} class_smg");
                log("profile fixture: queued normal autoassign and class_smg menu responses");
            }
            return listen;
        }
        catch (Exception error) when (error is T6GameTrap or T6ComError or InvalidOperationException
                                          or T6.Content.Gsc.GscTrapException or T6.Content.Gsc.GscComErrorException)
        {
            log($"listen server: boot failed: {error.GetType().Name}: {error.Message}");
            try
            {
                if (listen is not null) listen.Dispose();
                else ReleaseGame();
            }
            catch (Exception cleanup) { log($"listen server: cleanup failed: {cleanup.Message}"); }
            return null;
        }
    }

    // A map's script normally sets CS_MINIMAP during main. If the recovered script closure omitted that call,
    // use the same verified script literal and authored corners as standalone play, and publish it through the
    // authoritative server table. CG_ParseGamestate would otherwise replace the standalone compass with "".
    static void EnsureMapMinimap(T6ServerGame game, T6LiveSession session, Action<string> log)
    {
        if (!string.IsNullOrWhiteSpace(game.SV_GetConfigstring(0x423)))
            return;
        float aspect = T6.Content.FerriteUi.T6StandaloneMinimap.ResolveAspect(session.Client.ClientDvars);
        if (!T6.Content.FerriteUi.T6StandaloneMinimap.TryCreate(session.Database, session.Map, aspect,
                out string north, out string config, out string reason))
        {
            log($"listen server: minimap unavailable for {session.Map}: {reason}");
            return;
        }
        var text = new BgCharPtr(System.Text.Encoding.Latin1.GetBytes(config + "\0"), 0);
        string material = System.Text.Encoding.Latin1.GetString(BgParse.Com_Parse(ref text).Token);
        float ReadCoordinate(ref BgCharPtr input) => float.Parse(
            System.Text.Encoding.Latin1.GetString(BgParse.Com_Parse(ref input).Token),
            System.Globalization.CultureInfo.InvariantCulture);
        float ulx = ReadCoordinate(ref text), uly = ReadCoordinate(ref text);
        float lrx = ReadCoordinate(ref text), lry = ReadCoordinate(ref text);
        game.SV_SetConfigstring(0x422, north);
        game.SetMinimap(material, ulx, uly, lrx, lry);
        log($"listen server: minimap {material} sourced from the loaded map script and corners");
    }
}
