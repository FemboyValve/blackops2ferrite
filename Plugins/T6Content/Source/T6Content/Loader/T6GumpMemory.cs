namespace T6.Content.Loader;

/// <summary>Original ZM DB_GumpMemAlloc/Free/FreeAll, with an explicit managed allocation boundary.
/// Owns real eight-block heaps and their four physical slices; it publishes no client completion.</summary>
internal sealed class T6GumpMemory(Func<uint, uint, uint> allocate, Action<uint> free)
{
    internal const uint NoWork = uint.MaxValue;
    readonly uint[] bases_ = new uint[8], strides_ = new uint[8];
    readonly bool[,] used_ = new bool[4, 8];
    readonly string[] names_ = ["", "", "", ""];
    internal int Count { get; private set; }
    internal uint LoadMask { get; set; } = NoWork;
    internal uint UnloadMask { get; set; } = NoWork;
    internal uint Stride(int block) => strides_[block];
    internal uint Base(int block) => bases_[block];
    internal bool Used(int physical, int block) => used_[physical, block];
    internal string Name(int physical) => names_[physical];

    static int Physical(uint mask)
    {
        for (int i = 0; i < 4; ++i) if ((mask & (1u << i)) != 0) return i;
        return 0;
    }

    // 00401a30..00401b91. Retained blocks never grow with a later request.
    internal uint Allocate(uint size, int block, uint location, string? filename)
    {
        if ((uint)block >= 8) throw new ArgumentOutOfRangeException(nameof(block));
        int physical = Physical(LoadMask);
        int length = filename?.IndexOf('\0') ?? 0;
        if (length < 0) length = filename!.Length;
        names_[physical] = filename is null ? "" : filename[..Math.Min(length, 63)];
        if (Count == 0) Count = physical + 1;
        if (bases_[block] == 0)
        {
            strides_[block] = unchecked(size + 0x40e) & 0xfffffc00;
            for (int i = 0; i < 4; ++i) used_[i, block] = false;
            bases_[block] = allocate(unchecked(strides_[block] * (uint)Count), location);
            if (bases_[block] == 0) throw new ZoneMemoryException("Could not allocate gump heap");
        }
        used_[physical, block] = true;
        return unchecked(bases_[block] + strides_[block] * (uint)physical);
    }

    // 00702260..007022fe. The original ABI is (base, block, flags): the owner
    // ignores base/flags and reads block from entry ESP+8 (callsite005662cb..d6).
    // A replacement in progress keeps backing allocations even when unused.
    internal void Free(int block, bool loadInProgress)
    {
        if ((uint)block >= 8) throw new ArgumentOutOfRangeException(nameof(block));
        if (UnloadMask == NoWork) return;
        int physical = Physical(UnloadMask);
        names_[physical] = "";
        used_[physical, block] = false;
        if (loadInProgress) return;
        for (int b = 0; b < 8; ++b)
            for (int i = 0; i < Count; ++i)
                if (used_[i, b]) return;
        FreeAll();
    }

    // 004f9610..004f9687. The backend releases each mapped block; named PMem itself is not emulated.
    internal void FreeAll()
    {
        if (Count != 0)
        {
            for (int b = 0; b < 8; ++b)
            {
                if (bases_[b] != 0) free(bases_[b]);
                bases_[b] = strides_[b] = 0;
                for (int i = 0; i < 4; ++i) used_[i, b] = false;
            }
            Count = 0;
        }
        LoadMask = UnloadMask = NoWork;
    }
}
