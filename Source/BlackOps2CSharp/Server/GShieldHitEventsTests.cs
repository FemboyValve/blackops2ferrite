using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("shield-hit-client")]
    static void ShieldHitClient(T6HudRig rig)
    {
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string path = Path.Combine(d, "Tests", "LaneHOracle", "Data", "shield_hit_client.json");
            if (File.Exists(path)) { file = path; break; }
        }
        using var oracle = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("Run shield_hit_client_oracle.py first.")));
        rig.Check(oracle.RootElement.GetProperty("imageSha256").GetString() ==
            "7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752", "authenticated paired client shield oracle");
        static float[] Floats(JsonElement array) => array.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        static Vector3 Vec(JsonElement array) { var v = Floats(array); return new(v[0], v[1], v[2]); }
        foreach (var row in oracle.RootElement.GetProperty("encoding").EnumerateArray())
        {
            float[] range = Floats(row.GetProperty("ranges"));
            byte actual = EncodeShieldHitMatrix(Floats(row.GetProperty("matrix")), Vec(row.GetProperty("hit")),
                Vec(row.GetProperty("start")), range[0], range[1], range[2], range[3]);
            rig.Check(actual == row.GetProperty("expected").GetByte(), "original inverse/quantization/front-side shield encoding");
        }
        var g = rig.Game;
        foreach (var row in oracle.RootElement.GetProperty("broadcasts").EnumerateArray())
        {
            using var isolated = rig.Isolate();
            rig.RegisterServerDvars();
            int victim = row.GetProperty("victim").GetInt32(), number = row.GetProperty("clientNum").GetInt32();
            uint ent = T6GameMemory.Ent(victim);
            bool hasClient = row.GetProperty("hasClient").GetBoolean();
            g.mem.U32(ent + GE.client) = hasClient ? T6GameMemory.Client(0) : 0;
            if (hasClient) g.mem.I32(T6GameMemory.Client(0) + GL.playerState_s.clientNum) = number;
            // Empty the fixture's free queue so the actual G_Spawn appends; no allocation substitution.
            g.LevelU32(GL.level_locals_t.firstFreeEnt) = 0;
            g.LevelU32(GL.level_locals_t.lastFreeEnt) = 0;
            int before = g.level_num_entities;
            var hit = new Vector3(12.75f, -23.5f, 34.125f);
            var expected = row.GetProperty("expected");
            g.BroadcastShieldHitEvent(hit, Vector3.UnitZ, 0xfff00000, 0x12345678, 9, victim);
            uint temp = T6GameMemory.Ent(before);
            rig.Check(g.level_num_entities == before + 1 && g.mem.U16(temp + GE.s_eType) == 0x54,
                "original shield broadcast allocation/event identity");
            rig.Check(g.mem.U32(temp + GL.entityState_s.weapon) == expected.GetProperty("weapon").GetUInt32() &&
                g.mem.U32(temp + GL.entityState_s.eventParm) == expected.GetProperty("parm").GetUInt32() &&
                g.mem.U8(temp + GL.entityState_s.surfType) == expected.GetProperty("surface").GetByte() &&
                g.mem.U16(temp + GL.entityState_s.otherEntityNum) == 9 &&
                g.mem.U16(temp + GL.entityState_s.groundEntityNum) == victim &&
                g.mem.U32(temp + GL.entityState_s.clientMask) == expected.GetProperty("mask").GetUInt32(),
                "original observer wire payload and victim exclusion");
            rig.Check(g.mem.F32(temp + GE.r_currentOrigin) == 12 && g.mem.F32(temp + GE.r_currentOrigin + 4) == -23 &&
                g.mem.F32(temp + GE.r_currentOrigin + 8) == 34 && g.mem.I32(temp + GE.freeAfterEvent) == 1 &&
                g.mem.I32(temp + GE.eventTime) == g.level_time, "real linked temp entity quantization/lifetime");
            g.BroadcastShieldHitEventToVictim(hit, Vector3.Zero, 0x12345678, 9, victim);
            int count = expected.GetProperty("victimEvents").GetArrayLength();
            rig.Check(g.level_num_entities == before + 1 + count, "original victim-only admission excludes both sentinels and non-clients");
            if (count == 0) continue;
            uint victimTemp = T6GameMemory.Ent(before + 1);
            rig.Check(g.mem.U16(victimTemp + GE.s_eType) == 0x55 && g.mem.U32(victimTemp + GL.entityState_s.weapon) == 0x12345678 &&
                g.mem.U8(victimTemp + GL.entityState_s.surfType) == 31 && g.mem.U16(victimTemp + GL.entityState_s.otherEntityNum) == 9 &&
                g.mem.U8(victimTemp + GL.entityState_s.clientNum) == expected.GetProperty("victimClient").GetByte() &&
                g.mem.U32(victimTemp + GL.entityState_s.clientMask) == expected.GetProperty("victimMask").GetUInt32(),
                "original victim-only wire payload/client mask");
        }
        using (rig.Isolate())
        {
            rig.RegisterServerDvars();
            g.LevelU32(GL.level_locals_t.firstFreeEnt) = 0; g.LevelU32(GL.level_locals_t.lastFreeEnt) = 0;
            uint victim = T6GameMemory.Ent(0); g.mem.I32(victim + GE.s_number) = 0;
            g.mem.U32(victim + GE.client) = T6GameMemory.Client(0);
            g.mem.I32(T6GameMemory.Client(0) + GL.playerState_s.clientNum) = 0;
            var bp = new T6BulletFireParams { WeaponEntIndex = 9, Start = Vector3.One };
            var br = new T6BulletTraceResults { HitEnt = victim, HitPos = Vector3.One, PartGroup = 20,
                Trace = T6Trace.Clear with { Sflags = 4, Fraction = .5f } };
            int before = g.level_num_entities;
            g.Bullet_ImpactEffect(bp, br, Vector3.UnitZ, 0x12345678, 4, out uint output);
            rig.Check(output == 0 && g.level_num_entities == before + 2,
                "real bullet shield branch emits both events before client-side/penetration suppression");
            br.IgnoreHitEnt = true;
            g.Bullet_ImpactEffect(bp, br, Vector3.UnitZ, 0x12345678, 0, out output);
            rig.Check(output == 0 && g.level_num_entities == before + 2, "ignored shield hit creates no events");
        }
    }
}
