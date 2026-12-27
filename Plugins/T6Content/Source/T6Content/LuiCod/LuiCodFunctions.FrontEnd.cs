using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine bindings the front end's navigation reaches (ESC / back, the MainMenu buttons and the menus they open,
// found by `T6ContentTests lui-cod --survey`), transcribed from the reference's lui_cod_functions_*.cpp and checked
// against the decrypted t6mp image. Engine state goes through the LuiCod seams (LuiCodSeam.*.cs).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00535e70 (descriptive; lui_cod_functions_lobby_s12.cpp:223): the local client of a controller
    // (Com_ControllerIndex_GetLocalClientNum 0042efe0); -1 -> 0, else clientUIActives[lcn].flags (011c7840, stride
    // 0x458) >> 5 & 1. PC has the one clientUIActives entry.
    // ---------------------------------------------------------------------------------------------------------------
    static int CL_ControllerIsInGame_desc(int controllerIndex)
    {
        int lcn = Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        if (lcn <= -1)
            return 0;
        return LuiCodEngine.Current.clientUIActiveFlags >> 5 & 1;
    }

    // ===========================================================================================================
    // t6mp 00979300: LUI_CoD_LuaCall_IsInGame (Engine.IsInGame; lui_cod_functions_lobby_s12.cpp:223-231): push
    // boolean 00535e70(Com_ControllerIndexes_GetPrimary() 00576cc0) != 0. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00979300)]
    public static int LUI_CoD_LuaCall_IsInGame(uint L)
    {
        lui_t0_pushboolean(L, CL_ControllerIsInGame_desc(Com_ControllerIndexes_GetPrimary()) != 0 ? 1 : 0);
        return 1;
    }
}
