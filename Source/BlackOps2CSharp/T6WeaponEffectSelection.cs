namespace T6.Game;

// BG_GetOverriddenEffect00876620. Unlike the sound selector this routine
// does not test bIgnoreAttachments or give the silencer a special priority.
internal static class T6WeaponEffectSelection
{
    internal static uint Flash(IT6WeaponDefs defs, uint weapon, bool view)
    {
        var definition = defs.Def(weapon);
        uint fallback = view ? definition.viewFlashEffect : definition.worldFlashEffect;
        if (defs.AttachmentOrNull(weapon, 0) is null) return fallback;
        var baseline = defs.AttachmentUniqueOrNull(weapon, 0)
            ?? throw new T6WeaponTrap(0x00876620, "effect override baseline attachment unique is NULL");
        int mask = view ? 1 : 2;
        if ((baseline.effectOverrides & mask) == 0) return fallback;
        foreach (var unique in T6BgWeapons.AttachmentUniques(defs, weapon))
            if (unique is not null && !ReferenceEquals(unique, baseline) && (unique.effectOverrides & mask) != 0)
                return view ? unique.viewFlashEffect : unique.worldFlashEffect;
        return fallback;
    }
}
