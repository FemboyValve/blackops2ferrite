using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The weapons of a player, on the server: G_GivePlayerWeapon and the ammo setup behind giveweapon, and the player
// weapon builtins (giveweapon, takeweapon, hasweapon, getcurrentweapon, takeallweapons, the ammo accessors). The
// playerState lives in game memory (gclient_t.ps); the code works on the managed model (T6PlayerState) loaded from it
// by the two player-state bridges and stored back afterwards. t6mp handlers (the addresses in the banners), with the
// dedicated server's recovered names (g_items.cpp, g_client_script_cmd_mp.cpp) as the guide.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The managed playerState of a client entity, read from game memory.</summary>
    T6PlayerState LoadPlayerState(uint ent)
    {
        uint client = mem.U32(ent + GL.gentity_t.client);
        var ps = new T6PlayerState();
        T6PlayerStateBridge.Load(mem, client, ps);
        T6PlayerStateWeaponBridge.Load(mem, client, ps);
        return ps;
    }

    void StorePlayerState(uint ent, T6PlayerState ps)
    {
        uint client = mem.U32(ent + GL.gentity_t.client);
        T6PlayerStateBridge.Store(mem, client, ps);
        T6PlayerStateWeaponBridge.Store(mem, client, ps);
    }

    /// <summary>clientSession_t.cmd.weapon of the client (the usercmd the client last sent: the weapon it selected).</summary>
    ref uint SessCmdWeapon(uint ent) =>
        ref mem.U32(mem.U32(ent + GL.gentity_t.client) + (uint)(GL.gclient_t.sess + GL.clientSession_t.cmd + GL.usercmd_s.weapon));

    // ===== t6mp 0062d4d0: G_SetEquippedOffHand(clientNum, offHandWeapon) (server 0062d4d0) =====
    // A reliable server command "%c %i" with the command letter 0x5c and the weapon data.
    void G_SetEquippedOffHand(int clientNum, uint offHandWeapon) =>
        SV_GameSendServerCommand(clientNum, 1, $"{(char)0x5c} {(int)offHandWeapon}");

    // ===== t6mp 00546160: G_GivePlayerWeapon(ps, weapon, altModelIndex, weaponOptions) (server 0062cfe0) =====
    // A weapon the player already holds, or one whose weapon class is a turret / non-player or whose gun model for
    // altModelIndex is missing, is not given (0). BG_EnsureUniqueAttachments, then BG_HoldWeapon (the first free held
    // slot); its needsRechamber / everHeld flags cleared, the slot's model and render options set. An ITEM weapon is
    // done; a MELEE inventory one becomes the melee weapon; a weapon with an offhand class becomes the offhand
    // weapon when none is set (announced to the client), or, when the current offhand has no ammo left, the first
    // available offhand of that slot (else this weapon). Otherwise the alt weapons the player lacks are held too
    // (a charge-shot weapon excepted) and then the dual wield partner. No free slot: the warning "WARNING: Trying to
    // give the player a weapon %s when they have no held weapon slots free." and 0.
    bool G_GivePlayerWeapon(T6PlayerState ps, uint weapon, int altModelIndex, uint weaponOptions)
    {
        var defs = WeaponDefs;
        if (T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))
            return false;
        var def = defs.Def(weapon);
        if (def.weapClass == T6WeapClass.WEAPCLASS_TURRET || def.weapClass == T6WeapClass.WEAPCLASS_NON_PLAYER ||
            !defs.HasGunModel(weapon, altModelIndex))
            return false;
        uint given = weapon;
        weapon = T6BgWeaponsAttach.EnsureUniqueAttachments(defs, WeaponDvarsLive(), weapon);
        if (T6BgWeaponsPs.HoldWeapon(defs, ps, weapon))
        {
            T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, false);
            T6BgWeaponsPs.PlayerSetEverHadWeapon(ps, weapon, false);
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon)!;
            held.Model = (byte)altModelIndex;
            held.Options = weaponOptions;
            if (def.weapClass == T6WeapClass.WEAPCLASS_ITEM)
                return true;
            if (def.inventoryType == T6InventoryType.WEAPINVENTORY_MELEE)
                ps.MeleeWeaponData = weapon;
            if (def.offhandClass != T6OffhandClass.OFFHAND_CLASS_NONE)
            {
                uint current = ps.OffHandWeaponData & 0xff;
                if (current == 0)
                {
                    ps.OffHandWeaponData = weapon;
                    G_SetEquippedOffHand(ps.ClientNum, weapon);
                    return true;
                }
                if (T6BgWeaponsAmmo.WeaponAmmo(defs, ps, ps.OffHandWeaponData) > 0)
                    return true;
                uint next = T6BgWeaponsPs.GetFirstAvailableOffhand(defs, ps, defs.Def(current).offhandSlot, zombiesSession: false);
                ps.OffHandWeaponData = (next & 0xff) == 0 ? weapon : next;
                G_SetEquippedOffHand(ps.ClientNum, ps.OffHandWeaponData);
                return true;
            }
            uint alt = T6BgWeapons.GetAltWeapon(defs, weapon);
            if ((alt & 0xff) != 0)
            {
                while (!T6BgWeaponsPs.PlayerHasWeapon(ps, alt) && T6BgWeapons.GetFireType(defs, weapon) != T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
                {
                    if (!T6BgWeaponsPs.HoldWeapon(defs, ps, alt))
                        goto NoSlot;
                    T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, weapon, false);
                    T6BgWeaponsPs.PlayerSetEverHadWeapon(ps, weapon, false);
                    var altHeld = T6BgWeaponsPs.GetHeldWeapon(ps, alt)!;
                    altHeld.Model = (byte)altModelIndex;
                    altHeld.Options = weaponOptions;
                }
            }
            uint dual = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
            if (dual == 0 || (dual & 0xff) == 0)
                return true;
            if (T6BgWeaponsPs.HoldWeapon(defs, ps, dual))
            {
                T6BgWeaponsPs.PlayerWeaponSetNeedsRechamber(ps, dual, false);
                T6BgWeaponsPs.PlayerSetEverHadWeapon(ps, dual, false);
                var dualHeld = T6BgWeaponsPs.GetHeldWeapon(ps, dual)!;
                dualHeld.Model = (byte)altModelIndex;
                dualHeld.Options = weaponOptions;
                return true;
            }
        }
    NoSlot:
        Com_Printf(0x1b, $"WARNING: Trying to give the player a weapon {T6BgWeaponsAttach.GetWeaponName(defs, given)} when they have no held weapon slots free.\n");
        return false;
    }

    /// <summary>The weapon dvars with their live values (a dvar not registered keeps its registration default).</summary>
    T6WeaponDvars WeaponDvarsLive() => WeaponDvars();

    // ===== Fill_Clip(ps, weapon) (server 00599330) =====
    // A registered weapon: moves min(clip size - clip count, pool count) from the pool into the clip.
    void Fill_Clip(T6PlayerState ps, uint weapon)
    {
        var defs = WeaponDefs;
        if ((weapon & 0xff) == 0 || (weapon & 0xff) >= (uint)defs.LastParsedWeaponIndex + 1)
            return;
        int inClip = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        int clipSize = T6BgWeaponsAmmo.GetClipSize(defs, WeaponDvarsLive(), weapon);
        int pool = T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon);
        int amount = clipSize - inClip;
        if (pool < amount)
            amount = pool;
        if (amount != 0)
        {
            T6BgWeaponsAmmo.AddAmmoToPool(defs, ps, weapon, -amount);
            T6BgWeaponsAmmo.AddAmmoToClip(defs, ps, weapon, amount);
        }
    }

    // ===== G_GetNeededStartAmmo(ent, weapon) (server 0057a1d0) =====
    // The start ammo (iStartAmmo, times the clip size when clip relative) the weapon still lacks: its pool plus (outside
    // zombies) its clip, plus for every other held weapon on the same ammo pool its clip less its own start ammo, floored
    // at 0, taken from the weapon's start ammo.
    int G_GetNeededStartAmmo(T6PlayerState ps, uint weapon)
    {
        var defs = WeaponDefs;
        var dvars = WeaponDvarsLive();
        var variant = defs.Variant(weapon);
        uint pool = T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon);
        int have = T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon);
        have += T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        foreach (var slot in ps.HeldWeapons)
        {
            uint held = slot.Weapon;
            if ((held & 0xff) == 0)
                continue;
            if (T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, held) == pool && !ReferenceEquals(defs.Variant(held), variant))
            {
                var heldDef = defs.Def(held);
                int start = heldDef.ammoCountClipRelative ? T6BgWeaponsAmmo.GetClipSize(defs, dvars, held) * heldDef.iStartAmmo : heldDef.iStartAmmo;
                have += T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, held) - start;
            }
        }
        if (have < 0)
            have = 0;
        var def = defs.Def(weapon);
        return (def.ammoCountClipRelative ? T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) * def.iStartAmmo : def.iStartAmmo) - have;
    }

    // ===== Add_Ammo(ent, weapon, count, fillClip) (server 005993a0) =====
    // Not for a weapon the player neither holds nor holds a compatible one of (a frag grenade excepted): 0. The count
    // goes into the pool (a clip-only weapon is given first); the clip is filled when requested (always for clip-only);
    // the pool is capped at the player's maximum (a filled clip-only weapon's pool is cleared); the clip at the clip
    // size; a shared cap that is exceeded takes the surplus back (a clip-only weapon left empty is taken). The result
    // is the total ammo added.
    int Add_Ammo(T6PlayerState ps, uint weapon, int count, bool fillClip)
    {
        var defs = WeaponDefs;
        var dvars = WeaponDvarsLive();
        if (!T6BgWeaponsPs.PlayerHasWeapon(ps, weapon) && !T6BgWeaponsPs.PlayerHasCompatibleWeapon(defs, ps, weapon) &&
            defs.Def(weapon).offhandClass != T6OffhandClass.OFFHAND_CLASS_FRAG_GRENADE)
            return 0;
        int poolBefore = T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon);
        int clipBefore = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        int max = T6BgWeaponsAmmo.GetAmmoPlayerMax(defs, dvars, ps, weapon, 0);
        T6BgWeaponsAmmo.AddAmmoToPool(defs, ps, weapon, count);
        bool clipOnly = defs.Def(weapon).bClipOnly;
        if (clipOnly)
            G_GivePlayerWeapon(ps, weapon, 0, 0);
        bool setPool;
        if ((!fillClip && !clipOnly) || (FillClipThen(ps, weapon) && !clipOnly))
        {
            setPool = T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon) > max;
        }
        else
        {
            max = 0;
            setPool = true;
        }
        if (setPool)
            T6BgWeaponsAmmo.SetAmmoInPool(defs, ps, weapon, max);
        int clip = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon);
        if (T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) < clip)
            T6BgWeaponsAmmo.SetAmmoInClip(defs, ps, weapon, T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon));
        if (defs.Def(weapon).iSharedAmmoCapIndex > -1)
        {
            int room = T6BgWeaponsAmmo.GetMaxPickupableAmmo(defs, dvars, ps, weapon);
            if (room < 0)
            {
                if (!defs.Def(weapon).bClipOnly)
                    T6BgWeaponsAmmo.AddAmmoToPool(defs, ps, weapon, room);
                else
                {
                    T6BgWeaponsAmmo.AddAmmoToClip(defs, ps, weapon, room);
                    if (T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) < 1)
                    {
                        T6BgWeaponsPs.TakePlayerWeapon(defs, ps, weapon);
                        return 0;
                    }
                }
            }
        }
        return T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) - clipBefore - poolBefore + T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, weapon);
    }

    // Fill_Clip evaluated for its side effect in a condition (the retail `(Fill_Clip(...), !bVar1)` comma expression).
    bool FillClipThen(T6PlayerState ps, uint weapon)
    {
        Fill_Clip(ps, weapon);
        return true;
    }

    // ===== G_InitializeAmmo(ent, weapon, hadWeapon) (server 0057a370) =====
    // For the weapon and then, in turn, its alt weapon / dual wield partner (at most as many steps as there are
    // registered weapons): the start ammo the weapon lacks is added (Add_Ammo, filling the clip for a new weapon); with
    // none lacking and a new weapon the clip is filled from the pool; a dual wield weapon likewise fills its partner's
    // clip. The chain continues with the alt weapon (or the dual wield one when the weapon is dual wield or has a
    // dual wield attachment, remembering the alt weapon for last) while that weapon is held; at the end the remembered
    // alt weapon gets the same treatment.
    void G_InitializeAmmo(T6PlayerState ps, uint weapon, bool hadWeapon)
    {
        var defs = WeaponDefs;
        uint original = weapon;
        int steps = defs.LastParsedWeaponIndex + 1;
        uint remembered = 0;
        while (true)
        {
            int needed = G_GetNeededStartAmmo(ps, weapon);
            if (needed < 1)
            {
                if (!hadWeapon)
                {
                    FillFromPool(ps, weapon);
                    DualWieldFill(ps, weapon);
                }
            }
            else
            {
                Add_Ammo(ps, weapon, needed, !hadWeapon);
                if (!hadWeapon)
                    DualWieldFill(ps, weapon);
            }
            uint alt = T6BgWeapons.GetAltWeapon(defs, weapon);
            uint next = alt;
            if (weapon != 0 && (weapon & 0xff) != 0)
            {
                bool dualWield = defs.Def(weapon).bDualWield;
                if (!dualWield)
                {
                    foreach (var a in T6BgWeapons.Attachments(defs, weapon))
                    {
                        if (a is null)
                            break;
                        if (a.bDualWield)
                        {
                            dualWield = true;
                            break;
                        }
                    }
                }
                if (dualWield)
                {
                    next = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
                    if ((alt & 0xff) != 0 && alt != 0)
                        remembered = alt;
                }
            }
            weapon = next;
            --steps;
            if (weapon == 0 || (weapon & 0xff) == 0 || weapon == original || steps < 0)
                break;
            // A held weapon continues the chain; one that is not held only when it is a dual wield weapon.
            if (T6BgWeaponsAmmo.FindHeld(ps, weapon) < 0 && !T6BgWeapons.IsDualWield(defs, weapon))
                break;
        }
        if (remembered != 0 && (remembered & 0xff) != 0)
        {
            int needed = G_GetNeededStartAmmo(ps, remembered);
            if (needed > 0)
                Add_Ammo(ps, remembered, needed, !hadWeapon);
            else if (!hadWeapon)
                Fill_Clip(ps, remembered);
        }
    }

    // The clip fill G_InitializeAmmo does for a new weapon (the 0057a3d0 block): a registered weapon's clip topped up
    // from its pool.
    void FillFromPool(T6PlayerState ps, uint weapon) => Fill_Clip(ps, weapon);

    void DualWieldFill(T6PlayerState ps, uint weapon)
    {
        if (T6BgWeapons.IsDualWield(WeaponDefs, weapon))
            Fill_Clip(ps, weapon);
    }
}
