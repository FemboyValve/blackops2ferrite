using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;
using T6.Content.LuiCod;

// party-private: O5 (Docs/T6OnlinePlan.md section 15), the private party over T6FakeOnline in ONE process. Needs no install.
// Every user is a full LuiCodEngine + HksMemory + Dvars + HksVm (no LUI, no assets) entered one at a time on this thread (as party-protocol); the
// packets cross the fake hub's "party" channel and the hub keeps its default accept rule (only members of a shared engine session connect), so a join
// is only possible through the engine session -- the path the real invite / join code takes.
// Covers: the friends lists (joinable / busy / title, IsPlayerJoinable), alice's invite to bob (InviteReceived), bob accepts in the overlay
// (InviteAccepted) -> engine session join -> joinParty / partyaccept / memberJoin / state -> both see two members; an invite to the session bob is in
// is ignored; bob leaves -> alice sees one and the engine session membership is gone; bob joins a friend from the friends list (join info); a refusal
// (wrong netcode) shows the t6mp reason text, leaves the engine session and restarts bob's own party; a join request from the overlay
// (+connect_lobby text); the keep-together end message and the party-awake message; the connect text round trip.
internal static class PartyPrivateCommand
{
    static int failures_;
    static int checks_;
    static int clock_;

    static void Check(bool condition, string label)
    {
        ++checks_;
        if (condition) return;
        ++failures_;
        Console.Error.WriteLine("FAIL: " + label);
    }

    const uint Party = LuiCodParty.g_partyData;

    sealed class Node : IDisposable
    {
        public readonly string Name;
        public readonly T6FakeOnline Online;
        public readonly HksMemory Mem = new();
        public readonly HksVm Vm;
        public readonly Dvars Dvars = new();
        public readonly LuiCodEngine Engine = new();
        public readonly EngineDwNetLayer Layer;
        public readonly List<string> Errors = new();
        public readonly List<bool> Stops = new();
        public readonly OnlineUserId User;
        public readonly ulong Xuid;
        public int Restarts;

        public Node(T6FakeOnlineHub hub, string name)
        {
            Name = name;
            Online = hub.Attach(name);
            User = Online.UserId!.Value;
            Xuid = T6PartyDatagram.XuidOf(User);
            Vm = new HksVm(Mem);
            Engine.Dvars = Dvars;
            Layer = new EngineDwNetLayer(Online);
            Run(() =>
            {
                LuiCodParty.PartyNet_MapGlobalsForTests(Mem);
                Engine.liveXuid = Xuid;
                Encoding.Latin1.GetBytes(name).CopyTo(Engine.liveGamertag, 0);
                Engine.DwNet = Layer;
                Engine.liveConnectionState = 10;
                Engine.liveOnline_notRetail = new LiveOnlineLink { Online = Online, Layer = Layer };
                Check(Layer.OpenParty(), name + ": the party channel listens");
                var pn = Engine.partyNet_notRetail;
                pn.Clock = () => clock_;
                pn.ErrorSink = text => Errors.Add(text);
                pn.StopParty = (party, keep) =>
                {
                    // Party_StopParty's packet effects (the rest of it needs the whole UI): a client tells its host and drops its state.
                    Stops.Add(keep);
                    if (Mem.I32(party + 0x9584) == 0)
                        LuiCodParty.PartyNet_ClientLeave(party);
                    Mem.W32(party + 0x958c, 0);
                    Mem.W32(party + 0x9588, 0);
                    for (int i = 0; i < 0x12; ++i)
                        Mem.Fill(LuiCodParty.Member(party, i), 0, 0x148);
                };
                var pp = Engine.partyPrivate_notRetail;
                pp.PrepareClientParty = (party, _) => Mem.W32(party + 0x9590, 1);
                pp.LeaveCurrentParties = () =>
                {
                    if (Mem.I32(Party + 0x958c) != 0 || Mem.I32(Party + 0x9588) != 0)
                        pn.StopParty(Party, false);
                };
                pp.RestartOwnParty = () => ++Restarts;
                pp.LocalMember = () => MakeMember(Xuid, Name);
                LuiCodParty.PartyNet_Datagram();
            });
        }

        public void Run(Action action)
        {
            using var vm = Vm.Enter();
            using var dvars = Dvars.Enter();
            using var engine = Engine.Enter();
            action();
        }

        public T Get<T>(Func<T> read)
        {
            T value = default!;
            Run(() => value = read());
            return value;
        }

        public void Dispose()
        {
            Run(() => Engine.partyEngine_notRetail.Sessions?.Dispose());
            Layer.Dispose();
        }

        public PartyPrivateState PP => Engine.partyPrivate_notRetail;
        public PartySide Side(uint party) => Get(() => LuiCodParty.PartyNet_Side(party));
        public int In(uint party) => Get(() => Mem.I32(party + 0x958c));
        public int Count(uint party) => Get(() => LuiCodParty.Party_CountMembersEvenIfInactive(party));
        public ulong XuidAt(uint party, int slot) => Get(() => Mem.U32(LuiCodParty.Member(party, slot) + 0x38) | (ulong)Mem.U32(LuiCodParty.Member(party, slot) + 0x3c) << 32);
        public string NameAt(uint party, int slot) => Get(() =>
        {
            uint a = LuiCodParty.Member(party, slot) + 0x40;
            int n = 0;
            while (n < 0x20 && Mem.U8(a + (uint)n) != 0) ++n;
            return Encoding.Latin1.GetString(Mem.Bytes(a, n));
        });
        public int SlotOf(uint party, ulong xuid)
        {
            for (int i = 0; i < 0x12; ++i)
                if (Get(() => (int)Mem.U8(LuiCodParty.Member(party, i))) >= 3 && XuidAt(party, i) == xuid) return i;
            return -1;
        }
        public IReadOnlyList<T6OnlineFriend> Friends() => Get(() => LuiCodParty.PartyPrivate_Friends());
    }

    static byte[] MakeMember(ulong xuid, string name)
    {
        var m = new byte[0x148];
        BitConverter.TryWriteBytes(m.AsSpan(0x38, 8), xuid);
        Encoding.Latin1.GetBytes(name).CopyTo(m, 0x40);
        BitConverter.TryWriteBytes(m.AsSpan(0xd8, 4), 3);
        BitConverter.TryWriteBytes(m.AsSpan(0xe4, 4), 17);
        return m;
    }

    /// <summary>alice's private party: the engine Party session (awake, created: its join info is published) and the memory of a hosted party with her in slot 0.</summary>
    static OnlineSessionId HostParty(Node host)
    {
        OnlineSessionId id = default;
        host.Run(() =>
        {
            var m = host.Mem;
            var pe = host.Engine.partyEngine_notRetail;
            pe.Online = host.Online;
            pe.Sessions = new T6PartySessions(host.Online);
            pe.Sessions.SetAwake(OnlineSessionKind.Party, true);
            var session = pe.Sessions.Create(new T6SessionDescription { Kind = OnlineSessionKind.Party, MaxMembers = 4, SessionFlags = 0x21, Name = "party" }, new T6SessionInfo());
            Check(session.IsCreated, host.Name + ": the engine Party session is created");
            id = session.Id;
            m.W32(Party + 0x9590, 1);
            m.W32(Party + 0x9584, 1);
            m.W32(Party + 0x958c, 1);
            m.W32(Party + 0x94a0, 0);
            m.W32(Party + 0x9534, clock_);
            uint slot0 = LuiCodParty.Member(Party, 0);
            m.Write(slot0, MakeMember(host.Xuid, host.Name));
            m.W8(slot0, 3);
            m.W32(slot0 + 0xa4, T6PartyDatagram.NetadrTypeLoopback);
            pe.Sessions.Frame();
        });
        return id;
    }

    static void Tick(int rounds, params Node[] nodes)
    {
        for (int r = 0; r < rounds; ++r)
        {
            clock_ += 100;
            foreach (var node in nodes)
            {
                node.Run(() =>
                {
                    node.Online.Pump();
                    LuiCodParty.PartyNet_Pump();
                    LuiCodParty.PartyPrivate_Frame();
                    if (node.Mem.I32(Party + 0x9590) != 1)
                        return;
                    if (node.Mem.I32(Party + 0x9584) != 0)
                        LuiCodParty.PartyNet_HostFrame(Party, 0);
                    else
                        LuiCodParty.PartyClient_Frame(Party, 0);
                });
            }
        }
    }

    static bool Until(Func<bool> condition, Node[] nodes, int maxRounds = 200)
    {
        for (int i = 0; i < maxRounds; ++i)
        {
            if (condition()) return true;
            Tick(1, nodes);
        }
        return condition();
    }

    public static int Run()
    {
        failures_ = checks_ = 0;
        Wire();
        PrivateParty();
        Console.WriteLine(failures_ == 0 ? $"PASS party-private: {checks_} checks" : $"FAIL party-private: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void Wire()
    {
        var id = new OnlineSessionId("FAKE", [1, 2, 3, 4, 5, 6, 7, 8]);
        var parsed = LuiCodParty.PartyPrivate_ParseConnect(T6PartySessions.ConnectPrefix + id);
        Check(parsed == id, "connect text: the join info of a session parses back to its id");
        Check(LuiCodParty.PartyPrivate_ParseConnect("+connect_lobby") == null && LuiCodParty.PartyPrivate_ParseConnect("+connect_lobby nonsense") == null &&
              LuiCodParty.PartyPrivate_ParseConnect("+connect_lobby FAKE:ZZ") == null && LuiCodParty.PartyPrivate_ParseConnect("hello") == null, "connect text: garbage is not a session");
        Check(LuiCodParty.PartyPrivate_SessionFailureText(OnlineResultCode.Full) == "@EXE_SERVERISFULL" &&
              LuiCodParty.PartyPrivate_SessionFailureText(OnlineResultCode.NotFound) == "@EXE_PARTYNOTHOSTING" &&
              LuiCodParty.PartyPrivate_SessionFailureText(OnlineResultCode.AccessDenied) == "@XBOXLIVE_CANTJOINSESSION", "join failures: the t6mp texts of the engine's reasons");
    }

    static void PrivateParty()
    {
        var hub = new T6FakeOnlineHub("o5-private", 11) { DatagramLossPercent = 0 };
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];
        var session = HostParty(a);
        Tick(2, a, b);                                    // bob's first frame hooks the social events
        string connect = T6PartySessions.ConnectPrefix + session;
        Check(hub.JoinInfoOf("alice") == connect, "party: alice publishes the join info of her Party session");

        // ---- friends ---------------------------------------------------------------------------------------------------------
        var fromBob = b.Friends();
        Check(fromBob.Count == 1 && fromBob[0].DisplayName == "alice" && fromBob[0].IsOnline && fromBob[0].IsPlayingThisProduct && fromBob[0].JoinInfo == connect && fromBob[0].IsJoinable,
              "friends: bob sees alice online, in this product and joinable with her session id");
        Check(LuiCodParty.PartyPrivate_JoinableFriends(fromBob).Count() == 1 && !LuiCodParty.PartyPrivate_BusyFriends(fromBob).Any() && LuiCodParty.PartyPrivate_TitleFriends(fromBob).Count() == 1,
              "friends: bob's classes: one joinable, no busy, one title friend");
        Check(b.Get(() => LuiCodParty.PartyPrivate_IsPlayerJoinable(a.Xuid)) && !b.Get(() => LuiCodParty.PartyPrivate_IsPlayerJoinable(0x1234)), "friends: IsPlayerJoinable(alice) is true, an unknown id false");
        var fromAlice = a.Friends();
        Check(fromAlice.Count == 1 && fromAlice[0].DisplayName == "bob" && fromAlice[0].IsOnline && !fromAlice[0].IsJoinable &&
              LuiCodParty.PartyPrivate_BusyFriends(fromAlice).Count() == 1 && !LuiCodParty.PartyPrivate_JoinableFriends(fromAlice).Any(),
              "friends: alice sees bob online and busy (no join info)");

        // ---- an invite --------------------------------------------------------------------------------------------------------
        Check(b.Get(() => LuiCodParty.PartyPrivate_SendInvite(a.User)) == null, "invite: bob (in no party) has nobody to invite to");
        var sent = a.Get(() => LuiCodParty.PartyPrivate_SendInvite(b.User));
        Check(sent != null && sent.IsOk, "invite: alice's platform invite to bob is sent");
        Tick(2, a, b);
        Check(b.PP.Received.Count == 1 && b.PP.Received[0].Session == session && b.PP.Received[0].From == a.User, "invite: bob received the invite (InviteReceived) from alice for her session");
        Check(b.Get(() => LuiCodParty.PartyPrivate_AcceptLastInvite()) && b.PP.Received.Count == 0, "invite: bob accepts the last invite (acceptLastGameInvite)");
        Check(Until(() => b.In(Party) != 0 && b.PP.Join == null && a.SlotOf(Party, b.Xuid) >= 0, all), "invite: bob joined alice's party (engine session, joinParty, partyaccept, memberJoin, state)");
        Tick(5, a, b);
        Check(a.Count(Party) == 2 && a.NameAt(Party, 0) == "alice" && a.NameAt(Party, 1) == "bob", "invite: alice sees two members, alice and bob");
        Check(b.Count(Party) == 2 && b.NameAt(Party, 0) == "alice" && b.NameAt(Party, 1) == "bob", "invite: bob sees two members, alice and bob");
        Check(b.PP.JoinedSession == session && b.PP.JoinsStarted == 1 && b.PP.JoinsSucceeded == 1 && b.PP.JoinsFailed == 0 && b.Restarts == 0, "invite: bob's join bookkeeping");
        Check(a.Online.GetMembers(session).Count == 2, "invite: both are members of the engine session");
        Check(b.Errors.Count == 0 && a.Errors.Count == 0, "invite: no error popup");

        // The same invite again: bob is in that session already ("Received invite to current session. Not doing anything about it").
        hub.Invite("alice", "bob", session);
        Tick(2, a, b);
        Check(b.Get(() => LuiCodParty.PartyPrivate_AcceptLastInvite()), "invite again: received");
        Tick(5, a, b);
        Check(b.PP.IgnoredSameSession == 1 && b.PP.Join == null && b.PP.JoinsStarted == 1 && b.In(Party) != 0, "invite again: an invite to the session bob is in is ignored");

        // ---- leaving ----------------------------------------------------------------------------------------------------------
        b.Run(() => LuiCodParty.PartyPrivate_LeaveClientParty());
        Check(Until(() => a.Count(Party) == 1 && a.Online.GetMembers(session).Count == 1, all, 60), "leave: bob left; alice sees one member and one engine session member");
        Check(b.In(Party) == 0 && b.PP.JoinedSession == null, "leave: bob is out of the party and has no joined session");
        Tick(10, a, b);

        // ---- joining a friend from the friends list ------------------------------------------------------------------------------
        b.Run(() => b.Engine.partyNet_notRetail.NetcodeOverride = 0x82a);
        Check(b.Get(() => LuiCodParty.PartyPrivate_JoinFriend(a.Xuid)), "friend join (refused): alice is joinable");
        Check(Until(() => b.PP.JoinsFailed == 1, all, 120), "friend join (refused): the join ended");
        Check(b.PP.LastJoinFailure == "@XBOXLIVE_WRONGNETCODE" && b.Side(Party).JoinFailure == "netcode" && b.Errors.Contains("@XBOXLIVE_WRONGNETCODE"),
              "friend join (refused): the wrong netcode shows the t6mp reason text");
        Tick(5, a, b);
        Check(b.In(Party) == 0 && a.Online.GetMembers(session).Count == 1 && b.PP.JoinedSession == null && b.Restarts == 1 && a.Count(Party) == 1,
              "friend join (refused): bob left the engine session again and restarted his own party");
        b.Run(() => b.Engine.partyNet_notRetail.NetcodeOverride = null);

        Check(b.Get(() => LuiCodParty.PartyPrivate_JoinFriend(a.Xuid)) && !b.Get(() => LuiCodParty.PartyPrivate_JoinFriend(0x1234)), "friend join: alice is joinable, an unknown id is not");
        Check(Until(() => b.In(Party) != 0 && b.PP.Join == null && a.SlotOf(Party, b.Xuid) >= 0, all), "friend join: bob joined alice from the friends list");
        Tick(5, a, b);
        Check(a.Count(Party) == 2 && b.Count(Party) == 2 && b.PP.JoinsSucceeded == 2, "friend join: both see two members");

        // ---- the end messages ----------------------------------------------------------------------------------------------------
        a.Run(() => Check(LuiCodParty.PartyHost_SendPartyAwakeMsgToParty(Party, 0), "awake message: sent to bob"));
        Tick(5, a, b);
        Check(b.Side(Party).Log.Contains("pawake"), "awake message: bob's client handled pawake");
        int slot = a.SlotOf(Party, b.Xuid);
        a.Run(() => LuiCodParty.Party_StopParty_RemoveMember(Party, slot, true));
        Check(Until(() => b.In(Party) == 0, all, 60), "keep together: bob left on endpartykeeptogether");
        Check(b.Side(Party).Log.Contains("endpartykeeptogether") && b.Stops.Count > 0 && b.Stops[^1], "keep together: bob's party stopped with keepPartyTogether");
        Check(a.Count(Party) == 1, "keep together: alice's member list holds only her");
        Tick(10, a, b);

        // ---- a join request from the overlay (the platform's join button: the +connect_lobby text) ---------------------------------
        hub.RequestJoin("bob", "alice", connect);
        Check(Until(() => b.In(Party) != 0 && b.PP.Join == null && a.SlotOf(Party, b.Xuid) >= 0, all), "join request: bob joined through the platform's join intent");
        Tick(5, a, b);
        Check(a.Count(Party) == 2 && b.Count(Party) == 2, "join request: both see two members");
        b.Run(() => LuiCodParty.PartyPrivate_LeaveClientParty());
        Check(Until(() => a.Count(Party) == 1, all, 60), "join request: bob left again");
        Check(b.Errors.Count == 1 && a.Errors.Count == 0, "no other error popup than the refused join's");
    }
}
