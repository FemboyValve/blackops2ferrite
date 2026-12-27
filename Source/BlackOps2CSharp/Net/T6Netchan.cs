using System.Buffers.Binary;
using System.Text;

namespace T6.Game;

// ============================================================================
// The retail netchan as the recomp reconstructs it [recomp] (net_chan.obj, sv_net_chan_mp.obj). Source of the logic:
// Engine/src/Network/NetChannel.cpp + PacketRouter.cpp (recovered), function labels of the recomp's banners:
//   Netchan_Setup 00677680, Netchan_TransmitFragment 00677730, Netchan_TransmitNextFragment 006778b0, Netchan_Transmit 006779e0,
//   Netchan_Process 00677b90, NET_OutOfBandPrint 00678530, NET_OutOfBandData 006785e0, NET_SendPacket 00678480,
//   SV_Netchan_Transmit 00697940, SV_Netchan_TransmitNextFragment 006978d0.
//
// Wire format (PC: Swap_Init 00706ad0 takes the no-swap branch, so _BigLong / _LittleLong are identity: every field is little endian):
//   unfragmented: int sequence | (short qport, client -> server only) | payload
//   fragment:     int sequence | 0x80000000 (fragment) | 0x40000000 (reliable) | (short qport) | byte index | byte lastIndex |
//                 short fragmentSize | short length | length payload bytes
//   fragment ack: int sequence | 0xA0000000 | (short qport) | byte index | byte lastIndex | short fragmentSize | short length | 4 x uint ack bits
//   connectionless: 0xFFFFFFFF then text / bytes.
// The qport is written when the channel's netsrc is below NS_SERVER (a client channel) and read when it is NS_SERVER.
//
// Huffman: retail does NOT compress inside the netchan. SV_SendMessageToClient 00698340 copies the first 4 bytes of the message
// uncompressed, MSG_WriteBitsCompress-es the rest, and hands that buffer to SV_Netchan_Transmit; the receiver reassembles and
// CL_ParseServerMessage / SV_ExecuteClientMessage decompress. PackMessage / UnpackMessage below are that step (they reuse
// T6MsgHuffman, the routine T6SnapshotWire.Roundtrip uses).
//
// NOT RETAIL (apply to the whole file):
//  * FragmentSize is 1232 (NetChannel.cpp FragmentSize, packet buffer 1264, and the 0x4d0 msg_t maxsize seen in the callers); it is
//    the single source: T6SnapshotWire.FragmentSize (statistics) references it.
//  * The fragment size is per channel (FragmentBytes): min(1232, transport.MaxPayloadFor(remote) - 12). A transport with a smaller datagram limit (the
//    platform connections, 1200 bytes) gets smaller fragments; the receiver accepts any echoed size in [MinFragmentBytes, 1232] and places the data by it.
//  * The transport is an IT6Datagram instead of the global socket / loopback queues; netadr_t.type NA_BOT / NA_BAD is Kind None.
//  * No Com_Error: a message over 0x10000 bytes (retail ERR_DROP "Netchan_Transmit: length = %i") makes Transmit return false and
//    count it. Netchan_Process never throws: every field it reads is bounds checked (retail trusts index, lastIndex, length and the
//    echoed fragmentSize and copies out of bounds); a malformed packet returns false and increments Malformed. Retail only warns on
//    a fragment size other than 1232 and then uses the packet's value to place the data; the port rejects it.
//  * A fragment of an older sequence than the one being reassembled is dropped (retail would copy it into the newer message).
//  * Dropped counts the sequence gap at each accepted packet (the recovered edition keeps the field but never writes it; Q3 sets
//    dropped = sequence - (incomingSequence + 1)).
//  * TransmitNextFragment returns false when nothing is queued (retail would spin once the transmission finished).
//  * The profiling hooks (NetProf_*, net_iProfilingOn) are not ported.
//  * Shared state kept from retail on purpose: fragmentLength and fragment_ack serve both the sending and the receiving direction of
//    one channel, so a channel must not send a fragmented message and reassemble one at the same time (the server's snapshot channel
//    and the client's uplink never do).
// ============================================================================

internal enum T6NetSrc
{
    Client1 = 0, Client2 = 1, Client3 = 2, Client4 = 3,
    /// <summary>NS_SERVER: the channel that talks to a client.</summary>
    Server = 4,
    Packet = 5,
}

/// <summary>msg_t as Netchan_Process sees it: the datagram in, the message out (a reassembled one is rewritten as [sequence][payload]).</summary>
internal sealed class T6NetMessage
{
    public byte[] Data;
    public int CurSize, ReadCount;
    public bool Overflowed;

    public T6NetMessage(int capacity) => Data = new byte[capacity];

    public int MaxSize => Data.Length;

    /// <summary>What follows the header Netchan_Process consumed.</summary>
    public ReadOnlySpan<byte> Payload => ReadCount <= CurSize ? Data.AsSpan(ReadCount, CurSize - ReadCount) : default;

    public int ReadByte()
    {
        if (ReadCount + 1 > CurSize) { Overflowed = true; return -1; }
        return Data[ReadCount++];
    }

    public int ReadShort()
    {
        if (ReadCount + 2 > CurSize) { Overflowed = true; return -1; }
        int v = BinaryPrimitives.ReadInt16LittleEndian(Data.AsSpan(ReadCount));
        ReadCount += 2;
        return v;
    }

    public int ReadLong()
    {
        if (ReadCount + 4 > CurSize) { Overflowed = true; return -1; }
        int v = BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(ReadCount));
        ReadCount += 4;
        return v;
    }
}

/// <summary>netchan_t plus the functions on it.</summary>
internal sealed class T6Netchan
{
    /// <summary>FRAGMENT_SIZE.</summary>
    public const int FragmentSize = 1232;
    /// <summary>NOT RETAIL: the bytes a fragment datagram carries besides its data ([sequence 4][qport 2][index][lastIndex][fragmentSize 2][length 2]); the netchan
    /// takes <see cref="FragmentBytes"/> = min(1232, transport.MaxPayloadFor(remote) - this) so a transport with a smaller datagram limit still carries every packet.</summary>
    public const int FragmentHeaderBytes = 12;
    /// <summary>NOT RETAIL: the smallest fragment size a channel uses or accepts.</summary>
    public const int MinFragmentBytes = 128;
    /// <summary>The packet buffers of Netchan_Transmit / Netchan_TransmitFragment.</summary>
    public const int PacketSize = 1264;
    /// <summary>Netchan_Transmit: "length = %i" above this is ERR_DROP.</summary>
    public const int MaxTransmit = 0x10000;
    /// <summary>fragment_send_count[128].</summary>
    public const int MaxFragments = 128;

    const uint FragmentBit = 0x80000000u, ReliableBit = 0x40000000u, AckBit = 0x20000000u, SequenceMask = 0x1fffffffu;

    // netchan_t members
    public int OutgoingSequence, Dropped, IncomingSequence, QPort, FragmentSequence, FragmentLength, UnsentFragmentStart, UnsentLength, LowestSendCount;
    public T6NetSrc Sock;
    public T6NetAddress Remote;
    /// <summary>NOT RETAIL: the fragment size of THIS channel's sends (<= <see cref="FragmentSize"/>), set by Setup from the transport's MaxPayloadFor(remote). 1232 on UDP.</summary>
    public int FragmentBytes = FragmentSize;
    /// <summary>unsentFragments (the message is still being sent in pieces).</summary>
    public bool UnsentFragments;
    /// <summary>reliable_fragments.</summary>
    public bool ReliableFragments;
    byte[] unsentBuffer = [];
    byte[] fragmentBuffer = [];
    readonly byte[] fragmentSendCount = new byte[MaxFragments];
    readonly uint[] fragmentAck = new uint[4];

    // port bookkeeping
    IT6Datagram transport = null!;
    readonly byte[] packet = new byte[PacketSize];
    /// <summary>Sum of the sequence gaps (lost or reordered-past packets).</summary>
    public long TotalDropped;
    /// <summary>Packets Process refused as malformed / stale / duplicated, and messages Transmit refused.</summary>
    public int Malformed, Stale, Rejected;
    /// <summary>Exceptions caught inside Process (must stay 0: a bounds check was missed).</summary>
    public int InternalFaults;
    public int PacketsSent, FragmentsSent, AcksSent;

    /// <summary>Netchan_Setup 00677680 (+ the channel is zeroed first, as retail memsets it). outgoing / incoming are the caller's
    /// buffers (retail: clientConnection_t.netchanOutgoingBuffer 2048 / netchanIncomingBuffer 65536; the server's per-client ones).</summary>
    public void Setup(T6NetSrc sock, IT6Datagram transport, in T6NetAddress remote, int qport, byte[] outgoing, byte[] incoming)
    {
        this.transport = transport;
        Remote = remote;
        Sock = sock;
        FragmentBytes = transport is null ? FragmentSize : Math.Clamp(transport.MaxPayloadFor(remote) - FragmentHeaderBytes, MinFragmentBytes, FragmentSize);
        QPort = qport;
        unsentBuffer = outgoing;
        fragmentBuffer = incoming;
        IncomingSequence = 0;
        OutgoingSequence = 1;
        Dropped = FragmentSequence = FragmentLength = UnsentFragmentStart = UnsentLength = LowestSendCount = 0;
        UnsentFragments = ReliableFragments = false;
        Array.Clear(fragmentSendCount);
        ClearAcknowledgements();
        TotalDropped = 0;
        Malformed = Stale = Rejected = InternalFaults = PacketsSent = FragmentsSent = AcksSent = 0;
    }

    public void Setup(T6NetSrc sock, IT6Datagram transport, in T6NetAddress remote, int qport) =>
        Setup(sock, transport, remote, qport, new byte[MaxTransmit], new byte[MaxTransmit]);

    void ClearAcknowledgements()
    {
        for (int w = 0; w < 4; ++w)
            fragmentAck[w] = 0;
    }

    void FinishTransmission()
    {
        ++OutgoingSequence;
        UnsentFragments = false;
        ReliableFragments = false;
    }

    bool HasQPort => (int)Sock < (int)T6NetSrc.Server;

    /// <summary>
    /// Netchan_Transmit 006779e0 (SV_Netchan_Transmit 00697940 wraps it). A message of FragmentSize or more is copied into the
    /// outgoing buffer and sent a fragment per Netchan_TransmitNextFragment call; a smaller one goes out at once as
    /// [sequence][qport][data]. Returns the datagram send result (true for a fragmented message that was queued).
    /// </summary>
    public bool Transmit(ReadOnlySpan<byte> data, bool reliable)
    {
        if (data.Length > MaxTransmit)
        {
            ++Rejected; // NOT RETAIL: retail Com_Error(ERR_DROP)
            return false;
        }
        UnsentFragmentStart = 0;
        if (Remote.Kind == T6NetAddressKind.None)
        {
            ++OutgoingSequence; // NA_BOT
            return true;
        }
        if (data.Length >= FragmentBytes)
        {
            if (data.Length > unsentBuffer.Length || (data.Length + FragmentBytes - 1) / FragmentBytes > MaxFragments)
            {
                ++Rejected; // NOT RETAIL: retail copies past its buffer
                return false;
            }
            UnsentFragments = true;
            UnsentLength = data.Length;
            ReliableFragments = reliable;
            LowestSendCount = 0;
            FragmentLength = 0;
            ClearAcknowledgements();
            Array.Clear(fragmentSendCount);
            data.CopyTo(unsentBuffer);
            TransmitNextFragment();
            return true;
        }
        int n = 0;
        BinaryPrimitives.WriteInt32LittleEndian(packet, OutgoingSequence);
        n = 4;
        ++OutgoingSequence;
        if (HasQPort)
        {
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)QPort);
            n += 2;
        }
        data.CopyTo(packet.AsSpan(n));
        n += data.Length;
        ++PacketsSent;
        return transport.Send(Remote, packet.AsSpan(0, n));
    }

    /// <summary>Netchan_TransmitFragment 00677730: one fragment datagram [sequence | flags][qport][index][lastIndex][fragmentSize][length][data].</summary>
    bool TransmitFragment(int length, int index, int lastIndex)
    {
        int n = 0;
        uint seq = (uint)OutgoingSequence | (ReliableFragments ? FragmentBit | ReliableBit : FragmentBit);
        BinaryPrimitives.WriteUInt32LittleEndian(packet, seq);
        n = 4;
        if (HasQPort)
        {
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)QPort);
            n += 2;
        }
        packet[n++] = (byte)index;
        packet[n++] = (byte)lastIndex;
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)FragmentBytes);
        n += 2;
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)length);
        n += 2;
        unsentBuffer.AsSpan(index * FragmentBytes, length).CopyTo(packet.AsSpan(n));
        n += length;
        ++FragmentsSent;
        return transport.Send(Remote, packet.AsSpan(0, n));
    }

    bool AllFragmentsAcknowledged(int count)
    {
        bool all = true;
        for (int i = 0; i < count; ++i)
            all &= (fragmentAck[i >> 5] & (1u << (i & 31))) != 0;
        return all;
    }

    /// <summary>
    /// Netchan_TransmitNextFragment 006778b0 (SV_Netchan_TransmitNextFragment 006978d0 wraps it; SV_SendMessageToClient calls it
    /// right after a flushing Transmit and the server frame calls it for every client with unsentFragments). Sends the next
    /// fragment that is not acknowledged and was sent no more often than lowest_send_count; an unreliable message finishes with its
    /// last fragment, a reliable one when every fragment is acknowledged.
    /// </summary>
    public bool TransmitNextFragment()
    {
        if (!UnsentFragments)
            return false; // NOT RETAIL
        int length = UnsentLength;
        int fragmentCount = (length + FragmentBytes - 1) / FragmentBytes;
        if (AllFragmentsAcknowledged(fragmentCount))
        {
            FinishTransmission();
            return true;
        }
        for (int pass = 0; pass < 4 * MaxFragments; ++pass) // retail: for (;;)
        {
            for (int index = 0, offset = 0; index < MaxFragments; ++index, offset += FragmentBytes)
            {
                if (offset < length && fragmentSendCount[index] <= LowestSendCount && (fragmentAck[index >> 5] & (1u << (index & 31))) == 0)
                {
                    ++fragmentSendCount[index];
                    int fragmentLength = UnsentLength < offset + FragmentBytes ? UnsentLength - offset : FragmentBytes;
                    bool sent = TransmitFragment(fragmentLength, index, fragmentCount - 1);
                    if (!ReliableFragments && offset + fragmentLength == UnsentLength)
                        FinishTransmission();
                    return sent;
                }
                if (ReliableFragments && offset >= length)
                {
                    ++LowestSendCount;
                    return true;
                }
            }
            if (!ReliableFragments)
                break;
        }
        return false;
    }

    /// <summary>The acknowledgement Netchan_Process builds inline (no symbol): [seq | 0xA0000000][qport][index][lastIndex][fragmentSize][length][4 ack words].</summary>
    void SendAcknowledgement(int index, int lastIndex, int fragmentSize, int length, bool completedDuplicate)
    {
        int n = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(packet, (uint)FragmentSequence | FragmentBit | AckBit);
        n = 4;
        if (HasQPort)
        {
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)QPort);
            n += 2;
        }
        packet[n++] = (byte)index;
        packet[n++] = (byte)lastIndex;
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)fragmentSize);
        n += 2;
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(n), (short)length);
        n += 2;
        for (int w = 0; w < 4; ++w)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(n), completedDuplicate ? 0xffffffffu : fragmentAck[w]);
            n += 4;
        }
        ++AcksSent;
        transport.Send(Remote, packet.AsSpan(0, n));
    }

    /// <summary>
    /// Netchan_Process 00677b90. <paramref name="msg"/> holds the datagram (Data, CurSize). Returns true when a complete message is
    /// available: msg.Payload is then the message (for a reassembled one msg.Data is rewritten as [sequence][payload], ReadCount 4).
    /// False for an acknowledgement, a partial fragment, a stale / duplicate / malformed packet. Never throws.
    /// </summary>
    public bool Process(T6NetMessage msg)
    {
        try
        {
            return ProcessCore(msg);
        }
        catch (Exception)
        {
            ++InternalFaults;
            ++Malformed;
            return false;
        }
    }

    bool Bad()
    {
        ++Malformed;
        return false;
    }

    bool ProcessCore(T6NetMessage msg)
    {
        msg.Overflowed = false;
        msg.ReadCount = 0;
        uint sequence = (uint)msg.ReadLong();
        if (Sock == T6NetSrc.Server)
            msg.ReadShort(); // the qport (the caller dispatched on it: PeekQPort)
        if (msg.Overflowed)
            return Bad();
        bool reliable = false;
        bool fragmented = (int)sequence < 0;
        if (fragmented)
        {
            reliable = (sequence & ReliableBit) != 0;
            if ((sequence & AckBit) != 0)
            {
                msg.ReadByte();
                msg.ReadByte();
                int ackFragmentSize = msg.ReadShort();
                msg.ReadShort();
                Span<uint> acks = stackalloc uint[4];
                for (int w = 0; w < 4; ++w)
                    acks[w] = (uint)msg.ReadLong();
                if (msg.Overflowed)
                    return Bad();
                _ = ackFragmentSize; // retail warns when it is not FragmentSize and goes on
                if ((sequence & SequenceMask) == (uint)OutgoingSequence)
                    for (int w = 0; w < 4; ++w)
                        fragmentAck[w] |= acks[w];
                return false;
            }
            sequence &= SequenceMask;
        }
        bool completedDuplicate = false;
        if ((int)sequence <= IncomingSequence)
        {
            if ((int)sequence != IncomingSequence || !reliable)
            {
                ++Stale;
                return false;
            }
            completedDuplicate = true;
        }
        if (fragmented)
        {
            int index = msg.ReadByte();
            int lastIndex = msg.ReadByte();
            int fragmentSize = msg.ReadShort();
            int length = msg.ReadShort();
            if (msg.Overflowed)
                return Bad();
            // NOT RETAIL bounds: retail trusts all of these.
            if (index < 0 || index >= MaxFragments || lastIndex < index || lastIndex >= MaxFragments || fragmentSize < MinFragmentBytes || fragmentSize > FragmentSize
                || length < 0 || length > fragmentSize || msg.ReadCount + length > msg.CurSize
                || index * fragmentSize + length > fragmentBuffer.Length)
                return Bad();
            if (!completedDuplicate && (int)sequence < FragmentSequence)
            {
                ++Stale; // NOT RETAIL: older than the message being reassembled
                return false;
            }
            if (FragmentSequence < (int)sequence)
            {
                FragmentSequence = (int)sequence;
                FragmentLength = 0;
                ClearAcknowledgements();
            }
            int offset = fragmentSize * index;
            uint bit = 1u << (index & 31);
            bool alreadyReceived = (fragmentAck[index >> 5] & bit) != 0;
            if (!completedDuplicate)
                fragmentAck[index >> 5] |= bit;
            if (reliable)
            {
                SendAcknowledgement(index, lastIndex, fragmentSize, length, completedDuplicate);
                if (completedDuplicate)
                    return false;
            }
            if (!alreadyReceived)
            {
                FragmentLength += length;
                msg.Data.AsSpan(msg.ReadCount, length).CopyTo(fragmentBuffer.AsSpan(offset));
            }
            for (int f = 0; f <= lastIndex; ++f)
                if ((fragmentAck[f >> 5] & (1u << (f & 31))) == 0)
                    return false;
            // retail compares the payload length alone with maxsize; the 4 sequence bytes need room too
            if (msg.MaxSize < FragmentLength + 4)
                return false;
            BinaryPrimitives.WriteInt32LittleEndian(msg.Data, (int)sequence);
            fragmentBuffer.AsSpan(0, FragmentLength).CopyTo(msg.Data.AsSpan(4));
            msg.CurSize = FragmentLength + 4;
            FragmentLength = 0;
            ClearAcknowledgements();
            msg.Overflowed = false;
            msg.ReadCount = 4;
        }
        int gap = (int)sequence - (IncomingSequence + 1);
        Dropped = gap;
        if (gap > 0)
            TotalDropped += gap;
        IncomingSequence = (int)sequence;
        return true;
    }

    /// <summary>The qport of a client -> server datagram (SV_PacketEvent matches the client by address and this); false when too short or connectionless.</summary>
    public static bool PeekQPort(ReadOnlySpan<byte> datagram, out int qport)
    {
        qport = 0;
        if (datagram.Length < 6 || T6NetOob.IsConnectionless(datagram))
            return false;
        qport = BinaryPrimitives.ReadUInt16LittleEndian(datagram[4..]);
        return true;
    }

    // ------------------------------------------------------------------ Huffman step (SV_SendMessageToClient 00698340 / CL_ParseServerMessage 004e8000)

    /// <summary>The buffer SV_SendMessageToClient hands to SV_Netchan_Transmit: the first 4 bytes of <paramref name="raw"/> as they are,
    /// the rest MSG_WriteBitsCompress-ed. <paramref name="wire"/> needs raw.Length + 5 bytes. Returns the length.</summary>
    public static int PackMessage(ReadOnlySpan<byte> raw, Span<byte> wire)
    {
        if (raw.Length < 4)
            return 0;
        raw[..4].CopyTo(wire);
        return 4 + T6MsgHuffman.Compress(raw[4..], wire[4..]);
    }

    /// <summary>MSG_ReadBitsCompress over what a received message carries (<c>msg.Payload</c>): the first 4 bytes as they are, the rest
    /// expanded into <paramref name="raw"/>. Returns the length, or -1 when the data is not a valid compressed message.</summary>
    public static int UnpackMessage(ReadOnlySpan<byte> payload, Span<byte> raw)
    {
        if (payload.Length < 4 || raw.Length < 4)
            return -1;
        payload[..4].CopyTo(raw);
        int n = T6MsgHuffman.Decompress(payload[4..], raw[4..]);
        return n < 0 ? -1 : 4 + n;
    }
}

/// <summary>NET_OutOfBandPrint 00678530 / NET_OutOfBandData 006785e0 (PacketRouter::SendPrint / SendData): connectionless packets start with 0xFFFFFFFF.</summary>
internal static class T6NetOob
{
    /// <summary>PacketRouter::SendPrint refuses a text of 0xfffc bytes or more ("OOB Packet is %i bytes - too large").</summary>
    public const int MaxText = 0xfffc;

    [ThreadStatic] static byte[]? scratch;

    static byte[] Scratch => scratch ??= new byte[MaxText + 8];

    /// <summary>The datagram starts with the connectionless marker (CL_PacketEvent / SV_PacketEvent test the first int for -1).</summary>
    public static bool IsConnectionless(ReadOnlySpan<byte> datagram) =>
        datagram.Length >= 4 && datagram[0] == 0xff && datagram[1] == 0xff && datagram[2] == 0xff && datagram[3] == 0xff;

    /// <summary>The bytes after the marker.</summary>
    public static bool TryGetPayload(ReadOnlySpan<byte> datagram, out ReadOnlySpan<byte> payload)
    {
        if (!IsConnectionless(datagram))
        {
            payload = default;
            return false;
        }
        payload = datagram[4..];
        return true;
    }

    /// <summary>NET_OutOfBandPrint: marker + the text bytes (Latin-1; the terminating NUL is not sent: retail's length is the strlen of the copy).</summary>
    public static bool Print(IT6Datagram transport, in T6NetAddress to, string text)
    {
        if (to.Kind == T6NetAddressKind.None || text.Length + 1 > MaxText)
            return false;
        byte[] b = Scratch;
        b.AsSpan(0, 4).Fill(0xff);
        int n = Encoding.Latin1.GetBytes(text, b.AsSpan(4));
        int len = 0;
        while (len < n && b[4 + len] != 0) // retail: while (buf[len]) ++len
            ++len;
        return transport.Send(to, b.AsSpan(0, 4 + len));
    }

    /// <summary>NET_OutOfBandData: marker + the bytes.</summary>
    public static bool Data(IT6Datagram transport, in T6NetAddress to, ReadOnlySpan<byte> data)
    {
        if (to.Kind == T6NetAddressKind.None || data.Length + 4 > MaxText + 4) // NOT RETAIL: retail does not bound the length
            return false;
        byte[] b = Scratch;
        b.AsSpan(0, 4).Fill(0xff);
        data.CopyTo(b.AsSpan(4));
        return transport.Send(to, b.AsSpan(0, 4 + data.Length));
    }

    /// <summary>The text of a connectionless packet up to its first NUL (allocates; the handshake only).</summary>
    public static string ReadText(ReadOnlySpan<byte> payload)
    {
        int end = payload.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? payload : payload[..end]);
    }
}
