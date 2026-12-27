using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// IT6Online: the one narrow seam between the retail-transcribed Live / party / prober code (G4, Docs/T6OnlinePlan.md section 8)
// and the engine's online services (Ferrite.Managed.OnlineServices).
//   * Everything runs on the GAME THREAD. Nothing here is async/await: a call that takes time returns a T6OnlineOp that the
//     frame-driven state machines poll (IsDone / Result / Value) or hang a callback on (Then); the callbacks and the events run
//     inside Pump(), which the owner calls once per frame, never from another thread and never from inside a call.
//   * Implementations: T6EngineOnline (over OnlineServices, when the engine has online services) and T6FakeOnline (an in-process
//     hub of fake users for the headless flow harness and the seam conformance test).
//   * One local user: the primary local user of the engine's identity service.
// NOT RETAIL: retail used the Demonware / Steam lobby code; this is the substitution the plan describes.
// ============================================================================

/// <summary>Runs the completions and events of one <see cref="IT6Online"/> on the game thread: queued from anywhere, run by Pump.</summary>
internal sealed class T6OnlineDispatcher
{
    readonly object gate_ = new();
    readonly Queue<Action> queue_ = new();
    readonly List<Action> batch_ = new();

    public void Post(Action action)
    {
        lock (gate_) queue_.Enqueue(action);
    }

    /// <summary>Runs everything posted so far (items posted by the items themselves wait for the next call). Returns how many ran.</summary>
    public int Pump()
    {
        lock (gate_)
        {
            while (queue_.Count > 0) batch_.Add(queue_.Dequeue());
        }
        int count = batch_.Count;
        for (int i = 0; i < count; ++i)
        {
            Action action = batch_[i];
            try { action(); }
            catch (Exception error) { Console.Error.WriteLine("T6 online: callback threw " + error.GetType().Name + ": " + error.Message); }
        }
        batch_.Clear();
        return count;
    }
}

/// <summary>A call in flight. Poll <see cref="IsDone"/> from the frame, or register <see cref="Then"/>; both are game-thread only.</summary>
internal abstract class T6OnlineOp
{
    readonly T6OnlineDispatcher dispatcher_;
    readonly object gate_ = new();
    volatile bool done_;
    OnlineResult result_;
    Action? continuation_;

    protected T6OnlineOp(T6OnlineDispatcher dispatcher) => dispatcher_ = dispatcher;

    public bool IsDone => done_;
    public bool IsOk => done_ && result_.IsOk;
    public bool IsFailed => done_ && result_.IsError;
    /// <summary>The outcome; <see cref="OnlineResultCode.Pending"/> until done.</summary>
    public OnlineResult Result => done_ ? result_ : new OnlineResult(OnlineResultCode.Pending);

    /// <summary>Runs <paramref name="callback"/> inside the owner's next Pump after the call completes (already done: the next Pump).</summary>
    public void Then(Action callback)
    {
        bool runNow;
        lock (gate_)
        {
            runNow = done_;
            if (!runNow) continuation_ += callback;
        }
        if (runNow) dispatcher_.Post(callback);
    }

    protected void Finish(OnlineResult result)
    {
        Action? continuation;
        lock (gate_)
        {
            if (done_) return;
            result_ = result;
            done_ = true;
            continuation = continuation_;
            continuation_ = null;
        }
        if (continuation != null) dispatcher_.Post(continuation);
    }

    /// <summary>Completes a call without a value (any thread). The first completion wins.</summary>
    public void Complete(OnlineResult result) => Finish(result);
}

/// <summary>A call in flight that answers a <typeparamref name="T"/> on success.</summary>
internal sealed class T6OnlineOp<T> : T6OnlineOp
{
    T? value_;

    public T6OnlineOp(T6OnlineDispatcher dispatcher) : base(dispatcher) { }

    /// <summary>The answer; default until the call succeeded.</summary>
    public T? Value => IsOk ? value_ : default;

    public void Succeed(T value)
    {
        value_ = value;
        Finish(default);
    }

    public void Fail(OnlineResult result) => Finish(result.IsError ? result : new OnlineResult(OnlineResultCode.PlatformError, "completed as a failure without an error"));

    public void Fail(OnlineResultCode code, string message = "") => Finish(new OnlineResult(code, message));

    public void Then(Action<T6OnlineOp<T>> callback) => Then(() => callback(this));
}

/// <summary>A session as the search / create / join calls answer it (a copy; call GetMembers / GetAttributes for the live state).</summary>
internal sealed record T6OnlineSession(
    OnlineSessionId Id,
    OnlineUserId? Owner,
    OnlineEndpoint? GameHost,
    OnlineSessionKind Kind,
    int MemberCount,
    int MaxMembers,
    TimeSpan? PingEstimate,
    bool IsInProgress,
    IReadOnlyList<OnlineAttribute> Attributes)
{
    public int OpenSlots => Math.Max(0, MaxMembers - MemberCount);

    /// <summary>The attribute named <paramref name="key"/>, if the session has it.</summary>
    public OnlineAttribute? Find(string key)
    {
        foreach (var attribute in Attributes)
            if (attribute.Key == key) return attribute;
        return null;
    }

    internal static T6OnlineSession From(OnlineSessionInfo info) =>
        new(info.Id, info.Owner, info.GameHost, info.Kind, info.MemberCount, info.MaxMembers, info.PingEstimate, info.IsInProgress, info.Attributes);
}

/// <summary>The session facts a visibility change carries (the engine's create-time settings that can change later).</summary>
internal readonly record struct T6OnlineVisibility(bool AdvertisedInSearch, bool VisibleToFriends, bool InviteOnly);

internal readonly record struct T6OnlineMemberEvent(OnlineSessionId Session, OnlineUserId Member, OnlineLeaveReason Reason);
internal readonly record struct T6OnlineAttributesEvent(OnlineSessionId Session, OnlineUserId? Member, IReadOnlyList<OnlineAttribute> Attributes);
internal readonly record struct T6OnlineGameHostEvent(OnlineSessionId Session, OnlineEndpoint? GameHost);
internal readonly record struct T6OnlineMessageEvent(OnlineSessionId Session, OnlineUserId Sender, byte[] Message);
internal readonly record struct T6OnlineSessionLostEvent(OnlineSessionId Session, uint PlatformReason);

/// <summary>
/// A friend of the local user as the platform shows him. <see cref="JoinInfo"/> is the connect text the friend published through
/// <see cref="IT6Online.SetPresenceJoinInfo"/> ("" when he offers none, or when the platform does not let a friend's join info be read:
/// the engine's Social API only reports online / playing this game; a join then comes through <see cref="IT6Online.JoinRequested"/>).
/// </summary>
internal sealed record T6OnlineFriend(OnlineUserId Id, string DisplayName, bool IsOnline, bool IsPlayingThisProduct, string JoinInfo, string Presence)
{
    /// <summary>Online, in this product and offering a join (the retail "joinable" friend).</summary>
    public bool IsJoinable => IsOnline && IsPlayingThisProduct && JoinInfo.Length != 0;
}

/// <summary>A datagram a channel received: an owned copy (nothing to release).</summary>
internal readonly record struct T6OnlineDatagram(OnlineConnectionId Connection, ushort Lane, byte[] Data);

internal readonly record struct T6OnlineConnectionEvent(OnlineConnectionId Connection, OnlineEndpoint? Endpoint, uint CloseReason, string CloseText);

/// <summary>What a channel's accept policy sees of an incoming connection.</summary>
internal readonly record struct T6OnlineIncoming(OnlineConnectionId Connection, OnlineEndpoint? Endpoint, OnlineRemoteIdentity Identity);

/// <summary>
/// The connections of ONE purpose with their own claimed receive group (the party packets: purpose "party"). Datagrams are
/// unreliable (they can be lost, reordered, duplicated) unless sent reliable. All members are game-thread only.
/// </summary>
internal interface IT6OnlineChannel : IDisposable
{
    string Purpose { get; }
    uint ReceiveGroup { get; }

    /// <summary>True when reliable sends are accepted (the platform has a reliable lane). Default true (the fake hub has one); the engine channel asks the platform.</summary>
    bool SupportsReliable => true;

    /// <summary>The platform's largest unreliable payload in bytes; 0 = unknown (the caller keeps its own default).</summary>
    int MaxUnreliableBytes => 0;

    /// <summary>Accepts connections to this purpose (from members of a session the user is in, or peers vouched by AllowPeer).</summary>
    OnlineResult Listen();
    OnlineResult StopListening();

    /// <summary>
    /// Decides an incoming connection inside Pump: true accepts, false rejects. With none set an incoming connection waits for
    /// Accept / Reject (and <see cref="IncomingConnection"/> tells the owner); with one set the event is not raised.
    /// </summary>
    Func<T6OnlineIncoming, bool>? AcceptPolicy { get; set; }

    /// <summary>Starts a connection to a peer of this purpose; the op's value is its id. Wait for <see cref="Connected"/> before sending.</summary>
    T6OnlineOp<OnlineConnectionId> Connect(OnlineEndpoint remote);
    OnlineResult Accept(OnlineConnectionId connection);
    OnlineResult Reject(OnlineConnectionId connection, uint reason = 0);
    void Close(OnlineConnectionId connection, uint reason = 0, string text = "");

    /// <summary>Who the other end is; IsAuthenticated says the transport proved it (the claimed id of a packet must equal it).</summary>
    OnlineRemoteIdentity GetRemoteIdentity(OnlineConnectionId connection);
    /// <summary>The connection's state, ping and quality; null for an unknown id.</summary>
    OnlineConnectionStatus? GetStatus(OnlineConnectionId connection);

    /// <summary>Sends one datagram (copied during the call). Returns false when it was not accepted (not connected, too large).</summary>
    bool Send(OnlineConnectionId connection, ReadOnlyMemory<byte> data, bool reliable = false);
    /// <summary>Takes up to <c>into.Length</c> received datagrams of this channel's group; returns how many.</summary>
    int Receive(Span<T6OnlineDatagram> into);

    event Action<T6OnlineConnectionEvent>? IncomingConnection;
    event Action<T6OnlineConnectionEvent>? Connected;
    event Action<T6OnlineConnectionEvent>? Closed;
}

/// <summary>
/// The online facade. Calls return at once; the result arrives through the returned op, the events through Pump.
/// Failures use the engine's <see cref="OnlineResultCode"/> (NotSignedIn, NotFound, Full, AccessDenied, ...).
/// </summary>
internal interface IT6Online : IDisposable
{
    /// <summary>"engine" or "fake:&lt;hub&gt;:&lt;user&gt;" (logs).</summary>
    string Name { get; }

    /// <summary>Runs the queued op callbacks and events. Once per frame on the game thread. Returns how many ran.</summary>
    int Pump();

    // ---- identity ------------------------------------------------------------------------------------------------------------
    SignInState SignInState { get; }
    OnlineUserId? UserId { get; }
    string DisplayName { get; }
    /// <summary>The last known state of the Multiplayer privilege; <see cref="RefreshMultiplayerPrivilege"/> re-checks it.</summary>
    bool IsMultiplayerAllowed { get; }
    /// <summary>Signs the local user in with the platform's automatic credentials.</summary>
    T6OnlineOp SignIn();
    /// <summary>Checks the Multiplayer privilege; the op's value is whether it is allowed.</summary>
    T6OnlineOp<bool> RefreshMultiplayerPrivilege();
    event Action<SignInState>? SignInStateChanged;
    event Action? DisplayNameChanged;
    event Action? PrivilegesChanged;

    // ---- capabilities ----------------------------------------------------------------------------------------------------------
    bool IsAvailable { get; }
    bool HasCapability(OnlineService service, OnlineCapability capability);

    // ---- retail join: platform files and the game server connection blob (used only under T6RetailWire.Enabled) -------------------------
    /// <summary>Reads the local user's own file from the platform's online storage (read only: the engine's Storage service). The op's value is the file bytes; NotFound / NotSupported / ServiceUnavailable fail it.</summary>
    T6OnlineOp<byte[]> ReadUserFile(string name);
    /// <summary>Reads a PUBLISHER file of the product (the engine Storage title-file API, retail: bdStorage getPublisherFile 0x0a/7; read only). The op's value is the file bytes; NotFound / NotSupported / ServiceUnavailable fail it.</summary>
    T6OnlineOp<byte[]> ReadTitleFile(string name);
    /// <summary>Asks the platform how many players it counts in each numbered group (the engine Population service, retail: bdGroup getGroupCounts 0x1c/4, LiveGroups_GetCounts; read only). The op value is one entry per id the platform answered; NotSupported / ServiceUnavailable fail it.</summary>
    T6OnlineOp<IReadOnlyList<OnlinePopulationCount>> QueryPopulationCounts(IReadOnlyList<uint> groupIds);
    /// <summary>Asks the platform for the connection blob a game server that authenticates the older way needs (the engine's Auth service, audience GameConnection, bytes = the server's id). The op's value is the blob; <see cref="ReleaseGameConnectionBlobs"/> ends them.</summary>
    T6OnlineOp<byte[]> RequestGameConnectionBlob(OnlineUserId server);
    /// <summary>Cancels every connection blob this facade requested (the connection ended).</summary>
    void ReleaseGameConnectionBlobs();

    // ---- ping --------------------------------------------------------------------------------------------------------------------
    /// <summary>An opaque text describing where this user is on the network (a session attribute carries it); "" when the platform has none.</summary>
    string LocalPingLocation { get; }
    /// <summary>The expected round trip to a user whose <see cref="LocalPingLocation"/> is given; null when it cannot be estimated.</summary>
    TimeSpan? EstimatePing(string remoteLocation);

    // ---- sessions ---------------------------------------------------------------------------------------------------------------
    T6OnlineOp<T6OnlineSession> CreateSession(OnlineSessionKind kind, OnlineSessionSettings settings);
    T6OnlineOp<T6OnlineSession> JoinSession(OnlineSessionId session);
    T6OnlineOp LeaveSession(OnlineSessionId session);
    /// <summary>Search: bucket, filters (searchable attributes), distance, minimum open slots, maximum results.</summary>
    T6OnlineOp<IReadOnlyList<T6OnlineSession>> FindSessions(OnlineSessionQuery query);
    /// <summary>Owner only: merges <paramref name="attributes"/> into the session's attributes (same key replaces).</summary>
    T6OnlineOp SetSessionAttributes(OnlineSessionId session, IReadOnlyList<OnlineAttribute> attributes);
    /// <summary>The local member's own attributes in the session.</summary>
    T6OnlineOp SetMemberAttributes(OnlineSessionId session, IReadOnlyList<OnlineAttribute> attributes);
    /// <summary>Owner only: search / friends / invite-only visibility (Sessions.SetVisibilityAsync).</summary>
    T6OnlineOp SetSessionVisibility(OnlineSessionId session, T6OnlineVisibility visibility);
    /// <summary>Owner only: the match is running (join-in-progress rules apply).</summary>
    T6OnlineOp SetSessionInProgress(OnlineSessionId session, bool inProgress);
    /// <summary>Owner only: where the members connect to play (the "go" address).</summary>
    T6OnlineOp SetGameHost(OnlineSessionId session, OnlineEndpoint host);
    T6OnlineOp KickMember(OnlineSessionId session, OnlineUserId member);
    T6OnlineOp TransferOwner(OnlineSessionId session, OnlineUserId member);
    OnlineResult SendSessionMessage(OnlineSessionId session, ReadOnlySpan<byte> message);

    IReadOnlyList<OnlineUserId> GetMembers(OnlineSessionId session);
    OnlineUserId? GetOwner(OnlineSessionId session);
    /// <summary>The session's attributes, or <paramref name="member"/>'s attributes in it.</summary>
    IReadOnlyList<OnlineAttribute> GetAttributes(OnlineSessionId session, OnlineUserId? member = null);
    OnlineEndpoint? GetGameHost(OnlineSessionId session);

    /// <summary>Another member joined (not raised for the local user's own join). Left: raised for the others; a kicked local user gets its own with Kicked.</summary>
    event Action<T6OnlineMemberEvent>? MemberJoined;
    event Action<T6OnlineMemberEvent>? MemberLeft;
    event Action<T6OnlineMemberEvent>? OwnerChanged;
    /// <summary>The session's attributes changed (by somebody else).</summary>
    event Action<T6OnlineAttributesEvent>? SessionAttributesChanged;
    event Action<T6OnlineAttributesEvent>? MemberAttributesChanged;
    event Action<T6OnlineGameHostEvent>? GameHostChanged;
    event Action<T6OnlineMessageEvent>? SessionMessageReceived;
    /// <summary>The local user is no longer in the session through no call of its own (connectivity, the platform).</summary>
    event Action<T6OnlineSessionLostEvent>? SessionLost;

    // ---- connections --------------------------------------------------------------------------------------------------------------
    /// <summary>Opens the connections of <paramref name="purpose"/> over its own receive group (claimed here, released by Dispose of the channel).</summary>
    OnlineResult<IT6OnlineChannel> OpenChannel(string purpose, uint receiveGroup);
    /// <summary>Vouches for a peer so its incoming connections are accepted although it shares no session with the local user.</summary>
    void AllowPeer(OnlineUserId user);

    /// <summary>The opaque location of this machine on the connection platform (the engine's Connections local location): on the retail platform the serialized local common address
    /// (37 bytes) that peers dial; null when the platform has none (yet). Default: none.</summary>
    byte[]? LocalNetworkLocation() => null;

    // ---- presence and social --------------------------------------------------------------------------------------------------------
    /// <summary>Publishes the text a friend's "join game" uses (the session to join).</summary>
    OnlineResult SetPresenceJoinInfo(string connect);
    OnlineResult ClearPresence();
    T6OnlineOp SetPresence(string status, IReadOnlyList<KeyValuePair<string, string>>? details = null);
    /// <summary>Publishes the 20-byte Live presence context table (retail dwSetRichPresence 005a1850 -> bdRichPresenceService::setInfo 009e8c40, Demonware service 0x44 task 1) to the title services
    /// platform (the engine's Presence context call, routed with Storage). The op fails with NotSupported when the platform cannot publish one, NotSignedIn / ServiceUnavailable without a lobby.</summary>
    T6OnlineOp PublishPresenceContext(ReadOnlyMemory<byte> context);
    /// <summary>The local user's friends (O5): the op's value is a snapshot.</summary>
    T6OnlineOp<IReadOnlyList<T6OnlineFriend>> QueryFriends();
    /// <summary>The platform's friends-changed notification.</summary>
    event Action? FriendsChanged;
    /// <summary>Opens the platform's invite dialog for the session.</summary>
    OnlineResult ShowInviteUi(OnlineSessionId session);
    T6OnlineOp SendInvite(OnlineSessionId session, OnlineUserId target);
    event Action<OnlineInvite>? InviteReceived;
    /// <summary>The local user accepted an invite (overlay) while the game runs.</summary>
    event Action<OnlineInvite>? InviteAccepted;
    /// <summary>A join chosen in the overlay or a launch argument while the game runs.</summary>
    event Action<OnlineJoinIntent>? JoinRequested;
    /// <summary>The join / invites kept while no world was ready (take them when the front end starts).</summary>
    OnlineJoinIntent? TakePendingJoinIntent();
    IReadOnlyList<OnlineInvite> TakePendingInvites();
}

/// <summary>The process's online facade: installed by the client (engine) or the flow harness (fake), read by the Live / party code.</summary>
internal static class T6Online
{
    // Per game thread (like the host scopes: HksVm.Current, Dvars.Current are thread-scoped too), so two clients on two threads of one process
    // (two flow sessions sharing a fake hub) each see their own facade.
    [ThreadStatic] static IT6Online? current_;

    /// <summary>The facade installed on this game thread; null when nothing is installed (the front end then behaves as signed out / offline).</summary>
    public static IT6Online? Current => current_;

    /// <summary>Installs <paramref name="online"/> (null removes). The previous facade is disposed.</summary>
    public static void Install(IT6Online? online)
    {
        var previous = current_;
        current_ = online;
        if (previous != null && !ReferenceEquals(previous, online)) previous.Dispose();
    }

    /// <summary>Removes and disposes <paramref name="online"/> if it is still the installed one.</summary>
    public static void Uninstall(IT6Online? online)
    {
        if (online == null) return;
        if (ReferenceEquals(current_, online)) current_ = null;
        online.Dispose();
    }

    /// <summary>Runs the installed facade's completions and events (the owner's frame calls this once).</summary>
    public static void Pump() => current_?.Pump();

    /// <summary>The engine's facade when the engine has online services, else null.</summary>
    public static IT6Online? CreateForEngine() => OnlineServices.IsAvailable ? new T6EngineOnline() : null;
}
