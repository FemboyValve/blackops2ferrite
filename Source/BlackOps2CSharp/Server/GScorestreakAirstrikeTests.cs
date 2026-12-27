using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// hud suite "scorestreak-airstrike": tests launchbomb (t6mp 00855970, G_DropBomb)
// and glassradiusdamage (t6mp 0084f870, GScr_GlassRadiusDamage).
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("scorestreak-airstrike")]
    static void ScorestreakAirstrike(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.RegisterMissileDvars();
        g.Missile_InitAttractors();

        try
        {
            CheckLaunchBomb(rig, g);
            CheckGlassRadiusDamage(rig, g);
        }
        finally
        {
            g.GlassesServer_Shutdown();
        }
    }

    static void CheckLaunchBomb(T6HudRig rig, T6ServerGame g)
    {
        rig.ConnectPlayer(0, 1);
        uint p0 = T6GameMemory.Ent(0);
        var p0Arg = new T6HudRig.EntityArg(0);

        // Non-player entity is rejected.
        uint nonPlayer = g.G_Spawn();
        int nonPlayerNum = g.mem.I32(nonPlayer + GE.s_number);
        rig.CheckResult(
            rig.CallMethod(0x00855970, new T6HudRig.EntityArg(nonPlayerNum), "smaw_mp",
                new T6HudRig.VectorArg(0, 0, 500), new T6HudRig.VectorArg(0, 0, -300)),
            "error:LaunchBomb: entity must be a player entity",
            "launchbomb on a non-player entity fails");
        g.G_FreeEntity(nonPlayer);

        // Unknown and empty weapon names produce param errors on param 0.
        var badWeap = rig.CallMethod(0x00855970, p0Arg, "no_such_weapon_mp",
            new T6HudRig.VectorArg(0, 0, 500), new T6HudRig.VectorArg(0, 0, -300));
        rig.Check(badWeap.Error?.Contains("Invalid weapon name no_such_weapon_mp", StringComparison.Ordinal) == true,
            $"launchbomb with unknown weapon fails: {badWeap}");

        var emptyWeap = rig.CallMethod(0x00855970, p0Arg, "",
            new T6HudRig.VectorArg(0, 0, 500), new T6HudRig.VectorArg(0, 0, -300));
        rig.Check(emptyWeap.Error?.Contains("Invalid weapon name", StringComparison.Ordinal) == true,
            $"launchbomb with empty weapon fails: {emptyWeap}");

        // Grenade-type weapon is rejected (only bullet, bomb, gas, projectile are supported).
        string? grenadeName = null;
        foreach (string candidate in new[] { "frag_grenade_mp", "frag_grenade_zm" })
            if ((g.G_GetWeaponForFullName(candidate) & 0xff) != 0) { grenadeName = candidate; break; }
        if (grenadeName != null)
        {
            rig.CheckResult(
                rig.CallMethod(0x00855970, p0Arg, grenadeName,
                    new T6HudRig.VectorArg(0, 0, 500), new T6HudRig.VectorArg(0, 0, -300)),
                "error:LaunchBomb only support bullet, bomb, gas and projectile weapons\n",
                "launchbomb rejects grenade-type weapon");
        }

        // Pick a supported bomb/projectile/bullet weapon available in the loaded map.
        string? bombName = null;
        uint bombWeapon = 0;
        foreach (string candidate in new[] { "planemortar_mp", "smaw_mp", "m1911_zm", "fiveseven_mp", "fiveseven_zm" })
        {
            uint w = g.G_GetWeaponForFullName(candidate);
            if ((w & 0xff) != 0)
            {
                int wt = g.WeaponDefs.Def(w).weapType;
                if (wt is T6WeapType.WEAPTYPE_BULLET or T6WeapType.WEAPTYPE_PROJECTILE
                    or T6WeapType.WEAPTYPE_BOMB or T6WeapType.WEAPTYPE_GAS)
                {
                    bombName = candidate;
                    bombWeapon = w;
                    break;
                }
            }
        }
        rig.Check(bombName != null && (bombWeapon & 0xff) != 0, $"a supported launchbomb weapon is registered ({bombName})");
        if (bombName == null)
            return;

        g.level_time = 12000;
        Vector3 launchOrigin = new(100.5f, -250.25f, 1500.0f);
        Vector3 launchVel = new(123.9f, -45.7f, -400.4f);

        var launched = rig.CallMethod(0x00855970, p0Arg, bombName,
            new T6HudRig.VectorArg(launchOrigin.X, launchOrigin.Y, launchOrigin.Z),
            new T6HudRig.VectorArg(launchVel.X, launchVel.Y, launchVel.Z));
        rig.Check(!launched.Failed && launched.Pushed == 1, $"launchbomb returns the spawned bomb entity: {launched}");

        uint bomb = Enumerable.Range(0, g.level_num_entities).Select(T6GameMemory.Ent)
            .LastOrDefault(e => g.mem.U8(e + GE.r_inuse) != 0
                && g.mem.U16(e + GE.s_eType) == 4
                && g.mem.U32(e + (uint)GL.entityState_s.weapon) == bombWeapon);
        rig.Check(bomb != 0, "spawned bomb missile entity exists");
        if (bomb != 0)
        {
            T6WeaponDef def = g.WeaponDefs.Def(bombWeapon);
            rig.CheckEqual(g.mem.U16(bomb + GE.classname), g.scr_const["rocket"], "bomb classname is rocket");
            rig.CheckEqual(g.mem.U16(bomb + GE.s_eType), (ushort)4, "bomb eType is ET_MISSILE (4)");
            rig.CheckEqual(g.mem.U8(bomb + GE.handler), (byte)0xc, "bomb handler is 0xc");
            rig.CheckEqual(g.mem.U8(bomb + GE.r_svFlags), (byte)8, "bomb r.svFlags is 8");

            int expectedClipmask = def.impactType is 9 or 10 or 12 ? 0x280e8b3 : 0x280e893;
            rig.CheckEqual(g.mem.I32(bomb + GE.clipmask), expectedClipmask, "bomb clipmask matches impactType");

            rig.CheckEqual(g.mem.U16(bomb + GE.r_ownerNum), (ushort)1, "bomb r.ownerNum points to player 0 (entnum + 1)");
            rig.CheckEqual(g.mem.U16(bomb + (uint)GL.gentity_t.parent), (ushort)1, "bomb parent points to player 0");

            int expectedLaunchTime = g.level_time + T6GrenadeMath.LaunchDelayForSpeed((float)def.iProjectileSpeed);
            rig.CheckEqual(g.mem.I32(bomb + GrenadeStateLaunchTime), expectedLaunchTime, "bomb launchTime includes client speed delay");
            rig.CheckEqual(g.mem.U32(bomb + GrenadeStateOwnerClient), (uint)g.mem.U8(p0 + GE.s_clientNum), "bomb owner client num matches player");
            rig.CheckEqual(g.mem.I32(bomb + GrenadeTeam), g.mem.I32(T6GameMemory.Client(0) + GCH.ClientStateTeam), "bomb team matches player team");

            uint pos = bomb + GE.s_pos;
            rig.CheckEqual(g.mem.I32(pos + TrajectoryTime), g.level_time, "bomb pos.trTime is level.time");
            rig.CheckEqual(g.mem.F32(pos + TrajectoryBase), launchOrigin.X, "bomb pos.trBase.x");
            rig.CheckEqual(g.mem.F32(pos + TrajectoryBase + 4), launchOrigin.Y, "bomb pos.trBase.y");
            rig.CheckEqual(g.mem.F32(pos + TrajectoryBase + 8), launchOrigin.Z, "bomb pos.trBase.z");
            rig.CheckEqual(g.mem.F32(bomb + GE.r_currentOrigin), launchOrigin.X, "bomb r.currentOrigin.x");
            rig.CheckEqual(g.mem.F32(bomb + GE.r_currentOrigin + 4), launchOrigin.Y, "bomb r.currentOrigin.y");
            rig.CheckEqual(g.mem.F32(bomb + GE.r_currentOrigin + 8), launchOrigin.Z, "bomb r.currentOrigin.z");

            // Velocity is truncated to whole units.
            rig.CheckEqual(g.mem.F32(pos + TrajectoryDelta), 123.0f, "bomb pos.trDelta.x truncated");
            rig.CheckEqual(g.mem.F32(pos + TrajectoryDelta + 4), -45.0f, "bomb pos.trDelta.y truncated");
            rig.CheckEqual(g.mem.F32(pos + TrajectoryDelta + 8), -400.0f, "bomb pos.trDelta.z truncated");

            if (def.timeToAccelerate <= 0.0f && def.projectileCurvature <= 0.0f && def.guidedMissileType is 0 or 4)
                rig.CheckEqual(g.mem.U8(pos), (byte)6, "bomb uses TR_GRAVITY (6)");

            Vector3 expectedAngles = T6GrenadeMath.VecToAngles(T6RocketMath.NormalizeOrKeep(launchVel));
            rig.CheckEqual(g.mem.F32(bomb + GE.r_currentAngles), expectedAngles.X, "bomb pitch matches vectoangles(dir)");
            rig.CheckEqual(g.mem.F32(bomb + GE.r_currentAngles + 4), expectedAngles.Y, "bomb yaw matches vectoangles(dir)");
            rig.CheckEqual(g.mem.F32(bomb + GE.r_currentAngles + 8), expectedAngles.Z, "bomb roll matches vectoangles(dir)");

            for (uint i = 0; i < 3; ++i)
                rig.CheckEqual(g.mem.U32(bomb + RocketTargetOffset + i * 4), 0u, $"launchbomb targetOffset[{i}] is zero");

            g.G_FreeEntity(bomb);
        }

        // Verify G_DropBomb copies targetOffset as three raw floats bit-for-bit (and zeros when null).
        uint[] bits = [0x3f800000u, 0xc0200000u, 0x40490fdbu];
        Vector3 rawOffset = new(
            BitConverter.UInt32BitsToSingle(bits[0]),
            BitConverter.UInt32BitsToSingle(bits[1]),
            BitConverter.UInt32BitsToSingle(bits[2]));
        uint directBomb = g.G_DropBomb(p0, bombWeapon, launchOrigin, Vector3.UnitZ, launchVel, 0, rawOffset);
        for (uint i = 0; i < 3; ++i)
            rig.CheckEqual(g.mem.U32(directBomb + RocketTargetOffset + i * 4), bits[i],
                $"G_DropBomb targetOffset[{i}] preserves float bits {bits[i]:x8}");
        g.G_FreeEntity(directBomb);

        uint nullOffsetBomb = g.G_DropBomb(p0, bombWeapon, launchOrigin, Vector3.UnitZ, launchVel, 0, null);
        for (uint i = 0; i < 3; ++i)
            rig.CheckEqual(g.mem.U32(nullOffsetBomb + RocketTargetOffset + i * 4), 0u,
                $"G_DropBomb null targetOffset[{i}] is zero");
        g.G_FreeEntity(nullOffsetBomb);
    }

    static void CheckGlassRadiusDamage(T6HudRig rig, T6ServerGame g)
    {
        g.GlassesServer_Init();

        // Unknown MOD string on optional parameter 4 produces a param error.
        var badMod = rig.CallFn(0x0084f870, new T6HudRig.VectorArg(0, 0, 0), 100.0f, 500.0f, 500.0f, "MOD_NOT_A_REAL_MOD");
        rig.Check(badMod.Error?.Contains("Unknown means of death", StringComparison.Ordinal) == true,
            $"glassradiusdamage rejects unknown MOD string: {badMod}");

        if (g.svGlassCount == 0)
        {
            // No glass in this map: verify both 4-arg and 5-arg forms succeed cleanly as no-ops.
            rig.CheckResult(rig.CallFn(0x0084f870, new T6HudRig.VectorArg(0, 0, 0), 256.0f, 500.0f, 100.0f),
                "none", "glassradiusdamage 4-arg no-op with no glass");
            rig.CheckResult(rig.CallFn(0x0084f870, new T6HudRig.VectorArg(0, 0, 0), 256.0f, 500.0f, 100.0f, "MOD_EXPLOSIVE"),
                "none", "glassradiusdamage 5-arg no-op with no glass");
            return;
        }

        // With real level glass: test 4-arg default MOD_EXPLOSIVE shattering a glass in range.
        uint id0 = 0;
        Vector3 origin0 = g.GlassVec(g.svGlasses[id0].Glass + L.Glass.origin);
        float maxHealth0 = (float)g.Database.Memory.I32(g.Database.Memory.U32(g.svGlasses[id0].Glass + L.Glass.glassDef) + L.GlassDef.maxHealth);
        g.level_time = 20000;
        rig.CheckResult(
            rig.CallFn(0x0084f870, new T6HudRig.VectorArg(origin0.X, origin0.Y, origin0.Z), 8.0f, maxHealth0 + 500.0f, maxHealth0 + 500.0f),
            "none", "glassradiusdamage 4-arg call succeeds");
        rig.CheckEqual(g.svGlasses[id0].State & 0xf, 2u, "glassradiusdamage shatters glass within radius");
        rig.CheckEqual(g.svGlasses[id0].StateChangeTime, 20000, "shattered glass records level.time");

        // Test 5-arg explicit shattering MOD ("MOD_GRENADE" == 3) shatters even with tiny damage.
        uint id1 = Enumerable.Range(0, (int)g.svGlassCount).Select(i => (uint)i)
            .FirstOrDefault(i => (g.svGlasses[i].State & 0xf) == 0, uint.MaxValue);
        if (id1 != uint.MaxValue)
        {
            Vector3 origin1 = g.GlassVec(g.svGlasses[id1].Glass + L.Glass.origin);
            g.level_time = 21000;
            rig.CheckResult(
                rig.CallFn(0x0084f870, new T6HudRig.VectorArg(origin1.X, origin1.Y, origin1.Z), 8.0f, 1.0f, 1.0f, "MOD_GRENADE"),
                "none", "glassradiusdamage 5-arg MOD_GRENADE call succeeds");
            rig.CheckEqual(g.svGlasses[id1].State & 0xf, 2u, "glassradiusdamage with MOD_GRENADE shatters at 1 damage");
            rig.CheckEqual(g.svGlasses[id1].StateChangeTime, 21000, "second shattered glass records level.time");
        }
    }
}
