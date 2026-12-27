namespace T6.Game;

// PM_Weapon: the movement-linked weapon states (sprint, dive-to-prone, slide, deploy, crawl, swim), the riotshield and the
// mantle / prone interruptions.

internal sealed partial class T6PmWeapon
{
    // ===== TurretNVGTrigger (server 0x00850ef0) =====
    static void TurretNvgTrigger(T6Pmove pm)
    {
        var ps = pm.Ps;
        if (!Bit(pm.Oldcmd.ButtonBits0, 0xd) && Bit(pm.Cmd.ButtonBits0, 0xd))
        {
            if ((ps.WeapFlags & 0x40) == 0)
            {
                ps.WeapFlags |= 0x40;
                AddEvent(ps, T6Event.EV_NIGHTVISION_WEAR);
            }
            else
            {
                ps.WeapFlags &= 0xffffffbf;
                AddEvent(ps, T6Event.EV_NIGHTVISION_REMOVE);
            }
        }
    }

    // ===== PM_Weapon_CheckForSprint (server 0x0086cd80) =====
    void CheckForSprint(T6Pmove pm)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        int sLeft = ps.WeaponstateLeft;
        if (ps.Waterlevel < 4 && (pm.Cmd.WeaponData & 0xff) != 0 && s != 6 && s != 7 && s != 8 && s != 0x28 &&
            !T6WeaponStates.IsMelee(s) && sLeft != 6 && sLeft != 7 && sLeft != 8 && sLeft != 0x28 &&
            !T6WeaponStates.IsMelee(sLeft) && !T6WeaponStates.IsRaiseOrDrop(s) && !T6WeaponStates.IsOffhand(s) &&
            !T6WeaponStates.IsDtp(s) && !T6WeaponStates.IsRiotshield(s) && s != 0x23 &&
            (ps.PmFlags & T6PmFlags.Dive) == 0)
        {
            uint sprinting = ps.PmFlags & T6PmFlags.Sprint;
            if (sprinting != 0 && (s < 0x24 || 0x26 < s))
            {
                SprintStateRaise(ps);
                return;
            }
            if (sprinting == 0 && (s == 0x24 || s == 0x25))
                SprintStateDrop(ps);
        }
    }

    // ===== Sprint_State_Raise / _Loop / _Drop (server 0x0086c1d0 / 0x0086c290 / 0x0086c330) =====
    void SprintStateRaise(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x24;
        ps.WeaponTime = def.sprintInTime;
        ps.WeaponDelay = 0;
        SetAnimBoth(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x20 : 0x1d);
    }

    void SprintStateLoop(T6PlayerState ps)
    {
        ps.Weaponstate = 0x25;
        ps.WeaponTime = 0;
        ps.WeaponDelay = 0;
        SetAnimBoth(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x21 : 0x1e);
    }

    void SprintStateDrop(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x26;
        ps.WeaponTime = def.sprintOutTime;
        if (Bit(ps.Perks1, 0x19) || WeaponHasPerk(ViewmodelWeapon(ps), 0x39))
            ps.WeaponTime = T6PmoveMath.Cvttss2si((float)def.sprintOutTime * dvars.PerkSprintRecoveryMultiplier);
        ps.WeaponDelay = 0;
        SetAnimBoth(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x22 : 0x1f);
    }

    // ===== PM_Weapon_CheckForDtp (server 0x0086d320) =====
    void CheckForDtp(T6Pmove pm)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        if (ps.Waterlevel < 4 && (pm.Cmd.WeaponData & 0xff) != 0 && s != 6 && s != 7 && s != 8 && s != 0x28 &&
            !T6WeaponStates.IsMelee(s) && !T6WeaponStates.IsRaiseOrDrop(s) && !T6WeaponStates.IsOffhand(s) &&
            !T6WeaponStates.IsRiotshield(s) && !T6WeaponStates.IsDtp(s) && (ps.PmFlags & T6PmFlags.Dive) != 0)
        {
            if (!DtpIsSliding(pm, ps))
                DtpStateIn(ps);
        }
    }

    // ===== Dtp_IsSliding (server 0x00833390): the dive-to-prone slide (the movement lane owns the rest of bg_dtp) =====
    static bool DtpIsSliding(T6Pmove pm, T6PlayerState ps) =>
        pm.Dvars.Dtp && (ps.PmFlags & T6PmFlags.Dive) != 0 && ps.JumpTime < 0;

    // ===== Dtp_CanMove (server 0x00833a10) =====
    bool DtpCanMove(T6Pmove pm)
    {
        var ps = pm.Ps;
        if (pm.Dvars.Dtp && (ps.PmFlags & T6PmFlags.Dive) != 0 && 0 < ps.Waterlevel)
        {
            if (!(dvars.DtpNewTrajectory && 0.0f < ps.Velocity.Z))
                DtpInterrupt(pm);
        }
        if (pm.Dvars.Dtp && (ps.PmFlags & T6PmFlags.Dive) == 0 && ps.LastDtpEnd != 0 &&
            (float)(pm.Cmd.ServerTime - ps.LastDtpEnd) < dvars.DtpPostMovePause)
            return false;
        return true;
    }

    // ===== Dtp_Interrupt (server 0x00833620) =====
    void DtpInterrupt(T6Pmove pm)
    {
        var ps = pm.Ps;
        ps.PmFlags &= 0xffdfffff;
        ps.JumpTime = 0;
        ps.Velocity = System.Numerics.Vector3.Zero;
        ps.LastDtpEnd = pm.Cmd.ServerTime - T6PmoveMath.Cvttss2si(dvars.DtpPostMovePause) - 1;
        if (ps.LastDtpEnd < 0)
            ps.LastDtpEnd = 0;
        ps.SprintState.SprintButtonUpRequired = 0;
    }

    // ===== Dtp_State_In / _Loop / _Out (server 0x0086c830 / 0x0086cb90 / 0x0086ca20) =====
    // The dive animations are set on the right hand then, separately, on the left (each only when that hand is not already
    // playing it).
    void SetDtpAnims(T6PlayerState ps, int anim)
    {
        if ((((ps.WeapAnim & 0xfffffbff) != anim) || ps.BRunLeftGun) &&
            (((ps.WeapAnimLeft & 0xfffffbff) != anim) || !ps.BRunLeftGun) && ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, anim);
        if ((((ps.WeapAnim & 0xfffffbff) != anim) || ps.BRunLeftGun) &&
            (((ps.WeapAnimLeft & 0xfffffbff) != anim) || !ps.BRunLeftGun) && ps.PmType < 10)
            ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, anim);
    }

    void DtpStateIn(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x31;
        ps.WeaponstateLeft = 0x31;
        ps.WeaponTime = def.dtpInTime;
        ps.WeaponDelay = 0;
        SetDtpAnims(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x32 : 0x2f);
    }

    void DtpStateLoop(T6PlayerState ps)
    {
        ps.Weaponstate = 0x32;
        ps.WeaponstateLeft = 0x32;
        ps.WeaponTime = 0;
        ps.WeaponDelay = 0;
        SetDtpAnims(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x33 : 0x30);
    }

    void DtpStateOut(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x33;
        ps.WeaponstateLeft = 0x33;
        ps.WeaponTime = def.dtpOutTime;
        ps.WeaponDelay = 0;
        SetDtpAnims(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x34 : 0x31);
    }

    // ===== PM_Weapon_CheckForSlide (server 0x0086d3c0) =====
    void CheckForSlide(T6Pmove pm)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        if (ps.Waterlevel < 4 && (pm.Cmd.WeaponData & 0xff) != 0 && s != 6 && s != 7 && s != 8 && s != 0x28 &&
            !T6WeaponStates.IsMelee(s) && !T6WeaponStates.IsRaiseOrDrop(s) && !T6WeaponStates.IsOffhand(s) &&
            !T6WeaponStates.IsRiotshield(s) && !T6WeaponStates.IsDtp(s) && s != 0x34 &&
            (ps.PmFlags & T6PmFlags.VehicleSession) != 0 && ps.SlideTime == pm.Cmd.ServerTime)
            SlideStateIn(ps);
    }

    // ===== Slide_State_In (server 0x0086c9a0) =====
    void SlideStateIn(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x34;
        ps.WeaponTime = def.slideInTime;
        ps.WeaponDelay = 0;
        if ((((ps.WeapAnim & 0xfffffbff) != 0x35) || ps.BRunLeftGun) &&
            (((ps.WeapAnimLeft & 0xfffffbff) != 0x35) || !ps.BRunLeftGun) && ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x35);
    }

    // ===== PM_Weapon_CheckForDeploy (server 0x0086d460) =====
    void CheckForDeploy(T6Pmove pm)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        if (Def(ps.WeaponData).mountableWeapon && !T6WeaponStates.IsOffhand(s) && !T6WeaponStates.IsRaiseOrDrop(s) &&
            !T6WeaponStates.IsDtp(s) && !T6WeaponStates.IsRiotshield(s))
        {
            uint flags = ps.WeapFlags;
            if ((flags & T6WeapFlag.DeployRequested) == 0 || T6WeaponStates.IsReload(s) ||
                T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) < 1)
            {
                if ((flags & T6WeapFlag.Deployed) != 0)
                {
                    ps.WeapFlags = flags & ~T6WeapFlag.Deployed;
                    DeployStateBreakdown(ps);
                }
            }
            else
            {
                int ground = ps.GroundEntityNum;
                ps.WeapFlags = flags & ~T6WeapFlag.DeployRequested;
                if (ground != 0x3ff && 0.0f <= ps.Velocity.Z)
                    DeployStateDeploy(ps);
            }
        }
    }

    // ===== Deploy_State_Deploy / _Breakdown (server 0x0086cce0 / 0x0086cd30) =====
    void DeployStateDeploy(T6PlayerState ps)
    {
        ps.Weaponstate = 0x2c;
        ps.WeaponTime = Def(ps.WeaponData).deployTime;
        ps.WeaponDelay = 0;
        SetAnim(ps, 0x2d);
    }

    void DeployStateBreakdown(T6PlayerState ps)
    {
        ps.Weaponstate = 0x2e;
        ps.WeaponTime = Def(ps.WeaponData).breakdownTime;
        ps.WeaponDelay = 0;
        SetAnim(ps, 0x2e);
    }

    // ===== PM_Weapon_CheckForDeployRiotshield (server 0x0086af80) =====
    void CheckForDeployRiotshield(T6Pmove pm)
    {
        var ps = pm.Ps;
        int s = ps.Weaponstate;
        if (Def(ps.WeaponData).weapType == T6WeapType.WEAPTYPE_RIOTSHIELD && ps.Waterlevel < 4 && (ps.EFlags & 0x300) == 0 &&
            (ps.WeapFlags & T6WeapFlag.WeaponsDisabled) == 0 && (ps.WeapFlags & T6WeapFlag.OffhandDisabled) == 0 &&
            !T6BgWeaponsPs.UsingVehicleWeapon(dvars, ps) && (ps.EFlags & 0x4000) == 0 && (ps.PmFlags & T6PmFlags.Sprint) == 0 &&
            !IsHoldingGrenade(pm) && s != 3 && s != 4 && s != 5 && ((s < 0x1e || 0x22 < s) || s == 0x22) &&
            !T6WeaponStates.IsDtp(s) && (s < 0x38 || 0x3a < s) && !T6WeaponStates.IsOffhand(s) &&
            (ps.EFlags2 & 0x10000000) == 0 && (ps.WeapFlags & T6WeapFlag.TvGuidedInFlight) == 0 &&
            Attack(pm.Cmd) && !Attack(pm.Oldcmd))
            RiotshieldPrepare(pm);
    }

    // ===== PM_Weapon_RiotshieldPrepare (server 0x0086aba0) =====
    void RiotshieldPrepare(T6Pmove pm)
    {
        var ps = pm.Ps;
        var def = Def(ps.WeaponData);
        if (ps.Waterlevel < 4)
        {
            ps.Weaponstate = 0x1e;
            ps.WeaponTime = def.iHoldFireTime;
            ps.WeaponDelay = 0;
            AddEvent(ps, T6Event.EV_PREP_RIOTSHIELD, unchecked((int)ps.WeaponData));
            SetAnimBoth(ps, 0x29);
            if ((ps.PmFlags & T6PmFlags.Prone) != 0)
                ps.PmFlags |= T6PmFlags.WeaponProneRaise;
        }
    }

    // ===== PM_Weapon_Riotshield (server 0x0086aef0) =====
    void Riotshield(T6Pmove pm)
    {
        var ps = pm.Ps;
        AddEvent(ps, T6Event.EV_DEPLOY_RIOTSHIELD, unchecked((int)ps.WeaponData));
        uint weapon = ps.WeaponData;
        int slot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, weapon));
        int use = 0;
        if (slot >= 0)
        {
            use = ps.AmmoInClip[slot];
            if (0 < use)
                use = 1;
        }
        T6BgWeaponsAmmo.AddAmmoToClip(defs, ps, weapon, -use);
        ps.Weaponstate = 0x22;
    }

    // ===== PM_Weapon_RiotshieldStart (t6mp 0x00953730; server 0x0086ac70) =====
    void RiotshieldStart(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        uint weapon = ps.WeaponData;
        var def = Def(weapon);
        if (def.weapType != T6WeapType.WEAPTYPE_RIOTSHIELD || (weapon & 0xff) == 0)
        {
            ps.Weaponstate = 0x22;
            ps.WeaponTime = T6BgWeapons.GetReloadTime(defs, weapon);
            ps.WeaponDelay = 0;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x11);
            AddEvent(ps, T6Event.EV_LOWER_RIOTSHIELD, unchecked((int)weapon));
            return;
        }
        bool place = CanPlaceRiotshieldBox(pm, out _, out _);
        SetRiotshieldModel(pm, !place);
        if (place)
            ps.WeapFlags &= ~T6WeapFlag.PlacementBlocked;
        else
            ps.WeapFlags |= T6WeapFlag.PlacementBlocked;
        if (Attack(pm.Oldcmd) && Attack(pm.Cmd))
        {
            ps.WeaponDelay = 1;
            return;
        }
        // Client 00953835 clears the placement preview model on release. The server
        // image resets the held model directly; this is not a quick-reload update.
        SetRiotshieldModel(pm, false);
        if (place)
        {
            ps.Weaponstate = 0x1f;
            ps.WeaponTime = T6BgWeapons.GetFireTime(defs, weapon);
            ps.WeaponDelay = def.iFireDelay;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 2);
            host.AnimScriptEvent(pm, pml, T6AnimEvent.FireWeapon, 0, 1);
        }
        else
        {
            ps.Weaponstate = 0x22;
            ps.WeaponTime = Variant(weapon).iReloadTime;
            ps.WeaponDelay = 0;
            if (ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x11);
            AddEvent(ps, T6Event.EV_LOWER_RIOTSHIELD, unchecked((int)weapon));
        }
    }

    // ===== PM_Weapon_CheckForProne (server 0x0086cfe0) =====
    void CheckForProne(T6Pmove pm)
    {
        var ps = pm.Ps;
        if (ps.BRunLeftGun)
            return;
        bool moving = pm.Cmd.Forwardmove != 0 || pm.Cmd.Rightmove != 0;
        if (3 < ps.Waterlevel)
            return;
        if ((pm.Cmd.WeaponData & 0xff) == 0)
            return;
        int s = ps.Weaponstate;
        if (s == 6 || s == 7 || s == 8 || s == 0x28 || T6WeaponStates.IsMelee(s))
            return;
        int sLeft = ps.WeaponstateLeft;
        if (sLeft == 6 || sLeft == 7 || sLeft == 8 || sLeft == 0x28 || T6WeaponStates.IsMelee(sLeft))
            return;
        if (T6WeaponStates.IsReload(s) || T6WeaponStates.IsRaiseOrDrop(s) || T6WeaponStates.IsOffhand(s) ||
            T6WeaponStates.IsRiotshield(s) || (0x30 < s && s < 0x34) || (0x23 < s && s < 0x27) || s == 0x23)
            return;
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            return;
        bool limit = ShotLimitReached(ps, ps.WeaponData);
        int firing = ShouldBeFiring(pm, 0, true, ps.BRunLeftGun);
        int firingLeft = 0;
        bool limitLeft = false;
        if (IsDualWield(ps.WeaponData))
        {
            ps.BRunLeftGun = !ps.BRunLeftGun;
            firingLeft = ShouldBeFiring(pm, 0, true, ps.BRunLeftGun);
            limitLeft = ShotLimitReached(ps, ps.WeaponData);
            ps.BRunLeftGun = !ps.BRunLeftGun;
        }
        bool fireRight = firing != 0 && !limit;
        bool fireLeft = firingLeft != 0 && !limitLeft;
        if ((fireRight || fireLeft) && 0x3a < ps.Weaponstate && ps.Weaponstate < 0x41 && ps.Weaponstate != 0x40)
        {
            CrawlStateOut(ps, 1);
            return;
        }
        uint prone = ps.PmFlags & T6PmFlags.Prone;
        if (prone == 0 && 0x3b < ps.Weaponstate && ps.Weaponstate < 0x40)
        {
            CrawlStateOut(ps, 0);
            return;
        }
        if (firing != 0)
        {
            if (!limit)
                return;
            if (0x3a < ps.Weaponstate && ps.Weaponstate < 0x41)
                return;
        }
        if (IsDualWield(ps.WeaponData) && firingLeft != 0)
        {
            if (!limitLeft)
                return;
            if (0x3a < ps.Weaponstate && ps.Weaponstate < 0x41)
                return;
        }
        bool toCanMove;
        if (prone == 0)
            toCanMove = !moving;
        else if (moving)
        {
            if (ps.Weaponstate < 0x3b || 0x40 < ps.Weaponstate)
            {
                CrawlStateIn(ps);
                return;
            }
            toCanMove = false;
        }
        else
            toCanMove = true;
        bool toProneCheck = toCanMove ? !DtpCanMove(pm) : true;
        if (toProneCheck && (ps.PmFlags & T6PmFlags.Prone) != 0)
            return;
        int now = ps.Weaponstate;
        if (now < 0x3b)
            return;
        if (0x40 < now)
            return;
        if (now == 0x40)
            return;
        CrawlStateOut(ps, 0);
    }

    // ===== Crawl_State_In / _Out (server 0x0086c470 / 0x0086c530) =====
    void CrawlStateIn(T6PlayerState ps)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x3b;
        ps.WeaponTime = def.crawlInTime;
        ps.WeaponDelay = 0;
        SetAnimBoth(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x3e : 0x38);
    }

    void CrawlStateOut(T6PlayerState ps, int tryingToFire)
    {
        var def = Def(ps.WeaponData);
        ps.Weaponstate = 0x40;
        ps.WeaponTime = tryingToFire == 0 ? def.crawlOutTime : def.crawlOutFireTime;
        ps.WeaponDelay = 0;
        SetAnimBoth(ps, T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 0x43 : 0x3d);
    }

    // ===== Crawl_Set_Direction (server 0x0086c600) =====
    bool CrawlSetDirection(T6Pmove pm, int delayedAction)
    {
        var ps = pm.Ps;
        if (ShouldBeFiring(pm, delayedAction, true, ps.BRunLeftGun) != 0 && !ShotLimitReached(ps, ps.WeaponData))
        {
            CrawlStateOut(ps, 1);
            return true;
        }
        int empty = T6BgWeaponsAmmo.WeaponClipEmpty(defs, ps) ? 6 : 0;
        int forward = pm.Cmd.Forwardmove;
        int right = pm.Cmd.Rightmove;
        int newState, anim;
        if (right * right < forward * forward * 4)
        {
            if (pm.Cmd.Forwardmove < 1)
            {
                newState = 0x3d;
                anim = empty + 0x3a;
            }
            else
            {
                newState = 0x3c;
                anim = empty + 0x39;
            }
        }
        else if (pm.Cmd.Rightmove < 1)
        {
            newState = 0x3f;
            anim = empty + 0x3c;
        }
        else
        {
            newState = 0x3e;
            anim = empty + 0x3b;
        }
        if (ps.Weaponstate != newState)
        {
            ps.Weaponstate = newState;
            ps.WeaponTime = 0;
            ps.WeaponDelay = 0;
            SetAnimBoth(ps, anim);
        }
        return false;
    }

    // ===== Crawl_State_Continue_Loop (server 0x0086c700) =====
    void CrawlStateContinueLoop(T6Pmove pm, int delayedAction)
    {
        var ps = pm.Ps;
        if (ShouldBeFiring(pm, delayedAction, true, ps.BRunLeftGun) != 0 && !ShotLimitReached(ps, ps.WeaponData))
        {
            CrawlStateOut(ps, 1);
            return;
        }
        if (pm.LocalClientNum != -1)
            CrawlSetDirection(pm, delayedAction);
    }

    // ===== PM_Weapon_CheckForMantle (server 0x0086d590) =====
    void CheckForMantle(T6Pmove pm)
    {
        var ps = pm.Ps;
        uint mantle = 0;
        if ((ps.PmFlags & T6PmFlags.Mantle) == 0 ||
            (pm.Dvars.MantleEnable && (mantle = ps.PmFlags & T6PmFlags.Mantle) != 0 && (ps.MantleStateFlags & 0x40) == 0))
        {
            if (mantle == 0 && (ps.WeapAnim & 0xfffffbff) == 0x36)
                T6PmWeaponState.Idle(ps);
            return;
        }
        if (ps.Weaponstate == 0x26)
            ps.WeaponTime = 0;
        if ((((ps.WeapAnim & 0xfffffbff) != 0x36) || ps.BRunLeftGun) &&
            (((ps.WeapAnimLeft & 0xfffffbff) != 0x36) || !ps.BRunLeftGun) && ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0x36);
    }

    // ===== PM_WeaponSwimIn (server 0x0086c0c0) =====
    void SwimIn(T6PlayerState ps)
    {
        AddEvent(ps, T6Event.EV_PUTAWAY_WEAPON);
        if ((ps.WeapFlags & T6WeapFlag.SwimLowered) == 0)
        {
            if ((((ps.WeapAnim & 0xfffffbff) != 0xe) || ps.BRunLeftGun) &&
                (((ps.WeapAnimLeft & 0xfffffbff) != 0xe) || !ps.BRunLeftGun) && ps.PmType < 10)
                ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xe);
        }
        else if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xe);
    }

    // ===== PM_WeaponSwimOut (server 0x0086c170) =====
    void SwimOut(T6PlayerState ps)
    {
        ps.Weaponstate = 1;
        AddEvent(ps, T6Event.EV_RAISE_WEAPON);
        if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, 0xf);
    }

    // ===== PM_InteruptWeaponWithProneMove (server 0x00864e50) =====
    // PmoveSingle's prone-move interruption: ends a charge and drops the weapon to idle unless a state must complete.
    // Returns whether the move may interrupt.
    public int InteruptWeaponWithProneMove(T6PlayerState ps)
    {
        uint flags = ps.WeapFlags;
        if ((flags & T6WeapFlag.Charging) != 0)
        {
            ps.ChargeShotTimer = 0;
            ps.ChargeShotLevel = 0;
            ps.WeapFlags = flags & ~T6WeapFlag.Charging;
        }
        int s = ps.Weaponstate;
        if (s != 0 && !T6WeaponStates.IsRaiseOrDrop(s) && !T6WeaponStates.IsReload(s) && s != 7 && s != 8)
        {
            if (s == 0x23 || s == 6 || s == 0x28 || T6WeaponStates.IsMelee(s) || T6WeaponStates.IsOffhand(s) ||
                s == 0x2a || s == 0x2b || T6WeaponStates.IsRiotshield(s))
                return 0;
            if (s < 0x3b || 0x40 < s)
                T6PmWeaponState.Idle(ps);
        }
        return 1;
    }
    // ===== PM_WeaponThrustCheck (server 0x00850c70) =====
    // The jet gun's thrust: while firing it pushes the player opposite to the aim, scaled by the spin lerp (stronger the
    // further it has spun up), projected onto the ground plane when standing on a shallow slope. Not above a steep-down aim.
    public void WeaponThrustCheck(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        if (FireType(ps.WeaponData) != T6FireType.WEAPON_FIRETYPE_JETGUN || T6WeaponStates.IsRaiseOrDrop(ps.Weaponstate) ||
            !Attack(pm.Cmd) || PlayerWeaponOverheating(pm, ps.WeaponData))
            return;
        T6Angles.SinCos(ps.ViewanglesYaw * 0.017453292f, out float sinYaw, out float cosYaw);
        T6Angles.SinCos(ps.ViewanglesPitch * 0.017453292f, out float sinPitch, out float cosPitch);
        float dirY = cosPitch * sinYaw;
        float dirX = cosPitch * cosYaw;
        float dirZ = -sinPitch;
        if ((dirY + dirX) * 0.0f + dirZ > 0.5f)
            return;
        var normal = pml.GroundTrace.Normal;
        float lengthSquared = normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z;
        if (lengthSquared == 0.0f)
        {
            if (-0.5f - dirZ < 0.0f)
                dirZ = -0.5f;
            float thrust = ps.WeaponSpinLerp * -250.0f;
            ps.Velocity = new System.Numerics.Vector3(thrust * dirX, dirY * thrust, dirZ * thrust);
            return;
        }
        if ((normal.X + normal.Y) * 0.0f + normal.Z <= 0.5f)
            return;
        float push = ps.WeaponSpinLerp * -250.0f;
        var velocity = new System.Numerics.Vector3(push * dirX, dirY * push, dirZ * push);
        ps.Velocity = T6PmoveMath.ProjectVelocity(velocity, normal);
    }
}
