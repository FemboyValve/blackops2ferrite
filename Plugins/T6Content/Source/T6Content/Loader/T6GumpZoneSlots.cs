namespace T6.Content.Loader;

/// <summary>
/// The logical-slot/physical-zone owner used by DB_LoadGump. This is the allocation/reference
/// foundation, not a loader: allocation does not publish a resident zone or a Sys_GumpLoaded event.
/// Actual GUMP block allocation, asset retirement and client completion remain separate prerequisites.
/// </summary>
internal sealed class T6GumpZoneSlots
{
    internal const int SlotCount = 4;
    static readonly uint[] PotentialZones = [1, 2, 4, 8];
    readonly uint[] zoneForSlot_ = new uint[SlotCount];
    int configuredCount_;

    // g_gumpSlotCount is supplied by the still-unimplemented preallocation producer.
    // This owner does not infer or publish PMem preallocation by selecting a count.
    internal T6GumpZoneSlots(int configuredCount = 0)
    {
        SetAllocatedZoneCount(configuredCount);
    }

    // Future DB_GumpMemAlloc integration must call this only after actual block preallocation;
    // the producer publishes physical index+1. Setting this count allocates no memory itself.
    internal void SetAllocatedZoneCount(int configuredCount)
    {
        if ((uint)configuredCount > SlotCount) throw new ArgumentOutOfRangeException(nameof(configuredCount));
        configuredCount_ = configuredCount;
    }

    internal uint ZoneForSlot(int slot)
    {
        ValidateSlot(slot);
        return zoneForSlot_[slot];
    }

    // DB_LoadGump restores the saved allocation after its replacement flush (006c2e55).
    internal void Restore(int slot, uint mask)
    {
        ValidateSlot(slot);
        if (mask != 0 && !PotentialZones.Contains(mask)) throw new ArgumentOutOfRangeException(nameof(mask));
        zoneForSlot_[slot] = mask;
    }

    internal int ConfiguredCount => configuredCount_;

    /// <summary>t6zm 007fb450..007fb54e: DB_AllocZoneForSlot.</summary>
    internal uint Allocate(int slot)
    {
        ValidateSlot(slot);
        uint previous = zoneForSlot_[slot];
        int preferred = slot;
        Span<int> references = stackalloc int[SlotCount];
        // Explicit zeroing matches PXOR/MOVQ and the two scalar native stores.
        references.Clear();
        for (int i = 0; i < SlotCount; ++i)
        {
            if (previous == PotentialZones[i]) preferred = i;
            for (int j = 0; j < configuredCount_; ++j)
                if (zoneForSlot_[j] == PotentialZones[i]) ++references[i];
        }
        if (references[preferred] > 1)
        {
            for (int i = 0; i < configuredCount_; ++i)
                if (references[i] == 0) return zoneForSlot_[slot] = PotentialZones[i];
            // Native fallback is retained even though four valid slots always leave an unused
            // zone when one physical zone is shared. Do not replace it with a new eviction policy.
            for (int i = 0; i < configuredCount_; ++i)
                if (references[i] == 1) return zoneForSlot_[slot] = PotentialZones[i];
        }
        return zoneForSlot_[slot] = PotentialZones[preferred];
    }

    /// <summary>
    /// t6zm 006c2e64..006c2ea7/006c2f41: another slot's authenticated same-area resident
    /// zone is shared. The caller must establish that resident-name match before calling this leaf.
    /// </summary>
    internal void Share(int slot, int residentSlot)
    {
        ValidateSlot(slot);
        ValidateSlot(residentSlot);
        uint resident = zoneForSlot_[residentSlot];
        if (resident == 0) throw new InvalidOperationException("Cannot share an unallocated GUMP slot");
        zoneForSlot_[slot] = resident;
    }

    /// <summary>
    /// t6zm 0068307d..006830b4 (inlined DB_ReleaseZoneForSlot): clear the logical slot,
    /// return its physical mask only when no other logical slot retains it. Zero means no unload.
    /// </summary>
    internal uint Release(int slot)
    {
        ValidateSlot(slot);
        uint released = zoneForSlot_[slot];
        zoneForSlot_[slot] = 0;
        for (int i = 0; i < configuredCount_; ++i)
            if (i != slot && zoneForSlot_[i] == released) return 0;
        return released;
    }

    // The native caller promises an index in the four-slot storage. g_gumpSlotCount can still
    // be zero before the first preallocation; it controls scans, not index validation.
    void ValidateSlot(int slot)
    {
        if ((uint)slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
    }
}
