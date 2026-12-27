using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// t6mp rpnFunctions bodies (menu expressions, table 00d621e8) the lobby's SETUP GAME screens reach (EDIT GAME RULES
// and its item / attachment restriction lists), transcribed from the decrypted t6mp image; the table slot is
// 00d621e8 + index * 4. Chained from LuiCodUiExpr.FrontEnd.cs.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    // ===== t6mp 00592820: BG_GetAttachmentDisplayName_desc(index): an index below 0, at / past
    // s_numWeaponTableAttachments (0326dd80), of an invalid entry (+0x30) or >= 0x1e: NULL; else
    // s_weaponTableAttachments[index].values.displayName (0326c758 + index * 0x38). =====
    static LuiCStr BG_GetAttachmentDisplayName_desc(int index)
    {
        var table = LuiCodEngine.Current.WeaponAttachments;
        if (index < 0 || index >= table.s_numWeaponTableAttachments || !table.s_weaponTableAttachments[index].isValid ||
            index >= 0x1e)
            return LuiCStr.Null;
        return LuiCStr.CopyOrNull(table.s_weaponTableAttachments[index].values.displayName);
    }

    // ===== t6mp 008bb540: rpnFunctions[204 + 0x18] "GetAttachmentName" (slot 00d62578): GetOperand (004782b0); the
    // int idiom (FLOAT cvttss2si, INT, else atoi); an index <= 0x1d (unsigned): string 00592820(index), else ""
    // (00c18f98). A NULL name is pushed as the NULL string retail pushes (a loud trap here: its readers dereference
    // it). =====
    static void GetAttachmentName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int index = lui_t0_operand_int(op);
        LuiCStr name = s_empty;
        if ((uint)index <= 0x1d)
        {
            name = BG_GetAttachmentDisplayName_desc(index);
            if (name.IsNull)
                throw new HksTrapException(0x008bb58e, $"GetAttachmentName: attachment {index} has no display name (retail pushes a NULL string)");
        }
        lui_t0_expr_push_string(stack, name);
    }

    static readonly LUI_CoD_ExpressionFunction s_GetAttachmentName = GetAttachmentName;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_GametypeSettings_ExpressionFunction(int index) => index switch
    {
        204 + 0x18 => s_GetAttachmentName,                     // GetAttachmentName 00d62578 -> 008bb540
        _ => null,
    };
}
