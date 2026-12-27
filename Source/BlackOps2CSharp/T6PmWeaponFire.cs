using System.Numerics;

namespace T6.Game;

// PM_Weapon: firing, charge shot, continuous fire, planting, detonation.

internal sealed partial class T6PmWeapon
{
    // ===== BG_PlayerWeaponOverheating (server 0x00864f40) =====
    // Not overheating unless the weapon overheats; the held weapon of the weapon given (a multiplayer session looks at ps.weapon).
    bool PlayerWeaponOverheating(T6Pmove pm, uint weapon) => WeaponOverheating(pm.SessionModeState, pm.Ps, weapon);

    /// <summary>BG_PlayerWeaponOverheating(ps, weapon) with the session mode (sSessionModeState).</summary>
    public bool WeaponOverheating(uint sessionMode, T6PlayerState ps, uint weapon)
    {
        if (Def(weapon).overheatWeapon != 0)
        {
            if ((sessionMode & 0x10) == 0)
                weapon = ps.WeaponData;
            var held = (weapon != 0 && (weapon & 0xff) != 0) ? T6BgWeaponsPs.GetHeldWeapon(ps, weapon) : null;
            if (held != null && (held.OverHeating || 100.0f <= held.HeatPercent))
                return true;
        }
        return false;
    }

    /// <summary>The ps.weapon form PmoveSingle asks (BG_PlayerWeaponOverheating(ps, ps->weapon)).</summary>
    public bool WeaponOverheating(uint sessionMode, T6PlayerState ps) => WeaponOverheating(sessionMode, ps, ps.WeaponData);

    // ---- the weapon predicates PmoveSingle asks of the playerState (T6PmoveHost's hooks forward here) ----

    /// <summary>BG_GetOverlayReticle(ps->weapon) != NONE &amp;&amp; fWeaponPosFrac &gt;= 1: fully scoped, so the move scales are not ADS-reduced.</summary>
    public bool OverlayReticleBlocksMove(T6PlayerState ps) =>
        T6BgWeapons.GetOverlayReticle(defs, ps.WeaponData) != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE && 1.0f <= ps.FWeaponPosFrac;

    /// <summary>PM_WeaponAmmoAvailable(ps) != 0.</summary>
    public bool WeaponAmmoAvailable(T6PlayerState ps) => T6BgWeaponsAmmo.WeaponAmmoAvailable(defs, ps) != 0;

    /// <summary>BG_IsDualWield(weapon).</summary>
    public bool IsDualWieldWeapon(uint weapon) => IsDualWield(weapon);

    /// <summary>BG_GetDualWieldWeapon(weapon).</summary>
    public uint DualWieldPartner(uint weapon) => DualWieldWeapon(weapon);

    /// <summary>weapDef->unlimitedAmmo.</summary>
    public bool UnlimitedAmmo(uint weapon) => Def(weapon).unlimitedAmmo;

    /// <summary>player_disableWeaponsOnVehicle.</summary>
    public bool DisableWeaponsOnVehicle => dvars.PlayerDisableWeaponsOnVehicle;

    // ===== PM_Weapon_ShouldBeFiring (server 0x00868cb0) =====
    int ShouldBeFiring(T6Pmove pm, int delayedAction, bool testOnly, bool runLeftGun)
    {
        var ps = pm.Ps;
        if ((ps.EFlags2 & 0x10000000) != 0)
            return 0;
        if (ps.VehicleStateEntity != 0x3ff)
            return 0;
        var def = Def(ps.WeaponData);
        if (def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
            return 0;
        bool firing = Down(pm.Cmd, GetWeaponFireButton(ps.WeaponData, pm, runLeftGun));
        if (def.freezeMovementWhenFiring && ps.GroundEntityNum == 0x3ff)
            firing = false;
        if (def.bCanUseInVehicle)
            firing = false;
        bool pending = delayedAction != 0 || BurstFirePending(ps);
        if (FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_MINIGUN)
            firing = firing && !(ps.WeaponSpinLerp < 1.0f);
        if (FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
            firing = ShouldFireChargeShotWeapon(ps, pm);
        if (def.bBoltAction && def.iShotsBeforeRechamber != 0 && T6BgWeaponsPs.PlayerWeaponNeedsRechambered(ps, ps.WeaponData))
        {
            firing = false;
            pending = false;
        }
        bool overheated = dvars.Tu12ZmStopFiringWhenOverheated && PlayerWeaponOverheating(pm, ps.WeaponData);
        if (!overheated && (firing || pending))
            return 1;
        if (!testOnly)
        {
            if (runLeftGun && def.bDualWield)
            {
                if (ps.WeaponstateLeft == 6)
                    ContinueWeaponAnim(ps, 0, 1);
                ps.WeaponstateLeft = 0;
                return 0;
            }
            if (ps.Weaponstate == 6)
            {
                if (!MantleWeaponEquipped(pm))
                    ContinueWeaponAnim(ps, 0, 0);
            }
            ps.Weaponstate = 0;
        }
        return 0;
    }

    // ===== PM_Weapon_StartFiring (server 0x00868f90) =====
    internal void StartFiring(T6Pmove pm, T6Pml pml, int delayedAction)
    {
        var ps = pm.Ps;
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        ref int delay = ref RunningDelay(ps);
        ref uint shotCount = ref (ps.BRunLeftGun ? ref ps.WeaponShotCountLeft : ref ps.WeaponShotCount);
        uint weapon = RunningWeapon(ps);
        var variant = Variant(weapon);
        var def = Def(weapon);
        if (state != 6)
            ps.IntroShotsFired = 0;
        bool announce = true;
        if (def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE)
        {
            if (delayedAction == 0)
            {
                if (T6BgWeaponsAmmo.WeaponAmmoAvailable(defs, ps) != 0)
                {
                    ps.GrenadeTimeLeft = def.fuseTime;
                    SetAnimBoth(ps, 0x29);
                    AddEvent(ps, T6Event.EV_PULLBACK_WEAPON, unchecked((int)ps.WeaponData));
                }
                ps.WeaponDelay = def.iHoldFireTime;
                ps.WeaponTime = 0;
                announce = false;
            }
        }
        else
        {
            int fireTime;
            if (CheckIfLastShot(ps, weapon) && (fireTime = def.iLastFireTime) != 0)
                time = fireTime;
            else if (def.iIntroFireLength == 0 || !T6BgWeaponsPs.CheckIfIntroShot(defs, ps, weapon))
                time = T6BgWeapons.GetFireTime(defs, weapon);
            else
                time = def.iIntroFireTime;
            if (def.bBoltAction && def.iShotsBeforeRechamber == 0)
                T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, true);
            if (state != 6 && state != 0x28)
            {
                delay = def.iFireDelay;
                int kick;
                if (ps.FWeaponPosFrac < 1.0f)
                    kick = T6BgWeapons.GetFireTime(defs, weapon) * def.hipGunKickReducedKickBullets;
                else
                    kick = T6BgWeapons.GetFireTime(defs, weapon) * def.adsGunKickReducedKickBullets;
                ps.WeaponRestrictKickTime = kick + def.iFireDelay;
            }
            if (def.adsFireOnly && FireType(weapon) != T6FireType.WEAPON_FIRETYPE_MINIGUN)
            {
                var (scaleIn, _) = T6BgWeapons.GetADSTransTimeScales(defs, weapon);
                int adsDelay = T6PmoveMath.Cvttss2si(1.0f / (variant.fOOPosAnimLength[0] / scaleIn) * (1.0f - ps.FWeaponPosFrac));
                delay = Math.Max(delay, adsDelay);
            }
            if (def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_TVGUIDED)
                ps.WeapFlags |= T6WeapFlag.TvGuidedInFlight;
            // server 008691a7..008691e3: a shellshock whose parameters affect the animation (bg_shellshockParms[
            // ps->shellshockIndex].animation.affect, +0x1d8) or a view height in transition skips ANIM_ET_FIREWEAPON.
            if (((ps.PmFlags & 0x10000) != 0 && host.ShellshockAffectsAnimation(ps.ShellshockIndex)) ||
                ps.ViewHeightCurrent != (float)ps.ViewHeightTarget)
                announce = false;
        }
        if (announce)
            host.AnimScriptEvent(pm, pml, T6AnimEvent.FireWeapon, 0, 1);
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
        if (state < 0x27 || 0x29 < state)
            state = 6;
        if (def.bBoltAction && def.iShotsBeforeRechamber != 0)
        {
            if (FireType(weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
                ps.ShotsFiredFromChamber += ps.ChargeShotLevel;
            else
                ps.ShotsFiredFromChamber += 1;
            if ((uint)def.iShotsBeforeRechamber <= ps.ShotsFiredFromChamber)
                T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, true);
        }
        if (delay == 0 && FireType(weapon) != T6FireType.WEAPON_FIRETYPE_FULLAUTO)
        {
            shotCount += 1;
            if (7 < shotCount)
                shotCount = 7;
        }
    }

    // ===== PM_Weapon_FireWeapon (server 0x00869cf0) =====
    void FireWeapon(T6Pmove pm, T6Pml pml, int delayedAction)
    {
        var ps = pm.Ps;
        var def = Def(ps.WeaponData);
        ref uint shotCount = ref (ps.BRunLeftGun ? ref ps.WeaponShotCountLeft : ref ps.WeaponShotCount);
        if (3 < ps.Waterlevel)
            return;
        if (def.weapType == T6WeapType.WEAPTYPE_MELEE)
            return;
        if (def.weapType == T6WeapType.WEAPTYPE_MINE)
        {
            var start = new Vector3(ps.Origin.X, ps.Origin.Y, ps.Origin.Z + 10.0f);
            var end = new Vector3(ps.Origin.X, ps.Origin.Y, ps.Origin.Z - 50.0f);
            uint surface = TracePointDown(start, end, 0x831, out _, out _) & 0x3f00000;
            if (surface != 0x600000 && surface != 0x800000 && surface != 0xa00000 && surface != 0xe00000 &&
                surface != 0x1200000 && surface != 0x1300000)
                return;
        }
        if (def.weapType == T6WeapType.WEAPTYPE_GRENADE && !WeaponAllowPlant(pm, ps.WeaponData, false))
        {
            ps.WeaponTime = 500;
            AddEvent(ps, T6Event.EV_CANNOTPLANT);
            return;
        }
        if (def.overheatWeapon != 0 && PlayerWeaponOverheating(pm, ps.WeaponData))
            return;
        if (def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_TVGUIDED && ps.GroundEntityNum == 0x3ff)
            return;
        if (!def.unlimitedAmmo && CheckFiringAmmo(pm, pml) == 0)
            return;
        if (FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
        {
            ps.WeapFlags &= ~T6WeapFlag.Charging;
            ps.ChargeShotTimer = 0;
        }
        StartFiring(pm, pml, delayedAction);
        if (ps.WeaponDelay != 0 && !ps.BRunLeftGun)
            return;
        if (ps.WeaponDelayLeft != 0 && ps.BRunLeftGun)
            return;
        ps.WeapFlags &= ~T6WeapFlag.TriggerPullPendingRight;
        ps.WeapFlags &= ~T6WeapFlag.TriggerPullPendingLeft;
        if (def.requireLockonToFire)
        {
            int lockFlags = ps.WeapLockFlags;
            if ((lockFlags & 2) == 0)
            {
                AddEvent(ps, T6Event.EV_LOCKON_REQUIRED_HINT);
                return;
            }
            if ((lockFlags & 0x10) != 0)
            {
                AddEvent(ps, T6Event.EV_TARGET_TOO_CLOSE_HINT);
                return;
            }
            if ((lockFlags & 0x20) != 0)
            {
                AddEvent(ps, T6Event.EV_TARGET_NOT_ENOUGH_CLEARANCE);
                return;
            }
        }
        if (Bit(pm.Cmd.ButtonBits1, 0x19))
        {
            Jam(ps);
            return;
        }
        if (T6BgWeaponsAmmo.WeaponAmmoAvailable(defs, ps) != 0 && !def.fuelTankWeapon)
        {
            uint mounted = ps.EFlags & 0x300;
            if (mounted == 0 && ps.BRunLeftGun && IsDualWield(ps.WeaponData))
            {
                uint leftWeapon = DualWieldWeapon(ps.WeaponData);
                if (FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
                    T6BgWeaponsAmmo.WeaponUseAmmo(defs, ps, leftWeapon, GetAmmoRequired(pm));
                else
                    T6BgWeaponsAmmo.WeaponUseAmmo(defs, ps, leftWeapon, 1);
            }
            else if (mounted == 0)
            {
                int amount = FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT ? GetAmmoRequired(pm) : 1;
                if (T6BgWeaponsAmmo.WeaponUseAmmo(defs, ps, ps.WeaponData, amount) == 0)
                    ps.EFlags2 |= 0x400;
            }
        }
        if (def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE)
            ps.WeaponTime = T6BgWeapons.GetFireTime(defs, ps.WeaponData);
        ps.IntroShotsFired += 1;
        int intro = ps.IntroShotsFired;
        if (intro < 0xfa)
        {
            if (intro < 1)
                intro = 0;
        }
        else
            intro = 0xfa;
        ps.IntroShotsFired = intro;
        if (ps.Weaponstate < 0x27 || 0x29 < ps.Weaponstate)
            SetFPSFireAnim(ps);
        if (def.guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_TVGUIDED)
            ps.WeapFlags |= T6WeapFlag.TvGuidedFired;
        uint shots = shotCount;
        if (FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
            shots = ps.ChargeShotLevel;
        bool left = ps.BRunLeftGun;
        if (!T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps))
            AddEvent(ps, left ? T6Event.EV_FIRE_WEAPON_LEFT : T6Event.EV_FIRE_WEAPON, unchecked((int)shots));
        else
            AddEvent(ps, left ? T6Event.EV_FIRE_WEAPON_LASTSHOT_LEFT : T6Event.EV_FIRE_WEAPON_LASTSHOT, unchecked((int)shots));
        HoldBreathFire(pm, ps);
        AddFiringAimSpreadScale(ps);
        SwitchWeaponsIfEmpty(ps);
    }

    // ===== PM_Weapon_CheckFiringAmmo (server 0x00869400) =====
    int CheckFiringAmmo(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        ref int time = ref RunningTime(ps);
        int needed = FireType(weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT ? GetAmmoRequired(pm) : 1;
        if (needed <= T6BgWeaponsAmmo.WeaponAmmoAvailable(defs, ps))
            return 1;
        int poolSlot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon));
        int pool = poolSlot < 0 ? 0 : ps.AmmoNotInClip[poolSlot];
        if (!def.bNoADSAutoReload || ps.FWeaponPosFrac != 1.0f)
        {
            bool begin = false;
            if (def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE)
            {
                if (needed <= pool)
                    begin = true;
            }
            else
            {
                if (needed <= pool)
                    begin = true;
                else
                    AddEvent(ps, ps.BRunLeftGun ? T6Event.EV_NOAMMO_LEFT : T6Event.EV_NOAMMO);
            }
            if (begin)
            {
                BeginWeaponReload(pm, pml);
                return 0;
            }
        }
        if (!MantleWeaponEquipped(pm))
        {
            T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, false);
            ContinueWeaponAnim(ps, 0, ps.BRunLeftGun ? 1 : 0);
            if (def.weapType != T6WeapType.WEAPTYPE_GRENADE && def.weapType != T6WeapType.WEAPTYPE_MINE)
                time += 500;
        }
        return 0;
    }

    // ===== PM_Weapon_GetAmmoRequired (server 0x00869370) =====
    int GetAmmoRequired(T6Pmove pm)
    {
        var ps = pm.Ps;
        if ((pm.SessionModeState & 0x10) != 0 && dvars.Tu14BgChargeShotExponentialAmmoPerChargeLevel)
        {
            uint level = ps.ChargeShotLevel;
            if (level == 0)
                return 1;
            int sum = 0, i = 0;
            if (0 < (int)level)
            {
                do
                {
                    sum = sum + 1 + i;
                    ++i;
                } while (i < (int)level);
                return sum;
            }
            return 0;
        }
        if (dvars.BgChargeShotUseOneAmmoForMultipleBullets)
            return 1;
        return unchecked((int)ps.ChargeShotLevel);
    }

    // ===== PM_Weapon_AddFiringAimSpreadScale (server 0x008696e0) =====
    void AddFiringAimSpreadScale(T6PlayerState ps)
    {
        if (ps.FWeaponPosFrac != 1.0f)
        {
            float spread = Def(ps.WeaponData).fHipSpreadFireAdd * 255.0f + ps.AimSpreadScale;
            ps.AimSpreadScale = spread;
            if (255.0f < spread)
                ps.AimSpreadScale = 255.0f;
        }
    }

    // ===== PM_Weapon_Jam (server 0x008695d0) =====
    void Jam(T6PlayerState ps)
    {
        ps.Weaponstate = 0x37;
        ps.WeaponTime = 2000;
        ps.WeaponDelay = 2000;
        if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x37);
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
        AddEvent(ps, T6Event.EV_JAM_WEAPON);
    }

    // ===== PM_Weapon_SetFPSFireAnim (server 0x00869650) =====
    void SetFPSFireAnim(T6PlayerState ps)
    {
        int anim = ps.WeapAnim;
        if ((anim & 0xfffffbff) != 0x36)
        {
            float frac = ps.FWeaponPosFrac;
            bool empty = T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps);
            int fireAnim;
            if (frac <= 0.75f)
                fireAnim = (empty ? 2 : 0) + 2;
            else
                fireAnim = (empty ? 1 : 0) + 7;
            if (ps.PmType < 10)
            {
                if (ps.BRunLeftGun)
                {
                    ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, fireAnim);
                    return;
                }
                ps.WeapAnim = ToggleAnim(anim, fireAnim);
            }
        }
    }

    // ===== PM_Weapon_IsHoldingGrenade (server 0x00869740) =====
    bool IsHoldingGrenade(T6Pmove pm)
    {
        uint index = pm.Ps.WeaponData & 0xff;
        if (index != 0)
        {
            var def = Def(pm.Ps.WeaponData);
            if ((def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE) && !def.holdButtonToThrow)
            {
                if (Down(pm.Cmd, GetWeaponFireButton(pm.Ps.WeaponData, pm, false)))
                    return true;
            }
        }
        return false;
    }

    // ===== PM_Weapon_CheckFriendlyFire (server 0x0086a210) =====
    int CheckFriendlyFire(T6Pmove pm)
    {
        var ps = pm.Ps;
        if ((pm.SessionModeState & 0x10) == 0)
            return 0;
        int type = Def(ps.WeaponData).weapType;
        if ((ps.WeapFlags & T6WeapFlag.FriendlyFireOverride) == 0 && type != T6WeapType.WEAPTYPE_GRENADE &&
            type != T6WeapType.WEAPTYPE_MINE && (ps.WeapFlags & T6WeapFlag.FriendlyInSights) != 0 &&
            (ps.EFlags2 & 0x200) == 0)
        {
            ps.GrenadeTimeLeft = 0;
            return 1;
        }
        return 0;
    }

    // ===== BG_CheckIfLastShot (server 0x00868ef0) =====
    bool CheckIfLastShot(T6PlayerState ps, uint weapon)
    {
        int clip = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        switch (FireType(weapon))
        {
            case T6FireType.WEAPON_FIRETYPE_BURSTFIRE2:
                return clip < 3;
            case T6FireType.WEAPON_FIRETYPE_BURSTFIRE3:
                return clip < 4;
            case T6FireType.WEAPON_FIRETYPE_BURSTFIRE4:
                return clip < 5;
            case T6FireType.WEAPON_FIRETYPE_BURSTFIRE5:
                return clip < 6;
            default:
                return clip < 2;
        }
    }

    // ===== PM_Weapon_CheckForContinuousFire (server 0x0086ce90) =====
    void CheckForContinuousFire(T6Pmove pm, int delayedAction)
    {
        var ps = pm.Ps;
        if ((pm.Cmd.WeaponData & 0xff) == 0)
            return;
        var def = Def(ps.WeaponData);
        if (!def.bContinuousFire || ps.Waterlevel >= 4)
            return;
        int s = ps.Weaponstate;
        if (s == 6 || s == 7 || s == 8 || T6WeaponStates.IsMelee(s) || T6WeaponStates.IsRaiseOrDrop(s) ||
            T6WeaponStates.IsOffhand(s) || T6WeaponStates.IsRiotshield(s) || T6WeaponStates.IsDtp(s) || s == 0x23)
            return;
        int shouldFire = ShouldBeFiring(pm, delayedAction, true, ps.BRunLeftGun);
        if ((def.overheatWeapon != 0 && PlayerWeaponOverheating(pm, ps.WeaponData)) || shouldFire == 0)
        {
            if (ps.Weaponstate == 0x27 || ps.Weaponstate == 0x28)
                ContinuousFireStateOut(ps);
        }
        else if (ps.Weaponstate < 0x27 || 0x29 < ps.Weaponstate)
            ContinuousFireStateIn(ps);
    }

    // ===== ContinuousFire_State_In / _Loop / _Out (server 0x0086c760 / 0x0086c7b0 / 0x0086c7e0) =====
    void ContinuousFireStateIn(T6PlayerState ps)
    {
        ps.Weaponstate = 0x27;
        ps.WeaponTime = Def(ps.WeaponData).contFireInTime;
        ps.WeaponDelay = 0;
        SetAnim(ps, 0x26);
    }

    static void ContinuousFireStateLoop(T6PlayerState ps)
    {
        ps.Weaponstate = 0x28;
        ps.WeaponTime = 0;
        ps.WeaponDelay = 0;
        SetAnim(ps, 0x27);
    }

    void ContinuousFireStateOut(T6PlayerState ps)
    {
        ps.Weaponstate = 0x29;
        ps.WeaponTime = Def(ps.WeaponData).contFireOutTime;
        ps.WeaponDelay = 0;
        SetAnim(ps, 0x28);
    }

    // ===== ResetChargeShotWeapon (server 0x00863af0) =====
    static void ResetChargeShotWeapon(T6PlayerState ps) => ClearCharge(ps);

    // ===== ShouldFireChargeShotWeapon (server 0x00863ff0) =====
    bool ShouldFireChargeShotWeapon(T6PlayerState ps, T6Pmove pm)
    {
        bool fireWhenMax = dvars.BgChargeShotFireWhenQueueReachesMax;
        uint maxBullets = unchecked((uint)dvars.BgChargeShotMaxBulletsInQueue);
        uint autoFireDelay = unchecked((uint)dvars.BgChargeShotAutoFireDelay);
        bool released = !Attack(pm.Cmd) && Attack(pm.Oldcmd);
        uint queueTime = unchecked((uint)dvars.BgChargeShotQueueTime);
        uint level = ps.ChargeShotLevel;
        bool autoFire = false;
        if (1 < level)
        {
            // retail: !(fireWhenMax) || level < maxBullets || (autoFire = true, timer - (level - 1) * queueTime <= autoFireDelay), unsigned
            if (fireWhenMax && level >= maxBullets &&
                unchecked((uint)ps.ChargeShotTimer - (level - 1) * queueTime) > autoFireDelay)
                autoFire = true;
        }
        return (released || autoFire) && (ps.WeapFlags & T6WeapFlag.Charging) != 0;
    }

    // ===== PM_Weapon_GetMaxChargeLevelForClipAmmo (server 0x00863b10) =====
    int GetMaxChargeLevelForClipAmmo(T6Pmove pm, T6PlayerState ps, uint weapon)
    {
        int clip = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        int max = dvars.BgChargeShotMaxBulletsInQueue;
        if (!dvars.BgChargeShotUseOneAmmoForMultipleBullets && clip < max)
            max = clip;
        if ((pm.SessionModeState & 0x10) != 0 && dvars.Tu14BgChargeShotExponentialAmmoPerChargeLevel)
        {
            int sum = 0, level = 0;
            if (0 < max)
            {
                do
                {
                    sum = sum + 1 + level;
                    if (clip < sum)
                        return level;
                    ++level;
                } while (level < max);
            }
        }
        return max;
    }

    // ===== PM_UpdateChargeShot (server 0x00863c20) =====
    void UpdateChargeShot(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        uint weapon = host.PlayerWeapon(pm);
        var def = Def(weapon);
        if (FireType(weapon) != T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
        {
            ps.WeapFlags &= ~T6WeapFlag.Charging;
            ps.ChargeShotTimer = 0;
            ps.ChargeShotLevel = 0;
            return;
        }
        int clip = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        int maxLevel = GetMaxChargeLevelForClipAmmo(pm, ps, weapon);
        int emp = dvars.BgChargeShotMaxBulletQueueOnEMP;
        int queueTime = dvars.BgChargeShotQueueTime;
        bool dischargeWhenMax = dvars.BgChargeShotDischargeWhenQueueReachesMax;
        int autoDischargeDelay = dvars.BgChargeShotAutoDischargeDelay;
        int s = ps.Weaponstate;
        bool canCharge = !(T6WeaponStates.IsReload(s) || T6WeaponStates.IsCrawl(s) || s == 7 || s == 8 ||
                           T6WeaponStates.IsRaiseOrDrop(s) || T6WeaponStates.IsDtp(s));
        if (Attack(pm.Cmd))
        {
            if (!Attack(pm.Oldcmd) && clip != 0 && canCharge)
            {
                if (!dvars.Tu14PreventStartingChargeShotWhileFiring || ps.Weaponstate != 6)
                {
                    ps.WeapFlags |= T6WeapFlag.Charging;
                    ps.ChargeShotLevel = 0;
                    ps.ChargeShotTimer = 0;
                    return;
                }
            }
            if ((ps.WeapFlags & T6WeapFlag.Charging) != 0 && canCharge)
            {
                ps.ChargeShotTimer += pml.Msec;
                uint level = unchecked((uint)ps.ChargeShotTimer / (uint)queueTime + 1);
                if (def.bBoltAction && def.iShotsBeforeRechamber != 0)
                {
                    int remaining = unchecked(def.iShotsBeforeRechamber - (int)ps.ShotsFiredFromChamber);
                    if (remaining < maxLevel)
                        maxLevel = remaining;
                }
                if ((ps.OtherFlags & 0x40) != 0 && emp < maxLevel)
                    maxLevel = emp;
                if (maxLevel <= (int)level)
                {
                    level = unchecked((uint)maxLevel);
                    if (dischargeWhenMax && autoDischargeDelay < ps.ChargeShotTimer - (maxLevel - 1) * queueTime)
                    {
                        AddEvent(ps, T6Event.EV_CHARGESHOT_DISCHARGEWEAPON);
                        ResetChargeShotWeapon(ps);
                        return;
                    }
                }
                if (ps.ChargeShotLevel < level)
                    AddEvent(ps, T6Event.EV_INC_CHARGESHOT_LEVEL, unchecked((int)ps.ChargeShotLevel));
                ps.ChargeShotLevel = level;
            }
        }
    }

    // ===== PM_WeaponAllowPlant (server 0x00869870) =====
    bool WeaponAllowPlant(T6Pmove pm, uint weapon, bool noAnim)
    {
        var def = Def(weapon);
        var ps = pm.Ps;
        if (def.weapType != T6WeapType.WEAPTYPE_GRENADE)
            return true;
        if (!def.plantable)
            return true;
        if (0 < def.iProjectileSpeedUp)
            return true;
        if (ps.GroundEntityNum == 0x3ff)
        {
            if (!noAnim && ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1a);
            return false;
        }
        if ((ps.EFlags & 0x4000) != 0)
            return false;
        if (def.isTacticalInsertion != 0 && !AllowTacticalInsertion(pm, ps))
        {
            if (!noAnim && ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1a);
            return false;
        }

        double yawRadians = (float)(ps.ViewanglesYaw * 0.017453292f);
        float cosYaw = (float)Math.Cos(yawRadians), sinYaw = (float)Math.Sin(yawRadians);
        float pitchRadians = ps.ViewanglesPitch * 0.017453292f;
        float cosPitch = (float)Math.Cos((double)pitchRadians), sinPitch = (float)Math.Sin((double)pitchRadians);
        float speed = (float)def.iProjectileSpeed;
        float fx = cosPitch * cosYaw;
        float fy = cosPitch * sinYaw;
        var dir = new Vector3(fx * speed, fy * speed, (float)def.iProjectileSpeedUp + -sinPitch * speed);
        if (def.iProjectileSpeedForward != 0)
        {
            float lengthSquared = fy * fy + fx * fx;
            float inverse = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(lengthSquared) >> 1));
            inverse = (1.5f - lengthSquared * 0.5f * inverse * inverse) * inverse;
            float forward = (float)def.iProjectileSpeedForward;
            dir.X = forward * (fx * inverse) + dir.X;
            dir.Y = fy * inverse * forward + dir.Y;
        }
        dir = T6PmoveMath.Normalize(dir);
        var start = new Vector3(ps.Origin.X, ps.Origin.Y, ps.ViewHeightCurrent + ps.Origin.Z);
        T6Angles.AddLeanToPosition(ref start, ps.ViewanglesYaw, ps.Leanf);
        var end = new Vector3(dir.X * 1000.0f + start.X, dir.Y * 1000.0f + start.Y, dir.Z * 1000.0f + start.Z);
        if ((pm.SessionModeState & 0x10) == 0)
        {
            var trace = host.PlantTrace(pm, start, end);
            if (trace.HitId != 0x3ff && trace.HitId != 0x3fe && (trace.Contents & 0x200) != 0)
                return false;
            if ((trace.Sflags & 0x3f00000) == 0x1400000 && dvars.BgDisableWeaponPlantingInWater && (trace.Contents & 0x10000) == 0)
            {
                start = new Vector3((end.X - start.X) * trace.Fraction + start.X, (end.Y - start.Y) * trace.Fraction + start.Y,
                    (end.Z - start.Z) * trace.Fraction + start.Z);
                end = new Vector3(start.X, start.Y, start.Z - dvars.BgPlantInWaterDepth);
                uint surface = TracePointDown(start, end, 0x811, out float fraction, out _);
                if (fraction == 1.0f && (surface & 0x3f00000) == 0)
                {
                    if (!noAnim && !IsHoldingGrenade(pm) && ps.PmType < 10)
                        ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1a);
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// CM_TracePointDown (server 0x0065bc40) over the pmove's world point trace: the fraction is always reported, the end point
    /// and the surface flags only for a hit with a surface type (or a start in solid).
    /// </summary>
    uint TracePointDown(Vector3 start, Vector3 end, uint contentMask, out float fraction, out Vector3 endpos)
    {
        T6Trace trace = host.TracePointWorld(start, end, contentMask);
        fraction = trace.Fraction;
        endpos = default;
        if (trace.Fraction != 1.0f && (trace.Sflags & 0x3f00000) != 0)
        {
            Vector3 delta = end - start;
            endpos = new Vector3(delta.X * trace.Fraction + start.X, delta.Y * trace.Fraction + start.Y,
                delta.Z * trace.Fraction + start.Z);
            return trace.Sflags;
        }
        if (trace.StartSolid)
        {
            endpos = start;
            return trace.Sflags;
        }
        return 0;
    }

    // ===== PM_AllowTacticalInsertion (server 0x008697a0) =====
    bool AllowTacticalInsertion(T6Pmove pm, T6PlayerState ps)
    {
        if ((ps.WeapFlags & T6WeapFlag.PlacementBlocked) != 0)
            return false;
        if (ps.GroundEntityNum != 0x3fe)
            return false;
        uint blocked = dvars.Tu6PlayerJumpBlocksTacInsert ? ps.PmFlags & 0xa0400c : ps.PmFlags & 0xa0000c;
        if (blocked != 0)
            return false;
        var results = new T6GjkTraceResult();
        host.PlayerTrace(pm, results, ps.Origin, new Vector3(-T6PlayerHull.Radius, -T6PlayerHull.Radius, 0f),
            new Vector3(T6PlayerHull.Radius, T6PlayerHull.Radius, T6PlayerHull.StandMaxsZ), ps.Origin, ps.ClientNum, 0x810011);
        if (results.AllSolid || results.StartSolid)
            return false;
        return 1.0f <= results.Fraction;
    }

    // ===== PM_Detonate (server 0x0086c060) =====
    void Detonate(T6PlayerState ps, int delayedAction)
    {
        if (delayedAction != 0)
        {
            uint index = (ps.WeapFlags & T6WeapFlag.OffhandActive) == 0 ? ps.WeaponData & 0xff : ps.OffHandWeaponData & 0xff;
            if (index != 0)
                AddEvent(ps, T6Event.EV_DETONATE);
            return;
        }
        T6PmWeaponState.Idle(ps);
    }

    // ===== PM_Weapon_CheckForDetonation (server 0x0086bda0) =====
    void CheckForDetonation(T6Pmove pm)
    {
        var ps = pm.Ps;
        uint index = ps.WeaponData & 0xff;
        if (index == 0)
            return;
        var def = Def(ps.WeaponData);
        int s = ps.Weaponstate;
        if ((def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE) && def.hasDetonator &&
            s != 0x23 && !T6WeaponStates.IsReload(s) && s != 6 && s != 7 && s != 8 && s != 0x28 && !T6WeaponStates.IsMelee(s) &&
            !T6WeaponStates.IsRaiseOrDrop(s) && !T6WeaponStates.IsOffhand(s) && !T6WeaponStates.IsRiotshield(s) &&
            !T6WeaponStates.IsDtp(s) && Attack(pm.Cmd))
        {
            ps.Weaponstate = 0x23;
            ps.WeaponTime = def.iDetonateTime;
            ps.WeaponDelay = def.iDetonateDelay;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x2a);
        }
    }

    // ===== PM_HoldBreathFire (server 0x008646d0) =====
    // A shot taken at full ADS with an overlay reticle (sniper) restarts the breath: the fire delay is added to the held-breath
    // timer (capped at the hold time) and the breath hold ends. The dvar products are x87 (fmul, __ftol2_sse).
    internal void HoldBreathFire(T6Pmove pm, T6PlayerState ps)
    {
        uint view = ViewmodelWeapon(ps);
        var viewDef = Def(view);
        if (ps.FWeaponPosFrac == 1.0f && viewDef.overlayReticle != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE &&
            viewDef.weapClass != T6WeapClass.WEAPCLASS_ITEM)
        {
            int holdTime = T6PmoveMath.Ftol((double)dvars.PlayerBreathHoldTime * 1000.0);
            int fireDelay = T6PmoveMath.Ftol((double)dvars.PlayerBreathFireDelay * 1000.0);
            if (ps.HoldBreathTimer < holdTime)
            {
                int timer = fireDelay + ps.HoldBreathTimer;
                ps.HoldBreathTimer = timer;
                if (timer > holdTime)
                    ps.HoldBreathTimer = holdTime;
            }
            ps.WeapFlags &= ~T6WeapFlag.HoldingBreath;
        }
    }
}
