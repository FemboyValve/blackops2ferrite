using System.Text.Json;
using T6.Game;

// Replays Class/replay.json (class_oracle.py: the retail bot class routines of t6mp.exe under Unicorn) against the
// production T6BotClassLoadout transactions: the ordered stateful calls and the final loadout must be identical.
using var replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "replay.json")));
int checks = 0, index = 0;
void Check(bool ok, string detail) { ++checks; if (!ok) throw new Exception(detail); }
string Canonical(JsonElement e) => string.Join('|', e.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetInt32().ToString()));
var perMethod = new SortedDictionary<string, int>();
foreach (var c in replay.RootElement.GetProperty("cases").EnumerateArray())
{
    ++index;
    string method = c.GetProperty("method").GetString()!;
    var model = new Model(c);
    try
    {
        switch (method)
        {
            case "additem": T6BotClassLoadout.AddItem(model); break;
            case "setweaponoption": T6BotClassLoadout.SetWeaponOption(model); break;
            case "addattachment": T6BotClassLoadout.AddAttachment(model); break;
            case "setdefaultclass": T6BotClassLoadout.SetDefaultClass(model); break;
            default: throw new Exception($"{index} unknown method {method}");
        }
    }
    catch (ScriptError)
    {
    }
    string[] expected = [.. c.GetProperty("events").EnumerateArray().Select(Canonical)];
    Check(model.Events.SequenceEqual(expected), $"{index} {method} calls\n  retail: {string.Join(" ", expected)}\n  port:   {string.Join(" ", model.Events)}");
    if (c.TryGetProperty("finalLoadout", out var finalLoadout))
    {
        var wanted = finalLoadout.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
        Check(wanted.Count == model.Loadout.Count && wanted.All(p => model.Loadout.TryGetValue(p.Key, out int v) && v == p.Value),
            $"{index} {method} final loadout");
    }
    perMethod[method] = perMethod.GetValueOrDefault(method) + 1;
}
Console.WriteLine($"PASS {checks} checks over {index} retail bot class transactions ({string.Join(", ", perMethod.Select(p => $"{p.Key} {p.Value}"))}; {replay.RootElement.GetProperty("retailSha256").GetString()})");

sealed class ScriptError : Exception;

/// <summary>The case's model of the retail callees (the same answers class_oracle.py gave the retail routine).</summary>
sealed class Model : IBotClassCalls<int>
{
    const int RootTag = 0x77000000;
    readonly JsonElement parameters_;
    readonly Dictionary<string, int> classNames_, items_, attachments_, attpos_, groups_, slots_;
    readonly Dictionary<string, bool> usable_;
    public readonly List<string> Events = [];
    public readonly Dictionary<string, int> Loadout;

    public Model(JsonElement c)
    {
        parameters_ = c.GetProperty("params");
        classNames_ = Ints(c, "classNames");
        items_ = Ints(c, "items");
        attachments_ = Ints(c, "attachments");
        attpos_ = Ints(c, "attpos");
        groups_ = Ints(c, "groups");
        slots_ = Ints(c, "slots");
        usable_ = Bools(c, "usable");
        Loadout = Ints(c, "loadout");
    }

    static Dictionary<string, int> Ints(JsonElement c, string name) =>
        c.TryGetProperty(name, out var e) ? e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32()) : [];

    static Dictionary<string, bool> Bools(JsonElement c, string name) =>
        c.TryGetProperty(name, out var e) ? e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetBoolean()) : [];

    void Log(params object[] parts) => Events.Add(string.Join('|', parts));

    void CheckRoot(int root, int cls)
    {
        if (root != (RootTag | (cls & 0xffffff)))
            throw new Exception($"root {root:x} handed back with class {cls}");
    }

    public int GetInt(int index) { Log("int", index); return parameters_.GetProperty(index.ToString()).GetInt32(); }
    public string GetString(int index) { Log("str", index); return parameters_.GetProperty(index.ToString()).GetString()!; }
    public int ClassIndexFromName(string name) => classNames_.GetValueOrDefault(name.ToLowerInvariant(), -1);
    public int ItemIndexFromName(string name) => items_.GetValueOrDefault(name.ToLowerInvariant(), -1);
    public int AttachmentIndex(string name) => attachments_.GetValueOrDefault(name.ToLowerInvariant(), 30);
    public int AttachmentPosition(int item, int attachment) => attpos_.GetValueOrDefault($"{item},{attachment}", -1);
    public int Root(int cls) { Log("root", cls); return RootTag | (cls & 0xffffff); }
    public void Error(string message) { Log("error", message); throw new ScriptError(); }
    public int ItemGroup(int item) => groups_.GetValueOrDefault(item.ToString(), -1);
    public int ItemLoadoutSlot(int item) => slots_.GetValueOrDefault(item.ToString(), -1);
    public bool ItemUsable(int item) => usable_.GetValueOrDefault(item.ToString(), false);
    public int GetLoadoutItem(int root, int cls, int slot) { CheckRoot(root, cls); Log("get", cls, slot); return Loadout.GetValueOrDefault(slot.ToString(), 0); }
    public void SetLoadoutItem(int root, int cls, int slot, int item) { CheckRoot(root, cls); Log("set", cls, slot, item); Loadout[slot.ToString()] = item; }
    public void EquipDefaultClass(int root, int cls, int defaultClass, bool resetKillstreaks) { CheckRoot(root, cls); Log("equip", cls, defaultClass, resetKillstreaks ? 1 : 0); }
    public void SetClassItem(int root, int cls, int item, string slotName) { CheckRoot(root, cls); Log("setclass", cls, item, slotName); }
}
