using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("destructible-history-client")]
    static void ReplayOriginalClientDestructibleHistory(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string path = Path.Combine(directory, "Tests", "LaneHOracle", "Data", "destructible_history_client.json");
            if (File.Exists(path)) { fixture = path; break; }
        }
        using var original = JsonDocument.Parse(File.ReadAllText(fixture ??
            throw new FileNotFoundException("Run destructible_history_client_oracle.py to capture unchanged client history transactions.")));
        foreach (var row in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            var history = row.GetProperty("history").EnumerateArray().Select(Read).ToArray();
            bool hit = row.GetProperty("hit").GetBoolean();
            T6DestructibleHistory.Store(history, Read(row.GetProperty("incoming")), row.GetProperty("vehicle").GetBoolean(), ref hit);
            var expected = row.GetProperty("output").EnumerateArray().Select(Read).ToArray();
            string name = row.GetProperty("name").GetString()!;
            for (int slot = 0; slot < 5; ++slot)
                rig.Check(history[slot] == expected[slot], $"{name}: original history slot {slot}");
            rig.Check(hit == row.GetProperty("output_hit").GetBoolean(), $"{name}: original hit flag ownership");
        }
        static T6DestructibleRewind.State Read(JsonElement item)
        {
            var words = item.EnumerateArray().ToArray();
            return new(words[0].GetUInt32(), words[1].GetUInt32(), words[2].GetUInt32(), words[3].GetInt32());
        }
    }
}
