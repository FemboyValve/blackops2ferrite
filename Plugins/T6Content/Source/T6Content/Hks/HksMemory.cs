using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace T6.Content.Hks;

/// <summary>
/// The emulated 32-bit address space of one LUI VM (T6HksPortContract.md, "Memory model"). Every pointer the
/// transcribed HavokScript VM, LUI and LUI_CoD hold is a <c>uint</c> address into this space and 0 is null, so
/// pointer-hashed table order (hks_table.cpp hashes string keys by address), <c>tostring</c> addresses and GC order
/// come out as retail computes them. Access is little-endian and bounds-checked; an access never spans two regions
/// (every retail object lies inside one allocation), and touching unmapped memory throws
/// <see cref="HksMemoryException"/> (the retail process would have faulted).
///
/// Regions:
/// <list type="bullet">
/// <item><see cref="Map"/> places a region at a fixed address: the PMem blocks (<see cref="LuiMainBase"/>,
/// <see cref="LuiExtraBase"/>) and the t6mp .data globals the LUI port keeps at their retail addresses
/// (LUI_stacks 03270750, LUI_elementPool 03271560, ...).</item>
/// <item><see cref="SysAlloc"/> / <see cref="SysFree"/> model the CRT heap behind hks_defaultAllocator (t6mp 00436f90,
/// <c>_aligned_malloc(n, 0x10)</c>): each block is its own region, placed first-fit in
/// [<see cref="SysHeapBase"/>, <see cref="SysHeapEnd"/>). The CRT's addresses are not reproducible in retail either;
/// first-fit makes ours deterministic run to run.</item>
/// </list>
///
/// PMem base evidence (reported as an open item). LUI_CoD_InitMemory (t6mp 004ebb10) takes "LUI_Main" with
/// PMem_AllocNamed(0x600000, 4, allocType 1) inside Com_Init's "$init" bracket (0088d620, call at 0088d6a4).
/// allocType 1 is the high end of PMem, which PMem_AllocNamed (00705a10 in the engine body) carves downward:
/// <c>pos = (pos - size) &amp; ~(align - 1)</c>. PMem_Init (t6mp 004b2980) sets <c>prim[1].pos = 0x20000000</c> and
/// <c>g_mem.buf = VirtualAlloc(NULL, 0x20000000, MEM_COMMIT, PAGE_READWRITE)</c>, and a PMem pointer is
/// <c>buf + pos</c>. So LUI_Main = buf + 0x20000000 - (earlier high-end allocations) - 0x600000. In the reference
/// Com_Init nothing between the "$init" push and LUI_CoD_InitMemory (Stream_Init 0067c090 touches only static pools)
/// allocates from PMem, so LUI_Main = buf + 0x1fa00000. <c>buf</c> is chosen by the OS: VirtualAlloc returns an
/// allocation-granularity (64 KB) aligned address that no binary evidence fixes, and it must lie above t6mp's image
/// (.data/.bss end near 0x03500000). We take buf = <see cref="PMemBufBase"/> = 0x10000000, which gives
/// LUI_Main = 0x2fa00000 (64 KB aligned, as retail's must be under that derivation). Pointer hashes use address
/// bits 3 and up (<c>(h &gt;&gt; 3 ^ h) &gt;&gt; 5 ^ h</c>), so bits 16+ of the real base still influence the order of
/// tables with more than 256 hash nodes; only a captured retail address can close this.
/// "LUIExtra" (LUI_CoD_AllocExtraFrontendMemory 006fa8b0) is PMem_AllocNamed(0x600000, 4, 1) later, after
/// allocations whose sizes depend on the zones loaded before it; <see cref="LuiExtraBase"/> is a placeholder below
/// LUI_Main with the same alignment.
/// </summary>
internal sealed class HksMemory
{
    /// <summary>g_mem.buf (PMem_Init 004b2980): OS-chosen in retail, see the class comment.</summary>
    public const uint PMemBufBase = 0x10000000;

    /// <summary>g_mem.size / prim[1].pos at PMem_Init: 0x20000000.</summary>
    public const uint PMemSize = 0x20000000;

    /// <summary>LUI_CoD_InitMemory 004ebb10: PMem "LUI_Main", 0x600000 bytes, the fixed heap's base block.</summary>
    public const uint LuiMainSize = 0x600000;

    /// <summary>PMem "LUI_Main" = buf + 0x20000000 - 0x600000 (first high-end allocation of "$init").</summary>
    public const uint LuiMainBase = PMemBufBase + PMemSize - LuiMainSize;

    /// <summary>PMem "LUIExtra" (006fa8b0), 0x600000 bytes. Placeholder address (open item).</summary>
    public const uint LuiExtraBase = LuiMainBase - 0x02000000;

    /// <summary>Range of the modelled CRT heap (<see cref="SysAlloc"/>).</summary>
    public const uint SysHeapBase = 0x40000000;
    public const uint SysHeapEnd = 0x70000000;

    const int PageShift = 16;

    sealed class Region(uint start, byte[] data, string owner)
    {
        public readonly uint Start = start;
        public readonly byte[] Data = data;
        public readonly ulong End = (ulong)start + (ulong)data.Length;
        public readonly string Owner = owner;
    }

    // A page entry that more than one region overlaps: never matches the fast check (End 0), forces the search.
    static readonly Region Shared = new(0, [], "<shared page>");

    readonly List<Region> regions_ = [];             // sorted by Start
    readonly Region?[] pages_ = new Region?[1 << (32 - PageShift)];
    readonly List<(uint Start, uint End)> sysFree_ = [(SysHeapBase, SysHeapEnd)]; // sorted, disjoint

    public HksMemory()
    {
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("HksMemory emulates a little-endian x86 address space");
    }

    /// <summary>Bytes currently mapped.</summary>
    public long MappedBytes { get; private set; }

    // -----------------------------------------------------------------------------------------------------------
    // Regions
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>Maps <paramref name="size"/> zero-filled bytes at <paramref name="start"/>.</summary>
    public void Map(uint start, uint size, string owner)
    {
        if (start < (1u << PageShift) || size == 0 || (ulong)start + size > uint.MaxValue)
            throw new HksMemoryException($"cannot map {size:X} bytes at {start:X8} for {owner}");
        if (size > Array.MaxLength)
            throw new HksMemoryException($"a {size:X}-byte region for {owner} exceeds one managed array");
        int index = 0;
        while (index < regions_.Count && regions_[index].Start < start)
            ++index;
        if (index > 0 && regions_[index - 1].End > start)
            throw new HksMemoryException($"mapping {start:X8}+{size:X} for {owner} overlaps {regions_[index - 1].Owner}");
        if (index < regions_.Count && (ulong)start + size > regions_[index].Start)
            throw new HksMemoryException($"mapping {start:X8}+{size:X} for {owner} overlaps {regions_[index].Owner}");
        var region = new Region(start, new byte[size], owner);
        regions_.Insert(index, region);
        MappedBytes += size;
        RebuildPages(start, (uint)(region.End - 1));
    }

    /// <summary>Unmaps the region that starts at <paramref name="start"/>.</summary>
    public void Unmap(uint start)
    {
        int index = regions_.FindIndex(r => r.Start == start);
        if (index < 0)
            throw new HksMemoryException($"no region starts at {start:X8}");
        var region = regions_[index];
        regions_.RemoveAt(index);
        MappedBytes -= region.Data.LongLength;
        RebuildPages(region.Start, (uint)(region.End - 1));
    }

    /// <summary>True when [<paramref name="address"/>, +<paramref name="count"/>) lies inside one region.</summary>
    public bool IsMapped(uint address, int count) => address != 0 && count >= 0 && Find(address, count) != null;

    void RebuildPages(uint first, uint last)
    {
        for (uint page = first >> PageShift; page <= last >> PageShift; ++page)
        {
            ulong lo = (ulong)page << PageShift, hi = lo + (1u << PageShift);
            Region? only = null;
            foreach (var r in regions_)
            {
                if (r.Start >= hi)
                    break;
                if (r.End <= lo)
                    continue;
                only = only == null ? r : Shared;
            }
            pages_[page] = only;
        }
    }

    Region? Find(uint address, int count)
    {
        int lo = 0, hi = regions_.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var r = regions_[mid];
            if (address < r.Start)
                hi = mid - 1;
            else if (address >= r.End)
                lo = mid + 1;
            else
                return (ulong)address + (ulong)count <= r.End ? r : null;
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    ref byte At(uint address, int count)
    {
        var r = pages_[address >> PageShift];
        if (r != null && address >= r.Start && (ulong)address + (uint)count <= r.End)
            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(r.Data), (nint)(address - r.Start));
        return ref AtSlow(address, count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    ref byte AtSlow(uint address, int count)
    {
        if (address == 0 || count < 0)
            throw new HksMemoryException($"HKS memory access out of bounds: {address:X8}+{count:X}");
        var r = Find(address, count)
            ?? throw new HksMemoryException($"HKS memory access out of bounds: {address:X8}+{count:X}");
        return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(r.Data), (nint)(address - r.Start));
    }

    // -----------------------------------------------------------------------------------------------------------
    // Accessors (little-endian, unaligned allowed as on x86)
    // -----------------------------------------------------------------------------------------------------------

    public byte U8(uint a) => At(a, 1);
    public sbyte I8(uint a) => (sbyte)At(a, 1);
    public ushort U16(uint a) => Unsafe.ReadUnaligned<ushort>(ref At(a, 2));
    public short I16(uint a) => Unsafe.ReadUnaligned<short>(ref At(a, 2));
    public uint U32(uint a) => Unsafe.ReadUnaligned<uint>(ref At(a, 4));
    public int I32(uint a) => Unsafe.ReadUnaligned<int>(ref At(a, 4));
    public float F32(uint a) => Unsafe.ReadUnaligned<float>(ref At(a, 4));

    public void W8(uint a, byte v) => At(a, 1) = v;
    public void W16(uint a, ushort v) => Unsafe.WriteUnaligned(ref At(a, 2), v);
    public void W32(uint a, uint v) => Unsafe.WriteUnaligned(ref At(a, 4), v);
    public void W32(uint a, int v) => Unsafe.WriteUnaligned(ref At(a, 4), v);
    public void WF32(uint a, float v) => Unsafe.WriteUnaligned(ref At(a, 4), v);

    /// <summary>The <paramref name="count"/> bytes at <paramref name="a"/>, writable in place.</summary>
    public Span<byte> Bytes(uint a, int count) =>
        count == 0 ? Span<byte>.Empty : MemoryMarshal.CreateSpan(ref At(a, count), count);

    /// <summary>memmove: overlapping ranges are copied as if through a temporary.</summary>
    public void Copy(uint destination, uint source, int count)
    {
        if (count == 0)
            return;
        Bytes(source, count).CopyTo(Bytes(destination, count));
    }

    /// <summary>memset.</summary>
    public void Fill(uint a, byte value, int count)
    {
        if (count != 0)
            Bytes(a, count).Fill(value);
    }

    /// <summary>Writes <paramref name="data"/> at <paramref name="a"/>.</summary>
    public void Write(uint a, ReadOnlySpan<byte> data)
    {
        if (!data.IsEmpty)
            data.CopyTo(Bytes(a, data.Length));
    }

    /// <summary>The bytes of the NUL-terminated string at <paramref name="a"/> (without the NUL).</summary>
    public ReadOnlySpan<byte> CString(uint a)
    {
        var r = (a == 0 ? null : Find(a, 1))
            ?? throw new HksMemoryException($"HKS memory access out of bounds: {a:X8}+1");
        var tail = r.Data.AsSpan((int)(a - r.Start));
        int n = tail.IndexOf((byte)0);
        if (n < 0)
            throw new HksMemoryException($"unterminated string at {a:X8}");
        return tail[..n];
    }

    // -----------------------------------------------------------------------------------------------------------
    // The CRT heap behind hks_defaultAllocator (00436f90: _aligned_malloc(nsize, 0x10) / _aligned_free)
    // -----------------------------------------------------------------------------------------------------------

    // Windows heap block header (x86: 8 bytes) and _aligned_malloc's bookkeeping (the original pointer, 4 bytes, stored
    // just below the aligned block): the CRT never returns two blocks that touch, so dlmalloc's "new segment is
    // contiguous with an old one" merges (sys_alloc extend-top / prepend) never fire on system memory, as in retail.
    const uint SysHeapHeader = 8;
    const uint SysAlignedHeader = 4;

    readonly Dictionary<uint, (uint Start, uint End)> sysBlocks_ = [];

    /// <summary>_aligned_malloc: a zero-filled block of <paramref name="size"/> bytes, <paramref name="alignment"/>-
    /// aligned, placed first fit with the CRT's per-block overhead in front; 0 when the modelled range is exhausted.
    /// </summary>
    public uint SysAlloc(uint size, uint alignment, string owner)
    {
        if (size == 0 || alignment == 0 || (alignment & (alignment - 1)) != 0)
            throw new HksMemoryException($"bad system allocation {size:X}/{alignment:X} for {owner}");
        // _aligned_malloc(size, align) = malloc(size + (align - 1) + sizeof(void *)), heap blocks 8-byte granular.
        ulong raw = ((ulong)SysHeapHeader + size + (alignment - 1) + SysAlignedHeader + 7) & ~7ul;
        for (int i = 0; i < sysFree_.Count; ++i)
        {
            var (start, end) = sysFree_[i];
            ulong e = start + raw;
            if (e > end)
                continue;
            sysFree_.RemoveAt(i);
            if (e < end)
                sysFree_.Insert(i, ((uint)e, end));
            ulong a = ((ulong)start + SysHeapHeader + SysAlignedHeader + alignment - 1) & ~((ulong)alignment - 1);
            Map((uint)a, size, owner);
            sysBlocks_.Add((uint)a, (start, (uint)e));
            return (uint)a;
        }
        return 0;
    }

    /// <summary>_aligned_free of a block <see cref="SysAlloc"/> returned.</summary>
    public void SysFree(uint address)
    {
        if (!sysBlocks_.Remove(address, out var block))
            throw new HksMemoryException($"SysFree of {address:X8}, which is not a system block");
        Unmap(address);
        var (start, end) = block;
        int at = 0;
        while (at < sysFree_.Count && sysFree_[at].Start < start)
            ++at;
        sysFree_.Insert(at, (start, end));
        // Coalesce with the neighbours.
        if (at + 1 < sysFree_.Count && sysFree_[at].End == sysFree_[at + 1].Start)
        {
            sysFree_[at] = (sysFree_[at].Start, sysFree_[at + 1].End);
            sysFree_.RemoveAt(at + 1);
        }
        if (at > 0 && sysFree_[at - 1].End == sysFree_[at].Start)
        {
            sysFree_[at - 1] = (sysFree_[at - 1].Start, sysFree_[at].End);
            sysFree_.RemoveAt(at);
        }
    }

    /// <summary>Size of the region that starts at <paramref name="address"/>.</summary>
    public uint RegionSize(uint address)
    {
        int index = regions_.FindIndex(r => r.Start == address);
        if (index < 0)
            throw new HksMemoryException($"no region starts at {address:X8}");
        return (uint)regions_[index].Data.Length;
    }
}

/// <summary>An access the retail process would have faulted on (unmapped or out-of-range memory).</summary>
internal sealed class HksMemoryException(string message) : Exception(message);
