using System.Runtime.CompilerServices;

namespace T6.Content.Hks;

// ============================================================================
// HavokScript tables (hks::HashTable): C# transcription of hks_pc/hks_table.cpp, t6mp.exe addresses in every banner.
//
// Layout (hks_types.h HksTable): array part of HksObject, hash part of 16-byte nodes preceded by a u32 "next" array
// (next[i] at node - 4*(i+1)), hashmask = -1 and node = 0 when there is no hash part, lastfree walks down from the
// end of the node array (00696820).
//
// Number keys are 32-bit floats; the main position of a number is fistp(round-to-nearest)(key) & mask (006dbab0 /
// 00959b40), strings hash their POINTER: ((p >> 3 ^ p) >> 5 ^ p) & mask, everything else (pointer >> 2) * 0x9e3779b1
// & mask. So pairs() order depends on the heap addresses, which is why the VM runs in the emulated address space.
// ============================================================================
internal static partial class Hks
{
    // ---- float -> int as t6mp compiled it ------------------------------------------------------------------------
    // (int)f in the decompiles is cvttss2si (truncate), ROUND(f) is cvtss2si/fistp under the default control word
    // (round to nearest even). Both give the "integer indefinite" 0x80000000 for NaN and out-of-range values (C#
    // conversions saturate instead, so the range is tested explicitly).

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int hks_ftoi_trunc(float f) =>
        f >= -2147483648f && f < 2147483648f ? (int)f : int.MinValue;

    public static int hks_ftoi_round(float f)
    {
        float r = MathF.Round(f, MidpointRounding.ToEven);
        return r >= -2147483648f && r < 2147483648f ? (int)r : int.MinValue;
    }

    // t6mp 00c8ce18: the log2 byte table (Lua's luaO_log2 table).
    static ReadOnlySpan<byte> hks_log2tab =>
    [
        0, 1, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
    ];

    // ceil(log2(x)) as inlined at 005fb9f0 / 006a4240 / 006d8fa0.
    static int hks_ceillog2(uint x)
    {
        int l = 0;
        --x;
        while (x >= 256)
        {
            l += 8;
            x >>= 8;
        }
        return hks_log2tab[(int)x] + l;
    }

    // t6mp 00959a30: fb2int (float byte -> int) for NEWTABLE sizes.
    public static uint hks_fb2int(uint x)
    {
        if ((x & 0xf8) == 0)
            return x & 7;
        return (1u << (int)(((x & 0xff) >> 3) - 1)) * ((x & 7) + 8);
    }

    // Node array byte size for 2^lsize nodes: 0x14 per node (16 + 4 next), except a single node which gets 0x28
    // (005fb9f0 / 006a4240).
    static uint hks_nodebytes(uint n) => n == 1 ? 0x28u : n * 0x14u;

    static uint hks_nodebase(uint block, int hashmask) => hashmask == 0 ? block + 8 : block + 4 + (uint)hashmask * 4;

    // 0044e6b0: next(n) = *(node - (((n - node) >> 4) * 4 + 4)).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint hks_node_next_slot(uint t, uint n)
    {
        uint node = M.U32(t + HL.HksTable.node);
        return node - (((n - node) >> 4) * 4 + 4);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint hks_node_next(uint t, uint n) => M.U32(hks_node_next_slot(t, n));

    // The three-block allocation of 006e8fb0 (table 0x20 + node bytes + array bytes, categories 0/1/2, with the same
    // retry-and-collect loop as the other allocators; a failure of any block frees the others and retries).
    static void hks_alloc_table_blocks(uint L, uint tsize, uint nbytes, uint abytes, out uint t, out uint n, out uint a)
    {
        var m = M;
        uint g = L_G(L);
        int tries = 0;
        hksC_checkGC(g, L, 3);
        for (; ; )
        {
            t = hks_gAlloc(g, 0, 0, tsize);
            if (t != 0)
            {
                hks_accountTable(g, tsize);
                m.W32(t + HL.HksGCHeader.gch, (tsize << 10) | m.U32(g + HL.global_State.currentwhite));
                m.W32(t + HL.HksGCHeader.next, m.U32(g + HL.global_State.rootgc));
                m.W32(g + HL.global_State.rootgc, t);
            }
            bool ok = t != 0;
            n = 0;
            a = 0;
            if (nbytes != 0)
            {
                n = hks_gAlloc(g, 0, 0, nbytes);
                if (n != 0)
                    hks_accountTable(g, nbytes);
                ok = ok && n != 0;
            }
            if (abytes != 0)
            {
                a = hks_gAlloc(g, 0, 0, abytes);
                if (a != 0)
                    hks_accountTable(g, abytes);
                ok = ok && a != 0;
            }
            if (ok)
                return;
            if (t != 0)
            {
                m.Fill(t + 8, 0, (int)(tsize - 8));
                m.W32(t, m.U32(t) & ~1u);
                t = 0;
            }
            if (n != 0)
            {
                hksM_free(L, n, nbytes, 1);
                n = 0;
            }
            if (a != 0)
            {
                hksM_free(L, a, abytes, 2);
                a = 0;
            }
            hksC_emergencyCollect(g, L);
            ++tries;
            if (tries > 2)
            {
                hksM_outOfMemory(L, nbytes + tsize + abytes);
                tries = 0;
            }
        }
    }

    // 006e8fb0's accounting: totalbytes += n; peak = max (no category counter on this path).
    static void hks_accountTable(uint g, uint bytes)
    {
        var m = M;
        uint total = m.U32(g + HL.global_State.totalbytes) + bytes;
        m.W32(g + HL.global_State.totalbytes, total);
        if (total > m.U32(g + HL.global_State.peakbytes))
            m.W32(g + HL.global_State.peakbytes, total);
    }

    // t6mp 005fb9f0: Table::create(L, narray, nhash).
    public static uint hksH_new(uint L, int narray, int nhash)
    {
        var m = M;
        uint nnodes, nbytes;
        if (nhash == 0)
        {
            nnodes = 0;
            nbytes = 0;
        }
        else
        {
            nnodes = 1u << hks_ceillog2((uint)nhash);
            nbytes = hks_nodebytes(nnodes);
        }
        hks_alloc_table_blocks(L, 0x20, nbytes, (uint)narray * 8, out uint t, out uint nodes, out uint array);
        m.W32(t + HL.HksTable.metatable, 0u);
        m.W32(t + HL.HksTable.hashmask, 0u);
        m.W32(t + HL.HksTable.node, 0u);
        m.W32(t + HL.HksTable.array, 0u);
        m.W32(t + HL.HksTable.sizearray, 0u);
        m.W32(t + HL.HksTable.lastfree, 0u);
        int hashmask = (int)nnodes - 1;
        m.W32(t + HL.HksTable.hashmask, hashmask);
        if (nodes == 0)
        {
            m.W32(t + HL.HksTable.node, 0u);
            m.W32(t + HL.HksTable.lastfree, 0u);
        }
        else
        {
            m.Fill(nodes, 0, (int)nbytes);
            uint node = hks_nodebase(nodes, hashmask);
            m.W32(t + HL.HksTable.node, node);
            m.W32(t + HL.HksTable.lastfree, node + (uint)(hashmask + 1) * HL.HksNode.Size);
        }
        m.W32(t + HL.HksTable.array, array);
        if (array != 0 && narray != 0)
            m.Fill(array, 0, narray * 8);
        m.W32(t + HL.HksTable.sizearray, (uint)narray);
        return t;
    }

    // t6mp 006dbab0: main position of a key.
    static uint hks_mainposition(uint mask, HksObject key)
    {
        uint tag = key.t & 0xf;
        if (tag == HKS_TNUMBER)
            return (uint)hks_ftoi_round(key.n) & mask;
        if (tag != HKS_TSTRING)
            return (key.v >> 2) * 0x9e3779b1u & mask;
        uint h = key.v;
        return ((h >> 3 ^ h) >> 5 ^ h) & mask;
    }

    // t6mp 0044e6b0: raw string-key lookup returning the VALUE (nil when absent). The comparison is against the whole
    // tag word and the pointer.
    public static HksObject hksH_getstr(uint t, uint tag, uint key)
    {
        var m = M;
        uint node = m.U32(t + HL.HksTable.node);
        if (node != 0)
        {
            uint h = key;
            uint n = node + (((h >> 3 ^ h) >> 5 ^ h) & m.U32(t + HL.HksTable.hashmask)) * HL.HksNode.Size;
            do
            {
                if (m.U32(n + HL.HksNode.key) == tag && m.U32(n + HL.HksNode.key + 4) == key)
                    return getobj(n + HL.HksNode.val);
                n = hks_node_next(t, n);
            } while (n != 0);
        }
        return HksObject.Nil;
    }

    // t6mp 0058a580: string-key lookup returning the address of the node's VALUE (0 when absent).
    public static uint hksH_getstr_node(uint t, uint key)
    {
        var m = M;
        uint h = key;
        if (m.I32(t + HL.HksTable.hashmask) == -1)
            return 0;
        uint n = m.U32(t + HL.HksTable.node) + (((h >> 3 ^ h) >> 5 ^ h) & m.U32(t + HL.HksTable.hashmask)) * HL.HksNode.Size;
        while (!(m.U32(n + HL.HksNode.key) == HKS_TSTRING && m.U32(n + HL.HksNode.key + 4) == key))
        {
            n = hks_node_next(t, n);
            if (n == 0)
                return 0;
        }
        return n + HL.HksNode.val;
    }

    // t6mp 004c5730: raw number-key lookup (array part when the key is an integer in range, else the hash chain
    // comparing the float value).
    public static HksObject hksH_getnum(uint t, float key)
    {
        var m = M;
        int i = hks_ftoi_trunc(key);
        uint array = m.U32(t + HL.HksTable.array);
        if (array != 0 && (float)i == key && (uint)(i - 1) < m.U32(t + HL.HksTable.sizearray))
            return getobj(array + (uint)(i - 1) * 8);
        uint node = m.U32(t + HL.HksTable.node);
        if (node != 0)
        {
            uint n = node + ((uint)hks_ftoi_round(key) & m.U32(t + HL.HksTable.hashmask)) * HL.HksNode.Size;
            do
            {
                if ((m.U32(n + HL.HksNode.key) & 0xf) == HKS_TNUMBER && m.F32(n + HL.HksNode.key + 4) == key)
                    return getobj(n + HL.HksNode.val);
                n = hks_node_next(t, n);
            } while (n != 0);
        }
        return HksObject.Nil;
    }

    // t6mp 005f6830: integer-key node lookup in the hash part (caller checks the array).
    public static uint hksH_getint_node(uint t, uint key)
    {
        var m = M;
        uint n = m.U32(t + HL.HksTable.node) + (key & m.U32(t + HL.HksTable.hashmask)) * HL.HksNode.Size;
        do
        {
            if ((m.U32(n + HL.HksNode.key) & 0xf) == HKS_TNUMBER && m.F32(n + HL.HksNode.key + 4) == (float)(int)key)
                return n;
            n = hks_node_next(t, n);
        } while (n != 0);
        return 0;
    }

    // t6mp 00959a60: raw equality of two objects with the same tag.
    public static bool hks_rawequalObj(HksObject a, HksObject b)
    {
        uint tag = a.t & 0xf;
        if (tag == HKS_TNIL)
            return true;
        if (tag == HKS_TBOOLEAN)
            return (a.v != 0) == (b.v != 0);
        if (tag != HKS_TNUMBER)
            return a.v == b.v;
        return a.n == b.n;
    }

    // t6mp 0044f130: generic key -> node (0 when absent). Integer-valued numbers go through the integer path (which
    // does not look at the array part here), strings through the string path.
    public static uint hksH_get_node(uint t, HksObject key)
    {
        var m = M;
        if (m.I32(t + HL.HksTable.hashmask) == -1)
            return 0;
        uint tag = key.t & 0xf;
        if (tag == HKS_TNIL)
            return 0;
        if (tag == HKS_TNUMBER)
        {
            if ((float)hks_ftoi_trunc(key.n) == key.n)
                return hksH_getint_node(t, (uint)hks_ftoi_trunc(key.n));
        }
        else if (tag == HKS_TSTRING)
        {
            uint v = hksH_getstr_node(t, key.v);
            return v == 0 ? 0 : v - 8;
        }
        uint n = m.U32(t + HL.HksTable.node) + hks_mainposition(m.U32(t + HL.HksTable.hashmask), key) * HL.HksNode.Size;
        do
        {
            if ((m.U32(n + HL.HksNode.key) & 0xf) == tag && hks_rawequalObj(getobj(n + HL.HksNode.key), key))
                return n;
            n = hks_node_next(t, n);
        } while (n != 0);
        return 0;
    }

    // t6mp 0054b8f0: value for integer key (array first, then hash).
    public static HksObject hksH_getint(uint t, uint key)
    {
        var m = M;
        if (key - 1 < m.U32(t + HL.HksTable.sizearray))
            return getobj(m.U32(t + HL.HksTable.array) + (key - 1) * 8);
        uint node = m.U32(t + HL.HksTable.node);
        if (node != 0)
        {
            uint n = node + (key & m.U32(t + HL.HksTable.hashmask)) * HL.HksNode.Size;
            do
            {
                if ((m.U32(n + HL.HksNode.key) & 0xf) == HKS_TNUMBER && m.F32(n + HL.HksNode.key + 4) == (float)(int)key)
                    return getobj(n + HL.HksNode.val);
                n = hks_node_next(t, n);
            } while (n != 0);
        }
        return HksObject.Nil;
    }

    // t6mp 00522290: generic raw get by object.
    public static HksObject hksH_get(uint t, HksObject key)
    {
        if ((key.t & 0xf) == HKS_TSTRING)
            return hksH_getstr(t, key.t, key.v);
        if ((key.t & 0xf) == HKS_TNUMBER)
            return hksH_getnum(t, key.n);
        uint n = hksH_get_node(t, key);
        return n != 0 ? getobj(n + HL.HksNode.val) : HksObject.Nil;
    }

    // t6mp 005dea00: resize the array part.
    public static void hksH_resizearray(uint t, uint L, uint nasize)
    {
        var m = M;
        uint oldsize = m.U32(t + HL.HksTable.sizearray);
        uint old = m.U32(t + HL.HksTable.array);
        uint na = hksM_alloc(L, nasize * 8, 2);
        m.W32(t + HL.HksTable.array, na);
        m.W32(t + HL.HksTable.sizearray, nasize);
        m.Fill(na, 0, (int)(nasize * 8));
        m.Copy(na, old, (int)(oldsize * 8));
        if (oldsize != 0)
            hksM_free(L, old, oldsize * 8, 2);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00696820: newkey (desc). Finds a free node (or evicts the colliding node), rehashing when full; returns the
    // node, or 0 with arrayidx set when the rehash moved the key into the array part. `val` is rooted across the
    // rehash (g+0xb0); the resize re-insertions pass none (the new part always has room for them).
    // ---------------------------------------------------------------------------
    static uint hksH_newkey(uint t, uint L, HksObject key, HksObject? val, out int arrayidx)
    {
        var m = M;
        arrayidx = 0;
        for (; ; )
        {
            uint mp, @base, n;
            uint node = m.U32(t + HL.HksTable.node);
            if (node == 0)
            {
                @base = 0;
                mp = 0;
            }
            else
            {
                @base = node;
                mp = @base + hks_mainposition(m.U32(t + HL.HksTable.hashmask), key) * HL.HksNode.Size;
            }
            if (@base != 0 && (m.U32(mp + HL.HksNode.val) & 0xf) == HKS_TNIL)
            {
                n = mp;
            }
            else
            {
                // getfreepos: lastfree walks down to a node with a nil key
                n = m.U32(t + HL.HksTable.lastfree);
                for (; ; )
                {
                    if (n <= @base)
                    {
                        n = 0;
                        break;
                    }
                    uint lastfree = m.U32(t + HL.HksTable.lastfree) - 0x10;
                    m.W32(t + HL.HksTable.lastfree, lastfree);
                    n = lastfree;
                    if ((m.U32(n + HL.HksNode.key) & 0xf) == HKS_TNIL)
                        break;
                }
                if (n == 0)
                {
                    uint g = L_G(L);
                    uint pinned = g + HL.global_State.gc + HL.HksGarbageCollector.pinnedValue;   // g+0xb0
                    if (val is not { } v)
                        throw new HksTrapException(0x00696820, "newkey rehash with no value to root");
                    setobj(pinned, v);
                    hksH_rehash(t, L, key);
                    m.W32(pinned, 0u);
                    if ((key.t & 0xf) == HKS_TNUMBER)
                    {
                        int i = hks_ftoi_trunc(key.n);
                        if ((float)i == key.n && i > 0 && (uint)(i - 1) < m.U32(t + HL.HksTable.sizearray))
                        {
                            arrayidx = i - 1;
                            return 0;
                        }
                    }
                    continue;
                }
                uint othern = @base + hks_mainposition(m.U32(t + HL.HksTable.hashmask), getobj(mp + HL.HksNode.key)) * HL.HksNode.Size;
                if (othern == mp)
                {
                    // new key goes into the free slot, chained after mp
                    m.W32(hks_node_next_slot(t, n), hks_node_next(t, mp));
                    m.W32(hks_node_next_slot(t, mp), n);
                }
                else
                {
                    // colliding node is out of its main position: move it
                    while (hks_node_next(t, othern) != mp)
                        othern = hks_node_next(t, othern);
                    m.W32(hks_node_next_slot(t, othern), n);
                    setobj(n + HL.HksNode.key, getobj(mp + HL.HksNode.key));
                    setobj(n + HL.HksNode.val, getobj(mp + HL.HksNode.val));
                    m.W32(hks_node_next_slot(t, n), hks_node_next(t, mp));
                    if (n < mp)
                    {
                        var k = getobj(n + HL.HksNode.key);
                        var vv = getobj(n + HL.HksNode.val);
                        if (GcPropagating(L))
                            hksC_barrier(t, k);
                        if (GcPropagating(L))
                            hksC_barrier(t, vv);
                    }
                    m.W32(hks_node_next_slot(t, mp), 0u);
                    m.W32(mp + HL.HksNode.val, 0u);
                    m.W32(mp + HL.HksNode.val + 4, 0u);
                    n = mp;
                }
            }
            setobj(n + HL.HksNode.key, key);
            return n;
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00959ad0 / 006d8fa0 / 00557b60: rehash. Counts integer keys per power-of-two slice (nums[]), picks the
    // array size that is at least half full (computesizes), and resizes to (na, total - arrayKeys + 1).
    // ---------------------------------------------------------------------------
    static int hks_countint(HksObject key, Span<int> nums)
    {
        if ((key.t & 0xf) == HKS_TNUMBER)
        {
            int k = hks_ftoi_trunc(key.n);
            if ((float)k == key.n && k > 0 && k < 0x1000001)
            {
                nums[hks_ceillog2((uint)k)]++;
                return 1;
            }
        }
        return 0;
    }

    static uint hks_computesizes(Span<int> nums, ref uint narray)
    {
        uint twotoi = 1;
        uint a = 0;
        uint na = 0;
        uint n = 0;
        int i = 0;
        if (narray == 0)
        {
            narray = 0;
            return 0;
        }
        for (; ; )
        {
            if (nums[i] != 0)
            {
                a += (uint)nums[i];
                if (a > twotoi / 2)
                {
                    n = twotoi;
                    na = a;
                }
            }
            if (a == narray)
                break;
            uint tt = twotoi & 0x7fffffff;
            ++i;
            twotoi *= 2;
            if (tt >= narray)
                break;
        }
        narray = n;
        return na;
    }

    public static void hksH_rehash(uint t, uint L, HksObject extrakey)
    {
        var m = M;
        Span<int> nums = stackalloc int[25];
        uint nasize = 0;
        // numusearray (006d8fa0 first loop): per power-of-two slice of the array part
        {
            uint lg = 0, lo = 1, ttlg = 1;
            uint sizearray = m.U32(t + HL.HksTable.sizearray);
            uint array = m.U32(t + HL.HksTable.array);
            do
            {
                uint lim;
                uint lc = 0;
                if (sizearray < ttlg)
                {
                    lim = sizearray;
                    if (sizearray < lo)
                        break;
                }
                else
                    lim = ttlg;
                if (lo <= lim)
                {
                    for (uint j = lo; j <= lim; ++j)
                        if ((m.U32(array + (j - 1) * 8) & 0xf) != HKS_TNIL)
                            ++lc;
                    lo = lim + 1;
                }
                nums[(int)lg] += (int)lc;
                nasize += lc;
                ++lg;
                ttlg *= 2;
            } while (lg < 0x18);
        }
        uint totaluse = nasize;
        // numusehash (second loop): hash nodes, integer keys 1..0x1000000 also feed nums[]
        int hashmask = m.I32(t + HL.HksTable.hashmask);
        if (hashmask + 1 != 0)
        {
            uint node = m.U32(t + HL.HksTable.node);
            uint n = node + (uint)(hashmask + 1) * HL.HksNode.Size;
            while (n > node)
            {
                n -= HL.HksNode.Size;
                if ((m.U32(n + HL.HksNode.val) & 0xf) != HKS_TNIL)
                {
                    nasize += (uint)hks_countint(getobj(n + HL.HksNode.key), nums);
                    ++totaluse;
                }
            }
        }
        nasize += (uint)hks_countint(extrakey, nums);   // 00959ad0
        uint ause = hks_computesizes(nums, ref nasize);  // 00557b60
        hksH_resize(t, L, nasize, (int)(totaluse - ause) + 1);
        if (GcPropagating(L) && (m.U32(t) & 1) != 0)
            hksC_barrierback(t, L);
    }

    // t6mp 006a4240: HashTable::resize(L, nasize, nhsize).
    public static void hksH_resize(uint t, uint L, uint nasize, int nhsize)
    {
        var m = M;
        uint oldasize = m.U32(t + HL.HksTable.sizearray);
        int oldhmask = m.I32(t + HL.HksTable.hashmask);
        uint oldnode = m.U32(t + HL.HksTable.node);
        int oldnnodes = oldhmask + 1;
        if (nasize > oldasize)
            hksH_resizearray(t, L, nasize);
        if (nhsize == 0)
        {
            m.W32(t + HL.HksTable.hashmask, -1);
            m.W32(t + HL.HksTable.lastfree, 0u);
            m.W32(t + HL.HksTable.node, 0u);
        }
        else
        {
            int lsize = hks_ceillog2((uint)nhsize);
            uint nn = 1u << lsize;
            uint bytes = hks_nodebytes(nn);
            if (lsize > 0x18)
                hks_luaL_error(L, "Table overflow (hash part too big)"u8);
            uint blk = hksM_alloc(L, bytes, 1);
            m.Fill(blk, 0, (int)bytes);
            m.W32(t + HL.HksTable.hashmask, (int)nn - 1);
            uint node = hks_nodebase(blk, (int)nn - 1);
            m.W32(t + HL.HksTable.node, node);
            m.W32(t + HL.HksTable.lastfree, node + nn * HL.HksNode.Size);
        }
        if (nasize < oldasize)
        {
            uint old = m.U32(t + HL.HksTable.array);
            uint na = hksM_alloc(L, nasize * 8, 2);
            m.W32(t + HL.HksTable.array, na);
            m.W32(t + HL.HksTable.sizearray, nasize);
            m.Fill(na, 0, (int)(nasize * 8));
            m.Copy(na, old, (int)(nasize * 8));
            for (uint i = nasize; i < oldasize; ++i)
            {
                var v = getobj(old + i * 8);
                if ((v.t & 0xf) != HKS_TNIL)
                {
                    var k = HksObject.Number((float)(int)(i + 1));
                    uint n = hksH_newkey(t, L, k, null, out _);
                    setobj(n + HL.HksNode.val, v);
                }
            }
            hksM_free(L, old, oldasize * 8, 2);
        }
        // re-insert the old hash part, top down
        if (oldhmask >= 0)
        {
            uint n = oldnode + (uint)oldhmask * HL.HksNode.Size;
            for (int i = oldhmask; i >= 0; --i, n -= HL.HksNode.Size)
            {
                if ((m.U32(n + HL.HksNode.val) & 0xf) != HKS_TNIL)
                {
                    var key = getobj(n + HL.HksNode.key);
                    if ((key.t & 0xf) == HKS_TNUMBER)
                    {
                        int k = hks_ftoi_trunc(key.n);
                        if ((float)k == key.n && k > 0 && (uint)(k - 1) < m.U32(t + HL.HksTable.sizearray))
                        {
                            setobj(m.U32(t + HL.HksTable.array) + (uint)(k - 1) * 8, getobj(n + HL.HksNode.val));
                            continue;
                        }
                    }
                    uint nn = hksH_newkey(t, L, key, null, out _);
                    setobj(nn + HL.HksNode.val, getobj(n + HL.HksNode.val));
                }
            }
        }
        if (oldnnodes != 0)
        {
            uint bytes, blk;
            if (oldnnodes == 1)
            {
                bytes = 0x28;
                blk = oldnode - 8;
            }
            else
            {
                bytes = (uint)oldnnodes * 0x14;
                blk = oldnode - (uint)oldnnodes * 4;
            }
            hksM_free(L, blk, bytes, 1);
        }
    }

    // t6mp 005dcf20: HashTable::insert(L, key, value).
    public static void hksH_insert(uint t, uint L, HksObject key, HksObject val)
    {
        if ((key.t & 0xf) == HKS_TNIL)
            hks_luaL_error(L, "table index is nil"u8);
        uint n = hksH_get_node(t, key);
        if (n != 0)
        {
            setobj(n + HL.HksNode.val, val);
            return;
        }
        n = hksH_newkey(t, L, key, val, out int idx);
        if (n == 0)
        {
            setobj(M.U32(t + HL.HksTable.array) + (uint)idx * 8, val);
            return;
        }
        if (GcPropagating(L))
            hksC_barrier(t, key);
        setobj(n + HL.HksNode.val, val);
    }

    // t6mp 005977e0: rawset (desc): integer keys in range go to the array part, NaN keys error, everything else
    // through insert; barrier on the value.
    public static void hksH_set(uint t, uint L, HksObject key, HksObject val)
    {
        var m = M;
        if ((key.t & 0xf) == HKS_TNUMBER)
        {
            float f = key.n;
            int i = hks_ftoi_trunc(f);
            if ((float)i == f)
            {
                if (i > 0 && (uint)(i - 1) < m.U32(t + HL.HksTable.sizearray))
                {
                    setobj(m.U32(t + HL.HksTable.array) + (uint)(i - 1) * 8, val);
                    if (!GcPropagating(L))
                        return;
                    hksC_barrier(t, val);
                    return;
                }
            }
            else if (float.IsNaN(f))
                hks_luaL_error(L, "table index is NaN"u8);
        }
        hksH_insert(t, L, key, val);
        if (GcPropagating(L))
            hksC_barrier(t, val);
    }

    // t6mp 005208c0: rawset with a string key.
    public static void hksH_setstr(uint t, uint L, uint key, HksObject val)
    {
        uint slot = hksH_getstr_node(t, key);
        if (slot == 0)
        {
            var k = HksObject.Of(HKS_TSTRING, key);
            uint n = hksH_newkey(t, L, k, val, out int idx);
            if (GcPropagating(L))
                hksC_barrier(t, k);
            if (n == 0)
                setobj(M.U32(t + HL.HksTable.array) + (uint)idx * 8, val);
            else
                setobj(n + HL.HksNode.val, val);
            if (GcPropagating(L))
                hksC_barrier(t, val);
            return;
        }
        setobj(slot, val);
        if (GcPropagating(L))
            hksC_barrier(t, val);
    }

    // t6mp 0040c7c0: Hks_TableSetNum.
    public static void hksH_setnum(uint t, uint L, float key, HksObject val)
    {
        var m = M;
        int i = hks_ftoi_trunc(key);
        if ((float)i == key)
        {
            if (i > 0 && (uint)(i - 1) < m.U32(t + HL.HksTable.sizearray))
            {
                setobj(m.U32(t + HL.HksTable.array) + (uint)(i - 1) * 8, val);
                if (!GcPropagating(L))
                    return;
                hksC_barrier(t, val);
                return;
            }
        }
        else if (float.IsNaN(key))
            hks_luaL_error(L, "table index is NaN"u8);
        hksH_insert(t, L, HksObject.Number(key), val);
        if (GcPropagating(L))
            hksC_barrier(t, val);
    }

    // t6mp 006e4880: luaH_getn (desc): binary search for a border.
    public static uint hksH_getn(uint t)
    {
        var m = M;
        uint j = m.U32(t + HL.HksTable.sizearray);
        uint array = m.U32(t + HL.HksTable.array);
        if (j != 0 && (m.U32(array + (j - 1) * 8) & 0xf) == HKS_TNIL)
        {
            uint i = 0;
            if (j < 2)
                return 0;
            while (j - i > 1)
            {
                uint mid = (i + j) / 2;
                if ((m.U32(array + (mid - 1) * 8) & 0xf) == HKS_TNIL)
                    j = mid;
                else
                    i = mid;
            }
            return i;
        }
        if (m.I32(t + HL.HksTable.hashmask) == -1)
            return j;
        {
            uint i = j;
            ++j;
            uint n = hksH_getint_node(t, j);
            while (n != 0 && (m.U32(n + HL.HksNode.val) & 0xf) != HKS_TNIL)
            {
                uint nj = j * 2;
                if (nj > 0x7fffffff)
                {
                    // overflow: linear search
                    uint k = 1;
                    uint sizearray = m.U32(t + HL.HksTable.sizearray);
                    if (sizearray != 0)
                    {
                        uint p = array;
                        for (; k <= sizearray; ++k, p += 8)
                            if ((m.U32(p) & 0xf) == HKS_TNIL)
                                return k - 1;
                    }
                    while (hksH_getint_node(t, k) != 0)
                        ++k;
                    return k - 1;
                }
                i = j;
                j = nj;
                n = hksH_getint_node(t, j);
            }
            while (j - i > 1)
            {
                uint mid = (i + j) / 2;
                n = hksH_getint_node(t, mid);
                if (n != 0 && (m.U32(n + HL.HksNode.val) & 0xf) != HKS_TNIL)
                    i = mid;
                else
                    j = mid;
            }
            return i;
        }
    }

    // t6mp 00402400: continue a `next` scan through the node array from `n`; writes *key / *val.
    static bool hks_next_node(uint t, uint n, uint key, uint val)
    {
        var m = M;
        uint node = m.U32(t + HL.HksTable.node);
        if (node != 0)
        {
            uint end = node + (uint)(m.I32(t + HL.HksTable.hashmask) + 1) * HL.HksNode.Size;
            for (; n < end; n += HL.HksNode.Size)
            {
                if ((m.U32(n + HL.HksNode.val) & 0xf) != HKS_TNIL)
                {
                    var k = getobj(n + HL.HksNode.key);
                    var v = getobj(n + HL.HksNode.val);
                    setobj(key, k);
                    setobj(val, v);
                    return true;
                }
            }
        }
        return false;
    }

    // t6mp 00491d90: `next` from an array index (key nil => start).
    static bool hks_next_array(uint t, uint key, uint val)
    {
        var m = M;
        uint i = (m.U32(key) & 0xf) == HKS_TNIL ? 0 : (uint)hks_ftoi_round(m.F32(key + 4));
        uint n = m.U32(t + HL.HksTable.sizearray);
        uint array = m.U32(t + HL.HksTable.array);
        if (i < n)
        {
            uint p = array + i * 8;
            for (; i < n; ++i, p += 8)
                if ((m.U32(p) & 0xf) != HKS_TNIL)
                    break;
        }
        if (i != n)
        {
            m.WF32(key + 4, (float)(int)(i + 1));
            m.W32(key, HKS_TNUMBER);
            setobj(val, getobj(array + i * 8));
            return true;
        }
        return hks_next_node(t, m.U32(t + HL.HksTable.node), key, val);
    }

    // t6mp 00455730: luaH_next (desc): *key is the previous key (nil to start); writes the next key/value. False at
    // the end (retail returns the value tag word; the callers test `& 0xf`).
    public static bool hksH_next(uint t, uint key, uint val)
    {
        var m = M;
        uint tag = m.U32(key) & 0xf;
        if (tag == HKS_TNIL)
            return hks_next_array(t, key, val);
        if (m.U32(t + HL.HksTable.sizearray) != 0 && tag == HKS_TNUMBER)
        {
            float f = m.F32(key + 4);
            int i = hks_ftoi_trunc(f);
            if ((float)i == f && i > 0 && (uint)(i - 1) < m.U32(t + HL.HksTable.sizearray))
                return hks_next_array(t, key, val);
        }
        uint n = hksH_get_node(t, getobj(key));
        if (n != 0)
            return hks_next_node(t, n + HL.HksNode.Size, key, val);
        return false;
    }

    // t6mp 00614800: the `hpairs` iterator state advance used by TFORLOOP's inline fast path: ctl = {1, index} walks
    // the array then the nodes.
    public static void hksH_next_index(uint t, uint ctl, uint key, uint val)
    {
        var m = M;
        uint i = m.U32(ctl + 4);
        uint sizearray = m.U32(t + HL.HksTable.sizearray);
        uint limit = sizearray + 1 + m.U32(t + HL.HksTable.hashmask);
        for (; i < limit; ++i)
        {
            if (i < sizearray)
            {
                uint slot = m.U32(t + HL.HksTable.array) + i * 8;
                if ((m.U32(slot) & 0xf) != HKS_TNIL)
                {
                    m.WF32(key + 4, (float)(int)(i + 1));
                    m.W32(key, HKS_TNUMBER);
                    setobj(val, getobj(slot));
                    m.W32(ctl + 4, i + 1);
                    m.W32(ctl, 1u);
                    return;
                }
            }
            else
            {
                uint n = m.U32(t + HL.HksTable.node) + (i - sizearray) * HL.HksNode.Size;
                if ((m.U32(n + HL.HksNode.val) & 0xf) != HKS_TNIL)
                {
                    var v = getobj(n + HL.HksNode.val);
                    var k = getobj(n + HL.HksNode.key);
                    setobj(val, v);
                    setobj(key, k);
                    m.W32(ctl + 4, i + 1);
                    m.W32(ctl, 1u);
                    return;
                }
            }
        }
        m.W32(ctl, 0u);
    }

    // t6mp 00555a40: make sure the array part holds n entries (SETLIST with an open count).
    public static void hksH_ensurearray(uint t, uint L, uint n)
    {
        var m = M;
        if (m.U32(t + HL.HksTable.sizearray) < n)
        {
            hksH_resize(t, L, n, m.I32(t + HL.HksTable.hashmask) + 1);
            if (GcPropagating(L) && (m.U32(t) & 1) != 0)
                hksC_barrierback(t, L);
        }
    }

    // t6mp 0055eac0: SETLIST body: grow to `last` then copy [first..last] from the stack slots at `src`.
    public static void hksH_setlist(uint t, uint L, uint first, uint last, uint src)
    {
        var m = M;
        uint sizearray = m.U32(t + HL.HksTable.sizearray);
        if (sizearray < last && sizearray < last + 1)
        {
            hksH_resize(t, L, last + 1, m.I32(t + HL.HksTable.hashmask) + 1);
            if (GcPropagating(L) && (m.U32(t) & 1) != 0)
                hksC_barrierback(t, L);
        }
        for (uint n = last - first + 1; n != 0; --n, ++first, src += 8)
        {
            var v = getobj(src);
            setobj(m.U32(t + HL.HksTable.array) + (first - 1) * 8, v);
            if (GcPropagating(L))
                hksC_barrier(t, v);
        }
    }

    // t6mp 0049dc70: lua_rawseti helper (grows the array part when needed).
    public static void hksH_setarrayvalue(uint t, uint L, uint idx, HksObject val)
    {
        var m = M;
        if (m.U32(t + HL.HksTable.sizearray) < idx)
        {
            hksH_resize(t, L, idx, m.I32(t + HL.HksTable.hashmask) + 1);
            if (GcPropagating(L) && (m.U32(t) & 1) != 0)
                hksC_barrierback(t, L);
        }
        setobj(m.U32(t + HL.HksTable.array) + (idx - 1) * 8, val);
        if (GcPropagating(L))
            hksC_barrier(t, val);
    }
}
