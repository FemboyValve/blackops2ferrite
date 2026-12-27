using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// The provider's decoded XAnimParts, so an animation is decoded once per loaded zone set instead of once per model
/// that requests it (a first-person weapon's arms, gun and attachments each publish the same weapon animation bank;
/// asset_loading_performance_plan.md P3). Entries are keyed by the XAnimParts header of the loaded zone set
/// (<see cref="Reset"/> drops every entry when that set changes: a header is only an identity while its zone is
/// loaded) and charged their sample bytes against a fixed budget, least recently used first out. Safe to use from any
/// thread; a decode runs outside the cache lock, and two threads decoding the same animation keep the first result.
/// </summary>
internal sealed class T6DecodedAnimCache
{
    /// <summary>The default budget: the decoded banks of a few weapons and player bodies.</summary>
    internal const long DefaultCapacityBytes = 96L * 1024 * 1024;

    sealed class Entry(uint parts, T6DecodedAnim anim)
    {
        public readonly uint Parts = parts;
        public readonly T6DecodedAnim Anim = anim;
        public LinkedListNode<Entry>? Node;
    }

    readonly object gate_ = new();
    readonly Dictionary<uint, Entry> entries_ = [];
    readonly LinkedList<Entry> recency_ = new();
    readonly long capacityBytes_;
    long chargedBytes_;
    ulong generation_;

    internal T6DecodedAnimCache(long capacityBytes = DefaultCapacityBytes) => capacityBytes_ = capacityBytes;

    internal long ChargedBytes { get { lock (gate_) return chargedBytes_; } }
    internal int Count { get { lock (gate_) return entries_.Count; } }
    internal long Hits { get; private set; }
    internal long Decodes { get; private set; }

    /// <summary>The loaded zone set changed (or the provider stopped): every header is a new identity.</summary>
    internal void Reset()
    {
        lock (gate_)
        {
            entries_.Clear();
            recency_.Clear();
            chargedBytes_ = 0;
            ++generation_;
        }
    }

    /// <summary>The decoded XAnimParts at <paramref name="parts"/> of the loaded zone set.</summary>
    internal T6DecodedAnim GetOrDecode(LoadedZone zone, uint parts)
    {
        ulong generation;
        lock (gate_)
        {
            if (entries_.TryGetValue(parts, out var cached))
            {
                recency_.Remove(cached.Node!);
                recency_.AddFirst(cached.Node!);
                ++Hits;
                using (T6ContentLoadingProfile.Measure("anim-cache-hit")) { }
                return cached.Anim;
            }
            generation = generation_;
        }
        T6DecodedAnim anim;
        using (T6ContentLoadingProfile.Measure("anim-decode"))
            anim = T6AnimExtractor.Decode(zone, parts);
        lock (gate_)
        {
            ++Decodes;
            // A reset while decoding: the result belongs to a zone set that is gone; hand it out, do not keep it.
            if (generation != generation_)
                return anim;
            if (entries_.TryGetValue(parts, out var raced))
                return raced.Anim;
            long bytes = anim.SampleBytes;
            if (bytes > capacityBytes_)
                return anim;
            while (chargedBytes_ + bytes > capacityBytes_ && recency_.Last is { } oldest)
            {
                recency_.RemoveLast();
                entries_.Remove(oldest.Value.Parts);
                chargedBytes_ -= oldest.Value.Anim.SampleBytes;
            }
            var entry = new Entry(parts, anim);
            entry.Node = recency_.AddFirst(entry);
            entries_.Add(parts, entry);
            chargedBytes_ += bytes;
            return anim;
        }
    }
}
