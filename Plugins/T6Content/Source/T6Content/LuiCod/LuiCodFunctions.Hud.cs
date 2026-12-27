using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCod;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine bindings the in-game LUI VM (LUI_CoD_Init(false): T6.HUD, the "HUD" menu and its loading screen) runs
// when it starts, transcribed from the t6mp disassembly in each banner (the reference's lui_cod_functions_hud.cpp).
// The bindings that read the cgame (client numbers, teams, killcam, spectating) read the port's cgame model
// (LuiCodEngine.cgArray, LuiCodCgame.cs).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // Actual PC00975810 converts the optional controller and calls0042efe0,
    // then reads the one PC clientUIActives migration state at011c7850.
    [LuiCodFunction(0x00975810)]
    public static int LUI_CoD_LuaCall_IsMigrating(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        Hks.Hks.hks_pushboolean(L, LuiCodEngine.Current.clientMigrationState != 0 ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097d720: LUI_CoD_LuaCall_SetForceMouseRootFull(on) (disassembly 0097d720..0097d75e): 03426545 (the mouse
    // root pick of LUI_CoD_HandleMouseKey 0096e893 and 006f53d0) = the inline toboolean of argument 1 (present, tag
    // not nil, not a false boolean). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x0097d720)]
    public static int LUI_CoD_LuaCall_SetForceMouseRootFull(uint L)
    {
        LUI_CoD_mouseOnFullRoot_desc = Lui.Lui.LUI_ObjTruthy(lui_t0_arg(L, 1)) ? (byte)1 : (byte)0;
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00971f30: LUI_CoD_LuaCall_BlockGameFromKeyEvent: 00551730 sets 03426544 (the byte LUI_CoD_KeyEvent 004aac20
    // consumes to report the key as handled). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00971f30)]
    public static int LUI_CoD_LuaCall_BlockGameFromKeyEvent(uint L)
    {
        LUI_CoD_keyEventHandled_desc = 1;
        return 0;
    }

    // ===========================================================================================================
    // t6mp 0097dc10: LUI_CoD_LuaCall_IsSplitscreen (disassembly 0097dc10..0097dc6e): with r_dualPlayEnable (03455b70)
    // push false; otherwise push boolean 0042e800() (CL_LocalClient_IsSplitscreen on PC: `xor al, al; ret`). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097dc10)]
    public static int LUI_CoD_LuaCall_IsSplitscreen(uint L)
    {
        if (LuiCodSeam.LUI_CoD_T1Seam_DualPlayEnabled() != 0)
        {
            lui_t0_pushboolean(L, 0);
            return 1;
        }
        lui_t0_pushboolean(L, 0);   // 0042e800
        return 1;
    }

    static LuiCodCgame HudCgame(uint address) =>
        LuiCodEngine.Current.cgArray ?? throw new HksTrapException(address, "cgArray is NULL (retail dereferences it)");

    // ===========================================================================================================
    // t6mp 00977220: Engine.IsDemoShoutcaster: push boolean Demo_IsShoutcastMode() (005184a0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00977220)]
    public static int LUI_CoD_LuaCall_IsDemoShoutcaster(uint L)
    {
        lui_t0_pushboolean(L, LuiCod.Demo_IsShoutcastMode() ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009771d0: Engine.IsShoutcaster([controller]): controller = the truncated argument 1 (0 when absent), lcn =
    // 0042efe0(controller); push boolean 0065cd80(lcn) (spectating on TEAM_SPECTATOR or a shoutcast demo). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009771d0)]
    public static int LUI_CoD_LuaCall_IsShoutcaster(uint L)
    {
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        lui_t0_pushboolean(L, LuiCod.IsSpectatingOrDemoFreeCam_desc(localClientNum) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00976c30: Engine.GetTeamID(controller, clientNum) (disassembly 00976c30..00976cc1): both arguments truncated
    // (0 when absent); for clientNum in [0, 18) and controller in [0, 1): 0042efe0(controller), then
    // cgArray->bgs.clientinfo[clientNum].team (+0x69a8c); else 0. Push the number. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00976c30)]
    public static int LUI_CoD_LuaCall_GetTeamID(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        int clientNum = lui_t0_tointeger(L, 2);
        int team = 0;
        if (clientNum >= 0 && clientNum < 0x12 && controller >= 0 && controller < 1)
        {
            _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
            var cg = HudCgame(0x00976c8e);
            cg.Read("clientinfo.team", "Engine.GetTeamID (00976c30)");
            team = cg.clientinfo[clientNum].team;
        }
        lui_t0_pushnumber(L, team);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00976d40: Engine.GetClientNum([controller]): -1 unless the controller (0 when absent, not range-checked
    // then) is in [0, 1); then 0042efe0(controller) and cgArray->clientNum (+0). Push the number. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00976d40)]
    public static int LUI_CoD_LuaCall_GetClientNum(uint L)
    {
        int clientNum = -1;
        uint arg = lui_t0_arg(L, 1);
        int controller = arg == 0 ? 0 : lui_t0_tointeger(L, 1);
        if (arg == 0 || (controller >= 0 && controller < 1))
        {
            _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
            clientNum = HudCgame(0x00976d73).clientNum;
        }
        lui_t0_pushnumber(L, clientNum);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00976cd0: Engine.GetPredictedClientNum([controller]): as GetClientNum, but the value is
    // cgArray->nextSnap->ps.clientNum (+0x28 -> +0x1b0, dereferenced unchecked).
    // ===========================================================================================================
    [LuiCodFunction(0x00976cd0)]
    public static int LUI_CoD_LuaCall_GetPredictedClientNum(uint L)
    {
        int clientNum = -1;
        uint arg = lui_t0_arg(L, 1);
        int controller = arg == 0 ? 0 : lui_t0_tointeger(L, 1);
        if (arg == 0 || (controller >= 0 && controller < 1))
        {
            _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
            var snap = HudCgame(0x00976d03).nextSnap ?? throw new HksTrapException(0x00976d08, "cgArray->nextSnap is NULL (retail dereferences it)");
            clientNum = snap.ps.clientNum;
        }
        lui_t0_pushnumber(L, clientNum);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00977170: Engine.InKillcam([controller]): 0042efe0(the truncated argument, 0 when absent); push boolean
    // cgArray->inKillCam (+0x69928) != 0. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00977170)]
    public static int LUI_CoD_LuaCall_InKillcam(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        lui_t0_pushboolean(L, HudCgame(0x00977196).inKillCam != 0 ? 1 : 0);
        return 1;
    }
    // ===========================================================================================================
    // t6mp 00977540: Engine.GetRoundsPlayed([controller]): 0042efe0(the truncated argument, 0 when absent); without
    // cgArray or cgArray->nextSnap (+0x28) no result (returns 0); else push nextSnap->matchState.archivedState.
    // roundsPlayed (+0x23b10) as a number. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00977540)]
    public static int LUI_CoD_LuaCall_GetRoundsPlayed(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.nextSnap == null)
            return 0;
        cg.Read("matchState.roundsPlayed", "Engine.GetRoundsPlayed (00977540)");
        lui_t0_pushnumber(L, cg.nextSnap.matchState.roundsPlayed);
        return 1;
    }
    // t6mp 00d45fc0: sbColumnNames (scoreboardColumnType_t -> localize reference; 0 and 1 are "").
    static readonly byte[][] s_sbColumnNames =
    [
        ""u8.ToArray(), ""u8.ToArray(), "MPUI_SCORE"u8.ToArray(), "MPUI_KILLS"u8.ToArray(), "MPUI_DEATHS"u8.ToArray(),
        "MPUI_ASSISTS"u8.ToArray(), "MPUI_DEFENDS"u8.ToArray(), "MPUI_PLANTS"u8.ToArray(), "MPUI_DEFUSES"u8.ToArray(),
        "MPUI_RETURNS"u8.ToArray(), "MPUI_CAPTURES"u8.ToArray(), "MPUI_DESTRUCTIONS"u8.ToArray(), "MPUI_RATIO"u8.ToArray(),
        "MPUI_SURVIVED"u8.ToArray(), "MPUI_STABS"u8.ToArray(), "MPUI_TOMAHAWKS"u8.ToArray(),
        "MPUI_HUMILIATED"u8.ToArray(), "MPUI_X2SCORE"u8.ToArray(), "MPUI_HEADSHOTS"u8.ToArray(),
        "MPUI_DOWNS"u8.ToArray(), "MPUI_REVIVES"u8.ToArray(), "MPUI_AGRKILLS"u8.ToArray(),
        "MPUI_HACKS"u8.ToArray(), "MPUI_POINTS"u8.ToArray(),
        "MPUI_KILLS_CONFIRMED"u8.ToArray(), "MPUI_KILLS_DENIED"u8.ToArray(),
    ];

    // t6mp 0061b650: CG_GetNameForScoreboardColumn(lcn, column): "" (00c18f98) for column > 4 (unsigned), else
    // sbColumnNames[matchScoreBoardData[lcn].scoreboardColumnTypes[column]].
    internal static byte[] CG_GetNameForScoreboardColumn(int localClientNum, int column)
    {
        if ((uint)column > 4)
            return [];
        var engine = LuiCodEngine.Current;
        int type = engine.matchScoreBoardData[localClientNum].scoreboardColumnTypes[column];
        if ((uint)type >= (uint)s_sbColumnNames.Length)
            throw new HksTrapException(0x0061b66c, $"scoreboard column type {type} is past the sbColumnNames entries read from t6mp");
        return s_sbColumnNames[type];
    }

    // ===========================================================================================================
    // t6mp 00980f30: Engine.GetScoreBoardColumnName([controller], [column]) (disassembly 00980f30..0098100c): an empty
    // table first (00702310, left below the result); controller = the primary controller (00576cc0) unless argument 1
    // is a number; column = argument 2 when it is a number, else 0; the column name of 0061b650(0042efe0(controller),
    // column) pushed (nil for NULL). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00980f30)]
    public static int LUI_CoD_LuaCall_GetScoreBoardColumnName(uint L)
    {
        Hks.Hks.hks_createtable(L, 0, 0);
        int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        uint arg1 = lui_t0_arg(L, 1);
        if (arg1 != 0 && lui_cod_isnumber_obj(L, arg1))
            controller = lui_t0_tointeger(L, 1);
        int column = 0;
        uint arg2 = lui_t0_arg(L, 2);
        if (arg2 != 0 && lui_cod_isnumber_obj(L, arg2))
            column = lui_t0_tointeger(L, 2);
        byte[] name = CG_GetNameForScoreboardColumn(LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller), column);
        Hks.Hks.hks_pushlstring(L, name);
        return 1;
    }
    // t6mp 006c3af0: the team's score of matchScoreBoardData[lcn] (+0x160 + team * 4).
    internal static int CG_GetTeamScore_desc(int localClientNum, int team)
    {
        var engine = LuiCodEngine.Current;
        return engine.matchScoreBoardData[localClientNum].teamScores[team];
    }

    // ===========================================================================================================
    // t6mp 0097a5d0: Engine.GetTeamPositions([controller], [teamCount]) (disassembly 0097a5d0..0097a7b5): controller =
    // the primary controller unless argument 1 is a number; teamCount = the gametype setting teamCount (006c43c0(4)),
    // or argument 2 when there are exactly two arguments and it is a number; lcn = 0042efe0(controller). positions[i]
    // (i < 8) = {team i + 1, score = i < teamCount ? 006c3af0(lcn, i + 1) : 0}; qsort(positions, teamCount, 8, 00917230:
    // descending score, then ascending team). A new table; teamCount <= 1: [1] = {score = 006c3af0(lcn, 0), team = 0};
    // else [i + 1] = {score, team, leagueTeamID = va("%lld", 005dce70(lcn, team))} for i < teamCount. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097a5d0)]
    public static int LUI_CoD_LuaCall_GetTeamPositions(uint L)
    {
        int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        uint arg1 = lui_t0_arg(L, 1);
        if (arg1 != 0 && lui_cod_isnumber_obj(L, arg1))
            controller = lui_t0_tointeger(L, 1);
        int teamCount = (int)LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4);
        uint arg2 = lui_t0_arg(L, 2);
        if (L_argbytes(L) == 0x10 && arg2 != 0 && lui_cod_isnumber_obj(L, arg2))
            teamCount = lui_t0_tointeger(L, 2);
        int localClientNum = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        var positions = new (int Team, int Score)[8];
        for (int i = 0; i < 8; ++i)
            positions[i] = (i + 1, i < teamCount ? CG_GetTeamScore_desc(localClientNum, i + 1) : 0);
        if (teamCount > 8)
            throw new HksTrapException(0x0097a6b2, $"GetTeamPositions: qsort of {teamCount} teams runs past the 8 positions (retail overruns its stack array)");
        if (teamCount > 1)
            Array.Sort(positions, 0, teamCount, Comparer<(int Team, int Score)>.Create(
                (a, b) => a.Score != b.Score ? b.Score - a.Score : a.Team - b.Team));
        Hks.Hks.hks_createtable(L, 0, 0);
        if (teamCount <= 1)
        {
            uint vm = Lui.Lui.LUI_luaVM;
            Hks.Hks.L_push(vm, HksObject.Number(1));
            Hks.Hks.hks_createtable(vm, 0, 0);
            Lui.Lui.LUI_SetTableInt("score"u8, CG_GetTeamScore_desc(localClientNum, 0), vm);
            Lui.Lui.LUI_SetTableInt("team"u8, 0, vm);
            Hks.Hks.hks_settable_idx(L, -3);
            return 1;
        }
        for (int i = 0; i < teamCount; ++i)
        {
            uint vm = Lui.Lui.LUI_luaVM;
            Hks.Hks.L_push(L, HksObject.Number(i + 1));
            Hks.Hks.hks_createtable(L, 0, 0);
            Lui.Lui.LUI_SetTableInt("score"u8, positions[i].Score, vm);
            Lui.Lui.LUI_SetTableInt("team"u8, positions[i].Team, vm);
            long leagueTeamId = LuiCodEngine.Current.matchScoreBoardData[localClientNum].leagueTeamIDs[positions[i].Team];
            Lui.Lui.LUI_SetTableString("leagueTeamID"u8, LuiCodSeam.va("%lld"u8, leagueTeamId).Bytes, vm);
            Hks.Hks.hks_settable_idx(L, -3);
        }
        return 1;
    }
    // t6mp 0069e630: the scoreboard's client count of a team: team 10 (TEAM_NUM_TEAMS) -> matchScoreBoardData[lcn].
    // numClients (+0x104); else the clients 0..numClients of the scoreboard's client records (011493a8 + lcn * 0xd38,
    // 0x98 each) on that team. The records are not modelled: a nonzero count reaches them (a loud trap).
    static int CG_GetMatchScoreboardClientCount_desc(int localClientNum, int team)
    {
        var board = LuiCodEngine.Current.matchScoreBoardData[localClientNum];
        if (team == 10)
            return board.numClients;
        if (board.numClients <= 0)
            return 0;
        int count = 0;
        for (int i = 0; i < board.numClients; ++i)
            if (board.rows[i].team == team)
                ++count;
        return count;
    }

    // ===========================================================================================================
    // t6mp 0097a970: Engine.GetMatchScoreboardClientCount([team]): team = the truncated argument 1 (0 when absent);
    // push 0069e630(Com_LocalClients_GetPrimary() (006b40f0), team) as a number. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097a970)]
    public static int LUI_CoD_LuaCall_GetMatchScoreboardClientCount(uint L)
    {
        int team = lui_t0_tointeger(L, 1);
        lui_t0_pushnumber(L, CG_GetMatchScoreboardClientCount_desc(LuiCodSeam.Com_LocalClients_GetPrimary(), team));
        return 1;
    }
    // ===========================================================================================================
    // t6mp 009789a0: Engine.GetActiveLocalClientsCount: push 004c9850() as a number (1 when clientUIActives[0].flags
    // (011c7840) bit 0 is set, else 0: PC has one local client). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009789a0)]
    public static int LUI_CoD_LuaCall_GetActiveLocalClientsCount(uint L)
    {
        lui_t0_pushnumber(L, (LuiCodEngine.Current.clientUIActiveFlags & 1) != 0 ? 1 : 0);
        return 1;
    }
    // ===========================================================================================================
    // t6mp 00980380: Engine.GetFactionForClient([clientNum]): clientNum = the truncated argument 1 (0 when absent); map =
    // Dvar_GetString(ui_mapname) (0294e0bc, 006f53a0); 00497e20(Com_LocalClients_GetPrimary(), clientNum, map): team =
    // cgArray->bgs.clientinfo[clientNum].team (+0x2c) when the gametype setting teamCount > 1, else its ffaTeam (+0x34);
    // Com_FactionLookup(team, map) (00438670). A faction is pushed as a string (1 result); NULL pushes nothing (0).
    // ===========================================================================================================
    [LuiCodFunction(0x00980380)]
    public static int LUI_CoD_LuaCall_GetFactionForClient(uint L)
    {
        int clientNum = lui_t0_tointeger(L, 1);
        LuiCStr map = LuiCodSeam.LUI_CoD_MPSeam_DvarGetString(LuiCodSeam.LUI_CoD_Seam_DvarFindVar(LuiCStr.Copy("ui_mapname"u8)));
        _ = LuiCodSeam.Com_LocalClients_GetPrimary();
        var cg = HudCgame(0x00497e21);
        var info = cg.clientinfo[clientNum];
        bool teams = LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4) > 1;
        cg.Read("clientinfo.team", "Engine.GetFactionForClient (00980380)");
        LuiCStr faction = Com_FactionLookup_desc(teams ? info.team : info.ffaTeam, map);
        if (faction.IsNull)
            return 0;
        Hks.Hks.hks_pushlstring(L, faction.Bytes);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009774f0: Engine.IsSpectatingActiveClient([controller]): 0042efe0(the truncated argument 1); push boolean
    // 0066b6c0: cgArray and nextSnap, clientinfo[nextSnap->ps.clientNum].team != TEAM_SPECTATOR (9) and
    // nextSnap->ps.pm_type (+0x14) < 10. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009774f0)]
    public static int LUI_CoD_LuaCall_IsSpectatingActiveClient(uint L)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = LuiCodEngine.Current.cgArray;
        bool active = false;
        if (cg != null && cg.nextSnap != null)
        {
            var ps = cg.nextSnap.ps;
            active = cg.clientinfo[ps.clientNum].team != 9 && ps.pm_type < 10;
        }
        lui_t0_pushboolean(L, active ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00980400: Engine.GetLeagueTeamIDForClient(controller, clientNum): outside the league game mode (5b44c0(6))
    // push "0" (00c1bbc8). In league play the clientinfo's league team ID as "%lld" (league play is not transcribed:
    // a loud trap). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00980400)]
    public static int LUI_CoD_LuaCall_GetLeagueTeamIDForClient(uint L)
    {
        if (LuiCodParty.GameModeIsMode(6))
            throw new HksTrapException(0x00980428, "Engine.GetLeagueTeamIDForClient in league play is not transcribed");
        Hks.Hks.hks_pushlstring(L, "0"u8);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097a0c0 (helper 0065df60): Engine.GetXPScale([controller]) (notificationpopups.lua; reference
    // lui_cod_seam_client.cpp:2363): reads scr_xpscale (025e45a4, value discarded) and ui_xpscale (02562bd0, the
    // scale), then picks the controller's double-XP group bits (s_doubleXPData.controllerGroups[controller] when
    // non-zero, else 1; CL_LocalClient_IsSplitscreen 0042e800 is constant false on PC). Pushes scale when those
    // bits intersect s_doubleXPData.serverXPGroupMask (024e9fd0), otherwise 1.0f. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097a0c0)]
    public static int LUI_CoD_LuaCall_GetXPScale(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        var dvars = Dvars.Current;
        _ = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("scr_xpscale"u8));
        float scale = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("ui_xpscale"u8));
        uint serverMask = LuiCodParty.Live_DoubleXPGetServerXPGroupMask_NotRetail();
        uint controllerGroups = LuiCodParty.Live_DoubleXPGetGroupMaskForController_NotRetail(controller);
        uint groups = controllerGroups != 0 ? controllerGroups : 1u;
        lui_t0_pushnumber(L, (serverMask & groups) != 0 ? scale : 1.0f);
        return 1;
    }
}
