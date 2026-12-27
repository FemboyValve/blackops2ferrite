using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// Engine.ServerList* (t6mp 00973b50..00973d40): the bindings of the SYSTEM LINK > JOIN GAME server browser
// (mainmenu.lua's JOIN GAME action, ui/t6/menus/serverbrowserpopup.lua, ui/t6/serverlist.lua). The engine side is
// UiServerBrowser.cs. Each takes the controller as argument 1 (tonumber 00438890 / _ftol2, 0 when absent) and uses
// its local client (0042efe0); the UI context lookup (0056f950 -> 00667bd0) always yields uiInfo, so it is not
// modelled.
// ============================================================================
internal static partial class LuiCodFunctions
{
    // t6mp 00973b50: Engine.ServerListJoinServer(controller, serverIndex): 00402ef0(lcn, uiContext, serverIndex).
    [LuiCodFunction(0x00973b50)]
    public static int LUI_CoD_LuaCall_ServerListJoinServer(uint L)
    {
        int lcn = Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        LuiCodParty.UI_JoinServer_desc(lcn, lui_t0_tointeger(L, 2));
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00973bd0: Engine.ServerListGetServers: a new table (lua_createtable(L, 0, 0) 00702310), 00584080(L) fills
    // it; returns 1. 00584080: source = ui_netSource; 00547110(Com_LocalClients_GetPrimary(), its UI context); for
    // each displayed server i: its info and hostname (UiServerBrowser's UI_ServerList_ReadRow_desc), key i + 1 with a
    // new table (00579630) holding serverIndex = i (006d39d0), hostname, mapname = UI_GetMapDisplayName (00530160),
    // gametype = 0044c300(gametype, NULL), clients, isInGame (the info strings; LUI_SetTableString 0066afa0), stored
    // (LUI_EndTable 004ccfb0).
    // ---------------------------------------------------------------------------------------------------------------
    [LuiCodFunction(0x00973bd0)]
    public static int LUI_CoD_LuaCall_ServerListGetServers(uint L)
    {
        var e = LuiCodEngine.Current;
        hks_createtable(L, 0, 0);
        int source = LuiCodParty.DvarInt("ui_netSource"u8);
        LuiCodParty.UI_CheckServerCount_desc(Com_LocalClients_GetPrimary());
        for (int i = 0; i < e.serverStatusNumDisplayServers; ++i)
        {
            LuiCodParty.UI_ServerList_ReadRow_desc(source, i);
            ReadOnlySpan<byte> info = e.serverListInfo;
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            Lui.Lui.LUI_SetTableInt("serverIndex"u8, i, L);
            Lui.Lui.LUI_SetTableString("hostname"u8, LuiCodParty.CStrOf(e.serverListHostName), L);
            Lui.Lui.LUI_SetTableString("mapname"u8,
                LuiCodParty.UI_GetMapDisplayName(LuiCodParty.Info_ValueForKey(info, "mapname"u8)).Bytes, L);
            Lui.Lui.LUI_SetTableString("gametype"u8,
                LuiCodParty.UI_GetGameTypeDisplayName(LuiCodParty.Info_ValueForKey(info, "gametype"u8)).Bytes, L);
            Lui.Lui.LUI_SetTableString("clients"u8, LuiCodParty.Info_ValueForKey(info, "clients"u8), L);
            Lui.Lui.LUI_SetTableString("isInGame"u8, LuiCodParty.Info_ValueForKey(info, "isInGame"u8), L);
            Lui.Lui.LUI_EndTable(L);
        }
        return 1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00973bf0: Engine.ServerListUpdateFilter(controller): ui_netSource == 0 (AS_LOCAL) ->
    // UI_StartServerRefresh(lcn, 1); UI_BuildServerDisplayList(lcn, uiInfo, 1); UI_FeederSelection(lcn, uiContext,
    // FEEDER_SERVERS (00d30a00 = 2.0f), 0). Returns 0.
    // ---------------------------------------------------------------------------------------------------------------
    [LuiCodFunction(0x00973bf0)]
    public static int LUI_CoD_LuaCall_ServerListUpdateFilter(uint L)
    {
        int lcn = Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        if (LuiCodParty.DvarInt("ui_netSource"u8) == 0)
            LuiCodParty.UI_StartServerRefresh(lcn, true);
        LuiCodParty.UI_BuildServerDisplayList(lcn, 1);
        LuiCodParty.UI_FeederSelection(lcn, 2.0f, 0);
        return 0;
    }

    // t6mp 00973c80: Engine.ServerListRefreshFilter(controller): UI_StartServerRefresh(lcn, 0);
    // UI_BuildServerDisplayList(lcn, uiInfo, 1). Returns 0.
    [LuiCodFunction(0x00973c80)]
    public static int LUI_CoD_LuaCall_ServerListRefreshFilter(uint L)
    {
        int lcn = Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        LuiCodParty.UI_StartServerRefresh(lcn, false);
        LuiCodParty.UI_BuildServerDisplayList(lcn, 1);
        return 0;
    }

    // t6mp 00973ce0: Engine.ServerListRefreshServers(controller): UI_StartServerRefresh(lcn, 1);
    // UI_BuildServerDisplayList(lcn, uiInfo, 1). Returns 0.
    [LuiCodFunction(0x00973ce0)]
    public static int LUI_CoD_LuaCall_ServerListRefreshServers(uint L)
    {
        int lcn = Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        LuiCodParty.UI_StartServerRefresh(lcn, true);
        LuiCodParty.UI_BuildServerDisplayList(lcn, 1);
        return 0;
    }

    // t6mp 00973d40: Engine.ServerListStopRefresh: UI_StopServerRefresh (00462820); nextDisplayRefresh (02982b4c) = 0;
    // 029859d4 = 0. Returns 0.
    [LuiCodFunction(0x00973d40)]
    public static int LUI_CoD_LuaCall_ServerListStopRefresh(uint L)
    {
        var e = LuiCodEngine.Current;
        LuiCodParty.UI_StopServerRefresh();
        e.serverStatusNextDisplayRefresh = 0;
        e.uiPeerRefreshPending_desc = 0;
        return 0;
    }
}
