namespace T6.Game;

/// <summary>
/// The bg_weapons / bg_perks helpers that the movement code calls. They are ported over the
/// <see cref="IT6PmoveHooks"/> weapon-def surface, which is the only place weapon data enters movement.
/// </summary>
internal static class T6MoveWeapons
{
    // BG_GetViewmodelWeaponIndex (bg_weapons.obj source.cpp:466).
    internal static uint ViewmodelWeapon(T6PlayerState ps, IT6MoveWeaponDefs hooks)
    {
        if ((ps.WeapFlags & 2) != 0 && 0x15 < ps.Weaponstate && ps.Weaponstate < 0x1e)
            return ps.OffHandWeaponData;
        int weaponstate = ps.Weaponstate;
        if (weaponstate == 0x13 || weaponstate == 0x14 || weaponstate == 0x15)
        {
            if (!IsUseAsMeleeWeapon(ps.WeaponData, hooks) && weaponstate != 0x15)
                return ps.MeleeWeaponData;
        }
        return ps.WeaponData;
    }

    // BG_IsUseAsMeleeWeapon (t6mp 0x005ecac0; bg_weapons.obj source.cpp:782): the weapon's bHasBayonet / bUseAsMelee ORed with the
    // bUseAsMelee of its attachments, which end at the first empty slot (BG_GetWeaponAttachments 0x004a80b0).
    internal static bool IsUseAsMeleeWeapon(uint weaponData, IT6MoveWeaponDefs hooks)
    {
        T6MoveWeaponDef def = hooks.WeaponDef(weaponData);
        bool result = def.HasBayonet || def.UseAsMelee;
        foreach (uint index in AttachmentIndices(weaponData))
        {
            if (index == 0)
                break;
            T6MoveWeaponAttachment attachment = hooks.WeaponAttachment(weaponData, index);
            if (attachment.IsNull)
                break;
            result |= attachment.UseAsMelee;
        }
        return result;
    }

    // BG_WeaponHasPerk (bg_perks.obj source.cpp:42).
    internal static bool WeaponHasPerk(uint weaponData, uint perkIndex, IT6MoveWeaponDefs hooks)
    {
        T6MoveWeaponDef def = hooks.WeaponDef(weaponData);
        uint bit = 1u << (int)(perkIndex & 0x1f);
        uint variantPerks = (perkIndex >> 5) == 0 ? def.VariantPerks0 : def.VariantPerks1;
        if ((variantPerks & bit) != 0)
            return true;
        foreach (uint index in AttachmentIndices(weaponData))
        {
            if (index == 0)
                return false;
            T6MoveWeaponAttachment attachment = hooks.WeaponAttachment(weaponData, index);
            if (attachment.IsNull)
                return false;
            uint perks = (perkIndex >> 5) == 0 ? attachment.Perks0 : attachment.Perks1;
            if ((perks & bit) != 0)
                return true;
        }
        return false;
    }

    // BG_HasPerk (server 0x00428d00; cg_draw_mp.obj source.cpp:12): the playerState perk bits, else the
    // viewmodel weapon's perks.
    internal static bool HasPerk(T6PlayerState ps, uint perkIndex, IT6MoveWeaponDefs hooks)
    {
        uint perks = (perkIndex >> 5) switch { 0 => ps.Perks0, 1 => ps.Perks1, 2 => ps.Perks2, _ => ps.Perks3 };
        if (((1u << (int)(perkIndex & 0x1f)) & perks) != 0)
            return true;
        return WeaponHasPerk(ViewmodelWeapon(ps, hooks), perkIndex, hooks);
    }

    // BG_GetADSMoveSpeedScale (bg_weapons_util.obj source.cpp:225).
    internal static float AdsMoveSpeedScale(uint weaponData, IT6MoveWeaponDefs hooks)
    {
        T6MoveWeaponDef def = hooks.WeaponDef(weaponData);
        float result = def.AdsMoveSpeedScale > 0.0f ? def.AdsMoveSpeedScale : 1.0f;
        foreach (uint index in AttachmentIndices(weaponData))
        {
            if (index == 0)
                break;
            T6MoveWeaponAttachment attachment = hooks.WeaponAttachment(weaponData, index);
            if (attachment.IsNull)
                break;
            float attachmentScale = attachment.AdsMoveSpeedScale;
            // Ordered equality skips the override; unordered (NaN) also selects the attachment.
            if (attachmentScale != hooks.DefaultWeaponAttachment().AdsMoveSpeedScale)
                result = attachmentScale;
        }
        return result;
    }

    // BG_WeaponBlocksProne (bg_weapons.obj source.cpp:1404).
    internal static bool WeaponBlocksProne(uint weaponData, IT6MoveWeaponDefs hooks) =>
        hooks.WeaponDef(weaponData).BlocksProne;

    // weapDef->offhandSlot == OFFHAND_SLOT_EQUIPMENT, inlined in the sprint button tests.
    internal static bool OffhandSlotIsEquipment(uint weaponData, IT6MoveWeaponDefs hooks) =>
        hooks.WeaponDef(weaponData).OffhandSlot == T6MoveWeaponDef.OffhandSlotEquipment;

    // PM_IsPlayerFrozenByWeapon (bg_pmove, server 0x0084b450): in a weapon state that holds the player (the offhand and
    // melee wind-ups 6/7/8/0x13..0x15 and 0x28), the weapon's freezeMovementWhenFiring decides. Weapon 0 (no weapon)
    // never freezes.
    internal static bool IsPlayerFrozenByWeapon(T6PlayerState ps, IT6PmoveHooks hooks)
    {
        int state = ps.Weaponstate;
        if (state != 6 && state != 7 && state != 8 && state != 0x28 && state != 0x13 && state != 0x14 && state != 0x15)
            return false;
        if ((ps.WeaponData & 0xff) == 0)
            return false;
        return hooks.WeaponFreezeMovementWhenFiring(ps);
    }

    // PM_ExitAimDownSight (bg_weapons, server 0x008636c0): raises event 0x11 and clears the ADS pm_flag (0x10).
    internal static void ExitAimDownSight(T6PlayerState ps)
    {
        T6PmoveEvents.AddPredictableEvent(ps, 0x11, 0);
        ps.PmFlags &= 0xffffffef;
    }

    // The three attachment slots of a Weapon: bits 8..13, 14..19 and 20..25 of weaponData.
    static uint[] AttachmentIndices(uint weaponData) =>
        [(weaponData >> 8) & 0x3f, (weaponData >> 14) & 0x3f, (weaponData >> 20) & 0x3f];
}
