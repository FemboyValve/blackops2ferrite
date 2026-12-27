using System.Reflection;
using System.Text;
using T6.Content.LuiCod;
using static T6.Content.LuiCod.LuiCodExpDataType;

// cac-checks: install-free checks for Create-a-Class (CAC) DDL root selection, Engine.* bindings,
// non-trapping attachment/option queries, CAC console commands, and UIExpression.* functions.
internal static class CacChecks
{
    static int failures_;

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"FAIL {what}");
        }
    }

    public static int Run()
    {
        failures_ = 0;

        var dvars = new Dvars();
        using var dvarScope = dvars.Enter();
        var engine = new LuiCodEngine { Dvars = dvars };
        using var engineScope = engine.Enter();

        // ---- 1. Custom Match / League Play / Public DDL root selection ------------------------------------------------
        engine.liveStatsBuffer_notRetail = new byte[0x100];
        engine.s_statsCacLoadoutsState = new LuiCodDdlState { absoluteOffset = 100, member = 1 };
        engine.s_statsCustomMatchCacLoadoutsState = new LuiCodDdlState { absoluteOffset = 200, member = 2 };
        engine.s_statsLeagueCacLoadoutsState = new LuiCodDdlState { absoluteOffset = 300, member = 3 };
        engine.gametypeSettingsEditingPresetClass = 10; // not editing a preset class

        engine.sessionModeState = 0;
        engine.gameModeState = 0; // Public Match
        var pubRoot = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, 0);
        Check(pubRoot.rootState?.absoluteOffset == 100, "public match selects CacLoadouts (kind 0)");

        engine.gameModeState = 1 << 1; // GameModeIsMode(1): Custom Match
        var customRoot = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, 0);
        Check(customRoot.rootState?.absoluteOffset == 200, "custom match selects customMatchCacLoadouts (kind 1)");

        engine.gameModeState = 1 << 6; // GameModeIsMode(6): League Play
        var leagueRoot = LuiCodFunctions.BG_UnlockablesGetLocalCACRoot(0, 0);
        Check(leagueRoot.rootState?.absoluteOffset == 300, "league play selects leagueCacLoadouts (kind 2)");

        // Reset to public match
        engine.gameModeState = 0;

        // ---- 2. Engine.* [LuiCodFunction] registration & non-trapping helpers -----------------------------------------
        var registeredAddresses = typeof(LuiCodFunctions)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .SelectMany(m => m.GetCustomAttributes<LuiCodFunctionAttribute>())
            .Select(a => a.Address)
            .ToHashSet();

        uint[] expectedEngineAddresses =
        [
            0x00975e60u, // GetUsedAllocation
            0x00975d30u, // EquipBonusCard
            0x00975d50u, // UnequipBonusCard
            0x00975d70u, // IsBonusCardInSet
            0x00975df0u, // GetCardSet
            0x00973a10u, // GetCurrentTokens
            0x00973aa0u, // PurchaseItem
            0x0097f880u, // GetDLCNameForItem
            0x00980c60u, // GetItemGroupName
            0x009758a0u, // GetItemAttachmentXP
            0x00975910u, // GetItemAttachmentRank
            0x00975980u, // GetItemAttachmentReward
            0x00975860u, // GetKillstreakVariants
            0x00977d90u, // GetIsEliteLockedForItemOption
            0x009783a0u, // PermanentlyUnlockItem
            0x00978210u, // IsPrestigeTokenSpent
            0x009759f0u, // GetRank
        ];
        foreach (uint addr in expectedEngineAddresses)
            Check(registeredAddresses.Contains(addr), $"Engine binding 0x{addr:x8} registered");

        Check(LuiCodFunctions.BG_UnlockablesGetUsedAllocation(new BgCacRoot(null, null), 0) == 0,
            "BG_UnlockablesGetUsedAllocation returns 0 on empty root");
        Check(!LuiCodFunctions.BG_UnlockablesIsBonusCardInSet_desc(0, 0, 178),
            "BG_UnlockablesIsBonusCardInSet_desc returns false when not equipped");
        Check(!LuiCodFunctions.BG_UnlockablesEquipBonusCard_desc(0, 0, 0),
            "BG_UnlockablesEquipBonusCard_desc ignores item 0 without trapping");
        Check(!LuiCodFunctions.BG_UnlockablesUnequipBonusCard_desc(0, 0, 178),
            "BG_UnlockablesUnequipBonusCard_desc returns false when absent without trapping");

        // GetItemOptionLocked must not trap
        engine.WeaponAttachments.s_weaponTableWeaponOptions[1].isValid = true;
        engine.WeaponAttachments.s_weaponTableWeaponOptions[1].values.displayName = "MPUI_CAMO_DEVGRU"u8.ToArray();
        engine.WeaponAttachments.s_weaponTableWeaponOptions[1].values.unlockLvl = 5;
        engine.WeaponAttachments.s_weaponTableWeaponOptions[1].values.unlockPLevelIsElite = 2;
        engine.WeaponAttachments.s_weaponOptionGroupCounts[0] = 1;
        engine.WeaponAttachments.s_weaponOptionGroupIndices[0] = 1;
        engine.liveStorageHaveAllStats = false;
        Check(!LuiCodFunctions.BG_UnlockablesItemOptionLocked(0, 1, 1),
            "BG_UnlockablesItemOptionLocked does not trap without stats");

        // ---- 3. CAC console commands (client + unlockables) -----------------------------------------------------------
        var clientBodies = LuiCodCmdClient.Bodies();
        Check(clientBodies.TryGetValue("ui_keyboard_new", out var kbNew) && kbNew.Address == 0x00583020u,
            "ui_keyboard_new registered at 0x00583020");
        Check(clientBodies.TryGetValue("chooseclass_hotkey", out var ccHotkey) && ccHotkey.Address == 0x0059df50u,
            "chooseclass_hotkey registered at 0x0059df50");

        // Execute ui_keyboard_new and chooseclass_hotkey without trapping
        kbNew.Function(engine.Cmd);
        Check(engine.onScreenKeyboardActive == 0, "ui_keyboard_new leaves onScreenKeyboardActive clear");
        ccHotkey.Function(engine.Cmd);

        // Register unlockables commands directly via Cmd_AddCommand for an install-free invocation check
        // (calling BG_UnlockableItemsInit requires mp/statstable.csv, so verify the command handlers via Cmd_Execute)
        engine.Cmd.Cmd_AddCommand("ui_keyboard_new", kbNew.Address, kbNew.Function);
        engine.Cmd.Cmd_AddCommand("chooseclass_hotkey", ccHotkey.Address, ccHotkey.Function);
        engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "ui_keyboard_new 1"u8.ToArray(), false);
        engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "chooseclass_hotkey"u8.ToArray(), false);

        // ---- 4. New UIExpression.* entries ----------------------------------------------------------------------------
        int[] expectedExprIndices = [99, 167, 206, 208, 215, 235, 252, 256, 308, 342, 347, 348, 420, 424];
        foreach (int idx in expectedExprIndices)
            Check(LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(idx + 0x18) != null,
                $"UIExpression index {idx} (+0x18) registered");

        // Populate synthetic item 5 and attachment 2 for expression evaluation
        var u = engine.Unlockables;
        int item5 = BgUnlockables.ItemOffset(5);
        u.W8(item5 + BgUnlockables.item_flags, 4); // isValid
        u.W8(item5 + BgUnlockables.item_unlockPLevel, 3);
        u.W8(item5 + BgUnlockables.item_numAttachments, 2);
        u.W8(item5 + BgUnlockables.item_attachments + 0, 0);
        u.W8(item5 + BgUnlockables.item_attachments + 1, 2); // dualclip

        engine.WeaponAttachments.s_numWeaponTableAttachments = 3;
        engine.WeaponAttachments.s_weaponTableAttachments[2].isValid = true;
        engine.WeaponAttachments.s_weaponTableAttachments[2].values.displayName = "MPUI_DUALCLIP"u8.ToArray();
        engine.WeaponAttachments.s_weaponTableAttachments[2].values.description = "MPUI_DUALCLIP_DESC"u8.ToArray();

        var stack = new LUI_CoD_OperandStack();

        // [99] GetItemUnlockPLevel(5) == 3
        stack.Reset();
        LuiCodUiExpr.lui_t0_expr_push(stack, VAL_INT, 5);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(99 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == 3, "GetItemUnlockPLevel(5) == 3");

        // [206] GetAttachmentDesc(2) == "MPUI_DUALCLIP_DESC"
        stack.Reset();
        LuiCodUiExpr.lui_t0_expr_push(stack, VAL_INT, 2);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(206 + 0x18)!(0, 0, stack);
        Check(Encoding.Latin1.GetString(stack.stack[0].operands[0].@string.Bytes) == "MPUI_DUALCLIP_DESC",
            "GetAttachmentDesc(2) == MPUI_DUALCLIP_DESC");

        // [208] GetWeaponOptionName(1) == "MPUI_CAMO_DEVGRU"
        stack.Reset();
        LuiCodUiExpr.lui_t0_expr_push(stack, VAL_INT, 1);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(208 + 0x18)!(0, 0, stack);
        Check(Encoding.Latin1.GetString(stack.stack[0].operands[0].@string.Bytes) == "MPUI_CAMO_DEVGRU",
            "GetWeaponOptionName(1) == MPUI_CAMO_DEVGRU");

        // [252] GetWeaponOptionGroupIndex(0, 0) == 1
        stack.Reset();
        var list = stack.stack[stack.numOperandLists++];
        list.operandCount = 2;
        list.operands[0].SetInt(VAL_INT, 0);
        list.operands[1].SetInt(VAL_INT, 0);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(252 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == 1, "GetWeaponOptionGroupIndex(0, 0) == 1");

        // [342] IsAttachmentAllowedOnItemIndex(5, 2) == 1 and (5, 9) == 0
        stack.Reset();
        list = stack.stack[stack.numOperandLists++];
        list.operandCount = 2;
        list.operands[0].SetInt(VAL_INT, 5);
        list.operands[1].SetInt(VAL_INT, 2);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(342 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == 1, "IsAttachmentAllowedOnItemIndex(5, 2) == 1");

        stack.Reset();
        list = stack.stack[stack.numOperandLists++];
        list.operandCount = 2;
        list.operands[0].SetInt(VAL_INT, 5);
        list.operands[1].SetInt(VAL_INT, 9);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(342 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == 0, "IsAttachmentAllowedOnItemIndex(5, 9) == 0");

        // [347] GetWeaponOptionUnlockLvl(1) == 5, [348] GetWeaponOptionUnlockPLevel(1) == 2
        stack.Reset();
        LuiCodUiExpr.lui_t0_expr_push(stack, VAL_INT, 1);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(347 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == 5, "GetWeaponOptionUnlockLvl(1) == 5");

        stack.Reset();
        LuiCodUiExpr.lui_t0_expr_push(stack, VAL_INT, 1);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(348 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == 2, "GetWeaponOptionUnlockPLevel(1) == 2");

        // [420] GetNumItemGroups() == 20, [424] GetItemGroupByIndex(0) == "weapon_smg"
        stack.Reset();
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(420 + 0x18)!(0, 0, stack);
        Check(stack.stack[0].operands[0].intVal == BgUnlockables.ITEMGROUP_COUNT, "GetNumItemGroups() == 20");

        stack.Reset();
        LuiCodUiExpr.lui_t0_expr_push(stack, VAL_INT, 0);
        LuiCodUiExpr.LUI_CoD_Cac_ExpressionFunction(424 + 0x18)!(0, 0, stack);
        Check(Encoding.Latin1.GetString(stack.stack[0].operands[0].@string.Bytes) == "weapon_smg",
            "GetItemGroupByIndex(0) == weapon_smg");

        Console.WriteLine(failures_ == 0 ? "cac-checks: all checks passed" : $"cac-checks: {failures_} check(s) FAILED");
        return failures_ == 0 ? 0 : 1;
    }
}
