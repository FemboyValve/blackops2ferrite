using System.Text;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>
/// Attachment compatibility and the weapon's name, over <see cref="IT6WeaponDefs"/> (retail dedicated server
/// addresses; recovered bg_weapons_attachment.obj / bg_weapons_util.obj / bg_weapons.obj).
/// </summary>
internal static class T6BgWeaponsAttach
{
    const int AttachmentNone = 0, AttachmentInvalid = 30, AttachmentPointCount = 6;

    /// <summary>BG_IsAttachmentCompatible (0x00870540): bit <paramref name="attachment"/> of the 64-bit mask (0 for 64 and up, as __allshl).</summary>
    public static bool IsAttachmentCompatible(ulong mask, int attachment) =>
        (((uint)attachment < 64 ? 1UL << attachment : 0UL) & mask) != 0;

    /// <summary>
    /// BG_AreAttachmentsCompatible (0x00870570): INVALID is incompatible; NONE with anything is compatible; else the
    /// last table entry of each attachment must list the other in its compatible mask (both directions).
    /// </summary>
    public static bool AreAttachmentsCompatible(IT6WeaponDefs defs, int a, int b)
    {
        if (a == AttachmentInvalid || b == AttachmentInvalid)
            return false;
        if (a == AttachmentNone || b == AttachmentNone)
            return true;
        var table = defs.AttachmentTable;
        int ia = -1, ib = -1;
        for (int i = 0; i < table.Count; ++i)
        {
            if (table.AttachmentIndex(i) == a)
                ia = i;
            if (table.AttachmentIndex(i) == b)
                ib = i;
        }
        return ia != -1 && ib != -1 && IsAttachmentCompatible(table.Compatible(ia), b) && IsAttachmentCompatible(table.Compatible(ib), a);
    }

    /// <summary>BG_GetAttachmentPointIndexFromAttachment (0x00870500): the point of the first valid entry of the attachment, else 6.</summary>
    public static int AttachmentPointOf(IT6WeaponDefs defs, int attachment)
    {
        var table = defs.AttachmentTable;
        for (int i = 0; i < table.Count; ++i)
            if (table.IsValid(i) && table.AttachmentIndex(i) == attachment)
                return table.AttachmentPoint(i);
        return AttachmentPointCount;
    }

    /// <summary>
    /// BG_EnsureUniqueAttachments (0x00875e30), with tu5_check_unique_attachments_enabled: drops attachment 3 when it
    /// equals attachment 1 or 2, attachment 2 when it equals 1, and attachments that are incompatible with each other
    /// (a 3-attachment weapon loses the third, the first two incompatible lose the second). The weapon bits are
    /// edited as the code does, not re-sorted.
    /// </summary>
    public static uint EnsureUniqueAttachments(IT6WeaponDefs defs, T6WeaponDvars dvars, uint weapon)
    {
        if (!dvars.Tu5CheckUniqueAttachmentsEnabled || (weapon & 0x3f00) == 0)
            return weapon;
        var variant = defs.Variant(weapon);
        if ((((weapon >> 6) ^ weapon) & 0xfc000) == 0)
            weapon &= 0xfc0fffff;
        if ((((weapon >> 12) ^ weapon) & 0x3f00) == 0)
            weapon &= 0xfc0fffff;
        if ((((weapon >> 6) ^ weapon) & 0x3f00) == 0)
            weapon = ((weapon >> 6) & 0xfc000) | (weapon & 0xfc003fff);
        uint f1 = (weapon >> 8) & 0x3f;
        if (f1 == 0)
            return weapon;
        uint f2 = (weapon >> 14) & 0x3f;
        if (f2 == 0)
            return weapon;
        uint f3 = (weapon >> 20) & 0x3f;
        if (f3 != 0 && (!AreAttachmentsCompatible(defs, TypeOf(defs, weapon, f2), TypeOf(defs, weapon, f3)) ||
                        !AreAttachmentsCompatible(defs, TypeOf(defs, weapon, f1), TypeOf(defs, weapon, f3))))
            weapon &= 0xfc0fffff;
        if (!AreAttachmentsCompatible(defs, TypeOf(defs, weapon, (weapon >> 8) & 0x3f), TypeOf(defs, weapon, (weapon >> 14) & 0x3f)))
            weapon = ((weapon >> 6) & 0xfc000) | (weapon & 0xfc003fff);
        _ = variant;
        return weapon;
    }

    static int TypeOf(IT6WeaponDefs defs, uint weapon, uint field) =>
        (defs.AttachmentOrNull(weapon, field) ?? throw new T6WeaponTrap(0x00875e30, $"weapon {weapon & 0xff} attachment field {field} is NULL (retail reads NULL->attachmentType)")).attachmentType;

    /// <summary>
    /// BG_GetWeaponName (0x0086efd0): the variant's internal name, then (only for a variant whose attachments[0] is
    /// not NULL) '+' and the attachment type name of each of the three fields that is set and valid, in field order;
    /// at most 0x3ff characters.
    /// </summary>
    public static string GetWeaponName(IT6WeaponDefs defs, uint weapon)
    {
        var variant = defs.Variant(weapon);
        var sb = new StringBuilder(variant.szInternalName ?? "");
        if (sb.Length > 0x3ff)
            sb.Length = 0x3ff;
        if (defs.AttachmentOrNull(weapon, 0) is null)
            return sb.ToString();
        for (int slot = 0; slot < 3; ++slot)
        {
            uint field = T6Bg.Attachment(weapon, slot);
            if (field == 0)
                continue;
            var attachment = defs.AttachmentOrNull(weapon, field)
                ?? throw new T6WeaponTrap(0x0086efd0, $"weapon {weapon & 0xff} attachment field {field} is NULL (retail reads NULL->attachmentType)");
            string? name = defs.AttachmentTable.AttachmentName(attachment.attachmentType);
            if (name is not null && sb.Length < 0x3ff)
            {
                sb.Append('+');
                for (int i = 0; i < name.Length && sb.Length < 0x3ff; ++i)
                    sb.Append(name[i]);
            }
        }
        return sb.ToString();
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Attachment unique flags, combined-attachment overrides, hide tags and laser detection (bg_weapons_util.obj).
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>BG_IsBaseWeaponAttachmentDisabled (0x00878580): true when any leading listed unique disables the base weapon attachment.</summary>
    public static bool IsBaseWeaponAttachmentDisabled(T6WeaponAttachmentUnique?[] uniques)
    {
        foreach (var unique in uniques)
        {
            if (unique is null) return false;
            if (unique.disableBaseWeaponAttachment) return true;
        }
        return false;
    }

    /// <summary>BG_IsBaseWeaponClipAttachmentDisabled (0x008785c0): true when any leading listed unique disables the base weapon clip attachment.</summary>
    public static bool IsBaseWeaponClipAttachmentDisabled(T6WeaponAttachmentUnique?[] uniques)
    {
        foreach (var unique in uniques)
        {
            if (unique is null) return false;
            if (unique.disableBaseWeaponClip) return true;
        }
        return false;
    }

    /// <summary>
    /// BG_IsOverridingBaseWeaponAttachmentOffsets (0x00878650): returns the first leading listed unique's
    /// attachmentType when overrideBaseWeaponAttachmentOffsets is set, else 0 (ATTACHMENT_NONE).
    /// </summary>
    public static int OverridingBaseWeaponAttachmentOffsets(T6WeaponAttachmentUnique?[] uniques)
    {
        foreach (var unique in uniques)
        {
            if (unique is null) return 0;
            if (unique.overrideBaseWeaponAttachmentOffsets) return unique.attachmentType;
        }
        return 0;
    }

    /// <summary>
    /// BG_GetAttachmentOverrideChildIndex (0x00875ae0): walks childLink / siblingLink of attachmentUniques[attachmentIndex]
    /// (on <paramref name="attachmentWeapon"/>) and returns the first child whose combinedAttachmentTypeMask intersects
    /// the weapon's other attachments (from <paramref name="weapon"/>), else <paramref name="attachmentIndex"/>.
    /// </summary>
    public static int GetAttachmentOverrideChildIndex(IT6WeaponDefs defs, uint weapon, uint attachmentWeapon, int attachmentIndex)
    {
        if (attachmentIndex == 0) return 0;
        var original = defs.AttachmentUniqueOrNull(attachmentWeapon, attachmentIndex);
        if (original is null || original.childLink == 0) return attachmentIndex;
        uint mask = ((1u << (int)(T6Bg.Attachment(weapon, 0) & 31)) |
                     (1u << (int)(T6Bg.Attachment(weapon, 1) & 31)) |
                     (1u << (int)(T6Bg.Attachment(weapon, 2) & 31)))
            & ~(1u << (attachmentIndex & 31)) & 0xfffffffeu;
        int child = original.childLink;
        var visited = new HashSet<int>();
        while (child != 0 && visited.Add(child))
        {
            var candidate = defs.AttachmentUniqueOrNull(attachmentWeapon, child);
            if (candidate is null) break;
            if (((uint)candidate.combinedAttachmentTypeMask & mask) != 0) return child;
            child = candidate.siblingLink;
        }
        return attachmentIndex;
    }

    /// <inheritdoc cref="GetAttachmentOverrideChildIndex(IT6WeaponDefs, uint, uint, int)"/>
    public static int GetAttachmentOverrideChildIndex(IT6WeaponDefs defs, uint weapon, int attachmentIndex) =>
        GetAttachmentOverrideChildIndex(defs, weapon, weapon, attachmentIndex);

    /// <summary>
    /// BG_IsLaserSight (0x008778c0): true when the weapon def has laserSight or (unless bIgnoreAttachments) any leading
    /// attachment has laserSight.
    /// </summary>
    public static bool IsLaserSight(IT6WeaponDefs defs, uint weapon)
    {
        if ((weapon & 0xff) == 0) return false;
        var variant = defs.Variant(weapon);
        if (variant.WeapDef!.laserSight) return true;
        if (variant.bIgnoreAttachments) return false;
        foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
        {
            if (attachment is null) break;
            if (attachment.laserSight) return true;
        }
        return false;
    }

    /// <summary>
    /// BG_GetHideTags (0x008766a0 / t6zm 004d85f0): the merged zone scriptString hide tags for <paramref name="weapon"/>.
    /// </summary>
    public static ushort[] GetHideTags(T6ZoneWeaponDefs defs, uint weapon)
    {
        if ((weapon & 0xff) == 0) return [];
        uint variantAddress = defs.Registry.bg_weaponVariantDefs[weapon & 0xff];
        if (variantAddress == 0) return [];
        var z = defs.Memory;
        ushort[] ReadTags(uint address)
        {
            if (address == 0) return [];
            var tags = new List<ushort>(32);
            for (uint i = 0; i < 32; ++i)
            {
                ushort tag = z.U16(address + i * 2);
                if (tag == 0) break;
                tags.Add(tag);
            }
            return tags.ToArray();
        }
        ushort[] baseTags = ReadTags(z.U32(variantAddress + 36));
        uint attachmentsPtr = z.U32(variantAddress + 24);
        uint uniquesPtr = z.U32(variantAddress + 28);
        if (attachmentsPtr == 0 || uniquesPtr == 0 || z.U32(attachmentsPtr) == 0 || z.U32(uniquesPtr) == 0)
            return baseTags;
        uint[] selected = SelectWeaponHideUniques(weapon, z.U32(uniquesPtr), i => z.U32(uniquesPtr + (uint)i * 4));
        var selectedTags = new List<ushort[]>(3);
        foreach (uint unique in selected)
        {
            if (unique == 0) break;
            selectedTags.Add(ReadTags(z.U32(unique + 36)));
        }
        return MergeWeaponHideTags(baseTags, selectedTags.ToArray());
    }

    /// <summary>BG_GetHideTags resolved to lowercase bone/tag strings via the zone's script-string table.</summary>
    public static string[] GetHideTagNames(T6ZoneWeaponDefs defs, XAssetDatabase database, uint weapon)
    {
        ushort[] tags = GetHideTags(defs, weapon);
        if (tags.Length == 0) return [];
        var names = new List<string>(tags.Length);
        foreach (ushort tag in tags)
        {
            string name = database.ScriptString(tag);
            if (!string.IsNullOrEmpty(name)) names.Add(name);
        }
        return names.ToArray();
    }

    // Unchanged retail selection 0045ca90: leading holes inherit unique zero;
    // the third field retains NULL. Consumers stop at the first NULL.
    internal static uint[] SelectWeaponHideUniques(uint weapon, uint first, Func<int, uint> read)
    {
        uint[] selected = new uint[3];
        int third = (int)((weapon >> 20) & 63);
        if (third != 0) { selected[0] = selected[1] = first; selected[2] = read(third); }
        int second = (int)((weapon >> 14) & 63);
        if (second != 0) { selected[0] = first; selected[1] = read(second); if (selected[1] == 0) selected[1] = first; }
        int primary = (int)((weapon >> 8) & 63);
        if (primary != 0) { selected[0] = read(primary); if (selected[0] == 0) selected[0] = first; }
        return selected;
    }

    // Authenticated BG_GetHideTags 004d85f0: retain a base tag only when all
    // selected uniques contain it; append unique-only tags in discovery order.
    internal static ushort[] MergeWeaponHideTags(ushort[] baseTags, ushort[][] selected)
    {
        var candidates = new List<(ushort Tag, bool Base, int Mask)>();
        foreach (ushort tag in baseTags) candidates.Add((tag, true, 0));
        for (int i = 0; i < selected.Length; ++i)
            foreach (ushort tag in selected[i])
            {
                int index = candidates.FindIndex(c => c.Tag == tag);
                if (index < 0)
                {
                    if (candidates.Count == 64)
                        throw new InvalidDataException("BG_GetHideTags candidates exceed the retail 64-tag scratch buffer.");
                    candidates.Add((tag, false, 1 << i));
                }
                else { var c = candidates[index]; candidates[index] = (c.Tag, c.Base, c.Mask | (1 << i)); }
            }
        int required = (1 << selected.Length) - 1;
        ushort[] result = candidates.Where(c => !c.Base || c.Mask == required).Select(c => c.Tag).ToArray();
        if (result.Length > 32)
            throw new InvalidDataException("BG_GetHideTags output exceeds the retail 32-tag caller buffer.");
        return result;
    }
}
