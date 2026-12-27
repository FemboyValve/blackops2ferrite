using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;
using WD = T6.Content.Loader.L.WeaponDef;
using WV = T6.Content.Loader.L.WeaponVariantDef;
using WA = T6.Content.Loader.L.WeaponAttachment;

namespace T6.Content.LuiCod;

// ============================================================================
// The weapon table: the weapons the statstable lists (mp/statsTable.csv items of the weapon groups) registered up
// front, each with every attachment-combination variant, in the order the retail game does. The weapon indices
// (bg_weaponVariantDefs, the configstrings, the clients' view of the same table) follow from that order. Transcribed
// from the decrypted t6mp image: BG_LoadWeaponTable 005de810 (with BG_LoadWeaponTableBaseAndVariants inlined),
// BG_WeaponVariantPrecache_r 00956050, WeaponVariantPrecacheGunPerk 00955f30, PrecacheGunPerk_r 00955e10,
// BG_WeaponVariantPrecache 00955d60, BG_SetupAltWeaponIndex 00955ce0 and their table helpers (gun-perk entry count
// 00955be0 / entry 00955c20, compatible attachments 006aeb70, attachment name 004646c0); server addresses from the
// recovered bg_weapons.obj (008725a0, 00872440, 00872260, 00872120, 00871fa0, 00871e30, 00871da0) in the notes.
//
// The retail game passes the registering callback (the server's G_RegisterWeapon) down; here regWeap is that callback.
// ============================================================================

internal sealed partial class BgWeapons
{
    /// <summary>ATTACHMENT_POINT_GUNPERK / ATTACHMENT_POINT_COUNT.</summary>
    const int AttachmentPointGunPerk = 5, AttachmentPointCount = 6;

    /// <summary>ATTACHMENT_DW (the dual-wield attachment, which the variant walk never adds).</summary>
    const int AttachmentDw = 4;

    static BgUnlockables Unlockables => LuiCodEngine.Current.Unlockables;

    // The item groups BG_LoadWeaponTable walks, in the code's order tests: 5 0 1 2 6 7 4 8 9 0xa 0xf 3 (itemGroup_t
    // 0..0x13 are scanned in ascending order; the others, e.g. attachments and perks, are skipped).
    static bool IsWeaponTableGroup(int group) => group is 5 or 0 or 1 or 2 or 6 or 7 or 4 or 8 or 9 or 0xa or 0xf or 3;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005de810: BG_LoadWeaponTable(suffix, regWeap): nothing when G_ExitAfterConnectPaths (the caller passes it)
    // or when the table was loaded already (0326e988 != 0). 0326e988 = bg_numWeapons + 1. For each item group 0..0x13
    // that is a weapon group: its item list (005a6110) and, per slot, the item (0094b4a0) unless it is the default item
    // (defaultItems[0]) or -2: the base weapon through the item's reference string + suffix is registered
    // (BG_GetWeaponForName 004b4270 with regWeap) and its itemIndex (weapDef +0x3c) set; a base weapon without an
    // attachments array entry 0 gets all its variants (BG_WeaponVariantPrecache_r from the first attachment point), and
    // the variant count (variant +4) becomes the number of weapons registered since. A base weapon that cannot be
    // loaded is Com_Error ERR_DROP "Could not load base weapon '%s%s' defined in the weapon table" (an empty reference
    // string is skipped). 0326e98c = bg_numWeapons at the end. Returns true.
    // ---------------------------------------------------------------------------------------------------------------
    public bool BG_LoadWeaponTable(string suffix, Action<uint>? regWeap, bool exitAfterConnectPaths)
    {
        if (exitAfterConnectPaths || bg_numWeaponsLoadedFromTable_desc != 0)
            return true;
        var unlockables = Unlockables;
        bg_numWeaponsLoadedFromTable_desc = bg_numWeapons + 1;
        int defaultItem = unlockables.I16(BgUnlockables.defaultItemsOffset);
        for (int group = 0; group < BgUnlockables.ITEMGROUP_COUNT; ++group)
        {
            if (!IsWeaponTableGroup(group))
                continue;
            int itemsInGroup = unlockables.BG_UnlockablesBuildItemListForGroupForWeaponTable(group);
            for (int slot = 0; slot < itemsInGroup; ++slot)
            {
                int item = unlockables.BG_UnlockablesGetItemIndexInSlot(slot);
                if (item == defaultItem || item == -2)
                    continue;
                var reference = unlockables.BG_UnlockablesGetColStringForItemIndex(item, BgUnlockables.StatstableReference);
                if (reference is null)
                    throw new HksTrapException(0x005de8d9, $"BG_LoadWeaponTable: item {item} has no reference string (retail reads NULL)");
                if (reference.Length == 0 || reference[0] == 0)
                    continue;
                LoadWeaponTableBaseAndVariants(item, Cstr(reference), suffix, regWeap);
            }
        }
        bg_lastTableWeapon_desc = bg_numWeapons;
        return true;
    }

    static string Cstr(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return Encoding.Latin1.GetString(s, 0, n < 0 ? s.Length : n);
    }

    // The loop body of 005de810 from 005de8e2 (server 00872440 BG_LoadWeaponTableBaseAndVariants).
    void LoadWeaponTableBaseAndVariants(int item, string reference, string suffix, Action<uint>? regWeap)
    {
        int before = bg_numWeapons;
        string name = reference + suffix;
        uint baseWeapon = BG_GetWeaponForName(Encoding.Latin1.GetBytes(name), regWeap);
        if (baseWeapon == 0 || (baseWeapon & 0xff) == 0)
            throw new HksTrapException(0x005de921,
                $"Com_Error ERR_DROP: Could not load base weapon '{reference}{suffix}' defined in the weapon table");
        uint variant = bg_weaponVariantDefs[baseWeapon & 0xff];
        Z.W32(Z.U32(variant + WV.weapDef) + WD.itemIndex, (uint)item);
        // 004cbe90: *variant->attachments != 0.
        if (Z.U32(Z.U32(variant + WV.attachments)) == 0)
        {
            int numAttachments = 0;
            BG_WeaponVariantPrecache_r(item, baseWeapon, regWeap, reference, suffix, 1, 0, false, ref numAttachments, 0UL);
        }
        Z.W32(variant + WV.iVariantCount, (uint)(bg_numWeapons - before - 1));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00956050: BG_WeaponVariantPrecache_r(item, baseWeapon, regWeap, prefix, postfix, point, index,
    // alreadyRegistered, numAttachments, incompatible). At the gun-perk point (5) the gun-perk variants go first
    // (00955f30). The weapon named prefix + postfix is registered once per prefix (BG_WeaponVariantPrecache). With 2
    // attachments already, or at point 5 / 6, the result is true. Otherwise, recursing: the next attachment point's
    // variants of this prefix (index 0 only); then, unless index is the number of the item's attachments at this
    // point, the next attachment of this point (index + 1), and this attachment itself when it is neither NONE nor
    // DW nor incompatible: prefix_attachment at the next point with the attachment's incompatible set added (the
    // complement of its compatible mask), numAttachments + 1 around it. The return is the AND of the first recursion
    // and that of the attachment's.
    // ---------------------------------------------------------------------------------------------------------------
    bool BG_WeaponVariantPrecache_r(int item, uint baseWeapon, Action<uint>? regWeap, string prefix, string postfix,
        int point, int index, bool alreadyRegistered, ref int numAttachments, ulong incompatible)
    {
        if (point == AttachmentPointGunPerk)
            WeaponVariantPrecacheGunPerk(item, baseWeapon, regWeap, prefix, postfix, ref numAttachments, incompatible);
        if (!alreadyRegistered)
        {
            alreadyRegistered = true;
            BG_WeaponVariantPrecache(baseWeapon, regWeap, prefix, postfix);
        }
        if (numAttachments >= 2)
            return true;
        if (point == AttachmentPointCount || point == AttachmentPointGunPerk)
            return true;
        bool result = true;
        if (index == 0)
            result = BG_WeaponVariantPrecache_r(item, baseWeapon, regWeap, prefix, postfix, point + 1, 0, alreadyRegistered,
                ref numAttachments, incompatible);
        int count = Unlockables.BG_UnlockablesGetNumItemAttachmentsAtPoint(item, point);
        if (index == count)
            return result;
        BG_WeaponVariantPrecache_r(item, baseWeapon, regWeap, prefix, postfix, point, index + 1, alreadyRegistered,
            ref numAttachments, incompatible);
        int attachment = Unlockables.BG_UnlockablesGetItemAttachmentAtPointByIndex(item, point, index);
        if (attachment == 0 || attachment == AttachmentDw)
            return result;
        if ((AttachmentBit(attachment) & incompatible) != 0)
            return result;
        string name = prefix + "_" + AttachmentNameText(attachment);
        ++numAttachments;
        ulong compatible = CompatibleAttachmentsMask(attachment);
        bool nested = BG_WeaponVariantPrecache_r(item, baseWeapon, regWeap, name, postfix, point + 1, 0, false,
            ref numAttachments, ~compatible | incompatible);
        --numAttachments;
        return nested && result;
    }

    // 1UL << attachment as __allshl computes it (0 for a count of 64 or more).
    static ulong AttachmentBit(int attachment) => (uint)attachment < 64 ? 1UL << attachment : 0UL;

    // t6mp 004646c0: s_attachmentNames[attachment] (0104b860), NULL ("(null)" when printed) for 0x1e.
    static string AttachmentNameText(int attachment) => attachment == BgWeaponAttachments.ATTACHMENT_COUNT
        ? "(null)"
        : Cstr(BgWeaponAttachments.s_attachmentNames[attachment]);

    // t6mp 006aeb70: BG_GetAttachmentCompatibleAttachmentsBitMask(attachment): the valid table entry's
    // compatibleAttachments (attachment in 0..s_numWeaponTableAttachments and below 0x1e), else 0.
    static ulong CompatibleAttachmentsMask(int attachment)
    {
        var table = Attachments;
        if (attachment < 0 || attachment >= table.s_numWeaponTableAttachments || !table.s_weaponTableAttachments[attachment].isValid ||
            attachment >= BgWeaponAttachments.ATTACHMENT_COUNT)
            return 0;
        return table.s_weaponTableAttachments[attachment].compatibleAttachments;
    }

    // t6mp 00955be0: the number of valid gun-perk (attachment point 5) entries of the weapon table attachments.
    static int GunPerkTableCount()
    {
        var table = Attachments;
        int count = 0;
        for (int i = 0; i < table.s_numWeaponTableAttachments; ++i)
            if (table.s_weaponTableAttachments[i].isValid && table.s_weaponTableAttachments[i].attachmentPointIndex == AttachmentPointGunPerk)
                ++count;
        return count;
    }

    // t6mp 00955c20: the attachment of the index-th valid gun-perk table entry, else 0x1e.
    static int GunPerkTableAttachment(int index)
    {
        var table = Attachments;
        int seen = 0;
        for (int i = 0; i < table.s_numWeaponTableAttachments; ++i)
        {
            var e = table.s_weaponTableAttachments[i];
            if (e.isValid && e.attachmentPointIndex == AttachmentPointGunPerk)
            {
                if (seen == index)
                    return e.attachmentIndex;
                ++seen;
            }
        }
        return BgWeaponAttachments.ATTACHMENT_COUNT;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955f30: WeaponVariantPrecacheGunPerk(item, baseWeapon, regWeap, prefix, postfix, numAttachments,
    // incompatible): with gun-perk attachments on the item (669c80 at point 5 &gt; 0), for each gun-perk table entry
    // (in table order) that the item offers at point 5 and that is not incompatible: prefix_name, and
    // PrecacheGunPerk_r from that entry with the incompatible set widened by the complement of its compatible mask.
    // (numAttachments is not incremented here, unlike in PrecacheGunPerk_r.)
    // ---------------------------------------------------------------------------------------------------------------
    void WeaponVariantPrecacheGunPerk(int item, uint baseWeapon, Action<uint>? regWeap, string prefix, string postfix,
        ref int numAttachments, ulong incompatible)
    {
        if (Unlockables.BG_UnlockablesGetNumItemAttachmentsAtPoint(item, AttachmentPointGunPerk) <= 0)
            return;
        int count = GunPerkTableCount();
        for (int i = 0; i < count; ++i)
        {
            int attachment = GunPerkTableAttachment(i);
            if (ItemOffersGunPerk(item, attachment) && (AttachmentBit(attachment) & incompatible) == 0)
            {
                string name = prefix + "_" + AttachmentNameText(attachment);
                PrecacheGunPerk_r(i, item, baseWeapon, regWeap, name, postfix, ref numAttachments,
                    ~CompatibleAttachmentsMask(attachment) | incompatible);
            }
        }
    }

    static bool ItemOffersGunPerk(int item, int attachment)
    {
        var unlockables = Unlockables;
        int n = unlockables.BG_UnlockablesGetNumItemAttachmentsAtPoint(item, AttachmentPointGunPerk);
        for (int j = 0; j < n; ++j)
            if (unlockables.BG_UnlockablesGetItemAttachmentAtPointByIndex(item, AttachmentPointGunPerk, j) == attachment)
                return true;
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955e10: PrecacheGunPerk_r(index, item, baseWeapon, regWeap, prefix, postfix, numAttachments,
    // incompatible): with fewer than 2 attachments, for each gun-perk table entry after index that the item offers
    // and that is not incompatible: numAttachments + 1, prefix_name, the recursion from that entry with the widened
    // incompatible set, numAttachments - 1; then the weapon prefix + postfix is registered (BG_WeaponVariantPrecache).
    // ---------------------------------------------------------------------------------------------------------------
    void PrecacheGunPerk_r(int index, int item, uint baseWeapon, Action<uint>? regWeap, string prefix, string postfix,
        ref int numAttachments, ulong incompatible)
    {
        if (numAttachments >= 2)
            return;
        int count = GunPerkTableCount();
        for (int i = index + 1; i < count; ++i)
        {
            int attachment = GunPerkTableAttachment(i);
            if (ItemOffersGunPerk(item, attachment) && (AttachmentBit(attachment) & incompatible) == 0)
            {
                ++numAttachments;
                string name = prefix + "_" + AttachmentNameText(attachment);
                PrecacheGunPerk_r(i, item, baseWeapon, regWeap, name, postfix, ref numAttachments,
                    ~CompatibleAttachmentsMask(attachment) | incompatible);
                --numAttachments;
            }
        }
        BG_WeaponVariantPrecache(baseWeapon, regWeap, prefix, postfix);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955d60: BG_WeaponVariantPrecache(baseWeapon, regWeap, prefix, postfix): the weapon asset prefix + postfix
    // (DB entry under 5c9d00 for ASSET_TYPE_WEAPON: present) is registered (BG_GetWeaponForName with regWeap); its
    // variant's count (+4) becomes -(baseWeapon &amp; 0xff), its alt weapon chain is walked (BG_SetupAltWeaponIndex)
    // and a dual wield partner it names gets the same variant count. Nothing happens for a missing asset or a weapon
    // that does not register.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_WeaponVariantPrecache(uint baseWeapon, Action<uint>? regWeap, string prefix, string postfix)
    {
        string name = prefix + postfix;
        if (Db.Find(XAssetType.Weapon, name) is null)
            return;
        uint weapon = BG_GetWeaponForName(Encoding.Latin1.GetBytes(name), regWeap);
        if (weapon == 0 || (weapon & 0xff) == 0)
            return;
        uint variant = bg_weaponVariantDefs[weapon & 0xff];
        if (variant == 0)
            return;
        uint def = Z.U32(variant + WV.weapDef);
        if (def == 0)
            return;
        Z.W32(variant + WV.iVariantCount, (uint)-(int)(baseWeapon & 0xff));
        BG_SetupAltWeaponIndex(baseWeapon, variant, regWeap);
        uint dual = Z.U32(def + WD.szDualWieldWeaponName);
        if (dual == 0 || ZStrEmpty(dual, 0x00955dcc))
            return;
        uint partner = BG_GetWeaponForName(ZStr(dual, 0x00955dd3), regWeap);
        if (partner == 0 || (partner & 0xff) == 0)
            return;
        uint partnerVariant = bg_weaponVariantDefs[partner & 0xff];
        if (partnerVariant == 0)
            return;
        Z.W32(partnerVariant + WV.iVariantCount, (uint)-(int)(baseWeapon & 0xff));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955ce0: BG_SetupAltWeaponIndex(baseWeapon, variant, regWeap): walks the alt weapon chain from the variant:
    // a non-empty szAltWeaponName is registered (BG_GetWeaponForName); that weapon's variant takes variantCount =
    // -(baseWeapon &amp; 0xff); when it is an ALTMODE weapon (inventoryType 3) or the base weapon itself the walk ends:
    // returns at once if the alt weapon is ADS-only, else its altWeaponIndex (+0x1d0) is cleared; otherwise the walk
    // continues from that variant.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupAltWeaponIndex(uint baseWeapon, uint variant, Action<uint>? regWeap)
    {
        while (variant != 0)
        {
            uint altName = Z.U32(variant + WV.szAltWeaponName);
            if (ZStrEmpty(altName, 0x00955ce8))
                return;
            uint alt = BG_GetWeaponForName(ZStr(altName, 0x00955cee), regWeap);
            if (alt == 0 || (alt & 0xff) == 0)
                return;
            variant = bg_weaponVariantDefs[alt & 0xff];
            if (variant == 0)
                return;
            uint def = Z.U32(variant + WV.weapDef);
            if (def == 0)
                continue;
            Z.W32(variant + WV.iVariantCount, (uint)-(int)(baseWeapon & 0xff));
            if (Z.I32(def + WD.inventoryType) == 3 || alt == baseWeapon)
            {
                if (BG_IsAltWeaponAdsOnly_desc(alt))
                    return;
                Z.W32(variant + WV.altWeaponIndex, 0);
                return;
            }
        }
    }

    // t6mp 006093c0 (server 00877350 BG_IsAltWeaponAdsOnly): no weapon -> false; weapDef->bAltWeaponAdsOnly (+0x65c);
    // else any of the weapon's attachments (up to three, NULL entries skipped) with bAltWeaponAdsOnly (+0x20).
    bool BG_IsAltWeaponAdsOnly_desc(uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        if (Z.U8(BG_GetWeaponDef(weapon) + WD.bAltWeaponAdsOnly) != 0)
            return true;
        foreach (uint attachment in BG_GetWeaponAttachments_desc(weapon))
            if (attachment != 0 && Z.U8(attachment + WA.bAltWeaponAdsOnly) != 0)
                return true;
        return false;
    }
}
