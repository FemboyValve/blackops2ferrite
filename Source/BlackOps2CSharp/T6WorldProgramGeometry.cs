using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>One parsed DXBC vertex shader input signature (<c>ISGN</c>/<c>ISG1</c>) element.</summary>
internal readonly record struct T6VertexShaderInput(
    string SemanticName,
    uint SemanticIndex,
    uint SystemValueType,
    uint ComponentType,
    uint Register,
    byte Mask)
{
    public bool IsSystemValue =>
        SystemValueType != 0 || SemanticName.StartsWith("SV_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Resolved Ferrite vertex input layout for a retail T6 <see cref="T6VertexDeclType"/> and
/// <see cref="T6VertexDeclaration"/>. Active retail streams (<c>0, 1, 2</c>) are compacted into contiguous
/// Ferrite input slots (<c>0, 1, ...</c>) so <see cref="WorldIndexedGeometryDescription.AdditionalVertices"/>
/// never contains empty placeholder streams (for example, <see cref="T6VertexDeclType.PackedLmapVc"/> maps
/// retail stream 0 -&gt; slot 0 [32 B] and retail stream 2 -&gt; slot 1 [4 B]).
/// </summary>
internal sealed class T6VertexLayout
{
    public required T6VertexDeclType DeclType { get; init; }
    public required IReadOnlyList<WorldProgramVertexAttribute> Attributes { get; init; }
    public required IReadOnlyList<WorldProgramVertexStream> VertexStreams { get; init; }
    /// <summary>Retail byte strides indexed by retail stream index (<c>[stride0, stride1, stride2]</c>).</summary>
    public required int[] RetailStreamStrides { get; init; }
    /// <summary>Maps retail stream index (<c>0..2</c>) to compacted Ferrite slot index, or <c>-1</c> if unused.</summary>
    public required int[] RetailToFerriteSlot { get; init; }
    public int VertexStride => VertexStreams.Count > 0 ? VertexStreams[0].Stride : 0;
    public bool UsesRetailStream1 => RetailStreamStrides.Length > 1 && RetailStreamStrides[1] > 0;
    public bool UsesRetailStream2 => RetailStreamStrides.Length > 2 && RetailStreamStrides[2] > 0;
}

/// <summary>Retail BSP batching key for <see cref="T6WorldProgramGeometry"/>.</summary>
internal readonly record struct BspSurfaceBatchKey(
    uint MaterialPtr,
    int Technique,
    byte LightmapIndex,
    byte ReflectionProbeIndex,
    byte WorldVertFormat,
    int CellOrClusterId = -1);

/// <summary>Raw slice descriptor for one BSP <c>GfxSurface</c> inside <c>GfxWorldDraw</c>.</summary>
internal readonly record struct BspSurfaceSlice(
    int VertexDataOffset0,
    int VertexDataOffset1,
    int BaseIndex,
    int TriCount,
    ushort VertexCount = 0);

/// <summary>
/// Pure CPU-side vertex/index buffer payload ready for headless inspection or GPU upload via
/// <see cref="T6WorldProgramGeometry.CreateIndexedGeometry"/>.
/// </summary>
internal sealed class WorldGeometryBufferData
{
    public required T6VertexDeclType DeclType { get; init; }
    /// <summary>Retail stream 0 bytes (<c>GfxWorldDraw.vd0</c> or <c>XSurface.verts0</c>).</summary>
    public required byte[] Stream0 { get; init; }
    /// <summary>Retail stream 1 bytes (<c>GfxWorldDraw.vd1</c> for BSP <c>worldVertFormat &gt;= 1</c>, empty otherwise).</summary>
    public byte[] Stream1 { get; init; } = [];
    /// <summary>Retail stream 2 bytes (per-instance <c>lmapVertexColors</c> <c>RGBA8</c> for <see cref="T6VertexDeclType.PackedLmapVc"/>, empty otherwise).</summary>
    public byte[] Stream2 { get; init; } = [];
    /// <summary>Triangle list indices promoted from retail <c>ushort</c> to <c>uint</c> (<c>UInt32</c>).</summary>
    public required uint[] IndicesUInt32 { get; init; }
    /// <summary>Retail byte strides <c>[stride0, stride1, stride2]</c>.</summary>
    public required int[] Strides { get; init; }
    /// <summary>Compacted Ferrite stream descriptors matching <see cref="T6VertexLayout.VertexStreams"/>.</summary>
    public required IReadOnlyList<WorldProgramVertexStream> VertexStreams { get; init; }
    /// <summary>Optional vertex attributes associated with this geometry buffer.</summary>
    public IReadOnlyList<WorldProgramVertexAttribute> Attributes { get; init; } = [];
    public required Vector3 BoundsMin { get; init; }
    public required Vector3 BoundsMax { get; init; }
    public int VertexCount => Strides.Length > 0 && Strides[0] > 0 ? Stream0.Length / Strides[0] : 0;
}

/// <summary>One batched BSP geometry slice sharing a <see cref="BspSurfaceBatchKey"/>.</summary>
internal sealed record BspSurfaceBatch(
    BspSurfaceBatchKey Key,
    uint[] SurfaceIndices,
    WorldGeometryBufferData Geometry);

/// <summary>
/// Retail T6 world &amp; static-model raw geometry extraction and vertex input-layout builder (<c>B4</c>).
/// Supports DX12, Vulkan, and Metal via Ferrite's backend-neutral <see cref="WorldProgramVertexAttribute"/>
/// and <see cref="WorldIndexedGeometry"/> abstractions.
/// </summary>
internal static class T6WorldProgramGeometry
{
    /// <summary><c>MaterialPass.materialType</c> value that selects <see cref="T6VertexDeclType.PackedLmapVc"/> on static models.</summary>
    internal const byte MaterialTypePackedLmapVc = 3;

    /// <summary><c>GfxPackedVertex</c> byte stride (<c>32 B</c>).</summary>
    internal const int PackedVertexStride = L.GfxPackedVertex.Size;

    /// <summary>Per-instance <c>GfxStaticModelLmapVertexInfo.lmapVertexColors</c> <c>RGBA8</c> byte stride (<c>4 B</c>).</summary>
    internal const int LmapVertexColorStride = 4;

    /// <summary><c>XSurface.flags</c> bit 0: quantized vertex stream (<c>verts0</c> absent).</summary>
    internal const ushort XSurfaceQuantizedFlag = 0x1;

    /// <summary>Maximum retail <c>MaterialTechniqueSet.worldVertFormat</c> index (<c>PackedWorld .. PackedWorldT4N2</c>).</summary>
    internal const byte MaxWorldVertFormat = 11;

    readonly struct VertexLayoutCacheKey : IEquatable<VertexLayoutCacheKey>
    {
        readonly T6VertexDeclType declType_;
        readonly (byte Source, byte Dest)[] routing_;
        readonly byte[] vertexShaderDxbc_;
        readonly int hashCode_;

        public VertexLayoutCacheKey(
            T6VertexDeclType declType,
            (byte Source, byte Dest)[] routing,
            byte[] vertexShaderDxbc)
        {
            declType_ = declType;
            routing_ = routing;
            vertexShaderDxbc_ = vertexShaderDxbc;

            var hc = new HashCode();
            hc.Add(declType);
            hc.Add(routing.Length);
            for (int i = 0; i < routing.Length; ++i)
            {
                hc.Add(routing[i].Source);
                hc.Add(routing[i].Dest);
            }
            hc.Add(vertexShaderDxbc.Length);
            hc.AddBytes(vertexShaderDxbc);
            hashCode_ = hc.ToHashCode();
        }

        public VertexLayoutCacheKey CloneArrays() =>
            new(declType_, ((byte Source, byte Dest)[])routing_.Clone(), (byte[])vertexShaderDxbc_.Clone());

        public bool Equals(VertexLayoutCacheKey other)
        {
            if (hashCode_ != other.hashCode_ || declType_ != other.declType_)
                return false;
            if (!ReferenceEquals(routing_, other.routing_) && !routing_.AsSpan().SequenceEqual(other.routing_))
                return false;
            if (!ReferenceEquals(vertexShaderDxbc_, other.vertexShaderDxbc_) && !vertexShaderDxbc_.AsSpan().SequenceEqual(other.vertexShaderDxbc_))
                return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is VertexLayoutCacheKey other && Equals(other);
        public override int GetHashCode() => hashCode_;
    }

    static readonly ConcurrentDictionary<VertexLayoutCacheKey, T6VertexLayout> VertexLayoutCache = new();

    /// <summary>Resolves a BSP <c>MaterialTechniqueSet.worldVertFormat</c> (<c>0..11</c>) to its <see cref="T6VertexDeclType"/>.</summary>
    internal static T6VertexDeclType ResolveBspDeclType(byte worldVertFormat)
    {
        if (worldVertFormat > MaxWorldVertFormat)
            throw new InvalidDataException($"Unsupported BSP worldVertFormat {worldVertFormat} (expected 0..{MaxWorldVertFormat}).");
        return (T6VertexDeclType)((int)T6VertexDeclType.PackedWorld + worldVertFormat);
    }

    /// <summary>Resolves a static-model <c>MaterialPass.materialType</c> to <see cref="T6VertexDeclType.Packed"/> or <see cref="T6VertexDeclType.PackedLmapVc"/>.</summary>
    internal static T6VertexDeclType ResolveStaticModelDeclType(byte materialType) =>
        materialType == MaterialTypePackedLmapVc ? T6VertexDeclType.PackedLmapVc : T6VertexDeclType.Packed;

    /// <summary>Returns the retail byte strides <c>[stride0, stride1, stride2]</c> for <paramref name="declType"/>.</summary>
    internal static int[] GetRetailStreamStrides(T6VertexDeclType declType)
    {
        int idx = (int)declType;
        if (idx < 0 || idx >= (int)T6VertexDeclType.Count)
            throw new ArgumentOutOfRangeException(nameof(declType), declType, "Invalid T6VertexDeclType.");

        if (declType is >= T6VertexDeclType.World and <= T6VertexDeclType.PackedWorldT4N2)
            return [T6ShaderTables.WorldVertexDataStride0[idx], T6ShaderTables.WorldVertexDataStride1[idx], 0];

        return declType switch
        {
            T6VertexDeclType.Generic => [32, 0, 0],
            T6VertexDeclType.Packed => [PackedVertexStride, 0, 0],
            T6VertexDeclType.PackedLmapVc => [PackedVertexStride, 0, LmapVertexColorStride],
            T6VertexDeclType.PosTex => [20, 0, 0],
            T6VertexDeclType.ParticleCloud => [8, 0, 0],
            T6VertexDeclType.PosColor => [16, 0, 0],
            T6VertexDeclType.PosFp16Tex => [16, 0, 0],
            _ => throw new InvalidDataException($"Unsupported T6VertexDeclType {declType}."),
        };
    }

    /// <summary>Maps a retail DXGI vertex format enum value to <see cref="WorldProgramFormat"/>.</summary>
    internal static WorldProgramFormat MapDxgiVertexFormat(byte dxgiFormat) => dxgiFormat switch
    {
        2 => WorldProgramFormat.Float4,    // DXGI_FORMAT_R32G32B32A32_FLOAT
        6 => WorldProgramFormat.Float3,    // DXGI_FORMAT_R32G32B32_FLOAT
        10 => WorldProgramFormat.Half4,    // DXGI_FORMAT_R16G16B16A16_FLOAT
        16 => WorldProgramFormat.Float2,   // DXGI_FORMAT_R32G32_FLOAT
        24 => WorldProgramFormat.Rgb10A2,  // DXGI_FORMAT_R10G10B10A2_UNORM
        28 => WorldProgramFormat.Rgba8,    // DXGI_FORMAT_R8G8B8A8_UNORM
        34 => WorldProgramFormat.Half2,    // DXGI_FORMAT_R16G16_FLOAT
        35 => WorldProgramFormat.Unorm16x2,// DXGI_FORMAT_R16G16_UNORM
        41 => WorldProgramFormat.Float1,   // DXGI_FORMAT_R32_FLOAT
        42 => WorldProgramFormat.UInt1,    // DXGI_FORMAT_R32_UINT
        _ => throw new InvalidDataException($"Unsupported retail DXGI vertex format {dxgiFormat}."),
    };

    /// <summary>Returns the element byte size for a vertex <see cref="WorldProgramFormat"/>.</summary>
    internal static int VertexFormatByteSize(WorldProgramFormat format) => format switch
    {
        WorldProgramFormat.Float1 or WorldProgramFormat.UInt1 or WorldProgramFormat.Rgba8 or
            WorldProgramFormat.Rgba8Srgb or WorldProgramFormat.Rgb10A2 or WorldProgramFormat.Half2 or
            WorldProgramFormat.Unorm16x2 => 4,
        WorldProgramFormat.Float2 or WorldProgramFormat.Half4 => 8,
        WorldProgramFormat.Float3 => 12,
        WorldProgramFormat.Float4 => 16,
        _ => throw new InvalidDataException($"Format {format} is not a valid vertex attribute format."),
    };

    // =========================================================================
    // 1. Bounded DXBC ISGN / ISG1 Parser & Vertex Layout Builder
    // =========================================================================

    /// <summary>Parses all input signature elements from a DXBC vertex shader's <c>ISGN</c> (or <c>ISG1</c>) chunk.</summary>
    internal static T6VertexShaderInput[] ParseVertexShaderInputs(ReadOnlySpan<byte> dxbc)
    {
        if (dxbc.Length < 32 || !dxbc[..4].SequenceEqual("DXBC"u8))
            throw new InvalidDataException("T6 vertex shader requires a valid DXBC container.");
        uint totalSize = ReadSpanU32(dxbc, 24, "Truncated T6 DXBC header.");
        uint chunkCount = ReadSpanU32(dxbc, 28, "Truncated T6 DXBC header.");
        if (totalSize != (uint)dxbc.Length || chunkCount > 64)
            throw new InvalidDataException($"Invalid T6 DXBC container (size={totalSize}, actual={dxbc.Length}, chunks={chunkCount}).");

        int chunkStart = -1;
        int chunkLength = 0;
        bool isIsg1 = false;
        for (int i = 0; i < chunkCount; ++i)
        {
            int chunkOffset = checked((int)ReadSpanU32(dxbc, 32 + i * 4, "Truncated T6 DXBC chunk table."));
            if (chunkOffset < 0 || chunkOffset > dxbc.Length - 8)
                throw new InvalidDataException("T6 DXBC chunk header outside container.");
            int size = checked((int)ReadSpanU32(dxbc, chunkOffset + 4, "Truncated T6 DXBC chunk header."));
            if (size < 0 || size > dxbc.Length - chunkOffset - 8)
                throw new InvalidDataException("T6 DXBC chunk payload exceeds container.");
            ReadOnlySpan<byte> tag = dxbc.Slice(chunkOffset, 4);
            if (tag.SequenceEqual("ISGN"u8))
            {
                chunkStart = chunkOffset + 8;
                chunkLength = size;
                isIsg1 = false;
                break;
            }
            if (tag.SequenceEqual("ISG1"u8))
            {
                chunkStart = chunkOffset + 8;
                chunkLength = size;
                isIsg1 = true;
            }
        }

        if (chunkStart < 0 || chunkLength < 8)
            throw new InvalidDataException("T6 DXBC vertex shader lacks a valid ISGN/ISG1 chunk.");

        ReadOnlySpan<byte> chunk = dxbc.Slice(chunkStart, chunkLength);
        uint count = ReadSpanU32(chunk, 0, "Truncated T6 ISGN header.");
        int elemStride = isIsg1 ? 32 : 24;
        if (count > 64 || (long)8 + (long)count * elemStride > chunk.Length)
            throw new InvalidDataException($"T6 ISGN element count {count} exceeds chunk length {chunk.Length}.");

        var result = new T6VertexShaderInput[count];
        for (int i = 0; i < count; ++i)
        {
            int e = 8 + i * elemStride;
            int fieldBase = isIsg1 ? e + 4 : e;
            uint nameOffset = ReadSpanU32(chunk, fieldBase, "T6 ISGN name offset out of bounds.");
            uint semanticIndex = ReadSpanU32(chunk, fieldBase + 4, "T6 ISGN semantic index out of bounds.");
            uint systemValue = ReadSpanU32(chunk, fieldBase + 8, "T6 ISGN system value out of bounds.");
            uint componentType = ReadSpanU32(chunk, fieldBase + 12, "T6 ISGN component type out of bounds.");
            uint register = ReadSpanU32(chunk, fieldBase + 16, "T6 ISGN register out of bounds.");
            byte mask = chunk[fieldBase + 20];
            string semanticName = ReadChunkCString(chunk, nameOffset);
            result[i] = new T6VertexShaderInput(semanticName, semanticIndex, systemValue, componentType, register, mask);
        }
        return result;
    }

    /// <summary>Builds and validates a <see cref="T6VertexLayout"/> for a static-model pass (<paramref name="materialType"/>).</summary>
    internal static T6VertexLayout BuildStaticModelVertexLayout(
        T6VertexDeclaration vertexDecl,
        byte materialType,
        ReadOnlySpan<byte> vertexShaderDxbc) =>
        BuildVertexLayout(vertexDecl, ResolveStaticModelDeclType(materialType), vertexShaderDxbc);

    /// <summary>Builds and validates a <see cref="T6VertexLayout"/> for a BSP surface pass (<paramref name="worldVertFormat"/>).</summary>
    internal static T6VertexLayout BuildBspVertexLayout(
        T6VertexDeclaration vertexDecl,
        byte worldVertFormat,
        ReadOnlySpan<byte> vertexShaderDxbc) =>
        BuildVertexLayout(vertexDecl, ResolveBspDeclType(worldVertFormat), vertexShaderDxbc);

    /// <summary>
    /// Builds (or returns a thread-safe cached) <see cref="T6VertexLayout"/> from <paramref name="vertexDecl"/>,
    /// <paramref name="declType"/>, and <paramref name="vertexShaderDxbc"/> (<c>ISGN</c>), avoiding redundant
    /// DXBC <c>ISGN</c> parsing across passes.
    /// </summary>
    internal static T6VertexLayout BuildVertexLayout(
        T6VertexDeclaration vertexDecl,
        T6VertexDeclType declType,
        byte[] vertexShaderDxbc)
    {
        ArgumentNullException.ThrowIfNull(vertexDecl);
        ArgumentNullException.ThrowIfNull(vertexShaderDxbc);
        var lookupKey = new VertexLayoutCacheKey(declType, vertexDecl.Routing, vertexShaderDxbc);
        if (VertexLayoutCache.TryGetValue(lookupKey, out T6VertexLayout? cached))
            return cached;

        T6VertexLayout built = BuildVertexLayout(vertexDecl.Routing, declType, vertexShaderDxbc.AsSpan());
        return VertexLayoutCache.GetOrAdd(lookupKey.CloneArrays(), built);
    }

    /// <summary>
    /// Builds and validates a <see cref="T6VertexLayout"/> from <paramref name="vertexDecl"/>,
    /// <paramref name="declType"/>, and <paramref name="vertexShaderDxbc"/> (<c>ISGN</c>).
    /// </summary>
    internal static T6VertexLayout BuildVertexLayout(
        T6VertexDeclaration vertexDecl,
        T6VertexDeclType declType,
        ReadOnlySpan<byte> vertexShaderDxbc)
    {
        ArgumentNullException.ThrowIfNull(vertexDecl);
        return BuildVertexLayout(vertexDecl.Routing, declType, vertexShaderDxbc);
    }

    /// <summary>
    /// Builds and validates a <see cref="T6VertexLayout"/> from raw routing pairs, <paramref name="declType"/>,
    /// and <paramref name="vertexShaderDxbc"/> (<c>ISGN</c>).
    /// </summary>
    internal static T6VertexLayout BuildVertexLayout(
        ReadOnlySpan<(byte Source, byte Dest)> routing,
        T6VertexDeclType declType,
        ReadOnlySpan<byte> vertexShaderDxbc)
    {
        int declIndex = (int)declType;
        if (declIndex < 0 || declIndex >= T6ShaderTables.StreamSourceInfo.Length)
            throw new ArgumentOutOfRangeException(nameof(declType), declType, "Invalid T6VertexDeclType.");

        int[] retailStrides = GetRetailStreamStrides(declType);
        BuildCompactedStreams(retailStrides, out WorldProgramVertexStream[] vertexStreams, out int[] retailToFerrite);

        T6StreamSourceInfo[] sourceRow = T6ShaderTables.StreamSourceInfo[declIndex];
        var attributes = new List<WorldProgramVertexAttribute>(routing.Length);
        var routedSemantics = new HashSet<(string Semantic, int Index)>();

        for (int i = 0; i < routing.Length; ++i)
        {
            var (source, dest) = routing[i];
            if (source >= sourceRow.Length)
                throw new InvalidDataException($"Vertex routing entry {i} has source {source} >= {sourceRow.Length} for {declType}.");
            if (dest >= T6ShaderTables.StreamDestInfo.Length)
                throw new InvalidDataException($"Vertex routing entry {i} has dest {dest} >= {T6ShaderTables.StreamDestInfo.Length} for {declType}.");

            T6StreamSourceInfo srcInfo = sourceRow[source];
            if (srcInfo.Stream == 0xff)
                throw new InvalidDataException($"Vertex routing entry {i} (source={source}, dest={dest}) maps to invalid stream 0xFF for {declType}.");
            if (srcInfo.Stream == 0xfe)
                continue; // optional/omitted source; verified below against VS ISGN

            if (srcInfo.Stream >= retailToFerrite.Length || retailToFerrite[srcInfo.Stream] < 0)
                throw new InvalidDataException($"Vertex routing entry {i} references unconfigured retail stream {srcInfo.Stream} for {declType}.");

            WorldProgramFormat format = MapDxgiVertexFormat(srcInfo.DxgiFormat);
            int elemBytes = VertexFormatByteSize(format);
            int streamStride = retailStrides[srcInfo.Stream];
            if (srcInfo.Offset + elemBytes > streamStride)
            {
                throw new InvalidDataException(
                    $"Vertex attribute (source={source}, dest={dest}, format={format}) at +{srcInfo.Offset}..{srcInfo.Offset + elemBytes} exceeds retail stream {srcInfo.Stream} stride {streamStride} for {declType}.");
            }

            T6StreamDestInfo destInfo = T6ShaderTables.StreamDestInfo[dest];
            int ferriteSlot = retailToFerrite[srcInfo.Stream];
            var attr = new WorldProgramVertexAttribute(destInfo.SemanticName, destInfo.SemanticIndex, format, srcInfo.Offset)
            {
                Stream = ferriteSlot,
            };
            attributes.Add(attr);
            routedSemantics.Add((destInfo.SemanticName.ToUpperInvariant(), destInfo.SemanticIndex));
        }

        // Validate every non-system-value VS ISGN input is matched by a routed attribute.
        T6VertexShaderInput[] vsInputs = ParseVertexShaderInputs(vertexShaderDxbc);
        List<string>? missing = null;
        foreach (T6VertexShaderInput input in vsInputs)
        {
            if (input.IsSystemValue)
                continue;
            if (!routedSemantics.Contains((input.SemanticName.ToUpperInvariant(), checked((int)input.SemanticIndex))))
                (missing ??= []).Add($"{input.SemanticName}{input.SemanticIndex}");
        }
        if (missing is { Count: > 0 })
        {
            throw new InvalidDataException(
                $"Vertex layout for {declType} is missing VS ISGN input(s): [{string.Join(", ", missing)}].");
        }

        return new T6VertexLayout
        {
            DeclType = declType,
            Attributes = attributes,
            VertexStreams = vertexStreams,
            RetailStreamStrides = retailStrides,
            RetailToFerriteSlot = retailToFerrite,
        };
    }

    /// <summary>Convenience wrapper returning only the validated <see cref="WorldProgramVertexAttribute"/> list.</summary>
    internal static IReadOnlyList<WorldProgramVertexAttribute> BuildVertexAttributes(
        T6VertexDeclaration vertexDecl,
        T6VertexDeclType declType,
        ReadOnlySpan<byte> vertexShaderDxbc) =>
        BuildVertexLayout(vertexDecl, declType, vertexShaderDxbc).Attributes;

    // =========================================================================
    // 2. BSP World Geometry Extraction & Surface Batching
    // =========================================================================

    /// <summary>
    /// Extracts raw <c>GfxWorldDraw.vd0</c> / <c>vd1</c> vertex bytes, promotes <c>ushort</c> indices to
    /// <c>UInt32</c>, and computes world-space AABB bounds for one or more BSP surfaces sharing
    /// <paramref name="worldVertFormat"/>.
    /// </summary>
    internal static WorldGeometryBufferData ExtractBspGeometry(
        XMemory memory,
        uint gfxWorld,
        ReadOnlySpan<uint> surfaceIndices,
        byte worldVertFormat,
        IReadOnlyList<WorldProgramVertexAttribute>? attributes = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (surfaceIndices.IsEmpty)
            throw new ArgumentException("At least one BSP surface index is required.", nameof(surfaceIndices));

        T6VertexDeclType declType = ResolveBspDeclType(worldVertFormat);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint draw = gfxWorld + L.GfxWorld.draw;
        uint totalSurfaces = memory.U32(gfxWorld + L.GfxWorld.surfaceCount);
        uint surfacesPtr = memory.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        if (surfacesPtr == 0)
            throw new InvalidDataException("GfxWorld.dpvs.surfaces is null.");

        uint vd0Ptr = memory.U32(draw + L.GfxWorldDraw.vd0 + L.GfxWorldVertexData0.data);
        int vd0Size = checked((int)memory.U32(draw + L.GfxWorldDraw.vertexDataSize0));
        uint vd1Ptr = memory.U32(draw + L.GfxWorldDraw.vd1 + L.GfxWorldVertexData1.data);
        int vd1Size = checked((int)memory.U32(draw + L.GfxWorldDraw.vertexDataSize1));
        uint indicesPtr = memory.U32(draw + L.GfxWorldDraw.indices);
        int indexCount = checked((int)memory.U32(draw + L.GfxWorldDraw.indexCount));

        if (vd0Ptr == 0 || vd0Size <= 0)
            throw new InvalidDataException("GfxWorldDraw.vd0 is empty.");
        if (indicesPtr == 0 || indexCount <= 0)
            throw new InvalidDataException("GfxWorldDraw.indices is empty.");

        int[] retailStrides = GetRetailStreamStrides(declType);
        if (retailStrides[1] > 0 && (vd1Ptr == 0 || vd1Size <= 0))
            throw new InvalidDataException($"BSP {declType} requires GfxWorldDraw.vd1 (stride {retailStrides[1]}), but vd1 is empty.");

        var slices = new BspSurfaceSlice[surfaceIndices.Length];
        for (int i = 0; i < surfaceIndices.Length; ++i)
        {
            uint s = surfaceIndices[i];
            if (s >= totalSurfaces)
                throw new InvalidDataException($"BSP surface index {s} >= totalSurfaces {totalSurfaces}.");
            uint tris = surfacesPtr + s * L.GfxSurface.Size + L.GfxSurface.tris;
            slices[i] = new BspSurfaceSlice(
                VertexDataOffset0: memory.I32(tris + L.srfTriangles_t.vertexDataOffset0),
                VertexDataOffset1: memory.I32(tris + L.srfTriangles_t.vertexDataOffset1),
                BaseIndex: memory.I32(tris + L.srfTriangles_t.baseIndex),
                TriCount: memory.U16(tris + L.srfTriangles_t.triCount),
                VertexCount: memory.U16(tris + L.srfTriangles_t.vertexCount));
        }

        ReadOnlySpan<byte> vd0 = memory.Span(vd0Ptr, vd0Size);
        ReadOnlySpan<byte> vd1 = retailStrides[1] > 0 ? memory.Span(vd1Ptr, vd1Size) : ReadOnlySpan<byte>.Empty;
        ReadOnlySpan<byte> indexBytes = memory.Span(indicesPtr, checked(indexCount * 2));

        return ExtractBspGeometryFromRawBuffers(vd0, vd1, indexBytes, slices, declType, attributes);
    }

    /// <summary>
    /// Groups <paramref name="surfaces"/> by <see cref="BspSurfaceBatchKey"/> (preserving deterministic first-seen
    /// order) and extracts one <see cref="BspSurfaceBatch"/> per unique key.
    /// </summary>
    internal static List<BspSurfaceBatch> BatchBspSurfaces(
        XMemory memory,
        uint gfxWorld,
        IEnumerable<(BspSurfaceBatchKey Key, uint SurfaceIndex)> surfaces)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(surfaces);

        var groups = new Dictionary<BspSurfaceBatchKey, List<uint>>();
        var order = new List<BspSurfaceBatchKey>();
        foreach (var (key, surfIdx) in surfaces)
        {
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
                order.Add(key);
            }
            list.Add(surfIdx);
        }

        var batches = new List<BspSurfaceBatch>(order.Count);
        foreach (BspSurfaceBatchKey key in order)
        {
            uint[] indices = groups[key].ToArray();
            WorldGeometryBufferData geom = ExtractBspGeometry(memory, gfxWorld, indices, key.WorldVertFormat);
            batches.Add(new BspSurfaceBatch(key, indices, geom));
        }
        return batches;
    }

    /// <summary>
    /// Pure raw-buffer BSP extractor (usable both from <see cref="ExtractBspGeometry"/> and headless unit tests).
    /// </summary>
    internal static WorldGeometryBufferData ExtractBspGeometryFromRawBuffers(
        ReadOnlySpan<byte> vd0,
        ReadOnlySpan<byte> vd1,
        ReadOnlySpan<byte> indexBytesU16,
        ReadOnlySpan<BspSurfaceSlice> slices,
        T6VertexDeclType declType,
        IReadOnlyList<WorldProgramVertexAttribute>? attributes = null)
    {
        if (declType is < T6VertexDeclType.World or > T6VertexDeclType.PackedWorldT4N2)
            throw new ArgumentOutOfRangeException(nameof(declType), declType, "Expected a BSP world vertex decl type.");
        if (slices.IsEmpty)
            throw new ArgumentException("At least one BSP surface slice is required.", nameof(slices));
        if ((indexBytesU16.Length & 1) != 0)
            throw new InvalidDataException($"BSP index buffer length {indexBytesU16.Length} is not a multiple of 2.");

        int indexCount = indexBytesU16.Length / 2;
        int[] retailStrides = GetRetailStreamStrides(declType);
        int stride0 = retailStrides[0];
        int stride1 = retailStrides[1];
        BuildCompactedStreams(retailStrides, out WorldProgramVertexStream[] vertexStreams, out _);

        int totalIndices = 0;
        for (int s = 0; s < slices.Length; ++s)
        {
            BspSurfaceSlice slice = slices[s];
            if (slice.TriCount <= 0)
                throw new InvalidDataException($"BSP surface slice {s} has non-positive triCount {slice.TriCount}.");
            if (slice.VertexDataOffset0 < 0)
                throw new InvalidDataException($"BSP surface slice {s} has negative vertexDataOffset0 {slice.VertexDataOffset0}.");
            if (stride1 > 0 && slice.VertexDataOffset1 < 0)
                throw new InvalidDataException($"BSP surface slice {s} has negative vertexDataOffset1 {slice.VertexDataOffset1}.");
            if (slice.BaseIndex < 0 || (ulong)slice.BaseIndex + (ulong)slice.TriCount * 3 > (ulong)indexCount)
                throw new InvalidDataException($"BSP surface slice {s}: index range {slice.BaseIndex}+{slice.TriCount * 3} exceeds indexCount {indexCount}.");
            totalIndices = checked(totalIndices + slice.TriCount * 3);
        }

        var indicesOut = new uint[totalIndices];
        var stream0Out = new List<byte>(Math.Min(totalIndices, 65536) * stride0);
        var stream1Out = stride1 > 0 ? new List<byte>(Math.Min(totalIndices, 65536) * stride1) : null;
        var remap = new Dictionary<(int Off0, int Off1, ushort Local), uint>();

        Vector3 boundsMin = new(float.PositiveInfinity);
        Vector3 boundsMax = new(float.NegativeInfinity);
        int outIdx = 0;

        for (int s = 0; s < slices.Length; ++s)
        {
            BspSurfaceSlice slice = slices[s];
            int sliceIndexCount = slice.TriCount * 3;
            int effOff1 = stride1 > 0 ? slice.VertexDataOffset1 : 0;

            for (int i = 0; i < sliceIndexCount; ++i)
            {
                ushort local = BinaryPrimitives.ReadUInt16LittleEndian(indexBytesU16.Slice((slice.BaseIndex + i) * 2, 2));
                var key = (slice.VertexDataOffset0, effOff1, local);
                if (!remap.TryGetValue(key, out uint remapped))
                {
                    ulong byteOff0 = (ulong)slice.VertexDataOffset0 + (ulong)local * (ulong)stride0;
                    if (byteOff0 + (ulong)stride0 > (ulong)vd0.Length)
                        throw new InvalidDataException($"BSP surface slice {s}: vertex {local} at vd0+{byteOff0} (stride {stride0}) exceeds vd0 length {vd0.Length}.");

                    ReadOnlySpan<byte> v0 = vd0.Slice((int)byteOff0, stride0);
                    if (stride1 > 0)
                    {
                        ulong byteOff1 = (ulong)slice.VertexDataOffset1 + (ulong)local * (ulong)stride1;
                        if (byteOff1 + (ulong)stride1 > (ulong)vd1.Length)
                            throw new InvalidDataException($"BSP surface slice {s}: vertex {local} at vd1+{byteOff1} (stride {stride1}) exceeds vd1 length {vd1.Length}.");
                        stream1Out!.AddRange(vd1.Slice((int)byteOff1, stride1));
                    }

                    remapped = (uint)(stream0Out.Count / stride0);
                    stream0Out.AddRange(v0);
                    ExpandBoundsFromXyz(v0, ref boundsMin, ref boundsMax);
                    remap.Add(key, remapped);
                }
                indicesOut[outIdx++] = remapped;
            }
        }

        return new WorldGeometryBufferData
        {
            DeclType = declType,
            Stream0 = stream0Out.ToArray(),
            Stream1 = stream1Out is null ? [] : stream1Out.ToArray(),
            Stream2 = [],
            IndicesUInt32 = indicesOut,
            Strides = retailStrides,
            VertexStreams = vertexStreams,
            Attributes = attributes ?? [],
            BoundsMin = boundsMin,
            BoundsMax = boundsMax,
        };
    }

    // =========================================================================
    // 3. Static-Model XSurface Extraction (+ Stream 2 PackedLmapVc Vertex Colors)
    // =========================================================================

    /// <summary>
    /// Extracts raw <c>XSurface.verts0</c> (<c>32 B</c> <c>GfxPackedVertex</c>) and <c>UInt32</c>-promoted
    /// <c>XSurface.triIndices</c>. When <paramref name="materialType"/> is <c>3</c>
    /// (<see cref="T6VertexDeclType.PackedLmapVc"/>), also slices per-instance stream 2 <c>RGBA8</c> vertex colors
    /// from <c>GfxStaticModelDrawInst.lmapVertexInfo[lod].lmapVertexColors</c> at byte offset
    /// <c>(uint)XSurface.baseVertIndex * 4</c> for <c>vertCount * 4</c> bytes (never from <c>GfxWorldDraw.vd1</c>).
    /// </summary>
    internal static WorldGeometryBufferData ExtractStaticModelGeometry(
        XMemory memory,
        uint xsurface,
        byte materialType,
        uint staticModelDrawInst = 0,
        int lod = 0,
        IReadOnlyList<WorldProgramVertexAttribute>? attributes = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (xsurface == 0)
            throw new ArgumentException("XSurface address must be non-zero.", nameof(xsurface));

        T6VertexDeclType declType = ResolveStaticModelDeclType(materialType);
        ushort flags = memory.U16(xsurface + L.XSurface.flags);
        if ((flags & XSurfaceQuantizedFlag) != 0)
            throw new InvalidDataException($"XSurface 0x{xsurface:X8} is quantized (verts0 absent).");

        ushort vertCount = memory.U16(xsurface + L.XSurface.vertCount);
        ushort triCount = memory.U16(xsurface + L.XSurface.triCount);
        ushort baseVertIndex = memory.U16(xsurface + L.XSurface.baseVertIndex);
        uint verts0Ptr = memory.U32(xsurface + L.XSurface.verts0);
        uint triIndicesPtr = memory.U32(xsurface + L.XSurface.triIndices);

        if (vertCount == 0 || triCount == 0 || verts0Ptr == 0 || triIndicesPtr == 0)
            throw new InvalidDataException($"XSurface 0x{xsurface:X8} has empty geometry (verts={vertCount}, tris={triCount}).");

        ReadOnlySpan<byte> verts0 = memory.Span(verts0Ptr, checked(vertCount * PackedVertexStride));
        ReadOnlySpan<byte> triIndexBytes = memory.Span(triIndicesPtr, checked(triCount * 3 * 2));

        ReadOnlySpan<byte> lmapVertexColors = ReadOnlySpan<byte>.Empty;
        if (declType == T6VertexDeclType.PackedLmapVc)
        {
            if (staticModelDrawInst == 0)
                throw new InvalidDataException("PackedLmapVc (materialType == 3) requires a valid GfxStaticModelDrawInst for stream 2 lmapVertexColors.");
            if (lod is < 0 or >= 4)
                throw new ArgumentOutOfRangeException(nameof(lod), lod, "Static-model LOD must be in 0..3.");

            uint lmapInfo = staticModelDrawInst + L.GfxStaticModelDrawInst.lmapVertexInfo +
                            (uint)lod * L.GfxStaticModelLmapVertexInfo.Size;
            uint lmapColorsPtr = memory.U32(lmapInfo + L.GfxStaticModelLmapVertexInfo.lmapVertexColors);
            ushort numLmapColors = memory.U16(lmapInfo + L.GfxStaticModelLmapVertexInfo.numLmapVertexColors);
            if (lmapColorsPtr == 0 || numLmapColors == 0)
            {
                throw new InvalidDataException(
                    $"GfxStaticModelDrawInst 0x{staticModelDrawInst:X8} LOD {lod} has no lmapVertexColors buffer for PackedLmapVc.");
            }
            lmapVertexColors = memory.Span(lmapColorsPtr, checked(numLmapColors * LmapVertexColorStride));
        }

        return ExtractStaticModelGeometryFromRawBuffers(
            verts0, triIndexBytes, vertCount, baseVertIndex, declType, lmapVertexColors, attributes);
    }

    /// <summary>
    /// Pure raw-buffer static-model extractor (usable both from <see cref="ExtractStaticModelGeometry"/> and headless unit tests).
    /// </summary>
    internal static WorldGeometryBufferData ExtractStaticModelGeometryFromRawBuffers(
        ReadOnlySpan<byte> verts0,
        ReadOnlySpan<byte> triIndexBytesU16,
        ushort vertCount,
        ushort baseVertIndex,
        T6VertexDeclType declType,
        ReadOnlySpan<byte> lmapVertexColors = default,
        IReadOnlyList<WorldProgramVertexAttribute>? attributes = null)
    {
        if (declType is not (T6VertexDeclType.Packed or T6VertexDeclType.PackedLmapVc))
            throw new ArgumentOutOfRangeException(nameof(declType), declType, "Expected Packed or PackedLmapVc for static-model geometry.");
        if (vertCount == 0)
            throw new InvalidDataException("Static-model XSurface has zero vertices.");
        if (triIndexBytesU16.Length == 0 || (triIndexBytesU16.Length % 6) != 0)
            throw new InvalidDataException($"Static-model triIndices byte length {triIndexBytesU16.Length} is empty or not a triangle list.");

        int requiredVertBytes = checked(vertCount * PackedVertexStride);
        if (verts0.Length < requiredVertBytes)
            throw new InvalidDataException($"Static-model verts0 length {verts0.Length} < required {requiredVertBytes} bytes ({vertCount} * {PackedVertexStride}).");

        int indexCount = triIndexBytesU16.Length / 2;
        var indicesOut = new uint[indexCount];
        for (int i = 0; i < indexCount; ++i)
        {
            ushort local = BinaryPrimitives.ReadUInt16LittleEndian(triIndexBytesU16.Slice(i * 2, 2));
            if (local >= vertCount)
                throw new InvalidDataException($"Static-model triangle index {local} at [{i}] >= vertCount {vertCount}.");
            indicesOut[i] = local;
        }

        byte[] stream0 = verts0[..requiredVertBytes].ToArray();
        Vector3 boundsMin = new(float.PositiveInfinity);
        Vector3 boundsMax = new(float.NegativeInfinity);
        for (int v = 0; v < vertCount; ++v)
            ExpandBoundsFromXyz(stream0.AsSpan(v * PackedVertexStride, 12), ref boundsMin, ref boundsMax);

        byte[] stream2 = [];
        if (declType == T6VertexDeclType.PackedLmapVc)
        {
            if (lmapVertexColors.IsEmpty || (lmapVertexColors.Length % LmapVertexColorStride) != 0)
                throw new InvalidDataException($"PackedLmapVc requires non-empty RGBA8 lmapVertexColors (got {lmapVertexColors.Length} bytes).");

            long sliceOffset = (long)baseVertIndex * LmapVertexColorStride;
            long sliceBytes = (long)vertCount * LmapVertexColorStride;
            if (sliceOffset + sliceBytes > lmapVertexColors.Length)
            {
                throw new InvalidDataException(
                    $"PackedLmapVc stream 2 slice [baseVertIndex={baseVertIndex} * 4 = {sliceOffset} .. +{sliceBytes}] exceeds lmapVertexColors length {lmapVertexColors.Length}.");
            }
            stream2 = lmapVertexColors.Slice((int)sliceOffset, (int)sliceBytes).ToArray();
        }

        int[] retailStrides = GetRetailStreamStrides(declType);
        BuildCompactedStreams(retailStrides, out WorldProgramVertexStream[] vertexStreams, out _);

        return new WorldGeometryBufferData
        {
            DeclType = declType,
            Stream0 = stream0,
            Stream1 = [],
            Stream2 = stream2,
            IndicesUInt32 = indicesOut,
            Strides = retailStrides,
            VertexStreams = vertexStreams,
            Attributes = attributes ?? [],
            BoundsMin = boundsMin,
            BoundsMax = boundsMax,
        };
    }

    // =========================================================================
    // 4. Ferrite WorldIndexedGeometry Publication Helper
    // =========================================================================

    /// <summary>Converts a <see cref="WorldGeometryBufferData"/> into a validated <see cref="WorldIndexedGeometryDescription"/>.</summary>
    internal static WorldIndexedGeometryDescription ToIndexedGeometryDescription(WorldGeometryBufferData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Stream0.Length == 0 || data.IndicesUInt32.Length == 0)
            throw new InvalidDataException("WorldGeometryBufferData must contain non-empty Stream0 and IndicesUInt32.");
        if (data.Strides.Length < 3 || data.Strides[0] <= 0 || (data.Stream0.Length % data.Strides[0]) != 0)
            throw new InvalidDataException($"Invalid Stream0 length {data.Stream0.Length} for stride {(data.Strides.Length > 0 ? data.Strides[0] : 0)}.");

        int vertexCount = data.Stream0.Length / data.Strides[0];
        var additional = new List<ReadOnlyMemory<byte>>(2);

        if (data.Strides[1] > 0)
        {
            int expected = checked(vertexCount * data.Strides[1]);
            if (data.Stream1.Length != expected)
                throw new InvalidDataException($"Stream1 length {data.Stream1.Length} != expected {expected} ({vertexCount} * {data.Strides[1]}).");
            additional.Add(data.Stream1);
        }
        else if (data.Stream1.Length != 0)
        {
            throw new InvalidDataException($"Stream1 is non-empty ({data.Stream1.Length} B) when retail stride 1 is 0.");
        }

        if (data.Strides[2] > 0)
        {
            int expected = checked(vertexCount * data.Strides[2]);
            if (data.Stream2.Length != expected)
                throw new InvalidDataException($"Stream2 length {data.Stream2.Length} != expected {expected} ({vertexCount} * {data.Strides[2]}).");
            additional.Add(data.Stream2);
        }
        else if (data.Stream2.Length != 0)
        {
            throw new InvalidDataException($"Stream2 is non-empty ({data.Stream2.Length} B) when retail stride 2 is 0.");
        }

        return new WorldIndexedGeometryDescription
        {
            Vertices = data.Stream0,
            Indices = data.IndicesUInt32,
            AdditionalVertices = additional,
        };
    }

    /// <summary>Publishes <paramref name="data"/> as a GPU-resident <see cref="WorldIndexedGeometry"/>.</summary>
    internal static WorldIndexedGeometry CreateIndexedGeometry(World world, WorldGeometryBufferData data)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.CreateIndexedGeometry(ToIndexedGeometryDescription(data));
    }

    // =========================================================================
    // Internal Helpers
    // =========================================================================

    static void BuildCompactedStreams(
        int[] retailStrides,
        out WorldProgramVertexStream[] vertexStreams,
        out int[] retailToFerrite)
    {
        retailToFerrite = [-1, -1, -1];
        var streams = new List<WorldProgramVertexStream>(3);
        for (int r = 0; r < retailStrides.Length && r < 3; ++r)
        {
            if (retailStrides[r] > 0)
            {
                retailToFerrite[r] = streams.Count;
                streams.Add(new WorldProgramVertexStream(retailStrides[r]));
            }
        }
        vertexStreams = streams.ToArray();
    }

    static void ExpandBoundsFromXyz(ReadOnlySpan<byte> vertexBytes, ref Vector3 boundsMin, ref Vector3 boundsMax)
    {
        float x = BinaryPrimitives.ReadSingleLittleEndian(vertexBytes[..4]);
        float y = BinaryPrimitives.ReadSingleLittleEndian(vertexBytes.Slice(4, 4));
        float z = BinaryPrimitives.ReadSingleLittleEndian(vertexBytes.Slice(8, 4));
        var p = new Vector3(x, y, z);
        boundsMin = Vector3.Min(boundsMin, p);
        boundsMax = Vector3.Max(boundsMax, p);
    }

    static uint ReadSpanU32(ReadOnlySpan<byte> span, int offset, string error) =>
        offset < 0 || offset + 4 > span.Length
            ? throw new InvalidDataException(error)
            : BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset, 4));

    static string ReadChunkCString(ReadOnlySpan<byte> chunk, uint offset)
    {
        int start = checked((int)offset);
        if (start < 0 || start >= chunk.Length)
            throw new InvalidDataException($"T6 DXBC string offset {offset} out of bounds ({chunk.Length}).");
        int maxLen = Math.Min(256, chunk.Length - start);
        int nul = chunk.Slice(start, maxLen).IndexOf((byte)0);
        if (nul < 0)
            throw new InvalidDataException("T6 DXBC string is not null-terminated within 256 bytes.");
        return Encoding.ASCII.GetString(chunk.Slice(start, nul));
    }
}
