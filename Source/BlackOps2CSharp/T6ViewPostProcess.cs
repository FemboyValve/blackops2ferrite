using System.Numerics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

// The view owner's one post-process authority (T6ExecutionPlan.md G-B2a, T6GraphicsPortPlan.md M2 / G1). Retail has a
// single exposure for the whole view: R_SetExposure (t6zm 0088dca0 / t6mp 00728de0) turns refdef->exposure (or the
// r_exposureTweak override) into postFxInfo->exposureRemap = 1 / 2^(exposureValue + 2), and every scene program ends
// `* hdrControl0.x; sqrt` (R_SetHDRControlConstants 00890870 / t6mp 0072b8d0), so the stored scene is
// sqrt(radiance * exposureRemap) in an 8-bit target. Ferrite reproduces that stored quantity with the E1 scene colour
// encoding (docs/scene_color_encoding.md): SceneColorPreExposure = exposureRemap, SceneColorTransfer = Gamma2.
//
// Retail also has a single frame fog for the whole view: R_SetFrameFog (008db110, gfx_d3d_rb_fog.cpp) turns the frame's
// GfxFog record into the scene programs' fog constants (fogColor .. sunFog, 0x2f .. 0x34). The engine-lit families
// (world, instances, decals, particles, water) get it as the view's exponential height fog (G-E18,
// docs/exponential_height_fog.md "Mapping a game's fog"; G-B14h): PostProcessSettings.HeightFog carries the record in the
// engine's units (FrameHeightFog, the field mapping of Docs/Status/G-E18.md), and the engine rebuilds the same constants
// for the view origin. The transcribed retail kernels read the same frame's constants from the T6WorldFog collection
// (T6WorldFogParameters); both come from one T6ClientViewWorldFog frame.
//
// Everything else the engine would add on its own is switched off: retail has no engine auto-exposure (fixed scale 1:
// the built-in display transform shows radiance; the retail display transform is the film pass, G-B2d / G-B8a), no
// engine bloom (retail's bloom is its own levels chain), no SSAO, no vignette, no local contrast, no blurred vignette.
//
// This is the ONLY writer of the view's PostProcessSettings: World.SetViewPostProcessSettings keeps one view slot and the
// last setter replaces it whole. A later consumer (the film pass's bloom_apply blendable, T6ClientPostEffects) must add
// its blendable here, not install settings of its own.
internal sealed class T6ViewPostProcess : IDisposable
{
    readonly PostProcessSettings settings = CreateSettings();
    readonly Action<PostProcessSettings?> submit;
    readonly Action<SunShadowSettings?>? submitSunShadows;
    uint submittedRemapBits;
    FrameHeightFog appliedFog = FrameHeightFog.Of(default);
    SunShadowSettings? appliedSunShadows;
    bool submitted, fogApplied, sunShadowsSubmitted, disposed;

    /// <summary>How many times the settings reached the engine (once per changed exposure remap or frame fog).</summary>
    internal long Submissions { get; private set; }
    /// <summary>How many times sun shadow settings reached the engine (once on attach / first view or on quality change).</summary>
    internal long SunShadowSubmissions { get; private set; }
    /// <summary>The settings as last submitted (read-only use: tests and diagnostics).</summary>
    internal PostProcessSettings Settings => settings;
    /// <summary>The sun shadow settings as last submitted, or null if none have been submitted.</summary>
    internal SunShadowSettings? AppliedSunShadows => appliedSunShadows;

    /// <param name="submit">World.SetViewPostProcessSettings for the view; null removes the view's settings.</param>
    /// <param name="submitSunShadows">Optional World.SetSunShadowSettings / ClearSunShadowSettings sink.</param>
    internal T6ViewPostProcess(Action<PostProcessSettings?> submit, Action<SunShadowSettings?>? submitSunShadows = null)
    {
        this.submit = submit ?? throw new ArgumentNullException(nameof(submit));
        this.submitSunShadows = submitSunShadows;
    }

    /// <summary>Attaches both view post-process settings and retail BO2's 2-cascade sun shadow profile to <paramref name="world"/>.</summary>
    internal T6ViewPostProcess(World world)
        : this(
            settings => (world ?? throw new ArgumentNullException(nameof(world))).SetViewPostProcessSettings(settings),
            sun =>
            {
                if (sun is not null) world.SetSunShadowSettings(sun);
                else world.ClearSunShadowSettings();
            })
    {
        PublishSunShadows();
    }

    /// <summary>
    /// Retail BO2's 2-cascade sun shadow profile: <c>CascadeCount = 2</c>, <c>ViewModelCascade = false</c>, and
    /// <c>CascadeResolution = 1024 &lt;&lt; sm_sunQuality</c> (<c>sm_sunQuality</c> domain 0..2, default 0 -&gt; 1024).
    /// </summary>
    internal static SunShadowSettings CreateSunShadowSettings(int sunQuality = 0) => new()
    {
        CascadeCount = 2,
        CascadeResolution = 1024 << Math.Clamp(sunQuality, 0, 2),
        ViewModelCascade = false,
    };

    /// <summary>
    /// Publishes retail BO2's 2-cascade sun shadow settings to the world when changed (or on first call).
    /// Returns whether the settings were submitted.
    /// </summary>
    internal bool PublishSunShadows(int sunQuality = 0)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (submitSunShadows is null) return false;
        var next = CreateSunShadowSettings(sunQuality);
        if (sunShadowsSubmitted && next == appliedSunShadows) return false;
        submitSunShadows(next);
        appliedSunShadows = next;
        sunShadowsSubmitted = true;
        SunShadowSubmissions = checked(SunShadowSubmissions + 1);
        return true;
    }

    /// <summary>Lower bound of the engine's <c>SceneColorPreExposure</c> range (2^-16, <c>docs/scene_color_encoding.md</c>).</summary>
    internal const float MinSceneColorPreExposure = 1f / 65536f;
    /// <summary>Upper bound of the engine's <c>SceneColorPreExposure</c> range (2^16, <c>docs/scene_color_encoding.md</c>).</summary>
    internal const float MaxSceneColorPreExposure = 65536f;

    /// <summary>
    /// The fixed part of the view's settings: manual exposure 1, every non-retail engine effect off, and the height fog
    /// of R_SetFrameFog's zero record (density 0: no fog) until the first rendered frame's fog replaces it. Every height
    /// fog field is overridden, so no lower layer adds a fog retail does not have.
    /// </summary>
    internal static PostProcessSettings CreateSettings()
    {
        var created = new PostProcessSettings
        {
            BloomIntensity = 0,
            AmbientOcclusionIntensity = 0,
            VignetteIntensity = 0,
            LocalContrastIntensity = 0,
            LocalContrastEdgeIntensity = 0,
            BlurredVignetteIntensity = 0,
            SceneColorTransfer = global::Ferrite.Managed.SceneColorTransfer.Gamma2,
        }.SetFixedExposure(1);
        FrameHeightFog.Of(default).ApplyTo(created.HeightFog);
        return created;
    }

    /// <summary>
    /// Builds view post-process settings for original retail world shader programs (B9): <see cref="SceneColorTransfer.Gamma2"/>
    /// with fixed manual exposure 1, all non-retail engine post effects disabled, zero height fog, and
    /// <see cref="PostProcessSettings.SceneColorPreExposure"/> set to <paramref name="exposureRemap"/> clamped to the
    /// engine's supported <c>[2^-16, 2^16]</c> range (<c>docs/scene_color_encoding.md</c>).
    /// </summary>
    /// <remarks>
    /// <see cref="PostProcessSettings"/> does not expose a scene-colour <c>[0, 1]</c> clamp/saturate property. Because 100%
    /// of drawn retail M1 world pixel shaders end with an unclamped <c>sqrt</c> (hardware-clamped by retail's
    /// <c>R8G8B8A8_UNORM</c> <c>$scene</c> target), clamping stored values to <c>[0, 1]</c> before <c>Gamma2</c> decode on
    /// an <c>Rgba16Float</c> target requires either selecting <c>Rendering.SceneColorFormat = "Rgba8"</c>
    /// (<c>--scene-color-format=rgba8</c>) or attaching a <see cref="BlendableLocation.SceneColorBeforeBloom"/> saturate
    /// post-process material.
    /// </remarks>
    internal static PostProcessSettings CreateOriginalWorldSettings(float exposureRemap)
    {
        if (!(exposureRemap > 0) || !float.IsFinite(exposureRemap))
            throw new ArgumentOutOfRangeException(nameof(exposureRemap), exposureRemap, "Exposure remap must be a positive finite scale.");
        var created = CreateSettings();
        created.SceneColorPreExposure = Math.Clamp(exposureRemap, MinSceneColorPreExposure, MaxSceneColorPreExposure);
        return created;
    }

    /// <summary>
    /// Publishes retail <see cref="SceneColorTransfer.Gamma2"/> + sun <paramref name="exposureRemap"/> view post-process
    /// settings and the 2-cascade sun shadow profile to <paramref name="world"/> in one call, for non-gameplay
    /// inspection <see cref="World"/> owners rendering original retail world programs.
    /// </summary>
    internal static PostProcessSettings PublishForOriginalWorld(World world, float exposureRemap)
    {
        ArgumentNullException.ThrowIfNull(world);
        var created = CreateOriginalWorldSettings(exposureRemap);
        world.SetViewPostProcessSettings(created);
        world.SetSunShadowSettings(CreateSunShadowSettings());
        return created;
    }

    /// <summary>
    /// Publishes one rendered view's exposure sample (<see cref="T6ClientViewExposure.Frame"/>): the settings are
    /// re-submitted when postFxInfo->exposureRemap changed (bit for bit), and only then. Returns whether it submitted.
    /// </summary>
    internal bool Publish(T6FxViewExposure.Sample sample)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        float remap = sample.ExposureRemap;
        // R_SetExposure's remap of a finite exposure is a positive finite float; anything else is not a retail view.
        if (!(remap > 0) || !float.IsFinite(remap))
            throw new InvalidDataException($"Exposure remap {remap} (exposure {sample.Exposure}) is not a positive finite scale.");
        uint bits = BitConverter.SingleToUInt32Bits(remap);
        if (submitted && bits == submittedRemapBits) return false;
        // PORT-DIVERGENCE: the engine clamps the pre-exposure to 2^-16 .. 2^16 (docs/scene_color_encoding.md), i.e.
        // an exposure outside -18 .. 14; retail's 8-bit target saturates long before either end.
        settings.SceneColorPreExposure = remap;
        submittedRemapBits = bits;
        Submit();
        return true;
    }

    /// <summary>
    /// Publishes one rendered view's frame fog (the GfxFog record R_SetFrameFog 008db110 reads,
    /// <see cref="T6ClientViewWorldFog.Frame"/>) as the view's height fog. The fog changes the settings when any mapped
    /// value changed (bit for bit). Before the first exposure sample the view's settings have not reached the engine
    /// (no rendered retail view yet): the fog is kept and travels with that first submission. Returns whether it submitted.
    /// </summary>
    internal bool PublishFog(in T6ClientFog.Settings frameFog)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var fog = FrameHeightFog.Of(frameFog);
        if (fogApplied && fog.BitEquals(appliedFog)) return false;
        fog.ApplyTo(settings.HeightFog);
        appliedFog = fog; fogApplied = true;
        if (!submitted) return false;
        Submit();
        return true;
    }

    void Submit()
    {
        if (!sunShadowsSubmitted && submitSunShadows is not null)
            PublishSunShadows();
        submit(settings);
        submitted = true;
        Submissions = checked(Submissions + 1);
    }

    public void Dispose()
    {
        if (disposed) return;
        bool wasSubmitted = submitted;
        bool hadSunShadows = sunShadowsSubmitted;
        submitted = false;
        sunShadowsSubmitted = false;
        disposed = true;
        if (wasSubmitted)
        {
            try
            {
                submit(null);
            }
            catch (InvalidOperationException)
            {
                // During engine shutdown (e.g. WalkingCharacter.OnStop), the owning world may already
                // be torn down, in which case its view post-process settings are already gone.
            }
        }
        if (hadSunShadows && submitSunShadows is not null)
        {
            try
            {
                submitSunShadows(null);
            }
            catch (InvalidOperationException)
            {
                // Owning world already torn down.
            }
        }
    }

    /// <summary>
    /// One R_SetFrameFog record in the engine's height fog units (Docs/Status/G-E18.md "R_SetFrameFog 008db110 -> the
    /// engine fields"). Retail (gfx_d3d_rb_fog.cpp:24-100) writes
    /// <c>fogConsts = (ln(d/m) - h*(eye.z - base)*ln2, -m*f, start*d, -h*ln2)</c>, <c>fogConsts2.x = G(fogConsts.x)</c>,
    /// <c>fogColor = color</c>, <c>sunFogColor</c>, <c>sunFogDir</c> and <c>sunFog = (-cos(end)*r, r)</c> with
    /// <c>r = 1 / (cos(start) - cos(end))</c> (1e7 for equal cosines), where m is the density bound
    /// (<c>maxDensity</c>, at most 100 d, at least d) and <c>f = ln 2</c> only for a positive height density. The engine
    /// builds <c>(ln(D/M) - H*(eye.z - O)*ln2, -M, S*D, -H*ln2)</c> from its fields, so D = d*f, M = m*f, H = h,
    /// O = base, S = start / f give the same constants (ulp-level: the engine recomputes ln(D/M) and S*D in float); the
    /// colours, opacities, direction and cone angles are the record's. A zero density is the retail zero arm (no fog).
    /// </summary>
    internal readonly record struct FrameHeightFog(Vector3 Color, float Density, float HeightFalloff, float HeightOrigin,
        float StartDistance, float MaxDensity, float MaxOpacity, Vector3 DirectionalColor, float DirectionalOpacity,
        Vector3 DirectionalDirection, float DirectionalInnerAngle, float DirectionalOuterAngle)
    {
        internal static FrameHeightFog Of(in T6ClientFog.Settings s)
        {
            float d = s.Density;
            // gfx_d3d_rb_fog.cpp:65-70: the density bound m: maxDensity, at most density * 100 (0x42c80000), at least density.
            float m = s.MaxDensity;
            if (d * 100f < m) m = d * 100f;
            if (m < d) m = d;
            // 0x8db2bc: (float)log(2.0); :85-91 (0x8db339 xorps): fogConsts.y = -m, times ln 2 only for a positive
            // height density.
            float ln2 = (float)Math.Log(2.0);
            float f = s.HeightDensity > 0 ? ln2 : 1f;
            return new(new(s.Color.X, s.Color.Y, s.Color.Z), d * f, s.HeightDensity, s.BaseHeight, s.FogStart / f, m * f,
                s.Color.W, new(s.SunColor.X, s.SunColor.Y, s.SunColor.Z), s.SunColor.W, s.SunDirection,
                s.SunStartAngle, s.SunEndAngle);
        }

        internal bool BitEquals(in FrameHeightFog other) =>
            Same(Color, other.Color) && Same(Density, other.Density) && Same(HeightFalloff, other.HeightFalloff) &&
            Same(HeightOrigin, other.HeightOrigin) && Same(StartDistance, other.StartDistance) &&
            Same(MaxDensity, other.MaxDensity) && Same(MaxOpacity, other.MaxOpacity) &&
            Same(DirectionalColor, other.DirectionalColor) && Same(DirectionalOpacity, other.DirectionalOpacity) &&
            Same(DirectionalDirection, other.DirectionalDirection) &&
            Same(DirectionalInnerAngle, other.DirectionalInnerAngle) && Same(DirectionalOuterAngle, other.DirectionalOuterAngle);

        static bool Same(float a, float b) => BitConverter.SingleToUInt32Bits(a) == BitConverter.SingleToUInt32Bits(b);
        static bool Same(Vector3 a, Vector3 b) => Same(a.X, b.X) && Same(a.Y, b.Y) && Same(a.Z, b.Z);

        /// <summary>Sets every field of <paramref name="fog"/> (the view overrides the whole fog).</summary>
        internal void ApplyTo(ExponentialHeightFogSettings fog)
        {
            fog.Color = Color;
            fog.Density = Density;
            fog.HeightFalloff = HeightFalloff;
            fog.HeightOrigin = HeightOrigin;
            fog.StartDistance = StartDistance;
            fog.MaxDensity = MaxDensity;
            fog.MaxOpacity = MaxOpacity;
            fog.DirectionalColor = DirectionalColor;
            fog.DirectionalOpacity = DirectionalOpacity;
            fog.DirectionalDirection = DirectionalDirection;
            fog.DirectionalInnerAngle = DirectionalInnerAngle;
            fog.DirectionalOuterAngle = DirectionalOuterAngle;
        }
    }
}
