namespace T6.Game;

// ============================================================================
// The bot class builtins' transactions (t6mp botsetdefaultclass 008244a0, botclassadditem 008245a0, botclassaddattachment
// 008247f0, botclasssetweaponoption 00824900), after each method's player and bot prologue. They are kept free of the game
// types so that Tests/BotOracle/class_oracle.py can replay them against the retail routines: everything a transaction
// reads or writes outside its own control flow is a call of IBotClassCalls, each one a retail callee, and the oracle
// compares the ordered stateful calls (parameter reads, root lookup, loadout reads and writes, errors). Docs/T6BotPort.md.
// ============================================================================

/// <summary>The retail callees of the bot class transactions. <typeparamref name="TRoot"/> is the bot's CAC root (the value
/// 00468ff0 fills).</summary>
internal interface IBotClassCalls<TRoot>
{
    /// <summary>t6mp 004e5920: Scr_GetInt(parameter).</summary>
    int GetInt(int index);

    /// <summary>t6mp 0054e990: Scr_GetString(parameter).</summary>
    string GetString(int index);

    /// <summary>t6mp 005b6b60: BG_UnlockablesGetClassIndexFromName, -1 when unknown.</summary>
    int ClassIndexFromName(string name);

    /// <summary>t6mp 00401cf0: BG_UnlockablesGetItemIndexFromName, -1 when unknown.</summary>
    int ItemIndexFromName(string name);

    /// <summary>t6mp 00618240: BG_GetAttachmentIndex.</summary>
    int AttachmentIndex(string name);

    /// <summary>t6mp 00416490: the position of an attachment in a weapon item's attachment list, -1 when absent.</summary>
    int AttachmentPosition(int item, int attachment);

    /// <summary>t6mp 00468ff0: the bot's CAC root for the class (BG_GetClassLoadoutRoot).</summary>
    TRoot Root(int cls);

    /// <summary>t6mp 005bf5e0: Scr_Error; it does not return (the script thread ends).</summary>
    void Error(string message);

    /// <summary>t6mp 00539b00: the item's group, -1 for no item.</summary>
    int ItemGroup(int item);

    /// <summary>t6mp 00651b70: the loadout slot the item belongs to, -1 for no item.</summary>
    int ItemLoadoutSlot(int item);

    /// <summary>t6mp 00530d30: the item is valid and not the null item.</summary>
    bool ItemUsable(int item);

    /// <summary>t6mp 004176f0: BG_UnlockablesGetLoadoutItem.</summary>
    int GetLoadoutItem(TRoot root, int cls, int slot);

    /// <summary>t6mp 004ed2a0: BG_UnlockablesSetLoadoutItem.</summary>
    void SetLoadoutItem(TRoot root, int cls, int slot, int item);

    /// <summary>t6mp 00424680: BG_UnlockablesEquipDefaultClass.</summary>
    void EquipDefaultClass(TRoot root, int cls, int defaultClass, bool resetKillstreaks);

    /// <summary>t6mp 005d6010: BG_UnlockablesSetClassItem.</summary>
    void SetClassItem(TRoot root, int cls, int item, string slotName);
}

internal static class T6BotClassLoadout
{
    /// <summary>Item groups the transactions branch on (s_itemGroupNames): specialty (perk), bonus card, killstreak.</summary>
    public const int GroupSpecialty = 0xe, GroupBonusCard = 0x12, GroupKillstreak = 0x13;

    /// <summary>Loadout slots (s_loadoutNames): primary, its camo and reticle, the secondary and its camo and reticle, the
    /// perk greed offset (specialty4 = specialty1 + 3), the grenade slots with their counts, the three bonus cards and the
    /// four killstreaks.</summary>
    public const int SlotPrimary = 0, SlotPrimaryCamo = 4, SlotPrimaryReticle = 5, SlotSecondary = 10, SlotSecondaryCamo = 14,
        SlotSecondaryReticle = 15, SpecialtyGreedOffset = 3, SlotPrimaryGrenade = 0x1b, SlotPrimaryGrenadeCount = 0x1c,
        SlotSpecialGrenade = 0x20, SlotSpecialGrenadeCount = 0x21, SlotBonusCard1 = 0x25, SlotBonusCard3 = 0x27,
        SlotKillstreak1 = 0x28, SlotKillstreak4 = 0x2b;

    /// <summary>The bonus card whose pick makes the primary grenade count 2 (t6mp string 00c00498).</summary>
    const string DangerCloseCard = "bonuscard_danger_close";

    // ===== t6mp 008244a0: botsetdefaultclass(class, className) =====
    // The class name's index (-1 is the script error "BotSetDefaultClass(): unknown class name %s"), the bot's CAC root,
    // then every loadout slot of the class, the killstreaks included, is written from the default class.
    public static void SetDefaultClass<TRoot>(IBotClassCalls<TRoot> c)
    {
        int cls = c.GetInt(0);
        string className = c.GetString(1);
        int defaultClass = c.ClassIndexFromName(className);
        if (defaultClass == -1)
        {
            c.Error($"BotSetDefaultClass(): unknown class name {className}");
            return;
        }
        TRoot root = c.Root(cls);
        c.EquipDefaultClass(root, cls, defaultClass, true);
    }

    // ===== t6mp 008245a0: botclassadditem(class, itemName) =====
    // Class 0 first clears the four killstreak slots unless the item is a killstreak. The slot the item goes in: a bonus card
    // takes the first of the three bonus card slots that holds item 0 (none: -1); a perk takes its slot, or the greed slot
    // (+3) when that holds something other than 0; a killstreak takes the first killstreak slot whose item is not usable
    // (none: -1); anything else its own slot, where a primary weapon (slot 0) goes to the secondary slot (10) when the primary
    // holds something other than 0. A primary grenade sets primarygrenadecount to 1; a special grenade sets
    // specialgrenadecount to 2 when the special grenade slot holds something other than 0, else 1. The item is set in
    // the slot (a slot of -1 reaches BG_UnlockablesSetItemIndex like retail), and the card bonuscard_danger_close sets
    // primarygrenadecount to 2.
    public static void AddItem<TRoot>(IBotClassCalls<TRoot> c)
    {
        int cls = c.GetInt(0);
        string itemName = c.GetString(1);
        int item = c.ItemIndexFromName(itemName);
        TRoot root = c.Root(cls);
        int slot = -1;
        if (cls == 0 && c.ItemGroup(item) != GroupKillstreak)
        {
            for (int s = SlotKillstreak1; s <= SlotKillstreak4; ++s)
                c.SetLoadoutItem(root, 0, s, 0);
        }
        int group = c.ItemGroup(item);
        if (group == GroupBonusCard)
        {
            for (int s = SlotBonusCard1; s <= SlotBonusCard3; ++s)
            {
                if (c.GetLoadoutItem(root, cls, s) == 0)
                {
                    slot = s;
                    break;
                }
            }
        }
        else
        {
            if (group == GroupSpecialty)
            {
                slot = c.ItemLoadoutSlot(item);
                if (c.GetLoadoutItem(root, cls, slot) != 0)
                    slot += SpecialtyGreedOffset;
            }
            else if (c.ItemGroup(item) == GroupKillstreak)
            {
                for (int s = SlotKillstreak1; s <= SlotKillstreak4; ++s)
                {
                    if (!c.ItemUsable(c.GetLoadoutItem(root, cls, s)))
                    {
                        slot = s;
                        break;
                    }
                }
            }
            else
            {
                slot = c.ItemLoadoutSlot(item);
            }
            if (slot == SlotPrimary)
            {
                if (c.GetLoadoutItem(root, cls, SlotPrimary) != 0)
                    slot = SlotSecondary;
            }
            else if (slot == SlotPrimaryGrenade)
            {
                c.SetLoadoutItem(root, cls, SlotPrimaryGrenadeCount, 1);
            }
            else if (slot == SlotSpecialGrenade)
            {
                c.SetLoadoutItem(root, cls, SlotSpecialGrenadeCount, c.GetLoadoutItem(root, cls, SlotSpecialGrenade) != 0 ? 2 : 1);
            }
        }
        c.SetLoadoutItem(root, cls, slot, item);
        if (EqualsIgnoreAsciiCase(itemName, DangerCloseCard))
            c.SetLoadoutItem(root, cls, SlotPrimaryGrenadeCount, 2);
    }

    // ===== t6mp 008247f0: botclassaddattachment(class, weaponName, attachmentName, slotName) =====
    // The attachment's position in the weapon item's attachment list is the value written to the named slot of the class
    // (BG_UnlockablesSetClassItem); the parameters are all read first.
    public static void AddAttachment<TRoot>(IBotClassCalls<TRoot> c)
    {
        int cls = c.GetInt(0);
        string weaponName = c.GetString(1);
        string attachmentName = c.GetString(2);
        string slotName = c.GetString(3);
        int attachment = c.AttachmentIndex(attachmentName);
        int item = c.ItemIndexFromName(weaponName);
        int position = c.AttachmentPosition(item, attachment);
        TRoot root = c.Root(cls);
        c.SetClassItem(root, cls, position, slotName);
    }

    // ===== t6mp 00824900: botclasssetweaponoption(class, weapon, option, value) =====
    // weapon 0 selects the primary slots, anything else the secondary ones; the option "camo" or "reticle" (byte comparison,
    // case sensitive) names the slot, any other option does nothing. The value is read (parameter 3) only when a slot is set.
    public static void SetWeaponOption<TRoot>(IBotClassCalls<TRoot> c)
    {
        int cls = c.GetInt(0);
        TRoot root = c.Root(cls);
        bool primary = c.GetInt(1) == 0;
        string option = c.GetString(2);
        int slot;
        if (option == "camo")
            slot = primary ? SlotPrimaryCamo : SlotSecondaryCamo;
        // Retail reads parameter 2 again before its second comparison (0x00824a11).
        else if (c.GetString(2) == "reticle")
            slot = primary ? SlotPrimaryReticle : SlotSecondaryReticle;
        else
            return;
        c.SetLoadoutItem(root, cls, slot, c.GetInt(3));
    }

    /// <summary>I_stricmp 005b9a00 for the one constant above: ASCII case folding of 'A'..'Z'.</summary>
    static bool EqualsIgnoreAsciiCase(string a, string b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; ++i)
        {
            int x = a[i], y = b[i];
            if ((uint)(x - 'A') <= 0x19)
                x += 0x20;
            if ((uint)(y - 'A') <= 0x19)
                y += 0x20;
            if (x != y)
                return false;
        }
        return true;
    }
}
