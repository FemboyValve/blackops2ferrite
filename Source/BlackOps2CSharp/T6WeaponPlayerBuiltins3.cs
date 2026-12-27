using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// More weapon builtins (t6mp handlers): getammocount, the fuel tank accessors, the inventory / stowed weapon getters
// and the weapon name queries. Same prologue and conventions as T6WeaponPlayerBuiltins.cs. Not ported here: the
// overheating accessors (isweaponoverheating 00821f90 / setweaponoverheating 008221e0: vehicle seat and turret state)
// and getweaponattachments (0084d7c0: the unlockable item table).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // t6mp 00677bd0 (localized text of a string reference): an empty, one-character or '^'-prefixed reference is the text
    // itself; else the LocalizeEntry asset of that name (DB_FindXAssetHeader 0x18 via 008975e0), its value; none: null.
    string? LocalizedText(string reference)
    {
        if (reference.Length < 2 || reference[0] == '^')
            return reference;
        uint header = Database.FindXAssetHeader(XAssetType.LocalizeEntry, reference);
        if (header == 0)
            return null;
        uint value = Database.Memory.U32(header);
        return value == 0 ? null : Database.Memory.CString(value);
    }

    // The common tail of the weapon name queries: a weapon string with no index is the Scr_ParamError of parameter 0
    // (WeaponParam's message), the lookup being G_GetWeaponForFullName.
    uint WeaponParamErrorIfNone() => WeaponParam(0);

    void RegisterPlayerWeaponBuiltins3()
    {
        // 00847fb0 getammocount(weapon) (PlayerCmd_GetAmmoCount 00577c60): clip + pool counts (0x00607410); no weapon is 0.
        Method(0x00847fb0, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            GscVm.Scr_AddInt(g.inst, weapon != 0 && (weapon & 0xff) != 0
                ? T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, weapon) + T6BgWeaponsAmmo.GetAmmoNotInClip(g.WeaponDefs, ps, weapon)
                : 0);
        });

        // 008260a0 setweaponammofuel(weapon, amount): a gas weapon (weapType 4) the player holds gets its tank time set,
        // clamped to 0..iTankLifeTime (+0x5c); a held-weapon miss is the error "Trying to give player ammo for weapon %s
        // that they are not holding"; anything else returns 0 (Scr_AddInt).
        Method(0x008260a0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            int amount = GscVm.Scr_GetInt(g.inst, 1);
            if (weapon == 0 || (weapon & 0xff) == 0 || g.WeaponDefs.Def(weapon).weapType != T6WeapType.WEAPTYPE_GAS)
            {
                GscVm.Scr_AddInt(g.inst, 0);
                return;
            }
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon);
            if (held is null)
            {
                GscVm.Scr_Error(g.inst, $"Trying to give player ammo for weapon {T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, weapon)} that they are not holding", false);
                return;
            }
            int max = g.WeaponDefs.Def(weapon).iTankLifeTime;
            held.FuelTankTime = amount < 0 ? 0 : amount > max ? max : amount;
        }));

        // 008263b0 getweaponammofuel(weapon): the tank time of a held gas weapon, else 0.
        Method(0x008263b0, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            var held = weapon != 0 && (weapon & 0xff) != 0 && g.WeaponDefs.Def(weapon).weapType == T6WeapType.WEAPTYPE_GAS
                ? T6BgWeaponsPs.GetHeldWeapon(ps, weapon)
                : null;
            GscVm.Scr_AddInt(g.inst, held?.FuelTankTime ?? 0);
        });

        // 00828f40 getinventoryweapon(): BG_GetWeaponName(ps.inventoryWeapon) (+0x570).
        Method(0x00828f40, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            g.AddString(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, ps.InventoryWeapon));
        });

        // 00849120 getstowedweapon(): the entity's client's stowed weapon (+0x1c4) when it has an index (not 0 / 0xff),
        // else "none"; an entity without a client is "none" (no error, 0057df30 only rejects a non-entity).
        Method(0x00849120, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            uint client = ent == 0 ? 0 : g.mem.U32(ent + GE.client);
            if (client != 0)
            {
                uint stowed = g.LoadPlayerState(ent).StowedWeapon;
                uint index = stowed & 0xff;
                if (index != 0 && index != 0xff)
                {
                    g.AddString(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, stowed));
                    return;
                }
            }
            g.AddString("none");
        });

        // 0084d8b0 weaponaltweaponname(weapon): the alt weapon's name (BG_GetAltWeapon 00436d70), else scr_const.none.
        Fn(0x0084d8b0, g =>
        {
            uint w = g.WeaponParamErrorIfNone();
            uint alt = T6BgWeapons.GetAltWeapon(g.WeaponDefs, w);
            if (alt == 0 || (alt & 0xff) == 0)
                GscVm.Scr_AddConstString(g.inst, g.scr_const["none"]);
            else
                g.AddString(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, alt));
        });

        // 0084d970 weapondualwieldweaponname(weapon): the dual wield partner's name when the weapon is dual wield
        // (006625b0) and has one (0047ed10), else scr_const.none.
        Fn(0x0084d970, g =>
        {
            uint w = g.WeaponParamErrorIfNone();
            if (!T6BgWeapons.IsDualWield(g.WeaponDefs, w))
            {
                GscVm.Scr_AddConstString(g.inst, g.scr_const["none"]);
                return;
            }
            uint dual = T6BgWeapons.GetDualWieldWeapon(g.WeaponDefs, w);
            if (dual == 0 || (dual & 0xff) == 0)
                GscVm.Scr_AddConstString(g.inst, g.scr_const["none"]);
            else
                g.AddString(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, dual));
        });

        // 0084d1e0 getweapondisplayname(weapon): "none" for no weapon; else the variant's display name (+0xc) localized
        // (00677bd0: the localize entry, or the reference itself when there is none).
        Fn(0x0084d1e0, g =>
        {
            uint w = g.G_GetWeaponForFullName(g.ParamString(0));
            if (w == 0 || (w & 0xff) == 0)
            {
                g.AddString("none");
                return;
            }
            string display = g.WeaponDefs.Variant(w).szDisplayName ?? "";
            g.AddString(g.LocalizedText(display) ?? display);
        });
    }
}

internal sealed partial class T6ServerGame
{
    // 0084d7c0 getweaponattachments(name [, exclude1 [, exclude2]]): an array of the reference names of the unlockable item's
    // attachments (006add30, n = 1 .. numAttachments - 1; the item by name 00401cf0) that are compatible (004eb5c0) with each
    // given exclude attachment (618240: attachment index by name; none is 0 = no filter).
    void RegisterWeaponAttachmentsBuiltin()
    {
        Fn(0x0084d7c0, g =>
        {
            var engine = T6.Content.LuiCod.LuiCodEngine.Current;
            ReadOnlySpan<byte> name = GscVm.Scr_GetString(g.inst, 0);
            int exclude1 = 0, exclude2 = 0;
            if (GscVm.Scr_GetNumParam(g.inst) > 1)
                exclude1 = engine.WeaponAttachments.BG_GetAttachmentIndex(GscVm.Scr_GetString(g.inst, 1), false);
            if (GscVm.Scr_GetNumParam(g.inst) > 2)
                exclude2 = engine.WeaponAttachments.BG_GetAttachmentIndex(GscVm.Scr_GetString(g.inst, 2), false);
            GscVm.Scr_MakeArray(g.inst);
            var unlockables = engine.Unlockables;
            int item = unlockables.BG_UnlockablesGetItemIndexFromName(name);
            int count = 0;
            if (item >= 0 && unlockables.BG_UnlockablesGetItemInfo(item, 0x006d7810) is var info and >= 0)
                count = unlockables.U8(info + T6.Content.LuiCod.BgUnlockables.item_numAttachments);
            for (int i = 1; i < count; ++i)
            {
                int attachment = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetItemAttachment(item, i);
                if (attachment == 0)
                    continue;
                if (exclude1 != 0 && !T6.Content.LuiCod.LuiCodFunctions.BG_AttachmentsCompatible_desc(exclude1, attachment))
                    continue;
                if (exclude2 != 0 && !T6.Content.LuiCod.LuiCodFunctions.BG_AttachmentsCompatible_desc(exclude2, attachment))
                    continue;
                byte[]? reference = T6.Content.LuiCod.LuiCodFunctions.BG_GetAttachmentField_desc(attachment, v => v.referenceName)
                    ?? throw Trap(0x005a1f40, "getweaponattachments: the attachment has no reference name (retail passes NULL on)");
                GscVm.Scr_AddString(g.inst, reference);
                GscVm.Scr_AddArray(g.inst);
            }
        });
    }
}

internal sealed partial class T6ServerGame
{
    // The weapon parameter of the damage getters (t6mp 00857b90 ..): no index is the parameter error "Invalid weapon name %s"
    // (an empty name: "Invalid weapon name").
    uint InvalidNameWeaponParam()
    {
        string name = ParamString(0);
        uint weapon = G_GetWeaponForFullName(name);
        if (weapon == 0 || (weapon & 0xff) == 0)
            GscVm.Scr_ParamError(inst, 0, name.Length != 0 ? $"Invalid weapon name {name}" : "Invalid weapon name");
        return weapon;
    }

    // A weapon with an index only (else 0), the tail of the is* queries.
    uint WeaponOrNoneIndexed() => G_GetWeaponForFullName(ParamString(0));

    void RegisterWeaponDamageBuiltins()
    {
        // 00857b90 getweaponmindamagerange(weapon): damageRange[5] (+0x410) * BG_GetDamageRangeScale (006c5cc0).
        Fn(0x00857b90, g =>
        {
            uint w = g.InvalidNameWeaponParam();
            GscVm.Scr_AddFloat(g.inst, g.WeaponDefs.Def(w).damageRange[5] * T6BgWeapons.GetDamageRangeScale(g.WeaponDefs, w));
        });
        // 00857c10 getweaponmaxdamagerange(weapon): damageRange[0] (+0x3fc) * the same scale.
        Fn(0x00857c10, g =>
        {
            uint w = g.InvalidNameWeaponParam();
            GscVm.Scr_AddFloat(g.inst, g.WeaponDefs.Def(w).damageRange[0] * T6BgWeapons.GetDamageRangeScale(g.WeaponDefs, w));
        });
        // 00857c90 getweaponmindamage(weapon): damage[5] (+0x3f8) as a float; 00857d10 getweaponmaxdamage: damage[0] (+0x3e4).
        Fn(0x00857c90, g => GscVm.Scr_AddFloat(g.inst, (float)g.WeaponDefs.Def(g.InvalidNameWeaponParam()).damage[5]));
        Fn(0x00857d10, g => GscVm.Scr_AddFloat(g.inst, (float)g.WeaponDefs.Def(g.InvalidNameWeaponParam()).damage[0]));
        // 00857d90 getweaponfusetime(weapon): fuseTime (+0x54c) as a float.
        Fn(0x00857d90, g => GscVm.Scr_AddFloat(g.inst, (float)g.WeaponDefs.Def(g.InvalidNameWeaponParam()).fuseTime));
        // 00857e10 getweaponexplosionradius(weapon): iExplosionRadius (+0x6ac) as an int.
        Fn(0x00857e10, g => GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(g.InvalidNameWeaponParam()).iExplosionRadius));
        // 00857e80 getweaponprojexplosionsound(weapon): projExplosionSound (+0x71c), the empty string when there is none.
        Fn(0x00857e80, g => g.AddString(g.WeaponDefs.Def(g.InvalidNameWeaponParam()).projExplosionSound ?? ""));

        // 00857f00 isweapondisallowedatmatchstart / 00857f50 isweaponspecificuse (offhandSlot 4) / 00857fa0 isweaponequipment
        // (offhandSlot 3): 1 for a weapon with an index whose def says so, else 0.
        Fn(0x00857f00, g => { uint w = g.WeaponOrNoneIndexed(); GscVm.Scr_AddInt(g.inst, w != 0 && (w & 0xff) != 0 && g.WeaponDefs.Def(w).bDisallowAtMatchStart ? 1 : 0); });
        Fn(0x00857f50, g => { uint w = g.WeaponOrNoneIndexed(); GscVm.Scr_AddInt(g.inst, w != 0 && (w & 0xff) != 0 && g.WeaponDefs.Def(w).offhandSlot == 4 ? 1 : 0); });
        Fn(0x00857fa0, g => { uint w = g.WeaponOrNoneIndexed(); GscVm.Scr_AddInt(g.inst, w != 0 && (w & 0xff) != 0 && g.WeaponDefs.Def(w).offhandSlot == 3 ? 1 : 0); });
        // 00857ff0 isweaponprimary(weapon): inventoryType == WEAPINVENTORY_PRIMARY (0); a weapon without an index returns NOTHING
        // (retail's early return pushes no value).
        Fn(0x00857ff0, g =>
        {
            uint w = g.WeaponOrNoneIndexed();
            if (w == 0 || (w & 0xff) == 0)
                return;
            GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(w).inventoryType == 0 ? 1 : 0);
        });
    }
}

internal sealed partial class T6ServerGame
{
    // The registered weapons 0 .. bg_numWeapons - 1 (t6mp 0326e990, an exclusive bound) whose def has the flag, as an array of
    // BG_GetWeaponName strings (getwatcherweapons 0084dad0: +0x653; getretrievableweapons 0084db50: +0x652).
    void WeaponNameArray(Func<T6WeaponDef, bool> test)
    {
        GscVm.Scr_MakeArray(inst);
        for (uint i = 0; i < (uint)WeaponDefs.LastParsedWeaponIndex; ++i)
        {
            if (!test(WeaponDefs.Def(i)))
                continue;
            AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, i));
            GscVm.Scr_AddArray(inst);
        }
    }

    // 0084dbf0 .. 0084dce0: the weapon is the int parameter 0 (its index byte); no weapon (0 / 0xff) is the empty string,
    // else the def's sound name.
    void WeaponSoundName(Func<T6WeaponDef, string?> field, uint address)
    {
        uint w = (uint)GscVm.Scr_GetInt(inst, 0) & 0xff;
        string text = "";
        if (w != 0 && w != 0xff)
            text = field(WeaponDefs.Def(w)) ?? throw Trap(address, "weapon sound query: the def's sound name is NULL (retail passes it on)");
        AddString(text);
    }

    void RegisterWeaponTableQueryBuiltins()
    {
        Fn(0x0084dad0, g => g.WeaponNameArray(d => d.bDieOnRespawn));   // getwatcherweapons
        Fn(0x0084db50, g => g.WeaponNameArray(d => d.bRetrievable));    // getretrievableweapons
        // 00848c70 precacheturret(name): only while the level initializes ("precacheTurret must be called before any wait
        // statements in the level script"); G_GetWeaponForName registers the weapon; the result is not checked.
        Fn(0x00848c70, g =>
        {
            g.PrecacheAllowed("precacheTurret", "the level script");
            g.G_GetWeaponForFullName(g.ParamString(0));
        });
        // 0084dd30 isturretfiring(turret): an entity with turret info (+0x160); a non-turret entity is the script error
        // "entity type '%s' is not a turret" with its classname (004be5b0). The answer is 1 when the entity's
        // flag word +4 has 0x40 or its turret info's +4 (state) is set, else bit 2 of its turret info's flags (+8).
        Fn(0x0084dd30, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            if (g.mem.U32(ent + (uint)GL.gentity_t.pTurretInfo) == 0)
                GscVm.Scr_Error(g.inst, $"entity type '{g.ScriptStringForFormat(g.mem.U16(ent + GE.classname))}' is not a turret", false);
            bool firing = (g.mem.U8(ent + 4) & 0x40) != 0 || g.mem.U32(g.mem.U32(ent + (uint)GL.gentity_t.pTurretInfo) + 4) != 0;
            // 0084dd92: esi is the turret info there: bit 2 of TurretInfo.flags (startfiring / stopfiring).
            GscVm.Scr_AddInt(g.inst, firing || ((g.mem.U8(g.mem.U32(ent + (uint)GL.gentity_t.pTurretInfo) + 8) >> 2) & 1) != 0 ? 1 : 0);
        });
        Fn(0x0084dbf0, g => g.WeaponSoundName(d => d.fireSound, 0x0084dbf0));            // getweaponfiresound
        Fn(0x0084dc40, g => g.WeaponSoundName(d => d.fireSoundPlayer, 0x0084dc40));       // getweaponfiresoundplayer
        Fn(0x0084dc90, g => g.WeaponSoundName(d => d.pickupSound, 0x0084dc90));           // getweaponpickupsound
        Fn(0x0084dce0, g => g.WeaponSoundName(d => d.pickupSoundPlayer, 0x0084dce0));     // getweaponpickupsoundplayer
    }
}
