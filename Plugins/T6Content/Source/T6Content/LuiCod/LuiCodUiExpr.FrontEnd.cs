using static T6.Content.LuiCod.LuiCodExpDataType;

namespace T6.Content.LuiCod;

// ============================================================================
// t6mp rpnFunctions bodies (menu expressions, table 00d621e8) that the front end's navigation reaches (ESC / back,
// the MainMenu buttons and the menus they open) and that the reference does not transcribe: its client seam falls back
// to the dedicated server's engine table for them (lui_cod_seam_client.cpp:284-313), which this port does not have.
// Each body is transcribed from the decrypted t6mp image; the table slot is 00d621e8 + index * 4.
//
// Every body ends with t6mp's push sequence (LuiCodUiExpr.lui_t0_expr_push): stack[numOperandLists] gets
// operands[0] = {type, value}, operandCount (+0x50) = 1, operands[1].dataType (+8) = VAL_INT, numOperandLists++.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    // ===== t6mp 008b4060: rpnFunctions[273 + 0x18] "IsInGame" (slot 00d6268c): INT (CL_AllLocalClientsDisconnected()
    // (005c09c0) == 0) (`call 005c09c0; test al, al; sete cl`). The server's IsInGame (006e01c0) inlines the same
    // clientUIActives loop. =====
    static void IsInGame(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCod.lui_cod_CL_AllLocalClientsDisconnected() ? 0 : 1);

    // ===== t6mp 008b8b70: rpnFunctions[394 + 0x18] "IsControllerBeingUsed" (slot 00d62870): INT
    // (Com_LocalClient_IsBeingUsed(localClientNum) (00598260) != 0), the dispatcher's local client itself. =====
    static void IsControllerBeingUsed(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodSeam.Com_LocalClient_IsBeingUsed(localClientNum) ? 1 : 0);

    static readonly LUI_CoD_ExpressionFunction s_IsInGame = IsInGame;
    static readonly LUI_CoD_ExpressionFunction s_IsControllerBeingUsed = IsControllerBeingUsed;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_FrontEnd_ExpressionFunction(int index) => index switch
    {
        273 + 0x18 => s_IsInGame,                              // IsInGame              00d6268c -> 008b4060
        394 + 0x18 => s_IsControllerBeingUsed,                 // IsControllerBeingUsed 00d62870 -> 008b8b70
        _ => LUI_CoD_Lobby_ExpressionFunction(index)      // LuiCodUiExpr.Lobby.cs
            ?? LUI_CoD_Profile_ExpressionFunction(index)  // LuiCodUiExpr.Profile.cs
            ?? LUI_CoD_Hud_ExpressionFunction(index)      // LuiCodUiExpr.Hud.cs
            ?? LUI_CoD_GametypeSettings_ExpressionFunction(index) // LuiCodUiExpr.GametypeSettings.cs
            ?? LUI_CoD_Cac_ExpressionFunction(index),          // LuiCodUiExpr.Cac.cs
    };
}
