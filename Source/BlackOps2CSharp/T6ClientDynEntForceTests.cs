using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal static class T6ClientDynEntForceTests
{
    [HudSuite("client-dynent-forces")]
    static void SourceTransactions(T6HudRig rig)
    {
        string? path = null;
        for (string? directory = Directory.GetCurrentDirectory(); directory != null; directory = Path.GetDirectoryName(directory))
        {
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_dynent_force.json",
                "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_dynent_force.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { path = candidate; break; }
            }
            if (path != null) break;
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(path ??
            throw new FileNotFoundException("Missing unchanged client DynEnt force fixture.")));
        var preset = new T6DestructiblePhysicsCapture.Preset("source", 0, 1, 0, 0, 1.25f, 2.5f,
            0, 0, 0, 1, default, default, default);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            int index = 0;
            int[] randoms = row.GetProperty("randoms").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            int Rand() => randoms[index++];
            var captured = T6ClientDynEntForces.Capture(preset,
                new(Vector(row, "point"), Vector(row, "direction"), row.GetProperty("mod").GetInt32()),
                Vector(row, "center"), name => name == "dynEnt_bulletForce" ? 7.5f : 13.25f, Rand);
            string label = $"MOD{row.GetProperty("mod").GetInt32()} force transaction";
            rig.Check(Vector3.Distance(captured.Force, Vector(row, "force")) < .00002f, label + " accumulated force");
            rig.Check(Vector3.Distance(captured.WorldPoint, Vector(row, "worldPoint")) < .00002f, label + " source world point");
            rig.Check(Vector3.Distance(new Vector3(2, -3, 7) + captured.AngularVelocityDelta,
                Vector(row, "angularVelocity")) < .00002f, label + " angular velocity addition");
            rig.Check(index == randoms.Length, label + " actual CRT random consumption");
        }

        static Vector3 Vector(JsonElement row, string property)
        {
            var values = row.GetProperty(property).EnumerateArray().Select(x => x.GetSingle()).ToArray();
            return new(values[0], values[1], values[2]);
        }
    }
}
