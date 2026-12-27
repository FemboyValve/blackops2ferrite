using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// Retail public matchmaking, the MEMORY half, behind T6RetailWire.Enabled (Ferrite/T6RetailWire.cs). The pure half (the query, the QoS payload, the attribute names) is
// PartyRetailSearch.cs; the prober state machine they plug into is T6MatchSearch (PartyMatchmaking.cs) and Party.Matchmaking.cs.
//
// Recomp sources (I:/github/BlackOps2, the // ADDR labels are retail t6mp addresses of its recovered sources):
//   Session_SetupMatchMakingQuery 00850ae0 (query inputs)           Game/Client/src/PC/cl_party_pc/cl_session_search.cpp:149-203
//   CallMatchmakingLua 0092eb80 / 0092edf0 (SetupMatchmakingQuery / SetupMatchmakingStage)   Game/Client/src/PC/cl_party_pc/cl_party_matchmaking.cpp:73-110, 132, 154
//   SendJoinRequest 005797e0 ("2joinParty")                         Game/Client/src/PC/cl_party_pc/cl_party_matchmaking.cpp:232-300
//   STATE_ASSOCIATING / STATE_HANDSHAKING of PartyProber_Frame 0057b300   cl_party_matchmaking.cpp:355-380
//   PartyProber_Connect 0050daf0                                    Engine/src/CIL_library/source_part92.cpp:851-885
// ============================================================================

internal static partial class LuiCodParty
{
    /// <summary>The STATE_HANDSHAKING window: no answer within 1000 ms ends the host ("Have not heard from potential host, moving on", cl_party_matchmaking.cpp:370-373).</summary>
    internal const int RetailHandshakeTimeoutMs = 1000;
    /// <summary>The "joinParty" resend interval of STATE_HANDSHAKING (cl_party_matchmaking.cpp:366).</summary>
    internal const int RetailHandshakeResendMs = 100;

    // ---------------------------------------------------------------------------------------------------------------
    // 00850ae0 Session_SetupMatchMakingQuery: the game state the query is built from (cl_session_search.cpp:149-203).
    // ---------------------------------------------------------------------------------------------------------------
    static T6RetailQueryInputs PartyRetail_QueryInputs()
    {
        var ui = LuiCodPlaylists.Ui();
        int playlistId = ui.ValidatedPlaylistId(LuiCodSeam.Print);                 // CurrentPlaylistId 00712c30 -> 00712b90
        var inputs = new T6RetailQueryInputs
        {
            PlaylistId = playlistId,
            DesiredMapPacks = Live_CurrentDesiredLobbyMapPackFlags_desc(playlistId),   // 005649b0
            BaseMapPacks = (E.sessionModeState & 0x10) != 0 ? T6RetailQueryInputs.ZombiesBaseMapPackFlags : T6RetailQueryInputs.BaseMapPackFlags,   // 0055eb80 (MP 6) / t6zm 007a9f30 (ZM 2)
            PlaylistNumberOffset = (E.sessionModeState & 0x10) != 0 ? 1000 : 0,       // t6zm 00851770 / 008512e0 (MP 00678010: identity)
            SearchSessionMapPackFlags = DvarIntOr("searchSessionMapPackFlags", T6RetailQueryInputs.Ignore),
            SearchSessionIgnoreMapPacks = DvarBoolOr("searchSessionIgnoreMapPacks", false),
            PlaylistVersion = unchecked((int)PE.PlaylistVersion),                      // playlist_versionNum 00710000
            SearchEmpty = DvarBoolOr("searchSessionIsEmpty", false),
            ParkingPlaylist = (uint)playlistId < T6Playlists.MaxPlaylists ? ui.Playlists.Playlist(playlistId).ParkingPlaylist : 0,   // 0070f690
            PartyMembers = Party_CountMembersEvenIfInactive(g_partyData),              // PartyNonGuestMemberCount 0055ed90 == 0056b180
            AverageSkill = Party_GetPartyAverageSkill_desc(g_partyData),               // 00564780
            SkillWeight = DvarFloatOr("searchSessionSkillWeight", 0f),
        };
        // m_GEO_1..4 = Live_SetGeographicalRegion 008505e0 (the geolocation service). NOT RETAIL: the port has no geolocation, the tiers are not sent (the retail "ignore" value).
        for (int i = 0; i < 4; ++i)
            inputs.GeoWeight[i] = DvarFloatOr("searchSessionGeo" + (i + 1) + "Weight", 0f);
        return inputs;
    }

    static float DvarFloatOr(string name, float fallback)
    {
        var dvar = D.Dvar_FindVar(name);
        return dvar == null ? fallback : Dvars.Dvar_GetFloat(dvar);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 0092eb80 / 0092edf0 CallMatchmakingLua (cl_party_matchmaking.cpp:73-110): call a global Lua function with the given numbers and return the truthiness of its one result.
    // null = the function does not exist or raised an error (retail raises LUI_Error "Could not find %s global function" / "Error calling %s"): the caller falls back to the
    // Ferrite passes instead of ending the search.
    // ---------------------------------------------------------------------------------------------------------------
    static bool? PartyRetail_CallMatchmakingLua(string function, int argCount, int a, int b)
    {
        uint L = Lui.Lui.LUI_luaVM;
        if (L == 0)
            return null;
        uint top = Hks.Hks.L_top(L);
        try
        {
            Hks.Hks.hks_getfield(L, Hks.Hks.HKS_GLOBALSINDEX, Encoding.ASCII.GetBytes(function));
            uint tag = M.U32(Hks.Hks.L_top(L) - 8) & 0xf;
            if (tag != Hks.Hks.HKS_TIFUNCTION && tag != Hks.Hks.HKS_TCFUNCTION)
            {
                LuiCodSeam.Print($"T6 matchmaking: Could not find {function} global function\n");
                return null;
            }
            Hks.Hks.hks_pushnumber(L, a);
            if (argCount > 1)
                Hks.Hks.hks_pushnumber(L, b);
            if (Hks.Hks.hksi_lua_pcall(L, argCount, 1, 0) != 0)
            {
                string detail = "";
                try
                {
                    uint text = Hks.Hks.hks_tolstring(L, Hks.Hks.L_top(L) - 8, out _);
                    if (text != 0)
                        detail = ": " + Encoding.Latin1.GetString(M.CString(text));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                }
                LuiCodSeam.Print($"T6 matchmaking: Error calling {function}{detail}\n");
                return null;
            }
            uint result = Hks.Hks.L_top(L) - 8;
            uint resultTag = M.U32(result) & 0xf;
            return resultTag != Hks.Hks.HKS_TNIL && (resultTag != Hks.Hks.HKS_TBOOLEAN || M.U32(result + 4) != 0);
        }
        finally
        {
            Hks.Hks.L_settop(L, top);
        }
    }

    /// <summary>
    /// Plugs the retail stage Lua into a search: SetupMatchmakingQuery(controller, searchMode) once at the start (00578bc0 / 00578cd0), SetupMatchmakingStage(controller) before each
    /// stage's find (00850a80, RunSearchStage). searchMode (searchSessionMode_t): a search is 2 when sSessionModeState bit 6 is set else 1 (CL_Live_StartParty_f 005425d0);
    /// the merge of a lobby short of players is 3 (cl_party_matchmaking.cpp:635-646). Off the gate nothing is attached.
    /// </summary>
    static void PartyRetail_AttachSearchHooks(T6MatchSearch search, int controller)
    {
        if (!T6RetailWire.Enabled)
            return;
        int searchMode = search.Mode == T6MatchMode.Merge ? (search.RetailSearchMode != 0 ? search.RetailSearchMode : 3) : (E.sessionModeState & 0x40) != 0 ? 2 : 1;
        search.RetailSetup = () => PartyRetail_CallMatchmakingLua("SetupMatchmakingQuery", 2, controller, searchMode);
        search.RetailStage = () => PartyRetail_CallMatchmakingLua("SetupMatchmakingStage", 1, controller, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 005797e0 SendJoinRequest (cl_party_matchmaking.cpp:232-300): the arguments of the public "2joinParty" request, from the prober's memory and the party to notify.
    //   playlist id: 255 (HOPPER_IGNORE_PLAYLIST) in invite mode (prober mode 3), else s_playlistId; the short after it is the host's QoS ping (0 in invite mode or when negative).
    //   With a notification party we host with subparties (and members): one subparty of players (partyId 1: skill = average skill x members) or every subparty (count, searchStartUTC,
    //   skill); the xuids are the members with status 3; else one subparty of one player and our own xuid.
    // Not ported: partyprober_chanceToFailSend (a debug dvar), the local split-screen players count (0 in the front end).
    // ---------------------------------------------------------------------------------------------------------------
    internal static T6RetailPartyPackets.JoinPartyArgs PartyRetail_JoinRequestArgs(int netcode, int msgChecksum)
    {
        uint prober = s_partyProber;
        int mode = M.I32(prober + 0x1db4);
        uint notify = M.U32(prober + 0x1dc4);                       // partyToNotify
        int searchStartUtc = M.I32(prober + 0x1dd8);
        int ping = -1;
        if (PM.Search is { } search && search.HostIndex >= 0 && search.HostIndex < search.Prober.HostCount)
            ping = search.Prober.Hosts[search.HostIndex].Ping;
        var args = new T6RetailPartyPackets.JoinPartyArgs
        {
            Netcode = netcode,
            MsgChecksum = msgChecksum,
            PlaylistVersion = unchecked((int)PE.PlaylistVersion),
            PlaylistId = mode == 3 ? (byte)255 : (byte)LuiCodPlaylists.Ui().Playlists.SelectedPlaylistId,
            HostSlot = (short)(mode == 3 || ping < 0 ? 0 : ping),
        };
        args.Subparties.Clear();
        int members = notify != 0 ? Party_CountMembersEvenIfInactive(notify) : 0;
        int subpartyCount = notify != 0 ? M.I32(notify + 0x9324) : 0;
        if (notify != 0 && subpartyCount != 0 && members > 0 && M.I32(notify + 0x9584) != 0)
        {
            int players = members;
            if (M.I32(notify + 0x95c4) == 1)
            {
                // "Asking if host has room for 1 subparty with %d players"
                args.Subparties.Add((players, searchStartUtc, Party_GetPartyAverageSkill_desc(notify) * members));
            }
            else
            {
                // "Asking if host has room for %d subparties with %d players": the subparty's count (+0x134) and skill (+0x138)
                for (int i = 0; i < subpartyCount; ++i)
                {
                    uint sub = notify + 0x7a80 + (uint)i * 0x14c;
                    args.Subparties.Add((M.I32(sub + 0x134), searchStartUtc, M.F32(sub + 0x138)));
                }
            }
            for (int i = 0; i < 0x12; ++i)
            {
                uint member = Member(notify, i);
                ulong xuid = M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;
                if (M.U8(member) == 3 && xuid != 0)
                    args.Xuids.Add(xuid);
            }
        }
        else
        {
            args.Subparties.Add((1, searchStartUtc, 0f));
            args.Xuids.Add(E.liveXuid);
        }
        return args;
    }

    /// <summary>The prober's scalars a retail join reads are only valid while a public search of ours runs (the private-party joins keep the packet they always sent).</summary>
    static bool PartyRetail_PublicSearchRunning() => PM.Search != null;
}
