using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suite "turret-spawn" (BlackOps2CSharpTests hud <install> <map> turret-spawn): spawnturret / G_SpawnTurret /
// G_FreeTurret (GTurret.cs) against the t6mp bodies 00848740 / 0053f010 / 00573b10.
// ============================================================================

internal static class GTurretTests
{
    /// <summary>A turret weapon every MP level has (the sentry gun of maps/mp/killstreaks/_turret_killstreak).</summary>
    internal const string SentryWeapon = "auto_gun_turret_mp";

    /// <summary>Registers the weapon as the level script's precacheturret does and spawns a turret of it; the entity number.</summary>
    internal static int SpawnTurret(T6HudRig rig, float x, float y, float z, string weapon = SentryWeapon)
    {
        T6ServerGame g = rig.Game;
        g.TestInitTurrets();
        int was = g.level_initializing;
        g.level_initializing = 1;
        rig.CallFn(0x00848c70, weapon);                                                         // precacheturret
        g.level_initializing = was;
        var r = rig.CallFn(0x00848740, "auto_turret", new T6HudRig.VectorArg(x, y, z), weapon);
        rig.Check(r.Error == null && r.Pushed == 1 && r.Value.StartsWith("object", StringComparison.Ordinal), $"spawnturret({weapon}) returns the entity: {r}");
        for (int i = 0x4e; i < 0x4e + 0x20; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (g.mem.U8(ent + GE.r_inuse) != 0 && g.mem.F32(ent + GE.r_currentOrigin) == x && g.mem.F32(ent + GE.r_currentOrigin + 4) == y)
                return i;
        }
        return -1;
    }

    [HudSuite("turret-spawn")]
    static void Spawn(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.CheckEqual(TI.Size, 0x11c, "TurretInfo is 0x11c bytes (t6mp 0053f085)");

        // Outside the level's load an unregistered turret weapon is an error.
        string? failed = null;
        try
        {
            var late = rig.CallFn(0x00848740, "auto_turret", new T6HudRig.VectorArg(1, 2, 3), "no_such_turret_mp");
            failed = late.Error;
        }
        catch (Exception e)
        {
            failed = e.Message;
        }
        rig.Check(failed != null, $"a turret of an unknown weapon is an error: {failed}");

        int number = SpawnTurret(rig, 100, 200, 300);
        rig.Check(number >= 0x4e && number < 0x6e, $"the turret takes a static turret entity (0x4e..0x6d): {number}");
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number);
        uint info = g.mem.U32(ent + (uint)GL.gentity_t.pTurretInfo);
        rig.Check(info >= T6ServerGame.TurretInfoStoreAddress && (info - T6ServerGame.TurretInfoStoreAddress) % TI.Size == 0, "the TurretInfo is a store slot");
        rig.CheckEqual((int)g.mem.U8(info + TI.inuse), 1, "inuse");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1003, "flags 0x1003 (0053f6fc)");
        rig.CheckEqual(g.mem.I32(info + TI.prevSentTarget), -1, "prevSentTarget -1");
        rig.CheckEqual(g.mem.I32(info + TI.prevStance), -1, "prevStance -1");
        rig.CheckEqual(g.mem.F32(info + TI.dropPitch), -90.0f, "dropPitch -90");
        rig.CheckEqual((int)g.mem.I16(ent + GE.s_eType), 0xb, "eType 0xb");
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x11, "handler 0x11");
        rig.CheckEqual(g.mem.I32(ent + GE.r_contents), 0x200004, "contents 0x200004");
        rig.CheckEqual(g.mem.I32(ent + GE.clipmask), 1, "clipmask 1");
        rig.CheckEqual(g.mem.I32(ent + GE.health), 100, "health 100");
        rig.CheckEqual((int)g.mem.U8(ent + GE.takedamage), 1, "spawnturret sets takedamage");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_svFlags), 4, "spawnturret sets svFlags 4");
        rig.CheckEqual(g.mem.I32(ent + GE.nextthink), g.level_time + 50, "nextthink + 50");
        rig.CheckEqual(g.mem.F32(ent + GE.r_mins), -32.0f, "mins.x -32");
        rig.CheckEqual(g.mem.F32(ent + GE.r_maxs + 8), 56.0f, "maxs.z 56");
        rig.CheckEqual((int)g.mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType), 4, "apos.trType 4");

        // The WeaponDef's values (no spawn vars).
        T6WeaponDef def = g.WeaponDefs.Def(g.mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon));
        rig.CheckEqual(def.weapClass, 7, "the weapon is of class turret");
        float yawMin = -def.rightArc > 0 ? 0 : -def.rightArc, yawMax = def.leftArc < 0 ? 0 : def.leftArc;
        rig.CheckEqual(g.mem.F32(info + TI.arcmin + 4), yawMin, "arcmin[1] = -rightArc");
        rig.CheckEqual(g.mem.F32(info + TI.arcmax + 4), yawMax, "arcmax[1] = leftArc");
        rig.CheckEqual(g.mem.F32(info + TI.initialYawmin), yawMin, "initialYawmin");
        rig.CheckEqual(g.mem.F32(info + TI.initialYawmax), yawMax, "initialYawmax");
        rig.CheckEqual(g.mem.F32(info + TI.arcmin), -def.topArc > 0 ? 0 : -def.topArc, "arcmin[0] = -topArc");
        rig.CheckEqual(g.mem.F32(info + TI.arcmax), def.bottomArc < 0 ? 0 : def.bottomArc, "arcmax[0] = bottomArc");
        float span = yawMax - yawMin, clamped = span >= 180 ? 180 : span;
        if (span <= 90)
            clamped = 90;
        rig.CheckEqual(g.mem.F32(info + TI.forwardAngleDot), SpawnLibm.cosf(clamped * 0.017453292f), "forwardAngleDot = cos of the clamped yaw span");
        rig.CheckEqual(g.mem.I32(info + TI.convergenceTime + 4), (int)(MathF.Max(def.yawConvergenceTime, 0) * 1000.0f + 0.5f), "yaw convergence time in ms");
        rig.CheckEqual(g.mem.I32(info + TI.convergenceTime), (int)(MathF.Max(def.pitchConvergenceTime, 0) * 1000.0f + 0.5f), "pitch convergence time in ms");
        rig.CheckEqual(g.mem.F32(info + TI.maxRangeSquared), def.maxRange > 0 ? def.maxRange * def.maxRange : float.MaxValue, "maxRangeSquared");
        rig.CheckEqual(g.mem.I32(info + TI.stance), def.stance, "stance");
        rig.CheckEqual(g.mem.U32(info + TI.fireSnd), def.fireLoopSound == null ? 0 : T6SndHash.SND_HashName(System.Text.Encoding.Latin1.GetBytes(def.fireLoopSound)), "fireSnd alias");

        // A second turret takes the next slot; freeing the first releases its slot and the entity's pointer.
        int second = SpawnTurret(rig, 400, 500, 600);
        rig.CheckEqual(g.mem.U32(T6GameMemory.Ent(second) + (uint)GL.gentity_t.pTurretInfo), info + (uint)TI.Size, "the second turret takes the next slot");
        g.G_FreeEntity(ent);
        rig.CheckEqual((int)g.mem.U8(info + TI.inuse), 0, "G_FreeEntity releases the TurretInfo");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_inuse), 0, "the entity is freed");
        int third = SpawnTurret(rig, 700, 800, 900);
        rig.CheckEqual(third, number, "the freed static entity is taken again");
        rig.CheckEqual(g.mem.U32(T6GameMemory.Ent(third) + (uint)GL.gentity_t.pTurretInfo), info, "and the freed slot");
    }
}
