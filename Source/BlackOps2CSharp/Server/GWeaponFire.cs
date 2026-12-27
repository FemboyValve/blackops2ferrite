using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G5b: the server's weapon firing, from the t6mp image (the client executable is the gameplay arithmetic authority). The entry is
// FireWeapon (t6mp 00504800; recovered ref: g_weapon.cpp 0062bf20), called from ClientEvents for the fire events with the shot
// count; it chooses the weapon for the shot (a charge shot's alt weapon), the muzzle point and direction (G_CalcMuzzlePoints
// 006d82e0), the spread (BG_GetSpreadForWeapon 00402a80) and runs the weapon type's fire routine. The routines themselves are
// ported one by one; those not yet ported are loud traps at their t6mp address.
// ============================================================================

/// <summary>weaponParms (t6mp: forward +0, right +0xc, up +0x18, muzzleTrace +0x24, gunForward +0x30, weapon +0x3c, variant +0x40, def +0x44).</summary>
internal sealed class T6WeaponParms
{
    public Vector3 Forward, Right, Up, MuzzleTrace, GunForward;
    public uint Weapon;
    public T6WeaponVariantDef Variant = null!;
    public T6WeaponDef Def = null!;
}

internal sealed partial class T6ServerGame
{
    // g_weapon.cpp 0062c180 (t6mp 00640110): deploy a mountable weapon onto a ledge / cover surface as a mounted turret.
    internal void DeployWeapon(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        var ps = LoadPlayerState(ent);
        if ((ps.EFlags & 0x300) != 0 || mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStand)) != 0 ||
            ps.GroundEntityNum == 0x3ff || ps.Velocity.Z < 0f)
            return;
        T6WeaponDef weapDef = WeaponDefs.Def(ps.WeaponData);
        if (!weapDef.mountableWeapon)
            return;

        int entNum = mem.I32(ent + GE.s_number);
        Vector3 mountPos = ps.MountPos;
        float mountDir = ps.MountDir;
        float dx = ps.Origin.X - mountPos.X;
        float dy = ps.Origin.Y - mountPos.Y;
        float horizDist = MathF.Sqrt(dx * dx + dy * dy);
        float traceHalfLen = horizDist + 12.0f + 1.0f;                                          // PRONE_WAIST_DIST (12) + 1

        float degToRad = BitConverter.UInt32BitsToSingle(0x3c8efa35);
        float backRad = (mountDir + 180.0f) * degToRad;
        float fwdRad = mountDir * degToRad;
        float backX = MathF.Cos(backRad);
        float backY = MathF.Sin(backRad);
        float fwdX = MathF.Cos(fwdRad);
        float fwdY = MathF.Sin(fwdRad);

        Vector3 traceStart = new(backX * traceHalfLen + mountPos.X, backY * traceHalfLen + mountPos.Y, mountPos.Z);
        Vector3 traceEnd = new(fwdX * traceHalfLen + mountPos.X, fwdY * traceHalfLen + mountPos.Y, mountPos.Z);
        Vector3 smallMins = new(-0.1f, -0.1f, 0.0f);
        Vector3 smallMaxs = new(0.1f, 0.1f, 24.0f);

        bool useLocational = true;
        uint capsuleMask = 0x806833;
        T6Trace trace = G_LocationalTrace(traceStart, traceEnd, entNum, 0x280e833, allowChildren: true);
        if (trace.Fraction <= 0.0f || trace.Fraction >= 1.0f)
        {
            traceStart.Z -= 12.0f;
            traceEnd.Z -= 12.0f;
            useLocational = false;
            capsuleMask = 1;
            trace = DeployTraceCapsule(traceStart, smallMins, smallMaxs, traceEnd, entNum, 1);
            if (trace.Fraction <= 0.0f || trace.Fraction >= 1.0f)
            {
                capsuleMask = 0x40;
                trace = DeployTraceCapsule(traceStart, smallMins, smallMaxs, traceEnd, entNum, 0x40);
            }
        }

        float forwardOffset = 8.0f;                                                             // DCONSTcon_errormessagetime
        Vector3 deployPos;
        if (trace.Fraction <= 0.0f || trace.Fraction >= 1.0f)
        {
            deployPos = new Vector3(fwdX * 4.0f + mountPos.X, fwdY * 4.0f + mountPos.Y, mountPos.Z);
        }
        else
        {
            float segLen = Vector3.Distance(traceStart, traceEnd);
            deployPos = new Vector3(
                fwdX * segLen * trace.Fraction + traceStart.X,
                segLen * trace.Fraction * fwdY + traceStart.Y,
                mountPos.Z);

            if (useLocational)
            {
                trace = G_LocationalTrace(traceEnd, traceStart, entNum, 0x280e833, allowChildren: true);
                if (trace.Fraction <= 0.0f || trace.Fraction >= 1.0f)
                {
                    float extLen = traceHalfLen + 8.0f;
                    traceEnd = new Vector3(extLen * fwdX + mountPos.X, extLen * fwdY + mountPos.Y, mountPos.Z);
                    trace = G_LocationalTrace(traceEnd, traceStart, entNum, 0x280e833, allowChildren: true);
                }
            }
            else
            {
                trace = DeployTraceCapsule(traceEnd, smallMins, smallMaxs, traceStart, entNum, capsuleMask);
            }

            if (trace.Fraction > 0.0f && trace.Fraction < 1.0f)
            {
                float backDist = (1.0f - trace.Fraction) * Vector3.Distance(traceStart, traceEnd);
                float thickX = deployPos.X - (backDist * fwdX + traceStart.X);
                float thickY = deployPos.Y - (backDist * fwdY + traceStart.Y);
                float thickness = MathF.Sqrt(thickX * thickX + thickY * thickY);
                if (thickness < 8.0f)
                {
                    float t = (8.0f - thickness) * BitConverter.UInt32BitsToSingle(0x3e124925);
                    if (t > 1.0f)
                        t = 1.0f;
                    forwardOffset = (1.0f - t) * 8.0f;
                }
            }
        }

        float topOffset = useLocational ? 18.0f : 0.0f;
        Vector3 downStart = new(deployPos.X, deployPos.Y, deployPos.Z + 12.0f + topOffset);
        Vector3 downEnd = new(deployPos.X, deployPos.Y, deployPos.Z - 12.0f);
        deployPos = new Vector3(fwdX * forwardOffset + deployPos.X, fwdY * forwardOffset + deployPos.Y, deployPos.Z);

        bool downHit = false;
        if (useLocational)
        {
            trace = G_LocationalTrace(downStart, downEnd, entNum, 0x280e833, allowChildren: true);
            if (trace.Fraction > 0.0f && trace.Fraction < 1.0f)
                downHit = true;
            else
                downStart.Z -= 18.0f;
        }
        if (!downHit)
        {
            trace = DeployTraceCapsule(downStart, new Vector3(-4.0f, -4.0f, 0.0f), new Vector3(4.0f, 4.0f, 8.0f), downEnd, entNum, 0x41);
            downHit = trace.Fraction > 0.0f && trace.Fraction < 1.0f;
        }
        if (!downHit)
        {
            deployPos = new Vector3(-forwardOffset * fwdX + deployPos.X, -forwardOffset * fwdY + deployPos.Y, deployPos.Z);
            trace = DeployTraceCapsule(downStart, new Vector3(-12.0f, -12.0f, 0.0f), new Vector3(12.0f, 12.0f, 24.0f), downEnd, entNum, 0x41);
            if (trace.Fraction > 0.0f && trace.Fraction < 1.0f)
                deployPos.Z = (downEnd.Z - downStart.Z) * trace.Fraction + downStart.Z;
        }
        else
        {
            deployPos.Z = (downEnd.Z - downStart.Z) * trace.Fraction + downStart.Z;
        }

        float dz = deployPos.Z - mem.F32(ent + GE.s_pos + TrajectoryBase + 8);
        uint turret;
        if (dz <= 40.0f)
        {
            if (dz <= 20.0f)
            {
                turret = SpawnTurretInternal(ScrConstDeployedTurret, deployPos, weapDef.proneMountedWeapdef);
                if (turret == 0)
                    return;
                uint info = mem.U32(turret + (uint)GL.gentity_t.pTurretInfo);
                if (info != 0)
                    mem.I32(info + GL.TurretInfo.stance) = 2;
            }
            else
            {
                turret = SpawnTurretInternal(ScrConstDeployedTurret, deployPos, weapDef.crouchMountedWeapdef);
                if (turret == 0)
                    return;
                uint info = mem.U32(turret + (uint)GL.gentity_t.pTurretInfo);
                if (info != 0)
                    mem.I32(info + GL.TurretInfo.stance) = 1;
            }
        }
        else
        {
            turret = SpawnTurretInternal(ScrConstDeployedTurret, deployPos, weapDef.standMountedWeapdef);
        }

        if (turret != 0)
        {
            if (weapDef.mountedModel != 0)
                G_SetModel(turret, ZoneString(Database.Memory.U32(weapDef.mountedModel)));
            mem.F32(turret + GE.r_currentAngles) = 0.0f;
            mem.F32(turret + GE.r_currentAngles + 4) = mountDir;
            mem.F32(turret + GE.r_currentAngles + 8) = 0.0f;
            mem.F32(turret + GE.s_apos + TrajectoryBase) = 0.0f;
            mem.F32(turret + GE.s_apos + TrajectoryBase + 4) = mountDir;
            mem.F32(turret + GE.s_apos + TrajectoryBase + 8) = 0.0f;
            turret_use(turret, ent, ent);
        }
    }

    T6Trace DeployTraceCapsule(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint mask)
    {
        T6Trace trace = T6CmTrace.StaticHandlerTrace(LevelCollision.Geometry, start, mins, maxs, end, mask);
        SV_TraceCapsuleEntities(start, mins, maxs, end, passEntityNum, mask, ref trace);
        return trace;
    }

    // g_scr_main_mp_part03.cpp 005cee40: SpawnTurretInternal(classname, origin, weaponinfoname).
    uint SpawnTurretInternal(ushort classname, Vector3 origin, string? weaponinfoname)
    {
        if (string.IsNullOrEmpty(weaponinfoname))
            return 0;
        uint self = G_SpawnStaticEntity(TurretEntityFirst, TurretEntityCount, "turret");
        sl.Scr_SetString(ref mem.U16(self + GE.classname), classname);
        mem.F32(self + GE.r_currentOrigin) = origin.X;
        mem.F32(self + GE.r_currentOrigin + 4) = origin.Y;
        mem.F32(self + GE.r_currentOrigin + 8) = origin.Z;
        G_SpawnTurret(self, weaponinfoname, false);
        return self;
    }

    // g_weapon.cpp 0062d500: G_GetPlayerVehicleWeapon(ps) — the vehicle weapon a player in a vehicle seat uses.
    internal uint G_GetPlayerVehicleWeapon(T6PlayerState ps)
    {
        if ((ps.EFlags & 0x4000) == 0 || !DvarBoolOrFalse("player_disableWeaponsOnVehicle"))
            return 0;
        uint client = T6GameMemory.Client(ps.ClientNum);
        short viewlocked = mem.I16(client + GL.playerState_s.viewlocked_entNum);
        uint vehEnt = T6GameMemory.Ent(viewlocked);
        uint veh = mem.U32(vehEnt + (uint)GL.gentity_t.vehicle);
        if (veh == 0)
            return 0;
        uint vdef = VehicleDefs.Def(mem.I16(veh + GL.vehicle_t.defIndex));
        uint gunner = (uint)(ps.VehiclePos - 1);
        if (gunner < 4)
            return (uint)(Database.Memory.U16(vdef + T6.Content.Loader.L.VehicleDef.gunnerWeaponIndex + gunner * 2) & 0xff);
        if (ps.VehiclePos == 0)
        {
            uint w = mem.U32(vehEnt + GL.gentity_t.s + GL.entityState_s.weapon);
            if ((w & 0xff) == 0)
            {
                int driverGun = Database.Memory.I32(vdef + T6.Content.Loader.L.VehicleDef.driverControlledGunPos);
                if (driverGun >= 0 && driverGun < 4)
                    return (uint)(Database.Memory.U16(vdef + T6.Content.Loader.L.VehicleDef.gunnerWeaponIndex + (uint)driverGun * 2) & 0xff);
            }
            return w;
        }
        return 0;
    }

    // g_active.cpp 0056a430, ClientEvents 0x6b: a cooked grenade's fuse has expired in the player's hand.
    internal void CookedGrenadeExplosionEvent(uint ent, uint weapon)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0) return;
        if (LevelI32(GL.level_locals_t.disable_grenade_suicide) == 0)
        {
            mem.I32(ent + GE.health) = 0;
            mem.I32(client + GL.playerState_s.stats) = 0;
            int owner = mem.I32(client + GL.playerState_s.throwBackGrenadeOwner);
            uint attacker = owner == 0x3ff ? ent : T6GameMemory.Ent(owner);
            player_die(ent, attacker, attacker, 100000, owner == 0x3ff ? 0xd : 3, weapon, null, 0, 0);
            return;
        }
        Vector3 start = EntOrigin(ent); start.Z += 40f;
        uint offhand = mem.U32(client + GL.playerState_s.offHandWeapon);
        G_FireGrenade(ent, [start.X, start.Y, start.Z], [0f, 0f, 0f], offhand, BG_GetPlayerWeaponModel(client, offhand),
            false, mem.I32(client + GL.playerState_s.grenadeTimeLeft));
        if (!BG_HasPerk(LoadPlayerState(ent), 0x19))
            G_Damage(ent, ent, ent, null, null, 100000, 0, 0xd, weapon, 0, 0, 0, 0, 0);
    }

    // ===== t6mp 0086a0e0: G_GetWeaponDefBasedOnNumberOfBullets(shotCount, weapon) (server 0062beb0) =====
    // A charge shot weapon with an alt weapon fires the alt weapon of its shot number: one alt step per bullet beyond the first,
    // skipping the steps of a weapon that is already an alt mode.
    internal uint G_GetWeaponDefBasedOnNumberOfBullets(int shotCount, uint weapon)
    {
        if (T6BgWeapons.GetFireType(WeaponDefs, weapon) != 8 || string.IsNullOrEmpty(WeaponDefs.Variant(weapon).szAltWeaponName))
            return weapon;
        for (int steps = shotCount - 1; steps > 0; --steps)
        {
            if (WeaponDefs.Def(weapon).inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
                weapon = T6BgWeapons.GetAltWeapon(WeaponDefs, weapon);
        }
        return weapon;
    }

    internal float DvarFloatOrZero(string name) => Dvar(name) is null ? 0.0f : DvarFloat(name);

    /// <summary>The dvars and session BG_GetSpreadForWeapon reads (t6mp: player_standingViewHeight, tu12_zm_stack_fire_fix,
    /// perk_weapSpreadMultiplier, sSessionModeState).</summary>
    T6SpreadContext SpreadContext() => new(DvarInt("player_standingViewHeight"), WeaponDvarsLive().Tu12ZmStackFireFix,
        DvarFloatOrZero("perk_weapSpreadMultiplier"), SessionModeStateForPmove);

    // ===== t6mp 006d82e0: G_CalcMuzzlePoints(ent, wp, shotCount) (server 0062bcd0) =====
    // The aim angles (gun pitch / yaw of the client, the view roll; a stacked-fire weapon fans its shots by yawing them across
    // the stack fire spread), the forward / right / up of them, and the player's view origin as the muzzle trace point.
    void G_CalcMuzzlePoints(uint ent, T6WeaponParms wp, int shotCount)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            return;
        var ps = LoadPlayerState(ent);
        float pitch = mem.F32(client + (uint)GC.AfterSess(GL.gclient_t.fGunPitch));
        float yaw = mem.F32(client + (uint)GC.AfterSess(GL.gclient_t.fGunYaw));
        float roll = mem.F32(client + (uint)GL.playerState_s.viewangles + 8);
        if (T6BgWeapons.GetFireType(WeaponDefs, wp.Weapon) == 6 && T6BgWeaponsAmmo.GetClipSize(WeaponDefs, WeaponDvarsLive(), wp.Weapon) > 1)
        {
            float spread = T6BgWeaponsSpread.GetStackFireSpread(WeaponDefs, wp.Weapon);
            int clip = T6BgWeaponsAmmo.GetClipSize(WeaponDefs, WeaponDvarsLive(), wp.Weapon);
            float angle;
            if (clip == 2)
                angle = ps.WeaponShotCount == 2 ? spread * 0.5f : spread * -0.5f;
            else
            {
                float shots = (float)(shotCount - 1);
                float half = spread * 0.5f;
                angle = spread / (float)(clip - 1) * shots - half;
                if (WeaponDvarsLive().Tu12ZmStackFireFix)
                {
                    double divisor = (double)(uint)(WeaponDefs.Def(wp.Weapon).stackFire - 1);
                    angle = (float)((double)spread / divisor * (double)shots - (double)half);
                }
            }
            yaw += angle;
        }
        T6View.AngleVectors(new Vector3(pitch, yaw, roll), out wp.Forward, out wp.Right, out wp.Up);
        wp.MuzzleTrace = G_GetPlayerViewOrigin(client);
    }

    // ===== t6zm 0049f600: getweaponmuzzlepoint() (t6mp 0056cea0) =====
    // The entity ("not an entity" otherwise), weaponParms filled from its s.weapon (005dfef0: weapon, variant, def), then
    // G_CalcMuzzlePoints (t6zm 0058d920) with shotCount 1 and the muzzle trace point returned.
    // PORT-DIVERGENCE: for an entity without a client G_CalcMuzzlePoints returns before writing, so retail returns whatever
    // the stack held at weaponParms.muzzleTrace. The authored path hits this on every Zombies game over (end_game kills the
    // zombies with the world as attacker and _zm_spawner::zombie_death_event stores attacker getweaponmuzzlepoint() as the
    // cosmetic damagehit_origin). Stack garbage cannot be reproduced; the port's weaponParms start zeroed, so it returns
    // (0, 0, 0) and logs the case once.
    void GScr_GetWeaponMuzzlePoint(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0049f60e 0061ed00
        uint weapon = mem.U32(ent + (uint)GL.entityState_s.weapon);                             // 0049f615 (ent + 0xe4)
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };   // 0049f621 005dfef0
        if (mem.U32(ent + GE.client) == 0)
            PortOmitted(0x0058d92f, "getweaponmuzzlepoint without a client",
                "G_CalcMuzzlePoints leaves weaponParms.muzzleTrace uninitialized (retail stack); the port returns its zeroed parms");
        G_CalcMuzzlePoints(ent, wp, 1);                                                         // 0049f62e 0058d920
        GscVm.Scr_AddVector(inst, [wp.MuzzleTrace.X, wp.MuzzleTrace.Y, wp.MuzzleTrace.Z]);      // 0049f63a 005b0980
    }

    // ===== t6mp 00504800: FireWeapon(ent, gametime, shotCount) (server 0062bf20) =====
    // The weapon fire event of a client's entity. A player on a turret or vehicle (eFlags 0x300) that is active fires nothing here.
    void FireWeapon(uint ent, int gametime, int shotCount)
    {
        uint client = mem.U32(ent + GE.client);
        var ps = LoadPlayerState(ent);
        if ((ps.EFlags & 0x300) != 0 && mem.U8(ent + (uint)GL.gentity_t.active) != 0)
            return;
        ProfileCombatShot(ent);                                                                 // opt-in combat benchmark only
        uint weapon = G_GetWeaponDefBasedOnNumberOfBullets(shotCount, mem.U32(ent + (uint)GL.entityState_s.weapon));
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["weapon_fired"], 1);

        var wp = new T6WeaponParms
        {
            Variant = WeaponDefs.Variant(weapon),
            Def = WeaponDefs.Def(weapon),
            Weapon = weapon,
        };
        G_CalcMuzzlePoints(ent, wp, shotCount);
        float aimSpreadScale = mem.F32(client + (uint)GC.AfterSess(GL.gclient_t.currentAimSpreadScale));
        T6BgWeaponsSpread.GetSpreadForWeapon(WeaponDefs, WeaponDvarsLive(), ps, wp.Weapon, SpreadContext(), out float minSpread, out float maxSpread);
        float spread = ps.FWeaponPosFrac == 1.0f
            ? (maxSpread - wp.Def.fAdsSpread) * aimSpreadScale + wp.Def.fAdsSpread
            : (maxSpread - minSpread) * aimSpreadScale + minSpread;

        switch (wp.Def.weapType)
        {
            case T6WeapType.WEAPTYPE_BULLET:
                Bullet_Fire(ent, spread, wp, ent, gametime);                                     // 00504930 00653e00 (Server/GBullet.cs)
                return;
            case T6WeapType.WEAPTYPE_GRENADE:
            case T6WeapType.WEAPTYPE_MINE:
                Weapon_Throw_Grenade(ent, weapon, mem.U8(ent + (uint)GL.entityState_s.weaponModel), wp, true);   // 00504a5f 004cdc70 (GProjectile.cs)
                return;
            case T6WeapType.WEAPTYPE_PROJECTILE:
                if (wp.Def.weapClass == 5)
                {
                    Weapon_GrenadeLauncher_Fire(ent, weapon, mem.U8(ent + (uint)GL.entityState_s.weaponModel), wp, true);   // 00504981 004d1850 (GProjectile.cs)
                    return;
                }
                {
                    // 00504993..00504a03: a rocket launcher with a lock (weapLockFlags & 2) fires at the locked entity when it is in use, at
                    // its authored target offset (G_TargetGetOffset 0040caa0); without a lock the
                    // offset is zero. A lock on an entity that is not in use leaves the offset as the stack held it (uninitialised in
                    // retail: zero here).
                    uint target = 0;
                    Vector3 targetOffset = Vector3.Zero;
                    if ((ps.WeapLockFlags & 2) != 0)
                    {
                        uint locked = T6GameMemory.Ent(ps.WeapLockedEntnum);
                        if (mem.U8(locked + GE.r_inuse) != 0)
                        {
                            target = locked;
                            G_TargetGetOffset(target, out targetOffset);
                        }
                    }
                    Weapon_RocketLauncher_Fire(ent, weapon, spread, wp, Vector3.Zero, target, targetOffset, true);   // 005049fe 00652ce0 (GRocket.cs)
                    return;
                }
            case T6WeapType.WEAPTYPE_GAS:
                Weapon_Flamethrower_Fire(ent, wp);                                               // 00504a1b 006aeec0 (g_weapon.cpp 0062b7a0)
                return;
            default:
                throw Com_Error(1, $"\u0015Unknown weapon type {wp.Def.weapType} for {wp.Variant.szInternalName}\n");
        }
    }
    // ===== t6mp 006e2560: BG_PlayerWeaponOverheatUpdate(ps, weapon, delta) (server bg_weapons) =====
    // The held weapon's heat moves by delta: at 100 it is capped and overheating; below 0 it is 0; at or below the weapon's overheat
    // end value, or for a weapon that does not overheat, it is not overheating.
    void PlayerWeaponOverheatUpdate(T6PlayerState ps, uint weapon, float delta)
    {
        var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon)
            ?? throw Trap(0x006e2560, "BG_PlayerWeaponOverheatUpdate: the weapon is not held (retail writes through NULL)");
        float heat = held.HeatPercent + delta;
        held.HeatPercent = heat;
        if (!(heat < 100.0f))
        {
            held.HeatPercent = 100.0f;
            held.OverHeating = true;
        }
        if (0.0f > held.HeatPercent)
            held.HeatPercent = 0.0f;
        T6WeaponDef def = WeaponDefs.Def(weapon);
        if (!(def.overheatEndVal < held.HeatPercent))
            held.OverHeating = false;
        if (def.overheatWeapon == 0)
            held.OverHeating = false;
    }

    // ===== t6mp 005ca6b0: Weapon_Overheat_Update(ent) (server 0062b300) =====
    // Every held weapon's heat for this frame: the weapon being fired heats at its overheat rate, every other (or any while the
    // weapon cools while firing, or the player is under water) cools at its cooldown rate. A player on a turret or a vehicle gun
    // takes the turret's / vehicle's heat instead (neither is ported: loud traps).
    void Weapon_Overheat_Update(uint ent)
    {
        int dt = level_time - LevelI32(GL.level_locals_t.previousTime);
        if (dt < 0)
            dt = 0;
        uint client = mem.U32(ent + GE.client);
        var ps = LoadPlayerState(ent);
        int start = 0;
        if ((ps.WeaponData & 0xff) != 0)
        {
            int found = T6BgWeaponsAmmo.FindHeld(ps, ps.WeaponData);
            if (found > 0)
                start = found;
        }
        int i = start;
        do
        {
            uint w = ps.HeldWeapons[i].Weapon;
            if ((w & 0xff) != 0)
            {
                T6WeaponDef def = WeaponDefs.Def(w);
                int state = ps.Weaponstate;
                bool firing = (state == 6 || state == 0x28) && ps.WeaponData == w;
                if (firing && ps.Waterlevel < 4)
                    PlayerWeaponOverheatUpdate(ps, w, (float)dt * def.overheatRate * 0.001f);
                if (!(firing && !def.coolWhileFiring && ps.Waterlevel < 4))
                    PlayerWeaponOverheatUpdate(ps, w, -((float)dt * def.cooldownRate * 0.001f));
            }
            i = (i + 1) % 15;
        } while (i != start);
        StorePlayerState(ent, ps);

        if ((ps.EFlags & 0x300) != 0)
        {
            // 005ca7f6..005ca88d: the turret is the view-locked entity; while it fires (s.lerp.eFlags 0x40) it heats at its
            // weapon's overheat rate; at 100 it is capped and, for an overheat weapon, overheating. Nothing else for a turret user.
            uint turret = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
            T6WeaponDef turretDef = WeaponDefs.Def(mem.U32(turret + GL.gentity_t.s + GL.entityState_s.weapon));
            if ((mem.U8(turret + GE.s_eFlags) & 0x40) == 0)
                return;
            uint info = mem.U32(turret + (uint)GL.gentity_t.pTurretInfo);
            mem.F32(info + GL.TurretInfo.heatVal) = (float)dt * turretDef.overheatRate * 0.001f + mem.F32(info + GL.TurretInfo.heatVal);
            if (mem.F32(info + GL.TurretInfo.heatVal) >= 100.0f)
            {
                if (turretDef.overheatWeapon != 0)
                    mem.U8(info + GL.TurretInfo.overheating) = 1;
                mem.F32(info + GL.TurretInfo.heatVal) = 100.0f;
            }
            return;
        }
        if ((ps.EFlags & 0x4000) != 0 && DvarBoolOrFalse("player_disableWeaponsOnVehicle"))
        {
            // g_weapon.cpp 0062b300 (t6mp 005ca88e): a player on a vehicle gunner seat copies the gunner turret's heat.
            short viewlocked = mem.I16(client + GL.playerState_s.viewlocked_entNum);
            uint vehEnt = T6GameMemory.Ent(viewlocked);
            uint veh = mem.U32(vehEnt + (uint)GL.gentity_t.vehicle);
            if (veh != 0)
            {
                uint gunner = (uint)(ps.VehiclePos - 1);
                uint vehWeapon = 0;
                if (gunner < 4)
                {
                    uint vdef = VehicleDefs.Def(mem.I16(veh + GL.vehicle_t.defIndex));
                    vehWeapon = (uint)(Database.Memory.U16(vdef + T6.Content.Loader.L.VehicleDef.gunnerWeaponIndex + gunner * 2) & 0xff);
                }
                if ((vehWeapon & 0xff) != 0 && WeaponDefs.Def(vehWeapon).overheatWeapon != 0)
                {
                    var held = T6BgWeaponsPs.GetHeldWeapon(ps, vehWeapon);
                    if (held is not null)
                    {
                        uint turret = VehGunnerTurret(veh, (int)gunner);
                        held.OverHeating = mem.I32(turret + GL.VehicleTurret.overheating) != 0;
                        held.HeatPercent = mem.F32(turret + GL.VehicleTurret.heatVal);
                        StorePlayerState(ent, ps);
                    }
                }
            }
        }
    }

    const int MaxServerFlameSources = 0x24;
    const int MaxFlameSourceEntities = 0x3fe;

    readonly struct FlameWeaponConfig
    {
        public readonly bool IsFiring;
        public readonly bool FireWhileIdle;
        public readonly Vector3 Origin;
        public readonly Vector3 Angle;
        public readonly Vector3 EntityOrigin;
        public readonly uint FlameTablePtr;
        public readonly int Damage;
        public readonly float DamageDuration;
        public readonly float DamageInterval;

        public FlameWeaponConfig(bool isFiring, bool fireWhileIdle, Vector3 origin, Vector3 angle, Vector3 entityOrigin,
            uint flameTablePtr, int damage, float damageDuration, float damageInterval)
        {
            IsFiring = isFiring;
            FireWhileIdle = fireWhileIdle;
            Origin = origin;
            Angle = angle;
            EntityOrigin = entityOrigin;
            FlameTablePtr = flameTablePtr;
            Damage = damage;
            DamageDuration = damageDuration;
            DamageInterval = damageInterval;
        }
    }

    sealed class ServerFlameSource
    {
        public bool InUse;
        public int EntityNum;
        public bool IsFiring;
        public Vector3 Origin;
        public Vector3 Angle;
        public Vector3 EntityOrigin;
        public int LastUsedTime;
    }

    ServerFlameSource[]? svFlameSources_;
    byte[]? svFlameSourceLookup_;

    bool FlameSystemEnabled() =>
        Dvar("flame_system_enabled") is not null && DvarBool("flame_system_enabled");

    // ===== flame_system.cpp 0076bbd0: SV_Flame_Update_Source(entityNum, weaponConfig, time) =====
    void SV_Flame_Update_Source(int entityNum, in FlameWeaponConfig weaponConfig, int time)
    {
        if (!FlameSystemEnabled())
            return;
        if ((uint)entityNum >= MaxFlameSourceEntities)
            return;
        svFlameSources_ ??= new ServerFlameSource[MaxServerFlameSources];
        svFlameSourceLookup_ ??= new byte[MaxFlameSourceEntities];

        ServerFlameSource? source = null;
        byte slot = svFlameSourceLookup_[entityNum];
        if (slot != 0)
            source = svFlameSources_[slot - 1];
        if (source is null)
        {
            for (int i = 0; i < MaxServerFlameSources; ++i)
            {
                var candidate = svFlameSources_[i] ??= new ServerFlameSource();
                if (!candidate.InUse)
                {
                    candidate.EntityNum = entityNum;
                    candidate.InUse = true;
                    svFlameSourceLookup_[entityNum] = (byte)(i + 1);
                    SV_Flame_Update_Source_Internal(candidate, weaponConfig, time);
                    return;
                }
            }
        }
        if (source is not null)
            SV_Flame_Update_Source_Internal(source, weaponConfig, time);
    }

    // ===== flame_system.cpp 0076bb10: SV_Flame_Update_Source_Internal(source, weaponConfig, time) =====
    void SV_Flame_Update_Source_Internal(ServerFlameSource source, in FlameWeaponConfig weaponConfig, int time)
    {
        if (!FlameSystemEnabled())
            return;
        if (weaponConfig.IsFiring || weaponConfig.FireWhileIdle)
        {
            source.Origin = weaponConfig.Origin;
            source.Angle = weaponConfig.Angle;
            source.EntityOrigin = weaponConfig.EntityOrigin;
            source.LastUsedTime = time;
        }
        source.IsFiring = weaponConfig.IsFiring;
    }

    void FlameUpdateFromWeaponParms(uint ent, T6WeaponParms wp, bool isFiring)
    {
        Span<float> axis =
        [
            wp.Forward.X, wp.Forward.Y, wp.Forward.Z,
            wp.Right.X, wp.Right.Y, wp.Right.Z,
            wp.Up.X, wp.Up.Y, wp.Up.Z,
        ];
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        var entityOrigin = new Vector3(
            mem.F32(ent + GE.r_currentOrigin),
            mem.F32(ent + GE.r_currentOrigin + 4),
            mem.F32(ent + GE.r_currentOrigin + 8));
        var config = new FlameWeaponConfig(
            isFiring: isFiring,
            fireWhileIdle: false,
            origin: wp.MuzzleTrace,
            angle: new Vector3(angles[0], angles[1], angles[2]),
            entityOrigin: entityOrigin,
            flameTablePtr: wp.Def.flameTableThirdPersonPtr,
            damage: wp.Def.damage[0],
            damageDuration: wp.Def.damageDuration,
            damageInterval: wp.Def.damageInterval);
        SV_Flame_Update_Source(mem.I32(ent + GE.s_number), config, level_time);
    }

    // ===== t6mp 006aeec0: Weapon_Flamethrower_Fire(ent, wp) (g_weapon.cpp 0062b7a0) =====
    // No-op while flame_system_enabled is false (retail default). When enabled, marks non-client firing flag (s.lerp.eFlags |= 0x40),
    // computes muzzle angles from weaponParms axis, and updates the entity's server flame source.
    internal void Weapon_Flamethrower_Fire(uint ent, T6WeaponParms wp)
    {
        if (!FlameSystemEnabled())
            return;
        bool isFiring = true;
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
        {
            mem.I32(ent + GE.s_eFlags) |= 0x40;
        }
        else
        {
            uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
            if ((eFlags & 0x40) == 0 || (eFlags & 0x300) != 0)
                isFiring = false;
        }
        FlameUpdateFromWeaponParms(ent, wp, isFiring);
    }

    // ===== t6mp 004d9fa0: Weapon_Flamethrower_Update(ent, wp) (g_weapon.cpp 0062b5e0) =====
    // No-op while flame_system_enabled is false (retail default). When enabled, checks player/entity firing state and updates
    // the entity's server flame source.
    void Weapon_Flamethrower_Update(uint ent, T6WeaponParms wp)
    {
        if (!FlameSystemEnabled())
            return;
        bool isFiring = true;
        if (mem.I32(ent + GE.s_number) < 0x12)
        {
            uint client = mem.U32(ent + GE.client);
            uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
            int waterlevel = mem.I32(client + GL.playerState_s.waterlevel);
            if ((eFlags & 0x40) == 0 || (eFlags & 0x300) != 0 || waterlevel > 3)
                isFiring = false;
        }
        else
        {
            isFiring = ((mem.U32(ent + GE.s_eFlags) >> 6) & 1) != 0;
        }
        FlameUpdateFromWeaponParms(ent, wp, isFiring);
    }

    // ===== t6mp 00830ee0: G_UpdateWeapons(ent) (server 005a4f00) =====
    // G_RunFrame's per-client weapon pass: a spectator does nothing; the current weapon of a client (or of a vehicle entity) of the
    // gas class / type updates its flame source from the muzzle; a client's held weapons then heat / cool.
    void G_UpdateWeapons(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint weapon;
        if (client != 0)
        {
            if (mem.I32(client + (uint)GC.sess_sessionState) == SESS_STATE_SPECTATOR)
                return;
            weapon = mem.U32(client + (uint)GL.playerState_s.weapon);
        }
        else
        {
            if (mem.U32(ent + (uint)GL.gentity_t.vehicle) == 0)
                return;
            weapon = mem.U32(ent + (uint)GL.entityState_s.weapon);
        }
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };
        if (wp.Def.weapClass == 9 || wp.Def.weapType == T6WeapType.WEAPTYPE_GAS)
        {
            G_CalcMuzzlePoints(ent, wp, 0);
            Weapon_Flamethrower_Update(ent, wp);
        }
        if (mem.U32(ent + GE.client) != 0)
            Weapon_Overheat_Update(ent);
    }
}
