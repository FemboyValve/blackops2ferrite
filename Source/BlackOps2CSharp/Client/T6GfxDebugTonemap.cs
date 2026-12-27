using Ferrite.Managed;

namespace T6.Game;

// NOT RETAIL. A debug display transform for the scene radiance contract (Docs/T6SceneRadianceContract.md section 5,
// G-B2d): with T6_GFX_DEBUG_TONEMAP=stored the view's replacing tonemapper writes the scene target's STORED value
// (FerriteSceneColor, unconverted) to the display, so a capture's 8-bit pixel is the value retail keeps in its
// R8G8B8A8_UNORM scene (gfxRenderTargets[7], R_InitRenderTargets t6mp 0075ccf0): sqrt(radiance * exposureRemap),
// clamped to 0..1. Retail has no such view (its display transform is bloom_apply, T6ClientPostEffects); this exists
// so a frame can be compared texel by texel against a retail program's o0 and so the uniformity check (stepping the
// exposure by 1 moves every family by sqrt(1/2)) can be read off a picture.
//
// It is mounted as an unbound post-process volume carrying only the blendable, at the highest blendable priority: it
// replaces whatever ReplacingTonemapper is active (the engine's built-in transform or bloom_apply) without writing the
// view's PostProcessSettings, whose one owner stays T6ViewPostProcess (exposure / encoding untouched). Unset or empty
// variable: nothing is mounted. Any other value is refused (no silent fallback). Every mount logs one line saying the
// picture is NOT the retail display transform, so a capture is never misread.
internal sealed class T6GfxDebugTonemap : IDisposable
{
    internal const string EnvironmentVariable = "T6_GFX_DEBUG_TONEMAP";

    internal enum Mode { Off, Stored }

    /// <summary>The mode a value of <see cref="EnvironmentVariable"/> selects.</summary>
    internal static Mode Parse(string? value) => value switch
    {
        null or "" => Mode.Off,
        "stored" => Mode.Stored,
        _ => throw new NotSupportedException($"{EnvironmentVariable}={value}: the only debug tonemapper is 'stored'."),
    };

    /// <summary>The stored scene value, unconverted (the material template writes EmissiveColor / Opacity as is).</summary>
    internal const string StoredHlsl = """
        void T6DebugStoredScene(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            output.EmissiveColor = FerriteSceneColor(input.ScreenUV);
            output.Opacity = 1.0f;
        }
        """;

    /// <summary>Above every other ReplacingTonemapper blendable (bloom_apply's priority is the default 0).</summary>
    internal const int BlendablePriority = int.MaxValue;

    internal static WorldMaterialDescription StoredMaterial() => new()
    {
        Name = "t6/debug_tonemap_stored",
        Domain = MaterialDomain.PostProcess,
        BlendableLocation = BlendableLocation.ReplacingTonemapper,
        BlendablePriority = BlendablePriority,
        PixelEntry = "T6DebugStoredScene",
        Hlsl = StoredHlsl,
    };

    /// <summary>The unbound volume's settings: the blendable and no other override.</summary>
    internal static PostProcessVolumeDescription VolumeDescription(WorldMaterial material)
    {
        var settings = new PostProcessSettings();
        settings.Blendables.Add(new WeightedBlendable(material));
        return new PostProcessVolumeDescription { Settings = settings, Unbound = true, BlendWeight = 1, Enabled = true };
    }

    readonly WorldMaterial material;
    readonly PostProcessVolume volume;
    bool disposed;

    T6GfxDebugTonemap(WorldMaterial material, PostProcessVolume volume) { this.material = material; this.volume = volume; }

    /// <summary>
    /// Mounts the debug tonemapper <see cref="EnvironmentVariable"/> selects for the view of <paramref name="world"/>,
    /// or returns null when it selects none. The caller (the view owner) disposes it with its other view owners.
    /// </summary>
    internal static T6GfxDebugTonemap? Mount(World world, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (Parse(Environment.GetEnvironmentVariable(EnvironmentVariable)) == Mode.Off) return null;
        var material = world.CreateMaterial(StoredMaterial());
        PostProcessVolume volume;
        try { volume = world.AddPostProcessVolume(VolumeDescription(material)); }
        catch { material.Dispose(); throw; }
        log($"T6 gfx debug tonemap ({EnvironmentVariable}=stored, NOT RETAIL): the display shows the stored scene value " +
            "sqrt(radiance * exposureRemap) unconverted; it replaces the active tonemapper (bloom_apply or the engine's).");
        return new(material, volume);
    }

    public void Dispose()
    {
        if (disposed) return;
        volume.Dispose(); // Retryable: the material is released only after its volume.
        material.Dispose();
        disposed = true;
    }
}
