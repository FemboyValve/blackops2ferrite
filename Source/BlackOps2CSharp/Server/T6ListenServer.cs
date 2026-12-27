using T6.Content.LuiCod;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// The listen-server loop, server half: the live game process is the server AND the one local client (retail's listen server, the user
// plays the t6mp client with an in-process server). This owns the server frames (SV_Frame driving: SV_RunFrame every 50 ms, map restart,
// the killServer handling, the dedicated physics step) and the local link (T6LocalClientLink: the in-process IT6ClientLink); the cgame
// half is T6ClientConnection (Client/T6ClientConnection.cs), which reaches the server only through the link. The loop owns neither
// engine nor input: the creator hands it the booted server game (T6ServerGame, from the same bootstrap the headless server uses), the
// world the local prediction traces (the live Ferrite world or, headless, the server's own collision) and optionally the cgame HUD
// receiver. Each step runs Com_Frame in retail's order: SV_Frame (the server frames the elapsed time owes), then CL_Frame (CL_ReadPackets,
// CL_SetCGameTime / CG_DrawActiveFrame, CL_CreateCmd, CL_WritePacket: the usercmd handed to SV_ClientThink at once, as a listen server's
// packet arrives). Everything is deterministic in the elapsed time, so the live host and the headless regression
// (`server <install> <map> --listen-loop`) run the same code.
// ============================================================================

internal sealed class T6ListenServer : IDisposable, IT6ClientSession
{
    /// <summary>The server frame: svs.time += 50 (SV_RunFrame, sv_fps 20).</summary>
    public const int ServerFrameMs = 50;

    readonly Func<IDisposable>? enterHost;
    readonly Action<string>? onSessionEnd;
    bool sessionEnded;
    bool? pendingRestart;
    string? pendingMap;
    Action<string>? pendingMapLoad;
    double serverDebtMs;

    /// <param name="enterHost">Enters the client host's thread scope (LuiCodEngine.Current: the game code reads the host's dvars and engine
    /// state through it); the live host passes its client's scope, the headless harness runs inside one already (null).</param>
    public T6ListenServer(T6ServerGame game, IT6PmoveWorld clientWorld, Func<byte[]> clipMapBlob, LuiCodCgameHudState? hud = null,
        int localClient = 0, Func<IDisposable>? enterHost = null, Action? onDispose = null, Action<string>? onSessionEnd = null)
    {
        this.enterHost = enterHost;
        this.onSessionEnd = onSessionEnd;
        Game = game;
        LocalClient = localClient;
        Link = new T6LocalClientLink(this);
        Client = new T6ClientConnection(Link, game, clientWorld, clipMapBlob, hud, localClient, enterHost, () =>
        {
            onDispose?.Invoke();
            if (sessionEnded)
            {
                // Native SV_Frame clears killServer/reason only after Com_Shutdown returns.
                Game.ShutdownRequested = false;
                Game.ShutdownReason = "";
            }
        });
        game.Transport = Link.Transport;
    }

    public T6ServerGame Game { get; }
    public int LocalClient { get; }

    // ---- the network (task A6): remote clients served by the same server frames, optional
    T6NetServerEndpoint? netEndpoint;
    T6NetServerHost? netHost;
    IDisposable? netOwned;

    /// <summary>The datagram endpoint of the remote clients (null: this host serves only its own client).</summary>
    public T6NetServerEndpoint? Network => netEndpoint;
    /// <summary>The game side of the endpoint: counters, faults, per-slot stats, the remote snapshot transport.</summary>
    public T6NetServerHost? NetworkHost => netHost;

    /// <summary>The platform "game" datagram of <see cref="EnableNetworkOnPlatform"/> (the accept policy hooks live on it); null when the network is UDP / in-process only.</summary>
    public T6PlatformDatagram? PlatformDatagram { get; private set; }

    /// <summary>
    /// G2 E2: <see cref="EnableNetwork"/> over the engine connections of <paramref name="online"/> (purpose "game", T6PlatformDatagram), optionally ALSO over
    /// <paramref name="udp"/> (a <see cref="T6CompositeDatagram"/> serves each client by its address kind). Platform clients connect with
    /// `connect &lt;PLATFORM&gt;:&lt;id&gt;`; the accept policy is on <see cref="PlatformDatagram"/> (default: nobody until AcceptSessionMembers / AllowUser /
    /// AcceptUser / AcceptAnyone); the connect handshake compares the claimed xuid with the transport's authenticated one (T6SvNetConfig.RequireVerifiedPlatformIdentity)
    /// and skips the ticket step for it (SkipAuthWhenVerifiedByTransport). The owner pumps <paramref name="online"/> once per frame (the party code does; a headless
    /// host calls T6Online.Pump / online.Pump itself): incoming connections are decided inside that pump.
    /// </summary>
    public T6NetServerEndpoint EnableNetworkOnPlatform(IT6Online online, T6SvNetConfig? config = null, IT6Datagram? udp = null, IDisposable? udpOwned = null,
        int maxUnreliable = T6PlatformDatagram.DefaultMaxUnreliable)
    {
        if (netEndpoint is not null) throw new InvalidOperationException("the network is already enabled");
        var opened = T6PlatformDatagram.Open(online, listen: true, maxUnreliable);
        if (opened.IsError) throw new InvalidOperationException("the platform game channel cannot open: " + opened.Result);
        T6PlatformDatagram platform = opened.Value!;
        IT6Datagram datagram = udp is null ? platform : new T6CompositeDatagram((T6NetAddressKind.Platform, platform), (T6NetAddressKind.Udp, udp));
        try
        {
            T6NetServerEndpoint endpoint = EnableNetwork(datagram, config, new DisposeBoth(platform, udpOwned));
            PlatformDatagram = platform;
            return endpoint;
        }
        catch
        {
            platform.Dispose();
            throw;
        }
    }

    sealed class DisposeBoth(IDisposable first, IDisposable? second) : IDisposable
    {
        public void Dispose()
        {
            try { first.Dispose(); }
            finally { second?.Dispose(); }
        }
    }

    /// <summary>
    /// Makes this host also serve REMOTE clients over <paramref name="datagram"/> (a UDP socket, an in-process pair or a T6CompositeDatagram of both). The slots
    /// above <see cref="LocalClient"/> are the remote ones (T6SvNetConfig.FirstRemoteSlot defaults to LocalClient + 1). The host's own client keeps its
    /// in-process link; the game's transport becomes a router that sends the remote slots over the network and every other slot to that link
    /// (T6RemoteSnapshotTransport). <paramref name="owned"/> is disposed with the server.
    /// </summary>
    public T6NetServerEndpoint EnableNetwork(IT6Datagram datagram, T6SvNetConfig? config = null, IDisposable? owned = null)
    {
        if (netEndpoint is not null) throw new InvalidOperationException("the network is already enabled");
        config ??= new T6SvNetConfig();
        config.MaxClients = Math.Min(Game.level_maxclients, T6GameMemory.MAX_CLIENTS);
        if (config.FirstRemoteSlot <= LocalClient) config.FirstRemoteSlot = LocalClient + 1;
        var transport = new T6RemoteSnapshotTransport(Game.Transport, () => Game.svs_time) { Warn = Game.SV_TransportWarning };
        var host = new T6NetServerHost(Game, transport);
        var endpoint = new T6NetServerEndpoint(datagram, host, config);
        host.Attach(endpoint);
        Game.Transport = transport;
        Game.IsRemoteRecipient = transport.IsRemote;   // a remote client animates other players itself (T6_PLAYER_POSES, Docs/T6ClientAnimation.md)
        netHost = host;
        netEndpoint = endpoint;
        netOwned = owned;
        return endpoint;
    }
    /// <summary>The cgame half: the one local client connection of this server.</summary>
    public T6ClientConnection Client { get; }
    /// <summary>The in-process link the client reaches this server through.</summary>
    internal T6LocalClientLink Link { get; }

    /// <summary>The most server time one client step may owe, in server frames. A slow client frame otherwise runs every
    /// missed SV_RunFrame back to back in the next frame, which makes that frame slower still (a spiral). Like retail's
    /// Com_ModifyMsec clamp of a long frame, the excess is dropped. Zero or less means no cap.</summary>
    public int MaxServerFramesPerStep { get; set; } = 2;
    /// <summary>Server time dropped by <see cref="MaxServerFramesPerStep"/>, in milliseconds (diagnostics).</summary>
    public double DroppedServerDebtMs { get; private set; }

    /// <summary>Server frames run so far.</summary>
    public int ServerFrames { get; private set; }

    public bool SessionEnded => sessionEnded;

    /// <summary>The map_restart console command (the link's CL_MapRestart): the restart runs at the next frame.</summary>
    internal void RequestMapRestart(bool fast) => pendingRestart = fast;

    /// <summary>The map rotation / `map &lt;level&gt;` of a host that keeps its process and its network (D1; the headless `server` host's --script-after "map ..."): at
    /// the next frame <paramref name="loadLevel"/> loads the level's zones (Com_LoadLevelFastFiles, the host's), then SV_SpawnServer starts the new level on this
    /// game, every client is moved back to CS_CONNECTED and the remote clients get the new gamestate (their cgame reloads the level, C3). NOT RETAIL for a
    /// live listen host, which tears the whole session down on a map change (T6ListenServerHost): a remote client keeps its connection only here.</summary>
    internal void RequestMapChange(string map, Action<string> loadLevel)
    {
        pendingMap = map;
        pendingMapLoad = loadLevel;
    }

    // SV_Frame checks killServer before pause, user commands and simulation. The live
    // shutdown completes asynchronously in the viewport/world owner; do not tick again.
    bool ConsumeSessionEnd()
    {
        if (sessionEnded) return true;
        if (!Game.ShutdownRequested) return false;
        sessionEnded = true;
        pendingRestart = null;
        pendingMap = null;
        serverDebtMs = 0;
        Client.ResetInput();
        string reason = string.IsNullOrEmpty(Game.ShutdownReason) ? "EXE_SERVERKILLED" : Game.ShutdownReason;
        // D1 host quit: SV_Shutdown -> SV_FinalMessage 00690ee0 tells every remote client (twice) before the server goes away; each shows the reason
        // (EXE_SERVERKILLED for killserver / quit, EXE_MATCHENDED / hostquit for the end of the match).
        try { netHost?.FinalMessage(reason); }
        catch (Exception e) when (e is not OutOfMemoryException) { netHost?.Faults.Add((-1, "SV_FinalMessage", e.GetType().Name + ": " + e.Message)); }
        onSessionEnd?.Invoke(reason);
        return true;
    }

    /// <summary>The local client joins (see <see cref="T6ClientConnection.ConnectLocalClient"/>).</summary>
    public void ConnectLocalClient(string userinfo, byte[]? stats = null) => Client.ConnectLocalClient(userinfo, stats);

    /// <summary>
    /// One Com_Frame of <paramref name="deltaSeconds"/> with this frame's input. Returns the predicted playerState (null before the
    /// first snapshot reached the prediction).
    /// </summary>
    public T6PlayerState? Step(double deltaSeconds, in T6InputSample input, Ferrite.Managed.SimulationTickContext? botObservationTick = null)
    {
        if (Client.IsDisposed) throw new ObjectDisposedException(nameof(T6ListenServer));
        if (ConsumeSessionEnd()) return null;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return Client.Prediction.Predicted;
        using var scope = enterHost?.Invoke();
        using var gameplayPhase = Client.EnterGameplayPhase();
        using var botObservation = Game.EnterLiveBotObservation(botObservationTick);
        Client.BeginComFrame(deltaSeconds);
        // Com_EventLoop 0088cf2x: the packets that arrived (the remote clients' usercmds and commands, handshakes, timeouts) are executed before the
        // server frames of this Com_Frame run, and the clients that finished their handshake get their gamestate.
        netHost?.Frame();
        bool restarted = pendingRestart is not null || pendingMap is not null;
        if (pendingMap is { } nextMap)
        {
            Action<string>? load = pendingMapLoad;
            pendingMap = null;
            pendingMapLoad = null;
            pendingRestart = null;
            load?.Invoke(nextMap);
            Game.ResetLevelForMapChange();
            Game.SV_SpawnServer(nextMap, preloaded: false, migrate: 0);
            Client.ResetForRestart();
            serverDebtMs = 0;
            netHost?.AfterSpawnServer();               // the remote clients: CS_CONNECTED again, the new gamestate goes out from netHost.Frame
            Game.SV_SendClientGameState(LocalClient);
            if (Game.svs_clients[LocalClient].state == 4)
                Game.SV_ClientEnterWorld(LocalClient, new T6UserCmd { ServerTime = Game.svs_time });
            Game.SV_RunFrame();
            ++ServerFrames;
            Client.ReadPackets();
            if (ConsumeSessionEnd()) return null;
        }
        else if (pendingRestart is { } fast)
        {
            pendingRestart = null;
            Game.SV_MapRestart(fast);
            Client.ResetForRestart();
            serverDebtMs = 0;
            Game.SV_SendClientGameState(LocalClient);
            if (Game.svs_clients[LocalClient].state == 4)
                Game.SV_ClientEnterWorld(LocalClient, new T6UserCmd { ServerTime = Game.svs_time });
            netHost?.AfterMapRestart();
            Game.SV_RunFrame();
            ++ServerFrames;
            Client.ReadPackets();
            if (ConsumeSessionEnd()) return null;
        }
        // Com_Frame order: SV_Frame (msec scaled by Com_TimeScaleMsec / com_codeTimeScale), then CL_Frame (real msec).
        // The server frames run by debt on this frame's scaled msec first; the usercmd created by the previous client frame
        // was already handed to SV_ClientThink then, and is consumed by these frames (retail: a command is processed by the next SV_Frame).
        double stepMs = deltaSeconds * 1000.0;
        float timeScale = Client.SlowMotion.CodeTimeScale;
        double serverStepMs = float.IsFinite(timeScale) && timeScale >= 0.0f ? stepMs * timeScale : stepMs;
        serverDebtMs += serverStepMs;
        if (MaxServerFramesPerStep > 0 && serverDebtMs > MaxServerFramesPerStep * (double)ServerFrameMs)
        {
            DroppedServerDebtMs += serverDebtMs - MaxServerFramesPerStep * (double)ServerFrameMs;
            serverDebtMs = MaxServerFramesPerStep * (double)ServerFrameMs;
        }
        // cls.realtime advances by the whole frame (Com_Frame).
        Client.AdvanceClock(stepMs);
        while (serverDebtMs >= ServerFrameMs)
        {
            serverDebtMs -= ServerFrameMs;
            using (T6Profile.Scope(T6ProfileScopes.SvRunFrame)) using (T6HitchTrace.Begin("sv.RunFrame")) Game.SV_RunFrame();
            ++ServerFrames;
            if (Game.ShutdownRequested) break;
        }
        // Com_Frame after SV_Frame (t6mp 0088cf62..0088cf7c): only a dedicated server steps the physics world on svs.time.
        if (Dvars.Dvar_GetInt(Game.PhysWorld.dedicated) != 0)
            Game.PhysWorld.Phys_RunToTime(Game.svs_time);
        // CL_Frame: CL_ReadPackets (CL_ParseSnapshot: the snapshots the server frames sent join the client's ring).
        using (T6Profile.Scope(T6ProfileScopes.ClientDeliverAdmit)) Client.ReadPackets();
        if (ConsumeSessionEnd()) return null;
        return Client.ClientFrame(input, restarted);
    }

    public void Dispose()
    {
        Client.Dispose();
        netOwned?.Dispose();
        netOwned = null;
    }

    internal static void CheckPresentationPacket(T6HudRig rig, ServerSnapshot snapshot,
        IReadOnlyList<(int Slot, Vector3 Origin, Vector3 Velocity)> expected)
    {
        // This fixture decodes entity poses only; it never runs movement or queries a world.
        var transport = rig.Game.Transport;
        try
        {
            using var listen = new T6ListenServer(rig.Game,
                new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])), () => []);
            var client = listen.Client;
            client.LastSnapshot = snapshot;
            foreach (var entity in expected)
            {
                rig.Check(client.SnapshotEntityPose(entity.Slot)?.Origin == entity.Origin,
                    "v6 prediction entity origin " + entity.Slot);
                rig.Check(client.SnapshotEntityVelocity(entity.Slot) == entity.Velocity,
                    "v6 prediction preserves trajectory delta before flags " + entity.Slot);
            }
            rig.Check(client.SnapshotEntityPose(99) is null, "v6 missing entity remains absent");
        }
        finally { rig.Game.Transport = transport; }
    }
}
