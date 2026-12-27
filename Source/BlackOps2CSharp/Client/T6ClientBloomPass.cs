using System.Numerics;
using System.Runtime.InteropServices;
using Ferrite.Managed;

namespace T6.Game;

// RB_BloomLDR (008d4f40) default-quality path over the stored Gamma2 scene. The intermediate RGB and luma
// channels stay separate until bloom_combine_hilo. Draws are queued in dependency order after the scene.
internal sealed class T6ClientBloomPass : IDisposable
{
    const string CollectionName = "T6Bloom";
    const int ReferenceHeight = 720;
    const int BloomFloatCount = 36;
    const float MinLevelRange = 1f / 16384f; // RB_SetBloomRemapConstants 008d3cb0, 0x38800000
    static readonly WorldSamplerState ClampBilinear = new(TextureFilter.Bilinear,
        TextureAddress.Clamp, TextureAddress.Clamp, TextureAddress.Clamp);

    // RT 0x26, 0x28, 0x2a, 0x2b, 0x29. r_rendertarget.cpp allocates these at one quarter,
    // one eighth or one sixteenth of the 720-line bloom reference, retaining the scene's aspect.
    const int Prefiltered = 0, Fine = 1, Coarse = 2, CoarseVertical = 3, Combined = 4;
    static readonly (string Name, int Level)[] TargetDescriptions =
    [
        ("t6/bloom_prefiltered", 2), ("t6/bloom_fine", 3), ("t6/bloom_coarse", 4),
        ("t6/bloom_coarse_vertical", 4), ("t6/bloom_combined", 3),
    ];
    static readonly string[] ExtractControls =
    [
        "bloomThresholds", "bloomInputScale", "bloomInputBias", "bloomGamma", "bloomOutputRange", "bloomOutputBlack",
        "bloomLumaPacking",
    ];
    static readonly string[] CombineControls =
    ["bloomRgbHigh", "bloomRgbLow", "bloomLumaHigh", "bloomLumaLow", "bloomLumaPacking"];

    readonly World world;
    readonly List<(int Target, WorldMaterial Material)> passes = [];
    readonly float[] previous = new float[BloomFloatCount];
    WorldRenderTarget[] targets = [];
    int referenceWidth;
    bool hasConstants, disposed;

    internal WorldRenderTarget Output => targets[Combined];

    internal T6ClientBloomPass(World world)
    {
        this.world = world;
        try
        {
            ResizeTargets(ViewReferenceWidth());
            AddPass(Prefiltered, "t6/bloom_downsample", "T6BloomDownsample", DownsampleHlsl,
                ExtractControls.Select(Control).ToArray());
            AddPass(Fine, "t6/bloom_convolve", "T6BloomConvolve", ConvolveHlsl, [Texture("bloomInput", Prefiltered)]);
            // The recovered opaque coarse convolution is overwritten by these two draws before being sampled.
            AddBlur(CoarseVertical, Fine, horizontal: false);
            AddBlur(Coarse, CoarseVertical, horizontal: true);
            AddPass(Combined, "t6/bloom_combine", "T6BloomCombine", CombineHlsl,
                [Texture("bloomFine", Fine), Texture("bloomCoarse", Coarse), .. CombineControls.Select(Control)]);
            AddBlur(Fine, Combined, horizontal: false);
            AddBlur(Combined, Fine, horizontal: true);
        }
        catch
        {
            ReleaseResources();
            throw;
        }
    }

    static int ViewReferenceWidth(int current = 1280)
    {
        Vector2 viewport = Engine.Viewport.Size;
        return viewport.X > 0 && viewport.Y > 0
            ? (int)Math.Clamp(viewport.X / viewport.Y * ReferenceHeight, 16, 8192 * 4)
            : current;
    }

    void ResizeTargets(int width)
    {
        foreach (WorldRenderTarget target in targets)
            target.Dispose();
        targets = [];
        // At material creation the engine resolves a target handle to its stable name. Recreating these resources
        // after an aspect change makes the already created materials see the replacements in the current scene.
        var replacements = new List<WorldRenderTarget>(TargetDescriptions.Length);
        try
        {
            foreach ((string name, int level) in TargetDescriptions)
                replacements.Add(world.CreateRenderTarget(new WorldRenderTargetDescription
                {
                    Name = name,
                    Width = width >> level,
                    Height = ReferenceHeight >> level,
                    Format = RenderTargetFormat.Rgba16Float,
                    SceneInputs = RenderTargetSceneInputs.AfterScene,
                }));
        }
        catch
        {
            foreach (WorldRenderTarget target in replacements)
                target.Dispose();
            throw;
        }
        targets = replacements.ToArray();
        referenceWidth = width;
    }

    static WorldMaterialParameter Control(string name) => WorldMaterialParameter.CollectionVector(name, CollectionName);

    WorldMaterialParameter Texture(string name, int index) => WorldMaterialParameter.Texture(name, targets[index], ClampBilinear);

    void AddPass(int target, string name, string entry, string hlsl, WorldMaterialParameter[] parameters) =>
        passes.Add((target, world.CreateMaterial(new WorldMaterialDescription
        {
            Name = name,
            Domain = MaterialDomain.PostProcess,
            PixelEntry = entry,
            Hlsl = hlsl,
            Parameters = parameters,
        })));

    void AddBlur(int target, int source, bool horizontal)
    {
        int tapLevel = TargetDescriptions[horizontal ? source : target].Level;
        AddPass(target, horizontal ? "t6/bloom_blur_x" : "t6/bloom_blur_y", "T6BloomBlur", BlurHlsl,
            [Texture("bloomInput", source), WorldMaterialParameter.Vector("bloomBlurInfo",
                new(horizontal ? 1f : 0f, tapLevel, ReferenceHeight >> tapLevel, 0f)), Control("bloomReferenceWidth")]);
    }

    internal void Frame(ReadOnlySpan<float> bloom)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (bloom.Length != BloomFloatCount)
            throw new ArgumentException("Bloom requires nine float4 vision parameters.", nameof(bloom));

        int width = ViewReferenceWidth(referenceWidth);
        var collection = Engine.MaterialParameterCollections.GetInstance(CollectionName);
        if (targets.Length == 0 || width != referenceWidth)
        {
            ResizeTargets(width);
            hasConstants = false;
        }

        if (!hasConstants || !MemoryMarshal.AsBytes(bloom).SequenceEqual(MemoryMarshal.AsBytes(previous.AsSpan())))
        {
            PublishConstants(collection, bloom);
            collection.SetVectorParameterValue("bloomReferenceWidth", new Vector4(width, 0, 0, 0));
            bloom.CopyTo(previous);
            hasConstants = true;
        }

        foreach ((int target, WorldMaterial material) in passes)
            world.DrawMaterialToRenderTarget(targets[target], material);
    }

    static void PublishConstants(MaterialParameterCollectionInstance collection, ReadOnlySpan<float> values)
    {
        var inputBlack = new Vector4(values[..4]);
        var gamma = new Vector4(values.Slice(4, 4));
        var inputWhite = new Vector4(values.Slice(8, 4));
        var outputBlack = new Vector4(values.Slice(12, 4));
        var outputWhite = new Vector4(values.Slice(16, 4));
        var rgbHigh = new Vector4(values.Slice(20, 4));
        var rgbLow = new Vector4(values.Slice(24, 4));
        var lumaHigh = new Vector4(values.Slice(28, 4));
        var lumaLow = new Vector4(values.Slice(32, 4));

        var inputRange = OpenLevelRange(inputBlack, inputWhite);
        var inputScale = Vector4.One / inputRange;
        var outputRange = OpenLevelRange(outputBlack, outputWhite);
        // The post-process material template clamps Opacity to [0,1]. For an out-of-range authored luma,
        // pack it affinely before the linear filters and unpack it in combine. RGB remains in float texels.
        float lumaOffset = MathF.Min(0f, outputBlack.W);
        float lumaRange = MathF.Max(1f, outputBlack.W + outputRange.W) - lumaOffset;
        collection.SetVectorParameterValue("bloomThresholds", new(
            rgbHigh.W - rgbLow.W * rgbHigh.W, lumaHigh.W - lumaLow.W * lumaHigh.W, rgbHigh.W, lumaHigh.W));
        collection.SetVectorParameterValue("bloomInputScale", inputScale);
        collection.SetVectorParameterValue("bloomInputBias", -inputBlack * inputScale);
        collection.SetVectorParameterValue("bloomGamma", gamma);
        collection.SetVectorParameterValue("bloomOutputRange", outputRange);
        collection.SetVectorParameterValue("bloomOutputBlack", outputBlack);
        collection.SetVectorParameterValue("bloomLumaPacking", new(1f / lumaRange, -lumaOffset / lumaRange, lumaRange, lumaOffset));
        collection.SetVectorParameterValue("bloomRgbHigh", rgbHigh);
        collection.SetVectorParameterValue("bloomRgbLow", rgbLow);
        collection.SetVectorParameterValue("bloomLumaHigh", lumaHigh);
        collection.SetVectorParameterValue("bloomLumaLow", lumaLow);
    }

    static Vector4 OpenLevelRange(Vector4 black, Vector4 white) => new(
        OpenLevelRange(black.X, white.X), OpenLevelRange(black.Y, white.Y),
        OpenLevelRange(black.Z, white.Z), OpenLevelRange(black.W, white.W));

    static float OpenLevelRange(float black, float white) => (white <= black ? black + MinLevelRange : white) - black;

    void ReleaseResources()
    {
        foreach (var (_, material) in passes)
            material.Dispose();
        foreach (WorldRenderTarget target in targets)
            target.Dispose();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        ReleaseResources();
        if (hasConstants)
            Engine.MaterialParameterCollections.GetInstance(CollectionName).ClearParameterValues();
        disposed = true;
    }

    // Technique 2 pass 0 of bloom_downsample. RGB and Y use separate smooth thresholds before the levels curve.
    internal const string DownsampleHlsl = """
        void T6BloomDownsample(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            float2 uv = input.ScreenUV;
            float2 texel = FerriteSceneTextureSize.zw;
            precise float3 encoded = min(FerriteSceneColor(uv - texel), 1.0f);
            encoded += min(FerriteSceneColor(uv + float2(texel.x, -texel.y)), 1.0f);
            encoded += min(FerriteSceneColor(uv + float2(-texel.x, texel.y)), 1.0f);
            encoded += min(FerriteSceneColor(uv + texel), 1.0f);
            encoded *= 0.25f;
            precise float3 rgb = encoded * encoded * 4.0f;
            precise float luma = dot(rgb, float3(0.212585449f, 0.715194702f, 0.0722198486f));
            precise float2 threshold = saturate((luma - bloomThresholds.xy) / (bloomThresholds.zw - bloomThresholds.xy));
            precise float2 gate = (threshold * threshold) * mad(-2.0f, threshold, 3.0f);
            precise float4 gated = float4(rgb, luma) * gate.xxxy;
            precise float4 levels = saturate(mad(gated, bloomInputScale, bloomInputBias));
            precise float4 remapped = mad(exp2(log2(levels) * bloomGamma), bloomOutputRange, bloomOutputBlack);
            output.EmissiveColor = remapped.rgb;
            output.Opacity = mad(remapped.a, bloomLumaPacking.x, bloomLumaPacking.y);
        }
        """;

    internal const string ConvolveHlsl = """
        void T6BloomConvolve(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            uint width, height;
            bloomInput.GetDimensions(width, height);
            float2 d = 0.75f / float2(width, height);
            float2 uv = input.ScreenUV;
            precise float4 result = bloomInput.SampleLevel(bloomInputSampler, uv - d, 0.0f);
            result += bloomInput.SampleLevel(bloomInputSampler, uv + float2(d.x, -d.y), 0.0f);
            result += bloomInput.SampleLevel(bloomInputSampler, uv + float2(-d.x, d.y), 0.0f);
            result += bloomInput.SampleLevel(bloomInputSampler, uv + d, 0.0f);
            result *= 0.25f;
            output.EmissiveColor = result.rgb;
            output.Opacity = result.a;
        }
        """;

    // The X and Y programs have the same five-tap kernel. Blur coordinates use the corresponding render-target
    // size from RB_BloomLDR, even when the coarse Y pass reads the higher-resolution image.
    internal const string BlurHlsl = """
        void T6BloomBlur(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            float levelScale = exp2(bloomBlurInfo.y);
            float2 texel = 1.0f / float2(floor(bloomReferenceWidth.x / levelScale), bloomBlurInfo.z);
            float2 axis = texel * float2(bloomBlurInfo.x, 1.0f - bloomBlurInfo.x);
            float2 crossAxis = texel - axis;
            float2 uv = input.ScreenUV + 0.5f * crossAxis;
            precise float4 result = 0.234375f * bloomInput.SampleLevel(bloomInputSampler, uv - 2.3f * axis, 0.0f);
            result = mad(bloomInput.SampleLevel(bloomInputSampler, uv - 4.1f * axis, 0.0f), 0.01953125f, result);
            result = mad(bloomInput.SampleLevel(bloomInputSampler, uv - 0.5f * axis, 0.0f), 0.4921875f, result);
            result = mad(bloomInput.SampleLevel(bloomInputSampler, uv + 1.3f * axis, 0.0f), 0.234375f, result);
            result = mad(bloomInput.SampleLevel(bloomInputSampler, uv + 3.1f * axis, 0.0f), 0.01953125f, result);
            output.EmissiveColor = result.rgb;
            output.Opacity = result.a;
        }
        """;

    internal const string CombineHlsl = """
        void T6BloomCombine(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            float4 fine = bloomFine.SampleLevel(bloomFineSampler, input.ScreenUV, 0.0f);
            float4 coarse = bloomCoarse.SampleLevel(bloomCoarseSampler, input.ScreenUV, 0.0f);
            precise float2 luma = mad(float2(fine.a, coarse.a), bloomLumaPacking.z, bloomLumaPacking.w);
            precise float3 rgb = mad(fine.rgb, bloomRgbHigh.rgb, coarse.rgb * bloomRgbLow.rgb);
            precise float3 y = mad(luma.x, bloomLumaHigh.rgb, luma.y * bloomLumaLow.rgb);
            output.EmissiveColor = rgb + y;
            output.Opacity = 1.0f;
        }
        """;
}
