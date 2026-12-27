using T6.Content.Loader;

namespace T6.Content.LuiCod;

// ============================================================================
// The live client's GUMP owner (IT6RuntimeGump) over its own database, for the synchronous managed database: the
// commands CL_LoadGump (t6zm 004e69e0) and FlushGump (0046cab0) reach DB_LoadGump (006c2da0) / DB_FlushGump (00634010);
// the zone's DB_PostLoadXZone (007fd750) signals Sys_GumpLoaded (00581fd0: gumpLoadedEvent) and runs
// DynEntCl_UpdateBounds (006d1380), and the flush signals Sys_GumpFlushed (00657c10). Com_CheckSyncFrame (0056fdc0,
// the start of Com_Frame) consumes each auto-reset event and notifies the client scripts
// (T6ClientGumpBuiltins.CheckGumpCompletion).
// The managed database loads on the calling thread: the zone is complete when Load returns, so the loaded event is set
// there (retail sets it on the main thread's DB_PostLoadXZone once the database thread finishes).
//
// G-B12 (default-model refresh on GUMP load/flush): static models whose XModel resolved to the retail default ("void")
// placeholder at level load (DB_CreateDefaultEntry 00529060) swap to their real XModel mesh once a GUMP fastfile loads
// them and revert to the placeholder when that GUMP is flushed or evicted.
// ============================================================================
internal sealed class LuiCodRuntimeGump(XAssetDatabase database) : IT6RuntimeGump
{
    /// <summary>Event payload reporting a completed GUMP load or flush transition.</summary>
    internal readonly record struct GumpTransition(
        string ZoneName,
        int Slot,
        string? EvictedZoneName,
        XAssetDatabase Database,
        DefaultModelRefreshResult? RefreshResult);

    /// <summary>Counts produced by refreshing default ("void") static model instances on a GUMP transition.</summary>
    internal readonly record struct DefaultModelRefreshResult(
        string ZoneName,
        int Slot,
        int ReplacedCount,
        int RestoredCount,
        int ActiveReplacedCount,
        int TotalDefaultPlacements);

    sealed class DefaultModelRefreshBinding(
        Func<IReadOnlyList<T6WorldGeometry.DefaultStaticModelPlacement>> placementsProvider,
        Func<int, string, float, bool> setInstanceMesh,
        Func<int, bool> resetInstanceMesh,
        Action<string>? log)
    {
        readonly Dictionary<int, string?> activeZones_ = [];

        public DefaultModelRefreshResult Refresh(XAssetDatabase db, string zoneName, int slot, bool isFlush)
        {
            IReadOnlyList<T6WorldGeometry.DefaultStaticModelPlacement> placements = placementsProvider();
            if (placements.Count == 0)
                return new(zoneName, slot, 0, 0, activeZones_.Count, 0);

            var resolvedByModel = new Dictionary<string, T6WorldGeometry.ResolvedDefaultModel?>(StringComparer.OrdinalIgnoreCase);
            int replaced = 0;
            int restored = 0;
            foreach (var placement in placements)
            {
                if (!resolvedByModel.TryGetValue(placement.ModelName, out var resolved))
                {
                    resolved = T6WorldGeometry.TryResolveDefaultModel(db, placement.ModelName);
                    resolvedByModel.Add(placement.ModelName, resolved);
                }

                if (resolved is { } live)
                {
                    if (!activeZones_.TryGetValue(placement.InstanceIndex, out string? currentZone) ||
                        !string.Equals(currentZone, live.DefiningZone, StringComparison.OrdinalIgnoreCase))
                    {
                        float cullDistance = live.CullDistanceFor(placement.DrawInstCullDist, placement.Scale);
                        if (setInstanceMesh(placement.InstanceIndex, live.MeshIdentity, cullDistance))
                        {
                            activeZones_[placement.InstanceIndex] = live.DefiningZone;
                            ++replaced;
                        }
                    }
                }
                else if (activeZones_.ContainsKey(placement.InstanceIndex))
                {
                    if (resetInstanceMesh(placement.InstanceIndex))
                    {
                        activeZones_.Remove(placement.InstanceIndex);
                        ++restored;
                    }
                }
            }

            if (log is not null)
            {
                if (isFlush)
                {
                    log($"T6 GUMP flush '{zoneName}' (slot {slot}): restored {restored} static model row(s) to void " +
                        $"({activeZones_.Count} active of {placements.Count} default rows)");
                }
                else
                {
                    log($"T6 GUMP load '{zoneName}' (slot {slot}): replaced {replaced} default static model row(s), " +
                        $"restored {restored} to void ({activeZones_.Count} active of {placements.Count} default rows)");
                }
            }
            return new(zoneName, slot, replaced, restored, activeZones_.Count, placements.Count);
        }
    }

    bool loadedEvent_, flushedEvent_;
    DefaultModelRefreshBinding? refreshBinding_;

    /// <summary>Invoked after <see cref="Load"/> completes a GUMP transition in <see cref="XAssetDatabase"/>.</summary>
    internal event Action<GumpTransition>? GumpLoaded;

    /// <summary>Invoked after <see cref="Flush"/> completes a GUMP retirement in <see cref="XAssetDatabase"/>.</summary>
    internal event Action<GumpTransition>? GumpFlushed;

    /// <summary>
    /// Connects the scene owner's static mesh instance replacement hooks (<c>World.SetStaticMeshInstanceMesh</c> and
    /// <c>World.ResetStaticMeshInstanceMesh</c>) so GUMP <see cref="Load"/> and <see cref="Flush"/> automatically swap
    /// resolved default ("void") placements and log replaced/restored row counts.
    /// </summary>
    internal void BindDefaultModelRefresh(
        Func<IReadOnlyList<T6WorldGeometry.DefaultStaticModelPlacement>> placementsProvider,
        Func<int, string, float, bool> setInstanceMesh,
        Func<int, bool> resetInstanceMesh,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(placementsProvider);
        ArgumentNullException.ThrowIfNull(setInstanceMesh);
        ArgumentNullException.ThrowIfNull(resetInstanceMesh);
        refreshBinding_ = new(placementsProvider, setInstanceMesh, resetInstanceMesh, log);
    }

    /// <summary>Detaches the scene owner's static mesh instance replacement hooks on world teardown.</summary>
    internal void UnbindDefaultModelRefresh() => refreshBinding_ = null;

    /// <summary>
    /// Manually refreshes default static model instances against the current <see cref="XAssetDatabase"/> state
    /// (for example, if a GUMP was already resident when the scene owner attached).
    /// </summary>
    internal DefaultModelRefreshResult? RefreshDefaultModels(string zoneName, int slot, bool isFlush = false) =>
        refreshBinding_?.Refresh(database, zoneName, slot, isFlush);

    public void Load(string name, uint slot, int sync)
    {
        if (slot >= 4)
            throw new InvalidOperationException($"DB_LoadGump: logical slot {slot} lies outside the four GUMP slots (DB_AllocZoneForSlot)");
        string previousZone = ResidentZoneName((int)slot);
        // DB_LoadGump returns at once (Sys_GumpLoaded) for a slot that already holds the area or a slot sharing it;
        // otherwise DB_LoadXAssets({name, 0x200000, 0x80000000}), synchronous with the database here (sync only selects
        // Com_SyncThreads). Every path ends with the loaded event.
        database.LoadRuntimeGump(name, (int)slot);
        database.UpdateRuntimeDynEntBounds();
        string? evicted = previousZone.Length != 0 &&
            !string.Equals(previousZone, name, StringComparison.OrdinalIgnoreCase) &&
            !database.IsSourceGumpLoaded(previousZone)
            ? previousZone
            : null;
        DefaultModelRefreshResult? refresh = refreshBinding_?.Refresh(database, name, (int)slot, isFlush: false);
        loadedEvent_ = true;
        GumpLoaded?.Invoke(new GumpTransition(name, (int)slot, evicted, database, refresh));
    }

    public void Flush(int slot)
    {
        string flushedZone = ResidentZoneName(slot);
        database.FlushRuntimeGump(slot);
        DefaultModelRefreshResult? refresh = refreshBinding_?.Refresh(database, flushedZone, slot, isFlush: true);
        flushedEvent_ = true;
        GumpFlushed?.Invoke(new GumpTransition(flushedZone, slot, null, database, refresh));
    }

    public bool ConsumeLoaded()
    {
        bool signalled = loadedEvent_;
        loadedEvent_ = false;
        return signalled;
    }

    public bool ConsumeFlushed()
    {
        bool signalled = flushedEvent_;
        flushedEvent_ = false;
        return signalled;
    }

    string ResidentZoneName(int slot)
    {
        if ((uint)slot >= 4)
            return "";
        uint mask = database.SourceGumpMask(slot);
        if (mask == 0)
            return "";
        for (int physical = 0; physical < 4; ++physical)
        {
            if ((mask & (1u << physical)) != 0)
                return database.GumpMemory.Name(physical);
        }
        return "";
    }
}
