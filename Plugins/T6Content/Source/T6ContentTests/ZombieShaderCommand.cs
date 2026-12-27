using System.Security.Cryptography;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using T6.Content.FerriteUi;

// Read-only mounted-program evidence plus the port's authenticated material binding.
internal static class ZombieShaderCommand
{
    public static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3)
        {
            Console.Error.WriteLine("usage: zombie-shaders <install> <dump-dir> [--check]");
            return 2;
        }
        bool check = args.Length == 3 && args[2] == "--check";
        if (args.Length == 3 && !check) throw new ArgumentException("unknown option " + args[2]);
        string language = TestInstall.Language(args[0]);
        using var database = new XAssetDatabase(args[0], language, T6ModeProfile.Zombies);
        database.LoadStartupZones();
        database.LoadFrontEnd();
        var assets = new T6UiAssets(database);
        Directory.CreateDirectory(args[1]);
        int count = 0, failures = 0;
        bool globeFound = false;
        foreach (var entry in database.AssetsOfType(XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (!new[] { "globe", "moon", "rock" }.Any(fragment => entry.Name.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
                continue;
            var material = assets.MaterialAt(entry.Header);
            var technique = material.Technique(T6UiMaterial.TechniqueUnlit);
            if (technique is null || technique.Passes.Count == 0) continue;
            globeFound |= material.Name == "ui_globe_zm";
            var pass = technique.Passes[0];
            byte[] vs = material.VertexShaderProgram(T6UiMaterial.TechniqueUnlit, 0)
                ?? throw new InvalidDataException("missing vertex program");
            byte[] ps = material.PixelShaderProgram(T6UiMaterial.TechniqueUnlit, 0)
                ?? throw new InvalidDataException("missing pixel program");
            string stem = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(material.Name)))[..16];
            File.WriteAllBytes(Path.Combine(args[1], pass.VertexShader + ".vs.dxbc"), vs);
            File.WriteAllBytes(Path.Combine(args[1], pass.PixelShader + ".ps.dxbc"), ps);
            var state = LuiMaterialState.Resolve(assets, entry.Header);
            File.WriteAllText(Path.Combine(args[1], stem + ".json"), JsonSerializer.Serialize(new
            {
                material.Name, material.TechniqueSetName, pass.VertexShader, pass.PixelShader,
                pass.LoadBits0, pass.LoadBits1,
                VertexChecksum = Convert.ToHexString(vs.AsSpan(4, 16)).ToLowerInvariant(),
                PixelChecksum = Convert.ToHexString(ps.AsSpan(4, 16)).ToLowerInvariant(),
                Textures = material.Textures, Constants = material.Constants,
                Arguments = pass.DynamicArguments.Concat(pass.StableArguments).Select(a => new
                {
                    Type = a.Type.ToString(), a.Location, a.Size, a.Buffer, a.Value, a.Literal,
                    a.Constant, a.Texture
                }),
                BindingProblem = state.Problem,
                ShaderKind = state.Shader.ToString()
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(state.Describe() + ": " + (state.Problem ?? "authenticated"));
            if (check && state.Problem is not null) ++failures;
            ++count;
        }
        if (!globeFound)
        {
            Console.Error.WriteLine("zombie-shaders: required ui_globe_zm material is missing");
            ++failures;
        }
        Console.WriteLine($"zombie-shaders: {count} mounted material programs dumped; {failures} binding failures");
        return count > 0 && failures == 0 ? 0 : 1;
    }
}
