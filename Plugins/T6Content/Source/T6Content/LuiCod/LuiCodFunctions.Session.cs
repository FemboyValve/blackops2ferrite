using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The session-state Engine bindings the MP front end and the loading screen read (the session and game mode bits,
// the Demonware sign-in), transcribed from the t6mp disassembly in each banner (the reference's
// lui_cod_functions_lobby_s12.cpp for IsSignedInToDemonware). Demonware is out of scope: the Live user record's
// connection state stays at Live_Base_Init's WIN_STATUS_NOT_CONNECTED (1), the state a retail client with no route
// to Demonware reports (cl_live_base_client.cpp:32-58).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 0097bf50: LUI_CoD_LuaCall_IsSignedInToDemonware(controller?) (disassembly 0097bf50..0097bfbc):
    //   controller = Com_ControllerIndexes_GetPrimary() (00576cc0); when base < top and arg 1 is a number (00434d30),
    //   controller = _ftol2(tonumber(arg 1)) (00438890, 00a74ee0).
    //   push boolean 0056f690(controller) = s_winUserData[controller].connectionState (03050c60 + controller * 0x1070)
    //   == 10 (WIN_STATUS_CONNECTED). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097bf50)]
    public static int LUI_CoD_LuaCall_IsSignedInToDemonware(uint L)
    {
        int controller = LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (L_base(L) < L_top(L) && lui_cod_isnumber_obj(L, L_base(L)))
            controller = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        lui_t0_pushboolean(L, Live_IsConnectedToDemonware_desc(controller) ? 1 : 0);
        return 1;
    }

    // t6mp 0056f690 (descriptive): s_winUserData[controller].connectionState == 10. PC has one Live user record
    // (0x1070 bytes at 03050c60); another index reads past it, a loud trap as LUI_CoD_T0Seam_AreStatsFetched does.
    static bool Live_IsConnectedToDemonware_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x0056f690, $"s_winUserData[{controller}]: PC has one Live user record");
        return LuiCodEngine.Current.liveConnectionState == 10;
    }

    // ===========================================================================================================
    // t6mp 00971370: LUI_CoD_LuaCall_SessionModeIsMode(mode) (disassembly 00971370..009713bb): mode = base < top ?
    // _ftol2(tonumber(arg 1)) (00438890, 00a74ee0; no type test) : 0; push boolean Com_SessionMode_IsMode(mode)
    // (0064a740: bit mode of sSessionModeState 02562ac4). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00971370)]
    public static int LUI_CoD_LuaCall_SessionModeIsMode(uint L)
    {
        int mode = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        lui_t0_pushboolean(L, LUI_CoD_MPSeam_SessionModeIsMode(mode) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00971430: LUI_CoD_LuaCall_GameModeIsMode(mode) (disassembly 00971430..0097147b): mode as in
    // SessionModeIsMode; push boolean Com_GameMode_IsMode(mode) (005b44c0: (1 << (mode & 0x1f)) & sGameModeState
    // 02560890). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00971430)]
    public static int LUI_CoD_LuaCall_GameModeIsMode(uint L)
    {
        int mode = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        lui_t0_pushboolean(L, (LuiCodEngine.Current.gameModeState & (1 << (mode & 0x1f))) != 0 ? 1 : 0);
        return 1;
    }
}
