using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// RB_BloomLDR resolves the graded scene before FXAA and runs the additional screen effects later.
// This shader implements FXAA with Ferrite's scene sampling contract. Its filter coefficients are independent
// of the original material, which is absent from the mounted post-shader census.
internal sealed class T6ClientFxaaPass : IDisposable
{
    internal const int BlendablePriority = 0;

    readonly T6DvarHandle enabledDvar = new("r_fxaa");
    readonly WorldMaterial material;
    readonly PostProcessVolume volume;
    readonly PostProcessSettings settings = new();

    internal T6ClientFxaaPass(World world)
    {
        material = world.CreateMaterial(new WorldMaterialDescription
        {
            Name = "t6/fxaa",
            Domain = MaterialDomain.PostProcess,
            BlendableLocation = BlendableLocation.SceneColorAfterTonemapping,
            BlendablePriority = BlendablePriority,
            PixelEntry = "T6Fxaa",
            Hlsl = FxaaHlsl,
        });
        try
        {
            settings.Blendables.Add(new WeightedBlendable(material));
            volume = world.AddPostProcessVolume(VolumeDescription(enabled: false));
        }
        catch
        {
            material.Dispose();
            throw;
        }
    }

    internal void Frame(Dvars? dvars)
    {
        bool enabled = enabledDvar.GetBool(dvars);
        if (volume.Description.Enabled != enabled)
            volume.Update(VolumeDescription(enabled));
    }

    PostProcessVolumeDescription VolumeDescription(bool enabled) => new()
    {
        Settings = settings,
        Unbound = true,
        BlendWeight = 1,
        Enabled = enabled,
    };

    public void Dispose()
    {
        volume.Dispose();
        material.Dispose();
    }

    internal const string FxaaHlsl = """
        float T6FxaaLuma(float3 rgb)
        {
            return dot(rgb, float3(0.299f, 0.587f, 0.114f));
        }

        void T6Fxaa(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            float2 uv = input.ScreenUV;
            float2 texel = FerriteSceneTextureSize.zw;
            float3 center = FerriteSceneColor(uv);
            float centerLuma = T6FxaaLuma(center);
            float nw = T6FxaaLuma(FerriteSceneColor(uv - texel));
            float ne = T6FxaaLuma(FerriteSceneColor(uv + float2(texel.x, -texel.y)));
            float sw = T6FxaaLuma(FerriteSceneColor(uv + float2(-texel.x, texel.y)));
            float se = T6FxaaLuma(FerriteSceneColor(uv + texel));
            float lumaMin = min(centerLuma, min(min(nw, ne), min(sw, se)));
            float lumaMax = max(centerLuma, max(max(nw, ne), max(sw, se)));

            output.EmissiveColor = center;
            output.Opacity = 1.0f;
            if (lumaMax - lumaMin < max(0.03125f, lumaMax * 0.125f))
                return;

            // The perpendicular to the luminance gradient runs along the edge. Reduce spans in bright areas
            // and bound the search radius in pixels so a distant edge cannot affect the center sample.
            float2 tangent = float2((sw + se) - (nw + ne), (nw + sw) - (ne + se));
            float reduction = max((nw + ne + sw + se) * 0.03125f, 0.0078125f);
            tangent /= min(abs(tangent.x), abs(tangent.y)) + reduction;
            float2 span = clamp(tangent, -8.0f, 8.0f) * texel;

            float3 inner = 0.5f * (FerriteSceneColor(uv - span / 6.0f) + FerriteSceneColor(uv + span / 6.0f));
            float3 outer = 0.5f * inner + 0.25f *
                (FerriteSceneColor(uv - span * 0.5f) + FerriteSceneColor(uv + span * 0.5f));
            float outerLuma = T6FxaaLuma(outer);
            output.EmissiveColor = outerLuma < lumaMin || outerLuma > lumaMax ? inner : outer;
        }
        """;
}
