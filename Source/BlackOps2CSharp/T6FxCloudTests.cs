using System.Numerics;
using System.Text.Json;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-cloud-client")]
    static void ClientCloudPackets(T6HudRig rig)
    {
        var graph = T6FxGraph.Capture(rig.Game.Database.Memory,
            rig.Game.Database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        var densities = T6FxCloud.CaptureDensity(rig.Game.Database.Memory, graph);
        var authored = graph.Effects.Values.SelectMany(effect => effect.Elements.Where(e => e.Type == 6)
            .Select(element => (Effect: effect, Element: element))).FirstOrDefault();
        if (authored.Element is null) throw new InvalidDataException("Mounted Raid has no authored cloud definition.");
        foreach (var entry in densities)
            Console.WriteLine($"CLOUD_DENSITY {graph[entry.Key.Header].Name} element={entry.Key.Index} base={entry.Value.Base} amplitude={entry.Value.Amplitude}");
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string path = Path.Combine(directory, "Tests", "LaneHOracle", "Data", "fx_cloud_client.json");
            if (File.Exists(path)) { fixture = path; break; }
        }
        using var document = JsonDocument.Parse(File.ReadAllText(fixture ??
            throw new FileNotFoundException("Run fx_cloud_client_oracle.py.")));
        T6FxCloud.Packet? sample = null;
        int transaction = 0;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            int seed = row.GetProperty("seed").GetInt32(), elapsed = row.GetProperty("elapsed").GetInt32();
            uint flags = row.GetProperty("flags").GetUInt32();
            var definition = authored.Element with { Flags = flags, AssetVisuals = [0x123450],
                SpawnAngles = [new(.1f, .4f), new(-.2f, .5f), new(.3f, -.6f)],
                AngularVelocity = [new(.001f, .0004f), new(-.002f, .0005f), new(.003f, -.0006f)] };
            var frame = new T6FxRuntime.ElementFrame(1, authored.Effect.Header, definition.Index, 0, 0,
                1000, seed, Frame.Identity, Frame.Identity, Frame.Identity, new(11, 17, 23));
            var visual = new VisualResult(new(2, 3), 0x80604020, 0, row.GetProperty("scale").GetSingle(), 0, 0);
            var packet = T6FxCloud.Evaluate(definition,
                new(row.GetProperty("base").GetInt32(), row.GetProperty("amplitude").GetInt32()),
                frame, elapsed, row.GetProperty("rest").GetInt32(), visual, 0x80604020, new(.6f, 0, .8f));
            sample = packet;
            uint B(float f) => BitConverter.SingleToUInt32Bits(f);
            var q = packet.Pose.Rotation; var o = packet.Pose.Origin; var v = packet.VelocityDirection;
            uint[] actual = [B(q.X), B(q.Y), B(q.Z), B(q.W), B(o.X), B(o.Y), B(o.Z), B(packet.Scale),
                B(v.X), B(v.Y), B(v.Z), packet.BaseColor, B(packet.Radius.X), B(packet.Radius.Y),
                (uint)packet.Population.Count | (uint)packet.Population.Offset << 16, packet.Population.Gaussian ? 1u : 0u];
            uint[] expected = row.GetProperty("packet").EnumerateArray().Select(v => v.GetUInt32()).ToArray();
            for (int lane = 0; lane < actual.Length; ++lane)
                rig.Check(actual[lane] == expected[lane], $"unchanged0080dd40 cloud packet transaction={transaction} lane={lane}");
            ++transaction;
        }
        rig.Check(!T6FxCloud.Culled(0, Vector3.Zero, new(2, 3), 2, [], 0), "zero source planes does not cull cloud");
        rig.Check(T6FxCloud.Culled(0, new(-5, 0, 0), new(2, 3), 2, [new(1, 0, 0, 0)], 1), "cloud equality at negative radius boundary culls");
        rig.Check(!T6FxCloud.Culled(0, new(-4.99f, 0, 0), new(2, 3), 2, [new(1, 0, 0, 0)], 1), "cloud inside source radius survives");
        var owner = new T6FxCloudFrameOwner(); owner.BeginFrame();
        var a = owner.Reserve(200); var b = owner.Reserve(100); var c = owner.Reserve(1);
        rig.Check(a.First == 0 && a.Count == 200 && b.First == 200 && b.Count == 56 && c.Count == 0 && owner.Count == 256,
            "source frontend 256 cloud budget admits partial final request");
        for (int i = 0; i < a.Count; ++i) owner.Write(a, i, sample!);
        for (int i = 0; i < b.Count; ++i) owner.Write(b, i, sample!);
        var sealedFrame = owner.Seal(); owner.BeginFrame();
        rig.Check(sealedFrame.Count == 256 && sealedFrame[0] == sample && owner.Count == 0,
            "sealed cloud packets remain immutable while new frontend frame begins");
        bool stale = false; try { owner.Write(a, 0, sample!); } catch (InvalidOperationException) { stale = true; }
        rig.Check(stale, "cloud reservation cannot write into a later frame");
        var unfilled = owner.Reserve(1);
        bool rejected = false; try { _ = owner.Seal(); } catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "cloud frame cannot publish uninitialized reserved resources");
        owner.Write(unfilled, 0, sample!); _ = owner.Seal();
    }
}
