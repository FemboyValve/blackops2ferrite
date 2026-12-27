using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;
using T6.Content.LuiCod;

// party-protocol: O4a / O4b (Docs/T6OnlinePlan.md section 13), the retail party packets over T6FakeOnline. Needs no install.
// Every user is a full LuiCodEngine + HksMemory + Dvars + HksVm (no LUI, no assets) entered one at a time on this thread; the packets cross
// the fake hub's "party" channel (T6PartyDatagram). Time is a virtual clock shared by every user (100 ms per round).
// Covers: a join (joinParty -> partyaccept -> memberJoin -> state segments -> psack) with both member lists, a state of several pseg,
// heartbeats keeping members alive, a silent member timing out, a kick (the kicked text, the engine-session kick, the connection close),
// the host ending the party, a leader leaving the game lobby (leaderdis -> leaderleft), forged xuids (joinParty and memberJoin), the
// retail refusals with their texts (netcode, playlist old / new, full, banned, nothosting, merging) and 10% datagram loss.
internal static class PartyProtocolCommand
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

    const uint Lobby = LuiCodParty.g_lobbyData;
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
        public readonly List<string> Effects = new();
        public readonly List<OnlineUserId> Kicked = new();
        public readonly OnlineUserId User;
        public readonly ulong Xuid;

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
                Dvars.Dvar_RegisterInt("party_mergingJitter"u8, 15000, 1, 2147483647, 0x0, "");   // Party_ClearJoinParty
                Engine.liveXuid = Xuid;
                Encoding.Latin1.GetBytes(name).CopyTo(Engine.liveGamertag, 0);
                Engine.DwNet = Layer;
                Check(Layer.OpenParty(), name + ": the party channel listens");
                var pn = Engine.partyNet_notRetail;
                pn.Clock = () => clock_;
                pn.ErrorSink = text => Errors.Add(text);
                pn.DisconnectEffect = (kind, arg) => Effects.Add(kind + " " + arg);
                pn.EngineKick = (_, user) => { Kicked.Add(user); return true; };
                pn.StopParty = (party, keep) =>
                {
                    // Party_StopParty's packet effects (the rest of it needs the whole UI): a client tells its host and drops its state.
                    if (Mem.I32(party + 0x9584) == 0)
                        LuiCodParty.PartyNet_ClientLeave(party);
                    Mem.W32(party + 0x958c, 0);
                    Mem.W32(party + 0x9588, 0);
                    for (int i = 0; i < 0x12; ++i)
                        Mem.Fill(LuiCodParty.Member(party, i), 0, 0x148);
                };
                LuiCodParty.PartyNet_Datagram();   // the accept policy must be set before the first incoming connection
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

        public void Dispose() => Layer.Dispose();

        public PartySide Side(uint party) => Get(() => LuiCodParty.PartyNet_Side(party));
        public int In(uint party) => Get(() => Mem.I32(party + 0x958c));
        public int Count(uint party) => Get(() => LuiCodParty.Party_CountMembersEvenIfInactive(party));
        public int Status(uint party, int slot) => Get(() => (int)Mem.U8(LuiCodParty.Member(party, slot)));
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
                if (Status(party, i) >= 3 && XuidAt(party, i) == xuid) return i;
            return -1;
        }
        public byte[] Adr(Node host) => Get(() => LuiCodParty.PartyNet_Datagram()!.AddressOf(host.User));
    }

    static byte[] MakeMember(ulong xuid, string name, bool local = false)
    {
        var m = new byte[0x148];
        if (local)
        {
            // A member that is not a connection (a filler): loopback, so the host neither times it out nor sends it packets.
            BitConverter.TryWriteBytes(m.AsSpan(0xa4, 4), T6PartyDatagram.NetadrTypeLoopback);
        }
        BitConverter.TryWriteBytes(m.AsSpan(0x38, 8), xuid);
        Encoding.Latin1.GetBytes(name).CopyTo(m, 0x40);
        BitConverter.TryWriteBytes(m.AsSpan(0xd8, 4), 3);
        BitConverter.TryWriteBytes(m.AsSpan(0xe4, 4), 17);
        return m;
    }

    /// <summary>A party hosted by <paramref name="host"/>: active, in party, the local host member in slot 0.</summary>
    static void Host(Node host, uint party)
    {
        host.Run(() =>
        {
            var m = host.Mem;
            m.W32(party + 0x9590, 1);
            m.W32(party + 0x9584, 1);
            m.W32(party + 0x958c, 1);
            m.W32(party + 0x94a0, 0);
            m.W32(party + 0x9534, clock_);
            uint slot0 = LuiCodParty.Member(party, 0);
            m.Write(slot0, MakeMember(host.Xuid, host.Name));
            m.W8(slot0, 3);
            m.W32(slot0 + 0xa4, T6PartyDatagram.NetadrTypeLoopback);
        });
    }

    static void Active(Node node, uint party) => node.Run(() => node.Mem.W32(party + 0x9590, 1));

    static void Join(Node client, Node host, uint party, byte[]? member = null)
    {
        Active(client, party);
        client.Run(() => Check(LuiCodParty.PartyClient_RequestJoin(party, 0, client.Adr(host), member ?? MakeMember(client.Xuid, client.Name)), client.Name + ": the join request is sent"));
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
                    foreach (uint party in new[] { Lobby, Party })
                    {
                        if (node.Mem.I32(party + 0x9590) != 1)
                            continue;
                        if (node.Mem.I32(party + 0x9584) != 0)
                            LuiCodParty.PartyNet_HostFrame(party, 0);
                        else
                            LuiCodParty.PartyClient_Frame(party, 0);
                    }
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

    static T6FakeOnlineHub NewHub(string name, int loss = 0)
    {
        var hub = new T6FakeOnlineHub(name, 7) { AcceptMembersOnly = false, DatagramLossPercent = loss };
        return hub;
    }

    public static int Run()
    {
        failures_ = checks_ = 0;
        LuiCodParty.TestClock = () => clock_;
        JoinAndState();
        LargeState();
        Heartbeats();
        SilentMember();
        KickAndEnd();
        LeaderLeft();
        DisconnectFromHostClientForm();
        ForgedIdentity();
        Refusals();
        DatagramLoss();
        Wire();
        LuiCodParty.TestClock = null;
        Console.WriteLine(failures_ == 0 ? $"PASS party-protocol: {checks_} checks" : $"FAIL party-protocol: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void Wire()
    {
        var m = new T6PartyMsg();
        m.WriteString("1ph x");
        m.WriteBit(true);
        m.WriteBits(5, 3);
        m.WriteBigLong(0x1ad225);
        m.WriteBigShort(0x1234);
        m.WriteInt64(-2);
        m.WriteByte(200);
        var r = T6PartyMsg.ForRead(m.Bytes);
        Check(Encoding.Latin1.GetString(r.ReadString()) == "1ph x" && r.ReadBit() && r.ReadBits(3) == 5 && r.ReadBigLong() == 0x1ad225 &&
              r.ReadBigShort() == 0x1234 && r.ReadInt64() == -2 && r.ReadByte() == 200 && !r.Overflowed, "wire: bits, bytes, big endian header fields and strings round-trip");
        r.ReadByte();
        Check(r.Overflowed, "wire: a read past the end overflows");
        Check(T6PartyMemberCodec.Fields.Length == 44 && T6PartyMemberCodec.Fields[11].Offset == 0x38 && T6PartyMemberCodec.Fields[12].Bits == -7, "wire: the 44-field partyMemberFields table");
        Check(LuiCodParty.PartyNet_JoinFailureText("netcode") == "@XBOXLIVE_WRONGNETCODE" && LuiCodParty.PartyNet_JoinFailureText("oldplaylist") == "@XBOXLIVE_PLAYLISTISOLD" &&
              LuiCodParty.PartyNet_JoinFailureText("newplaylist") == "@XBOXLIVE_PLAYLISTISNEW" && LuiCodParty.PartyNet_JoinFailureText("banned") == "@EXE_BANNED",
              "wire: the join failure texts of the image's table");
        var id = new OnlineUserId("STEAM", BitConverter.GetBytes(76561198000000001UL));
        Check(T6PartyDatagram.XuidOf(id) == 76561198000000001UL, "wire: the xuid of a Steam user is its Steam id");
    }

    // ---- scenarios --------------------------------------------------------------------------------------------------------

    static void JoinAndState()
    {
        var hub = NewHub("o4-join");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];
        Host(a, Party);
        Join(b, a, Party);
        Check(Until(() => b.In(Party) != 0 && a.SlotOf(Party, b.Xuid) >= 0, all), "join: bob joined alice's party (joinParty, partyaccept, memberJoin, state)");
        Tick(5, a, b);
        int slotB = a.SlotOf(Party, b.Xuid);
        Check(slotB == 1 && a.NameAt(Party, 1) == "bob" && a.Count(Party) == 2, "join: alice's list has alice and bob");
        Check(b.SlotOf(Party, a.Xuid) == 0 && b.NameAt(Party, 0) == "alice" && b.SlotOf(Party, b.Xuid) == 1 && b.Count(Party) == 2, "join: bob's list has alice and bob");
        Check(b.Get(() => b.Mem.I32(Party + 0x9588)) == 0 && b.Get(() => b.Mem.I32(Party + 0x9584)) == 0 && b.Get(() => LuiCodParty.HostNum(Party)) == 0, "join: bob is a client of host 0, no join pending");
        int change = a.Get(() => a.Mem.I32(Party + 0x9534));
        Check(b.Side(Party).LastPartyStateTime == change, "join: the state bob holds is the host's current one");
        Check(a.Get(() => a.Mem.I32(LuiCodParty.Member(Party, 1) + 0x10)) == change, "join: the host got bob's psack");
        Check(a.Get(() => a.Mem.U32(LuiCodParty.Member(Party, 1) + 4)) != 0, "join: the acked member bits are set after the ack");
        Check(b.Get(() => b.Mem.I32(LuiCodParty.Member(Party, 1) + 0xa4)) == T6PartyDatagram.NetadrTypeLoopback, "join: bob's own member is local on bob");
        Check(a.Get(() => a.Mem.I32(LuiCodParty.Member(Party, 1) + 0xa4)) == T6PartyDatagram.NetadrTypeIp, "join: bob's member on alice has a transport address");
        Check(b.Errors.Count == 0 && a.Errors.Count == 0, "join: no error popup");

        // A member change reaches the client again (a new state, only the changed member's data).
        a.Run(() =>
        {
            uint m = LuiCodParty.Member(Party, 1);
            a.Mem.W32(m + 0xe4, 99);
            a.Mem.W32(Party + 0x9534, clock_);
            a.Mem.W32(m + 4, 0);
        });
        Tick(15, a, b);
        Check(b.Get(() => b.Mem.I32(LuiCodParty.Member(Party, 1) + 0xe4)) == 99 || b.Side(Party).LastPartyStateTime == a.Get(() => a.Mem.I32(Party + 0x9534)), "join: a changed state is re-sent and acked");
    }

    static void LargeState()
    {
        var hub = NewHub("o4-large");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];
        Host(a, Party);
        a.Run(() =>
        {
            for (int i = 2; i < 16; ++i)
            {
                uint m = LuiCodParty.Member(Party, i);
                a.Mem.Write(m, MakeMember(0x7000000000000000UL + (ulong)i, "filler" + i, true));
                a.Mem.W8(m, 3);
                a.Mem.Write(m + 0x9c, new byte[] { 1, 2, 3, 4 });
            }
        });
        Join(b, a, Party);
        Check(Until(() => b.In(Party) != 0 && b.Count(Party) == 16, all), "large state: bob received all 16 members");
        Check(b.Side(Party).Log.Count(n => n == "pseg") >= 3, "large state: the state needed three or more pseg segments");
        Tick(5, a, b);   // the psack of the last segment is still on its way when the list is complete
        Check(b.NameAt(Party, 9) == "filler9" && b.NameAt(Party, 15) == "filler15", "large state: members from the last segment are intact");
        Check(a.Get(() => a.Mem.I32(LuiCodParty.Member(Party, 1) + 0x10)) == a.Get(() => a.Mem.I32(Party + 0x9534)), "large state: acked once complete");
    }

    static void Heartbeats()
    {
        var hub = NewHub("o4-heartbeat");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];
        Host(a, Party);
        Join(b, a, Party);
        Until(() => b.In(Party) != 0, all);
        int before = clock_;
        Tick(150, a, b);   // 15 s: longer than every time-out
        Check(a.SlotOf(Party, b.Xuid) == 1 && b.In(Party) != 0, "heartbeats: both stay in the party for 15 s");
        Check(a.Side(Party).Log.Count(n => n == "pha") > 10 && b.Side(Party).Log.Count(n => n == "ph") > 10, "heartbeats: ph and pha flow");
        Check(clock_ - before >= 15000, "heartbeats: virtual time advanced");
    }

    static void SilentMember()
    {
        var hub = NewHub("o4-silent");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        using var c = new Node(hub, "carol");
        Node[] all = [a, b, c];
        Host(a, Party);
        Join(b, a, Party);
        Join(c, a, Party);
        Check(Until(() => b.Count(Party) == 3 && c.Count(Party) == 3, all), "silent: three members");
        Tick(130, a, b);   // carol goes silent: > party_clientTimeout (10 s)
        Check(a.SlotOf(Party, c.Xuid) < 0 && a.Count(Party) == 2, "silent: carol timed out on the host");
        Tick(10, a, b);
        Check(b.SlotOf(Party, c.Xuid) < 0 && b.Count(Party) == 2 && b.SlotOf(Party, b.Xuid) >= 0, "silent: bob's list lost carol, bob stayed");
    }

    static void KickAndEnd()
    {
        var hub = NewHub("o4-kick");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];
        Host(a, Party);
        Join(b, a, Party);
        Until(() => b.In(Party) != 0, all);
        a.Run(() => LuiCodParty.PartyHost_KickPlayer(Party, 1, "EXE_PLAYERKICKED"));
        Check(a.SlotOf(Party, b.Xuid) < 0 && a.Kicked.Contains(b.User), "kick: removed from the host's list and from the engine session");
        Check(Until(() => b.In(Party) == 0, all, 30), "kick: bob left the party");
        Check(b.Side(Party).DisconnectText == "EXE_PLAYERKICKED" && b.Effects.Contains("partyend_reason EXE_PLAYERKICKED") && b.Effects.Contains("open_popup popup_xboxlive_partyended") && b.Effects.Contains("close_popup popup_xboxlive_lobbyended"), "kick: bob got the kicked reason in popup_xboxlive_partyended (client DisconnectFromHost, dump 00567d50)");
        Tick(10, a, b);
        Check(a.Get(() => a.Engine.partyNet_notRetail.PendingClose.Count) == 0, "kick: the connection was closed after its grace period");

        // The party ends: bob joins again, alice ends it.
        Join(b, a, Party);
        Check(Until(() => b.In(Party) != 0, all), "end: bob re-joined");
        a.Run(() => LuiCodParty.PartyHost_EndParty(Party, "@XBOXLIVE_PARTYENDED"));
        Check(Until(() => b.In(Party) == 0, all, 30), "end: bob returned when the host ended the party");
        Check(b.Side(Party).DisconnectText == "@XBOXLIVE_PARTYENDED" && b.Effects.Contains("partyend_reason @XBOXLIVE_PARTYENDED"), "end: bob got the party-ended reason");
        Check(a.Count(Party) == 1, "end: only the host remains");
    }

    static void LeaderLeft()
    {
        var hub = NewHub("o4-leader");
        using var a = new Node(hub, "alice");   // the game lobby's host
        using var b = new Node(hub, "bob");     // a private party's leader
        using var c = new Node(hub, "carol");   // bob's party member
        Node[] all = [a, b, c];
        Host(a, Lobby);
        Join(b, a, Lobby);
        Join(c, a, Lobby);
        Check(Until(() => b.In(Lobby) != 0 && c.In(Lobby) != 0 && a.Count(Lobby) == 3, all), "leader left: bob and carol are in alice's lobby");
        // bob hosts a private party with carol; carol is a client of bob.
        Host(b, Party);
        b.Run(() =>
        {
            uint m = LuiCodParty.Member(Party, 1);
            b.Mem.Write(m, MakeMember(c.Xuid, c.Name, true));
            b.Mem.W8(m, 3);
        });
        c.Run(() =>
        {
            c.Mem.W32(Party + 0x9590, 1);
            c.Mem.W32(Party + 0x958c, 1);
            c.Mem.W32(Party + 0x94a0, 0);
            uint m = LuiCodParty.Member(Party, 0);
            c.Mem.Write(m, MakeMember(b.Xuid, b.Name));
            c.Mem.W8(m, 3);
        });
        b.Run(() => LuiCodParty.PartyNet_ClientLeave(Lobby, true));
        Check(Until(() => c.In(Lobby) == 0, all, 40), "leader left: carol (bob's party member) left the lobby on leaderleft");
        Check(a.SlotOf(Lobby, b.Xuid) < 0, "leader left: bob was removed from the lobby");
        Check(c.Side(Lobby).Log.Contains("leaderleft") && a.Side(Lobby).Log.Contains("leaderdis"), "leader left: leaderdis and leaderleft were handled");
    }

    /// <summary>The client form of PartyClient_DisconnectFromHost (dump 00567d50; recomp commit 68abd3b): the host is told, the lobby is cleared, the LUI popups and the private party's
    /// restart commands run, and the menu is set by the session mode.</summary>
    static void DisconnectFromHostClientForm()
    {
        var hub = NewHub("o4-disc");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];

        // A kick out of the game lobby, online public: popup + xstartprivateparty + party_switchlobbiesifneeded; the private party is not hosted.
        Host(a, Lobby);
        Join(b, a, Lobby);
        Check(Until(() => b.In(Lobby) != 0, all), "disc: bob joined alice's lobby");
        b.Run(() => { b.Engine.sessionModeState = 4; b.Engine.liveConnectionState = 10; });
        b.Run(() => LuiCodParty.PartyClient_DisconnectFromHost(Lobby, 0, "@EXE_PLAYERKICKED"));
        string[] expected =
        [
            "close_popup popup_reconnectingtoparty", "awake ", "command xstartprivateparty", "command party_switchlobbiesifneeded",
            "close_all_popups ", "partyend_reason @EXE_PLAYERKICKED", "open_popup popup_xboxlive_partyended",
        ];
        Check(b.Effects.SequenceEqual(expected), "disc: kicked from the lobby -> popup, xstartprivateparty, switch, partyended popup, no menu change (" + string.Join(" | ", b.Effects) + ")");
        Check(b.In(Lobby) == 0 && b.Count(Lobby) == 0, "disc: the lobby is cleared");
        Check(Until(() => a.Side(Lobby).Log.Contains("dis") && a.Count(Lobby) == 1, all, 40), "disc: the host got the dis and dropped bob");

        // The same with no reason (a deliberate leave): no popups of the ended party.
        b.Effects.Clear();
        Join(b, a, Lobby);
        Check(Until(() => b.In(Lobby) != 0, all), "disc: bob re-joined");
        b.Run(() => LuiCodParty.PartyClient_DisconnectFromHost(Lobby, 0, ""));
        Check(!b.Effects.Any(e => e.StartsWith("partyend_reason") || e.StartsWith("close_all_popups")) && b.Effects.Contains("command xstartprivateparty"), "disc: an empty reason opens no ended popup");

        // Not connected to Demonware (state != 10): the private party is not restarted.
        b.Effects.Clear();
        Join(b, a, Lobby);
        Until(() => b.In(Lobby) != 0, all);
        b.Run(() => b.Engine.liveConnectionState = 1);
        b.Run(() => LuiCodParty.PartyClient_DisconnectFromHost(Lobby, 0, "x"));
        Check(!b.Effects.Any(e => e.StartsWith("command")), "disc: no xstartprivateparty while Demonware is not connected");

        // Online and private: UI_SetActiveMenu(2); system link: UI_SetActiveMenu(1).
        foreach (var (mode, menu) in new[] { (12, "2"), (2, "1") })
        {
            b.Effects.Clear();
            Join(b, a, Lobby);
            Until(() => b.In(Lobby) != 0, all);
            b.Run(() => { b.Engine.sessionModeState = mode; b.Engine.liveConnectionState = 10; });
            b.Run(() => LuiCodParty.PartyClient_DisconnectFromHost(Lobby, 0, "@EXE_PARTYENDED"));
            Check(b.Effects.Contains("set_menu " + menu), $"disc: session mode {mode:x} sets the active menu {menu} (" + string.Join(" | ", b.Effects) + ")");
        }

        // The host stops answering: the client times out through PartyClient_HostTimedOut -> DisconnectFromHost with @XBOXLIVE_PARTYENDED.
        b.Effects.Clear();
        b.Run(() => b.Engine.sessionModeState = 4);
        Join(b, a, Lobby);
        Until(() => b.In(Lobby) != 0, all);
        Tick(130, b);
        Check(b.In(Lobby) == 0 && b.Effects.Contains("partyend_reason @XBOXLIVE_PARTYENDED") && b.Effects.Contains("open_popup popup_xboxlive_partyended"), "disc: host timeout -> partyended popup (" + string.Join(" | ", b.Effects) + ")");

        // A private party member (partyId 1): lobbyended popup closed, reason popup, no restart and no menu change.
        b.Effects.Clear();
        Host(a, Party);
        Join(b, a, Party);
        Until(() => b.In(Party) != 0, all);
        b.Run(() => LuiCodParty.PartyClient_DisconnectFromHost(Party, 0, "@EXE_PLAYERKICKED"));
        Check(b.Effects.SequenceEqual(["close_popup popup_reconnectingtoparty", "command xstartprivateparty", "command party_switchlobbiesifneeded", "close_popup popup_xboxlive_lobbyended", "partyend_reason @EXE_PLAYERKICKED", "open_popup popup_xboxlive_partyended"]),
            "disc: a private party member: lobbyended closed, partyended opened (" + string.Join(" | ", b.Effects) + ")");
    }

    static void ForgedIdentity()
    {
        var hub = NewHub("o4-forge");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        using var c = new Node(hub, "carol");
        Node[] all = [a, b, c];
        Host(a, Party);

        // joinParty claiming another user's xuid.
        b.Run(() => b.Engine.liveXuid = c.Xuid);
        Join(b, a, Party);
        Check(Until(() => b.Side(Party).JoinFailure != null, all, 60), "forged: a joinParty with a foreign xuid is refused");
        Check(b.Side(Party).JoinFailure == "badidentity" && a.Count(Party) == 1 && a.Kicked.Contains(b.User), "forged: refused as badidentity, nobody added, bob kicked from the engine session");
        Tick(10, a, b, c);

        // memberJoin whose member claims another user's xuid.
        b.Run(() => b.Engine.liveXuid = b.Xuid);
        Join(b, a, Party, MakeMember(c.Xuid, "bob"));
        Check(Until(() => b.Side(Party).JoinFailure == "badidentity", all, 60), "forged: a memberJoin with a foreign xuid is refused");
        Check(a.SlotOf(Party, c.Xuid) < 0 && a.SlotOf(Party, b.Xuid) < 0 && a.Count(Party) == 1 && b.In(Party) == 0, "forged: the forged member was not added");
    }

    static void Refusals()
    {
        var hub = NewHub("o4-refuse");
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        Node[] all = [a, b];
        Host(a, Party);
        void Attempt(string reason, string text, string label)
        {
            b.Errors.Clear();
            Join(b, a, Party);
            Check(Until(() => b.Side(Party).JoinFailure != null, all, 80), label + ": answered");
            Check(b.Side(Party).JoinFailure == reason && (text == "" || b.Side(Party).JoinFailureText == text) && b.In(Party) == 0, label + $": refused as {reason} {text}");
            Tick(5, a, b);
        }

        b.Run(() => b.Engine.partyNet_notRetail.NetcodeOverride = 0x82a);
        Attempt("netcode", "@XBOXLIVE_WRONGNETCODE", "wrong netcode");
        b.Run(() => b.Engine.partyNet_notRetail.NetcodeOverride = null);

        a.Run(() => a.Engine.partyEngine_notRetail.PlaylistVersion = 100);
        b.Run(() => b.Engine.partyEngine_notRetail.PlaylistVersion = 99);
        Attempt("oldplaylist", "@XBOXLIVE_PLAYLISTISOLD", "old playlist");
        b.Run(() => b.Engine.partyEngine_notRetail.PlaylistVersion = 101);
        Attempt("newplaylist", "@XBOXLIVE_PLAYLISTISNEW", "new playlist");
        b.Run(() => b.Engine.partyEngine_notRetail.PlaylistVersion = 100);

        a.Run(() =>
        {
            for (int i = 1; i < 18; ++i)
            {
                uint m = LuiCodParty.Member(Party, i);
                a.Mem.Write(m, MakeMember(0x7100000000000000UL + (ulong)i, "full" + i, true));
                a.Mem.W8(m, 3);
            }
        });
        Attempt("anonfull", "@EXE_SERVERISFULL", "full party");
        a.Run(() =>
        {
            for (int i = 1; i < 18; ++i)
                a.Mem.Fill(LuiCodParty.Member(Party, i), 0, 0x148);
        });

        a.Run(() => a.Mem.Write(LuiCodParty.g_lobbyBans, BitConverter.GetBytes(b.Xuid)));
        Attempt("banned", "@EXE_BANNED", "banned xuid");
        a.Run(() => a.Mem.Fill(LuiCodParty.g_lobbyBans, 0, 0x100));

        a.Run(() => a.Mem.W32(Party + 0x9588, 1));
        Attempt("merging", "", "host joining another party");
        a.Run(() => a.Mem.W32(Party + 0x9588, 0));

        a.Run(() =>
        {
            a.Mem.W32(Party + 0x9584, 0);
            a.Mem.W32(Party + 0x9490, clock_ + 1_000_000);   // alice's own client frame must not time her host out meanwhile
        });
        Attempt("nothosting", "@EXE_PARTYNOTHOSTING", "not hosting");
        a.Run(() => a.Mem.W32(Party + 0x9584, 1));

        // After every refusal bob can still join.
        Join(b, a, Party);
        Check(Until(() => b.In(Party) != 0 && a.SlotOf(Party, b.Xuid) >= 0, all), "refusals: a clean join still works afterwards");
    }

    static void DatagramLoss()
    {
        var hub = NewHub("o4-loss", 10);
        using var a = new Node(hub, "alice");
        using var b = new Node(hub, "bob");
        using var c = new Node(hub, "carol");
        Node[] all = [a, b, c];
        Host(a, Party);
        a.Run(() =>
        {
            for (int i = 3; i < 12; ++i)
            {
                uint m = LuiCodParty.Member(Party, i);
                a.Mem.Write(m, MakeMember(0x7200000000000000UL + (ulong)i, "lossy" + i, true));
                a.Mem.W8(m, 3);
            }
        });
        Join(b, a, Party);
        Join(c, a, Party);
        bool converged = Until(() => b.Count(Party) == 12 && c.Count(Party) == 12 && b.Side(Party).LastPartyStateTime == a.Get(() => a.Mem.I32(Party + 0x9534)) &&
                                     c.Side(Party).LastPartyStateTime == a.Get(() => a.Mem.I32(Party + 0x9534)), all, 600);
        Check(converged, "loss 10%: both clients converged on the full member list");
        Check(hub.DatagramsDropped > 0, "loss 10%: datagrams were dropped on the wire");
        Check(a.Count(Party) == 12, "loss 10%: the host has 12 members");
        Tick(100, a, b, c);
        Check(b.In(Party) != 0 && c.In(Party) != 0, "loss 10%: members survive 10 s of heartbeats under loss");
        a.Run(() => LuiCodParty.PartyHost_KickPlayer(Party, a.SlotOf(Party, c.Xuid), "EXE_PLAYERKICKED"));
        Check(Until(() => c.In(Party) == 0, all, 300), "loss 10%: a kick (sent twice) or the host time-out removes carol");
    }
}
