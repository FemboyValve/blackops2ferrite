using T6.Content.Loader;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Combat foundation (g_combat_mp): the means-of-death and hit-location tables, the hit-location damage multipliers
// (info/mp_lochit_dmgtable), the weapon of a damage source, and the means of death from a script parameter. The damage
// paths themselves (G_Damage, G_RadiusDamage, player_die ...) are in the files named in Docs/T6Combat.md.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>meansOfDeath_t (MOD_UNKNOWN .. MOD_GAS = 0 .. 20; MOD_NUM 21).</summary>
    internal static class Mod
    {
        public const int Unknown = 0, PistolBullet = 1, RifleBullet = 2, Grenade = 3, GrenadeSplash = 4, Projectile = 5,
            ProjectileSplash = 6, Melee = 7, Bayonet = 8, HeadShot = 9, Crush = 10, Telefrag = 11, Falling = 12, Suicide = 13,
            TriggerHurt = 14, Explosive = 15, Impact = 16, Burned = 17, HitByObject = 18, Drown = 19, Gas = 20, Num = 21;
    }

    /// <summary>modNames (t6mp 00d4d028): the script constant of each means of death, in enum order.</summary>
    static readonly string[] MeansOfDeathConsts =
    [
        "mod_unknown", "mod_pistol_bullet", "mod_rifle_bullet", "mod_grenade", "mod_grenade_splash", "mod_projectile",
        "mod_projectile_splash", "mod_melee", "mod_bayonet", "mod_head_shot", "mod_crush", "mod_telefrag", "mod_falling",
        "mod_suicide", "mod_trigger_hurt", "mod_explosive", "mod_impact", "mod_burned", "mod_hit_by_object", "mod_drown", "mod_gas",
    ];

    /// <summary>hitLocation_t (HITLOC_NONE .. HITLOC_SHIELD = 0 .. 20).</summary>
    internal const int HitLocNone = 0, HitLocGun = 19, HitLocShield = 20, HitLocCount = 21;

    /// <summary>g_HitLocNames (t6mp 00d4cfa0).</summary>
    static readonly string[] HitLocNames =
    [
        "none", "helmet", "head", "neck", "torso_upper", "torso_mid", "torso_lower", "right_arm_upper", "left_arm_upper",
        "right_arm_lower", "left_arm_lower", "right_hand", "left_hand", "right_leg_upper", "left_leg_upper", "right_leg_lower",
        "left_leg_lower", "right_foot", "left_foot", "gun", "riotshield",
    ];

    /// <summary>g_HitLocConstNames (t6mp 021c5044): the script string of each hit location name (type 6, user 1).</summary>
    readonly ushort[] hitLocConstNames_ = new ushort[HitLocCount];

    /// <summary>g_fHitLocDamageMult (t6mp 021c4ff0): the base damage multiplier of each hit location.</summary>
    internal readonly float[] HitLocDamageMult = new float[HitLocCount];

    ushort ModConst(int mod) => scr_const[MeansOfDeathConsts[mod]];

    // ===== t6mp 0066c990: Com_LoadInfoString_FastFile(name, description, identifier) =====
    // The rawfile (0088a2f0: Com_Error "Could not load %s file [%s]" when missing; its text must start with the identifier, else
    // "File [%s] is not a %s file"; the info string is what follows it), which must contain neither a quote nor a semicolon
    // (00441cf0): else Com_Error "File [%s] is not a valid %s". `start` is the offset of the info string in the text.
    byte[] Com_LoadInfoString_FastFile(string name, string description, string identifier, out int start)
    {
        byte[] file = LoadRawFileText(name) ?? throw Com_Error(1, $"Could not load {description} file [{name}]" + (char)10);
        byte[] id = Z(identifier);
        int idLength = id.Length - 1;
        if (file.Length - 1 < idLength || !file.AsSpan(0, idLength).SequenceEqual(id.AsSpan(0, idLength)))
            throw Com_Error(1, $"File [{name}] is not a {description} file" + (char)10);
        start = idLength;
        int length = Array.IndexOf(file, (byte)0, start);
        ReadOnlySpan<byte> text = file.AsSpan(start, (length < 0 ? file.Length : length) - start);
        if (text.IndexOf((byte)'"') >= 0 || text.IndexOf((byte)';') >= 0)
            throw Com_Error(1, $"File [{name}] is not a valid {description}" + (char)10);
        return file;
    }

    // ===== t6mp 00587a00: G_ParseHitLocDmgTable() =====
    // Every multiplier 1.0 and every name a script string; the gun's multiplier 0.0; then the rawfile
    // info/mp_lochit_dmgtable (Com_LoadInfoString_FastFile 0066c990: a missing rawfile is Com_Error, a quote or a semicolon in
    // it is "File [%s] is not a valid %s") is an info string whose keys are the hit location names: each present key is the
    // multiplier (atof); a failed field is "Error parsing hitloc damage table %s".
    internal void G_ParseHitLocDmgTable()
    {
        for (int i = 0; i < HitLocCount; ++i)
        {
            HitLocDamageMult[i] = 1.0f;                                                        // 00587a31
            hitLocConstNames_[i] = (ushort)sl.SL_GetString_(Z(HitLocNames[i]), 1);              // 00587a45 00501a60
        }
        HitLocDamageMult[HitLocGun] = 0.0f;                                                    // 00587a7b
        byte[] file = Com_LoadInfoString_FastFile("info/mp_lochit_dmgtable", "hitloc damage table", "LOCDMGTABLE", out int start);   // 00587a83 0066c990
        for (int i = 0; i < HitLocCount; ++i)
        {
            ReadOnlySpan<byte> value = LuiCodParty.Info_ValueForKey(file.AsSpan(start), Z(HitLocNames[i]));   // 005cb8e0 -> 00508710
            if (value.Length == 0 || value[0] == 0)
                continue;
            HitLocDamageMult[i] = (float)GscCrt.atof(value);                                  // 008cb050 type 8 (float): 00a749b5 atof
        }
    }

    // ===== t6mp 00609c90: G_GetWeaponForEntity(ent) =====
    // A client not spectating-through another entity (eFlags & 0x300 clear): the viewmodel weapon (BG_GetViewmodelWeaponIndex
    // 00625770); a client with those flags: the weapon of the entity it is locked to (ps.viewlocked_entNum); anything else:
    // the entity state's weapon.
    internal uint G_GetWeaponForEntity(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            return mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.weapon));
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) == 0)
        {
            T6PlayerState ps = new();
            T6PlayerStateBridge.Load(mem, client, ps);
            T6PlayerStateWeaponBridge.Load(mem, client, ps);
            return T6BgWeaponsPs.GetViewmodelWeapon(WeaponDefs, ps);
        }
        uint locked = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
        return mem.U32(locked + (uint)(GL.gentity_t.s + GL.entityState_s.weapon));
    }

    // ===== G_GetWeaponHitLocationMultiplier(hitLoc, weapon) (server 0058ee80) =====
    // A bullet, projectile or grenade weapon with a definition: BG_GetWeaponHitLocationMultiplier; anything else: the base
    // table (g_fHitLocDamageMult[hitLoc], 0058eebe).
    internal float G_GetWeaponHitLocationMultiplier(int hitLoc, uint weapon)
    {
        T6WeaponVariantDef? variant = (weapon != 0 && (weapon & 0xff) != 0) ? WeaponDefs.VariantOrNull(weapon) : null;
        if (variant?.WeapDef is { } def && def.weapType is T6WeapType.WEAPTYPE_BULLET or T6WeapType.WEAPTYPE_PROJECTILE or T6WeapType.WEAPTYPE_GRENADE)
            return BG_GetWeaponHitLocationMultiplier(weapon, hitLoc);
        return HitLocDamageMult[hitLoc];
    }

    // ===== t6mp 008784f0: BG_GetWeaponHitLocationMultiplier(weapon, hitLoc) =====
    // The weapon's attachment uniques (008756a0, at most three): while the first unique of the variant exists, the first
    // attachment unique whose location table differs from the variant's first unique at this location supplies the value;
    // otherwise the weapon definition's table.
    float BG_GetWeaponHitLocationMultiplier(uint weapon, int hitLoc)
    {
        T6WeaponVariantDef variant = WeaponDefs.Variant(weapon);
        XMemory zone = Database.Memory;
        var uniques = T6BgWeapons.AttachmentUniques(WeaponDefs, weapon);
        T6WeaponAttachmentUnique? first = WeaponDefs.AttachmentUniqueOrNull(weapon, 0);
        if (first != null)
        {
            foreach (T6WeaponAttachmentUnique? unique in uniques)
            {
                if (unique == null)
                    break;
                float baseValue = zone.F32(first.locationDamageMultipliers + (uint)(hitLoc * 4));
                float value = zone.F32(unique.locationDamageMultipliers + (uint)(hitLoc * 4));
                if (baseValue != value)
                    return value;
            }
        }
        return zone.F32(variant.WeapDef!.locationDamageMultipliers + (uint)(hitLoc * 4));
    }

    // ===== t6mp 0059dd70: G_MeansOfDeathFromScriptParam(param) =====
    // The parameter is a constant string naming a means of death; any other is the parameter error
    // `Unknown means of death "%s"` and MOD_UNKNOWN.
    internal int G_MeansOfDeathFromScriptParam(uint param)
    {
        ushort name = (ushort)GscVm.Scr_GetConstString(inst, param);                            // 0059dd78 004c8ba0
        for (int mod = 0; mod < Mod.Num; ++mod)
        {
            if (ModConst(mod) == name)
                return mod;
        }
        GscVm.Scr_ParamError(inst, param, $"Unknown means of death \"{S(sl.SL_ConvertToString(name))}\"\n");   // 0059ddb7 00645aa0
        return Mod.Unknown;
    }
}
