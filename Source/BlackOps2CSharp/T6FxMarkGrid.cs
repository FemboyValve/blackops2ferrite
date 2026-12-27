using System.Numerics;

namespace T6.Game;

// Original client density admission (00453d10) and cell conversion (00623610).
// The owning mark scene serializes this mutation after mark spawn/draw workers.
internal sealed class T6FxMarkGrid
{
    internal readonly record struct Cell(short X, short Y, short Z);
    struct Entry { internal Cell Cell; internal ushort Count; internal int Next; }
    readonly int[] heads = new int[256];
    readonly Entry[] entries = new Entry[T6FxMarkPool.MarkCapacity];
    internal int UsedEntries { get; private set; }
    internal T6FxMarkGrid() => Reset();
    internal void Reset() { Array.Fill(heads, -1); UsedEntries = 0; }
    internal static Cell FromPosition(Vector3 position) => new(Convert(position.X), Convert(position.Y), Convert(position.Z));
    static short Convert(float position)
    {
        // mulss rounds to float before the original SSE2 floor and cvttsd2si.
        float scaled = position * 0.05f;
        double floor = Math.Floor(scaled);
        int integer = floor >= int.MinValue && floor <= int.MaxValue ? (int)floor : int.MinValue;
        return unchecked((short)integer);
    }
    internal static int Hash(Cell cell) => unchecked(((ushort)cell.Z * 0x3d -
        (((ushort)cell.Y << 16) | (ushort)cell.X) * 0x4b -
        (((ushort)cell.Z << 16) | (ushort)cell.Y) * 0x5f) & 255);
    internal void Add(Vector3 position)
    {
        Cell cell = FromPosition(position); int bucket = Hash(cell), previous = -1;
        for (int i = heads[bucket]; i != -1; i = entries[i].Next)
        {
            if (entries[i].Cell == cell) { ++entries[i].Count; return; }
            previous = i;
        }
        if (UsedEntries == entries.Length) throw new InvalidOperationException("FX grid exceeds its owning mark pool.");
        int next = UsedEntries++;
        entries[next] = new Entry { Cell = cell, Count = 1, Next = -1 };
        if (previous == -1) heads[bucket] = next; else entries[previous].Next = next;
    }
    internal bool TooManyMarks(Vector3 position)
    {
        Cell cell = FromPosition(position);
        for (int i = heads[Hash(cell)]; i != -1; i = entries[i].Next)
            if (entries[i].Cell == cell) return entries[i].Count >= 8;
        return false;
    }
}
