using System.Runtime.ExceptionServices;
using Ferrite.Managed;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Content;

// Captures and the caches behind them. The zones live in one retail-shaped XAssetDatabase: the multiplayer resident
// zones (code_pre_gfx_mp .. dlcN_load_mp) are loaded once, on the first capture that needs zone content, and at most
// one level (the map zone, the faction zones of a default 2-team game, and their en_ companions) is loaded on top of
// them; loading another level frees the previous
// one exactly as retail's DB_LoadXAssets does. The IPAK packs every loaded zone registers are the image source's.
// The current level's WJ01 payload and static meshes are retained with it. What every visited map leaves behind is
// small and kept until Stop: its source provenance, its extracted material policies and the identity index (which
// maps publish each static mesh/material/image), so a later request for another map's asset reloads exactly that
// level.
public sealed partial class T6ContentPlugin
{
    // GamePluginEntry.cs bounds a reply document at 256 MiB; a record payload travels base64-encoded inside it.
    internal const ulong MaximumTransportPayloadBytes = (256UL * 1024 * 1024 - 1024 * 1024) / 4 * 3;
    // Lower bounds of the converted native products, which is what the engine budgets (the record header it
    // validates against MaxEncoded/MaxRetained is the post-conversion payload):
    // WNP1 geometry writes per vertex position, normal, tangent, bitangent (4 x vec3), u, v, blend alpha
    // (ferrite_world_asset.cpp encode_world_geometry_into) and 4 bytes per index; TEX0 stores the RGBA8 mip.
    const ulong NativeWorldBytesPerVertex = 60;
    const ulong NativeWorldBytesPerIndex = 4;
    // LIT1 stores atlas A (four binary16 components) and atlas B (four bytes) per texel, one {u, v, weight} float record per
    // GEO vertex and one 20-byte range per lightmapped surface.
    const ulong NativeLightmapBytesPerTexel = 12;
    const ulong NativeLightmapBytesPerVertex = 12;
    const ulong NativeLightmapBytesPerSurface = 20;
    // SJ01 v3 authored tangents occupy the existing MDL0 tangent field, without an additional vertex stream.
    // MDL0 writes each section's compacted vertices as a 64-byte VertexRecord (position, normal, texcoord, tangent,
    // bone weights/indices/count; ferrite_model_asset.cpp) and 4 bytes per index.
    const ulong NativeModelBytesPerVertex = 64;
    const ulong NativeModelBytesPerIndex = 4;

    sealed class MapContent
    {
        public (ulong Size, uint Checksum)? Source;
        public IReadOnlyDictionary<string, T6MaterialInfo>? Materials;
    }

    sealed class IndexedAsset(string name)
    {
        public string Name { get; } = name;
        public List<string> Maps { get; } = [];
    }

    readonly Dictionary<string, MapContent> mapContent_ = new(StringComparer.Ordinal);
    readonly Dictionary<string, IndexedAsset> materialIndex_ = new(StringComparer.Ordinal);
    readonly Dictionary<string, IndexedAsset> textureIndex_ = new(StringComparer.Ordinal);
    // The texture identities of cube images (a world sky material's TextureCube); every other indexed texture is 2D.
    readonly HashSet<string> cubeTextures_ = new(StringComparer.Ordinal);
    readonly Dictionary<string, IndexedAsset> meshIndex_ = new(StringComparer.Ordinal);
    readonly HashSet<string> defaultImageSubstitutions_ = new(StringComparer.Ordinal);
    string? zoneMap_;
    LoadedZone? zone_;
    byte[]? worldPayload_;
    T6WorldProgramsMode? worldPayloadMode_;
    T6WorldPlacementCatalog? deferredCatalog_;
    IReadOnlyDictionary<string, T6StaticMesh>? levelMeshes_;
    ExceptionDispatchInfo? worldFailure_;
    ulong worldNativeLowerBound_;
    XAssetDatabase? database_;
    T6ImageSource? images_;

    internal T6WorldProgramsMode WorldProgramsMode =>
        T6WorldProgramsConfig.Resolve(frontEndStartContext_?.SelectedProject?.DescriptorPath);

    /// <summary>
    /// Reads the static inspection map's asset database, GfxWorld header, and image source under the provider gate
    /// so <c>T6MapInspectionWorldScript</c> / <c>T6MapInspectionGameMode</c> can publish original world programs
    /// without starting gameplay, GSC, or CSC.
    /// </summary>
    internal static T? ReadStaticInspectionDatabase<T>(Func<XAssetDatabase, uint, T6ImageSource?, T> read) where T : class
    {
        ArgumentNullException.ThrowIfNull(read);
        if (staticInspection_ is not { } plugin) return null;
        lock (plugin.gate_)
        {
            if (plugin.zone_ is not { IsLoaded: true } zone || plugin.database_ is not { } database) return null;
            return read(database, T6WorldSky.GfxWorldOf(zone), plugin.images_);
        }
    }

    /// <summary>
    /// Images served from a default stub: no loaded zone defines them, so a ',' reference got DB_CreateDefaultEntry's
    /// copy of $white (retail draws the same).
    /// </summary>
    internal IReadOnlyCollection<string> DefaultImageSubstitutions => defaultImageSubstitutions_;

    /// <summary>The asset database (null until the first capture that needs zone content).</summary>
    internal XAssetDatabase? Database => database_;

    void ReleaseCaches()
    {
        ReleaseDatabase();
        ReleaseLevelContent();
    }

    // Forgets what the captures extracted from the loaded level (its zone, world, meshes, materials, textures, models),
    // keeping the database: a match's end, where the client unloads the level's zones from the database it keeps
    // (T6ContentPlugin.FrontEnd.cs ProcessSessionExit), and with the database itself (ReleaseCaches).
    void ReleaseLevelContent()
    {
        ForgetLoadedLevel();
        defaultImageSubstitutions_.Clear();
        mapContent_.Clear();
        materialIndex_.Clear();
        textureIndex_.Clear();
        cubeTextures_.Clear();
        meshIndex_.Clear();
        skeletalModels_.Clear();
        skeletalMaterials_.Clear();
    }

    void ForgetLoadedLevel()
    {
        zoneMap_ = null;
        zone_ = null;
        worldPayload_ = null;
        worldPayloadMode_ = null;
        deferredCatalog_ = null;
        levelMeshes_ = null;
        worldFailure_ = null;
        worldNativeLowerBound_ = 0;
        animCache_.Reset();
    }

    // Drops the database. Off the main thread a client that still reads it is asked to retire and disposes the
    // database after itself (T6ContentPlugin.FrontEnd.cs: a provider call never waits for the main thread).
    void ReleaseDatabase()
    {
        bool retired = RetireFrontEnd();
        ForgetLoadedLevel();
        XAssetDatabase? database = database_;
        T6ImageSource? images = images_;
        if (!retired)
        {
            lock (handOverGate_)
            {
                if (clientPhase_ == ClientPhase.Retiring)
                {
                    // At most one database is ever shared with the client: the one it booted into.
                    releasedDatabase_ ??= database;
                    releasedImages_ ??= images;
                    database_ = null;
                    images_ = null;
                    return;
                }
            }
        }
        DisposeClientDatabase(database);
        database_ = null;
        images?.Dispose();
        images_ = null;
    }

    bool OwnsMaterial(string identity) =>
        identity == CollisionMaterialIdentity ? maps_.Count != 0 : materialIndex_.ContainsKey(identity);

    ExternalContentCaptureResult CaptureSourceEvidence(ExternalContentRequest request, string map,
        ExternalContentLimits limits)
    {
        ulong size = CheckInput(map, limits, StorageArchive);
        CheckOutput(size, limits, StorageArchive, size);
        if (size > limits.MaxTemporaryBytes)
            throw new CapacityException(StatusResourceCapacityExceeded, StorageArchive, size, size);
        byte[] bytes;
        using (T6ContentLoadingProfile.Measure("source-read", checked((long)size)))
            bytes = File.ReadAllBytes(MapFile(map));
        if ((ulong)bytes.LongLength != size)
            throw new IOException($"'{MapFile(map)}' changed size while it was read");
        Content(map).Source = (size, SourceChecksum(bytes));
        return new(new(StatusProduced, OwnershipAuthoritative, StorageArchive, size, size),
            [Record(request, RoleSourceEvidence, StorageArchive, request.RepresentationFourCC, bytes)]);
    }

    ExternalContentCaptureResult CaptureWorld(ExternalContentRequest request, string map, ExternalContentLimits limits)
    {
        ulong input = CheckInput(map, limits, StorageGenerated);
        if (frontEndStartContext_?.SelectedProject?.DescriptorPath is { Length: > 0 } descriptorPath)
            T6WorldProgramsConfig.SetDefaultDescriptorPath(descriptorPath);
        T6WorldProgramsMode worldProgramsMode = WorldProgramsMode;
        if (zoneMap_ != map || worldPayloadMode_ != worldProgramsMode || (worldPayload_ is null && worldFailure_ is null))
        {
            worldFailure_ = null;
            // The engine's loading screen observes these frames while this capture runs on its
            // loading thread (Ferrite.Managed.SlowTask).
            using var progress = new ProgressTask(10, $"Loading {map}...");
            progress.EnterProgressFrame(5, $"Loading {map} zone...");
            LoadedZone zone = LoadZone(map, handOver: true);
            try
            {
                progress.EnterProgressFrame(3, $"Extracting {map} world...");
                T6World world;
                T6World? inspectedWorld = null;
                try
                {
                    using (T6ContentLoadingProfile.Measure("world-extract"))
                    {
                        if (IsDeferredWorld)
                        {
                            world = T6WorldExtractor.ExtractDeferredWorld(zone, map, images_!, out var stats, IsStaticInspection);
                            inspectedWorld = world;
                            if (stats.DefaultMaterials.Count != 0)
                                throw new InvalidDataException($"Deferred base world requires real materials: {stats.DefaultMaterials.Count} defaults");
                            deferredCatalog_ = world.PlacementCatalog;
                        }
                        else if (IsStaticInspection)
                        {
                            world = T6WorldExtractor.ExtractInspection(zone, map, images_!, out var stats);
                            inspectedWorld = world;
                            // A placed XModel whose GUMP area is not resident is the retail default entry: a copy
                            // of "void" (DB_CreateDefaultEntry 00529060, g_defaultAssetName[ASSET_TYPE_XMODEL]),
                            // which R_AddStaticModelSurfacesCamera 008b9140 draws like any model. It is published
                            // as such (T6WorldGeometry.AddStaticModels); only default materials still reject.
                            if (stats.DefaultMaterials.Count != 0)
                                throw new InvalidDataException($"Static inspection requires real materials: {stats.DefaultMaterials.Count} default materials");
                            if (stats.DefaultModels.Count != 0)
                                Console.WriteLine($"T6Content: {map}: {stats.DefaultModels.Count} placed XModel names resolve to the retail default (void) entry");
                        }
                        else if (frontendProfile_.IsZombies)
                            world = T6WorldExtractor.ExtractComposedLevel(zone, map, images_!, out _);
                        else world = T6WorldExtractor.Extract(zone, map, images_!);
                    }
                }
                catch
                {
                    // Extraction may have completed before strict residency rejection. Retain its
                    // sky's cube sampler classification even while the world remains unavailable.
                    MaterialsOf(map, zone, inspectedWorld);
                    throw;
                }
                progress.EnterProgressFrame(1, $"Publishing {map} materials...");
                var materials = MaterialsOf(map, zone, world);
                foreach (string material in world.DrawnMaterials)
                    if (!materials.ContainsKey(material))
                        throw new InvalidDataException(
                            $"world material '{material}' has no lit or emissive technique to publish");
                foreach (string mesh in world.StaticMeshes.Keys)
                    Index(meshIndex_, StaticMeshIdentity(mesh), mesh, map);
                if (world.DeferredStaticPlacements)
                    foreach (var row in world.PlacementCatalog!.Placements)
                        Index(meshIndex_, StaticMeshIdentity(row.Model), row.Model, map);
                levelMeshes_ = world.StaticMeshes;
                if (worldProgramsMode == T6WorldProgramsMode.Original)
                {
                    worldNativeLowerBound_ = 4UL * NativeWorldBytesPerVertex + 3UL * NativeWorldBytesPerIndex;
                }
                else
                {
                    worldNativeLowerBound_ = (ulong)world.Vertices.Count * NativeWorldBytesPerVertex +
                        (ulong)world.Indices.Count * NativeWorldBytesPerIndex;
                    if (world.LightmapAtlas is { } lightmap)
                        worldNativeLowerBound_ += (ulong)lightmap.Width * (ulong)lightmap.Height * NativeLightmapBytesPerTexel +
                            (ulong)world.Vertices.Count * NativeLightmapBytesPerVertex +
                            (ulong)world.Surfaces.Count * NativeLightmapBytesPerSurface;
                }
                if (world.DeferredStaticPlacements)
                {
                    var catalog = world.PlacementCatalog!;
                    // WLD0 fixed rows plus canonical model bytes and cell/surface index storage.
                    worldNativeLowerBound_ += 32UL + (ulong)catalog.Placements.Count * 72UL +
                        (ulong)catalog.SurfaceIndices.Count * 4UL;
                    foreach (var row in catalog.Placements)
                        worldNativeLowerBound_ += (ulong)System.Text.Encoding.UTF8.GetByteCount(StaticMeshIdentity(row.Model));
                    foreach (var cell in catalog.CellMembership)
                        worldNativeLowerBound_ += 12UL + (ulong)(cell.PlacementIndices.Count + cell.SurfaceIndices.Count) * 4UL;
                }
                CheckOutput(worldNativeLowerBound_, limits, StorageGenerated, input);
                progress.EnterProgressFrame(1, $"Encoding {map}...");
                var (size, checksum) = Provenance(map);
                using (T6ContentLoadingProfile.Measure("world-document"))
                    worldPayload_ = WriteWorldContainer(world, map, size, checksum, MaximumTransportPayloadBytes, out _, worldProgramsMode);
                worldPayloadMode_ = worldProgramsMode;
            }
            catch (Exception error) when (error is not CapacityException)
            {
                // Deterministic for the resident zone: remembered so a retry (the legacy path probes "maps/<n>"
                // and "<n>") does not re-extract and re-serialize a map that cannot be published.
                worldFailure_ = ExceptionDispatchInfo.Capture(error);
                throw;
            }
        }
        worldFailure_?.Throw();
        if (IsDeferredWorld)
            (deferredCatalog_ ?? throw new InvalidOperationException("Deferred world has no retained source catalogue"))
                .Read(deferredCatalog_!.Generation, () => true);
        CheckOutput(worldNativeLowerBound_, limits, StorageGenerated, input);
        byte[] payload = worldPayload_!;
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, input, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.WJ01, payload)]);
    }

    // A static mesh of a map's world: the retained mesh of the loaded level, or the database's live XModel of that
    // name once a level that places it is loaded (T6 asset names are global, so it is the mesh that world placed).
    ExternalContentCaptureResult CaptureStaticMesh(ExternalContentRequest request, string identity,
        ExternalContentLimits limits)
    {
        IndexedAsset asset = meshIndex_[identity];
        string map = IsDeferredWorld ? zoneMap_ ?? throw new InvalidOperationException("No current deferred world") : PreferredMap(asset);
        LoadedZone zone = IsDeferredWorld ? zone_ ?? throw new InvalidOperationException("No current deferred source") : LoadZone(map);
        if (IsDeferredWorld)
        {
            var catalog = deferredCatalog_ ?? throw new InvalidOperationException("No current deferred catalogue");
            T6StaticMesh selected = catalog.Read(catalog.Generation, () =>
            {
                if (!catalog.Placements.Any(p => XAssetDatabase.AsciiEquals(p.Model, asset.Name)) &&
                    levelMeshes_?.Keys.Any(name => XAssetDatabase.AsciiEquals(name, asset.Name)) != true)
                    throw new InvalidDataException("Model is not an identity of the current deferred world");
                var winner = zone.Database.Find(XAssetType.XModel, asset.Name);
                if (winner is null || winner.IsDefault)
                    throw new InvalidDataException($"Deferred model '{asset.Name}' is unresolved; no default decoder permitted");
                return T6WorldExtractor.ExtractStaticMesh(zone, asset.Name) ??
                    throw new InvalidDataException($"Deferred model '{asset.Name}' has no drawable LOD 0");
            });
            FilterLods(selected, map);
            CheckOutput(NativeModelLowerBound(selected), limits, StorageGenerated, 0);
            byte[] selectedPayload = WriteStaticMeshContainer(selected, request.Identity);
            CheckTransport(selectedPayload);
            return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)selectedPayload.Length),
                [Record(request, RoleNativeProduct, StorageGenerated, FourCC.SJ01, selectedPayload)]);
        }
        T6StaticMesh mesh = T6WorldGeometry.TryResolveDefaultModel(zone.Database, asset.Name)?.Mesh
            ?? levelMeshes_?.GetValueOrDefault(asset.Name)
            ?? T6WorldExtractor.ExtractStaticMesh(zone, asset.Name)
            ?? throw new InvalidDataException($"XModel '{asset.Name}' of '{map}' has no drawable LOD 0");
        FilterLods(mesh, map);
        CheckOutput(NativeModelLowerBound(mesh), limits, StorageGenerated, 0);
        return FinishStaticMeshCapture(request, mesh);
    }

    // Prepares a non-deferred static mesh under gate_; serialization runs concurrently outside gate_.
    T6StaticMesh PrepareStaticMeshLocked(string identity, ExternalContentLimits limits)
    {
        IndexedAsset asset = meshIndex_[identity];
        string map = PreferredMap(asset);
        LoadedZone zone = LoadZone(map);
        T6StaticMesh mesh = T6WorldGeometry.TryResolveDefaultModel(zone.Database, asset.Name)?.Mesh
            ?? levelMeshes_?.GetValueOrDefault(asset.Name)
            ?? T6WorldExtractor.ExtractStaticMesh(zone, asset.Name)
            ?? throw new InvalidDataException($"XModel '{asset.Name}' of '{map}' has no drawable LOD 0");
        FilterLods(mesh, map);
        CheckOutput(NativeModelLowerBound(mesh), limits, StorageGenerated, 0);
        return mesh;
    }

    static ExternalContentCaptureResult FinishStaticMeshCapture(ExternalContentRequest request, T6StaticMesh mesh)
    {
        // The binary container of the SJ01 document: the engine converts it to the same MDL0 without parsing a
        // number per vertex (a map's static meshes are most of what a cold world load converts).
        byte[] payload = WriteStaticMeshContainer(mesh, request.Identity);
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.SJ01, payload)]);
    }

    // Drops the lower LODs whose materials are not published for the map (the first such LOD and every one after it), so a
    // LOD never references a material the engine cannot resolve. Idempotent; the mesh keeps LOD 0 and any earlier LODs.
    void FilterLods(T6StaticMesh mesh, string map)
    {
        int keep = 0;
        while (keep < mesh.Lods.Count &&
               mesh.Lods[keep].Sections.All(s => MaterialInfoOf(map, s.Material) is not null))
            ++keep;
        if (keep == mesh.Lods.Count)
            return;
        mesh.Lods.RemoveRange(keep, mesh.Lods.Count - keep);
        if (keep == 0)
            mesh.Distance = null;
    }

    // What MDL0 stores at least: each section's distinct referenced vertices (convert_static_mesh compacts them per
    // section) and its indices, plus the RGBA8 colour stream when any vertex is tinted (MDL0 v6).
    static ulong NativeModelLowerBound(T6StaticMesh mesh)
    {
        ulong bytes = 0;
        bool coloured = mesh.Vertices.Any(v => v.HasColor);
        var referenced = new HashSet<uint>();
        foreach (T6MeshSection section in mesh.Sections)
        {
            referenced.Clear();
            for (uint i = 0; i < section.IndexCount; ++i)
                referenced.Add(mesh.Indices[(int)(section.FirstIndex + i)]);
            bytes += (ulong)referenced.Count * (NativeModelBytesPerVertex + (coloured ? 4UL : 0UL)) + section.IndexCount * NativeModelBytesPerIndex;
        }
        foreach (T6StaticMeshLod lod in mesh.Lods)
            foreach (T6MeshSection section in lod.Sections)
            {
                referenced.Clear();
                for (uint i = 0; i < section.IndexCount; ++i)
                    referenced.Add(lod.Indices[(int)(section.FirstIndex + i)]);
                bytes += (ulong)referenced.Count * NativeModelBytesPerVertex + section.IndexCount * NativeModelBytesPerIndex;
            }
        return bytes;
    }

    // MJ01 "path" is the request's identity: the legacy material manager accepts a provider MAT0 only when its
    // source_material equals the ".vmt" compatibility spelling it asked for (material_resource_manager.cpp).
    byte[] MaterialPayload(string requestIdentity, string identity)
    {
        byte[] payload;
        if (identity == CollisionMaterialIdentity)
        {
            payload = WriteMaterialDocument(requestIdentity, null, false, null, false);
        }
        else
        {
            IndexedAsset asset = materialIndex_[identity];
            string map = PreferredMap(asset);
            T6MaterialInfo info = MaterialInfoOf(map, asset.Name) ??
                throw new InvalidDataException($"material '{asset.Name}' has no extracted policy");
            if (info.Sky is { } sky)
            {
                payload = WriteSkyMaterialDocument(requestIdentity, TextureIdentity(sky.CubeImage), sky);
            }
            else if (info.TileBlend is { } tileBlend)
            {
                payload = WriteTileBlendMaterialDocument(requestIdentity, tileBlend, info);
            }
            else if (info.Lprobe is { } lprobe)
            {
                payload = WriteLprobeMaterialDocument(requestIdentity, lprobe, info);
            }
            else if (info.WaterFallback)
            {
                payload = WriteWaterFallbackMaterialDocument(requestIdentity, info);
            }
            else if (T6MaterialExtractor.ShouldUseModelFallback(info))
            {
                string? texture = string.IsNullOrEmpty(info.ColorImage) ? null : TextureIdentity(info.ColorImage);
                payload = WriteModelFallbackMaterialDocument(requestIdentity, texture, info);
            }
            else
            {
                string? texture = string.IsNullOrEmpty(info.ColorImage) ? null : TextureIdentity(info.ColorImage);
                payload = WriteMaterialDocument(requestIdentity, texture, info.Translucent, info.AlphaCutoff, info.NoCull);
            }
        }
        CheckTransport(payload);
        return payload;
    }

    static ExternalContentCaptureResult CaptureMaterial(ExternalContentRequest request, byte[] payload) =>
        new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.MJ01, payload)]);

    (T6ImageSource.PreparedCapture Source, string AssetName) PrepareTextureLocked(string identity)
    {
        IndexedAsset asset = textureIndex_[identity];
        string map = PreferredMap(asset);
        LoadZone(map);
        if (database_!.IsDefault(XAssetType.Image, asset.Name))
            defaultImageSubstitutions_.Add(asset.Name);
        bool cube = cubeTextures_.Contains(identity);
        return (images_!.PrepareCapture(database_, asset.Name, cube), asset.Name);
    }

    static ExternalContentCaptureResult FinishTextureCapture(ExternalContentRequest request,
        T6ImageSource.PreparedCapture source, string assetName, ExternalContentLimits limits)
    {
        if (source.Cube)
            return FinishCubeTextureCapture(request, source, assetName, limits);
        T6DecodedImage? decoded;
        using (T6ContentLoadingProfile.Measure("texture-source-decode"))
            decoded = T6ImageSource.DecodePrepared2D(source, limits.MaxTemporaryBytes);
        if (decoded is not { } image)
            return new(NotFound, []);
        if (image.Width <= 0 || image.Height <= 0 || (ulong)image.Width * (ulong)image.Height > 268_435_456UL)
            throw new InvalidDataException($"image '{assetName}' has unusable dimensions {image.Width}x{image.Height}");
        ulong texels = (ulong)image.Width * (ulong)image.Height * 4;
        if ((ulong)image.Rgba.LongLength != texels)
            throw new InvalidDataException($"image '{assetName}' decoded {image.Rgba.LongLength} bytes, expected {texels}");
        if (texels > limits.MaxDecodedBytes)
            throw new CapacityException(StatusOutputCapacityExceeded, StorageGenerated, 0, texels);
        CheckOutput(texels, limits, StorageGenerated, 0);
        byte[] payload;
        using (T6ContentLoadingProfile.Measure("texture-document", image.Rgba.LongLength))
            payload = WriteTextureDocument(image);
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.TJ01, payload)]);
    }

    // A world sky material's TextureCube: the six level-0 faces of its cube image as a TJ01 version 2 cube.
    static ExternalContentCaptureResult FinishCubeTextureCapture(ExternalContentRequest request,
        T6ImageSource.PreparedCapture source, string assetName, ExternalContentLimits limits)
    {
        T6DecodedCube? decoded;
        using (T6ContentLoadingProfile.Measure("cube-source-decode"))
            decoded = T6ImageSource.DecodePreparedCube(source, limits.MaxTemporaryBytes);
        if (decoded is not { } cube)
            return new(NotFound, []);
        if (cube.Size <= 0 || (ulong)cube.Size * (ulong)cube.Size > 268_435_456UL || cube.Faces.Length != 6)
            throw new InvalidDataException($"cube image '{assetName}' has unusable faces ({cube.Faces.Length} of {cube.Size}^2)");
        ulong faceBytes = (ulong)cube.Size * (ulong)cube.Size * 4;
        if (cube.Faces.Any(face => (ulong)face.LongLength != faceBytes))
            throw new InvalidDataException($"cube image '{assetName}' decoded a face of the wrong size");
        ulong texels = faceBytes * 6;
        if (cube.Mips is { Length: > 1 } mips)
        {
            for (int level = 1; level < mips.Length; ++level)
            {
                int dimension = Math.Max(1, cube.Size >> level);
                ulong bytes = (ulong)dimension * (ulong)dimension * 4;
                if (mips[level].Length != 6 || mips[level].Any(face => (ulong)face.LongLength != bytes))
                    throw new InvalidDataException($"cube image '{assetName}' mip {level} has invalid faces");
                texels = checked(texels + bytes * 6);
            }
        }
        if (texels > limits.MaxDecodedBytes)
            throw new CapacityException(StatusOutputCapacityExceeded, StorageGenerated, 0, texels);
        CheckOutput(texels, limits, StorageGenerated, 0);
        byte[] payload;
        using (T6ContentLoadingProfile.Measure("cube-document", checked((long)texels)))
            payload = WriteCubeTextureDocument(cube);
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.TJ01, payload)]);
    }

    ulong CheckInput(string map, ExternalContentLimits limits, uint storage)
    {
        ulong size = (ulong)new FileInfo(MapFile(map)).Length;
        if (size == 0)
            throw new InvalidDataException($"'{MapFile(map)}' is empty");
        if (size > limits.MaxInputBytes)
            throw new CapacityException(StatusInputCapacityExceeded, storage, size, 0);
        return size;
    }

    static void CheckOutput(ulong outputBytes, ExternalContentLimits limits, uint storage, ulong inputBytes)
    {
        if (outputBytes > limits.MaxEncodedBytes)
            throw new CapacityException(StatusOutputCapacityExceeded, storage, inputBytes, outputBytes);
        if (outputBytes > limits.MaxRetainedBytes)
            throw new CapacityException(StatusResourceCapacityExceeded, storage, inputBytes, outputBytes);
    }

    static void CheckTransport(byte[] payload)
    {
        if (payload.Length == 0)
            throw new InvalidDataException("a record payload is empty");
        if ((ulong)payload.LongLength > MaximumTransportPayloadBytes)
            throw new InvalidDataException(
                $"a {payload.LongLength}-byte payload exceeds the managed transport's {MaximumTransportPayloadBytes} bytes");
    }

    MapContent Content(string map)
    {
        if (!mapContent_.TryGetValue(map, out var content))
            mapContent_.Add(map, content = new MapContent());
        return content;
    }

    (ulong Size, uint Checksum) Provenance(string map)
    {
        MapContent content = Content(map);
        if (content.Source is not { } source)
        {
            byte[] bytes = File.ReadAllBytes(MapFile(map));
            content.Source = source = ((ulong)bytes.LongLength, SourceChecksum(bytes));
        }
        return source;
    }

    // The level of the map, loaded over the resident zones (loaded on first use). A failed load leaves the database
    // in an unknown state, so it is dropped and rebuilt on the next request.
    // Off the main thread the load defers (DeferredCaptureException, before anything changes) while it needs the main
    // thread first: a world capture (`handOver`) until the LUI client has handed this level over, any load of a level
    // the client did not prepare until the client has retired (T6ContentPlugin.FrontEnd.cs "Threads and locks").
    LoadedZone LoadZone(string map, bool handOver = false)
    {
        if (modeTransition_ is not null || ApplicationModeOwner?.Snapshot.TargetMode is not null)
            throw new DeferredCaptureException();
        bool zombiesGameplay = frontendProfile_.IsZombies && !IsStaticInspection;
        if (zoneMap_ == map && zone_ is { IsLoaded: true })
            return zone_;
        if (handOver && ClientHandOverPending(map))
            throw new DeferredCaptureException();
        // The client ran the level-load transition for this map on the main thread (the front end unloaded, the
        // loading screen up): Com_LoadLevelFastFiles is what is left. Otherwise the client retires first (the level
        // load frees the front end).
        bool prepared = ClientPreparedLevel(map, out LuiCodLevelRequest? request);
        // A Zombies level is composed from the request the client's Com_LoadLevelFastFiles admitted (t6zm 0052c040):
        // there is no map-only Zombies load and no client-less Zombies database.
        if (zombiesGameplay && (!prepared || request is not { Product: T6ProductMode.Zombies } || database_ is null))
            throw new InvalidOperationException($"Zombies level '{map}' loads only through the running client's level request.");
        // A synchronous engine load (a startup +map with --frames, headless) reaches here on the game thread before the client
        // ran its own `map` transition (retail runs +map inside the client after Com_Init): no client frame can run first,
        // so the front end retires and the level has no live session for the listen server. Said once, by name.
        if (!prepared && handOver && OnMainThread && Phase is ClientPhase.Registered or ClientPhase.Running)
            ReportFrontEnd($"T6 client: '{map}' is loaded synchronously on the game thread before the client ran its `map` " +
                "transition (an engine startup map under --frames); the front end retires and no listen server starts. Travel " +
                "through the client instead (its `map` command, START MATCH, T6_PROFILE_AUTOJOIN=1) or run without --frames.");
        if (!prepared && !RetireFrontEnd())
            throw new DeferredCaptureException();
        zoneMap_ = null;
        zone_ = null;
        worldPayload_ = null;
        deferredCatalog_ = null;
        levelMeshes_ = null;
        worldFailure_ = null;
        skeletalModels_.Clear();
        animCache_.Reset();
        try
        {
            // The source version of the files this load reads (product digests: T6ContentPlugin.ProductDigests.cs).
            installFingerprint_ = InstallFingerprint(InstallRoot!, Language);
            if (database_ is null)
            {
                var profile = IsStaticInspection ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
                images_ = IsStaticInspection ? T6ImageSource.ForStaticInspection(InstallRoot!, Language, profile) : new T6ImageSource(InstallRoot!, Language, profile);
                database_ = new XAssetDatabase(InstallRoot!, Language, profile) { PackRegistry = images_ };
                if (IsStaticInspection) database_.ConfigureClientSoundAssetRegistration(false);
                else AttachClientAssetOwner(database_);
                using (T6ContentLoadingProfile.Measure("resident-zone-load"))
                    database_.LoadMpResidentZones();
            }
            using (T6ContentLoadingProfile.Measure("level-zone-load"))
                zone_ = IsStaticInspection ? database_.LoadZombiesInspectionLevel(map, inspectionGroup_, inspectionLocation_, inspectionGametype_, inspectionAllAreas_) :
                    zombiesGameplay ? LoadZombiesLevel(database_, request!) :
                    prepared ? database_.LoadLevelFastFiles(map) : database_.LoadMpLevel(map);
        }
        catch
        {
            ReleaseDatabase();
            throw;
        }
        zoneMap_ = map;
        // Reflection cubes are code samplers, rather than material texture-table
        // entries. Publish the actual image assets of this loaded level too.
        foreach (var image in database_!.AssetsOfType(XAssetType.Image))
        {
            if (database_.Memory.U8(image.Header + L.GfxImage.mapType) != 5) continue;
            string name = image.Name.StartsWith(',') ? image.Name[1..] : image.Name;
            string identity = TextureIdentity(name);
            Index(textureIndex_, identity, name, map);
            cubeTextures_.Add(identity);
        }
        return zone_;
    }

    // t6zm 0052c040 for the admitted request: shared, base and the so_<group>_<map> overlay. TranZit's client script
    // (clientscripts/mp/zm_transit_gump.csc) then requests exactly one initial area in GUMP slot 0 for the start
    // location (CL_LoadGump 004e69e0 -> DB_LoadGump 006c2da0); that area is made resident here, through the same runtime
    // slot transition, so the world capture sees its static models. The client script's later request for the same
    // area in slot 0 finds it resident (DB_LoadGump's same-name return) and signals Sys_GumpLoaded as retail does.
    static LoadedZone LoadZombiesLevel(XAssetDatabase database, LuiCodLevelRequest request)
    {
        LoadedZone zone = database.LoadZombiesLevelFastFiles(request.Map, request.ZombiesGameModeGroup!);
        if (request.Map == "zm_transit" && ZombiesInitialTranZitArea(request.ZombiesStartLocation) is { } area)
        {
            // Retail TranZit preallocates GUMP memory strides with zm_transit_gump_prealloc_0 so any later
            // area GUMP (diner, tunnel, farm, town, powerstation, etc.) fits inside the retained stride.
            database.LoadRuntimeGump("zm_transit_gump_prealloc_0", 0);
            database.LoadRuntimeGump(area, 0);
        }
        return zone;
    }

    static string? ZombiesInitialTranZitArea(string? location) => location switch
    {
        "transit" => "zm_transit_gump_busstation",
        "town" => "zm_transit_gump_town",
        "farm" => "zm_transit_gump_farm",
        "diner" => "zm_transit_gump_diner",
        "power" => "zm_transit_gump_powerstation",
        _ => null,
    };

    // Extracts a map's material policies once and indexes the identities it publishes (materials and their
    // colour images): every material the map zone lists (its definitions and its ',' references, resolved) and every
    // material the extracted world draws with (its surfaces' and its static meshes', those of static models another
    // zone defines included). The world's sky material is published as a sky material over its cube image.
    IReadOnlyDictionary<string, T6MaterialInfo> MaterialsOf(string map, LoadedZone zone, T6World? world = null)
    {
        MapContent content = Content(map);
        if (content.Materials is { } known)
        {
            // A zone-only pass (a failed extraction) may have run first; the world adds its sky material.
            if (world?.Sky is { } lateSky && !(known.TryGetValue(lateSky.Material, out var lateInfo) && lateInfo.Sky is not null))
            {
                var updated = new Dictionary<string, T6MaterialInfo>(known, StringComparer.OrdinalIgnoreCase);
                AddSkyMaterial(updated, lateSky, map);
                content.Materials = updated;
                return updated;
            }
            return known;
        }
        var materials = new Dictionary<string, T6MaterialInfo>(T6MaterialExtractor.Extract(zone), StringComparer.OrdinalIgnoreCase);
        if (world is not null)
        {
            var drawn = world.DrawnMaterials.Where(m => !materials.ContainsKey(m)).ToArray();
            foreach (var (name, info) in T6MaterialExtractor.Extract(zone.Database, drawn))
                materials[name] = info;
            // Materials only the lower static-mesh LODs use are optional: one without a publishable technique costs
            // that LOD (FilterLods), never the world.
            foreach (string name in world.LodMaterials.Where(m => !materials.ContainsKey(m)).ToArray())
            {
                try
                {
                    foreach (var (lodName, info) in T6MaterialExtractor.Extract(zone.Database, [name]))
                        materials[lodName] = info;
                }
                catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or ArgumentException)
                {
                    Console.Error.WriteLine($"T6Content: warning: LOD material '{name}' of '{map}' is unavailable: {error.Message}");
                }
            }
        }
        // The sky material replaces its generic analysis: its colour image is a cube (TextureCube, not a 2D texture).
        if (world?.Sky is { } sky)
            materials[sky.Material] = new T6MaterialInfo(sky.Material, null, false, null, false, sky);
        foreach (var (name, info) in materials)
        {
            Index(materialIndex_, MaterialIdentity(name), name, map);
            if (!string.IsNullOrEmpty(info.ColorImage))
                Index(textureIndex_, TextureIdentity(info.ColorImage), info.ColorImage, map);
            IndexShaderTextures(info, map);
            if (info.Sky is { } skyInfo)
                IndexCube(skyInfo, map);
        }
        content.Materials = materials;
        return materials;
    }

    void IndexShaderTextures(T6MaterialInfo info, string map)
    {
        var textures = info.Lprobe?.Textures ?? info.TileBlend?.Textures;
        if (textures is null) return;
        foreach (var texture in textures)
            Index(textureIndex_, TextureIdentity(texture.ImageName), texture.ImageName, map);
    }

    void AddSkyMaterial(Dictionary<string, T6MaterialInfo> materials, T6Sky sky, string map)
    {
        materials[sky.Material] = new T6MaterialInfo(sky.Material, null, false, null, false, sky);
        Index(materialIndex_, MaterialIdentity(sky.Material), sky.Material, map);
        IndexCube(sky, map);
    }

    void IndexCube(T6Sky sky, string map)
    {
        string identity = TextureIdentity(sky.CubeImage);
        Index(textureIndex_, identity, sky.CubeImage, map);
        cubeTextures_.Add(identity);
    }

    /// <summary>Whether an indexed texture identity is a cube image (served as TextureCube, subtype 3).</summary>
    internal bool IsCubeTexture(string identity) => cubeTextures_.Contains(identity);

    static void Index(Dictionary<string, IndexedAsset> index, string identity, string name, string map)
    {
        if (!index.TryGetValue(identity, out var asset))
            index.Add(identity, asset = new IndexedAsset(name));
        if (!asset.Maps.Contains(map))
            asset.Maps.Add(map);
    }

    // T6 asset names are global (the DB keeps one asset per name), so any map zone that contains the asset serves
    // it; the resident zone is preferred to avoid a re-parse.
    string PreferredMap(IndexedAsset asset) =>
        zoneMap_ is not null && asset.Maps.Contains(zoneMap_) ? zoneMap_ : asset.Maps[0];
}
