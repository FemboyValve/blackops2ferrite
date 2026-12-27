using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Weapon builtins the TDM scripts call (Docs/T6WeaponPort.md "Weapon builtins needed by TDM"), t6mp handlers, in table order.
// Same prologue conventions as T6WeaponPlayerBuiltins.cs. Server-side semantics cross-checked with the recovered ScrCmd_ /
// PlayerCmd_ sources where they exist.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>level_bgs.clientinfo[n].dobjDirty (+0x4d4): the client's model / attachments must be rebuilt.</summary>
    ref int ClientInfoDobjDirty(int clientNum) => ref mem.I32(ClientInfo(clientNum) + 0x4d4);

    /// <summary>Runs <paramref name="body"/> on the managed playerState of an entity's client, stored back afterwards.</summary>
    void WithEntityPs(uint ent, Action<T6PlayerState> body)
    {
        var ps = LoadPlayerState(ent);
        body(ps);
        StorePlayerState(ent, ps);
    }

    void RegisterTdmWeaponBuiltinsA()
    {
        // 00826470 anyammoforweaponmodes(weapon): 1 when the weapon's clip + pool ammo, plus the same of its alt weapon, is not 0.
        Method(0x00826470, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint w = g.WeaponParam(0);
            int total = T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, w) + T6BgWeaponsAmmo.GetAmmoNotInClip(g.WeaponDefs, ps, w);
            uint alt = T6BgWeapons.GetAltWeapon(g.WeaponDefs, w);
            if (alt != 0 && (alt & 0xff) != 0)
                total += T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, alt) + T6BgWeaponsAmmo.GetAmmoNotInClip(g.WeaponDefs, ps, alt);
            GscVm.Scr_AddInt(g.inst, total != 0 ? 1 : 0);
        });

        // 008490d0 clearstowedweapon(): a client's stowed weapon cleared, eFlags2 0x800 off, the dobj marked dirty.
        Method(0x008490d0, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            if (g.mem.U32(ent + GE.client) == 0)
                return;
            g.WithEntityPs(ent, ps =>
            {
                ps.StowedWeapon = 0;
                ps.EFlags2 &= 0xfffff7ffu;
            });
            g.ClientInfoDobjDirty(g.mem.I32(ent + GE.s_number)) = 1;
        });

        // 00849020 setstowedweapon(weapon): "" clears it; else the weapon, eFlags2 0x800 set while its clip is empty; the dobj
        // is marked dirty.
        Method(0x00849020, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            string name = g.ParamString(0);
            if (g.mem.U32(ent + GE.client) == 0)
                return;
            g.WithEntityPs(ent, ps =>
            {
                if (name.Length == 0)
                    ps.StowedWeapon = 0;
                else
                {
                    uint weapon = g.G_GetWeaponForFullName(name);
                    ps.StowedWeapon = weapon;
                    if (T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, weapon) == 0)
                        ps.EFlags2 |= 0x800;
                    else
                        ps.EFlags2 &= 0xfffff7ffu;
                }
            });
            g.ClientInfoDobjDirty(g.mem.I32(ent + GE.s_number)) = 1;
        });

        // 00484fd0 getcurrentoffhand(): the offhand weapon's name while playing, else "none".
        Method(0x00484fd0, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            uint client = g.mem.U32(ent + GE.client);
            var ps = g.LoadPlayerState(ent);
            uint index = ps.OffHandWeaponData & 0xff;
            if (g.mem.I32(client + (uint)(GL.gclient_t.sess + GL.clientSession_t.sessionState)) == 0 && index != 0 && index != 0xff)
                g.AddString(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, ps.OffHandWeaponData));
            else
                g.AddString("none");
        });

        // 005f44b0 getcurrentweaponaltweapon(): the alt weapon of the current weapon (else of the selected one, sess.cmd.weapon),
        // its name, or "none".
        Method(0x005f44b0, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            var ps = g.LoadPlayerState(ent);
            uint current = ps.WeaponData;
            uint selected = g.SessCmdWeapon(ent);
            uint source;
            if (current != 0 && (current & 0xff) != 0 && (current & 0xff) != 0xff)
                source = current;
            else if (selected != 0 && (selected & 0xff) != 0 && (selected & 0xff) != 0xff)
                source = selected;
            else
            {
                g.AddString("none");
                return;
            }
            uint alt = T6BgWeapons.GetAltWeapon(g.WeaponDefs, source);
            g.AddString(alt != 0 && (alt & 0xff) != 0 ? T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, alt) : "none");
        });

        // 008524f0 getdroppedweapons(): the entities of level.droppedWeaponCue (32 handles; the number is entity + 1).
        Fn(0x008524f0, g =>
        {
            GscVm.Scr_MakeArray(g.inst);
            for (int i = 0; i < 32; ++i)
            {
                int number = g.mem.U16(T6GameMemory.Level(GL.level_locals_t.droppedWeaponCue + i * 4));
                if (number == 0)
                    continue;
                g.Scr_AddEntity(T6GameMemory.Ent(number - 1));
                GscVm.Scr_AddArray(g.inst);
            }
        });

        // Paired retail t6mp 00440440 / t6zm 00526e30: reserve / authored max ammo;
        // clip-only weapons use clip / clip size. This denominator deliberately does not
        // use BG_GetAmmoPlayerMax (shared pools/perks), and the result is not clamped.
        Method(0x00440440, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            float fraction = 1.0f;
            if (T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))
            {
                var def = g.WeaponDefs.Def(weapon);
                int capacity = def.bClipOnly
                    ? T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvarsLive(), weapon)
                    : def.ammoCountClipRelative
                        ? unchecked(T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvarsLive(), weapon) * def.iMaxAmmo)
                        : def.iMaxAmmo;
                if (capacity > 0)
                {
                    int ammo = def.bClipOnly
                        ? T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, weapon)
                        : T6BgWeaponsAmmo.GetAmmoNotInClip(g.WeaponDefs, ps, weapon);
                    fraction = ammo < 1 ? 0.0f : (float)ammo / (float)capacity;
                }
            }
            GscVm.Scr_AddFloat(g.inst, fraction);
        });

        // 004c0fe0 getfractionstartammo(weapon): the held weapon's clip ammo over its start ammo (1.0 for a weapon not held or
        // with a start ammo below 1, 0.0 for an empty clip).
        Method(0x004c0fe0, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint w = g.G_GetWeaponForFullName(g.ParamString(0));
            if (T6BgWeaponsPs.GetHeldWeapon(ps, w) is null)
            {
                GscVm.Scr_AddFloat(g.inst, 1.0f);
                return;
            }
            var def = g.WeaponDefs.Def(w);
            int start = def.ammoCountClipRelative ? T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvarsLive(), w) * def.iStartAmmo : def.iStartAmmo;
            if (start < 1)
            {
                GscVm.Scr_AddFloat(g.inst, 1.0f);
                return;
            }
            int clip = T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, w);
            GscVm.Scr_AddFloat(g.inst, clip < 1 ? 0.0f : (float)clip / (float)start);
        });

        // 00821d50 isswitchingweapons(): weaponstate 1..5.
        Method(0x00821d50, (g, entref) =>
        {
            int state = g.LoadPlayerState(g.PlayerOfEntref(entref)).Weaponstate;
            GscVm.Scr_AddInt(g.inst, state >= 1 && state <= 5 ? 1 : 0);
        });

        // 008257b0 isweaponviewonlylinked(): ps.linkFlags & 4.
        Method(0x008257b0, (g, entref) =>
            GscVm.Scr_AddInt(g.inst, (g.LoadPlayerState(g.PlayerOfEntref(entref)).LinkFlags & 4) != 0 ? 1 : 0));

        // 00858040 isweaponscopeoverlay(weapon): whether the weapon has an overlay reticle; a name without an index returns nothing.
        Fn(0x00858040, g =>
        {
            uint w = g.G_GetWeaponForFullName(g.ParamString(0));
            if (w == 0 || (w & 0xff) == 0)
                return;
            GscVm.Scr_AddInt(g.inst, T6BgWeapons.GetOverlayReticle(g.WeaponDefs, w) != 0 ? 1 : 0);
        });

        RegisterTdmWeaponBuiltinsB();
        RegisterTdmWeaponBuiltinsG();
        RegisterTdmWeaponBuiltinsF();
        RegisterTdmWeaponBuiltinsE();
        RegisterTdmWeaponBuiltinsD();
        RegisterTdmWeaponBuiltinsC();
    }
    // ===== batch B =====

    // t6mp 005f7bc0: the weapon's index is within bg_numWeapons and the player holds it.
    bool PlayerHoldsRegisteredWeapon(T6PlayerState ps, uint weapon) =>
        (weapon & 0xff) < (uint)WeaponDefs.LastParsedWeaponIndex + 1 && T6BgWeaponsPs.PlayerHasWeapon(ps, weapon);

    // t6mp 00695850: the weapon (or one of its attachments) disables switching away from its alt mode.
    bool AltWeaponDisableSwitchingAny(uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        if (WeaponDefs.Def(weapon).bAltWeaponDisableSwitching)
            return true;
        foreach (var attachment in T6BgWeapons.Attachments(WeaponDefs, weapon))
            if (attachment is { bAltWeaponDisableSwitching: true })
                return true;
        return false;
    }

    // A world model name of a weapon (def.worldModel[index], an XModel*; the model's first word is its name), or null.
    internal string? WorldModelName(uint weapon, int index)
    {
        // The loaded worldModel field already points at the 16 XModel* slots.
        // Retail accepts an unsigned byte here, but slots past the serialized array
        // cannot contain an authored model: treat them as absent for the caller's fallback.
        if ((uint)index >= 16)
            return null;
        uint models = WeaponDefs.Def(weapon).worldModel;
        if (models == 0)
            return null;
        var z = Database.Memory;
        uint model = z.U32(models + (uint)index * 4);
        if (model == 0)
            return null;
        uint name = z.U32(model); // XModel.name +0
        return name == 0 ? null : ZoneString(name);
    }

    void RegisterTdmWeaponBuiltinsB()
    {
        // 00822fb0 seteverhadweaponall(bool): every held weapon's "held before" flag set to the parameter.
        Method(0x00822fb0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
            T6BgWeaponsPs.SetEverHadAllPlayerHeldWeapons(ps, GscVm.Scr_GetInt(g.inst, 0) != 0)));

        // 00828fd0 setinventoryweapon(name): "" clears it; else the registered weapon index of the name
        // (BG_FindWeaponForName 005d8250: a base name, no attachments), the parameter error "Unknown weapon name "%s".\n" for none.
        Method(0x00828fd0, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            string name = g.ParamString(0);
            uint value = 0;
            if (name.Length != 0)
            {
                value = (uint)g.WeaponRegistry.FindWeaponForName(Encoding.Latin1.GetBytes(name));
                if (value == 0)
                {
                    GscVm.Scr_ParamError(g.inst, 0, $"Unknown weapon name \"{name}\".\n");
                    return;
                }
            }
            g.WithEntityPs(ent, ps => ps.InventoryWeapon = value);
        });

        // 00822f00 initialweaponraise(weapon): for a weapon the player holds, its "held before" flag is cleared, the player
        // switches to it immediately (822410) and PMF 0x400 is cleared.
        Method(0x00822f00, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            var ps = g.LoadPlayerState(ent);
            if (!g.PlayerHoldsRegisteredWeapon(ps, weapon))
                return;
            g.WithEntityPs(ent, p =>
            {
                var held = T6BgWeaponsPs.GetHeldWeapon(p, weapon);
                if (held != null)
                    held.HeldBefore = false;
            });
            g.Player_SwitchToWeapon(ent, true);
            g.WithEntityPs(ent, p => p.PmFlags &= 0xfffffbffu);
        });

        // 00431ad0 switchtooffhand(weapon): the parameter error "unknown weapon '%s'" for no weapon; a held weapon is sent to the
        // client as the command '\' (0x5c) + weapon, result 1; else 0.
        Method(0x00431ad0, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            string name = g.ParamString(0);
            uint weapon = g.G_GetWeaponForFullName(name);
            if (weapon == 0 || (weapon & 0xff) == 0)
                GscVm.Scr_ParamError(g.inst, 0, $"unknown weapon '{name}'");
            if (T6BgWeaponsPs.GetHeldWeapon(g.LoadPlayerState(ent), weapon) is null)
            {
                GscVm.Scr_AddInt(g.inst, 0);
                return;
            }
            g.SV_GameSendServerCommand(entref.entnum, 1, $"{(char)0x5c} {(int)weapon}");
            GscVm.Scr_AddInt(g.inst, 1);
        });

        // 008489e0 setweapon(weapon): sets the weapon of a non-player entity (entityState.weapon +0xe4); a player is the error
        // "Scr_SetWeapon: should not be used with players", an unknown weapon "SetWeapon called with unknown weapon name %s\n".
        Method(0x008489e0, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            if (g.mem.U16(ent + (uint)GL.entityState_s.eType) == 1)
            {
                GscVm.Scr_Error(g.inst, "Scr_SetWeapon: should not be used with players", false);
                return;
            }
            string name = g.ParamString(0);
            uint weapon = g.G_GetWeaponForFullName(name);
            if (weapon == 0 || (weapon & 0xff) == 0)
                GscVm.Scr_Error(g.inst, $"SetWeapon called with unknown weapon name {name}\n", false);
            g.mem.U32(ent + (uint)GL.entityState_s.weapon) = weapon;
        });

        // 00847e90 getweaponstowedmodel(weapon): 1 when the weapon has a second world model and is not of class 5 / 0xc.
        Fn(0x00847e90, g =>
        {
            uint w = g.G_GetWeaponForFullName(g.ParamString(0));
            if (w == 0 || (w & 0xff) == 0)
            {
                GscVm.Scr_AddInt(g.inst, 0);
                return;
            }
            var def = g.WeaponDefs.Def(w);
            bool has = g.WorldModelName(w, 1) is not null && def.weapClass != 5 && def.weapClass != 0xc;
            GscVm.Scr_AddInt(g.inst, has ? 1 : 0);
        });

        // 00847f00 getweaponmodel(weapon [, model index]): the name of the weapon's world model (the index only with exactly
        // two parameters, 0 when out of range or empty), "" for no weapon / no model.
        Fn(0x00847f00, g =>
        {
            uint w = g.G_GetWeaponForFullName(g.ParamString(0));
            if (w == 0 || (w & 0xff) == 0)
            {
                g.AddString("");
                return;
            }
            int index = 0;
            if (GscVm.Scr_GetNumParam(g.inst) == 2)
            {
                uint requested = (uint)GscVm.Scr_GetInt(g.inst, 1);
                index = requested <= 0xff && g.WorldModelName(w, (int)requested) is not null ? (int)requested : 0;
            }
            g.AddString(g.WorldModelName(w, index) ?? "");
        });

        // 0083d490 doesweaponreplacespawnweapon(spawnWeapon, weapon): the first weapon's alt weapon is the second one and it
        // (or one of its attachments) disables switching away from its alt mode.
        Fn(0x0083d490, g =>
        {
            uint w1 = g.G_GetWeaponForFullName(g.ParamString(0));
            if (w1 == 0 || (w1 & 0xff) == 0)
            {
                GscVm.Scr_AddInt(g.inst, 0);
                return;
            }
            uint w2 = g.G_GetWeaponForFullName(g.ParamString(1));
            bool replaces = w2 != 0 && (w2 & 0xff) != 0 && T6BgWeapons.GetAltWeapon(g.WeaponDefs, w1) == w2 && g.AltWeaponDisableSwitchingAny(w2);
            GscVm.Scr_AddInt(g.inst, replaces ? 1 : 0);
        });
    }
    // ===== batch C: the unlockable item table queries =====

    static T6.Content.LuiCod.BgUnlockables Unlockables => T6.Content.LuiCod.LuiCodEngine.Current.Unlockables;

    // t6mp 006b2fc0: the item index of a weapon: its base weapon's (iVariantCount < 0 names the base index) WeaponDef.itemIndex,
    // -1 for a weapon without a def.
    int ItemIndexOfWeapon(uint weapon)
    {
        uint index = weapon & 0xff;
        int count = WeaponDefs.Variant(index).iVariantCount;
        uint baseIndex = count < 0 ? ((((uint)-count) ^ index) & 0xff) ^ index : index;
        var variant = WeaponDefs.VariantOrNull(baseIndex & 0xff);
        return variant?.WeapDef is { } def ? def.itemIndex : -1;
    }

    // t6mp 0062c7f0 (BG_GetBaseWeaponItemIndex): the item index of a named weapon; 0 for none.
    int BaseWeaponItemIndex(string name)
    {
        uint weapon = G_GetWeaponForFullName(name);
        if (weapon == 0 || (weapon & 0xff) == 0)
            return 0;
        var variant = WeaponDefs.VariantOrNull(weapon);
        if (variant?.WeapDef is { } def && def.itemIndex != 0)
            return def.itemIndex;
        int count = WeaponDefs.Variant(weapon).iVariantCount;
        uint index = count < 0 ? ((((uint)-count) ^ (weapon & 0xff)) & 0xff) ^ (weapon & 0xff) : (weapon & 0xff);
        return ItemIndexOfWeapon(index);
    }

    static string? ItemColumn(int item, int column) =>
        Unlockables.BG_UnlockablesGetColStringForItemIndex(item, column) is { } s ? Encoding.Latin1.GetString(s) : null;

    void RegisterTdmWeaponBuiltinsC()
    {
        // 008542e0 getbaseweaponitemindex(name): the item index; -1 is the error "GetBaseWeaponItemIndex: invalid weapon %s passed."
        // (and the result 0).
        Fn(0x008542e0, g =>
        {
            string name = g.ParamString(0);
            int item = g.BaseWeaponItemIndex(name);
            if (item == -1)
            {
                GscVm.Scr_Error(g.inst, $"GetBaseWeaponItemIndex: invalid weapon {name} passed.", false);
                item = 0;
            }
            GscVm.Scr_AddInt(g.inst, item);
        });

        // 00854db0 getdefaultclassslot(class, slot): the reference of the default class's item in the slot (the slot's
        // default item when the class has none); an unknown class or slot is item 0.
        Fn(0x00854db0, g =>
        {
            string className = g.ParamString(0);
            ReadOnlySpan<byte> slotName = GscVm.Scr_GetString(g.inst, 1);
            int classIndex = -1;
            for (int i = 0; i < 15; ++i)
            {
                if (string.Equals(className, Encoding.Latin1.GetString(T6.Content.LuiCod.BgUnlockables.s_loadoutClassNames[i]), StringComparison.OrdinalIgnoreCase))
                {
                    classIndex = i;
                    break;
                }
            }
            int slot = T6.Content.LuiCod.BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(slotName);
            int item = 0;
            if (classIndex != -1 && slot != -1 && classIndex <= 14 && slot <= 0x2b)
            {
                item = Unlockables.DefaultClassLoadout(classIndex * 44 + slot);
                if (item == -1)
                    item = Unlockables.I16(T6.Content.LuiCod.BgUnlockables.defaultItemsOffset + slot * 2);
            }
            g.AddString(ItemColumn(item, 4) ?? throw Trap(0x0094a9c0, "getdefaultclassslot: the item has no reference string (retail passes NULL on)"));
        });

        // 00854d30 getitemattachment(item, n): the name of BG_UnlockablesGetItemAttachment(item, n) (s_attachmentNames 0104b860).
        Fn(0x00854d30, g =>
        {
            int item = GscVm.Scr_GetInt(g.inst, 0);
            int n = GscVm.Scr_GetInt(g.inst, 1);
            int attachment = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetItemAttachment(item, n);
            if (attachment < 0 || attachment >= 0x1e)
                throw Trap(0x004646c0, $"getitemattachment: attachment {attachment} has no name (retail passes NULL / reads outside s_attachmentNames)");
            g.AddString(Encoding.Latin1.GetString(T6.Content.LuiCod.BgWeaponAttachments.s_attachmentNames[attachment]));
        });

        // 00854260 getreffromitemindex(item): the item's reference string (column 4), "" when there is none.
        Fn(0x00854260, g =>
        {
            string? reference = ItemColumn(GscVm.Scr_GetInt(g.inst, 0), 4);
            g.AddString(string.IsNullOrEmpty(reference) ? "" : reference);
        });

        // 0084e010 isitemrestricted(reference): whether the gametype settings restrict the item of that reference.
        Fn(0x0084e010, g =>
        {
            int item = Unlockables.BG_UnlockablesGetItemIndexFromRef(GscVm.Scr_GetString(g.inst, 0));
            GscVm.Scr_AddInt(g.inst, g.env_.GametypeSettings.Com_GametypeSettings_IsItemRestricted(item, false) ? 1 : 0);
        });
    }
    // ===== batch D: held weapon accessors =====

    void RegisterTdmWeaponBuiltinsD()
    {
        // 00829da0 setheldweaponmodel(index): the current weapon's held model variant (0..15; one the weapon has no gun model for
        // is 0). The error "SetHeldWeaponModel called with an invalid model variant: %i, valid is 0-15".
        Method(0x00829da0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, ps.WeaponData)
                ?? throw Trap(0x00829e05, "setheldweaponmodel: the current weapon is not held (retail writes through NULL)");
            int variant = GscVm.Scr_GetInt(g.inst, 0);
            if (variant < 0 || variant >= 16)
                GscVm.Scr_Error(g.inst, $"SetHeldWeaponModel called with an invalid model variant: {variant}, valid is 0-15", false);
            held.Model = g.WeaponDefs.HasGunModel(ps.WeaponData, variant) ? (byte)variant : (byte)0;
        }));

        // 00466800 setblockweaponpickup(weapon, bool): the held weapon's pickup block flag; "Cannot set blocked weapon pickup, player
        // does not have %s" when it is not held.
        Method(0x00466800, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            string name = g.ParamString(0);
            uint weapon = g.G_GetWeaponForFullName(name);
            bool block = GscVm.Scr_GetInt(g.inst, 1) != 0;
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon);
            if (held is null)
            {
                GscVm.Scr_Error(g.inst, $"Cannot set blocked weapon pickup, player does not have {name}", false);
                return;
            }
            held.BlockWeaponPickup = block;
        }));

        // 00822580 setweaponheatpercent(weapon, percent): the held weapon's heat; nothing when it is not held.
        Method(0x00822580, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon);
            float percent = (float)GscVm.Scr_GetFloat(g.inst, 1);
            if (held is not null)
                held.HeatPercent = percent;
        }));

        // 00844490 refreshshieldattachment(): refresh carried/stowed shield model and own the returned tag string.
        Method(0x00844490, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_Error(g.inst, "This function only supports player entities.", false);
            uint tag = g.G_RefreshRiotshieldAttach(ent);
            uint client = g.mem.U32(ent + GE.client);
            g.sl.Scr_SetString(ref g.mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.attachShieldTagName)), tag);
        });
        // 00844570 -> 00844500: clear carried-shield state and its owned tag
        // BEFORE DetachCmd parses arguments or reports an attachment failure.
        Method(0x00844570, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            uint client = g.mem.U32(ent + GE.client);
            if (client == 0)
                GscVm.Scr_Error(g.inst, "This function only supports player entities.", false);
            g.mem.U32(client + GL.playerState_s.otherFlags) &= ~0x80u;
            g.sl.Scr_SetString(ref g.mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.attachShieldTagName)), 0);
            string model = g.ParamString(0);
            uint tag = GscVm.Scr_GetNumParam(g.inst) < 2 ? g.EmptyScrConst
                : GscVm.Scr_GetConstLowercaseString(g.inst, 1);
            if (!g.G_EntDetach(ent, model, tag))
                GscVm.Scr_Error(g.inst, $"failed to detach model '{model}' from tag '{S(g.sl.SL_ConvertToString(tag))}'", false);
        });
    }
    // ===== batch E: small player state queries =====

    void RegisterTdmWeaponBuiltinsE()
    {
        // 00821ea0 isthrowinggrenade(): the weapon state is one of the grenade throw states (0x16 .. 0x1d).
        Method(0x00821ea0, (g, entref) =>
        {
            int state = g.LoadPlayerState(g.PlayerOfEntref(entref)).Weaponstate;
            GscVm.Scr_AddInt(g.inst, state >= 0x16 && state <= 0x1d ? 1 : 0);
        });

        // 006bf340 dualgrenadesactive(): sets eFlags2 0x100 (the name is retail's; nothing is returned).
        Method(0x006bf340, (g, entref) => g.WithPlayerPs(entref, (ent, ps) => ps.EFlags2 |= 0x100));

        // 0084d5e0 getweaponoptic(weapon): the name of the weapon's optic attachment (attachment point 1) while the player is fully
        // aiming down the sights (ps.fWeaponPosFrac == 1.0), else "".
        Method(0x0084d5e0, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint weapon = g.WeaponParam(0);
            string result = "";
            if (weapon != 0 && (weapon & 0xff) != 0 && T6BgWeapons.NumAttachments(weapon) > 0)
            {
                var table = T6.Content.LuiCod.LuiCodEngine.Current.WeaponAttachments;
                for (int i = 1; i < 0x1e; ++i)
                {
                    if (T6BgWeapons.WeaponHasAttachment(g.WeaponDefs, weapon, i) &&
                        table.BG_GetAttachmentPointIndexFromAttachment(i) == 1 && ps.FWeaponPosFrac == 1.0f)
                    {
                        result = Encoding.Latin1.GetString(T6.Content.LuiCod.BgWeaponAttachments.s_attachmentNames[i]);
                        break;
                    }
                }
            }
            g.AddString(result);
        });
    }
    // ===== batch F: the weapon lock-on flags (ps.weapLockFlags +0x53c, ps.weapLockedEntnum +0x540) =====

    // t6mp 004153f0: the registered target's attack-profile bit, not merely
    // membership. Paired bytes 00415427..00415430 load record.flags & 1.
    bool EntityIsScriptTarget(uint ent)
    {
        int index = TargetIndex(ent);
        return index >= 0 && (targetRegistry[index].Flags & 1) != 0;
    }

    void RegisterTdmWeaponBuiltinsF()
    {
        // 00414870 weaponlockfinalize(target): locked (flags1|2) on the entity's
        // number, with bit4 for its registered top-attack profile, otherwise bit8.
        Method(0x00414870, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            uint target = g.Scr_GetEntity(0);
            g.WithEntityPs(ent, ps =>
            {
                ps.WeapLockFlags |= 1;
                ps.WeapLockFlags |= 2;
                ps.WeapLockedEntnum = g.mem.I32(target + GE.s_number);
                ps.WeapLockFlags |= g.EntityIsScriptTarget(target) ? 4 : 8;
            });
        });

        // 006e07f0 weaponlockfree(): flags 1 and 2 off, the locked entity none (0x3ff), flags 4 and 8 off.
        Method(0x006e07f0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            ps.WeapLockFlags &= ~1;
            ps.WeapLockFlags &= ~2;
            ps.WeapLockedEntnum = 0x3ff;
            ps.WeapLockFlags &= ~4;
            ps.WeapLockFlags &= ~8;
        }));

        // 006a8780 weaponlocknoclearance(bool): flag 0x20.  004672d0 weaponlocktargettooclose(bool): flag 0x10.
        Method(0x006a8780, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                ps.WeapLockFlags |= 0x20;
            else
                ps.WeapLockFlags &= ~0x20;
        }));
        Method(0x004672d0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                ps.WeapLockFlags |= 0x10;
            else
                ps.WeapLockFlags &= ~0x10;
        }));
    }
    // ===== batch G: the class loadout weapon builtins =====

    // ===== t6mp 004a0b00 / 00699480: the weapon option's sub index / group =====
    // index in [0, sum of s_weaponOptionGroupCounts) and a valid table entry: the entry's subOptionIndex (+2, -1 otherwise) /
    // weaponOptionGroup (+4, 6 otherwise).
    static bool WeaponOptionValid(int index)
    {
        var table = T6.Content.LuiCod.LuiCodEngine.Current.WeaponAttachments;
        if (index < 0 || index >= table.s_weaponOptionGroupCounts.Sum() || index == -1)
            return false;
        if (index >= table.s_weaponTableWeaponOptions.Length)
            throw Trap(0x004a0b38, $"the weapon option {index} is past s_weaponTableWeaponOptions");
        return table.s_weaponTableWeaponOptions[index].isValid;
    }

    static int WeaponOptionSubIndex(int index) =>
        WeaponOptionValid(index) ? T6.Content.LuiCod.LuiCodEngine.Current.WeaponAttachments.s_weaponTableWeaponOptions[index].subOptionIndex : -1;

    static int WeaponOptionGroup(int index) =>
        WeaponOptionValid(index) ? T6.Content.LuiCod.LuiCodEngine.Current.WeaponAttachments.s_weaponTableWeaponOptions[index].weaponOptionGroup : 6;

    // The value one option slot of a class contributes (t6mp 008213da..0082143b and its repeats): the option's sub index, 0 for none,
    // and 1 for an option of group 1 or 2.
    static int WeaponOptionValue(int option)
    {
        int sub = WeaponOptionSubIndex(option);
        if (sub == -1)
            return 0;
        int group = WeaponOptionGroup(option);
        return group == 1 || group == 2 ? 1 : sub;
    }

    // ===== t6mp 005d8250 .. 00854390: the weapon of a class slot (shared by getloadoutweapon's string building) =====
    void RegisterTdmWeaponBuiltinsG()
    {
        // 008546c0 getloadoutweapon(class, slot) (GScr_GetLoadoutWeapon, server 005e3c10): the weapon name of the class's primary /
        // secondary: its item reference + "_mp" with the attachments of the class (the loadout slots after it) joined by "_" (or by
        // "+" for a weapon that has attachments of its own, through the weapon registry), "weapon_null_mp" for no weapon, a locked or
        // restricted item or an overkill primary without its bonus card.
        Method(0x008546c0, (g, entref) => g.GetLoadoutWeapon(entref));

        // 00821330 calcweaponoptions(camo, lens, reticle, tag, emblem) or calcweaponoptions(class slot, 0 primary | 1 secondary |
        // 2 melee): the weapon options bit field: the client number + 1 in bits 15..19, the camo in 0..6, the reticle (lens) in 7..12,
        // the tag in bit 13 and the emblem in bit 14.
        Method(0x00821330, (g, entref) => g.CalcWeaponOptions(entref));

        // 005f6550 setoffhandprimaryclass(weapon): the offhand primary class of an offhand slot 1 weapon:
        // class 1 (frag) sets offhandPrimary = 0 and returns "frag"; class 4 (gear) sets 1 and returns "gear".
        Method(0x005f6550, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            uint client = g.mem.U32(ent + GE.client);
            if (client == 0)
            {
                GscVm.Scr_Error(g.inst, $"entity {entref.entnum} is not a player", false);
                return;
            }
            string name = g.ParamString(0);
            uint index = (uint)g.WeaponRegistry.FindWeaponForName(Encoding.Latin1.GetBytes(name));
            var def = g.WeaponDefs.Def(index);
            if (def.offhandSlot != 1)
                return;
            if (def.offhandClass == 1)
            {
                g.mem.I32(client + GL.playerState_s.offhandPrimary) = 0;
                g.AddString("frag");
            }
            else if (def.offhandClass == 4)
            {
                g.mem.I32(client + GL.playerState_s.offhandPrimary) = 1;
                g.AddString("gear");
            }
            else
                GscVm.Scr_Error(g.inst, "Invalid class to set Primary offhand to.\n", false);
        });

        // 00534860 setoffhandsecondaryclass(weapon): the offhand secondary class of an offhand slot 2 weapon: class 2 is 0, class 3 is 1.
        Method(0x00534860, (g, entref) =>
        {
            uint ent = g.EntityOfEntref(entref);
            string name = g.ParamString(0);
            uint index = (uint)g.WeaponRegistry.FindWeaponForName(Encoding.Latin1.GetBytes(name));
            var def = g.WeaponDefs.Def(index);
            if (def.offhandSlot != 2)
                return;
            if (def.offhandClass == 2)
                g.mem.I32(g.mem.U32(ent + GE.client) + GL.playerState_s.offhandSecondary) = 0;
            else if (def.offhandClass == 3)
                g.mem.I32(g.mem.U32(ent + GE.client) + GL.playerState_s.offhandSecondary) = 1;
            else
                GscVm.Scr_Error(g.inst, "Invalid class to set Secondary offhand to.\n", false);
        });
    }

    void GetLoadoutWeapon(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_Error(inst, "GetLoadoutWeapon: entity must be a player entity", false);
        int cls = GscVm.Scr_GetInt(inst, 0);
        string slotName = Encoding.Latin1.GetString(GscVm.Scr_GetString(inst, 1));
        AddString(LoadoutWeaponName(ent, cls, slotName));
    }

    /// <summary>getloadoutweapon's weapon name for a player entity (no script state: the builtin and the view model prefetch).</summary>
    internal string LoadoutWeaponName(uint ent, int cls, string slotName)
    {
        BgCacRoot root = SV_GetClassLoadoutRoot(ent, cls);                                      // 00854719 00468ff0
        int slot = T6.Content.LuiCod.BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(Encoding.Latin1.GetBytes(slotName));   // 0085471f 0043a930
        int clientNum = mem.I32(ent + GE.s_number);
        int item = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, slot);   // 00854733 004176f0
        if (cls < PresetClassFirst && slot != 0x1c && slot != 0x21 && IsItemLockedForClient(clientNum, item))
            item = -1;                                                                          // 00854741..0085475d
        T6.Content.LuiCod.BgUnlockables items = T6.Content.LuiCod.LuiCodEngine.Current.Unlockables;
        byte[]? reference = item != -1 ? items.BG_UnlockablesGetColStringForItemIndex(item, 4) : null;   // 00854777 00467b90
        string? referenceName = reference is null ? null : Encoding.Latin1.GetString(reference, 0, Array.IndexOf(reference, (byte)0) is var z and >= 0 ? z : reference.Length);
        bool overkillBlocked = false;
        if (slot == 10 && ItemLoadoutSlot(item) == 0)                                           // 00854788..008547b5
        {
            int overkill = items.BG_UnlockablesGetItemIndexFromRef("bonuscard_overkill"u8);
            if (!BonusCardUsable(overkill, clientNum, cls, 2))
                overkillBlocked = true;
        }
        if (referenceName is null || !ItemIsPrimaryOrSecondary(item) || overkillBlocked)
        {
            return "weapon_null_mp";                                                            // 00854a4b
        }
        bool hasAttachments = false;
        uint weapon = G_GetWeaponForFullName($"{referenceName}_mp");                            // 008547f6 006f80f0
        if (weapon != 0 && (weapon & 0xff) != 0 && Database.Memory.U32(WeaponDefs.Variant(weapon).attachments) != 0)   // 0085480a 004cbe90
            hasAttachments = true;
        bool primary = slot == 0;
        int count = primary ? 3 : 2;                                                            // 0085482f
        int gunfighter = items.BG_UnlockablesGetItemIndexFromRef(Encoding.Latin1.GetBytes($"bonuscard_{slotName}_gunfighter"));   // 00854846 00636430
        if (!BonusCardUsable(gunfighter, clientNum, cls, primary ? 0 : 1))
            --count;                                                                            // 00854863
        int first = primary ? 1 : 11;                                                           // 0085486d..00854872
        string?[] names = new string?[3];
        int[] indexes = new int[3];
        bool doubleWield = false;
        for (int i = 0; i < count; ++i)
        {
            int loadoutItem = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, first + i);   // 00854897
            int attachment = T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetItemAttachment(item, loadoutItem);   // 008548a2 006add30
            if (attachment == 0 || T6.Content.LuiCod.LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_IsAttachmentRestricted(attachment, false))   // 008548b3 00457770
            {
                names[i] = null;
                indexes[i] = 0;
            }
            else
            {
                names[i] = attachment == 0x1e ? null : Encoding.Latin1.GetString(T6.Content.LuiCod.BgWeaponAttachments.s_attachmentNames[attachment]);   // 008548c0 004646c0
                indexes[i] = attachment;
                if (attachment == 4)
                {
                    hasAttachments = false;                                                     // 008548d5
                    doubleWield = true;
                }
            }
        }
        string separator = hasAttachments ? "+" : "_";
        var buffer = new StringBuilder(hasAttachments ? $"{referenceName}_mp" : referenceName);   // 00854934 0041aa60
        if (doubleWield)
        {
            buffer.Append(separator).Append(Encoding.Latin1.GetString(T6.Content.LuiCod.BgWeaponAttachments.s_attachmentNames[4]));   // 0085494f 005bbeb0
            for (int i = 0; i < count; ++i)
                if (indexes[i] != 4 && names[i] is not null)
                    buffer.Append(separator).Append(names[i]);
        }
        else
        {
            for (int i = 0; i < count; ++i)
                if (names[i] is not null)
                    buffer.Append(separator).Append(names[i]);
        }
        if (buffer.Length >= 0x400)
            buffer.Length = 0x3ff;
        if (!hasAttachments)
        {
            return $"{buffer}_mp";                                                              // 00854a26
        }
        uint full = G_GetWeaponForFullName(buffer.ToString());                                  // 008549e9
        full = T6BgWeaponsAttach.EnsureUniqueAttachments(WeaponDefs, WeaponDvarsLive(), full);   // 008549f7 00404380
        return T6BgWeaponsAttach.GetWeaponName(WeaponDefs, full);                               // 00854a0b 00458190
    }

    // ===== t6mp 006fa990: BG_UnlockablesIsPrimaryOrSecondaryFromIndex(item) =====
    // A valid, enabled item (flags 4 set, 1 clear) whose loadout slot is the primary (0) or the secondary (10) weapon.
    static bool ItemIsPrimaryOrSecondary(int item)
    {
        if (item == -1)
            return false;
        T6.Content.LuiCod.BgUnlockables items = T6.Content.LuiCod.LuiCodEngine.Current.Unlockables;
        int info = items.BG_UnlockablesGetItemInfo(item, 0x006fa990);
        if (info < 0)
            return false;
        int flags = items.U8(info + T6.Content.LuiCod.BgUnlockables.item_flags);
        if ((flags & 4) == 0 || (flags & 1) != 0)
            return false;
        int slot = items.I32(info + T6.Content.LuiCod.BgUnlockables.item_loadoutSlot);
        return slot == 0 || slot == 10;
    }

    void CalcWeaponOptions(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        uint options = (uint)((mem.I32(ent + GE.s_number) + 1) << 15) & 0xf8000;                // 00821386..00821394
        uint Set(uint bits, int shift, uint mask, int value) => bits ^ ((((uint)value << shift) ^ bits) & mask);
        if (GscVm.Scr_GetNumParam(inst) == 2)
        {
            int cls = GscVm.Scr_GetInt(inst, 0);
            BgCacRoot root = SV_GetClassLoadoutRoot(ent, cls);                                  // 008213b7 00468ff0
            int weaponKind = GscVm.Scr_GetInt(inst, 1);
            int ItemOf(int slot) => T6.Content.LuiCod.LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, slot);   // 004176f0
            if (weaponKind == 2)
            {
                options = Set(options, 0, 0x7f, WeaponOptionValue(ItemOf(0x14)));               // 008213cd..00821431
                GscVm.Scr_AddInt(inst, (int)options);
                return;
            }
            bool primary = weaponKind == 0;
            options = Set(options, 0, 0x7f, WeaponOptionValue(ItemOf(primary ? 4 : 14)));       // 0082144e
            options = Set(options, 7, 0x1f80, WeaponOptionValue(ItemOf(primary ? 5 : 15)));     // 0082149f
            options = Set(options, 13, 0x2000, WeaponOptionValue(ItemOf(primary ? 9 : 19)));    // 008214f8
            options = Set(options, 14, 0x4000, WeaponOptionValue(ItemOf(primary ? 8 : 18)));    // 00821551
            GscVm.Scr_AddInt(inst, (int)options);
            return;
        }
        uint count = GscVm.Scr_GetNumParam(inst);                                               // 008215cc 006bc560
        if (count <= 2)
            GscVm.Scr_Error(inst, "calcWeaponOptions takes 5 arguments: <camo> <lens> <reticle> <tag> <emblem>\n                     or 2 argument: <custom class slot> <primary weapon=0 | secondary weapon=1>", false);
        else
        {
            options = Set(options, 0, 0x7f, GscVm.Scr_GetInt(inst, 0));                         // 008215df
            if (count > 2)
            {
                options = Set(options, 7, 0x1f80, GscVm.Scr_GetInt(inst, 2));                   // 00821604
                if (count > 3)
                {
                    options = Set(options, 13, 0x2000, GscVm.Scr_GetInt(inst, 3));              // 00821628
                    if (count > 4)
                        options = Set(options, 14, 0x4000, GscVm.Scr_GetInt(inst, 4));          // 0082164c
                }
            }
        }
        GscVm.Scr_AddInt(inst, (int)options);                                                   // 00821682
    }
}
