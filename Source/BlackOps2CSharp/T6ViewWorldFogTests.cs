using System.Numerics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // T6ViewWorldFog against hand-evaluated retail behaviour on a synthetic world: initWorldFog outside, one bank-1
    // volume (x <= 0), one modifier volume (y >= 100).
    [HudSuite("client-render-world-fog")]
    static void CheckClientRenderWorldFog(T6HudRig rig)
    {
        var init = new T6ViewWorldFog.Fog(10, 1000, 0, 0, 0, 0, 0, 0, new(1, 0, 0), 1, new(0, 0, 0), 0);
        var inside = new T6ViewWorldFog.Fog(20, 500, 0, 0, 0, 0, 0, 0, new(0, 0, 1), 1, new(0, 0, 0), 0);
        var fog = new T6ViewWorldFog(init, 0.001f,
            [new(0x0001u, 0.001f, inside)], [new(1, 0, 0, 0)],
            [new(0x0001u, 0.002f, 2, 1, new(0.5f, 0.5f, 0.5f, 1))], [new(0, -1, 0, 100)]);
        fog.Initialize(new(100, 0, 0));
        var c = fog.Update(new(100, 0, 0), 0, 1, playerTeleported: true);
        rig.Check(fog.CurrentVolume == -1 && c.FogColor == new Vector4(1, 0, 0, 1) && MathF.Abs(c.FogConsts.Z - 0.01f) < 1e-7f,
            "a teleport outside every volume snaps to initWorldFog (density 1/halfDist, fogConsts.z = baseDist * density)");
        c = fog.Update(new(-10, 0, 0), 1000, 1, false);
        rig.Check(fog.CurrentVolume == 0 && c.FogColor == new Vector4(1, 0, 0, 1),
            "entering a volume starts its transition from the fog reached (t = 0 on entry)");
        c = fog.Update(new(-10, 0, 0), 1500, 1, false);
        rig.Check(fog.WorldFogNow.HalfDist == 750 && c.FogColor == new Vector4(0.5f, 0, 0.5f, 1),
            "half the volume's fogTransitionTime blends by the -2t^3 + 3t^2 smoothstep (0.5)");
        c = fog.Update(new(-10, 0, 0), 2000, 1, false);
        rig.Check(fog.WorldFogNow.HalfDist == 500 && c.FogColor == new Vector4(0, 0, 1, 1), "the transition completes");
        c = fog.Update(new(-10, 0, 0), 2000, 2, false);
        rig.Check(fog.CurrentVolume == -1, "a volume outside the active bank (refdef.worldFogMode) is not selected");
        c = fog.Update(new(-10, 0, 0), 9000, 1, false);
        c = fog.Update(new(-10, 200, 0), 9000, 1, false);
        rig.Check(fog.CurrentModifierVolume == 0 && c.FogColor == new Vector4(0, 0, 1, 1),
            "entering a modifier volume starts its blend from the current scale");
        c = fog.Update(new(-10, 200, 0), 9500, 1, false);
        rig.Check(c.FogColor == new Vector4(0, 0, 0.5f, 1) && MathF.Abs(c.FogConsts.Z - 0.02f) < 1e-7f,
            "a completed modifier blend scales colour by colorAdjust and halfDist by depthScale");
        c = fog.Update(new(2000, 200, 0), 9500, 1, false);
        rig.Check(fog.CurrentVolume == -1 && c.FogColor == new Vector4(0.5f, 0, 0, 1),
            "a view that moved more than 1024 units snaps to its new fog");
        var empty = new T6ViewWorldFog(init, 0.001f, [], [], [], []);
        empty.Initialize(Vector3.Zero);
        c = empty.Update(Vector3.Zero, 0, 1, false);
        rig.Check(c.FogConsts == Vector4.Zero && c.FogColor == Vector4.Zero,
            "a world without fog volumes takes the client fog branch: no script fog is no fog");
        // The loaded map at the fixed graphics pose (PoseOf: Tests/Flow/gfx_raid_poses.txt, gfx_town_poses.txt) on the spawn
        // frame (playerTeleported). R_UpdateFrameFog's world branch (t6zm 0088b5d0) hands R_SetFrameFog (008db110)
        // fogStart = worldFogNow.baseDist and density = 1 / (scaleD * halfDist) (1 below a half distance of 1), so every
        // fog-volume world has a non-zero density and R_SetFrameFog takes its density arm: fogConsts.y = -maxDensity
        // (* ln 2 with height fog), fogConsts2.x > 0, and fogConsts.z = fogStart * density, which is 0 for a volume whose
        // fog starts at the eye (baseDist 0: zm_transit's Town volumes).
        foreach (var world in rig.Game.Database.AssetsOfType(T6.Content.Loader.XAssetType.GfxWorld))
        {
            var map = T6ViewWorldFog.Capture(rig.Game.Database.Memory, world.Header);
            var pose = PoseOf(world.Name);
            map.Initialize(pose.Eye);
            // T6ViewWorldFog.Update split as T6ClientViewWorldFog.Frame runs it: the GfxFog record, then its constants.
            var record = map.UpdateSettings(pose.Eye, 0, T6ViewWorldFog.DefaultBank, playerTeleported: true);
            var at = T6ClientFog.BuildFrameConstants(record, pose.Eye);
            var now = map.WorldFogNow;
            Console.WriteLine(System.FormattableString.Invariant(
                $"world fog of {world.Name} at {pose.Name} {pose.Eye}: volume={map.CurrentVolume}/{map.VolumeCount} modifier={map.CurrentModifierVolume}/{map.ModifierVolumeCount} baseDist={now.BaseDist} halfDist={now.HalfDist} baseHeight={now.BaseHeight} halfHeight={now.HalfHeight} fogColor={at.FogColor} fogConsts={at.FogConsts} fogConsts2={at.FogConsts2} sunFog={at.SunFog} sunFogDir={at.SunFogDirection} sunFogColor={at.SunFogColor}"));
            static bool Finite(System.Numerics.Vector4 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
            bool finite = Finite(at.FogColor) && Finite(at.FogConsts) && Finite(at.FogConsts2) && Finite(at.SunFog) &&
                Finite(at.SunFogDirection) && Finite(at.SunFogColor);
            bool densityArm = true;
            if (map.VolumeCount != 0)
            {
                // The unmodified spawn frame (no modifier volume: scaleD 1): the density R_UpdateFrameFog computed.
                float density = map.CurrentModifierVolume == -1 ? (1f <= now.HalfDist ? 1f / now.HalfDist : 1f) : float.NaN;
                densityArm = at.FogConsts.Y < 0 && at.FogConsts2.X > 0 &&
                    (float.IsNaN(density) || BitConverter.SingleToUInt32Bits(at.FogConsts.Z) ==
                        BitConverter.SingleToUInt32Bits(now.BaseDist * density));
            }
            rig.Check(finite && densityArm,
                $"{world.Name}: the world fog at {pose.Name} evaluates to finite retail constants (a fog-volume world takes R_SetFrameFog's density arm, fogConsts.z = fogStart * density)");
            CheckMapHeightFog(rig, world.Name, pose.Name, pose.Eye, record, at);
        }
        CheckViewHeightFogSettings(rig);
        var cg = new LuiCodCgame();
        cg.refdefWorldFogMode = 4;
        cg.ModifierVolumesLifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
        rig.Check(cg.refdefWorldFogMode == 1, "R_InitModifierVolumes resets refdef.worldFogMode to bank 1");
    }

    static uint FogBits(float value) => BitConverter.SingleToUInt32Bits(value);
    static bool FogSame(float? value, float expected) => value is { } v && FogBits(v) == FogBits(expected);
    static bool FogSame(Vector3? value, Vector3 expected) =>
        value is { } v && FogBits(v.X) == FogBits(expected.X) && FogBits(v.Y) == FogBits(expected.Y) && FogBits(v.Z) == FogBits(expected.Z);

    // G-B14h: the engine height fog fields of one R_SetFrameFog record, as Docs/Status/G-E18.md tabulates them (written
    // out here independently of T6ViewPostProcess.FrameHeightFog): d = density, m = the density bound (maxDensity, at most
    // 100 d, at least d; gfx_d3d_rb_fog.cpp:65-70), f = (float)ln 2 for a positive height density else 1 (:85-91).
    static bool HeightFogIs(ExponentialHeightFogSettings fog, in T6ClientFog.Settings s)
    {
        float d = s.Density, m = s.MaxDensity;
        if (d * 100f < m) m = d * 100f;
        if (m < d) m = d;
        float f = s.HeightDensity > 0 ? (float)Math.Log(2.0) : 1f;
        return FogSame(fog.Density, d * f) && FogSame(fog.MaxDensity, m * f) && FogSame(fog.HeightFalloff, s.HeightDensity) &&
            FogSame(fog.HeightOrigin, s.BaseHeight) && FogSame(fog.StartDistance, s.FogStart / f) &&
            FogSame(fog.Color, new(s.Color.X, s.Color.Y, s.Color.Z)) && FogSame(fog.MaxOpacity, s.Color.W) &&
            FogSame(fog.DirectionalColor, new(s.SunColor.X, s.SunColor.Y, s.SunColor.Z)) &&
            FogSame(fog.DirectionalOpacity, s.SunColor.W) && FogSame(fog.DirectionalDirection, s.SunDirection) &&
            FogSame(fog.DirectionalInnerAngle, s.SunStartAngle) && FogSame(fog.DirectionalOuterAngle, s.SunEndAngle);
    }

    // G-B14h: T6ViewPostProcess publishes the frame fog as the view's height fog (every field overridden), only through
    // its one view slot, held until the first exposure sample submits the view, re-submitted only when a value changes.
    static void CheckViewHeightFogSettings(T6HudRig rig)
    {
        var created = T6ViewPostProcess.CreateSettings().HeightFog;
        rig.Check(HeightFogIs(created, default) && created.Density == 0,
            "view settings: every height fog field is overridden with R_SetFrameFog's zero record (density 0, no fog)");

        var record = new T6ClientFog.Settings(0, 0, new(0.5f, 0.25f, 0.125f, 0.75f), 100f, 0.001f, 0.002f, -50f,
            new(1f, 0.5f, 0.25f, 0.5f), new(0.6f, 0.8f, 0f), 10f, 40f, 1f);
        var submitted = new List<PostProcessSettings?>();
        var view = new T6ViewPostProcess(submitted.Add);
        rig.Check(!view.PublishFog(record) && submitted.Count == 0 && HeightFogIs(view.Settings.HeightFog, record),
            "the frame fog before the first exposure sample is kept, not submitted (no rendered retail view yet)");
        var exposure = new T6FxViewExposure.Sample(3, .125f, T6FxViewExposure.Remap(3));
        rig.Check(view.Publish(exposure) && submitted.Count == 1 && submitted[0] is { } first &&
            HeightFogIs(first.HeightFog, record) && first.SceneColorPreExposure is { } pre && FogBits(pre) == 0x3d000000,
            "the first exposure submission carries the kept frame fog (density d ln2, max density m ln2, start / ln2 for a height fog)");
        rig.Check(!view.PublishFog(record) && submitted.Count == 1 && view.Submissions == 1,
            "an unchanged frame fog is not re-submitted");
        var moved = record with { BaseHeight = -49.5f };
        rig.Check(view.PublishFog(moved) && submitted.Count == 2 && HeightFogIs(view.Settings.HeightFog, moved) &&
            view.Settings.SceneColorPreExposure is { } kept && FogBits(kept) == 0x3d000000,
            "a changed frame fog is re-submitted with the view's exposure unchanged");
        var flat = record with { HeightDensity = 0 };
        rig.Check(view.PublishFog(flat) && submitted.Count == 3 && FogSame(view.Settings.HeightFog.Density, 0.001f) &&
            FogSame(view.Settings.HeightFog.MaxDensity, 0.001f * 100f) && FogSame(view.Settings.HeightFog.StartDistance, 100f),
            "without a height density R_SetFrameFog keeps -maxDensity unscaled: density, bound and start map unchanged (f = 1)");
        var bounded = record with { MaxDensity = 0.0005f };
        rig.Check(view.PublishFog(bounded) && FogSame(view.Settings.HeightFog.MaxDensity, 0.001f * (float)Math.Log(2.0)),
            "a maxDensity below the density is raised to the density (R_SetFrameFog's lower bound)");
        rig.Check(view.PublishFog(default) && submitted.Count == 5 && view.Settings.HeightFog.Density == 0,
            "the zero record (no client fog, Index 0) turns the view's height fog off");
        view.Dispose();
        bool retired = false;
        try { view.PublishFog(record); } catch (ObjectDisposedException) { retired = true; }
        rig.Check(retired && submitted.Count == 6 && submitted[5] is null, "a retired view owner publishes no frame fog");
    }

    // G-B14h probe pixels: the retail kernel fog (T6SceneFogVertex, the transcribed camo / cloth / tile-blend vertex fog
    // the T6WorldFog collection feeds, T6LprobeMaterial.cs) on R_SetFrameFog's constants, against the engine height fog
    // (exponential_height_fog_shader_constants + evaluate_exponential_height_fog, the CPU mirror of
    // shaders/height_fog.hlsli FerriteHeightFog) on the view's published settings, at the same eye. They are the same
    // operations on the same constants up to the float rounding of ln(D/M), S*D, the cosines and the engine's direction
    // normalisation (Docs/Status/G-E18.md), so they agree to 1e-4.
    static readonly Vector3[] FogProbeOffsets =
    [
        new(3000f, 0f, 0f), new(0f, -4500f, 0f), new(2500f, -1500f, -150f), new(-1800f, 2600f, 400f), new(6000f, 2000f, -60f),
    ];

    static void CheckMapHeightFog(T6HudRig rig, string worldName, string poseName, Vector3 eye, in T6ClientFog.Settings record,
        in T6ClientFog.Constants constants)
    {
        var submitted = new List<PostProcessSettings?>();
        using var view = new T6ViewPostProcess(submitted.Add);
        view.Publish(new T6FxViewExposure.Sample(3, .125f, T6FxViewExposure.Remap(3)));
        view.PublishFog(record);
        var fog = view.Settings.HeightFog;
        rig.Check(submitted.Count == 2 && HeightFogIs(fog, record),
            $"{worldName}: the frame fog at {poseName} reaches the view's height fog field for field (G-E18 mapping)");
        float worst = 0;
        bool fogged = false;
        foreach (var offset in FogProbeOffsets)
        {
            var retail = RetailSceneFog(constants, offset);
            var engine = EngineHeightFog(fog, eye, offset);
            float error = MathF.Max(MathF.Max(MathF.Abs(retail.X - engine.X), MathF.Abs(retail.Y - engine.Y)),
                MathF.Max(MathF.Abs(retail.Z - engine.Z), MathF.Abs(retail.W - engine.W)));
            if (float.IsNaN(error) || error > worst) worst = error; // a NaN sticks (NaN > x is false)
            fogged |= retail.W < 0.999f;
            Console.WriteLine(System.FormattableString.Invariant(
                $"height fog probe {worldName} {poseName} offset {offset}: retail kernel {retail} engine {engine} error {error}"));
        }
        rig.Check(worst <= 1e-4f,
            $"{worldName}: at {poseName} the retail kernel fog and the engine height fog agree on the probe pixels (max error {worst})");
        // Town's start volume (fogConsts (-4.6185, -0.3856, 0.5007, -0.00079), Status/G-TOWN-LOOK.md 2.4) fogs the far
        // street: the probe check is not vacuous there.
        if (worldName.Contains("zm_transit", StringComparison.OrdinalIgnoreCase))
            rig.Check(record.Density != 0 && fogged, $"{worldName}: the far probe pixels at {poseName} are fogged (the fog is not a no-op)");
    }

    // T6SceneFogVertex (T6LprobeMaterial.cs:89-126), instruction for instruction: (fog colour, weight of the lit colour).
    static Vector4 RetailSceneFog(in T6ClientFog.Constants k, Vector3 v)
    {
        float r0x = k.FogConsts.W * v.Z + k.FogConsts.X;                    // mad r0.x, cb0[27].w, r1.z, cb0[27].x
        float r0y = float.Exp2(MathF.Min(r0x, 64f) * 1.44269502f);          // min; mul log2(e); exp
        r0x = r0x < 0f ? r0y : r0x + 1f;                                    // lt; add; movc
        r0x = r0x + -k.FogConsts2.X;                                        // add r0.x, r0.x, -cb0[28].x
        r0y = v.Z * k.FogConsts.W;                                          // mul r0.y, r1.z, cb0[27].w
        bool level = MathF.Abs(r0y) < 9.99999975e-05f;                      // lt r0.z, |r0.y|, 1e-4
        r0x = r0x / (level ? 1f : r0y);                                     // movc; div
        r0x = level ? Math.Clamp(k.FogConsts2.X, 0f, 1f) : r0x;             // mov_sat; movc
        r0x = r0x * k.FogConsts.Y;                                          // mul r0.x, r0.x, cb0[27].y
        float lengthSquared = v.X * v.X + v.Y * v.Y + v.Z * v.Z;            // dp3
        float distance = MathF.Sqrt(lengthSquared);                         // sqrt
        float rsq = 1f / MathF.Sqrt(lengthSquared);                         // rsq
        Vector3 ray = new(rsq * v.X, rsq * v.Y, rsq * v.Z);                 // mul r2.xyz
        float cosine = k.SunFogDirection.X * ray.X + k.SunFogDirection.Y * ray.Y + k.SunFogDirection.Z * ray.Z; // dp3
        float sun = Math.Clamp(k.SunFog.Y * cosine + k.SunFog.X, 0f, 1f);  // mad_sat
        float t = MathF.Min(float.Exp2(r0x * distance + k.FogConsts.Z), 1f); // mad; exp; min
        float fogged = -t + 1f;                                             // add r0.x, -r0.x, 1
        Vector4 colour = sun * (k.SunFogColor - k.FogColor) + k.FogColor;   // add; mad
        return new(colour.X, colour.Y, colour.Z, -fogged * colour.W + 1f);  // mad o3.w
    }

    // exponential_height_fog_shader_constants + evaluate_exponential_height_fog
    // (FerriteEngine/include/FerriteRuntime/renderer/exponential_height_fog.hpp:66-143) on the view's settings.
    static Vector4 EngineHeightFog(ExponentialHeightFogSettings s, Vector3 eye, Vector3 v)
    {
        float density = s.Density ?? 0f;
        if (!(density > 0f) || !float.IsFinite(density)) return new(0f, 0f, 0f, 1f);
        const float Ln2 = 0.693147182f, DegreesToRadians = 0.0174532924f;
        float maxDensity = s.MaxDensity ?? 0f, falloff = s.HeightFalloff ?? 0f;
        bool clamps = maxDensity > 0f;
        float scale = clamps ? maxDensity : 1f;
        float p0 = MathF.Log(density / scale) - falloff * (eye.Z - (s.HeightOrigin ?? 0f)) * Ln2;
        float eyeIntegral = clamps && p0 >= 0f ? p0 + 1f : MathF.Exp(MathF.Min(p0, 64f));
        float p1 = -scale, p2 = (s.StartDistance ?? 0f) * density, p3 = -(falloff * Ln2);
        Vector3 color = s.Color ?? Vector3.Zero, directional = s.DirectionalColor ?? Vector3.Zero;
        float opacity = s.MaxOpacity ?? 1f, directionalOpacity = s.DirectionalOpacity ?? 0f;
        Vector3 d = s.DirectionalDirection ?? Vector3.Zero, direction = Vector3.Zero;
        float length = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
        if (length > 0f && float.IsFinite(length)) direction = new(d.X / length, d.Y / length, d.Z / length);
        float inner = MathF.Cos((s.DirectionalInnerAngle ?? 0f) * DegreesToRadians);
        float outer = MathF.Cos((s.DirectionalOuterAngle ?? 0f) * DegreesToRadians);
        float reciprocal = inner - outer != 0f ? 1f / (inner - outer) : 10000000f;
        float coneX = -(outer * reciprocal);

        float exponent = p3 * v.Z + p0;
        float integral = clamps && !(exponent < 0f) ? exponent + 1f : MathF.Exp(MathF.Min(exponent, 64f));
        integral -= eyeIntegral;
        float slope = v.Z * p3;
        bool level = MathF.Abs(slope) < 9.99999975e-05f;
        float mean = level ? (clamps ? Math.Clamp(eyeIntegral, 0f, 1f) : eyeIntegral) : integral / slope;
        float lengthSquared = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
        float distance = MathF.Sqrt(lengthSquared);
        float cosine = lengthSquared > 0f ? (direction.X * v.X + direction.Y * v.Y + direction.Z * v.Z) / distance : 0f;
        float weight = Math.Clamp(reciprocal * cosine + coneX, 0f, 1f);
        float transmittance = MathF.Min(float.Exp2((mean * p1) * distance + p2), 1f);
        Vector3 fog = color + (directional - color) * weight;
        float fogOpacity = opacity + (directionalOpacity - opacity) * weight;
        return new(fog.X, fog.Y, fog.Z, 1f - (1f - transmittance) * fogOpacity);
    }
}
