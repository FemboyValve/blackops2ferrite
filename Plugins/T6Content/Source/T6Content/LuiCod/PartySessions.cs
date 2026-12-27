using System.Text;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// O3 (Docs/T6OnlinePlan.md section 11): the retail Live sessions mapped onto the engine's sessions, memory independent.
//
// This file is the PURE half: no VM memory, no dvars, only the IT6Online seam. It turns what retail kept in g_matchmakingInfo (the
// MatchMakingInfo object, t6mp 006fc840), the session create flags (006efb70's privacy fold) and the QoS payload
// (Session_BuildQoSPayload recomp 007d8a00) into the engine's settings, searchable / non-searchable attributes and visibility,
// and keeps the engine session alive (create, modify by diff, visibility change, leave, presence join info). The memory half
// (XSessionCreate's matchmaking arm, the TaskManager2 tasks, the periodic update) is Party.EngineSession.cs.
//
// Evidence tags used in the comments of both halves:
//   [recomp-unproven] the recomp's sources (I:/github/BlackOps2/Engine/src, Engine/Include/ghidra_types.h): Demonware-adjacent, unproven
//   [R] the port's own t6mp transcription comments (the reference t6mp image is not on this machine)
//   [W] general platform knowledge (XDK session flag names), NOT confirmed against either image
//   [I] inference from the shape of the recovered code
// NOT RETAIL: Demonware's matchmaking session (dwCreateSession / dwUpdateSession / dwDeleteSession / dwFindSessions / QoS probes)
// is replaced by the engine's online sessions.
// ============================================================================

/// <summary>Who may find or join a session, from the retail create flags: the fold of Party_ApplyPrivacy (t6mp 006efb70).</summary>
internal enum T6SessionPrivacy
{
    /// <summary>No privacy bit: found by searches and by friends.</summary>
    Public = 0,
    /// <summary>Flag 0x40 (setting 1) [R]: JOIN_VIA_PRESENCE_FRIENDS_ONLY [W]: friends only, not in searches.</summary>
    FriendsOnly = 1,
    /// <summary>Flag 0x200 (setting 2) [R]: JOIN_VIA_PRESENCE_DISABLED [W]: invited users only.</summary>
    InviteOnly = 2,
    /// <summary>Flags 0x300 (setting 3) [R]: invites disabled as well [W]: nobody joins (the engine has no stronger state than invite-only,
    /// the party code refuses the invite itself).</summary>
    Closed = 3,
}

/// <summary>What is known when a session is created: the retail Session_StartHost arguments and the dvars read at that point.</summary>
internal sealed class T6SessionDescription
{
    /// <summary>The engine kind: the awake g_partyData is a Party, the awake g_lobbyData a Match (design decision D1).</summary>
    public OnlineSessionKind Kind { get; init; } = OnlineSessionKind.Party;
    /// <summary>sSessionModeState &amp; 0x10: the Zombies product.</summary>
    public bool Zombies { get; init; }
    /// <summary>numPrivateSlots + numPublicSlots of Session_StartHost.</summary>
    public int MaxMembers { get; init; } = 18;
    /// <summary>The retail session flags (SessionData +0x58): 8 matchmaking, 0x40 / 0x200 / 0x300 privacy, 0x400 no join in progress.</summary>
    public int SessionFlags { get; init; }
    /// <summary>party_joinInProgressAllowed.</summary>
    public bool JoinInProgressAllowed { get; init; } = true;
    /// <summary>The bucket's build part; null is <see cref="T6SessionMapping.BuildHash"/>.</summary>
    public string? BuildHash { get; init; }
    /// <summary>The log name ("party", "lobby").</summary>
    public string Name { get; init; } = "";
    /// <summary>A game lobby of a public online match (game mode 0 / 6): found by Find Match whatever the party privacy setting says (retail: the Demonware matchmaking session is listed by its showmm flag; the privacy bits only govern friends' joins of private parties). NOT RETAIL: the engine session is advertised in search, the showmm attribute is what hides it.</summary>
    public bool PublicMatchmaking { get; init; }
}

/// <summary>
/// The session facts retail published: the MatchMakingInfo fields (struct offsets of the recomp's Engine/Include/ghidra_types.h [recomp-unproven]: +0x13c m_SERVER_TYPE .. +0x16c m_GEO_4, re-read) and the QoS payload bits. A value record:
/// two snapshots are equal when nothing the attributes carry changed.
/// </summary>
internal sealed record T6SessionInfo
{
    // ---- MatchMakingInfo (offsets of the recomp's Engine/Include/ghidra_types.h struct in the comments, the same offsets as t6mp's 0x180-byte object) -------------
    /// <summary>m_NETCODE_VERSION +0x144 (0x82b).</summary>
    public int NetcodeVersion { get; init; } = 0x82b;
    /// <summary>m_PLAYLIST_VERSION +0x14c: the playlist file hash (Playlists.cs, NOT RETAIL: retail's came with the Demonware file).</summary>
    public uint PlaylistVersion { get; init; }
    /// <summary>m_PLAYLIST_NUMBER +0x150 (+1000 in Zombies, Live_SetPlaylistNum 007d8530 [recomp-unproven]).</summary>
    public int PlaylistNumber { get; init; }
    /// <summary>m_MAP_PACKS +0x148.</summary>
    public int MapPacks { get; init; }
    /// <summary>m_TEAM_SIZE_MAX +0x158 (Live_SetTeamSizeRange 007d88a0 [recomp-unproven]).</summary>
    public int TeamSizeMax { get; init; }
    /// <summary>m_IS_EMPTY +0x154.</summary>
    public bool IsEmpty { get; init; }
    /// <summary>m_SHOW_IN_MATCHMAKING +0x140: the host wants players.</summary>
    public bool ShowInMatchmaking { get; init; }
    /// <summary>m_SERVER_TYPE +0x13c (1000 client; 2000 dedicated, 0x7d0 [recomp-unproven]).</summary>
    public int ServerType { get; init; } = 1000;
    /// <summary>m_GEO_1..4 +0x160..+0x16c (0x7fffffff when unknown [recomp-unproven]).</summary>
    public int Geo1 { get; init; }
    public int Geo2 { get; init; }
    public int Geo3 { get; init; }
    public int Geo4 { get; init; }
    /// <summary>m_SKILL +0x15c (Party_GetPartyAverageSkill; 0 until that is transcribed).</summary>
    public float Skill { get; init; }

    // ---- Session_BuildQoSPayload (recomp 007d8a00 [recomp-unproven]): netcode (16 bits), mode bit, slots free (6), max local players (3), guests, ending soon, challenging ----
    public int SlotsFree { get; init; }
    public int MaxLocalPlayers { get; init; } = 1;
    public bool AllowGuests { get; init; }
    public bool MatchEndingSoon { get; init; }
    /// <summary>clientUIActives[0].connectionState == CA_CHALLENGING: the host is joining something.</summary>
    public bool Joining { get; init; }

    // ---- presence and lobby ---------------------------------------------------------------------------------------------------
    public string Map { get; init; } = "";
    public string Gametype { get; init; } = "";
    /// <summary>Live_SetZmLocationContext (007d8680): ui_zm_mapstartlocation.</summary>
    public string ZmLocation { get; init; } = "";
    /// <summary>ui_zm_gamemodegroup.</summary>
    public string ZmGroup { get; init; } = "";
    /// <summary>IT6Online.LocalPingLocation (the engine's is base64 text of the platform blob).</summary>
    public string PingLocation { get; init; } = "";
    /// <summary>The lobby flags byte (party +0x9620: the lobby state).</summary>
    public int LobbyState { get; init; }
}

/// <summary>The mapping rules: bucket, settings, attributes, visibility. Pure functions.</summary>
internal static class T6SessionMapping
{
    /// <summary>The product part of the bucket.</summary>
    public const string Product = "ferrite.bo2csharp";

    static readonly Lazy<string> s_buildHash = new(() =>
        Convert.ToHexString(typeof(T6SessionMapping).Assembly.ManifestModule.ModuleVersionId.ToByteArray(), 0, 8).ToLowerInvariant());

    /// <summary>
    /// The build part of the bucket: the first 8 bytes (hex) of the T6Content assembly's module version id (it changes with every
    /// compile, so two different builds never match each other: the wire formats of two builds are not promised compatible). The only
    /// build identity the project carries (no generated build id / version stamp exists in the tree). <see cref="BuildHashOverride"/>
    /// replaces it (tests; a developer joining two builds on purpose).
    /// </summary>
    public static string BuildHash => BuildHashOverride is { Length: > 0 } ? BuildHashOverride : s_buildHash.Value;

    public static string? BuildHashOverride { get; set; }

    /// <summary>"ferrite.bo2csharp/&lt;mp|zm&gt;/&lt;build hash&gt;".</summary>
    public static string Bucket(bool zombies, string? buildHash = null) =>
        Product + "/" + (zombies ? "zm" : "mp") + "/" + (buildHash is { Length: > 0 } ? buildHash : BuildHash);

    /// <summary>The privacy bits of the retail session flags [R] (the fold is t6mp 006efb70; the bit meanings are [W]).</summary>
    public static T6SessionPrivacy PrivacyFromFlags(int flags)
    {
        if ((flags & 0x300) == 0x300) return T6SessionPrivacy.Closed;
        if ((flags & 0x200) != 0) return T6SessionPrivacy.InviteOnly;
        if ((flags & 0x40) != 0) return T6SessionPrivacy.FriendsOnly;
        return T6SessionPrivacy.Public;
    }

    /// <summary>The engine's three visibility facts for a privacy.</summary>
    public static T6OnlineVisibility Visibility(T6SessionPrivacy privacy) => privacy switch
    {
        T6SessionPrivacy.Public => new T6OnlineVisibility(AdvertisedInSearch: true, VisibleToFriends: true, InviteOnly: false),
        T6SessionPrivacy.FriendsOnly => new T6OnlineVisibility(false, true, false),
        _ => new T6OnlineVisibility(false, false, true),
    };

    /// <summary>Join in progress: the dvar and not the retail 0x400 bit [W] (the theater flags 0x700 carry it).</summary>
    public static bool JoinInProgress(int sessionFlags, bool dvarAllowed) => dvarAllowed && (sessionFlags & 0x400) == 0;

    /// <summary>The create settings: bucket, slots, visibility, join in progress and every attribute.</summary>
    public static OnlineSessionSettings Settings(T6SessionDescription description, T6SessionInfo info, int maxValueBytes = 256)
    {
        var privacy = PrivacyFromFlags(description.SessionFlags);
        var visibility = Visibility(description.PublicMatchmaking ? T6SessionPrivacy.Public : privacy);
        var settings = new OnlineSessionSettings
        {
            MaxMembers = Math.Max(description.MaxMembers, 1),
            AdvertisedInSearch = visibility.AdvertisedInSearch,
            VisibleToFriends = visibility.VisibleToFriends,
            InviteOnly = visibility.InviteOnly,
            // The platform shows the session in the members' presence: a Party for the friends' join button; a Match likewise.
            PresenceEnabled = true,
            JoinInProgress = JoinInProgress(description.SessionFlags, description.JoinInProgressAllowed),
            Bucket = Bucket(description.Zombies, description.BuildHash),
        };
        foreach (var attribute in Attributes(info, privacy, maxValueBytes)) settings.Attributes.Add(attribute);
        return settings;
    }

    /// <summary>Clips <paramref name="text"/> to <paramref name="maxBytes"/> UTF-8 bytes.</summary>
    static string Clip(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        var builder = new StringBuilder();
        int bytes = 0;
        foreach (char c in text)
        {
            int size = Encoding.UTF8.GetByteCount(c.ToString());
            if (bytes + size > maxBytes) break;
            builder.Append(c);
            bytes += size;
        }
        return builder.ToString();
    }

    /// <summary>
    /// The attributes of a session. Searchable (a Find Match query filters on them): netcode, plver, plnum, mappacks, teamsize, isempty,
    /// showmm, srvtype, geo1..geo4. Not searchable: map, gametype, zmloc, zmgroup, ploc, slotsfree, lobbystate, privacy, skill,
    /// maxlocal, guests, endsoon, joining. Strings are clipped to the platform's value limit; an empty string is omitted; a ping location
    /// longer than the limit is omitted (the searcher then has no estimate for that host).
    /// </summary>
    public static List<OnlineAttribute> Attributes(T6SessionInfo info, T6SessionPrivacy privacy, int maxValueBytes = 256)
    {
        var list = new List<OnlineAttribute>(32)
        {
            OnlineAttribute.OfInt64("netcode", info.NetcodeVersion, searchable: true),
            OnlineAttribute.OfInt64("plver", info.PlaylistVersion, searchable: true),
            OnlineAttribute.OfInt64("plnum", info.PlaylistNumber, searchable: true),
            OnlineAttribute.OfInt64("mappacks", info.MapPacks, searchable: true),
            OnlineAttribute.OfInt64("teamsize", info.TeamSizeMax, searchable: true),
            OnlineAttribute.OfInt64("isempty", info.IsEmpty ? 1 : 0, searchable: true),
            OnlineAttribute.OfInt64("showmm", info.ShowInMatchmaking ? 1 : 0, searchable: true),
            OnlineAttribute.OfInt64("srvtype", info.ServerType, searchable: true),
            OnlineAttribute.OfInt64("geo1", info.Geo1, searchable: true),
            OnlineAttribute.OfInt64("geo2", info.Geo2, searchable: true),
            OnlineAttribute.OfInt64("geo3", info.Geo3, searchable: true),
            OnlineAttribute.OfInt64("geo4", info.Geo4, searchable: true),
            OnlineAttribute.OfInt64("slotsfree", info.SlotsFree),
            OnlineAttribute.OfInt64("lobbystate", info.LobbyState),
            OnlineAttribute.OfInt64("privacy", (int)privacy),
            OnlineAttribute.OfDouble("skill", info.Skill),
            OnlineAttribute.OfInt64("maxlocal", info.MaxLocalPlayers),
            OnlineAttribute.OfBool("guests", info.AllowGuests),
            OnlineAttribute.OfBool("endsoon", info.MatchEndingSoon),
            OnlineAttribute.OfBool("joining", info.Joining),
        };
        void Text(string key, string value)
        {
            if (value.Length > 0) list.Add(OnlineAttribute.OfString(key, Clip(value, maxValueBytes)));
        }
        Text("map", info.Map);
        Text("gametype", info.Gametype);
        Text("zmloc", info.ZmLocation);
        Text("zmgroup", info.ZmGroup);
        if (info.PingLocation.Length > 0 && Encoding.UTF8.GetByteCount(info.PingLocation) <= maxValueBytes)
            list.Add(OnlineAttribute.OfString("ploc", info.PingLocation));
        return list;
    }
}

/// <summary>
/// One engine session of the party system (retail: one SessionData with its Demonware matchmaking session). Created through
/// <see cref="IT6Online"/>; later changes go out as a diff. Game thread only.
/// </summary>
internal sealed class T6PartySession
{
    const int MaxValueBytes = 256;

    readonly IT6Online online_;
    readonly T6OnlineOp<T6OnlineSession> create_;
    readonly Dictionary<string, OnlineAttribute> published_ = new();
    T6SessionInfo? pendingInfo_;
    T6SessionPrivacy? pendingPrivacy_;
    T6SessionPrivacy privacy_;
    bool left_;

    public T6PartySession(IT6Online online, T6SessionDescription description, T6SessionInfo info)
    {
        online_ = online;
        Description = description;
        Info = info;
        privacy_ = description.PublicMatchmaking ? T6SessionPrivacy.Public : T6SessionMapping.PrivacyFromFlags(description.SessionFlags);
        var settings = T6SessionMapping.Settings(description, info, MaxValueBytes);
        foreach (var attribute in settings.Attributes) published_[attribute.Key] = attribute;
        LuiCodSeam.Print($"T6 session: creating a {description.Kind} session bucket '{settings.Bucket}' max {settings.MaxMembers} advertised {settings.AdvertisedInSearch} friends {settings.VisibleToFriends} inviteOnly {settings.InviteOnly} joinInProgress {settings.JoinInProgress} attributes: " +
            string.Join(" ", settings.Attributes.Select(a => a.Key + "=" + a + (a.Searchable ? "(s)" : ""))) + "\n");
        create_ = online.CreateSession(description.Kind, settings);
        create_.Then(() =>
        {
            LuiCodSeam.Print(create_.IsOk ? $"T6 session: the {description.Kind} session {Convert.ToHexString(create_.Value!.Id.GetBytes())} is created\n"
                : $"T6 session: creating the {description.Kind} session failed: {create_.Result}\n");
            Flush();
        });
    }

    public T6SessionDescription Description { get; }
    public OnlineSessionKind Kind => Description.Kind;
    /// <summary>The latest snapshot given (created with, or by <see cref="Modify"/>).</summary>
    public T6SessionInfo Info { get; private set; }
    public T6SessionPrivacy Privacy => privacy_;

    /// <summary>The create call (poll IsDone / IsOk; a TaskManager2 task waits on it).</summary>
    public T6OnlineOp<T6OnlineSession> CreateOp => create_;
    public bool IsCreated => create_.IsOk && !left_;
    public bool IsFailed => create_.IsFailed;
    public bool Left => left_;
    /// <summary>The engine session id; default until created.</summary>
    public OnlineSessionId Id => create_.IsOk ? create_.Value!.Id : default;

    /// <summary>The attributes last sent (test / diagnostics).</summary>
    public IReadOnlyDictionary<string, OnlineAttribute> Published => published_;

    /// <summary>
    /// Brings the session to <paramref name="info"/> / <paramref name="privacy"/>: the changed attributes (SetSessionAttributes) and a
    /// changed privacy (SetSessionVisibility). Returns the calls started (empty: nothing changed, or not created yet: the change is kept and
    /// applied when the create completes).
    /// </summary>
    public IReadOnlyList<T6OnlineOp> Modify(T6SessionInfo info, T6SessionPrivacy privacy)
    {
        Info = info;
        if (left_) return [];
        if (!create_.IsOk)
        {
            pendingInfo_ = info;
            pendingPrivacy_ = privacy;
            return [];
        }
        var ops = new List<T6OnlineOp>(2);
        var changed = new List<OnlineAttribute>();
        foreach (var attribute in T6SessionMapping.Attributes(info, privacy, MaxValueBytes))
        {
            if (published_.TryGetValue(attribute.Key, out var old) && old == attribute) continue;
            published_[attribute.Key] = attribute;
            changed.Add(attribute);
        }
        if (Description.PublicMatchmaking) privacy = T6SessionPrivacy.Public;   // the visibility of a public matchmaking lobby does not follow the party privacy setting
        if (changed.Count > 0)
            LuiCodSeam.Print($"T6 session: updating the {Kind} session {Convert.ToHexString(Id.GetBytes())}: " + string.Join(" ", changed.Select(a => a.Key + "=" + a)) + "\n");
        if (changed.Count > 0) ops.Add(online_.SetSessionAttributes(Id, changed));
        if (privacy != privacy_)
        {
            privacy_ = privacy;
            ops.Add(online_.SetSessionVisibility(Id, T6SessionMapping.Visibility(privacy)));
        }
        return ops;
    }

    /// <summary>Applies what was asked while the create ran.</summary>
    void Flush()
    {
        if (left_ || !create_.IsOk) return;
        if (pendingInfo_ is { } info)
        {
            var privacy = pendingPrivacy_ ?? privacy_;
            pendingInfo_ = null;
            pendingPrivacy_ = null;
            Modify(info, privacy);
        }
    }

    /// <summary>Leaves the engine session (a create still running leaves as soon as it completes). The object is dead afterwards.</summary>
    public T6OnlineOp? Leave()
    {
        if (left_) return null;
        left_ = true;
        if (create_.IsOk) return online_.LeaveSession(create_.Value!.Id);
        if (!create_.IsDone)
            create_.Then(() =>
            {
                if (create_.IsOk) online_.LeaveSession(create_.Value!.Id);
            });
        return null;
    }

    internal void MarkLost() => left_ = true;
}

/// <summary>
/// The party system's engine sessions: at most one Party and one Match session. Design D1: one AWAKE party at a time; the awake
/// g_partyData is the Party session, the awake g_lobbyData the Match session. Party_Sleep makes the members leave the Party session
/// (keep-together recreates it on the next awake); a sleeping Match session is kept (it survives the map load). The join info of the
/// platform presence ("+connect_lobby &lt;session id&gt;") follows the awake session while it is created and joinable.
/// </summary>
internal sealed class T6PartySessions : IDisposable
{
    /// <summary>The text a friend's join button hands back; parsed by the O5 join code.</summary>
    public const string ConnectPrefix = "+connect_lobby ";

    readonly IT6Online online_;
    readonly T6PartySession?[] sessions_ = new T6PartySession?[3];
    readonly (T6SessionDescription Description, T6SessionInfo Info)?[] last_ = new (T6SessionDescription, T6SessionInfo)?[3];
    readonly bool[] awake_ = new bool[3];
    string presence_ = "";
    bool disposed_;

    public T6PartySessions(IT6Online online)
    {
        online_ = online;
        online_.SessionLost += OnSessionLost;
    }

    public IT6Online Online => online_;
    /// <summary>The join info currently published ("" none).</summary>
    public string PresenceJoinInfo => presence_;

    public T6PartySession? Get(OnlineSessionKind kind) => sessions_[(int)kind];
    public bool IsAwake(OnlineSessionKind kind) => awake_[(int)kind];

    /// <summary>Creates the session of <paramref name="description"/>'s kind (a previous one of that kind is left first).</summary>
    public T6PartySession Create(T6SessionDescription description, T6SessionInfo info)
    {
        int index = (int)description.Kind;
        sessions_[index]?.Leave();
        var session = new T6PartySession(online_, description, info);
        sessions_[index] = session;
        last_[index] = (description, info);
        RefreshPresence();
        return session;
    }

    /// <summary>Records the awake flag without side effects (the adapter seeds it from the party memory).</summary>
    public void SetAwake(OnlineSessionKind kind, bool awake)
    {
        awake_[(int)kind] = awake;
        RefreshPresence();
    }

    /// <summary>Party_Awake: the kind is the awake party. A Party session that was left on sleep is recreated (keep-together).</summary>
    public void Awake(OnlineSessionKind kind)
    {
        int index = (int)kind;
        awake_[index] = true;
        if (kind == OnlineSessionKind.Party && sessions_[index] == null && last_[index] is { } last)
            sessions_[index] = new T6PartySession(online_, last.Description, last.Info);
        RefreshPresence();
    }

    /// <summary>Party_Sleep: the party is no longer awake. The Party session is left (its description is kept for the recreation); a Match
    /// session is retained.</summary>
    public void Sleep(OnlineSessionKind kind)
    {
        int index = (int)kind;
        awake_[index] = false;
        if (kind == OnlineSessionKind.Party && sessions_[index] is { } party)
        {
            party.Leave();
            sessions_[index] = null;
        }
        RefreshPresence();
    }

    /// <summary>Session_DeleteSession: leave and forget (no recreation).</summary>
    public void Delete(OnlineSessionKind kind)
    {
        int index = (int)kind;
        sessions_[index]?.Leave();
        sessions_[index] = null;
        last_[index] = null;
        RefreshPresence();
    }

    /// <summary>Leaves this session object (and forgets its kind's slot when it is the current one).</summary>
    public void Delete(T6PartySession session)
    {
        session.Leave();
        int index = (int)session.Kind;
        if (ReferenceEquals(sessions_[index], session))
        {
            sessions_[index] = null;
            last_[index] = null;
        }
        RefreshPresence();
    }

    /// <summary>The periodic matchmaking-info update (retail 0056d3f0: the modify task): new attributes / privacy of the kind's session.</summary>
    public IReadOnlyList<T6OnlineOp> Modify(OnlineSessionKind kind, T6SessionInfo info, T6SessionPrivacy privacy)
    {
        int index = (int)kind;
        if (last_[index] is { } last) last_[index] = (last.Description, info);
        var session = sessions_[index];
        return session == null ? [] : session.Modify(info, privacy);
    }

    /// <summary>Per frame: presence follows sessions that finished creating or failed.</summary>
    public void Frame() => RefreshPresence();

    /// <summary>Publishes or clears the join info: the awake session (the Party first) that is created and not closed.</summary>
    public void RefreshPresence()
    {
        string want = "";
        foreach (var kind in new[] { OnlineSessionKind.Party, OnlineSessionKind.Match })
        {
            if (awake_[(int)kind] && sessions_[(int)kind] is { IsCreated: true } session && session.Privacy != T6SessionPrivacy.Closed)
            {
                want = ConnectPrefix + session.Id;
                break;
            }
        }
        if (want == presence_) return;
        presence_ = want;
        if (want.Length == 0) online_.ClearPresence();
        else online_.SetPresenceJoinInfo(want);
    }

    /// <summary>Leaves every session and clears the presence (the Live connection dropped, the party system stopped).</summary>
    public void LeaveAll()
    {
        for (int i = 0; i < sessions_.Length; ++i)
        {
            sessions_[i]?.Leave();
            sessions_[i] = null;
            last_[i] = null;
        }
        RefreshPresence();
    }

    void OnSessionLost(T6OnlineSessionLostEvent lost)
    {
        for (int i = 0; i < sessions_.Length; ++i)
        {
            if (sessions_[i] is { IsCreated: true } session && session.Id == lost.Session)
            {
                session.MarkLost();
                sessions_[i] = null;
            }
        }
        RefreshPresence();
    }

    public void Dispose()
    {
        if (disposed_) return;
        disposed_ = true;
        try
        {
            online_.SessionLost -= OnSessionLost;
            LeaveAll();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("T6 online: leaving the party sessions failed: " + error.Message);
        }
    }
}
