using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("entity-origin")]
    static void OriginalEntityOriginTransactions(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "entity_origin_client.json");
            if (File.Exists(p)) { file = p; break; }
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("original entity origin transactions")));
        int field = Array.FindIndex(GameFields.EntityFields, f => f.Name == "origin");
        rig.Check(field >= 0 && EntCallback(GameFields.EntityFields[field]) == 0x005e0350,
            "captured origin field selects the authenticated callback");
        uint ent = T6GameMemory.Ent(610);
        var target = new T6HudRig.EntityArg(610);
        foreach (var c in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            byte[] before = Convert.FromBase64String(c.GetProperty("before").GetString()!);
            byte[] after = Convert.FromBase64String(c.GetProperty("after").GetString()!);
            before.CopyTo(g.mem.Bytes(ent, before.Length));
            float[] v = c.GetProperty("vector").EnumerateArray()
                .Select(x => BitConverter.UInt32BitsToSingle(x.GetUInt32())).ToArray();
            string name = $"linked byte {c.GetProperty("linked")} origin {string.Join(',', v)}";
            rig.CheckResult(rig.SetField(target, field, new T6HudRig.VectorArg(v[0], v[1], v[2])),
                "none", name + " real VM field dispatch");
            rig.Check(g.mem.Bytes(ent, after.Length).SequenceEqual(after), name + " complete original entity image");
        }
        byte[] valid = g.mem.Bytes(ent, 0x31c).ToArray();
        rig.Check(rig.SetField(target, field, 7).ToString().StartsWith("error:", StringComparison.Ordinal),
            "invalid vector is rejected by the real VM getter");
        rig.Check(g.mem.Bytes(ent, valid.Length).SequenceEqual(valid), "invalid vector cannot partially change the entity");
        // A client field assignment is not the setorigin/teleport method: the
        // original callback never updates playerState.origin.
        rig.ConnectPlayer(0, 1);
        uint player = T6GameMemory.Ent(0), client = g.mem.U32(player + GE.client);
        byte[] ps = g.mem.Bytes(client, GL.playerState_s.Size).ToArray();
        g.mem.U8(player + GE.r_linked) = 0;
        rig.CheckResult(rig.SetField(new T6HudRig.EntityArg(0), field, new T6HudRig.VectorArg(45, 67, 89)),
            "none", "player origin field uses the same source callback");
        rig.Check(g.mem.Bytes(client, ps.Length).SequenceEqual(ps), "field assignment preserves the whole client playerState");
    }
}
