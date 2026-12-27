namespace T6.Game;

/// <summary>
/// The bg_weapons accessors the first-person view reads (scope overlay, zoom out fraction, the alt-scope transition times),
/// retail dedicated server addresses. Each is the usual "the first attachment whose value differs from
/// bg_weaponAttachmentDefault's wins, else the weapon's" lookup over the (up to three) leading attachments.
/// </summary>
internal static class T6BgWeaponsView
{
    /// <summary>BG_GetOverlayMaterial (0x008782e0): the scope overlay material's zone address (0 = none).</summary>
    public static uint GetOverlayMaterial(IT6WeaponDefs defs, uint weapon)
    {
        var v = defs.Variant(weapon);
        var list = T6BgWeapons.AttachmentUniques(defs, weapon);
        var u0 = defs.AttachmentUniqueOrNull(weapon, 0);
        if (u0 is null)
            return v.overlayMaterial;
        for (int i = 0; i < 3; ++i)
        {
            if (list[i] is null)
                break;
            if (u0.overlayMaterial != list[i]!.overlayMaterial)
                return list[i]!.overlayMaterial;
        }
        return v.overlayMaterial;
    }

    /// <summary>BG_GetADSZoomOutFrac (0x00876a80).</summary>
    public static float GetADSZoomOutFrac(IT6WeaponDefs defs, uint weapon)
    {
        var d = defs.DefaultAttachment;
        foreach (var a in T6BgWeapons.Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (d.fAdsZoomOutFrac != a.fAdsZoomOutFrac)
                return a.fAdsZoomOutFrac;
        }
        return defs.Variant(weapon).fAdsZoomOutFrac;
    }

    /// <summary>BG_GetAltScopeADSTransInTime (0x00877410).</summary>
    public static float GetAltScopeADSTransInTime(IT6WeaponDefs defs, uint weapon)
    {
        var d = defs.DefaultAttachment;
        foreach (var a in T6BgWeapons.Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (d.altScopeADSTransInTime != a.altScopeADSTransInTime)
                return a.altScopeADSTransInTime;
        }
        return defs.Def(weapon).altScopeADSTransInTime;
    }

    /// <summary>BG_GetAltScopeADSTransOutTime (0x008774d0).</summary>
    public static float GetAltScopeADSTransOutTime(IT6WeaponDefs defs, uint weapon)
    {
        var d = defs.DefaultAttachment;
        foreach (var a in T6BgWeapons.Attachments(defs, weapon))
        {
            if (a is null)
                break;
            if (d.altScopeADSTransOutTime != a.altScopeADSTransOutTime)
                return a.altScopeADSTransOutTime;
        }
        return defs.Def(weapon).altScopeADSTransOutTime;
    }

    /// <summary>BG_UsingVariableZoomScope (0x00864e00): fully into ADS with a scope overlay material and a variable zoom.</summary>
    public static bool UsingVariableZoomScope(IT6WeaponDefs defs, T6PlayerState ps) =>
        1.0f <= ps.FWeaponPosFrac && GetOverlayMaterial(defs, ps.WeaponData) != 0 && T6BgWeaponsPs.UsingVariableZoomWeapon(defs, ps);
}
