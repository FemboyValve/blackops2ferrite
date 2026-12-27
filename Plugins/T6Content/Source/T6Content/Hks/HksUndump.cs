using System.Collections.Concurrent;

namespace T6.Content.Hks;

/// <summary>
/// hks_Reader, <c>const char *(*)(lua_State *L, void *ud, size_t *size)</c>: the next block of the chunk as an address
/// in the current VM's memory (0 = no more data) and its size.
/// </summary>
internal delegate uint HksReaderFunction(uint L, uint ud, out uint size);

/// <summary>
/// The lua_Reader registry: a reader stored in VM memory (HksReader.readfn, hksi_lua_load's argument) is its t6mp
/// address, like every other function pointer (HksNatives); calling an address with no body is a loud trap.
/// </summary>
internal static class HksReaders
{
    static readonly ConcurrentDictionary<uint, (HksReaderFunction Function, string Name)> readers_ = new();

    public static void Register(uint t6mpAddress, HksReaderFunction fn, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(fn);
        if (t6mpAddress == 0)
            throw new ArgumentException("a reader address cannot be null", nameof(t6mpAddress));
        var existing = readers_.GetOrAdd(t6mpAddress, (fn, name ?? fn.Method.Name));
        if (existing.Function != fn)
            throw new InvalidOperationException($"t6mp {t6mpAddress:x8} is already registered as {existing.Name}");
    }

    public static HksReaderFunction Get(uint t6mpAddress) =>
        readers_.TryGetValue(t6mpAddress, out var e) ? e.Function
            : throw new HksTrapException(t6mpAddress, "call of a lua_Reader with no registered body");
}

// ============================================================================
// hks::BytecodeReader: the T6 compiled-chunk loader (C# transcription of hks_pc/hks_undump.cpp, t6mp.exe addresses in
// every banner), the load state's fixed-string pages the reader pins its strings in, the mode-0 instruction
// specialisation pass, and the lui_checksum_enabled CRC the RawFile reader feeds (hks_lib_package.cpp S9-CHECKSUM).
// tools/lui/hksdis.py is the offline model of the same format.
//
// The BytecodeReader itself is a C local of f_parser (00967a20) that the collector reaches through g+0xd0, so it lives
// in VM memory (the emulated C stack); HL.HksBytecodeReader / HL.HksReader are its layout.
// ============================================================================
internal static partial class Hks
{
    // t6mp .rdata literals the loader compares or substitutes BY ADDRESS (00460080).
    public const uint T6_str_EscLua = 0x00c8bfcc;        // "\x1bLua"
    public const uint T6_str_BinaryString = 0x00bdd7e8;  // "binary string"

    static uint RdU32(uint r, int field) => M.U32(r + (uint)field);
    static void WrU32(uint r, int field, uint v) => M.W32(r + (uint)field, v);

    // The "%s: %s in precompiled chunk" report every reader error pushes (0069dcc0 is the out-of-line copy).
    static void hks_readerError(uint br, ReadOnlySpan<byte> what) =>
        hks_pushfstring(RdU32(br, HL.HksBytecodeReader.L), "%s: %s in precompiled chunk"u8,
                        HksPrintfArg.CStr(RdU32(br, HL.HksBytecodeReader.name)), HksPrintfArg.Str(what));

    // ---------------------------------------------------------------------------
    // t6mp 00620e70: Reader::readBytes<1> (copying): serve from the buffered span, refill through the lua_Reader,
    // "unexpected end" when it runs dry. `r` is an HksReader in VM memory; `dst` any buffer.
    // ---------------------------------------------------------------------------
    static bool hks_readBytes(uint r, Span<byte> dst)
    {
        var m = M;
        uint n = (uint)dst.Length;
        int d = 0;
        uint avail = RdU32(r, HL.HksReader.avail);
        if (n <= avail)
        {
            uint p = RdU32(r, HL.HksReader.p);
            m.Bytes(p, (int)n).CopyTo(dst);
            WrU32(r, HL.HksReader.avail, avail - n);
            WrU32(r, HL.HksReader.p, p + n);
            WrU32(r, HL.HksReader.consumed, RdU32(r, HL.HksReader.consumed) + n);
            return true;
        }
        for (; ; )
        {
            if (n == 0)
                return true;
            uint chunk = RdU32(r, HL.HksReader.avail);
            if (chunk != 0)
            {
                if (n < chunk)
                    chunk = n;
                uint p = RdU32(r, HL.HksReader.p);
                m.Bytes(p, (int)chunk).CopyTo(dst[d..]);
                WrU32(r, HL.HksReader.avail, RdU32(r, HL.HksReader.avail) - chunk);
                WrU32(r, HL.HksReader.p, p + chunk);
                WrU32(r, HL.HksReader.consumed, RdU32(r, HL.HksReader.consumed) + chunk);
                d += (int)chunk;
                n -= chunk;
                if (n == 0)
                    return true;
            }
            uint np = HksReaders.Get(RdU32(r, HL.HksReader.readfn))(RdU32(r, HL.HksReader.L), RdU32(r, HL.HksReader.data), out uint sz);
            if (np == 0 || sz == 0)
                WrU32(r, HL.HksReader.eof, 1);
            else
            {
                WrU32(r, HL.HksReader.avail, sz);
                WrU32(r, HL.HksReader.p, np);
            }
            if (RdU32(r, HL.HksReader.eof) == 1)
                break;
        }
        hks_readerError(RdU32(r, HL.HksReader.owner), "unexpected end"u8);
        return false;
    }

    // t6mp 0067b140: Reader::readBytes<0> (skipping).
    static bool hks_skipBytes(uint r, uint n)
    {
        uint avail = RdU32(r, HL.HksReader.avail);
        if (n <= avail)
        {
            WrU32(r, HL.HksReader.p, RdU32(r, HL.HksReader.p) + n);
            WrU32(r, HL.HksReader.consumed, RdU32(r, HL.HksReader.consumed) + n);
            WrU32(r, HL.HksReader.avail, avail - n);
            return true;
        }
        for (; ; )
        {
            if (n == 0)
                return true;
            uint chunk = RdU32(r, HL.HksReader.avail);
            if (chunk != 0)
            {
                if (n < chunk)
                    chunk = n;
                WrU32(r, HL.HksReader.p, RdU32(r, HL.HksReader.p) + chunk);
                WrU32(r, HL.HksReader.consumed, RdU32(r, HL.HksReader.consumed) + chunk);
                n -= chunk;
                WrU32(r, HL.HksReader.avail, RdU32(r, HL.HksReader.avail) - chunk);
                if (n == 0)
                    return true;
            }
            uint np = HksReaders.Get(RdU32(r, HL.HksReader.readfn))(RdU32(r, HL.HksReader.L), RdU32(r, HL.HksReader.data), out uint sz);
            if (np == 0 || sz == 0)
                WrU32(r, HL.HksReader.eof, 1);
            else
            {
                WrU32(r, HL.HksReader.avail, sz);
                WrU32(r, HL.HksReader.p, np);
            }
            if (RdU32(r, HL.HksReader.eof) == 1)
                break;
        }
        hks_readerError(RdU32(r, HL.HksReader.owner), "unexpected end"u8);
        return false;
    }

    static void hks_swap4(Span<byte> b)
    {
        (b[0], b[3]) = (b[3], b[0]);
        (b[1], b[2]) = (b[2], b[1]);
    }

    // t6mp 0059f950: read a 4-byte int with the endian swap. The value is written even when the read fails (callers
    // pass a pre-zeroed local).
    static bool hks_readInt(uint r, ref int value)
    {
        Span<byte> b = stackalloc byte[4];
        BitConverter.TryWriteBytes(b, value);
        bool ok = hks_readBytes(r, b);
        if (ok && RdU32(r, HL.HksReader.swapEndian) != 0)
            hks_swap4(b);
        value = BitConverter.ToInt32(b);
        return ok;
    }

    // t6mp 004aa910: read `n` bytes of `elem`-sized items with the endian swap.
    static bool hks_readBlock(uint r, Span<byte> dst, uint elem)
    {
        if (!hks_readBytes(r, dst))
            return false;
        if (RdU32(r, HL.HksReader.swapEndian) != 0)
        {
            switch (elem)
            {
                case 1:
                    break;
                case 2:
                    for (int k = 0; k + 1 < dst.Length; k += 2)
                        (dst[k], dst[k + 1]) = (dst[k + 1], dst[k]);
                    break;
                case 4:
                    for (int k = 0; k + 3 < dst.Length; k += 4)
                        hks_swap4(dst[k..]);
                    break;
                case 8:
                    for (int k = 0; k + 7 < dst.Length; k += 8)
                        dst.Slice(k, 8).Reverse();
                    break;
                default:
                    hks_readerError(RdU32(r, HL.HksReader.owner), "bad size"u8);
                    return false;
            }
        }
        return true;
    }

    // t6mp 00513580: read a size_t-sized value (4 or 8 bytes per the header; the low word is kept).
    static bool hks_readSizeT(uint r, out uint value)
    {
        Span<byte> v = stackalloc byte[8];
        v.Clear();
        uint size = RdU32(r, HL.HksReader.sizeofSizeT);
        bool ok = hks_readBlock(r, v[..(int)size], size);
        value = BitConverter.ToUInt32(v);
        return ok;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00452760: the load state's fixed-string list (this = g->loadStateList, hksi_lua_load's 0x94-byte block:
    // +0 L, +8 cursor, +0xc the inline 32-entry page, +0x8c its link, +0x90 the current page). A string not yet in a
    // reader's list is stored at the cursor and flagged 0x40000000; a full page (the last slot, page+0x7c, just filled)
    // chains a new 0x84-byte page (category 0x1f, link at +0x80). RETAIL FIX: the reference only sets the flag.
    // ---------------------------------------------------------------------------
    public static void hks_loadStateAddFixedString(uint st, uint str)
    {
        var m = M;
        if ((m.U32(str + HL.HksString.lenflags) & HKS_STR_INREADER) != 0)
            return;
        uint cursor = m.U32(st + 8);
        m.W32(cursor, str);
        m.W32(str + HL.HksString.lenflags, m.U32(str + HL.HksString.lenflags) | HKS_STR_INREADER);
        if (cursor == m.U32(st + 0x90) + 0x7c)
        {
            uint page = hksM_alloc(m.U32(st), 0x84, 0x1f);
            m.W32(page + 0x80, m.U32(st + 0x90));
            m.W32(st + 0x90, page);
            m.W32(st + 8, page);
        }
        else
            m.W32(st + 8, cursor + 4);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00687080: release the load state's fixed-string pages (hksi_lua_load 00688860 calls it before freeing the
    // block): every listed string loses 0x40000000 and, while the collector is in states 2..4, a non-fixed string is
    // marked; every chained page is freed (the inline page, link 0, is part of the block).
    // ---------------------------------------------------------------------------
    public static void hks_loadStateRelease(uint st)
    {
        var m = M;
        uint L = m.U32(st);
        void Unpin(uint slot)
        {
            uint s = m.U32(slot);
            m.W32(s + HL.HksString.lenflags, m.U32(s + HL.HksString.lenflags) & 0xbfffffffu);
            int state = m.I32(L_G(L) + HL.global_State.gc + HL.HksGarbageCollector.state);
            if (state > 1 && state <= 4 && (m.U32(s + HL.HksString.lenflags) & HKS_STR_FIXED) == 0)
                m.W32(s, m.U32(s) | 1);
        }
        for (uint slot = m.U32(st + 8) - 4; slot >= m.U32(st + 0x90); slot -= 4)
            Unpin(slot);
        uint current = m.U32(st + 0x90);
        uint page = m.U32(current + 0x80);
        if (page == 0)
            return;
        hksM_free(L, current, 0x84, 0x1f);
        while (page != 0)
        {
            for (uint slot = page; slot < page + 0x80; slot += 4)
                Unpin(slot);
            uint next = m.U32(page + 0x80);
            if (next != 0)
                hksM_free(L, page, 0x84, 0x1f);
            page = next;
        }
    }

    // t6mp 006b48f0: intern a string read from the chunk and pin it in the load state's fixed-string list while the
    // load runs (00452760 on g->loadStateList, strt+0xc) unless it is already fixed.
    static uint hks_readerString(uint L, ReadOnlySpan<byte> s)
    {
        uint str = hksS_intern(L, 0, s, hks_hashstring(s));
        if ((M.U32(str + HL.HksString.lenflags) & HKS_STR_FIXED) == 0)
            hks_loadStateAddFixedString(M.U32(L_G(L) + HL.global_State.strt + 0xc), str);
        return str;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005327b0: read a length-prefixed string (length includes the NUL); 0 => NULL. The scratch buffer
    // (reader+0x24, category 0xc) grows to size + 0x10.
    // ---------------------------------------------------------------------------
    static bool hks_readString(uint r, out uint str)
    {
        var m = M;
        str = 0;
        bool ok = hks_readSizeT(r, out uint size);
        if (ok && size == 0)
            return true;
        uint L = RdU32(r, HL.HksReader.L);
        if (RdU32(r, HL.HksReader.strbufSize) < size)
        {
            uint old = RdU32(r, HL.HksReader.strbuf);
            if (old != 0)
                hksM_free(L, old, RdU32(r, HL.HksReader.strbufSize), 0xc);
            WrU32(r, HL.HksReader.strbufSize, size + 0x10);
            WrU32(r, HL.HksReader.strbuf, hksM_alloc(L, size + 0x10, 0xc));
        }
        if (!ok)
            return false;
        uint buf = RdU32(r, HL.HksReader.strbuf);
        if (!hks_readBytes(r, m.Bytes(buf, (int)size)))
            return false;
        str = hks_readerString(L, m.Bytes(buf, (int)(size - 1)));
        return true;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004b0380: read the constant vector (category 6, 8 bytes per entry; tags 0 nil, 1 bool, 2 light userdata
    // (compiler setting 3 bit 0 only), 3 float32 bits, 4 string). RETAIL FIX: the light-userdata refusal pushes its
    // message and CONTINUES with the next constant (the slot stays nil); the tag byte of a failed read is the previous
    // one (initially the low byte of the proto argument slot).
    // ---------------------------------------------------------------------------
    static bool hks_readConstants(uint br, uint p)
    {
        var m = M;
        uint r = br + HL.HksBytecodeReader.code;
        uint L = RdU32(br, HL.HksBytecodeReader.L);
        int n = 0;
        bool ok = hks_readInt(r, ref n);
        m.W32(p + HL.HksProto.sizek, n);
        if (!ok || n == 0)
        {
            m.W32(p + HL.HksProto.k, 0u);
            return ok;
        }
        uint k = hksM_alloc(L, (uint)n * 8, 6);
        m.W32(p + HL.HksProto.k, k);
        m.Fill(k, 0, n * 8);
        // The tag byte is read into the low byte of the proto argument's stack slot, which the bool / string / light
        // userdata cases also read into (so after a failed read the switch sees the slot's previous low byte).
        Span<byte> slot = stackalloc byte[4];
        BitConverter.TryWriteBytes(slot, p);
        for (uint i = 0; i < (uint)m.I32(p + HL.HksProto.sizek); ++i)
        {
            uint o = m.U32(p + HL.HksProto.k) + i * 8;
            ok = ok && hks_readBytes(r, slot[..1]);
            switch (slot[0])
            {
                case 0:
                    m.W32(o, HKS_TNIL);
                    break;
                case 1:
                    ok = ok && hks_readBytes(r, slot[..1]);
                    m.W32(o + 4, (uint)slot[0]);
                    m.W32(o, HKS_TBOOLEAN);
                    break;
                case 2:
                    if ((m.U32(RdU32(br, HL.HksBytecodeReader.compilerSettings) + 0xc) & 1) == 0)
                    {
                        hks_readerError(br, "lightuserdata constant without lightuserdata int literals enabled"u8);
                        break;
                    }
                    {
                        uint v = 0;
                        if (ok)
                            ok = hks_readSizeT(r, out v);
                        BitConverter.TryWriteBytes(slot, v);
                        m.W32(o + 4, v);
                        m.W32(o, HKS_TLIGHTUSERDATA);
                    }
                    break;
                case 3:
                {
                    int v = 0;
                    ok = ok && hks_readInt(r, ref v);
                    m.W32(o + 4, v);
                    m.W32(o, HKS_TNUMBER);
                    break;
                }
                case 4:
                {
                    uint s = 0;
                    ok = ok && hks_readString(r, out s);
                    BitConverter.TryWriteBytes(slot, s);
                    m.W32(o + 4, s);
                    m.W32(o, HKS_TSTRING);
                    break;
                }
                default:
                    hks_readerError(br, "bad constant"u8);
                    return false;
            }
            if (!ok)
                return false;
        }
        return ok;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0069e7c0: read the debug block (linedefined, lastlinedefined, source, name, lineinfo, locvars, upvalue
    // names) into one 0x28 + data allocation. The reader used is the debug stream when it has a read function, else the
    // chunk stream. Retail's PC debug stream (006443f0) serves a zero size, so this runs only for a chunk that carries
    // an inline debug block (a debug word >= 2).
    // ---------------------------------------------------------------------------
    static bool hks_readDebug(uint br, uint d, uint source)
    {
        var m = M;
        uint L = RdU32(br, HL.HksBytecodeReader.L);
        uint r = RdU32(br, HL.HksBytecodeReader.debug + HL.HksReader.readfn) != 0
            ? br + HL.HksBytecodeReader.debug : br + HL.HksBytecodeReader.code;
        uint area = d + 0x28;
        int v = 0;
        if (!hks_readInt(r, ref v)) return false;
        m.W32(d + HL.HksProtoDebug.linedefined, v);
        v = 0;
        if (!hks_readInt(r, ref v)) return false;
        m.W32(d + HL.HksProtoDebug.lastlinedefined, v);
        if (!hks_readString(r, out uint src)) return false;
        m.W32(d + HL.HksProtoDebug.source, src);
        if (src == 0)
            m.W32(d + HL.HksProtoDebug.source, source != 0 ? source : hksS_newlstr(L, "?"u8));
        if (!hks_readString(r, out uint name)) return false;
        m.W32(d + HL.HksProtoDebug.name, name);
        int n = 0;
        if (!hks_readInt(r, ref n)) return false;
        m.W32(d + HL.HksProtoDebug.sizelineinfo, n);
        if (n != 0)
        {
            m.W32(d + HL.HksProtoDebug.lineinfo, area);
            if (!hks_readBlock(r, m.Bytes(area, n * 4), 4)) return false;
            area += (uint)n * 4;
        }
        n = 0;
        if (!hks_readInt(r, ref n)) return false;
        m.W32(d + HL.HksProtoDebug.sizelocvars, n);
        if (n != 0)
        {
            m.W32(d + HL.HksProtoDebug.locvars, area);
            for (int i = 0; i < n; ++i)
            {
                uint lv = area + (uint)i * 12;
                if (!hks_readString(r, out uint lname)) return false;
                m.W32(lv, lname);
                int startpc = 0, endpc = 0;
                if (!hks_readInt(r, ref startpc)) return false;
                m.W32(lv + 4, startpc);
                if (!hks_readInt(r, ref endpc)) return false;
                m.W32(lv + 8, endpc);
            }
            area += (uint)n * 12;
        }
        n = 0;
        if (!hks_readInt(r, ref n)) return false;
        m.W32(d + HL.HksProtoDebug.sizeupvalnames, n);
        if (n > 0)
        {
            m.W32(d + HL.HksProtoDebug.upvalnames, area);
            for (int i = 0; i < n; ++i)
            {
                if (!hks_readString(r, out uint uname)) return false;
                m.W32(area + (uint)i * 4, uname);
            }
        }
        return true;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006c9d90: read one function prototype (recursively its children). RETAIL FIX (vs the reference):
    //   * the header fields are stored even when an earlier read failed; after a failure the remaining header reads
    //     are skipped but the debug word is still read;
    //   * debug word 1 = the T6 per-function hash follows; any other nonzero word is the SIZE of an inline debug block
    //     (0x25) read by 0069e7c0; 0 consults the debug stream, whose nonzero word does the same;
    //   * "code too deep" leaves the depth incremented.
    // Sharing modes 1/2 (code kept in the chunk buffer, 004339d0 / 0044fab0) are not reachable from LUI (f_parser
    // refuses shared bytecode in execute mode 0) and are loud traps.
    // ---------------------------------------------------------------------------
    static bool hks_readFunction(uint br, uint p, uint source)
    {
        var m = M;
        uint r = br + HL.HksBytecodeReader.code;
        uint L = RdU32(br, HL.HksBytecodeReader.L);
        int depth = m.I32(br + HL.HksBytecodeReader.depth) + 1;
        m.W32(br + HL.HksBytecodeReader.depth, depth);
        if ((uint)depth > 0x80)
        {
            hks_readerError(br, "code too deep"u8);
            return false;
        }
        int sharing = m.I32(RdU32(br, HL.HksBytecodeReader.compilerSettings) + 8);
        int v = 0;
        bool ok = hks_readInt(r, ref v);
        m.W16(p + HL.HksProto.nups, (ushort)v);
        if (ok)
            ok = hks_readInt(r, ref v);
        m.W8(p + HL.HksProto.numparams, (byte)v);
        if (ok)
        {
            Span<byte> b = [m.U8(p + HL.HksProto.is_vararg)];
            ok = hks_readBytes(r, b);
            m.W8(p + HL.HksProto.is_vararg, b[0]);
        }
        if (sharing == 1)
            m.W8(p + HL.HksProto.is_vararg, (byte)(m.U8(p + HL.HksProto.is_vararg) | 8));
        else if (sharing == 2)
            m.W8(p + HL.HksProto.is_vararg, (byte)(m.U8(p + HL.HksProto.is_vararg) | 0x18));
        if (ok)
            ok = hks_readInt(r, ref v);
        m.W16(p + HL.HksProto.maxstacksize, (ushort)v);
        uint sizecode = 0;
        if (ok)
            ok = hks_readSizeT(r, out sizecode);
        m.W32(p + HL.HksProto.sizecode, sizecode);
        m.W32(p + HL.HksProto.code, 0u);
        bool constantsOk = false;
        if (ok)
        {
            bool codeOk = true;
            if (sizecode != 0)
            {
                if (sharing == 0)
                {
                    uint code = hksM_alloc(L, sizecode * 4, 0xa);
                    m.W32(p + HL.HksProto.code, code);
                    // align the stream to 4 (the bytes read into a scratch local are discarded, the result ignored)
                    uint consumed = RdU32(r, HL.HksReader.consumed);
                    uint pad = ((consumed + 3) & ~3u) - consumed;
                    Span<byte> scratch = stackalloc byte[4];
                    hks_readBytes(r, scratch[..(int)pad]);
                    codeOk = hks_readBytes(r, m.Bytes(code, (int)(sizecode * 4)));
                    if (codeOk && RdU32(r, HL.HksReader.swapEndian) != 0)
                        for (uint i = 0; i < sizecode; ++i)
                            hks_swap4(m.Bytes(code + i * 4, 4));
                }
                else if (sharing == 1 || sharing == 2)
                    throw new HksTrapException(sharing == 1 ? 0x004339d0u : 0x0044fab0u,
                                               "bytecode sharing modes 1/2 (code kept in the chunk buffer) are not transcribed");
            }
            if (codeOk)
                constantsOk = hks_readConstants(br, p);
        }
        // 006ca034: the debug word
        ok = constantsOk;
        int dbg = 0;
        hks_readInt(r, ref dbg);
        if (dbg == 1)
        {
            int h = dbg;
            hks_readInt(r, ref h);
            m.W32(p + HL.HksProto.hash, h);
            dbg = 0;
        }
        if (dbg == 0 && RdU32(br, HL.HksBytecodeReader.debug + HL.HksReader.readfn) != 0)
            hks_readInt(br + HL.HksBytecodeReader.debug, ref dbg);
        if (dbg != 0)
        {
            uint d = hksM_alloc(L, (uint)dbg, 0x25);
            m.W32(p + HL.HksProto.debug, d);
            m.Fill(d, 0, 0x28);
            ok = ok && hks_readDebug(br, d, source);
        }
        if (!ok)
        {
            m.W32(br + HL.HksBytecodeReader.depth, m.I32(br + HL.HksBytecodeReader.depth) - 1);
            return false;
        }
        int nprotos = 0;
        if (!hks_readInt(r, ref nprotos))
        {
            m.W32(br + HL.HksBytecodeReader.depth, m.I32(br + HL.HksBytecodeReader.depth) - 1);
            return false;
        }
        bool result = true;
        if (nprotos > 0)
        {
            uint protos = hksM_alloc(L, (uint)nprotos * 4, 0xb);
            m.W32(p + HL.HksProto.p, protos);
            m.Fill(protos, 0, nprotos * 4);
            for (int i = 0; i < nprotos && result; ++i)
            {
                uint child = hksF_newproto(L);
                m.W32(m.U32(p + HL.HksProto.p) + (uint)i * 4, child);
                m.W32(p + HL.HksProto.sizep, i + 1);
                uint debug = m.U32(p + HL.HksProto.debug);
                result = hks_readFunction(br, child, debug != 0 ? m.U32(debug + HL.HksProtoDebug.source) : 0);
            }
        }
        m.W32(br + HL.HksBytecodeReader.depth, m.I32(br + HL.HksBytecodeReader.depth) - 1);
        return result;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00460080: BytecodeReader::readBytecode(name). Pushes a scratch table (the reader's stack root), validates the
    // 14-byte header (1B 4C 75 61 | 51 | 0D | 01 | 04 04|08 04 04 | 00 | 00), the compatibility bits and sharing mode,
    // the 13 numbered type-name records, then reads the root prototype. `br` is the reader in VM memory, `name` the
    // chunk name's address. RETAIL FIX: the "\x1bLua" test is a pointer comparison with the literal at 00c8bfcc; the
    // compatibility-bit report is "Header mismatch ... differ:" plus the differing setting names (0066dcb0), not a
    // formatted message; the type-record length is not bounds-checked by retail (a length over the 0x20-byte local
    // would smash its stack: a trap here).
    // ---------------------------------------------------------------------------
    static readonly string[] hks_typeRecords =
    [
        "TNIL", "TBOOLEAN", "TLIGHTUSERDATA", "TNUMBER", "TSTRING", "TTABLE", "TFUNCTION",
        "TUSERDATA", "TTHREAD", "TIFUNCTION", "TCFUNCTION", "TUI64", "TSTRUCT",
    ];

    public static bool hks_BytecodeReader_readBytecode(uint br, uint name)
    {
        var m = M;
        uint L = RdU32(br, HL.HksBytecodeReader.L);
        uint r = br + HL.HksBytecodeReader.code;
        uint dbgr = br + HL.HksBytecodeReader.debug;
        uint t = hksH_new(L, 0, 0);
        L_push(L, HksObject.Of(HKS_TTABLE, t));
        m.W32(br + HL.HksBytecodeReader.stackIndex, (int)(L_top(L) - m.U32(L + HL.lua_State.@base)) >> 3);
        if (name == T6_str_EscLua)
            name = T6_str_BinaryString;
        m.W32(br + HL.HksBytecodeReader.name, name);
        Span<byte> hdr = stackalloc byte[0x20];
        bool ok = hks_readBytes(r, hdr[..0xe]);
        if (ok)
        {
            bool valid = hdr[0] == 0x1b && hdr[1] == 'L' && hdr[2] == 'u' && hdr[3] == 'a' && hdr[4] == 0x51;
            m.W8(br + HL.HksBytecodeReader.formatByte, hdr[5]);
            valid = valid && hdr[5] == 0x0d;
            uint swap = hdr[6] != 1 ? 1u : 0u;
            WrU32(r, HL.HksReader.swapEndian, swap);
            WrU32(dbgr, HL.HksReader.swapEndian, swap);
            valid = valid && hdr[7] == 4 && (hdr[8] == 4 || hdr[8] == 8);
            WrU32(r, HL.HksReader.sizeofSizeT, (uint)(sbyte)hdr[8]);
            WrU32(dbgr, HL.HksReader.sizeofSizeT, (uint)(sbyte)hdr[8]);
            ok = false;
            if (valid && hdr[9] == 4 && hdr[10] == 4 && hdr[11] == 0)
            {
                int sharing = m.I32(RdU32(br, HL.HksBytecodeReader.compilerSettings) + 8);
                if (hdr[12] != 0)
                {
                    hks_pushCompatibilityErrorString(L, hdr[12]);   // 0066dcb0
                    return false;
                }
                if (sharing == 2)
                {
                    if (hdr[13] != 1)
                    {
                        hks_pushstring(L, "Attempting to load non-ref bytecode in BYTECODE_REFERENCED mode."u8);   // 00bfcef0
                        return false;
                    }
                }
                else if (sharing == 0 || sharing == 1)
                {
                    if (hdr[13] != 0)
                    {
                        hks_pushstring(L, "Attempting to load ref bytecode in non-referenced mode."u8);   // 00c236b4
                        return false;
                    }
                    if (sharing == 1 && swap != 0)
                    {
                        hks_pushstring(L, "Attempting to load inplace bytecode dumped with wrong endianess."u8);   // 00c18190
                        return false;
                    }
                }
                ok = true;
            }
            // the 13 type records: {int id, int len, name}; the count first
            int count = 0;
            ok = ok && hks_readInt(r, ref count) && count == 13;
            for (int i = 0; i < 13 && ok; ++i)
            {
                int id = 0, len = 0;
                ok = hks_readInt(r, ref id) && id == i;
                ok = ok && hks_readInt(r, ref len);
                if (ok && ((uint)len > 0x20 || len == 0))
                    throw new HksTrapException(0x00460080, $"type record length {len} overflows readBytecode's 0x20-byte local");
                ok = ok && hks_readBytes(r, hdr[..len]) && hdr[len - 1] == 0;
                if (ok)
                {
                    var text = hdr[..len];
                    int z = text.IndexOf((byte)0);
                    ok = System.Text.Encoding.ASCII.GetString(text[..z]) == hks_typeRecords[i];
                }
            }
            if (ok)
            {
                uint root = hksF_newproto(L);
                m.W32(br + HL.HksBytecodeReader.root, root);
                return hks_readFunction(br, root, 0);
            }
        }
        hks_pushlstring(L, "Header mismatch when loading bytecode."u8);   // 00bd8cd4, 0x26
        return false;
    }

    // t6mp 0066dcb0: hks::pushCompatibilityErrorString: the 0x4b-byte "Header mismatch ... differ:" (00c68590), one
    // piece per set bit (0x01 GETGLOBAL_MEMOIZATION, 0x02 STRUCTURE_EXTENSION_ON, 0x04 SELF, 0x08 WITHDOUBLES, 0x10
    // WITHNATIVEINT), concatenated.
    static void hks_pushCompatibilityErrorString(uint L, byte bits)
    {
        hks_pushlstring(L, "Header mismatch when loading bytecode. The following build settings differ:"u8);
        int n = 1;
        if ((bits & 1) != 0) { hks_pushlstring(L, " HKS_GETGLOBAL_MEMOIZATION"u8); n = 2; }
        if ((bits & 2) != 0) { hks_pushlstring(L, " HKS_STRUCTURE_EXTENSION_ON"u8); ++n; }
        if ((bits & 4) != 0) { hks_pushlstring(L, " HKS_SELF"u8); ++n; }
        if ((bits & 8) != 0) { hks_pushlstring(L, " HKS_WITHDOUBLES"u8); ++n; }
        if ((bits & 0x10) != 0) { hks_pushlstring(L, " HKS_WITHNATIVEINT"u8); ++n; }
        hks_concat(L, n);
    }

    // =============================================================================================================
    // The mode-0 specialisation pass (00967530 / 0042f450). f_parser's bytecode branch does not run it (compiled
    // RawFiles already carry their R1 forms and the interpreter self-specialises); it follows a source compile.
    // =============================================================================================================

    // t6mp 0104f670: the opcode-info table (mode, useRA, bmode, cmode, makeR1, useR1, r1). Only the fields the
    // specialisation pass reads are kept. mode 0 ABC, 1 ABx, 2 AsBx; b/cmode 0 N, 1 U, 2 UK, 3 R, 4 RK, 5 K; useR1 1 R1A,
    // 2 R1B; r1 = the R1 variant or 92 (none).
    public readonly record struct HksOpInfo(byte mode, byte useRA, byte bmode, byte cmode, byte makeR1, byte useR1, byte r1);

    public static readonly HksOpInfo[] hks_opinfo =
    [
        new(0,1,3,5,1,0,73), new(0,1,0,1,0,0,71), new(0,1,1,1,0,0,69), new(0,1,1,1,0,0,92), new(0,0,4,4,0,0,92), new(0,0,4,4,0,0,92),
        new(1,1,5,1,1,0,92), new(0,1,3,0,1,0,92), new(0,1,3,4,1,0,92), new(0,1,1,0,0,0,92), new(0,1,3,4,0,0,92), new(0,1,3,4,0,0,92),
        new(0,1,3,4,0,0,92), new(0,1,1,1,0,0,92), new(0,1,0,1,0,0,92), new(0,1,5,4,0,0,74), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92),
        new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,1,1,0,0,68), new(0,1,1,1,0,0,92),
        new(0,1,1,1,0,0,92), new(1,1,5,0,0,0,92), new(0,1,3,0,0,0,92), new(1,1,5,0,0,0,92), new(2,0,2,0,0,0,92), new(0,1,1,1,0,0,92),
        new(0,1,1,1,0,0,92), new(0,1,1,1,0,0,92), new(0,1,1,1,0,0,92), new(0,1,1,1,0,0,92), new(0,1,1,1,0,0,92), new(0,1,1,1,0,0,92),
        new(0,1,1,1,0,0,92), new(0,1,1,1,0,0,92), new(0,1,1,0,1,0,92), new(0,1,1,0,0,0,70), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92),
        new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92),
        new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,4,4,0,0,92), new(0,1,1,1,1,0,92), new(0,1,3,0,0,0,92),
        new(0,1,3,0,0,0,72), new(0,1,3,0,0,0,92), new(0,0,4,4,0,0,92), new(0,0,4,4,0,0,92), new(0,0,4,4,0,0,92), new(0,0,4,4,0,0,92),
        new(0,1,1,1,0,0,92), new(0,1,3,1,0,0,92), new(2,1,2,0,0,0,92), new(2,1,2,0,0,0,92), new(0,1,1,2,0,0,92), new(0,1,0,0,0,0,92),
        new(1,1,1,0,0,0,92), new(0,1,1,0,0,0,92), new(0,0,1,1,0,1,92), new(0,0,1,1,0,1,92), new(0,1,1,0,1,1,92), new(0,1,0,1,0,1,92),
        new(0,1,3,0,0,2,92), new(0,1,3,5,1,2,92), new(0,1,5,4,0,1,92), new(0,1,1,1,1,0,92), new(1,0,2,0,0,0,92), new(0,1,0,1,0,0,92),
        new(0,1,1,4,0,0,92), new(0,1,1,4,0,0,92), new(0,1,1,3,0,0,92), new(0,1,1,4,0,0,92), new(1,1,1,0,0,0,92), new(1,1,1,0,0,0,92),
        new(0,1,3,1,0,0,92), new(0,1,3,1,0,0,92), new(0,1,3,1,0,0,92), new(0,1,3,1,0,0,92), new(0,1,3,5,1,0,92), new(1,1,1,0,0,0,92),
        new(0,1,3,1,0,0,92), new(1,1,5,1,1,0,92),
    ];

    // t6mp 00688360: hks::SET_INSN_OPCODE_CHECKED. When the CURRENT opcode is ABC with an RK/UK B operand, bit 25 (the
    // _BK bit of a paired opcode) is preserved from the original instruction.
    public static uint hks_replace_opcode(uint ins, int newop)
    {
        var cur = hks_opinfo[ins >> 25];
        if (cur.mode == 0 && (cur.bmode == 4 || cur.bmode == 2))
            return (((uint)newop << 25 ^ ins) & 0x3ffffff) ^ ((uint)newop << 25);
        return (ins & 0x1ffffff) | ((uint)newop << 25);
    }

    // t6mp 00959f60: mark jump targets (1 = the instruction is entered by a jump or follows a test/call that reads a
    // result). `code` / `marks` are addresses of n-word arrays.
    static void hks_mark_jump_targets(uint code, int n, uint marks)
    {
        var m = M;
        for (int i = 0; i < n; ++i)
            m.W32(marks + (uint)i * 4, 0u);
        for (int i = 0; i < n; ++i)
        {
            uint ins = m.U32(code + (uint)i * 4);
            switch (ins >> 25)
            {
                case 1: case 4: case 5: case 0xe: case 0x38: case 0x39: case 0x3a: case 0x3b: case 0x3d:
                    m.W32(marks + (uint)(i + 1) * 4, 1u);
                    m.W32(marks + (uint)(i + 2) * 4, 1u);
                    break;
                case 0xd:
                    if ((ins >> 8 & 0xff) != 0)
                    {
                        m.W32(marks + (uint)(i + 1) * 4, 1u);
                        m.W32(marks + (uint)(i + 2) * 4, 1u);
                    }
                    break;
                case 0x1c: case 0x3e: case 0x3f:
                    m.W32(marks + (uint)(i + 1) * 4, 1u);
                    m.W32(marks + (uint)((int)(ins >> 8 & 0x1ffff) + i - 0xfffe) * 4, 1u);
                    break;
            }
        }
    }

    // t6mp 0042f450: the mode-0 specialisation pass over one prototype's code: GETTABLE with a constant string key ->
    // GETTABLE_S (else the generic form), SETTABLE/_BK with a constant string key -> SETTABLE_S(_BK), CALL -> CALL_I,
    // TAILCALL -> TAILCALL_I; then every instruction whose result register is the A (R1A) or B (R1B) operand of the
    // next non-jump-target instruction is rewritten to that instruction's R1 variant.
    static void hks_specialise_code(uint L, uint k, uint code, int n)
    {
        var m = M;
        for (int i = 0; i < n; ++i)
        {
            uint at = code + (uint)i * 4;
            uint ins = m.U32(at);
            if ((byte)(ins >> 25) == 0xc)                                   // GETTABLE
            {
                uint c = ins >> 8 & 0x1ff;
                if (c < 0x100 || (m.U32(k + (c & 0xff) * 8) & 0xf) != HKS_TSTRING)
                    ins = hks_replace_opcode(ins, 10);
                else
                    ins = (ins & 0x1fe00ff) | ((c & 0xff) << 8);
                m.W32(at, ins);
            }
            ins = m.U32(at);
            byte op = (byte)(ins >> 25);
            if (op == 0x14 || op == 0x15)                                   // SETTABLE / SETTABLE_BK
            {
                uint b = ins >> 17 & 0x1ff;
                if (b < 0x100 || (m.U32(k + (b & 0xff) * 8) & 0xf) != HKS_TSTRING)
                    ins = hks_replace_opcode(ins, 0x10);
                else
                    ins = (((b & 0xff) | 0xf00) << 17) | (ins & 0xff) | (ins & 0x1ff00);
                m.W32(at, ins);
            }
            if ((byte)(m.U32(at) >> 25) == 0x1e)                            // CALL -> CALL_I
                m.W32(at, hks_replace_opcode(m.U32(at), 2));
            if ((byte)(m.U32(at) >> 25) == 0x25)                            // TAILCALL -> TAILCALL_I
                m.W32(at, hks_replace_opcode(m.U32(at), 0x16));
        }
        uint marks = hksM_alloc(L, (uint)n * 4, 0x22);
        hks_mark_jump_targets(code, n, marks);
        for (int i = 0; i < n; ++i)
        {
            if (i > 0 && m.U32(marks + (uint)i * 4) == 0)
            {
                int j = i;
                byte prevop = (byte)(m.U32(code + (uint)(j - 1) * 4) >> 24);
                // skip back over DATA (0x4c << 1 = 0x98 = opcode 76 after the >> 24 shift)
                while ((prevop >> 1) == 0x4c && j - 1 > 0)
                {
                    --j;
                    prevop = (byte)(m.U32(code + (uint)(j - 1) * 4) >> 24);
                }
                --j;
                uint prevIns = m.U32(code + (uint)j * 4);
                if (hks_opinfo[prevIns >> 25].makeR1 != 0)
                {
                    uint ins = m.U32(code + (uint)i * 4);
                    int r1 = hks_opinfo[ins >> 25].r1;
                    if (r1 != 0x5c)
                    {
                        var r1info = hks_opinfo[r1];
                        if ((r1info.useR1 == 1 && (byte)ins == (byte)prevIns) ||
                            (r1info.useR1 == 2 && (byte)(ins >> 17) == (byte)prevIns))
                            m.W32(code + (uint)i * 4, hks_replace_opcode(ins, r1));
                    }
                }
            }
        }
        hksM_free(L, marks, (uint)n * 4, 0x22);
    }

    // t6mp 00967530: specialise a prototype and its children.
    public static void hks_specialise_proto(uint L, uint p)
    {
        var m = M;
        hks_specialise_code(L, m.U32(p + HL.HksProto.k), m.U32(p + HL.HksProto.code), m.I32(p + HL.HksProto.sizecode));
        for (int i = 0; i < m.I32(p + HL.HksProto.sizep); ++i)
            hks_specialise_proto(L, m.U32(m.U32(p + HL.HksProto.p) + (uint)i * 4));
    }

    // =============================================================================================================
    // The lui_checksum_enabled checksum (hks_lib_package.cpp, unit S9-CHECKSUM): a standard reflected CRC-32 (IEEE,
    // polynomial 0xEDB88320, pre- and post-inverted, seeded with the running value), i.e. zlib's crc32(), run by
    // hks_RawFileReader (005d1440) over every RawFile chunk it hands the loader. Names are DESCRIPTIVE. t6mp globals:
    // 02c14a50 the 256-dword table, 02c14e50 the "built" byte, 034269d8 the running checksum (process-wide).
    // =============================================================================================================

    static readonly uint[] hks_crcTable = new uint[256];
    static byte hks_crcTableBuilt;
    static uint hks_luiChecksum;

    // t6mp 006e9750 (desc hks_crcBuildTable): its only caller is 006b0f60.
    static void hks_crcBuildTable()
    {
        for (uint i = 0; i < 0x100; ++i)
        {
            uint v = i >> 1;
            if ((i & 1) != 0)
                v ^= 0xEDB88320u;
            for (int k = 0; k < 7; ++k)
                v = (v & 1) != 0 ? (v >> 1) ^ 0xEDB88320u : v >> 1;
            hks_crcTable[i] = v;
        }
        hks_crcTableBuilt = 1;
    }

    // t6mp 006b0f60 (desc; LUI_ChecksumAccumulate_desc in Ghidra): cdecl (buffer, len, crc).
    public static uint LUI_ChecksumAccumulate_desc(ReadOnlySpan<byte> p, uint seed)
    {
        uint c = ~seed;
        if (hks_crcTableBuilt == 0)
            hks_crcBuildTable();
        foreach (byte b in p)
            c = (c >> 8) ^ hks_crcTable[(b ^ c) & 0xff];
        return ~c;
    }

    // t6mp 005ca540 (desc): zeroes the running checksum (034269d8).
    public static void LUI_ResetLuaChecksum_desc() => hks_luiChecksum = 0;

    // t6mp 006ac920 (desc): returns the running checksum (034269d8).
    public static uint LUI_GetLuaChecksum_desc() => hks_luiChecksum;

    /// <summary>The hook hks_RawFileReader (005d1440) runs over each chunk when lui_checksum_enabled is set:
    /// <c>hks_luiChecksum = hks_checksumBytes(buffer, len, hks_luiChecksum)</c>.</summary>
    public static void LUI_AccumulateLuaChecksum_desc(ReadOnlySpan<byte> chunk) =>
        hks_luiChecksum = LUI_ChecksumAccumulate_desc(chunk, hks_luiChecksum);
}
