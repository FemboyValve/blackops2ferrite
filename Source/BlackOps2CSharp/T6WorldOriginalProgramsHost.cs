using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>
/// Headless preparation summary for the complete original-shader world renderer (BSP + static models).
/// </summary>
internal sealed class PreparedOriginalWorldHostResult
{
    public required PreparedWorldBspResult Bsp { get; init; }
    public required StaticModelWorldPlan StaticModels { get; init; }
    public required int UniquePsoCount { get; init; }
    public int BspDrawCount => Bsp.PreparedDrawCount;
    public required int StaticModelDrawCount { get; init; }
    public required int PreparedStaticModelPlacementCount { get; init; }
    public IReadOnlySet<uint> RefusedBspSurfaces => Bsp.RefusedSurfaces;
    public required IReadOnlySet<int> RefusedStaticModelPlacements { get; init; }
    public required IReadOnlyList<string> StaticModelRefusalReasons { get; init; }
}

/// <summary>
/// Runtime owner of the original retail DXBC world renderer (<c>B8</c>): owns <see cref="T6WorldCodeImages"/>,
/// <see cref="T6MaterialPrograms"/>, <see cref="PublishedWorldBspResult"/>, and <see cref="StaticModelPublishResult"/>.
/// Publishes lit BSP surfaces via <see cref="T6MaterialPrograms.PublishWorldBsp"/> and LOD0 static models via
/// <see cref="T6WorldStaticModelPrograms.PublishStaticModels"/> using <see cref="T6MaterialPrograms.GetOrCreateProgram"/>
/// + <see cref="T6MaterialPrograms.BuildDrawDescription"/> + <see cref="World.AddIndexedDraw"/> so static-model draws
/// are owned once by <see cref="StaticModelPublishResult"/> and disposed strictly before
/// <see cref="T6MaterialPrograms.Dispose"/>.
/// </summary>
internal sealed class T6WorldOriginalProgramsHost : IDisposable
{
    const float RetailZNearX = 4f * 0.984375f; // 3.9375f, matches T6CodeConstants.CreateRetailWorldDefaults
    const int MaxIndexedVisibilityBatch = 65536;

    readonly World world_;
    readonly T6WorldCodeImages codeImages_;
    readonly T6FxFloatZProducer? floatZProducer_;
    readonly T6ResolvedSceneProducer? resolvedSceneProducer_;
    readonly T6MaterialPrograms materialPrograms_;
    readonly PublishedWorldBspResult bspResult_;
    readonly StaticModelPublishResult staticModelsResult_;
    readonly WorldIndexedDraw[] bspDraws_;
    readonly WorldIndexedDraw[] staticModelDraws_;
    readonly WorldIndexedDraw[] allDraws_;
    bool disposed_;

    T6WorldOriginalProgramsHost(
        World world,
        T6WorldCodeImages codeImages,
        T6FxFloatZProducer? floatZProducer,
        T6ResolvedSceneProducer? resolvedSceneProducer,
        T6MaterialPrograms materialPrograms,
        PublishedWorldBspResult bspResult,
        StaticModelPublishResult staticModelsResult)
    {
        world_ = world;
        codeImages_ = codeImages;
        floatZProducer_ = floatZProducer;
        resolvedSceneProducer_ = resolvedSceneProducer;
        materialPrograms_ = materialPrograms;
        bspResult_ = bspResult;
        staticModelsResult_ = staticModelsResult;

        IReadOnlyList<WorldIndexedDraw> bspOwned = materialPrograms.OwnedDraws;
        IReadOnlyList<WorldIndexedDraw> staticOwned = staticModelsResult.Draws;
        bspDraws_ = new WorldIndexedDraw[bspOwned.Count];
        for (int i = 0; i < bspOwned.Count; ++i)
            bspDraws_[i] = bspOwned[i];
        staticModelDraws_ = new WorldIndexedDraw[staticOwned.Count];
        for (int i = 0; i < staticOwned.Count; ++i)
            staticModelDraws_[i] = staticOwned[i];
        allDraws_ = new WorldIndexedDraw[bspDraws_.Length + staticModelDraws_.Length];
        Array.Copy(bspDraws_, 0, allDraws_, 0, bspDraws_.Length);
        Array.Copy(staticModelDraws_, 0, allDraws_, bspDraws_.Length, staticModelDraws_.Length);
    }

    public T6WorldCodeImages CodeImages => codeImages_;
    public T6MaterialPrograms MaterialPrograms => materialPrograms_;
    public PublishedWorldBspResult BspResult => bspResult_;
    public StaticModelPublishResult StaticModelsResult => staticModelsResult_;

    public IReadOnlySet<uint> RefusedBspSurfaces => bspResult_.RefusedSurfaces;
    public IReadOnlySet<int> RefusedStaticModelPlacements => staticModelsResult_.RefusedPlacementIndices;

    public int BspDrawCount => bspResult_.PublishedDrawCount;
    public int StaticModelDrawCount => staticModelsResult_.PublishedDrawCount;
    public int TotalDrawCount => allDraws_.Length;
    public int UniquePsoCount => materialPrograms_.PublishedProgramCount;

    /// <summary>
    /// Builds <see cref="T6CodeConstants"/> populated with the map's retail sun direction, sun diffuse radiance,
    /// and <c>exposureRemap</c> from <c>GfxWorld.sunParse.initWorldSun</c>.
    /// </summary>
    internal static T6CodeConstants BuildSceneCodeConstants(XMemory mem, uint gfxWorld)
    {
        ArgumentNullException.ThrowIfNull(mem);
        var (sunDirection, sunDiffuse, exposureRemap) = ReadSunAndExposure(mem, gfxWorld);
        return new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = T6CodeConstants.CreateRetailWorldDefaults(
                sunDirection: sunDirection,
                sunDiffuse: sunDiffuse,
                exposureRemap: exposureRemap),
            CameraOrigin = Vector3.Zero,
            AllowEngineViewPatches = true,
        });
    }

    /// <summary>
    /// Prepares all lit BSP surfaces and LOD0 static-model passes headlessly (without a live GPU <see cref="World"/>),
    /// returning combined PSO, draw, and refusal accounting.
    /// </summary>
    internal static PreparedOriginalWorldHostResult PrepareHeadless(
        XAssetDatabase database,
        uint gfxWorld,
        T6ImageSource? imageSource = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld header address must be non-zero.", nameof(gfxWorld));

        imageSource ??= database.PackRegistry as T6ImageSource;
        T6CodeConstants codeConstants = BuildSceneCodeConstants(database.Memory, gfxWorld);

        using T6WorldCodeImages codeImages = T6WorldCodeImages.PrepareForWorld(database, gfxWorld, imageSource);
        using var materialPrograms = new T6MaterialPrograms();

        PreparedWorldBspResult bsp = materialPrograms.PrepareWorldBsp(
            database, gfxWorld, codeConstants, codeImages, imageSource, log);

        var uiAssets = new T6UiAssets(database, imageSource);
        StaticModelWorldPlan staticPlan = T6WorldStaticModelPrograms.PrepareStaticModels(
            database, gfxWorld, codeImages, uiAssets);
        PrewarmStaticModelImages(database, staticPlan, codeImages, imageSource);

        var refusedPlacements = new HashSet<int>();
        var refusalReasons = new List<string>();
        int staticDrawCount = 0;
        int preparedPlacements = 0;

        int index = 0;
        int total = staticPlan.Sections.Count;
        while (index < total)
        {
            int placementIndex = staticPlan.Sections[index].PlacementIndex;
            int groupEnd = index + 1;
            while (groupEnd < total && staticPlan.Sections[groupEnd].PlacementIndex == placementIndex)
                ++groupEnd;

            int placementDraws = 0;
            bool placementRefused = false;
            for (int s = index; s < groupEnd; ++s)
            {
                StaticModelSectionPlan section = staticPlan.Sections[s];
                T6MaterialTechnique? techObj = section.Material.Technique(section.Technique);
                if (techObj is null || techObj.Passes.Count == 0)
                {
                    placementRefused = true;
                    refusalReasons.Add($"Static model placement {placementIndex} '{section.ModelName}' material '{section.Material.Name}' t{section.Technique} has no passes.");
                    break;
                }

                T6VertexDeclType declType = section.UsesPackedLmapVc
                    ? T6VertexDeclType.PackedLmapVc
                    : T6VertexDeclType.Packed;

                for (int p = 0; p < techObj.Passes.Count; ++p)
                {
                    try
                    {
                        _ = materialPrograms.PreparePass(
                            database: database,
                            material: section.Material,
                            techniqueType: section.Technique,
                            passIndex: p,
                            declType: declType,
                            codeConstants: codeConstants,
                            objectInputs: section.ObjectInputs,
                            codeImages: codeImages,
                            lightmapIndex: T6WorldCodeImages.LightmapNoneIndex,
                            reflectionProbeIndex: section.ReflectionProbeIndex,
                            geometry: null,
                            surfaceIndices: null,
                            boundsMin: section.BoundsMin,
                            boundsMax: section.BoundsMax,
                            worldOrigin: section.WorldOrigin,
                            maxDrawDistance: section.MaxDrawDistance,
                            imageSource: imageSource,
                            minDrawDistance: section.MinDrawDistance,
                            distanceOrigin: section.DistanceOrigin);
                        ++placementDraws;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException)
                    {
                        placementRefused = true;
                        refusalReasons.Add(
                            $"Static model placement {placementIndex} '{section.ModelName}' material '{section.Material.Name}' t{section.Technique} p{p}: {ex.Message}");
                        break;
                    }
                }

                if (placementRefused)
                    break;
            }

            if (placementRefused)
            {
                refusedPlacements.Add(placementIndex);
            }
            else
            {
                staticDrawCount += placementDraws;
                ++preparedPlacements;
            }

            index = groupEnd;
        }

        return new PreparedOriginalWorldHostResult
        {
            Bsp = bsp,
            StaticModels = staticPlan,
            UniquePsoCount = materialPrograms.UniquePreparedPsoCount,
            StaticModelDrawCount = staticDrawCount,
            PreparedStaticModelPlacementCount = preparedPlacements,
            RefusedStaticModelPlacements = refusedPlacements,
            StaticModelRefusalReasons = refusalReasons,
        };
    }

    /// <summary>
    /// Publishes all lit BSP surfaces and LOD0 static models of <paramref name="gfxWorld"/> into
    /// <paramref name="world"/> using original retail DXBC indexed programs.
    /// </summary>
    internal static T6WorldOriginalProgramsHost Publish(
        World world,
        XAssetDatabase database,
        uint gfxWorld,
        T6ImageSource? imageSource = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(database);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld header address must be non-zero.", nameof(gfxWorld));

        imageSource ??= database.PackRegistry as T6ImageSource;
        T6CodeConstants codeConstants = BuildSceneCodeConstants(database.Memory, gfxWorld);

        T6WorldCodeImages? codeImages = null;
        T6FxFloatZProducer? floatZProducer = null;
        T6ResolvedSceneProducer? resolvedSceneProducer = null;
        T6MaterialPrograms? materialPrograms = null;
        StaticModelPublishResult? staticModels = null;

        float zNearX = codeConstants.TryGetSceneCode(T6CodeConstants.CodeZNear, out Vector4 zNearVec) &&
                       float.IsFinite(zNearVec.X) && zNearVec.X > 0f
            ? zNearVec.X
            : RetailZNearX;

        WorldViewTexture? floatZTexture = null;
        WorldViewTexture? resolvedSceneTexture = null;

        WorldViewTexture? EnsureFloatZ()
        {
            if (floatZProducer is null)
            {
                floatZProducer = new T6FxFloatZProducer(world, log);
                floatZTexture = floatZProducer.TryEnsure(zNearX);
            }
            return floatZTexture;
        }

        WorldViewTexture? EnsureResolvedScene()
        {
            if (resolvedSceneProducer is null)
            {
                resolvedSceneProducer = new T6ResolvedSceneProducer(world, log);
                resolvedSceneTexture = resolvedSceneProducer.TryEnsure();
            }
            return resolvedSceneTexture;
        }

        try
        {
            codeImages = T6WorldCodeImages.PrepareForWorld(database, gfxWorld, imageSource);
            materialPrograms = new T6MaterialPrograms();

            PreparedWorldBspResult preparedBsp = materialPrograms.PrepareWorldBsp(
                database, gfxWorld, codeConstants, codeImages, imageSource, log);
            if (preparedBsp.RequiresFloatZ)
                EnsureFloatZ();
            if (preparedBsp.RequiresResolvedScene)
                EnsureResolvedScene();

            PublishedWorldBspResult bspResult = materialPrograms.PublishPreparedWorldBsp(
                world, preparedBsp, codeImages, log, floatZTexture, resolvedSceneTexture);

            var uiAssets = new T6UiAssets(database, imageSource);
            StaticModelWorldPlan staticPlan = T6WorldStaticModelPrograms.PrepareStaticModels(
                database, gfxWorld, codeImages, uiAssets);
            PrewarmStaticModelImages(database, staticPlan, codeImages, imageSource);

            staticModels = T6WorldStaticModelPrograms.PublishStaticModels(
                world,
                staticPlan,
                (section, geometry) => PublishStaticModelSection(
                    world, database, section, geometry, codeConstants, codeImages, materialPrograms, imageSource,
                    EnsureFloatZ, EnsureResolvedScene),
                onSectionRefused: (placementIndex, section, reason) =>
                {
                    string message = $"[T6WorldOriginalProgramsHost] Static model placement {placementIndex} '{section.ModelName}' material '{section.Material.Name}' refused: {reason}";
                    if (log is not null) log(message);
                    else Console.Error.WriteLine(message);
                });

            var host = new T6WorldOriginalProgramsHost(
                world, codeImages, floatZProducer, resolvedSceneProducer, materialPrograms, bspResult, staticModels);
            log?.Invoke(
                $"T6 original world programs published: bspDraws={host.BspDrawCount}, staticModelDraws={host.StaticModelDrawCount}, " +
                $"uniquePsos={host.UniquePsoCount}, refusedBspSurfaces={host.RefusedBspSurfaces.Count}, " +
                $"refusedStaticModelPlacements={host.RefusedStaticModelPlacements.Count}.");
            return host;
        }
        catch
        {
            // Strict reverse dependency order:
            // StaticModelPublishResult -> T6MaterialPrograms -> FloatZ & ResolvedScene producers -> T6WorldCodeImages.
            try { staticModels?.Dispose(); }
            finally
            {
                try { materialPrograms?.Dispose(); }
                finally
                {
                    try { floatZProducer?.Dispose(); }
                    finally
                    {
                        try { resolvedSceneProducer?.Dispose(); }
                        finally { codeImages?.Dispose(); }
                    }
                }
            }
            throw;
        }
    }

    /// <summary>Updates all tracked dynamic <c>cb2</c> <c>gameTime</c> constant buffers for the current frame.</summary>
    public void UpdateFrame(float gameTimeSeconds)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        materialPrograms_.UpdateFrame(gameTimeSeconds);
    }

    /// <summary>Updates dynamic <c>cb0</c> scene constants (fog and optional <c>hdrControl0</c> exposure remap) for the current frame.</summary>
    public void UpdateSceneConstants(in T6ClientFog.Constants fog, float? exposureRemap = null)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        materialPrograms_.UpdateSceneConstants(fog, exposureRemap);
    }

    /// <summary>
    /// Batched visibility update for all published world draws (BSP draws followed by static-model draws),
    /// backed by <see cref="World.SetIndexedDrawVisibility"/> for DPVS cell/frustum culling.
    /// </summary>
    public void SetDrawsVisible(ReadOnlySpan<bool> visible)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        SetDrawsVisibleCore(allDraws_, visible);
    }

    /// <summary>Batched visibility update for all published BSP world draws.</summary>
    public void SetBspVisibility(ReadOnlySpan<bool> visible)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        SetDrawsVisibleCore(bspDraws_, visible);
    }

    /// <summary>Batched visibility update for all published static-model draws.</summary>
    public void SetStaticModelVisibility(ReadOnlySpan<bool> visible)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        SetDrawsVisibleCore(staticModelDraws_, visible);
    }

    void SetDrawsVisibleCore(ReadOnlySpan<WorldIndexedDraw> draws, ReadOnlySpan<bool> visible)
    {
        if (draws.Length != visible.Length)
            throw new ArgumentException($"Expected {draws.Length} visibility flags, got {visible.Length}.", nameof(visible));
        if (draws.Length == 0)
            return;

        int offset = 0;
        while (offset < draws.Length)
        {
            int count = Math.Min(draws.Length - offset, MaxIndexedVisibilityBatch);
            world_.SetIndexedDrawVisibility(draws.Slice(offset, count), visible.Slice(offset, count));
            offset += count;
        }
    }

    public void Dispose()
    {
        if (disposed_)
            return;
        disposed_ = true;

        // StaticModelPublishResult -> T6MaterialPrograms -> FloatZ & ResolvedScene producers -> T6WorldCodeImages.
        try { staticModelsResult_.Dispose(); }
        finally
        {
            try { materialPrograms_.Dispose(); }
            finally
            {
                try { floatZProducer_?.Dispose(); }
                finally
                {
                    try { resolvedSceneProducer_?.Dispose(); }
                    finally { codeImages_.Dispose(); }
                }
            }
        }
    }

    static void PrewarmStaticModelImages(
        XAssetDatabase database,
        StaticModelWorldPlan staticPlan,
        T6WorldCodeImages codeImages,
        T6ImageSource? imageSource)
    {
        var seenMatTech = new HashSet<(uint MaterialPtr, int Technique)>();
        var seenImages = new HashSet<uint>();
        var imageHeaders = new List<uint>();

        for (int i = 0; i < staticPlan.Sections.Count; ++i)
        {
            StaticModelSectionPlan section = staticPlan.Sections[i];
            if (!seenMatTech.Add((section.MaterialPtr, section.Technique)))
                continue;

            T6MaterialTechnique? techObj = section.Material.Technique(section.Technique);
            if (techObj is null)
                continue;

            for (int p = 0; p < techObj.Passes.Count; ++p)
            {
                T6MaterialPass pass = techObj.Passes[p];
                CollectPassMaterialImages(pass.DynamicArguments, seenImages, imageHeaders);
                CollectPassMaterialImages(pass.StableArguments, seenImages, imageHeaders);
            }
        }

        if (imageHeaders.Count > 0)
            codeImages.PrewarmImages(database, imageHeaders, imageSource);
    }

    static void CollectPassMaterialImages(
        IReadOnlyList<T6MaterialArgument> args,
        HashSet<uint> seenImages,
        List<uint> imageHeaders)
    {
        for (int i = 0; i < args.Count; ++i)
        {
            T6MaterialArgument arg = args[i];
            if (arg.Type == T6MaterialArgumentType.MaterialPixelSampler &&
                arg.Texture is { Image: > 0 } texDef &&
                seenImages.Add(texDef.Image))
            {
                imageHeaders.Add(texDef.Image);
            }
        }
    }

    static IReadOnlyList<WorldIndexedDraw>? PublishStaticModelSection(
        World world,
        XAssetDatabase database,
        StaticModelSectionPlan section,
        WorldIndexedGeometry geometry,
        T6CodeConstants codeConstants,
        T6WorldCodeImages codeImages,
        T6MaterialPrograms materialPrograms,
        T6ImageSource? imageSource,
        Func<WorldViewTexture?> ensureFloatZ,
        Func<WorldViewTexture?> ensureResolvedScene)
    {
        T6MaterialTechnique? techObj = section.Material.Technique(section.Technique);
        if (techObj is null || techObj.Passes.Count == 0)
            return null;

        T6VertexDeclType declType = section.UsesPackedLmapVc
            ? T6VertexDeclType.PackedLmapVc
            : T6VertexDeclType.Packed;

        var draws = new List<WorldIndexedDraw>(techObj.Passes.Count);
        try
        {
            for (int p = 0; p < techObj.Passes.Count; ++p)
            {
                PreparedPassDraw preparedDraw = materialPrograms.PreparePass(
                    database: database,
                    material: section.Material,
                    techniqueType: section.Technique,
                    passIndex: p,
                    declType: declType,
                    codeConstants: codeConstants,
                    objectInputs: section.ObjectInputs,
                    codeImages: codeImages,
                    lightmapIndex: T6WorldCodeImages.LightmapNoneIndex,
                    reflectionProbeIndex: section.ReflectionProbeIndex,
                    geometry: null,
                    surfaceIndices: null,
                    boundsMin: section.BoundsMin,
                    boundsMax: section.BoundsMax,
                    worldOrigin: section.WorldOrigin,
                    maxDrawDistance: section.MaxDrawDistance,
                    imageSource: imageSource,
                    minDrawDistance: section.MinDrawDistance,
                    distanceOrigin: section.DistanceOrigin);

                WorldViewTexture? floatZTexture = preparedDraw.Program.UsesFloatZ ? ensureFloatZ() : null;
                WorldViewTexture? resolvedSceneTexture = preparedDraw.Program.UsesResolvedScene ? ensureResolvedScene() : null;

                // Publish via GetOrCreateProgram + BuildDrawDescription + world.AddIndexedDraw (NOT BuildDraw)
                // so each draw has a single owner (StaticModelPublishResult).
                WorldIndexedProgram program = materialPrograms.GetOrCreateProgram(world, preparedDraw.Program, codeImages);
                WorldIndexedDrawDescription drawDesc = materialPrograms.BuildDrawDescription(
                    world, program, preparedDraw, codeImages, geometry, floatZTexture, resolvedSceneTexture);
                draws.Add(world.AddIndexedDraw(drawDesc));
            }

            return draws;
        }
        catch
        {
            for (int i = 0; i < draws.Count; ++i)
                draws[i].Dispose();
            throw;
        }
    }

    static (Vector3 SunDirection, Vector3 SunDiffuse, float ExposureRemap) ReadSunAndExposure(XMemory mem, uint gfxWorld)
    {
        uint sun = gfxWorld + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun;
        var angles = new Vector3(
            mem.F32(sun + L.GfxWorldSun.angles),
            mem.F32(sun + L.GfxWorldSun.angles + 4),
            mem.F32(sun + L.GfxWorldSun.angles + 8));
        var sunCd = new Vector4(
            mem.F32(sun + L.GfxWorldSun.sunCd),
            mem.F32(sun + L.GfxWorldSun.sunCd + 4),
            mem.F32(sun + L.GfxWorldSun.sunCd + 8),
            mem.F32(sun + L.GfxWorldSun.sunCd + 12));
        float exposure = mem.F32(sun + L.GfxWorldSun.exposure);
        var (direction, radiance) = T6WorldSky.InterpretSun(angles, sunCd);

        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z) ||
            direction.LengthSquared() <= 1e-12f)
            direction = Vector3.Normalize(new Vector3(0.4f, 0.3f, 0.85f));
        if (!float.IsFinite(radiance.X) || !float.IsFinite(radiance.Y) || !float.IsFinite(radiance.Z))
            radiance = Vector3.One;

        float exposureRemap = float.IsFinite(exposure) ? MathF.Pow(2f, -(exposure + 2f)) : 0.25f;
        if (!float.IsFinite(exposureRemap) || exposureRemap <= 0f)
            exposureRemap = 0.25f;

        return (direction, radiance, exposureRemap);
    }
}
