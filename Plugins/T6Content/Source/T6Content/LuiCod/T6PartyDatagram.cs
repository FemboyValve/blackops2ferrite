using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// O4a (plan D3): the party packets over the engine's "party" channel (IT6OnlineChannel, receive group
// EngineDwNetLayer.PartyReceiveGroup). Retail sends them as connectionless packets (NET_OutOfBandPrint / NET_OutOfBandData,
// [recomp-unproven] NET_OutOfBandPrint / NET_OutOfBandData: the text "<partyId char><name> <args>" then, for data packets, a payload) to a netadr_t; the receiver dispatches on
// the text (Party_HandlePacket 004f7300 -> the client table (t6mp.exe 00b2df10), PartyHost_HandlePacket 00508a90 -> the host table (t6mp.exe 00b32b80):
// both tables read from the t6mp data section [t6mp-data], names + handlers in the plan section 13).
//
// NOT RETAIL (this whole class is the transport substitution):
//   * netadr_t <-> platform user: the engine has no IP address for a peer, so each remote user gets a synthetic netadr_t in this
//     process (type 4 = NA_IP, ip 10.x.y.z from a counter, port 28960, localNetID 0); an address is only ever compared with
//     addresses of the same process. The common address (bdCommonAddr / XNADDR, member +0xb0) is O1's serialised
//     EngineDwNetLayer.LocalCommonAddress of the user.
//   * a packet's "from" is the channel connection's AUTHENTICATED remote identity, never anything inside the packet; packets from a
//     connection whose identity the transport did not prove are dropped (the fake / engine channels report it).
//   * xuid of a user (the 64-bit id the party packets carry as the member's player): the Steam id for a STEAM user (8 bytes),
//     else a stable 64-bit hash (FNV-1a) of platform and id with the top bit set.
// ============================================================================

internal sealed class T6PartyDatagram : IDisposable
{
    public const int NetadrSize = 0x14;
    public const int NetadrTypeLoopback = 2;
    public const int NetadrTypeIp = 4;
    public const ushort Port = 28960;
    /// <summary>The most bytes of one datagram this transport sends (the fake hub's unreliable limit is 1200).</summary>
    public const int FerriteMaxPacket = 1200;
    /// <summary>Retail wire (T6RetailWire.Enabled): the retail platform's datagram cap; retail party segments (1223 bytes) must pass.</summary>
    // dwSendTo takes 0x4ee bytes of the FRAMED packet (Sys_SendPacket adds serverID 2 + netsrc nibbles 1 + checksum 2: the plugin frames, OnlineDemonware/src/platform_wire.hpp), so the payload is 1257.
    public const int RetailMaxPacket = 1257;
    /// <summary>The datagram limit in force: <see cref="RetailMaxPacket"/> under the retail gate, else <see cref="FerriteMaxPacket"/>.</summary>
    public static int MaxPacket => T6RetailWire.Enabled ? RetailMaxPacket : FerriteMaxPacket;

    readonly IT6Online online_;
    readonly IT6OnlineChannel channel_;
    readonly Dictionary<OnlineUserId, uint> ipOf_ = new();
    readonly Dictionary<uint, OnlineUserId> userOf_ = new();
    readonly Dictionary<OnlineUserId, OnlineConnectionId> connection_ = new();
    readonly Dictionary<OnlineConnectionId, OnlineUserId> userOfConnection_ = new();
    readonly Dictionary<OnlineUserId, T6OnlineOp<OnlineConnectionId>> connecting_ = new();
    readonly Dictionary<OnlineUserId, List<byte[]>> pending_ = new();
    readonly List<OnlineUserId> unreachable_ = new();
    readonly Dictionary<ulong, OnlineUserId> retailPeers_ = new();   // retail wire: the peer an accepted incoming connection was named by (connection id value -> user)
    readonly HashSet<OnlineUserId> failed_ = new();
    uint nextIp_ = 0x0a000001;
    bool disposed_;

    public T6PartyDatagram(IT6Online online, IT6OnlineChannel channel)
    {
        online_ = online;
        channel_ = channel;
        // Every incoming connection of the purpose is accepted when the transport proved who it is (the engine already limits the
        // incoming ones to members of a session the user is in and to peers vouched by AllowPeer).
        channel_.AcceptPolicy = incoming =>
        {
            if (incoming.Identity.IsAuthenticated && incoming.Identity.User is { IsValid: true })
                return true;
            // Retail wire: dwNet proves the security id (the DTLS association needs the session key), not a user. The platform names the peer by an id derived from it
            // (security id + address), carried by the incoming endpoint; the engine's accept policy (session members / AllowPeer / Any) already ran before this one.
            if (T6RetailWire.Enabled && incoming.Endpoint is { } endpoint && endpoint.Id.IsValid)
            {
                retailPeers_[incoming.Connection.Value] = endpoint.Id;
                return true;
            }
            return false;
        };
        channel_.Closed += OnClosed;
    }

    public IT6Online Online => online_;
    public OnlineUserId? LocalUser => online_.UserId;

    /// <summary>Datagrams dropped because the transport did not prove the sender.</summary>
    public int DroppedUnauthenticated { get; private set; }

    /// <summary>Datagrams that were not delivered to the transport (not connected, too large).</summary>
    public int SendFailures { get; private set; }

    /// <summary>NOT RETAIL, diagnostics: connect results, drops and queued sends (null: silent).</summary>
    public Action<string>? Log { get; set; }

    // ---- identity mapping ---------------------------------------------------------------------------------------------

    /// <summary>The 64-bit id the party packets carry for a user.</summary>
    public static ulong XuidOf(OnlineUserId id)
    {
        ReadOnlySpan<byte> raw = id.GetBytes();
        // ONE definition with T6PlatformSteamUser.SteamId (the local user's xuid, E.liveXuid, the stats file key): an 8 byte platform id is the little-endian 64-bit value of its bytes,
        // whatever the platform (STEAM, LOCAL ...). The sender a party packet comes from and the xuid its member record claims are then the same number.
        if (raw.Length == 8)
            return BitConverter.ToUInt64(raw);
        ulong h = 0xcbf29ce484222325UL;
        foreach (char c in id.Platform)
            h = (h ^ (byte)c) * 0x100000001b3UL;
        h = (h ^ 0xff) * 0x100000001b3UL;
        foreach (byte b in raw)
            h = (h ^ b) * 0x100000001b3UL;
        return h | 0x8000000000000000UL;
    }

    /// <summary>The synthetic netadr_t (0x14 bytes) of a remote user.</summary>
    public byte[] AddressOf(OnlineUserId user)
    {
        if (!ipOf_.TryGetValue(user, out uint ip))
        {
            ip = nextIp_++;
            ipOf_[user] = ip;
            userOf_[ip] = user;
        }
        var adr = new byte[NetadrSize];
        BitConverter.TryWriteBytes(adr.AsSpan(0, 4), ip);
        BitConverter.TryWriteBytes(adr.AsSpan(4, 2), Port);
        BitConverter.TryWriteBytes(adr.AsSpan(8, 4), NetadrTypeIp);
        return adr;
    }

    /// <summary>The user a netadr_t of this transport names (false for loopback, bots, foreign addresses).</summary>
    public bool TryUserOf(ReadOnlySpan<byte> netadr, out OnlineUserId user)
    {
        user = default;
        if (netadr.Length < NetadrSize || BitConverter.ToInt32(netadr.Slice(8, 4)) != NetadrTypeIp)
            return false;
        return userOf_.TryGetValue(BitConverter.ToUInt32(netadr[..4]), out user);
    }

    /// <summary>NET_CompareAdrSigned (004db798) for the transport's addresses: type, ip and port equal.</summary>
    public static bool SameAddress(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) =>
        a.Length >= NetadrSize && b.Length >= NetadrSize && a[..6].SequenceEqual(b[..6]) && a.Slice(8, 4).SequenceEqual(b.Slice(8, 4));

    // ---- association (retail wire) ------------------------------------------------------------------------------------

    /// <summary>
    /// The state of the connection to a remote host the way the prober's STATE_ASSOCIATING reads it: dwGetConnectionTaskStatus (recomp cl_party_matchmaking.cpp:288-296, STATE_ASSOCIATING)
    /// answers TASK_COMPLETE / TASK_ERROR / still running for the host address PartyProber_Connect (0050daf0, Engine/src/CIL_library/source_part92.cpp:851-885:
    /// dwRegisterSecIDAndKey + dwCommonAddrToNetadr) started. Here the connection of the party channel (the plugin registers the session's security id and key at join).
    /// </summary>
    public T6PartyAssociation Association(OnlineUserId user)
    {
        if (connection_.TryGetValue(user, out var id))
        {
            if (channel_.GetStatus(id) is { State: OnlineConnectionState.Closed })
                return T6PartyAssociation.Failed;
            return IsConnected(id) ? T6PartyAssociation.Complete : T6PartyAssociation.Pending;
        }
        if (connecting_.ContainsKey(user))
            return T6PartyAssociation.Pending;
        return failed_.Contains(user) ? T6PartyAssociation.Failed : T6PartyAssociation.None;
    }

    /// <summary>Starts the connection to <paramref name="user"/> without a datagram (PartyProber_Connect: the host's security id and key are registered and the association begins).</summary>
    public void BeginAssociate(OnlineUserId user)
    {
        failed_.Remove(user);
        if (disposed_ || connection_.ContainsKey(user) || connecting_.ContainsKey(user))
            return;
        connecting_[user] = channel_.Connect(OnlineEndpoint.ForPeer(user, channel_.Purpose));
    }

    // ---- sending ----------------------------------------------------------------------------------------------------

    /// <summary>NET_OutOfBandPrint / NET_OutOfBandData: one datagram to <paramref name="netadr"/>. False for an address of no user or a datagram that cannot be sent.</summary>
    public bool Send(ReadOnlySpan<byte> netadr, ReadOnlySpan<byte> packet)
    {
        if (disposed_ || packet.Length > MaxPacket || !TryUserOf(netadr, out var user))
        {
            ++SendFailures;
            return false;
        }
        if (connection_.TryGetValue(user, out var id) && IsConnected(id))
        {
            bool sent = channel_.Send(id, packet.ToArray());
            if (!sent)
                ++SendFailures;
            return sent;
        }
        Log?.Invoke($"party channel: no connection to {user.Platform}:{user.Text} yet ({(connecting_.ContainsKey(user) ? "connecting" : "starting a connect")}); the datagram waits");
        if (!pending_.TryGetValue(user, out var queue))
            pending_[user] = queue = [];
        if (queue.Count < 32)
            queue.Add(packet.ToArray());
        if (!connection_.ContainsKey(user) && !connecting_.ContainsKey(user))
            connecting_[user] = channel_.Connect(OnlineEndpoint.ForPeer(user, channel_.Purpose));
        return true;
    }

    // NOT RETAIL (O7): a connection the connect op completed is usable unless the transport says it is still being made or is closed. A status the platform does not report (null) is
    // not "not connected": waiting for a Connected state that never comes left the queued joinParty unsent until the join timed out and closed the connection.
    bool IsConnected(OnlineConnectionId id) => channel_.GetStatus(id) is not { State: OnlineConnectionState.Connecting or OnlineConnectionState.Closed };

    /// <summary>Closes the connection to a user (a refused or kicked member).</summary>
    public void CloseUser(OnlineUserId user, uint reason = 0, string text = "")
    {
        Log?.Invoke($"party channel: closing the connection to {user.Platform}:{user.Text} (reason {reason}, '{text}', {(connection_.ContainsKey(user) ? "open" : "none open")}, {(pending_.TryGetValue(user, out var unsent) ? unsent.Count : 0)} unsent datagram(s)); caller: " +
            string.Join(" <- ", new System.Diagnostics.StackTrace(1, false).GetFrames().Take(5).Select(frame => frame.GetMethod()?.Name)));
        pending_.Remove(user);
        connecting_.Remove(user);
        if (connection_.Remove(user, out var id))
        {
            userOfConnection_.Remove(id);
            channel_.Close(id, reason, text);
        }
    }

    void OnClosed(T6OnlineConnectionEvent value)
    {
        retailPeers_.Remove(value.Connection.Value);
        if (userOfConnection_.Remove(value.Connection, out var user) && connection_.TryGetValue(user, out var id) && id == value.Connection)
            connection_.Remove(user);
    }

    // ---- receiving --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Advances the connects, flushes the datagrams that waited for them and hands every received datagram to
    /// <paramref name="handler"/>(from netadr, sender user, packet bytes). Call once per frame after the seam's Pump.
    /// Returns the users that could not be reached.
    /// </summary>
    public IReadOnlyList<OnlineUserId> Pump(Action<byte[], OnlineUserId, byte[]> handler)
    {
        unreachable_.Clear();
        if (disposed_)
            return unreachable_;
        foreach (var (user, op) in connecting_.ToArray())
        {
            if (!op.IsDone)
                continue;
            connecting_.Remove(user);
            if (op.IsOk)
            {
                Log?.Invoke($"party channel: connected to {user.Platform}:{user.Text} (status {(channel_.GetStatus(op.Value) is { } status ? status.State.ToString() : "unreported")})");
                connection_[user] = op.Value;
                userOfConnection_[op.Value] = user;
            }
            else
            {
                pending_.Remove(user);
                Log?.Invoke($"party channel: the connect to {user.Platform}:{user.Text} FAILED: {op.Result} ({(pending_.TryGetValue(user, out var lost) ? lost.Count : 0)} datagram(s) dropped)");
                unreachable_.Add(user);
                failed_.Add(user);
            }
        }
        foreach (var (user, queue) in pending_.ToArray())
        {
            if (!connection_.TryGetValue(user, out var id) || !IsConnected(id))
                continue;
            Log?.Invoke($"party channel: sending {queue.Count} queued datagram(s) to {user.Platform}:{user.Text}");
            pending_.Remove(user);
            foreach (var packet in queue)
                if (!channel_.Send(id, packet))
                    ++SendFailures;
        }
        var batch = new T6OnlineDatagram[16];
        int count;
        while ((count = channel_.Receive(batch)) > 0)
        {
            for (int i = 0; i < count; ++i)
            {
                var datagram = batch[i];
                var identity = channel_.GetRemoteIdentity(datagram.Connection);
                // An incoming connection carries the transport-proven identity; a connection WE opened (the initiator) is unproven by design (the engine proves only the accepting side):
                // its peer is the user we dialed, which the connect op recorded.
                OnlineUserId user = default;
                bool identified = identity.IsAuthenticated && identity.User is { IsValid: true } proven && (user = proven).IsValid;
                if (!identified && userOfConnection_.TryGetValue(datagram.Connection, out var dialed) && connection_.TryGetValue(dialed, out var dialedId) && dialedId == datagram.Connection)
                {
                    user = dialed;
                    identified = true;
                }
                if (!identified && retailPeers_.TryGetValue(datagram.Connection.Value, out var retailPeer) && retailPeer.IsValid)
                {
                    user = retailPeer;   // retail wire: an inbound peer the accept policy named (see the constructor)
                    identified = true;
                }
                if (!identified)
                {
                    Log?.Invoke("party channel: a datagram from an unauthenticated connection was dropped");
                    ++DroppedUnauthenticated;
                    continue;
                }
                userOfConnection_[datagram.Connection] = user;
                if (!connection_.TryGetValue(user, out var known) || !IsConnected(known))
                    connection_[user] = datagram.Connection;
                handler(AddressOf(user), user, datagram.Data);
            }
        }
        return unreachable_;
    }

    public void Dispose()
    {
        if (disposed_)
            return;
        disposed_ = true;
        channel_.Closed -= OnClosed;
        channel_.AcceptPolicy = null;
        pending_.Clear();
        connecting_.Clear();
        connection_.Clear();
        userOfConnection_.Clear();
        retailPeers_.Clear();
    }
}

/// <summary>The association of the party channel with a remote host (see <see cref="T6PartyDatagram.Association"/>).</summary>
internal enum T6PartyAssociation
{
    /// <summary>No connection was started to the user.</summary>
    None,
    /// <summary>TASK_IN_PROGRESS: the connection is being made.</summary>
    Pending,
    /// <summary>TASK_COMPLETE: datagrams go out at once.</summary>
    Complete,
    /// <summary>TASK_ERROR: the connect failed or the connection closed.</summary>
    Failed,
}
