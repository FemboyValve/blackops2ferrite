using System.Text;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// Group matchmaking (retail wire, T6RetailWire.Enabled): a private party (leader + remote members) searches for a public match together and moves into it as a group.
//
// Retail flow (the dump of the decrypted t6mp, functions named by their recomp / Ferrite names; recomp = I:/github/BlackOps2, which carries only the reconstruction's
// "not transcribed" stubs for the leader's side: Game/Client/src/PC/cl_party_pc/cl_party_matchmaking.cpp:476-484, 505-522 and the dedicated build's copies of the packet handlers
// in Engine/src/CIL_library/source_part92.cpp:807-846 / 990-1196 and Engine/src/Network/partyprober.cpp:94-155):
//
//   LEADER (prober partyToNotify = &g_partyData, mode 1 PROBER_SEARCH)
//     1 WAITING_FOR_HOSTS .. 3 QOS_COMPLETE .. 4 ASSOCIATING   as a solo search (0057b300 cases 1 .. 4)
//     5 HANDSHAKING   005797e0 "2joinParty" with the party's subparties and EVERY member's xuid (PartyRetail_JoinRequestArgs), resent every 100 ms for 1000 ms
//     13 HOST_ACCEPT  "partyaccept" (0057a240): SetAcceptInfo(005789c0: partyId, hostChallenge, hostNum, clientWaitStart = now, agree / disagree times cleared).
//                     0057b300 case 13 -> 00579fd0 (every 100 ms): per non-local member with status 3 (005b3b30 / 0055eeb0 is the loopback test) the agree / disagree times of
//                     members at one address are merged (0055ffb0); no answer yet -> 00579c20 sends the member "2masterreq" (info, flags, slots, challenge, hostNum, partyId, go = 0);
//                     a disagreeing member -> 6 HOST_FAILED ("disagreement", the next host); every member agreed -> 14 CLIENTS_AGREE ("agreement"), 00579f50 = a go masterreq to each
//                     member; 5 s without agreement -> 6 ("clients_timeout")
//     14 CLIENTS_AGREE 0057b300 case 14: 00579f50 twice more (three go messages in all), then 15 ALL_IN ("go"; mode 4 NEWLOBBY: idle)
//     15 ALL_IN       verdict 3 of 005afb00 -> 0056acc0: 0057af10 builds the accepted host from hosts[hostIndex], Party_JoinNewLobby 00569830: Session_StartClient, the private party
//                     (partyToNotify) is put to sleep, PartyClient_JoinParty 00565210 = "memberJoin <challenge>" to the host
//   MEMBER (private party client; its prober is idle, mode 5 PROBER_CLIENT after the first masterreq)
//     "masterreq" 0057a6a0: a new master address is taken; outside the client states 0 / 9..12 ignored; the host's info / flags / slots / challenge / hostNum are stored in echoHost.
//                     New session info: idle, then 5796c0 PartyProber_Connect(echoHost.info): 9 CLIENT_ASSOCIATING ("client_connected") or 12 ("client_failed"). A go message needs
//                     state 11: hosts[0] = echoHost, hostChallenge, hostNum, partyId; 14 CLIENTS_AGREE ("go"). Every masterreq is answered "2masterreply" (info, the state).
//     9 / 10 / 11     0057b300 cases 9 / 10: echoreq every 100 ms for 1000 ms until "echoreply" (Party.Frame.cs), 11 CLIENT_CONNECTED = "I agree" (reply state 11), 12 = "disagree"
//     14 -> 15        0057b300 case 14 (mode 5): 15 ALL_IN ("client_agree"); the same verdict joins the lobby with the host's challenge.
//   The leader's "masterreply" (0057aaf0): HOST_ACCEPT only; the sender must be a member of partyToNotify (Party_FindMember); the info must equal hosts[hostIndex].info
//     ("stale session info"); reply state 11 -> clientAgreeTime[slot] = now ("Client %d agrees!"), 12 -> clientDisagreeTime[slot] ("Client %d disagrees :(").
//
// Prober memory used (offsets of the retail struct, recomp Engine/Checks/pdb_layout_checks.cpp:21372-21382): host i at i * 0x98 {flags +0, info +4 (0x3d), occupiedPublicSlots +0x58,
// numPublicSlots +0x60}, state 0x1db8, mode 0x1db4, controller 0x1dbc, partyId 0x1dc0, partyToNotify 0x1dc4, masterAddr 0x1ddc, echoChallenge 0x1df0, echoHost 0x1df8
// (flags, info 0x1dfc, slots 0x1e50 / 0x1e58), echoHostNum 0x1e90, clientDisagreeTime 0x1e94, clientAgreeTime 0x1edc, clientPacketTime 0x1f24, clientWaitStart 0x1f28, hostIndex 0x1f2c,
// hostAddr 0x1f30, hostChallenge 0x1f44, hostNum 0x1f48, packetStart / Recv / SendTime 0x1f50 / 0x1f54 / 0x1f58.
//
// NOT RETAIL (each marked where it happens):
//   - the session info (0x3d bytes: XNKID 8, XNADDR 0x25, key 16) is OUR packing of the engine session and its game host (PartyGroup_PackSessionInfo), so it only interoperates
//     between Ferrite clients of the same plugin (a retail leader's info names a Demonware session, which the plugin cannot join);
//   - PartyProber_Connect (dwRegisterSecIDAndKey) of a following member joins the lobby's engine session first (the platform lets session members connect), then the party channel
//     connection to its game host is the association;
//   - the watchdog: a following member whose leader goes silent leaves the engine session after party_connectTimeout-sized waits (retail waits forever in state 0xb).
//   - the dump's side effects of a partyaccept on two unnamed globals (02e29dc0 = 2, 02e29da4 = now) are not ported.
// Not ported: the newlobby host arm (a leader that hosts its own lobby after a miss still tells its members through the engine-session "newlobby" stand-in, Party.Frame.cs
// PartyProber_NotifyMembers_desc; retail sends the same masterreq with prober mode 4); a retail leader's real XSESSION_INFO.
// ============================================================================

/// <summary>The leader's group search handshake (the prober's host i was chosen and the prober's own joinParty is outstanding).</summary>
internal sealed class PartyGroupMove
{
    public OnlineSessionId Session;
    public OnlineUserId HostUser;
    public int HostIndex;
}

/// <summary>A private party member following its leader into a lobby (the prober's client states).</summary>
internal sealed class PartyMemberFollow
{
    public OnlineSessionId Session;
    public OnlineUserId HostUser;
    public int StartedAt;
    public int LastMasterAt;
    public T6OnlineOp<T6OnlineSession>? JoinOp;
    public bool Joined;
    public int Retries;
    public int RetryAt;
}

internal static partial class LuiCodParty
{
    const uint ProberMasterAddr = 0x1ddc, ProberEchoHost = 0x1df8, ProberEchoHostInfo = 0x1dfc, ProberEchoHostNum = 0x1e90, ProberClientDisagreeTime = 0x1e94, ProberClientAgreeTime = 0x1edc,
        ProberClientPacketTime = 0x1f24, ProberClientWaitStart = 0x1f28, ProberHostIndex = 0x1f2c, ProberHostChallenge = 0x1f44, ProberHostNum = 0x1f48;
    const int ProberHostStride = 0x98, SessionInfoSize = 0x3d;

    static void GroupLog(string text) => LuiCodSeam.Print("T6 group: " + text + "\n");

    // ---------------------------------------------------------------------------------------------------------------
    // The session info (NOT RETAIL packing, see the header): XNKID = a hash of the session id, hostAddress = the game host's serialised common address (0x24 bytes + 0), key = the
    // session id's platform and bytes (length prefixed).
    // ---------------------------------------------------------------------------------------------------------------
    static byte[]? PartyGroup_PackSessionInfo(OnlineSessionId session, OnlineUserId hostUser)
    {
        var common = EngineDwNetLayer.SerializeCommonAddress(hostUser);
        string platform = session.Platform;
        var id = session.GetBytes();
        if (common == null || platform.Length == 0 || id.Length == 0 || 2 + platform.Length + id.Length > 16)
            return null;
        var info = new byte[SessionInfoSize];
        ulong hash = 0xcbf29ce484222325UL;
        foreach (byte b in Encoding.ASCII.GetBytes(platform + ":"))
            hash = (hash ^ b) * 0x100000001b3UL;
        foreach (byte b in id)
            hash = (hash ^ b) * 0x100000001b3UL;
        BitConverter.TryWriteBytes(info.AsSpan(0, 8), hash);
        common.CopyTo(info.AsSpan(8));
        int at = 8 + 0x25;
        info[at++] = (byte)platform.Length;
        Encoding.ASCII.GetBytes(platform, info.AsSpan(at));
        at += platform.Length;
        info[at++] = (byte)id.Length;
        id.CopyTo(info.AsSpan(at));
        return info;
    }

    static bool PartyGroup_UnpackSessionInfo(ReadOnlySpan<byte> info, out OnlineSessionId session, out OnlineUserId hostUser)
    {
        session = default;
        hostUser = default;
        if (info.Length < SessionInfoSize || !EngineDwNetLayer.TryParseCommonAddress(info.Slice(8, EngineDwNetLayer.CommonAddressSize), out hostUser))
            return false;
        int at = 8 + 0x25;
        int platformLength = info[at++];
        if (platformLength == 0 || at + platformLength + 1 > SessionInfoSize)
            return false;
        string platform = Encoding.ASCII.GetString(info.Slice(at, platformLength));
        at += platformLength;
        int idLength = info[at++];
        if (idLength == 0 || at + idLength > SessionInfoSize)
            return false;
        session = new OnlineSessionId(platform, info.Slice(at, idLength));
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // LEADER
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The group condition of 005797e0: partyToNotify is a private party we host and are in, and it has members that are not local.</summary>
    static bool PartyGroup_IsGroupSearch()
    {
        uint notify = M.U32(s_partyProber + 0x1dc4);
        return T6RetailWire.Enabled && notify != 0 && M.I32(notify + 0x9584) != 0 && M.I32(notify + 0x958c) != 0 &&
               Party_CountMembersEvenIfInactive(notify) > Party_CountLocalMembers_desc(notify);
    }

    /// <summary>The association with the chosen host is complete: the prober's own handshake (STATE_ASSOCIATING -> STATE_HANDSHAKING, 0057b300 case 4).</summary>
    static void PartyGroup_BeginHandshake(T6MatchSearch search, OnlineUserId hostUser, T6PartyDatagram datagram)
    {
        var pm = PM;
        uint prober = s_partyProber;
        var host = search.JoinedHost!;
        int index = search.HostIndex;
        var info = PartyGroup_PackSessionInfo(host.Id, hostUser);
        if (info == null || index < 0 || index >= 50)
        {
            GroupLog($"the host's session {host.Id} cannot be named to the party's members (session info packing); trying the next host");
            search.HostRefused("session info");
            ++pm.JoinsFailed;
            return;
        }
        // hosts[hostIndex] (PartyProber_AddHost / StoreQoSResult keep it in the retail prober; the port's host list is managed): the fields 00579c20 / 0057aaf0 / 0057af10 read.
        uint entry = prober + (uint)(index * ProberHostStride);
        M.W32(entry, search.Prober.Hosts[index].Flags);
        M.Write(entry + 4, info);
        M.W32(entry + 0x58, host.MemberCount);
        M.W32(entry + 0x60, host.MaxMembers);
        M.W32(prober + ProberHostIndex, index);
        M.Write(prober + ProberHostAddr, datagram.AddressOf(hostUser));
        pm.Group = new PartyGroupMove { Session = host.Id, HostUser = hostUser, HostIndex = index };
        pm.JoinedLobby = host.Id;
        pm.JoinedDedicated = PartyMatch_HostIsDedicated(search);
        pm.CurrentHostUser = hostUser;
        pm.HandshakeAt = PNow();
        PartyProber_SendJoinRequest_desc(prober);                  // 005797e0
        M.W32(prober + ProberPacketSendTime, Now());
        M.W32(prober + ProberPacketStartTime, Now());
        search.BeginHandshake();                                    // "connected": STATE_HANDSHAKING
        GroupLog($"group search: associated with host {host.Id} (game host {hostUser.Platform}:{hostUser.Text}, host {index}); the joinParty for {Party_CountMembersEvenIfInactive(M.U32(prober + 0x1dc4))} member(s) is out");
    }

    // dump 005797e0 (recomp cl_party_matchmaking.cpp:232-300, PartyRetail_JoinRequestArgs): the prober's joinParty to hostAddr.
    static bool PartyProber_SendJoinRequest_desc(uint prober)
    {
        int? checksum = T6PartyRetail.NetFieldChecksum;
        var datagram = PartyNet_Datagram();
        if (checksum == null || datagram == null)
        {
            PartyNet_Log("retail joinParty not sent: the netfield checksum source is not registered");
            return false;
        }
        var args = PartyRetail_JoinRequestArgs(PN.NetcodeOverride ?? PartyNetcode, checksum.Value);
        if (DvarFloatOr("partyprober_chanceToFailSend", 0f) > (float)Random.Shared.NextDouble())
        {
            LuiCodSeam.Print("Simulating handshake packet drop\n");
            return false;
        }
        byte[] bytes = T6RetailPartyPackets.BuildJoinParty(args);
        return datagram.Send(M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize), bytes);
    }

    // dump 0057b300 cases 5 / 0xd / 0xe of a group search (the search object keeps the managed hosts; the states are the retail numbers).
    static void PartyGroup_Frame(T6MatchSearch search)
    {
        uint prober = s_partyProber;
        switch (search.State)
        {
            case T6MatchSearch.StateHandshaking:
                if (Now() - M.I32(prober + ProberPacketStartTime) < 1000)
                {
                    if (Now() - M.I32(prober + ProberPacketSendTime) >= 100)
                    {
                        PartyProber_SendJoinRequest_desc(prober);
                        M.W32(prober + ProberPacketSendTime, Now());
                    }
                    return;
                }
                LuiCodSeam.Print("Have not heard from potential host, moving on\n");
                PartyMatch_RefuseHost(search, "handshake_timeout");
                return;
            case T6MatchSearch.StateHostAccept:
                if (M.I32(prober + 0x1db4) == 4 || Now() - M.I32(prober + ProberClientWaitStart) <= 5000)
                {
                    PartyGroup_CollectAgreement(search);
                    return;
                }
                LuiCodSeam.Print("Prober: HOST_ACCEPT -> HOST_FAILED. Reason: clients_timeout\n");
                PartyMatch_RefuseHost(search, "clients_timeout");
                return;
            case T6MatchSearch.StateClientsAgree:
                PartyGroup_NotifyMembers(prober);
                PartyGroup_NotifyMembers(prober);
                LuiCodSeam.Print("Prober: CLIENTS_AGREE -> ALL_IN. Reason: go\n");
                search.SetGroupState(T6MatchSearch.StateAllIn);
                return;
        }
    }

    // dump 00579fd0 (state 0xd): see the header. The per-member agree / disagree times live in the prober memory like retail's.
    static void PartyGroup_CollectAgreement(T6MatchSearch search)
    {
        uint prober = s_partyProber;
        uint notify = M.U32(prober + 0x1dc4);
        if (notify == 0)
        {
            LuiCodSeam.Print("We don't have a notification party, so we automatically agree\n");
            LuiCodSeam.Print("Prober: HOST_ACCEPT -> CLIENTS_AGREE. Reason: autoagree\n");
            search.SetGroupState(T6MatchSearch.StateClientsAgree);
            return;
        }
        if (Now() - M.I32(prober + ProberClientPacketTime) < 100)
            return;
        int disagreeing = 0, agreeing = 0, total = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            if (Party_MemberIsLocalInParty_desc(notify, i) || M.U8(Member(notify, i)) != 3)
                continue;
            for (int j = i + 1; j < 0x12; ++j)
            {
                if (!PartyGroup_SameAddress(notify, i, j) || M.U8(Member(notify, j)) != 3)
                    continue;
                // 0055ffb0: the two entries are one machine's players; their answers are merged (the later time wins).
                uint agreeI = ProberClientAgreeTime + (uint)i * 4, agreeJ = ProberClientAgreeTime + (uint)j * 4;
                int maxAgree = Math.Max(M.I32(prober + agreeI), M.I32(prober + agreeJ));
                M.W32(prober + agreeI, maxAgree);
                M.W32(prober + agreeJ, maxAgree);
                uint disI = ProberClientDisagreeTime + (uint)i * 4, disJ = ProberClientDisagreeTime + (uint)j * 4;
                int maxDisagree = Math.Max(M.I32(prober + disI), M.I32(prober + disJ));
                M.W32(prober + disI, maxDisagree);
                M.W32(prober + disJ, maxDisagree);
            }
            int agree = M.I32(prober + ProberClientAgreeTime + (uint)i * 4);
            int disagree = M.I32(prober + ProberClientDisagreeTime + (uint)i * 4);
            if (agree <= disagree)
            {
                if (agree >= disagree)
                    PartyGroup_SendMasterRequest(prober, notify, i);        // no answer yet: ask again
                else
                    ++disagreeing;
            }
            else
            {
                ++agreeing;
            }
            ++total;
        }
        if (disagreeing > 0)
        {
            LuiCodSeam.Print($"{disagreeing} clients disagree with our host choice, moving onto next host..\n");
            LuiCodSeam.Print("Prober: HOST_ACCEPT -> HOST_FAILED. Reason: disagreement\n");
            PartyMatch_RefuseHost(search, "disagreement");
            return;
        }
        if (total == agreeing)
        {
            LuiCodSeam.Print($"All {total} clients agree with out host choice.\n");
            LuiCodSeam.Print("Prober: HOST_ACCEPT -> CLIENTS_AGREE. Reason: agreement\n");
            search.SetGroupState(T6MatchSearch.StateClientsAgree);
            PartyGroup_NotifyMembers(prober);
            M.W32(prober + ProberClientWaitStart, Now());
        }
    }

    // dump 0055ffb0: two members of the party are at one address (a machine's second local player): equal types and, for an IP address, the same ip and port; loopback entries always.
    static bool PartyGroup_SameAddress(uint party, int a, int b)
    {
        var adrA = M.Bytes(Member(party, a) + 0x9c, T6PartyDatagram.NetadrSize);
        var adrB = M.Bytes(Member(party, b) + 0x9c, T6PartyDatagram.NetadrSize);
        int typeA = BitConverter.ToInt32(adrA.Slice(8, 4)), typeB = BitConverter.ToInt32(adrB.Slice(8, 4));
        if (typeA != typeB)
            return false;
        if (typeA == T6PartyDatagram.NetadrTypeLoopback)
            return true;
        return typeA == T6PartyDatagram.NetadrTypeIp && T6PartyDatagram.SameAddress(adrA, adrB);
    }

    // dump 00579f50: every member of partyToNotify that is not local (0055eeb0) and has status >= 3 gets the masterreq.
    static void PartyGroup_NotifyMembers(uint prober)
    {
        uint notify = M.U32(prober + 0x1dc4);
        if (notify == 0)
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            if (!Party_MemberIsLocalInParty_desc(notify, i) && M.U8(Member(notify, i)) >= 3)
                PartyGroup_SendMasterRequest(prober, notify, i);
        }
    }

    // dump 00579c20 PartyProber_SendMasterRequest: "%imasterreq" (2) + hosts[hostIndex].info (0x3d), flags, numPublicSlots (+0x60), occupiedPublicSlots (+0x58), hostChallenge,
    // hostNum (byte), partyId (byte), go (byte: 0 in state 0xd, else 1); NET_OutOfBandData to the member; clientPacketTime = now.
    static void PartyGroup_SendMasterRequest(uint prober, uint notify, int slot)
    {
        int index = M.I32(prober + ProberHostIndex);
        if ((uint)index >= 50)
            return;
        uint entry = prober + (uint)(index * ProberHostStride);
        var msg = new T6PartyMsg(512);
        msg.WriteString("2masterreq");
        msg.WriteBytes(M.Bytes(entry + 4, SessionInfoSize));
        msg.WriteLong(M.I32(entry));
        msg.WriteLong(M.I32(entry + 0x60));
        msg.WriteLong(M.I32(entry + 0x58));
        msg.WriteLong(M.I32(prober + ProberHostChallenge));
        msg.WriteByte(M.I32(prober + ProberHostNum));
        msg.WriteByte(M.I32(prober + 0x1dc0));
        bool go = M.I32(prober + 0x1db8) != 0xd;
        msg.WriteByte(go ? 1 : 0);
        var datagram = PartyNet_Datagram();
        if (DvarFloatOr("partyprober_chanceToFailSend", 0f) > (float)Random.Shared.NextDouble())
            LuiCodSeam.Print("Simulating master request packet drop\n");
        else if (datagram == null || !datagram.Send(PartyNet_MemberAddress(notify, slot), T6PartyRetail.FrameOob(msg.Bytes)))
            LuiCodSeam.Print($"PartyProber_SendMasterRequest could not reach client {slot}\n");
        else
            GroupLog($"masterreq (go {(go ? 1 : 0)}) to member {slot}");
        M.W32(prober + ProberClientPacketTime, Now());
    }

    // dump 0057a240 (recomp source_part92.cpp:1229-1258 PartyProber_HandlePartyAcceptFrom): only while a group search of ours is HANDSHAKING (the solo search's accept is the lobby's).
    static bool PartyProber_HandlePartyAccept_desc(uint prober, int digit, byte[] from, string[] argv)
    {
        var search = PM.Search;
        if (search == null || M.U32(prober + 0x1db8) != T6MatchSearch.StateHandshaking)
        {
            LuiCodSeam.Print("Got partyaccept message but we are not in HANDSHAKING state, ignoring...\n");
            return true;
        }
        if (!T6PartyDatagram.SameAddress(from, M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize)))
        {
            LuiCodSeam.Print("Got partyaccept message from someone other than our target host, ignoring...\n");
            return true;
        }
        int proberParty = M.I32(prober + 0x1dc0);
        if (proberParty == 2 || digit == 2 || proberParty == digit)
        {
            if (digit != proberParty)
                LuiCodSeam.Print($"Change partyId to {digit} (was {proberParty}) because that is what we got the partyaccept from\n");
        }
        else
        {
            LuiCodSeam.Print($"Got partyaccept from unexpected party id (expected {proberParty}, got {digit}), ignoring...\n");
            return true;
        }
        int hostNum = PartyNet_Atoi(PartyNet_Arg(argv, 2));
        uint challenge = PartyNet_ParseHex(PartyNet_Arg(argv, 1));
        PartyProber_SetAcceptInfo_desc(prober, digit, challenge, hostNum);
        LuiCodSeam.Print("Prober: HANDSHAKING -> HOST_ACCEPT. Reason: partyaccept\n");
        search.SetGroupState(T6MatchSearch.StateHostAccept);
        PartyMatch_MirrorProber(prober, search);
        return true;
    }

    // dump 005789c0 PartyProber_SetAcceptInfo(partyId, challenge, hostNum).
    static void PartyProber_SetAcceptInfo_desc(uint prober, int partyId, uint challenge, int hostNum)
    {
        M.W32(prober + 0x1dc0, partyId);
        M.W32(prober + ProberHostChallenge, challenge);
        M.W32(prober + ProberHostNum, hostNum);
        M.W32(prober + ProberClientWaitStart, Now());
        M.W32(prober + ProberClientPacketTime, 0);
        MemZero(prober + ProberClientAgreeTime, 0x48);
        MemZero(prober + ProberClientDisagreeTime, 0x48);
        LuiCodSeam.Print($"Got partyaccept from potential host with challenge '{challenge:x}'\n");
    }

    // dump 0057a3e0 (the non-invite arm): HANDSHAKING only, from the host; state 6 HOST_FAILED ("partyJoinFailed"), the next host is tried.
    static bool PartyProber_HandlePartyJoinFailed_desc(uint prober, byte[] from, string[] argv)
    {
        string reason = PartyNet_Arg(argv, 1);
        var search = PM.Search;
        if (search == null || M.U32(prober + 0x1db8) != T6MatchSearch.StateHandshaking)
        {
            LuiCodSeam.Print($"Got partyJoinFailed '{reason}' message but we are not in HANDSHAKING state, ignoring...\n");
            return true;
        }
        if (!T6PartyDatagram.SameAddress(from, M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize)))
        {
            LuiCodSeam.Print($"Got partyJoinFailed '{reason}' message from someone other than our target host, ignoring...\n");
            return true;
        }
        LuiCodSeam.Print($"partyJoinFailed: {reason}\n");
        LuiCodSeam.Print("Prober: HANDSHAKING -> HOST_FAILED. Reason: partyJoinFailed\n");
        PartyMatch_RefuseHost(search, "partyJoinFailed " + reason);
        return true;
    }

    // dump 0057aaf0 (recomp partyprober.cpp:94-155 PartyProber_HandleMasterReply).
    static bool PartyProber_HandleMasterReply_desc(uint prober, byte[] from, T6PartyMsg msg)
    {
        uint notify = M.U32(prober + 0x1dc4);
        if (M.U32(prober + 0x1db8) != T6MatchSearch.StateHostAccept)
        {
            LuiCodSeam.Print("Got masterreply from a client, but we are not in STATE_HOST_ACCEPT\n");
            return true;
        }
        if (notify == 0)
        {
            LuiCodSeam.Print("Got masterreply from a client, but we do not have a valid notification party\n");
            return true;
        }
        int slot = PartyNet_FindMember(notify, from);
        if (slot < 0)
        {
            LuiCodSeam.Print("Got masterreply from a client, but they are not in our notification party\n");
            return true;
        }
        var info = msg.ReadBytes(SessionInfoSize);
        int reply = msg.ReadLong();
        int index = M.I32(prober + ProberHostIndex);
        if ((uint)index >= 50 || !info.AsSpan().SequenceEqual(M.Bytes(prober + (uint)(index * ProberHostStride) + 4, SessionInfoSize)))
        {
            LuiCodSeam.Print("Got masterreply with stale session info\n");
            return true;
        }
        if (reply == 11)
        {
            uint at = prober + ProberClientAgreeTime + (uint)slot * 4;
            if (M.I32(at) == 0)
                LuiCodSeam.Print($"Client {slot} agrees!\n");
            M.W32(at, Now());
        }
        else if (reply == 12)
        {
            uint at = prober + ProberClientDisagreeTime + (uint)slot * 4;
            if (M.I32(at) == 0)
                LuiCodSeam.Print($"Client {slot} disagrees :(\n");
            M.W32(at, Now());
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // MEMBER
    // ---------------------------------------------------------------------------------------------------------------

    // dump 0057a6a0 (recomp source_part92.cpp:990-1196 PartyProber_HandleMasterRequest).
    static bool PartyProber_HandleMasterRequest_desc(uint prober, byte[] from, T6PartyMsg msg)
    {
        if (!T6PartyDatagram.SameAddress(from, M.Bytes(prober + ProberMasterAddr, T6PartyDatagram.NetadrSize)))
        {
            LuiCodSeam.Print("New master ping received, switching to new master.\n");
            M.Write(prober + ProberMasterAddr, from.AsSpan(0, T6PartyDatagram.NetadrSize));
        }
        uint state = M.U32(prober + 0x1db8);
        if (state != 0 && (state <= 8 || state > 12))
        {
            LuiCodSeam.Print("Received master ping while not in a client state, ignoring...\n");
            return true;
        }
        M.W32(prober + 0x1db4, 5);                                 // PROBER_CLIENT
        var info = msg.ReadBytes(SessionInfoSize);
        int flags = msg.ReadLong();
        int numPublic = msg.ReadLong();
        int occupied = msg.ReadLong();
        int challenge = msg.ReadLong();
        int hostNum = msg.ReadByte();
        int partyId = msg.ReadByte();
        bool go = msg.ReadByte() > 0;
        if (go && state != 11)
        {
            LuiCodSeam.Print($"Received go message but we are not in STATE_CLIENT_CONNECTED ({state})\n");
            return true;
        }
        if (!info.AsSpan().SequenceEqual(M.Bytes(prober + ProberEchoHostInfo, SessionInfoSize)))
        {
            if (go)
            {
                LuiCodSeam.Print("Received go message with different session info, ignoring\n");
                return false;
            }
            PartyGroup_AbortFollow("newsessioninfo");              // dwUnregisterSecIDAndKey (the engine session of the previous host is left)
            M.Write(prober + ProberEchoHostInfo, info);
            PartyGroup_SetState(prober, 0, "newsessioninfo");
        }
        if (PM.Follow != null)
            PM.Follow.LastMasterAt = PNow();
        M.W32(prober + ProberEchoHost, flags);
        M.W32(prober + 0x1e58, numPublic);
        M.W32(prober + 0x1e50, occupied);
        M.W32(prober + 0x1df0, challenge);
        M.W32(prober + ProberEchoHostNum, hostNum);
        if (M.U32(prober + 0x1db8) == 0)
        {
            if (PartyProber_ConnectFollow_desc(prober))
            {
                PartyGroup_SetState(prober, 9, "client_connected");
            }
            else
            {
                MemZero(prober + ProberEchoHost, ProberHostStride);
                PartyGroup_SetState(prober, 12, "client_failed");
            }
        }
        if (go)
        {
            M.W32(prober + ProberHostChallenge, M.I32(prober + 0x1df0));
            M.W32(prober + 0x1dc0, partyId);
            M.W32(prober + ProberHostNum, M.I32(prober + ProberEchoHostNum));
            M.W32(prober + ProberHostIndex, 0);
            MemCopy(prober, prober + ProberEchoHost, ProberHostStride);
            MemZero(prober + ProberEchoHost, ProberHostStride);
            PartyGroup_SetState(prober, 14, "go");
        }
        var reply = new T6PartyMsg(256);
        reply.WriteString("2masterreply");
        reply.WriteBytes(M.Bytes(prober + ProberEchoHostInfo, SessionInfoSize));
        reply.WriteLong(M.I32(prober + 0x1db8));
        var datagram = PartyNet_Datagram();
        if (datagram != null)
            datagram.Send(M.Bytes(prober + ProberMasterAddr, T6PartyDatagram.NetadrSize), T6PartyRetail.FrameOob(reply.Bytes));
        GroupLog($"masterreq from the leader (go {(go ? 1 : 0)}): replied with state {M.I32(prober + 0x1db8)}");
        return true;
    }

    static void PartyGroup_SetState(uint prober, uint state, string reason)
    {
        uint old = M.U32(prober + 0x1db8);
        if (old == state)
            return;
        LuiCodSeam.Print($"Prober: {old} -> {state}. Reason: {reason}\n");
        M.W32(prober + 0x1db8, state);
    }

    // dump 005796c0 PartyProber_Connect(echoHost.info, &hostAddr): simulated failure, then the registration of the host's security id / key and its address. Here: the info names the
    // lobby's engine session and game host (PartyGroup_UnpackSessionInfo); the engine join is PartyMatch_FollowAssociation's.
    static bool PartyProber_ConnectFollow_desc(uint prober)
    {
        if (DvarFloatOr("partyprober_chanceToFailConnection", 0f) > (float)Random.Shared.NextDouble())
        {
            LuiCodSeam.Print("Simulating connection failure\n");
            return false;
        }
        var datagram = PartyNet_Datagram();
        if (datagram == null || !PartyGroup_UnpackSessionInfo(M.Bytes(prober + ProberEchoHostInfo, SessionInfoSize), out var session, out var hostUser))
        {
            GroupLog("the leader's session info does not name a lobby this client can reach");
            return false;
        }
        var pm = PM;
        pm.Follow = new PartyMemberFollow { Session = session, HostUser = hostUser, StartedAt = PNow(), LastMasterAt = PNow() };
        M.Write(prober + ProberHostAddr, datagram.AddressOf(hostUser));
        GroupLog($"following the leader to lobby {session} (game host {hostUser.Platform}:{hostUser.Text})");
        return true;
    }

    /// <summary>NOT RETAIL: STATE_CLIENT_ASSOCIATING's dwGetConnectionTaskStatus for a following member: the lobby's engine session is joined, then the connection to its game host is made.</summary>
    static T6PartyAssociation PartyMatch_FollowAssociation(T6PartyDatagram? datagram)
    {
        var f = PM.Follow!;
        var online = EngineSession_Online();
        if (online == null || datagram == null)
            return T6PartyAssociation.Failed;
        if (PNow() - f.StartedAt > DvarIntOr("party_connectTimeout", 10000) + 5000)
        {
            GroupLog("the lobby of the leader could not be reached in time");
            return T6PartyAssociation.Failed;
        }
        if (!f.Joined)
        {
            if (f.JoinOp == null)
            {
                if (f.RetryAt != 0 && PNow() - f.RetryAt < 0)
                    return T6PartyAssociation.Pending;
                f.JoinOp = online.JoinSession(f.Session);
            }
            if (!f.JoinOp.IsDone)
                return T6PartyAssociation.Pending;
            var op = f.JoinOp;
            if (op.IsFailed)
            {
                if (op.Result.Code == OnlineResultCode.AlreadyExists && f.Retries < 5)
                {
                    ++f.Retries;
                    f.JoinOp = null;
                    f.RetryAt = PNow() + 200;
                    return T6PartyAssociation.Pending;
                }
                GroupLog($"joining the lobby's engine session failed: {op.Result.Code}");
                return T6PartyAssociation.Failed;
            }
            f.Joined = true;
            GroupLog($"joined the lobby's engine session {f.Session}");
        }
        if (datagram.Association(f.HostUser) == T6PartyAssociation.None)
            datagram.BeginAssociate(f.HostUser);
        return datagram.Association(f.HostUser);
    }

    /// <summary>NOT RETAIL: the following member gives up (a new host's info, the prober reset, the leader went silent): its engine session of the lobby is left.</summary>
    static void PartyGroup_AbortFollow(string why)
    {
        var pm = PM;
        var f = pm.Follow;
        if (f == null)
            return;
        pm.Follow = null;
        GroupLog($"no longer following the leader ({why})");
        var online = EngineSession_Online();
        if (online == null)
            return;
        if (f.Joined)
            online.LeaveSession(f.Session);
        else if (f.JoinOp is { } pending)
            pending.Then(op => { if (op.IsOk) online.LeaveSession(f.Session); });
    }

    /// <summary>PartyProber_Reset's hook (Party.Core.cs): a group move in progress ends with the prober.</summary>
    static void PartyGroup_Reset_NotRetail()
    {
        PartyGroup_AbortFollow("prober reset");
        PM.Group = null;
    }

    /// <summary>NOT RETAIL, per Live frame: a following member whose leader's masterreq stopped (the leader's search ended, it left) does not stay in the lobby's engine session.</summary>
    static void PartyGroup_EngineFrame_NotRetail(IT6Online online)
    {
        _ = online;
        var f = PM.Follow;
        if (f == null)
            return;
        uint state = M.U32(s_partyProber + 0x1db8);
        int silent = PNow() - f.LastMasterAt;
        int limit = DvarIntOr("party_connectTimeout", 10000) + 10000;
        if (state is 0xe or 0xf)
            return;                                                // the go arrived: the verdict joins the lobby
        if (silent > limit * 3 || (state is 0 or 12 && silent > limit))
        {
            PartyGroup_AbortFollow("the leader's masterreq stopped");
            MemZero(s_partyProber + ProberEchoHost, ProberHostStride);
            PartyMatch_ProberIdle(5);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The verdict (0056acc0 case 3: 0057af10 + Party_JoinNewLobby 00569830) for the leader and for a following member.
    // ---------------------------------------------------------------------------------------------------------------
    static bool PartyGroup_VerdictJoinNewLobby()
    {
        var pm = PM;
        uint prober = s_partyProber;
        bool leader = pm.Search is { State: T6MatchSearch.StateAllIn } && pm.Group != null;
        bool member = pm.Search == null && pm.Follow != null && M.U32(prober + 0x1db8) == 0xf;
        if (!leader && !member)
            return false;
        // 0057af10: the accepted host from hosts[hostIndex] (+ hostAddr, hostChallenge, hostNum).
        int index = M.I32(prober + ProberHostIndex);
        int controller = M.I32(prober + 0x1dbc);
        uint challenge = M.U32(prober + ProberHostChallenge);
        int hostNum = M.I32(prober + ProberHostNum);
        byte[] hostAdr = M.Bytes(prober + ProberHostAddr, T6PartyDatagram.NetadrSize).ToArray();
        byte[] info = (uint)index < 50 ? M.Bytes(prober + (uint)(index * ProberHostStride) + 4, SessionInfoSize).ToArray() : [];
        if (!PartyGroup_UnpackSessionInfo(info, out var session, out var hostUser))
        {
            GroupLog("the accepted host's session info is unusable; the move is dropped");
            PartyGroup_AbortFollow("unusable session info");
            if (pm.Search != null)
            {
                var search = pm.Search;
                pm.Search = null;
                pm.Group = null;
                search.Cancel();
                PartyMatch_ProgressStop();
            }
            PartyMatch_ProberIdle(5);
            return true;
        }
        // 00578b20 PartyProber_Clear (the verdict of 0056acc0 clears the prober before it joins).
        MemZero(prober, 0x1db0);
        MemZero(prober + ProberEchoHost, ProberHostStride);
        PartyMatch_ProberIdle(5);
        pm.Search = null;                                      // the search object stays joined to the engine session (the lobby is entered); a cancel would leave it
        pm.Group = null;
        pm.Follow = null;
        pm.MergeLeft = false;
        pm.MergeFromDedicated = false;
        PartyMatch_ProgressStop();
        ++pm.JoinsSucceeded;
        pm.JoinedLobby = session;
        pm.CurrentHostUser = hostUser;
        var datagram = PartyNet_Datagram();
        if (datagram == null)
        {
            GroupLog("no party channel: the lobby cannot be joined");
            return true;
        }
        byte[] adr = datagram.AddressOf(hostUser);
        GroupLog($"{(leader ? "leader" : "member")}: all in, joining lobby {session} (host {hostUser.Platform}:{hostUser.Text}) with challenge {challenge:x}, host {hostNum}");
        // 0056acc0: a lobby that is active and in party only gets the flag; otherwise Party_StopParty + Party_Awake first.
        if (!(M.I32(g_lobbyData + 0x9590) == 1 && M.I32(g_lobbyData + 0x958c) != 0))
        {
            Party_StopParty(g_lobbyData, false);
            Party_Awake(g_lobbyData, controller);
        }
        // 00569830 Party_JoinNewLobby: "Joining new lobby"; the private party (partyToNotify) goes to sleep; PartyClient_JoinParty 00565210 = "memberJoin <challenge>".
        LuiCodSeam.Print("Joining new lobby\n");
        Party_Sleep(g_partyData);
        M.W32(g_lobbyData + 0x94a0, hostNum);
        if (!PartyMatch_FollowJoin(controller, adr, challenge, PP.LocalMember?.Invoke()))
            GroupLog("the memberJoin could not be started");
        return true;
    }
}
