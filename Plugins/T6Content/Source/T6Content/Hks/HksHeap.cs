using System.Numerics;

namespace T6.Content.Hks;

/// <summary>
/// HavokScript's fixed heap: hks::dlmalloc (an mspace-only dlmalloc 2.8.x with its system calls routed through a
/// user allocator) and the public entry points LUI_Init uses, hks_fixedheapcreate (005aff20) and
/// hks_fixedheapallocator (0058c620). 1:1 transcription of the reference hks_pc/hks_heap.cpp (unit S6-HEAP), every
/// body from t6mp.exe; names from the Xbox 360 prototype export (HavokScriptVM-all.obj), each adopted after the t6mp
/// body was matched (see the banner of each function).
///
/// Every pointer is an address in the <see cref="HksMemory"/> passed first; the chunk / segment / state layouts are
/// <see cref="HL"/>.hks_malloc_* (compiled from hks_heap.cpp). Function pointers the heap stores (sysAlloc +0x1cc,
/// growLimit +0x1e0, highWater +0x1e8) are t6mp addresses dispatched through <see cref="HksNatives"/>.
///
/// Build configuration the t6mp bodies imply (dlmalloc option names): no footers, no locks, no RTCHECK/ok_address
/// tests (INSECURE); MALLOC_ALIGNMENT 8, CHUNK_OVERHEAD 4, MIN_CHUNK_SIZE 0x10, TOP_FOOT_SIZE 0x28, MAX_REQUEST
/// 0xffffffc0, MAX_RELEASE_CHECK_RATE 0xfff; MMAP/MUNMAP are hks_mmap / hks_unmap (the heap's own user allocator
/// gated by the grow-limit callback); mspace_free never calls sys_trim; no MREMAP; malloc_state carries 0x1c bytes
/// of HKS fields after the segment (0x1cc..0x1e8).
///
/// Not here: GarbageCollector::freeEmergencyMemoryReserve (005cab10), which the reference keeps in hks_heap.cpp, is
/// a collector function (it calls hksM_countFree 00521070 and g->alloc); it belongs with the state/GC port.
/// </summary>
internal static class HksHeap
{
    // t6mp addresses of the functions this file defines or installs (stored in VM memory as function pointers).
    public const uint hks_defaultAllocator_Address = 0x00436f90;
    public const uint hks_fixedheapallocator_Address = 0x0058c620;
    public const uint hks_fixedheap_noGrow_Address = 0x00968300;      // ICF: `return 0` (also LUI_LuaCall_Print)
    public const uint hks_fixedheap_noHighWater_Address = 0x00909e90; // ICF: empty (also LUI_Interface_HKSLog)

    const uint HKS_PINUSE = 1u;
    const uint HKS_CINUSE = 2u;
    const uint HKS_INUSE = HKS_PINUSE | HKS_CINUSE;
    const uint HKS_FENCEPOST = 7u;
    const uint HKS_MIN_CHUNK = 0x10u;
    const uint HKS_TOP_FOOT = 0x28u;
    const uint HKS_MMAP_FOOT_PAD = 0x10u;
    const uint HKS_MAX_REQUEST = 0xffffffc0u;
    const uint HKS_MAX_RELEASE_CHECK_RATE = 0xfffu;
    const uint HKS_USE_MMAP_BIT = 1u;
    const uint HKS_EXTERN_BIT = 8u;
    const uint HKS_CMFAIL = 0xffffffffu;

    // Chunk / tree-chunk / segment / state field offsets (HL, compiled from hks_heap.cpp).
    const uint PREV_FOOT = HL.hks_malloc_chunk.prev_foot;
    const uint HEAD = HL.hks_malloc_chunk.head;
    const uint FD = HL.hks_malloc_chunk.fd;
    const uint BK = HL.hks_malloc_chunk.bk;
    const uint CHILD0 = HL.hks_malloc_tree_chunk.child;
    const uint CHILD1 = HL.hks_malloc_tree_chunk.child + 4;
    const uint PARENT = HL.hks_malloc_tree_chunk.parent;
    const uint INDEX = HL.hks_malloc_tree_chunk.index;
    const uint SEG_BASE = HL.hks_malloc_segment.@base;
    const uint SEG_SIZE = HL.hks_malloc_segment.size;
    const uint SEG_NEXT = HL.hks_malloc_segment.next;
    const uint SEG_SFLAGS = HL.hks_malloc_segment.sflags;
    const uint SEG_SIZEOF = HL.hks_malloc_segment.Size;
    const uint SMALLMAP = HL.hks_malloc_state.smallmap;
    const uint TREEMAP = HL.hks_malloc_state.treemap;
    const uint DVSIZE = HL.hks_malloc_state.dvsize;
    const uint TOPSIZE = HL.hks_malloc_state.topsize;
    const uint LEAST_ADDR = HL.hks_malloc_state.least_addr;
    const uint DV = HL.hks_malloc_state.dv;
    const uint TOP = HL.hks_malloc_state.top;
    const uint TRIM_CHECK = HL.hks_malloc_state.trim_check;
    const uint RELEASE_CHECKS = HL.hks_malloc_state.release_checks;
    const uint MAGIC = HL.hks_malloc_state.magic;
    const uint SMALLBINS = HL.hks_malloc_state.smallbins;
    const uint TREEBINS = HL.hks_malloc_state.treebins;
    const uint FOOTPRINT = HL.hks_malloc_state.footprint;
    const uint MAX_FOOTPRINT = HL.hks_malloc_state.max_footprint;
    const uint MFLAGS = HL.hks_malloc_state.mflags;
    const uint SEG = HL.hks_malloc_state.seg;
    const uint SYSALLOC = HL.hks_malloc_state.sysAlloc;
    const uint SYSUD = HL.hks_malloc_state.sysUd;
    const uint BASEBLOCK = HL.hks_malloc_state.baseBlock;
    const uint BYTESINUSE = HL.hks_malloc_state.bytesInUse;
    const uint BYTESRESERVED = HL.hks_malloc_state.bytesReserved;
    const uint GROWLIMIT = HL.hks_malloc_state.growLimit;
    const uint HIGHWATERPERCENT = HL.hks_malloc_state.highWaterPercent;
    const uint HIGHWATER = HL.hks_malloc_state.highWater;

    // HksFixedHeapSettings (hks_types.h).
    const uint FH_SIZE = HL.HksFixedHeapSettings.size;
    const uint FH_ALLOC = HL.HksFixedHeapSettings.alloc;
    const uint FH_ALLOCUD = HL.HksFixedHeapSettings.allocUd;
    const uint FH_GROWLIMIT = HL.HksFixedHeapSettings.growLimit;
    const uint FH_HIGHWATERPERCENT = HL.HksFixedHeapSettings.highWaterPercent;
    const uint FH_HIGHWATER = HL.HksFixedHeapSettings.highWater;

    static HksHeap()
    {
        HksNatives.RegisterAlloc(hks_defaultAllocator_Address, hks_default_alloc, "hks_defaultAllocator");
        HksNatives.RegisterAlloc(hks_fixedheapallocator_Address, hks_fixedheapallocator, "hks_fixedheapallocator");
        HksNatives.RegisterGrowLimit(hks_fixedheap_noGrow_Address, hks_fixedheap_noGrow, "hks_fixedheap_noGrow");
        HksNatives.RegisterHighWater(hks_fixedheap_noHighWater_Address, hks_fixedheap_noHighWater,
                                     "hks_fixedheap_noHighWater");
    }

    /// <summary>Registers this file's functions in <see cref="HksNatives"/> (idempotent; also runs on first use).</summary>
    public static void RegisterNatives() { }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 03270710..03270727: mparams {magic, page_size, granularity, mmap_threshold, trim_threshold,
    // default_mflags}. Process-wide in retail (one static block for every heap), so process-wide here.
    // ---------------------------------------------------------------------------------------------------------------
    struct hks_malloc_params
    {
        public uint magic;          // 03270710
        public uint page_size;      // 03270714
        public uint granularity;    // 03270718
        public uint mmap_threshold; // 0327071c
        public uint trim_threshold; // 03270720
        public uint default_mflags; // 03270724
    }

    static hks_malloc_params hks_mparams;
    static readonly Lock mparamsLock_ = new();

    static uint hks_chunksize(HksMemory mem, uint p) => mem.U32(p + HEAD) & ~7u;
    static uint hks_plus(uint p, uint s) => p + s;
    static uint hks_minus(uint p, uint s) => p - s;
    static uint hks_chunk2mem(uint p) => p + 8;
    static uint hks_mem2chunk(uint m) => m - 8;
    static uint hks_align_offset(uint a) { uint x = a & 7u; return x == 0 ? 0 : (0u - x) & 7u; }
    static uint hks_pad_request(uint bytes) => (bytes + 0xbu) & ~7u;
    static uint hks_smallbin_at(uint m, uint i) => m + SMALLBINS + ((i << 1) * 4);
    static uint hks_treebin_at(uint m, uint i) => m + TREEBINS + i * 4;
    static uint hks_bit2idx(uint x) => (uint)BitOperations.TrailingZeroCount(x);   // _BitScanForward

    // compute_tree_index as the t6mp bodies inline it (bsr, K*2 + bit K+7).
    static uint hks_tree_index(uint s)
    {
        uint x = s >> 8;
        if (x == 0)
            return 0;
        if (x > 0xffff)
            return 0x1f;
        uint k = (uint)BitOperations.Log2(x);                                    // _BitScanReverse
        return (k << 1) + ((s >> (int)(k + 7)) & 1u);
    }

    static int hks_leftshift_for_tree_index(uint i) => i == 0x1f ? 0 : (int)(0x19u - (i >> 1));

    static void OrHead(HksMemory mem, uint p, uint bits) => mem.W32(p + HEAD, mem.U32(p + HEAD) | bits);
    static void AndHead(HksMemory mem, uint p, uint mask) => mem.W32(p + HEAD, mem.U32(p + HEAD) & mask);

    // insert_small_chunk (inlined at every t6mp call site).
    static void hks_insert_small_chunk(HksMemory mem, uint m, uint p, uint s)
    {
        uint i = s >> 3;
        uint b = hks_smallbin_at(m, i);
        uint f = b;
        if ((mem.U32(m + SMALLMAP) & (1u << (int)i)) == 0)
            mem.W32(m + SMALLMAP, mem.U32(m + SMALLMAP) | (1u << (int)i));
        else
            f = mem.U32(b + FD);
        mem.W32(b + FD, p);
        mem.W32(f + BK, p);
        mem.W32(p + FD, f);
        mem.W32(p + BK, b);
    }

    // insert_large_chunk (inlined at every t6mp call site).
    static void hks_insert_large_chunk(HksMemory mem, uint m, uint x, uint s)
    {
        uint i = hks_tree_index(s);
        uint h = hks_treebin_at(m, i);
        mem.W32(x + INDEX, i);
        mem.W32(x + CHILD1, 0);
        mem.W32(x + CHILD0, 0);
        if ((mem.U32(m + TREEMAP) & (1u << (int)i)) == 0)
        {
            mem.W32(m + TREEMAP, mem.U32(m + TREEMAP) | (1u << (int)i));
            mem.W32(h, x);
            mem.W32(x + PARENT, h);
            mem.W32(x + BK, x);
            mem.W32(x + FD, x);
        }
        else
        {
            uint t = mem.U32(h);
            uint k = s << hks_leftshift_for_tree_index(i);
            for (;;)
            {
                if (hks_chunksize(mem, t) != s)
                {
                    uint c = t + CHILD0 + ((k >> 31) & 1u) * 4;
                    k <<= 1;
                    if (mem.U32(c) != 0)
                        t = mem.U32(c);
                    else
                    {
                        mem.W32(c, x);
                        mem.W32(x + PARENT, t);
                        mem.W32(x + BK, x);
                        mem.W32(x + FD, x);
                        break;
                    }
                }
                else
                {
                    uint f = mem.U32(t + FD);
                    mem.W32(f + BK, x);
                    mem.W32(t + FD, x);
                    mem.W32(x + FD, f);
                    mem.W32(x + BK, t);
                    mem.W32(x + PARENT, 0);
                    break;
                }
            }
        }
    }

    static void hks_insert_chunk(HksMemory mem, uint m, uint p, uint s)
    {
        if ((s >> 3) < 0x20)
            hks_insert_small_chunk(mem, m, p, s);
        else
            hks_insert_large_chunk(mem, m, p, s);
    }

    // unlink_large_chunk (inlined at every t6mp call site).
    static void hks_unlink_large_chunk(HksMemory mem, uint m, uint x)
    {
        uint xp = mem.U32(x + PARENT);
        uint r;
        if (mem.U32(x + BK) != x)
        {
            uint f = mem.U32(x + FD);
            r = mem.U32(x + BK);
            mem.W32(f + BK, r);
            mem.W32(r + FD, f);
        }
        else
        {
            uint rp;
            if ((r = mem.U32(rp = x + CHILD1)) != 0 || (r = mem.U32(rp = x + CHILD0)) != 0)
            {
                uint cp;
                while (mem.U32(cp = r + CHILD1) != 0 || mem.U32(cp = r + CHILD0) != 0)
                    r = mem.U32(rp = cp);
                mem.W32(rp, 0);
            }
        }
        if (xp != 0)
        {
            uint index = mem.U32(x + INDEX);
            uint h = hks_treebin_at(m, index);
            if (x == mem.U32(h))
            {
                mem.W32(h, r);
                if (r == 0)
                    mem.W32(m + TREEMAP, mem.U32(m + TREEMAP) & ~(1u << (int)index));
            }
            else
            {
                if (mem.U32(xp + CHILD0) == x)
                    mem.W32(xp + CHILD0, r);
                else
                    mem.W32(xp + CHILD1, r);
            }
            if (r != 0)
            {
                uint c0, c1;
                mem.W32(r + PARENT, xp);
                if ((c0 = mem.U32(x + CHILD0)) != 0)
                {
                    mem.W32(r + CHILD0, c0);
                    mem.W32(c0 + PARENT, r);
                }
                if ((c1 = mem.U32(x + CHILD1)) != 0)
                {
                    mem.W32(r + CHILD1, c1);
                    mem.W32(c1 + PARENT, r);
                }
            }
        }
    }

    // unlink_small_chunk / unlink_chunk (inlined).
    static void hks_unlink_chunk(HksMemory mem, uint m, uint p, uint s)
    {
        if ((s >> 3) < 0x20)
        {
            uint f = mem.U32(p + FD);
            uint b = mem.U32(p + BK);
            if (f == b)
                mem.W32(m + SMALLMAP, mem.U32(m + SMALLMAP) & ~(1u << (int)(s >> 3)));
            else
            {
                mem.W32(f + BK, b);
                mem.W32(b + FD, f);
            }
        }
        else
            hks_unlink_large_chunk(mem, m, p);
    }

    // replace_dv (inlined).
    static void hks_replace_dv(HksMemory mem, uint m, uint p, uint s)
    {
        if (mem.U32(m + DVSIZE) != 0)
            hks_insert_small_chunk(mem, m, mem.U32(m + DV), mem.U32(m + DVSIZE));
        mem.W32(m + DV, p);
        mem.W32(m + DVSIZE, s);
    }

    // init_bins (inlined in 00959850 and 0095a200: 0x20 bins, fd = bk = bin).
    static void hks_init_bins(HksMemory mem, uint m)
    {
        for (uint i = 0; i < 0x20; ++i)
        {
            uint bin = hks_smallbin_at(m, i);
            mem.W32(bin + BK, bin);
            mem.W32(bin + FD, bin);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00958da0: hks::dlmalloc::init_mparams. Prototype 828ae730 has the same name; t6mp body: GetSystemInfo,
    // power-of-two checks on the allocation granularity and page size (int3 when either fails), mmap/trim thresholds
    // -1, magic = (rdtsc ^ 0x55555555) & ~7 | 8, default_mflags = 5.
    // PORT: GetSystemInfo is the x86 Windows answer (dwPageSize 0x1000, dwAllocationGranularity 0x10000). The rdtsc
    // sample is a timing value retail never reuses except as the stored magic word (malloc_state+0x24, compared by
    // nothing in this build: no RTCHECK); the port samples 0 so the heap image is deterministic run to run, giving
    // magic 0x55555558.
    // ---------------------------------------------------------------------------------------------------------------
    static int hks_init_mparams()
    {
        lock (mparamsLock_)
        {
            if (hks_mparams.magic == 0)
            {
                const uint dwAllocationGranularity = 0x10000;
                const uint dwPageSize = 0x1000;
                const uint rdtsc = 0;
                if ((dwAllocationGranularity & (dwAllocationGranularity - 1)) != 0 ||
                    (dwPageSize & (dwPageSize - 1)) != 0)
                    throw new HksTrapException(0x00958da0, "init_mparams ABORT (swi(3))");
                hks_mparams.granularity = dwAllocationGranularity;
                hks_mparams.mmap_threshold = 0xffffffffu;
                hks_mparams.trim_threshold = 0xffffffffu;
                hks_mparams.page_size = dwPageSize;
                hks_mparams.default_mflags = 5;
                hks_mparams.magic = ((rdtsc ^ 0x55555555u) & 0xfffffff8u) | 8u;
            }
        }
        return 1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00958e10: init_top (desc; dlmalloc's name, the prototype inlines it). Aligns p, sets top/topsize, the top
    // head and the TOP_FOOT fencepost, and trim_check = mparams.trim_threshold.
    // ---------------------------------------------------------------------------------------------------------------
    static void hks_init_top(HksMemory mem, uint m, uint p, uint psize)
    {
        uint offset = hks_align_offset(p);
        p = hks_plus(p, offset);
        psize -= offset;
        mem.W32(m + TOP, p);
        mem.W32(m + TOPSIZE, psize);
        mem.W32(p + HEAD, psize | HKS_PINUSE);
        mem.W32(hks_plus(p, psize) + HEAD, HKS_TOP_FOOT);
        mem.W32(m + TRIM_CHECK, hks_mparams.trim_threshold);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004df9a0: hks::dlmalloc::hks_mmap (prototype 828af808; matched: the grow-limit callback at +0x1e0, the
    // optional size out-param that replaces the request with the callback's answer, the user allocator call
    // (ud, 0, 0, size), bytesReserved += size, -1 on failure). t6mp passes (heap, request) to the callback.
    // `actual` is the out-param: null (no out-param) or a one-element box.
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_mmap(HksMemory mem, uint m, uint size, uint[]? actual)
    {
        uint limit = HksNatives.GetGrowLimit(mem.U32(m + GROWLIMIT))(mem, m, size);
        if (size <= limit)
        {
            uint p;
            if (actual != null)
            {
                actual[0] = limit;
                size = limit;
            }
            p = HksNatives.GetAlloc(mem.U32(m + SYSALLOC))(mem, mem.U32(m + SYSUD), 0, 0, size);
            if (p != 0)
            {
                mem.W32(m + BYTESRESERVED, mem.U32(m + BYTESRESERVED) + size);
                return p;
            }
        }
        return HKS_CMFAIL;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00449b70: hks::dlmalloc::hks_unmap (prototype 828af888; matched: user allocator free (ud, p, size, 0),
    // bytesReserved -= size, always 0).
    // ---------------------------------------------------------------------------------------------------------------
    static int hks_unmap(HksMemory mem, uint m, uint p, uint size)
    {
        HksNatives.GetAlloc(mem.U32(m + SYSALLOC))(mem, mem.U32(m + SYSUD), p, size, 0);
        mem.W32(m + BYTESRESERVED, mem.U32(m + BYTESRESERVED) - size);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00958e40: hks::dlmalloc::prepend_alloc (prototype 828ae790; matched: the dlmalloc body, top/dv/free-
    // neighbour cases and insert_chunk).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_prepend_alloc(HksMemory mem, uint m, uint newbase, uint oldbase, uint nb)
    {
        uint p = newbase + hks_align_offset(newbase);
        uint oldfirst = oldbase + hks_align_offset(oldbase);
        uint psize = oldfirst - p;
        uint q = hks_plus(p, nb);
        uint qsize = psize - nb;
        mem.W32(p + HEAD, nb | HKS_INUSE);
        if (oldfirst == mem.U32(m + TOP))
        {
            uint tsize = mem.U32(m + TOPSIZE) + qsize;
            mem.W32(m + TOPSIZE, tsize);
            mem.W32(m + TOP, q);
            mem.W32(q + HEAD, tsize | HKS_PINUSE);
        }
        else if (oldfirst == mem.U32(m + DV))
        {
            uint dsize = mem.U32(m + DVSIZE) + qsize;
            mem.W32(m + DVSIZE, dsize);
            mem.W32(m + DV, q);
            mem.W32(q + HEAD, dsize | HKS_PINUSE);
            mem.W32(hks_plus(q, dsize) + PREV_FOOT, dsize);
        }
        else
        {
            if ((mem.U32(oldfirst + HEAD) & HKS_INUSE) == HKS_PINUSE)
            {
                uint nsize = hks_chunksize(mem, oldfirst);
                hks_unlink_chunk(mem, m, oldfirst, nsize);
                oldfirst = hks_plus(oldfirst, nsize);
                qsize += nsize;
            }
            AndHead(mem, oldfirst, ~HKS_PINUSE);
            mem.W32(q + HEAD, qsize | HKS_PINUSE);
            mem.W32(hks_plus(q, qsize) + PREV_FOOT, qsize);
            hks_insert_chunk(mem, m, q, qsize);
        }
        return hks_chunk2mem(p);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00959120: hks::dlmalloc::add_segment (prototype 828aeb88; matched: rawsp = old_end - 0x2f, segment record
    // head 0x1b, fenceposts of 7, old top remainder inserted as a free chunk).
    // ---------------------------------------------------------------------------------------------------------------
    static void hks_add_segment(HksMemory mem, uint m, uint tbase, uint tsize, uint mmapped)
    {
        uint old_top = mem.U32(m + TOP);
        uint oldsp = m + SEG;
        uint old_end;
        uint rawsp;
        uint asp;
        uint csp;
        uint sp;
        uint ss;
        uint tnext;
        uint p;
        // segment_holding (inlined)
        for (;;)
        {
            uint b = mem.U32(oldsp + SEG_BASE);
            if (old_top >= b && old_top < b + mem.U32(oldsp + SEG_SIZE))
                break;
            oldsp = mem.U32(oldsp + SEG_NEXT);
            if (oldsp == 0)
                break;
        }
        old_end = mem.U32(oldsp + SEG_BASE) + mem.U32(oldsp + SEG_SIZE);
        rawsp = old_end - 0x2f;
        asp = rawsp + hks_align_offset(rawsp);
        csp = asp < old_top + HKS_MIN_CHUNK ? old_top : asp;
        sp = csp;
        ss = hks_chunk2mem(sp);
        tnext = hks_plus(sp, 0x18);
        p = tnext;
        hks_init_top(mem, m, tbase, tsize - HKS_TOP_FOOT);
        mem.W32(sp + HEAD, 0x18u | HKS_INUSE);
        mem.Copy(ss, m + SEG, (int)SEG_SIZEOF);                          // *ss = m->seg
        mem.W32(m + SEG + SEG_BASE, tbase);
        mem.W32(m + SEG + SEG_SIZE, tsize);
        mem.W32(m + SEG + SEG_SFLAGS, mmapped);
        mem.W32(m + SEG + SEG_NEXT, ss);
        for (;;)
        {
            uint nextp = hks_plus(p, 4);
            mem.W32(p + HEAD, HKS_FENCEPOST);
            if (nextp + HEAD < old_end)
                p = nextp;
            else
                break;
        }
        if (csp != old_top)
        {
            uint q = old_top;
            uint psize = csp - old_top;
            uint tn = hks_plus(q, psize);
            AndHead(mem, tn, ~HKS_PINUSE);
            mem.W32(q + HEAD, psize | HKS_PINUSE);
            mem.W32(hks_plus(q, psize) + PREV_FOOT, psize);
            hks_insert_chunk(mem, m, q, psize);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009596c0: hks::dlmalloc::tmalloc_small (prototype 828af3f0; matched).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_tmalloc_small(HksMemory mem, uint m, uint nb)
    {
        uint t, v;
        uint rsize;
        uint treemap = mem.U32(m + TREEMAP);
        uint i = hks_bit2idx(treemap & (0u - treemap));
        uint r;
        v = t = mem.U32(hks_treebin_at(m, i));
        rsize = hks_chunksize(mem, t) - nb;
        while ((t = mem.U32(t + CHILD0) != 0 ? mem.U32(t + CHILD0) : mem.U32(t + CHILD1)) != 0)
        {
            uint trem = hks_chunksize(mem, t) - nb;
            if (trem < rsize)
            {
                rsize = trem;
                v = t;
            }
        }
        r = hks_plus(v, nb);
        hks_unlink_large_chunk(mem, m, v);
        if (rsize < HKS_MIN_CHUNK)
        {
            mem.W32(v + HEAD, (rsize + nb) | HKS_INUSE);
            OrHead(mem, hks_plus(v, rsize + nb), HKS_PINUSE);
        }
        else
        {
            mem.W32(v + HEAD, nb | HKS_INUSE);
            mem.W32(r + HEAD, rsize | HKS_PINUSE);
            mem.W32(hks_plus(r, rsize) + PREV_FOOT, rsize);
            hks_replace_dv(mem, m, r, rsize);
        }
        return hks_chunk2mem(v);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00959350: hks::dlmalloc::tmalloc_large (prototype 828aeea8; matched, incl. the `dvsize - nb <= rsize`
    // refusal).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_tmalloc_large(HksMemory mem, uint m, uint nb)
    {
        uint v = 0;
        uint rsize = 0u - nb;
        uint t;
        uint idx = hks_tree_index(nb);
        if ((t = mem.U32(hks_treebin_at(m, idx))) != 0)
        {
            uint sizebits = nb << hks_leftshift_for_tree_index(idx);
            uint rst = 0;
            for (;;)
            {
                uint rt;
                uint trem = hks_chunksize(mem, t) - nb;
                if (trem < rsize)
                {
                    v = t;
                    if ((rsize = trem) == 0)
                        break;
                }
                rt = mem.U32(t + CHILD1);
                t = mem.U32(t + CHILD0 + ((sizebits >> 31) & 1u) * 4);
                if (rt != 0 && rt != t)
                    rst = rt;
                if (t == 0)
                {
                    t = rst;
                    break;
                }
                sizebits <<= 1;
            }
        }
        if (t == 0 && v == 0)
        {
            uint leftbits = (0u - ((1u << (int)idx) << 1)) & mem.U32(m + TREEMAP);
            if (leftbits != 0)
                t = mem.U32(hks_treebin_at(m, hks_bit2idx(leftbits & (0u - leftbits))));
        }
        while (t != 0)
        {
            uint trem = hks_chunksize(mem, t) - nb;
            if (trem < rsize)
            {
                rsize = trem;
                v = t;
            }
            t = mem.U32(t + CHILD0) != 0 ? mem.U32(t + CHILD0) : mem.U32(t + CHILD1);
        }
        if (v != 0 && rsize < mem.U32(m + DVSIZE) - nb)
        {
            uint r = hks_plus(v, nb);
            hks_unlink_large_chunk(mem, m, v);
            if (rsize < HKS_MIN_CHUNK)
            {
                mem.W32(v + HEAD, (rsize + nb) | HKS_INUSE);
                OrHead(mem, hks_plus(v, rsize + nb), HKS_PINUSE);
            }
            else
            {
                mem.W32(v + HEAD, nb | HKS_INUSE);
                mem.W32(r + HEAD, rsize | HKS_PINUSE);
                mem.W32(hks_plus(r, rsize) + PREV_FOOT, rsize);
                hks_insert_chunk(mem, m, r, rsize);
            }
            return hks_chunk2mem(v);
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0095a140: hks::dlmalloc::mmap_alloc (prototype 828b6f50; matched: granularity_align(nb + 0x1f), hks_mmap
    // inlined without the out-param, prev_foot = offset, head = size - 0x10, fencepost 7 then 0). Reached only when
    // nb >= mmap_threshold (0xffffffff), i.e. never in practice.
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_mmap_alloc(HksMemory mem, uint m, uint nb)
    {
        uint mmsize = (nb + hks_mparams.granularity + 0x1e) & ~(hks_mparams.granularity - 1);
        if (mmsize > nb)
        {
            uint mm = hks_mmap(mem, m, mmsize, null);
            if (mm != HKS_CMFAIL)
            {
                uint offset = hks_align_offset(mm);
                uint psize = mmsize - offset - HKS_MMAP_FOOT_PAD;
                uint p = mm + offset;
                mem.W32(p + PREV_FOOT, offset);
                mem.W32(p + HEAD, psize);
                mem.W32(hks_plus(p, psize) + HEAD, HKS_FENCEPOST);
                mem.W32(hks_plus(p, psize + 4) + HEAD, 0);
                if (mem.U32(m + LEAST_ADDR) == 0 || mm < mem.U32(m + LEAST_ADDR))
                    mem.W32(m + LEAST_ADDR, mm);
                uint footprint = mem.U32(m + FOOTPRINT) + mmsize;
                mem.W32(m + FOOTPRINT, footprint);
                if (footprint > mem.U32(m + MAX_FOOTPRINT))
                    mem.W32(m + MAX_FOOTPRINT, footprint);
                return hks_chunk2mem(p);
            }
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0095a200: hks::dlmalloc::sys_alloc (prototype 828b7070; matched: the mmap_alloc gate, asize =
    // granularity_align(nb + 0x30), hks_mmap with the size out-param so the heap grows by what the grow-limit
    // callback grants, the uninitialised / extend-top / prepend / add_segment cases).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_sys_alloc(HksMemory mem, uint m, uint nb)
    {
        uint asize;
        if (hks_mparams.magic == 0)
            hks_init_mparams();
        if ((mem.U32(m + MFLAGS) & HKS_USE_MMAP_BIT) != 0 && nb >= hks_mparams.mmap_threshold &&
            mem.U32(m + TOPSIZE) != 0)
        {
            uint mm = hks_mmap_alloc(mem, m, nb);
            if (mm != 0)
                return mm;
        }
        asize = (nb + hks_mparams.granularity + 0x2f) & ~(hks_mparams.granularity - 1);
        if (asize > nb)
        {
            uint[] actual = [asize];
            uint tbase = hks_mmap(mem, m, asize, actual);
            asize = actual[0];
            if (tbase != HKS_CMFAIL)
            {
                uint tsize = asize;
                uint footprint = mem.U32(m + FOOTPRINT) + tsize;
                mem.W32(m + FOOTPRINT, footprint);
                if (footprint > mem.U32(m + MAX_FOOTPRINT))
                    mem.W32(m + MAX_FOOTPRINT, footprint);
                if (mem.U32(m + TOP) == 0)
                {
                    uint mn;
                    if (mem.U32(m + LEAST_ADDR) == 0 || tbase < mem.U32(m + LEAST_ADDR))
                        mem.W32(m + LEAST_ADDR, tbase);
                    mem.W32(m + MAGIC, hks_mparams.magic);
                    mem.W32(m + SEG + SEG_BASE, tbase);
                    mem.W32(m + SEG + SEG_SIZE, tsize);
                    mem.W32(m + SEG + SEG_SFLAGS, HKS_USE_MMAP_BIT);
                    mem.W32(m + RELEASE_CHECKS, HKS_MAX_RELEASE_CHECK_RATE);
                    hks_init_bins(mem, m);
                    mn = hks_plus(hks_mem2chunk(m), hks_chunksize(mem, hks_mem2chunk(m)));
                    hks_init_top(mem, m, mn, (tbase + tsize - mn) - HKS_TOP_FOOT);
                }
                else
                {
                    uint sp = m + SEG;
                    while (sp != 0 && tbase != mem.U32(sp + SEG_BASE) + mem.U32(sp + SEG_SIZE))
                        sp = mem.U32(sp + SEG_NEXT);
                    uint top = mem.U32(m + TOP);
                    if (sp != 0 && (mem.U32(sp + SEG_SFLAGS) & HKS_EXTERN_BIT) == 0 &&
                        (mem.U32(sp + SEG_SFLAGS) & HKS_USE_MMAP_BIT) != 0 &&
                        top >= mem.U32(sp + SEG_BASE) && top < mem.U32(sp + SEG_BASE) + mem.U32(sp + SEG_SIZE))
                    {
                        mem.W32(sp + SEG_SIZE, mem.U32(sp + SEG_SIZE) + tsize);
                        hks_init_top(mem, m, top, mem.U32(m + TOPSIZE) + tsize);
                    }
                    else
                    {
                        if (tbase < mem.U32(m + LEAST_ADDR))
                            mem.W32(m + LEAST_ADDR, tbase);
                        sp = m + SEG;
                        while (sp != 0 && mem.U32(sp + SEG_BASE) != tbase + tsize)
                            sp = mem.U32(sp + SEG_NEXT);
                        if (sp != 0 && (mem.U32(sp + SEG_SFLAGS) & HKS_EXTERN_BIT) == 0 &&
                            (mem.U32(sp + SEG_SFLAGS) & HKS_USE_MMAP_BIT) != 0)
                        {
                            uint oldbase = mem.U32(sp + SEG_BASE);
                            mem.W32(sp + SEG_BASE, tbase);
                            mem.W32(sp + SEG_SIZE, mem.U32(sp + SEG_SIZE) + tsize);
                            return hks_prepend_alloc(mem, m, tbase, oldbase, nb);
                        }
                        hks_add_segment(mem, m, tbase, tsize, HKS_USE_MMAP_BIT);
                    }
                }
                if (nb < mem.U32(m + TOPSIZE))
                {
                    uint rsize = mem.U32(m + TOPSIZE) - nb;
                    mem.W32(m + TOPSIZE, rsize);
                    uint p = mem.U32(m + TOP);
                    uint r = hks_plus(p, nb);
                    mem.W32(m + TOP, r);
                    mem.W32(r + HEAD, rsize | HKS_PINUSE);
                    mem.W32(p + HEAD, nb | HKS_INUSE);
                    return hks_chunk2mem(p);
                }
            }
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0095a410: hks::dlmalloc::release_unused_segments (prototype 828b7378; matched: mmapped non-extern segments
    // whose single free chunk spans the segment are unlinked and returned through hks_unmap (inlined; it never fails
    // so the re-insert branch is gone), release_checks = max(nsegs, 0xfff)).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_release_unused_segments(HksMemory mem, uint m)
    {
        uint released = 0;
        uint nsegs = 0;
        uint pred = m + SEG;
        uint sp = mem.U32(pred + SEG_NEXT);
        while (sp != 0)
        {
            uint @base = mem.U32(sp + SEG_BASE);
            uint size = mem.U32(sp + SEG_SIZE);
            uint next = mem.U32(sp + SEG_NEXT);
            ++nsegs;
            if ((mem.U32(sp + SEG_SFLAGS) & HKS_USE_MMAP_BIT) != 0 && (mem.U32(sp + SEG_SFLAGS) & HKS_EXTERN_BIT) == 0)
            {
                uint p = @base + hks_align_offset(@base);
                uint psize = hks_chunksize(mem, p);
                if ((mem.U32(p + HEAD) & HKS_INUSE) == HKS_PINUSE && p + psize >= @base + size - HKS_TOP_FOOT)
                {
                    uint tp = p;
                    if (p == mem.U32(m + DV))
                    {
                        mem.W32(m + DV, 0);
                        mem.W32(m + DVSIZE, 0);
                    }
                    else
                        hks_unlink_large_chunk(mem, m, tp);
                    HksNatives.GetAlloc(mem.U32(m + SYSALLOC))(mem, mem.U32(m + SYSUD), @base, size, 0);
                    mem.W32(m + BYTESRESERVED, mem.U32(m + BYTESRESERVED) - size);
                    released += size;
                    mem.W32(m + FOOTPRINT, mem.U32(m + FOOTPRINT) - size);
                    sp = pred;
                    mem.W32(sp + SEG_NEXT, next);
                }
            }
            pred = sp;
            sp = next;
        }
        mem.W32(m + RELEASE_CHECKS, nsegs > HKS_MAX_RELEASE_CHECK_RATE ? nsegs : HKS_MAX_RELEASE_CHECK_RATE);
        return released;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0095a5c0: hks::dlmalloc::hks_mspace_malloc (prototype 828b75b0; matched: small-bin exact/next fits, dv,
    // tmalloc_small/large, top, sys_alloc).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_mspace_malloc(HksMemory mem, uint ms, uint bytes)
    {
        uint nb;
        uint mm;
        if (bytes <= 0xf4)
        {
            uint idx;
            uint smallbits;
            nb = bytes < 0xb ? HKS_MIN_CHUNK : hks_pad_request(bytes);
            idx = nb >> 3;
            smallbits = mem.U32(ms + SMALLMAP) >> (int)idx;
            if ((smallbits & 3u) != 0)
            {
                uint b, p, f;
                idx += ~smallbits & 1u;
                b = hks_smallbin_at(ms, idx);
                p = mem.U32(b + FD);
                f = mem.U32(p + FD);
                if (b == f)
                    mem.W32(ms + SMALLMAP, mem.U32(ms + SMALLMAP) & ~(1u << (int)idx));
                else
                {
                    mem.W32(b + FD, f);
                    mem.W32(f + BK, b);
                }
                mem.W32(p + HEAD, (idx << 3) | HKS_INUSE);
                OrHead(mem, hks_plus(p, idx << 3), HKS_PINUSE);
                return hks_chunk2mem(p);
            }
            if (nb > mem.U32(ms + DVSIZE))
            {
                if (smallbits != 0)
                {
                    uint b, p, f, r;
                    uint rsize;
                    uint leftbits = (smallbits << (int)idx) & (0u - ((1u << (int)idx) << 1));
                    uint i = hks_bit2idx(leftbits & (0u - leftbits));
                    b = hks_smallbin_at(ms, i);
                    p = mem.U32(b + FD);
                    f = mem.U32(p + FD);
                    if (b == f)
                        mem.W32(ms + SMALLMAP, mem.U32(ms + SMALLMAP) & ~(1u << (int)i));
                    else
                    {
                        mem.W32(b + FD, f);
                        mem.W32(f + BK, b);
                    }
                    rsize = (i << 3) - nb;
                    mem.W32(p + HEAD, nb | HKS_INUSE);
                    r = hks_plus(p, nb);
                    mem.W32(r + HEAD, rsize | HKS_PINUSE);
                    mem.W32(hks_plus(r, rsize) + PREV_FOOT, rsize);
                    hks_replace_dv(mem, ms, r, rsize);
                    return hks_chunk2mem(p);
                }
                if (mem.U32(ms + TREEMAP) != 0 && (mm = hks_tmalloc_small(mem, ms, nb)) != 0)
                    return mm;
            }
        }
        else if (bytes >= HKS_MAX_REQUEST)
            nb = 0xffffffffu;
        else
        {
            nb = hks_pad_request(bytes);
            if (mem.U32(ms + TREEMAP) != 0 && (mm = hks_tmalloc_large(mem, ms, nb)) != 0)
                return mm;
        }
        if (nb <= mem.U32(ms + DVSIZE))
        {
            uint rsize = mem.U32(ms + DVSIZE) - nb;
            uint p = mem.U32(ms + DV);
            if (rsize >= HKS_MIN_CHUNK)
            {
                uint r = hks_plus(p, nb);
                mem.W32(ms + DV, r);
                mem.W32(ms + DVSIZE, rsize);
                mem.W32(r + HEAD, rsize | HKS_PINUSE);
                mem.W32(hks_plus(r, rsize) + PREV_FOOT, rsize);
                mem.W32(p + HEAD, nb | HKS_INUSE);
            }
            else
            {
                uint dvs = mem.U32(ms + DVSIZE);
                mem.W32(ms + DVSIZE, 0);
                mem.W32(ms + DV, 0);
                mem.W32(p + HEAD, dvs | HKS_INUSE);
                OrHead(mem, hks_plus(p, dvs), HKS_PINUSE);
            }
            return hks_chunk2mem(p);
        }
        if (nb < mem.U32(ms + TOPSIZE))
        {
            uint rsize = mem.U32(ms + TOPSIZE) - nb;
            mem.W32(ms + TOPSIZE, rsize);
            uint p = mem.U32(ms + TOP);
            uint r = hks_plus(p, nb);
            mem.W32(ms + TOP, r);
            mem.W32(r + HEAD, rsize | HKS_PINUSE);
            mem.W32(p + HEAD, nb | HKS_INUSE);
            return hks_chunk2mem(p);
        }
        return hks_sys_alloc(mem, ms, nb);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0095a7d0: hks::dlmalloc::hks_mspace_free (prototype 828b78c8; matched: mmapped chunks go back through
    // hks_unmap (footprint -= psize + prevsize + 0x10 when it returns 0), backward/forward coalescing with top and
    // dv, NO sys_trim in the top case, release_unused_segments when the large-chunk release counter hits 0).
    // ---------------------------------------------------------------------------------------------------------------
    static void hks_mspace_free(HksMemory mem, uint fm, uint mm)
    {
        uint p;
        uint psize;
        uint next;
        if (mm == 0)
            return;
        p = hks_mem2chunk(mm);
        psize = hks_chunksize(mem, p);
        next = hks_plus(p, psize);
        if ((mem.U32(p + HEAD) & HKS_PINUSE) == 0)
        {
            uint prevsize = mem.U32(p + PREV_FOOT);
            if ((mem.U32(p + HEAD) & HKS_INUSE) == 0)
            {
                psize += prevsize + HKS_MMAP_FOOT_PAD;
                if (hks_unmap(mem, fm, p - prevsize, psize) == 0)
                    mem.W32(fm + FOOTPRINT, mem.U32(fm + FOOTPRINT) - psize);
                return;
            }
            p = hks_minus(p, prevsize);
            psize += prevsize;
            if (p != mem.U32(fm + DV))
                hks_unlink_chunk(mem, fm, p, prevsize);
            else if ((mem.U32(next + HEAD) & HKS_INUSE) == HKS_INUSE)
            {
                mem.W32(fm + DVSIZE, psize);
                AndHead(mem, next, ~HKS_PINUSE);
                mem.W32(p + HEAD, psize | HKS_PINUSE);
                mem.W32(hks_plus(p, psize) + PREV_FOOT, psize);
                return;
            }
        }
        if ((mem.U32(next + HEAD) & HKS_CINUSE) == 0)
        {
            if (next == mem.U32(fm + TOP))
            {
                uint tsize = mem.U32(fm + TOPSIZE) + psize;
                mem.W32(fm + TOPSIZE, tsize);
                mem.W32(fm + TOP, p);
                mem.W32(p + HEAD, tsize | HKS_PINUSE);
                if (p == mem.U32(fm + DV))
                {
                    mem.W32(fm + DV, 0);
                    mem.W32(fm + DVSIZE, 0);
                }
                return;
            }
            else if (next == mem.U32(fm + DV))
            {
                uint dsize = mem.U32(fm + DVSIZE) + psize;
                mem.W32(fm + DVSIZE, dsize);
                mem.W32(fm + DV, p);
                mem.W32(p + HEAD, dsize | HKS_PINUSE);
                mem.W32(hks_plus(p, dsize) + PREV_FOOT, dsize);
                return;
            }
            else
            {
                uint nsize = hks_chunksize(mem, next);
                psize += nsize;
                hks_unlink_chunk(mem, fm, next, nsize);
                mem.W32(p + HEAD, psize | HKS_PINUSE);
                mem.W32(hks_plus(p, psize) + PREV_FOOT, psize);
                if (p == mem.U32(fm + DV))
                {
                    mem.W32(fm + DVSIZE, psize);
                    return;
                }
            }
        }
        else
        {
            AndHead(mem, next, ~HKS_PINUSE);
            mem.W32(p + HEAD, psize | HKS_PINUSE);
            mem.W32(hks_plus(p, psize) + PREV_FOOT, psize);
        }
        if ((psize >> 3) < 0x20)
            hks_insert_small_chunk(mem, fm, p, psize);
        else
        {
            hks_insert_large_chunk(mem, fm, p, psize);
            uint checks = mem.U32(fm + RELEASE_CHECKS) - 1;
            mem.W32(fm + RELEASE_CHECKS, checks);
            if (checks == 0)
                hks_release_unused_segments(mem, fm);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0095b370: hks::dlmalloc::internal_realloc (prototype 828bdb08; matched: mmapped chunks keep their block when
    // it is within 2*granularity (no MREMAP), in-place shrink with the remainder freed, growth into top, otherwise
    // malloc + copy min(bytes, oldsize - overhead) + free).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_internal_realloc(HksMemory mem, uint m, uint oldmem, uint bytes)
    {
        uint oldp;
        uint oldsize;
        uint next;
        uint nb;
        uint newmem;
        uint oc;
        if (bytes >= HKS_MAX_REQUEST)
            return 0;
        oldp = hks_mem2chunk(oldmem);
        oldsize = hks_chunksize(mem, oldp);
        next = hks_plus(oldp, oldsize);
        nb = bytes < 0xb ? HKS_MIN_CHUNK : hks_pad_request(bytes);
        if ((mem.U32(oldp + HEAD) & HKS_INUSE) == 0)
        {
            // mmap_resize (inlined)
            if (nb >= 0x100 && oldsize >= nb + 4 && oldsize - nb <= (hks_mparams.granularity << 1))
                return oldmem;
        }
        else if (oldsize >= nb)
        {
            uint rsize = oldsize - nb;
            if (rsize >= HKS_MIN_CHUNK)
            {
                uint remainder = hks_plus(oldp, nb);
                mem.W32(oldp + HEAD, (mem.U32(oldp + HEAD) & HKS_PINUSE) | nb | HKS_CINUSE);
                OrHead(mem, hks_plus(oldp, nb), HKS_PINUSE);
                mem.W32(remainder + HEAD, (mem.U32(remainder + HEAD) & HKS_PINUSE) | rsize | HKS_CINUSE);
                OrHead(mem, hks_plus(remainder, rsize), HKS_PINUSE);
                hks_mspace_free(mem, m, hks_chunk2mem(remainder));
            }
            return oldmem;
        }
        else if (next == mem.U32(m + TOP) && oldsize + mem.U32(m + TOPSIZE) > nb)
        {
            uint newsize = oldsize + mem.U32(m + TOPSIZE);
            uint newtopsize = newsize - nb;
            uint newtop = hks_plus(oldp, nb);
            mem.W32(oldp + HEAD, (mem.U32(oldp + HEAD) & HKS_PINUSE) | nb | HKS_CINUSE);
            OrHead(mem, hks_plus(oldp, nb), HKS_PINUSE);
            mem.W32(newtop + HEAD, newtopsize | HKS_PINUSE);
            mem.W32(m + TOP, newtop);
            mem.W32(m + TOPSIZE, newtopsize);
            return oldmem;
        }
        newmem = hks_mspace_malloc(mem, m, bytes);
        if (newmem != 0)
        {
            oc = oldsize - ((mem.U32(oldp + HEAD) & HKS_INUSE) == 0 ? 8u : 4u);
            mem.Copy(newmem, oldmem, (int)(oc < bytes ? oc : bytes));
            hks_mspace_free(mem, m, oldmem);
        }
        return newmem;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00959850: hks::dlmalloc::init_user_mstate (prototype 828af660; matched: memset(m, 0, 0x1f0), mstate chunk
    // head 0x1f3, least_addr / seg.base = tbase, footprint = max_footprint = seg.size = tsize, magic, release_checks
    // 0xfff, mflags = default | 4, the HKS words (+0x1cc..+0x1d4 zero, bytesInUse 0x1f0, bytesReserved tsize),
    // init_bins, init_top).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_init_user_mstate(HksMemory mem, uint tbase, uint tsize)
    {
        const uint msize = 0x1f0; // pad_request(sizeof(malloc_state) = 0x1ec)
        uint msp = tbase + hks_align_offset(tbase);
        uint m = hks_chunk2mem(msp);
        uint mn;
        mem.Fill(m, 0, (int)msize);
        mem.W32(msp + HEAD, msize | HKS_INUSE);
        mem.W32(m + MAGIC, hks_mparams.magic);
        mem.W32(m + MFLAGS, hks_mparams.default_mflags | 4u);
        mem.W32(m + SEG + SEG_BASE, tbase);
        mem.W32(m + LEAST_ADDR, tbase);
        mem.W32(m + MAX_FOOTPRINT, tsize);
        mem.W32(m + FOOTPRINT, tsize);
        mem.W32(m + SEG + SEG_SIZE, tsize);
        mem.W32(m + RELEASE_CHECKS, HKS_MAX_RELEASE_CHECK_RATE);
        mem.W32(m + SYSALLOC, 0);
        mem.W32(m + SYSUD, 0);
        mem.W32(m + BASEBLOCK, 0);
        mem.W32(m + BYTESINUSE, msize);
        mem.W32(m + BYTESRESERVED, tsize);
        hks_init_bins(mem, m);
        mn = hks_plus(hks_mem2chunk(m), hks_chunksize(mem, hks_mem2chunk(m)));
        hks_init_top(mem, m, mn, (tbase + tsize - mn) - HKS_TOP_FOOT);
        return m;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005aff20: hks_fixedheapcreate (prototype 828af8f0, which calls hks::dlmalloc::hks_create_mspace_with_base
    // 828af790; t6mp inlines that: matched the 0x218 lower bound, the `size < -page_size - 0x218` upper bound,
    // init_user_mstate, seg.sflags = EXTERN_BIT 8, and the six field copies). The base block comes from
    // settings.alloc(ud, 0, 0, size) BEFORE init_mparams runs. QUIRK kept: when the size check fails the mspace
    // pointer stays 0 and retail still writes the six fields through it (a fault here too: address 0 is unmapped).
    // ---------------------------------------------------------------------------------------------------------------
    public static uint hks_fixedheapcreate(HksMemory mem, uint settings)
    {
        uint @base = HksNatives.GetAlloc(mem.U32(settings + FH_ALLOC))(mem, mem.U32(settings + FH_ALLOCUD), 0, 0,
                                                                       mem.U32(settings + FH_SIZE));
        uint size = mem.U32(settings + FH_SIZE);
        uint m = 0;
        if (hks_mparams.magic == 0)
            hks_init_mparams();
        if (size > 0x218 && size < (0u - hks_mparams.page_size) - 0x218u)
        {
            m = hks_init_user_mstate(mem, @base, size);
            mem.W32(m + SEG + SEG_SFLAGS, HKS_EXTERN_BIT);
        }
        mem.W32(m + SYSALLOC, mem.U32(settings + FH_ALLOC));
        mem.W32(m + SYSUD, mem.U32(settings + FH_ALLOCUD));
        mem.W32(m + BASEBLOCK, @base);
        mem.W32(m + GROWLIMIT, mem.U32(settings + FH_GROWLIMIT));
        mem.W32(m + HIGHWATERPERCENT, mem.U32(settings + FH_HIGHWATERPERCENT));
        mem.W32(m + HIGHWATER, mem.U32(settings + FH_HIGHWATER));
        return m;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0058c620: hks_fixedheapallocator, the hks_Alloc LUI_Init installs with the hks_fixedheapcreate result as
    // ud (prototype 828bdcd8; matched: free + bytesInUse -= osize + return 0 when nsize == 0, malloc when ptr == 0 else
    // internal_realloc, then bytesInUse += nsize - osize and the high-water callback when bytesInUse > percent *
    // bytesReserved / 100). t6mp passes (heap, bytesInUse, bytesReserved) to the callback; the prototype passed only
    // the heap.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint hks_fixedheapallocator(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        uint m = ud;
        uint p;
        if (nsize == 0)
        {
            hks_mspace_free(mem, m, ptr);
            mem.W32(m + BYTESINUSE, mem.U32(m + BYTESINUSE) - osize);
            return 0;
        }
        if (ptr == 0)
            p = hks_mspace_malloc(mem, m, nsize);
        else
            p = hks_internal_realloc(mem, m, ptr, nsize);
        if (p != 0)
        {
            uint inUse = mem.U32(m + BYTESINUSE) + nsize - osize;
            mem.W32(m + BYTESINUSE, inUse);
            if ((mem.U32(m + HIGHWATERPERCENT) * mem.U32(m + BYTESRESERVED)) / 100u < inUse)
                HksNatives.GetHighWater(mem.U32(m + HIGHWATER))(mem, m, inUse, mem.U32(m + BYTESRESERVED));
        }
        return p;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0049c9c0: the HksFixedHeapSettings constructor (desc; the prototype passes the class by reference,
    // `hks_fixedheapcreate(HksFixedHeapSettings&)`, so this is its default ctor, inlined there). Defaults: 0x200000
    // bytes, hks_defaultAllocator (00436f90), ud 0, growLimit 00968300, 100 percent, highWater 00909e90. Both callbacks
    // are identical-COMDAT-folded bodies: 00968300 is `return 0` (the same address LUI registers as
    // LUI_LuaCall_Print) and 00909e90 is an empty function (the same address as LUI_Interface_HKSLog).
    // ---------------------------------------------------------------------------------------------------------------
    static uint hks_fixedheap_noGrow(HksMemory mem, uint heap, uint request) => 0;     // 00968300 (ICF: return 0)

    static void hks_fixedheap_noHighWater(HksMemory mem, uint heap, uint used, uint reserved) { } // 00909e90 (ICF)

    public static void HksFixedHeapSettings_ctor(HksMemory mem, uint s)
    {
        mem.W32(s + FH_SIZE, 0x200000u);
        mem.W32(s + FH_ALLOC, hks_defaultAllocator_Address);
        mem.W32(s + FH_ALLOCUD, 0u);
        mem.W32(s + FH_GROWLIMIT, hks_fixedheap_noGrow_Address);
        mem.W32(s + FH_HIGHWATERPERCENT, 100u);
        mem.W32(s + FH_HIGHWATER, hks_fixedheap_noHighWater_Address);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00436f90: hks_defaultAllocator (hks_state.cpp's hks_default_alloc in the reference): _aligned_malloc(nsize,
    // 0x10), copy osize bytes on a reallocation, _aligned_free the old block. The CRT heap is HksMemory.SysAlloc.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint hks_default_alloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        uint block = 0;
        if (nsize != 0)
        {
            block = mem.SysAlloc(nsize, 0x10, "hks_defaultAllocator");
            if (ptr == 0)
                return block;
            mem.Copy(block, ptr, (int)osize);
        }
        if (ptr != 0)
            mem.SysFree(ptr);
        return block;
    }

    // Test/diagnostic accessors for the HKS words of the heap (no t6mp counterpart; the retail reader of these fields
    // is the empty luiMemoryReport command).
    public static uint hks_fixedheap_bytesInUse(HksMemory mem, uint heap) => mem.U32(heap + BYTESINUSE);
    public static uint hks_fixedheap_bytesReserved(HksMemory mem, uint heap) => mem.U32(heap + BYTESRESERVED);
}
