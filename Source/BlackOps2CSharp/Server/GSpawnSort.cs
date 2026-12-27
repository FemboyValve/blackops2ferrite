using System.Runtime.CompilerServices;

namespace T6.Game;

// ============================================================================
// MSVC (VS2010) std::sort as instantiated by g_spawnsystem_mp: the algorithm decides the order of equal elements, so the
// spawn system cannot call a stable or unstable library sort. Retail has three instantiations of the one template, all
// reproduced by this class with the element type and the less-than predicate as parameters:
//
//   compare_spawnpoint_sort        SpawnPoint (0xc0 bytes) ascending on origin[g_sortAxis]          std::_Sort 005f98c0
//                                  (t6mp 00528560)     SortPoints, SpawnSystem_Load
//   compare_spawninfluencer_sort   SpawnInfluencer* (4 bytes) ascending on bounds.v[0]               std::_Sort 005f9a10
//                                  (t6mp 00433580)     the per-frame resort in G_RunFrame
//   compare_spawnpoint_score_sort  int (spawn point index) descending on spawnPoints[i].weight[team] std::_Sort 005f9b00
//                                  (t6mp 0048fec0)     UpdateSpawnPointsForPlayer
//
// The template (the VS2010 <algorithm>: `_Sort`, `_Unguarded_partition`, `_Median`, `_Med3`, `_Insertion_sort1`,
// `_Make_heap`, `_Adjust_heap`, `_Push_heap`, `_Sort_heap`, `_Pop_heap`), the introsort limits (_ISORT_MAX 32, the
// division budget `_Ideal = _Ideal / 2 + _Ideal / 4`) and the comparator calls are those of the disassembly; the
// predicate is called as `_Pred(a, b)` meaning "a is ordered before b", and every comparison retail makes is one
// `comiss key(b), key(a); ja`, i.e. exactly `key(a) < key(b)` with a NaN key false in both directions.
// `Tools/spawn_sort_oracle.py` runs the three t6mp instantiations in unicorn over tie-heavy workloads and
// `T6ContentTests`-style `spawn-sort` compares this port byte for byte.
// ============================================================================

/// <summary>The strict-weak-ordering predicate of one instantiation: <c>Less(a, b)</c> is retail's <c>_Pred(a, b)</c>.</summary>
internal interface ISpawnLess<T> where T : unmanaged
{
    bool Less(in T a, in T b);
}

internal static class MsvcSort
{
    const int ISORT_MAX = 32;

    /// <summary>std::_Sort(_First, _Last, _Ideal, _Pred) over [first, last) of <paramref name="a"/>.</summary>
    public static void Sort<T, TPred>(Span<T> a, int first, int last, int ideal, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        int count;
        for (; ISORT_MAX < (count = last - first) && 0 < ideal;)
        {
            // divide and conquer by quicksort
            UnguardedPartition(a, first, last, pred, out int midFirst, out int midLast);
            ideal /= 2;
            ideal += ideal / 2;   // allow 1.5 log2(N) divisions
            if (midFirst - first < last - midLast)
            {
                Sort(a, first, midFirst, ideal, pred);
                first = midLast;
            }
            else
            {
                Sort(a, midLast, last, ideal, pred);
                last = midFirst;
            }
        }

        if (ISORT_MAX < count)
        {
            // heap sort if too many divisions
            MakeHeap(a, first, last, pred);
            SortHeap(a, first, last, pred);
        }
        else if (1 < count)
        {
            InsertionSort(a, first, last, pred);   // small, insertion sort
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IterSwap<T>(Span<T> a, int x, int y) where T : unmanaged => (a[x], a[y]) = (a[y], a[x]);

    // std::_Unguarded_partition
    static void UnguardedPartition<T, TPred>(Span<T> a, int first, int last, TPred pred, out int pfirstOut, out int plastOut)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        int mid = first + (last - first) / 2;
        Median(a, first, mid, last - 1, pred);
        int pfirst = mid;
        int plast = pfirst + 1;

        while (first < pfirst && !pred.Less(a[pfirst - 1], a[pfirst]) && !pred.Less(a[pfirst], a[pfirst - 1]))
            --pfirst;
        while (plast < last && !pred.Less(a[plast], a[pfirst]) && !pred.Less(a[pfirst], a[plast]))
            ++plast;

        int gfirst = plast;
        int glast = pfirst;

        for (; ; )
        {
            // partition
            for (; gfirst < last; ++gfirst)
            {
                if (pred.Less(a[pfirst], a[gfirst]))
                {
                }
                else if (pred.Less(a[gfirst], a[pfirst]))
                    break;
                else
                    IterSwap(a, plast++, gfirst);
            }
            for (; first < glast; --glast)
            {
                if (pred.Less(a[glast - 1], a[pfirst]))
                {
                }
                else if (pred.Less(a[pfirst], a[glast - 1]))
                    break;
                else
                    IterSwap(a, --pfirst, glast - 1);
            }
            if (glast == first && gfirst == last)
            {
                pfirstOut = pfirst;
                plastOut = plast;
                return;
            }

            if (glast == first)
            {
                // no room at bottom, rotate pivot upward
                if (plast != gfirst)
                    IterSwap(a, pfirst, plast);
                ++plast;
                IterSwap(a, pfirst++, gfirst++);
            }
            else if (gfirst == last)
            {
                // no room at top, rotate pivot downward
                if (--glast != --pfirst)
                    IterSwap(a, glast, pfirst);
                IterSwap(a, pfirst, --plast);
            }
            else
            {
                IterSwap(a, gfirst++, --glast);
            }
        }
    }

    // std::_Median
    static void Median<T, TPred>(Span<T> a, int first, int mid, int last, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        if (40 < last - first)
        {
            // median of nine
            int step = (last - first + 1) / 8;
            Med3(a, first, first + step, first + 2 * step, pred);
            Med3(a, mid - step, mid, mid + step, pred);
            Med3(a, last - 2 * step, last - step, last, pred);
            Med3(a, first + step, mid, last - step, pred);
        }
        else
        {
            Med3(a, first, mid, last, pred);
        }
    }

    // std::_Med3: sort median element to middle
    static void Med3<T, TPred>(Span<T> a, int first, int mid, int last, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        if (pred.Less(a[mid], a[first]))
            IterSwap(a, mid, first);
        if (pred.Less(a[last], a[mid]))
        {
            // swap middle and last, then test first again
            IterSwap(a, last, mid);
            if (pred.Less(a[mid], a[first]))
                IterSwap(a, mid, first);
        }
    }

    // std::_Insertion_sort1
    static void InsertionSort<T, TPred>(Span<T> a, int first, int last, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        if (first == last)
            return;
        for (int next = first; ++next != last;)
        {
            if (pred.Less(a[next], a[first]))
            {
                // found new earliest element, rotate to front
                T val = a[next];
                for (int i = next; i > first; --i)
                    a[i] = a[i - 1];   // std::copy_backward(first, next, next + 1)
                a[first] = val;
            }
            else
            {
                // look for insertion point after first
                int dest = next;
                T val = a[next];
                for (int prev = next; pred.Less(val, a[--prev]); dest = prev)
                    a[dest] = a[prev];   // move hole down
                a[dest] = val;           // insert element in hole
            }
        }
    }

    // std::_Make_heap
    static void MakeHeap<T, TPred>(Span<T> a, int first, int last, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        int bottom = last - first;
        for (int hole = bottom / 2; 0 < hole;)
        {
            // reheap top half, bottom to top
            --hole;
            T val = a[first + hole];
            AdjustHeap(a, first, hole, bottom, val, pred);
        }
    }

    // std::_Adjust_heap: percolate hole to bottom, then push val
    static void AdjustHeap<T, TPred>(Span<T> a, int first, int hole, int bottom, T val, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        int top = hole;
        int idx = 2 * hole + 2;

        for (; idx < bottom; idx = 2 * idx + 2)
        {
            // move hole down to larger child
            if (pred.Less(a[first + idx], a[first + (idx - 1)]))
                --idx;
            a[first + hole] = a[first + idx];
            hole = idx;
        }

        if (idx == bottom)
        {
            // only child at bottom, move hole down to it
            a[first + hole] = a[first + (bottom - 1)];
            hole = bottom - 1;
        }
        PushHeap(a, first, hole, top, val, pred);
    }

    // std::_Push_heap: percolate hole to top or where val belongs
    static void PushHeap<T, TPred>(Span<T> a, int first, int hole, int top, T val, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        for (int idx = (hole - 1) / 2; top < hole && pred.Less(a[first + idx], val); idx = (hole - 1) / 2)
        {
            // move hole up to parent
            a[first + hole] = a[first + idx];
            hole = idx;
        }
        a[first + hole] = val;   // drop val into final hole
    }

    // std::_Sort_heap: order heap by repeatedly popping
    static void SortHeap<T, TPred>(Span<T> a, int first, int last, TPred pred)
        where T : unmanaged where TPred : struct, ISpawnLess<T>
    {
        for (; 1 < last - first; --last)
        {
            // std::_Pop_heap(first, last): pop *first to *(last - 1) and reheap
            T val = a[last - 1];
            a[last - 1] = a[first];
            AdjustHeap(a, first, 0, last - 1 - first, val, pred);
        }
    }
}

/// <summary>compare_spawnpoint_sort: ascending on origin.v[g_sortAxis] (the 0xc0-byte SpawnPoint's first floats).</summary>
internal readonly struct SpawnPointLess : ISpawnLess<SpawnPointRec>
{
    public bool Less(in SpawnPointRec a, in SpawnPointRec b) => a.Origin(SS.g_sortAxis) < b.Origin(SS.g_sortAxis);
}

/// <summary>compare_spawninfluencer_sort: ascending on (*it)->bounds.v[0] of the pointed influencers (a pointer is its
/// address in the game's memory).</summary>
internal readonly struct SpawnInfluencerLess(T6GameMemory mem) : ISpawnLess<uint>
{
    public bool Less(in uint a, in uint b) => mem.F32(a + SS.IN_bounds) < mem.F32(b + SS.IN_bounds);
}

/// <summary>compare_spawnpoint_score_sort: descending on spawnPoints[index].weight[team] (retail's functor is the 4-byte
/// { int m_team }; its first operand is key(a), so the predicate is key(a) &gt; key(b)).</summary>
internal readonly struct SpawnPointScoreLess(T6GameMemory mem, int team) : ISpawnLess<int>
{
    float Key(int index) => mem.F32(SS.Base + (uint)(SS.SpawnPoints + index * SS.SpawnPointStride + SS.SP_weight + team * 4));
    public bool Less(in int a, in int b) => Key(b) < Key(a);
}

/// <summary>One SpawnPoint (0xc0 bytes = 48 dwords) as the sort moves it (retail: three <c>rep movsd</c> runs per swap).</summary>
[System.Runtime.CompilerServices.InlineArray(48)]
internal struct SpawnPointRec
{
    uint element0;

    public readonly float Origin(int axis) => BitConverter.UInt32BitsToSingle(this[axis]);
}
