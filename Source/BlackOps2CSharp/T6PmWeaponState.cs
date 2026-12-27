namespace T6.Game;

/// <summary>
/// The small state helpers of the weapon state machine (bg_weapons.obj / CIL source_part98-101, retail dedicated
/// server addresses), shared by the PM_Weapon family and the BG_ weapon code.
/// </summary>
internal static class T6PmWeaponState
{
    /// <summary>
    /// PM_Weapon_Idle (0x0086ab30): weapFlags &amp;= ~2, pm_flags &amp;= ~0x200, every timer / delay / state of both
    /// guns zero, and (below pm_type 10) the weapon animations reset to idle with the toggle bit flipped
    /// (~anim &amp; 0x400).
    /// </summary>
    public static void Idle(T6PlayerState ps)
    {
        ps.WeapFlags &= 0xfffffffd;
        ps.PmFlags &= 0xfffffdff;
        ps.WeaponTime = 0;
        ps.WeaponDelay = 0;
        ps.Weaponstate = 0;
        ps.WeaponTimeLeft = 0;
        ps.WeaponDelayLeft = 0;
        ps.WeaponstateLeft = 0;
        if (ps.PmType < 10)
        {
            ps.WeapAnim = ~ps.WeapAnim & 0x400;
            if (ps.PmType < 10)
                ps.WeapAnimLeft = ~ps.WeapAnimLeft & 0x400;
        }
    }
}
