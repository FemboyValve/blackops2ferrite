using System.Text;
using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// O4b: the party CLIENT's packet handlers and senders (t6mp.exe handler-table addresses where marked, else recomp labels). Evidence tags: Party.PacketsCore.cs.
// PartyData offsets (t6mp, Party.Globals.cs): +0x9430 currentHost.addr (netadr_t 0x14), +0x9490 currentHost.lastPacketTime, +0x9494
// lastPacketSentTime, +0x94a0 hostNum, +0x94a8 challenge, +0x9584 areWeHost, +0x9588 joiningAnotherParty, +0x958c inParty, +0x9590
// party_systemActive. The potential host (+0x94b0) and the state segment buffers live in PartySide (NOT RETAIL storage).
// ============================================================================
internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // The join: NOT RETAIL placement of the joinParty sender (retail: the prober, O6 PartyProber_* states HOST_JOIN / HOST_ACCEPT); the
    // wire format is the one the host reads (Party.PacketsHost.cs, [recomp-unproven] MSG_Read* sequence of 00506300). The member bytes are the join's
    // local member (null: built from the Live user).
    // ---------------------------------------------------------------------------------------------------------------
    public static bool PartyClient_RequestJoin(uint party, int controller, byte[] hostAdr, byte[]? localMember = null)
    {
        var side = Side(party);
        if (PartyNet_Datagram() == null)
            return false;
        side.PotentialAdr = (byte[])hostAdr.Clone();
        side.JoinPhase = 1;
        side.JoinMember = localMember;
        side.JoinController = controller;
        side.JoinFailure = null;
        side.JoinFailureText = null;
        side.JoinStartedAt = PNow();
        side.JoinHexLogged = false;
        M.W32(party + 0x9588, 1);
        return PartyClient_SendJoinParty(party, side);
    }

    static bool PartyClient_SendJoinParty(uint party, PartySide side)
    {
        if (T6RetailWire.Enabled)
        {
            // Retail wire: the byte-exact "2joinParty" of 005797e0 (T6RetailPartyPackets.BuildJoinParty). The msgChecksum is COMPUTED (Party_CRCPartyFields over the snapshot
            // tables, critique C4): without a registered source the request is not sent (fail closed).
            int? checksum = T6PartyRetail.NetFieldChecksum;
            var datagram = PartyNet_Datagram();
            if (checksum == null || datagram == null)
            {
                PartyNet_Log("retail joinParty not sent: the netfield checksum source is not registered");
                return false;
            }
            // A public search of ours (the prober) sends 005797e0's request: the host's ping, the search start time, the subparties and the members' xuids (Party.RetailMatchmaking.cs).
            var args = PartyRetail_PublicSearchRunning()
                ? PartyRetail_JoinRequestArgs(PN.NetcodeOverride ?? PartyNetcode, checksum.Value)
                : new T6RetailPartyPackets.JoinPartyArgs
                {
                    Netcode = PN.NetcodeOverride ?? PartyNetcode,
                    MsgChecksum = checksum.Value,
                    PlaylistVersion = (int)PE.PlaylistVersion,
                    PlaylistId = (byte)LuiCodPlaylists.Ui().Playlists.SelectedPlaylistId,
                };
            if (!PartyRetail_PublicSearchRunning() && E.liveXuid != 0)
                args.Xuids.Add(E.liveXuid);
            side.JoinSentAt = PNow();
            byte[] joinBytes = T6RetailPartyPackets.BuildJoinParty(args);
            if (!side.JoinHexLogged)
            {
                // Once per host: the packet as it leaves (FF FF FF FF + the msg_t bytes) and its fields, for a diff with the recomp's dump of SendJoinRequest 005797e0.
                side.JoinHexLogged = true;
                PartyNet_Log($"retail joinParty ({joinBytes.Length} bytes incl. FF FF FF FF): netcode {args.Netcode} netfieldchk 0x{args.MsgChecksum:x8} playlistVersion {args.PlaylistVersion} playlistId {args.PlaylistId} " +
                    $"ping/slot {args.HostSlot} subparties {args.Subparties.Count} xuids {args.Xuids.Count}: {Convert.ToHexString(joinBytes)}");
            }
            return datagram.Send(side.PotentialAdr!, joinBytes);
        }
        var payload = new T6PartyMsg();
        payload.WriteLong(PN.NetcodeOverride ?? PartyNetcode);
        payload.WriteLong(PN.NetFieldChecksum);
        payload.WriteLong((int)PE.PlaylistVersion);
        payload.WriteInt64(0);
        payload.WriteByte(0);                                   // playlistID
        payload.WriteShort(0);                                  // ping
        payload.WriteLong(DvarIntOr("party_clientChangelist", 0));
        payload.WriteByte(1);                                   // one subparty: this member
        payload.WriteByte(1);
        payload.WriteLong(0);
        payload.WriteLong(0);
        if (E.liveXuid != 0)
        {
            payload.WriteBit(true);
            payload.WriteInt64((long)E.liveXuid);
        }
        payload.WriteBit(false);
        side.JoinSentAt = PNow();
        return PartyNet_SendMsg(party, side.PotentialAdr!, "joinParty", payload);
    }

    // [recomp-unproven] reply texts "%ipartyaccept %x %i" / "%ipartyJoinFailed %s" of 00506300; the client side is the prober's (source_part92 of the
    // recomp [recomp-unproven]): a reply only from the potential host while joinParty is outstanding.
    static void PartyClient_HandleJoinReply(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv, string name)
    {
        _ = msg;
        var side = Side(party);
        bool accept = name.Equals("partyaccept", StringComparison.OrdinalIgnoreCase);
        // The accept is only meaningful (and sent twice) while joinParty is outstanding; a failure also answers a memberJoin (phase 2).
        if (side.JoinPhase == 0 || (accept && side.JoinPhase != 1) || !Party_PacketIsFromPotentialHost(party, from))
        {
            // Retail PartyProber_HandlePartyAcceptFrom 0050dc70 compares the sender with hostAddr (NET_CompareAdrSigned) only; the host sends partyaccept twice, so the second is
            // "not in HANDSHAKING state, ignoring" (partyprober.cpp:171-180). Say which it is, and for an address both addresses.
            if (side.PotentialAdr != null && T6PartyDatagram.SameAddress(side.PotentialAdr, from))
                PartyNet_Log($"Got {name} from the target host again (join phase {side.JoinPhase}), ignoring...");
            else
                PartyNet_Log($"Got {name} from someone other than our target host, ignoring... from {PartyNet_AddrText(from)} target {(side.PotentialAdr == null ? "none" : PartyNet_AddrText(side.PotentialAdr))}");
            return;
        }
        if (accept)
        {
            side.PotentialChallenge = PartyNet_ParseHex(PartyNet_Arg(argv, 1));
            M.W32(party + 0x94a0, PartyNet_Atoi(PartyNet_Arg(argv, 2)));
            side.JoinPhase = 2;
            PartyClient_JoinParty(party, side.JoinController != 0 ? side.JoinController : controller, from, side.PotentialChallenge);
            return;
        }
        string reason = PartyNet_Arg(argv, 1);
        side.JoinFailure = reason;
        side.JoinFailureText = PartyNet_JoinFailureText(reason);
        PartyClient_ClearJoin(party);
        PartyNet_Log($"join failed: {reason} -> {side.JoinFailureText}");
        PartyNet_ShowError(side.JoinFailureText);
    }

    /// <summary>[recomp-unproven] Party_ClearJoinParty: joiningAnotherParty = 0 and the potential host forgotten.</summary>
    static void PartyClient_ClearJoin(uint party)
    {
        var side = Side(party);
        side.JoinPhase = 0;
        side.PotentialAdr = null;
        side.JoinMember = null;
        M.W32(party + 0x9588, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 004f16a0 PartyClient_JoinParty(party, controller, hostAddr, challenge): stateParsed = false, partyJoinTime = now, the packet
    // "%imemberJoin %x" (the challenge from partyaccept) + Party_WriteMember(local member), potentialHost.lastPacketSentTime = now,
    // accepted = true, the session added to the recent list, sent through the controller's socket to hostAddr.
    // ---------------------------------------------------------------------------------------------------------------
    public static void PartyClient_JoinParty(uint party, int controller, byte[] hostAdr, uint challenge)
    {
        var side = Side(party);
        PartyNet_Log("Calling PartyClient_JoinParty()");
        var payload = new T6PartyMsg();
        uint mark = Hks.Hks.CStackMark();
        try
        {
            uint member = Hks.Hks.CStackAlloc(0x148);
            MemZero(member, 0x148);
            if (side.JoinMember != null)
                M.Write(member, side.JoinMember.AsSpan(0, 0x148));
            else
                PartyClient_BuildLocalMember(party, controller, member);
            T6PartyMemberCodec.Write(M, member, payload);
        }
        finally
        {
            Hks.Hks.CStackRelease(mark);
        }
        side.JoinSentAt = PNow();
        PartyNet_SendMsg(party, hostAdr, $"memberJoin {challenge:x}", payload);
    }

    // The member a join sends: Party_UpdateLocalClient (the t6mp 006599e0 transcription) plus the identity fields it leaves to the
    // host-side AddLocalPlayer: the gamertag and the XNADDR (here O1's common address).
    static void PartyClient_BuildLocalMember(uint party, int controller, uint member)
    {
        Party_UpdateLocalClient(party, controller, 0, member);
        MemStrncpyz(member + 0x40, CStrOf(E.liveGamertag), 0x20);
        var common = (E.DwNet as EngineDwNetLayer)?.LocalCommonAddress();
        if (common != null)
            M.Write(member + 0xb0, common);
    }

    // [t6mp 00562210, recomp-unproven 004f7280] PartyClient_HandleChallengeAck ("challengeack"): from the host: "Server got our challenge response ok".
    static void PartyClient_HandleChallengeAck(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        if (Party_PacketIsFromHost(party, from))
        {
            Side(party).ChallengeAcked = true;
            PartyNet_Log("PartyClient_HandleChallengeAck: Server got our challenge response ok");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The party state. [t6mp 0056a1d0, recomp-unproven 004f61c0] PartyClient_HandlePartyStateMsg ("pseg"): party_systemActive != 1 -> "Ignoring stray partystate
    // message" and a "%idis" back; from the host: while joining another party ignored, localPlayerFlags[lcn] bit 0 cleared (g_partyData),
    // the packet marked received, ParsePartyStateMsg; from the potential host while accepted: the packet marked, the party's members
    // cleared (0x1858 bytes), PartyClient_SetUpPartyForHost, ParsePartyStateMsg, on success soundEvents |= 1, accepted = false,
    // Party_ClearJoinParty, currentHost.challenge = potentialHost.challenge; anyone else gets "%idis" ("Received stray partystate").
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_HandlePartyStateMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = argv;
        var side = Side(party);
        if (M.I32(party + 0x9590) != 1)
        {
            PartyNet_Log("Ignoring stray partystate message");
            PartyNet_Send(party, from, "dis");
            return;
        }
        if (Party_PacketIsFromHost(party, from))
        {
            if (M.I32(party + 0x9588) != 0)
            {
                PartyNet_Log($"We got a partystate from the host while joining another party (from {PartyNet_AddrText(from)}, currentHost {PartyNet_AddrText(M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize))}, potential {(side.PotentialAdr == null ? "none" : PartyNet_AddrText(side.PotentialAdr))})");
                return;
            }
            M.W32(g_partyData + 0x9578, M.U32(g_partyData + 0x9578) & 0xfffffffe);
            PartyClient_MarkPacketReceived(party);
            PartyClient_ParseStatePacket(party, controller, from, msg);
            return;
        }
        if (Party_PacketIsFromPotentialHost(party, from) && side.JoinPhase == 2)
        {
            PartyClient_MarkPacketReceived(party);
            // Only a complete state changes anything: a partial one must not clear a party we are not yet in.
            if (!PartyClient_StateSegmentComplete(side, msg, out var segment))
                return;
            PartyClient_SetUpPartyForHost(party, from, side.PotentialChallenge);
            if (PartyClient_ParsePartyStateMsg(party, controller, from, segment))
            {
                M.W32(party + 0xb2c8, M.U32(party + 0xb2c8) | 1);
                PartyClient_ClearJoin(party);
            }
            return;
        }
        PartyNet_Send(party, from, "dis");
        PartyNet_Log("Received stray partystate message");
    }

    /// <summary>[recomp-unproven] 004f4b70 PartyClient_PreParsePartyState: a segment packet: byte index, BigLong sequence, BigLong total, BigShort offset, BigShort size, data.</summary>
    static bool PartyClient_PreParsePartyState(PartySide side, T6PartyMsg msg)
    {
        int index = msg.ReadByte();
        int sequence = msg.ReadBigLong();
        int total = msg.ReadBigLong();
        int offset = msg.ReadBigShort() & 0xffff;
        int size = msg.ReadBigShort() & 0xffff;
        if (msg.Overflowed || index < 0 || index > 5 || size < 0 || offset + size > side.StateBuf.Length || total < 1 || total > side.StateBuf.Length)
            return false;
        var data = msg.ReadBytes(size);
        if (msg.Overflowed)
            return false;
        data.CopyTo(side.StateBuf, offset);
        side.Segments[index] = new PartyStateSegment { Sequence = sequence, TotalSize = total, Offset = offset, Size = size, Valid = true };
        return true;
    }

    /// <summary>
    /// The segment bookkeeping of [recomp-unproven] 004f5e80 PartyClient_ParsePartyStateMsg: after PreParse the segments are walked from slot 0: every
    /// one must carry slot 0's sequence and total size, a positive size and the running offset until the sizes add up to the total;
    /// anything else is "not complete yet" (false, nothing parsed). On completion the segments are cleared (memset 0x60) and a reader over
    /// the assembled state is returned.
    /// </summary>
    static bool PartyClient_StateSegmentComplete(PartySide side, T6PartyMsg msg, out T6PartyMsg state)
    {
        state = null!;
        if (!PartyClient_PreParsePartyState(side, msg))
            return false;
        int total = side.Segments[0].TotalSize, sum = 0;
        for (int i = 0; i < 6; ++i)
        {
            var s = side.Segments[i];
            if (!s.Valid || s.Sequence != side.Segments[0].Sequence || s.TotalSize != total || s.Size < 1 || s.Offset != sum)
                return false;
            sum += s.Size;
            if (sum == total)
            {
                state = T6PartyMsg.ForRead(side.StateBuf.AsSpan(0, total));
                Array.Clear(side.Segments);
                return true;
            }
        }
        return false;
    }

    static bool PartyClient_ParseStatePacket(uint party, int controller, byte[] from, T6PartyMsg packet)
    {
        var side = Side(party);
        return PartyClient_StateSegmentComplete(side, packet, out var state) && PartyClient_ParsePartyStateMsg(party, controller, from, state);
    }

    // [recomp-unproven] 004f5e80 (the assembled state): ParsePartyStateHeaderData, then (still in party) ParseMemberList and DoneParsingPartyState.
    static bool PartyClient_ParsePartyStateMsg(uint party, int controller, byte[] from, T6PartyMsg state)
    {
        var side = Side(party);
        if (!PartyClient_ParsePartyStateHeaderData(party, controller, state, from))
            return false;
        if (M.I32(party + 0x958c) != 0)
        {
            PartyClient_ParseMemberList(party, controller, state, from);
            if (M.I32(party + 0x958c) != 0)
                PartyClient_DoneParsingPartyState(party, controller, from);
        }
        _ = side;
        return true;
    }

    // [recomp-unproven] 004f2fd0 PartyClient_ParsePartyStateHeaderData: the layout is PartyHost_WritePartyState's (Party.PacketsHost.cs). A version other
    // than 0x1ad225 is refused. Applied: the state change time (-> lastPartyStateTime, acked), the session info (id, host address, key,
    // nonce, flags), uiState, lobbyFlags, the begin / end times (relative to now), the slot counts and hostNum. The session mode,
    // game mode and playlist bytes are read and ignored (the client's own modes stand).
    static bool PartyClient_ParsePartyStateHeaderData(uint party, int controller, T6PartyMsg s, byte[] from)
    {
        if (T6RetailWire.Enabled)
            return PartyClient_ParsePartyStateHeaderData_Retail(party, controller, s, from);
        _ = controller; _ = from;
        var side = Side(party);
        if (s.ReadBigLong() != PartyStateVersion)
        {
            PartyNet_Log("party state version mismatch");
            return false;
        }
        int changeTime = s.ReadBigLong();
        var sessionId = s.ReadBytes(8);
        var hostAddress = s.ReadBytes(0x25);
        var key = s.ReadBytes(0x10);
        s.ReadByte();                                // sessionModeState
        s.ReadBigShort();                            // gameModeState
        s.ReadByte();                                // playlistId
        int uiState = s.ReadBigLong();
        s.ReadBigLong();                             // uiEvent
        var nonce = s.ReadBytes(8);
        int flags = s.ReadBigLong();
        int lobbyFlags = s.ReadByte();
        int begin = s.ReadBigLong();
        int end = s.ReadBigLong();
        int publicSlots = s.ReadByte();
        int privateSlots = s.ReadByte();
        int hostNum = s.ReadByte();
        if (s.Overflowed)
            return false;
        int now = PNow();
        side.LastPartyStateTime = changeTime;
        uint session = M.U32(party);
        if (session != 0)
        {
            M.Write(session + 9, sessionId);
            M.Write(session + 0x11, hostAddress);
            M.Write(session + 0x36, key);
            M.Write(session + 0x48, nonce);
            M.W32(session + 0x58, flags);
            M.W32(session + 0x54, publicSlots);
            M.W32(session + 0x50, privateSlots);
        }
        M.W32(party + 0x9544, uiState);
        M.W8(party + 0x9620, (byte)lobbyFlags);
        M.W32(party + 0x9604, begin > 0 ? now + begin : 0);
        M.W32(party + 0x960c, end > 0 ? now + end : 0);
        M.W32(party + 0x94a0, hostNum);
        return true;
    }

    // [recomp-unproven] 004f3f00 PartyClient_ParseMemberList: per slot a presence bit; a present member: a "data follows" bit and Party_ReadMember; an
    // absent one is cleared. [I] fix-ups the host's addresses cannot supply: the member that is us gets the loopback address and our
    // controller; the host's slot the address the packet came from; everyone else no address (a client talks to its host only).
    static void PartyClient_ParseMemberList(uint party, int controller, T6PartyMsg s, byte[] from)
    {
        int hostNum = HostNum(party);
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (!s.ReadBit())
            {
                if (M.U8(member) != 0)
                {
                    MemZero(member, 0x148);
                    MemZero(party + 0x6798 + (uint)i * 0xe8, 0xe8);
                }
                continue;
            }
            if (s.ReadBit())
            {
                T6PartyMemberCodec.Read(M, member, s);
                if (s.Overflowed)
                    return;
            }
            M.W8(member, 3);
            M.Fill(member + 0x9c, 0, 0x14);
            if (MemberXuid(member) == E.liveXuid && E.liveXuid != 0)
            {
                M.W32(member + 0x9c, 0x7f000001);
                M.W32(member + 0xa4, T6PartyDatagram.NetadrTypeLoopback);
                M.W32(member + 0x60, controller);
            }
            else if (i == hostNum)
            {
                M.Write(member + 0x9c, from.AsSpan(0, T6PartyDatagram.NetadrSize));
            }
        }
    }

    // [recomp-unproven] 004f44d0 PartyClient_DoneParsingPartyState: (UI notifications, league, the player count) then the state ack. The port's UI refresh
    // is the party's own (LUI_CoD_SystemNeedsUpdate through PartyUI_UpdateStatus when its dvars exist).
    static void PartyClient_DoneParsingPartyState(uint party, int controller, byte[] from)
    {
        _ = from;
        if (D.Dvar_FindVar("party_playerCount"u8) != null)
            Party_SetPlayerCountDvar_desc(party);
        PartyClient_SendPartyStateAck(party, controller);
        // Retail client (t6zm 0056a810, recomp team's runtime dump; the engine body 004f44d0 has no such call): the state parse ends with
        // LUI_CoD_SystemNeedsUpdate(controller, partyId == 0 ? 1 : 0) (t6zm 006976c0), the lobby (system 1) or the private party (system 0) UI refresh; without it a joining
        // client's lobby UI never refreshes. NOT verified for t6mp (no t6mp body read); applied to both products under the gate.
        if (T6RetailWire.Enabled)
            LUI_CoD_SystemNeedsUpdate(controller, M.I32(party + 0x95c4) == 0 ? 1 : 0);
        if (T6RetailWire.Enabled)
            PartyRetail_LogState(party, controller);
    }

    // [recomp-unproven] 004f4460 PartyClient_SendPartyStateAck: "%ipsack %i" (lastPartyStateTime) to currentHost.addr.
    static bool PartyClient_SendPartyStateAck(uint party, int controller)
    {
        _ = controller;
        return PartyNet_Send(party, M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize), $"psack {Side(party).LastPartyStateTime}");
    }

    /// <summary>[recomp-unproven] PartyClient_SetUpPartyForHost: inParty, not host, currentHost.addr / challenge, the members cleared (0x1858).</summary>
    static void PartyClient_SetUpPartyForHost(uint party, byte[] hostAdr, uint challenge)
    {
        MemZero(party + 0x208, 0x1858);
        M.W32(party + 0x958c, 1);
        M.W32(party + 0x9584, 0);
        M.Write(party + 0x9430, hostAdr.AsSpan(0, T6PartyDatagram.NetadrSize));
        M.W32(party + 0x94a8, challenge);
        M.W32(party + 0x9490, PNow());
        M.W32(party + 0x9494, PNow());
        Side(party).HostTimeouts = 0;
    }

    // [recomp-unproven] 004f4e00 PartyClient_MarkPacketReceived: currentHost.lastPacketTime = now, hostTimeouts = 0.
    static void PartyClient_MarkPacketReceived(uint party)
    {
        M.W32(party + 0x9490, PNow());
        Side(party).HostTimeouts = 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Heartbeats. [t6mp 005618e0, recomp-unproven 004f5480] PartyClient_HandleHeartbeat ("ph"): party_systemActive == 1: from the host: (partyId 0: PartyMigrate_ClientRead:
    // migration disabled) SendHeartbeatAck, MarkPacketReceived; from anyone else "Received heartbeat from someone other than our current
    // party host".
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_HandleHeartbeat(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = msg; _ = argv;
        if (M.I32(party + 0x9590) != 1)
            return;
        if (!Party_PacketIsFromHost(party, from))
        {
            PartyNet_Log("Received heartbeat from someone other than our current party host");
            return;
        }
        PartyClient_SendHeartbeatAck(party, controller);
        PartyClient_MarkPacketReceived(party);
    }

    // [recomp-unproven] 004f5140 PartyClient_SendHeartbeatAck: "%ipha" (+ PartyMigrate_ClientWrite for partyId 0) to the host; a send that cannot be routed
    // ("Got WSAEHOSTUNREACH while trying to talk to party host") times the host out (PartyClient_HostTimedOut 004f02d0).
    static void PartyClient_SendHeartbeatAck(uint party, int controller)
    {
        M.W32(party + 0x9494, PNow());
        if (!PartyNet_Send(party, M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize), "pha"))
        {
            PartyNet_Log("Got no route while trying to talk to party host, which means he's gone");
            PartyClient_HostTimedOut(party, controller, null);
        }
    }

    // [recomp-unproven] 004f5400 PartyClient_AllLocalClientsSendHeartbeatAck: for each present member that is a local Live user, the ack.
    static void PartyClient_AllLocalClientsSendHeartbeatAck(uint party)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2 && MemberXuid(member) == E.liveXuid && Party_MemberIsLocal_desc(member))
            {
                PartyClient_SendHeartbeatAck(party, 0);
                return;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Leaving. [t6mp 00568f40, recomp-unproven 004f5c70] PartyClient_HandleKicked ("kicked <reason>"): in party, not host and from the host else "Received stray kicked
    // message"; "Received kicked message, reason: %s"; while joining another party ignored; else PartyClient_DisconnectFromHost(reason or
    // "@XBOXLIVE_PARTYENDED").
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_HandleKicked(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = msg;
        if (M.I32(party + 0x958c) == 0 || M.I32(party + 0x9584) != 0 || !Party_PacketIsFromHost(party, from))
        {
            PartyNet_Log("Received stray kicked message");
            return;
        }
        string reason = PartyNet_Arg(argv, 1);
        PartyNet_Log("Received kicked message, reason: " + reason);
        if (M.I32(party + 0x9588) != 0)
            return;
        PartyClient_DisconnectFromHost(party, controller, reason.Length == 0 ? "@XBOXLIVE_PARTYENDED" : reason);
    }

    // [t6mp 00569ce0, recomp-unproven 004f5ab0] PartyClient_HandleEndParty ("endparty <reason>"): in party, not host, from the host; "Received endParty message, reason: %s";
    // while joining ignored; partyId 1 with party_systemActive 0 -> Party_StopParty; else PartyClient_HostTimedOut(party, controller, reason).
    static void PartyClient_HandleEndParty(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = msg;
        if (M.I32(party + 0x958c) == 0 || M.I32(party + 0x9584) != 0 || !Party_PacketIsFromHost(party, from))
        {
            PartyNet_Log("Received stray endParty message");
            return;
        }
        string reason = PartyNet_Arg(argv, 1);
        PartyNet_Log("Received endParty message, reason: " + reason);
        if (M.I32(party + 0x9588) != 0)
            return;
        if (PartyId(party) == 1 && M.I32(party + 0x9590) == 0)
        {
            PartyNet_StopParty(party);
            return;
        }
        PartyClient_HostTimedOut(party, controller, reason.Length == 0 ? null : reason);
    }

    // [t6mp 00569dd0, recomp-unproven 004f5d50] "endpartykeeptogether": the host ends the lobby but keeps the private party together: the party stops (keepPartyTogether);
    // the party code re-awakens the private party itself.
    static void PartyClient_HandleEndPartyKeepPartyTogether(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        if (M.I32(party + 0x958c) == 0 || M.I32(party + 0x9584) != 0 || !Party_PacketIsFromHost(party, from) || M.I32(party + 0x9588) != 0)
            return;
        var stop = PN.StopParty;
        if (stop != null)
            stop(party, true);
        else
            Party_StopParty(party, true);
    }

    // [t6mp 005690d0, recomp-unproven 004f71c0] PartyClient_LeaderLeftMsg ("leaderleft" + int64): party_systemActive != 1 -> ignore; from the host and party == the game
    // lobby: the int64 equals the xuid of g_partyData's host member -> PartyClient_DisconnectFromHost(lobby, "") ("Ignoring Party Leader
    // Left message" otherwise).
    static void PartyClient_LeaderLeftMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = argv;
        if (M.I32(party + 0x9590) != 1)
            return;
        if (!Party_PacketIsFromHost(party, from) || party != g_lobbyData)
            return;
        ulong leader = (ulong)msg.ReadInt64();
        if (msg.Overflowed)
            return;
        if (MemberXuid(Member(g_partyData, HostNum(g_partyData))) == leader)
            PartyClient_DisconnectFromHost(g_lobbyData, controller, "");
        else
            PartyNet_Log("Ignoring Party Leader Left message");
    }

    // [t6mp 00569020, recomp-unproven 004f7100] PartyClient_PartyAwakeMsg ("pawake" + int64): not a host and in party: when the game lobby's host differs from the
    // private party's host (the int64) we are told to leave the lobby ("Disconnecting from lobby, partyhost told us to leave!",
    // Party_StopParty(lobby, true)).
    static void PartyClient_PartyAwakeMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = from; _ = argv;
        if (M.I32(party + 0x9584) != 0 || M.I32(party + 0x958c) == 0)
            return;
        ulong leader = (ulong)msg.ReadInt64();
        if (msg.Overflowed)
            return;
        if (M.I32(g_lobbyData + 0x958c) != 0 && MemberXuid(Member(g_partyData, HostNum(g_partyData))) == leader &&
            MemberXuid(Member(g_lobbyData, HostNum(g_lobbyData))) != leader)
        {
            PartyNet_Log("Disconnecting from lobby, partyhost told us to leave!");
            var stop = PN.StopParty;
            if (stop != null)
                stop(g_lobbyData, true);
            else
                Party_StopParty(g_lobbyData, true);
        }
    }

    // [t6mp 00561980, recomp-unproven 004f5520] PartyClient_HandleReconnect ("rejoin" + session info, slots): party_systemActive == 1 and no server: not already rejoining:
    // inParty = 0, rejoining = 1, the sender becomes the potential host and the prober restarts the invite. Here the join restarts at once
    // against the same host (PartyClient_RequestJoin), keeping the prepared local member.
    static void PartyClient_HandleReconnect(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = msg; _ = argv;
        var side = Side(party);
        if (M.I32(party + 0x9590) != 1 || DvarBoolOr("sv_running", false))
        {
            PartyNet_Log("Got stray reconnect message");
            return;
        }
        if (M.U8(party + 0x9629) != 0)
        {
            PartyNet_Log("Got rejoin request while we are already rejoining");
            return;
        }
        PartyNet_Log("Host says we need to reconnect to the session");
        M.W32(party + 0x958c, 0);
        M.W8(party + 0x9629, 1);
        side.RejoinRequested = true;
        var member = side.JoinMember;
        PartyClient_RequestJoin(party, controller, from, member);
        M.W8(party + 0x9629, 0);
    }

    // [t6mp 00569990, recomp-unproven 004f56a0] PartyClient_HandleNewLobby ("newlobby"): a matchmaking host redirecting the party to another lobby (session info +
    // slots). The matchmaking lobby switch is O6 (prober, NEWLOBBY on a miss); here it is only recorded.
    // O6: "%inewlobby %x" (the challenge) from the host of the private party, then (NOT RETAIL: instead of the 0x3d-byte XSESSION_INFO) the lobby's engine session as its connect text,
    // public slots, private slots, isDedicated. The party must be running, the packet from its host; a move we already follow is ignored ("We're already joining this party").
    // The move itself (leave the old lobby session, join the engine session, memberJoin with the challenge) is PartyMatch_FollowLobby.
    static void PartyClient_HandleNewLobby(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        if (M.I32(party + 0x9590) != 1)
        {
            PartyNet_Log("Got stray newlobby message");
            return;
        }
        if (!Party_PacketIsFromHost(party, from))
        {
            PartyNet_Log("Received newlobby from someone other than our host");
            return;
        }
        M.W32(party + 0x9490, PNow());
        uint challenge = PartyNet_ParseHex(PartyNet_Arg(argv, 1));
        string connect = Encoding.Latin1.GetString(msg.ReadString());
        PartyNet_Log("Host says we need to join a new lobby");
        if (PartyPrivate_ParseConnect(connect) is { } lobby)
            PartyMatch_FollowLobby(lobby, challenge, controller);
    }

    // [t6mp 00564fc0, recomp-unproven 004f1270] PartyClient_HandleLocalJoinFailed ("localJoinFailed"): a splitscreen join refused; one local client per process.
    static void PartyClient_HandleLocalJoinFailed(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = party; _ = controller; _ = from; _ = msg; _ = argv;
    }

    // [t6mp 0056a4e0, recomp-unproven 004f64d0] PartyClient_HandleGoMsg ("go"): the match start (O7, Party.Go.cs: PartyClient_GoReceived).
    static void PartyClient_HandleGoMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = msg;
        PartyClient_GoReceived(party, controller, from, argv);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 004f02d0 PartyClient_HostTimedOut(party, controller, reason): migration disabled (NOT RETAIL, plan O8): PartyClient_DisconnectFromHost
    // with the reason or "@XBOXLIVE_PARTYENDED" (shown through popup_xboxlive_partyended, PartyClient_DisconnectFromHost below).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_HostTimedOut(uint party, int controller, string? reason) =>
        PartyClient_DisconnectFromHost(party, controller, string.IsNullOrEmpty(reason) ? "@XBOXLIVE_PARTYENDED" : reason);

    // ---------------------------------------------------------------------------------------------------------------
    // PartyClient_DisconnectFromHost(party, controller, reason, keepPartyTogether, startPrivateParty): the CLIENT form [t6mp 00487ee0 <-> dump 00567d50, the recomp's
    // lui_cod_party_awake_mp.cpp PartyDisc_DisconnectFromHost, commit 68abd3b; the recomp's dedicated form 004efa90 is not the one retail's client runs]. In order:
    //   * a game lobby kept together by its private party's host (keepPartyTogether, g_partyData hosted): PartyHost_SendPartyAwakeMsgToParty (dump 0056eea0); the reconnect
    //     popup is opened below when somebody was sent to;
    //   * com_desiredMenu == 0x12 -> its reset value;
    //   * tu8_partyDisconnectExtraPacket: "%idis" ("%ileaderdis" for the kept-together lobby) to the host, then the same once more per local member of the party (status >= 3,
    //     the Live user's xuid): NET_OutOfBandPrint. The host is told even when it kicked us (retail does not special-case that);
    //   * a lobby in party: the Demonware matchmaking telemetry (dump 00567e9a, read by nothing else): not transcribed, no Demonware write;
    //   * a game lobby: the migrate client (currentNominee, clientState) reset, serverChallenge (+0xb2d8) = 0; inParty = 0, lobbyFlags (+0x9620) = 0, Party_ClearJoinParty;
    //     the session deleted with the presence session; PartyHost_ClearMembers; a game lobby: "Clearing migration data" and the migrate client / host data zeroed (005774e0);
    //   * theater (game mode 5) while a demo plays: Demo_End(0) (dump 0088a730): trap;
    //   * the legacy menus leavelobbywarning / leavelobbyandpartywarning / leavepartywarning / popup_connectingtolobby / leavesystemlinklobbywarning / menu_xboxlive_findgame /
    //     menu_xboxlive_lobby / menu_xboxlive_barracks / menu_leaderboard / menu_systemlink_lobby closed (dump 00708e50) and "close_popup" popup_reconnectingtoparty (00708db0).
    //     NOT RETAIL: the port has no legacy menu stack (those menus are not authored in its data), so the menu closes are omitted; the LUI popup close is done;
    //   * the game lobby: Party_Awake(&g_partyData) (the client form, dump 00567980; the port's Party_Awake is that form);
    //   * (startPrivateParty || online and not private) && !g_partyData.inParty && the Live user connected (10): "xstartprivateparty" (+ "xstartpartyhost" in session modes
    //     1 / 0) and "party_switchlobbiesifneeded" run at once (Cbuf_ExecuteBufferInternal);
    //   * a private party (partyId != 0): "close_popup" popup_xboxlive_lobbyended; a non-empty reason -> partyend_reason = reason and "open_popup" popup_xboxlive_partyended;
    //     done (the legacy menu_xboxlive_privatelobby / theaterlobby menus closed: omitted, see above);
    //   * a game lobby: the reconnect popup + partyStartTimeMs (dword_11dfa98 = g_partyData +0xb2d0) when the awake message went out; the voice re-registration (00564d80,
    //     NOT RETAIL: the port has no voice); a non-empty reason -> "close_all_popups" {immediate, controller}, partyend_reason, "popup_xboxlive_partyended" (session modes 1 /
    //     0: retail opens the legacy menu_systemlink_lobbyended, NOT RETAIL here the same popup); UI_SetActiveMenu(2) online and private, or (tu9_offlinehostdisconnectfix,
    //     session modes 1 / 0) UI_SetActiveMenu(1).
    // The port's transport plumbing (the peer's engine connection closes after its grace period, the join state) is PartyNet_ClientDrop.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void PartyClient_DisconnectFromHost(uint party, int controller, string reason, bool keepPartyTogether = false, bool startPrivateParty = false)
    {
        var side = Side(party);
        side.DisconnectText = reason;      // NOT RETAIL: diagnostics / tests
        byte[]? host = M.I32(party + 0x958c) != 0 ? M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize).ToArray() : side.PotentialAdr;
        bool leaderLeaving = keepPartyTogether && party == g_lobbyData && M.I32(g_partyData + 0x9584) != 0;
        bool reconnectPopup = false;
        if (PartyId(party) == 0 && keepPartyTogether && M.I32(g_partyData + 0x9584) != 0)
            reconnectPopup = PartyHost_SendPartyAwakeMsgToParty(g_partyData, controller);
        if (DvarIntOr("com_desiredMenu", 0) == 0x12)
            PartyDisc_SetIntIfRegistered("com_desiredMenu"u8, 0);
        string dis = leaderLeaving ? "leaderdis" : "dis";
        if (host != null)
        {
            if (DvarBoolOr("tu8_partyDisconnectExtraPacket", true))
                PartyNet_Send(party, host, dis);
            for (int i = 0; i < 0x12; ++i)
            {
                uint member = Member(party, i);
                if (M.U8(member) >= 3 && MemberXuid(member) == E.liveXuid)
                    PartyNet_Send(party, host, dis);
            }
            PartyNet_Log($"Disconnecting from {host[0]}.{host[1]}.{host[2]}.{host[3]}");
        }
        PartyNet_ClientDrop(party, host);
        if (PartyId(party) == 0)
        {
            PartyMigrate_ResetClient_desc(party, false);
            M.W32(party + 0xb2d8, 0);
        }
        M.W32(party + 0x958c, 0);
        M.W8(party + 0x9620, 0);
        Party_ClearJoinParty(party);
        uint session = M.U32(party);
        if (session != 0 && M.U8(session + 8) != 0)
        {
            Session_DeleteSession(session);
            uint presence = M.U32(party + 4);
            if (presence != 0)
                Session_DeleteSession(presence);
        }
        PartyHost_ClearMembers(party);
        if (PartyId(party) == 0)
        {
            PartyNet_Log("Clearing migration data");
            MemZero(s_migrateClientData, 0x1e0);
            MemZero(s_migrateHostData, 0x1b8);
        }
        if (GameModeIsMode(5) && E.demoPlaying)
            throw new HksTrapException(0x0088a730, "PartyClient_DisconnectFromHost while a theater demo plays: Demo_End(0) is not transcribed (dump address)");
        PartyDisc_Effect("close_popup", "popup_reconnectingtoparty", controller);
        if (PartyId(party) == 0)
            PartyDisc_Effect("awake", "", controller);           // Party_Awake(&g_partyData, controller)
        if ((startPrivateParty || (SessionModeIsMode(2) && !SessionModeIsMode(3))) && M.I32(g_partyData + 0x958c) == 0 && E.liveConnectionState == 10)
        {
            PartyDisc_Effect("command", "xstartprivateparty", controller);
            if (SessionModeIsMode(1) || SessionModeIsMode(0))
                PartyDisc_Effect("command", "xstartpartyhost", controller);
            PartyDisc_Effect("command", "party_switchlobbiesifneeded", controller);
        }
        bool hasReason = !string.IsNullOrEmpty(reason);
        if (PartyId(party) != 0)
        {
            PartyDisc_Effect("close_popup", "popup_xboxlive_lobbyended", controller);
            if (hasReason)
            {
                PartyDisc_Effect("partyend_reason", reason, controller);
                PartyDisc_Effect("open_popup", "popup_xboxlive_partyended", controller);
            }
            return;
        }
        if (reconnectPopup)
        {
            PartyDisc_Effect("open_popup", "popup_reconnectingtoparty", controller);
            M.W32(g_partyData + 0xb2d0, Now());
        }
        if (hasReason)
        {
            PartyDisc_Effect("close_all_popups", "", controller);
            PartyDisc_Effect("partyend_reason", reason, controller);
            PartyDisc_Effect("open_popup", "popup_xboxlive_partyended", controller);
        }
        if (SessionModeIsMode(2) && SessionModeIsMode(3))
        {
            PartyDisc_Effect("set_menu", "2", controller);
            return;
        }
        if (DvarBoolOr("tu9_offlinehostdisconnectfix", true) && (SessionModeIsMode(1) || SessionModeIsMode(0)))
            PartyDisc_Effect("set_menu", "1", controller);
    }

    // The LUI / command effects of PartyClient_DisconnectFromHost (dump 00708d30 / 00708db0 open_popup / close_popup, close_all_popups, Cbuf_ExecuteBufferInternal,
    // UI_SetActiveMenu 0070bf40, Party_Awake). NOT RETAIL: PartyNetState.DisconnectEffect lets the offline tests record them instead.
    static void PartyDisc_Effect(string kind, string arg, int controller)
    {
        var hook = PN.DisconnectEffect;
        if (hook != null)
        {
            hook(kind, arg);
            return;
        }
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        switch (kind)
        {
            case "open_popup":
                UI_OpenPopup_desc(lcn, Encoding.Latin1.GetBytes(arg));
                break;
            case "close_popup":
                UI_ClosePopup_desc(lcn, Encoding.Latin1.GetBytes(arg));
                break;
            case "close_all_popups":
                if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "close_all_popups"u8, LUI_luaVM) != 0)
                {
                    LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
                    LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
                    LUI_EndEvent(LUI_luaVM);
                }
                break;
            case "partyend_reason":
                SetString("partyend_reason"u8, Encoding.Latin1.GetBytes(arg));
                break;
            case "command":
                LuiCodSeam.LUI_CoD_Seam_CbufAddText(lcn, LuiCStr.Copy(Encoding.Latin1.GetBytes(arg + "\n")));
                E.Cmd.Cbuf_Execute(lcn, controller);
                break;
            case "awake":
                Party_Awake(g_partyData, controller);
                break;
            case "set_menu":
                Client.UI_SetActiveMenu(lcn, int.Parse(arg));
                break;
        }
    }

    static void PartyDisc_SetIntIfRegistered(ReadOnlySpan<byte> name, int value)
    {
        var dvar = D.Dvar_FindVar(name);
        if (dvar != null)
            D.Dvar_SetIntFromSource(dvar, value, DvarSetSource.Internal);
    }

    /// <summary>
    /// The transport half of leaving a host (NOT RETAIL plumbing for the port's equivalent of the retail connection state): the peer's engine connection closes after its
    /// grace period, the join state and the received state segments are dropped.
    /// </summary>
    static void PartyNet_ClientDrop(uint party, byte[]? host)
    {
        var side = Side(party);
        if (host != null)
            PartyNet_RemovePeer(party, host);
        PartyClient_ClearJoin(party);
        Array.Clear(side.Segments);
        side.LastPartyStateTime = 0;
    }

    /// <summary>
    /// The packet half of a client's leave as the party stop hooks of the tests use it: the host is told ("%idis", "%ileaderdis" for a kept-together lobby) and the transport
    /// drops (retail: the sends of PartyClient_DisconnectFromHost above).
    /// </summary>
    internal static void PartyNet_ClientLeave(uint party, bool keepPartyTogether = false)
    {
        var side = Side(party);
        byte[]? host = M.I32(party + 0x958c) != 0 ? M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize).ToArray() : side.PotentialAdr;
        if (host != null)
        {
            bool leader = keepPartyTogether && party == g_lobbyData && M.I32(g_partyData + 0x9584) != 0;
            PartyNet_Send(party, host, leader ? "leaderdis" : "dis", default, 2);
        }
        PartyNet_ClientDrop(party, host);
    }

    // NOT RETAIL: the join aborted by Party_Sleep (t6mp 00477b31: 007f1f50 sets the "@XBOXLIVE_CANTJOINSESSION" disconnect).
    internal static void PartyNet_AbortJoin(uint party)
    {
        var side = Side(party);
        if (side.PotentialAdr != null)
            PartyNet_RemovePeer(party, side.PotentialAdr);
        PartyClient_ClearJoin(party);
        PartyNet_ShowError("@XBOXLIVE_CANTJOINSESSION");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // PartyClient_Frame (t6mp trap 006a78c0 [R]; the retail body is not in the recomp): while joining, the joinParty / memberJoin is
    // sent again every second until party_connectTimeout (ms, default 10000) runs out (the join fails: the connection-failed text); in a
    // party as a client the host must have been heard from within party_connectTimeout, else PartyClient_HostTimedOut.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void PartyClient_Frame(uint party, int controller)
    {
        if (M.I32(party + 0x9590) != 1)
            return;
        var side = Side(party);
        int now = PNow();
        int limit = DvarIntOr("party_connectTimeout", 10000);
        if (M.I32(party + 0x9588) != 0 && side.PotentialAdr != null)
        {
            if (now - side.JoinStartedAt > limit)
            {
                PartyNet_Log($"join timed out after {now - side.JoinStartedAt} ms: no joinParty / memberJoin reply from the host (phase {side.JoinPhase}, party {(party == g_lobbyData ? "lobby" : "private party")}); the party channel lines above show whether a connection was made");
                side.JoinFailure = "timeout";
                side.JoinFailureText = "@XBOXLIVE_CANTJOINSESSION";
                byte[] host = side.PotentialAdr;
                PartyClient_ClearJoin(party);
                PartyNet_RemovePeer(party, host);
                PartyNet_ShowError(side.JoinFailureText);
                return;
            }
            if (now - side.JoinSentAt > PN.JoinResendMs)
            {
                if (side.JoinPhase == 1)
                    PartyClient_SendJoinParty(party, side);
                else if (side.JoinPhase == 2)
                    PartyClient_JoinParty(party, side.JoinController, side.PotentialAdr, side.PotentialChallenge);
            }
            return;
        }
        if (T6RetailWire.Enabled && M.I32(party + 0x958c) != 0 && M.I32(party + 0x9584) == 0)
            PartyRetail_UpdateLocalClient(party, controller);       // CL_PartyClient_UpdateLocalClient 00434fb0 (Party.RetailLobby.cs)
        // Retail: the host stops sending "ph" once the match starts and the client, after the go, is connecting / in the game (Party_Sleep: PartyClient_Frame no longer runs for the
        // lobby). The port's party keeps no timeout while the connection the go started is alive (connection state != 0).
        bool connectingFromGo = T6RetailWire.Enabled && T6OnlineMatch.ClientJoinedFromGo && Client.ConnectionState != 0;
        if (M.I32(party + 0x958c) != 0 && M.I32(party + 0x9584) == 0 && now - M.I32(party + 0x9490) > limit && !connectingFromGo)
        {
            ++side.HostTimeouts;
            PartyNet_Log("the host timed out");
            PartyClient_HostTimedOut(party, controller, null);
        }
    }

    /// <summary>Host frame additions of the packet layer: PartyHost_TimeoutMembers and PartyHost_SendHeartbeats for remote members.</summary>
    internal static bool PartyNet_Active() => PartyNet_Datagram() != null;
}
