namespace T6.Game;

/// <summary>
/// A weapon path the port has not transcribed (or data it cannot read): thrown loudly where retail would run code the
/// port lacks. The message names the retail address (server image, unless the text says t6mp).
/// </summary>
internal sealed class T6WeaponTrap(uint address, string what)
    : NotSupportedException($"weapon port: {what} (retail {address:x8})")
{
    public uint Address { get; } = address;
}

/// <summary>
/// bg_weaponVariantDefs and the tables around it, as the shared bg_weapons code reads them. The zone-backed store is
/// <see cref="T6ZoneWeaponDefs"/>; the unit tests supply in-memory definitions.
/// </summary>
internal interface IT6WeaponDefs
{
    /// <summary>bg_weaponVariantDefs[weapon &amp; 0xff] (BG_GetWeaponVariantDef, t6mp 0x0040b960), or null for an unregistered index.</summary>
    T6WeaponVariantDef? VariantOrNull(uint weaponData);

    /// <summary>variant->attachments[field] (the Weapon's 6-bit attachment fields index the variant's pointer array), or null for a NULL entry.</summary>
    T6WeaponAttachment? AttachmentOrNull(uint weaponData, uint field);

    /// <summary>bg_weaponAttachmentDefault (t6mp 0x0326e994): the default WeaponAttachment asset.</summary>
    T6WeaponAttachment DefaultAttachment { get; }

    /// <summary>variant->attachmentUniques[index] (95 entries), or null.</summary>
    T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weaponData, int index);

    /// <summary>bg_sharedAmmoCaps[index]->iSharedAmmoCap (t6mp 0326b158: the pool of shared-cap weapon defs).</summary>
    int SharedAmmoCap(int index);

    /// <summary>weapDef->gunXModel[index] != NULL (the first-person gun model of a model variant, 0..15).</summary>
    bool HasGunModel(uint weaponData, int index);

    /// <summary>
    /// variant->szXAnims[slot] (a weapAnimFiles_t slot, 0..87): the first-person animation clip name, or null / empty when the slot
    /// has none (the retail tests are `*szXAnims[slot] != 0`).
    /// </summary>
    string? XAnimName(uint weaponData, int slot);

    /// <summary>The weapon attachment table (s_weaponTableAttachments of the statstable's attachment table).</summary>
    IT6AttachmentTable AttachmentTable { get; }

    /// <summary>bg_lastParsedWeaponIndex (t6mp 0x0326e990 = bg_numWeapons): the highest registered weapon index.</summary>
    int LastParsedWeaponIndex { get; }

    /// <summary>g_playerAnimTypeIndex_sniper (t6mp 0x0326eaa8): the playerAnimType index of the "sniper" animation type.</summary>
    int PlayerAnimTypeSniper { get; }

    /// <summary>g_playerAnimTypeIndex_sniper_rearclip (t6mp 0x0326fe30): the index of the "rearclipsniper" animation type.</summary>
    int PlayerAnimTypeSniperRearclip { get; }
}

/// <summary>The bg_weapons accessors (BG_GetWeaponVariantDef / BG_GetWeaponDef and the Weapon bit fields).</summary>
internal static class T6Bg
{
    /// <summary>Weapon.weaponIdx (bits 0..7).</summary>
    public static uint WeaponIdx(uint weaponData) => weaponData & 0xff;

    /// <summary>Weapon.attachment1..3 (6-bit fields at bits 8, 14, 20).</summary>
    public static uint Attachment(uint weaponData, int slot) => (weaponData >> (8 + 6 * slot)) & 0x3f;

    /// <summary>BG_GetWeaponVariantDef: a NULL entry faults in retail (a loud trap here).</summary>
    public static T6WeaponVariantDef Variant(this IT6WeaponDefs defs, uint weaponData) =>
        defs.VariantOrNull(weaponData)
        ?? throw new T6WeaponTrap(0x005846f9, $"bg_weaponVariantDefs[{weaponData & 0xff}] is NULL (retail reads NULL->weapDef)");

    /// <summary>BG_GetWeaponDef (t6mp 0x005846f0): bg_weaponVariantDefs[weapon &amp; 0xff]->weapDef.</summary>
    public static T6WeaponDef Def(this IT6WeaponDefs defs, uint weaponData) => defs.Variant(weaponData).WeapDef
        ?? throw new T6WeaponTrap(0x005846f9, $"weapon {weaponData & 0xff}: the variant has no weapDef");
}

/// <summary>
/// The resolved links of the generated data classes (the generator keeps pointers as zone addresses).
/// </summary>
internal sealed partial class T6WeaponVariantDef
{
    /// <summary>weapDef (+8), resolved.</summary>
    public T6WeaponDef? WeapDef;
}

/// <summary>
/// The movement code's view of a weapon (T6MoveWeaponDef / T6MoveWeaponAttachment, the narrow record the pmove hooks
/// take) built from the real definitions.
/// </summary>
internal static class T6WeaponMove
{
    /// <summary>The fields PM_CmdScale_Walk / PM_UpdateSprint / the BG perk helpers read from bg_weaponVariantDefs[weapon].</summary>
    public static T6MoveWeaponDef MoveDef(this IT6WeaponDefs defs, uint weaponData)
    {
        T6WeaponVariantDef variant = defs.Variant(weaponData);
        T6WeaponDef def = defs.Def(weaponData);
        return new T6MoveWeaponDef(
            def.moveSpeedScale, def.adsMoveSpeedScale, def.sprintDurationScale, def.offhandSlot,
            def.blocksProne, def.bHasBayonet, def.bUseAsMelee, def.mountableWeapon,
            variant.perks[0], variant.perks[1])
        {
            WeaponType = def.weapType,
            DuckedSprintCycleScale = def.fDuckedSprintCycleScale,
            SprintCycleScale = def.fSprintCycleScale,
            DtpCycleScale = def.fDtpCycleScale,
        };
    }

    /// <summary>variant->attachments[index]'s movement fields, preserving a NULL pointer for the caller's loop termination.</summary>
    public static T6MoveWeaponAttachment MoveAttachment(this IT6WeaponDefs defs, uint weaponData, uint index)
    {
        T6WeaponAttachment? attachment = defs.AttachmentOrNull(weaponData, index);
        if (attachment is null)
            return new T6MoveWeaponAttachment { IsNull = true };
        return new T6MoveWeaponAttachment(attachment.perks[0], attachment.perks[1], attachment.adsMoveSpeedScale)
            { UseAsMelee = attachment.bUseAsMelee };
    }

    /// <summary>bg_weaponAttachmentDefault's movement fields (BG_GetADSMoveSpeedScale's comparison value).</summary>
    public static T6MoveWeaponAttachment MoveDefaultAttachment(this IT6WeaponDefs defs) =>
        new(defs.DefaultAttachment.perks[0], defs.DefaultAttachment.perks[1], defs.DefaultAttachment.adsMoveSpeedScale);
}

/// <summary>
/// s_weaponTableAttachments (t6mp 0326c750, s_numWeaponTableAttachments 0326dd80): one entry per attachment of the
/// attachment table, in table order, with the attachment point and the bit mask of the attachments it is compatible
/// with.
/// </summary>
internal interface IT6AttachmentTable
{
    int Count { get; }
    bool IsValid(int index);
    /// <summary>The entry's eAttachment.</summary>
    int AttachmentIndex(int index);
    /// <summary>The entry's eAttachmentPoint.</summary>
    int AttachmentPoint(int index);
    /// <summary>The entry's compatibleAttachments (one bit per eAttachment).</summary>
    ulong Compatible(int index);
    /// <summary>s_attachmentNames[attachment] (null for ATTACHMENT_INVALID / out of range).</summary>
    string? AttachmentName(int attachment);
}
