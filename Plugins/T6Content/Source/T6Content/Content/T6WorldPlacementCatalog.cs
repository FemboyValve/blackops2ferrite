using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>A copied authored transform. None of these values are reduced to Euler angles.</summary>
public sealed record T6SourcePlacement(int SourceIndex, string Model, IReadOnlyList<float> Origin,
    IReadOnlyList<float> Axis0, IReadOnlyList<float> Axis1, IReadOnlyList<float> Axis2, float Scale,
    int OriginCellIndex, string TransformForm, T6PlacementDependency InitialDependency);

/// <summary>Observed registry/header revision, not an asset publication epoch or GPU residency acknowledgement.</summary>
public sealed record T6PlacementDependency(long ObservedRevision, string State, string? DefiningZone,
    int ZoneIndex, bool IsDefault, bool HasLod0Surfaces);

public sealed record T6SourceCellMembership(int CellIndex, IReadOnlyList<int> PlacementIndices,
    IReadOnlyList<int> SurfaceIndices);

/// <summary>Complete source identities retained before decoding products. Reads serialize with real
/// database transitions. An external scene must retain this catalogue until its own resources retire;
/// the catalogue does not pin a zone or authorize its unload. No source address escapes.</summary>
public sealed class T6WorldPlacementCatalog
{
    static long nextGeneration;
    readonly LoadedZone zone;
    readonly uint gfx;
    readonly string gfxName;
    readonly LoadedZone worldOwner;
    readonly byte[] worldIdentity;
    readonly Dictionary<string, Observation> observations = new(XAssetDatabase.AssetNameComparer);
    long nextRevision;
    // Allocated once per original model identity during catalogue capture. Fingerprints are
    // mutable source observation cache, distinct from immutable placement/dependency records.
    sealed class Observation
    {
        internal uint Header;
        internal LoadedZone? Owner;
        internal int ZoneIndex = -1, ByteCount;
        internal readonly byte[] Bytes = new byte[L.XModel.Size];
        internal long Revision;
        internal bool IsDefault, Geometry;
        internal string? DefiningZone;
        internal T6PlacementDependency? Dependency;
    }

    T6WorldPlacementCatalog(LoadedZone source, uint world)
    {
        zone = source; gfx = world;
        gfxName = zone.String(zone.U32(gfx));
        var worldEntry = zone.Database.Find(XAssetType.GfxWorld, gfxName);
        worldOwner = worldEntry?.DefiningZone is { } defining ? zone.Database.Zone(defining)
            ?? throw new InvalidDataException("GfxWorld has no actual loaded defining owner")
            : throw new InvalidDataException("GfxWorld has no defining owner");
        if (worldEntry!.Header != gfx || !worldOwner.IsLoaded || !worldOwner.Complete)
            throw new InvalidDataException("GfxWorld catalogue requires the complete current registry winner");
        worldIdentity = zone.Bytes(gfx, L.GfxWorld.Size).ToArray();
        Generation = Interlocked.Increment(ref nextGeneration);
        SourceZone = zone.Name;
        uint dpvs = gfx + L.GfxWorld.dpvs;
        int count = zone.I32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint instances = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        int surfaces = checked((int)zone.U32(gfx + L.GfxWorld.surfaceCount));
        if (count < 0 || (count != 0 && instances == 0)) throw new InvalidDataException("Invalid placement catalogue");
        var rows = new T6SourcePlacement[count];
        Vector3 V(uint p) => new(zone.F32(p), zone.F32(p + 4), zone.F32(p + 8));
        static IReadOnlyList<float> Copy(Vector3 v) => Array.AsReadOnly(new[] { v.X, v.Y, v.Z });
        for (int i = 0; i < count; ++i)
        {
            uint inst = checked(instances + (uint)i * L.GfxStaticModelDrawInst.Size);
            uint model = zone.U32(inst + L.GfxStaticModelDrawInst.model);
            if (model == 0) throw new InvalidDataException($"Placement {i} has no model identity");
            string name = zone.String(zone.U32(model + L.XModel.name));
            uint p = inst + L.GfxStaticModelDrawInst.placement;
            Vector3 origin = V(p + L.GfxPackedPlacement.origin), a = V(p + L.GfxPackedPlacement.axis),
                b = V(p + L.GfxPackedPlacement.axis + 12), c = V(p + L.GfxPackedPlacement.axis + 24);
            float scale = zone.F32(p + L.GfxPackedPlacement.scale);
            rows[i] = new(i, name, Copy(origin), Copy(a), Copy(b), Copy(c), scale,
                T6DpvsStaticVisibility.CellForPoint(zone.Database.Memory, gfx, origin),
                T6WorldGeometry.Instanceable(a, b, c, scale).ToString(), Observe(name));
        }
        Placements = Array.AsReadOnly(rows);
        SurfaceIndices = Array.AsReadOnly(Enumerable.Range(0, surfaces).ToArray());
        // Actual AABB-tree membership is separate from the diagnostic origin cell.
        CellMembership = Array.AsReadOnly(T6WorldExtractor.InspectDpvsCellResidency(zone).Select(cell =>
            new T6SourceCellMembership(cell.Index, Array.AsReadOnly(cell.ModelPlacementIndices.ToArray()),
                Array.AsReadOnly(cell.SurfaceIndices.ToArray()))).ToArray());
    }

    public long Generation { get; }
    public string SourceZone { get; }
    public IReadOnlyList<T6SourcePlacement> Placements { get; }
    public IReadOnlyList<int> SurfaceIndices { get; }
    public IReadOnlyList<T6SourceCellMembership> CellMembership { get; }
    internal static T6WorldPlacementCatalog Create(LoadedZone zone, uint gfx) =>
        zone.Database.ReadSource(zone, () => new T6WorldPlacementCatalog(zone, gfx));

    internal T Read<T>(long generation, Func<T> operation) => zone.Database.ReadSource(zone, () =>
    {
        var winner = zone.Database.Find(XAssetType.GfxWorld, gfxName);
        if (generation != Generation || winner?.Header != gfx || !worldOwner.IsLoaded || !worldOwner.Complete ||
            !ReferenceEquals(winner.DefiningZone is { } defining ? zone.Database.Zone(defining) : null, worldOwner) ||
            !zone.Bytes(gfx, L.GfxWorld.Size).SequenceEqual(worldIdentity))
            throw new InvalidOperationException("Stale source world catalogue generation or world replacement");
        return operation();
    });

    internal T6PlacementDependency Observe(string name)
    {
        if (!observations.TryGetValue(name, out var observation))
        {
            observation = new Observation();
            observations.Add(name, observation);
        }
        Span<byte> scratch = stackalloc byte[L.XModel.Size];
        RefreshObservation(name, observation, scratch);
        return observation.Dependency ??= new(observation.Revision,
            observation.Header == 0 || observation.IsDefault ? "unresolved" : observation.Geometry ? "resolvedSource" : "noGeometry",
            observation.DefiningZone, observation.ZoneIndex, observation.IsDefault, observation.Geometry);
    }

    internal T6BoundedPlacementDependency ObserveBounded(int sourceIndex, Span<byte> scratch)
    {
        if ((uint)sourceIndex >= (uint)Placements.Count || scratch.Length < L.XModel.Size)
            throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        // No new observation controls or persistent bytes are admitted from a request.
        if (!observations.TryGetValue(Placements[sourceIndex].Model, out var observation))
            throw new InvalidOperationException("Placement has no original source observation owner");
        RefreshObservation(Placements[sourceIndex].Model, observation, scratch);
        return new(observation.Revision, observation.Header == 0 || observation.IsDefault ? 0 : observation.Geometry ? 1 : 2,
            observation.ZoneIndex, observation.IsDefault ? 1 : 0, observation.Geometry ? 1 : 0);
    }

    void RefreshObservation(string name, Observation observation, Span<byte> scratch)
    {
        bool found = zone.Database.TryObserveBounded(XAssetType.XModel, name, out var entry);
        LoadedZone? owner = found ? entry.Owner : null;
        if (found && !entry.IsDefault && (owner is null || !owner.IsLoaded || !owner.Complete))
            throw new InvalidOperationException("Model has no complete source owner");
        int bytes = found ? L.XModel.Size : 0;
        if (found) zone.Bytes(entry.Header, bytes).CopyTo(scratch);
        uint header = found ? entry.Header : 0;
        int zoneIndex = found ? entry.ZoneIndex : -1;
        if (observation.Revision != 0 && observation.Header == header && ReferenceEquals(observation.Owner, owner) &&
            observation.ZoneIndex == zoneIndex && observation.ByteCount == bytes &&
            scratch[..bytes].SequenceEqual(observation.Bytes.AsSpan(0, bytes))) return;
        long revision = checked(nextRevision + 1);
        bool geometry = found && zone.U16(entry.Header + L.XModel.lodInfo + L.XModelLodInfo.numsurfs) != 0;
        scratch[..bytes].CopyTo(observation.Bytes);
        observation.Header = header; observation.Owner = owner; observation.ZoneIndex = zoneIndex;
        observation.ByteCount = bytes; observation.Revision = revision; observation.Geometry = geometry;
        observation.IsDefault = found && entry.IsDefault; observation.DefiningZone = found ? entry.DefiningZone : null;
        observation.Dependency = null; nextRevision = revision;
    }

    internal uint BoundedWorldHeader => gfx; // internal source owner; never emitted by demand.
    internal T ReadBounded<T>(long generation, Func<T> operation) => zone.Database.ReadSource(zone, () =>
    {
        bool found = zone.Database.TryObserveBounded(XAssetType.GfxWorld, gfxName, out var winner);
        if (generation != Generation || !found || winner.Header != gfx || !worldOwner.IsLoaded || !worldOwner.Complete ||
            !ReferenceEquals(winner.Owner, worldOwner) || !zone.Bytes(gfx, L.GfxWorld.Size).SequenceEqual(worldIdentity))
            throw new InvalidOperationException("Stale source world catalogue generation or world replacement");
        return operation();
    });

    public T6PlacementDependency ResolveDependency(long generation, int sourceIndex) => Read(generation, () =>
    {
        if ((uint)sourceIndex >= (uint)Placements.Count) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        return Observe(Placements[sourceIndex].Model);
    });

    internal LoadedZone Source => zone;
}
