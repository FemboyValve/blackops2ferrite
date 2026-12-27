using Ferrite.Managed;
using T6.Content.Ui;

namespace T6.Content.FerriteUi;

// ============================================================================
// What the retail 2D back end does with a material: RB_DrawUIQuadsCmd (t6mp 007442c0) draws every UI quad with
// RB_SetTessTechnique(material, 2) + R_SetupPass(pass 0), so the technique-2 pass 0 decides the pixel shader, the
// GfxStateBits (blend, alpha test, colour write) and the sampled image. This class reads that once per material and
// classifies it into what the Ferrite canvas can reproduce exactly. Bit layout: ghidra_types.h GFXS0_* (blend
// src/dst/op rgb at 0/4/8, ATEST_DISABLE 0x800, ATEST_GE_128 0x1000, COLORWRITE_RGB 0x08000000) and the GFXS_BLEND_*
// / GFXS_BLENDOP_* enums. A pass whose pixel shader is one of the transcribed special shaders (LuiSpecialShaders) is
// drawn as a Ferrite UI material: its constant and sampler arguments are resolved here the way R_SetupPass binds them
// (R_SetPassShaderStableArguments: constants at their cbuffer byte location, samplers by texture/sampler index) and
// each material texture's sampler state is translated like R_HW_ForceSamplerState.
// ============================================================================

/// <summary>The pixel shader of a UI material's technique-2 pass, as far as the canvas port reproduces it.</summary>
internal enum LuiShaderKind
{
    /// <summary>vertcolorsimple (technique set trivial_*): vertex colour * texture sample.</summary>
    Trivial,
    /// <summary>sw4_2d_alphafont: vertex colour, alpha multiplied by the atlas alpha (coverage).</summary>
    AlphaFont,
    /// <summary>A transcribed special shader (<see cref="LuiSpecialShaders"/>), drawn as a Ferrite UI material.</summary>
    Special,
    /// <summary>Any other sw4_2d_* shader (yuv420, anim_icon, tile, globe, ...): not reproduced; reported.</summary>
    Unsupported,
}

/// <summary>The (src, dst, op) RGB blend of technique-2 pass 0, as canvas-reproducible classes.</summary>
internal enum LuiBlendKind
{
    /// <summary>SRCALPHA, INVSRCALPHA, ADD.</summary>
    Alpha,
    /// <summary>SRCALPHA, ONE, ADD.</summary>
    AlphaAdditive,
    /// <summary>ONE, ONE, ADD.</summary>
    Additive,
    /// <summary>ONE, INVSRCALPHA, ADD (premultiplied-alpha materials).</summary>
    PremultipliedOver,
    /// <summary>Blending disabled (BLENDOP_DISABLED, or ONE, ZERO, ADD).</summary>
    Opaque,
    /// <summary>Anything else: reported, not drawn.</summary>
    Unsupported,
}

/// <summary>GFXS0 alpha test of the pass.</summary>
internal enum LuiAlphaTest { Disabled, GreaterThanZero, GreaterOrEqual128 }

/// <summary>The technique-2 pass-0 state of one zone Material (see the file header).</summary>
internal sealed class LuiMaterialState
{
    const uint BlendDisabledOp = 0;
    const uint BlendOpAdd = 1;
    const uint BlendZero = 1, BlendOne = 2, BlendSrcAlpha = 5, BlendInvSrcAlpha = 6;
    const uint AlphaTestDisable = 0x800;
    const uint AlphaTestGe128 = 0x1000;
    const uint ColorWriteRgb = 0x08000000;
    /// <summary>The code image R_AddCmdDrawUIQuadsReplaceImage replaces (TEXTURE_SRC_CODE 0x1c).</summary>
    public const uint ReplacedCodeImage = 0x1c;

    public required uint Header { get; init; }
    public required string Name { get; init; }
    public required string TechniqueSet { get; init; }
    public string PixelShader { get; init; } = "";
    public uint LoadBits0 { get; init; }
    public uint LoadBits1 { get; init; }
    public LuiShaderKind Shader { get; init; }
    public LuiBlendKind Blend { get; init; }
    public LuiAlphaTest AlphaTest { get; init; }
    public bool ColorWrite { get; init; }
    public bool Premultiplied { get; init; }

    /// <summary>The image pass 0 samples through its one material sampler; null when it samples none.</summary>
    public string? Image { get; init; }

    /// <summary>Pass 0 samples code image 0x1c, the one DrawUIQuadsReplaceImage substitutes.</summary>
    public bool SamplesReplacedImage { get; init; }

    /// <summary>Why this material cannot be drawn exactly (null when it can).</summary>
    public string? Problem { get; init; }

    /// <summary><see cref="LuiShaderKind.Special"/>: the transcribed shader and how its parameters are fed.</summary>
    public LuiSpecialBinding? Special { get; init; }

    public string Describe() =>
        $"'{Name}' (techset {TechniqueSet}, ps {PixelShader}, loadBits {LoadBits0:x8}/{LoadBits1:x8}, {Shader}, {Blend}, " +
        $"image {Image ?? (SamplesReplacedImage ? "<code 0x1c>" : "<none>")})";

    /// <summary>Reads the technique-2 pass-0 state of the material at <paramref name="header"/>.</summary>
    public static LuiMaterialState Resolve(T6UiAssets assets, uint header)
    {
        var material = assets.MaterialAt(header);
        string name = material.Name;
        string techniqueSet = material.TechniqueSetName;
        T6MaterialTechnique? technique;
        try
        {
            technique = material.Technique(T6UiMaterial.TechniqueUnlit);
        }
        catch (InvalidDataException error)
        {
            return Broken(header, name, techniqueSet, $"technique 2 unreadable: {error.Message}");
        }
        if (technique is null || technique.Passes.Count == 0)
            return Broken(header, name, techniqueSet, "no technique 2 (TECHNIQUE_UNLIT)");

        var pass = technique.Passes[0];
        uint bits0 = pass.LoadBits0;
        var samplers = pass.MaterialSamplers.Select(a => a.Texture!.Value.ImageName)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool replaced = pass.StableArguments.Any(a =>
            a.Type == T6MaterialArgumentType.CodePixelSampler && a.Value == ReplacedCodeImage);

        LuiShaderKind shader = ShaderOf(pass.PixelShader, out string shaderBase);
        LuiBlendKind blend = BlendOf(bits0);
        string? problem = null;
        LuiSpecialBinding? special = null;
        if (shader == LuiShaderKind.Unsupported)
            problem = $"special 2D shader (technique set '{techniqueSet}', pixel shader '{pass.PixelShader}') is not reproduced";
        else if (blend == LuiBlendKind.Unsupported)
            problem = $"blend src {bits0 & 0xf} dst {(bits0 >> 4) & 0xf} op {(bits0 >> 8) & 7} has no canvas equivalent";
        else if (shader == LuiShaderKind.Special)
            special = LuiSpecialBinding.Resolve(material, pass, LuiSpecialShaders.ByPixelShader[shaderBase], blend, out problem);
        else if (samplers.Count > 1)
            problem = $"pass 0 samples {samplers.Count} material images ({string.Join(", ", samplers)})";
        else if (samplers.Count == 0 && !replaced)
            problem = "pass 0 samples no material image";

        return new LuiMaterialState
        {
            Header = header,
            Name = name,
            TechniqueSet = techniqueSet,
            PixelShader = pass.PixelShader,
            LoadBits0 = bits0,
            LoadBits1 = pass.LoadBits1,
            Shader = shader,
            Blend = blend,
            AlphaTest = (bits0 & AlphaTestDisable) != 0 ? LuiAlphaTest.Disabled
                : (bits0 & AlphaTestGe128) != 0 ? LuiAlphaTest.GreaterOrEqual128 : LuiAlphaTest.GreaterThanZero,
            ColorWrite = (bits0 & ColorWriteRgb) != 0,
            Premultiplied = material.Premultiplied,
            Image = samplers.Count == 1 ? samplers[0] : null,
            SamplesReplacedImage = replaced,
            Problem = problem,
            Special = special,
        };
    }

    static LuiMaterialState Broken(uint header, string name, string techniqueSet, string problem) => new()
    {
        Header = header,
        Name = name,
        TechniqueSet = techniqueSet,
        Shader = LuiShaderKind.Unsupported,
        Blend = LuiBlendKind.Unsupported,
        Problem = problem,
    };

    // Classified by the pass's pixel shader, named pimp_shader_<base>_<8 hex>.hlsl in the zone. The two reproduced
    // shaders, as their retail ps_4_0 bytecode reads (fxc /dumpbin of the zone's MaterialPixelShader programs):
    //   vertcolorsimple  (technique set trivial_*):          o0 = sample(t0, uv) * colour
    //   sw4_2d_alphafont (technique set sw4_2d_alphafont_*): o0 = (1, 1, 1, sample(t0, uv).a) * colour
    static LuiShaderKind ShaderOf(string pixelShader, out string baseName)
    {
        string name = pixelShader;
        if (name.StartsWith("pimp_shader_", StringComparison.Ordinal))
            name = name["pimp_shader_".Length..];
        if (name.EndsWith(".hlsl", StringComparison.Ordinal))
            name = name[..^".hlsl".Length];
        int hash = name.LastIndexOf('_');
        // The hash is printed without leading zeros (pimp_shader_trivial_c1b984e.hlsl): 1..8 hex digits.
        if (hash > 0 && name.Length - hash - 1 is >= 1 and <= 8 && name[(hash + 1)..].All(Uri.IsHexDigit))
            name = name[..hash];
        baseName = name;
        return name switch
        {
            "vertcolorsimple" => LuiShaderKind.Trivial,
            "sw4_2d_alphafont" => LuiShaderKind.AlphaFont,
            _ => LuiSpecialShaders.ByPixelShader.ContainsKey(name) ? LuiShaderKind.Special : LuiShaderKind.Unsupported,
        };
    }

    static LuiBlendKind BlendOf(uint bits0)
    {
        uint src = bits0 & 0xf, dst = (bits0 >> 4) & 0xf, op = (bits0 >> 8) & 7;
        if (op == BlendDisabledOp)
            return LuiBlendKind.Opaque;
        if (op != BlendOpAdd)
            return LuiBlendKind.Unsupported;
        return (src, dst) switch
        {
            (BlendSrcAlpha, BlendInvSrcAlpha) => LuiBlendKind.Alpha,
            (BlendSrcAlpha, BlendOne) => LuiBlendKind.AlphaAdditive,
            (BlendOne, BlendOne) => LuiBlendKind.Additive,
            (BlendOne, BlendInvSrcAlpha) => LuiBlendKind.PremultipliedOver,
            (BlendOne, BlendZero) => LuiBlendKind.Opaque,
            _ => LuiBlendKind.Unsupported,
        };
    }
}

/// <summary>A constant write of a special pass: <see cref="Count"/> floats at lane <see cref="Lane"/> of the UI
/// material parameter <see cref="Register"/> (the index into <see cref="LuiSpecialShader.Constants"/>), from a code
/// constant (<see cref="CodeConstant"/>, row <see cref="Row"/>) or literal values.</summary>
internal readonly record struct LuiSpecialConstant(int Register, int Lane, int Count, int CodeConstant, int Row, float[]? Values);

/// <summary>A texture parameter of a special pass: the material image, or the code image (<see cref="CodeImage"/>
/// >= 0: gfxCmdBufSourceState.input.codeImages[index], resolved at the draw), and its retail sampler.</summary>
internal readonly record struct LuiSpecialTexture(string Image, byte SamplerState, SamplerState Sampler, int CodeImage = -1);

/// <summary>
/// How a transcribed special shader is fed for one material: its UI-material blend mode, the constant writes of the
/// pass's arguments (per-primitive, per-object and stable, in argument order) and one texture per shader texture
/// parameter.
/// </summary>
internal sealed class LuiSpecialBinding
{
    // GfxStateBits / MaterialShaderArgument constants (ghidra_types.h).
    const int ConstantRegisterBytes = 16;

    /// <summary>r_texFilterQuality's registered default (gfx_d3d_r_dvars: DVAR_TYPE_INT 1, domain 0..2, archive).</summary>
    public const int TexFilterQualityDefault = 1;

    public required LuiSpecialShader Shader { get; init; }
    public required MaterialBlendMode Blend { get; init; }
    public required IReadOnlyList<LuiSpecialConstant> Constants { get; init; }
    public required IReadOnlyList<LuiSpecialTexture> Textures { get; init; }

    /// <summary>The number of constant registers the shader's parameters span.</summary>
    public int ConstantRegisters => Shader.Constants.Count;

    /// <summary>The code constants the pass reads (CONST_SRC_CODE_* indices).</summary>
    public IEnumerable<int> CodeConstants => Constants.Where(c => c.Values is null).Select(c => c.CodeConstant).Distinct();

    // RB_InitBackendGlobalStructs (t6mp 00749ec0, reference r_init_pc/r_init.cpp): the code images' sampler states
    // (gfxCmdBufInput.codeImageSamplerStates) of the code images the transcriptions sample: 8 feedbackSampler
    // (0xe2, `mov word ptr [03a5f6f3], 0xe265`), 0x21 ui3dSampler (0x72, `mov word ptr [03a5f70c], 0x7261`).
    static byte? CodeImageSamplerState(uint codeImage) => codeImage switch
    {
        8 => 0xe2,
        // Paired t6mp 00749e45 (R_UpdateBackendGlobalStructs, called by
        // RB_InitBackendGlobalStructs): [03a5f6f6] = 62626262, first byte
        // is codeImageSamplerStates[10], resolvedScene (name at 00749e27).
        10 => 0x62,
        // TEXTURE_SRC_CODE_REPLACE_IMAGE (0x1c): RB_DrawUIQuadsCmd substitutes the replacement material's first
        // texture (UI icons use linear clamp 0xe2).
        LuiMaterialState.ReplacedCodeImage => 0xe2,
        0x21 => 0x72,
        _ => null,
    };

    public static LuiSpecialBinding? Resolve(T6UiMaterial material, T6MaterialPass pass, IReadOnlyList<LuiSpecialShader> candidates,
                                             LuiBlendKind blend, out string? problem)
    {
        problem = null;
        byte[]? program = material.PixelShaderProgram(T6UiMaterial.TechniqueUnlit, 0);
        string checksum = program is { Length: >= 20 } ? Convert.ToHexStringLower(program.AsSpan(4, 16)) : "";
        LuiSpecialShader? shader = candidates.FirstOrDefault(c => c.Checksum == checksum);
        if (shader is null)
        {
            problem = $"pixel shader '{pass.PixelShader}' has DXBC checksum {checksum}, not a transcribed one " +
                      $"({string.Join(", ", candidates.Select(c => $"{c.ZoneName} {c.Checksum}"))})";
            return null;
        }
        if (shader.VertexHlsl is not null)
        {
            byte[]? vertex = material.VertexShaderProgram(T6UiMaterial.TechniqueUnlit, 0);
            string vertexChecksum = vertex is { Length: >= 20 } ? Convert.ToHexStringLower(vertex.AsSpan(4, 16)) : "";
            if (vertexChecksum != shader.VertexChecksum)
            {
                problem = $"vertex shader '{pass.VertexShader}' has DXBC checksum {vertexChecksum}, not the transcribed " +
                          $"{shader.VertexZoneName} ({shader.VertexChecksum})";
                return null;
            }
        }
        MaterialBlendMode? mode = blend switch
        {
            // R_SetupPass blend -> the UI material blend with the same equation (straight shader output).
            LuiBlendKind.Alpha => MaterialBlendMode.Translucent,              // SRCALPHA, INVSRCALPHA
            LuiBlendKind.Additive => MaterialBlendMode.Additive,              // ONE, ONE
            LuiBlendKind.PremultipliedOver => MaterialBlendMode.AlphaComposite, // ONE, INVSRCALPHA
            LuiBlendKind.Opaque => MaterialBlendMode.Opaque,                  // disabled / ONE, ZERO
            _ => null,
        };
        if (mode is null)
        {
            problem = $"blend {blend} has no UI material blend mode";
            return null;
        }

        int ParameterOf(int buffer, int register)
        {
            for (int k = 0; k < shader.Constants.Count; ++k)
                if (shader.Constants[k].Buffer == buffer && shader.Constants[k].Register == register)
                    return k;
            return -1;
        }

        var constants = new List<LuiSpecialConstant>();
        var textures = new LuiSpecialTexture?[shader.Textures.Count];
        foreach (var argument in pass.DynamicArguments.Concat(pass.StableArguments))
        {
            switch (argument.Type)
            {
                case T6MaterialArgumentType.CodeVertexConst:
                case T6MaterialArgumentType.MaterialVertexConst:
                case T6MaterialArgumentType.LiteralVertexConst:
                case T6MaterialArgumentType.CodePixelConst:
                case T6MaterialArgumentType.MaterialPixelConst:
                case T6MaterialArgumentType.LiteralPixelConst:
                {
                    bool vertexStage = argument.Type is T6MaterialArgumentType.CodeVertexConst or
                        T6MaterialArgumentType.MaterialVertexConst or T6MaterialArgumentType.LiteralVertexConst;
                    int register = argument.Location / ConstantRegisterBytes, lane = argument.Location % ConstantRegisterBytes / 4;
                    int count = argument.Size / 4;
                    bool code = argument.Type is T6MaterialArgumentType.CodePixelConst or T6MaterialArgumentType.CodeVertexConst;
                    int parameter = ParameterOf(argument.Buffer, register);
                    if (parameter < 0)
                    {
                        // A vertex constant no transcription reads feeds only SV_Position (the world-view-projection
                        // rows), which the canvas computes; every pixel constant must be a declared parameter.
                        if (vertexStage)
                            break;
                        problem = $"pixel constant at cb{argument.Buffer} byte {argument.Location} size {argument.Size} is not a parameter of {shader.ZoneName}";
                        return null;
                    }
                    if (argument.Location % 4 != 0 || argument.Size % 4 != 0 || count == 0 || lane + count > 4 && !code)
                    {
                        problem = $"constant at cb{argument.Buffer} byte {argument.Location} size {argument.Size} does not map onto one register";
                        return null;
                    }
                    if (code)
                    {
                        // u.codeConst: index u16, firstRow u8, rowCount u8 (one float4 row per register).
                        int index = (int)(argument.Value & 0xffff), firstRow = (int)((argument.Value >> 16) & 0xff);
                        int rowCount = (int)(argument.Value >> 24);
                        if (lane != 0 || argument.Size != rowCount * ConstantRegisterBytes)
                        {
                            problem = $"code constant {index} rows {firstRow}+{rowCount} at cb{argument.Buffer} byte {argument.Location} size {argument.Size} does not map onto whole registers";
                            return null;
                        }
                        for (int row = 0; row < rowCount; ++row)
                        {
                            int rowParameter = ParameterOf(argument.Buffer, register + row);
                            if (rowParameter < 0)
                            {
                                problem = $"code constant {index} row {firstRow + row} (cb{argument.Buffer} register {register + row}) is not a parameter of {shader.ZoneName}";
                                return null;
                            }
                            var write = new LuiSpecialConstant(rowParameter, 0, 4, index, firstRow + row, null);
                            if (!constants.Contains(write))   // the vertex and pixel stages read the same code constant
                                constants.Add(write);
                        }
                    }
                    else
                    {
                        float[] values = argument.Constant is { } c ? [c.X, c.Y, c.Z, c.W] : argument.Literal!;
                        constants.Add(new LuiSpecialConstant(parameter, lane, count, -1, 0, values[..count]));
                    }
                    break;
                }
                case T6MaterialArgumentType.MaterialPixelSampler:
                case T6MaterialArgumentType.CodePixelSampler:
                {
                    int slot = -1;
                    for (int i = 0; i < shader.Textures.Count; ++i)
                        if (shader.Textures[i].Texture == argument.TextureIndex)
                            slot = i;
                    if (slot < 0 || shader.Textures[slot].Sampler != argument.SamplerIndex)
                    {
                        problem = $"sampler argument t{argument.TextureIndex}/s{argument.SamplerIndex} is not a texture of the transcription";
                        return null;
                    }
                    if (argument.Type == T6MaterialArgumentType.CodePixelSampler)
                    {
                        // R_SetupPassPerObjectArgs / stable args: codeImages[u] through codeImageSamplerStates[u].
                        uint codeImage = argument.Value & 0xffff;
                        if (CodeImageSamplerState(codeImage) is not { } codeState)
                        {
                            problem = $"code image {codeImage}'s sampler state is not transcribed";
                            return null;
                        }
                        var codeSampler = SamplerOf(codeState, TexFilterQualityDefault, out string? codeProblem);
                        if (codeSampler is null)
                        {
                            problem = $"code image {codeImage} sampler state {codeState:x2}: {codeProblem}";
                            return null;
                        }
                        textures[slot] = new LuiSpecialTexture("", codeState, codeSampler.Value, (int)codeImage);
                        break;
                    }
                    var texture = argument.Texture!.Value;
                    var sampler = SamplerOf(texture.SamplerState, TexFilterQualityDefault, out string? samplerProblem);
                    if (sampler is null)
                    {
                        problem = $"image '{texture.ImageName}' sampler state {texture.SamplerState:x2}: {samplerProblem}";
                        return null;
                    }
                    textures[slot] = new LuiSpecialTexture(texture.ImageName, texture.SamplerState, sampler.Value);
                    break;
                }
            }
        }
        for (int parameter = 0; parameter < shader.Constants.Count; ++parameter)
        {
            if (!constants.Any(c => c.Register == parameter))
            {
                problem = $"no pass argument writes constant parameter {parameter} ('{shader.Constants[parameter].Name}')";
                return null;
            }
        }
        for (int i = 0; i < textures.Length; ++i)
        {
            if (textures[i] is null)
            {
                problem = $"no pass argument binds texture '{shader.Textures[i].Name}'";
                return null;
            }
        }
        return new LuiSpecialBinding
        {
            Shader = shader,
            Blend = mode.Value,
            Constants = constants,
            Textures = [.. textures.Select(t => t!.Value)],
        };
    }

    // t6mp 0073f840 / engine 008acc00 R_HW_ForceSamplerState: filter = table[((state & 7) + quality * 6) * 2 +
    // ((state >> 4) & 1)] (D3D11_FILTER), MaxAnisotropy = 1 << quality, AddressU/V = CLAMP when state bit 5/6 is set
    // else WRAP (bit 7 is W, unused by 2D textures), MipLODBias 0, LOD range unbounded.
    static readonly uint[] FilterTable =
    [
        0x00, 0x01, 0x00, 0x01, 0x14, 0x14, 0x14, 0x14, 0x14, 0x14, 0x95, 0x95,   // r_texFilterQuality 0
        0x00, 0x01, 0x00, 0x01, 0x14, 0x15, 0x55, 0x55, 0x55, 0x55, 0x95, 0x95,   // 1
        0x00, 0x01, 0x00, 0x01, 0x15, 0x15, 0x55, 0x55, 0x55, 0x55, 0x95, 0x95,   // 2
    ];

    public static SamplerState? SamplerOf(byte samplerState, int quality, out string? problem)
    {
        problem = null;
        int filter = samplerState & 7;
        if (filter > 5)
        {
            problem = $"filter {filter} is outside R_HW_ForceSamplerState's table";
            return null;
        }
        uint d3d = FilterTable[(filter + quality * 6) * 2 + ((samplerState >> 4) & 1)];
        TextureFilter? mapped = d3d switch
        {
            0x00 => TextureFilter.Point,        // D3D11_FILTER_MIN_MAG_MIP_POINT
            0x14 => TextureFilter.Bilinear,     // D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT
            0x15 => TextureFilter.Trilinear,    // D3D11_FILTER_MIN_MAG_MIP_LINEAR
            0x55 => TextureFilter.Anisotropic,  // D3D11_FILTER_ANISOTROPIC
            _ => null,                          // MIN_MAG_POINT_MIP_LINEAR (0x01), comparison (0x95)
        };
        if (mapped is null)
        {
            problem = $"D3D11 filter 0x{d3d:x2} has no UI sampler equivalent";
            return null;
        }
        return new SamplerState(mapped.Value,
            (samplerState & 0x20) != 0 ? TextureAddress.Clamp : TextureAddress.Wrap,
            (samplerState & 0x40) != 0 ? TextureAddress.Clamp : TextureAddress.Wrap,
            1 << quality);
    }
}
