using Ferrite.Managed;
using T6.Content;
using T6.Content.Ui;

namespace T6.Game;

// Game owns original shader/register/material policy. Ferrite owns generic immutable captures.
internal sealed class T6FxSceneMaterials : IDisposable
{
    readonly World world;
    readonly int textureQuality;
    readonly Dictionary<string, WorldCapturedTexture> images = new(StringComparer.Ordinal);
    readonly List<IDisposable> programs = [];
    readonly Dictionary<string, (WorldIndexedProgram Program, int FloatZ)> cached = new(StringComparer.Ordinal);
    // Identity-keyed front of <see cref="cached"/>: (Pass, stride, attribute list, depth profile) -> the program created for it.
    readonly struct ProgramRequest : IEquatable<ProgramRequest>
    {
        readonly T6FxMaterials.Pass pass;
        readonly int stride;
        readonly IReadOnlyList<WorldProgramVertexAttribute> attributes;
        readonly DepthProfile profile;
        public ProgramRequest(T6FxMaterials.Pass pass, int stride, IReadOnlyList<WorldProgramVertexAttribute> attributes, DepthProfile profile)
        { this.pass = pass; this.stride = stride; this.attributes = attributes; this.profile = profile; }
        public bool Equals(ProgramRequest other) => ReferenceEquals(pass, other.pass) && stride == other.stride &&
            ReferenceEquals(attributes, other.attributes) && profile == other.profile;
        public override bool Equals(object? obj) => obj is ProgramRequest other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pass), stride,
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(attributes), profile);
    }
    readonly Dictionary<ProgramRequest, (WorldIndexedProgram Program, int FloatZ)> resolved = [];
    long imageBytes;
    const int ResourceLimit = 128;
    const long ImageBudget = 256L * 1024 * 1024;
    bool disposed, retiring;
    internal sealed record Publication(WorldIndexedProgram Program, WorldProgramConstantData[] Constants, int FloatZBinding);
    /// <summary>
    /// The depth convention of the scene depth buffer the published program is tested against. The source runtime
    /// renders reversed depth (its depth-test table s_depthTestTable = 8/5/3/7: Always/Greater/Equal/GreaterEqual
    /// against a buffer cleared to 0); a forward-depth scene (cleared to 1, nearer is smaller, the engine's world
    /// pass tests LessEqual) expresses the same "nearer than the scene" predicate with the mirrored comparison.
    /// The state is mirrored; the program's bytecode is not touched, so a program that reads the depth buffer
    /// itself (FLOATZ, the zfeather soft-particle input) still needs the source depth encoding and is admitted
    /// separately.
    /// </summary>
    internal enum DepthProfile { SourceReversed, Forward }
    /// <summary>Retained for trace logging compatibility; FX programs now route unconditionally through <see cref="World.CreateIndexedProgram"/>.</summary>
    internal bool LastProgramExternal => false;
    internal T6FxSceneMaterials(World world, int actualTextureFilterQuality)
    {
        if (actualTextureFilterQuality is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(actualTextureFilterQuality));
        this.world = world; textureQuality = actualTextureFilterQuality;
    }
    /// <summary>
    /// Whether loadBits[1] is a depth state plus a stencil test that every pixel of this scene passes.
    /// R_HW_CreateDepthStencilState (008e0dd0): bits 0xc0 enable the stencil (0x40 front, mirrored to the back face
    /// when bit 7 is clear), ops at bits 8/11/14 (s_stencilOpTable, 0 = KEEP) and the function at bits 17 (the
    /// source GFXS_STENCILFUNC order: NEVER, LESS, EQUAL, LEQUAL, GREATER, NOTEQUAL, GEQUAL, ALWAYS), read mask 0xff.
    /// The 3D backend binds every material depth-stencil state with reference 0 (RB_SetDepthStencilState,
    /// gfx_d3d_rb_backend.cpp 1091), and material draws never write a non-zero value (REPLACE writes that reference;
    /// only the UI3D quad commands carry a stencilValue). With KEEP ops and EQUAL or ALWAYS, the test reads "no UI3D
    /// stencil here", which holds everywhere in a scene without UI3D commands; no polygon offset (0x30 both set).
    /// </summary>
    internal static bool IsStencilTestOfZero(uint loadBits1)
    {
        if ((loadBits1 & 0xc0) == 0 || (loadBits1 & 0x30) == 0x30) return false;
        uint bits = loadBits1;
        if ((bits & 0x80) == 0) bits = (bits & 0xfffff) | ((bits & 0xfff00) << 12);
        uint frontPass = bits >> 8 & 7, frontFail = bits >> 11 & 7, frontDepthFail = bits >> 14 & 7, frontFunc = bits >> 17 & 7;
        uint backPass = bits >> 20 & 7, backFail = bits >> 23 & 7, backDepthFail = bits >> 26 & 7, backFunc = bits >> 29;
        bool keep = frontPass == 0 && frontFail == 0 && frontDepthFail == 0 && backPass == 0 && backFail == 0 && backDepthFail == 0;
        return keep && frontFunc is 2 or 7 && backFunc is 2 or 7;
    }
    /// <summary>R_HW_CreateDepthStencilState's compare of a source pass (s_depthTestTable) for the scene's depth profile.</summary>
    internal static WorldProgramCompare DepthCompare(uint loadBits1, DepthProfile profile)
    {
        var source = (loadBits1 >> 2 & 3) switch { 0 => WorldProgramCompare.Always, 1 => WorldProgramCompare.Greater, 2 => WorldProgramCompare.Equal, _ => WorldProgramCompare.GreaterEqual };
        if (profile == DepthProfile.SourceReversed) return source;
        return source switch
        {
            WorldProgramCompare.Greater => WorldProgramCompare.Less,
            WorldProgramCompare.GreaterEqual => WorldProgramCompare.LessEqual,
            _ => source
        };
    }
    internal Publication Capture(T6FxMaterials.Material material, T6FxMaterials.Pass pass,
        T6FxViewConstants frame, int vertexStride, IReadOnlyList<WorldProgramVertexAttribute> attributes,
        DepthProfile depthProfile = DepthProfile.SourceReversed)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        // R_HW_CreateDepthStencilState, R_HW_CreateRasterizerState: unsupported stencil, polygon offset and wireframe
        // must not be silently dropped. The alpha-test bits of loadBits[0] (0x800 disable, 0x3000 function) are
        // fixed-function state no DX11 state object reads (R_HW_CreateBlendState 008e0ce0 reads bits 0..11 and
        // 16..28, R_HW_CreateRasterizerState 008e0f20 bits 14..15 and 31): the authored pixel program carries its
        // own clip, so they are published as retail does, through the program alone.
        if ((pass.LoadBits1 & ~15u) != 0 && !IsStencilTestOfZero(pass.LoadBits1) || (pass.LoadBits0 & 0x80000000u) != 0)
            throw new NotSupportedException($"FX '{material.Name}' requires a state not represented by indexed scene programs.");
        var constants = frame.Capture(pass);
        // The pipeline of a pass is a function of immutable inputs (the pass, its stride, the attribute list, the depth
        // profile): resolve it once by identity instead of rebuilding the SHA/attribute/sampler key string per draw.
        var request = new ProgramRequest(pass, vertexStride, attributes, depthProfile);
        if (resolved.TryGetValue(request, out var known))
            return new(known.Program, constants.Data, known.FloatZ);
        string pipelineKey = pass.Vertex.Sha256 + "/" + pass.Pixel.Sha256 + "/" + pass.LoadBits0 + "/" + pass.LoadBits1 + "/" + vertexStride + "/" + depthProfile
            + "/" + string.Join(";", attributes.Select(a => $"{a.Semantic}:{a.SemanticIndex}:{a.Format}:{a.Offset}"))
            + "/" + string.Join(";", pass.Dynamic.Concat(pass.Stable).Where(a => a.Type is T6MaterialArgumentType.MaterialPixelSampler or T6MaterialArgumentType.CodePixelSampler)
                .Select(a => $"{a.Type}:{a.Location}:{a.Value}:{a.Texture?.SamplerState}:{a.Texture?.Image.Format}:" +
                    (a.Texture is { } t ? string.Join(":", t.Image.Mips.Select(m => m.Width + "x" + m.Height + ":" + m.RowPitch + ":" + m.Sha256)) : "code")));
        if (cached.TryGetValue(pipelineKey, out var existing))
        {
            resolved[request] = existing;
            return new(existing.Program, constants.Data, existing.FloatZ);
        }
        if (programs.Count >= ResourceLimit) throw new InvalidOperationException("FX captured program budget exceeded.");
        var textures = new List<WorldProgramTextureBinding>(); var samplers = new List<WorldProgramSamplerBinding>(); int floatZ = -1;
        var samplerRegisters = new HashSet<int>(); var textureRegisters = new HashSet<int>();
        foreach (var a in pass.Dynamic.Concat(pass.Stable).Where(a => a.Type is T6MaterialArgumentType.MaterialPixelSampler or T6MaterialArgumentType.CodePixelSampler))
        {
            int texture = a.Location & 255, sampler = a.Location >> 8;
            if (!textureRegisters.Add(texture) || !samplerRegisters.Add(sampler)) throw new InvalidDataException("FX duplicated source texture/sampler register.");
            if (a.Type == T6MaterialArgumentType.CodePixelSampler)
            {
                if (a.Value != 18 || floatZ >= 0) throw new NotSupportedException($"FX code sampler {a.Value} needs its actual scene producer.");
                floatZ = textures.Count; textures.Add(WorldProgramTextureBinding.ViewInput(WorldProgramStage.Pixel, texture));
                // R_InitScene / R_ResolveFloatZ source codeImageSamplerStates[18]=0x61.
                samplers.Add(Sampler(sampler, 0x61));
            }
            else
            {
                var binding = a.Texture ?? throw new InvalidDataException("FX missing owned material image.");
                if (binding.IsMatureContent != 0) throw new NotSupportedException("FX mature-content image requires actual hide-content frame policy.");
                string identity = binding.Image.Format + ":" + string.Join(":", binding.Image.Mips.Select(m => m.Sha256));
                if (!images.TryGetValue(identity, out var image))
                {
                    var format = Format(binding.Image.Format);
                    long bytes = binding.Image.Mips.Sum(m => (long)m.ByteCount);
                    if (images.Count >= ResourceLimit || bytes > ImageBudget - imageBytes) throw new InvalidOperationException("FX owned image budget exceeded.");
                    image = world.CreateCapturedTexture(format, binding.Image.Mips.Select(m => new WorldProgramMip(m.Width, m.Height, m.RowPitch, m.Bytes.ToArray())).ToArray());
                    try { images.Add(identity, image); imageBytes += bytes; } catch { image.Dispose(); throw; }
                }
                textures.Add(new(WorldProgramStage.Pixel, texture, image));
                samplers.Add(Sampler(sampler, binding.SamplerState));
            }
        }
        uint b = pass.LoadBits0;
        var graphics = new WorldIndexedProgramDescription()
        {
            DebugName = material.Name + "/" + pass.Vertex.Sha256 + "/" + pass.Pixel.Sha256,
            BytecodeFormat = WorldShaderBytecodeFormat.Dxbc,
            VertexProgram = pass.Vertex.Bytecode,
            PixelProgram = pass.Pixel.Bytecode,
            VertexStride = vertexStride, Attributes = attributes, Constants = constants.Layout, Textures = textures, Samplers = samplers,
            IndexFormat = WorldProgramIndexFormat.UInt16, Topology = WorldProgramTopology.TriangleList,
            BlendEnabled = (b & 0x700) != 0, SourceColor = Blend(b & 15), DestinationColor = Blend(b >> 4 & 15),
            SourceAlpha = Blend(b >> 16 & 15), DestinationAlpha = Blend(b >> 20 & 15),
            ColorOperation = Operation(b >> 8 & 7), AlphaOperation = Operation(b >> 24 & 7),
            ColorWriteMask = ((b & 0x8000000) != 0 ? 7 : 0) | ((b & 0x10000000) != 0 ? 8 : 0),
            DepthEnabled = (pass.LoadBits1 & 2) == 0, DepthWrite = (pass.LoadBits1 & 1) != 0,
            // Source runtime uses reversed depth; s_depthTestTable=(8,5,3,7), mirrored for a forward-depth scene.
            DepthCompare = DepthCompare(pass.LoadBits1, depthProfile),
            Cull = (b >> 14 & 3) switch { 1 => WorldProgramCull.None, 2 => WorldProgramCull.Back, 3 => WorldProgramCull.Front, _ => throw new InvalidDataException("Invalid source FX cull mode.") },
            DepthClip = true,
            DepthEncoding = WorldProgramDepthEncoding.InvocationProjection
        };
        WorldIndexedProgram program = world.CreateIndexedProgram(graphics);
        try { programs.Add(program); cached.Add(pipelineKey, (program, floatZ)); } catch { programs.Remove(program); program.Dispose(); throw; }
        resolved[request] = (program, floatZ);
        return new(program, constants.Data, floatZ);
    }
    internal static WorldIndexedDrawDescription Draw(Publication publication, ReadOnlyMemory<byte> vertices,
        ReadOnlyMemory<uint> indices, WorldIndexedComposition composition, WorldViewTexture? producedFloatZ)
    {
        if (publication.FloatZBinding >= 0 && producedFloatZ is null)
            throw new InvalidOperationException("Zfeather FX requires the actual FLOATZ producer for this view.");
        return new() { Program = publication.Program, Vertices = vertices, Indices = indices,
            Constants = publication.Constants, Composition = composition,
            ViewTextures = publication.FloatZBinding < 0 ? [] : [new(publication.FloatZBinding, WorldViewTextureReference.Owned(producedFloatZ!))] };
    }
    // Original resolver program and geometry are mandatory. This describes the
    // original pass; caller must authenticate that its input depth profile matches
    // source reversed depth (including MSAA sample count). No conversion is inferred.
    internal static WorldViewPassDescription ResolveFloatZ(Publication resolver, ReadOnlyMemory<byte> vertices,
        ReadOnlyMemory<uint> indices, WorldViewTexture output, WorldViewCamera camera, bool authenticatedSourceDepthProfile)
    {
        if (!authenticatedSourceDepthProfile) throw new NotSupportedException("Original FLOATZ resolver requires the authenticated source depth profile.");
        if (resolver.FloatZBinding < 0) throw new InvalidDataException("Original FLOATZ resolver did not declare its depth input.");
        return new()
        {
            DebugName = "T6 original FLOATZ resolve", Camera = camera, Kinds = WorldViewKinds.Main,
            Phase = WorldViewPhase.AfterOpaque, Operation = WorldViewPassOperation.IndexedDraw,
            Output = WorldViewTextureReference.Owned(output), OutputLoad = WorldViewOutputLoad.Clear,
            Draw = new() { Program = resolver.Program, Vertices = vertices, Indices = indices, Constants = resolver.Constants },
            Bindings = [new(resolver.FloatZBinding, WorldViewTextureReference.SceneDepth)]
        };
    }
    WorldProgramSamplerBinding Sampler(int register, byte state)
    {
        // Original R_HW_ForceSamplerState filter table depends on r_texFilterQuality.
        // Exact original 36-entry filter table, quality 0..2 and bit4 column.
        int[] filters = [0,1,0,1,20,20,20,20,20,20,149,149,0,1,0,1,20,21,85,85,85,85,149,149,0,1,0,1,21,21,85,85,85,85,149,149];
        int filter = state & 7;
        if (filter > 5) throw new InvalidDataException("Source sampler filter outside table.");
        int native = filters[(filter + textureQuality * 6) * 2 + ((state >> 4) & 1)];
        WorldProgramFilter mapped = native switch { 0 => WorldProgramFilter.Point, 20 => WorldProgramFilter.Bilinear,
            21 => WorldProgramFilter.Trilinear, 85 => WorldProgramFilter.Anisotropic,
            _ => throw new NotSupportedException($"Original D3D filter {native} requires a generic mixed/comparison sampler mode.") };
        return new(WorldProgramStage.Pixel, register)
        {
            Filter = mapped,
            MaxAnisotropy = 1 << textureQuality,
            AddressU = (state & 32) == 0 ? WorldProgramAddress.Wrap : WorldProgramAddress.Clamp,
            AddressV = (state & 64) == 0 ? WorldProgramAddress.Wrap : WorldProgramAddress.Clamp,
            AddressW = (state & 128) == 0 ? WorldProgramAddress.Wrap : WorldProgramAddress.Clamp,
            MinimumLod = -float.MaxValue, MaximumLod = float.MaxValue
        };
    }
    internal static bool TryFormat(int format, out WorldProgramFormat result)
    {
        switch (format)
        {
            case 28: result = WorldProgramFormat.Rgba8; return true;
            case 29: result = WorldProgramFormat.Rgba8Srgb; return true;
            case 71: result = WorldProgramFormat.Bc1; return true;
            case 72: result = WorldProgramFormat.Bc1Srgb; return true;
            case 74: result = WorldProgramFormat.Bc2; return true;
            case 75: result = WorldProgramFormat.Bc2Srgb; return true;
            case 77: result = WorldProgramFormat.Bc3; return true;
            case 78: result = WorldProgramFormat.Bc3Srgb; return true;
            default: result = default; return false;
        }
    }
    static WorldProgramFormat Format(int format) => TryFormat(format, out var result)
        ? result
        : throw new NotSupportedException($"FX original DXGI image format {format} requires a generic captured texture format.");
    static WorldProgramBlendFactor Blend(uint value) => value switch
    {
        0 or 1 => WorldProgramBlendFactor.Zero, 2 => WorldProgramBlendFactor.One, 3 => WorldProgramBlendFactor.SourceColor,
        4 => WorldProgramBlendFactor.InverseSourceColor, 5 => WorldProgramBlendFactor.SourceAlpha, 6 => WorldProgramBlendFactor.InverseSourceAlpha,
        7 => WorldProgramBlendFactor.DestinationAlpha, 8 => WorldProgramBlendFactor.InverseDestinationAlpha,
        9 => WorldProgramBlendFactor.DestinationColor, 10 => WorldProgramBlendFactor.InverseDestinationColor,
        _ => throw new InvalidDataException("Invalid source FX blend factor.")
    };
    static WorldProgramBlendOperation Operation(uint value) => value switch
    {
        0 or 1 => WorldProgramBlendOperation.Add, 2 => WorldProgramBlendOperation.Subtract, 3 => WorldProgramBlendOperation.ReverseSubtract,
        4 => WorldProgramBlendOperation.Minimum, 5 => WorldProgramBlendOperation.Maximum,
        _ => throw new InvalidDataException("Invalid source FX blend operation.")
    };
    public void Dispose()
    {
        if (disposed) return;
        retiring = true;
        // Retryable: retain each handle until successful release; caller first retires draws.
        while (programs.Count != 0) { programs[^1].Dispose(); programs.RemoveAt(programs.Count - 1); }
        foreach (var key in images.Keys.ToArray()) { images[key].Dispose(); images.Remove(key); }
        cached.Clear(); resolved.Clear(); imageBytes = 0; disposed = true;
    }
}
