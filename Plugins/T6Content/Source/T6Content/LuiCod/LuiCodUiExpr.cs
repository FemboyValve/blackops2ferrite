using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// t6mp's rpnFunctions bodies (menu expressions, table 00d621e8) for the UIExpression names the frontend reaches, and
// the override lookups LUI_CoD_Seam_CallExpressionFunction asks (T0, then T1, then MP), transcribed from the
// reference: lui_cod_uiexpr_t0.cpp (S8-T0), the UIExpression half of lui_cod_functions_t1.cpp (S8-T1) and
// lui_cod_uiexpr_mp.cpp (S8-MP). Why t6mp's bodies and not the engine's: the reconstructed engine is the dedicated
// server's, and several entries differ there (lui_cod_uiexpr_t0.cpp:8-24).
//
// IsItemPurchased (t6mp 008bfef0) is in LuiCodUiExpr.Cac.cs with its callee 0042f1c0 (t6mp's BG_UnlockablesIsItemPurchased).
//
// Every body ends with t6mp's push sequence: stack[numOperandLists] gets operands[0] = {type, value},
// operandCount (+0x50) = 1, operands[1].dataType (+8) = VAL_INT, then numOperandLists++.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    // ---- the result pushes -----------------------------------------------------------------------------------------

    internal static void lui_t0_expr_push(LUI_CoD_OperandStack stack, int dataType, int value)
    {
        var list = stack.stack[stack.numOperandLists];
        list.operands[0].SetInt(dataType, value);
        list.operandCount = 1;
        list.operands[1].dataType = VAL_INT;
        stack.numOperandLists++;
    }

    internal static void lui_t0_expr_push_string(LUI_CoD_OperandStack stack, LuiCStr s)
    {
        var list = stack.stack[stack.numOperandLists];
        list.operands[0].SetString(s);
        list.operandCount = 1;
        list.operands[1].dataType = VAL_INT;
        stack.numOperandLists++;
    }

    /// <summary>
    /// The operand-to-int idiom of every body: FLOAT -> CVTTSS2SI of the float, INT as is, anything else
    /// atoi(string) (00a7300a).
    /// </summary>
    static int lui_t0_operand_int(in LUI_CoD_Operand op)
    {
        if (op.dataType == VAL_FLOAT)
            return hks_ftoi_trunc(op.floatVal);
        if (op.dataType != VAL_INT)
            return atoi(op.@string);
        return op.intVal;
    }

    static LuiCStr lui_t0_source_string(in LUI_CoD_Operand op) => GetSourceString(op);

    // .rdata literals the bodies return.
    static readonly LuiCStr s_empty = LuiCStr.Copy(""u8);            // 00c18f98
    static readonly LuiCStr s_pc = LuiCStr.Copy("pc"u8);             // 00c35d88
    static readonly LuiCStr s_multiplayer = LuiCStr.Copy("multiplayer"u8);

    // =============================================================================================================
    // S8-T0 (lui_cod_uiexpr_t0.cpp)
    // =============================================================================================================

    // ===== t6mp 008b8da0: GetCurrentPlatform (rpnFunctions[419]): string "pc" (00c35d88). =====
    static void GetCurrentPlatform(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push_string(stack, s_pc);

    // ===== t6mp 008b8e00: GetCurrentExe (rpnFunctions[420]): string "multiplayer". =====
    static void GetCurrentExe(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push_string(stack, s_multiplayer);

    // ===== t6mp 008b7d60: SessionMode_IsZombiesGame (rpnFunctions[425]): int 0 (the multiplayer executable's
    // constant; t6zm 008b7050 pushes 1). The same function is rpnFunctions[270] "IsGuest" and [344]
    // "IsAnyControllerMPRestricted" (lui_cod_uiexpr_mp.cpp:348-361). =====
    static void SessionMode_IsZombiesGame(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodEngine.Current.ModeProfile.IsZombies ? 1 : 0);

    static void ConstantFalse(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, 0);

    // ---------------------------------------------------------------------------------------------------------------
    // The dvar-operand prologue of t6mp's DvarInt (008b9310), DvarBool (008b9180) and DvarString (008b9030):
    // GetOperand (004782b0) with the write-back address; STRING -> Dvar_FindVar(name) (0042d410); INT -> 005afaf0
    // (the find-by-hash); a found dvar is written back through the address as {VAL_DVAR, dvar}; DVAR -> the operand;
    // anything else -> Expression_Error("Must use a string as the name of a dvar, not a %s\n", "Int" / "Float" /
    // "String" / "") and the result string "" (00c18f98). False on that error path.
    // ---------------------------------------------------------------------------------------------------------------
    static bool lui_expr_dvar_operand(LUI_CoD_OperandStack stack, out uint dvar)
    {
        GetOperand(stack, out var op, out var address, wantAddress: true);
        if (op.dataType == VAL_STRING || op.dataType == VAL_INT)
        {
            dvar = op.dataType == VAL_STRING ? LUI_CoD_Seam_DvarFindVar(op.@string) : LUI_CoD_T0Seam_DvarFindMalleableVar(op.intVal);
            if (dvar != 0 && !address.IsNull)
                address.Target.SetInt(VAL_DVAR, (int)dvar);
        }
        else if (op.dataType == VAL_DVAR)
        {
            dvar = (uint)op.intVal;
        }
        else
        {
            ReadOnlySpan<byte> name = op.dataType == VAL_INT ? "Int"u8 : op.dataType == VAL_FLOAT ? "Float"u8 : op.dataType == VAL_STRING ? "String"u8 : ""u8;
            Expression_Error("Must use a string as the name of a dvar, not a %s\n"u8, HksPrintfArg.Str(name));
            lui_t0_expr_push_string(stack, s_empty);
            dvar = 0;
            return false;
        }
        return true;
    }

    // ===== t6mp 008b9310: GetDvarIntValue (rpnFunctions[31], "DvarInt"). After the prologue: 0 for no dvar; BOOL ->
    // Dvar_GetBool != 0; FLOAT -> _ftol2(Dvar_GetFloat); INT / ENUM -> Dvar_GetInt; else
    // atoi(Dvar_DisplayableValue). =====
    static void GetDvarIntValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        if (!lui_expr_dvar_operand(stack, out uint dvar))
            return;
        int value;
        int type = DvarType(dvar);
        if (dvar == 0)
            value = 0;
        else if (type == LuiCodDvarType.BOOL)
            value = LUI_CoD_T0Seam_DvarGetBool(dvar) != 0 ? 1 : 0;
        else if (type == LuiCodDvarType.FLOAT)
            value = hks_ftoi_trunc(LUI_CoD_T0Seam_DvarGetFloat(dvar));
        else if (type == LuiCodDvarType.INT || type == LuiCodDvarType.ENUM)
            value = LUI_CoD_T0Seam_DvarGetInt(dvar);
        else
            value = atoi(LUI_CoD_T0Seam_DvarDisplayableValue(dvar));
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    // Paired client rpnFunctions[33]: MP 008b94b0, ZM 008b7a40. INT alone
    // converts numerically; ENUM and other types parse the displayable string.
    // Invalid operand types retain the shared error/string-result prologue.
    static void GetDvarFloatValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        if (!lui_expr_dvar_operand(stack, out uint dvar))
            return;
        float value;
        int type = DvarType(dvar);
        if (dvar == 0)
            value = 0.0F;
        else if (type == LuiCodDvarType.BOOL)
            value = LUI_CoD_T0Seam_DvarGetBool(dvar) != 0 ? 1.0F : 0.0F;
        else if (type == LuiCodDvarType.FLOAT)
            value = LUI_CoD_T0Seam_DvarGetFloat(dvar);
        else if (type == LuiCodDvarType.INT)
            value = LUI_CoD_T0Seam_DvarGetInt(dvar);
        else
            value = (float)HksCrt.strtod(LUI_CoD_T0Seam_DvarDisplayableValue(dvar).Bytes, out _);
        PushNumericFloat(stack, value);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The string-table lookups t6mp inlines into the expression bodies (lui_cod_uiexpr_t0.cpp:182-240): the cell
    // string at (row, column), "" (00c18f98) when out of range or NULL (0069dbd0); the one-key (0052ed80), two-key
    // (004ebd80: 006d1330 with column3 -1, value3 NULL) and three-key (00633220) lookups.
    // ---------------------------------------------------------------------------------------------------------------
    static LuiCStr StringTable_GetColumnValueForRow_t6(T6StringTable table, int row, int column) =>
        LuiCStr.Copy(table.GetColumnValueForRow(row, column));

    static LuiCStr StringTable_Lookup1_t6(T6StringTable table, int column, LuiCStr value, int valueColumn) =>
        StringTable_GetColumnValueForRow_t6(table, LUI_CoD_T0Seam_StringTableLookupRowNumForValue(table, column, value), valueColumn);

    static LuiCStr StringTable_Lookup2_t6(T6StringTable table, int column1, LuiCStr value1, int column2, LuiCStr value2, int valueColumn) =>
        StringTable_GetColumnValueForRow_t6(table,
            LUI_CoD_T0Seam_StringTableLookupRowNumForValues(table, column1, value1, column2, value2, -1, LuiCStr.Null), valueColumn);

    static LuiCStr StringTable_Lookup3_t6(T6StringTable table, int column1, LuiCStr value1, int column2, LuiCStr value2,
                                          int column3, LuiCStr value3, int valueColumn) =>
        StringTable_GetColumnValueForRow_t6(table,
            LUI_CoD_T0Seam_StringTableLookupRowNumForValues(table, column1, value1, column2, value2, column3, value3), valueColumn);

    // ===== t6mp 008c2500: TableLookup (rpnFunctions[69]). GetOperandList; 4, 6 or 8 operands, else
    // Expression_Error("UI Expression Error: Expected 4 params to function StringTableLookup, found %i\n") and "".
    // Table = StringTable_GetAsset(GetSourceString(op0)); columns through the int idiom and keys through
    // GetSourceString, both converted last-to-first as t6mp does. =====
    static void TableLookup(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        int count = list.operandCount;
        if (count != 4 && count != 6 && count != 8)
        {
            Expression_Error("UI Expression Error: Expected 4 params to function StringTableLookup, found %i\n"u8, count);
            lui_t0_expr_push_string(stack, s_empty);
            return;
        }
        var ops = list.operands;
        T6StringTable table = LUI_CoD_T0Seam_StringTableGetAsset(lui_t0_source_string(ops[0]));
        LuiCStr result;
        if (count == 4)
        {
            int c3 = lui_t0_operand_int(ops[3]);
            int c1 = lui_t0_operand_int(ops[1]);
            LuiCStr v2 = lui_t0_source_string(ops[2]);
            result = StringTable_Lookup1_t6(table, c1, v2, c3);
        }
        else if (count == 6)
        {
            int c5 = lui_t0_operand_int(ops[5]);
            int c3 = lui_t0_operand_int(ops[3]);
            int c1 = lui_t0_operand_int(ops[1]);
            LuiCStr v4 = lui_t0_source_string(ops[4]);
            LuiCStr v2 = lui_t0_source_string(ops[2]);
            result = StringTable_Lookup2_t6(table, c1, v2, c3, v4, c5);
        }
        else
        {
            int c7 = lui_t0_operand_int(ops[7]);
            int c5 = lui_t0_operand_int(ops[5]);
            int c3 = lui_t0_operand_int(ops[3]);
            int c1 = lui_t0_operand_int(ops[1]);
            LuiCStr v6 = lui_t0_source_string(ops[6]);
            LuiCStr v4 = lui_t0_source_string(ops[4]);
            LuiCStr v2 = lui_t0_source_string(ops[2]);
            result = StringTable_Lookup3_t6(table, c1, v2, c3, v4, c5, v6, c7);
        }
        lui_t0_expr_push_string(stack, result);
    }

    // ===== t6mp 008c23a0: TableLookupGetColumnValueForRow (rpnFunctions[68]). Three operands (table, row, column),
    // else Expression_Error(...) and ""; column converted before row; 0069dbd0. =====
    static void TableLookupGetColumnValueForRow(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount != 3)
        {
            Expression_Error("UI Expression Error: Expected 3 params to function TableLookup_GetColumnValueForRow ( <table>, <row>, <column>), found %i\n"u8,
                             list.operandCount);
            lui_t0_expr_push_string(stack, s_empty);
            return;
        }
        T6StringTable table = LUI_CoD_T0Seam_StringTableGetAsset(lui_t0_source_string(list.operands[0]));
        int column = lui_t0_operand_int(list.operands[2]);
        int row = lui_t0_operand_int(list.operands[1]);
        lui_t0_expr_push_string(stack, StringTable_GetColumnValueForRow_t6(table, row, column));
    }

    // ===== t6mp 008bc2a0: GetItemUnlockLevel (rpnFunctions[122] = name index 98 + 0x18) [recomp lui_cod_functions_local.cpp]. GetOperand; the item as an integer; INT 00621400(item): the valid
    // record's unlockLevel (signed byte +8), else 0 (no message for a bad index). =====
    static void GetItemUnlockLevel(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        var unlockables = LuiCodEngine.Current.Unlockables;
        int info = unlockables.BG_UnlockablesGetItemInfo(lui_t0_operand_int(op), 0x00621400);
        lui_t0_expr_push(stack, VAL_INT, info < 0 ? 0 : (sbyte)unlockables.U8(info + BgUnlockables.item_unlockLevel));
    }

    static readonly LUI_CoD_ExpressionFunction s_GetItemUnlockLevel = GetItemUnlockLevel;

    // ===== t6mp 008bc050: GetItemRef (rpnFunctions[119]). GetOperand; the int idiom; "" unless 00530d30 says the
    // item is valid and not the null item, then 00467b90 (the statsTable reference column). =====
    static void GetItemRef(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        LuiCStr result = s_empty;
        int item = lui_t0_operand_int(op);
        if (LUI_CoD_T0Seam_ItemIndexValid(item) != 0)
            result = LUI_CoD_T0Seam_GetItemRef(item);
        lui_t0_expr_push_string(stack, result);
    }

    // ===== t6mp 008bcb30: GetItemGroup (rpnFunctions[131]). GetOperand; the int idiom; string 005b8970(item). =====
    static void GetItemGroup(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        lui_t0_expr_push_string(stack, LUI_CoD_T0Seam_GetItemGroupName(lui_t0_operand_int(op)));
    }

    // ===== t6mp 008bce50: GetDefaultClassSlot (rpnFunctions[160]). GetOperandList; two operands, else
    // Expression_Error("Expected 2 parameters to GetDefaultClassSlot()\n") and int 0; int 005e3330(
    // GetSourceString(op0), GetSourceString(op1)). =====
    static void GetDefaultClassSlot(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount != 2)
        {
            Expression_Error("Expected 2 parameters to GetDefaultClassSlot()\n"u8, 0);
            lui_t0_expr_push(stack, VAL_INT, 0);
            return;
        }
        LuiCStr className = lui_t0_source_string(list.operands[0]);
        LuiCStr slotName = lui_t0_source_string(list.operands[1]);
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_T0Seam_GetDefaultClassSlotIndexFromName(className, slotName));
    }

    // ===== t6mp 008b7a70: AreStatsFetched (rpnFunctions[264]): controller = Com_LocalClient_GetControllerIndex(lcn)
    // (00534d70); int 1 when 00672f20(controller) and 004b9f10(controller), else 0. =====
    static void AreStatsFetched(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_T0Seam_AreStatsFetched(controller) != 0 ? 1 : 0);
    }

    // The S8-T0 override table: rpnFunctions index (g_expFunctionNames index + 0x18) -> the t6mp body; indices
    // checked by the reference against t6mp's 00d621e8 table (lui_cod_uiexpr_t0.cpp:401-426).
    static readonly LUI_CoD_ExpressionFunction s_GetDvarIntValue = GetDvarIntValue;
    static readonly LUI_CoD_ExpressionFunction s_GetDvarFloatValue = GetDvarFloatValue;
    static readonly LUI_CoD_ExpressionFunction s_TableLookupGetColumnValueForRow = TableLookupGetColumnValueForRow;
    static readonly LUI_CoD_ExpressionFunction s_TableLookup = TableLookup;
    static readonly LUI_CoD_ExpressionFunction s_GetItemRef = GetItemRef;
    static readonly LUI_CoD_ExpressionFunction s_GetItemGroup = GetItemGroup;
    static readonly LUI_CoD_ExpressionFunction s_GetDefaultClassSlot = GetDefaultClassSlot;
    static readonly LUI_CoD_ExpressionFunction s_AreStatsFetched = AreStatsFetched;
    static readonly LUI_CoD_ExpressionFunction s_GetCurrentPlatform = GetCurrentPlatform;
    static readonly LUI_CoD_ExpressionFunction s_GetCurrentExe = GetCurrentExe;
    static readonly LUI_CoD_ExpressionFunction s_ConstantFalse = ConstantFalse;
    static readonly LUI_CoD_ExpressionFunction s_SessionMode_IsZombiesGame = SessionMode_IsZombiesGame;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_T0_ExpressionFunction(int index) => index switch
    {
        3 + 0x18 => s_NumericMin,                              // min                            008c3400
        4 + 0x18 => s_NumericMax,                              // max                            008c3520
        5 + 0x18 => s_Milliseconds,                            // milliseconds                   008b36d0
        7 + 0x18 => s_GetDvarIntValue,                          // DvarInt                         008b9310
        9 + 0x18 => s_GetDvarFloatValue,                        // DvarFloat                       008b94b0 / 008b7a40
        44 + 0x18 => s_TableLookupGetColumnValueForRow,         // TableLookupGetColumnValueForRow 008c23a0
        45 + 0x18 => s_TableLookup,                             // TableLookup                     008c2500
        95 + 0x18 => s_GetItemRef,                              // GetItemRef                      008bc050
        107 + 0x18 => s_GetItemGroup,                           // GetItemGroup                    008bcb30
        136 + 0x18 => s_GetDefaultClassSlot,                    // GetDefaultClassSlot             008bce50
        240 + 0x18 => s_AreStatsFetched,                        // AreStatsFetched                 008b7a70
        395 + 0x18 => s_GetCurrentPlatform,                     // GetCurrentPlatform              008b8da0
        396 + 0x18 => s_GetCurrentExe,                          // GetCurrentExe                   008b8e00
        401 + 0x18 => s_SessionMode_IsZombiesGame,              // SessionMode_IsZombiesGame       008b7d60
        _ => null,
    };

    // =============================================================================================================
    // S8-T1 (lui_cod_functions_t1.cpp:841-941)
    // =============================================================================================================

    // t6mp 005913f0 (Live_IsUserSignedIn_desc): user[c].signinState > 0.
    static bool Live_IsUserSignedIn_desc(int controllerIndex) => LUI_CoD_T1Seam_LiveSigninState(controllerIndex) > 0;

    // ===== t6mp 008b7800: rpnFunctions[153 + 0x18] "IsSignedIn": INT (005913f0(Com_LocalClient_GetControllerIndex(
    // lcn)) != 0). Offline after Com_Init the state is 1 (the local sign-in 005e07c0 of t6mp 006d8e50), so 1. =====
    static void IsSignedIn(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, Live_IsUserSignedIn_desc(LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum)) ? 1 : 0);

    // t6mp 0064eec0 (Live_IsSignedInToLive_desc): 004aef10 (Steam logged on) && signinState == 2.
    static bool Live_IsSignedInToLive_desc(int controllerIndex)
    {
        if (LUI_CoD_T1Seam_SteamUserLoggedOn() == 0)
            return false;
        return LUI_CoD_T1Seam_LiveSigninState(controllerIndex) == 2;
    }

    // ===== t6mp 008b7960: rpnFunctions[328 + 0x18] "AnySignedInToLive": 1 when any of PC's one controller is signed
    // in to Live, else 0. =====
    static void AnySignedInToLive(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int result = 0;
        for (int c = 0; c < 1; ++c)
        {
            if (Live_IsSignedInToLive_desc(c))
            {
                result = 1;
                break;
            }
        }
        lui_t0_expr_push(stack, VAL_INT, result);
    }

    // ===== t6mp 008b7be0: rpnFunctions[392 + 0x18] "GetMaxControllerCount" (reached by the MainMenu's addmenu): INT
    // 1. The same function is rpnFunctions[319 + 0x18] "IsContentRatingAllowed" (S8-MP). =====
    static void GetMaxControllerCount(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, 1);

    static readonly LUI_CoD_ExpressionFunction s_IsSignedIn = IsSignedIn;
    static readonly LUI_CoD_ExpressionFunction s_AnySignedInToLive = AnySignedInToLive;
    static readonly LUI_CoD_ExpressionFunction s_GetMaxControllerCount = GetMaxControllerCount;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_T1_ExpressionFunction(int index) => index switch
    {
        153 + 0x18 => s_IsSignedIn,                  // IsSignedIn            00d624ac -> 008b7800
        328 + 0x18 => s_AnySignedInToLive,           // AnySignedInToLive     00d62768 -> 008b7960
        392 + 0x18 => s_GetMaxControllerCount,       // GetMaxControllerCount 00d62868 -> 008b7be0
        _ => null,
    };

    // =============================================================================================================
    // S8-MP (lui_cod_uiexpr_mp.cpp)
    // =============================================================================================================

    // ===== t6mp 008b7870: rpnFunctions[241 + 0x18] "IsSignedInToLive": int (0064eec0(controller) != 0). =====
    static void IsSignedInToLive(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        bool signedIn = LUI_CoD_MPSeam_LiveIsSignedInToLive_desc(controller);
        LuiCodParty.OnlineTrace("UIExpression.IsSignedInToLive(" + controller + ")", signedIn ? "true" : "false");
        lui_t0_expr_push(stack, VAL_INT, signedIn ? 1 : 0);
    }

    // ===== t6mp 008b8a10: rpnFunctions[390 + 0x18] "GetUsedControllerCount": int Com_LocalClient_IsBeingUsed(
    // Com_ControllerIndex_GetLocalClientNum(0)). =====
    static void GetUsedControllerCount(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int lcn = LUI_CoD_Seam_ControllerIndexGetLocalClientNum(0);
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_LocalClientIsBeingUsed(lcn) ? 1 : 0);
    }

    // ===== t6mp 008b8c50: rpnFunctions[398 + 0x18] "SessionMode_IsSystemlinkGame": Com_SessionMode_IsMode(1). =====
    static void SessionMode_IsSystemlinkGame(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_SessionModeIsMode(1) ? 1 : 0);

    // ===== t6mp 008b9180: rpnFunctions[8 + 0x18] "DvarBool" (GetDvarBoolValue). After the prologue: NULL -> 0;
    // BOOL -> Dvar_GetBool != 0; FLOAT -> _ftol2(Dvar_GetFloat); INT -> Dvar_GetInt; else (enum included)
    // atoi(Dvar_DisplayableValue). =====
    static void GetDvarBoolValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        if (!lui_expr_dvar_operand(stack, out uint dvar))
            return;
        int value;
        int type = DvarType(dvar);
        if (dvar == 0)
            value = 0;
        else if (type == LuiCodDvarType.BOOL)
            value = LUI_CoD_T0Seam_DvarGetBool(dvar) != 0 ? 1 : 0;
        else if (type == LuiCodDvarType.FLOAT)
            value = hks_ftoi_trunc(LUI_CoD_T0Seam_DvarGetFloat(dvar));
        else if (type == LuiCodDvarType.INT)
            value = LUI_CoD_T0Seam_DvarGetInt(dvar);
        else
            value = atoi(LUI_CoD_T0Seam_DvarDisplayableValue(dvar));
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    // ===== t6mp 008b9030: rpnFunctions[10 + 0x18] "DvarString" (GetDvarStringValue). NULL dvar -> ""; STRING ->
    // CopyTempString(Dvar_GetString(dvar)) (008b3660); else Dvar_DisplayableValue (0058eac0). =====
    static void GetDvarStringValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        if (!lui_expr_dvar_operand(stack, out uint dvar))
            return;
        LuiCStr value;
        if (dvar == 0)
            value = s_empty;
        else if (DvarType(dvar) == LuiCodDvarType.STRING)
            value = LUI_CoD_MPSeam_CopyTempString(LUI_CoD_MPSeam_DvarGetString(dvar));
        else
            value = LUI_CoD_T0Seam_DvarDisplayableValue(dvar);
        lui_t0_expr_push_string(stack, value);
    }

    // ===== t6mp 008b8b10: rpnFunctions[393 + 0x18] "GetPrimaryController": int Com_ControllerIndexes_GetPrimary(). =====
    static void GetPrimaryController(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_Seam_GetPrimaryControllerIndex());

    // ===== t6mp 008b43e0: rpnFunctions[271 + 0x18] "GetIsSuperUser": int (tier == 1). t6mp 008b4460:
    // rpnFunctions[386 + 0x18] "GetUserTier": int tier (0068f030; 0 offline). =====
    static void GetIsSuperUser(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_LiveUserTier_desc(controller) == 1 ? 1 : 0);
    }

    static void GetUserTier(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_LiveUserTier_desc(controller));
    }

    // ===== The session-mode expressions (bits of sSessionModeState: 2 online, 3 private, 1 system link):
    // t6mp 008b8be0 [397] "SessionMode_IsOnlineGame" = bit 2; 008b8cc0 [399] "SessionMode_IsPublicOnlineGame" = bit 2
    // and not bit 3; 008b8d30 [400] "SessionMode_IsPrivateOnlineGame" = bits 2 and 3. =====
    static void SessionMode_IsOnlineGame(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_SessionModeIsMode(2) ? 1 : 0);

    static void SessionMode_IsPublicOnlineGame(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_SessionModeIsMode(2) && !LUI_CoD_MPSeam_SessionModeIsMode(3) ? 1 : 0);

    static void SessionMode_IsPrivateOnlineGame(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_SessionModeIsMode(2) && LUI_CoD_MPSeam_SessionModeIsMode(3) ? 1 : 0);

    // ===== The party expressions (g_lobbyData = 0, g_partyData = 1): 008b4770 [32] "InLobby", 008b47d0 [33]
    // "InPrivateParty", 008b4830 [34] "PrivatePartyHost", 008b45b0 [35] "PrivatePartyHostInLobby", 008b4650 [36]
    // "AloneInParty", 008b46b0 [38] "AloneInLobby". Offline at the frontend: 0, 0, 0, 0, 1, 1. =====
    static void InLobby(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_PartyField_desc(0, LUI_MP_PARTYFIELD_IN_PARTY));

    static void InPrivateParty(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_PartyField_desc(1, LUI_MP_PARTYFIELD_IN_PARTY));

    static void PrivatePartyHost(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int host = LUI_CoD_MPSeam_PartyField_desc(1, LUI_MP_PARTYFIELD_ARE_WE_HOST);
        LuiCodParty.OnlineTrace("UIExpression.PrivatePartyHost", host.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (in party " + LUI_CoD_MPSeam_PartyField_desc(1, LUI_MP_PARTYFIELD_IN_PARTY).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
        lui_t0_expr_push(stack, VAL_INT, host);
    }

    static void PrivatePartyHostInLobby(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int value = 0;
        if (LUI_CoD_MPSeam_PartyField_desc(1, LUI_MP_PARTYFIELD_IN_PARTY) != 0)
        {
            ulong xuid = LUI_CoD_MPSeam_PartyHostMemberXuid_desc(1);
            if (xuid != 0)
                value = LUI_CoD_MPSeam_PartyFindMemberByXUID(0, xuid) > -1 ? 1 : 0;
        }
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    static void AloneInParty(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_PartyCountMembersEvenIfInactive(1) < 2 ? 1 : 0);

    static void AloneInLobby(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_MPSeam_PartyCountMembersEvenIfInactive(0) <= 1 ? 1 : 0);

    // ===== t6mp 008b5e90: IsDemoPlaying (rpnFunctions[197]): int (demo.state == DEMO_STATE_PLAYING) (00510790). =====
    static void IsDemoPlaying(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodEngine.Current.demoPlaying ? 1 : 0);

    // ===== t6mp 008b4960: SplitscreenNum (rpnFunctions[98]): int 006ea190() = the local clients (PC: one) whose
    // clientGameStates flags bit 0 is set (Com_LocalClient_IsBeingUsed). =====
    static void SplitscreenNum(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, Com_LocalClient_IsBeingUsed(0) ? 1 : 0);

    static readonly LUI_CoD_ExpressionFunction s_SplitscreenNum = SplitscreenNum;
    static readonly LUI_CoD_ExpressionFunction s_IsDemonwareFetchingDone = IsDemonwareFetchingDone;

    // ===== "IsStableStatsBufferInitialized" (rpnFunctions[192]) [I, O6]: no body is readable (t6mp .text is encrypted, the recomp has none). The stable stats buffer is the stats the lobby
    // reads (the DDL stats root); NOT RETAIL: initialized exactly when AreStatsFetched is (the local profile's stats buffer exists). =====
    static void IsStableStatsBufferInitialized(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        lui_t0_expr_push(stack, VAL_INT, LUI_CoD_T0Seam_AreStatsFetched(controller) != 0 ? 1 : 0);
    }

    static readonly LUI_CoD_ExpressionFunction s_IsStableStatsBufferInitialized = IsStableStatsBufferInitialized;
    static readonly LUI_CoD_ExpressionFunction s_IsDemoPlaying = IsDemoPlaying;
    static readonly LUI_CoD_ExpressionFunction s_GetDvarBoolValue = GetDvarBoolValue;
    static readonly LUI_CoD_ExpressionFunction s_GetDvarStringValue = GetDvarStringValue;
    static readonly LUI_CoD_ExpressionFunction s_IsSignedInToLive = IsSignedInToLive;
    static readonly LUI_CoD_ExpressionFunction s_GetUsedControllerCount = GetUsedControllerCount;
    static readonly LUI_CoD_ExpressionFunction s_SessionMode_IsSystemlinkGame = SessionMode_IsSystemlinkGame;
    static readonly LUI_CoD_ExpressionFunction s_GetPrimaryController = GetPrimaryController;
    static readonly LUI_CoD_ExpressionFunction s_GetIsSuperUser = GetIsSuperUser;
    static readonly LUI_CoD_ExpressionFunction s_GetUserTier = GetUserTier;
    static readonly LUI_CoD_ExpressionFunction s_SessionMode_IsOnlineGame = SessionMode_IsOnlineGame;
    static readonly LUI_CoD_ExpressionFunction s_SessionMode_IsPublicOnlineGame = SessionMode_IsPublicOnlineGame;
    static readonly LUI_CoD_ExpressionFunction s_SessionMode_IsPrivateOnlineGame = SessionMode_IsPrivateOnlineGame;
    static readonly LUI_CoD_ExpressionFunction s_InLobby = InLobby;
    static readonly LUI_CoD_ExpressionFunction s_InPrivateParty = InPrivateParty;
    static readonly LUI_CoD_ExpressionFunction s_PrivatePartyHost = PrivatePartyHost;
    static readonly LUI_CoD_ExpressionFunction s_PrivatePartyHostInLobby = PrivatePartyHostInLobby;
    static readonly LUI_CoD_ExpressionFunction s_AloneInParty = AloneInParty;
    static readonly LUI_CoD_ExpressionFunction s_AloneInLobby = AloneInLobby;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_MP_ExpressionFunction(int index) => index switch
    {
        8 + 0x18 => s_GetDvarBoolValue,                         // 008b9180
        10 + 0x18 => s_GetDvarStringValue,                      // 008b9030
        246 + 0x18 => s_ConstantFalse,              // "IsGuest": rpnFunctions[270] = 008b7d60
        241 + 0x18 => s_IsSignedInToLive,                       // 008b7870
        390 + 0x18 => s_GetUsedControllerCount,                // 008b8a10
        398 + 0x18 => s_SessionMode_IsSystemlinkGame,          // 008b8c50
        320 + 0x18 => s_ConstantFalse,              // "IsAnyControllerMPRestricted": rpnFunctions[344] = 008b7d60
        393 + 0x18 => s_GetPrimaryController,                  // 008b8b10
        319 + 0x18 => s_GetMaxControllerCount,                 // "IsContentRatingAllowed" 008b7be0 (push int 1)
        271 + 0x18 => s_GetIsSuperUser,                        // 008b43e0
        386 + 0x18 => s_GetUserTier,                           // 008b4460
        397 + 0x18 => s_SessionMode_IsOnlineGame,              // 008b8be0
        399 + 0x18 => s_SessionMode_IsPublicOnlineGame,        // 008b8cc0
        400 + 0x18 => s_SessionMode_IsPrivateOnlineGame,       // 008b8d30
        32 + 0x18 => s_InLobby,                                // 008b4770
        33 + 0x18 => s_InPrivateParty,                         // 008b47d0
        34 + 0x18 => s_PrivatePartyHost,                       // 008b4830
        35 + 0x18 => s_PrivatePartyHostInLobby,                // 008b45b0
        36 + 0x18 => s_AloneInParty,                           // 008b4650
        38 + 0x18 => s_AloneInLobby,                           // 008b46b0
        173 + 0x18 => s_IsDemoPlaying,                         // 008b5e90
        74 + 0x18 => s_SplitscreenNum,                         // 008b4960
        98 + 0x18 => s_GetItemUnlockLevel,                     // "GetItemUnlockLevel": rpnFunctions[122] = 008bc2a0
        168 + 0x18 => s_IsStableStatsBufferInitialized,        // "IsStableStatsBufferInitialized": rpnFunctions[192] [I, O6]
        321 + 0x18 => s_IsDemonwareFetchingDone,               // "IsDemonwareFetchingDone": rpnFunctions[345] (slot 00d6274c); server 006eaae0
        _ => null,
    };
}
