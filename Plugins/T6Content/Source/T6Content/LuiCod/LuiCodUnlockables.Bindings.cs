using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine.* bindings and menu expressions (rpnFunctions 00d621e8) that read only the unlockables tables
// (BgUnlockables), transcribed from the decrypted t6mp image, beside the ones LuiCodFunctions.T0.cs / LuiCodUiExpr.cs
// already carry (ItemIndexValid, GetLoadoutSlotForItem, GetNumAttachments, GetItemRef, GetItemGroup,
// GetDefaultClassSlot: their seams in LuiCodSeam.T0.cs read BgUnlockables). The class / create-a-class screens reach them (the front
// end's Lua references them from ui/t6/codbase.lua, classpreview.lua, the cac*.lua menus; boot and the main menu call
// none). Bindings that read the stats / CAC buffers (GetClassItem, SetClassItem, GetCustomClass, IsItemLocked, ...)
// are not here: they stay the registration unit's loud traps.
// ============================================================================

internal sealed partial class BgUnlockables
{
    // t6mp 00530d30: BG_UnlockablesItemIndexValid_desc(index): itemTable[index] isValid and not isNullItem. The index is
    // not range-checked in retail (a read outside the table): a loud trap here.
    public bool BG_UnlockablesItemIndexValid_desc(int index)
    {
        if ((uint)index >= MAX_ITEMS)
            throw new HksTrapException(0x00530d34, $"BG_UnlockablesItemIndexValid_desc({index}): reads outside s_unlockableItems.itemTable");
        byte flags = U8(ItemOffset(index) + item_flags);
        return (flags & 4) != 0 && (flags & 1) == 0;
    }

    // t6mp 005b6b60: BG_UnlockablesGetClassIndexFromName(name): NULL -> -1; the s_loadoutClassNames index I_stricmp
    // finds equal, else -1.
    public static int BG_UnlockablesGetClassIndexFromName(ReadOnlySpan<byte> name, bool isNull)
    {
        if (isNull)
            return -1;
        for (int i = 0; i < TOTAL_CLASS_COUNT; ++i)
        {
            if (BgParse.I_stricmp(name, s_loadoutClassNames[i]) == 0)
                return i;
        }
        return -1;
    }

    // t6mp 00651b70: BG_UnlockablesGetItemLoadoutSlot(index): the item's loadoutSlot, -1 for no item (inlined
    // GetItemInfo).
    public int BG_UnlockablesGetItemLoadoutSlot(int index)
    {
        int item = BG_UnlockablesGetItemInfo(index, 0x00651b74);
        return item < 0 ? -1 : I32(item + item_loadoutSlot);
    }

    // t6mp 004fc430: BG_UnlockablesGetItemSortKey(index): the item's sortKey, -1 for no item.
    public int BG_UnlockablesGetItemSortKey(int index)
    {
        int item = BG_UnlockablesGetItemInfo(index, 0x004fc434);
        return item < 0 ? -1 : U8(item + item_sortKey);
    }

    // t6mp 006d7810: BG_UnlockablesGetNumItemAttachments(index): numAttachments[0], 0 for no item.
    public int BG_UnlockablesGetNumItemAttachments(int index)
    {
        int item = BG_UnlockablesGetItemInfo(index, 0x006d7814);
        return item < 0 ? 0 : U8(item + item_numAttachments);
    }
}

internal static partial class LuiCodFunctions
{
    static BgUnlockables Unlockables => LuiCodEngine.Current.Unlockables;

    // ===========================================================================================================
    // t6mp 009740b0: LUI_CoD_LuaCall_GetClassIndexFromName (Engine.GetClassIndexFromName): name = tolstring(arg 1)
    // (006a15c0; NULL when absent); push number (float)BG_UnlockablesGetClassIndexFromName(name) (005b6b60). 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009740b0)]
    public static int LUI_CoD_LuaCall_GetClassIndexFromName(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        int index = BgUnlockables.BG_UnlockablesGetClassIndexFromName(name.IsNull ? default : name.Bytes, name.IsNull);
        lui_t0_pushnumber(L, index);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097f790: LUI_CoD_LuaCall_GetDefaultClassName (Engine.GetDefaultClassName): n = tointeger(arg 1);
    // name = s_loadoutClassNames[n + 10] (0063ae10, not range-checked: an index outside the 15 names reads the next
    // .data table in retail, a loud trap here); NULL -> nil, else pushlstring(name, strlen) (005e1450). 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097f790)]
    public static int LUI_CoD_LuaCall_GetDefaultClassName(uint L)
    {
        int n = lui_t0_tointeger(L, 1) + 10;
        if ((uint)n >= BgUnlockables.TOTAL_CLASS_COUNT)
            throw new HksTrapException(0x0063ae14, $"Engine.GetDefaultClassName({n - 10}): s_loadoutClassNames[{n}] is outside the table");
        lui_t0_pushstring(L, LuiCStr.Copy(BgUnlockables.s_loadoutClassNames[n]));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00978f20: LUI_CoD_LuaCall_GetItemSortKey (Engine.GetItemSortKey): push number
    // (float)BG_UnlockablesGetItemSortKey(tointeger(arg 1)) (004fc430). 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00978f20)]
    public static int LUI_CoD_LuaCall_GetItemSortKey(uint L)
    {
        lui_t0_pushnumber(L, Unlockables.BG_UnlockablesGetItemSortKey(lui_t0_tointeger(L, 1)));
        return 1;
    }

}

internal static partial class LuiCodUiExpr
{
    static BgUnlockables Unlockables => LuiCodEngine.Current.Unlockables;

    // The column string an item expression pushes: retail stores the char * as it is; a NULL would be pushed as a
    // NULL string (only reachable for item 0 in GetItemImage when item 0 is invalid): a loud trap.
    static LuiCStr ItemColumn(int index, int column, uint address)
    {
        byte[]? s = Unlockables.BG_UnlockablesGetColStringForItemIndex(index, column);
        if (s == null)
            throw new HksTrapException(address, $"item expression: GetColStringForItemIndex({index}, {column}) is NULL (retail pushes a NULL string)");
        return LuiCStr.Copy(s);
    }

    // ===== t6mp 008bc110: GetItemName (rpnFunctions[96 + 0x18], slot 00d623c8): as GetItemRef with column 3
    // (005e9100; the operand is converted a second time for the call). =====
    static void GetItemName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        LuiCStr result = s_empty;
        if (Unlockables.BG_UnlockablesItemIndexValid_desc(lui_t0_operand_int(op)))
            result = ItemColumn(lui_t0_operand_int(op), 3, 0x008bc18c);
        lui_t0_expr_push_string(stack, result);
    }

    // ===== t6mp 008bc1e0: GetItemImage (rpnFunctions[97 + 0x18], slot 00d623cc): column 6 (0060b4c0) when the index
    // is valid OR the index is 0, else "". =====
    static void GetItemImage(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        LuiCStr result = s_empty;
        if (Unlockables.BG_UnlockablesItemIndexValid_desc(index) || index == 0)
            result = ItemColumn(index, 6, 0x008bc245);
        lui_t0_expr_push_string(stack, result);
    }

    // ===== t6mp 008bcbd0: GetItemDesc (rpnFunctions[100 + 0x18], slot 00d623d8): column 7 (00618510) when valid,
    // else "". =====
    static void GetItemDesc(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        LuiCStr result = s_empty;
        if (Unlockables.BG_UnlockablesItemIndexValid_desc(index))
            result = ItemColumn(index, 7, 0x008bcc31);
        lui_t0_expr_push_string(stack, result);
    }

    // ===== t6mp 008bcc90: GetItemIndex (rpnFunctions[101 + 0x18], slot 00d623dc): INT
    // BG_UnlockablesGetItemIndexFromName(GetSourceString(operand)) (00635290, 00401cf0). =====
    static void GetItemIndex(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        LuiCStr name = lui_t0_source_string(op);
        lui_t0_expr_push(stack, VAL_INT, Unlockables.BG_UnlockablesGetItemIndexFromName(name.IsNull ? default : name.Bytes, name.IsNull));
    }

    static readonly LUI_CoD_ExpressionFunction s_GetItemName = GetItemName;
    static readonly LUI_CoD_ExpressionFunction s_GetItemImage = GetItemImage;
    static readonly LUI_CoD_ExpressionFunction s_GetItemDesc = GetItemDesc;
    static readonly LUI_CoD_ExpressionFunction s_GetItemIndex = GetItemIndex;

    /// <summary>The unlockables entries of rpnFunctions (00d621e8 + index * 4).</summary>
    public static LUI_CoD_ExpressionFunction? LUI_CoD_Unlockables_ExpressionFunction(int index) => index switch
    {
        96 + 0x18 => s_GetItemName,      // GetItemName  00d623c8 -> 008bc110
        97 + 0x18 => s_GetItemImage,     // GetItemImage 00d623cc -> 008bc1e0
        100 + 0x18 => s_GetItemDesc,     // GetItemDesc  00d623d8 -> 008bcbd0
        101 + 0x18 => s_GetItemIndex,    // GetItemIndex 00d623dc -> 008bcc90
        _ => null,
    };
}
