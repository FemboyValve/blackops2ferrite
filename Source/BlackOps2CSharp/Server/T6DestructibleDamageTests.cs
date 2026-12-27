using System.Text.Json;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("destructible-damage")]
    static void OriginalDestructibleTransactions(T6HudRig rig)
    {
        using var isolate = rig.Isolate(); var g = rig.Game;
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "destructible_damage_client.json");
            if (File.Exists(p)) { file = p; break; }
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("destructible original transactions")));
        const uint Heap = 0x40000000;
        var rows = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        int bytes = rows.Max(c => Convert.FromBase64String(c.GetProperty("heap").GetString()!).Length);
        g.Database.Memory.Map(Heap, (uint)bytes, "original destructible definition transactions");
        g.mem.Space.Map(Heap, (uint)bytes, "original destructible mutable transactions");
        var previousRunner = g.Scripts; uint previousCallback = g.g_scr_data.destructible_callback;
        uint seed = g.animHoldrand_; int time = g.level_time;
        var runner = new DestructibleRecordingRunner(rig);
        using var forceValues = new T6ClientWeaponMotionTests.DvarLease(g.Dvars,
            ("dynEnt_bulletForce", 2.5f), ("dynEnt_explodeForce", 7.5f), ("vehicle_piece_damagesfx_threshold", 0f));
        try
        {
            g.Scripts = runner; g.g_scr_data.destructible_callback = 1;
            foreach (var c in rows)
            {
                byte[] before = Convert.FromBase64String(c.GetProperty("heap").GetString()!);
                byte[] after = Convert.FromBase64String(c.GetProperty("after").GetString()!);
                before.CopyTo(g.Database.Memory.Span(Heap, before.Length)); before.CopyTo(g.mem.Bytes(Heap, before.Length));
                uint ent = c.GetProperty("entity").GetUInt32(), instance = c.GetProperty("instance").GetUInt32();
                uint eventEntity = c.GetProperty("event").GetUInt32();
                int events = 0, models = 0; runner.Calls.Clear();
                g.DestructibleEventTestBoundary = (_, ev) =>
                { rig.Check(ev == 0x45, "original destructible event kind"); ++events; g.mem.Bytes(eventEntity, 0x31c).Fill(0xa5); return eventEntity; };
                g.DestructibleModelTestBoundary = e => { rig.Check(e == ent, "original model rebuild entity"); ++models; };
                g.level_time = 95600; g.animHoldrand_ = 1;
                uint labelCount = g.mem.U32(DestructibleLabelCount); g.mem.U32(DestructibleLabelCount) = 0;
                int result;
                try
                {
                    int damage = c.GetProperty("damage").GetInt32(), mod = c.GetProperty("mod").GetInt32();
                    float[] direction = c.GetProperty("direction").EnumerateArray()
                        .Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
                    result = c.GetProperty("directPiece").GetBoolean()
                        ? (g.DestructibleDamagePiece(ent, 0, damage, [10.25f, -20.5f, 30.75f], direction, mod, true, 5, 0, 0, 255) ? 1 : 0)
                        : g.DestructibleDamage(ent, 0, direction, [10.25f, -20.5f, 30.75f], damage, mod,
                            c.GetProperty("modelIndex").GetUInt32(), c.GetProperty("partName").GetUInt32(), 255);
                }
                finally { g.mem.U32(DestructibleLabelCount) = labelCount; }
                string name = $"mod{c.GetProperty("mod")} damage{c.GetProperty("damage")} flags{c.GetProperty("flag")}";
                rig.Check(unchecked((uint)result) == c.GetProperty("result").GetUInt32(), name + " original return");
                rig.Check(g.mem.Bytes(Heap, after.Length).SequenceEqual(after), name + " entire mutable transaction image");
                rig.Check(g.animHoldrand_ == c.GetProperty("seed").GetUInt32(), name + " original shared game RNG state");
                rig.Check(events == c.GetProperty("eventCount").GetInt32() && models == events, name + " external event/model ownership count");
                var records = c.GetProperty("records").EnumerateArray().ToArray();
                int broken = records.Count(r => r[0].GetString() == "broken");
                int timers = records.Count(r => r[0].GetString() == "breakafter");
                rig.Check(runner.Calls.Count == broken + timers && runner.Calls.Count(s => s.Contains("piece_broken")) == broken,
                    name + " real VM callback argument ownership and release");
                rig.Check(g.Database.Memory.Span(Heap, before.Length).SequenceEqual(before), name + " immutable definition capture");
            }
        }
        finally
        {
            g.DestructibleEventTestBoundary = null; g.DestructibleModelTestBoundary = null;
            g.g_scr_data.destructible_callback = previousCallback; g.Scripts = previousRunner;
            g.animHoldrand_ = seed; g.level_time = time;
            g.Database.Memory.Unmap(Heap); g.mem.Space.Unmap(Heap);
        }
    }

    sealed class DestructibleRecordingRunner(T6HudRig rig) : IServerScriptRunner
    {
        public List<string> Calls = [];
        public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint count)
        {
            var vm = game.inst.gScrVmPub;
            Calls.Add(string.Join(" | ", Enumerable.Range(0, (int)count).Select(i => rig.Format(game.inst.vmValues[vm.top - (uint)i]))));
            new NoServerScriptRunner().ExecEntThreadAndFree(game, entnum, handle, count);
        }
    }
}
