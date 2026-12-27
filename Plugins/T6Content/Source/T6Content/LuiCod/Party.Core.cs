using System.Text;
using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The party's life cycle on the client (party.obj of t6mp): Party_Awake / Party_Sleep / Party_StopParty, the lobby
// switch, the client's CL_Live_StartPartyHost and the console commands the lobby menus execute
// ("xstartlocalprivateparty", "xstartpartyhost", "party_statechanged", "party_updateActiveMenu", "leaveAllParties"),
// transcribed from the decrypted t6mp image. Memory: Party.Globals.cs.
// ============================================================================

/// <summary>The client services the party code calls on the host (UI_SetActiveMenu, the level preload).</summary>
internal interface ILuiCodPartyClient
{
    /// <summary>t6mp 005c2cb0: UI_SetActiveMenu(localClientNum, menu).</summary>
    int UI_SetActiveMenu(int localClientNum, int menu);
    /// <summary>t6mp 005c4c80: Menus_CloseAll of the front-end display context (006d6970), then UI_SetActiveMenu(lcn, 0).</summary>
    void UI_CloseAllMenus(int localClientNum);

    /// <summary>t6mp 007f4e50: the sv map preload PartyHost_StartMatch runs (CL_Client_LevelLoadRestart_desc).</summary>
    void CL_Client_LevelLoadRestart(ReadOnlySpan<byte> mapName, ReadOnlySpan<byte> gametype);
    /// <summary>dump 005524d0 (CL_ConnectFromParty 005525a0): the party client's map preload before it connects (retail wire).</summary>
    void CL_Client_PartyPreloadMap(ReadOnlySpan<byte> mapName, ReadOnlySpan<byte> gametype);

    /// <summary>t6mp 00548b80: Com_LocalClient_SetBeingUsed (the client's, with the LUI event).</summary>
    void Com_LocalClient_SetBeingUsed(int localClientNum, bool beingUsed);

    /// <summary>t6mp 0055ee50 inverted: g_loadingAssets (012c6f1c) != 0, the database still loading the level's zones
    /// (the host's level load, ILuiCodLevelHost).</summary>
    bool DB_LoadingAssets();

    /// <summary>clientUIActives[0].connectionState.</summary>
    int ConnectionState { get; }

    /// <summary>t6mp 00695540: UI_OpenErrorPopup(localClientNum).</summary>
    void UI_OpenErrorPopup(int localClientNum);
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The host's client services for the party code.</summary>
    public ILuiCodPartyClient? PartyClient;
}

internal static partial class LuiCodParty
{
    static ILuiCodPartyClient Client =>
        E.PartyClient ?? throw new InvalidOperationException("LuiCodEngine.PartyClient is not set");

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00477b10: Party_Sleep(party): an active party goes inactive (+0x9590 = 0); one that was joining another party
    // (+0x9588) gets the "@XBOXLIVE_CANTJOINSESSION" disconnect (0304f638 = 3, 007f1f50).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Party_Sleep(uint party)
    {
        if (M.I32(party + 0x9590) == 0)
            return;
        bool joining = M.I32(party + 0x9588) != 0;
        if (joining)
            PartyNet_Log("Party_Sleep of a party that is joining a host (the join is dropped); caller: " +
                string.Join(" <- ", new System.Diagnostics.StackTrace(1, false).GetFrames().Take(7).Select(frame => frame.GetMethod()?.Name)));
        M.W32(party + 0x9590, 0);
        EngineSession_PartySleep_NotRetail(party);      // NOT RETAIL (D1): the Party session's members leave, the Match session is retained
        if (joining)
            PartyNet_AbortJoin(party);      // O4b: 007f1f50's "@XBOXLIVE_CANTJOINSESSION" disconnect: the join to the remote host is dropped
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f1a90: Party_StopParty(party, keepPartyTogether) (00657160 passes a third, unread 0). The theater block of
    // g_lobbyData in game mode 5 (demo idle 005d7830, not shutting down 0054e8c0: the file-share abort, the stream
    // buffer, demoFileId / size / retry, ui_demoname = ""); g_partyData stops a running livestream (007ef890 /
    // 007ef940); the QoS probes cancelled (006d3fc0(0)); the session's tasks cancelled and waited on (005170e0 /
    // 004014c0 / 00517f90). A running party we are in: a host sends every remote member the end message (the
    // loopback host itself is skipped, a second local member removed by 0064a5e0) and clears its own local host member
    // (00436e00); a game lobby with a used local client wakes the private party (for session modes other than 1 / 0
    // through "xstartprivateparty") -- g_partyData wakes (Party_Awake) when it is in party and not hosted; a client of a
    // remote host disconnects (007f1a10 / 00487ee0). Then PartyHost_ClearMembers; a created session (+8) and the
    // presence session deleted (00654590); the lobby's matchmaking record (02f07840 / 02f07830 / 005728e0: the
    // Demonware match recorder); the migration data (00432110 with the session's controller); party_vetoButtonVisible,
    // party_vetoPassed, party_readyButtonVisible, party_readyAllowOnlyLocalPlayers = 0; party_hostname = ""; a party
    // (partyId 1) sets party_playerCount 1; areWeHost cleared (PartyUI_UpdateHost); inParty / joiningAnotherParty = 0,
    // localPlayerFlags[0] bit 0 clear, lastSessionSearch = now + random % party_mergingJitter; 00636d80(party, 0) (the
    // migrate client state); rejoining (+0x9629) = 0; hostData (0x30) and g_lobbyData's lobbyBans (0x100) cleared;
    // currentHost.isDedicated (+0x94ac) = 0; demoFileId (+0x95a8, 8) = 0; with every local client disconnected
    // (005c09c0): clientUIActives[lcn(0)].flags bit 2 cleared and the presence reset (006ba870(0)).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Party_StopParty(uint party, bool keepPartyTogether)
    {
        if (party == g_lobbyData && GameModeIsMode(5))
            throw new HksTrapException(0x007f1ab4, "Party_StopParty of the theater lobby (the demo file share) is not transcribed yet");
        if (party == g_partyData && Party_LivestreamActive_desc())
            throw new HksTrapException(0x007ef940, "Party_StopParty: stopping a livestream");
        Party_CancelQoSProbes_desc(0);
        uint session = M.U32(party);
        if (session != 0 && Session_SessionTasksInProgress(session))
        {
            Session_CancelIndividualSessionTasksAndPump(session);
            Session_WaitOnSessionTasks(session, Now());
        }
        if (M.I32(party + 0x9590) != 0 && M.I32(party + 0x958c) != 0)
        {
            bool remoteClientDone = false;
            if (M.I32(party + 0x9584) == 0)
            {
                // RECOVERY FIX (recomp 68abd3b, dump 00568310 at 00568445..0056847c; t6mp 007f1d5e -> 007f1a10 / 00487ee0): a client of a remote host. 005677d0 [t6mp 007f1a10]: while an
                // invite is being accepted (g_acceptingInvite), the party that invite joins (g_partyData; g_lobbyData when the party we stop is the private party) drops its join state
                // and its session handle / info (+8, +9..0x45) -- not when we stop the lobby while g_partyData is in party. Then, unless no local client is in use, the client
                // PartyClient_DisconnectFromHost (00567d50 [t6mp 00487ee0]) with an empty reason, which tells the host, clears the party and wakes the private party itself; the rest
                // of this arm is skipped (dump LABEL_51).
                if ((E.invitePending || E.inviteJoinPending) && !(party == g_lobbyData && M.I32(g_partyData + 0x958c) != 0))
                {
                    uint joining = party == g_lobbyData ? g_partyData : g_lobbyData;
                    Party_ClearJoinParty(joining);
                    uint joiningSession = M.U32(joining);
                    if (joiningSession != 0)
                    {
                        M.W8(joiningSession + 8, 0);
                        MemZero(joiningSession + 9, 0x3d);
                    }
                }
                if (!Com_LocalClients_NoneUsed_desc())
                    PartyClient_DisconnectFromHost(party, LuiCodSeam.Com_ControllerIndexes_GetPrimary(), "", keepPartyTogether, false);
                else
                    PartyNet_ClientDrop(party, M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize).ToArray());   // NOT RETAIL: the port's transport still closes
                remoteClientDone = true;
            }
            else if (PartyId(party) == 0 && keepPartyTogether && M.I32(g_partyData + 0x9584) != 0 &&
                PartyHost_SendPartyAwakeMsgToParty(g_partyData, M.I32(M.U32(party) + 0x5b8)))
            {
                // 007f1ba5 [dump 00568310 at 0056848c..005684c8]: only when the awake message went out to the private party ("%ipawake", 0056eea0): the reconnect popup is shown and
                // partyStartTimeMs (+0xb2d0) = now. (The port's controller is the lobby session's create controller; retail's is a field of the lobby session.)
                UI_OpenPopup_desc(0, "popup_reconnectingtoparty"u8);
                M.W32(g_partyData + 0xb2d0, Now());
            }
            for (int i = 0; i < 0x12 && !remoteClientDone && M.I32(party + 0x9584) != 0; ++i)
            {
                uint member = Member(party, i);
                if (M.U8(member) < 3)
                    continue;
                if (M.I32(member + 0xa4) == 2)
                {
                    if (i != HostNum(party))
                        throw new HksTrapException(0x0064a5e0, "PartyHost_RemoveLocalPlayer (a second local member)");
                    continue;
                }
                // 007f1cb8 [R]: a hosting party tells every remote member the end message (PartyHost_RemovePlayer(party, i, true, ""): "%iendparty").
                // A client's other members are copies of the host's state, not connections.
                if (M.I32(party + 0x9584) != 0)
                    Party_StopParty_RemoveMember(party, i, keepPartyTogether);
            }
            if (M.I32(party + 0x9584) != 0 && !remoteClientDone)
                Party_ClearLocalHostMember_desc(party);
            bool wakeParty;
            if (remoteClientDone)
            {
                wakeParty = false;      // PartyClient_DisconnectFromHost woke the private party (dump 00568310 LABEL_51 skips the host arm's wake)
            }
            else if (PartyId(party) == 0 && !Com_LocalClients_NoneUsed_desc())
            {
                if (M.I32(g_partyData + 0x958c) == 0)
                {
                    if (!SessionModeIsMode(1) && !SessionModeIsMode(0))
                        CL_Party_StartPrivateParty(0);     // 007f1d20: Cbuf_ExecuteBufferInternal("xstartprivateparty") (004e78c0), run at once
                    wakeParty = M.I32(g_partyData + 0x958c) != 0;
                }
                else
                {
                    wakeParty = true;
                }
            }
            else
            {
                wakeParty = M.I32(g_partyData + 0x958c) != 0;
            }
            if (wakeParty && M.I32(g_partyData + 0x9584) == 0)
                Party_Awake(g_partyData, LuiCodSeam.Com_ControllerIndexes_GetPrimary());
        }
        PartyHost_ClearMembers(party);
        session = M.U32(party);
        if (session != 0 && M.U8(session + 8) != 0)
        {
            Session_DeleteSession(session);
            uint presence = M.U32(party + 4);
            if (presence != 0)
                Session_DeleteSession(presence);
        }
        if (party == g_lobbyData && M.I32(party + 0x958c) != 0)
        {
            E.matchRecordEndState_desc = 1;                    // 007f1dc7: 02f07840 = 1
            E.matchRecordEndTime_desc = Now();                 // 02f07830 = Sys_Milliseconds (005bd480)
            Live_MatchRecordFlush_desc();                      // 005728e0
        }
        session = M.U32(party);
        if (session != 0 && PartyId(party) == 0)
        {
            MemZero(s_migrateClientData, 0x1e0);
            MemZero(s_migrateHostData, 0x1b8);
        }
        SetBool("party_vetoButtonVisible"u8, false);
        SetBool("party_vetoPassed"u8, false);
        SetBool("party_readyButtonVisible"u8, false);
        SetBool("party_readyAllowOnlyLocalPlayers"u8, false);
        SetString("party_hostname"u8, ""u8);
        if (PartyId(party) == 1)
            SetInt("party_playerCount"u8, 1);
        if (M.I32(party + 0x9584) != 0)
        {
            M.W32(party + 0x9584, 0);
            PartyUI_UpdateHost(party);
        }
        M.W32(party + 0x958c, 0);
        M.W32(party + 0x9588, 0);
        M.W32(party + 0x9578, M.U32(party + 0x9578) & 0xfffffffe);
        Party_ResetSessionSearchTime(party);
        PartyMigrate_ResetClient_desc(party, false);
        M.W8(party + 0x9629, 0);
        MemZero(party + 0x9530, 0x30);
        MemZero(g_lobbyBans, 0x100);
        M.W8(party + 0x94ac, 0);
        M.W32(party + 0x95a8, 0);
        M.W32(party + 0x95ac, 0);
        if (CL_AllLocalClientsDisconnected_desc())
        {
            int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
            if (lcn != -1)
                E.clientUIActiveFlags &= ~4;
            Live_ClearPresence_desc(0);
        }
    }

    // t6mp 00636d80 (descriptive PartyMigrate_ResetClient_desc(party, start)): a game lobby only: start -> 012bd9d0 =
    // now, party +0xc = now, clientState (012bd9c0) = 3; else currentNominee (012bd9cc) = 0, clientState = 0.
    static void PartyMigrate_ResetClient_desc(uint party, bool start)
    {
        if (PartyId(party) != 0)
            return;
        if (start)
        {
            M.W32(0x012bd9d0, Now());
            M.W32(party + 0xc, Now());
            M.W32(0x012bd9c0, 3);
            return;
        }
        M.W32(0x012bd9cc, 0);
        M.W32(0x012bd9c0, 0);
    }

    // t6mp 007ef890 (descriptive): a livestream is running. Every arm that answers true needs CL_IsWebmCaptureActive
    // (006ab470), and the WebM capture is not part of the port: false.
    static bool Party_LivestreamActive_desc()
    {
        if (CL_IsWebmCaptureActive())
            throw new HksTrapException(0x007ef890, "a running WebM livestream capture");
        return false;
    }

    /// <summary>t6mp 006ab470: CL_IsWebmCaptureActive: the capture-active byte (02b47379; written by the WebM capture
    /// start / stop 0040beb5, which the port has no path to), so false.</summary>
    public static bool CL_IsWebmCaptureActive() => E.webmCaptureActive;

    // t6mp 006d3fc0(controller): 0049b150 (online Demonware net: the QoS prober's cancel) and TaskManager2_ClearTasks
    // (0054b360(task_qosProbe 00c8b368)).
    static void Party_CancelQoSProbes_desc(int controller)
    {
        _ = controller;
        // 0049b150 (online net): bdQoSProbe::cancelProbes. NOT RETAIL: the engine's qosProbe task is a local ping estimate, there is no
        // prober to cancel besides the task itself.
        TaskManager2_ClearTasks(task_qosProbe);
    }

    // t6mp 00614ea0 (descriptive): no local client's clientGameStates used bit (flags & 1) is set (one local client).
    static bool Com_LocalClients_NoneUsed_desc() => (E.clientGameStates[0].flags & 1) == 0;

    // t6mp 005c09c0: CL_AllLocalClientsDisconnected: no clientUIActives entry active (flags & 1) with connectionState
    // >= 4 (the 00644610 / 00968300 prelude: 00968300 answers 0).
    static bool CL_AllLocalClientsDisconnected_desc()
    {
        var host = RenderHostConnectionState();
        return !((E.clientUIActiveFlags & 1) != 0 && host >= 4);
    }

    static int RenderHostConnectionState() =>
        (Lui.Lui.RenderHost as LuiCodHost ?? throw new InvalidOperationException("the LUI render host is not a LuiCodHost")).ConnectionState;

    /// <summary>t6mp 006ea190: Com_LocalClients_GetUsedControllerCount: the used local clients (one on PC).</summary>
    static int Com_LocalClients_GetUsedControllerCount_desc() => (E.clientGameStates[0].flags & 1) != 0 ? 1 : 0;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005e8ce0: Party_Awake(party, controller). Already active: nothing. The gate: signed in (005913f0) in session
    // mode system link (1) or offline (0); else signed in to Live (004c7c40: state 2) with a net connection (00684540:
    // `mov al, 1`). Active; party_vetoButtonVisible = 1, party_vetoPassed = 0, party_readyButtonVisible = 1,
    // party_readyAllowOnlyLocalPlayers = 0; lastSessionSearch = now + random % party_mergingJitter. Not in party:
    // done. restartMatchmakingTimer = party_restartMatchmakingTimer * 1000. A host: g_partyData stores its privacy
    // setting 0x22 (00580b40); PartyHost_ResetState (005030f0); partyTimer = 0, lobbyBeginTime = now; for the private
    // party the voice registration of its members (0048f310 / 0058a6d0); party_playerCount; isReady and vetoedMap of
    // every member cleared (00475400 / 005af7d0); the private party: g_dontUpdateTeamsHack = 0, interEndTime = 0, the
    // voice unregistration of lobby-absent members (0057f4f0), the missing local clients added (0045c120),
    // PartyClient_SwitchLobbiesIfNeeded; a game lobby: interEndTime = now + (restartMatchmakingTimer, or
    // party_minLobbyTime * 1000 (0 in game mode 6)) -- the demo-upload estimate while "LiveFileShareWriteFile" runs
    // with data pending (00663990 / 0050d850) --, online the next playlist (006ef7c0), the voice unregistration,
    // PartyClient_SwitchLobbiesIfNeeded. Not a host: the heartbeat acks (007eff30) and, for the private party, the
    // reconnect popup. Then a game lobby: Live_SetLobbyPresence, lobbyFlags state 0x20 (009a1670 is the anti-tamper
    // probe), party_forceMigrateAfterRound -> firstLobby = 1, a pending migrateAfterRound -> 0054b7f0
    // (PartyMigrate_RequestFindBestHost: online only), LUI_CoD_SystemNeedsUpdate(controller, 1); a party: its presence
    // unless the lobby runs in party, party_isPreviousMapVoted = 0, LUI_CoD_SystemNeedsUpdate(controller, 0). Last:
    // currentHost's packet times = now, veto = 0, ready = 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Party_Awake(uint party, int controller)
    {
        if (M.I32(party + 0x9590) != 0)
            return;
        bool signedIn = Live_SignInState_desc(controller) > 0;
        if (!signedIn || (!SessionModeIsMode(1) && !SessionModeIsMode(0)))
        {
            int state = Live_SignInState_desc(controller);
            if (!(state > 0 && state == 2))
                return;
        }
        M.W32(party + 0x9590, 1);
        EngineSession_PartyAwake_NotRetail(party);      // NOT RETAIL (D1): the awake party is the engine's Party / Match session
        SetBool("party_vetoButtonVisible"u8, true);
        SetBool("party_vetoPassed"u8, false);
        SetBool("party_readyButtonVisible"u8, true);
        SetBool("party_readyAllowOnlyLocalPlayers"u8, false);
        Party_ResetSessionSearchTime(party);
        if (M.I32(party + 0x958c) == 0)
            return;
        M.W32(party + 0x9614, DvarInt("party_restartMatchmakingTimer"u8) * 1000);
        bool remoteHost = M.I32(party + 0x9584) == 0;
        if (remoteHost)
        {
            // 005e8f94 [R] ("Not a host: the heartbeat acks (007eff30)"): every local member acks the host's heartbeat. The reconnect popup of a
            // private-party client is not transcribed (cosmetic; the host tells a lost client "rejoin" itself).
            PartyClient_AllLocalClientsSendHeartbeatAck(party);
            // NOT RETAIL: the dvars the front-end reset after a match (Dvar_ResetDvars 8 / 0x100 in CompleteLocalMatchShutdown) include party_playerCount, which a CLIENT only
            // rewrites when the host's next party state is parsed (PartyClient_DoneParsingPartyState); the member list it kept across the match is still right, so the count is
            // restored from it here instead of waiting for a state the host has no reason to resend.
            Party_SetPlayerCountDvar_desc(party);
            Party_AwakeTail_NotRetail(party, controller);
            return;
        }
        if (party == g_partyData)
            M.W32(party + 0x95c0, (uint)E.GamerProfile.GamerProfile_GetInt(0x22, controller));      // 005e8df4 [R]: g_partyData stores its privacy setting 0x22 (00580b40)
        PartyHost_ResetState(party, controller);
        M.W32(party + 0x9610, 0);
        M.W32(party + 0xb2c0, Now());
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            byte status = M.U8(member);
            // 005e8e3b: the private party's members are registered with the voice system (0048f310 / 0058a6d0). NOT RETAIL: the port has no voice.
        }
        Party_SetPlayerCountDvar_desc(party);
        for (int i = 0; i < 0x12; ++i)
            M.W8(Member(party, i) + 0x29, 0);
        for (int i = 0; i < 0x12; ++i)
            M.W32(Member(party, i) + 0x10c, 0);
        if (PartyId(party) == 1)
        {
            // 005e8e94 [R, from the banner above]: the private party: g_dontUpdateTeamsHack = 0, interEndTime = 0, the voice unregistration of lobby-absent members
            // (0057f4f0), the missing local clients added (0045c120), PartyClient_SwitchLobbiesIfNeeded; then the common tail.
            M.W8(g_dontUpdateTeamsHack, 0);
            M.W32(party + 0x960c, 0);
            PartyHost_SyncVoiceDataForAllPlayers(party);
            if (Party_FindMemberByXUID(party, Live_UserGetXuid_desc(controller)) < 0)
            {
                int slot = HostNum(party);
                if (M.U8(Member(party, slot)) > 2)
                {
                    slot = -1;
                    for (int i = 0; i < 0x12 && slot < 0; ++i)
                        if (M.U8(Member(party, i)) == 0) slot = i;
                }
                if (slot >= 0)
                    PartyHost_AddLocalPlayer(party, controller, slot);
            }
            PartyClient_SwitchLobbiesIfNeeded(controller, party, false);
            Party_AwakeTail_NotRetail(party, controller);
            return;
        }
        int minLobbyTime = GameModeIsMode(6) ? 0 : DvarInt("party_minLobbyTime"u8);
        int delay;
        if (!LiveFileShare_WriteIdle_desc())
            throw new HksTrapException(0x005e8f05, "Party_Awake: the demo upload estimate (0050d850)");
        delay = M.I32(party + 0x9614);
        if (delay <= 0)
            delay = minLobbyTime * 1000;
        M.W32(party + 0x960c, Now() + delay);
        if (Live_IsOnlineModeEnabled())
            Party_ChooseNextPlaylist_desc(controller);       // 006ef7c0: the next playlist entry (O2b's Party_ChooseNextPlaylist, recomp 004fac50)
        PartyHost_SyncVoiceDataForAllPlayers(party);
        PartyClient_SwitchLobbiesIfNeeded(controller, party, false);
        Party_AwakeTail_NotRetail(party, controller);
    }

    // The common tail of Party_Awake (host and client of a remote host): the lobby / party presence, the lobby flags, the update of the UI
    // system, the host's packet times and the veto / ready state.
    static void Party_AwakeTail_NotRetail(uint party, int controller)
    {
        if (PartyId(party) == 0)
        {
            Live_SetLobbyPresence(controller);
            byte flags = M.U8(party + 0x9620);
            if (flags != ((flags & 0x23) | 0x20))
                M.W8(party + 0x9620, (byte)((flags & 3) | 0x20));
            if (DvarBool("party_forceMigrateAfterRound"u8))
                M.W8(party + 0x955a, 1);
            if (M.U8(party + 0x955b) != 0)
            {
                M.W8(party + 0x955b, 0);
                if (Live_IsOnlineModeEnabled())
                    PartyMigrate_RequestFindBestHost_NotRetail();       // 0054b7f0: a documented no-op until O8 (Party.Go.cs)
            }
            LUI_CoD_SystemNeedsUpdate(controller, 1);
        }
        else
        {
            if (!(M.I32(g_lobbyData + 0x9590) == 1 && M.I32(g_lobbyData + 0x958c) != 0))
                Live_SetPartyPresence(controller);
            SetBool("party_isPreviousMapVoted"u8, false);
            LUI_CoD_SystemNeedsUpdate(controller, 0);
        }
        M.W32(party + 0x9494, Now());
        M.W32(party + 0x9490, Now());
        M.W32(party + 0x9594, 0);
        M.W8(party + 0x9599, 0);
    }

    // t6mp 00663990 (descriptive): true unless a "LiveFileShareWriteFile" task of the upload controller (031a5370) is in
    // progress (004a72e0) and the upload stream (03225388 / 03225380 / 03225384) has data pending. The file share is
    // Demonware: no such task offline.
    static bool LiveFileShare_WriteIdle_desc() => true;

    // t6mp 0057f4f0: PartyHost_SyncVoiceDataForAllPlayers(party): a running party in party: each member with status 2
    // (connecting) unregistered from the session and the presence session (006181a0 / 00472bc0).
    static void PartyHost_SyncVoiceDataForAllPlayers(uint party)
    {
        if (M.I32(party + 0x9590) == 0 || M.I32(party + 0x958c) == 0)
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            byte status = M.U8(Member(party, i));
            if (status == 0 || status >= 3 || status == 1)
                continue;
            if (Session_IsUserRegistered(M.U32(party), i))
                Session_UnregisterRemotePlayer(M.U32(party), i);
            uint presence = M.U32(party + 4);
            if (presence != 0 && Session_IsUserRegistered(presence, i))
                Session_UnregisterRemotePlayer(presence, i);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00556f80: PartyClient_SwitchLobbiesIfNeeded(controller, party, resetDvars). The primary controller only.
    // Not dedicated: profile setting 0x34 = 0 (004ecd20). A game lobby: session mode 0 -> menu 0xb
    // "default_splitscreen.cfg"; 1 -> 0x14 "default_systemlink.cfg"; game mode 5 -> 0x15 (default_private.cfg,
    // default_xboxlive.cfg); 1 -> 0x12 (the same); 3 -> 0x11 (xboxlive, flag); 6 -> 0x13 (flag); else 0x10 (flag). A
    // party: game mode 3 -> 0xe; 6 -> 0xf; a game mode set or not online: game mode 1 -> 0x12; no game mode -> none;
    // session mode 0 -> none; game mode 0 -> 0xd; else 2. The switch: 007efb40.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_SwitchLobbiesIfNeeded(int controller, uint party, bool resetDvars)
    {
        if (controller != LuiCodSeam.Com_ControllerIndexes_GetPrimary())
            return;
        if (DvarInt("dedicated"u8) == 0)
            E.GamerProfile.GamerProfile_SetInt_desc(0x34, controller, 0);
        if (PartyId(party) == 0)
        {
            if (SessionModeIsMode(0))
                PartyClient_SwitchToLobby_desc(controller, 0xb, resetDvars, false, "default_splitscreen.cfg"u8, default);
            else if (SessionModeIsMode(1))
                PartyClient_SwitchToLobby_desc(controller, 0x14, resetDvars, false, "default_systemlink.cfg"u8, default);
            else if (GameModeIsMode(5))
                PartyClient_SwitchToLobby_desc(controller, 0x15, resetDvars, false, "default_xboxlive.cfg"u8, "default_private.cfg"u8);
            else if (GameModeIsMode(1))
                PartyClient_SwitchToLobby_desc(controller, 0x12, resetDvars, false, "default_xboxlive.cfg"u8, "default_private.cfg"u8);
            else if (GameModeIsMode(3))
                PartyClient_SwitchToLobby_desc(controller, 0x11, resetDvars, true, "default_xboxlive.cfg"u8, default);
            else if (GameModeIsMode(6))
                PartyClient_SwitchToLobby_desc(controller, 0x13, resetDvars, true, "default_xboxlive.cfg"u8, default);
            else
                PartyClient_SwitchToLobby_desc(controller, 0x10, resetDvars, true, "default_xboxlive.cfg"u8, default);
            return;
        }
        if (GameModeIsMode(3))
        {
            PartyClient_SwitchToLobby_desc(controller, 0xe, resetDvars, false, "default_xboxlive.cfg"u8, default);
            return;
        }
        if (GameModeIsMode(6))
        {
            PartyClient_SwitchToLobby_desc(controller, 0xf, resetDvars, false, "default_xboxlive.cfg"u8, default);
            return;
        }
        // RECOVERY FIX (recomp lui_cod_party_awake_mp.cpp, dump 00560af0-00560d5d disassembled, 2026-12-04): 006bde40 is "sGameModeState != 0"
        // (a game mode IS set); both tests had been read inverted, so a member whose host started matchmaking (Public Match, game mode 0)
        // returned without switching to the matchmaking lobby (menu 0xd).
        int menu = 2;
        if (GameModeIsSet_desc() || !SessionModeIsMode(2))
        {
            if (GameModeIsMode(1))
            {
                PartyClient_SwitchToLobby_desc(controller, 0x12, resetDvars, false, "default_xboxlive.cfg"u8, "default_private.cfg"u8);
                return;
            }
            if (!GameModeIsSet_desc())
                return;
            if (SessionModeIsMode(0))
                return;
            if (GameModeIsMode(0))
                menu = 0xd;
        }
        PartyClient_SwitchToLobby_desc(controller, menu, resetDvars, false, "default_xboxlive.cfg"u8, default);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007efb40 (descriptive PartyClient_SwitchToLobby_desc(menu, resetDvars, flag, cfg); EAX = the private cfg,
    // ESI = the controller). resetDvars: 006c5180(1), "exec <cfg>" and "exec <private cfg>" (Cbuf_ExecuteBuffer
    // 004e78c0), with the flag the playlist entry's rules (004b83a0), 006c5180(0). Then while clientUIActives[0]'s
    // connectionState < 4 and no demo plays (00510790): UI_SetActiveMenu(lcn, menu) when the current menu type
    // (00589ba0) differs or the dvars were reset.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_SwitchToLobby_desc(int controller, int menu, bool resetDvars, bool flag, ReadOnlySpan<byte> cfg,
                                               ReadOnlySpan<byte> privateCfg)
    {
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (resetDvars)
        {
            // RECOVERY FIX (recomp 68abd3b, dump 00560920; t6mp 007efb51): the dvar reset arm. s_canSetConfigDvars = 1 (006c5180(1) [dump 007562a0]); "exec <cfg>" and, when given,
            // "exec <private cfg>" (Cbuf_ExecuteBufferInternal on the controller's local client; 006bc540); `flag` (runRules): Playlist_RunRules(controller,
            // g_lobbyData.lastEntries[g_lobbyData.currentEntry]) (004b83a0 [dump 007130e0]; an entry of 0xff does nothing); s_canSetConfigDvars = 0 (006c5180(0)).
            var dvars = D;
            dvars.s_canSetConfigDvars = true;
            E.Cmd.Cbuf_ExecuteBuffer(lcn, controller, Encoding.Latin1.GetBytes("exec " + ArgText(cfg)));
            if (!privateCfg.IsEmpty)
                E.Cmd.Cbuf_ExecuteBuffer(lcn, controller, Encoding.Latin1.GetBytes("exec " + ArgText(privateCfg)));
            if (flag)
            {
                int entry = Playlist_CurrentLobbyEntry_desc();
                if (entry != 0xff)
                    Playlist_RunRules(controller, entry);
            }
            dvars.s_canSetConfigDvars = false;
        }
        if (RenderHostConnectionState() >= 4 || E.demoPlaying)
            return;
        if (E.currentMenuType != menu || resetDvars)
            Client.UI_SetActiveMenu(lcn, menu);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0066caf0: CL_Live_StartPartyHost(controller, silentFail) (the client's; the dedicated server's 004dc550 is
    // another body). Party_Sleep(&g_lobbyData); the QoS probes cancelled (006d3fc0); Session_CleanUpSearches;
    // Party_StopParty(&g_lobbyData, 0); the party session's tasks waited on (00517f90(02f5dfc8)) and its remote
    // talkers cleared (004ed7b0); Party_Awake(&g_lobbyData, controller); the presence session deleted (00654590
    // (02f5e760)); the party prober reset (00708410 -> 0058ca70(*00d4a5f8)); flags = Party_GetLobbySessionFlags
    // (00587ae0) with bit 3 cleared; Live_SetLobbyPresence; outside session modes 1 / 0 the privacy bits (006efb70 with
    // setting 0x22); 005338d0(&g_partyData) into 0042e800 (the PC guest stub, no effect); the lobby's map packs
    // (004e2990 -> 004a2ae0); PartyHost_StartParty(&g_lobbyData, controller, flags, private = 00968300() (0),
    // public = party_maxplayers (004ff080) - 0, silentFail).
    // ---------------------------------------------------------------------------------------------------------------
    public static void CL_Live_StartPartyHost(int controller, bool silentFail)
    {
        Party_Sleep(g_lobbyData);
        Party_CancelQoSProbes_desc(controller);
        Session_CleanUpSearches();
        Party_StopParty(g_lobbyData, false);
        Session_WaitOnSessionTasks(g_partySession, Now());
        Voice_ClearRemoteTalkers(g_partySession);
        Party_Awake(g_lobbyData, controller);
        Session_DeleteSession(g_partyPresenceSession);
        PartyProber_Reset_desc(s_partyProber);
        int flags = Party_GetLobbySessionFlags(controller);
        Live_SetLobbyPresence(controller);
        flags &= unchecked((int)0xfffffff7);
        if (!SessionModeIsMode(1) && !SessionModeIsMode(0))
            flags = Party_ApplyPrivacyToSessionFlags_desc(flags, (uint)E.GamerProfile.GamerProfile_GetInt(0x22, controller));
        // O6 (Party.Matchmaking.cs): an online public match (Find Match) first searches for a lobby to join; a miss hosts the lobby (the same host arm).
        if (PartyMatch_ShouldSearch())
        {
            PartyMatch_StartSearch(controller, flags, silentFail);
            return;
        }
        CL_Live_StartPartyHost_Host(controller, flags, silentFail);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // "xstartparty" (registered under t6mp 00627710, the address the trap named; the recomp's reconstruction CL_Live_StartParty_f, installed 005425d0, is
    // I:\github\BlackOps2\Game\Client\src\PC\cl_party_pc\cl_party_matchmaking.cpp:357): party_mapname / party_gametype from the display names of ui_mapname / ui_gametype, the
    // lobby party stopped and woken (Party_StopParty, sessions / QoS probes / searches cleaned, Party_Awake), then the public search starts (search mode 2 in session mode 6,
    // else 1; CL_MatchmakingProgress_SetLobbyMerge(false)). The Zombies front end runs it once a start location's playlist is chosen. NOT RETAIL: the port folds the search
    // start and the host-after-a-miss arm into CL_Live_StartPartyHost (the same prefix: Party_Sleep, QoS probes, searches, Party_StopParty, Party_Awake, prober reset; then
    // PartyMatch_StartSearch when a search applies, else the host arm), so the command is that call after the display names.
    // ---------------------------------------------------------------------------------------------------------------
    static void CL_Live_StartParty_desc(int controller)
    {
        Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
        Party_SetGametypeName_desc(Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        CL_Live_StartPartyHost(controller, false);
    }


    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00587ae0: Party_GetLobbySessionFlags(controller): 0x21 in session mode 0 or 1, else 0x2f; game mode 5 ->
    // | 0x700; game mode 3 -> | 0x400, and | 0x300 when the playlist's max party size (0042bc40(controller, 0047d2a0()))
    // is below 2 (Demonware playlists: a trap); game mode 6 -> | 0x300.
    // ---------------------------------------------------------------------------------------------------------------
    static int Party_GetLobbySessionFlags(int controller)
    {
        _ = controller;
        int flags = SessionModeIsMode(0) || SessionModeIsMode(1) ? 0x21 : 0x2f;
        if (GameModeIsMode(5))
            return flags | 0x700;
        if (GameModeIsMode(3))
            return flags | 0x400 | (LuiCodPlaylists.Ui() is { Playlists.HavePlaylists: true } ui && ui.CurrentMaxPartySize >= 2 ? 0 : 0x300);   // recomp 004f1500 [recomp]
        if (GameModeIsMode(6))
            flags |= 0x300;
        return flags;
    }

    // t6mp 006efb70 (descriptive): the party-privacy setting folded into the session flags: 0 -> & ~0x340, 1 -> & ~0x300
    // | 0x40, 2 -> & ~0x140 | 0x200, 3 -> & ~0x40 | 0x300, other -> unchanged.
    static int Party_ApplyPrivacyToSessionFlags_desc(int flags, uint privacy) => privacy switch
    {
        0 => flags & unchecked((int)0xfffffcbf),
        1 => (flags & unchecked((int)0xfffffcff)) | 0x40,
        2 => (flags & unchecked((int)0xfffffebf)) | 0x200,
        3 => (flags & unchecked((int)0xffffffbf)) | 0x300,
        _ => flags,
    };

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004e2990 (descriptive Content_GetKnownMapPackFlags_desc): 2, plus the pack of every knownContentPackData
    // record 1..10 (00d52dd0, 0x90 each: pack +0x84, mask +0x88; static .data, nothing writes the masks) whose mask has
    // bit 1 and not bit 2: records 1 (4), 3 (0x10), 4 (0x20), 5 (0x40), 6 (0x80), 7 (0x100), 10 (0x400).
    // ---------------------------------------------------------------------------------------------------------------
    internal static readonly (int Pack, int Mask)[] s_knownContentPackData =
    [
        (0x2, 0x3), (0x4, 0x2), (0x8, 0x6), (0x10, 0x2), (0x20, 0x2), (0x40, 0x2), (0x80, 0x2), (0x100, 0x2),
        (0x1000, 0x8), (0x8000, 0x8), (0x400, 0x2),
    ];

    static int Content_GetKnownMapPackFlags_desc()
    {
        int flags = 2;
        for (int i = 1; i < 11; ++i)
        {
            var (pack, mask) = s_knownContentPackData[i];
            if ((mask & 4) == 0 && (mask & 2) != 0)
                flags |= pack;
        }
        return flags;
    }

    // t6mp 004a2ae0 (descriptive): party mapPackFlags (+0x95d0) = flags; using_original (012a6a44) = (flags & 2) > 0;
    // party_mappacks (012a6a0c) = the display string of the packs (00598500).
    static void Party_SetMapPackFlags_desc(uint party, int flags)
    {
        M.W32(party + 0x95d0, flags);
        SetBool("using_original"u8, (flags & 2) > 0);
        SetString("party_mappacks"u8, Party_MapPacksString_desc(M.I32(party + 0x95d0)));
    }

    // t6mp 00598500: the map packs' name: the entry of the table 00d53400 (0x84 each: name[0x80], flags +0x80; 33
    // entries) whose flags equal them, else "Unknown MapPackFlags".
    static readonly (string Name, int Flags)[] s_mapPackNames =
    [
        ("original", 0x2), ("original+dlc0", 0x6), ("original+dlc0+dlc1", 0x16), ("original+dlc0+dlc2", 0x26),
        ("original+dlc0+dlc3", 0x46), ("original+dlc0+dlc4", 0x86), ("original+dlc0+dlc5", 0x106),
        ("original+dlc0+dlc1+dlc2", 0x36), ("original+dlc0+dlc1+dlc3", 0x56), ("original+dlc0+dlc1+dlc4", 0x96),
        ("original+dlc0+dlc1+dlc5", 0x116), ("original+dlc0+dlc2+dlc3", 0x66), ("original+dlc0+dlc2+dlc4", 0xa6),
        ("original+dlc0+dlc2+dlc5", 0x126), ("original+dlc0+dlc3+dlc4", 0xc6), ("original+dlc0+dlc3+dlc5", 0x146),
        ("original+dlc0+dlc4+dlc5", 0x186), ("original+dlc0+dlc1+dlc2+dlc3", 0x76), ("original+dlc0+dlc1+dlc2+dlc4", 0xb6),
        ("original+dlc0+dlc1+dlc2+dlc5", 0x136), ("original+dlc0+dlc1+dlc3+dlc4", 0xd6),
        ("original+dlc0+dlc1+dlc3+dlc5", 0x156), ("original+dlc0+dlc1+dlc4+dlc5", 0x196),
        ("original+dlc0+dlc2+dlc3+dlc4", 0xe6), ("original+dlc0+dlc2+dlc3+dlc5", 0x166),
        ("original+dlc0+dlc2+dlc4+dlc5", 0x1a6), ("original+dlc0+dlc3+dlc4+dlc5", 0x1c6),
        ("original+dlc0+dlc1+dlc2+dlc3+dlc4", 0xf6), ("original+dlc0+dlc1+dlc2+dlc3+dlc5", 0x176),
        ("original+dlc0+dlc1+dlc2+dlc4+dlc5", 0x1b6), ("original+dlc0+dlc1+dlc3+dlc4+dlc5", 0x1d6),
        ("original+dlc0+dlc2+dlc3+dlc4+dlc5", 0x1e6), ("original+dlc0+dlc1+dlc2+dlc3+dlc4+dlc5", 0x1f6),
    ];

    static byte[] Party_MapPacksString_desc(int flags)
    {
        foreach (var (name, packFlags) in s_mapPackNames)
        {
            if (packFlags == flags)
                return System.Text.Encoding.Latin1.GetBytes(name);
        }
        return "Unknown MapPackFlags"u8.ToArray();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0058ca70: PartyProber_Reset (00708410's tail call with the prober pointer 00d4a5f8): a prober with a
    // controller (+0x1dbc != -1) cancels its QoS probes (006d3fc0); the hosts (0x1db0) cleared, hostCount (+0x1db0) = 0,
    // state (+0x1db8) = 0 (idle), echoHost (+0x1df8, 0x98) cleared, nextSearchTime (+0x1f4c) = 0.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyProber_Reset_desc(uint prober)
    {
        PartyMatch_Reset_NotRetail();       // O6: a search of ours is cancelled with the prober (PartyProber_Clear 0050cf90 clears the hosts)
        int controller = M.I32(prober + 0x1dbc);
        if (controller != -1)
            Party_CancelQoSProbes_desc(controller);
        MemZero(prober, 0x1db0);
        M.W32(prober + 0x1db0, 0);
        if (M.I32(prober + 0x1db8) != 0)
            M.W32(prober + 0x1db8, 0);
        MemZero(prober + 0x1df8, 0x98);
        M.W32(prober + 0x1f4c, 0);
    }

    /// <summary>t6mp 0063fd20: the prober's (*00d4a5f8) mode (+0x1db4).</summary>
    public static int PartyProber_GetMode_desc() => M.I32(s_partyProber + 0x1db4);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b87c0: the prober's status for a party id (prober, partyId): when the prober's partyId (+0x1dc0) is 2, the
    // asked id is 2, or they are equal, the state (+0x1db8) maps through the table at 004b8838 (0 and 0xc -> 1, 8 -> 4,
    // 0xf -> 3, 0x10 -> 5, every other state up to 0x10 -> 2, above 0x10 -> 0); otherwise (state == 0).
    // ---------------------------------------------------------------------------------------------------------------
    public static int PartyProber_GetStatus_desc(int partyId)
    {
        uint prober = s_partyProber;
        int proberPartyId = M.I32(prober + 0x1dc0);
        int state = M.I32(prober + 0x1db8);
        if (proberPartyId != 2 && partyId != 2 && proberPartyId != partyId)
            return state == 0 ? 1 : 0;
        return (uint)state > 0x10 ? 0 : state switch
        {
            0 or 0xc => 1,
            8 => 4,
            0xf => 3,
            0x10 => 5,
            _ => 2,
        };
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0060a700: PartyProber_StartNewlobby(controller, hostInfo, challenge, hostNum) over the prober (00d4a5f8):
    // reset (0058ca70); mode (+0x1db4) = 4 (PROBER_NEWLOBBY), +0x1f5c = 0, controller (+0x1dbc), retryCount (+0x1dcc) =
    // 0; the map packs (+0x1dd0): online in game mode 0 / 6 the playlist's (0056ad30), else the full party's
    // (0051d950(&g_partyData): the AND of its members' packs, 2 when 0); requiredFlags (+0x1dd4) = 0; searchStartUTC
    // (+0x1dd8) = _time64(0) + the UTC offset (004fe350: 02fd9468); hostCount = 1; hosts[0] (+4) = hostInfo (0x3d) with
    // flags (+0) | 3; hostIndex (+0x1f2c) = 0; partyToNotify (+0x1dc4) = &g_partyData; partyId (+0x1dc0) = 0; the accept
    // info (+0x1f44 challenge, +0x1f48 hostNum, +0x1f28 now, +0x1edc / +0x1e94 (0x48 each) and +0x1f24 cleared);
    // state (+0x1db8) = 0xd (STATE_HOST_ACCEPT).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyProber_StartNewlobby(int controller, uint hostInfo, int challenge, int hostNum)
    {
        uint prober = s_partyProber;
        PartyProber_Reset_desc(prober);
        M.W32(prober + 0x1db4, 4);
        M.W32(prober + 0x1f5c, 0);
        M.W32(prober + 0x1dbc, controller);
        M.W32(prober + 0x1dcc, 0);
        int mapPacks;
        // 0056ad30 [recomp-unproven partyprober.cpp 0050d140]: online (session mode 4, not 8) in game mode 0 or 6 the playlist's desired packs, else the full party's.
        if (Live_IsOnlineModeEnabled() && (GameModeIsMode(0) || GameModeIsMode(6)))
            mapPacks = Live_CurrentDesiredLobbyMapPackFlags_desc(LuiCodPlaylists.Ui().Playlists.SelectedPlaylistId);
        else
            mapPacks = Party_FullPartyMapPackFlags_desc(g_partyData);
        M.W32(prober + 0x1dd0, mapPacks);
        M.W32(prober + 0x1dd4, 0);
        M.W32(prober + 0x1dd8, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + s_UTCOffset);
        M.W32(prober + 0x1db0, 1);
        MemCopy(prober + 4, hostInfo, 0x3d);
        M.W32(prober, M.U32(prober) | 3);
        M.W32(prober + 0x1f2c, 0);
        M.W32(prober + 0x1dc4, g_partyData);
        M.W32(prober + 0x1dc0, 0);
        M.W32(prober + 0x1f44, challenge);
        M.W32(prober + 0x1f48, hostNum);
        M.W32(prober + 0x1f28, Now());
        MemZero(prober + 0x1edc, 0x48);
        M.W32(prober + 0x1f24, 0);
        MemZero(prober + 0x1e94, 0x48);
        if (M.I32(prober + 0x1db8) != 0xd)
            M.W32(prober + 0x1db8, 0xd);
    }

    /// <summary>s_UTCOffset (02fd9468): the Demonware time offset; 0 until a Demonware time sync (offline).</summary>
    static readonly int s_UTCOffset = 0;

    // t6mp 0051d950: the AND of the availableMapPackFlags (+0xd8) of the party's members with status >= 3 (from
    // 00548990, the local content packs); 2 when the result is 0.
    internal static int Party_FullPartyMapPackFlags_desc(uint party)
    {
        int flags = Content_GetAvailableMapPackFlags_desc();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3)
                flags &= M.I32(member + 0xd8);
        }
        return flags == 0 ? 2 : flags;
    }

    // =================================================================================================================
    // Console commands
    // =================================================================================================================

    /// <summary>Registers the party's console commands at their retail registration points (the client command list
    /// 00693aa0: "xstartlocalprivateparty" 007076d0, "xstartpartyhost" 00593f20; Party_Init 0055d990:
    /// "party_statechanged" 007f07e0, "party_updateActiveMenu" 007f0810; Live_Init: "leaveAllParties" 00916400).</summary>
    public static void Party_RegisterCommands(LuiCodCmd cmd)
    {
        cmd.Cmd_AddCommand("xstartlocalprivateparty", 0x007076d0, _ => Party_StartLocalPrivateParty_desc(0));
        cmd.Cmd_AddCommand("xstartpartyhost", 0x00593f20, _ => CL_Live_StartPartyHost(0, false));
        cmd.Cmd_AddCommand("xstartparty", 0x00627710, _ => CL_Live_StartParty_desc(0));
        cmd.Cmd_AddCommand("xstopparty", 0x0051ad50, args => CL_Live_StopParty_desc(args, false));
        cmd.Cmd_AddCommand("xstopprivateparty", 0x006692c0, _ => CL_Live_StopPrivateParty_desc());
        cmd.Cmd_AddCommand("xsessionupdate", 0x007eb620, _ => CL_Live_SessionUpdate_desc());
        // t6mp 007eb520: "xupdatepartystate" (the client list, 00693dff): hosting the game lobby (0050ef60) ->
        // PartyHost_GamestateChanged(&g_lobbyData, "CL_Live_UpdatePartyState").
        cmd.Cmd_AddCommand("xupdatepartystate", 0x007eb520, _ =>
        {
            if (Party_AreWeHost(g_lobbyData))
                PartyHost_GamestateChanged(g_lobbyData);
        });
        cmd.Cmd_AddCommand("party_statechanged", 0x007f07e0, _ => PartyHost_GamestateChanged(g_partyData));
        cmd.Cmd_AddCommand("party_updateActiveMenu", 0x007f0810, _ => Party_UpdateActiveMenu_f());
        cmd.Cmd_AddCommand("party_switchlobbiesifneeded", 0x007f0790, _ => Party_SwitchLobbiesIfNeeded_f());
        cmd.Cmd_AddCommand("leaveAllParties", 0x00916400, _ => CL_Live_LeaveAllParties_desc(0));
        Party_RegisterPlaylistCommands(cmd);
        // The client command list's inlined registration (00693d97): "xstopallparties" 00547040.
        cmd.Cmd_AddCommand("xstopallparties", 0x00547040, CL_Live_StopAllParties);
        // The Live command list (0063c7db): "xsigninlive" 007e8010.
        cmd.Cmd_AddCommand("xsigninlive", 0x007e8010, CL_Live_SignInLive_f);
        // The front end's own connect kick (t6mp 004f7350; issued at boot). NOT RETAIL contents: LiveOnline.cs.
        cmd.Cmd_AddCommand("initiateDemonWareConnect", 0x004f7350, _ => Live_InitiateConnect_NotRetail());
        Party_RegisterPrivateCommands(cmd);       // O5: xstartprivateparty, xstoppartykeeptogether, the invite commands (Party.Private.cs)
    }

    // Paired clients: MP xstopparty 0051ad50 -> 0045fe10(0),
    // ZM 0069a030 -> 0061b840(0), mp/zm_party_command_audit.txt.
    // Preserve private-party wake, lobby sleep and UI counts; the voice re-registration
    // helpers (MP 00456140 / ZM 0048ec20) do nothing outside online session mode.
    static void CL_Live_StopParty_desc(LuiCodCmd cmd, bool keepPartyTogether)
    {
        // 00456140 (MP) / 0048ec20 (ZM): the voice re-registration of the private party's members, online only. NOT RETAIL: the port has no voice.
        PartyProber_Reset_desc(s_partyProber);
        Party_StopParty(g_lobbyData, keepPartyTogether);
        E.partyStopFlag0302f5d4_desc = false;
        Party_Awake(g_partyData, 0);
        Party_Sleep(g_lobbyData);
        if (Party_IsRunningInParty(g_partyData) && LuiCodSeam.Com_LocalClient_IsBeingUsed(0) &&
            Party_FindMemberByXUID(g_partyData, E.liveXuid) == -1)
        {
            // 006be3c0 [I, the recomp names CL_Live_AddAllLocalPlayersToParty]: the local player is put back into the private party it hosts.
            if (M.I32(g_partyData + 0x9584) != 0)
            {
                int slot = HostNum(g_partyData);
                if (M.U8(Member(g_partyData, slot)) > 2)
                {
                    slot = -1;
                    for (int i = 0; i < 0x12 && slot < 0; ++i)
                        if (M.U8(Member(g_partyData, i)) == 0) slot = i;
                }
                if (slot >= 0)
                    PartyHost_AddLocalPlayer(g_partyData, 0, slot);
            }
        }
        SetInt("party_maxlocalplayers"u8, DvarInt(GameModeIsMode(3) ?
            "party_maxlocalplayers_wagermatch"u8 : "party_maxlocalplayers_playermatch"u8));
        Party_SetPlayerCountDvar_desc(g_partyData);
        if (cmd.Cmd_Argc() > 1 && cmd.Cmd_Argv(1).Length != 0 && cmd.Cmd_Argv(1)[0] != 0)
        {
            SetString("partyend_reason"u8, cmd.Cmd_Argv(1));
            UI_OpenPopup_desc(0, "popup_xboxlive_partyended"u8);
        }
    }

    // MP 006692c0 / ZM 007026b0: stop the private party, clear the ended
    // latch, sleep it, then delete its presence session when one exists.
    static void CL_Live_StopPrivateParty_desc()
    {
        Party_StopParty(g_partyData, false);
        E.partyStopFlag0302f5d4_desc = false;
        Party_Sleep(g_partyData);
        uint presence = M.U32(g_partyData + 4);
        if (presence != 0)
            Session_DeleteSession(presence);
    }

    // MP 007eb620 / ZM 007eace0, paired session_command/slots audits.
    // PC's guest/slot-adjustment calls return zero, and the final platform session
    // modification call is empty. Do not invent an online session or rewrite slots.
    static void CL_Live_SessionUpdate_desc()
    {
        // 007eb620 online: the public session's update. NOT RETAIL (O3): the offline body below, then the session's modify (Session_Modify, server
        // 007da870 [S]) with the flags the privacy setting (profile 0x22, the 006efb70 fold) gives: attributes and visibility on the engine session.
        uint party = g_lobbyData;
        uint session = g_lobbySession;
        int maxPlayers = E.GamerProfile.GamerProfile_GetInt(0x4d, 0);
        if (GameModeIsMode(5))
            maxPlayers = DvarInt("party_maxplayers"u8);
        else if (SessionModeIsMode(4))
            maxPlayers = Math.Min(DvarInt("party_maxplayers"u8), 8);
        SetInt("party_maxplayers"u8, maxPlayers);
        // Session flags are passed through unchanged; 006ba2b0 / 005a7560
        // suppress slot comparisons for 0x400 sessions.
        int flags = M.I32(session + 0x58);
        bool changed = (flags & 0x400) == 0 &&
            (M.I32(session + 0x50) != 0 || M.I32(session + 0x54) != maxPlayers);
        if (changed && Party_IsRunning(party) && Party_AreWeHost(party))
        {
            int publicMembers = 0;
            for (int i = 0; i < 0x12; ++i)
            {
                uint member = Member(party, i);
                if (M.U8(member) <= 2 || M.U8(member + 0x24) != 0) continue;
                if (maxPlayers == 0)
                {
                    M.W8(member + 0x24, 1);
                    PartyHost_MemberInfoChanged(party, i);
                }
                else if (++publicMembers > maxPlayers)
                    throw new HksTrapException(0x00625820, "xsessionupdate: drop an excess member with @EXE_SERVERISFULL");
            }
        }
        Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
        Party_SetGametypeName_desc(Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        if (Live_IsOnlineModeEnabled())
        {
            int newFlags = flags;
            if (!SessionModeIsMode(1) && !SessionModeIsMode(0))
                newFlags = Party_ApplyPrivacyToSessionFlags_desc(flags, (uint)E.GamerProfile.GamerProfile_GetInt(0x22, 0));
            Session_Modify(0, session, newFlags, M.I32(session + 0x54), M.I32(session + 0x50));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00547040: CL_Live_StopAllParties ("xstopallparties"): Party_StopParty(&g_lobbyData, 0) (00657160); with
    // tu7_partyDoublePartyCloseFix (012a6994; Dvar_GetBool 00478710) Party_Awake(&g_partyData, 0) (005e8ce0);
    // Party_StopParty(&g_partyData, 0); Party_Sleep(&g_lobbyData) and Party_Sleep(&g_partyData) (00477b10); the byte
    // 0302f5d4 = 0; g_partyData's presence session (012b230c) deleted (00654590) when there is one. With an argument
    // (cmd_args argc[nesting] > 1, Sys_GetValue(4) 00635ef0) that is non-empty: partyend_reason (012a6a10) = argv[1]
    // (Dvar_SetString 0047f0a0) and the "popup_xboxlive_partyended" popup for controller 0 (00540880).
    // ---------------------------------------------------------------------------------------------------------------
    static void CL_Live_StopAllParties(LuiCodCmd cmd)
    {
        Party_StopParty(g_lobbyData, false);
        if (DvarBool("tu7_partyDoublePartyCloseFix"u8))
            Party_Awake(g_partyData, 0);
        Party_StopParty(g_partyData, false);
        Party_Sleep(g_lobbyData);
        Party_Sleep(g_partyData);
        E.partyStopFlag0302f5d4_desc = false;
        uint presence = M.U32(g_partyData + 4);
        if (presence != 0)
            Session_DeleteSession(presence);
        if (cmd.Cmd_Argc() > 1)
        {
            ReadOnlySpan<byte> reason = cmd.Cmd_Argv(1);
            if (reason.Length != 0 && reason[0] != 0)
            {
                SetString("partyend_reason"u8, reason);
                UI_OpenPopup_desc(0, "popup_xboxlive_partyended"u8);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00658850: Party_StartLocalPrivateParty(lcn, 0) ("xstartlocalprivateparty" 007076d0): a local client in use ->
    // 007e8030(controller, 0x21, 0x221, 0): nothing while LUI blocks input (006f8440: 0304f7e5) or the controller is not
    // signed in to a connected Demonware lobby (00672f20); past that gate the private party (Demonware).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_StartLocalPrivateParty_desc(int lcn)
    {
        if (lcn == -1 || !LuiCodSeam.Com_LocalClient_IsBeingUsed(lcn))
            return;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(lcn);
        if (E.inputBlocked != 0)
            return;
        if (!(E.liveSignInState == 2 && E.liveConnectionState == 10 && E.demonwareLobbyConnected))
            return;
        Party_StartPartyHost_desc(controller, 0x21, 0x221, 0);       // 007e8030 (Party.Private.cs)
    }

    // t6mp 007f0790 "party_switchlobbiesifneeded" (PartyClient_DisconnectFromHost runs it after "xstartprivateparty", dump 00567d50; the recomp's engine form is Party_SwitchLobbiesIfNeeded_f
    // 004f7430): the lobby when it is running and in party, else the private party when it is; the controller must be the primary local client's (controller 0). [I] The client body at
    // 007f0790 was not read: the port's body is the engine form's party choice followed by the client PartyClient_SwitchLobbiesIfNeeded (resetDvars 0), the call that form's log line names.
    static void Party_SwitchLobbiesIfNeeded_f()
    {
        uint party;
        if (Party_IsRunningInParty(g_lobbyData))
            party = g_lobbyData;
        else if (Party_IsRunningInParty(g_partyData))
            party = g_partyData;
        else
            return;
        int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        if (controller != 0)
            return;
        PartyClient_SwitchLobbiesIfNeeded(controller, party, false);
    }

    // t6mp 007f0810: "party_updateActiveMenu": no game mode -> currentMenuType = 2; else the running party we are in
    // (the lobby first, then the party) -> currentMenuType = 00591380(partyId == 0); none -> unchanged.
    static void Party_UpdateActiveMenu_f()
    {
        if (!GameModeIsSet_desc())
        {
            E.currentMenuType = 2;
            return;
        }
        uint party;
        if (Party_IsRunningInParty(g_lobbyData))
            party = g_lobbyData;
        else if (Party_IsRunningInParty(g_partyData))
            party = g_partyData;
        else
            return;
        E.currentMenuType = Party_GetMenuForGameMode_desc(PartyId(party) == 0);
    }

    // t6mp 00591380 (descriptive): by sGameModeState: bit 5 -> 0x15; bit 1 -> 0x12; bit 3 -> game lobby ? 0x11 : 0xe;
    // bit 6 -> game lobby ? 0x13 : 0xf; else game lobby ? 0x10 : 0xd.
    static int Party_GetMenuForGameMode_desc(bool gameLobby)
    {
        int mode = E.gameModeState;
        if ((mode & 0x20) != 0)
            return 0x15;
        if ((mode & 2) != 0)
            return 0x12;
        if ((mode & 8) != 0)
            return gameLobby ? 0x11 : 0xe;
        if ((mode & 0x40) != 0)
            return gameLobby ? 0x13 : 0xf;
        return gameLobby ? 0x10 : 0xd;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006d4fe0 ("leaveAllParties" 00916400 -> 006d4fe0(0)): the controller's local client is the primary one
    // (00404f00: lcn != -1 and 00d52b40 == lcn): Party_StopParty(&g_partyData, 0) and Party_StopParty(&g_lobbyData, 0).
    // Otherwise for each party the controller's local member (005307e0): a host removes it (0064a5e0) and raises
    // PartyHost_GamestateChanged, a client leaves (0053c2f0).
    // ---------------------------------------------------------------------------------------------------------------
    static void CL_Live_LeaveAllParties_desc(int controller)
    {
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (lcn != -1 && E.primaryLocalClient == lcn)
        {
            Party_StopParty(g_partyData, false);
            Party_StopParty(g_lobbyData, false);
            return;
        }
        throw new HksTrapException(0x006d5015, "leaveAllParties for a local client that is not the primary one");
    }
}
