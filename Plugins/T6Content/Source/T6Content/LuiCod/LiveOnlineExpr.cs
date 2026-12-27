using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

internal static partial class LuiCodUiExpr
{
    // ===== rpnFunctions[345] "IsDemonwareFetchingDone" (name index 321; table slot 00d6274c). The body address in t6mp is not read here;
    // the recomp has it as 006eaae0 [B]: controller = clientGameStates[lcn].controllerIndex, then INT
    // Live_GetConnectivityInformation(controller, &mask, true) (recomp 007cfab0; the t6mp frame's 00614e30 -> 005834d0 uses the same
    // required mask 0x51bee): true when every REQUIRED connectivity bit is set. Signed-in semantics: LuiCodParty.Live_GetConnectivityInformation_NotRetail. =====
    static void IsDemonwareFetchingDone(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        bool done = LuiCodParty.Live_GetConnectivityInformation_NotRetail(controller, out int mask, true);
        LuiCodParty.OnlineTrace("UIExpression.IsDemonwareFetchingDone(" + controller + ")", (done ? "true" : "false") + " mask 0x" + mask.ToString("x"));
        lui_t0_expr_push(stack, VAL_INT, done ? 1 : 0);
    }
}
