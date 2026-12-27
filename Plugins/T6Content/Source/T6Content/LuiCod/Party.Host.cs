using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// Hosting a party (partyhost.obj of t6mp): starting it, the local member, teams, the gamestate / member-info change
// notifications, transcribed from the decrypted t6mp image (addresses in every banner). Where t6mp's body is
// CEG-protected (PartyHost_StartPartyComplete, reached through the 0041ac60 thunk) the dedicated server's recovered
// body (Engine/Modules partyhost.obj 00505430) is the evidence, said at the function. Memory: Party.Globals.cs.
// ============================================================================
internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0042b780: PartyHost_StartParty(party, controller, flags, numPrivateSlots, numPublicSlots, silentFail). Only
    // for a running party we do not host. partyStartTimeMs (+0xb2d0) = now; a controller other than 0:
    // Live_DelayedComError("PLATFORM_USECONTROLLER1"); hostChangelist (+0xb2cc) = 005710f0() (the .data 00c77e78); the
    // local-client check (007f55e0) or return; Party_StopParty(party, 0); partyToNotify asleep (Party_Sleep); g_partyData
    // +0x95c0 = profile setting 0x22 (00521080); a game lobby with a hosted party: 02f07840 = 2 / 02f07824 = now (the
    // Demonware matchmaking record); for g_lobbyData: Live_SetMapPacks(mapPackFlags) and, offline, +0x95c0 = setting
    // 0x22; lastEntries = -1 (006e7c20); PartyHost_InitLeagueState (00492740). A game lobby: Live_SetLobbyPresence and
    // online the playlist arm (default_xboxlive.cfg, 006aeaa0 / 006cb1c0 / 006e0610, EXE_NO_SESSIONS_FOUND_UNABLE_TO_HOST),
    // then "matchmaking_joined_game" (0048f190); a party: Live_SetPartyPresence, Live_SetTeamSizeRange(0). Then
    // Live_SetCurrentGametype; g_gametype (028fb840) = ui_gametype; party_mapname = UI_GetMapDisplayName(ui_mapname) (0064b310);
    // PartyHost_SetAllowedTeams(party, ui_gametype) (007f4a00 [ESI = party]); PartyHost_ClearMembers; potentialHost
    // (+0x94b0, 0x80), currentHost.sessionInfo (+0x9444, 0x3d) and the session's sessionInfo (+9, 0x3d) cleared, the
    // session nonce (+0x48, 8) 0; 0055a730 (an anti-tamper probe feeding Sys_MixEntropyState; no game state); the
    // session info copied back to currentHost; numPrivateSlots / numPublicSlots (+0x9498 / +0x949c); hostNum (+0x94a0)
    // = irand(0, private + public) for a game lobby outside session modes 1, 0 and 3, else 0; PartyHost_SetupParty
    // (006a7cd0); Session_StartHost; votePossible (+0x9558) = 1, vetoPassTime (+0x9540) = 0, party_readyButtonVisible
    // = 1, +0x955a (dword) = 1 (firstLobby = 1, migrateAfterRound / stopAfterRound / readyToStart = 0),
    // stateSequenceNumber (+0x9538) = now; lobbyFlags state 4 unless already (009a1700 is the anti-tamper probe);
    // clientUIActives[lcn].flags |= 4; party_playerCount (006c32b0); party_hostname = the host member's gamertag;
    // lobbyBeginTime (+0xb2c0) = now; mergeData.dedicatedState (+0x9568) = (dedicated == 0); with partyToNotify and
    // not session_nonblocking: PartyProber_StartNewlobby (0060a700).
    // ---------------------------------------------------------------------------------------------------------------
    public static void PartyHost_StartParty(uint party, int controller, int flags, int numPrivateSlots, int numPublicSlots,
                                            bool silentFail)
    {
        if (!Party_IsRunning(party))
            return;
        if (Party_AreWeHost(party))
            return;
        M.W32(party + 0xb2d0, Now());
        if (controller != 0)
            Live_DelayedComError("PLATFORM_USECONTROLLER1"u8);
        M.W32(party + 0xb2cc, 0x001cf6f4);   // 005710f0: the .data dword 00c77e78
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (!PartyHost_StartPartyCheckLocalClients(controller))
            return;
        Party_StopParty(party, false);
        uint partyToNotify = M.U32(party + 0x9624);
        if (partyToNotify != 0)
            Party_Sleep(partyToNotify);
        M.W32(g_partyData + 0x95c0, (uint)E.GamerProfile.GamerProfile_GetInt(0x22, controller));
        // 0042b835 [recomp-unproven cl_party_local.cpp]: a game lobby started while we host the private party stamps the Demonware matchmaking record
        // (clientPartyMatchRecordState = 2, time = now: 02f07840 / 02f07824). NOT RETAIL: that telemetry record is not modelled (nothing reads it).
        if (party == g_lobbyData)
        {
            Live_SetMapPacks(M.I32(party + 0x95d0));
            if (!Live_IsOnlineModeEnabled())
                M.W32(g_lobbyData + 0x95c0, (uint)E.GamerProfile.GamerProfile_GetInt(0x22, controller));
        }
        PartyHost_ResetPlaylistEntries_desc(party);
        PartyHost_InitLeagueState(party);
        if (PartyId(party) == 0)
        {
            Live_SetLobbyPresence(controller);
            if (Live_IsOnlineModeEnabled())
            {
                PartyHost_StartPartyPlaylistArm_desc(controller);   // O2b: the playlist arm over the authored playlists (NOT RETAIL source)
                // O6: the rules of the chosen entry may have changed party_maxplayers after the caller read it (the server's 00504df0 fixes the public slots up the same way
                // [recomp-unproven]: "Fixed up public slots, was %u is now %u").
                int rulesSlots = DvarIntOr("party_maxplayers", numPublicSlots);
                if (rulesSlots != numPublicSlots)
                {
                    LuiCodSeam.Print($"Fixed up public slots, was {numPublicSlots} is now {rulesSlots}\n");
                    numPublicSlots = rulesSlots;
                }
            }
            Party_SendMatchmakingJoinedGame_desc();
        }
        else
        {
            Live_SetPartyPresence(controller);
            Live_SetTeamSizeRange(0);
        }
        Live_SetCurrentGametype();
        SetString("g_gametype"u8, Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
        PartyHost_SetAllowedTeams(party, Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        PartyHost_ClearMembers(party);
        MemZero(party + 0x94b0, 0x80);
        MemZero(party + 0x9444, 0x3d);
        uint session = PartySession(party);
        MemZero(session + 9, 0x3d);
        M.W32(session + 0x48, 0);
        M.W32(session + 0x4c, 0);
        MemCopy(party + 0x9444, session + 9, 0x3d);
        M.W32(party + 0x9498, numPrivateSlots);
        M.W32(party + 0x949c, numPublicSlots);
        if (PartyId(party) == 0 && !SessionModeIsMode(1) && !SessionModeIsMode(0) && !SessionModeIsMode(3))
            M.W32(party + 0x94a0, irand(0, numPrivateSlots + numPublicSlots));
        else
            M.W32(party + 0x94a0, 0);
        PartyHost_SetupParty(party, controller);
        Session_StartHost(session, flags, numPrivateSlots, numPublicSlots, silentFail);
        M.W8(party + 0x9558, 1);
        M.W32(party + 0x9540, 0);
        SetBool("party_readyButtonVisible"u8, true);
        M.W32(party + 0x955a, 1);
        M.W32(party + 0x9538, Now());
        byte lobbyFlags = M.U8(party + 0x9620);
        if (lobbyFlags != ((lobbyFlags & 7) | 4))
            M.W8(party + 0x9620, (byte)((lobbyFlags & 3) | 4));
        if (lcn != 0)
            throw new HksTrapException(0x0042bac5, $"clientUIActives[{lcn}]: PC has one local client");
        E.clientUIActiveFlags |= 4;
        Party_SetPlayerCountDvar_desc(party);
        SetString("party_hostname"u8, MemCStr(Member(party, HostNum(party)) + 0x40));
        M.W32(party + 0xb2c0, Now());
        M.W32(party + 0x9568, DvarInt("dedicated"u8) == 0 ? 1 : 0);
        if (M.U32(party + 0x9624) != 0 && !DvarBool("session_nonblocking"u8))
            PartyProber_StartNewlobby(controller, party + 0x9444, M.I32(party + 0x94a8), HostNum(party));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f55e0: PartyHost_StartPartyCheckLocalClients(controller): the used local clients (006ea190) counted when
    // they are not guests (0042e800: false on PC; 004b6320 / 0042efe0 / the empty 00909e90 only index); none: the
    // "close_popup" {controller, popupName = "popup_gettingdata"} event (004c5fa0) and
    // Com_Error(ERR_DROP, "XBOXLIVE_ATLEASTONENONGUESTACCOUNT"), false. Else true.
    // ---------------------------------------------------------------------------------------------------------------
    static bool PartyHost_StartPartyCheckLocalClients(int controller)
    {
        int count = LuiCodSeam.Com_LocalClient_IsBeingUsed(0) ? 1 : 0;
        if (count != 0)
            return true;
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        UI_ClosePopup_desc(lcn, "popup_gettingdata"u8);
        Com_Error(1, "XBOXLIVE_ATLEASTONENONGUESTACCOUNT");
        return false;
    }

    // t6mp 004c5fa0 (descriptive UI_ClosePopup_desc(lcn, name)): "close_popup" {controller = the local client's
    // controller, popupName} on that controller's root.
    static void UI_ClosePopup_desc(int lcn, ReadOnlySpan<byte> popupName)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(lcn);
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "close_popup"u8, LUI_luaVM) == 0)
            return;
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        LUI_SetTableString("popupName"u8, popupName, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 00540880 (descriptive UI_OpenPopup_desc(lcn, name)): "open_popup" {controller, popupName}.
    static void UI_OpenPopup_desc(int lcn, ReadOnlySpan<byte> popupName)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(lcn);
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "open_popup"u8, LUI_luaVM) == 0)
            return;
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        LUI_SetTableString("popupName"u8, popupName, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // t6mp 0048f190 (descriptive): the empty LUI event "matchmaking_joined_game" on the primary controller's root.
    static void Party_SendMatchmakingJoinedGame_desc()
    {
        int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "matchmaking_joined_game"u8, LUI_luaVM) != 0)
            LUI_EndEvent(LUI_luaVM);
    }

    /// <summary>t6mp 006e7c20: currentEntry (+0xb2b4) = 0, lastEntries (+0xb2ac, 8 bytes) = -1.</summary>
    static void PartyHost_ResetPlaylistEntries_desc(uint party)
    {
        M.W32(party + 0xb2b4, 0);
        M.W32(party + 0xb2ac, 0xffffffff);
        M.W32(party + 0xb2b0, 0xffffffff);
    }

    /// <summary>t6mp 00492740: PartyHost_InitLeagueState: leagueState (+0x6790) = 0; each memberLeagueData (0xe8 at
    /// +0x6798) zeroed, +0 = 0, +4 = now.</summary>
    static void PartyHost_InitLeagueState(uint party)
    {
        M.W32(party + 0x6790, 0);
        for (int i = 0; i < 0x12; ++i)
        {
            uint data = party + 0x6798 + (uint)i * 0xe8;
            MemZero(data, 0xe8);
            M.W32(data, 0);
            M.W32(data + 4, Now());
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00642ec0: Live_SetTeamSizeRange(max): unless g_matchmakingInfo +0x158 == max: count =
    // Party_CountMembersEvenIfInactive(&g_lobbyData); +0x154 = dedicated ? count <= 0 : 0; +0x114 = count; +0x158 = max;
    // dirty (+0x170) = 1.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_SetTeamSizeRange(int max)
    {
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x158) == max)
            return;
        int count = Party_CountMembersEvenIfInactive(g_lobbyData);
        M.W32(info + 0x154, DvarInt("dedicated"u8) != 0 ? (count <= 0 ? 1 : 0) : 0);
        M.W32(info + 0x114, count);
        M.W32(info + 0x158, max);
        M.W32(info + 0x170, 1);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0056b250: irand(min, max): holdrand (00d631f8, .data 0x89abcdef until G_InitGame's seed 004a0ac0) =
    // holdrand * 0x343fd + 0x269ec3; the result is min + (((long)(max - min) * (holdrand >> 17)) >> 15) (the 64-bit
    // product of 00a7a1c0, its low dword after shrd 15).
    // ---------------------------------------------------------------------------------------------------------------
    static int irand(int min, int max)
    {
        uint seed = unchecked(M.U32(g_irandSeed) * 0x343fd + 0x269ec3);
        M.W32(g_irandSeed, seed);
        long product = (long)(max - min) * (seed >> 17);
        return unchecked((int)(product >> 15)) + min;
    }

    public const uint g_irandSeed = 0x00d631f8;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006a7cd0: PartyHost_SetupParty(party, controller). hostname = party_hostname; currentHost's address
    // (+0x9430) the loopback (0044f930(addr, 2): type 2, ip 7f000001) with the controller as its port (+0x9434) and
    // the controller's network id (+0x943c, 0049e3f0); for g_partyData the map packs (004a2ae0 with 006e2510());
    // areWeHost = 1 (00674e30: PartyUI_UpdateHost when it changes); inParty (+0x958c) = 1; Party_ClearJoinParty
    // (00602d30); lobbyFlags = 0; an empty party_hostname: veto (+0x9594) = 0, party_vetoButtonVisible = 1,
    // party_vetoPassed = 0, ready (+0x9599) = 0, party_readyButtonVisible = 1. gameStartTime (+0x9604) = 0,
    // interEndTime (+0x960c) = 0, restartMatchmakingTimer (+0x9614) = party_restartMatchmakingTimer * 1000 (0054b8d0),
    // party_editingsettings = 0. An online game lobby while connectionState <= 4 re-opens its menu (00591380(1) against
    // 00589ba0, UI_SetActiveMenu).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_SetupParty(uint party, int controller)
    {
        bool hostnameEmpty = Dvars.Dvar_GetString(Dv("party_hostname"u8)).Length == 0;
        NET_SetLoopbackAdr_desc(party + 0x9430, 2);
        M.W16(party + 0x9434, (ushort)controller);
        M.W32(party + 0x943c, Com_ControllerIndex_GetNetworkID_desc(controller));
        if (party == g_partyData)
            Party_SetMapPackFlags_desc(party, Content_GetAvailableMapPackFlags_desc());      // 006a7d14 [recomp-unproven cl_party_local.cpp]: the local content packs (00548990 in t6mp)
        PartyHost_SetAreWeHost_desc(party, true);
        M.W32(party + 0x958c, 1);
        Party_ClearJoinParty(party);
        M.W8(party + 0x9620, 0);
        if (hostnameEmpty)
        {
            M.W32(party + 0x9594, 0);
            SetBool("party_vetoButtonVisible"u8, true);
            SetBool("party_vetoPassed"u8, false);
            M.W8(party + 0x9599, 0);
            SetBool("party_readyButtonVisible"u8, true);
        }
        M.W32(party + 0x9604, 0);
        M.W32(party + 0x960c, 0);
        M.W32(party + 0x9614, DvarInt("party_restartMatchmakingTimer"u8) * 1000);
        SetBool("party_editingsettings"u8, false);
        if (PartyId(party) == 0 && Live_IsOnlineModeEnabled())
        {
            // 006a7dbb [recomp cl_party_local.cpp CL_PartyHost_SetupParty]: menu = 00591380(true); set while the local client's connectionState <= 4 and the
            // current menu type differs.
            int menu = Party_GetMenuForGameMode_desc(true);
            int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
            if (RenderHostConnectionState() <= 4 && E.currentMenuType != menu)
                Client.UI_SetActiveMenu(lcn, menu);
        }
    }

    /// <summary>t6mp 0044f930: the address's type = type; a loopback (2) gets ip 7f000001.</summary>
    static void NET_SetLoopbackAdr_desc(uint adr, int type)
    {
        M.W32(adr + 8, type);
        if (type == 2)
            M.W32(adr, 0x0100007f);
    }

    /// <summary>t6mp 0049e3f0: the networkID (+0x10) of the clientGameStates entry whose controllerIndex is the
    /// controller; 5 when none.</summary>
    static int Com_ControllerIndex_GetNetworkID_desc(int controller)
    {
        var states = E.clientGameStates;
        for (int i = 0; i < states.Length; ++i)
        {
            if (states[i].controllerIndex == controller)
                return states[i].networkID;
        }
        return 5;
    }

    /// <summary>t6mp 00674e30: areWeHost (+0x9584) = value; a change raises PartyUI_UpdateHost (00542820).</summary>
    static void PartyHost_SetAreWeHost_desc(uint party, bool value)
    {
        if (M.I32(party + 0x9584) == (value ? 1 : 0))
            return;
        M.W32(party + 0x9584, value ? 1 : 0);
        PartyUI_UpdateHost(party);
    }

    // t6mp 00542820: PartyUI_UpdateHost(party): "party_update_host" {gameLobby = partyId == 0, isHost = areWeHost != 0}
    // on the primary controller's root.
    static void PartyUI_UpdateHost(uint party)
    {
        int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "party_update_host"u8, LUI_luaVM) == 0)
            return;
        LUI_SetTableBool("gameLobby"u8, PartyId(party) == 0, LUI_luaVM);
        LUI_SetTableBool("isHost"u8, M.I32(party + 0x9584) != 0, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00602d30: Party_ClearJoinParty(party): joiningAnotherParty (+0x9588) = 0, localPlayerFlags[0] bit 0 clear,
    // mergeData.lastSessionSearch (+0x9564) = now + bdTrulyRandom % party_mergingJitter (00573f70 / 00a2d760:
    // CryptGenRandom of 4 bytes; unsigned division).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_ClearJoinParty(uint party)
    {
        M.W32(party + 0x9588, 0);
        M.W32(party + 0x9578, M.U32(party + 0x9578) & 0xfffffffe);
        Party_ResetSessionSearchTime(party);
    }

    static void Party_ResetSessionSearchTime(uint party)
    {
        uint random = bdTrulyRandom_getRandomUInt();
        uint jitter = (uint)DvarInt("party_mergingJitter"u8);
        M.W32(party + 0x9564, Now() + (int)(random % jitter));
    }

    /// <summary>t6mp 00573f70 / 00a2d760: bdTrulyRandomImpl::getRandomUInt: 4 bytes of CryptGenRandom.</summary>
    static uint bdTrulyRandom_getRandomUInt()
    {
        Span<byte> bytes = stackalloc byte[4];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return BitConverter.ToUInt32(bytes);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // PartyHost_StartPartyComplete(controller, session). t6mp reaches it through 0041ac60, a CEG-protected thunk (the
    // body is decrypted at run time), so the evidence is the dedicated server's recovered body (partyhost.obj
    // 00505430), whose callees are mapped to their t6mp bodies:
    //   a session not in private mode (sSessionModeState bit 1, system link) starts the QoS listener
    //     (Session_BuildQoSPayload / Session_QoSListenStart_Platform: the Demonware QoS listener);
    //   the party whose session it is (g_lobbyData / g_partyData; the party's presence session ->
    //     PartyHost_CreatePartyPresenceComplete; else nothing);
    //   tu11_deleteSessionIfNotHost and not hosting: the created session is deleted, done;
    //   currentHost.sessionInfo (+0x9444) = the session's (+9, 0x3d);
    //   PartyHost_AddLocalPlayer(party, controller, hostNum) (t6mp 00629020);
    //   the other local clients: PartyHost_AddLocalClientsToNewLobby(partyToNotify, party, controller) (the members of
    //     partyToNotify that are local users) or, without partyToNotify, the (party, controller) form (the used local
    //     clients other than the controller);
    //   party_hostname = the host member's gamertag;
    //   a partyToNotify we host and are in: its members joined as anonymous members (a remote party: trap);
    //   inParty with session_nonblocking: PartyProber_StartNewlobby(controller, &currentHost.sessionInfo, challenge,
    //     hostNum) (t6mp 0060a700).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_StartPartyComplete(int controller, uint session)
    {
        if ((E.sessionModeState & 2) == 0)
        {
            // 00505430: Session_QoSListenStart_Platform (the Demonware QoS listener). NOT RETAIL for an online session (Party.EngineSession.cs: the
            // payload is the engine session's attributes); the other modes keep the trap.
            if (!Live_IsOnlineModeEnabled())
                throw new HksTrapException(0x00505430, "PartyHost_StartPartyComplete: the QoS listener outside private mode (Demonware)");
            Session_QoSListenStart_NotRetail(session);
        }
        uint party;
        if (session == M.U32(g_lobbyData))
            party = g_lobbyData;
        else if (session == M.U32(g_partyData))
            party = g_partyData;
        else if (session == M.U32(g_partyData + 4))
            throw new HksTrapException(0x005052f0, "PartyHost_CreatePartyPresenceComplete is not transcribed yet");
        else
            return;
        if (DvarBool("tu11_deleteSessionIfNotHost"u8) && !Party_AreWeHost(party))
        {
            if (session == 0 || M.U8(session + 8) == 0)
                return;
            Session_DeleteSession(session);
            return;
        }
        MemCopy(party + 0x9444, session + 9, 0x3d);
        PartyHost_AddLocalPlayer(party, controller, HostNum(party));
        uint partyToNotify = M.U32(party + 0x9624);
        if (partyToNotify == 0)
            PartyHost_AddLocalClientsToNewLobby(party, controller);
        else
            PartyHost_AddLocalClientsToNewLobby(partyToNotify, party, controller);
        SetString("party_hostname"u8, MemCStr(Member(party, HostNum(party)) + 0x40));
        partyToNotify = M.U32(party + 0x9624);
        if (partyToNotify != 0 && M.I32(partyToNotify + 0x958c) != 0 && M.I32(partyToNotify + 0x9584) != 0)
            PartyHost_ReserveSlotsForNotifiedParty_NotRetail(party, partyToNotify);      // 00505554 [recomp-unproven 00505430]
        if (M.I32(party + 0x958c) != 0 && DvarBool("session_nonblocking"u8))
            PartyProber_StartNewlobby(controller, party + 0x9444, M.I32(party + 0x94a8), HostNum(party));
    }

    // Server 00503e60: PartyHost_AddLocalClientsToNewLobby(partyToNotify, party, ignoreController): each member of
    // partyToNotify with status > 2 whose xuid is a Live user's: its controller (Com_NetworkID_GetControllerIndex of
    // the member's localNetID), unless ignored, added to the first empty slot of party (PartyHost_AddLocalPlayer).
    static void PartyHost_AddLocalClientsToNewLobby(uint partyToNotify, uint party, int ignoreController)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(partyToNotify, i);
            if (M.U8(member) <= 2)
                continue;
            ulong xuid = M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;
            if (xuid != E.liveXuid)
                continue;
            // 00503e60 [recomp-unproven]: the Live user's controller of the member's localNetID (Com_NetworkID_GetControllerIndex); PC has one Live user, controller 0. Not the ignored
            // controller: added to the first empty slot (never on PC: the caller ignores its own controller).
            const int controller = 0;
            int slot = PartyHost_GetFirstEmptySlot_desc(party);
            if (controller != ignoreController && slot >= 0)
                PartyHost_AddLocalPlayer(party, controller, slot);
            break;
        }
    }

    /// <summary>PartyHost_GetFirstEmptySlot 00500380: the first slot with status 0, -1 when none.</summary>
    static int PartyHost_GetFirstEmptySlot_desc(uint party)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            if (M.U8(Member(party, i)) == 0)
                return i;
        }
        return -1;
    }

    // Server 00503ed0: PartyHost_AddLocalClientsToNewLobby(party, ignoreController): each used local client whose
    // controller is not ignored joins the party's first empty slot.
    static void PartyHost_AddLocalClientsToNewLobby(uint party, int ignoreController)
    {
        var state = E.clientGameStates[0];
        if ((state.flags & 1) == 0)
            return;
        int controller = state.localClientNum == 0 ? state.controllerIndex : -1;
        if (controller != ignoreController)
        {
            int slot = PartyHost_GetFirstEmptySlot_desc(party);       // 00503ed0 [recomp-unproven]
            if (slot >= 0)
                PartyHost_AddLocalPlayer(party, controller, slot);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00629020: PartyHost_AddLocalPlayer(party, controller, memberIndex). A member already in the slot unregisters
    // its session / presence-session user (006181a0, 00472bc0). Not signed in (005913f0): Com_Error(ERR_DROP,
    // "XBOXLIVE_SIGNEDOUT"). The loopback address (0069dc20), the NAT type (0056fd00), the Live xuid (0054fbd0) ->
    // Session_RegisterRemotePlayer on the session, and on the presence session unless a createHostSession task is in
    // progress (00557c90) or the xuid is registered (0060b420). Party_UpdateLocalClient (006599e0); status = 3, invited
    // (+0x24) = 1, lastPacketTime (+8) = now, the loopback netAddr (+0x9c: 0044f930 type 2, port = controller, 0069dc20
    // again, localNetID +0xa8 = 0049e3f0(controller)), the xnaddr (+0xb0, 0x25) from 00628e30(1); the headset bit of
    // localPlayerFlags[lcn] (+0x9578) from +0x25; privatePartyId (+0xdc) = the party's own session ID for g_partyData,
    // g_partyData's session ID while it is in party, else g_noPrivatePartyId (012a6fd0); team = PartyHost_AssignTeam
    // (+0xf8 / +0xfc, +0x100 = 0); PartyHost_MemberInfoChanged; lastMemberUpdateTime[controller] = now; the presence
    // (Live_SetLobbyPresence for g_lobbyData, else Live_SetPartyPresence). Returns 1.
    // ---------------------------------------------------------------------------------------------------------------
    static int PartyHost_AddLocalPlayer(uint party, int controller, int memberIndex)
    {
        uint member = Member(party, memberIndex);
        if (M.U8(member) != 0 && Session_IsUserRegistered(PartySession(party), memberIndex))
        {
            Session_UnregisterRemotePlayer(PartySession(party), memberIndex);
            uint presence = M.U32(party + 4);
            if (presence != 0)
                Session_UnregisterRemotePlayer(presence, memberIndex);
        }
        if (!(Live_SignInState_desc(controller) > 0))
            Com_Error(1, "XBOXLIVE_SIGNEDOUT");
        Span<byte> adr = stackalloc byte[0x14];
        NET_LoopbackAdr_desc(adr);
        int natType = dwGetNATType_desc();
        ulong xuid = Live_UserGetXuid_desc(controller);
        Session_RegisterRemotePlayer(controller, PartySession(party), xuid, true, memberIndex, natType, adr);
        uint presenceSession = M.U32(party + 4);
        if (presenceSession != 0 && !Session_CreateHostSessionInProgress_desc(presenceSession) &&
            Session_FindRegisteredUser(presenceSession, Live_UserGetXuid_desc(controller)) < 0)
            Session_RegisterRemotePlayer(controller, presenceSession, Live_UserGetXuid_desc(controller), true, memberIndex, natType, adr);
        Party_UpdateLocalClient(party, controller, memberIndex, member);
        M.W8(member, 3);
        M.W8(member + 0x24, 1);
        M.W32(member + 8, Now());
        NET_SetLoopbackAdr_desc(member + 0x9c, 2);
        M.W16(member + 0xa0, (ushort)controller);
        Span<byte> loop = stackalloc byte[0x14];
        NET_LoopbackAdr_desc(loop);
        M.W32(member + 0x9c, BitConverter.ToUInt32(loop[..4]));
        M.W16(member + 0xa0, BitConverter.ToUInt16(loop[4..6]));
        M.W32(member + 0xa4, BitConverter.ToInt32(loop[8..12]));
        M.W32(member + 0xa8, Com_ControllerIndex_GetNetworkID_desc(controller));
        MemCopy(member + 0xb0, Xenon_GetXNAddr_desc(true), 0x25);
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        uint flags = party + 0x9578 + (uint)lcn * 4;
        if (M.U8(member + 0x25) != 0)
            M.W32(flags, M.U32(flags) | 2);
        else
            M.W32(flags, M.U32(flags) & 0xfffffffd);
        if (PartyId(party) == 1)
            MemCopy(member + 0xdc, PartySession(party) + 9, 8);
        else if (M.I32(g_partyData + 0x958c) != 0)
            MemCopy(member + 0xdc, M.U32(g_partyData) + 9, 8);
        else
            MemZero(member + 0xdc, 8);   // g_noPrivatePartyId (012a6fd0): zeroed by Party_Init
        int team = PartyHost_AssignTeam(party, memberIndex);
        M.W32(member + 0xf8, team);
        M.W32(member + 0xfc, team);
        M.W32(member + 0x100, 0);
        PartyHost_MemberInfoChanged(party, memberIndex);
        M.W32(party + 0x957c + (uint)controller * 4, Now());
        if (party == g_lobbyData)
            Live_SetLobbyPresence(controller);
        else
            Live_SetPartyPresence(controller);
        return 1;
    }

    /// <summary>t6mp 005913f0 (and 004c7c40's first test): s_winUserData[controller].signInState.</summary>
    static int Live_SignInState_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x005913f0, $"s_winUserData[{controller}]: PC has one Live user record");
        return E.liveSignInState;
    }

    /// <summary>t6mp 0069dc20: ip 7f000001, port 0, type 2 (the other words untouched: a zeroed local here).</summary>
    static void NET_LoopbackAdr_desc(Span<byte> adr)
    {
        BitConverter.TryWriteBytes(adr[..4], 0x0100007fu);
        BitConverter.TryWriteBytes(adr[8..12], 2);
        BitConverter.TryWriteBytes(adr[4..6], (ushort)0);
    }

    /// <summary>t6mp 0056fd00: the NAT type: with a local common address its bdCommonAddr::getNATType (00ad7f80),
    /// else 1 (open); stored in g_natType (01046918).</summary>
    internal static int dwGetNATType_desc()
    {
        // NOT RETAIL: with a common address (the engine net layer's) retail asks bdCommonAddr::getNATType (00ad7f80); the platform's
        // relay connects the peers whatever their NAT, so the port reports open (1) there too.
        M.W32(g_natType, 1);
        return 1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00628e30: Xenon_GetXNAddr(refresh): with refresh the local common address is serialized into the static
    // XNADDR (02b6df44, 0x25) (skipped without one); in session mode 2 (online) with dwNetStatus not 4 / 5 / 6
    // Com_Error(ERR_DROP, "Unable to get our online address information\n"). Returns 02b6df44.
    // ---------------------------------------------------------------------------------------------------------------
    static uint Xenon_GetXNAddr_desc(bool refresh)
    {
        if (!M.IsMapped(s_xnaddr, 0x25))
            M.Map(s_xnaddr, 0x28, "t6mp .bss 02b6df44 the local XNADDR");
        if (refresh)
        {
            byte[]? common = E.DwNet.LocalCommonAddress();
            if (common != null)
                M.Write(s_xnaddr, common);
            if (SessionModeIsMode(2))
            {
                int net = M.I32(g_dwNetStatus);
                if (net != 5 && net != 6 && net != 4)
                    Com_Error(1, "Unable to get our online address information\n");
            }
        }
        return s_xnaddr;
    }

    const uint s_xnaddr = 0x02b6df44;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006599e0: Party_UpdateLocalClient(party, controller, memberIndex, member). natType (+0x30) = 0056fd00; the
    // xuid (+0x38); the controller (+0x60); the clan-tag feature (+0x120, 00493ca0: stats); the available map packs
    // (+0xd8, 00548990: the content-pack registry); headsetPresent (+0x25, 0048eb50: a voice device 02b6ed60);
    // invited (+0x24) = clientUIActives[lcn].flags bit 2; vetoedMap (+0x10c) = veto (+0x9594); isReady (+0x29) = ready
    // (+0x9599); the tier's special flags (+0x11c: tier 3 -> 0x30, 2 -> 0x18, 1 -> 0x1c, 4 -> 2, else 0); the voice
    // connectivity (+0x124) = the session's +0x5c4; isGuest (+0x2a) = 0042e800 (false); splitscreen (+0x2b) = more than
    // one used local client; the three recent playlist entries (+0x13d..) from party_recentPlaylistEntries at
    // (index + k) % 3; profile value 0x53 (+0x64); searchStartUTC (+0x134) = the prober's +0x1dd8; uploadBandwidth
    // (+0x138) = 0304f7e8; connectionType (+0x2c) = 00968300() (0); skill (+0xf0 / +0xf4, 00548e30: stats); a pending
    // team switch (+0x100) applied after its delay (party_teamSwitchDelay 012a69e8, 1500 ms without the dvar) when
    // online-private (0052f750) or system link / offline; affinity bits (+0x98, 007f0970 over the party's members
    // against the clan data); the gamertag (+0x40, 0x20, 004fcb00); the clan abbreviation (+0x8c / +0x91, 00485dd0:
    // the clan data); privatePartyId (+0xdc); the maximum ping (+0x118) from the party ping dvars (a hosted private
    // party: tu7_usePingSlider / profile values; else 0); league mode (6): the league team (0043d7c0); else rank (+0xe4,
    // 005a2020), prestige (+0xe8, 004b9400), codPoints (+0x94, 006d5740) -- all stats reads, 0 without stats; the demo
    // arm for game mode 5; probation (+0x13c) bits from the stats' probation tests (006610d0 / 0042acb0).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_UpdateLocalClient(uint party, int controller, int memberIndex, uint member)
    {
        _ = memberIndex;
        bool privateOrLocal = Session_IsOnlinePrivate_desc() || SessionModeIsMode(1) || SessionModeIsMode(0);
        M.W32(member + 0x30, dwGetNATType_desc());
        ulong xuid = Live_UserGetXuid_desc(controller);
        M.W32(member + 0x38, (uint)xuid);
        M.W32(member + 0x3c, (uint)(xuid >> 32));
        M.W32(member + 0x60, controller);
        M.W32(member + 0x120, LiveStats_GetClanTagFeature_desc(controller));
        int mapPacks = Content_GetAvailableMapPackFlags_desc();
        if (DvarBool("tu9_testMissingContentPacks"u8) && M.I32(member + 0xd8) != 0 && M.I32(member + 0xd8) != mapPacks)
            throw new HksTrapException(0x00659a6d, "Party_UpdateLocalClient: the map-pack change print (005edc40)");
        M.W32(member + 0xd8, mapPacks);
        M.W8(member + 0x25, Voice_HeadsetPresent_desc() ? (byte)1 : (byte)0);
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (lcn != 0)
            throw new HksTrapException(0x00659a96, $"clientUIActives[{lcn}]: PC has one local client");
        M.W8(member + 0x24, (byte)((E.clientUIActiveFlags >> 2) & 1));
        M.W32(member + 0x10c, M.U32(party + 0x9594));
        M.W8(member + 0x29, M.U8(party + 0x9599));
        int tier = LuiCodSeam.LUI_CoD_MPSeam_LiveUserTier_desc(controller);
        int specialFlags = tier switch { 3 => 0x30, 2 => 0x18, 1 => 0x1c, 4 => 2, _ => 0 };
        M.W32(member + 0x11c, specialFlags);
        M.W32(member + 0x124, M.U32(PartySession(party) + 0x5c4));
        M.W8(member + 0x2a, 0);
        M.W8(member + 0x2b, (byte)(Com_LocalClients_GetUsedControllerCount_desc() > 1 ? 1 : 0));
        int index = party_mostRecentPlaylistEntryIndex;
        M.W8(member + 0x13d, party_recentPlaylistEntries[index % 3]);
        M.W8(member + 0x13e, party_recentPlaylistEntries[(index + 1) % 3]);
        M.W8(member + 0x13f, party_recentPlaylistEntries[(index + 2) % 3]);
        M.W32(member + 0x64, E.GamerProfile.GamerProfile_GetInt(0x53, controller));
        M.W32(member + 0x134, M.U32(s_partyProber + 0x1dd8));
        M.W32(member + 0x138, 0);          // 0064b250: 0304f7e8, written only by the Demonware bandwidth test
        M.W32(member + 0x2c, 0);           // 00968300: `xor eax, eax`
        LiveStats_GetSkillAndVariance_desc(controller, member + 0xf0, member + 0xf4);
        if (privateOrLocal && M.I32(member + 0x100) > 0)
        {
            int delay = DvarFloatMs_desc("party_teamSwitchDelay"u8);
            if (Now() - M.I32(member + 0x100) >= delay)
            {
                M.W32(member + 0xf8, M.U32(member + 0xfc));
                M.W32(member + 0x100, 0);
            }
        }
        Party_ComputeAffinityBits_desc(party, controller, member + 0x98);
        Live_UserGetName_desc(controller, member + 0x40, 0x20);
        if (ClanData_IsValid_desc(controller))
            throw new HksTrapException(0x00659c38, "Party_UpdateLocalClient: the clan abbreviation (the clan data, Demonware)");
        if (M.I32(g_partyData + 0x958c) != 0)
            MemCopy(member + 0xdc, M.U32(g_partyData) + 9, 8);
        else
            MemZero(member + 0xdc, 8);
        int excellentPing = DvarInt("excellentPing"u8);    // 012a6ab0, 012a6a88, 012a6efc: read before the hosted-party test
        int goodPing = DvarInt("goodPing"u8);
        int terriblePing = DvarInt("terriblePing"u8);
        int maximumPing = 0;
        if (M.I32(g_partyData + 0x958c) != 0 && M.I32(g_partyData + 0x9584) != 0)
        {
            // 00659cda: the hosted private party's ping limit. [recomp-unproven source_part03 Party_UpdateLocalClient]: geographical matchmaking (profile 0x23)
            // 0 -> (terrible + good) / 2, 1 -> (good + excellent) / 2, else 0; [recomp-unproven cl_party_frame.cpp] t6mp's tu7_usePingSlider arm takes the
            // profile's preferred ping (0x6b) instead.
            if (DvarBool("tu7_usePingSlider"u8))
                maximumPing = E.GamerProfile.GamerProfile_GetInt(0x6b, controller);
            else
            {
                int geographical = E.GamerProfile.GamerProfile_GetInt(0x23, controller);
                maximumPing = geographical == 0 ? (terriblePing + goodPing) / 2 : geographical == 1 ? (goodPing + excellentPing) / 2 : 0;
            }
        }
        M.W32(member + 0x118, maximumPing);
        if (GameModeIsMode(6))
            throw new HksTrapException(0x00659d67, "Party_UpdateLocalClient: league play (the league team, Demonware)");
        M.W32(member + 0xe4, LiveStats_GetRank_desc(controller));
        M.W32(member + 0xe8, LiveStats_GetPrestige_desc(controller));
        M.W32(member + 0x94, LiveStats_GetCodPoints_desc(controller));
        if (GameModeIsMode(5) && (M.U32(party + 0x95a8) | M.U32(party + 0x95ac)) != 0)
            throw new HksTrapException(0x00659e2b, "Party_UpdateLocalClient: the theater demo arm");
        M.W8(member + 0x13c, 0);
        if (LiveStats_Probation_desc(controller, 0))
            M.W8(member + 0x13c, (byte)(M.U8(member + 0x13c) | 1));
        if (LiveStats_Probation_desc(controller, 6))
            M.W8(member + 0x13c, (byte)(M.U8(member + 0x13c) | 2));
    }

    /// <summary>t6mp 0052f750: sSessionModeState bit 2 and then bit 3 (an online private session).</summary>
    internal static bool Session_IsOnlinePrivate_desc() => (E.sessionModeState & 4) != 0 && (E.sessionModeState & 8) != 0;

    /// <summary>t6mp 005be6f0 * 1000 (00c163dc) through _ftol2: a dvar's value in ms; 1500 without the dvar.</summary>
    static int DvarFloatMs_desc(ReadOnlySpan<byte> name)
    {
        var dvar = D.Dvar_FindVar(name);
        if (dvar == null)
            return 0x5dc;
        return (int)(Dvars.Dvar_GetFloat(dvar) * 1000.0f);
    }

    /// <summary>t6mp 004b9f10: LiveStorage_DoWeHaveAllStats(controller): stats fetched from Demonware (02fbd37b + ...);
    /// never offline.</summary>
    static bool LiveStorage_DoWeHaveAllStats_desc(int controller)
    {
        _ = controller;
        return E.liveStorageHaveAllStats;
    }

    // The online stats readers (rank, prestige, codpoints ...) read the local stats file (LiveStatsLocal.cs); without all stats they answer 0.
    static int StatsOnly_desc(int controller, uint address, string what)
    {
        if (!LiveStorage_DoWeHaveAllStats_desc(controller))
            return 0;
        throw new HksTrapException(address, $"{what}: the Demonware stats buffer is out of scope");
    }

    // t6mp 00493ca0 (LiveStats_GetClanTagFeature), 005a2020 (rank from LiveStats_GetXp), 004b9400 (PLEVEL), 006d5740
    // (codPoints): 0 without all stats.
    static int LiveStats_GetClanTagFeature_desc(int controller) => 0;   // 00493ca0: the clan tag feature count; NOT RETAIL: no clan service (0)
    static int LiveStats_GetRank_desc(int controller) =>
        LiveStorage_DoWeHaveAllStats_desc(controller) ? CL_GetRankForXp_NotRetail((int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("RANKXP", E.liveStatsBuffer_notRetail)) : 0;   // 005a2020: rank of the stats' XP
    static int LiveStats_GetPrestige_desc(int controller) =>
        LiveStorage_DoWeHaveAllStats_desc(controller) ? (int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", E.liveStatsBuffer_notRetail) : 0;   // 004b9400
    static int LiveStats_GetCodPoints_desc(int controller) =>
        LiveStorage_DoWeHaveAllStats_desc(controller) ? (int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("CODPOINTS", E.liveStatsBuffer_notRetail) : 0;   // 006d5740

    // t6mp 006610d0 / 0042acb0: the stats' probation tests: false without all stats.
    static bool LiveStats_Probation_desc(int controller, int gameMode) =>
        false;   // NOT RETAIL: the local stats carry no probation (as the Engine.Probation* stand-ins)

    // t6mp 00548e30: LiveStats_GetSkillAndVariance(controller, &skill, &variance): skill = 0.0, variance = 1.0; the rest
    // needs all stats.
    static void LiveStats_GetSkillAndVariance_desc(int controller, uint skill, uint variance)
    {
        M.WF32(skill, 0.0f);
        M.WF32(variance, 1.0f);
        // The stats' skill / variance (the matchmaking rating) are not kept locally: the defaults above (skill 0, variance 1) stand.
    }

    /// <summary>t6mp 0048eb50: a voice capture device exists (02b6ed60 != 0). The voice device is the sound system's
    /// (SND_InitAfterGlobals' capture device, not part of the port): none.</summary>
    static bool Voice_HeadsetPresent_desc() => false;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00548990: the map packs we have (the content-pack registry, ContentPacks.cs).
    // ---------------------------------------------------------------------------------------------------------------
    static int Content_GetAvailableMapPackFlags_desc() => LuiCodContent.Content_GetAvailableMapPackFlags();

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f0970 [EAX = party] (descriptive Party_ComputeAffinityBits_desc(controller, &bits)): bits = 0; for each of
    // the 18 members with a non-zero xuid, bit i when 0042f0f0(controller, xuid) (the controller's clan / friends
    // records at 02f1eb60 + controller * 0x10fe8: count +0x10fe0, xuids at +8 stride 0xe8, filled by the Demonware
    // clan fetch) finds it. Offline the count is 0.
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_ComputeAffinityBits_desc(uint party, int controller, uint bits)
    {
        _ = party;
        _ = controller;
        M.W32(bits, 0);
    }

    // t6mp 00485dd0(controller, 1): the clan data's valid byte (02fbd37d + controller * 0x284e0 + 0xc403 for kind 1),
    // written only by the Demonware clan fetch: false offline.
    static bool ClanData_IsValid_desc(int controller)
    {
        _ = controller;
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004fcb00: Live_UserGetName(controller, buf, size): buf cleared (size bytes); 004fea00(buf, min(size, 0x10),
    // 0) (the Steam persona name, SteamFriends()->GetPersonaName, else "%llx" of the Steam ID); with a logged-on Steam
    // user in sign-in state 2 and an empty Live gamertag, the name is copied there. Returns true. The Steam user is the
    // host's (IT6SteamUser): the Live user record's gamertag (03051c82) as the local sign-in (00924610) set it.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_UserGetName_desc(int controller, uint buf, int size)
    {
        if (controller != 0)
            throw new HksTrapException(0x004fcb00, $"s_winUserData[{controller}]: PC has one Live user record");
        MemZero(buf, size);
        MemStrncpyz(buf, Live_SteamUserName_desc(), Math.Min(size, 0x10));
        if (E.steamUserLoggedOn && E.liveSignInState == 2 && E.liveGamertag[0] == 0)
        {
            // 004fcb4d: the name is copied into the Live user's empty gamertag (as the local sign-in does, 00924610).
            byte[] name = new byte[0x10];
            Live_GetSteamUserName_desc(name, 0x10, false);
            LuiCodSeam.I_strncpyz(E.liveGamertag, LuiCStr.At(name), 0x20);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f4850 [EDI = party]: PartyHost_AssignTeam(memberIndex). No team for a party that is not team based
    // (+0x95a4) or not a game lobby, or when neither 004ae8f0 (a running server / the host preloading) nor the start
    // state (lobbyFlags & 0xfc == 0x10) holds and the session is online: 0. Online: a member sharing the machine
    // (0056f110) or the private party (+0xdc against the session ID / g_noPrivatePartyId) keeps that member's allowed
    // team (a remote member: trap). Otherwise the member's team (+0xf8..+0x100) cleared and PartyHost_GetSmallestTeam
    // (006fae70).
    // ---------------------------------------------------------------------------------------------------------------
    static int PartyHost_AssignTeam(uint party, int memberIndex)
    {
        if (M.U8(party + 0x95a4) == 0 || PartyId(party) != 0)
            return 0;
        if (!Session_SkipStartPartyComplete_desc() && (M.U8(party + 0x9620) & 0xfc) != 0x10 && Live_IsOnlineModeEnabled())
            return 0;
        if (Live_IsOnlineModeEnabled())
            throw new HksTrapException(0x007f489c, "PartyHost_AssignTeam online: the same-machine / private-party teams");
        uint member = Member(party, memberIndex);
        M.W32(member + 0xf8, 0);
        M.W32(member + 0xfc, 0);
        M.W32(member + 0x100, 0);
        return PartyHost_GetSmallestTeam(party);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fae70: PartyHost_GetSmallestTeam(party): the smallest member count of an allowed team (00431d00); the
    // allowed teams 1..8 (005cf910(party, team, 0)) with that count or fewer (006e6fa0) are candidates; irand(0,
    // candidates) picks one (the n-th candidate in team order); no pick -> 0.
    // ---------------------------------------------------------------------------------------------------------------
    static int PartyHost_GetSmallestTeam(uint party)
    {
        int min = Party_SmallestTeamCount_desc(party);
        Span<bool> candidate = stackalloc bool[9];
        int candidates = 0;
        for (int team = 1; team <= 8; ++team)
        {
            candidate[team] = false;
            if (Party_TeamAllowed_desc(party, team, false) && Party_CountTeamMembers_desc(party, team) <= min)
            {
                candidate[team] = true;
                ++candidates;
            }
        }
        int pick = irand(0, candidates);
        int n = 0;
        for (int team = 1; team <= 8; ++team)
        {
            if (!candidate[team])
                continue;
            if (n == pick)
                return team;
            ++n;
        }
        return 0;
    }

    // t6mp 00431d00: the smallest member count over the allowed teams 1..8; 0 when none was allowed (0x7fffffff).
    static int Party_SmallestTeamCount_desc(uint party)
    {
        int min = 0x7fffffff;
        for (int team = 1; team <= 8; ++team)
        {
            if (!Party_TeamAllowed_desc(party, team, false))
                continue;
            int count = Party_CountTeamMembers_desc(party, team);
            if (min >= count)
                min = count;
        }
        return min == 0x7fffffff ? 0 : min;
    }

    // t6mp 006e6fa0: the members not hidden (004ef330: specialFlags bit 1) with status >= 3 on the team.
    static int Party_CountTeamMembers_desc(uint party, int team)
    {
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if ((M.U8(member + 0x11c) & 2) == 0 && M.U8(member) >= 3 && M.I32(member + 0xf8) == team)
                ++count;
        }
        return count;
    }

    // t6mp 005cf910: Party_TeamAllowed(party, team, spectatorOk): no allowed-team mask (+0x95a0 == 0) -> team == 0;
    // team 9 (spectator) is refused unless spectatorOk or session mode 0; else bit `team` of the mask.
    static bool Party_TeamAllowed_desc(uint party, int team, bool spectatorOk)
    {
        uint mask = M.U32(party + 0x95a0);
        if (mask == 0)
            return team == 0;
        if ((spectatorOk || SessionModeIsMode(0)) && team == 9)
            return false;
        return (mask & (1u << team)) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007f4a00 [ESI = party]: PartyHost_SetAllowedTeams(gametype). A party (partyId != 0): mask (+0x95a0) |= 1.
    // A game lobby: teamBased (+0x95a4) = mp/gametypesTable.csv's column 8 for the gametype (the row by column 0, 004ebd80)
    // != "NO"; mask = 0; not team based: mask = 1; else bits 1 .. teamCount (setting 4, 006c43c0) each set (at most 8);
    // then setting 2 set -> mask |= 0x200.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_SetAllowedTeams(uint party, ReadOnlySpan<byte> gametype)
    {
        if (PartyId(party) != 0)
        {
            M.W32(party + 0x95a0, M.U32(party + 0x95a0) | 1);
            return;
        }
        M.W8(party + 0x95a4, 0);
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/gametypesTable.csv"u8));
        byte[] value = StringTable_Lookup_desc(table, 0, gametype, 8);
        bool teamBased = !value.AsSpan().SequenceEqual("NO"u8);
        M.W8(party + 0x95a4, teamBased ? (byte)1 : (byte)0);
        M.W32(party + 0x95a0, 0);
        if (!teamBased)
        {
            M.W32(party + 0x95a0, 1);
        }
        else
        {
            uint teamCount = E.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4);
            uint bit = 2;
            for (int team = 0; team < teamCount && team + 1 <= 8; ++team)
            {
                M.W32(party + 0x95a0, M.U32(party + 0x95a0) | bit);
                bit = bit << 1 | bit >> 31;
            }
        }
        if (E.GametypeSettings.Com_GametypeSettings_GetSettingUInt(2) != 0)
            M.W32(party + 0x95a0, M.U32(party + 0x95a0) | 0x200);
    }

    // t6mp 004ebd80: StringTable_Lookup(table, comparisonColumn, value, valueColumn): the row by 006d1330(table,
    // comparisonColumn, value, -1, 0, -1, 0); the cell, or "" (00c18f98) for a NULL table / out-of-range row or column /
    // a NULL cell.
    static byte[] StringTable_Lookup_desc(T6.Content.Ui.T6StringTable table, int comparisonColumn, ReadOnlySpan<byte> value, int valueColumn)
    {
        int row = LuiCodSeam.LUI_CoD_T0Seam_StringTableLookupRowNumForValues(table, comparisonColumn, LuiCStr.Copy(value), -1,
                                                                            LuiCStr.Null, -1, LuiCStr.Null);
        return table.GetColumnValueForRow(row, valueColumn);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00436c80: PartyHost_MemberInfoChanged(party, memberIndex): only while hosting (0050ef60): hostData +0x9534 =
    // now; PartyHost_MarkMemberInfoDirty (005be7b0); PartyHost_SetAllowedTeams(ui_gametype); party_playerCount; online:
    // the matchmaking info (Live_SetTeamSizeRange / 005b0d00 / 004fffd0, Demonware); party_mapname (0064b310) and
    // party_gametype (006416b0); PartyHost_FindSubparties (00632760(party, 1, subparties, &count)) and the subparty
    // indices (007f47e0); then LUI_CoD_SystemNeedsUpdate(primary, partyId == 0 ? 1 : 0).
    // t6mp 004422d0: PartyHost_GamestateChanged(party, reason): the same, with both hostData times (+0x9530 /
    // +0x9534) stamped instead of the dirty mark, PartyHost_ValidateTeams (005fe270) before the names, and the
    // members' heartbeats (+0xc / +0x14 of every member with status > 3) cleared after the subparties.
    // ---------------------------------------------------------------------------------------------------------------
    public static void PartyHost_MemberInfoChanged(uint party, int memberIndex)
    {
        if (!Party_AreWeHost(party))
            return;
        M.W32(party + 0x9534, Now());
        PartyHost_MarkMemberInfoDirty(party, memberIndex);
        PartyHost_SetAllowedTeams(party, Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        Party_SetPlayerCountDvar_desc(party);
        PartyHost_SetMatchmakingInfo_desc(party);       // 004fffd0 / 005b0d00: online only (Party.Private.cs)
        Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
        Party_SetGametypeName_desc(Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        PartyHost_FindSubparties(party, 1, party + 0x7a80, party + 0x9324);
        PartyHost_UpdateSubpartyIndex(party);
        LUI_CoD_SystemNeedsUpdate(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), PartyId(party) == 0 ? 1 : 0);
    }

    public static void PartyHost_GamestateChanged(uint party)
    {
        if (!Party_AreWeHost(party))
            return;
        M.W32(party + 0x9534, Now());
        M.W32(party + 0x9530, Now());
        PartyHost_SetAllowedTeams(party, Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        Party_SetPlayerCountDvar_desc(party);
        PartyHost_SetMatchmakingInfo_desc(party);       // online only (Party.Private.cs)
        PartyHost_ValidateTeams(party);
        Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
        Party_SetGametypeName_desc(Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
        PartyHost_FindSubparties(party, 1, party + 0x7a80, party + 0x9324);
        PartyHost_UpdateSubpartyIndex(party);
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) > 3)
            {
                M.W32(member + 0xc, 0);
                M.W32(member + 0x14, 0);
            }
        }
        LUI_CoD_SystemNeedsUpdate(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), PartyId(party) == 0 ? 1 : 0);
    }

    static void LUI_CoD_SystemNeedsUpdate(int controller, int system) => Lui.Lui.LUI_CoD_SystemNeedsUpdate(controller, system);

    // t6mp 005be7b0: PartyHost_MarkMemberInfoDirty(party, memberIndex): every member with status >= 2 gets bit
    // memberIndex of its +4 word cleared (member +0x20c - 0x208 = +4).
    static void PartyHost_MarkMemberInfoDirty(uint party, int memberIndex)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2)
                M.W32(member + 4, M.U32(member + 4) & ~(1u << memberIndex));
        }
    }

    // t6mp 006c32b0: party_playerCount (012a69e0) = 004cfde0(party).
    static void Party_SetPlayerCountDvar_desc(uint party) => SetInt("party_playerCount"u8, Party_CountMembersIfActive_desc(party));

    // t6mp 0064b310: party_mapname (012a6a00) = UI_GetMapDisplayName(map) (00530160, UiServerBrowser.cs).
    static void Party_SetMapName_desc(ReadOnlySpan<byte> map) =>
        SetString("party_mapname"u8, UI_GetMapDisplayName(map).Bytes);

    // t6mp 006416b0: party_gametype (012a69f8) = 0044c300(gametype, NULL) (UiServerBrowser.cs).
    static void Party_SetGametypeName_desc(ReadOnlySpan<byte> gametype) =>
        SetString("party_gametype"u8, UI_GetGameTypeDisplayName(gametype).Bytes);

    internal static ReadOnlySpan<byte> CStrOf(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s : s.AsSpan(0, n);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005fe270: PartyHost_ValidateTeams(party): hosting and offline only; each member with status >= 3 whose team
    // (+0xf8) is not allowed (005cf910 with its +0x3b byte... the byte +0x3b = member +0x300 - 0xcd - 0x208 + ...)
    // gets a new team (PartyHost_AssignTeam: +0xf8 / +0xfc, +0x100 = 0) and PartyHost_MemberInfoChanged.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_ValidateTeams(uint party)
    {
        if (!Party_AreWeHost(party) || Live_IsOnlineModeEnabled())
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3)
                continue;
            if (Party_TeamAllowed_desc(party, M.I32(member + 0xf8), M.U8(member + 0x2b) != 0))
                continue;
            int team = PartyHost_AssignTeam(party, i);
            M.W32(member + 0xf8, team);
            M.W32(member + 0xfc, team);
            M.W32(member + 0x100, 0);
            PartyHost_MemberInfoChanged(party, i);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00632760: PartyHost_FindSubparties(party, flags, subparties, &count). The 19 subparties (0x1758) cleared,
    // count 0. The member indices 0..17 sorted (the CRT qsort 00a730f0, comparator 007f4740 through 012bd650 = party:
    // active members (status 3, not hidden) by skill +0xf0 ascending, the others FLT_MAX); rank[sorted[k]] = k + 1.
    // Each member with status > 2 and not hidden (004ef330) joins the first subparty holding a member it matches --
    // flags 1: the same private-party id (+0xdc) unless it is the session's own ID or g_noPrivatePartyId and differs
    // from that member's; 2: shared affinity bits (+0x98); 4: the same league team (+0x128); 8: the same non-zero team
    // (+0xf8) -- else a new subparty (count + 1). The subparty member slot {memberIndex, &gamertag, +0x104, +0x98}
    // (+ count * 0x10), count (+0x134) + 1, rank sum (+0x13c) += rank, skill sum (+0x138) += skill, the smallest
    // positive searchStartUTC (+0x140) and the score sum (+0x144) += +0x108.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_FindSubparties(uint party, int flags, uint subparties, uint countAddress)
    {
        MemZero(subparties, 0x1758);
        M.W32(countAddress, 0);
        uint mark = Hks.Hks.CStackMark();
        uint sorted = Hks.Hks.CStackAlloc(0x48);
        for (int i = 0; i < 0x12; ++i)
            M.W32(sorted + (uint)i * 4, i);
        Span<int> rank = stackalloc int[0x12];
        Hks.Hks.hks_qsort(sorted, 0x12, 4, (a, b) => PartyHost_CompareSkill_desc(party, a, b));
        for (int k = 0; k < 0x12; ++k)
            rank[M.I32(sorted + (uint)k * 4)] = k + 1;
        Hks.Hks.CStackRelease(mark);
        uint sessionId = PartySession(party) + 9;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) <= 2 || (M.U8(member + 0x11c) & 2) != 0)
                continue;
            int count = M.I32(countAddress);
            int s = 0;
            for (; s < count; ++s)
            {
                uint sub = subparties + (uint)s * 0x14c;
                int members = M.I32(sub + 0x134);
                bool joined = false;
                for (int j = 0; j < members; ++j)
                {
                    int other = M.I32(sub + (uint)j * 0x10);
                    uint otherMember = Member(party, other);
                    if ((flags & 1) != 0)
                    {
                        bool notSessionId = !M.Bytes(member + 0xdc, 8).SequenceEqual(M.Bytes(sessionId, 8));
                        bool notNoParty = !M.Bytes(member + 0xdc, 8).SequenceEqual(new byte[8]);
                        bool same = M.Bytes(member + 0xdc, 8).SequenceEqual(M.Bytes(otherMember + 0xdc, 8));
                        if (notSessionId && notNoParty && same)
                        {
                            joined = true;
                            break;
                        }
                    }
                    if ((flags & 2) != 0 && (M.U32(member + 0x98) & M.U32(sub + (uint)j * 0x10 + 0xc)) != 0)
                    {
                        joined = true;
                        break;
                    }
                    if ((flags & 4) != 0 && M.U32(member + 0x128) == M.U32(otherMember + 0x128) &&
                        M.U32(member + 0x12c) == M.U32(otherMember + 0x12c))
                    {
                        joined = true;
                        break;
                    }
                    if ((flags & 8) != 0 && M.I32(member + 0xf8) == M.I32(otherMember + 0xf8) && M.I32(member + 0xf8) != 0)
                    {
                        joined = true;
                        break;
                    }
                }
                if (joined)
                    break;
            }
            if (s == count)
                M.W32(countAddress, count + 1);
            uint target = subparties + (uint)s * 0x14c;
            int n = M.I32(target + 0x134);
            uint slot = target + (uint)n * 0x10;
            M.W32(slot, i);
            M.W32(slot + 0xc, M.U32(member + 0x98));
            M.W32(slot + 8, M.U32(member + 0x104));
            M.W32(slot + 4, member + 0x40);
            M.W32(target + 0x134, n + 1);
            M.W32(target + 0x13c, M.I32(target + 0x13c) + rank[i]);
            M.WF32(target + 0x138, M.F32(member + 0xf0) + M.F32(target + 0x138));
            int searchStart = M.I32(member + 0x134);
            int current = M.I32(target + 0x140);
            if (current == 0 || (searchStart > 0 && searchStart < current))
                M.W32(target + 0x140, searchStart);
            M.W32(target + 0x144, M.I32(target + 0x144) + M.I32(member + 0x108));
        }
    }

    // t6mp 007f4740: the FindSubparties comparator over 012bd650's members: a member is active with status 3 and not
    // hidden; skill (+0xf0) of an active one, else FLT_MAX; -1 / 1 / 0 by comiss.
    static int PartyHost_CompareSkill_desc(uint party, uint a, uint b)
    {
        uint ma = Member(party, M.I32(a));
        uint mb = Member(party, M.I32(b));
        bool activeA = M.U8(ma) == 3 && (M.U8(ma + 0x11c) & 2) == 0;
        bool activeB = M.U8(mb) == 3 && (M.U8(mb + 0x11c) & 2) == 0;
        float skillA = activeA ? M.F32(ma + 0xf0) : float.MaxValue;
        float skillB = activeB ? M.F32(mb + 0xf0) : float.MaxValue;
        if (skillB > skillA)
            return -1;
        if (skillA > skillB)
            return 1;
        return 0;
    }

    // t6mp 007f47e0 [EDI = party]: PartyHost_UpdateSubpartyIndex: each subparty's members get their subparty index at
    // member +0x1c (party + 0x224 + memberIndex * 0x148).
    static void PartyHost_UpdateSubpartyIndex(uint party)
    {
        int count = M.I32(party + 0x9324);
        for (int s = 0; s < count; ++s)
        {
            uint sub = party + 0x7a80 + (uint)s * 0x14c;
            int members = M.I32(sub + 0x134);
            for (int j = 0; j < members; ++j)
                M.W32(Member(party, M.I32(sub + (uint)j * 0x10)) + 0x1c, s);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005030f0: PartyHost_ResetState(party, controller): the client timeouts (00645670); Live_SetMapPacks;
    // party_maxplayers = the session's two slot counts (005548b0 +0x54 public + 0062c4c0 +0x50 private); party_hostname
    // = the host's gamertag; with a presence session Live_SetCurrentGametype (0042e800(1) first, the PC guest stub);
    // firstLobby (+0x955a) = 0, countDownTimeLeft (+0x9608) = 0, party_playerCount; PartyHost_GamestateChanged
    // (004422d0 "ResetState"); cls.xnaddrs (011d0814, 0x25 each) = every member's xnaddr (+0xb0); each member with status
    // > 2 marked dirty; votePossible = 1 unless 2; vetoPassTime = 0; a game lobby: Live_SetLobbyPresence and, hosting
    // in game mode 3, wagerTime = now and lobbyFlags state 0x40, else lobbyFlags state 4 (00b54210 / 00495c20: the
    // anti-tamper probes); a party whose lobby is not running in party: Live_SetPartyPresence. lastMemberUpdateTime[0] =
    // memberUpdateInterval[0] = 0; currentHost's packet times (+0x9494 / +0x9490) = now.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_ResetState(uint party, int controller)
    {
        PartyHost_ResetClientTimeouts(party);
        Live_SetMapPacks(M.I32(party + 0x95d0));
        uint session = PartySession(party);
        SetInt("party_maxplayers"u8, M.I32(session + 0x54) + M.I32(session + 0x50));
        SetString("party_hostname"u8, MemCStr(Member(party, HostNum(party)) + 0x40));
        if (M.U32(party + 4) != 0)
            Live_SetCurrentGametype();
        M.W8(party + 0x955a, 0);
        M.W32(party + 0x9608, 0);
        Party_SetPlayerCountDvar_desc(party);
        PartyHost_GamestateChanged(party);
        for (int i = 0; i < 0x12; ++i)
            E.clsXnaddrs[i] = M.Bytes(Member(party, i) + 0xb0, 0x25).ToArray();
        for (int i = 0; i < 0x12; ++i)
        {
            if (M.U8(Member(party, i)) > 2)
                PartyHost_MarkMemberInfoDirty(party, i);
        }
        if (M.U8(party + 0x9558) != 2)
            M.W8(party + 0x9558, 1);
        M.W32(party + 0x9540, 0);
        if (PartyId(party) == 0)
        {
            Live_SetLobbyPresence(controller);
            byte flags = M.U8(party + 0x9620);
            if (M.I32(party + 0x9584) != 0 && GameModeIsMode(3))
            {
                M.W32(party + 0x959c, Now());
                if (flags != ((flags & 0x43) | 0x40))
                    M.W8(party + 0x9620, (byte)((flags & 3) | 0x40));
            }
            else if (flags != ((flags & 7) | 4))
            {
                M.W8(party + 0x9620, (byte)((flags & 3) | 4));
            }
        }
        else if (!(M.I32(g_lobbyData + 0x9590) == 1 && M.I32(g_lobbyData + 0x958c) != 0))
        {
            Live_SetPartyPresence(controller);
        }
        M.W32(party + 0x957c, 0);
        M.W32(party + 0x9580, 0);
        M.W32(party + 0x9494, Now());
        M.W32(party + 0x9490, Now());
    }

    // t6mp 00645670: PartyHost_ResetClientTimeouts(party): every member with status >= 2: lastPacketTime (+8) = now,
    // +0x10 = 0; hostData.initialAckComplete (+0x955e) = 0.
    static void PartyHost_ResetClientTimeouts(uint party)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2)
            {
                M.W32(member + 8, Now());
                M.W32(member + 0x10, 0);
            }
        }
        M.W8(party + 0x955e, 0);
    }

    // t6mp 004b9a70: PartyHost_ClearMembers(party): every member (0x148) and memberLeagueData (0xe8) zeroed.
    static void PartyHost_ClearMembers(uint party)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            MemZero(Member(party, i), 0x148);
            MemZero(party + 0x6798 + (uint)i * 0xe8, 0xe8);
        }
    }

    // t6mp 00436e00: the host member (hostNum) with status >= 3 and a loopback address (006d37b0) is cleared (member and
    // league data).
    static void Party_ClearLocalHostMember_desc(uint party)
    {
        int hostNum = HostNum(party);
        uint member = Member(party, hostNum);
        if (M.U8(member) < 3 || !Party_MemberIsLocal_desc(member))
            return;
        MemZero(member, 0x148);
        MemZero(party + 0x6798 + (uint)hostNum * 0xe8, 0xe8);
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>cls.xnaddrs (011d0814, 18 x 0x25): the party's members' XNADDRs (PartyHost_ResetState).</summary>
    public readonly byte[][] clsXnaddrs = [.. Enumerable.Range(0, 0x12).Select(_ => new byte[0x25])];

    /// <summary>s_winUserData[0].xuid (03051ca8) and gamertag (03051c82, 0x20): the local sign-in's (00924610).</summary>
    public ulong liveXuid;
    public byte[] liveGamertag = new byte[0x20];
}
