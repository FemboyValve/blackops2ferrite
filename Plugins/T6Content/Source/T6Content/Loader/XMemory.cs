using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace T6.Content.Loader;

/// <summary>
/// The one 32-bit address space every zone of an <see cref="XAssetDatabase"/> is loaded into. Retail's zone blocks,
/// asset pools and script strings all live in the process's single address space, so a pointer one zone holds to an
/// asset another zone registered is an ordinary pointer; this space keeps that property: every address is global
/// and 0 is null. It is backed by segments (one per zone allocation, one per pool/string arena chunk) so a zone's
/// memory can be released without moving anything else, and so no single managed array has to hold the whole space.
/// An access never spans segments (every retail object lies inside one allocation).
/// Threads: retail's zone memory is plain process memory, read by the main thread (the UI) while the database thread
/// maps and fills the next zone. The segment table is copy-on-write for the same property here: mapping or
/// unmapping publishes a new table (writers are serialised), and a reader resolves an address against the table it
/// read, so reading a mapped segment never races a concurrent Map/Unmap of another one. The last-hit cache belongs to
/// the table it was found in, so a hit one thread records while another unmaps that segment dies with the old table
/// (a shared cache could keep the dead segment and serve a later segment mapped at the same addresses from it).
/// </summary>
internal sealed class XMemory
{
    sealed class Segment(uint start, byte[] data, string owner)
    {
        public readonly uint Start = start;
        public readonly byte[] Data = data;
        public readonly ulong End = (ulong)start + (ulong)data.Length;
        public readonly string Owner = owner;
    }

    // Sorted by Start; a handful of entries (resident zones, the map zones, arena chunks). Replaced, never mutated
    // (copy-on-write under writeLock_).
    // The published segment table and its last-hit cache: the cache lives in the table object, so a hit can only
    // be served by the table it was found in.
    sealed class Table(Segment[] segments)
    {
        public readonly Segment[] Segments = segments;
        public Segment? Last;
    }
    Table table_ = new([]);
    readonly object writeLock_ = new();

    /// <summary>Bytes currently mapped.</summary>
    public long MappedBytes { get; private set; }

    /// <summary>Maps <paramref name="size"/> zero-filled bytes at <paramref name="start"/>.</summary>
    public void Map(uint start, uint size, string owner)
    {
        if (start == 0 || size == 0 || (ulong)start + size > uint.MaxValue)
            throw new ZoneMemoryException($"cannot map {size} bytes at {start:X8} for {owner}");
        if (size > Array.MaxLength)
            throw new ZoneMemoryException($"a {size}-byte allocation for {owner} exceeds one managed array");
        lock (writeLock_)
        {
            var segments = table_.Segments;
            int index = 0;
            while (index < segments.Length && segments[index].Start < start)
                ++index;
            if (index > 0 && segments[index - 1].End > start)
                throw new ZoneMemoryException($"mapping {start:X8}+{size} for {owner} overlaps {segments[index - 1].Owner}");
            if (index < segments.Length && (ulong)start + size > segments[index].Start)
                throw new ZoneMemoryException($"mapping {start:X8}+{size} for {owner} overlaps {segments[index].Owner}");
            var next = new Segment[segments.Length + 1];
            Array.Copy(segments, next, index);
            next[index] = new Segment(start, new byte[size], owner);
            Array.Copy(segments, index, next, index + 1, segments.Length - index);
            Volatile.Write(ref table_, new Table(next));
            MappedBytes += size;
        }
    }

    /// <summary>Unmaps the segment that starts at <paramref name="start"/>.</summary>
    public void Unmap(uint start)
    {
        lock (writeLock_)
        {
            var segments = table_.Segments;
            int index = Array.FindIndex(segments, s => s.Start == start);
            if (index < 0)
                throw new ZoneMemoryException($"no segment starts at {start:X8}");
            MappedBytes -= segments[index].Data.LongLength;
            var next = new Segment[segments.Length - 1];
            Array.Copy(segments, next, index);
            Array.Copy(segments, index + 1, next, index, segments.Length - index - 1);
            Volatile.Write(ref table_, new Table(next));
        }
    }

    public void Clear()
    {
        lock (writeLock_)
        {
            Volatile.Write(ref table_, new Table([]));
            MappedBytes = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Segment Locate(uint address, int count)
    {
        var table = Volatile.Read(ref table_);
        var last = table.Last;
        if (last != null && address >= last.Start && (ulong)address + (ulong)count <= last.End)
            return last;
        return LocateSlow(table, address, count);
    }

    static Segment LocateSlow(Table table, uint address, int count)
    {
        var segments = table.Segments;
        int lo = 0, hi = segments.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var s = segments[mid];
            if (address < s.Start)
                hi = mid - 1;
            else if (address >= s.End)
                lo = mid + 1;
            else
            {
                if ((ulong)address + (ulong)count > s.End)
                    break;
                table.Last = s;
                return s;
            }
        }
        throw new ZoneMemoryException($"zone memory access out of bounds: {address:X8}+{count}");
    }

    /// <summary>Returns the backing array and start/end bounds of the segment containing <paramref name="address"/>.</summary>
    internal bool TryGetSegmentBacking(uint address, out byte[] data, out uint start, out ulong end)
    {
        if (address != 0)
        {
            var s = Locate(address, 1);
            data = s.Data;
            start = s.Start;
            end = s.End;
            return true;
        }
        data = [];
        start = 0;
        end = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> Span(uint address, int count)
    {
        if (address == 0 || count < 0)
            throw new ZoneMemoryException($"zone memory access out of bounds: {address:X8}+{count}");
        var s = Locate(address, count);
        return s.Data.AsSpan((int)(address - s.Start), count);
    }

    /// <summary>The rest of the segment that holds <paramref name="address"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> Tail(uint address)
    {
        if (address == 0)
            throw new ZoneMemoryException("zone memory access out of bounds: null");
        var s = Locate(address, 1);
        return s.Data.AsSpan((int)(address - s.Start));
    }

    /// <summary>Writable tail of the segment that holds <paramref name="address"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Span<byte> WritableTail(uint address)
    {
        if (address == 0)
            throw new ZoneMemoryException("zone memory access out of bounds: null");
        var s = Locate(address, 1);
        return s.Data.AsSpan((int)(address - s.Start));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte U8(uint a) => Span(a, 1)[0];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort U16(uint a) => BinaryPrimitives.ReadUInt16LittleEndian(Span(a, 2));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short I16(uint a) => BinaryPrimitives.ReadInt16LittleEndian(Span(a, 2));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint U32(uint a) => BinaryPrimitives.ReadUInt32LittleEndian(Span(a, 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int I32(uint a) => BinaryPrimitives.ReadInt32LittleEndian(Span(a, 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float F32(uint a) => BinaryPrimitives.ReadSingleLittleEndian(Span(a, 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void W32(uint a, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Span(a, 4), v);

    /// <summary>The NUL-terminated Latin-1 string at <paramref name="a"/>.</summary>
    public string CString(uint a)
    {
        var tail = Tail(a);
        int n = tail.IndexOf((byte)0);
        if (n < 0)
            throw new ZoneMemoryException("unterminated zone string");
        return Encoding.Latin1.GetString(tail[..n]);
    }

    public void Copy(uint destination, uint source, int count) => Span(source, count).CopyTo(Span(destination, count));
}
