using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The explosion tag of G_ExplodeMissile (t6mp 00686a9d..00686ac7 the effect, 00686df4..00686e96 the blast centre): the authored
    // weapons that carry one explode at that bone of their projectile model, not at the entity origin.
    [HudSuite("missile-explosion-tag")]
    static void CheckMissileExplosionTag(T6HudRig rig)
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
        Vector3 air = new(1644.5f, 1414.72f, 300f);

        string[] candidates = ["frag_grenade_mp", "sticky_grenade_mp", "claymore_mp", "bouncingbetty_mp", "satchel_charge_mp", "proximity_grenade_mp",
            "explosive_bolt_mp", "emp_grenade_mp", "concussion_grenade_mp", "flash_grenade_mp", "willy_pete_mp", "sensor_grenade_mp",
            "trophy_system_mp", "tactical_insertion_mp", "hatchet_mp", "pda_hack_mp", "scrambler_mp", "acoustic_sensor_mp", "camera_spike_mp"];
        int tagged = 0, placed = 0;
        ushort someTag = 0;
        foreach (string name in candidates)
        {
            uint weapon = g.G_GetWeaponForFullName(name);
            if ((weapon & 0xff) == 0)
                continue;
            T6WeaponDef def = g.WeaponDefs.Def(weapon);
            if (def.explosionTag == 0)
            {
                rig.Check(!g.ExplosionTagPos(shooter, def, out _), $"{name}: no explosion tag answers false");
                continue;
            }
            ++tagged;
            someTag = def.explosionTag;
            string tag = g.Database.ScriptString(def.explosionTag);
            uint missile = g.G_FireGrenade(shooter, [air.X, air.Y, air.Z], [0f, 0f, 1f], weapon, 0, false, 3000);
            g.G_SetOrigin(missile, [air.X, air.Y, air.Z]);
            g.G_SetAngle(missile, [20f, 75f, -30f]);
            ushort handle = g.HitPartString(tag);
            Span<float> matrix = stackalloc float[12];
            bool hasBone = g.G_DObjGetWorldTagMatrix(missile, handle, matrix);
            Console.WriteLine($"{name}: explosion tag '{tag}' projExplosion {def.projExplosion} bone on projectile model: {hasBone}");
            rig.CheckEqual(g.ExplosionTagPos(missile, def, out Vector3 tagPos), hasBone, $"{name}: the tag resolves exactly when the projectile model has the bone");
            if (hasBone)
            {
                ++placed;
                rig.Check(tagPos == new Vector3(matrix[9], matrix[10], matrix[11]), $"{name}: the tag position is the world tag matrix origin");
                if (def.projExplosion is 0 or 6)
                {
                    uint ev = g.ExplosionEventEntity(missile, def, air, false, default, default);
                    rig.Check(g.EntOrigin(ev) == tagPos && g.mem.U8(ev + GE.s_pos) == 0, $"{name}: the explosion event entity sits at the tag");
                    g.G_FreeEntity(ev);
                }
            }
            else if (def.projExplosion is 0 or 6)
            {
                uint ev = g.ExplosionEventEntity(missile, def, air, false, default, default);
                rig.Check(g.EntOrigin(ev) == air, $"{name}: without the bone the explosion event stays at the missile origin");
                g.G_FreeEntity(ev);
            }
            // The whole think: the trap this replaces fired here (G_ExplodeMissile 006864a0).
            g.mem.U8(shooter + GE.takedamage) = 0;
            g.G_ExplodeMissile(missile);
            rig.Check(g.mem.U8(missile + GE.r_inuse) == 0 || g.mem.U16(missile + GE.s_eType) != 4 || g.mem.I32(missile + GE.freeAfterEvent) != 0
                || g.mem.I32(missile + GE.nextthink) != 0, $"{name}: G_ExplodeMissile runs to its end with the explosion tag");
            if (g.mem.U8(missile + GE.r_inuse) != 0)
                g.G_FreeEntity(missile);
        }
        Console.WriteLine($"explosion tags: {tagged} authored weapons carry one, {placed} resolve on their projectile model");
        rig.Check(tagged > 0, "at least one authored equipment weapon carries an explosion tag");
        if (someTag != 0)
            rig.Check(!g.ExplosionTagPos(shooter, new T6WeaponDef { explosionTag = someTag }, out _), "an entity without a model answers false (the origin is kept)");
    }
}
