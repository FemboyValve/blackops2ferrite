using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// t6mp rpnFunctions bodies (menu expressions, table 00d621e8) the CREATE A CLASS / SCORESTREAKS screens reach,
// transcribed from the decrypted t6mp image; the table slot is 00d621e8 + index * 4. Chained from
// LuiCodUiExpr.FrontEnd.cs. (The attachment expressions are LuiCodUiExpr.GametypeSettings.cs'.)
// ============================================================================
internal static partial class LuiCodUiExpr
{
    // ===== t6mp 0056ce60: BG_UnlockablesGetItemAllocationCost(item): no item (>= 0x100, -1, not valid) -> 0; else
    // allocationCost (+0xd, signed byte). =====
    static int BG_UnlockablesGetItemAllocationCost(int item)
    {
        var u = LuiCodEngine.Current.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x0056ce70);
        return info < 0 ? 0 : (sbyte)u.U8(info + BgUnlockables.item_allocationCost);
    }

    // ===== t6mp 008bc480: rpnFunctions[414 + 0x18] "GetItemAllocationCost" (slot 00d628c0): GetOperand (004782b0);
    // the int idiom (FLOAT cvttss2si, INT, else atoi); INT 0056ce60(item). =====
    static void GetItemAllocationCost(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        lui_t0_expr_push(stack, VAL_INT, BG_UnlockablesGetItemAllocationCost(item));
    }

    // ===== t6mp 005c1f30: BG_UnlockablesGetItemMomentumCost(item): no item -> 0; else momentumCost (+0x10, signed
    // short). 008bc3e0: rpnFunctions[412 + 0x18] "GetItemMomentumCost" (slot 00d628b8): the int idiom; INT. =====
    static void GetItemMomentumCost(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x005c1f40);
        lui_t0_expr_push(stack, VAL_INT, info < 0 ? 0 : Unlockables.I16(info + BgUnlockables.item_momentumCost));
    }

    // ===== t6mp 006064a0: BG_UnlockablesGetItemCost(item): no item -> 0; all items unlocked (0054d180) -> 0; else
    // cost (+0xa, signed byte). 008bc520: rpnFunctions[104 + 0x18] "GetItemCost" (slot 00d623e8): the int idiom;
    // INT. =====
    static void GetItemCost(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x006064b1);
        int cost = info < 0 || LuiCodFunctions.BG_UnlockablesAreAllItemsUnlocked_desc()
            ? 0
            : (sbyte)Unlockables.U8(info + BgUnlockables.item_cost);
        lui_t0_expr_push(stack, VAL_INT, cost);
    }

    // ===== t6mp 0042f1c0: BG_UnlockablesIsItemPurchased(controller, item): the 0054d180 tests inlined (all unlocked ->
    // 1); locked (00707a60) -> 0; else the stats buffer (0056e750 "BG_UnlockablesIsItemPurchased" line 0xbac; NULL
    // -> 0) and its purchased bit (006bbdf0): the Demonware stats, a loud trap. =====
    static bool BG_UnlockablesIsItemPurchased(int controller, int item)
    {
        if (LuiCodFunctions.BG_UnlockablesAreAllItemsUnlocked_desc())
            return true;
        if (BG_UnlockablesIsItemLocked_desc(controller, item))
            return false;
        var buffer = LuiCodEngine.Current.liveStatsBuffer_notRetail;   // 0056e750 (NULL -> 0)
        return buffer != null && LuiCodParty.BG_UnlockablesIsItemPurchasedFromBuffer_NotRetail(buffer, item);   // 0042f239: the local stats file (LiveStatsLocal.cs)
    }

    // ===== t6mp 008bfef0: rpnFunctions[192 + 0x18] "IsItemPurchased" (slot 00d62548): the int idiom; INT
    // 0042f1c0(Com_LocalClient_GetControllerIndex(lcn) (00534d70), item). =====
    static void IsItemPurchased(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        bool purchased = BG_UnlockablesIsItemPurchased(Com_LocalClient_GetControllerIndex(localClientNum), item);
        lui_t0_expr_push(stack, VAL_INT, purchased ? 1 : 0);
    }

    // ===== t6mp 008bb250: rpnFunctions[94 + 0x18] "IsItemNew" (slot 00d623c0): the int idiom; INT
    // BG_UnlockablesIsItemNew(Com_LocalClient_GetControllerIndex(lcn), item) (00683340). =====
    static void IsItemNew(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        bool isNew = LuiCodFunctions.BG_UnlockablesIsItemNew(Com_LocalClient_GetControllerIndex(localClientNum), item);
        lui_t0_expr_push(stack, VAL_INT, isNew ? 1 : 0);
    }

    // The operand-list conversion GetItemAttachment / GetNumItemAttachmentsWithAttachPoint make: a string (2) through
    // atoi (00a7300a), a float (1) truncated (cvttss2si), anything else the int value.
    static int CacListOperandInt(in LUI_CoD_Operand op) => op.dataType switch
    {
        VAL_STRING => atoi(op.@string),
        VAL_FLOAT => hks_ftoi_trunc(op.floatVal),
        _ => op.intVal,
    };

    // ===== t6mp 006add30: BG_UnlockablesGetItemAttachment(item, n): no item -> 0; n > 0 and n < numAttachments[0]
    // (+0x2c) -> attachments[n] (+0x32 + n, signed byte); else 0. 008bcf40: rpnFunctions[138 + 0x18]
    // "GetItemAttachment" (slot 00d62470): GetOperandList (004b58f0); two operands, else Expression_Error("Expected 2
    // parameters to GetItemAttachment()\n") (00476c20) and INT 0; INT 006add30(op0, op1). =====
    static void GetItemAttachment(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount != 2)
        {
            Expression_Error("Expected 2 parameters to GetItemAttachment()\n"u8);
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        int item = CacListOperandInt(list.operands[0]);
        int n = CacListOperandInt(list.operands[1]);
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x006add40);
        int attachment = 0;
        if (info >= 0 && n > 0 && n < Unlockables.U8(info + BgUnlockables.item_numAttachments))
            attachment = (sbyte)Unlockables.U8(info + BgUnlockables.item_attachments + n);
        lui_t0_expr_push(stack, VAL_INT, attachment);
    }

    // ===== t6mp 006fe140: BG_UnlockablesGetNumItemAttachmentsWithAttachPoint(item, point): no item -> 0; else
    // numAttachments[point] (+0x2c + point, unsigned byte; the point is not range-checked). 008c00e0:
    // rpnFunctions[214 + 0x18] "GetNumItemAttachmentsWithAttachPoint" (slot 00d625a0): as GetItemAttachment with
    // its own message. =====
    static void GetNumItemAttachmentsWithAttachPoint(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount != 2)
        {
            Expression_Error("Expected 2 parameters to GetNumItemAttachmentsWithAttachPoint()\n"u8);
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        int item = CacListOperandInt(list.operands[0]);
        int point = CacListOperandInt(list.operands[1]);
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x006fe150);
        int count = 0;
        if (info >= 0)
        {
            int at = info + BgUnlockables.item_numAttachments + point;
            if ((uint)at >= (uint)Unlockables.s_unlockableItems.Length)
                throw new HksTrapException(0x006fe16d, $"GetNumItemAttachmentsWithAttachPoint: point {point} reads outside s_unlockableItems");
            count = Unlockables.U8(at);
        }
        lui_t0_expr_push(stack, VAL_INT, count);
    }

    // ===== t6mp 004dfa00: the unlock index of an item group: group <= 0x13 (unsigned) -> itemGroupToUnlock[group]
    // (01068530), else -1. 008bc960: rpnFunctions[427 + 0x18] "GetUnlockIndexFromGroupName" (slot 00d628f4): INT
    // 004dfa00(BG_UnlockablesGetItemGroupFromName(GetSourceString(op))) (0064fab0, 00635290). =====
    static void GetUnlockIndexFromGroupName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        LuiCStr name = lui_t0_source_string(op);
        if (name.IsNull)
            throw new HksTrapException(0x0064fab0, "GetUnlockIndexFromGroupName: BG_UnlockablesGetItemGroupFromName(NULL) (retail I_stricmp's a NULL)");
        int group = BgUnlockables.BG_UnlockablesGetItemGroupFromName(name.Bytes);
        int unlock = (uint)group <= 0x13 ? Unlockables.itemGroupToUnlock[group] : -1;
        lui_t0_expr_push(stack, VAL_INT, unlock);
    }

    // ===== t6mp 00592800: the unlock mapping's localized string: index <= 0x13 (unsigned) -> unlockMappings[index]
    // .locString (01068494 + index * 8), else NULL. 008bc9f0: rpnFunctions[428 + 0x18] "GetUnlockLocString" (slot
    // 00d628f8): the int idiom; string 00592800(index) (a NULL: retail pushes a NULL string, a loud trap here). =====
    static void GetUnlockLocString(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        byte[]? loc = (uint)index <= 0x13 ? Unlockables.unlockMappingLocString[index] : null;
        if (loc == null)
            throw new HksTrapException(0x008bca41, $"GetUnlockLocString: unlock mapping {index} has no string (retail pushes a NULL string)");
        lui_t0_expr_push_string(stack, LuiCStr.Copy(loc));
    }

    // ===== t6mp 00594c30: the weapon option's image: index >= 0, below the sum of s_weaponOptionGroupCounts
    // (0326bd60..0326bd74), a valid entry (+0x24) and not -1 -> s_weaponTableWeaponOptions[index].values.imageName
    // (+0x14), else NULL. 008bb870: rpnFunctions[207 + 0x18] "GetWeaponOptionImage" (slot 00d62584): the int idiom;
    // string (a NULL: a loud trap). =====
    static void GetWeaponOptionImage(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        var table = LuiCodEngine.Current.WeaponAttachments;
        byte[]? image = null;
        if (index >= 0 && index < table.s_weaponOptionGroupCounts.Sum() && index != -1)
        {
            if (index >= table.s_weaponTableWeaponOptions.Length)
                throw new HksTrapException(0x00594c68, $"GetWeaponOptionImage: option {index} is past s_weaponTableWeaponOptions");
            var entry = table.s_weaponTableWeaponOptions[index];
            if (entry.isValid)
                image = entry.values.imageName;
        }
        if (image == null)
            throw new HksTrapException(0x008bb8b9, $"GetWeaponOptionImage: option {index} has no image (retail pushes a NULL string)");
        lui_t0_expr_push_string(stack, LuiCStr.Copy(image));
    }

    // ===== t6mp 004a70c0: the attachment's image: index in [0, s_numWeaponTableAttachments), a valid entry (+0x30) and
    // below 0x1e -> s_weaponTableAttachments[index].values.imageName (+0x14), else NULL. 008bb5f0:
    // rpnFunctions[205 + 0x18] "GetAttachmentImage" (slot 00d6257c): the int idiom; string (a NULL: a loud trap). =====
    static void GetAttachmentImage(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        var table = LuiCodEngine.Current.WeaponAttachments;
        byte[]? image = null;
        if (index >= 0 && index < table.s_numWeaponTableAttachments && table.s_weaponTableAttachments[index].isValid &&
            index < 0x1e)
            image = table.s_weaponTableAttachments[index].values.imageName;
        if (image == null)
            throw new HksTrapException(0x008bb639, $"GetAttachmentImage: attachment {index} has no image (retail pushes a NULL string)");
        lui_t0_expr_push_string(stack, LuiCStr.Copy(image));
    }

    // ===== t6mp 008b7cb0 (start in EAX = 0, the operand list in EDX, the state pushed): the DDL walk of an operand
    // list: the list copied (0x15 dwords); more than 8 operands past the start -> 0. For each operand: INT (0) ->
    // the member's arraySize == 1 -> 0, else DDL_MoveToIndex(state, value, state, 1) (00653580); STRING (2) -> a
    // member with arrayIndex -1, arraySize > 1 and enumIndex -1 (an unindexed plain array) -> 0, else
    // DDL_MoveToName(state, value, state) (004b3940); any other type -> 0; a failed move -> 0. Else 1. The member is
    // read without a NULL test for INT (a loud trap here). =====
    static bool UI_DDL_MoveByOperandList_desc(LUI_CoD_OperandList source, ref LuiCodDdlState state)
    {
        var list = new LUI_CoD_OperandList();
        list.CopyFrom(source);
        int count = list.operandCount;
        if (count > 8)
            return false;
        for (int i = 0; i < count; ++i)
        {
            ref readonly LUI_CoD_Operand op = ref list.operands[i];
            bool moved;
            if (op.dataType == VAL_INT)
            {
                if (state.member == 0)
                    throw new HksTrapException(0x008b7d2b, "UI_DDL_MoveByOperandList: an INT operand on a NULL member (retail dereferences it)");
                if (LuiCodDdl.MemberArraySize(state.member) == 1)
                    return false;
                var from = state;
                moved = LuiCodDdl.DDL_MoveToIndex(from, op.intVal, ref state, true);
            }
            else if (op.dataType == VAL_STRING)
            {
                uint member = state.member;
                if (member != 0 && state.arrayIndex == -1 && LuiCodDdl.MemberArraySize(member) > 1 &&
                    LuiCodDdl.MemberEnumIndex(member) == -1)
                    return false;
                if (op.@string.IsNull)
                    throw new HksTrapException(0x008b7d1e, "UI_DDL_MoveByOperandList: a NULL string operand (retail passes it to DDL_MoveToName)");
                var from = state;
                moved = LuiCodDdl.DDL_MoveToName(from, op.@string.Bytes, ref state);
            }
            else
            {
                return false;
            }
            if (!moved)
                return false;
        }
        return true;
    }

    // ===== t6mp 008c1000: rpnFunctions[166 + 0x18] "GetDStat" (slot 00d624e0): the result starts as INT 0; state =
    // g_statsRootState (0047dc50: 02f615d4, 0x14 bytes); GetOperandList (004b58f0); 008b7cb0 walks the state by the
    // operands. Moved: controller = Com_LocalClient_GetControllerIndex(lcn) (00534d70); a STRING member (7) -> STRING
    // LiveStats_GetStatString (005c0870: "" (00c18f98) when the stat cannot be read); an INT64 member (4) -> STRING
    // va("%llu", LiveStats_GetStatInt64 (00423f60: 0 when not read)); else INT LiveStats_GetStat (006f1380: 0 when
    // not read). Each getter reads the stats buffer only when LiveStats_CanPerformStatOperation (004244d0), false
    // without a Demonware sign-in. =====
    static void GetDStat(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var e = LuiCodEngine.Current;
        var state = e.g_statsRootState;
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (!UI_DDL_MoveByOperandList_desc(list, ref state))
        {
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        if (state.member == 0)
            throw new HksTrapException(0x008c1067, "GetDStat: the walked state has no member (retail reads member->type from NULL)");
        int type = LuiCodDdl.MemberType(state.member);
        bool readable = e.LiveStats_CanPerformStatOperation_desc(controller);
        if (readable)
        {
            // LiveStats_GetStat 006f1380 / GetStatInt64 00423f60 / GetStatString 005c0870 over the local stats file (LiveStatsLocal.cs).
            LuiCodParty.LiveStats_ReadStat_NotRetail(state, type, out int intValue, out ulong int64Value, out LuiCStr text);
            if (type == LuiCodDdl.DDL_STRING_TYPE)
                lui_t0_expr_push_string(stack, text.IsNull ? s_empty : text);
            else if (type == 4)
                lui_t0_expr_push_string(stack, va("%llu"u8, (long)int64Value));
            else
                lui_t0_expr_push(stack, VAL_INT, intValue);
            return;
        }
        if (type == LuiCodDdl.DDL_STRING_TYPE)
            lui_t0_expr_push_string(stack, s_empty);
        else if (type == 4)
            lui_t0_expr_push_string(stack, va("%llu"u8, 0L));
        else
            lui_t0_expr_push(stack, VAL_INT, 0);
    }

    // ===== t6mp 008b4fc0: the multiplayer executable's shared "push the empty string" body (00c18f98): rpnFunctions
    // [429 + 0x18] "GetControllerType", [436 + 0x18] "GetUnlockString", [441 + 0x18] "GetCamoUnlockString",
    // [442 + 0x18] "GetAttachmentUnlockString". =====
    static void PushEmptyString_desc(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push_string(stack, s_empty);

    // ===== t6mp 005f38d0: the emblem background of a player's cached profile (controller, xuid): -1 for xuid 0; else
    // the profile cache entry of the xuid (0069d3b0 / 00548050) is marked requested, and its background (+0x5b0) is
    // returned only once the entry is valid (flags +0x18 & 2), else -1. The valid bit belongs to the profile download,
    // which this port never issues (no Demonware): the entry is never valid. =====
    static int PCache_GetEmblemBackground_desc(int controller, long xuid) => -1;

    // ===== t6mp 008beb80: rpnFunctions[293 + 0x18] "EmblemPlayerBackgroundMaterial" (slot 00d626dc) =====
    // GetOperandList (004b58f0); the second operand by the int idiom (read before the count test); fewer than two
    // operands -> "" (00c18f98). Else the xuid is _atoi64 (00653bd0) of GetSourceString(operand 0) (00635290), the
    // background 005f38d0(operand 1 != 0 ? -1 : Com_LocalClient_GetControllerIndex(lcn) (00534d70), xuid), and the
    // result the name of 00534ca0(background): the emblem set's backgrounds[background].material inside its count, else
    // the material registered as "emblem_bg_default" (03239b9c, at 00535d1e); a NULL material -> "emblem_bg_default".
    static void EmblemPlayerBackgroundMaterial(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        int anyController = CacListOperandInt(list.operands[1]);
        if (list.operandCount < 2)
        {
            lui_t0_expr_push_string(stack, s_empty);
            return;
        }
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        long xuid = CRuntime.Atoi64(GetSourceString(list.operands[0]).Bytes);
        int background = PCache_GetEmblemBackground_desc(anyController != 0 ? -1 : controller, xuid);
        if ((short)background >= 0)
            throw new HksTrapException(0x00534caa, "EmblemPlayerBackgroundMaterial: the emblem set's background table is not ported");
        var assets = Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is not set");
        uint material = Lui.Lui.LUI_Material_RegisterHandle_desc("emblem_bg_default"u8);
        ReadOnlySpan<byte> name = material != 0 ? assets.ZoneCString(assets.ZoneU32(material)) : "emblem_bg_default"u8;
        lui_t0_expr_push_string(stack, LuiCStr.Copy(name));
    }

    // ===== rpnFunctions[99 + 0x18] "GetItemUnlockPLevel": INT unlockPLevel (+0x9, signed byte) for valid item, else 0. =====
    static void GetItemUnlockPLevel(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x008bc340);
        lui_t0_expr_push(stack, VAL_INT, info < 0 ? 0 : (sbyte)Unlockables.U8(info + BgUnlockables.item_unlockPLevel));
    }

    // ===== rpnFunctions[167 + 0x18] "GetDStatArrayCount": walks g_statsRootState by operands and returns array size. =====
    static void GetDStatArrayCount(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var state = LuiCodEngine.Current.g_statsRootState;
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        int count = UI_DDL_MoveByOperandList_desc(list, ref state) && state.member != 0
            ? LuiCodDdl.MemberArraySize(state.member)
            : 0;
        lui_t0_expr_push(stack, VAL_INT, count);
    }

    // ===== rpnFunctions[206 + 0x18] "GetAttachmentDesc": attachment description string, or "" when absent. =====
    static void GetAttachmentDesc(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        byte[]? desc = LuiCodFunctions.BG_GetAttachmentField_desc(index, v => v.description);
        lui_t0_expr_push_string(stack, desc != null ? LuiCStr.Copy(desc) : s_empty);
    }

    // ===== rpnFunctions[208 + 0x18] "GetWeaponOptionName": weapon option display name, or "" when absent. =====
    static void GetWeaponOptionName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        var table = LuiCodEngine.Current.WeaponAttachments;
        byte[]? name = null;
        if (index >= 0 && index < table.s_weaponTableWeaponOptions.Length && table.s_weaponTableWeaponOptions[index].isValid)
            name = table.s_weaponTableWeaponOptions[index].values.displayName;
        lui_t0_expr_push_string(stack, name != null ? LuiCStr.Copy(name) : s_empty);
    }

    // ===== rpnFunctions[215 + 0x18] "IsItemGroupNew": INT 1 if group has any new item for local client, else 0. =====
    static void IsItemGroupNew(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        LuiCStr groupName = lui_t0_source_string(op);
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        bool isNew = LuiCodFunctions.BG_UnlockablesWeaponGroupHasNewItem_desc(controller, groupName, LuiCStr.Null);
        lui_t0_expr_push(stack, VAL_INT, isNew ? 1 : 0);
    }

    // ===== rpnFunctions[235 + 0x18] "GetCACItemIndex": (loadoutClass, slotName) -> INT BG_UnlockablesGetClassItem. =====
    static void GetCACItemIndex(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount < 2)
        {
            lui_t0_expr_push(stack, VAL_INT, -1);
            return;
        }
        int loadoutClass = CacListOperandInt(list.operands[0]);
        LuiCStr slotName = lui_t0_source_string(list.operands[1]);
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        lui_t0_expr_push(stack, VAL_INT, LuiCodFunctions.BG_UnlockablesGetClassItem(controller, loadoutClass, slotName));
    }

    // ===== rpnFunctions[252 + 0x18] "GetWeaponOptionGroupIndex": (subIndex, group) -> INT weapon option index. =====
    static void GetWeaponOptionGroupIndex(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount < 2)
        {
            lui_t0_expr_push(stack, VAL_INT, -1);
            return;
        }
        int subIndex = CacListOperandInt(list.operands[0]);
        int group = CacListOperandInt(list.operands[1]);
        lui_t0_expr_push(stack, VAL_INT, LuiCodFunctions.BG_GetWeaponOptionIndex_desc(subIndex, group));
    }

    // ===== rpnFunctions[256 + 0x18] "IsItemEquipped": (item[, classIndex]) -> INT 1 if equipped, else 0. =====
    static void IsItemEquipped(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount < 1)
        {
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        int item = CacListOperandInt(list.operands[0]);
        if (item <= 0)
        {
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        int startClass = 0;
        int endClass = LuiCodFunctions.BG_UnlockablesGetCustomClassCount(controller);
        if (list.operandCount >= 2)
        {
            startClass = CacListOperandInt(list.operands[1]);
            endClass = startClass + 1;
        }
        bool equipped = false;
        for (int c = startClass; c < endClass && !equipped; ++c)
        {
            var root = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(controller, c);
            if (root.buffer == null)
                continue;
            for (int slot = 0; slot < BgUnlockables.LOADOUTSLOT_COUNT; ++slot)
            {
                if (LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, c, slot) == item)
                {
                    equipped = true;
                    break;
                }
            }
        }
        lui_t0_expr_push(stack, VAL_INT, equipped ? 1 : 0);
    }

    // ===== rpnFunctions[308 + 0x18] "GetAttachmentsFormatted": (item, att1[, att2, att3]) -> comma-separated names. =====
    static void GetAttachmentsFormatted(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount < 2)
        {
            lui_t0_expr_push_string(stack, s_empty);
            return;
        }
        int item = CacListOperandInt(list.operands[0]);
        var parts = new List<string>(list.operandCount - 1);
        for (int i = 1; i < list.operandCount; ++i)
        {
            int attNum = CacListOperandInt(list.operands[i]);
            if (attNum <= 0)
                continue;
            int att = LuiCodFunctions.BG_UnlockablesGetItemAttachment(item, attNum);
            byte[]? name = LuiCodFunctions.BG_GetAttachmentField_desc(att, v => v.displayName);
            if (name != null && name.Length > 0 && name[0] != 0)
                parts.Add(System.Text.Encoding.Latin1.GetString(name));
        }
        if (parts.Count == 0)
            lui_t0_expr_push_string(stack, s_empty);
        else
            lui_t0_expr_push_string(stack, LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(string.Join(", ", parts))));
    }

    // ===== rpnFunctions[342 + 0x18] "IsAttachmentAllowedOnItemIndex": (item, attachmentIndex) -> INT 1/0. =====
    static void IsAttachmentAllowedOnItemIndex(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount < 2)
        {
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        int item = CacListOperandInt(list.operands[0]);
        int attachment = CacListOperandInt(list.operands[1]);
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x008c0300);
        bool allowed = false;
        if (info >= 0)
        {
            if (attachment == 0)
            {
                allowed = true;
            }
            else
            {
                int count = Unlockables.U8(info + BgUnlockables.item_numAttachments);
                for (int i = 0; i < count; ++i)
                {
                    if ((sbyte)Unlockables.U8(info + BgUnlockables.item_attachments + i) == attachment)
                    {
                        allowed = true;
                        break;
                    }
                }
            }
        }
        lui_t0_expr_push(stack, VAL_INT, allowed ? 1 : 0);
    }

    // ===== rpnFunctions[347 + 0x18] "GetWeaponOptionUnlockLvl": (option) -> INT unlockLvl, else 0. =====
    static void GetWeaponOptionUnlockLvl(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        var table = LuiCodEngine.Current.WeaponAttachments;
        int lvl = index >= 0 && index < table.s_weaponTableWeaponOptions.Length && table.s_weaponTableWeaponOptions[index].isValid
            ? table.s_weaponTableWeaponOptions[index].values.unlockLvl
            : 0;
        lui_t0_expr_push(stack, VAL_INT, lvl);
    }

    // ===== rpnFunctions[348 + 0x18] "GetWeaponOptionUnlockPLevel": (option) -> INT unlockPLevel, else 0. =====
    static void GetWeaponOptionUnlockPLevel(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        var table = LuiCodEngine.Current.WeaponAttachments;
        int plevel = index >= 0 && index < table.s_weaponTableWeaponOptions.Length && table.s_weaponTableWeaponOptions[index].isValid
            ? table.s_weaponTableWeaponOptions[index].values.unlockPLevel
            : 0;
        lui_t0_expr_push(stack, VAL_INT, plevel);
    }

    // ===== rpnFunctions[420 + 0x18] "GetNumItemGroups": INT item group count (or unlock mapping's group count). =====
    static void GetNumItemGroups(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        if (stack.numOperandLists > 0)
        {
            GetOperand(stack, out var op, out _, wantAddress: false);
            int unlockIndex = lui_t0_operand_int(op);
            int count = (uint)unlockIndex < (uint)Unlockables.itemGroupCount.Length ? Unlockables.itemGroupCount[unlockIndex] : 0;
            lui_t0_expr_push(stack, VAL_INT, count);
            return;
        }
        lui_t0_expr_push(stack, VAL_INT, BgUnlockables.ITEMGROUP_COUNT);
    }

    // ===== rpnFunctions[424 + 0x18] "GetItemGroupByIndex": (index) -> STRING s_itemGroupNames[index], else "". =====
    static void GetItemGroupByIndex(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        LuiCStr name = (uint)index < (uint)BgUnlockables.ITEMGROUP_COUNT
            ? LuiCStr.Copy(BgUnlockables.s_itemGroupNames[index])
            : s_empty;
        lui_t0_expr_push_string(stack, name);
    }

    static readonly LUI_CoD_ExpressionFunction s_EmblemPlayerBackgroundMaterial = EmblemPlayerBackgroundMaterial;
    static readonly LUI_CoD_ExpressionFunction s_GetItemAllocationCost = GetItemAllocationCost;
    static readonly LUI_CoD_ExpressionFunction s_GetItemMomentumCost = GetItemMomentumCost;
    static readonly LUI_CoD_ExpressionFunction s_GetItemCost = GetItemCost;
    static readonly LUI_CoD_ExpressionFunction s_IsItemPurchased = IsItemPurchased;
    static readonly LUI_CoD_ExpressionFunction s_IsItemNew = IsItemNew;
    static readonly LUI_CoD_ExpressionFunction s_GetItemAttachment = GetItemAttachment;
    static readonly LUI_CoD_ExpressionFunction s_GetNumItemAttachmentsWithAttachPoint = GetNumItemAttachmentsWithAttachPoint;
    static readonly LUI_CoD_ExpressionFunction s_GetUnlockIndexFromGroupName = GetUnlockIndexFromGroupName;
    static readonly LUI_CoD_ExpressionFunction s_GetUnlockLocString = GetUnlockLocString;
    static readonly LUI_CoD_ExpressionFunction s_GetWeaponOptionImage = GetWeaponOptionImage;
    static readonly LUI_CoD_ExpressionFunction s_GetAttachmentImage = GetAttachmentImage;
    static readonly LUI_CoD_ExpressionFunction s_PushEmptyString_desc = PushEmptyString_desc;
    static readonly LUI_CoD_ExpressionFunction s_GetDStat = GetDStat;
    static readonly LUI_CoD_ExpressionFunction s_GetItemUnlockPLevel = GetItemUnlockPLevel;
    static readonly LUI_CoD_ExpressionFunction s_GetDStatArrayCount = GetDStatArrayCount;
    static readonly LUI_CoD_ExpressionFunction s_GetAttachmentDesc = GetAttachmentDesc;
    static readonly LUI_CoD_ExpressionFunction s_GetWeaponOptionName = GetWeaponOptionName;
    static readonly LUI_CoD_ExpressionFunction s_IsItemGroupNew = IsItemGroupNew;
    static readonly LUI_CoD_ExpressionFunction s_GetCACItemIndex = GetCACItemIndex;
    static readonly LUI_CoD_ExpressionFunction s_GetWeaponOptionGroupIndex = GetWeaponOptionGroupIndex;
    static readonly LUI_CoD_ExpressionFunction s_IsItemEquipped = IsItemEquipped;
    static readonly LUI_CoD_ExpressionFunction s_GetAttachmentsFormatted = GetAttachmentsFormatted;
    static readonly LUI_CoD_ExpressionFunction s_IsAttachmentAllowedOnItemIndex = IsAttachmentAllowedOnItemIndex;
    static readonly LUI_CoD_ExpressionFunction s_GetWeaponOptionUnlockLvl = GetWeaponOptionUnlockLvl;
    static readonly LUI_CoD_ExpressionFunction s_GetWeaponOptionUnlockPLevel = GetWeaponOptionUnlockPLevel;
    static readonly LUI_CoD_ExpressionFunction s_GetNumItemGroups = GetNumItemGroups;
    static readonly LUI_CoD_ExpressionFunction s_GetItemGroupByIndex = GetItemGroupByIndex;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_Cac_ExpressionFunction(int index) => index switch
    {
        94 + 0x18 => s_IsItemNew,                              // IsItemNew                   00d623c0 -> 008bb250
        99 + 0x18 => s_GetItemUnlockPLevel,                    // GetItemUnlockPLevel         00d623d4
        104 + 0x18 => s_GetItemCost,                           // GetItemCost                 00d623e8 -> 008bc520
        138 + 0x18 => s_GetItemAttachment,                     // GetItemAttachment           00d62470 -> 008bcf40
        166 + 0x18 => s_GetDStat,                              // GetDStat                    00d624e0 -> 008c1000
        167 + 0x18 => s_GetDStatArrayCount,                    // GetDStatArrayCount          00d624e4
        192 + 0x18 => s_IsItemPurchased,                       // IsItemPurchased             00d62548 -> 008bfef0
        205 + 0x18 => s_GetAttachmentImage,                    // GetAttachmentImage          00d6257c -> 008bb5f0
        206 + 0x18 => s_GetAttachmentDesc,                     // GetAttachmentDesc           00d62580
        207 + 0x18 => s_GetWeaponOptionImage,                  // GetWeaponOptionImage        00d62584 -> 008bb870
        208 + 0x18 => s_GetWeaponOptionName,                   // GetWeaponOptionName         00d62588
        214 + 0x18 => s_GetNumItemAttachmentsWithAttachPoint,  // GetNumItemAttachmentsWith.. 00d625a0 -> 008c00e0
        215 + 0x18 => s_IsItemGroupNew,                        // IsItemGroupNew              00d625a4
        235 + 0x18 => s_GetCACItemIndex,                       // GetCACItemIndex             00d625f4
        252 + 0x18 => s_GetWeaponOptionGroupIndex,             // GetWeaponOptionGroupIndex   00d62638
        256 + 0x18 => s_IsItemEquipped,                        // IsItemEquipped              00d62648
        293 + 0x18 => s_EmblemPlayerBackgroundMaterial,        // EmblemPlayerBackgroundMate.. 00d626dc -> 008beb80
        308 + 0x18 => s_GetAttachmentsFormatted,               // GetAttachmentsFormatted     00d62718
        342 + 0x18 => s_IsAttachmentAllowedOnItemIndex,        // IsAttachmentAllowedOnItem.. 00d627a0
        347 + 0x18 => s_GetWeaponOptionUnlockLvl,              // GetWeaponOptionUnlockLvl    00d627b4
        348 + 0x18 => s_GetWeaponOptionUnlockPLevel,           // GetWeaponOptionUnlockPLevel 00d627b8
        412 + 0x18 => s_GetItemMomentumCost,                   // GetItemMomentumCost         00d628b8 -> 008bc3e0
        414 + 0x18 => s_GetItemAllocationCost,                 // GetItemAllocationCost       00d628c0 -> 008bc480
        420 + 0x18 => s_GetNumItemGroups,                      // GetNumItemGroups            00d628d8
        424 + 0x18 => s_GetItemGroupByIndex,                   // GetItemGroupByIndex         00d628e8
        427 + 0x18 => s_GetUnlockIndexFromGroupName,           // GetUnlockIndexFromGroupName 00d628f4 -> 008bc960
        428 + 0x18 => s_GetUnlockLocString,                    // GetUnlockLocString          00d628f8 -> 008bc9f0
        429 + 0x18 or 436 + 0x18 or 441 + 0x18 or 442 + 0x18
            => s_PushEmptyString_desc,                         // GetControllerType / GetUnlockString /
                                                               // GetCamoUnlockString / GetAttachmentUnlockString 008b4fc0
        _ => null,
    };
}
