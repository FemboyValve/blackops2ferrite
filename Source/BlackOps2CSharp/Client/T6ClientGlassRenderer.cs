using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// Client glass renderer (G-B11b):
//   GlassRenderer::Update                (t6mp 007f8aa0) — per-frame state & delta-time update
//   GlassRenderer::GenerateVerts         (t6mp 007f90f0) — frustum cull, LOD & vertex generation
//   ShardGroup::GenerateVerts            (t6mp 007fa250) — DPVS box cull + high/low LOD selection
//   ShardGroup::GenerateVertsInternal    (t6mp 007fa480) — per-piece vertex/index emission
//   GlassShard::GenerateVerts            (t6mp 00802c00) — front/back positions, UVs, normals, tint
//   GlassShard::Mesh::Init               (t6mp 00800900) — face + extruded thickness edge quads
//   GlassShard::Mesh::InitVertexList     (t6mp 00800e20) — front/back + edge vertex index mapping
//   GlassShard::Triangles::Triangulate   (t6mp 00800ed0) — ear-clipping 2D outline triangulation
//   GlassClient::SetBrushMaterial        (t6mp 007f6d30) — pristine vs cracked material selection
//   R_AddGlassDrawSurf                   (t6mp 008bcb90) — indexed draw submission per material batch
//
// Reads the level's Glasses XAsset and GlassesClient per-piece state (0 pristine, 1 cracked,
// 2 shattered, 3 initial/intact), builds front/back/edge geometry for active pieces, omits
// shattered pieces as snapshots update, and publishes indexed draws via T6FxSceneMaterials.
// ============================================================================
internal sealed class T6ClientGlassRenderer : IDisposable
{
    // Retail glass_renderer.cpp constants:
    //   007f8aa0: default deltaTime = 1/60s (0x3c888889), clamped to [0, 0.25f].
    //   007fa250: DCONSTglassLowLodDist (switches off extruded thickness side edges at distance).
    const float DefaultDeltaTime = 1f / 60f;
    const float MaxDeltaTime = 0.25f;
    const float GlassLowLodDist = 512f;

    // Indexed draw vertex layout matching T6ClientFxScene (36 bytes/vertex).
    const int VertexStride = 36;
    static readonly WorldProgramVertexAttribute[] Attributes =
    [
        new("POSITION", 0, WorldProgramFormat.Float3, 0),
        new("COLOR", 0, WorldProgramFormat.Rgba8, 12),
        new("TEXCOORD", 0, WorldProgramFormat.Float2, 16),
        new("NORMAL", 0, WorldProgramFormat.Float3, 24),
    ];

    internal readonly record struct GeneratedVertex(
        Vector3 Position,
        uint Color,
        Vector2 TexCoord,
        Vector3 Normal);

    sealed class MaterialBatch
    {
        public readonly List<GeneratedVertex> Vertices = [];
        public readonly List<uint> Indices = [];

        public void Clear()
        {
            Vertices.Clear();
            Indices.Clear();
        }
    }

    readonly World world;
    readonly XMemory memory;
    readonly T6UiAssets assets;
    readonly T6FxSceneMaterials publisher;
    readonly T6ClientViewExposure viewExposure;
    readonly Action<string> log;

    internal Func<MinimalViewInfo, int, T6FxViewExposure.Sample, T6ClientFxScene.ViewInputs>? CaptureViewInputs;

    readonly Dictionary<uint, T6FxMaterials.Material?> materials = [];
    readonly Dictionary<(uint Header, int Capabilities), bool> admittedMaterials = [];
    readonly Dictionary<uint, MaterialBatch> batches = [];
    readonly List<uint> batchOrder = [];
    readonly List<WorldIndexedDraw> draws = [];
    readonly HashSet<string> rejected = [];

    // Per-piece cached 2D ear-clipped triangulation so static outline topology is triangulated once.
    readonly Dictionary<uint, byte[]> outlineTriangles = [];
    readonly T6ClientGlassShards shards = new();

    byte[] vertexBytes = [];
    int drawCursor;
    int lastTimeMs = int.MinValue;
    int frameCount;
    float deltaTime = DefaultDeltaTime;
    bool disposed;
    bool retiring;

    /// <summary>Number of intact/cracked glass pieces emitted in the most recent frame.</summary>
    internal int PublishedPieceCount { get; private set; }

    /// <summary>Total vertices emitted across all published glass pieces in the most recent frame.</summary>
    internal int PublishedVertexCount { get; private set; }

    /// <summary>Number of shattered glass pieces observed in the most recent frame.</summary>
    internal int ShatteredPieceCount { get; private set; }

    /// <summary>Number of currently active flying glass shards.</summary>
    internal int ActiveShardCount => shards.Count;

    /// <summary>Number of update frames executed (GlassRenderer::frame).</summary>
    internal int FrameCount => frameCount;

    /// <summary>Last clamped simulation delta time in seconds (GlassRenderer::deltaTime).</summary>
    internal float DeltaTime => deltaTime;

    internal T6ClientGlassRenderer(
        World world,
        T6LiveSession session,
        T6ClientViewExposure viewExposure,
        Action<string> log)
    {
        this.world = world ?? throw new ArgumentNullException(nameof(world));
        ArgumentNullException.ThrowIfNull(session);
        this.viewExposure = viewExposure ?? throw new ArgumentNullException(nameof(viewExposure));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        memory = session.Database.Memory;
        assets = session.Assets;
        int quality = T6.Content.LuiCod.Dvars.Dvar_GetInt(
            session.Client.ClientDvars.Dvar_FindVar("r_texFilterQuality"u8));
        publisher = new T6FxSceneMaterials(world, quality);
    }

    // ===== t6mp 007f8aa0: GlassRenderer::Update =====
    /// <summary>Advances the glass renderer's frame counter and clamped delta time.</summary>
    internal void Update(int clientTimeMs)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        ++frameCount;
        if (lastTimeMs == int.MinValue)
        {
            deltaTime = DefaultDeltaTime;
        }
        else
        {
            float dt = (clientTimeMs - lastTimeMs) * 0.001f;
            if (dt < 0f) dt = 0f;
            else if (dt > MaxDeltaTime) dt = MaxDeltaTime;
            deltaTime = dt;
        }
        lastTimeMs = clientTimeMs;
        shards.Update(deltaTime);
    }

    /// <summary>Handles client glass state transitions, spawning fractured shards on live shatter.</summary>
    internal void OnGlassStateChanged(int index, uint glass, uint newState, Vector3 hitPos, Vector3 hitDir, bool gameState)
    {
        if (retiring || disposed) return;
        shards.OnGlassStateChanged(memory, index, glass, newState, hitPos, hitDir, gameState);
    }

    /// <summary>Clears all active flying glass shards on glass table reset.</summary>
    internal void OnGlassReset()
    {
        if (retiring || disposed) return;
        shards.Clear();
    }

    // ===== t6mp 007f7250 / 007f90f0: GlassCl_GenerateVerts -> GlassRenderer::Update + GenerateVerts =====
    /// <summary>
    /// Updates glass state for the rendered frame and submits indexed draws for all visible,
    /// non-shattered glass pieces from <paramref name="scriptWorld"/>'s <c>GlassesClient</c> table.
    /// </summary>
    internal void Frame(MinimalViewInfo camera, T6ClientScriptWorld? scriptWorld, int clientTimeMs)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        Update(clientTimeMs);

        if (scriptWorld is null)
        {
            PublishedPieceCount = 0;
            PublishedVertexCount = 0;
            ShatteredPieceCount = 0;
            RetireDrawsFrom(0);
            return;
        }

        ReadOnlySpan<T6ClientScriptWorld.T6GlassClient> records = scriptWorld.GlassesClient_Records();
        if (records.IsEmpty && shards.Count == 0)
        {
            PublishedPieceCount = 0;
            PublishedVertexCount = 0;
            ShatteredPieceCount = 0;
            RetireDrawsFrom(0);
            return;
        }

        T6ClientFxScene.ViewInputs inputs;
        try
        {
            var exposure = viewExposure.LatestSample;
            inputs = (CaptureViewInputs ?? throw new NotSupportedException(
                "T6 glass renderer requires per-view constants, exposure, and frustum planes."))(camera, clientTimeMs, exposure);
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
        {
            Report(error);
            PublishedPieceCount = 0;
            PublishedVertexCount = 0;
            ShatteredPieceCount = CountShattered(records);
            RetireDrawsFrom(0);
            return;
        }

        GenerateVerts(records, inputs);
    }

    // ===== t6mp 007f90f0: GlassRenderer::GenerateVerts -> ShardGroup::GenerateVerts (007fa250) =====
    void GenerateVerts(ReadOnlySpan<T6ClientScriptWorld.T6GlassClient> records, T6ClientFxScene.ViewInputs inputs)
    {
        for (int i = 0; i < batchOrder.Count; ++i)
            batches[batchOrder[i]].Clear();
        batchOrder.Clear();

        int publishedPieces = 0;
        int publishedVertices = 0;
        int shatteredPieces = 0;

        Vector3 viewOrigin = inputs.Camera.Origin;
        Vector4[] planes = inputs.SourcePlanes;

        for (int i = 0; i < records.Length; ++i)
        {
            ref readonly var rec = ref records[i];
            uint state = rec.State & 0xfu;
            if (state == 2u)
            {
                ++shatteredPieces;
                continue;
            }

            uint glass = rec.Glass;
            if (glass == 0) continue;

            // ShardGroup::GenerateVerts (007fa250) -> R_CullBoxDpvs (007f5ce0)
            Vector3 absMin = ReadVec3(memory, glass + L.Glass.absmin);
            Vector3 absMax = ReadVec3(memory, glass + L.Glass.absmax);
            if (IsBoxCulled(absMin, absMax, planes))
                continue;

            uint materialHeader = ResolveMaterialHeader(memory, glass, state);
            if (materialHeader == 0) continue;

            // LOD check (ShardGroup::GenerateVerts 007fa250 line 2409): high LOD includes extruded side edges.
            Vector3 origin = ReadVec3(memory, glass + L.Glass.origin);
            float dist = Vector3.Distance(viewOrigin, origin);
            bool highLod = dist < GlassLowLodDist;

            if (!batches.TryGetValue(materialHeader, out var batch))
            {
                batch = new MaterialBatch();
                batches.Add(materialHeader, batch);
            }
            if (batch.Vertices.Count == 0)
                batchOrder.Add(materialHeader);

            int beforeVerts = batch.Vertices.Count;
            if (EmitGlassPiece(memory, glass, highLod, outlineTriangles, batch.Vertices, batch.Indices))
            {
                ++publishedPieces;
                publishedVertices += batch.Vertices.Count - beforeVerts;
            }
        }

        if (shards.Count > 0)
        {
            publishedVertices += shards.EmitVerts(planes, materialHeader =>
            {
                if (!batches.TryGetValue(materialHeader, out var batch))
                {
                    batch = new MaterialBatch();
                    batches.Add(materialHeader, batch);
                }
                if (batch.Vertices.Count == 0)
                    batchOrder.Add(materialHeader);
                return (batch.Vertices, batch.Indices);
            });
        }

        PublishedPieceCount = publishedPieces;
        PublishedVertexCount = publishedVertices;
        ShatteredPieceCount = shatteredPieces;

        // R_AddGlassDrawSurf (008bcb90): publish each material batch as indexed draws.
        drawCursor = 0;
        try
        {
            for (int b = 0; b < batchOrder.Count; ++b)
            {
                uint materialHeader = batchOrder[b];
                var batch = batches[materialHeader];
                if (batch.Vertices.Count == 0 || batch.Indices.Count == 0) continue;

                var material = ResolveMaterial(materialHeader);
                if (material is null) continue;
                if (!AdmitMaterial(material, inputs)) continue;

                PublishBatch(material, batch, inputs);
            }
        }
        finally
        {
            RetireDrawsFrom(drawCursor);
        }
    }

    // ===== t6mp 008bcb90: R_AddGlassDrawSurf =====
    // Splits batches that exceed UInt16 index capacity (65535 vertices) and updates WorldIndexedDraw handles in place.
    void PublishBatch(T6FxMaterials.Material material, MaterialBatch batch, T6ClientFxScene.ViewInputs inputs)
    {
        int vertCount = batch.Vertices.Count;
        int indexCount = batch.Indices.Count;
        if (vertCount <= ushort.MaxValue)
        {
            PackAndSubmit(material, batch.Vertices, 0, vertCount, batch.Indices, 0, indexCount, 0, inputs);
            return;
        }

        // Rare overflow path: split by triangle chunks that fit in 16-bit indices.
        var chunkVerts = new List<GeneratedVertex>();
        var chunkIndices = new List<uint>();
        var remap = new Dictionary<uint, uint>();

        void FlushChunk()
        {
            if (chunkVerts.Count == 0 || chunkIndices.Count == 0) return;
            PackAndSubmit(material, chunkVerts, 0, chunkVerts.Count, chunkIndices, 0, chunkIndices.Count, 0, inputs);
            chunkVerts.Clear();
            chunkIndices.Clear();
            remap.Clear();
        }

        for (int t = 0; t + 2 < indexCount; t += 3)
        {
            if (chunkVerts.Count + 3 > ushort.MaxValue)
                FlushChunk();

            for (int k = 0; k < 3; ++k)
            {
                uint srcIdx = batch.Indices[t + k];
                if (!remap.TryGetValue(srcIdx, out uint dstIdx))
                {
                    dstIdx = (uint)chunkVerts.Count;
                    remap.Add(srcIdx, dstIdx);
                    chunkVerts.Add(batch.Vertices[(int)srcIdx]);
                }
                chunkIndices.Add(dstIdx);
            }
        }
        FlushChunk();
    }

    void PackAndSubmit(
        T6FxMaterials.Material material,
        List<GeneratedVertex> verts,
        int vertStart,
        int vertCount,
        List<uint> indices,
        int indexStart,
        int indexCount,
        uint indexBias,
        T6ClientFxScene.ViewInputs inputs)
    {
        Span<byte> bytes = VertexBuffer(vertCount);
        for (int i = 0; i < vertCount; ++i)
        {
            var v = verts[vertStart + i];
            WriteVertex(bytes, i, v.Position, v.Color, v.TexCoord, v.Normal);
        }

        uint[] indexArray = new uint[indexCount];
        for (int i = 0; i < indexCount; ++i)
            indexArray[i] = indices[indexStart + i] - indexBias;

        ReadOnlyMemory<byte> vertexMemory = vertexBytes.AsMemory(0, vertCount * VertexStride);
        ReadOnlyMemory<uint> indexMemory = indexArray;

        foreach (var pass in material.Passes)
        {
            try
            {
                var captured = publisher.Capture(material, pass, inputs.Constants, VertexStride, Attributes, inputs.DepthProfile);
                if (captured.FloatZBinding >= 0 && (inputs.FloatZ is null || !inputs.AuthenticatedSourceDepth))
                    continue;
                var description = T6FxSceneMaterials.Draw(
                    captured, vertexMemory, indexMemory, WorldIndexedComposition.WorldTransparency, inputs.FloatZ);
                if (drawCursor < draws.Count)
                    draws[drawCursor].Update(description);
                else
                    draws.Add(world.AddIndexedDraw(description));
                ++drawCursor;
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
            {
                Report(error);
            }
        }
    }

    // ===== t6mp 007f6d30: GlassClient::SetBrushMaterial =====
    internal static uint ResolveMaterialHeader(XMemory memory, uint glass, uint state)
    {
        uint glassDef = memory.U32(glass + L.Glass.glassDef);
        if (glassDef == 0) return 0;
        // State 0 (pristine) or 3 (initial/intact) uses pristineMaterial; state 1 (cracked) uses crackedMaterial.
        uint mat = state == 1u
            ? memory.U32(glassDef + L.GlassDef.crackedMaterial)
            : memory.U32(glassDef + L.GlassDef.pristineMaterial);
        if (mat == 0)
            mat = memory.U32(glassDef + L.GlassDef.pristineMaterial);
        if (mat == 0)
            mat = memory.U32(glassDef + L.GlassDef.shardMaterial);
        return mat;
    }

    // ===== t6mp 00802c00 / 00800900 / 00800e20: GlassShard::GenerateVerts + Mesh::Init =====
    /// <summary>
    /// Emits front face, back face, and (when <paramref name="highLod"/> and thickness &gt; 0) extruded edge quads
    /// for a single <c>Glass</c> piece from zone memory into <paramref name="vertices"/> and <paramref name="indices"/>.
    /// </summary>
    internal static bool EmitGlassPiece(
        XMemory memory,
        uint glass,
        bool highLod,
        Dictionary<uint, byte[]>? triangulationCache,
        List<GeneratedVertex> vertices,
        List<uint> indices,
        uint tintColor = 0xffffffffu)
    {
        int numVerts = memory.U8(glass + L.Glass.numOutlineVerts);
        if (numVerts < 3 || numVerts > 64) return false;
        uint outlinePtr = memory.U32(glass + L.Glass.outline);
        if (outlinePtr == 0) return false;

        Vector3 axis0 = ReadVec3(memory, glass + L.Glass.outlineAxis);
        Vector3 axis1 = ReadVec3(memory, glass + L.Glass.outlineAxis + 12u);
        Vector3 axis2 = ReadVec3(memory, glass + L.Glass.outlineAxis + 24u);
        Vector3 outlineOrigin = ReadVec3(memory, glass + L.Glass.outlineOrigin);
        float uvScale = memory.F32(glass + L.Glass.uvScale);
        float thickness = memory.F32(glass + L.Glass.thickness);

        Span<Vector2> outline = stackalloc Vector2[numVerts];
        for (int i = 0; i < numVerts; ++i)
        {
            uint addr = outlinePtr + (uint)(i * 8);
            outline[i] = new Vector2(memory.F32(addr), memory.F32(addr + 4u));
        }

        byte[]? triIndices = null;
        if (triangulationCache is not null && triangulationCache.TryGetValue(glass, out var cached))
        {
            triIndices = cached;
        }
        else
        {
            triIndices = TriangulateOutline(outline);
            if (triIndices.Length < 3) return false;
            triangulationCache?.Add(glass, triIndices);
        }

        if (triIndices.Length < 3) return false;

        // Precompute front (2*i) and back (2*i + 1) positions and UVs matching GlassShard::GenerateVerts (00802c00).
        Span<Vector3> frontPos = stackalloc Vector3[numVerts];
        Span<Vector3> backPos = stackalloc Vector3[numVerts];
        Span<Vector2> uvs = stackalloc Vector2[numVerts];
        Vector3 thickVec = axis2 * thickness;

        for (int i = 0; i < numVerts; ++i)
        {
            float x = outline[i].X;
            float y = outline[i].Y;
            Vector3 fp = new(
                x * axis0.X + outlineOrigin.X + y * axis1.X,
                x * axis0.Y + outlineOrigin.Y + y * axis1.Y,
                x * axis0.Z + outlineOrigin.Z + y * axis1.Z);
            frontPos[i] = fp;
            backPos[i] = fp + thickVec;
            uvs[i] = new Vector2(x * uvScale, y * uvScale);
        }

        Vector3 frontNormal = NormalizeOrDefault(axis2, Vector3.UnitZ);
        Vector3 backNormal = -frontNormal;

        // Interleaved front/back vertices: base + 2*i (front), base + 2*i + 1 (back) (Mesh::InitVertexList 00800e20).
        uint baseVertex = (uint)vertices.Count;
        for (int i = 0; i < numVerts; ++i)
        {
            vertices.Add(new GeneratedVertex(frontPos[i], tintColor, uvs[i], frontNormal));
            vertices.Add(new GeneratedVertex(backPos[i], tintColor, uvs[i], backNormal));
        }

        // Front face triangles (00800900 lines 4568-4578): (2*a, 2*b, 2*c).
        for (int t = 0; t + 2 < triIndices.Length; t += 3)
        {
            indices.Add(baseVertex + (uint)(triIndices[t] * 2));
            indices.Add(baseVertex + (uint)(triIndices[t + 1] * 2));
            indices.Add(baseVertex + (uint)(triIndices[t + 2] * 2));
        }

        // Back face triangles (00800900 lines 4580-4591): reversed winding (2*a+1, 2*c+1, 2*b+1).
        for (int t = 0; t + 2 < triIndices.Length; t += 3)
        {
            indices.Add(baseVertex + (uint)(triIndices[t] * 2 + 1));
            indices.Add(baseVertex + (uint)(triIndices[t + 2] * 2 + 1));
            indices.Add(baseVertex + (uint)(triIndices[t + 1] * 2 + 1));
        }

        // High-LOD extruded edge quads (00800900 lines 4598-4635 & 00800e20 lines 4670-4695).
        if (highLod && MathF.Abs(thickness) > 1e-5f)
        {
            float negThickness = -thickness;
            for (int i = 0; i < numVerts; ++i)
            {
                int next = (i + 1) % numVerts;
                float dx = outline[i].X - outline[next].X;
                float dy = outline[i].Y - outline[next].Y;

                // Local edge normal: (-negThickness * dy, negThickness * dx, 0) = (thickness * dy, -thickness * dx, 0).
                float lnx = -negThickness * dy;
                float lny = negThickness * dx;
                float len = MathF.Sqrt(lnx * lnx + lny * lny);
                float invLen = len > 0f ? 1f / len : 1f;
                lnx *= invLen;
                lny *= invLen;

                Vector3 edgeNormal = NormalizeOrDefault(axis0 * lnx + axis1 * lny, frontNormal);
                uint edgeBase = (uint)vertices.Count;
                vertices.Add(new GeneratedVertex(frontPos[i], tintColor, uvs[i], edgeNormal));
                vertices.Add(new GeneratedVertex(backPos[i], tintColor, uvs[i], edgeNormal));
                vertices.Add(new GeneratedVertex(frontPos[next], tintColor, uvs[next], edgeNormal));
                vertices.Add(new GeneratedVertex(backPos[next], tintColor, uvs[next], edgeNormal));

                indices.Add(edgeBase);
                indices.Add(edgeBase + 1u);
                indices.Add(edgeBase + 2u);
                indices.Add(edgeBase + 1u);
                indices.Add(edgeBase + 3u);
                indices.Add(edgeBase + 2u);
            }
        }

        return true;
    }

    // ===== t6mp 00800ed0: GlassShard::Triangles::Triangulate =====
    // Ear-clipping triangulation of a 2D glass outline polygon, with winding-agnostic fallback for degenerate polygons.
    internal static byte[] TriangulateOutline(ReadOnlySpan<Vector2> outline)
    {
        int n = outline.Length;
        if (n < 3) return [];
        if (n == 3) return [0, 1, 2];

        int expectedIndices = (n - 2) * 3;
        byte[] result = new byte[expectedIndices];
        if (TryEarClip(outline, clockwiseEar: true, result))
            return result;
        if (TryEarClip(outline, clockwiseEar: false, result))
            return result;

        // Convex fan fallback so a nearly-collinear outline still renders.
        int outPos = 0;
        for (int i = 1; i + 1 < n; ++i)
        {
            result[outPos++] = 0;
            result[outPos++] = (byte)i;
            result[outPos++] = (byte)(i + 1);
        }
        return result;
    }

    static bool TryEarClip(ReadOnlySpan<Vector2> outline, bool clockwiseEar, Span<byte> outIndices)
    {
        int count = outline.Length;
        Span<int> vertIndices = stackalloc int[count];
        for (int i = 0; i < count; ++i)
            vertIndices[i] = i;

        int nIndices = 0;
        float sign = clockwiseEar ? 1f : -1f;

        while (count > 3)
        {
            bool clipped = false;
            for (int i = 0; i < count; ++i)
            {
                int prevIdx = vertIndices[(i - 1 + count) % count];
                int currIdx = vertIndices[i];
                int nextIdx = vertIndices[(i + 1) % count];

                Vector2 prev = outline[prevIdx];
                Vector2 curr = outline[currIdx];
                Vector2 next = outline[nextIdx];

                // Retail 00800ed0 ear orientation test:
                // (next.y - curr.y) * (curr.x - prev.x) - (next.x - curr.x) * (curr.y - prev.y) < 0.0
                float cross = (next.Y - curr.Y) * (curr.X - prev.X) - (next.X - curr.X) * (curr.Y - prev.Y);
                if (cross * sign >= 0f)
                    continue;

                bool containsOther = false;
                for (int k = 0; k < count - 3; ++k)
                {
                    int testIdx = vertIndices[(i + 2 + k) % count];
                    Vector2 p = outline[testIdx];
                    float e0 = ((p.Y - prev.Y) * (curr.X - prev.X) - (p.X - prev.X) * (curr.Y - prev.Y)) * sign;
                    float e1 = ((p.Y - curr.Y) * (next.X - curr.X) - (p.X - curr.X) * (next.Y - curr.Y)) * sign;
                    float e2 = ((p.Y - next.Y) * (prev.X - next.X) - (p.X - next.X) * (prev.Y - next.Y)) * sign;
                    if (e0 <= 0f && e1 <= 0f && e2 <= 0f)
                    {
                        containsOther = true;
                        break;
                    }
                }

                if (containsOther) continue;

                outIndices[nIndices++] = (byte)prevIdx;
                outIndices[nIndices++] = (byte)currIdx;
                outIndices[nIndices++] = (byte)nextIdx;

                for (int m = i; m + 1 < count; ++m)
                    vertIndices[m] = vertIndices[m + 1];
                --count;
                clipped = true;
                break;
            }

            if (!clipped) return false;
        }

        outIndices[nIndices++] = (byte)vertIndices[0];
        outIndices[nIndices++] = (byte)vertIndices[1];
        outIndices[nIndices] = (byte)vertIndices[2];
        return true;
    }

    // ===== t6mp 007f5ce0: R_CullBoxDpvs =====
    // Adapted to T6ClientFxViewInputs.FrustumPlanes convention: dot(plane.XYZ, p) - plane.W <= 0 => culled.
    internal static bool IsBoxCulled(Vector3 min, Vector3 max, ReadOnlySpan<Vector4> planes)
    {
        for (int i = 0; i < planes.Length; ++i)
        {
            Vector4 plane = planes[i];
            float px = plane.X < 0f ? min.X : max.X;
            float py = plane.Y < 0f ? min.Y : max.Y;
            float pz = plane.Z < 0f ? min.Z : max.Z;
            if (plane.X * px + plane.Y * py + plane.Z * pz - plane.W <= 0f)
                return true;
        }
        return false;
    }

    T6FxMaterials.Material? ResolveMaterial(uint header)
    {
        if (header == 0) return null;
        if (materials.TryGetValue(header, out var cached)) return cached;

        // Try emissive technique (3) first as R_AddGlassDrawSurf / T6ClientFxScene do, then unlit (2).
        T6FxMaterials.Material? resolved = null;
        try
        {
            var capture = T6FxMaterials.Capture(assets, [header], 3);
            if (!capture.Captured.TryGetValue(header, out resolved))
            {
                capture = T6FxMaterials.Capture(assets, [header], 2);
                capture.Captured.TryGetValue(header, out resolved);
            }
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
        {
            Report(error);
            resolved = null;
        }

        materials.Add(header, resolved);
        return resolved;
    }

    bool AdmitMaterial(T6FxMaterials.Material material, T6ClientFxScene.ViewInputs inputs)
    {
        var key = (material.Header, inputs.AdmissionCapabilities);
        if (admittedMaterials.TryGetValue(key, out bool ok)) return ok;

        ok = true;
        try
        {
            foreach (var pass in material.Passes)
            {
                var captured = publisher.Capture(material, pass, inputs.Constants, VertexStride, Attributes, inputs.DepthProfile);
                if (captured.FloatZBinding >= 0 && (inputs.FloatZ is null || !inputs.AuthenticatedSourceDepth))
                {
                    ok = false;
                    break;
                }
            }
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or InvalidDataException)
        {
            Report(error);
            ok = false;
        }

        admittedMaterials.Add(key, ok);
        return ok;
    }

    static int CountShattered(ReadOnlySpan<T6ClientScriptWorld.T6GlassClient> records)
    {
        int count = 0;
        for (int i = 0; i < records.Length; ++i)
            if ((records[i].State & 0xfu) == 2u) ++count;
        return count;
    }

    static Vector3 ReadVec3(XMemory memory, uint address) =>
        new(memory.F32(address), memory.F32(address + 4u), memory.F32(address + 8u));

    static Vector3 NormalizeOrDefault(Vector3 v, Vector3 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-12f ? v / MathF.Sqrt(lenSq) : fallback;
    }

    Span<byte> VertexBuffer(int vertexCount)
    {
        int length = checked(vertexCount * VertexStride);
        if (vertexBytes.Length < length)
            vertexBytes = new byte[Math.Max(length, vertexBytes.Length * 2)];
        return vertexBytes.AsSpan(0, length);
    }

    static void WriteVertex(Span<byte> bytes, int index, Vector3 position, uint color, Vector2 texCoord, Vector3 normal)
    {
        var vertex = bytes.Slice(index * VertexStride, VertexStride);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[0..], position.X);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[4..], position.Y);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[8..], position.Z);
        BinaryPrimitives.WriteUInt32LittleEndian(vertex[12..], color);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[16..], texCoord.X);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[20..], texCoord.Y);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[24..], normal.X);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[28..], normal.Y);
        BinaryPrimitives.WriteSingleLittleEndian(vertex[32..], normal.Z);
    }

    void Report(Exception error)
    {
        if (rejected.Add(error.Message))
            log("T6 glass renderer: " + error.Message);
    }

    void RetireDrawsFrom(int keep)
    {
        while (draws.Count > keep)
        {
            draws[^1].Dispose();
            draws.RemoveAt(draws.Count - 1);
        }
    }

    /// <summary>Retires all published glass draws and resets frame/timing state (GlassRenderer::Reset 007f82f0).</summary>
    internal void Reset()
    {
        RetireDrawsFrom(0);
        for (int i = 0; i < batchOrder.Count; ++i)
            batches[batchOrder[i]].Clear();
        batchOrder.Clear();
        admittedMaterials.Clear();
        lastTimeMs = int.MinValue;
        deltaTime = DefaultDeltaTime;
        shards.Clear();
        PublishedPieceCount = 0;
        PublishedVertexCount = 0;
        ShatteredPieceCount = 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        retiring = true;
        RetireDrawsFrom(0);
        publisher.Dispose();
        batches.Clear();
        batchOrder.Clear();
        materials.Clear();
        admittedMaterials.Clear();
        outlineTriangles.Clear();
        shards.Clear();
        rejected.Clear();
        PublishedPieceCount = 0;
        PublishedVertexCount = 0;
        ShatteredPieceCount = 0;
        disposed = true;
    }
}
