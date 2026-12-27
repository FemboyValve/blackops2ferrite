using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// O6 (Docs/T6OnlinePlan.md section 16): public matchmaking (Find Match), the PURE half: no VM memory, no dvars, only the IT6Online seam and a clock, so
// T6ContentTests `matchmaking` can drive three in-process users over the fake hub. The memory half (the prober's retail memory, the lobby start, the
// frame hooks, the Lua numbers) is Party.Matchmaking.cs.
//
// Evidence tags (as PartySessions.cs): [t6mp-data] the data sections of the installed client t6mp.exe (the flag sort order table), [recomp-unproven]
// the recomp's sources (partyprober.cpp / PartyProbeCatalog.cpp / live_sessions_dw.cpp / partyhost.cpp; Demonware-adjacent code is unproven),
// [recomp] a client-side transcription of the recomp (cl_party_frame.cpp), [I] inference, NOT RETAIL = a deliberate substitution.
//
// What retail did and what replaces it:
//   dwFindSessions (the Demonware matchmaking query: ENUM_SEARCH_SESSIONS_BY_PLAYLIST_VERSION / ENUM_SEARCH_SESSIONS with the searchSession* dvars)
//       -> IT6Online.FindSessions over the bucket + the searchable attributes (netcode, plver, plnum, showmm); the search distance widens one
//          OnlineSearchDistance step per pass (Near, Default, Far, Worldwide), one pass per searchSessionNextTaskDelay (the rate limit) [I].
//   Session_FindSessionsSuccess 007dae80 [recomp-unproven]: per result PartyProber_AddHost 0050d2a0, ourselves skipped, then PartyProber_StartQoS 0050d6f0
//       -> T6Prober.AddHost (exact rules of PartyProbeCatalog::AddHost) over the engine's results.
//   the QoS probe (bdQoSProbe: a ping and the host's qosPayload) -> the engine's ping estimate of the host's "ploc" attribute (IT6Online.EstimatePing), the
//       payload's dedicated / match-ending bits from the attributes srvtype / endsoon; computed in the same frame (NOT RETAIL).
//   PartyProber_StoreQoSResult 0050d4a0 / PartyProber_QoSComplete 0050d800 / ProbeSorter 0050d790 [recomp-unproven] -> T6Prober.StoreQoS / QoSComplete /
//       T6ProbeSorter.Prefer (the sort order table is [t6mp-data] t6mp.exe 00c888b8).
//   the association / handshake states (ASSOCIATING .. ALL_IN, modelled on the recomp's system-link join cl_systemlink_join.cpp [recomp]) -> the engine
//       session join, then the O4 joinParty protocol (memory half).
// ============================================================================

/// <summary>The PartyInfo flag bits of the prober's hosts (the labels are the s_prettyFlags strings of t6mp.exe, [t6mp-data] 00b364fc..).</summary>
internal static class T6ProbeFlags
{
    /// <summary>"active": a candidate.</summary>
    public const int Candidate = 0x1;
    /// <summary>"qos": a QoS answer arrived.</summary>
    public const int Ready = 0x2;
    public const int Dedicated = 0x4;
    public const int GoodPing = 0x8;
    public const int NotRecent = 0x10;
    public const int NotBlacklisted = 0x20;
    public const int Fun = 0x40;
    public const int XlPing = 0x80;
    public const int MinPlayers = 0x100;
    public const int MinGeo = 0x200;
    public const int HasDlc = 0x400;

    /// <summary>PartyProber_QoSComplete 0050d800: a host stays valid only with requiredFlags | 0x32b (active, qos, goodping, notblisted, minplayers, mingeo).</summary>
    public const int Required = Candidate | Ready | GoodPing | NotBlacklisted | MinPlayers | MinGeo;

    /// <summary>flagSortOrder, [t6mp-data] t6mp.exe 00c888b8 (11 dwords, right behind the s_prettyFlags pointer table 00c8888c): the order the ProbeSorter compares the flags in.</summary>
    public static readonly int[] SortOrder = [0x1, 0x2, 0x20, 0x8, 0x400, 0x4, 0x100, 0x200, 0x10, 0x80, 0x40];
}

/// <summary>The dvars the prober reads (defaults of the port's DvarCatalog).</summary>
internal sealed class T6ProbeDvars
{
    /// <summary>qosMaxAllowedPing (300): above it a host loses "goodping".</summary>
    public int QosMaxAllowedPing { get; init; } = 300;
    /// <summary>qosPreferredPing (150): above it a host loses "xlping".</summary>
    public int QosPreferredPing { get; init; } = 150;
    /// <summary>searchSessionGeoMin (0).</summary>
    public int SearchGeoMin { get; init; }
    /// <summary>tu13_filterdedicatedserverresults (false).</summary>
    public bool FilterDedicated { get; init; }
    /// <summary>searchSessionDedicatedGeoMin (1).</summary>
    public int DedicatedGeoMin { get; init; } = 1;
    /// <summary>searchSessionDedicatedMaxPing (150).</summary>
    public int DedicatedMaxPing { get; init; } = 150;
    /// <summary>tu10_searchSessionIgnoreMapPacks (true; the name is retail's, true = the packs ARE enforced: PartyProbeCatalog::AddHost).</summary>
    public bool EnforceMapPacks { get; init; } = true;
}

/// <summary>One host of the prober (retail PartyInfo, 0x98 bytes); the memory half keeps only the counts.</summary>
internal sealed class T6ProbeHost
{
    public required T6OnlineSession Session { get; init; }
    public int Flags;
    public int NumPublicSlots;
    public int OccupiedPublicSlots;
    public float Skill;
    public int Geo1, Geo2, Geo3, Geo4;
    public int MapPacks;
    /// <summary>-1 until the QoS answer.</summary>
    public int Ping = -1;
    public int Upload = -1;
    public string PingLocation = "";

    public bool Valid(int requiredFlags) => (Flags & requiredFlags) == requiredFlags;

    public override string ToString() => $"{Session.Id} ping {Ping} flags {T6Prober.PrettyFlags(Flags)}";
}

/// <summary>PartyProber_AddHost's verdicts.</summary>
internal enum T6ProbeAdd
{
    Added,
    /// <summary>"Got duplicate hostaddrs in search results".</summary>
    Duplicate,
    /// <summary>"Ignoring server with occupiedPublicSlots less than the minPlayers".</summary>
    TooFewPlayers,
    /// <summary>"Ignoring server with mapPacks we don't own".</summary>
    MapPacks,
    /// <summary>"Got host with zero'd sessionID in matchmaking results".</summary>
    NoSessionId,
}

/// <summary>ProbeSorter (PartyProbeCatalog::Prefer 0050d790 [recomp-unproven]).</summary>
internal static class T6ProbeSorter
{
    /// <summary>True when <paramref name="left"/> sorts before <paramref name="right"/>: the flags in <see cref="T6ProbeFlags.SortOrder"/> (the first differing masked value decides, a
    /// set flag before an unset one; the modular difference's sign test is retail's), then the lower ping, then the larger upload.</summary>
    public static bool Prefer(T6ProbeHost left, T6ProbeHost right)
    {
        foreach (int mask in T6ProbeFlags.SortOrder)
        {
            uint difference = unchecked((uint)(left.Flags & mask) - (uint)(right.Flags & mask));
            if ((difference & 0x80000000u) != 0)
                return false;
            if (difference != 0)
                return true;
        }
        if (left.Ping != right.Ping)
            return left.Ping < right.Ping;
        return left.Upload > right.Upload;
    }

    /// <summary>Stable order by <see cref="Prefer"/> (retail's std::sort is not stable; ties are equal hosts anyway).</summary>
    public static List<T6ProbeHost> Sort(IEnumerable<T6ProbeHost> hosts) =>
        [.. hosts.OrderBy(h => h, Comparer<T6ProbeHost>.Create((a, b) => Prefer(a, b) ? -1 : Prefer(b, a) ? 1 : 0))];
}

/// <summary>The recently entered / blacklisted sessions (retail s_recentSessions / Party_IsSessionBlacklisted [recomp-unproven]); a ring of the last eight [I].</summary>
internal sealed class T6SessionHistory
{
    public const int RecentCapacity = 8;
    readonly List<OnlineSessionId> recent_ = new();
    /// <summary>NOT RETAIL: a refused host stays blacklisted for this long (the lobby may have changed: it was full, it was starting, or its party packet channel was not ready yet).</summary>
    public const long BlacklistMs = 30000;
    readonly Dictionary<OnlineSessionId, long> blacklist_ = new();

    public void Entered(OnlineSessionId id)
    {
        recent_.Remove(id);
        recent_.Add(id);
        if (recent_.Count > RecentCapacity)
            recent_.RemoveAt(0);
    }

    public bool IsRecent(OnlineSessionId id) => recent_.Contains(id);
    public void Blacklist(OnlineSessionId id) => blacklist_[id] = Environment.TickCount64 + BlacklistMs;
    public bool IsBlacklisted(OnlineSessionId id) => blacklist_.TryGetValue(id, out long until) && (Environment.TickCount64 < until || !blacklist_.Remove(id));
    public void ClearBlacklist() => blacklist_.Clear();
    public void Clear()
    {
        recent_.Clear();
        blacklist_.Clear();
    }
}

/// <summary>The prober's host list and its retail rules (partyprober.cpp [recomp-unproven]).</summary>
internal sealed class T6Prober
{
    readonly List<T6ProbeHost> hosts_ = new();
    readonly T6ProbeDvars dvars_;
    readonly T6SessionHistory history_;
    readonly bool zombies_;

    public T6Prober(T6ProbeDvars dvars, T6SessionHistory history, bool zombies, int minPlayers, int ownMapPacks, int requiredFlags = 0)
    {
        dvars_ = dvars;
        history_ = history;
        zombies_ = zombies;
        MinPlayers = minPlayers;
        MapPacks = ownMapPacks;
        RequiredFlags = requiredFlags;
    }

    /// <summary>s_partyProber.minPlayers: hosts with fewer members are ignored (and lack "minplayers").</summary>
    public int MinPlayers { get; }
    /// <summary>s_partyProber.mapPacks: Live_CurrentDesiredLobbyMapPackFlags (Search / Merge) or the party's packs.</summary>
    public int MapPacks { get; }
    public int RequiredFlags { get; }
    public IReadOnlyList<T6ProbeHost> Hosts => hosts_;
    public int HostCount => hosts_.Count;
    /// <summary>PartyProber_GetHostCount 0050cee0: the hosts with a QoS answer.</summary>
    public int CountReadyHosts() => hosts_.Count(h => (h.Flags & T6ProbeFlags.Ready) != 0);

    /// <summary>PartyProber_ClearHosts 0050cf30.</summary>
    public void Clear() => hosts_.Clear();

    static int IntAttr(T6OnlineSession s, string key, int fallback = 0) => s.Find(key) is { } a ? (int)a.IntValue : fallback;

    /// <summary>PartyProber_AddHost 0050d2a0 (PartyProbeCatalog::AddHost): in order the duplicate, the minimum players, the packs and the zero id are refused; else the host is added
    /// with "active", the desired-pack flag (MP only: the intersection of our desired packs with the host's is non-empty and not 6) and "minplayers" (occupied >= minPlayers).</summary>
    public T6ProbeAdd AddHost(T6OnlineSession session)
    {
        if (hosts_.Any(h => h.Session.Id == session.Id))
            return T6ProbeAdd.Duplicate;
        int occupied = session.MemberCount;
        if (occupied < MinPlayers)
            return T6ProbeAdd.TooFewPlayers;
        int packs = IntAttr(session, T6SessionAttr.MapPacks, 2);
        if (dvars_.EnforceMapPacks && (MapPacks & packs) != packs)
            return T6ProbeAdd.MapPacks;
        if (!session.Id.IsValid)
            return T6ProbeAdd.NoSessionId;
        var host = new T6ProbeHost
        {
            Session = session,
            Flags = T6ProbeFlags.Candidate,
            NumPublicSlots = session.MaxMembers,
            OccupiedPublicSlots = occupied,
            Skill = session.Find("skill") is { } skill ? (float)skill.DoubleValue : 0.0f,
            Geo1 = IntAttr(session, T6SessionAttr.Geo(1)),
            Geo2 = IntAttr(session, T6SessionAttr.Geo(2)),
            Geo3 = IntAttr(session, T6SessionAttr.Geo(3)),
            Geo4 = IntAttr(session, T6SessionAttr.Geo(4)),
            MapPacks = packs,
            PingLocation = session.Find("ploc")?.StringValue ?? "",
        };
        if (!zombies_)
        {
            int intersection = MapPacks & packs;
            if (intersection != 0 && intersection != 6)
                host.Flags |= T6ProbeFlags.HasDlc;
        }
        if (occupied >= MinPlayers)
            host.Flags |= T6ProbeFlags.MinPlayers;
        hosts_.Add(host);
        return T6ProbeAdd.Added;
    }

    /// <summary>PartyInfo_GetGeoMatch 0050cc60: without a geolocation (the engine has none: s_geoLocationRetrieved is false) 0.</summary>
    public static int GeoMatch(T6ProbeHost host) => 0;

    /// <summary>
    /// PartyProber_StoreQoSResult 0050d4a0 [recomp-unproven]: ping / upload stored; the QoS payload (<paramref name="payloadKnown"/>) gives dedicated and "fun" (the match is not ending) and
    /// "qos" (ready); "notrecent" and "notblisted" from the history; "xlping" ping &lt;= qosPreferredPing; "mingeo" geo match >= searchSessionGeoMin (the dedicated arm with
    /// tu13_filterdedicatedserverresults uses searchSessionDedicatedGeoMin / DedicatedMaxPing); "goodping" ping &lt;= qosMaxAllowedPing (dedicated arm: DedicatedMaxPing).
    /// A second answer for a host is ignored (false).
    /// </summary>
    public bool StoreQoS(T6ProbeHost host, int pingMs, bool payloadKnown, bool dedicated, bool matchEnding)
    {
        if ((host.Flags & T6ProbeFlags.Ready) != 0)
            return false;
        host.Ping = pingMs;
        host.Upload = 0;
        if (payloadKnown)
        {
            host.Flags = dedicated ? host.Flags | T6ProbeFlags.Dedicated : host.Flags & ~T6ProbeFlags.Dedicated;
            host.Flags = matchEnding ? host.Flags & ~T6ProbeFlags.Fun : host.Flags | T6ProbeFlags.Fun;
            host.Flags |= T6ProbeFlags.Ready;
        }
        host.Flags = history_.IsRecent(host.Session.Id) ? host.Flags & ~T6ProbeFlags.NotRecent : host.Flags | T6ProbeFlags.NotRecent;
        host.Flags = history_.IsBlacklisted(host.Session.Id) ? host.Flags & ~T6ProbeFlags.NotBlacklisted : host.Flags | T6ProbeFlags.NotBlacklisted;
        host.Flags = dvars_.QosPreferredPing < pingMs ? host.Flags & ~T6ProbeFlags.XlPing : host.Flags | T6ProbeFlags.XlPing;
        int geo = GeoMatch(host);
        int pingLimit;
        if (dvars_.FilterDedicated && (host.Flags & T6ProbeFlags.Dedicated) != 0)
        {
            host.Flags = geo < dvars_.DedicatedGeoMin ? host.Flags & ~T6ProbeFlags.MinGeo : host.Flags | T6ProbeFlags.MinGeo;
            pingLimit = dvars_.DedicatedMaxPing;
        }
        else
        {
            host.Flags = geo < dvars_.SearchGeoMin ? host.Flags & ~T6ProbeFlags.MinGeo : host.Flags | T6ProbeFlags.MinGeo;
            pingLimit = dvars_.QosMaxAllowedPing;
        }
        host.Flags = pingMs <= pingLimit ? host.Flags | T6ProbeFlags.GoodPing : host.Flags & ~T6ProbeFlags.GoodPing;
        return true;
    }

    /// <summary>
    /// PartyProber_QoSComplete 0050d800: a host without requiredFlags | 0x32b loses "active"; the hosts are sorted by the ProbeSorter; the valid ones stay (in order), hostCount
    /// is their number (retail keeps the invalid ones behind the count, here they are dropped).
    /// </summary>
    public void QoSComplete()
    {
        int required = RequiredFlags | T6ProbeFlags.Required;
        foreach (var host in hosts_)
        {
            if ((host.Flags & required) != required)
                host.Flags &= ~T6ProbeFlags.Candidate;
        }
        var sorted = T6ProbeSorter.Sort(hosts_);
        hosts_.Clear();
        foreach (var host in sorted)
        {
            if ((host.Flags & required) != required)
                break;
            hosts_.Add(host);
        }
    }

    /// <summary>PrettyFlags 0050ccc0: the labels of the set bits (retail's labels carry a trailing space).</summary>
    public static string PrettyFlags(int flags)
    {
        string[] labels = ["active ", "qos ", "dedicated ", "goodping ", "notrecent ", "notblisted ", "fun ", "xlping ", "minplayers ", "mingeo ", "hasDlc"];
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < labels.Length; ++i)
        {
            if ((flags & (1 << i)) != 0)
                text.Append(labels[i]);
        }
        return text.ToString();
    }
}

/// <summary>What a search looks for (retail: g_matchmakingInfo of the searching client).</summary>
internal sealed class T6MatchCriteria
{
    public bool Zombies { get; init; }
    public string? BuildHash { get; init; }
    public int Netcode { get; init; } = 0x82b;
    public uint PlaylistVersion { get; init; }
    /// <summary>The playlist number as the MatchMakingInfo stores it (+1000 in Zombies).</summary>
    public int PlaylistNumber { get; init; }
    /// <summary>The members that join together (our private party's size); a host needs that many free slots.</summary>
    public int PartySize { get; init; } = 1;
    /// <summary>searchSessionIsEmpty: only hosts that are empty (a dedicated server's flag).</summary>
    public bool RequireEmpty { get; init; }
    /// <summary>
    /// Retail wire (T6RetailWire.Enabled): builds the MatchMakingQuery of the stage about to run (Session_SetupMatchMakingQuery 00850ae0, read fresh per stage because the
    /// matchmaking Lua changes the searchSession* dvars between stages). Null (and with the gate off): the Ferrite query.
    /// </summary>
    public Func<T6RetailMatchQuery>? RetailQuery { get; init; }
}

/// <summary>The Find Match query and the filters the engine's search cannot express.</summary>
internal static class T6MatchQuery
{
    /// <summary>The engine query for one pass: the bucket (product, mode, build), the searchable attributes netcode / plver / plnum / showmm (and isempty), the free slots.</summary>
    public static OnlineSessionQuery Build(T6MatchCriteria criteria, OnlineSearchDistance distance, int maxResults = 32)
    {
        if (T6RetailWire.Enabled && criteria.RetailQuery != null)
            return criteria.RetailQuery().ToSessionQuery(T6SessionMapping.Bucket(criteria.Zombies, criteria.BuildHash));   // 00850ae0 -> 0059f120 (PartyRetailSearch.cs)
        var query = new OnlineSessionQuery
        {
            Bucket = T6SessionMapping.Bucket(criteria.Zombies, criteria.BuildHash),
            MinOpenSlots = Math.Max(1, criteria.PartySize),
            MaxResults = maxResults,
            Distance = distance,
            HostKind = OnlineHostKind.Any,
        };
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("netcode", criteria.Netcode, searchable: true)));
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("plver", criteria.PlaylistVersion, searchable: true)));
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("plnum", criteria.PlaylistNumber, searchable: true)));
        query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("showmm", 1, searchable: true)));
        if (criteria.RequireEmpty)
            query.Filters.Add(new OnlineQueryFilter(OnlineAttribute.OfInt64("isempty", 1, searchable: true)));
        return query;
    }

    /// <summary>A result the prober may take: a Match session of somebody else, with room for the party, not running and not already counting down to the match (lobby state 0x10) [I].</summary>
    public static bool Accept(T6MatchCriteria criteria, T6OnlineSession result, OnlineUserId? self) => RejectReason(criteria, result, self) is null;

    /// <summary>Why <see cref="Accept"/> refuses a result (null: it does not).</summary>
    public static string? RejectReason(T6MatchCriteria criteria, T6OnlineSession result, OnlineUserId? self)
    {
        if (result.Kind != OnlineSessionKind.Match)
            return "not a Match session";
        if (result.IsInProgress)
            return "in progress";
        if (result.Owner is { } owner && self is { } me && owner.Equals(me))
            return "our own lobby (the owner is us)";
        // Retail (008538b0): every result with a readable host address goes to PartyProber_AddHost; the free slots are the host's verdict (the query's TEAM_SIZE already filters
        // on the server) and the lobby state is not a search result field.
        if (T6RetailWire.Enabled && criteria.RetailQuery != null)
            return null;
        if (result.OpenSlots < Math.Max(1, criteria.PartySize))
            return $"no room for {Math.Max(1, criteria.PartySize)} (open {result.OpenSlots})";
        int lobbyState = result.Find("lobbystate") is { } state ? (int)state.IntValue : 0;
        return (lobbyState & 0xfc) == 0x10 ? "already counting down to the match (lobby state 0x10)" : null;
    }
}

/// <summary>Which lobby merges into which (the merge search, PROBER_MERGE): a lobby merges into one with strictly more members, or the same count and the greater session id [I]
/// (the tie-break keeps two equal lobbies from swapping places forever).</summary>
internal static class T6MergeRule
{
    public static int CompareIds(OnlineSessionId a, OnlineSessionId b)
    {
        int platform = string.CompareOrdinal(a.Platform, b.Platform);
        return platform != 0 ? platform : a.GetBytes().SequenceCompareTo(b.GetBytes());
    }

    public static bool ShouldMerge(int ownMembers, OnlineSessionId ownId, T6OnlineSession other) =>
        other.MemberCount > ownMembers || (other.MemberCount == ownMembers && CompareIds(other.Id, ownId) > 0);
}

/// <summary>What <see cref="T6MergePlanner"/> decided: the arguments of retail's StartMerge (cl_party_matchmaking.cpp:166, 00578cd0).</summary>
internal readonly record struct T6MergePlan(int SearchMode, int MinPlayers, int RequiredFlags, bool OnDedicated);

/// <summary>The inputs of CL_PartyMatchmaking_MergeFrame (0056e1a0, cl_party_matchmaking.cpp:629-684), read from the party memory by the owner.</summary>
internal readonly record struct T6MergeInputs(
    bool Joining, bool Hosting, bool OnDedicated, bool NotifyIsHostInParty, int Members, int MinPlayers, int DedicatedMergeMinPlayers,
    int SearchInterval, int SubSearchInterval, bool ProberFree, int Now, int LastSessionSearch);

/// <summary>
/// CL_PartyMatchmaking_MergeFrame (0056e1a0; recomp cl_party_matchmaking.cpp:629-684) without the memory: the periodic "Looking for a better session.." of the game lobby.
/// Two cases, as retail: a lobby we HOST that is short of party_minplayers (or at the dedicated merge size), and a lobby on a DEDICATED host whose private party we host
/// (a client of a dedicated server below party_minplayers searches every party_subSearchInterval, for a dedicated lobby with at least as many members).
/// A non-host member of a player-hosted lobby never searches (retail: neither case holds).
/// </summary>
internal static class T6MergePlanner
{
    public static T6MergePlan? Decide(in T6MergeInputs i)
    {
        if (i.Joining)
            return null;
        if (!i.Hosting && !i.OnDedicated)
            return null;
        bool belowMinimum = i.Members < i.MinPlayers;
        int mergeSize = i.DedicatedMergeMinPlayers;
        if (mergeSize <= 0)
            mergeSize = i.MinPlayers;
        bool atMergeSize = i.Members >= mergeSize;
        int interval;
        if (i.OnDedicated)
        {
            if (!i.NotifyIsHostInParty)
                return null;
            interval = i.SubSearchInterval;
            atMergeSize = false;
            if (!belowMinimum)
                return null;
        }
        else
        {
            interval = i.SearchInterval;
            if (!atMergeSize && !belowMinimum)
                return null;
        }
        // Now - lastSessionSearch <= interval: lastSessionSearch holds now + a random jitter after every reset, so a search also waits the jitter.
        if (!i.ProberFree || unchecked(i.Now - i.LastSessionSearch) <= interval)
            return null;
        if (atMergeSize)
            return new T6MergePlan(4, 0, T6ProbeFlags.Dedicated, false);
        if (i.OnDedicated)
            return new T6MergePlan(3, i.Members, T6ProbeFlags.Dedicated, true);
        return new T6MergePlan(3, 0, 0, false);
    }
}

internal enum T6MatchMode
{
    Search = 1,
    Merge = 2,
}

/// <summary>The knobs of a search (the searchSession* dvars).</summary>
internal sealed class T6MatchSearchOptions
{
    /// <summary>One entry per pass: the distance widens.</summary>
    public OnlineSearchDistance[] Passes { get; init; } = [OnlineSearchDistance.Near, OnlineSearchDistance.Default, OnlineSearchDistance.Far, OnlineSearchDistance.Worldwide];
    /// <summary>searchSessionNextTaskDelay (1000): the pause between two find tasks.</summary>
    public int NextTaskDelayMs { get; init; } = 1000;
    /// <summary>searchSessionMaxIntervalTime * 1000 (30000): the search gives up after that long.</summary>
    public int MaxSearchMs { get; init; } = 30000;
    public int JoinRetries { get; init; } = 5;
    public int JoinRetryMs { get; init; } = 200;
    public int MaxResults { get; init; } = 32;
    /// <summary>The ping assumed for a host the engine cannot estimate (NOT RETAIL): qosMaxAllowedPing, so it stays valid but sorts behind estimated hosts.</summary>
    public int DefaultPingMs { get; init; } = 300;
}

/// <summary>
/// The prober's search / join state machine over IT6Online, with the retail ProberState numbers (0 idle, 1 WAITING_FOR_HOSTS, 2 QOS_IN_PROGRESS, 3 QOS_COMPLETE, 4 ASSOCIATING,
/// 5 HANDSHAKING, 6 HOST_FAILED, 7 NO_HOSTS, 8 SEARCH_EXHAUSTED, 0xf ALL_IN, 0x10 ERROR). A driver ends when the engine session of a host is joined (the owner then runs the O4 join
/// over the party channel and answers <see cref="BeginHandshake"/> / <see cref="HostAccepted"/> / <see cref="HostRefused"/>) or the search is exhausted (the owner hosts its own lobby:
/// retail NEWLOBBY on a miss). Game thread only; <see cref="Frame"/> once per frame.
/// </summary>
internal sealed class T6MatchSearch
{
    public const int StateIdle = 0, StateWaitingForHosts = 1, StateQosInProgress = 2, StateQosComplete = 3, StateAssociating = 4, StateHandshaking = 5, StateHostFailed = 6,
        StateNoHosts = 7, StateSearchExhausted = 8, StateHostAccept = 0xd, StateClientsAgree = 0xe, StateAllIn = 0xf, StateError = 0x10;

    readonly IT6Online online_;
    readonly T6MatchCriteria criteria_;
    readonly T6MatchSearchOptions options_;
    readonly T6SessionHistory history_;
    readonly Func<int> clock_;
    readonly T6Prober prober_;
    readonly int ownMembers_;
    readonly OnlineSessionId ownSession_;

    int pass_;
    int startedAt_;
    int nextFindAt_;
    int retries_;
    int retryAt_;
    int hostIndex_ = -1;
    T6OnlineOp<IReadOnlyList<T6OnlineSession>>? find_;
    T6OnlineOp<T6OnlineSession>? join_;
    T6ProbeHost? candidate_;

    public T6MatchSearch(IT6Online online, T6MatchCriteria criteria, T6MatchSearchOptions options, T6SessionHistory history, T6ProbeDvars dvars, Func<int> clock, T6MatchMode mode,
                         int minPlayers, int ownMapPacks, int ownMembers = 1, OnlineSessionId ownSession = default, int requiredFlags = 0, int retailSearchMode = 0)
    {
        online_ = online;
        criteria_ = criteria;
        options_ = options;
        history_ = history;
        clock_ = clock;
        Mode = mode;
        ownMembers_ = ownMembers;
        ownSession_ = ownSession;
        prober_ = new T6Prober(dvars, history, criteria.Zombies, minPlayers, ownMapPacks, requiredFlags);
        RetailSearchMode = retailSearchMode;
    }

    public T6MatchMode Mode { get; }
    /// <summary>searchSessionMode_t of a merge (cl_party_matchmaking.cpp:674-678: 3 = a lobby short of players, 4 = a lobby at the dedicated merge size); 0 = the default of <see cref="Mode"/>.</summary>
    public int RetailSearchMode { get; }
    /// <summary>The retail ProberState number.</summary>
    public int State
    {
        get => state_;
        private set
        {
            if (state_ != value)
                Log?.Invoke($"T6 matchmaking: {Mode} search state {state_} -> {value}\n");
            state_ = value;
        }
    }
    int state_ = StateIdle;
    /// <summary>The distance pass in progress (0 based).</summary>
    public int Pass => pass_;
    /// <summary>The index of the host being tried in the sorted host list (-1 before the first).</summary>
    public int HostIndex => hostIndex_;
    public T6Prober Prober => prober_;
    /// <summary>The host whose engine session we joined (set while ASSOCIATED .. ALL_IN); null otherwise.</summary>
    public T6OnlineSession? JoinedHost { get; private set; }
    /// <summary>True once <see cref="JoinedHost"/> was joined and the owner has not taken it with <see cref="BeginHandshake"/>.</summary>
    public bool JoinReady { get; private set; }
    public string LastError { get; private set; } = "";
    /// <summary>NOT RETAIL, diagnostics: receives the search's query, its results and why each was rejected (null: silent).</summary>
    public Action<string>? Log { get; set; }
    public int FindTasks { get; private set; }
    public int HostsFailed { get; private set; }
    public bool Finished => State is StateSearchExhausted or StateAllIn or StateError;
    public bool Running => State != StateIdle && !Finished;

    /// <summary>Seconds since the search started (Engine.SearchTime); 0 when idle.</summary>
    public int SearchSeconds => State == StateIdle ? 0 : Math.Max(0, (clock_() - startedAt_) / 1000);

    /// <summary>A 0 .. 100 progress for the UI (Engine.GetMatchmakingProgress [I]): the passes done, 100 once a host answered.</summary>
    public int Progress => State switch
    {
        StateIdle => 0,
        StateAllIn => 100,
        StateAssociating or StateHandshaking => 90,
        StateQosInProgress or StateQosComplete => 60,
        _ => Math.Min(50, pass_ * 50 / Math.Max(1, options_.Passes.Length)),
    };

    public void Start()
    {
        int now = clock_();
        startedAt_ = now;
        pass_ = 0;
        nextFindAt_ = now;
        hostIndex_ = -1;
        JoinedHost = null;
        JoinReady = false;
        LastError = "";
        retailStaged_ = false;
        State = StateWaitingForHosts;
        // 00578bc0 / 00578cd0: CallMatchmakingLua("SetupMatchmakingQuery", controller, searchMode) runs once before the first stage (cl_party_matchmaking.cpp:132, 154).
        if (T6RetailWire.Enabled && criteria_.RetailQuery != null)
            RetailSetup?.Invoke();
    }

    /// <summary>Retail wire: the matchmaking Lua's SetupMatchmakingQuery (0092eb80), run by <see cref="Start"/>. Null: none.</summary>
    public Action? RetailSetup { get; set; }

    /// <summary>
    /// Retail wire: the matchmaking Lua's SetupMatchmakingStage (0092edf0, cl_party_matchmaking.cpp:101-110 RunSearchStage): true = another stage runs (its find follows), false = the
    /// stages are over (STATE_SEARCH_EXHAUSTED), null = the Lua function is not available (the Ferrite distance passes run instead). Null hook: the passes.
    /// </summary>
    public Func<bool?>? RetailStage { get; set; }

    bool retailStaged_;

    /// <summary>Stops the search; a joined engine session is left.</summary>
    public void Cancel()
    {
        if (JoinedHost != null)
            online_.LeaveSession(JoinedHost.Id);
        find_ = null;
        join_ = null;
        JoinedHost = null;
        JoinReady = false;
        candidate_ = null;
        prober_.Clear();
        State = StateIdle;
    }

    /// <summary>The owner started the joinParty protocol with the joined host: HANDSHAKING.</summary>
    public void BeginHandshake()
    {
        JoinReady = false;
        if (JoinedHost != null)
        {
            history_.Entered(JoinedHost.Id);
            State = StateHandshaking;
        }
    }

    /// <summary>The host accepted and sent the roster: ALL_IN (Party_RunFrame's verdict 3, 005afb00).</summary>
    public void HostAccepted() => State = StateAllIn;

    /// <summary>
    /// The group move's prober states (dump 0057b300 cases 0xd HOST_ACCEPT / 0xe CLIENTS_AGREE and the "partyaccept" / "agreement" / "go" transitions): Party.ProberGroup.cs drives them
    /// while the private party's members follow; <see cref="Frame"/> does nothing in them.
    /// </summary>
    public void SetGroupState(int state) => State = state;

    /// <summary>The host refused or the join timed out: the host is blacklisted, the engine session left, the next host is tried.</summary>
    public void HostRefused(string reason)
    {
        LastError = reason;
        if (JoinedHost != null)
        {
            history_.Blacklist(JoinedHost.Id);
            online_.LeaveSession(JoinedHost.Id);
        }
        JoinedHost = null;
        JoinReady = false;
        ++HostsFailed;
        State = StateHostFailed;
    }

    public void Frame()
    {
        int now = clock_();
        if (State == StateIdle || Finished)
            return;
        // Retail (staged by the matchmaking Lua): the stages end the search, there is no overall timer in the prober (cl_party_matchmaking.cpp:233-285).
        if (!retailStaged_ && State is not (StateHandshaking or StateAssociating or StateHostAccept or StateClientsAgree) && now - startedAt_ > options_.MaxSearchMs)
        {
            LastError = "search timed out";
            State = StateSearchExhausted;
            return;
        }
        switch (State)
        {
            case StateWaitingForHosts:
                FrameFind(now);
                break;
            case StateNoHosts:
                if (retailStaged_)
                {
                    // STATE_NO_HOSTS (0057b300): after searchSessionNextTaskDelay the next stage runs (FrameFind asks the Lua whether there is one).
                    if (now >= nextFindAt_)
                    {
                        ++pass_;
                        State = StateWaitingForHosts;
                    }
                }
                else if (pass_ + 1 >= options_.Passes.Length)
                    State = StateSearchExhausted;
                else if (now >= nextFindAt_)
                {
                    ++pass_;
                    State = StateWaitingForHosts;
                }
                break;
            case StateHostFailed:
                State = StateQosComplete;
                break;
            case StateQosComplete:
                PickNext(now);
                break;
            case StateAssociating:
                FrameJoin(now);
                break;
        }
    }

    void FrameFind(int now)
    {
        if (find_ == null)
        {
            if (now < nextFindAt_)
                return;
            if (T6RetailWire.Enabled && criteria_.RetailQuery != null && RetailStage != null)
            {
                bool? more = RetailStage();
                retailStaged_ = more.HasValue;
                if (more == false)
                {
                    LastError = "no further search stage";
                    State = StateSearchExhausted;       // 0057b300 STATE_NO_HOSTS: "merge_exhausted" / "search_failed"
                    return;
                }
            }
            ++FindTasks;
            var distance = options_.Passes[Math.Min(pass_, options_.Passes.Length - 1)];
            var query = T6MatchQuery.Build(criteria_, distance, options_.MaxResults);
            Log?.Invoke($"T6 matchmaking: FindSessions bucket '{query.Bucket}' distance {distance} minOpenSlots {query.MinOpenSlots} max {query.MaxResults} filters " +
                string.Join(", ", query.Filters.Select(f => $"{f.Value.Key}={f.Value.IntValue}")) + $" ({Mode}, pass {pass_}, own session {(ownSession_.IsValid ? "yes" : "no")})\n");
            find_ = online_.FindSessions(query);
        }
        if (!find_.IsDone)
            return;
        var op = find_;
        find_ = null;
        if (op.IsFailed)
        {
            LastError = op.Result.ToString();
            State = StateError;                       // Session_FindSessionsFailure 007dae40: Live_DelayedComError("MPUI_FIND_SESSION_FAILURE") is the owner's
            return;
        }
        ProcessResults(op.Value ?? [], now);
    }

    /// <summary>Session_FindSessionsSuccess 007dae80: every result goes to AddHost (ourselves skipped), then PartyProber_StartQoS 0050d6f0.</summary>
    void ProcessResults(IReadOnlyList<T6OnlineSession> results, int now)
    {
        Log?.Invoke($"T6 matchmaking: FindSessions returned {results.Count} session(s)\n");
        prober_.Clear();
        foreach (var result in results)
        {
            string? why = T6MatchQuery.RejectReason(criteria_, result, online_.UserId) ?? (ownSession_.IsValid && result.Id == ownSession_ ? "our own session" : null) ??
                (Mode == T6MatchMode.Merge && !T6MergeRule.ShouldMerge(ownMembers_, ownSession_, result) ? "merge rule (fewer members, or an equal count and the smaller id)" : null);
            Log?.Invoke($"T6 matchmaking:   result {Convert.ToHexString(result.Id.GetBytes())} owner {result.Owner?.Platform}:{result.Owner?.Text} members {result.MemberCount}/{result.MaxMembers} kind {result.Kind} inProgress {result.IsInProgress} " +
                string.Join(" ", result.Attributes.Select(a => a.Key + "=" + a)) + (why is null ? " -> accepted" : " -> REJECTED: " + why) + "\n");
            if (why is not null)
                continue;
            var added = prober_.AddHost(result);
            Log?.Invoke($"T6 matchmaking:   AddHost -> {added} (our map packs 0x{prober_.MapPacks:x}, host's 0x{(result.Find("mappacks") is { } packs ? packs.IntValue : 2):x})\n");
        }
        if (prober_.HostCount == 0)
        {
            nextFindAt_ = now + options_.NextTaskDelayMs;
            State = StateNoHosts;                     // PartyProber_StartQoS 0050d6f0: no hosts -> STATE_NO_HOSTS
            return;
        }
        State = StateQosInProgress;
        foreach (var host in prober_.Hosts)
        {
            if (T6RetailWire.Enabled && criteria_.RetailQuery != null)
            {
                StoreRetailQoS(host);
                continue;
            }
            // NOT RETAIL: the QoS probe is the engine's ping estimate of the host's location (a local computation), the payload bits are attributes.
            TimeSpan? estimate = host.PingLocation.Length > 0 ? online_.EstimatePing(host.PingLocation) : null;
            estimate ??= host.Session.PingEstimate;
            int ping = estimate is { } value ? (int)Math.Round(value.TotalMilliseconds) : options_.DefaultPingMs;
            bool dedicated = (host.Session.Find("srvtype") is { } type ? type.IntValue : 1000) == 2000;
            bool ending = host.Session.Find("endsoon") is { } endsoon && endsoon.BoolValue;
            prober_.StoreQoS(host, ping, payloadKnown: true, dedicated, ending);
        }
        if (Log is { } log)
            foreach (var probed in prober_.Hosts)
                log($"T6 matchmaking:   QoS host {Convert.ToHexString(probed.Session.Id.GetBytes())} ping {probed.Ping} flags 0x{probed.Flags:x} [{T6Prober.PrettyFlags(probed.Flags).Trim()}] (valid needs 0x{T6ProbeFlags.Required | prober_.RequiredFlags:x})\n");
        prober_.QoSComplete();                        // STATE_QOS_COMPLETE; hostIndex = -1
        Log?.Invoke($"T6 matchmaking:   {prober_.HostCount} valid host(s) after QoS\n");
        hostIndex_ = -1;
        State = StateQosComplete;
    }

    /// <summary>
    /// Retail wire: Live_RunQoSProbe 007f4fa0 (recomp Engine/src/Online/live_win.cpp:1465-1520) calls PartyProber_StoreQoSResult(addr, ping, payload) for every probed host that answered
    /// and only for those: a host without an answer never gets "qos" and PartyProber_QoSComplete drops it. The ping is the plugin's measured round trip ("ping_ms"); the payload
    /// (Live_ParseQoSPayload 00850f30) is the plugin's "qos_payload" hex attribute.
    /// NOT RETAIL (until the plugin exposes the payload, see Docs/RecompOnlinePortInventory.md): a host that answered the ping but carries no payload attribute is stored as not dedicated
    /// and not ending (they only order the hosts: "dedicated" and "fun" are sort flags, not required flags).
    /// </summary>
    void StoreRetailQoS(T6ProbeHost host)
    {
        if (host.Session.Find(T6SessionAttr.PingMs) is not { } ping)
            return;
        bool dedicated = false, ending = false;
        if (host.Session.Find(T6SessionAttr.QosPayload) is { } text && T6RetailQosPayload.TryParseHex(text.StringValue, out var payload))
        {
            dedicated = payload.IsDedicated;
            ending = payload.IsMatchEnding;
        }
        prober_.StoreQoS(host, (int)ping.IntValue, payloadKnown: true, dedicated, ending);
    }

    /// <summary>cl_systemlink_join.cpp [recomp]: STATE_QOS_COMPLETE -> ++hostIndex; none left -> STATE_NO_HOSTS; else the connect (here the engine session join) -> STATE_ASSOCIATING.</summary>
    void PickNext(int now)
    {
        ++hostIndex_;
        if (hostIndex_ >= prober_.HostCount)
        {
            // Every valid host failed or none was valid: the next pass widens the search, else the search is exhausted.
            nextFindAt_ = now + options_.NextTaskDelayMs;
            State = !retailStaged_ && pass_ + 1 >= options_.Passes.Length ? StateSearchExhausted : StateNoHosts;
            return;
        }
        candidate_ = prober_.Hosts[hostIndex_];
        retries_ = 0;
        retryAt_ = 0;
        join_ = null;
        State = StateAssociating;
    }

    void FrameJoin(int now)
    {
        if (candidate_ == null)
        {
            State = StateHostFailed;
            return;
        }
        if (join_ == null)
        {
            if (retryAt_ != 0 && now < retryAt_)
                return;
            join_ = online_.JoinSession(candidate_.Session.Id);
        }
        if (!join_.IsDone)
            return;
        var op = join_;
        if (op.IsFailed)
        {
            // Our own session of the kind may still be leaving (the engine completes the leave in its frame): retry a few times.
            if (op.Result.Code == OnlineResultCode.AlreadyExists && retries_ < options_.JoinRetries)
            {
                ++retries_;
                join_ = null;
                retryAt_ = now + options_.JoinRetryMs;
                return;
            }
            LastError = op.Result.Code.ToString();
            history_.Blacklist(candidate_.Session.Id);
            ++HostsFailed;
            State = StateHostFailed;
            return;
        }
        JoinedHost = op.Value ?? candidate_.Session;
        JoinReady = true;
    }
}

/// <summary>The lobby rules of the public game lobby that need no memory (recomp cl_party_frame.cpp / partyhost.cpp).</summary>
internal static class T6LobbyRules
{
    /// <summary>
    /// PartyHost_UpdatePlayerHiding (t6mp 007f4b50; the engine's 00500c30 [recomp-unproven], same body): the lobby flags' "hidden" bit (2). partyId 1 or not a public online session:
    /// cleared. League play (game mode 6): hidden until the states 0x10 / 0x20. Otherwise hidden while fewer than party_matchedPlayerCount members. <paramref name="reveal"/> is true
    /// when a hidden lobby becomes visible (retail then calls RandomPermute).
    /// </summary>
    public static byte UpdatePlayerHiding(byte lobbyFlags, int partyId, bool onlinePublic, bool league, int members, int matchedPlayerCount, out bool reveal)
    {
        reveal = false;
        if (partyId == 1 || !onlinePublic)
            return (byte)(lobbyFlags & 0xfd);
        if (!league)
        {
            if (members < matchedPlayerCount)
                return (byte)(lobbyFlags | 2);
        }
        else if ((lobbyFlags & 0xfc) != 0x10 && (lobbyFlags & 0xfc) != 0x20)
        {
            return (byte)(lobbyFlags | 2);
        }
        reveal = (lobbyFlags & 2) != 0;
        return (byte)(lobbyFlags & 0xfd);
    }

    /// <summary>
    /// PartyHost_ShouldAutoStart, the online arm (t6mp 007f7fb0 [recomp] cl_party_frame.cpp): enough members (party_minplayers), the clients ready, the teams ready, the league ready; with a
    /// ready percent required and nobody but ourselves (unless party_readyAllowOnlyLocalPlayers) no start; and 1000 ms since the migration quality calculation (NOT RETAIL: migration is
    /// disabled, the calculation never runs, the condition holds).
    /// </summary>
    public static bool ShouldAutoStart(int members, int minPlayers, bool clientsReady, bool teamsReady, bool leagueReady, float readyPercentRequired,
                                       bool readyAllowOnlyLocalPlayers, int localMembers)
    {
        if (members < minPlayers || !clientsReady || !teamsReady || !leagueReady)
            return false;
        if (readyPercentRequired > 0.0f && !readyAllowOnlyLocalPlayers && members == localMembers)
            return false;
        return true;
    }

    /// <summary>Party_EnoughClientsAreReady 00615020.</summary>
    public static bool EnoughClientsAreReady(int ready, int notReady, float readyPercentRequired)
    {
        if (readyPercentRequired <= 0.0f)
            return true;
        if (ready == 0 && notReady == 0)
            return false;
        return ready >= (notReady + ready) * readyPercentRequired;
    }
}
