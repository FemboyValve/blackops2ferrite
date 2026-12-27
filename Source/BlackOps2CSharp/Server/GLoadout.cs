using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4 / R3: the loadout (class / CAC) state of the server game and the player methods that read it -- getloadoutitem,
// getloadoutitemref, getloadoutperks, isbonuscardactive, isitemlocked, calcplayeroptions, setplayerrenderoptions,
// nextplayerrenderoption -- from the t6mp disassembly (Docs/T6HudPort.md "R3: loadout").
//
// Where a client's loadout comes from (t6mp 00468ff0, BG_GetClassLoadoutRoot): a preset class (10..14) of a custom game
// is a root over the gametype settings (0069d220: the settings buffer with s_cacLoadoutStates[team]); every other class
// is read from the client's own stats buffer (client_t + 0x40298) with the gamer profile's CAC DDL state (005da030:
// state 024dc7cc) in a system-link or local game (session mode 1 / game mode 2), and from the online stats roots
// (00475700) otherwise. The retail client SENDS that buffer to the server ("statresponse", 00708550); the port models
// the server's copy as ClientCacInputs.StatBuffer, filled by ReceiveClientStats (the live loop passes the host's gamer
// profile exe buffer for the local client, the transport carries a remote client's).
// ============================================================================

/// <summary>What the server keeps per client slot for the loadout builtins (the members of client_t they read).</summary>
internal sealed class ClientCacInputs
{
    /// <summary>client_t + 0x40298: the stats buffer the CAC DDL root reads (zero-filled until the client's arrives, as the
    /// zeroed client_t memory).</summary>
    public byte[] StatBuffer = [];

    /// <summary>client_t + 0x4c7b8: bonusCardActive[10], one bit per bonus card (0..7) per class, derived from the stats
    /// (00621de0: zeroed unless the session is an online game).</summary>
    public readonly byte[] BonusCardsActive = new byte[ClientCacInputs.ClassCount];

    /// <summary>client_t + 0x55d0: xPGroupMask, atoi of the userinfo key "xPGroupMask" (SV_UserinfoChanged 0061e660).</summary>
    public uint XpGroupMask;

    /// <summary>client_t + 0x55d4: the map pack flags, atoi of "availableMapPackFlags" (same function, under
    /// tu11_AddMapPackFlagsUserInfo and the server feature level 0056b8a0(12)).</summary>
    public uint MapPackFlags;

    /// <summary>client_t.statPacketsReceived == all 41 packets (SV_ReceiveStats 00708550 completes the upload): the server's stat readers and writers
    /// (SV_GetClient*Stat 006867f0.., SV_SetClientStat 006865f0) do nothing before that. Set by ReceiveClientStats.</summary>
    public bool StatsLoaded;

    /// <summary>client_t.modifiedStatBytes (0x1880 bytes = one bit per byte of the 0xc400 byte stats buffer), statsModified (+0x4e044) and
    /// statsSentIndex (+0x4e040): the stat bytes the server changed and has not sent to the client yet (SV_CacheClientStatChange 00686550,
    /// SV_AddModifiedStats 0069e030).</summary>
    public readonly uint[] ModifiedStatBits = new uint[0x1880 / 4];
    public bool StatsModified;

    /// <summary>client_t.unlockedAttachments[0x40]: per weapon item the attachment bits earned through gun levels (GScr_AddRankXP gun XP).</summary>
    public readonly uint[] UnlockedAttachments = new uint[0x40];
    public int StatsSentIndex;

    /// <summary>The stats upload starts over (SV_ReceiveStats 00708550: statsModified = 0, modifiedStatBytes zeroed, statsSentIndex = 0).</summary>
    public void ResetModifiedStats()
    {
        Array.Clear(ModifiedStatBits);
        StatsModified = false;
        StatsSentIndex = 0;
    }

    /// <summary>The tables hold ten classes (the 0xa count 005c0450 is called with).</summary>
    public const int ClassCount = 10;
}

internal sealed partial class T6ServerGame
{
    // ---- named values of the loadout code ----

    /// <summary>The first preset class of a custom game (classes 10..14, 005c0450 / 004176f0 / 00468ff0 test class - 10 &lt;= 4).</summary>
    const int PresetClassFirst = 10, PresetClassCount = 5;

    /// <summary>Loadout slots by their index in s_loadoutNames (BgUnlockables.s_loadoutNames).</summary>
    const int SlotSpecialty1 = 0x15, SlotSpecialty6 = 0x1a, SlotPrimaryGrenade = 0x1b, SlotPrimaryGrenadeCount = 0x1c,
        SlotSpecialGrenadeCount = 0x21;

    /// <summary>Bonus card indices (bit numbers in the per-class bonus card byte): the grenade cards 005c0450 is asked
    /// about by 00854480, and the perk greed cards (card = greed number + 2).</summary>
    const int BonusCardPrimaryGadget = 6, BonusCardSecondaryGadget = 7, BonusCardOverkill = 2, BonusCardCount = 8;

    readonly ClientCacInputs[] clientCac_ = [.. Enumerable.Range(0, T6GameMemory.MAX_CLIENTS).Select(_ => new ClientCacInputs())];

    /// <summary>The loadout inputs of a client slot.</summary>
    public ClientCacInputs ClientCac(int slot) => clientCac_[slot];

    // ===== t6mp 00708550 (the statresponse arm): the client's stats buffer reaches the server =====
    // The buffer is stored (client_t + 0x40298) and the tables derived from it are rebuilt: bonusCardActive
    // (00621de0, 10 bytes, memset 0 first; the derivation itself runs only in an online game).
    public void ReceiveClientStats(int slot, byte[] statBuffer)
    {
        ClientCacInputs cac = clientCac_[slot];
        cac.StatBuffer = statBuffer;
        cac.StatsLoaded = true;
        cac.ResetModifiedStats();
        BG_UnlockablesSetBonusCardBits(statBuffer, cac.BonusCardsActive);   // 00621de0
    }

    /// <summary>The size of an account stats image (0xc400, the "stats" upload's buffer).</summary>
    internal const int OnlineStatsSize = 0xc400;

    /// <summary>Whether the client stats buffers of this session are the account's stats (the CAC roots read the stats DDL) rather than the
    /// gamer profile's exe buffer: the else arm of Scr_GetCACRoot (005e3670: sSessionModeState &amp; 2 or sGameModeState &amp; 4 selects the profile).</summary>
    internal static bool ClientStatsAreAccountStats(uint sessionModeState, uint gameModeState)
        => (sessionModeState & 2) == 0 && (gameModeState & 4) == 0;

    /// <summary>The stats image a client of this process hands to the server (the host's own client; a remote client's upload): the account stats
    /// (the Live sign-in's buffer, LiveStatsLocal.cs) in an online game, else the gamer profile's exe buffer. NOT RETAIL: retail uploads the
    /// Demonware stats; the port's account stats are the local file.</summary>
    internal static byte[]? LocalClientStatsImage(uint sessionModeState, uint gameModeState, byte[]? profile)
        => ClientStatsAreAccountStats(sessionModeState, gameModeState) && LuiCodEngine.Current.liveStatsBuffer_notRetail is { } live ? live : profile;

    /// <summary>The CAC root of a client's stats buffer (the else arm of Scr_GetCACRoot 005e3670 / LiveStats_GetCACRoot 007e2500 [recomp]): the gamer
    /// profile's state in a system-link or local game; else the league (game mode bit 6), custom match (bit 1) or normal CacLoadouts state.</summary>
    BgCacRoot ClientStatsCacRoot(byte[] buffer)
    {
        LuiCodEngine e = LuiCodEngine.Current;
        uint sess = env_.SessionModeState(), mode = env_.GameModeState();
        if (!ClientStatsAreAccountStats(sess, mode))
            return new BgCacRoot(buffer, e.GamerProfile.exeProfileCACState);
        if ((mode & 0x40) != 0)
            return new BgCacRoot(buffer, e.s_statsLeagueCacLoadoutsState);
        return new BgCacRoot(buffer, (mode & 2) != 0 ? e.s_statsCustomMatchCacLoadoutsState : e.s_statsCacLoadoutsState);
    }

    // ===== recomp 0085a6c0 (t6mp 00621de0): BG_UnlockablesSetBonusCardBits(stats, bonusCardList) [recomp] =====
    // bonusCardList (10 bytes) is zeroed; in an online game (sSessionModeState bit 2 set, bits 3 and 4 clear) every class 0..9 reads its bonus card
    // slots 37..39 from the stats' CAC root; a purchased card (BG_UnlockablesIsItemPurchasedFromBuffer) whose reference names a bonus card sets
    // that card's bit when the class holds what the card needs (the per-card slot tests below).
    void BG_UnlockablesSetBonusCardBits(byte[]? stats, byte[] list)
    {
        if (stats is null)
            return;
        Array.Clear(list);
        uint sess = env_.SessionModeState();
        if ((sess & 4) == 0 || (sess & 0x18) != 0)
            return;
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        BgCacRoot root = ClientStatsCacRoot(stats);
        for (int cls = 0; cls < ClientCacInputs.ClassCount; ++cls)
        {
            for (int slot = 37; slot < 0x28; ++slot)
            {
                int Item(int s) => LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, s);
                int card = Item(slot);
                if (card == 0 || card == -1 || !LuiCodParty.BG_UnlockablesIsItemPurchasedFromBuffer_NotRetail(stats, card))
                    continue;
                byte[]? name = items.BG_UnlockablesGetColStringForItemIndex(card, 4);
                if (name is null)
                    continue;
                int bonusCard = BonusCardIndexFromName(name);
                bool active;
                switch (bonusCard)
                {
                    case 0: active = Item(1) != 0 && Item(2) != 0 && Item(3) != 0; break;
                    case 1: active = Item(0xb) != 0 && Item(0xc) != 0; break;
                    case 2:
                    {
                        int primary = Item(0), secondary = Item(10);
                        active = primary != 0 && secondary != 0 && ItemValidInGroupBelow(items, secondary, 5);
                        break;
                    }
                    case 3: active = Item(0x15) != 0 && Item(0x18) != 0; break;
                    case 4: active = Item(0x16) != 0 && Item(0x19) != 0; break;
                    case 5: active = Item(0x17) != 0 && Item(0x1a) != 0; break;
                    case 6: active = Item(0x1b) != 0 && Item(0x1c) > 1; break;
                    case 7:
                    {
                        int grenade = Item(0x1b), special = Item(0x20);
                        active = grenade != 0 && special != 0 && ItemSlotIfValid(items, grenade) == SlotSpecialGrenade;
                        break;
                    }
                    default: continue;
                }
                if (active)
                    list[cls] |= (byte)(1 << bonusCard);
            }
        }
    }

    // ===== recomp 00857ba0: BG_UnlockablesGetBonusCardIndexFromName: s_bonusCardNames compared case-insensitively; -1 when none =====
    static int BonusCardIndexFromName(byte[] name)
    {
        ReadOnlySpan<byte> n = name;
        int end = n.IndexOf((byte)0);
        if (end >= 0)
            n = n[..end];
        for (int i = 0; i < BonusCardCount; ++i)
            if (BgParse.I_stricmp(n, BgUnlockables.s_bonusCardNames[i]) == 0)
                return i;
        return -1;
    }

    // itemTable[item].isValid with group below a limit / the loadout slot of a valid item (the recomp reads the table entry directly; an index
    // outside the table is no valid item here).
    static bool ItemValidInGroupBelow(BgUnlockables items, int item, int limit)
        => (uint)item < BgUnlockables.MAX_ITEMS && items.ItemIsValid(BgUnlockables.ItemOffset(item))
            && items.I32(BgUnlockables.ItemOffset(item) + BgUnlockables.item_group) < limit;

    static int ItemSlotIfValid(BgUnlockables items, int item)
        => (uint)item < BgUnlockables.MAX_ITEMS && items.ItemIsValid(BgUnlockables.ItemOffset(item))
            ? items.I32(BgUnlockables.ItemOffset(item) + BgUnlockables.item_loadoutSlot) : -1;

    // ===== B9: the stats of a REMOTE client (the statresponse arm of SV_ReceiveStats 00708550 [recomp]) =====
    // Retail keeps one client_t.stats buffer per client (client + 0x40298, the packets of the "stats" upload assembled by SV_ReceiveStats)
    // and SV_GetClassLoadoutRoot (00468ff0) builds {that buffer, the process-wide CAC DDL state 024dc7cc} for ANY client: the state is only
    // the layout cursor of the profile DDL (identical for every client), the class data is the client's own buffer. The port's server read
    // the right buffer for the host's own client (ReceiveClientStats from the local link) but never stored a remote client's upload, so
    // every remote client played the zero buffer. A remote slot now gets (a) the default classes at connect and (b) its own upload when
    // SV_ReceiveStats completes it. The host's own client is untouched (T6LocalClientLink.CL_Connect keeps passing its profile).

    /// <summary>The default custom classes (BG_UnlockablesEquipDefaultClass 00424680 of class i + 10, the way the gametype settings reset
    /// their classes 00889af0) over a zero buffer: what a remote client plays until its stats arrive, and what a client without stats
    /// (a fake client, an all-zero upload) keeps. NOT RETAIL: retail's zeroed client_t has no classes until the upload; the port starts a
    /// remote client with the defaults so a round never begins with empty loadouts.</summary>
    internal void EquipRemoteClientDefaultClasses(int slot)
    {
        ClientCacInputs cac = clientCac_[slot];
        LuiCodEngine engine = LuiCodEngine.Current;
        cac.StatBuffer = new byte[ClientStatsAreAccountStats(env_.SessionModeState(), env_.GameModeState())
            ? OnlineStatsSize : engine.GamerProfile.exeSettings.Length];
        Array.Clear(cac.BonusCardsActive);
        cac.StatsLoaded = false;                            // retail: no stats until the upload completes
        cac.ResetModifiedStats();
        BgCacRoot root = ClientStatsCacRoot(cac.StatBuffer);
        for (int customClass = 0; customClass < PresetClassCount; ++customClass)
            engine.Unlockables.BG_UnlockablesEquipDefaultClass(root, customClass, customClass + PresetClassFirst, true);
    }

    /// <summary>The completed stats upload of remote slot <paramref name="slot"/> (T6NetServerHost.StatsReceived): stored as client_t + 0x40298
    /// (<see cref="ReceiveClientStats"/>). An all-zero image is "no stats" (a fake client uploads one; a real profile never is zero): the
    /// default classes stay. Returns whether the upload replaced the buffer.</summary>
    internal bool ReceiveRemoteClientStats(int slot, byte[] stats)
    {
        if ((uint)slot >= (uint)clientCac_.Length)
            return false;
        if (stats.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            return false;
        ReceiveClientStats(slot, (byte[])stats.Clone());
        return true;
    }

    // ===== t6mp 0040ca80: Live_IsOnlineModeEnabled =====
    // sSessionModeState bit 2 set and bit 3 clear.
    bool Com_SessionMode_IsOnlineModeEnabled()
    {
        uint state = env_.SessionModeState();
        return (state & 4) != 0 && (state & 8) == 0;
    }

    // ===== t6mp 006298f0: the content pack number of an item =====
    // Index below 0x100 and not -1, flag 4 (valid) set: info +0xe; else 0.
    static int ItemContentPack(int item)
    {
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        int info = items.BG_UnlockablesGetItemInfo(item, 0x006298f0);
        return info < 0 ? 0 : items.U8(info + BgUnlockables.item_dlcIndex);
    }

    // ===== t6mp 00854390: IsItemLockedForClient(clientNum, item) =====
    // Restricted by the gametype settings (005693c0, useDefault 0) -> locked. Else, with tu11_AddMapPackFlagsUserInfo:
    // an item with a content pack (006298f0) that is not among the client's map pack flags (client + 0x55d4 against
    // knownContentPackData[pack].pack, 00671690) is locked unless the client's xPGroupMask (+0x55d0) has bit 0x8000.
    bool IsItemLockedForClient(int clientNum, int item)
    {
        if (LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_IsItemRestricted(item, false))
            return true;
        if (!DvarBool("tu11_AddMapPackFlagsUserInfo"))
            return false;
        int pack = ItemContentPack(item);
        if (pack == 0)
            return false;
        ClientCacInputs cac = clientCac_[clientNum];
        uint packBit = (uint)LuiCodParty.s_knownContentPackData[pack].Pack;
        if ((cac.MapPackFlags & packBit) != 0)
            return false;
        return (cac.XpGroupMask & 0x8000) == 0;
    }

    // ===== t6mp 005c0450: BG_IsBonusCardActive(card, class, table, count) =====
    // class &lt; 10 and &lt; count, card &lt; 8: bit `card` of table[class].
    static bool BonusCardActive(int card, int cls, byte[] table, int count)
    {
        if (cls >= PresetClassFirst || cls >= count)
            return false;
        if (card >= BonusCardCount)
            return false;
        return (table[cls] & (1 << card)) != 0;
    }

    // ===== t6mp 00854400: LoadoutBonusCardUsable(item, clientNum, class, card) =====
    // With tu12_validate_bonus_cards_on_server: the item must exist, not be locked, and the card be active for the class
    // in the client's bonus card table (005c0450 over client + 0x4c7b8). Without: only a locked item refuses.
    bool BonusCardUsable(int item, int clientNum, int cls, int card)
    {
        if (DvarBool("tu12_validate_bonus_cards_on_server"))
        {
            if (item == -1)
                return false;
            if (IsItemLockedForClient(clientNum, item))
                return false;
            return BonusCardActive(card, cls, clientCac_[clientNum].BonusCardsActive, ClientCacInputs.ClassCount);
        }
        if (item != -1 && IsItemLockedForClient(clientNum, item))
            return false;
        return true;
    }

    // ===== t6mp 00468ff0: BG_GetClassLoadoutRoot(&root, ent, class) =====
    BgCacRoot SV_GetClassLoadoutRoot(uint ent, int cls)
    {
        int clientNum = mem.I32(ent + GE.s_number);
        ComGametypeSettings settings = LuiCodEngine.Current.GametypeSettings;
        if ((uint)(cls - PresetClassFirst) < PresetClassCount)
        {
            int team = 0;
            // 004031f0 (teamCount setting 4 > 1) and presetClassesPerTeam (setting 5): the client's team picks the root.
            if (settings.Com_GametypeSettings_GetSettingUInt(4) > 1 && settings.Com_GametypeSettings_GetSettingUInt(5) != 0)
                team = mem.I32(mem.U32(ent + GE.client) + GCH.ClientStateTeam);
            return PresetClassRoot(settings, team);
        }
        // The client's own stats buffer over the profile CAC state (system link / local game) or the stats DDL's CacLoadouts state (an online
        // game): the else arm of Scr_GetCACRoot (005e3670) / LiveStats_GetCACRoot (007e2500) [recomp].
        return ClientStatsCacRoot(ClientStatBuffer(clientNum));
    }

    // ===== t6mp 0069d220: Com_GametypeSettings_GetCACRoot(root, team) =====
    static BgCacRoot PresetClassRoot(ComGametypeSettings settings, int team)
    {
        if ((uint)team >= (uint)settings.s_cacLoadoutStates.Length)
            throw Trap(0x0069d23a, $"Com_GametypeSettings_GetCACRoot: team {team} is outside s_cacLoadoutStates");
        return new BgCacRoot(settings.s_currentGametypeSettings, settings.s_cacLoadoutStates[team]);
    }

    /// <summary>client_t + 0x40298 of a slot: zero-filled to the size of the profile's exe buffer until the client's
    /// arrives (the zeroed client_t memory).</summary>
    byte[] ClientStatBuffer(int clientNum)
    {
        ClientCacInputs cac = clientCac_[clientNum];
        if (cac.StatBuffer.Length == 0)
            cac.StatBuffer = new byte[ClientStatsAreAccountStats(env_.SessionModeState(), env_.GameModeState())
                ? OnlineStatsSize : LuiCodEngine.Current.GamerProfile.exeSettings.Length];
        return cac.StatBuffer;
    }

    // The player-entity test every loadout method starts with: the entity's client (+0x154) must be set, else the script
    // error "<name>: entity must be a player entity".
    uint PlayerEntityOfEntref(scr_entref_t entref, string method)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_Error(inst, $"{method}: entity must be a player entity", false);
        return ent;
    }

    // ===== t6mp 00854480: GetLoadoutItem(entref) (the body of getloadoutitem and getloadoutitemref) =====
    // class = parameter 0, slot = BG_UnlockablesGetLoadoutSlotFromString(parameter 1); the item of the client's loadout
    // root (004176f0). A custom class (< 10) item that is locked for the client (slot not primarygrenadecount /
    // specialgrenadecount) is -1. Primary grenade slot: a "two tacticals" item (+0x14 == 0x20) needs the bonus card
    // bonuscard_two_tacticals active (card 7), else 0; primary grenade count slot: a count above 1 needs
    // bonuscard_danger_close (card 6), else 1.
    int GetLoadoutItem(scr_entref_t entref)
    {
        uint ent = PlayerEntityOfEntref(entref, "getloadoutitem");
        int cls = GscVm.Scr_GetInt(inst, 0);
        BgCacRoot root = SV_GetClassLoadoutRoot(ent, cls);
        int slot = BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(GscVm.Scr_GetString(inst, 1));
        int clientNum = mem.I32(ent + GE.s_number);
        int item = LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, slot);
        if (cls < PresetClassFirst && slot != SlotPrimaryGrenadeCount && slot != SlotSpecialGrenadeCount
            && IsItemLockedForClient(clientNum, item))
            item = -1;
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        if (slot == SlotPrimaryGrenade)
        {
            int twoTacticals = items.BG_UnlockablesGetItemIndexFromRef("bonuscard_two_tacticals"u8);
            if (ItemLoadoutSlot(item) == SlotSpecialGrenade && !BonusCardUsable(twoTacticals, clientNum, cls, BonusCardSecondaryGadget))
                return 0;
            return item;
        }
        if (slot == SlotPrimaryGrenadeCount)
        {
            int dangerClose = items.BG_UnlockablesGetItemIndexFromRef("bonuscard_danger_close"u8);
            if (item > 1 && !BonusCardUsable(dangerClose, clientNum, cls, BonusCardPrimaryGadget))
                return slot - SlotPrimaryGrenade;
        }
        return item;
    }

    /// <summary>The slot the item belongs to (item info +0x14; -1 for an invalid item: 00651b70).</summary>
    const int SlotSpecialGrenade = 0x20;

    static int ItemLoadoutSlot(int item)
    {
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        int info = items.BG_UnlockablesGetItemInfo(item, 0x00651b70);
        return info < 0 ? -1 : items.I32(info + BgUnlockables.item_loadoutSlot);
    }

    void RegisterLoadout()
    {
        // 00854660 getloadoutitem(class, slotName): the item index (Scr_AddInt of 00854480's result).
        Method(0x00854660, (g, entref) => GscVm.Scr_AddInt(g.inst, g.GetLoadoutItem(entref)));
        // 00854680 getloadoutitemref(class, slotName): the item's reference string (column 4, 00467b90) or "weapon_null_mp".
        Method(0x00854680, (g, entref) =>
        {
            int item = g.GetLoadoutItem(entref);
            byte[]? name = item == -1 ? null : LuiCodEngine.Current.Unlockables.BG_UnlockablesGetColStringForItemIndex(item, 4);
            if (name is { Length: > 0 } && name[0] != 0)
                GscVm.Scr_AddString(g.inst, name.AsSpan(0, Array.IndexOf(name, (byte)0) is var n and >= 0 ? n : name.Length));
            else
                GscVm.Scr_AddString(g.inst, "weapon_null_mp"u8);
        });
        Method(0x00854a70, (g, entref) => g.GetLoadoutPerks(entref));
        Method(0x00854590, (g, entref) => g.IsBonusCardActiveMethod(entref));
        Method(0x00854200, (g, entref) => g.IsItemLockedMethod(entref));
        Method(0x008216a0, (g, entref) => g.CalcPlayerOptions(entref));
        Method(0x00821750, (g, entref) => g.SetPlayerRenderOptions(entref));
        Method(0x00821870, (g, entref) => g.NextPlayerRenderOption(entref));
    }
}
