using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// T6EngineOnline: IT6Online over Ferrite.Managed.OnlineServices (the engine's platform-routed online services). Game thread only.
// The engine's events are queued and raised by Pump (so the owner decides when party code runs), the awaited calls are tracked
// into T6OnlineOp (their completion callbacks also run in Pump).
//   * SetSessionVisibility is Sessions.SetVisibilityAsync; LocalPingLocation / EstimatePing are the Connections ping-location calls
//     (the location travels as base64 text; "" / null when the platform has no PingEstimation).
//   * A channel owns its connections by id (those it connected or accepted) and by the purpose of the endpoint the engine reports.
// ============================================================================
internal sealed class T6EngineOnline : IT6Online
{
    readonly T6OnlineDispatcher dispatcher_ = new();
    readonly List<T6EngineChannel> channels_ = [];
    bool multiplayerAllowed_;
    bool disposed_;

    public T6EngineOnline()
    {
        OnlineServices.Identity.SignInStateChanged += OnSignInChanged;
        OnlineServices.Identity.DisplayNameChanged += OnDisplayNameChanged;
        OnlineServices.Privileges.PrivilegesChanged += OnPrivilegesChanged;
        var sessions = OnlineServices.Sessions;
        sessions.MemberJoined += OnMemberJoined;
        sessions.MemberLeft += OnMemberLeft;
        sessions.OwnerChanged += OnOwnerChanged;
        sessions.AttributesChanged += OnAttributesChanged;
        sessions.MemberAttributesChanged += OnMemberAttributesChanged;
        sessions.GameHostChanged += OnGameHostChanged;
        sessions.MessageReceived += OnMessage;
        sessions.SessionLost += OnLost;
        OnlineServices.Social.InviteReceived += OnInviteReceived;
        OnlineServices.Social.InviteAccepted += OnInviteAccepted;
        OnlineServices.Social.JoinRequested += OnJoinRequested;
        OnlineServices.Social.FriendsChanged += OnFriendsChanged;
    }

    public string Name => "engine";

    LocalUser User => OnlineServices.Identity.PrimaryUser;

    public int Pump() => dispatcher_.Pump();

    public void Dispose()
    {
        if (disposed_) return;
        disposed_ = true;
        foreach (var channel in channels_.ToArray()) channel.Dispose();
        OnlineServices.Identity.SignInStateChanged -= OnSignInChanged;
        OnlineServices.Identity.DisplayNameChanged -= OnDisplayNameChanged;
        OnlineServices.Privileges.PrivilegesChanged -= OnPrivilegesChanged;
        var sessions = OnlineServices.Sessions;
        sessions.MemberJoined -= OnMemberJoined;
        sessions.MemberLeft -= OnMemberLeft;
        sessions.OwnerChanged -= OnOwnerChanged;
        sessions.AttributesChanged -= OnAttributesChanged;
        sessions.MemberAttributesChanged -= OnMemberAttributesChanged;
        sessions.GameHostChanged -= OnGameHostChanged;
        sessions.MessageReceived -= OnMessage;
        sessions.SessionLost -= OnLost;
        OnlineServices.Social.InviteReceived -= OnInviteReceived;
        OnlineServices.Social.InviteAccepted -= OnInviteAccepted;
        OnlineServices.Social.JoinRequested -= OnJoinRequested;
        OnlineServices.Social.FriendsChanged -= OnFriendsChanged;
    }

    // ---- op tracking ---------------------------------------------------------------------------------------------------------------

    T6OnlineOp<T> Track<TSource, T>(ValueTask<OnlineResult<TSource>> call, Func<TSource, T> map)
    {
        var op = new T6OnlineOp<T>(dispatcher_);
        _ = RunTracked(call, map, op);
        return op;
    }

    static async Task RunTracked<TSource, T>(ValueTask<OnlineResult<TSource>> call, Func<TSource, T> map, T6OnlineOp<T> op)
    {
        try
        {
            var result = await call.ConfigureAwait(false);
            if (result.IsOk) op.Succeed(map(result.Value));
            else op.Fail(result.Result);
        }
        catch (Exception error)
        {
            op.Fail(OnlineResultCode.PlatformError, error.Message);
        }
    }

    T6OnlineOp TrackVoid(ValueTask<OnlineResult> call)
    {
        var op = new T6OnlineOp<bool>(dispatcher_);
        _ = RunTrackedVoid(call, op);
        return op;
    }

    static async Task RunTrackedVoid(ValueTask<OnlineResult> call, T6OnlineOp<bool> op)
    {
        try
        {
            var result = await call.ConfigureAwait(false);
            if (result.IsOk) op.Succeed(true);
            else op.Fail(result);
        }
        catch (Exception error)
        {
            op.Fail(OnlineResultCode.PlatformError, error.Message);
        }
    }

    T6OnlineOp Failed(OnlineResultCode code, string message)
    {
        var op = new T6OnlineOp<bool>(dispatcher_);
        op.Fail(code, message);
        return op;
    }

    // ---- retail join: platform files and the game server connection blob ----------------------------------------------------------------

    readonly List<OnlineTicket> gameConnectionTickets_ = new();

    public T6OnlineOp<byte[]> ReadTitleFile(string name) =>
        Track(OnlineServices.Storage.ReadTitleFileAsync(User, name), static file => file.Data);

    public T6OnlineOp<byte[]> ReadUserFile(string name) =>
        Track(OnlineServices.Storage.ReadUserFileAsync(User, name), static file => file.Data);

    public T6OnlineOp<IReadOnlyList<OnlinePopulationCount>> QueryPopulationCounts(IReadOnlyList<uint> groupIds) =>
        Track(OnlineServices.Population.QueryCountsAsync(User, groupIds), static counts => counts);

    public T6OnlineOp<byte[]> RequestGameConnectionBlob(OnlineUserId server)
    {
        if (!server.IsValid)
        {
            var refused = new T6OnlineOp<byte[]>(dispatcher_);
            refused.Fail(OnlineResultCode.InvalidArgument, "the game server id is not valid");
            return refused;
        }
        var audience = new OnlineAudience(OnlineAudienceKind.GameConnection, server.GetBytes().ToArray(), "join");
        return Track(OnlineServices.Auth.RequestTicketAsync(User, audience), ticket =>
        {
            lock (gameConnectionTickets_) gameConnectionTickets_.Add(ticket);   // the map runs on the completing thread
            return ticket.Bytes.ToArray();
        });
    }

    public void ReleaseGameConnectionBlobs()
    {
        OnlineTicket[] tickets;
        lock (gameConnectionTickets_)
        {
            tickets = [.. gameConnectionTickets_];
            gameConnectionTickets_.Clear();
        }
        foreach (var ticket in tickets)
            OnlineServices.Auth.CancelTicket(ticket);
    }

    // ---- identity --------------------------------------------------------------------------------------------------------------------

    public SignInState SignInState => OnlineServices.Identity.GetSignInState(User);
    public OnlineUserId? UserId => OnlineServices.Identity.GetUserId(User);
    public string DisplayName => OnlineServices.Identity.GetDisplayName(User);
    public bool IsMultiplayerAllowed => multiplayerAllowed_;

    public T6OnlineOp SignIn() =>
        TrackVoid(AsVoid(OnlineServices.Identity.LoginAsync(User, OnlineCredentials.Automatic)));

    static async ValueTask<OnlineResult> AsVoid<T>(ValueTask<OnlineResult<T>> call)
    {
        var result = await call.ConfigureAwait(false);
        return result.Result;
    }

    public T6OnlineOp<bool> RefreshMultiplayerPrivilege()
    {
        var op = new T6OnlineOp<bool>(dispatcher_);
        _ = RunPrivilege(op);
        return op;
    }

    async Task RunPrivilege(T6OnlineOp<bool> op)
    {
        try
        {
            var result = await OnlineServices.Privileges.CheckAsync(User, OnlinePrivilege.Multiplayer).ConfigureAwait(false);
            if (result.IsOk)
            {
                multiplayerAllowed_ = result.Value.IsAllowed;
                op.Succeed(multiplayerAllowed_);
            }
            else
            {
                multiplayerAllowed_ = false;
                op.Fail(result.Result);
            }
        }
        catch (Exception error)
        {
            op.Fail(OnlineResultCode.PlatformError, error.Message);
        }
    }

    public event Action<SignInState>? SignInStateChanged;
    public event Action? DisplayNameChanged;
    public event Action? PrivilegesChanged;

    void OnSignInChanged(OnlineSignInChange change)
    {
        if (change.User != User) return;
        dispatcher_.Post(() => SignInStateChanged?.Invoke(change.State));
    }

    void OnDisplayNameChanged(LocalUser user)
    {
        if (user != User) return;
        dispatcher_.Post(() => DisplayNameChanged?.Invoke());
    }

    void OnPrivilegesChanged(LocalUser user)
    {
        if (user != User) return;
        dispatcher_.Post(() => PrivilegesChanged?.Invoke());
    }

    // ---- capabilities / ping -----------------------------------------------------------------------------------------------------

    public bool IsAvailable => OnlineServices.IsAvailable;
    public bool HasCapability(OnlineService service, OnlineCapability capability) => OnlineServices.HasCapability(service, capability);

    public string LocalPingLocation
    {
        get
        {
            byte[]? blob = OnlineServices.Connections.LocalPingLocation();
            return blob is { Length: > 0 } ? Convert.ToBase64String(blob) : "";
        }
    }

    public TimeSpan? EstimatePing(string remoteLocation)
    {
        if (string.IsNullOrEmpty(remoteLocation)) return null;
        try { return OnlineServices.Connections.EstimatePing(Convert.FromBase64String(remoteLocation)); }
        catch (FormatException) { return null; }
    }

    // ---- sessions ------------------------------------------------------------------------------------------------------------------

    public T6OnlineOp<T6OnlineSession> CreateSession(OnlineSessionKind kind, OnlineSessionSettings settings) =>
        Track(OnlineServices.Sessions.CreateAsync(User, kind, settings), T6OnlineSession.From);

    public T6OnlineOp<T6OnlineSession> JoinSession(OnlineSessionId session) =>
        Track(OnlineServices.Sessions.JoinAsync(User, session), T6OnlineSession.From);

    public T6OnlineOp LeaveSession(OnlineSessionId session) => TrackVoid(OnlineServices.Sessions.LeaveAsync(session));

    public T6OnlineOp<IReadOnlyList<T6OnlineSession>> FindSessions(OnlineSessionQuery query) =>
        Track(OnlineServices.Sessions.FindAsync(User, query), static list =>
        {
            var copy = new List<T6OnlineSession>(list.Count);
            foreach (var info in list) copy.Add(T6OnlineSession.From(info));
            return (IReadOnlyList<T6OnlineSession>)copy;
        });

    public T6OnlineOp SetSessionAttributes(OnlineSessionId session, IReadOnlyList<OnlineAttribute> attributes) =>
        TrackVoid(OnlineServices.Sessions.SetAttributesAsync(session, attributes));

    public T6OnlineOp SetMemberAttributes(OnlineSessionId session, IReadOnlyList<OnlineAttribute> attributes) =>
        TrackVoid(OnlineServices.Sessions.SetMemberAttributesAsync(session, attributes));

    public T6OnlineOp SetSessionVisibility(OnlineSessionId session, T6OnlineVisibility visibility) =>
        TrackVoid(OnlineServices.Sessions.SetVisibilityAsync(session, visibility.AdvertisedInSearch, visibility.VisibleToFriends, visibility.InviteOnly));

    public T6OnlineOp SetSessionInProgress(OnlineSessionId session, bool inProgress) =>
        TrackVoid(OnlineServices.Sessions.SetInProgressAsync(session, inProgress));

    public T6OnlineOp SetGameHost(OnlineSessionId session, OnlineEndpoint host) =>
        TrackVoid(OnlineServices.Sessions.SetGameHostAsync(session, host));

    public T6OnlineOp KickMember(OnlineSessionId session, OnlineUserId member) =>
        TrackVoid(OnlineServices.Sessions.KickAsync(session, member));

    public T6OnlineOp TransferOwner(OnlineSessionId session, OnlineUserId member) =>
        TrackVoid(OnlineServices.Sessions.TransferOwnerAsync(session, member));

    public OnlineResult SendSessionMessage(OnlineSessionId session, ReadOnlySpan<byte> message) =>
        OnlineServices.Sessions.SendMessage(session, message);

    public IReadOnlyList<OnlineUserId> GetMembers(OnlineSessionId session) => OnlineServices.Sessions.GetMembers(session);
    public OnlineUserId? GetOwner(OnlineSessionId session) => OnlineServices.Sessions.GetOwner(session);
    public IReadOnlyList<OnlineAttribute> GetAttributes(OnlineSessionId session, OnlineUserId? member = null) => OnlineServices.Sessions.GetAttributes(session, member);
    public OnlineEndpoint? GetGameHost(OnlineSessionId session) => OnlineServices.Sessions.GetGameHost(session);

    public event Action<T6OnlineMemberEvent>? MemberJoined;
    public event Action<T6OnlineMemberEvent>? MemberLeft;
    public event Action<T6OnlineMemberEvent>? OwnerChanged;
    public event Action<T6OnlineAttributesEvent>? SessionAttributesChanged;
    public event Action<T6OnlineAttributesEvent>? MemberAttributesChanged;
    public event Action<T6OnlineGameHostEvent>? GameHostChanged;
    public event Action<T6OnlineMessageEvent>? SessionMessageReceived;
    public event Action<T6OnlineSessionLostEvent>? SessionLost;

    void OnMemberJoined(OnlineSessionMemberEvent e) { var v = new T6OnlineMemberEvent(e.Session, e.Member, e.Reason); dispatcher_.Post(() => MemberJoined?.Invoke(v)); }
    void OnMemberLeft(OnlineSessionMemberEvent e) { var v = new T6OnlineMemberEvent(e.Session, e.Member, e.Reason); dispatcher_.Post(() => MemberLeft?.Invoke(v)); }
    void OnOwnerChanged(OnlineSessionMemberEvent e) { var v = new T6OnlineMemberEvent(e.Session, e.Member, e.Reason); dispatcher_.Post(() => OwnerChanged?.Invoke(v)); }
    void OnAttributesChanged(OnlineSessionAttributesEvent e) { var v = new T6OnlineAttributesEvent(e.Session, null, e.Attributes); dispatcher_.Post(() => SessionAttributesChanged?.Invoke(v)); }
    void OnMemberAttributesChanged(OnlineSessionAttributesEvent e) { var v = new T6OnlineAttributesEvent(e.Session, e.Member, e.Attributes); dispatcher_.Post(() => MemberAttributesChanged?.Invoke(v)); }
    void OnGameHostChanged(OnlineSessionGameHostEvent e) { var v = new T6OnlineGameHostEvent(e.Session, e.GameHost); dispatcher_.Post(() => GameHostChanged?.Invoke(v)); }
    void OnMessage(OnlineSessionMessageEvent e) { var v = new T6OnlineMessageEvent(e.Session, e.Sender, e.Message.ToArray()); dispatcher_.Post(() => SessionMessageReceived?.Invoke(v)); }
    void OnLost(OnlineSessionLostEvent e) { var v = new T6OnlineSessionLostEvent(e.Session, e.PlatformReason); dispatcher_.Post(() => SessionLost?.Invoke(v)); }

    // ---- connections -----------------------------------------------------------------------------------------------------------------

    public OnlineResult<IT6OnlineChannel> OpenChannel(string purpose, uint receiveGroup)
    {
        var claim = OnlineServices.Connections.ClaimReceiveGroup(receiveGroup, "t6:" + purpose);
        if (claim.IsError) return OnlineResult<IT6OnlineChannel>.Failure(claim.Code, claim.Message);
        var channel = new T6EngineChannel(this, purpose, receiveGroup);
        channels_.Add(channel);
        return channel;
    }

    public void AllowPeer(OnlineUserId user) => OnlineServices.Connections.AllowPeer(user);

    public byte[]? LocalNetworkLocation() => OnlineServices.Connections.LocalPingLocation();

    sealed class T6EngineChannel : IT6OnlineChannel
    {
        readonly T6EngineOnline owner_;
        readonly HashSet<ulong> owned_ = [];
        readonly OnlineOutgoingMessage[] sendOne_ = new OnlineOutgoingMessage[1];
        readonly OnlineIncomingMessage[] received_ = new OnlineIncomingMessage[32];
        bool disposed_;

        public T6EngineChannel(T6EngineOnline owner, string purpose, uint receiveGroup)
        {
            owner_ = owner;
            Purpose = purpose;
            ReceiveGroup = receiveGroup;
            var connections = OnlineServices.Connections;
            connections.IncomingConnection += OnIncoming;
            connections.Connected += OnConnected;
            connections.Closed += OnClosed;
        }

        public string Purpose { get; }
        public uint ReceiveGroup { get; }
        public bool SupportsReliable => OnlineServices.Connections.SupportsReliable();
        public int MaxUnreliableBytes => OnlineServices.Connections.MaxUnreliableMessageBytes();
        Func<T6OnlineIncoming, bool>? acceptPolicy_;
        public Func<T6OnlineIncoming, bool>? AcceptPolicy
        {
            get => acceptPolicy_;
            set
            {
                acceptPolicy_ = value;
                if (value == null || waiting_.Count == 0) return;
                var held = waiting_.ToArray();
                waiting_.Clear();
                foreach (var connection in held) owner_.dispatcher_.Post(() => Decide(connection));
            }
        }

        public event Action<T6OnlineConnectionEvent>? IncomingConnection;
        public event Action<T6OnlineConnectionEvent>? Connected;
        public event Action<T6OnlineConnectionEvent>? Closed;

        public OnlineResult Listen() => OnlineServices.Connections.Listen(Purpose, ReceiveGroup);
        public OnlineResult StopListening() => OnlineServices.Connections.StopListening(Purpose);

        bool Owns(in OnlineConnectionEvent e) =>
            owned_.Contains(e.Connection.Value) || (e.Endpoint is { } endpoint && endpoint.Purpose == Purpose);

        public T6OnlineOp<OnlineConnectionId> Connect(OnlineEndpoint remote)
        {
            var op = new T6OnlineOp<OnlineConnectionId>(owner_.dispatcher_);
            _ = RunConnect(remote, op);
            return op;
        }

        async Task RunConnect(OnlineEndpoint remote, T6OnlineOp<OnlineConnectionId> op)
        {
            try
            {
                var endpoint = remote.Purpose == Purpose ? remote : Retarget(remote, Purpose);
                var result = await OnlineServices.Connections.ConnectAsync(owner_.User, endpoint, ReceiveGroup).ConfigureAwait(false);
                if (result.IsOk)
                {
                    lock (owned_) owned_.Add(result.Value.Value);
                    op.Succeed(result.Value);
                }
                else op.Fail(result.Result);
            }
            catch (Exception error)
            {
                op.Fail(OnlineResultCode.PlatformError, error.Message);
            }
        }

        static OnlineEndpoint Retarget(OnlineEndpoint remote, string purpose) => remote.Kind switch
        {
            OnlineEndpointKind.PlatformPeer => OnlineEndpoint.ForPeer(remote.Id, purpose),
            OnlineEndpointKind.PlatformServer => OnlineEndpoint.ForServer(remote.Id, purpose),
            _ => remote,
        };

        public OnlineResult Accept(OnlineConnectionId connection)
        {
            lock (owned_) owned_.Add(connection.Value);
            return OnlineServices.Connections.Accept(connection);
        }

        public OnlineResult Reject(OnlineConnectionId connection, uint reason = 0) => OnlineServices.Connections.Reject(connection, reason);

        public void Close(OnlineConnectionId connection, uint reason = 0, string text = "")
        {
            OnlineServices.Connections.Close(connection, reason, text);
            lock (owned_) owned_.Remove(connection.Value);
        }

        public OnlineRemoteIdentity GetRemoteIdentity(OnlineConnectionId connection) => OnlineServices.Connections.GetRemoteIdentity(connection);
        public OnlineConnectionStatus? GetStatus(OnlineConnectionId connection) => OnlineServices.Connections.GetStatus(connection);

        public bool Send(OnlineConnectionId connection, ReadOnlyMemory<byte> data, bool reliable = false)
        {
            sendOne_[0] = new OnlineOutgoingMessage(connection, data, reliable ? OnlineSendFlags.Reliable : OnlineSendFlags.Unreliable);
            Span<OnlineResultCode> code = stackalloc OnlineResultCode[1];
            int sent = OnlineServices.Connections.SendBatch(sendOne_, code);
            sendOne_[0] = default;
            return sent > 0 && code[0] == OnlineResultCode.Ok;
        }

        public int Receive(Span<T6OnlineDatagram> into)
        {
            int count = OnlineServices.Connections.ReceiveAny(ReceiveGroup, received_.AsSpan(0, Math.Min(into.Length, received_.Length)));
            for (int i = 0; i < count; ++i)
            {
                into[i] = new T6OnlineDatagram(received_[i].Connection, received_[i].Lane, received_[i].Data.ToArray());
                received_[i].Release();
                received_[i] = default;
            }
            return count;
        }

        void OnIncoming(OnlineConnectionEvent e)
        {
            if (e.Endpoint is not { } endpoint || endpoint.Purpose != Purpose) return;
            lock (owned_) owned_.Add(e.Connection.Value);
            var value = new T6OnlineConnectionEvent(e.Connection, e.Endpoint, e.CloseReason, e.CloseText);
            owner_.dispatcher_.Post(() => Decide(value));
        }

        // The accept decision of an incoming connection. NOT RETAIL (O7): without a policy (the owner has not built its datagram yet) the connection WAITS for one instead of
        // being dropped on the floor: the peer's connect completes at the transport, and its datagrams are lost until this side accepts.
        readonly List<T6OnlineConnectionEvent> waiting_ = [];

        void Decide(T6OnlineConnectionEvent value)
        {
            if (disposed_) return;
            if (AcceptPolicy is { } policy)
            {
                var identity = OnlineServices.Connections.GetRemoteIdentity(value.Connection);
                bool accept = policy(new T6OnlineIncoming(value.Connection, value.Endpoint, identity));
                LuiCodSeam.Print($"T6 online: incoming '{Purpose}' connection from {(identity.User is { } who ? who.Platform + ":" + who.Text : "an unknown user")} (authenticated {identity.IsAuthenticated}): {(accept ? "accepted" : "REJECTED by the policy")}\n");
                if (accept) _ = OnlineServices.Connections.Accept(value.Connection);
                else _ = OnlineServices.Connections.Reject(value.Connection);
            }
            else if (IncomingConnection is { } handler)
                handler(value);
            else
            {
                LuiCodSeam.Print($"T6 online: incoming '{Purpose}' connection waits for an accept policy\n");
                waiting_.Add(value);
            }
        }

        void OnConnected(OnlineConnectionEvent e)
        {
            if (!Owns(e)) return;
            lock (owned_) owned_.Add(e.Connection.Value);
            var value = new T6OnlineConnectionEvent(e.Connection, e.Endpoint, e.CloseReason, e.CloseText);
            owner_.dispatcher_.Post(() => { if (!disposed_) Connected?.Invoke(value); });
        }

        void OnClosed(OnlineConnectionEvent e)
        {
            if (!Owns(e)) return;
            lock (owned_) owned_.Remove(e.Connection.Value);
            var value = new T6OnlineConnectionEvent(e.Connection, e.Endpoint, e.CloseReason, e.CloseText);
            owner_.dispatcher_.Post(() => { if (!disposed_) Closed?.Invoke(value); });
        }

        public void Dispose()
        {
            if (disposed_) return;
            disposed_ = true;
            var connections = OnlineServices.Connections;
            connections.IncomingConnection -= OnIncoming;
            connections.Connected -= OnConnected;
            connections.Closed -= OnClosed;
            _ = connections.StopListening(Purpose);
            ulong[] open;
            lock (owned_) open = [.. owned_];
            foreach (ulong id in open) connections.Close(new OnlineConnectionId(id), 0, "channel closed");
            connections.ReleaseReceiveGroup(ReceiveGroup);
            owner_.channels_.Remove(this);
        }
    }

    // ---- presence and social ---------------------------------------------------------------------------------------------------

    public OnlineResult SetPresenceJoinInfo(string connect) => OnlineServices.Presence.SetJoinInfo(User, connect);
    public OnlineResult ClearPresence() => OnlineServices.Presence.Clear(User);
    public T6OnlineOp SetPresence(string status, IReadOnlyList<KeyValuePair<string, string>>? details = null) =>
        TrackVoid(OnlineServices.Presence.SetPresenceAsync(User, status, details));
    public T6OnlineOp PublishPresenceContext(ReadOnlyMemory<byte> context) => TrackVoid(OnlineServices.Presence.SetContextAsync(User, context));
    public OnlineResult ShowInviteUi(OnlineSessionId session) => OnlineServices.Social.ShowInviteUi(User, session);
    public T6OnlineOp SendInvite(OnlineSessionId session, OnlineUserId target) => TrackVoid(OnlineServices.Social.SendInviteAsync(User, session, target));

    // NOT RETAIL (O5): retail read the friends' presence from the Steam friends interface; the engine's Social API reports id, name, online, playing this game
    // and (contract minor 2) the friend's rich-presence status text and opaque join token (the "connect" value), which become Presence and JoinInfo.
    public T6OnlineOp<IReadOnlyList<T6OnlineFriend>> QueryFriends() =>
        Track<IReadOnlyList<OnlineFriend>, IReadOnlyList<T6OnlineFriend>>(OnlineServices.Social.QueryFriendsAsync(User),
            friends => friends.Select(f => new T6OnlineFriend(f.Id, f.DisplayName, f.IsOnline, f.IsPlayingThisGame, f.JoinInfo ?? "", f.Status ?? "")).ToList());

    public event Action? FriendsChanged;
    void OnFriendsChanged(LocalUser user) => dispatcher_.Post(() => FriendsChanged?.Invoke());

    public event Action<OnlineInvite>? InviteReceived;
    public event Action<OnlineInvite>? InviteAccepted;
    public event Action<OnlineJoinIntent>? JoinRequested;

    void OnInviteReceived(OnlineInvite e) => dispatcher_.Post(() => InviteReceived?.Invoke(e));
    void OnInviteAccepted(OnlineInvite e) => dispatcher_.Post(() => InviteAccepted?.Invoke(e));
    void OnJoinRequested(OnlineJoinIntent e) => dispatcher_.Post(() => JoinRequested?.Invoke(e));

    public OnlineJoinIntent? TakePendingJoinIntent() => OnlineServices.TakePendingJoinIntent();
    public IReadOnlyList<OnlineInvite> TakePendingInvites() => OnlineServices.TakePendingInvites();
}
