using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The two menu expressions that read the Demonware group counts (LiveGroups.cs). Recomp Engine/src/CIL_library:
//   rpnFunctions[314 + 0x18] "GetLiveGroupCount" 006e8bc0 (source_part61.cpp:1715): GetOperand, path = GetSourceString, INT LiveGroups_GetCount(path).
//   rpnFunctions[379 + 0x18] "GetTotalPlayersOnlineString" 006e7280 (source_part63.cpp:355): LiveGroups_GetCount("online") (the sum of the "online" set, 'mp' + 'sp' + 'zm')
//   through UI_FormatStringWithCommas, substituted into the localized "XBOXLIVE_TOTALUSERCOUNT" (UI_ReplaceConversionStrings, &&1); one STRING operand.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    static void GetLiveGroupCount(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        lui_t0_expr_push(stack, VAL_INT, unchecked((int)LuiCodGroups.GetCount(LuiCodGroups.PathOf(GetSourceString(op)))));
    }

    static void GetTotalPlayersOnlineString(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        byte[] number = GetTempString();
        UI_FormatStringWithCommas_desc(number, LuiCodGroups.GetCount("online"));
        LuiCStr text = UI_ReplaceConversionString_desc(UI_SafeTranslateString(LuiCStr.Copy("XBOXLIVE_TOTALUSERCOUNT"u8)), LuiCStr.At(number));
        lui_t0_expr_push_string(stack, text);
    }

    internal static readonly LUI_CoD_ExpressionFunction s_GetLiveGroupCount = GetLiveGroupCount;
    internal static readonly LUI_CoD_ExpressionFunction s_GetTotalPlayersOnlineString = GetTotalPlayersOnlineString;
}
