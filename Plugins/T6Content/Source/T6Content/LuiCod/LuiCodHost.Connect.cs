using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The client half of joining a server this process does not host (task G2 C1): the `connect <server>` console command, the party's
// CL_ConnectFromParty entry and the non-localhost level hand-over CL_ParseGamestate drives.
//
//   CL_Connect_f            t6mp 005bdba0 (the command body in the server command list, LuiCodCmd.Server.cs); the state machine behind it,
//                           CL_Connect_f 004ddb10 (the network half: getchallenge / connect / the stats upload / the netchan), is the game
//                           module's T6NetClientEndpoint behind <see cref="ILuiCodRemoteClient"/>. This half: the argument check, the server
//                           name (cls.servername), the previous connection ended (CL_Disconnect 004a2ee0), the local client active, the
//                           menus closed, connectionState CA_CHALLENGING (5) with UI flag 4, like CL_MapLoading's non-localhost arm
//                           (0046fdd0, LuiCodHost.MapLoad.cs).
//   CL_ConnectFromParty     t6mp 004e2d20 (server image cl_main.obj): the party's `go` entry (G4): the same connect with the party host's
//                           address. Entry stub: it forwards to the connect; the party packet side is G4's.
//   CL_MapLoadingRemote     CL_ParseGamestate's map change for a server whose name is not "localhost": the level the serverinfo names is
//                           loaded through the SAME client statements SV_SpawnServer runs for the `map` command (SV_Map_f 00891db9 weapon
//                           registry reset, CL_Map_SetupLoadScreen 00638700, CL_AllocatePerLocalClientMemory 00651a50, CL_InitLoad 004dbd00,
//                           CL_MapLoading 0046fdd0, CL_ShutdownAll 006830f0, CL_StartHunkUsers 004316a0, Com_LoadLevelFastFiles 005b4790)
//                           and stops there: no server half follows (SV_SpawnServer's statements after 004a1676 are the server's).
//
// NOT RETAIL / not evidenced: the order of those statements for a non-localhost server is the port's reading of CL_ParseGamestate (the
// recovered cl_parse.cpp does not call CL_MapLoading itself; retail loads the level from CL_MapLoading when the connect handshake
// answers "loadingnewmap"). CL_MapLoading_SetupDevmap (0059c0b0, the offline local-match set-up) is NOT run: a remote client has no local
// private match. connectionState numbers: the host's (CA_CHALLENGING 5, CA_CONNECTED 6, CA_LOADING 8, CA_PRIMED 9, CA_ACTIVE 10).
// ============================================================================

/// <summary>The network half of a client-only connection (implemented by the game module: the netchan, the handshake, the link).</summary>
internal interface ILuiCodRemoteClient
{
    /// <summary>CL_Connect_f's network half for <paramref name="endpoint"/> ("ip:port" over UDP, or "&lt;PLATFORM&gt;:&lt;id&gt;", e.g. STEAM:7656... / LOCAL:&lt;hex&gt;, over the engine connections, G2 E2): the handshake starts and
    /// runs from <see cref="Pump"/>. A previous connection is dropped first.</summary>
    void Connect(string endpoint);

    /// <summary>CL_ReadPackets before the cgame exists (the front end, the connect screen, the level load): one pass of the connection at the
    /// host clock. Returns the retail error text when the connection ended (refused, timed out, kicked), else null.</summary>
    string? Pump(int realTimeMs);

    /// <summary>The connection is dropped (CL_Disconnect): the reliable "disconnect" goes out.</summary>
    void Disconnect(string reason);
}

internal sealed partial class LuiCodHost
{
    /// <summary>The remote client driver of this host (null: `connect` stays the loud trap).</summary>
    public ILuiCodRemoteClient? RemoteClient
    {
        get => remoteClient_ ??= RemoteClientFactory?.Invoke(this);
        set => remoteClient_ = value;
    }

    ILuiCodRemoteClient? remoteClient_;

    /// <summary>Makes the driver on first use (the game module registers its factory after the client may already exist).</summary>
    public Func<LuiCodHost, ILuiCodRemoteClient?>? RemoteClientFactory { get; set; }

    /// <summary>cls.servername of a remote connection ("" when none).</summary>
    public string RemoteServerName => Encoding.Latin1.GetString(CStrOf(clsServername_));

    string? remoteConnectRequest_;

    /// <summary>CL_Connect_f ran and the host has not been handed the request yet: answers the endpoint once.</summary>
    internal bool TakeRemoteConnectRequest(out string endpoint)
    {
        endpoint = remoteConnectRequest_ ?? "";
        if (remoteConnectRequest_ is null)
            return false;
        remoteConnectRequest_ = null;
        return true;
    }

    // ===== t6mp 005bdba0: CL_Connect_f =====
    void ILuiCodServerCommands.CL_Connect_f(LuiCodCmd cmd)
    {
        if (cmd.SV_Cmd_Argc() != 2)
        {
            Print?.Invoke("usage: connect [server]\n");
            return;
        }
        CL_ConnectToServer(Encoding.Latin1.GetString(cmd.SV_Cmd_Argv(1)));
    }

    // The `disconnect` command (007eb420) before a cgame session owns the connection: the driver ends it, the client is back on the front end.
    bool ILuiCodServerCommands.CL_DisconnectRemote(string reason)
    {
        if (RemoteClient is null || remoteConnectRequest_ is null && !RemoteSessionPending)
            return false;
        RemoteClient.Disconnect(reason);
        remoteConnectRequest_ = null;
        RemoteSessionPending = false;
        ClearMapPreload();
        ConnectionState = 0;
        return true;
    }

    /// <summary>A remote connection is between CL_Connect_f and its cgame session (the driver set it at the gamestate, cleared at its end).</summary>
    public bool RemoteSessionPending { get; set; }

    // ===== t6mp 004e2d20: CL_ConnectFromParty (entry stub for G4) =====
    /// <summary>The party member's join of the host a `go` named (PartyHost_SendGo): the same connect, from the party. NOT RETAIL: the
    /// party-specific statements of 004e2d20 (the session's host info, the connect flags 4) are G4's; this is the connect's entry.</summary>
    internal void CL_ConnectFromParty(string endpoint) => CL_ConnectToServer(endpoint, fromParty: true);

    void ILuiCodServerCommands.CL_ConnectFromParty(string endpoint) => CL_ConnectFromParty(endpoint);

    void CL_ConnectToServer(string endpoint, bool fromParty = false)
    {
        Print?.Invoke($"T6 connect: CL_ConnectToServer '{endpoint}' (connection state {ConnectionState}, remote driver {(RemoteClient is null ? "MISSING" : "present")})\n");
        var driver = RemoteClient ?? throw new HksTrapException(0x005bdba0, "CL_Connect_f: the host has no remote client driver");
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            Print?.Invoke("usage: connect [server]\n");
            return;
        }
        // The previous connection ends (CL_Connect_f: CL_Disconnect 004a2ee0 of a connected client).
        // Not for the state the party preload itself set up (it runs as retail's does, after CL_SetLocalClientConnectionState(CA_CONNECTING) in 005525a0):
        // disconnecting would drop the world it just loaded.
        bool preloaded = fromParty && partyPreloadedMap_ is not null;
        if (ConnectionState != 0 && !preloaded)
            CL_Disconnect_desc(0);
        // CL_ConnectFromParty 005525a0 (recomp cl_main.cpp:690-693) sets CUI flag 8 under useMapPreloading, else clears it: a connect that did not preload (the `connect`
        // command, useMapPreloading off) clears it, so its gamestate loads the level as ever.
        if (!preloaded)
            ClearMapPreload();
        waitingForServer_ = false;
        serverLoadingMap_ = false;
        Array.Clear(clsServername_);
        Strncpyz(clsServername_, Encoding.Latin1.GetBytes(endpoint), 0x100);
        if ((Engine.clientUIActiveFlags >> 1 & 1) != 0)
        {
            CL_SetLocalClientActive_desc(0, true);
            UI_SetActiveMenu(0, 0);
        }
        Engine.keyCatchers = 0;
        ConnectionState = 5;                    // CA_CHALLENGING
        Engine.clientUIActiveFlags |= 4;
        if (preloaded)
            Engine.clientUIActiveFlags |= MapPreloadedUiFlag;                    // 005525a0: flags |= 8
        remoteConnectRequest_ = endpoint;
        RemoteSessionPending = true;
        driver.Connect(endpoint);
        Print?.Invoke($"T6 connect: the driver started the connection to '{endpoint}' (connection state {ConnectionState})\n");
    }

    /// <summary>The host's connectionState follows the connection's: <paramref name="netState"/> is the netchan state machine's number
    /// (Connecting 3 .. Primed 8); the host numbers one higher from Connecting on (its CA_CHALLENGING is 5).</summary>
    internal void SetRemoteConnectionState(int netState)
    {
        int state = netState >= 3 ? netState + 1 : netState;
        if (state is >= 4 and <= 9)
            ConnectionState = state;
    }

    /// <summary>
    /// CL_ParseGamestate -> the level change of a remote connection (see the banner): <paramref name="map"/> / <paramref name="gametype"/>
    /// are the serverinfo's. The level request goes to the host's level travel (LevelHost.LoadLevel, the same hand-over `map` uses); no
    /// server is spawned. ConnectionState becomes CA_LOADING (8).
    /// </summary>
    internal void CL_MapLoadingRemote(string map, string gametype)
    {
        byte[] mapBytes = Encoding.Latin1.GetBytes(map), gametypeBytes = Encoding.Latin1.GetBytes(gametype);
        var plan = PlanRemoteLevelLoad(map);
        if (plan == RemoteLevelLoad.UsePreloaded)
        {
            CL_MapLoadingPreloaded(mapBytes);
            return;
        }
        if (plan == RemoteLevelLoad.ReloadOtherMap)
        {
            // NOT RETAIL: retail skips the load on flag 8 whatever the gamestate names (the preloaded world is then the wrong one); the port loads the map the server names,
            // as a connect without a preload does.
            Print?.Invoke($"T6 connect: the preloaded level '{partyPreloadedMap_}' is not the server's '{map}': loading '{map}'\n");
        }
        ClearMapPreload();
        // SV_Map_f 00891db9..00891dc7: the weapon registry is emptied; the client's CG_SetupWeaponDef fills it from the configstrings.
        Engine.Weapons.BG_ShutdownWeaponDefFiles();                             // 005b8930
        Engine.Weapons.BG_ShutdownWeaponDefFilesOfSource_desc(1);               // 006afec0(1)
        Engine.Weapons.BG_ShutdownWeaponDefFilesOfSource_desc(2);               // 006afec0(2)
        CL_Map_SetupLoadScreen_desc(mapBytes);                                  // 00638700
        CL_AllocatePerLocalClientMemory(3);                                     // 00651a50(map, 3)
        T6WindowPump.Service();
        CL_InitLoad(mapBytes, gametypeBytes);                                   // 004dbd00 (UI_SetMap: the loading screen's map / gametype)
        T6WindowPump.Service();
        if (Dvars.Dvar_FindVar("mapname"u8) is { } mapnameDvar)
            Dvars.Dvar_SetStringFromSource(mapnameDvar, mapBytes);              // SV_SpawnServer 004a14cc..: sv_mapname / mapname
        // CL_MapLoading 0046fdd0 without its servername reset (the server name stays the remote one): UI flags, key catchers, the flag
        // that the loading screen shows.
        if ((Engine.clientUIActiveFlags >> 1 & 1) != 0)
        {
            waitingForServer_ = false;
            Engine.clientUIActiveFlags &= unchecked((int)0xffffffbf);
            Engine.keyCatchers = 0;
            serverLoadingMap_ = true;
            waitingOnServerToLoadMap_ = false;
        }
        CL_ShutdownAll();                                                       // 006830f0
        T6WindowPump.Service();
        if ((Engine.clientUIActiveFlags >> 1 & 1) != 0)
            CL_StartHunkUsers();                                                // 004316a0
        T6WindowPump.Service();
        ConnectionState = 8;                                                    // CA_LOADING
        Com_LoadLevelFastFiles(mapBytes);                                       // 005b4790 -> LevelHost.LoadLevel
    }

    /// <summary>CUI flag 8 of clientUIActives[0].flags: CL_ConnectFromParty preloaded the map (005525a0), so CL_ParseGamestate must not load it again.</summary>
    internal const int MapPreloadedUiFlag = 8;

    string? partyPreloadedMap_;

    /// <summary>The level the party preload (CL_Client_PartyPreloadMap_desc) loaded for the connect in progress while CUI flag 8 holds (null: none; the gamestate loads its level).</summary>
    public string? PartyPreloadedMap => (Engine.clientUIActiveFlags & MapPreloadedUiFlag) != 0 ? partyPreloadedMap_ : null;

    /// <summary>The preload bookkeeping and CUI flag 8 end (the connect was replaced or ended, or its gamestate consumed the preload).</summary>
    internal void ClearMapPreload()
    {
        partyPreloadedMap_ = null;
        Engine.clientUIActiveFlags &= ~MapPreloadedUiFlag;
    }

    internal enum RemoteLevelLoad { LoadLevel, UsePreloaded, ReloadOtherMap }

    /// <summary>What CL_ParseGamestate's level load does for <paramref name="gamestateMap"/>: with CUI flag 8 set (cl_cgame_mp.cpp:1012-1040, dump 00544340 via 0054d9d0) retail skips
    /// Com_InitDObj + Com_LoadLevelFastFiles. NOT RETAIL: a gamestate for another map than the preload falls back to the load.</summary>
    internal static RemoteLevelLoad PlanRemoteLevelLoad(bool flag8, string? preloadedMap, string gamestateMap) =>
        !flag8 || preloadedMap is null ? RemoteLevelLoad.LoadLevel
        : string.Equals(preloadedMap, gamestateMap, StringComparison.OrdinalIgnoreCase) ? RemoteLevelLoad.UsePreloaded
        : RemoteLevelLoad.ReloadOtherMap;

    RemoteLevelLoad PlanRemoteLevelLoad(string gamestateMap) =>
        PlanRemoteLevelLoad((Engine.clientUIActiveFlags & MapPreloadedUiFlag) != 0, partyPreloadedMap_, gamestateMap);

    // The gamestate of the map CL_ConnectFromParty preloaded. Retail's CL_ParseGamestate (CL_InitCGame 004d0740) runs CL_AllocatePerLocalClientMemory, sets CA_LOADING and skips
    // the load; CL_Map_SetupLoadScreen (DB_ReleaseXAssets: it would unload the world in use), CL_InitLoad, CL_ShutdownAll and CL_StartHunkUsers were the preload's (005524d0 /
    // 005525a0) and do not run again. The level may be loaded already or still loading: the single load's hand-over (LevelHost) is what the session builder waits for.
    void CL_MapLoadingPreloaded(byte[] mapBytes)
    {
        Engine.Weapons.BG_ShutdownWeaponDefFiles();                             // 005b8930 (the registry the client's configstrings rebuild)
        Engine.Weapons.BG_ShutdownWeaponDefFilesOfSource_desc(1);               // 006afec0(1)
        Engine.Weapons.BG_ShutdownWeaponDefFilesOfSource_desc(2);               // 006afec0(2)
        CL_AllocatePerLocalClientMemory(3);                                     // 00651a50 (CL_InitCGame's first statement)
        if (Dvars.Dvar_FindVar("mapname"u8) is { } mapnameDvar)
            Dvars.Dvar_SetStringFromSource(mapnameDvar, mapBytes);              // Dvar_SetStringFromSource(sv_mapname) cl_cgame_mp.cpp:1003
        if ((Engine.clientUIActiveFlags >> 1 & 1) != 0)
        {
            waitingForServer_ = false;
            Engine.clientUIActiveFlags &= unchecked((int)0xffffffbf);
            Engine.keyCatchers = 0;
            serverLoadingMap_ = true;
            waitingOnServerToLoadMap_ = false;
        }
        Print?.Invoke($"T6 connect: '{Encoding.Latin1.GetString(mapBytes)}' was preloaded (CUI flag 8): the gamestate does not load it again\n");
        ConnectionState = 8;                                                    // CA_LOADING (cl_cgame_mp.cpp:1042)
        // The preload is consumed. NOT RETAIL: retail leaves flag 8 set until the next CL_ConnectFromParty; a later level change of this connection must load its level.
        ClearMapPreload();
    }

    /// <summary>
    /// The host's frame for a connection that has no cgame session yet (CL_ReadPackets in CA_CHALLENGING .. CA_LOADING): the driver's pass; a
    /// connection that ended (refused, kicked, timed out) returns the client to the front end with the retail error popup.
    /// </summary>
    internal void RemoteClientFrame(int realTimeMs)
    {
        // A session that ended in game (the server's disconnect / error / timeout): the popup opens once the front end is back.
        if (pendingRemoteErrorPopup_ is { } pending && ConnectionState == 0 && UiStarted)
        {
            pendingRemoteErrorPopup_ = null;
            OpenRemoteErrorPopup(pending);
        }
        if (RemoteClient is not { } driver || !RemoteSessionPending)
            return;
        string? ended = driver.Pump(realTimeMs);
        if (ended is null)
            return;
        RemoteConnectionEnded();
        OpenRemoteErrorPopup(ended);
    }

    string? pendingRemoteErrorPopup_;

    /// <summary>An in-game remote session ended with the retail text <paramref name="reasonKey"/>: the popup waits for the front end.
    /// A local `disconnect` (PLATFORM_DISCONNECTED_FROM_SERVER) and the server's quit (EXE_SERVERKILLED) both show it, as retail's
    /// Com_Error(ERR_DROP) / CL_Disconnect_f of a dropped client does.</summary>
    internal void QueueRemoteErrorPopup(string reasonKey) => pendingRemoteErrorPopup_ = reasonKey;

    /// <summary>The connection ended: connectionState CA_DISCONNECTED and the error popup with the retail text key (Com_SetErrorMessage
    /// 004a9080 + UI_OpenErrorPopup 00695540, the arm a refused connect takes).</summary>
    internal void OpenRemoteErrorPopup(string reasonKey)
    {
        using (Enter())
        {
            if (ConnectionState != 0)
                CL_Disconnect_desc(0);
            LuiCodParty.Com_SetErrorMessage_desc(LuiCStr.Copy(Encoding.Latin1.GetBytes(reasonKey)));
            UI_OpenErrorPopup(Engine.primaryLocalClient);
        }
    }

    /// <summary>CL_ParseGamestate's connection end for a remote client that returns to the front end (the error popup text is
    /// <paramref name="reason"/>, a localized-string key): the same Com_Shutdown tail a listen session takes (FrontEndReturn.cs).</summary>
    internal void RemoteConnectionEnded()
    {
        ClearMapPreload();
        remoteConnectRequest_ = null;
        RemoteSessionPending = false;
    }
}
