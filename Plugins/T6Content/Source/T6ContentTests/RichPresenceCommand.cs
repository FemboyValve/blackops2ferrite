using Ferrite.Managed;
using T6.Content.Hks;
using T6.Content.LuiCod;

// rich-presence: the Live rich presence the client publishes to Demonware (recomp commit 2cbd09a; Party.RichPresence.cs) over T6FakeOnline. Needs no install and no engine host.
// Covers the 20 byte context table (ctx0 the protocol hash, ctx1 the presence state, ctx5 the gametype index, ctx6 the map index, ctx14 joinable), the 5000 ms cadence,
// the dirty gating (an unchanged table is not published again), the one-in-flight rule (task_PresenceSet), the connection-state gate and the invite-aware
// joinability (Live_AreWeJoinable 00870df0: the session flags, privacy 2 = invite only -> reason 2 unless invited, privacy 3 -> reason 1, system link -> reason 4,
// a zero session id).
internal static class RichPresenceCommand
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
    const uint Lobby = LuiCodParty.g_lobbyData;

    sealed class Node
    {
        public readonly T6FakeOnline Online;
        public readonly T6FakeOnlineHub Hub;
        public readonly HksMemory Mem = new();
        public readonly HksVm Vm;
        public readonly Dvars Dvars = new();
        public readonly LuiCodEngine Engine = new();

        public Node(T6FakeOnlineHub hub, string name)
        {
            Hub = hub;
            Online = hub.Attach(name);
            Vm = new HksVm(Mem);
            Engine.Dvars = Dvars;
            Run(() =>
            {
                LuiCodParty.PartyNet_MapGlobalsForTests(Mem);
                Mem.W32(Party, LuiCodParty.g_partySession);
                Mem.W32(Lobby, LuiCodParty.g_lobbySession);
                Engine.liveConnectionState = 10;
                Engine.liveSignInState = 2;
                Engine.demonwareLobbyConnected = true;
                Engine.liveOnline_notRetail = new LiveOnlineLink { Online = Online };
                Engine.partyNet_notRetail.Clock = () => clock_;
                Dvars.Dvar_RegisterBool("xblive_loggedin"u8, true, 0, "");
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
    }

    // A running party with a session of the given flags / id and the given privacy (g_partyData: party_systemActive +0x9590, inParty +0x958c, privacy +0x95c0).
    static void SetParty(Node n, uint flags, int privacy, bool withId = true)
    {
        n.Run(() =>
        {
            var m = n.Mem;
            m.W32(Party + 0x9590, 1);
            m.W32(Party + 0x958c, 1);
            m.W32(Party + 0x95c0, (uint)privacy);
            uint session = LuiCodParty.g_partySession;
            m.W32(session + 0x58, flags);
            for (uint i = 0; i < 8; ++i) m.W8(session + 9 + i, (byte)(withId ? 0x10 + i : 0));
        });
    }

    static (bool Joinable, int Reason) Joinable(Node n, bool forInvite) => n.Get(() =>
    {
        bool joinable = LuiCodParty.Live_AreWeJoinable_desc(forInvite, out int reason);
        return (joinable, reason);
    });

    static void Step(Node n) => n.Run(() =>
    {
        n.Online.Pump();
        LuiCodParty.Live_PresenceFrame_desc(0);
    });

    public static int Run()
    {
        failures_ = checks_ = 0;
        T6PartyRetail.ProtocolNetFieldChecksumOverride = 0x12345678u;
        try
        {
            Joinability();
            Cadence();
        }
        finally
        {
            T6PartyRetail.ProtocolNetFieldChecksumOverride = null;
        }
        Console.WriteLine(failures_ == 0 ? $"PASS rich-presence: {checks_} checks" : $"FAIL rich-presence: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void Joinability()
    {
        var hub = new T6FakeOnlineHub();
        var n = new Node(hub, "alice");
        // No party, no lobby: retail's g_serverSession has no session id -> not joinable.
        Check(Joinable(n, false) is (false, 0), "no session: not joinable, no reason");
        // A running party with an open session and a session id.
        SetParty(n, 0, 0);
        Check(Joinable(n, false) is (true, 0), "an open party session is joinable");
        Check(Joinable(n, true) is (true, 0), "an open party session is joinable for an invite");
        SetParty(n, 0, 0, withId: false);
        Check(Joinable(n, false) is (false, 0), "a session id of zeros is not joinable");
        SetParty(n, 0x300, 0);
        Check(Joinable(n, false) is (false, 0), "flags bits 8 and 9 both set: closed to joins");
        SetParty(n, 0x100, 0);
        Check(Joinable(n, false).Joinable, "only one of bits 8 / 9: still joinable (retail ORs the complements)");
        // Party privacy: 2 = invite only (reason 2 unless the request is an invite), 3 = closed (reason 1 always).
        SetParty(n, 0, 2);
        Check(Joinable(n, false) is (false, 2), "privacy 2 (invite only): reason 2 for a plain request");
        Check(Joinable(n, true) is (true, 0), "privacy 2 (invite only): an invited request is joinable");
        SetParty(n, 0, 3);
        Check(Joinable(n, false) is (false, 1), "privacy 3 (closed): reason 1");
        Check(Joinable(n, true) is (false, 1), "privacy 3 (closed): reason 1 even when invited");
        SetParty(n, 0x300, 3);
        Check(Joinable(n, false) is (false, 0), "a session that is not joinable keeps reason 0 (the privacy test needs joinable)");
        // System link lobby: reason 4, never joinable.
        SetParty(n, 0, 0);
        n.Engine.sessionModeState |= 2;
        Check(Joinable(n, false) is (false, 4), "system link: reason 4");
        n.Engine.sessionModeState &= ~2;
        // The game lobby (party inactive, lobby inParty): the lobby session's flags and privacy (session mode bits 4 and 8).
        n.Run(() =>
        {
            var m = n.Mem;
            m.W32(Party + 0x958c, 0);
            m.W32(Lobby + 0x958c, 1);
            m.W32(Lobby + 0x9590, 1);
            m.W32(Lobby + 0x95c0, 2);
            uint session = LuiCodParty.g_lobbySession;
            m.W32(session + 0x58, 0);
            for (uint i = 0; i < 8; ++i) m.W8(session + 9 + i, (byte)(0x20 + i));
        });
        Check(Joinable(n, false) is (true, 0), "a game lobby is joinable; the privacy applies only in session mode bits 4 and 8");
        n.Engine.sessionModeState |= 0xc;
        Check(Joinable(n, false) is (false, 2), "a game lobby with privacy 2: reason 2");
        Check(Joinable(n, true) is (true, 0), "a game lobby with privacy 2: an invite is joinable");
        n.Engine.sessionModeState &= ~0xc;
        n.Run(() => n.Mem.W32(LuiCodParty.g_lobbySession + 0x58, 0x400));
        n.Run(() => n.Mem.W32(Lobby + 0x9590, 0));
        Check(Joinable(n, false) is (false, 0), "a lobby without party_systemActive and flags bit 10: not joinable");
        n.Engine.demoPlaying = true;
        n.Run(() => n.Mem.W32(Lobby + 0x9590, 1));
        Check(Joinable(n, false) is (false, 0), "playing a demo: not joinable");
    }

    static void Cadence()
    {
        var hub = new T6FakeOnlineHub { OperationLagSteps = 2 };
        var n = new Node(hub, "bob");
        // An open private party so the joinable context is 1.
        SetParty(n, 0, 0);
        n.Run(() => LuiCodParty.Live_SetPartyPresence(0));      // context 1 = 4
        clock_ = 1000;
        Step(n);                                                 // before the first 5 s: init only, nothing published
        Check(n.Online.PresenceContexts.Count == 0 && n.Get(() => n.Engine.presenceSetTask) == null, "the first frame at 1000 ms publishes nothing");
        clock_ = 5000;
        Step(n);
        var op = n.Get(() => n.Engine.presenceSetTask);
        Check(op != null, "the 5000 ms tick starts a publish");
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); });
        Check(n.Online.PresenceContexts.Count == 1 && n.Online.PresenceContexts[0].Length == 20, "one 20 byte context table was published");
        var table = n.Online.PresenceContexts.Count > 0 ? n.Online.PresenceContexts[0] : new byte[20];
        Check(BitConverter.ToUInt32(table, 0) == 0x12345678u, "context 0 is the protocol hash");
        Check(table[4] == 4, "context 1 is the presence state (party presence 4)");
        Check(table[4 + 14 - 1] == 1, "context 14 is 1: joinable");
        Check(table[4 + 5 - 1] == 0 && table[4 + 6 - 1] == 0, "contexts 5 and 6 are 0 outside a game");
        Check(n.Get(() => n.Mem.U8(0x02f5a474)) == 0, "the dirty byte is cleared after the publish");

        // The tick period: nothing before 5000 ms after the last tick, and an unchanged table is not published again.
        n.Run(() => { }); n.Online.PresenceContexts.Clear();
        clock_ = 9999;
        Step(n);
        clock_ = 10000;
        Step(n);
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); });
        Check(n.Online.PresenceContexts.Count == 0, "an unchanged table is not published again (not dirty)");

        // A change (the party closes: context 14 = 0) is published at the next tick.
        SetParty(n, 0x300, 0);
        clock_ = 14999;
        Step(n);
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); });
        Check(n.Online.PresenceContexts.Count == 0, "no publish before the 5000 ms period ends (14999)");
        clock_ = 15000;
        Step(n);
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); });
        Check(n.Online.PresenceContexts.Count == 1 && n.Online.PresenceContexts[0][4 + 14 - 1] == 0, "a changed context 14 is published at the 5000 ms tick");

        // One in flight: a change at the next tick while the previous publish is still running is held (dirty stays set) until it completes.
        SetParty(n, 0, 0);
        clock_ = 20000;
        Step(n);                                                 // starts a publish (not yet completed: the hub lags 2 steps)
        var first = n.Get(() => n.Engine.presenceSetTask);
        Check(first is { IsDone: false }, "a publish is in flight");
        SetParty(n, 0x300, 0);
        clock_ = 25000;
        n.Run(() => LuiCodParty.Live_PresenceFrame_desc(0));    // no Pump: the first publish is still running
        Check(ReferenceEquals(first, n.Get(() => n.Engine.presenceSetTask)) && n.Get(() => n.Mem.U8(0x02f5a474)) == 1, "no second publish while one is in flight; the table stays dirty");
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); n.Online.Pump(); });
        Check(first.IsDone, "the first publish completed");
        clock_ = 30000;
        Step(n);
        Check(!ReferenceEquals(first, n.Get(() => n.Engine.presenceSetTask)), "the held change is published once the first completed");

        // The connection state gate: not in state 10 nothing is published and the dirty byte stays.
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); n.Online.Pump(); });
        n.Online.PresenceContexts.Clear();
        SetParty(n, 0, 0);
        n.Engine.liveConnectionState = 9;
        clock_ = 35000;
        Step(n);
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); n.Online.Pump(); });
        Check(n.Online.PresenceContexts.Count == 0 && n.Get(() => n.Mem.U8(0x02f5a474)) == 1, "connection state 9: nothing published, the table stays dirty");
        n.Engine.liveConnectionState = 10;
        clock_ = 40000;
        Step(n);
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); n.Online.Pump(); });
        Check(n.Online.PresenceContexts.Count == 1, "back in state 10 the change is published");

        // In game: the map and gametype indices (mapRichPresenceInfo index, gametypeRichPresenceInfo index) and the presence state 1.
        n.Run(() =>
        {
            n.Dvars.Dvar_RegisterString("ui_mapname"u8, "mp_nuketown_2020"u8, 0, "");
            n.Dvars.Dvar_RegisterString("ui_gametype"u8, "tdm"u8, 0, "");
        });
        n.Engine.clientUIActiveFlags |= 1 << 5;
        n.Online.PresenceContexts.Clear();
        clock_ = 45000;
        Step(n);
        n.Run(() => { n.Online.Pump(); n.Online.Pump(); n.Online.Pump(); });
        var game = n.Online.PresenceContexts.Count > 0 ? n.Online.PresenceContexts[0] : new byte[20];
        Check(game[4] == 1, "in a Multiplayer game context 1 is 1");
        Check(game[4 + 5 - 1] == 1, "context 5 is the gametype index (tdm = 1)");
        Check(game[4 + 6 - 1] == 16, "context 6 is the map index (mp_nuketown_2020 = 16)");
    }
}
