using System.Numerics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // G-B2b: the T6View collection (T6ViewCollection.cs) against the unchanged retail routines. Every expected value is
    // a line of Tests/LaneHOracle/view_collection_oracle.py (t6mp R_SetSkyColorMatrix 0072b7e0, R_SetSkyDynamicIntensity
    // 0072cd60, R_SetHDRControlConstants 0072b8d0 in unicorn; log build/t6-G-B2b-20261011/view_collection_oracle.log).
    [HudSuite("client-view-collection")]
    static void CheckClientViewCollection(T6HudRig rig)
    {
        // R_SetSkyColorMatrix: consts 0x22..0x24 (colorMatrixR/G/B) for r_skyColorTemp across the four locus branches
        // (below 2222, 2222..4000, 4000.., and both clamps).
        (float Temp, uint[] Bits)[] matrices =
        [
            (6500, [0x3f800000, 0, 0, 0, 0, 0x3f800000, 0, 0, 0, 0, 0x3f800000, 0]),
            (1650, [0x3fd36000, 0x3f95c000, 0x3db40000, 0, 0xbd6c0000, 0x3f14c000, 0x3c100000, 0, 0xbcf00000, 0xbd940000, 0x3d700000, 0]),
            (2222, [0x3fb6e000, 0x3f3ec000, 0x3d880000, 0, 0xbd140000, 0x3f3f8000, 0x3c400000, 0, 0xbcc80000, 0xbd8c0000, 0x3e220000, 0]),
            (3000, [0x3fa06000, 0x3ed70000, 0x3d380000, 0, 0xbca80000, 0x3f5ec000, 0x3c300000, 0, 0xbc980000, 0xbd680000, 0x3eac0000, 0]),
            (4000, [0x3f90e000, 0x3e570000, 0x3ce00000, 0, 0xbc200000, 0x3f710000, 0x3c000000, 0, 0xbc400000, 0xbd1c0000, 0x3f104000, 0]),
            (5000, [0x3f87e000, 0x3dbe0000, 0x3c600000, 0, 0xbba00000, 0x3f7a0000, 0x3ba00000, 0, 0xbbc00000, 0xbcb00000, 0x3f438000, 0]),
            (9000, [0x3f72c000, 0xbd900000, 0xbc600000, 0, 0x3b400000, 0x3f81a000, 0xbbc00000, 0, 0x3be00000, 0x3cc80000, 0x3fa24000, 0]),
            (25000, [0x3f60c000, 0xbe1b0000, 0xbd1c0000, 0, 0x3be00000, 0x3f81c000, 0xbc880000, 0, 0x3c980000, 0x3d920000, 0x3fe34000, 0]),
        ];
        foreach (var (temp, expected) in matrices)
        {
            var (r, g, b) = T6ViewParameters.SkyColorMatrix(temp);
            uint[] got = [.. VectorBits(r), .. VectorBits(g), .. VectorBits(b)];
            rig.Check(got.SequenceEqual(expected), System.FormattableString.Invariant(
                $"colour matrix at r_skyColorTemp {temp}: retail bits ({string.Join(' ', got.Select(v => v.ToString("x8")))})"));
        }

        // R_SetSkyDynamicIntensity: consts 0xca for (forward z, angle0, angle1, factor0, factor1).
        (float Z, float A0, float A1, float F0, float F1, uint Bits)[] intensities =
        [
            (0, 90, 90, 1, 1, 0x3f800000),          // the registered defaults: a degenerate span gives factor0
            (0.5f, 0, 60, 0.5f, 2, 0x3f800001),     // inside the span (the last bit is __libm_sse2_cosf's)
            (-0.25f, 0, 60, 0.5f, 2, 0x3f000000),   // below angle0: clamped to factor0
            (1, 0, 60, 0.5f, 2, 0x40000000),        // above angle1: clamped to factor1
            (0.70710677f, -30, 75, 3, 0.25f, 0x3f9152c5),
            (0.3f, 20, 20, 4, 8, 0x40800000),
        ];
        foreach (var c in intensities)
        {
            uint got = Bits(T6ViewParameters.SkyDynamicIntensity(c.Z, c.A0, c.A1, c.F0, c.F1));
            rig.Check(got == c.Bits, System.FormattableString.Invariant(
                $"sky intensity z {c.Z} angles {c.A0}/{c.A1} factors {c.F0}/{c.F1}: {got:x8} (retail {c.Bits:x8})"));
        }

        // R_SetHDRControlConstants: hdrControl0 for the poses' remaps (1/32, 2^-4.5) and r_exposureTweak's 3e6b011a.
        (uint Remap, uint[] Bits)[] hdr =
        [
            (0x3d000000, [0x3d000000, 0, 0x42000000, 0x42000000]),
            (0x3d3504f3, [0x3d3504f3, 0, 0x41b504f3, 0x41b504f3]),
            (0x3e6b011a, [0x3e6b011a, 0, 0x408b6f8d, 0x408b6f8d]),
        ];
        foreach (var (remap, expected) in hdr)
        {
            uint[] got = VectorBits(T6ViewParameters.HdrControl0(BitConverter.UInt32BitsToSingle(remap)));
            rig.Check(got.SequenceEqual(expected), $"hdrControl0 for exposureRemap {remap:x8}: retail bits");
        }

        // R_SetHeroLighting (t6mp 0072b5a0): consts 0x97..0x99 (heroLightingR/G/B, the cloth program) for r_heroLightScale;
        // a missing dvar reads the origin (Dvar_GetVec3).
        (Vector3 Scale, uint[] Bits)[] heroes =
        [
            (new(1, 1, 1), [0x3f800000, 0, 0, 0, 0, 0x3f800000, 0, 0, 0, 0, 0x3f800000, 0]),
            (new(0.5f, 1.25f, 2), [0x3f000000, 0, 0, 0, 0, 0x3fa00000, 0, 0, 0, 0, 0x40000000, 0]),
            (Vector3.Zero, [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ];
        foreach (var (scale, expected) in heroes)
        {
            var (r, g, b) = T6ViewParameters.HeroLighting(scale);
            uint[] got = [.. VectorBits(r), .. VectorBits(g), .. VectorBits(b)];
            rig.Check(got.SequenceEqual(expected), System.FormattableString.Invariant(
                $"hero lighting at r_heroLightScale {scale}: retail bits ({string.Join(' ', got.Select(v => v.ToString("x8")))})"));
        }

        // R_SetSkyConstants (t6mp inlined 0072e2a9): (Dvar_GetFloat(r_skyTransition), (float)Dvar_GetInt(r_shaderDebugA),
        // (float)Dvar_GetInt(r_shaderDebugB), Dvar_GetFloat(r_shaderDebugC)).
        rig.Check(T6ViewParameters.SkyConstants(0.25f, 1, 0, 0.5f) == new Vector4(0.25f, 1, 0, 0.5f),
            "skyTransition = (r_skyTransition, shaderDebugA, shaderDebugB, shaderDebugC)");

        // The content's collection defaults are retail's values at the registered dvar defaults, so a frame drawn
        // before the first publication is still retail's (T6SkyShader.Parameters).
        var dvars = rig.Game.Dvars;
        var inputs = new T6ClientViewCollection.DvarInputs();
        var defaults = inputs.Read(dvars, 0, null, Vector4.Zero);
        rig.Check(T6ViewParameters.Collection == T6.Content.T6SkyShader.ViewCollection &&
            defaults.ColorMatrixR == Vector4.UnitX && defaults.ColorMatrixG == Vector4.UnitY && defaults.ColorMatrixB == Vector4.UnitZ &&
            defaults.SkyColorMultiplier == Vector4.One && defaults.SkyTransition == Vector4.Zero && defaults.HdrControl0 == Vector4.Zero,
            "registered dvar defaults give the sky material's T6View defaults (identity matrix, multiplier 1, transition 0); " +
            "no exposure sample keeps the previous hdrControl0");
        var clothDefaults = T6.Content.T6LprobeShader.CollectionParameters(cloth: true)
            .Where(p => p.Collection == T6ViewParameters.Collection).ToDictionary(p => p.Name, p => p.Value!);
        rig.Check(clothDefaults.Count == 3 &&
            clothDefaults["heroLightingR"].SequenceEqual(VectorFloats(defaults.HeroLightingR)) &&
            clothDefaults["heroLightingG"].SequenceEqual(VectorFloats(defaults.HeroLightingG)) &&
            clothDefaults["heroLightingB"].SequenceEqual(VectorFloats(defaults.HeroLightingB)) &&
            defaults.HeroLightingR == new Vector4(1, 0, 0, 0) && defaults.HeroLightingB == new Vector4(0, 0, 1, 0),
            "registered r_heroLightScale (1, 1, 1) gives the cloth material's T6View hero lighting defaults (identity rows)");

        // consts 218 (CONST_SRC_CODE_INVERSE_TRANSPOSE_VIEW_MATRIX) rows 0..2, the eye cornea's inverseViewMatrix: row i =
        // (-left_i, up_i, forward_i) of the view axis (R_GetCodeMatrix t6zm 0076fdc0 over R_SetupViewMatrix 0050ea60). The view
        // at angles (0, 0, 0) is the identity axis (the cornea material's collection defaults); a view yawed to +y maps the
        // view-space forward (0, 0, 1) to the world +y (dot with the rows); a pitched / rolled view's rows stay orthonormal.
        {
            Span<float> axis = stackalloc float[9];
            T6ClientViewCollection.ViewAxis(new MinimalViewInfo(Vector3.Zero, new EulerRotation(0, 0, 0), 65), axis);
            var level = T6ViewParameters.InverseViewMatrixRows(axis);
            var cornea = T6.Content.T6LprobeShader.CollectionParameters(cloth: false, cornea: true)
                .Where(p => p.Collection == T6ViewParameters.Collection).ToDictionary(p => p.Name, p => p.Value!);
            rig.Check(cornea.Count == 3 && cornea["inverseViewMatrixRow0"].SequenceEqual(VectorFloats(level.Row0)) &&
                cornea["inverseViewMatrixRow1"].SequenceEqual(VectorFloats(level.Row1)) &&
                cornea["inverseViewMatrixRow2"].SequenceEqual(VectorFloats(level.Row2)) &&
                level.Row0 == defaults.InverseViewMatrixRow0 && level.Row1 == defaults.InverseViewMatrixRow1 && level.Row2 == defaults.InverseViewMatrixRow2,
                "the view at angles (0, 0, 0) gives the cornea material's T6View inverse view matrix defaults");
            T6ClientViewCollection.ViewAxis(new MinimalViewInfo(Vector3.Zero, new EulerRotation(0, 90, 0), 65), axis);
            var yawed = T6ViewParameters.InverseViewMatrixRows(axis);
            Vector3 worldForward = new(Vector3.Dot(new(0, 0, 1), new(yawed.Row0.X, yawed.Row0.Y, yawed.Row0.Z)),
                Vector3.Dot(new(0, 0, 1), new(yawed.Row1.X, yawed.Row1.Y, yawed.Row1.Z)),
                Vector3.Dot(new(0, 0, 1), new(yawed.Row2.X, yawed.Row2.Y, yawed.Row2.Z)));
            T6ClientViewCollection.ViewAxis(new MinimalViewInfo(Vector3.Zero, new EulerRotation(31, 117, -23), 65), axis);
            var tilted = T6ViewParameters.InverseViewMatrixRows(axis);
            var r0 = new Vector3(tilted.Row0.X, tilted.Row0.Y, tilted.Row0.Z);
            var r1 = new Vector3(tilted.Row1.X, tilted.Row1.Y, tilted.Row1.Z);
            var r2 = new Vector3(tilted.Row2.X, tilted.Row2.Y, tilted.Row2.Z);
            rig.Check((worldForward - Vector3.UnitY).Length() < 1e-6f && yawed.Row0.W == 0 &&
                MathF.Abs(r0.Length() - 1) < 1e-6f && MathF.Abs(r1.Length() - 1) < 1e-6f && MathF.Abs(r2.Length() - 1) < 1e-6f &&
                MathF.Abs(Vector3.Dot(r0, r1)) < 1e-6f && MathF.Abs(Vector3.Dot(r0, r2)) < 1e-6f && MathF.Abs(Vector3.Dot(r1, r2)) < 1e-6f,
                "inverse view matrix rows: a yaw-90 view maps view forward to world +y; a tilted view's rows are orthonormal");
        }

        // A changed dvar reaches the next frame (the cached colour matrix follows r_skyColorTemp's bits).
        var colorTemp = dvars.Dvar_FindVar("r_skyColorTemp"u8) ?? throw new InvalidOperationException("r_skyColorTemp is not registered.");
        var factor1 = dvars.Dvar_FindVar("r_sky_intensity_factor1"u8) ?? throw new InvalidOperationException("r_sky_intensity_factor1 is not registered.");
        var angle1 = dvars.Dvar_FindVar("r_sky_intensity_angle1"u8) ?? throw new InvalidOperationException("r_sky_intensity_angle1 is not registered.");
        float oldTemp = Dvars.Dvar_GetFloat(colorTemp), oldFactor1 = Dvars.Dvar_GetFloat(factor1), oldAngle1 = Dvars.Dvar_GetFloat(angle1);
        try
        {
            dvars.Dvar_SetFloatFromSource(colorTemp, 3000, DvarSetSource.Internal);
            dvars.Dvar_SetFloatFromSource(factor1, 2, DvarSetSource.Internal);
            dvars.Dvar_SetFloatFromSource(angle1, 0, DvarSetSource.Internal);
            // angle0 90 (the zenith, cos 1) and angle1 0 (the horizon, cos ~0): a level view (z 0) is at angle1.
            var changed = inputs.Read(dvars, 0, null, Vector4.Zero);
            float expectedIntensity = T6ViewParameters.SkyDynamicIntensity(0, 90, 0, 1, 2);
            rig.Check(VectorBits(changed.ColorMatrixR).SequenceEqual(matrices[3].Bits[..4]) && expectedIntensity > 1.99f &&
                changed.SkyColorMultiplier.X == expectedIntensity && changed.SkyColorMultiplier.W == expectedIntensity,
                "changed r_skyColorTemp / intensity dvars reach the next frame's constants");
        }
        finally
        {
            dvars.Dvar_SetFloatFromSource(colorTemp, oldTemp, DvarSetSource.Internal);
            dvars.Dvar_SetFloatFromSource(factor1, oldFactor1, DvarSetSource.Internal);
            dvars.Dvar_SetFloatFromSource(angle1, oldAngle1, DvarSetSource.Internal);
        }

        // The loaded map at the fixed graphics pose on the spawn frame: the exposure sample the view publishes
        // (client-render-exposure) and the view's forward give the frame's T6View constants.
        foreach (var world in rig.Game.Database.AssetsOfType(T6.Content.Loader.XAssetType.GfxWorld))
        {
            var pose = PoseOf(world.Name);
            (float Yaw, uint[] Hdr)? expected =
                world.Name.Contains("mp_raid", StringComparison.OrdinalIgnoreCase) ? (180f, [0x3d3504f3, 0, 0x41b504f3, 0x41b504f3]) :
                world.Name.Contains("zm_transit", StringComparison.OrdinalIgnoreCase) ? (-90f, [0x3d000000, 0, 0x42000000, 0x42000000]) :
                null;
            var map = T6FxViewExposure.Capture(rig.Game.Database.Memory, world.Header);
            var cg = new LuiCodCgame();
            cg.refdefVieworg[0] = pose.Eye.X; cg.refdefVieworg[1] = pose.Eye.Y; cg.refdefVieworg[2] = pose.Eye.Z;
            cg.ModifierVolumesLifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
            cg.playerTeleported = true;
            using var owner = new T6ClientViewExposure(map, cg.ModifierVolumesLifecycle,
                () => new(false, 0, false, 0), _ => throw new InvalidOperationException("null r_exposureValue is never written"),
                () => cg.playerTeleported);
            var sample = owner.Frame(pose.Eye);
            var camera = new MinimalViewInfo(pose.Eye, new EulerRotation(0, expected?.Yaw ?? 0, 0), 65);
            var constants = new T6ClientViewCollection.DvarInputs().Read(dvars, T6ClientViewCollection.ForwardZ(camera),
                sample.ExposureRemap, Vector4.Zero);
            string hdrText = string.Join(' ', VectorBits(constants.HdrControl0).Select(v => v.ToString("x8")));
            Console.WriteLine(System.FormattableString.Invariant(
                $"view collection {world.Name} at {pose.Name}: hdrControl0 {hdrText} skyColorMultiplier {Bits(constants.SkyColorMultiplier.X):x8} skyTransition {constants.SkyTransition} colorMatrix {constants.ColorMatrixR} {constants.ColorMatrixG} {constants.ColorMatrixB}"));
            if (expected is { } e)
                rig.Check(VectorBits(constants.HdrControl0).SequenceEqual(e.Hdr) && Bits(constants.SkyColorMultiplier.X) == 0x3f800000 &&
                    constants.SkyColorMultiplier == new Vector4(1, 1, 1, 1) && constants.SkyTransition == Vector4.Zero &&
                    constants.ColorMatrixR == Vector4.UnitX && constants.ColorMatrixG == Vector4.UnitY && constants.ColorMatrixB == Vector4.UnitZ,
                    $"{world.Name}: T6View at {pose.Name} is retail's (hdrControl0 {string.Join(' ', e.Hdr.Select(v => v.ToString("x8")))}, " +
                    "multiplier 1, identity colour matrix, transition 0)");
            else
                rig.Check(float.IsFinite(constants.HdrControl0.X) && constants.HdrControl0.X > 0,
                    $"{world.Name}: no recorded retail pose; the published hdrControl0 is finite");
        }
    }

    static float[] VectorFloats(Vector4 v) => [v.X, v.Y, v.Z, v.W];
    static uint[] VectorBits(Vector4 v) => [Bits(v.X), Bits(v.Y), Bits(v.Z), Bits(v.W)];
}
