using System.Globalization;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// Retail public-match search, the PURE half, behind T6RetailWire.Enabled (Ferrite/T6RetailWire.cs). With the gate off nothing here is reached and the
// Ferrite-to-Ferrite search (PartyMatchmaking.cs) is unchanged.
//
// Recomp sources (I:/github/BlackOps2; the "// ADDR" labels are retail t6mp addresses of its recovered sources):
//   Session_FindSessions 008537b0, Session_SetupMatchMakingQuery 00850ae0, MatchMakingQuery ctor 005a5a70 / serialize 005a5af0, dwFindSessions 0059f120,
//   findSessions success 008538b0                                             Game/Client/src/PC/cl_party_pc/cl_session_search.cpp:46-454
//   Live_ParseQoSPayload 00850f30 (the 0x10 byte qosPayload_t)                Engine/src/Online/live_sessions.cpp:20-70
//   PartyProber_StoreQoSResult 0050d4a0, PartyProber_QoSComplete 0050d800     Engine/src/Network/partyprober.cpp:247-345, 521-690 (ported in PartyMatchmaking.cs)
// The Demonware protocol (bdMatchMaking::findSessions, the QoS probe, dwNet) is the native plugin OnlineDemonware behind IT6Online: its find() takes the query
// attributes below (platform_sessions.cpp build_query: show_in_matchmaking, netcode_version, map_packs, playlist_version, playlist_number, is_empty, team_size, skill,
// skill_weight, geo_1..geo_4, geo_1_weight..geo_4_weight; an absent one is the retail "ignore" sentinel) and answers the result attributes (write_session_result:
// session_security_id, game_type, server_type, netcode_version, map_packs, playlist_version, playlist_number, is_empty, team_size_max, skill, geo_1..4, ping_ms).
// ============================================================================

/// <summary>The inputs of <c>Session_SetupMatchMakingQuery</c> 00850ae0 (the game state the query is built from).</summary>
internal sealed class T6RetailQueryInputs
{
    /// <summary>cl_session_search.cpp:46 kNetcodeVersion: 2091 (0x82b).</summary>
    public const int NetcodeVersion = 2091;
    /// <summary>cl_session_search.cpp:47 kIgnoreValue: the bdByteBuffer NULL sentinel (a field with it is not a filter).</summary>
    public const int Ignore = 0x7fffffff;
    /// <summary>cl_session_search.cpp:49 kMaxSessionResults (0059f120 -> 009e5210).</summary>
    public const int MaxResults = 50;
    /// <summary>cl_session_search.cpp:51 kBaseMapPackFlags, the MP value: t6mp 0055eb80 returns 6; t6zm 007a9f30 returns 2 (<see cref="ZombiesBaseMapPackFlags"/>).</summary>
    public const int BaseMapPackFlags = 6;
    /// <summary>t6zm 007a9f30 (the base packs of Session_SetupMatchMakingQuery t6zm 00851770).</summary>
    public const int ZombiesBaseMapPackFlags = 2;
    /// <summary>The product's base packs: 6 (MP), 2 (Zombies).</summary>
    public int BaseMapPacks = BaseMapPackFlags;
    /// <summary>Added to the playlist stored in PLAYLIST_NUMBER: 1000 in Zombies (t6zm 00851770 via sub_83F350; Live_SetPlaylistNum 008512e0 advertises the same), 0 in MP (00678010, identity).</summary>
    public int PlaylistNumberOffset;
    /// <summary>cl_session_search.cpp:45 kQueryIdLobbySearch: the "public lobby search" query id the client builds.</summary>
    public const uint QueryIdLobbySearch = 2;

    /// <summary>CurrentPlaylistId 00712c30 (the validated s_playlistId).</summary>
    public int PlaylistId;
    /// <summary>Live_CurrentDesiredLobbyMapPackFlags(playlistId) 005649b0.</summary>
    public int DesiredMapPacks;
    /// <summary>dvar searchSessionMapPackFlags (default 0x7fffffff).</summary>
    public int SearchSessionMapPackFlags = Ignore;
    /// <summary>dvar searchSessionIgnoreMapPacks (false).</summary>
    public bool SearchSessionIgnoreMapPacks;
    /// <summary>playlist_versionNum (00710000).</summary>
    public int PlaylistVersion;
    /// <summary>dvar searchSessionIsEmpty.</summary>
    public bool SearchEmpty;
    /// <summary>playlists[playlistId].parkingPlaylist (0070f690).</summary>
    public int ParkingPlaylist;
    /// <summary>PartyNonGuestMemberCount 0055ed90 (present non-guest members while the party is live).</summary>
    public int PartyMembers;
    /// <summary>PartyAverageSkill 00564780.</summary>
    public float AverageSkill;
    /// <summary>dvar searchSessionSkillWeight.</summary>
    public float SkillWeight;
    /// <summary>g_matchmakingInfo m_GEO_1..4 (the tiers; <see cref="Ignore"/> when none).</summary>
    public int[] Geo = [Ignore, Ignore, Ignore, Ignore];
    /// <summary>dvars searchSessionGeo1Weight..Geo4Weight.</summary>
    public float[] GeoWeight = [0f, 0f, 0f, 0f];
}

/// <summary>The MatchMakingQuery (queryId 2) of one search stage: <c>Session_SetupMatchMakingQuery</c> 00850ae0 / the 17 serialized values of 005a5af0.</summary>
internal sealed class T6RetailMatchQuery
{
    public int ShowInMatchmaking = 1;
    public int NetcodeVersion = T6RetailQueryInputs.NetcodeVersion;
    public int MapPacks = T6RetailQueryInputs.Ignore;
    public int PlaylistVersion;
    public int PlaylistNumber;
    public int IsEmpty;
    public int TeamSize;
    public float Skill;
    public float SkillWeight;
    public int[] Geo = [T6RetailQueryInputs.Ignore, T6RetailQueryInputs.Ignore, T6RetailQueryInputs.Ignore, T6RetailQueryInputs.Ignore];
    public float[] GeoWeight = [0f, 0f, 0f, 0f];

    /// <summary>
    /// cl_session_search.cpp:149-203 SetupMatchMakingQuery (t6mp 00850ae0): show-in-matchmaking 1, netcode 2091, map packs = the desired lobby packs &amp; (searchSessionMapPackFlags | 6)
    /// (ignored with searchSessionIgnoreMapPacks), the playlist version; with searchSessionIsEmpty the parking playlist (when the playlist has one) replaces the playlist number and the
    /// map packs are ignored, the team size is 1; else the team size is the party's non-guest members (at least 1); skill, skill weight, geo tiers and weights.
    /// </summary>
    public static T6RetailMatchQuery Setup(T6RetailQueryInputs input)
    {
        var query = new T6RetailMatchQuery
        {
            ShowInMatchmaking = 1,
            NetcodeVersion = T6RetailQueryInputs.NetcodeVersion,
            PlaylistVersion = input.PlaylistVersion,
            MapPacks = input.DesiredMapPacks & (input.SearchSessionMapPackFlags | input.BaseMapPacks),
        };
        if (input.SearchSessionIgnoreMapPacks)
            query.MapPacks = T6RetailQueryInputs.Ignore;
        int playlistId = input.PlaylistId;
        if (input.SearchEmpty)
        {
            if (input.ParkingPlaylist != 0)
            {
                // "%s: No sessions found in playlist %i, looking in parking playlist %i" (cl_session_search.cpp:171-176)
                query.MapPacks = T6RetailQueryInputs.Ignore;
                playlistId = input.ParkingPlaylist;
            }
            query.TeamSize = 1;
        }
        else
        {
            query.TeamSize = input.PartyMembers < 1 ? 1 : input.PartyMembers;
        }
        query.PlaylistNumber = playlistId + input.PlaylistNumberOffset;
        query.IsEmpty = input.SearchEmpty ? 1 : 0;
        query.Skill = input.AverageSkill;
        query.SkillWeight = input.SkillWeight;
        for (int i = 0; i < 4; ++i)
        {
            query.Geo[i] = input.Geo[i];
            query.GeoWeight[i] = input.GeoWeight[i];
        }
        return query;
    }

    /// <summary>
    /// The engine query the plugin turns back into the 17 serialized values (platform_sessions.cpp build_query). An integer field that equals the ignore sentinel is not sent
    /// (an absent value is "ignore" in the plugin). The free-slot minimum is the team size (the plugin copies it into TEAM_SIZE when no filter names it; here it does).
    /// Distance: the retail query has none, one network-wide search (the platform's own range).
    /// </summary>
    public OnlineSessionQuery ToSessionQuery(string bucket)
    {
        var query = new OnlineSessionQuery
        {
            Bucket = bucket,
            MinOpenSlots = Math.Max(1, TeamSize),
            MaxResults = T6RetailQueryInputs.MaxResults,
            Distance = OnlineSearchDistance.Worldwide,
            HostKind = OnlineHostKind.Any,
        };
        void Int(string key, int value)
        {
            if (value != T6RetailQueryInputs.Ignore)
                query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64(key, value, searchable: true)));
        }
        void Float(string key, float value) =>
            query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfDouble(key, value, searchable: true)));
        Int("show_in_matchmaking", ShowInMatchmaking);
        Int("netcode_version", NetcodeVersion);
        Int("map_packs", MapPacks);
        Int("playlist_version", PlaylistVersion);
        Int("playlist_number", PlaylistNumber);
        Int("is_empty", IsEmpty);
        Int("team_size", TeamSize);
        Float("skill", Skill);
        Float("skill_weight", SkillWeight);
        for (int i = 0; i < 4; ++i)
            Int("geo_" + (i + 1).ToString(CultureInfo.InvariantCulture), Geo[i]);
        for (int i = 0; i < 4; ++i)
            Float("geo_" + (i + 1).ToString(CultureInfo.InvariantCulture) + "_weight", GeoWeight[i]);
        return query;
    }
}

/// <summary>
/// The QoS payload a probed host answers (qosPayload_t, 0x30 bytes in memory; the wire form is 0x10 bytes). Live_ParseQoSPayload 00850f30 (recomp
/// Engine/src/Online/live_sessions.cpp:20-70): 16 bits protocol (0x82b), 1 isMP, 1 isMigrating, 6 numAvailableSlots, 3 maxLocalPlayersAllowed, 1 allowGuests, 1 isMatchEnding,
/// 1 isLoading, 1 isDedicated, then the host's xuid as two 32 bit words (low, high).
/// </summary>
internal readonly record struct T6RetailQosPayload(int Protocol, bool IsMp, bool IsMigrating, int NumAvailableSlots, int MaxLocalPlayersAllowed, bool AllowGuests,
    bool IsMatchEnding, bool IsLoading, bool IsDedicated, ulong Xuid)
{
    /// <summary>The wire size (live_sessions.cpp:28 dataSize == 0x10).</summary>
    public const int WireSize = 0x10;

    /// <summary>"QoS protocol version mismatch!" (live_sessions.cpp:44): the protocol every payload must carry.</summary>
    public const int Protocol2091 = 0x82b;

    /// <summary>Parses the 0x10 byte payload through retail's msg_t bit reader (T6PartyMsg retail mode: MSG_ReadBits 00673db0 / MSG_ReadBit 00671f00). False for a bad size or protocol.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out T6RetailQosPayload payload)
    {
        payload = default;
        if (data.Length != WireSize)
            return false;
        var msg = T6PartyMsg.ForRead(data, retail: true);
        int protocol = (int)msg.ReadBits(16);
        bool isMp = msg.ReadBit();
        bool isMigrating = msg.ReadBit();
        if (protocol != Protocol2091)
            return false;
        int slots = (int)msg.ReadBits(6);
        int maxLocal = (int)msg.ReadBits(3);
        bool allowGuests = msg.ReadBit();
        bool ending = msg.ReadBit();
        bool loading = msg.ReadBit();
        bool dedicated = msg.ReadBit();
        uint low = (uint)msg.ReadBits(32);
        uint high = (uint)msg.ReadBits(32);
        payload = new T6RetailQosPayload(protocol, isMp, isMigrating, slots, maxLocal, allowGuests, ending, loading, dedicated, low | (ulong)high << 32);
        return true;
    }

    /// <summary>The hex text form (the platform's "qos_payload" string attribute): 32 hex digits.</summary>
    public static bool TryParseHex(string hex, out T6RetailQosPayload payload)
    {
        payload = default;
        if (hex.Length != WireSize * 2 || !hex.All(char.IsAsciiHexDigit))
            return false;
        return TryParse(Convert.FromHexString(hex), out payload);
    }
}

/// <summary>
/// The attribute names a search result carries, per wire: the Ferrite-to-Ferrite sessions (PartySessions.cs) or the retail platform's (platform_sessions.cpp write_session_result).
/// The retail host row is bdMatchMakingInfo / MatchMakingInfo (cl_session_search.cpp:332-346: AddHost(info, maxPlayers, numPlayers, SKILL, GEO_1..4, MAP_PACKS)).
/// </summary>
internal static class T6SessionAttr
{
    public static string MapPacks => T6RetailWire.Enabled ? "map_packs" : "mappacks";
    public static string Geo(int tier) => (T6RetailWire.Enabled ? "geo_" : "geo") + tier.ToString(CultureInfo.InvariantCulture);
    public const string Skill = "skill";
    /// <summary>The platform's measured round trip (the QoS probe's latency, ms); retail only.</summary>
    public const string PingMs = "ping_ms";
    /// <summary>The raw QoS payload as 32 hex digits; a platform that gives it makes the prober's dedicated / match-ending bits exact (see <see cref="T6RetailQosPayload"/>).</summary>
    public const string QosPayload = "qos_payload";
}
