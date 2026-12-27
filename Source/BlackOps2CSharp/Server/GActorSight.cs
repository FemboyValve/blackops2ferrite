namespace T6.Game;

internal sealed partial class T6ServerGame
{
    readonly record struct ActorSightCandidate(uint Sentient, float Metric, float DistanceSquared);

    // ZM0086f890 compares raw signed metric bits by wrapping subtraction.
    static int Actor_CompareSight(ActorSightCandidate a, ActorSightCandidate b) =>
        unchecked(BitConverter.SingleToInt32Bits(b.Metric) - BitConverter.SingleToInt32Bits(a.Metric));

    // Actual CRT qsort00a6cd00/shortsort00a6cc70, including tied-record swaps.
    static void Actor_SortSight(ActorSightCandidate[] a, int lo, int hi)
    {
        if (lo >= hi) return;
        void Swap(int x, int y) => (a[x], a[y]) = (a[y], a[x]);
        if (hi - lo + 1 <= 8)
        {
            while (hi > lo)
            {
                int max = lo;
                for (int p = lo + 1; p <= hi; ++p)
                    if (Actor_CompareSight(a[p], a[max]) > 0) max = p;
                Swap(max, hi--);
            }
            return;
        }
        int mid = lo + (hi - lo + 1) / 2;
        if (Actor_CompareSight(a[lo], a[mid]) > 0) Swap(lo, mid);
        if (Actor_CompareSight(a[lo], a[hi]) > 0) Swap(lo, hi);
        if (Actor_CompareSight(a[mid], a[hi]) > 0) Swap(mid, hi);
        int left = lo, right = hi;
        while (true)
        {
            if (mid > left)
                do { ++left; } while (left < mid && Actor_CompareSight(a[left], a[mid]) <= 0);
            if (mid <= left)
                do { ++left; } while (left <= hi && Actor_CompareSight(a[left], a[mid]) <= 0);
            do { --right; } while (right > mid && Actor_CompareSight(a[right], a[mid]) > 0);
            if (right < left) break;
            Swap(left, right);
            if (mid == right) mid = left;
        }
        ++right;
        if (mid < right)
            do { --right; } while (right > mid && Actor_CompareSight(a[right], a[mid]) == 0);
        if (mid >= right)
            do { --right; } while (right > lo && Actor_CompareSight(a[right], a[mid]) == 0);
        if (right - lo >= hi - left)
        {
            Actor_SortSight(a, left, hi);
            Actor_SortSight(a, lo, right);
        }
        else
        {
            Actor_SortSight(a, lo, right);
            Actor_SortSight(a, left, hi);
        }
    }

    static float Actor_SightMetric(float squared, int age)
    {
        int bits = unchecked(0x5f3759df - (BitConverter.SingleToInt32Bits(squared) >> 1));
        float inverse = BitConverter.Int32BitsToSingle(bits);
        float correction = squared * 0.5f;
        correction *= inverse;
        correction *= inverse;
        correction = 1.5f - correction;
        correction *= inverse;
        int elapsed = unchecked(age - 100);
        elapsed &= ~(elapsed >> 31);
        return correction * elapsed;
    }

    // Complete ZM00462b90. One actual trace ends this sight pass; cached and
    // policy-rejected candidates do not consume the trace budget.
    void Actor_UpdateSight(uint actor)
    {
        uint self = mem.U32(actor + 8), entity = mem.U32(actor + 4);
        int mask = EnemyTeamFlags(mem.I32(self + 4));
        var candidates = new List<ActorSightCandidate>(SentientCount);
        ushort owner = mem.U16(self + 8);
        uint ownerEntity = owner == 0 ? 0 : T6GameMemory.Ent(owner - 1);
        for (uint candidate = Sentient_FirstSentient(mask); candidate != 0; candidate = Sentient_NextSentient(candidate, mask))
        {
            uint other = mem.U32(candidate);
            if (mem.I32(other + GE.s_number) == mem.I32(entity + GE.s_number) || other == ownerEntity) continue;
            float x = mem.F32(other + GE.r_currentOrigin) - mem.F32(entity + GE.r_currentOrigin);
            float y = mem.F32(other + GE.r_currentOrigin + 4) - mem.F32(entity + GE.r_currentOrigin + 4);
            float z = mem.F32(other + GE.r_currentOrigin + 8) - mem.F32(entity + GE.r_currentOrigin + 8);
            float squared = y * y + x * x;
            squared += z * z;
            // UCOMISS/LAHF/TEST AH,44/JNP rejects equality (masked40,
            // odd parity); unordered (masked44, even parity) is retained.
            if (squared == 0f) continue;
            uint info = Actor_SentientInfo(actor, candidate);
            candidates.Add(new(candidate, Actor_SightMetric(squared, unchecked(level_time - mem.I32(info + 4))), squared));
        }
        ActorSightCandidate[] sorted = candidates.ToArray();
        Actor_SortSight(sorted, 0, sorted.Length - 1);
        int traceCount = mem.I32(actor + 0x430);
        foreach (var candidate in sorted)
        {
            int latency = candidate.DistanceSquared > 262144f ? mem.I32(actor + 0x4c8) : 0;
            uint info = Actor_SentientInfo(actor, candidate.Sentient);
            int time = mem.I32(info + 4);
            if (time == 0 || unchecked(time + latency) < level_time)
            {
                uint other = mem.U32(candidate.Sentient);
                Actor_CanSeeEntityEx(actor, other, Actor_EntityFovDot(actor, other), mem.F32(actor + 0x400));
            }
            if (mem.I32(actor + 0x430) != traceCount) break;
        }
        float radius = mem.F32(actor + 0xa78);
        if (radius != 0f) Actor_UpdateNearbyEnemyInfo(actor, sorted);
    }

    // Complete ZM0090a240. Native uses the metric-sorted prefix and stops at
    // the first outside candidate; it does not scan every nearby entity.
    void Actor_UpdateNearbyEnemyInfo(uint actor, ReadOnlySpan<ActorSightCandidate> candidates)
    {
        float radius = mem.F32(actor + 0xa78);
        float squared = radius * radius;
        foreach (var candidate in candidates)
        {
            if (!(squared > candidate.DistanceSquared)) break;
            Actor_GetPerfectInfo(actor, candidate.Sentient);
        }
    }
}
