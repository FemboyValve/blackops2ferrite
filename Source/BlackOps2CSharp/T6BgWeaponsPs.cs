namespace T6.Game;

/// <summary>
/// bg_weapons.obj on the player state (retail dedicated server addresses; recovered bg_weapons.cpp): the held-weapon
/// slot accessors and the weapon-switch predicates. Held weapons are matched on the full weaponData (attachments
/// included); a weapon of none (data 0 or index 0) never matches.
/// </summary>
internal static class T6BgWeaponsPs
{
    static bool IsNone(uint weapon) => weapon == 0 || (weapon & 0xff) == 0;

    /// <summary>BG_GetHeldWeaponConst (0x00576780): the slot holding exactly this weapon, or null.</summary>
    public static T6HeldWeapon? GetHeldWeapon(T6PlayerState ps, uint weapon)
    {
        if (IsNone(weapon))
            return null;
        int slot = T6BgWeaponsAmmo.FindHeld(ps, weapon);
        return slot < 0 ? null : ps.HeldWeapons[slot];
    }

    /// <summary>BG_PlayerHasWeapon (0x00412070).</summary>
    public static bool PlayerHasWeapon(T6PlayerState ps, uint weapon) => GetHeldWeapon(ps, weapon) != null;

    /// <summary>BG_PlayerWeaponQuickReload (0x008628f0): the slot's quickReload flag and the weapon is dual-mag.</summary>
    public static bool PlayerWeaponQuickReload(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        var held = GetHeldWeapon(ps, weapon);
        return held != null && held.QuickReload && T6BgWeapons.IsDualMag(defs, weapon);
    }

    /// <summary>BG_PlayerSetWeaponQuickReload (0x005767c0): quickReload = quickReload &amp;&amp; dual-mag.</summary>
    public static void PlayerSetWeaponQuickReload(IT6WeaponDefs defs, T6PlayerState ps, uint weapon, bool quickReload)
    {
        var held = GetHeldWeapon(ps, weapon);
        if (held != null)
            held.QuickReload = quickReload & T6BgWeapons.IsDualMag(defs, weapon);
    }

    /// <summary>BG_PlayerWeaponNeedsRechambered (0x00862840).</summary>
    public static bool PlayerWeaponNeedsRechambered(T6PlayerState ps, uint weapon) => GetHeldWeapon(ps, weapon)?.NeedsRechamber ?? false;

    /// <summary>BG_PlayerWeaponSetNeedsRechamber (0x00627fa0).</summary>
    public static void PlayerWeaponSetNeedsRechamber(T6PlayerState ps, uint weapon, bool needsRechamber)
    {
        var held = GetHeldWeapon(ps, weapon);
        if (held != null)
            held.NeedsRechamber = needsRechamber;
    }

    /// <summary>BG_PlayerEverHadWeapon (0x008627f0).</summary>
    public static bool PlayerEverHadWeapon(T6PlayerState ps, uint weapon) => GetHeldWeapon(ps, weapon)?.HeldBefore ?? false;

    /// <summary>BG_PlayerSetEverHadWeapon (0x0057a070).</summary>
    public static void PlayerSetEverHadWeapon(T6PlayerState ps, uint weapon, bool hadWeapon)
    {
        var held = GetHeldWeapon(ps, weapon);
        if (held != null)
            held.HeldBefore = hadWeapon;
    }

    /// <summary>BG_SetEverHadAllPlayerHeldWeapons (0x0057a040): every slot with a weapon of an index other than none.</summary>
    public static void SetEverHadAllPlayerHeldWeapons(T6PlayerState ps, bool hadWeapon)
    {
        foreach (var held in ps.HeldWeapons)
            if (!IsNone(held.Weapon))
                held.HeldBefore = hadWeapon;
    }

    /// <summary>BG_GetFuelTankTime (0x0086ee60).</summary>
    public static int GetFuelTankTime(T6PlayerState ps, uint weapon) => GetHeldWeapon(ps, weapon)?.FuelTankTime ?? 0;

    /// <summary>BG_PlayerFuelTankTime (0x004120c0): the same read.</summary>
    public static int PlayerFuelTankTime(T6PlayerState ps, uint weapon) => GetFuelTankTime(ps, weapon);

    /// <summary>BG_PlayerSetFuelTankTime (0x0086eeb0).</summary>
    public static void PlayerSetFuelTankTime(T6PlayerState ps, uint weapon, int time)
    {
        var held = GetHeldWeapon(ps, weapon);
        if (held != null)
            held.FuelTankTime = time;
    }

    /// <summary>BG_AddFuelTankTime (0x0086ef00).</summary>
    public static void AddFuelTankTime(T6PlayerState ps, uint weapon, int time)
    {
        var held = GetHeldWeapon(ps, weapon);
        if (held != null)
            held.FuelTankTime += time;
    }

    /// <summary>BG_PlayerWeaponIncrementADSSelect (0x00862890): adsZoomSelect = (adsZoomSelect + 1) % 2 (signed remainder).</summary>
    public static bool PlayerWeaponIncrementADSSelect(T6PlayerState ps, uint weapon)
    {
        var held = GetHeldWeapon(ps, weapon);
        if (held == null)
            return false;
        held.AdsZoomSelect = (held.AdsZoomSelect + 1) % 2;
        return true;
    }

    /// <summary>BG_IsWeaponValid (0x00862eb0).</summary>
    public static bool IsWeaponValid(IT6WeaponDefs defs, T6PlayerState ps, uint weapon) =>
        (weapon & 0xff) < defs.LastParsedWeaponIndex + 1 && PlayerHasWeapon(ps, weapon);

    /// <summary>BG_CheckIfIntroShot (0x00868ec0).</summary>
    public static bool CheckIfIntroShot(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        int length = defs.Def(weapon).iIntroFireLength;
        return length != 0 && ps.IntroShotsFired < length;
    }

    /// <summary>BG_IsAltSwitch (0x00865bf0).</summary>
    public static bool IsAltSwitch(IT6WeaponDefs defs, T6PlayerState ps, uint from, uint to)
    {
        if (IsNone(from))
            return false;
        if (!IsNone(to))
        {
            uint alt = T6BgWeapons.GetAltWeapon(defs, from);
            if (to == alt || (defs.Def(from).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && ps.LastWeaponAltModeSwitch == to))
                return true;
        }
        return false;
    }

    /// <summary>BG_IsQuickSwitch (0x00865c50).</summary>
    public static bool IsQuickSwitch(IT6WeaponDefs defs, uint from, uint to, int param)
    {
        var toDef = defs.Def(to);
        var fromDef = defs.Def(from);
        bool quick = param == 4;
        if ((from & 0xff) == 0 && toDef.weapType == T6WeapType.WEAPTYPE_PROJECTILE)
            quick = true;
        if (fromDef.bCanUseInVehicle || toDef.bCanUseInVehicle)
            quick = true;
        if (toDef.offhandSlot != T6OffhandSlot.OFFHAND_SLOT_NONE || fromDef.offhandSlot != T6OffhandSlot.OFFHAND_SLOT_NONE)
            quick = true;
        if ((to & 0xff) != 0 &&
            (toDef.weapClass == T6WeapClass.WEAPCLASS_PISTOL || toDef.weapClass == T6WeapClass.WEAPCLASS_PISTOL_SPREAD ||
             toDef.weapClass == T6WeapClass.WEAPCLASS_MELEE))
            quick = true;
        return quick;
    }

    /// <summary>BG_IsAdsOnlyWeaponChange (0x00862e60).</summary>
    public static bool IsAdsOnlyWeaponChange(IT6WeaponDefs defs, uint from, uint to)
    {
        if (T6BgWeapons.GetAltWeapon(defs, from) != to && T6BgWeapons.GetAltWeapon(defs, to) != from)
            return false;
        return T6BgWeapons.IsAltWeaponAdsOnly(defs, from) && T6BgWeapons.IsAltWeaponAdsOnly(defs, to);
    }

    /// <summary>BG_IsUseAsMeleeWeapon (0x00862f00): bHasBayonet / bUseAsMelee on the weapon or any leading attachment.</summary>
    public static bool IsUseAsMeleeWeapon(IT6WeaponDefs defs, uint weapon)
    {
        var def = defs.Def(weapon);
        bool result = def.bHasBayonet || def.bUseAsMelee;
        foreach (var a in T6BgWeapons.Attachments(defs, weapon))
        {
            if (a is null)
                return result;
            result |= a.bUseAsMelee;
        }
        return result;
    }

    /// <summary>BG_UsingVehicleWeapon (0x00864ce0): on a vehicle (eFlags 0x4000) with weapons disabled there and a seat below 5.</summary>
    public static bool UsingVehicleWeapon(T6WeaponDvars dvars, T6PlayerState ps) =>
        (ps.EFlags & 0x4000) != 0 && dvars.PlayerDisableWeaponsOnVehicle && ps.VehiclePos < 5;

    /// <summary>BG_WeaponUsedOnVehicle (0x0086f210): !player_disableWeaponsOnVehicle (an unregistered dvar reads 1).</summary>
    public static bool WeaponUsedOnVehicle(T6WeaponDvars dvars) => !dvars.PlayerDisableWeaponsOnVehicle;

    /// <summary>BG_WeaponNotUsedOnVehicle (0x0086f1e0): player_disableWeaponsOnVehicle.</summary>
    public static bool WeaponNotUsedOnVehicle(T6WeaponDvars dvars) => dvars.PlayerDisableWeaponsOnVehicle;

    /// <summary>BG_UsingVariableZoomWeapon (0x00864d80): the weapon's three zoom fovs are not all equal.</summary>
    public static bool UsingVariableZoomWeapon(IT6WeaponDefs defs, T6PlayerState ps)
    {
        if (defs.VariantOrNull(ps.WeaponData) is null)
            return false;
        var (f1, f2, f3) = T6BgWeapons.GetADSZoomFOV(defs, ps.WeaponData);
        return f1 != f2 || f2 != f3;
    }

    /// <summary>
    /// BG_TakeHeldWeapon (0x00862fb0): zeroes the clip and pool counts of the slots holding the weapon's clip / pool
    /// weapon, then clears every slot whose weapon data equals weapon.
    /// </summary>
    public static void TakeHeldWeapon(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        int slot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, weapon));
        if (slot >= 0)
            ps.AmmoInClip[slot] = 0;
        slot = T6BgWeaponsAmmo.FindHeld(ps, T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon));
        if (slot >= 0)
            ps.AmmoNotInClip[slot] = 0;
        foreach (var held in ps.HeldWeapons)
            if (held.Weapon == weapon)
                held.Weapon = 0;
    }

    /// <summary>
    /// BG_TakePlayerWeapon (0x00863040): takes the weapon (and the alt-weapon chain and the dual-wield partner that
    /// the player holds), clears ps.weapon / ps.meleeWeapon when they were the taken weapon, idles a deploy state and
    /// resets the airburst mark.
    /// </summary>
    public static bool TakePlayerWeapon(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        if (!PlayerHasWeapon(ps, weapon))
            return false;
        TakeHeldWeapon(defs, ps, weapon);
        if (weapon == ps.WeaponData)
            ps.WeaponData = 0;
        uint w = weapon;
        if (weapon == ps.MeleeWeaponData)
            ps.MeleeWeaponData = 0;
        while (true)
        {
            w = T6BgWeapons.GetAltWeapon(defs, w);
            if (IsNone(w))
                break;
            if (T6BgWeaponsAmmo.FindHeld(ps, w) < 0)
                break;
            TakeHeldWeapon(defs, ps, w);
            if (weapon == ps.WeaponData)
                ps.WeaponData = 0;
        }
        uint dual = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
        if (!IsNone(dual) && PlayerHasWeapon(ps, dual))
        {
            TakeHeldWeapon(defs, ps, dual);
            if (weapon == ps.WeaponData)
                ps.WeaponData = 0;
        }
        int state = ps.Weaponstate;
        if (state == 0x2c || state == 0x2d || state == 0x2e)
        {
            ps.EFlags &= 0xfffffcff;
            T6PmWeaponState.Idle(ps);
        }
        if (defs.Def(weapon).bAirburstWeapon)
            ps.AirburstMarkDistance = 0;
        return true;
    }

    /// <summary>BG_TakeClipOnlyWeaponIfEmpty (0x008662d0).</summary>
    public static void TakeClipOnlyWeaponIfEmpty(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        if ((weapon & 0xff) == 0 || !PlayerHasWeapon(ps, weapon))
            return;
        var def = defs.Def(weapon);
        if (!def.bClipOnly)
            return;
        if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) != 0)
            return;
        if (T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) == 0 && !def.hasDetonator && !def.plantable && weapon != ps.InventoryWeapon)
            TakePlayerWeapon(defs, ps, weapon);
    }

    /// <summary>
    /// BG_HoldWeapon (0x0086ef50): puts the weapon in the first free held-weapon slot (a slot is free when its weapon
    /// is none), zeroing the whole slot first, then sets its quick-reload flag as BG_PlayerSetWeaponQuickReload(true).
    /// </summary>
    public static bool HoldWeapon(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        int i = 0;
        while (!(ps.HeldWeapons[i].Weapon == 0 || (ps.HeldWeapons[i].Weapon & 0xff) == 0))
        {
            if (++i > 14)
                return false;
        }
        // The slot is cleared (28 bytes) and the weapon stored; the ammo counters of the slot are untouched.
        ps.HeldWeapons[i] = new T6HeldWeapon { Weapon = weapon };
        PlayerSetWeaponQuickReload(defs, ps, weapon, true);
        return true;
    }

    /// <summary>
    /// BG_PlayerHasCompatibleWeapon (0x0086ec30): some held weapon (index other than none) uses the same ammo pool
    /// weapon as <paramref name="weapon"/> or one with the same index.
    /// </summary>
    public static bool PlayerHasCompatibleWeapon(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        uint pool = T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon);
        foreach (var held in ps.HeldWeapons)
        {
            if (IsNone(held.Weapon))
                continue;
            uint heldPool = T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, held.Weapon);
            if (heldPool == pool || (heldPool & 0xff) == (pool & 0xff))
                return true;
        }
        return false;
    }

    /// <summary>
    /// BG_GetFirstAvailableOffhand (0x00862d70): the first held weapon of an offhand slot class (LETHAL / TACTICAL /
    /// specific use grenade, slot - 1 &lt; 3 unsigned) usable now. Outside a zombies session the n-th such weapon is
    /// picked by <paramref name="skip"/> (1 for the offhand slot 2, else 0); a weapon with no ammo and no detonator is
    /// not available (a slot 1 request with throw-back time left still returns it). In zombies the slot must match
    /// and nothing is skipped.
    /// </summary>
    public static uint GetFirstAvailableOffhand(IT6WeaponDefs defs, T6PlayerState ps, int slot, bool zombiesSession)
    {
        int skip = slot != 1 && slot == 2 ? 1 : 0;
        if (zombiesSession)
            skip = 0;
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            uint w = ps.HeldWeapons[i].Weapon;
            if (IsNone(w))
                continue;
            var def = defs.Def(w);
            if (zombiesSession && slot != def.offhandSlot)
                continue;
            if ((uint)(def.offhandSlot - T6OffhandSlot.OFFHAND_SLOT_LETHAL_GRENADE) >= 3u)
                continue;
            if (skip >= 1)
            {
                --skip;
                continue;
            }
            if (T6BgWeaponsAmmo.WeaponAmmo(defs, ps, w) < 1 && !def.hasDetonator)
            {
                if (slot != 1)
                    return 0;
                if (ps.ThrowBackGrenadeTimeLeft < 1)
                    return 0;
            }
            return w;
        }
        return 0;
    }
    /// <summary>
    /// BG_GetFirstEquippedOffhand (0x00862e20): the first held weapon whose offhand slot is the requested one (ammo is not
    /// looked at), or 0.
    /// </summary>
    public static uint GetFirstEquippedOffhand(IT6WeaponDefs defs, T6PlayerState ps, int offhandSlot)
    {
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            uint w = ps.HeldWeapons[i].Weapon;
            if (w == 0 || (w & 0xff) == 0 || defs.Def(w).offhandSlot != offhandSlot)
                continue;
            return w;
        }
        return 0;
    }
    /// <summary>
    /// BG_GetViewmodelWeaponIndex (0x00862d00): the weapon whose model is in hand: the offhand weapon in an offhand state
    /// (weapFlags 2), the melee weapon in a melee state unless the held weapon is itself a melee weapon (or the state is the
    /// melee end), else ps.weapon.
    /// </summary>
    public static uint GetViewmodelWeapon(IT6WeaponDefs defs, T6PlayerState ps)
    {
        int s = ps.Weaponstate;
        if ((ps.WeapFlags & 2) != 0 && 0x15 < s && s < 0x1e)
            return ps.OffHandWeaponData;
        if (s == 0x13 || s == 0x14 || s == 0x15)
        {
            if (!IsUseAsMeleeWeapon(defs, ps.WeaponData) && s != 0x15)
                return ps.MeleeWeaponData;
        }
        return ps.WeaponData;
    }
}
