using System.Text.Json;
using T6.Game;

using var replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "replay.json")));
int checks = 0;
void Check(bool ok, string detail) { ++checks; if (!ok) throw new Exception(detail); }
float[] Vector(JsonElement e) => e.EnumerateArray().Select(v => v.GetSingle()).ToArray();
int[] Integers(JsonElement e) => e.EnumerateArray().Select(v => v.GetInt32()).ToArray();
int index = 0;
foreach (var c in replay.RootElement.GetProperty("cases").EnumerateArray())
{
    ++index;
    byte[] record = Convert.FromHexString(c.GetProperty("before").GetString()!);
    var events = new List<ushort>();
    ushort notify = c.GetProperty("notify").GetUInt16();
    bool added = T6BotGoals.Add(record, Vector(c.GetProperty("position")), c.GetProperty("node").GetUInt32(),
        c.GetProperty("radius").GetSingle(), c.GetProperty("priority").GetInt32(), notify,
        c.GetProperty("time").GetInt32(), n => events.Add(n));
    Check(added == c.GetProperty("added").GetBoolean(), $"{index} add result");
    Check(Convert.ToHexString(record).Equals(c.GetProperty("afterAdd").GetString(), StringComparison.OrdinalIgnoreCase), $"{index} add bytes");
    Check(events.Select(n => (int)n).SequenceEqual(Integers(c.GetProperty("addEvents"))), $"{index} add failure notifications");
    Check(T6BotGoals.Current(record) == c.GetProperty("current").GetInt32(), $"{index} priority/time arbitration");
    int goal = T6BotGoals.Find(record, notify);
    Check((goal >= 0) == c.GetProperty("found").GetBoolean(), $"{index} getgoal");
    Check((goal >= 0) == c.GetProperty("has").GetBoolean(), $"{index} hasgoal");
    if (goal >= 0)
        Check(Enumerable.Range(0, 3).Select(a => T6BotGoals.F(record, goal + a * 4)).SequenceEqual(Vector(c.GetProperty("goal"))), $"{index} goal vector");
    Check(T6BotGoals.At(record, notify, Vector(c.GetProperty("origin"))) == c.GetProperty("at").GetBoolean(), $"{index} atgoal strict boundary");
    events.Clear();
    int clears = 0;
    T6BotGoals.Cancel(record, notify, () => ++clears, n => events.Add(n));
    Check(Convert.ToHexString(record).Equals(c.GetProperty("afterCancel").GetString(), StringComparison.OrdinalIgnoreCase), $"{index} cancel bytes");
    Check(events.Select(n => (int)n).SequenceEqual(Integers(c.GetProperty("cancelEvents"))), $"{index} cancel failure notifications");
    Check(clears == c.GetProperty("clears").GetInt32(), $"{index} current goal path release");
}
Console.WriteLine($"PASS {checks} checks over {index} retail goal transactions ({replay.RootElement.GetProperty("retailSha256").GetString()})");
