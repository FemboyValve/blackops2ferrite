using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>
/// Pure CPU texture descriptor prepared for indexed scene program capture.
/// Enables headless extraction, cubemap transposition, format validation, and deduplication
/// without requiring a live GPU <see cref="World"/>.
/// </summary>
internal sealed class PreparedTextureData
{
    public PreparedTextureData(
        string name,
        WorldProgramFormat format,
        WorldProgramTextureDimension dimension,
        WorldProgramMip[] mips)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(mips);
        if (mips.Length == 0)
            throw new ArgumentException($"Prepared texture '{name}' must contain at least one mip level.", nameof(mips));
        if (T6WorldCodeImages.IsSrgbFormat(format))
            throw new InvalidDataException(
                $"Prepared texture '{name}' uses sRGB format {format}; retail shaders perform manual Gamma2 decode and require linear *_UNORM formats only.");

        Name = name;
        Format = format;
        Dimension = dimension;
        Mips = mips;

        long total = 0;
        for (int i = 0; i < mips.Length; ++i)
            total += mips[i].Bytes.Length;
        TotalBytes = total;
    }

    public string Name { get; }
    public WorldProgramFormat Format { get; }
    public WorldProgramTextureDimension Dimension { get; }
    public IReadOnlyList<WorldProgramMip> Mips { get; }
    public long TotalBytes { get; }

    /// <summary>Uploads this prepared texture into <paramref name="world"/> as an immutable captured texture.</summary>
    public WorldCapturedTexture Capture(World world, bool releaseCpuMipsAfterUpload = true)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.CreateCapturedTexture(Format, Mips, Dimension, releaseCpuMipsAfterUpload);
    }
}

/// <summary>
/// Extracts, transposes, deduplicates, and captures retail world code images and material <c>GfxImage</c> assets
/// for the original-shader world renderer (task B5):
/// <list type="bullet">
/// <item>Lightmap secondaries (<c>t13</c>, <c>GfxWorldDraw.lightmaps[i].secondary</c>) plus fallback for <c>lightmapIndex == 31</c>.</item>
/// <item>Reflection probe cubemaps (<c>t15</c>, <c>GfxWorldDraw.reflectionProbes[i].reflectionImage</c>), transposed from face-major to mip-major.</item>
/// <item><c>$model_lighting</c> (<c>512x256x4</c> <c>Texture3D</c>, code sampler <c>3</c>, <c>2,097,152</c> bytes).</item>
/// <item>Default <c>1x1</c> builtin fallbacks: <c>$black</c>, <c>$white</c>, and <c>$identitynormalmap</c>.</item>
/// <item>Deduplicated generic material <c>GfxImage</c> cache shared across all materials.</item>
/// </list>
/// All formats are mapped strictly to linear <see cref="WorldProgramFormat"/> variants (never <c>*Srgb</c>),
/// because retail pixel shaders apply manual <c>Gamma2</c> decoding.
/// </summary>
internal sealed class T6WorldCodeImages : IDisposable
{
    public const int LightmapNoneIndex = 31;
    public const int ModelLightingWidth = 512;
    public const int ModelLightingHeight = 256;
    public const int ModelLightingDepth = 4;
    public const int ModelLightingRowPitch = ModelLightingWidth * 4;
    public const int ModelLightingTotalBytes = ModelLightingWidth * ModelLightingHeight * ModelLightingDepth * 4;
    public const int ModelLightingMaxHandles = (ModelLightingWidth / 4) * (ModelLightingHeight / 4); // 128 * 64 = 8192

    readonly Dictionary<uint, PreparedTextureData> preparedByHeader_ = new();
    readonly Dictionary<string, PreparedTextureData> preparedByName_ = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<PreparedTextureData, WorldCapturedTexture> capturedByPrepared_ = new(ReferenceEqualityComparer.Instance);
    readonly List<PreparedTextureData> lightmapSecondaries_ = [];
    readonly List<PreparedTextureData> reflectionProbes_ = [];
    readonly Dictionary<ushort, ushort> staticModelLightingHandles_ = new();
    readonly Dictionary<ushort, T6ShLightingInput> staticModelLightingSh_ = new();

    World? capturedWorld_;
    bool releaseCpuMipsAfterUpload_ = true;
    bool disposed_;

    public T6WorldCodeImages(PreparedTextureData? modelLighting = null)
    {
        BlackPrepared = CreateSolid1x1("$black", 0, 0, 0, 255);
        WhitePrepared = CreateSolid1x1("$white", 255, 255, 255, 255);
        IdentityNormalPrepared = CreateSolid1x1("$identitynormalmap", 128, 128, 255, 255);
        DefaultCubeFallbackPrepared = CreateSolid1x1Cube("$default_cube_black", 0, 0, 0, 255);
        ModelLightingPrepared = modelLighting ?? CreateNeutralModelLightingData();

        RegisterPreparedBuiltin(BlackPrepared);
        RegisterPreparedBuiltin(WhitePrepared);
        RegisterPreparedBuiltin(IdentityNormalPrepared);
        RegisterPreparedBuiltin(DefaultCubeFallbackPrepared);
        RegisterPreparedBuiltin(ModelLightingPrepared);
    }

    /// <summary>1x1 opaque black fallback (<c>0, 0, 0, 255</c>).</summary>
    public PreparedTextureData BlackPrepared { get; }
    /// <summary>1x1 opaque white fallback (<c>255, 255, 255, 255</c>), also used for <c>lightmapIndex == 31</c>.</summary>
    public PreparedTextureData WhitePrepared { get; }
    /// <summary>1x1 identity normal-map fallback (<c>128, 128, 255, 255</c>).</summary>
    public PreparedTextureData IdentityNormalPrepared { get; }
    /// <summary>1x1x6 black cube fallback when a map defines zero reflection probes.</summary>
    public PreparedTextureData DefaultCubeFallbackPrepared { get; }
    /// <summary>Fallback lightmap texture for <c>lightmapIndex == 31</c> or out-of-range indices.</summary>
    public PreparedTextureData LightmapFallbackPrepared => WhitePrepared;
    /// <summary><c>$model_lighting</c> <c>512x256x4</c> <c>Rgba8</c> <c>Texture3D</c> (<c>2,097,152</c> bytes).</summary>
    public PreparedTextureData ModelLightingPrepared { get; private set; }

    public IReadOnlyList<PreparedTextureData> LightmapSecondariesPrepared => lightmapSecondaries_;
    public IReadOnlyList<PreparedTextureData> ReflectionProbesPrepared => reflectionProbes_;

    /// <summary>Maps static-model lightgrid <c>colorsIndex</c> to 1-based <c>$model_lighting</c> handle (<c>1..8192</c>).</summary>
    public IReadOnlyDictionary<ushort, ushort> StaticModelLightingHandles => staticModelLightingHandles_;

    /// <summary>Number of unique prepared textures currently cached (including builtins and world code images).</summary>
    public int PreparedCount => preparedByName_.Count;

    /// <summary>Total deduplicated CPU bytes across all unique prepared textures.</summary>
    public long TotalPreparedBytes { get; private set; }

    /// <summary>Number of unique GPU <see cref="WorldCapturedTexture"/> objects currently captured.</summary>
    public int CapturedCount => capturedByPrepared_.Count;

    /// <summary>Total deduplicated texture bytes uploaded across all captured textures.</summary>
    public long TotalCapturedBytes { get; private set; }

    public bool IsCaptured => capturedWorld_ is not null;

    public WorldCapturedTexture Black => RequireCaptured(BlackPrepared);
    public WorldCapturedTexture White => RequireCaptured(WhitePrepared);
    public WorldCapturedTexture IdentityNormal => RequireCaptured(IdentityNormalPrepared);
    public WorldCapturedTexture LightmapFallback => RequireCaptured(LightmapFallbackPrepared);
    public WorldCapturedTexture ModelLighting => RequireCaptured(ModelLightingPrepared);

    /// <summary>
    /// Prepares all world code images from a loaded <c>GfxWorld</c>: lightmap secondaries (<c>t13</c>),
    /// reflection probe cubemaps (<c>t15</c>), and the <c>512x256x4</c> <c>$model_lighting</c> 3D volume.
    /// </summary>
    public static T6WorldCodeImages PrepareForWorld(
        XAssetDatabase database,
        uint gfxWorld,
        T6ImageSource? imageSource = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld header address must be non-zero.", nameof(gfxWorld));

        imageSource ??= database.PackRegistry as T6ImageSource;
        var modelLightingHandles = new Dictionary<ushort, ushort>();
        var modelLightingSh = new Dictionary<ushort, T6ShLightingInput>();
        var modelLighting = BuildModelLightingForWorld(database, gfxWorld, modelLightingHandles, modelLightingSh);
        var images = new T6WorldCodeImages(modelLighting);
        foreach (var (colorsIndex, handle) in modelLightingHandles)
            images.staticModelLightingHandles_[colorsIndex] = handle;
        foreach (var (colorsIndex, sh) in modelLightingSh)
            images.staticModelLightingSh_[colorsIndex] = sh;

        XMemory mem = database.Memory;
        uint draw = gfxWorld + L.GfxWorld.draw;

        // 1. Validate lightmap secondaries & reflection probes arrays and prewarm all world code images in parallel.
        int lightmapCount = mem.I32(draw + L.GfxWorldDraw.lightmapCount);
        uint lightmapsPtr = mem.U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.lightmaps);
        if (lightmapCount < 0 || lightmapCount > LightmapNoneIndex)
            throw new InvalidDataException($"GfxWorld has invalid lightmapCount {lightmapCount}.");
        if (lightmapCount > 0 && lightmapsPtr == 0)
            throw new InvalidDataException($"GfxWorld has lightmapCount={lightmapCount} but null lightmaps array.");

        int probeCount = mem.I32(draw + L.GfxWorldDraw.reflectionProbeCount);
        uint probesPtr = mem.U32(draw + L.GfxWorldDraw.field1_0x4);
        if (probeCount < 0)
            throw new InvalidDataException($"GfxWorld has invalid reflectionProbeCount {probeCount}.");
        if (probeCount > 0 && probesPtr == 0)
            throw new InvalidDataException($"GfxWorld has reflectionProbeCount={probeCount} but null reflectionProbes array.");

        var worldImageHeaders = new List<uint>(lightmapCount + probeCount);
        for (int i = 0; i < lightmapCount; ++i)
        {
            uint secondaryHeader = mem.U32(lightmapsPtr + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.secondary);
            if (secondaryHeader != 0)
                worldImageHeaders.Add(secondaryHeader);
        }
        for (int i = 0; i < probeCount; ++i)
        {
            uint probeImgHeader = mem.U32(probesPtr + (uint)i * L.GfxReflectionProbe.Size + L.GfxReflectionProbe.reflectionImage);
            if (probeImgHeader != 0)
                worldImageHeaders.Add(probeImgHeader);
        }
        if (worldImageHeaders.Count > 0)
            images.PrewarmImages(database, worldImageHeaders, imageSource);

        // 2. Lightmap secondaries (GfxWorldDraw.lightmaps[i].secondary -> t13)
        for (int i = 0; i < lightmapCount; ++i)
        {
            uint secondaryHeader = mem.U32(lightmapsPtr + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.secondary);
            if (secondaryHeader == 0)
            {
                images.lightmapSecondaries_.Add(images.LightmapFallbackPrepared);
                continue;
            }
            if (!images.TryPrepareImage(database, secondaryHeader, imageSource, out var prepared, out string? error) || prepared is null)
                throw new InvalidDataException($"Failed to prepare GfxWorld lightmap secondary [{i}]: {error}");
            if (prepared.Dimension != WorldProgramTextureDimension.Texture2D)
                throw new InvalidDataException($"GfxWorld lightmap secondary [{i}] '{prepared.Name}' is {prepared.Dimension}, expected Texture2D.");
            images.lightmapSecondaries_.Add(prepared);
        }

        // 3. Reflection probe cubemaps (GfxWorldDraw.reflectionProbes[i].reflectionImage -> t15)
        for (int i = 0; i < probeCount; ++i)
        {
            uint probeImgHeader = mem.U32(probesPtr + (uint)i * L.GfxReflectionProbe.Size + L.GfxReflectionProbe.reflectionImage);
            if (probeImgHeader == 0)
            {
                images.reflectionProbes_.Add(images.DefaultCubeFallbackPrepared);
                continue;
            }
            if (!images.TryPrepareImage(database, probeImgHeader, imageSource, out var prepared, out string? error) || prepared is null)
                throw new InvalidDataException($"Failed to prepare GfxWorld reflection probe [{i}]: {error}");
            if (prepared.Dimension != WorldProgramTextureDimension.Cube)
                throw new InvalidDataException($"GfxWorld reflection probe [{i}] '{prepared.Name}' is {prepared.Dimension}, expected Cube.");
            images.reflectionProbes_.Add(prepared);
        }

        return images;
    }

    /// <summary>
    /// Returns the 1-based <c>$model_lighting</c> handle for <paramref name="colorsIndex"/>,
    /// falling back to handle <c>1</c> (retail neutral block) when absent.
    /// </summary>
    public ushort GetStaticModelLightingHandle(ushort colorsIndex) =>
        staticModelLightingHandles_.TryGetValue(colorsIndex, out ushort handle) ? handle : (ushort)1;

    /// <summary>
    /// Returns the precomputed quantized model-lighting spherical harmonics (<c>cb3+0x40..0x6F</c>)
    /// for <paramref name="colorsIndex"/> when sampled during <see cref="PrepareForWorld"/>.
    /// </summary>
    public bool TryGetModelLightingSh(ushort colorsIndex, out T6ShLightingInput sh) =>
        staticModelLightingSh_.TryGetValue(colorsIndex, out sh);

    /// <summary>Returns the prepared lightmap secondary for <paramref name="lightmapIndex"/>, or the white fallback for 31 / out-of-range.</summary>
    public PreparedTextureData GetLightmapSecondaryPrepared(int lightmapIndex) =>
        lightmapIndex != LightmapNoneIndex && (uint)lightmapIndex < (uint)lightmapSecondaries_.Count
            ? lightmapSecondaries_[lightmapIndex]
            : LightmapFallbackPrepared;

    /// <summary>Returns the prepared reflection probe cubemap for <paramref name="probeIndex"/>, falling back to probe 0 or black cube.</summary>
    public PreparedTextureData GetReflectionProbePrepared(int probeIndex)
    {
        if ((uint)probeIndex < (uint)reflectionProbes_.Count)
            return reflectionProbes_[probeIndex];
        return reflectionProbes_.Count > 0 ? reflectionProbes_[0] : DefaultCubeFallbackPrepared;
    }

    /// <summary>Returns the captured lightmap secondary for <paramref name="lightmapIndex"/>, or the white fallback for 31 / out-of-range.</summary>
    public WorldCapturedTexture GetLightmapSecondary(int lightmapIndex) =>
        RequireCaptured(GetLightmapSecondaryPrepared(lightmapIndex));

    /// <summary>Returns the captured reflection probe cubemap for <paramref name="probeIndex"/>, falling back to probe 0 or black cube.</summary>
    public WorldCapturedTexture GetReflectionProbe(int probeIndex) =>
        RequireCaptured(GetReflectionProbePrepared(probeIndex));

    /// <summary>
    /// Uploads all currently prepared world code images and cached textures into <paramref name="world"/>.
    /// Subsequent <see cref="GetOrCaptureImage"/> calls will upload and deduplicate onto the same <see cref="World"/>.
    /// </summary>
    public void Capture(World world, bool releaseCpuMipsAfterUpload = true)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        ArgumentNullException.ThrowIfNull(world);
        if (capturedWorld_ is not null && !ReferenceEquals(capturedWorld_, world))
            throw new InvalidOperationException("T6WorldCodeImages is already captured on a different World instance.");

        capturedWorld_ = world;
        releaseCpuMipsAfterUpload_ = releaseCpuMipsAfterUpload;

        GetOrCapturePrepared(BlackPrepared);
        GetOrCapturePrepared(WhitePrepared);
        GetOrCapturePrepared(IdentityNormalPrepared);
        GetOrCapturePrepared(DefaultCubeFallbackPrepared);
        GetOrCapturePrepared(ModelLightingPrepared);

        for (int i = 0; i < lightmapSecondaries_.Count; ++i)
            GetOrCapturePrepared(lightmapSecondaries_[i]);
        for (int i = 0; i < reflectionProbes_.Count; ++i)
            GetOrCapturePrepared(reflectionProbes_[i]);
        foreach (var prepared in preparedByName_.Values)
            GetOrCapturePrepared(prepared);
    }

    readonly record struct PrewarmJob(
        uint ImageHeader,
        string BareName,
        bool IsCube,
        int Width,
        int Height,
        T6TextureLoad? FastfileLoad,
        T6ImageSource.PreparedCapture? StreamedCapture);

    /// <summary>
    /// Pre-decodes a batch of <c>GfxImage</c> headers in parallel on worker threads while keeping all
    /// <see cref="XAssetDatabase"/> lookups and <see cref="T6ImageSource.PrepareCapture"/> pin acquisitions
    /// strictly on the caller thread, capping IPAK concurrency to preserve streaming headroom, and merging
    /// results into the cache in deterministic input order.
    /// </summary>
    public void PrewarmImages(
        XAssetDatabase database,
        IEnumerable<uint> imageHeaders,
        T6ImageSource? imageSource = null)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(imageHeaders);

        imageSource ??= database.PackRegistry as T6ImageSource;
        XMemory mem = database.Memory;

        var seenHeaders = new HashSet<uint>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jobs = new List<PrewarmJob>();
        var aliasHeaders = new List<(uint Header, string BareName)>();

        try
        {
            foreach (uint imageHeader in imageHeaders)
            {
                if (imageHeader == 0 || preparedByHeader_.ContainsKey(imageHeader) || !seenHeaders.Add(imageHeader))
                    continue;

                uint namePtr = mem.U32(imageHeader + L.GfxImage.name);
                string rawName = namePtr != 0 ? mem.CString(namePtr) : string.Empty;
                string bareName = CanonicalImageName(rawName, imageHeader);

                if (preparedByName_.TryGetValue(bareName, out PreparedTextureData? existing))
                {
                    preparedByHeader_[imageHeader] = existing;
                    continue;
                }

                if (!seenNames.Add(bareName))
                {
                    aliasHeaders.Add((imageHeader, bareName));
                    continue;
                }

                byte mapType = mem.U8(imageHeader + L.GfxImage.mapType);
                if (mapType is not (3 or 5))
                    continue;

                bool isCube = mapType == 5;
                int width = mem.U16(imageHeader + L.GfxImage.width);
                int height = mem.U16(imageHeader + L.GfxImage.height);
                T6TextureLoad? load = database.TextureLoad(imageHeader);

                if (load is { Data.Length: > 0 })
                {
                    jobs.Add(new PrewarmJob(imageHeader, bareName, isCube, width, height, load, StreamedCapture: null));
                }
                else if (imageSource is not null)
                {
                    T6ImageSource.PreparedCapture? capture = null;
                    try
                    {
                        capture = imageSource.PrepareCapture(database, bareName, isCube);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException)
                    {
                        continue;
                    }
                    jobs.Add(new PrewarmJob(imageHeader, bareName, isCube, width, height, FastfileLoad: null, StreamedCapture: capture));
                }
            }

            if (jobs.Count == 0)
                return;

            var results = new PreparedTextureData?[jobs.Count];
            if (jobs.Count == 1)
            {
                results[0] = DecodePrewarmJob(jobs[0]);
            }
            else
            {
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, T6IPak.MaximumConcurrentReads / 2)),
                };
                Parallel.For(0, jobs.Count, options, i =>
                {
                    results[i] = DecodePrewarmJob(jobs[i]);
                });
            }

            for (int i = 0; i < jobs.Count; ++i)
            {
                PreparedTextureData? created = results[i];
                if (created is null)
                    continue;
                PrewarmJob job = jobs[i];
                if (preparedByName_.TryAdd(job.BareName, created))
                    TotalPreparedBytes += created.TotalBytes;
                preparedByHeader_[job.ImageHeader] = preparedByName_[job.BareName];
            }

            for (int i = 0; i < aliasHeaders.Count; ++i)
            {
                var (header, bareName) = aliasHeaders[i];
                if (preparedByName_.TryGetValue(bareName, out PreparedTextureData? prepared))
                    preparedByHeader_[header] = prepared;
            }
        }
        finally
        {
            for (int i = 0; i < jobs.Count; ++i)
                jobs[i].StreamedCapture?.Dispose();
        }
    }

    static PreparedTextureData? DecodePrewarmJob(in PrewarmJob job)
    {
        try
        {
            if (job.FastfileLoad is { Data.Length: > 0 } load)
                return PrepareFromFastfile(job.BareName, job.IsCube, job.Width, job.Height, load);

            if (job.StreamedCapture is { } capture)
            {
                // If PrepareCapture unexpectedly resolved fastfile bytes for an alias header, defer to TryPrepareImage.
                if (!capture.FastfileData.IsEmpty)
                    return null;

                byte[]? file = null;
                if (capture.Pack is not null)
                {
                    var packed = new byte[capture.IwiBytes];
                    if (capture.Pack.TryReadImageData(capture.Offset, packed, capture.CompressedSize))
                        file = packed;
                }
                if (file is null)
                {
                    if (capture.LoosePath is null || !File.Exists(capture.LoosePath))
                        return null;
                    file = File.ReadAllBytes(capture.LoosePath);
                }

                T6AuthoredImage authored = T6AuthoredImage.FromIwi(capture.BareName, file, capture.Cube);
                return PrepareFromAuthored(job.BareName, authored);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or IOException or T6IPakReadPressureException)
        {
            // Leave slot null so TryPrepareImage produces the exact on-demand refusal/fallback behavior.
        }
        return null;
    }

    /// <summary>
    /// Extracts and caches a <c>GfxImage</c> by header address (deduplicated by both header pointer and canonical bare name).
    /// Supports fastfile-embedded and IPAK/loose-IWI 2D and Cube images using strictly linear <see cref="WorldProgramFormat"/>.
    /// </summary>
    public bool TryPrepareImage(
        XAssetDatabase database,
        uint imageHeader,
        T6ImageSource? imageSource,
        out PreparedTextureData? prepared,
        out string? error)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        ArgumentNullException.ThrowIfNull(database);
        prepared = null;
        error = null;

        if (imageHeader == 0)
        {
            error = "Null GfxImage header.";
            return false;
        }
        if (preparedByHeader_.TryGetValue(imageHeader, out var byHeader))
        {
            prepared = byHeader;
            return true;
        }

        XMemory mem = database.Memory;
        uint namePtr = mem.U32(imageHeader + L.GfxImage.name);
        string rawName = namePtr != 0 ? mem.CString(namePtr) : string.Empty;
        string bareName = CanonicalImageName(rawName, imageHeader);

        if (preparedByName_.TryGetValue(bareName, out var byName))
        {
            preparedByHeader_[imageHeader] = byName;
            prepared = byName;
            return true;
        }

        byte mapType = mem.U8(imageHeader + L.GfxImage.mapType);
        if (mapType is not (3 or 5))
        {
            error = $"Image '{bareName}' has unsupported mapType {mapType} (expected 3=2D or 5=Cube).";
            return false;
        }
        bool isCube = mapType == 5;

        int width = mem.U16(imageHeader + L.GfxImage.width);
        int height = mem.U16(imageHeader + L.GfxImage.height);
        T6TextureLoad? load = database.TextureLoad(imageHeader);

        try
        {
            PreparedTextureData created;
            if (load is { Data.Length: > 0 })
            {
                created = PrepareFromFastfile(bareName, isCube, width, height, load);
            }
            else
            {
                imageSource ??= database.PackRegistry as T6ImageSource;
                if (imageSource is null)
                {
                    error = $"Streamed image '{bareName}' requires a T6ImageSource.";
                    return false;
                }
                T6AuthoredImage? authored = imageSource.LoadAuthored(database, bareName, isCube);
                if (authored is null)
                {
                    error = $"Streamed image '{bareName}' has no source pixels (Image_AssignDefaultTexture).";
                    return false;
                }
                created = PrepareFromAuthored(bareName, authored);
            }

            preparedByName_[bareName] = created;
            preparedByHeader_[imageHeader] = created;
            TotalPreparedBytes += created.TotalBytes;
            prepared = created;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Prepares (if not already cached) and captures (if not already uploaded) a material <c>GfxImage</c>
    /// onto the bound <see cref="World"/>, returning a deduplicated <see cref="WorldCapturedTexture"/>.
    /// </summary>
    public bool GetOrCaptureImage(
        XAssetDatabase database,
        uint imageHeader,
        T6ImageSource? imageSource,
        out WorldCapturedTexture? texture,
        out string? error)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        if (capturedWorld_ is null)
            throw new InvalidOperationException("Capture(World) must be called before GetOrCaptureImage.");

        texture = null;
        if (!TryPrepareImage(database, imageHeader, imageSource, out var prepared, out error) || prepared is null)
            return false;

        texture = GetOrCapturePrepared(prepared);
        return true;
    }

    /// <summary>Uploads or returns the cached <see cref="WorldCapturedTexture"/> for <paramref name="prepared"/>.</summary>
    public WorldCapturedTexture GetOrCapturePrepared(PreparedTextureData prepared)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        ArgumentNullException.ThrowIfNull(prepared);
        if (capturedWorld_ is null)
            throw new InvalidOperationException("Capture(World) must be called before capturing textures.");

        if (capturedByPrepared_.TryGetValue(prepared, out var existing))
            return existing;

        WorldCapturedTexture captured = prepared.Capture(capturedWorld_, releaseCpuMipsAfterUpload_);
        try
        {
            capturedByPrepared_.Add(prepared, captured);
            TotalCapturedBytes += prepared.TotalBytes;
        }
        catch
        {
            captured.Dispose();
            throw;
        }
        return captured;
    }

    // =========================================================================
    // Retail DXGI Format Mapping (Strictly Linear *_UNORM, NEVER *Srgb)
    // =========================================================================

    /// <summary>Returns true if <paramref name="format"/> is an sRGB variant (forbidden for retail BO2 shaders).</summary>
    public static bool IsSrgbFormat(WorldProgramFormat format) => format is
        WorldProgramFormat.Rgba8Srgb or
        WorldProgramFormat.Bc1Srgb or
        WorldProgramFormat.Bc2Srgb or
        WorldProgramFormat.Bc3Srgb;

    /// <summary>
    /// Maps a retail DXGI format code to its strictly linear <see cref="WorldProgramFormat"/>.
    /// Never returns any <c>*Srgb</c> variant because retail BO2 pixel shaders perform manual <c>Gamma2</c> decoding.
    /// <c>87</c> (<c>B8G8R8A8_UNORM</c>) and <c>91</c> (<c>B8G8R8A8_UNORM_SRGB</c>) map to <see cref="WorldProgramFormat.Rgba8"/>
    /// with BGRA-to-RGBA channel swizzling (<see cref="RequiresBgraToRgbaSwizzle"/>).
    /// </summary>
    public static bool TryMapRetailDxgiToLinearFormat(int dxgiFormat, out WorldProgramFormat format)
    {
        switch (dxgiFormat)
        {
            case 71: // DXGI_FORMAT_BC1_UNORM
            case 72: // DXGI_FORMAT_BC1_UNORM_SRGB -> linear Bc1
                format = WorldProgramFormat.Bc1;
                return true;
            case 74: // DXGI_FORMAT_BC2_UNORM
            case 75: // DXGI_FORMAT_BC2_UNORM_SRGB -> linear Bc2
                format = WorldProgramFormat.Bc2;
                return true;
            case 77: // DXGI_FORMAT_BC3_UNORM
            case 78: // DXGI_FORMAT_BC3_UNORM_SRGB -> linear Bc3
                format = WorldProgramFormat.Bc3;
                return true;
            case 83: // DXGI_FORMAT_BC5_UNORM
                format = WorldProgramFormat.Bc5;
                return true;
            case 28: // DXGI_FORMAT_R8G8B8A8_UNORM
            case 29: // DXGI_FORMAT_R8G8B8A8_UNORM_SRGB -> linear Rgba8
            case 87: // DXGI_FORMAT_B8G8R8A8_UNORM -> swizzled to linear Rgba8
            case 91: // DXGI_FORMAT_B8G8R8A8_UNORM_SRGB -> swizzled to linear Rgba8
                format = WorldProgramFormat.Rgba8;
                return true;
            default:
                format = default;
                return false;
        }
    }

    /// <summary>True when pixel bytes must be swizzled from BGRA8 to RGBA8 before upload.</summary>
    public static bool RequiresBgraToRgbaSwizzle(int dxgiFormat) => dxgiFormat is 87 or 91;

    /// <summary>In-place BGRA8 -> RGBA8 channel swizzle.</summary>
    public static void SwizzleBgraToRgba(Span<byte> pixels)
    {
        if ((pixels.Length & 3) != 0)
            throw new InvalidDataException($"BGRA8 pixel buffer length {pixels.Length} is not a multiple of 4.");
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
    }

    /// <summary>Tightly packed row pitch in bytes for a linear captured texture format.</summary>
    public static int RowPitchForFormat(WorldProgramFormat format, int width)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        return format switch
        {
            WorldProgramFormat.Rgba8 => checked(width * 4),
            WorldProgramFormat.Bc1 => checked(((width + 3) >> 2) * 8),
            WorldProgramFormat.Bc2 or WorldProgramFormat.Bc3 or WorldProgramFormat.Bc5 => checked(((width + 3) >> 2) * 16),
            _ => throw new NotSupportedException($"Unsupported linear texture format {format}."),
        };
    }

    /// <summary>Tightly packed 2D slice byte count for a linear captured texture format.</summary>
    public static int SliceBytesForFormat(WorldProgramFormat format, int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));
        return format switch
        {
            WorldProgramFormat.Rgba8 => checked(width * height * 4),
            WorldProgramFormat.Bc1 => checked(((width + 3) >> 2) * ((height + 3) >> 2) * 8),
            WorldProgramFormat.Bc2 or WorldProgramFormat.Bc3 or WorldProgramFormat.Bc5 =>
                checked(((width + 3) >> 2) * ((height + 3) >> 2) * 16),
            _ => throw new NotSupportedException($"Unsupported linear texture format {format}."),
        };
    }

    // =========================================================================
    // Cubemap Face-Major -> Mip-Major Transposition
    // =========================================================================

    /// <summary>
    /// Transposes a retail fastfile face-major cubemap
    /// (<c>[face 0: mip 0..N-1][face 1: mip 0..N-1]...[face 5: mip 0..N-1]</c>)
    /// into mip-major <see cref="WorldProgramMip.Cube"/> records where each mip level holds all 6 faces
    /// contiguously (<c>[face 0 mip L][face 1 mip L]...[face 5 mip L]</c>, <c>Depth = 6</c>).
    /// Handles both block-compressed (<c>Bc1</c> 8 B/block, <c>Bc2</c>/<c>Bc3</c>/<c>Bc5</c> 16 B/block)
    /// and uncompressed (<c>Rgba8</c> 4 B/pixel) formats.
    /// </summary>
    public static WorldProgramMip[] TransposeCubeFaceMajorToMipMajor(
        WorldProgramFormat format,
        int size,
        int mipCount,
        ReadOnlySpan<byte> faceMajorBytes,
        bool swizzleBgraToRgba = false)
    {
        if (size <= 0)
            throw new ArgumentOutOfRangeException(nameof(size), "Cubemap face size must be positive.");
        if (mipCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(mipCount), "Cubemap mipCount must be positive.");
        if (IsSrgbFormat(format))
            throw new InvalidDataException($"Cubemap transposition requires a linear format, got {format}.");
        if (swizzleBgraToRgba && format != WorldProgramFormat.Rgba8)
            throw new InvalidDataException($"BGRA->RGBA swizzle is only valid for Rgba8, got {format}.");

        var levelSizes = new int[mipCount];
        var levelRowPitches = new int[mipCount];
        var levelFaceBytes = new int[mipCount];
        var levelOffsetsInFace = new int[mipCount];

        int faceStride = 0;
        for (int level = 0; level < mipCount; ++level)
        {
            int mipSize = Math.Max(1, size >> level);
            levelSizes[level] = mipSize;
            levelRowPitches[level] = RowPitchForFormat(format, mipSize);
            int sliceBytes = SliceBytesForFormat(format, mipSize, mipSize);
            levelFaceBytes[level] = sliceBytes;
            levelOffsetsInFace[level] = faceStride;
            faceStride = checked(faceStride + sliceBytes);
        }

        int expectedTotalBytes = checked(faceStride * 6);
        if (faceMajorBytes.Length != expectedTotalBytes)
        {
            throw new InvalidDataException(
                $"Face-major {format} cubemap ({size}x{size}, {mipCount} mips) expected {expectedTotalBytes} bytes, got {faceMajorBytes.Length}.");
        }

        var mips = new WorldProgramMip[mipCount];
        for (int level = 0; level < mipCount; ++level)
        {
            int sliceBytes = levelFaceBytes[level];
            byte[] levelBytes = new byte[checked(sliceBytes * 6)];
            int offsetInFace = levelOffsetsInFace[level];
            for (int face = 0; face < 6; ++face)
            {
                int srcOffset = checked(face * faceStride + offsetInFace);
                int dstOffset = checked(face * sliceBytes);
                faceMajorBytes.Slice(srcOffset, sliceBytes).CopyTo(levelBytes.AsSpan(dstOffset, sliceBytes));
            }
            if (swizzleBgraToRgba)
                SwizzleBgraToRgba(levelBytes);
            mips[level] = WorldProgramMip.Cube(levelSizes[level], levelRowPitches[level], levelBytes);
        }

        return mips;
    }

    // =========================================================================
    // $model_lighting 512x256x4 Texture3D Builder & Patch Writer
    // =========================================================================

    /// <summary>
    /// Creates a retail-sized <c>512x256x4</c> <c>Rgba8</c> <c>Texture3D</c> (<c>2,097,152</c> bytes)
    /// initialized to the neutral retail fallback (opaque alpha <c>255</c> on outer patch texels, zero radiance).
    /// </summary>
    public static PreparedTextureData CreateNeutralModelLightingData()
    {
        byte[] volume = new byte[ModelLightingTotalBytes];
        WriteNeutralFallbackBlock(volume, lightingHandle: 1);
        var mip = WorldProgramMip.Volume(
            ModelLightingWidth,
            ModelLightingHeight,
            ModelLightingDepth,
            ModelLightingRowPitch,
            volume);
        return new PreparedTextureData("$model_lighting", WorldProgramFormat.Rgba8, WorldProgramTextureDimension.Texture3D, [mip]);
    }

    /// <summary>
    /// Writes one <c>4x4x4</c> (64-texel) encoded model-lighting patch into a <c>512x256x4</c> RGBA8 volume
    /// at the 1-based <paramref name="lightingHandle"/> matching <see cref="T6CodeConstants.EncodeStaticModelLightingCoordsAndVis"/>.
    /// </summary>
    public static void WriteModelLightingPatch(Span<byte> volumeBytes, ushort lightingHandle, ReadOnlySpan<uint> encoded64Texels)
    {
        if (volumeBytes.Length != ModelLightingTotalBytes)
            throw new InvalidDataException($"$model_lighting volume must be {ModelLightingTotalBytes} bytes, got {volumeBytes.Length}.");
        if (lightingHandle == 0 || lightingHandle > ModelLightingMaxHandles)
            throw new ArgumentOutOfRangeException(nameof(lightingHandle), $"lightingHandle must be in 1..{ModelLightingMaxHandles}, got {lightingHandle}.");
        if (encoded64Texels.Length != 64)
            throw new ArgumentException($"Model lighting patch must have 64 texels, got {encoded64Texels.Length}.", nameof(encoded64Texels));

        int hMinus1 = lightingHandle - 1;
        int bx = (hMinus1 & 0x7f) * 4;
        int by = (hMinus1 >> 7) * 4;

        for (int k = 0; k < 4; ++k)
        {
            int sliceBase = k * ModelLightingHeight;
            for (int j = 0; j < 4; ++j)
            {
                int rowBase = (sliceBase + by + j) * ModelLightingWidth + bx;
                int srcRow = k * 16 + j * 4;
                for (int i = 0; i < 4; ++i)
                {
                    int byteOffset = (rowBase + i) * 4;
                    BinaryPrimitives.WriteUInt32LittleEndian(volumeBytes.Slice(byteOffset, 4), encoded64Texels[srcRow + i]);
                }
            }
        }
    }

    static void WriteNeutralFallbackBlock(Span<byte> volumeBytes, ushort lightingHandle)
    {
        Span<uint> block = stackalloc uint[64];
        for (int k = 0; k < 4; ++k)
        for (int j = 0; j < 4; ++j)
        for (int i = 0; i < 4; ++i)
        {
            int idx = k * 16 + j * 4 + i;
            // R_SetBlackLightGridColors: outer 56 texels have alpha=255, inner 8 are 0.
            block[idx] = (i is 1 or 2 && j is 1 or 2 && k is 1 or 2) ? 0u : 0xff000000u;
        }
        WriteModelLightingPatch(volumeBytes, lightingHandle, block);
    }

    static PreparedTextureData BuildModelLightingForWorld(
        XAssetDatabase database,
        uint gfxWorld,
        Dictionary<ushort, ushort> handlesByColorsIndex,
        Dictionary<ushort, T6ShLightingInput> shByColorsIndex)
    {
        byte[] volume = new byte[ModelLightingTotalBytes];
        // Handle 1 is always reserved as the retail neutral fallback block.
        WriteNeutralFallbackBlock(volume, lightingHandle: 1);

        XMemory mem = database.Memory;
        uint grid = gfxWorld + L.GfxWorld.lightGrid;
        uint coeffCount = mem.U32(grid + L.GfxLightGrid.coeffCount);
        uint colorCount = mem.U32(grid + L.GfxLightGrid.colorCount);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint smodelCount = mem.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = mem.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);

        if ((coeffCount != 0 || colorCount != 0) && smodelCount != 0 && smodelDrawInsts != 0)
        {
            uint maxBlocks = coeffCount != 0 ? coeffCount : colorCount;
            ushort nextHandle = 2;
            var jobs = new List<(ushort ColorsIndex, uint Inst, ushort Handle)>();

            for (uint i = 0; i < smodelCount && nextHandle <= ModelLightingMaxHandles; ++i)
            {
                uint inst = smodelDrawInsts + i * L.GfxStaticModelDrawInst.Size;
                ushort colorsIndex = mem.U16(inst + L.GfxStaticModelDrawInst.colorsIndex);
                if (colorsIndex >= maxBlocks || handlesByColorsIndex.ContainsKey(colorsIndex))
                    continue;

                ushort handle = nextHandle++;
                handlesByColorsIndex[colorsIndex] = handle;
                jobs.Add((colorsIndex, inst, handle));
            }

            if (jobs.Count > 0)
            {
                var shResults = new T6ShLightingInput[jobs.Count];
                if (jobs.Count == 1)
                {
                    var localGrid = new T6LightGrid(mem, gfxWorld);
                    var job = jobs[0];
                    localGrid.SampleStaticModel(job.Inst);
                    WriteModelLightingPatch(volume, job.Handle, localGrid.Texels);
                    ReadOnlySpan<Vector4> harmonics = localGrid.SphericalHarmonics;
                    shResults[0] = new T6ShLightingInput(harmonics[0], harmonics[1], harmonics[2]);
                }
                else
                {
                    Parallel.For(
                        0,
                        jobs.Count,
                        () => new T6LightGrid(mem, gfxWorld),
                        (idx, _, localGrid) =>
                        {
                            var job = jobs[idx];
                            localGrid.SampleStaticModel(job.Inst);
                            WriteModelLightingPatch(volume, job.Handle, localGrid.Texels);
                            ReadOnlySpan<Vector4> harmonics = localGrid.SphericalHarmonics;
                            shResults[idx] = new T6ShLightingInput(harmonics[0], harmonics[1], harmonics[2]);
                            return localGrid;
                        },
                        static _ => { });
                }

                for (int idx = 0; idx < jobs.Count; ++idx)
                    shByColorsIndex[jobs[idx].ColorsIndex] = shResults[idx];
            }
        }

        var mip = WorldProgramMip.Volume(
            ModelLightingWidth,
            ModelLightingHeight,
            ModelLightingDepth,
            ModelLightingRowPitch,
            volume);
        return new PreparedTextureData("$model_lighting", WorldProgramFormat.Rgba8, WorldProgramTextureDimension.Texture3D, [mip]);
    }

    // =========================================================================
    // Internal Preparation & Builtin Helpers
    // =========================================================================

    static PreparedTextureData CreateSolid1x1(string name, byte r, byte g, byte b, byte a)
    {
        byte[] pixels = [r, g, b, a];
        return new PreparedTextureData(
            name,
            WorldProgramFormat.Rgba8,
            WorldProgramTextureDimension.Texture2D,
            [new WorldProgramMip(1, 1, 4, pixels)]);
    }

    static PreparedTextureData CreateSolid1x1Cube(string name, byte r, byte g, byte b, byte a)
    {
        byte[] faces = new byte[6 * 4];
        for (int face = 0; face < 6; ++face)
        {
            faces[face * 4 + 0] = r;
            faces[face * 4 + 1] = g;
            faces[face * 4 + 2] = b;
            faces[face * 4 + 3] = a;
        }
        return new PreparedTextureData(
            name,
            WorldProgramFormat.Rgba8,
            WorldProgramTextureDimension.Cube,
            [WorldProgramMip.Cube(1, 4, faces)]);
    }

    void RegisterPreparedBuiltin(PreparedTextureData data)
    {
        if (preparedByName_.TryAdd(data.Name, data))
            TotalPreparedBytes += data.TotalBytes;
    }

    static string CanonicalImageName(string rawName, uint imageHeader)
    {
        if (string.IsNullOrEmpty(rawName))
            return $"$unnamed_0x{imageHeader:X8}";
        return rawName[0] == ',' ? rawName[1..] : rawName;
    }

    static PreparedTextureData PrepareFromFastfile(
        string name,
        bool isCube,
        int width,
        int height,
        T6TextureLoad load)
    {
        if (width <= 0 || height <= 0 || (isCube && width != height))
            throw new InvalidDataException($"Fastfile image '{name}' has invalid dimensions {width}x{height} (cube={isCube}).");
        if (!TryMapRetailDxgiToLinearFormat(load.Format, out var format))
            throw new NotSupportedException($"Fastfile image '{name}' uses unsupported DXGI format {load.Format}.");

        bool swizzle = RequiresBgraToRgbaSwizzle(load.Format);
        int descriptors = T6AuthoredImage.DescriptorLevels(load.Flags, width, height);
        int created = load.LevelCount == 0 ? T6AuthoredImage.FullChain(width, height) : load.LevelCount;
        if (created <= 0 || created > descriptors)
            throw new InvalidDataException($"Fastfile image '{name}' creates {created} mips from {descriptors} descriptors.");

        if (isCube)
        {
            if (created != descriptors)
                throw new NotSupportedException($"Fastfile cube '{name}' creates {created} mips from {descriptors}-level face-major walk.");
            WorldProgramMip[] cubeMips = TransposeCubeFaceMajorToMipMajor(format, width, created, load.Data, swizzle);
            return new PreparedTextureData(name, format, WorldProgramTextureDimension.Cube, cubeMips);
        }

        var mips = new WorldProgramMip[created];
        int offset = 0;
        for (int level = 0; level < descriptors; ++level)
        {
            int w = Math.Max(1, width >> level);
            int h = Math.Max(1, height >> level);
            int bytes = SliceBytesForFormat(format, w, h);
            if (offset > load.Data.Length - bytes)
                throw new InvalidDataException($"Fastfile 2D image '{name}' mip {level} ({w}x{h}) is truncated.");
            if (level < created)
            {
                byte[] mipBytes = load.Data.AsSpan(offset, bytes).ToArray();
                if (swizzle)
                    SwizzleBgraToRgba(mipBytes);
                mips[level] = new WorldProgramMip(w, h, RowPitchForFormat(format, w), mipBytes);
            }
            offset += bytes;
        }
        if (offset != load.Data.Length)
            throw new InvalidDataException($"Fastfile 2D image '{name}' has {load.Data.Length} bytes; descriptor walk covered {offset}.");

        return new PreparedTextureData(name, format, WorldProgramTextureDimension.Texture2D, mips);
    }

    static PreparedTextureData PrepareFromAuthored(string name, T6AuthoredImage authored)
    {
        if (!TryMapRetailDxgiToLinearFormat(authored.Dxgi, out var format))
            throw new NotSupportedException($"Authored image '{name}' uses unsupported DXGI format {authored.Dxgi}.");

        bool swizzle = RequiresBgraToRgbaSwizzle(authored.Dxgi);
        var mips = new WorldProgramMip[authored.Levels];

        if (authored.Cube)
        {
            for (int level = 0; level < authored.Levels; ++level)
            {
                int mipSize = authored.LevelWidth(level);
                int rowPitch = RowPitchForFormat(format, mipSize);
                int faceBytes = SliceBytesForFormat(format, mipSize, mipSize);
                byte[] levelBytes = new byte[checked(faceBytes * 6)];
                for (int face = 0; face < 6; ++face)
                {
                    ReadOnlySpan<byte> sub = authored.Subresource(level, face).Span;
                    if (sub.Length != faceBytes)
                        throw new InvalidDataException($"Cube '{name}' mip {level} face {face} expected {faceBytes} bytes, got {sub.Length}.");
                    sub.CopyTo(levelBytes.AsSpan(face * faceBytes, faceBytes));
                }
                if (swizzle)
                    SwizzleBgraToRgba(levelBytes);
                mips[level] = WorldProgramMip.Cube(mipSize, rowPitch, levelBytes);
            }
            return new PreparedTextureData(name, format, WorldProgramTextureDimension.Cube, mips);
        }

        for (int level = 0; level < authored.Levels; ++level)
        {
            int w = authored.LevelWidth(level);
            int h = authored.LevelHeight(level);
            int rowPitch = RowPitchForFormat(format, w);
            int sliceBytes = SliceBytesForFormat(format, w, h);
            ReadOnlySpan<byte> sub = authored.Subresource(level, 0).Span;
            if (sub.Length != sliceBytes)
                throw new InvalidDataException($"2D image '{name}' mip {level} ({w}x{h}) expected {sliceBytes} bytes, got {sub.Length}.");
            byte[] mipBytes = sub.ToArray();
            if (swizzle)
                SwizzleBgraToRgba(mipBytes);
            mips[level] = new WorldProgramMip(w, h, rowPitch, mipBytes);
        }
        return new PreparedTextureData(name, format, WorldProgramTextureDimension.Texture2D, mips);
    }

    WorldCapturedTexture RequireCaptured(PreparedTextureData data)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        if (!capturedByPrepared_.TryGetValue(data, out var captured))
            throw new InvalidOperationException($"Texture '{data.Name}' has not been captured yet; call Capture(World) first.");
        return captured;
    }

    public void Dispose()
    {
        if (disposed_)
            return;

        // Retryable disposal: remove each handle only after Dispose succeeds.
        foreach (var key in capturedByPrepared_.Keys.ToArray())
        {
            capturedByPrepared_[key].Dispose();
            capturedByPrepared_.Remove(key);
        }
        preparedByHeader_.Clear();
        preparedByName_.Clear();
        lightmapSecondaries_.Clear();
        reflectionProbes_.Clear();
        staticModelLightingHandles_.Clear();
        staticModelLightingSh_.Clear();
        TotalPreparedBytes = 0;
        TotalCapturedBytes = 0;
        capturedWorld_ = null;
        disposed_ = true;
    }
}
