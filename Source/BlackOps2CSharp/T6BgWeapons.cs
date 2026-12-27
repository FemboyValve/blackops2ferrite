using System.Numerics;

namespace T6.Game;

/// <summary>
/// The shared bg_weapons / bg_weapons_util / bg_weapons_ammo accessors over bg_weaponVariantDefs, transcribed from the
/// retail dedicated server (CoDMPServer_s_PC.exe; recovered bg_weapons_util.obj / bg_weapons_ammo.obj / bg_weapons.obj
/// in E:\GitHub\BlackOps2\Game\Shared\src\BG). Every function carries its server address; the recovered source was
/// compared against the disassembly where the comment says so. Floating point is single precision with the retail
/// truncating conversions ((int) of a float product = cvttss2si).
/// </summary>
internal static class T6BgWeapons
{
    // ----------------------------------------------------------------------------------------------------------------
    // The attachment lists the util functions build on the stack (a leading run of non-NULL entries is what they walk).
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// BG_GetWeaponAttachments (0x00875640): attachment[i] = field i of weapon bits 8 / 14 / 20 (6-bit) is 0 ? NULL :
    /// variant->attachments[field] (the entry may itself be NULL).
    /// </summary>
    public static T6WeaponAttachment?[] Attachments(IT6WeaponDefs defs, uint weapon)
    {
        var list = new T6WeaponAttachment?[3];
        for (int slot = 0; slot < 3; ++slot)
        {
            uint field = T6Bg.Attachment(weapon, slot);
            list[slot] = field == 0 ? null : defs.AttachmentOrNull(weapon, field);
        }
        return list;
    }

    /// <summary>
    /// BG_GetWeaponAttachmentUniques (0x008756a0). Slot 3's unique is attachmentUniques[field3] (0 -> NULL) and then
    /// both lower entries default to attachmentUniques[0]; slot 2 sets [1] to its unique or, when that is NULL,
    /// attachmentUniques[0] (and [0] = attachmentUniques[0]); slot 1 sets [0] likewise. Read from the disassembly.
    /// </summary>
    public static T6WeaponAttachmentUnique?[] AttachmentUniques(IT6WeaponDefs defs, uint weapon)
    {
        var list = new T6WeaponAttachmentUnique?[3];
        uint f3 = T6Bg.Attachment(weapon, 2);
        if (f3 != 0)
        {
            var u0 = defs.AttachmentUniqueOrNull(weapon, 0);
            list[2] = defs.AttachmentUniqueOrNull(weapon, (int)f3);
            list[0] = u0;
            list[1] = u0;
        }
        uint f2 = T6Bg.Attachment(weapon, 1);
        if (f2 != 0)
        {
            var u0 = defs.AttachmentUniqueOrNull(weapon, 0);
            list[1] = defs.AttachmentUniqueOrNull(weapon, (int)f2) ?? u0;
            list[0] = u0;
        }
        uint f1 = T6Bg.Attachment(weapon, 0);
        if (f1 != 0)
            list[0] = defs.AttachmentUniqueOrNull(weapon, (int)f1) ?? defs.AttachmentUniqueOrNull(weapon, 0);
        return list;
    }

    static T6WeaponAttachmentUnique Unique0(IT6WeaponDefs defs, uint weapon, uint reader) =>
        defs.AttachmentUniqueOrNull(weapon, 0) ?? throw new T6WeaponTrap(reader, $"weapon {weapon & 0xff}: attachmentUniques[0] is NULL (retail reads NULL->field)");

    /// <summary>BG_IsSilenced (bg_weapons_util.cpp:3030): variant bSilenced, else any leading attachment's bSilenced (+0x2c) unless bIgnoreAttachments.</summary>
    public static bool IsSilenced(IT6WeaponDefs defs, uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        var v = defs.Variant(weapon);
        if (v.bSilenced)
            return true;
        if (!v.bIgnoreAttachments)
        {
            var attachments = Attachments(defs, weapon);
            for (int i = 0; i < 3; ++i)
            {
                if (attachments[i] is null)
                    return false;
                if (attachments[i]!.bSilenced)
                    return true;
            }
        }
        return false;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Timing accessors: base value x the product of the leading attachments' scales, truncated.
    // ----------------------------------------------------------------------------------------------------------------

    static float ScaleProduct(T6WeaponAttachment?[] list, Func<T6WeaponAttachment, float> scale)
    {
        float product = 1.0f;
        for (int i = 0; i < 3; ++i)
        {
            if (list[i] is null)
                break;
            product = product * scale(list[i]!);
        }
        return product;
    }

    /// <summary>BG_GetFireTime (0x00876d80).</summary>
    public static int GetFireTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        float scale = ScaleProduct(Attachments(defs, weapon), a => a.fFireTimeScale);
        return (int)((float)v.WeapDef!.iFireTime * scale);
    }

    /// <summary>BG_GetReloadTime (0x00876e30).</summary>
    public static int GetReloadTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        return (int)((float)v.iReloadTime * ScaleProduct(Attachments(defs, weapon), a => a.fReloadTimeScale));
    }

    /// <summary>BG_GetReloadEmptyTime (0x00876ee0).</summary>
    public static int GetReloadEmptyTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        return (int)((float)v.iReloadEmptyTime * ScaleProduct(Attachments(defs, weapon), a => a.fReloadEmptyTimeScale));
    }

    /// <summary>BG_GetReloadAddTime (0x00876f90): weapDef->iReloadAddTime.</summary>
    public static int GetReloadAddTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        return (int)((float)v.WeapDef!.iReloadAddTime * ScaleProduct(Attachments(defs, weapon), a => a.fReloadAddTimeScale));
    }

    /// <summary>BG_GetReloadQuickTime (0x00877040).</summary>
    public static int GetReloadQuickTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        return (int)((float)v.iReloadQuickTime * ScaleProduct(Attachments(defs, weapon), a => a.fReloadQuickTimeScale));
    }

    /// <summary>BG_GetReloadQuickEmptyTime (0x008770f0).</summary>
    public static int GetReloadQuickEmptyTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        return (int)((float)v.iReloadQuickEmptyTime * ScaleProduct(Attachments(defs, weapon), a => a.fReloadQuickEmptyTimeScale));
    }

    /// <summary>BG_GetReloadQuickAddTime (0x008771a0): weapDef->iReloadQuickAddTime.</summary>
    public static int GetReloadQuickAddTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        return (int)((float)v.WeapDef!.iReloadQuickAddTime * ScaleProduct(Attachments(defs, weapon), a => a.fReloadQuickAddTimeScale));
    }

    /// <summary>BG_GetADSTransTimeScales (0x00877590): the products of the leading attachments' fAdsTransIn/OutTimeScale.</summary>
    public static (float In, float Out) GetADSTransTimeScales(IT6WeaponDefs defs, uint weapon)
    {
        defs.Variant(weapon);
        var list = Attachments(defs, weapon);
        float tin = 1.0f, tout = 1.0f;
        for (int i = 0; i < 3; ++i)
        {
            if (list[i] is null)
                break;
            tin = list[i]!.fAdsTransInTimeScale * tin;
            tout = list[i]!.fAdsTransOutTimeScale * tout;
        }
        return (tin, tout);
    }

    /// <summary>BG_GetDamageRangeScale (0x00877bd0): the product of the leading attachments' fDamageRangeScale (no weapDef factor).</summary>
    public static float GetDamageRangeScale(IT6WeaponDefs defs, uint weapon)
    {
        defs.Variant(weapon);
        return ScaleProduct(Attachments(defs, weapon), a => a.fDamageRangeScale);
    }

    /// <summary>BG_GetFireType (0x00877720): a leading ATTACHMENT_STACKFIRE attachment's fireType, else weapDef->fireType.</summary>
    public static int GetFireType(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        var list = Attachments(defs, weapon);
        for (int i = 0; i < 3; ++i)
        {
            if (list[i] is null)
                break;
            if (list[i]!.attachmentType == T6AttachmentType.ATTACHMENT_STACKFIRE)
                return list[i]!.fireType;
        }
        return v.WeapDef!.fireType;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Unique-attachment overrides: the first leading unique whose field differs from attachmentUniques[0]'s wins.
    // ----------------------------------------------------------------------------------------------------------------

    static int UniqueOverride(IT6WeaponDefs defs, uint weapon, uint reader, Func<T6WeaponAttachmentUnique, int> field, int baseValue)
    {
        var list = AttachmentUniques(defs, weapon);
        for (int i = 0; i < 3; ++i)
        {
            if (list[i] is null)
                break;
            // (*variant->attachmentUniques)->field is read inside the loop: only for a weapon with a unique.
            if (field(list[i]!) != field(Unique0(defs, weapon, reader)))
                return field(list[i]!);
        }
        return baseValue;
    }

    /// <summary>BG_GetFirstRaiseTime (0x00877d40).</summary>
    public static int GetFirstRaiseTime(IT6WeaponDefs defs, uint weapon) =>
        UniqueOverride(defs, weapon, 0x00877d40, u => u.iFirstRaiseTime, defs.Def(weapon).iFirstRaiseTime);

    /// <summary>BG_GetAltDropTime (0x00877e20): only for a weapon that is not an ALTMODE one.</summary>
    public static int GetAltDropTime(IT6WeaponDefs defs, uint weapon)
    {
        var def = defs.Def(weapon);
        if (def.inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            var list = AttachmentUniques(defs, weapon);
            for (int i = 0; i < 3; ++i)
            {
                if (list[i] is null)
                    break;
                if (list[i]!.iAltDropTime != Unique0(defs, weapon, 0x00877e20).iAltDropTime)
                    return list[i]!.iAltDropTime;
            }
        }
        return def.iAltDropTime;
    }

    /// <summary>BG_GetAltRaiseTime (0x00877db0): the variant's iAltRaiseTime (+0x1f8) unless a unique overrides it.</summary>
    public static int GetAltRaiseTime(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        if (v.WeapDef!.inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            var list = AttachmentUniques(defs, weapon);
            for (int i = 0; i < 3; ++i)
            {
                if (list[i] is null)
                    break;
                if (list[i]!.iAltRaiseTime != Unique0(defs, weapon, 0x00877db0).iAltRaiseTime)
                    return list[i]!.iAltRaiseTime;
            }
        }
        return v.iAltRaiseTime;
    }

    /// <summary>BG_GetReloadAmmoAdd (0x00877e90).</summary>
    public static int GetReloadAmmoAdd(IT6WeaponDefs defs, uint weapon) =>
        UniqueOverride(defs, weapon, 0x00877e90, u => u.iReloadAmmoAdd, defs.Def(weapon).iReloadAmmoAdd);

    /// <summary>BG_GetReloadStartAdd (0x00877f00).</summary>
    public static int GetReloadStartAdd(IT6WeaponDefs defs, uint weapon) =>
        UniqueOverride(defs, weapon, 0x00877f00, u => u.iReloadStartAdd, defs.Def(weapon).iReloadStartAdd);

    /// <summary>BG_GetOverlayReticle (0x008783e0): the first leading unique whose overlayReticle differs from attachmentUniques[0]'s, else weapDef->overlayReticle.</summary>
    public static int GetOverlayReticle(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        var list = AttachmentUniques(defs, weapon);
        var u0 = defs.AttachmentUniqueOrNull(weapon, 0);
        if (u0 != null)
        {
            for (int i = 0; i < 3; ++i)
            {
                if (list[i] is null)
                    break;
                if (u0.overlayReticle != list[i]!.overlayReticle)
                    return list[i]!.overlayReticle;
            }
        }
        return v.WeapDef!.overlayReticle;
    }

    /// <summary>BG_GetAltWeapon (0x00877250): weapon with its index replaced by the alt weapon index.</summary>
    public static uint GetAltWeapon(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        if (v.WeapDef!.inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            var list = AttachmentUniques(defs, weapon);
            if (defs.AttachmentUniqueOrNull(weapon, 0) != null)
            {
                for (int i = 0; i < 3; ++i)
                {
                    if (list[i] is null)
                        break;
                    if (list[i]!.altWeaponIndex != 0)
                        return ((list[i]!.altWeaponIndex ^ weapon) & 0xff) ^ weapon;
                }
            }
        }
        return ((v.altWeaponIndex ^ weapon) & 0xff) ^ weapon;
    }

    /// <summary>BG_GetDualWieldWeapon (0x008772d0).</summary>
    public static uint GetDualWieldWeapon(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        var def = v.WeapDef!;
        if (def.inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
        {
            var list = AttachmentUniques(defs, weapon);
            if (defs.AttachmentUniqueOrNull(weapon, 0) != null)
            {
                for (int i = 0; i < 3; ++i)
                {
                    if (list[i] is null)
                        break;
                    if (list[i]!.dualWieldWeaponIndex != 0)
                        return (((uint)list[i]!.dualWieldWeaponIndex ^ weapon) & 0xff) ^ weapon;
                }
            }
        }
        return (((uint)def.dualWieldWeaponIndex ^ weapon) & 0xff) ^ weapon;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Boolean queries.
    // ----------------------------------------------------------------------------------------------------------------

    static bool IsNone(uint weapon) => weapon == 0 || (weapon & 0xff) == 0;

    /// <summary>BG_IsDualWield (0x00875fb0).</summary>
    public static bool IsDualWield(IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        if (defs.Def(weapon).bDualWield)
            return true;
        foreach (var a in Attachments(defs, weapon))
        {
            if (a is null)
                return false;
            if (a.bDualWield)
                return true;
        }
        return false;
    }

    /// <summary>BG_IsDualMag (0x00876070).</summary>
    public static bool IsDualMag(IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        var v = defs.Variant(weapon);
        if (v.bDualMag)
            return true;
        if (!v.bIgnoreAttachments)
        {
            foreach (var a in Attachments(defs, weapon))
            {
                if (a is null)
                    return false;
                if (a.bDualMag)
                    return true;
            }
        }
        return false;
    }

    /// <summary>BG_IsSharedAmmo (0x008761c0).</summary>
    public static bool IsSharedAmmo(IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        if (defs.Def(weapon).sharedAmmo)
            return true;
        if (!defs.Variant(weapon).bIgnoreAttachments)
        {
            foreach (var a in Attachments(defs, weapon))
            {
                if (a is null)
                    return false;
                if (a.sharedAmmo)
                    return true;
            }
        }
        return false;
    }

    /// <summary>BG_IsSegmentedReload (0x00876220): weapDef->bSegmentedReload or a leading unique's bSegmentedReload (+0xe4).</summary>
    public static bool IsSegmentedReload(IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        if (defs.Def(weapon).bSegmentedReload)
            return true;
        if (!defs.Variant(weapon).bIgnoreAttachments)
        {
            foreach (var u in AttachmentUniques(defs, weapon))
            {
                if (u is null)
                    return false;
                if (u.bSegmentedReload)
                    return true;
            }
        }
        return false;
    }

    /// <summary>BG_IsAltWeaponAdsOnly (0x00877350): unlike the others the walk does not stop at a NULL entry.</summary>
    public static bool IsAltWeaponAdsOnly(IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        if (defs.Def(weapon).bAltWeaponAdsOnly)
            return true;
        foreach (var a in Attachments(defs, weapon))
            if (a != null && a.bAltWeaponAdsOnly)
                return true;
        return false;
    }

    /// <summary>BG_IsAltWeaponDisableSwitching (0x008773b0).</summary>
    public static bool IsAltWeaponDisableSwitching(IT6WeaponDefs defs, uint weapon)
    {
        if (IsNone(weapon))
            return false;
        if (defs.Def(weapon).bAltWeaponDisableSwitching)
            return true;
        foreach (var a in Attachments(defs, weapon))
            if (a != null && a.bAltWeaponDisableSwitching)
                return true;
        return false;
    }

    /// <summary>BG_ShotLimitReached (0x00875990).</summary>
    public static bool ShotLimitReached(IT6WeaponDefs defs, uint weapon, int weaponShotCount) => GetFireType(defs, weapon) switch
    {
        T6FireType.WEAPON_FIRETYPE_SINGLESHOT or T6FireType.WEAPON_FIRETYPE_CHARGESHOT => weaponShotCount > 0,
        T6FireType.WEAPON_FIRETYPE_BURSTFIRE2 => weaponShotCount > 1,
        T6FireType.WEAPON_FIRETYPE_BURSTFIRE3 => weaponShotCount > 2,
        T6FireType.WEAPON_FIRETYPE_BURSTFIRE4 => weaponShotCount > 3,
        T6FireType.WEAPON_FIRETYPE_BURSTFIRE5 => weaponShotCount > 4,
        _ => false,
    };

    /// <summary>BG_GetPerks (0x008779c0): the variant's perks and every leading attachment's, OR-ed into perks[0..1].</summary>
    public static void GetPerks(IT6WeaponDefs defs, uint weapon, uint[] perks)
    {
        var v = defs.Variant(weapon);
        perks[0] |= v.perks[0];
        perks[1] |= v.perks[1];
        foreach (var a in Attachments(defs, weapon))
        {
            if (a is null)
                return;
            perks[0] |= a.perks[0];
            perks[1] |= a.perks[1];
        }
    }

    /// <summary>
    /// BG_GetADSZoomFOV (0x008768d0): the variant's three zoom fovs, overridden by each leading attachment whose value
    /// differs from bg_weaponAttachmentDefault's.
    /// </summary>
    public static (float Fov1, float Fov2, float Fov3) GetADSZoomFOV(IT6WeaponDefs defs, uint weapon)
    {
        var d = defs.DefaultAttachment;
        var v = defs.Variant(weapon);
        float f1 = v.fAdsZoomFov1, f2 = v.fAdsZoomFov2, f3 = v.fAdsZoomFov3;
        foreach (var a in Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (d.fAdsZoomFov1 != a.fAdsZoomFov1) f1 = a.fAdsZoomFov1;
            if (d.fAdsZoomFov2 != a.fAdsZoomFov2) f2 = a.fAdsZoomFov2;
            if (d.fAdsZoomFov3 != a.fAdsZoomFov3) f3 = a.fAdsZoomFov3;
        }
        return (f1, f2, f3);
    }

    /// <summary>BG_GetADSZoomInFrac (0x008769d0).</summary>
    public static float GetADSZoomInFrac(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        var d = defs.DefaultAttachment;
        foreach (var a in Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (d.fAdsZoomInFrac != a.fAdsZoomInFrac)
                return a.fAdsZoomInFrac;
        }
        return v.fAdsZoomInFrac;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Damage by range.
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// BG_GetWeaponDamageForRange (0x00875730), the recovered source's retail-verified form: thresholds scaled by
    /// BG_GetDamageRangeScale; the interpolation fraction is formed on the x87 stack at 53-bit precision
    /// (fld/fsqrt, double arithmetic, one float spill) and the lerp is single precision.
    /// </summary>
    public static int GetWeaponDamageForRange(IT6WeaponDefs defs, uint weapon, Vector3 start, Vector3 hitPos)
    {
        float dx = hitPos.X - start.X, dy = hitPos.Y - start.Y, dz = hitPos.Z - start.Z;
        var def = defs.Def(weapon);
        float distSq = dx * dx + dy * dy + dz * dz;
        float scale = GetDamageRangeScale(defs, weapon);
        float r0 = def.damageRange[0] * scale;
        if (r0 * r0 >= distSq)
            return def.damage[0];
        float r5 = def.damageRange[5] * scale;
        if (distSq > r5 * r5)
            return def.damage[5];
        int lo = 0;
        for (int hi = 1; hi <= 5; ++hi)
        {
            float hr = scale * def.damageRange[hi];
            if (DeltaMin > hr)
                continue;
            if (hr * hr > distSq)
            {
                double dist = Math.Sqrt((double)(dy * dy + dx * dx + dz * dz));
                double rangeLo = def.damageRange[lo];
                float frac = (float)((dist - rangeLo * scale) / (((double)def.damageRange[hi] - rangeLo) * scale));
                return (int)((float)def.damage[lo] * (1.0f - frac) + (float)def.damage[hi] * frac);
            }
            lo = hi;
        }
        return def.damage[0];
    }

    /// <summary>delta_min (the 0.001 literal the damage-range skip compares against, server .rdata).</summary>
    const float DeltaMin = 0.001f;

    // ----------------------------------------------------------------------------------------------------------------
    // Attachment queries on the Weapon bits.
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// BG_WeaponHasAttachment (server 0x008755e0, t6mp 0x0054e8d0): the variant offers the attachment as a built-in
    /// one (its attachments[0] is NULL and bit <paramref name="attachment"/> of iAttachments is set) or the weapon
    /// carries it in one of its three attachment fields.
    /// </summary>
    public static bool WeaponHasAttachment(IT6WeaponDefs defs, uint weapon, int attachment)
    {
        var v = defs.Variant(weapon);
        bool builtIn = defs.AttachmentOrNull(weapon, 0) is null && (v.iAttachments & (1 << (attachment & 0x1f))) != 0;
        return builtIn || T6Bg.Attachment(weapon, 0) == (uint)attachment || T6Bg.Attachment(weapon, 1) == (uint)attachment
            || T6Bg.Attachment(weapon, 2) == (uint)attachment;
    }

    /// <summary>
    /// The number of attachments on the Weapon bits (t6mp 0x00491800): 0 when the first field is empty, 1 when the
    /// second is, else 2 plus one for a third.
    /// </summary>
    public static int NumAttachments(uint weapon)
    {
        if ((weapon & 0x3f00) == 0)
            return 0;
        if ((weapon & 0xfc000) == 0)
            return 1;
        return (weapon & 0x3f00000) != 0 ? 3 : 2;
    }
}
