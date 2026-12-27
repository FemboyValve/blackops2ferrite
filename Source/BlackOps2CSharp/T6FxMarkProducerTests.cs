using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-mark-producer-client")]
    static void ReplayClientMarkProducer(T6HudRig rig)
    {
        string? fixture = null;
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", "fx_mark_producer_client.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        using var oracle = JsonDocument.Parse(File.ReadAllText(fixture ?? throw new FileNotFoundException("Run fx_mark_producer_client_oracle.py.")));
        var graph = T6FxGraph.Capture(rig.Game.Database.Memory,
            rig.Game.Database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        var template = graph.Effects.Values.SelectMany(e => e.Elements).First(e => e.Type == 11);
        foreach (var row in oracle.RootElement.GetProperty("cases").EnumerateArray())
        {
            var expected = row.GetProperty("expected");
            var baseValue = VisualValue(row.GetProperty("base")); var alternate = VisualValue(row.GetProperty("alternate"));
            var life = row.GetProperty("life").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            var rotation = row.GetProperty("initialRotation").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var source = template with
            {
                VisualIntervals = 1, Visuals = [new(baseValue, alternate), new(baseValue, alternate)],
                AssetVisuals = [0x1000, 0x1001, 0x1002, 0x1003, 0x1004, 0x1005],
                Life = new(life[0], life[1]), AlphaFadeTime = row.GetProperty("alphaFade").GetUInt16(),
                InitialRotation = new(rotation[0], rotation[1])
            };
            var request = T6FxMarkProducer.Evaluate(source, new(new(7, 8, 9), Quaternion.Identity),
                row.GetProperty("seed").GetInt32(), expected.GetProperty("entity").GetInt32(), expected.GetProperty("viewmodel").GetBoolean());
            rig.Check(request.WorldMaterial == expected.GetProperty("world").GetUInt32() && request.ModelMaterial == expected.GetProperty("model").GetUInt32(),
                "unchanged mark producer selects original two material lanes");
            rig.Check(BitConverter.SingleToUInt32Bits(request.Radius) == expected.GetProperty("radiusBits").GetUInt32(), "original initial mark radius bits");
            rig.Check(BitConverter.SingleToUInt32Bits(request.Rotation) == expected.GetProperty("rotationBits").GetUInt32(), "original initial mark rotation bits");
            rig.Check(request.Color == expected.GetProperty("color").GetUInt32(), "original SIMD mark color packing");
            var fade = expected.GetProperty("fade").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            rig.Check(request.Fade == new T6FxMarkPool.Fade(fade[0], fade[1]), "original randomized lifespan and fade-start threshold");
            rig.Check(request.Frame.Origin == new Vector3(7, 8, 9) && request.Entity == expected.GetProperty("entity").GetInt32()
                && request.Viewmodel == expected.GetProperty("viewmodel").GetBoolean(), "original mark receiver identity and frame preserved");
        }
        rig.Check(T6FxMarkProducer.WithinRange(false, Vector3.Zero, null, Vector3.One), "invalid source camera admits impact marks before camera initialization");
        rig.Check(!T6FxMarkProducer.WithinRange(true, Vector3.Zero, null, Vector3.Zero), "valid camera with absent range rejects marks");
        rig.Check(!T6FxMarkProducer.WithinRange(true, Vector3.Zero, 10, new(10, 0, 0))
            && T6FxMarkProducer.WithinRange(true, Vector3.Zero, 10, new(9, 0, 0)), "source impact range has a strict distance boundary");
        rig.Check(!T6FxMarkProducer.BloodAllowed(0x80000000, true, false)
            && !T6FxMarkProducer.BloodAllowed(0x80000000, false, true)
            && T6FxMarkProducer.BloodAllowed(0x80000000, true, true), "blood marks require both authored mature and blood gates");
        static Visual VisualValue(JsonElement value)
        { var f = value.EnumerateArray().ToArray(); return new(f[0].GetUInt32(), f[1].GetSingle(), f[2].GetSingle(), new(f[3].GetSingle(), f[4].GetSingle()), f[5].GetSingle()); }
    }
}
