namespace T6.Content.Loader;

public sealed partial class XAssetDatabase
{
    T6GumpMemory? gumpMemory_;
    readonly Dictionary<uint, uint> gumpMappings_ = [];
    sealed record GumpSourceOwner(uint Mask, uint[] Blocks, LoadedZone? Generation);
    readonly Dictionary<byte, GumpSourceOwner> gumpBlockZones_ = [];
    readonly string[] gumpRequested_ = ["", "", "", ""];
    bool gumpLoadInProgress_, gumpSuppressPrints_, gumpFlush_;
    readonly T6GumpZoneSlots gumpSlots_ = new();
    string? selectedGumpLoad_;
    internal T6GumpMemory GumpMemory => gumpMemory_ ??= new(MapGumpBlock, UnmapGumpBlock);
    internal bool UsesGumpBlocks(string name) => selectedGumpLoad_ == name;

    uint MapGumpBlock(uint size, uint location)
    {
        // ZM 00636a90: location2 is a stream sentinel, location0 adds fifteen bytes.
        // Managed backing replaces PMem_Alloc; no GPU/native PMem residency is claimed.
        if (location == 2) return 0x88888888;
        uint bytes = location == 0 ? checked(size + 15) : size;
        uint address = Align(zoneCursor_, 0x1000);
        if (bytes == 0 || (ulong)address + bytes > ArenaStart)
            throw new ZoneMemoryException("Excessive gump heap allocation");
        Memory.Map(address, bytes, "g_gumpMemory");
        gumpMappings_.Add(address, bytes);
        zoneCursor_ = address + bytes;
        return address;
    }

    void UnmapGumpBlock(uint address)
    {
        if (address == 0x88888888) return;
        Memory.Unmap(address);
        gumpMappings_.Remove(address);
    }

    internal void ValidateSelectedGumpBlocks(uint[] sizes, int initialCount = 1)
    {
        // Original DB_AllocXBlocks 0040d370, immutable ZM arrays D40DDC/D40D9C.
        ReadOnlySpan<uint> minimum = [1024, 0, 0, 0, 0, 0, 0, 0];
        ReadOnlySpan<uint> locations = [0, 0, 1, 0, 1, 0, 1, 2];
        // This source boundary accepts real decoded headers, not unchecked malformed-size
        // arithmetic. Keep the leaf's original arithmetic for parity, but never map an
        // undersized/wrapped managed slice for a purported larger source block.
        ulong total = 0;
        for (int b = 0; b < 8; ++b)
        {
            ulong size = Math.Max(sizes[b], minimum[b]);
            ulong stride = (size + 0x40e) & ~1023UL;
            if (size > int.MaxValue || stride > int.MaxValue)
                throw new FastFileException("Excessive gump source block allocation");
            if (GumpMemory.Base(b) != 0 && locations[b] != 2 && size > GumpMemory.Stride(b))
                throw new FastFileException("Gump source block exceeds retained preallocation stride");
            if (locations[b] != 2 && size != 0 && GumpMemory.Base(b) == 0)
                total += stride * (ulong)(GumpMemory.Count == 0 ? initialCount : GumpMemory.Count) + 0x1000 + 15;
        }
        if (total > 1_500_000_000UL || (ulong)zoneCursor_ + total + 0x11000 > ArenaStart)
            throw new FastFileException("Excessive gump source heap allocation");
    }

    static int GumpPhysical(uint mask)
    {
        for (int i = 0; i < 4; ++i) if ((mask & (1u << i)) != 0) return i;
        return 0;
    }

    // DB_ShouldUnloadGump 00574cb0: a nonzero block must lie in the selected retained slice.
    // Managed globals live on a separate page and never qualify as physical source provenance.
    bool ShouldUnloadGump(int zoneIndex)
    {
        if (GumpMemory.UnloadMask == T6GumpMemory.NoWork ||
            !gumpBlockZones_.TryGetValue((byte)zoneIndex, out var owner) ||
            owner.Mask != GumpMemory.UnloadMask ||
            (owner.Generation is not null && !ReferenceEquals(owner.Generation, zoneNames_[zoneIndex].Zone))) return false;
        int physical = GumpPhysical(GumpMemory.UnloadMask);
        for (int b = 0; b < 8; ++b)
        {
            uint address = owner.Blocks[b];
            ulong start = (ulong)GumpMemory.Base(b) + (ulong)GumpMemory.Stride(b) * (uint)physical;
            if (address != 0 && address != 0x88888888 && GumpMemory.Base(b) != 0 &&
                address >= start && address < start + GumpMemory.Stride(b)) return true;
        }
        return false;
    }

    internal void BindGumpGeneration(byte zoneIndex, LoadedZone zone)
    {
        if (gumpBlockZones_.TryGetValue(zoneIndex, out var owner))
            gumpBlockZones_[zoneIndex] = owner with { Generation = zone };
    }

    void FreeSelectedGumpBlocks(byte zoneIndex)
    {
        if (!gumpBlockZones_.Remove(zoneIndex, out var owner)) return;
        // A source generation is physical; freeing it must never release an unrelated logical slot.
        for (int slot = 0; slot < 4; ++slot)
            if (gumpSlots_.ZoneForSlot(slot) == owner.Mask)
            {
                gumpSlots_.Restore(slot, 0);
                if (!gumpLoadInProgress_) gumpRequested_[slot] = "";
            }
        GumpMemory.UnloadMask = owner.Mask;
        for (int b = 0; b < 8; ++b) GumpMemory.Free(b, gumpLoadInProgress_);
        gumpSlots_.SetAllocatedZoneCount(GumpMemory.Count);
    }

    internal uint SourceGumpMask(int slot) => gumpSlots_.ZoneForSlot(slot);
    internal string SourceGumpRequested(int slot) => gumpRequested_[slot];
    internal bool SourceGumpLoadInProgress => gumpLoadInProgress_;
    internal bool SourceGumpSuppressPrints => gumpSuppressPrints_;

    /// <summary>DB_IsGumpLoaded's bounded case-sensitive resident-name query; source residency only.</summary>
    public bool IsSourceGumpLoaded(string name)
    {
        lock (loadLock_)
            return Enumerable.Range(0, 4).Any(i => string.Equals(GumpMemory.Name(i), name, StringComparison.Ordinal));
    }

    void ValidateSourceGumpBoundary(bool runtime = false)
    {
        // The offline source tools own no sound consumer. The live client's own DB_LoadGump / DB_FlushGump run through
        // the ordinary zone transitions, whose sound receipts and retirement fences the client sound owner consumes.
        if (!ModeProfile.IsZombies || (!runtime && (ClientSoundAssetRegistrationEnabled || clientAssetConsumer_ is not null)))
            throw new InvalidOperationException("GUMP source operations require an offline Zombies database without live client consumers");
        ValidateSourceDynEntPhysicsBoundary();
    }

    /// <summary>Authenticated DB_LoadGump source state transitions. Returns after the managed source walk;
    /// no client command, native event, CSC notification or DynEnt/render completion is issued.</summary>
    public LoadedZone? LoadSourceGump(string? name, int slot = 0) => LoadGump(name, slot, runtime: false);

    /// <summary>The live client's DB_LoadGump (t6zm 006c2da0, from CL_LoadGump 004e69e0): the same slot and zone
    /// transitions on the client database, with its sound consumer attached. The caller signals Sys_GumpLoaded.</summary>
    internal LoadedZone? LoadRuntimeGump(string? name, int slot) => LoadGump(name, slot, runtime: true);

    LoadedZone? LoadGump(string? name, int slot, bool runtime)
    {
        if (string.IsNullOrEmpty(name)) return null; // Native empty request precedes all mutation.
        lock (loadLock_)
        {
            ValidateSourceGumpBoundary(runtime);
            uint previousMask = gumpSlots_.ZoneForSlot(slot);
            if (GumpMemory.Count != 0 && slot >= GumpMemory.Count)
                throw new InvalidOperationException("GUMP logical slot is outside the authenticated reference-scan count");
            // Probe allocation without publishing it: retained physical count and strides are immutable.
            uint allocated = gumpSlots_.Allocate(slot);
            gumpSlots_.Restore(slot, previousMask);
            int physical = GumpPhysical(allocated);
            if (GumpMemory.Count != 0 && physical >= GumpMemory.Count)
                throw new InvalidOperationException("GUMP physical slice has no authenticated retained preallocation");
            string resident = GumpMemory.Name(physical);
            bool same = resident.Length != 0 && string.Equals(resident, name, StringComparison.OrdinalIgnoreCase);
            int alias = Enumerable.Range(0, 4).FirstOrDefault(i => i != slot && gumpSlots_.ZoneForSlot(i) != 0 &&
                string.Equals(GumpMemory.Name(GumpPhysical(gumpSlots_.ZoneForSlot(i))), name, StringComparison.OrdinalIgnoreCase), -1);
            // Read the genuine header before a replacement retires anything. No synthetic XGlobals maxima.
            if (!same && alias < 0 && !IsSourceGumpLoaded(name))
            {
                using var file = FastFileStream.Open(Path.Combine(installRoot_, "zone", "all", name + ".ff"), name);
                Span<byte> header = stackalloc byte[40];
                file.Read(header);
                uint[] sizes = new uint[8];
                for (int b = 0; b < 8; ++b)
                    sizes[b] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[(8 + b * 4)..]);
                ValidateSelectedGumpBlocks(sizes, physical + 1);
            }
            gumpRequested_[slot] = name;
            gumpLoadInProgress_ = gumpSuppressPrints_ = true;
            gumpSlots_.Restore(slot, allocated);
            try
            {
                if (same) return Zone(resident);
                if (resident.Length != 0)
                {
                    FlushGump(slot, runtime);
                    gumpSlots_.Restore(slot, allocated); // Original saved-mask write, not another Allocate.
                }
                if (alias >= 0)
                {
                    gumpSlots_.Share(slot, alias);
                    return Zone(GumpMemory.Name(GumpPhysical(gumpSlots_.ZoneForSlot(alias))));
                }
                if (IsSourceGumpLoaded(name)) return Zone(name);
                GumpMemory.LoadMask = allocated;
                selectedGumpLoad_ = name;
                var before = zones_.ToHashSet();
                try
                {
                    LoadXAssets([new(name, 0x200000, 0x80000000)]);
                    var selected = Zone(name) ?? throw new XAssetDatabaseException($"Selected area '{name}' was skipped");
                    foreach (var asset in selected.Assets)
                    {
                        var live = Find(asset.Type, asset.Name.TrimStart(','));
                        if (live is null || live.IsDefault)
                            throw new XAssetDatabaseException($"Selected area '{name}' requires unresolved {asset.Type} '{asset.Name}'");
                    }
                    return selected;
                }
                catch
                {
                    RollbackSourceGump(before, allocated, slot);
                    throw;
                }
                finally { selectedGumpLoad_ = null; }
            }
            finally
            {
                // The synchronous managed walk has ended; this is not Sys_GumpLoaded's native event.
                gumpLoadInProgress_ = gumpSuppressPrints_ = false;
                GumpMemory.LoadMask = GumpMemory.UnloadMask = T6GumpMemory.NoWork;
            }
        }
    }

    void RollbackSourceGump(HashSet<int> before, uint mask, int slot)
    {
        lock (hashCritSect_)
        {
            int[] added = zones_.Where(i => !before.Contains(i)).ToArray();
            for (int pending = copyInfo_.Count - 1; pending >= 0; --pending)
            {
                int entry = copyInfo_[pending];
                if (!added.Contains(entries_[entry]!.ZoneIndex)) continue;
                copyInfo_.RemoveAt(pending);
                FreeXAssetEntry(entry);
            }
            foreach (int i in added.Reverse()) UnloadXZoneInternal(i, false);
            FreeUnusedResources(true);
            foreach (int i in added.Reverse()) UnloadXAssetsMemory(zones_.IndexOf(i));
        }
        gumpSlots_.Release(slot);
        // Also covers a partially allocated heap before its source zone was published. Other
        // physical/reference owners retain their allocations; never FreeAll them on local failure.
        GumpMemory.UnloadMask = mask;
        for (int b = 0; b < 8; ++b) GumpMemory.Free(b, false);
        gumpSlots_.SetAllocatedZoneCount(GumpMemory.Count);
        RecomputeGumpCursor();
    }

    void RecomputeGumpCursor()
    {
        zoneCursor_ = ZoneRegionStart;
        foreach (int i in zones_) zoneCursor_ = Math.Max(zoneCursor_, zoneNames_[i].MemoryEnd);
        foreach (var allocation in gumpMappings_) zoneCursor_ = Math.Max(zoneCursor_, allocation.Key + allocation.Value);
    }

    /// <summary>DB_FlushGump source reference release and registry/resource-before-backing retirement.</summary>
    public void FlushSourceGump(int slot) => FlushGump(slot, runtime: false);

    /// <summary>The live client's DB_FlushGump (FlushGump command, t6zm 0046cab0 -> 00634010).</summary>
    internal void FlushRuntimeGump(int slot) => FlushGump(slot, runtime: true);

    void FlushGump(int slot, bool runtime)
    {
        lock (loadLock_)
        {
            ValidateSourceGumpBoundary(runtime);
            gumpSlots_.ZoneForSlot(slot); // Reject before requested-name mutation.
            if (!gumpLoadInProgress_) gumpRequested_[slot] = "";
            uint released = gumpSlots_.Release(slot);
            if (released == 0)
            {
                CheckSourceDynEnts(); // Original CheckDynEnts also runs when no physical zone was released.
                return;
            }
            GumpMemory.UnloadMask = released;
            bool previousFlush = gumpFlush_;
            gumpFlush_ = true;
            try { LoadXAssets([new(null, 0, 0x80200000)]); }
            finally { gumpFlush_ = previousFlush; GumpMemory.UnloadMask = T6GumpMemory.NoWork; }
            CheckSourceDynEnts();
        }
    }

    public void FlushSourceGumps()
    {
        lock (loadLock_)
        {
            ValidateSourceGumpBoundary();
            for (int slot = 0; slot < 4; ++slot) FlushSourceGump(slot);
        }
    }

    void LoadSelectedInspectionGump(string area) => LoadSourceGump(area);
    internal void AllocSelectedGumpBlocks(byte zoneIndex, string filename, uint[] sizes, uint[] bases, uint[] strides)
    {
        ReadOnlySpan<uint> minimum = [1024, 0, 0, 0, 0, 0, 0, 0];
        ReadOnlySpan<uint> locations = [0, 0, 1, 0, 1, 0, 1, 2];
        gumpBlockZones_.Add(zoneIndex, new(GumpMemory.LoadMask, bases, null));
        for (int b = 0; b < 8; ++b)
        {
            uint size = (int)sizes[b] >= (int)minimum[b] ? sizes[b] : minimum[b];
            if (size == 0) continue;
            bases[b] = GumpMemory.Allocate(size, b, locations[b], filename);
            strides[b] = GumpMemory.Stride(b);
            gumpSlots_.SetAllocatedZoneCount(GumpMemory.Count);
        }
    }


}
