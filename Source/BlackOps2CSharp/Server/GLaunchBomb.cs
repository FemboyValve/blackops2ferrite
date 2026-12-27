using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Lightning Strike / bomb drop (t6mp 00855970 GScr_LaunchBomb, server 005e5db0;
// server 005b4b50 G_DropBomb). Called by maps/mp/killstreaks/_planemortar.gsc:dropbomb.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterLaunchBombBuiltins()
    {
        Method(0x00855970, (g, e) => g.GScr_LaunchBomb(e));
    }

    // ===== t6mp 00855970: launchbomb(weaponname, origin, initialVelocity) on a player (server 005e5db0) =====
    // Only players may call this ("LaunchBomb: entity must be a player entity"). Parameter 0 is the weapon
    // const string ("Invalid weapon name %s" / "Invalid weapon name" param error on 0 if unknown); only
    // bullet (0), projectile (2), gas (4) and bomb (5) weapons are accepted ("LaunchBomb only support
    // bullet, bomb, gas and projectile weapons\n"). Parameter 1 is the launch origin; parameter 2 is the
    // initial velocity, which is normalized to form the aim direction while the raw velocity is passed as
    // gunVel to G_DropBomb with target = 0 and targetOffset = (0, 0, 0). Returns the spawned bomb entity.
    void GScr_LaunchBomb(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 005e5dc4..005e5e04
        if (mem.U32(ent + GE.client) == 0)
        {
            GscVm.Scr_Error(inst, "LaunchBomb: entity must be a player entity", false);         // 005e5e0f..005e5e24
            return;
        }
        ushort nameConst = (ushort)GscVm.Scr_GetConstString(inst, 0);                           // 005e5e2d
        string name = nameConst != 0 ? S(sl.SL_ConvertToString(nameConst)) : "";                // 005e5e35..005e5e47
        uint weapon = G_GetWeaponForFullName(name);                                             // 005e5e4f
        if (weapon == 0 || (weapon & 0xff) == 0)
        {
            if (name.Length != 0)
                GscVm.Scr_ParamError(inst, 0, $"Invalid weapon name {name}");                   // 005e5e6b..005e5e98
            else
                GscVm.Scr_ParamError(inst, 0, "Invalid weapon name");                           // 005e5e7d..005e5e98
            return;
        }
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 005e5e9d..005e5eb3
        if (def.weapType is not (T6WeapType.WEAPTYPE_BULLET or T6WeapType.WEAPTYPE_PROJECTILE
            or T6WeapType.WEAPTYPE_BOMB or T6WeapType.WEAPTYPE_GAS))
        {
            GscVm.Scr_Error(inst, "LaunchBomb only support bullet, bomb, gas and projectile weapons\n", false);   // 005e5ed1..005e5ef0
            return;
        }
        Span<float> originBuf = stackalloc float[3], velBuf = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, originBuf);                                                // 005e5ef5..005e5f01
        GscVm.Scr_GetVector(inst, 2, velBuf);                                                   // 005e5f04..005e5f10
        Vector3 origin = new(originBuf[0], originBuf[1], originBuf[2]);
        Vector3 initialVelocity = new(velBuf[0], velBuf[1], velBuf[2]);
        Vector3 dir = T6RocketMath.NormalizeOrKeep(initialVelocity);                            // 005e5f26..005e5fd2
        uint bomb = G_DropBomb(ent, weapon, origin, dir, initialVelocity, 0, Vector3.Zero);     // 005e5fd8 005b4b50
        Scr_AddEntity(bomb);                                                                    // 005e5fed..005e5ff5
    }

    // ===== server 005b4b50: G_DropBomb(ent, weapon, start, dir, gunVel, target, targetOffset) =====
    // Spawns a missile entity (classname "rocket", eType 4, handler 0xc, svFlags 8) using TR_GRAVITY (6)
    // unless timeToAccelerate > 0, curvature > 0, or a non-ballistic guided missile type overrides it.
    // pos.trDelta is set from gunVel truncated to whole units; angles come from vectoangles(dir).
    // targetOffset is copied as three raw floats into RocketTargetOffset (+0x268), or three zeros if null.
    internal uint G_DropBomb(uint ent, uint weapon, Vector3 start, Vector3 dir, Vector3 gunVel, uint target, Vector3? targetOffset)
    {
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 005b4b70..005b4b7d
        dir = T6RocketMath.NormalizeOrKeep(dir);                                                // 005b4b80..005b4beb
        if (def.guidedMissileType == 3)
        {
            // 005b4bf0..005b4dab: MISSILE_GUIDANCE_JAVELIN tilts up 0.3 and offsets 10 units along shooter's right axis.
            dir.Z += BitConverter.Int32BitsToSingle(0x3e99999a);
            dir = T6RocketMath.NormalizeOrKeep(dir);
            Vector3 shooterAngles = new(
                mem.F32(ent + GE.s_apos + TrajectoryBase),
                mem.F32(ent + GE.s_apos + TrajectoryBase + 4),
                mem.F32(ent + GE.s_apos + TrajectoryBase + 8));
            T6View.AngleVectors(shooterAngles, out _, out Vector3 javelinRight, out _);
            start = new Vector3(
                javelinRight.X * 10.0f + start.X,
                javelinRight.Y * 10.0f + start.Y,
                javelinRight.Z * 10.0f + start.Z);
        }

        uint bolt = G_Spawn();                                                                  // 005b4db0
        sl.Scr_SetString(ref mem.U16(bolt + GE.classname), scr_const["rocket"]);                // 005b4db5..005b4dc4
        mem.U16(bolt + GE.s_eType) = 4;                                                         // 005b4dd1..005b4dd6
        mem.U32(bolt + (uint)GL.entityState_s.weapon) = weapon;                                 // 005b4ddd..005b4de1
        mem.I32(bolt + GrenadeStateLaunchTime) = level_time;                                    // 005b4de7..005b4dec
        uint client = mem.U32(ent + GE.client);                                                 // 005b4def
        if (client != 0)
        {
            mem.I32(bolt + GrenadeStateLaunchTime) += T6GrenadeMath.LaunchDelayForSpeed((float)def.iProjectileSpeed);   // 005b4df8..005b4e33
            mem.U32(bolt + GrenadeStateOwnerClient) = mem.U8(ent + GE.s_clientNum);             // 005b4e36..005b4e3d
        }

        EntHandle_SetEnt(bolt + GE.r_ownerNum, ent);                                            // 005b4e40..005b4e49
        EntHandle_SetEnt(bolt + (uint)GL.gentity_t.parent, ent);                                // 005b4e4e..005b4e57
        mem.I32(bolt + GE.clipmask) = 0x280e893;                                                // 005b4e5c
        mem.U8(bolt + GE.handler) = 0xc;                                                        // 005b4e66
        if (def.impactType is 9 or 10 or 12)
            mem.I32(bolt + GE.clipmask) = 0x280e8b3;                                            // 005b4e6d..005b4e7f

        // 005b4e89 InitRocketTimer: airburst fuse if positive, else projLifetime, truncated to ms, capped at +60000 ms.
        float seconds = mem.F32(bolt + RocketAirburstTime);
        if (!(seconds > 0.0f))
            seconds = def.projLifetime;
        int nextThink = level_time - T6GrenadeMath.Cvttss2si(seconds * -1000.0f);
        if (nextThink > level_time + 0xea60)
            nextThink = level_time + 0xea60;
        mem.I32(bolt + GE.nextthink) = nextThink;

        // 005b4e92..005b4ed1: three raw floats into RocketTargetOffset (+0x268), or three zeros when null.
        WriteVector(bolt + RocketTargetOffset, targetOffset ?? Vector3.Zero);

        mem.I32(bolt + GrenadeTeam) = client != 0 ? mem.I32(client + GCH.ClientStateTeam) : 0;  // 005b4ed1..005b4ef3
        mem.U8(bolt + GE.r_svFlags) = 8;                                                        // 005b4ef3

        uint pos = bolt + GE.s_pos;
        mem.U8(pos) = def.timeToAccelerate > 0.0f ? (byte)1 : (byte)6;                          // 005b4efa..005b4f0b: TR_GRAVITY (6) or TR_INTERPOLATE (1)
        mem.I32(pos + TrajectoryTime) = level_time;                                             // 005b4f4e..005b4f58
        WriteVector(pos + TrajectoryBase, start);                                               // 005b4f5b..005b4f76
        // 005b4f79..005b4fb5: gunVel overwrites trDelta and is truncated to whole units.
        Vector3 delta = new(
            (float)T6GrenadeMath.Cvttss2si(gunVel.X),
            (float)T6GrenadeMath.Cvttss2si(gunVel.Y),
            (float)T6GrenadeMath.Cvttss2si(gunVel.Z));
        WriteVector(pos + TrajectoryDelta, delta);

        SetEntOrigin(bolt, start);                                                              // 005b4fba..005b4fce
        Vector3 angles = T6GrenadeMath.VecToAngles(dir);                                        // 005b4fd4
        G_SetAngle(bolt, [angles.X, angles.Y, angles.Z]);                                       // 005b4fd9..005b5034

        if (def.projectileCurvature > 0.0f)
        {
            // 005b503a..005b518a: random sideways acceleration along right and up.
            mem.U8(pos) = 1;
            T6View.AngleVectors(angles, out _, out Vector3 right, out Vector3 up);
            animHoldrand_ = animHoldrand_ * 0x343fdu + 0x269ec3u;
            uint first = animHoldrand_;
            animHoldrand_ = animHoldrand_ * 0x343fdu + 0x269ec3u;
            float strength = (float)(animHoldrand_ >> 17) * BitConverter.Int32BitsToSingle(0x38000000) * def.projectileCurvature;
            float radians = (float)(first >> 17) * BitConverter.Int32BitsToSingle(0x38000000) * 360.0f * BitConverter.Int32BitsToSingle(0x3c8efa35);
            T6View.SinCos(radians, out float sin, out float cos);
            float cb = cos * strength;
            float sb = sin * strength;
            WriteVector(bolt + RocketCurvatureAccel, new Vector3(
                up.X * sb + right.X * cb,
                up.Y * sb + right.Y * cb,
                up.Z * sb + right.Z * cb));
        }

        if (def.guidedMissileType != 0 && def.guidedMissileType != 4)
        {
            // 005b5197..005b51e9: non-ballistic guided types switch pos/apos to TR_INTERPOLATE (1).
            mem.U8(pos) = 1;
            mem.U8(bolt + GE.s_apos) = 1;
            mem.I32(pos + TrajectoryDuration) = 0;
            if (def.guidedMissileType is 3 or 7)
            {
                mem.U8(pos) = 6;
                mem.I32(pos + TrajectoryTime) = level_time;
                mem.I32(bolt + RocketTargetFlag) = 0;
                mem.I32(bolt + RocketTargetNotTop) = EntityIsScriptTarget(target) ? 0 : 1;
            }
        }
        if (def.guidedMissileType == 4)
        {
            // 005b51e9..005b5207: MISSILE_GUIDANCE_BALLISTIC spins roll at 75 deg/s (TR_LINEAR).
            mem.U8(bolt + GE.s_apos) = 3;
            mem.I32(bolt + GE.s_apos + TrajectoryTime) = level_time;
            mem.F32(bolt + GE.s_apos + TrajectoryDelta + 8) = 75.0f;
        }

        mem.F32(bolt + RocketDestabilizeTime) = (float)def.destabilizeDistance / (float)def.iProjectileSpeed * 1000.0f;   // 005b520c..005b522e
        mem.U32(bolt + GrenadeStateTurretOwner) = 0;                                            // 005b5236
        mem.I32(bolt + GE.flags) |= def.destabilizationRateTime == 0.0f ? 0x20000 : (mem.I32(ent + GE.flags) & 0x20000);   // 005b5239..005b5254
        SV_LinkEntity(bolt);                                                                    // 005b5255
        return bolt;
    }
}
