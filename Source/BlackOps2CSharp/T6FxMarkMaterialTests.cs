using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Authored loaded-map evidence for the actual lit mark path. This reports
    // required engine/frame bindings; it does not declare them implemented.
    [HudSuite("fx-mark-material-census")]
    static void ClientMarkMaterialCensus(T6HudRig rig)
    {
        var game = rig.Game; var assets = new T6UiAssets(game.Database);
        var graph = T6FxGraph.Capture(game.Database.Memory,
            game.Database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        var marks = graph.Effects.Values.SelectMany(effect => effect.Elements.Where(e => e.Type == 11)
            .Select(e => (Effect: effect, Element: e))).ToArray();
        foreach (var entry in marks)
            Console.WriteLine($"MARK_EFFECT {entry.Effect.Name} index={entry.Element.Index} flags={entry.Element.Flags:x8} visuals={entry.Element.AssetVisuals.Length / 2}");
        var headers = marks.SelectMany(e => e.Element.AssetVisuals).Where(h => h != 0).Distinct().ToArray();
        foreach (uint header in headers)
        {
            var material = assets.MaterialAt(header);
            Console.WriteLine($"MARK_MATERIAL {material.Name} sort={material.SortKey} camera={material.CameraRegion} gameFlags={material.GameFlags:x8}");
            // R_SetDefaultLitTechTypes row12 = 4,5,7,9,11,13,6,8,10,12,14.
            // The light/shadow receiver owns selection; emissive3 is unrelated.
            foreach (int technique in new[] { 4, 5, 7, 9, 11, 13, 6, 8, 10, 12, 14 })
            {
                var selected = material.Technique(technique); if (selected is null) continue;
                foreach (var pass in selected.Passes)
                {
                    Console.WriteLine($"MARK_PASS {material.Name} technique={technique} pass={pass.Index} state0={pass.LoadBits0:x8} state1={pass.LoadBits1:x8} vs={pass.VertexShader} ps={pass.PixelShader}");
                    foreach (var argument in pass.DynamicArguments.Concat(pass.StableArguments))
                        Console.WriteLine($"MARK_ARGUMENT {material.Name} technique={technique} pass={pass.Index} type={argument.Type} location={argument.Location} size={argument.Size} buffer={argument.Buffer} value={argument.Value:x8}");
                    foreach (var stage in new[] { "vertex", "pixel" })
                    {
                        byte[] program = (stage == "vertex" ? material.VertexShaderProgram(technique, pass.Index)
                            : material.PixelShaderProgram(technique, pass.Index)) ?? throw new InvalidDataException("Mark pass shader is absent.");
                        foreach (var buffer in T6FxViewConstants.Reflect(program))
                        foreach (var field in buffer.Used)
                            Console.WriteLine($"MARK_FIELD {material.Name} technique={technique} pass={pass.Index} stage={stage} register={buffer.Register} name={field.Name} offset={field.Offset} size={field.Size}");
                    }
                }
            }
            rig.Check(material.CameraRegion is 1 or 4, "captured authored mark material camera region matches original mark submission");
        }
        Console.WriteLine($"MARK_CENSUS effects={marks.Length} materials={headers.Length}");
    }
}
