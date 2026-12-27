using System.Text.Json;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("temp-entity-sphere-admission")]
    static void OriginalTempEntitySphereAdmission(T6HudRig rig)
    {
        var g = rig.Game;
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "temp_entity_sphere_admission_client.json");
            if (File.Exists(p)) { file = p; break; }
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("original temp entity admission")));
        var dvar = g.Dvars.Dvar_FindVar("sv_maxPhysExplosionSpheres") ?? throw new InvalidOperationException("sphere dvar catalog missing");
        var savedType = dvar.Type; var savedValue = dvar.Current;
        uint savedSession = g.env_.SessionModeState(), savedGame = g.env_.GameModeState();
        try
        {
            foreach (int mode in new[] { 0, 0x10 })
            foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
            {
                string kind = row.GetProperty("kind").GetString()!;
                if (kind == "null") continue; // Null getter is captured by the client oracle; registered production dvar exists.
                using var isolate = rig.Isolate();
                rig.SetModes(mode, 0);
                int value = row.GetProperty("value").GetInt32();
                dvar.Type = kind == "int" ? DvarType.Int : kind == "bool" ? DvarType.Bool : DvarType.Float;
                dvar.Current = kind == "float" ? new DvarValue { Value = (float)value } : new DvarValue { Integer = value };
                g.mem.I32(T6GameMemory.PhysicsSphereCountAddress) = row.GetProperty("counter").GetInt32();
                g.mem.Bytes(T6GameMemory.DudEntityAddress, T6GameMemory.GENTITY_SIZE).Fill(0xa5);
                g.level_time = 0;
                int ev = row.GetProperty("event").GetInt32();
                uint ent = g.G_TempEntity([1.25f, -2.5f, 3.75f], ev);
                bool allocated = row.GetProperty("allocate").GetBoolean();
                rig.Check((ent != T6GameMemory.DudEntityAddress) == allocated, "client admission determines actual production allocation in both session modes");
                uint expectedCount = row.GetProperty("counterAfter").GetUInt32();
                rig.Check(g.mem.U32(T6GameMemory.PhysicsSphereCountAddress) == expectedCount, "client counter including signed negation and wrapping");
                rig.Check(g.mem.Bytes(T6GameMemory.DudEntityAddress, T6GameMemory.GENTITY_SIZE).SequenceEqual(
                    Convert.FromBase64String(row.GetProperty("dummy").GetString()!)), "complete shared dummy preserves all bytes except original client mask word");
                if (allocated)
                {
                    rig.Check(g.mem.U16(ent + GE.s_eType) == ev + 0x15 && g.mem.I32(ent + GE.freeAfterEvent) == 1
                        && g.mem.U8(ent + GE.r_linked) != 0, "production event subtype, expiry and linked entity");
                    rig.Check(g.mem.F32(ent + GE.r_currentOrigin) == 1 && g.mem.F32(ent + GE.r_currentOrigin + 4) == -2
                        && g.mem.F32(ent + GE.r_currentOrigin + 8) == 3, "production origin truncation");
                    g.level_time = 300;
                    g.LevelI32(GL.level_locals_t.framenum)++;
                    g.G_RunFrameForEntity(ent);
                    rig.Check(g.mem.U8(ent + GE.r_inuse) != 0, "event retained at exact 300 ms");
                    g.level_time = 301;
                    g.LevelI32(GL.level_locals_t.framenum)++;
                    g.G_RunFrameForEntity(ent);
                    rig.Check(g.mem.U8(ent + GE.r_inuse) == 0 && g.mem.U32(T6GameMemory.PhysicsSphereCountAddress) == expectedCount,
                        "actual aged event free preserves client counter even in session bit 0x10");
                }
            }
        }
        finally { dvar.Type = savedType; dvar.Current = savedValue; rig.SetModes((int)savedSession, (int)savedGame); }
    }
}
