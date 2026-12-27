using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O6 (Docs/T6OnlinePlan.md section 16): public matchmaking, the MEMORY half (the pure half and the evidence tags are PartyMatchmaking.cs).
//
//   Find Match: "xstartpartyhost" (CL_Live_StartPartyHost 0066caf0, the client's game-lobby start; the O5 notes show the online menu's Lua reaches it after
//   "xstartprivateparty") in an online public match (game mode 0) no longer hosts at once. The prober searches first (PROBER_SEARCH, mode 1):
//       state 1 WAITING_FOR_HOSTS (a findSessions pass over the engine's search, the distance widening one step per pass)
//       -> QoS (ping estimates) -> 3 QOS_COMPLETE (the ProbeSorter's best host first) -> 4 ASSOCIATING (the engine session join)
//       -> 5 HANDSHAKING (the O4 joinParty / partyaccept / memberJoin protocol over the party channel) -> 0xf ALL_IN -> Party_RunFrame's verdict 3 (005afb00)
//       finishes the join; a refused host is blacklisted and the next one tried;
//       no host left (state 8 SEARCH_EXHAUSTED, verdict 4) -> our own lobby is hosted (retail NEWLOBBY on a miss: PartyHost_StartParty) and stays advertised.
//   The merge search of a hosted lobby (Party_RunFrame 005caaa0 -> 004a1ba0, PROBER_MERGE, mode 2): a lobby that is alone and short of players searches for a
//   bigger lobby every party_mergingJitter and moves into it (T6MergeRule).
// The retail prober states 3..7, 9, 0xa (0056b360's remote-host arms) are not readable (the client's body is the recomp's "not transcribed" trap, t6mp .text is
// encrypted): the state machine is the recomp's system-link join (cl_systemlink_join.cpp [recomp]) extended with the search states [I].
// NOT RETAIL: everything marked so; the prober's host list lives in managed memory (T6Prober), the retail memory keeps the scalars (state, mode, host count,
// controller, party id, party to notify, map packs, required flags, start time).
// A private party WITH remote members (retail wire): Party.ProberGroup.cs (masterreq / masterreply, the members follow the leader). Not here: a leader that HOSTS after a miss (PartyClient_HandleNewLobby only
// records it): a party that has remote members hosts its lobby directly as before; go / match start (O7); the lobby's host migration (O8).
// ============================================================================

/// <summary>The matchmaking state of one <see cref="LuiCodEngine"/> (NOT RETAIL storage).</summary>
internal sealed class PartyMatchState
{
    /// <summary>The search / merge in progress (retail: s_partyProber's host list and states).</summary>
    public T6MatchSearch? Search;
    public readonly T6SessionHistory History = new();
    public int Controller;
    /// <summary>The lobby start the search was started for (the host arm after a miss).</summary>
    public int HostFlags;
    public bool HostSilent;
    public int HandshakeAt;
    /// <summary>Retail wire: when the association with the chosen host started (STATE_ASSOCIATING).</summary>
    public int AssociateAt;
    /// <summary>Retail wire: the game host peer of the joined session (currentHost.sessionInfo) the go connects to.</summary>
    public OnlineUserId? CurrentHostUser;
    /// <summary>Retail wire: the go's connect waits for the map preload.</summary>
    public string? PendingGoEndpoint;
    /// <summary>A merge left our own lobby (the host arm must run again when the merge fails).</summary>
    public bool MergeLeft;
    /// <summary>NOT RETAIL storage of currentHost.isDedicated (+0x94ac) for the lobby we joined as a client: the host's QoS "dedicated" flag (accepted.isDedicated = host.flags &amp; 4, cl_party_matchmaking.cpp:539).</summary>
    public bool JoinedDedicated;
    /// <summary>The merge search in progress started from a dedicated lobby we are a client of (MergeFrame's onDedicated arm) rather than from a lobby we host.</summary>
    public bool MergeFromDedicated;
    /// <summary>The engine session of the lobby we joined as a client.</summary>
    public OnlineSessionId? JoinedLobby;
    public int LastMemberCount = -1;
    /// <summary>The join's refusal text is not shown as an error popup: the prober tries the next host.</summary>
    public bool SuppressJoinErrors;
    public int SearchesStarted, Misses, MergesStarted, JoinsSucceeded, JoinsFailed;
    public string LastFailure = "";
    /// <summary>Retail wire: the group move of a private party's leader (the prober's partyToNotify has remote members): the host's party-channel handshake is the prober's own (Party.ProberGroup.cs).</summary>
    public PartyGroupMove? Group;
    /// <summary>Retail wire: a private party's member told by its leader's "masterreq" to follow it into a lobby (prober states 9 / 0xa / 0xb / 0xc, then go).</summary>
    public PartyMemberFollow? Follow;

    // ---- seams (tests) -----------------------------------------------------------------------------------------------------
    public T6MatchSearchOptions? Options;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the matchmaking state (O6).</summary>
    public readonly PartyMatchState partyMatch_notRetail = new();
}

internal static partial class LuiCodParty
{
    static PartyMatchState PM => E.partyMatch_notRetail;

    // =================================================================================================================
    // Helpers
    // =================================================================================================================

    /// <summary>
    /// Live_CurrentDesiredLobbyMapPackFlags 004ee890 [recomp-unproven]: the packs the whole party in the lobby (when in party, else the private party) owns, restricted to the packs
    /// the playlist's maps use, plus the base packs (MP: 6, Zombies: 2).
    /// </summary>
    internal static int Live_CurrentDesiredLobbyMapPackFlags_desc(int playlistId)
    {
        uint party = Party_IsRunning(g_lobbyData) && M.I32(g_lobbyData + 0x958c) != 0 ? g_lobbyData : g_partyData;
        int used = LuiCodPlaylists.Ui().Playlists.GetMapPacksUsedByPlaylist(playlistId);
        int full = Party_FullPartyMapPackFlags_desc(party);
        int bytePart = (~(byte)E.sessionModeState) & 0x10;
        return (full & used) | ((bytePart | 8) >> 2);
    }

    /// <summary>Party_GetPartyAverageSkill 004fc7b0 [recomp-unproven]: the mean skillRating (+0xf0) of the members with status 3, 0 without any.</summary>
    internal static float Party_GetPartyAverageSkill_desc(uint party)
    {
        float sum = 0.0f;
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) != 3)
                continue;
            sum += M.F32(member + 0xf0);
            ++count;
        }
        return count == 0 ? 0.0f : sum / count;
    }

    /// <summary>004ff170's skill statement [recomp-unproven]: g_matchmakingInfo +0x15c = the average skill when it differs ("Setting skill to %f"), dirty.</summary>
    static void Live_SetSkill_NotRetail(float skill)
    {
        uint info = E.matchmakingInfo;
        if (info == 0 || M.F32(info + 0x15c) == skill)
            return;
        LuiCodSeam.Print($"Setting skill to {skill:F6}\n");
        M.WF32(info + 0x15c, skill);
        M.W32(info + 0x170, 1);
    }

    /// <summary>g_matchmakingInfo +0x140 (m_SHOW_IN_MATCHMAKING): Session_StartHost_Platform_DW 007db170 sets 1 at the create; PartyHost_Frame's intermission arm toggles it [recomp-unproven].</summary>
    static void Live_SetShowInMatchmaking_NotRetail(bool show)
    {
        uint info = E.matchmakingInfo;
        if (info == 0 || (M.I32(info + 0x140) != 0) == show)
            return;
        M.W32(info + 0x140, show ? 1 : 0);
        M.W32(info + 0x170, 1);
    }

    /// <summary>
    /// The lobby's matchmaking facts, set when a public lobby starts (the client's PartyHost_StartParty arm after the rules ran; the server's 00504df0 sequence
    /// Live_SetPlaylistNum(s_playlistId) [recomp-unproven]): the playlist file hash (the version both ends compare), the playlist number (+1000 in Zombies), "show in matchmaking",
    /// the skill. Netcode (0x82b), server type (1000), map packs and the team size are already kept by Live_Init / Live_SetCurrentGametype / Live_SetMapPacks /
    /// PartyHost_SetMatchmakingInfo.
    /// </summary>
    internal static void PartyMatch_PublishLobbyInfo_NotRetail(int controller)
    {
        var ui = LuiCodPlaylists.Ui();
        if (!ui.Playlists.HavePlaylists)
            return;
        PE.PlaylistVersion = PlaylistVersionOf(ui);
        Live_SetPlaylistVersion_NotRetail(controller);
        Live_SetPlaylistNum_NotRetail(controller, ui.Playlists.SelectedPlaylistId);
        // SV_SwitchPlaylists (recomp source_part127.cpp 0x1db): the lobby's map packs are the packs the playlist's maps use that the party owns, plus the base packs (MP 6, ZM 2) -- the
        // SAME definition the searcher compares with (Live_CurrentDesiredLobbyMapPackFlags): g_lobbyData.mapPackFlags and the matchmaking record's m_MAP_PACKS ("Setting map packs to %i").
        // The host arm's initial Content_GetKnownMapPackFlags (every pack the game knows) is not what a searcher can own, and AddHost drops a host whose packs it does not own.
        int desiredPacks = Live_CurrentDesiredLobbyMapPackFlags_desc(ui.Playlists.SelectedPlaylistId);
        Party_SetMapPackFlags_desc(g_lobbyData, desiredPacks);
        Live_SetMapPacks(desiredPacks);
        Live_SetShowInMatchmaking_NotRetail(true);
        Live_SetSkill_NotRetail(Party_GetPartyAverageSkill_desc(g_partyData));
    }

    static T6MatchSearchOptions PartyMatch_Options() => PM.Options ?? new T6MatchSearchOptions
    {
        NextTaskDelayMs = DvarIntOr("searchSessionNextTaskDelay", 1000),
        MaxSearchMs = DvarIntOr("searchSessionMaxIntervalTime", 30) * 1000,
        DefaultPingMs = DvarIntOr("qosMaxAllowedPing", 300),
    };

    static T6ProbeDvars PartyMatch_ProbeDvars() => new()
    {
        QosMaxAllowedPing = DvarIntOr("qosMaxAllowedPing", 300),
        QosPreferredPing = DvarIntOr("qosPreferredPing", 150),
        SearchGeoMin = DvarIntOr("searchSessionGeoMin", 0),
        FilterDedicated = DvarBoolOr("tu13_filterdedicatedserverresults", false),
        DedicatedGeoMin = DvarIntOr("searchSessionDedicatedGeoMin", 1),
        DedicatedMaxPing = DvarIntOr("searchSessionDedicatedMaxPing", 150),
        EnforceMapPacks = DvarBoolOr("tu10_searchSessionIgnoreMapPacks", true),
    };

    static T6MatchCriteria PartyMatch_Criteria(int playlistId, int partySize)
    {
        bool zombies = (E.sessionModeState & 0x10) != 0;
        return new T6MatchCriteria
        {
            Zombies = zombies,
            PlaylistVersion = PE.PlaylistVersion,
            PlaylistNumber = zombies ? playlistId + 1000 : playlistId,
            PartySize = Math.Max(1, partySize),
            RequireEmpty = DvarBoolOr("searchSessionIsEmpty", false),
            RetailQuery = T6RetailWire.Enabled ? () => T6RetailMatchQuery.Setup(PartyRetail_QueryInputs()) : null,
        };
    }

    // The prober memory (retail s_partyProber 012be3c8): the scalars the retail readers use.
    static void PartyMatch_SetProberMemory(T6MatchSearch search, int controller, int mapPacks)
    {
        uint prober = s_partyProber;
        M.W32(prober + 0x1db4, (int)search.Mode);
        M.W32(prober + 0x1dbc, controller);
        M.W32(prober + 0x1dc0, 0);                       // partyId 0: the game lobby
        M.W32(prober + 0x1dc4, g_partyData);             // partyToNotify
        M.W32(prober + 0x1dcc, 0);
        M.W32(prober + 0x1dd0, mapPacks);
        M.W32(prober + 0x1dd4, 0);
        M.W32(prober + 0x1dd8, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + s_UTCOffset);
        M.W32(prober + 0x1f2c, -1);                      // hostIndex
        PartyMatch_MirrorProber(prober, search);
    }

    static void PartyMatch_MirrorProber(uint prober, T6MatchSearch search)
    {
        M.W32(prober + 0x1db0, search.Prober.HostCount);
        if (M.I32(prober + 0x1db8) != search.State)
            M.W32(prober + 0x1db8, search.State);
    }

    /// <summary>The prober goes idle (PartyProber_Clear 0050cf90's state / count statements) without touching the search object.</summary>
    static void PartyMatch_ProberIdle(int mode)
    {
        uint prober = s_partyProber;
        M.W32(prober + 0x1db0, 0);
        M.W32(prober + 0x1db8, 0);
        M.W32(prober + 0x1db4, mode);
    }

    /// <summary>PartyProber_Reset's hook: a search in progress is cancelled (its joined engine session left).</summary>
    static void PartyMatch_Reset_NotRetail()
    {
        var pm = PM;
        PartyGroup_Reset_NotRetail();
        if (pm.Search == null)
            return;
        pm.Search.Cancel();
        pm.Search = null;
        pm.MergeLeft = false;
        pm.MergeFromDedicated = false;
        pm.SuppressJoinErrors = false;
        PartyMatch_ProgressStop();
    }

    // =================================================================================================================
    // Find Match: the start
    // =================================================================================================================

    /// <summary>
    /// Whether the game lobby start searches before it hosts: an online public match (game mode 0) with the playlists loaded, a signed-in online facade and no remote private-party
    /// member (the group move needs "newlobby", not here). A Zombies public SOLO match (party_maxplayers 1, Party_GetStatus_ZombiePublicSoloMatch [recomp-unproven]) is hosted at once.
    /// </summary>
    static bool PartyMatch_ShouldSearch()
    {
        // NOT RETAIL: Find Match reached through the console (xstartprivateparty, xstartpartyhost: the scripted player, the online menu's Lua) starts from the private party's
        // "no game mode" state (E.gameModeState == 0); the public lobby's UI_SetupLobby (menu 0x10, game mode 0) runs only after the start. A start with NO game mode in an online
        // session is the public match; a set private (1) / splitscreen / wager / league / theater mode is not searched.
        if (Live_IsOnlineModeEnabled() && E.gameModeState == 0)
            SetGameMode(0, true);
        if (!Live_IsOnlineModeEnabled() || !GameModeIsMode(0))
        {
            LuiCodSeam.Print($"T6 matchmaking: no search before hosting (online mode {Live_IsOnlineModeEnabled()}, game mode 0x{E.gameModeState:x}, session mode 0x{E.sessionModeState:x})\n");
            return false;
        }
        if (EngineSession_Online() == null || !LuiCodPlaylists.Ui().Playlists.HavePlaylists)
        {
            LuiCodSeam.Print($"T6 matchmaking: no search before hosting (online facade {(EngineSession_Online() != null ? "ready" : "missing")}, playlists loaded {LuiCodPlaylists.Ui().Playlists.HavePlaylists})\n");
            return false;
        }
        if ((E.sessionModeState & 0x10) != 0 && DvarIntOr("party_maxplayers", 0) == 1)
            return false;
        if (Party_CountMembersEvenIfInactive(g_partyData) > Party_CountLocalMembers_desc(g_partyData))
        {
            // Retail wire: CL_Live_StartParty_f (005425d0, recomp cl_party_matchmaking.cpp:357-385) always starts the search with partyToNotify = &g_partyData; the remote members
            // follow the leader through the prober's masterreq (Party.ProberGroup.cs). NOT RETAIL (Ferrite wire): the group move needs the retail packets, the lobby is hosted directly.
            if (!T6RetailWire.Enabled)
            {
                LuiCodSeam.Print("T6 matchmaking: the private party has remote members; hosting the lobby directly (the group move needs the retail wire)\n");
                return false;
            }
            LuiCodSeam.Print($"T6 matchmaking: group search: the private party has {Party_CountMembersEvenIfInactive(g_partyData) - Party_CountLocalMembers_desc(g_partyData)} remote member(s) to bring along\n");
        }
        return true;
    }

    /// <summary>The prober search starts (PROBER_SEARCH): the lobby is awake and not in party, the prober reset (CL_Live_StartPartyHost's prefix ran).</summary>
    static void PartyMatch_StartSearch(int controller, int flags, bool silentFail)
    {
        var pm = PM;
        var online = EngineSession_Online()!;
        var ui = LuiCodPlaylists.Ui();
        int playlistId = ui.ValidatedPlaylistId(LuiCodSeam.Print);
        PE.PlaylistVersion = PlaylistVersionOf(ui);
        pm.Controller = controller;
        pm.HostFlags = flags;
        pm.HostSilent = silentFail;
        pm.MergeLeft = false;
        pm.MergeFromDedicated = false;
        int ownPacks = Live_CurrentDesiredLobbyMapPackFlags_desc(playlistId);
        var criteria = PartyMatch_Criteria(playlistId, Party_CountMembersEvenIfInactive(g_partyData));
        pm.Search = new T6MatchSearch(online, criteria, PartyMatch_Options(), pm.History, PartyMatch_ProbeDvars(), PNow, T6MatchMode.Search, minPlayers: 0, ownPacks);
        pm.Search.Log = LuiCodSeam.Print;
        PartyRetail_AttachSearchHooks(pm.Search, controller);
        ++pm.SearchesStarted;
        LuiCodSeam.Print($"T6 matchmaking: searching for a lobby of playlist {criteria.PlaylistNumber} (version {criteria.PlaylistVersion:x8})\n");
        pm.Search.Start();
        PartyMatch_SetProberMemory(pm.Search, controller, ownPacks);
        PartyMatch_ProgressEvent(1, 1, controller, 0, 0);
        MP.LobbyMerge = false;
    }

    /// <summary>
    /// The host arm: PartyHost_StartParty of the lobby (the end of CL_Live_StartPartyHost); after a search without a result this is the retail NEWLOBBY on a miss, the new lobby is advertised
    /// through the lobby's Match session (showmm 1).
    /// </summary>
    static void CL_Live_StartPartyHost_Host(int controller, int flags, bool silentFail)
    {
        Party_SetMapPackFlags_desc(g_lobbyData, Content_GetKnownMapPackFlags_desc());
        int publicSlots = DvarInt("party_maxplayers"u8);
        PartyHost_StartParty(g_lobbyData, controller, flags, 0, publicSlots - 0, silentFail);
    }

    // =================================================================================================================
    // The prober frame (0056b360's search states) and the verdicts (005afb00)
    // =================================================================================================================

    /// <summary>The prober frame of a search of ours (true: the states are ours, PartyProber_Frame returns).</summary>
    static bool PartyMatch_ProberFrame(uint prober, int controller)
    {
        var pm = PM;
        var search = pm.Search;
        if (search == null)
            return false;
        if (search.Mode == T6MatchMode.Merge && !pm.MergeLeft && !pm.MergeFromDedicated && search.State != T6MatchSearch.StateHandshaking &&
            Party_CountMembersEvenIfInactive(g_lobbyData) > Party_CountLocalMembers_desc(g_lobbyData))
        {
            // Somebody joined our lobby while it looked for a bigger one: it stays.
            LuiCodSeam.Print("T6 matchmaking: a player joined the lobby, merge search cancelled\n");
            search.Cancel();
            pm.Search = null;
            PartyMatch_ProgressStop();
            PartyMatch_ProberIdle(5);
            return true;
        }
        search.Frame();
        if (search.Mode == T6MatchMode.Merge && search.State == T6MatchSearch.StateAssociating && !pm.MergeLeft)
            PartyMatch_LeaveLobbyForMerge(controller);
        if (search.JoinReady)
            PartyMatch_BeginHandshake(search, controller);
        if (pm.Group != null)
            PartyGroup_Frame(search);                       // 0057b300 cases 5 / 0xd / 0xe of a group search (Party.ProberGroup.cs)
        else if (search.State == T6MatchSearch.StateHandshaking)
            PartyMatch_HandshakeFrame(search);
        PartyMatch_MirrorProber(prober, search);
        PartyMatch_ProgressFrame(search);
        return true;
    }

    /// <summary>The merge found a bigger lobby: our own lobby ends (the engine allows one Match session; the join retries until the leave completed).</summary>
    static void PartyMatch_LeaveLobbyForMerge(int controller)
    {
        PM.MergeLeft = true;
        LuiCodSeam.Print("T6 matchmaking: merging into another lobby\n");
        ++PM.MergesStarted;
        if (PM.MergeFromDedicated && PM.JoinedLobby is { } oldLobby)
        {
            // A dedicated lobby we are a client of: its engine session ends with the party (the engine allows one Match session); the join of the better lobby follows.
            EngineSession_Online()?.LeaveSession(oldLobby);
            PM.JoinedLobby = null;
            PM.JoinedDedicated = false;
            PM.CurrentHostUser = null;
        }
        Party_StopParty(g_lobbyData, false);
        Party_Awake(g_lobbyData, controller);
    }

    /// <summary>ASSOCIATING done (the engine session is joined): the joinParty protocol (O4) starts over the party channel; the engine's owner is the host.</summary>
    static void PartyMatch_BeginHandshake(T6MatchSearch search, int controller)
    {
        var pm = PM;
        var online = EngineSession_Online();
        var host = search.JoinedHost!;
        OnlineUserId? owner = host.Owner ?? online?.GetOwner(host.Id);
        // Retail wire: a retail host has no owner user; the party packets go to its game host peer (the platform's endpoint of the session: the security id, key and
        // common address PartyProber_Connect 0050daf0 turns into the host's netadr).
        if (T6RetailWire.Enabled && host.GameHost is { } gameHost)
            owner = gameHost.Id;
        var datagram = PartyNet_Datagram();
        if (online == null || datagram == null || owner is not { } hostUser || (online.UserId is { } me && me.Equals(hostUser)))
        {
            search.HostRefused("no host to talk to");
            ++pm.JoinsFailed;
            return;
        }
        if (T6RetailWire.Enabled)
        {
            // STATE_ASSOCIATING (0057b300, cl_party_matchmaking.cpp:355-364): the joinParty request goes out only when the connection to the host is complete
            // (dwGetConnectionTaskStatus); an error is "associate_failed" (HOST_FAILED). NOT RETAIL: an association that never completes ends after party_connectTimeout.
            switch (datagram.Association(hostUser))
            {
                case T6PartyAssociation.None:
                    datagram.BeginAssociate(hostUser);
                    pm.AssociateAt = PNow();
                    return;
                case T6PartyAssociation.Pending:
                    if (PNow() - pm.AssociateAt > DvarIntOr("party_connectTimeout", 10000))
                    {
                        pm.AssociateAt = 0;
                        search.HostRefused("associate_timeout");
                        ++pm.JoinsFailed;
                    }
                    return;
                case T6PartyAssociation.Failed:
                    pm.AssociateAt = 0;
                    search.HostRefused("associate_failed");
                    ++pm.JoinsFailed;
                    return;
            }
            // A private party with remote members: the prober's own handshake (005797e0 joinParty with every member's xuid), the lobby join comes after the members agreed.
            if (PartyGroup_IsGroupSearch())
            {
                PartyGroup_BeginHandshake(search, hostUser, datagram);
                return;
            }
        }
        if (!Party_IsRunning(g_lobbyData))
            Party_Awake(g_lobbyData, controller);
        pm.SuppressJoinErrors = true;
        if (!PartyClient_RequestJoin(g_lobbyData, controller, datagram.AddressOf(hostUser), PP.LocalMember?.Invoke()))
        {
            pm.SuppressJoinErrors = false;
            search.HostRefused("the join could not be sent");
            ++pm.JoinsFailed;
            return;
        }
        pm.JoinedLobby = host.Id;
        pm.JoinedDedicated = PartyMatch_HostIsDedicated(search);
        if (T6RetailWire.Enabled)
            pm.CurrentHostUser = hostUser;
        pm.HandshakeAt = PNow();
        search.BeginHandshake();
    }

    /// <summary>HANDSHAKING (cl_systemlink_join.cpp [recomp]: a timeout fails the host): accepted = in party and not joining; refused = the join failure of the O4 protocol.</summary>
    static void PartyMatch_HandshakeFrame(T6MatchSearch search)
    {
        var pm = PM;
        bool inParty = M.I32(g_lobbyData + 0x958c) != 0;
        bool joining = M.I32(g_lobbyData + 0x9588) != 0;
        if (inParty && !joining)
        {
            pm.SuppressJoinErrors = false;
            search.HostAccepted();
            return;
        }
        var side = Side(g_lobbyData);
        if (!joining && side.JoinFailure != null)
        {
            PartyMatch_RefuseHost(search, side.JoinFailureText ?? side.JoinFailure);
            return;
        }
        if (T6RetailWire.Enabled && side.JoinPhase == 1)
        {
            // STATE_HANDSHAKING (0057b300, cl_party_matchmaking.cpp:365-374): the joinParty request is repeated every 100 ms for one second; a host that has not answered then
            // is "handshake_timeout" (HOST_FAILED, the next host is tried).
            if (PNow() - pm.HandshakeAt < RetailHandshakeTimeoutMs)
            {
                if (PNow() - side.JoinSentAt >= RetailHandshakeResendMs)
                    PartyClient_SendJoinParty(g_lobbyData, side);
                return;
            }
            LuiCodSeam.Print("Have not heard from potential host, moving on\n");
            Party_StopParty(g_lobbyData, false);
            Party_Awake(g_lobbyData, pm.Controller);
            PartyMatch_RefuseHost(search, "handshake_timeout");
            return;
        }
        int limit = DvarIntOr("party_connectTimeout", 10000);
        if (PNow() - pm.HandshakeAt > limit + 5000)
        {
            Party_StopParty(g_lobbyData, false);
            Party_Awake(g_lobbyData, pm.Controller);
            PartyMatch_RefuseHost(search, "timeout");
        }
    }

    static void PartyMatch_RefuseHost(T6MatchSearch search, string reason)
    {
        var pm = PM;
        pm.SuppressJoinErrors = false;
        pm.LastFailure = reason;
        ++pm.JoinsFailed;
        pm.Group = null;                // 0057b300 case 6 HOST_FAILED: the members hear about the next host through the next masterreq
        pm.JoinedLobby = null;
        pm.JoinedDedicated = false;
        pm.CurrentHostUser = null;
        LuiCodSeam.Print($"T6 matchmaking: the host refused ({reason}); trying the next one\n");
        search.HostRefused(reason);
        var side = Side(g_lobbyData);
        side.JoinFailure = null;
        side.JoinFailureText = null;
        if (!Party_IsRunning(g_lobbyData))
            Party_Awake(g_lobbyData, pm.Controller);
    }

    /// <summary>Party_RunFrame verdict 3 (prober state 0xf, a host answered, 005afb00): the join is complete (the roster arrived); the prober goes idle.</summary>
    static bool PartyMatch_VerdictJoined(uint party)
    {
        var pm = PM;
        // The group move (Party.ProberGroup.cs): verdict 3 is 56acc0's "join the new lobby" (Party_JoinNewLobby 00569830), for the leader and for a following member.
        if (party == g_lobbyData && PartyGroup_VerdictJoinNewLobby())
            return true;
        if (pm.Search is not { State: T6MatchSearch.StateAllIn } || party != g_lobbyData)
            return false;
        LuiCodSeam.Print("T6 matchmaking: joined a lobby\n");
        ++pm.JoinsSucceeded;
        pm.Search = null;
        PartyMatch_ProgressStop();
        pm.MergeLeft = false;
        pm.MergeFromDedicated = false;
        PartyMatch_ProberIdle(5);                        // PROBER_CLIENT
        return true;
    }

    /// <summary>Party_RunFrame verdict 4 (state 8, the search is exhausted): a search hosts the lobby (NEWLOBBY on a miss); a merge that has not left keeps its lobby.</summary>
    static bool PartyMatch_VerdictExhausted(uint party)
    {
        var pm = PM;
        if (pm.Search is not { State: T6MatchSearch.StateSearchExhausted } search || party != g_lobbyData)
            return false;
        bool merge = search.Mode == T6MatchMode.Merge;
        pm.Search = null;
        PartyMatch_ProgressStop();
        PartyMatch_ProberIdle(0);
        if (merge && !pm.MergeLeft)
        {
            Party_ResetSessionSearchTime(g_lobbyData);
            return true;
        }
        pm.MergeLeft = false;
        pm.MergeFromDedicated = false;
        ++pm.Misses;
        LuiCodSeam.Print("T6 matchmaking: no lobby found, hosting one\n");
        CL_Live_StartPartyHost_Host(pm.Controller, pm.HostFlags, pm.HostSilent);
        return true;
    }

    /// <summary>Party_RunFrame verdict 5 (state 0x10): the find task failed ("MPUI_FIND_SESSION_FAILURE", 007dae40).</summary>
    static bool PartyMatch_VerdictError(uint party)
    {
        var pm = PM;
        if (pm.Search is not { State: T6MatchSearch.StateError } search || party != g_lobbyData)
            return false;
        LuiCodSeam.Print($"T6 matchmaking: the search failed: {search.LastError}\n");
        pm.Search = null;
        PartyMatch_ProgressStop();
        PartyMatch_ProberIdle(0);
        Live_DelayedComError("MPUI_FIND_SESSION_FAILURE"u8);
        return true;
    }

    // =================================================================================================================
    // The merge search (Party_RunFrame 005caaa0 -> 004a1ba0)
    // =================================================================================================================

    /// <summary>
    /// 005caaa0's predicate (the caller checked the online mode and the party id): no createHostSession / modifySession task (0054b040 / 005eb830), not dedicated, not state 0x10, 5000 ms
    /// since mergeData.timeSinceLastJoin (+0x9560), party_mergingEnabled. 004a1ba0's own conditions [I]: a hosted public-match lobby that has only local members and fewer than
    /// party_minplayers of them, no search running, and the jitter timer (+0x9564, Party_ResetSessionSearchTime) elapsed.
    /// </summary>
    static bool PartyMatch_MergeDue(uint party, out T6MergePlan plan)
    {
        plan = default;
        if (TaskManager2_CountTasksInProgress(task_modifySession) > 0 || TaskManager2_CountTasksInProgress(task_createHostSession) > 0)
            return false;
        if (DvarInt("dedicated"u8) != 0 || (M.U8(party + 0x9620) & 0xfc) == 0x10)
            return false;
        if (Now() - M.I32(party + 0x9560) < 5000 || !DvarBool("party_mergingEnabled"u8))
            return false;
        // NOT RETAIL: public matches only (game mode 0), as before. Retail's prober-free test (0057b6c0: mode 5 / idle / CLIENT_FAILED) is "no search, group move or follow of ours" here.
        var pm = PM;
        if (!GameModeIsMode(0) || pm.Search != null || pm.Group != null || pm.Follow != null)
            return false;
        bool hosting = Party_AreWeHost(party);
        bool onDedicated = PartyMatch_OnDedicatedLobby(party);
        int members = Party_CountMembersEvenIfInactive(party);
        // NOT RETAIL: a lobby WE HOST with remote members stays (the merge would have to move them); retail searches regardless of who is in it. The dedicated case has no such limit:
        // the private party's remote members follow the leader through the group move (Party.ProberGroup.cs).
        if (hosting && !onDedicated && members != Party_CountLocalMembers_desc(party))
            return false;
        // MergeFrame 0056e1a0 (recomp cl_party_matchmaking.cpp:629-684): partyToNotify must be a party we host and are in (the private party) for the dedicated case.
        uint notify = M.U32(party + 0x9624);
        bool notifyHost = notify != 0 && M.I32(notify + 0x9584) != 0 && M.I32(notify + 0x958c) != 0;
        var inputs = new T6MergeInputs(
            Joining: M.I32(party + 0x9588) != 0, Hosting: hosting, OnDedicated: onDedicated, NotifyIsHostInParty: notifyHost, Members: members,
            MinPlayers: DvarInt("party_minplayers"u8), DedicatedMergeMinPlayers: DvarInt("party_dedicatedMergeMinPlayers"u8),
            SearchInterval: DvarInt("party_searchInterval"u8), SubSearchInterval: DvarInt("party_subSearchInterval"u8),
            ProberFree: true, Now: Now(), LastSessionSearch: M.I32(party + 0x9564));
        if (T6MergePlanner.Decide(inputs) is not { } decided)
            return false;
        plan = decided;
        return true;
    }

    /// <summary>accepted.isDedicated = (host.flags &amp; 4) == 4 (cl_party_matchmaking.cpp:539): the QoS "dedicated" flag of the host being joined.</summary>
    static bool PartyMatch_HostIsDedicated(T6MatchSearch search) =>
        search.HostIndex >= 0 && search.HostIndex < search.Prober.HostCount && (search.Prober.Hosts[search.HostIndex].Flags & T6ProbeFlags.Dedicated) != 0;

    /// <summary>
    /// MergeFrame's onDedicated (0055fe50): the game lobby is in party on a dedicated host (g_lobbyData.inParty && currentHost.isDedicated, +0x958c / +0x94ac).
    /// NOT RETAIL storage: the port does not write currentHost.isDedicated (+0x94ac: its readers run the dedicated server's challenge, a trap), the dedicated flag of the host we
    /// joined (the QoS "dedicated" flag, accepted.isDedicated = host.flags &amp; 4 of cl_party_matchmaking.cpp:539) is kept in <see cref="PartyMatchState.JoinedDedicated"/>.
    /// </summary>
    static bool PartyMatch_OnDedicatedLobby(uint party) =>
        PM.JoinedDedicated && PM.JoinedLobby != null && M.I32(party + 0x958c) != 0 && M.I32(party + 0x9584) == 0;

    /// <summary>
    /// 0056e1a0 -> StartMerge (00578cd0, recomp cl_party_matchmaking.cpp:166): the merge search starts (PROBER_MERGE) with the plan's search mode, minPlayers and required flags
    /// ("Looking for a better session.."); the next one is scheduled at once (00567740 Party_ResetSessionSearchTime: now + random % party_mergingJitter).
    /// </summary>
    static void PartyMatch_StartMerge(uint party, int controller, T6MergePlan plan)
    {
        var pm = PM;
        LuiCodSeam.Print("Looking for a better session..\n");
        Party_ResetSessionSearchTime(party);
        var online = EngineSession_Online();
        var sessions = EngineSession_Coordinator(false);
        // The lobby's engine session: our own Match session (hosted lobby) or the dedicated lobby we joined (excluded from the results: "our own session").
        OnlineSessionId ownId;
        if (plan.OnDedicated)
        {
            if (pm.JoinedLobby is not { } joined)
                return;
            ownId = joined;
        }
        else if (sessions?.Get(OnlineSessionKind.Match) is { IsCreated: true } own)
        {
            ownId = own.Id;
        }
        else
        {
            return;
        }
        if (online == null || !LuiCodPlaylists.Ui().Playlists.HavePlaylists)
            return;
        var ui = LuiCodPlaylists.Ui();
        int playlistId = ui.Playlists.SelectedPlaylistId;
        PE.PlaylistVersion = PlaylistVersionOf(ui);
        int members = Party_CountMembersEvenIfInactive(party);
        int ownPacks = Live_CurrentDesiredLobbyMapPackFlags_desc(playlistId);
        var options = PartyMatch_Options();
        pm.Controller = controller;
        pm.MergeLeft = false;
        pm.MergeFromDedicated = false;
        pm.MergeFromDedicated = plan.OnDedicated;
        pm.Search = new T6MatchSearch(online, PartyMatch_Criteria(playlistId, plan.OnDedicated ? Party_CountMembersEvenIfInactive(g_partyData) : members), options, pm.History, PartyMatch_ProbeDvars(), PNow, T6MatchMode.Merge,
                                      minPlayers: plan.MinPlayers, ownPacks, ownMembers: members, ownSession: ownId, requiredFlags: plan.RequiredFlags, retailSearchMode: plan.SearchMode);
        pm.Search.Log = LuiCodSeam.Print;
        PartyRetail_AttachSearchHooks(pm.Search, controller);
        pm.Search.Start();
        PartyMatch_SetProberMemory(pm.Search, controller, ownPacks);
        PartyMatch_ProgressEvent(1, 1, controller, 0, 0);
        MP.LobbyMerge = true;
        LuiCodSeam.Print(plan.OnDedicated ? $"T6 matchmaking: searching for a better dedicated lobby than ours ({members} member(s), search mode {plan.SearchMode})\n"
                                          : "T6 matchmaking: searching for a lobby to merge into\n");
    }

    // =================================================================================================================
    // The Live frame's engine step
    // =================================================================================================================

    /// <summary>Per Live frame: the lobby we joined as a client is left on the engine when the party ended, and mergeData.timeSinceLastJoin follows the member count.</summary>
    static void PartyMatch_EngineFrame_NotRetail()
    {
        var pm = PM;
        PartyRetail_GoFrame();
        var online = EngineSession_Online();
        if (online == null)
        {
            pm.Search = null;
            pm.Group = null;
            pm.Follow = null;
            pm.JoinedLobby = null;
            pm.JoinedDedicated = false;
            pm.LastMemberCount = -1;
            return;
        }
        PartyGroup_EngineFrame_NotRetail(online);
        if (pm.JoinedLobby is { } id && pm.Search == null && pm.Follow == null)
        {
            bool client = M.I32(g_lobbyData + 0x958c) != 0 && M.I32(g_lobbyData + 0x9584) == 0;
            bool joining = M.I32(g_lobbyData + 0x9588) != 0;
            if (!client && !joining)
            {
                online.LeaveSession(id);
                pm.JoinedLobby = null;
                pm.JoinedDedicated = false;
            }
        }
        if (Party_AreWeHost(g_lobbyData))
        {
            int count = Party_CountMembersEvenIfInactive(g_lobbyData);
            if (count > pm.LastMemberCount && pm.LastMemberCount >= 0)
                M.W32(g_lobbyData + 0x9560, Now());
            pm.LastMemberCount = count;
        }
        else
        {
            pm.LastMemberCount = -1;
        }
    }

    // =================================================================================================================
    // The Lua numbers
    // =================================================================================================================

    /// <summary>Engine.SearchTime (00970710) [I]: the seconds the search has run (the stand-in answered 0); 0 without a search.</summary>
    public static int PartyMatch_SearchSeconds() => PM.Search?.SearchSeconds ?? 0;

    // =================================================================================================================
    // The lobby frame's online arms
    // =================================================================================================================

    /// <summary>PartyHost_ShouldAutoStart's team test [recomp] (the client's teamBased guard): a team-based lobby with party_autoteams outside league play. NOT RETAIL: every member is its own
    /// subparty (no groups with remote members are admitted, PartyHost_FindSubparties is not ported), so the teams can always be formed.</summary>
    static bool PartyHost_TeamsAreReady_desc(uint party) => true;

    /// <summary>
    /// PartyHost_Frame's intermission arm (state 0x20 of a public online lobby; t6mp 006fcfd2; the body is the recomp's PartyHost_Frame 00509e80 [recomp-unproven]): the status timer; while the
    /// restart-matchmaking timer runs the lobby is not shown in matchmaking; when interEndTime has passed it is shown again and the lobby goes to the waiting state 4 (the autostart countdown
    /// follows); otherwise, with a ready percent required, nobody missing to ready ends the intermission early.
    /// </summary>
    static void PartyHost_Intermission_desc(uint party, int controller)
    {
        _ = controller;
        Party_UpdateLobbyStatusRequired_desc(party);
        uint info = E.matchmakingInfo;
        if (M.I32(party + 0x9614) > 0 && (M.U8(party + 0x9620) & 0xfc) == 0x20 && M.I32(info + 0x140) != 0)
            Live_SetShowInMatchmaking_NotRetail(false);
        if (Now() > M.I32(party + 0x960c))
        {
            if (GameModeIsMode(3))
                throw new HksTrapException(0x00678f10, "the intermission's wager funds check (PartyHost_CheckForInsufficientWagerFunds)");
            if (GameModeIsMode(6))
                PartyHost_InitLeagueState(party);
            Live_SetShowInMatchmaking_NotRetail(true);
            byte flags = M.U8(party + 0x9620);
            if (flags != ((flags & 7) | 4))
                M.W8(party + 0x9620, (byte)((flags & 3) | 4));
            PartyHost_GamestateChanged(party);
        }
        else if (Dvars.Dvar_GetFloat(Dv("party_readyPercentRequired"u8)) > 0.0f && Party_HowManyReadiesNeeded_desc(party) == 0)
        {
            M.W32(party + 0x960c, 0);
        }
    }

    /// <summary>Party_HowManyReadiesNeeded 004ef320 (the recovered body is garbled: ceil(some count * party_readyPercentRequired) - Party_GetReadyCount) [I]: the members that must still ready up.</summary>
    internal static int Party_HowManyReadiesNeeded_desc(uint party)
    {
        int ready = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3 && M.U8(member + 0x29) != 0)
                ++ready;
        }
        int members = Party_CountMembersIfActive_desc(party);
        float percent = Dvars.Dvar_GetFloat(Dv("party_readyPercentRequired"u8));
        return (int)Math.Ceiling(members * percent) - ready;
    }

    /// <summary>UI_SetupLobby's last statement: party_maxplayers = 00615aa0(controller), the authored private-party capacity (profile setting 0x4d) [recomp-unproven].</summary>
    internal static void Party_SetMaxPlayersFromProfile(int controller) => SetInt("party_maxplayers"u8, CL_Party_PrivateCapacity(controller));

    // =================================================================================================================
    // Team lobbies: PartyHost_StartTeamMatch (the countdown's PreMatch of a team-based online lobby)
    // =================================================================================================================

    /// <summary>PartyHost_CountMembers 004fcfe0 [recomp-unproven]: 1 when we do not host, else the members with status >= 2 that are not hidden (specialFlags bit 1).</summary>
    static int PartyHost_CountMembers_desc(uint party)
    {
        if (M.I32(party + 0x9584) == 0)
            return 1;
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) > 1 && (M.U8(member + 0x11c) & 2) == 0)
                ++count;
        }
        return count;
    }

    /// <summary>
    /// PartyHost_MakeTeams 00501760 -> FindSubparties / GetPlayingTeamCount / FindTeams [recomp-unproven] for lobbies of solo members: every member is its own subparty; the playing teams are the
    /// allowed teams (+0x95a0); each member's team (+0xf8) is set and marked dirty. NOT RETAIL: FindTeams' random search over the assignment fitness is replaced by a greedy balance (the
    /// members by skill, each to the team with the fewest members, then the lowest skill total) [I]; groups with remote members are not admitted, so subparties of one are exact. False without teams.
    /// </summary>
    static bool PartyHost_MakeTeams_desc(uint party)
    {
        var teams = new List<int>();
        for (int team = 1; team <= 8; ++team)
        {
            if (Party_TeamAllowed_desc(party, team, false))
                teams.Add(team);
        }
        if (M.U8(party + 0x95a4) == 0 || teams.Count == 0)
            teams = [1];
        var members = new List<int>();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3 && (M.U8(member + 0x11c) & 2) == 0)
                members.Add(i);
        }
        members.Sort((a, b) => M.F32(Member(party, b) + 0xf0).CompareTo(M.F32(Member(party, a) + 0xf0)));
        var counts = new int[teams.Count];
        var skill = new float[teams.Count];
        foreach (int index in members)
        {
            int best = 0;
            for (int t = 1; t < teams.Count; ++t)
            {
                if (counts[t] < counts[best] || (counts[t] == counts[best] && skill[t] < skill[best]))
                    best = t;
            }
            ++counts[best];
            skill[best] += M.F32(Member(party, index) + 0xf0);
            M.W32(Member(party, index) + 0xf8, teams[best]);
            PartyHost_MarkMemberInfoDirty(party, index);
        }
        return true;
    }

    /// <summary>
    /// PartyHost_StartTeamMatch 00501ca0 [recomp-unproven] (t6mp 00501aa0 in the port's reference image): every member counted by Party_CountMembersEvenIfInactive must be a host-counted member and
    /// the teams must form, else "xpartygo failed" and the lobby stays in state 4; otherwise state 0x10, enteringStartReadyState, GamestateChanged and, in Zombies game mode 1, the lobby leaves
    /// matchmaking (showmm 0).
    /// </summary>
    static void PartyHost_StartTeamMatch_desc(uint party)
    {
        int active = M.I32(party + 0x9590) == 0 ? 0 : Party_CountMembersEvenIfInactive(party);
        if (active != PartyHost_CountMembers_desc(party) || !PartyHost_MakeTeams_desc(party))
        {
            LuiCodSeam.Print("xpartygo failed: waiting for additional players to join, unable to make balanced teams.\n");
            byte flags = M.U8(party + 0x9620);
            if (flags != ((flags & 7) | 4))
                M.W8(party + 0x9620, (byte)((flags & 3) | 4));
            return;
        }
        byte state = M.U8(party + 0x9620);
        if (state != ((state & 0x13) | 0x10))
            M.W8(party + 0x9620, (byte)((state & 3) | 0x10));
        M.W8(party + 0x9598, 1);
        PartyHost_GamestateChanged(party);
        if ((E.sessionModeState & 0x10) != 0 && GameModeIsMode(0))
            Live_SetShowInMatchmaking_NotRetail(false);
    }

    // =================================================================================================================
    // The private party moves into the public lobby ("newlobby")
    // =================================================================================================================

    /// <summary>
    /// PartyHost_StartPartyComplete 00505430's tail [recomp-unproven]: the lobby gets a fresh challenge (currentHost.challenge +0x94a8); each member of the hosted private party that is
    /// not in the lobby yet (Party_FindMember by address) gets an anonymous slot reserved with that challenge (PartyHost_AddAnonymousMember 004fd330); no free slot ends in
    /// Live_DelayedComError "Started a lobby and we didn't have enough free slots ...".
    /// </summary>
    static void PartyHost_ReserveSlotsForNotifiedParty_NotRetail(uint party, uint notify)
    {
        uint challenge = PartyNet_RandomChallenge();
        M.W32(party + 0x94a8, challenge);
        int total = Party_CountMembersEvenIfInactive(notify);
        for (int i = 0; i < 0x12; ++i)
        {
            if (M.U8(Member(notify, i)) <= 2)
                continue;
            byte[] adr = PartyNet_MemberAddress(notify, i);
            if (PartyNet_FindMember(party, adr) >= 0)
                continue;
            int open = M.I32(M.U32(party) + 0x54) - Party_CountMembersEvenIfInactive(party);
            if (open <= 0)
                LuiCodSeam.Print("Rejecting incoming party member because the party has no open public slots\n");
            else if (PartyHost_AddAnonymousMember(party, adr, challenge))
                continue;
            Live_DelayedComError(Encoding.Latin1.GetBytes($"Started a lobby and we didn't have enough free slots to add the {total} players from our party"));
        }
    }

    /// <summary>The lobby's engine Match session exists (its id is what the "newlobby" message names).</summary>
    static bool PartyMatch_NewLobbyReady() => PE.Sessions?.Get(OnlineSessionKind.Match) is { IsCreated: true };

    /// <summary>The "%inewlobby %x" message to member <paramref name="slot"/> of the notified private party: the challenge, then the lobby's engine session (NOT RETAIL: retail sends the 0x3d-byte session info), public slots, private slots, isDedicated 0.</summary>
    static void PartyMatch_SendNewLobby(uint notify, int slot)
    {
        if (PE.Sessions?.Get(OnlineSessionKind.Match) is not { IsCreated: true } lobby)
            return;
        var payload = new T6PartyMsg();
        payload.WriteString(T6PartySessions.ConnectPrefix + lobby.Id);
        payload.WriteByte(M.I32(M.U32(g_lobbyData) + 0x54));
        payload.WriteByte(M.I32(M.U32(g_lobbyData) + 0x50));
        payload.WriteByte(0);
        PartyNet_Send(notify, PartyNet_MemberAddress(notify, slot), $"newlobby {M.U32(g_lobbyData + 0x94a8):x}", payload.Bytes);
    }

    /// <summary>A "newlobby" arrived (PartyClient_HandleNewLobby): the move is queued as a join of the lobby's engine session with the host's challenge (Party.Private.cs runs it).</summary>
    static void PartyMatch_FollowLobby(OnlineSessionId lobby, uint challenge, int controller)
    {
        _ = controller;
        var pm = PM;
        var pp = PP;
        if (pm.JoinedLobby == lobby || pp.Join?.Session == lobby || pp.Challenges.ContainsKey(lobby))
        {
            LuiCodSeam.Print("We're already joining this party\n");
            return;
        }
        pp.Challenges[lobby] = challenge;
        pp.Intents.Enqueue((lobby, null));
    }

    /// <summary>
    /// PartyClient_JoinLocalClientsToParty_Internal(&amp;g_lobbyData, host, challenge) (the tail of 004f56a0 [recomp-unproven]): the lobby is joining another party (+0x9588), the host's address is the
    /// potential host and the memberJoin answers its reserved slot with the challenge at once (no joinParty / partyaccept round).
    /// </summary>
    static bool PartyMatch_FollowJoin(int controller, byte[] hostAdr, uint challenge, byte[]? localMember)
    {
        if (PartyNet_Datagram() == null)
            return false;
        var side = Side(g_lobbyData);
        side.PotentialAdr = (byte[])hostAdr.Clone();
        side.PotentialChallenge = challenge;
        side.JoinPhase = 2;
        side.JoinMember = localMember;
        side.JoinController = controller;
        side.JoinFailure = null;
        side.JoinFailureText = null;
        side.JoinStartedAt = PNow();
        M.W32(g_lobbyData + 0x9588, 1);
        PartyClient_JoinParty(g_lobbyData, controller, hostAdr, challenge);
        return true;
    }

    /// <summary>Engine.PartySetMaxLocalPlayerCount: party_maxlocalplayers = n.</summary>
    internal static void SetPartyMaxLocalPlayers(int n) => SetInt("party_maxlocalplayers"u8, n);

    // =================================================================================================================
    // The matchmaking progress (Engine.GetMatchmakingProgress's three lines): the state of the installed 00701970 / 00701780 [t6mp-runtime via the recomp team; reconstruction
    // lui_cod_matchmaking_progress_client.cpp]. Events: 1 start (searching flag, controller), 2 stage, 3 QoS (done, total, dedicated, terminating), 4 join count, 5 joining (index, count,
    // two host counts); each also asks the LUI system 6 ("matchmaking_progress") to update.
    // =================================================================================================================

    sealed class MatchProgressState
    {
        public int Controller;
        public bool SearchActive, Active, LobbyMerge, QosTerminating, JoinDedicated;
        public int SearchStage, QosTotal, QosDone, QosPercent, QosDedicated, JoinCount, JoinIndex, JoinHostCountA, JoinHostCountB;
        // driver bookkeeping (not retail): what was already reported for the running search
        public int ReportedStage, ReportedJoinHost = -1;
        public bool ReportedQos;
    }

    static MatchProgressState MP = new();

    static void PartyMatch_ProgressEvent(int type, int a, int b, int c, int d)
    {
        switch (type)
        {
            case 1:
                MP = new MatchProgressState { Active = true, SearchActive = a != 0, Controller = b };
                LUI_CoD_SystemNeedsUpdate(b, 6);
                return;
            case 2:
                MP.SearchStage = a;
                break;
            case 3:
                MP.QosDone = a;
                MP.QosTotal = b;
                MP.QosPercent = b > 0 ? (int)((float)a / b * 100.0f) : 0;
                MP.QosDedicated = c;
                MP.QosTerminating = d != 0;
                break;
            case 4:
                MP.JoinCount = a;
                break;
            case 5:
                MP.JoinIndex = a;
                MP.JoinCount = b;
                MP.JoinHostCountA = c;
                MP.JoinHostCountB = d;
                break;
        }
        if (MP.Active)
            LUI_CoD_SystemNeedsUpdate(MP.Controller, 6);
    }

    /// <summary>The progress ends (the search is over): the three lines are "" again.</summary>
    static void PartyMatch_ProgressStop()
    {
        if (!MP.Active)
            return;
        MP.Active = false;
        LUI_CoD_SystemNeedsUpdate(MP.Controller, 6);
    }

    static byte[] PartyMatch_ProgressText(ReadOnlySpan<byte> key, params int[] ints)
    {
        var args = new LUI_CoD_ConversionArguments { argCount = ints.Length };
        for (int i = 0; i < ints.Length; ++i)
            args.args[i] = LuiCStr.Copy(Encoding.Latin1.GetBytes(ints[i].ToString(System.Globalization.CultureInfo.InvariantCulture)));
        byte[] output = new byte[0x400];
        LuiCodSeam.LUI_CoD_T0Seam_UI_ReplaceConversions(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(key)), args, output, 0x400);
        return LuiCStr.At(output).Bytes.ToArray();
    }

    /// <summary>00701780: the line builder: "" while no search is active, else the localized MENU_SESSIONS_* text of the line (0 joining, 1 QoS, 2 search stage).</summary>
    public static byte[] PartyMatch_ProgressLine(int line)
    {
        var p = MP;
        if (!p.Active)
            return [];
        if (line == 0)
        {
            if (p.JoinCount <= 0)
                return [];
            return PartyMatch_ProgressText(p.JoinDedicated ? "MENU_SESSIONS_JOINING_DEDICATED"u8 : "MENU_SESSIONS_JOINING"u8, p.JoinIndex, p.JoinCount, p.JoinHostCountA, p.JoinHostCountB);
        }
        if (line == 1)
        {
            if (p.QosTotal <= 0)
                return [];
            if (p.QosDedicated != 0)
                return PartyMatch_ProgressText("MENU_SESSIONS_QOS_PROGRESS_DEDICATED"u8, p.QosDone, p.QosTotal, p.QosPercent, p.QosDedicated);
            return PartyMatch_ProgressText(p.QosTerminating ? "MENU_SESSIONS_QOS_PROGRESS_TERM"u8 : "MENU_SESSIONS_QOS_PROGRESS"u8, p.QosDone, p.QosTotal, p.QosPercent);
        }
        if (line == 2 && p.SearchActive)
        {
            if (p.LobbyMerge)
                return p.SearchStage == 1 ? LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("MENU_SESSIONS_LOBBY_MERGE_SINGLE"u8)).Bytes.ToArray()
                                          : PartyMatch_ProgressText("MENU_SESSIONS_LOBBY_MERGE"u8, p.SearchStage);
            return PartyMatch_ProgressText(p.SearchStage == 1 ? "MENU_SESSIONS_SEARCH_STAGE_SINGLE"u8 : "MENU_SESSIONS_SEARCH_STAGE"u8, p.SearchStage);
        }
        return [];
    }

    /// <summary>Drives the progress events from the prober's state (each frame of our search): stage = distance pass + 1, the QoS line once the hosts have answered, the joining line per host tried.</summary>
    static void PartyMatch_ProgressFrame(T6MatchSearch search)
    {
        if (!MP.Active)
            return;
        int stage = search.Pass + 1;
        if (stage != MP.ReportedStage)
        {
            MP.ReportedStage = stage;
            PartyMatch_ProgressEvent(2, stage, 0, 0, 0);
        }
        if (!MP.ReportedQos && search.State >= T6MatchSearch.StateQosComplete && search.Prober.HostCount > 0)
        {
            MP.ReportedQos = true;
            PartyMatch_ProgressEvent(3, search.Prober.HostCount, search.Prober.HostCount, 0, 0);
        }
        if (search.State is T6MatchSearch.StateAssociating or T6MatchSearch.StateHandshaking && search.HostIndex != MP.ReportedJoinHost && search.HostIndex >= 0 && search.HostIndex < search.Prober.HostCount)
        {
            MP.ReportedJoinHost = search.HostIndex;
            var host = search.Prober.Hosts[search.HostIndex];
            PartyMatch_ProgressEvent(5, search.HostIndex + 1, search.Prober.HostCount, host.OccupiedPublicSlots, host.NumPublicSlots);
        }
    }
}
