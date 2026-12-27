using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;

// sky <install> [--dump <dir>] [map ...]: for each map, the sky T6WorldSky publishes (GfxWorld.skyBoxModel, its one
// material, technique 3 pass 0) and the evidence its transcribed shader (Content/T6SkyShader.cs) rests on: the vertex
// and pixel programs' container checksums, which must equal the transcribed ones, and every argument of the pass
// (per-primitive, per-object, stable: the code constants and material constants the programs read). --dump writes
// the first map's programs as <dir>/<name>.vs.dxbc / .ps.dxbc and its arguments as <dir>/<name>.args.txt, the input
// of `fxc /dumpbin /Lx` and Tools/transcribe_ps4.py. Without maps: every zone/all/mp_*.ff map. Exit code 0 only when
// every map's sky draws with the transcribed programs.
internal static class SkyCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests sky <install> [--dump <dir>] [map ...]");
            return 2;
        }
        string install = args[0];
        string? dump = null;
        var maps = new List<string>();
        for (int i = 1; i < args.Length; ++i)
        {
            if (args[i] == "--dump" && i + 1 < args.Length)
                dump = args[++i];
            else
                maps.Add(args[i]);
        }
        if (maps.Count == 0)
            maps.AddRange(WorldCommand.Maps(install));
        using var database = new XAssetDatabase(install, TestInstall.Language(install));
        database.LoadMpResidentZones();
        int failures = 0;
        foreach (string map in maps)
        {
            try
            {
                if (!RunOne(database, map, dump))
                    ++failures;
            }
            catch (Exception e)
            {
                Console.WriteLine($"FAIL {map,-24} {e.GetType().Name}: {e.Message}");
                ++failures;
            }
            dump = null;
        }
        Console.WriteLine($"{maps.Count - failures}/{maps.Count} skies draw with the transcribed retail sky shader");
        return failures == 0 ? 0 : 1;
    }

    static bool RunOne(XAssetDatabase database, string map, string? dump)
    {
        var zone = database.LoadMpLevel(map);
        uint gfxWorld = T6WorldSky.GfxWorldOf(zone);
        // The model's one material, found independently of T6WorldSky.Extract so a program that differs from the
        // transcription can still be dumped.
        string modelName = zone.String(zone.U32(gfxWorld + L.GfxWorld.skyBoxModel));
        var mesh = T6WorldExtractor.ExtractStaticMesh(zone, modelName);
        if (mesh is null || mesh.Sections.Select(s => s.Material).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
        {
            Console.WriteLine($"FAIL {map,-24} skyBoxModel '{modelName}' is missing or draws several materials");
            return false;
        }
        var ui = new T6UiAssets(zone.Database);
        var material = ui.MaterialAt(zone.Database.Find(XAssetType.Material, mesh.Sections[0].Material)!.Header);
        byte[] vs = material.VertexShaderProgram(T6WorldSky.TechniqueEmissive, 0)!;
        byte[] ps = material.PixelShaderProgram(T6WorldSky.TechniqueEmissive, 0)!;
        string vsSum = T6WorldSky.Checksum(vs), psSum = T6WorldSky.Checksum(ps);
        var sky = T6WorldSky.Extract(zone, gfxWorld, T6WorldSky.ReadSun(zone, gfxWorld), out string? unsupported);
        bool transcribed = sky is not null;
        if (sky is not null)
        {
            // G-B2b: the per-view code constants are collection parameters (T6View: R_SetSkyConstants,
            // R_SetSkyDynamicIntensity, R_SetSkyColorMatrix; T6WorldFog: R_SetFrameFog); hdrControl0 is the view's scene
            // colour encoding, never a baked parameter.
            var parameters = T6SkyShader.Parameters(sky).ToDictionary(p => p.Name);
            string[] view = ["skyTransition", "skyColorMultiplier", "colorMatrixR", "colorMatrixG", "colorMatrixB"];
            string[] fog = ["fogColor", "fogConsts", "fogConsts2", "sunFogDir", "sunFogColor", "sunFog"];
            string? wrong = parameters.ContainsKey("hdrControl0") ? "hdrControl0 is a material parameter" :
                view.FirstOrDefault(n => !parameters.TryGetValue(n, out var p) || p.Collection != T6SkyShader.ViewCollection) is { } v ? $"{v} is not a {T6SkyShader.ViewCollection} parameter" :
                fog.FirstOrDefault(n => !parameters.TryGetValue(n, out var p) || p.Collection != T6SkyShader.WorldFogCollection) is { } f ? $"{f} is not a {T6SkyShader.WorldFogCollection} parameter" :
                T6SkyShader.Hlsl.Contains("hdrControl0)", StringComparison.Ordinal) || T6SkyShader.Hlsl.Contains("o0.rgb * o0.rgb", StringComparison.Ordinal)
                    ? "the pixel program still applies hdrControl0 or decodes its output" :
                // G-E18b: the sky applies the retail fog itself, so its document opts out of the engine's view fog.
                !(System.Text.Json.JsonDocument.Parse(T6ContentPlugin.WriteSkyMaterialDocument("materials/sky",
                    T6ContentPlugin.TextureIdentity(sky.CubeImage), sky)).RootElement.GetProperty("shader")
                    .TryGetProperty("appliesOwnFog", out var ownFog) && ownFog.GetBoolean())
                    ? "the sky document does not set appliesOwnFog" : null;
            if (wrong is not null)
            {
                unsupported = $"sky parameters: {wrong}";
                sky = null;
                transcribed = false;
            }
        }
        Console.WriteLine($"{(transcribed ? "ok  " : "FAIL")} {map,-24} {modelName}: {material.Name}, vs {vsSum} ps {psSum}" +
            (sky is null ? $" ({unsupported})" : $", cube {sky.CubeImage}, exposure {sky.Exposure}, skyBoxRotationSize ({string.Join(' ', sky.SkyBoxRotationSize)}) " +
            $"skyColorParms ({string.Join(' ', sky.SkyColorParms)}) twoSided {sky.TwoSided}"));
        if (dump is not null)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllBytes(Path.Combine(dump, T6WorldSky.SkyShader + ".vs.dxbc"), vs);
            File.WriteAllBytes(Path.Combine(dump, T6WorldSky.SkyShader + ".ps.dxbc"), ps);
            var text = new System.Text.StringBuilder();
            text.AppendLine($"map {map} model {modelName} material {material.Name} techset {material.TechniqueSetName}");
            foreach (var a in material.RawArguments(T6WorldSky.TechniqueEmissive, 0)!)
            {
                string detail = a.Type switch
                {
                    T6MaterialArgumentType.CodeVertexConst or T6MaterialArgumentType.CodePixelConst =>
                        $"code const {a.Value & 0xffff} firstRow {(a.Value >> 16) & 0xff} rowCount {a.Value >> 24}",
                    T6MaterialArgumentType.CodePixelSampler => $"code sampler {a.Value}",
                    T6MaterialArgumentType.LiteralVertexConst or T6MaterialArgumentType.LiteralPixelConst =>
                        $"literal ({string.Join(' ', a.Literal!)})",
                    _ => $"nameHash 0x{a.Value:X8}",
                };
                text.AppendLine($"{a.Type,-22} location {a.Location,5} (tex {a.Location & 0xff} smp {a.Location >> 8}) " +
                    $"size {a.Size} buffer {a.Buffer} {detail}");
            }
            foreach (var t in material.Textures)
                text.AppendLine($"texture 0x{t.NameHash:X8} samplerState 0x{t.SamplerState:X2} semantic {t.Semantic} image {t.ImageName}");
            foreach (var c in material.Constants)
                text.AppendLine($"constant 0x{c.NameHash:X8} {c.Name} ({c.X} {c.Y} {c.Z} {c.W})");
            File.WriteAllText(Path.Combine(dump, T6WorldSky.SkyShader + ".args.txt"), text.ToString());
        }
        return transcribed;
    }
}
