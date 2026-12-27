using Ferrite.Managed;

namespace T6.Content;

/// <summary>
/// Ferrite managed external-content provider for retail Black Ops II (T6) PC multiplayer maps.
/// It publishes, under the <c>GAME</c> PathId: every <c>zone/all/mp_*.ff</c> map as a world candidate (source
/// evidence = the raw fastfile, native product = a WJ01 world document), every static mesh a loaded map's world
/// places as an SJ01 document, and every material/image of a map zone it has loaded as MJ01/TJ01 documents. Ferrite's
/// bridge converts WJ01/SJ01/MJ01/TJ01 to WNP1/MDL0/MAT0/TEX0.
/// The wire rules this class obeys are documented in <c>Docs/FerriteProviderContract.md</c>; every answer is one
/// of the canonical shapes <c>engine_runtime_provider.cpp</c> (canonical_flat_result) accepts, and no exception
/// other than <see cref="ArgumentNullException"/> for a null argument ever leaves Enumerate/Resolve/Capture
/// (the managed host faults the plugin permanently on any other exception).
/// </summary>
public sealed partial class T6ContentPlugin : IFerriteGamePluginV1, IFerriteRetainedContentPlugin,
    IFerriteConcurrentContentPlugin
{
    // Allow concurrent engine loader threads into the plugin: direct writes (WriteDirect), texture I/O + BC
    // decoding + TJ01 encoding, static/skeletal mesh serialization, and animation serialization run concurrently
    // outside gate_, while gate_ serializes only metadata/zone transitions and cache mutations.
    public int MaxConcurrentCalls => Math.Clamp(Environment.ProcessorCount, 2, 8);

    // flat_external_content_provider_factory.hpp numbering.
    internal const uint StatusPresent = 1;
    internal const uint StatusNotFound = 2;
    internal const uint StatusMissingRepresentation = 3;
    internal const uint StatusFailed = 4;
    internal const uint StatusInputCapacityExceeded = 5;
    internal const uint StatusOutputCapacityExceeded = 6;
    internal const uint StatusResourceCapacityExceeded = 7;
    internal const uint StatusProduced = 9;
    // kRuntimeExternalContentDeferredV1: a capture that needs the main thread first (docs/csharp_scripting.md).
    internal const uint StatusDeferred = 11;
    internal const uint OwnershipNoOwner = 1;
    internal const uint OwnershipAuthoritative = 2;
    internal const uint StorageUnknown = 0;
    internal const uint StorageArchive = 2;
    internal const uint StorageGenerated = 4;
    internal const uint RoleSourceEvidence = 1;
    internal const uint RoleNativeProduct = 2;
    internal const uint DomainWorldCandidate = 1;
    internal const uint DomainContent = 2;
    internal const uint SubtypeUnspecified = 0;
    internal const uint SubtypeMaterial = 1;
    internal const uint SubtypeTexture2D = 2;
    internal const uint SubtypeTextureCube = 3;
    // native_asset_subtype(): NativeAssetProductKind + 1 (Model 4). The Animation requests (kind 5, subtype 6) a static
    // mesh answers NotFound whatever their subtype.
    internal const uint SubtypeModel = 5;
    // NativeAssetProductKind::Animation (5) + 1.
    internal const uint SubtypeAnimation = 6;
    // NativeAssetProductKind::PhysicsAsset (10) + 1: a skeletal Model's ragdoll (PHY0, answered with PJ01).
    internal const uint SubtypePhysicsAsset = 11;
    internal const string GamePathId = "GAME";

    static readonly ExternalContentResolution NotFound = new(StatusNotFound, OwnershipNoOwner, StorageUnknown);
    static readonly ExternalContentCaptureResult Deferred =
        new(new(StatusDeferred, OwnershipAuthoritative, StorageUnknown), []);

    readonly object gate_ = new();
    readonly T6ContentLoadingProfile loadingProfile_ = new();
    int profiledCaptures_;
    bool started_;
    GamePluginContext? frontEndStartContext_;
    readonly string? inspectionMap_;
    readonly string? inspectionGroup_;
    readonly string? inspectionLocation_;
    readonly string? inspectionGametype_;
    readonly bool inspectionAllAreas_;
    readonly bool deferredWorld_;
    public const string DeferredWorldVariable = "T6_DEFERRED_WORLD_CATALOG";
    internal bool IsDeferredWorld => deferredWorld_;
    internal bool IsStaticInspection => inspectionMap_ is not null;

    public const string StaticInspectionMapVariable = "T6_STATIC_INSPECTION_MAP";
    public const string StaticInspectionGroupVariable = "T6_STATIC_INSPECTION_GROUP";
    public const string StaticInspectionLocationVariable = "T6_STATIC_INSPECTION_LOCATION";
    public const string StaticInspectionGametypeVariable = "T6_STATIC_INSPECTION_GAMETYPE";

    public const string StaticInspectionAllAreasVariable = "T6_STATIC_INSPECTION_ALL_AREAS";

    public T6ContentPlugin()
    {
        string? deferred = Environment.GetEnvironmentVariable(DeferredWorldVariable);
        if (!string.IsNullOrEmpty(deferred) && deferred is not ("0" or "1"))
            throw new ArgumentException("T6_DEFERRED_WORLD_CATALOG must be 0 or 1");
        deferredWorld_ = deferred == "1";
        // Explicit developer launch only. Never infer inspection or product mode from a map command.
        string? map = Environment.GetEnvironmentVariable(StaticInspectionMapVariable);
        string? group = Environment.GetEnvironmentVariable(StaticInspectionGroupVariable);
        string? location = Environment.GetEnvironmentVariable(StaticInspectionLocationVariable);
        string? gametype = Environment.GetEnvironmentVariable(StaticInspectionGametypeVariable);
        if (string.IsNullOrEmpty(map)) map = null;
        if (string.IsNullOrEmpty(group)) group = null;
        if (string.IsNullOrEmpty(location)) location = null;
        if (string.IsNullOrEmpty(gametype)) gametype = null;
        string? allAreasValue = Environment.GetEnvironmentVariable(StaticInspectionAllAreasVariable);
        if (!string.IsNullOrEmpty(allAreasValue) && allAreasValue is not ("0" or "1"))
            throw new ArgumentException("T6_STATIC_INSPECTION_ALL_AREAS must be 0 or 1");
        bool allAreas = allAreasValue == "1";
        if (map is null && group is null && location is null && gametype is null && !allAreas) return;
        Loader.XAssetDatabase.ValidateZombiesInspectionRequest(map ?? "", group);
        Loader.XAssetDatabase.ZombiesInspectionArea(map ?? "", group, location, gametype);
        Loader.XAssetDatabase.ValidateZombiesInspectionAllAreas(map ?? "", location, gametype, allAreas);
        inspectionMap_ = map;
        inspectionGroup_ = group;
        inspectionLocation_ = location;
        inspectionGametype_ = gametype;
        inspectionAllAreas_ = allAreas;
    }

    /// <summary>An isolated provider for a developer's static Zombies inspection; no frontend or gameplay owner.</summary>
    public T6ContentPlugin(string zombiesInspectionMap, string? group, string? location = null, string? gametype = null, bool allAreas = false, bool deferredWorld = false)
    {
        deferredWorld_ = deferredWorld;
        Loader.XAssetDatabase.ValidateZombiesInspectionRequest(zombiesInspectionMap, group);
        Loader.XAssetDatabase.ZombiesInspectionArea(zombiesInspectionMap, group, location, gametype);
        Loader.XAssetDatabase.ValidateZombiesInspectionAllAreas(zombiesInspectionMap, location, gametype, allAreas);
        inspectionMap_ = zombiesInspectionMap;
        inspectionGroup_ = group;
        inspectionLocation_ = location;
        inspectionGametype_ = gametype;
        inspectionAllAreas_ = allAreas;
    }

    volatile string lastFailure_ = "";
    /// <summary>Why the most recent Capture answered Failed (exception type and message); empty otherwise.</summary>
    internal string LastFailure { get => lastFailure_; private set => lastFailure_ = value; }

    public void Start(GamePluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (gate_)
        {
            // A restart re-reads the roots; the host itself starts a plugin exactly once.
            Clear();
            MountInstall(context);
            started_ = true;
            if (!IsStaticInspection) current_ = this;
            else staticInspection_ = this;
            frontEndStartContext_ = context;
            if (!IsStaticInspection)
                StartFrontEnd(context);
            // A misconfigured install leaves the provider started with no maps; say why, once, at start.
            ReportFrontEnd($"T6Content: {InstallDiagnostic}; {FrontEndDiagnostic}");
        }
    }

    public IReadOnlyList<ExternalContentCandidate> Enumerate(ExternalContentRequest query)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (gate_)
        {
            try
            {
                return EnumerateCore(query);
            }
            catch (Exception error)
            {
                // Enumerate has no status channel: an empty list is the only non-faulting refusal.
                LastFailure = Describe(error);
                return [];
            }
        }
    }

    public ExternalContentResolution Resolve(ExternalContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate_)
        {
            try
            {
                Target target = Classify(request);
                return WithDirectTexture(request, target, WithProductDigest(request, target));
            }
            catch (Exception error)
            {
                LastFailure = Describe(error);
                return new(StatusFailed, OwnershipAuthoritative, StorageUnknown);
            }
        }
    }

    public ExternalContentCaptureResult Capture(ExternalContentRequest request,
        ExternalContentCaptureKind kind, ExternalContentLimits limits)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(limits);
        LastFailure = "";
        using var profileBinding = loadingProfile_.Bind();
        var capturePhase = T6ContentLoadingProfile.Measure("capture");
        try
        {
            ExternalContentCaptureResult result = CaptureCore(request, kind, limits);
            if (T6RecordDigestLog.Enabled)
                foreach (ExternalContentRecord record in result.Records)
                    T6RecordDigestLog.Write(record.Identity, record.RepresentationFourCC, record.RepresentationSubtype,
                        record.Payload, "capture");
            return result;
        }
        catch (DeferredCaptureException)
        {
            // The main thread goes first (a world the LUI client loads: its level-load transition; a client that
            // must retire): nothing changed, the engine asks again (T6ContentPlugin.FrontEnd.cs).
            return Deferred;
        }
        catch (T6IPakReadPressureException)
        {
            // Pressure is temporary, never an intrinsic capacity failure.
            return Deferred;
        }
        catch (T6SourceReadCapacityException capacity)
        {
            return new(new(StatusResourceCapacityExceeded, OwnershipAuthoritative, StorageGenerated, capacity.RequiredBytes, 0), []);
        }
        catch (CapacityException capacity)
        {
            return new(new(capacity.Status, OwnershipAuthoritative, capacity.Storage,
                capacity.RequiredInputBytes, capacity.RequiredOutputBytes), []);
        }
        catch (Exception error)
        {
            LastFailure = Describe(error);
            ReportFailure(request, error);
            return new(new(StatusFailed, OwnershipAuthoritative, StorageUnknown), []);
        }
        finally
        {
            capturePhase.Dispose();
            if (Interlocked.Increment(ref profiledCaptures_) % 256 == 0)
                ReportFrontEnd("T6 loading profile (inclusive phase totals): " + loadingProfile_.Report());
        }
    }

    public void Stop()
    {
        lock (gate_)
            Clear();
    }

    void Clear()
    {
        sourceOperationGeneration_ = checked(sourceOperationGeneration_ + 1);
        PublishSourceOwnerChange();
        if (profiledCaptures_ != 0)
            ReportFrontEnd("T6 loading profile (inclusive phase totals): " + loadingProfile_.Report());
        loadingProfile_.Clear();
        profiledCaptures_ = 0;
        frontEndStartContext_ = null;
        ReleaseCaches();
        UnmountInstall();
        LastFailure = "";
        started_ = false;
    }

    IReadOnlyList<ExternalContentCandidate> EnumerateCore(ExternalContentRequest query)
    {
        if (!started_ || query.PathId != GamePathId)
            return [];
        IEnumerable<string> identities;
        if (query.Domain == DomainWorldCandidate &&
            (query.RepresentationFourCC == 0 || query.RepresentationFourCC == FourCC.WNP1) &&
            query.RepresentationSubtype == SubtypeUnspecified)
        {
            string? map = query.Identity.Length == 0 ? null : MapName(query.Identity);
            identities = query.Identity.Length == 0 ? WorldNames : map is null ? [] : new[] { map };
        }
        else if (query.Domain == DomainContent && query.RepresentationFourCC == FourCC.MAT0 &&
                 query.RepresentationSubtype is SubtypeUnspecified or SubtypeMaterial)
        {
            if (query.Identity.Length == 0)
                identities = OwnsMaterial(CollisionMaterialIdentity)
                    ? materialIndex_.Keys.Append(CollisionMaterialIdentity) : materialIndex_.Keys;
            else
                identities = MaterialKey(query.Identity) is { } key && OwnsMaterial(key) ? new[] { query.Identity } : [];
        }
        else if (query.Domain == DomainContent && query.RepresentationFourCC == FourCC.MDL0 &&
                 query.RepresentationSubtype is SubtypeUnspecified or SubtypeModel)
        {
            if (query.Identity.Length == 0)
                identities = meshIndex_.Keys;
            else
                identities = meshIndex_.ContainsKey(CanonicalIdentity(query.Identity)) ? new[] { query.Identity } : [];
        }
        else if (query.Domain == DomainContent && query.RepresentationFourCC == FourCC.TEX0 &&
                 query.RepresentationSubtype is SubtypeUnspecified or SubtypeTexture2D or SubtypeTextureCube)
        {
            // A 2D request lists the 2D images, a cube request the cube images, an unspecified one both.
            bool Listed(string identity) => query.RepresentationSubtype == SubtypeUnspecified ||
                IsCubeTexture(identity) == (query.RepresentationSubtype == SubtypeTextureCube);
            if (query.Identity.Length == 0)
                identities = textureIndex_.Keys.Where(Listed);
            else
                identities = textureIndex_.ContainsKey(CanonicalIdentity(query.Identity)) &&
                    Listed(CanonicalIdentity(query.Identity)) ? new[] { query.Identity } : [];
        }
        else
        {
            return [];
        }
        // Candidates echo the query's PathId/representation; flags 0; at most the host's 16384 candidates.
        return identities.Order(StringComparer.Ordinal).Take(MaximumCandidates)
            .Select(identity => new ExternalContentCandidate(identity, query.Representation, GamePathId,
                AssetIdentity(identity), query.RepresentationFourCC, query.RepresentationSubtype))
            .ToArray();
    }

    ExternalContentCaptureResult CaptureCore(ExternalContentRequest request, ExternalContentCaptureKind kind,
        ExternalContentLimits limits)
    {
        Target target;
        ulong publicationGeneration = 0;
        ExternalContentDigest? publicationDigest = null;
        T6ImageSource.PreparedCapture? preparedTexture = null;
        string? preparedTextureName = null;
        T6StaticMesh? preparedStaticMesh = null;
        T6SkeletalModel? preparedSkeletalModel = null;
        SkeletalTarget preparedSkeletalTarget = default;
        List<T6AnimClip>? preparedAnimClips = null;
        byte[]? preparedPhysicsDocument = null;

        lock (gate_)
        {
            if (kind == ExternalContentCaptureKind.WorldAuthored)
                return CaptureWorldAuthored(request);

            target = Classify(request);
            if (target.Resolution.Status != StatusPresent)
                return new(target.Resolution, []);
            // A material's digest is its document's hash: generated once here, checked, then published.
            if (target.Kind == TargetKind.Material)
            {
                if (limits.MaxRecords == 0)
                    throw new CapacityException(StatusResourceCapacityExceeded, target.Resolution.Storage, 0, 0);
                byte[] material = MaterialPayload(request.Identity, target.Key);
                RequireResolvedDigest(request, target, material);
                if (kind != ExternalContentCaptureKind.Content)
                    throw new InvalidOperationException($"capture kind {(uint)kind} does not address a content request");
                // Original MJ01 document bytes were generated under the real provider gate and
                // RequireResolvedDigest checked this same document. Transfer that exact immutable
                // generated input with its actual Source owner generation; no Valve file/BSP token.
                ExternalContentDigest digest = ProductDigest(request, target, material)
                    ?? throw new InvalidOperationException("Generated material has no source digest");
                ExternalContentCaptureResult captured = CaptureMaterial(request, material);
                return captured with { Records = captured.Records.Select(record => record with {
                    SourcePublicationGeneration = sourceOperationGeneration_,
                    SourcePublicationDigest = digest }).ToArray() };
            }
            RequireResolvedDigest(request, target);
            bool worldTarget = target.Kind is TargetKind.MapSource or TargetKind.MapWorld;
            if (kind != (worldTarget ? ExternalContentCaptureKind.World : ExternalContentCaptureKind.Content))
                throw new InvalidOperationException(
                    $"capture kind {(uint)kind} does not address a {(worldTarget ? "world" : "content")} request");
            // Kinds 1 and 2 publish exactly one record (managed_external_content_provider_plugin.cpp capture()).
            if (limits.MaxRecords == 0)
                throw new CapacityException(StatusResourceCapacityExceeded, target.Resolution.Storage, 0, 0);

            if (target.Kind == TargetKind.MapSource)
                return CaptureSourceEvidence(request, target.Key, limits);
            if (target.Kind == TargetKind.MapWorld)
                return CaptureWorld(request, target.Key, limits);
            if (target.Kind == TargetKind.StaticMesh && IsDeferredWorld)
            {
                ExternalContentCaptureResult deferredResult = CaptureStaticMesh(request, target.Key, limits);
                return PublishDeferredStaticInput(request, deferredResult);
            }

            // Prepare immutable/pinned source state under gate_ so I/O, decoding, and document serialization run
            // concurrently outside gate_.
            publicationGeneration = sourceOperationGeneration_;
            switch (target.Kind)
            {
                case TargetKind.StaticMesh:
                    preparedStaticMesh = PrepareStaticMeshLocked(target.Key, limits);
                    publicationDigest = ProductDigest(request, target, null);
                    break;
                case TargetKind.SkeletalMesh:
                    preparedSkeletalTarget = ParseSkeletal(target.Key);
                    preparedSkeletalModel = PrepareSkeletalMeshLocked(preparedSkeletalTarget, limits);
                    if (preparedSkeletalModel is null)
                        return new(NotFound, []);
                    publicationDigest = ProductDigest(request, target, null);
                    break;
                case TargetKind.SkeletalPhysics:
                    preparedSkeletalTarget = ParseSkeletal(target.Key);
                    preparedPhysicsDocument = PrepareSkeletalPhysicsLocked(preparedSkeletalTarget, limits);
                    if (preparedPhysicsDocument is null)
                        return new(NotFound, []);
                    publicationDigest = ProductDigest(request, target, null);
                    break;
                case TargetKind.SkeletalAnimations:
                    preparedSkeletalTarget = ParseSkeletal(target.Key);
                    (preparedSkeletalModel, preparedAnimClips) = PrepareSkeletalAnimationsLocked(preparedSkeletalTarget, limits);
                    if (preparedSkeletalModel is null || preparedAnimClips is null)
                        return new(NotFound, []);
                    break;
                case TargetKind.Texture:
                    (preparedTexture, preparedTextureName) = PrepareTextureLocked(target.Key);
                    publicationDigest = ProductDigest(request, target, null);
                    break;
                default:
                    throw new InvalidOperationException($"unexpected capture target {target.Kind}");
            }
        }

        ExternalContentCaptureResult result;
        if (preparedTexture is not null)
        {
            using (preparedTexture)
                result = FinishTextureCapture(request, preparedTexture, preparedTextureName!, limits);
        }
        else if (preparedStaticMesh is not null)
            result = FinishStaticMeshCapture(request, preparedStaticMesh);
        else if (target.Kind == TargetKind.SkeletalMesh)
            result = FinishSkeletalMeshCapture(request, preparedSkeletalModel!, preparedSkeletalTarget);
        else if (target.Kind == TargetKind.SkeletalPhysics)
            result = FinishSkeletalPhysicsCapture(request, preparedPhysicsDocument!);
        else
            result = FinishSkeletalAnimationsCapture(request, preparedSkeletalModel!, preparedAnimClips!);

        if (publicationDigest is { } inputDigest && result.Records.Count != 0)
            result = result with { Records = result.Records.Select(record => record with {
                SourcePublicationGeneration = publicationGeneration,
                SourcePublicationDigest = inputDigest }).ToArray() };
        return result;
    }

    // Authored world content (kind 3): T6 maps carry no separately authored dependency records, so the answer is
    // Produced with zero records and zero sizes -- the only empty shape canonical_flat_result accepts for role 3.
    ExternalContentCaptureResult CaptureWorldAuthored(ExternalContentRequest request)
    {
        if (!started_ || request.PathId != GamePathId || request.Domain != DomainWorldCandidate ||
            (request.Identity.Length != 0 && MapName(request.Identity) is null))
            return new(NotFound, []);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated), []);
    }

    enum TargetKind { None, MapSource, MapWorld, StaticMesh, SkeletalMesh, SkeletalAnimations, SkeletalPhysics, Material, Texture }

    /// <param name="Key">Map name for world targets; canonical identity (legacy suffix removed) for content.</param>
    readonly record struct Target(TargetKind Kind, string Key, ExternalContentResolution Resolution);

    // The single request classifier behind Resolve and Capture. Resolve answers carry no sizes: the engine
    // requires required* == 0 on every Resolve result.
    Target Classify(ExternalContentRequest request)
    {
        if (!started_ || request.PathId != GamePathId)
            return new(TargetKind.None, "", NotFound);
        if (request.Domain == DomainWorldCandidate)
        {
            if (MapName(request.Identity) is not { } map)
                return new(TargetKind.None, "", NotFound);
            if (request.RepresentationFourCC == 0 && request.RepresentationSubtype == SubtypeUnspecified)
                return new(TargetKind.MapSource, map, new(StatusPresent, OwnershipAuthoritative, StorageArchive));
            if (request.RepresentationFourCC == FourCC.WNP1 && request.RepresentationSubtype == SubtypeUnspecified)
                return new(TargetKind.MapWorld, map, new(StatusPresent, OwnershipAuthoritative, StorageGenerated));
            return new(TargetKind.None, map,
                new(StatusMissingRepresentation, OwnershipAuthoritative, StorageArchive));
        }
        if (request.Domain == DomainContent)
        {
            // A static mesh is a Model (MDL0, answered with SJ01). The runtime asks every decoded Model for an
            // animation of the same identity (ANM0); a static mesh has none, and NotFound is the only answer the
            // runtime tolerates there (any other status aborts the world load).
            string mesh = CanonicalIdentity(request.Identity);
            if (TryParseSkeletalIdentity(mesh, out _))
            {
                // A skeletal Model is MDL0 (answered with KJ01) and ANM0 (answered with AJ01) of one identity. The XModel's
                // existence is decided by the capture (the database is loaded lazily): a Model the zones do not hold
                // answers NotFound there.
                if (request.RepresentationFourCC == FourCC.MDL0 &&
                    request.RepresentationSubtype is SubtypeUnspecified or SubtypeModel)
                    return new(TargetKind.SkeletalMesh, mesh, new(StatusPresent, OwnershipAuthoritative, StorageGenerated));
                if (request.RepresentationFourCC == FourCC.ANM0 &&
                    request.RepresentationSubtype is SubtypeUnspecified or SubtypeAnimation)
                    return new(TargetKind.SkeletalAnimations, mesh, new(StatusPresent, OwnershipAuthoritative, StorageGenerated));
                // Its ragdoll (PHY0, answered with PJ01): ragdoll.cfg definition 1 bound to the XModel's skeleton; a model
                // without the definition's bones answers NotFound at the capture (T6ContentPlugin.SkeletalPhysics.cs).
                if (request.RepresentationFourCC == FourCC.PHY0 &&
                    request.RepresentationSubtype is SubtypeUnspecified or SubtypePhysicsAsset)
                    return new(TargetKind.SkeletalPhysics, mesh, new(StatusPresent, OwnershipAuthoritative, StorageGenerated));
                return new(TargetKind.None, mesh,
                    new(StatusMissingRepresentation, OwnershipAuthoritative, StorageGenerated));
            }
            if (meshIndex_.ContainsKey(mesh))
            {
                if (request.RepresentationFourCC == FourCC.MDL0 &&
                    request.RepresentationSubtype is SubtypeUnspecified or SubtypeModel)
                    return new(TargetKind.StaticMesh, mesh, new(StatusPresent, OwnershipAuthoritative, StorageGenerated));
                if (request.RepresentationFourCC == FourCC.ANM0)
                    return new(TargetKind.None, mesh, NotFound);
                return new(TargetKind.None, mesh,
                    new(StatusMissingRepresentation, OwnershipAuthoritative, StorageGenerated));
            }
            if (MaterialKey(request.Identity) is { } material && (OwnsMaterial(material) || AdoptDatabaseMaterial(material)))
            {
                return request.RepresentationFourCC == FourCC.MAT0 &&
                       request.RepresentationSubtype is SubtypeUnspecified or SubtypeMaterial
                    ? new(TargetKind.Material, material, new(StatusPresent, OwnershipAuthoritative, StorageGenerated))
                    : new(TargetKind.None, material,
                        new(StatusMissingRepresentation, OwnershipAuthoritative, StorageGenerated));
            }
            string texture = CanonicalIdentity(request.Identity);
            if (textureIndex_.ContainsKey(texture) || AdoptDatabaseImage(texture))
            {
                // A cube image (a sky material's TextureCube) is only a TextureCube; every other image only a 2D one.
                uint dimension = IsCubeTexture(texture) ? SubtypeTextureCube : SubtypeTexture2D;
                return request.RepresentationFourCC == FourCC.TEX0 &&
                       (request.RepresentationSubtype == SubtypeUnspecified || request.RepresentationSubtype == dimension)
                    ? new(TargetKind.Texture, texture, new(StatusPresent, OwnershipAuthoritative, StorageGenerated))
                    : new(TargetKind.None, texture,
                        new(StatusMissingRepresentation, OwnershipAuthoritative, StorageGenerated));
            }
        }
        return new(TargetKind.None, "", NotFound);
    }

    static ExternalContentRecord Record(ExternalContentRequest request, uint role, uint storage, uint fourCC,
        byte[] payload) =>
        // Every field echoes the request except the FourCC of a neutral document (WJ01/SJ01/MJ01/TJ01), which the
        // native bridge replaces with the converted WNP1/MDL0/MAT0/TEX0 -- the request's FourCC -- before validation.
        new(role, storage, request.Identity, request.Representation, request.PathId, request.AssetId, fourCC,
            request.RepresentationSubtype, payload);

    static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";

    static void ReportFailure(ExternalContentRequest request, Exception error)
    {
        try
        {
            Console.Error.WriteLine($"T6Content: capture of '{request.Identity}' ({request.Representation}) failed: " +
                Describe(error));
        }
        catch (Exception)
        {
            // Diagnostics must never turn a Failed answer into a faulting exception.
        }
    }

    /// <summary>A capture off the main thread that needs the main thread first, thrown before anything changed:
    /// answered Deferred.</summary>
    sealed class DeferredCaptureException() : Exception("the capture waits for the main thread");

    /// <summary>A capacity outcome: reported with the limits' status and no records.</summary>
    sealed class CapacityException(uint status, uint storage, ulong requiredInputBytes, ulong requiredOutputBytes)
        : Exception($"capacity status {status}")
    {
        public uint Status { get; } = status;
        public uint Storage { get; } = storage;
        public ulong RequiredInputBytes { get; } = requiredInputBytes;
        public ulong RequiredOutputBytes { get; } = requiredOutputBytes;
    }
}
