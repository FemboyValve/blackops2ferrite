using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("destructible-rewind-client")]
    static void ReplayOriginalClientDestructibleRewind(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = Directory.GetCurrentDirectory(); directory != null; directory = Path.GetDirectoryName(directory))
        {
            string path = Path.Combine(directory, "Tests", "LaneHOracle", "Data", "destructible_rewind_client.json");
            if (File.Exists(path)) { fixture = path; break; }
        }
        using var original = JsonDocument.Parse(File.ReadAllText(fixture ??
            throw new FileNotFoundException("Run destructible_rewind_client_oracle.py to capture unchanged client rewind transactions.")));
        foreach (var row in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = row.GetProperty("name").GetString()!;
            var history = new T6DestructibleRewind.State[5];
            int slot = 0;
            foreach (var state in row.GetProperty("history").EnumerateArray())
            {
                var words = state.GetProperty("words").EnumerateArray().Select(word => word.GetUInt32()).ToArray();
                history[slot++] = new(words[0], words[1], words[2], state.GetProperty("time").GetInt32());
            }
            bool selected = T6DestructibleRewind.Select(history, row.GetProperty("time").GetInt32(), out var chosen);
            rig.Check(selected == row.GetProperty("updateDObj").GetBoolean(), $"{name}: original DObj publication admission");
            var health = row.GetProperty("health").EnumerateArray().Select(value => value.GetInt32()).ToArray();
            var fractions = row.GetProperty("breakFractions").EnumerateArray().Select(value => value.GetSingle()).ToArray();
            var expected = row.GetProperty("output").EnumerateArray().Select(value => value.GetInt16()).ToArray();
            bool burned = row.GetProperty("burned").GetBoolean();
            for (int piece = 0; piece < health.Length; ++piece)
            {
                short actual = !selected ? (short)1234 : burned ? (short)-1 :
                    T6DestructibleRewind.Health(health[piece], chosen.Stage(piece), fractions);
                rig.Check(actual == expected[piece], $"{name}: original piece {piece} health");
            }
        }
    }
}
