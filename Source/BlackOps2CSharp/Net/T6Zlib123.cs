using System.IO.Compression;

namespace T6.Game;

// ============================================================================
// Com_CompressWithZLib / Com_DecompressWithZLib (recomp Engine/src/Core/common.cpp:186/196, retail 00667d70 / 00667de0), byte exact.
//
// Retail calls the isolated upstream zlib 1.2.3 through Engine/Support/zlib123_adapter.c:
//   compress   deflateInit2(&z, level 1, Z_DEFLATED, windowBits -13, memLevel 1, Z_DEFAULT_STRATEGY); deflate(Z_FINISH);
//              the result is the byte count only when deflate returned Z_STREAM_END, else 0
//   decompress inflateInit2(&z, -13); inflate(Z_FINISH); the byte count only on Z_STREAM_END, else 0
// A raw deflate stream (no zlib header, no adler32). The output of level 1 depends on the exact parameters (hash_bits = memLevel + 7 = 8,
// lit_bufsize = 1 << (memLevel + 6) = 128 so a block ends after 127 symbols, w_size 8192) and on zlib 1.2.3's deflate_fast / longest_match / trees.c,
// which this file ports (the upstream C, not the assembler variant; both produce the same stream). The system DeflateStream cannot take these
// parameters, so its output differs in bytes (it inflates to the same data); the stats upload must match retail's bytes, hence the port.
//
// NOT RETAIL: zlib 1.2.3 leaves the window and prev[] uninitialised (malloc); this port starts them zeroed. That can only matter for a tie between
// two candidate matches that both run past the end of the input into never written window bytes; the stream stays valid in every case.
// ============================================================================

/// <summary>zlib 1.2.3 deflate level 1 with windowBits 13 / memLevel 1 (raw), and a raw inflate.</summary>
internal static class T6Zlib123
{
    // deflate.h / trees.h constants
    const int MinMatch = 3, MaxMatch = 258, MinLookahead = MaxMatch + MinMatch + 1;
    const int WBits = 13, WSize = 1 << WBits, WMask = WSize - 1, WindowSize = 2 * WSize;
    const int HashBits = 8, HashSize = 1 << HashBits, HashMask = HashSize - 1, HashShift = (HashBits + MinMatch - 1) / MinMatch;
    const int LitBufSize = 1 << (1 + 6);
    const int MaxDist = WSize - MinLookahead;
    // configuration_table[1]: good 4, max_lazy (= max_insert_length) 4, nice 8, max_chain 4, deflate_fast
    const int MaxInsertLength = 4, NiceLength = 8, MaxChainLength = 4;

    const int MaxBits = 15, LengthCodes = 29, Literals = 256, LCodes = Literals + 1 + LengthCodes, DCodes = 30, BlCodes = 19;
    const int HeapSize = 2 * LCodes + 1, EndBlock = 256, Rep3To6 = 16, Repz3To10 = 17, Repz11To138 = 18;

    static readonly int[] ExtraLBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    static readonly int[] ExtraDBits = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    static readonly int[] ExtraBlBits = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 7];
    static readonly int[] BlOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    static readonly byte[] LengthCode = new byte[MaxMatch - MinMatch + 1];
    static readonly byte[] DistCode = new byte[512];
    static readonly int[] BaseLength = new int[LengthCodes];
    static readonly int[] BaseDist = new int[DCodes];
    static readonly Tree StaticL = new(LCodes + 2);
    static readonly Tree StaticD = new(DCodes);

    /// <summary>ct_data: Fc = Freq / Code and Dl = Dad / Len share their storage in zlib; here they are two arrays used the same way.</summary>
    sealed class Tree
    {
        public readonly ushort[] Fc;
        public readonly ushort[] Dl;

        public Tree(int size)
        {
            Fc = new ushort[size];
            Dl = new ushort[size];
        }
    }

    sealed class TreeDesc
    {
        public Tree Dyn = null!;
        public Tree? Stat;
        public int[] Extra = null!;
        public int ExtraBase, Elems, MaxLength, MaxCode;
    }

    // tr_static_init
    static T6Zlib123()
    {
        int length = 0, code;
        for (code = 0; code < LengthCodes - 1; ++code)
        {
            BaseLength[code] = length;
            for (int n = 0; n < (1 << ExtraLBits[code]); ++n)
                LengthCode[length++] = (byte)code;
        }
        LengthCode[length - 1] = (byte)code;
        int dist = 0;
        for (code = 0; code < 16; ++code)
        {
            BaseDist[code] = dist;
            for (int n = 0; n < (1 << ExtraDBits[code]); ++n)
                DistCode[dist++] = (byte)code;
        }
        dist >>= 7;
        for (; code < DCodes; ++code)
        {
            BaseDist[code] = dist << 7;
            for (int n = 0; n < (1 << (ExtraDBits[code] - 7)); ++n)
                DistCode[256 + dist++] = (byte)code;
        }
        ushort[] blCount = new ushort[MaxBits + 1];
        int k = 0;
        while (k <= 143) { StaticL.Dl[k++] = 8; ++blCount[8]; }
        while (k <= 255) { StaticL.Dl[k++] = 9; ++blCount[9]; }
        while (k <= 279) { StaticL.Dl[k++] = 7; ++blCount[7]; }
        while (k <= 287) { StaticL.Dl[k++] = 8; ++blCount[8]; }
        GenCodes(StaticL, LCodes + 1, blCount);
        for (k = 0; k < DCodes; ++k)
        {
            StaticD.Dl[k] = 5;
            StaticD.Fc[k] = (ushort)BiReverse(k, 5);
        }
    }

    static int BiReverse(int code, int len)
    {
        int res = 0;
        do
        {
            res |= code & 1;
            code >>= 1;
            res <<= 1;
        }
        while (--len > 0);
        return res >> 1;
    }

    static void GenCodes(Tree tree, int maxCode, ushort[] blCount)
    {
        Span<ushort> next = stackalloc ushort[MaxBits + 1];
        ushort code = 0;
        for (int bits = 1; bits <= MaxBits; ++bits)
        {
            code = (ushort)((code + blCount[bits - 1]) << 1);
            next[bits] = code;
        }
        for (int n = 0; n <= maxCode; ++n)
        {
            int len = tree.Dl[n];
            if (len == 0)
                continue;
            tree.Fc[n] = (ushort)BiReverse(next[len]++, len);
        }
    }

    /// <summary>Com_CompressWithZLib: the byte count of the raw deflate stream written to <paramref name="to"/>, or 0 when the stream did not finish
    /// inside <paramref name="to"/> (retail: deflate did not return Z_STREAM_END, which includes an output that fills the buffer exactly).</summary>
    public static int Compress(ReadOnlySpan<byte> from, Span<byte> to)
    {
        if (to.Length == 0)
            return 0;
        var d = new Deflater(from.ToArray(), to.Length);
        int n = d.Run();
        if (n <= 0)
            return 0;
        d.Output.AsSpan(0, n).CopyTo(to);
        return n;
    }

    /// <summary>Com_DecompressWithZLib: inflates the raw deflate stream in <paramref name="from"/> into <paramref name="to"/>; the byte count, or 0 when the
    /// stream is invalid, truncated or longer than <paramref name="to"/> (retail: inflate did not return Z_STREAM_END).</summary>
    public static int Decompress(ReadOnlySpan<byte> from, Span<byte> to)
    {
        try
        {
            using var input = new MemoryStream(from.ToArray(), writable: false);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            int total = 0;
            while (total < to.Length)
            {
                int n = inflate.Read(to[total..]);
                if (n <= 0)
                    return total;
                total += n;
            }
            // the output is full: the stream must end exactly here
            Span<byte> probe = stackalloc byte[1];
            return inflate.Read(probe) == 0 ? total : 0;
        }
        catch (InvalidDataException)
        {
            return 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // The deflate state (deflate_state of zlib 1.2.3), one use per call.
    // ---------------------------------------------------------------------------------------------------------------------------------

    sealed class Deflater
    {
        readonly byte[] input;
        int inPos;
        readonly int cap;
        public readonly byte[] Output;
        int outPos;
        bool failed;

        readonly byte[] window = new byte[WindowSize + MaxMatch + 16];
        readonly ushort[] prev = new ushort[WSize];
        readonly ushort[] head = new ushort[HashSize];
        int insH, strstart, blockStart, lookahead, matchLength = MinMatch - 1, matchStart;
        const int PrevLength = MinMatch - 1;

        readonly Tree dynL = new(HeapSize), dynD = new(2 * DCodes + 1), blTree = new(2 * BlCodes + 1);
        readonly TreeDesc lDesc = new(), dDesc = new(), blDesc = new();
        readonly ushort[] blCount = new ushort[MaxBits + 1];
        readonly int[] heap = new int[2 * LCodes + 1];
        readonly byte[] depth = new byte[2 * LCodes + 1];
        int heapLen, heapMax;
        long optLen, staticLen;
        readonly ushort[] dBuf = new ushort[LitBufSize];
        readonly byte[] lBuf = new byte[LitBufSize];
        int lastLit;
        ulong biBuf;
        int biValid;

        public Deflater(byte[] data, int outputCapacity)
        {
            input = data;
            cap = outputCapacity;
            Output = new byte[outputCapacity];
            lDesc.Dyn = dynL; lDesc.Stat = StaticL; lDesc.Extra = ExtraLBits; lDesc.ExtraBase = Literals + 1; lDesc.Elems = LCodes; lDesc.MaxLength = MaxBits;
            dDesc.Dyn = dynD; dDesc.Stat = StaticD; dDesc.Extra = ExtraDBits; dDesc.ExtraBase = 0; dDesc.Elems = DCodes; dDesc.MaxLength = MaxBits;
            blDesc.Dyn = blTree; blDesc.Stat = null; blDesc.Extra = ExtraBlBits; blDesc.ExtraBase = 0; blDesc.Elems = BlCodes; blDesc.MaxLength = 7;
            InitBlock();   // _tr_init
        }

        // ---- output -------------------------------------------------------------------------------------------------------------------

        void PutByte(int b)
        {
            if (outPos < cap)
                Output[outPos] = (byte)b;
            ++outPos;
        }

        void SendBits(int value, int length)
        {
            biBuf |= (ulong)(uint)value << biValid;
            biValid += length;
            while (biValid >= 8)
            {
                PutByte((int)(biBuf & 0xff));
                biBuf >>= 8;
                biValid -= 8;
            }
        }

        void BiWindup()
        {
            if (biValid > 0)
                PutByte((int)(biBuf & 0xff));
            biBuf = 0;
            biValid = 0;
        }

        // ---- deflate_fast (deflate.c) -------------------------------------------------------------------------------------------------

        /// <summary>deflate(Z_FINISH) at level 1 over the whole input: the stream length, or 0 when it did not fit.</summary>
        public int Run()
        {
            for (;;)
            {
                if (lookahead < MinLookahead)
                {
                    FillWindow();
                    if (lookahead == 0)
                        break;
                }
                int hashHead = 0;
                if (lookahead >= MinMatch)
                    hashHead = InsertString(strstart);
                if (hashHead != 0 && strstart - hashHead <= MaxDist)
                    matchLength = LongestMatch(hashHead);
                bool bflush;
                if (matchLength >= MinMatch)
                {
                    bflush = Tally(strstart - matchStart, matchLength - MinMatch);
                    lookahead -= matchLength;
                    if (matchLength <= MaxInsertLength && lookahead >= MinMatch)
                    {
                        --matchLength;
                        do
                        {
                            ++strstart;
                            InsertString(strstart);
                        }
                        while (--matchLength != 0);
                        ++strstart;
                    }
                    else
                    {
                        strstart += matchLength;
                        matchLength = 0;
                        insH = window[strstart];
                        insH = ((insH << HashShift) ^ window[strstart + 1]) & HashMask;
                    }
                }
                else
                {
                    bflush = Tally(0, window[strstart]);
                    --lookahead;
                    ++strstart;
                }
                if (bflush)
                {
                    FlushBlock(false);
                    if (failed)
                        return 0;
                }
            }
            FlushBlock(true);
            return failed ? 0 : outPos;
        }

        int InsertString(int str)
        {
            insH = ((insH << HashShift) ^ window[str + MinMatch - 1]) & HashMask;
            int matchHead = head[insH];
            prev[str & WMask] = (ushort)matchHead;
            head[insH] = (ushort)str;
            return matchHead;
        }

        void FillWindow()
        {
            do
            {
                int more = WindowSize - lookahead - strstart;
                if (strstart >= WSize + MaxDist)
                {
                    Buffer.BlockCopy(window, WSize, window, 0, WSize);
                    matchStart -= WSize;
                    strstart -= WSize;
                    blockStart -= WSize;
                    for (int i = 0; i < HashSize; ++i)
                    {
                        int m = head[i];
                        head[i] = (ushort)(m >= WSize ? m - WSize : 0);
                    }
                    for (int i = 0; i < WSize; ++i)
                    {
                        int m = prev[i];
                        prev[i] = (ushort)(m >= WSize ? m - WSize : 0);
                    }
                    more += WSize;
                }
                if (inPos >= input.Length)
                    return;
                int n = Math.Min(more, input.Length - inPos);
                Buffer.BlockCopy(input, inPos, window, strstart + lookahead, n);
                inPos += n;
                lookahead += n;
                if (lookahead >= MinMatch)
                {
                    insH = window[strstart];
                    insH = ((insH << HashShift) ^ window[strstart + 1]) & HashMask;
                }
            }
            while (lookahead < MinLookahead && inPos < input.Length);
        }

        int LongestMatch(int curMatch)
        {
            int chainLength = MaxChainLength;
            int scan = strstart;
            int bestLen = PrevLength;
            int niceMatch = NiceLength;
            int limit = strstart > MaxDist ? strstart - MaxDist : 0;
            byte scanEnd1 = window[scan + bestLen - 1];
            byte scanEnd = window[scan + bestLen];
            if ((uint)niceMatch > (uint)lookahead)
                niceMatch = lookahead;
            do
            {
                int match = curMatch;
                if (window[match + bestLen] != scanEnd || window[match + bestLen - 1] != scanEnd1
                    || window[match] != window[scan] || window[match + 1] != window[scan + 1])
                    continue;
                // scan[2] == match[2] is assumed (equal hash keys, HASH_BITS >= 8), as in zlib
                int len = 3;
                while (len < MaxMatch && window[scan + len] == window[match + len])
                    ++len;
                if (len > bestLen)
                {
                    matchStart = curMatch;
                    bestLen = len;
                    if (len >= niceMatch)
                        break;
                    scanEnd1 = window[scan + bestLen - 1];
                    scanEnd = window[scan + bestLen];
                }
            }
            while ((curMatch = prev[curMatch & WMask]) > limit && --chainLength != 0);
            return (uint)bestLen <= (uint)lookahead ? bestLen : lookahead;
        }

        void FlushBlock(bool eof)
        {
            FlushBlockTrees(blockStart >= 0 ? blockStart : -1, strstart - blockStart, eof);
            blockStart = strstart;
            if (outPos >= cap)
                failed = true;   // flush_pending left avail_out == 0: deflate returns Z_OK, not Z_STREAM_END
        }

        // ---- trees.c ------------------------------------------------------------------------------------------------------------------

        void InitBlock()
        {
            for (int n = 0; n < LCodes; ++n) dynL.Fc[n] = 0;
            for (int n = 0; n < DCodes; ++n) dynD.Fc[n] = 0;
            for (int n = 0; n < BlCodes; ++n) blTree.Fc[n] = 0;
            dynL.Fc[EndBlock] = 1;
            optLen = staticLen = 0;
            lastLit = 0;
        }

        /// <summary>_tr_tally: one literal (dist 0, lc = the byte) or one match (dist, lc = length - 3); true when the block is full.</summary>
        bool Tally(int dist, int lc)
        {
            dBuf[lastLit] = (ushort)dist;
            lBuf[lastLit++] = (byte)lc;
            if (dist == 0)
            {
                ++dynL.Fc[lc];
            }
            else
            {
                --dist;
                ++dynL.Fc[LengthCode[lc] + Literals + 1];
                ++dynD.Fc[DCodeOf(dist)];
            }
            return lastLit == LitBufSize - 1;
        }

        static int DCodeOf(int dist) => dist < 256 ? DistCode[dist] : DistCode[256 + (dist >> 7)];

        void FlushBlockTrees(int bufPos, int storedLen, bool eof)
        {
            BuildTree(lDesc);
            BuildTree(dDesc);
            int maxBlindex = BuildBlTree();
            long optLenb = (optLen + 3 + 7) >> 3;
            long staticLenb = (staticLen + 3 + 7) >> 3;
            if (staticLenb <= optLenb)
                optLenb = staticLenb;
            int e = eof ? 1 : 0;
            if (storedLen + 4 <= optLenb && bufPos >= 0)
            {
                SendBits((0 << 1) + e, 3);   // _tr_stored_block
                BiWindup();
                PutByte(storedLen & 0xff);
                PutByte((storedLen >> 8) & 0xff);
                PutByte(~storedLen & 0xff);
                PutByte((~storedLen >> 8) & 0xff);
                for (int i = 0; i < storedLen; ++i)
                    PutByte(window[bufPos + i]);
            }
            else if (staticLenb == optLenb)
            {
                SendBits((1 << 1) + e, 3);
                CompressBlock(StaticL, StaticD);
            }
            else
            {
                SendBits((2 << 1) + e, 3);
                SendAllTrees(lDesc.MaxCode + 1, dDesc.MaxCode + 1, maxBlindex + 1);
                CompressBlock(dynL, dynD);
            }
            InitBlock();
            if (eof)
                BiWindup();
        }

        void CompressBlock(Tree ltree, Tree dtree)
        {
            int lx = 0;
            if (lastLit != 0)
            {
                do
                {
                    int dist = dBuf[lx];
                    int lc = lBuf[lx++];
                    if (dist == 0)
                    {
                        SendBits(ltree.Fc[lc], ltree.Dl[lc]);
                    }
                    else
                    {
                        int code = LengthCode[lc];
                        SendBits(ltree.Fc[code + Literals + 1], ltree.Dl[code + Literals + 1]);
                        int extra = ExtraLBits[code];
                        if (extra != 0)
                        {
                            lc -= BaseLength[code];
                            SendBits(lc, extra);
                        }
                        --dist;
                        code = DCodeOf(dist);
                        SendBits(dtree.Fc[code], dtree.Dl[code]);
                        extra = ExtraDBits[code];
                        if (extra != 0)
                        {
                            dist -= BaseDist[code];
                            SendBits(dist, extra);
                        }
                    }
                }
                while (lx < lastLit);
            }
            SendBits(ltree.Fc[EndBlock], ltree.Dl[EndBlock]);
        }

        bool Smaller(Tree tree, int n, int m) =>
            tree.Fc[n] < tree.Fc[m] || (tree.Fc[n] == tree.Fc[m] && depth[n] <= depth[m]);

        void PqDownHeap(Tree tree, int k)
        {
            int v = heap[k];
            int j = k << 1;
            while (j <= heapLen)
            {
                if (j < heapLen && Smaller(tree, heap[j + 1], heap[j]))
                    ++j;
                if (Smaller(tree, v, heap[j]))
                    break;
                heap[k] = heap[j];
                k = j;
                j <<= 1;
            }
            heap[k] = v;
        }

        void GenBitLen(TreeDesc desc)
        {
            Tree tree = desc.Dyn;
            int maxCode = desc.MaxCode;
            Tree? stree = desc.Stat;
            int[] extra = desc.Extra;
            int baseIdx = desc.ExtraBase;
            int maxLength = desc.MaxLength;
            int h, n, m, bits, xbits, overflow = 0;
            for (bits = 0; bits <= MaxBits; ++bits)
                blCount[bits] = 0;
            tree.Dl[heap[heapMax]] = 0;
            for (h = heapMax + 1; h < HeapSize; ++h)
            {
                n = heap[h];
                bits = tree.Dl[tree.Dl[n]] + 1;
                if (bits > maxLength)
                {
                    bits = maxLength;
                    ++overflow;
                }
                tree.Dl[n] = (ushort)bits;
                if (n > maxCode)
                    continue;
                ++blCount[bits];
                xbits = 0;
                if (n >= baseIdx)
                    xbits = extra[n - baseIdx];
                int f = tree.Fc[n];
                optLen += (long)f * (bits + xbits);
                if (stree != null)
                    staticLen += (long)f * (stree.Dl[n] + xbits);
            }
            if (overflow == 0)
                return;
            do
            {
                bits = maxLength - 1;
                while (blCount[bits] == 0)
                    --bits;
                --blCount[bits];
                blCount[bits + 1] += 2;
                --blCount[maxLength];
                overflow -= 2;
            }
            while (overflow > 0);
            for (bits = maxLength; bits != 0; --bits)
            {
                n = blCount[bits];
                while (n != 0)
                {
                    m = heap[--h];
                    if (m > maxCode)
                        continue;
                    if (tree.Dl[m] != bits)
                    {
                        optLen += ((long)bits - tree.Dl[m]) * tree.Fc[m];
                        tree.Dl[m] = (ushort)bits;
                    }
                    --n;
                }
            }
        }

        void BuildTree(TreeDesc desc)
        {
            Tree tree = desc.Dyn;
            Tree? stree = desc.Stat;
            int elems = desc.Elems;
            int n, m, maxCode = -1, node;
            heapLen = 0;
            heapMax = HeapSize;
            for (n = 0; n < elems; ++n)
            {
                if (tree.Fc[n] != 0)
                {
                    heap[++heapLen] = maxCode = n;
                    depth[n] = 0;
                }
                else
                {
                    tree.Dl[n] = 0;
                }
            }
            while (heapLen < 2)
            {
                node = heap[++heapLen] = maxCode < 2 ? ++maxCode : 0;
                tree.Fc[node] = 1;
                depth[node] = 0;
                --optLen;
                if (stree != null)
                    staticLen -= stree.Dl[node];
            }
            desc.MaxCode = maxCode;
            for (n = heapLen / 2; n >= 1; --n)
                PqDownHeap(tree, n);
            node = elems;
            do
            {
                n = heap[1];
                heap[1] = heap[heapLen--];
                PqDownHeap(tree, 1);
                m = heap[1];
                heap[--heapMax] = n;
                heap[--heapMax] = m;
                tree.Fc[node] = (ushort)(tree.Fc[n] + tree.Fc[m]);
                depth[node] = (byte)((depth[n] >= depth[m] ? depth[n] : depth[m]) + 1);
                tree.Dl[n] = tree.Dl[m] = (ushort)node;
                heap[1] = node++;
                PqDownHeap(tree, 1);
            }
            while (heapLen >= 2);
            heap[--heapMax] = heap[1];
            GenBitLen(desc);
            GenCodes(tree, maxCode, blCount);
        }

        void ScanTree(Tree tree, int maxCode)
        {
            int prevlen = -1, curlen, nextlen = tree.Dl[0], count = 0, maxCount = 7, minCount = 4;
            if (nextlen == 0)
            {
                maxCount = 138;
                minCount = 3;
            }
            tree.Dl[maxCode + 1] = 0xffff;
            for (int n = 0; n <= maxCode; ++n)
            {
                curlen = nextlen;
                nextlen = tree.Dl[n + 1];
                if (++count < maxCount && curlen == nextlen)
                    continue;
                if (count < minCount)
                    blTree.Fc[curlen] += (ushort)count;
                else if (curlen != 0)
                {
                    if (curlen != prevlen)
                        ++blTree.Fc[curlen];
                    ++blTree.Fc[Rep3To6];
                }
                else if (count <= 10)
                    ++blTree.Fc[Repz3To10];
                else
                    ++blTree.Fc[Repz11To138];
                count = 0;
                prevlen = curlen;
                if (nextlen == 0) { maxCount = 138; minCount = 3; }
                else if (curlen == nextlen) { maxCount = 6; minCount = 3; }
                else { maxCount = 7; minCount = 4; }
            }
        }

        void SendCodeBl(int c) => SendBits(blTree.Fc[c], blTree.Dl[c]);

        void SendTree(Tree tree, int maxCode)
        {
            int prevlen = -1, curlen, nextlen = tree.Dl[0], count = 0, maxCount = 7, minCount = 4;
            if (nextlen == 0)
            {
                maxCount = 138;
                minCount = 3;
            }
            for (int n = 0; n <= maxCode; ++n)
            {
                curlen = nextlen;
                nextlen = tree.Dl[n + 1];
                if (++count < maxCount && curlen == nextlen)
                    continue;
                if (count < minCount)
                {
                    do { SendCodeBl(curlen); } while (--count != 0);
                }
                else if (curlen != 0)
                {
                    if (curlen != prevlen)
                    {
                        SendCodeBl(curlen);
                        --count;
                    }
                    SendCodeBl(Rep3To6);
                    SendBits(count - 3, 2);
                }
                else if (count <= 10)
                {
                    SendCodeBl(Repz3To10);
                    SendBits(count - 3, 3);
                }
                else
                {
                    SendCodeBl(Repz11To138);
                    SendBits(count - 11, 7);
                }
                count = 0;
                prevlen = curlen;
                if (nextlen == 0) { maxCount = 138; minCount = 3; }
                else if (curlen == nextlen) { maxCount = 6; minCount = 3; }
                else { maxCount = 7; minCount = 4; }
            }
        }

        int BuildBlTree()
        {
            ScanTree(dynL, lDesc.MaxCode);
            ScanTree(dynD, dDesc.MaxCode);
            BuildTree(blDesc);
            int maxBlindex;
            for (maxBlindex = BlCodes - 1; maxBlindex >= 3; --maxBlindex)
                if (blTree.Dl[BlOrder[maxBlindex]] != 0)
                    break;
            optLen += 3 * (maxBlindex + 1) + 5 + 5 + 4;
            return maxBlindex;
        }

        void SendAllTrees(int lcodes, int dcodes, int blcodes)
        {
            SendBits(lcodes - 257, 5);
            SendBits(dcodes - 1, 5);
            SendBits(blcodes - 4, 4);
            for (int rank = 0; rank < blcodes; ++rank)
                SendBits(blTree.Dl[BlOrder[rank]], 3);
            SendTree(dynL, lcodes - 1);
            SendTree(dynD, dcodes - 1);
        }
    }
}
