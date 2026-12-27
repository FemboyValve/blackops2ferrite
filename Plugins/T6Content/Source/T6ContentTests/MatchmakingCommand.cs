using Ferrite.Managed;
using T6.Content.LuiCod;

// matchmaking: O6 (Docs/T6OnlinePlan.md section 16), public matchmaking (Find Match) over the in-process fake hub. Needs no install.
// The pure half (PartyMatchmaking.cs) runs for real: three users on one hub, each a T6PartySessions (the lobby's Match session, as the party code creates it) and a T6MatchSearch
// (the prober's search / join state machine) on a virtual clock. The memory half (Party.Matchmaking.cs: the prober's retail memory, the lobby start, the frame hooks) needs the VM;
// the flow scripts Tests/Flow/online_findmatch_mp.txt / _zm.txt drive it in the game.
// Covers: A searches playlist P (no result after the four distance passes) and hosts a public lobby advertised with retail's matchmaking attributes; B (far away) finds A on the second
// (wider) pass, joins its engine session and is accepted; C searches playlist Q, does not find A and hosts its own lobby; a full lobby is not joined; the lobby reaches the autostart
// condition with the minimum player count; the merge rule (exactly one of two equal lobbies merges); the ProbeSorter order and the AddHost refusals; a refused host is blacklisted; a
// Zombies search finds a Zombies lobby only; the hidden-lobby and ready rules.
internal static class MatchmakingCommand
{
    static int failures_;
    static int checks_;
    static int clock_;
    static readonly List<Node> nodes_ = new();

    static void Check(bool condition, string label)
    {
        ++checks_;
        if (condition) return;
        ++failures_;
        Console.Error.WriteLine("FAIL: " + label);
    }

    const int PlaylistP = 5, PlaylistQ = 6;
    const uint Version = 0x1234abcd;
    const int OwnPacks = 6;

    sealed class Node : IDisposable
    {
        public readonly string Name;
        public readonly T6FakeOnline Online;
        public readonly T6PartySessions Sessions;
        public readonly T6SessionHistory History = new();
        public T6MatchSearch? Search;
        public T6PartySession? Lobby;

        public Node(T6FakeOnlineHub hub, string name, string ploc)
        {
            Name = name;
            Online = hub.Attach(name, pingLocation: ploc);
            Sessions = new T6PartySessions(Online);
            nodes_.Add(this);
        }

        public OnlineUserId User => Online.UserId!.Value;

        /// <summary>The lobby start of a miss: a public Match session as CL_Live_StartPartyHost's flags (0x27) and the MatchMakingInfo give it.</summary>
        public T6PartySession HostLobby(int plnum, bool zombies = false, int max = 12, uint version = Version)
        {
            var description = new T6SessionDescription
            {
                Kind = OnlineSessionKind.Match,
                Zombies = zombies,
                MaxMembers = max,
                SessionFlags = 0x27,
                BuildHash = "testbuild",
                Name = "lobby",
            };
            var info = new T6SessionInfo
            {
                PlaylistVersion = version,
                PlaylistNumber = plnum,
                MapPacks = 2,
                TeamSizeMax = max - 1,
                ShowInMatchmaking = true,
                SlotsFree = max - 1,
                LobbyState = 4,
                Map = "mp_nuketown_2020",
                Gametype = "tdm",
                PingLocation = Online.LocalPingLocation,
            };
            Lobby = Sessions.Create(description, info);
            Sessions.SetAwake(OnlineSessionKind.Match, true);
            Pump();
            return Lobby;
        }

        public void Pump() => Online.Pump();

        public T6MatchSearch NewSearch(int plnum, bool zombies = false, T6MatchMode mode = T6MatchMode.Search, int ownMembers = 1, OnlineSessionId ownSession = default,
                                       uint version = Version, int partySize = 1, int minPlayers = 0, int requiredFlags = 0, int retailSearchMode = 0)
        {
            var criteria = new T6MatchCriteria { Zombies = zombies, BuildHash = "testbuild", PlaylistVersion = version, PlaylistNumber = plnum, PartySize = partySize };
            Search = new T6MatchSearch(Online, criteria, new T6MatchSearchOptions(), History, new T6ProbeDvars(), () => clock_, mode, minPlayers, OwnPacks, ownMembers, ownSession, requiredFlags, retailSearchMode);
            Search.Start();
            return Search;
        }

        public void Dispose()
        {
            Sessions.Dispose();
        }
    }

    static void Tick()
    {
        clock_ += 100;
        foreach (var node in nodes_)
        {
            node.Pump();
            node.Search?.Frame();
        }
    }

    static bool Until(Func<bool> condition, int maxTicks = 600)
    {
        for (int i = 0; i < maxTicks; ++i)
        {
            if (condition()) return true;
            Tick();
        }
        return condition();
    }

    static T6OnlineSession Fake(int id, int members, int max, params OnlineAttribute[] attributes) =>
        new(new OnlineSessionId("FAKE", [(byte)id, 1, 2, 3]), null, null, OnlineSessionKind.Match, members, max, null, false, attributes);

    public static int Run()
    {
        failures_ = checks_ = 0;
        T6SessionMapping.BuildHashOverride = "testbuild";
        try
        {
            Tables();
            Prober();
            History();
            LobbyRules();
            FindMatch();
            Merge();
            MergePlanner();
            DedicatedMergeSearch();
            Zombies();
            RefusedHost();
        }
        finally
        {
            T6SessionMapping.BuildHashOverride = null;
            foreach (var node in nodes_) node.Dispose();
            nodes_.Clear();
        }
        Console.WriteLine(failures_ == 0 ? $"PASS matchmaking: {checks_} checks" : $"FAIL matchmaking: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void Tables()
    {
        Check(T6ProbeFlags.SortOrder.SequenceEqual(new[] { 0x1, 0x2, 0x20, 0x8, 0x400, 0x4, 0x100, 0x200, 0x10, 0x80, 0x40 }), "flagSortOrder is the t6mp.exe table");
        Check(T6ProbeFlags.Required == 0x32b, "the required flags are retail's 0x32b");
        Check(T6Prober.PrettyFlags(0x3) == "active qos ", "PrettyFlags: the labels of the set bits");
        var criteria = new T6MatchCriteria { Zombies = false, BuildHash = "b", PlaylistVersion = Version, PlaylistNumber = PlaylistP, PartySize = 2 };
        var query = T6MatchQuery.Build(criteria, OnlineSearchDistance.Far);
        Check(query.Bucket == "ferrite.bo2csharp/mp/b" && query.MinOpenSlots == 2 && query.Distance == OnlineSearchDistance.Far, "query: the bucket, the free slots of the party, the distance");
        var keys = query.Filters.Select(f => f.Value.Key).ToArray();
        Check(keys.SequenceEqual(new[] { "netcode", "plver", "plnum", "showmm" }) && query.Filters.All(f => f.Value.Searchable && f.Compare == OnlineCompare.Equal), "query: the searchable attributes netcode, plver, plnum, showmm");
        Check(query.Filters.First(f => f.Value.Key == "plnum").Value.IntValue == PlaylistP, "query: the playlist number");
        var zm = T6MatchQuery.Build(new T6MatchCriteria { Zombies = true, BuildHash = "b", PlaylistNumber = 1001 }, OnlineSearchDistance.Default);
        Check(zm.Bucket == "ferrite.bo2csharp/zm/b", "query: the zombies bucket");

        var self = new OnlineUserId("FAKE", [9], "me");
        var other = new OnlineUserId("FAKE", [8], "other");
        T6OnlineSession Lobby(OnlineUserId? owner, OnlineSessionKind kind, int members, int max, bool inProgress, int state) =>
            new(new OnlineSessionId("FAKE", [1]), owner, null, kind, members, max, null, inProgress, [OnlineAttribute.OfInt64("lobbystate", state)]);
        Check(T6MatchQuery.Accept(criteria, Lobby(other, OnlineSessionKind.Match, 1, 12, false, 4), self), "accept: a waiting lobby of somebody else");
        Check(!T6MatchQuery.Accept(criteria, Lobby(other, OnlineSessionKind.Party, 1, 12, false, 4), self), "accept: a Party session is not a lobby");
        Check(!T6MatchQuery.Accept(criteria, Lobby(self, OnlineSessionKind.Match, 1, 12, false, 4), self), "accept: our own lobby is skipped (Got ourselves in findsession results)");
        Check(!T6MatchQuery.Accept(criteria, Lobby(other, OnlineSessionKind.Match, 1, 12, true, 4), self), "accept: a running match is not joined");
        Check(!T6MatchQuery.Accept(criteria, Lobby(other, OnlineSessionKind.Match, 11, 12, false, 4), self), "accept: no room for a party of two");
        Check(!T6MatchQuery.Accept(criteria, Lobby(other, OnlineSessionKind.Match, 3, 12, false, 0x10), self), "accept: a lobby counting down to the match (state 0x10) is not joined");
    }

    static void Prober()
    {
        var history = new T6SessionHistory();
        var prober = new T6Prober(new T6ProbeDvars(), history, zombies: false, minPlayers: 2, ownMapPacks: 6);
        var h1 = Fake(1, 3, 12, OnlineAttribute.OfInt64("mappacks", 2));
        var h2 = Fake(2, 5, 12, OnlineAttribute.OfInt64("mappacks", 2));
        var h3 = Fake(3, 2, 12, OnlineAttribute.OfInt64("mappacks", 2));
        var h4 = Fake(4, 9, 12, OnlineAttribute.OfInt64("mappacks", 2));
        Check(prober.AddHost(h1) == T6ProbeAdd.Added && prober.AddHost(h2) == T6ProbeAdd.Added && prober.AddHost(h3) == T6ProbeAdd.Added && prober.AddHost(h4) == T6ProbeAdd.Added, "AddHost: four hosts");
        Check(prober.AddHost(h1) == T6ProbeAdd.Duplicate, "AddHost: a duplicate host is ignored");
        Check(prober.AddHost(Fake(5, 1, 12, OnlineAttribute.OfInt64("mappacks", 2))) == T6ProbeAdd.TooFewPlayers, "AddHost: fewer members than minPlayers is ignored");
        Check(prober.AddHost(Fake(6, 4, 12, OnlineAttribute.OfInt64("mappacks", 0x10))) == T6ProbeAdd.MapPacks, "AddHost: packs we do not own are ignored");
        Check(prober.HostCount == 4 && prober.Hosts.All(h => (h.Flags & (T6ProbeFlags.Candidate | T6ProbeFlags.MinPlayers | T6ProbeFlags.HasDlc)) == (T6ProbeFlags.Candidate | T6ProbeFlags.MinPlayers | T6ProbeFlags.HasDlc)),
              "AddHost: active, minplayers and the desired-pack flag are set");
        history.Blacklist(h3.Id);
        history.Entered(h4.Id);
        var byId = prober.Hosts.ToDictionary(h => h.Session.Id);
        Check(prober.StoreQoS(byId[h1.Id], 120, true, false, false), "StoreQoS: the first answer is stored");
        Check(!prober.StoreQoS(byId[h1.Id], 10, true, false, false) && byId[h1.Id].Ping == 120, "StoreQoS: a second answer for the host is ignored");
        prober.StoreQoS(byId[h2.Id], 40, true, false, false);
        prober.StoreQoS(byId[h3.Id], 30, true, false, false);          // blacklisted
        prober.StoreQoS(byId[h4.Id], 500, true, false, false);         // above qosMaxAllowedPing
        Check((byId[h1.Id].Flags & T6ProbeFlags.XlPing) != 0 && (byId[h1.Id].Flags & T6ProbeFlags.GoodPing) != 0, "StoreQoS: 120 ms is under qosPreferredPing (150)");
        Check((byId[h3.Id].Flags & T6ProbeFlags.NotBlacklisted) == 0, "StoreQoS: a blacklisted session loses notblisted");
        Check((byId[h4.Id].Flags & T6ProbeFlags.GoodPing) == 0 && (byId[h4.Id].Flags & T6ProbeFlags.NotRecent) == 0, "StoreQoS: 500 ms is not a good ping, a recently entered session is not 'notrecent'");
        prober.QoSComplete();
        Check(prober.HostCount == 2 && prober.Hosts[0].Session.Id == h2.Id && prober.Hosts[1].Session.Id == h1.Id,
              "QoSComplete: the blacklisted and the slow host are dropped, the lower ping sorts first");

        // The sorter: a set flag of the sort order beats a lower ping.
        var a = new T6ProbeHost { Session = h1, Flags = T6ProbeFlags.Required | T6ProbeFlags.HasDlc, Ping = 200 };
        var b = new T6ProbeHost { Session = h2, Flags = T6ProbeFlags.Required, Ping = 20 };
        Check(T6ProbeSorter.Prefer(a, b) && !T6ProbeSorter.Prefer(b, a), "ProbeSorter: the desired-pack flag (0x400) outranks the ping");
        var c = new T6ProbeHost { Session = h3, Flags = T6ProbeFlags.Required, Ping = 50, Upload = 5 };
        var d = new T6ProbeHost { Session = h4, Flags = T6ProbeFlags.Required, Ping = 50, Upload = 9 };
        Check(T6ProbeSorter.Prefer(d, c) && !T6ProbeSorter.Prefer(c, d), "ProbeSorter: equal pings sort by the larger upload");
        Check(prober.CountReadyHosts() == 2, "GetHostCount: the hosts with a QoS answer");

        var ids = new[] { Fake(10, 1, 2).Id, Fake(11, 1, 2).Id };
        var small = new T6SessionHistory();
        for (int i = 0; i < T6SessionHistory.RecentCapacity + 1; ++i)
            small.Entered(new OnlineSessionId("FAKE", [(byte)(100 + i)]));
        Check(!small.IsRecent(new OnlineSessionId("FAKE", [100])) && small.IsRecent(new OnlineSessionId("FAKE", [(byte)(100 + T6SessionHistory.RecentCapacity)])), "history: the recent ring keeps the last eight");
        small.Blacklist(ids[0]);
        Check(small.IsBlacklisted(ids[0]) && !small.IsBlacklisted(ids[1]), "history: the blacklist");
    }

    static void History()
    {
        // The ZM prober does not set the desired-pack flag (PartyProbeCatalog::AddHost: only without the zombies mode bit).
        var prober = new T6Prober(new T6ProbeDvars(), new T6SessionHistory(), zombies: true, minPlayers: 0, ownMapPacks: 2);
        prober.AddHost(Fake(1, 3, 8, OnlineAttribute.OfInt64("mappacks", 2)));
        Check(prober.Hosts[0].Flags == (T6ProbeFlags.Candidate | T6ProbeFlags.MinPlayers), "zombies: no desired-pack flag");
    }

    static void LobbyRules()
    {
        byte hidden = T6LobbyRules.UpdatePlayerHiding(0x04, 0, onlinePublic: true, league: false, members: 1, matchedPlayerCount: 4, out bool reveal);
        Check(hidden == 0x06 && !reveal, "hiding: fewer members than party_matchedPlayerCount hides the lobby");
        byte shown = T6LobbyRules.UpdatePlayerHiding(hidden, 0, true, false, 4, 4, out reveal);
        Check(shown == 0x04 && reveal, "hiding: enough members reveal it");
        Check(T6LobbyRules.UpdatePlayerHiding(0x06, 1, true, false, 1, 4, out _) == 0x04, "hiding: the private party never hides");
        Check(T6LobbyRules.UpdatePlayerHiding(0x06, 0, false, false, 1, 4, out _) == 0x04, "hiding: a lobby that is not an online public session is never hidden");
        Check(T6LobbyRules.UpdatePlayerHiding(0x04, 0, true, true, 9, 4, out _) == 0x06 && T6LobbyRules.UpdatePlayerHiding(0x10, 0, true, true, 1, 4, out _) == 0x10,
              "hiding: league play hides until the states 0x10 / 0x20");
        Check(!T6LobbyRules.ShouldAutoStart(1, 2, true, true, true, 0.0f, false, 1), "autostart: below party_minplayers");
        Check(T6LobbyRules.ShouldAutoStart(2, 2, true, true, true, 0.0f, false, 1), "autostart: at party_minplayers");
        Check(!T6LobbyRules.ShouldAutoStart(2, 2, false, true, true, 0.0f, false, 1) && !T6LobbyRules.ShouldAutoStart(2, 2, true, false, true, 0.0f, false, 1) &&
              !T6LobbyRules.ShouldAutoStart(2, 2, true, true, false, 0.0f, false, 1), "autostart: the clients, the teams and the league must be ready");
        Check(!T6LobbyRules.ShouldAutoStart(2, 2, true, true, true, 0.5f, false, 2) && T6LobbyRules.ShouldAutoStart(2, 2, true, true, true, 0.5f, true, 2),
              "autostart: a ready percent with only local members needs party_readyAllowOnlyLocalPlayers");
        Check(T6LobbyRules.EnoughClientsAreReady(0, 0, 0.0f) && !T6LobbyRules.EnoughClientsAreReady(0, 0, 0.5f) && T6LobbyRules.EnoughClientsAreReady(1, 1, 0.5f) && !T6LobbyRules.EnoughClientsAreReady(1, 2, 0.5f),
              "ready percent: Party_EnoughClientsAreReady");
    }

    static void FindMatch()
    {
        var hub = new T6FakeOnlineHub("o6-find", 21) { DatagramLossPercent = 0 };
        using var a = new Node(hub, "alice", "0,0");
        using var b = new Node(hub, "bob", "30,30");          // 70 ms from alice: outside Near (50), inside Default (100)
        using var c = new Node(hub, "carol", "0,10");
        clock_ = 0;

        // ---- A searches playlist P: nothing exists; the four distance passes run, then the search is exhausted (NEWLOBBY on a miss) -------------------------------------
        var searchA = a.NewSearch(PlaylistP);
        Check(searchA.State == T6MatchSearch.StateWaitingForHosts, "A: the search starts in WAITING_FOR_HOSTS");
        Check(Until(() => searchA.State == T6MatchSearch.StateSearchExhausted), "A: no lobby exists, the search is exhausted");
        Check(searchA.FindTasks == 4 && searchA.Pass == 3, "A: one find per distance pass (Near, Default, Far, Worldwide)");
        Check(clock_ >= 3000, "A: the passes are spaced by searchSessionNextTaskDelay (rate limit)");

        // ---- A hosts a public lobby for P ------------------------------------------------------------------------------------------------------------------------------
        a.Search = null;
        var lobby = a.HostLobby(PlaylistP, max: 2);
        Check(Until(() => lobby.IsCreated), "A: the lobby's Match session is created");
        var visibility = hub.VisibilityOf(lobby.Id);
        Check(lobby.Kind == OnlineSessionKind.Match && lobby.Privacy == T6SessionPrivacy.Public && visibility == new T6OnlineVisibility(true, true, false), "A: a public Match session (advertised, friends)");
        var published = lobby.Published;
        Check(published["netcode"].IntValue == 0x82b && published["plver"].IntValue == Version && published["plnum"].IntValue == PlaylistP && published["showmm"].IntValue == 1 &&
              published["srvtype"].IntValue == 1000 && published["isempty"].IntValue == 0 && published["mappacks"].IntValue == 2, "A: the MatchMakingInfo attributes (netcode, playlist version / number, show, server type, packs)");
        Check(published["netcode"].Searchable && published["plver"].Searchable && published["plnum"].Searchable && published["showmm"].Searchable && !published["skill"].Searchable, "A: the search keys are searchable, the skill is not");

        // ---- another playlist version does not match (plver is a searchable filter) ------------------------------------------------------------------------------------
        var searchOld = c.NewSearch(PlaylistP, version: Version + 1);
        Check(Until(() => searchOld.State == T6MatchSearch.StateSearchExhausted) && searchOld.JoinedHost == null && a.Online.GetMembers(lobby.Id).Count == 1, "version: another playlist version does not match (plver)");
        c.Search = null;

        // ---- the autostart condition is not met by the host alone ---------------------------------------------------------------------------------------------------
        Check(!T6LobbyRules.ShouldAutoStart(a.Online.GetMembers(lobby.Id).Count, 2, true, true, true, 0.0f, false, 1), "autostart: one member (the host) is below party_minplayers 2");

        // ---- B searches P: finds A on the second pass, joins its engine session ---------------------------------------------------------------------------------------
        var searchB = b.NewSearch(PlaylistP);
        Check(Until(() => searchB.JoinReady), "B: found A's lobby and joined its engine session");
        Check(searchB.Pass == 1 && searchB.FindTasks == 2, "B: the Near pass found nothing, the Default pass found A (the distance widens)");
        Check(searchB.State == T6MatchSearch.StateAssociating && searchB.JoinedHost is { } host && host.Id == lobby.Id, "B: ASSOCIATING with A's session");
        Check(searchB.Prober.HostCount == 1 && (searchB.Prober.Hosts[0].Flags & T6ProbeFlags.Required) == T6ProbeFlags.Required && (searchB.Prober.Hosts[0].Flags & T6ProbeFlags.Fun) != 0 &&
              (searchB.Prober.Hosts[0].Flags & T6ProbeFlags.Dedicated) == 0 && searchB.Prober.Hosts[0].Ping == 70, "B: A is a valid client host at 70 ms");
        Check(a.Online.GetMembers(lobby.Id).Count == 2, "B: A's engine session has two members");
        searchB.BeginHandshake();
        Check(searchB.State == T6MatchSearch.StateHandshaking && b.History.IsRecent(lobby.Id), "B: HANDSHAKING, the session is recent");
        searchB.HostAccepted();
        Check(searchB.State == T6MatchSearch.StateAllIn && searchB.Finished && searchB.Progress == 100, "B: ALL_IN once the host answered");
        Check(T6LobbyRules.ShouldAutoStart(a.Online.GetMembers(lobby.Id).Count, 2, true, true, true, 0.0f, false, 1), "autostart: two members reach party_minplayers, the countdown starts");

        // ---- C searches playlist Q: A is not found ----------------------------------------------------------------------------------------------------------------------
        var searchC = c.NewSearch(PlaylistQ);
        Check(Until(() => searchC.State == T6MatchSearch.StateSearchExhausted), "C: playlist Q has no lobby, the search is exhausted");
        Check(a.Online.GetMembers(lobby.Id).Count == 2 && searchC.JoinedHost == null, "C: A's lobby of playlist P was not joined");
        c.Search = null;
        var lobbyC = c.HostLobby(PlaylistQ);
        Check(Until(() => lobbyC.IsCreated) && lobbyC.Published["plnum"].IntValue == PlaylistQ && lobbyC.Id != lobby.Id, "C: hosts its own lobby for Q");

        // ---- a full lobby is not joined: C leaves its lobby and searches P; A is full (2 / 2) -----------------------------------------------------------------------
        c.Sessions.Delete(OnlineSessionKind.Match);
        Tick();
        var searchC2 = c.NewSearch(PlaylistP);
        Check(Until(() => searchC2.State == T6MatchSearch.StateSearchExhausted), "full: C's search for P is exhausted");
        Check(searchC2.JoinedHost == null && searchC2.Prober.HostCount == 0 && a.Online.GetMembers(lobby.Id).Count == 2, "full: A's lobby (2 / 2) is not offered and not joined");
        c.Search = null;

        // ---- leaving: B leaves, the lobby has room again, a new search joins ------------------------------------------------------------------------------------------
        b.Online.LeaveSession(lobby.Id);
        b.Search = null;
        Tick();
        var searchC3 = c.NewSearch(PlaylistP);
        Check(Until(() => searchC3.JoinReady) && searchC3.JoinedHost?.Id == lobby.Id, "room again: C joins A's lobby once B left");
        searchC3.BeginHandshake();
        searchC3.HostAccepted();
        c.Search = null;
    }

    static void Merge()
    {
        var hub = new T6FakeOnlineHub("o6-merge", 33) { DatagramLossPercent = 0 };
        nodes_.Clear();
        using var a = new Node(hub, "alice", "0,0");
        using var c = new Node(hub, "carol", "5,0");
        clock_ = 0;
        var lobbyA = a.HostLobby(PlaylistP, max: 12);
        var lobbyC = c.HostLobby(PlaylistP, max: 12);
        Until(() => lobbyA.IsCreated && lobbyC.IsCreated);
        var smaller = Fake(1, 1, 12);
        var bigger = Fake(2, 3, 12);
        Check(T6MergeRule.ShouldMerge(1, lobbyA.Id, bigger) && !T6MergeRule.ShouldMerge(3, lobbyA.Id, smaller), "merge rule: into a lobby with more members, never into a smaller one");
        int order = T6MergeRule.CompareIds(lobbyC.Id, lobbyA.Id);
        Check(order != 0 && T6MergeRule.ShouldMerge(1, lobbyA.Id, Fake(3, 1, 12)) == (T6MergeRule.CompareIds(Fake(3, 1, 12).Id, lobbyA.Id) > 0), "merge rule: equal lobbies merge by session id order");

        var mergeA = a.NewSearch(PlaylistP, mode: T6MatchMode.Merge, ownMembers: 1, ownSession: lobbyA.Id);
        var mergeC = c.NewSearch(PlaylistP, mode: T6MatchMode.Merge, ownMembers: 1, ownSession: lobbyC.Id);
        // The memory half leaves its own lobby when the merge finds a host (PartyMatch_LeaveLobbyForMerge); the test does the same.
        bool leftA = false, leftC = false;
        for (int i = 0; i < 400; ++i)
        {
            if (mergeA.State == T6MatchSearch.StateAssociating && !leftA) { leftA = true; a.Sessions.Delete(OnlineSessionKind.Match); }
            if (mergeC.State == T6MatchSearch.StateAssociating && !leftC) { leftC = true; c.Sessions.Delete(OnlineSessionKind.Match); }
            if ((mergeA.Finished || mergeA.JoinReady) && (mergeC.Finished || mergeC.JoinReady)) break;
            Tick();
        }
        bool aMerged = mergeA.JoinReady, cMerged = mergeC.JoinReady;
        Check(aMerged != cMerged, "merge: exactly one of two equal lobbies merges into the other (no swap)");
        Check(aMerged == (order > 0) && cMerged == (order < 0), "merge: the lobby with the smaller session id merges into the greater one");
        var winner = aMerged ? lobbyC : lobbyA;
        Check((aMerged ? mergeA : mergeC).JoinedHost?.Id == winner.Id && a.Online.GetMembers(winner.Id).Count == 2, "merge: the engine session of the winner has both users");
        Check((aMerged ? mergeC : mergeA).State == T6MatchSearch.StateSearchExhausted, "merge: the other lobby found nobody to merge into and stays");
    }

    // CL_PartyMatchmaking_MergeFrame (0056e1a0, recomp cl_party_matchmaking.cpp:629-684): scripted lobby states for the pure decision.
    static void MergePlanner()
    {
        // Defaults as the retail dvars: party_searchInterval 10000, party_subSearchInterval 30000, party_dedicatedMergeMinPlayers 8; a public lobby's party_minplayers 6.
        T6MergeInputs Make(bool hosting = false, bool onDedicated = false, bool notifyHost = true, int members = 3, int minPlayers = 6, int mergeMin = 8, bool joining = false,
                           bool proberFree = true, int now = 100000, int last = 0) =>
            new(joining, hosting, onDedicated, notifyHost, members, minPlayers, mergeMin, 10000, 30000, proberFree, now, last);

        // The live case (2026-12-04): a client of a dedicated server, 3 of 6 members, our private party hosted -> mode 3, minPlayers = members, dedicated required, notify = the private party.
        var plan = T6MergePlanner.Decide(Make(onDedicated: true));
        Check(plan is { SearchMode: 3, MinPlayers: 3, RequiredFlags: T6ProbeFlags.Dedicated, OnDedicated: true }, "merge plan: a small dedicated lobby searches for a dedicated lobby with at least as many members");
        // A member of a player-hosted lobby (neither hosting nor on a dedicated server) never searches.
        Check(T6MergePlanner.Decide(Make()) is null, "merge plan: a non-host member of a player-hosted lobby does not search (retail)");
        // The dedicated arm needs the private party hosted, the lobby below party_minplayers, a free prober, and waits party_subSearchInterval (not party_searchInterval).
        Check(T6MergePlanner.Decide(Make(onDedicated: true, notifyHost: false)) is null, "merge plan: the dedicated arm needs partyToNotify to be a party we host");
        Check(T6MergePlanner.Decide(Make(onDedicated: true, members: 6)) is null && T6MergePlanner.Decide(Make(onDedicated: true, members: 12)) is null, "merge plan: a dedicated lobby at party_minplayers stays");
        Check(T6MergePlanner.Decide(Make(onDedicated: true, proberFree: false)) is null, "merge plan: no search while the prober is busy");
        Check(T6MergePlanner.Decide(Make(onDedicated: true, joining: true)) is null, "merge plan: no search while joining another party");
        Check(T6MergePlanner.Decide(Make(onDedicated: true, now: 40000, last: 10000)) is null && T6MergePlanner.Decide(Make(onDedicated: true, now: 40001, last: 10000)) is not null,
              "merge plan: the dedicated lobby waits more than party_subSearchInterval (30000) after the last search");
        Check(T6MergePlanner.Decide(Make(onDedicated: true, now: 5000, last: 5000 + 7000)) is null, "merge plan: the jitter (lastSessionSearch in the future) delays the search");
        // A lobby we host below party_minplayers: mode 3, no minimum, no required flags; interval party_searchInterval.
        plan = T6MergePlanner.Decide(Make(hosting: true, members: 1));
        Check(plan is { SearchMode: 3, MinPlayers: 0, RequiredFlags: 0, OnDedicated: false }, "merge plan: a hosted lobby below party_minplayers searches (mode 3)");
        Check(T6MergePlanner.Decide(Make(hosting: true, members: 1, now: 10000, last: 0)) is null && T6MergePlanner.Decide(Make(hosting: true, members: 1, now: 10001, last: 0)) is not null,
              "merge plan: a hosted lobby waits party_searchInterval (10000)");
        Check(T6MergePlanner.Decide(Make(hosting: true, members: 6, mergeMin: 8)) is null, "merge plan: a hosted lobby between party_minplayers and the dedicated merge size stays");
        // At the dedicated merge size a hosted lobby looks for a dedicated server (mode 4, dedicated required); a merge size of 0 falls back to party_minplayers.
        plan = T6MergePlanner.Decide(Make(hosting: true, members: 8, mergeMin: 8));
        Check(plan is { SearchMode: 4, MinPlayers: 0, RequiredFlags: T6ProbeFlags.Dedicated, OnDedicated: false }, "merge plan: a hosted lobby at party_dedicatedMergeMinPlayers searches dedicated servers (mode 4)");
        Check(T6MergePlanner.Decide(Make(hosting: true, members: 6, mergeMin: 0)) is { SearchMode: 4 }, "merge plan: party_dedicatedMergeMinPlayers 0 uses party_minplayers");
        Check(T6MergePlanner.Decide(Make(onDedicated: true, hosting: false, members: 2, minPlayers: 2)) is null, "merge plan: a full-enough dedicated lobby (members == party_minplayers) never mode 4");
    }

    // The search a dedicated-lobby client starts: minPlayers and requiredFlags reach the prober; a lobby that is not dedicated cannot be chosen; our own session is not a result.
    static void DedicatedMergeSearch()
    {
        var hub = new T6FakeOnlineHub("o6-dmerge", 66) { DatagramLossPercent = 0 };
        nodes_.Clear();
        using var a = new Node(hub, "alice", "0,0");
        using var b = new Node(hub, "bob", "5,0");
        clock_ = 0;
        var lobbyA = a.HostLobby(PlaylistP, max: 12);
        Until(() => lobbyA.IsCreated);
        var search = b.NewSearch(PlaylistP, mode: T6MatchMode.Merge, ownMembers: 1, ownSession: default, minPlayers: 0, requiredFlags: T6ProbeFlags.Dedicated, retailSearchMode: 3);
        Check(search.RetailSearchMode == 3 && search.Prober.RequiredFlags == T6ProbeFlags.Dedicated && search.Mode == T6MatchMode.Merge, "dedicated merge: the search carries retail's search mode and required flags");
        Until(() => search.Finished || search.JoinReady);
        Check(!search.JoinReady && search.State == T6MatchSearch.StateSearchExhausted, "dedicated merge: a player-hosted lobby is not a dedicated lobby, so a search that requires a dedicated one finds nobody");
        var needsMore = b.NewSearch(PlaylistP, mode: T6MatchMode.Merge, ownMembers: 5, ownSession: default, minPlayers: 5, requiredFlags: 0, retailSearchMode: 3);
        Until(() => needsMore.Finished || needsMore.JoinReady);
        Check(!needsMore.JoinReady, "dedicated merge: a lobby with fewer members than minPlayers is ignored");
    }

    static void Zombies()
    {
        var hub = new T6FakeOnlineHub("o6-zm", 44) { DatagramLossPercent = 0 };
        nodes_.Clear();
        using var z1 = new Node(hub, "zed", "0,0");
        using var z2 = new Node(hub, "zoe", "5,5");
        using var m1 = new Node(hub, "max", "5,0");
        clock_ = 0;
        var zmLobby = z1.HostLobby(1001, zombies: true, max: 4);
        var mpLobby = m1.HostLobby(1001, zombies: false, max: 4);
        Until(() => zmLobby.IsCreated && mpLobby.IsCreated);
        Check(zmLobby.Published["plnum"].IntValue == 1001 && zmLobby.Description.Zombies, "zm: the lobby carries the zombies playlist number (+1000)");
        var search = z2.NewSearch(1001, zombies: true);
        Check(Until(() => search.JoinReady) && search.JoinedHost?.Id == zmLobby.Id, "zm: a zombies search finds the zombies lobby only (the multiplayer lobby has the same number)");
        Check(search.Prober.HostCount == 1 && (search.Prober.Hosts[0].Flags & T6ProbeFlags.HasDlc) == 0, "zm: no desired-pack flag in Zombies");
    }

    static void RefusedHost()
    {
        var hub = new T6FakeOnlineHub("o6-refuse", 55) { DatagramLossPercent = 0 };
        nodes_.Clear();
        using var a = new Node(hub, "alice", "0,0");
        using var b = new Node(hub, "bob", "5,0");
        using var c = new Node(hub, "carol", "0,5");
        clock_ = 0;
        var lobbyA = a.HostLobby(PlaylistP, max: 12);
        var lobbyC = c.HostLobby(PlaylistP, max: 12);
        Until(() => lobbyA.IsCreated && lobbyC.IsCreated);
        var search = b.NewSearch(PlaylistP);
        Check(Until(() => search.JoinReady), "refused: bob found a lobby");
        var first = search.JoinedHost!.Id;
        var other = first == lobbyA.Id ? lobbyC : lobbyA;
        Check(search.Prober.HostCount == 2, "refused: both lobbies are candidates");
        search.BeginHandshake();
        search.HostRefused("full");
        Check(search.State == T6MatchSearch.StateHostFailed && b.History.IsBlacklisted(first) && search.HostsFailed == 1 && search.LastError == "full", "refused: the host is blacklisted");
        Tick();
        Check(!(first == lobbyA.Id ? a : c).Online.GetMembers(first).Contains(b.User), "refused: the engine session of the refusing host is left");
        Check(Until(() => search.JoinReady) && search.JoinedHost?.Id == other.Id, "refused: the next host of the sorted list is tried");
        search.BeginHandshake();
        search.HostAccepted();
        Check(search.State == T6MatchSearch.StateAllIn, "refused: the second host accepts");
    }
}
