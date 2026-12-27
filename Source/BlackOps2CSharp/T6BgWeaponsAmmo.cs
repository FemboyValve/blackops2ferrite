namespace T6.Game;

/// <summary>
/// bg_weapons_ammo.obj on the player state (retail dedicated server addresses): the ammo pool / clip accessors keyed
/// by the weapon each is stored under, the clip size and the player's ammo caps, and the PM_ clip helpers. The
/// player state keeps ammo per held-weapon slot: ammoNotInClip[i] / ammoInClip[i] belong to heldWeapons[i].
/// </summary>
internal static class T6BgWeaponsAmmo
{
    /// <summary>Index of the held-weapon slot holding exactly this weapon data, or -1 (the retail loops all run to 15).</summary>
    public static int FindHeld(T6PlayerState ps, uint weaponData)
    {
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
            if (ps.HeldWeapons[i].Weapon == weaponData)
                return i;
        return -1;
    }

    /// <summary>
    /// BG_GetWeaponForAmmoClip (0x0086f260): the weapon whose clip this weapon uses. An ALTMODE weapon (that does not
    /// ignore attachments and is not dual wield) uses its alt weapon's; a charge-shot weapon walks the variant chain
    /// (iVariantCount &lt; 0 -> the variant index -iVariantCount) to the end.
    /// </summary>
    public static uint GetWeaponForAmmoClip(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        uint result = weapon;
        if (v.WeapDef!.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && !v.bIgnoreAttachments && !v.WeapDef.bDualWield)
            result = T6BgWeapons.GetAltWeapon(defs, weapon);
        if (T6BgWeapons.GetFireType(defs, weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
        {
            int count = v.iVariantCount;
            while (count < 0)
            {
                result ^= (((uint)-count) ^ result) & 0xff;
                count = defs.Variant(result).iVariantCount;
            }
        }
        return result;
    }

    /// <summary>
    /// BG_GetWeaponForAmmoPool (0x0086f2e0): as the clip version for ALTMODE weapons (without the dual-wield
    /// exception) and additionally a dual-wield weapon that is a left hand (DWLEFTHAND) or has playerAnimType 1 uses
    /// its dual-wield partner's pool.
    /// </summary>
    public static uint GetWeaponForAmmoPool(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        uint result = weapon;
        if (v.WeapDef!.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && !v.bIgnoreAttachments)
            result = T6BgWeapons.GetAltWeapon(defs, weapon);
        if (T6BgWeapons.IsDualWield(defs, weapon))
        {
            var def = v.WeapDef;
            if (def.inventoryType == T6InventoryType.WEAPINVENTORY_DWLEFTHAND || (T6BgWeapons.IsDualWield(defs, weapon) && def.playerAnimType == 1))
                result = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
        }
        if (T6BgWeapons.GetFireType(defs, weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
        {
            int count = v.iVariantCount;
            while (count < 0)
            {
                result ^= (((uint)-count) ^ result) & 0xff;
                count = defs.Variant(result).iVariantCount;
            }
        }
        return result;
    }

    /// <summary>BG_GetAmmoInClip (0x00870350).</summary>
    public static int GetAmmoInClip(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        return slot < 0 ? 0 : ps.AmmoInClip[slot];
    }

    /// <summary>BG_GetAmmoNotInClip (0x00870380).</summary>
    public static int GetAmmoNotInClip(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoPool(defs, weapon));
        return slot < 0 ? 0 : ps.AmmoNotInClip[slot];
    }

    /// <summary>BG_GetTotalAmmoReserve (t6mp 0068d460; server0086fcf0).
    /// Shared-cap groups deduplicate clip and pool slots independently. Both native
    /// arrays start at zero: mapped held slot zero is deliberately skipped, as
    /// verified in the paired client instructions (0068d530 /0068d585).</summary>
    public static int GetTotalAmmoReserve(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        var def = defs.Def(weapon);
        if (def.iSharedAmmoCapIndex < 0)
            return def.bClipOnly ? GetAmmoInClip(defs, ps, weapon) : GetAmmoNotInClip(defs, ps, weapon);
        Span<int> clips = stackalloc int[T6PlayerState.MaxHeldWeapons];
        Span<int> pools = stackalloc int[T6PlayerState.MaxHeldWeapons];
        clips.Clear(); pools.Clear();
        int total = 0;
        foreach (var held in ps.HeldWeapons)
        {
            uint current = held.Weapon;
            if (current == 0 || (current & 0xff) == 0) continue;
            var currentDef = defs.Def(current);
            if (currentDef.iSharedAmmoCapIndex != def.iSharedAmmoCapIndex) continue;
            bool clipOnly = currentDef.bClipOnly;
            int slot = FindHeld(ps, clipOnly ? GetWeaponForAmmoClip(defs, current) : GetWeaponForAmmoPool(defs, current));
            Span<int> seen = clipOnly ? clips : pools;
            if (seen.Contains(slot)) continue;
            int empty = seen.IndexOf(0);
            if (empty >= 0) seen[empty] = slot;
            total = unchecked(total + (clipOnly ? GetAmmoInClip(defs, ps, current) : GetAmmoNotInClip(defs, ps, current)));
        }
        return total;
    }

    /// <summary>
    /// BG_AddAmmoToClip (0x0086f890): count = max(count + amount, 0); returns the new count. Retail falls through to a
    /// write at address 0 when no held slot holds the clip weapon: a loud trap.
    /// </summary>
    public static int AddAmmoToClip(IT6WeaponDefs defs, T6PlayerState ps, uint weapon, int amount)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        if (slot < 0)
            throw new T6WeaponTrap(0x0086f8cb, $"BG_AddAmmoToClip: not holding the clip weapon of {weapon:x} (retail writes address 0)");
        int count = ps.AmmoInClip[slot] + amount;
        count = (count < 1 ? 0 : -1) & count;
        ps.AmmoInClip[slot] = count;
        return count;
    }

    /// <summary>BG_SetAmmoInClip (0x0086f8f0): count = max(amount, 0); a missing slot writes address 0 in retail (a loud trap).</summary>
    public static void SetAmmoInClip(IT6WeaponDefs defs, T6PlayerState ps, uint weapon, int amount)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        if (slot < 0)
            throw new T6WeaponTrap(0x0086f91f, $"BG_SetAmmoInClip: not holding the clip weapon of {weapon:x} (retail writes address 0)");
        ps.AmmoInClip[slot] = (amount < 1 ? 0 : -1) & amount;
    }

    /// <summary>BG_AddAmmoToPool (0x0086f940): count += amount, floored at 0; a missing slot does nothing.</summary>
    public static void AddAmmoToPool(IT6WeaponDefs defs, T6PlayerState ps, uint weapon, int amount)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoPool(defs, weapon));
        if (slot < 0)
            return;
        ps.AmmoNotInClip[slot] += amount;
        if (ps.AmmoNotInClip[slot] < 0)
            ps.AmmoNotInClip[slot] = 0;
    }

    /// <summary>
    /// BG_SetAmmoInPool (0x0086f980): count = max(amount, 0). A missing slot prints "Tried to set ammo but we are not
    /// holding the weapon %s" (Com_PrintError channel 0x1b); the port reports it through <paramref name="printError"/>.
    /// </summary>
    public static void SetAmmoInPool(IT6WeaponDefs defs, T6PlayerState ps, uint weapon, int amount, Action<string>? printError = null)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoPool(defs, weapon));
        if (slot < 0)
        {
            printError?.Invoke($"Tried to set ammo but we are not holding the weapon {weapon:x}\n");
            return;
        }
        ps.AmmoNotInClip[slot] = amount < 0 ? 0 : amount;
    }

    /// <summary>BG_WeaponAmmo (0x0086fe90): the pool count plus the clip count.</summary>
    public static int WeaponAmmo(IT6WeaponDefs defs, T6PlayerState ps, uint weapon)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoPool(defs, weapon));
        int pool = slot < 0 ? 0 : ps.AmmoNotInClip[slot];
        int clipSlot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        return clipSlot < 0 ? pool : ps.AmmoInClip[clipSlot] + pool;
    }

    /// <summary>
    /// BG_GetClipSize (0x00870210). The multiplier is dvar player_clipSizeMultiplier (a NULL dvar reads 0). The
    /// leading attachments are walked: ATTACHMENT_STACKFIRE (type 0x18) returns its own iClipSize (+0xec), every
    /// other one multiplies by clipSizeScale (+0xe8). A variant clip above 1 becomes round-to-nearest-even of
    /// (float)(clip * multiplier) + 2^-30 (fld / fadd 0x3e10000000000000 / fistp), at least 1; a clip of 0 or 1 is returned as is.
    /// </summary>
    public static int GetClipSize(IT6WeaponDefs defs, T6WeaponDvars dvars, uint weapon)
    {
        var v = defs.Variant(weapon);
        float multiplier = dvars.PlayerClipSizeMultiplier;
        foreach (var a in T6BgWeapons.Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (a.attachmentType == T6AttachmentType.ATTACHMENT_STACKFIRE)
                return a.iClipSize;
            multiplier = multiplier * a.clipSizeScale;
        }
        int clip = v.iClipSize;
        if (clip > 1)
        {
            float scaled = (float)clip * multiplier;
            clip = (int)Math.Round((double)scaled + 9.313225746154785E-10, MidpointRounding.ToEven);
            if (clip < 1)
                clip = 1;
        }
        return clip;
    }

    /// <summary>PM_WeaponUseAmmo (0x00870110): removes min(amount, clip) from the clip; returns the new clip count.</summary>
    public static int WeaponUseAmmo(IT6WeaponDefs defs, T6PlayerState ps, uint weapon, int amount)
    {
        int slot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        int inClip = slot < 0 ? 0 : ps.AmmoInClip[slot];
        if (amount <= inClip)
            inClip = amount;
        return AddAmmoToClip(defs, ps, weapon, -inClip);
    }

    /// <summary>PM_WeaponAmmoAvailable (0x00870160): the clip count of the weapon being run (the dual-wield partner for the left gun).</summary>
    public static int WeaponAmmoAvailable(IT6WeaponDefs defs, T6PlayerState ps)
    {
        uint weapon = ps.WeaponData;
        if (ps.BRunLeftGun)
            weapon = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
        int slot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        return slot < 0 ? 0 : ps.AmmoInClip[slot];
    }

    /// <summary>
    /// PM_WeaponClipEmpty (0x008701a0): 0 for an unlimited-ammo weapon; else 1 when the clip count is 0 or the
    /// clip weapon is not held.
    /// </summary>
    public static bool WeaponClipEmpty(IT6WeaponDefs defs, T6PlayerState ps)
    {
        uint weapon = ps.WeaponData;
        if (defs.Def(weapon).unlimitedAmmo)
            return false;
        if (ps.BRunLeftGun)
            weapon = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
        int slot = FindHeld(ps, GetWeaponForAmmoClip(defs, weapon));
        return slot < 0 || ps.AmmoInClip[slot] == 0;
    }

    /// <summary>
    /// BG_GetAmmoPlayerMax (0x0086fa00): the shared ammo cap of the weapon when it has one; a clip-only weapon's clip
    /// size; else the sum over the held weapons that use the same pool (other than <paramref name="exclude"/>, and,
    /// for an ALTMODE one, other than the alt of the excluded weapon) of their cap or iMaxAmmo (times the clip size
    /// when the count is clip relative).
    /// </summary>
    public static int GetAmmoPlayerMax(IT6WeaponDefs defs, T6WeaponDvars dvars, T6PlayerState ps, uint weapon, uint exclude)
    {
        var def = defs.Def(weapon);
        uint pool = GetWeaponForAmmoPool(defs, weapon);
        if (def.iSharedAmmoCapIndex > -1)
            return defs.SharedAmmoCap(def.iSharedAmmoCapIndex);
        if (def.bClipOnly)
            return GetClipSize(defs, dvars, weapon);
        int total = 0;
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            uint held = ps.HeldWeapons[i].Weapon;
            if (held == exclude)
                continue;
            var heldDef = defs.Def(held);
            if (GetWeaponForAmmoPool(defs, held) != pool)
                continue;
            if (heldDef.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && !(exclude == 0 || (exclude & 0xff) == 0))
            {
                if ((T6BgWeapons.GetAltWeapon(defs, held) & 0xff) == (exclude & 0xff))
                    continue;
            }
            if (heldDef.iSharedAmmoCapIndex > -1)
                return defs.SharedAmmoCap(heldDef.iSharedAmmoCapIndex);
            total += heldDef.ammoCountClipRelative ? GetClipSize(defs, dvars, held) * heldDef.iMaxAmmo : heldDef.iMaxAmmo;
        }
        return total;
    }

    /// <summary>
    /// BG_GetMaxPickupableAmmo (0x0086fb30): for a weapon without a shared cap: the player's max less the pool count
    /// (clip-only: clip size less the clip count). With a shared cap: the cap less the ammo already held across the
    /// held weapons that share it, each pool (clip for clip-only weapons) counted once. The "counted" lists are
    /// zero-initialised slot-index lists, so slot 0 reads as already counted (a retail quirk reproduced).
    /// </summary>
    public static int GetMaxPickupableAmmo(IT6WeaponDefs defs, T6WeaponDvars dvars, T6PlayerState ps, uint weapon)
    {
        var poolSeen = new int[15];
        var clipSeen = new int[15];
        var def = defs.Def(weapon);
        int capIndex = def.iSharedAmmoCapIndex;
        if (capIndex < 0)
        {
            if (!def.bClipOnly)
                return GetAmmoPlayerMax(defs, dvars, ps, weapon, 0) - GetAmmoNotInClip(defs, ps, weapon);
            return GetClipSize(defs, dvars, weapon) - GetAmmoInClip(defs, ps, weapon);
        }
        int remaining = defs.SharedAmmoCap(capIndex);
        foreach (var heldSlot in ps.HeldWeapons)
        {
            uint held = heldSlot.Weapon;
            if (held == 0 || (held & 0xff) == 0 || defs.Def(held).iSharedAmmoCapIndex != capIndex)
                continue;
            int[] seen;
            int slot;
            int count;
            if (!defs.Def(held).bClipOnly)
            {
                seen = poolSeen;
                slot = FindHeld(ps, GetWeaponForAmmoPool(defs, held));
                if (Array.IndexOf(seen, slot) >= 0)
                    continue;
                int free = Array.IndexOf(seen, 0);
                if (free >= 0)
                    seen[free] = slot;
                count = GetAmmoNotInClip(defs, ps, held);
            }
            else
            {
                seen = clipSeen;
                slot = FindHeld(ps, GetWeaponForAmmoClip(defs, held));
                if (Array.IndexOf(seen, slot) >= 0)
                    continue;
                int free = Array.IndexOf(seen, 0);
                if (free >= 0)
                    seen[free] = slot;
                count = GetAmmoInClip(defs, ps, held);
            }
            remaining -= count;
        }
        return remaining;
    }
}
