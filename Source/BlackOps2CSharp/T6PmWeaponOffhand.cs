using System.Numerics;

namespace T6.Game;

// PM_Weapon: offhand weapons (grenades, equipment), melee and the grenade throw.

internal sealed partial class T6PmWeapon
{
    // ===== PM_UpdateGrenadeThrow (server 0x0086bc50) =====
    bool UpdateGrenadeThrow(T6Pmove pm, T6PlayerState ps, T6Pml pml)
    {
        uint offhandFlag = ps.WeapFlags & T6WeapFlag.OffhandActive;
        uint weapon;
        if (offhandFlag == 0)
        {
            weapon = ps.WeaponData;
            if ((weapon & 0xff) == 0)
                return false;
        }
        else
            weapon = ps.OffHandWeaponData;
        var def = Def(weapon);
        int type = def.weapType;
        if ((type != T6WeapType.WEAPTYPE_GRENADE && type != T6WeapType.WEAPTYPE_MINE) || ps.GrenadeTimeLeft < 1)
            return false;
        if (def.bCookOffHold)
        {
            if (host.HostMigrationActive)
                return false;
            ps.GrenadeTimeLeft -= pml.Msec;
        }
        if (3 < ps.Waterlevel && offhandFlag != 0 && ps.Weaponstate == 0x1a)
        {
            ps.Weaponstate = 0x18;
            T6BgWeaponsAmmo.WeaponUseAmmo(defs, ps, weapon, 1);
            return false;
        }
        if (0 < ps.GrenadeTimeLeft)
            return false;
        weapon = ps.OffHandWeaponData;
        ps.GrenadeTimeLeft = -1;
        AddEvent(ps, T6Event.EV_GRENADE_SUICIDE, unchecked((int)weapon));
        if ((pm.SessionModeState & 0x10) != 0)
        {
            T6PmWeaponState.Idle(ps);
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 1);
            ps.ThrowBackGrenadeTimeLeft = 0;
            ps.ThrowBackGrenadeOwner = 0x3ff;
            if (!HasPlayerWeapon(ps, weapon))
                return true;
        }
        if (ps.ThrowBackGrenadeOwner == 0x3ff)
            T6BgWeaponsAmmo.WeaponUseAmmo(defs, ps, weapon, 1);
        return true;
    }

    // ===== PM_Weapon_CheckForGrenadeThrowCancel (server 0x0086bef0) =====
    void CheckForGrenadeThrowCancel(T6Pmove pm)
    {
        var ps = pm.Ps;
        if (ps.Weaponstate == 0x17)
        {
            var offDef = Def(ps.OffHandWeaponData);
            if (!offDef.holdButtonToThrow)
            {
                if (!offDef.offhandHoldIsCancelable)
                    return;
                if (!Bit(pm.Cmd.ButtonBits1, 0xe))
                    return;
            }
            else
            {
                uint bits = pm.Cmd.ButtonBits0;
                if (Bit(bits, 0x11))
                    return;
                if (Bit(bits, 0x10))
                    return;
            }
            OffHandEnd(ps);
        }
        else if (ps.Weaponstate == 0x16 && Def(ps.OffHandWeaponData).offhandHoldIsCancelable)
        {
            if (!Bit(pm.Cmd.ButtonBits1, 0xe))
                return;
            OffHandEnd(ps);
            return;
        }
        int s = ps.Weaponstate;
        uint weapon = !T6WeaponStates.IsOffhand(s) ? ps.WeaponData : ps.OffHandWeaponData;
        var def = Def(weapon);
        if ((def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE) &&
            (def.offhandHoldIsCancelable ||
             ((ps.WeaponData & 0xff) != 0 &&
              (s == 6 || s == 7 || s == 8 || s == 0x28 || T6WeaponStates.IsMelee(s)) && def.holdButtonToThrow)) &&
            !Attack(pm.Cmd) && (!def.offhandHoldIsCancelable || Bit(pm.Cmd.ButtonBits1, 0xe)) &&
            def.offhandSlot != T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT)
        {
            T6PmWeaponState.Idle(ps);
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 1);
        }
    }

    // ===== PM_Weapon_CheckForOffHand (server 0x0086b960) =====
    void CheckForOffHand(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        if (!(ps.Waterlevel < 4 && (ps.EFlags & 0x300) == 0 && (ps.WeapFlags & T6WeapFlag.WeaponsDisabled) == 0 &&
              (ps.WeapFlags & T6WeapFlag.OffhandDisabled) == 0 && !T6BgWeaponsPs.UsingVehicleWeapon(dvars, ps) &&
              (ps.PmFlags & T6PmFlags.Sprint) == 0 && !IsHoldingGrenade(pm) && s != 3 && s != 4 && s != 5 &&
              (s < 0x16 || 0x1d < s || s == 0x1d) && (s < 0x31 || 0x33 < s) && (s < 0x38 || 0x3a < s) &&
              (s < 0x1e || 0x22 < s) && (ps.EFlags2 & 0x10000000) == 0 && (ps.LinkFlags & 4) == 0 &&
              (ps.WeapFlags & T6WeapFlag.TvGuidedInFlight) == 0))
            return;
        if (HasPlayerWeapon(ps, pm.Cmd.OffHandWeapon))
            ps.OffHandWeaponData = pm.Cmd.OffHandWeapon;
        uint bits = pm.Cmd.ButtonBits0;
        int slot;
        if (!Bit(bits, 0x11) || Bit(pm.Oldcmd.ButtonBits0, 0x11))
        {
            if (!Bit(bits, 0x10))
                return;
            if ((pm.Oldcmd.ButtonBits0 & 0x10000) != 0)
                return;
            slot = T6OffhandSlot.OFFHAND_SLOT_TACTICAL_GRENADE;
        }
        else
            slot = T6OffhandSlot.OFFHAND_SLOT_LETHAL_GRENADE;
        uint weapon = T6BgWeaponsPs.GetFirstAvailableOffhand(defs, ps, slot, (pm.SessionModeState & 0x10) != 0);
        if ((weapon & 0xff) != 0)
        {
            var def = Def(weapon);
            if (def.isTacticalInsertion != 0)
                ps.WeapFlags &= ~T6WeapFlag.PlacementBlocked;
            if (def.weapType == T6WeapType.WEAPTYPE_GRENADE && !WeaponAllowPlant(pm, weapon, true))
            {
                AddEvent(ps, T6Event.EV_CANNOTPLANT, unchecked((int)weapon));
                return;
            }
            AddEvent(ps, T6Event.EV_SWITCH_OFFHAND, unchecked((int)weapon));
            ps.OffHandWeaponData = weapon;
            if (def.weapType != T6WeapType.WEAPTYPE_GRENADE && def.weapType != T6WeapType.WEAPTYPE_MINE)
                host.ComErrorDrop($"[{T6BgWeaponsAttach.GetWeaponName(defs, weapon)}] Only grenades and mines are currently supported for off hand use\n");
            if (def.offhandClass == T6OffhandClass.OFFHAND_CLASS_NONE)
                host.ComErrorDrop($"[{T6BgWeaponsAttach.GetWeaponName(defs, ps.OffHandWeaponData)}] No offhand class set\n");
            if (ps.CursorHintEntIndex == 0x3ff && ((ps.WeaponData & 0xff) == 0 || ps.Weaponstate == 0x1d))
            {
                OffHandPrepare(pm, pml);
                return;
            }
            OffHandInit(ps);
            return;
        }
        SendEmptyOffhandEvent(ps, slot);
    }

    // ===== PM_Weapon_OffHandInit (server 0x0086b130) =====
    void OffHandInit(T6PlayerState ps)
    {
        if (ps.Waterlevel < 4)
        {
            AddEvent(ps, T6Event.EV_WEAPON_SWITCH_STARTED, unchecked((int)ps.OffHandWeaponData));
            ps.WeapFlags &= ~T6WeapFlag.OffhandActive;
            ps.Weaponstate = 0x16;
            ps.WeaponDelay = 0;
            if ((ps.WeaponData & 0xff) != 0)
                ps.WeapFlags |= T6WeapFlag.HolsteredForOffhand;
            ps.ThrowBackGrenadeOwner = 0x3ff;
            AddEvent(ps, T6Event.EV_RESET_ADS);
            ps.PmFlags &= 0xffffffef;
        }
    }

    // ===== PM_Weapon_OffHandPrepare (server 0x0086b1f0) =====
    void OffHandPrepare(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        if (3 < ps.Waterlevel)
            return;
        if ((ps.WeaponData & 0xff) != 0)
            return;
        uint offhand = ps.OffHandWeaponData;
        var def = Def(offhand);
        ps.Weaponstate = 0x17;
        ps.WeapFlags |= T6WeapFlag.OffhandActive;
        ps.WeapFlags &= ~T6WeapFlag.HolsteredForOffhand;
        ps.WeaponTime = def.iHoldFireTime;
        ps.WeaponDelay = 0;
        if (ps.ThrowBackGrenadeOwner == 0x3ff)
        {
            if (!def.hasDetonator || T6BgWeaponsAmmo.WeaponAmmo(defs, ps, offhand) != 0)
            {
                AddEvent(ps, T6Event.EV_PREP_OFFHAND, unchecked((int)offhand));
                SetAnimBoth(ps, 0x29);
                if ((ps.WeaponData & 0xff) == 0)
                {
                    int ev = def.offhandClass == T6OffhandClass.OFFHAND_CLASS_GEAR ? T6AnimEvent.RaiseWeapon : T6AnimEvent.PrimeGrenade;
                    host.AnimScriptEvent(pm, pml, ev, 1, 1);
                }
            }
            else
            {
                ps.Weaponstate = 0x19;
                ps.WeaponTime = def.iDetonateTime;
                ps.WeaponDelay = def.iDetonateDelay;
                if (ps.PmType < 10)
                    ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x2a);
            }
        }
        else if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x18);
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
    }

    // ===== PM_Weapon_OffHandHold (server 0x0086b3b0) =====
    void OffHandHold(T6PlayerState ps)
    {
        ps.WeapFlags |= T6WeapFlag.OffhandActive;
        int owner = ps.ThrowBackGrenadeOwner;
        ps.WeaponTime = 0;
        ps.WeaponDelay = 0;
        ps.Weaponstate = 0x1a;
        if (owner == 0x3ff)
            ps.GrenadeTimeLeft = Def(ps.OffHandWeaponData).fuseTime;
    }

    // ===== PM_Weapon_OffHandStart (server 0x0086b400) =====
    void OffHandStart(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        var def = Def(ps.OffHandWeaponData);
        if (def.weapType == T6WeapType.WEAPTYPE_GRENADE && !WeaponAllowPlant(pm, ps.OffHandWeaponData, false))
        {
            AddEvent(ps, T6Event.EV_CANNOTPLANT, unchecked((int)ps.OffHandWeaponData));
            OffHandEnd(ps);
            return;
        }
        if (!def.holdButtonToThrow &&
            (Bit(pm.Oldcmd.ButtonBits0, 0x11) || (pm.Oldcmd.ButtonBits0 & 0x10000) != 0) &&
            (Bit(pm.Cmd.ButtonBits0, 0x11) || (pm.Cmd.ButtonBits0 & 0x10000) != 0))
        {
            if (def.offhandHoldIsCancelable && Bit(pm.Cmd.ButtonBits1, 0xe))
            {
                OffHandEnd(ps);
                return;
            }
            uint bits0 = pm.Cmd.ButtonBits0, bits1 = pm.Cmd.ButtonBits1;
            if (def.offhandClass != T6OffhandClass.OFFHAND_CLASS_SMOKE_GRENADE ||
                (!Bit(bits0, 1) && (bits0 & 1) == 0 && (bits1 & 0x80000000u) == 0 && !Bit(bits1, 0x1e)))
            {
                ps.WeaponDelay = 1;
                return;
            }
        }
        if (!def.isHoldUseGrenade)
        {
            ps.SmokeColorIndex = 0x37;
            if (Bit(pm.Cmd.ButtonBits0, 1))
                ps.SmokeColorIndex = 0x31;
            if ((pm.Cmd.ButtonBits0 & 1) != 0)
                ps.SmokeColorIndex = 0x32;
            if ((pm.Cmd.ButtonBits1 & 0x80000000u) != 0)
                ps.SmokeColorIndex = 0x34;
            if (Bit(pm.Cmd.ButtonBits1, 0x1e))
                ps.SmokeColorIndex = 0x33;
            if (ps.SmokeColorIndex != 0x37 && def.offhandClass == T6OffhandClass.OFFHAND_CLASS_SMOKE_GRENADE)
                host.CbufAddText(pm.LocalClientNum, "-smoke\n");
            ps.Weaponstate = 0x18;
            ps.WeaponTime = T6BgWeapons.GetFireTime(defs, ps.OffHandWeaponData);
            ps.WeapFlags |= T6WeapFlag.OffhandActive;
            ps.WeaponDelay = def.iFireDelay;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 2);
            host.AnimScriptEvent(pm, pml, T6AnimEvent.FireWeapon, 0, 1);
            return;
        }
        OffHandHoldUse(pm, pml);
    }

    // ===== PM_Weapon_OffHand (server 0x0086b600) =====
    void OffHand(T6Pmove pm)
    {
        var ps = pm.Ps;
        uint offhand = ps.OffHandWeaponData;
        if (3 < ps.Waterlevel)
        {
            AddEvent(ps, T6Event.EV_GRENADE_DROP, unchecked((int)offhand));
            ps.WeapFlags &= ~T6WeapFlag.OffhandActive;
            ps.WeapFlags |= T6WeapFlag.SwimLowered;
            ps.PmFlags &= 0xfffffdff;
            ps.Weaponstate = 0x2f;
            return;
        }
        if (Def(offhand).weapType == T6WeapType.WEAPTYPE_GRENADE && !WeaponAllowPlant(pm, offhand, false))
        {
            AddEvent(ps, T6Event.EV_CANNOTPLANT, unchecked((int)ps.OffHandWeaponData));
            OffHandEnd(ps);
            return;
        }
        AddEvent(ps, T6Event.EV_USE_OFFHAND, unchecked((int)ps.OffHandWeaponData));
        if (ps.ThrowBackGrenadeOwner == 0x3ff)
        {
            if (T6BgWeaponsAmmo.WeaponAmmo(defs, ps, ps.OffHandWeaponData) == 0)
                AddEvent(ps, T6Event.EV_EMPTY_OFFHAND);
            else
                T6BgWeaponsAmmo.WeaponUseAmmo(defs, ps, ps.OffHandWeaponData, 1);
        }
        ps.WeapFlags |= T6WeapFlag.OffhandActive;
        ps.Weaponstate = 0x1b;
    }

    // ===== PM_Weapon_OffHandEnd (server 0x0086b790) =====
    void OffHandEnd(T6PlayerState ps)
    {
        uint index = ps.WeaponData & 0xff;
        if (index == 0)
        {
            ps.WeapFlags |= T6WeapFlag.RaiseAfterOffhand;
            ps.WeaponTime = 0;
            ps.WeaponDelay = 1;
        }
        else
        {
            bool empty = T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps);
            int type = ps.PmType;
            ps.WeaponTime = Def(ps.WeaponData).quickRaiseTime;
            ps.WeaponDelay = 0;
            if (!empty)
            {
                if (type < 10)
                    ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1a);
            }
            else if (type < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1c);
            if (IsDualWield(ps.WeaponData) && type < 10)
                ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, 0x1a);
        }
        ps.WeapFlags &= ~T6WeapFlag.OffhandActive;
        ps.WeapFlags &= ~T6WeapFlag.HolsteredForOffhand;
        ps.PmFlags &= 0xfffffdff;
        ps.ThrowBackGrenadeTimeLeft = 0;
        ps.ThrowBackGrenadeOwner = 0x3ff;
        ps.Weaponstate = 0x1d;
    }

    // ===== PM_Weapon_OffHand_HoldUse (server 0x0086b0b0) =====
    void OffHandHoldUse(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        ps.WeaponTime = Def(ps.OffHandWeaponData).quickDropTime;
        ps.WeaponDelay = 0;
        if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xe);
        host.AnimScriptEvent(pm, pml, T6AnimEvent.DropWeapon, 0, 1);
        ps.WeapFlags |= T6WeapFlag.OffhandActive;
        ps.Weaponstate = 0x1b;
    }

    // ===== PM_SendEmtpyOffhandEvent (server 0x0086b890) =====
    void SendEmptyOffhandEvent(T6PlayerState ps, int offhandSlot)
    {
        AddEvent(ps, T6Event.EV_EMPTY_OFFHAND);
        uint equipped = T6BgWeaponsPs.GetFirstEquippedOffhand(defs, ps, offhandSlot);
        if ((equipped & 0xff) != 0)
        {
            if (offhandSlot == T6OffhandSlot.OFFHAND_SLOT_LETHAL_GRENADE)
            {
                AddEvent(ps, T6Event.EV_NO_FRAG_GRENADE_HINT);
                return;
            }
            if (offhandSlot == T6OffhandSlot.OFFHAND_SLOT_TACTICAL_GRENADE)
                AddEvent(ps, T6Event.EV_NO_SPECIAL_GRENADE_HINT);
        }
    }

    // ===== PM_Weapon_CheckForMelee (server 0x0086a720) =====
    void CheckForMelee(T6Pmove pm, T6Pml pml, int delayedAction)
    {
        var ps = pm.Ps;
        var cmd = pm.Cmd;
        var oldcmd = pm.Oldcmd;
        bool lastInputZero = cmd.LastInput == 0;
        int leftShift = 0x18, rightShift = 0;
        if (IsDualWield(ps.WeaponData))
        {
            leftShift = lastInputZero ? 0x18 : 0;
            rightShift = lastInputZero ? 0 : 0x18;
        }
        bool meleeButton = Bit(cmd.ButtonBits0, 0x1d);
        bool meleeRight = meleeButton || (cmd.ButtonBits0 & (0x80000000u >> rightShift)) != 0;
        uint pmFlags = ps.PmFlags;
        bool meleeLeft = (cmd.ButtonBits0 & (0x80000000u >> leftShift)) != 0;
        if ((pmFlags & T6PmFlags.Ladder) != 0 || (pmFlags & T6PmFlags.LadderWas) != 0 ||
            (ps.WeapFlags & T6WeapFlag.WeaponsDisabled) != 0)
            return;
        var def = Def(ps.WeaponData);
        bool isMelee = def.weapType == T6WeapType.WEAPTYPE_MELEE;
        bool useAsMelee = T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, ps.WeaponData);
        uint meleeWeapon = useAsMelee ? ps.WeaponData : ps.MeleeWeaponData;
        var meleeDef = Def(meleeWeapon);
        int s = ps.Weaponstate;
        if (!((ps.EFlags & 0x4000) == 0 && ps.VehicleStateEntity == 0x3ff && (s < 0x16 || 0x1d < s) && s != 0x2a && s != 0x2b &&
              (s < 0x31 || 0x33 < s) && (s < 0x1e || 0x22 < s) && (pmFlags & T6PmFlags.Mantle) == 0 &&
              (!host.IsClientConsole || isMelee || !Attack(cmd))))
            return;
        uint dualWeapon = DualWieldWeapon(ps.WeaponData);
        bool leftHandMelee = Bit(cmd.ButtonBits0, 7);
        if (!((!leftHandMelee || !IsDualWield(ps.WeaponData) || Def(dualWeapon).weapType == T6WeapType.WEAPTYPE_MELEE) &&
              (((!isMelee || !Attack(cmd)) && !meleeButton && !leftHandMelee) || CheckFriendlyFire(pm) == 0)))
            return;
        s = ps.Weaponstate;
        if (T6WeaponStates.IsMelee(s) &&
            ((cmd.ButtonBits0 & (0x80000000u >> rightShift)) != 0 || Bit(cmd.ButtonBits0, 0x1d)))
            meleeRight = false;
        int sLeft = ps.WeaponstateLeft;
        if (T6WeaponStates.IsMelee(sLeft) && (cmd.ButtonBits0 & (0x80000000u >> leftShift)) != 0)
            meleeLeft = false;
        if (!IsDualWield(ps.WeaponData))
            meleeLeft = false;
        uint bits0 = cmd.ButtonBits0;
        if (meleeDef.iMeleeDamage != 0 && delayedAction == 0 &&
            (ps.WeaponDelay == 0 || T6WeaponStates.IsReload(s)) &&
            ((Bit(bits0, 0x1d) && !Bit(oldcmd.ButtonBits0, 0x1d)) ||
             (IsDualWield(ps.WeaponData) && Bit(bits0, 7) && !Bit(oldcmd.ButtonBits0, 7)) ||
             (isMelee && Attack(cmd) && !Attack(oldcmd))) &&
            (ps.FWeaponPosFrac <= 0.0f ||
             (def.overlayReticle == T6OverlayReticle.WEAPOVERLAYRETICLE_NONE && !T6BgWeaponsPs.UsingVariableZoomWeapon(defs, ps))) &&
            !string.IsNullOrEmpty(defs.XAnimName(meleeWeapon, 9)) && (ps.EFlags2 & 0x10000000) == 0 &&
            (s < 1 || 5 < s) && (meleeRight || meleeLeft))
        {
            MeleeChargeStart(pm, pml);
            MeleeInit(pm, pml, meleeRight, meleeLeft);
        }
    }

    internal void MeleeChargeUpdate(T6Pmove pm, T6Pml pml, IT6PmoveWorld world) =>
        T6PmoveShared.MeleeChargeUpdate(pm, pml, world, dvars);

    // ===== PM_MeleeChargeStart (server 0x00850520) =====
    void MeleeChargeStart(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.MeleeCharge) == 0 && pm.Cmd.MeleeChargeEnt != 0x3ff && ps.PmType == 0 &&
            (ps.EFlags & 0x300) == 0 && (ps.PmFlags & 0xc) == 0 && !IsInAir(pm, pml))
        {
            ps.PmFlags |= T6PmFlags.MeleeCharge;
            ps.MeleeChargeTime = 0;
            ps.MeleeChargeEnt = pm.Cmd.MeleeChargeEnt;
            ps.MeleeChargeDist = pm.Cmd.MeleeChargeDist;
            return;
        }
        MeleeChargeClear(ps);
    }

    // ===== PM_MeleeChargeClear (server 0x00850390) =====
    void MeleeChargeClear(T6PlayerState ps)
    {
        ps.PmFlags &= 0xfffdffff;
        ps.MeleeChargeDist = 0;
        ps.MeleeChargeTime = 0;
        ps.MeleeChargeEnt = 0x3ff;
        if (dvars.PlayerBayonetLaunchProof)
        {
            float cap = dvars.PlayerBayonetLaunchZCap;
            float z = ps.Velocity.Z;
            if (0.0f <= cap - z)
                cap = z;
            ps.Velocity = new System.Numerics.Vector3(ps.Velocity.X, ps.Velocity.Y, cap);
        }
    }

    // ===== PM_IsInAir (server 0x0084d110) =====
    static bool IsInAir(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        if (ps.GroundEntityNum == 0x3ff && ps.PmType != 1 && ps.PmType != 7)
            return pml.AlmostGroundPlane == 0;
        return false;
    }

    // ===== PM_Weapon_MeleeInit (server 0x0086a430) =====
    void MeleeInit(T6Pmove pm, T6Pml pml, bool right, bool left)
    {
        var ps = pm.Ps;
        uint meleeWeapon = T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, ps.WeaponData) ? ps.WeaponData : ps.MeleeWeaponData;
        var def = Def(meleeWeapon);
        float range = def.bHasBayonet ? dvars.PlayerBayonetRange : dvars.PlayerMeleeRange;
        bool charge = (ps.PmFlags & T6PmFlags.MeleeCharge) != 0 && range < (float)ps.MeleeChargeDist;
        bool empty = T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps);
        if (charge)
        {
            if (left)
            {
                ps.WeaponTimeLeft = def.meleeChargeTime;
                ps.WeaponDelayLeft = def.meleeChargeDelay;
            }
            else
            {
                ps.WeaponTime = def.meleeChargeTime;
                ps.WeaponDelay = def.meleeChargeDelay;
            }
            if (!empty)
            {
                if (ps.PmType < 10)
                    ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xc);
            }
            else if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xd);
        }
        else
        {
            if (left)
            {
                ps.WeaponTimeLeft = def.iMeleeTime;
                ps.WeaponDelayLeft = def.iMeleeDelay;
                if (ps.PmType < 10)
                    ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, 2);
            }
            if (right)
            {
                ps.WeaponTime = def.iMeleeTime;
                ps.WeaponDelay = def.iMeleeDelay;
                if (!empty)
                {
                    if (ps.PmType < 10)
                        ps.WeapAnim = ToggleAnim(ps.WeapAnim, 10);
                }
                else if (ps.PmType < 10)
                    ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xb);
            }
        }
        bool hasModel = defs.HasGunModel(meleeWeapon, 0);
        int ev;
        if (def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
            ev = T6AnimEvent.MeleeAttack;
        else if (!hasModel || !charge)
        {
            if (!left)
            {
                host.AnimScriptEvent(pm, pml, !hasModel ? T6AnimEvent.MeleeAttack : T6AnimEvent.KnifeMelee, 0, 1);
                goto after;
            }
            ev = T6AnimEvent.MeleeLeft;
        }
        else
            ev = T6AnimEvent.KnifeMeleeCharge;
        host.AnimScriptEvent(pm, pml, ev, 0, 1);
        if (left)
            ps.WeaponstateLeft = 0x13;
    after:
        if (right)
            ps.Weaponstate = 0x13;
        AddEvent(ps, T6Event.EV_MELEE_SWIPE);
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
    }

    // ===== PM_Weapon_MeleeFire (server 0x0086a3c0) =====
    static void MeleeFire(T6PlayerState ps, int leftGun)
    {
        if (leftGun == 0)
            ps.Weaponstate = 0x14;
        else
            ps.WeaponstateLeft = 0x14;
        AddEvent(ps, T6Event.EV_FIRE_MELEE);
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            ps.PmFlags |= T6PmFlags.WeaponProneRaise;
    }

    // ===== PM_Weapon_MeleeEnd (server 0x0086a290) =====
    void MeleeEnd(T6PlayerState ps, int leftGun)
    {
        var def = Def(ps.WeaponData);
        bool useAsMelee = T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, ps.WeaponData);
        var meleeDef = useAsMelee ? def : Def(ps.MeleeWeaponData);
        if (ReferenceEquals(def, meleeDef))
        {
            if (!IsDualWield(ps.WeaponData))
            {
                T6PmWeaponState.Idle(ps);
                return;
            }
            if (leftGun == 0)
            {
                ps.WeaponTime = 0;
                ps.WeaponDelay = 0;
                ps.Weaponstate = 0;
                if (ps.PmType < 10)
                    ps.WeapAnim = ~ps.WeapAnim & 0x400;
            }
            else
            {
                ps.WeaponTimeLeft = 0;
                ps.WeaponDelayLeft = 0;
                ps.WeaponstateLeft = 0;
                if (ps.PmType < 10)
                    ps.WeapAnimLeft = ~ps.WeapAnimLeft & 0x400;
            }
        }
        else
        {
            if (leftGun == 0)
            {
                ps.Weaponstate = 0x15;
                ps.WeaponTime = def.quickRaiseTime;
                ps.WeaponDelay = 0;
            }
            else
            {
                ps.WeaponstateLeft = 0x15;
                ps.WeaponTimeLeft = def.quickRaiseTime;
                ps.WeaponDelayLeft = 0;
            }
            if (ps.Waterlevel < 4 && ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x1a);
            if ((ps.PmFlags & T6PmFlags.Prone) != 0)
                ps.PmFlags |= T6PmFlags.WeaponProneRaise;
        }
    }
}
