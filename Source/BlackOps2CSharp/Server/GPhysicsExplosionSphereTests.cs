using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("physics-explosion-sphere")]
    static void OriginalPhysicsExplosionSphereTransactions(T6HudRig rig)
    {
        using var isolate = rig.Isolate(); var g = rig.Game;
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "physics_explosion_sphere_client.json");
            if (File.Exists(p)) { file = p; break; }
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("original physics explosion sphere transactions")));
        const uint Event = 0x41000000;
        g.mem.Space.Map(Event, 0x31c, "original physics explosion event boundary");
        try
        {
            foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
            {
                g.mem.Bytes(Event, 0x31c).Fill(0xa5);
                int allocated = 0;
                g.PhysicsExplosionEventTestBoundary = (origin, ev) =>
                {
                    ++allocated;
                    rig.Check(ev == 0x58 && origin.AsSpan().SequenceEqual(new float[] { 1.25f, -2.5f, 3.75f }),
                        "source event identity and exact origin");
                    return Event;
                };
                int bad = row.GetProperty("bad").GetInt32();
                var parameters = row.GetProperty("parameters").EnumerateArray().ToArray();
                object[] args = new object[parameters.Length];
                for (int i = 0; i < args.Length; ++i)
                {
                    args[i] = i == bad ? T6HudRig.Undefined.Value : i == 0
                        ? new T6HudRig.VectorArg(1.25f, -2.5f, 3.75f) : i == 1
                            ? (object)parameters[i].GetInt32() : BitConverter.UInt32BitsToSingle(parameters[i].GetUInt32());
                }
                var result = rig.CallFn(0x008514b0, args);
                string? expectedError = row.GetProperty("error").GetString();
                rig.Check(result.ToString().StartsWith("error:", StringComparison.Ordinal) == (expectedError != null),
                    "source physics explosion VM error branch");
                if (expectedError is "Radius is negative" or "Inner radius is outside the outer radius")
                    rig.Check(result.ToString().Contains(expectedError, StringComparison.Ordinal), "source authored error text");
                rig.Check(g.mem.Bytes(Event, 0x31c).SequenceEqual(Convert.FromBase64String(row.GetProperty("event").GetString()!)),
                    "complete original event image including partial mutation before argument errors");
                int expectedAllocations = row.GetProperty("records").EnumerateArray().Count(x => x[0].GetString() == "event");
                rig.Check(allocated == expectedAllocations, "original allocation count and order");
            }
        }
        finally { g.PhysicsExplosionEventTestBoundary = null; g.mem.Space.Unmap(Event); }
    }
}
