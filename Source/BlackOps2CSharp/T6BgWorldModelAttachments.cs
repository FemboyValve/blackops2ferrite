using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>DObjModel_s: one model of a DObj as DObjCreate is given it (model, bone name, parent model, root adjust offsets).</summary>
internal readonly record struct T6DObjModelSpec(uint Model, string? BoneName, int ParentModel, Vector3 Trans, Vector3 Rot,
    bool IgnoreCollision);

/// <summary>
/// BG_AddWorldModelWeaponAttachments (t6mp 0049d390; recovered bg_animation.obj 00830950): the attachment models a dropped
/// weapon / weapon script model adds after its world model (CG_AddWeaponAttachedModel 007a1090 for entity types 3 and 6).
/// The eight attachWorldModel slots of the variant (slot 0 unless BG_IsBaseWeaponAttachmentDisabled, slot 6 unless
/// ShouldHideClip), each on its attachWorldModelTag or the default tag, then the world models of the three attachment
/// uniques BG_GetWeaponAttachmentUniques lists (BG_GetAttachmentOverrideChildIndex's child) with their additional model.
/// </summary>
internal static class T6BgWorldModelAttachments
{
    internal static void Add(IT6WeaponDefs defs, XMemory z, uint weapon, List<T6DObjModelSpec> models, string defaultTag,
        int parentModel, bool hideClip)
    {
        var variant = defs.Variant(weapon);
        var uniques = T6BgWeapons.AttachmentUniques(defs, weapon);
        for (int slot = 0; slot < 8; ++slot)
        {
            uint model = variant.attachWorldModel == 0 ? 0 : z.U32(variant.attachWorldModel + (uint)slot * 4);
            if (model == 0) continue;
            if (slot == 0 && T6BgWeaponsAttach.IsBaseWeaponAttachmentDisabled(uniques)) continue;  // 00878580
            if (slot == 6 && ShouldHideClip(uniques, hideClip, true)) continue;                    // 00830920
            uint tagPointer = variant.attachWorldModelTag == 0 ? 0 : z.U32(variant.attachWorldModelTag + (uint)slot * 4);
            string? tag = tagPointer == 0 ? null : z.CString(tagPointer);
            Vector3 trans = new(variant.attachWorldModelOffsets[slot * 3], variant.attachWorldModelOffsets[slot * 3 + 1],
                variant.attachWorldModelOffsets[slot * 3 + 2]);
            // 00878650 returns the flagged unique's attachmentType; ATTACHMENT_NONE keeps the variant offsets.
            if (slot == 0 && T6BgWeaponsAttach.OverridingBaseWeaponAttachmentOffsets(uniques) is not 0 and var overriding)
                trans = defs.AttachmentUniqueOrNull(weapon, overriding)?.worldModelOffsetBaseAttachment ??
                    throw new InvalidDataException($"BG_AddWorldModelWeaponAttachments: weapon {weapon & 0xff} has no attachmentUniques[{overriding}] (retail reads NULL)");
            Vector3 rot = new(variant.attachWorldModelRotations[slot * 3], variant.attachWorldModelRotations[slot * 3 + 1],
                variant.attachWorldModelRotations[slot * 3 + 2]);
            models.Add(new(model, string.IsNullOrEmpty(tag) ? defaultTag : tag, parentModel, trans, rot, true));
        }
        // The three listed uniques, a NULL entry skipped (not a stop); retail's guard on disableBaseWeaponClip (+0xa9) is
        // ShouldHideClip(weapon, hideClip, false), which is hideClip.
        foreach (var listed in uniques)
        {
            if (listed is null || listed.worldModel == 0 || listed.disableBaseWeaponClip && hideClip) continue;
            var unique = defs.AttachmentUniqueOrNull(weapon, T6BgWeaponsAttach.GetAttachmentOverrideChildIndex(defs, weapon, listed.attachmentType));
            if (unique is null || unique.worldModel == 0) continue;
            string tag = string.IsNullOrEmpty(unique.worldModelTag) ? defaultTag : unique.worldModelTag;
            models.Add(new(unique.worldModel, tag, parentModel, unique.worldModelOffsets, unique.worldModelRotations, true));
            // The additional model takes the bone name of the model before it; parentModel is left 0 (the memset of
            // CG_PreProcess_GetDObj's array).
            if (unique.worldModelAdditional != 0)
                models.Add(new(unique.worldModelAdditional, tag, 0, unique.worldModelAddOffsets, unique.worldModelAddRotations, true));
        }
    }

    // ===== 00830920: ShouldHideClip(weapon, hide, base): hide, or base and BG_IsBaseWeaponClipAttachmentDisabled (008785c0) =====
    static bool ShouldHideClip(T6WeaponAttachmentUnique?[] uniques, bool hide, bool checkBase) =>
        hide || (checkBase && T6BgWeaponsAttach.IsBaseWeaponClipAttachmentDisabled(uniques));
}
