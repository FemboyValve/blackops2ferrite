using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// One client frame loop over a session the host does not own (task G2 C1), the counterpart of T6ListenServer for a CLIENT-ONLY process.
// T6ListenServer = the server frames + the local link + the cgame half; this = the netchan link + the cgame half. The frame is retail's
// Com_Frame minus SV_Frame:
//   Com_EventLoop / CL_ReadPackets  the link receives (handshake leftovers, gamestates, snapshots, server commands), resends, times out;
//   CL_SetCGameTime / CG_DrawActiveFrame / CL_CreateCmd / CL_WritePacket   T6ClientConnection.ClientFrame (the usercmd leaves through
//                                   the link: CL_WritePacket 004d7c40).
// Before the first snapshot the connection is CA_PRIMED: retail creates and sends commands from there (the first one makes the server
// enter the client into the world, SV_UserMove 0068b0a0); the cgame half sends none before it is active (T6ClientConnection.ClientCgameFrame
// PORT-DIVERGENCE), so this loop sends the empty primed command itself (NOT RETAIL placement of the same packet, T6FakeRemoteClient.SendCommand).
// ============================================================================

/// <summary>The loop a game host steps once per client frame: a listen server (T6ListenServer) or a remote client (T6RemoteClientSession).</summary>
internal interface IT6ClientSession : IDisposable
{
    /// <summary>The cgame half.</summary>
    T6ClientConnection Client { get; }
    /// <summary>The session ended (the listen server's killServer, or the remote server's disconnect / error / timeout).</summary>
    bool SessionEnded { get; }
    /// <summary>One Com_Frame with this frame's input; the predicted playerState (null before the first snapshot).</summary>
    T6PlayerState? Step(double deltaSeconds, in T6InputSample input, Ferrite.Managed.SimulationTickContext? botObservationTick = null);
}

internal sealed class T6RemoteClientSession : IT6ClientSession
{
    readonly T6NetClientLink link;
    readonly Func<IDisposable>? enterHost;
    readonly Action<string>? onSessionEnd;
    readonly Action? onDispose;
    bool ended;
    double primedClockMs;
    double lastPrimedCommandMs = double.NegativeInfinity;

    /// <param name="client">The cgame half over <paramref name="link"/> (its gamestate is already queued on the link).</param>
    /// <param name="content">The never-spawned content shell the client's T6RemoteClientGame reads.</param>
    /// <param name="onSessionEnd">Called once with the retail error text (EXE_SERVERKILLED, EXE_ERR_SERVER_TIMEOUT, a server's "error" text ...).</param>
    /// <param name="onDispose">Releases what the creator owns (the content shell, the socket) after the cgame half is gone.</param>
    /// <summary>The client-side player presentation lane of a retail connection (null on the Ferrite wire).</summary>
    internal IT6RetailPlayerLane? RetailPlayerLane => T6RetailWire.Enabled ? link.RetailPlayerLane : null;

    public T6RemoteClientSession(T6ClientConnection client, T6NetClientLink link, T6ServerGame content, Func<IDisposable>? enterHost,
        Action<string>? onSessionEnd, Action? onDispose = null, T6RemoteClientDriver.Handover? handover = null)
    {
        Client = client;
        this.link = link;
        Content = content;
        this.enterHost = enterHost;
        this.onSessionEnd = onSessionEnd;
        this.onDispose = onDispose;
        Handover = handover;
        levelMap = handover?.ServerInfo.MapName ?? client.ClientGame.MapName;
        gamestatesSeen = link.GamestatesReceived;
        snapshotsAtStart = link.SnapshotsReceived;
        link.LevelChangeGate = IsOtherLevel;       // a gamestate of another level never reaches this cgame (C3)
    }

    bool IsOtherLevel(string[] configstrings)
    {
        string map = configstrings.Length > 0 ? T6InfoString.Value(configstrings[0], "mapname") : "";
        return map.Length != 0 && !string.Equals(map, levelMap, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The connection the session was built from (what <see cref="T6RemoteClientDriver.Resume"/> takes back after a level change).</summary>
    public T6RemoteClientDriver.Handover? Handover { get; }

    readonly string levelMap;
    long gamestatesSeen;
    long awaitingSnapshotsAfter = -1;     // SnapshotsReceived at the newest same-level gamestate; -1: none pending
    readonly long snapshotsAtStart;       // the link counts snapshots over its whole life (a level change reuses it): "no snapshot yet" is relative to this session

    /// <summary>
    /// C3: the server sent a gamestate for ANOTHER level (map rotation, `map` on the host). The session ended without an error (<see cref="EndReason"/> is
    /// <see cref="LevelChangeReason"/>); the connection stays open (<see cref="T6NetClientLink.KeptForLevelChange"/>) and the creator hands it back to the
    /// driver (<see cref="T6RemoteClientDriver.Resume"/>), which loads the new level and builds the next session. Null otherwise.
    /// </summary>
    public (string Map, string[] Configstrings)? LevelChange { get; private set; }

    public const string LevelChangeReason = "LEVELCHANGE";

    // A gamestate of the same level is CL_ParseGamestate inside the running cgame (fast_restart / map_restart: CG_Init again, T6ClientConnection.ReceiveClientGamestate).
    // One of another level cannot be: the new level's zones must load first. Checked before the packets are delivered to the cgame.
    bool CheckLevelChange()
    {
        link.Frame();
        if (link.GamestatesReceived == gamestatesSeen)
            return false;
        gamestatesSeen = link.GamestatesReceived;
        string[] configstrings = link.GamestateConfigstrings;
        string map = configstrings.Length > 0 ? T6InfoString.Value(configstrings[0], "mapname") : "";
        if (map.Length == 0 || string.Equals(map, levelMap, StringComparison.OrdinalIgnoreCase))
        {
            // fast_restart / map_restart: CL_ParseGamestate again in the running cgame. The connection is CA_PRIMED until its first snapshot and retail
            // sends commands from there: the server only stops inlining the gamestate (and only sends the commands after it) once a usercmd packet
            // acknowledges it, and the cgame sends none before it is active again.
            awaitingSnapshotsAfter = link.SnapshotsReceived;
            return false;
        }
        link.KeepForLevelChange();
        LevelChange = (map, configstrings);
        ended = true;
        Client.ResetInput();
        EndReason = LevelChangeReason;
        return true;
    }

    public T6ClientConnection Client { get; }
    public T6NetClientLink Link => link;
    /// <summary>The never-spawned content shell (diagnostics; the client half reads it through T6RemoteClientGame).</summary>
    public T6ServerGame Content { get; }
    public bool SessionEnded => ended;
    /// <summary>The reason the session ended (the retail localized-string key), or null.</summary>
    public string? EndReason { get; private set; }

    bool ConsumeSessionEnd()
    {
        if (ended) return true;
        if (!link.SessionEnded) return false;
        ended = true;
        Client.ResetInput();
        EndReason = link.EndReason is { Length: > 0 } reason ? reason : "EXE_SERVERDISCONNECTED";
        onSessionEnd?.Invoke(EndReason);
        return true;
    }

    public T6PlayerState? Step(double deltaSeconds, in T6InputSample input, Ferrite.Managed.SimulationTickContext? botObservationTick = null)
    {
        _ = botObservationTick;   // the bot observer is a server game feature
        if (Client.IsDisposed) throw new ObjectDisposedException(nameof(T6RemoteClientSession));
        if (ConsumeSessionEnd()) return null;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return Client.Prediction.Predicted;
        if (CheckLevelChange()) return null;
        using var scope = enterHost?.Invoke();
        using var gameplayPhase = Client.EnterGameplayPhase();
        double stepMs = deltaSeconds * 1000.0;
        // Com_Frame: the reliable commands the UI handed over, then the client clock.
        Client.BeginComFrame(deltaSeconds);
        Client.AdvanceClock(stepMs);
        // The decoder fills the player state's view angles with the client's own (CL_PredictPlayerState reads them from the usercmds)
        // and the uplink carries the predicted origin: both before the packets of this frame are read / written.
        var angles = Client.CommandViewAngles.GetViewAngles(0);
        link.SetOwnViewAngles(angles.X, angles.Y, angles.Z);
        if (Client.Prediction.Predicted is { } predicted)
            link.SetPredicted(predicted.Origin.X, predicted.Origin.Y, predicted.Origin.Z, Client.Prediction.ClientTime);
        if (T6RetailWire.Enabled)
            link.SetForceSendAngles(Client.Prediction.Predicted is { } fp && (fp.EFlags2 & 0x40000) != 0);   // eFlags2 bit 18 of the predicted playerState
        if (T6RetailWire.Enabled && Client.Prediction.Predicted is { } sp)
            link.SetPredictedSample(new T6PredictedSample(sp.Origin.X, sp.Origin.Y, sp.Origin.Z, sp.Velocity.X, sp.Velocity.Y, sp.Velocity.Z, sp.BobCycle, sp.MovementDir));
        // CL_ReadPackets: the packets that arrived join the client's stream.
        using (T6Profile.Scope(T6ProfileScopes.ClientDeliverAdmit)) Client.ReadPackets();
        if (ConsumeSessionEnd()) return null;
        if (awaitingSnapshotsAfter >= 0 && link.SnapshotsReceived > awaitingSnapshotsAfter)
            awaitingSnapshotsAfter = -1;
        if (T6RetailWire.Enabled && link.State < T6ClientConnectState.Primed)
            link.SendPacketIfReady();   // after "loadingnewmap" (CA_CONNECTED): CL_SendCmd's one packet a second until the new gamestate
        if (link.SnapshotsReceived <= snapshotsAtStart || awaitingSnapshotsAfter >= 0)
            SendPrimedCommand(stepMs);
        T6PlayerState? ps = Client.ClientFrame(input, restarted: false);
        if (ConsumeSessionEnd()) return null;
        return ps;
    }

    // CA_PRIMED: the first usercmd (serverTime 0: the client does not know the server's time yet, a command that is entered, not run).
    void SendPrimedCommand(double stepMs)
    {
        primedClockMs += stepMs;
        if (link.State < T6ClientConnectState.Primed || primedClockMs - lastPrimedCommandMs < 50.0)
            return;
        lastPrimedCommandMs = primedClockMs;
        link.CL_WritePacket(Client.LocalClient, new T6UserCmd { ServerTime = 0 });
    }

    public void Dispose()
    {
        try
        {
            Client.Dispose();   // CL_Disconnect: the link sends the reliable "disconnect" (three packets) and resets
        }
        finally
        {
            onDispose?.Invoke();
        }
    }
}

/// <summary>Builds the pieces of a remote session in retail's CG_Init order (the caller holds the client host's scope).</summary>
internal static class T6RemoteClientSessionFactory
{
    /// <summary>
    /// CG_Init's content half for a client that joined a server: the script system boots (Com_Init's Scr_Init of both instances), the weapon
    /// registry is rebuilt from the received configstrings (CG_SetupWeaponDef 004c51d0, B6), the server-side scripts of the client's own zones load
    /// for the anim trees (CScr_LoadServerSideScripts 00457240 / BG_LoadAnim 008317b0, B5), then the client's game context and the cgame half
    /// over the link are made. The gamestate is still queued on the link: the caller wires the presentation owners, then calls
    /// <c>session.Client.ConnectRemoteClient()</c> (CL_ParseGamestate -> CG_Init).
    /// </summary>
    public static T6RemoteClientSession Create(T6RemoteClientDriver.Handover handover, T6.Content.Loader.XAssetDatabase database, LuiCodHost host,
        T6.Content.Ui.T6UiAssets assets, string? standinRoot, Func<int> sysMilliseconds, Action<string> log, IT6PmoveWorld clientWorld,
        Func<byte[]> clipMapBlob, LuiCodCgameHudState hud, Func<IDisposable>? enterHost, Action<string>? onSessionEnd, Action? onDispose,
        Func<T6ServerGame, IT6PmoveWorld>? contentWorld = null)
    {
        T6ServerEnvironment env = T6ServerBoot.CreateEnvironment(database, host, assets, standinRoot, sysMilliseconds,
            text => log("client: " + text), line => log("log: " + line));
        var content = new T6ServerGame(env);
        T6NetClientLink link = handover.Link;
        try
        {
            content.ClientAdoptLevel(handover.ServerInfo.MapName);
            content.Scr_InitSystemBoot();
            // CG_Init: the registry reset (the host's SV_Map_f did it for the listen game; the remote connect did it in CL_MapLoadingRemote)
            // and CG_SetupWeaponDef over the weapon configstrings (0x92a..).
            int named = T6ClientWeaponRegistry.CG_SetupWeaponDef(content.WeaponRegistry, content.WeaponDefs, handover.Configstrings,
                env.SessionModeState(), exitAfterConnectPaths: false);
            log($"remote client: weapon registry rebuilt from the configstrings: {content.WeaponRegistry.bg_numWeapons} weapons, {named} named by the server");
            content.ClientLoadServerSideScripts();
            var game = new T6RemoteClientGame(content, env, handover.ServerInfo, () => link.LastSnapshot?.ServerTime ?? 0);
            var client = new T6ClientConnection(link, content, contentWorld?.Invoke(content) ?? clientWorld, clipMapBlob, hud, 0, enterHost,
                onDispose: null, clientGame: game) { ClockLocalhost = false };
            client.BindClientScripts(env);
            T6AnimScriptFactory.Attach(client.Prediction.Host, database, content.WeaponRegistry, content.WeaponDefs);
            return new T6RemoteClientSession(client, link, content, enterHost, onSessionEnd, () =>
            {
                try { content.ClientReleaseContent(); }
                finally
                {
                    try
                    {
                        if (!link.KeptForLevelChange)           // a level change keeps the socket: the driver resumes the connection (C3)
                            handover.Socket.Dispose();
                    }
                    finally { onDispose?.Invoke(); }
                }
            }, handover);
        }
        catch
        {
            try { content.ClientReleaseContent(); }
            finally { handover.Socket.Dispose(); }
            throw;
        }
    }
}
