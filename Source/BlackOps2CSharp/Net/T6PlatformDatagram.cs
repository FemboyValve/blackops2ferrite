using System.Globalization;
using System.Text;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G2 task E2: the game netchan over the engine's connections (Docs/T6OnlinePlan.md sections 6, 8, 11). T6PlatformDatagram is an IT6Datagram over
// an IT6OnlineChannel (the online seam's connections of ONE purpose), so the SAME T6Netchan / T6NetServerEndpoint / T6NetClientEndpoint code that runs
// over UDP and the in-process pair runs between two platform users (LOCAL on a dev machine, STEAM later): no second netcode.
//
// NOT RETAIL (whole file): retail's NET_SendPacket goes to a UDP socket or the Xbox Live / Steam transport of Sys_SendPacket (XNADDR / XNKID are the
// analogues of the platform address); the port reaches the platform through the engine's connections instead.
//
//   Receive group registry (one per IT6Online channel; the group is claimed once per process by OpenChannel):
//       5  "party"  EngineDwNetLayer.PartyReceiveGroup (LuiCod/LiveOnline.cs)    the party packets (Party_HandlePacket / PartyHost_HandlePacket)
//       6  "game"   T6PlatformDatagram.ReceiveGroup (this file)                  the game netchan: connectionless handshake + sequenced packets
//       7.. free (the prober's probes, O6, take the next one)
//   Address      a peer is T6NetAddress.Platform(<T6PlatformAddress.Encode(user)>, GameAddressPurpose): the 64 opaque bytes hold the platform name and the
//                id bytes (T6PlatformAddress), so STEAM:76561198... and LOCAL:0123... never collide and every address decodes back to the user.
//   Client side  the first Send to an address connects (Connect on the channel, op polled by the next Send / TryReceive); the datagrams sent while the
//                connection is made wait in a small queue (16, oldest dropped) and go out when it is connected, so the handshake does not lose its
//                first getchallenge to the connect delay. A failed connect drops the queue and is retried after RetryMs.
//   Server side  Listen() + an accept policy decided inside the online Pump (the owner pumps the facade once per frame, never this class):
//                  AcceptAnyone               dev switch: every authenticated or not peer the ENGINE lets through is accepted;
//                  AllowUser / RevokeUser     explicit users (also vouched to the engine with IT6Online.AllowPeer: the engine's own accept policy sees
//                                             only members of a session the local user is in or AllowPeer'd users);
//                  AcceptSessionMembers       the members of those sessions (the host's party / match session): the default policy of a listen host;
//                  AcceptUser                 the hook the G4 go flow sets: (user) -> accept; consulted last.
//                A peer the transport did not authenticate is refused unless AcceptAnyone (its address could be anyone's).
//   Size         MaxPayload = the platform's unreliable limit (1200 on LOCAL and Steam, ISteamNetworkingSockets 1200 byte messages without
//                fragmentation). The netchan takes its fragment size from it (T6Netchan.FragmentBytes = 1188 = 1200 - 12), so every sequenced packet fits.
//                Only an OOB datagram can be larger: the stats upload packet is 1238 bytes. It travels on the RELIABLE lane (NOT RETAIL, one shot per
//                connect; the engine's reliable messages are not limited to the datagram size); anything over MaxReliableDatagram is refused.
//   Identity     IT6DatagramIdentity: the id the transport proved for a peer (T6PlatformAddress.ToXuid of the authenticated remote user); the server
//                endpoint compares it with the connect string (SvConnectionless.cs, T6SvNetConfig.RequireVerifiedPlatformIdentity /
//                SkipAuthWhenVerifiedByTransport). Not authenticated peers have no verified id.
// All members are game-thread only (the seam's rule). Nothing here pumps the online facade.
// ============================================================================

/// <summary>The platform address of the game netchan: the 64 opaque bytes of <see cref="T6NetAddress.Platform"/> and the text form of the `connect` command.</summary>
internal static class T6PlatformAddress
{
    /// <summary>The <see cref="T6NetAddress.Purpose"/> byte of a game peer.</summary>
    public const byte GamePurpose = 1;

    /// <summary>The longest platform name and the longest id the 64 bytes hold: [name length][name][id length][id].</summary>
    public const int MaxPlatformName = 15, MaxIdBytes = 64 - 2 - MaxPlatformName;

    /// <summary>The address of <paramref name="user"/>; false for an invalid id or one that does not fit.</summary>
    public static bool TryEncode(OnlineUserId user, byte purpose, out T6NetAddress address)
    {
        address = default;
        string platform = user.Platform;
        ReadOnlySpan<byte> id = user.GetBytes();
        if (!user.IsValid || platform.Length > MaxPlatformName || id.Length > 64 - 2 - platform.Length)
            return false;
        Span<byte> raw = stackalloc byte[64];
        raw.Clear();
        raw[0] = (byte)platform.Length;
        for (int i = 0; i < platform.Length; ++i)
            raw[1 + i] = (byte)platform[i];
        raw[1 + platform.Length] = (byte)id.Length;
        id.CopyTo(raw[(2 + platform.Length)..]);
        address = T6NetAddress.Platform(raw, purpose);
        return true;
    }

    /// <summary>The user an address names (a Platform address made by <see cref="TryEncode"/>).</summary>
    public static bool TryDecode(in T6NetAddress address, out OnlineUserId user)
    {
        user = default;
        Span<byte> raw = stackalloc byte[64];
        if (!address.TryCopyPlatformId(raw))
            return false;
        int pl = raw[0];
        if (pl is 0 or > MaxPlatformName)
            return false;
        int il = raw[1 + pl];
        if (il == 0 || 2 + pl + il > 64)
            return false;
        string platform = Encoding.ASCII.GetString(raw.Slice(1, pl));
        user = new OnlineUserId(platform, raw.Slice(2 + pl, il));
        return true;
    }

    /// <summary>The 64 bit id the connect string's xuid / steamid carries for a platform user: the id bytes read as a little-endian integer (a SteamID64 and a LOCAL id are
    /// exactly 8 bytes, so this is the steam id itself); another length is folded with FNV-1a 64 (deterministic, never 0).</summary>
    public static ulong ToXuid(OnlineUserId user)
    {
        ReadOnlySpan<byte> id = user.GetBytes();
        if (id.Length == 8)
            return System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(id);
        ulong h = 14695981039346656037UL;
        foreach (byte b in id)
            h = (h ^ b) * 1099511628211UL;
        return h == 0 ? 1 : h;
    }

    /// <summary>The text form of the `connect` command: "STEAM:76561198..." / "LOCAL:0123456789ABCDEF" (<see cref="TryParse"/>).</summary>
    public static string Format(OnlineUserId user) => T6OnlineMatch.Endpoint(user);

    /// <summary>True when <paramref name="text"/> is a platform endpoint, not "host:port": a name of 2..15 letters, one colon, and an id that is not a plain port
    /// (1..5 digits up to 65535). "localhost:28960" and "127.0.0.1:28960" stay UDP.</summary>
    public static bool IsPlatformEndpoint(string text)
    {
        text = text.Trim();
        int colon = text.IndexOf(':');
        if (colon < 2 || colon > MaxPlatformName || colon != text.LastIndexOf(':') || colon == text.Length - 1)
            return false;
        for (int i = 0; i < colon; ++i)
            if (!char.IsAsciiLetter(text[i]))
                return false;
        string rest = text[(colon + 1)..];
        bool digits = true;
        foreach (char c in rest)
            digits &= char.IsAsciiDigit(c);
        if (digits && rest.Length <= 5 && int.Parse(rest, CultureInfo.InvariantCulture) <= 65535)
            return false;
        return true;
    }

    /// <summary>"STEAM:7656..." (decimal) / "LOCAL:ABCD..." (hex, the engine's text form of a LOCAL id) / any other platform: the id as hex digits. False for a bad text.</summary>
    public static bool TryParse(string text, out OnlineUserId user)
    {
        if (!T6OnlineMatch.TryParseEndpoint(text, out user))
            return false;
        return user.Platform == "STEAM" || user.GetBytes().Length <= MaxIdBytes;
    }
}

/// <summary>The game netchan's datagrams over one purpose of the online seam's connections (see the banner).</summary>
internal sealed class T6PlatformDatagram : IT6Datagram, IT6DatagramIdentity, IDisposable
{
    /// <summary>The purpose of the game channel and its receive group (the registry is in the banner).</summary>
    public const string Purpose = "game";
    public const uint ReceiveGroup = 6;
    /// <summary>The unreliable datagram limit of LOCAL and Steam (the fake hub's MaxUnreliableBytes default).</summary>
    public const int DefaultMaxUnreliable = 1200;
    /// <summary>The largest oversize (OOB) datagram sent on the reliable lane.</summary>
    public const int MaxReliableDatagram = 16 * 1024;
    public const int MaxQueuedPerPeer = 16;
    /// <summary>The wait before a failed connect to the same peer is tried again.</summary>
    public const int RetryMs = 500;

    sealed class Peer
    {
        public T6NetAddress Address;
        public OnlineUserId User;
        public bool Authenticated, Ready, Incoming;
        public OnlineConnectionId Connection;
        public T6OnlineOp<OnlineConnectionId>? Op;
        public readonly Queue<byte[]> Pending = new();
    }

    readonly IT6Online online_;
    readonly IT6OnlineChannel channel_;
    readonly Dictionary<T6NetAddress, Peer> byAddress_ = new();
    readonly Dictionary<ulong, Peer> byConnection_ = new();
    readonly Dictionary<ulong, OnlineEndpoint> hints_ = new();
    readonly Dictionary<T6NetAddress, long> failedUntil_ = new();
    readonly Queue<(T6NetAddress From, byte[] Data)> received_ = new();
    readonly T6OnlineDatagram[] batch_ = new T6OnlineDatagram[32];
    readonly HashSet<OnlineUserId> allowed_ = new();
    readonly List<OnlineSessionId> sessions_ = new();
    readonly bool listening_;
    bool disposed_;

    /// <summary>Opens the "game" channel of <paramref name="online"/>. <paramref name="listen"/>: the server side (accepts incoming connections per the policy).</summary>
    public static OnlineResult<T6PlatformDatagram> Open(IT6Online online, bool listen, int maxUnreliable = DefaultMaxUnreliable)
    {
        var opened = online.OpenChannel(Purpose, ReceiveGroup);
        if (opened.IsError)
            return OnlineResult<T6PlatformDatagram>.Failure(opened.Result.Code, opened.Result.Message);
        var datagram = new T6PlatformDatagram(online, opened.Value!, listen, maxUnreliable);
        if (listen)
        {
            var started = opened.Value!.Listen();
            if (started.IsError)
            {
                datagram.Dispose();
                return OnlineResult<T6PlatformDatagram>.Failure(started.Code, started.Message);
            }
        }
        return datagram;
    }

    public T6PlatformDatagram(IT6Online online, IT6OnlineChannel channel, bool listen, int maxUnreliable = DefaultMaxUnreliable)
    {
        online_ = online;
        channel_ = channel;
        listening_ = listen;
        // The platform says up front what its lanes carry: the unreliable cap sizes every datagram (and the netchan fragments), and a platform without a reliable lane fragments oversize
        // datagrams from the first one instead of after a refused send.
        int platformCap = channel.MaxUnreliableBytes;
        retail_ = T6RetailWire.Enabled;
        // Retail wire (T6RetailWire): the platform's own cap (the retail platform reports 1262), not the 1200 clamp. The netchan stays at 1232 (T6Netchan.Setup clamps to FragmentSize),
        // so no netchan change is needed. A platform that reports no cap keeps the caller's default.
        MaxPayload = retail_ && platformCap > 0
            ? Math.Max(256, platformCap)
            : Math.Max(256, platformCap > 0 ? Math.Min(maxUnreliable, platformCap) : maxUnreliable);
        reliableUnsupported_ = !channel.SupportsReliable;
        channel_.Connected += OnConnected;
        channel_.Closed += OnClosed;
        if (listen)
            channel_.AcceptPolicy = Decide;
    }

    /// <summary>The unreliable datagram limit: the netchan's fragment size follows (<see cref="T6Netchan.FragmentBytes"/>).</summary>
    public int MaxPayload { get; }
    public int MaxPayloadFor(in T6NetAddress to) => MaxPayload;

    public IT6OnlineChannel Channel => channel_;
    /// <summary>The local user's address as a peer sees it; null when signed out.</summary>
    public OnlineUserId? LocalUser => online_.UserId;

    // ---- the accept policy (server side) ----------------------------------------------------------------------------------------------

    /// <summary>Dev switch: accept every incoming connection the engine lets through (the engine's own member / AllowPeer rule still applies).</summary>
    public bool AcceptAnyone { get; set; }

    /// <summary>The hook the G4 go flow sets: true accepts <paramref name="user"/> (consulted after the allowed users and the session members). Runs inside the online Pump.</summary>
    public Func<OnlineUserId, bool>? AcceptUser { get; set; }

    /// <summary>Accepts <paramref name="user"/> and vouches for it to the engine (IT6Online.AllowPeer) so a non-member can connect.</summary>
    public void AllowUser(OnlineUserId user)
    {
        allowed_.Add(user);
        online_.AllowPeer(user);
    }

    public void RevokeUser(OnlineUserId user) => allowed_.Remove(user);

    /// <summary>Accepts the members of <paramref name="session"/> (the host's party / match session: the default policy of a listen host).</summary>
    public void AcceptSessionMembers(OnlineSessionId session)
    {
        if (!sessions_.Contains(session))
            sessions_.Add(session);
    }

    public void StopAcceptingSessionMembers(OnlineSessionId session) => sessions_.Remove(session);

    /// <summary>Counters (tests, diagnostics).</summary>
    public long Accepted, PolicyRefused, DatagramsSent, DatagramsReceived, ReliableSent, QueueDropped, ConnectFailures, Oversize;
    public string? LastConnectError { get; private set; }

    bool Decide(T6OnlineIncoming incoming)
    {
        if (incoming.Endpoint is { } hint)
            hints_[incoming.Connection.Value] = hint;   // the claimed endpoint: the peer's address when the transport proves nothing (the dev switch)
        if (AcceptAnyone)
        {
            ++Accepted;
            return true;
        }
        OnlineUserId? user = incoming.Identity.IsAuthenticated ? incoming.Identity.User : null;
        // Retail wire: dwNet proves the security id (the DTLS association needs the session key) but names no user. The platform derives the peer's id from it (security id +
        // address, never the key) and carries it in the incoming endpoint; the policies below (allowed users, session members, the hook) then judge that id. The server endpoint
        // still sees the peer as NOT authenticated (Peer.Authenticated needs the transport's own proof of a user).
        if (user is null && retail_ && incoming.Endpoint is { } retailEndpoint && retailEndpoint.Id.IsValid)
            user = retailEndpoint.Id;
        bool ok = false;
        if (user is { } u)
        {
            ok = allowed_.Contains(u);
            for (int i = 0; !ok && i < sessions_.Count; ++i)
                ok = online_.GetMembers(sessions_[i]).Contains(u);
            if (!ok && AcceptUser is { } hook)
                ok = hook(u);
        }
        if (ok)
            ++Accepted;
        else
        {
            ++PolicyRefused;
            hints_.Remove(incoming.Connection.Value);
        }
        return ok;
    }

    // ---- connections ---------------------------------------------------------------------------------------------------------------------

    static long TickMs() => Environment.TickCount64;

    /// <summary>The clock of the connect retry backoff (milliseconds); tests drive it with simulated time.</summary>
    public Func<long> ClockMs { get; set; } = TickMs;

    void OnConnected(T6OnlineConnectionEvent e)
    {
        Service();
        if (byConnection_.TryGetValue(e.Connection.Value, out Peer? known))
        {
            MarkReady(known);
            return;
        }
        RegisterIncoming(e.Connection, e.Endpoint);
    }

    void OnClosed(T6OnlineConnectionEvent e)
    {
        hints_.Remove(e.Connection.Value);
        if (!byConnection_.Remove(e.Connection.Value, out Peer? peer))
            return;
        if (byAddress_.TryGetValue(peer.Address, out Peer? current) && ReferenceEquals(current, peer))
            byAddress_.Remove(peer.Address);
    }

    Peer? RegisterIncoming(OnlineConnectionId connection, OnlineEndpoint? endpoint)
    {
        if (channel_.GetStatus(connection) is not { } status || status.State is OnlineConnectionState.Closed)
            return null;
        OnlineRemoteIdentity identity = channel_.GetRemoteIdentity(connection);
        if (endpoint is null && hints_.TryGetValue(connection.Value, out OnlineEndpoint hint))
            endpoint = hint;
        OnlineUserId? user = identity.User;
        if (user is null && endpoint is { } ep && ep.Id.IsValid)
            user = ep.Id;
        if (user is not { } who || !T6PlatformAddress.TryEncode(who, T6PlatformAddress.GamePurpose, out T6NetAddress address))
            return null;
        if (byAddress_.TryGetValue(address, out Peer? existing))
        {
            if (existing.Connection.IsValid)
            {
                channel_.Close(connection, 0, "duplicate game connection");
                return existing;
            }
            existing.Connection = connection;
            byConnection_[connection.Value] = existing;
            MarkReady(existing);
            return existing;
        }
        var peer = new Peer { Address = address, User = who, Authenticated = identity.IsAuthenticated && identity.User == who, Incoming = true, Connection = connection };
        byAddress_[address] = peer;
        byConnection_[connection.Value] = peer;
        if (status.State == OnlineConnectionState.Connected)
            peer.Ready = true;
        return peer;
    }

    void MarkReady(Peer peer)
    {
        if (peer.Ready)
            return;
        peer.Ready = true;
        // the identity may only be known now (an outgoing connect learns it when it is established)
        OnlineRemoteIdentity identity = channel_.GetRemoteIdentity(peer.Connection);
        peer.Authenticated = identity.IsAuthenticated && identity.User == peer.User;
        while (peer.Pending.Count > 0)
        {
            byte[] data = peer.Pending.Dequeue();
            SendNow(peer, data);
        }
    }

    /// <summary>Polls the connects in flight; called by Send, TryReceive and the connection events (game thread).</summary>
    void Service()
    {
        List<Peer>? remove = null;
        foreach (Peer peer in byAddress_.Values)
        {
            if (peer.Ready)
                continue;
            if (peer.Op is { } op)
            {
                if (!op.IsDone)
                    continue;
                if (op.IsFailed)
                {
                    ++ConnectFailures;
                    LastConnectError = op.Result.ToString();
                    failedUntil_[peer.Address] = ClockMs() + RetryMs;
                    (remove ??= []).Add(peer);
                    continue;
                }
                peer.Connection = op.Value;
                peer.Op = null;
                byConnection_[peer.Connection.Value] = peer;
            }
            if (!peer.Connection.IsValid)
                continue;
            var status = channel_.GetStatus(peer.Connection);
            if (status is null || status.Value.State == OnlineConnectionState.Closed)
            {
                (remove ??= []).Add(peer);
                continue;
            }
            if (status.Value.State == OnlineConnectionState.Connected)
                MarkReady(peer);
        }
        if (remove is null)
            return;
        foreach (Peer peer in remove)
        {
            byAddress_.Remove(peer.Address);
            if (peer.Connection.IsValid)
                byConnection_.Remove(peer.Connection.Value);
        }
    }

    // ---- IT6Datagram -------------------------------------------------------------------------------------------------------------------

    public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
    {
        if (disposed_ || to.Kind != T6NetAddressKind.Platform || to.Purpose != T6PlatformAddress.GamePurpose || data.Length > MaxReliableDatagram)
            return false;
        if (retail_ && data.Length > MaxPayload)
        {
            // refused at once (not queued behind the connect): see SendNow
            ++Oversize;
            T6RetailWire.ReportOversize(data.Length, MaxPayload);
            Log?.Invoke($"game channel: refused a {data.Length} byte datagram on the retail wire (limit {MaxPayload})\n");
            ++SendFailures;
            return false;
        }
        Service();
        if (!byAddress_.TryGetValue(to, out Peer? peer))
        {
            if (listening_)
                return false;   // a listening host answers the peers that connected to it; it never dials one (a closed client connection is gone)
            if (HasFailureBackoff(to) || !T6PlatformAddress.TryDecode(to, out OnlineUserId user))
                return false;
            if (online_.UserId is null)
                return false;
            peer = new Peer { Address = to, User = user };
            peer.Op = channel_.Connect(OnlineEndpoint.ForPeer(user, Purpose));
            byAddress_[to] = peer;
            Service();
            byAddress_.TryGetValue(to, out peer);
            if (peer is null)
                return false;
        }
        if (!peer.Ready)
        {
            if (peer.Pending.Count >= MaxQueuedPerPeer)
            {
                peer.Pending.Dequeue();
                ++QueueDropped;
            }
            peer.Pending.Enqueue(data.ToArray());
            return true;
        }
        return SendNow(peer, data.ToArray());
    }

    /// <summary>Retail wire: dwGetConnectionTaskStatus of the server address. The first call starts the connection to the peer (retail starts it before CL_Connect); true once it is up.
    /// A failed connection stays false (the client's connect timeout ends the attempt).</summary>
    public bool IsConnectionUp(in T6NetAddress to)
    {
        if (disposed_ || listening_ || to.Kind != T6NetAddressKind.Platform || to.Purpose != T6PlatformAddress.GamePurpose)
            return false;
        Service();
        if (!byAddress_.TryGetValue(to, out Peer? peer))
        {
            if (HasFailureBackoff(to) || !T6PlatformAddress.TryDecode(to, out OnlineUserId user) || online_.UserId is null)
                return false;
            peer = new Peer { Address = to, User = user };
            peer.Op = channel_.Connect(OnlineEndpoint.ForPeer(user, Purpose));
            byAddress_[to] = peer;
            Service();
            byAddress_.TryGetValue(to, out peer);
        }
        return peer is { Ready: true };
    }

    bool HasFailureBackoff(in T6NetAddress to)
    {
        if (!failedUntil_.TryGetValue(to, out long until))
            return false;
        if (ClockMs() >= until)
        {
            failedUntil_.Remove(to);
            return false;
        }
        return true;
    }

    /// <summary>NOT RETAIL, diagnostics: send failures and the fragmentation fallback (null: silent).</summary>
    public Action<string>? Log { get; set; }

    // An oversize (OOB) datagram: the reliable lane when the platform has one (Steam sockets); a platform without it (the LOCAL platform answers NotSupported for a reliable send, and its
    // unreliable lane caps at 1200 bytes) gets the datagram split into fragments <= MaxPayload that the receiver reassembles (FragmentMarker). A lost fragment loses the datagram; the
    // protocol that sends oversize datagrams (the stats upload) resends them. Every failed send is counted and logged.
    bool reliableUnsupported_;
    /// <summary>The gate (T6RetailWire.Enabled) as it was when this datagram was created: on the retail wire the FE FF FF FF fragments and the reliable lane are unreachable.</summary>
    readonly bool retail_;
    byte fragmentId_;
    const int FragmentHeader = 7;

    bool SendNow(Peer peer, byte[] data)
    {
        if (data.Length <= MaxPayload)
            return SendOne(peer, data, reliable: false);
        ++Oversize;
        if (retail_)
        {
            // Retail wire: a datagram above the platform cap fails with a clear error; it is never fragmented with the non-retail marker nor sent on a reliable lane.
            T6RetailWire.ReportOversize(data.Length, MaxPayload);
            Log?.Invoke($"game channel: refused a {data.Length} byte datagram on the retail wire (limit {MaxPayload})\n");
            ++SendFailures;
            return false;
        }
        if (!reliableUnsupported_)
        {
            if (SendOne(peer, data, reliable: true))
            {
                ++ReliableSent;
                return true;
            }
            reliableUnsupported_ = true;
            Log?.Invoke($"game channel: the platform refused a reliable send of {data.Length} bytes; oversize datagrams are fragmented from now on\n");
        }
        int chunk = MaxPayload - FragmentHeader;
        int count = (data.Length + chunk - 1) / chunk;
        if (count > 255)
            return false;
        byte id = ++fragmentId_;
        bool all = true;
        for (int i = 0; i < count; ++i)
        {
            int length = Math.Min(chunk, data.Length - i * chunk);
            byte[] fragment = new byte[FragmentHeader + length];
            fragment[0] = 0xfe; fragment[1] = fragment[2] = fragment[3] = 0xff;
            fragment[4] = id; fragment[5] = (byte)i; fragment[6] = (byte)count;
            Buffer.BlockCopy(data, i * chunk, fragment, FragmentHeader, length);
            all &= SendOne(peer, fragment, reliable: false);
        }
        ++Fragmented;
        return all;
    }

    bool SendOne(Peer peer, byte[] data, bool reliable)
    {
        bool ok = channel_.Send(peer.Connection, data, reliable);
        if (ok)
            ++DatagramsSent;
        else if (!reliable || !reliableUnsupported_)
        {
            ++SendFailures;
            if (SendFailures <= 5 || SendFailures % 100 == 0)
                Log?.Invoke($"game channel: the platform refused a {(reliable ? "reliable" : "unreliable")} send of {data.Length} bytes to {peer.User.Platform}:{peer.User.Text} (failure {SendFailures})\n");
        }
        return ok;
    }

    /// <summary>Oversize datagrams sent as fragments, and the sends the platform refused.</summary>
    public long Fragmented, SendFailures;

    // Reassembly of the fragments above: (peer, id) -> the parts received so far.
    sealed class Reassembly { public byte[]?[] Parts = []; public int Got; }
    readonly Dictionary<(Peer, byte), Reassembly> reassembly_ = new();

    byte[]? Reassemble(Peer peer, byte[] fragment)
    {
        byte id = fragment[4], index = fragment[5], count = fragment[6];
        if (count == 0 || index >= count)
            return null;
        if (reassembly_.Count > 32)
            reassembly_.Clear();
        if (!reassembly_.TryGetValue((peer, id), out Reassembly? entry) || entry.Parts.Length != count)
            reassembly_[(peer, id)] = entry = new Reassembly { Parts = new byte[]?[count] };
        if (entry.Parts[index] is null)
        {
            entry.Parts[index] = fragment.AsSpan(FragmentHeader).ToArray();
            ++entry.Got;
        }
        if (entry.Got < count)
            return null;
        reassembly_.Remove((peer, id));
        return [.. entry.Parts.SelectMany(part => part!)];
    }

    public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
    {
        length = 0;
        from = default;
        if (disposed_)
            return false;
        Service();
        for (;;)
        {
            while (received_.Count > 0)
            {
                var (source, data) = received_.Dequeue();
                if (data.Length > buffer.Length)
                    continue;   // larger than the receive buffer: discarded, like every IT6Datagram
                data.CopyTo(buffer);
                length = data.Length;
                from = source;
                ++DatagramsReceived;
                return true;
            }
            int n = channel_.Receive(batch_);
            if (n <= 0)
                return false;
            for (int i = 0; i < n; ++i)
            {
                T6OnlineDatagram datagram = batch_[i];
                if (!byConnection_.TryGetValue(datagram.Connection.Value, out Peer? peer))
                    peer = RegisterIncoming(datagram.Connection, null);   // data before the Connected event ran (the pump comes later): learn the peer now
                if (peer is null)
                    continue;
                byte[] payload = datagram.Data;
                if (payload.Length >= FragmentHeader && payload[0] == 0xfe && payload[1] == 0xff && payload[2] == 0xff && payload[3] == 0xff)
                {
                    byte[]? whole = Reassemble(peer, payload);
                    if (whole is null)
                        continue;
                    payload = whole;
                }
                received_.Enqueue((peer.Address, payload));
            }
            Array.Clear(batch_, 0, n);
        }
    }

    // ---- IT6DatagramIdentity -----------------------------------------------------------------------------------------------------------

    public bool TryGetVerifiedId(in T6NetAddress peer, out ulong id)
    {
        id = 0;
        if (peer.Kind != T6NetAddressKind.Platform || !byAddress_.TryGetValue(peer, out Peer? entry) || !entry.Authenticated)
            return false;
        id = T6PlatformAddress.ToXuid(entry.User);
        return id != 0;
    }

    /// <summary>The connection state of a peer (tests): null when no connection is known.</summary>
    public OnlineConnectionStatus? StatusOf(in T6NetAddress peer) =>
        byAddress_.TryGetValue(peer, out Peer? entry) && entry.Connection.IsValid ? channel_.GetStatus(entry.Connection) : null;

    /// <summary>Closes the connection to <paramref name="peer"/> (the server dropped the client / the client left).</summary>
    public void Disconnect(in T6NetAddress peer)
    {
        if (!byAddress_.Remove(peer, out Peer? entry))
            return;
        if (entry.Connection.IsValid)
        {
            byConnection_.Remove(entry.Connection.Value);
            channel_.Close(entry.Connection, 0, "game disconnect");
        }
    }

    public void Dispose()
    {
        if (disposed_)
            return;
        disposed_ = true;
        channel_.Connected -= OnConnected;
        channel_.Closed -= OnClosed;
        if (listening_)
        {
            channel_.AcceptPolicy = null;
            _ = channel_.StopListening();
        }
        byAddress_.Clear();
        byConnection_.Clear();
        channel_.Dispose();
    }
}
