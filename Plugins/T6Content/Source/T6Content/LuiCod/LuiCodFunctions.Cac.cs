using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// CREATE A CLASS / SCORESTREAKS: the Engine bindings the CAC menus reach (ui_mp/t6/menus/cac*.lua, cacutility.lua,
// ui/t6/classpreview.lua, ...) and the bg_unlockable_items_mp functions behind them, transcribed from the decrypted
// t6mp image (an address banner above every function). The engine's recovered bg_unlockable_items_mp.obj
// (Game/Shared/Modules, the dedicated server's build: other addresses) was read for the names; the reference's
// lui_cod_seam_client.cpp "RECOVERY FIX" bodies for orientation only (t6mp decides: e.g. GetMaxAllocation subtracts
// the LOCKED allocation slots, not the unlocked ones).
//
// The CAC root (CACRoot {uchar *buffer; ddlState_t *state}) is BgCacRoot. Offline (the SYSTEM LINK / LOCAL lobbies) the
// loadouts live in the gamer profile's exe buffer (GamerProfile_GetCACRoot 005fbe40); the preset classes of a custom
// game in the gametype settings (0069d220). The online stats buffers (LiveStats_GetCACRoot 00497f70, the
// itemStats / unlock bits) are Demonware's: loud traps.
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>t6mp 0326a9a4: the item indices of FEATURE_ALLOCATION_SLOT_1..3 (006bf850's cache; 0 / -1 = look up
    /// again).</summary>
    public readonly int[] s_allocationSlotItems_desc = new int[3];

    /// <summary>t6mp 0326a9c4 bit 0 / 0326a9c0: 004eae50's once-only "feature_cac" item lookup.</summary>
    public bool s_featureCacItemLookedUp_desc;
    public int s_featureCacItem_desc;
}

internal static partial class LuiCodFunctions
{
    /// <summary>The inlined item test of the CAC functions: index &lt; 0x100 (signed), != -1 and isValid (+0xb bit 2);
    /// an index below -1 reads before the table in retail (a loud trap).</summary>
    static int CacItemInfo(int index, uint address) => Unlockables.BG_UnlockablesGetItemInfo(index, address);

    // ===========================================================================================================
    // t6mp 0054d180: BG_UnlockablesAreAllItemsUnlocked_desc: GameModeIsMode(6) -> 1; Live_IsOnlineModeEnabled
    // (0040ca80) -> 0; GameModeIsMode(2) -> 1; SessionModeIsMode(1) -> 1; not an online private session (0052f750)
    // -> 0; GameModeIsMode(5) -> 0; else 1.
    // ===========================================================================================================
    internal static bool BG_UnlockablesAreAllItemsUnlocked_desc()
    {
        if (LuiCodParty.GameModeIsMode(6))
            return true;
        if (LuiCodParty.Live_IsOnlineModeEnabled())
            return false;
        if (LuiCodParty.GameModeIsMode(2))
            return true;
        if (LuiCodParty.SessionModeIsMode(1))
            return true;
        if (!LuiCodParty.Session_IsOnlinePrivate_desc())
            return false;
        return !LuiCodParty.GameModeIsMode(5);
    }

    // ===========================================================================================================
    // t6mp 00683340: BG_UnlockablesIsItemNew(controller, item): no stats (LiveStorage_DoWeHaveAllStats 004b9f10) -> 0;
    // all items unlocked (0054d180) -> 0; locked (00707a60) -> 0; no item / allocationCost (+0xd) < 0 -> 0; else
    // DDL_MoveTo(the stats root, "itemStats", va("%d", item), "markedOld") and the stats buffer's value == 0: the
    // Demonware stats buffer (a loud trap here).
    // ===========================================================================================================
    internal static bool BG_UnlockablesIsItemNew(int controller, int item)
    {
        if (!LuiCodEngine.Current.liveStorageHaveAllStats)
            return false;
        if (BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        if (LuiCodUiExpr.BG_UnlockablesIsItemLocked_desc(controller, item))
            return false;
        int info = CacItemInfo(item, 0x00683378);
        if (info < 0 || (sbyte)Unlockables.U8(info + BgUnlockables.item_allocationCost) < 0)
            return false;
        return !LuiCodParty.LiveStats_ItemMarkedOld_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, null);   // 006833a6: itemStats.markedOld of the local stats file
    }

    // ===========================================================================================================
    // t6mp 006d8500: BG_UnlockablesClearItemNew(controller, item): only a new item (00683340); then itemStats.<item>.
    // markedOld = 1 in the stats buffer (unreachable without stats: 00683340 is 0 then).
    // ===========================================================================================================
    internal static void BG_UnlockablesClearItemNew(int controller, int item)
    {
        if (!BG_UnlockablesIsItemNew(controller, item))
            return;
        LuiCodParty.LiveStats_ItemMarkedOld_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, true);   // 006d851f: itemStats.markedOld = 1 in the local stats file
    }

    // ===========================================================================================================
    // t6mp 0069d220: Com_GametypeSettings_GetCACRoot_desc(root, team): {s_currentGametypeSettings (02560a10),
    // &s_cacLoadoutStates[team] (025608c0 + team * 0x14)}; team 0 is the first state.
    // ===========================================================================================================
    static BgCacRoot Com_GametypeSettings_GetCACRoot_desc(int team)
    {
        var settings = LuiCodEngine.Current.GametypeSettings;
        if ((uint)team >= (uint)settings.s_cacLoadoutStates.Length)
            throw new HksTrapException(0x0069d23a, $"Com_GametypeSettings_GetCACRoot: team {team} is outside s_cacLoadoutStates");
        return new BgCacRoot(settings.s_currentGametypeSettings, settings.s_cacLoadoutStates[team]);
    }

    // ===========================================================================================================
    // t6mp 005c1970: BG_UnlockablesGetLocalCACRoot(root, controller, class):
    //   * a preset class (class - 10 <= 4, unsigned): with teamCount > 1 (004031f0: Com_GametypeSettings_GetUInt(4)
    //     > 1) and presetClassesPerTeam (setting 5) != 0: 0042efe0(controller) (its result unused) and the team of
    //     cgArray->bgs.clientinfo[cgArray->clientNum] (+0x69a8c) -> the gametype root of that team; else team 0.
    //   * else the preset class being edited (005fdb50: 00d52c10) when it is not 10 -> the gametype root of that
    //     index;
    //   * else SessionModeIsMode(1) or GameModeIsMode(2) -> GamerProfile_GetCACRoot(root, controller) (005fbe40);
    //     otherwise LiveStats_GetCACRoot(root, controller, 0) (00497f70: the Demonware stats, a loud trap).
    // ===========================================================================================================
    internal static BgCacRoot BG_UnlockablesGetLocalCACRoot(int controller, int loadoutClass)
    {
        var e = LuiCodEngine.Current;
        if ((uint)(loadoutClass - 10) <= 4)
        {
            if (e.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4) > 1 &&
                e.GametypeSettings.Com_GametypeSettings_GetSettingUInt(5) != 0)
            {
                _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
                var cg = HudCgame(0x005c199e);
                cg.Read("clientinfo.team", "BG_UnlockablesGetLocalCACRoot (005c1970)");
                return Com_GametypeSettings_GetCACRoot_desc(cg.clientinfo[cg.clientNum].team);
            }
            return Com_GametypeSettings_GetCACRoot_desc(0);
        }
        int editing = e.gametypeSettingsEditingPresetClass;
        if (editing != 10)
            return Com_GametypeSettings_GetCACRoot_desc(editing);
        if (LuiCodParty.SessionModeIsMode(1) || LuiCodParty.GameModeIsMode(2))
            return BgUnlockables.GamerProfile_GetCACRoot(controller);
        int kind = LuiCodParty.GameModeIsMode(6) ? 2 : LuiCodParty.GameModeIsMode(1) ? 1 : 0;
        return LuiCodParty.LiveStats_GetCACRoot_NotRetail(controller, kind);   // 00497f70 / CustomMatch / League: the local stats file (LiveStatsLocal.cs)
    }

    // ===========================================================================================================
    // t6mp 00795530 (root in ESI): the killstreak slots' item: a root without buffer or state -> -1;
    // DDL_MoveTo(root->state, &state, 1, the slot's name (006fda40)) -> DDL_GetUInt(&state, root->buffer)
    // (0067de00); a failed move -> -1.
    // ===========================================================================================================
    static int BG_UnlockablesGetGlobalItemIndex_desc(BgCacRoot root, int slot)
    {
        if (root.buffer == null || root.rootState is not { } rootState)
            return -1;
        byte[] name = BgUnlockables.BG_GetLoadoutSlotName_desc(slot) ?? [];
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(rootState, ref state, name))
            return -1;
        return (int)DDL_GetUInt(ref state, root.buffer);
    }

    // ===========================================================================================================
    // t6mp 00795580 (root in ESI, slot in EAX, class pushed): a root without buffer or state -> -1;
    // DDL_MoveTo(root->state, &state, 3, "customClass", va("%d", class), the slot's name (006fda40; NULL for slot -1,
    // which DDL_MoveToName's member lookup copies as "" (I_strncpyz) and does not find)) -> DDL_GetUInt; else -1.
    // ===========================================================================================================
    static int BG_UnlockablesGetClassItemIndex_desc(BgCacRoot root, int slot, int loadoutClass)
    {
        if (root.buffer == null || root.rootState is not { } rootState || rootState.ddl == 0 || LuiCodEngine.Current.Assets == null)
            return -1;
        byte[] name = BgUnlockables.BG_GetLoadoutSlotName_desc(slot) ?? [];
        byte[] classText = LuiCodSeam.va("%d"u8, loadoutClass).Bytes.ToArray();
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(rootState, ref state, "customClass"u8.ToArray(), classText, name))
            return -1;
        return (int)DDL_GetUInt(ref state, root.buffer);
    }

    // ===========================================================================================================
    // t6mp 004176f0: BG_UnlockablesGetLoadoutItem(root, class, slot): no root buffer -> -1; the killstreak slots
    // 0x28..0x2b -> 00795530; else a preset class 10..14 is taken as class - 10, a slot + 1 above 0x2c (unsigned)
    // -> -1, else 00795580.
    // ===========================================================================================================
    internal static int BG_UnlockablesGetLoadoutItem(BgCacRoot root, int loadoutClass, int slot)
    {
        if (root.buffer == null)
            return -1;
        if ((uint)(slot - 0x28) <= 3)
            return BG_UnlockablesGetGlobalItemIndex_desc(root, slot);
        if ((uint)(loadoutClass - 10) <= 4)
            loadoutClass -= 10;
        if ((uint)(slot + 1) > 0x2c)
            return -1;
        return BG_UnlockablesGetClassItemIndex_desc(root, slot, loadoutClass);
    }

    // ===========================================================================================================
    // t6mp 0041f070: BG_UnlockablesGetClassItem(controller, class, slotName): root = 005c1970(controller, class);
    // slot = BG_UnlockablesGetLoadoutSlotFromString(slotName) (0043a930); -1 -> -1; else 004176f0.
    // ===========================================================================================================
    internal static int BG_UnlockablesGetClassItem(int controller, int loadoutClass, LuiCStr slotName)
    {
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        int slot = BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(slotName.IsNull ? default : slotName.Bytes);
        if (slot == -1)
            return -1;
        return BG_UnlockablesGetLoadoutItem(root, loadoutClass, slot);
    }

    // ===========================================================================================================
    // t6mp 005d6010: BG_UnlockablesSetClassItem(root, class, item, slotName): slot = 0043a930(slotName); the current
    // item (004176f0 inlined: no buffer -> -1, killstreak slots 00795530, a preset class 10..14 as class - 10, slot + 1
    // above 0x2c -> -1, else 00795580). Unchanged -> nothing. Else, with class + 1 <= 10 and slot + 1 <= 0x2c
    // (unsigned): a killstreak slot -> BG_UnlockablesSetGlobalItemIndex(root, slot, item) (00627190), otherwise
    // BG_UnlockablesSetItemIndex(root, class, slot, item) (005c1ec0); then (also when out of range) 0058d5c0(root,
    // class, item, slotName).
    // ===========================================================================================================
    internal static void BG_UnlockablesSetClassItem(BgCacRoot root, int loadoutClass, int item, LuiCStr slotName)
    {
        int slot = BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(slotName.IsNull ? default : slotName.Bytes);
        int current;
        if (root.buffer == null)
        {
            current = -1;
        }
        else if ((uint)(slot - 0x28) <= 3)
        {
            current = BG_UnlockablesGetGlobalItemIndex_desc(root, slot);
        }
        else
        {
            int readClass = loadoutClass >= 10 && loadoutClass <= 14 ? loadoutClass - 10 : loadoutClass;
            current = (uint)(slot + 1) > 0x2c ? -1 : BG_UnlockablesGetClassItemIndex_desc(root, slot, readClass);
        }
        if (current == item)
            return;
        if ((uint)(loadoutClass + 1) <= 0xa && (uint)(slot + 1) <= 0x2c)
        {
            if ((uint)(slot - 0x28) <= 3)
                BgUnlockables.BG_UnlockablesSetGlobalItemIndex(root, slot, item);
            else
                BgUnlockables.BG_UnlockablesSetItemIndex(root, loadoutClass, slot, item);
        }
        BG_UnlockablesClearWeaponOptions_desc(root, loadoutClass, item, slotName);
    }

    // ===========================================================================================================
    // t6mp 0058d5c0: BG_UnlockablesClearWeaponOptions_desc(root, class, item, slotName): only for the slot names
    // "primary" / "secondary" (I_stricmp 005b9a00): 005d6010(root, class, 0, name) for va("%sattachment%d", slot,
    // 1..3), "%scamo", "%sreticle", "%sreticlecolor", "%slens", "%stag", "%semblem" in that order.
    // ===========================================================================================================
    static void BG_UnlockablesClearWeaponOptions_desc(BgCacRoot root, int loadoutClass, int item, LuiCStr slotName)
    {
        _ = item;
        ReadOnlySpan<byte> slot = slotName.IsNull ? default : slotName.Bytes;
        if (BgParse.I_stricmp(slot, "primary"u8) != 0 && BgParse.I_stricmp(slot, "secondary"u8) != 0)
            return;
        byte[] name = slot.ToArray();
        for (int i = 1; i < 4; ++i)
            BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%sattachment%d"u8, HksPrintfArg.Str(name), i));
        BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%scamo"u8, HksPrintfArg.Str(name)));
        BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%sreticle"u8, HksPrintfArg.Str(name)));
        BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%sreticlecolor"u8, HksPrintfArg.Str(name)));
        BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%slens"u8, HksPrintfArg.Str(name)));
        BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%stag"u8, HksPrintfArg.Str(name)));
        BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCodSeam.va("%semblem"u8, HksPrintfArg.Str(name)));
    }

    // ===========================================================================================================
    // t6mp 0059ba80: BG_UnlockablesGetItemAttachmentAllocationCost(item, attachmentNum): attachmentNum 0 -> 0; no item
    // -> 0; 1 when attachmentNum <= numAttachments[0] (+0x2c, unsigned byte), else 0.
    // ===========================================================================================================
    static int BG_UnlockablesGetItemAttachmentAllocationCost(int item, int attachmentNum)
    {
        if (attachmentNum == 0)
            return 0;
        int info = CacItemInfo(item, 0x0059ba8e);
        if (info < 0)
            return 0;
        return Unlockables.U8(info + BgUnlockables.item_numAttachments) >= attachmentNum ? 1 : 0;
    }

    // ===========================================================================================================
    // t6mp 00973db0: LUI_CoD_LuaCall_GetAttachmentAllocationCost: exactly one argument -> the attachment's
    // allocationCost (006701b0) of _ftol2(tonumber(arg 1)) (0 when absent); otherwise
    // BG_UnlockablesGetItemAttachmentAllocationCost(item = arg 1, attachmentNum = arg 2) (0059ba80; each truncated,
    // 0 when absent). Push the number (cvtsi2ss). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973db0)]
    public static int LUI_CoD_LuaCall_GetAttachmentAllocationCost(uint L)
    {
        int cost;
        if (L_argbytes(L) == 8)
            cost = LuiCodEngine.Current.WeaponAttachments.BG_GetAttachmentAllocationCost_desc(lui_t0_tointeger(L, 1));
        else
            cost = BG_UnlockablesGetItemAttachmentAllocationCost(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2));
        lui_t0_pushnumber(L, cost);
        return 1;
    }

    // t6mp 0094a750 (slot in ECX): the count of a grenade slot: 0x1b -> the loadout item of 0x1c
    // (primarygrenadecount), 0x20 -> of 0x21 (specialgrenadecount); any other slot 1.
    static int BG_UnlockablesGetSlotCount_desc(int slot, BgCacRoot root, int loadoutClass) => slot switch
    {
        0x1b => BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x1c),
        0x20 => BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x21),
        _ => 1,
    };

    // ===========================================================================================================
    // t6mp 0094a7a0 (class in EDI): BG_UnlockablesGetAllocationCost(root, slot): item = 004176f0(root, class, slot);
    // -1 -> 0; no item (>= 0x100, not valid) or flag 1 (+0xb bit 0) -> 0; else allocationCost (+0xd, signed byte) *
    // 0094a750(slot).
    // ===========================================================================================================
    static int BG_UnlockablesGetAllocationCost(BgCacRoot root, int slot, int loadoutClass)
    {
        int item = BG_UnlockablesGetLoadoutItem(root, loadoutClass, slot);
        if (item == -1)
            return 0;
        int info = CacItemInfo(item, 0x0094a7c0);
        if (info < 0 || (Unlockables.U8(info + BgUnlockables.item_flags) & 1) != 0)
            return 0;
        int count = BG_UnlockablesGetSlotCount_desc(slot, root, loadoutClass);
        return (sbyte)Unlockables.U8(info + BgUnlockables.item_allocationCost) * count;
    }

    // ===========================================================================================================
    // t6mp 0041fb40: BG_UnlockablesGetUsedAllocation(root, class): the sum over slots 0..0x27 (jump tables 0041fc14 /
    // 0041fc24 / 0041fc40) of: the attachment slots 1..3 / 11..13 -> 0059ba80(the weapon (slot 0 / 10), the
    // attachment's item) when both are > -1, else 0; the slots 0, 10, 21..27, 32, 37..39 -> 0094a7a0(root, slot);
    // every other slot (4..9, 14..20, 28, 29..31, 33..36) nothing.
    // ===========================================================================================================
    internal static int BG_UnlockablesGetUsedAllocation(BgCacRoot root, int loadoutClass)
    {
        int total = 0;
        for (int slot = 0; slot < 0x28; ++slot)
        {
            int cost;
            switch (slot)
            {
                case 1:
                case 2:
                case 3:
                case 11:
                case 12:
                case 13:
                {
                    int attachment = BG_UnlockablesGetLoadoutItem(root, loadoutClass, slot);
                    int weapon = BG_UnlockablesGetLoadoutItem(root, loadoutClass, slot < 10 ? 0 : 10);
                    cost = attachment > -1 && weapon > -1 ? BG_UnlockablesGetItemAttachmentAllocationCost(weapon, attachment) : 0;
                    break;
                }
                case 0:
                case 10:
                case >= 21 and <= 27:
                case 32:
                case >= 37 and <= 39:
                    cost = BG_UnlockablesGetAllocationCost(root, slot, loadoutClass);
                    break;
                default:
                    continue;
            }
            total += cost;
        }
        return total;
    }

    // ===========================================================================================================
    // t6mp 00681ed0: LUI_CoD_FillCustomClassTable_desc(L, controller, class): root = 005c1970(controller, class); for
    // slot 0..0x2b with a root buffer: the item (the killstreak slots: a root state and DDL_MoveTo(state, 1, name) ->
    // DDL_GetUInt, else -1; the rest: a preset class 10..14 as class - 10, slot + 1 above 0x2c skipped, else
    // 00795580); an item other than 0 / -1 -> 006d39d0(the slot's name, item, LUI::luaVM): the number item set as
    // field name of the table below it. Then "allocationSpent" = BG_UnlockablesGetUsedAllocation(&root, class)
    // (0041fb40) the same way.
    // ===========================================================================================================
    static void LUI_CoD_FillCustomClassTable_desc(int controller, int loadoutClass)
    {
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        for (int slot = 0; slot < 0x2c; ++slot)
        {
            byte[]? name = BgUnlockables.BG_GetLoadoutSlotName_desc(slot);
            if (root.buffer == null)
                continue;
            int item;
            if ((uint)(slot - 0x28) <= 3)
            {
                item = BG_UnlockablesGetGlobalItemIndex_desc(root, slot);
            }
            else
            {
                int readClass = (uint)(loadoutClass - 10) <= 4 ? loadoutClass - 10 : loadoutClass;
                if ((uint)(slot + 1) > 0x2c)
                    continue;
                item = BG_UnlockablesGetClassItemIndex_desc(root, slot, readClass);
            }
            if (item != 0 && item != -1)
                LUI_CoD_SetTableNumber_desc(name ?? [], item);
        }
        LUI_CoD_SetTableNumber_desc("allocationSpent"u8, BG_UnlockablesGetUsedAllocation(root, loadoutClass));
    }

    // t6mp 006d39d0: push the number (float)value on LUI::luaVM (03271530), then lua_setfield(L, -2, name)
    // (00401ee0, a tail jump).
    static void LUI_CoD_SetTableNumber_desc(ReadOnlySpan<byte> name, int value)
    {
        uint L = Lui.Lui.LUI_luaVM;
        lui_t0_pushnumber(L, value);
        hks_setfield(L, -2, name);
    }

    // ===========================================================================================================
    // t6mp 006bf850: BG_UnlockablesGetNumLockedAllocationSlots_desc(controller): for i = 0..2 the item of
    // FEATURE_ALLOCATION_SLOT_<i + 1> (cached in 0326a9a4[i]; a cached 0 or -1 is looked up again with
    // BG_UnlockablesGetItemIndexFromRef 00636430 and stored); a found item (not 0 / -1) counts when
    // BG_UnlockablesIsItemLocked(controller, item) (00707a60, inlined: controller != 0 -> not locked; not available
    // (0041bcb0) -> locked; stats (004b9f10) -> the stats buffer's lock bit (006096c0)).
    // ===========================================================================================================
    static int BG_UnlockablesGetNumLockedAllocationSlots_desc(int controller)
    {
        var cache = LuiCodEngine.Current.s_allocationSlotItems_desc;
        int count = 0;
        for (int i = 0; i < 3; ++i)
        {
            int item = cache[i];
            if (item == 0 || item == -1)
            {
                item = Unlockables.BG_UnlockablesGetItemIndexFromRef(
                    LuiCodSeam.va("FEATURE_ALLOCATION_SLOT_%d"u8, i + 1).Bytes);
                cache[i] = item;
            }
            if (item == 0 || item == -1)
                continue;
            if (LuiCodUiExpr.BG_UnlockablesIsItemLocked_desc(controller, item))
                ++count;
        }
        return count;
    }

    // ===========================================================================================================
    // t6mp 0097cbb0: LUI_CoD_LuaCall_GetMaxAllocation: max = Com_GametypeSettings_GetUInt(6) (maxAllocation, 006c43c0);
    // with exactly one argument: max -= 006bf850(_ftol2(tonumber(arg 1))), a result <= 0 becoming 0. Push the number
    // (cvtsi2ss). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097cbb0)]
    public static int LUI_CoD_LuaCall_GetMaxAllocation(uint L)
    {
        int nargs = (int)(L_top(L) - L_base(L)) >> 3;
        int max = (int)LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_GetSettingUInt(6);
        if (nargs == 1)
        {
            int left = max - BG_UnlockablesGetNumLockedAllocationSlots_desc(lui_t0_tointeger(L, 1));
            max = left <= 0 ? 0 : left;
        }
        lui_t0_pushnumber(L, max);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 006acaa0: BG_UnlockablesDLCWeaponDisabled(item): no item -> 0; no content pack (+0xe) -> 0;
    // tu6_enableDLCWeapons (0325fd80) -> 0; else the pack's flag (knownContentPackData[pack].pack 00671690) not in the
    // available packs (006be230) -> 1, else 0.
    // ===========================================================================================================
    internal static bool BG_UnlockablesDLCWeaponDisabled(int item)
    {
        int info = CacItemInfo(item, 0x006acab1);
        if (info < 0)
            return false;
        int content = Unlockables.U8(info + BgUnlockables.item_dlcIndex);
        if (content == 0)
            return false;
        if (Dvars.Dvar_GetBool(Unlockables.tu6_enableDLCWeapons ??
                               throw new HksTrapException(0x006acad1, "tu6_enableDLCWeapons is not registered")))
            return false;
        int pack = LuiCodParty.s_knownContentPackData[content].Pack;
        return (LuiCodUiExpr.Content_GetAvailablePackFlags_desc() & pack) == 0;
    }

    /// <summary>The raw item record at index 0..256 (the item walks below read index 256, past itemTable, as retail
    /// does: its bytes are s_unlockableItems' next field).</summary>
    static int CacRawItem(int index) => BgUnlockables.ItemOffset(index);

    // ===========================================================================================================
    // t6mp 0094b510 (slot name in EAX; L and the callback pushed): BG_UnlockablesForEachItemInSlot_desc: NULL name ->
    // nothing; slot = 0043a930(name), -1 -> nothing. For item 0 .. 256 (the walk ends at 032689a4, one record past
    // itemTable): isValid (+0xb bit 2), loadoutSlot (+0x14) == slot, allocationCost (+0xd) >= 0, not
    // BG_UnlockablesDLCWeaponDisabled (006acaa0), and a killstreak (group +0x18 == 0x13) only with byte +0xf == 0 ->
    // callback(++count, item, L).
    // ===========================================================================================================
    static void BG_UnlockablesForEachItemInSlot_desc(LuiCStr slotName, uint L, Action<int, int, uint> callback)
    {
        if (slotName.IsNull)
            return;
        int slot = BgUnlockables.BG_UnlockablesGetLoadoutSlotFromString(slotName.Bytes);
        if (slot == -1)
            return;
        var u = Unlockables;
        int count = 0;
        for (int item = 0; item <= 0x100; ++item)
        {
            int rec = CacRawItem(item);
            if ((u.U8(rec + BgUnlockables.item_flags) & 4) == 0 || u.I32(rec + BgUnlockables.item_loadoutSlot) != slot)
                continue;
            if ((sbyte)u.U8(rec + BgUnlockables.item_allocationCost) < 0)
                continue;
            if (BG_UnlockablesDLCWeaponDisabled(item))
                continue;
            if (u.I32(rec + BgUnlockables.item_group) == 0x13 && u.U8(rec + BgUnlockables.item_sortKey) > 0)
                continue;
            callback(++count, item, L);
        }
    }

    // ===========================================================================================================
    // t6mp 006cbee0: BG_UnlockablesForEachItemInGroup_desc(name, L, callback): NULL name -> nothing; group =
    // BG_UnlockablesGetItemGroupFromName (0064fab0), -1 -> nothing. For item 1 .. 256 (the walk starts at item 1 and
    // ends at 032689a8, one record past itemTable): isValid, group (+0x18) == group, allocationCost >= 0, not
    // BG_UnlockablesDLCWeaponDisabled -> callback(++count, item, L).
    // ===========================================================================================================
    static void BG_UnlockablesForEachItemInGroup_desc(LuiCStr groupName, uint L, Action<int, int, uint> callback)
    {
        if (groupName.IsNull)
            return;
        int group = BgUnlockables.BG_UnlockablesGetItemGroupFromName(groupName.Bytes);
        if (group == -1)
            return;
        var u = Unlockables;
        int count = 0;
        for (int item = 1; item <= 0x100; ++item)
        {
            int rec = CacRawItem(item);
            if ((u.U8(rec + BgUnlockables.item_flags) & 4) == 0 || u.I32(rec + BgUnlockables.item_group) != group)
                continue;
            if ((sbyte)u.U8(rec + BgUnlockables.item_allocationCost) < 0)
                continue;
            if (BG_UnlockablesDLCWeaponDisabled(item))
                continue;
            callback(++count, item, L);
        }
    }

    // ===========================================================================================================
    // t6mp 00452e10: the item-list callback (count, item, L): with an L, 006d7540: push the numbers count and item,
    // settable(L, top - 3 (the table), top - 2, top - 1) (0045f060), top -= 2.
    // ===========================================================================================================
    static void LUI_CoD_ItemListAdd_desc(int count, int item, uint L)
    {
        if (L == 0)
            return;
        lui_t0_pushnumber(L, count);
        lui_t0_pushnumber(L, item);
        uint top = L_top(L);
        hks_settable(L, getobj(top - 24), getobj(top - 16), getobj(top - 8));
        L_settop(L, L_top(L) - 16);
    }

    // ===========================================================================================================
    // t6mp 00973460: LUI_CoD_LuaCall_GetUnlockablesBySlotName(slotName): the name lua_tolstring (NULL when absent);
    // lua_createtable(L, 0, 0); 006ebe50 -> 0094b510(name, L, 00452e10). Returns 1 (the table {[1..n] = item}).
    // ===========================================================================================================
    [LuiCodFunction(0x00973460)]
    public static int LUI_CoD_LuaCall_GetUnlockablesBySlotName(uint L)
    {
        LuiCStr slotName = lui_t0_tostring(L, 1);
        hks_createtable(L, 0, 0);
        BG_UnlockablesForEachItemInSlot_desc(slotName, L, LUI_CoD_ItemListAdd_desc);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009735b0: LUI_CoD_LuaCall_GetUnlockablesByGroupName(groupName): the name lua_tolstring (NULL when absent);
    // lua_createtable(L, 0, 0); 00476210 -> 006cbee0(name, L, 00452e10). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009735b0)]
    public static int LUI_CoD_LuaCall_GetUnlockablesByGroupName(uint L)
    {
        LuiCStr groupName = lui_t0_tostring(L, 1);
        hks_createtable(L, 0, 0);
        BG_UnlockablesForEachItemInGroup_desc(groupName, L, LUI_CoD_ItemListAdd_desc);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009734a0: LUI_CoD_LuaCall_HasDLCForItem([controller,] item): controller = Com_ControllerIndexes_GetPrimary
    // (00576cc0), or _ftol2(tonumber(arg 1)) when arg 1 is a number (00434d30); item = arg 2 truncated (0 when absent);
    // push the boolean BG_UnlockablesIsItemAvailable (0041bcb0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009734a0)]
    public static int LUI_CoD_LuaCall_HasDLCForItem(uint L)
    {
        int controller = LuiCodSeam.LUI_CoD_Seam_GetPrimaryControllerIndex();
        uint arg1 = lui_t0_arg(L, 1);
        if (arg1 != 0 && lui_cod_isnumber_obj(L, arg1))
            controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        lui_t0_pushboolean(L, LuiCodUiExpr.BG_UnlockablesIsItemAvailable_desc(controller, item) ? 1 : 0);
        return 1;
    }

    // The "new" tests (006ec3d0 / 004fd170 / 005bce90) open with 0054d180 inlined: all items unlocked -> 0. Past it they
    // scan the items' itemStats.markedOld in the Demonware stats buffer (00683340's test): a loud trap here.
    // O6: the scans are the recomp client's [recomp lui_cod_seam_client.cpp, RECOVERY FIX of t6mp 004fd170 / 006ec3d0 / 005bce90] over BG_UnlockablesIsItemNew (the local stats file's
    // itemStats.<item>.markedOld). The item table walk is 0 .. maxItem, valid items only.
    static int LoadoutSlotFromName_desc(LuiCStr name)
    {
        if (name.IsNull || name.Bytes.Length == 0)
            return -1;
        for (int slot = 0; slot < 44; ++slot)
        {
            byte[]? candidate = BgUnlockables.s_loadoutNames[slot];
            if (candidate != null && name.Bytes.SequenceEqual(candidate))
                return slot;
        }
        for (int slot = 0; slot < 44; ++slot)       // I_stricmp
        {
            byte[]? candidate = BgUnlockables.s_loadoutNames[slot];
            if (candidate != null && string.Equals(System.Text.Encoding.Latin1.GetString(name.Bytes), System.Text.Encoding.Latin1.GetString(candidate), StringComparison.OrdinalIgnoreCase))
                return slot;
        }
        return -1;
    }

    /// <summary>The valid items 0..maxItem (info offset, item index) of the unlockable table.</summary>
    static IEnumerable<(int Info, int Item)> ValidUnlockableItems_desc(int limit)
    {
        int max = Math.Min(Unlockables.maxItem, limit);
        for (int item = 0; item <= max; ++item)
        {
            int info = CacItemInfo(item, 0x00683378);
            if (info >= 0)
                yield return (info, item);
        }
    }

    static bool BG_UnlockablesIsLoadoutSlotNew_desc(int controller, LuiCStr slotName)
    {
        if (BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        int slot = LoadoutSlotFromName_desc(slotName);
        if (slot == -1)
            return false;
        foreach (var (info, item) in ValidUnlockableItems_desc(int.MaxValue))
        {
            if (Unlockables.I32(info + BgUnlockables.item_loadoutSlot) == slot && BG_UnlockablesIsItemNew(controller, item))
                return true;
        }
        return false;
    }

    internal static bool BG_UnlockablesWeaponGroupHasNewItem_desc(int controller, LuiCStr groupName, LuiCStr slotName)
    {
        if (BG_UnlockablesAreAllItemsUnlocked_desc() || groupName.IsNull || groupName.Bytes.Length == 0)
            return false;
        int group = BgUnlockables.BG_UnlockablesGetItemGroupFromName(groupName.Bytes);
        if (group == -1)
            return false;
        int slot = LoadoutSlotFromName_desc(slotName);
        foreach (var (info, item) in ValidUnlockableItems_desc(int.MaxValue))
        {
            if (Unlockables.I32(info + BgUnlockables.item_group) == group && BG_UnlockablesIsItemNew(controller, item) &&
                (slot == -1 || slot == Unlockables.I32(info + BgUnlockables.item_loadoutSlot)))
                return true;
        }
        return false;
    }

    static bool BG_UnlockablesIsAnythingInCACNew_desc(int controller)
    {
        if (BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        foreach (var (info, item) in ValidUnlockableItems_desc(0xff))
        {
            int slot = Unlockables.I32(info + BgUnlockables.item_loadoutSlot);
            if (slot != -1 && slot < 40 && BG_UnlockablesIsItemNew(controller, item))
                return true;
        }
        return false;
    }

    // ===========================================================================================================
    // t6mp 00974320: LUI_CoD_LuaCall_IsLoadoutSlotNew(controller, slotName): controller truncated (0 when absent), the
    // name lua_tolstring (NULL when absent); push the boolean BG_UnlockablesIsLoadoutSlotNew (006ec3d0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00974320)]
    public static int LUI_CoD_LuaCall_IsLoadoutSlotNew(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        LuiCStr slotName = lui_t0_tostring(L, 2);
        lui_t0_pushboolean(L, BG_UnlockablesIsLoadoutSlotNew_desc(controller, slotName) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009733c0: LUI_CoD_LuaCall_WeaponGroupHasNewItem(controller, groupName[, slotName]): controller truncated (0
    // when absent), the group lua_tolstring (NULL when absent), the third lua_tolstring only with exactly three
    // arguments (else NULL); push the boolean BG_UnlockablesWeaponGroupHasNewItem (004fd170). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009733c0)]
    public static int LUI_CoD_LuaCall_WeaponGroupHasNewItem(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        LuiCStr groupName = lui_t0_tostring(L, 2);
        LuiCStr slotName = L_argbytes(L) == 0x18 ? lui_t0_tostring(L, 3) : LuiCStr.Null;
        lui_t0_pushboolean(L, BG_UnlockablesWeaponGroupHasNewItem_desc(controller, groupName, slotName) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009744a0: LUI_CoD_LuaCall_IsAnythingInCACNew(controller): truncated (0 when absent); push the boolean
    // BG_UnlockablesIsAnythingInCACNew (005bce90). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009744a0)]
    public static int LUI_CoD_LuaCall_IsAnythingInCACNew(uint L)
    {
        lui_t0_pushboolean(L, BG_UnlockablesIsAnythingInCACNew_desc(lui_t0_tointeger(L, 1)) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00978290: LUI_CoD_LuaCall_GetPermanentUnlockCount(controller) and 00978300: IsItemPermanentlyUnlocked
    // (controller, item): the stats buffer (LiveStorage_GetStatsBufferWithCaller 0056e750, which also raises the
    // MPUI_STATS_ABSENT popup when the stats are missing) and its prestige-token counts (00587d60 / 00547330): the
    // Demonware stats, loud traps.
    // ===========================================================================================================
    [LuiCodFunction(0x00978290)]
    public static int LUI_CoD_LuaCall_GetPermanentUnlockCount(uint L)
    {
        // [B-unproven] (recomp client seam, helper 00587d60): prestige tokens 1..PLEVEL whose itemUnlocked is still 0; 0 without a buffer.
        // NOT RETAIL: the buffer is the local stats file (retail 0056e750 raises MPUI_STATS_ABSENT when the stats are missing).
        _ = lui_t0_tointeger(L, 1);
        lui_t0_pushnumber(L, LuiCodParty.BG_UnlockablesGetPermanentUnlockCount_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail));
        return 1;
    }

    [LuiCodFunction(0x00978300)]
    public static int LUI_CoD_LuaCall_IsItemPermanentlyUnlocked(uint L)
    {
        // Arguments (controller, item) [B-unproven: the recomp client seam; helper 00547330].
        _ = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        var buffer = LuiCodEngine.Current.liveStatsBuffer_notRetail;
        lui_t0_pushboolean(L, buffer != null && LuiCodParty.BG_UnlockablesIsItemPermanentlyUnlockedFromBuffer_NotRetail(buffer, item) ? 1 : 0);
        return 1;
    }
    // ===========================================================================================================
    // t6mp 00973530: LUI_CoD_LuaCall_GetMaxAmmoForItem(item): va("%s%s", the item's reference (00467b90: column 4),
    // "_mp"); BG_GetWeaponIndexForName (00597c70 -> 004b4270(name, 0)); bg_weaponVariantDefs[index & 0xff]->weapDef
    // (005846f0); a weapon def -> push the number maxAmmo (+0x3cc), 1; else 0 (nothing pushed).
    // ===========================================================================================================
    [LuiCodFunction(0x00973530)]
    public static int LUI_CoD_LuaCall_GetMaxAmmoForItem(uint L)
    {
        int item = lui_t0_tointeger(L, 1);
        byte[]? refName = Unlockables.BG_UnlockablesGetColStringForItemIndex(item, 4);
        var e = LuiCodEngine.Current;
        if (refName == null || refName.Length == 0 || e.Assets == null)
            return 0;
        if (Dvars.Current.Dvar_FindVar("fs_game"u8) == null)
            return 0;
        byte[] suffix = e.ModeProfile.IsZombies ? "_zm"u8.ToArray() : "_mp"u8.ToArray();
        byte[] fullName = [.. refName, .. suffix];
        uint weapon = e.Weapons.BG_GetWeaponForName(fullName, null);
        if (weapon == 0)
            return 0;
        uint variant = e.Weapons.BG_GetWeaponVariantDef(weapon);
        if (variant == 0)
            return 0;
        uint weapDef = e.Assets.Database.Memory.U32(variant + T6.Content.Loader.L.WeaponVariantDef.weapDef);
        if (weapDef == 0)
            return 0;
        int maxAmmo = e.Assets.Database.Memory.I32(weapDef + T6.Content.Loader.L.WeaponDef.iMaxAmmo);
        lui_t0_pushnumber(L, maxAmmo);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 004eae50: BG_UnlockablesGetCustomClassCount(controller): the item of "feature_cac" (00636430, looked up once:
    // guard 0326a9c4 bit 0, value 0326a9c0); count = 5 when it is not -1, else 0. GameModeIsMode(6), an online
    // private session (0052f750), GameModeIsMode(2) or SessionModeIsMode(1) -> 5. Else the stats buffer
    // (LiveStorage_GetStatsBufferWithCaller 0056e750, "BG_UnlockablesGetCustomClassCount" line 0xb29) and, when there
    // is one, its count (006f4be0): the Demonware stats (a loud trap).
    // ===========================================================================================================
    internal static int BG_UnlockablesGetCustomClassCount(int controller)
    {
        var e = LuiCodEngine.Current;
        if (!e.s_featureCacItemLookedUp_desc)
        {
            e.s_featureCacItemLookedUp_desc = true;
            e.s_featureCacItem_desc = Unlockables.BG_UnlockablesGetItemIndexFromRef("feature_cac"u8);
        }
        int count = e.s_featureCacItem_desc != -1 ? 5 : 0;
        if (LuiCodParty.GameModeIsMode(6) || LuiCodParty.Session_IsOnlinePrivate_desc() ||
            LuiCodParty.GameModeIsMode(2) || LuiCodParty.SessionModeIsMode(1))
            return 5;
        // The stats arm (0056e750 -> 006f4be0, server 00859d60 BG_UnlockablesGetCustomClassCountFromBuffer [B-unproven]): the local stats file's buffer;
        // 5 plus one per spent prestige token of the extra-CAC type (PLEVEL tokens; the token type names are not transcribed, so a prestige
        // account counts 5 here), at most 10; no buffer -> the feature_cac count above.
        _ = controller;
        return LuiCodEngine.Current.liveStatsBuffer_notRetail != null ? 5 : count;
    }

    // ===========================================================================================================
    // t6mp 00978400: LUI_CoD_LuaCall_GetCustomClassCount(controller): truncated (0 when absent); push the number
    // BG_UnlockablesGetCustomClassCount (004eae50). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00978400)]
    public static int LUI_CoD_LuaCall_GetCustomClassCount(uint L)
    {
        lui_t0_pushnumber(L, BG_UnlockablesGetCustomClassCount(lui_t0_tointeger(L, 1)));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009732c0: LUI_CoD_LuaCall_AreAllItemsUnlocked (also Engine.AreAllItemsFree): push the boolean 0054d180().
    // Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009732c0)]
    public static int LUI_CoD_LuaCall_AreAllItemsUnlocked(uint L)
    {
        lui_t0_pushboolean(L, BG_UnlockablesAreAllItemsUnlocked_desc() ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009732f0: LUI_CoD_LuaCall_IsItemNew(controller, item): both truncated (0 when absent); push the boolean
    // BG_UnlockablesIsItemNew (00683340). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009732f0)]
    public static int LUI_CoD_LuaCall_IsItemNew(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        lui_t0_pushboolean(L, BG_UnlockablesIsItemNew(controller, item) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00973360: LUI_CoD_LuaCall_SetItemAsOld(controller, item): both truncated (0 when absent);
    // BG_UnlockablesClearItemNew (006d8500). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00973360)]
    public static int LUI_CoD_LuaCall_SetItemAsOld(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        BG_UnlockablesClearItemNew(controller, item);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00973110: LUI_CoD_LuaCall_GetCustomClass(controller, class): both truncated (0 when absent);
    // lua_createtable(L, 0, 0) (00702310); 00681ed0 fills it. Returns 1 (the table).
    // ===========================================================================================================
    [LuiCodFunction(0x00973110)]
    public static int LUI_CoD_LuaCall_GetCustomClass(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        hks_createtable(L, 0, 0);
        LUI_CoD_FillCustomClassTable_desc(controller, loadoutClass);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00973230: LUI_CoD_LuaCall_GetClassItem(controller, class, slotName): the first two truncated (0 when
    // absent), the name lua_tolstring (NULL when absent); push the number BG_UnlockablesGetClassItem (0041f070).
    // Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973230)]
    public static int LUI_CoD_LuaCall_GetClassItem(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        LuiCStr slotName = lui_t0_tostring(L, 3);
        lui_t0_pushnumber(L, BG_UnlockablesGetClassItem(controller, loadoutClass, slotName));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00973180: LUI_CoD_LuaCall_SetClassItem(controller, class, slotName, item): controller / class truncated (0
    // when absent), the name lua_tolstring (NULL when absent), item truncated (0 when absent); an item of -1 does
    // nothing. Else root = 005c1970(controller, class) and 005d6010(&root, class, item, slotName). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00973180)]
    public static int LUI_CoD_LuaCall_SetClassItem(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        LuiCStr slotName = lui_t0_tostring(L, 3);
        int item = lui_t0_tointeger(L, 4);
        if (lui_t0_arg(L, 4) != 0 && item == -1)
            return 0;
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        BG_UnlockablesSetClassItem(root, loadoutClass, item, slotName);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00975e60: LUI_CoD_LuaCall_GetUsedAllocation(controller, class): push BG_UnlockablesGetUsedAllocation.
    // Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00975e60)]
    public static int LUI_CoD_LuaCall_GetUsedAllocation(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        lui_t0_pushnumber(L, BG_UnlockablesGetUsedAllocation(root, loadoutClass));
        return 1;
    }

    static readonly byte[][] s_bonusCardSlotNames =
    [
        "bonuscard1"u8.ToArray(),
        "bonuscard2"u8.ToArray(),
        "bonuscard3"u8.ToArray(),
    ];

    internal static bool BG_UnlockablesEquipBonusCard_desc(int controller, int loadoutClass, int itemIndex)
    {
        if (itemIndex <= 0)
            return false;
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        for (int i = 0; i < 3; ++i)
        {
            if (BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x25 + i) == itemIndex)
                return true;
        }
        for (int i = 0; i < 3; ++i)
        {
            int existing = BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x25 + i);
            if (existing <= 0)
            {
                BG_UnlockablesSetClassItem(root, loadoutClass, itemIndex, LuiCStr.Copy(s_bonusCardSlotNames[i]));
                return true;
            }
        }
        return false;
    }

    internal static bool BG_UnlockablesUnequipBonusCard_desc(int controller, int loadoutClass, int itemIndex)
    {
        if (itemIndex <= 0)
            return false;
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        for (int i = 0; i < 3; ++i)
        {
            if (BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x25 + i) == itemIndex)
            {
                BG_UnlockablesSetClassItem(root, loadoutClass, 0, LuiCStr.Copy(s_bonusCardSlotNames[i]));
                return true;
            }
        }
        return false;
    }

    internal static bool BG_UnlockablesIsBonusCardInSet_desc(int controller, int loadoutClass, int itemIndex)
    {
        if (itemIndex <= 0)
            return false;
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        for (int i = 0; i < 3; ++i)
        {
            if (BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x25 + i) == itemIndex)
                return true;
        }
        return false;
    }

    static int ResolveBonusCardItemArg_desc(uint L, int argIndex)
    {
        uint obj = lui_t0_arg(L, argIndex);
        if (obj == 0)
            return 0;
        if (lui_cod_isnumber_obj(L, obj))
            return lui_t0_tointeger(L, argIndex);
        LuiCStr name = lui_t0_tostring(L, argIndex);
        if (name.IsNull || name.Bytes.Length == 0)
            return 0;
        int byRef = Unlockables.BG_UnlockablesGetItemIndexFromRef(name.Bytes);
        return byRef >= 0 ? byRef : Unlockables.BG_UnlockablesGetItemIndexFromName(name.Bytes, false);
    }

    // ===========================================================================================================
    // t6mp 00975d30: LUI_CoD_LuaCall_EquipBonusCard(controller, class, item | slotName, item). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00975d30)]
    public static int LUI_CoD_LuaCall_EquipBonusCard(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        if (L_argbytes(L) >= 0x20 && lui_t0_arg(L, 3) != 0 && !lui_cod_isnumber_obj(L, lui_t0_arg(L, 3)))
        {
            LuiCStr slotName = lui_t0_tostring(L, 3);
            int item = ResolveBonusCardItemArg_desc(L, 4);
            var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
            BG_UnlockablesSetClassItem(root, loadoutClass, item, slotName);
            return 0;
        }
        BG_UnlockablesEquipBonusCard_desc(controller, loadoutClass, ResolveBonusCardItemArg_desc(L, 3));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00975d50: LUI_CoD_LuaCall_UnequipBonusCard(controller, class, item | slotName). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00975d50)]
    public static int LUI_CoD_LuaCall_UnequipBonusCard(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        if (L_argbytes(L) >= 0x20 && lui_t0_arg(L, 3) != 0 && !lui_cod_isnumber_obj(L, lui_t0_arg(L, 3)))
        {
            LuiCStr slotName = lui_t0_tostring(L, 3);
            var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
            BG_UnlockablesSetClassItem(root, loadoutClass, 0, slotName);
            return 0;
        }
        BG_UnlockablesUnequipBonusCard_desc(controller, loadoutClass, ResolveBonusCardItemArg_desc(L, 3));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00975d70: LUI_CoD_LuaCall_IsBonusCardInSet(controller, class, itemOrRef): boolean. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00975d70)]
    public static int LUI_CoD_LuaCall_IsBonusCardInSet(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        int item = ResolveBonusCardItemArg_desc(L, 3);
        lui_t0_pushboolean(L, BG_UnlockablesIsBonusCardInSet_desc(controller, loadoutClass, item) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00975df0: LUI_CoD_LuaCall_GetCardSet(controller, class): table {[1..n] = bonusCardItemIndex}. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00975df0)]
    public static int LUI_CoD_LuaCall_GetCardSet(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int loadoutClass = lui_t0_tointeger(L, 2);
        var root = BG_UnlockablesGetLocalCACRoot(controller, loadoutClass);
        hks_createtable(L, 0, 0);
        int count = 0;
        for (int i = 0; i < 3; ++i)
        {
            int item = BG_UnlockablesGetLoadoutItem(root, loadoutClass, 0x25 + i);
            if (item > 0)
                LUI_CoD_ItemListAdd_desc(++count, item, L);
        }
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00973a10: LUI_CoD_LuaCall_GetCurrentTokens(controller): current unlock tokens from local stats. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973a10)]
    public static int LUI_CoD_LuaCall_GetCurrentTokens(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        int tokens = LuiCodParty.LiveStats_GetUnlockTokens_NotRetail(LuiCodParty.Live_EnsureLocalStats_NotRetail());
        lui_t0_pushnumber(L, tokens);
        return 1;
    }

    internal static void BG_UnlockablesPurchaseItem_NotRetail(int controller, int item)
    {
        _ = controller;
        int info = CacItemInfo(item, 0x00973aa0);
        if (info < 0)
            return;
        var buffer = LuiCodParty.Live_EnsureLocalStats_NotRetail();
        if (buffer == null)
            return;
        if (LuiCodParty.BG_UnlockablesIsItemPublicPurchased_NotRetail(buffer, item))
            return;
        int cost = (sbyte)Unlockables.U8(info + BgUnlockables.item_cost);
        if (cost > 0 && !BG_UnlockablesAreAllItemsUnlocked_desc())
        {
            int tokens = LuiCodParty.LiveStats_GetUnlockTokens_NotRetail(buffer);
            if (tokens > 0)
                LuiCodParty.LiveStats_SetUnlockTokens_NotRetail(buffer, Math.Max(0, tokens - cost));
        }
        LuiCodParty.LiveStats_SetItemPurchased_NotRetail(buffer, item, true);
    }

    // ===========================================================================================================
    // t6mp 00973aa0: LUI_CoD_LuaCall_PurchaseItem(controller, item): marks item purchased in local stats. Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00973aa0)]
    public static int LUI_CoD_LuaCall_PurchaseItem(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        BG_UnlockablesPurchaseItem_NotRetail(controller, item);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 0097f880: LUI_CoD_LuaCall_GetDLCNameForItem(item): DLC pak name (column 15 of mp/statstable.csv), or nil.
    // Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097f880)]
    public static int LUI_CoD_LuaCall_GetDLCNameForItem(uint L)
    {
        int item = lui_t0_tointeger(L, 1);
        int info = CacItemInfo(item, 0x0097f880);
        if (info < 0 || Unlockables.U8(info + BgUnlockables.item_dlcIndex) == 0)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        byte[]? pak = Unlockables.BG_UnlockablesGetColStringForItemIndex(item, 15);
        if (pak == null || pak.Length == 0 || pak[0] == 0)
            lui_t0_pushnil(L);
        else
            hks_pushlstring(L, pak);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00980c60: LUI_CoD_LuaCall_GetItemGroupName(item): s_itemGroupNames[group] for valid item, or nil. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00980c60)]
    public static int LUI_CoD_LuaCall_GetItemGroupName(uint L)
    {
        LuiCStr name = LuiCodSeam.LUI_CoD_T0Seam_GetItemGroupName(lui_t0_tointeger(L, 1));
        if (name.IsNull)
            lui_t0_pushnil(L);
        else
            hks_pushlstring(L, name.Bytes);
        return 1;
    }

    static int BG_UnlockablesGetItemAttachmentGunLevelRow_desc(int item, int attachmentNum)
    {
        int info = CacItemInfo(item, 0x009758a0);
        if (info < 0 || attachmentNum <= 0 || attachmentNum >= Unlockables.U8(info + BgUnlockables.item_numAttachments))
            return -1;
        int rowIdx = Unlockables.U16(info + BgUnlockables.item_gunLevelIndex + attachmentNum * 2);
        int numRows = Unlockables.I16(BgUnlockables.numGunLevelRowsOffset);
        if (rowIdx < 0 || rowIdx >= numRows)
            return -1;
        int r = BgUnlockables.gunLevelRowsOffset + rowIdx * 8;
        if (rowIdx == 0 && Unlockables.U8(r + 6) != item)
            return -1;
        return r;
    }

    // ===========================================================================================================
    // t6mp 009758a0 / 00975910 / 00975980: GetItemAttachmentXP / Rank / Reward(item, attachmentNum). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009758a0)]
    public static int LUI_CoD_LuaCall_GetItemAttachmentXP(uint L)
    {
        int r = BG_UnlockablesGetItemAttachmentGunLevelRow_desc(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2));
        lui_t0_pushnumber(L, r < 0 ? 0 : Unlockables.U16(r + 0));
        return 1;
    }

    [LuiCodFunction(0x00975910)]
    public static int LUI_CoD_LuaCall_GetItemAttachmentRank(uint L)
    {
        int r = BG_UnlockablesGetItemAttachmentGunLevelRow_desc(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2));
        lui_t0_pushnumber(L, r < 0 ? 0 : Unlockables.U8(r + 5));
        return 1;
    }

    [LuiCodFunction(0x00975980)]
    public static int LUI_CoD_LuaCall_GetItemAttachmentReward(uint L)
    {
        int r = BG_UnlockablesGetItemAttachmentGunLevelRow_desc(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2));
        lui_t0_pushnumber(L, r < 0 ? 0 : Unlockables.U16(r + 2));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00975860: LUI_CoD_LuaCall_GetKillstreakVariants(item): table of variant item indices. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00975860)]
    public static int LUI_CoD_LuaCall_GetKillstreakVariants(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        hks_createtable(L, 0, 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00977d90: LUI_CoD_LuaCall_GetIsEliteLockedForItemOption(controller, item, option): Elite service is
    // retired; always false. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00977d90)]
    public static int LUI_CoD_LuaCall_GetIsEliteLockedForItemOption(uint L)
    {
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009783a0: LUI_CoD_LuaCall_PermanentlyUnlockItem(controller, item): spends an available prestige token.
    // Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x009783a0)]
    public static int LUI_CoD_LuaCall_PermanentlyUnlockItem(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        LuiCodParty.BG_UnlockablesSpendPrestigeToken_NotRetail(LuiCodParty.Live_EnsureLocalStats_NotRetail(), item);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00978210: LUI_CoD_LuaCall_IsPrestigeTokenSpent(controller[, tokenIndex]): boolean. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00978210)]
    public static int LUI_CoD_LuaCall_IsPrestigeTokenSpent(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        int tokenIndex = L_argbytes(L) >= 16 ? lui_t0_tointeger(L, 2) : -1;
        bool spent = LuiCodParty.BG_UnlockablesIsPrestigeTokenSpent_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, tokenIndex);
        lui_t0_pushboolean(L, spent ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009759f0: LUI_CoD_LuaCall_GetRank(controller): player rank from local stats (0 without stats). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009759f0)]
    public static int LUI_CoD_LuaCall_GetRank(uint L)
    {
        int controller = L_argbytes(L) >= 8 ? lui_t0_tointeger(L, 1) : 0;
        lui_t0_pushnumber(L, LuiCodParty.Live_RankAndPrestige_NotRetail(controller).Rank);
        return 1;
    }
}
