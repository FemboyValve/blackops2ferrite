namespace T6.Game;

// Source Bot_CompareThreats0056fc10 and complete MSVC bot_threat_t sort.
// The predicate is Boolean, not a three-way comparator. Ties retain the
// original insertion/partition/heap transaction, including its reorderings.
internal static class T6BotThreats
{
    internal readonly record struct Entry(uint Entity, int Type, float Dot, float DistanceSquared);
    internal static bool Less(Entry a, Entry b)
    {
        if (a.Type == 1 && b.Type != 1) return true;
        if (a.Type != 1 && b.Type == 1) return false;
        const float near = 3025f;
        if (a.DistanceSquared < near && b.DistanceSquared > near) return true;
        if (a.DistanceSquared > near && b.DistanceSquared < near) return false;
        return a.Dot > b.Dot; // native unordered distance comparisons reach the dot branch
    }
    static void Swap(Entry[] a, int x, int y) => (a[x], a[y]) = (a[y], a[x]);
    static void Med3(Entry[] a, int x, int y, int z)
    {
        if (Less(a[y], a[x])) Swap(a, y, x);
        if (Less(a[z], a[y])) Swap(a, z, y);
        if (Less(a[y], a[x])) Swap(a, y, x);
    }
    static void Median(Entry[] a, int first, int mid, int last)
    {
        int distance = last - first;
        if (distance > 40)
        {
            int step = (distance + 1) / 8;
            Med3(a, first, first + step, first + 2 * step);
            Med3(a, mid - step, mid, mid + step);
            Med3(a, last - 2 * step, last - step, last);
            Med3(a, first + step, mid, last - step);
        }
        else Med3(a, first, mid, last);
    }
    static (int First, int Last) Partition(Entry[] a, int first, int last)
    {
        int pf = first + (last - first) / 2;
        Median(a, first, pf, last - 1);
        int pl = pf + 1;
        while (first < pf && !Less(a[pf - 1], a[pf]) && !Less(a[pf], a[pf - 1])) --pf;
        while (pl < last && !Less(a[pl], a[pf]) && !Less(a[pf], a[pl])) ++pl;
        int gf = pl, gl = pf;
        while (true)
        {
            for (; gf < last; ++gf)
            {
                if (Less(a[pf], a[gf])) continue;
                if (Less(a[gf], a[pf])) break;
                Swap(a, pl++, gf);
            }
            for (; first < gl; --gl)
            {
                int previous = gl - 1;
                if (Less(a[previous], a[pf])) continue;
                if (Less(a[pf], a[previous])) break;
                Swap(a, --pf, previous);
            }
            if (gl == first)
            {
                if (gf == last) return (pf, pl);
                if (pl != gf) Swap(a, pf, pl);
                Swap(a, pf, gf);
                ++pl; ++pf; ++gf;
            }
            else
            {
                --gl;
                if (gf == last)
                {
                    --pf;
                    if (gl != pf) Swap(a, gl, pf);
                    --pl;
                    Swap(a, pf, pl);
                }
                else Swap(a, gf++, gl);
            }
        }
    }
    static void Insertion(Entry[] a, int first, int last)
    {
        for (int next = first + 1; next != last; ++next)
        {
            Entry value = a[next];
            int hole = next;
            if (Less(value, a[first]))
            {
                do { a[hole] = a[hole - 1]; --hole; } while (hole != first);
            }
            else
            {
                int previous = next - 1;
                while (Less(value, a[previous])) { a[hole] = a[previous]; hole = previous--; }
            }
            a[hole] = value;
        }
    }
    static void PushHeap(Entry[] a, int first, int hole, int top, Entry value)
    {
        while (top < hole)
        {
            int parent = (hole - 1) / 2;
            if (!Less(a[first + parent], value)) break;
            a[first + hole] = a[first + parent]; hole = parent;
        }
        a[first + hole] = value;
    }
    static void AdjustHeap(Entry[] a, int first, int hole, int bottom, Entry value)
    {
        int top = hole, child = hole * 2 + 2;
        while (child < bottom)
        {
            if (Less(a[first + child], a[first + child - 1])) --child;
            a[first + hole] = a[first + child]; hole = child; child = child * 2 + 2;
        }
        if (child == bottom) { a[first + hole] = a[first + bottom - 1]; hole = bottom - 1; }
        PushHeap(a, first, hole, top, value);
    }
    static void HeapSort(Entry[] a, int first, int last)
    {
        int count = last - first;
        for (int top = count / 2; top > 0;) { --top; AdjustHeap(a, first, top, count, a[first + top]); }
        while (count > 1)
        {
            --count;
            Entry value = a[first + count];
            a[first + count] = a[first];
            AdjustHeap(a, first, 0, count, value);
        }
    }
    static void Sort(Entry[] a, int first, int last, int ideal)
    {
        int count = last - first;
        while (count > 32 && ideal > 0)
        {
            var middle = Partition(a, first, last);
            ideal = ideal / 2 + (ideal / 2) / 2;
            if (middle.First - first < last - middle.Last)
            { Sort(a, first, middle.First, ideal); first = middle.Last; }
            else { Sort(a, middle.Last, last, ideal); last = middle.First; }
            count = last - first;
        }
        if (count > 32) HeapSort(a, first, last);
        else if (count > 1) Insertion(a, first, last);
    }
    internal static void Sort(Entry[] a) => Sort(a, 0, a.Length, a.Length);
    internal static void SortWithBudget(Entry[] a, int ideal) => Sort(a, 0, a.Length, ideal);
}
