using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's per-frame Live and party pumps, transcribed from the decrypted t6mp image (each banner names its
// disassembly; the reference's cl_live_frame.cpp / cl_party_frame.cpp, which call the dedicated engine's bodies, were
// read against it):
//
//   0047d1e0  CL_RunOncePerClientFrame's Live half: 006fa530 (the Live user pump) and 006a2cf0 (the Live frame)
//     006a2cf0  Live_Frame: the delayed Com_Error, the sessions' deferred deletes, the prober frame (0056b360),
//               Party_RunFrame (004b6c70) for g_lobbyData and g_partyData, the Demonware / Steam pumps (inert offline)
//       004b6c70  Party_RunFrame: the preloaded map's `map %s 1 %i`, the prober verdict (005afb00), the sleeping
//                 frame (006a8370), the host frame (006fcea0) and the sound events (006627e0)
//         006fcea0  the host frame: PartyHost_AutoStart (007f8070) -> PartyHost_PreMatch (006f7a10) ->
//                   PartyHost_StartMatch (006981c0) -> the sv map preload (007f4e50, LuiCodHost.MapLoad.cs)
//
// Demonware / Steam state the frames read is the IDwNetLayer's / the Live user record's: offline (sign-in state 1,
// no Demonware lobby) every such arm is gated off, and each arm that could run is a loud trap. The anti-tamper probes
// before the lobbyFlags stores (009a1690 / 009a1720 / 009a1740 / 009a1770 / 009a1790 / 0099b560) feed only the entropy
// state and are not transcribed (the port's convention, LuiCodFunctions.Lobby.cs).
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>CL_RunOncePerClientFrame's first-frame latch (t6mp 011c7d80).</summary>
    public bool clRanFirstClientFrame;

    /// <summary>The Live frame's "frame running" byte (t6mp 034389e0, set to 1 by every Live_Frame).</summary>
    public bool liveFrameRan;

    /// <summary>State the Live frame gates on whose writers are the Steam / Demonware code (none in the port).</summary>
    public bool richPresenceTimeSynced;            // 02fd9465: the Demonware time sync happened (0061a550)
    public bool dlcVerificationStarted;            // 0301e424: the Steam DLC verification ran (00922970 / 009229b0)
    public bool inviteJoinPending;                 // 02b6dcb1: a Steam invite being joined (the invite code sets it)
    public bool inviteCloseFriendsMenus;           // 02b6dcb5: close menu_friends / menu_players after an invite
    public bool joinTimeoutArmed;                  // 0304f7c8: the join-in-progress timeout (join code sets it)
    public int joinTimeoutTime;                    // 0304f7c4
    public bool uiSessionsProgressShown;           // 0294d500: the matchmaking progress UI is shown
    public int matchmakingTimerAccum;              // 0181431c: 00473430's accumulated milliseconds
    public bool voiceTalkingLatched;               // 02b479b0: the "anyone talking" latch
    public bool voiceTalkingSeen;                  // 02b479b1
    public bool keyboardTextRequestPending;        // 02f64b14: the pending on-screen keyboard text request
    public bool connectionPumpBusy;                // 03051e28 (the connection pump's state-10 latch)

    /// <summary>The match-record bookkeeping PartyHost_StartMatch / PartyHost_PreMatch fill (t6mp 02f07691 started,
    /// 02f0782c start time, 02f077e4 member count, 02f077e8 / 02f077ec the two live counters, 02f07828 the pre-match
    /// time). Their readers are the Demonware match recorder.</summary>
    public bool matchRecordStarted;
    public int matchRecordStartTime, matchRecordPlayerCount, matchRecordMatchTypeCounter, matchRecordOnlineCounter,
               matchRecordPreMatchTime;

    /// <summary>
    /// The host's cgame client info (cgArray-&gt;bgs.clientinfo[clientNum], t6mp cg_t +0x69a60, 0x808 each), read by the
    /// sleeping party frame (004c6a40 / 0068b400 / 005beb50 / 00628fe0 / 0047f110) only with connectionState &gt; 8. The
    /// cgame is the host's (as <see cref="LuiCodHost.CgHasSnapshot"/>): null, or a null answer, is infoValid 0.
    /// </summary>
    public Func<int, LuiCodCgClientInfo?>? CgClientInfo;
}

/// <summary>One cgame clientInfo_t as the party reads it: name (+0xc), rank (+0x60), +0x64, score.score (+0x94),
/// clanAbbrev (+0x80).</summary>
internal readonly record struct LuiCodCgClientInfo(byte[] Name, int Rank, int Prestige, int Score, byte[] ClanAbbrev);

internal static partial class LuiCodParty
{
    // =================================================================================================================
    // CL_RunOncePerClientFrame (the Live half)
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0047d1e0: CL_RunOncePerClientFrame(localClient, msec, seconds): controller = Com_LocalClient_GetControllerIndex
    // (00534d70); the first call only sets 011c7d80; afterwards the Live user pump 006fa530(0, msec) and the Live frame
    // 006a2cf0(controller, msec). The rest (IN_Frame 005917f0 unless cls.inputUpdatedPrevFrame, cls.realFrametime /
    // frametime / frametime_base / realtime, frame_msec over com_frameTime) is the host's input and client timing.
    // ---------------------------------------------------------------------------------------------------------------
    public static void CL_RunOncePerClientFrame_desc(int localClientNum, int msec)
    {
        var e = E;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (!e.clRanFirstClientFrame)
        {
            e.clRanFirstClientFrame = true;
            return;
        }
        Live_UserPumpFrame_desc(0, msec);
        Live_Frame_desc(controller, msec);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fa530: the Live user pump (controller, msec). live_service (0304f7c0) off or a controller other than 0:
    // nothing. used = (signInState ?: 1) != 0 (always true); 005f4330(0) (the connection pump); the controller's local
    // client is marked used when it is not (Com_LocalClient_IsBeingUsed 00598260 / Com_LocalClient_SetBeingUsed
    // 00548b80); lobby = 00672f20(0) (signed in to a Demonware lobby); 0043e970 (session bit 2) clear ->
    // Com_SessionMode_IsMode(1) (result unused); 0059e300(&g_lobbyData, 0) / (&g_partyData, 0) (behind
    // Live_IsSignedInToLive 0064eec0: false offline); 00535e70(0); without the lobby sign-in nothing more. The signed-in
    // arm (the stats / storage / groups / leagues / fileshare pumps) is Demonware: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_UserPumpFrame_desc(int controller, int msec)
    {
        _ = msec;
        if (!DvarBool("live_service"u8) || controller != 0)
            return;
        Live_ConnectionPump_desc(0);
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
        if (!LuiCodSeam.Com_LocalClient_IsBeingUsed(lcn))
            Client.Com_LocalClient_SetBeingUsed(lcn, true);
        _ = Live_IsSignedInToDemonwareLobby_desc(0);   // 00672f20 (the lobby sign-in gates the pumps below, which are stand-ins)
        if (LuiCodSeam.LUI_CoD_MPSeam_LiveIsSignedInToLive_desc(0))
        {
            Live_ReRegisterRemoteMembers_desc(g_lobbyData);   // 0059e300(&g_lobbyData, 0)
            Live_ReRegisterRemoteMembers_desc(g_partyData);   // 0059e300(&g_partyData, 0)
        }
        // 006fa5e2: the signed-in pumps (the stats / storage / groups / leagues / fileshare pumps, Demonware). NOT RETAIL: the
        // user's stats are the local profile and the Demonware services are not used, so there is nothing to pump.
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005f4330: the connection pump (controller). -1: nothing. The record's +4 byte (03050c64) clear and
    // connectionState 10: 03051e28 = 1 and 00924950 (the Demonware connected arm). Otherwise the state machine
    // 00534480 (Live_UserPump_desc) and, when the state changed to or from 10, 00924950 / 00561780 (Demonware); a
    // latched 03051e28 with the state not 10 -> 00561780; then the tail dwNetStart(connectionState == 10) (004956b0).
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_ConnectionPump_desc(int controller)
    {
        var e = E;
        int before = e.liveConnectionState;
        // NOT RETAIL contents of the Demonware arms: the connected wrapper 00924950 (t6zm 00921900) runs once on entering state 10 (the
        // signed-in producer, LiveOnline.cs) and maintains the connection while in it (the retail early branch, 005f4353: latch
        // 03051e28 = 1); the disconnect 00561780 runs when the state left 10 (005f43bf).
        if (before == 10)
        {
            e.connectionPumpBusy = true;
            Live_ConnectedArm_NotRetail();
        }
        else
        {
            Live_UserPump_desc(controller);
            if (e.liveConnectionState == 10)
            {
                e.connectionPumpBusy = true;   // 005f437c
                Live_ConnectedArm_NotRetail();
            }
        }
        int after = e.liveConnectionState;
        if (e.connectionPumpBusy && after != 10)
            Live_DisconnectArm_NotRetail();    // 005f43bf -> 00561780
        dwNetStart(after == 10);
        dwNetPump();   // NOT RETAIL placement: the net status settles (3 -> 4, 5 -> 6 "started online") with the connection pump, so the connectivity bit 0x20 follows the party channel
    }

    // t6mp 00672f20: signInState 2 (004c7c40), the Demonware lobby service (00056f690 / 0058ffa0) connected (status 2).
    static bool Live_IsSignedInToDemonwareLobby_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x00672f20, $"s_winUserData[{controller}]: PC has one Live user record");
        return E.liveSignInState == 2 && E.demonwareLobbyConnected;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006a2cf0: the Live frame (controller, msec). `dedicated` set, live_service off, or not the main thread
    // (006c0f10: the port runs on one thread): nothing. In order:
    //   active = 00535e70(controller) (clientUIActives[lcn].flags bit 5);
    //   034389e0 = 1; the bdNetImpl's DTLS association timeout vs dw_defaultDTLSAssociationTimeout (00546610 /
    //     00a4af50 / 00a508c0 / 00a508f0): only with a Demonware lobby connection;
    //   005bcaf0 the delayed Com_Error;
    //   0040f000 -> 0091b490 the sessions' deferred deletes (02f5aa70, 4 x 0x7a0): an entry is in use only after a
    //     created session was deleted while its tasks ran (Session_DeleteSession, whose created arm is a trap);
    //   00544a60 the rich-presence refresh, behind the Demonware time sync (006576a0: 02fd9465);
    //   00577920 the "controller removed while in game" pause, behind the connectivity bits (00614e30 -> 005834d0,
    //     whose required mask 0x51bee includes bit 2 = signInState 2): false offline;
    //   0059490 -> 005bb4f0: the DLC verification loader (00922b70, behind 0301e424) and the WAD step (00922db0,
    //     behind 0301e880 / 0301e438), both set only by the Steam DLC verification;
    //   0056b360 the prober frame; 004b6c70 Party_RunFrame(&g_lobbyData, ..) and (&g_partyData, ..);
    //   02b6dcb5 -> 0063dee0 (close the friends menus after an invite); the invite join (02b6dcb1) and its timeout
    //     (0304f7c8 -> 00923ac0): set by the Steam invite code only;
    //   00473430 the matchmaking info's periodic update (g_matchmakingInfo +0x174 enabled, +0x170 dirty; 3 s / 180 s;
    //     0056d3f0 the modify task);
    //   0062af70 the voice "anyone talking" latch (02b479b1 -> 00645040, else 02b479b0 = 1);
    //   not active: 00666530 the pending keyboard text request (02f64b14);
    //   signInState 2: the Demonware session pumps (005724a0, 0051f810, 00497be0 ...): a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_Frame_desc(int controller, int msec)
    {
        var e = E;
        if (DvarInt("dedicated"u8) != 0 || !DvarBool("live_service"u8))
            return;
        bool active = ((e.clientUIActiveFlags >> 5) & 1) != 0;
        e.liveFrameRan = true;
        // 006a2d65: the bdNetImpl DTLS association timeout vs dw_defaultDTLSAssociationTimeout (00546610 / 00a4af50 / 00a508c0 /
        // 00a508f0), only with a Demonware lobby connection. NOT RETAIL: the engine's connection has no DTLS association of its own.
        Live_RunDelayedComError_desc();
        Session_DeferredDeletes_desc();
        if (E.richPresenceTimeSynced)
            throw new HksTrapException(0x00544a69, "Live_Frame: the rich-presence refresh after a Demonware time sync");
        // 00577920: the "controller removed while in game" pause behind the connectivity bits (00614e30 -> 005834d0, required mask
        // 0x51bee, bit 2 = signInState 2). NOT RETAIL: signed in, the bits hold while the connection state is 10 (a lost connection
        // leaves state 10 and the sign-in state drops, Live_DisconnectArm_NotRetail), so the pause never applies.
        if (e.dlcVerificationStarted)
            throw new HksTrapException(0x00922b70, "Live_Frame: the Steam DLC verification loader");
        PartyProber_Frame_desc(s_partyProber, controller);
        Party_RunFrame(g_lobbyData, controller, msec);
        Party_RunFrame(g_partyData, controller, msec);
        if (e.inviteCloseFriendsMenus)
            throw new HksTrapException(0x0063dee0, "Live_Frame: closing the friends menus after an invite");
        if (e.inviteJoinPending)
            throw new HksTrapException(0x006a2e89, "Live_Frame: joining a Steam invite");
        if (e.joinTimeoutArmed && e.joinTimeoutTime < Now())
            throw new HksTrapException(0x00923ac0, "Live_Frame: the join-in-progress timeout");
        if (Live_MatchmakingInfoTimer_desc(msec, 0xbb8, 0x2bf20))
            Live_MatchmakingInfoUpdate_NotRetail();          // 0056d3f0: the modify task, NOT RETAIL on the engine's sessions (Party.EngineSession.cs)
        EngineSession_Frame_NotRetail();
        if (e.voiceTalkingSeen)
            throw new HksTrapException(0x00645040, "Live_Frame: the voice talking latch");
        if (!e.voiceTalkingLatched)
            e.voiceTalkingLatched = true;
        if (!active && e.keyboardTextRequestPending)
            throw new HksTrapException(0x00666530, "Live_Frame: the pending on-screen keyboard text request");
        // Dump 00873960 -> 00850480: the Demonware-connected arm publishes the rich presence every 5 s (Party.RichPresence.cs).
        if (controller == 0 && Live_IsSignedInToDemonwareLobby_desc(0))
            Live_PresenceFrame_desc(0);
        // 006a2fef (signInState 2): the Demonware session pumps (005724a0 the required-file / profile chain, 0051f810, 00497be0 ...).
        // NOT RETAIL: the profile is local and the sessions are the engine's (Pump runs in the client frame), nothing to pump.
    }

    // t6mp 00473430 (thiscall on g_matchmakingInfo, (msec, 3000, 180000)): nothing unless +0x174; the accumulator
    // (0181431c) += msec; at 180000 it wraps to 0 (true); at 3000 with +0x170 set it resets (true); else false.
    static bool Live_MatchmakingInfoTimer_desc(int msec, int minMs, int maxMs)
    {
        var e = E;
        uint info = e.matchmakingInfo;
        if (M.I32(info + 0x174) == 0)
            return false;
        bool result = false;
        e.matchmakingTimerAccum += msec;
        if ((uint)e.matchmakingTimerAccum >= (uint)maxMs)
        {
            e.matchmakingTimerAccum = 0;
            result = true;
        }
        if ((uint)e.matchmakingTimerAccum >= (uint)minMs && M.I32(info + 0x170) != 0)
        {
            e.matchmakingTimerAccum = 0;
            result = true;
        }
        return result;
    }

    // t6mp 0040f000 -> 0091b490: the sessions' deferred deletes (Party.Session.cs).
    static void Session_DeferredDeletes_desc() => Session_ProcessDeferredDeletes_desc();

    // =================================================================================================================
    // The prober frame
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0056b360: PartyProber_Frame(prober, controller): only the prober's controller (+0x1dbc). By state (+0x1db8,
    // table 0056b614): 0 and 0x10 -> UI_Sessions_Hide (006c5d80: a shown matchmaking progress gets the
    // "matchmaking_hideprogress" event); 1, 2, 8, 0xb, 0xc, 0xf and above 0x10 -> nothing; 0xd (STATE_HOST_ACCEPT) ->
    // 006176b0; 0xe -> mode (+0x1db4) 5: state 0xf; else 00580780 twice and, mode 4, state 0 (else 0xf); 3..7, 9, 0xa:
    // the search / QoS / join states against remote hosts (a loud trap).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyProber_Frame_desc(uint prober, int controller)
    {
        if (controller != M.I32(prober + 0x1dbc))
            return;
        // O6 (Party.Matchmaking.cs): the search / merge states of our own search (the retail 3..7 arms are the remote-host states, unreadable: [I] the recomp's system-link join extended).
        if (PartyMatch_ProberFrame(prober, controller))
            return;
        uint state = M.U32(prober + 0x1db8);
        switch (state)
        {
            case 0:
            case 0x10:
                UI_Sessions_Hide_desc();
                return;
            case 1: case 2: case 8: case 0xb: case 0xc: case 0xf:
                return;
            case 0xd:
                PartyProber_HostAccept_desc(prober);
                return;
            case 0xe:
                if (M.I32(prober + 0x1db4) == 5)
                {
                    M.W32(prober + 0x1db8, 0xf);
                    return;
                }
                PartyProber_NotifyMembers_desc(prober);
                PartyProber_NotifyMembers_desc(prober);
                PartyProber_SetState_desc(prober, M.I32(prober + 0x1db4) == 4 ? 0u : 0xfu);
                return;
            case 9:
                PartyProber_ClientAssociating_desc(prober);
                return;
            case 0xa:
                PartyProber_ClientHandshaking_desc(prober);
                return;
            default:
                if (state > 0x10)
                    return;
                throw new HksTrapException(0x0056b360, $"the party prober's search / join state {state} (remote hosts)");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0057b300 cases 9 / 0xa (dump 0057B520-0057B5CB; recomp cl_party_matchmaking.cpp:496-518): a party member told by its host's masterreq to
    // follow associates with the echo host (STATE_CLIENT_ASSOCIATING 9), then sends "echoreq <echoChallenge>" every 100 ms for up to 1000 ms
    // (STATE_CLIENT_HANDSHAKING 0xa) until PartyProber_HandleEchoReply 0050df10 moves it to STATE_CLIENT_CONNECTED (0xb). Failure: STATE_CLIENT_FAILED (0xc).
    // Only the masterreq handler (dump 0057a6a0, Party.ProberGroup.cs PartyProber_HandleMasterRequest_desc) enters state 9: a private party member following its leader into the leader's
    // found lobby (the group move). The engine session of that lobby is joined first (NOT RETAIL, PartyMatch_FollowAssociation).
    // ---------------------------------------------------------------------------------------------------------------
    const uint ProberEchoChallenge = 0x1df0, ProberHostAddr = 0x1f30, ProberPacketStartTime = 0x1f50, ProberPacketRecvTime = 0x1f54, ProberPacketSendTime = 0x1f58;

    static void PartyProber_ClientAssociating_desc(uint prober)
    {
        // dwGetConnectionTaskStatus(&hostAddr): TASK_COMPLETE -> echo request; TASK_ERROR -> client_failed; else keep waiting.
        // NOT RETAIL: an address of no user, or a connect that was never started, is the task error (retail's task table has no such entry).
        var datagram = PartyNet_Datagram();
        var association = T6PartyAssociation.Failed;
        if (PM.Follow != null)
            association = PartyMatch_FollowAssociation(datagram);        // NOT RETAIL: the lobby's engine session is joined, then the connection to its game host
        else if (datagram != null && datagram.TryUserOf(M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize), out var user))
            association = datagram.Association(user);
        if (association == T6PartyAssociation.Complete)
        {
            PartyProber_SendEchoRequest_desc(prober);
            M.W32(prober + ProberPacketSendTime, Now());
            M.W32(prober + ProberPacketStartTime, Now());
            PartyProber_SetState_desc(prober, 0xa);         // "client_connected"
        }
        else if (association is T6PartyAssociation.Failed or T6PartyAssociation.None)
        {
            PartyProber_SetState_desc(prober, 0xc);         // "client_failed"
        }
    }

    static void PartyProber_ClientHandshaking_desc(uint prober)
    {
        if (Now() - M.I32(prober + ProberPacketStartTime) < 1000)
        {
            if (Now() - M.I32(prober + ProberPacketSendTime) >= 100)
            {
                PartyProber_SendEchoRequest_desc(prober);
                M.W32(prober + ProberPacketSendTime, Now());
            }
            return;
        }
        LuiCodSeam.Print("Have not heard from echo host, moving on\n");
        PartyProber_SetState_desc(prober, 0xc);             // "client_timeout"
    }

    // t6mp 00579b80: NET_OutOfBandPrint(netID(controller), hostAddr, va("%iechoreq %i", 2, echoChallenge)), unless partyprober_chanceToFailSend drops it.
    static void PartyProber_SendEchoRequest_desc(uint prober)
    {
        if (DvarFloatOr("partyprober_chanceToFailSend", 0f) > (float)Random.Shared.NextDouble())
        {
            LuiCodSeam.Print("Simulating client echo packet drop\n");
            return;
        }
        var datagram = PartyNet_Datagram();
        if (datagram == null)
            return;
        string text = "2echoreq " + M.I32(prober + ProberEchoChallenge).ToString(System.Globalization.CultureInfo.InvariantCulture);
        byte[] framed;
        if (T6RetailWire.Enabled)
        {
            framed = T6PartyRetail.FramePrint(text);            // NET_OutOfBandPrint: no NUL
        }
        else
        {
            var msg = new T6PartyMsg();
            msg.WriteString(text);
            framed = msg.Bytes.ToArray();
        }
        datagram.Send(M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize), framed);
    }

    // t6mp 0050e5c0 / dump 0057ac70 PartyProber_HandlePacket: the packet counts when the controller is the prober's and the prober's party id is 2, the packet's is 2, or they are
    // equal. "echoreply" (a following member), "masterreq" (a following member) and "masterreply" (the leader) are the prober's; "partyaccept" / "partyJoinFailed" are the prober's
    // only while a GROUP search of ours hand-shakes with its host (Party.ProberGroup.cs; NOT RETAIL: the solo join folds the handshake into the lobby's, so the lobby handles them).
    // True = consumed.
    static bool PartyProber_HandlePacket_desc(string c, int controller, byte[] from, string[] argv, T6PartyMsg? msg = null)
    {
        uint prober = s_partyProber;
        if (c.Length < 2 || !M.IsMapped(prober, (int)PartyProberSize))
            return false;
        int digit = c[0] - '0';
        int proberParty = M.I32(prober + 0x1dc0);
        if (controller != M.I32(prober + 0x1dbc) || (proberParty != 2 && digit != 2 && proberParty != digit))
            return false;
        var name = c.AsSpan(1);
        bool handled;
        if (name.Equals("echoreply", StringComparison.OrdinalIgnoreCase))
        {
            PartyProber_HandleEchoReply_desc(prober, from, argv);
            handled = true;
        }
        else if (name.Equals("partyaccept", StringComparison.OrdinalIgnoreCase) && PM.Group != null)
            handled = PartyProber_HandlePartyAccept_desc(prober, digit, from, argv);
        else if (name.Equals("partyJoinFailed", StringComparison.OrdinalIgnoreCase) && PM.Group != null)
            handled = PartyProber_HandlePartyJoinFailed_desc(prober, from, argv);
        else if (name.Equals("masterreq", StringComparison.OrdinalIgnoreCase) && msg != null)
            handled = PartyProber_HandleMasterRequest_desc(prober, from, msg);
        else if (name.Equals("masterreply", StringComparison.OrdinalIgnoreCase) && msg != null)
            handled = PartyProber_HandleMasterReply_desc(prober, from, msg);
        else
            return false;
        if (!handled)
            return false;
        // 0050e75d: a packet from hostAddr stamps packetRecvTime.
        if (T6PartyDatagram.SameAddress(from, M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize)))
            M.W32(prober + ProberPacketRecvTime, Now());
        return true;
    }

    // t6mp 0050df10 PartyProber_HandleEchoReply(from): argv[1] = the challenge (atoi, "" -> 0).
    static void PartyProber_HandleEchoReply_desc(uint prober, byte[] from, string[] argv)
    {
        int challenge = PartyNet_Atoi(PartyNet_Arg(argv, 1));
        if (M.U32(prober + 0x1db8) != 0xa)
        {
            LuiCodSeam.Print($"Got echo reply {challenge} while not in STATE_CLIENT_HANDSHAKING, ignoring...\n");
            return;
        }
        if (!T6PartyDatagram.SameAddress(from, M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize)))
        {
            LuiCodSeam.Print($"Got echo reply {challenge} from unknown echo address, ignoring...\n");
            return;
        }
        int expected = M.I32(prober + ProberEchoChallenge);
        if (challenge != expected)
        {
            LuiCodSeam.Print($"Got echo response {challenge}, but was expecting {expected}, ignoring...\n");
            return;
        }
        PartyProber_SetState_desc(prober, 0xb);             // "echoresponse"
    }

    static void PartyProber_SetState_desc(uint prober, uint state)
    {
        if (M.U32(prober + 0x1db8) != state)
            M.W32(prober + 0x1db8, state);
    }

    // t6mp 006c5d80: a shown matchmaking progress (0294d500) is cleared and "matchmaking_hideprogress" sent on the root
    // of 0294d4cc's controller. The show side (the matchmaking search UI) never sets it in the port.
    static void UI_Sessions_Hide_desc()
    {
        if (E.uiSessionsProgressShown)
            throw new HksTrapException(0x006c5d89, "UI_Sessions_Hide: the matchmaking_hideprogress event");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006176b0: the prober's STATE_HOST_ACCEPT (prober). partyToNotify (+0x1dc4) NULL -> state 0xe. Within 100 ms
    // of +0x1f24: nothing. Otherwise every member i of partyToNotify that is not local (005b3b30: inParty and the
    // address type +0xa4 == 2) with status 3 is compared with the later non-local members (0056f110: the same
    // address) and their accept counters (prober +0x1e94 / +0x1edc per member) are merged; a member whose counters differ
    // is resent the accept (005240b0) -- all remote-member traffic, a loud trap. Then: a refused member -> state 6;
    // every member answered -> state 0xe, 00580780 and +0x1f28 = now. With only the local host no member is compared:
    // state 0xe.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyProber_HostAccept_desc(uint prober)
    {
        uint party = M.U32(prober + 0x1dc4);
        if (party == 0)
        {
            PartyProber_SetState_desc(prober, 0xe);
            return;
        }
        if (Now() - M.I32(prober + 0x1f24) < 0x64)
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            if (Party_MemberIsLocalInParty_desc(party, i))
                continue;
            if (M.U8(Member(party, i)) == 3 && !PartyMatch_NewLobbyReady())
                return;     // 0061771d [recomp-unproven]: the members are told (the lobby's engine session must exist first); NOT RETAIL: no accept counters (masterreply), they join on the message
        }
        PartyProber_SetState_desc(prober, 0xe);
        PartyProber_NotifyMembers_desc(prober);
        M.W32(prober + 0x1f28, Now());
    }

    // t6mp 005b3b30: the party is in party and member i's address type (+0xa4) is 2 (NA_LOOPBACK).
    static bool Party_MemberIsLocalInParty_desc(uint party, int i) =>
        M.I32(party + 0x958c) != 0 && M.I32(Member(party, i) + 0xa4) == 2;

    // t6mp 00580780: every non-local member (005b3b30) of partyToNotify with status >= 3 gets the prober's message
    // (005240b0): remote traffic, a loud trap.
    static void PartyProber_NotifyMembers_desc(uint prober)
    {
        uint party = M.U32(prober + 0x1dc4);
        if (party == 0)
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            if (!Party_MemberIsLocalInParty_desc(party, i) && M.U8(Member(party, i)) >= 3)
                PartyMatch_SendNewLobby(party, i);      // 005240b0: "%inewlobby %x" + the lobby (NOT RETAIL payload: the engine session)
        }
    }

    // =================================================================================================================
    // Party_RunFrame
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b6c70: Party_RunFrame(party, controller, msec). dw_party_active (0304f7d8) off: nothing. lcn =
    // Com_ControllerIndex_GetLocalClientNum(controller). Members with status 3 and an empty gamertag (+0x40) get their
    // clan tag and name from the cgame (0047f110 / 004c6a40): only remote members are anonymous (a loud trap). A game
    // lobby we host with hostData.preloadingMap (+0x9559) and the preload's zones loaded (0055ee50: g_loadingAssets
    // 012c6f1c == 0) clears the flag and issues Cbuf_AddText(lcn, va("map %s 1 %i\n", ui_mapname, 0)) (005bdf70). Then
    // 005afb00 (the prober's verdict and the join time-outs); the game lobby in a dedicated host's lobby (012b058c /
    // 012b04ac) -> 0049a760 (the server challenge, a trap); not active -> the sleeping frame 006a8370 and return; a
    // running livestream is stopped (007ef890 / 007ef940); PartyMigrate_IsEnabled (006d9cd0) -> PartyMigrate_Frame
    // (00659ed0, a trap); 005caaa0 -> 004a1ba0 (the merge search, online: a trap); hosting: unless a
    // createMigratedSession task runs (004710b0), the host frame 006fcea0; in party as a client: PartyClient_Frame
    // (006a78c0, a remote host: a trap); then the sound events 006627e0 (except after the reconnect gate 0x006b6e14).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_RunFrame(uint party, int controller, int msec)
    {
        _ = msec;
        if (!DvarBool("dw_party_active"u8))
            return;
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (party == g_lobbyData)
            PartyNet_Pump();       // O4a: the party datagrams of this frame (both parties' handlers)
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) == 3 && M.U8(member + 0x40) == 0)
                throw new HksTrapException(0x004b6cb0, "Party_RunFrame: an anonymous member's name from the cgame (a remote member)");
        }
        if (PartyId(party) == 0 && M.I32(party + 0x9584) != 0 && M.U8(party + 0x9559) != 0 && !Client.DB_LoadingAssets())
        {
            M.W8(party + 0x9559, 0);
            LuiCStr text = LuiCodSeam.va("map %s 1 %i\n"u8, HksPrintfArg.Str(Dvars.Dvar_GetString(Dv("ui_mapname"u8))), 0);
            LuiCodSeam.LUI_CoD_Seam_CbufAddText(lcn, text);
        }
        Party_ProberVerdict_desc(party, controller);
        if (M.I32(g_lobbyData + 0x958c) != 0 && M.U8(g_lobbyData + 0x94ac) != 0 && PartyId(party) == 0)
            throw new HksTrapException(0x0049a760, "Party_RunFrame: the dedicated host's challenge");
        if (M.I32(party + 0x9590) == 0)
        {
            Party_SleepingFrame_desc(party, controller);
            return;
        }
        if (Party_LivestreamActive_desc())
            throw new HksTrapException(0x007ef940, "Party_RunFrame: stopping a livestream");
        // NOT RETAIL (O8): host migration is disabled in the port (the host leaving ends the lobby), so PartyMigrate_Frame (00659ed0) has nothing to do; the O8 item replaces this.
        lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (Party_MergeSearchDue_desc(party, out var mergePlan))
            PartyMatch_StartMerge(party, controller, mergePlan);      // 0056e1a0 CL_PartyMatchmaking_MergeFrame (recomp cl_party_matchmaking.cpp:629): the merge search
        if (M.I32(party + 0x9584) != 0)
        {
            if (TaskManager2_CountTasksInProgress(0x00c8ab90) <= 0)
                PartyHost_Frame(party, controller, lcn);
            Party_PlaySoundEvents_desc(party);
            return;
        }
        if (M.I32(party + 0x958c) != 0 || M.I32(party + 0x9588) != 0)
            PartyClient_Frame(party, controller);        // O4b (t6mp 006a78c0): the host's liveness and the join resends
        Party_PlaySoundEvents_desc(party);
    }

    // t6mp 006d9cd0: PartyMigrate_IsEnabled(party): Live_IsOnlineModeEnabled, partyId != 1, !party_dedicatedOnly,
    // !partyMigrate_disabled.
    static bool PartyMigrate_IsEnabled_desc(uint party)
    {
        if (!Live_IsOnlineModeEnabled())
            return false;
        if (PartyId(party) == 1)
            return false;
        if (DvarBool("party_dedicatedOnly"u8))
            return false;
        return !DvarBool("partyMigrate_disabled"u8);
    }

    // t6mp 005caaa0: 0054b040, 005eb830 (a modifySession task) or !Live_IsOnlineModeEnabled -> false; `dedicated` ->
    // false; state 0x10 or within 5000 ms of +0x9560 -> false; else party_mergingEnabled. Offline the online test ends it.
    static bool Party_MergeSearchDue_desc(uint party, out T6MergePlan plan)
    {
        plan = default;
        if (!Live_IsOnlineModeEnabled())
            return false;
        // [recomp-unproven cl_party_frame.cpp, 005caaa0's predicate + 004a1ba0's private-party early-out]: only the GAME LOBBY (partyId 0) searches for a
        // merge; the private party (partyId 1) never does.
        if (PartyId(party) != 0)
            return false;
        // The lobby's predicate (005caaa0): no createHostSession / modifySession task, not dedicated, lobby state != 0x10, >= 5000 ms since mergeData
        // timeSinceLastJoin (+0x9560), party_mergingEnabled; then 004a1ba0's conditions [I] (Party.Matchmaking.cs PartyMatch_MergeDue, the recomp MergeFrame 0056e1a0). When due, Party_RunFrame starts the
        // merge search (PROBER_MERGE).
        return PartyMatch_MergeDue(party, out plan);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005afb00 (party, controller): r = 004b87c0(prober, partyId): 3 (prober state 0xf, a host found) -> the join
    // of the found party (0x7f1a90 / 005e8ce0 / 007f2be0); 4 (state 8) -> the join failure arm (005b75a0 ...); 5 (state
    // 0x10) -> the prober's error text; all remote joins (a loud trap). Then joiningAnotherParty (+0x9588): the
    // party_connectTimeout / 1000 ms resend checks against +0x9510 / +0x9514 (a trap: a remote join).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_ProberVerdict_desc(uint party, int controller)
    {
        _ = controller;
        int verdict = PartyProber_GetStatus_desc(PartyId(party));
        // O6: the verdicts of our own search (3 = ALL_IN, the join is complete; 4 = SEARCH_EXHAUSTED, host the lobby; 5 = ERROR, the find failed).
        if (verdict == 3 && PartyMatch_VerdictJoined(party))
            return;
        if (verdict == 4 && PartyMatch_VerdictExhausted(party))
            return;
        if (verdict == 5 && PartyMatch_VerdictError(party))
            return;
        if (verdict is 3 or 4 or 5)
            throw new HksTrapException(0x005afb00, $"Party_RunFrame: the prober's join verdict {verdict} (a prober state that is not a search of ours)");
        // 005afcfe: the join time-outs (party_connectTimeout / the 1 s resend of the join packet). O4b / O5: PartyClient_Frame (called by Party_RunFrame next) is
        // that body over the party channel; without the net layer (system link / offline) a join in progress is not possible.
        if (M.I32(party + 0x9588) != 0 && PartyNet_Datagram() == null)
            throw new HksTrapException(0x005afcfe, "Party_RunFrame: the join time-outs (joining another party)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006a8370: the sleeping party's frame (party, controller). Not in party: nothing. For each member: status 2 on
    // a hosting party -> the connected-client check (006fe690 / 00625820 PartyHost_RemovePlayer: a remote member, a
    // trap); a game-lobby member with status 3 -> name[0] = 0; 004c6a40(lcn, i, name, 0x20) (the cgame client info,
    // connectionState > 8 and infoValid) -> rank (+0xe4) = 0068b400, +0xe8 = 005beb50, score (+0x108) = 00628fe0; and
    // with both the member's gamertag and the name non-empty the clan tag (0047f110, 5) and the name (I_strncpyz 0x20).
    // Hosting in party: the session's QoS payload (005f4c60).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_SleepingFrame_desc(uint party, int controller)
    {
        if (M.I32(party + 0x958c) == 0)
            return;
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        _ = lcn;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            byte status = M.U8(member);
            if (status == 2 && M.I32(party + 0x9584) != 0)
            {
                // 006fe690 / 00625820: a member still connecting when the party went to sleep (the match started without it) is removed. NOT RETAIL (O7): the
                // retail test asks the server's client table whether it connected; the port's match server admits only the go's members, so it never did.
                PartyHost_RemovePlayer(party, i, false, "");
                continue;
            }
            if (PartyId(party) != 0 || status != 3)
                continue;
            LuiCodCgClientInfo? info = Client.ConnectionState > 8 ? E.CgClientInfo?.Invoke(i) : null;
            if (info is not { } ci)
                continue;
            M.W32(member + 0xe4, ci.Rank);
            M.W32(member + 0xe8, ci.Prestige);
            M.W32(member + 0x108, ci.Score);
            if (M.U8(member + 0x40) != 0 && ci.Name.Length != 0 && ci.Name[0] != 0)
            {
                MemStrncpyz(member + 0x8c, ci.ClanAbbrev, 5);
                MemStrncpyz(member + 0x40, ci.Name, 0x20);
            }
        }
        if (M.I32(party + 0x9584) != 0 && M.I32(party + 0x958c) != 0)
            Session_UpdateQoSPayload_desc(M.U32(party));
    }

    // t6mp 005f4c60: the session's QoS payload: under qosListenEnabled (+0x5c: a matchmaking session only) the payload
    // is rebuilt (005e81d0) and pushed to the bdQoSProbe (005206e0): Demonware, a trap.
    static void Session_UpdateQoSPayload_desc(uint session)
    {
        if (M.U8(session + 0x5c) != 0)
            Session_UpdateQoSPayload_NotRetail(session);     // 005f4c6b: the payload is the session's attributes (Party.EngineSession.cs)
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006627e0: the party's queued sound events (soundEvents +0xb2c8). In party: bit 8 -> "uin_timer"; bit 4 ->
    // "uin_lobby_refind", cleared, return; bit 1 -> "uin_lobby_join", cleared, return; bit 2 -> "uin_lobby_leave"
    // (007f09d0). Then soundEvents = 0. Each alias is played by 00535070 on the primary local client's UI entity
    // ((lcn & 3) << 17 | 0x80fff), the host's sound system (UI_PlaySound's seam).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_PlaySoundEvents_desc(uint party)
    {
        uint events = M.U32(party + 0xb2c8);
        if (M.I32(party + 0x958c) != 0)
        {
            if ((events & 8) != 0)
                Party_PlayLocalSound_desc("uin_timer"u8);
            if ((events & 4) != 0)
            {
                Party_PlayLocalSound_desc("uin_lobby_refind"u8);
                M.W32(party + 0xb2c8, 0);
                return;
            }
            if ((events & 1) != 0)
            {
                Party_PlayLocalSound_desc("uin_lobby_join"u8);
                M.W32(party + 0xb2c8, 0);
                return;
            }
            if ((events & 2) != 0)
                Party_PlayLocalSound_desc("uin_lobby_leave"u8);
        }
        M.W32(party + 0xb2c8, 0);
    }

    static void Party_PlayLocalSound_desc(ReadOnlySpan<byte> alias) =>
        LuiCodSeam.LUI_CoD_T1Seam_UIPlaySound(LuiCodSeam.Com_LocalClients_GetPrimary(), LuiCStr.Copy(alias));

    // =================================================================================================================
    // The host frame
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fcea0: the host frame (party, controller, lcn). In order:
    //   no members (0056b180) -> PartyHost_SetBeginTime(party, now) (00458b70);
    //   now <= gameStartTime (+0x9604): party_editingsettings -> gameStartTime = 0; else Party_UpdateLobbyStatusRequired
    //     (0049d170) -> PartyUI_UpdateStatus (0050ca70) and, with partyTimer < 6, soundEvents |= 8;
    //   lobbyFlags bit 0x10, enteringStartReadyState (+0x9598) and votePossible (+0x9558) == 1 ->
    //     PartyHost_EnterStartReadyState (005d82e0);
    //   PartyHost_UpdateLeague (0060ed30); the 18 006181a0(session, i) reads (no effect);
    //   PartyMigrate_IsEnabled -> PartyMigrate_HostFrame (00475c20, online);
    //   PartyHost_UpdatePlayerHiding (007f4b50); the member profiles to remote members (00489b60);
    //   PartyHost_TimeoutMembers (007f6870); PartyHost_SendDemoHeartbeats (007f5460);
    //   PartyHost_UpdateLocalClient(party, 0, Com_ControllerIndex_GetLocalClientNum(0)) (005248d0);
    //   a game lobby: state 0x20 in a public online session -> the intermission (a trap); state 0x40 -> the wager
    //     funds check (00678f10, a trap); else PartyHost_AutoStart (007f8070);
    //   g_partyData: the full party's map packs (0051d950) changed -> 004a2ae0 and GamestateChanged
    //     "MapPackFlagsChanged"; PartyHost_UpdateLeague_Private (006abea0);
    //   the session's QoS payload (005f4c60);
    //   the gametype settings' modified bit (006b3b20: s_currentGametypeSettings[8] & 1) ->
    //     LUI_CoD_SystemNeedsUpdate(primary controller, 3), GamestateChanged "GameTypeSettingsDirty", the bit cleared
    //     (006a34c0);
    //   not joining another party: PartyHost_SendHeartbeats (007f6ca0).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_Frame(uint party, int controller, int lcn)
    {
        if (Party_CountMembersEvenIfInactive(party) == 0)
            PartyHost_SetBeginTime_desc(party, Now());
        if (Now() <= M.I32(party + 0x9604))
        {
            if (DvarBool("party_editingsettings"u8))
            {
                M.W32(party + 0x9604, 0);
            }
            else if (Party_UpdateLobbyStatusRequired_desc(party))
            {
                int timer = M.I32(party + 0x9610);
                PartyUI_UpdateStatus(controller);
                if (timer < 6)
                    M.W32(party + 0xb2c8, M.U32(party + 0xb2c8) | 8);
            }
        }
        if ((M.U8(party + 0x9620) & 0x10) != 0 && M.U8(party + 0x9598) != 0 && M.U8(party + 0x9558) == 1)
            PartyHost_EnterStartReadyState_desc(party, controller, lcn);
        PartyHost_UpdateLeague_desc(party);
        // NOT RETAIL (O8): PartyMigrate_HostFrame (00475c20) is a no-op while host migration is disabled (the host's departure ends the lobby).
        PartyHost_UpdatePlayerHiding_desc(party);
        PartyHost_SendMemberProfiles_desc(party);
        PartyHost_TimeoutMembers_desc(party, controller);
        PartyHost_SendDemoHeartbeats_desc(party);
        PartyHost_UpdateLocalClient_desc(party, 0);
        if (PartyId(party) == 0)
        {
            byte state = (byte)(M.U8(party + 0x9620) & 0xfc);
            if (state == 0x20 && Live_IsOnlineModeEnabled())
                PartyHost_Intermission_desc(party, controller);        // 006fcfd2 [recomp-unproven 00509e80]: O6
            else if (state == 0x40)
                throw new HksTrapException(0x00678f10, "PartyHost_UpdateWagerCheckFundsState");
            else
                PartyHost_AutoStart(party, controller);
        }
        if (party == g_partyData)
        {
            int flags = Party_FullPartyMapPackFlags_desc(party);
            if (M.I32(party + 0x95d0) != flags)
            {
                Party_SetMapPackFlags_desc(party, flags);
                PartyHost_GamestateChanged(party);
            }
            if (GameModeIsMode(6) && M.U8(0x012bd654) == 0)
                throw new HksTrapException(0x006abea0, "PartyHost_UpdateLeague_Private (league play)");
        }
        Session_UpdateQoSPayload_desc(M.U32(party));
        var settings = E.GametypeSettings.s_currentGametypeSettings;
        if ((settings[8] & 1) != 0)
        {
            LUI_CoD_SystemNeedsUpdate(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), 3);
            PartyHost_GamestateChanged(party);
            settings[8] &= 0xfe;
        }
        if (M.I32(party + 0x9588) == 0)
            PartyHost_SendHeartbeats_desc(party);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005d82e0: PartyHost_EnterStartReadyState(party, controller, lcn): enteringStartReadyState = 0; vote =
    // PartyHost_TallyMapVote (0044e320); the previous playlist entry index ((currentEntry 012b22b4 - 1) & 7, 7 for 0).
    // vote 3 -> Cbuf_AddText(lcn, "xplaylistchoosegame\n") and Cbuf_Execute(lcn, controller) (005bdf70 / 0056d1b0);
    // vote 2 with that entry not 0xff -> "xplaylistchoosepreviousgame\n" the same way. A non-empty ui_mapname with votes
    // for the result (006d5390) and vote 1 / 2 in game mode 0 -> the VOTE_SUCCEEDED stat (007f6470: stats only).
    // GamestateChanged "EnterStartReadyState".
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_EnterStartReadyState_desc(uint party, int controller, int lcn)
    {
        M.W8(party + 0x9598, 0);
        int vote = PartyHost_TallyMapVote_desc(party);
        int current = M.I32(g_lobbyData + 0xb2b4);
        int previous = current == 0 ? 7 : (current - 1) & 7;
        if (vote == 3 || (vote == 2 && M.U8(party + 0xb2ac + (uint)previous) != 0xff))
        {
            ReadOnlySpan<byte> command = vote == 3 ? "xplaylistchoosegame\n"u8 : "xplaylistchoosepreviousgame\n"u8;
            LuiCodSeam.LUI_CoD_Seam_CbufAddText(lcn, LuiCStr.Copy(command));
            E.Cmd.Cbuf_Execute(lcn, controller);
        }
        ReadOnlySpan<byte> map = Dvars.Dvar_GetString(Dv("ui_mapname"u8));
        if (map.Length != 0 && Party_CountMapVotes_desc(party, vote) != 0 && (vote == 2 || vote == 1) && GameModeIsMode(0)
            && LiveStorage_DoWeHaveAllStats_desc(controller))
        {
            // 007f6486: the VOTE_SUCCEEDED stat (+1 in the stats buffer, uploaded to Demonware). NOT RETAIL: statistics only, the local profile keeps no vote record.
        }
        PartyHost_GamestateChanged(party);
    }

    // t6mp 0044e320: PartyHost_TallyMapVote(party): v3 / v2 / v1 = the votes for 3 / 2 / 1 (006d5390); votePossible
    // (+0x9558) = 2; v1 the largest (ties included) -> party_isPreviousMapVoted false (005d5fb0), 1; else v3 the largest ->
    // false, 3; else true, 2.
    static int PartyHost_TallyMapVote_desc(uint party)
    {
        int v3 = Party_CountMapVotes_desc(party, 3);
        int v2 = Party_CountMapVotes_desc(party, 2);
        int v1 = Party_CountMapVotes_desc(party, 1);
        int best = Math.Max(v1, Math.Max(v3, v2));
        M.W8(party + 0x9558, 2);
        int result = T6PlaylistUi.VoteWinner(v1, v2, v3);
        var dvar = D.Dvar_FindVar("party_isPreviousMapVoted"u8);
        bool value = result == 2;
        if (dvar != null && Dvars.Dvar_GetBool(dvar) != value)
            D.Dvar_SetBool(dvar, value);
        return result;
    }

    // t6mp 006d5390: the members with status >= 3 whose vote is `vote`: a Live user's xuid (005d0f40) votes the party's
    // own veto (+0x9594), any other member its vetoedMap (+0x10c).
    static int Party_CountMapVotes_desc(uint party, int vote)
    {
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3)
                continue;
            ulong xuid = M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;
            int value = xuid == E.liveXuid ? M.I32(party + 0x9594) : M.I32(member + 0x10c);
            if (value == vote)
                ++count;
        }
        return count;
    }

    // t6mp 00458b70: PartyHost_SetBeginTime(party, now): lobbyBeginTime (+0xb2c0) = now, gameStartTime = 0,
    // interEndTime (+0x960c) = now + 1000 * Party_MinLobbyTime (0054c850: 0 in league play, else party_minLobbyTime);
    // lobbyFlags state 0x20.
    static void PartyHost_SetBeginTime_desc(uint party, int now)
    {
        M.W32(party + 0xb2c0, now);
        M.W32(party + 0x9604, 0);
        int minLobby = GameModeIsMode(6) ? 0 : DvarInt("party_minLobbyTime"u8);
        M.W32(party + 0x960c, minLobby * 1000 + now);
        Party_SetLobbyState_desc(party, 0x20);
    }

    // The lobbyFlags state store every caller writes: flags != ((flags & keep) | state) -> (flags & 3) | state.
    static void Party_SetLobbyState_desc(uint party, byte state)
    {
        byte flags = M.U8(party + 0x9620);
        int keep = state switch { 0x20 => 0x23, 0x10 => 0x13, _ => 0x07 };
        if (flags != ((flags & keep) | state))
            M.W8(party + 0x9620, (byte)((flags & 3) | state));
    }

    // t6mp 0049d170: Party_UpdateLobbyStatusRequired(party): seconds left (interEndTime in state 0x20, else
    // gameStartTime, minus now, / 1000 truncated) differ from partyTimer (+0x9610) -> stored, true.
    static bool Party_UpdateLobbyStatusRequired_desc(uint party)
    {
        int now = Now();
        int end = (M.U8(party + 0x9620) & 0xfc) == 0x20 ? M.I32(party + 0x960c) : M.I32(party + 0x9604);
        int seconds = (end - now) / 1000;
        if (M.I32(party + 0x9610) == seconds)
            return false;
        M.W32(party + 0x9610, seconds);
        return true;
    }

    // t6mp 0060ed30: PartyHost_UpdateLeague(party): only a game lobby in league play (game mode 6): the members' league
    // data refresh (a trap).
    static void PartyHost_UpdateLeague_desc(uint party)
    {
        if (PartyId(party) == 0 && GameModeIsMode(6))
            throw new HksTrapException(0x0060ed47, "PartyHost_UpdateLeague (league play)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f4b50 [ESI = party]: PartyHost_UpdatePlayerHiding. Old = lobbyFlags. partyId 1 or not a public online
    // session: bit 2 (value 2) cleared. Online: league play (game mode 6) hides until states 0x10 / 0x20 (where a
    // hidden lobby is revealed, 005ea650); else hidden while fewer than party_matchedPlayerCount members. A change stamps
    // hostData +0x9534 and sets party_playerCount (006c32b0).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_UpdatePlayerHiding_desc(uint party)
    {
        byte old = M.U8(party + 0x9620);
        // 007f4b69 (the online arm; the engine's 00500c30 [recomp-unproven]): T6LobbyRules.UpdatePlayerHiding. RandomPermute (the reveal of a hidden lobby) is not ported [I].
        bool onlinePublic = PartyId(party) != 1 && Live_IsOnlineModeEnabled();
        int members = M.I32(party + 0x9590) == 0 ? 0 : Party_CountMembersEvenIfInactive(party);
        M.W8(party + 0x9620, T6LobbyRules.UpdatePlayerHiding(old, PartyId(party), onlinePublic, GameModeIsMode(6), members, onlinePublic ? DvarInt("party_matchedPlayerCount"u8) : 0, out _));
        if (M.U8(party + 0x9620) == old)
            return;
        M.W32(party + 0x9534, Now());
        Party_SetPlayerCountDvar_desc(party);
    }

    // t6mp 00489b60: every member with status >= 3 whose profile slot (+0x1a64 + i * 0x410) is older than 1000 ms and
    // that is not local (005b3b30) is sent the member profiles (004c4580): remote traffic, a loud trap.
    static void PartyHost_SendMemberProfiles_desc(uint party)
    {
        int now = Now();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3)
                continue;
            if (now - M.I32(party + 0x1a64 + (uint)i * 0x410) <= 0x3e8)
                continue;
            if (!Party_MemberIsLocalInParty_desc(party, i))
                M.W32(party + 0x1a64 + (uint)i * 0x410, now);   // O4a: NOT RETAIL, no profile (DDL) is sent to a remote member (the "profile" packets are acknowledged only)
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f6870: PartyHost_TimeoutMembers(party, controller). allAcked = 1. Every member with status 2, or above 2
    // and not local (006d37b0: address type 2), is timed out after 005dad60 ms (EXE_TIMEDOUT, 00625820, the reconnect
    // popup) or, when its +0x10 is not positive, clears allAcked: remote members only (a loud trap). Then allAcked
    // with initialAckComplete (+0x955e) clear -> it is set and PartyUI_UpdateStatus (0050ca70).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_TimeoutMembers_desc(uint party, int controller)
    {
        PartyHost_TimeoutMembersPackets(party, controller);   // O4a: 005022a0 [S], the remote members (the allAcked / initialAckComplete tail included)
    }

    // t6mp 007f5460: PartyHost_SendDemoHeartbeats(party, controller): only while a demo plays (00510790) in theater mode
    // (game mode 5): the demo heartbeats to the remote members (a trap).
    static void PartyHost_SendDemoHeartbeats_desc(uint party)
    {
        _ = party;
        if (E.demoPlaying && GameModeIsMode(5))
            throw new HksTrapException(0x007f54a3, "PartyHost_SendDemoHeartbeats (theater)");
    }

    // t6mp 007f6ca0: PartyHost_SendHeartbeats(party): 007f6c40 (the gamestate resend to remote members whose heartbeat
    // lags) and the heartbeat ("%iph") to every non-local member with status >= 3 older than 500 ms: remote only.
    static void PartyHost_SendHeartbeats_desc(uint party)
    {
        PartyHost_SendHeartbeatsPackets(party);   // O4a: 005042c0 [S]: the resent states and the "ph" heartbeats to the remote members
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005248d0: PartyHost_UpdateLocalClient(party, controller). Not signed in (005913f0): nothing. memberIndex =
    // Party_FindMemberByXUID(party, Live_UserGetXuid(controller)); none: nothing. Party_UpdateTeamSwitch (006739d0); a
    // copy of the member (0x148) through Party_UpdateLocalClient (006599e0); when it differs (Party_MemberEqual
    // 00533650) it is stored, PartyHost_MemberInfoChanged (00436c80) and lastMemberUpdateTime[controller] (+0x957c) =
    // now. Party_UpdateProfile (005c8f40). A private party in league play (game mode 6): the league team id (a trap).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_UpdateLocalClient_desc(uint party, int controller)
    {
        if (Live_SignInState_desc(controller) <= 0)
            return;
        int now = Now();
        int memberIndex = Party_FindMemberByXUID(party, Live_UserGetXuid_desc(controller));
        if (memberIndex < 0)
            return;
        uint member = Member(party, memberIndex);
        Party_UpdateTeamSwitch_desc(party, memberIndex);
        uint mark = Hks.Hks.CStackMark();
        uint copy = Hks.Hks.CStackAlloc(0x148);                                   // the stack copy (esp + 0x20)
        MemCopy(copy, member, 0x148);
        Party_UpdateLocalClient(party, controller, memberIndex, copy);
        if (!Party_MemberEqual_desc(copy, member))
        {
            MemCopy(member, copy, 0x148);
            PartyHost_MemberInfoChanged(party, memberIndex);
            M.W32(party + 0x957c + (uint)controller * 4, now);
        }
        Hks.Hks.CStackRelease(mark);
        Party_UpdateProfile_desc(party, controller);
        if (PartyId(party) == 1 && GameModeIsMode(6))
            throw new HksTrapException(0x005249c5, "PartyHost_UpdateLocalClient: the league team id (league play)");
    }

    // t6mp 006739d0: Party_UpdateTeamSwitch(party, memberIndex): only with a pending switch time (+0x100): the switch is
    // checked against Party_IsTeamAllowed (007f0bd0 / 005cf910) and applied or dropped (a trap: a lobby team change).
    static void Party_UpdateTeamSwitch_desc(uint party, int memberIndex)
    {
        if (M.I32(Member(party, memberIndex) + 0x100) != 0)
            throw new HksTrapException(0x006739f1, "Party_UpdateTeamSwitch: a pending team switch");
    }

    // t6mp 00533650: Party_MemberEqual(a, b): the 44 member fields of the table 00d4a11c ({offset, size, name}) compared
    // byte-wise (memcmp); all equal -> true.
    static readonly (int Offset, int Size)[] s_memberFields =
    [
        (0x1c, 4), (0x24, 1), (0x25, 1), (0x26, 1), (0x27, 1), (0x28, 1), (0x114, 1), (0x29, 1), (0x2a, 1), (0x2b, 1),
        (0x30, 4), (0x38, 8), (0x40, 32), (0x7c, 8), (0x84, 8), (0x8c, 5), (0x2c, 4), (0x91, 1), (0x64, 4), (0xa8, 4),
        (0xb0, 37), (0xd8, 4), (0xdc, 8), (0xe4, 4), (0xe8, 4), (0xec, 4), (0xf0, 4), (0x108, 4), (0x10c, 4), (0x110, 4),
        (0x118, 4), (0x11c, 4), (0x120, 4), (0x124, 4), (0x98, 4), (0xf8, 4), (0x128, 8), (0x130, 4), (0x13d, 1),
        (0x13e, 1), (0x13f, 1), (0x134, 4), (0x138, 4), (0x13c, 1),
    ];

    static bool Party_MemberEqual_desc(uint a, uint b)
    {
        foreach (var (offset, size) in s_memberFields)
        {
            for (int k = 0; k < size; ++k)
            {
                if (M.U8(a + (uint)(offset + k)) != M.U8(b + (uint)(offset + k)))
                    return false;
            }
        }
        return true;
    }

    // =================================================================================================================
    // PartyHost_AutoStart / PreMatch / StartMatch
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f8070 [EAX = party; stack: controller]: PartyHost_AutoStart. now; count = 004cfde0(party); bl = count !=
    // 005ff5b0(party). Not PartyHost_ShouldAutoStart (007f7fb0): PartyHost_ClientsAreReady (007f72d0); unless state 4:
    // party_forceMigrateOnMatchStartRegression -> firstLobby (+0x955a) = 1; countDownTimeLeft (+0x9608) =
    // gameStartTime - now, gameStartTime = 0, state 4, GamestateChanged "AutoStart_WAITING". Should start: 007f5780
    // (migrate before the match: dedicated == 0, 004375f0, PartyMigrate_IsEnabled ...: online) -> the migrate arm (a
    // trap). The timer lengths: `dedicated` && online && tu14_resumeLobbyCountdown && countDownTimeLeft -> the resumed
    // length (a dedicated server's); else Party_GetGameStartTimerLength (004deba0) and the pre-start length (005e2760).
    // State 4: gameStartTime = pre + start + now, partyTimer = 0, PartyHost_PreMatch (006f7a10), GamestateChanged
    // "AutoStart_LOBBY_FLAG_WAITING". Otherwise timeLeft = gameStartTime - now; timeLeft <= start and state != 0x10 ->
    // gameStartTime = pre + start + now, GamestateChanged "AutoStart_NOT_STARTREADY"; state 0x10 and timeLeft <= 0 ->
    // PartyHost_StartMatch (006981c0).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_AutoStart(uint party, int controller)
    {
        int now = Now();
        int count = Party_CountMembersIfActive_desc(party);
        bool countDiffers = count != Party_CountUnflaggedMembers_desc(party);
        if (!PartyHost_ShouldAutoStart_desc(party, count))
        {
            PartyHost_ClientsAreReady_desc(party);
            if ((M.U8(party + 0x9620) & 0xfc) == 4)
                return;
            if (DvarBool("party_forceMigrateOnMatchStartRegression"u8))
                M.W8(party + 0x955a, 1);
            M.W32(party + 0x9608, M.I32(party + 0x9604) - now);
            M.W32(party + 0x9604, 0);
            Party_SetLobbyState_desc(party, 4);
            PartyHost_GamestateChanged(party);
            return;
        }
        if (PartyHost_MigrateBeforeMatch_desc(party))
            throw new HksTrapException(0x007f80ab, "PartyHost_AutoStart: migrating the host before the match (online)");
        _ = countDiffers;
        int startLength;
        int preLength;
        if (DvarInt("dedicated"u8) != 0 && Live_IsOnlineModeEnabled() && DvarBool("tu14_resumeLobbyCountdown"u8)
            && M.I32(party + 0x9608) != 0)
        {
            startLength = M.I32(party + 0x9608);
            preLength = 0;
        }
        else
        {
            startLength = Party_GetGameStartTimerLength_desc();
            preLength = Party_GetPreGameStartTimerLength_desc();
        }
        byte state = (byte)(M.U8(party + 0x9620) & 0xfc);
        if (state == 4)
        {
            M.W32(party + 0x9604, preLength + startLength + now);
            M.W32(party + 0x9610, 0);
            PartyHost_PreMatch_desc(party, controller);
            PartyHost_GamestateChanged(party);
            return;
        }
        int timeLeft = M.I32(party + 0x9604) - now;
        if (timeLeft <= startLength && state != 0x10)
        {
            M.W32(party + 0x9604, preLength + startLength + now);
            PartyHost_GamestateChanged(party);
        }
        if ((M.U8(party + 0x9620) & 0xfc) == 0x10 && timeLeft <= 0)
            PartyHost_StartMatch(party, controller);
    }

    // t6mp 005ff5b0: not hosting -> 1; else the members with status >= 2 and specialFlags bit 1 clear (004ef330).
    static int Party_CountUnflaggedMembers_desc(uint party)
    {
        if (M.I32(party + 0x9584) == 0)
            return 1;
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2 && (M.U8(member + 0x11c) & 2) == 0)
                ++count;
        }
        return count;
    }

    // t6mp 007f7fb0 [EAX = party, EDI = count]: PartyHost_ShouldAutoStart. Offline (0040ca80 false): state != 0x20 and
    // hostData.readyToStart (+0x955d). Online (O6, [recomp] cl_party_frame.cpp CL_PartyHost_ShouldAutoStart): party_minplayers, the clients / teams /
    // leagues ready, the ready percent; the migrate calc time (1000 ms since s_migrateClientData.lastCalcTime) is NOT RETAIL always satisfied (migration disabled, O8).
    static bool PartyHost_ShouldAutoStart_desc(uint party, int count)
    {
        if (Live_IsOnlineModeEnabled())
        {
            // 007f7fb0..007f806a [recomp cl_party_frame.cpp CL_PartyHost_ShouldAutoStart]: party_minplayers, the clients / teams / leagues ready, the ready percent.
            int minPlayers = DvarInt("party_minplayers"u8);
            bool ready = count >= minPlayers && PartyHost_ClientsAreReady_desc(party) && (M.U8(party + 0x95a4) == 0 || PartyHost_TeamsAreReady_desc(party));
            return T6LobbyRules.ShouldAutoStart(count, minPlayers, ready, ready, !GameModeIsMode(6),
                Dvars.Dvar_GetFloat(Dv("party_readyPercentRequired"u8)), DvarBool("party_readyAllowOnlyLocalPlayers"u8), Party_CountLocalMembers_desc(party));
        }
        return (M.U8(party + 0x9620) & 0xfc) != 0x20 && M.U8(party + 0x955d) != 0;
    }

    // t6mp 007f5780: `dedicated` -> false; 004375f0 (a migration peer set) and PartyMigrate_IsEnabled (online) and state
    // != 0x10 and more members than local ones and (00663990 || the streaming dvar): offline PartyMigrate_IsEnabled ends it.
    static bool PartyHost_MigrateBeforeMatch_desc(uint party)
    {
        if (DvarInt("dedicated"u8) != 0)
            return false;
        if (!PartyMigrate_IsEnabled_desc(party))
            return false;
        // NOT RETAIL (O8): the host is never migrated before the match while migration is disabled.
        return false;
    }

    // t6mp 004deba0 / 005e2760: 1000 * party_gameStartTimerLength / party_pregameStartTimerLength online, the *Private
    // dvars otherwise.
    static int Party_GetGameStartTimerLength_desc() =>
        DvarInt(Live_IsOnlineModeEnabled() ? "party_gameStartTimerLength"u8 : "party_gameStartTimerLengthPrivate"u8) * 1000;

    static int Party_GetPreGameStartTimerLength_desc() =>
        DvarInt(Live_IsOnlineModeEnabled() ? "party_pregameStartTimerLength"u8 : "party_pregameStartTimerLengthPrivate"u8) * 1000;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f72d0 [ESI = party]: PartyHost_ClientsAreReady. ready = Party_GetReadyCount (0046d0b0: status >= 3 with
    // isReady +0x29), notReady = 004cfde0 - ready. Hosting: a migrating client (00548d90 with the session's controller
    // +0x5b8) -> false; party_editingsettings or a modifySession task (005eb830) -> lobbyFlags bit 0 set (with
    // GamestateChanged "LOBBY_FLAG_HOST_CHANGING_SETTINGS") and false; else a set bit 0 is cleared (GamestateChanged
    // "~LOBBY_FLAG_HOST_CHANGING_SETTINGS"). Then Party_EnoughClientsAreReady(ready, notReady) (00615020).
    // ---------------------------------------------------------------------------------------------------------------
    static bool PartyHost_ClientsAreReady_desc(uint party)
    {
        int ready = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3 && M.U8(member + 0x29) != 0)
                ++ready;
        }
        int notReady = Party_CountMembersIfActive_desc(party) - ready;
        if (M.I32(party + 0x9584) != 0)
        {
            if (Party_MigratingClient_desc(party))
                return false;
            if (DvarBool("party_editingsettings"u8) || TaskManager2_CountTasksInProgress(0x00c8ab28) > 0)
            {
                byte flags = M.U8(party + 0x9620);
                if ((flags & 1) == 0)
                {
                    M.W8(party + 0x9620, (byte)(flags | 1));
                    PartyHost_GamestateChanged(party);
                }
                return false;
            }
            byte f = M.U8(party + 0x9620);
            if ((f & 1) != 0)
            {
                M.W8(party + 0x9620, (byte)(f & 0xfe));
                PartyHost_GamestateChanged(party);
            }
        }
        return Party_EnoughClientsAreReady_desc(ready, notReady);
    }

    // t6mp 00548d90: partyId 0 and the migrate client state (012bd9c0) 3 or 4.
    static bool Party_MigratingClient_desc(uint party) =>
        PartyId(party) == 0 && M.I32(0x012bd9c0) is 3 or 4;

    // t6mp 00615020: Party_EnoughClientsAreReady(ready, notReady): party_readyPercentRequired <= 0 -> true; both 0 ->
    // false; else ready >= (ready + notReady) * percent.
    static bool Party_EnoughClientsAreReady_desc(int ready, int notReady)
    {
        float percent = Dvars.Dvar_GetFloat(Dv("party_readyPercentRequired"u8));
        if (percent <= 0.0f)
            return true;
        if (ready == 0 && notReady == 0)
            return false;
        return (float)ready >= (float)(notReady + ready) * percent;
    }

    // t6mp 006f7a10: PartyHost_PreMatch(party, controller): only in state 4. League play (game mode 6) ->
    // PartyHost_StartLeagueMatch (00622520, a trap); online with teamBased (+0x95a4) and party_autoteams ->
    // PartyHost_StartTeamMatch (00501aa0, a trap); else state 0x10, 02f07828 = now, enteringStartReadyState = 1.
    static void PartyHost_PreMatch_desc(uint party, int controller)
    {
        _ = controller;
        if ((M.U8(party + 0x9620) & 0xfc) != 4)
            return;
        if (GameModeIsMode(6))
            throw new HksTrapException(0x00622520, "PartyHost_StartLeagueMatch");
        if (Live_IsOnlineModeEnabled() && M.U8(party + 0x95a4) != 0 && DvarBool("party_autoteams"u8))
        {
            PartyHost_StartTeamMatch_desc(party);          // 00501aa0 (O6, Party.Matchmaking.cs); the client keeps the pre-match timestamp tail
            E.matchRecordPreMatchTime = Now();
            return;
        }
        Party_SetLobbyState_desc(party, 0x10);
        E.matchRecordPreMatchTime = Now();
        M.W8(party + 0x9598, 1);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006981c0: PartyHost_StartMatch(party, controller). g_lobbyData running (0048c410), in party (0048fad0) and
    // hosted (0050ef60) -- g_lobbyData, not the argument -- else nothing. More used local clients (006ea190) than
    // party_maxlocalplayers (006a2c70) -> Com_Error(ERR_DROP, "EXE_ERR_MAX_LOCAL_PLAYERS"). PartyProber_Clear
    // (0058ca70). Not `dedicated`: tu9_checkForValidGameMode && online && !004ebd70 -> "EXE_INVALID_GAME_MODE";
    // tu9_rerunPlaylistRulesOnHost && online && game mode 0 / 6 -> 004b83a0 (online, a trap). PartyHost_SortParty
    // (007f7ec0); expectedPlayers (+0x953c) = 0; every member with status >= 3: local (006d37b0) ->
    // Party_ResetReportedConnStates (005d4640), else PartyHost_SendGo (006bdb80, a remote member: a trap);
    // ++expectedPlayers. Party_Sleep(party) (00477b10); gameStartTime = 0; state 4; votePossible = 1, readyToStart = 0;
    // not `dedicated`: 00539f00(0); g_gametype (028fb840) = ui_gametype; the match record (02f07691 = 1, 02f0782c = now,
    // 02f077e4 = the member count, 02f077e8 = 005a5f40(the match type counter: "matchtype/systemlink" in session mode
    // 1, "matchtype/private" in game mode 1, splitscreen / theater, "playlist/%d" for game modes 0 / 6, else
    // "matchtype/public"), 02f077ec = 005a5f40("online")); the recent playlist ring (004fcfe0 with 004770e0); 0041a200
    // (s_migrateClientData's peer xor, 012bd9e8, = 0). Not sv_running and useSvMapPreloading: preloadingMap = 1 and the
    // sv map preload 007f4e50(ui_mapname, ui_gametype).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_StartMatch(uint party, int controller)
    {
        if (!Party_IsRunning(g_lobbyData) || !Party_IsRunningInParty(g_lobbyData) || !Party_AreWeHost(g_lobbyData))
            return;
        int maxLocal = DvarInt("party_maxlocalplayers"u8);
        int used = LuiCodSeam.Com_LocalClient_IsBeingUsed(0) ? 1 : 0;
        if (used > maxLocal)
        {
            Lui.Lui.Com_Error(1, "EXE_ERR_MAX_LOCAL_PLAYERS");
            return;
        }
        PartyProber_Reset_desc(s_partyProber);
        if (DvarInt("dedicated"u8) == 0)
        {
            if (DvarBool("tu9_checkForValidGameMode"u8) && Live_IsOnlineModeEnabled())
                {
                    if (!GameModeIsSet_desc())
                    {
                        Lui.Lui.Com_Error(1, "EXE_INVALID_GAME_MODE");
                        return;
                    }
                }
            if (DvarBool("tu9_rerunPlaylistRulesOnHost"u8) && Live_IsOnlineModeEnabled() && (GameModeIsMode(0) || GameModeIsMode(6)))
                PartyHost_RerunPlaylistRules_desc(controller);
        }
        PartyHost_SortParty_desc(party);
        M.W32(party + 0x953c, 0);
        T6OnlineMatch.Reset();          // NOT RETAIL (O7): the go's remote members are collected for the game's listen server
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3)
                continue;
            if (!Party_MemberIsLocal_desc(member))
                PartyHost_SendGo_desc(party, i, Dvars.Dvar_GetString(Dv("ui_mapname"u8)), Dvars.Dvar_GetString(Dv("ui_gametype"u8)));   // 006bdb80 (O7, Party.Go.cs)
            else
                for (uint slot = 0x012a7228; slot < 0x012a8938; slot += 0x148)   // 005d4640
                    M.W32(slot, 0);
            M.W32(party + 0x953c, M.I32(party + 0x953c) + 1);
        }
        Party_Sleep(party);
        M.W32(party + 0x9604, 0);
        Party_SetLobbyState_desc(party, 4);
        M.W8(party + 0x9558, 1);
        M.W8(party + 0x955d, 0);
        if (DvarInt("dedicated"u8) == 0)
            CG_SetThirdPersonForAllLocalClients_desc(false);
        SetString("g_gametype"u8, Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        byte[] mapname = Dvars.Dvar_GetString(Dv("ui_mapname"u8)).ToArray();
        var e = E;
        e.matchRecordStarted = true;
        e.matchRecordStartTime = Now();
        e.matchRecordPlayerCount = Party_CountMembersIfActive_desc(party);
        e.matchRecordMatchTypeCounter = Live_GetCounter_desc(Party_MatchTypeCounterName_desc());
        e.matchRecordOnlineCounter = Live_GetCounter_desc("online"u8);
        byte entry = M.U8(party + 0xb2ac + M.U32(party + 0xb2b4));
        party_mostRecentPlaylistEntryIndex = (party_mostRecentPlaylistEntryIndex + 1) % 3;
        party_recentPlaylistEntries[party_mostRecentPlaylistEntryIndex] = (byte)(entry + 1);
        M.W32(0x012bd9e8, 0);
        M.W32(0x012bd9ec, 0);
        if (!DvarBool("sv_running"u8) && DvarBool("useSvMapPreloading"u8))
        {
            M.W8(party + 0x9559, 1);
            Client.CL_Client_LevelLoadRestart(mapname, Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        }
    }

    // The match-type counter name 006981c0 picks (0069840a..00698493).
    static byte[] Party_MatchTypeCounterName_desc()
    {
        if (SessionModeIsMode(1))
            return "matchtype/systemlink"u8.ToArray();
        if (GameModeIsMode(1))
            return "matchtype/private"u8.ToArray();
        if (GameModeIsMode(2))
            return "matchtype/splitscreen"u8.ToArray();
        if (GameModeIsMode(5))
            return "matchtype/theater"u8.ToArray();
        if (GameModeIsMode(0) || GameModeIsMode(6))
            return LuiCodSeam.va("playlist/%d"u8, (int)M.U8(g_lobbyData + 0xb2ac + M.U32(g_lobbyData + 0xb2b4))).Bytes.ToArray();
        return "matchtype/public"u8.ToArray();
    }

    // t6mp 005a5f40: a Demonware live counter by name (005429c0 over the fetched counter table 02f33be8, count 02f30bd8):
    // the table is filled only by the counter fetch (Demonware); an empty table finds nothing: 0.
    static int Live_GetCounter_desc(ReadOnlySpan<byte> name)
    {
        _ = name;
        // 005429c0: the table of counters comes from the Demonware counter fetch. NOT RETAIL: the port has no counter service, every counter reads 0 (a match record only).
        return 0;
    }

    // t6mp 00539f00: CG_SetThirdPersonForAllLocalClients(flag): cg_t.bThirdPerson (+0x4809c) = flag; cg_fov =
    // cg_fov_default_thirdperson when bThirdPerson or predictedPlayerState.bThirdPerson (+0x4812c), else cg_fov_default,
    // set (Dvar_SetFloat 00508300) when it differs. cg_t is the host's cgame; its third-person state is off in the
    // front end, so the dvar statement is the observable one.
    static void CG_SetThirdPersonForAllLocalClients_desc(bool flag)
    {
        float fov = Dvars.Dvar_GetFloat(Dv(flag ? "cg_fov_default_thirdperson"u8 : "cg_fov_default"u8));
        var cgFov = Dv("cg_fov"u8);
        if (Dvars.Dvar_GetFloat(cgFov) != fov)
            D.Dvar_SetFloatFromSource(cgFov, fov, DvarSetSource.Internal);
    }

    // t6mp 007f7ec0: PartyHost_SortParty(party): the first empty slot, then every later member with status > 0 and
    // specialFlags bit 1 clear (004ef330) is moved into it (007f6670, the host index follows) and the slot advances;
    // then 0058c7c0 (the gamestate to every remote member). The walk covers 19 slots (retail's bound).
    static void PartyHost_SortParty_desc(uint party)
    {
        int firstEmpty = -1;
        for (int i = 0; i < 0x13; ++i)
        {
            uint member = party + 0x208 + (uint)i * 0x148;
            if (firstEmpty == -1)
            {
                if (M.U8(member) == 0)
                    firstEmpty = i;
                continue;
            }
            if (M.U8(member) > 0 && (M.U8(member + 0x11c) & 2) == 0)
            {
                // 007f6670 [R] ("the host index follows"): the member moves into the first empty slot and the slot advances.
                PartyHost_MoveMember_NotRetail(party, i, firstEmpty);
                ++firstEmpty;
            }
        }
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3 && !Party_MemberIsLocal_desc(member))
                PartyHost_SendPartyStateToPlayer(party, i);   // 0058c7c0 [R]: the gamestate to every remote member
        }
    }
}
