using System.Globalization;
using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O5 (Docs/T6OnlinePlan.md section 15): the private party, invites and join-in-progress.
//
// Evidence tags (as Party.PacketsCore.cs): [t6mp-data] data sections of the installed client t6mp.exe; [recomp-unproven] the recomp's sources
// (Demonware / party-adjacent code is unproven); [R] the port's transcription comments of the reference t6mp image; [I] inference;
// NOT RETAIL = a deliberate substitution.
//
// 1. The start: "xstartprivateparty" (t6mp 004ead50 [t6mp-data: the command table]) -> CL_StartPrivateParty_f -> CL_Party_StartPrivateParty ->
//    Party_StartPartyHost_desc (t6mp 007e8030, "xstartlocalprivateparty" reaches it through 00658850), the body of the recomp's
//    cl_party_local.cpp [recomp-unproven; the t6mp bodies are DRM-encrypted and were not read]. Hosting the g_partyData: PartyHost_StartParty ->
//    Session_StartHost -> the engine Party session (Party.EngineSession.cs, NOT RETAIL) -> PartyHost_StartPartyComplete adds the local member.
// 2. Friends: the platform's friends through IT6Online.QueryFriends (cached here, refreshed on FriendsChanged / every 15 s); the four Lua
//    functions of LuiCodFunctions.Friends.cs read the cache.
// 3. Invites / joins: the platform events (InviteReceived / InviteAccepted / JoinRequested, or a friend chosen in the list) queue a join intent;
//    PartyPrivate_Frame (once per Live frame) leaves the current parties, joins the host's ENGINE session (so the engine's connection accept
//    rule admits us), then runs the O4 protocol (PartyClient_RequestJoin: joinParty / partyaccept / memberJoin / state) over the "party"
//    channel. A refusal (partyJoinFailed <reason>) shows the t6mp reason text (t6mp.exe 00c888e8 [t6mp-data], PartyNet_JoinFailureText), leaves
//    the engine session and starts our own private party again (retail: Party_JoinAttemptFailed -> Com_Error -> the menu re-runs
//    xstartprivateparty). NOT RETAIL: retail's invite path is Steam's (Live_AcceptInvite 007f4670 [recomp-unproven]: launch data, the prober's
//    host accept, "startMultiplayer" for a different product); here the platform event is the whole story.
// ============================================================================

internal enum PartyJoinStage
{
    Leaving,
    JoiningSession,
    Requested,
}

/// <summary>One join in flight (NOT RETAIL storage; retail keeps the prober's potential host and g_launchData).</summary>
internal sealed class PartyJoinAttempt
{
    public OnlineSessionId Session;
    public OnlineUserId? From;
    public PartyJoinStage Stage;
    public T6OnlineOp<T6OnlineSession>? JoinOp;
    public int Retries;
    public int RetryAt;
    public int StartedAt;
    public int Controller;
    /// <summary>The local user is a member of the engine session (it must be left again on a failure).</summary>
    public bool Engaged;
    /// <summary>The party being joined: g_partyData for a Party session, g_lobbyData for a friend's game lobby (a Match session, O6).</summary>
    public uint Target = LuiCodParty.g_partyData;
    /// <summary>The lobby host's challenge of a "newlobby" move (O6): the memberJoin goes out at once, the private party is only put to sleep.</summary>
    public uint? Challenge;
}

/// <summary>The private party / invite / friends state of one <see cref="LuiCodEngine"/> (NOT RETAIL storage).</summary>
internal sealed class PartyPrivateState
{
    /// <summary>The facade the event handlers are attached to.</summary>
    public IT6Online? Hooked;
    public Action<OnlineInvite>? OnReceived, OnAccepted;
    public Action<OnlineJoinIntent>? OnJoin;
    public Action? OnFriends;

    /// <summary>Joins to start (an accepted invite, a join request, a chosen friend), oldest first.</summary>
    public readonly Queue<(OnlineSessionId Session, OnlineUserId? From)> Intents = new();
    /// <summary>Invites received and not yet accepted or declined, oldest first (retail: the invite list of s_InvitesGlob).</summary>
    public readonly List<OnlineInvite> Received = new();
    /// <summary>The challenges of "newlobby" moves by lobby session (O6, Party.Matchmaking.cs).</summary>
    public readonly Dictionary<OnlineSessionId, uint> Challenges = new();
    public PartyJoinAttempt? Join;
    /// <summary>The engine session of the host's party we are a member of (a client of a remote private party).</summary>
    public OnlineSessionId? JoinedSession;
    /// <summary>The text of the last failed join ("@XBOXLIVE_..."); null before any.</summary>
    public string? LastJoinFailure;
    public int JoinsStarted, JoinsSucceeded, JoinsFailed;
    /// <summary>The "Received invite to current session" prints (diagnostics).</summary>
    public int IgnoredSameSession;

    public IReadOnlyList<T6OnlineFriend> Friends = [];
    public T6OnlineOp<IReadOnlyList<T6OnlineFriend>>? FriendsOp;
    public bool FriendsDirty = true;
    public int FriendsAt = -100000;

    // ---- seams (tests; null = the retail path) ----------------------------------------------------------------------------
    /// <summary>How the current parties are left before a join (default: Party_StopParty of the lobby and the party, the lobby put to sleep).</summary>
    public Action? LeaveCurrentParties;
    /// <summary>How g_partyData becomes the awake client party (default Party_Awake).</summary>
    public Action<uint, int>? PrepareClientParty;
    /// <summary>What happens after a failed join (default: our own private party is started again).</summary>
    public Action? RestartOwnParty;
    /// <summary>The 0x148-byte local member a join sends (tests: a prepared one, as party-protocol; null = built from the Live user by PartyClient_BuildLocalMember).</summary>
    public Func<byte[]?>? LocalMember;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the private party / invite / friends state.</summary>
    public readonly PartyPrivateState partyPrivate_notRetail = new();
}

internal static partial class LuiCodParty
{
    static PartyPrivateState PP => E.partyPrivate_notRetail;

    // =================================================================================================================
    // 1. The start of the private party
    // =================================================================================================================

    /// <summary>Registers the O5 party / invite console commands at their retail table addresses (called by Party_RegisterCommands).</summary>
    public static void Party_RegisterPrivateCommands(LuiCodCmd cmd)
    {
        // [t6mp-data] the addresses are the command table's (LuiCodCmd.Table.g.cs); the bodies below are transcribed from the recomp [recomp-unproven].
        cmd.Cmd_AddCommand("xstartprivateparty", 0x004ead50, CL_StartPrivateParty_f);
        // xstoppartykeeptogether: recomp CL_Live_StopPartyKeepPartyTogether 004dc030 [recomp-unproven] = CL_Live_StopParty(true) = the
        // client's xstopparty body (t6mp 0051ad50 -> 0045fe10) with keepPartyTogether (Party_StopParty(&g_lobbyData, true)).
        cmd.Cmd_AddCommand("xstoppartykeeptogether", 0x0046c930, args => CL_Live_StopParty_desc(args, true));
        cmd.Cmd_AddCommand("xpartyready", 0x007eb550, CL_Live_PartyMapReady_f);
        cmd.Cmd_AddCommand("xpartydisbandafterround", 0x004b57b0, _ => CL_Live_DisbandPartyAfterRound_f());
        cmd.Cmd_AddCommand("xupdatepartymappacks", 0x006ef0c0, _ => CL_Live_UpdatePartyMapPacks_f());
        cmd.Cmd_AddCommand("xshowfriendslist", 0x007eb510, _ => PartyPrivate_ShowFriendsList());
        // The invite commands: NOT RETAIL bodies (retail's are Steam's; the t6mp handlers 007e8130 .. 007e8290 are in the encrypted .text).
        cmd.Cmd_AddCommand("sendInvite", 0x007e8130, PartyPrivate_SendInvite_f);
        cmd.Cmd_AddCommand("acceptInvite", 0x007e8240, _ => PartyPrivate_AcceptLastInvite());
        cmd.Cmd_AddCommand("dwAcceptInvite", 0x007e8250, _ => PartyPrivate_AcceptLastInvite());
        cmd.Cmd_AddCommand("declineInvite", 0x007e8260, _ => PartyPrivate_DeclineLastInvite());
        cmd.Cmd_AddCommand("acceptLastGameInvite", 0x007e8270, _ => PartyPrivate_AcceptLastInvite());
        cmd.Cmd_AddCommand("acceptgameinvite", 0x007e8290, _ => PartyPrivate_AcceptLastInvite());
        cmd.Cmd_AddCommand("joinplayersessionbyxuid", 0x007e81d0, PartyPrivate_JoinByXuid_f);
        // The friends list refresh (t6mp 004b4200; recomp Live_UpdateInfoForInGameList_f 007f3950): Party.FriendsList.cs.
        cmd.Cmd_AddCommand("updateInfoForInGameList", 0x004b4200, _ => PartyPrivate_UpdateInfoForInGameList());
    }

    static bool ArgIs(ReadOnlySpan<byte> arg, ReadOnlySpan<byte> text)
    {
        int end = arg.IndexOf((byte)0);
        if (end >= 0)
            arg = arg[..end];
        return arg.SequenceEqual(text);
    }

    static string ArgText(ReadOnlySpan<byte> arg)
    {
        int end = arg.IndexOf((byte)0);
        if (end >= 0)
            arg = arg[..end];
        return Encoding.Latin1.GetString(arg);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ead50: "xstartprivateparty" [recomp-unproven cl_party_local.cpp CL_StartPrivateParty_f]: party_maxplayers = the private
    // capacity (00615aa0) BEFORE the used-client and sign-in checks; "silentfail" as the only argument is the arg (unused downstream); then
    // CL_Party_StartPrivateParty.
    // ---------------------------------------------------------------------------------------------------------------
    static void CL_StartPrivateParty_f(LuiCodCmd cmd)
    {
        SetInt("party_maxplayers"u8, CL_Party_PrivateCapacity(0));
        bool silent = cmd.Cmd_Argc() == 2 && ArgIs(cmd.Cmd_Argv(1), "silentfail"u8);
        CL_Party_StartPrivateParty(silent ? 1 : 0);
    }

    // MP 006cf080..006cf0cd [recomp-unproven]: the used local client; sign-in state 0 counts as 1 on PC; online (session mode 2) needs state 2;
    // party_maxplayers again; Party_StartPartyHost(0, lobbyFlags 0x21, partyFlags 0x23, arg).
    static void CL_Party_StartPrivateParty(int arg)
    {
        if ((E.clientGameStates[0].flags & 1) == 0)
            return;
        int signInState = E.liveSignInState;
        if (signInState == 0)
            signInState = 1;
        if (signInState < 2 && (E.sessionModeState & 4) != 0)
            return;
        SetInt("party_maxplayers"u8, CL_Party_PrivateCapacity(0));
        Party_StartPartyHost_desc(0, 0x21, 0x23, arg);
    }

    // MP 00615aa0 [recomp-unproven]: the authored private-party capacity (profile setting 0x4d). Game mode 5 keeps the dvar; session mode 4
    // caps the capacity at 8 (the dvar's own value when not online).
    static int CL_Party_PrivateCapacity(int controller)
    {
        int capacity = E.GamerProfile.GamerProfile_GetInt(0x4d, controller);
        if (GameModeIsMode(5))
            return DvarInt("party_maxplayers"u8);
        if (SessionModeIsMode(4))
        {
            if (!Live_IsOnlineModeEnabled())
                capacity = DvarInt("party_maxplayers"u8);
            if (capacity > 8)
                capacity = 8;
        }
        return capacity;
    }

    /// <summary>Restarts our own private party after a failed join (the menu's "xstartprivateparty").</summary>
    static void CL_Party_RestartPrivateParty() => CL_Party_StartPrivateParty(0);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007e8030: Party_StartPartyHost(lobbyFlags, partyFlags, arg) with the controller in ESI [t6mp: the call list quoted in the recomp's
    // comment: Party_Sleep 00477b10, 006d3fc0, 00455980, Party_StopParty 00657160, 00654590, Party_Awake 005e8ce0, 00458b10, 005ae840,
    // 0044e130, PartyHost_StartParty 0042b780, 00526e70; the body is the recomp's Party_StartPartyHost_desc [recomp-unproven]).
    // Returns at once while LUI blocks input (0304f7e5) or the controller is not signed in to a connected Demonware lobby (00672f20). A private
    // party we already host (wasPrivateHost) is kept: only the game lobby is put to sleep and stopped. Otherwise both parties sleep and stop, the
    // presence session is deleted, g_partyData wakes and is hosted: PartyHost_StartParty(g_partyData, controller, lobbyFlags, 0, party_maxplayers,
    // false); Live_SetPartyPresence last.
    // NOT RETAIL: the recomp also calls Session_StartHost(g_partyData.session, partyFlags, ...) before PartyHost_StartParty (which starts the
    // session again with lobbyFlags); the second call overwrites the first's flags and would create the session twice, so only the one of
    // PartyHost_StartParty runs [I].
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_StartPartyHost_desc(int controller, int lobbyFlags, int partyFlags, int arg)
    {
        _ = partyFlags;
        _ = arg;
        if (E.inputBlocked != 0)
            return;
        if (!(E.liveSignInState == 2 && E.liveConnectionState == 10 && Live_IsSignedInToDemonwareLobby_desc(controller)))
            return;
        bool wasPrivateHost = Party_IsRunning(g_partyData) && M.I32(g_partyData + 0x9584) != 0 && M.I32(g_partyData + 0x958c) != 0;
        Party_Sleep(g_lobbyData);
        if (!wasPrivateHost)
            Party_Sleep(g_partyData);
        Party_CancelQoSProbes_desc(controller);
        Session_CleanUpSearches();
        Party_StopParty(g_lobbyData, false);
        if (!wasPrivateHost)
        {
            Party_StopParty(g_partyData, false);
            Session_DeleteSession(g_partyPresenceSession);
            Party_Awake(g_partyData, controller);
        }
        Live_SetCurrentGametype();
        if (!wasPrivateHost)
        {
            int publicSlots = DvarInt("party_maxplayers"u8);
            PartyHost_StartParty(g_partyData, controller, lobbyFlags, 0, publicSlots, false);
        }
        Live_SetPartyPresence(controller);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The O5 party commands that are plain stores / dvars.
    //   xpartyready <1|0> [recomp-unproven CL_Live_PartyMapReady 004dc8c0]: fewer than 2 args prints the usage; else g_lobbyData.ready (+0x9599) = atoi > 0.
    //   xpartydisbandafterround [recomp-unproven CL_Live_DisbandPartyAfterRound]: online (session mode 4, not 8): hostData.stopAfterRound = true, else false;
    //     the byte is +0x955c [I: the 4-byte store at +0x955a is firstLobby, migrateAfterRound, stopAfterRound, readyToStart].
    //   xupdatepartymappacks [recomp-unproven CL_Live_UpdatePartyMapPacks]: the lobby's map packs = the local content's, the display string refreshed.
    // ---------------------------------------------------------------------------------------------------------------
    static void CL_Live_PartyMapReady_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2)
        {
            LuiCodSeam.Print("Error: xpartyready <1|0>\n");
            return;
        }
        int value = PartyNet_Atoi(ArgText(cmd.Cmd_Argv(1)));
        M.W8(g_lobbyData + 0x9599, value > 0 ? (byte)1 : (byte)0);
    }

    static void CL_Live_DisbandPartyAfterRound_f() =>
        M.W8(g_lobbyData + 0x955c, Live_IsOnlineModeEnabled() ? (byte)1 : (byte)0);

    static void CL_Live_UpdatePartyMapPacks_f()
    {
        LuiCodSeam.Print("Updating party map packs string\n");
        Party_SetMapPackFlags_desc(g_lobbyData, Content_GetAvailableMapPackFlags_desc());
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Party_StopParty's end message to a remote member [recomp-unproven source_part88 Party_StopParty 004f04d0; the client body is the same in this
    // arm]: keepPartyTogether -> "%iendpartykeeptogether" (sent twice); else online (or the private party) "%iendparty @XBOXLIVE_PARTYENDED",
    // the offline game lobby "@XBOXLIVE_LOBBYENDED". The member is then removed without another end message.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Party_StopParty_RemoveMember(uint party, int slot, bool keepPartyTogether)
    {
        uint member = Member(party, slot);
        if (keepPartyTogether)
        {
            if (M.U8(member) > 2 && !Party_MemberIsLocal_desc(member))
                PartyNet_Send(party, PartyNet_MemberAddress(party, slot), "endpartykeeptogether", default, 2);
            PartyHost_RemovePlayer(party, slot, false, "");
            return;
        }
        string reason = Live_IsOnlineModeEnabled() || PartyId(party) != 0 ? "@XBOXLIVE_PARTYENDED" : "@XBOXLIVE_LOBBYENDED";
        PartyHost_RemovePlayer(party, slot, true, reason);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 005074d0 PartyHost_SendPartyAwakeMsgToParty(party, controller): only for a party we host. "%ipawake" + the local user's xuid
    // (big endian 64-bit) goes to every member with an IP address and, over the lobby socket, to the lobby member of the same player. True when
    // anybody was sent to. The client's handler: PartyClient_PartyAwakeMsg (t6mp 00569020).
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool PartyHost_SendPartyAwakeMsgToParty(uint party, int controller)
    {
        if (M.I32(party + 0x9584) == 0)
        {
            LuiCodSeam.Print($"PartyHost_SendPartyAwakeMsgToParty called when we're not host of {(PartyId(party) != 0 ? "party" : "lobby")}\n");
            return false;
        }
        var payload = new T6PartyMsg();
        payload.WriteInt64((long)Live_UserGetXuid_desc(controller));
        bool sent = false;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) == 0 || M.I32(member + 0xa4) != T6PartyDatagram.NetadrTypeIp)
                continue;
            sent = true;
            PartyNet_Send(party, PartyNet_MemberAddress(party, i), "pawake", payload.Bytes);
            ulong xuid = MemberXuid(member);
            for (int j = 0; j < 0x12; ++j)
            {
                uint lobbyMember = Member(g_lobbyData, j);
                if (M.U8(lobbyMember) > 1 && MemberXuid(lobbyMember) == xuid)
                {
                    // the same buffer ("1pawake") through the lobby member's address
                    PartyNet_Send(party, PartyNet_MemberAddress(g_lobbyData, j), "pawake", payload.Bytes);
                    break;
                }
            }
        }
        return sent;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The online arm of PartyHost_MemberInfoChanged / PartyHost_GamestateChanged (t6mp 004fffd0 etc.; the recomp's PartyHost_SetMatchmakingInfo
    // 004ff170 [recomp-unproven]): online (session mode 4, not 8): Live_SetTeamSizeRange(party_maxplayers - members) and the skill from
    // Party_GetPartyAverageSkill (O6: Party_GetPartyAverageSkill_desc; the members' skill is LiveStats_GetSkillAndVariance's default 0 until the local stats keep a rating).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_SetMatchmakingInfo_desc(uint party)
    {
        if (!Live_IsOnlineModeEnabled())
            return;
        int members = Party_CountMembersEvenIfInactive(party);
        Live_SetTeamSizeRange(DvarInt("party_maxplayers"u8) - members);
        Live_SetSkill_NotRetail(Party_GetPartyAverageSkill_desc(party));      // 004ff170 [recomp-unproven]: g_matchmakingInfo +0x15c = the average skill (O6)
    }

    // =================================================================================================================
    // 2. Friends
    // =================================================================================================================

    /// <summary>Hooks the facade's social events once per facade (the handlers only queue: they run inside the facade's Pump, outside the engine scope).</summary>
    static void PartyPrivate_Hook(IT6Online online)
    {
        var pp = PP;
        if (ReferenceEquals(pp.Hooked, online))
            return;
        PartyPrivate_Unhook();
        pp.Hooked = online;
        pp.OnReceived = invite => pp.Received.Add(invite);
        pp.OnAccepted = invite => pp.Intents.Enqueue((invite.Session, invite.From));
        pp.OnJoin = intent =>
        {
            if (PartyPrivate_ParseConnect(intent.Connect) is { } id)
                pp.Intents.Enqueue((id, intent.From));
        };
        pp.OnFriends = () => pp.FriendsDirty = true;
        online.InviteReceived += pp.OnReceived;
        online.InviteAccepted += pp.OnAccepted;
        online.JoinRequested += pp.OnJoin;
        online.FriendsChanged += pp.OnFriends;
        // What the platform kept while no world was ready (a launch with an invite / a join).
        foreach (var invite in online.TakePendingInvites())
        {
            if (invite.Accepted)
                pp.Intents.Enqueue((invite.Session, invite.From));
            else
                pp.Received.Add(invite);
        }
        if (online.TakePendingJoinIntent() is { } pending && PartyPrivate_ParseConnect(pending.Connect) is { } pendingId)
            pp.Intents.Enqueue((pendingId, pending.From));
        pp.FriendsDirty = true;
    }

    static void PartyPrivate_Unhook()
    {
        var pp = PP;
        if (pp.Hooked is { } online)
        {
            if (pp.OnReceived != null) online.InviteReceived -= pp.OnReceived;
            if (pp.OnAccepted != null) online.InviteAccepted -= pp.OnAccepted;
            if (pp.OnJoin != null) online.JoinRequested -= pp.OnJoin;
            if (pp.OnFriends != null) online.FriendsChanged -= pp.OnFriends;
        }
        pp.Hooked = null;
        pp.OnReceived = null;
        pp.OnAccepted = null;
        pp.OnJoin = null;
        pp.OnFriends = null;
    }

    /// <summary>The Live connection is gone: the queued intents, invites, the join and the friends cache are dropped (the engine sessions were left already).</summary>
    static void PartyPrivate_Reset()
    {
        var pp = PP;
        PartyPrivate_Unhook();
        pp.Intents.Clear();
        pp.Received.Clear();
        pp.Join = null;
        pp.JoinedSession = null;
        pp.Friends = [];
        pp.FriendsOp = null;
        pp.FriendsDirty = true;
    }

    /// <summary>"+connect_lobby &lt;PLATFORM:HEX&gt;" (T6PartySessions.ConnectPrefix) -> the session id; null for any other text.</summary>
    internal static OnlineSessionId? PartyPrivate_ParseConnect(string connect)
    {
        string text = connect.Trim();
        if (!text.StartsWith(T6PartySessions.ConnectPrefix.TrimEnd(), StringComparison.Ordinal))
            return null;
        text = text[T6PartySessions.ConnectPrefix.TrimEnd().Length..].Trim();
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1)
            return null;
        try
        {
            return new OnlineSessionId(text[..colon], Convert.FromHexString(text[(colon + 1)..]));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The cached friends; refreshes the cache when it is dirty or older than 15 s (a Lua call never waits: the answer is the last completed query).</summary>
    internal static IReadOnlyList<T6OnlineFriend> PartyPrivate_Friends()
    {
        var online = EngineSession_Online();
        if (online == null)
            return [];
        PartyPrivate_Hook(online);
        PartyPrivate_FriendsFrame(online);
        return PP.Friends;
    }

    static void PartyPrivate_FriendsFrame(IT6Online online)
    {
        var pp = PP;
        if (pp.FriendsOp is { IsDone: true } done)
        {
            if (done.IsOk && done.Value is { } list)
            {
                var before = pp.Friends;
                pp.Friends = list;
                PlayerList_FriendsRefreshed(before, list);
            }
            pp.FriendsOp = null;
        }
        if (pp.FriendsOp == null && (pp.FriendsDirty || PNow() - pp.FriendsAt > 15000))
        {
            pp.FriendsDirty = false;
            pp.FriendsAt = PNow();
            pp.FriendsOp = online.QueryFriends();
            if (pp.FriendsOp.IsDone)
            {
                if (pp.FriendsOp.IsOk && pp.FriendsOp.Value is { } list)
                    pp.Friends = list;
                pp.FriendsOp = null;
            }
        }
    }

    /// <summary>[I] The retail friend classes (t6mp 0097fbb0 / 0097fbd0 / 0097fbf0): joinable = online, in this product, offering a join; busy = in this product
    /// but not offering one; title = every friend online in this product.</summary>
    internal static IEnumerable<T6OnlineFriend> PartyPrivate_JoinableFriends(IEnumerable<T6OnlineFriend> friends) => friends.Where(f => f.IsJoinable);
    internal static IEnumerable<T6OnlineFriend> PartyPrivate_BusyFriends(IEnumerable<T6OnlineFriend> friends) => friends.Where(f => f.IsOnline && f.IsPlayingThisProduct && !f.IsJoinable);
    internal static IEnumerable<T6OnlineFriend> PartyPrivate_TitleFriends(IEnumerable<T6OnlineFriend> friends) => friends.Where(f => f.IsOnline && f.IsPlayingThisProduct);

    internal static bool PartyPrivate_IsPlayerJoinable(ulong xuid) =>
        PartyPrivate_Friends().Any(f => T6PartyDatagram.XuidOf(f.Id) == xuid && f.IsJoinable);

    static T6OnlineFriend? PartyPrivate_FindFriend(ulong xuid)
    {
        foreach (var friend in PartyPrivate_Friends())
        {
            if (T6PartyDatagram.XuidOf(friend.Id) == xuid)
                return friend;
        }
        return null;
    }

    /// <summary>A decimal or "0x" hexadecimal 64-bit id from a command argument.</summary>
    static bool TryParseXuid(string text, out ulong xuid)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out xuid);
        return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out xuid);
    }

    // =================================================================================================================
    // 3. Invites and joins
    // =================================================================================================================

    /// <summary>The engine session of the party we are in (the game lobby's Match session while it runs in party, else the private party's), null without one.</summary>
    static T6PartySession? PartyPrivate_CurrentSession()
    {
        var sessions = EngineSession_Coordinator(false);
        if (sessions == null)
            return null;
        var lobby = Party_IsRunningInParty(g_lobbyData) ? sessions.Get(OnlineSessionKind.Match) : null;
        var party = sessions.Get(OnlineSessionKind.Party);
        return lobby is { IsCreated: true } ? lobby : party is { IsCreated: true } ? party : null;
    }

    /// <summary>
    /// Sends the platform invite to <paramref name="target"/> for the party we are in. Null when there is nothing to invite to (no created engine session) or the
    /// session is closed (Party privacy 3: the party code refuses the invite itself [W]); the op otherwise.
    /// </summary>
    public static T6OnlineOp? PartyPrivate_SendInvite(OnlineUserId target)
    {
        var online = EngineSession_Online();
        var session = PartyPrivate_CurrentSession();
        if (online == null || session == null)
        {
            LuiCodSeam.Print("sendInvite: not in a party with an online session\n");
            return null;
        }
        if (session.Privacy == T6SessionPrivacy.Closed)
        {
            LuiCodSeam.Print("sendInvite: the party is closed\n");
            return null;
        }
        return online.SendInvite(session.Id, target);
    }

    static void PartyPrivate_SendInvite_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2 || !TryParseXuid(ArgText(cmd.Cmd_Argv(1)), out ulong xuid))
        {
            LuiCodSeam.Print("Error: sendInvite <xuid>\n");
            return;
        }
        if (PartyPrivate_FindFriend(xuid) is not { } friend)
        {
            LuiCodSeam.Print("sendInvite: that player is not a friend\n");
            return;
        }
        PlayerList_LogAction("invite to party", xuid);
        PartyPrivate_SendInvite(friend.Id);
    }

    /// <summary>xshowfriendslist (recomp CL_Live_ShowFriendsList 004dc520 [recomp-unproven]: Steam's "LobbyInvite" overlay): the platform's invite dialog for our session.</summary>
    static void PartyPrivate_ShowFriendsList()
    {
        var online = EngineSession_Online();
        var session = PartyPrivate_CurrentSession();
        if (online != null && session != null)
            online.ShowInviteUi(session.Id);
    }

    /// <summary>The most recent received invite is accepted (acceptInvite / acceptLastGameInvite): the join starts in the next frame.</summary>
    public static bool PartyPrivate_AcceptLastInvite()
    {
        var pp = PP;
        if (pp.Received.Count == 0)
            return false;
        var invite = pp.Received[^1];
        pp.Received.Clear();
        pp.Intents.Enqueue((invite.Session, invite.From));
        return true;
    }

    public static void PartyPrivate_DeclineLastInvite()
    {
        var pp = PP;
        if (pp.Received.Count != 0)
            pp.Received.RemoveAt(pp.Received.Count - 1);
    }

    static void PartyPrivate_JoinByXuid_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2 || !TryParseXuid(ArgText(cmd.Cmd_Argv(1)), out ulong xuid))
        {
            LuiCodSeam.Print("Error: joinplayersessionbyxuid <xuid>\n");
            return;
        }
        PlayerList_LogAction("join session of", xuid);
        PartyPrivate_JoinFriend(xuid);
    }

    /// <summary>
    /// Joins the session a friend offers (the friend's published "+connect_lobby" text). False for a friend that is not joinable (offline, another game, no join
    /// info); the join then proceeds in PartyPrivate_Frame.
    /// </summary>
    public static bool PartyPrivate_JoinFriend(ulong xuid)
    {
        if (PartyPrivate_FindFriend(xuid) is not { IsJoinable: true } friend || PartyPrivate_ParseConnect(friend.JoinInfo) is not { } session)
            return false;
        PP.Intents.Enqueue((session, friend.Id));
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The frame (called by the Live frame's engine step). Order: the friends cache, the engine session of a left party is left, the joins.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void PartyPrivate_Frame()
    {
        var pp = PP;
        var online = EngineSession_Online();
        if (online == null)
        {
            if (pp.Hooked != null)
                PartyPrivate_Reset();
            return;
        }
        PartyPrivate_Hook(online);
        PartyPrivate_FriendsFrame(online);
        PlayerList_PublishPresence(online);
        PartyPrivate_JoinedCheck(online);
        while (pp.Join == null && pp.Intents.Count > 0)
        {
            var (session, from) = pp.Intents.Dequeue();
            PartyPrivate_BeginJoin(online, session, from);
        }
        if (pp.Join is { } join)
            PartyPrivate_StepJoin(online, join);
    }

    /// <summary>We left the host's party (kicked, ended, our own leave): the engine session of that party is left too.</summary>
    static void PartyPrivate_JoinedCheck(IT6Online online)
    {
        var pp = PP;
        if (pp.Join != null || pp.JoinedSession is not { } id)
            return;
        bool client = M.I32(g_partyData + 0x958c) != 0 && M.I32(g_partyData + 0x9584) == 0;
        if (client)
            return;
        online.LeaveSession(id);
        pp.JoinedSession = null;
    }

    static bool PartyPrivate_IsOwnSession(OnlineSessionId id)
    {
        var sessions = EngineSession_Coordinator(false);
        if (sessions == null)
            return false;
        foreach (var kind in new[] { OnlineSessionKind.Party, OnlineSessionKind.Match })
        {
            if (sessions.Get(kind) is { IsCreated: true } own && own.Id == id)
                return true;
        }
        return false;
    }

    // Live_AcceptInvite (007f4670 [recomp-unproven]): an invite to the session we are in prints "Received invite to current session.  Not doing anything about it".
    static void PartyPrivate_BeginJoin(IT6Online online, OnlineSessionId session, OnlineUserId? from)
    {
        var pp = PP;
        if (pp.JoinedSession == session || PartyPrivate_IsOwnSession(session))
        {
            ++pp.IgnoredSameSession;
            LuiCodSeam.Print("Received invite to current session.  Not doing anything about it\n");
            return;
        }
        ++pp.JoinsStarted;
        pp.Join = new PartyJoinAttempt { Session = session, From = from, Stage = PartyJoinStage.Leaving, StartedAt = PNow(), Controller = 0 };
        PartyNet_Log("joining the party of session " + session);
        if (pp.Challenges.Remove(session, out uint challenge))
        {
            // O6, PartyClient_HandleNewLobby 004f56a0 [recomp-unproven]: the private party's host moved to a public lobby; the private party is put to sleep (Party_Sleep(partyToNotify))
            // and stays joined, the lobby join answers with the host's challenge.
            pp.Join!.Challenge = challenge;
            Party_Sleep(g_partyData);
            return;
        }
        // NOT RETAIL: whatever party we are in is left first (retail asks the player first, UI_ShowAcceptInviteWarning, and restarts the game for another
        // product).
        if (pp.LeaveCurrentParties != null)
            pp.LeaveCurrentParties();
        else
        {
            Party_StopParty(g_lobbyData, false);
            Party_StopParty(g_partyData, false);
            Party_Sleep(g_lobbyData);
        }
        if (pp.JoinedSession is { } old)
        {
            online.LeaveSession(old);
            pp.JoinedSession = null;
        }
    }

    static void PartyPrivate_StepJoin(IT6Online online, PartyJoinAttempt join)
    {
        var pp = PP;
        int limit = DvarIntOr("party_connectTimeout", 10000);
        switch (join.Stage)
        {
            case PartyJoinStage.Leaving:
                join.Stage = PartyJoinStage.JoiningSession;
                goto case PartyJoinStage.JoiningSession;
            case PartyJoinStage.JoiningSession:
            {
                if (join.JoinOp == null)
                {
                    if (join.RetryAt != 0 && PNow() - join.RetryAt < 0)
                        return;
                    join.JoinOp = online.JoinSession(join.Session);
                }
                var op = join.JoinOp;
                if (!op.IsDone)
                    return;
                if (op.IsFailed)
                {
                    // Our own session of the kind may still be leaving (the engine completes the leave in its frame): retry a few times.
                    if (op.Result.Code == OnlineResultCode.AlreadyExists && join.Retries < 5)
                    {
                        ++join.Retries;
                        join.JoinOp = null;
                        join.RetryAt = PNow() + 200;
                        return;
                    }
                    PartyNet_Log($"join failed (the engine session join): {op.Result}");
                    PartyPrivate_FailJoin(online, join, PartyPrivate_SessionFailureText(op.Result.Code), show: true);
                    return;
                }
                join.Engaged = true;
                var session = op.Value!;
                // O6: a friend's game lobby is a Match session: the lobby (g_lobbyData, party id 0) is the party we join, the prober's mode setup is the same joinParty protocol.
                uint target = session.Kind == OnlineSessionKind.Match ? g_lobbyData : g_partyData;
                if (target == g_lobbyData && !Live_IsOnlineModeEnabled())
                {
                    PartyNet_Log("join failed: a game lobby cannot be joined outside an online session mode");
                    PartyPrivate_FailJoin(online, join, "@XBOXLIVE_CANTJOINSESSION", show: true);
                    return;
                }
                OnlineUserId? owner = session.Owner ?? online.GetOwner(session.Id);
                var datagram = PartyNet_Datagram();
                if (owner is not { } host || datagram == null || host == online.UserId)
                {
                    PartyNet_Log($"join failed: no party host to talk to (session owner {(owner is { } o ? o.Platform + ":" + o.Text : "unknown")}, party channel {(datagram == null ? "missing" : "present")}, owner is us {(owner is { } o2 && o2 == online.UserId)})");
                    PartyPrivate_FailJoin(online, join, "@XBOXLIVE_CANTJOINSESSION", show: true);
                    return;
                }
                if (pp.PrepareClientParty != null)
                    pp.PrepareClientParty(target, join.Controller);
                else
                    Party_Awake(target, join.Controller);
                join.StartedAt = PNow();
                bool requested = join.Challenge is { } moveChallenge && target == g_lobbyData
                    ? PartyMatch_FollowJoin(join.Controller, datagram.AddressOf(host), moveChallenge, pp.LocalMember?.Invoke())
                    : PartyClient_RequestJoin(target, join.Controller, datagram.AddressOf(host), pp.LocalMember?.Invoke());
                if (!requested)
                {
                    PartyNet_Log("join failed: the joinParty could not be sent (PartyClient_RequestJoin refused it)");
                    PartyPrivate_FailJoin(online, join, "@XBOXLIVE_CANTJOINSESSION", show: true);
                    return;
                }
                join.Target = target;
                if (target == g_lobbyData)
                    E.partyMatch_notRetail.JoinedLobby = join.Session;      // O6: the lobby's engine session is left by PartyMatch_EngineFrame_NotRetail when the party ends
                else
                    pp.JoinedSession = join.Session;
                join.Stage = PartyJoinStage.Requested;
                return;
            }
            case PartyJoinStage.Requested:
            {
                var side = Side(join.Target);
                bool inParty = M.I32(join.Target + 0x958c) != 0;
                bool joining = M.I32(join.Target + 0x9588) != 0;
                if (inParty && !joining)
                {
                    ++pp.JoinsSucceeded;
                    pp.LastJoinFailure = null;
                    pp.Join = null;
                    PartyNet_Log("joined the party of session " + join.Session);
                    return;
                }
                if (!joining && side.JoinFailure != null)
                {
                    // The refusal's text was shown by PartyClient_HandleJoinReply / PartyClient_Frame already.
                    PartyNet_Log($"join failed: the host refused ({side.JoinFailure})");
                    PartyPrivate_FailJoin(online, join, side.JoinFailureText ?? "@XBOXLIVE_CANTJOINSESSION", show: false);
                    return;
                }
                if (PNow() - join.StartedAt > limit + 5000)
                {
                    PartyNet_Log($"join failed: no answer from the host within {limit + 5000} ms");
                    PartyPrivate_FailJoin(online, join, "@XBOXLIVE_CANTJOINSESSION", show: true);
                }
                return;
            }
        }
    }

    /// <summary>Failed join: the text is kept, the engine session left and our own private party started again (retail: Party_JoinAttemptFailed 004f1170 -> Com_Error).</summary>
    static void PartyPrivate_FailJoin(IT6Online online, PartyJoinAttempt join, string text, bool show)
    {
        var pp = PP;
        pp.Join = null;
        pp.LastJoinFailure = text;
        ++pp.JoinsFailed;
        if (join.Engaged)
            online.LeaveSession(join.Session);
        if (pp.JoinedSession == join.Session)
            pp.JoinedSession = null;
        if (E.partyMatch_notRetail.JoinedLobby == join.Session)
            E.partyMatch_notRetail.JoinedLobby = null;
        PartyNet_Log("join failed: " + text);
        if (show)
            PartyNet_ShowError(text);
        if (pp.RestartOwnParty != null)
            pp.RestartOwnParty();
        else
            CL_Party_RestartPrivateParty();
    }

    /// <summary>The engine's failure of a session join -> the t6mp text (generic text for the rest: [R] 00477b10's "@XBOXLIVE_CANTJOINSESSION"). Full: EXE_SERVERISFULL (t6mp.exe 00c888e8 "full").</summary>
    internal static string PartyPrivate_SessionFailureText(OnlineResultCode code) => code switch
    {
        OnlineResultCode.Full => "@EXE_SERVERISFULL",
        OnlineResultCode.NotFound => "@EXE_PARTYNOTHOSTING",
        _ => "@XBOXLIVE_CANTJOINSESSION",
    };

    // =================================================================================================================
    // Leaving
    // =================================================================================================================

    /// <summary>
    /// The player leaves the party it is a client of (the menu's "leave party"): the client arm of Party_StopParty (host told, connection closed after its
    /// grace period), then the engine session of that party. A host stops through xstopprivateparty / xstopparty instead.
    /// </summary>
    public static void PartyPrivate_LeaveClientParty()
    {
        var pp = PP;
        PartyNet_StopParty(g_partyData);
        if (pp.JoinedSession is { } id && EngineSession_Online() is { } online)
            online.LeaveSession(id);
        pp.JoinedSession = null;
        pp.Join = null;
    }
}
