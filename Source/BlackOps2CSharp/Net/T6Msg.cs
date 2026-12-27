using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace T6.Game;

// ============================================================================
// msg_t and the message primitives of retail as the recomp reconstructs them [recomp] (labels of msg.obj / msg_mp.obj / huffman.obj,
// Engine/src/Network/msg*.cpp, Engine/src/Core/huffman.cpp; no image is read for this file):
// a byte buffer with a bit cursor, written and read least-significant-bit first. The wire is little-endian on PC
// (Swap_Init 00706ad0 installs the identity for _BigShort / _BigLong on every PC platform).
//
// The retail quirks that make the stream what it is are kept: a bit write that starts a new byte reserves it through
// cursize while `bit` stays a separate cursor (a byte written through cursize in between does not move `bit`, so a later
// bit write continues in the older byte -- MSG_WriteValueNoXor and MSG_WriteGroundEntityNum rely on it, and the reader's
// readcount / bit pair mirrors it); MSG_WriteBits refuses to start with fewer than 4 bytes of room, even for a zero count.
//
// NOT RETAIL: splitData / splitSize (the fragment-join read path) are not modelled: a message is one contiguous buffer.
// Out-of-range cursors set Overflowed instead of touching memory outside the buffer.
// ============================================================================

/// <summary>msg_t (0x30 bytes in the image): the buffer, its limits and the read / write cursors.</summary>
internal sealed class T6Msg
{
    public byte[] Data = [];
    /// <summary>msg_t.overflowed.</summary>
    public bool Overflowed;
    public bool ReadOnly;
    public int MaxSize;
    public int CurSize;
    public int ReadCount;
    /// <summary>msg_t.bit: the bit cursor (bit &amp; 7 = the next bit inside the current byte; 0 = the next bit starts a byte).</summary>
    public int Bit;
    /// <summary>msg_t.lastEntityRef: the previous entity / client index of an index-delta stream (MSG_WriteEntityIndex).</summary>
    public int LastEntityRef;

    public T6Msg() { }

    public T6Msg(byte[] data) => Init(data, data.Length);

    /// <summary>MSG_Init 00671e70: a write buffer.</summary>
    public void Init(byte[] data, int length)
    {
        Data = data;
        Overflowed = false;
        ReadOnly = false;
        MaxSize = Math.Min(length, data.Length);
        CurSize = 0;
        ReadCount = 0;
        Bit = 0;
        LastEntityRef = 0;
    }

    /// <summary>MSG_InitReadOnly 00671ec0: a read buffer holding <paramref name="length"/> bytes. Retail leaves the cursors as they were;
    /// the port starts a message from zero.</summary>
    public void InitReadOnly(byte[] data, int length)
    {
        Data = data;
        Overflowed = false;
        ReadOnly = true;
        MaxSize = Math.Min(length, data.Length);
        CurSize = MaxSize;
        ReadCount = 0;
        Bit = 0;
        LastEntityRef = 0;
    }

    /// <summary>The bits written so far: (cursize + splitSize) * 8 - (-bit &amp; 7), the number sv_msg_write_mp.obj takes before and after a delta to report its size.</summary>
    public int BitPosition => CurSize * 8 - ((-Bit) & 7);

    public ReadOnlySpan<byte> WrittenBytes => Data.AsSpan(0, CurSize);

    // ----------------------------------------------------------------- writing

    /// <summary>MSG_WriteBit0 00673ea0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBit0() => WriteSingleBit(false);

    /// <summary>MSG_WriteBit1 00673ed0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBit1() => WriteSingleBit(true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBit(bool one) => WriteSingleBit(one);

    void WriteSingleBit(bool one)
    {
        int cursor = CurSize;
        if (cursor >= MaxSize || cursor >= Data.Length)
        {
            Overflowed = true;
            return;
        }
        uint bit = (uint)Bit;
        uint position = bit & 7;
        if (position == 0)
        {
            Data[cursor] = 0;
            CurSize = cursor + 1;
            bit = (uint)cursor * 8;
        }
        if (one)
            Data[(int)bit >> 3] |= (byte)(1u << (int)position);
        Bit = (int)(bit + 1);
    }

    /// <summary>MSG_WriteBits 00673e30 (value's low <paramref name="count"/> bits, least significant first).</summary>
    public void WriteBits(int value, int count)
    {
        if (MaxSize - CurSize < 4)
        {
            Overflowed = true;
            return;
        }
        uint bit = (uint)Bit;
        uint word = (uint)value;
        uint bits = (uint)count;
        byte[] data = Data;
        while (bits != 0)
        {
            --bits;
            uint position = bit & 7;
            if (position == 0)
            {
                int cursor = CurSize;
                if (cursor >= data.Length)
                {
                    Overflowed = true;
                    return;
                }
                data[cursor] = 0;
                CurSize = cursor + 1;
                bit = (uint)cursor * 8;
            }
            if ((word & 1) != 0)
                data[(int)bit >> 3] |= (byte)(1u << (int)position);
            word = (uint)((int)word >> 1);
            ++bit;
        }
        Bit = (int)bit;
    }

    /// <summary>MSG_WriteByte 006720b0 (a whole byte at cursize; does not move the bit cursor).</summary>
    public void WriteByte(int value)
    {
        if (CurSize >= MaxSize || CurSize >= Data.Length)
        {
            Overflowed = true;
            return;
        }
        Data[CurSize++] = (byte)value;
    }

    /// <summary>MSG_WriteShort 00674000.</summary>
    public void WriteShort(int value)
    {
        int end = CurSize + 2;
        if (end > MaxSize || end > Data.Length)
        {
            Overflowed = true;
            return;
        }
        BinaryPrimitives_WriteInt16(Data.AsSpan(CurSize), (short)value);
        CurSize = end;
    }

    /// <summary>MSG_WriteLong 00674030.</summary>
    public void WriteLong(int value)
    {
        int end = CurSize + 4;
        if (end > MaxSize || end > Data.Length)
        {
            Overflowed = true;
            return;
        }
        MemoryMarshal.Write(Data.AsSpan(CurSize), in value);
        CurSize = end;
    }

    /// <summary>MSG_WriteInt64 00672440.</summary>
    public void WriteInt64(ulong value)
    {
        int end = CurSize + 8;
        if (end > MaxSize || end > Data.Length)
        {
            Overflowed = true;
            return;
        }
        MemoryMarshal.Write(Data.AsSpan(CurSize), in value);
        CurSize = end;
    }

    /// <summary>MSG_WriteData 006720d0.</summary>
    public void WriteData(ReadOnlySpan<byte> bytes)
    {
        int end = CurSize + bytes.Length;
        if (end > MaxSize || end > Data.Length)
        {
            Overflowed = true;
            return;
        }
        bytes.CopyTo(Data.AsSpan(CurSize));
        CurSize = end;
    }

    /// <summary>MSG_WriteAngle16 00672100: angle * 65536 / 360, truncated to 16 bits.</summary>
    public void WriteAngle16(float angle)
    {
        int end = CurSize + 2;
        if (end > MaxSize || end > Data.Length)
        {
            Overflowed = true;
            return;
        }
        ushort bits = unchecked((ushort)T6MsgMath.TruncInt(angle * T6MsgMath.Angle16Scale));
        MemoryMarshal.Write(Data.AsSpan(CurSize), in bits);
        CurSize = end;
    }

    static void BinaryPrimitives_WriteInt16(Span<byte> destination, short value) => MemoryMarshal.Write(destination, in value);

    // ----------------------------------------------------------------- Golomb codes (msg.obj 00672140 ..)

    /// <summary>MSG_WriteRiceGolomb 00672140: the quotient in unary (that many 1 bits, then a 0), then the low <paramref name="remainderBits"/> bits.</summary>
    public void WriteRiceGolomb(uint value, int remainderBits)
    {
        uint remainder = value & LowMask(remainderBits);
        uint quotient = value >> (remainderBits & 31);
        while (quotient != 0)
        {
            WriteBit1();
            --quotient;
        }
        WriteBit0();
        WriteBits((int)remainder, remainderBits);
    }

    /// <summary>MSG_WriteExpGolomb0 00672200: (value + 1) with its leading 1 dropped, as (0, bit) pairs low bit first, then a 1.</summary>
    public void WriteExpGolomb0(uint value)
    {
        uint payload = value + 1;
        // Retail: a zero payload (value 0xffffffff) takes the scan's "not found" result, a pair count of -1: no pairs.
        int pairs = payload == 0 ? -1 : 31 - System.Numerics.BitOperations.LeadingZeroCount(payload);
        while (pairs > 0)
        {
            WriteBit0();
            WriteBits((int)(payload & 1), 1);
            payload >>= 1;
            --pairs;
        }
        WriteBit1();
    }

    void WriteSign(int value)
    {
        if (value < 0)
            WriteBit1();
        else
            WriteBit0();
    }

    static uint Magnitude(int value) => value < 0 ? 0u - (uint)value : (uint)value;

    static uint LowMask(int count) => (1u << (count & 31)) - 1u;

    /// <summary>MSG_WriteSignedExpGolomb 00672300: |c| &gt;&gt; k as exp-Golomb, the low k bits, a sign bit when c != 0.</summary>
    public void WriteSignedExpGolomb(int value, int lowBits)
    {
        uint magnitude = Magnitude(value);
        WriteExpGolomb0(magnitude >> (lowBits & 31));
        WriteBits((int)(magnitude & LowMask(lowBits)), lowBits);
        if (value != 0)
            WriteSign(value);
    }

    /// <summary>MSG_WriteSignedExpGolomb0 006722b0.</summary>
    public void WriteSignedExpGolomb0(int value)
    {
        WriteExpGolomb0(Magnitude(value));
        if (value != 0)
            WriteSign(value);
    }

    /// <summary>MSG_WriteSignedNonZeroExpGolomb 006723d0 (4 low bits): value != 0.</summary>
    public void WriteSignedNonZeroExpGolomb(int value)
    {
        uint adjusted = Magnitude(value) - 1u;
        WriteExpGolomb0(adjusted >> 4);
        WriteBits((int)(adjusted & 15), 4);
        WriteSign(value);
    }

    /// <summary>MSG_WriteSignedNonZeroExpGolomb0 00672380.</summary>
    public void WriteSignedNonZeroExpGolomb0(int value)
    {
        WriteExpGolomb0(Magnitude(value) - 1u);
        WriteSign(value);
    }

    /// <summary>MSG_WriteValueNoXor 0067da70: the low |bits| bits of value, whole bytes after the first (bits &amp; 7) bits.</summary>
    public void WriteValueNoXor(int value, int bits)
    {
        uint count = (uint)Math.Abs(bits);
        uint partial = count & 7;
        if (partial != 0)
        {
            WriteBits(value, (int)partial);
            count -= partial;
            value >>= (int)partial;
        }
        for (; count != 0; count -= 8)
        {
            if (CurSize < MaxSize && CurSize < Data.Length)
                Data[CurSize++] = (byte)value;
            else
                Overflowed = true;
            value >>= 8;
        }
    }

    // ----------------------------------------------------------------- reading

    /// <summary>MSG_ReadBit 00671f00: 0 or 1, -1 when the message is exhausted (and Overflowed).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadBit()
    {
        uint offset = (uint)Bit & 7;
        if (offset == 0)
        {
            int readOffset = ReadCount;
            if (readOffset >= CurSize)
            {
                Overflowed = true;
                return -1;
            }
            Bit = readOffset * 8;
            ReadCount = readOffset + 1;
        }
        int currentBit = Bit;
        int index = currentBit >> 3;
        if ((uint)index >= (uint)Data.Length || index >= CurSize)
        {
            Overflowed = true;
            return -1;
        }
        int value = (Data[index] >> (int)offset) & 1;
        Bit = currentBit + 1;
        return value;
    }

    /// <summary>MSG_ReadBits 00673db0 (least significant bit first); -1 when the message is exhausted.</summary>
    public int ReadBits(int count)
    {
        if (count <= 0)
            return 0;
        uint result = 0;
        for (int position = 0; position < count; ++position)
        {
            int bit = ReadBit();
            if (bit < 0)
                return -1;
            result |= (uint)bit << (position & 31);
        }
        return (int)result;
    }

    /// <summary>MSG_ReadByte 00672ef0: 0..255, -1 when exhausted.</summary>
    public int ReadByte()
    {
        int start = ReadCount;
        if (start >= CurSize || start >= Data.Length)
        {
            Overflowed = true;
            return -1;
        }
        ReadCount = start + 1;
        return Data[start];
    }

    /// <summary>MSG_ReadShort 00672640: sign-extended; -1 when exhausted.</summary>
    public int ReadShort()
    {
        int end = ReadCount + 2;
        if (end > CurSize || end > Data.Length)
        {
            Overflowed = true;
            return -1;
        }
        int value = MemoryMarshal.Read<short>(Data.AsSpan(ReadCount));
        ReadCount = end;
        return value;
    }

    /// <summary>MSG_ReadLong 006726b0; -1 when exhausted.</summary>
    public int ReadLong()
    {
        int end = ReadCount + 4;
        if (end > CurSize || end > Data.Length)
        {
            Overflowed = true;
            return -1;
        }
        int value = MemoryMarshal.Read<int>(Data.AsSpan(ReadCount));
        ReadCount = end;
        return value;
    }

    /// <summary>MSG_ReadInt64 00672760.</summary>
    public ulong ReadInt64()
    {
        int end = ReadCount + 8;
        if (end > CurSize || end > Data.Length)
        {
            Overflowed = true;
            return 0;
        }
        ulong value = MemoryMarshal.Read<ulong>(Data.AsSpan(ReadCount));
        ReadCount = end;
        return value;
    }

    /// <summary>MSG_ReadData 00672c20: past the end retail overflows and fills the destination with 0xff.</summary>
    public void ReadData(Span<byte> destination)
    {
        int end = ReadCount + destination.Length;
        if (end > CurSize || end > Data.Length)
        {
            Overflowed = true;
            destination.Fill(0xff);
            return;
        }
        Data.AsSpan(ReadCount, destination.Length).CopyTo(destination);
        ReadCount = end;
    }

    /// <summary>MSG_ReadRiceGolomb 00672a50 (a stream that ends inside the unary part overflows and returns what it has).</summary>
    public uint ReadRiceGolomb(int remainderBits)
    {
        uint quotient = 0;
        int bit;
        while ((bit = ReadBit()) != 0)
        {
            if (bit < 0)
                break;
            ++quotient;
        }
        uint remainder = (uint)ReadBits(remainderBits);
        return remainder | (quotient << (remainderBits & 31));
    }

    /// <summary>MSG_ReadExpGolomb0 00672ad0.</summary>
    public uint ReadExpGolomb0()
    {
        if (ReadBit() == 1)
            return 0;
        uint payload = 0;
        int payloadBits = 0;
        while (true)
        {
            int bit = ReadBit();
            if (bit < 0)
                return 0;
            payload |= (uint)bit << (payloadBits & 31);
            ++payloadBits;
            int stop = ReadBit();
            if (stop != 0)
                break; // 1 = the end marker (or the message ended)
        }
        return ((1u << (payloadBits & 31)) | payload) - 1u;
    }

    /// <summary>MSG_ReadSignedExpGolomb0 00672bc0.</summary>
    public int ReadSignedExpGolomb0()
    {
        uint magnitude = ReadExpGolomb0();
        if (magnitude != 0 && ReadBit() != 0)
            magnitude = 0u - magnitude;
        return (int)magnitude;
    }

    /// <summary>MSG_ReadSignedNonZeroExpGolomb 00672be0 (the 4 low bits of MSG_WriteSignedNonZeroExpGolomb).</summary>
    public int ReadSignedNonZeroExpGolomb()
    {
        uint quotient = ReadExpGolomb0();
        uint remainder = (uint)ReadBits(4);
        int sign = ReadBit();
        uint magnitude = ((quotient << 4) | remainder) + 1u;
        return (int)(sign != 0 ? 0u - magnitude : magnitude);
    }

    /// <summary>MSG_ReadValueNoXor 006731c0 (MSG_ReadRawValue): the first (width &amp; 7) bits, then whole bytes from readcount.</summary>
    public int ReadValueNoXor(int width)
    {
        uint position = (uint)width & 7;
        uint value = position == 0 ? 0u : (uint)ReadBits((int)position);
        if ((int)position >= width)
            return (int)value;
        int cursor = ReadCount;
        do
        {
            uint next;
            if (cursor < CurSize && cursor < Data.Length)
            {
                next = Data[cursor];
                ReadCount = ++cursor;
            }
            else
            {
                Overflowed = true;
                next = 0xffffffffu;
            }
            value |= next << (int)(position & 31);
            position += 8;
        }
        while ((int)position < width);
        return (int)value;
    }
}

/// <summary>The few float / integer conversions the codec depends on, with the x86 behaviour of the retail instructions.</summary>
internal static class T6MsgMath
{
    /// <summary>0x43360b61: 65536 / 360 as the image stores it.</summary>
    public static readonly float Angle16Scale = BitConverter.UInt32BitsToSingle(0x43360b61u);

    /// <summary>cvttss2si: truncation; NaN and out-of-range give 0x80000000.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TruncInt(float v)
    {
        if (!(v > -2147483904.0f && v < 2147483648.0f))
            return int.MinValue;
        return (int)v;
    }

    /// <summary>FLD / FLDCW(chop) / FISTP qword, low dword (MSG_WriteRangedFloat 0067d710): NaN and |v| &gt;= 2^63 give the integer-indefinite's low dword, 0.</summary>
    public static int TruncLow(float v)
    {
        if (!(v > -9.223372e18f && v < 9.223372e18f))
            return 0;
        return unchecked((int)(long)v);
    }

    /// <summary>FLD float / FADD qword 2^-30 / FISTP dword (round to nearest even; out of range gives 0x80000000): the origin-style rounding.</summary>
    public static int RoundBiased(float v)
    {
        double d = (double)v + 9.313225746154785e-10;
        if (!(d > -2147483648.5 && d < 2147483647.5))
            return int.MinValue;
        return (int)Math.Round(d, MidpointRounding.ToEven);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float AsFloat(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint AsBits(float f) => BitConverter.SingleToUInt32Bits(f);

    /// <summary>The ranged-float quantiser of MSG_WriteRangedFloat / MSG_CompareRangedFloat (0067d73a-0067d7cb); comparisons are the retail COMISS ones (an unordered value keeps itself).</summary>
    public static float RangedQuantize(float value, float begin, float end, float precision, float range)
    {
        float v = value;
        if (value - end >= 0.0f)
            v = end;
        if (begin - value >= 0.0f)
            v = begin;
        float q = (v - begin) * precision + 0.5f;
        if (q > range)
            q = range;
        return q;
    }
}

/// <summary>
/// The Huffman coder retail runs over every snapshot / usercmd packet payload (SV_SendMessageToClient 00698340 compresses
/// everything after the 4-byte header with MSG_WriteBitsCompress 00673f20; SV_ExecuteClientMessage and CL_ParseServerMessage
/// decompress with MSG_ReadBitsCompress 00671fb0). It is a STATIC tree: Huff_BuildFromData 006719b0 builds it once from
/// msg_hData (the weights are never adapted at run time; the `train` argument only counts symbols for MSG_RecordHuffmanDistribution).
/// The tree's codes come from the generated table (T6NetFields.HuffmanCodes, read out of the retail routine), so the CRT qsort's
/// tie order is not re-implemented.
///
/// Wire form: byte 0 = 1 (Huffman), 0 (stored; chosen when the code is not shorter), 2 (zlib; read only), then for 1 the codes
/// bit by bit, least significant bit of each byte first, root to leaf, 1 = the right branch.
/// Decoder quirk kept: it decodes until `offset &gt;= payloadBytes * 8`, so a payload whose last byte has padding bits can yield one
/// extra symbol (the message parsers stop at their end marker); bits beyond the payload read as 0 (retail reads the next byte of the buffer).
/// </summary>
internal static class T6MsgHuffman
{
    // Decode tree: node n has children Left[n] / Right[n] (an index >= 0 is a node, a value < 0 is a leaf: -1 - symbol).
    static readonly int[] left;
    static readonly int[] right;
    static readonly uint[] codeBits = new uint[257];
    static readonly byte[] codeLength = new byte[257];

    static T6MsgHuffman()
    {
        var l = new List<int> { 0 };
        var r = new List<int> { 0 };
        string[] codes = T6NetFields.HuffmanCodes;
        for (int symbol = 0; symbol < codes.Length; ++symbol)
        {
            string code = codes[symbol];
            codeLength[symbol] = (byte)code.Length;
            uint bits = 0;
            int node = 0;
            for (int i = 0; i < code.Length; ++i)
            {
                bool one = code[i] == '1';
                if (one)
                    bits |= 1u << i;
                bool last = i == code.Length - 1;
                var side = one ? r : l;
                if (last)
                {
                    side[node] = -1 - symbol;
                }
                else
                {
                    int next = side[node];
                    if (next <= 0)
                    {
                        next = l.Count;
                        l.Add(0);
                        r.Add(0);
                        side[node] = next;
                    }
                    node = next;
                }
            }
            codeBits[symbol] = bits;
        }
        left = [.. l];
        right = [.. r];
    }

    /// <summary>MSG_WriteBitsCompress 00673f20: returns the output length (including the marker byte). <paramref name="output"/> needs source.Length + 1 bytes.</summary>
    public static int Compress(ReadOnlySpan<byte> source, Span<byte> output)
    {
        // Retail encodes first and falls back to the stored form when the code is not shorter; sizing first gives the same result without a large scratch buffer.
        long totalBits = 0;
        foreach (byte value in source)
            totalBits += codeLength[value];
        int result = (int)((totalBits + 7) >> 3) + 1;
        int raw = source.Length + 1;
        if (result > raw)
        {
            output[0] = 0;
            source.CopyTo(output[1..]);
            return raw;
        }
        output[0] = 1;
        int bits = 0;
        Span<byte> body = output[1..];
        foreach (byte value in source)
        {
            int length = codeLength[value];
            uint code = codeBits[value];
            for (int i = 0; i < length; ++i)
            {
                int position = bits;
                if ((position & 7) == 0)
                    body[position >> 3] = 0;
                if (((code >> i) & 1) != 0)
                    body[position >> 3] |= (byte)(1 << (position & 7));
                ++bits;
            }
        }
        return result;
    }

    /// <summary>The largest output Compress can produce for <paramref name="sourceBytes"/> input bytes.</summary>
    public static int MaxCompressedSize(int sourceBytes) => sourceBytes + 1;

    /// <summary>MSG_ReadBitsCompress 00671fb0: returns the decoded length, or -1 when <paramref name="output"/> is too small / the marker is unknown.</summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> output)
    {
        if (source.Length < 1)
            return 0;
        byte marker = source[0];
        ReadOnlySpan<byte> payload = source[1..];
        if (marker == 0)
        {
            if (payload.Length > output.Length)
                return -1;
            payload.CopyTo(output);
            return payload.Length;
        }
        if (marker == 2)
        {
            // Com_DecompressWithZLib: a zlib stream.
            try
            {
                using var input = new MemoryStream(payload.ToArray(), false);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                int total = 0;
                while (total < output.Length)
                {
                    int n = zlib.Read(output[total..]);
                    if (n <= 0)
                        break;
                    total += n;
                }
                return total;
            }
            catch (InvalidDataException)
            {
                return -1;
            }
        }
        if (marker != 1)
            return 0;
        int bitLimit = payload.Length * 8;
        int offset = 0;
        int count = 0;
        if (bitLimit > 0)
        {
            do
            {
                int node = 0;
                int symbol;
                while (true)
                {
                    int bit = offset >> 3 < payload.Length ? (payload[offset >> 3] >> (offset & 7)) & 1 : 0;
                    ++offset;
                    int next = bit != 0 ? right[node] : left[node];
                    if (next < 0)
                    {
                        symbol = -1 - next;
                        break;
                    }
                    if (next == 0)
                        return -1; // not a code of the tree (cannot happen with a complete code)
                    node = next;
                }
                if (count >= output.Length)
                    return -1;
                output[count++] = (byte)symbol;
            }
            while (offset < bitLimit);
        }
        return count;
    }
}
