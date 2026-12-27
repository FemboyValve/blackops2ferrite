using System.Numerics;

namespace T6.Game;

/// <summary>
/// The models of the view DObj (CG_UpdateViewModel's composition: hands, gunXModel[model] at tag_weapon / tag_knife_attach,
/// the view attachments and the dual-wield gun with its attachments) as Ferrite skeletal parts. A pure function of the weapon
/// definitions and its inputs: the presentation assembles exactly this list, and the view model prefetch makes exactly these
/// skeletal identities resident before the weapon can be equipped.
/// </summary>
internal sealed class T6WeaponViewParts
{
    /// <summary>One part. <see cref="Parent"/> / <see cref="FallbackParent"/> index earlier parts (-1: none): the part attaches to its
    /// parent when that loaded, else to the fallback (LoadAttachments' <c>gun ?? hands</c>); with neither it stays unattached.</summary>
    internal readonly record struct Part(string Model, string Identity, int Parent, int FallbackParent, string Tag,
        Vector3 Offset, Vector3 Rotation);

    /// <summary>What selects a composition: the viewmodel weapon, the scripted hands (null: none), the held model index
    /// (BG_GetPlayerWeaponModel), the ADS selection of the view attachments, and lastWeaponAltModeSwitch (an alt-mode weapon
    /// shows the attachments of the weapon it was switched from).</summary>
    internal readonly record struct Inputs(uint Weapon, string? Hands, int Model, bool Ads, uint LastAltModeSwitch);

    public readonly Inputs Key;
    /// <summary>The animation set every part is published with (the weapon, its dual-wield partner and the attachment override banks).</summary>
    public readonly string Set;
    public readonly IReadOnlyList<Part> Parts;
    /// <summary>The part index of the dual-wield left gun in <see cref="Parts"/>, or -1 when not dual wielding.</summary>
    public readonly int LeftGunPartIndex;
    /// <summary>WeaponDobjInfo built alongside the parts (cg_weapon_options.cpp / ChangeViewmodelDobj).</summary>
    public readonly T6ClientWeaponAttachments.WeaponDobjInfo DObjInfo;

    T6WeaponViewParts(Inputs key, string set, List<Part> parts, int leftGunPartIndex, T6ClientWeaponAttachments.WeaponDobjInfo dobjInfo)
    {
        Key = key;
        Set = set;
        Parts = parts;
        LeftGunPartIndex = leftGunPartIndex;
        DObjInfo = dobjInfo;
    }

    /// <summary>The distinct skeletal identities, in part order.</summary>
    public IEnumerable<string> Identities => Parts.Select(part => part.Identity).Distinct(StringComparer.Ordinal);

    public static T6WeaponViewParts Build(T6ZoneWeaponDefs defs, Inputs inputs)
    {
        uint weapon = inputs.Weapon;
        if ((weapon & 0xff) is 0 or 0xff)
            throw new ArgumentOutOfRangeException(nameof(inputs), "A view composition needs a viewmodel weapon.");
        string set = "w~" + defs.Variant(weapon).szInternalName;
        if (T6BgWeapons.IsDualWield(defs, weapon))
            set += "|" + defs.Variant(T6BgWeapons.GetDualWieldWeapon(defs, weapon)).szInternalName;
        // Attachment override clips are selected by encoded weapon fields, so publish those exact files too.
        var bankNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int slot = 1; slot < 88; ++slot)
        {
            string? selected = defs.ViewXAnimName(weapon, slot);
            if (!string.IsNullOrEmpty(selected) && selected != defs.XAnimName(weapon, slot) && bankNames.Add(selected))
                set += "|a~" + selected;
        }
        var parts = new List<Part>();
        var dobjInfo = new T6ClientWeaponAttachments.WeaponDobjInfo();
        dobjInfo.Reset(T6ClientWeaponAttachments.WeaponSlot.Held);
        int Add(string? model, int parent, int fallback, string tag, Vector3 offset, Vector3 rotation)
        {
            if (string.IsNullOrEmpty(model)) return -1;
            parts.Add(new(model, T6.Content.T6ContentPlugin.SkeletalIdentity(model, set), parent, fallback, tag, offset, rotation));
            return parts.Count - 1;
        }
        // CG_UpdateViewModel creates no view DObj for a weapon without gunXModel[model] (giveweapon already selects model 0 when the
        // requested one is absent).
        string? gunModel = defs.GunModelName(weapon, inputs.Model);
        if (string.IsNullOrEmpty(gunModel)) return new(inputs, set, parts, -1, dobjInfo);
        int hands = Add(inputs.Hands, -1, -1, "", Vector3.Zero, Vector3.Zero);
        var weaponDef = defs.Def(weapon);
        int gun = Add(gunModel, hands, -1,
            weaponDef.weapType == T6WeapType.WEAPTYPE_MELEE ? "tag_knife_attach" : "tag_weapon", Vector3.Zero, Vector3.Zero);
        if (gun >= 0)
        {
            if (weaponDef.weapType == T6WeapType.WEAPTYPE_MELEE) dobjInfo.AddMelee(weaponDef, 1u << (gun & 31));
            else dobjInfo.AddWeapon(weaponDef, 1u << (gun & 31));
        }
        AddAttachments(defs, inputs, weapon, gun, hands, "j_gun", dobjInfo, Add);
        int leftGun = -1;
        if (T6BgWeapons.IsDualWield(defs, weapon))
        {
            uint dual = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
            leftGun = Add(defs.GunModelName(dual), hands, -1, "tag_weapon1", Vector3.Zero, Vector3.Zero);
            if (leftGun >= 0) dobjInfo.AddWeapon(defs.Def(dual), 1u << (leftGun & 31));
            // Retail ChangeViewmodelDobj (004b8dd0) passes scr_const.tag_weapon1 as the default bone for dual-wield left attachments.
            AddAttachments(defs, inputs, dual, leftGun, hands, "tag_weapon1", dobjInfo, Add);
        }
        return new(inputs, set, parts, leftGun, dobjInfo);
    }

    delegate int AddPart(string? model, int parent, int fallback, string tag, Vector3 offset, Vector3 rotation);

    // AddViewmodelWeaponAttachments (004b8840): the eight attachViewModel slots of the variant (the ADS slot 7 only in
    // ADS, where it replaces slot 0), then the attachment uniques' view models (ADS model in ADS), each with its additional model.
    static void AddAttachments(T6ZoneWeaponDefs defs, Inputs inputs, uint weapon, int parent, int fallback, string defaultTag,
        T6ClientWeaponAttachments.WeaponDobjInfo dobjInfo, AddPart add)
    {
        var variant = defs.Variant(weapon);
        uint attachmentWeapon = weapon;
        if (variant.WeapDef!.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && (inputs.LastAltModeSwitch & 0xff) != 0)
        {
            attachmentWeapon = inputs.LastAltModeSwitch;
            variant = defs.Variant(attachmentWeapon);
        }
        var baseUniques = T6BgWeapons.AttachmentUniques(defs, weapon);
        bool disableBase = T6BgWeaponsAttach.IsBaseWeaponAttachmentDisabled(baseUniques);
        bool disableClip = T6BgWeaponsAttach.IsBaseWeaponClipAttachmentDisabled(baseUniques);
        for (int i = 0; i < 8; ++i)
        {
            if (((i is 0 or 7) && disableBase) || (i == 6 && disableClip) || (!inputs.Ads && i == 7) ||
                (inputs.Ads && i == 0 && variant.attachViewModel != 0 && defs.PointerAt(variant.attachViewModel + 7 * 4) != 0)) continue;
            uint pointer = variant.attachViewModel == 0 ? 0 : defs.PointerAt(variant.attachViewModel + (uint)i * 4);
            if (pointer == 0) continue;
            string? tag = variant.attachViewModelTag == 0 ? null : defs.StringAt(defs.PointerAt(variant.attachViewModelTag + (uint)i * 4));
            Vector3 offset = new(variant.attachViewModelOffsets[i * 3], variant.attachViewModelOffsets[i * 3 + 1], variant.attachViewModelOffsets[i * 3 + 2]);
            if (i == 0 && T6BgWeaponsAttach.OverridingBaseWeaponAttachmentOffsets(baseUniques) is not 0 and var overriding)
            {
                var overrideUnique = defs.AttachmentUniqueOrNull(weapon, overriding);
                if (overrideUnique is not null) offset = overrideUnique.viewModelOffsetBaseAttachment;
            }
            Vector3 rotation = new(variant.attachViewModelRotations[i * 3], variant.attachViewModelRotations[i * 3 + 1], variant.attachViewModelRotations[i * 3 + 2]);
            int added = add(defs.ModelNameAt(pointer), parent, fallback, string.IsNullOrEmpty(tag) ? defaultTag : tag, offset, rotation);
            if (added >= 0) dobjInfo.OrBaseAttachmentMask(added);
        }
        var attachmentBase = defs.AttachmentUniqueOrNull(attachmentWeapon, 0);
        foreach (var baseUnique in T6BgWeapons.AttachmentUniques(defs, attachmentWeapon))
        {
            if (baseUnique is null || ReferenceEquals(baseUnique, attachmentBase)) continue;
            int childIndex = T6BgWeaponsAttach.GetAttachmentOverrideChildIndex(defs, weapon, attachmentWeapon, baseUnique.attachmentType);
            var unique = defs.AttachmentUniqueOrNull(attachmentWeapon, childIndex) ?? baseUnique;
            uint model = inputs.Ads && unique.viewModelADS != 0 ? unique.viewModelADS : unique.viewModel;
            if (model == 0) continue;
            string tag = string.IsNullOrEmpty(unique.viewModelTag) ? defaultTag : unique.viewModelTag;
            int primaryPart = add(defs.ModelNameAt(model), parent, fallback, tag, unique.viewModelOffsets, unique.viewModelRotations);
            int additionalPart = add(defs.ModelNameAt(unique.viewModelAdditional), parent, fallback, tag, unique.viewModelAddOffsets, unique.viewModelAddRotations);
            if (primaryPart >= 0) dobjInfo.AddAttachmentUnique(baseUnique, primaryPart, additionalPart >= 0);
        }
    }
}
