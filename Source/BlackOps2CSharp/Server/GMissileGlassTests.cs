using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("missile-glass")]
    static void CheckMissileGlass(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        uint weapon = g.G_GetWeaponForFullName("frag_grenade_mp");
        uint missile = g.G_Spawn(), target = g.G_Spawn();
        int number = g.mem.I32(target + GE.s_number);
        g.mem.U8(missile + GE.s_pos) = 3;
        g.mem.U32(missile + (uint)GL.entityState_s.weapon) = weapon;
        g.mem.U32(missile + GE.clipmask) = 0x2806831;
        g.mem.U8(target + GE.takedamage) = 1;
        g.mem.I32(target + GE.health) = 500;
        g.mem.U16(target + GE.classname) = g.scr_const["script_model"];
        g.mem.I32(target + GE.r_contents) = 0x400;
        Vector3 start = new(1644.5f, 1414.72f, 300), end = start + new Vector3(0, 0, -500);
        foreach (var c in new (int Type, int Id, byte Damageable, int Damage, float Speed)[]
        {
            (0, 0, 1, 50, 100), (1, 1022, 1, 50, 100), (1, 1023, 1, 50, 100),
            (2, number, 1, 50, 100), (3, number, 1, 50, 100), (4, number, 1, 50, 100),
            (1, number, 0, 50, 100), (1, number, 1, 0, 100),
            (1, number, 1, 50, 0), (1, number, 1, 50, .999f),
        })
        {
            g.mem.U8(target + GE.takedamage) = c.Damageable;
            g.mem.F32(missile + GE.s_pos + TrajectoryDelta) = c.Speed;
            var tr = new T6MissileTrace { HitType = c.Type, HitId = c.Id, Fraction = .25f, Normal = Vector3.UnitX };
            g.Missile_PenetrateGlass(tr, missile, start, end, c.Damage, false);
            rig.Check(tr.Fraction == .25f && tr.Normal == Vector3.UnitX && tr.HitType == c.Type && tr.HitId == c.Id,
                $"source early branch {c} preserves caller trace");
            rig.CheckEqual(g.mem.I32(target + GE.health), 500, "source early branch preserves entity health");
        }
        g.mem.U8(target + GE.takedamage) = 1;
        g.mem.F32(missile + GE.s_pos + TrajectoryDelta) = 1;
        foreach (bool suppressDamage in new[] { true, false })
        {
            var expected = g.G_MissileTrace(start, end, 1023, 0x2806831, weapon);
            var tr = new T6MissileTrace { HitType = 1, HitId = number, Fraction = .25f,
                Normal = Vector3.UnitX, PartGroup = 0, ModelIndex = 0, PartName = 0, AllSolid = true, StartSolid = true };
            g.Missile_PenetrateGlass(tr, missile, start, end, 50, suppressDamage);
            rig.CheckEqual(g.mem.I32(target + GE.health), suppressDamage ? 500 : 450,
                "exact one-unit speed enters source penetration; flag only suppresses damage");
            rig.CheckEqual(g.mem.I32(target + GE.r_contents), 0x400, "retrace restores actual entity contents");
            rig.Check(tr.Normal == expected.Normal && tr.Fraction == expected.Fraction && tr.Sflags == expected.Sflags &&
                tr.Cflags == expected.Cflags && tr.HitType == expected.HitType && tr.HitId == expected.HitId &&
                tr.ModelIndex == expected.ModelIndex && tr.PartName == expected.PartName && tr.PartGroup == expected.PartGroup &&
                tr.AllSolid == expected.AllSolid && tr.StartSolid == expected.StartSolid,
                "original mounted Raid span retraces into every caller trace field");
        }
    }
}
