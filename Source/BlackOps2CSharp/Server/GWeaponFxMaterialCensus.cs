using System.Text.Json;
using T6.Content.Ui;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("weapon-fx-material-census")]
    static void DumpWeaponFxMaterialCensus(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        var roots = new List<uint>();
        foreach (string name in new[] { "frag_grenade_mp", "mk48_mp", "mp7_mp", "hamr_mp" })
        {
            var definition = game.WeaponDefs.Def(game.G_GetWeaponForFullName(name));
            roots.Add(definition.viewFlashEffect); roots.Add(definition.worldFlashEffect); roots.Add(definition.projTrailEffect);
        }
        var graph = T6FxGraph.Capture(game.Database.Memory, roots.ToArray());
        var materials = T6FxMaterials.Capture(new T6UiAssets(game.Database), graph);
        string? output = Environment.GetEnvironmentVariable("T6_FX_MATERIAL_CENSUS_OUTPUT");
        if (string.IsNullOrEmpty(output))
        {
            // A dump tool, not a check: without an output path there is nothing to write. An unfiltered all-suites run skips it.
            Console.WriteLine("weapon-fx-material-census: skipped (set T6_FX_MATERIAL_CENSUS_OUTPUT to the diagnostic JSON output path)");
            return;
        }
        string directory = Path.GetFullPath(output) + ".programs";
        Directory.CreateDirectory(directory);
        foreach (var program in materials.Captured.Values.SelectMany(material => material.Passes)
            .SelectMany(pass => new[] { pass.Vertex, pass.Pixel }).DistinctBy(program => program.Sha256))
            File.WriteAllBytes(Path.Combine(directory, program.Sha256 + ".dxbc"), program.Bytecode.ToArray());
        var description = materials.Captured.Values.Select(material => new
        {
            material.Name, material.TechniqueSet, material.GameFlags,
            material.TechniqueType, material.TechniqueName, material.TechniqueFlags,
            Passes = material.Passes.Select(pass => new
            {
                pass.LoadBits0, pass.LoadBits1,
                Vertex = new { pass.Vertex.Name, pass.Vertex.Sha256, Size = pass.Vertex.Bytecode.Length },
                Pixel = new { pass.Pixel.Name, pass.Pixel.Sha256, Size = pass.Pixel.Bytecode.Length },
                pass.Dynamic, pass.Stable
            })
        });
        File.WriteAllText(output, JsonSerializer.Serialize(description, new JsonSerializerOptions { WriteIndented = true }));
        rig.Check(materials.Captured.Count != 0, "actual authored FX emissive material census captured shader programs and bindings");
    }
}
