using T6.Content.Hks;
using static T6.Content.LuiCod.BgParse;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The class commands BG_UnlockableItemsInit registers that the front end's profile reset runs
// (mp/reset_classes_offline.cfg: equipdefaultclasstoprofile) and the loadout writers they reach, transcribed from the
// decrypted t6mp image. The LiveStats CAC root (equipDefaultClass: LiveStats_GetCACRoot 00497f70) and the local CAC
// root (uiEquipDefaultClass: BG_UnlockablesGetLocalCACRoot 005c1970) read the online stats buffers, which this plugin
// does not have: loud traps naming the function.
// ============================================================================

internal sealed partial class BgUnlockables
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00949bd0: BG_UnlockablesEquipDefaultClassCmdInternal(useLiveStats, resetKillstreaks, useLocalRoot)
    // (00949d00 equipDefaultClass (1, 1, 0), 00949d10 equipDefaultClassToProfile (0, 1, 0), 00949d20
    // uiEquipDefaultClass (0, 0, 1)): fewer than 3 arguments -> nothing (t6mp prints no usage). customClass =
    // atoi(argv[1]) (00a7300a); the class name argv[2]'s s_loadoutClassNames index (I_stricmp 005b9a00; none ->
    // nothing). The CAC root: useLocalRoot -> BG_UnlockablesGetLocalCACRoot(root, 0, customClass) (005c1970);
    // useLiveStats -> LiveStats_GetCACRoot(root, 0, 0) (00497f70); else GamerProfile_GetCACRoot(root, 0) (005fbe40:
    // controller 0's exeSettings and exeProfileCACState). Then BG_UnlockablesEquipDefaultClass(&root, customClass,
    // class, resetKillstreaks) (00424680).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_UnlockablesEquipDefaultClassCmdInternal(LuiCodCmd cmd, bool useLiveStats, bool resetKillstreaks, bool useLocalRoot, int statsRootKind = 0)
    {
        if (cmd.Cmd_Argc() < 3)
            return;
        int customClass = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1)));
        ReadOnlySpan<byte> className = cmd.Cmd_Argv(2);
        int defaultClass = -1;
        for (int i = 0; i < TOTAL_CLASS_COUNT; ++i)
        {
            if (I_stricmp(className, s_loadoutClassNames[i]) == 0)
            {
                defaultClass = i;
                break;
            }
        }
        if (defaultClass < 0)
            return;
        BgCacRoot root;
        if (useLocalRoot)
            root = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, customClass);
        else if (useLiveStats)
            root = LuiCodParty.LiveStats_GetCACRoot_NotRetail(0, statsRootKind);   // 00497f70 (kind 1 / 2: LiveStats_GetCustomMatchCACRoot / GetLeagueCACRoot): the local stats file (LiveStatsLocal.cs)
        else
            root = GamerProfile_GetCACRoot(0);
        BG_UnlockablesEquipDefaultClass(root, customClass, defaultClass, resetKillstreaks);
    }

    // t6mp 0094aee0: equipClass <classIndex> <slotName> <itemIndex>
    void BG_UnlockablesEquipClassCmd(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 4)
            return;
        int customClass = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1)));
        ReadOnlySpan<byte> slotName = cmd.Cmd_Argv(2);
        int item = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(3)));
        var root = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, customClass);
        LuiCodFunctions.BG_UnlockablesSetClassItem(root, customClass, item, LuiCStr.Copy(slotName));
    }

    // t6mp 0094af80: equipDefaultItemToSlot <classIndex> <slotName>
    void BG_UnlockablesEquipDefaultItemToSlotCmd(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 3)
            return;
        int customClass = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1)));
        ReadOnlySpan<byte> slotName = cmd.Cmd_Argv(2);
        int slot = BG_UnlockablesGetLoadoutSlotFromString(slotName);
        if ((uint)slot > 0x2b)
            return;
        int item = I16(defaultItemsOffset + slot * 2);
        var root = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, customClass);
        LuiCodFunctions.BG_UnlockablesSetClassItem(root, customClass, item, LuiCStr.Copy(slotName));
    }

    // t6mp 0094b040: clearItemNew <itemIndex>
    void BG_UnlockablesClearItemNewCmd(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2)
            return;
        int item = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1)));
        LuiCodFunctions.BG_UnlockablesClearItemNew(0, item);
    }

    // t6mp 0094b0a0: clearAllItemsNew
    void BG_UnlockablesClearAllItemsNewCmd(LuiCodCmd cmd)
    {
        _ = cmd;
        int max = Math.Min(maxItem, MAX_ITEMS - 1);
        for (int item = 0; item <= max; ++item)
            LuiCodFunctions.BG_UnlockablesClearItemNew(0, item);
    }

    // t6mp 0094bd60: purchaseItem <itemIndex>
    void BG_UnlockablesPurchaseItemCmd(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2)
            return;
        int item = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1)));
        LuiCodFunctions.BG_UnlockablesPurchaseItem_NotRetail(0, item);
    }

    // t6mp 0094a560: copyclass <srcClass> <dstClass>
    void BG_UnlockablesCopyClassCmd(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 3)
            return;
        int srcClass = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(1)));
        int dstClass = LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(2)));
        if (srcClass == dstClass)
            return;
        var srcRoot = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, srcClass);
        var dstRoot = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, dstClass);
        if (srcRoot.buffer == null || dstRoot.buffer == null)
            return;
        for (int slot = 0; slot < 0x28; ++slot)
        {
            if (s_loadoutNames[slot] == null)
                continue;
            int item = LuiCodFunctions.BG_UnlockablesGetLoadoutItem(srcRoot, srcClass, slot);
            if (item >= 0)
                BG_UnlockablesSetLoadoutItem(dstRoot, dstClass, slot, item);
        }
        // Copy customClassName string if present in both roots.
        if (srcRoot.rootState is { } sState && dstRoot.rootState is { } dState)
        {
            var srcName = new LuiCodDdlState();
            var dstName = new LuiCodDdlState();
            byte[] srcIdx = System.Text.Encoding.ASCII.GetBytes(srcClass.ToString(System.Globalization.CultureInfo.InvariantCulture));
            byte[] dstIdx = System.Text.Encoding.ASCII.GetBytes(dstClass.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (DDL_MoveTo(sState, ref srcName, "customClass"u8.ToArray(), srcIdx, "customClassName"u8.ToArray()) &&
                DDL_MoveTo(dState, ref dstName, "customClass"u8.ToArray(), dstIdx, "customClassName"u8.ToArray()))
            {
                LuiCStr name = DDL_GetString(ref srcName, srcRoot.buffer);
                if (!name.IsNull)
                    DDL_SetString(ref dstName, name.Bytes, dstRoot.buffer);
            }
        }
    }

    // t6mp 005fbe40: GamerProfile_GetCACRoot(root, controller): {s_gpGlob.profiles[controller].exeSettings,
    // &s_gpGlob.exeProfileCACState} (the controller is not range-checked; the PC port has controller 0 only).
    internal static BgCacRoot GamerProfile_GetCACRoot(int controllerIndex)
    {
        if (controllerIndex != 0)
            throw new HksTrapException(0x005fbe48, $"GamerProfile_GetCACRoot: controller {controllerIndex} (the PC has one profile)");
        var profile = E.GamerProfile;
        return new BgCacRoot(profile.exeSettings, profile.exeProfileCACState);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00424680: BG_UnlockablesEquipDefaultClass(root, customClass, defaultClass, resetKillstreaks): for slot 0 ..
    // 0x27 (0x2b with resetKillstreaks): item = defaultClassLoadouts[defaultClass][slot]; -1 -> defaultItems[slot]
    // (slot <= 0x2b, else 0). A named slot (s_loadoutNames, <= 0x2b) is written with BG_UnlockablesSetLoadoutItem
    // (004ed2a0).
    // ---------------------------------------------------------------------------------------------------------------
    public void BG_UnlockablesEquipDefaultClass(BgCacRoot root, int customClass, int defaultClass, bool resetKillstreaks)
    {
        int count = resetKillstreaks ? 0x2c : 0x28;
        for (int slot = 0; slot < count; ++slot)
        {
            int item = DefaultClassLoadout(defaultClass * LOADOUTSLOT_COUNT + slot);
            if (item == -1)
                item = (uint)slot <= 0x2b ? I16(defaultItemsOffset + slot * 2) : 0;
            if ((uint)slot <= 0x2b && s_loadoutNames[slot] != null)
                BG_UnlockablesSetLoadoutItem(root, customClass, slot, item);
        }
    }

    // t6mp 004ed2a0: BG_UnlockablesSetLoadoutItem(root, customClass, slot, item): customClass + 1 > 10 or slot + 1 >
    // 0x2c (unsigned) -> nothing (t6mp prints no warning); the killstreak slots 0x28..0x2b ->
    // BG_UnlockablesSetGlobalItemIndex (00627190); else BG_UnlockablesSetItemIndex (005c1ec0, tail jump).
    public static void BG_UnlockablesSetLoadoutItem(BgCacRoot root, int customClass, int slot, int item)
    {
        if ((uint)(customClass + 1) > 0xa || (uint)(slot + 1) > 0x2c)
            return;
        if ((uint)(slot - 0x28) <= 3)
            BG_UnlockablesSetGlobalItemIndex(root, slot, item);
        else
            BG_UnlockablesSetItemIndex(root, customClass, slot, item);
    }

    // t6mp 005c1ec0: BG_UnlockablesSetItemIndex(root, customClass, slot, item): a root without buffer or state ->
    // nothing. DDL_MoveTo(rootState, &state, 3, "customClass", va("%d", customClass), the slot's name (006fda40))
    // (005f3ae0) -> DDL_SetUInt(&state, item, buffer) (0043b230).
    public static void BG_UnlockablesSetItemIndex(BgCacRoot root, int customClass, int slot, int item)
    {
        if (root.buffer == null || root.rootState is not { } rootState)
            return;
        byte[] slotName = BG_GetLoadoutSlotName_desc(slot)
            ?? throw new HksTrapException(0x005c1f04, $"BG_UnlockablesSetItemIndex: DDL_MoveTo with a NULL slot name (slot {slot})");
        var state = new LuiCodDdlState();
        if (DDL_MoveTo(rootState, ref state, "customClass"u8.ToArray(),
                System.Text.Encoding.ASCII.GetBytes(customClass.ToString(System.Globalization.CultureInfo.InvariantCulture)), slotName))
            DDL_SetInt(ref state, item, root.buffer);
    }

    // t6mp 00627190: BG_UnlockablesSetGlobalItemIndex(root, slot, item): a root without buffer or state -> nothing.
    // DDL_MoveTo(rootState, &state, 1, the slot's name) -> DDL_SetUInt(&state, item, buffer).
    public static void BG_UnlockablesSetGlobalItemIndex(BgCacRoot root, int slot, int item)
    {
        if (root.buffer == null || root.rootState is not { } rootState)
            return;
        byte[] slotName = BG_GetLoadoutSlotName_desc(slot)
            ?? throw new HksTrapException(0x006271b9, $"BG_UnlockablesSetGlobalItemIndex: DDL_MoveTo with a NULL slot name (slot {slot})");
        var state = new LuiCodDdlState();
        if (DDL_MoveTo(rootState, ref state, slotName))
            DDL_SetInt(ref state, item, root.buffer);
    }
}
