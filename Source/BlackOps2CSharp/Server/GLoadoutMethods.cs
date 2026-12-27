using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4 / R3: the player methods of the loadout family (Docs/T6HudPort.md "R3: loadout"); the shared state and helpers
// are GLoadout.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00854a70: getloadoutperks(class) =====
    // An array of the perk names of the client's specialty slots 1..6 for the class: the slot's item (004176f0), -1 when a
    // custom class item is locked (not slots primarygrenadecount / specialgrenadecount, never reached for these). Slots
    // specialty4..6 are the perk-greed slots: they count only with the bonus card bonuscard_perk_<n>_greed (n =
    // (slot - 0x15) % 3 + 1) -- under tu12_validate_bonus_cards_on_server the card must be unlocked and active (card n + 2
    // of 005c0450), without it only a locked card refuses. An item's reference string (column 4) is split at '|' and each
    // part added to the array, for items that are valid and not flagged 1 (00530d30).
    void GetLoadoutPerks(scr_entref_t entref)
    {
        uint ent = PlayerEntityOfEntref(entref, "getloadoutperks");
        int cls = GscVm.Scr_GetInt(inst, 0);
        GscVm.Scr_MakeArray(inst);
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        int clientNum = mem.I32(ent + GE.s_number);
        for (int slot = SlotSpecialty1; slot <= SlotSpecialty6; ++slot)
        {
            BgCacRoot root = SV_GetClassLoadoutRoot(ent, cls);
            int item = LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, slot);
            if (cls < PresetClassFirst && slot != SlotPrimaryGrenadeCount && slot != SlotSpecialGrenadeCount
                && IsItemLockedForClient(clientNum, item))
                item = -1;
            if (slot >= SlotSpecialty1 + 3)
            {
                int greedNumber = (slot - SlotSpecialty1) % 3 + 1;
                int greed = items.BG_UnlockablesGetItemIndexFromRef(
                    Encoding.Latin1.GetBytes($"bonuscard_perk_{greedNumber}_greed"));
                if (DvarBool("tu12_validate_bonus_cards_on_server"))
                {
                    if (greed == -1 || IsItemLockedForClient(clientNum, greed))
                        continue;
                    if (!BonusCardActive(greedNumber + BonusCardOverkill, cls, clientCac_[clientNum].BonusCardsActive,
                            ClientCacInputs.ClassCount))
                        continue;
                }
                else if (greed != -1 && IsItemLockedForClient(clientNum, greed))
                {
                    continue;
                }
            }
            if (item == -1)
                continue;
            byte[]? name = items.BG_UnlockablesGetColStringForItemIndex(item, 4);
            if (name == null || !ItemIsUsableWithoutFlag1(item))
                continue;
            int length = Array.IndexOf(name, (byte)0);
            ReadOnlySpan<byte> text = name.AsSpan(0, Math.Min(length < 0 ? name.Length : length, 0x3ff));
            foreach (string part in Encoding.Latin1.GetString(text).Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                GscVm.Scr_AddString(inst, Encoding.Latin1.GetBytes(part));
                GscVm.Scr_AddArray(inst);
            }
        }
    }

    // ===== t6mp 00530d30: the item is valid (flag 4) and flag 1 is clear =====
    static bool ItemIsUsableWithoutFlag1(int item)
    {
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        if (item >= BgUnlockables.MAX_ITEMS || item < 0)
            return false;
        int flags = items.U8(BgUnlockables.ItemOffset(item) + BgUnlockables.item_flags);
        return (flags & 4) != 0 && (flags & 1) == 0;
    }

    // ===== t6mp 00854590: isbonuscardactive(card, class) =====
    // A test client answers 0 (00607480: client_t + 0x4028c == 1). Else card above 7 is the script error "AddBonusCardStat:
    // Invalid bonuscard.", class above 14 "AddBonusCardStat: Invalid loadoutClass."; a class above 10 answers 0; else the
    // client's bonus card table (005c0450).
    void IsBonusCardActiveMethod(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int clientNum = mem.I32(ent + GE.s_number);
        if (svs_clients[clientNum].bIsTestClient)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        int card = GscVm.Scr_GetInt(inst, 0);
        int cls = GscVm.Scr_GetInt(inst, 1);
        if ((uint)card > 7)
        {
            GscVm.Scr_Error(inst, "AddBonusCardStat: Invalid bonuscard.", false);
            return;
        }
        if ((uint)cls > 0xe)
        {
            GscVm.Scr_Error(inst, "AddBonusCardStat: Invalid loadoutClass.", false);
            return;
        }
        if (cls > 10)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        GscVm.Scr_AddInt(inst, BonusCardActive(card, cls, clientCac_[clientNum].BonusCardsActive, ClientCacInputs.ClassCount) ? 1 : 0);
    }

    // ===== t6mp 00854200: isitemlocked(item) (body 004430a0 with the last parameter 0) =====
    // Not exactly one parameter: the script error "isItemLocked: takes one parameter." (and the answer 1). The entity must
    // be a player ("isItemLocked: entity must be a player entity", answer 1). Item 0 or at/above 0x100, or the local client
    // not active (clientUIActives[0].flags bit 0, 004c9850): not locked. Else locked when the item's rank / prestige
    // requirement is not met (00481880 over the client's rank 0x5558 and prestige 0x555c).
    void IsItemLockedMethod(scr_entref_t entref)
    {
        if (GscVm.Scr_GetNumParam(inst) != 1)
        {
            GscVm.Scr_Error(inst, "isItemLocked: takes one parameter.", false);
            GscVm.Scr_AddInt(inst, 1);
            return;
        }
        int item = GscVm.Scr_GetInt(inst, 0);
        uint ent = EntityOfEntref(entref);
        if (ent != 0 && mem.U32(ent + GE.client) == 0)
        {
            GscVm.Scr_Error(inst, "isItemLocked: entity must be a player entity", false);
            GscVm.Scr_AddInt(inst, 1);
            return;
        }
        bool locked = false;
        if (item != 0 && item < BgUnlockables.MAX_ITEMS && (LuiCodEngine.Current.clientUIActiveFlags & 1) != 0)
        {
            uint client = mem.U32(ent + GE.client);
            locked = IsItemLockedByRank(mem.I32(client + GCH.Prestige), mem.I32(client + GCH.Rank), item);
        }
        GscVm.Scr_AddInt(inst, locked ? 1 : 0);
    }

    // ===== t6mp 00481880: IsItemLockedByRank(prestige, rank, item) =====
    // Not locked in game mode 6, in an offline game mode 2 / session mode 1, or in an online private game that is not game
    // mode 5. Otherwise: an item outside 0..0xff or not valid is locked; an item whose prestige requirement is negative is
    // open to prestige players; locked when its level requirement is above the rank or its prestige requirement above the
    // prestige.
    bool IsItemLockedByRank(int prestige, int rank, int item)
    {
        if (Com_GameMode_IsMode(6))
            return false;
        if (!Com_SessionMode_IsOnlineModeEnabled())
        {
            if (Com_GameMode_IsMode(2) || Com_SessionMode_IsMode(1))
                return false;
            if (Com_SessionMode_IsPrivateOnlineGame() && !Com_GameMode_IsMode(5))
                return false;
        }
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        int info = items.BG_UnlockablesGetItemInfo(item, 0x004818dd);
        if (item >= BgUnlockables.MAX_ITEMS || info < 0)
            return true;
        sbyte unlockPLevel = (sbyte)items.U8(info + BgUnlockables.item_unlockPLevel);
        if (unlockPLevel < 0 && prestige != 0)
            return false;
        sbyte unlockLevel = (sbyte)items.U8(info + BgUnlockables.item_unlockLevel);
        return unlockLevel > rank || unlockPLevel > prestige;
    }

    // ===== t6mp 008216a0: calcplayeroptions([class]) =====
    // A player entity (else the script error "entity %i is not a player"); with exactly one parameter the class's loadout
    // root is resolved (00468ff0, its result unused); the answer is the integer 0 either way.
    void CalcPlayerOptions(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (GscVm.Scr_GetNumParam(inst) == 1)
            _ = SV_GetClassLoadoutRoot(ent, GscVm.Scr_GetInt(inst, 0));
        GscVm.Scr_AddInt(inst, 0);
    }

    // ===== t6mp 00821750: setplayerrenderoptions(options) =====
    // client playerState.renderOptions (client + 0x1b0) = Scr_GetInt(0).
    void SetPlayerRenderOptions(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        int options = GscVm.Scr_GetInt(inst, 0);
        mem.I32(mem.U32(ent + GE.client) + GL.playerState_s.renderOptions) = options;
    }

    // ===== t6mp 00821870: nextplayerrenderoption(optionName, forward) =====
    // Dev tool of _dev_class. Two parameters (else "NextPlayerRenderOption takes 2 arguments: <optionName> <forward>"); the
    // step is +1 for forward == 1, else -1. camo (weapon options bits 0..6), meleecamo (the melee weapon's, 0..6), reticle
    // (bits 7..12), emblem (bit 14, stepped backwards), tag (bit 13, stepped backwards): the option is stepped up to 128
    // times until the weapon options table accepts it (00584350 over the weapon options system 01151150) and, when it
    // changed, applied (0067a790). emblem and tag then stamp bits 15..19 with clientNum + 1 when they are empty. The
    // weapon options system is the weapon agent's: both queries are loud traps.
    void NextPlayerRenderOption(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (GscVm.Scr_GetNumParam(inst) != 2)
        {
            GscVm.Scr_Error(inst, "NextPlayerRenderOption takes 2 arguments: <optionName> <forward>", false);
            return;
        }
        int step = GscVm.Scr_GetInt(inst, 1) == 1 ? 1 : -1;
        string name = Encoding.Latin1.GetString(GscVm.Scr_GetString(inst, 0));
        uint client = mem.U32(ent + GE.client);
        switch (name.ToLowerInvariant())
        {
            case "camo":
                StepWeaponOption(client, mem.U32(client + GL.playerState_s.weapon), 0x7f, step, 0);
                break;
            case "meleecamo":
                StepWeaponOption(client, mem.U32(client + GL.playerState_s.meleeWeapon), 0x7f, step, 0);
                break;
            case "reticle":
                StepWeaponOption(client, mem.U32(client + GL.playerState_s.weapon), 0x1f80, step, 7);
                break;
            case "emblem":
                StepWeaponOption(client, mem.U32(client + GL.playerState_s.weapon), 0x4000, -step, 14);
                StampOptionOwner(client, ent);
                break;
            case "tag":
                StepWeaponOption(client, mem.U32(client + GL.playerState_s.weapon), 0x2000, -step, 13);
                StampOptionOwner(client, ent);
                break;
            default:
                GscVm.Scr_Error(inst, $"NextPlayerRenderOption: Unknown option name: '{name}'", false);
                break;
        }
    }

    // The held weapon entry of a weapon (t6mp 004420e4: the 15 heldWeapons of the player state, 0x1c each, matched by
    // weapon; none -> NULL, which retail then dereferences: a loud trap).
    uint HeldWeaponEntry(uint client, uint weapon)
    {
        if (weapon != 0 && (weapon & 0xff) != 0)
        {
            for (int i = 0; i < 15; ++i)
            {
                uint entry = client + (uint)(GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size);
                if (mem.U32(entry + GL.PlayerHeldWeapon.weapon) == weapon)
                    return entry;
            }
        }
        throw Trap(0x004420e4, "NextPlayerRenderOption: the weapon is not among the held weapons (retail dereferences NULL)");
    }

    // One option field of a held weapon, stepped up to 128 times until the weapon options table accepts the value, and
    // applied when the field changed. camo / meleecamo: options + step; the others add (reticle) or subtract (emblem, tag:
    // the caller passes the negated step) the step at the field's shift to the options with the field cleared below it.
    void StepWeaponOption(uint client, uint weapon, uint mask, int step, int shift)
    {
        uint entry = HeldWeaponEntry(client, weapon);
        uint original = mem.U32(entry + GL.PlayerHeldWeapon.options);
        for (int tries = 0; tries < 0x80; ++tries)
        {
            uint options = mem.U32(entry + GL.PlayerHeldWeapon.options);
            uint stepped = shift == 0 ? options + (uint)step : (options & (uint.MaxValue << shift)) + (uint)(step << shift);
            mem.U32(entry + GL.PlayerHeldWeapon.options) = ((stepped ^ options) & mask) ^ options;
            if (WeaponOptionsAccepted(mem.U32(entry + GL.PlayerHeldWeapon.options), mem.U32(entry + GL.PlayerHeldWeapon.weapon)))
                break;
        }
        if (((mem.U32(entry + GL.PlayerHeldWeapon.options) ^ original) & mask) != 0)
            ApplyWeaponOptions(mem.U32(entry + GL.PlayerHeldWeapon.options), mem.U32(entry + GL.PlayerHeldWeapon.weapon));
    }

    // emblem / tag tail (t6mp 00821b9f): the owner field (bits 15..19) of the weapon's options takes clientNum + 1 when empty.
    void StampOptionOwner(uint client, uint ent)
    {
        uint entry = HeldWeaponEntry(client, mem.U32(client + GL.playerState_s.weapon));
        uint options = mem.U32(entry + GL.PlayerHeldWeapon.options);
        if ((options & 0xf8000) == 0)
            mem.U32(entry + GL.PlayerHeldWeapon.options) = (((uint)mem.I32(ent + GE.s_number) + 1) << 15 ^ options) & 0xf8000 ^ options;
    }

    T6ClientWeaponOptions? serverWeaponOptions_;

    T6ClientWeaponOptions ServerWeaponOptions()
    {
        if (serverWeaponOptions_ is null)
        {
            serverWeaponOptions_ = new T6ClientWeaponOptions();
            serverWeaponOptions_.Init(Database, isZombies: (env_.SessionModeState() & 0x10) != 0);
        }
        return serverWeaponOptions_;
    }

    // ===== t6mp 00584350 (-> 006b25a0; cg_weapon_options.cpp 004b4600 WeaponOptions::IsValidRenderOption) =====
    bool WeaponOptionsAccepted(uint options, uint weapon) =>
        ServerWeaponOptions().IsValidRenderOption(Database.Memory, WeaponDefs, options, weapon);

    // ===== t6mp 0067a790 (-> 0046a510; cg_weapon_options.cpp 004b4690 WeaponOptions::DisplayRenderOption) =====
    // Retail only formats and prints the active camo/reticle summary to the client console when valid; no game state changes.
    void ApplyWeaponOptions(uint options, uint weapon)
    {
        var opts = ServerWeaponOptions();
        if (!opts.IsValidRenderOption(Database.Memory, WeaponDefs, options, weapon))
            return;
        uint camo = options & 0x7fu;
        string camoDesc;
        if (camo == 0)
            camoDesc = "[no camo] ";
        else
        {
            var entry = opts.GetCamoLookup((int)camo);
            camoDesc = entry.Index < 0
                ? $"[camo: {camo} none] "
                : entry.IsMaterialCamo
                    ? $"[camo: {camo} material: {entry.Index}] "
                    : $"[camo: {camo} pattern: {entry.Index}] ";
        }
        uint reticle = (options >> 7) & 0x3fu;
        string reticleDesc = reticle == 0 ? "[reticle none] " : $"[reticle {reticle}] ";
        _ = camoDesc + reticleDesc;
    }
}
