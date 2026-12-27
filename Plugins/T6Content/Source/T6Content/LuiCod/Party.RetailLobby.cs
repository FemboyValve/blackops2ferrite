using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// Retail wire (T6RetailWire.Enabled): what a retail client does in a public lobby besides psack / pha, and a log of what the host publishes.
//
//   CL_PartyClient_UpdateLocalClient (t6mp PC 00434fb0; recomp Game/Client/src/PC/cl_party_pc/cl_party_frame.cpp:1460-1490) and CL_PartyClient_SendMember (:1437-1454):
//   every party_maxMemberUpdateInterval (clamped by the party's own interval and party_minMemberUpdateInterval) the client rebuilds its member (Party_UpdateLocalClient 006599e0) on a
//   COPY; when it differs from the host's roster entry the changed fields go to the host as "%imember" (a set bit, then per field a flag bit and the field: Party_WriteMemberField
//   004f1cf0), the interval grows by party_memberUpdateBackoffRate, else it shrinks by it. The host's returned roster stays authoritative: nothing is stored locally.
//   Not ported: Party_UpdateTeamSwitch, the party_vetoPassed veto reset, CL_SendVoiceTestPackets (voice).
//
//   lobbyFlags (recomp cl_party_frame.cpp:255-290 CL_PartyHost_ClientsAreReady, :337-400 PreMatch, PartyHost_UpdatePlayerHiding): bit 0 = the host is busy (party_editingsettings or a
//   modifySession task in progress: it toggles at every session modify), bit 1 = hidden (fewer than party_matchedPlayerCount members); (lobbyFlags & 0xfc) is the lobby state: 4 waiting
//   for the start condition, 0x10 counting down to the match (gameStartTime), 0x20 after the match. The host leaves state 4 only when PartyHost_ShouldAutoStart holds:
//   members >= party_minplayers, not busy, Party_EnoughClientsAreReady (members' isReady fraction when party_readyPercentRequired > 0), teams ready when teamBased, and
//   (readyPercentRequired > 0 and not party_readyAllowOnlyLocalPlayers: not only local members). So 0x4 / 0x5 toggling is the host's own session modify, not a client fault.
// ============================================================================

internal static partial class LuiCodParty
{
    /// <summary>The retail member update (see the banner). Called from <c>PartyClient_Frame</c> while in the lobby as a client.</summary>
    static bool s_memberUpdateTrapped;

    static void PartyRetail_UpdateLocalClient(uint party, int controller)
    {
        if (controller != 0 || E.liveXuid == 0 || s_memberUpdateTrapped)
            return;
        int slot = Party_FindMemberByXUID(party, E.liveXuid);
        if (slot < 0)
            return;
        int now = PNow();
        int interval = DvarIntOr("party_maxMemberUpdateInterval", 5000);
        int own = M.I32(party + 0x9580);                   // memberUpdateInterval[controller]
        if (own < interval)
            interval = own;
        int minimum = DvarIntOr("party_minMemberUpdateInterval", 200);
        if (minimum > interval)
            interval = minimum;
        if (now - M.I32(party + 0x957c) > interval)       // lastMemberUpdateTime[controller]
        {
            uint mark = Hks.Hks.CStackMark();
            try
            {
                uint copy = Hks.Hks.CStackAlloc(0x148);
                MemCopy(copy, Member(party, slot), 0x148);
                Party_UpdateLocalClient(party, controller, slot, copy);
                float rate = DvarFloatOr("party_memberUpdateBackoffRate", 2.0f);
                var payload = new T6PartyMsg();
                if (T6PartyMemberCodec.WriteDelta(M, Member(party, slot), copy, payload))
                {
                    PartyNet_Send(party, M.Bytes(party + 0x9430, T6PartyDatagram.NetadrSize), "member", payload.Bytes);
                    M.W32(party + 0x9494, PNow());          // currentHost.lastPacketSentTime
                    M.W32(party + 0x957c, PNow());
                    interval = (int)(interval * rate);
                    PartyNet_Log($"retail member update sent ({payload.Bytes.Length} bytes), next interval {interval} ms");
                }
                else
                {
                    interval = (int)(interval / rate);
                }
            }
            catch (HksTrapException trap)
            {
                if (!s_memberUpdateTrapped)
                {
                    s_memberUpdateTrapped = true;
                    PartyNet_Log("retail member update: Party_UpdateLocalClient trapped (" + trap.Message + "); updates stay off");
                }
            }
            finally
            {
                Hks.Hks.CStackRelease(mark);
            }
        }
        M.W32(party + 0x9580, interval);
    }

    /// <summary>Every field of a member the host checks or publishes, as text (our own entry in the roster).</summary>
    static string PartyRetail_DescribeMember(uint member)
    {
        string Hex(uint address, int length) => Convert.ToHexString(M.Bytes(address, length));
        var sb = new StringBuilder();
        sb.Append($"status {M.U8(member)} subparty {M.I32(member + 0x1c)} invited {M.U8(member + 0x24)} headset {M.U8(member + 0x25)} voiceLive {M.U8(member + 0x26)}/{M.U8(member + 0x27)} ");
        sb.Append($"loadedDemo {M.U8(member + 0x28)} ready {M.U8(member + 0x29)} guest {M.U8(member + 0x2a)} splitscreen {M.U8(member + 0x2b)} conn {M.I32(member + 0x2c)} nat {M.I32(member + 0x30)} ");
        sb.Append($"xuid {MemberXuid(member):x} name '{Encoding.Latin1.GetString(MemCStrBytes(member + 0x40, 0x20))}' emblem {M.I32(member + 0x64)} clan '{Encoding.Latin1.GetString(MemCStrBytes(member + 0x8c, 5))}' ");
        sb.Append($"affinity 0x{M.U32(member + 0x98):x} mapPacks 0x{M.U32(member + 0xd8):x} privateParty {Hex(member + 0xdc, 8)} rank {M.I32(member + 0xe4)} prestige {M.I32(member + 0xe8)} deaths {M.I32(member + 0xec)} ");
        sb.Append($"skill {M.F32(member + 0xf0):0.###} team {M.I32(member + 0xf8)} score {M.I32(member + 0x108)} vetoedMap {M.I32(member + 0x10c)} download {M.I32(member + 0x110)}% readyForPlayback {M.U8(member + 0x114)} ");
        sb.Append($"maxPing {M.I32(member + 0x118)} special 0x{M.U32(member + 0x11c):x} clanTag {M.I32(member + 0x120)} voiceBits 0x{M.U32(member + 0x124):x} leagueTeam {Hex(member + 0x128, 8)} leagueMembers {M.I32(member + 0x130)} ");
        sb.Append($"searchStartUTC {M.I32(member + 0x134)} uploadBw {M.I32(member + 0x138)} probation {M.U8(member + 0x13c)} recentEntries {M.U8(member + 0x13d)},{M.U8(member + 0x13e)},{M.U8(member + 0x13f)} ");
        sb.Append($"platformAddr {Hex(member + 0xb0, 0x25)}");
        return sb.ToString();
    }

    static byte[] MemCStrBytes(uint address, int max)
    {
        var bytes = M.Bytes(address, max).ToArray();
        int end = Array.IndexOf(bytes, (byte)0);
        return end >= 0 ? bytes[..end] : bytes;
    }

    /// <summary>
    /// Logs (INFO) the parsed party state: the countdown (begin / end relative to now), uiState, lobbyFlags with its meaning, the member count and ready count, the start-condition inputs the
    /// client knows, and OUR entry as the host published it; every member line when the roster changed (and one line every 30 states).
    /// </summary>
    static void PartyRetail_LogState(uint party, int controller)
    {
        var side = Side(party);
        var h = side.RetailHeader;
        if (h == null)
            return;
        ++side.RetailStates;
        int members = 0, ready = 0;
        var lines = new StringBuilder();
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3)
                continue;
            ++members;
            if (M.U8(member + 0x29) != 0)
                ++ready;
            lines.Append($"\n    slot {i}: team {M.I32(member + 0xf8)} subparty {M.I32(member + 0x1c)} ready {M.U8(member + 0x29)} guest {M.U8(member + 0x2a)} rank {M.I32(member + 0xe4)} xuid {MemberXuid(member):x} '{Encoding.Latin1.GetString(MemCStrBytes(member + 0x40, 0x20))}'");
        }
        int ownSlot = E.liveXuid != 0 ? Party_FindMemberByXUID(party, E.liveXuid) : -1;
        string own = ownSlot >= 0 ? $"slot {ownSlot}: {PartyRetail_DescribeMember(Member(party, ownSlot))}" : "NOT IN THE ROSTER (the host has no member with our xuid)";
        string digest = $"{members}/{ready}/{h.LobbyFlags}/{h.UiState}/{own}";
        if (digest == side.RetailStateDigest && side.RetailStates % 30 != 1)
            return;
        bool changed = digest != side.RetailStateDigest;
        side.RetailStateDigest = digest;
        int lobbyFlags = h.LobbyFlags;
        PartyNet_Log($"retail party state #{side.RetailStates}: members {members} ready {ready} party_minplayers {DvarIntOr("party_minplayers", 0)} party_readyPercentRequired {DvarFloatOr("party_readyPercentRequired", 0f):0.##} " +
            $"lobbyFlags 0x{lobbyFlags:x} (state 0x{lobbyFlags & 0xfc:x}: {((lobbyFlags & 0xfc) switch { 4 => "waiting for the start condition", 0x10 => "counting down to the match", 0x20 => "after the match", _ => "other" })}, busy {lobbyFlags & 1}, hidden {(lobbyFlags >> 1) & 1}) " +
            $"uiState {h.UiState} uiEvent {h.UiEvent} gameStartIn {(h.GameStartRelativeMs > 0 ? h.GameStartRelativeMs.ToString() : "none")} ms interEndIn {(h.InterEndRelativeMs > 0 ? h.InterEndRelativeMs.ToString() : "none")} ms " +
            $"slots {h.PublicSlots}+{h.PrivateSlots} hostNum {h.HostNum} teamBased {h.TeamBased} allowedTeams 0x{h.AllowedTeams:x} voteState {h.VotePossible}/{h.PreviousMapVoted}/{h.VetoPassed} " +
            $"mapPacks 0x{h.MapPackFlags:x} entries [{string.Join(",", h.LastEntries)}] gametypeSettings {h.GametypeSettings.Length} bytes\n  our entry {own}" + (changed ? lines.ToString() : ""));
    }
}
