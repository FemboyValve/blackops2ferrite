using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine bindings of the class editor's attachments and weapon options (bg_unlockable_items_mp's attachment /
// weapon-option half as the LUI calls it), transcribed from the decrypted t6mp image (an address banner above every
// function). Every binding reads its arguments with the inlined `base + n < top ? _ftol2(tonumber) : 0` idiom
// (lui_t0_tointeger).
//
// Stats: the "locked" / "new" tests read the Demonware stats buffer (LiveStorage_GetStatsBufferWithCaller 0056e750)
// once LiveStorage_DoWeHaveAllStats (004b9f10) holds, or after the all-items-unlocked test (0054d180, inlined) fails:
// those parts are loud traps. Offline (SYSTEM LINK) they are not reached, except where noted.
// ============================================================================
internal static partial class LuiCodFunctions
{
    static BgWeaponAttachments WeaponTables => LuiCodEngine.Current.WeaponAttachments;

    /// <summary>The inlined item test (index &lt; 0x100, != -1, isValid): the item's offset, or -1.</summary>
    static int AttachmentItemInfo(int item, uint address) => Unlockables.BG_UnlockablesGetItemInfo(item, address);

    // ===========================================================================================================
    // t6mp 006add30: BG_UnlockablesGetItemAttachment(item, n): a valid item and 0 < n < numAttachments[0] (+0x2c,
    // unsigned byte) -> (sbyte)attachments[n] (+0x32 + n); else 0.
    // ===========================================================================================================
    internal static int BG_UnlockablesGetItemAttachment(int item, int n)
    {
        int info = AttachmentItemInfo(item, 0x006add30);
        if (info < 0 || n <= 0 || n >= Unlockables.U8(info + BgUnlockables.item_numAttachments))
            return 0;
        return (sbyte)Unlockables.U8(info + BgUnlockables.item_attachments + n);
    }

    // t6mp 00592820 / 00503380 / 005a1f40 / 004a70c0: the attachment's displayName (+0) / description (+0x10) /
    // referenceName (+4) / imageName (+0xc) of s_weaponTableAttachments[index].values: an index below 0, at / past
    // s_numWeaponTableAttachments, of an invalid entry (+0x30) or >= 0x1e -> NULL.
    internal static byte[]? BG_GetAttachmentField_desc(int index, Func<BgWeaponAttachmentTableEntry, byte[]?> field)
    {
        var t = WeaponTables;
        if (index < 0 || index >= t.s_numWeaponTableAttachments || !t.s_weaponTableAttachments[index].isValid || index >= 0x1e)
            return null;
        return field(t.s_weaponTableAttachments[index].values);
    }

    // The five string bindings' tail: NULL -> nil, else pushlstring(s, strlen(s)) (005e1450). Returns 1.
    static int lui_attachment_pushstring(uint L, byte[]? s)
    {
        if (s == null)
            lui_t0_pushnil(L);
        else
            hks_pushlstring(L, s);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097fd10 / 0097fda0 / 0097fe30 / 0097fec0: Engine.GetAttachmentName / GetAttachmentDesc / GetAttachmentRef /
    // GetAttachmentImage(item, n): 006fb230 / 006d0920 / 005e0190 / 00949610, each the attachment of
    // BG_UnlockablesGetItemAttachment's test (inlined; 0 when it fails) handed to 00592820 / 00503380 / 005a1f40 /
    // 004a70c0; the string (nil for NULL). Returns 1.
    // ===========================================================================================================
    static int LUI_CoD_PushAttachmentField_desc(uint L, Func<BgWeaponAttachmentTableEntry, byte[]?> field)
    {
        int item = lui_t0_tointeger(L, 1);
        int n = lui_t0_tointeger(L, 2);
        return lui_attachment_pushstring(L, BG_GetAttachmentField_desc(BG_UnlockablesGetItemAttachment(item, n), field));
    }

    [LuiCodFunction(0x0097fd10)]
    public static int LUI_CoD_LuaCall_GetAttachmentName(uint L) => LUI_CoD_PushAttachmentField_desc(L, v => v.displayName);

    [LuiCodFunction(0x0097fda0)]
    public static int LUI_CoD_LuaCall_GetAttachmentDesc(uint L) => LUI_CoD_PushAttachmentField_desc(L, v => v.description);

    [LuiCodFunction(0x0097fe30)]
    public static int LUI_CoD_LuaCall_GetAttachmentRef(uint L) => LUI_CoD_PushAttachmentField_desc(L, v => v.referenceName);

    [LuiCodFunction(0x0097fec0)]
    public static int LUI_CoD_LuaCall_GetAttachmentImage(uint L) => LUI_CoD_PushAttachmentField_desc(L, v => v.imageName);

    // ===========================================================================================================
    // t6mp 0097ff50: Engine.GetAttachmentAttachPoint(item, n): 004304a0(BG_GetAttachmentPointIndexFromAttachment
    // (006b83c0) of BG_UnlockablesGetItemAttachment(item, n) (006add30)): point 6 -> NULL, else
    // s_attachmentPointNames[point] (0104b8d8); the string (nil for NULL). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097ff50)]
    public static int LUI_CoD_LuaCall_GetAttachmentAttachPoint(uint L)
    {
        int item = lui_t0_tointeger(L, 1);
        int n = lui_t0_tointeger(L, 2);
        int point = WeaponTables.BG_GetAttachmentPointIndexFromAttachment(BG_UnlockablesGetItemAttachment(item, n));
        return lui_attachment_pushstring(L, point == 6 ? null : BgWeaponAttachments.s_attachmentPointNames[point]);
    }

    // ===========================================================================================================
    // t6mp 00974040: Engine.GetItemAttachment(item, n): the number BG_UnlockablesGetItemAttachment(item, n)
    // (006add30). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00974040)]
    public static int LUI_CoD_LuaCall_GetItemAttachment(uint L)
    {
        int item = lui_t0_tointeger(L, 1);
        int n = lui_t0_tointeger(L, 2);
        lui_t0_pushnumber(L, BG_UnlockablesGetItemAttachment(item, n));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 004eb5c0: BG_AttachmentsCompatible_desc(a, b): either 0x1e (none) -> false; either 0 -> true. The LAST
    // s_weaponTableAttachments entry (of s_numWeaponTableAttachments, validity not tested) whose attachmentIndex is a,
    // and the last one that is b (cmove); a missing one -> false. Then 009551a0: bit b of a's compatibleAttachments
    // (+0x28, a 64-bit mask shifted by _allshl) and bit a of b's must both be set.
    // ===========================================================================================================
    internal static bool BG_AttachmentsCompatible_desc(int a, int b)
    {
        if (a == 0x1e || b == 0x1e)
            return false;
        if (a == 0 || b == 0)
            return true;
        var t = WeaponTables;
        int ia = -1, ib = -1;
        for (int i = 0; i < t.s_numWeaponTableAttachments; ++i)
        {
            int index = t.s_weaponTableAttachments[i].attachmentIndex;
            if (index == a)
                ia = i;
            if (index == b)
                ib = i;
        }
        if (ia == -1 || ib == -1)
            return false;
        return BG_AttachmentMaskHasBit_desc(t.s_weaponTableAttachments[ia].compatibleAttachments, b) &&
               BG_AttachmentMaskHasBit_desc(t.s_weaponTableAttachments[ib].compatibleAttachments, a);
    }

    // t6mp 009551a0 (the bit index in ECX): (_allshl(1, index) & mask) != 0 (a count of 64 or more shifts out).
    static bool BG_AttachmentMaskHasBit_desc(ulong mask, int index)
    {
        int count = index & 0xff;
        ulong bit = count >= 64 ? 0 : 1ul << count;
        return (mask & bit) != 0;
    }

    // ===========================================================================================================
    // t6mp 00973f90: Engine.AreAttachmentsCompatible(item, n1, n2): the boolean 004eb5c0(006add30(item, n1),
    // 006add30(item, n2)). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973f90)]
    public static int LUI_CoD_LuaCall_AreAttachmentsCompatible(uint L)
    {
        int item = lui_t0_tointeger(L, 1);
        int n1 = lui_t0_tointeger(L, 2);
        int n2 = lui_t0_tointeger(L, 3);
        int a = BG_UnlockablesGetItemAttachment(item, n1);
        int b = BG_UnlockablesGetItemAttachment(item, n2);
        lui_t0_pushboolean(L, BG_AttachmentsCompatible_desc(a, b) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00974100: Engine.GetNumWeaponOptions(group): the number 005fde00(group): group <= 5 (unsigned) ->
    // s_weaponOptionGroupCounts[group] (0326bd60), else 0. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00974100)]
    public static int LUI_CoD_LuaCall_GetNumWeaponOptions(uint L)
    {
        int group = lui_t0_tointeger(L, 1);
        lui_t0_pushnumber(L, BG_GetNumWeaponOptions_desc(group));
        return 1;
    }

    // t6mp 005fde00.
    static int BG_GetNumWeaponOptions_desc(int group) =>
        (uint)group <= 5 ? WeaponTables.s_weaponOptionGroupCounts[group] : 0;

    // t6mp 0043e710: BG_GetWeaponOptionIndex_desc(i, group): i < 005fde00(group) (signed) ->
    // s_weaponOptionGroupIndices[group * 100 + i] (0326bdf0), else -1.
    internal static int BG_GetWeaponOptionIndex_desc(int i, int group)
    {
        int count = (uint)group <= 5 ? WeaponTables.s_weaponOptionGroupCounts[group] : 0;
        if (i < 0 || i >= count)
            return -1;
        return WeaponTables.s_weaponOptionGroupIndices[group * 100 + i];
    }

    // ===========================================================================================================
    // t6mp 0059dd10: BG_UnlockablesIsItemAttachmentLocked(controller, item, n): LiveStats_GetIntPlayerStat (004b9400)
    // and LiveStats_GetXp (005a2020) run first (both 0 without stats); without stats (LiveStorage_DoWeHaveAllStats
    // 004b9f10) -> false. With stats: the stats buffer's attachment unlock (00949690): a loud trap.
    // ===========================================================================================================
    static bool BG_UnlockablesIsItemAttachmentLocked(int controller, int item, int n)
    {
        if (!LuiCodEngine.Current.liveStorageHaveAllStats)
            return false;
        return LuiCodParty.BG_UnlockablesIsItemAttachmentLockedFromBuffer_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, n);   // 0059dd42 -> 00949690: the local stats file
    }

    // ===========================================================================================================
    // t6mp 00973e60: Engine.GetItemAttachmentLocked(controller, item, n): the NUMBER 0 / 1 of 0059dd10. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973e60)]
    public static int LUI_CoD_LuaCall_GetItemAttachmentLocked(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int n = lui_t0_tointeger(L, 3);
        lui_t0_pushnumber(L, BG_UnlockablesIsItemAttachmentLocked(controller, item, n) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00480850: BG_UnlockablesItemOptionLocked(controller, item, option): returns false when all items are
    // unlocked, when option <= 0, or when stats are absent; otherwise checks weapon option unlock level/prestige
    // against local stats (non-trapping).
    // ===========================================================================================================
    internal static bool BG_UnlockablesItemOptionLocked(int controller, int item, int option)
    {
        _ = item;
        if (BG_UnlockablesAreAllItemsUnlocked_desc() || option <= 0)
            return false;
        if (Unlockables.tu7_itemOptionLockedCheck is { } checkDvar && !Dvars.Dvar_GetBool(checkDvar))
            return false;
        var table = WeaponTables;
        if (option >= table.s_weaponTableWeaponOptions.Length || !table.s_weaponTableWeaponOptions[option].isValid)
            return false;
        if (!LuiCodEngine.Current.liveStorageHaveAllStats || LuiCodEngine.Current.liveStatsBuffer_notRetail == null)
            return false;
        var values = table.s_weaponTableWeaponOptions[option].values;
        var (rank, prestige) = LuiCodParty.Live_RankAndPrestige_NotRetail(controller);
        if (values.unlockLvl > 0 && rank < values.unlockLvl)
            return true;
        if (values.unlockPLevel > 0 && prestige < values.unlockPLevel)
            return true;
        return false;
    }

    // ===========================================================================================================
    // t6mp 00973f00: Engine.GetItemOptionLocked(controller, item, option): the boolean 00480850. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00973f00)]
    public static int LUI_CoD_LuaCall_GetItemOptionLocked(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int option = lui_t0_tointeger(L, 3);
        lui_t0_pushboolean(L, BG_UnlockablesItemOptionLocked(controller, item, option) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 005515b0: BG_UnlockablesIsAttachmentNew(controller, item, n): all items unlocked (0054d180 inlined) ->
    // false; the attachment locked (0059dd10) -> false; no item -> false; else DDL_MoveTo(the stats root 0047dc50,
    // "itemStats", va("%d", item), "attachmentMarkedOld", the attachment's name 004646c0) and the stats buffer: a loud
    // trap.
    // ===========================================================================================================
    static bool BG_UnlockablesIsAttachmentNew(int controller, int item, int n)
    {
        if (BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        if (BG_UnlockablesIsItemAttachmentLocked(controller, item, n))
            return false;
        if (AttachmentItemInfo(item, 0x00551621) < 0)
            return false;
        return !LuiCodParty.LiveStats_AttachmentMarkedOld_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, n, null);   // 00551678: the local stats file
    }

    // ===========================================================================================================
    // t6mp 00974390: Engine.IsAttachmentNew(controller, item, n): the boolean 005515b0. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00974390)]
    public static int LUI_CoD_LuaCall_IsAttachmentNew(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int n = lui_t0_tointeger(L, 3);
        lui_t0_pushboolean(L, BG_UnlockablesIsAttachmentNew(controller, item, n) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 004408a0: BG_UnlockablesAreAnyAttachmentsNew(controller, item): all items unlocked (0054d180 inlined) ->
    // false; item > 0xff (unsigned) or invalid -> false; any n in 0 .. numAttachments[0] - 1 with 005515b0 -> true.
    // ===========================================================================================================
    static bool BG_UnlockablesAreAnyAttachmentsNew(int controller, int item)
    {
        if (BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        if ((uint)item > 0xff)
            return false;
        int info = AttachmentItemInfo(item, 0x004408fa);
        if (info < 0)
            return false;
        int count = Unlockables.U8(info + BgUnlockables.item_numAttachments);
        for (int n = 0; n < count; ++n)
        {
            if (BG_UnlockablesIsAttachmentNew(controller, item, n))
                return true;
        }
        return false;
    }

    // t6mp 00974430: Engine.AreAnyAttachmentsNew(controller, item): the boolean 004408a0. Returns 1.
    [LuiCodFunction(0x00974430)]
    public static int LUI_CoD_LuaCall_AreAnyAttachmentsNew(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        lui_t0_pushboolean(L, BG_UnlockablesAreAnyAttachmentsNew(controller, item) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00537fe0: BG_UnlockablesGetWeaponOptionMTXIndex_desc(option): mp/attachmenttable.csv (StringTable_GetAsset
    // 004976f0); the row whose column 2 is s_weaponOptionGroupName ("weaponoption") and column 0 va("%d", option)
    // (the two-key lookup 004ebd80), its column 0x10; a non-empty cell -> 0061b6d0(cell), else -1.
    // t6mp 0061b6d0: the core asset 16 (mp/mtxitems.csv, 006047d0); the row whose column 1 is the name (0052ed80),
    // its column 0: "" -> -1, else atoi.
    // ===========================================================================================================
    static int BG_UnlockablesGetWeaponOptionMTXIndex_desc(int option)
    {
        var assets = LuiCodEngine.Current.Assets ?? throw new HksTrapException(0x00537ff7, "no XAsset database is attached (LuiCodEngine.Assets)");
        var table = assets.GetStringTable("mp/attachmenttable.csv");
        int row = LuiCodSeam.LUI_CoD_T0Seam_StringTableLookupRowNumForValues(table, 2, LuiCStr.Copy("weaponoption"u8), 0,
            LuiCStr.Copy(System.Text.Encoding.ASCII.GetBytes(option.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            -1, LuiCStr.Null);
        byte[] cell = table.GetColumnValueForRow(row, 0x10);
        if (cell.Length == 0 || cell[0] == 0)
            return -1;
        var mtx = Unlockables.BG_GetCoreAsset_desc(16);
        int mtxRow = LuiCodSeam.LUI_CoD_T0Seam_StringTableLookupRowNumForValues(mtx, 1, LuiCStr.Copy(cell), -1, LuiCStr.Null, -1,
                                                                                LuiCStr.Null);
        byte[] index = mtx.GetColumnValueForRow(mtxRow, 0);
        if (index.Length == 0 || index[0] == 0)
            return -1;
        return CRuntime.Atoi(index);
    }

    // ===========================================================================================================
    // t6mp 00488ca0: BG_UnlockablesIsWeaponOptionNew(controller, item, option): false without stats, when all items
    // are unlocked, or when the option is locked; otherwise checks WeaponStats.<item>.optionMarkedAsOld.<option> in
    // the local stats buffer (non-trapping).
    // ===========================================================================================================
    static bool BG_UnlockablesIsWeaponOptionNew(int controller, int item, int option)
    {
        if (!LuiCodEngine.Current.liveStorageHaveAllStats || BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        if (BG_UnlockablesItemOptionLocked(controller, item, option))
            return false;
        return !LuiCodParty.LiveStats_WeaponOptionMarkedOld_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, option, null);
    }

    // t6mp 00974590: Engine.IsWeaponOptionNew(controller, item, option): the boolean 00488ca0. Returns 1.
    [LuiCodFunction(0x00974590)]
    public static int LUI_CoD_LuaCall_IsWeaponOptionNew(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int option = lui_t0_tointeger(L, 3);
        lui_t0_pushboolean(L, BG_UnlockablesIsWeaponOptionNew(controller, item, option) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 006378e0: BG_UnlockablesIsWeaponOptionGroupNew(controller, item, group): true if any option in the group
    // is new (00488ca0), else false.
    // ===========================================================================================================
    static bool BG_UnlockablesIsWeaponOptionGroupNew(int controller, int item, int group)
    {
        if (!LuiCodEngine.Current.liveStorageHaveAllStats || BG_UnlockablesAreAllItemsUnlocked_desc())
            return false;
        int count = BG_GetNumWeaponOptions_desc(group);
        for (int i = 0; i < count; ++i)
        {
            int option = BG_GetWeaponOptionIndex_desc(i, group);
            if (option >= 0 && BG_UnlockablesIsWeaponOptionNew(controller, item, option))
                return true;
        }
        return false;
    }

    // t6mp 00974630: Engine.IsWeaponOptionGroupNew(controller, item, group): the boolean 006378e0. Returns 1.
    [LuiCodFunction(0x00974630)]
    public static int LUI_CoD_LuaCall_IsWeaponOptionGroupNew(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int group = lui_t0_tointeger(L, 3);
        lui_t0_pushboolean(L, BG_UnlockablesIsWeaponOptionGroupNew(controller, item, group) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009746d0: Engine.SetAttachmentAsOld(controller, item, n) -> 004d07e0 BG_UnlockablesClearAttachmentNew: only
    // a new attachment (005515b0); then itemStats.<item>.attachmentMarkedOld.<name> = 1 in the stats buffer. Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x009746d0)]
    public static int LUI_CoD_LuaCall_SetAttachmentAsOld(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int n = lui_t0_tointeger(L, 3);
        if (BG_UnlockablesIsAttachmentNew(controller, item, n))
            LuiCodParty.LiveStats_AttachmentMarkedOld_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, n, true);   // 004d0805: the local stats file
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00974760: Engine.SetWeaponOptionAsOld(controller, item, option) -> 00705ba0
    // BG_UnlockablesClearWeaponOptionNew: marks WeaponStats.<item>.optionMarkedAsOld.<option> = 1 in local stats.
    // Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00974760)]
    public static int LUI_CoD_LuaCall_SetWeaponOptionAsOld(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int item = lui_t0_tointeger(L, 2);
        int option = lui_t0_tointeger(L, 3);
        if (BG_UnlockablesIsWeaponOptionNew(controller, item, option))
            LuiCodParty.LiveStats_WeaponOptionMarkedOld_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item, option, true);
        return 0;
    }
}
