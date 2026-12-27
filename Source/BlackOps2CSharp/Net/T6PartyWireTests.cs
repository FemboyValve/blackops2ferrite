using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the retail party wire (task G3): no game install.
//   BlackOps2CSharpTests party-wire
//   msg        retail msg_t semantics of T6PartyMsg (bit byte reserved at cursize, byte items appended after it, little endian "Big" calls, strings, overflow)
//   huffman    the tree rebuilt from msg_hData: oracle (independent priority-queue merge) vs T6Huffman vs the generated code table; encode / decode vectors; stored / zlib forms
//   crc        Com_BlockChecksumKey32 and Party_CRCPartyFields: vectors computed from the known field table (never a captured constant); chain order
//   packets    "2joinParty" (005797e0), "%ipseg" segments (005036f0 / 004f4b70) and "%iserverchallenge" byte for byte; round trips; the retail party state header reader
//   gate-off   with the gate off the Ferrite stream is byte-for-byte what PartyWire.cs always produced
// Expected byte strings were derived from the recomp sources and an independent script (not from this code): see the comments at each vector.
// TODO(G3 corpus): when Tests/Wire/retail_capture_*.bin exists (task R0) add a step that decodes every captured party packet with T6PartyMsg retail mode and re-encodes
// the client side ones (joinParty, memberJoin, psack, serverchallenge) byte for byte; the msgChecksum must equal the captured value WITHOUT being copied from it (C4).
// ============================================================================

public static class T6PartyWireTests
{
    static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", ""));

    static bool Same(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => a.SequenceEqual(b);

    // ------------------------------------------------------------------ msg

    static void Msg(T6MsgDeltaTests.Rig r)
    {
        // retail: a bit write reserves a byte at cursize; bytes written later land after it; later bits continue in the reserved byte (MessageWriter.cpp WriteSingleBit).
        var m = new T6PartyMsg(64, retail: true);
        m.WriteBit(true);                // reserves byte 0, sets bit 0
        m.WriteByte(0xaa);               // byte 1
        m.WriteBit(false);               // bit 1 of byte 0 (clear)
        m.WriteBit(true);                // bit 2 of byte 0
        m.WriteLong(0x01020304);         // bytes 2..5 little endian
        r.Check(Same(m.Bytes, Hex("05 aa 04 03 02 01")), "retail bit byte reserved first, later bits continue in it: " + Convert.ToHexString(m.Bytes));
        var rd = T6PartyMsg.ForRead(m.Bytes, retail: true);
        r.Check(rd.ReadBit(), "bit 0");
        r.Check(rd.ReadByte() == 0xaa, "byte after the reserved bit byte");
        r.Check(!rd.ReadBit() && rd.ReadBit(), "bits 1 and 2 continue in the first byte");
        r.Check(rd.ReadLong() == 0x01020304 && !rd.Overflowed, "long little endian");

        // retail: 'Big' calls are the identity on PC (Swap_Init 00706ad0): the same bytes as the plain ones
        var big = new T6PartyMsg(16, retail: true);
        big.WriteBigLong(0x1ad225);
        big.WriteBigShort(0x0102);
        r.Check(Same(big.Bytes, Hex("25 d2 1a 00 02 01")), "BigLong / BigShort are little endian on the retail wire: " + Convert.ToHexString(big.Bytes));
        var bigRd = T6PartyMsg.ForRead(big.Bytes, retail: true);
        r.Check(bigRd.ReadBigLong() == 0x1ad225 && bigRd.ReadBigShort() == 0x0102, "BigLong / BigShort round trip");

        // strings: NUL terminated; 0x92 becomes an apostrophe on write and read; read past the end sets overflowed
        var s = new T6PartyMsg(32, retail: true);
        s.WriteString(new byte[] { (byte)'a', 0x92, (byte)'b' });
        r.Check(Same(s.Bytes, Hex("61 27 62 00")), "WriteString maps 0x92: " + Convert.ToHexString(s.Bytes));
        r.Check(Encoding.Latin1.GetString(T6PartyMsg.ForRead(s.Bytes, retail: true).ReadString()) == "a'b", "ReadString");
        var noNul = T6PartyMsg.ForRead(Encoding.Latin1.GetBytes("1ph"), retail: true);
        r.Check(Encoding.Latin1.GetString(noNul.ReadString()) == "1ph" && noNul.Overflowed, "a NUL-less print reads to the end and overflows (retail msg->overflowed)");

        // reads: byte -1 / long -1 / int64 0 past the end, ReadData fills 0xff
        var tiny = T6PartyMsg.ForRead(new byte[] { 1 }, retail: true);
        r.Check(tiny.ReadByte() == 1 && tiny.ReadByte() == -1 && tiny.Overflowed, "ReadByte past the end -1 + overflow");
        var tiny2 = T6PartyMsg.ForRead(new byte[] { 1, 2 }, retail: true);
        r.Check(tiny2.ReadLong() == -1 && tiny2.Overflowed, "ReadLong short -1");
        var tiny3 = T6PartyMsg.ForRead(new byte[] { 1, 2 }, retail: true);
        r.Check(tiny3.ReadBytes(4).All(b => b == 0xff) && tiny3.Overflowed, "ReadData short fills 0xff");

        // the connectionless marker is skipped by a retail reader (CL_ConnectionlessPacket reads it first)
        var oob = T6PartyMsg.ForRead(Hex("ff ff ff ff 32 70 68 00"), retail: true);
        r.Check(Encoding.Latin1.GetString(oob.ReadString()) == "2ph", "marker skipped");

        // bits of a value: LSB first, MSG_WriteBits
        var bits = new T6PartyMsg(16, retail: true);
        bits.WriteBits(0x2ab, 10);       // 10 bits: 0b1010101011
        r.Check(Same(bits.Bytes, Hex("ab 02")), "WriteBits 10 bits: " + Convert.ToHexString(bits.Bytes));
        r.Check(T6PartyMsg.ForRead(bits.Bytes, retail: true).ReadBits(10) == 0x2ab, "ReadBits 10");
    }

    // ------------------------------------------------------------------ huffman

    /// <summary>The independent oracle: a priority-queue merge of the globally smallest weights (the recomp's own test oracle), codes root first.</summary>
    static string[] OracleCodes(int[] weights)
    {
        var left = new List<int> { -1 }; var right = new List<int> { -1 }; var weight = new List<long> { 0 }; var symbol = new List<int> { 256 };
        for (int s = 0; s < 256; ++s)
        {
            left.Add(-1); right.Add(-1); weight.Add(weights[s]); symbol.Add(s);
        }
        var queue = new PriorityQueue<int, (long, int)>();
        for (int i = 0; i < weight.Count; ++i)
            queue.Enqueue(i, (weight[i], i));
        while (queue.Count > 1)
        {
            int l = queue.Dequeue(), rr = queue.Dequeue();
            left.Add(l); right.Add(rr); weight.Add(weight[l] + weight[rr]); symbol.Add(257);
            queue.Enqueue(weight.Count - 1, (weight[^1], weight.Count - 1));
        }
        var codes = new string[257];
        void Walk(int node, string path)
        {
            if (symbol[node] != 257)
                codes[symbol[node]] = path;
            else
            {
                Walk(left[node], path + "0");
                Walk(right[node], path + "1");
            }
        }
        Walk(weight.Count - 1, "");
        return codes;
    }

    static byte[] Pack(string bits)
    {
        var bytes = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; ++i)
            if (bits[i] == '1')
                bytes[i >> 3] |= (byte)(1 << (i & 7));
        return bytes;
    }

    static void Huffman(T6MsgDeltaTests.Rig r)
    {
        var oracle = OracleCodes(T6NetFields.MsgHData);
        int differing = 0;
        for (int s = 0; s < 257; ++s)
            if (T6Huffman.Code(s) != oracle[s])
                ++differing;
        r.Check(differing == 0, $"the rebuilt tree equals the oracle merge ({differing} codes differ)");
        int generated = 0;
        for (int s = 0; s < T6NetFields.HuffmanCodes.Length; ++s)
            if (T6Huffman.Code(s) != T6NetFields.HuffmanCodes[s])
                ++generated;
        r.Check(generated == 0, $"the rebuilt tree equals T6NetFields.HuffmanCodes ({generated} differ)");
        r.Check(T6Huffman.Code(0) == "100" && T6Huffman.Code(1) == "10100", "code of symbols 0 and 1 (the recomp oracle's table)");
        // Kraft equality: a full binary tree
        double kraft = 0;
        for (int s = 0; s < 257; ++s)
            kraft += Math.Pow(2, -T6Huffman.Code(s).Length);
        r.Check(Math.Abs(kraft - 1.0) < 1e-12, "Kraft sum is 1 (complete tree)");

        // vectors derived by the independent script from the same weights (marker 1 = Huffman, 0 = stored)
        var cases = new (byte[] Source, string Hex)[]
        {
            (Encoding.Latin1.GetBytes("joinParty"), "00 6a6f696e5061727479"),                       // longer than raw: stored
            (Encoding.Latin1.GetBytes("0pseg"), "00 3070736567"),
            (Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(), "01 29dbfa4d80ab1b61a7434bdd5a"),
            (new byte[20], "01 4992244992244902"),                                                  // 20 x symbol 0 (code 100): 60 bits
            (Encoding.Latin1.GetBytes("hello world"), "00 68656c6c6f20776f726c64"),
        };
        foreach (var (source, expected) in cases)
        {
            var output = new byte[source.Length + 1];
            int n = T6Huffman.Write(source, output);
            r.Check(Same(output.AsSpan(0, n), Hex(expected)), $"encode vector {Convert.ToHexString(source.AsSpan(0, Math.Min(6, source.Length)))}: {Convert.ToHexString(output.AsSpan(0, n))}");
            var back = new byte[source.Length + 8];
            int m = T6Huffman.Read(output.AsSpan(0, n), back);
            // the decoder may yield one extra padding symbol (retail): the prefix must equal the source
            r.Check(m >= source.Length && m <= source.Length + 1 && Same(back.AsSpan(0, source.Length), source), "decode round trip " + Convert.ToHexString(source.AsSpan(0, Math.Min(6, source.Length))));
        }

        // exact packed bits vs the oracle for a mixed message
        var message = Enumerable.Range(0, 300).Select(i => (byte)(i * 7 + (i >> 3))).ToArray();
        string bitString = string.Concat(message.Select(b => oracle[b]));
        var packed = Pack(bitString);
        var enc = new byte[message.Length + 1];
        int len = T6Huffman.Write(message, enc);
        bool huffmanForm = enc[0] == 1;
        r.Check(huffmanForm == (packed.Length + 1 <= message.Length + 1), "form choice (code not longer than raw)");
        if (huffmanForm)
            r.Check(Same(enc.AsSpan(1, len - 1), packed), "encoded bits equal the oracle's packing");

        // stored form decode, zlib form decode (marker 2), unknown marker, truncated output
        var stored = new byte[] { 0, 1, 2, 3 };
        var outStored = new byte[3];
        r.Check(T6Huffman.Read(stored, outStored) == 3 && Same(outStored, new byte[] { 1, 2, 3 }), "stored form");
        byte[] raw = Enumerable.Range(0, 200).Select(i => (byte)(i % 13)).ToArray();
        using (var ms = new MemoryStream())
        {
            using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
                z.Write(raw);
            var z2 = new byte[ms.Length + 1];
            z2[0] = 2;
            ms.ToArray().CopyTo(z2, 1);
            var outZ = new byte[300];
            int nz = T6Huffman.Read(z2, outZ);
            r.Check(nz == raw.Length && Same(outZ.AsSpan(0, nz), raw), "zlib marker 2");
        }
        r.Check(T6Huffman.Read(new byte[] { 7, 1, 2 }, new byte[4]) == 0, "unknown marker reads 0 bytes");
        r.Check(T6Huffman.Read(new byte[] { 0, 1, 2, 3 }, new byte[1]) == -1, "an output buffer too small is refused");

        // train counts
        Array.Clear(T6Huffman.BytesSeen);
        T6Huffman.Write(new byte[] { 5, 5, 9 }, new byte[4], train: true);
        var dist = T6Huffman.RecordDistribution();
        r.Check(dist.Count == 2 && dist[0] == (5, 2u) && dist[1] == (9, 1u) && T6Huffman.BytesSeen[5] == 0, "train counters and MSG_RecordHuffmanDistribution reset");

        // the existing netchan coder agrees (same table)
        var viaOld = new byte[message.Length + 1];
        int oldLen = T6MsgHuffman.Compress(message, viaOld);
        r.Check(oldLen == len && Same(viaOld.AsSpan(0, oldLen), enc.AsSpan(0, len)), "T6MsgHuffman and T6Huffman produce the same bytes");
    }

    // ------------------------------------------------------------------ crc

    static void Crc(T6MsgDeltaTests.Rig r)
    {
        r.Check(T6RetailCrc32.BlockChecksumKey32("123456789"u8) == 0xcbf43926u, "Com_BlockChecksumKey32 check value");
        uint a = T6RetailCrc32.BlockChecksumKey32("1234"u8);
        r.Check(T6RetailCrc32.BlockChecksumKey32("56789"u8, a) == 0xcbf43926u, "chaining continues the running value");

        // Party_CRCPartyFields over the real 44 entry table, vectors computed with zlib.crc32(name + LE bits + LE size ..., seed) by an independent script
        r.Check(T6PartyMemberCodec.Fields.Length == 44, "partyMemberFields has 44 entries");
        r.Check(T6PartyRetailCrc.PartyFieldsCrc(0) == 0xb03bb937u, $"Party_CRCPartyFields(0) = {T6PartyRetailCrc.PartyFieldsCrc(0):x8}");
        r.Check(T6PartyRetailCrc.PartyFieldsCrc(0x12345678u) == 0x93f0acb8u, $"Party_CRCPartyFields(0x12345678) = {T6PartyRetailCrc.PartyFieldsCrc(0x12345678u):x8}");
        r.Check(T6PartyRetailCrc.PartyFieldsCrc(0xffffffffu) == 0x772646b3u, $"Party_CRCPartyFields(0xffffffff) = {T6PartyRetailCrc.PartyFieldsCrc(0xffffffffu):x8}");
        // a single known entry by hand: name "ab", bits 1, size 2 -> crc of 61 62 01 00 00 00 02 00 00 00
        uint hand = T6RetailCrc32.BlockChecksumKey32(Hex("61 62 01 00 00 00 02 00 00 00"), 0);
        r.Check(T6PartyRetailCrc.PartyFieldsCrc(0, [(1, 2, "ab")]) == hand, "one entry: name, bits LE, size LE (offset excluded)");
        // the field order is part of the value; the offset is not
        uint swapped = T6PartyRetailCrc.PartyFieldsCrc(0, [(1, 2, "b"), (1, 2, "a")]);
        r.Check(swapped != T6PartyRetailCrc.PartyFieldsCrc(0, [(1, 2, "a"), (1, 2, "b")]), "field order changes the value");

        // the chain: the table checksum chain WITHOUT the party step is T6NetProtocol's; the retail value is the party step applied to it
        int tables = T6NetProtocol.NetFieldChecksum;
        int retail = T6RetailChecksums.RetailNetFieldChecksum();
        r.Check(retail == (int)T6PartyRetailCrc.PartyFieldsCrc((uint)tables), "msg_NetFieldChecksum = Party_CRCPartyFields(table chain)");
        r.Check(retail != tables, "the party step changes the value");
        T6RetailChecksums.Register();
        r.Check(T6PartyRetail.NetFieldChecksum == retail, "the plugin sees the computed checksum");
        // MsgCRC_Init's second value is a different number
        r.Check(T6RetailChecksums.ProtocolNetFieldChecksum() != (uint)retail, "msg_ProtocolNetfieldChecksum differs from msg_NetFieldChecksum");
        Console.WriteLine($"party-wire: computed msg_NetFieldChecksum = {retail} (0x{(uint)retail:x8}); table chain = {tables}");
    }

    // ------------------------------------------------------------------ packets

    static void Packets(T6MsgDeltaTests.Rig r)
    {
        // "2joinParty": FF*4, "2joinParty\0", long 0x82b, long checksum, long playlist version, int64 0, byte playlist id, short slot, long 0, byte 1, byte players,
        // long start, long skill bits, then the bit byte (the last bit 0 only: no xuid) -> one 00 byte.
        var args = new T6RetailPartyPackets.JoinPartyArgs { MsgChecksum = 0x11223344, PlaylistVersion = 7, PlaylistId = 5 };
        var join = T6RetailPartyPackets.BuildJoinParty(args);
        string expected = "ff ff ff ff " + Convert.ToHexString(Encoding.Latin1.GetBytes("2joinParty")) + "00" + "2b080000" + "44332211" + "07000000" + "0000000000000000"
            + "05" + "0000" + "00000000" + "01" + "01" + "00000000" + "00000000" + "00";
        r.Check(Same(join, Hex(expected)), "joinParty bytes: " + Convert.ToHexString(join));

        // with a xuid: bit 1 reserves a byte (0x01: the following clear bit stays in it), then the int64 appended after it
        args.Xuids.Add(0x0102030405060708UL);
        var joinX = T6RetailPartyPackets.BuildJoinParty(args);
        r.Check(Same(joinX, Hex(expected[..^2] + "01" + "0807060504030201")), "joinParty with xuid: " + Convert.ToHexString(joinX));
        // the host side reads what the client wrote
        var rd = T6PartyMsg.ForRead(joinX, retail: true);
        r.Check(Encoding.Latin1.GetString(rd.ReadString()) == "2joinParty", "command text");
        var header = T6RetailPartyPackets.ReadJoinPartyHeader(rd);
        r.Check(header == new T6RetailPartyPackets.JoinPartyHeader(0x82b, 0x11223344, 7, 5, 0, 0), "header " + header);
        r.Check(rd.ReadByte() == 1 && rd.ReadByte() == 1 && rd.ReadLong() == 0 && rd.ReadLong() == 0, "subparty block");
        r.Check(rd.ReadBit() && rd.ReadInt64() == 0x0102030405060708L && !rd.ReadBit() && !rd.Overflowed, "xuid list: bit, int64, terminating clear bit");

        // two subparties: byte 2, then per subparty byte count, long start, long skill bits
        var multi = new T6RetailPartyPackets.JoinPartyArgs { Subparties = [(2, 100, 1.5f), (1, 100, 0f)] };
        var m = T6RetailPartyPackets.BuildJoinParty(multi);
        var mr = T6PartyMsg.ForRead(m, retail: true);
        mr.ReadString();
        T6RetailPartyPackets.ReadJoinPartyHeader(mr);
        r.Check(mr.ReadByte() == 2 && mr.ReadByte() == 2 && mr.ReadLong() == 100 && mr.ReadLong() == BitConverter.SingleToInt32Bits(1.5f) && mr.ReadByte() == 1, "multi subparty block");

        // pseg: header bytes then data; 0x4b0 per segment, at most six
        byte[] state = new byte[0x4b0 * 2 + 10];
        for (int i = 0; i < state.Length; ++i)
            state[i] = (byte)(i * 31);
        var segments = T6RetailPartyPackets.BuildStateSegments(0, 0x01020304, state);
        r.Check(segments.Count == 3, "three segments");
        r.Check(Same(segments[0].AsSpan(0, 4 + 6 + 13), Hex("ffffffff 3070736567 00" + "00" + "04030201" + "6a090000" + "0000" + "b004")), "segment 0 header: " + Convert.ToHexString(segments[0].AsSpan(0, 23)));
        r.Check(segments[0].Length == 4 + 6 + 13 + 0x4b0 && segments[2].Length == 4 + 6 + 13 + 10, "segment sizes");
        var assembled = new byte[state.Length];
        int got = 0;
        for (int i = 0; i < segments.Count; ++i)
        {
            var pr = T6PartyMsg.ForRead(segments[i], retail: true);
            r.Check(Encoding.Latin1.GetString(pr.ReadString()) == "0pseg", "segment command");
            r.Check(T6RetailPartyPackets.TryReadStateSegment(pr, out var seg) && seg.Index == i && seg.Sequence == 0x01020304 && seg.TotalSize == state.Length, "segment " + i + " header read");
            seg.Data.Span.CopyTo(assembled.AsSpan(seg.Offset));
            got += seg.Data.Length;
        }
        r.Check(got == state.Length && Same(assembled, state), "segments reassemble the state");
        r.Check(T6RetailPartyPackets.BuildStateSegments(0, 1, new byte[0x1c20 + 1]).Count == 0, "a state over 0x1c20 bytes is not sent");

        // serverchallenge: a print, no NUL
        r.Check(Same(T6RetailPartyPackets.BuildServerChallenge(0, 305419896), Hex("ffffffff") .Concat(Encoding.Latin1.GetBytes("0serverchallenge 305419896")).ToArray()), "serverchallenge print");

        // the retail party state header (partyId 1, no lobby tail): write with a mini writer in the order of PartyHost_WritePartyState, read back
        var w = new T6PartyMsg(2048, retail: true);
        w.WriteLong(0x1ad225); w.WriteLong(1234);
        w.WriteBytes(Enumerable.Range(1, 8).Select(i => (byte)i).ToArray());
        w.WriteBytes(new byte[0x25]); w.WriteBytes(new byte[0x10].Select((_, i) => (byte)(0x40 + i)).ToArray());
        w.WriteByte(0x10); w.WriteShort(0x0002); w.WriteByte(3);
        w.WriteLong(11); w.WriteLong(12); w.WriteInt64(0x7766554433221100L); w.WriteLong(0x1e); w.WriteByte(2);
        w.WriteLong(0); w.WriteLong(0); w.WriteByte(18); w.WriteByte(0); w.WriteByte(4);
        w.WriteBits(2, 2); w.WriteBit(true); w.WriteByte(9); w.WriteBit(false); w.WriteBit(false); w.WriteBit(true);
        w.WriteBits(0x3ff, 10); w.WriteBit(false);
        w.WriteLong(0x55);
        var hdr = T6RetailPartyState.ReadHeader(T6PartyMsg.ForRead(w.Bytes, retail: true), 1);
        r.Check(hdr is { Complete: true, HostChangelist: 0x1ad225, PartyStateChangeTime: 1234, HostNum: 4, PublicSlots: 18, PrivateSlots: 0, SessionModeState: 0x10, GameModeState: 2, PlaylistId: 3, MapPackFlags: 0x55, MigrateIndexBits: 2, VotePossible: 9, AllowedTeams: 0x3ff, SessionFlags: 0x1e, LobbyFlags: 2 }
            && hdr.PreviousMapVoted && hdr.TeamBased && !hdr.HasPresenceSession && !hdr.HasLeagueTeam && hdr.SessionNonce[7] == 0x77, "retail party state header (partyId 1)");
        var lobby = T6RetailPartyState.ReadHeader(T6PartyMsg.ForRead(w.Bytes, retail: true), 0);
        r.Check(lobby == null || !lobby.Complete, "the lobby (partyId 0) state is not claimed complete: its tail is not ported");
    }

    // ------------------------------------------------------------------ gate off

    static void GateOff(T6MsgDeltaTests.Rig r)
    {
        r.Check(!T6RetailWire.Enabled, "the gate is off");
        // the Ferrite stream, as PartyWire.cs always produced it: text NUL, BigLong big endian, short little endian, a bit in its own partial byte, then a byte aligned byte
        var m = new T6PartyMsg();
        r.Check(!m.IsRetail, "a default message is a Ferrite message with the gate off");
        m.WriteString("2ph");
        m.WriteBigLong(0x1ad225);
        m.WriteShort(0x0102);
        m.WriteBit(true);
        m.WriteByte(5);
        r.Check(Same(m.Bytes, Hex("32 70 68 00 00 1a d2 25 02 01 01 05")), "Ferrite bytes unchanged: " + Convert.ToHexString(m.Bytes));
        var rd = T6PartyMsg.ForRead(m.Bytes);
        r.Check(Encoding.Latin1.GetString(rd.ReadString()) == "2ph" && rd.ReadBigLong() == 0x1ad225 && rd.ReadShort() == 0x0102 && rd.ReadBit() && rd.ReadByte() == 5 && !rd.Overflowed, "Ferrite round trip");
        // a raw marker is not skipped on a Ferrite read
        r.Check(!T6PartyMsg.ForRead(Hex("ffffffff 00")).IsRetail, "Ferrite reader");
        // Ferrite segment size and the join checksum source are untouched
        r.Check(LuiCodParty.PartyStateSegmentSize == 1000, "Ferrite pseg segment stays 1000 bytes");
        // with the gate on a default message is retail, and leaves cleanly
        using (T6RetailWire.Override(true))
        {
            var g = new T6PartyMsg();
            r.Check(g.IsRetail, "the gate makes default messages retail");
            r.Check(LuiCodParty.PartyStateSegmentSize == 0x4b0, "retail pseg segment is 0x4b0");
        }
        r.Check(!T6RetailWire.Enabled && !new T6PartyMsg().IsRetail, "the gate is restored");
    }

    // ------------------------------------------------------------------ run

    public static int Run(string[] args)
    {
        _ = args;
        var rig = new T6MsgDeltaTests.Rig();
        var steps = new (string Name, Action<T6MsgDeltaTests.Rig> Run)[]
        {
            ("msg_t", Msg),
            ("huffman", Huffman),
            ("crc", Crc),
            ("packets", Packets),
            ("gate off", GateOff),
        };
        foreach (var (name, run) in steps)
        {
            int before = rig.Failures;
            try
            {
                run(rig);
            }
            catch (Exception e)
            {
                rig.Check(false, name + ": exception " + e);
            }
            Console.WriteLine("party-wire: " + name + ": " + (rig.Failures == before ? "ok" : "FAILED"));
        }
        Console.WriteLine("party-wire: " + rig.Checks + " checks, " + rig.Failures + " failures");
        return rig.Failures == 0 ? 0 : 1;
    }
}
