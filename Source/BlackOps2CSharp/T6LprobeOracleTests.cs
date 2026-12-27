using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// G-B2c: the lprobe (weapon camo), cloth, tile-blend, (G-B14d) skin / gore / eye cornea and (G-B14i, G-B14k, G-B14m) lit model material shaders against the retail program pairs they
// transcribe. Tests/LaneHOracle/lprobe_oracle.py runs, through Tools/transcribe_sm4.py's evaluator, (1) the retail
// vertex + pixel programs of the zone and (2) the published material HLSL compiled with fxc inside a harness that
// reproduces the material template's vertex -> pixel input path, at the same fixed inputs, and compares retail's
// stored value sqrt(r0 * hdrControl0.x) with the template's E1 encoding of the material output. Its fixture
// (Tests/LaneHOracle/Data/lprobe_oracle.json) records the SHA-256 of the HLSL it evaluated; this suite fails a stale
// fixture, a family whose cases differ beyond the tolerance, and a published document that lost the tail's inputs.
// T6_LPROBE_ORACLE_DUMP=<dir> writes what the oracle reads: per family the retail DXBC pair, the material HLSL and its
// parameters (the first material of the loaded map carrying the family's pixel program).
internal static class T6LprobeOracleTests
{
    /// <summary><paramref name="VertexSha256"/>: the vertex program a family requires (the lit model families: T6LprobeShader.Extract
    /// routes by the program pair); null = the pixel program alone selects it.</summary>
    internal sealed record Family(string Name, string PixelSha256, string Hlsl, string VertexEntry, string PixelEntry,
        string[] TextureNames, bool HasHeroLighting, string? VertexSha256 = null);

    internal static readonly Family[] Families =
    [
        new("camo", T6LprobeShader.PixelSha256, T6LprobeShader.Hlsl, T6LprobeShader.VertexEntry, T6LprobeShader.PixelEntry,
            T6LprobeShader.TextureNames, false),
        new("cloth", T6LprobeShader.ClothPixelSha256, T6LprobeShader.ClothHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LprobeShader.ClothTextureNames, true),
        new("tile", T6TileBlendShader.PixelSha256, T6TileBlendShader.Hlsl, T6TileBlendShader.VertexEntry,
            T6TileBlendShader.PixelEntry, T6TileBlendShader.TextureNames, false),
        // G-B14d: the zombie skin family (zm_transit; Tests/LaneHOracle/lprobe_oracle.py skin / gore).
        new("skin", T6LitModelShader.SkinPixelSha256, T6LitModelShader.SkinHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LitModelShader.TextureNames, true),
        new("gore", T6LitModelShader.GorePixelSha256, T6LitModelShader.GoreHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LitModelShader.TextureNames, true),
        // G-B14d cornea: its own vertex + pixel programs, Unlit + lightingInputs, Translucent, T6View inverse view matrix rows.
        new("cornea", T6LitModelShader.CorneaPixelSha256, T6LitModelShader.CorneaHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LitModelShader.CorneaTextureNames, false),
        // G-B7b: the zombie eye glow (technique 3, Unlit, scriptVector2 from custom primitive data slot 2).
        new("eye", T6LitModelShader.EyePixelSha256, T6LitModelShader.EyeHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LitModelShader.EyeTextureNames, false),
        // G-B14i: the lit model program of mc_lit_sm_r0c0n0s0 (the m1911 viewmodel; PS F47F9FE6 with the camo VS).
        new("model", T6LprobeShader.ModelPixelSha256, T6LprobeShader.ModelHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LprobeShader.ModelTextureNames, false, T6LprobeShader.CamoVertexSha256),
        // G-B14k: the lit model programs of mc_lit_sm_r0c0n0x0 (PS 46035921, no specular map; Town's tires / vehicle bodies)
        // and mc_lit_sm_r0c0d0n0 (PS C4E6DF5A, detail normal map; Town's barricade boards), both with the camo VS.
        new("model_nospec", T6LprobeShader.ModelNoSpecularMapPixelSha256, T6LprobeShader.ModelNoSpecularMapHlsl,
            T6LprobeShader.VertexEntry, T6LprobeShader.PixelEntry, T6LprobeShader.ModelNoSpecularMapTextureNames, false,
            T6LprobeShader.CamoVertexSha256),
        new("model_detail", T6LprobeShader.ModelDetailPixelSha256, T6LprobeShader.ModelDetailHlsl,
            T6LprobeShader.VertexEntry, T6LprobeShader.PixelEntry, T6LprobeShader.ModelDetailTextureNames, false,
            T6LprobeShader.CamoVertexSha256),
        // G-B14m: the same lit model PS F47F9FE6 with the uv-scrolling VS 3BF84C38 (the Pack-a-Punch belts; gameTime.z scroll).
        new("model_scroll", T6LprobeShader.ModelPixelSha256, T6LprobeShader.ModelUvScrollHlsl, T6LprobeShader.VertexEntry,
            T6LprobeShader.PixelEntry, T6LprobeShader.ModelTextureNames, false, T6LprobeShader.UvScrollVertexSha256),
    ];

    /// <summary>Largest |retail - material| of a stored (encoded) channel the fixture may record: far inside the
    /// 8-bit target's 1/255 (the differences are float association of the template's input path).</summary>
    const double Tolerance = 1.0 / 4096.0;

    /// <summary>The SHA-256 of the HLSL's LF text: the raw-string HLSL carries the source file's line endings (CRLF in a
    /// checkout with core.autocrlf), and lprobe_oracle.py hashes the dumped file read in text mode (LF), so the fixture
    /// records the line-ending-independent digest.</summary>
    static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        text.Replace("\r\n", "\n", StringComparison.Ordinal))));

    [HudSuite("lprobe-oracle")]
    static void LprobeOracle(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var assets = new T6.Content.Ui.T6UiAssets(database);
        string? dump = Environment.GetEnvironmentVariable("T6_LPROBE_ORACLE_DUMP") is { Length: > 0 } d ? d : null;
        if (dump is not null) Directory.CreateDirectory(dump);
        var found = new Dictionary<string, int>();
        var first = new Dictionary<string, string>();
        foreach (var entry in database.AssetsOfType(XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var material = assets.MaterialAt(entry.Header);
            // Technique 5 carries every family but the eye glow, which is technique 3 (EMISSIVE).
            foreach (int technique in new[] { 5, T6LitModelShader.EyeTechnique })
            {
                if (!material.HasTechnique(technique) || material.PixelShaderProgram(technique, 0) is not { } ps) continue;
                string sha = Convert.ToHexString(SHA256.HashData(ps));
                string? vertexSha = material.VertexShaderProgram(technique, 0) is { } programVs
                    ? Convert.ToHexString(SHA256.HashData(programVs)) : null;
                // The lit model families are program pairs (T6LprobeShader.Extract): PS F47F9FE6 is "model" with the camo VS and
                // "model_scroll" with the uv-scrolling VS; with any other VS it is no family.
                var family = Families.FirstOrDefault(f => f.PixelSha256 == sha && (f.VertexSha256 is null || f.VertexSha256 == vertexSha));
                if (family is null || (family.Name == "eye") != (technique == T6LitModelShader.EyeTechnique)) continue;
                found[family.Name] = found.GetValueOrDefault(family.Name) + 1;
                if (first.ContainsKey(family.Name)) continue;
                first[family.Name] = material.Name;
                CheckDocument(rig, database, family, material.Name, dump, material.VertexShaderProgram(technique, 0)!, ps);
            }
        }
        Console.WriteLine($"lprobe-oracle: {string.Join(", ", Families.Select(f => $"{f.Name} {found.GetValueOrDefault(f.Name)}"))} materials on the loaded map");
        rig.Check(found.Count > 0, "the loaded map carries at least one lprobe / cloth / tile-blend / skin / gore / cornea / eye material");
        CheckOpticMaterials(rig, database, assets, requirePresent: false);
        CheckFixture(rig);
    }

    [HudSuite("optic-materials")]
    static void OpticMaterials(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var assets = new T6.Content.Ui.T6UiAssets(database);
        CheckOpticMaterials(rig, database, assets, requirePresent: true);
    }

    static void CheckOpticMaterials(T6HudRig rig, XAssetDatabase database, T6.Content.Ui.T6UiAssets assets, bool requirePresent)
    {
        var checkedFamilies = new Dictionary<T6OpticFamily, string>();
        string? reflexLens = null, reflexReticle = null;
        foreach (var entry in database.AssetsOfType(XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (entry.Name.Equals("mc/mtl_t6_attach_optic_reflex_lens", StringComparison.OrdinalIgnoreCase))
                reflexLens = entry.Name;
            if (reflexReticle is null && entry.Name.StartsWith("mc/mtl_t6_attach_optic_", StringComparison.OrdinalIgnoreCase) &&
                entry.Name.Contains("_reticle", StringComparison.OrdinalIgnoreCase))
                reflexReticle = entry.Name;
            var mat = assets.MaterialAt(entry.Header);
            foreach (int tech in new[] { 5, 3 })
            {
                if (!mat.HasTechnique(tech) || mat.PixelShaderProgram(tech, 0) is not { } ps) continue;
                var family = T6OpticShader.FamilyOf(Convert.ToHexString(SHA256.HashData(ps)));
                if (family is { } f && !checkedFamilies.ContainsKey(f))
                    checkedFamilies[f] = entry.Name;
            }
        }
        if (requirePresent)
        {
            rig.Check(reflexLens is not null, "optic-materials: mc/mtl_t6_attach_optic_reflex_lens is present in the loaded map");
            rig.Check(reflexReticle is not null, "optic-materials: mc/mtl_t6_attach_optic_*_reticle is present in the loaded map");
            rig.Check(checkedFamilies.ContainsKey(T6OpticFamily.ViewmodelTransparent),
                "optic-materials: at least one mc_sw4_3d_viewmodel_transparent material is present in the loaded map");
        }
        foreach (var (family, name) in checkedFamilies)
        {
            var info = T6MaterialExtractor.Extract(database, [name])[name];
            rig.Check(info.Lprobe is { Optic: var extracted } && extracted == family &&
                !T6MaterialExtractor.ShouldUseModelFallback(info),
                $"optic-materials ({name}): extracts to MJ01 v2 {family}, not T6ModelFallbackShader");
            byte[] docBytes = T6ContentPlugin.WriteLprobeMaterialDocument("materials/optic_test", info.Lprobe!, info);
            using var json = JsonDocument.Parse(docBytes);
            var shader = json.RootElement.GetProperty("shader");
            bool glass = T6OpticShader.IsGlass(family);
            string expectedBlend = glass ? "translucent" : "alphaComposite";
            rig.Check(json.RootElement.GetProperty("version").GetInt32() == 2 &&
                shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("blendMode").GetString() == expectedBlend &&
                shader.GetProperty("appliesOwnFog").GetBoolean() &&
                (shader.TryGetProperty("lightingInputs", out var li) && li.GetBoolean()) == glass &&
                shader.GetProperty("hlsl").GetString() == T6OpticShader.HlslOf(family),
                $"optic-materials ({name}): MJ01 v2 unlit {expectedBlend}, appliesOwnFog, lightingInputs={glass}, transcribed {family} HLSL");
        }
    }

    /// <summary>The published MJ01 v2 document of the family's first material: entries, the transcribed HLSL, the six
    /// T6WorldFog parameters (and the three T6View hero rows for cloth), no hdrControl0 in the material.</summary>
    static void CheckDocument(T6HudRig rig, XAssetDatabase database, Family family, string name, string? dump, byte[] vs, byte[] ps)
    {
        var info = T6MaterialExtractor.Extract(database, [name])[name];
        byte[] document = family.Name == "tile"
            ? T6ContentPlugin.WriteTileBlendMaterialDocument("materials/oracle", info.TileBlend!, info)
            : T6ContentPlugin.WriteLprobeMaterialDocument("materials/oracle", info.Lprobe!, info);
        using var json = JsonDocument.Parse(document);
        var shader = json.RootElement.GetProperty("shader");
        string hlsl = shader.GetProperty("hlsl").GetString()!;
        var parameters = shader.GetProperty("parameters").EnumerateArray().ToArray();
        var collection = parameters.Where(p => p.TryGetProperty("collection", out _))
            .ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("collection").GetString()!);
        bool fog = T6SceneFog.ParameterNames.All(n => collection.GetValueOrDefault(n) == T6SkyShader.WorldFogCollection);
        bool hero = T6LprobeShader.HeroLightingNames.All(n => collection.GetValueOrDefault(n) == T6SkyShader.ViewCollection);
        bool cornea = family.Name == "cornea";
        if (cornea)
        {
            var own = parameters.Where(p => !p.TryGetProperty("collection", out _) && p.GetProperty("type").GetString() == "vector")
                .Select(p => p.GetProperty("name").GetString()!).ToArray();
            bool rows = T6LitModelShader.InverseViewMatrixRowNames.All(n => collection.GetValueOrDefault(n) == T6SkyShader.ViewCollection);
            rig.Check(own.SequenceEqual(T6LitModelShader.CorneaConstants.Select(c => c.Name)) && rows &&
                shader.GetProperty("blendMode").GetString() == "translucent" && shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.TryGetProperty("lightingInputs", out var lighting) && lighting.GetBoolean(),
                $"cornea ({name}): the published document is a translucent Unlit surface with the lighting inputs, the nine $Globals " +
                "constants as vector parameters and the T6View inverse view matrix rows");
        }
        bool eye = family.Name == "eye";
        if (eye)
        {
            var own = parameters.Where(p => !p.TryGetProperty("collection", out _) && p.GetProperty("type").GetString() == "vector")
                .Select(p => p.GetProperty("name").GetString()!).ToArray();
            rig.Check(own.Length == 0 && shader.GetProperty("blendMode").GetString() == "opaque" &&
                shader.GetProperty("shadingModel").GetString() == "unlit" && !shader.TryGetProperty("lightingInputs", out _) &&
                hlsl.Contains("FerriteCustomPrimitiveData(2)", StringComparison.Ordinal),
                $"eye ({name}): the published document is an opaque Unlit surface without lighting inputs or material constants, " +
                "reading scriptVector2 from custom primitive data slot 2");
        }
        if (family.Name is "model" or "model_scroll")
        {
            var own = parameters.Where(p => !p.TryGetProperty("collection", out _) && p.GetProperty("type").GetString() == "vector")
                .Select(p => p.GetProperty("name").GetString()!).ToArray();
            rig.Check(own.SequenceEqual(["OcclusionAmount"]) && shader.GetProperty("blendMode").GetString() == "opaque" &&
                shader.GetProperty("twoSided").GetBoolean() == info.NoCull,
                $"{family.Name} ({name}): the published document carries occlusionAmount as its one vector parameter, an opaque surface, " +
                "two-sided exactly when the pass culls nothing");
        }
        if (family.Name is "model_nospec" or "model_detail")
        {
            // G-B14k: no specular map program has no material constant; the detail program carries detailScale (cb1[53]).
            var own = parameters.Where(p => !p.TryGetProperty("collection", out _) && p.GetProperty("type").GetString() == "vector")
                .Select(p => p.GetProperty("name").GetString()!).ToArray();
            string[] expectedOwn = family.Name == "model_detail" ? new[] { "DetailScale" } : Array.Empty<string>();
            var textures = parameters.Where(p => p.GetProperty("type").GetString() == "texture2d")
                .Select(p => p.GetProperty("name").GetString()!).ToArray();
            rig.Check(own.SequenceEqual(expectedOwn) && textures.SequenceEqual(family.TextureNames) &&
                shader.GetProperty("blendMode").GetString() == "opaque" && shader.GetProperty("twoSided").GetBoolean() == info.NoCull,
                $"{family.Name} ({name}): the published document carries [{string.Join(", ", expectedOwn)}] as its vector parameters, " +
                $"the textures {string.Join(" / ", family.TextureNames)}, an opaque surface, two-sided exactly when the pass culls nothing");
        }
        if (family.Name is "skin" or "gore")
        {
            var own = parameters.Where(p => !p.TryGetProperty("collection", out _) && p.GetProperty("type").GetString() == "vector")
                .Select(p => p.GetProperty("name").GetString()!).ToArray();
            rig.Check(own.SequenceEqual(T6LitModelShader.Constants.Select(c => c.Name)) &&
                shader.GetProperty("blendMode").GetString() == (family.Name == "gore" ? "masked" : "opaque"),
                $"{family.Name} ({name}): the published document carries the three $Globals constants as vector parameters " +
                $"and {(family.Name == "gore" ? "the Masked clip" : "an opaque surface")}");
        }
        // G-E18b: every family fogs itself (T6WorldFog), so the document opts out of the engine's view fog.
        rig.Check(shader.TryGetProperty("appliesOwnFog", out var ownFog) && ownFog.GetBoolean(),
            $"{family.Name} ({name}): the published document sets appliesOwnFog (the kernel applies the retail fog itself)");
        rig.Check(hlsl == family.Hlsl && shader.GetProperty("vertexEntry").GetString() == family.VertexEntry &&
            shader.GetProperty("pixelEntry").GetString() == family.PixelEntry &&
            shader.GetProperty("shadingModel").GetString() == (cornea || eye ? "unlit" : "defaultLit") && fog && hero == family.HasHeroLighting &&
            collection.Count == 6 + (family.HasHeroLighting || cornea ? 3 : 0) && !hlsl.Contains("(hdrControl0)", StringComparison.Ordinal) &&
            parameters.All(p => p.GetProperty("name").GetString() != "hdrControl0"),
            $"{family.Name} ({name}): the published document carries the transcribed program, its vertex fog " +
            $"(T6WorldFog){(family.HasHeroLighting ? ", the hero lighting rows (T6View)" : cornea ? ", the inverse view matrix rows (T6View)" : "")} and no hdrControl0 (E1 encodes)");
        if (dump is null) return;
        File.WriteAllBytes(Path.Combine(dump, family.Name + ".vs.dxbc"), vs);
        File.WriteAllBytes(Path.Combine(dump, family.Name + ".ps.dxbc"), ps);
        File.WriteAllText(Path.Combine(dump, family.Name + ".hlsl"), hlsl);
        File.WriteAllText(Path.Combine(dump, family.Name + ".json"), JsonSerializer.Serialize(new
        {
            Material = name,
            PixelSha256 = family.PixelSha256,
            HlslSha256 = Sha(hlsl),
            family.VertexEntry,
            family.PixelEntry,
            family.TextureNames,
            Parameters = parameters.Where(p => p.GetProperty("type").GetString() == "vector").Select(p => new
            {
                Name = p.GetProperty("name").GetString(),
                Value = p.GetProperty("value").EnumerateArray().Select(v => v.GetSingle()).ToArray(),
                Collection = p.TryGetProperty("collection", out var c) ? c.GetString() : null,
            }),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    static void CheckFixture(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null && fixture == null; directory = Path.GetDirectoryName(directory))
            foreach (string relative in new[] { "Tests/LaneHOracle/Data/lprobe_oracle.json",
                "projects/BlackOps2CSharp/Tests/LaneHOracle/Data/lprobe_oracle.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { fixture = candidate; break; }
            }
        rig.Check(fixture != null, "the lprobe oracle fixture (Tests/LaneHOracle/Data/lprobe_oracle.json) is present");
        if (fixture == null) return;
        using var document = JsonDocument.Parse(File.ReadAllBytes(fixture));
        var families = document.RootElement.GetProperty("families");
        foreach (var family in Families)
        {
            if (!families.TryGetProperty(family.Name, out var result))
            {
                rig.Check(false, $"{family.Name}: the oracle fixture has the family");
                continue;
            }
            int cases = result.GetProperty("cases").GetInt32(), failed = result.GetProperty("failed").GetInt32();
            double maxError = result.GetProperty("maxError").GetDouble();
            bool current = result.GetProperty("hlslSha256").GetString() == Sha(family.Hlsl);
            rig.Check(current && result.GetProperty("pixelSha256").GetString() == family.PixelSha256,
                $"{family.Name}: the fixture evaluated the current material HLSL and retail PS {family.PixelSha256[..8]} " +
                "(re-run lprobe_oracle.py after changing the material)");
            rig.Check(cases >= 64 && failed == 0 && maxError <= Tolerance && result.GetProperty("neutral").GetBoolean(),
                System.FormattableString.Invariant(
                    $"{family.Name}: the material matches the retail program pair in {cases} fixed-input cases (max stored-value error {maxError:G4}, tolerance {Tolerance:G4}; {failed} failed; {(family.Name == "cornea" ? "zero BaseColor, alpha = Opacity" : "DefaultLit neutral outputs")})"));
        }
    }
}
