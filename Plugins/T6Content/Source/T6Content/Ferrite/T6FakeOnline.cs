using System.Globalization;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// T6FakeOnline: IT6Online over an in-process, deterministic hub of fake users (T6FakeOnlineHub). TEST DOUBLE for the headless flow
// harness (no engine host) and the seam conformance test (T6ContentTests online-seam). One T6FakeOnline = one user; instances attached
// to the same hub see each other's sessions, attributes, membership and datagrams, exactly the semantics the party / prober code gets
// from the engine's sessions and connections:
//   * Sessions: search needs the same bucket, session attributes flagged Searchable for filters, the distance's ping bound (Near 50 /
//     Default 100 / Far 250 ms / Worldwide any, from the users' ping locations), enough open slots, advertised and not invite-only,
//     join-in-progress allowed when running. A user is in at most one session per kind. The creator owns it; when the owner leaves the
//     longest-standing member inherits; the last member leaving destroys it. Owner-only: session attributes, in-progress, game host,
//     visibility, kick, transfer. Kick is enforced (the kicked user gets its own MemberLeft with Kicked).
//   * Events reach the OTHER members (the actor knows what it did); they are raised inside Pump of the receiving instance.
//   * Connections: connect needs a listening channel of the purpose on the target; with AcceptMembersOnly (default, the engine's
//     default policy) the two must share a session or the target must have AllowPeer'd the connector. The connector's op completes with
//     its id at once (state Connecting); Connected fires on both ends when the target accepts. Datagrams: unreliable ones obey
//     DatagramLossPercent (seeded PRNG) and the 1200-byte limit, every send obeys DatagramLagSteps; reliable ones are never dropped.
//     Remote identity is authenticated (transport-proven) unless the hub says otherwise.
//   * Time is the hub's step counter (Step()); with AutoStepOnPump every Pump of any instance steps it once. OperationLagSteps delays
//     op completion (and the effect of the call); the default 0 completes an op inside the call, its callbacks still run in Pump.
// ============================================================================
internal sealed class T6FakeOnlineHub
{
    static readonly Dictionary<string, T6FakeOnlineHub> Named = new(StringComparer.Ordinal);

    internal readonly object Gate = new();
    readonly Dictionary<string, FakeUser> users_ = new(StringComparer.Ordinal);
    readonly Dictionary<ulong, SessionState> sessions_ = new();
    readonly List<(long Due, long Order, Action Run)> delayed_ = [];
    readonly List<(string User, OnlineSessionId Session)> inviteUiShown_ = [];
    long step_, order_;
    ulong nextSession_ = 1, nextConnection_ = 1;
    uint rng_;

    public T6FakeOnlineHub(string name = "hub", uint seed = 1)
    {
        Name = name;
        rng_ = seed == 0 ? 1u : seed;
    }

    /// <summary>The process-wide hub of that name (created on first use), so two sessions of one process can share one by name.</summary>
    public static T6FakeOnlineHub Get(string name)
    {
        lock (Named)
        {
            if (!Named.TryGetValue(name, out var hub)) Named[name] = hub = new T6FakeOnlineHub(name);
            return hub;
        }
    }

    public string Name { get; }

    // ---- options (set before use) ---------------------------------------------------------------------------------------------------
    /// <summary>Percent (0..100) of unreliable datagrams dropped, by the hub's seeded generator (deterministic for one send order).</summary>
    public int DatagramLossPercent { get; set; }
    /// <summary>Hub steps between a send and the receiver's inbox (0 = at once).</summary>
    public int DatagramLagSteps { get; set; }
    /// <summary>Hub steps between a call and its effect / completion (0 = inside the call).</summary>
    public int OperationLagSteps { get; set; }
    /// <summary>Every Pump of an instance steps the hub once (the flow harness); a test steps by hand with this off.</summary>
    public bool AutoStepOnPump { get; set; } = true;
    /// <summary>Incoming connections need a shared session or an AllowPeer (the engine's default accept policy).</summary>
    public bool AcceptMembersOnly { get; set; } = true;
    /// <summary>Remote identity reports IsAuthenticated (transport-proven); false models a platform that only forwards claims.</summary>
    public bool TransportAuthenticated { get; set; } = true;
    /// <summary>Kick removes the member (OnlineCapability.EnforcedKick); false answers NotSupported like a lobby without enforcement.</summary>
    public bool EnforcedKick { get; set; } = true;
    public int MaxUnreliableBytes { get; set; } = 1200;
    public int BasePingMilliseconds { get; set; } = 10;
    public HashSet<OnlineCapability> DisabledCapabilities { get; } = [];

    // ---- observation ----------------------------------------------------------------------------------------------------------------
    public long StepCount => step_;
    public int DatagramsSent { get; private set; }
    public int DatagramsDropped { get; private set; }
    public int SessionCount { get { lock (Gate) return sessions_.Count; } }
    public IReadOnlyList<(string User, OnlineSessionId Session)> InviteUiShown { get { lock (Gate) return [.. inviteUiShown_]; } }
    /// <summary>Called (inside the call, hub locked) when a user opens the invite UI; the test answers with Invite / AcceptInvite.</summary>
    public Action<string, OnlineSessionId>? InviteUiRequested { get; set; }

    public string? JoinInfoOf(string user)
    {
        lock (Gate) return users_.TryGetValue(user, out var found) ? found.JoinInfo : null;
    }

    /// <summary>The session's search / friends / invite-only state (null: no such session). Observation for the O3 tests.</summary>
    public T6OnlineVisibility? VisibilityOf(OnlineSessionId session)
    {
        lock (Gate)
        {
            var state = Find(session);
            return state == null ? null : new T6OnlineVisibility(state.Advertised, state.VisibleToFriends, state.InviteOnly);
        }
    }

    public IReadOnlyList<OnlineSessionId> SessionIds
    {
        get { lock (Gate) return [.. sessions_.Values.OrderBy(s => s.Number).Select(s => s.Id)]; }
    }

    // ---- control --------------------------------------------------------------------------------------------------------------------

    /// <summary>Attaches a new fake user (a T6FakeOnline); a name is attached once at a time.</summary>
    public T6FakeOnline Attach(string user, bool signedIn = true, string pingLocation = "0,0")
    {
        lock (Gate)
        {
            if (users_.TryGetValue(user, out var existing) && existing.Instance != null)
                throw new InvalidOperationException($"fake online user '{user}' is already attached to hub '{Name}'");
            var record = existing ?? new FakeUser(user, (ulong)users_.Count + 1);
            users_[user] = record;
            var instance = new T6FakeOnline(this, record, signedIn, pingLocation);
            record.Instance = instance;
            foreach (var other in users_.Values)
                if (other != record) other.Instance?.RaiseFriendsChanged();
            return instance;
        }
    }

    /// <summary>Runs one hub step: delayed operations and datagrams that are due.</summary>
    public void Step()
    {
        List<Action> due = [];
        lock (Gate)
        {
            ++step_;
            var ready = delayed_.Where(item => item.Due <= step_).OrderBy(item => item.Due).ThenBy(item => item.Order).ToList();
            foreach (var item in ready)
            {
                delayed_.Remove(item);
                due.Add(item.Run);
            }
        }
        foreach (var run in due) run();
    }

    /// <summary>Steps until nothing is scheduled (bounded).</summary>
    public void Drain(int maxSteps = 64)
    {
        for (int i = 0; i < maxSteps; ++i)
        {
            bool any;
            lock (Gate) any = delayed_.Count > 0;
            if (!any) return;
            Step();
        }
    }

    /// <summary>The platform ends <paramref name="user"/>'s membership of the session without the user asking (it gets SessionLost, the others MemberLeft Disconnected).</summary>
    public void LoseSession(string user, OnlineSessionId session, uint platformReason = 1)
    {
        lock (Gate)
        {
            if (!users_.TryGetValue(user, out var record) || !sessions_.TryGetValue(KeyOf(session), out var state) || !state.Members.Contains(record)) return;
            RemoveMember(state, record, OnlineLeaveReason.Disconnected, notifyLeaver: false);
            record.Instance?.RaiseSessionLost(new T6OnlineSessionLostEvent(session, platformReason));
        }
    }

    /// <summary>The user's process dies or loses the network: every session lost, every connection closed.</summary>
    public void DropUser(string user)
    {
        lock (Gate)
        {
            if (!users_.TryGetValue(user, out var record)) return;
            foreach (var state in sessions_.Values.Where(s => s.Members.Contains(record)).ToList())
            {
                RemoveMember(state, record, OnlineLeaveReason.Disconnected, notifyLeaver: false);
                record.Instance?.RaiseSessionLost(new T6OnlineSessionLostEvent(state.Id, 1));
            }
            foreach (var channel in record.Channels.Values.ToList()) channel.CloseAll(0, "user dropped");
        }
    }

    /// <summary>A friend invites <paramref name="to"/> (InviteReceived; an invite-only session then admits them).</summary>
    public void Invite(string from, string to, OnlineSessionId session)
    {
        lock (Gate)
        {
            if (!users_.TryGetValue(to, out var target) || !users_.TryGetValue(from, out var sender)) return;
            if (sessions_.TryGetValue(KeyOf(session), out var state)) state.Invited.Add(target);
            target.InviteFrom[KeyOf(session)] = sender;
            target.Instance?.RaiseInvite(new OnlineInvite(new LocalUser(target.Handle), false, session, sender.Id), accepted: false);
        }
    }

    /// <summary>The user accepted an invite in the overlay: InviteAccepted fires, or with <paramref name="deferred"/> the invite is kept for TakePendingInvites.</summary>
    public void AcceptInvite(string user, OnlineSessionId session, bool deferred = false)
    {
        lock (Gate)
        {
            if (!users_.TryGetValue(user, out var target)) return;
            target.InviteFrom.TryGetValue(KeyOf(session), out var sender);
            if (sessions_.TryGetValue(KeyOf(session), out var state)) state.Invited.Add(target);
            var invite = new OnlineInvite(new LocalUser(target.Handle), true, session, sender?.Id);
            if (deferred) target.PendingInvites.Add(invite);
            else target.Instance?.RaiseInvite(invite, accepted: true);
        }
    }

    /// <summary>A join chosen in the overlay / a launch argument: JoinRequested fires, or with <paramref name="deferred"/> it is kept for TakePendingJoinIntent.</summary>
    public void RequestJoin(string user, string from, string connect, bool deferred = false)
    {
        lock (Gate)
        {
            if (!users_.TryGetValue(user, out var target)) return;
            users_.TryGetValue(from, out var sender);
            var intent = new OnlineJoinIntent(new LocalUser(target.Handle), sender?.Id, connect);
            if (deferred) target.PendingJoin = intent;
            else target.Instance?.RaiseJoin(intent);
        }
    }

    /// <summary>The friends of <paramref name="of"/> (hub locked by the caller): every other known user, in attach order.</summary>
    internal IReadOnlyList<T6OnlineFriend> FriendsOf(FakeUser of) =>
        users_.Values.Where(u => u != of).OrderBy(u => u.Handle)
            .Select(u => new T6OnlineFriend(u.Id, u.Name, u.Instance != null, u.Instance != null, u.JoinInfo, u.Presence)).ToList();

    // ---- internals ---------------------------------------------------------------------------------------------------------------------

    static ulong KeyOf(OnlineSessionId id)
    {
        var bytes = id.GetBytes();
        return bytes.Length == 8 ? BitConverter.ToUInt64(bytes) : 0;
    }

    void Schedule(int delay, Action run)
    {
        if (delay <= 0)
        {
            run();
            return;
        }
        lock (Gate) delayed_.Add((step_ + delay, order_++, run));
    }

    internal T6OnlineOp<T> Op<T>(T6FakeOnline caller, Func<OnlineResult<T>> work)
    {
        var op = new T6OnlineOp<T>(caller.Dispatcher);
        Schedule(OperationLagSteps, () =>
        {
            OnlineResult<T> result;
            lock (Gate) result = work();
            if (result.IsOk) op.Succeed(result.Value);
            else op.Fail(result.Result);
        });
        return op;
    }

    internal T6OnlineOp VoidOp(T6FakeOnline caller, Func<OnlineResult> work)
    {
        var op = new T6OnlineOp<bool>(caller.Dispatcher);
        Schedule(OperationLagSteps, () =>
        {
            OnlineResult result;
            lock (Gate) result = work();
            if (result.IsOk) op.Succeed(true);
            else op.Fail(result);
        });
        return op;
    }

    internal sealed class FakeUser(string name, ulong handle)
    {
        public readonly string Name = name;
        public readonly ulong Handle = handle;
        public readonly OnlineUserId Id = OnlineUserId.LocalFor("FAKE", name);
        public T6FakeOnline? Instance;
        public string JoinInfo = "";
        public string Presence = "";
        public readonly HashSet<ulong> AllowedPeers = [];
        public readonly Dictionary<string, FakeChannel> Channels = new(StringComparer.Ordinal);
        public readonly Dictionary<ulong, FakeUser> InviteFrom = new();
        public readonly List<OnlineInvite> PendingInvites = [];
        public OnlineJoinIntent? PendingJoin;
    }

    sealed class SessionState
    {
        public ulong Number;
        public OnlineSessionId Id;
        public OnlineSessionKind Kind;
        public FakeUser Owner = null!;
        public readonly List<FakeUser> Members = [];
        public int MaxMembers;
        public bool Advertised, VisibleToFriends, InviteOnly, JoinInProgress, InProgress;
        public string Bucket = "";
        public readonly List<OnlineAttribute> Attributes = [];
        public readonly Dictionary<FakeUser, List<OnlineAttribute>> MemberAttributes = new();
        public OnlineEndpoint? GameHost;
        public readonly HashSet<FakeUser> Invited = [];
    }

    static void Merge(List<OnlineAttribute> into, IEnumerable<OnlineAttribute> changes)
    {
        foreach (var change in changes)
        {
            int at = into.FindIndex(existing => existing.Key == change.Key);
            if (at >= 0) into[at] = change;
            else into.Add(change);
        }
    }

    T6OnlineSession Snapshot(SessionState state, FakeUser? viewer)
    {
        TimeSpan? ping = viewer != null ? PingBetween(viewer.Instance?.PingLocation, state.Owner.Instance?.PingLocation) : null;
        return new T6OnlineSession(state.Id, state.Owner.Id, state.GameHost, state.Kind, state.Members.Count, state.MaxMembers, ping, state.InProgress, [.. state.Attributes]);
    }

    internal TimeSpan? PingBetween(string? a, string? b)
    {
        if (!TryParseLocation(a, out int ax, out int ay) || !TryParseLocation(b, out int bx, out int by)) return null;
        return TimeSpan.FromMilliseconds(BasePingMilliseconds + Math.Abs(ax - bx) + Math.Abs(ay - by));
    }

    static bool TryParseLocation(string? text, out int x, out int y)
    {
        x = y = 0;
        if (string.IsNullOrEmpty(text)) return false;
        int comma = text.IndexOf(',');
        return comma > 0 && int.TryParse(text.AsSpan(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture, out x) &&
            int.TryParse(text.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out y);
    }

    static int? Compare(OnlineAttribute a, OnlineAttribute b)
    {
        if (a.Type != b.Type) return null;
        return a.Type switch
        {
            OnlineAttributeType.String => string.CompareOrdinal(a.StringValue, b.StringValue),
            OnlineAttributeType.Int64 or OnlineAttributeType.Bool => a.IntValue.CompareTo(b.IntValue),
            _ => a.DoubleValue.CompareTo(b.DoubleValue),
        };
    }

    static bool Matches(SessionState state, OnlineQueryFilter filter)
    {
        var attribute = state.Attributes.FirstOrDefault(a => a.Key == filter.Value.Key);
        if (attribute.Key.Length == 0 || !attribute.Searchable) return false;
        if (filter.Compare == OnlineCompare.Near) return attribute.Type == filter.Value.Type;
        int? order = Compare(attribute, filter.Value);
        if (order is not { } value) return false;
        return filter.Compare switch
        {
            OnlineCompare.Equal => value == 0,
            OnlineCompare.NotEqual => value != 0,
            OnlineCompare.Less => value < 0,
            OnlineCompare.LessOrEqual => value <= 0,
            OnlineCompare.Greater => value > 0,
            OnlineCompare.GreaterOrEqual => value >= 0,
            _ => false,
        };
    }

    static int DistanceLimitMs(OnlineSearchDistance distance) => distance switch
    {
        OnlineSearchDistance.Near => 50,
        OnlineSearchDistance.Default => 100,
        OnlineSearchDistance.Far => 250,
        _ => int.MaxValue,
    };

    OnlineResult CheckUser(FakeUser user)
    {
        if (user.Instance == null || user.Instance.SignInState == SignInState.SignedOut) return new OnlineResult(OnlineResultCode.NotSignedIn, "the user is signed out");
        return default;
    }

    SessionState? Find(OnlineSessionId id) => sessions_.TryGetValue(KeyOf(id), out var state) ? state : null;

    static void Others(SessionState state, FakeUser except, Action<T6FakeOnline> send)
    {
        foreach (var member in state.Members)
            if (member != except && member.Instance is { } instance) send(instance);
    }

    // ---- sessions ------------------------------------------------------------------------------------------------------------------------

    internal OnlineResult<T6OnlineSession> CreateSession(FakeUser user, OnlineSessionKind kind, OnlineSessionSettings settings)
    {
        if (CheckUser(user) is { IsError: true } signedOut) return new OnlineResult<T6OnlineSession>(signedOut);
        if (user.Instance!.IsMultiplayerAllowed == false) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.PrivilegeDenied, "multiplayer is not allowed");
        if (sessions_.Values.Any(s => s.Kind == kind && s.Members.Contains(user)))
            return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.AlreadyExists, "the user is already in a session of that kind");
        var state = new SessionState
        {
            Number = nextSession_++,
            Kind = kind,
            Owner = user,
            MaxMembers = Math.Max(settings.MaxMembers, 1),
            Advertised = settings.AdvertisedInSearch,
            VisibleToFriends = settings.VisibleToFriends,
            InviteOnly = settings.InviteOnly,
            JoinInProgress = settings.JoinInProgress,
            Bucket = settings.Bucket,
        };
        state.Id = new OnlineSessionId("FAKE", BitConverter.GetBytes(state.Number));
        state.Members.Add(user);
        Merge(state.Attributes, settings.Attributes);
        sessions_[state.Number] = state;
        return Snapshot(state, user);
    }

    internal OnlineResult<T6OnlineSession> JoinSession(FakeUser user, OnlineSessionId id)
    {
        if (CheckUser(user) is { IsError: true } signedOut) return new OnlineResult<T6OnlineSession>(signedOut);
        if (user.Instance!.IsMultiplayerAllowed == false) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.PrivilegeDenied, "multiplayer is not allowed");
        var state = Find(id);
        if (state == null) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.NotFound, "no such session");
        if (state.Members.Contains(user)) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.AlreadyExists, "already a member");
        if (sessions_.Values.Any(s => s.Kind == state.Kind && s.Members.Contains(user)))
            return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.AlreadyExists, "the user is already in a session of that kind");
        if (state.Members.Count >= state.MaxMembers) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.Full, "the session is full");
        if (state.InviteOnly && !state.Invited.Contains(user)) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.AccessDenied, "the session is invite-only");
        if (state.InProgress && !state.JoinInProgress) return OnlineResult<T6OnlineSession>.Failure(OnlineResultCode.AccessDenied, "the session is in progress");
        state.Members.Add(user);
        Others(state, user, other => other.RaiseMember(T6FakeOnline.MemberEventKind.Joined, new T6OnlineMemberEvent(state.Id, user.Id, OnlineLeaveReason.Unknown)));
        return Snapshot(state, user);
    }

    void RemoveMember(SessionState state, FakeUser member, OnlineLeaveReason reason, bool notifyLeaver)
    {
        state.Members.Remove(member);
        state.MemberAttributes.Remove(member);
        state.Invited.Remove(member);
        if (state.Members.Count == 0)
        {
            sessions_.Remove(state.Number);
            return;
        }
        var left = new T6OnlineMemberEvent(state.Id, member.Id, reason);
        foreach (var other in state.Members) other.Instance?.RaiseMember(T6FakeOnline.MemberEventKind.Left, left);
        if (notifyLeaver) member.Instance?.RaiseMember(T6FakeOnline.MemberEventKind.Left, left);
        if (state.Owner == member)
        {
            state.Owner = state.Members[0];
            var owner = new T6OnlineMemberEvent(state.Id, state.Owner.Id, OnlineLeaveReason.Unknown);
            foreach (var other in state.Members) other.Instance?.RaiseMember(T6FakeOnline.MemberEventKind.Owner, owner);
        }
    }

    internal OnlineResult LeaveSession(FakeUser user, OnlineSessionId id)
    {
        var state = Find(id);
        if (state == null || !state.Members.Contains(user)) return new OnlineResult(OnlineResultCode.NotFound, "not a member of that session");
        RemoveMember(state, user, OnlineLeaveReason.Left, notifyLeaver: false);
        return default;
    }

    internal OnlineResult<IReadOnlyList<T6OnlineSession>> FindSessions(FakeUser user, OnlineSessionQuery query)
    {
        if (CheckUser(user) is { IsError: true } signedOut) return new OnlineResult<IReadOnlyList<T6OnlineSession>>(signedOut);
        int limit = DistanceLimitMs(query.Distance);
        var found = new List<T6OnlineSession>();
        foreach (var state in sessions_.Values.OrderBy(s => s.Number))
        {
            if (!state.Advertised || state.InviteOnly) continue;
            if (query.Bucket.Length > 0 && state.Bucket != query.Bucket) continue;
            if (state.Members.Count >= state.MaxMembers || state.MaxMembers - state.Members.Count < query.MinOpenSlots) continue;
            if (state.InProgress && !state.JoinInProgress) continue;
            if (!query.Filters.All(filter => Matches(state, filter))) continue;
            var snapshot = Snapshot(state, user);
            if (snapshot.PingEstimate is { } ping && ping.TotalMilliseconds > limit) continue;
            found.Add(snapshot);
        }
        found = [.. found.OrderBy(s => s.PingEstimate ?? TimeSpan.MaxValue).Take(Math.Max(query.MaxResults, 0))];
        // C# never applies a user-defined conversion from an interface type, so construct the result explicitly.
        return new OnlineResult<IReadOnlyList<T6OnlineSession>>(found);
    }

    OnlineResult OwnerOnly(FakeUser user, OnlineSessionId id, out SessionState state)
    {
        state = Find(id)!;
        if (state == null || !state.Members.Contains(user)) return new OnlineResult(OnlineResultCode.NotFound, "not a member of that session");
        if (state.Owner != user) return new OnlineResult(OnlineResultCode.AccessDenied, "only the owner may do that");
        return default;
    }

    internal OnlineResult SetAttributes(FakeUser user, OnlineSessionId id, IReadOnlyList<OnlineAttribute> attributes)
    {
        if (OwnerOnly(user, id, out var state) is { IsError: true } denied) return denied;
        Merge(state.Attributes, attributes);
        var changed = new T6OnlineAttributesEvent(id, null, [.. state.Attributes]);
        Others(state, user, other => other.RaiseAttributes(false, changed));
        return default;
    }

    internal OnlineResult SetMemberAttributes(FakeUser user, OnlineSessionId id, IReadOnlyList<OnlineAttribute> attributes)
    {
        var state = Find(id);
        if (state == null || !state.Members.Contains(user)) return new OnlineResult(OnlineResultCode.NotFound, "not a member of that session");
        if (!state.MemberAttributes.TryGetValue(user, out var list)) state.MemberAttributes[user] = list = [];
        Merge(list, attributes);
        var changed = new T6OnlineAttributesEvent(id, user.Id, [.. list]);
        Others(state, user, other => other.RaiseAttributes(true, changed));
        return default;
    }

    internal OnlineResult SetVisibility(FakeUser user, OnlineSessionId id, T6OnlineVisibility visibility)
    {
        if (OwnerOnly(user, id, out var state) is { IsError: true } denied) return denied;
        state.Advertised = visibility.AdvertisedInSearch;
        state.VisibleToFriends = visibility.VisibleToFriends;
        state.InviteOnly = visibility.InviteOnly;
        return default;
    }

    internal OnlineResult SetInProgress(FakeUser user, OnlineSessionId id, bool inProgress)
    {
        if (OwnerOnly(user, id, out var state) is { IsError: true } denied) return denied;
        state.InProgress = inProgress;
        return default;
    }

    internal OnlineResult SetGameHost(FakeUser user, OnlineSessionId id, OnlineEndpoint host)
    {
        if (OwnerOnly(user, id, out var state) is { IsError: true } denied) return denied;
        state.GameHost = host;
        var changed = new T6OnlineGameHostEvent(id, host);
        Others(state, user, other => other.RaiseGameHost(changed));
        return default;
    }

    internal OnlineResult Kick(FakeUser user, OnlineSessionId id, OnlineUserId member)
    {
        if (!EnforcedKick) return new OnlineResult(OnlineResultCode.NotSupported, "kick is not enforced on this platform");
        if (OwnerOnly(user, id, out var state) is { IsError: true } denied) return denied;
        var target = state.Members.FirstOrDefault(m => m.Id == member);
        if (target == null) return new OnlineResult(OnlineResultCode.NotFound, "not a member");
        if (target == user) return new OnlineResult(OnlineResultCode.InvalidArgument, "the owner cannot kick itself");
        RemoveMember(state, target, OnlineLeaveReason.Kicked, notifyLeaver: true);
        return default;
    }

    internal OnlineResult TransferOwner(FakeUser user, OnlineSessionId id, OnlineUserId member)
    {
        if (OwnerOnly(user, id, out var state) is { IsError: true } denied) return denied;
        var target = state.Members.FirstOrDefault(m => m.Id == member);
        if (target == null) return new OnlineResult(OnlineResultCode.NotFound, "not a member");
        state.Owner = target;
        var owner = new T6OnlineMemberEvent(id, target.Id, OnlineLeaveReason.Unknown);
        Others(state, user, other => other.RaiseMember(T6FakeOnline.MemberEventKind.Owner, owner));
        return default;
    }

    internal OnlineResult SendMessage(FakeUser user, OnlineSessionId id, ReadOnlySpan<byte> message)
    {
        var state = Find(id);
        if (state == null || !state.Members.Contains(user)) return new OnlineResult(OnlineResultCode.NotFound, "not a member of that session");
        var copy = message.ToArray();
        var value = new T6OnlineMessageEvent(id, user.Id, copy);
        Others(state, user, other => other.RaiseMessage(value));
        return default;
    }

    internal IReadOnlyList<OnlineUserId> Members(OnlineSessionId id) =>
        Find(id) is { } state ? [.. state.Members.Select(m => m.Id)] : [];

    internal OnlineUserId? OwnerOf(OnlineSessionId id) => Find(id)?.Owner.Id;

    internal IReadOnlyList<OnlineAttribute> AttributesOf(OnlineSessionId id, OnlineUserId? member)
    {
        if (Find(id) is not { } state) return [];
        if (member is not { } who) return [.. state.Attributes];
        var found = state.Members.FirstOrDefault(m => m.Id == who);
        return found != null && state.MemberAttributes.TryGetValue(found, out var list) ? [.. list] : [];
    }

    internal OnlineEndpoint? GameHostOf(OnlineSessionId id) => Find(id)?.GameHost;

    // ---- social ----------------------------------------------------------------------------------------------------------------------

    internal OnlineResult ShowInviteUi(FakeUser user, OnlineSessionId id)
    {
        var state = Find(id);
        if (state == null || !state.Members.Contains(user)) return new OnlineResult(OnlineResultCode.NotFound, "not a member of that session");
        inviteUiShown_.Add((user.Name, id));
        InviteUiRequested?.Invoke(user.Name, id);
        return default;
    }

    internal OnlineResult SendInvite(FakeUser user, OnlineSessionId id, OnlineUserId target)
    {
        var state = Find(id);
        if (state == null || !state.Members.Contains(user)) return new OnlineResult(OnlineResultCode.NotFound, "not a member of that session");
        var to = users_.Values.FirstOrDefault(u => u.Id == target);
        if (to == null) return new OnlineResult(OnlineResultCode.NotFound, "no such user");
        Invite(user.Name, to.Name, id);
        return default;
    }

    // ---- connections ----------------------------------------------------------------------------------------------------------------

    enum ConnectionState { Connecting, Connected, Closed }

    sealed class Connection
    {
        public FakeChannel A = null!, B = null!;
        public ulong IdA, IdB;
        public ConnectionState State;
    }

    internal OnlineResult<IT6OnlineChannel> OpenChannel(FakeUser user, string purpose, uint group)
    {
        if (user.Channels.ContainsKey(purpose) || user.Channels.Values.Any(c => c.ReceiveGroup == group))
            return OnlineResult<IT6OnlineChannel>.Failure(OnlineResultCode.AlreadyExists, "the purpose or the receive group is already claimed");
        var channel = new FakeChannel(this, user, purpose, group);
        user.Channels[purpose] = channel;
        return channel;
    }

    bool SharesSession(FakeUser a, FakeUser b) => sessions_.Values.Any(s => s.Members.Contains(a) && s.Members.Contains(b));

    internal sealed class FakeChannel : IT6OnlineChannel
    {
        readonly T6FakeOnlineHub hub_;
        readonly FakeUser user_;
        readonly Dictionary<ulong, (Connection Conn, bool IsA)> connections_ = new();
        readonly Queue<T6OnlineDatagram> inbox_ = new();
        bool listening_, disposed_;

        public FakeChannel(T6FakeOnlineHub hub, FakeUser user, string purpose, uint group)
        {
            hub_ = hub;
            user_ = user;
            Purpose = purpose;
            ReceiveGroup = group;
        }

        public string Purpose { get; }
        public uint ReceiveGroup { get; }
        public Func<T6OnlineIncoming, bool>? AcceptPolicy { get; set; }
        public event Action<T6OnlineConnectionEvent>? IncomingConnection;
        public event Action<T6OnlineConnectionEvent>? Connected;
        public event Action<T6OnlineConnectionEvent>? Closed;

        T6FakeOnline Owner => user_.Instance!;

        public OnlineResult Listen()
        {
            lock (hub_.Gate) listening_ = true;
            return default;
        }

        public OnlineResult StopListening()
        {
            lock (hub_.Gate) listening_ = false;
            return default;
        }

        public T6OnlineOp<OnlineConnectionId> Connect(OnlineEndpoint remote) =>
            hub_.Op(Owner, () => ConnectNow(remote));

        OnlineResult<OnlineConnectionId> ConnectNow(OnlineEndpoint remote)
        {
            if (disposed_) return OnlineResult<OnlineConnectionId>.Failure(OnlineResultCode.Cancelled, "the channel is closed");
            if (hub_.CheckUser(user_) is { IsError: true } signedOut) return new OnlineResult<OnlineConnectionId>(signedOut);
            if (remote.Kind is not (OnlineEndpointKind.PlatformPeer or OnlineEndpointKind.PlatformServer))
                return OnlineResult<OnlineConnectionId>.Failure(OnlineResultCode.NotSupported, "the fake platform connects to platform peers only");
            var target = hub_.users_.Values.FirstOrDefault(u => u.Id == remote.Id);
            if (target == null || target.Instance == null || !target.Channels.TryGetValue(Purpose, out var other) || !other.listening_)
                return OnlineResult<OnlineConnectionId>.Failure(OnlineResultCode.NotFound, "no listener for the purpose on that peer");
            if (hub_.AcceptMembersOnly && !hub_.SharesSession(user_, target) && !target.AllowedPeers.Contains(KeyOfUser(user_.Id)))
                return OnlineResult<OnlineConnectionId>.Failure(OnlineResultCode.AccessDenied, "the peer accepts members of its sessions only");
            var conn = new Connection { A = this, B = other, IdA = hub_.nextConnection_++, IdB = hub_.nextConnection_++, State = ConnectionState.Connecting };
            connections_[conn.IdA] = (conn, true);
            other.connections_[conn.IdB] = (conn, false);
            var incoming = new T6OnlineConnectionEvent(new OnlineConnectionId(conn.IdB), OnlineEndpoint.ForPeer(user_.Id, Purpose), 0, "");
            other.Post(() => other.OnIncoming(incoming));
            return new OnlineConnectionId(conn.IdA);
        }

        void Post(Action action) => Owner.Dispatcher.Post(() => { if (!disposed_) action(); });

        void OnIncoming(T6OnlineConnectionEvent value)
        {
            if (AcceptPolicy is { } policy)
            {
                var identity = GetRemoteIdentity(value.Connection);
                if (policy(new T6OnlineIncoming(value.Connection, value.Endpoint, identity))) _ = Accept(value.Connection);
                else _ = Reject(value.Connection);
            }
            else IncomingConnection?.Invoke(value);
        }

        public OnlineResult Accept(OnlineConnectionId connection)
        {
            lock (hub_.Gate)
            {
                if (!connections_.TryGetValue(connection.Value, out var entry) || entry.IsA || entry.Conn.State != ConnectionState.Connecting)
                    return new OnlineResult(OnlineResultCode.NotFound, "no pending incoming connection with that id");
                entry.Conn.State = ConnectionState.Connected;
                var conn = entry.Conn;
                conn.A.Post(() => conn.A.Connected?.Invoke(new T6OnlineConnectionEvent(new OnlineConnectionId(conn.IdA), OnlineEndpoint.ForPeer(conn.B.user_.Id, Purpose), 0, "")));
                conn.B.Post(() => conn.B.Connected?.Invoke(new T6OnlineConnectionEvent(new OnlineConnectionId(conn.IdB), OnlineEndpoint.ForPeer(conn.A.user_.Id, Purpose), 0, "")));
                return default;
            }
        }

        public OnlineResult Reject(OnlineConnectionId connection, uint reason = 0)
        {
            lock (hub_.Gate)
            {
                if (!connections_.TryGetValue(connection.Value, out var entry) || entry.IsA || entry.Conn.State != ConnectionState.Connecting)
                    return new OnlineResult(OnlineResultCode.NotFound, "no pending incoming connection with that id");
                CloseConn(entry.Conn, closer: this, reason, "rejected");
                return default;
            }
        }

        public void Close(OnlineConnectionId connection, uint reason = 0, string text = "")
        {
            lock (hub_.Gate)
            {
                if (connections_.TryGetValue(connection.Value, out var entry)) CloseConn(entry.Conn, this, reason, text);
            }
        }

        internal void CloseAll(uint reason, string text)
        {
            foreach (var entry in connections_.Values.ToList()) CloseConn(entry.Conn, this, reason, text);
        }

        // The closer's side hears nothing (it asked); the other side gets Closed.
        static void CloseConn(Connection conn, FakeChannel? closer, uint reason, string text)
        {
            if (conn.State == ConnectionState.Closed) return;
            conn.State = ConnectionState.Closed;
            foreach (var side in new[] { (Channel: conn.A, Id: conn.IdA), (Channel: conn.B, Id: conn.IdB) })
            {
                side.Channel.connections_.Remove(side.Id);
                if (side.Channel == closer) continue;
                var channel = side.Channel;
                var value = new T6OnlineConnectionEvent(new OnlineConnectionId(side.Id), null, reason, text);
                channel.Post(() => channel.Closed?.Invoke(value));
            }
        }

        public OnlineRemoteIdentity GetRemoteIdentity(OnlineConnectionId connection)
        {
            lock (hub_.Gate)
            {
                if (!connections_.TryGetValue(connection.Value, out var entry)) return default;
                var remote = entry.IsA ? entry.Conn.B.user_ : entry.Conn.A.user_;
                return hub_.TransportAuthenticated ? new OnlineRemoteIdentity(true, remote.Id) : new OnlineRemoteIdentity(false, null);
            }
        }

        public OnlineConnectionStatus? GetStatus(OnlineConnectionId connection)
        {
            lock (hub_.Gate)
            {
                if (!connections_.TryGetValue(connection.Value, out var entry)) return null;
                var remote = entry.IsA ? entry.Conn.B.user_ : entry.Conn.A.user_;
                var ping = hub_.PingBetween(user_.Instance?.PingLocation, remote.Instance?.PingLocation) ?? TimeSpan.FromMilliseconds(hub_.BasePingMilliseconds);
                var state = entry.Conn.State == ConnectionState.Connected ? OnlineConnectionState.Connected : OnlineConnectionState.Connecting;
                return new OnlineConnectionStatus(state, ping, 1f, 0, 0);
            }
        }

        public bool Send(OnlineConnectionId connection, ReadOnlyMemory<byte> data, bool reliable = false)
        {
            lock (hub_.Gate)
            {
                if (!connections_.TryGetValue(connection.Value, out var entry) || entry.Conn.State != ConnectionState.Connected) return false;
                if (!reliable && data.Length > hub_.MaxUnreliableBytes) return false;
                ++hub_.DatagramsSent;
                if (!reliable && hub_.DatagramLossPercent > 0 && hub_.NextRandom() % 100 < (uint)hub_.DatagramLossPercent)
                {
                    ++hub_.DatagramsDropped;
                    return true;   // sent, lost on the wire
                }
                var target = entry.IsA ? entry.Conn.B : entry.Conn.A;
                ulong targetId = entry.IsA ? entry.Conn.IdB : entry.Conn.IdA;
                var datagram = new T6OnlineDatagram(new OnlineConnectionId(targetId), 0, data.ToArray());
                hub_.Schedule(hub_.DatagramLagSteps, () =>
                {
                    lock (hub_.Gate)
                    {
                        if (target.connections_.ContainsKey(targetId)) target.inbox_.Enqueue(datagram);
                    }
                });
                return true;
            }
        }

        public int Receive(Span<T6OnlineDatagram> into)
        {
            lock (hub_.Gate)
            {
                int count = 0;
                while (count < into.Length && inbox_.Count > 0) into[count++] = inbox_.Dequeue();
                return count;
            }
        }

        public void Dispose()
        {
            lock (hub_.Gate)
            {
                if (disposed_) return;
                CloseAll(0, "channel closed");
                disposed_ = true;
                listening_ = false;
                user_.Channels.Remove(Purpose);
            }
        }
    }

    internal uint NextRandom()
    {
        rng_ ^= rng_ << 13;
        rng_ ^= rng_ >> 17;
        rng_ ^= rng_ << 5;
        return rng_;
    }

    internal static ulong KeyOfUser(OnlineUserId id) => id.TryGetUInt64(out var value) ? value : 0;
}

/// <summary>One fake user of a <see cref="T6FakeOnlineHub"/>.</summary>
internal sealed class T6FakeOnline : IT6Online
{
    internal enum MemberEventKind { Joined, Left, Owner }

    readonly T6FakeOnlineHub hub_;
    readonly T6FakeOnlineHub.FakeUser user_;
    readonly T6OnlineDispatcher dispatcher_ = new();
    SignInState state_;
    string displayName_;
    bool multiplayerAllowed_ = true;
    bool disposed_;

    internal T6FakeOnline(T6FakeOnlineHub hub, T6FakeOnlineHub.FakeUser user, bool signedIn, string pingLocation)
    {
        hub_ = hub;
        user_ = user;
        state_ = signedIn ? SignInState.SignedIn : SignInState.SignedOut;
        PingLocation = pingLocation;
        displayName_ = user_.Name;
    }

    internal T6OnlineDispatcher Dispatcher => dispatcher_;
    public string Name => $"fake:{hub_.Name}:{user_.Name}";
    public T6FakeOnlineHub Hub => hub_;
    public string UserName => user_.Name;

    /// <summary>"x,y": the position the fake network latency is computed from (10 ms base + the Manhattan distance).</summary>
    public string PingLocation { get; set; }

    public int Pump()
    {
        if (hub_.AutoStepOnPump) hub_.Step();
        return dispatcher_.Pump();
    }

    public void Dispose()
    {
        if (disposed_) return;
        disposed_ = true;
        hub_.DropUser(user_.Name);
        lock (hub_.Gate) user_.Instance = null;
    }

    // ---- test controls --------------------------------------------------------------------------------------------------------------

    public void SetSignInState(SignInState state)
    {
        state_ = state;
        dispatcher_.Post(() => SignInStateChanged?.Invoke(state));
    }

    public void SetDisplayName(string name)
    {
        displayName_ = name;
        dispatcher_.Post(() => DisplayNameChanged?.Invoke());
    }

    public void SetMultiplayerAllowed(bool allowed)
    {
        multiplayerAllowed_ = allowed;
        dispatcher_.Post(() => PrivilegesChanged?.Invoke());
    }

    // ---- retail join: platform files and the game server connection blob (test double) -----------------------------------------------

    /// <summary>The user files this fake's storage serves (the user's own files, by name). A name that is not here is NotFound; null storage = NotSupported.</summary>
    public Dictionary<string, byte[]>? UserFiles { get; set; } = new();
    /// <summary>Makes the connection blob for a server id; null result = NotSupported. Unset = NotSupported.</summary>
    public Func<OnlineUserId, byte[]?>? GameConnectionBlobSource { get; set; }
    /// <summary>The user files read so far (names), the servers a blob was asked for and how many release calls ran (test evidence).</summary>
    public List<string> UserFileReads { get; } = new();
    public List<OnlineUserId> GameConnectionBlobRequests { get; } = new();
    public int GameConnectionBlobReleases { get; private set; }
    /// <summary>Test switch: a user file read that never completes (a platform that swallowed the request).</summary>
    public bool HangUserFileReads { get; set; }

    public List<string> TitleFileReads { get; } = new();
    /// <summary>Test data: the publisher (title) files; null = no storage.</summary>
    public Dictionary<string, byte[]>? TitleFiles { get; set; }

    public T6OnlineOp<byte[]> ReadTitleFile(string name) => hub_.Op(this, () =>
    {
        TitleFileReads.Add(name);
        if (state_ == SignInState.SignedOut) return OnlineResult<byte[]>.Failure(OnlineResultCode.NotSignedIn, "signed out");
        if (TitleFiles is not { } files) return OnlineResult<byte[]>.Failure(OnlineResultCode.NotSupported, "no storage");
        return files.TryGetValue(name, out var data)
            ? new OnlineResult<byte[]>((byte[])data.Clone())
            : OnlineResult<byte[]>.Failure(OnlineResultCode.NotFound, "no such file");
    });

    public List<int> PopulationQueries { get; } = new();
    /// <summary>Test data: the population counts by group id; null = the platform has none.</summary>
    public Dictionary<uint, uint>? PopulationCounts { get; set; }

    public T6OnlineOp<IReadOnlyList<OnlinePopulationCount>> QueryPopulationCounts(IReadOnlyList<uint> groupIds) => hub_.Op(this, () =>
    {
        PopulationQueries.Add(groupIds.Count);
        if (state_ == SignInState.SignedOut) return OnlineResult<IReadOnlyList<OnlinePopulationCount>>.Failure(OnlineResultCode.NotSignedIn, "signed out");
        if (PopulationCounts is not { } counts) return OnlineResult<IReadOnlyList<OnlinePopulationCount>>.Failure(OnlineResultCode.NotSupported, "no population counts");
        var rows = new List<OnlinePopulationCount>();
        foreach (uint id in groupIds)
            if (counts.TryGetValue(id, out uint count)) rows.Add(new OnlinePopulationCount(id, count));
        return new OnlineResult<IReadOnlyList<OnlinePopulationCount>>(rows);
    });

    public T6OnlineOp<byte[]> ReadUserFile(string name) => HangUserFileReads ? new T6OnlineOp<byte[]>(dispatcher_) : hub_.Op(this, () =>
    {
        UserFileReads.Add(name);
        if (state_ == SignInState.SignedOut) return OnlineResult<byte[]>.Failure(OnlineResultCode.NotSignedIn, "signed out");
        if (UserFiles is not { } files) return OnlineResult<byte[]>.Failure(OnlineResultCode.NotSupported, "no storage");
        return files.TryGetValue(name, out var data)
            ? new OnlineResult<byte[]>((byte[])data.Clone())
            : OnlineResult<byte[]>.Failure(OnlineResultCode.NotFound, "no such file");
    });

    public T6OnlineOp<byte[]> RequestGameConnectionBlob(OnlineUserId server) => hub_.Op(this, () =>
    {
        GameConnectionBlobRequests.Add(server);
        if (state_ == SignInState.SignedOut) return OnlineResult<byte[]>.Failure(OnlineResultCode.NotSignedIn, "signed out");
        return GameConnectionBlobSource?.Invoke(server) is { } blob
            ? new OnlineResult<byte[]>(blob)
            : OnlineResult<byte[]>.Failure(OnlineResultCode.NotSupported, "no connection blob");
    });

    public void ReleaseGameConnectionBlobs() => ++GameConnectionBlobReleases;

    // ---- identity --------------------------------------------------------------------------------------------------------------------

    public SignInState SignInState => state_;
    public OnlineUserId? UserId => state_ == SignInState.SignedOut ? null : user_.Id;
    public string DisplayName => state_ == SignInState.SignedOut ? "" : displayName_;
    public bool IsMultiplayerAllowed => multiplayerAllowed_;

    public T6OnlineOp SignIn() => hub_.VoidOp(this, () =>
    {
        if (state_ != SignInState.SignedIn) SetSignInState(SignInState.SignedIn);
        return default;
    });

    public T6OnlineOp<bool> RefreshMultiplayerPrivilege() =>
        hub_.Op(this, () => state_ == SignInState.SignedOut
            ? OnlineResult<bool>.Failure(OnlineResultCode.NotSignedIn, "signed out")
            : new OnlineResult<bool>(multiplayerAllowed_));

    public event Action<SignInState>? SignInStateChanged;
    public event Action? DisplayNameChanged;
    public event Action? PrivilegesChanged;

    // ---- capabilities / ping ---------------------------------------------------------------------------------------------------------

    public bool IsAvailable => true;
    public bool HasCapability(OnlineService service, OnlineCapability capability) => !hub_.DisabledCapabilities.Contains(capability);
    public string LocalPingLocation => PingLocation;
    public TimeSpan? EstimatePing(string remoteLocation) => hub_.PingBetween(PingLocation, remoteLocation);

    // ---- sessions (the hub does the work, locked) -------------------------------------------------------------------------------------

    public T6OnlineOp<T6OnlineSession> CreateSession(OnlineSessionKind kind, OnlineSessionSettings settings) =>
        hub_.Op(this, () => hub_.CreateSession(user_, kind, settings));
    public T6OnlineOp<T6OnlineSession> JoinSession(OnlineSessionId session) => hub_.Op(this, () => hub_.JoinSession(user_, session));
    public T6OnlineOp LeaveSession(OnlineSessionId session) => hub_.VoidOp(this, () => hub_.LeaveSession(user_, session));
    public T6OnlineOp<IReadOnlyList<T6OnlineSession>> FindSessions(OnlineSessionQuery query) => hub_.Op(this, () => hub_.FindSessions(user_, query));
    public T6OnlineOp SetSessionAttributes(OnlineSessionId session, IReadOnlyList<OnlineAttribute> attributes) =>
        hub_.VoidOp(this, () => hub_.SetAttributes(user_, session, attributes));
    public T6OnlineOp SetMemberAttributes(OnlineSessionId session, IReadOnlyList<OnlineAttribute> attributes) =>
        hub_.VoidOp(this, () => hub_.SetMemberAttributes(user_, session, attributes));
    public T6OnlineOp SetSessionVisibility(OnlineSessionId session, T6OnlineVisibility visibility) =>
        hub_.VoidOp(this, () => hub_.SetVisibility(user_, session, visibility));
    public T6OnlineOp SetSessionInProgress(OnlineSessionId session, bool inProgress) =>
        hub_.VoidOp(this, () => hub_.SetInProgress(user_, session, inProgress));
    public T6OnlineOp SetGameHost(OnlineSessionId session, OnlineEndpoint host) => hub_.VoidOp(this, () => hub_.SetGameHost(user_, session, host));
    public T6OnlineOp KickMember(OnlineSessionId session, OnlineUserId member) => hub_.VoidOp(this, () => hub_.Kick(user_, session, member));
    public T6OnlineOp TransferOwner(OnlineSessionId session, OnlineUserId member) => hub_.VoidOp(this, () => hub_.TransferOwner(user_, session, member));

    public OnlineResult SendSessionMessage(OnlineSessionId session, ReadOnlySpan<byte> message)
    {
        lock (hub_.Gate) return hub_.SendMessage(user_, session, message);
    }

    public IReadOnlyList<OnlineUserId> GetMembers(OnlineSessionId session) { lock (hub_.Gate) return hub_.Members(session); }
    public OnlineUserId? GetOwner(OnlineSessionId session) { lock (hub_.Gate) return hub_.OwnerOf(session); }
    public IReadOnlyList<OnlineAttribute> GetAttributes(OnlineSessionId session, OnlineUserId? member = null) { lock (hub_.Gate) return hub_.AttributesOf(session, member); }
    public OnlineEndpoint? GetGameHost(OnlineSessionId session) { lock (hub_.Gate) return hub_.GameHostOf(session); }

    public event Action<T6OnlineMemberEvent>? MemberJoined;
    public event Action<T6OnlineMemberEvent>? MemberLeft;
    public event Action<T6OnlineMemberEvent>? OwnerChanged;
    public event Action<T6OnlineAttributesEvent>? SessionAttributesChanged;
    public event Action<T6OnlineAttributesEvent>? MemberAttributesChanged;
    public event Action<T6OnlineGameHostEvent>? GameHostChanged;
    public event Action<T6OnlineMessageEvent>? SessionMessageReceived;
    public event Action<T6OnlineSessionLostEvent>? SessionLost;

    internal void RaiseMember(MemberEventKind kind, T6OnlineMemberEvent value) => dispatcher_.Post(() =>
    {
        switch (kind)
        {
        case MemberEventKind.Joined: MemberJoined?.Invoke(value); break;
        case MemberEventKind.Left: MemberLeft?.Invoke(value); break;
        default: OwnerChanged?.Invoke(value); break;
        }
    });

    internal void RaiseAttributes(bool member, T6OnlineAttributesEvent value) =>
        dispatcher_.Post(() => (member ? MemberAttributesChanged : SessionAttributesChanged)?.Invoke(value));
    internal void RaiseGameHost(T6OnlineGameHostEvent value) => dispatcher_.Post(() => GameHostChanged?.Invoke(value));
    internal void RaiseMessage(T6OnlineMessageEvent value) => dispatcher_.Post(() => SessionMessageReceived?.Invoke(value));
    internal void RaiseSessionLost(T6OnlineSessionLostEvent value) => dispatcher_.Post(() => SessionLost?.Invoke(value));
    internal void RaiseInvite(OnlineInvite invite, bool accepted) =>
        dispatcher_.Post(() => (accepted ? InviteAccepted : InviteReceived)?.Invoke(invite));
    internal void RaiseJoin(OnlineJoinIntent intent) => dispatcher_.Post(() => JoinRequested?.Invoke(intent));
    internal void RaiseFriendsChanged() => dispatcher_.Post(() => FriendsChanged?.Invoke());

    // ---- connections / presence / social -----------------------------------------------------------------------------------------------

    public OnlineResult<IT6OnlineChannel> OpenChannel(string purpose, uint receiveGroup)
    {
        lock (hub_.Gate) return hub_.OpenChannel(user_, purpose, receiveGroup);
    }

    public void AllowPeer(OnlineUserId user)
    {
        lock (hub_.Gate) user_.AllowedPeers.Add(T6FakeOnlineHub.KeyOfUser(user));
    }

    public OnlineResult SetPresenceJoinInfo(string connect)
    {
        lock (hub_.Gate) user_.JoinInfo = connect;
        return default;
    }

    public OnlineResult ClearPresence()
    {
        lock (hub_.Gate)
        {
            user_.JoinInfo = "";
            user_.Presence = "";
        }
        return default;
    }

    public T6OnlineOp SetPresence(string status, IReadOnlyList<KeyValuePair<string, string>>? details = null) =>
        hub_.VoidOp(this, () =>
        {
            user_.Presence = status;
            return default;
        });

    /// <summary>Test data: every presence context published (a copy of the bytes), oldest first.</summary>
    public List<byte[]> PresenceContexts { get; } = new();
    /// <summary>Test data: the result the next publishes complete with (Ok by default).</summary>
    public OnlineResultCode PresenceContextResult { get; set; } = OnlineResultCode.Ok;

    public T6OnlineOp PublishPresenceContext(ReadOnlyMemory<byte> context) =>
        hub_.VoidOp(this, () =>
        {
            if (state_ == SignInState.SignedOut) return new OnlineResult(OnlineResultCode.NotSignedIn, "signed out");
            PresenceContexts.Add(context.ToArray());
            return PresenceContextResult == OnlineResultCode.Ok ? default : new OnlineResult(PresenceContextResult, "presence context refused");
        });

    public OnlineResult ShowInviteUi(OnlineSessionId session)
    {
        lock (hub_.Gate) return hub_.ShowInviteUi(user_, session);
    }

    public T6OnlineOp SendInvite(OnlineSessionId session, OnlineUserId target) => hub_.VoidOp(this, () => hub_.SendInvite(user_, session, target));

    // O5: every other user of the hub is a friend (all are in this product); online while attached; JoinInfo is what the friend published
    // (the session's connect text), Presence the status text.
    public T6OnlineOp<IReadOnlyList<T6OnlineFriend>> QueryFriends() =>
        hub_.Op<IReadOnlyList<T6OnlineFriend>>(this, () => new OnlineResult<IReadOnlyList<T6OnlineFriend>>(hub_.FriendsOf(user_)));

    public event Action? FriendsChanged;

    public event Action<OnlineInvite>? InviteReceived;
    public event Action<OnlineInvite>? InviteAccepted;
    public event Action<OnlineJoinIntent>? JoinRequested;

    public OnlineJoinIntent? TakePendingJoinIntent()
    {
        lock (hub_.Gate)
        {
            OnlineJoinIntent? intent = user_.PendingJoin;
            user_.PendingJoin = null;
            return intent;
        }
    }

    public IReadOnlyList<OnlineInvite> TakePendingInvites()
    {
        lock (hub_.Gate)
        {
            var list = user_.PendingInvites;
            var copy = list.ToList();
            list.Clear();
            return copy;
        }
    }
}
