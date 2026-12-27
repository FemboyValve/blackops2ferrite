using System.Security.Cryptography;
using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O4a / O4b (Docs/T6OnlinePlan.md section 13): the retail party packets over the engine's "party" channel. This file: the state,
// the dispatch (Party_HandlePacket 004f7300, PartyHost_HandlePacket 00508a90, Party_PacketIsFromHost 004db740,
// Party_NetAdrToPlatformNetAdr 004f0b60) and the shared senders. Host handlers: Party.PacketsHost.cs; client: Party.PacketsClient.cs;
// the transport and the wire codec: T6PartyDatagram.cs, PartyWire.cs.
//
// Evidence tags used in the comments of these files:
//   [t6mp-data]  read from the data sections of the Steam t6mp.exe (SHA-256 96db6f57...5c9d; .rdata/.data only: its .text is encrypted):
//                a table, a string, a handler name and the function address stored in it. Verdict: confirmed.
//   [recomp-unproven]  the recomp's source (I:/github/BlackOps2 Engine/src, Game/*/src), function label as printed in its "// ===== ADDR:"
//                banners: Demonware-adjacent code is unproven until the owner plays a full match in the recomp. The label is not an
//                address of an image the port reads.
//   [R]          the port's own t6mp transcription comments
//   [recomp-unproven] only in the recomp's sources (I:/github/BlackOps2/Engine/src): a guide, not proof
//   [I]          inferred
//   NOT RETAIL   a deliberate substitution (always marked)
// An address with "t6mp" in front comes from the Steam t6mp.exe's data tables; a bare address is a recomp label; the port's older t6mp
// addresses refer to the reference image (they differ), the PartyData / PartyMember
// offsets below +0x9590 are the same in both (Party.Globals.cs), above it the port's t6mp offsets are used.
//
// Packets are text commands ("<partyId><name> <args>", tokenised on spaces like Cmd_Argv) with an optional binary payload after the
// terminating NUL (see PartyWire.cs). [t6mp-data] the handler names and their functions (host table t6mp.exe 00b32b80, client table 00b2df10; below).
// ============================================================================

/// <summary>One of the six party-state segments a client holds (PartyStatePacket_s: sequence, total size, offset, size).</summary>
internal struct PartyStateSegment
{
    public int Sequence, TotalSize, Offset, Size;
    public bool Valid;
}

/// <summary>Per party (g_lobbyData / g_partyData) packet state that has no PartyData offset in the port (NOT RETAIL storage).</summary>
internal sealed class PartySide
{
    /// <summary>PartyData_s.stateMsgBuf (0x1c20) and the partyStatePackets.</summary>
    public readonly byte[] StateBuf = new byte[0x1c20];
    public readonly PartyStateSegment[] Segments = new PartyStateSegment[6];
    /// <summary>PartyData_s.lastPartyStateTime: the partyStateChangeTime of the last complete state (acked as "psack").</summary>
    public int LastPartyStateTime;
    public int HostTimeouts;

    /// <summary>The potential host (PartyHostDetails): a joinParty / memberJoin is in flight to it.</summary>
    public byte[]? PotentialAdr;
    /// <summary>0 idle, 1 joinParty sent (waiting for partyaccept), 2 memberJoin sent (waiting for the first state).</summary>
    public int JoinPhase;
    public uint PotentialChallenge;
    public int JoinStartedAt, JoinSentAt;
    /// <summary>Retail wire: the joinParty bytes were logged for the current host (once per join).</summary>
    public bool JoinHexLogged;
    /// <summary>Retail wire: the last parsed party state header, the states counted, and the digest of the last logged one (Party.RetailLobby.cs).</summary>
    public T6RetailPartyStateHeader? RetailHeader;
    public int RetailStates;
    public string? RetailStateDigest;
    /// <summary>The prepared local member (0x148 bytes) a join sends; null: built from the Live user.</summary>
    public byte[]? JoinMember;
    public int JoinController;

    /// <summary>The reason text of the last partyJoinFailed received (the key, e.g. "netcode"), and its display text.</summary>
    public string? JoinFailure, JoinFailureText;
    /// <summary>The text of the last disconnect from the host (kicked / endparty / time-out).</summary>
    public string? DisconnectText;
    public bool ChallengeAcked;
    public bool RejoinRequested;
    /// <summary>The client is leaving because the host ended / kicked it: no "dis" goes back.</summary>
    public bool SuppressDis;
    /// <summary>Every packet name handled (tests, diagnostics): "name" for a handled packet.</summary>
    public readonly List<string> Log = new();
}

/// <summary>The party packet state of one <see cref="LuiCodEngine"/> (NOT RETAIL storage).</summary>
internal sealed class PartyNetState
{
    public T6PartyDatagram? Datagram;
    public IT6OnlineChannel? BoundChannel;
    public readonly Dictionary<uint, PartySide> Sides = new();
    /// <summary>NOT RETAIL: a virtual clock for tests (milliseconds); null uses Sys_Milliseconds.</summary>
    public Func<int>? Clock;
    /// <summary>NOT RETAIL: how a client leaves a party after a kick / end / time-out (default Party_StopParty).</summary>
    public Action<uint, bool>? StopParty;
    /// <summary>NOT RETAIL: tests record PartyClient_DisconnectFromHost's LUI / command effects (kind: open_popup, close_popup, close_all_popups, partyend_reason, command, awake, set_menu; argument) instead of running them.</summary>
    public Action<string, string>? DisconnectEffect;
    /// <summary>NOT RETAIL: the error popup (default Live_DelayedComError).</summary>
    public Action<string>? ErrorSink;
    /// <summary>NOT RETAIL: removes a refused / kicked user from the engine session of the party (default: IT6Online.KickMember).</summary>
    public Func<uint, OnlineUserId, bool>? EngineKick;
    /// <summary>The connections to close once their last datagrams had time to arrive: user -> due time.</summary>
    public readonly Dictionary<OnlineUserId, int> PendingClose = new();
    /// <summary>The msg_NetFieldChecksum a joinParty carries. NOT RETAIL value: the port's snapshot codec has no netfield CRC, both ends send 0.</summary>
    public int NetFieldChecksum;
    /// <summary>Heartbeat / state resend interval and the join resend interval (ms).</summary>
    public int HeartbeatMs = 500, JoinResendMs = 1000, CloseGraceMs = 300;
    /// <summary>Datagrams of an unknown name / party (diagnostics).</summary>
    public int Unhandled;
    /// <summary>Tests: the netcode a joinParty carries instead of 0x82b.</summary>
    public int? NetcodeOverride;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the party packet state.</summary>
    public readonly PartyNetState partyNet_notRetail = new();
}

internal delegate void PartyPacketHandler(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv);

internal static partial class LuiCodParty
{
    /// <summary>[recomp-unproven] PartyHost_AttemptJoinParty 00505ec0: the netcode both ends must have.</summary>
    public const int PartyNetcode = 0x82b;

    static PartyNetState PN => E.partyNet_notRetail;

    static int PNow() => PN.Clock?.Invoke() ?? Now();

    static PartySide Side(uint party)
    {
        var sides = PN.Sides;
        if (!sides.TryGetValue(party, out var side))
            sides[party] = side = new PartySide();
        return side;
    }

    static void PartyNet_Log(string text) => LuiCodSeam.Print("T6 party: " + text + "\n");

    // ---- test seams (T6ContentTests party-protocol) -------------------------------------------------------------------

    internal static PartySide PartyNet_Side(uint party) => Side(party);

    /// <summary>The host frame's packet work (TimeoutMembers 005022a0 and SendHeartbeats 005042c0) without the rest of PartyHost_Frame.</summary>
    internal static void PartyNet_HostFrame(uint party, int controller)
    {
        PartyHost_TimeoutMembersPackets(party, controller);
        PartyHost_SendHeartbeatsPackets(party);
    }

    /// <summary>
    /// Maps only the party blocks the packet handlers touch (g_lobbyData / g_partyData with their sessions) and runs Party_Init's statements
    /// for them, for a VM that has not run the whole boot (the protocol test needs no install, no tasks, no LUI).
    /// </summary>
    internal static void PartyNet_MapGlobalsForTests(HksMemory mem)
    {
        if (mem.IsMapped(PartyBlockStart, 4))
            return;
        mem.Map(PartyBlockStart, PartyBlockEnd - PartyBlockStart, "t6mp .bss 012a7000 g_lobbyData / g_partyData / s_migrate*");
        mem.Map(SessionBlockStart, SessionBlockEnd - SessionBlockStart, "t6mp .bss 02f5a460 sessions / presence");
        mem.Map(g_natType, 4, "t6mp .data 01046918 g_natType");      // O5: read by the join paths (dwGetNATType_desc)
        Party_Init_State();     // the caller has entered the VM of <mem>
    }

    // ---- table of handlers --------------------------------------------------------------------------------------------

    // [t6mp-data] the client table at t6mp.exe 00b2df10: 24 records {name, function, flag}. Every name below is in it, in this order, with the
// function address shown. t6mp also has partyprivacy (005620f0), getinfo (00566820), profiles (005666d0) and profileack (00561f00), which
// this port does not handle (unverifiable: the bodies are encrypted; no recomp banner checked): such a packet is ignored.
    static readonly Dictionary<string, PartyPacketHandler> s_clientHandlers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ph"] = PartyClient_HandleHeartbeat,                       // t6mp 005618e0
        ["newlobby"] = PartyClient_HandleNewLobby,                  // t6mp 00569990
        ["rejoin"] = PartyClient_HandleReconnect,                   // t6mp 00561980
        ["localJoinFailed"] = PartyClient_HandleLocalJoinFailed,    // t6mp 00564fc0
        ["voicefail"] = (_, _, _, _, _) => { },                     // t6mp 00561b00: voice is a no-op in the port
        ["endparty"] = PartyClient_HandleEndParty,                  // t6mp 00569ce0
        ["kicked"] = PartyClient_HandleKicked,                      // t6mp 00568f40
        ["endpartykeeptogether"] = PartyClient_HandleEndPartyKeepPartyTogether, // t6mp 00569dd0
        ["leaderleft"] = PartyClient_LeaderLeftMsg,                 // t6mp 005690d0
        ["pseg"] = PartyClient_HandlePartyStateMsg,                 // t6mp 0056a1d0
        ["go"] = PartyClient_HandleGoMsg,                           // t6mp 0056a4e0 (O7)
        ["pawake"] = PartyClient_PartyAwakeMsg,                     // t6mp 00569020
        ["playdemo"] = (_, _, _, _, _) => { },                      // t6mp 0056aa20 theater: not in scope
        ["stopdemo"] = (_, _, _, _, _) => { },                      // t6mp 00561c80
        ["demoh"] = (_, _, _, _, _) => { },                         // t6mp 00561dc0
        ["leaguestatsreq"] = (_, _, _, _, _) => { },                // t6mp 00561f80 league play: not in scope
        ["leagueoutcomes"] = (_, _, _, _, _) => { },                // t6mp 00561fe0
        ["badleague"] = (_, _, _, _, _) => { },                     // t6mp 00568e50
        ["embleminvalidate"] = (_, _, _, _, _) => { },              // t6mp 00561b50
        ["challengeack"] = PartyClient_HandleChallengeAck,          // t6mp 00562210
    };

    // [t6mp-data] the host table at t6mp.exe 00b32b80: 19 records, every name below except "serverchallenge" is in it, in this order, with the
// function address shown. t6mp's table has no "serverchallenge" record (its client sends "%iserverchallenge %u", string at 00b2eac8): the
// recomp's PartyHost_HandleChallenge label is kept [recomp-unproven], where t6mp handles that packet is unverifiable.
    static readonly Dictionary<string, PartyPacketHandler> s_hostHandlers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pha"] = PartyHost_HandleHeartbeatAck,                     // t6mp 005747a0
        ["psack"] = PartyHost_HandleClientPartyStateAck,            // t6mp 00571ce0
        ["joinParty"] = PartyHost_HandleJoinPartyRequest,           // t6mp 00574c70
        ["memberJoin"] = PartyHost_HandleClientHandshake,           // t6mp 00574f60
        ["localJoin"] = PartyHost_HandleLocalJoin,                  // t6mp 005753b0
        ["member"] = PartyHost_HandleMemberMsg,                     // t6mp 0056ea20
        ["echoreq"] = PartyHost_HandleEchoRequest,                  // t6mp 0056e670
        ["finishedloadingdemo"] = (_, _, _, _, _) => { },           // t6mp 00573a50
        ["dis"] = PartyHost_HandleClientDisconnect,                 // t6mp 00571ef0
        ["leaderdis"] = PartyHost_HandleClientLeaderDisconnect,     // t6mp 00572040
        ["ihear"] = (_, _, _, _, _) => { },                         // t6mp 0056ecd0: voice is a no-op in the port
        ["canthear"] = (_, _, _, _, _) => { },                      // t6mp 0056edb0
        ["profile"] = PartyHost_HandleProfileMsg,                   // t6mp 0056f020
        ["profilesack"] = PartyHost_HandleProfilesAckMsg,           // t6mp 0056f130
        ["pgs"] = PartyHost_HandleProposedGamestate,                // t6mp 0056f300
        ["pkick"] = PartyHost_HandleProposedKick,                   // t6mp 0056f360
        ["leaguestats"] = (_, _, _, _, _) => { },                   // t6mp 0056f3c0
        ["leagueoutcomesack"] = (_, _, _, _, _) => { },             // t6mp 0056f510
        ["emblemupdate"] = (_, _, _, _, _) => { },                  // t6mp 0056f610
        ["serverchallenge"] = PartyHost_HandleChallenge,            // recomp-unproven 005088f0 (not in the t6mp table)
    };

    // ---- the transport hookup -----------------------------------------------------------------------------------------

    /// <summary>The datagram transport on the engine net layer's party channel; null without one (LAN / offline: nothing is sent).</summary>
    internal static T6PartyDatagram? PartyNet_Datagram()
    {
        var pn = PN;
        var layer = E.DwNet as EngineDwNetLayer;
        var channel = layer?.PartyChannel;
        if (channel == null)
        {
            if (pn.Datagram != null)
            {
                pn.Datagram.Dispose();
                pn.Datagram = null;
                pn.BoundChannel = null;
            }
            return null;
        }
        if (pn.Datagram == null || !ReferenceEquals(pn.BoundChannel, channel))
        {
            pn.Datagram?.Dispose();
            pn.Datagram = new T6PartyDatagram(layer!.Online, channel);
            pn.Datagram.Log = PartyNet_Log;
            pn.BoundChannel = channel;
        }
        return pn.Datagram;
    }

    /// <summary>
    /// Receives and dispatches the party datagrams (once per frame; Party_RunFrame calls it for the game lobby, the frame the test
    /// harness drives directly). Also closes the connections of refused / kicked users once their last datagrams had time to arrive.
    /// </summary>
    public static void PartyNet_Pump()
    {
        var datagram = PartyNet_Datagram();
        if (datagram == null)
            return;
        foreach (var user in datagram.Pump(PartyNet_OnDatagram))
            PartyNet_PeerUnreachable(datagram, user);
        var pn = PN;
        if (pn.PendingClose.Count > 0)
        {
            int now = PNow();
            foreach (var (user, due) in pn.PendingClose.ToArray())
            {
                if (now - due < 0)
                    continue;
                pn.PendingClose.Remove(user);
                datagram.CloseUser(user, 0, "party");
            }
        }
    }

    static void PartyNet_OnDatagram(byte[] from, OnlineUserId user, byte[] packet)
    {
        _ = user;
        var msg = T6PartyMsg.ForRead(packet);
        string text = Encoding.Latin1.GetString(msg.ReadString(1024));
        // Retail wire: a NET_OutOfBandPrint packet has no NUL, so the command read ends at the packet end and retail's msg->overflowed is set (CL_ConnectionlessPacket
        // goes on with the tokenised text). Ferrite packets always carry the NUL, an overflow there is a short packet.
        if (msg.IsRetail)
            msg.ClearOverflow();
        if (msg.Overflowed || text.Length == 0)
            return;
        string[] argv = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (argv.Length == 0)
            return;
        if (!argv[0].TrimStart((char)48, (char)49).StartsWith("ph", StringComparison.Ordinal))
            PartyNet_Log($"received '{argv[0]}' from {user.Platform}:{user.Text}");
        // t6mp 0050e5c0 PartyProber_HandlePacket (echoreply): the prober before the parties.
        if (PartyProber_HandlePacket_desc(argv[0], 0, from, argv, msg))
            return;
        // CL_ConnectionlessPacket (source_part28 of the recomp [recomp-unproven]): the game lobby, then the party.
        foreach (uint party in new[] { g_lobbyData, g_partyData })
        {
            if (Party_HandlePacket(party, argv[0], 0, from, msg, argv))
                return;
        }
        ++PN.Unhandled;
    }

    // A send to a peer the transport could not connect to: retail's WSAEHOSTUNREACH arms (SendPartyStateToPlayer 005036f0 removes the
    // member; SendHeartbeatAck 004f5140 times the host out) [recomp-unproven].
    static void PartyNet_PeerUnreachable(T6PartyDatagram datagram, OnlineUserId user)
    {
        byte[] adr = datagram.AddressOf(user);
        foreach (uint party in new[] { g_lobbyData, g_partyData })
        {
            if (M.I32(party + 0x9590) != 1)
                continue;
            if (M.I32(party + 0x9584) != 0)
            {
                int slot = PartyNet_FindMember(party, adr);
                if (slot >= 0)
                {
                    PartyNet_Log($"got no route to party client {slot}");
                    PartyHost_RemovePlayer(party, slot, false, "");
                }
            }
            else if (Party_PacketIsFromHost(party, adr))
            {
                PartyClient_HostTimedOut(party, 0, null);
            }
        }
    }

    // ---- dispatch -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// [recomp-unproven] 004f7300 Party_HandlePacket(party, c, controller, from, msg): c[0] - '0' == 2 needs a running server or an active party we
    /// are in; otherwise it must equal the party id. The client table first, then PartyHost_HandlePacket, then the migration table
    /// (not ported: migration is disabled, plan O8).
    /// </summary>
    public static bool Party_HandlePacket(uint party, string c, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        if (c.Length < 2)
            return false;
        int digit = c[0] - '0';
        if (digit == 2)
        {
            if (!(DvarBoolOr("sv_running", false) || (M.I32(party + 0x9590) == 1 && M.I32(party + 0x958c) != 0)))
                return false;
        }
        else if (digit != PartyId(party))
        {
            return false;
        }
        string name = c[1..];
        if (name.Equals("partyaccept", StringComparison.OrdinalIgnoreCase) || name.Equals("partyJoinFailed", StringComparison.OrdinalIgnoreCase))
        {
            PartyClient_HandleJoinReply(party, controller, from, msg, argv, name);
            return true;
        }
        if (s_clientHandlers.TryGetValue(name, out var handler))
        {
            handler(party, controller, from, msg, argv);
            Side(party).Log.Add(name);
            return true;
        }
        if (PartyHost_HandlePacket(party, name, controller, from, msg, argv))
            return true;
        return false;
    }

    /// <summary>[recomp-unproven] 00508a90 PartyHost_HandlePacket: the host table by name, case-insensitive.</summary>
    public static bool PartyHost_HandlePacket(uint party, string name, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        if (!s_hostHandlers.TryGetValue(name, out var handler))
            return false;
        handler(party, controller, from, msg, argv);
        Side(party).Log.Add(name);
        return true;
    }

    /// <summary>[recomp-unproven] 004db740 Party_PacketIsFromHost: in party and the packet's address equals currentHost.addr (+0x9430).</summary>
    public static bool Party_PacketIsFromHost(uint party, ReadOnlySpan<byte> from)
    {
        if (M.I32(party + 0x958c) == 0)
            return false;
        return T6PartyDatagram.SameAddress(M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize), from);
    }

    /// <summary>[recomp-unproven] 004ee640 Party_PacketIsFromPotentialHost: joining another party and the address is the potential host's.</summary>
    static bool Party_PacketIsFromPotentialHost(uint party, ReadOnlySpan<byte> from)
    {
        var side = Side(party);
        return M.I32(party + 0x9588) != 0 && side.PotentialAdr != null && T6PartyDatagram.SameAddress(side.PotentialAdr, from);
    }

    /// <summary>
    /// [recomp-unproven] 004f0b60 Party_NetAdrToPlatformNetAdr: the netadr_t is copied; an NA_IP address also gets its common address (the XNADDR,
    /// 0x25 bytes) from dwNetadrToCommonAddr 00533f20 -- here O1's serialised common address of the user (NOT RETAIL), 0x24 bytes
    /// and a zero byte. False (retail "Unable to get XNADDR") for an address the transport does not know.
    /// </summary>
    public static bool Party_NetAdrToPlatformNetAdr(ReadOnlySpan<byte> netadr, Span<byte> platformAdr)
    {
        platformAdr.Clear();
        netadr[..T6PartyDatagram.NetadrSize].CopyTo(platformAdr);
        if (BitConverter.ToInt32(netadr.Slice(8, 4)) != T6PartyDatagram.NetadrTypeIp)
            return true;
        var datagram = PN.Datagram;
        if (datagram == null || !datagram.TryUserOf(netadr, out var user))
            return false;
        var common = EngineDwNetLayer.SerializeCommonAddress(user);
        if (common == null)
            return false;
        common.CopyTo(platformAdr[T6PartyDatagram.NetadrSize..]);
        return true;
    }

    // ---- shared helpers -----------------------------------------------------------------------------------------------

    /// <summary>NET_OutOfBandPrint / NET_OutOfBandData: "&lt;partyId&gt;&lt;text&gt;" then the payload; <paramref name="times"/> repeats (retail sends the accept and the kick twice).</summary>
    static bool PartyNet_Send(uint party, ReadOnlySpan<byte> adr, string text, ReadOnlySpan<byte> payload = default, int times = 1)
    {
        var datagram = PartyNet_Datagram();
        if (datagram == null)
            return false;
        var msg = new T6PartyMsg(payload.Length + text.Length + 16);
        msg.WriteString(PartyId(party).ToString() + text);
        if (!payload.IsEmpty)
            msg.WriteBytes(payload);
        // Retail wire (T6RetailWire.Enabled): FF FF FF FF + text; a text-only packet is NET_OutOfBandPrint (no NUL), a packet with a payload (and "pha", sent with
        // NET_OutOfBandData 004f5140) is NET_OutOfBandData (the MSG_WriteString NUL is on the wire). [recomp PacketRouter.cpp:73-96]
        byte[] framed = T6RetailWire.Enabled
            ? (payload.IsEmpty && !text.StartsWith("pha", StringComparison.Ordinal)
                ? T6PartyRetail.FramePrint(PartyId(party).ToString() + text)
                : T6PartyRetail.FrameOob(msg.Bytes))
            : msg.Bytes.ToArray();
        bool ok = true;
        for (int i = 0; i < times; ++i)
            ok &= datagram.Send(adr, framed);
        return ok;
    }

    static bool PartyNet_SendMsg(uint party, ReadOnlySpan<byte> adr, string text, T6PartyMsg payload) => PartyNet_Send(party, adr, text, payload.Bytes);

    static byte[] PartyNet_MemberAddress(uint party, int slot) => M.Bytes(Member(party, slot) + 0x9c, T6PartyDatagram.NetadrSize).ToArray();

    /// <summary>[R] Party_FindMember(party, platformNetAdr) (004f0be0 / 004f0c70): the first member with status >= 2 at that address.</summary>
    static int PartyNet_FindMember(uint party, ReadOnlySpan<byte> adr)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2 && T6PartyDatagram.SameAddress(M.Bytes(member + 0x9c, T6PartyDatagram.NetadrSize), adr))
                return i;
        }
        return -1;
    }

    static ulong MemberXuid(uint member) => M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;

    static void SetMemberXuid(uint member, ulong xuid)
    {
        M.W32(member + 0x38, (uint)xuid);
        M.W32(member + 0x3c, (uint)(xuid >> 32));
    }

    static ulong? PartyNet_SenderXuid(ReadOnlySpan<byte> from)
    {
        var datagram = PN.Datagram;
        return datagram != null && datagram.TryUserOf(from, out var user) ? T6PartyDatagram.XuidOf(user) : null;
    }

    static string PartyNet_Arg(string[] argv, int i) => i < argv.Length ? argv[i] : "";

    static int PartyNet_Atoi(string text)
    {
        int i = 0, sign = 1;
        while (i < text.Length && text[i] == ' ')
            ++i;
        if (i < text.Length && (text[i] == '-' || text[i] == '+'))
            sign = text[i++] == '-' ? -1 : 1;
        long v = 0;
        for (; i < text.Length && text[i] is >= '0' and <= '9'; ++i)
            v = Math.Min(int.MaxValue, v * 10 + (text[i] - '0'));
        return (int)(sign * v);
    }

    static uint PartyNet_ParseHex(string text) => uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out uint v) ? v : 0;

    /// <summary>[t6mp-data] the reason -> display text table at t6mp.exe 00c888e8 (17 {key, text} records, identical to this switch). Unlisted reasons: the generic text.</summary>
    internal static string PartyNet_JoinFailureText(string reason) => reason switch
    {
        "noclan" => "@XBOXLIVE_NOCLAN",
        "netcode" => "@XBOXLIVE_WRONGNETCODE",
        "netchecksum" => "@XBOXLIVE_WRONGNETCHECKSUM",
        "nothosting" => "@EXE_PARTYNOTHOSTING",
        "gameending" => "@EXE_GAMEISENDING",
        "inprogress" => "@XBOXLIVE_CANTJOINSESSIONGAMERUNNING",
        "oldplaylist" => "@XBOXLIVE_PLAYLISTISOLD",
        "newplaylist" => "@XBOXLIVE_PLAYLISTISNEW",
        "full" or "anonfull" or "unbalanced" => "@EXE_SERVERISFULL",
        "nofunds" => "@MENU_WAGER_NO_FUNDS",
        "password" => "@GAME_INVALIDPASSWORD",
        "banned" => "@EXE_BANNED",
        "creating" or "playlistid" or "changelist" => "@EXE_PARTYNOTHOSTING",
        _ => "@XBOXLIVE_CANTJOINSESSION",   // [R] 00477b10's generic text for an unlisted reason
    };

    /// <summary>NOT RETAIL: the user leaves the engine session of the party and the connection closes after a grace period.</summary>
    static void PartyNet_RemovePeer(uint party, ReadOnlySpan<byte> adr)
    {
        var datagram = PN.Datagram;
        if (datagram == null || !datagram.TryUserOf(adr, out var user))
            return;
        PartyNet_EngineKick(party, user);
        PN.PendingClose[user] = PNow() + PN.CloseGraceMs;
    }

    static void PartyNet_EngineKick(uint party, OnlineUserId user)
    {
        var pn = PN;
        if (pn.EngineKick != null)
        {
            pn.EngineKick(party, user);
            return;
        }
        var sessions = PE.Sessions;
        var session = sessions?.Get(party == g_lobbyData ? OnlineSessionKind.Match : OnlineSessionKind.Party);
        if (sessions == null || session is not { IsCreated: true })
            return;
        sessions.Online.KickMember(session.Id, user);
    }

    static void PartyNet_ShowError(string text)
    {
        if (E.partyMatch_notRetail.SuppressJoinErrors)
        {
            // O6: a refusal while the prober looks for a lobby is not a popup: the prober blacklists the host and tries the next one.
            PartyNet_Log("join refused during matchmaking: " + text);
            return;
        }
        var sink = PN.ErrorSink;
        if (sink != null)
            sink(text);
        else
            Live_DelayedComError(Encoding.Latin1.GetBytes(text));
    }

    static void PartyNet_StopParty(uint party)
    {
        var stop = PN.StopParty;
        if (stop != null)
            stop(party, false);
        else
            Party_StopParty(party, false);
    }

    /// <summary>[recomp-unproven] 004fe290 PartyHost_BuildRandomChallengeId: a non-zero random id.</summary>
    static uint PartyNet_RandomChallenge()
    {
        uint v;
        do
            v = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
        while (v == 0);
        return v;
    }
}
