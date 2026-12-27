using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The weapon definition builtins of the GSC function table (t6mp handlers 0084ceb0..0084e080): queries over a weapon
// named by a string. Every one starts with the same parameter handling (below, WeaponParam) and then reads the
// WeaponDef through BG_GetWeaponDef / the BG accessors. Docs: projects/BlackOps2CSharp/Docs/T6WeaponPort.md.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The names the enum-valued weapon queries return (static tables of the t6mp image).</summary>
    internal static class WeaponNames
    {
        /// <summary>weapType_t names (t6mp 0104b964, read by 005d48f0).</summary>
        public static readonly string[] Type = ["bullet", "grenade", "projectile", "binoculars", "gas", "bomb", "mine", "melee", "riotshield"];

        /// <summary>weapClass_t names (t6mp 0104b988, read by 00660af0).</summary>
        public static readonly string[] Class =
            ["rifle", "mg", "smg", "spread", "pistol", "grenade", "rocketlauncher", "turret", "non-player", "gas", "item", "melee",
             "Killstreak Alt Stored Weapon", "pistol spread"];

        /// <summary>weapInventoryType_t names (t6mp 0104b9c0, read by 00556260).</summary>
        public static readonly string[] Inventory = ["primary", "offhand", "item", "altmode", "melee", "dwlefthand"];
    }

    /// <summary>The weapon dvars the BG code reads, current values (the registered defaults while a dvar is not registered).</summary>
    T6WeaponDvars WeaponDvars()
    {
        var d = new T6WeaponDvars();
        d.RefreshFrom(ReadWeaponDvar);
        return d;
    }

    // One weapon dvar by its registered type (T6WeaponDvars.Kinds): a Bool dvar read through the float accessor is a retail trap.
    double? ReadWeaponDvar(string name, char kind)
    {
        // Every pmove refreshes every weapon dvar: a registered dvar is looked up by name once (the dvar pool never
        // frees or replaces a record); one not registered yet is looked up each time, as before.
        if (!weaponDvarRecords_.TryGetValue(name, out var dvar))
        {
            dvar = Dvar(name);
            if (dvar is null)
                return null;
            weaponDvarRecords_.Add(name, dvar);
        }
        return kind switch
        {
            'b' => T6.Content.LuiCod.Dvars.Dvar_GetBool(dvar) ? 1.0 : 0.0,
            'i' => T6.Content.LuiCod.Dvars.Dvar_GetInt(dvar),
            'f' => T6.Content.LuiCod.Dvars.Dvar_GetFloat(dvar),
            _ => throw new InvalidOperationException($"weapon dvar {name}: unknown kind '{kind}'"),
        };
    }
    readonly Dictionary<string, T6.Content.LuiCod.Dvar> weaponDvarRecords_ = new(StringComparer.Ordinal);

    T6LiveWeaponDvars? liveWeaponDvars_;

    /// <summary>
    /// The weapon dvars as one long-lived object over the live dvar system, for the pmove (T6PmoveHost.AttachWeapons takes a single
    /// instance for its lifetime): call <see cref="T6LiveWeaponDvars.Refresh"/> before running a command so the values are current.
    /// </summary>
    public T6LiveWeaponDvars LiveWeaponDvars => liveWeaponDvars_ ??= new T6LiveWeaponDvars(ReadWeaponDvar, () => Dvars.Version);

    // The weapon parameter every weapon builtin takes (t6mp 0084ceb0..): the string parameter (Scr_GetConstString,
    // 0054e990) through G_GetWeaponForName (006f80f0 = BG_GetWeaponForFullName with G_GetWeaponForName_Internal). A
    // weapon without an index is a script error on that parameter: "none" gets `Weapon name "%s" is not valid.\n`
    // (0xbefdb4), any other name `Unknown weapon name "%s": script may need to call PreCacheItem("%s") during level
    // init.\n` (0xc08e18).
    uint WeaponParam(uint index)
    {
        string name = ParamString(index);
        uint weapon = G_GetWeaponForFullName(name);
        if ((weapon & 0xff) == 0)
        {
            if (string.Equals(name, "none", StringComparison.OrdinalIgnoreCase))
                GscVm.Scr_ParamError(inst, index, $"Weapon name \"{name}\" is not valid.\n");
            else
                GscVm.Scr_ParamError(inst, index, $"Unknown weapon name \"{name}\": script may need to call PreCacheItem(\"{name}\") during level init.\n");
        }
        return weapon;
    }

    // The lenient parameter of the queries that answer for no weapon instead of raising (t6mp 0084d190, 0084de70,
    // 0084e040, ...): the weapon or 0.
    uint WeaponParamOrNone(uint index) => G_GetWeaponForFullName(ParamString(index));

    void AddString(string text) => GscVm.Scr_AddString(inst, Encoding.Latin1.GetBytes(text));

    void RegisterWeaponQueryBuiltins()
    {
        // 0084ceb0 weaponclipsize(weapon): BG_GetClipSize (00699c30).
        Fn(0x0084ceb0, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvars(), w)); });
        // 0084d3a0 weaponmaxammo(weapon): iMaxAmmo (+0x3cc), times the clip size for a clip-relative count (+0x3e1).
        Fn(0x0084d3a0, g =>
        {
            uint w = g.WeaponParam(0);
            var def = g.WeaponDefs.Def(w);
            int clip = def.ammoCountClipRelative ? T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvars(), w) : 1;
            GscVm.Scr_AddInt(g.inst, def.ammoCountClipRelative ? clip * def.iMaxAmmo : def.iMaxAmmo);
        });
        // 0084d2f0 weaponstartammo(weapon): the same with iStartAmmo (+0x3c8).
        Fn(0x0084d2f0, g =>
        {
            uint w = g.WeaponParam(0);
            var def = g.WeaponDefs.Def(w);
            int clip = def.ammoCountClipRelative ? T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvars(), w) : 1;
            GscVm.Scr_AddInt(g.inst, def.ammoCountClipRelative ? clip * def.iStartAmmo : def.iStartAmmo);
        });
        // 0084de70 weaponfiretime(weapon): BG_GetFireTime (005d24b0) * 0.001 as a float; no weapon is 0.
        Fn(0x0084de70, g =>
        {
            uint w = g.WeaponParamOrNone(0);
            GscVm.Scr_AddFloat(g.inst, (w & 0xff) == 0 ? 0.0f : (float)T6BgWeapons.GetFireTime(g.WeaponDefs, w) * 0.001f);
        });
        // 0084ded0 weaponreloadtime(weapon): BG_GetReloadAddTime (006390a0) * 0.001 as a float. Its error prologue is
        // the common one.
        Fn(0x0084ded0, g =>
        {
            uint w = g.WeaponParam(0);
            GscVm.Scr_AddFloat(g.inst, (float)T6BgWeapons.GetReloadAddTime(g.WeaponDefs, w) * 0.001f);
        });
        // 0084d110 weapontype(weapon): weapType_t's name (0104b964).
        Fn(0x0084d110, g => { uint w = g.WeaponParam(0); g.AddString(WeaponNames.Type[g.WeaponDefs.Def(w).weapType]); });
        // 0084d190 weaponclass(weapon): weapClass_t's name (0104b988); no weapon is "none" (no error).
        Fn(0x0084d190, g =>
        {
            uint w = g.WeaponParamOrNone(0);
            g.AddString((w & 0xff) == 0 ? "none" : WeaponNames.Class[g.WeaponDefs.Def(w).weapClass]);
        });
        // 0084d270 weaponinventorytype(weapon): weapInventoryType_t's name (0104b9c0).
        Fn(0x0084d270, g => { uint w = g.WeaponParam(0); g.AddString(WeaponNames.Inventory[g.WeaponDefs.Def(w).inventoryType]); });
        // 0084da50 weaponisdualwield(weapon): BG_IsDualWield (006625b0).
        Fn(0x0084da50, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, T6BgWeapons.IsDualWield(g.WeaponDefs, w) ? 1 : 0); });
        // 0084cfc0 weaponissemiauto(weapon): BG_GetFireType (00573df0) == WEAPON_FIRETYPE_FULLAUTO's successor 1.
        Fn(0x0084cfc0, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, T6BgWeapons.GetFireType(g.WeaponDefs, w) == 1 ? 1 : 0); });
        // 0084d040 weaponisboltaction(weapon): bBoltAction (+0x634).
        Fn(0x0084d040, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(w).bBoltAction ? 1 : 0); });
        // 0084cf40 weaponfuellife(weapon): iTankLifeTime (+0x5c).
        Fn(0x0084cf40, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(w).iTankLifeTime); });
        // 0084d240 weaponmountable(weapon): mountableWeapon (+0x578); no error check (a weapon of index 0 reads weapon 0).
        Fn(0x0084d240, g => GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(g.WeaponParamOrNone(0)).mountableWeapon ? 1 : 0));
        // 0084df90 weaponblocksprone(weapon): BG_WeaponBlocksProne (005ae770, blocksProne +0x694).
        Fn(0x0084df90, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(w).blocksProne ? 1 : 0); });
        // 0084e040 isweaponcliponly(weapon): bClipOnly (+0x645); no weapon is 0.
        Fn(0x0084e040, g =>
        {
            uint w = g.WeaponParamOrNone(0);
            GscVm.Scr_AddInt(g.inst, (w & 0xff) == 0 ? 0 : g.WeaponDefs.Def(w).bClipOnly ? 1 : 0);
        });
        // 0084e080 isweapondetonationtimed(weapon): timedDetonation (+0x73a); no weapon is 0.
        Fn(0x0084e080, g =>
        {
            uint w = g.WeaponParamOrNone(0);
            GscVm.Scr_AddInt(g.inst, (w & 0xff) == 0 ? 0 : g.WeaponDefs.Def(w).timedDetonation ? 1 : 0);
        });
        // 0084d0c0 weaponisgasweapon(weapon): weapType == WEAPTYPE_GAS (4); no weapon is 0.
        Fn(0x0084d0c0, g =>
        {
            uint w = g.WeaponParamOrNone(0);
            GscVm.Scr_AddInt(g.inst, (w & 0xff) != 0 && g.WeaponDefs.Def(w).weapType == T6WeapType.WEAPTYPE_GAS ? 1 : 0);
        });
        // 0084d700 weaponattachmentcount(weapon): the number of attachments on the Weapon (00491800 semantics, read
        // from the code: 0 / 1 / 2 / 3).
        Fn(0x0084d700, g => { uint w = g.WeaponParam(0); GscVm.Scr_AddInt(g.inst, T6BgWeapons.NumAttachments(w)); });
        // 0084dbd0 getweaponindexfromname(name): the weapon's index byte (G_GetWeaponForName & 0xff).
        Fn(0x0084dbd0, g => GscVm.Scr_AddInt(g.inst, (int)(g.WeaponParamOrNone(0) & 0xff)));
        // 0084d500 weaponhasattachment(weapon, attachment, ...): 1 when the weapon (with an index and attachments:
        // 00491800 > 0) has any of the named attachments (BG_WeaponHasAttachment 0054e8d0 with the attachment lookup
        // 00618240 of each parameter 1..n-1).
        Fn(0x0084d500, g =>
        {
            uint w = g.WeaponParam(0);
            int result = 0;
            if ((w & 0xff) != 0 && T6BgWeapons.NumAttachments(w) > 0)
            {
                var table = T6.Content.LuiCod.LuiCodEngine.Current.WeaponAttachments;
                for (uint i = 1; i < GscVm.Scr_GetNumParam(g.inst); ++i)
                {
                    int attachment = table.BG_GetAttachmentIndex(GscVm.Scr_GetString(g.inst, i), false);
                    if (T6BgWeapons.WeaponHasAttachment(g.WeaponDefs, w, attachment))
                    {
                        result = 1;
                        break;
                    }
                }
            }
            GscVm.Scr_AddInt(g.inst, result);
        });
    }
}
