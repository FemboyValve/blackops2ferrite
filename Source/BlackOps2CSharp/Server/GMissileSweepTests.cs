using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Every projectile a multiplayer class can carry, launched on the mounted map at the floor, along the ground and into a standing
    // enemy, then run frame by frame (G_RunMissileInternal, the entity think at its nextthink) until it is gone: no launch, flight,
    // impact, stick or detonation path may stop at a trap. The script damage callback is not loaded in the rig, so the players take
    // no damage here (takedamage 0): impact and blast damage are the combat suites' subject.
    [HudSuite("missile-sweep")]
    static void CheckMissileSweep(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.RegisterMissileDvars();
        g.Missile_InitAttractors();
        g.CM_ClearWorldSectors([-8192, -8192, -4096], [8192, 8192, 4096]);                     // the rig does not run SV_SpawnServer
        uint world = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_WORLD);                           // SP_worldspawn (0053ca50) does this in a level
        g.mem.I32(world + GE.s_number) = T6GameMemory.ENTITYNUM_WORLD;
        g.mem.U8(world + GE.r_inuse) = 1;
        g.level_time = 5000;
        g.LevelI32(GL.level_locals_t.previousTime) = 4950;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint shooter = T6GameMemory.Ent(0), enemy = T6GameMemory.Ent(1);
        g.mem.U32(shooter + GE.client) = T6GameMemory.Client(0);
        g.mem.U32(enemy + GE.client) = T6GameMemory.Client(1);
        // The pathnode the projectile suite throws at: open floor of mp_raid.
        Vector3 floor = new(1644.5f, 1414.72f, 134.43f), air = floor + new Vector3(0, 0, 160);
        g.SetEntOrigin(shooter, floor + new Vector3(-300, 0, 0));
        Vector3 enemyOrigin = floor + new Vector3(260, 0, 1);
        uint body = g.FindModelWithBones("j_head", "j_spineupper", "j_knee_ri");
        rig.Check(body != 0, "the mounted zones hold a player body");
        if (body == 0)
            return;
        g.G_SetOrigin(enemy, [enemyOrigin.X, enemyOrigin.Y, enemyOrigin.Z]);
        g.G_SetAngle(enemy, [0, 180, 0]);
        g.G_SetModel(enemy, g.ZoneString(g.Database.Memory.U32(body)));
        g.UpdatePlayerModel(enemy);
        g.mem.I32(enemy + GE.r_contents) = 0x2000000;                                           // a player's body contents
        WriteVector(g.mem, enemy + GE.r_mins, new Vector3(-15, -15, 0));
        WriteVector(g.mem, enemy + GE.r_maxs, new Vector3(15, 15, 70));
        g.SV_LinkEntity(enemy);

        {
            uint fragWeapon = g.G_GetWeaponForFullName("frag_grenade_mp");
            T6MissileTrace probe = g.G_MissileTrace(floor + new Vector3(40, 0, 45), enemyOrigin + new Vector3(0, 0, 45), 0, 0x2806831, fragWeapon);
            Console.WriteLine($"[missile-sweep] probe into the enemy: fraction {probe.Fraction} hitType {probe.HitType} hitId {probe.HitId} partGroup {probe.PartGroup} linked {g.mem.U8(enemy + GE.r_linked)} absmin {g.mem.F32(enemy + GE.r_mins + 28)}");
            rig.Check(probe.HitType == 1 && probe.HitId == 1, "a missile trace through the standing enemy hits him");
        }
        string[] grenades = ["frag_grenade_mp", "sticky_grenade_mp", "concussion_grenade_mp", "flash_grenade_mp", "emp_grenade_mp", "willy_pete_mp",
            "sensor_grenade_mp", "proximity_grenade_mp", "hatchet_mp", "satchel_charge_mp", "claymore_mp", "bouncingbetty_mp", "trophy_system_mp",
            "tactical_insertion_mp", "pda_hack_mp", "explosive_bolt_mp"];
        string[] rockets = ["smaw_mp", "usrpg_mp", "fhj18_mp", "crossbow_mp", "knife_ballistic_mp", "m32_mp"];
        (string Name, Vector3 Start, Vector3 Velocity)[] throws =
        [
            ("dropped on the floor", air, new Vector3(0, 0, -100)),
            ("lobbed along the ground", air, new Vector3(500, 120, 150)),
            ("thrown into a standing enemy", floor + new Vector3(40, 0, 45), new Vector3(900, 0, 20)),
        ];
        int ran = 0;
        foreach (string name in grenades.Concat(rockets))
        {
            uint weapon = g.G_GetWeaponForFullName(name);
            if ((weapon & 0xff) == 0)
            {
                Console.WriteLine($"[missile-sweep] {name}: not in the mounted zones");
                continue;
            }
            T6WeaponDef def = g.WeaponDefs.Def(weapon);
            bool rocket = rockets.Contains(name);
            Console.WriteLine($"[missile-sweep] {name}: weapType {def.weapType} projExplosion {def.projExplosion} impactExplode {def.bProjImpactExplode} stickiness {def.stickiness} " +
                $"timed {def.timedDetonation} fuse {def.fuseTime} explodeWhenStationary {def.bProjExplodeWhenStationary} retrievable {def.bRetrievable} dieOnRespawn {def.bDieOnRespawn} " +
                $"activateDist {def.iProjectileActivateDist} guided {def.guidedMissileType} speed {def.iProjectileSpeed}");
            foreach (var (what, start, velocity) in throws)
            {
                g.level_time = 5000;                                                        // each run starts at the same clock (the fuse clamp is absolute)
                g.LevelI32(GL.level_locals_t.previousTime) = 4950;
                g.mem.I32(T6GameMemory.Client(0) + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)) = g.level_time;   // no lag: the throw starts now
                var before = new HashSet<int>();
                for (int n = 0; n < g.level_num_entities; ++n)
                    if (g.mem.U8(T6GameMemory.Ent(n) + GE.r_inuse) != 0)
                        before.Add(n);
                string outcome;
                int frames = 0;
                var events = new List<int>();
                bool stuckToEnemy = false;
                try
                {
                    uint missile = rocket
                        ? g.G_FireRocket(shooter, weapon, start, Vector3.Normalize(velocity), Vector3.Zero, 0, Vector3.Zero)
                        : g.G_FireGrenade(shooter, [start.X, start.Y, start.Z], [velocity.X, velocity.Y, velocity.Z], weapon, 0, false,
                            def.fuseTime > 0 ? def.fuseTime : 3000);
                    // Everything the launch and the impacts spawn (the missile, an explosive bolt's grenade, explosion event entities)
                    // runs each frame the way G_RunFrame does: missiles fly, the others think at their nextthink or free after their event.
                    const int MaxFrames = 200;                                                  // 10 s
                    for (; frames < MaxFrames; ++frames)
                    {
                        g.LevelI32(GL.level_locals_t.previousTime) = g.level_time;
                        g.level_time += 50;
                        bool alive = false;
                        for (int n = 0x12; n < g.level_num_entities; ++n)
                        {
                            uint e = T6GameMemory.Ent(n);
                            if (before.Contains(n) || g.mem.U8(e + GE.r_inuse) == 0)
                                continue;
                            if (g.mem.U16(e + GE.s_eType) != 4)
                            {
                                if (g.mem.I32(e + GE.freeAfterEvent) != 0)
                                    g.G_FreeEntity(e);
                                continue;
                            }
                            alive = true;
                            int sequence = g.mem.U16(e + (uint)GL.entityState_s.eventSequence);
                            string state = $"frame {frames} ent {n} trType {g.mem.U8(e + GE.s_pos)} origin {g.EntOrigin(e)} nextthink {g.mem.I32(e + GE.nextthink)} now {g.level_time} eFlags {g.mem.U32(e + GE.s_eFlags):x} flags {g.mem.U8(e + MissileFlags):x} launch {g.mem.I32(e + GrenadeStateLaunchTime)}";
                            g.G_RunMissileInternal(e);
                            if (g.mem.U8(e + GE.r_inuse) == 0 || g.mem.U16(e + GE.s_eType) != 4 || g.mem.I32(e + GE.freeAfterEvent) != 0)
                                Console.WriteLine($"[missile-sweep]   ended: {state} -> inuse {g.mem.U8(e + GE.r_inuse)} eType {g.mem.U16(e + GE.s_eType)} origin {g.EntOrigin(e)}");
                            if (g.mem.U8(e + GE.r_inuse) != 0)
                            {
                                uint info = g.mem.U32(e + GL.gentity_t.tagInfo);
                                stuckToEnemy |= info != 0 && g.mem.U32(info + TagParent) == enemy;
                                int after = g.mem.U16(e + (uint)GL.entityState_s.eventSequence);
                                for (int q = sequence; q != after; q = (q + 1) & 0xff)
                                    events.Add(g.mem.U8(e + (uint)GL.entityState_s.events + (uint)(q & 3)));
                                if (g.mem.I32(e + GE.freeAfterEvent) != 0)
                                    g.G_FreeEntity(e);
                            }
                        }
                        if (!alive)
                            break;
                    }
                    outcome = frames < MaxFrames ? $"gone after {frames} frames" : "still present after 10 s (a planted or resting weapon without a fuse)";
                }
                catch (T6GameTrap trap)
                {
                    outcome = $"TRAP after {frames} frames: {trap.Message}";
                }
                for (int n = 0x12; n < g.level_num_entities; ++n)
                {
                    uint e = T6GameMemory.Ent(n);
                    if (!before.Contains(n) && g.mem.U8(e + GE.r_inuse) != 0)
                        g.G_FreeEntity(e);
                }
                ++ran;
                Console.WriteLine($"[missile-sweep] {name} {what}: {outcome}; events {string.Join(' ', events.Select(e => e.ToString("x")))}{(stuckToEnemy ? "; linked to the enemy" : "")}");
                if (what.Contains("enemy") && name is "sticky_grenade_mp" or "hatchet_mp" or "crossbow_mp")
                    rig.Check(stuckToEnemy, $"{name} thrown into the enemy ends linked to him");
                rig.Check(!outcome.StartsWith("TRAP", StringComparison.Ordinal), $"{name} {what} runs without a trap: {outcome}");
            }
        }
        rig.Check(ran >= 30, $"the sweep launched the multiplayer projectile set ({ran} runs)");
    }
}
