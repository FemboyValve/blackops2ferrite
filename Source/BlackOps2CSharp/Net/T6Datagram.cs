using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace T6.Game;

// ============================================================================
// The datagram layer under Net/T6Netchan.cs: what retail's NET_SendPacket 00678480 / NET_GetPacket / Sys_SendPacket / the loopback
// queues (PacketRouter::SendLoopback / ReceiveLoopback, NET_GetLoopPacket 00678390) are to the netchan. Retail routes by netadr_t.type
// (NA_LOOPBACK -> in-process queue, NA_BOT / NA_BAD -> dropped, otherwise a UDP / platform socket).
//
// NOT RETAIL (whole file):
//  * IT6Datagram, T6NetAddress, T6InProcessDatagramPair, T6UdpDatagram and T6ConditionedDatagram are port types: retail has one
//    global socket set (net_ip / the Xbox Live and Steam transports of Sys_SendPacket) and the loopback ring of netsrc_t queues.
//    The address is a value type of kind InProcess (retail NA_LOOPBACK), Udp (NA_IP) or Platform (an opaque 64-byte platform id plus
//    a purpose byte, for the engine Connections adapter that comes later; retail's XNADDR / XNKID is the analogue).
//  * T6ConditionedDatagram is a test / soak tool (retail has the developer cvars net_noudp / loopback only).
// ============================================================================

/// <summary>NET_SendPacket / NET_GetPacket: unreliable datagram transport. No call allocates after construction.</summary>
internal interface IT6Datagram
{
    /// <summary>Send one datagram; false when it could not be queued (full ring, unreachable address kind, too large). Loss is not an error.</summary>
    bool Send(in T6NetAddress to, ReadOnlySpan<byte> data);

    /// <summary>Take the next received datagram into <paramref name="buffer"/> (a datagram larger than the buffer is discarded).</summary>
    bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from);

    /// <summary>
    /// The largest datagram this transport carries to <paramref name="to"/> as ONE datagram (NOT RETAIL: retail's fragment size is the constant 1232
    /// of NetChannel.cpp, which suits a UDP socket). The netchan sizes its fragments from it at Netchan_Setup (<see cref="T6Netchan.FragmentBytes"/>), so
    /// a platform transport with a smaller unreliable limit (Steam / the engine's connections: 1200) still carries every netchan packet. The default is
    /// the netchan's own packet buffer, which keeps the retail 1232 on UDP, in-process and test transports.
    /// </summary>
    int MaxPayloadFor(in T6NetAddress to) => MaxPayload;

    /// <summary>The destination-independent form of <see cref="MaxPayloadFor"/> (default: the retail packet buffer, <see cref="T6Netchan.PacketSize"/>).</summary>
    int MaxPayload => T6Netchan.PacketSize;
}

/// <summary>
/// A transport that can prove who a peer is (NOT RETAIL: retail trusts the claimed xuid / steamid of the connect string and authenticates the
/// ticket afterwards, LiveSteam_Server_ClientSteamAuthentication 007e9380). The platform datagram (Net/T6PlatformDatagram.cs) implements it from the engine
/// connection's remote identity; the server endpoint compares the connect string with it and may skip the ticket step
/// (<see cref="T6SvNetConfig.SkipAuthWhenVerifiedByTransport"/>).
/// </summary>
internal interface IT6DatagramIdentity
{
    /// <summary>True with <paramref name="id"/> (the 64 bit id the connect string's xuid / steamid must equal, <see cref="T6PlatformAddress.ToXuid"/>) when the transport authenticated <paramref name="peer"/>.</summary>
    bool TryGetVerifiedId(in T6NetAddress peer, out ulong id);
}

internal enum T6NetAddressKind : byte
{
    /// <summary>NA_BAD / NA_BOT: nothing is sent to it.</summary>
    None = 0,
    /// <summary>NA_LOOPBACK: <see cref="T6NetAddress.Port"/> is the endpoint number.</summary>
    InProcess = 1,
    /// <summary>NA_IP / NA_IPv6: 16-byte address (IPv4 as the mapped form) and port.</summary>
    Udp = 2,
    /// <summary>A platform (Steam / engine Connections) peer: 64 opaque bytes and a purpose.</summary>
    Platform = 3,
}

/// <summary>Small value type; equality compares every field. Pass by <c>in</c>.</summary>
internal readonly struct T6NetAddress : IEquatable<T6NetAddress>
{
    public readonly T6NetAddressKind Kind;
    /// <summary>Platform addresses: what the connection is for (game, party, probe...). Zero otherwise.</summary>
    public readonly byte Purpose;
    public readonly ushort Port;
    readonly ulong hi, lo;
    readonly ulong p0, p1, p2, p3, p4, p5, p6, p7;

    T6NetAddress(T6NetAddressKind kind, byte purpose, ushort port, ulong hi, ulong lo)
    {
        Kind = kind;
        Purpose = purpose;
        Port = port;
        this.hi = hi;
        this.lo = lo;
        p0 = p1 = p2 = p3 = p4 = p5 = p6 = p7 = 0;
    }

    T6NetAddress(byte purpose, ReadOnlySpan<byte> id)
    {
        Kind = T6NetAddressKind.Platform;
        Purpose = purpose;
        Port = 0;
        hi = lo = 0;
        Span<byte> padded = stackalloc byte[64];
        padded.Clear();
        id[..Math.Min(id.Length, 64)].CopyTo(padded);
        p0 = BinaryPrimitives.ReadUInt64LittleEndian(padded);
        p1 = BinaryPrimitives.ReadUInt64LittleEndian(padded[8..]);
        p2 = BinaryPrimitives.ReadUInt64LittleEndian(padded[16..]);
        p3 = BinaryPrimitives.ReadUInt64LittleEndian(padded[24..]);
        p4 = BinaryPrimitives.ReadUInt64LittleEndian(padded[32..]);
        p5 = BinaryPrimitives.ReadUInt64LittleEndian(padded[40..]);
        p6 = BinaryPrimitives.ReadUInt64LittleEndian(padded[48..]);
        p7 = BinaryPrimitives.ReadUInt64LittleEndian(padded[56..]);
    }

    public static T6NetAddress InProcess(int endpoint) => new(T6NetAddressKind.InProcess, 0, (ushort)endpoint, 0, 0);

    public static T6NetAddress Udp(IPAddress address, int port)
    {
        Span<byte> bytes = stackalloc byte[16];
        bytes.Clear();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            address.TryWriteBytes(bytes[12..], out _);
            bytes[10] = 0xFF;
            bytes[11] = 0xFF;
        }
        else
        {
            address.TryWriteBytes(bytes, out _);
        }
        return new T6NetAddress(T6NetAddressKind.Udp, 0, (ushort)port, BinaryPrimitives.ReadUInt64BigEndian(bytes), BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]));
    }

    public static T6NetAddress Platform(ReadOnlySpan<byte> id64, byte purpose) => new(purpose, id64);

    /// <summary>Platform addresses: the 64 opaque bytes (<see cref="T6PlatformAddress"/> decodes them); false for another kind.</summary>
    public bool TryCopyPlatformId(Span<byte> destination64)
    {
        if (Kind != T6NetAddressKind.Platform || destination64.Length < 64)
            return false;
        BinaryPrimitives.WriteUInt64LittleEndian(destination64, p0);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[8..], p1);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[16..], p2);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[24..], p3);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[32..], p4);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[40..], p5);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[48..], p6);
        BinaryPrimitives.WriteUInt64LittleEndian(destination64[56..], p7);
        return true;
    }

    /// <summary>The address in a received SocketAddress (IPv4 or IPv6; offsets as sockaddr_in / sockaddr_in6).</summary>
    internal static T6NetAddress FromSocketAddress(SocketAddress sa)
    {
        Span<byte> b = sa.Buffer.Span;
        ushort port = (ushort)((b[2] << 8) | b[3]);
        Span<byte> bytes = stackalloc byte[16];
        bytes.Clear();
        if (sa.Family == AddressFamily.InterNetwork)
        {
            b.Slice(4, 4).CopyTo(bytes[12..]);
            bytes[10] = 0xFF;
            bytes[11] = 0xFF;
        }
        else
        {
            b.Slice(8, 16).CopyTo(bytes);
        }
        return new T6NetAddress(T6NetAddressKind.Udp, 0, port, BinaryPrimitives.ReadUInt64BigEndian(bytes), BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]));
    }

    /// <summary>True when the address is an IPv4 (mapped) address.</summary>
    public bool IsIPv4 => Kind == T6NetAddressKind.Udp && hi == 0 && (lo >> 32) == 0xFFFF;

    /// <summary>Fill <paramref name="sa"/> (a SocketAddress of the socket's family) with this address; false when the family cannot reach it.</summary>
    internal bool WriteSocketAddress(SocketAddress sa, bool socketIsV6)
    {
        if (Kind != T6NetAddressKind.Udp)
            return false;
        Span<byte> b = sa.Buffer.Span;
        b[2] = (byte)(Port >> 8);
        b[3] = (byte)Port;
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, hi);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], lo);
        if (!socketIsV6)
        {
            if (!IsIPv4)
                return false;
            bytes[12..].CopyTo(b[4..]);
            return true;
        }
        b[4] = b[5] = b[6] = b[7] = 0;
        bytes.CopyTo(b[8..]);
        b[24] = b[25] = b[26] = b[27] = 0;
        return true;
    }

    /// <summary>Allocates; for logging and test set-up only.</summary>
    public IPEndPoint ToIPEndPoint()
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, hi);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], lo);
        return new IPEndPoint(IsIPv4 ? new IPAddress(bytes[12..]) : new IPAddress(bytes), Port);
    }

    public bool Equals(T6NetAddress o) =>
        Kind == o.Kind && Purpose == o.Purpose && Port == o.Port && hi == o.hi && lo == o.lo
        && p0 == o.p0 && p1 == o.p1 && p2 == o.p2 && p3 == o.p3 && p4 == o.p4 && p5 == o.p5 && p6 == o.p6 && p7 == o.p7;

    public override bool Equals(object? obj) => obj is T6NetAddress a && Equals(a);
    public override int GetHashCode() => HashCode.Combine((int)Kind, Purpose, Port, hi, lo, p0, p1, p7);
    public static bool operator ==(in T6NetAddress a, in T6NetAddress b) => a.Equals(b);
    public static bool operator !=(in T6NetAddress a, in T6NetAddress b) => !a.Equals(b);

    public override string ToString() => Kind switch
    {
        T6NetAddressKind.InProcess => "inproc:" + Port,
        T6NetAddressKind.Udp => ToIPEndPoint().ToString(),
        T6NetAddressKind.Platform => "platform:" + p0.ToString("x16") + "/" + Purpose,
        _ => "none",
    };
}

/// <summary>NET_GetLoopPacket 00678390 / PacketRouter::SendLoopback: two endpoints, each with a preallocated ring of datagram slots (no allocation per datagram).</summary>
internal sealed class T6InProcessDatagramPair
{
    public readonly Endpoint A, B;

    public T6InProcessDatagramPair(int capacity = 512, int maxDatagram = 2048)
    {
        A = new Endpoint(0, capacity, maxDatagram);
        B = new Endpoint(1, capacity, maxDatagram);
        A.Peer = B;
        B.Peer = A;
    }

    public sealed class Endpoint : IT6Datagram
    {
        readonly byte[] store;
        readonly int[] lengths;
        readonly int capacity, maxDatagram;
        int head, count;
        internal Endpoint? Peer;
        public T6NetAddress LocalAddress { get; }
        /// <summary>Datagrams refused because the peer's ring was full or the datagram too large.</summary>
        public int Refused;

        internal Endpoint(int id, int capacity, int maxDatagram)
        {
            LocalAddress = T6NetAddress.InProcess(id);
            this.capacity = capacity;
            this.maxDatagram = maxDatagram;
            store = new byte[capacity * maxDatagram];
            lengths = new int[capacity];
        }

        public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
        {
            Endpoint? peer = Peer;
            if (peer == null || to.Kind != T6NetAddressKind.InProcess || to.Port != peer.LocalAddress.Port)
                return false;
            if (data.Length > maxDatagram || !peer.Push(data))
            {
                ++Refused;
                return false;
            }
            return true;
        }

        bool Push(ReadOnlySpan<byte> data)
        {
            lock (lengths)
            {
                if (count == capacity)
                    return false;
                int slot = (head + count) % capacity;
                data.CopyTo(store.AsSpan(slot * maxDatagram, maxDatagram));
                lengths[slot] = data.Length;
                ++count;
                return true;
            }
        }

        public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
        {
            lock (lengths)
            {
                while (count > 0)
                {
                    int slot = head;
                    head = (head + 1) % capacity;
                    --count;
                    int n = lengths[slot];
                    if (n > buffer.Length)
                        continue; // larger than the receive buffer: discarded
                    store.AsSpan(slot * maxDatagram, n).CopyTo(buffer);
                    length = n;
                    from = Peer!.LocalAddress;
                    return true;
                }
            }
            length = 0;
            from = default;
            return false;
        }
    }
}

/// <summary>A non-blocking UDP socket (Sys_SendPacket / NET_GetPacket's socket half). Bound to loopback or any; port 0 asks the OS.</summary>
internal sealed class T6UdpDatagram : IT6Datagram, IDisposable
{
    readonly Socket socket;
    readonly bool v6;
    readonly SocketAddress sendAddress, receiveAddress;
    public T6NetAddress LocalAddress { get; }
    /// <summary>Datagrams that did not fit the receive buffer.</summary>
    public int Truncated;

    T6UdpDatagram(IPAddress bind, int port)
    {
        v6 = bind.AddressFamily == AddressFamily.InterNetworkV6;
        socket = new Socket(bind.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (v6)
                socket.DualMode = true;
            try { socket.ReceiveBufferSize = 1 << 20; socket.SendBufferSize = 1 << 20; } catch (SocketException) { }
            if (OperatingSystem.IsWindows())
            {
                // SIO_UDP_CONNRESET: an ICMP port-unreachable must not turn into a receive error.
                try { socket.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { }
            }
            socket.Bind(new IPEndPoint(bind, port));
            socket.Blocking = false;
            var local = (IPEndPoint)socket.LocalEndPoint!;
            LocalAddress = T6NetAddress.Udp(local.Address, local.Port);
            sendAddress = new SocketAddress(bind.AddressFamily);
            receiveAddress = new SocketAddress(bind.AddressFamily);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static T6UdpDatagram BindLoopback(int port = 0, bool ipv6 = false) => new(ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, port);
    public static T6UdpDatagram BindAny(int port = 0, bool ipv6 = false) => new(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, port);

    public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
    {
        if (to.Kind != T6NetAddressKind.Udp || !to.WriteSocketAddress(sendAddress, v6))
            return false;
        try
        {
            return socket.SendTo(data, SocketFlags.None, sendAddress) == data.Length;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
    {
        for (int attempt = 0; attempt < 8; ++attempt)
        {
            try
            {
                if (!socket.Poll(0, SelectMode.SelectRead))
                    break;
                length = socket.ReceiveFrom(buffer, SocketFlags.None, receiveAddress);
                from = T6NetAddress.FromSocketAddress(receiveAddress);
                return true;
            }
            catch (SocketException e)
            {
                if (e.SocketErrorCode == SocketError.MessageSize)
                    ++Truncated;
                else if (e.SocketErrorCode != SocketError.ConnectionReset)
                    break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
        length = 0;
        from = default;
        return false;
    }

    public void Dispose() => socket.Dispose();
}

/// <summary>Developer-conditions of one network path.</summary>
internal sealed class T6NetConditions
{
    public double LossPercent, LagMs, JitterMs, DuplicatePercent, ReorderPercent;
    /// <summary>Extra delay of a reordered datagram, so the ones sent after it overtake it.</summary>
    public double ReorderExtraMs = 40;
}

/// <summary>
/// Decorator that conditions what is SENT through <c>inner</c>: loss, lag, jitter, duplication, reordering. Seeded (System.Random) and
/// driven by an injectable millisecond clock, so a run is reproducible: every datagram draws the same five random numbers whatever the
/// conditions are. Delayed datagrams wait in a preallocated pool and are released by Send / TryReceive (no timer thread, no allocation).
/// </summary>
internal sealed class T6ConditionedDatagram : IT6Datagram
{
    readonly IT6Datagram inner;
    readonly Random rng;
    readonly Func<long> nowMs;
    readonly int slots, maxDatagram;
    readonly byte[] store;
    readonly int[] lengths;
    readonly long[] release;
    readonly long[] order;
    readonly T6NetAddress[] destination;
    readonly bool[] used;
    long nextOrder;

    public T6NetConditions Conditions { get; }
    public int Sent, Lost, Duplicated, Delayed, PoolFull, Released;
    /// <summary>Hash of every decision taken (same seed + same inputs + same clock = same value).</summary>
    public ulong Trace = 14695981039346656037UL;

    public T6ConditionedDatagram(IT6Datagram inner, int seed, T6NetConditions conditions, Func<long>? nowMs = null, int slots = 256, int maxDatagram = 2048)
    {
        this.inner = inner;
        rng = new Random(seed);
        Conditions = conditions;
        this.nowMs = nowMs ?? DefaultClock;
        this.slots = slots;
        this.maxDatagram = maxDatagram;
        store = new byte[slots * maxDatagram];
        lengths = new int[slots];
        release = new long[slots];
        order = new long[slots];
        destination = new T6NetAddress[slots];
        used = new bool[slots];
    }

    static long DefaultClock() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    void Mix(long value) => Trace = (Trace ^ (ulong)value) * 1099511628211UL;

    /// <summary>Datagrams still held back.</summary>
    public int Pending
    {
        get
        {
            int n = 0;
            for (int i = 0; i < slots; ++i)
                if (used[i])
                    ++n;
            return n;
        }
    }

    public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
    {
        // The same five draws for every datagram.
        double rLoss = rng.NextDouble() * 100, rDup = rng.NextDouble() * 100, rReorder = rng.NextDouble() * 100;
        double rJitter1 = rng.NextDouble(), rJitter2 = rng.NextDouble();
        Pump();
        if (data.Length > maxDatagram)
            return false;
        ++Sent;
        T6NetConditions c = Conditions;
        if (rLoss < c.LossPercent)
        {
            ++Lost;
            Mix(1);
            return true;
        }
        long delay = (long)(c.LagMs + c.JitterMs * rJitter1);
        if (rReorder < c.ReorderPercent)
            delay += (long)c.ReorderExtraMs;
        Mix(2 + delay * 8);
        Enqueue(to, data, delay);
        if (rDup < c.DuplicatePercent)
        {
            ++Duplicated;
            long delay2 = (long)(c.LagMs + c.JitterMs * rJitter2);
            Mix(3 + delay2 * 8);
            Enqueue(to, data, delay2);
        }
        Pump();
        return true;
    }

    void Enqueue(in T6NetAddress to, ReadOnlySpan<byte> data, long delay)
    {
        if (delay <= 0 && Pending == 0)
        {
            ++Released;
            inner.Send(to, data);
            return;
        }
        for (int i = 0; i < slots; ++i)
        {
            if (used[i])
                continue;
            used[i] = true;
            data.CopyTo(store.AsSpan(i * maxDatagram, maxDatagram));
            lengths[i] = data.Length;
            release[i] = nowMs() + delay;
            order[i] = nextOrder++;
            destination[i] = to;
            ++Delayed;
            return;
        }
        ++PoolFull;
    }

    /// <summary>Hand every datagram whose time has come to the inner transport, earliest first.</summary>
    public void Pump()
    {
        long now = nowMs();
        for (;;)
        {
            int best = -1;
            for (int i = 0; i < slots; ++i)
            {
                if (!used[i] || release[i] > now)
                    continue;
                if (best < 0 || release[i] < release[best] || (release[i] == release[best] && order[i] < order[best]))
                    best = i;
            }
            if (best < 0)
                return;
            used[best] = false;
            ++Released;
            inner.Send(destination[best], store.AsSpan(best * maxDatagram, lengths[best]));
        }
    }

    public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
    {
        Pump();
        return inner.TryReceive(buffer, out length, out from);
    }

    public int MaxPayloadFor(in T6NetAddress to) => inner.MaxPayloadFor(to);
    public int MaxPayload => inner.MaxPayload;
}
