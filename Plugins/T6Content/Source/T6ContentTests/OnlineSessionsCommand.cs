using Ferrite.Managed;
using T6.Content.LuiCod;

// online-sessions: O3 (Docs/T6OnlinePlan.md section 11), the retail sessions on the engine's sessions, over the in-process fake hub.
// Covers the pure half (PartySessions.cs): bucket, privacy fold -> visibility, settings, the attributes of the MatchMakingInfo and the QoS
// payload, the diff updates, a host's private party found by a second user, privacy changes, Party / Match membership across
// Party_Sleep / Party_Awake (D1), the presence join info and its clearing. The memory half (XSessionCreate's matchmaking arm, the
// TaskManager2 tasks) needs the VM and runs in the game (see the plan: no flow reaches an online party before O5). Needs no install.
internal static class OnlineSessionsCommand
{
    static int failures_;
    static int checks_;

    static void Check(bool condition, string label)
    {
        ++checks_;
        if (condition) return;
        ++failures_;
        Console.Error.WriteLine("FAIL: " + label);
    }

    static void PumpAll(params T6FakeOnline[] users)
    {
        for (int round = 0; round < 3; ++round)
            foreach (var user in users) user.Pump();
    }

    static T6SessionInfo Info(string map = "mp_nuketown_2020", string gametype = "tdm", string ploc = "0,0") => new()
    {
        PlaylistVersion = 0xcafe1234,
        PlaylistNumber = 7,
        MapPacks = 2,
        TeamSizeMax = 6,
        IsEmpty = false,
        ShowInMatchmaking = true,
        SlotsFree = 17,
        MaxLocalPlayers = 1,
        AllowGuests = true,
        LobbyState = 4,
        Geo1 = 11,
        Geo2 = 22,
        Geo3 = 33,
        Geo4 = 44,
        Map = map,
        Gametype = gametype,
        PingLocation = ploc,
    };

    static T6SessionDescription Description(OnlineSessionKind kind, int flags, bool zombies = false, int max = 18) => new()
    {
        Kind = kind,
        Zombies = zombies,
        MaxMembers = max,
        SessionFlags = flags,
        BuildHash = "testbuild",
        Name = kind == OnlineSessionKind.Match ? "lobby" : "party",
    };

    public static int Run()
    {
        failures_ = checks_ = 0;
        Mapping();
        PrivatePartyIsFound();
        PrivacyChanges();
        InfoUpdates();
        SleepAwakeMovesMembership();
        PresenceAndLeave();
        CreateStillRunning();
        TaskArms();
        Console.WriteLine(failures_ == 0 ? $"PASS online-sessions: {checks_} checks" : $"FAIL online-sessions: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void Mapping()
    {
        Check(T6SessionMapping.Bucket(false, "abc") == "ferrite.bo2csharp/mp/abc", "bucket: multiplayer");
        Check(T6SessionMapping.Bucket(true, "abc") == "ferrite.bo2csharp/zm/abc", "bucket: zombies");
        Check(T6SessionMapping.BuildHash.Length == 16, "build hash: 8 bytes of the module version id as hex");
        T6SessionMapping.BuildHashOverride = "fixed";
        Check(T6SessionMapping.Bucket(false) == "ferrite.bo2csharp/mp/fixed", "bucket: the build hash override");
        T6SessionMapping.BuildHashOverride = null;

        // The 006efb70 fold of the privacy setting into 0x2f: 0 clears 0x340, 1 sets 0x40, 2 sets 0x200, 3 sets 0x300.
        Check(T6SessionMapping.PrivacyFromFlags(0x2f) == T6SessionPrivacy.Public, "privacy: 0x2f public");
        Check(T6SessionMapping.PrivacyFromFlags(0x6f) == T6SessionPrivacy.FriendsOnly, "privacy: 0x40 friends only");
        Check(T6SessionMapping.PrivacyFromFlags(0x22f) == T6SessionPrivacy.InviteOnly, "privacy: 0x200 invite only");
        Check(T6SessionMapping.PrivacyFromFlags(0x32f) == T6SessionPrivacy.Closed, "privacy: 0x300 closed");
        Check(T6SessionMapping.PrivacyFromFlags(0x72f) == T6SessionPrivacy.Closed, "privacy: the theater flags 0x700 close");
        Check(T6SessionMapping.Visibility(T6SessionPrivacy.Public) == new T6OnlineVisibility(true, true, false), "visibility: public");
        Check(T6SessionMapping.Visibility(T6SessionPrivacy.FriendsOnly) == new T6OnlineVisibility(false, true, false), "visibility: friends only");
        Check(T6SessionMapping.Visibility(T6SessionPrivacy.InviteOnly) == new T6OnlineVisibility(false, false, true), "visibility: invite only");
        Check(T6SessionMapping.Visibility(T6SessionPrivacy.Closed) == new T6OnlineVisibility(false, false, true), "visibility: closed");
        Check(T6SessionMapping.JoinInProgress(0x2f, true) && !T6SessionMapping.JoinInProgress(0x42f, true) && !T6SessionMapping.JoinInProgress(0x2f, false),
            "join in progress: the dvar and the 0x400 bit");

        var settings = T6SessionMapping.Settings(Description(OnlineSessionKind.Match, 0x2f, zombies: true, max: 12), Info());
        Check(settings.Bucket == "ferrite.bo2csharp/zm/testbuild" && settings.MaxMembers == 12 && settings.AdvertisedInSearch && settings.JoinInProgress,
            "settings: bucket, slots, advertised, join in progress");

        var attributes = T6SessionMapping.Attributes(Info(), T6SessionPrivacy.Public).ToDictionary(a => a.Key);
        foreach (string key in new[] { "netcode", "plver", "plnum", "mappacks", "teamsize", "isempty", "showmm", "srvtype", "geo1", "geo2", "geo3", "geo4" })
            Check(attributes.TryGetValue(key, out var a) && a.Searchable, "attribute " + key + " is searchable");
        foreach (string key in new[] { "map", "gametype", "ploc", "slotsfree", "lobbystate", "privacy", "skill", "maxlocal", "guests", "endsoon", "joining" })
            Check(attributes.TryGetValue(key, out var a) && !a.Searchable, "attribute " + key + " is not searchable");
        Check(!attributes.ContainsKey("zmloc") && !attributes.ContainsKey("zmgroup"), "empty strings are omitted");
        Check(attributes["plver"].IntValue == 0xcafe1234 && attributes["netcode"].IntValue == 0x82b && attributes["map"].StringValue == "mp_nuketown_2020",
            "attribute values");
        var zm = T6SessionMapping.Attributes(Info() with { ZmLocation = "town", ZmGroup = "zclassic" }, T6SessionPrivacy.Public).ToDictionary(a => a.Key);
        Check(zm["zmloc"].StringValue == "town" && zm["zmgroup"].StringValue == "zclassic", "zombies location and group");
        var clipped = T6SessionMapping.Attributes(Info(ploc: new string('x', 300)), T6SessionPrivacy.Public, 256).ToDictionary(a => a.Key);
        Check(!clipped.ContainsKey("ploc"), "a ping location above the value limit is omitted");
        var longMap = T6SessionMapping.Attributes(Info(map: new string('m', 400)), T6SessionPrivacy.Public, 256).ToDictionary(a => a.Key);
        Check(longMap["map"].StringValue.Length == 256, "a long text is clipped to the value limit");
        Check(Info() == Info() && Info() != Info(map: "mp_raid"), "the snapshot is a value (equal when nothing changed)");
    }

    static void PrivatePartyIsFound()
    {
        var hub = new T6FakeOnlineHub("o3-find");
        var alice = hub.Attach("alice", pingLocation: "5,5");
        var bob = hub.Attach("bob", pingLocation: "15,15");
        using var sessions = new T6PartySessions(alice);
        var party = sessions.Create(Description(OnlineSessionKind.Party, 0x21), Info(ploc: alice.LocalPingLocation));
        PumpAll(alice, bob);
        Check(party.IsCreated && party.Id.IsValid, "the party session is created");
        Check(party.Kind == OnlineSessionKind.Party, "the kind");

        var query = new OnlineSessionQuery { Bucket = T6SessionMapping.Bucket(false, "testbuild") };
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("plver", 0xcafe1234, searchable: true)));
        var found = bob.FindSessions(query);
        Check(found.IsDone && found.IsOk && found.Value is { Count: 1 }, "a second user finds the party by bucket and playlist version");
        var hit = found.Value![0];
        Check(hit.Id == party.Id && hit.Kind == OnlineSessionKind.Party && hit.MaxMembers == 18, "the found session is the party");
        Check(hit.Find("map") is { StringValue: "mp_nuketown_2020" } && hit.Find("gametype") is { StringValue: "tdm" }, "map and gametype attributes");
        Check(hit.Find("ploc") is { StringValue: "5,5" }, "the ping location attribute is the local one");
        Check(hit.Find("slotsfree") is { IntValue: 17 } && hit.Find("teamsize") is { IntValue: 6 } && hit.Find("showmm") is { IntValue: 1 }, "qos and matchmaking attributes");
        Check(hit.PingEstimate is { } ping && ping.TotalMilliseconds > 0, "the search result carries a ping estimate from the locations");

        query.Filters.Clear();
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("plver", 1, searchable: true)));
        Check(bob.FindSessions(query).Value is { Count: 0 }, "another playlist version does not match");
        var other = new OnlineSessionQuery { Bucket = T6SessionMapping.Bucket(false, "otherbuild") };
        Check(bob.FindSessions(other).Value is { Count: 0 }, "another build does not match");
        var zombies = new OnlineSessionQuery { Bucket = T6SessionMapping.Bucket(true, "testbuild") };
        Check(bob.FindSessions(zombies).Value is { Count: 0 }, "the zombies bucket does not match a multiplayer party");
    }

    static void PrivacyChanges()
    {
        var hub = new T6FakeOnlineHub("o3-privacy");
        var alice = hub.Attach("alice");
        var bob = hub.Attach("bob");
        using var sessions = new T6PartySessions(alice);
        var party = sessions.Create(Description(OnlineSessionKind.Party, 0x21), Info());
        PumpAll(alice, bob);
        var query = new OnlineSessionQuery { Bucket = T6SessionMapping.Bucket(false, "testbuild") };
        Check(hub.VisibilityOf(party.Id) == new T6OnlineVisibility(true, true, false), "created public");

        var friends = sessions.Modify(OnlineSessionKind.Party, Info(), T6SessionPrivacy.FriendsOnly);
        PumpAll(alice, bob);
        Check(friends.Count >= 1 && friends.All(op => op.IsDone && op.IsOk), "friends only: the calls completed");
        Check(hub.VisibilityOf(party.Id) == new T6OnlineVisibility(false, true, false), "friends only: visibility");
        Check(bob.FindSessions(query).Value is { Count: 0 }, "friends only: not found by a search");
        Check(alice.GetAttributes(party.Id).Any(a => a.Key == "privacy" && a.IntValue == (int)T6SessionPrivacy.FriendsOnly), "friends only: the privacy attribute");

        sessions.Modify(OnlineSessionKind.Party, Info(), T6SessionPrivacy.InviteOnly);
        PumpAll(alice, bob);
        Check(hub.VisibilityOf(party.Id) == new T6OnlineVisibility(false, false, true), "invite only: visibility");
        Check(party.Privacy == T6SessionPrivacy.InviteOnly, "invite only: the session's privacy");

        var same = sessions.Modify(OnlineSessionKind.Party, Info(), T6SessionPrivacy.InviteOnly);
        Check(same.Count == 0, "no change, no call");

        sessions.Modify(OnlineSessionKind.Party, Info(), T6SessionPrivacy.Public);
        PumpAll(alice, bob);
        Check(hub.VisibilityOf(party.Id) == new T6OnlineVisibility(true, true, false), "public again: visibility");
        Check(bob.FindSessions(query).Value is { Count: 1 }, "public again: found");

        // Closed: invite-only on the engine, the presence join info is withdrawn.
        sessions.Awake(OnlineSessionKind.Party);
        PumpAll(alice, bob);
        Check(hub.JoinInfoOf("alice") == T6PartySessions.ConnectPrefix + party.Id, "open party: join info published");
        sessions.Modify(OnlineSessionKind.Party, Info(), T6SessionPrivacy.Closed);
        sessions.Frame();
        Check(hub.JoinInfoOf("alice") == "", "closed party: join info withdrawn");
        Check(hub.VisibilityOf(party.Id) == new T6OnlineVisibility(false, false, true), "closed: visibility");
    }

    static void InfoUpdates()
    {
        var hub = new T6FakeOnlineHub("o3-info");
        var alice = hub.Attach("alice");
        using var sessions = new T6PartySessions(alice);
        var match = sessions.Create(Description(OnlineSessionKind.Match, 0x2f), Info());
        PumpAll(alice);
        var before = alice.GetAttributes(match.Id).ToDictionary(a => a.Key);
        Check(before["slotsfree"].IntValue == 17 && before["teamsize"].IntValue == 6, "initial attributes");

        var changed = Info() with { SlotsFree = 15, TeamSizeMax = 4, PlaylistNumber = 12, Map = "mp_raid", IsEmpty = true, Joining = true };
        var ops = sessions.Modify(OnlineSessionKind.Match, changed, T6SessionPrivacy.Public);
        PumpAll(alice);
        Check(ops.Count == 1 && ops[0].IsDone && ops[0].IsOk, "one attribute call for the changed values (no visibility call)");
        var after = alice.GetAttributes(match.Id).ToDictionary(a => a.Key);
        Check(after["slotsfree"].IntValue == 15 && after["teamsize"].IntValue == 4 && after["plnum"].IntValue == 12 && after["map"].StringValue == "mp_raid",
            "the changed attributes arrived");
        Check(after["isempty"].IntValue == 1 && after["joining"].BoolValue, "searchable and flag attributes changed");
        Check(after["plver"].IntValue == before["plver"].IntValue && after["gametype"].StringValue == "tdm", "the others are untouched");
        Check(match.Published["slotsfree"].IntValue == 15, "the session remembers what it published");
        Check(sessions.Modify(OnlineSessionKind.Match, changed, T6SessionPrivacy.Public).Count == 0, "an equal snapshot sends nothing");
    }

    static void SleepAwakeMovesMembership()
    {
        var hub = new T6FakeOnlineHub("o3-sleep");
        var alice = hub.Attach("alice");
        var bob = hub.Attach("bob");
        using var sessions = new T6PartySessions(alice);

        // The private party is awake: alice is a member of the Party session.
        var party = sessions.Create(Description(OnlineSessionKind.Party, 0x21), Info());
        sessions.Awake(OnlineSessionKind.Party);
        PumpAll(alice, bob);
        var partyId = party.Id;
        Check(alice.GetMembers(partyId).Count == 1 && hub.SessionIds.Contains(partyId), "party awake: the host is in the Party session");
        Check(bob.JoinSession(partyId).IsOk, "a friend joins the party");
        PumpAll(alice, bob);
        Check(alice.GetMembers(partyId).Count == 2, "the party has two members");

        // The lobby wakes, the party sleeps: the members leave the Party session; the Match session now holds the host.
        var lobby = sessions.Create(Description(OnlineSessionKind.Match, 0x2f), Info());
        sessions.Sleep(OnlineSessionKind.Party);
        sessions.Awake(OnlineSessionKind.Match);
        PumpAll(alice, bob);
        Check(sessions.Get(OnlineSessionKind.Party) == null && party.Left, "party asleep: the Party session is left");
        Check(!alice.GetMembers(partyId).Contains(alice.UserId!.Value), "party asleep: the host is no longer a member of the Party session");
        Check(hub.SessionIds.Contains(lobby.Id) && alice.GetMembers(lobby.Id).Contains(alice.UserId!.Value), "lobby awake: the host is in the Match session");
        Check(hub.JoinInfoOf("alice") == T6PartySessions.ConnectPrefix + lobby.Id, "the join info follows the awake session");

        // Back to the party (keep-together): the Party session is recreated; the Match session is retained across the sleep.
        sessions.Sleep(OnlineSessionKind.Match);
        sessions.Awake(OnlineSessionKind.Party);
        PumpAll(alice, bob);
        var again = sessions.Get(OnlineSessionKind.Party);
        Check(again != null && again != party && again.IsCreated && again.Id != partyId, "party awake again: a new Party session was created (keep-together)");
        Check(sessions.Get(OnlineSessionKind.Match) is { IsCreated: true } retained && retained.Id == lobby.Id && hub.SessionIds.Contains(lobby.Id),
            "match asleep: the Match session is retained");
        Check(again != null && hub.JoinInfoOf("alice") == T6PartySessions.ConnectPrefix + again.Id, "the join info is the party again");
        Check(again != null && alice.GetMembers(again.Id).Contains(alice.UserId!.Value), "the host is a member of the new Party session");
    }

    static void PresenceAndLeave()
    {
        var hub = new T6FakeOnlineHub("o3-presence");
        var alice = hub.Attach("alice");
        using var sessions = new T6PartySessions(alice);
        Check(hub.JoinInfoOf("alice") == "", "no join info before a session");
        var party = sessions.Create(Description(OnlineSessionKind.Party, 0x21), Info());
        PumpAll(alice);
        Check(hub.JoinInfoOf("alice") == "", "a party that is not awake publishes nothing");
        sessions.Awake(OnlineSessionKind.Party);
        Check(hub.JoinInfoOf("alice") == T6PartySessions.ConnectPrefix + party.Id && sessions.PresenceJoinInfo.StartsWith("+connect_lobby "),
            "an awake joinable party publishes +connect_lobby <session id>");
        sessions.Delete(OnlineSessionKind.Party);
        PumpAll(alice);
        Check(hub.JoinInfoOf("alice") == "" && sessions.PresenceJoinInfo == "", "deleting the party clears the join info");
        Check(!hub.SessionIds.Contains(party.Id), "the session is gone from the hub");

        var lobby = sessions.Create(Description(OnlineSessionKind.Match, 0x2f), Info());
        sessions.Awake(OnlineSessionKind.Match);
        PumpAll(alice);
        Check(hub.JoinInfoOf("alice") == T6PartySessions.ConnectPrefix + lobby.Id, "an awake lobby publishes its id");
        sessions.LeaveAll();
        PumpAll(alice);
        Check(hub.JoinInfoOf("alice") == "" && sessions.Get(OnlineSessionKind.Match) == null && hub.SessionCount == 0, "leave all: presence cleared, no session left");

        var failing = hub.Attach("carol", signedIn: false);
        using var offline = new T6PartySessions(failing);
        var dead = offline.Create(Description(OnlineSessionKind.Party, 0x21), Info());
        Check(dead.IsFailed && !dead.IsCreated, "a signed-out user's session fails (the createHostSession task then fails)");
        offline.Awake(OnlineSessionKind.Party);
        Check(hub.JoinInfoOf("carol") == "", "a failed session publishes nothing");
    }

    static void CreateStillRunning()
    {
        var hub = new T6FakeOnlineHub("o3-lag") { OperationLagSteps = 2, AutoStepOnPump = false };
        var alice = hub.Attach("alice");
        using var sessions = new T6PartySessions(alice);
        var match = sessions.Create(Description(OnlineSessionKind.Match, 0x2f), Info());
        Check(!match.CreateOp.IsDone, "the create is still running");
        var early = sessions.Modify(OnlineSessionKind.Match, Info() with { SlotsFree = 3 }, T6SessionPrivacy.FriendsOnly);
        Check(early.Count == 0, "a modify during the create starts nothing yet");
        for (int i = 0; i < 12 && !(match.IsCreated && alice.GetAttributes(match.Id).Any(a => a.Key == "slotsfree" && a.IntValue == 3)); ++i)
        {
            hub.Step();
            alice.Pump();
        }
        Check(match.IsCreated, "the create completed");
        Check(alice.GetAttributes(match.Id).Any(a => a.Key == "slotsfree" && a.IntValue == 3), "the change asked during the create was applied after it");
        Check(hub.VisibilityOf(match.Id) == new T6OnlineVisibility(false, true, false), "the privacy asked during the create was applied after it");

        // A session left while its create runs leaves as soon as the create completes (no stray session).
        var hub2 = new T6FakeOnlineHub("o3-lag2") { OperationLagSteps = 2, AutoStepOnPump = false };
        var dave = hub2.Attach("dave");
        using var sessions2 = new T6PartySessions(dave);
        var pending = sessions2.Create(Description(OnlineSessionKind.Match, 0x2f), Info());
        sessions2.Delete(OnlineSessionKind.Match);
        for (int i = 0; i < 12; ++i)
        {
            hub2.Step();
            dave.Pump();
        }
        Check(pending.CreateOp.IsDone && pending.Left && hub2.SessionCount == 0, "a create abandoned while running leaves the session it created");
    }

    // ---- TaskManager2's remote / nested / disconnect arms (Party.Tasks.Remote.cs, LiveSignIn.cs) ----------------------------------------

    static T6OnlineOp<bool> NewOp(T6FakeOnline user) => new(user.Dispatcher);

    static void TaskArms()
    {
        var hub = new T6FakeOnlineHub("o3-tasks");
        var alice = hub.Attach("alice");
        var mem = new T6.Content.Hks.HksMemory();
        var vm = new T6.Content.Hks.HksVm(mem);
        var dvars = new T6.Content.LuiCod.Dvars();
        var engine = new LuiCodEngine();
        engine.Dvars = dvars;
        var log = new List<string>();
        engine.Print = log.Add;
        using var vmScope = vm.Enter();
        using var dvarScope = dvars.Enter();
        using var engineScope = engine.Enter();
        int clock = 1000;
        LuiCodParty.TestClock = () => clock;
        try
        {
            LuiCodParty.TaskTest_Map(mem);
            engine.liveConnectionState = 10;
            var calls = new List<string>();
            var states = new Dictionary<string, int>();
            uint Def(uint address, uint flags, string name) => LuiCodParty.TaskTest_Register(address, flags, name,
                t => { calls.Add(name + ":ok"); states[name + ":ok"] = LuiCodParty.TaskTest_State(t); return true; },
                t => { calls.Add(name + ":fail"); states[name + ":fail"] = LuiCodParty.TaskTest_State(t); return true; });
            uint remote = Def(0x00c8ff00, 2, "testRemote");
            uint nested = Def(0x00c8ff20, 8, "testNested");
            void Frame() { clock += 10; LuiCodParty.TaskManager2_TaskFrame(0); }

            // Success: the success callback, state 6, the record freed by the next pass.
            var ok = NewOp(alice);
            uint t1 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [ok]);
            Frame();
            Check(calls.Count == 0, "a remote task whose call is pending runs no callback");
            ok.Succeed(true);
            Frame();
            Check(calls.SequenceEqual(["testRemote:ok"]) && states["testRemote:ok"] == 3, "remote success: the success callback ran in state 3");
            Check(log.Any(l => l.Contains("completed in")), "remote success: the completed line");
            Frame();
            Check(LuiCodParty.TaskTest_IsFree(t1), "remote success: the record is freed");

            // Failure (00475900 status 3): the failure callback once, the error line, the record freed.
            calls.Clear(); log.Clear();
            var bad = NewOp(alice);
            uint t2 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [bad]);
            bad.Fail(OnlineResultCode.NetworkError);
            Frame();
            Check(calls.SequenceEqual(["testRemote:fail"]), "remote failure: the failure callback ran once");
            Check(log.Any(l => l.Contains("failed [BD_CONNECTION_RESET (109)]")), "remote failure: the error line names the code");
            Frame();
            Check(LuiCodParty.TaskTest_IsFree(t2) && calls.Count == 1, "remote failure: the record is freed, no second callback");

            // The engine's timeout result (status 4).
            calls.Clear(); log.Clear();
            var slow = NewOp(alice);
            uint t3 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [slow]);
            slow.Fail(OnlineResultCode.Timeout);
            Frame();
            Check(calls.SequenceEqual(["testRemote:fail"]) && log.Any(l => l.Contains("timed out after")), "remote timeout status: failure callback and the timed out line");
            Frame();
            Check(LuiCodParty.TaskTest_IsFree(t3), "remote timeout status: the record is freed");

            // A task nothing started (no online service): it fails with BD_SERVICE_NOT_AVAILABLE at its first frame.
            calls.Clear(); log.Clear();
            uint t4 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, null);
            Frame();
            Check(calls.SequenceEqual(["testRemote:fail"]) && log.Any(l => l.Contains("BD_SERVICE_NOT_AVAILABLE")), "remote without calls: fails as service not available");
            Frame();
            Check(LuiCodParty.TaskTest_IsFree(t4), "remote without calls: freed");

            // The task timeout (008c77e0): the call never completes; past the timeout the failure callback runs, the calls are abandoned,
            // state 7; the record is freed in the pass after.
            calls.Clear(); log.Clear();
            var never = NewOp(alice);
            uint t5 = LuiCodParty.TaskTest_Start(remote, 0, 0, 500, [never]);
            Frame();
            Check(calls.Count == 0, "task timeout: nothing before the limit");
            clock += 600;
            Frame();
            Check(calls.SequenceEqual(["testRemote:fail"]) && LuiCodParty.TaskTest_Abandoned(t5) && LuiCodParty.TaskTest_State(t5) == 7,
                "task timeout: the failure callback, the calls abandoned, state 7");
            Check(log.Any(l => l.StartsWith("Task testRemote timed out after")), "task timeout: the timed out line");
            Frame();
            Check(LuiCodParty.TaskTest_IsFree(t5) && calls.Count == 1, "task timeout: freed, no second callback");

            // A lost Demonware connection (008c76d0): pending remote tasks fail at once and are freed.
            calls.Clear(); log.Clear();
            var pending = NewOp(alice);
            uint t6 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [pending]);
            engine.liveConnectionState = 1;
            Frame();
            Check(calls.SequenceEqual(["testRemote:fail"]) && LuiCodParty.TaskTest_IsFree(t6) && LuiCodParty.TaskTest_Abandoned(t6) is false,
                "disconnected: the pending remote task failed and freed (state forgotten with the record)");
            Check(log.Any(l => l.Contains("is set to cancelled")), "disconnected: the cancelled line");
            engine.liveConnectionState = 10;

            // The record reuse releases the reference (00663016): a new task on the freed record starts clean.
            uint t7 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [NewOp(alice)]);
            Check(t7 == t6 || t7 != 0, "record reuse: a task is created without a trap");

            // A nested (platform) task follows its child: child success -> the child's state 4, then the parent's success callback.
            calls.Clear(); log.Clear();
            var childOp = NewOp(alice);
            uint child = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [childOp]);
            uint parent = LuiCodParty.TaskTest_Create(nested, 0, child, 0);
            LuiCodParty.TaskTest_StartCreated(parent);
            childOp.Succeed(true);
            Frame();
            Frame();
            Check(calls.Contains("testNested:ok") && calls.Contains("testRemote:ok"), "nested: the child and the parent both succeeded");
            Check(log.Any(l => l.StartsWith("Nested task 'testNested'") && l.Contains("completed")), "nested: the completed line");

            calls.Clear(); log.Clear();
            var badChild = NewOp(alice);
            uint child2 = LuiCodParty.TaskTest_Start(remote, 0, 0, 0, [badChild]);
            uint parent2 = LuiCodParty.TaskTest_Create(nested, 0, child2, 0);
            LuiCodParty.TaskTest_StartCreated(parent2);
            badChild.Fail(OnlineResultCode.ServiceUnavailable);
            Frame();
            Frame();
            Check(calls.Contains("testNested:fail") && log.Any(l => l.StartsWith("Nested task 'testNested'") && l.Contains("failed")), "nested: a failed child fails the parent");
            for (int i = 0; i < 3; ++i)
                Frame();

            // The Demonware disconnect reason (006358d9): a ban reason >= 100 (not 1000) -> PLATFORM_BANNED (kept); else cleared ->
            // PLATFORM_DEMONWARE_DISCONNECT; the online mode bit (4) is cleared by the teardown.
            engine.sessionModeState = 4 | 1;
            engine.dwDisconnectReason_desc = 1001;
            var banned = Assert.Throws(() => LuiCodParty.Live_SignIn_desc(0, true));
            Check(banned is { Code: 1, Text: "PLATFORM_BANNED" } && engine.dwDisconnectReason_desc == 1001 && engine.sessionModeState == 1,
                "disconnect reason 1001: PLATFORM_BANNED, the reason kept, the online bit cleared");
            engine.dwDisconnectReason_desc = 5;
            var dropped = Assert.Throws(() => LuiCodParty.Live_SignIn_desc(0, true));
            Check(dropped is { Code: 1, Text: "PLATFORM_DEMONWARE_DISCONNECT" } && engine.dwDisconnectReason_desc == 0,
                "disconnect reason 5: PLATFORM_DEMONWARE_DISCONNECT, the reason cleared");
            engine.dwDisconnectReason_desc = 1000;
            var thousand = Assert.Throws(() => LuiCodParty.Live_SignIn_desc(0, true));
            Check(thousand is { Text: "PLATFORM_DEMONWARE_DISCONNECT" }, "disconnect reason 1000 is a plain disconnect");
        }
        finally
        {
            LuiCodParty.TestClock = null;
        }
    }

    static class Assert
    {
        public static T6.Content.Lui.LuiComErrorException? Throws(Action action)
        {
            try { action(); }
            catch (T6.Content.Lui.LuiComErrorException e) { return e; }
            return null;
        }
    }
}
