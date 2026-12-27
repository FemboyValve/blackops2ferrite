namespace T6.Game;

/// <summary>
/// CG_GetWeaponViewFov (t6mp 0x00797220; the dedicated server image carries the same routine at 0x00418d00): the field of view
/// for the weapon in hand: the deploy zoom of a mountable weapon, the alt-scope blend, the weapon's ADS zoom (the selected
/// one of three, or the variable zoom's transition) interpolated by the ADS fraction. Over the real weapon definitions
/// (<see cref="IT6WeaponDefs"/>); <see cref="T6View.GetWeaponViewFov"/> calls it once the game provides them.
/// </summary>
internal static class T6ViewWeaponFov
{
    internal static float Get(IT6WeaponDefs defs, T6CgView cg, T6PlayerState ps, uint weapon, float viewFov, bool forWeapon,
        bool weaponBasedVariableZoom)
    {
        T6WeaponDef def = defs.Def(weapon);
        if ((ps.OtherFlags & 2) == 0 && weapon != 0 && (weapon & 0xff) != 0 && ps.Weaponstate == 0x2c)
        {
            float deployFrac = (float)ps.WeaponTime / (float)def.deployTime;
            return (1.0f - deployFrac) * (55.0f - viewFov) + viewFov;
        }
        if (!def.aimDownSight)
            return viewFov;

        bool altAdsOnly = def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && T6BgWeapons.IsAltWeaponAdsOnly(defs, weapon);
        int currentTime = cg.Time;
        float frameSeconds = (float)(currentTime - cg.LastAltScopeFracUpdateTime) * 0.001f;
        if (frameSeconds > 0.1f)
            frameSeconds = 0.1f;
        float altScopeFrac = cg.AltScopeFrac;
        cg.LastAltScopeFracUpdateTime = currentTime;
        if (altAdsOnly && altScopeFrac < 1.0f)
        {
            altScopeFrac += frameSeconds / T6BgWeaponsView.GetAltScopeADSTransInTime(defs, weapon);
            cg.AltScopeFrac = Clamp01(altScopeFrac);
        }
        else if (!altAdsOnly && altScopeFrac > 0.0f)
        {
            altScopeFrac -= frameSeconds / T6BgWeaponsView.GetAltScopeADSTransOutTime(defs, weapon);
            cg.AltScopeFrac = Clamp01(altScopeFrac);
        }

        var (zoomFov1, zoomFov2, zoomFov3) = T6BgWeapons.GetADSZoomFOV(defs, weapon);
        int adsSelect = weaponBasedVariableZoom ? ZoomSelect(ps, ps.WeaponData) : ps.AdsZoomSelect % 2;
        if (forWeapon)
            adsSelect = 0;
        float selectedFov = SelectFov(adsSelect, zoomFov1, zoomFov2, zoomFov3);
        float weaponFov = selectedFov < viewFov ? selectedFov : viewFov;

        altScopeFrac = cg.AltScopeFrac;
        if (altScopeFrac > 0.0f)
            weaponFov = (1.0f - altScopeFrac) * weaponFov + altScopeFrac * zoomFov1;

        if (!forWeapon && T6BgWeaponsView.UsingVariableZoomScope(defs, ps))
        {
            int previousSelect = ps.AdsPrevZoomSelect;
            int currentSelect = ZoomSelect(ps, ps.WeaponData);
            float elapsed = (float)(currentTime - ps.DeltaTime - ps.AdsPrevZoomSelectTime);
            if (currentSelect != previousSelect && elapsed < 125.0f)
            {
                float previousFov = SelectFov(previousSelect, zoomFov1, zoomFov2, zoomFov3);
                if (previousFov > viewFov)
                    previousFov = viewFov;
                float transition = Clamp(elapsed * 0.0080000004f, 0.0f, 1.0f);
                weaponFov = (1.0f - transition) * previousFov + transition * weaponFov;
            }
        }

        float weaponPosFrac = ps.FWeaponPosFrac;
        if (weaponPosFrac == 1.0f)
            return weaponFov;
        if (weaponPosFrac != 0.0f)
        {
            float zoomFrac = cg.PositionToAds ? T6BgWeapons.GetADSZoomInFrac(defs, weapon) : T6BgWeaponsView.GetADSZoomOutFrac(defs, weapon);
            float adjustedFrac = weaponPosFrac - (1.0f - zoomFrac);
            if (adjustedFrac > 0.0f && adjustedFrac / zoomFrac > 0.0f)
                return viewFov - (viewFov - weaponFov) * (adjustedFrac / zoomFrac);
        }
        return viewFov;
    }

    static float SelectFov(int select, float fov1, float fov2, float fov3) => select == 1 ? fov2 : select == 2 ? fov1 : fov3;

    /// <summary>BG_PlayerWeaponGetADSSelect.</summary>
    static int ZoomSelect(T6PlayerState ps, uint weapon)
    {
        if (weapon != 0 && (weapon & 0xff) != 0)
        {
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon);
            if (held != null)
                return held.AdsZoomSelect;
        }
        return 0;
    }

    /// <summary>The if-chains the alt-scope fraction is clamped with (above 1 to 1, then below 0 to 0).</summary>
    static float Clamp01(float v)
    {
        if (v > 1.0f)
            v = 1.0f;
        if (v < 0.0f)
            v = 0.0f;
        return v;
    }

    /// <summary>I_fclamp (0x00401040).</summary>
    static float Clamp(float value, float minimum, float maximum)
    {
        float result = value;
        if (0.0f <= value - maximum)
            result = maximum;
        if (minimum - value < 0.0f)
            return result;
        return minimum;
    }

    /// <summary>
    /// CalculateWeaponPostion_PositionToADS (server 0x004b98b0): the direction of the current ADS transition, remembered for the
    /// zoom curve (true while going in). Called every frame by the first-person weapon placement.
    /// </summary>
    internal static void UpdatePositionToAds(IT6WeaponDefs defs, T6CgView cg, T6PlayerState ps)
    {
        uint viewWeapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        if (defs.Def(viewWeapon).aimDownSight)
        {
            if (ps.FWeaponPosFrac == 1.0f)
            {
                cg.PositionToAds = false;
                cg.LastWeaponPosFrac = ps.FWeaponPosFrac;
                return;
            }
            if (ps.FWeaponPosFrac == 0.0f)
                cg.PositionToAds = true;
            cg.LastWeaponPosFrac = ps.FWeaponPosFrac;
        }
    }
}
