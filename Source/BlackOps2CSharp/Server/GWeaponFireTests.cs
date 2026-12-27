using System.Numerics;

namespace T6.Game;

// ============================================================================
// The weapon fire (Server/GWeaponFire.cs, GBullet.cs): `BlackOps2CSharpTests hud <install> mp_raid fire`.
//   * the helpers: G_GetWeaponDefBasedOnNumberOfBullets (a weapon without a charge shot is itself), DirToByte (the axis normals),
//     the bullet seed hash, the penetration depth table of info/bullet_penetration_mp;
//   * a pistol bullet fired from above a floor of mp_raid with no spread: Bullet_Fire traces to the floor (the locational trace of the
//     level collision), creates the bullet impact temp entity (event 0x3e: eType 0x53) at the hit, truncated to whole units, carrying the
//     weapon, the normal's direction byte and the hit entity (the world).
// ============================================================================

internal static class GWeaponFireTests
{
    [HudSuite("fire")]
    static void Fire(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);

        // ---- the helpers ----
        uint pistol = g.G_GetWeaponForFullName("fiveseven_mp");
        rig.Check((pistol & 0xff) != 0, "the fiveseven pistol is registered");
        rig.CheckEqual(g.G_GetWeaponDefBasedOnNumberOfBullets(3, pistol), pistol, "a weapon without a charge shot fires itself");
        rig.CheckEqual((int)T6ServerGame.DirToByte(new Vector3(0, 0, 1)), 5, "DirToByte of the up axis");
        rig.CheckEqual((int)T6ServerGame.DirToByte(Vector3.Zero), 0, "DirToByte of nothing is 0");
        rig.CheckEqual(T6ServerGame.BulletSeed(0x12345678u), 0x6a4c2e78u, "the seed hash of 0x12345678");
        float steel = g.PenetrationDepth(2, 13);
        rig.Check(steel >= 0.0f, "the penetration table loads (medium / metal: " + steel + ")");

        // ---- a bullet to the floor ----
        // the dvars the server registers at SV_Init (the rig does not run that stage): the default sv_clientSideBullets keeps the
        // server from sending the impact (retail: true).
        g.Dvars.Dvar_RegisterFloat("bulletrange"u8, 8192.0f, 0.0f, 65536.0f, 0x100, "");
        g.Dvars.Dvar_RegisterInt("penetrationCount"u8, 5, 0, 5, 0x100, "");
        g.Dvars.Dvar_RegisterBool("sv_clientSideBullets"u8, true, 0x100, "");
        rig.ConnectPlayer(0, 1);
        uint ent = T6GameMemory.Ent(0);
        Vector3 start = new(1644.5f, 1414.72f, 300.0f);
        Vector3 forward = new(0, 0, -1);
        var wp = new T6WeaponParms
        {
            Weapon = pistol, Variant = g.WeaponDefs.Variant(pistol), Def = g.WeaponDefs.Def(pistol),
            Forward = forward, Right = new Vector3(1, 0, 0), Up = new Vector3(0, 1, 0), MuzzleTrace = start,
        };
        float range = g.DvarFloatOrZero("bulletrange");
        rig.CheckEqual(range, 8192.0f, "bulletrange is registered");
        T6Trace expected = g.G_LocationalTrace(start, start + forward * range, 0, 0x280e833);
        rig.Check(expected.Fraction < 1.0f, "the test line meets the world (fraction " + expected.Fraction + ")");

        // Bullet_Trace on the same segment: the hit position is the interpolation of the fraction, the surface type that of the flags
        var bp = new T6BulletFireParams { WeaponEntIndex = 0, IgnoreEntIndex = 0, DamageMultiplier = 1.0f, OrigStart = start, Start = start, End = start + forward * range, Dir = forward };
        var br = new T6BulletTraceResults();
        rig.Check(g.Bullet_Trace(bp, wp.Variant, ent, br, 0), "Bullet_Trace reports the floor");
        rig.CheckEqual(br.HitPos.Z, (bp.End.Z - bp.Start.Z) * expected.Fraction + bp.Start.Z, "the hit position z");
        rig.CheckEqual(br.DepthSurfaceType, (int)(expected.Sflags >> 20) & 0x3f, "the depth surface type is the flags' surface type");
        rig.CheckEqual(br.HitEnt, 0u, "a world hit has no entity (hit id 0x3fe)");

        // The whole shot with no spread: it must run to its end (penetration through the floor included) without a trap.
        g.Bullet_Fire(ent, 0.0f, wp, ent, g.level_time);
        rig.Check(true, "Bullet_Fire to the floor ran");
        // The same real world trace must reach the existing radius-damage path
        // for explosive bullet definitions. Restore the zone-backed shared def.
        var saved = (wp.Def.bBulletImpactExplode, wp.Def.iExplosionInnerDamage,
            wp.Def.iExplosionOuterDamage, wp.Def.iExplosionRadius, wp.Def.damageConeAngle);
        try
        {
            wp.Def.bBulletImpactExplode = true;
            wp.Def.iExplosionInnerDamage = 100;
            wp.Def.iExplosionOuterDamage = 20;
            wp.Def.iExplosionRadius = 100;
            foreach (float cone in new[] { 180.0f, 45.0f })
            {
                wp.Def.damageConeAngle = cone;
                g.Bullet_Fire(ent, 0.0f, wp, ent, g.level_time);
                rig.Check(true, $"explosive bullet to floor completes, cone {cone}");
            }

            // A plain damageable entity near an open-space impact proves this is
            // a damage path, as well as a no-target world trace completion path.
            using var isolate = rig.Isolate();
            g.CM_ClearWorldSectors([-4000f, -4000f, -1000f], [4000f, 4000f, 4000f]);
            uint victim = g.G_Spawn();
            Vector3 target = new(-202.4f, 3058.3f, 152.125f);
            Vector3 blast = target + new Vector3(50, 0, 0);
            g.mem.F32(victim + GE.r_currentOrigin) = target.X;
            g.mem.F32(victim + GE.r_currentOrigin + 4) = target.Y;
            g.mem.F32(victim + GE.r_currentOrigin + 8) = target.Z;
            for (int i = 0; i < 3; ++i)
            {
                g.mem.F32(victim + GE.r_mins + (uint)(i * 4)) = -5;
                g.mem.F32(victim + GE.r_maxs + (uint)(i * 4)) = 5;
            }
            g.mem.U32(victim + GE.r_contents) = 1;
            g.mem.U8(victim + GE.takedamage) = 1;
            g.mem.I32(victim + GE.health) = 1000;
            typeof(T6ServerGame).GetMethod("SV_LinkEntity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, [victim]);
            wp.Def.damageConeAngle = 180;
            float visibility = g.CanDamage(victim, ent, [blast.X, blast.Y, blast.Z], -1, [1, 0, 0], 0x802013);
            int expectedDamage = (int)(visibility * 60); // 50/100 distance, inner 100, outer 20
            rig.Check(expectedDamage > 0, "explosive impact victim has blast visibility");
            var impact = new T6BulletTraceResults { HitPos = blast };
            var shot = new T6BulletFireParams { WeaponEntIndex = 0, IgnoreEntIndex = 0, DamageMultiplier = 1, OrigStart = blast, Start = blast, End = blast, Dir = new Vector3(1, 0, 0) };
            typeof(T6ServerGame).GetMethod("Bullet_Process", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, [1u, shot, impact, pistol, ent, 0, g.level_time, 0, false]);
            rig.CheckEqual(g.mem.I32(victim + GE.health), 1000 - expectedDamage, "explosive bullet applies radius damage to nearby entity");
            g.G_FreeEntity(victim);
        }
        finally
        {
            (wp.Def.bBulletImpactExplode, wp.Def.iExplosionInnerDamage,
                wp.Def.iExplosionOuterDamage, wp.Def.iExplosionRadius, wp.Def.damageConeAngle) = saved;
        }

        // ---- G_WeaponBounceShot (bullet.cpp 00567670) ----
        bool savedBounce = wp.Def.bForceBounce;
        g.Dvars.Dvar_RegisterBool("tu13_bg_enableBulletWeaponBounce"u8, true, 0x100, "");
        try
        {
            wp.Def.bForceBounce = true;
            var bounceBp = new T6BulletFireParams
            {
                WeaponEntIndex = 0, IgnoreEntIndex = 0, DamageMultiplier = 1.0f,
                OrigStart = start, Start = start, End = start + forward * range, Dir = forward,
            };
            var bounceBr = new T6BulletTraceResults();
            rig.Check(g.Bullet_Trace(bounceBp, wp.Variant, ent, bounceBr, 0), "bounce shot first trace hits floor");
            uint bounceSeed = 1u;
            bool bounced = g.G_WeaponBounceShot(pistol, bounceBp, bounceBr, ent, ref bounceSeed, g.level_time);
            rig.Check(bounced, "G_WeaponBounceShot reflects off floor and completes");
        }
        finally
        {
            wp.Def.bForceBounce = savedBounce;
        }

        // ---- G_LinkPlayerToRocket / G_UnlinkPlayerToRocket / G_ClearMissileClientControlled ----
        {
            using var isolate = rig.Isolate();
            uint client = g.mem.U32(ent + GE.client);
            uint rocket = g.G_Spawn();
            g.mem.U16(rocket + GE.s_eType) = 4;
            g.mem.U32(rocket + (uint)GL.entityState_s.weapon) = pistol;
            g.EntHandle_SetEnt(rocket + GE.r_ownerNum, ent);
            g.EntHandle_SetEnt(rocket + (uint)GL.gentity_t.parent, ent);
            g.mem.F32(client + (uint)GL.playerState_s.viewangles) = 15.0f;
            g.mem.F32(client + (uint)GL.playerState_s.viewangles + 4) = 90.0f;
            g.mem.F32(client + (uint)GL.playerState_s.viewangles + 8) = 0.0f;

            g.G_LinkPlayerToRocket(rocket, ent);
            rig.Check((g.mem.U32(client + (uint)GL.playerState_s.weapFlags) & 0x200u) != 0, "G_LinkPlayerToRocket sets weapFlags 0x200");
            rig.CheckEqual((int)g.mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum), g.mem.I32(rocket + GE.s_number), "G_LinkPlayerToRocket locks view onto rocket");
            rig.CheckEqual(g.mem.F32(client + (uint)GL.playerState_s.linkAngles + 4), 90.0f, "G_LinkPlayerToRocket copies viewangles to linkAngles");

            g.G_UnlinkPlayerToRocket(rocket);
            rig.Check((g.mem.U32(client + (uint)GL.playerState_s.weapFlags) & 0x200u) == 0, "G_UnlinkPlayerToRocket clears weapFlags 0x200");
            rig.CheckEqual((int)g.mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum), 0x3ff, "G_UnlinkPlayerToRocket clears viewlocked_entNum");

            int savedGuided = wp.Def.guidedMissileType;
            try
            {
                wp.Def.guidedMissileType = 2;
                g.mem.U32(client + (uint)GL.playerState_s.eFlags2) |= 0x10000000u;
                g.mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum) = (short)g.mem.I32(rocket + GE.s_number);
                rig.Check(g.G_ClearMissileClientControlled(rocket), "G_ClearMissileClientControlled releases active guided missile controller");
                rig.Check((g.mem.U32(client + (uint)GL.playerState_s.eFlags2) & 0x10000000u) == 0, "G_ClearMissileClientControlled clears eFlags2 bit");
                rig.CheckEqual((int)g.mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum), 0x3ff, "G_ClearMissileClientControlled clears viewlocked_entNum");
            }
            finally
            {
                wp.Def.guidedMissileType = savedGuided;
            }
            g.G_FreeEntity(rocket);
        }

        // ---- DeployWeapon (g_weapon.cpp 0062c180) ----
        {
            using var isolate = rig.Isolate();
            g.TestInitTurrets();
            int wasInit = g.level_initializing;
            g.level_initializing = 1;
            rig.CallFn(0x00848c70, GTurretTests.SentryWeapon);                                  // precacheturret
            g.level_initializing = wasInit;
            // precacheturret registers a new weapon, invalidating T6ZoneWeaponDefs's cache: re-fetch the live def.
            T6WeaponDef deployDef = g.WeaponDefs.Def(pistol);
            uint client = g.mem.U32(ent + GE.client);
            var savedMount = (deployDef.mountableWeapon, deployDef.standMountedWeapdef, deployDef.crouchMountedWeapdef, deployDef.proneMountedWeapdef, deployDef.mountedModel);
            try
            {
                deployDef.mountableWeapon = true;
                deployDef.standMountedWeapdef = GTurretTests.SentryWeapon;
                deployDef.crouchMountedWeapdef = GTurretTests.SentryWeapon;
                deployDef.proneMountedWeapdef = GTurretTests.SentryWeapon;
                deployDef.mountedModel = 0;

                g.mem.U32(client + (uint)GL.playerState_s.weapon) = pistol;
                g.mem.I32(client + (uint)GL.playerState_s.groundEntityNum) = 0x3fe;
                g.mem.F32(client + (uint)GL.playerState_s.velocity) = 0.0f;
                g.mem.F32(client + (uint)GL.playerState_s.velocity + 4) = 0.0f;
                g.mem.F32(client + (uint)GL.playerState_s.velocity + 8) = 0.0f;
                g.mem.F32(client + (uint)GL.playerState_s.origin) = 1644.5f;
                g.mem.F32(client + (uint)GL.playerState_s.origin + 4) = 1414.72f;
                g.mem.F32(client + (uint)GL.playerState_s.origin + 8) = 200.0f;
                g.mem.F32(client + (uint)GL.playerState_s.mountPos) = 1644.5f;
                g.mem.F32(client + (uint)GL.playerState_s.mountPos + 4) = 1414.72f;
                g.mem.F32(client + (uint)GL.playerState_s.mountPos + 8) = 245.0f;
                g.mem.F32(client + (uint)GL.playerState_s.mountDir) = 0.0f;
                g.mem.F32(ent + GE.s_pos + 12 + 8) = 200.0f;

                g.DeployWeapon(ent);
                rig.Check((g.mem.U32(client + (uint)GL.playerState_s.eFlags) & 0x300u) != 0, "DeployWeapon spawns mounted turret and attaches player via turret_use");
                short turretNum = g.mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum);
                rig.Check(turretNum != 0x3ff, "DeployWeapon sets viewlocked_entNum to deployed turret");
                if (turretNum != 0x3ff)
                    g.G_FreeEntity(T6GameMemory.Ent(turretNum));
            }
            finally
            {
                (deployDef.mountableWeapon, deployDef.standMountedWeapdef, deployDef.crouchMountedWeapdef, deployDef.proneMountedWeapdef, deployDef.mountedModel) = savedMount;
            }
        }

        // ---- G_GetPlayerVehicleWeapon (g_weapon.cpp 0062d500) ----
        {
            var ps = new T6PlayerState { ClientNum = 0, EFlags = 0, VehiclePos = 0 };
            rig.CheckEqual(g.G_GetPlayerVehicleWeapon(ps), 0u, "G_GetPlayerVehicleWeapon returns 0 when not in a vehicle");
        }

    }
}
