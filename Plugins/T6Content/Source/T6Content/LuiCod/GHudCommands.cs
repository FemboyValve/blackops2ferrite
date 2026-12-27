using System.Text;
using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The server commands that reach the LUI HUD or the client's dvars (CG_DeployServerCommand cases of t6mp 007d0950):
//   'D'  CG_ParseLUINotify (006a9f00)         the script's luinotifyevent: a Lua event with integer data
//   '^'  CG_SetClientDvarFromServer (007d00e0) the script's setclient* builtins: one command per dvar_cmd_t
//   'N'  CG_OpenScriptMenu (007cfea0)          openmenu: "popup_script_menu"
//   'M'  CG_CloseScriptMenu (00425b80)         closemenu
//   '@'  (00575ab0)                            closeingamemenu: "close_all_ingame_menus"
// The sending half is the server fork's (Docs/T6HudPort.md "Server commands").
// ============================================================================

internal static partial class LuiCod
{
    // ===== t6mp 006a9f00: CG_ParseLUINotify(localClientNum) =====
    // argv[1] = the event name's index into the localized strings (CS 0x1e8 + index; luinotifyevent precaches it with
    // istring), argv[2] = the number of integer data values, argv[3..] = the values. With a demo playing the event
    // "open_ingame_menu" is dropped (510790). Else the event on the controller's root: "controller", and when the count
    // is positive "data" = an array of the values (index 1..count, atoi of argv[2 + i]).
    internal static void CG_ParseLUINotify(int localClientNum, LuiCodCmd.CmdArgs args, LuiCodEngine engine)
    {
        int nameIndex = LuiCodSeam.atoi(LuiCStr.Copy(args.Cmd_Argv(1)));
        int count = LuiCodSeam.atoi(LuiCStr.Copy(args.Cmd_Argv(2)));
        byte[] eventName = engine.gameState.Get(nameIndex + 0x1e8).ToArray();
        if (engine.demoPlaying && string.Equals(Encoding.Latin1.GetString(eventName), "open_ingame_menu", StringComparison.OrdinalIgnoreCase))
            return;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controller)), eventName, LUI_luaVM) == 0)
            return;
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        if (count > 0)
        {
            LUI_BeginTable("data"u8, count, 0, LUI_luaVM);
            for (int i = 1; i <= count; ++i)
                LUI_SetTableIntIndexed(i, LuiCodSeam.atoi(LuiCStr.Copy(args.Cmd_Argv(i + 2))), LUI_luaVM);
            LUI_EndTable(LUI_luaVM);
        }
        LUI_EndEvent(LUI_luaVM);
    }

    // ===== t6mp 006e8cd0: the script menu popup (CG_OpenScriptMenu's 006aec20 -> 006e8cd0) =====
    // "popup_script_menu" on the controller's root: "menuName" and, when the flag is set, boolean "useMouse" true.
    internal static void LUIX_PopupScriptMenu(int localClientNum, ReadOnlySpan<byte> menuName, bool useMouse)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controller)), "popup_script_menu"u8, LUI_luaVM) == 0)
            return;
        LUI_SetTableString("menuName"u8, menuName, LUI_luaVM);
        if (useMouse)
            LUI_SetTableBool("useMouse"u8, true, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // The tail of 00575ab0: "close_all_ingame_menus" {controller}.
    internal static void LUIX_CloseAllIngameMenus(int localClientNum)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controller)), "close_all_ingame_menus"u8, LUI_luaVM) == 0)
            return;
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }
}

internal sealed partial class LuiCodCgameHudState
{
    // dvar_cmd_t (ghidra_types.h) -> the dvar the t6mp jump table 007d0200 sets (value as a string, source
    // DVAR_SOURCE_SCRIPT 2 through 0040e830). null: the case has no dvar (see CG_SetClientDvarFromServer).
    const int DVAR_CMD_AIM_LOCKON_PITCH_STRENGTH = 0, DVAR_CMD_AMMO_COUNTER_HIDE = 1, DVAR_CMD_CG_OBJECTIVE_TEXT = 2,
        DVAR_CMD_COMPASS = 3, DVAR_CMD_DRAW_TALK = 4, DVAR_CMD_FOV = 5, DVAR_CMD_HUD_HARDCORE = 6,
        DVAR_CMD_PLAYER_SPRINT_TIME = 7, DVAR_CMD_MINI_SCOREBOARD_HIDE = 8, DVAR_CMD_NUM_LIVES = 9,
        DVAR_CMD_PLAYER_PUSH_AMOUNT = 10, DVAR_CMD_PLAYER_STEP_ON_ACTORS = 11, DVAR_CMD_SCRIPT_MAIN_MENU = 12,
        DVAR_CMD_THIRD_PERSON = 13, DVAR_CMD_THIRD_PERSON_ANGLE = 14, DVAR_CMD_COUNT = 15;

    static readonly string?[] s_clientDvarNames =
    [
        "aim_lockon_pitch_strength",    // 0   t6mp 010658a4 (registered at 004e0f38)
        "ammoCounterHide",              // 1   t6mp 0106871c (0041c0e0)
        null,                           // 2   cg + 0x682cd, the objective text
        "compass",                      // 3   t6mp 01079d58 (004ad944)
        "cg_drawTalk",                  // 4   t6mp 01142398 (004db0ac)
        "cg_fov",                       // 5   t6mp 0114227c (006114dc)
        null,                           // 6   t6mp 029867f0: no instruction in t6mp writes this pointer, it stays NULL
        "player_sprintTime",            // 7   t6mp 0324f99c
        "miniscoreboardhide",           // 8   t6mp 02562b20 (0088c3f4)
        "scr_numLives",                 // 9   t6mp 02562bdc (0088c2cf)
        "playerPushAmount",             // 10  t6mp 0324d6c8
        null,                           // 11  PLAYER_STEP_ON_ACTORS: the case is a bare return in t6mp
        null,                           // 12  cg + 0x68754, the script main menu
        "cg_thirdPerson",               // 13  t6mp 010aa224 (00611f17)
        "cg_thirdPersonAngle",          // 14  t6mp 011422b4 (00611ed8)
    ];

    // ===== t6mp 007d0d24: the '^' case, then 007d00e0 CG_SetClientDvarFromServer (reference 004966e0) =====
    // argv[1] (copied into 0x80 bytes) is the dvar_cmd_t as text, argv[2] the value. Case 2 copies the value (0x400
    // bytes, I_strncpyz) to cg + 0x682cd (the objective text), case 12 (0x100 bytes) to cg + 0x68754 (the script main
    // menu), 11 does nothing, 6 sets the NULL dvar pointer (nothing); every other case sets its dvar from the string
    // with source DVAR_SOURCE_SCRIPT. A command above 14 does nothing in t6mp (the jump table is guarded by `cmp ecx, 0xe;
    // ja ret`; the reference prints "Attempted to set unknown dvar on client.").
    void CG_SetClientDvarFromServer(LuiCodCgame cg)
    {
        byte[] first = args_.Cmd_Argv(1).ToArray();
        if (first.Length > 0x7f)
            first = first[..0x7f];
        ReadOnlySpan<byte> value = args_.Cmd_Argv(2);
        int command = LuiCodSeam.atoi(LuiCStr.Copy(first));
        if ((uint)command >= DVAR_CMD_COUNT)
            return;
        switch (command)
        {
            case DVAR_CMD_CG_OBJECTIVE_TEXT:
                cg.objectiveText = Truncate(value.ToArray(), 0x3ff);
                return;
            case DVAR_CMD_SCRIPT_MAIN_MENU:
                cg.scriptMainMenu = Truncate(value.ToArray(), 0xff);
                return;
            case DVAR_CMD_HUD_HARDCORE:
            case DVAR_CMD_PLAYER_STEP_ON_ACTORS:
                return;
        }
        string name = s_clientDvarNames[command]!;
        Dvar? dvar = Dvars.Current.Dvar_FindVar(Encoding.Latin1.GetBytes(name));
        Dvars.Current.Dvar_SetFromStringFromSource(dvar, value, DvarSetSource.Script);
    }

    // ===== t6mp 007cfea0: CG_OpenScriptMenu(localClientNum) =====
    // argv[1] = the menu's index into the script menu configstrings (0x80a + index, precachemenu's table, at most 0x1f).
    // An index above 0x1f or an empty configstring is the console message "Invalid script menu %d" (00bf30dc,
    // 005bdf70(localClientNum, va(...)) -- reported here). The menu opens with 006aec20(localClientNum, name,
    // useMouse), whose body is the "popup_script_menu" event; useMouse is true when there is no argv[2] or it is "".
    void CG_OpenScriptMenu(int localClientNum)
    {
        int index = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
        if ((uint)index > 0x1f || engine_.gameState.Get(index + 0x80a).Length == 0)
        {
            LuiCodSeam.Print($"CG_OpenScriptMenu: unknown script menu {index} (t6mp 007cfea0 console message 00bf30dc)\n");
            return;
        }
        bool useMouse = args_.Cmd_Argc() <= 2 || args_.Cmd_Argv(2).Length == 0;
        if (Environment.GetEnvironmentVariable("T6_MENU_TRACE") == "1")
            Console.Error.WriteLine($"T6 menu trace: client popup index={index} name={Encoding.Latin1.GetString(engine_.gameState.Get(index + 0x80a))} useMouse={useMouse}");
        LuiCod.LUIX_PopupScriptMenu(localClientNum, engine_.gameState.Get(index + 0x80a), useMouse);
    }

    // ===== t6mp 00425b80: CG_CloseScriptMenu(localClientNum, 1) =====
    // 006537f0: with the active menu type 7 (a script menu in the legacy UI) the legacy focused menu closes
    // (UI_CloseFocusedMenu 0045bda0). Then the current script menu name (114eb80 + lcn * 0x48) is cleared.
    void CG_CloseScriptMenu(int localClientNum)
    {
        if (engine_.currentMenuType == 7)
            engine_.UI_CloseFocusedMenu(localClientNum);
    }

    // ===== t6mp 00575ab0: the '@' case (closeingamemenu) =====
    // 006678c0(localClientNum) validates the local client; the legacy menu type 3 (the in-game menu) closes its focused
    // menu (0045bda0); UI_SetActiveMenu(localClientNum, 0); then "close_all_ingame_menus" {controller}.
    void CG_CloseInGameMenu(int localClientNum)
    {
        if (engine_.currentMenuType == 3)
            engine_.UI_CloseFocusedMenu(localClientNum);   // 00575ac8
        engine_.PartyClient?.UI_SetActiveMenu(localClientNum, 0);
        LuiCod.LUIX_CloseAllIngameMenus(localClientNum);
    }
}
