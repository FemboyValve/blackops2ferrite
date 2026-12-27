using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-rotated-sprite-client")]
    static void ClientRotatedSprite(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string path = Path.Combine(directory, "Tests", "LaneHOracle", "Data", "fx_rotated_sprite_client.json");
            if (File.Exists(path)) { fixture = path; break; }
        }
        using var document = JsonDocument.Parse(File.ReadAllText(fixture ??
            throw new FileNotFoundException("Run fx_rotated_sprite_client_oracle.py.")));
        int transaction = 0;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            float[] angle = row.GetProperty("angles").EnumerateArray().Select(v => v.GetSingle()).ToArray();
            float[] basis = row.GetProperty("basis").EnumerateArray().Select(v => v.GetSingle()).ToArray();
            uint[] expected = row.GetProperty("expected").EnumerateArray().Select(v => v.GetUInt32()).ToArray();
            var orientation = new Orientation(new(11, 17, 23), new(basis[0], basis[1], basis[2]),
                new(basis[3], basis[4], basis[5]), new(basis[6], basis[7], basis[8]));
            var result = T6FxRotatedSprite.Axes(new(angle[0], angle[1], angle[2]), orientation);
            float[] actual = [result.Forward.X, result.Forward.Y, result.Forward.Z,
                result.Right.X, result.Right.Y, result.Right.Z, result.Up.X, result.Up.Y, result.Up.Z];
            for (int lane = 0; lane < actual.Length; ++lane)
                rig.Check(BitConverter.SingleToUInt32Bits(actual[lane]) == expected[lane],
                    $"unchanged00643c60 rotated sprite transaction={transaction} lane={lane}");
            rig.Check(result.Origin == orientation.Origin, "rotated sprite retains particle origin");
            ++transaction;
        }
        var asset = rig.Game.Database.Find(XAssetType.Fx, "maps/mp_maps/fx_mp_light_dust_motes_md")
            ?? throw new InvalidDataException("Raid dust-mote definition is absent from mounted assets.");
        var graph = T6FxGraph.Capture(rig.Game.Database.Memory, asset.Header);
        var effect = graph[asset.Header];
        foreach (var element in effect.Elements)
            Console.WriteLine($"DUST_MOTE_FX index={element.Index} type={element.Type} flags={element.Flags:x8} " +
                $"life={element.Life} spawn={element.Spawn} fadeIn={element.FadeIn} fadeOut={element.FadeOut} " +
                $"emitted={element.Emitted:x8} impact={element.OnImpact:x8} death={element.OnDeath:x8} " +
                $"angles={string.Join(';', element.SpawnAngles)} materials={string.Join(';', element.AssetVisuals.Select(h => $"{h:x8}"))}");
        rig.Check(effect.Elements.Length > 0, "mounted Raid dust definition has authored elements");
    }
}
