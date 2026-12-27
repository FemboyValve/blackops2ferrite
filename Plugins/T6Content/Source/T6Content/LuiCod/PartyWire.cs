using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O4a (Docs/T6OnlinePlan.md section 13): the wire pieces of the retail party packets: the message buffer (msg_t's byte / bit
// writes) and the PartyMember field table of Party_WriteMember / Party_ReadMember.
//
// Evidence tags: [t6mp-data] read from the data sections of the Steam t6mp.exe (table at 00c883d8);
// [R] the port's t6mp transcription; [recomp-unproven] only in the recomp (I:/github/BlackOps2 Engine/src), not re-read in the image.
//   * partyMemberFields (t6mp.exe 00c883d8, 44 x {bits, offset, size, name}): [t6mp-data] 44 records at t6mp.exe 00c883d8, identical to Fields below; the offsets are PartyMember offsets
//     (the same as the port's t6mp layout, Party.Globals.cs).
//   * Party_WriteMember 004f1fd0 / Party_ReadMember 004f2030: [recomp-unproven] the leading bit (0 = every field follows; 1 = a flag bit
//     precedes each field) and the per-field encodings (bits > 0 bit-packed, -1 byte, -2 short, -3 / -5 long, -4 int64, -6 / -7
//     string, 0 raw bytes).
// NOT RETAIL (Ferrite mode only; with T6RetailWire.Enabled the same class runs retail's msg_t, see T6PartyMsg's remarks and PartyRetailWire.cs): the byte order inside the bit stream. Retail's msg_t mixes a bit cursor with byte appends and a Huffman layer; the
// port's two ends are both this class, so the stream is: bits LSB first, every byte-sized item starts at the next byte boundary,
// shorts / longs / int64 little endian (retail's _BigLong / _BigShort header fields are written big endian: WriteBigLong).
// ============================================================================

/// <summary>
/// A message buffer: bit and byte writes, bit and byte reads (msg_t equivalent for the party packets). Two encodings share one API:
///   * Ferrite mode (T6RetailWire.Enabled false at construction; the default): the port's own stream, see the NOT RETAIL note above. Unchanged bytes.
///   * Retail mode (the gate on, or <c>retail: true</c>): retail's msg_t. The recomp's reconstruction (Engine/src/Network/MessageWriter.cpp, MessageBitReader.cpp,
///     MessageByteReader.cpp, MessageTextCodec.cpp; t6mp 00671e70 MSG_Init, 006720b0 MSG_WriteByte, 00672040.., 00673e30 MSG_WriteBits, 00673ea0 / 00673ed0 MSG_WriteBit0/1,
///     00671f00 MSG_ReadBit, 00673db0 MSG_ReadBits, 00672480 MSG_WriteString, 006728b0 MSG_ReadString, 00672c20 MSG_ReadData) is: a byte buffer with <c>cursize</c>, a separate
///     bit cursor <c>bit</c> and a read cursor <c>readcount</c>. Byte items (byte, short, long, int64, data, string) are appended at <c>cursize</c>; a bit write that
///     starts a new byte reserves it at <c>cursize</c> (cursize + 1) and sets <c>bit = that byte * 8</c>, so bytes written between two bit writes land AFTER the
///     reserved byte and the later bits continue IN it. The reader mirrors it (ReadBit takes the next byte at <c>readcount</c> when <c>bit &amp; 7 == 0</c>).
///     Swap_Init 00706ad0 installs the identity for _BigShort / _BigLong on PC, so every number is little endian: <see cref="WriteBigLong"/> etc. are the same bytes as
///     <see cref="WriteLong"/> in retail mode (the Ferrite mode keeps them big endian).
///     A read past the end sets Overflowed and returns -1 (byte, short, long, bit) / 0 (int64); MSG_ReadData fills 0xff; MSG_WriteBits refuses to start with less than 4
///     bytes of room. Differences kept: the buffer grows (retail's fixed 1024 / 0x4f0 / 0x1c20 buffers would overflow instead; the callers size them like retail).
///   Retail mode with a packet that starts with the connectionless marker FF FF FF FF skips it (CL_ConnectionlessPacket reads it before the command text).
/// </summary>
internal sealed class T6PartyMsg
{
    byte[] data_;
    int wbit_;
    int rbit_;

    // ---- retail mode state (msg_t) ----
    readonly bool retail_;
    int cursize_;
    int bit_;
    int readcount_;
    bool retailOverflowed_;

    public T6PartyMsg(int capacity = 2048) : this(capacity, T6RetailWire.Enabled) { }

    /// <summary>A write buffer; <paramref name="retail"/> selects retail's msg_t (see the class remarks).</summary>
    public T6PartyMsg(int capacity, bool retail)
    {
        retail_ = retail;
        data_ = new byte[Math.Max(16, capacity)];
    }

    /// <summary>A reader over a copy of <paramref name="bytes"/> (the mode of the gate at this moment).</summary>
    public static T6PartyMsg ForRead(ReadOnlySpan<byte> bytes) => ForRead(bytes, T6RetailWire.Enabled);

    public static T6PartyMsg ForRead(ReadOnlySpan<byte> bytes, bool retail)
    {
        var msg = new T6PartyMsg(bytes.Length, retail);
        bytes.CopyTo(msg.data_);
        if (retail)
        {
            // MSG_InitReadOnly 00671ec0: cursize = length; the cursors start at zero.
            msg.cursize_ = bytes.Length;
            if (T6PartyRetail.HasOobMarker(bytes))
                msg.readcount_ = 4;
        }
        else
        {
            msg.wbit_ = bytes.Length * 8;
        }
        return msg;
    }

    /// <summary>Clears msg->overflowed (retail mode only; used after the command text of a NUL-less connectionless print).</summary>
    public void ClearOverflow()
    {
        if (retail_)
            retailOverflowed_ = false;
    }

    /// <summary>True when this message uses retail's msg_t.</summary>
    public bool IsRetail => retail_;

    /// <summary>True after a read past the end (retail msg->overflowed).</summary>
    public bool Overflowed { get => retail_ ? retailOverflowed_ : overflowed_; private set { if (retail_) retailOverflowed_ = value; else overflowed_ = value; } }
    bool overflowed_;

    /// <summary>The bytes written (the partial last byte included).</summary>
    public ReadOnlySpan<byte> Bytes => retail_ ? data_.AsSpan(0, cursize_) : data_.AsSpan(0, (wbit_ + 7) / 8);

    public int Size => retail_ ? cursize_ : (wbit_ + 7) / 8;

    /// <summary>Bytes not read yet (from the next byte boundary).</summary>
    public int Remaining => retail_ ? Math.Max(0, cursize_ - readcount_) : Math.Max(0, (wbit_ + 7) / 8 - (rbit_ + 7) / 8);

    void Ensure(int bits)
    {
        int need = retail_ ? cursize_ + (bits + 7) / 8 + 8 : (wbit_ + bits + 7) / 8;
        if (need > data_.Length)
            Array.Resize(ref data_, Math.Max(need, data_.Length * 2));
    }

    public void Align()
    {
        if (!retail_)
            wbit_ = (wbit_ + 7) & ~7;
    }

    // ---- writes -----------------------------------------------------------------------------------------------------

    public void WriteBits(ulong value, int count)
    {
        if (retail_)
        {
            RetailWriteBits((int)(uint)value, count);
            return;
        }
        Ensure(count);
        for (int i = 0; i < count; ++i)
        {
            if (((value >> i) & 1) != 0)
                data_[wbit_ >> 3] |= (byte)(1 << (wbit_ & 7));
            ++wbit_;
        }
    }

    public void WriteBit(bool value)
    {
        if (retail_)
        {
            RetailWriteSingleBit(value);
            return;
        }
        WriteBits(value ? 1u : 0u, 1);
    }

    public void WriteByte(int value)
    {
        if (retail_)
        {
            Ensure(8);
            data_[cursize_++] = (byte)value;      // MSG_WriteByte 006720b0 (a whole byte at cursize; the bit cursor does not move)
            return;
        }
        Align();
        WriteBits((byte)value, 8);
    }

    public void WriteShort(int value)
    {
        if (retail_)
        {
            RetailStore((ushort)value, 2);        // MSG_WriteShort: _BigShort = identity on PC
            return;
        }
        Align();
        WriteBits((ushort)value, 16);
    }

    public void WriteLong(int value)
    {
        if (retail_)
        {
            RetailStore((uint)value, 4);
            return;
        }
        Align();
        WriteBits((uint)value, 32);
    }

    public void WriteInt64(long value)
    {
        if (retail_)
        {
            RetailStore((ulong)value, 8);
            return;
        }
        Align();
        WriteBits((ulong)value, 64);
    }

    /// <summary>_BigLong: the four bytes most significant first in Ferrite mode; the identity (little endian, same as <see cref="WriteLong"/>) in retail mode (Swap_Init 00706ad0).</summary>
    public void WriteBigLong(int value)
    {
        if (retail_)
        {
            WriteLong(value);
            return;
        }
        Align();
        for (int shift = 24; shift >= 0; shift -= 8)
            WriteBits((byte)(value >> shift), 8);
    }

    public void WriteBigShort(int value)
    {
        if (retail_)
        {
            WriteShort(value);
            return;
        }
        Align();
        WriteBits((byte)(value >> 8), 8);
        WriteBits((byte)value, 8);
    }

    /// <summary>MSG_WriteData 006720d0 in retail mode.</summary>
    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (retail_)
        {
            Ensure(bytes.Length * 8);
            bytes.CopyTo(data_.AsSpan(cursize_));
            cursize_ += bytes.Length;
            return;
        }
        Align();
        Ensure(bytes.Length * 8);
        bytes.CopyTo(data_.AsSpan(wbit_ >> 3));
        wbit_ += bytes.Length * 8;
    }

    /// <summary>MSG_WriteString 00672480 (retail: 0x92 becomes an apostrophe; a text of 1024 bytes or more writes only the NUL): the bytes then a NUL.</summary>
    public void WriteString(ReadOnlySpan<byte> text)
    {
        if (retail_)
        {
            if (text.Length >= 1024)
            {
                WriteByte(0);
                return;
            }
            Ensure((text.Length + 1) * 8);
            for (int i = 0; i < text.Length; ++i)
                data_[cursize_ + i] = text[i] == 0x92 ? (byte)'\'' : text[i];
            data_[cursize_ + text.Length] = 0;
            cursize_ += text.Length + 1;
            return;
        }
        WriteBytes(text);
        WriteBits(0, 8);
    }

    public void WriteString(string text) => WriteString(System.Text.Encoding.Latin1.GetBytes(text));

    // retail msg_t primitives (the bodies are the recomp's MessageWriter, see the class remarks)

    void RetailStore(ulong value, int width)
    {
        Ensure(width * 8);
        for (int i = 0; i < width; ++i)
            data_[cursize_ + i] = (byte)(value >> (8 * i));
        cursize_ += width;
    }

    void RetailWriteSingleBit(bool one)
    {
        Ensure(8);
        int cursor = cursize_;
        uint bit = (uint)bit_;
        uint position = bit & 7;
        if (position == 0)
        {
            data_[cursor] = 0;
            cursize_ = cursor + 1;
            bit = (uint)cursor * 8;
        }
        if (one)
            data_[(int)bit >> 3] |= (byte)(1u << (int)position);
        bit_ = (int)(bit + 1);
    }

    void RetailWriteBits(int value, int count)
    {
        Ensure(count + 32);
        uint bit = (uint)bit_;
        uint word = (uint)value;
        for (uint bits = (uint)count; bits != 0; --bits)
        {
            uint position = bit & 7;
            if (position == 0)
            {
                int cursor = cursize_;
                data_[cursor] = 0;
                cursize_ = cursor + 1;
                bit = (uint)cursor * 8;
            }
            if ((word & 1) != 0)
                data_[(int)bit >> 3] |= (byte)(1u << (int)position);
            word = (uint)((int)word >> 1);
            ++bit;
        }
        bit_ = (int)bit;
    }

    // ---- reads ----------------------------------------------------------------------------------------------------------

    public void ReadAlign()
    {
        if (!retail_)
            rbit_ = (rbit_ + 7) & ~7;
    }

    public ulong ReadBits(int count)
    {
        if (retail_)
        {
            // MSG_ReadBits 00673db0: -1 (failure, overflowed) when the message is exhausted; here 0 with Overflowed set.
            uint result = 0;
            for (int position = 0; position < count; ++position)
            {
                int bit = RetailReadBit();
                if (bit < 0)
                    return 0;
                result |= (uint)bit << (position & 31);
            }
            return result;
        }
        if (rbit_ + count > wbit_)
        {
            Overflowed = true;
            rbit_ = wbit_;
            return 0;
        }
        ulong value = 0;
        for (int i = 0; i < count; ++i)
        {
            if ((data_[rbit_ >> 3] & (1 << (rbit_ & 7))) != 0)
                value |= 1UL << i;
            ++rbit_;
        }
        return value;
    }

    public bool ReadBit() => retail_ ? RetailReadBit() > 0 : ReadBits(1) != 0;

    int RetailReadBit()
    {
        uint offset = (uint)bit_ & 7;
        if (offset == 0)
        {
            int readOffset = readcount_;
            if (readOffset >= cursize_)
            {
                retailOverflowed_ = true;
                return -1;
            }
            bit_ = readOffset * 8;
            readcount_ = readOffset + 1;
        }
        int currentBit = bit_;
        int index = currentBit >> 3;
        if ((uint)index >= (uint)cursize_)
        {
            retailOverflowed_ = true;
            return -1;
        }
        int value = (data_[index] >> (int)offset) & 1;
        bit_ = currentBit + 1;
        return value;
    }

    bool RetailCanRead(int width)
    {
        if (readcount_ + width <= cursize_)
            return true;
        retailOverflowed_ = true;
        return false;
    }

    public int ReadByte()
    {
        if (retail_)
        {
            if (readcount_ >= cursize_)
            {
                retailOverflowed_ = true;
                return -1;
            }
            return data_[readcount_++];
        }
        ReadAlign();
        return (int)ReadBits(8);
    }

    public int ReadShort()
    {
        if (retail_)
        {
            if (!RetailCanRead(2))
                return -1;
            int v = (short)(data_[readcount_] | data_[readcount_ + 1] << 8);
            readcount_ += 2;
            return v;
        }
        ReadAlign();
        return (short)ReadBits(16);
    }

    public int ReadLong()
    {
        if (retail_)
        {
            if (!RetailCanRead(4))
                return -1;
            int v = BitConverter.ToInt32(data_, readcount_);
            readcount_ += 4;
            return v;
        }
        ReadAlign();
        return (int)ReadBits(32);
    }

    public long ReadInt64()
    {
        if (retail_)
        {
            if (!RetailCanRead(8))
                return 0;
            long v = BitConverter.ToInt64(data_, readcount_);
            readcount_ += 8;
            return v;
        }
        ReadAlign();
        return (long)ReadBits(64);
    }

    public int ReadBigLong()
    {
        if (retail_)
            return ReadLong();
        ReadAlign();
        uint v = 0;
        for (int i = 0; i < 4; ++i)
            v = (v << 8) | (uint)ReadBits(8);
        return (int)v;
    }

    public int ReadBigShort()
    {
        if (retail_)
            return ReadShort();
        ReadAlign();
        int v = (int)ReadBits(8) << 8;
        return (short)(v | (int)ReadBits(8));
    }

    /// <summary>MSG_ReadData: <paramref name="count"/> bytes (a short read sets <see cref="Overflowed"/>; Ferrite mode zero fills, retail 00672c20 fills 0xff).</summary>
    public byte[] ReadBytes(int count)
    {
        if (retail_)
        {
            var data = new byte[Math.Max(0, count)];
            if (count < 0 || readcount_ + count > cursize_)
            {
                retailOverflowed_ = true;
                Array.Fill(data, (byte)0xff);
                return data;
            }
            Array.Copy(data_, readcount_, data, 0, count);
            readcount_ += count;
            return data;
        }
        ReadAlign();
        var result = new byte[Math.Max(0, count)];
        if (count < 0 || rbit_ + count * 8 > wbit_)
        {
            Overflowed = true;
            rbit_ = wbit_;
            return result;
        }
        Array.Copy(data_, rbit_ >> 3, result, 0, count);
        rbit_ += count * 8;
        return result;
    }

    /// <summary>MSG_ReadString 006728b0: up to the NUL (consumed), at most <paramref name="maxLength"/> bytes kept (retail: 0x92 becomes an apostrophe).</summary>
    public byte[] ReadString(int maxLength = 1024)
    {
        if (retail_)
        {
            var kept = new List<byte>();
            while (true)
            {
                byte b = 0;
                if (readcount_ < cursize_)
                    b = data_[readcount_++];
                else
                    retailOverflowed_ = true;
                if (b == 0)
                    break;
                if (kept.Count < maxLength)
                    kept.Add(b == 0x92 ? (byte)'\'' : b);
            }
            return [.. kept];
        }
        ReadAlign();
        var bytes = new List<byte>();
        while (true)
        {
            if (rbit_ + 8 > wbit_)
            {
                Overflowed = true;
                break;
            }
            byte b = (byte)ReadBits(8);
            if (b == 0)
                break;
            if (bytes.Count < maxLength)
                bytes.Add(b);
        }
        return [.. bytes];
    }
}


/// <summary>The PartyMember wire encoding (Party_WriteMember 004f1fd0 / Party_ReadMember 004f2030 over partyMemberFields 00bd5a78).</summary>
internal static class T6PartyMemberCodec
{
    internal readonly record struct Field(int Bits, uint Offset, int Size, string Name);

    /// <summary>[t6mp-data] partyMemberFields, read from the t6mp.exe data section at 00c883d8 (44 entries of 16 bytes: bits, offset, size, name pointer; identical).</summary>
    public static readonly Field[] Fields =
    [
        new(6, 0x1c, 4, "subpartyIndex"), new(1, 0x24, 1, "invited"), new(1, 0x25, 1, "headsetPresent"), new(1, 0x26, 1, "inLivePartyVoice"),
        new(1, 0x27, 1, "inLivePartyTalking"), new(1, 0x28, 1, "finishedLoadingDemo"), new(1, 0x114, 1, "readyForPlayback"), new(1, 0x29, 1, "isReady"),
        new(1, 0x2a, 1, "isGuest"), new(1, 0x2b, 1, "isSplitscreenClient"), new(2, 0x30, 4, "natType"), new(-4, 0x38, 8, "player"),
        new(-7, 0x40, 32, "gamertag"), new(0, 0x7c, 8, "npid.opt"), new(0, 0x84, 8, "npid.reserved"), new(-6, 0x8c, 5, "clanAbbrev"),
        new(2, 0x2c, 4, "connectionType"), new(1, 0x91, 1, "clanAbbrev_IsEliteValidated"), new(4, 0x64, 4, "playerEmblem"),
        new(4, 0xa8, 4, "platformAddr.netAddr.localNetID"), new(0, 0xb0, 37, "platformAddr.liveaddr"), new(12, 0xd8, 4, "availableMapPackFlags"),
        new(0, 0xdc, 8, "privatePartyId"), new(8, 0xe4, 4, "rank"), new(5, 0xe8, 4, "prestige"), new(10, 0xec, 4, "deaths"),
        new(-5, 0xf0, 4, "skillRating"), new(-3, 0x108, 4, "score"), new(3, 0x10c, 4, "vetoedMap"), new(8, 0x110, 4, "downloadPercent"),
        new(10, 0x118, 4, "maximumPing"), new(8, 0x11c, 4, "specialFlags"), new(8, 0x120, 4, "clanTagFeature"), new(18, 0x124, 4, "voiceConnectivityBits"),
        new(18, 0x98, 4, "affinityBits"), new(4, 0xf8, 4, "teamInfo.team"), new(-4, 0x128, 8, "leagueTeamID"), new(4, 0x130, 4, "leagueMemberCount"),
        new(8, 0x13d, 1, "recentPlaylistEntries[0]"), new(8, 0x13e, 1, "recentPlaylistEntries[1]"), new(8, 0x13f, 1, "recentPlaylistEntries[2]"),
        new(-3, 0x134, 4, "searchStartUTC"), new(-3, 0x138, 4, "uploadBandwidth"), new(2, 0x13c, 1, "probation"),
    ];

    static ulong ReadLe(HksMemory m, uint address, int size)
    {
        ulong v = 0;
        for (int i = 0; i < size && i < 8; ++i)
            v |= (ulong)m.U8(address + (uint)i) << (8 * i);
        return v;
    }

    static void WriteLe(HksMemory m, uint address, int size, ulong value)
    {
        for (int i = 0; i < size && i < 8; ++i)
            m.W8(address + (uint)i, (byte)(value >> (8 * i)));
    }

    /// <summary>004f1fd0: Party_WriteMember [B-unproven order]: one clear bit (every field follows), then the 44 fields.</summary>
    public static void Write(HksMemory m, uint member, T6PartyMsg msg)
    {
        msg.WriteBit(false);
        foreach (var f in Fields)
        {
            uint a = member + f.Offset;
            if (f.Bits == 0)
            {
                msg.WriteBytes(m.Bytes(a, f.Size));
                continue;
            }
            if (f.Bits is -6 or -7)
            {
                int n = 0;
                while (n < f.Size - 1 && m.U8(a + (uint)n) != 0)
                    ++n;
                msg.WriteString(m.Bytes(a, n));
                continue;
            }
            ulong v = ReadLe(m, a, f.Size);
            switch (f.Bits)
            {
                case -1: msg.WriteByte((int)v); break;
                case -2: msg.WriteShort((int)v); break;
                case -3 or -5: msg.WriteLong((int)v); break;
                case -4: msg.WriteInt64((long)v); break;
                default: msg.WriteBits(v & (f.Bits >= 64 ? ulong.MaxValue : (1UL << f.Bits) - 1), f.Bits); break;
            }
        }
    }

    /// <summary>
    /// The update a client sends when its member changed (CL_PartyClient_SendMember, recomp Game/Client/src/PC/cl_party_pc/cl_party_frame.cpp:1437-1454; the packet text "%imember"):
    /// a set bit, then for each of the 44 fields a clear bit when the bytes are equal or a set bit and Party_WriteMemberField 004f1cf0. Returns false (nothing worth sending) when no field differs.
    /// </summary>
    public static bool WriteDelta(HksMemory m, uint oldMember, uint updated, T6PartyMsg msg)
    {
        bool any = false;
        msg.WriteBit(true);
        foreach (var f in Fields)
        {
            if (m.Bytes(oldMember + f.Offset, f.Size).SequenceEqual(m.Bytes(updated + f.Offset, f.Size)))
            {
                msg.WriteBit(false);
                continue;
            }
            any = true;
            msg.WriteBit(true);
            uint a = updated + f.Offset;
            if (f.Bits == 0)
            {
                msg.WriteBytes(m.Bytes(a, f.Size));
                continue;
            }
            if (f.Bits is -6 or -7)
            {
                int n = 0;
                while (n < f.Size - 1 && m.U8(a + (uint)n) != 0)
                    ++n;
                msg.WriteString(m.Bytes(a, n));
                continue;
            }
            ulong v = ReadLe(m, a, f.Size);
            switch (f.Bits)
            {
                case -1: msg.WriteByte((int)v); break;
                case -2: msg.WriteShort((int)v); break;
                case -3 or -5: msg.WriteLong((int)v); break;
                case -4: msg.WriteInt64((long)v); break;
                default: msg.WriteBits(v & (f.Bits >= 64 ? ulong.MaxValue : (1UL << f.Bits) - 1), f.Bits); break;
            }
        }
        return any;
    }

    /// <summary>004f2030: Party_ReadMember: a set leading bit means a flag bit precedes each field (a clear one keeps the field).</summary>
    public static void Read(HksMemory m, uint member, T6PartyMsg msg)
    {
        bool delta = msg.ReadBit();
        foreach (var f in Fields)
        {
            if (delta && !msg.ReadBit())
                continue;
            uint a = member + f.Offset;
            if (f.Bits == 0)
            {
                m.Write(a, msg.ReadBytes(f.Size));
                continue;
            }
            if (f.Bits is -6 or -7)
            {
                m.Fill(a, 0, f.Size);
                var text = msg.ReadString(f.Size - 1);
                m.Write(a, text.AsSpan(0, Math.Min(text.Length, f.Size - 1)));
                continue;
            }
            ulong v = f.Bits switch
            {
                -1 => (ulong)(byte)msg.ReadByte(),
                -2 => (ushort)msg.ReadShort(),
                -3 or -5 => (uint)msg.ReadLong(),
                -4 => (ulong)msg.ReadInt64(),
                _ => msg.ReadBits(f.Bits),
            };
            WriteLe(m, a, f.Size, v);
        }
    }
}
