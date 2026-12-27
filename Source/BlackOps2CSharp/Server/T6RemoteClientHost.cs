using T6.Content;
using T6.Content.LuiCod;
using Ferrite.Managed;

namespace T6.Game;

// ============================================================================
// The live remote client (task G2 C1): the counterpart of T6ListenServerHost for a client that ran `connect <endpoint>`. The plugin's client
// frame pumped the handshake and the gamestate (T6RemoteClientDriver) and handed the level to the engine (LuiCodHost.CL_MapLoadingRemote ->
// the same LevelHost.LoadLevel the `map` command uses). When the level's hand-over completes, the game's world begins play and
// WalkingCharacter asks for its session: instead of booting a server (T6ListenServerHost.Start: SV_SpawnServer, G_InitGame) this builds the
// client's own game context (T6RemoteClientSessionFactory) and joins the connection the driver holds. No T6ServerGame is spawned.
// ============================================================================

internal static class T6RemoteClientHost
{
    static bool waitingLogged;
    static bool waitingForGamestateLogged;

    /// <summary>A `connect` is in its level load or waiting for its session: the client's session is a remote one (WalkingCharacter chooses
    /// this host over the listen server).</summary>
    public static bool IsPending
    {
        get
        {
            if (T6ContentPlugin.LiveSession is not { } session)
                return false;
            return Classify(session) != T6RemoteSessionRequest.NotRemote;
        }
    }

    /// <summary>What the loaded level means to the host's connection: joined (Loading, same map), waited for (the preloaded level, gamestate still to come), a mismatch, or not remote.</summary>
    static T6RemoteSessionRequest Classify(T6LiveSession session)
    {
        var host = session.Client.Host;
        var driver = T6RemoteClientDriver.ForHost(host);
        return T6RemoteSessionRequests.Classify(driver.Current, host.PartyPreloadedMap, driver.LevelMap, session.Map);
    }

    /// <summary>
    /// Joins the connection with the loaded level; null (reported) while the level has not been handed over (retry) or on failure.
    /// <paramref name="clientWorld"/> is the Ferrite world the local prediction traces, <paramref name="cg"/> the view driver.
    /// </summary>
    public static IT6ClientSession? Start(IT6PmoveWorld clientWorld, Func<byte[]> clipMapBlob, T6CgViewDriver cg, Action<string> log, out bool retry)
    {
        retry = false;
        T6LiveSession? session = T6ContentPlugin.LiveSession;
        if (session is null)
        {
            retry = true;
            if (!waitingLogged)
            {
                waitingLogged = true;
                log("remote client: waiting for the live client session (the level load has not reached the hand-over): " +
                    T6ContentPlugin.DescribeMissingLiveSession());
            }
            return null;
        }
        var driver = T6RemoteClientDriver.ForHost(session.Client.Host);
        switch (Classify(session))
        {
            case T6RemoteSessionRequest.WaitForGamestate:
                // The party preloaded this level (CUI flag 8) and the gamestate has not arrived yet: the single load finished first. Keep asking until the driver reaches Loading.
                retry = true;
                if (!waitingForGamestateLogged)
                {
                    waitingForGamestateLogged = true;
                    log($"remote client: '{session.Map}' is loaded (preloaded for the connect), waiting for the server's gamestate");
                }
                return null;
            case T6RemoteSessionRequest.NotRemote:
                log("remote client: no connection is waiting for its session");
                return null;
            case T6RemoteSessionRequest.MapMismatch:
                log($"remote client: the server's gamestate names '{driver.LevelMap}', the loaded level is '{session.Map}'");
                return null;
        }
        waitingLogged = false;
        waitingForGamestateLogged = false;
        T6RemoteClientDriver.Handover handover = driver.Take();
        T6RemoteClientSession? remote = null;
        Action? restoreClient = null;
        var owner = new object();
        void Release()
        {
            using var scope = session.Client.Enter();
            restoreClient?.Invoke();
            T6ContentPlugin.SessionServerReleased(owner);
        }
        try
        {
            using var scope = session.Client.Enter();
            LuiCodEngine engine = session.Client.ClientEngine;
            var hud = new LuiCodCgameHudState(engine);
            hud.ViewProvider = target => T6ListenServerHost.PublishView(cg.Cg, remote?.Client, target,
                Engine.GetPlayerCameraManager(0) is { HasCameraCache: true } camera ? camera.CameraCachePOV : null);
            var oldSource = session.Client.CgameSource;
            var oldCommands = session.Client.ClientCommands;
            var oldViewAngles = session.Client.ClientViewAngles;
            var oldGates = engine.hudDraw.Gates;
            var oldWeaponQueries = engine.HudWeaponQueries;
            // The weapon gates / queries read the registry the configstrings rebuild: the session factory fills it before they are used.
            T6HudWeaponGates? gates = null;
            T6HudWeaponQueries? weaponQueries = null;
            restoreClient = () =>
            {
                if (ReferenceEquals(session.Client.CgameSource, hud))
                    session.Client.CgameSource = oldSource;
                if (remote is not null && ReferenceEquals(session.Client.ClientCommands, remote.Client))
                    session.Client.ClientCommands = oldCommands;
                if (remote is not null && ReferenceEquals(session.Client.ClientViewAngles, remote.Client.CommandViewAngles))
                    session.Client.ClientViewAngles = oldViewAngles;
                if (gates is not null && ReferenceEquals(engine.hudDraw.Gates, gates))
                    engine.hudDraw.Gates = oldGates;
                if (weaponQueries is not null && ReferenceEquals(engine.HudWeaponQueries, weaponQueries))
                    engine.HudWeaponQueries = oldWeaponQueries;
                T6ContentPlugin.ResetClientInput();
            };
            remote = T6RemoteClientSessionFactory.Create(handover, session.Database, session.Client.Host, session.Assets,
                T6ListenServerHost.StandinRoot(log), session.RealTimeMs, log, clientWorld, clipMapBlob, hud,
                enterHost: () => session.Client.Enter(),
                onSessionEnd: reason =>
                {
                    // CL_Disconnect / Com_Error's popup: a server's quit or a timeout shows the retail text on the front end; the player's own
                    // `disconnect` does not.
                    // NOT RETAIL: a match the party's host ended (EXE_MATCHENDED / EXE_SERVERKILLED after a go) returns both members to the lobby without an error popup.
                    bool partyMatchEnd = T6.Content.LuiCod.T6OnlineMatch.ClientJoinedFromGo && reason is "EXE_MATCHENDED" or "EXE_SERVERKILLED";
                    T6.Content.LuiCod.T6OnlineMatch.ClientJoinedFromGo = false;
                    if (reason is not ("PLATFORM_DISCONNECTED_FROM_SERVER" or "EXE_DISCONNECTED") && !partyMatchEnd)
                        session.Client.Host.QueueRemoteErrorPopup(reason);
                    T6ContentPlugin.RequestSessionExit(session.Client, owner, reason);
                },
                onDispose: Release);
            var content = remote.Content;
            gates = new T6HudWeaponGates(content.WeaponDefs, () => cg.Cg, engine);
            weaponQueries = new T6HudWeaponQueries(content.WeaponDefs, content.LiveWeaponDvars.Values);
            session.Client.CgameSource = hud;
            engine.hudDraw.Gates = gates;
            engine.HudWeaponQueries = weaponQueries;
            remote.Client.ClientView = cg;
            T6ContentPlugin.RegisterSessionServer(session.Client, owner);
            var joined = remote;
            var joinedGates = gates;
            cg.ApplyVisionSetToRefdef = () => joined.Client.ApplyVisionSetToRefdef(joinedGates);
            session.Client.ClientCommands = remote.Client;
            session.Client.ClientViewAngles = remote.Client.CommandViewAngles;
            remote.Client.BindSpectatorCommandStage(session.Client.ProcessSpectatorCommand);
            T6ContentPlugin.ResetClientInput();
            remote.Client.ConnectRemoteClient();
            log($"remote client: {session.Map} loaded, joined {driver.Endpoint} (the gametype spawns the player after the team and class menus)");
            return remote;
        }
        catch (Exception error) when (error is T6GameTrap or T6ComError or InvalidOperationException
                                          or T6.Content.Gsc.GscTrapException or T6.Content.Gsc.GscComErrorException
                                          or T6ClientWeaponRegistry.WeaponConfigException)
        {
            log($"remote client: join failed: {error.GetType().Name}: {error.Message}");
            try
            {
                if (remote is not null) remote.Dispose();
                else
                {
                    handover.Socket.Dispose();
                    Release();
                }
            }
            catch (Exception cleanup) { log($"remote client: cleanup failed: {cleanup.Message}"); }
            session.Client.Host.QueueRemoteErrorPopup("EXE_ERR_SERVER_TIMEOUT");
            return null;
        }
    }
}
