using System.Text;
using Ferrite.Managed;
using T6.Content.LuiCod;

// online-seam: conformance of IT6Online against T6FakeOnline (the in-process two-user hub). Needs no install and no engine host.
// The same cases are what a T6EngineOnline run against the LOCAL platform has to pass (tools: Tools/online_rig.ps1 drives that live):
// create, find with filters / distance / open slots, join, members, owner, attributes and member attributes, events, party datagram
// echo with transport identity, accept policy, kick, leave and ownership hand-over, session lost, invites and join intents,
// loss / lag, op completion latency, the datagram size limit.
internal static class OnlineSeamCommand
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

    static OnlineAttribute Str(string key, string value) => OnlineAttribute.OfString(key, value, searchable: true);
    static OnlineAttribute Int(string key, long value) => OnlineAttribute.OfInt64(key, value, searchable: true);

    static void PumpAll(params T6FakeOnline[] users)
    {
        // The hub steps once per Pump of any instance; two rounds let a datagram and its answer cross.
        for (int round = 0; round < 2; ++round)
            foreach (var user in users) user.Pump();
    }

    static T Value<T>(T6OnlineOp<T> op, string label)
    {
        Check(op.IsDone, label + ": done");
        Check(op.IsOk, label + ": ok (" + op.Result + ")");
        return op.Value!;
    }

    public static int Run()
    {
        failures_ = checks_ = 0;
        Identity();
        SessionsAndSearch();
        MembershipAndEvents();
        PartyChannel();
        KickLeaveAndLoss();
        Social();
        Conditioning();
        EngineDwNet();
        LiveGroupNames();
        Console.WriteLine(failures_ == 0 ? $"PASS online-seam: {checks_} checks" : $"FAIL online-seam: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    // LiveGroups_Init (recomp live_groups_dw.cpp:239-330): the running mode's set of each pair has the plain name. Group indices: online 0..2, then
    // the MP live set 3, the ZM live set 4, MP playlist 5..260, ZM playlist 261..292, localplayers 293..296 / 297..300, MP matchtype 301..306, ZM 307..312.
    static void LiveGroupNames()
    {
        Check(T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(false, "matchtype/public") == 301, "live groups (MP image): matchtype/public is the MP public group");
        Check(T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(false, "matchtype_zm/public") == 307, "live groups (MP image): matchtype_zm/public is the ZM public group");
        Check(T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(false, "matchtype_mp/public") == -2, "live groups (MP image): there is no matchtype_mp set");
        Check(T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(true, "matchtype/public") == 307, "live groups (ZM image): matchtype/public is the ZM public group");
        Check(T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(true, "matchtype_mp/public") == 301, "live groups (ZM image): matchtype_mp/public is the MP public group");
        Check(T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(false, "live") == 3 && T6.Content.LuiCod.LuiCodGroups.GroupIndexForTest(true, "live") == 4,
            "live groups: the plain 'live' set is the running mode's");
    }

    static void Identity()
    {
        var hub = new T6FakeOnlineHub("identity");
        var alice = hub.Attach("alice");
        var bob = hub.Attach("bob", signedIn: false);
        Check(alice.SignInState == SignInState.SignedIn && alice.UserId is { IsValid: true }, "signed-in user has an id");
        Check(alice.DisplayName == "alice", "display name");
        Check(alice.UserId != hub.Attach("carol").UserId, "ids differ per user");
        Check(bob.SignInState == SignInState.SignedOut && bob.UserId == null && bob.DisplayName == "", "signed-out user has no id and no name");
        Check(alice.UserId!.Value.TryGetUInt64(out ulong steamId) && steamId != 0, "the id is the 8-byte form the Steam user reads");
        bool signedInEvent = false;
        bob.SignInStateChanged += state => signedInEvent = state == SignInState.SignedIn;
        var create = bob.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings());
        Check(create.IsFailed && create.Result.Code == OnlineResultCode.NotSignedIn, "signed out: create answers NotSignedIn");
        var signIn = bob.SignIn();
        Check(signIn.IsDone && signIn.IsOk, "sign in completes");
        bob.Pump();
        Check(signedInEvent && bob.SignInState == SignInState.SignedIn, "sign-in event raised in Pump");
        var refresh = alice.RefreshMultiplayerPrivilege();
        Check(refresh.IsOk && refresh.Value, "multiplayer privilege allowed");
        alice.SetMultiplayerAllowed(false);
        Check(!alice.IsMultiplayerAllowed, "privilege flag");
        var denied = alice.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings());
        Check(denied.IsFailed && denied.Result.Code == OnlineResultCode.PrivilegeDenied, "no privilege: create is PrivilegeDenied");
        Check(alice.HasCapability(OnlineService.Sessions, OnlineCapability.EnforcedKick), "capability default");
        hub.DisabledCapabilities.Add(OnlineCapability.EnforcedKick);
        Check(!alice.HasCapability(OnlineService.Sessions, OnlineCapability.EnforcedKick), "capability can be disabled");
    }

    static void SessionsAndSearch()
    {
        var hub = new T6FakeOnlineHub("search") { AutoStepOnPump = false };
        var host = hub.Attach("host", pingLocation: "0,0");
        var near = hub.Attach("near", pingLocation: "10,10");
        var far = hub.Attach("far", pingLocation: "300,0");

        var settings = new OnlineSessionSettings { MaxMembers = 4, Bucket = "t6-1", PresenceEnabled = true };
        settings.Attributes.Add(Str("map", "mp_nuketown_2020"));
        settings.Attributes.Add(Int("playlist", 7));
        settings.Attributes.Add(OnlineAttribute.OfString("secret", "x", searchable: false));
        var created = Value(host.CreateSession(OnlineSessionKind.Match, settings), "create match");
        Check(created.Owner == host.UserId && created.MemberCount == 1 && created.MaxMembers == 4 && created.OpenSlots == 3, "created session facts");
        Check(host.GetOwner(created.Id) == host.UserId && host.GetMembers(created.Id).Count == 1, "owner and members after create");
        var again = host.CreateSession(OnlineSessionKind.Match, settings);
        Check(again.IsFailed && again.Result.Code == OnlineResultCode.AlreadyExists, "one session per kind");
        var party = Value(host.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings { MaxMembers = 18, AdvertisedInSearch = false }), "party beside the match");
        Check(party.Kind == OnlineSessionKind.Party, "a party can exist beside a match");

        var query = new OnlineSessionQuery { Bucket = "t6-1" };
        query.Filters.Add(new OnlineQueryFilter(Str("map", "mp_nuketown_2020")));
        var found = Value(near.FindSessions(query), "find by map");
        Check(found.Count == 1 && found[0].Id == created.Id, "find returns the match, not the unadvertised party");
        Check(found[0].PingEstimate is { } ping && ping.TotalMilliseconds == 30, "ping estimate from locations (10 + 20)");
        Check(found[0].Find("playlist") is { IntValue: 7 }, "attributes in the result");

        query.Filters.Clear();
        query.Filters.Add(new OnlineQueryFilter(Str("map", "mp_other")));
        Check(Value(near.FindSessions(query), "find other map").Count == 0, "filter Equal excludes");
        query.Filters.Clear();
        query.Filters.Add(new OnlineQueryFilter(Int("playlist", 7), OnlineCompare.GreaterOrEqual));
        Check(Value(near.FindSessions(query), "find >=").Count == 1, "filter GreaterOrEqual");
        query.Filters.Clear();
        query.Filters.Add(new OnlineQueryFilter(Int("playlist", 7), OnlineCompare.Greater));
        Check(Value(near.FindSessions(query), "find >").Count == 0, "filter Greater excludes");
        query.Filters.Clear();
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfString("secret", "x"), OnlineCompare.Equal));
        Check(Value(near.FindSessions(query), "find unsearchable").Count == 0, "a non-searchable attribute cannot be filtered on");
        query.Filters.Clear();

        Check(Value(near.FindSessions(new OnlineSessionQuery { Bucket = "other" }), "find bucket").Count == 0, "bucket must match");
        Check(Value(near.FindSessions(new OnlineSessionQuery { MinOpenSlots = 4 }), "find slots").Count == 0, "min open slots");
        Check(Value(near.FindSessions(new OnlineSessionQuery { MinOpenSlots = 3 }), "find slots 3").Count == 1, "min open slots met");
        Check(Value(far.FindSessions(new OnlineSessionQuery { Distance = OnlineSearchDistance.Near }), "far near").Count == 0, "Near excludes 310 ms");
        Check(Value(far.FindSessions(new OnlineSessionQuery { Distance = OnlineSearchDistance.Far }), "far far").Count == 0, "Far (250) excludes 310 ms");
        Check(Value(far.FindSessions(new OnlineSessionQuery { Distance = OnlineSearchDistance.Worldwide }), "far worldwide").Count == 1, "Worldwide includes 310 ms");
        Check(Value(near.FindSessions(new OnlineSessionQuery { MaxResults = 0 }), "find max 0").Count == 0, "max results");

        var invitedOnly = near.JoinSession(party.Id);
        Check(invitedOnly.IsOk, "the unadvertised party is joinable by id");
        var estimate = near.EstimatePing(host.LocalPingLocation);
        Check(estimate is { } e && e.TotalMilliseconds == 30, "EstimatePing between locations");
        Check(near.EstimatePing("garbage") == null, "EstimatePing of an unparsable location is unknown");

        var missing = far.JoinSession(new OnlineSessionId("FAKE", [9, 9, 9, 9, 9, 9, 9, 9]));
        Check(missing.IsFailed && missing.Result.Code == OnlineResultCode.NotFound, "join unknown: NotFound");

        // Full, in-progress and invite-only rules.
        var small = hub.Attach("small");
        var tiny = Value(small.CreateSession(OnlineSessionKind.Match, new OnlineSessionSettings { MaxMembers = 1, JoinInProgress = false }), "tiny");
        var fullJoin = far.JoinSession(tiny.Id);
        Check(fullJoin.IsFailed && fullJoin.Result.Code == OnlineResultCode.Full, "join full: Full");
        Check(Value(near.FindSessions(new OnlineSessionQuery { Bucket = "" }), "find full").All(s => s.Id != tiny.Id), "a full session is not found");
        var other = hub.Attach("other");
        var open = Value(other.CreateSession(OnlineSessionKind.Match, new OnlineSessionSettings { MaxMembers = 4, JoinInProgress = false }), "open");
        Check(other.SetSessionInProgress(open.Id, true).IsOk, "in progress set");
        var late = near.JoinSession(open.Id);
        Check(late.IsFailed && late.Result.Code == OnlineResultCode.AccessDenied, "a running match without join-in-progress refuses joins");
        Check(Value(near.FindSessions(new OnlineSessionQuery()), "find running").All(s => s.Id != open.Id), "and is not found");
    }

    static void MembershipAndEvents()
    {
        var hub = new T6FakeOnlineHub("members") { AutoStepOnPump = false };
        var leader = hub.Attach("leader");
        var member = hub.Attach("member");
        var third = hub.Attach("third");
        var memberEvents = new List<string>();
        leader.MemberJoined += e => memberEvents.Add("joined:" + e.Member.Text);
        leader.MemberLeft += e => memberEvents.Add("left:" + e.Member.Text + ":" + e.Reason);
        leader.MemberAttributesChanged += e => memberEvents.Add("mattrs:" + e.Attributes.Count);
        leader.OwnerChanged += e => memberEvents.Add("owner:" + e.Member.Text);
        var memberSeen = new List<string>();
        member.MemberJoined += e => memberSeen.Add("joined:" + e.Member.Text);
        member.SessionAttributesChanged += e => memberSeen.Add("attrs:" + e.Attributes.Count);
        member.GameHostChanged += e => memberSeen.Add("host:" + (e.GameHost?.ToString() ?? "-"));
        member.SessionMessageReceived += e => memberSeen.Add("msg:" + Encoding.UTF8.GetString(e.Message));

        var settings = new OnlineSessionSettings { MaxMembers = 18, AdvertisedInSearch = false, Bucket = "t6-1" };
        settings.Attributes.Add(Int("ver", 1));
        var session = Value(leader.CreateSession(OnlineSessionKind.Party, settings), "party");
        var join = Value(member.JoinSession(session.Id), "member joins");
        Check(join.MemberCount == 2, "join reports the member count");
        Check(leader.GetMembers(session.Id).Count == 2 && member.GetMembers(session.Id).Count == 2, "both see two members");
        Check(leader.GetMembers(session.Id)[0] == leader.UserId, "members in join order");
        Check(memberEvents.Count == 0, "events are queued until Pump");
        leader.Pump();
        Check(memberEvents.SequenceEqual([$"joined:{member.UserId!.Value.Text}"]), "the leader hears the member join; the joiner does not hear itself");
        Check(member.GetOwner(session.Id) == leader.UserId, "owner is the creator");

        // Attributes: owner-only for the session, own for a member.
        var denied = member.SetSessionAttributes(session.Id, [Int("ver", 2)]);
        Check(denied.IsFailed && denied.Result.Code == OnlineResultCode.AccessDenied, "a member cannot set session attributes");
        Check(leader.SetSessionAttributes(session.Id, [Int("ver", 2), Str("mode", "tdm")]).IsOk, "owner sets attributes");
        var attrs = member.GetAttributes(session.Id);
        Check(attrs.Count == 2 && attrs.First(a => a.Key == "ver").IntValue == 2, "attributes merged: same key replaced, new key added");
        Check(member.SetMemberAttributes(session.Id, [Str("ready", "1")]).IsOk, "member sets its own attributes");
        Check(leader.GetAttributes(session.Id, member.UserId).Count == 1 && member.GetAttributes(session.Id, member.UserId)[0].StringValue == "1", "member attributes readable by everyone");
        Check(leader.SetGameHost(session.Id, OnlineEndpoint.ForPeer(leader.UserId!.Value, "game")).IsOk, "owner sets the game host");
        Check(member.GetGameHost(session.Id) is { Kind: OnlineEndpointKind.PlatformPeer }, "game host readable");
        Check(leader.SendSessionMessage(session.Id, "hi"u8).IsOk, "session message");
        member.Pump();
        Check(memberSeen.Contains("attrs:2") && memberSeen.Any(s => s.StartsWith("host:")) && memberSeen.Contains("msg:hi"),
            "the member hears attributes, the game host and the message");
        leader.Pump();
        Check(memberEvents.Contains("mattrs:1") && !memberEvents.Any(s => s.StartsWith("attrs")), "the leader hears the member's attributes, not its own change");
        memberEvents.Clear();

        // Visibility is an owner action that changes search (the party was unadvertised).
        var finder = hub.Attach("finder");
        Check(Value(finder.FindSessions(new OnlineSessionQuery { Bucket = "t6-1" }), "find hidden").Count == 0, "hidden party is not found");
        Check(leader.SetSessionVisibility(session.Id, new T6OnlineVisibility(true, true, false)).IsOk, "owner changes visibility");
        Check(Value(finder.FindSessions(new OnlineSessionQuery { Bucket = "t6-1" }), "find visible").Count == 1, "advertised party is found");
        Check(member.SetSessionVisibility(session.Id, new T6OnlineVisibility(false, true, false)).Result.Code == OnlineResultCode.AccessDenied, "a member cannot change visibility");

        // Owner hand-over: the owner leaves, the longest member inherits, the events say so.
        var joined3 = third.JoinSession(session.Id);
        Check(joined3.IsOk, "third joins");
        Check(leader.LeaveSession(session.Id).IsOk, "leader leaves");
        Check(member.GetOwner(session.Id) == member.UserId, "the longest-standing member owns the session now");
        member.Pump();
        Check(member.GetMembers(session.Id).Count == 2, "two remain");
        Check(member.TransferOwner(session.Id, third.UserId!.Value).IsOk && third.GetOwner(session.Id) == third.UserId, "explicit transfer");
        Check(third.TransferOwner(session.Id, leader.UserId!.Value).Result.Code == OnlineResultCode.NotFound, "transfer to a non-member fails");
        Check(member.LeaveSession(session.Id).IsOk && third.LeaveSession(session.Id).IsOk, "everyone leaves");
        Check(hub.SessionCount == 0, "the last member leaving destroys the session");
        Check(third.LeaveSession(session.Id).Result.Code == OnlineResultCode.NotFound, "leave unknown: NotFound");
    }

    static void PartyChannel()
    {
        var hub = new T6FakeOnlineHub("party") { AutoStepOnPump = false };
        var host = hub.Attach("host");
        var guest = hub.Attach("guest");
        var stranger = hub.Attach("stranger");
        var hostChannel = host.OpenChannel("party", 5).Value;
        var guestChannel = guest.OpenChannel("party", 5).Value;
        var strangerChannel = stranger.OpenChannel("party", 5).Value;
        Check(host.OpenChannel("party", 6).IsError, "a purpose opens once");
        Check(host.OpenChannel("other", 5).IsError, "a receive group is claimed once");
        Check(hostChannel.Listen().IsOk && guestChannel.Listen().IsOk && strangerChannel.Listen().IsOk, "listen");

        var session = Value(host.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings()), "party session");
        Check(guest.JoinSession(session.Id).IsOk, "guest joins");

        // Not members: refused by the default accept policy; an AllowPeer vouches.
        var refused = strangerChannel.Connect(OnlineEndpoint.ForPeer(host.UserId!.Value, "party"));
        Check(refused.IsFailed && refused.Result.Code == OnlineResultCode.AccessDenied, "a non-member is refused");
        host.AllowPeer(stranger.UserId!.Value);
        var vouched = strangerChannel.Connect(OnlineEndpoint.ForPeer(host.UserId!.Value, "party"));
        Check(vouched.IsOk, "a vouched peer connects");
        hostChannel.AcceptPolicy = request => false;
        PumpAll(host, guest, stranger);
        Check(strangerChannel.GetStatus(vouched.Value) == null, "the policy rejected it: the connection is gone");
        hostChannel.AcceptPolicy = null;

        var incoming = new List<T6OnlineConnectionEvent>();
        var guestConnected = new List<T6OnlineConnectionEvent>();
        var hostConnected = new List<T6OnlineConnectionEvent>();
        hostChannel.IncomingConnection += incoming.Add;
        hostChannel.Connected += hostConnected.Add;
        guestChannel.Connected += guestConnected.Add;
        var connect = guestChannel.Connect(OnlineEndpoint.ForPeer(host.UserId!.Value, "party"));
        Check(connect.IsOk, "guest connects to the host's party purpose");
        var guestConn = connect.Value;
        Check(guestChannel.Send(guestConn, "early"u8.ToArray()) == false, "no send before accept");
        PumpAll(host, guest);
        Check(incoming.Count == 1 && incoming[0].Endpoint is { Kind: OnlineEndpointKind.PlatformPeer }, "the host sees the incoming connection");
        var hostConn = incoming[0].Connection;
        var identity = hostChannel.GetRemoteIdentity(hostConn);
        Check(identity.IsAuthenticated && identity.User == guest.UserId, "remote identity: authenticated and equal to the guest");
        Check(hostChannel.Accept(hostConn).IsOk, "accept");
        PumpAll(host, guest);
        Check(hostConnected.Count == 1 && guestConnected.Count == 1, "Connected on both ends");
        Check(guestChannel.GetStatus(guestConn) is { State: OnlineConnectionState.Connected } status && status.Ping.TotalMilliseconds == 10, "status: connected, ping");

        // The retail-shaped exchange: a joinParty request out, the answer back, the claimed id checked against the transport identity.
        Check(guestChannel.Send(guestConn, Encoding.ASCII.GetBytes("joinParty " + guest.UserId!.Value.Text)), "send");
        PumpAll(host, guest);
        Span<T6OnlineDatagram> buffer = new T6OnlineDatagram[8];
        int count = hostChannel.Receive(buffer);
        Check(count == 1 && buffer[0].Connection == hostConn, "the host receives the datagram on its connection id");
        string text = Encoding.ASCII.GetString(buffer[0].Data);
        Check(text == "joinParty " + hostChannel.GetRemoteIdentity(buffer[0].Connection).User!.Value.Text, "claimed id equals the transport identity");
        Check(hostChannel.Send(buffer[0].Connection, buffer[0].Data), "echo");
        PumpAll(host, guest);
        count = guestChannel.Receive(buffer);
        Check(count == 1 && Encoding.ASCII.GetString(buffer[0].Data) == text && buffer[0].Connection == guestConn, "the echo arrives on the guest's connection id");
        Check(guestChannel.Receive(buffer) == 0, "nothing more");
        Check(guestChannel.Send(guestConn, new byte[hub.MaxUnreliableBytes + 1]) == false, "an unreliable datagram over the limit is refused");
        Check(guestChannel.Send(guestConn, new byte[hub.MaxUnreliableBytes + 1], reliable: true), "a reliable one is accepted");

        // Unauthenticated transport: the identity is not proven.
        hub.TransportAuthenticated = false;
        Check(!hostChannel.GetRemoteIdentity(hostConn).IsAuthenticated && hostChannel.GetRemoteIdentity(hostConn).User == null, "unauthenticated remote identity");
        hub.TransportAuthenticated = true;

        // Accept policy decides inside Pump and suppresses the event.
        var policy = new List<T6OnlineIncoming>();
        guestChannel.AcceptPolicy = request =>
        {
            policy.Add(request);
            return request.Identity.IsAuthenticated && request.Identity.User == host.UserId;
        };
        var viaPolicy = hostChannel.Connect(OnlineEndpoint.ForPeer(guest.UserId!.Value, "party"));
        Check(viaPolicy.IsOk, "host connects back");
        PumpAll(host, guest);
        Check(policy.Count == 1 && policy[0].Identity.User == host.UserId, "the policy saw the authenticated identity");
        Check(hostChannel.GetStatus(viaPolicy.Value) is { State: OnlineConnectionState.Connected }, "the policy accepted");
        guestChannel.AcceptPolicy = _ => false;
        var viaReject = hostChannel.Connect(OnlineEndpoint.ForPeer(guest.UserId!.Value, "party"));
        var closed = new List<T6OnlineConnectionEvent>();
        hostChannel.Closed += closed.Add;
        PumpAll(host, guest);
        Check(closed.Count == 1 && closed[0].Connection == viaReject.Value, "a rejected connection closes at the connector");

        // Close tells the other end, not the closer.
        var guestClosed = new List<T6OnlineConnectionEvent>();
        guestChannel.Closed += guestClosed.Add;
        hostChannel.Close(hostConn, 7, "bye");
        PumpAll(host, guest);
        Check(guestClosed.Count == 1 && guestClosed[0].CloseReason == 7 && guestClosed[0].CloseText == "bye", "close reaches the other end with reason and text");
        Check(guestChannel.Send(guestConn, "x"u8.ToArray()) == false && guestChannel.GetStatus(guestConn) == null, "a closed connection is gone");

        hostChannel.Dispose();
        var gone = guestChannel.Connect(OnlineEndpoint.ForPeer(host.UserId!.Value, "party"));
        Check(gone.IsFailed && gone.Result.Code == OnlineResultCode.NotFound, "no listener after dispose");
        Check(host.OpenChannel("party", 5).IsOk, "dispose releases the purpose and the group");
    }

    static void KickLeaveAndLoss()
    {
        var hub = new T6FakeOnlineHub("kick") { AutoStepOnPump = false };
        var owner = hub.Attach("owner");
        var a = hub.Attach("a");
        var b = hub.Attach("b");
        var session = Value(owner.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings { MaxMembers = 4 }), "create");
        Check(a.JoinSession(session.Id).IsOk && b.JoinSession(session.Id).IsOk, "a and b join");
        var aEvents = new List<string>();
        var bEvents = new List<string>();
        a.MemberLeft += e => aEvents.Add("left:" + e.Member.Text + ":" + e.Reason);
        b.MemberLeft += e => bEvents.Add("left:" + e.Member.Text + ":" + e.Reason);
        a.SessionLost += e => aEvents.Add("lost");
        b.SessionLost += e => bEvents.Add("lost");

        var notOwner = a.KickMember(session.Id, b.UserId!.Value);
        Check(notOwner.IsFailed && notOwner.Result.Code == OnlineResultCode.AccessDenied, "only the owner kicks");
        Check(owner.KickMember(session.Id, owner.UserId!.Value).Result.Code == OnlineResultCode.InvalidArgument, "the owner cannot kick itself");
        Check(owner.KickMember(session.Id, a.UserId!.Value).IsOk, "owner kicks a");
        a.Pump();
        b.Pump();
        Check(aEvents.SequenceEqual([$"left:{a.UserId.Value.Text}:Kicked"]), "the kicked user hears its own removal with reason Kicked");
        Check(bEvents.SequenceEqual([$"left:{a.UserId.Value.Text}:Kicked"]), "the others hear the kick");
        Check(a.GetMembers(session.Id).Count == 2 && !a.GetMembers(session.Id).Contains(a.UserId.Value), "a is out of the membership");
        Check(a.LeaveSession(session.Id).Result.Code == OnlineResultCode.NotFound, "the kicked user is not a member");
        Check(a.JoinSession(session.Id).IsOk, "a can rejoin a normal session");
        aEvents.Clear();
        bEvents.Clear();

        hub.EnforcedKick = false;
        Check(owner.KickMember(session.Id, a.UserId.Value).Result.Code == OnlineResultCode.NotSupported, "unenforced kick is NotSupported");
        hub.EnforcedKick = true;

        // Session lost: the platform drops b; b hears SessionLost, the others MemberLeft Disconnected.
        hub.LoseSession("b", session.Id);
        a.Pump();
        b.Pump();
        Check(bEvents.SequenceEqual(["lost"]), "the user hears SessionLost");
        Check(aEvents.SequenceEqual([$"left:{b.UserId!.Value.Text}:Disconnected"]), "the others hear MemberLeft Disconnected");
        Check(owner.GetMembers(session.Id).Count == 2, "membership reflects the loss");

        // A dropped process: every session lost.
        hub.DropUser("a");
        owner.Pump();
        Check(owner.GetMembers(session.Id).Count == 1, "dropped user is out");
        owner.Dispose();
        Check(hub.SessionCount == 0, "disposing the last member's facade ends its sessions");
    }

    static void Social()
    {
        var hub = new T6FakeOnlineHub("social") { AutoStepOnPump = false };
        var host = hub.Attach("host");
        var friend = hub.Attach("friend");
        var private1 = Value(host.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings { InviteOnly = true, AdvertisedInSearch = false }), "private party");
        var uninvited = friend.JoinSession(private1.Id);
        Check(uninvited.IsFailed && uninvited.Result.Code == OnlineResultCode.AccessDenied, "invite-only refuses an uninvited user");

        hub.InviteUiRequested = (user, session) => hub.Invite(user, "friend", session);
        var receivedEvents = new List<OnlineInvite>();
        friend.InviteReceived += receivedEvents.Add;
        Check(host.ShowInviteUi(private1.Id).IsOk, "show invite UI");
        Check(hub.InviteUiShown.Count == 1 && hub.InviteUiShown[0].User == "host", "the UI request is recorded");
        friend.Pump();
        Check(receivedEvents.Count == 1 && receivedEvents[0].Session == private1.Id && receivedEvents[0].From == host.UserId, "InviteReceived carries session and sender");

        var accepted = new List<OnlineInvite>();
        friend.InviteAccepted += accepted.Add;
        hub.AcceptInvite("friend", private1.Id);
        friend.Pump();
        Check(accepted.Count == 1 && accepted[0].Accepted && accepted[0].From == host.UserId, "InviteAccepted event");
        Check(friend.JoinSession(private1.Id).IsOk, "an invited user joins the invite-only party");
        Check(friend.TakePendingInvites().Count == 0, "no pending invite when the event fired");

        // Deferred (launch) invites and join intents are kept for the front end.
        hub.AcceptInvite("friend", private1.Id, deferred: true);
        hub.RequestJoin("friend", "host", "connect-text", deferred: true);
        var pending = friend.TakePendingInvites();
        Check(pending.Count == 1 && pending[0].Accepted && pending[0].Session == private1.Id, "pending invite taken");
        Check(friend.TakePendingInvites().Count == 0, "taken once");
        var intent = friend.TakePendingJoinIntent();
        Check(intent is { Connect: "connect-text" } && intent.Value.From == host.UserId, "pending join intent taken");
        Check(friend.TakePendingJoinIntent() == null, "intent taken once");
        var joinEvents = new List<OnlineJoinIntent>();
        friend.JoinRequested += joinEvents.Add;
        hub.RequestJoin("friend", "host", "live");
        friend.Pump();
        Check(joinEvents.Count == 1 && joinEvents[0].Connect == "live", "JoinRequested while running");

        Check(host.SetPresenceJoinInfo("join:" + private1.Id).IsOk && hub.JoinInfoOf("host") == "join:" + private1.Id, "presence join info published");
        Check(host.ClearPresence().IsOk && hub.JoinInfoOf("host") == "", "presence cleared");
        var other = hub.Attach("other");
        Check(host.SendInvite(private1.Id, other.UserId!.Value).IsOk, "send invite");
        Check(other.JoinSession(private1.Id).IsOk, "the sent invite admits the target");
        Check(host.SendInvite(private1.Id, OnlineUserId.LocalFor("X", "nobody")).Result.Code == OnlineResultCode.NotFound, "invite to an unknown user");
    }

    static void Conditioning()
    {
        // Op latency: the effect and the completion come with the hub step; callbacks run inside Pump.
        var lag = new T6FakeOnlineHub("lag") { OperationLagSteps = 2, AutoStepOnPump = false };
        var user = lag.Attach("u");
        var op = user.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings());
        bool called = false;
        op.Then(() => called = true);
        Check(!op.IsDone && op.Result.Code == OnlineResultCode.Pending, "a lagging op is pending");
        lag.Step();
        Check(!op.IsDone, "still pending after one step");
        lag.Step();
        Check(op.IsDone && op.IsOk && !called, "done after two steps, callback not yet run");
        user.Pump();
        Check(called, "the callback runs in Pump");
        bool lateCalled = false;
        op.Then(() => lateCalled = true);
        Check(!lateCalled, "a callback on a finished op still waits for Pump");
        user.Pump();
        Check(lateCalled, "late callback runs in the next Pump");

        // Datagram lag and loss.
        var hub = new T6FakeOnlineHub("net", seed: 7) { AutoStepOnPump = false, DatagramLagSteps = 2 };
        var a = hub.Attach("a");
        var b = hub.Attach("b");
        var channelA = a.OpenChannel("p", 1).Value;
        var channelB = b.OpenChannel("p", 1).Value;
        channelB.Listen();
        channelB.AcceptPolicy = _ => true;
        var session = Value(a.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings()), "net session");
        Check(b.JoinSession(session.Id).IsOk, "b joins");
        var conn = channelA.Connect(OnlineEndpoint.ForPeer(b.UserId!.Value, "p")).Value;
        a.Pump();
        b.Pump();
        Span<T6OnlineDatagram> buffer = new T6OnlineDatagram[64];
        Check(channelA.Send(conn, new byte[] { 1 }), "send under lag");
        Check(channelB.Receive(buffer) == 0, "lagged datagram has not arrived");
        hub.Step();
        hub.Step();
        Check(channelB.Receive(buffer) == 1, "lagged datagram arrives after two steps");

        hub.DatagramLagSteps = 0;
        hub.DatagramLossPercent = 50;
        int delivered = 0;
        for (int i = 0; i < 200; ++i)
        {
            channelA.Send(conn, new byte[] { (byte)i });
            delivered += channelB.Receive(buffer);
        }
        Check(delivered > 60 && delivered < 140 && hub.DatagramsDropped == 200 - delivered, $"50% loss delivered {delivered}/200 and counted the drops");
        int reliable = 0;
        for (int i = 0; i < 50; ++i)
        {
            channelA.Send(conn, new byte[] { 9 }, reliable: true);
            reliable += channelB.Receive(buffer);
        }
        Check(reliable == 50, "reliable datagrams are never lost");
        // The same seed and send order give the same outcome.
        var replay = new T6FakeOnlineHub("net2", seed: 7) { AutoStepOnPump = false, DatagramLossPercent = 50 };
        var ra = replay.Attach("a");
        var rb = replay.Attach("b");
        var rca = ra.OpenChannel("p", 1).Value;
        var rcb = rb.OpenChannel("p", 1).Value;
        rcb.Listen();
        rcb.AcceptPolicy = _ => true;
        var rs = Value(ra.CreateSession(OnlineSessionKind.Party, new OnlineSessionSettings()), "replay session");
        rb.JoinSession(rs.Id);
        var rconn = rca.Connect(OnlineEndpoint.ForPeer(rb.UserId!.Value, "p")).Value;
        ra.Pump();
        rb.Pump();
        int firstRun = 0;
        for (int i = 0; i < 200; ++i)
        {
            rca.Send(rconn, new byte[] { (byte)i });
            firstRun += rcb.Receive(buffer);
        }
        Check(firstRun == delivered, "loss is deterministic for a seed (" + firstRun + " vs " + delivered + ")");

        // Two clients of one named hub: the same object by name.
        Check(ReferenceEquals(T6FakeOnlineHub.Get("shared"), T6FakeOnlineHub.Get("shared")), "named hubs are shared by name");
        bool threw = false;
        var named = T6FakeOnlineHub.Get("shared-users");
        named.Attach("x");
        try { named.Attach("x"); } catch (InvalidOperationException) { threw = true; }
        Check(threw, "a user attaches once at a time");

        // The installed facade is per game thread.
        T6Online.Install(named.Attach("y"));
        Check(T6Online.Current?.Name == "fake:shared-users:y", "T6Online.Current after install");
        IT6Online? seenOnOtherThread = T6Online.Current;
        var thread = new Thread(() => seenOnOtherThread = T6Online.Current);
        thread.Start();
        thread.Join();
        Check(seenOnOtherThread == null, "another thread sees no facade");
        T6Online.Install(null);
        Check(T6Online.Current == null, "uninstalled");
    }

    // O1: EngineDwNetLayer (LuiCod/LiveOnline.cs) over the fake hub: LAN start needs nothing, the online start opens the "party" channel,
    // the common address round-trips the platform id, the security key table is bookkeeping with AllowPeer.
    static void EngineDwNet()
    {
        var hub = new T6FakeOnlineHub("dwnet");
        var alice = hub.Attach("alice");
        var bob = hub.Attach("bob", signedIn: false);
        using var layer = new EngineDwNetLayer(alice);
        Check(layer.Start(false) && layer.Status() == 2 && layer.PartyChannel == null, "dw net: LAN start is immediate and opens no channel");
        Check(layer.Start(true) && layer.Status() == 2 && layer.PartyChannel is { Purpose: "party" }, "dw net: the online start opens and listens on the party channel");
        Check(layer.PartyChannel is { ReceiveGroup: EngineDwNetLayer.PartyReceiveGroup }, "dw net: the party channel's receive group");
        byte[]? common = layer.LocalCommonAddress();
        Check(common is { Length: EngineDwNetLayer.CommonAddressSize }, "dw net: the common address is the 0x24-byte slot");
        Check(common != null && EngineDwNetLayer.TryParseCommonAddress(common, out var parsed) && parsed == alice.UserId, "dw net: the common address round-trips the platform id");
        Check(!EngineDwNetLayer.TryParseCommonAddress(new byte[EngineDwNetLayer.CommonAddressSize], out _), "dw net: a zero slot is no address");
        byte[] id = [1, 2, 3, 4, 5, 6, 7, 8], key = new byte[16];
        Check(!layer.HasSecurityKey(id) && layer.RegisterSecurityKey(id, key) && layer.HasSecurityKey(id), "dw net: a key registers");
        Check(!layer.VouchPeer([9, 9, 9, 9, 9, 9, 9, 9], bob.UserId ?? default), "dw net: a peer cannot be vouched for without a registered key");
        Check(layer.VouchPeer(id, hub.Attach("carol").UserId!.Value), "dw net: a peer is vouched for with a registered key");
        layer.UnregisterSecurityKey(id);
        Check(!layer.HasSecurityKey(id), "dw net: a key unregisters");
        alice.SetSignInState(SignInState.SignedOut);
        Check(layer.Status() < 0 && layer.LocalCommonAddress() == null, "dw net: signed out, the online net failed and has no address");
        using var offline = new EngineDwNetLayer(bob);
        Check(!offline.Start(true) && offline.Status() < 0 && offline.LastError.Length > 0, "dw net: the online start fails without a signed-in user");
        Check(offline.Start(false), "dw net: the LAN start does not need a user");
    }
}
