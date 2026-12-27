namespace T6.Game;

// ============================================================================
// The cgame's weapon selection owner, from the t6mp client image (the dedicated server's symbols name the functions):
//
//   t6mp 0053a7d0  CG_SelectWeaponIndex(lcn, ps, weapon)            (server 004c5480)
//   t6mp 007e2170  CG_UpdateLastWeaponForAlt(cg, ps, weaponSelect, weapon)
//   t6mp 004760b0  CG_GetLastWeaponForAlt(cg, ps, weapon)           cg.lastWeaponForAlt[15] (+0x69684), per held slot
//   t6mp 007e20b0  clears a held weapon's slot of it       t6mp 007e20f0  sets a slot (and the alt weapon's own slot)
//   t6mp 006d22f0  ValidLatestPrimaryWeapon                 t6mp 0046cc20  the primary an alt-mode weapon came from
//   t6mp 0042e6b0  CG_ActionSlotDown(lcn, slot)             t6mp 0040ad50  its gate (the cgame may switch weapons)
//   t6mp 007e3070  the alt-weapon toggle (action slot type 2), over 004bf2c0 (the weapon to toggle to), 007e1060 (the
//                  next held weapon of an inventory type) and 007e1160 (the weapon state allows a toggle)
//   t6mp 0069bae0  CG_CycleWeapon(lcn, forward)             t6mp 007e2f40  its gate, 007e2f00 the offhand hold cancel
//   t6mp 005fd440  CycleWeapPrimary(lcn, forward, needAmmo) t6mp 004936d0  back to cg.weaponLatestPrimary
//   t6mp 007e3020  an alt-mode weapon whose primary is gone selects weapon 0
//   t6mp 0042ce50  CG_SelectInventoryWeapon(lcn) over 00622ef0 (select a held weapon by request)
//   t6mp 004b9220  CG_OutOfAmmoChange(lcn): the automatic switch away from an empty weapon (EV_NOAMMO, 004efb34)
//   t6mp 007e48a0  a spent clip-only weapon leaves the predicted playerState after CG_FireWeapon (0056f04f)
//   cg.weaponForcedSelect is cleared by EV_RAISE_WEAPON / EV_FIRST_RAISE_WEAPON (004efd80 / 004efe02)
//   t6mp 00676fc3  CL_CreateCmd: the extra button words (cg +0x80b3c / +0x80b40) are OR'd into the client's
//                  (004840b0) and cleared
//
// cg state kept here: weaponSelect (+0x69674), weaponForcedSelect (+0x6967c), weaponLatestPrimary (+0x69680),
// lastWeaponForAlt (+0x69684), the extra button words and the time of the last handled action slot (+0x80b48).
// The cgame fields that live with the HUD (cg.time, cg.nextSnap, the invalid command hint, the ammo counter fade, the
// weapon select notify) are reached through IT6WeaponSelectCgame.
// ============================================================================

/// <summary>What the weapon selection reads and writes of the cgame outside its own state.</summary>
internal interface IT6WeaponSelectCgame
{
    /// <summary>cg.time.</summary>
    int Time { get; }
    /// <summary>Demo_IsPlaying (t6mp 00510790).</summary>
    bool DemoPlaying { get; }
    /// <summary>cg.nextSnap->ps.otherFlags, null while cg.nextSnap is NULL.</summary>
    uint? NextSnapOtherFlags { get; }
    /// <summary>cg.inKillCam (+0x69928).</summary>
    bool InKillCam { get; }
    /// <summary>tu12_always_switch_away_from_briefcase.</summary>
    bool AlwaysSwitchAwayFromBriefcase { get; }
    /// <summary>cg_useWeaponSwitchReloadCancel.</summary>
    bool UseWeaponSwitchReloadCancel { get; }
    /// <summary>g_playerAnimTypeIndex_briefcase (t6mp 0326eacc).</summary>
    int BriefcaseAnimType { get; }
    /// <summary>cg_alt_mode_killstreak_fix_tu6 (the dvar at t6mp 0114087c).</summary>
    bool AltModeKillstreakFix { get; }
    /// <summary>sSessionModeState &amp; 0x10 != 0 (Zombies mode: ACTIONSLOTTYPE_SPECIFYWEAPON selects directly in CG_ActionSlotDown).</summary>
    bool IsZombies => false;
    /// <summary>tu12_zombie_allow_switch_to_detonator_only (CG_ActionSlot_SelectWeapon, server 004c0e50).</summary>
    bool ZombieAllowSwitchToDetonatorOnly => false;
    /// <summary>CG_SetInvalidCmdHint (t6mp 007a3f30): the type and cg.time when the type changes.</summary>
    void SetInvalidCmdHint(int type);
    /// <summary>cg.weaponSelectTime (+0x69678).</summary>
    int WeaponSelectTime { get; set; }
    /// <summary>cg +0x69870 = cg.time (the ammo counter comes back).</summary>
    void StampAmmoFadeTime();
    /// <summary>CG_MenuShowNotify(lcn, type) (t6mp 005548c0).</summary>
    void MenuShowNotify(int type);
    /// <summary>The tail of CG_SelectWeaponIndex for the new cg.weaponSelect: CG_MenuShowNotify(lcn, 1) and the HUD's
    /// weapon select update (t6mp 0069d580). <paramref name="snapshotPlayerState"/>: the selection came with server
    /// command 'h', whose playerState is the arriving snapshot's.</summary>
    void WeaponSelected(uint weapon, bool snapshotPlayerState);
    /// <summary>clients[lcn] +0x44 = 0: the toggle-ADS latch is dropped (t6mp 0042bd00(lcn, 0)).</summary>
    void ClearToggleAds();
}

internal sealed partial class T6WeaponSelectState
{
    /// <summary>The cgame of the client this selection belongs to; null for a simulation without one (cg.nextSnap is
    /// NULL there: action slots do nothing, selections keep their own state only).</summary>
    internal IT6WeaponSelectCgame? Cgame { get; set; }

    /// <summary>cg.weaponLatestPrimary (+0x69680).</summary>
    public uint WeaponLatestPrimary { get; private set; }
    /// <summary>cg.weaponForcedSelect (+0x6967c): a selection made during a reload.</summary>
    public bool WeaponForcedSelect { get; private set; }
    /// <summary>cg +0x80b48: cg.time of the last action slot that did something.</summary>
    public int LastActionSlotTime { get; private set; }
    /// <summary>cg +0x80b3c / +0x80b40: buttons the cgame raises for the next usercmd.</summary>
    public uint ExtraButtons0 { get; private set; }
    public uint ExtraButtons1 { get; private set; }

    readonly uint[] lastWeaponForAlt = new uint[T6PlayerState.MaxHeldWeapons];
    // The selection in progress came with server command 'h' (its playerState is the arriving snapshot's).
    bool serverSelecting;

    void ClearSelectionOwner()
    {
        WeaponLatestPrimary = 0;
        WeaponForcedSelect = false;
        LastActionSlotTime = 0;
        ExtraButtons0 = ExtraButtons1 = 0;
        Array.Clear(lastWeaponForAlt);
    }

    static bool IsNone(uint weapon) => weapon == 0 || (weapon & 0xff) == 0;

    // t6mp 0050dfd0: the held slot whose weapon is exactly this one, -1 for none.
    static int HeldSlot(T6PlayerState ps, uint weapon)
    {
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
            if (ps.HeldWeapons[i].Weapon == weapon)
                return i;
        return -1;
    }

    // ===== t6mp 004760b0: CG_GetLastWeaponForAlt(cg, ps, weapon) =====
    // The weapon remembered for a held weapon's slot: for an alt-mode weapon as it is; for any other weapon only while
    // it still is that weapon's alt weapon.
    internal uint GetLastWeaponForAlt(T6PlayerState ps, IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return 0;
        int slot = HeldSlot(ps, weapon);
        if (slot < 0)
            return 0;
        if (defs.Def(weapon).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE)
            return lastWeaponForAlt[slot];
        return T6BgWeapons.GetAltWeapon(defs, weapon) == lastWeaponForAlt[slot] ? lastWeaponForAlt[slot] : 0;
    }

    // ===== t6mp 007e20b0 =====
    bool ClearLastWeaponForAlt(T6PlayerState ps, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        int slot = HeldSlot(ps, weapon);
        if (slot < 0)
            return false;
        lastWeaponForAlt[slot] = 0;
        return true;
    }

    // ===== t6mp 007e20f0: (cg, ps [edi], weapon, other) =====
    // The weapon's slot remembers `other`; when the weapon is `other`'s alt weapon, `other`'s slot remembers the weapon.
    bool SetLastWeaponForAlt(T6PlayerState ps, IT6WeaponDefs defs, uint weapon, uint other)
    {
        if (IsNone(weapon))
            return false;
        int slot = HeldSlot(ps, weapon);
        if (slot < 0)
            return false;
        lastWeaponForAlt[slot] = other;
        if (T6BgWeapons.GetAltWeapon(defs, other) != weapon)
            return true;
        int otherSlot = HeldSlot(ps, other);
        if (otherSlot < 0)
            return false;
        lastWeaponForAlt[otherSlot] = weapon;
        return true;
    }

    // ===== t6mp 007e2170: CG_UpdateLastWeaponForAlt(cg [esi], ps [eax], weaponSelect, weapon) =====
    bool UpdateLastWeaponForAlt(T6PlayerState ps, IT6WeaponDefs defs, uint weaponSelect, uint weapon)
    {
        if (IsNone(weapon))
            return true;
        if (defs.Def(weapon).inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            if (T6BgWeapons.GetAltWeapon(defs, weapon) == weaponSelect)
                ClearLastWeaponForAlt(ps, weaponSelect);
            ClearLastWeaponForAlt(ps, weapon);
            return true;
        }
        uint other = weaponSelect;
        if (defs.Def(weaponSelect).inventoryType != T6InventoryType.WEAPINVENTORY_PRIMARY ||
            T6BgWeapons.GetAltWeapon(defs, weaponSelect) != weapon)
        {
            uint last = GetLastWeaponForAlt(ps, defs, weapon);
            if (!IsNone(last))
                return true;
            other = T6BgWeapons.GetAltWeapon(defs, weapon);
            if (IsNone(other))
                return false;
        }
        return SetLastWeaponForAlt(ps, defs, weapon, other);
    }

    // ===== t6mp 0046cc20: (cg, ps, weapon) =====
    // The weapon an alt-mode weapon goes back to: the server's lastWeaponAltModeSwitch in a demo, while following
    // (otherFlags 2) and in a killcam replay (deltaTime); else the remembered weapon of its slot, or the server's when
    // nothing is remembered and that weapon's alt weapon is this one (by weapon index). Any other weapon: its alt weapon.
    uint PrimaryForAlt(T6PlayerState ps, IT6WeaponDefs defs, uint weapon)
    {
        if (defs.Def(weapon).inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
            return T6BgWeapons.GetAltWeapon(defs, weapon);
        if (Cgame is { DemoPlaying: true })
            return ps.LastWeaponAltModeSwitch;
        if ((ps.OtherFlags & 2) != 0)
            return ps.LastWeaponAltModeSwitch;
        if (Cgame is { InKillCam: true } && ps.DeltaTime != 0)
            return ps.LastWeaponAltModeSwitch;
        uint last = GetLastWeaponForAlt(ps, defs, weapon);
        if ((last & 0xff) == 0 && ((T6BgWeapons.GetAltWeapon(defs, ps.LastWeaponAltModeSwitch) ^ weapon) & 0xff) == 0)
            return ps.LastWeaponAltModeSwitch;
        return last;
    }

    // ===== t6mp 006d22f0: ValidLatestPrimaryWeapon(cg, ps, weapon) =====
    uint ValidLatestPrimaryWeapon(T6PlayerState ps, IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return 0;
        var def = defs.Def(weapon);
        if (def.bIsCarriedKillstreakWeapon)
            return 0;
        if (def.inventoryType == T6InventoryType.WEAPINVENTORY_PRIMARY)
            return weapon;
        if (def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE)
            weapon = PrimaryForAlt(ps, defs, weapon);
        return defs.Def(weapon).inventoryType == T6InventoryType.WEAPINVENTORY_PRIMARY ? weapon : 0;
    }

    static bool Reloading(int weaponstate) => weaponstate is 0xb or 0xc or 0xd or 0xe or 0xf or 0x10 or 0x11 or 0x12;

    // ===== t6mp 0053a7d0: CG_SelectWeaponIndex(lcn, ps, weapon) =====
    internal void SelectWeaponIndex(uint weapon, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (Cgame is { } clock)
            clock.WeaponSelectTime = clock.Time;
        var newDef = defs.Def(weapon);
        var currentDef = defs.Def(ps.WeaponData);
        var latestDef = defs.Def(WeaponLatestPrimary);
        if (WeaponSelect == weapon)
        {
            if (newDef.bIsCarriedKillstreakWeapon)
                weapon = WeaponLatestPrimary;
            if (WeaponSelect == weapon)
                return;
        }
        if (newDef.blocksProne && (ps.PmFlags & 1) != 0 && !newDef.bIsCarriedKillstreakWeapon &&
            !(Cgame is { AlwaysSwitchAwayFromBriefcase: true } cgame && currentDef.playerAnimType == cgame.BriefcaseAnimType))
        {
            Cgame?.SetInvalidCmdHint(13);                       // INVALID_CMD_CANT_EQUIP_WHILE_PRONE
            return;
        }
        if ((ps.WeapFlags & WeapFlagsSelectBlocked) != 0)
            return;
        if (!UpdateLastWeaponForAlt(ps, defs, WeaponSelect, weapon))
            return;
        if (newDef.offhandClass != T6OffhandClass.OFFHAND_CLASS_NONE && newDef.offhandClass != T6OffhandClass.OFFHAND_CLASS_GEAR)
            return;
        bool altSwitch = T6BgWeaponsPs.IsAltSwitch(defs, ps, WeaponSelect, weapon);
        if (latestDef.bIsCarriedKillstreakWeapon && newDef.offhandClass == T6OffhandClass.OFFHAND_CLASS_GEAR)
            WeaponLatestPrimary &= ~0xffu;                      // weaponLatestPrimary.weaponIdx = 0
        uint valid = ValidLatestPrimaryWeapon(ps, defs, weapon);
        if (!IsNone(valid))
            WeaponLatestPrimary = valid;
        // offhandSlot 4: OFFHAND_SLOT_SPECIFIC_USE.
        if ((newDef.offhandSlot == 4 || newDef.bCanUseInVehicle) && currentDef.bIsCarriedKillstreakWeapon &&
            T6BgWeaponsPs.PlayerHasWeapon(ps, ps.WeaponData))
            WeaponLatestPrimary = ps.WeaponData;
        if ((newDef.offhandSlot == 4 || newDef.bIsCarriedKillstreakWeapon) &&
            currentDef.inventoryType == T6InventoryType.WEAPINVENTORY_PRIMARY && !currentDef.bIsCarriedKillstreakWeapon &&
            T6BgWeaponsPs.PlayerHasWeapon(ps, ps.WeaponData))
            WeaponLatestPrimary = ps.WeaponData;
        if (Cgame is not { UseWeaponSwitchReloadCancel: true } && (Reloading(ps.Weaponstate) || Reloading(ps.WeaponstateLeft)))
            WeaponForcedSelect = true;
        WeaponSelect = weapon;
        Cgame?.WeaponSelected(weapon, serverSelecting);
        if (!altSwitch)
            Cgame?.ClearToggleAds();
    }

    // ===== t6mp 0040ad50: the cgame may select a weapon now =====
    bool CanSelectWeapon(T6PlayerState ps)
    {
        if (Cgame is not { DemoPlaying: false, NextSnapOtherFlags: { } nextOtherFlags } cgame)
            return false;
        if (ps.Weaponstate is 3 or 4 or 5 or 0x2c)
            return false;
        if ((ps.PmFlags & 0x200c00) != 0 || (ps.OtherFlags & 0x400) != 0 || (nextOtherFlags & 4) == 0)
            return false;
        if (ps.PmType >= 10 || (ps.WeapFlags & 0x200) != 0 || ps.PmType is 7 or 8)
            return false;
        return cgame.Time - LastActionSlotTime >= 250;
    }

    // ===== t6mp 007e1160: the weapon state allows the alt toggle =====
    static bool CanToggleAltMode(T6PlayerState ps, IT6WeaponDefs defs)
    {
        int state = ps.Weaponstate;
        if (state is 2 or 3 or 4 or 5)
            return false;
        if (T6BgWeapons.GetFireType(defs, ps.WeaponData) == 8)
            return false;
        if (state is 0x13 or 0x14 or 0x15 || (state >= 0x16 && state <= 0x1d))
            return false;
        return (ps.PmFlags & 4) == 0;
    }

    // ===== t6mp 007e1060: (ps, inventoryType, weapon, forward, needAmmo, needAlt) =====
    // The next held weapon after `weapon`'s slot (wrapping over the 15 slots, stopping when it comes back) of the given
    // inventory type that is no carried killstreak weapon, has ammo (BG_WeaponAmmo 00607410) when asked and an alt
    // weapon when asked. 0 when fewer than two weapons are registered or none qualifies.
    uint NextHeldWeapon(T6PlayerState ps, IT6WeaponDefs defs, int inventoryType, uint weapon, bool forward, bool needAmmo, bool needAlt)
    {
        if (defs.LastParsedWeaponIndex + 1 < 2)
            return 0;
        int direction = forward ? 1 : -1;
        int start = IsNone(weapon) ? 0 : Math.Max(HeldSlot(ps, weapon), 0);
        int slot = start;
        while (true)
        {
            slot = (direction + slot) % T6PlayerState.MaxHeldWeapons;
            if (slot < 0)
                slot = T6PlayerState.MaxHeldWeapons - 1;
            if (slot == start)
                return 0;
            uint candidate = ps.HeldWeapons[slot].Weapon;
            if (IsNone(candidate))
                continue;
            var def = defs.Def(candidate);
            if (def.inventoryType != inventoryType)
                continue;
            if (needAmmo && T6BgWeaponsAmmo.WeaponAmmo(defs, ps, candidate) == 0)
                continue;
            if (needAlt && IsNone(T6BgWeapons.GetAltWeapon(defs, candidate)))
                continue;
            if (def.bIsCarriedKillstreakWeapon)
                continue;
            return candidate;
        }
    }

    // ===== t6mp 004bf2c0: (lcn, cg, &switchFirst) =====
    // The weapon the alt toggle goes to: the selected weapon's alt weapon (for an alt-mode weapon the weapon it came
    // from); when it has none, the alt weapon of the next primary that has one (with ammo first, then without), which
    // is then selected first (switchFirst). An ADS-only alt weapon needs the weapon fully in ADS.
    uint AltToggleWeapon(T6PlayerState ps, IT6WeaponDefs defs, out uint switchFirst)
    {
        switchFirst = 0;
        uint selected = WeaponSelect;
        var def = defs.Def(selected);
        if (T6BgWeapons.IsAltWeaponAdsOnly(defs, selected) && ps.FWeaponPosFrac != 1.0f)
            return 0;
        uint alt = def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE
            ? PrimaryForAlt(ps, defs, selected) : T6BgWeapons.GetAltWeapon(defs, selected);
        if (!IsNone(alt))
            return alt;
        uint primary = NextHeldWeapon(ps, defs, T6InventoryType.WEAPINVENTORY_PRIMARY, selected, true, true, true);
        if (IsNone(primary))
            primary = NextHeldWeapon(ps, defs, T6InventoryType.WEAPINVENTORY_PRIMARY, selected, true, false, true);
        if (IsNone(primary))
            return 0;
        if (T6BgWeapons.IsAltWeaponDisableSwitching(defs, primary))
            return 0;
        switchFirst = primary;
        return T6BgWeapons.GetAltWeapon(defs, primary);
    }

    // ===== t6mp 007e3070: the alt-weapon toggle (lcn, fromAds) =====
    // CG_ActionSlotDown passes fromAds 0. Without ammo for an alt-mode weapon (and another clip weapon than the
    // current one) the "no ammo" hint shows instead; an ADS-only alt weapon is not reached from the action slot.
    internal bool ToggleAltWeapon(T6PlayerState ps, IT6WeaponDefs defs, bool fromAds)
    {
        if (Cgame is { DemoPlaying: true })
            return false;
        if (!CanToggleAltMode(ps, defs))
            return false;
        uint weapon = AltToggleWeapon(ps, defs, out uint switchFirst);
        if ((weapon & 0xff) == 0)
            return false;
        if ((switchFirst & 0xff) != 0)
            SelectWeaponIndex(switchFirst, ps, defs);
        var def = defs.Def(weapon);
        if (def.fireType == 8)
            return false;
        if (!fromAds &&
            T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, weapon) != T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, ps.WeaponData) &&
            T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) == 0 && T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) == 0 &&
            !def.unlimitedAmmo && def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            Cgame?.SetInvalidCmdHint(1);                        // INVALID_CMD_NO_AMMO_BULLETS
            return false;
        }
        if (T6BgWeapons.IsAltWeaponAdsOnly(defs, weapon) != fromAds)
            return false;
        SelectWeaponIndex(weapon, ps, defs);
        return true;
    }

    // ===== t6mp 0042e6b0: CG_ActionSlotDown(lcn, slot) =====
    // The slot's button goes to the server with the next usercmd (word 1: 0x40000, 0x20000, 0x10000, 0x8000 for slots
    // 0..3), which is how a specify-weapon slot (type 1: the scorestreaks) is used. The alt-weapon slot (type 2) toggles
    // the alt weapon here; the nightvision slot (type 3) raises button 0x2000 of word 0.
    internal void ActionSlotDown(int slot, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (!CanSelectWeapon(ps))
            return;
        IT6WeaponSelectCgame cgame = Cgame!;
        switch (slot)
        {
            case 0: ExtraButtons1 |= 0x40000; break;
            case 1: ExtraButtons1 |= 0x20000; break;
            case 2: ExtraButtons1 |= 0x10000; break;
            case 3: ExtraButtons1 |= 0x8000; break;
        }
        if ((ps.WeapFlags & 0x80) != 0 || (ps.EFlags2 & 0x10000000) != 0)
            return;
        if ((uint)slot >= (uint)ps.ActionSlotType.Length)
            throw new T6WeaponTrap(0x0042e724, $"CG_ActionSlotDown: slot {slot} (retail indexes ps.actionSlotType unchecked)");
        int type = ps.ActionSlotType[slot];
        bool handled = false;
        if (type == 1)
        {
            // cl_input.cpp:126-132 (t6zm): ACTIONSLOTTYPE_SPECIFYWEAPON calls CG_ActionSlot_SelectWeapon directly in Zombies.
            // In MP (sSessionModeState & 0x10 == 0), the HUD calls Engine.ActionSlotSelectWeapon (0x00976fa0) instead.
            if (cgame.IsZombies)
                handled = SelectHeldWeaponRequest(cgame, cgame.NextSnapOtherFlags!.Value, ps.ActionSlotParam[slot], false, ps, defs);
        }
        else if (type == 2)
            handled = ToggleAltWeapon(ps, defs, false);
        else if (type == 3)
        {
            ExtraButtons0 |= 0x2000;
            handled = true;
        }
        cgame.StampAmmoFadeTime();
        if (!handled)
            return;
        LastActionSlotTime = cgame.Time;
        if ((ps.EFlags & 0x300) != 0 && type == 1)
            ExtraButtons0 |= 0x4000000;
    }

    // ===== t6mp 00976fa0: Engine.ActionSlotSelectWeapon(controller [, slot]) =====
    // LUI HUD scorestreak / specify-weapon selection: checks ActionSlotUsageAllowed, weapFlags & 0x80, eFlags2 & 0x10000000,
    // and actionSlotType[slot] == ACTIONSLOTTYPE_SPECIFYWEAPON, then calls CG_ActionSlot_SelectWeapon(lcn, actionSlotParam[slot]).
    // Unlike CG_ActionSlotDown, does not raise extraButton_bits or stamp LastActionSlotTime.
    internal bool ActionSlotSelectWeapon(int slot, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if ((uint)slot >= (uint)ps.ActionSlotType.Length)
            return false;
        if (ps.ActionSlotType[slot] != 1)
            return false;
        if (!CanSelectWeapon(ps))
            return false;
        if ((ps.WeapFlags & 0x80) != 0 || (ps.EFlags2 & 0x10000000) != 0)
            return false;
        IT6WeaponSelectCgame cgame = Cgame!;
        return SelectHeldWeaponRequest(cgame, cgame.NextSnapOtherFlags!.Value, ps.ActionSlotParam[slot], false, ps, defs);
    }

    // ===== t6mp 007e2f00: a cancelable offhand hold (weapon states 0x16..0x1b) is cancelled instead =====
    bool CancelOffhandHold(T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (ps.Weaponstate < 0x16 || ps.Weaponstate > 0x1b || !defs.Def(ps.OffHandWeaponData).offhandHoldIsCancelable)
            return false;
        ExtraButtons1 |= 0x4000;
        return true;
    }

    // ===== t6mp 007e2f40: the cgame may cycle weapons now (cg [eax]) =====
    bool CanCycleWeapon(IT6WeaponSelectCgame cgame, uint nextSnapOtherFlags, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (cgame.DemoPlaying)
            return false;
        if ((ps.PmFlags & 0xc00) != 0 || ps.Weaponstate == 0x2c || (ps.OtherFlags & 0x400) != 0)
            return false;
        if (ps.PmType is 7 or 8 || (ps.WeapFlags & 0x80) != 0 || (ps.WeapFlags & 0x200) != 0)
            return false;
        if ((ps.OtherFlags & 0x2000) != 0 || cgame.Time - cgame.WeaponSelectTime < 0 || ps.Waterlevel >= 4)
            return false;
        if ((ps.PmFlags & 4) != 0 || (ps.PmFlags & 0x200000) != 0 || (nextSnapOtherFlags & 4) == 0 || WeaponForcedSelect)
            return false;
        return !CancelOffhandHold(ps, defs);
    }

    // ===== t6mp 0069bae0: CG_CycleWeapon(lcn, forward) (weapnext / weapprev) =====
    internal void CycleWeapon(bool forward, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (Cgame is not { NextSnapOtherFlags: { } nextOtherFlags } cgame)
            return;
        if (!CanCycleWeapon(cgame, nextOtherFlags, ps, defs))
            return;
        if (CancelOffhandHold(ps, defs))
            return;
        cgame.WeaponSelectTime = cgame.Time;
        cgame.MenuShowNotify(1);
        CycleWeapPrimary(cgame, nextOtherFlags, forward, false, ps, defs);
    }

    // ===== t6mp 004936d0: back to cg.weaponLatestPrimary, in the alt mode it was last in =====
    void SelectLatestPrimary(uint nextSnapOtherFlags, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if ((nextSnapOtherFlags & 4) == 0)
            return;
        uint weapon = WeaponLatestPrimary;
        if (!IsNone(T6BgWeapons.GetAltWeapon(defs, weapon)))
        {
            uint last = GetLastWeaponForAlt(ps, defs, weapon);
            if (!IsNone(last))
                weapon = last;
        }
        SelectWeaponIndex(weapon, ps, defs);
    }

    // The two arms of CycleWeapPrimary that go back to cg.weaponLatestPrimary (005fd52b / 005fd5c7).
    void SelectLatestPrimaryFromCycle(IT6WeaponSelectCgame cgame, uint nextSnapOtherFlags, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (cgame.AltModeKillstreakFix)
            SelectLatestPrimary(nextSnapOtherFlags, ps, defs);
        else
            SelectWeaponIndex(WeaponLatestPrimary, ps, defs);
    }

    // ===== t6mp 00622ef0: (lcn, weapon, checkMomentum) =====
    // The request for one held weapon (the inventory key; the scorestreak HUD passes checkMomentum). The weapon that
    // is already selected (or a stored killstreak alt weapon while a carried killstreak weapon is held) goes back
    // to the latest primary, or cycles on when that is the same weapon or gone. Otherwise the weapon must be held and
    // not the current one, no offhand may be in use (weapon states 0x16..0x1d), and a weapon without any ammo is only
    // selected when it is the inventory weapon.
    bool SelectHeldWeaponRequest(IT6WeaponSelectCgame cgame, uint nextSnapOtherFlags, uint weapon, bool checkMomentum,
        T6PlayerState ps, IT6WeaponDefs defs)
    {
        var newDef = defs.Def(weapon);
        if (weapon == WeaponSelect ||
            (defs.Def(ps.WeaponData).bIsCarriedKillstreakWeapon && newDef.weapClass == T6WeapClass.WEAPCLASS_KILLSTREAK_ALT_STORED_WEAPON))
        {
            if (weapon != WeaponLatestPrimary && T6BgWeaponsPs.PlayerHasWeapon(ps, WeaponLatestPrimary))
            {
                SelectLatestPrimaryFromCycle(cgame, nextSnapOtherFlags, ps, defs);
                return true;
            }
            return (ps.EFlags & 0x4000) == 0 && CycleWeapPrimary(cgame, nextSnapOtherFlags, true, false, ps, defs);
        }
        if (!T6BgWeaponsPs.PlayerHasWeapon(ps, weapon) || ps.WeaponData == weapon)
            return false;
        if (checkMomentum)
            throw new T6WeaponTrap(0x00622f72, "the momentum cost test of a scorestreak weapon request (the item table, 00636430 / 005c1f30) is not ported");
        if (ps.Weaponstate >= 0x16 && ps.Weaponstate <= 0x1d)
            return false;
        bool noAmmo = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) == 0 && T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) == 0 &&
            !newDef.unlimitedAmmo;
        bool allowDetonatorOnly = cgame.IsZombies && cgame.ZombieAllowSwitchToDetonatorOnly && newDef.hasDetonator;
        if (!allowDetonatorOnly && noAmmo && weapon != ps.InventoryWeapon)
            return false;
        SelectWeaponIndex(weapon, ps, defs);
        return true;
    }

    // ===== t6mp 0042ce50: CG_SelectInventoryWeapon(lcn) =====
    // Behind the action slot gate (0040ad50), not with weapFlags 0x80 or eFlags2 0x10000000: the request for
    // ps.inventoryWeapon; a handled request starts the 250 ms action slot interval (cg +0x80b48).
    internal bool SelectInventoryWeapon(T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (!CanSelectWeapon(ps))
            return false;
        if ((ps.WeapFlags & 0x80) != 0 || (ps.EFlags2 & 0x10000000) != 0)
            return false;
        IT6WeaponSelectCgame cgame = Cgame!;
        if (!SelectHeldWeaponRequest(cgame, cgame.NextSnapOtherFlags!.Value, ps.InventoryWeapon, false, ps, defs))
            return false;
        LastActionSlotTime = cgame.Time;
        selectingInventoryWeapon = true;
        inventoryHoldFrames = 0;
        return true;
    }

    /// <summary>cg.weaponForcedSelect = 0: CG_EntityEvent's EV_RAISE_WEAPON / EV_FIRST_RAISE_WEAPON (t6mp 004efd80 /
    /// 004efe02) on the viewed player, after the raise sound.</summary>
    internal void ClearForcedSelect() => WeaponForcedSelect = false;

    // ===== t6mp 004b9220: CG_OutOfAmmoChange(lcn) =====
    // CG_EntityEvent's EV_NOAMMO (0x0d / 0x0e) calls it for the viewed player after the empty sound (004efb34), unless
    // the weapon is dual wield (BG_IsDualWield 006625b0) and either hand still has ammo in its clip (00639a00). With no
    // weapon in hand the latest primary comes back. Else the select is forced (not for an alt mode); a weapon that
    // cancels the automatic holster stays. An alt mode goes back to its weapon when that has ammo; otherwise the next
    // primary with ammo is cycled to (CycleWeapPrimary(lcn, 1, 1)); when there is none an alt mode still goes back to
    // its weapon (unless it is ADS-only or shares its clip), and any other weapon that is the selected one ends the
    // forced select.
    internal void OutOfAmmoChange(T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (Cgame is not { NextSnapOtherFlags: { } nextOtherFlags } cgame)
            return;
        if (ps.PmType >= 10)
            return;
        if ((ps.WeaponData & 0xff) == 0 && (WeaponLatestPrimary & 0xff) != 0 && T6BgWeaponsPs.PlayerHasWeapon(ps, WeaponLatestPrimary))
        {
            SelectWeaponIndex(WeaponLatestPrimary, ps, defs);
            return;
        }
        if ((ps.WeapFlags & 0x200) != 0)
            return;
        var def = defs.Def(ps.WeaponData);
        bool altMode = def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE;
        if (!altMode)
            WeaponForcedSelect = true;
        if (def.cancelAutoHolsterWhenEmpty)
            return;
        if (altMode)
        {
            // 007e3020: the weapon the alt mode came from is no longer held: weapon 0 is selected.
            if (!T6BgWeaponsPs.PlayerHasWeapon(ps, PrimaryForAlt(ps, defs, ps.WeaponData)))
            {
                SelectWeaponIndex(0, ps, defs);
                return;
            }
            uint primary = PrimaryForAlt(ps, defs, ps.WeaponData);
            if (T6BgWeaponsAmmo.WeaponAmmo(defs, ps, primary) != 0)
            {
                SelectWeaponIndex(primary, ps, defs);
                return;
            }
        }
        if (CycleWeapPrimary(cgame, nextOtherFlags, true, true, ps, defs))
            return;
        if (altMode)
        {
            uint primary = PrimaryForAlt(ps, defs, ps.WeaponData);
            if (T6BgWeapons.IsAltWeaponAdsOnly(defs, ps.WeaponData))
                return;
            if (T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, primary) == T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, ps.WeaponData))
                return;
            SelectWeaponIndex(primary, ps, defs);
            return;
        }
        if (ps.WeaponData == WeaponSelect)
            WeaponForcedSelect = false;
    }

    // ===== t6mp 007e48a0 (lcn; ESI = &cg.predictedPlayerState) =====
    // After CG_FireWeapon (0056eb10) for the viewed player (0056f04f): a clip-only weapon whose last round went (no
    // clip, no reserve) leaves the predicted playerState (BG_TakePlayerWeapon 004d11b0) and CG_OutOfAmmoChange picks
    // the next weapon. Not while linked (linkFlags 4), not a weapon with a detonator, and not equipment or a
    // specific-use weapon (offhandSlot 3 / 4).
    internal void ClipOnlyWeaponFired(T6PlayerState ps, IT6WeaponDefs defs)
    {
        if ((ps.LinkFlags & 4) != 0)
            return;
        var def = defs.Def(ps.WeaponData);
        if (!def.bClipOnly)
            return;
        if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) != 0 || T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, ps.WeaponData) != 0)
            return;
        if (def.hasDetonator)
            return;
        if (def.offhandSlot is T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT or T6OffhandSlot.OFFHAND_SLOT_SPECIFIC_USE)
            return;
        T6BgWeaponsPs.TakePlayerWeapon(defs, ps, ps.WeaponData);
        OutOfAmmoChange(ps, defs);
    }

    /// <summary>EV_NOAMMO's test before CG_OutOfAmmoChange (t6mp 004efb08..004efb2d): a dual-wield weapon with ammo
    /// in either hand's clip (00639a00(ps, 0): the held weapon's clip or its dual-wield weapon's) does not switch.</summary>
    internal static bool OutOfAmmoKeepsWeapon(T6PlayerState ps, IT6WeaponDefs defs, uint eventWeapon) =>
        T6BgWeapons.IsDualWield(defs, eventWeapon) &&
        (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) != 0 ||
         T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, T6BgWeapons.GetDualWieldWeapon(defs, ps.WeaponData)) != 0);

    // ===== t6mp 005fd440: CycleWeapPrimary(lcn, forward, needAmmo) =====
    bool CycleWeapPrimary(IT6WeaponSelectCgame cgame, uint nextSnapOtherFlags, bool forward, bool needAmmo, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if ((nextSnapOtherFlags & 4) == 0)
            return false;
        if (ps.PmType >= 10 || (ps.EFlags2 & 0x10000000) != 0)
            return false;
        uint selected = WeaponSelect;
        var selectedDef = defs.Def(selected);
        if (defs.LastParsedWeaponIndex + 1 < 2)
            return false;
        uint skip = 0;
        if (selectedDef.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            if (!T6BgWeapons.IsAltWeaponDisableSwitching(defs, selected))
            {
                // 007e3020: the weapon the alt mode came from is no longer held (BG_GetHeldWeapon 004420e0): weapon 0 is selected.
                if (!T6BgWeaponsPs.PlayerHasWeapon(ps, PrimaryForAlt(ps, defs, selected)))
                {
                    SelectWeaponIndex(0, ps, defs);
                    return false;
                }
                SelectWeaponIndex(PrimaryForAlt(ps, defs, selected), ps, defs);
                return true;
            }
            skip = PrimaryForAlt(ps, defs, selected);
        }
        if (selectedDef.inventoryType != T6InventoryType.WEAPINVENTORY_PRIMARY && (WeaponLatestPrimary & 0xff) != 0 &&
            selectedDef.inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE && T6BgWeaponsPs.PlayerHasWeapon(ps, WeaponLatestPrimary))
        {
            SelectLatestPrimaryFromCycle(cgame, nextSnapOtherFlags, ps, defs);
            return true;
        }
        if (defs.Def(ps.WeaponData).bIsCarriedKillstreakWeapon && (WeaponLatestPrimary & 0xff) != 0 &&
            WeaponLatestPrimary != ps.WeaponData && T6BgWeaponsPs.PlayerHasWeapon(ps, WeaponLatestPrimary) &&
            !defs.Def(WeaponLatestPrimary).bIsCarriedKillstreakWeapon)
        {
            SelectLatestPrimaryFromCycle(cgame, nextSnapOtherFlags, ps, defs);
            return true;
        }
        int direction = forward ? 1 : -1;
        int start = (selected & 0xff) != 0 ? Math.Max(HeldSlot(ps, selected), 0) : 0;
        int slot = start;
        while (true)
        {
            slot = (direction + slot) % T6PlayerState.MaxHeldWeapons;
            if (slot < 0)
                slot = T6PlayerState.MaxHeldWeapons - 1;
            if (slot == start)
                break;
            uint candidate = ps.HeldWeapons[slot].Weapon;
            if (IsNone(candidate) || candidate == skip)
                continue;
            var def = defs.Def(candidate);
            // 00639a00: ammo in the weapon's clip or in its dual-wield weapon's.
            if (needAmmo && T6BgWeaponsAmmo.WeaponAmmo(defs, ps, candidate) == 0 && !def.unlimitedAmmo &&
                T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, candidate) == 0 &&
                T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, T6BgWeapons.GetDualWieldWeapon(defs, candidate)) == 0)
                continue;
            if (def.inventoryType is T6InventoryType.WEAPINVENTORY_ALTMODE or T6InventoryType.WEAPINVENTORY_DWLEFTHAND or
                T6InventoryType.WEAPINVENTORY_ITEM or T6InventoryType.WEAPINVENTORY_OFFHAND or T6InventoryType.WEAPINVENTORY_MELEE)
                continue;
            if (def.bIsCarriedKillstreakWeapon)
                continue;
            if (!IsNone(T6BgWeapons.GetAltWeapon(defs, candidate)))
            {
                uint last = GetLastWeaponForAlt(ps, defs, candidate);
                if (!IsNone(last))
                    candidate = last;
            }
            SelectWeaponIndex(candidate, ps, defs);
            return true;
        }
        if (!T6BgWeaponsPs.PlayerHasWeapon(ps, WeaponSelect))
            SelectWeaponIndex(0, ps, defs);
        return false;
    }
}

/// <summary>
/// The cgame of a simulation that owns its playerState and has no server or HUD (T6LocalPlayerSim): its clock, a next
/// snapshot that allows weapon selection (otherFlags 4), and the registered defaults of the three dvars.
/// </summary>
internal sealed class T6LocalWeaponSelectCgame(Func<int> time) : IT6WeaponSelectCgame
{
    public int Time => time();
    public bool DemoPlaying => false;
    public uint? NextSnapOtherFlags => 4;
    public bool InKillCam => false;
    public bool AlwaysSwitchAwayFromBriefcase => true;
    public bool UseWeaponSwitchReloadCancel => true;
    public bool AltModeKillstreakFix => true;
    public int BriefcaseAnimType => -1;
    public void SetInvalidCmdHint(int type) { }
    public int WeaponSelectTime { get; set; }
    public void StampAmmoFadeTime() { }
    public void MenuShowNotify(int type) { }
    public void WeaponSelected(uint weapon, bool snapshotPlayerState) { }
    public void ClearToggleAds() { }
}
