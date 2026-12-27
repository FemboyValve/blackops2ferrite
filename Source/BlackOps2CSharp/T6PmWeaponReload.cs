namespace T6.Game;

// PM_Weapon: reload, rechamber and the fuel tank.

internal sealed partial class T6PmWeapon
{
    // The weapon of the running gun with its three counters (state / time / delay), the pointer triple the retail routines pick.
    ref int RunningState(T6PlayerState ps) => ref (ps.BRunLeftGun ? ref ps.WeaponstateLeft : ref ps.Weaponstate);
    ref int RunningTime(T6PlayerState ps) => ref (ps.BRunLeftGun ? ref ps.WeaponTimeLeft : ref ps.WeaponTime);
    ref int RunningDelay(T6PlayerState ps) => ref (ps.BRunLeftGun ? ref ps.WeaponDelayLeft : ref ps.WeaponDelay);

    static bool IsReloadStart(int s) => s == 0xd || s == 0xe || s == 0xf;

    /// <summary>The charge shot reset the rechamber / reload completions share: weapFlags &amp;= ~Charging, timer and level 0.</summary>
    static void ClearCharge(T6PlayerState ps)
    {
        ps.WeapFlags &= ~T6WeapFlag.Charging;
        ps.ChargeShotTimer = 0;
        ps.ChargeShotLevel = 0;
    }

    // ===== PM_Weapon_CheckForRechamber (server 0x00865160) =====
    int CheckForRechamber(T6PlayerState ps, int delayedAction)
    {
        var def = Def(ps.WeaponData);
        int s = ps.Weaponstate;
        if ((s < 0x16 || 0x1d < s) && (s < 0x31 || 0x33 < s) && (s < 0x1e || 0x22 < s) && def.bBoltAction &&
            T6BgWeaponsPs.PlayerWeaponNeedsRechambered(ps, ps.WeaponData))
        {
            if (s == 7 && delayedAction != 0)
            {
                ps.Weaponstate = 8;
                AddEvent(ps, T6Event.EV_EJECT_BRASS);
                if (ps.WeaponTime != 0)
                    return 1;
            }
            else if (ps.WeaponTime != 0)
            {
                s = ps.Weaponstate;
                if (s == 6 || s == 7 || s == 8 || s == 0x28 || T6WeaponStates.IsMelee(s))
                    return 0;
                if (ps.WeaponDelay != 0)
                    return 0;
            }
            s = ps.Weaponstate;
            if (s == 8)
            {
                FinishRechamber(ps);
                return 0;
            }
            if (s == 0 || (0x3a < s && s < 0x41))
            {
                if (ps.FWeaponPosFrac <= 0.75f)
                {
                    if (ps.PmType < 10)
                        ps.WeapAnim = ToggleAnim(ps.WeapAnim, 6);
                }
                else if (ps.PmType < 10)
                    ps.WeapAnim = ToggleAnim(ps.WeapAnim, 9);
                ps.Weaponstate = 7;
                ps.WeaponTime = def.iRechamberTime;
                if (def.bBoltAction && def.iShotsBeforeRechamber != 0)
                    ps.ShotsFiredFromChamber = 0;
                int bolt = def.iRechamberBoltTime;
                if (bolt == 0 || def.iRechamberTime <= bolt)
                    ps.WeaponDelay = 1;
                else
                    ps.WeaponDelay = bolt;
                AddEvent(ps, T6Event.EV_RECHAMBER_WEAPON);
            }
        }
        return 0;
    }

    // ===== PM_Weapon_FinishRechamber (server 0x008650b0) =====
    void FinishRechamber(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        if ((((ps.WeapAnim & 0xfffffbff) != 0) || ps.BRunLeftGun) &&
            (((ps.WeapAnimLeft & 0xfffffbff) != 0) || !ps.BRunLeftGun) && ps.PmType < 10)
            ps.WeapAnim = ~ps.WeapAnim & 0x400;
        T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, ps.WeaponData, false);
        ps.Weaponstate = 0;
        if (def.bBoltAction && def.iShotsBeforeRechamber != 0)
            ps.ShotsFiredFromChamber = 0;
        if (FireType(ps.WeaponData) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
            ClearCharge(ps);
    }

    // ===== PM_Weapon_CheckForReload (server 0x008674d0) =====
    void CheckForReload(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        bool reload = false;
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        bool dual = IsDualWield(weapon);
        if (!dual)
            ps.WeapFlags &= ~T6WeapFlag.DualReloadLeft;
        int s = state;
        if (s != 0x15 || !T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) || T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, weapon))
        {
            if ((s < 0x16 || 0x1d < s) && !T6WeaponStates.IsMelee(s) && (s < 0x31 || 0x33 < s) &&
                (s < 0x1e || 0x22 < s) && (ps.PmFlags & T6PmFlags.Mantle) == 0 &&
                (def.weapType != T6WeapType.WEAPTYPE_MELEE || !dual) && ps.Waterlevel < 4)
            {
                bool requested = false;
                if ((ps.PmFlags & T6PmFlags.WeaponFrozen2) == 0 && (ps.OtherFlags & 0x400) == 0)
                {
                    uint buttons = pm.Cmd.ButtonBits0;
                    uint flags = ps.WeapFlags;
                    requested = (flags & T6WeapFlag.ForcedReload) != 0;
                    if (requested)
                        ps.WeapFlags = flags & ~T6WeapFlag.ForcedReload;
                    requested = requested || Bit(buttons, 0x1b);
                    if ((ps.WeapFlags & T6WeapFlag.DualReloadLeft) != 0 && ps.BRunLeftGun)
                    {
                        ps.WeapFlags &= ~T6WeapFlag.DualReloadLeft;
                        requested = true;
                    }
                }
                s = state;
                if ((s == 0xd || s == 0xe || s == 0xb) && T6BgWeapons.IsSegmentedReload(defs, weapon) &&
                    Attack(pm.Cmd) && !Attack(pm.Oldcmd))
                {
                    if ((s == 0xd || s == 0xe) && def.iReloadStartTime != 0)
                    {
                        if (0.4f < (float)(def.iReloadStartTime - time) / (float)def.iReloadStartTime)
                            state = 0xf;
                    }
                    else if (s == 0xb)
                        state = 0xc;
                }
                bool begin = false;
                if (requested && AllowReload(ps) != 0)
                    begin = true;
                if (def.fuelTankWeapon && T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) != 0 &&
                    def.iTankLifeTime <= T6BgWeaponsPs.PlayerFuelTankTime(ps, ps.WeaponData) &&
                    CheckForReloadInterferingWeaponStates(pm, pml, ps, state))
                    begin = true;
                if ((T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) == 0 &&
                     T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) != 0 &&
                     CheckForReloadInterferingWeaponStates(pm, pml, ps, state)) || begin)
                    BeginWeaponReload(pm, pml);
            }
        }
        else
        {
            state = 1;
            time = def.iEmptyRaiseTime;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1c);
        }
    }

    // ===== PM_Weapon_AllowReload (server 0x00866b80) =====
    int AllowReload(T6PlayerState ps)
    {
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        bool fuel = def.fuelTankWeapon && T6BgWeaponsPs.GetFuelTankTime(ps, weapon) > 0;
        int clip = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        int poolSlot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon));
        if (poolSlot < 0)
            return 0;
        if (ps.AmmoNotInClip[poolSlot] != 0 && (clip < T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) || fuel))
        {
            if (def.bNoPartialReload)
            {
                int add = T6BgWeapons.GetReloadAmmoAdd(defs, weapon);
                if (add != 0 && add < T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon))
                    return add <= T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) - clip ? 1 : 0;
                if (clip != 0)
                    return 0;
            }
            return 1;
        }
        return 0;
    }

    // ===== PM_Weapon_FinishReload (server 0x00867060) =====
    void FinishReload(T6Pmove pm, int delayedAction)
    {
        var ps = pm.Ps;
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        if (delayedAction != 0)
            ReloadDelayedAction(ps);
        if (time != 0)
            return;
        bool segmented = T6BgWeapons.IsSegmentedReload(defs, weapon);
        if (segmented && Attack(pm.Cmd))
            state = 0xc;
        T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, ps.WeaponData, false);
        if (def.bBoltAction && def.iShotsBeforeRechamber != 0)
            ps.ShotsFiredFromChamber = 0;
        if (FireType(weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
            ClearCharge(ps);
        if ((ps.EFlags & 0x4000) != 0 && T6BgWeaponsPs.WeaponUsedOnVehicle(dvars))
        {
            state = 0x10;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xf);
            time = def.iRaiseTime;
            AddEvent(ps, T6Event.EV_RELOAD_END);
            return;
        }
        if (segmented)
        {
            if (state != 0xc && AllowReload(ps) != 0)
            {
                SetReloadingState(ps);
                return;
            }
            if (def.iReloadEndTime == 0)
            {
                state = 0;
                StartWeaponAnim(ps, 0, ps.BRunLeftGun ? 1 : 0);
                return;
            }
            state = 0x10;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x14);
            time = def.iReloadEndTime;
            AddEvent(ps, T6Event.EV_RELOAD_END);
            return;
        }
        state = 0;
        StartWeaponAnim(ps, 0, ps.BRunLeftGun ? 1 : 0);
    }

    // ===== PM_Weapon_FinishReloadStart (server 0x00866ef0) =====
    void FinishReloadStart(T6Pmove pm, int delayedAction)
    {
        var ps = pm.Ps;
        var def = Def(ps.WeaponData);
        if (delayedAction != 0)
            ReloadDelayedAction(ps);
        if (ps.WeaponTime != 0)
            return;
        if (Attack(pm.Cmd) && T6BgWeapons.IsSegmentedReload(defs, ps.WeaponData))
            ps.Weaponstate = 0xf;
        if ((ps.Weaponstate != 0xf || T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) == 0) && AllowReload(ps) != 0)
        {
            SetReloadingState(ps);
            return;
        }
        T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, ps.WeaponData, false);
        if (def.iReloadEndTime == 0)
        {
            int type = ps.PmType;
            ps.Weaponstate = 0;
            if (type < 10)
                ps.WeapAnim = ~ps.WeapAnim & 0x400;
            if (IsDualWield(ps.WeaponData) && type < 10)
                ps.WeapAnimLeft = ~ps.WeapAnimLeft & 0x400;
            return;
        }
        ps.Weaponstate = 0x10;
        if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x14);
        ps.WeaponTime = def.iReloadEndTime;
        AddEvent(ps, T6Event.EV_RELOAD_END);
    }

    // ===== PM_Weapon_ReloadDelayedAction (server 0x00866cb0) =====
    void ReloadDelayedAction(T6PlayerState ps)
    {
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        if (weapon == 0 || (weapon & 0xff) == 0)
            return;
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        ref int delay = ref RunningDelay(ps);
        if (def.bBoltAction)
        {
            if (def.iShotsBeforeRechamber != 0)
                ps.ShotsFiredFromChamber = 0;
            if (def.bBoltAction && T6BgWeaponsPs.PlayerWeaponNeedsRechambered(ps, weapon))
            {
                T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, false);
                if (FireType(weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
                    ClearCharge(ps);
                AddEvent(ps, T6Event.EV_EJECT_BRASS);
                int s = state;
                if (IsReloadStart(s) && def.iReloadStartAddTime == 0)
                    return;
                if (time != 0)
                {
                    int span;
                    if (IsReloadStart(s))
                    {
                        span = def.iReloadStartAddTime;
                        if (def.iReloadStartTime <= def.iReloadStartAddTime)
                            span = def.iReloadStartTime;
                    }
                    else
                    {
                        int addTime = T6BgWeapons.GetReloadAddTime(defs, weapon);
                        if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) == 0 && def.weapType == T6WeapType.WEAPTYPE_BULLET)
                        {
                            span = T6BgWeapons.GetReloadEmptyTime(defs, weapon);
                            if (def.iReloadEmptyAddTime != 0)
                                addTime = def.iReloadEmptyAddTime;
                        }
                        else
                            span = T6BgWeapons.GetReloadTime(defs, weapon);
                        if (addTime != 0 && addTime < span)
                            span = addTime;
                    }
                    int bolt = def.iRechamberBoltTime;
                    if (span <= bolt)
                        bolt = 1;
                    if (0 < span - bolt)
                    {
                        delay = span - bolt;
                        return;
                    }
                }
                ReloadClip(ps);
                return;
            }
        }
        ReloadClip(ps);
        if (T6BgWeapons.IsDualMag(defs, ps.WeaponData))
        {
            bool quick = T6BgWeaponsPs.PlayerWeaponQuickReload(defs, ps, ps.WeaponData);
            T6BgWeaponsPs.PlayerSetWeaponQuickReload(defs, ps, ps.WeaponData, !quick);
        }
    }

    // ===== PM_ReloadClip (server 0x0086ff00) =====
    void ReloadClip(T6PlayerState ps)
    {
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        ref int state = ref RunningState(ps);
        int startAdd = T6BgWeapons.GetReloadStartAdd(defs, weapon);
        int s = state;
        if (IsReloadStart(s) && startAdd == 0)
            return;
        int pool;
        int poolSlot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon));
        pool = poolSlot < 0 ? 0 : ps.AmmoNotInClip[poolSlot];
        int clip = 0;
        int clipSlot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, weapon));
        if (clipSlot >= 0)
            clip = ps.AmmoInClip[clipSlot];
        if (def.fuelTankWeapon)
        {
            clip = 0;
            if (clipSlot < 0)
                throw new T6WeaponTrap(0x00870013, "PM_ReloadClip: the clip weapon is not held (retail writes through NULL)");
            ps.AmmoInClip[clipSlot] = 0;
        }
        int clipSize = T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon);
        int add = clipSize - clip;
        if (pool < clipSize - clip)
            add = pool;
        s = state;
        if (IsReloadStart(s))
        {
            if (startAdd < clipSize && startAdd < add)
                add = startAdd;
        }
        else
        {
            int ammoAdd = T6BgWeapons.GetReloadAmmoAdd(defs, weapon);
            if (ammoAdd != 0 && ammoAdd < clipSize && ammoAdd < add &&
                ((ps.EFlags & 0x4000) == 0 || !T6BgWeaponsPs.WeaponUsedOnVehicle(dvars)))
                add = ammoAdd;
        }
        if (add != 0)
        {
            T6BgWeaponsAmmo.AddAmmoToPool(defs, ps, weapon, -add);
            T6BgWeaponsAmmo.AddAmmoToClip(defs, ps, weapon, add);
            ps.EFlags2 &= 0xfffffbff;
            if (def.fuelTankWeapon)
                T6BgWeaponsPs.PlayerSetFuelTankTime(ps, ps.WeaponData, 0);
            AddEvent(ps, T6Event.EV_RELOAD_ADDAMMO);
        }
    }

    // ===== PM_SetReloadingState (server 0x00865640) =====
    void SetReloadingState(T6PlayerState ps)
    {
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        bool quick = T6BgWeaponsPs.PlayerWeaponQuickReload(defs, ps, weapon);
        if (def.unlimitedAmmo)
            return;
        int left = ps.BRunLeftGun ? 1 : 0;
        bool emptyEvent = false;
        if ((ps.EFlags & 0x4000) == 0 || !T6BgWeaponsPs.WeaponUsedOnVehicle(dvars))
        {
            if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) != 0 || def.weapType != T6WeapType.WEAPTYPE_BULLET)
            {
                if (!quick)
                {
                    StartWeaponAnim(ps, 0x11, left);
                    time = T6BgWeapons.GetReloadTime(defs, weapon);
                }
                else
                {
                    StartWeaponAnim(ps, 0x15, left);
                    time = T6BgWeapons.GetReloadQuickTime(defs, weapon);
                }
                AddEvent(ps, T6Event.EV_RELOAD);
            }
            else
            {
                if (!quick)
                {
                    StartWeaponAnim(ps, 0x12, left);
                    time = T6BgWeapons.GetReloadEmptyTime(defs, weapon);
                }
                else
                {
                    StartWeaponAnim(ps, 0x16, left);
                    time = T6BgWeapons.GetReloadQuickEmptyTime(defs, weapon);
                }
                emptyEvent = true;
            }
        }
        else
        {
            time = GetWeaponOnVehicleReloadTime(ps);
            if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) != 0 || def.weapType != T6WeapType.WEAPTYPE_BULLET)
                AddEvent(ps, T6Event.EV_RELOAD);
            else
                emptyEvent = true;
        }
        if (emptyEvent)
            AddEvent(ps, T6Event.EV_RELOAD_FROM_EMPTY);
        state = (state == 0xf ? 1 : 0) + 0xb;
        SetWeaponReloadAddAmmoDelay(ps);
    }

    // ===== PM_SetWeaponReloadAddAmmoDelay (server 0x00865470) =====
    void SetWeaponReloadAddAmmoDelay(T6PlayerState ps)
    {
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        ref int delay = ref RunningDelay(ps);
        int span;
        if (IsReloadStart(state))
        {
            int add = def.iReloadStartAddTime;
            if (add == 0)
                span = 0;
            else
            {
                span = def.iReloadStartTime;
                if (add < def.iReloadStartTime)
                    span = add;
            }
        }
        else
        {
            bool quick = T6BgWeaponsPs.PlayerWeaponQuickReload(defs, ps, weapon);
            int addTime = !quick ? T6BgWeapons.GetReloadAddTime(defs, weapon) : T6BgWeapons.GetReloadQuickAddTime(defs, weapon);
            int addLimit;
            if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) == 0 && def.weapType == T6WeapType.WEAPTYPE_BULLET)
            {
                span = T6BgWeapons.GetReloadEmptyTime(defs, weapon);
                if (T6BgWeaponsPs.PlayerWeaponQuickReload(defs, ps, weapon) && def.iReloadQuickEmptyAddTime != 0)
                    addLimit = def.iReloadQuickEmptyAddTime;
                else
                {
                    addLimit = addTime;
                    if (def.iReloadEmptyAddTime != 0)
                        addLimit = def.iReloadEmptyAddTime;
                }
            }
            else
            {
                span = T6BgWeapons.GetReloadTime(defs, weapon);
                addLimit = addTime;
            }
            if (addLimit != 0 && addLimit < span)
                span = addLimit;
        }
        if (!def.bBoltAction || !T6BgWeaponsPs.PlayerWeaponNeedsRechambered(ps, weapon))
        {
            if (span != 0)
                delay = span;
        }
        else
        {
            if (span == 0)
                span = time;
            if (def.iRechamberBoltTime < span)
                span = def.iRechamberBoltTime;
            if (span == 0)
                span = 1;
            delay = span;
        }
        if ((ps.EFlags & 0x4000) != 0 && !dvars.PlayerDisableWeaponsOnVehicle)
            delay = GetWeaponOnVehicleReloadTime(ps);
    }

    // ===== PM_BeginWeaponReload (server 0x008658c0) =====
    void BeginWeaponReload(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        ref int state = ref RunningState(ps);
        ref int time = ref RunningTime(ps);
        ref uint shotCount = ref (ps.BRunLeftGun ? ref ps.WeaponShotCountLeft : ref ps.WeaponShotCount);
        uint weapon = RunningWeapon(ps);
        int s = state;
        uint index = weapon & 0xff;
        var def = Def(weapon);
        bool stateOk = s == 0 || (0x3b < s && s < 0x40) || s == 6 || s == 0x28 || s == 7 || s == 8 ||
                       (0x23 < s && s < 0x27) || (0x37 < s && s < 0x3b);
        if (stateOk && weapon != 0 && index != 0 && index < (uint)defs.LastParsedWeaponIndex + 1 &&
            (ps.EFlags2 & 0x10000000) == 0 && !MantleWeaponEquipped(pm))
        {
            shotCount = 0;
            AddEvent(ps, T6Event.EV_RESET_ADS);
            AddEvent(ps, T6Event.EV_RELOAD_START_NOTIFY);
            if (FireType(weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
                ResetChargeShotWeapon(ps);
            int left = ps.BRunLeftGun ? 1 : 0;
            if ((ps.EFlags & 0x4000) == 0 || !T6BgWeaponsPs.WeaponUsedOnVehicle(dvars))
            {
                if (def.iReloadStartTime == 0 || !T6BgWeapons.IsSegmentedReload(defs, weapon))
                    SetReloadingState(ps);
                else
                {
                    StartWeaponAnim(ps, 0x13, left);
                    time = def.iReloadStartTime;
                    if (dvars.TuEnforceRechamberOnSwitch && def.bBoltAction &&
                        T6BgWeaponsPs.PlayerWeaponNeedsRechambered(ps, weapon))
                        state = 0xe;
                    else
                        state = 0xd;
                    AddEvent(ps, T6Event.EV_RELOAD_START);
                    SetWeaponReloadAddAmmoDelay(ps);
                }
            }
            else
            {
                StartWeaponAnim(ps, 0xe, left);
                time = def.iDropTime;
                state = 0xd;
                AddEvent(ps, T6Event.EV_RELOAD_START);
            }
            bool clipOnly = Def(weapon).bClipOnly;
            if (IsDualWield(weapon))
            {
                if (clipOnly)
                    return;
                if (!PlayDWThirdPersonReload(ps))
                    return;
            }
            else if (clipOnly)
                return;
            host.AnimScriptEvent(pm, pml, T6AnimEvent.Reload, 0, 1);
        }
    }

    // ===== PM_CheckForReloadInterferingWeaponStates (server 0x00867390) =====
    bool CheckForReloadInterferingWeaponStates(T6Pmove pm, T6Pml pml, T6PlayerState ps, int weaponState)
    {
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        switch (weaponState)
        {
            case 1: case 2: case 3: case 4: case 5: case 0xb: case 0xc: case 0x10: case 0x2f:
                break;
            default:
                if (weaponState != 6 && weaponState != 0x28 && 2 >= (uint)(weaponState - 0x24) == false &&
                    weaponState != 0x2c && weaponState != 0x2d && weaponState != 0x2e && (ps.EFlags & 0x300) == 0 &&
                    !def.unlimitedAmmo && (!def.bNoADSAutoReload || ps.FWeaponPosFrac != 1.0f))
                    return true;
                break;
            case 0xd: case 0xe: case 0xf:
                if (pm.ProneChange != 0)
                {
                    bool dual = IsDualWield(ps.WeaponData);
                    bool clipOnly = def.bClipOnly;
                    if (dual)
                    {
                        if (clipOnly)
                            return false;
                        if (!PlayDWThirdPersonReload(ps))
                            return false;
                    }
                    else if (clipOnly)
                        return false;
                    host.AnimScriptEvent(pm, pml, T6AnimEvent.Reload, 0, 1);
                }
                break;
        }
        return false;
    }

    // ===== PM_GetWeaponOnVehicleReloadTime (server 0x00865390) =====
    int GetWeaponOnVehicleReloadTime(T6PlayerState ps)
    {
        uint weapon = RunningWeapon(ps);
        var def = Def(weapon);
        int reload = T6BgWeapons.GetReloadTime(defs, weapon);
        int raise = def.iRaiseTime;
        int drop = def.iDropTime;
        int scaled = T6PmoveMath.Cvttss2si((float)(reload - raise - drop) * dvars.BgWeaponOffscreenReloadScale);
        if (scaled < 0)
            scaled = reload;
        if (scaled < 500)
            scaled = 500;
        if (!T6BgWeapons.IsSegmentedReload(defs, weapon) || 1999 < scaled)
            return scaled;
        return 2000;
    }

    // ===== BG_PlayDWThirdPersonReload (server 0x00865850) =====
    bool PlayDWThirdPersonReload(T6PlayerState ps)
    {
        if (!IsDualWield(ps.WeaponData))
            return false;
        uint left = DualWieldWeapon(ps.WeaponData);
        if (ps.Weaponstate == 0xb && ps.WeaponstateLeft == 0xb)
            if (T6BgWeapons.GetReloadTime(defs, ps.WeaponData) >> 1 < ps.WeaponTime &&
                T6BgWeapons.GetReloadTime(defs, left) >> 1 < ps.WeaponTimeLeft)
                return true;
        return false;
    }

    // ===== PM_Weapon_CheckFuelTime (server 0x008672c0) =====
    void CheckFuelTime(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        var def = Def(ps.WeaponData);
        ref int state = ref (ps.BRunLeftGun ? ref ps.WeaponstateLeft : ref ps.Weaponstate);
        int s = state;
        if (def.fuelTankWeapon && T6WeaponStates.IsFiringOrRechamber(s))
        {
            T6BgWeaponsPs.AddFuelTankTime(ps, ps.WeaponData, pml.Msec);
            int life = def.iTankLifeTime;
            if (life < T6BgWeaponsPs.GetFuelTankTime(ps, ps.WeaponData))
            {
                T6BgWeaponsPs.PlayerSetFuelTankTime(ps, ps.WeaponData, life);
                int slot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, ps.WeaponData));
                if (slot < 0)
                    throw new T6WeaponTrap(0x00867320, "PM_Weapon_CheckFuelTime: the clip weapon is not held (retail writes address 0)");
                ps.AmmoInClip[slot] = 0;
                state = 0;
            }
        }
    }

    // ===== BG_CheckIfDualWieldEmpty (server 0x00866350) =====
    // True when either gun still has rounds in its clip (the name is retail's; it answers "dual wield not empty").
    bool CheckIfDualWieldEmpty(T6PlayerState ps)
    {
        int slot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, ps.WeaponData));
        if (slot >= 0 && ps.AmmoInClip[slot] != 0)
            return true;
        int leftSlot = T6BgWeaponsAmmo.FindHeld(ps,
            T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, DualWieldWeapon(ps.WeaponData)));
        return leftSlot >= 0 && ps.AmmoInClip[leftSlot] != 0;
    }

    // ===== BG_SwitchWeaponsIfEmpty (server 0x008663c0) =====
    void SwitchWeaponsIfEmpty(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        if (!def.unlimitedAmmo && (ps.WeapFlags & T6WeapFlag.CyclingDisabled) == 0)
        {
            if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) == 0 &&
                T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, ps.WeaponData) == 0)
            {
                if (!CheckIfDualWieldEmpty(ps) && !def.hasDetonator &&
                    def.guidedMissileType != T6GuidedMissile.MISSILE_GUIDANCE_TVGUIDED &&
                    def.guidedMissileType != T6GuidedMissile.MISSILE_GUIDANCE_WIREGUIDED)
                    AddEvent(ps, T6Event.EV_NOAMMO);
            }
        }
    }
}
