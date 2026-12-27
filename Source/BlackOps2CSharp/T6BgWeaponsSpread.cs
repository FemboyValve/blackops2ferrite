using System.Numerics;

namespace T6.Game;

// ============================================================================
// The bg_weapons spread accessors the server's firing code reads (t6mp addresses; the client's gameplay arithmetic is the
// authority): BG_GetSpreadForWeapon 00402a80 with BG_GetHipSpreadScale 005bdd80, BG_GetStackFireAccuracyDecay 004d0560,
// BG_GetStackFireSpread 006a52c0 and BG_WeaponHasPerk 00449d90. Single-precision SSE except where the client keeps a value on the
// x87 stack (the stack-fire pow chains).
// ============================================================================

/// <summary>What <see cref="T6BgWeaponsSpread.GetSpreadForWeapon"/> reads besides the player state: the dvars and the session.</summary>
internal readonly record struct T6SpreadContext(int PlayerStandingViewHeight, bool Tu12ZmStackFireFix, float PerkWeapSpreadMultiplier,
    uint SessionModeState);

internal static class T6BgWeaponsSpread
{
    /// <summary>BG_WeaponHasPerk (t6mp 00449d90): the weapon variant's and its leading attachments' perk bit.</summary>
    public static bool WeaponHasPerk(IT6WeaponDefs defs, uint weapon, uint perk)
    {
        var perks = new uint[2];
        T6BgWeapons.GetPerks(defs, weapon, perks);
        return (perk >> 5) < 2 && (perks[perk >> 5] & (1u << (int)(perk & 0x1f))) != 0;
    }

    /// <summary>BG_GetHipSpreadScale (t6mp 005bdd80): the product of the leading attachments' hip spread min / max scales.</summary>
    public static void GetHipSpreadScale(IT6WeaponDefs defs, uint weapon, out float minScale, out float maxScale)
    {
        minScale = 1.0f;
        maxScale = 1.0f;
        foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
        {
            if (attachment is null)
                break;
            minScale = attachment.fHipSpreadMinScale * minScale;
            maxScale = attachment.fHipSpreadMaxScale * maxScale;
        }
    }

    /// <summary>BG_GetStackFireAccuracyDecay (t6mp 004d0560): the first leading attachment's value above 0, else the weapon's.</summary>
    public static float GetStackFireAccuracyDecay(IT6WeaponDefs defs, uint weapon)
    {
        foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
        {
            if (attachment is null)
                break;
            if (attachment.stackFireAccuracyDecay > 0.0f)
                return attachment.stackFireAccuracyDecay;
        }
        return defs.Def(weapon).stackFireAccuracyDecay;
    }

    /// <summary>BG_GetStackFireSpread (t6mp 006a52c0): the first leading attachment's value above 0, else the weapon's.</summary>
    public static float GetStackFireSpread(IT6WeaponDefs defs, uint weapon)
    {
        foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
        {
            if (attachment is null)
                break;
            if (attachment.stackFireSpread > 0.0f)
                return attachment.stackFireSpread;
        }
        return defs.Def(weapon).stackFireSpread;
    }

    /// <summary>
    /// BG_GetSpreadForWeapon (t6mp 00402a80): the weapon's minimum and maximum hip spread for the player's stance (an override
    /// state replaces them), scaled by the stack-fire accuracy decay, the attachments' hip spread scales and the spread perk.
    /// </summary>
    public static void GetSpreadForWeapon(IT6WeaponDefs defs, T6WeaponDvars dvars, T6PlayerState ps, uint weapon, in T6SpreadContext context,
        out float minSpread, out float maxSpread)
    {
        T6WeaponDef def = defs.Def(weapon);
        if (ps.SpreadOverrideState == 2)
        {
            minSpread = (float)ps.SpreadOverride;
            maxSpread = (float)ps.SpreadOverride;
        }
        else
        {
            float height = ps.ViewHeightCurrent;
            float fraction;
            if (height > 40.0f)
            {
                fraction = (height - 40.0f) / (float)(context.PlayerStandingViewHeight - 0x28);
                minSpread = (def.fHipSpreadStandMin - def.fHipSpreadDuckedMin) * fraction + def.fHipSpreadDuckedMin;
                maxSpread = (def.hipSpreadStandMax - def.hipSpreadDuckedMax) * fraction + def.hipSpreadDuckedMax;
            }
            else
            {
                fraction = (height - 11.0f) * 0.03448275849223137f;
                minSpread = (def.fHipSpreadDuckedMin - def.fHipSpreadProneMin) * fraction + def.fHipSpreadProneMin;
                maxSpread = (def.hipSpreadDuckedMax - def.hipSpreadProneMax) * fraction + def.hipSpreadProneMax;
            }
        }

        if (T6BgWeapons.GetFireType(defs, weapon) == 6 && T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) > 1)
        {
            double decay = GetStackFireAccuracyDecay(defs, weapon);
            float scale = (float)Math.Pow(decay, (double)T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) - 1.0);
            if (context.Tu12ZmStackFireFix)
                scale = (float)Math.Pow((double)GetStackFireAccuracyDecay(defs, weapon), (double)def.stackFire - 1.0);
            minSpread *= scale;
            maxSpread *= scale;
        }

        if (ps.SpreadOverrideState == 1)
            maxSpread = (float)ps.SpreadOverride;

        GetHipSpreadScale(defs, weapon, out float hipMin, out float hipMax);
        minSpread *= hipMin;
        maxSpread *= hipMax;

        float multiplier = context.PerkWeapSpreadMultiplier;
        uint viewmodel() => T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        bool apply;
        if ((context.SessionModeState & 0x10) != 0)
        {
            apply = ((ps.Perks0 >> 7) & 1) != 0 || WeaponHasPerk(defs, viewmodel(), 7);
            apply = apply && 1.0f > ps.FWeaponPosFrac;
        }
        else
        {
            apply = ((ps.Perks0 >> 3) & 1) != 0 || WeaponHasPerk(defs, viewmodel(), 3);
        }
        if (apply)
        {
            minSpread *= multiplier;
            maxSpread *= multiplier;
        }
    }
}
