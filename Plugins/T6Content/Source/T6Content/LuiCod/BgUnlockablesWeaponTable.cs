namespace T6.Content.LuiCod;

// ============================================================================
// The BG_Unlockables* queries the weapon table loader (BG_LoadWeaponTable) uses to walk the statstable items, as
// t6mp runs them (an address banner above every function; recovered names from bg_unlockable_items_mp.obj). The tables
// are BgUnlockables.s_unlockableItems (see BgUnlockables.cs for the layout).
// ============================================================================

internal sealed partial class BgUnlockables
{
    /// <summary>itemInfo_t.flags (+0xb) bit 4: the item is valid (isValid).</summary>
    const int ItemFlagValid = 4;

    /// <summary>STATSTABLE_REFERENCE: the item reference string column (the weapon's base name).</summary>
    public const int StatstableReference = 4;

    /// <summary>STATSTABLE_DEMO_VERSION.</summary>
    const int StatstableDemoVersion = 0x12;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005a6110: BG_UnlockablesBuildItemListForGroupForWeaponTable(group): numItemsInSlot (+0x9530) = 0; unless
    // group is ITEMGROUP_COUNT (0x14), every item slot of the table in order whose isValid bit is set and whose group
    // is the group is appended to itemsInSlot (as its t6mp address). The scan runs over 257 slots: the loop bound is
    // the address of slot 256's group field (0x32689a8), which lies in defaultClassLoadouts, read as an item. The
    // list is qsort'ed (00a730f0) by 00949000 (the sort key byte +0xf, then the signed index +0), and its count is
    // returned.
    // ---------------------------------------------------------------------------------------------------------------
    public int BG_UnlockablesBuildItemListForGroupForWeaponTable(int group)
    {
        int count = 0;
        W32(numItemsInSlotOffset, 0);
        if (group != ITEMGROUP_COUNT)
        {
            for (int slot = 0; slot <= MAX_ITEMS; ++slot)
            {
                int item = ItemOffset(slot);
                if ((U8(item + item_flags) & ItemFlagValid) != 0 && I32(item + item_group) == group)
                {
                    W32(itemsInSlotOffset + count * 4, unchecked((int)s_unlockableItemsAddress) + item);
                    ++count;
                    W32(numItemsInSlotOffset, count);
                }
            }
        }
        BgParse.qsort(s_unlockableItems, itemsInSlotOffset, count, 4, CompareItemsBySortKey);
        return I32(numItemsInSlotOffset);
    }

    // t6mp 00949000: BG_UnlockablesCompareItemsBySortKey(a, b) over two itemsInSlot elements (offsets of the pointers).
    int CompareItemsBySortKey(int elementA, int elementB)
    {
        int a = I32(elementA) - unchecked((int)s_unlockableItemsAddress);
        int b = I32(elementB) - unchecked((int)s_unlockableItemsAddress);
        int diff = U8(a + item_sortKey) - U8(b + item_sortKey);
        return diff != 0 ? diff : I16(a + item_index) - I16(b + item_index);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0094b4a0: BG_UnlockablesGetItemIndexInSlot(itemNum): an itemNum at or past numItemsInSlot or a NULL slot is
    // -1. The item's demo-version column (0x12, 0094a9c0) when non-empty and not -1 (atoi) and not satisfied by the
    // running demo (0056b8a0: true when no demo plays, which the port never does) is -2. Else the item's index.
    // ---------------------------------------------------------------------------------------------------------------
    public int BG_UnlockablesGetItemIndexInSlot(int itemNum)
    {
        if (itemNum >= I32(numItemsInSlotOffset))
            return -1;
        int pointer = I32(itemsInSlotOffset + itemNum * 4);
        if (pointer == 0)
            return -1;
        int item = pointer - unchecked((int)s_unlockableItemsAddress);
        int index = I16(item + item_index);
        var demoVersion = BG_UnlockablesGetColStringForItemIndex(index, StatstableDemoVersion);
        if (demoVersion is { Length: > 0 } && demoVersion[0] != 0)
        {
            int version = Atoi(demoVersion);
            if (version != -1 && !DemoVersionSatisfied(version))
                return -2;
        }
        return index;
    }

    // t6mp 0056b8a0: true without a running demo (510790 false). The port plays no demos.
    static bool DemoVersionSatisfied(int version) => true;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00669c80: BG_UnlockablesGetNumItemAttachmentsAtPoint(item, point): an item at or past 0x100 or -1, or one
    // whose isValid bit is clear, is 0; else the number of the item's attachments (numAttachments[0] signed bytes at
    // +0x32) whose attachment point (006b83c0) is the point.
    // ---------------------------------------------------------------------------------------------------------------
    public int BG_UnlockablesGetNumItemAttachmentsAtPoint(int itemIndex, int point)
    {
        if (!ItemAttachmentsReadable(itemIndex, out int item))
            return 0;
        int count = 0;
        int n = U8(item + item_numAttachments);
        for (int i = 0; i < n; ++i)
            if (Attachments.BG_GetAttachmentPointIndexFromAttachment((sbyte)U8(item + item_attachments + i)) == point)
                ++count;
        return count;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00706e40: BG_UnlockablesGetItemAttachmentAtPointByIndex(item, point, index): the same filter; the index-th
    // (0-based) attachment of the item at that point, else 0 (ATTACHMENT_NONE).
    // ---------------------------------------------------------------------------------------------------------------
    public int BG_UnlockablesGetItemAttachmentAtPointByIndex(int itemIndex, int point, int index)
    {
        if (!ItemAttachmentsReadable(itemIndex, out int item))
            return 0;
        int found = -1;
        int n = U8(item + item_numAttachments);
        for (int i = 0; i < n; ++i)
        {
            int attachment = (sbyte)U8(item + item_attachments + i);
            if (Attachments.BG_GetAttachmentPointIndexFromAttachment(attachment) == point)
                ++found;
            if (found == index)
                return attachment;
        }
        return 0;
    }

    bool ItemAttachmentsReadable(int itemIndex, out int item)
    {
        item = 0;
        if (itemIndex >= MAX_ITEMS || itemIndex == -1)
            return false;
        item = ItemOffset(itemIndex);
        return (U8(item + item_flags) & ItemFlagValid) != 0;
    }
}
