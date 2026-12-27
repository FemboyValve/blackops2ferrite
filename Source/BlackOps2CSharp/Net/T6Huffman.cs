using System.IO.Compression;
using System.Runtime.CompilerServices;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Task G3 (retail wire): the retail Huffman coder rebuilt from its weights, and the computed netfield checksum chain. Owned by this file; reusable by the netchan
// (the per-packet payload coder of SV_SendMessageToClient / CL_WritePacket is the same MSG_WriteBitsCompress / MSG_ReadBitsCompress).
//
// Sources (recomp I:/github/BlackOps2, labels = retail t6mp addresses; NOT re-read in the installed image):
//   Huff_Init 00671920 / Huff_BuildFromData 006719b0 / nodeCmp 00671990 / Huff_offsetReceive 00671830 / huffman_send 00671890   Engine/src/Network/HuffmanMessageCodec.cpp:1-210,
//                                                                                                                     Engine/src/Core/huffman.cpp
//   MSG_WriteBitsCompress 00673f20 (Write)   Engine/src/Network/msg_mp.cpp:115, HuffmanMessageCodec::Write (cpp:171-195)
//   MSG_ReadBitsCompress 00671fb0 (Read)     Engine/src/Network/msg.cpp:103, HuffmanMessageCodec::Read (cpp:150-169)
//   msg_hData 00ac0258 (256 ints)            weights: Engine/Data/ghidra_data_definitions.cpp:49519 (storage only; values: T6NetFields.MsgHData = t6mp.exe 00b72a68
//                                            [t6mp-data], identical to the recomp's tools/tests/unit/test_huffman_message_codec.py FREQUENCIES, sha256 97ccf3ef...).
// The tree is STATIC: built once from msg_hData (the `train` flag only counts symbols). Build per HuffmanMessageCodec::BuildBook:
//   leaf 256 ("not yet transmitted", weight 0) and 256 symbol leaves (weight msg_hData[s]); qsort the 256 symbol leaves by weight; join (leaf 256, forest[0]) -> forest[0];
//   then for consumed = 0..254: qsort forest[consumed..255] by weight, join (forest[consumed], forest[consumed+1]) -> forest[consumed+1]; root = forest[255].
//   Join: left = first argument, right = second, weight = sum. A code is the path root -> leaf, 0 = left, 1 = right, emitted least significant bit of each byte first.
// qsort is the CRT's and its tie order is unspecified; the active weights are all distinct for msg_hData (checked by the tests: the recomp's own oracle asserts it), so no
// tie is ever compared and any sort gives the same tree. This class throws if a tie ever shows up (a changed weight table), never guesses.
// Wire: byte 0 = 1 (Huffman) | 0 (stored, chosen when the code is longer than the raw bytes) | 2 (zlib, read only); then for 1 the codes. The decoder runs until
// bit offset >= payloadBytes * 8, so padding bits can yield one extra symbol (retail behaviour, kept); bits beyond the payload read as zero.
// ============================================================================

/// <summary>The retail static Huffman tree (Huff_BuildFromData) and MSG_WriteBitsCompress / MSG_ReadBitsCompress.</summary>
internal static class T6Huffman
{
    internal sealed class Node
    {
        public int Weight;
        public int Symbol;       // 0..255, 256 = "not yet transmitted", 257 = internal
        public Node? Parent, Left, Right;
    }

    static readonly Node Root;
    static readonly Node[] Leaves;      // 0..255 symbols, 256 the NYT leaf
    static readonly string[] Codes;     // "0101..." root first, per symbol 0..256

    /// <summary>Per-symbol counters of MSG_WriteBitsCompress(train: true) (huffBytesSeen); MSG_RecordHuffmanDistribution resets them.</summary>
    public static readonly uint[] BytesSeen = new uint[256];

    static T6Huffman()
    {
        Build(T6NetFields.MsgHData, out Root, out Leaves);
        Codes = new string[257];
        for (int s = 0; s < 257; ++s)
            Codes[s] = CodeOf(Leaves[s]);
    }

    /// <summary>Huff_BuildFromData over any weight table (tests build the oracle input too).</summary>
    internal static void Build(ReadOnlySpan<int> weights, out Node root, out Node[] leaves)
    {
        if (weights.Length != 256)
            throw new ArgumentException("msg_hData has 256 weights", nameof(weights));
        leaves = new Node[257];
        var tree = new Node { Symbol = 256, Weight = 0 };       // Huff_Init 00671920: the NYT leaf
        leaves[256] = tree;
        var forest = new Node[256];
        for (int s = 0; s < 256; ++s)
        {
            var node = new Node { Symbol = s, Weight = weights[s] };
            leaves[s] = node;
            forest[s] = node;
        }
        SortRange(forest, 0);
        var joined = Join(tree, forest[0]);
        forest[0] = joined;
        for (int consumed = 0; consumed < 255; ++consumed)
        {
            SortRange(forest, consumed);
            forest[consumed + 1] = Join(forest[consumed], forest[consumed + 1]);
        }
        root = forest[255];
    }

    static Node Join(Node left, Node right)
    {
        var node = new Node { Symbol = 257, Left = left, Right = right, Weight = left.Weight + right.Weight };
        left.Parent = node;
        right.Parent = node;
        return node;
    }

    static void SortRange(Node[] forest, int start)
    {
        // nodeCmp 00671990: weight difference. Distinct weights are required (see the header); a tie would make retail's qsort order observable.
        Array.Sort(forest, start, forest.Length - start, Comparer<Node>.Create((a, b) => a.Weight.CompareTo(b.Weight)));
        for (int i = start + 1; i < forest.Length; ++i)
            if (forest[i].Weight == forest[i - 1].Weight)
                throw new InvalidOperationException("Huffman weights tie: the CRT qsort order would matter");
    }

    static string CodeOf(Node leaf)
    {
        var bits = new List<char>();
        for (var node = leaf; node.Parent != null; node = node.Parent)
            bits.Add(node.Parent.Right == node ? '1' : '0');
        bits.Reverse();
        return new string([.. bits]);
    }

    /// <summary>The code of a symbol (0..256) as a bit string, first bit (root side) first; 1 = right branch.</summary>
    public static string Code(int symbol) => Codes[symbol];

    /// <summary>The code lengths in bits of the 257 leaves (tests: the hash of the book).</summary>
    public static IReadOnlyList<string> AllCodes => Codes;

    /// <summary>
    /// MSG_WriteBitsCompress 00673f20: output[0] = 1 then the codes of the source bytes (least significant bit of each byte first); when that is longer than
    /// the raw form, output[0] = 0 and the bytes are stored. Returns the output length. <paramref name="output"/> needs source.Length + 1 bytes.
    /// </summary>
    public static int Write(ReadOnlySpan<byte> source, Span<byte> output, bool train = false)
    {
        long totalBits = 0;
        foreach (byte b in source)
        {
            if (train)
                ++BytesSeen[b];
            totalBits += Codes[b].Length;
        }
        int result = (int)((totalBits + 7) >> 3) + 1;
        int raw = source.Length + 1;
        if (result > raw)
        {
            output[0] = 0;
            source.CopyTo(output[1..]);
            return raw;
        }
        output[0] = 1;
        output[1..result].Clear();
        int bit = 0;
        foreach (byte b in source)
        {
            foreach (char c in Codes[b])
            {
                if (c == '1')
                    output[1 + (bit >> 3)] |= (byte)(1 << (bit & 7));
                ++bit;
            }
        }
        return result;
    }

    /// <summary>Huff_offsetReceive 00671830: one symbol from <paramref name="input"/> at bit <paramref name="offset"/> (advanced); bits past the end read as 0.</summary>
    static byte Receive(ReadOnlySpan<byte> input, ref int offset)
    {
        var node = Root;
        int position = offset;
        while (node.Symbol == 257)
        {
            int index = position >> 3;
            bool one = index < input.Length && (input[index] & (1 << (position & 7))) != 0;
            node = one ? node.Right! : node.Left!;
            ++position;
        }
        offset = position;
        return (byte)node.Symbol;      // leaf 256 reads as 0, like the retail `*symbol = (uchar)node->symbol`
    }

    /// <summary>
    /// MSG_ReadBitsCompress 00671fb0. <paramref name="source"/> includes the marker byte. Returns the decoded length; -1 when <paramref name="output"/> is too small
    /// (retail would overrun); 0 for an unknown marker. Marker 2 is zlib (Com_DecompressWithZLib, output limit 65536).
    /// </summary>
    public static int Read(ReadOnlySpan<byte> source, Span<byte> output)
    {
        if (source.Length < 1)
            return 0;
        byte marker = source[0];
        var payload = source[1..];
        if (marker == 0)
        {
            if (payload.Length > output.Length)
                return -1;
            payload.CopyTo(output);
            return payload.Length;
        }
        if (marker == 2)
        {
            try
            {
                using var input = new MemoryStream(payload.ToArray(), false);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                int total = 0;
                int limit = Math.Min(output.Length, 65536);
                while (total < limit)
                {
                    int n = zlib.Read(output[total..limit]);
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
                if (count >= output.Length)
                    return -1;
                output[count++] = Receive(payload, ref offset);
            }
            while (offset < bitLimit);
        }
        return count;
    }

    /// <summary>MSG_RecordHuffmanDistribution 00671f70: the (symbol, count) pairs seen since the last call; the counters reset.</summary>
    public static List<(int Symbol, uint Count)> RecordDistribution()
    {
        var list = new List<(int, uint)>();
        for (int s = 0; s < 256; ++s)
        {
            if (BytesSeen[s] != 0)
                list.Add((s, BytesSeen[s]));
            BytesSeen[s] = 0;
        }
        return list;
    }
}

/// <summary>
/// msg_NetFieldChecksum and msg_ProtocolNetfieldChecksum as retail computes them (MsgCRC_Init 00673d00, MSG_CRCNetFields 00673a40, Engine/src/Network/msg_crc.cpp:61-111):
///   msg_NetFieldChecksum = Party_CRCPartyFields( CRC chain over the 22 snapshot netfield tables )          (the joinParty msgChecksum and the connect string's netfieldchk)
///   msg_ProtocolNetfieldChecksum = that value continued over the four bytes of BigLong(0x82b)              (the "version" dvar suffix; not on the wire)
/// <see cref="T6NetProtocol.NetFieldChecksum"/> (Net/T6NetConnect.cs) is the table chain WITHOUT the Party_CRCPartyFields step: the same running CRC over the same bytes (name, 4 bytes of bits,
/// the hint byte) in MSG_CRCNetFields order (NetFieldChecksum::AppendField is Com_BlockChecksumKey32 over the name followed by the bits and hint bytes: one continuous CRC-32 stream).
/// The retail number therefore needs only the Party step on top, computed here from the real field tables; it is never a captured constant (critique C4).
/// NOT verified against the installed image: that T6NetFields' bit counts and field order equal retail's for every one of the 22 tables (the generated file is read from the image,
/// see its header) -- the capture corpus compare (Tests/Wire/, TODO) is the proof.
/// </summary>
internal static class T6RetailChecksums
{
    /// <summary>Registers the retail value as the source of the party joinParty checksum (the plugin cannot see the game assembly's tables).</summary>
    [ModuleInitializer]
    internal static void Register()
    {
        T6PartyRetail.NetFieldChecksumSource = RetailNetFieldChecksum;
        T6PartyRetail.ProtocolNetFieldChecksumSource = ProtocolNetFieldChecksum;   // the Live rich presence's context 0 (Party.RichPresence.cs)
    }

    /// <summary>msg_NetFieldChecksum.</summary>
    public static int RetailNetFieldChecksum() => (int)T6PartyRetailCrc.PartyFieldsCrc((uint)T6NetProtocol.NetFieldChecksum);

    /// <summary>msg_ProtocolNetfieldChecksum (MsgCRC_Init: AppendBytes of the 4 byte converted 0x82b over msg_NetFieldChecksum; BigLong is the identity on PC).</summary>
    public static uint ProtocolNetFieldChecksum()
    {
        uint running = ~(uint)RetailNetFieldChecksum();
        int protocol = T6NetProtocol.Version;
        for (int i = 0; i < 4; ++i)
            running = T6RetailCrc32.Step(running, (byte)(protocol >> (8 * i)));
        return ~running;
    }
}
