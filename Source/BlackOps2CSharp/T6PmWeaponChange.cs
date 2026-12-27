namespace T6.Game;

// PM_Weapon: weapon change (drop, raise, switch) and the small shared helpers of the trigger / burst code.

internal sealed partial class T6PmWeapon
{
    // ===== PM_GetWeaponFireButton (server 0x00866480): the button_bits index of the weapon's fire button =====
    // 0x18 for a detonator grenade (unless tu5_uav_ads_fix on a multiplayer session); else the dual wield weapon's
    // left / right button follows cmd.lastInput; a single weapon uses button 0.
    uint GetWeaponFireButton(uint weapon, T6Pmove pm, bool left)
    {
        var def = Def(weapon);
        bool skipDetonator = (pm.SessionModeState & 0x10) == 0 && dvars.Tu5UavAdsFix;
        if (!skipDetonator)
        {
            int type = def.weapType;
            if ((type == T6WeapType.WEAPTYPE_GRENADE || type == T6WeapType.WEAPTYPE_MINE) && def.hasDetonator)
                return 0x18;
        }
        bool lastInputZero = pm.Cmd.LastInput == 0;
        if (!IsDualWield(weapon))
            return 0;
        if (left)
            return lastInputZero ? 0x18u : 0u;
        return lastInputZero ? 0u : 0x18u;
    }

    // ===== PM_ContinueWeaponAnim (server 0x00862ca0) =====
    void ContinueWeaponAnim(T6PlayerState ps, int anim, int leftAnim)
    {
        if ((ps.WeapAnim & 0xfffffbff) != anim || ps.BRunLeftGun)
        {
            if (((ps.WeapAnimLeft & 0xfffffbff) != anim || !ps.BRunLeftGun) && ps.PmType < 10)
            {
                if (leftAnim != 0)
                {
                    ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, anim);
                    return;
                }
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, anim);
            }
        }
    }

    // ===== PM_StartWeaponAnim (server 0x00862c60) =====
    static void StartWeaponAnim(T6PlayerState ps, int anim, int leftAnim)
    {
        if (ps.PmType < 10)
        {
            if (leftAnim != 0)
            {
                ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, anim);
                return;
            }
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, anim);
        }
    }

    // ===== ShotLimitReached(ps, weapon) (server 0x00867d80) =====
    bool ShotLimitReached(T6PlayerState ps, uint weapon)
    {
        uint count = ps.BRunLeftGun ? ps.WeaponShotCountLeft : ps.WeaponShotCount;
        if (FireType(ps.WeaponData) != T6FireType.WEAPON_FIRETYPE_STACKED)
            return T6BgWeapons.ShotLimitReached(defs, weapon, unchecked((int)count));
        if (dvars.Tu12ZmStackFireFix)
            return Def(weapon).stackFire <= count;
        return (uint)T6BgWeaponsAmmo.GetClipSize(defs, dvars, ps.WeaponData) <= count;
    }

    // ===== BurstFirePending (server 0x00867e20) =====
    bool BurstFirePending(T6PlayerState ps)
    {
        uint weapon = RunningWeapon(ps);
        uint count = ps.BRunLeftGun ? ps.WeaponShotCountLeft : ps.WeaponShotCount;
        if ((weapon & 0xff) != 0 && FireType(weapon) != T6FireType.WEAPON_FIRETYPE_FULLAUTO &&
            FireType(weapon) != T6FireType.WEAPON_FIRETYPE_MINIGUN && FireType(weapon) != T6FireType.WEAPON_FIRETYPE_JETGUN &&
            count != 0)
        {
            if (T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) == 0 && T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) == 0)
                return false;
            return !ShotLimitReached(ps, weapon);
        }
        return false;
    }

    // ===== UpdatePendingTriggerPull (server 0x00867ec0) =====
    // A press of a non-automatic, non-single-shot weapon's fire button latches the pending-pull flag of that gun.
    void UpdatePendingTriggerPull(T6Pmove pm)
    {
        var ps = pm.Ps;
        if (FireType(ps.WeaponData) != T6FireType.WEAPON_FIRETYPE_FULLAUTO &&
            FireType(ps.WeaponData) != T6FireType.WEAPON_FIRETYPE_SINGLESHOT)
        {
            bool lastInputZero = pm.Cmd.LastInput == 0;
            // retail: mask = 0x80000000 >> ((bVar5 - 1U) & 0x18) for the right gun, 0x80000000 >> (-bVar5 & 0x18) for the left
            uint rightMask = 0x80000000u >> (lastInputZero ? 0 : 0x18);
            if ((pm.Cmd.ButtonBits0 & rightMask) != 0 && (pm.Oldcmd.ButtonBits0 & rightMask) == 0)
                ps.WeapFlags |= T6WeapFlag.TriggerPullPendingRight;
            uint leftMask = 0x80000000u >> (lastInputZero ? 0x18 : 0);
            if ((pm.Cmd.ButtonBits0 & leftMask) != 0 && (pm.Oldcmd.ButtonBits0 & leftMask) == 0)
                ps.WeapFlags |= T6WeapFlag.TriggerPullPendingLeft;
        }
    }

    // ===== PM_Weapon_TriggerPullPending (server 0x00867f70) =====
    static bool TriggerPullPending(T6PlayerState ps) =>
        ps.BRunLeftGun ? (ps.WeapFlags & T6WeapFlag.TriggerPullPendingLeft) != 0
                       : (ps.WeapFlags & T6WeapFlag.TriggerPullPendingRight) != 0;

    // ===== PM_Weapon_BurstFireWaitingForTriggerRelease (server 0x00867fa0) =====
    bool BurstFireWaitingForTriggerRelease(T6Pmove pm, T6WeaponDef weapDef, uint weapon, int weaponState)
    {
        var ps = pm.Ps;
        if (7 < (uint)(weaponState - 0x16) && (weaponState < 0x3c || 0x3f < weaponState) && weaponState != 0x3b &&
            (ps.WeapFlags & T6WeapFlag.HolsteredForOffhand) == 0)
        {
            uint pending = ps.BRunLeftGun ? ps.WeapFlags & T6WeapFlag.TriggerPullPendingLeft
                                          : ps.WeapFlags & T6WeapFlag.TriggerPullPendingRight;
            bool limit = pending == 0 && ShotLimitReached(ps, weapon);
            bool holdToThrow = (weapDef.weapType == T6WeapType.WEAPTYPE_GRENADE || weapDef.weapType == T6WeapType.WEAPTYPE_MINE) &&
                               weapDef.holdButtonToThrow;
            if ((limit || holdToThrow) && Down(pm.Cmd, GetWeaponFireButton(ps.WeaponData, pm, ps.BRunLeftGun)) &&
                (ps.WeaponData == pm.Cmd.WeaponData ||
                 (T6BgWeaponsPs.IsAltSwitch(defs, ps, ps.WeaponData, pm.Cmd.WeaponData) &&
                  T6BgWeapons.IsAltWeaponDisableSwitching(defs, ps.WeaponData))) &&
                (T6BgWeaponsAmmo.WeaponAmmoAvailable(defs, ps) != 0 || weapDef.unlimitedAmmo))
                return true;
        }
        return false;
    }

    // ===== BG_CheckForUniversalActionDW (server 0x0086d7b0): the dual wield actions both guns take =====
    bool CheckForUniversalActionDW(T6Pmove pm, T6PlayerState ps)
    {
        bool perk = Bit(ps.Perks1, 10) || WeaponHasPerk(ViewmodelWeapon(ps), 0x2a);
        if (perk && (pm.SessionModeState & 0x10) != 0)
            return true;
        switch (ps.Weaponstate)
        {
            case 1: case 2: case 3: case 4: case 5: case 0xc: case 0xd: case 0xe: case 0xf: case 0x10:
            case 0x17: case 0x18: case 0x1a: case 0x1b: case 0x23: case 0x24: case 0x25: case 0x26: case 0x27:
            case 0x28: case 0x29: case 0x31: case 0x32: case 0x33: case 0x3b: case 0x3c: case 0x3d: case 0x3e:
            case 0x3f: case 0x40:
                return false;
            case 0x13: case 0x14: case 0x15:
                return Def(ps.WeaponData).weapType == T6WeapType.WEAPTYPE_MELEE && IsDualWield(ps.WeaponData);
            default:
                return true;
        }
    }

    // ===== BG_SetRiotshieldModel (server 0x0087e730) =====
    // A held weapon's model slot: the shield's colour in a multiplayer session; a zombies session only ever raises it.
    void SetRiotshieldModel(T6Pmove pm, bool redShader)
    {
        var ps = pm.Ps;
        var held = T6BgWeaponsPs.GetHeldWeapon(ps, ps.WeaponData)
            ?? throw new T6WeaponTrap(0x0087e77a, "BG_SetRiotshieldModel: the current weapon is not held (retail writes through NULL)");
        if ((pm.SessionModeState & 0x10) == 0)
            held.Model = (byte)(redShader ? 1 : 0);
        else
            held.Model = redShader ? (byte)1 : held.Model;
    }

    // ===== PM_Weapon_CheckForChangeWeapon (server 0x008687b0) =====
    void CheckForChangeWeapon(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        if (!(ps.Waterlevel < 4 && !T6WeaponStates.IsMelee(s) && (s < 0x31 || 0x33 < s) && s != 0x2a && s != 0x2b &&
              (s < 0x1e || 0x22 < s) && (ps.EFlags2 & 0x10000000) == 0 && (ps.WeapFlags & T6WeapFlag.TvGuidedInFlight) == 0 &&
              (ps.LinkFlags & 4) == 0 && !MantleWeaponEquipped(pm)))
            return;

        T6WeaponDef? offDef = ps.OffHandWeaponData != 0 ? Def(ps.OffHandWeaponData) : null;
        bool canChange = ps.WeaponTime == 0 || T6WeaponStates.IsReload(s) || s == 7 || s == 8 ||
                         (s != 6 && s != 0x28 && !T6WeaponStates.IsMelee(s) && ps.WeaponDelay == 0);
        if (!canChange)
            return;

        if (MantleWeaponInactive(pm))
        {
            if ((ps.WeaponData & 0xff) != 0)
                BeginWeaponChange(pm, pml, 0, true);
            return;
        }
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
        {
            if ((ps.WeaponData & 0xff) != 0)
                BeginWeaponChange(pm, pml, 0, true);
            return;
        }
        if ((ps.WeapFlags & T6WeapFlag.HolsteredForOffhand) != 0)
        {
            if ((ps.WeaponData & 0xff) != 0)
                BeginWeaponChange(pm, pml, 0, true);
            return;
        }

        if ((ps.WeapFlags & T6WeapFlag.WeaponsDisabled) == 0)
        {
            if (!T6BgWeaponsPs.UsingVehicleWeapon(dvars, ps))
            {
                uint wanted = pm.Cmd.WeaponData;
                if (ps.WeaponData != wanted && s != 0x2c &&
                    ((ps.PmFlags & 0xc00) == 0 || (ps.WeaponData & 0xff) == 0) &&
                    ((wanted & 0xff) == 0 || T6BgWeaponsPs.IsWeaponValid(defs, ps, wanted)) &&
                    (s < 0x16 || 0x1d < s ||
                     (offDef != null && offDef.offhandSlot == T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT && Bit(pm.Cmd.ButtonBits1, 0xe))))
                {
                    if (s == 0x2d)
                    {
                        if ((ps.WeapFlags & T6WeapFlag.Deployed) != 0)
                            return;
                        ps.EFlags &= 0xfffffcff;
                        return;
                    }
                    if (s == 0x2e)
                        return;
                    if ((ps.EFlags & 0x300) == 0)
                    {
                        if ((ps.MantleStateFlags & 0x100) == 0 && (ps.WeapFlags & T6WeapFlag.RaiseAfterOffhand) == 0)
                        {
                            bool quick = T6BgWeaponsPs.IsQuickSwitch(defs, ps.WeaponData, wanted, s);
                            BeginWeaponChange(pm, pml, wanted, quick);
                            return;
                        }
                        BeginWeaponChange(pm, pml, wanted, true);
                        return;
                    }
                    ps.WeapFlags |= T6WeapFlag.Deployed;
                    AddEvent(pm.Ps, T6Event.EV_WEAPON_BREAKING_DOWN);
                    return;
                }
                uint weapon = ps.WeaponData;
                if (weapon == wanted && T6WeaponStates.IsRaiseOrDrop(s) && s >= 3)
                {
                    T6PmWeaponState.Idle(ps);
                    if (ps.PmType < 10)
                        ps.WeapAnim = ToggleAnim(ps.WeapAnim, 1);
                    if (s != 5)
                        return;
                    if (!T6BgWeapons.IsAltWeaponDisableSwitching(defs, ps.WeaponData))
                        return;
                    if (!BurstFireWaitingForTriggerRelease(pm, Def(ps.WeaponData), ps.WeaponData, ps.Weaponstate))
                        return;
                    ps.WeaponTime = 1;
                    return;
                }
                if ((weapon & 0xff) == 0)
                    return;
                if (HasPlayerWeapon(ps, weapon))
                    return;
            }
            else
            {
                uint current = ps.WeaponData;
                uint currentIdx = current & 0xff;
                if (currentIdx == 0 && current == pm.Cmd.WeaponData)
                    return;
                uint wanted = pm.Cmd.WeaponData;
                if (Def(wanted).bCanUseInVehicle)
                {
                    if (current == wanted)
                        return;
                    if (ps.Weaponstate == 0x2c)
                        return;
                    if ((ps.PmFlags & 0xc00) != 0 && currentIdx != 0)
                        return;
                    if ((ps.OtherFlags & 0x400) != 0)
                        return;
                    if ((wanted & 0xff) != 0 && !T6BgWeaponsPs.IsWeaponValid(defs, ps, wanted))
                        return;
                    BeginWeaponChange(pm, pml, pm.Cmd.WeaponData, Bit((uint)ps.MantleStateFlags, 8));
                    return;
                }
                if (currentIdx == 0)
                    return;
            }
        }
        else if ((ps.WeaponData & 0xff) == 0)
            return;
        BeginWeaponChange(pm, pml, 0, false);
    }

    // ===== PM_BeginWeaponChange (server 0x00865cd0) =====
    void BeginWeaponChange(T6Pmove pm, T6Pml pml, uint newWeapon, bool quick)
    {
        var ps = pm.Ps;
        if ((newWeapon & 0xff) != 0 && !HasPlayerWeapon(ps, newWeapon))
            return;
        int s = ps.Weaponstate;
        if (s == 3 || s == 4 || s == 5)
            return;
        if (T6WeaponStates.IsReload(s))
            AddEvent(ps, T6Event.EV_STOP_WEAPON_SOUND, s);
        ps.WeapFlags &= ~T6WeapFlag.RaiseAfterOffhand;
        ps.WeaponDelay = 0;
        uint weapon = T6WeaponStates.IsOffhand(ps.Weaponstate) ? ps.OffHandWeaponData : ps.WeaponData;
        var newDef = Def(newWeapon);
        var oldDef = Def(weapon);
        if (newDef.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
            ps.WeapFlags |= T6WeapFlag.RiotshieldHeld;
        else
            ps.WeapFlags &= ~T6WeapFlag.RiotshieldHeld;
        if (FireType(weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
        {
            ps.WeapFlags &= ~T6WeapFlag.Charging;
            ps.ChargeShotTimer = 0;
            ps.ChargeShotLevel = 0;
        }
        if (newDef.bCanUseInVehicle && oldDef.bCanUseInVehicle)
            return;
        if (oldDef.offhandSlot != T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT)
        {
            if ((weapon & 0xff) == 0 || !HasPlayerWeapon(ps, weapon) || 0 < ps.GrenadeTimeLeft)
            {
                ps.WeaponTime = 0;
                ps.WeapFlags &= ~T6WeapFlag.OffhandActive;
                ps.GrenadeTimeLeft = 0;
                ps.Weaponstate = (quick ? 1 : 0) + 3;
                if ((ps.PmFlags & T6PmFlags.Prone) != 0)
                    ps.PmFlags |= T6PmFlags.WeaponProneRaise;
                return;
            }
        }
        else
            ps.WeapFlags &= ~T6WeapFlag.OffhandActive;

        ps.AdsZoomSelect = 0;
        ps.AdsZoomLatchTime = 0;
        bool clipEmpty = T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps);
        bool altSwitch = T6BgWeaponsPs.IsAltSwitch(defs, ps, weapon, newWeapon);
        ps.GrenadeTimeLeft = 0;
        if ((ps.WeapFlags & T6WeapFlag.HolsteredForOffhand) == 0)
            AddEvent(ps, T6Event.EV_WEAPON_SWITCH_STARTED, unchecked((int)ps.WeaponData));
        bool offhandUseDrop = ps.Weaponstate == 6 && oldDef.weapType == T6WeapType.WEAPTYPE_GRENADE &&
                              oldDef.offhandSlot == T6OffhandSlot.OFFHAND_SLOT_SPECIFIC_USE;
        if (!altSwitch)
        {
            if (!offhandUseDrop)
            {
                AddEvent(ps, T6Event.EV_PUTAWAY_WEAPON);
                if (!oldDef.bNoDropsOrRaises)
                {
                    bool dropIsQuick = !clipEmpty || (quick && !oldDef.bNoQuickDropWhenEmpty);
                    int pmType = ps.PmType;
                    if (dropIsQuick)
                    {
                        if (quick)
                        {
                            if (pmType < 10)
                                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x19);
                        }
                        else if (pmType < 10)
                            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xe);
                    }
                    else if (pmType < 10)
                        ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1b);
                    if (IsDualWield(weapon))
                    {
                        if (dropIsQuick)
                        {
                            if (quick)
                            {
                                if (pmType < 10)
                                    ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, 0x19);
                            }
                            else if (pmType < 10)
                                ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, 0xe);
                        }
                        else if (pmType < 10)
                            ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, 0x1b);
                    }
                }
            }
        }
        else
        {
            AddEvent(ps, T6Event.EV_WEAPON_ALT);
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x17);
        }
        if (dvars.TuEnforceRechamberOnSwitch && oldDef.bBoltAction && ps.Weaponstate == 0xe)
            T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, true);
        ps.Weaponstate = !altSwitch ? (quick ? 1 : 0) + 3 : 5;
        ps.WeaponstateLeft = ps.Weaponstate;
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
        if (!oldDef.bNoDropsOrRaises)
        {
            if (!altSwitch)
            {
                if (quick)
                    ps.WeaponTime = oldDef.quickDropTime;
                else if (!clipEmpty)
                    ps.WeaponTime = oldDef.iDropTime;
                else
                    ps.WeaponTime = oldDef.iEmptyDropTime;
            }
            else
                ps.WeaponTime = T6BgWeapons.GetAltDropTime(defs, weapon);
        }
        else
            ps.WeaponTime = 0;
        if (MantleWeaponInactive(pm) && (ps.MantleStateFlags & 0x2000) != 0)
        {
            var anims = host.MantleAnims ?? throw new T6WeaponTrap(0x00865cd0, "PM_BeginWeaponChange during a mantle: the PLAYER_MANTLE animations are not available");
            int duration = T6Mantle.GetDuration(ps, anims, pm.Dvars);
            int limit = T6PmoveMath.Cvttss2si(T6Mantle.GetMantleFrac(ps, anims, pm.Dvars) * (float)duration);
            ps.WeaponTime = ps.WeaponTime <= limit ? ps.WeaponTime : limit;
        }
        var now = pm.Ps;
        int type = now.PmType;
        if (type != 7 && type != 8 && type != 9 &&
            now.ViewHeightCurrent == (float)now.ViewHeightTarget && !altSwitch &&
            (ps.PmFlags & 0x8004) == 0 &&
            newDef.inventoryType != T6InventoryType.WEAPINVENTORY_OFFHAND &&
            oldDef.offhandSlot != T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT)
            host.AnimScriptEvent(pm, pml, T6AnimEvent.DropWeapon, 0, 0);
    }

    // ===== PM_Weapon_BeginWeaponRaise (server 0x00866260) =====
    static void BeginWeaponRaise(T6PlayerState ps, int anim, int time, float aim, bool altSwitch)
    {
        ps.AimSpreadScale = aim;
        ps.Weaponstate = (altSwitch ? 1 : 0) + 1;
        ps.WeaponTime = time;
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
        SetAnimBoth(ps, anim);
    }

    // ===== PM_Weapon_FinishWeaponChange (server 0x00866530) =====
    void FinishWeaponChange(T6Pmove pm, T6Pml pml, int weaponState)
    {
        var ps = pm.Ps;
        uint changeTo;
        bool mantleBlock = pm.Dvars.MantleEnable && (ps.PmFlags & T6PmFlags.Mantle) != 0 && (ps.MantleStateFlags & 0x40) == 0;
        if (!mantleBlock)
        {
            uint flags = ps.WeapFlags;
            if ((flags & T6WeapFlag.HolsteredForOffhand) == 0 && (ps.PmFlags & T6PmFlags.Ladder) == 0 &&
                HasPlayerWeapon(ps, pm.Cmd.WeaponData) && (flags & T6WeapFlag.WeaponsDisabled) == 0 &&
                (!T6BgWeaponsPs.UsingVehicleWeapon(dvars, ps) || Def(pm.Cmd.WeaponData).bCanUseInVehicle))
            {
                changeTo = pm.Cmd.WeaponData;
                if ((uint)defs.LastParsedWeaponIndex + 1 <= (changeTo & 0xff))
                    changeTo &= 0xffffff00;
            }
            else
                changeTo = 0;
        }
        else
            changeTo = 0;

        if (!HasPlayerWeapon(ps, changeTo))
            changeTo &= 0xffffff00;
        uint previous = ps.WeaponData;
        ps.WeaponData = changeTo;
        uint altModeSwitch = pm.Cmd.LastWeaponAltModeSwitch;
        if ((changeTo & 0xff) == 0)
            altModeSwitch = 0;
        if ((uint)defs.LastParsedWeaponIndex + 1 <= (altModeSwitch & 0xff))
            altModeSwitch = 0;
        if (!HasPlayerWeapon(ps, altModeSwitch))
            altModeSwitch = 0;
        ps.LastWeaponAltModeSwitch = altModeSwitch;
        var changeDef = Def(changeTo);
        if (changeDef.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && (altModeSwitch & 0xff) == 0)
        {
            ps.WeaponData &= 0xffffff00;
            changeDef = Def(ps.WeaponData);
        }
        bool noDropsOrRaises = changeDef.bNoDropsOrRaises;
        var variant = Variant(ps.WeaponData);
        ps.AdsZoomSelect = 0;
        ps.AdsZoomLatchTime = 0;
        if ((ps.WeapFlags & T6WeapFlag.HolsteredForOffhand) != 0)
        {
            ps.Weaponstate = 0x16;
            return;
        }
        if (previous == changeTo)
        {
            int type = ps.PmType;
            ps.Weaponstate = 0;
            ps.WeaponstateLeft = 0;
            if (type < 10)
                ps.WeapAnim = ~ps.WeapAnim & 0x400;
            if (IsDualWield(ps.WeaponData) && type < 10)
                ps.WeapAnimLeft = ~ps.WeapAnimLeft & 0x400;
            return;
        }

        bool firstRaise = !(T6BgWeaponsPs.PlayerEverHadWeapon(ps, ps.WeaponData) || ps.PmType == 9 || ps.PmType == 7);
        T6BgWeaponsPs.PlayerSetEverHadWeapon(ps, ps.WeaponData, true);
        bool altSwitch = T6BgWeaponsPs.IsAltSwitch(defs, ps, previous, changeTo);
        ps.EFlags2 &= 0xfffffbff;
        uint eFlags2 = ps.EFlags2;
        int raiseTime;
        int anim;
        float aim;
        if (!altSwitch)
        {
            bool quick = T6BgWeaponsPs.IsQuickSwitch(defs, previous, changeTo, weaponState);
            aim = 255.0f;
            bool clipEmpty = T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps);
            if (clipEmpty)
                ps.EFlags2 = eFlags2 | 0x400;
            if (!noDropsOrRaises)
            {
                if (!clipEmpty)
                {
                    if (firstRaise)
                    {
                        anim = 0x10;
                        raiseTime = T6BgWeapons.GetFirstRaiseTime(defs, ps.WeaponData);
                        T6BgWeaponsPs.SetEverHadAllPlayerHeldWeapons(ps, true);
                    }
                    else if (quick)
                    {
                        raiseTime = changeDef.quickRaiseTime;
                        anim = 0x1a;
                    }
                    else
                    {
                        raiseTime = changeDef.iRaiseTime;
                        anim = 0xf;
                    }
                }
                else
                {
                    raiseTime = changeDef.iEmptyRaiseTime;
                    anim = 0x1c;
                }
            }
            else
            {
                anim = 0;
                raiseTime = 0;
            }
        }
        else
        {
            aim = ps.AimSpreadScale;
            raiseTime = variant.iAltRaiseTime;
            if (aim < 128.0f)
                aim = 128.0f;
            anim = 0x18;
            if (!Down(pm.Cmd, GetWeaponFireButton(ps.WeaponData, pm, ps.BRunLeftGun)))
                ps.WeaponShotCount = 0;
        }
        if (changeDef.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
        {
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, ps.WeaponData)
                ?? throw new T6WeaponTrap(0x0086690d, "PM_Weapon_FinishWeaponChange: the riotshield is not held (retail writes through NULL)");
            if ((pm.SessionModeState & 0x10) == 0)
                held.Model = 0;
        }
        if (!noDropsOrRaises)
        {
            if (!T6BgWeaponsPs.IsAdsOnlyWeaponChange(defs, previous, changeTo))
                BeginWeaponRaise(ps, anim, raiseTime, aim, altSwitch);
        }
        else
        {
            ps.Weaponstate = anim;
            ps.WeaponTime = raiseTime;
            ps.AimSpreadScale = aim;
            if ((ps.PmFlags & T6PmFlags.Prone) != 0)
                ps.PmFlags |= T6PmFlags.WeaponProneRaise;
            int type = ps.PmType;
            if (type < 10)
                ps.WeapAnim = ~ps.WeapAnim & 0x400;
            if (IsDualWield(ps.WeaponData) && type < 10)
                ps.WeapAnimLeft = ~ps.WeapAnimLeft & 0x400;
        }
        T6BgWeaponsPs.TakeClipOnlyWeaponIfEmpty(defs, ps, previous);
        if ((previous & 0xff) == 0 || altSwitch)
        {
            AddEvent(ps, T6Event.EV_RAISE_PICKUP_WEAPON);
            if (firstRaise)
                host.AnimScriptEvent(pm, pml, T6AnimEvent.FirstRaiseWeapon, 0, 0);
        }
        else
        {
            AddEvent(ps, firstRaise ? T6Event.EV_FIRST_RAISE_WEAPON : T6Event.EV_RAISE_WEAPON);
            var now = pm.Ps;
            int type = now.PmType;
            if (type != 7 && type != 8 && type != 9 && (ps.PmFlags & 0xa008) == 0 &&
                now.ViewHeightCurrent == (float)now.ViewHeightTarget)
            {
                if (!firstRaise)
                {
                    host.AnimScriptEvent(pm, pml, T6AnimEvent.RaiseWeapon, 0, 0);
                    return;
                }
                host.AnimScriptEvent(pm, pml, T6AnimEvent.FirstRaiseWeapon, 0, 0);
            }
        }
    }

    // ===== PM_Weapon_FinishWeaponRaise (server 0x00866b30) =====
    static void FinishWeaponRaise(T6PlayerState ps)
    {
        ps.Weaponstate = 0;
        ps.WeaponstateLeft = 0;
        if (ps.PmType < 10)
        {
            ps.WeapAnim = ~ps.WeapAnim & 0x400;
            if (ps.PmType < 10)
                ps.WeapAnimLeft = ~ps.WeapAnimLeft & 0x400;
        }
    }
}
