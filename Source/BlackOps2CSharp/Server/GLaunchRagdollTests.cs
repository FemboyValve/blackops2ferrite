using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("launch-ragdoll")]
    static void OriginalLaunchRagdollTransactions(T6HudRig rig)
    {
        using var isolate = rig.Isolate(); var g = rig.Game;
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "launch_ragdoll_client.json");
            if (File.Exists(p)) { file = p; break; }
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("original launchragdoll transactions")));
        uint ent = T6GameMemory.Ent(18);
        const uint Event = 0x41000000;
        g.mem.Space.Map(Event, 0x31c, "original launchragdoll event boundary");
        byte[] savedEntity = g.mem.Bytes(ent, 0x31c).ToArray();
        ushort[] names = g.hitLocConstNames_.ToArray();
        try
        {
            // Match authentic script strings already owned by the loaded game,
            // independent of the original fixture's synthetic numeric IDs.
            for (int i = 0; i < HitLocCount; ++i)
                g.hitLocConstNames_[i] = (ushort)g.sl.SL_GetString_(Z(HitLocNames[i]), 1);
            foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
            {
                byte[] expectedEntity = Convert.FromBase64String(row.GetProperty("entity").GetString()!);
                expectedEntity.CopyTo(g.mem.Bytes(ent, 0x31c));
                g.mem.Bytes(Event, 0x31c).Fill(0xa5);
                int count = 0;
                g.LaunchRagdollEventTestBoundary = (force, ev) =>
                {
                    ++count;
                    rig.Check(ev == 0x5c && force.AsSpan().SequenceEqual(new float[] { 1.25f, -2.5f, 3.75f }),
                        "original event identity and exact force vector");
                    return Event;
                };
                object vector = row.GetProperty("vectorError").GetBoolean() ? 7 : new T6HudRig.VectorArg(1.25f, -2.5f, 3.75f);
                // Original Scr_CastString accepts integer/float/vector coercion;
                // undefined exercises its authenticated rejected-type branch.
                object[] args = row.GetProperty("location").ValueKind == JsonValueKind.Null
                    ? [vector] : [vector, row.GetProperty("stringError").GetBoolean() ? T6HudRig.Undefined.Value :
                        row.GetProperty("location").GetInt32() < HitLocCount
                            ? HitLocNames[row.GetProperty("location").GetInt32()].ToUpperInvariant() : "not_a_hit_location"];
                var result = rig.CallMethod(0x00473bb0, new(18, row.GetProperty("entityClass").GetUInt32()), args);
                bool expectedError = row.GetProperty("error").ValueKind != JsonValueKind.Null;
                rig.Check(result.ToString().StartsWith("error:", StringComparison.Ordinal) == expectedError,
                    "original launchragdoll VM error branch");
                rig.Check(g.mem.Bytes(ent, 0x31c).SequenceEqual(expectedEntity), "entire ragdoll entity remains source-exact");
                rig.Check(g.mem.Bytes(Event, 0x31c).SequenceEqual(Convert.FromBase64String(row.GetProperty("event").GetString()!)),
                    "entire event image including partial mutation before second-argument error");
                int expectedEvents = row.GetProperty("records").EnumerateArray().Count(r => r.ValueKind == JsonValueKind.Array);
                rig.Check(count == expectedEvents, "source event allocation count");
            }
        }
        finally
        {
            g.LaunchRagdollEventTestBoundary = null;
            for (int i = 0; i < HitLocCount; ++i)
            {
                g.sl.SL_RemoveRefToString(g.hitLocConstNames_[i]);
                g.hitLocConstNames_[i] = names[i];
            }
            savedEntity.CopyTo(g.mem.Bytes(ent, savedEntity.Length));
            g.mem.Space.Unmap(Event);
        }
    }
}
