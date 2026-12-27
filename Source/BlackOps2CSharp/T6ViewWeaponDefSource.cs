namespace T6.Game;

// The real weapon definitions behind the view's weapon fields (T6ViewWeaponDef.For): the retail bg_weaponVariantDefs table is a
// process global, so the source is too.

internal readonly partial record struct T6ViewWeaponDef
{
    public float HipIdleAmount { get; init; }
    public double AdsIdleAmount { get; init; }
    public float AntiQuickScopeSwayFactor { get; init; }
    public bool LaserSight { get; init; }
    public System.Numerics.Vector2 SprintBob { get; init; } = System.Numerics.Vector2.One;
    public System.Numerics.Vector2 DtpBob { get; init; } = System.Numerics.Vector2.One;
    /// <summary>
    /// bg_weaponVariantDefs as the view and bob code reads it. Null keeps the one definition known without the weapon system
    /// (defaultweapon_mp, weapon index 0). The owner of a live session's registry binds it with <see cref="Bind"/> for the
    /// session's lifetime (retail's registry is one process global, filled by the game / cgame weapon loader 0x00570370 and
    /// emptied by BG_ShutdownWeaponDefFiles 0x005b8930; the table is never swapped under a running view).
    /// </summary>
    public static IT6WeaponDefs? Source { get; private set; }

    /// <summary>
    /// Makes <paramref name="defs"/> the definitions the view reads until the returned scope is disposed. A second bind while one
    /// is live is a loud error (two sessions would read each other's zone memory); the same definitions may be bound again
    /// (the source clears when the last scope is disposed).
    /// </summary>
    public static IDisposable Bind(IT6WeaponDefs defs)
    {
        ArgumentNullException.ThrowIfNull(defs);
        if (Source is not null && !ReferenceEquals(Source, defs))
            throw new InvalidOperationException("T6ViewWeaponDef.Source is bound to another session's weapon definitions; release that binding first.");
        Source = defs;
        ++liveBindings;
        return new Binding(defs);
    }

    static int liveBindings;

    sealed class Binding(IT6WeaponDefs defs) : IDisposable
    {
        bool released;

        public void Dispose()
        {
            if (released)
                return;
            released = true;
            if (ReferenceEquals(Source, defs) && --liveBindings == 0)
                Source = null;
        }
    }

    /// <summary>The view fields of bg_weaponVariantDefs[weaponData &amp; 0xff]->weapDef (BG_GetOverlayReticle for the reticle).</summary>
    public static T6ViewWeaponDef FromDefs(IT6WeaponDefs defs, uint weaponData)
    {
        T6WeaponDef def = defs.Def(weaponData);
        float hip = def.fHipIdleAmount, adsScale = 1;
        bool hipOverridden = false;
        bool laser = weaponData != 0 && (weaponData & 0xff) != 0 && def.laserSight;
        foreach (var attachment in T6BgWeapons.Attachments(defs, weaponData))
        {
            if (attachment is null) break;
            if (!hipOverridden && attachment.fHipIdleAmount != defs.DefaultAttachment.fHipIdleAmount)
            { hip = attachment.fHipIdleAmount; hipOverridden = true; }
            adsScale *= attachment.fAdsIdleAmountScale;
            if (!defs.Variant(weaponData).bIgnoreAttachments && attachment.laserSight && (weaponData & 0xff) != 0) laser = true;
        }
        return new T6ViewWeaponDef(def.inventoryType, def.fDuckedSprintCycleScale, def.fSprintCycleScale, def.fDtpCycleScale,
            T6BgWeapons.GetOverlayReticle(defs, weaponData), def.fAdsBobFactor, def.fAdsViewBobMult, def.fIdleCrouchFactor,
            def.fIdleProneFactor, def.aimDownSight, def.bAltWeaponAdsOnly)
        {
            HipIdleAmount = hip, AdsIdleAmount = (double)def.fAdsIdleAmount * adsScale,
            AntiQuickScopeSwayFactor = def.fAntiQuickScopeSwayFactor, LaserSight = laser,
            SprintBob = def.vSprintBob, DtpBob = def.vDtpBob,
        };
    }
}
