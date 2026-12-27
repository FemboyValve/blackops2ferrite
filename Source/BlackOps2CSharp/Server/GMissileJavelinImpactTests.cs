using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The javelin / drone arms of MissileImpact (t6mp 008351d0): a top attack (+0x278 0) of a javelin (3) or drone (7)
    // rocket that hits its own target explodes facing up (00836008..0083604e), any other hit takes the trace normal
    // (0083605c..0083606a); a javelin that is a dud because it never ignited (IsDud 00831a14..00831a2e, climb stage 0) sends
    // its dud event 0x51 facing back along its flight (00836273..008362e1). Each check reads the impact event's direction
    // byte from the entity's event ring.
    [HudSuite("missile-javelin-impact")]
    static void CheckMissileJavelinImpact(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.CM_ClearWorldSectors([-4096, -4096, -4096], [4096, 4096, 4096]);                     // the rig does not run SV_SpawnServer
        g.level_time = 5000;
        g.LevelI32(GL.level_locals_t.previousTime) = 4950;
        rig.ConnectPlayer(0, 1);
        uint shooter = T6GameMemory.Ent(0);
        g.mem.U32(shooter + GE.client) = T6GameMemory.Client(0);
        g.mem.U8(shooter + GE.takedamage) = 0;
        Vector3 air = new(1644.5f, 1414.72f, 300f), side = new(1f, 0f, 0f), up = new(0f, 0f, 1f);

        (int type, int parm) LastEvent(uint ent)
        {
            int slot = (g.mem.U16(ent + (uint)GL.entityState_s.eventSequence) - 1) & 3;
            return (g.mem.U8(ent + (uint)GL.entityState_s.events + (uint)slot),
                g.mem.I32(ent + (uint)GL.entityState_s.eventParms + (uint)slot * 4));
        }

        int ported = 0;
        foreach (string name in new[] { "heli_gunner_rockets_mp", "remote_mortar_missile_mp", "missile_drone_projectile_mp", "missile_swarm_projectile_mp" })
        {
            uint weapon = g.G_GetWeaponForFullName(name);
            if ((weapon & 0xff) == 0)
            {
                Console.WriteLine($"[missile-javelin-impact] {name}: not in the mounted zones");
                continue;
            }
            T6WeaponDef def = g.WeaponDefs.Def(weapon);
            rig.Check(def.guidedMissileType is 3 or 7, $"{name} is a javelin / drone weapon (guidedMissileType {def.guidedMissileType})");
            ++ported;
            Console.WriteLine($"[missile-javelin-impact] {name}: guidedMissileType {def.guidedMissileType} projExplosion {def.projExplosion} forceNormalUp {def.projExplosionEffectForceNormalUp}");
            Vector3 forcedOrTrace = def.projExplosionEffectForceNormalUp ? up : side;
            foreach (var (stage, notTop, hitTarget, what) in new[]
            {
                (1, 0, true, "a top attack hitting its own target"),
                (1, 1, true, "a direct attack hitting its own target"),
                (1, 0, false, "a top attack hitting another entity"),
                (0, 0, true, "a rocket that never ignited"),
            })
            {
                uint target = g.G_Spawn(), other = g.G_Spawn();
                g.SetEntOrigin(target, air);
                g.SetEntOrigin(other, air);
                Vector3 flight = new(300f, -200f, -900f);
                uint missile = g.SpawnTestMissile(weapon, shooter, air + new Vector3(0f, 0f, 120f), flight, 0xc);
                g.mem.F32(missile + MissileTravelDistance) = 1.0e6f;                            // armed: no activation-distance dud
                g.mem.I32(missile + RocketTargetFlag) = stage;
                g.mem.I32(missile + RocketTargetNotTop) = notTop;
                g.EntHandle_SetEnt(missile + (uint)GL.gentity_t.missileTargetEnt, target);
                uint hit = hitTarget ? target : other;
                var trace = new T6MissileTrace { HitType = 1, HitId = g.mem.I32(hit + GE.s_number), Normal = side, Fraction = .5f };
                bool dud = g.IsDud(missile, def);
                g.MissileImpact(missile, trace, Vector3.Normalize(flight), air);
                var (type, parm) = LastEvent(missile);
                if (def.guidedMissileType == 3 && stage == 0)
                {
                    float[] back = Vec3NormalizeTo([flight.X, flight.Y, flight.Z]);
                    rig.Check(dud && type == 0x51 && parm == DirToByte(new Vector3(-back[0], -back[1], -back[2])),
                        $"{name}: {what} is a dud whose event 0x51 faces back along its flight (event {type:x} parm {parm})");
                }
                else if (dud)
                    rig.Check(type == 0x51 && parm == DirToByte(forcedOrTrace), $"{name}: {what}: a dud's event faces the trace normal (event {type:x} parm {parm})");
                else
                {
                    Vector3 expected = notTop == 0 && hitTarget ? up : forcedOrTrace;                     // the climb stage does not enter the test
                    rig.Check(type is 0x49 or 0x4a or 0x48 or 0x4c or 0x4d && parm == DirToByte(expected),
                        $"{name}: {what}: impact event {type:x} faces {(expected == up ? "up" : "the trace normal")} (parm {parm}, expected {DirToByte(expected)})");
                }
                foreach (uint e in new[] { missile, target, other })
                    if (g.mem.U8(e + GE.r_inuse) != 0)
                        g.G_FreeEntity(e);
            }
        }
        rig.Check(ported > 0, "the mounted zones hold at least one javelin / drone weapon");
    }
}
