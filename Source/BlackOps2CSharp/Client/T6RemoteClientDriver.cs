using Ferrite.Managed;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The `connect <endpoint>` driver of a client host (task G2 C1): everything between CL_Connect_f and the cgame session. The host's
// `connect` command (LuiCodHost.Connect.cs) calls <see cref="Connect"/>; the client frame calls <see cref="Pump"/> (CL_ReadPackets before the
// cgame exists); once the level is loaded the game module's session builder takes the link (<see cref="Take"/>).
//
//   Handshake   CA_CHALLENGING -> CA_CONNECTED -> CA_SENDINGSTATS: T6NetClientLink / T6NetClientEndpoint (CL_Connect_f state machine,
//               A5/A6). The host's connectionState follows (LuiCodHost.SetRemoteConnectionState).
//   Gamestate   CL_ParseGamestate (t6mp 004e7f.., recovered cl_parse.cpp): CL_SystemInfoChanged (004e7280: configstring 1 into the client's
//               dvars), the serverinfo (configstring 0: mapname, g_gametype, com_maxclients ... CG_ParseServerInfo 00494000), CG_ParseCodInfo
//               (004941a0: the replicated codinfo dvars): T6ClientGamestateConfig.ApplyGamestate (B6). Then the level change of a non-localhost
//               server (LuiCodHost.CL_MapLoadingRemote -> Com_LoadLevelFastFiles 005b4790): the SAME client content `map` loads, incl. the
//               Zombies addon zones the ui_zm_* dvars select, and no server game.
//   Loading     CA_LOADING: the packets keep flowing (the link acknowledges snapshots that arrive while the level loads: they queue behind the
//               gamestate; a keepalive packet every 100 ms carries the acknowledgements).
//   Ready       the level is handed over (the host's LevelHost finished): the session builder calls <see cref="Take"/>.
//
// NOT RETAIL: the identity (xuid / steamid) is process-derived until the engine identity (G3 Steam plugin) supplies one; the stats upload is one
// packet of a zero image (Docs/T6OnlinePlan.md: stats = local profile, B9 reads the uplink); endpoint forms "<PLATFORM>:<id>" (E2: STEAM:7656..., LOCAL:<hex>) run the same handshake over the engine connections (T6PlatformDatagram, Net/T6PlatformDatagram.cs); "ip:port" stays UDP.
// ============================================================================

internal sealed class T6RemoteClientDriver : ILuiCodRemoteClient
{
    static readonly ConditionalWeakTable<LuiCodHost, T6RemoteClientDriver> s_byHost = new();

    /// <summary>The driver of a client host (one per host: the port's process).</summary>
    public static T6RemoteClientDriver ForHost(LuiCodHost host) => s_byHost.GetValue(host, static h => new T6RemoteClientDriver(h));

    /// <summary>T6ContentPlugin.RemoteClientDriverFactory.</summary>
    public static ILuiCodRemoteClient? Factory(LuiCodHost host) => ForHost(host);

    public enum Stage { Idle, Handshake, Loading }

    /// <summary>What a session needs of the connection (<see cref="Take"/>).</summary>
    internal sealed record Handover(T6NetClientLink Link, IDisposable Socket, string[] Configstrings, T6ClientServerInfo ServerInfo);

    readonly LuiCodHost host;
    readonly Stopwatch clock = Stopwatch.StartNew();
    IDisposable? socket;
    T6NetClientLink? link;
    IT6Online? platformOnline;
    string[] configstrings = [];
    T6ClientServerInfo? serverInfo;
    int lastKeepaliveMs;

    T6RemoteClientDriver(LuiCodHost host) => this.host = host;

    public Stage Current { get; private set; }

    /// <summary>The level the serverinfo named (valid from the gamestate; "" before).</summary>
    public string LevelMap => serverInfo?.MapName ?? "";
    public string LevelGametype => serverInfo?.Gametype ?? "";
    public string? Endpoint { get; private set; }
    public T6NetClientLink? Link => link;

    int Now() => (int)clock.ElapsedMilliseconds;

    // NOT RETAIL, diagnostics: the steps of a connect on the host's console/log (a connect that goes nowhere said nothing).
    void Note(string text) => host.Print?.Invoke("T6 connect: " + text + "\n");
    string? lastNote_;

    /// <summary>"ip:port" or "host:port" (UDP; the default port is 28960). A platform endpoint ("&lt;PLATFORM&gt;:&lt;id&gt;", <see cref="T6PlatformAddress.IsPlatformEndpoint"/>) is routed before this.</summary>
    internal static bool TryParseEndpoint(string text, out IPAddress? address, out int port)
    {
        address = null;
        port = 28960;
        string hostPart = text.Trim();
        int colon = hostPart.LastIndexOf(':');
        if (colon > 0 && hostPart.IndexOf(':') == colon)   // exactly one colon: host:port (an IPv6 literal is not supported here)
        {
            if (!int.TryParse(hostPart[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
                return false;
            hostPart = hostPart[..colon];
        }
        else if (colon >= 0)
            return false;
        if (hostPart.Length == 0)
            return false;
        if (!IPAddress.TryParse(hostPart, out address))
        {
            try { address = Dns.GetHostAddresses(hostPart).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork); }
            catch (System.Net.Sockets.SocketException) { address = null; }
        }
        return address is not null;
    }

    /// <summary>B9: the stats image this client uploads (CL_UploadStats: the 0xc400 byte buffer the server keeps as client_t.stats and reads the
    /// client's classes from, SV_GetClassLoadoutRoot 00468ff0). NOT RETAIL: retail uploads the Demonware stats image; the port's stats are the
    /// local profile (Docs/T6OnlinePlan.md section 2), so the image is this client's own exe profile settings (the buffer its own CAC DDL
    /// root reads), zero padded to the upload size.</summary>
    byte[] OwnStatsImage()
    {
        byte[] image = new byte[T6StatsUplinkClient.BufferSize];
        try
        {
            using (host.Enter())
            {
                // an online game: the account stats (the stats DDL the server's CAC root reads); else the exe profile settings
                byte[]? exe = T6.Game.T6ServerGame.LocalClientStatsImage((uint)host.Engine.sessionModeState, (uint)host.Engine.gameModeState,
                    host.Engine.GamerProfile.exeSettings);
                if (exe is not null)
                    exe.AsSpan(0, Math.Min(exe.Length, image.Length)).CopyTo(image);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // a client without a readable profile uploads the zero image: the server plays it the default classes
        }
        return image;
    }

    // The upload pace is retail's: one 0x4c8 byte packet per 100 ms (the 39 packet image of the live stats: about 4 s), the oldest unacknowledged packet resent by the server's statresponse mask.
    const int StatsBurst = 1, StatsIntervalMs = T6StatsUplinkClient.ResendIntervalMs, StatsResendAfterMs = 0;

    /// <summary>The packets that carry data of <paramref name="image"/>: the image is not compressed, so its last non-zero byte decides (at least one packet; the server completes at that count and the
    /// rest of the 0xc400 buffer stays zero).</summary>
    static int StatsPacketsFor(byte[] image)
    {
        int last = image.Length - 1;
        while (last >= 0 && image[last] == 0)
            --last;
        return Math.Clamp(last < 0 ? 1 : last / T6StatsUplinkClient.PacketSize + 1, 1, T6StatsUplinkClient.MaxPackets);
    }

    /// <summary>Retail wire (T6RetailWire.Enabled): the raw UDP `connect ip:port` path is refused entirely. It fabricates the xuid / steam id and uploads the local stats image
    /// (critique C3), so a retail server is only joined through matchmaking. Null = allowed (the gate is off).</summary>
    internal static string? RetailRefusalForUdp(string endpoint) => T6RetailWire.Enabled
        ? $"connect: '{endpoint}' refused. Retail servers are joined through matchmaking only; a raw ip:port connect would present a fabricated identity and stats"
        : null;

    /// <summary>Retail wire: a platform endpoint must name the retail platform. Null = allowed.</summary>
    internal static string? RetailRefusalForPlatform(string endpoint, OnlineUserId peer) => T6RetailWire.Enabled && !T6RetailWire.IsRetailPlatformName(peer.Platform)
        ? $"connect: '{endpoint}' refused. Only {T6RetailWire.RetailPlatform} endpoints are joined while the retail platform is routed"
        : null;

    // ===== CL_Connect_f 004ddb10 (the network half) =====
    public void Connect(string endpoint)
    {
        Release();
        if (T6PlatformAddress.IsPlatformEndpoint(endpoint))
        {
            ConnectPlatform(endpoint);
            return;
        }
        if (RetailRefusalForUdp(endpoint) is { } refusal)
        {
            Note(refusal);
            throw new T6ComError(1, refusal);
        }
        if (!TryParseEndpoint(endpoint, out IPAddress? address, out int port))
            throw new T6ComError(1, $"connect: cannot resolve '{endpoint}' (the form is ip:port)");
        Endpoint = endpoint;
        var udp = T6UdpDatagram.BindAny(0);
        socket = udp;
        ulong xuid = 0x0110000100000000UL + (ulong)(Environment.ProcessId & 0xffff) + 1;
        byte[] statsImage = OwnStatsImage();
        int statsPackets = StatsPacketsFor(statsImage);
        link = new T6NetClientLink(udp, T6NetAddress.Udp(address!, port), Now, 1000 + (Environment.ProcessId & 0x3fff),
            new T6ConnectIdentity
            {
                Xuid = xuid,
                SteamId = 76561197960265728UL + (xuid & 0xffffff),
                StatsPacketCount = statsPackets,   // the packets that hold the image's data (retail: LiveStats_CompressStats' count)
                Stats = statsImage,
                StatsBurst = StatsBurst,
                StatsIntervalMs = StatsIntervalMs,
                StatsResendAfterMs = StatsResendAfterMs,
            });
        lastKeepaliveMs = Now();
        link.Endpoint.StatsLog = Note;
        T6NetClientEndpoint.Trace = Note;
        Note($"endpoint {link.Endpoint.Id:x} gets the log hook");
        link.CL_Connect(0, @"\name\Player\rate\25000\cg_predictItems\1", null);
        Current = Stage.Handshake;
    }

    // E2: `connect <PLATFORM>:<id>` (STEAM:7656..., LOCAL:<hex>): the same state machine over the engine connections (T6PlatformDatagram, purpose "game").
    // The identity the connect string claims is the signed-in platform user's (T6PlatformAddress.ToXuid), which the server's transport proves independently.
    void ConnectPlatform(string endpoint)
    {
        if (!T6PlatformAddress.TryParse(endpoint, out OnlineUserId peer) || !T6PlatformAddress.TryEncode(peer, T6PlatformAddress.GamePurpose, out T6NetAddress address))
            throw new T6ComError(1, $"connect: cannot parse '{endpoint}' (the form is PLATFORM:id, for example STEAM:76561198000000000)");
        if (RetailRefusalForPlatform(endpoint, peer) is { } refusal)
        {
            Note(refusal);
            throw new T6ComError(1, refusal);
        }
        IT6Online online = T6Online.Current ?? throw new T6ComError(1, "connect: this client has no online services for a platform endpoint");
        if (online.UserId is not { } me)
            throw new T6ComError(1, "connect: the local user is not signed in to the platform");
        var opened = T6PlatformDatagram.Open(online, listen: false);
        if (opened.IsError)
            throw new T6ComError(1, $"connect: the game channel cannot open ({opened.Result})");
        T6PlatformDatagram datagram = opened.Value!;
        datagram.Log = Note;
        Endpoint = endpoint;
        socket = datagram;
        platformOnline = online;
        if (T6RetailWire.Enabled)
        {
            ConnectRetailPlatform(endpoint, online, datagram, address);
            return;
        }
        ulong xuid = T6PlatformAddress.ToXuid(me);
        // Retail wire: the local profile is never uploaded; only the Demonware-read image (null until the online layer supplies it: the handshake then aborts at "requeststats").
        bool retail = T6RetailWire.Enabled;
        byte[]? statsImage = retail ? null : OwnStatsImage();
        int statsPackets = retail ? T6StatsUplinkClient.MaxPackets : StatsPacketsFor(statsImage!);
        link = new T6NetClientLink(datagram, address, Now, 1000 + (Environment.ProcessId & 0x3fff),
            new T6ConnectIdentity
            {
                Xuid = xuid,
                SteamId = xuid,                  // retail LiveSteam_GetUserSteamIDAsXUID: the xuid IS the steam id
                StatsPacketCount = statsPackets,
                Stats = statsImage,
                RetailStats = retail ? T6RetailWire.CurrentStatsImage : null,
                StatsBurst = StatsBurst,
                StatsIntervalMs = StatsIntervalMs,
                StatsResendAfterMs = StatsResendAfterMs,
            });
        lastKeepaliveMs = Now();
        link.Endpoint.StatsLog = Note;
        T6NetClientEndpoint.Trace = Note;
        Note($"endpoint {link.Endpoint.Id:x} gets the log hook");
        link.CL_Connect(0, @"\name\Player\rate\25000\cg_predictItems\1", null);
        Current = Stage.Handshake;
        Note($"platform connect to {endpoint}: the game channel is open, the handshake started (link state {link.State})");
    }

    /// <summary>Retail wire: the map data the retail gamestate decoding needs for a join (null = none: the session ends at the first retail server message, nothing is guessed).</summary>
    internal static Func<LuiCodHost, IT6RetailWorld?>? RetailWorldFactory { get; set; }

    /// <summary>Retail wire: the client-side producer of the player presentation lane (null = the live session's: T6RetailPlayerZoneContent.CreateLiveLane).</summary>
    internal static Func<LuiCodHost, IT6RetailPlayerLane?>? RetailPlayerLaneFactory { get; set; }

    T6RetailBlobSource? retailBlobs;

    // The retail join (T6RetailWire.Enabled): identity from the platform ids, the Demonware-read stats image, the retail userinfo, the Steam connect blob and the
    // connection task gate (T6RetailJoin). Any missing piece refuses the join before a packet leaves.
    void ConnectRetailPlatform(string endpoint, IT6Online online, T6PlatformDatagram datagram, T6NetAddress address)
    {
        var tail = new T6RetailUserInfoTail { Zombies = host.ModeProfile.IsZombies };
        List<KeyValuePair<string, string>> dvars;
        ulong liveXuid;
        using (host.Enter())
        {
            dvars = T6RetailJoin.UserInfoDvars(host.Dvars);
            liveXuid = host.Engine.liveXuid;
            tail.Name = System.Text.Encoding.Latin1.GetString(host.Engine.liveGamertag).TrimEnd('\0');
            (tail.Rank, tail.PrestigeOrLastDaysPlayed) = LuiCodParty.Live_RankAndPrestige_NotRetail(0);
        }
        retailBlobs = new T6RetailBlobSource(online);
        if (!T6RetailJoin.TryBuildIdentity(online, liveXuid, dvars, tail, datagram, address, retailBlobs, out T6ConnectIdentity identity, out string error))
        {
            retailBlobs = null;
            string refusal = $"connect: '{endpoint}' refused. {error}";
            Note(refusal);
            Release();
            throw new T6ComError(1, refusal);
        }
        link = new T6NetClientLink(datagram, address, Now, 1000 + (Environment.ProcessId & 0x3fff), identity)
        {
            RetailWorld = RetailWorldFactory?.Invoke(host) ?? T6RetailContentWorld.TryCreate(host),
            // The retail server sends no t6.player-models lane: this client resolves the players' models as CG_SetNextSnap / BG_UpdatePlayerDObj do.
            RetailPlayerLane = RetailPlayerLaneFactory?.Invoke(host) ?? T6RetailPlayerZoneContent.CreateLiveLane(Note),
        };
        lastKeepaliveMs = Now();
        link.Endpoint.StatsLog = Note;
        T6NetClientEndpoint.Trace = Note;
        link.Endpoint.LoadingNewMap += OnLoadingNewMap;
        link.CL_Connect(0, identity.UserInfo, null);   // the retail userinfo, not the stand-in string
        Current = Stage.Handshake;
        Note($"retail platform connect to {endpoint}: the game channel is open, the handshake starts when the platform connection is up (link state {link.State})");
    }

    /// <summary>CL_ReadPackets before the cgame. Returns the retail error text when the connection ended before a session took it.</summary>
    public string? Pump(int realTimeMs)
    {
        _ = realTimeMs;   // the link runs on its own monotonic clock (cls.realtime of the connection)
        if (link is null || Current == Stage.Idle)
            return null;
        platformOnline?.Pump();   // the platform connections: connect completions, Connected / Closed events (the party code pumps the same facade too; a second call is harmless)
        link.Frame();
        string note = $"{Current} endpoint {link.Endpoint.Id:x} link {link.State} gamestates {link.GamestatesReceived} snapshots {link.SnapshotsReceived} ended {link.SessionEnded}";
        if (note != lastNote_)
        {
            lastNote_ = note;
            Note(note);
        }
        if (link.SessionEnded)
        {
            string reason = string.IsNullOrEmpty(link.EndReason) ? "EXE_ERR_SERVER_TIMEOUT" : link.EndReason;
            Release();
            return reason;
        }
        if (Current == Stage.Handshake)
        {
            host.SetRemoteConnectionState((int)link.State);
            if (T6RetailWire.Enabled)
                link.SendPacketIfReady();   // CL_Frame 006dbb20 -> CL_SendCmd: one packet a second from CA_CONNECTED on (the server sees a live client and resends a dropped gamestate)
            if (link.GamestatesReceived > 0)
                OnGamestate();
        }
        else if (Current == Stage.Loading)
        {
            int now = Now();
            if (T6RetailWire.Enabled)
                link.SendPacketIfReady();   // retail pacing (CL_ReadyToSendPacket): a packet a second while CA_LOADING
            else if (now - lastKeepaliveMs >= 100)
            {
                lastKeepaliveMs = now;
                link.SendPacket();   // the acknowledgements of the snapshots that arrive while the level loads
            }
        }
        return null;
    }

    /// <summary>cl_serverLoadingMap: the server announced a map change ("loadingnewmap") and its new gamestate is awaited (cleared by the gamestate).</summary>
    public bool ServerLoadingMap { get; private set; }

    // CL_SetupForNewServerMap 004dfa70 (recomp cl_main.cpp:3550..3619) for a client of a remote server: the message, cl_serverLoadingMap, the loading screen's map
    // (UI_SetMap). The database sync and screen update belong to the level load that the new gamestate starts. The "uploadStats" console command the retail
    // arm queues first (cl_main.cpp: Cbuf_AddText(localClientNum, "uploadStats\n")) is deliberately NOT run: this port never writes stats to a retail server's account.
    void OnLoadingNewMap(string map, string gametype)
    {
        Note($"Server changing map {map}, gametype {gametype} (uploadStats suppressed)");
        ServerLoadingMap = true;
        using (host.Enter())
            host.UI_SetMap(System.Text.Encoding.Latin1.GetBytes(map), System.Text.Encoding.Latin1.GetBytes(gametype));
    }

    // ===== CL_ParseGamestate: the dvars, then the level change =====
    void OnGamestate()
    {
        string[] cs = link!.GamestateConfigstrings;
        configstrings = cs;
        ServerLoadingMap = false;
        using (host.Enter())
        {
            uint mode = (uint)host.Engine.sessionModeState;
            serverInfo = T6ClientGamestateConfig.ApplyGamestate(host.Dvars, cs, svRunning: false, mode);
            // The Zombies level composition (Com_LoadLevelFastFiles, t6zm 0052c040) reads these two dvars. NOT RETAIL source: the port's
            // server publishes them in the serverinfo / systeminfo strings; a string that does not carry them leaves the client's own.
            foreach (string key in new[] { "ui_zm_gamemodegroup", "ui_zm_mapstartlocation" })
            {
                string value = cs.Length > 0 ? T6InfoString.Value(cs[0], key) : "";
                if (value.Length == 0 && cs.Length > 1)
                    value = T6InfoString.Value(cs[1], key);
                if (value.Length != 0 && host.Dvars.Dvar_FindVar(key) is { } dvar)
                    host.Dvars.Dvar_SetStringFromSource(dvar, System.Text.Encoding.Latin1.GetBytes(value));
            }
            if (serverInfo.MapName.Length == 0)
                throw new T6ComError(1, "CL_ParseGamestate: the serverinfo names no map");
            host.CL_MapLoadingRemote(serverInfo.MapName, serverInfo.Gametype);
        }
        Current = Stage.Loading;
    }

    /// <summary>The session builder takes the connection (the level is loaded). The driver is idle afterwards and the host's pending flag clears.</summary>
    internal Handover Take()
    {
        if (Current != Stage.Loading || link is null || socket is null || serverInfo is null)
            throw new InvalidOperationException("No remote connection is waiting for its session.");
        var handover = new Handover(link, socket, configstrings, serverInfo);
        link = null;
        socket = null;
        Current = Stage.Idle;
        host.RemoteSessionPending = false;
        return handover;
    }

    /// <summary>
    /// C3: the server moved to another level on the connection a session was built from (T6RemoteClientSession.LevelChange; the session is disposed, the front end is
    /// back). The connection is taken over again and treated as a fresh gamestate: CL_ParseGamestate's dvars and serverinfo of the NEW gamestate, then the level load
    /// (CL_MapLoadingRemote), after which the session builder calls <see cref="Take"/> as for the first level. The server keeps the client's slot
    /// (SV_SpawnServer reconnected it), so the handshake and the stats upload do not repeat.
    /// </summary>
    internal void Resume(Handover previous)
    {
        if (Current != Stage.Idle || link is not null)
            throw new InvalidOperationException("Resume: the driver already owns a connection.");
        link = previous.Link;
        socket = previous.Socket;
        link.ResumeAfterLevelChange();
        lastKeepaliveMs = Now();
        host.RemoteSessionPending = true;
        // The UI statements CL_Connect_f (LuiCodHost.CL_ConnectToServer) ran for the first level and a level change does not repeat: the local client is the
        // active one again (CL_SetLocalClientActive 00554840: flag bit 0 and splitscreen_playerCount), the connecting flag (bit 2) is set and no key catcher is
        // left over from the front end. Com_Shutdown's return to the front end had cleared that state, and the second level's HUD / menus did not draw without it.
        using (host.Enter())
        {
            host.Engine.clientUIActiveFlags |= 1 | 4;
            host.Engine.keyCatchers = 0;
            if (host.Dvars.Dvar_FindVar("splitscreen_playerCount"u8) is { } players)
                host.Dvars.Dvar_SetIntFromSource(players, 1, DvarSetSource.Internal);
        }
        // CL_ConnectToServer sets connectionState = CA_CHALLENGING (5) before the level load. The load's CL_StartHunkUsers -> CL_InitUI -> LUI_CoD_Init(true) decides
        // between the FRONT END and the in-game LUI by "every local client disconnected" (connectionState 0): after Com_Shutdown's return to the front end the state
        // was 0, so the second level initialised the front-end LUI (UIRootFull, no controller root UIRoot0, isFrontend = true): no HUD and no in-game menus drew
        // (the empty text list, "LuiCodEvents: isFrontend || !rootActive(1 + controller)" drops every event). The connection is already established, so it is CA_CONNECTED (6): CL_InitLoad 004dbd00 (run first by CL_MapLoadingRemote) resets a state below 6 to 0, which would again be "all disconnected" for the LUI init. 5 here is the net state whose host number is 6.
        host.SetRemoteConnectionState(5);
        Current = Stage.Handshake;
        OnGamestate();                                   // ends in Stage.Loading
    }

    public void Disconnect(string reason)
    {
        if (link is not null && !link.SessionEnded)
            link.Endpoint.Disconnect(Now(), reason);
        Release();
    }

    void Release()
    {
        try { socket?.Dispose(); }
        finally
        {
            socket = null;
            retailBlobs?.Release();
            retailBlobs = null;
            platformOnline = null;
            link = null;
            Current = Stage.Idle;
            serverInfo = null;
            configstrings = [];
        }
    }
}
