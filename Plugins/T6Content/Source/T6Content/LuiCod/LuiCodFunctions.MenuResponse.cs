using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The menu response the in-game LUI sends (Engine.SendMenuResponse(controller, menuName, response)), t6mp 00973750:
// the menu is found by name in the menu configstrings (0x80a + n, n below 0x20, empty entries skipped, I_strnicmp whole-string compare
// 005b9a00); an unknown menu prints "LUI WARNING: Menu %s not precached! Unable to send menu response." (the shared empty
// function 00909e90: nothing in a release build); otherwise the console line "cmd mr <serverId> <n> <response>\n" is added to the
// command buffer of the controller (Cbuf_AddText 005bdf70), where the `cmd` command (LuiCodCmdClient) forwards it to the server. The
// serverId is clc.serverId (0x011d0acc), the configstring 3 value the gamestate set.
// ============================================================================
internal static partial class LuiCodFunctions
{
    [LuiCodFunction(0x00973750)]
    public static int LUI_CoD_LuaCall_SendMenuResponse(uint L)
    {
        int controller = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        LuiCStr menu = lui_t0_tostring(L, 2);
        LuiCStr response = lui_t0_tostring(L, 3);
        LuiCodEngine engine = LuiCodEngine.Current;
        int index = 0;
        for (; index < MenuConfigstringCount; ++index)
        {
            ReadOnlySpan<byte> name = engine.gameState.Get(MenuConfigstringBase + index);
            if (name.Length != 0 && System.Text.Encoding.Latin1.GetString(name).Equals(menu.Text, StringComparison.OrdinalIgnoreCase))
                break;
        }
        if (index == MenuConfigstringCount)
            return 0;
        string line = $"cmd mr {engine.gameState.serverId} {index} {response.Text}\n";
        if (Environment.GetEnvironmentVariable("T6_MENU_TRACE") == "1")
            Console.Error.WriteLine($"T6 menu trace: authored response controller={controller} menu={menu.Text} index={index} response={response.Text} serverId={engine.gameState.serverId}");
        engine.Cmd.Cbuf_AddText(controller, System.Text.Encoding.Latin1.GetBytes(line));
        return 0;
    }

    const int MenuConfigstringBase = 0x80a, MenuConfigstringCount = 0x20;
}
