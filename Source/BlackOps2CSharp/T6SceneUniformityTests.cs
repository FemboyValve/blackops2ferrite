using System.Buffers.Binary;
using System.Numerics;
using System.Text.RegularExpressions;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// G-B2d: the scene uniformity check of Docs/T6SceneRadianceContract.md section 5 item 3. Retail stores
// sqrt(radiance * exposureRemap) for every family, so one exposure step of 1 moves every family's stored value by
// sqrt(1/2). This suite checks the PUBLICATION half on the loaded map at its graphics pose, for both ways the exposure
// moves:
//   A. refdef exposure + 1 (R_UpdateExposureValue t6zm 0088db60: the same map with every authored exposure + 1);
//   B. r_exposureTweak 1 and r_exposureValue + 1 (R_SetExposure 0088dca0: the remap follows the dvar).
// Per family, what decides the stored value:
//   * sky, BSP, static models, viewmodel (lprobe camo / cloth, tile blend): the view's E1 pre-exposure
//     (T6ViewPostProcess, Gamma2), the materials carry no exposure of their own (checked on their HLSL);
//   * FX sprites: the indexed program's own bytes: hdrControl0 / fog code constants (T6ClientFxViewInputs.Build, read
//     back from the constant buffer of a real FX material) and the vertex colour FX_ApplyLightingFrac (00549260) lit
//     with refdef.linearExposure (0088dc7f).
// Retail findings this suite pins (not port defects): an FX element with lightingFrac 0 carries no exposure (its colour
// is the authored colour >> 1) and does not move; under r_exposureTweak the lit FX colour does not move either, since
// refdef.linearExposure is the adapted exposure and ignores the tweak (only hdrControl0 follows it).
// The STORED-TARGET half (a GPU readback of the scene through DrawMaterialToRenderTarget) is not run: the hud rig has no
// renderer (World(null)), DrawMaterialToRenderTarget binds black scene inputs and runs before the scene
// (docs/post_processing.md), and no managed render-target readback exists. Engine request recorded in
// Docs/Status/G-B2d.md.
internal sealed partial class T6ServerGame
{
    [HudSuite("scene-uniformity")]
    static void CheckSceneUniformity(T6HudRig rig)
    {
        CheckUniformityMaterialContract(rig);
        var database = rig.Game.Database;
        var assets = new T6.Content.Ui.T6UiAssets(database);
        var graph = T6FxGraph.Capture(database.Memory, database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        var probe = FindFxFogProbe(assets, graph);
        rig.Check(probe is not null, "the loaded zones carry an FX material whose vertex program reads hdrControl0 and fogColor");
        Console.WriteLine($"scene-uniformity: FX probe material {probe?.Material.Name ?? "<none>"}");

        var store = rig.Game.Dvars;
        var value = store.Dvar_FindVar("r_exposureValue"u8) ?? throw new InvalidOperationException("Actual renderer exposure dvar missing.");
        var tweak = store.Dvar_FindVar("r_exposureTweak"u8) ?? throw new InvalidOperationException("Actual renderer tweak dvar missing.");
        float oldValue = Dvars.Dvar_GetFloat(value); bool oldTweak = Dvars.Dvar_GetBool(tweak);
        try
        {
            foreach (var world in database.AssetsOfType(XAssetType.GfxWorld))
            {
                var pose = PoseOf(world.Name);
                var map = T6FxViewExposure.Capture(database.Memory, world.Header);
                var fogMap = T6ViewWorldFog.Capture(database.Memory, world.Header);
                fogMap.Initialize(pose.Eye);
                var fog = fogMap.Update(pose.Eye, 0, T6ViewWorldFog.DefaultBank, playerTeleported: true);

                // A. The refdef exposure + 1: the same world tables with every authored exposure one stop higher.
                var shifted = new T6FxViewExposure(map.SunExposure + 1,
                    map.Volumes.ToArray().Select(v => v with { Exposure = v.Exposure + 1 }).ToArray(), map.Planes);
                var a0 = SpawnSample(map, pose.Eye);
                var a1 = SpawnSample(shifted, pose.Eye);
                rig.Check(Bits(a1.Exposure) == Bits(a0.Exposure + 1),
                    $"{world.Name} A: one stop on every authored exposure moves the spawn refdef exposure by exactly 1 ({a0.Exposure} -> {a1.Exposure})");
                CheckUniformityStep(rig, $"{world.Name} A (refdef exposure +1)", a0, a1, fog, pose.Eye, probe, litMoves: true);

                // B. r_exposureTweak 1, r_exposureValue stepped by 1 through the view's exposure owner and the real dvars.
                var cg = new LuiCodCgame();
                cg.refdefVieworg[0] = pose.Eye.X; cg.refdefVieworg[1] = pose.Eye.Y; cg.refdefVieworg[2] = pose.Eye.Z;
                cg.ModifierVolumesLifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
                cg.playerTeleported = true;
                int writes = 0;
                using var owner = new T6ClientViewExposure(map, cg.ModifierVolumesLifecycle,
                    () => new(Dvars.Dvar_GetBool(tweak), Dvars.Dvar_GetFloat(value), true, value.Current.Value),
                    selected => { ++writes; store.Dvar_SetFloatFromSource(value, selected, DvarSetSource.Internal); },
                    () => cg.playerTeleported);
                store.Dvar_SetBoolFromSource(tweak, true, DvarSetSource.Internal);
                store.Dvar_SetFloatFromSource(value, a0.Exposure, DvarSetSource.Internal);
                // playerTeleported on both frames: the refdef exposure snaps to the same target, so only the tweak moves.
                var b0 = owner.Frame(pose.Eye);
                store.Dvar_SetFloatFromSource(value, a0.Exposure + 1, DvarSetSource.Internal);
                var b1 = owner.Frame(pose.Eye);
                rig.Check(writes == 0 && Bits(b0.ExposureRemap) == Bits(a0.ExposureRemap) && Bits(b1.Exposure) == Bits(b0.Exposure) &&
                    Bits(b1.LinearExposure) == Bits(b0.LinearExposure),
                    $"{world.Name} B: the tweak drives postFx exposureRemap only; the refdef exposure and linearExposure keep adapting (no Internal write)");
                CheckUniformityStep(rig, $"{world.Name} B (r_exposureTweak, r_exposureValue +1)", b0, b1, fog, pose.Eye, probe, litMoves: false);
            }
        }
        finally
        {
            store.Dvar_SetFloatFromSource(value, oldValue, DvarSetSource.Internal);
            store.Dvar_SetBoolFromSource(tweak, oldTweak, DvarSetSource.Internal);
        }
        Console.WriteLine("scene-uniformity: stored-target GPU readback NOT RUN (no headless renderer / scene-input " +
            "render-target draw / managed readback): engine request in Docs/Status/G-B2d.md");
    }

    static T6FxViewExposure.Sample SpawnSample(T6FxViewExposure kernel, Vector3 eye)
    {
        kernel.Initialize(eye);
        return kernel.Update(eye, teleported: true, tweakExposure: false, exposureValue: 0);
    }

    static readonly float SqrtHalf = MathF.Sqrt(0.5f);

    /// <summary>One exposure step s0 -> s1 of one stop: every family's input to its stored value.</summary>
    static void CheckUniformityStep(T6HudRig rig, string step, T6FxViewExposure.Sample s0, T6FxViewExposure.Sample s1,
        in T6ClientFog.Constants fog, Vector3 eye, FxFogProbe? probe, bool litMoves)
    {
        rig.Check(Bits(s1.ExposureRemap * 2) == Bits(s0.ExposureRemap),
            $"{step}: postFx exposureRemap halves exactly ({Bits(s0.ExposureRemap):x8} -> {Bits(s1.ExposureRemap):x8})");

        // Sky / BSP / static model / viewmodel: the view's encoding. stored = sqrt(R * pre) (docs/scene_color_encoding.md).
        var submitted = new List<float?>();
        using (var view = new T6ViewPostProcess(s => submitted.Add(s?.SceneColorPreExposure)))
        {
            view.Publish(s0); view.Publish(s1);
            rig.Check(view.Settings.SceneColorTransfer == SceneColorTransfer.Gamma2 && submitted.Count == 2 &&
                submitted[0] is { } p0 && submitted[1] is { } p1 && Bits(p0) == Bits(s0.ExposureRemap) && Bits(p1) == Bits(s1.ExposureRemap) &&
                MathF.Sqrt(p1 / p0) == SqrtHalf,
                $"{step}: the view re-submits Gamma2 with the new pre-exposure: sky / BSP / static model / viewmodel stored values move by sqrt(1/2)");
        }

        // FX: the frame code constants of the two frames, built from the frame's fog and exposure sample.
        var camera = new MinimalViewInfo(eye, new EulerRotation(0, 90, 0), 65);
        float tan = MathF.Tan(65 * MathF.PI / 360);
        var f0 = T6ClientFxViewInputs.Build(camera, s0, fog, tan, tan * 0.5625f, 65, 4, 0);
        var f1 = T6ClientFxViewInputs.Build(camera, s1, fog, tan, tan * 0.5625f, 65, 4, 0);
        static bool Hdr(T6ClientFxScene.ViewInputs inputs, T6FxViewExposure.Sample sample) =>
            inputs.Constants.TryGetCode(123, out var c) && Bits(c.X) == Bits(sample.ExposureRemap) && c.Y == 0 &&
            Bits(c.Z) == Bits(1 / sample.ExposureRemap) && Bits(c.W) == Bits(1 / sample.ExposureRemap);
        static bool Fog(T6ClientFxScene.ViewInputs inputs, in T6ClientFog.Constants fog) =>
            inputs.Constants.TryGetCode(49, out var color) && color == fog.FogColor &&
            inputs.Constants.TryGetCode(47, out var consts) && consts == fog.FogConsts &&
            inputs.Constants.TryGetCode(48, out var consts2) && consts2 == fog.FogConsts2 &&
            inputs.Constants.TryGetCode(50, out var sun) && sun == fog.SunFog &&
            inputs.Constants.TryGetCode(51, out var dir) && dir == fog.SunFogDirection &&
            inputs.Constants.TryGetCode(52, out var sunColor) && sunColor == fog.SunFogColor;
        rig.Check(Hdr(f0, s0) && Hdr(f1, s1) && Fog(f0, fog) && Fog(f1, fog) &&
            Bits(f0.LinearExposure) == Bits(s0.LinearExposure) && Bits(f1.LinearExposure) == Bits(s1.LinearExposure),
            $"{step}: FX code constants are the frame's: hdrControl0 = (remap, 0, 1/remap, 1/remap) of its sample, the six fog constants the world fog owner's");
        if (probe is { } p)
        {
            var (h0, c0) = p.Read(f0.Constants);
            var (h1, c1) = p.Read(f1.Constants);
            rig.Check(Bits(h0) == Bits(s0.ExposureRemap) && Bits(h1) == Bits(s1.ExposureRemap) && c0 == fog.FogColor && c1 == fog.FogColor,
                $"{step}: {p.Material.Name}'s vertex constant buffer carries the frame's hdrControl0.x and fogColor (its fog term sqrt(saturate(fogColor * hdrControl0.x)) moves by sqrt(1/2))");
        }

        // FX sprite vertex colour: FX_ApplyLightingFrac with refdef.linearExposure (light grid 1, a mid colour).
        const uint color = 0xff60b0e0u;
        uint lit0 = T6FxEvaluation.ApplyLighting(color, 255, Vector3.One, f0.LinearExposure);
        uint lit1 = T6FxEvaluation.ApplyLighting(color, 255, Vector3.One, f1.LinearExposure);
        bool moved = true, same = lit0 == lit1;
        for (int lane = 0; lane < 3; ++lane)
        {
            float b0 = lit0 >> (lane * 8) & 255, b1 = lit1 >> (lane * 8) & 255;
            moved &= b0 > 8 && MathF.Abs(b1 - b0 * SqrtHalf) <= 1.5f;
        }
        if (litMoves)
            rig.Check(moved && !same, $"{step}: a lit FX sprite's vertex colour moves by sqrt(1/2) within 8-bit rounding ({lit0:x8} -> {lit1:x8})");
        else
            rig.Check(same, $"{step}: a lit FX sprite's vertex colour does not move (retail: refdef.linearExposure ignores r_exposureTweak) ({lit0:x8})");
        rig.Check(T6FxEvaluation.ApplyLighting(color, 0, Vector3.One, f0.LinearExposure) == T6FxEvaluation.ApplyLighting(color, 0, Vector3.One, f1.LinearExposure),
            $"{step}: an unlit FX sprite (lightingFrac 0: authored colour >> 1) carries no exposure and does not move (retail)");
    }

    /// <summary>The materials the view encodes: no exposure in their code (the retail `* hdrControl0.x; sqrt` tail is
    /// the E1 encoding), and EmissiveColor is not square-rooted.</summary>
    static void CheckUniformityMaterialContract(T6HudRig rig)
    {
        (string Name, string Hlsl)[] materials =
        [
            ("sky", T6SkyShader.Hlsl), ("viewmodel camo", T6LprobeShader.Hlsl), ("cloth", T6LprobeShader.ClothHlsl),
            ("tile blend", T6TileBlendShader.Hlsl), ("lit model (mc_lit_sm_r0c0n0s0)", T6LprobeShader.ModelHlsl),
            ("lit model, no specular map (mc_lit_sm_r0c0n0x0)", T6LprobeShader.ModelNoSpecularMapHlsl),
            ("lit model, detail normal map (mc_lit_sm_r0c0d0n0)", T6LprobeShader.ModelDetailHlsl),
            ("lit model, uv scroll (mc_lit_sm_r0c0n0s0_4w3wqfe5)", T6LprobeShader.ModelUvScrollHlsl),
        ];
        foreach (var (name, hlsl) in materials)
        {
            string code = Regex.Replace(Regex.Replace(hlsl, @"/\*.*?\*/", "", RegexOptions.Singleline), @"//[^\n]*", "");
            bool exposure = Regex.IsMatch(code, @"\bhdrControl[01]\b");
            var emissive = code.Split('\n').Where(line => line.Contains("output.EmissiveColor", StringComparison.Ordinal)).ToArray();
            rig.Check(!exposure && emissive.Length > 0 && emissive.All(line => !line.Contains("sqrt", StringComparison.Ordinal)),
                $"{name}: the material writes linear radiance (no hdrControl0, no sqrt on EmissiveColor): the view's encoding applies once");
        }
    }

    sealed record FxFogProbe(T6FxMaterials.Material Material, T6FxMaterials.Pass Pass, int Register, int HdrOffset, int FogOffset)
    {
        /// <summary>hdrControl0.x and fogColor as the frame's captured vertex constant buffer holds them.</summary>
        internal (float Hdr, Vector4 FogColor) Read(T6FxViewConstants frame)
        {
            var (layout, data) = frame.Capture(Pass);
            int index = Array.FindIndex(layout, l => l.Stage == WorldProgramStage.Vertex && l.ShaderRegister == Register);
            byte[] bytes = data[index].Bytes.ToArray();
            float F(int offset) => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset, 4));
            return (F(HdrOffset), new(F(FogOffset), F(FogOffset + 4), F(FogOffset + 8), F(FogOffset + 12)));
        }
    }

    /// <summary>The first FX material (by name) whose emissive vertex program reads hdrControl0 and fogColor. Each
    /// material is captured on its own, as the live scene does on first use: a material whose image has no resident
    /// pixels in this rig (a streamed zm image) is skipped, not a failure of this suite.</summary>
    static FxFogProbe? FindFxFogProbe(T6.Content.Ui.T6UiAssets assets, T6FxGraph graph)
    {
        var headers = graph.Effects.Values.SelectMany(effect => effect.Elements)
            .Where(element => element.Type is <= 6 or 11).SelectMany(element => element.AssetVisuals)
            .Where(header => header != 0).Distinct()
            .Select(header => (Header: header, Name: assets.MaterialAt(header).Name))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal);
        foreach (var (header, _) in headers)
        {
            T6FxMaterials.Material? material;
            try { T6FxMaterials.Capture(assets, [header], 3).Captured.TryGetValue(header, out material); }
            catch (InvalidDataException) { continue; }
            if (material is null) continue;
            foreach (var pass in material.Passes)
                foreach (var buffer in T6FxViewConstants.Reflect(pass.Vertex.Bytecode))
                {
                    var hdr = buffer.Used.FirstOrDefault(f => f.Name == "hdrControl0");
                    var fogColor = buffer.Used.FirstOrDefault(f => f.Name == "fogColor");
                    if (hdr.Name is null || fogColor.Name is null) continue;
                    return new(material, pass, buffer.Register, hdr.Offset, fogColor.Offset);
                }
        }
        return null;
    }
}
