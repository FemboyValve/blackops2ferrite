using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>
/// Decoded retail T6 pipeline state (<c>GfxStateBits.loadBits[0..1]</c>) mapped to Ferrite's
/// backend-neutral forward-Z <see cref="WorldIndexedProgramDescription"/> fields (DX12, Vulkan, Metal).
/// </summary>
internal readonly record struct WorldProgramState(
    bool BlendEnable,
    WorldProgramBlendFactor SourceColor,
    WorldProgramBlendFactor DestinationColor,
    WorldProgramBlendFactor SourceAlpha,
    WorldProgramBlendFactor DestinationAlpha,
    WorldProgramBlendOperation ColorOperation,
    WorldProgramBlendOperation AlphaOperation,
    int ColorWriteMask,
    bool DepthEnabled,
    bool DepthWrite,
    WorldProgramCompare DepthCompare,
    WorldProgramCull Cull,
    bool DepthClip,
    WorldProgramDepthEncoding DepthEncoding,
    int DepthBias,
    float SlopeScaledDepthBias,
    float DepthBiasClamp,
    int PassOrder);

/// <summary>
/// Value-equatable PSO deduplication key for <see cref="T6MaterialPrograms"/>.
/// Material-specific textures and per-surface <c>t13</c>/<c>t15</c> bindings are supplied via per-draw
/// <see cref="WorldProgramTextureOverride"/>s so PSO count stays bounded (<c>&lt;= 240</c> on <c>mp_raid</c>,
/// <c>&lt;= 250</c> on <c>zm_prison</c>).
/// </summary>
internal readonly record struct T6ProgramPsoKey(
    uint VertexShaderPtr,
    uint PixelShaderPtr,
    string VertexLayoutKey,
    WorldProgramState State,
    string SamplerKey,
    WorldIndexedComposition Composition,
    string DefaultMaterialTexturesKey);

/// <summary>CPU-side per-draw texture override resolved to a GPU <see cref="WorldProgramTextureOverride"/> on publish.</summary>
internal readonly record struct PreparedTextureOverride(
    int Binding,
    int ShaderRegister,
    PreparedTextureData Texture);

/// <summary>Per-view <see cref="WorldViewPhase.AfterOpaque"/> texture consumed by a T6 world pass.</summary>
internal enum T6WorldViewTextureKind
{
    FloatZ,
    ResolvedScene,
}

/// <summary>Binding index and register of a per-view <see cref="WorldProgramTextureBinding.ViewInput"/> slot on a <see cref="PreparedPassProgram"/>.</summary>
internal readonly record struct PreparedViewTextureSlot(
    int BindingIndex,
    int ShaderRegister,
    T6WorldViewTextureKind Kind);

/// <summary>CPU-side default texture slot declared on a deduplicated <see cref="PreparedPassProgram"/>.</summary>
internal readonly record struct PreparedTextureSlot(
    WorldProgramStage Stage,
    int ShaderRegister,
    PreparedTextureData? DefaultTexture,
    T6WorldViewTextureKind? ViewTextureKind = null);

/// <summary>
/// Pure CPU descriptor for one deduplicated retail shader PSO (<see cref="T6ProgramPsoKey"/>),
/// inspectable headlessly and publishable to any <see cref="World"/> via <see cref="T6MaterialPrograms.GetOrCreateProgram"/>.
/// </summary>
internal sealed class PreparedPassProgram
{
    public required T6ProgramPsoKey PsoKey { get; init; }
    public required string DebugName { get; init; }
    public required ReadOnlyMemory<byte> VertexBytecode { get; init; }
    public required ReadOnlyMemory<byte> PixelBytecode { get; init; }
    public required T6VertexLayout VertexLayout { get; init; }
    public required WorldProgramState State { get; init; }
    public required WorldIndexedComposition Composition { get; init; }
    public required WorldProgramConstantLayout[] ConstantLayout { get; init; }
    public required PreparedTextureSlot[] DefaultTextures { get; init; }
    public PreparedViewTextureSlot[] ViewTextures { get; init; } = [];
    public required WorldProgramSamplerBinding[] Samplers { get; init; }
    public int LightmapBindingIndex { get; init; } = -1;
    public int ReflectionProbeBindingIndex { get; init; } = -1;
    public bool UsesFloatZ => Array.Exists(ViewTextures, static v => v.Kind == T6WorldViewTextureKind.FloatZ);
    public bool UsesResolvedScene => Array.Exists(ViewTextures, static v => v.Kind == T6WorldViewTextureKind.ResolvedScene);
}

/// <summary>
/// Pure CPU descriptor for one prepared draw (BSP batch pass or static-model section pass).
/// </summary>
internal sealed class PreparedPassDraw
{
    public required PreparedPassProgram Program { get; init; }
    public WorldGeometryBufferData? Geometry { get; init; }
    public required WorldProgramConstantData[] Constants { get; init; }
    public required T6CodeConstants.GameTimeSlot[] GameTimeSlots { get; init; }
    public required PreparedTextureOverride[] TextureOverrides { get; init; }
    public required int SortPriority { get; init; }
    public required WorldIndexedComposition Composition { get; init; }
    public Vector3 BoundsMin { get; init; }
    public Vector3 BoundsMax { get; init; }
    public bool HasCullBounds { get; init; }
    public Vector3 SortOrigin { get; init; }
    public Vector3 WorldOrigin { get; init; }
    public Vector3? DistanceOrigin { get; init; }
    public float MinDrawDistance { get; init; }
    public float MaxDrawDistance { get; init; }
    public int CellOrClusterId { get; init; } = -1;
    public uint[] SurfaceIndices { get; init; } = [];
    public int Technique { get; init; }
    public int PassIndex { get; init; }
    public string MaterialName { get; init; } = string.Empty;
    public byte LightmapIndex { get; init; } = T6WorldCodeImages.LightmapNoneIndex;
    public byte ReflectionProbeIndex { get; init; }
}

/// <summary>Headless preparation summary and draw list for a map's world BSP surfaces.</summary>
internal sealed class PreparedWorldBspResult
{
    public required IReadOnlyList<PreparedPassProgram> UniquePrograms { get; init; }
    public required IReadOnlyList<PreparedPassDraw> Draws { get; init; }
    public int UniquePsoCount => UniquePrograms.Count;
    public int PreparedDrawCount => Draws.Count;
    public int Technique3Count { get; init; }
    public int Technique4Count { get; init; }
    public int Technique5Count { get; init; }
    public int OpaquePassCount { get; init; }
    public int TransparentPassCount { get; init; }
    public bool RequiresFloatZ => UniquePrograms.Any(static p => p.UsesFloatZ);
    public bool RequiresResolvedScene => UniquePrograms.Any(static p => p.UsesResolvedScene);
    public required HashSet<uint> RefusedSurfaces { get; init; }
    public required IReadOnlyList<string> RefusalReasons { get; init; }
}

/// <summary>Live GPU publication summary for a map's lit BSP world surfaces, including any refused fallback surfaces.</summary>
internal sealed class PublishedWorldBspResult
{
    public required PreparedWorldBspResult Prepared { get; init; }
    public int PublishedProgramCount { get; init; }
    public int PublishedGeometryCount { get; init; }
    public int PublishedDrawCount { get; init; }
    public int DynamicGameTimeBufferCount { get; init; }
    public required HashSet<uint> RefusedSurfaces { get; init; }
    public required IReadOnlyList<string> RefusalReasons { get; init; }
}

/// <summary>
/// Retail T6 material-program publisher (<c>B2</c>) and lit technique selector (<c>B7</c>) for BSP world
/// surfaces and static models. Deduplicates <see cref="WorldIndexedProgram"/>s by <see cref="T6ProgramPsoKey"/>,
/// binds linear-only textures and per-draw <c>t13</c>/<c>t15</c>/material texture overrides, tracks shared
/// <c>cb2</c> <c>gameTime</c> <see cref="WorldConstantBuffer"/>s, and isolates per-surface refusals so callers
/// can fall back to converted draws without leaving holes in the world.
/// </summary>
internal sealed class T6MaterialPrograms : IDisposable
{
    public const int TechniqueEmissive = 3;
    public const int TechniqueLit = 4;
    public const int TechniqueLitSun = 5;
    public const int LightmapTextureRegister = 13;
    public const int ReflectionProbeTextureRegister = 15;

    const byte NoStateBits = 0xff;
    const byte SurfaceFlagSky = 0x4;
    const byte SurfaceFlagNoDraw = 0x8;
    const byte LightmapSamplerState = 0x62;
    const byte ReflectionProbeSamplerState = 0xe2;

    // Retail 36-entry R_HW_ForceSamplerState filter table (3 quality tiers x 6 filter modes x 2 bit4 columns).
    static readonly int[] RetailFilterTable =
    [
        0, 1, 0, 1, 20, 20, 20, 20, 20, 20, 149, 149,
        0, 1, 0, 1, 20, 21, 85, 85, 85, 85, 149, 149,
        0, 1, 0, 1, 21, 21, 85, 85, 85, 85, 149, 149,
    ];

    readonly int textureQuality_;
    readonly Dictionary<T6ProgramPsoKey, PreparedPassProgram> preparedPrograms_ = new();
    readonly List<PreparedPassProgram> preparedProgramOrder_ = [];
    readonly Dictionary<T6ProgramPsoKey, WorldIndexedProgram> publishedPrograms_ = new();
    readonly List<WorldIndexedProgram> ownedPrograms_ = [];
    readonly List<WorldIndexedGeometry> ownedGeometries_ = [];
    readonly List<WorldIndexedDraw> ownedDraws_ = [];
    readonly List<DynamicGameTimeBuffer> dynamicGameTimeBuffers_ = [];
    readonly List<DynamicSceneBuffer> dynamicSceneBuffers_ = [];
    readonly Dictionary<SceneConstantBufferKey, DynamicSceneBuffer> dynamicSceneBufferMap_ = new();
    readonly Dictionary<string, byte[]> shaderBytecodeCache_ = new(StringComparer.Ordinal);

    World? boundWorld_;
    bool hasAppliedFog_;
    T6ClientFog.Constants lastFog_;
    bool hasAppliedExposure_;
    float lastExposureRemap_;
    int sceneConstantUpdateCount_;
    bool disposed_;
    bool retiring_;

    sealed class DynamicGameTimeBuffer
    {
        public required WorldConstantBuffer Buffer { get; init; }
        public required byte[] BackingBytes { get; init; }
        public required WorldConstantBufferDescription Template { get; init; }
        public required int[] ByteOffsets { get; init; }
    }

    internal sealed class DynamicSceneBuffer
    {
        public WorldConstantBuffer? Buffer { get; init; }
        public required byte[] BackingBytes { get; init; }
        public required WorldConstantBufferDescription Template { get; init; }
        public required int[] GameTimeOffsets { get; init; }
    }

    sealed class SceneConstantBufferKey : IEquatable<SceneConstantBufferKey>
    {
        readonly WorldProgramStage stage_;
        readonly byte[] initialBytes_;
        readonly int viewProjectionOffset_;
        readonly bool transposeViewProjection_;
        readonly int renderTargetSizeOffset_;
        readonly WorldViewConstantPatch[] viewPatches_;
        readonly int[] gameTimeOffsets_;
        readonly int hashCode_;

        public SceneConstantBufferKey(
            WorldProgramStage stage,
            byte[] initialBytes,
            int viewProjectionOffset,
            bool transposeViewProjection,
            int renderTargetSizeOffset,
            WorldViewConstantPatch[] viewPatches,
            int[] gameTimeOffsets)
        {
            stage_ = stage;
            initialBytes_ = initialBytes;
            viewProjectionOffset_ = viewProjectionOffset;
            transposeViewProjection_ = transposeViewProjection;
            renderTargetSizeOffset_ = renderTargetSizeOffset;
            viewPatches_ = viewPatches;
            gameTimeOffsets_ = gameTimeOffsets;

            var hc = new HashCode();
            hc.Add(stage);
            hc.Add(viewProjectionOffset);
            hc.Add(transposeViewProjection);
            hc.Add(renderTargetSizeOffset);
            hc.Add(viewPatches.Length);
            for (int i = 0; i < viewPatches.Length; ++i)
                hc.Add(viewPatches[i]);
            hc.Add(gameTimeOffsets.Length);
            for (int i = 0; i < gameTimeOffsets.Length; ++i)
                hc.Add(gameTimeOffsets[i]);
            hc.Add(initialBytes.Length);
            hc.AddBytes(initialBytes);
            hashCode_ = hc.ToHashCode();
        }

        public bool Equals(SceneConstantBufferKey? other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other is null || hashCode_ != other.hashCode_)
                return false;
            return stage_ == other.stage_ &&
                   viewProjectionOffset_ == other.viewProjectionOffset_ &&
                   transposeViewProjection_ == other.transposeViewProjection_ &&
                   renderTargetSizeOffset_ == other.renderTargetSizeOffset_ &&
                   viewPatches_.AsSpan().SequenceEqual(other.viewPatches_) &&
                   gameTimeOffsets_.AsSpan().SequenceEqual(other.gameTimeOffsets_) &&
                   initialBytes_.AsSpan().SequenceEqual(other.initialBytes_);
        }

        public override bool Equals(object? obj) => obj is SceneConstantBufferKey other && Equals(other);
        public override int GetHashCode() => hashCode_;
    }

    public T6MaterialPrograms(int textureFilterQuality = 2)
    {
        if (textureFilterQuality is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(textureFilterQuality), "Texture filter quality must be in 0..2.");
        textureQuality_ = textureFilterQuality;
    }

    public int UniquePreparedPsoCount => preparedPrograms_.Count;
    public int PublishedProgramCount => ownedPrograms_.Count;
    public int PublishedGeometryCount => ownedGeometries_.Count;
    public int PublishedDrawCount => ownedDraws_.Count;
    internal IReadOnlyList<WorldIndexedDraw> OwnedDraws => ownedDraws_;
    public int DynamicGameTimeBufferCount => dynamicGameTimeBuffers_.Count;
    public int DynamicSceneBufferCount => dynamicSceneBuffers_.Count;
    internal int SceneConstantUpdateCount => sceneConstantUpdateCount_;
    internal IReadOnlyList<DynamicSceneBuffer> DynamicSceneBuffers => dynamicSceneBuffers_;
    public IReadOnlyList<PreparedPassProgram> PreparedPrograms => preparedProgramOrder_;

    // =========================================================================
    // B7: Technique Selection & Lit BSP Surface Enumeration
    // =========================================================================

    /// <summary>
    /// Selects retail lit technique <c>5</c> (<c>lit_sun</c>) when <paramref name="primaryLightIndex"/> matches
    /// <paramref name="sunPrimaryLightIndex"/> and technique <c>5</c> exists on the material's technique set;
    /// otherwise <c>4</c> (<c>lit</c>) if technique <c>4</c> exists; otherwise <c>-1</c>.
    /// </summary>
    public static int SelectLitTechnique(
        XMemory mem,
        uint materialPtr,
        byte primaryLightIndex,
        uint sunPrimaryLightIndex)
    {
        ArgumentNullException.ThrowIfNull(mem);
        if (materialPtr == 0)
            return -1;

        uint techSet = mem.U32(materialPtr + L.Material.field8_0x5c);
        if (techSet == 0)
            return -1;

        if (primaryLightIndex == sunPrimaryLightIndex && HasTechnique(mem, materialPtr, techSet, TechniqueLitSun))
            return TechniqueLitSun;
        if (HasTechnique(mem, materialPtr, techSet, TechniqueLit))
            return TechniqueLit;
        return -1;
    }

    /// <summary>
    /// Selects the retail world technique for a BSP surface:
    /// when <paramref name="preferEmissive"/> is <see langword="true"/>, prefers technique <c>3</c> (<c>emissive</c>)
    /// and falls back to <see cref="SelectLitTechnique"/>; otherwise prefers <see cref="SelectLitTechnique"/>
    /// (<c>5</c> or <c>4</c>) and falls back to technique <c>3</c> if present.
    /// </summary>
    public static int SelectWorldTechnique(
        XMemory mem,
        uint materialPtr,
        byte primaryLightIndex,
        uint sunPrimaryLightIndex,
        bool preferEmissive)
    {
        ArgumentNullException.ThrowIfNull(mem);
        if (materialPtr == 0)
            return -1;

        uint techSet = mem.U32(materialPtr + L.Material.field8_0x5c);
        if (techSet == 0)
            return -1;

        if (preferEmissive)
        {
            if (HasTechnique(mem, materialPtr, techSet, TechniqueEmissive))
                return TechniqueEmissive;
            return SelectLitTechnique(mem, materialPtr, primaryLightIndex, sunPrimaryLightIndex);
        }

        int lit = SelectLitTechnique(mem, materialPtr, primaryLightIndex, sunPrimaryLightIndex);
        if (lit >= 0)
            return lit;
        return HasTechnique(mem, materialPtr, techSet, TechniqueEmissive) ? TechniqueEmissive : -1;
    }

    /// <summary>
    /// Yields BSP surface indices strictly from <c>litSurfsBegin..litSurfsEnd</c> and
    /// <c>litTransSurfsBegin..litTransSurfsEnd</c> (omitting emissive-only ranges).
    /// </summary>
    public static IEnumerable<uint> EnumerateLitBspSurfaceIndices(XMemory mem, uint gfxWorld)
    {
        ArgumentNullException.ThrowIfNull(mem);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld address must be non-zero.", nameof(gfxWorld));

        uint models = mem.U32(gfxWorld + L.GfxWorld.models);
        uint worldSurfaceCount = models != 0 && mem.I32(gfxWorld + L.GfxWorld.modelCount) > 0
            ? mem.U32(models + L.GfxBrushModel.surfaceCount)
            : mem.U32(gfxWorld + L.GfxWorld.surfaceCount);

        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint litBegin = mem.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin);
        uint litEnd = Math.Min(mem.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd), worldSurfaceCount);
        uint litTransBegin = mem.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin);
        uint litTransEnd = Math.Min(mem.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd), worldSurfaceCount);

        for (uint s = litBegin; s < litEnd; ++s)
            yield return s;

        for (uint s = litTransBegin; s < litTransEnd; ++s)
        {
            if (s < litBegin || s >= litEnd)
                yield return s;
        }
    }

    /// <summary>
    /// Yields all retail world BSP surface indices across all four camera ranges:
    /// <c>litSurfs</c>, <c>litTransSurfs</c>, <c>emissiveOpaqueSurfs</c>, and <c>emissiveTransSurfs</c>.
    /// </summary>
    public static IEnumerable<(uint SurfaceIndex, bool IsEmissiveRange)> EnumerateWorldBspSurfaceIndices(XMemory mem, uint gfxWorld)
    {
        ArgumentNullException.ThrowIfNull(mem);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld address must be non-zero.", nameof(gfxWorld));

        uint models = mem.U32(gfxWorld + L.GfxWorld.models);
        uint worldSurfaceCount = models != 0 && mem.I32(gfxWorld + L.GfxWorld.modelCount) > 0
            ? mem.U32(models + L.GfxBrushModel.surfaceCount)
            : mem.U32(gfxWorld + L.GfxWorld.surfaceCount);

        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint litBegin = mem.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin);
        uint litEnd = Math.Min(mem.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd), worldSurfaceCount);
        uint litTransBegin = mem.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin);
        uint litTransEnd = Math.Min(mem.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd), worldSurfaceCount);
        uint emissiveOpaqueBegin = mem.U32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsBegin);
        uint emissiveOpaqueEnd = Math.Min(mem.U32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsEnd), worldSurfaceCount);
        uint emissiveTransBegin = mem.U32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsBegin);
        uint emissiveTransEnd = Math.Min(mem.U32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsEnd), worldSurfaceCount);

        var seen = new HashSet<uint>();
        for (uint s = litBegin; s < litEnd; ++s)
        {
            if (seen.Add(s))
                yield return (s, false);
        }
        for (uint s = litTransBegin; s < litTransEnd; ++s)
        {
            if (seen.Add(s))
                yield return (s, false);
        }
        for (uint s = emissiveOpaqueBegin; s < emissiveOpaqueEnd; ++s)
        {
            if (seen.Add(s))
                yield return (s, true);
        }
        for (uint s = emissiveTransBegin; s < emissiveTransEnd; ++s)
        {
            if (seen.Add(s))
                yield return (s, true);
        }
    }

    static bool HasTechnique(XMemory mem, uint materialPtr, uint techSet, int techniqueType)
    {
        if (mem.U8(materialPtr + L.Material.stateBitsEntry + (uint)techniqueType) == NoStateBits)
            return false;
        return mem.U32(techSet + L.MaterialTechniqueSet.techniques + (uint)(techniqueType * 4)) != 0;
    }

    // =========================================================================
    // B2: Retail State & Sampler Decoding (DX12 / Vulkan / Metal)
    // =========================================================================

    /// <summary>
    /// Decodes retail <c>GfxStateBits.loadBits[0..1]</c> into a forward-Z <see cref="WorldProgramState"/>:
    /// mirrors reversed-Z depth compare, negates <see cref="T6ShaderTables.PolygonOffsetTable"/> for forward-Z,
    /// maps <see cref="T6ShaderTables.CullTable"/>, and sets <see cref="WorldProgramDepthEncoding.InvocationProjection"/>.
    /// </summary>
    public static WorldProgramState DecodeState(uint loadBits0, uint loadBits1, int passOrder)
    {
        if ((loadBits0 & 0x80000000u) != 0)
            throw new NotSupportedException("Wireframe rasterizer state (loadBits0 bit 31) is not supported by indexed world programs.");
        if ((loadBits1 & 0xc0u) != 0 && !T6FxSceneMaterials.IsStencilTestOfZero(loadBits1))
            throw new NotSupportedException($"Non-trivial stencil state (loadBits1=0x{loadBits1:X8}) is not supported by indexed world programs.");

        bool blendEnable = (loadBits0 & 0x700u) != 0;
        WorldProgramBlendFactor srcColor = DecodeBlendFactor(loadBits0 & 15u);
        WorldProgramBlendFactor dstColor = DecodeBlendFactor((loadBits0 >> 4) & 15u);
        WorldProgramBlendOperation colorOp = DecodeBlendOperation((loadBits0 >> 8) & 7u);
        WorldProgramBlendFactor srcAlpha = DecodeBlendFactor((loadBits0 >> 16) & 15u);
        WorldProgramBlendFactor dstAlpha = DecodeBlendFactor((loadBits0 >> 20) & 15u);
        WorldProgramBlendOperation alphaOp = DecodeBlendOperation((loadBits0 >> 24) & 7u);
        int colorWriteMask = ((loadBits0 & 0x8000000u) != 0 ? 7 : 0) | ((loadBits0 & 0x10000000u) != 0 ? 8 : 0);

        uint d3dCull = T6ShaderTables.CullTable[(loadBits0 >> 14) & 3u];
        WorldProgramCull cull = d3dCull switch
        {
            1u => WorldProgramCull.None,
            2u => WorldProgramCull.Front,
            3u => WorldProgramCull.Back,
            _ => throw new InvalidDataException($"Invalid retail D3D11 cull mode {d3dCull}."),
        };

        bool depthWrite = (loadBits1 & 1u) != 0;
        bool depthEnabled = (loadBits1 & 2u) == 0;
        uint d3dCompare = T6ShaderTables.DepthTestTable[(loadBits1 >> 2) & 3u];
        WorldProgramCompare depthCompare = MirrorReversedZCompare(DecodeD3dComparisonFunc(d3dCompare));

        T6PolygonOffsetEntry polyOffset = T6ShaderTables.PolygonOffsetTable[(loadBits1 >> 4) & 3u];
        int depthBias = -polyOffset.RetailDepthBias;
        float slopeScaledDepthBias = polyOffset.RetailSlopeScaledDepthBias == 0f
            ? 0f
            : -polyOffset.RetailSlopeScaledDepthBias;

        return new WorldProgramState(
            BlendEnable: blendEnable,
            SourceColor: srcColor,
            DestinationColor: dstColor,
            SourceAlpha: srcAlpha,
            DestinationAlpha: dstAlpha,
            ColorOperation: colorOp,
            AlphaOperation: alphaOp,
            ColorWriteMask: colorWriteMask,
            DepthEnabled: depthEnabled,
            DepthWrite: depthWrite,
            DepthCompare: depthCompare,
            Cull: cull,
            DepthClip: true,
            DepthEncoding: WorldProgramDepthEncoding.InvocationProjection,
            DepthBias: depthBias,
            SlopeScaledDepthBias: slopeScaledDepthBias,
            DepthBiasClamp: 0f,
            PassOrder: passOrder);
    }

    /// <summary>
    /// Routes passes that consume <see cref="WorldViewPhase.AfterOpaque"/> per-view textures (e.g. FloatZ, ResolvedScene)
    /// or non-depth-writing blended passes to <see cref="WorldIndexedComposition.WorldTransparency"/>,
    /// and all other passes (including opaque and depth-writing decals) to <see cref="WorldIndexedComposition.WorldOpaque"/>.
    /// </summary>
    public static WorldIndexedComposition SelectComposition(
        in WorldProgramState state,
        bool usesAfterOpaqueViewTexture = false) =>
        usesAfterOpaqueViewTexture || (!state.DepthWrite && state.BlendEnable)
            ? WorldIndexedComposition.WorldTransparency
            : WorldIndexedComposition.WorldOpaque;

    /// <summary>
    /// Decodes a retail <c>samplerState</c> byte into a backend-neutral <see cref="WorldProgramSamplerBinding"/>.
    /// Always sets <c>MinimumLod = 0f</c> (Metal requires <c>lodMinClamp &gt;= 0</c>) and <c>Comparison = false</c>.
    /// </summary>
    public static WorldProgramSamplerBinding DecodeSampler(byte samplerState, int slot, int textureQuality = 2)
    {
        if (textureQuality is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(textureQuality), "Texture filter quality must be in 0..2.");

        int filter = samplerState & 7;
        if (filter > 5)
            throw new InvalidDataException($"Retail sampler filter index {filter} outside 0..5.");

        int native = RetailFilterTable[(filter + textureQuality * 6) * 2 + ((samplerState >> 4) & 1)];
        WorldProgramFilter mapped = native switch
        {
            0 => WorldProgramFilter.Point,
            20 => WorldProgramFilter.Bilinear,
            21 => WorldProgramFilter.Trilinear,
            85 => WorldProgramFilter.Anisotropic,
            _ => throw new NotSupportedException(
                $"Retail D3D sampler filter {native} (samplerState=0x{samplerState:X2}, slot={slot}) is a comparison/mixed mode not supported on non-sample_c resources."),
        };

        return new WorldProgramSamplerBinding(WorldProgramStage.Pixel, slot)
        {
            Filter = mapped,
            MaxAnisotropy = 1 << textureQuality,
            AddressU = (samplerState & 32) == 0 ? WorldProgramAddress.Wrap : WorldProgramAddress.Clamp,
            AddressV = (samplerState & 64) == 0 ? WorldProgramAddress.Wrap : WorldProgramAddress.Clamp,
            AddressW = (samplerState & 128) == 0 ? WorldProgramAddress.Wrap : WorldProgramAddress.Clamp,
            Comparison = false,
            Compare = WorldProgramCompare.Always,
            MinimumLod = 0f,
            MaximumLod = float.MaxValue,
        };
    }

    /// <summary>Retail <c>RB_InitBackendGlobalStructs</c> sampler state byte for a code image sampler index.</summary>
    public static byte CodeImageSamplerState(int codeSampler) => codeSampler switch
    {
        0 or 1 or 2 => 0x01,
        3 or 8 => 0xe2,
        6 or 7 => 0x65, // comparison sampler (filter 5) — intentionally rejected by DecodeSampler on non-sample_c
        9 or 10 or 11 or 12 or 13 or 14 or 17 or 22 or 23 or 24 or 25 or 28 or 29 or 30 or 31 => 0x62,
        18 or 32 => 0x61,
        >= 33 and <= 38 or >= 40 and <= 54 => 0x72,
        _ => 0x00,
    };

    /// <summary>Reads <c>GfxReflectionProbe.lightingSH</c> (3 x vec4) for <paramref name="probeIndex"/> from <c>GfxWorld</c>.</summary>
    public static T6ShLightingInput ReadReflectionProbeSh(XMemory mem, uint gfxWorld, byte probeIndex)
    {
        ArgumentNullException.ThrowIfNull(mem);
        if (gfxWorld == 0)
            return default;

        uint draw = gfxWorld + L.GfxWorld.draw;
        int probeCount = mem.I32(draw + L.GfxWorldDraw.reflectionProbeCount);
        uint probesPtr = mem.U32(draw + L.GfxWorldDraw.field1_0x4);
        if (probeCount <= 0 || probesPtr == 0)
            return default;

        int idx = probeIndex < probeCount ? probeIndex : 0;
        uint sh = probesPtr + (uint)idx * L.GfxReflectionProbe.Size + L.GfxReflectionProbe.lightingSH;
        return new T6ShLightingInput(
            new Vector4(mem.F32(sh), mem.F32(sh + 4), mem.F32(sh + 8), mem.F32(sh + 12)),
            new Vector4(mem.F32(sh + 16), mem.F32(sh + 20), mem.F32(sh + 24), mem.F32(sh + 28)),
            new Vector4(mem.F32(sh + 32), mem.F32(sh + 36), mem.F32(sh + 40), mem.F32(sh + 44)));
    }

    // =========================================================================
    // Headless Pass & World BSP Preparation
    // =========================================================================

    /// <summary>
    /// Prepares a single material pass (BSP or static model) into a deduplicated <see cref="PreparedPassProgram"/>
    /// and a per-draw <see cref="PreparedPassDraw"/> without requiring a live GPU <see cref="World"/>.
    /// Reusable by both BSP world publishing and static-model publishing (<c>B6</c>/<c>B8</c>).
    /// </summary>
    public PreparedPassDraw PreparePass(
        XAssetDatabase database,
        T6UiMaterial material,
        int techniqueType,
        int passIndex,
        T6VertexDeclType declType,
        T6CodeConstants codeConstants,
        in T6ObjectCodeInputs objectInputs,
        T6WorldCodeImages codeImages,
        byte lightmapIndex = T6WorldCodeImages.LightmapNoneIndex,
        byte reflectionProbeIndex = 0,
        WorldGeometryBufferData? geometry = null,
        uint[]? surfaceIndices = null,
        Vector3? boundsMin = null,
        Vector3? boundsMax = null,
        Vector3? worldOrigin = null,
        float maxDrawDistance = 0f,
        T6ImageSource? imageSource = null,
        float minDrawDistance = 0f,
        Vector3? distanceOrigin = null,
        int cellOrClusterId = -1)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(codeConstants);
        ArgumentNullException.ThrowIfNull(codeImages);

        T6MaterialTechnique technique = material.Technique(techniqueType)
            ?? throw new InvalidDataException($"Material '{material.Name}' lacks technique {techniqueType}.");
        if ((uint)passIndex >= (uint)technique.Passes.Count)
            throw new ArgumentOutOfRangeException(nameof(passIndex), $"Pass {passIndex} out of range for '{material.Name}' t{techniqueType}.");

        T6MaterialPass pass = technique.Passes[passIndex];
        if (pass.VertexDecl is null)
            throw new InvalidDataException($"Material '{material.Name}' t{techniqueType} p{passIndex} has no MaterialVertexDeclaration.");

        ReadPassShaderPointers(database.Memory, material.Header, techniqueType, passIndex, out uint vsPtr, out uint psPtr);
        byte[] vsBytes = GetCachedVertexShader(material, techniqueType, passIndex, pass.VertexShader);
        byte[] psBytes = GetCachedPixelShader(material, techniqueType, passIndex, pass.PixelShader);

        T6VertexLayout vertexLayout = T6WorldProgramGeometry.BuildVertexLayout(pass.VertexDecl, declType, vsBytes);
        WorldProgramState state = DecodeState(pass.LoadBits0, pass.LoadBits1, passIndex);

        var passInput = new T6CodeConstants.PassInput(vsBytes, psBytes, pass.CustomSamplerFlags, pass.DynamicArguments, pass.StableArguments);
        var (constLayout, constData) = codeConstants.Capture(passInput, objectInputs);
        T6CodeConstants.GameTimeSlot[] gameTimeSlots = T6CodeConstants.FindGameTimeSlots(passInput);

        // Resolve textures & samplers: program binds dimension-matched 1x1 defaults for material slots and t13/t15
        // so PSOs deduplicate across materials and lightmap/probe combinations; per-draw TextureOverrides bind real textures.
        // Per-view AfterOpaque textures (floatZ=18, resolvedPostSun=9, resolvedScene=10) emit ViewInput slots.
        var defaultTextures = new List<PreparedTextureSlot>(8);
        var viewTextures = new List<PreparedViewTextureSlot>(2);
        var samplers = new List<WorldProgramSamplerBinding>(8);
        var overrides = new List<PreparedTextureOverride>(8);
        var boundTexRegs = new HashSet<int>();
        var boundSampRegs = new HashSet<int>();
        int lightmapBinding = -1;
        int probeBinding = -1;

        for (int listIdx = 0; listIdx < 2; ++listIdx)
        {
            IReadOnlyList<T6MaterialArgument> args = listIdx == 0 ? pass.DynamicArguments : pass.StableArguments;
            for (int i = 0; i < args.Count; ++i)
            {
                T6MaterialArgument a = args[i];
                if (a.Type is not (T6MaterialArgumentType.MaterialPixelSampler or T6MaterialArgumentType.CodePixelSampler))
                    continue;

                int texReg = a.TextureIndex;
                int sampReg = a.SamplerIndex;
                if (!boundTexRegs.Add(texReg))
                    throw new InvalidDataException($"Material '{material.Name}' t{techniqueType} p{passIndex} binds duplicate texture register t{texReg}.");

                if (a.Type == T6MaterialArgumentType.MaterialPixelSampler)
                {
                    T6MaterialTexture texDef = a.Texture
                        ?? throw new InvalidDataException($"Material '{material.Name}' t{techniqueType} p{passIndex} sampler t{texReg} lacks MaterialTextureDef.");
                    if (!codeImages.TryPrepareImage(database, texDef.Image, imageSource, out PreparedTextureData? preparedTex, out string? imgErr) ||
                        preparedTex is null)
                    {
                        throw new InvalidDataException(
                            $"Material '{material.Name}' t{techniqueType} p{passIndex} image '{texDef.ImageName}' (t{texReg}): {imgErr}");
                    }

                    PreparedTextureData defaultFallback = DefaultFallbackForDimension(codeImages, preparedTex.Dimension);
                    int bindingIndex = defaultTextures.Count;
                    defaultTextures.Add(new PreparedTextureSlot(WorldProgramStage.Pixel, texReg, defaultFallback));
                    overrides.Add(new PreparedTextureOverride(bindingIndex, texReg, preparedTex));

                    if (boundSampRegs.Add(sampReg))
                        samplers.Add(DecodeSampler(texDef.SamplerState, sampReg, textureQuality_));
                }
                else
                {
                    int codeSampler = (int)a.Value;
                    if (codeSampler == 18)
                    {
                        int bindingIndex = defaultTextures.Count;
                        defaultTextures.Add(new PreparedTextureSlot(
                            WorldProgramStage.Pixel, texReg, DefaultTexture: null, ViewTextureKind: T6WorldViewTextureKind.FloatZ));
                        viewTextures.Add(new PreparedViewTextureSlot(bindingIndex, texReg, T6WorldViewTextureKind.FloatZ));
                    }
                    else if (codeSampler is 9 or 10)
                    {
                        int bindingIndex = defaultTextures.Count;
                        defaultTextures.Add(new PreparedTextureSlot(
                            WorldProgramStage.Pixel, texReg, DefaultTexture: null, ViewTextureKind: T6WorldViewTextureKind.ResolvedScene));
                        viewTextures.Add(new PreparedViewTextureSlot(bindingIndex, texReg, T6WorldViewTextureKind.ResolvedScene));
                    }
                    else
                    {
                        PreparedTextureData codeTex = ResolveCodeSamplerTexture(codeImages, codeSampler, material.Name, techniqueType, passIndex, texReg);
                        defaultTextures.Add(new PreparedTextureSlot(WorldProgramStage.Pixel, texReg, codeTex));
                    }

                    if (boundSampRegs.Add(sampReg))
                        samplers.Add(DecodeSampler(CodeImageSamplerState(codeSampler), sampReg, textureQuality_));
                }
            }
        }

        WorldIndexedComposition composition = SelectComposition(state, usesAfterOpaqueViewTexture: viewTextures.Count > 0);

        // CustomSamplerFlags: bit 1 (& 2) = lightmap secondary (t13/s13), bit 0 (& 1) = reflection probe (t15/s15).
        if ((pass.CustomSamplerFlags & 2) != 0)
        {
            if (lightmapBinding < 0 && boundTexRegs.Add(LightmapTextureRegister))
            {
                lightmapBinding = defaultTextures.Count;
                defaultTextures.Add(new PreparedTextureSlot(WorldProgramStage.Pixel, LightmapTextureRegister, codeImages.LightmapFallbackPrepared));
            }
            if (boundSampRegs.Add(LightmapTextureRegister))
                samplers.Add(DecodeSampler(LightmapSamplerState, LightmapTextureRegister, textureQuality_));
            if (lightmapBinding >= 0)
            {
                overrides.Add(new PreparedTextureOverride(
                    lightmapBinding,
                    LightmapTextureRegister,
                    codeImages.GetLightmapSecondaryPrepared(lightmapIndex)));
            }
        }

        if ((pass.CustomSamplerFlags & 1) != 0)
        {
            if (probeBinding < 0 && boundTexRegs.Add(ReflectionProbeTextureRegister))
            {
                probeBinding = defaultTextures.Count;
                defaultTextures.Add(new PreparedTextureSlot(WorldProgramStage.Pixel, ReflectionProbeTextureRegister, codeImages.DefaultCubeFallbackPrepared));
            }
            if (boundSampRegs.Add(ReflectionProbeTextureRegister))
                samplers.Add(DecodeSampler(ReflectionProbeSamplerState, ReflectionProbeTextureRegister, textureQuality_));
            if (probeBinding >= 0)
            {
                overrides.Add(new PreparedTextureOverride(
                    probeBinding,
                    ReflectionProbeTextureRegister,
                    codeImages.GetReflectionProbePrepared(reflectionProbeIndex)));
            }
        }

        var psoKey = new T6ProgramPsoKey(
            VertexShaderPtr: vsPtr,
            PixelShaderPtr: psPtr,
            VertexLayoutKey: BuildVertexLayoutKey(vertexLayout),
            State: state,
            SamplerKey: BuildSamplerKey(samplers),
            Composition: composition,
            DefaultMaterialTexturesKey: BuildDefaultTexturesKey(defaultTextures, constLayout));

        if (!preparedPrograms_.TryGetValue(psoKey, out PreparedPassProgram? preparedProgram))
        {
            preparedProgram = new PreparedPassProgram
            {
                PsoKey = psoKey,
                DebugName = $"{material.Name}/t{techniqueType}/p{passIndex}/{pass.VertexShader}/{pass.PixelShader}",
                VertexBytecode = vsBytes,
                PixelBytecode = psBytes,
                VertexLayout = vertexLayout,
                State = state,
                Composition = composition,
                ConstantLayout = constLayout,
                DefaultTextures = defaultTextures.ToArray(),
                ViewTextures = viewTextures.ToArray(),
                Samplers = samplers.ToArray(),
                LightmapBindingIndex = lightmapBinding,
                ReflectionProbeBindingIndex = probeBinding,
            };
            preparedPrograms_.Add(psoKey, preparedProgram);
            preparedProgramOrder_.Add(preparedProgram);
        }

        Vector3 bMin = boundsMin ?? (geometry is not null ? geometry.BoundsMin : Vector3.Zero);
        Vector3 bMax = boundsMax ?? (geometry is not null ? geometry.BoundsMax : Vector3.Zero);
        bool hasBounds = boundsMin.HasValue && boundsMax.HasValue || geometry is not null;

        return new PreparedPassDraw
        {
            Program = preparedProgram,
            Geometry = geometry,
            Constants = constData,
            GameTimeSlots = gameTimeSlots,
            TextureOverrides = overrides.ToArray(),
            SortPriority = material.SortKey,
            Composition = composition,
            BoundsMin = bMin,
            BoundsMax = bMax,
            HasCullBounds = hasBounds,
            SortOrigin = hasBounds ? (bMin + bMax) * 0.5f : Vector3.Zero,
            WorldOrigin = worldOrigin ?? Vector3.Zero,
            DistanceOrigin = distanceOrigin,
            MinDrawDistance = minDrawDistance,
            MaxDrawDistance = maxDrawDistance,
            CellOrClusterId = cellOrClusterId,
            SurfaceIndices = surfaceIndices ?? [],
            Technique = techniqueType,
            PassIndex = passIndex,
            MaterialName = material.Name,
            LightmapIndex = lightmapIndex,
            ReflectionProbeIndex = reflectionProbeIndex,
        };
    }

    /// <summary>
    /// Prepares all lit BSP surfaces (<c>litSurfs</c> + <c>litTransSurfs</c>) of <paramref name="gfxWorld"/>
    /// headlessly, batching surfaces by <see cref="BspSurfaceBatchKey"/>, deduplicating PSOs, and recording any
    /// refused surfaces without aborting valid surfaces.
    /// </summary>
    public PreparedWorldBspResult PrepareWorldBsp(
        XAssetDatabase database,
        uint gfxWorld,
        T6CodeConstants codeConstants,
        T6WorldCodeImages codeImages,
        T6ImageSource? imageSource = null,
        Action<string>? log = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(codeConstants);
        ArgumentNullException.ThrowIfNull(codeImages);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld address must be non-zero.", nameof(gfxWorld));

        XMemory mem = database.Memory;
        uint sunPrimaryLightIndex = mem.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint totalSurfaceCount = mem.U32(gfxWorld + L.GfxWorld.surfaceCount);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint surfacesPtr = mem.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        if (surfacesPtr == 0)
            throw new InvalidDataException("GfxWorld.dpvs.surfaces is null.");

        int[] cellBySurface = BuildSurfaceCellMap(mem, gfxWorld, totalSurfaceCount);

        var assets = new T6UiAssets(database, imageSource);
        var materialCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMaterial(uint ptr) =>
            materialCache.TryGetValue(ptr, out var m) ? m : (materialCache[ptr] = assets.MaterialAt(ptr));

        var probeShCache = new Dictionary<byte, T6ShLightingInput>();
        T6ShLightingInput GetProbeSh(byte probeIdx) =>
            probeShCache.TryGetValue(probeIdx, out var sh) ? sh : (probeShCache[probeIdx] = ReadReflectionProbeSh(mem, gfxWorld, probeIdx));

        var drawnSurfaces = new List<(BspSurfaceBatchKey Key, uint SurfaceIndex)>();
        var refusedSurfaces = new HashSet<uint>();
        var refusalReasons = new List<string>();
        int tech3Surfaces = 0;
        int tech4Surfaces = 0;
        int tech5Surfaces = 0;

        foreach (var (s, isEmissiveRange) in EnumerateWorldBspSurfaceIndices(mem, gfxWorld))
        {
            uint surf = surfacesPtr + s * L.GfxSurface.Size;
            byte flags = mem.U8(surf + L.GfxSurface.flags);
            if ((flags & (SurfaceFlagNoDraw | SurfaceFlagSky)) != 0)
                continue;
            if (mem.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;

            uint matPtr = mem.U32(surf + L.GfxSurface.material);
            if (matPtr == 0)
            {
                RecordRefusal(refusedSurfaces, refusalReasons, [s], $"BSP surface {s} has null Material pointer.", log);
                continue;
            }

            byte primaryLight = mem.U8(surf + L.GfxSurface.primaryLightIndex);
            int tech = SelectWorldTechnique(mem, matPtr, primaryLight, sunPrimaryLightIndex, preferEmissive: isEmissiveRange);
            if (tech < 0)
                continue; // Material lacks lit (4), lit_sun (5), and emissive (3).

            T6UiMaterial mat = GetMaterial(matPtr);
            byte lmapIdx = mem.U8(surf + L.GfxSurface.lightmapIndex);
            byte probeIdx = mem.U8(surf + L.GfxSurface.reflectionProbeIndex);

            if (tech == TechniqueLitSun) ++tech5Surfaces;
            else if (tech == TechniqueLit) ++tech4Surfaces;
            else ++tech3Surfaces;

            int cellOrClusterId = s < (uint)cellBySurface.Length && cellBySurface[s] >= 0
                ? cellBySurface[s]
                : ComputeSpatialBucketClusterId(mem, surf);

            drawnSurfaces.Add((new BspSurfaceBatchKey(matPtr, tech, lmapIdx, probeIdx, mat.WorldVertFormat, cellOrClusterId), s));
        }

        // Group surfaces by BspSurfaceBatchKey while preserving deterministic first-seen order.
        var groups = new Dictionary<BspSurfaceBatchKey, List<uint>>();
        var groupOrder = new List<BspSurfaceBatchKey>();
        foreach (var (key, surfIdx) in drawnSurfaces)
        {
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
                groupOrder.Add(key);
            }
            list.Add(surfIdx);
        }

        // Prewarm all unique material GfxImage headers across drawn BSP batches before the pass loop.
        var seenMatTech = new HashSet<(uint MaterialPtr, int Technique)>();
        var seenImageHeaders = new HashSet<uint>();
        var bspImageHeaders = new List<uint>();
        for (int b = 0; b < groupOrder.Count; ++b)
        {
            BspSurfaceBatchKey key = groupOrder[b];
            if (!seenMatTech.Add((key.MaterialPtr, key.Technique)))
                continue;
            T6MaterialTechnique? prewarmTech = GetMaterial(key.MaterialPtr).Technique(key.Technique);
            if (prewarmTech is null)
                continue;
            for (int p = 0; p < prewarmTech.Passes.Count; ++p)
            {
                T6MaterialPass pass = prewarmTech.Passes[p];
                CollectPassMaterialImages(pass.DynamicArguments, seenImageHeaders, bspImageHeaders);
                CollectPassMaterialImages(pass.StableArguments, seenImageHeaders, bspImageHeaders);
            }
        }
        if (bspImageHeaders.Count > 0)
            codeImages.PrewarmImages(database, bspImageHeaders, imageSource);

        // Extract all BSP batch geometries in parallel into pre-sized arrays, then consume in deterministic groupOrder.
        var surfIndicesByBatch = new uint[groupOrder.Count][];
        for (int b = 0; b < groupOrder.Count; ++b)
            surfIndicesByBatch[b] = groups[groupOrder[b]].ToArray();

        var batchGeometries = new WorldGeometryBufferData?[groupOrder.Count];
        var batchGeometryErrors = new string?[groupOrder.Count];
        if (groupOrder.Count == 1)
        {
            try
            {
                batchGeometries[0] = T6WorldProgramGeometry.ExtractBspGeometry(
                    mem, gfxWorld, surfIndicesByBatch[0], groupOrder[0].WorldVertFormat);
            }
            catch (Exception ex)
            {
                batchGeometryErrors[0] = ex.Message;
            }
        }
        else if (groupOrder.Count > 1)
        {
            Parallel.For(0, groupOrder.Count, b =>
            {
                try
                {
                    batchGeometries[b] = T6WorldProgramGeometry.ExtractBspGeometry(
                        mem, gfxWorld, surfIndicesByBatch[b], groupOrder[b].WorldVertFormat);
                }
                catch (Exception ex)
                {
                    batchGeometryErrors[b] = ex.Message;
                }
            });
        }

        var draws = new List<PreparedPassDraw>(groupOrder.Count);
        int opaqueCount = 0;
        int transparentCount = 0;

        for (int b = 0; b < groupOrder.Count; ++b)
        {
            BspSurfaceBatchKey key = groupOrder[b];
            uint[] surfIndices = surfIndicesByBatch[b];
            T6UiMaterial mat = GetMaterial(key.MaterialPtr);
            string? geomError = batchGeometryErrors[b];
            if (geomError is not null || batchGeometries[b] is not { } geom)
            {
                RecordRefusal(refusedSurfaces, refusalReasons, surfIndices,
                    $"BSP batch '{mat.Name}' t{key.Technique} geometry extraction failed ({surfIndices.Length} surfaces): {geomError ?? "null geometry"}", log);
                continue;
            }

            T6MaterialTechnique? techObj = mat.Technique(key.Technique);
            if (techObj is null || techObj.Passes.Count == 0)
            {
                RecordRefusal(refusedSurfaces, refusalReasons, surfIndices,
                    $"BSP batch '{mat.Name}' t{key.Technique} has no passes.", log);
                continue;
            }

            T6VertexDeclType declType = T6WorldProgramGeometry.ResolveBspDeclType(key.WorldVertFormat);
            T6ObjectCodeInputs objInputs = T6CodeConstants.CreateRetailWorldObjectInputs(
                Matrix4x4.Identity,
                GetProbeSh(key.ReflectionProbeIndex));

            var batchDraws = new List<PreparedPassDraw>(techObj.Passes.Count);
            bool batchFailed = false;
            for (int p = 0; p < techObj.Passes.Count; ++p)
            {
                try
                {
                    PreparedPassDraw draw = PreparePass(
                        database: database,
                        material: mat,
                        techniqueType: key.Technique,
                        passIndex: p,
                        declType: declType,
                        codeConstants: codeConstants,
                        objectInputs: objInputs,
                        codeImages: codeImages,
                        lightmapIndex: key.LightmapIndex,
                        reflectionProbeIndex: key.ReflectionProbeIndex,
                        geometry: geom,
                        surfaceIndices: surfIndices,
                        imageSource: imageSource,
                        cellOrClusterId: key.CellOrClusterId);
                    batchDraws.Add(draw);
                }
                catch (Exception ex)
                {
                    RecordRefusal(refusedSurfaces, refusalReasons, surfIndices,
                        $"BSP batch '{mat.Name}' t{key.Technique} p{p} preparation refused ({surfIndices.Length} surfaces): {ex.Message}", log);
                    batchFailed = true;
                    break;
                }
            }

            if (batchFailed)
                continue;

            foreach (PreparedPassDraw d in batchDraws)
            {
                draws.Add(d);
                if (d.Composition == WorldIndexedComposition.WorldTransparency)
                    ++transparentCount;
                else
                    ++opaqueCount;
            }
        }

        return new PreparedWorldBspResult
        {
            UniquePrograms = preparedProgramOrder_.ToArray(),
            Draws = draws,
            Technique3Count = tech3Surfaces,
            Technique4Count = tech4Surfaces,
            Technique5Count = tech5Surfaces,
            OpaquePassCount = opaqueCount,
            TransparentPassCount = transparentCount,
            RefusedSurfaces = refusedSurfaces,
            RefusalReasons = refusalReasons,
        };
    }

    // =========================================================================
    // Live GPU Publishing & Reusable Program/Draw API (B2 / B6 / B8)
    // =========================================================================

    /// <summary>
    /// Returns the cached GPU <see cref="WorldIndexedProgram"/> for <paramref name="preparedProgram"/>,
    /// creating and admitting it via <see cref="World.CreateIndexedProgram"/> on first use.
    /// </summary>
    public WorldIndexedProgram GetOrCreateProgram(
        World world,
        PreparedPassProgram preparedProgram,
        T6WorldCodeImages codeImages)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(preparedProgram);
        ArgumentNullException.ThrowIfNull(codeImages);
        EnsureBoundWorld(world);

        if (publishedPrograms_.TryGetValue(preparedProgram.PsoKey, out WorldIndexedProgram? existing))
            return existing;

        if (!codeImages.IsCaptured)
            codeImages.Capture(world);

        var textureBindings = new WorldProgramTextureBinding[preparedProgram.DefaultTextures.Length];
        for (int i = 0; i < preparedProgram.DefaultTextures.Length; ++i)
        {
            PreparedTextureSlot slot = preparedProgram.DefaultTextures[i];
            if (slot.ViewTextureKind.HasValue)
            {
                textureBindings[i] = WorldProgramTextureBinding.ViewInput(slot.Stage, slot.ShaderRegister);
            }
            else
            {
                WorldCapturedTexture captured = codeImages.GetOrCapturePrepared(slot.DefaultTexture!);
                textureBindings[i] = new WorldProgramTextureBinding(slot.Stage, slot.ShaderRegister, captured);
            }
        }

        WorldProgramState s = preparedProgram.State;
        var desc = new WorldIndexedProgramDescription
        {
            DebugName = preparedProgram.DebugName,
            BytecodeFormat = WorldShaderBytecodeFormat.Dxbc,
            VertexProgram = preparedProgram.VertexBytecode,
            PixelProgram = preparedProgram.PixelBytecode,
            VertexStride = preparedProgram.VertexLayout.VertexStride,
            VertexStreams = preparedProgram.VertexLayout.VertexStreams,
            Attributes = preparedProgram.VertexLayout.Attributes,
            Constants = preparedProgram.ConstantLayout,
            Textures = textureBindings,
            Samplers = preparedProgram.Samplers,
            Topology = WorldProgramTopology.TriangleList,
            IndexFormat = WorldProgramIndexFormat.UInt32,
            BlendEnabled = s.BlendEnable,
            SourceColor = s.SourceColor,
            DestinationColor = s.DestinationColor,
            SourceAlpha = s.SourceAlpha,
            DestinationAlpha = s.DestinationAlpha,
            ColorOperation = s.ColorOperation,
            AlphaOperation = s.AlphaOperation,
            ColorWriteMask = s.ColorWriteMask,
            DepthEnabled = s.DepthEnabled,
            DepthWrite = s.DepthWrite,
            DepthCompare = s.DepthCompare,
            Cull = s.Cull,
            DepthClip = s.DepthClip,
            DepthEncoding = s.DepthEncoding,
            DepthBias = s.DepthBias,
            SlopeScaledDepthBias = s.SlopeScaledDepthBias,
            DepthBiasClamp = s.DepthBiasClamp,
            PassOrder = s.PassOrder,
        };

        WorldIndexedProgram program = world.CreateIndexedProgram(desc);
        try
        {
            publishedPrograms_.Add(preparedProgram.PsoKey, program);
            ownedPrograms_.Add(program);
        }
        catch
        {
            program.Dispose();
            throw;
        }
        return program;
    }

    /// <summary>
    /// Builds a <see cref="WorldIndexedDrawDescription"/> from <paramref name="preparedDraw"/>,
    /// resolving per-draw <see cref="WorldProgramTextureOverride"/>s and wrapping any <c>cb2</c>
    /// <c>gameTime</c> constant buffers in tracked shared <see cref="WorldConstantBuffer"/>s.
    /// </summary>
    public WorldIndexedDrawDescription BuildDrawDescription(
        World world,
        WorldIndexedProgram program,
        PreparedPassDraw preparedDraw,
        T6WorldCodeImages codeImages,
        WorldIndexedGeometry? geometry = null,
        WorldViewTexture? floatZTexture = null,
        WorldViewTexture? resolvedSceneTexture = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(preparedDraw);
        ArgumentNullException.ThrowIfNull(codeImages);
        EnsureBoundWorld(world);

        if (!codeImages.IsCaptured)
            codeImages.Capture(world);

        WorldProgramConstantData[] constants = ResolveConstantsWithDynamicBuffers(world, preparedDraw);

        WorldProgramTextureOverride[] overrides = preparedDraw.TextureOverrides.Length == 0
            ? []
            : new WorldProgramTextureOverride[preparedDraw.TextureOverrides.Length];
        for (int i = 0; i < preparedDraw.TextureOverrides.Length; ++i)
        {
            PreparedTextureOverride ov = preparedDraw.TextureOverrides[i];
            WorldCapturedTexture tex = codeImages.GetOrCapturePrepared(ov.Texture);
            overrides[i] = new WorldProgramTextureOverride(ov.Binding, tex);
        }

        WorldViewTextureBinding[] viewBindings = preparedDraw.Program.ViewTextures.Length == 0
            ? []
            : new WorldViewTextureBinding[preparedDraw.Program.ViewTextures.Length];
        for (int i = 0; i < preparedDraw.Program.ViewTextures.Length; ++i)
        {
            PreparedViewTextureSlot slot = preparedDraw.Program.ViewTextures[i];
            WorldViewTexture viewTex = slot.Kind switch
            {
                T6WorldViewTextureKind.FloatZ => floatZTexture
                    ?? throw new InvalidOperationException(
                        $"Draw '{preparedDraw.MaterialName}' requires FloatZ per-view texture at binding {slot.BindingIndex} (t{slot.ShaderRegister}), but none was provided."),
                T6WorldViewTextureKind.ResolvedScene => resolvedSceneTexture
                    ?? throw new InvalidOperationException(
                        $"Draw '{preparedDraw.MaterialName}' requires ResolvedScene per-view texture at binding {slot.BindingIndex} (t{slot.ShaderRegister}), but none was provided."),
                _ => throw new NotSupportedException($"Unsupported per-view texture kind {slot.Kind}."),
            };
            viewBindings[i] = new WorldViewTextureBinding(slot.BindingIndex, WorldViewTextureReference.Owned(viewTex));
        }

        if (geometry is not null)
        {
            return new WorldIndexedDrawDescription
            {
                Program = program,
                Geometry = geometry,
                FirstIndex = 0,
                IndexCount = geometry.IndexCount,
                BaseVertex = 0,
                Constants = constants,
                SortOrigin = preparedDraw.SortOrigin,
                SortPriority = preparedDraw.SortPriority,
                TextureOverrides = overrides,
                ViewTextures = viewBindings,
                HasCullBounds = preparedDraw.HasCullBounds,
                CullBoundsMin = preparedDraw.BoundsMin,
                CullBoundsMax = preparedDraw.BoundsMax,
                MinDrawDistance = preparedDraw.MinDrawDistance,
                MaxDrawDistance = preparedDraw.MaxDrawDistance,
                DistanceOrigin = preparedDraw.DistanceOrigin,
                WorldOrigin = preparedDraw.WorldOrigin,
                Composition = preparedDraw.Composition,
            };
        }

        WorldGeometryBufferData geomData = preparedDraw.Geometry
            ?? throw new InvalidOperationException($"Prepared draw '{preparedDraw.MaterialName}' requires either a GPU WorldIndexedGeometry or CPU Geometry buffer.");
        WorldIndexedGeometryDescription inlineDesc = T6WorldProgramGeometry.ToIndexedGeometryDescription(geomData);
        return new WorldIndexedDrawDescription
        {
            Program = program,
            Vertices = inlineDesc.Vertices,
            AdditionalVertices = inlineDesc.AdditionalVertices,
            Indices = inlineDesc.Indices,
            Constants = constants,
            SortOrigin = preparedDraw.SortOrigin,
            SortPriority = preparedDraw.SortPriority,
            TextureOverrides = overrides,
            ViewTextures = viewBindings,
            HasCullBounds = preparedDraw.HasCullBounds,
            CullBoundsMin = preparedDraw.BoundsMin,
            CullBoundsMax = preparedDraw.BoundsMax,
            MinDrawDistance = preparedDraw.MinDrawDistance,
            MaxDrawDistance = preparedDraw.MaxDrawDistance,
            DistanceOrigin = preparedDraw.DistanceOrigin,
            WorldOrigin = preparedDraw.WorldOrigin,
            Composition = preparedDraw.Composition,
        };
    }

    /// <summary>
    /// Creates or reuses the deduplicated <see cref="WorldIndexedProgram"/> and publishes a live
    /// <see cref="WorldIndexedDraw"/> into <paramref name="world"/>.
    /// </summary>
    public WorldIndexedDraw BuildDraw(
        World world,
        PreparedPassDraw preparedDraw,
        T6WorldCodeImages codeImages,
        WorldIndexedGeometry? geometry = null,
        WorldViewTexture? floatZTexture = null,
        WorldViewTexture? resolvedSceneTexture = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        WorldIndexedProgram program = GetOrCreateProgram(world, preparedDraw.Program, codeImages);
        WorldIndexedDrawDescription drawDesc = BuildDrawDescription(
            world, program, preparedDraw, codeImages, geometry, floatZTexture, resolvedSceneTexture);
        WorldIndexedDraw draw = world.AddIndexedDraw(drawDesc);
        try
        {
            ownedDraws_.Add(draw);
        }
        catch
        {
            draw.Dispose();
            throw;
        }
        return draw;
    }

    /// <summary>
    /// Prepares and publishes all world BSP surfaces of <paramref name="gfxWorld"/> into <paramref name="world"/>.
    /// Any preparation or GPU admission failure is caught per batch/pass, logged, and recorded in
    /// <see cref="PublishedWorldBspResult.RefusedSurfaces"/> so the caller can fall back to converted draws.
    /// </summary>
    public PublishedWorldBspResult PublishWorldBsp(
        World world,
        XAssetDatabase database,
        uint gfxWorld,
        T6CodeConstants codeConstants,
        T6WorldCodeImages codeImages,
        T6ImageSource? imageSource = null,
        Action<string>? log = null,
        WorldViewTexture? floatZTexture = null,
        WorldViewTexture? resolvedSceneTexture = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        ArgumentNullException.ThrowIfNull(world);
        EnsureBoundWorld(world);

        PreparedWorldBspResult prepared = PrepareWorldBsp(database, gfxWorld, codeConstants, codeImages, imageSource, log);
        return PublishPreparedWorldBsp(world, prepared, codeImages, log, floatZTexture, resolvedSceneTexture);
    }

    /// <summary>
    /// Publishes an already-prepared <see cref="PreparedWorldBspResult"/> into <paramref name="world"/>,
    /// avoiding duplicate headless preparation when callers inspect view-texture requirements first.
    /// </summary>
    public PublishedWorldBspResult PublishPreparedWorldBsp(
        World world,
        PreparedWorldBspResult prepared,
        T6WorldCodeImages codeImages,
        Action<string>? log = null,
        WorldViewTexture? floatZTexture = null,
        WorldViewTexture? resolvedSceneTexture = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(codeImages);
        EnsureBoundWorld(world);

        if (!codeImages.IsCaptured)
            codeImages.Capture(world);

        var refusedSurfaces = new HashSet<uint>(prepared.RefusedSurfaces);
        var refusalReasons = new List<string>(prepared.RefusalReasons);
        var geometryByBuffer = new Dictionary<WorldGeometryBufferData, WorldIndexedGeometry>(ReferenceEqualityComparer.Instance);
        int publishedDraws = 0;

        for (int i = 0; i < prepared.Draws.Count; ++i)
        {
            PreparedPassDraw draw = prepared.Draws[i];
            if (draw.Geometry is null)
            {
                RecordRefusal(refusedSurfaces, refusalReasons, draw.SurfaceIndices,
                    $"BSP draw '{draw.MaterialName}' t{draw.Technique} p{draw.PassIndex} has null geometry.", log);
                continue;
            }

            try
            {
                if (!geometryByBuffer.TryGetValue(draw.Geometry, out WorldIndexedGeometry? gpuGeom))
                {
                    gpuGeom = T6WorldProgramGeometry.CreateIndexedGeometry(world, draw.Geometry);
                    ownedGeometries_.Add(gpuGeom);
                    geometryByBuffer.Add(draw.Geometry, gpuGeom);
                }

                BuildDraw(world, draw, codeImages, gpuGeom, floatZTexture, resolvedSceneTexture);
                ++publishedDraws;
            }
            catch (Exception ex)
            {
                RecordRefusal(refusedSurfaces, refusalReasons, draw.SurfaceIndices,
                    $"BSP draw '{draw.MaterialName}' t{draw.Technique} p{draw.PassIndex} GPU admission refused ({draw.SurfaceIndices.Length} surfaces): {ex.Message}", log);
            }
        }

        return new PublishedWorldBspResult
        {
            Prepared = prepared,
            PublishedProgramCount = ownedPrograms_.Count,
            PublishedGeometryCount = ownedGeometries_.Count,
            PublishedDrawCount = publishedDraws,
            DynamicGameTimeBufferCount = dynamicGameTimeBuffers_.Count,
            RefusedSurfaces = refusedSurfaces,
            RefusalReasons = refusalReasons,
        };
    }

    /// <summary>
    /// Updates all tracked dynamic <c>cb2</c> <c>gameTime</c> <see cref="WorldConstantBuffer"/>s with full
    /// retail <c>float4(sin, cos, frac, t)</c> via <see cref="T6CodeConstants.WriteGameTime"/>.
    /// </summary>
    public void UpdateFrame(float gameTimeSeconds)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        for (int i = 0; i < dynamicGameTimeBuffers_.Count; ++i)
        {
            DynamicGameTimeBuffer entry = dynamicGameTimeBuffers_[i];
            for (int s = 0; s < entry.ByteOffsets.Length; ++s)
                T6CodeConstants.WriteGameTime(entry.BackingBytes, entry.ByteOffsets[s], gameTimeSeconds);
            entry.Buffer.Update(entry.Template with { Bytes = entry.BackingBytes });
        }
        for (int i = 0; i < dynamicSceneBuffers_.Count; ++i)
        {
            DynamicSceneBuffer entry = dynamicSceneBuffers_[i];
            if (entry.GameTimeOffsets.Length == 0)
                continue;
            for (int s = 0; s < entry.GameTimeOffsets.Length; ++s)
                T6CodeConstants.WriteGameTime(entry.BackingBytes, entry.GameTimeOffsets[s], gameTimeSeconds);
            entry.Buffer?.Update(entry.Template with { Bytes = entry.BackingBytes });
        }
    }

    /// <summary>
    /// Updates all tracked deduplicated <c>cb0</c> (<c>PerSceneConsts</c>) <see cref="WorldConstantBuffer"/>s
    /// with the current frame's retail fog constants (offsets 416..511) and optional <c>hdrControl0</c>
    /// exposure remap (offset 320), skipping redundant GPU updates when bit-identical to the last applied state.
    /// </summary>
    public void UpdateSceneConstants(in T6ClientFog.Constants fog, float? exposureRemap = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        bool fogChanged = !hasAppliedFog_ || !SameFog(fog, lastFog_);
        bool exposureChanged = exposureRemap.HasValue &&
                               (!hasAppliedExposure_ || !SameBits(exposureRemap.Value, lastExposureRemap_));
        if (!fogChanged && !exposureChanged)
            return;

        if (exposureChanged)
            _ = T6CodeConstants.EncodeHdrControl0(exposureRemap!.Value);

        for (int i = 0; i < dynamicSceneBuffers_.Count; ++i)
        {
            DynamicSceneBuffer entry = dynamicSceneBuffers_[i];
            if (fogChanged)
                T6CodeConstants.WriteFogConstants(entry.BackingBytes, fog);
            if (exposureChanged)
                T6CodeConstants.WriteHdrControl0(entry.BackingBytes, exposureRemap!.Value);
            entry.Buffer?.Update(entry.Template with { Bytes = entry.BackingBytes });
        }

        if (fogChanged)
        {
            lastFog_ = fog;
            hasAppliedFog_ = true;
        }
        if (exposureChanged)
        {
            lastExposureRemap_ = exposureRemap!.Value;
            hasAppliedExposure_ = true;
        }
        ++sceneConstantUpdateCount_;
    }

    internal DynamicSceneBuffer RegisterSceneBufferHeadless(
        WorldProgramStage stage,
        WorldProgramConstantData cbData,
        int[]? gameTimeOffsets = null)
    {
        ObjectDisposedException.ThrowIf(disposed_ || retiring_, this);
        return GetOrCreateSceneBuffer(world: null, stage, cbData, gameTimeOffsets ?? []);
    }

    public void Dispose()
    {
        if (disposed_)
            return;

        retiring_ = true;
        // Retryable disposal in reverse dependency order: draws -> constant buffers & geometries -> programs.
        while (ownedDraws_.Count != 0)
        {
            ownedDraws_[^1].Dispose();
            ownedDraws_.RemoveAt(ownedDraws_.Count - 1);
        }
        while (dynamicGameTimeBuffers_.Count != 0)
        {
            dynamicGameTimeBuffers_[^1].Buffer.Dispose();
            dynamicGameTimeBuffers_.RemoveAt(dynamicGameTimeBuffers_.Count - 1);
        }
        while (dynamicSceneBuffers_.Count != 0)
        {
            dynamicSceneBuffers_[^1].Buffer?.Dispose();
            dynamicSceneBuffers_.RemoveAt(dynamicSceneBuffers_.Count - 1);
        }
        dynamicSceneBufferMap_.Clear();
        while (ownedGeometries_.Count != 0)
        {
            ownedGeometries_[^1].Dispose();
            ownedGeometries_.RemoveAt(ownedGeometries_.Count - 1);
        }
        while (ownedPrograms_.Count != 0)
        {
            ownedPrograms_[^1].Dispose();
            ownedPrograms_.RemoveAt(ownedPrograms_.Count - 1);
        }

        publishedPrograms_.Clear();
        preparedPrograms_.Clear();
        preparedProgramOrder_.Clear();
        shaderBytecodeCache_.Clear();
        boundWorld_ = null;
        disposed_ = true;
    }

    // =========================================================================
    // Internal Helpers
    // =========================================================================

    void EnsureBoundWorld(World world)
    {
        if (boundWorld_ is not null && !ReferenceEquals(boundWorld_, world))
            throw new InvalidOperationException("T6MaterialPrograms is already bound to a different World instance.");
        boundWorld_ = world;
    }

    WorldProgramConstantData[] ResolveConstantsWithDynamicBuffers(World world, PreparedPassDraw preparedDraw)
    {
        var layout = preparedDraw.Program.ConstantLayout;
        var resolved = new WorldProgramConstantData[preparedDraw.Constants.Length];

        for (int i = 0; i < preparedDraw.Constants.Length; ++i)
        {
            WorldProgramConstantLayout cbLayout = layout[i];
            WorldProgramConstantData cbData = preparedDraw.Constants[i];
            if (cbData.Buffer is not null)
            {
                resolved[i] = cbData;
                continue;
            }

            List<int>? gameTimeOffsets = null;
            for (int s = 0; s < preparedDraw.GameTimeSlots.Length; ++s)
            {
                T6CodeConstants.GameTimeSlot slot = preparedDraw.GameTimeSlots[s];
                if (slot.Stage == cbLayout.Stage && slot.BufferRegister == cbLayout.ShaderRegister)
                    (gameTimeOffsets ??= []).Add(slot.ByteOffset);
            }

            if (cbLayout.ShaderRegister == 0 && cbLayout.ByteCount >= 512)
            {
                DynamicSceneBuffer sceneBuf = GetOrCreateSceneBuffer(
                    world,
                    cbLayout.Stage,
                    cbData,
                    gameTimeOffsets is null ? [] : gameTimeOffsets.ToArray());
                resolved[i] = WorldProgramConstantData.FromBuffer(sceneBuf.Buffer!);
                continue;
            }

            if (gameTimeOffsets is null)
            {
                resolved[i] = cbData;
                continue;
            }

            // Strip scalar .w GameTime view patches because UpdateFrame writes all 4 lanes (sin, cos, frac, t).
            WorldViewConstantPatch[] nonGameTimePatches = cbData.ViewPatches.Count == 0
                ? []
                : cbData.ViewPatches.Where(static p => p.Semantic != WorldViewConstantSemantic.GameTime).ToArray();

            byte[] backing = cbData.Bytes.ToArray();
            var template = new WorldConstantBufferDescription(backing)
            {
                ViewProjectionOffset = cbData.ViewProjectionOffset,
                TransposeViewProjection = cbData.TransposeViewProjection,
                RenderTargetSizeOffset = cbData.RenderTargetSizeOffset,
                ViewPatches = nonGameTimePatches,
            };

            WorldConstantBuffer sharedCb = world.CreateConstantBuffer(template);
            try
            {
                dynamicGameTimeBuffers_.Add(new DynamicGameTimeBuffer
                {
                    Buffer = sharedCb,
                    BackingBytes = backing,
                    Template = template,
                    ByteOffsets = gameTimeOffsets.ToArray(),
                });
            }
            catch
            {
                sharedCb.Dispose();
                throw;
            }

            resolved[i] = WorldProgramConstantData.FromBuffer(sharedCb);
        }

        return resolved;
    }

    DynamicSceneBuffer GetOrCreateSceneBuffer(
        World? world,
        WorldProgramStage stage,
        WorldProgramConstantData cbData,
        int[] gameTimeOffsets)
    {
        WorldViewConstantPatch[] patches = cbData.ViewPatches.Count == 0
            ? []
            : gameTimeOffsets.Length == 0
                ? cbData.ViewPatches.ToArray()
                : cbData.ViewPatches.Where(static p => p.Semantic != WorldViewConstantSemantic.GameTime).ToArray();

        byte[] initialBytes = cbData.Bytes.ToArray();
        var key = new SceneConstantBufferKey(
            stage,
            initialBytes,
            cbData.ViewProjectionOffset,
            cbData.TransposeViewProjection,
            cbData.RenderTargetSizeOffset,
            patches,
            gameTimeOffsets);

        if (dynamicSceneBufferMap_.TryGetValue(key, out DynamicSceneBuffer? existing))
            return existing;

        byte[] backing = (byte[])initialBytes.Clone();
        if (hasAppliedFog_)
            T6CodeConstants.WriteFogConstants(backing, lastFog_);
        if (hasAppliedExposure_)
            T6CodeConstants.WriteHdrControl0(backing, lastExposureRemap_);

        var template = new WorldConstantBufferDescription(backing)
        {
            ViewProjectionOffset = cbData.ViewProjectionOffset,
            TransposeViewProjection = cbData.TransposeViewProjection,
            RenderTargetSizeOffset = cbData.RenderTargetSizeOffset,
            ViewPatches = patches,
        };

        WorldConstantBuffer? sharedCb = world?.CreateConstantBuffer(template);
        try
        {
            var entry = new DynamicSceneBuffer
            {
                Buffer = sharedCb,
                BackingBytes = backing,
                Template = template,
                GameTimeOffsets = gameTimeOffsets,
            };
            dynamicSceneBufferMap_.Add(key, entry);
            dynamicSceneBuffers_.Add(entry);
            return entry;
        }
        catch
        {
            sharedCb?.Dispose();
            throw;
        }
    }

    static int[] BuildSurfaceCellMap(XMemory mem, uint gfxWorld, uint surfaceCount)
    {
        if (surfaceCount == 0)
            return [];

        var cellBySurface = new int[surfaceCount];
        Array.Fill(cellBySurface, -1);

        int cellCount = mem.I32(gfxWorld + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
        uint cellsPtr = mem.U32(gfxWorld + L.GfxWorld.cells);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint sortedSurfIndexPtr = mem.U32(dpvs + L.GfxWorldDpvsStatic.sortedSurfIndex);
        if (cellCount <= 0 || cellsPtr == 0 || sortedSurfIndexPtr == 0)
            return cellBySurface;

        for (int c = 0; c < cellCount; ++c)
        {
            uint cell = checked(cellsPtr + (uint)c * L.GfxCell.Size);
            uint tree = mem.U32(cell + L.GfxCell.aabbTree);
            if (tree == 0)
                continue;

            int treeSurfCount = mem.U16(tree + L.GfxAabbTree.surfaceCount);
            uint firstSurf = mem.U16(tree + L.GfxAabbTree.startSurfIndex);
            for (int i = 0; i < treeSurfCount; ++i)
            {
                uint surfIdx = mem.U16(sortedSurfIndexPtr + (firstSurf + (uint)i) * 2);
                if (surfIdx < surfaceCount && cellBySurface[surfIdx] < 0)
                    cellBySurface[surfIdx] = c;
            }
        }

        return cellBySurface;
    }

    static int ComputeSpatialBucketClusterId(XMemory mem, uint surfAddr, float bucketSize = 1024f)
    {
        uint bounds = surfAddr + L.GfxSurface.bounds;
        float cx = 0.5f * (mem.F32(bounds) + mem.F32(bounds + 12));
        float cy = 0.5f * (mem.F32(bounds + 4) + mem.F32(bounds + 16));
        float cz = 0.5f * (mem.F32(bounds + 8) + mem.F32(bounds + 20));
        int bx = float.IsFinite(cx) ? Math.Clamp((int)MathF.Floor(cx / bucketSize), -512, 511) : 0;
        int by = float.IsFinite(cy) ? Math.Clamp((int)MathF.Floor(cy / bucketSize), -512, 511) : 0;
        int bz = float.IsFinite(cz) ? Math.Clamp((int)MathF.Floor(cz / bucketSize), -512, 511) : 0;
        int packed = ((bx + 512) & 0x3FF) | (((by + 512) & 0x3FF) << 10) | (((bz + 512) & 0x3FF) << 20);
        return -(packed + 1);
    }

    static bool SameBits(float a, float b) =>
        BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    static bool SameBits(Vector4 a, Vector4 b) =>
        SameBits(a.X, b.X) && SameBits(a.Y, b.Y) && SameBits(a.Z, b.Z) && SameBits(a.W, b.W);

    static bool SameFog(in T6ClientFog.Constants a, in T6ClientFog.Constants b) =>
        SameBits(a.FogColor, b.FogColor) &&
        SameBits(a.FogConsts, b.FogConsts) &&
        SameBits(a.FogConsts2, b.FogConsts2) &&
        SameBits(a.SunFogDirection, b.SunFogDirection) &&
        SameBits(a.SunFogColor, b.SunFogColor) &&
        SameBits(a.SunFog, b.SunFog);

    byte[] GetCachedVertexShader(T6UiMaterial material, int techniqueType, int passIndex, string shaderName)
    {
        string key = "vs:" + shaderName;
        if (!string.IsNullOrEmpty(shaderName) && shaderBytecodeCache_.TryGetValue(key, out byte[]? cached))
            return cached;
        byte[] bytes = material.VertexShaderProgram(techniqueType, passIndex)
            ?? throw new InvalidDataException($"Material '{material.Name}' t{techniqueType} p{passIndex} lacks vertex shader bytecode.");
        if (!string.IsNullOrEmpty(shaderName))
            shaderBytecodeCache_[key] = bytes;
        return bytes;
    }

    byte[] GetCachedPixelShader(T6UiMaterial material, int techniqueType, int passIndex, string shaderName)
    {
        string key = "ps:" + shaderName;
        if (!string.IsNullOrEmpty(shaderName) && shaderBytecodeCache_.TryGetValue(key, out byte[]? cached))
            return cached;
        byte[] bytes = material.PixelShaderProgram(techniqueType, passIndex)
            ?? throw new InvalidDataException($"Material '{material.Name}' t{techniqueType} p{passIndex} lacks pixel shader bytecode.");
        if (!string.IsNullOrEmpty(shaderName))
            shaderBytecodeCache_[key] = bytes;
        return bytes;
    }

    static void ReadPassShaderPointers(XMemory mem, uint materialPtr, int techniqueType, int passIndex, out uint vsPtr, out uint psPtr)
    {
        uint techSet = mem.U32(materialPtr + L.Material.field8_0x5c);
        uint technique = mem.U32(techSet + L.MaterialTechniqueSet.techniques + (uint)(techniqueType * 4));
        uint passAddr = technique + L.MaterialTechnique.passArray + (uint)(passIndex * L.MaterialPass.Size);
        vsPtr = mem.U32(passAddr + L.MaterialPass.vertexShader);
        psPtr = mem.U32(passAddr + L.MaterialPass.field2_0x8);
    }

    static PreparedTextureData DefaultFallbackForDimension(T6WorldCodeImages codeImages, WorldProgramTextureDimension dimension) =>
        dimension switch
        {
            WorldProgramTextureDimension.Texture2D => codeImages.BlackPrepared,
            WorldProgramTextureDimension.Cube => codeImages.DefaultCubeFallbackPrepared,
            WorldProgramTextureDimension.Texture3D => codeImages.ModelLightingPrepared,
            _ => throw new NotSupportedException($"Unsupported texture dimension {dimension}."),
        };

    static PreparedTextureData ResolveCodeSamplerTexture(
        T6WorldCodeImages codeImages,
        int codeSampler,
        string materialName,
        int techniqueType,
        int passIndex,
        int texReg) => codeSampler switch
        {
            0 => codeImages.BlackPrepared,
            1 or 17 or 32 or 33 => codeImages.WhitePrepared,
            2 => codeImages.IdentityNormalPrepared,
            3 => codeImages.ModelLightingPrepared,
            _ => throw new NotSupportedException(
                $"Material '{materialName}' t{techniqueType} p{passIndex} uses unsupported code pixel sampler {codeSampler} at t{texReg}."),
        };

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

    static void RecordRefusal(
        HashSet<uint> refusedSurfaces,
        List<string> refusalReasons,
        uint[] surfaceIndices,
        string message,
        Action<string>? log)
    {
        for (int i = 0; i < surfaceIndices.Length; ++i)
            refusedSurfaces.Add(surfaceIndices[i]);
        refusalReasons.Add(message);
        if (log is not null)
            log(message);
        else
            Console.Error.WriteLine($"[T6MaterialPrograms] {message}");
    }

    static string BuildVertexLayoutKey(T6VertexLayout layout)
    {
        var sb = new StringBuilder(128);
        sb.Append((int)layout.DeclType);
        sb.Append('|');
        for (int i = 0; i < layout.VertexStreams.Count; ++i)
        {
            if (i > 0) sb.Append(',');
            sb.Append(layout.VertexStreams[i].Stride);
            if (layout.VertexStreams[i].PerInstance) sb.Append('I');
        }
        sb.Append('|');
        for (int i = 0; i < layout.Attributes.Count; ++i)
        {
            WorldProgramVertexAttribute a = layout.Attributes[i];
            if (i > 0) sb.Append(';');
            sb.Append(a.Stream).Append(':').Append(a.Semantic).Append(':').Append(a.SemanticIndex)
              .Append(':').Append((int)a.Format).Append(':').Append(a.Offset);
        }
        return sb.ToString();
    }

    static string BuildSamplerKey(List<WorldProgramSamplerBinding> samplers)
    {
        var sb = new StringBuilder(96);
        for (int i = 0; i < samplers.Count; ++i)
        {
            WorldProgramSamplerBinding s = samplers[i];
            if (i > 0) sb.Append(';');
            sb.Append((int)s.Stage).Append(':').Append(s.ShaderRegister).Append(':')
              .Append((int)s.Filter).Append(':').Append((int)s.AddressU).Append(':')
              .Append((int)s.AddressV).Append(':').Append((int)s.AddressW).Append(':')
              .Append(s.MaxAnisotropy);
        }
        return sb.ToString();
    }

    static string BuildDefaultTexturesKey(List<PreparedTextureSlot> slots, WorldProgramConstantLayout[] constLayout)
    {
        var sb = new StringBuilder(128);
        for (int i = 0; i < slots.Count; ++i)
        {
            PreparedTextureSlot slot = slots[i];
            if (i > 0) sb.Append(';');
            sb.Append((int)slot.Stage).Append(':').Append(slot.ShaderRegister).Append(':');
            if (slot.ViewTextureKind is { } viewKind)
            {
                sb.Append(viewKind == T6WorldViewTextureKind.FloatZ ? "view:floatz" : "view:resolvedScene");
            }
            else
            {
                sb.Append((int)slot.DefaultTexture!.Dimension).Append(':').Append(slot.DefaultTexture.Name);
            }
        }
        sb.Append('|');
        for (int i = 0; i < constLayout.Length; ++i)
        {
            WorldProgramConstantLayout c = constLayout[i];
            if (i > 0) sb.Append(';');
            sb.Append((int)c.Stage).Append(':').Append(c.ShaderRegister).Append(':').Append(c.ByteCount);
        }
        return sb.ToString();
    }

    static WorldProgramBlendFactor DecodeBlendFactor(uint value) => value switch
    {
        0 or 1 => WorldProgramBlendFactor.Zero,
        2 => WorldProgramBlendFactor.One,
        3 => WorldProgramBlendFactor.SourceColor,
        4 => WorldProgramBlendFactor.InverseSourceColor,
        5 => WorldProgramBlendFactor.SourceAlpha,
        6 => WorldProgramBlendFactor.InverseSourceAlpha,
        7 => WorldProgramBlendFactor.DestinationAlpha,
        8 => WorldProgramBlendFactor.InverseDestinationAlpha,
        9 => WorldProgramBlendFactor.DestinationColor,
        10 => WorldProgramBlendFactor.InverseDestinationColor,
        _ => throw new InvalidDataException($"Invalid retail blend factor {value}."),
    };

    static WorldProgramBlendOperation DecodeBlendOperation(uint value) => value switch
    {
        0 or 1 => WorldProgramBlendOperation.Add,
        2 => WorldProgramBlendOperation.Subtract,
        3 => WorldProgramBlendOperation.ReverseSubtract,
        4 => WorldProgramBlendOperation.Minimum,
        5 => WorldProgramBlendOperation.Maximum,
        _ => throw new InvalidDataException($"Invalid retail blend operation {value}."),
    };

    static WorldProgramCompare DecodeD3dComparisonFunc(uint func) => func switch
    {
        1u => WorldProgramCompare.Never,
        2u => WorldProgramCompare.Less,
        3u => WorldProgramCompare.Equal,
        4u => WorldProgramCompare.LessEqual,
        5u => WorldProgramCompare.Greater,
        6u => WorldProgramCompare.NotEqual,
        7u => WorldProgramCompare.GreaterEqual,
        8u => WorldProgramCompare.Always,
        _ => throw new InvalidDataException($"Invalid retail D3D11 comparison function {func}."),
    };

    static WorldProgramCompare MirrorReversedZCompare(WorldProgramCompare reversedZ) => reversedZ switch
    {
        WorldProgramCompare.GreaterEqual => WorldProgramCompare.LessEqual,
        WorldProgramCompare.Greater => WorldProgramCompare.Less,
        WorldProgramCompare.LessEqual => WorldProgramCompare.GreaterEqual,
        WorldProgramCompare.Less => WorldProgramCompare.Greater,
        _ => reversedZ,
    };
}
