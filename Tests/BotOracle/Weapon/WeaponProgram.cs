using System.Text.Json;
using T6.Game;

// Replays Weapon/replay.json (weapon_oracle.py: the retail G_SelectWeapon 0067d510, Player_SwitchToWeapon 00822410 and the
// setspawnweapon tail 00822eb3 of t6mp.exe under Unicorn) against the production T6BotWeaponSelection transactions: the
// ordered stateful steps (SV_IsBot test, server command, BG_PlayerHasWeapon, ps.weapon clear, record store, Scr_AddInt) must
// be identical.
using var replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "replay.json")));
int checks = 0, index = 0;
var perRoutine = new SortedDictionary<string, int>();
foreach (var c in replay.RootElement.GetProperty("cases").EnumerateArray())
{
    ++index;
    string routine = c.GetProperty("routine").GetString()!;
    int slot = c.GetProperty("slot").GetInt32();
    uint weapon = c.GetProperty("weapon").GetUInt32();
    var calls = new Model(slot, [.. c.GetProperty("bots").EnumerateArray().Select(b => b.GetInt32())],
        c.TryGetProperty("has", out var has) && has.GetBoolean());
    switch (routine)
    {
        case "select": T6BotWeaponSelection.SelectWeapon(calls, slot, weapon); break;
        case "switch": T6BotWeaponSelection.SwitchToWeapon(calls, slot, c.GetProperty("immediate").GetBoolean(), weapon); break;
        case "spawntail": T6BotWeaponSelection.SetSpawnWeaponTail(calls, slot, weapon); break;
        default: throw new Exception($"{index} unknown routine {routine}");
    }
    string[] expected = [.. c.GetProperty("trace").EnumerateArray().Select(e => e.GetString()!)];
    ++checks;
    if (!calls.Trace.SequenceEqual(expected))
        throw new Exception($"{index} {routine} slot {slot}\n  retail: {string.Join(" ", expected)}\n  port:   {string.Join(" ", calls.Trace)}");
    perRoutine[routine] = perRoutine.GetValueOrDefault(routine) + 1;
}
Console.WriteLine($"PASS {checks} retail weapon-select transactions ({string.Join(", ", perRoutine.Select(p => $"{p.Key} {p.Value}"))}; {replay.RootElement.GetProperty("retailSha256").GetString()})");

/// <summary>The case's model of the retail callees (the same answers weapon_oracle.py gave the retail routine).</summary>
sealed class Model(int slot, HashSet<int> bots, bool has) : IBotWeaponCalls
{
    public readonly List<string> Trace = [];
    public bool IsBot(int clientNum) { Trace.Add($"isbot|{clientNum}"); return bots.Contains(clientNum); }
    public void SendSelectCommand(int clientNum, uint weapon) => Trace.Add($"send|{clientNum}|{weapon}");
    public void StoreBotWeapon(int clientNum, uint weapon) => Trace.Add($"store|{clientNum}|{weapon}");
    public bool HasWeapon(uint weapon) { Trace.Add($"has|{weapon}"); return has; }
    public void ClearPlayerWeapon() => Trace.Add($"clearps|{slot}");
    public int PlayerClientNum => slot;
    public void ReturnInt(int value) => Trace.Add($"ret|{value}");
}
