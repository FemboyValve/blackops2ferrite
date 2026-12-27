using System.Text;

namespace T6.Content.LuiCod;

// ============================================================================
// Retail wire (T6RetailWire.Enabled): PartyClient_ParsePartyStateHeaderData 004f2fd0 (recomp Engine/src/CIL_library/source_part89.cpp:1781-2464) over the reassembled retail
// party state. The Ferrite wire's header (Party.PacketsClient.cs, "version 0x1ad225") is not retail's: the first long of a retail state is the HOST'S CHANGELIST, not a
// version to refuse, which made every retail state "party state version mismatch" and the join time out.
//
// The wire reader is PartyRetailWire.cs (T6RetailPartyState.ReadHeader + ReadLobbyTail). What is applied here (the memory half): the session / host info, the slot counts,
// uiState, lobbyFlags, the begin / end times, the host number, the playlist entries (lastEntries, then Playlist_RunRules / Party_CheckPlaylistRules, online play), the map /
// game type overrides, the lobby's map packs. NOT ported: the migration nominees (migration is disabled), the presence session, Session_StartClient (the plugin joined the
// session), the probation / ban checks, the gametype settings DDL (the zlib bytes are read and dropped).
// ============================================================================
internal static partial class LuiCodParty
{
    static bool PartyClient_ParsePartyStateHeaderData_Retail(uint party, int controller, T6PartyMsg s, byte[] from)
    {
        _ = from;
        var side = Side(party);
        int partyId = M.I32(party + 0x95c4);
        var h = T6RetailPartyState.ReadHeader(s, partyId);
        if (h == null)
        {
            PartyNet_Log("retail party state: the header could not be read (truncated)");
            return false;
        }
        if (partyId == 0 && !T6RetailPartyState.ReadLobbyTail(s, h, E.gameModeState, E.sessionModeState))
        {
            PartyNet_Log("retail party state: the lobby tail could not be read (truncated or an unsupported game mode)");
            return false;
        }
        int now = PNow();
        PartyNet_Log($"retail party state: host changelist {h.HostChangelist} change time {h.PartyStateChangeTime} partyId {partyId} lobbyFlags 0x{h.LobbyFlags:x} slots {h.PublicSlots}+{h.PrivateSlots} hostNum {h.HostNum} mapPacks 0x{h.MapPackFlags:x}");
        side.LastPartyStateTime = h.PartyStateChangeTime;
        side.RetailHeader = h;
        uint session = M.U32(party);
        if (session != 0)
        {
            M.Write(session + 9, h.SessionId);
            M.Write(session + 0x11, h.HostAddress);
            M.Write(session + 0x36, h.KeyExchangeKey);
            M.Write(session + 0x48, h.SessionNonce);
            M.W32(session + 0x58, h.SessionFlags);
            M.W32(session + 0x54, h.PublicSlots);
            M.W32(session + 0x50, h.PrivateSlots);
        }
        // currentHost.sessionInfo (+0x9444, 0x3d bytes): id, host address, key.
        M.Write(party + 0x9444, h.SessionId);
        M.Write(party + 0x944c + 0, h.HostAddress);
        M.Write(party + 0x9444 + 0x2d, h.KeyExchangeKey);
        M.W32(party + 0x9498, h.PrivateSlots);
        M.W32(party + 0x949c, h.PublicSlots);
        M.W32(party + 0x9544, h.UiState);
        M.W8(party + 0x9620, (byte)h.LobbyFlags);
        M.W32(party + 0x9604, h.GameStartRelativeMs > 0 ? now + h.GameStartRelativeMs : 0);
        M.W32(party + 0x960c, h.InterEndRelativeMs > 0 ? now + h.InterEndRelativeMs : 0);
        M.W32(party + 0x94a0, h.HostNum);
        M.W32(party + 0x95a4, h.TeamBased ? 1 : 0);
        if (partyId != 0)
        {
            M.W32(party + 0x95d0, h.MapPackFlags);
            return true;
        }
        if (h.MapOverride is { Length: > 0 } map)
            SetString("ui_mapname"u8, Encoding.Latin1.GetBytes(map));
        if (h.GametypeOverride is { Length: > 0 } gametype)
            SetString("ui_gametype"u8, Encoding.Latin1.GetBytes(gametype));
        if (h.ZombiesStartLocation is { Length: > 0 } startLocation)
            SetString("ui_zm_mapstartlocation"u8, Encoding.Latin1.GetBytes(startLocation));
        M.W32(party + 0x95d0, h.MapPackFlags);
        if (h.LastEntries.Length == 8)
        {
            // 004f3300..: eight entry bytes shift into the party's ring (lastEntries at +0xb2ac, currentEntry +0xb2b4), then the entry's rules run (online play only).
            foreach (byte entry in h.LastEntries)
            {
                uint current = (M.U32(party + 0xb2b4) + 1) & 7;
                M.W32(party + 0xb2b4, current);
                M.W8(party + 0xb2ac + current, entry);
            }
            byte last = M.U8(party + 0xb2ac + M.U32(party + 0xb2b4));
            if (last != 0xff && !Playlist_RunRules(controller, last))
                return false;
            if (!Party_CheckPlaylistRules_desc(controller))
                return false;
        }
        return true;
    }
}

internal static partial class LuiCodParty
{
    /// <summary>A netadr_t as text for the address-mismatch logs: type, ip, port and the user it names on the party channel.</summary>
    static string PartyNet_AddrText(ReadOnlySpan<byte> netadr)
    {
        if (netadr.Length < T6PartyDatagram.NetadrSize)
            return "(short)";
        string user = PartyNet_Datagram() is { } datagram && datagram.TryUserOf(netadr, out var who) ? who.Platform + ":" + who.Text : "unknown user";
        return $"type {BitConverter.ToInt32(netadr.Slice(8, 4))} ip {netadr[0]}.{netadr[1]}.{netadr[2]}.{netadr[3]} port {BitConverter.ToUInt16(netadr.Slice(4, 2))} ({user})";
    }
}
