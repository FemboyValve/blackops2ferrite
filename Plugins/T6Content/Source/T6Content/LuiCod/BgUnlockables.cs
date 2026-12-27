using System.Buffers.Binary;
using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.LuiCod.BgParse;

namespace T6.Content.LuiCod;

// ============================================================================
// bg_unlockable_items(_mp) as t6mp runs it: BG_UnlockableItemsInit (00481f60; its command / dvar registration and
// the table rebuild BG_InitUnlockables 00482550) with every builder it calls, and the BG_Unlockables* queries the
// class commands and the front end read. Transcribed from the decrypted t6mp image (an address banner above every
// function); the engine's recovered bg_unlockable_items_mp.obj / bg_unlockable_items.obj / CIL source_part13 (a
// different build: e.g. its BG_InitUnlockables picks zm_statstable by session mode, t6mp always reads core asset 0)
// was read for the names and layouts (ghidra_types.h unlockableItemsData / itemInfo_t / gunLevelRow_t /
// specialtyCollection_t / defaultClassInfo_t).
//
// Memory model: s_unlockableItems (t6mp 0325fd88, 0xab74 bytes) is kept as its bytes, laid out as t6mp addresses it
// (every offset below is the t6mp address minus 0325fd88, read from the instructions that use it), so the retail
// cross-row indexing (defaultClassLoadouts, numAttachments / attachments) and bit fields behave as in retail. The
// two pointer fields (itemsInSlot[], itemInfo_t.firstGunLevelRow) hold t6mp addresses into it.
//
//   +0x0000 maxItem  +0x0004 numItems  +0x0008 itemTable[256] (0x8c each)  +0x8c08 defaultClassLoadouts[15][44]
//   +0x9130 itemsInSlot[256]  +0x9530 numItemsInSlot  +0x9534 numPurchasedItemsInSlot  +0x9538 defaultItems[44]
//   +0x9590 actualDefaultItems[44]  +0x95e8 clanTagFeatureRows[256]  +0x99e8 numClanTagFeatures
//   +0x99ec gunLevelRows[512] (8 each)  +0xa9ec numGunLevelRows (short)  +0xa9f0 specialtyCollection[32] (12 each)
//   +0xab70 numSpecialtyCollection
// itemInfo_t: +0 index, +2 dwIndex, +4 dwBaseIndex, +6 row (shorts); +8 unlockLevel, +9 unlockPLevel, +0xa cost
// (chars); +0xb isNullItem:1 isPassive:1 isValid:1 count:2; +0xc dwCost, +0xd allocationCost, +0xe dlcIndex,
// +0xf sortKey; +0x10 momentumCost (short); +0x14 loadoutSlot; +0x18 group; +0x1c firstGunLevelRow; +0x20 nameHash;
// +0x24 refHash; +0x28 defaultClassBits; +0x2c numAttachments[6]; +0x32 attachments[30]; +0x50 gunLevelIndex[30].
// gunLevelRow_t: +0 targetXP, +2 rewardXP (ushorts), +4 attachment, +5 rankID, +6 itemIndex (bytes).
//
// Other globals: s_itemGroupNames 01049a50 (20), s_loadoutClassNames 01049aa0 (15), s_bonusCardNames 01049adc (8),
// s_loadoutNames 01049b00 (44 + NULL), the GetItemIndexFromName cache 01049c14 (.data -1), s_coreAssetNames 00d63370
// / s_coreAssets 029fbe28 (17), s_itemGroupNameHashes 0326a908 (20), s_bonusCardNameHashes 0326a964 (8),
// s_unlockableItemsShared 01068490 (unlockMappings[20] +0, itemGroupToUnlock[20] +0xa0, itemGroupCount[20] +0xf0),
// s_initCalledOnce 0326abd0, the dvars 0326a8fc..0326a998 (see BG_UnlockableItemsInit).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>bg_weapons_attachment's tables (BG_LoadWeaponAttachmentTable).</summary>
    public readonly BgWeaponAttachments WeaponAttachments = new();

    /// <summary>bg_unlockable_items' tables (BG_UnlockableItemsInit).</summary>
    public readonly BgUnlockables Unlockables = new();
}

/// <summary>CACRoot (ghidra_types.h): the loadout buffer and its root DDL state (for the gamer profile: the
/// controller's exeSettings and exeProfileCACState).</summary>
internal readonly record struct BgCacRoot(byte[]? buffer, LuiCodDdlState? rootState);

internal sealed partial class BgUnlockables
{
    public const uint s_unlockableItemsAddress = 0x0325fd88;
    public const int UnlockableItemsSize = 0xab74;

    public const int MAX_ITEMS = 0x100;
    public const int ITEM_SIZE = 0x8c;
    public const int LOADOUTSLOT_COUNT = 0x2c;
    public const int TOTAL_CLASS_COUNT = 0xf;
    public const int ITEMGROUP_COUNT = 0x14;
    public const int ITEMGROUP_SPECIALTY = 0xe;
    public const int ITEMGROUP_BONUSCARD = 0x12;
    public const int ITEMGROUP_KILLSTREAK = 0x13;
    public const int DEFAULT_CLASS_INFO_SIZE = 0x4c;

    // ---- s_unlockableItems offsets ----------------------------------------------------------------------------------
    public const int maxItemOffset = 0x0;
    public const int numItemsOffset = 0x4;
    public const int itemTableOffset = 0x8;
    public const int defaultClassLoadoutsOffset = 0x8c08;
    public const int itemsInSlotOffset = 0x9130;
    public const int numItemsInSlotOffset = 0x9530;
    public const int numPurchasedItemsInSlotOffset = 0x9534;
    public const int defaultItemsOffset = 0x9538;
    public const int actualDefaultItemsOffset = 0x9590;
    public const int clanTagFeatureRowsOffset = 0x95e8;
    public const int numClanTagFeaturesOffset = 0x99e8;
    public const int gunLevelRowsOffset = 0x99ec;
    public const int numGunLevelRowsOffset = 0xa9ec;
    public const int specialtyCollectionOffset = 0xa9f0;
    public const int numSpecialtyCollectionOffset = 0xab70;

    // ---- itemInfo_t offsets -------------------------------------------------------------------------------------------
    public const int item_index = 0x0, item_dwIndex = 0x2, item_dwBaseIndex = 0x4, item_row = 0x6;
    public const int item_unlockLevel = 0x8, item_unlockPLevel = 0x9, item_cost = 0xa, item_flags = 0xb;
    public const int item_dwCost = 0xc, item_allocationCost = 0xd, item_dlcIndex = 0xe, item_sortKey = 0xf;
    public const int item_momentumCost = 0x10, item_loadoutSlot = 0x14, item_group = 0x18;
    public const int item_firstGunLevelRow = 0x1c, item_nameHash = 0x20, item_refHash = 0x24;
    public const int item_defaultClassBits = 0x28, item_numAttachments = 0x2c, item_attachments = 0x32;
    public const int item_gunLevelIndex = 0x50;

    /// <summary>s_unlockableItems (t6mp 0325fd88).</summary>
    public readonly byte[] s_unlockableItems = new byte[UnlockableItemsSize];

    public readonly int[] s_itemGroupNameHashes = new int[ITEMGROUP_COUNT];     // 0326a908
    public readonly int[] s_bonusCardNameHashes = new int[8];                   // 0326a964
    int s_itemIndexFromNameCache = -1;                                          // 01049c14
    bool s_initCalledOnce;                                                      // 0326abd0
    readonly T6StringTable?[] s_coreAssets = new T6StringTable?[17];             // 029fbe28

    /// <summary>s_unlockableItemsShared.unlockMappings (t6mp 01068490: two cell strings per unlock).</summary>
    public readonly byte[]?[] unlockMappingName = new byte[]?[20], unlockMappingLocString = new byte[]?[20];
    public readonly int[] itemGroupToUnlock = new int[20];                      // 01068530
    public readonly int[] itemGroupCount = new int[20];                         // 01068580 (never reset)

    // ---- the dvars BG_UnlockableItemsInit registers (t6mp globals) ----------------------------------------------------
    public Dvar? allItemsUnlocked, allItemsPurchased;                           // 0326a994, 0326a904
    public Dvar? tu6_perkBonusCardCheck, tu6_conflictingAttachmentCheck, tu6_verifyUnusedAttachmentSlotsCheck;  // 0326a960, 0326a990, 0325fd84
    public Dvar? tu6_enableDLCWeapons, tu6_CaCImportVerifyDLCWeapons, tu7_additionalGrenadeChecks;               // 0325fd80, 0326a98c, 0326a95c
    public Dvar? tu7_itemOptionLockedByChallengeCheck, tu7_itemOptionLockedByChallengeResult;                     // 0326a900, 0326a984
    public Dvar? tu7_itemOptionLockedCheck, tu7_itemOptionLockedResult, tu8_additionalMTXChecks, tu12_mtxLostVoteChecks; // 0326a998, 0326a958, 0326a988, 0326a8fc

    /// <summary>s_itemGroupNames (t6mp 01049a50).</summary>
    public static readonly byte[][] s_itemGroupNames =
    [
        "weapon_smg"u8.ToArray(), "weapon_assault"u8.ToArray(), "weapon_cqb"u8.ToArray(), "weapon_lmg"u8.ToArray(),
        "weapon_sniper"u8.ToArray(), "weapon_pistol"u8.ToArray(), "weapon_launcher"u8.ToArray(), "weapon_special"u8.ToArray(),
        "weapon_shotgun"u8.ToArray(), "weapon_explosive"u8.ToArray(), "weapon_grenade"u8.ToArray(), "weapon_masterkey"u8.ToArray(),
        "weapon_grenadelauncher"u8.ToArray(), "weapon_flamethrower"u8.ToArray(), "specialty"u8.ToArray(), "specialgrenade"u8.ToArray(),
        "miscweapon"u8.ToArray(), "feature"u8.ToArray(), "bonuscard"u8.ToArray(), "killstreak"u8.ToArray(),
    ];

    /// <summary>s_loadoutClassNames (t6mp 01049aa0).</summary>
    public static readonly byte[][] s_loadoutClassNames =
    [
        "CLASS_CUSTOM_ASSAULT"u8.ToArray(), "CLASS_CUSTOM_SMG"u8.ToArray(), "CLASS_CUSTOM_LMG"u8.ToArray(), "CLASS_CUSTOM_CQB"u8.ToArray(),
        "CLASS_CUSTOM_SNIPER"u8.ToArray(), "CLASS_CUSTOM_6"u8.ToArray(), "CLASS_CUSTOM_7"u8.ToArray(), "CLASS_CUSTOM_8"u8.ToArray(),
        "CLASS_CUSTOM_9"u8.ToArray(), "CLASS_CUSTOM_10"u8.ToArray(), "CLASS_SMG"u8.ToArray(), "CLASS_CQB"u8.ToArray(),
        "CLASS_ASSAULT"u8.ToArray(), "CLASS_LMG"u8.ToArray(), "CLASS_SNIPER"u8.ToArray(),
    ];

    /// <summary>s_bonusCardNames (t6mp 01049adc).</summary>
    public static readonly byte[][] s_bonusCardNames =
    [
        "bonuscard_primary_gunfighter"u8.ToArray(), "bonuscard_secondary_gunfighter"u8.ToArray(), "bonuscard_overkill"u8.ToArray(),
        "bonuscard_perk_1_greed"u8.ToArray(), "bonuscard_perk_2_greed"u8.ToArray(), "bonuscard_perk_3_greed"u8.ToArray(),
        "bonuscard_danger_close"u8.ToArray(), "bonuscard_two_tacticals"u8.ToArray(),
    ];

    /// <summary>s_loadoutNames (t6mp 01049b00; entry 44 is the terminating NULL the range checks allow).</summary>
    public static readonly byte[]?[] s_loadoutNames =
    [
        "primary"u8.ToArray(), "primaryattachment1"u8.ToArray(), "primaryattachment2"u8.ToArray(), "primaryattachment3"u8.ToArray(),
        "primarycamo"u8.ToArray(), "primaryreticle"u8.ToArray(), "primaryreticlecolor"u8.ToArray(), "primarylens"u8.ToArray(),
        "primaryemblem"u8.ToArray(), "primarytag"u8.ToArray(), "secondary"u8.ToArray(), "secondaryattachment1"u8.ToArray(),
        "secondaryattachment2"u8.ToArray(), "secondaryattachment3"u8.ToArray(), "secondarycamo"u8.ToArray(), "secondaryreticle"u8.ToArray(),
        "secondaryreticlecolor"u8.ToArray(), "secondarylens"u8.ToArray(), "secondaryemblem"u8.ToArray(), "secondarytag"u8.ToArray(),
        "knifecamo"u8.ToArray(), "specialty1"u8.ToArray(), "specialty2"u8.ToArray(), "specialty3"u8.ToArray(),
        "specialty4"u8.ToArray(), "specialty5"u8.ToArray(), "specialty6"u8.ToArray(), "primarygrenade"u8.ToArray(),
        "primarygrenadecount"u8.ToArray(), "primarygrenadestatus1"u8.ToArray(), "primarygrenadestatus2"u8.ToArray(), "primarygrenadestatus3"u8.ToArray(),
        "specialgrenade"u8.ToArray(), "specialgrenadecount"u8.ToArray(), "specialgrenadestatus1"u8.ToArray(), "specialgrenadestatus2"u8.ToArray(),
        "specialgrenadestatus3"u8.ToArray(), "bonuscard1"u8.ToArray(), "bonuscard2"u8.ToArray(), "bonuscard3"u8.ToArray(),
        "killstreak1"u8.ToArray(), "killstreak2"u8.ToArray(), "killstreak3"u8.ToArray(), "killstreak4"u8.ToArray(),
        null,
    ];

    /// <summary>s_coreAssetNames (t6mp 00d63370).</summary>
    public static readonly string[] s_coreAssetNames =
    [
        "mp/statstable.csv", "mp/statsmilestones1.csv", "mp/statsmilestones2.csv", "mp/statsmilestones3.csv",
        "mp/statsmilestones4.csv", "mp/globalcounters.csv", "mp/globalCounterRefs.csv", "mp/trackercolumns.csv",
        "sp/statstable.csv", "mp/rankicontable.csv", "mp/scoreinfo.csv", "mp/gametypesTable.csv",
        "zm/gamemodesTable.csv", "mp/rankicontable_zm.csv", "mp/gunlevels.csv", "zm/zm_statstable.csv",
        "mp/mtxitems.csv",
    ];

    /// <summary>The content packs Content_GetIndexedContentPackFromPakName walks (t6mp 00d52e50, 11 entries of 0x90:
    /// +0 the pak name, +4 the pack's type; type 2 entries are skipped).</summary>
    static readonly (byte[]? Name, int Type)[] s_contentPacks =
    [
        (null, 2), ("dlc0"u8.ToArray(), 4), ("dlczm0"u8.ToArray(), 8), ("dlc1"u8.ToArray(), 16), ("dlc2"u8.ToArray(), 32),
        ("dlc3"u8.ToArray(), 64), ("dlc4"u8.ToArray(), 128), ("dlc5"u8.ToArray(), 256), ("dlc0dd"u8.ToArray(), 4096),
        ("seasonpass"u8.ToArray(), 32768), ("textures"u8.ToArray(), 1024),
    ];

    static LuiCodEngine E => LuiCodEngine.Current;

    static BgWeaponAttachments Attachments => E.WeaponAttachments;

    static T6UiAssets Assets =>
        E.Assets ?? throw new HksTrapException(0x00519f20, "no XAsset database is attached (LuiCodEngine.Assets)");

    // ---- raw accessors ----------------------------------------------------------------------------------------------
    public short I16(int off) => BinaryPrimitives.ReadInt16LittleEndian(s_unlockableItems.AsSpan(off));
    public ushort U16(int off) => BinaryPrimitives.ReadUInt16LittleEndian(s_unlockableItems.AsSpan(off));
    public int I32(int off) => BinaryPrimitives.ReadInt32LittleEndian(s_unlockableItems.AsSpan(off));
    public byte U8(int off) => s_unlockableItems[off];
    public void W16(int off, int v) => BinaryPrimitives.WriteInt16LittleEndian(s_unlockableItems.AsSpan(off), unchecked((short)v));
    public void W32(int off, int v) => BinaryPrimitives.WriteInt32LittleEndian(s_unlockableItems.AsSpan(off), v);
    public void W8(int off, int v) => s_unlockableItems[off] = unchecked((byte)v);

    public int maxItem => I32(maxItemOffset);
    public int numItems => I32(numItemsOffset);

    /// <summary>The offset of itemTable[index] (no checks).</summary>
    public static int ItemOffset(int index) => itemTableOffset + index * ITEM_SIZE;

    public bool ItemIsValid(int itemOffset) => (U8(itemOffset + item_flags) & 4) != 0;

    /// <summary>defaultClassLoadouts[0][i] (flat: class * 44 + slot).</summary>
    public short DefaultClassLoadout(int flat) => I16(defaultClassLoadoutsOffset + flat * 2);

    void SetDefaultClassLoadout(int flat, int value) => W16(defaultClassLoadoutsOffset + flat * 2, value);

    // ---------------------------------------------------------------------------------------------------------------
    // The inlined BG_UnlockablesGetItemInfo (t6mp e.g. 0094b717..0094b739, 0094b952..0094b971): index < 0x100
    // (signed), index != -1 and isValid -> &itemTable[index], else NULL (-1 here). An index below -1 reads before the
    // table in retail: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public int BG_UnlockablesGetItemInfo(int index, uint address)
    {
        if (index >= MAX_ITEMS || index == -1)
            return -1;
        if (index < -1)
            throw new HksTrapException(address, $"BG_UnlockablesGetItemInfo({index}): reads before s_unlockableItems.itemTable");
        int off = ItemOffset(index);
        return ItemIsValid(off) ? off : -1;
    }

    // t6mp 006047d0: the core asset cache: s_coreAssets[index] NULL -> StringTable_GetAsset_FastFile(s_coreAssetNames
    // [index], &s_coreAssets[index]) (00519f20); returns the cached table.
    internal T6StringTable BG_GetCoreAsset_desc(int index)
    {
        return s_coreAssets[index] ??= Assets.GetStringTable(s_coreAssetNames[index]);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00481f60: BG_UnlockableItemsInit. The first call (s_initCalledOnce 0326abd0) registers the class / item
    // commands (Cmd_AddCommand 006b4b20) and the dvars (Dvar_RegisterBool 005cadf0, description "" 00c18f98). Every
    // call: BG_LoadWeaponAttachmentTable (005a47b0; the pushed 1 is not read); itemsInSlot[256], numItemsInSlot and
    // numPurchasedItemsInSlot are saved around BG_InitUnlockables (00482550) and restored after it.
    // ---------------------------------------------------------------------------------------------------------------
    public void BG_UnlockableItemsInit()
    {
        if (!s_initCalledOnce)
        {
            s_initCalledOnce = true;
            var cmd = E.Cmd;
            cmd.Cmd_AddCommand("equipClass", 0x0094aee0, BG_UnlockablesEquipClassCmd);
            cmd.Cmd_AddCommand("equipDefaultClass", 0x00949d00, c => BG_UnlockablesEquipDefaultClassCmdInternal(c, true, true, false));
            cmd.Cmd_AddCommand("equipDefaultCustomMatchClass", 0x00949a30, c => BG_UnlockablesEquipDefaultClassCmdInternal(c, true, true, false, 1));
            cmd.Cmd_AddCommand("equipDefaultLeagueClass", 0x00949b00, c => BG_UnlockablesEquipDefaultClassCmdInternal(c, true, true, false, 2));
            cmd.Cmd_AddCommand("equipDefaultClassToProfile", 0x00949d10, c => BG_UnlockablesEquipDefaultClassCmdInternal(c, false, true, false));
            cmd.Cmd_AddCommand("uiEquipDefaultClass", 0x00949d20, c => BG_UnlockablesEquipDefaultClassCmdInternal(c, false, false, true));
            cmd.Cmd_AddCommand("equipDefaultItemToSlot", 0x0094af80, BG_UnlockablesEquipDefaultItemToSlotCmd);
            cmd.Cmd_AddCommand("zeroPublicMatchClassSet", 0x00949ea0, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 0, "publicMatchClassSets"));
            cmd.Cmd_AddCommand("zeroCustomMatchClassSet", 0x00949f00, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 0, "customMatchClassSets"));
            cmd.Cmd_AddCommand("zeroLeagueMatchClassSet", 0x00949f60, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 0, "leagueMatchClassSets"));
            cmd.Cmd_AddCommand("copyToPublicMatchClassSet", 0x0094a040, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 1, "publicMatchClassSets"));
            cmd.Cmd_AddCommand("copyToCustomMatchClassSet", 0x0094a0b0, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 1, "customMatchClassSets"));
            cmd.Cmd_AddCommand("copyToLeagueMatchClassSet", 0x0094a120, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 1, "leagueMatchClassSets"));
            cmd.Cmd_AddCommand("setPublicMatchClassSetNameFromLocString", 0x0094a290, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 2, "publicMatchClassSets"));
            cmd.Cmd_AddCommand("setCustomMatchClassSetNameFromLocString", 0x0094a2f0, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 2, "customMatchClassSets"));
            cmd.Cmd_AddCommand("setLeagueMatchClassSetNameFromLocString", 0x0094a350, c => LuiCodParty.LiveClassSets_Command_NotRetail(c, 2, "leagueMatchClassSets"));
            cmd.Cmd_AddCommand("clearItemNew", 0x0094b040, BG_UnlockablesClearItemNewCmd);
            cmd.Cmd_AddCommand("clearAllItemsNew", 0x0094b0a0, BG_UnlockablesClearAllItemsNewCmd);
            cmd.Cmd_AddCommand("purchaseItem", 0x0094bd60, BG_UnlockablesPurchaseItemCmd);
            cmd.Cmd_AddCommand("buildItemListForSlotName", 0x0094b220, _ => Trap(0x0094b220, "BG_UnlockablesBuildItemListForSlotNameCmd"));
            cmd.Cmd_AddCommand("buildItemListForGroup", 0x0094a430, _ => Trap(0x0094a430, "BG_UnlockablesBuildItemListForGroupCmd"));
            cmd.Cmd_AddCommand("buildItemListForGroupForWeaponTable", 0x0094a490, _ => Trap(0x0094a490, "BG_UnlockablesBuildItemListForGroupForWeaponTableCmd"));
            cmd.Cmd_AddCommand("buildItemListForGroupName", 0x0094b2f0, _ => Trap(0x0094b2f0, "BG_UnlockablesBuildItemListForGroupNameCmd"));
            cmd.Cmd_AddCommand("buildItemListForSlotNameAndGroup", 0x0094b410, _ => Trap(0x0094b410, "BG_UnlockablesBuildItemListForSlotNameAndGroupCmd"));
            cmd.Cmd_AddCommand("copyclass", 0x0094a560, BG_UnlockablesCopyClassCmd);
            cmd.Cmd_AddCommand("setClanTag", 0x0094a640, _ => Trap(0x0094a640, "BG_UnlockablesSetClanTagCmd"));

            var dvars = Dvars.Current;
            allItemsUnlocked = dvars.Dvar_RegisterBool("allItemsUnlocked"u8, false, 0x80, "");
            allItemsPurchased = dvars.Dvar_RegisterBool("allItemsPurchased"u8, false, 0x80, "");
            tu6_perkBonusCardCheck = dvars.Dvar_RegisterBool("tu6_perkBonusCardCheck"u8, true, 0x20000, "");
            tu6_conflictingAttachmentCheck = dvars.Dvar_RegisterBool("tu6_conflictingAttachmentCheck"u8, true, 0x20000, "");
            tu6_verifyUnusedAttachmentSlotsCheck = dvars.Dvar_RegisterBool("tu6_verifyUnusedAttachmentSlotsCheck"u8, true, 0x20000, "");
            tu6_enableDLCWeapons = dvars.Dvar_RegisterBool("tu6_enableDLCWeapons"u8, false, 0x20000, "");
            tu6_CaCImportVerifyDLCWeapons = dvars.Dvar_RegisterBool("tu6_CaCImportVerifyDLCWeapons"u8, true, 0x20000, "");
            LuiCodEmblems.RegisterDvars(dvars);   // the emblem init's dvars (t6mp 008b2020): the set itself is built on first use (Emblems.cs)
            LuiCodEmblems.RegisterCommands(cmd);
            tu7_additionalGrenadeChecks = dvars.Dvar_RegisterBool("tu7_additionalGrenadeChecks"u8, true, 0x20000, "");
            tu7_itemOptionLockedByChallengeCheck = dvars.Dvar_RegisterBool("tu7_itemOptionLockedByChallenge"u8, true, 0x20000, "");
            tu7_itemOptionLockedByChallengeResult = dvars.Dvar_RegisterBool("tu7_itemOptionLockedByChallengeResult"u8, true, 0x20000, "");
            tu7_itemOptionLockedCheck = dvars.Dvar_RegisterBool("tu7_itemOptionLocked"u8, true, 0x20000, "");
            tu7_itemOptionLockedResult = dvars.Dvar_RegisterBool("tu7_itemOptionLockedResult"u8, true, 0x20000, "");
            tu8_additionalMTXChecks = dvars.Dvar_RegisterBool("tu8_additionalMTXChecks"u8, true, 0x20000, "");
            tu12_mtxLostVoteChecks = dvars.Dvar_RegisterBool("tu12_mtxLostVoteChecks"u8, true, 0x20000, "");
        }
        Attachments.BG_LoadWeaponAttachmentTable();
        var savedItemsInSlot = s_unlockableItems.AsSpan(itemsInSlotOffset, 0x400).ToArray();
        int savedNumItemsInSlot = I32(numItemsInSlotOffset);
        int savedNumPurchased = I32(numPurchasedItemsInSlotOffset);
        BG_InitUnlockables();
        savedItemsInSlot.CopyTo(s_unlockableItems, itemsInSlotOffset);
        W32(numItemsInSlotOffset, savedNumItemsInSlot);
        W32(numPurchasedItemsInSlotOffset, savedNumPurchased);
    }

    static void Trap(uint address, string what)
    {
        if (LuiCodCmd.CensusContinueOnMissingCommand)
        {
            LuiCodCallReport.Trap($"console command body {what} (t6mp {address:x8}, untranscribed)");
            return;
        }
        throw new HksTrapException(address, $"console command body {what} is not transcribed yet");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00482550: BG_InitUnlockables: s_unlockableItems zeroed (0xab74); a zeroed 0x4c00-byte large local
    // (defaultClassInfo_t[256]: Sys large-local alloc 0045f4a0 / 004b3150, freed by 00451460). For i = 0..255 (a
    // short): BG_UnlockablesBuildItemInfo(i, &itemTable[i], defaults) (0094b9f0) -> numItems++, maxItem = i. Then
    // BG_UnlockablesHashItemGroupNames (009493f0), BuildDefaultClasses(defaults) (0094ab10), BuildDefaultItems
    // (0094bcf0), BuildActualDefaultItems (0094bc80), BuildClanTagFeatureRows (00949450), BuildGunLevels (0094b840),
    // BuildBonusCardNameHash (0061b9f0), BuildUnlockMapping("mp/unlockmapping.csv") (00644eb0).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_InitUnlockables()
    {
        Array.Clear(s_unlockableItems);
        var defaults = new byte[0x4c00];
        for (short i = 0; i < MAX_ITEMS; ++i)
        {
            T6WindowPump.Service();   // boot init on the engine's thread (see T6WindowPump)
            if (BG_UnlockablesBuildItemInfo(i, ItemOffset(i), defaults))
            {
                W32(numItemsOffset, numItems + 1);
                W32(maxItemOffset, i);
            }
        }
        BG_UnlockablesHashItemGroupNames();
        BG_UnlockablesBuildDefaultClasses(defaults);
        BG_UnlockablesBuildDefaultItems();
        BG_UnlockablesBuildActualDefaultItems();
        BG_UnlockablesBuildClanTagFeatureRows();
        BG_UnlockablesBuildGunLevels();
        BG_UnlockablesBuildBonusCardNameHash();
        BG_UnlockablesBuildUnlockMapping("mp/unlockmapping.csv");
    }

    static int Atoi(byte[] s) => LuiCodSeam.atoi(LuiCStr.Copy(s));

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094b9f0: BG_UnlockablesBuildItemInfo(index, item (EAX), defaults): a NULL or already valid item -> false.
    // table = core asset 0 (mp/statstable.csv, 006047d0); NULL or index >= 0x100 -> false. row =
    // StringTable_LookupRowNumForValue(table, 0, va("%d", index)) (0048ae20); -1 -> false. The item is zeroed (0x8c).
    // name = column 3, reference = column 4; when both are non-empty: row; isNullItem when the reference contains
    // "null" (I_stristr 005f7b20); index; isPassive = I_stricmp(column 1, "passive") == 0; group =
    // GetItemGroupFromName(column 2); count = atoi(column 5); sortKey = atoi(column 9); unlockLevel = atoi(column 10);
    // unlockPLevel = atoi(column 14); allocationCost = atoi(column 12); loadoutSlot = GetLoadoutSlotFromString(column
    // 13); momentumCost = atoi(column 16); cost = atoi(column 17); ParseAttachmentsForItem(column 8) (00949200);
    // ParseDefaultClassesForItem(column 11, defaults) (009490a0); isValid; nameHash / refHash = Com_HashString of
    // GetColStringForItemIndex(index, 3 / 4) (005baac0); ParseDualWieldInfo (0094b6a0); dlcIndex = 0, then
    // Content_GetIndexedContentPackFromPakName(column 15) when >= 0 (006affe0); ParseSpecialtyInfo (0094b780). Either
    // way (names present or not) -> true.
    // ---------------------------------------------------------------------------------------------------------------
    bool BG_UnlockablesBuildItemInfo(short index, int item, byte[] defaults)
    {
        if (ItemIsValid(item))
            return false;
        T6StringTable table = BG_GetCoreAsset_desc(0);
        if (index >= MAX_ITEMS)
            return false;
        int row = table.LookupRowNumForValue(0, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (row == -1)
            return false;
        Array.Clear(s_unlockableItems, item, ITEM_SIZE);
        byte[] name = table.GetColumnValueForRow(row, 3);
        byte[] reference = table.GetColumnValueForRow(row, 4);
        if (name.Length == 0 || reference.Length == 0)
            return true;
        W16(item + item_row, row);
        if (I_stristr(reference, "null"u8))
            W8(item + item_flags, U8(item + item_flags) | 1);
        W16(item + item_index, index);
        bool passive = I_stricmp(table.GetColumnValueForRow(row, 1), "passive"u8) == 0;
        W8(item + item_flags, U8(item + item_flags) ^ (((passive ? 2 : 0) ^ U8(item + item_flags)) & 2));
        W32(item + item_group, BG_UnlockablesGetItemGroupFromName(table.GetColumnValueForRow(row, 2)));
        int count = Atoi(table.GetColumnValueForRow(row, 5));
        W8(item + item_flags, U8(item + item_flags) ^ (((count << 3) ^ U8(item + item_flags)) & 0x18));
        W8(item + item_sortKey, Atoi(table.GetColumnValueForRow(row, 9)));
        W8(item + item_unlockLevel, Atoi(table.GetColumnValueForRow(row, 10)));
        W8(item + item_unlockPLevel, Atoi(table.GetColumnValueForRow(row, 14)));
        W8(item + item_allocationCost, Atoi(table.GetColumnValueForRow(row, 12)));
        W32(item + item_loadoutSlot, BG_UnlockablesGetLoadoutSlotFromString(table.GetColumnValueForRow(row, 13)));
        W16(item + item_momentumCost, Atoi(table.GetColumnValueForRow(row, 16)));
        W8(item + item_cost, Atoi(table.GetColumnValueForRow(row, 17)));
        BG_UnlockablesParseAttachmentsForItem(item, table.GetColumnValueForRow(row, 8));
        BG_UnlockablesParseDefaultClassesForItem(item, table.GetColumnValueForRow(row, 11), defaults);
        W8(item + item_flags, U8(item + item_flags) | 4);
        byte[]? n = BG_UnlockablesGetColStringForItemIndex(index, 3);
        W32(item + item_nameHash, HashLower(n ?? [], n == null));
        byte[]? r = BG_UnlockablesGetColStringForItemIndex(index, 4);
        W32(item + item_refHash, HashLower(r ?? [], r == null));
        BG_UnlockablesParseDualWieldInfo(item);
        byte[] pak = table.GetColumnValueForRow(row, 15);
        W8(item + item_dlcIndex, 0);
        int dlc = Content_GetIndexedContentPackFromPakName(pak);
        if (dlc >= 0)
            W8(item + item_dlcIndex, dlc);
        BG_UnlockablesParseSpecialtyInfo(item);
        return true;
    }

    // t6mp 005f7b20: I_stristr(s, find) != NULL: find occurs in s (ASCII case-insensitive).
    static bool I_stristr(ReadOnlySpan<byte> s, ReadOnlySpan<byte> find)
    {
        for (int i = 0; i + find.Length <= s.Length; ++i)
        {
            int k = 0;
            while (k < find.Length && CrtToLower(s[i + k]) == CrtToLower(find[k]))
                ++k;
            if (k == find.Length)
                return true;
        }
        return find.Length == 0;
    }

    // t6mp 006affe0: Content_GetIndexedContentPackFromPakName(name): the index of the first content pack (00d52e50)
    // whose type is not 2 and whose name I_stricmp's equal, else -1.
    static int Content_GetIndexedContentPackFromPakName(byte[] name)
    {
        for (int i = 0; i < s_contentPacks.Length; ++i)
        {
            var (packName, type) = s_contentPacks[i];
            if (type == 2 || packName == null)
                continue;
            if (I_stricmp(name, packName) == 0)
                return i;
        }
        return -1;
    }

    // t6mp 0064fab0: BG_UnlockablesGetItemGroupFromName(name): NULL -> -1; the s_itemGroupNames index I_stricmp
    // finds equal, else -1.
    public static int BG_UnlockablesGetItemGroupFromName(ReadOnlySpan<byte> name)
    {
        for (int i = 0; i < ITEMGROUP_COUNT; ++i)
        {
            if (I_stricmp(name, s_itemGroupNames[i]) == 0)
                return i;
        }
        return -1;
    }

    // t6mp 0043a930: BG_UnlockablesGetLoadoutSlotFromString(name): NULL / "" -> -1; the s_loadoutNames index (0..43)
    // I_stricmp finds equal, else -1.
    public static int BG_UnlockablesGetLoadoutSlotFromString(ReadOnlySpan<byte> name)
    {
        if (name.Length == 0 || name[0] == 0)
            return -1;
        for (int i = 0; i < LOADOUTSLOT_COUNT; ++i)
        {
            if (s_loadoutNames[i] is { } n && I_stricmp(name, n) == 0)
                return i;
        }
        return -1;
    }

    // t6mp 006fda40: BG_GetLoadoutSlotName_desc(slot): s_loadoutNames[slot] for slot <= 0x2b (unsigned), else NULL.
    public static byte[]? BG_GetLoadoutSlotName_desc(int slot) => (uint)slot <= 0x2b ? s_loadoutNames[slot] : null;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094a9c0: BG_UnlockablesGetColStringForItemIndex(index (EAX), column): the item (inlined GetItemInfo; NULL
    // -> NULL); core asset 0 (NULL -> NULL); StringTable_GetColumnValueForRow(table, item.row, column) (0069dbd0).
    // ---------------------------------------------------------------------------------------------------------------
    public byte[]? BG_UnlockablesGetColStringForItemIndex(int index, int column)
    {
        int item = BG_UnlockablesGetItemInfo(index, 0x0094a9c3);
        if (item < 0)
            return null;
        return BG_GetCoreAsset_desc(0).GetColumnValueForRow(I16(item + item_row), column);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00401cf0: BG_UnlockablesGetItemIndexFromName(name): NULL / "" -> -1. hash = Com_HashString(name). The cache
    // (01049c14; not range-checked, validity not tested) answers when its nameHash matches and its column-3 string
    // I_stricmp's equal. Else the valid items 0..maxItem with that nameHash and an equal name: the cache = i, i. -1.
    // ---------------------------------------------------------------------------------------------------------------
    public int BG_UnlockablesGetItemIndexFromName(ReadOnlySpan<byte> name, bool isNull = false)
    {
        if (isNull || name.Length == 0 || name[0] == 0)
            return -1;
        int hash = HashLower(name, false);
        int cache = s_itemIndexFromNameCache;
        if (cache != -1 && I32(ItemOffset(cache) + item_nameHash) == hash)
        {
            if (BG_UnlockablesGetColStringForItemIndex(cache, 3) is { } cached && I_stricmp(cached, name) == 0)
                return s_itemIndexFromNameCache;
        }
        for (int i = 0; i <= maxItem; ++i)
        {
            int item = ItemOffset(i);
            if (!ItemIsValid(item) || I32(item + item_nameHash) != hash)
                continue;
            if (BG_UnlockablesGetColStringForItemIndex(i, 3) is { } s && I_stricmp(s, name) == 0)
            {
                s_itemIndexFromNameCache = i;
                return i;
            }
        }
        return -1;
    }

    // t6mp 00636430: BG_UnlockablesGetItemIndexFromRef(ref): NULL / "" -> -1; the first valid item 0..maxItem whose
    // refHash is Com_HashString(ref) and whose column-4 string I_stricmp's equal, else -1.
    public int BG_UnlockablesGetItemIndexFromRef(ReadOnlySpan<byte> reference)
    {
        if (reference.Length == 0 || reference[0] == 0)
            return -1;
        int hash = HashLower(reference, false);
        for (int i = 0; i <= maxItem; ++i)
        {
            int item = ItemOffset(i);
            if (!ItemIsValid(item) || I32(item + item_refHash) != hash)
                continue;
            if (BG_UnlockablesGetColStringForItemIndex(i, 4) is { } s && I_stricmp(s, reference) == 0)
                return i;
        }
        return -1;
    }

    // t6mp 00949080 (item in EAX): BG_UnlockablesIsPrimaryOrSecondary: loadoutSlot 0 or 10.
    bool BG_UnlockablesIsPrimaryOrSecondary(int item)
    {
        int slot = I32(item + item_loadoutSlot);
        return slot == 0 || slot == 10;
    }

    // t6mp 00949060 (item in EAX): BG_UnlockablesIsGrenadeOrEquipment: loadoutSlot 0x1b or 0x20.
    bool BG_UnlockablesIsGrenadeOrEquipment(int item)
    {
        int slot = I32(item + item_loadoutSlot);
        return slot == 0x1b || slot == 0x20;
    }

    // t6mp 0094aa30 (item in EAX): BG_UnlockablesGetCountSlot: GetLoadoutSlotFromString(va("%s%s", the slot's name
    // (s_loadoutNames[slot] for slot <= 0x2b, else NULL -> "(null)"), "count")).
    int BG_UnlockablesGetCountSlot(int item)
    {
        byte[]? n = BG_GetLoadoutSlotName_desc(I32(item + item_loadoutSlot));
        byte[] text = [.. (n ?? "(null)"u8.ToArray()), .. "count"u8];
        return BG_UnlockablesGetLoadoutSlotFromString(text);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00949200: BG_UnlockablesParseAttachmentsForItem(item (ESI), list (EAX)): attachments[30] = 0,
    // numAttachments[6] = 1. NULL list -> done. Com_BeginParseSession("attachments"), not space delimited. Token loop
    // (Com_ParseOnLine 00530eb0 when no token is pending; the list's end or no token ends it): the token is copied
    // (I_strncpyz 0x104) and cut at the first '_' (strtok 00a77e2f); the s_attachmentNames index (BG_GetAttachmentNames
    // 00591410; I_stricmp) is appended to attachments (numAttachments[0]++) and numAttachments[attachment point]++
    // (006b83c0; point 6 lands on attachments[0], as in retail). The next token is read: a non-zero atoi (as a char)
    // ENDS the list (00949332 -> 0094933f -> 0094934e, as the reference's body does too); else (006701b0 is called
    // and its result dropped) that token is the next attachment. Com_EndParseSession. Retail loops forever on a token strtok empties or that names no attachment (the pending
    // token is never replaced): a loud trap here.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesParseAttachmentsForItem(int item, byte[]? list)
    {
        Array.Clear(s_unlockableItems, item + item_attachments, 30);
        for (int i = 0; i < 6; ++i)
            W8(item + item_numAttachments + i, 1);
        if (list == null)
            return;
        Com_BeginParseSession("attachments"u8.ToArray());
        Com_SetSpaceDelimited(false);
        var data = BgCharPtr.Of(list);
        BgParseInfo? token = null;
        var buffer = new byte[0x104];
        while (true)
        {
            token ??= Com_ParseOnLine(ref data);
            if (data.IsNull)
                break;
            I_strncpyz(buffer, token.Token, false, 0x104);
            var name = strtok(new BgCharPtr(buffer, 0), "_"u8);
            if (name.IsNull)
                throw new HksTrapException(0x009492b9, $"BG_UnlockablesParseAttachmentsForItem: token \"{Latin(token.Token)}\" has no name before '_' (retail loops forever)");
            int attachment = -1;
            for (int i = 0; i < BgWeaponAttachments.ATTACHMENT_COUNT; ++i)
            {
                if (I_stricmp(CStr(name), BgWeaponAttachments.s_attachmentNames[i]) == 0)
                {
                    attachment = i;
                    break;
                }
            }
            if (attachment < 0)
                throw new HksTrapException(0x009492e0, $"BG_UnlockablesParseAttachmentsForItem: \"{Latin(CStr(name))}\" is not an attachment (retail loops forever)");
            int n = U8(item + item_numAttachments);
            W8(item + item_numAttachments, n + 1);
            W8(item + item_attachments + n, attachment);
            int point = Attachments.BG_GetAttachmentPointIndexFromAttachment(attachment);
            W8(item + item_numAttachments + point, U8(item + item_numAttachments + point) + 1);
            token = Com_ParseOnLine(ref data);
            if (!data.IsNull && (sbyte)LuiCodSeam.atoi(LuiCStr.Copy(token.Token)) != 0)
                break;
            _ = Attachments.BG_GetAttachmentAllocationCost_desc(attachment);
            if (data.IsNull)
                break;
        }
        Com_EndParseSession();
    }

    static string Latin(ReadOnlySpan<byte> s) => System.Text.Encoding.Latin1.GetString(s);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009490a0: BG_UnlockablesParseDefaultClassesForItem(item (EDI), list (EAX), defaults): defaultClassBits = 0;
    // NULL list -> done. Com_BeginParseSession("defaultClasses"), not space delimited; token = Com_ParseOnLine.
    // While the list continues: "all" (I_stricmp) sets class bits 0..14 and reads the next token. Otherwise the
    // s_loadoutClassNames index k (I_stricmp): bit k; defaults[item.index].defaultCount[k] = the item's count; then
    // the tokens after it: for a primary / secondary each attachment name (BG_GetAttachmentIndex 00618240) sets
    // defaultAttachmentBits[k] bit (1 << a) until a token that is not an attachment (0x1e); for a grenade /
    // equipment a positive atoi (as a char) replaces defaultCount[k]; any other token becomes the next class token.
    // Com_EndParseSession. An unknown class token is re-read forever in retail: a loud trap here.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesParseDefaultClassesForItem(int item, byte[]? list, byte[] defaults)
    {
        W32(item + item_defaultClassBits, 0);
        if (list == null)
            return;
        Com_BeginParseSession("defaultClasses"u8.ToArray());
        Com_SetSpaceDelimited(false);
        var data = BgCharPtr.Of(list);
        var token = Com_ParseOnLine(ref data);
        while (!data.IsNull)
        {
            if (I_stricmp(token.Token, "all"u8) == 0)
            {
                uint bits = (uint)I32(item + item_defaultClassBits);
                uint bit = 1;
                for (int i = 0; i < 0xf; ++i)
                {
                    bits |= bit;
                    bit = (bit << 1) | (bit >> 31);
                }
                W32(item + item_defaultClassBits, (int)bits);
                token = Com_ParseOnLine(ref data);
                continue;
            }
            int k = -1;
            for (int i = 0; i < TOTAL_CLASS_COUNT; ++i)
            {
                if (I_stricmp(token.Token, s_loadoutClassNames[i]) == 0)
                {
                    k = i;
                    break;
                }
            }
            if (k < 0)
                throw new HksTrapException(0x0094914f, $"BG_UnlockablesParseDefaultClassesForItem: \"{Latin(token.Token)}\" is not a class (retail re-reads it forever)");
            W32(item + item_defaultClassBits, I32(item + item_defaultClassBits) | (1 << k));
            int index = I16(item + item_index);
            int countAt = index * DEFAULT_CLASS_INFO_SIZE + k + 0x3c;
            int bitsAt = (index * 0x13 + k) * 4;
            defaults[countAt] = (byte)((U8(item + item_flags) >> 3) & 3);
            while (true)
            {
                var next = Com_ParseOnLine(ref data);
                if (data.IsNull)
                {
                    Com_EndParseSession();
                    return;
                }
                if (BG_UnlockablesIsPrimaryOrSecondary(item))
                {
                    int a = Attachments.BG_GetAttachmentIndex(next.Token, false);
                    if (a == BgWeaponAttachments.ATTACHMENT_COUNT)
                    {
                        token = next;
                        break;
                    }
                    int v = BinaryPrimitives.ReadInt32LittleEndian(defaults.AsSpan(bitsAt));
                    BinaryPrimitives.WriteInt32LittleEndian(defaults.AsSpan(bitsAt), v | (1 << (a & 31)));
                    continue;
                }
                if (BG_UnlockablesIsGrenadeOrEquipment(item))
                {
                    sbyte c = (sbyte)LuiCodSeam.atoi(LuiCStr.Copy(next.Token));
                    if (c > 0)
                    {
                        defaults[countAt] = (byte)c;
                        continue;
                    }
                }
                token = next;
                break;
            }
        }
        Com_EndParseSession();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094b6a0: BG_UnlockablesParseDualWieldInfo(item (ESI)): NULL -> done. A name (column 3) that does not
    // match "*_DW" (I_stricmpwild 005af580): dwIndex = dwBaseIndex = -1, dwCost = -1. Else base = the item named by
    // the name without its last three characters (I_strncpyz(local[0x20], name, strlen - 2);
    // GetItemIndexFromName; the inlined GetItemInfo): dwIndex = dwBaseIndex = -1, dwCost = -1; with a base:
    // base.dwIndex = index, base.dwCost = cost, dwBaseIndex = base.index. cost = -1 either way.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesParseDualWieldInfo(int item)
    {
        int index = I16(item + item_index);
        byte[]? name = BG_UnlockablesGetColStringForItemIndex(index, 3);
        if (name == null)
            throw new HksTrapException(0x0094b6bb, "BG_UnlockablesParseDualWieldInfo: I_stricmpwild(\"*_DW\", NULL)");
        if (I_stricmpwild("*_DW"u8, name) != 0)
        {
            W16(item + item_dwIndex, -1);
            W16(item + item_dwBaseIndex, -1);
            W8(item + item_dwCost, -1);
            return;
        }
        var local = new byte[0x20];
        I_strncpyz(local, name, false, name.Length - 2);
        int n = Array.IndexOf(local, (byte)0);
        int baseIndex = BG_UnlockablesGetItemIndexFromName(local.AsSpan(0, n < 0 ? local.Length : n));
        int baseItem = BG_UnlockablesGetItemInfo(baseIndex, 0x0094b717);
        W16(item + item_dwIndex, -1);
        W16(item + item_dwBaseIndex, -1);
        W8(item + item_dwCost, -1);
        if (baseItem >= 0)
        {
            W16(baseItem + item_dwIndex, I16(item + item_index));
            W8(baseItem + item_dwCost, U8(item + item_cost));
            W16(item + item_dwBaseIndex, I16(baseItem + item_index));
        }
        W8(item + item_cost, -1);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094b780: BG_UnlockablesParseSpecialtyInfo(item (ECX)): only a group-14 (specialty) item, while fewer than
    // 32 collections exist: specialtyCollection[n] = {index, perks 0, 0}, n + 1; the reference (column 4, I_strncpyz
    // 0x400) split at '|' (strtok): each BG_GetPerkIndexForName (00412b30) other than 0x3f sets its perk bit.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesParseSpecialtyInfo(int item)
    {
        if (I32(item + item_group) != ITEMGROUP_SPECIALTY)
            return;
        int n = I32(numSpecialtyCollectionOffset);
        if (n >= 0x20)
            return;
        int coll = specialtyCollectionOffset + n * 12;
        W32(numSpecialtyCollectionOffset, n + 1);
        W32(coll, I16(item + item_index));
        W32(coll + 4, 0);
        W32(coll + 8, 0);
        byte[]? reference = BG_UnlockablesGetColStringForItemIndex(I16(item + item_index), 4);
        var local = new byte[0x400];
        I_strncpyz(local, reference ?? [], reference == null, 0x400);
        var tok = strtok(new BgCharPtr(local, 0), "|"u8);
        while (!tok.IsNull)
        {
            int perk = BgPerks.BG_GetPerkIndexForName(CStr(tok));
            if (perk != 0x3f)
            {
                int at = coll + 4 + (perk >> 5) * 4;
                W32(at, I32(at) | (1 << (perk & 31)));
            }
            tok = strtok(BgCharPtr.Null, "|"u8);
        }
    }

    // t6mp 009493f0: BG_UnlockablesHashItemGroupNames: s_itemGroupNameHashes[i] = the tolower hash of
    // s_itemGroupNames[i] (NULL -> 0).
    void BG_UnlockablesHashItemGroupNames()
    {
        for (int i = 0; i < ITEMGROUP_COUNT; ++i)
            s_itemGroupNameHashes[i] = HashLower(s_itemGroupNames[i], false);
    }

    // t6mp 0061b9f0: BG_UnlockablesBuildBonusCardNameHash: s_bonusCardNameHashes[i] = the tolower hash of
    // s_bonusCardNames[i] (NULL -> 0).
    void BG_UnlockablesBuildBonusCardNameHash()
    {
        for (int i = 0; i < 8; ++i)
            s_bonusCardNameHashes[i] = HashLower(s_bonusCardNames[i], false);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094ab10: BG_UnlockablesBuildDefaultClasses(defaults): defaultClassLoadouts all -1. For every valid item
    // and every class k (0..14) in its defaultClassBits:
    //   * a primary / secondary: loadouts[k][slot] = index; with defaultAttachmentBits[k] set, attachment ids 1..29 in
    //     order whose bit is set and that the item lists (the first attachments[] position j) fill loadouts[k][1 or
    //     11 + n] = j, at most 3 for a primary (slot 0) and 2 for a secondary;
    //   * a specialty (group 14): the first -1 among slots slot, slot + 3, ... <= 0x1a;
    //   * a bonus card (group 18): the first -1 among slots 37..39; a killstreak (group 19): among 40..43;
    //   * anything else with a named slot (<= 0x2b) still -1: the index; a grenade / equipment also stores its count
    //     (defaultCount[k]) in its count slot (GetCountSlot 0094aa30, when not -1) and the status slots (0094aa70).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesBuildDefaultClasses(byte[] defaults)
    {
        for (int i = 0; i < TOTAL_CLASS_COUNT * LOADOUTSLOT_COUNT; ++i)
            SetDefaultClassLoadout(i, -1);
        for (int itemIndex = 0; itemIndex < MAX_ITEMS; ++itemIndex)
        {
            int item = ItemOffset(itemIndex);
            if (!ItemIsValid(item))
                continue;
            uint bit = 1;
            for (int k = 0; k < TOTAL_CLASS_COUNT; ++k, bit = (bit << 1) | (bit >> 31))
            {
                int row = k * LOADOUTSLOT_COUNT;
                if (((uint)I32(item + item_defaultClassBits) & bit) == 0)
                    continue;
                int slot = I32(item + item_loadoutSlot);
                short index = I16(item + item_index);
                if (BG_UnlockablesIsPrimaryOrSecondary(item))
                {
                    SetDefaultClassLoadout(slot + row, index);
                    uint attachmentBits = (uint)BinaryPrimitives.ReadInt32LittleEndian(defaults.AsSpan((itemIndex * 0x13 + k) * 4));
                    if (attachmentBits == 0)
                        continue;
                    int max = slot == 0 ? 3 : 2;
                    int first = slot == 0 ? 1 : 0xb;
                    int n = 0;
                    uint mask = 2;
                    for (int a = 1; a < 0x1e; ++a, mask = (mask << 1) | (mask >> 31))
                    {
                        if ((attachmentBits & mask) == 0)
                            continue;
                        int count = U8(item + item_numAttachments);
                        for (int j = 0; j < count; ++j)
                        {
                            if ((sbyte)U8(item + item_attachments + j) != a)
                                continue;
                            SetDefaultClassLoadout(row + first + n, j);
                            ++n;
                            break;
                        }
                        if (n >= max)
                            break;
                    }
                    continue;
                }
                int group = I32(item + item_group);
                if (group == ITEMGROUP_SPECIALTY)
                {
                    for (int s = slot; s <= 0x1a; s += 3)
                    {
                        if (DefaultClassLoadout(row + s) == -1)
                        {
                            SetDefaultClassLoadout(row + s, index);
                            break;
                        }
                    }
                    continue;
                }
                if (group == ITEMGROUP_BONUSCARD)
                {
                    for (int s = 0x25; s <= 0x27; ++s)
                    {
                        if (DefaultClassLoadout(row + s) == -1)
                        {
                            SetDefaultClassLoadout(row + s, index);
                            break;
                        }
                    }
                    continue;
                }
                if (group == ITEMGROUP_KILLSTREAK)
                {
                    for (int s = 0x28; s <= 0x2b; ++s)
                    {
                        if (DefaultClassLoadout(row + s) == -1)
                        {
                            SetDefaultClassLoadout(row + s, index);
                            break;
                        }
                    }
                    continue;
                }
                if (slot == -1 || (uint)slot > 0x2b || s_loadoutNames[slot] == null)
                    continue;
                if (DefaultClassLoadout(row + slot) != -1)
                    continue;
                SetDefaultClassLoadout(row + slot, index);
                if (!BG_UnlockablesIsGrenadeOrEquipment(item))
                    continue;
                int countSlot = BG_UnlockablesGetCountSlot(item);
                if (countSlot == -1)
                    continue;
                sbyte defaultCount = (sbyte)defaults[itemIndex * DEFAULT_CLASS_INFO_SIZE + 0x3c + k];
                SetDefaultClassLoadout(row + countSlot, defaultCount);
                BG_UnlockablesHandleDefaultGrenadeStatus(slot, defaultCount, k);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094aa70: BG_UnlockablesHandleDefaultGrenadeStatus(slot (EAX), count, class): slot 0x1b ->
    // "primarygrenadestatus", 0x20 -> "specialgrenadestatus", else nothing. For n = 1..3: the slot named va("%s%d",
    // prefix, n) (s_loadoutNames 0..0x2b, I_stricmp) gets 1 when n - 1 < count, else 0.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesHandleDefaultGrenadeStatus(int slot, int count, int loadoutClass)
    {
        byte[] prefix;
        if (slot == 0x1b)
            prefix = "primarygrenadestatus"u8.ToArray();
        else if (slot == 0x20)
            prefix = "specialgrenadestatus"u8.ToArray();
        else
            return;
        for (int n = 0; n < 3; ++n)
        {
            byte[] name = [.. prefix, (byte)('1' + n)];
            for (int s = 0; s < LOADOUTSLOT_COUNT; ++s)
            {
                if (s_loadoutNames[s] is { } ln && I_stricmp(name, ln) == 0)
                {
                    SetDefaultClassLoadout(loadoutClass * LOADOUTSLOT_COUNT + s, n < count ? 1 : 0);
                    break;
                }
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094bcf0: BG_UnlockablesBuildDefaultItems: per named slot (s_loadoutNames, 0..43): defaultItems[slot] =
    // 0 for the specialty slots 0x15..0x1a, GetItemIndexFromName("killstreak_null") for 0x28..0x2b, else
    // GetItemIndexFromName("weapon_null") (looked up for every slot).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesBuildDefaultItems()
    {
        for (int slot = 0; slot < LOADOUTSLOT_COUNT; ++slot)
        {
            int value = (ushort)BG_UnlockablesGetItemIndexFromName("weapon_null"u8);
            uint e = (uint)(slot - 0x15);
            if (s_loadoutNames[slot] == null)
                continue;
            if (e <= 5)
                value = 0;
            else if (e - 0x13 <= 3)
                value = (ushort)BG_UnlockablesGetItemIndexFromName("killstreak_null"u8);
            W16(defaultItemsOffset + slot * 2, value);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094bc80: BG_UnlockablesBuildActualDefaultItems: as 0094bcf0 but a slot that is neither a specialty nor a
    // killstreak slot RETURNS (the unsigned test fails at slot 0 already, after the "weapon_null" lookup), so
    // actualDefaultItems stays zero.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesBuildActualDefaultItems()
    {
        for (int slot = 0; slot < LOADOUTSLOT_COUNT; ++slot)
        {
            _ = BG_UnlockablesGetItemIndexFromName("weapon_null"u8);
            uint e = (uint)(slot - 0x15);
            if (s_loadoutNames[slot] == null)
                continue;
            int value;
            if (e <= 5)
                value = 0;
            else if (e - 0x13 <= 3)
                value = (ushort)BG_UnlockablesGetItemIndexFromName("killstreak_null"u8);
            else
                return;
            W16(actualDefaultItemsOffset + slot * 2, value);
        }
    }

    // t6mp 00949450: BG_UnlockablesBuildClanTagFeatureRows: table = StringTable_GetAsset_FastFile
    // ("mp/clantagfeatures.csv") (NULL -> done); for i = 0..255: clanTagFeatureRows[i] = the row of va("%d", i) in
    // column 0 (0048ae20); a found row sets numClanTagFeatures = i.
    void BG_UnlockablesBuildClanTagFeatureRows()
    {
        T6StringTable table = Assets.GetStringTable("mp/clantagfeatures.csv");
        for (int i = 0; i < 0x100; ++i)
        {
            int row = table.LookupRowNumForValue(0, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            W32(clanTagFeatureRowsOffset + i * 4, row);
            if (row != -1)
                W32(numClanTagFeaturesOffset, i);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094b840: BG_UnlockablesBuildGunLevels: table = core asset 14 (mp/gunlevels.csv). Every row whose column 2
    // names an item (GetItemIndexFromRef): gunLevelRows[n] = {itemIndex, rankID atoi(col 0), rewardXP atoi(col 4),
    // targetXP atoi(col 1), attachment BG_GetAttachmentIndex(col 3) when non-empty else 0}, n + 1 (a short; retail
    // does not bound it). qsort (00a730f0) by (itemIndex, rankID) (00949360). Then for each row i: its item's
    // attachment slot j (the first attachments[j] == attachment, j < numAttachments[0]) gets gunLevelIndex[j] = i when
    // the row has an attachment and a targetXP; the first row of each item sets item.firstGunLevelRow.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesBuildGunLevels()
    {
        T6StringTable table = BG_GetCoreAsset_desc(14);
        int rows = table.RowCount;
        for (int row = 0; row < rows; ++row)
        {
            int index = BG_UnlockablesGetItemIndexFromRef(table.GetColumnValueForRow(row, 2));
            if (index == -1)
                continue;
            int r = gunLevelRowsOffset + I16(numGunLevelRowsOffset) * 8;
            W8(r + 6, index);
            W8(r + 5, Atoi(table.GetColumnValueForRow(row, 0)));
            W16(r + 2, Atoi(table.GetColumnValueForRow(row, 4)));
            W16(r + 0, Atoi(table.GetColumnValueForRow(row, 1)));
            W8(r + 4, 0);
            byte[] attachment = table.GetColumnValueForRow(row, 3);
            if (attachment.Length > 0)
                W8(r + 4, Attachments.BG_GetAttachmentIndex(attachment, false));
            W16(numGunLevelRowsOffset, I16(numGunLevelRowsOffset) + 1);
        }
        qsort(s_unlockableItems, gunLevelRowsOffset, I16(numGunLevelRowsOffset), 8, (a, b) =>
        {
            int d = U8(a + 6) - U8(b + 6);
            return d != 0 ? d : U8(a + 5) - U8(b + 5);
        });
        int previous = -1;
        for (int i = 0; i < I16(numGunLevelRowsOffset); ++i)
        {
            int r = gunLevelRowsOffset + i * 8;
            int index = U8(r + 6);
            int item = BG_UnlockablesGetItemInfo(index, 0x0094b952);
            if (item >= 0)
            {
                int attachment = U8(r + 4);
                if (attachment != 0 && U16(r) != 0)
                {
                    int count = U8(item + item_numAttachments);
                    for (int j = 0; j < count; ++j)
                    {
                        if ((sbyte)U8(item + item_attachments + j) == attachment)
                        {
                            W16(item + item_gunLevelIndex + j * 2, i);
                            break;
                        }
                    }
                }
            }
            if (index != previous)
            {
                previous = index;
                if (item >= 0)
                    W32(item + item_firstGunLevelRow, (int)(s_unlockableItemsAddress + (uint)r));
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00644eb0: BG_UnlockablesBuildUnlockMapping(tableName): unlockMappings zeroed (0xa0); table =
    // StringTable_GetAsset_FastFile(tableName) (NULL -> done); itemGroupToUnlock[20] = -1. For each unlock i = 0..19
    // whose row (va("%d", i) in column 0) exists: unlockMappings[i] = {column 2, column 3}; a non-empty column 1 is a
    // group list (Com_BeginParseSession "grouplist", not space delimited, Com_ParseOnLine): each group g <= 0x13
    // (GetItemGroupFromName) gets itemGroupToUnlock[g] = i and itemGroupCount[i]++ (itemGroupCount is never reset).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesBuildUnlockMapping(string tableName)
    {
        Array.Clear(unlockMappingName);
        Array.Clear(unlockMappingLocString);
        T6StringTable table = Assets.GetStringTable(tableName);
        Array.Fill(itemGroupToUnlock, -1);
        for (int i = 0; i < 20; ++i)
        {
            int row = table.LookupRowNumForValue(0, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (row == -1)
                continue;
            unlockMappingName[i] = table.GetColumnValueForRow(row, 2);
            unlockMappingLocString[i] = table.GetColumnValueForRow(row, 3);
            byte[] list = table.GetColumnValueForRow(row, 1);
            if (list.Length == 0)
                continue;
            Com_BeginParseSession("grouplist"u8.ToArray());
            Com_SetSpaceDelimited(false);
            var data = BgCharPtr.Of(list);
            var token = Com_ParseOnLine(ref data);
            while (!data.IsNull)
            {
                int g = BG_UnlockablesGetItemGroupFromName(token.Token);
                if ((uint)g <= 0x13)
                {
                    itemGroupToUnlock[g] = i;
                    itemGroupCount[i] += 1;
                }
                token = Com_ParseOnLine(ref data);
            }
            Com_EndParseSession();
        }
    }
}
