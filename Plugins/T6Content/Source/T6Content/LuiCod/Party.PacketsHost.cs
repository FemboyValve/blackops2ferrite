using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O4a: the party HOST's packet handlers and senders (addresses: t6mp.exe handler-table entries where marked [t6mp ...], else recomp labels; the port's older t6mp twins do not exist for most: the
// t6mp transcription traps at the remote-member sites, removed here). Each function carries its address and evidence tag.
//
// Member slot status [recomp-unproven] (PartyHost_AddPlayer 004ffa30 / PrintDetails): 0 empty, 1 zombie, 2 anonymous (a slot reserved for a
// challenge, joinParty answered), 3 present. PartyMember offsets used: +0 status, +4 ackedMembers, +8 lastPacketTime, +0xc
// lastHeartbeatTime, +0x10 lastPartyStateAck, +0x18 challenge, +0x38 player (xuid), +0x40 gamertag, +0x9c platformAddr.netAddr,
// +0xb0 the XNADDR. PartyData: +0x9530 / +0x9534 gamestate / partyStateChangeTime, +0x9538 stateSequenceNumber, +0x94a0 hostNum.
// ============================================================================
internal static partial class LuiCodParty
{
    static int PartyHost_MaxPlayers(uint party) => Math.Clamp(DvarIntOr("party_maxplayers", 0x12), 1, 0x12);

    static int PartyHost_CountAnonymous(uint party)
    {
        int n = 0;
        for (int i = 0; i < 0x12; ++i)
            if (M.U8(Member(party, i)) == 2)
                ++n;
        return n;
    }

    /// <summary>[recomp-unproven] 004fd290 PartyHost_HaveOpenAnonyousSlot: anonymous + members + joining fits party_maxplayers.</summary>
    static bool PartyHost_HaveOpenAnonymousSlot(uint party, int joining) =>
        PartyHost_CountAnonymous(party) + Party_CountMembersEvenIfInactive(party) + joining <= PartyHost_MaxPlayers(party);

    static int PartyHost_FirstSlotWithStatus(uint party, byte status)
    {
        for (int i = 0; i < 0x12; ++i)
            if (M.U8(Member(party, i)) == status)
                return i;
        return -1;
    }

    /// <summary>[recomp-unproven] 004fd070 PartyHost_FindOldestZombieSlot: the zombie (status 1) with the oldest lastPacketTime, else -1.</summary>
    static int PartyHost_FindOldestZombieSlot(uint party)
    {
        int best = -1, bestTime = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) != 1)
                continue;
            int t = M.I32(member + 8);
            if (best < 0 || t - bestTime < 0)
            {
                best = i;
                bestTime = t;
            }
        }
        return best;
    }

    /// <summary>
    /// partyStateChangeTime (+0x9534) is the identity of a state: a client's "psack" is matched against it. Two changes in the same millisecond
    /// (two members joining in one frame) must not share a value, or the first client's ack would hide the second change: strictly increasing.
    /// </summary>
    static void PartyHost_BumpStateChangeTime(uint party)
    {
        int now = PNow(), old = M.I32(party + 0x9534);
        M.W32(party + 0x9534, now - old > 0 ? now : old + 1);
    }

    /// <summary>The changed-member bookkeeping of PartyHost_MemberInfoChanged (the port's 00436c80 body minus its Demonware matchmaking-info trap).</summary>
    static void PartyHost_PacketMemberChanged(uint party, int slot)
    {
        if (!Party_AreWeHost(party))
            return;
        PartyHost_BumpStateChangeTime(party);
        PartyHost_MarkMemberInfoDirty(party, slot);
        if (D.Dvar_FindVar("party_playerCount"u8) != null)
            Party_SetPlayerCountDvar_desc(party);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 004fd0e0 PartyHost_AddAnonymousMemberAtSlot(party, slot, addr, challenge): the slot is cleared (removing a registered
    // user first), status 2, challenge (+0x18), lastPacketTime (+8) = now, platformAddr.netAddr = addr.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_AddAnonymousMemberAtSlot(uint party, int slot, ReadOnlySpan<byte> adr, uint challenge)
    {
        uint member = Member(party, slot);
        PartyNet_Log($"Reserving slot {slot} for challenge {challenge:x}");
        uint session = M.U32(party);
        if (session != 0 && M.U8(session + 8) != 0 && M.U8(SessionUser(session, slot)) != 0)
            PartyHost_RemovePlayer(party, slot, false, "");
        MemZero(member, 0x148);
        M.W8(member, 2);
        M.W32(member + 0x18, challenge);
        M.W32(member + 8, PNow());
        M.Write(member + 0x9c, adr[..T6PartyDatagram.NetadrSize]);
    }

    /// <summary>[recomp-unproven] 004fd330 PartyHost_AddAnonymousMember: the first empty slot (else the oldest zombie).</summary>
    static bool PartyHost_AddAnonymousMember(uint party, ReadOnlySpan<byte> adr, uint challenge)
    {
        if (!PartyHost_HaveOpenAnonymousSlot(party, 1))
        {
            PartyNet_Log("Rejecting incoming party member because the party has no anonymous slots left");
            return false;
        }
        int slot = PartyHost_FirstSlotWithStatus(party, 0);
        if (slot < 0)
        {
            slot = PartyHost_FindOldestZombieSlot(party);
            if (slot < 0)
            {
                PartyNet_Log("Rejecting incoming party member because the party is full");
                return false;
            }
            PartyHost_RemovePlayer(party, slot, false, "");
        }
        PartyHost_AddAnonymousMemberAtSlot(party, slot, adr, challenge);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 004fe810 PartyHost_AnonymousAddRequest: an address of no user -> "invalidaddr"; a member already at the address in
    // status 2 answers its challenge again, in status != 1 gets a new reservation; joining another party -> "merging"; a count below 1
    // -> "invalidcount"; not hosting -> "nothosting"; no anonymous slot -> "anonfull"; more joiners than free slots -> "unbalanced";
    // then one reservation per joining player. (Skill / team balance / connection-quality checks of online matchmaking: not here.)
    // ---------------------------------------------------------------------------------------------------------------
    static bool PartyHost_AnonymousAddRequest(uint party, byte[] from, int count, out uint challenge, out string failure)
    {
        challenge = 0;
        failure = "";
        Span<byte> platform = stackalloc byte[0x3c];
        if (!Party_NetAdrToPlatformNetAdr(from, platform))
        {
            PartyNet_Log("Rejecting incoming party member. Reason: Invalid Address.");
            failure = "invalidaddr";
            return false;
        }
        int slot = PartyNet_FindMember(party, from);
        if (slot >= 0 && M.U8(Member(party, slot)) != 1)
        {
            if (M.U8(Member(party, slot)) != 2)
            {
                challenge = PartyNet_RandomChallenge();
                PartyHost_AddAnonymousMemberAtSlot(party, slot, from, challenge);
                return true;
            }
            challenge = M.U32(Member(party, slot) + 0x18);
            return true;
        }
        if (M.I32(party + 0x9588) != 0)
        {
            failure = "merging";
            return false;
        }
        if (count < 1)
        {
            failure = "invalidcount";
            return false;
        }
        if (M.I32(party + 0x9584) == 0)
        {
            failure = "nothosting";
            return false;
        }
        if (!PartyHost_HaveOpenAnonymousSlot(party, count))
        {
            failure = "anonfull";
            return false;
        }
        int free = PartyHost_MaxPlayers(party) - Party_CountMembersEvenIfInactive(party);
        if (free < count)
        {
            failure = "unbalanced";
            return false;
        }
        challenge = PartyNet_RandomChallenge();
        for (int i = 0; i < count; ++i)
        {
            if (!PartyHost_AddAnonymousMember(party, from, challenge))
            {
                failure = "anonfull";
                return false;
            }
        }
        PartyNet_Log("Accepting incoming party member");
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 00505ec0 PartyHost_AttemptJoinParty(party, from, netVersion, msgChecksum, playlistVersion, playlistID, ping, newSubPartyCount,
    // clientChangeList, ...): the refusal order and strings read from the image: netcode (!= 0x82b), netchecksum, creating, playlistid,
    // changelist, creating (delegation), lockedin, demoPlaying, oldplaylist / newplaylist (session mode bits 0 and 1 clear), postgame,
    // migrating, then (no server running) noparty, nothosting, moving, probing; then PartyHost_AnonymousAddRequest. Only the checks that
    // have a state in the port are made: the createHostSession task, the hopper, delegation, league, demo, post-game, migration and the
    // prober states are not (their sources of truth are other work items) -- a refusal reason of those is never produced.
    // The playlist version compared is the O2a playlist file hash (PartyEngineState.PlaylistVersion, NOT RETAIL: retail's playlist_versionNum).
    // ---------------------------------------------------------------------------------------------------------------
    static bool PartyHost_AttemptJoinParty(uint party, byte[] from, int netVersion, int msgChecksum, uint playlistVersion, int clientChangeList,
                                           int count, out uint challenge, out string failure)
    {
        challenge = 0;
        if (netVersion != PartyNetcode)
        {
            PartyNet_Log($"Incompatible party net code (we are {PartyNetcode}, they have {netVersion}), rejecting player");
            failure = "netcode";
            return false;
        }
        if (msgChecksum != (T6RetailWire.Enabled ? T6PartyRetail.NetFieldChecksum ?? int.MinValue : PN.NetFieldChecksum))
        {
            PartyNet_Log("Incompatible party. net fields CRC failure");
            failure = "netchecksum";
            return false;
        }
        int changelist = DvarIntOr("party_clientChangelist", 0);
        if (changelist > 0 && changelist != clientChangeList)
        {
            failure = "changelist";
            return false;
        }
        if ((E.sessionModeState & 3) == 0)
        {
            uint ours = PE.PlaylistVersion;
            if (playlistVersion < ours)
            {
                failure = "oldplaylist";
                return false;
            }
            if (ours < playlistVersion)
            {
                failure = "newplaylist";
                return false;
            }
        }
        if (M.I32(party + 0x958c) == 0)
        {
            failure = "noparty";
            return false;
        }
        if (M.I32(party + 0x9584) == 0)
        {
            failure = "nothosting";
            return false;
        }
        if (M.I32(g_lobbyData + 0x9590) == 1 && M.I32(g_partyData + 0x9590) == 1)
        {
            PartyNet_Log("Party is moving from one lobby to another");
            failure = "moving";
            return false;
        }
        return PartyHost_AnonymousAddRequest(party, from, count, out challenge, out failure);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 00574c70, recomp-unproven 00506300] PartyHost_HandleJoinPartyRequest ("joinParty"): the address must map (Party_NetAdrToPlatformNetAdr), then the payload
    // [S sequence of MSG_Read* calls]: long netVersion, long msgChecksum, long playlistVersion, int64 (discarded), byte playlistID,
    // short ping, long clientChangeList, byte subPartyCount, per subparty (byte count, long, long), then {bit; 0 = go, 1 = int64 xuid
    // checked against the lobby bans: "banned"}. Answers "%ipartyaccept %x %i" (challenge, hostNum) twice, or "%ipartyJoinFailed
    // <reason>" and -- with party_disconnectPlayerOnJoinFailed and no member at that address -- closes the connection (dwCloseConnection).
    // NOT RETAIL (D2): when the payload lists xuids, the authenticated sender's xuid must be among them (a group leader proxies the
    // others; each of them proves itself at its own memberJoin); otherwise "badidentity" and the user is removed from the engine session.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_HandleJoinPartyRequest(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = argv;
        Span<byte> platform = stackalloc byte[0x3c];
        if (!Party_NetAdrToPlatformNetAdr(from, platform))
        {
            PartyNet_Log("Rejecting incoming party member. Reason: Invalid Address.");
            return;
        }
        int netVersion = msg.ReadLong();
        int checksum = msg.ReadLong();
        uint playlistVersion = (uint)msg.ReadLong();
        msg.ReadInt64();
        int playlistId = msg.ReadByte();
        int ping = msg.ReadShort();
        // Retail wire: the long after the host slot is a constant 0 (006bd280 returns 0 on PC), not a client changelist: skip the changelist refusal then.
        int changelist = msg.ReadLong();
        if (T6RetailWire.Enabled)
            changelist = DvarIntOr("party_clientChangelist", 0);
        int subCount = msg.ReadByte();
        int count = 0;
        for (int i = 0; i < Math.Min(subCount, 18) && !msg.Overflowed; ++i)
        {
            count += Math.Max(0, msg.ReadByte());
            msg.ReadLong();
            msg.ReadLong();
        }
        _ = playlistId; _ = ping;
        var claimed = new List<ulong>();
        while (!msg.Overflowed && claimed.Count < 18 && msg.ReadBit())
            claimed.Add((ulong)msg.ReadInt64());
        if (msg.Overflowed)
            return;
        ulong? sender = PartyNet_SenderXuid(from);
        foreach (ulong xuid in claimed)
        {
            if (xuid == 0)
                continue;
            for (uint a = 0; a < 0x100; a += 0x10)
            {
                if (M.U32(g_lobbyBans + a) == (uint)xuid && M.U32(g_lobbyBans + a + 4) == (uint)(xuid >> 32))
                {
                    PartyNet_Log($"Received joinParty but XUID {xuid} in party is banned. Telling them they cannot join.");
                    PartyNet_Send(party, from, "partyJoinFailed banned");
                    return;
                }
            }
        }
        if (sender == null || (claimed.Count > 0 && !claimed.Contains(sender.Value)))
        {
            PartyNet_Log("Refusing joinParty: the claimed xuids do not include the authenticated sender (NOT RETAIL)");
            PartyNet_Send(party, from, "partyJoinFailed badidentity");
            PartyNet_RemovePeer(party, from);
            return;
        }
        if (!PartyHost_AttemptJoinParty(party, from, netVersion, checksum, playlistVersion, changelist, Math.Max(1, count), out uint challenge, out string failure))
        {
            PartyNet_Send(party, from, "partyJoinFailed " + failure);
            if (DvarBoolOr("party_disconnectPlayerOnJoinFailed", false) && PartyNet_FindMember(party, from) < 0)
                PartyNet_RemovePeer(party, from);
            return;
        }
        PartyNet_Send(party, from, $"partyaccept {challenge:x} {HostNum(party)}", default, 2);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 004ff530 PartyHost_PlayerJustConnected(party, slot): lastPartyStateAck = -1, team assigned, ackedMembers = 0,
    // vetoedMap = 0, status 3, the league data cleared, the member info changed. (Voice connectivity bits: voice is a no-op.)
    // ---------------------------------------------------------------------------------------------------------------
    static bool PartyHost_PlayerJustConnected(uint party, int slot)
    {
        uint member = Member(party, slot);
        M.W32(member + 0x10, -1);
        int team = M.U8(party + 0x95a4) != 0 ? PartyHost_AssignTeam(party, slot) : 0;
        M.W32(member + 0xf8, team);
        M.W32(member + 0xfc, team);
        M.W32(member + 0x100, 0);
        M.W32(member + 4, 0);
        M.W32(member + 0x10c, 0);
        M.W8(member, 3);
        MemZero(party + 0x6798 + (uint)slot * 0xe8, 0xe8);
        PartyHost_PacketMemberChanged(party, slot);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 004ff760 PartyHost_AddPlayerAtSlot(party, slot, addr, member): an occupied (>= 3) slot fails; zombie / anonymous slots
    // are cleared; the member (0x148) is copied in, platformAddr.netAddr = addr, lastPacketTime = now; PlayerJustConnected; a user
    // already registered in another slot is removed from it; the user is registered in the session(s) (Session_RegisterRemotePlayer
    // 006593c0). Returns 0 success, 1 failed, 2 occupied.
    // ---------------------------------------------------------------------------------------------------------------
    static int PartyHost_AddPlayerAtSlot(uint party, int slot, ReadOnlySpan<byte> adr, ReadOnlySpan<byte> memberBytes)
    {
        uint member = Member(party, slot);
        byte status = M.U8(member);
        if (status > 2)
            return 2;
        if (status is 1 or 2)
            PartyHost_RemovePlayer(party, slot, false, "");
        M.Write(member, memberBytes[..0x148]);
        M.Write(member + 0x9c, adr[..T6PartyDatagram.NetadrSize]);
        M.W32(member + 8, PNow());
        M.W32(member + 0x60, -1);
        if (!PartyHost_PlayerJustConnected(party, slot))
            return 1;
        PartyNet_Log($"Adding player {MemberXuid(member):x} at slot {slot}");
        ulong xuid = MemberXuid(member);
        uint session = M.U32(party);
        int old = session != 0 ? Session_FindRegisteredUser(session, xuid) : -1;
        if (old >= 0 && old != slot)
            PartyHost_RemovePlayer(party, old, true, "");
        if (session != 0 && old != slot)
        {
            Session_RegisterRemotePlayer(0, session, xuid, M.U8(member + 0x24) != 0, slot, M.I32(member + 0x30), adr);
            uint presence = M.U32(party + 4);
            if (presence != 0)
                Session_RegisterRemotePlayer(0, presence, xuid, M.U8(member + 0x24) != 0, slot, M.I32(member + 0x30), adr);
        }
        return 0;
    }

    // [recomp-unproven] 004ffd30 PartyHost_ClaimAnonymousSpot(party, addr, member, challenge): the status-2 slot whose challenge (+0x18) matches
    // is the claimed one; a member with the same xuid already in the party at that address just reconnects; else AddPlayerAtSlot.
    // Returns 0 success, 1 failed, 2 occupied, 3 failed challenge.
    static int PartyHost_ClaimAnonymousSpot(uint party, byte[] from, byte[] memberBytes, uint challenge)
    {
        int claimed = -1;
        for (int i = 0; i < 0x12 && claimed < 0; ++i)
        {
            uint m = Member(party, i);
            if (M.U8(m) == 2)
            {
                PartyNet_Log($"Testing challenge {challenge:x} against {M.U32(m + 0x18):x}");
                if (M.U32(m + 0x18) == challenge)
                    claimed = i;
            }
        }
        if (claimed < 0)
        {
            PartyNet_Log($"Challenge key did not match - got {challenge:x}.");
            return 3;
        }
        PartyNet_Log($"Claiming slot {claimed} for challenge {challenge:x}");
        ulong xuid = BitConverter.ToUInt64(memberBytes, 0x38);
        for (int i = 0; i < 0x12; ++i)
        {
            uint m = Member(party, i);
            if (M.U8(m) >= 2 && MemberXuid(m) == xuid)
            {
                uint session = M.U32(party);
                if (session != 0 && Session_FindRegisteredUser(session, xuid) == i)
                {
                    M.Write(m + 0x9c, from.AsSpan(0, T6PartyDatagram.NetadrSize));
                    return PartyHost_PlayerJustConnected(party, i) ? 0 : 1;
                }
                break;
            }
        }
        return PartyHost_AddPlayerAtSlot(party, claimed, from, memberBytes);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 00574f60, recomp-unproven 00506750] PartyHost_HandleClientHandshake ("memberJoin <challenge hex>" + Party_WriteMember data): Party_ReadMember into a fresh
    // member; not hosting -> "nothosting"; party_systemActive != 1 (and no server) -> "nothosting"; joiningAnotherParty -> "merging";
    // a member of that xuid already present at that address -> a duplicate: resend the state; temp-banned xuid -> "banned"; no free
    // slot -> "full" (also: an uninvited player and no public slot); ClaimAnonymousSpot -> AddPlayerAtSlot; success -> "Added player to
    // party" and PartyHost_SendPartyStateToPlayer; a failed challenge -> PartyHost_TellClientToRejoin ("rejoin"); "nofunds" for wagers.
    // NOT RETAIL (D2): the member's claimed xuid (+0x38) must equal the authenticated sender's, else "badidentity" (+ engine kick, close).
    // The retail Demonware challenge ("x" instant message) for online sessions is replaced by the authenticated transport.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_HandleClientHandshake(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller;
        byte[] memberBytes = new byte[0x148];
        uint mark = Hks.Hks.CStackMark();
        try
        {
            uint scratch = Hks.Hks.CStackAlloc(0x148);
            MemZero(scratch, 0x148);
            T6PartyMemberCodec.Read(M, scratch, msg);
            M.Bytes(scratch, 0x148).CopyTo(memberBytes);
        }
        finally
        {
            Hks.Hks.CStackRelease(mark);
        }
        if (msg.Overflowed)
            return;
        uint challenge = PartyNet_ParseHex(PartyNet_Arg(argv, 1));
        ulong claimed = BitConverter.ToUInt64(memberBytes, 0x38);
        ulong? sender = PartyNet_SenderXuid(from);
        bool addressForged = false;
        if (BitConverter.ToUInt32(memberBytes, 0xb0) != 0)
        {
            // NOT RETAIL (D2): the member's common address (+0xb0, O1's layout) names its user too.
            var datagram = PN.Datagram;
            addressForged = datagram == null || !datagram.TryUserOf(from, out var sender2) ||
                            !EngineDwNetLayer.TryParseCommonAddress(memberBytes.AsSpan(0xb0, EngineDwNetLayer.CommonAddressSize), out var claimedUser) ||
                            !claimedUser.Equals(sender2);
        }
        if (sender == null || sender.Value != claimed || addressForged)
        {
            PartyNet_Log("Refusing memberJoin: the claimed xuid is not the authenticated sender's (NOT RETAIL)");
            PartyNet_Send(party, from, "partyJoinFailed badidentity");
            PartyNet_RemovePeer(party, from);
            return;
        }
        if (M.I32(party + 0x9584) == 0)
        {
            PartyNet_Log("Received memberJoin but we are not the host.  Telling them it failed");
            PartyNet_Send(party, from, "partyJoinFailed nothosting");
            return;
        }
        if (!DvarBoolOr("sv_running", false) && M.I32(party + 0x9590) != 1)
        {
            PartyNet_Send(party, from, "partyJoinFailed nothosting");
            return;
        }
        if (M.I32(party + 0x9588) != 0)
        {
            PartyNet_Send(party, from, "partyJoinFailed merging");
            return;
        }
        int existing = PartyNet_FindMember(party, from);
        if (existing >= 0 && M.U8(Member(party, existing)) >= 3 && MemberXuid(Member(party, existing)) == claimed)
        {
            PartyNet_Log("Got duplicate memberJoin message");
            if (M.I32(Member(party, existing) + 0x10) != M.I32(party + 0x9534))
                PartyHost_SendPartyStateToPlayer(party, existing);
            return;
        }
        if (!DvarBoolOr("sv_running", false))
        {
            int max = PartyHost_MaxPlayers(party);
            if (max <= Party_CountMembersEvenIfInactive(party))
            {
                PartyNet_Log("Not enough slots for another player - telling the client that the connection failed");
                PartyNet_Send(party, from, "partyJoinFailed full");
                return;
            }
        }
        int result = PartyHost_ClaimAnonymousSpot(party, from, memberBytes, challenge);
        if (result == 0)
        {
            int slot = PartyNet_FindMember(party, from);
            PartyNet_Log("Added player to party");
            if (slot >= 0)
                PartyHost_SendPartyStateToPlayer(party, slot);
            return;
        }
        PartyNet_Log(result == 3 ? "Telling the client to rejoin. Failed challenge." : "Telling the client to rejoin");
        PartyHost_TellClientToRejoin(party, from);
    }

    /// <summary>[recomp-unproven] 005047a0 PartyHost_TellClientToRejoin: "%irejoin" + the session info (0x3d), public and private slots.</summary>
    static void PartyHost_TellClientToRejoin(uint party, byte[] adr)
    {
        var payload = new T6PartyMsg();
        uint session = M.U32(party);
        payload.WriteBytes(session != 0 ? M.Bytes(session + 9, 0x3d) : new byte[0x3d]);
        payload.WriteByte(session != 0 ? M.I32(session + 0x54) : 0);
        payload.WriteByte(session != 0 ? M.I32(session + 0x50) : 0);
        PartyNet_SendMsg(party, adr, "rejoin", payload);
    }

    // [t6mp 005753b0, recomp-unproven 00506c10] PartyHost_HandleLocalJoin ("localJoin"): a second local player of a splitscreen client joins; only a loopback sender
    // can have one (the port has one local client per process). Ignored for transport addresses.
    static void PartyHost_HandleLocalJoin(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = party; _ = controller; _ = from; _ = msg; _ = argv;
        PartyNet_Log("Ignoring localJoin from a remote address (one local client per process)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 00571ce0, recomp-unproven 00505cb0] PartyHost_HandleClientPartyStateAck ("psack <time>"): not hosting -> ignore; unknown address / member below 3 ->
    // ignore; else the member's address is refreshed, lastPacketTime = now, lastPartyStateAck (+0x10) = atoi(argv[1]); equal to
    // partyStateChangeTime (+0x9534): ackedMembers (+4) = PartyHost_GenerateClientBitfield (00505c40) [B-unproven: the present members].
    // (A running server answers with PartyHost_SendGo: O7.)
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_HandleClientPartyStateAck(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg;
        if (M.I32(party + 0x9584) == 0)
        {
            PartyNet_Log("Received party state ack but we are not host.");
            return;
        }
        int slot = PartyNet_FindMember(party, from);
        if (slot < 0)
        {
            PartyNet_Log("Received party state ack from unknown address");
            return;
        }
        uint member = Member(party, slot);
        if (M.U8(member) < 3)
            return;
        M.Write(member + 0x9c, from.AsSpan(0, T6PartyDatagram.NetadrSize));
        M.W32(member + 8, PNow());
        int ack = PartyNet_Atoi(PartyNet_Arg(argv, 1));
        M.W32(member + 0x10, ack);
        if (ack == M.I32(party + 0x9534))
            M.W32(member + 4, PartyHost_GenerateClientBitfield(party));
    }

    static uint PartyHost_GenerateClientBitfield(uint party)
    {
        uint bits = 0;
        for (int i = 0; i < 0x12; ++i)
            if (M.U8(Member(party, i)) >= 3)
                bits |= 1u << i;
        return bits;
    }

    // [t6mp 005747a0, recomp-unproven 00505ab0] PartyHost_HandleHeartbeatAck ("pha"): not hosting -> ignore (retail may answer "newlobby" for a matchmaking lobby);
    // else PartyHost_MarkPacketReceivedForClients: the members at that address get lastPacketTime = now. (A running server answers
    // with PartyHost_SendGo: O7; for the game lobby PartyMigrate_HostRead: migration disabled.)
    static void PartyHost_HandleHeartbeatAck(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        if (M.I32(party + 0x9584) == 0)
        {
            PartyNet_Log("Received party heartbeat ack but we are not the host");
            return;
        }
        for (int i = 0; i < 0x12; ++i)
        {
            uint m = Member(party, i);
            if (M.U8(m) >= 2 && T6PartyDatagram.SameAddress(M.Bytes(m + 0x9c, T6PartyDatagram.NetadrSize), from))
                M.W32(m + 8, PNow());
        }
    }

    // [t6mp 0056e670, recomp-unproven 00505a20] PartyHost_HandleEchoRequest ("echoreq <token>"): not hosting -> ignore; else "%iechoreply <token>" with party id 2.
    static void PartyHost_HandleEchoRequest(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg;
        if (M.I32(party + 0x9584) == 0)
            return;
        var datagram = PartyNet_Datagram();
        if (datagram == null)
            return;
        var reply = new T6PartyMsg();
        reply.WriteString("2echoreply " + PartyNet_Arg(argv, 1));
        datagram.Send(from, reply.Bytes);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 00571ef0, recomp-unproven 00507390] PartyHost_HandleClientDisconnect ("dis"): party_systemActive != 1 -> ignore; not hosting -> ignore; no member at the
    // address -> ignore; else "%s (slot %i) sent us a disconnect message", PartyHost_RemovePlayer(party, slot, false, "") and
    // PartyHost_CloseDWConnectionOnDvar (party_disconnectPlayerOnRemoval: here the connection closes after the grace period).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_HandleClientDisconnect(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        if (M.I32(party + 0x9590) != 1)
            return;
        if (M.I32(party + 0x9584) == 0)
        {
            PartyNet_Log("Received disconnect but we are not the host");
            return;
        }
        int slot = PartyNet_FindMember(party, from);
        if (slot < 0)
        {
            PartyNet_Log("Received party disconnect from unknown address");
            return;
        }
        PartyNet_Log($"slot {slot} sent us a disconnect message");
        PartyHost_RemovePlayer(party, slot, false, "");
        if (DvarBoolOr("party_disconnectPlayerOnRemoval", true))
            PartyNet_RemovePeer(party, from);
    }

    // [t6mp 00572040, recomp-unproven 00507740] PartyHost_HandleClientLeaderDisconnect ("leaderdis"): a private party's leader leaves the game lobby: when it brought
    // others (a subparty with more than one member) every other present member gets "%ileaderleft" + the leader's xuid (int64), then the
    // leader is disconnected as by "dis". [recomp-unproven] the subparty is approximated by members sharing the leader's subpartyIndex.
    static void PartyHost_HandleClientLeaderDisconnect(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        int slot = PartyNet_FindMember(party, from);
        if (slot < 0)
        {
            PartyNet_Log("Received party disconnect from unknown address");
            return;
        }
        uint leader = Member(party, slot);
        int group = M.I32(leader + 0x1c);
        int together = 0;
        for (int i = 0; i < 0x12; ++i)
            if (i != slot && M.U8(Member(party, i)) >= 3 && M.I32(Member(party, i) + 0x1c) == group)
                ++together;
        if (together > 0)
        {
            var payload = new T6PartyMsg();
            payload.WriteInt64((long)MemberXuid(leader));
            for (int i = 0; i < 0x12; ++i)
            {
                if (i == slot || M.U8(Member(party, i)) <= 2 || Party_MemberIsLocal_desc(Member(party, i)))
                    continue;
                PartyNet_SendMsg(party, PartyNet_MemberAddress(party, i), "leaderleft", payload);
            }
        }
        PartyHost_HandleClientDisconnect(party, controller, from, msg, argv);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 0056ea20, recomp-unproven 00506f30] PartyHost_HandleMemberMsg ("member" + Party_WriteMember data): a member's updated info. party_systemActive != 1 or
    // not hosting -> ignore; no member at the address -> ignore; Party_ReadMember(..., delta = true) into the slot; the xuid stays the
    // old one ("tried to change their XUID": warning); PartyHost_MemberInfoChanged. [recomp-unproven] the clan-tag validation is not ported.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_HandleMemberMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = argv;
        if (M.I32(party + 0x9590) != 1 || M.I32(party + 0x9584) == 0)
            return;
        int slot = PartyNet_FindMember(party, from);
        if (slot < 0)
        {
            PartyNet_Log("Received member msg from unknown address");
            return;
        }
        uint member = Member(party, slot);
        ulong xuid = MemberXuid(member);
        byte[] keep = M.Bytes(member, 0x148).ToArray();
        T6PartyMemberCodec.Read(M, member, msg);
        if (msg.Overflowed)
        {
            M.Write(member, keep);
            return;
        }
        // The host owns the fields the wire cannot be trusted with (xuid, address, status, bookkeeping).
        if (MemberXuid(member) != xuid)
            PartyNet_Log("Client tried to change their XUID on us in a member message!");
        SetMemberXuid(member, xuid);
        M.Write(member, keep.AsSpan(0, 0x1c));    // status, ackedMembers, packet / heartbeat / ack times, challenge
        M.Write(member + 0x9c, keep.AsSpan(0x9c, 0x14));
        PartyHost_PacketMemberChanged(party, slot);
    }

    // [t6mp 0056f020, recomp-unproven 00507d20] / 00507e30 profile / profilesack: the member profile DDL sharing is not part of the port's party (the profile packets
    // are acknowledged without storing: NOT RETAIL, the profile is the member's own local data).
    static void PartyHost_HandleProfileMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg;
        if (M.I32(party + 0x9584) == 0 || PartyNet_FindMember(party, from) < 0)
            return;
        PartyNet_Send(party, from, "profileack " + PartyNet_Atoi(PartyNet_Arg(argv, 1)));
    }

    static void PartyHost_HandleProfilesAckMsg(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = party; _ = controller; _ = from; _ = msg; _ = argv;
    }

    // [S table, B-unproven body] 00508010 / 00508070: a proposed gamestate / kick: validated (hosting, known member) and otherwise ignored.
    static void PartyHost_HandleProposedGamestate(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        if (M.I32(party + 0x9584) == 0 || PartyNet_FindMember(party, from) < 0)
            PartyNet_Log("Received proposed gamestate but not hosting / from an unknown address");
    }

    static void PartyHost_HandleProposedKick(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        if (M.I32(party + 0x9584) == 0 || PartyNet_FindMember(party, from) < 0)
            PartyNet_Log("Received proposed kick but not hosting / from an unknown address");
    }

    // [recomp-unproven] 005088f0 PartyHost_HandleChallenge ("serverchallenge <n>", PC): the member at the address with serverchallenge 0 or equal to n:
    // serverchallenge = 0 and "%ichallengeack" back. The port never sets a serverchallenge (the transport authenticates, NOT RETAIL), so
    // a known member always gets the ack.
    static void PartyHost_HandleChallenge(uint party, int controller, byte[] from, T6PartyMsg msg, string[] argv)
    {
        _ = controller; _ = msg; _ = argv;
        int slot = PartyNet_FindMember(party, from);
        if (slot < 0)
            return;
        PartyNet_Send(party, PartyNet_MemberAddress(party, slot), "challengeack");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 00500600 PartyHost_RemovePlayer(party, slot, sendEndParty, reason): a member with status > 2: with sendEndParty "%iendparty
    // <reason>" is sent (twice); the player is removed from the partyToNotify host party; the session user is unregistered (the engine
    // session membership of a remote user is its own, D2); ClearMember (004fce60: member 0x148 and league data 0xe8 zeroed);
    // PartyHost_MemberInfoChanged.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_RemovePlayer(uint party, int slot, bool sendEndParty, string reason)
    {
        uint member = Member(party, slot);
        byte status = M.U8(member);
        if (status > 2)
        {
            if (sendEndParty && !Party_MemberIsLocal_desc(member))
                PartyNet_Send(party, PartyNet_MemberAddress(party, slot), "endparty " + reason, default, 2);
            uint notify = M.U32(party + 0x9624);
            if (notify != 0 && M.I32(notify + 0x9584) != 0 && M.I32(notify + 0x958c) != 0)
            {
                int other = Party_FindMemberByXUID(notify, MemberXuid(member));
                if (other >= 0)
                    PartyHost_RemovePlayer(notify, other, false, "");
            }
        }
        foreach (uint session in new[] { M.U32(party), M.U32(party + 4) })
        {
            if (session == 0 || M.U8(session + 8) == 0)
                continue;
            uint user = SessionUser(session, slot);
            M.W8(user, 0);
            M.W32(user + 8, 0);
            M.W32(user + 0xc, 0);
        }
        MemZero(member, 0x148);
        MemZero(party + 0x6798 + (uint)slot * 0xe8, 0xe8);
        PartyHost_PacketMemberChanged(party, slot);
    }

    // [recomp-unproven] 005003a0 PartyHost_KickPlayer(party, slot, reason): a member with status > 2 gets "%ikicked <reason>" (twice), then the member is
    // removed without an end-party (RemoveAllPartyMembersAtSlotAddress 00500530: every member at that address). NOT RETAIL (D2): the user
    // also leaves the engine session of the party and its connection closes after the grace period.
    public static void PartyHost_KickPlayer(uint party, int slot, string reason)
    {
        uint member = Member(party, slot);
        if (M.U8(member) <= 2)
            return;
        byte[] adr = PartyNet_MemberAddress(party, slot);
        if (!Party_MemberIsLocal_desc(member))
            PartyNet_Send(party, adr, "kicked " + reason, default, 2);
        for (int i = 0; i < 0x12; ++i)
            if (M.U8(Member(party, i)) >= 2 && T6PartyDatagram.SameAddress(M.Bytes(Member(party, i) + 0x9c, T6PartyDatagram.NetadrSize), adr))
                PartyHost_RemovePlayer(party, i, false, "");
        PartyNet_RemovePeer(party, adr);
    }

    // [recomp-unproven] 00500530 / "endparty": the host ends the party: every non-local present member gets "endparty <reason>" (twice) and is removed.
    public static void PartyHost_EndParty(uint party, string reason)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) <= 2 || Party_MemberIsLocal_desc(member))
                continue;
            byte[] adr = PartyNet_MemberAddress(party, i);
            PartyHost_RemovePlayer(party, i, true, reason);
            PartyNet_RemovePeer(party, adr);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Party state: [recomp-unproven] 00502690 PartyHost_WritePartyState(party, destSlot, msg) writes (in this order, the BigLong / BigShort calls and the
    // MSG_WriteString count confirmed by call counts in the image): BigLong 0x1ad225 [S constant], BigLong partyStateChangeTime,
    // sessionID (8), hostAddress (0x25), keyExchangeKey (16), byte sessionModeState, BigShort gameModeState, byte playlistId, [partyId 0:
    // PartyMigrate_HostWrite], BigLong uiState, BigLong uiEvent, session nonce (8), BigLong (flags & ~1), byte lobbyFlags, BigLong
    // gameStartTime - now (clamped >= 0), BigLong interEndTime - now, byte (slots), byte (slots), byte hostNum, 2 bits indexBits, bits
    // and eight strings of dvars (map, gametype ...), then PartyHost_WritePartyStateMembers 00502540.
    // This port writes the fields up to hostNum [B-unproven order] and NOT RETAIL omits the migration block, the vote bits and the
    // eight dvar strings (the client keeps its own ui_ dvars; the map / gametype reach it through "go", O7), then the member list.
    // ---------------------------------------------------------------------------------------------------------------
    internal const int PartyStateVersion = 0x1ad225;

    static void PartyHost_WritePartyState(uint party, int destSlot, T6PartyMsg msg)
    {
        uint session = M.U32(party);
        int now = PNow();
        msg.WriteBigLong(PartyStateVersion);
        msg.WriteBigLong(M.I32(party + 0x9534));
        msg.WriteBytes(session != 0 ? M.Bytes(session + 9, 8) : new byte[8]);
        msg.WriteBytes(session != 0 ? M.Bytes(session + 0x11, 0x25) : new byte[0x25]);
        msg.WriteBytes(session != 0 ? M.Bytes(session + 0x36, 0x10) : new byte[0x10]);
        msg.WriteByte((byte)E.sessionModeState);
        msg.WriteBigShort((ushort)E.gameModeState);
        msg.WriteByte(0);
        msg.WriteBigLong(M.I32(party + 0x9544));
        msg.WriteBigLong(0);
        msg.WriteBytes(session != 0 ? M.Bytes(session + 0x48, 8) : new byte[8]);
        msg.WriteBigLong(session != 0 ? M.I32(session + 0x58) & ~1 : 0);
        msg.WriteByte(M.U8(party + 0x9620));
        msg.WriteBigLong(Math.Max(0, M.I32(party + 0x9604) - now));
        msg.WriteBigLong(Math.Max(0, M.I32(party + 0x960c) - now));
        msg.WriteByte(session != 0 ? M.I32(session + 0x54) : 0);
        msg.WriteByte(session != 0 ? M.I32(session + 0x50) : 0);
        msg.WriteByte(HostNum(party));
        PartyHost_WritePartyStateMembers(party, destSlot, msg);
    }

    // [recomp-unproven] 00502540 PartyHost_WritePartyStateMembers (via the member loop of the image): per slot one presence bit (status >= 3); a present
    // member then one bit "data follows" (its ackedMembers bit for the destination is clear) and Party_WriteMember.
    static void PartyHost_WritePartyStateMembers(uint party, int destSlot, T6PartyMsg msg)
    {
        uint acked = M.U32(Member(party, destSlot) + 4);
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3)
            {
                msg.WriteBit(false);
                continue;
            }
            msg.WriteBit(true);
            if ((acked & (1u << i)) == 0)
            {
                msg.WriteBit(true);
                T6PartyMemberCodec.Write(M, member, msg);
            }
            else
            {
                msg.WriteBit(false);
            }
        }
    }

    /// <summary>Bytes of one pseg segment's data. NOT RETAIL: retail's 0x4b0 (1200) plus its header does not fit one fake / engine datagram of 1200.</summary>
    internal static int PartyStateSegmentSize => T6RetailWire.Enabled ? T6RetailPartyPackets.SegmentBytes : 1000;

    // [recomp-unproven] 005036f0 PartyHost_SendPartyStateToPlayer(party, slot): the state is written (buffer 0x1c20), the member's lastHeartbeatTime
    // (+0xc) = now, stateSequenceNumber (+0x9538) + 1, then it is cut into segments of PartyStateSegmentSize bytes, each a packet
    // "%ipseg" + byte segment, BigLong sequence, BigLong total size, BigShort offset, BigShort size, data [S layout]. A send that
    // fails (no route) removes the member (retail WSAEHOSTUNREACH arm). At most six segments (PartyStatePacket_s[6]).
    static void PartyHost_SendPartyStateToPlayer(uint party, int slot)
    {
        uint member = Member(party, slot);
        if (M.U8(member) < 3 || Party_MemberIsLocal_desc(member))
            return;
        var state = new T6PartyMsg(0x1c20);
        PartyHost_WritePartyState(party, slot, state);
        ReadOnlySpan<byte> data = state.Bytes;
        PartyNet_Log($"partystate for slot {slot}: msg.cursize = {data.Length}");
        M.W32(member + 0xc, PNow());
        int sequence = M.I32(party + 0x9538) + 1;
        M.W32(party + 0x9538, sequence);
        int segments = (data.Length + PartyStateSegmentSize - 1) / PartyStateSegmentSize;
        if (segments > 6 || data.Length > 0x1c20)
        {
            PartyNet_Log($"party state of {data.Length} bytes needs more than six segments: not sent");
            return;
        }
        byte[] adr = PartyNet_MemberAddress(party, slot);
        for (int i = 0; i < segments; ++i)
        {
            int offset = i * PartyStateSegmentSize;
            int size = Math.Min(PartyStateSegmentSize, data.Length - offset);
            var packet = new T6PartyMsg(size + 32);
            packet.WriteString(PartyId(party).ToString() + "pseg");
            packet.WriteByte(i);
            packet.WriteBigLong(sequence);
            packet.WriteBigLong(data.Length);
            packet.WriteBigShort(offset);
            packet.WriteBigShort(size);
            packet.WriteBytes(data.Slice(offset, size));
            var datagram = PartyNet_Datagram();
            // Retail wire: NET_OutOfBandData framing (FF FF FF FF); the segment body is the same sequence (little endian, 0x4b0 bytes per segment).
            if (datagram == null || !datagram.Send(adr, T6RetailWire.Enabled ? T6PartyRetail.FrameOob(packet.Bytes) : packet.Bytes))
            {
                PartyNet_Log($"could not talk to party client {slot}");
                PartyHost_RemovePlayer(party, slot, false, "");
                return;
            }
        }
    }

    // [recomp-unproven] 00503de0 PartyHost_SendPartyStates(party): every present, non-loopback member whose lastHeartbeatTime is older than 500 ms and
    // whose lastPartyStateAck differs from partyStateChangeTime gets its state again.
    static void PartyHost_SendPartyStates(uint party)
    {
        int now = PNow();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) > 2 && M.I32(member + 0xa4) != T6PartyDatagram.NetadrTypeLoopback &&
                now - M.I32(member + 0xc) > PN.HeartbeatMs && M.I32(member + 0x10) != M.I32(party + 0x9534))
                PartyHost_SendPartyStateToPlayer(party, i);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [recomp-unproven] 005042c0 PartyHost_SendHeartbeats(party): (not in session-mode 2 with 017f7320 == 2: a menu state the port does not have)
    // PartyHost_SendPartyStates, then every present (>= 3) member whose address type is not 2 (loopback) and whose lastHeartbeatTime
    // (+0xc) is older than 500 ms gets "%iph" (+ PartyMigrate_HostWrite for partyId 0: migration disabled) and lastHeartbeatTime = now.
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_SendHeartbeatsPackets(uint party)
    {
        PartyHost_SendPartyStates(party);
        int now = PNow();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3 || M.I32(member + 0xa4) == T6PartyDatagram.NetadrTypeLoopback || now - M.I32(member + 0xc) <= PN.HeartbeatMs)
                continue;
            PartyNet_Send(party, PartyNet_MemberAddress(party, i), "ph");
            M.W32(member + 0xc, now);
        }
    }

    // [recomp-unproven] 005022a0 PartyHost_TimeoutMembers(party, controller): every member with status 2, or above 2 and not loopback, is timed out when
    // now - lastPacketTime exceeds its limit (status 2: 0x1388 = 5000 ms [recomp-unproven]; present: the dvar party_clientTimeout, in ms) -- "Party
    // member %s timed out", PartyHost_RemovePlayer(party, slot, true, "EXE_TIMEDOUT") [S string] -- or, when lastPartyStateAck (+0x10)
    // is not positive, clears allAcked. allAcked with initialAckComplete (+0x955e) clear sets it.
    static void PartyHost_TimeoutMembersPackets(uint party, int controller)
    {
        bool allAcked = true;
        int now = PNow();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            byte status = M.U8(member);
            if (status < 2 || (status > 2 && Party_MemberIsLocal_desc(member)))
                continue;
            int limit = status == 2 ? 5000 : DvarIntOr("party_clientTimeout", 10000);
            if (now - M.I32(member + 8) > limit)
            {
                PartyNet_Log($"[{i}] Party member {MemberName(member)} timed out");
                PartyHost_RemovePlayer(party, i, true, "EXE_TIMEDOUT");
                continue;
            }
            if (M.I32(member + 0x10) <= 0)
                allAcked = false;
        }
        if (allAcked && M.U8(party + 0x955e) == 0)
        {
            M.W8(party + 0x955e, 1);
            if (D.Dvar_FindVar("ui_gametype"u8) != null)
                PartyUI_UpdateStatus(controller);
        }
    }

    // [R] t6mp 007f6670 (called by PartyHost_SortParty): the member (0x148) and its league data move from slot <from> to the empty slot <to>;
    // hostNum follows when it was the host; the session users move with it and every member's acked bits are dropped (the slot numbers
    // the clients know changed). The states follow through the caller.
    static void PartyHost_MoveMember_NotRetail(uint party, int from, int to)
    {
        MemCopy(Member(party, to), Member(party, from), 0x148);
        MemZero(Member(party, from), 0x148);
        MemCopy(party + 0x6798 + (uint)to * 0xe8, party + 0x6798 + (uint)from * 0xe8, 0xe8);
        MemZero(party + 0x6798 + (uint)from * 0xe8, 0xe8);
        foreach (uint session in new[] { M.U32(party), M.U32(party + 4) })
        {
            if (session == 0 || M.U8(session + 8) == 0)
                continue;
            MemCopy(SessionUser(session, to), SessionUser(session, from), 0x48);
            MemZero(SessionUser(session, from), 0x48);
        }
        if (HostNum(party) == from)
            M.W32(party + 0x94a0, to);
        for (int i = 0; i < 0x12; ++i)
            M.W32(Member(party, i) + 4, 0);
        PartyHost_BumpStateChangeTime(party);
    }

    // [S names] 004ef760 Party_ReAddAllPlayers (-> _Internal 004ef620) / t6mp 0059e300: every present member that is not local is registered in
    // the party's session and presence session again (Session_RegisterRemotePlayer 006593c0 with its address, NAT type and invited flag).
    // Only the host holds the addresses (a client's copies have none): a client re-registers nothing.
    static void PartyHost_ReRegisterRemoteMembers(uint party)
    {
        if (M.I32(party + 0x9584) == 0)
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3 || Party_MemberIsLocal_desc(member))
                continue;
            ulong xuid = MemberXuid(member);
            foreach (uint session in new[] { M.U32(party), M.U32(party + 4) })
            {
                if (session == 0 || M.U8(session + 8) == 0 || Session_FindRegisteredUser(session, xuid) == i)
                    continue;
                Session_RegisterRemotePlayer(0, session, xuid, M.U8(member + 0x24) != 0, i, M.I32(member + 0x30),
                                             M.Bytes(member + 0x9c, T6PartyDatagram.NetadrSize));
            }
        }
    }

    static string MemberName(uint member)
    {
        int n = 0;
        while (n < 0x20 && M.U8(member + 0x40 + (uint)n) != 0)
            ++n;
        return Encoding.Latin1.GetString(M.Bytes(member + 0x40, n));
    }
}
