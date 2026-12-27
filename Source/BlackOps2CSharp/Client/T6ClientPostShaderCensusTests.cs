using System.Security.Cryptography;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;

namespace T6.Game;

// Evidence tool for the post-effect port (Docs/T6ClientPostEffects.md): the loaded zones' post-process materials with
// every technique's vs_4_0 / ps_4_0 programs and pass arguments. T6_POST_SHADER_DUMP names the directory to write
// (<material>.<technique>.<pass>.{vs,ps}.dxbc and <material>.json); without it the suite only lists what is loaded.
internal static class T6ClientPostShaderCensusTests
{
    // The materials R_ registers for RB_BloomLDR / RB_CreateVisionLut / RB_AdditionalPostFX (t6mp string table), plus the
    // name fragments of the script filter materials.
    static readonly string[] Names =
    [
        "bloom_apply", "bloom_apply_hq", "bloom_apply_thermal", "bloom_blur_x", "bloom_blur_y", "bloom_combine_hilo",
        "bloom_downsample", "bloom_downsample_hq", "bloom_downsample_convolution", "bloom_downsample_convolution_hq",
        "create_lut2dv", "resample_final", "fxaa", "revive", "postfx_color", "postfx",
    ];
    static readonly string[] Fragments = ["lut", "filter", "generic", "sonar", "infrared", "revive",
        // G-B14a: the Zombies passes of RB_AdditionalPostFX 008d3a80 (zombieDarkness, flame, electrified, transported,
        // poison, revive, generic filter, blur, save-screen).
        "darkness", "flame", "electrif", "transport", "poison", "blur", "save_screen", "savescreen", "bloom"];
    // G-B14a: the materials the Town look port needs, each reported with its pixel program SHA-256 or "not in zone".
    static readonly (string Pass, string Fragment)[] Required =
    [
        ("fxaa", "fxaa"), ("zombieDarkness", "darkness"), ("flame", "flame"), ("electrified", "electrif"),
        ("transported", "transport"), ("poison", "poison"), ("revive", "revive"), ("generic_filter", "generic_filter"),
        ("blur", "blur"), ("save_screen", "save_screen"), ("bloom_apply", "bloom_apply"), ("create_lut2dv", "create_lut2dv"),
    ];

    [HudSuite("post-shader-census")]
    static void Census(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var assets = rig.ClientEngine.Assets ?? throw new InvalidOperationException("The rig has no UI asset owner.");
        // G-B14a: on a zm_ map the rig's Multiplayer database does not carry the Zombies gamemode group's zones, so read the
        // map as t6zm's Com_LoadLevelFastFiles batch does (resident zones, then the map with group zsurvival), in a
        // database of its own (the compass-hud-menu suite's pattern); the rig's engine and database stay untouched.
        LoadedZone rigZone = database.LevelZone!;
        string map = Path.GetFileNameWithoutExtension(((XAssetEntry[])[.. rigZone.OfType(XAssetType.ClipMapPvs), .. rigZone.OfType(XAssetType.ClipMap)])[0].Name);
        XAssetDatabase? zombiesDatabase = null;
        if (map.StartsWith("zm_", StringComparison.Ordinal))
        {
            zombiesDatabase = new XAssetDatabase(database.InstallRoot, database.Language, T6ModeProfile.Zombies);
            zombiesDatabase.ConfigureClientSoundAssetRegistration(false);
            zombiesDatabase.LoadMpResidentZones();
            zombiesDatabase.LoadZombiesLevelFastFiles(map, "zsurvival");
            database = zombiesDatabase;
            assets = new T6UiAssets(zombiesDatabase);
        }
        Console.WriteLine($"post census: map {map}, {(zombiesDatabase is null ? "multiplayer rig database" : "Zombies database, group zsurvival")}");
        var seen = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? directory = Environment.GetEnvironmentVariable("T6_POST_SHADER_DUMP");
        if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);
        int found = 0;
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            string name = entry.Name.TrimStart(',');
            if (!Names.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                !Fragments.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase))) continue;
            if (database.IsDefault(XAssetType.Material, entry.Name)) continue;
            T6UiMaterial material = assets.MaterialAt(entry.Header);
            var techniques = new List<object>();
            for (int type = 0; type < 36; ++type)
            {
                if (!material.HasTechnique(type) || material.Technique(type) is not { } technique) continue;
                var passes = new List<object>();
                foreach (var pass in technique.Passes)
                {
                    byte[]? vs = material.VertexShaderProgram(type, pass.Index), ps = material.PixelShaderProgram(type, pass.Index);
                    string stem = $"{Safe(name)}.{type}.{pass.Index}";
                    if (directory is { Length: > 0 })
                    {
                        if (vs != null) File.WriteAllBytes(Path.Combine(directory, stem + ".vs.dxbc"), vs);
                        if (ps != null) File.WriteAllBytes(Path.Combine(directory, stem + ".ps.dxbc"), ps);
                    }
                    passes.Add(new { pass.Index, pass.VertexShader, pass.PixelShader, pass.LoadBits0, pass.LoadBits1,
                        VertexSha256 = vs == null ? null : Convert.ToHexString(SHA256.HashData(vs)),
                        PixelSha256 = ps == null ? null : Convert.ToHexString(SHA256.HashData(ps)),
                        Arguments = material.RawArguments(type, pass.Index)?.Select(a => new {
                            Type = a.Type.ToString(), a.Location, a.Size, a.Buffer, a.Value, a.Literal }) });
                }
                techniques.Add(new { Type = type, technique.Name, technique.Flags, Passes = passes });
            }
            if (directory is { Length: > 0 })
                File.WriteAllText(Path.Combine(directory, Safe(name) + ".json"), JsonSerializer.Serialize(new {
                    material.Name, material.TechniqueSetName, material.Textures, material.Constants, Techniques = techniques,
                }, new JsonSerializerOptions { WriteIndented = true }));
            var programList = new List<string>();
            for (int type = 0; type < 36; ++type)
            {
                if (!material.HasTechnique(type) || material.Technique(type) is not { } shaded) continue;
                foreach (var shadedPass in shaded.Passes)
                    if (material.PixelShaderProgram(type, shadedPass.Index) is { } program)
                        programList.Add($"t{type}.{shadedPass.Index}:{Convert.ToHexString(SHA256.HashData(program))}");
            }
            string programs = string.Join(" ", programList);
            Console.WriteLine($"post material {name}: zone {entry.DefiningZone ?? "?"}, techset {material.TechniqueSetName}, {techniques.Count} techniques, {material.Textures.Count} textures, ps {programs}");
            foreach (var (pass, fragment) in Required)
                if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                {
                    if (!seen.TryGetValue(pass, out var list)) seen[pass] = list = [];
                    list.Add($"{name} [zone {entry.DefiningZone ?? "?"}] ps {programs}");
                }
            ++found;
        }
        foreach (var (pass, _) in Required)
            Console.WriteLine(seen.TryGetValue(pass, out var hits)
                ? $"post census required {pass}: {string.Join(" | ", hits)}"
                : $"post census required {pass}: not in zone");
        zombiesDatabase?.Dispose();
        rig.Check(found > 0, "the loaded zones hold post-process materials");
    }

    static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
}
