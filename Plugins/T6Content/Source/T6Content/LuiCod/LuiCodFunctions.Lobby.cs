using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;
using static T6.Content.LuiCod.LuiCodParty;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine bindings the offline lobby path runs -- CoD.SwitchToSystemLinkLobby (ui/t6/switchlobbies.lua main/16),
// PrivateLocalGameLobby and the lobby panes -- transcribed from the decrypted t6mp image (each banner's disassembly;
// the reference's lui_cod_functions_local.cpp / lui_cod_functions_lobby_s12.cpp / lui_cod_functions_lobby_players_mp.cpp
// were read against it). The party state they read is the party system's (Party.*.cs).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // t6mp 00971260-style toboolean of argument 1: present, tag not nil, not a false boolean.
    static bool lui_lobby_toboolean(uint L, int idx)
    {
        uint o = lui_t0_arg(L, idx);
        if (o == 0)
            return false;
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TNIL)
            return false;
        return !((v.t & 0xf) == HKS_TBOOLEAN && v.v == 0);
    }

    static HksMemory PM => HksVm.Current.Memory;

    // ===========================================================================================================
    // t6mp 009713c0: Engine.GameModeResetModes: Com_GameMode_ResetModes (006d0510: a locked mode block (0256088c)
    // prints its assert (Com_Error level 0), then sGameModeState = 0). Returns 0.
    // t6mp 00971360: Engine.SessionModeResetModes: Com_SessionMode_ResetModes (004b1930: the lock asserts, then bits
    // 2, 3, 1, 0 of sSessionModeState cleared). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x009713c0)]
    public static int LUI_CoD_LuaCall_GameModeResetModes(uint L)
    {
        LuiCodEngine.Current.gameModeState = 0;
        return 0;
    }

    [LuiCodFunction(0x00971360)]
    public static int LUI_CoD_LuaCall_SessionModeResetModes(uint L)
    {
        var e = LuiCodEngine.Current;
        e.sessionModeState &= unchecked((int)0xfffffffb);
        e.sessionModeState &= unchecked((int)0xfffffff7);
        e.sessionModeState &= unchecked((int)0xfffffffd);
        e.sessionModeState &= unchecked((int)0xfffffffe);
        return 0;
    }

    // t6mp 00525b60: Com_SessionMode_SetMode(mode, value) (the lock assert, then the bit).
    static void Com_SessionMode_SetMode(int mode, bool value)
    {
        var e = LuiCodEngine.Current;
        if (value)
            e.sessionModeState |= 1 << (mode & 0x1f);
        else
            e.sessionModeState &= ~(1 << (mode & 0x1f));
    }

    // ===========================================================================================================
    // t6mp 009712e0 / 00971260 / 009712a0 / 00971320: Engine.SessionModeSetOffline / SetOnlineGame / SetSystemLink /
    // SetPrivate: the toboolean of argument 1, then Com_SessionMode_SetMode(0 / 2 / 1 / 3, value). Return 0.
    // ===========================================================================================================
    [LuiCodFunction(0x009712e0)]
    public static int LUI_CoD_LuaCall_SessionModeSetOffline(uint L)
    {
        Com_SessionMode_SetMode(0, lui_lobby_toboolean(L, 1));
        return 0;
    }

    [LuiCodFunction(0x00971260)]
    public static int LUI_CoD_LuaCall_SessionModeSetOnlineGame(uint L)
    {
        Com_SessionMode_SetMode(2, lui_lobby_toboolean(L, 1));
        return 0;
    }

    [LuiCodFunction(0x009712a0)]
    public static int LUI_CoD_LuaCall_SessionModeSetSystemLink(uint L)
    {
        Com_SessionMode_SetMode(1, lui_lobby_toboolean(L, 1));
        return 0;
    }

    [LuiCodFunction(0x00971320)]
    public static int LUI_CoD_LuaCall_SessionModeSetPrivate(uint L)
    {
        Com_SessionMode_SetMode(3, lui_lobby_toboolean(L, 1));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 009713d0: Engine.GameModeSetMode: value = toboolean(arg 2) (read first), mode = _ftol2(tonumber(arg 1)) or
    // 0; Com_GameMode_SetMode(mode, value) (00402a30: the lock assert, then bit `mode` of sGameModeState). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x009713d0)]
    public static int LUI_CoD_LuaCall_GameModeSetMode(uint L)
    {
        bool value = lui_lobby_toboolean(L, 2);
        int mode = lui_t0_tointeger(L, 1);
        var e = LuiCodEngine.Current;
        if (value)
            e.gameModeState |= 1 << (mode & 0x1f);
        else
            e.gameModeState &= ~(1 << (mode & 0x1f));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00970a20: Engine.PartySetMaxPlayerCount: the running party we are in (00548cf0); with one, 005a52e0(party,
    // n): party_maxplayers (012a69fc) = n (Dvar_SetIntFromSource, internal) with n = _ftol2(tonumber(arg 1)), 0 without
    // an argument. Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00970a20)]
    public static int LUI_CoD_LuaCall_PartySetMaxPlayerCount(uint L)
    {
        if (Party_GetRunningInParty_desc() == 0)
            return 0;
        int n = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        var dvars = Dvars.Current;
        dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar("party_maxplayers"u8), n, DvarSetSource.Internal);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00971000: Engine.SetDvar: name = tolstring(arg 1) or NULL, value = tolstring(arg 2) or NULL; 004db160 ->
    // 00546a10(name, value, 0, 0): an existing (malleable) dvar set from the string, else a new string dvar (flags
    // 0x4000). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00971000)]
    public static int LUI_CoD_LuaCall_SetDvar(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        LuiCStr value = lui_t0_tostring(L, 2);
        Dvars.Current.Dvar_SetFromStringByNameFromSource(name.IsNull ? default : name.Bytes,
                                                         value.IsNull ? default : value.Bytes, DvarSetSource.Internal);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00972310: Engine.SetGametype: Com_GametypeSettings_SetGametype(tolstring(arg 1) or NULL, 1, 0) (00488f40).
    // Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00972310)]
    public static int LUI_CoD_LuaCall_SetGametype(uint L)
    {
        LuiCStr gametype = lui_t0_tostring(L, 1);
        if (gametype.IsNull)
            return 0;
        LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetGametype(gametype.Bytes, true, false);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 009700a0: Engine.PartyShowTeams: false only when the game lobby runs with us in it (0048fad0), the session is
    // online (0040ca80) and lobbyFlags (012b0620) bit 0x10 is clear; else true.
    // ===========================================================================================================
    [LuiCodFunction(0x009700a0)]
    public static int LUI_CoD_LuaCall_PartyShowTeams(uint L)
    {
        bool hide = Party_IsRunningInParty(g_lobbyData) && Live_IsOnlineModeEnabled() &&
                    (PM.U8(g_lobbyData + 0x9620) & 0x10) == 0;
        lui_t0_pushboolean(L, hide ? 0 : 1);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009707e0: Engine.PartyShowTruePlayerInfo(clientNum): -1 -> true; no running party (00548cf0) -> true; else
    // 00684540 (the PC body `mov al, 1`): true.
    // t6mp 00970880: Engine.PartyShowTruePlayerInfoByXuid(xuidString): _atoi64, the running party's member
    // (00673f60), 00684540 for a member: every path pushes true.
    // ===========================================================================================================
    [LuiCodFunction(0x009707e0)]
    public static int LUI_CoD_LuaCall_PartyShowTruePlayerInfo(uint L)
    {
        if (lui_t0_arg(L, 1) != 0 && lui_t0_tointeger(L, 1) == -1)
        {
            lui_t0_pushboolean(L, 1);
            return 1;
        }
        _ = Party_GetRunningInParty_desc();
        lui_t0_pushboolean(L, 1);
        return 1;
    }

    [LuiCodFunction(0x00970880)]
    public static int LUI_CoD_LuaCall_PartyShowTruePlayerInfoByXuid(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 1);
        ulong xuid = text.IsNull ? 0 : (ulong)CRuntime_atoi64(text.Bytes);
        uint party = Party_GetRunningInParty_desc();
        if (party != 0)
            _ = Party_FindMemberByXUID(party, xuid);
        lui_t0_pushboolean(L, 1);
        return 1;
    }

    // _atoi64 (00a73015): optional whitespace, sign, decimal digits.
    static long CRuntime_atoi64(ReadOnlySpan<byte> s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || (s[i] >= 9 && s[i] <= 13)))
            ++i;
        bool negative = false;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
            negative = s[i++] == '-';
        long value = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
            value = unchecked(value * 10 + (s[i++] - '0'));
        return negative ? -value : value;
    }

    // ===========================================================================================================
    // t6mp 0096f6c0: Engine.GetLeague([leagueID]) -> 00563040: leagueID 0 (or none) outside league play (game mode 6)
    // pushes nil; otherwise the Demonware-fetched league table (024fb558): a loud trap.
    // ===========================================================================================================
    [LuiCodFunction(0x0096f6c0)]
    public static int LUI_CoD_LuaCall_GetLeague(uint L)
    {
        int leagueID = L_argbytes(L) > 7 ? lui_t0_tointeger(L, 1) : 0;
        if (leagueID == 0 && (LuiCodEngine.Current.gameModeState & 0x40) == 0)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        // 00563040: the league table of the Demonware league service. NOT RETAIL: no leagues are fetched (connectivity bit 0x800 is a stand-in), so there is none: nil.
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009702c0 / 00970350: Engine.PartyHostSetUIState(state) / PartyHostClearUIState(): for the game lobby, then
    // the party, when it runs with us in it and we host it: 00433bd0 (hostData.uiState (+0x9544) = state,
    // PartyHost_GamestateChanged "SetUIState"). Return 0.
    // ===========================================================================================================
    static void PartyHostSetUIState_desc(int state)
    {
        foreach (uint party in new[] { g_lobbyData, g_partyData })
        {
            if (Party_IsRunningInParty(party) && Party_AreWeHost(party))
            {
                PM.W32(party + 0x9544, state);
                PartyHost_GamestateChanged(party);
            }
        }
    }

    [LuiCodFunction(0x009702c0)]
    public static int LUI_CoD_LuaCall_PartyHostSetUIState(uint L)
    {
        int state = lui_t0_tointeger(L, 1);
        LuiCodParty.OnlineTrace("Engine.PartyHostSetUIState", state.ToString(System.Globalization.CultureInfo.InvariantCulture));
        PartyHostSetUIState_desc(state);
        return 0;
    }

    [LuiCodFunction(0x00970350)]
    public static int LUI_CoD_LuaCall_PartyHostClearUIState(uint L)
    {
        PartyHostSetUIState_desc(0);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00970450: Engine.PartyGetHostUIState: the game lobby when it runs with us in it, else the party; 006e8d50
    // (the host member's hostData uiState) as a number; neither: 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00970450)]
    public static int LUI_CoD_LuaCall_PartyGetHostUIState(uint L)
    {
        uint party = Party_IsRunningInParty(g_lobbyData) ? g_lobbyData : Party_IsRunningInParty(g_partyData) ? g_partyData : 0;
        if (party == 0)
        {
            lui_t0_pushnumber(L, 0.0f);
            return 1;
        }
        lui_t0_pushnumber(L, Party_GetHostUIState_desc(party));
        return 1;
    }

    // t6mp 006e8d50 / paired t6zm 005bdfb0: hostData.uiState (+0x9544).
    // The recovered local seam reads this same field written by PartyHostSetUIState_desc;
    // the paired client match is recorded in codebase_t6zm.tsv (callee, score 1.0).
    static int Party_GetHostUIState_desc(uint party) => PM.I32(party + 0x9544);

    // ===========================================================================================================
    // t6mp 00979130: Engine.CanViewContent: 00684540(0, 0), the PC body `mov al, 1`: true.
    // t6mp 00976a90: Engine.HasMPPrivileges(controller): the controller converted, then 00684540: true.
    // ===========================================================================================================
    [LuiCodFunction(0x00979130)]
    public static int LUI_CoD_LuaCall_CanViewContent(uint L)
    {
        lui_t0_pushboolean(L, 1);
        return 1;
    }

    [LuiCodFunction(0x00976a90)]
    public static int LUI_CoD_LuaCall_HasMPPrivileges(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        lui_t0_pushboolean(L, 1);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00980280: Engine.GetTeamName(team): 0044dc00(team) = the team-name table 00d44ad0 ("TEAM_FREE",
    // "TEAM_ALLIES", ...; no bounds check); non-NULL -> pushed as a string (1), else nothing (0).
    // ===========================================================================================================
    static readonly string[] s_teamNames =
    [
        "TEAM_FREE", "TEAM_ALLIES", "TEAM_AXIS", "TEAM_THREE", "TEAM_FOUR", "TEAM_FIVE", "TEAM_SIX", "TEAM_SEVEN",
        "TEAM_EIGHT", "TEAM_SPECTATOR",
    ];

    [LuiCodFunction(0x00980280)]
    public static int LUI_CoD_LuaCall_GetTeamName(uint L)
    {
        int team = lui_t0_tointeger(L, 1);
        if ((uint)team >= s_teamNames.Length)
            throw new HksTrapException(0x0044dc00, $"GetTeamName({team}): outside the team-name table");
        hks_pushlstring(L, System.Text.Encoding.Latin1.GetBytes(s_teamNames[team]));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00970920: Engine.PartyGetPlayerCount: the running party we are in (00548cf0); none: 0 unless the game lobby
    // is in party (012b058c), then the game lobby; Party_CountMembersEvenIfInactive as a number.
    // t6mp 00970b60: Engine.PartyGetTeamMemberCount(team): 0 without a running party; else 006e6fa0(party, team).
    // ===========================================================================================================
    [LuiCodFunction(0x00970920)]
    public static int LUI_CoD_LuaCall_PartyGetPlayerCount(uint L)
    {
        uint party = Party_GetRunningInParty_desc();
        if (party == 0)
        {
            if (PM.I32(g_lobbyData + 0x958c) == 0)
            {
                lui_t0_pushnumber(L, 0.0f);
                return 1;
            }
            party = g_lobbyData;
        }
        lui_t0_pushnumber(L, Party_CountMembersEvenIfInactive(party));
        return 1;
    }

    [LuiCodFunction(0x00970b60)]
    public static int LUI_CoD_LuaCall_PartyGetTeamMemberCount(uint L)
    {
        uint party = Party_GetRunningInParty_desc();
        float count = party == 0 ? 0.0f : Party_CountTeamMembersPublic_desc(party, lui_t0_tointeger(L, 1));
        lui_t0_pushnumber(L, count);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00972830: Engine.GetMaxUserPlayerCount([controller]): the primary controller unless arg 1 is a number;
    // 00615aa0(controller): the profile value 0x4d ("party_maxplayers"); game mode 5 -> party_maxplayers; session mode
    // 4: unless online, party_maxplayers; then at most 8. A number.
    // ===========================================================================================================
    [LuiCodFunction(0x00972830)]
    public static int LUI_CoD_LuaCall_GetMaxUserPlayerCount(uint L)
    {
        int controller = LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (L_base(L) < L_top(L) && lui_cod_isnumber_obj(L, L_base(L)))
            controller = lui_t0_tointeger(L, 1);
        var e = LuiCodEngine.Current;
        int n = e.GamerProfile.GamerProfile_GetInt(0x4d, controller);
        var maxPlayers = Dvars.Current.Dvar_FindVar("party_maxplayers"u8);
        if ((e.gameModeState & 0x20) != 0)
        {
            n = Dvars.Dvar_GetInt(maxPlayers);
        }
        else if ((e.sessionModeState & 0x10) != 0)
        {
            if (!Live_IsOnlineModeEnabled())
                n = Dvars.Dvar_GetInt(maxPlayers);
            if (n > 8)
                n = 8;
        }
        lui_t0_pushnumber(L, n);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097c3c0: Engine.ProbationCheckForProbation(gameMode[, controller]) / t6mp 0097c2e0:
    // Engine.ProbationCheckInProbation(gameMode[, controller]): false unless a LiveStats probation test passes, and
    // both need all Demonware stats (LiveStorage_DoWeHaveAllStats): false offline. With one argument controller 0 is
    // tested only while its local client is used; CheckForProbation only for game mode 0 or 6.
    // ===========================================================================================================
    static void Probation_Test_desc(int controller, uint address)
    {
        // With fetched stats retail reads the probation dvars / stat counters (the Demonware stats). NOT RETAIL: the local-profile
        // stats stand-in (LiveOnline.cs) carries no probation, so the test finds none.
        _ = controller;
        _ = address;
    }

    [LuiCodFunction(0x0097c3c0)]
    public static int LUI_CoD_LuaCall_ProbationCheckForProbation(uint L)
    {
        int gameMode = lui_t0_tointeger(L, 1);
        if (gameMode == 0 || gameMode == 6)
        {
            if (L_argbytes(L) == 8)
            {
                if (Com_LocalClient_IsBeingUsed(Com_ControllerIndex_GetLocalClientNum(0)))
                    Probation_Test_desc(0, 0x00699ce0);
            }
            else
            {
                Probation_Test_desc(lui_t0_tointeger(L, 2), 0x00699ce0);
            }
        }
        LuiCodParty.OnlineTrace("Engine.ProbationCheckForProbation", "false");
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    [LuiCodFunction(0x0097c2e0)]
    public static int LUI_CoD_LuaCall_ProbationCheckInProbation(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        if (L_argbytes(L) == 8)
        {
            if (Com_LocalClient_IsBeingUsed(Com_ControllerIndex_GetLocalClientNum(0)))
                Probation_Test_desc(0, 0x006610d0);
        }
        else
        {
            Probation_Test_desc(lui_t0_tointeger(L, 2), 0x006610d0);
        }
        LuiCodParty.OnlineTrace("Engine.ProbationCheckInProbation", "false");
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097c560 (t6zm 009790d0, same code): Engine.ProbationCheckIfPenalizedForQuit(controller): exactly one
    // numeric argument (hks 00434d30), truncated (__ftol2_sse) and 0 <= controller < 1, and game mode 0 or 6
    // (005b44c0); then the quit-penalty test (t6mp 005debc0 / t6zm 006bda70) -> true, any other path false. That test
    // first needs t6zm 0091c1c0: not game mode 5, an online session (public or private: session bit 2) and all
    // Demonware stats (LiveStorage_DoWeHaveAllStats) -- false offline; past that its probation dvars decide, which the
    // port has no owner for (trap).
    // ===========================================================================================================
    [LuiCodFunction(0x0097c560)]
    public static int LUI_CoD_LuaCall_ProbationCheckIfPenalizedForQuit(uint L)
    {
        if (L_argbytes(L) == 8 && L_base(L) < L_top(L) && lui_cod_isnumber_obj(L, L_base(L)))
        {
            int controller = hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L)));
            var e = LuiCodEngine.Current;
            int gameMode = (e.gameModeState & 1) != 0 ? 0 : (e.gameModeState & (1 << 6)) != 0 ? 6 : -1;
            if (controller >= 0 && controller < 1 && gameMode >= 0
                && (e.gameModeState & (1 << 5)) == 0 && LUI_CoD_MPSeam_SessionModeIsMode(2) && e.liveStorageHaveAllStats)
            {
                // 005debc0: the quit-penalty probation test. NOT RETAIL: the local stats carry no probation (as LiveStats_Probation_desc): not penalized.
                _ = gameMode;
            }
        }
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009769d0: Engine.WebM_camera_IsAvailable: the webcam capture object (02b47384) exists with devices (+0x24 >
    // 0); t6mp 00976a00: Engine.WebM_camera_IsEnabled: the webcam frame buffer (02b47388). The webcam (created by the
    // WebM client init, 004d09a0) is not part of the port: both .bss 0, false.
    // ===========================================================================================================
    [LuiCodFunction(0x009769d0)]
    public static int LUI_CoD_LuaCall_WebM_camera_IsAvailable(uint L)
    {
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    [LuiCodFunction(0x00976a00)]
    public static int LUI_CoD_LuaCall_WebM_camera_IsEnabled(uint L)
    {
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00970180: Engine.PartyHostToggleStart: the game lobby running with us in it and hosted: hostData.readyToStart
    // (012b055d) inverted. Returns 0.
    // t6mp 009701c0: Engine.PartyHostIsReadyToStart: the same test and readyToStart set -> true, else false.
    // t6mp 009704d0: Engine.PartyIsReadyToStart: the game lobby running in party and lobbyFlags state 0x10 -> true.
    // ===========================================================================================================
    [LuiCodFunction(0x00970180)]
    public static int LUI_CoD_LuaCall_PartyHostToggleStart(uint L)
    {
        if (Party_IsRunningInParty(g_lobbyData) && Party_AreWeHost(g_lobbyData))
            PM.W8(g_lobbyData + 0x955d, PM.U8(g_lobbyData + 0x955d) == 0 ? (byte)1 : (byte)0);
        return 0;
    }

    [LuiCodFunction(0x009701c0)]
    public static int LUI_CoD_LuaCall_PartyHostIsReadyToStart(uint L)
    {
        bool ready = Party_IsRunningInParty(g_lobbyData) && Party_AreWeHost(g_lobbyData) && PM.U8(g_lobbyData + 0x955d) != 0;
        lui_t0_pushboolean(L, ready ? 1 : 0);
        return 1;
    }

    [LuiCodFunction(0x009704d0)]
    public static int LUI_CoD_LuaCall_PartyIsReadyToStart(uint L)
    {
        bool ready = Party_IsRunningInParty(g_lobbyData) && (PM.U8(g_lobbyData + 0x9620) & 0xfc) == 0x10;
        lui_t0_pushboolean(L, ready ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00970230: Engine.PartyHostCancelStartMatch: the game lobby running in party and hosted: r = 004d2710
    // (lobbyFlags state 4 already -> false; else state 4 (009a16b0 anti-tamper), readyToStart = 0, gameStartTime = 0,
    // PartyHost_GamestateChanged "CancelStartMatch", PartyUI_UpdateStatus on the primary controller, true); with
    // tu8_cancelMatchStartReturnValue the boolean r is pushed; every other case pushes true.
    // ===========================================================================================================
    [LuiCodFunction(0x00970230)]
    public static int LUI_CoD_LuaCall_PartyHostCancelStartMatch(uint L)
    {
        if (Party_IsRunningInParty(g_lobbyData) && Party_AreWeHost(g_lobbyData))
        {
            bool cancelled = PartyHost_CancelStartMatch_desc(g_lobbyData);
            if (Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_cancelMatchStartReturnValue"u8)))
            {
                lui_t0_pushboolean(L, cancelled ? 1 : 0);
                return 1;
            }
        }
        lui_t0_pushboolean(L, 1);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00970b20: Engine.PartyHostReassignTeams: the game lobby running in party and hosted: 004ca110.
    // ===========================================================================================================
    [LuiCodFunction(0x00970b20)]
    public static int LUI_CoD_LuaCall_PartyHostReassignTeams(uint L)
    {
        if (Party_IsRunningInParty(g_lobbyData) && Party_AreWeHost(g_lobbyData))
            PartyHost_ReassignTeams_desc(g_lobbyData);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00970590: Engine.PartyConnectingToDedicated: the boolean 0042e580 (the game lobby in party, 012b058c, with a
    // dedicated host, currentHost.isDedicated 012b04ac). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00970590)]
    public static int LUI_CoD_LuaCall_PartyConnectingToDedicated(uint L)
    {
        bool dedicated = M.I32(g_lobbyData + 0x958c) != 0 && M.U8(g_lobbyData + 0x94ac) != 0;
        lui_t0_pushboolean(L, dedicated ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00971480: Engine.GetGametypesBase: table = StringTable_GetAsset("mp/gametypesTable.csv") (004976f0); a new
    // table (00702310); for each entry i of the gametypesTable.csv list (0295c480, count 0295c47c): key i + 1 and a new
    // table (00579630) with "gametype" = entry +0, "name" = entry +0xc and "category" = the two-key lookup (004ebd80)
    // of the row whose column 0 is va("%d", 0) and column 1 the gametype, value column 9; stored (004ccfb0).
    // Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00971480)]
    public static int LUI_CoD_LuaCall_GetGametypesBase(uint L)
    {
        var table = LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(LuiCodEngine.Current.ModeProfile.GametypesTable)));
        var e = LuiCodEngine.Current;
        hks_createtable(L, 0, 0);
        for (int i = 0; i < e.uiGametypeTableCount; ++i)
        {
            var entry = e.uiGametypeTable[i];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            ReadOnlySpan<byte> gametype = CStrBytes(entry.gametype);
            LUI_SetTableString("gametype"u8, gametype, L);
            LUI_SetTableString("name"u8, CStrBytes(entry.name), L);
            byte[] category = table.Lookup(0, "0", 1, System.Text.Encoding.Latin1.GetString(gametype), 9);
            LUI_SetTableString("category"u8, category, LUI_luaVM);   // 009714fa: on LUI::luaVM, as retail
            hks_settable_idx(L, -3);
        }
        return 1;
    }

    static ReadOnlySpan<byte> CStrBytes(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s : s.AsSpan(0, n);
    }

    // ===========================================================================================================
    // t6mp 00971db0: Engine.IsMapValid(mapName): a missing, NULL or empty name -> false; else UI_IsMapValid(name)
    // (0062f7e0) as a boolean. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00971db0)]
    public static int LUI_CoD_LuaCall_IsMapValid(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        bool valid = !name.IsNull && name[0] != 0 && UI_IsMapValid_desc(name);
        lui_t0_pushboolean(L, valid ? 1 : 0);
        return 1;
    }

    // t6mp 0062f7e0 (descriptive UI_IsMapValid(name)): the first of sharedUiInfo's mapCount maps (02965590, 0x130 each)
    // whose mapLoadName (+0x20) equals name ignoring case over 0x20 bytes (I_strnicmp 006977b0), skipping a map whose
    // mapPack (+0x6c) is set and is above 10, or whose knownContentPackData pack fails 0052b790 or 00509ba0
    // (Content_IsPackAvailable_desc).
    // t6mp 006977b0: I_strnicmp(s0, s1, n): up to n characters, 'A'..'Z' folded to lower case; the first difference
    // gives -1 / 1, a common terminator or n characters 0 (both strings non-NULL here).
    static int I_strnicmp(ReadOnlySpan<byte> s0, ReadOnlySpan<byte> s1, int n)
    {
        for (int i = 0; i < n; ++i)
        {
            int c0 = i < s0.Length ? s0[i] : 0;
            int c1 = i < s1.Length ? s1[i] : 0;
            if (c0 != c1)
            {
                if ((uint)(c0 - 'A') <= 0x19)
                    c0 += 0x20;
                if ((uint)(c1 - 'A') <= 0x19)
                    c1 += 0x20;
                if (c0 != c1)
                    return c0 < c1 ? -1 : 1;
            }
            if (c0 == 0)
                return 0;
        }
        return 0;
    }

    static bool UI_IsMapValid_desc(LuiCStr name)
    {
        var e = LuiCodEngine.Current;
        for (int i = 0; i < e.uiMapCount; ++i)
        {
            var map = e.uiMapList[i];
            int pack = map.mapPack;
            if (pack != 0)
            {
                if (pack > 10)
                    continue;
                if (!Content_IsPackAvailable_desc(s_knownContentPackData[pack].Pack))
                    continue;
            }
            if (I_strnicmp(map.mapLoadName, name.Bytes, 0x20) == 0)
                return true;
        }
        return false;
    }

    // t6mp 006545a0: Content_IsIndexedPackAvailable(index): above 10 -> false; else knownContentPackData[index]'s pack
    // (00d52e54, 0x90 each) through Content_IsPackAvailable_desc.
    static bool Content_IsIndexedPackAvailable_desc(int index) =>
        index <= 10 && Content_IsPackAvailable_desc(s_knownContentPackData[index].Pack);

    // The two tests 006545a0 / 0062f7e0 make on a pack: Content_IsPackInstalled (0052b790) and
    // Content_DoWeHaveContentPack (00509ba0), both of the content-pack registry (ContentPacks.cs).
    static bool Content_IsPackAvailable_desc(int pack) =>
        LuiCodContent.Content_IsPackInstalled(pack) && LuiCodContent.Content_DoWeHaveContentPack(pack);

    // ===========================================================================================================
    // t6mp 00971760: Engine.GetMaps: a new table (00702310); for every map i of sharedUiInfo's list (02965590, mapCount
    // 02965588) whose mapPack (+0x6c) is 0 or available (006545a0): name = Com_sprintf(0x20, "%s_CAPS", mapName +0);
    // key i + 1 (00579630) and a table {loadName = mapLoadName (+0x20), name, mapPackTypeIndex = mapPack (on LUI::luaVM)}
    // (004ccfb0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00971760)]
    public static int LUI_CoD_LuaCall_GetMaps(uint L)
    {
        var e = LuiCodEngine.Current;
        hks_createtable(L, 0, 0);
        for (int i = 0; i < e.uiMapCount; ++i)
        {
            var map = e.uiMapList[i];
            if (map.mapPack != 0 && !Content_IsIndexedPackAvailable_desc(map.mapPack))
                continue;
            byte[] name = new byte[0x20];
            Com_sprintf(name, 0x20, "%s_CAPS"u8, HksPrintfArg.Str(CStrBytes(map.mapName)));
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            LUI_SetTableString("loadName"u8, CStrBytes(map.mapLoadName), L);
            LUI_SetTableString("name"u8, CStrBytes(name), L);
            LUI_SetTableInt("mapPackTypeIndex"u8, map.mapPack, LUI_luaVM);
            hks_settable_idx(L, -3);
        }
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097c8c0: Engine.GetGametypeSetting(name[, useDefault]): name = tolstring(1) (NULL when absent);
    // useDefault = with two or more arguments the truthiness of argument 2 (neither nil nor false), else false. The
    // member type (0061dae0): -1 -> no result (0). FLOAT (5) / FIXEDPOINT (6): Com_GametypeSettings_GetFloat
    // (0064c810); others: (float)Com_GametypeSettings_GetUInt (00444340, cvtsi2ss of the signed value). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097c8c0)]
    public static int LUI_CoD_LuaCall_GetGametypeSetting(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        bool useDefault = (int)L_argbytes(L) >= 0x10 && lui_t1_truthy(L_base(L) + 8, L_top(L));
        if (name.IsNull)
            throw new HksTrapException(0x0061daff, "Engine.GetGametypeSetting without a setting name (DDL_MoveTo reads NULL)");
        var settings = LuiCodEngine.Current.GametypeSettings;
        int type = settings.Com_GametypeSettings_GetMemberType(name.Bytes);
        if (type == -1)
            return 0;
        if (type == 5 || type == 6)
            lui_t0_pushnumber(L, settings.Com_GametypeSettings_GetFloat(name.Bytes, useDefault));
        else
            lui_t0_pushnumber(L, (int)settings.Com_GametypeSettings_GetUInt(name.Bytes, useDefault));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097f440: Engine.GetGameLobbyStatus: text = Party_GetLobbyStatus(&g_lobbyData, &value) (004f2d10); pushes
    // the text (NULL: nil) and value as a number. Returns 2.
    // ===========================================================================================================
    [LuiCodFunction(0x0097f440)]
    public static int LUI_CoD_LuaCall_GetGameLobbyStatus(uint L)
    {
        LuiCStr text = Party_GetLobbyStatus_desc(g_lobbyData, out int value);
        if (text.IsNull)
            lui_t0_pushnil(L);
        else
            hks_pushlstring(L, text.Bytes);
        lui_t0_pushnumber(L, value);
        return 2;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004f2d10 (descriptive Party_GetLobbyStatus(party, &value)): value = -1. Not running (+0x9590): "". Running and
    // not in party: the prober's search / bandwidth test / join texts (005c9610, 005b8420, 004d7500: matchmaking, a
    // loud trap). In party: a migrating client (00548d90: partyId 0 and the migrate client state 012bd9c0 3 or 4) ->
    // "MENU_MIGRATINGHOSTS" (a loud trap: host migration). Unless the game lobby is in party with a dedicated host
    // (012b058c / 012b04ac), lobbyFlags bit 0 -> "MENU_HOST_CHANGING_SETTINGS". Then by (lobbyFlags & 0xfc) - 4 (table
    // 004f3108): 0 -> in a public online session the players / ready texts (a loud trap), else ""; 4 ->
    // "MENU_MAKING_TEAMS"; 0xc -> within the start timer (0052fa80: gameStartTime (+0x9604) - now <= 1000 *
    // party_gameStartTimerLength (public online) / party_gameStartTimerLengthPrivate) "MENU_GAME_STARTING_IN" with
    // partyTimer (+0x9610) as &&1 (UI_ReplaceConversionInts 005df300), else game mode 3 "MENU_WAGER_MATCH_WILL_BEGIN",
    // 6 "MENU_LEAGUE_MATCH_WILL_BEGIN", other "MENU_MATCH_WILL_BEGIN"; 0x1c -> value = partyTimer and
    // "MENU_REMATCHMAKING" (004e67e0) / "MENU_VOTINGTIMEREMAINING"; 0x3c -> "MENU_WAGER_MATCH_CHECKING_FUNDS"; anything else: "MENU_WAITING_FOR_HOST" unless we host
    // (0050ef60), then "Unknown lobby state". Texts go through UI_SafeTranslateString (005e8830).
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004e67e0: restartMatchmakingTimer (+0x9614) > 0 and (lobbyFlags & 0xfc) == 0x20.
    static bool Party_IsRematchmaking_desc(uint party) =>
        M.I32(party + 0x9614) > 0 && (M.U8(party + 0x9620) & 0xfc) == 0x20;

    // The status text with one conversion argument (UI_ReplaceConversionInts / Strings 005df300).
    static LuiCStr Party_StatusText_desc(ReadOnlySpan<byte> key, string arg)
    {
        var args = new LUI_CoD_ConversionArguments { argCount = 1 };
        args.args[0] = LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(arg));
        byte[] output = new byte[0x400];
        LUI_CoD_T0Seam_UI_ReplaceConversions(UI_SafeTranslateString(LuiCStr.Copy(key)), args, output, 0x400);
        return va("%s"u8, HksPrintfArg.Str(LuiCStr.At(output).Bytes));
    }

    // Party_GetStatus 004f26f0 [recomp-unproven], the lobby that is not in party (the game lobby looking for one): the prober's WAITING_FOR_HOSTS / NO_HOSTS states or a findSessions
    // task -> "MENU_SEARCHING_FOR_LOBBY" with the busy dots indicator (UI_GetBusyDotsIndicator: NOT RETAIL, 0..3 dots by the clock); a host list -> "MENU_JOININGLOBBY" with the hosts;
    // none -> "". (The QoS text "MENU_TESTINGBANDWIDTH" needs the qosProbe task, which the port's prober does not run.)
    static LuiCStr Party_GetLobbyStatusNotInParty_desc(uint party)
    {
        if (party != g_lobbyData)
            return LuiCStr.Copy(""u8);
        int state = M.I32(s_partyProber + 0x1db8);
        if (state == 7 || state == 1 || TaskManager2_CountTasksInProgress(task_findSessions) > 0)
            return Party_StatusText_desc("MENU_SEARCHING_FOR_LOBBY"u8, new string('.', (Now() / 500) % 4));
        int hosts = M.I32(s_partyProber + 0x1db0);
        return hosts == 0 ? LuiCStr.Copy(""u8) : Party_StatusText_desc("MENU_JOININGLOBBY"u8, hosts.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // Party_GetStatus_ZombiePublicSoloMatch 004f2520 [recomp-unproven]: not in party -> "ZMUI_CREATING_LOBBY"; state 0x10 -> "MENU_GAME_STARTING_IN" (partyTimer) within the start timer, else
    // "MENU_MATCH_WILL_BEGIN"; state 4 -> with a ready percent and nobody missing: "ZMUI_WAITING_FOR_HOST_TO_START" when one ready is needed, else "MENU_MATCH_WILL_BEGIN"; else "ZMUI_CREATING_LOBBY".
    static LuiCStr Party_GetStatusZombiePublicSolo_desc(uint party)
    {
        var m = M;
        if (m.I32(party + 0x958c) == 0)
            return UI_SafeTranslateString(LuiCStr.Copy("ZMUI_CREATING_LOBBY"u8));
        int state = m.U8(party + 0x9620) & 0xfc;
        if (state != 4)
        {
            if (state != 0x10)
                return UI_SafeTranslateString(LuiCStr.Copy("ZMUI_CREATING_LOBBY"u8));
            int length = DvarInt("party_gameStartTimerLength"u8) * 1000;
            if (m.I32(party + 0x9604) - Now() <= length)
                return Party_StatusText_desc("MENU_GAME_STARTING_IN"u8, m.I32(party + 0x9610).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return UI_SafeTranslateString(LuiCStr.Copy("MENU_MATCH_WILL_BEGIN"u8));
        }
        int members = Party_CountMembersEvenIfInactive(party);
        int need = DvarInt("party_minplayers"u8) - members;
        float percent = Dvars.Dvar_GetFloat(Dv("party_readyPercentRequired"u8));
        if (need < 1 && percent > 0.0f && !DvarBool("party_readyAllowOnlyLocalPlayers"u8) && members == Party_CountLocalMembers_desc(party))
            need = 1;
        if (percent > 0.0f && need < 1)
        {
            if (Party_HowManyReadiesNeeded_desc(party) == 1)
                return UI_SafeTranslateString(LuiCStr.Copy("ZMUI_WAITING_FOR_HOST_TO_START"u8));
            return UI_SafeTranslateString(LuiCStr.Copy("MENU_MATCH_WILL_BEGIN"u8));
        }
        return UI_SafeTranslateString(LuiCStr.Copy("ZMUI_CREATING_LOBBY"u8));
    }

    // Party_GetStatus, lobby state 4 in a public online session [recomp-unproven source_part01 004f26f0]: the members still needed against party_minplayers, the ready percent.
    static LuiCStr Party_GetLobbyStatusWaiting_desc(uint party)
    {
        int members = M.I32(party + 0x9590) == 0 ? 0 : Party_CountMembersEvenIfInactive(party);
        int need = DvarInt("party_minplayers"u8) - members;
        float percent = Dvars.Dvar_GetFloat(Dv("party_readyPercentRequired"u8));
        bool onlyLocal = DvarBool("party_readyAllowOnlyLocalPlayers"u8);
        if (need < 1 && percent > 0.0f && !onlyLocal && members == Party_CountLocalMembers_desc(party))
            need = 1;
        string Num(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (percent <= 0.0f || need > 0)
        {
            if (need == 1)
                return UI_SafeTranslateString(LuiCStr.Copy("MENU_WAITING_FOR_1_MORE_PLAYER"u8));
            if (need < 1)
                return UI_SafeTranslateString(LuiCStr.Copy("MENU_WAITING_FOR_MORE_PLAYERS_TEAMS"u8));
            return Party_StatusText_desc("MENU_WAITING_FOR_MORE_PLAYERS"u8, Num(need));
        }
        int readies = Party_HowManyReadiesNeeded_desc(party);
        if (readies >= 2)
            return Party_StatusText_desc("MENU_WAITING_FOR_PLAYERS_TO_BE_READY"u8, Num(readies));
        if (readies == 1)
            return Party_StatusText_desc("MENU_WAITING_FOR_PLAYER_TO_BE_READY"u8, Num(readies));
        return UI_SafeTranslateString(LuiCStr.Copy("MENU_MATCH_WILL_BEGIN"u8));
    }

    static LuiCStr Party_GetLobbyStatus_desc(uint party, out int value)
    {
        var m = M;
        value = -1;
        if (m.I32(party + 0x9590) == 0)
            return LuiCStr.Copy(""u8);
        // Party_GetStatus 004f26f0's first branch [recomp-unproven]: the Zombies public SOLO match (session mode zombies + online, party_maxplayers 1).
        if (party == g_lobbyData && SessionModeIsMode(4) && SessionModeIsMode(2) && !SessionModeIsMode(3) && DvarInt("party_maxplayers"u8) == 1)
            return Party_GetStatusZombiePublicSolo_desc(party);
        if (m.I32(party + 0x958c) == 0)
            return Party_GetLobbyStatusNotInParty_desc(party);
        if (m.I32(party + 0x95c4) == 0 && (m.I32(0x012bd9c0) == 3 || m.I32(0x012bd9c0) == 4))
            throw new HksTrapException(0x004f2e2c, "Party_GetLobbyStatus: MENU_MIGRATINGHOSTS (host migration)");
        byte lobbyFlags = m.U8(party + 0x9620);
        bool dedicatedLobby = m.I32(g_lobbyData + 0x958c) != 0 && m.U8(g_lobbyData + 0x94ac) != 0;
        if (!dedicatedLobby && (lobbyFlags & 1) != 0)
            return UI_SafeTranslateString(LuiCStr.Copy("MENU_HOST_CHANGING_SETTINGS"u8));
        int state = (lobbyFlags & 0xfc) - 4;
        bool publicOnline = SessionModeIsMode(2) && !SessionModeIsMode(3);
        switch (state)
        {
            case 0:
                if (publicOnline)
                    return Party_GetLobbyStatusWaiting_desc(party);
                return LuiCStr.Copy(""u8);
            case 4:
                return UI_SafeTranslateString(LuiCStr.Copy("MENU_MAKING_TEAMS"u8));
            case 0xc:
            {
                int length = DvarInt(publicOnline ? "party_gameStartTimerLength"u8 : "party_gameStartTimerLengthPrivate"u8) * 1000;
                if (m.I32(party + 0x9604) - Now() <= length)
                {
                    var args = new LUI_CoD_ConversionArguments { argCount = 1 };
                    args.args[0] = LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(
                        m.I32(party + 0x9610).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    byte[] output = new byte[0x400];
                    LUI_CoD_T0Seam_UI_ReplaceConversions(UI_SafeTranslateString(LuiCStr.Copy("MENU_GAME_STARTING_IN"u8)), args, output, 0x400);
                    return va("%s"u8, HksPrintfArg.Str(LuiCStr.At(output).Bytes));
                }
                if (GameModeIsMode(3))
                    return UI_SafeTranslateString(LuiCStr.Copy("MENU_WAGER_MATCH_WILL_BEGIN"u8));
                if (GameModeIsMode(6))
                    return UI_SafeTranslateString(LuiCStr.Copy("MENU_LEAGUE_MATCH_WILL_BEGIN"u8));
                return UI_SafeTranslateString(LuiCStr.Copy("MENU_MATCH_WILL_BEGIN"u8));
            }
            case 0x1c:
                value = m.I32(party + 0x9610);
                if (Party_IsRematchmaking_desc(party))
                    return UI_SafeTranslateString(LuiCStr.Copy("MENU_REMATCHMAKING"u8));
                return UI_SafeTranslateString(LuiCStr.Copy("MENU_VOTINGTIMEREMAINING"u8));
            case 0x3c:
                return UI_SafeTranslateString(LuiCStr.Copy("MENU_WAGER_MATCH_CHECKING_FUNDS"u8));
            default:
                if (!Party_AreWeHost(party))
                    return UI_SafeTranslateString(LuiCStr.Copy("MENU_WAITING_FOR_HOST"u8));
                return LuiCStr.Copy("Unknown lobby state"u8);
        }
    }

    // ===========================================================================================================
    // t6mp 00970cb0: Engine.DoesPartyHaveDLCForMap(mapName): the map's index (Live_GetMapIndex 005e1340 of tolstring(1),
    // NULL when absent); none: true. Otherwise the map's pack (00702230) against the full party's packs (0051d950) of
    // the game lobby when it runs in party (0048fad0) and the session is not a public online one (0040ca80: session
    // mode bit 2 set and bit 3 clear), else of g_partyData: pushed as (pack & packs) != 0. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00970cb0)]
    public static int LUI_CoD_LuaCall_DoesPartyHaveDLCForMap(uint L)
    {
        LuiCStr map = lui_t0_tostring(L, 1);
        if (map.IsNull)
            throw new HksTrapException(0x005e1357, "Engine.DoesPartyHaveDLCForMap without a map name (Live_GetMapIndex compares NULL)");
        int index = LuiCodHost.Live_GetMapIndex_desc(map.Bytes);
        if (index < 0)
        {
            lui_t0_pushboolean(L, 1);
            return 1;
        }
        int pack = LuiCodHost.MapRichPresenceMapPack_desc(index);
        bool publicOnline = SessionModeIsMode(2) && !SessionModeIsMode(3);
        uint party = Party_IsRunningInParty(g_lobbyData) && !publicOnline ? g_lobbyData : g_partyData;
        lui_t0_pushboolean(L, (pack & Party_FullPartyMapPackFlags_desc(party)) != 0 ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097f4b0 (binding body 00948cb0): Engine.WhoIsMissingMapPacks(): "me" when the primary controller's party member lacks a map pack the party
    // needs, else "partymember" when any member does, else no result. Evidence: the recomp's reconstruction against the installed t6mp,
    // I:\github\BlackOps2\Game\Client\src\PC\lui_cod_pc\lui_cod_mappacks_client.cpp (WhoIsMissingMapPacks; needed packs 0055eb00; a member's missing
    // packs 0055eb90; the known packs 006c88e0..006c8920). The party is g_lobbyData when it runs in a party and the session is not an online game
    // (the same rule as DoesPartyHaveDLCForMap above), else g_partyData. The member of the primary controller is found by its user's XUID
    // (retail Party_FindMemberByController 004ef130 goes through clientGameStates; the port keys its local members by XUID, Party.Core.cs).
    // ===========================================================================================================
    const int KnownContentPackCount = 11, SeasonPassPack = 0x8000;

    static int PartyNeededMapPacks(uint party)
    {
        int needed = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3)
                needed |= M.I32(member + 0xd8);
        }
        return needed | 2;
    }

    static int PartyMemberMissingMapPacks(uint party, int member, int needed)
    {
        if ((uint)member >= 0x12u || M.U8(Member(party, member)) < 3)
            return 0;
        int available = M.I32(Member(party, member) + 0xd8);
        if ((needed & available) == needed)
            return 0;
        bool ignoreSeasonPass = Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu6_ignoreSeasonPass"u8));
        int missing = 0;
        for (int i = 0; i < KnownContentPackCount && i < s_knownContentPackData.Length; ++i)
        {
            var (pack, mask) = s_knownContentPackData[i];
            if (ignoreSeasonPass && pack == SeasonPassPack)
                continue;
            if ((mask & 4) == 0 && (mask & 2) != 0 && (pack & needed) != 0 && (pack & available) == 0)
                missing |= pack;
        }
        return missing;
    }

    [LuiCodFunction(0x0097f4b0)]
    public static int LUI_CoD_LuaCall_WhoIsMissingMapPacks(uint L)
    {
        bool onlineGame = SessionModeIsMode(2) && !SessionModeIsMode(3);
        uint party = Party_IsRunningInParty(g_lobbyData) && !onlineGame ? g_lobbyData : g_partyData;
        int needed = PartyNeededMapPacks(party);
        int me = Party_FindMemberByXUID(party, (ulong)Live_UserGetXuid_desc(LuiCodSeam.Com_ControllerIndexes_GetPrimary()));
        if (me != -1 && PartyMemberMissingMapPacks(party, me, needed) != 0)
        {
            lui_t0_pushstring(L, LuiCStr.Copy("me"u8));
            return 1;
        }
        for (int i = 0; i < 0x12; ++i)
        {
            if (PartyMemberMissingMapPacks(party, i, needed) != 0)
            {
                lui_t0_pushstring(L, LuiCStr.Copy("partymember"u8));
                return 1;
            }
        }
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00970be0 (body 0093a230): Engine.PartyGetMissingMapPacks(xuid): { [1] = pakName, ... } of the content packs that party member lacks.
    // Evidence: the recomp's reconstruction against the installed Steam t6mp, I:\github\BlackOps2 commit 0c1a981
    // (Game/Client/src/PC/lui_cod_pc/lui_cod_mappacks_client.cpp, LUI_CoD_LuaCall_PartyGetMissingMapPacks): createtable first (always a table);
    // xuid = _atoi64 of argument 1 when present; the party as WhoIsMissingMapPacks; Party_FindMemberByXUID (not found: the empty table);
    // missing = 0055eb90(party, member, 0055eb00(party)); for the 11 knownContentPackData records (00d52dd0, 0x90 each) whose pack (+0x84)
    // is in missing: table[++n] = the pak name (+0x80; the same records BgUnlockables reads as 00d52e50).
    // ===========================================================================================================
    static readonly byte[]?[] s_knownContentPakNames =
    [
        null, "dlc0"u8.ToArray(), "dlczm0"u8.ToArray(), "dlc1"u8.ToArray(), "dlc2"u8.ToArray(), "dlc3"u8.ToArray(),
        "dlc4"u8.ToArray(), "dlc5"u8.ToArray(), "dlc0dd"u8.ToArray(), "seasonpass"u8.ToArray(), "textures"u8.ToArray(),
    ];

    [LuiCodFunction(0x00970be0)]
    public static int LUI_CoD_LuaCall_PartyGetMissingMapPacks(uint L)
    {
        hks_createtable(L, 0, 0);
        uint table = L_top(L) - 8;
        ulong xuid = 0;
        if (L_argbytes(L) > 8)   // the argument plus the new table
        {
            LuiCStr text = lui_t0_tostring(L, 1);
            if (!text.IsNull)
                xuid = unchecked((ulong)Atoi64(text.Bytes));
        }
        bool onlineGame = SessionModeIsMode(2) && !SessionModeIsMode(3);
        uint party = Party_IsRunningInParty(g_lobbyData) && !onlineGame ? g_lobbyData : g_partyData;
        int member = Party_FindMemberByXUID(party, xuid);
        if (member == -1)
            return 1;
        int missing = PartyMemberMissingMapPacks(party, member, PartyNeededMapPacks(party));
        int count = 0;
        for (int i = 0; i < KnownContentPackCount && i < s_knownContentPackData.Length; ++i)
        {
            if ((s_knownContentPackData[i].Pack & missing) == 0)
                continue;
            uint top = L_top(L);
            setobj(top, HksObject.Number(++count));
            L_settop(L, top + 8);
            if (s_knownContentPakNames[i] is { } name)
                hks_pushlstring(L, name);
            else
            {
                setobj(L_top(L), HksObject.Nil);
                L_settop(L, L_top(L) + 8);
            }
            hks_settable(L, getobj(table), getobj(top), getobj(top + 8));
            L_settop(L, top);
        }
        return 1;
    }

    // _atoi64: optional whitespace and sign, then decimal digits (stops at the first other byte).
    static long Atoi64(ReadOnlySpan<byte> text)
    {
        int i = 0;
        while (i < text.Length && (text[i] == (byte)' ' || text[i] == (byte)'\t')) ++i;
        bool negative = i < text.Length && text[i] == (byte)'-';
        if (i < text.Length && (text[i] == (byte)'-' || text[i] == (byte)'+')) ++i;
        long value = 0;
        for (; i < text.Length && text[i] >= (byte)'0' && text[i] <= (byte)'9'; ++i)
            value = unchecked(value * 10 + (text[i] - (byte)'0'));
        return negative ? -value : value;
    }

    // ===========================================================================================================
    // t6mp 009802e0: Engine.GetFactionForTeam(team[, mapName]): team = the truncated tonumber of argument 1 (0 when
    // absent); the map is ui_mapname (Dvar_GetString of 0294e0bc), or with exactly two arguments tolstring(argument 2)
    // (NULL when absent). The faction (Com_FactionLookup 00438670) is pushed as a string (1 result); NULL pushes nothing
    // (0 results).
    // ===========================================================================================================
    [LuiCodFunction(0x009802e0)]
    public static int LUI_CoD_LuaCall_GetFactionForTeam(uint L)
    {
        int team = lui_t0_tointeger(L, 1);
        LuiCStr map = LUI_CoD_MPSeam_DvarGetString(LUI_CoD_Seam_DvarFindVar(LuiCStr.Copy("ui_mapname"u8)));
        if (L_argbytes(L) == 0x10)
            map = lui_t0_tostring(L, 2);
        LuiCStr faction = Com_FactionLookup_desc(team, map);
        if (faction.IsNull)
            return 0;
        hks_pushlstring(L, faction.Bytes);
        return 1;
    }

    // t6mp 00438670: Com_FactionLookup(team, mapName). Up to two teams (Com_GametypeSettings_GetSettingUInt(4) <= 2):
    // teams 1 and 2 read mp/mapsTable.csv (006b0bf0, StringTable_GetAsset 004976f0): the map's row by column 0
    // (0048ae20), else the "default" row, and the cell in column `team` (0069dbd0). Other teams, or more teams: the
    // team's name (TEAM_FREE .. TEAM_SPECTATOR, 00d44ad0[team]) looked up in mp/factiontable.csv column 1, value column
    // 0 (0052ed80).
    static LuiCStr Com_FactionLookup_desc(int team, LuiCStr map)
    {
        if (LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4) > 2 || (team != 1 && team != 2))
        {
            ReadOnlySpan<byte> name = team switch
            {
                0 => "TEAM_FREE"u8, 1 => "TEAM_ALLIES"u8, 2 => "TEAM_AXIS"u8, 3 => "TEAM_THREE"u8, 4 => "TEAM_FOUR"u8,
                5 => "TEAM_FIVE"u8, 6 => "TEAM_SIX"u8, 7 => "TEAM_SEVEN"u8, 8 => "TEAM_EIGHT"u8, 9 => "TEAM_SPECTATOR"u8,
                _ => throw new HksTrapException(0x004386ff, $"Com_FactionLookup: team {team} indexes past the team-name table"),
            };
            var factions = LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/factiontable.csv"u8));
            return LuiCStr.Copy(factions.GetColumnValueForRow(
                LUI_CoD_T0Seam_StringTableLookupRowNumForValue(factions, 1, LuiCStr.Copy(name)), 0));
        }
        var maps = LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(LuiCodEngine.Current.ModeProfile.MapsTable)));
        if (map.IsNull)
            throw new HksTrapException(0x004386ab, "Com_FactionLookup with a NULL map name (StringTable_LookupRowNumForValue reads it)");
        int row = LUI_CoD_T0Seam_StringTableLookupRowNumForValue(maps, 0, map);
        if (row == -1)
            row = LUI_CoD_T0Seam_StringTableLookupRowNumForValue(maps, 0, LuiCStr.Copy("default"u8));
        return LuiCStr.Copy(maps.GetColumnValueForRow(row, team));
    }

    // ===========================================================================================================
    // t6mp 00976ba0: Engine.GetFactionColor(factionName): 005d2740: mp/factiontable.csv's row by column 0; columns 2 /
    // 3 / 4 (atoi) * 1/255 as r, g, b (a = 1); pushed as three numbers (3); no row or no string: nothing (0).
    // ===========================================================================================================
    [LuiCodFunction(0x00976ba0)]
    public static int LUI_CoD_LuaCall_GetFactionColor(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        if (name.IsNull)
            return 0;
        var table = LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/factiontable.csv"u8));
        int row = table.LookupRowNumForValue(0, System.Text.Encoding.Latin1.GetString(name.Bytes));
        if (row < 0)
            return 0;
        float r = atoi(LuiCStr.Copy(table.GetColumnValueForRow(row, 2))) * 0.003921569f;
        float g = atoi(LuiCStr.Copy(table.GetColumnValueForRow(row, 3))) * 0.003921569f;
        float b = atoi(LuiCStr.Copy(table.GetColumnValueForRow(row, 4))) * 0.003921569f;
        lui_t0_pushnumber(L, r);
        lui_t0_pushnumber(L, g);
        lui_t0_pushnumber(L, b);
        return 3;
    }

    // ===========================================================================================================
    // t6mp 00977820 / 009777e0: Engine.IsGameLobbyRunning / IsPartyLobbyRunning: Party_IsRunning(&g_lobbyData /
    // &g_partyData) as a boolean.
    // ===========================================================================================================
    [LuiCodFunction(0x00977820)]
    public static int LUI_CoD_LuaCall_IsGameLobbyRunning(uint L)
    {
        bool running = Party_IsRunning(g_lobbyData);
        LuiCodParty.OnlineTrace("Engine.IsGameLobbyRunning", running ? "true" : "false");
        lui_t0_pushboolean(L, running ? 1 : 0);
        return 1;
    }

    [LuiCodFunction(0x009777e0)]
    public static int LUI_CoD_LuaCall_IsPartyLobbyRunning(uint L)
    {
        lui_t0_pushboolean(L, Party_IsRunning(g_partyData) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009736d0: Engine.SystemNeedsUpdate([controller], name): controller = the primary for nil, else
    // _ftol2(tonumber(arg 1)) (0 when absent); name = tolstring(arg 2); 0063ac20(controller, name) (the system by name:
    // LUI_CoD_SystemNeedsUpdate); unknown: the Lua error "Error calling Engine.SystemNeedsUpdate: System %s does not
    // exist!\n" (004d2db0). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x009736d0)]
    public static int LUI_CoD_LuaCall_SystemNeedsUpdate(uint L)
    {
        int controller;
        uint o = L_base(L);
        if (o < L_top(L) && (getobj(o).t & 0xf) == HKS_TNIL)
            controller = LUI_CoD_Seam_GetPrimaryControllerIndex();
        else if (o < L_top(L))
            controller = hks_ftoi_trunc(hks_tonumber_obj(L, o));
        else
            controller = 0;
        LuiCStr name = lui_t0_tostring(L, 2);
        if (!LUI_CoD_SystemNeedsUpdateByName_desc(controller, name))
            throw new HksTrapException(0x00973731, "Engine.SystemNeedsUpdate of an unknown system (the Lua error path)");
        return 0;
    }

    // t6mp 0063ac20 (descriptive): the system name looked up in s_systemNames (the LUISystem enum strings of
    // LUI_CoD_UpdateSystems' table): found -> LUI_CoD_SystemNeedsUpdate(controller, index), true.
    // t6mp 0063ac20 (descriptive LUI_CoD_SystemNeedsUpdateByName(controller, name)): the first of the seven system names
    // (00d527b8: "party", "lobby", "theater", "game_options", "webmstreaming", "hud_refresh", "matchmaking_progress")
    // equal to name ignoring case (005b9a00 = I_strnicmp(name, s, 0x7fffffff)) gets bit i set in the controller's
    // pending mask (02530fb8, 64-bit: LUI_CoD_SystemNeedsUpdate); true. None: false.
    static readonly byte[][] s_luiSystemNames =
    [
        "party"u8.ToArray(), "lobby"u8.ToArray(), "theater"u8.ToArray(), "game_options"u8.ToArray(),
        "webmstreaming"u8.ToArray(), "hud_refresh"u8.ToArray(), "matchmaking_progress"u8.ToArray(),
    ];

    static bool LUI_CoD_SystemNeedsUpdateByName_desc(int controller, LuiCStr name)
    {
        if (name.IsNull)
            throw new HksTrapException(0x006977b8, "Engine.SystemNeedsUpdate with a NULL system name");
        for (int i = 0; i < s_luiSystemNames.Length; ++i)
        {
            if (I_stricmp(name.Bytes, s_luiSystemNames[i]) == 0)
            {
                Lui.Lui.LUI_CoD_SystemNeedsUpdate(controller, i);
                return true;
            }
        }
        return false;
    }

    // ===========================================================================================================
    // t6mp 00970110: Engine.PartyIsPostGame: the game lobby running in party with an online session and 004e67e0
    // (rematchmaking); otherwise false.
    // ===========================================================================================================
    [LuiCodFunction(0x00970110)]
    public static int LUI_CoD_LuaCall_PartyIsPostGame(uint L)
    {
        bool postGame = Party_IsRunningInParty(g_lobbyData) && Live_IsOnlineModeEnabled() && Party_IsRematchmaking_desc(g_lobbyData);
        lui_t0_pushboolean(L, postGame ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 009735f0: Engine.GetPlayersInLobby: the party is the game lobby when it runs with us in it (0048fad0), else
    // the party; lua_createtable(L, 0, 0); 006cfac0(party): Party_IsRunning ? 00878110(party) : 0 (the rows on
    // LUI::luaVM). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009735f0)]
    public static int LUI_CoD_LuaCall_GetPlayersInLobby(uint L)
    {
        uint party = Party_IsRunningInParty(g_lobbyData) ? g_lobbyData : g_partyData;
        hks_createtable(L, 0, 0);
        if (Party_IsRunning(party))
            LUI_CoD_BuildPartyMemberTables_desc(party);
        return 1;
    }
}

internal static partial class LuiCodParty
{
    /// <summary>t6mp 006e6fa0 for the bindings (Party_CountTeamMembers).</summary>
    public static int Party_CountTeamMembersPublic_desc(uint party, int team) => Party_CountTeamMembers_desc(party, team);

    // t6mp 004d2710: the host cancels a pending match start (see Engine.PartyHostCancelStartMatch).
    public static bool PartyHost_CancelStartMatch_desc(uint party)
    {
        byte flags = M.U8(party + 0x9620);
        if ((flags & 0xfc) == 4)
            return false;
        if (flags != ((flags & 7) | 4))
            M.W8(party + 0x9620, (byte)((M.U8(party + 0x9620) & 3) | 4));
        M.W8(party + 0x955d, 0);
        M.W32(party + 0x9604, 0);
        PartyHost_GamestateChanged(party);
        PartyUI_UpdateStatus(LuiCodSeam.Com_ControllerIndexes_GetPrimary());
        return true;
    }

    // t6mp 0050ca70: PartyUI_UpdateStatus(party, controller): the empty "party_update_status" on the controller's root.
    public static void PartyUI_UpdateStatus(int controller)
    {
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "party_update_status"u8, LUI_luaVM) != 0)
            LUI_EndEvent(LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ca110: PartyHost_ReassignTeams(party): hosting and offline only: every member with status >= 3 not on team
    // 9 has its team (+0xf8 / +0xfc / +0x100) cleared; then each such member in slot order gets PartyHost_AssignTeam
    // (team, switchTeam, switchTeamTime = 0) and PartyHost_MemberInfoChanged.
    // ---------------------------------------------------------------------------------------------------------------
    public static void PartyHost_ReassignTeams_desc(uint party)
    {
        if (!Party_AreWeHost(party) || Live_IsOnlineModeEnabled())
            return;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3 && M.I32(member + 0xf8) != 9)
            {
                M.W32(member + 0xf8, 0);
                M.W32(member + 0xfc, 0);
                M.W32(member + 0x100, 0);
            }
        }
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) < 3 || M.I32(member + 0xf8) == 9)
                continue;
            int team = PartyHost_AssignTeam(party, i);
            M.W32(member + 0xf8, team);
            M.W32(member + 0xfc, team);
            M.W32(member + 0x100, 0);
            PartyHost_MemberInfoChanged(party, i);
        }
    }

    // =================================================================================================================
    // The member tables (LUI_CoD_CreateMemberTable 00459500 and the builder 00878110)
    // =================================================================================================================

    // t6mp 034265d8: the 0x400-byte buffer 00459500 formats "clantag" and "gamertag" into.
    static readonly byte[] s_memberTableTagBuffer = new byte[0x400];

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00459500: LUI::LUI_CoD_CreateMemberTable(index, clientNum, xuid, tagPrefix, clanTag, gamertag, leagueTeamID,
    // rank, prestige, rankIcon, isLocal, controller, isHost, isGuest, isInParty, subparty, team, isReady, score,
    // leagueTeamMemberCount, mapPackFlags, missingMapPacks) on LUI::luaVM: list[index + 1] = {clientNum, xuid, tagprefix,
    // clantag ("\x15%s\x14" or nil), gamertag (the same), clean_gamertag, leagueTeamID (non-NULL only), rank (> 0
    // only), prestige, rankIcon (a light userdata, non-NULL only), isLocal, controller (isLocal only), isHost, isGuest,
    // isInParty (bool), subparty, team, isReady (bool), score, leagueTeamMemberCount, mapPackFlags, missingMapPacks}
    // (00579630 pushes the key and a new table; 004ccfb0 stores and pops them).
    // ---------------------------------------------------------------------------------------------------------------
    static void LUI_CoD_CreateMemberTable(int index, int clientNum, LuiCStr xuid, LuiCStr tagPrefix, LuiCStr clanTag,
                                          LuiCStr gamertag, LuiCStr leagueTeamID, int rank, int prestige, uint rankIcon,
                                          int isLocal, int controller, int isHost, int isGuest, bool isInParty,
                                          int subparty, int team, bool isReady, LuiCStr score, int leagueTeamMemberCount,
                                          int mapPackFlags, int missingMapPacks)
    {
        uint L = LUI_luaVM;
        L_push(L, HksObject.Number(index + 1));
        hks_createtable(L, 0, 0);
        LUI_SetTableInt("clientNum"u8, clientNum, L);
        LUI_SetTableString("xuid"u8, xuid.IsNull ? default : xuid.Bytes, L);
        LUI_SetTableString("tagprefix"u8, tagPrefix.IsNull ? default : tagPrefix.Bytes, L);
        LUI_SetTableString("clantag"u8, clanTag.IsNull ? default : TagText_desc(clanTag), L);
        LUI_SetTableString("gamertag"u8, gamertag.IsNull ? default : TagText_desc(gamertag), L);
        LUI_SetTableString("clean_gamertag"u8, gamertag.IsNull ? default : gamertag.Bytes, L);
        if (!leagueTeamID.IsNull)
            LUI_SetTableString("leagueTeamID"u8, leagueTeamID.Bytes, L);
        if (rank > 0)
            LUI_SetTableInt("rank"u8, rank, L);
        LUI_SetTableInt("prestige"u8, prestige, L);
        if (rankIcon != 0)
        {
            L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, rankIcon));
            hks_setfield(L, -2, "rankIcon"u8);
        }
        LUI_SetTableInt("isLocal"u8, isLocal, L);
        if (isLocal != 0)
            LUI_SetTableInt("controller"u8, controller, L);
        LUI_SetTableInt("isHost"u8, isHost, L);
        LUI_SetTableInt("isGuest"u8, isGuest, L);
        LUI_SetTableBool("isInParty"u8, isInParty, L);
        LUI_SetTableInt("subparty"u8, subparty, L);
        LUI_SetTableInt("team"u8, team, L);
        LUI_SetTableBool("isReady"u8, isReady, L);
        LUI_SetTableString("score"u8, score.IsNull ? default : score.Bytes, L);
        LUI_SetTableInt("leagueTeamMemberCount"u8, leagueTeamMemberCount, L);
        LUI_SetTableInt("mapPackFlags"u8, mapPackFlags, L);
        LUI_SetTableInt("missingMapPacks"u8, missingMapPacks, L);
        hks_settable_idx(L, -3);
    }

    // Com_sprintf(034265d8, 0x400, "\x15%s\x14", s): the text LUI_SetTableString then copies into a Lua string.
    static ReadOnlySpan<byte> TagText_desc(LuiCStr s)
    {
        LuiCodSeam.Com_sprintf(s_memberTableTagBuffer, 0x400, "\x15%s\x14"u8, HksPrintfArg.Str(s.Bytes));
        int n = Array.IndexOf(s_memberTableTagBuffer, (byte)0);
        return s_memberTableTagBuffer.AsSpan(0, n < 0 ? s_memberTableTagBuffer.Length : n);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00878110 (descriptive LUI_CoD_BuildPartyMemberTables_desc(party)): partyCount = Party_CountMembersEvenIfInactive
    // (&g_partyData); the needed packs: online (0043e970) in game mode 0 / 6 the party's members' packs (00657e80, bit
    // 3 cleared under tu6_ignoreOtherModesDLC, bit 15 cleared), else ui_mapname's mapRichPresenceInfo pack (index in
    // 0 .. 0x27). Every active member (00493610: status >= 3, specialFlags bit 1 clear) becomes row `count`: xuid "%lld";
    // league play (game mode 6): the division icon (Demonware: a trap); else CL_GetRankIcon(rank, prestige) (005d5040)
    // and rank + 1; isInParty (partyCount > 1 and a g_partyData member with that xuid); the game lobby's subparty
    // (008780c0); isLocal (005d0f40: a Live user's xuid) -> controller (00514c20), isGuest (0042e800: false), else
    // controller -1; the game lobby's score column 0 (0057a440); clan tag (004d4a00), gamertag (005da900); isReady (the
    // game lobby's +0x29); isHost (hostNum == i). No row at all: an online game lobby builds the party's rows and
    // returns 0; else the signed-in user's row (00451000). Returns the row count. isGuest, subparty and score keep
    // their last values across members (retail's stack slots).
    // ---------------------------------------------------------------------------------------------------------------
    public static int LUI_CoD_BuildPartyMemberTables_desc(uint party)
    {
        bool isGuest = false;
        int subparty = -1;
        int partyCount = Party_CountMembersEvenIfInactive(g_partyData);
        LuiCStr score = LuiCStr.Copy(""u8);
        int neededPacks = 0;
        int count = 0;
        if ((E.sessionModeState & 4) != 0 && (GameModeIsMode(0) || GameModeIsMode(6)))
        {
            // 00878166 [recomp lui_cod_lobby_players_seam_client.cpp]: the packs the whole private party has between them (00657e80), bit 3 cleared under
            // tu6_ignoreOtherModesDLC, bit 15 always cleared.
            neededPacks = Live_GetPartyTotalMapPackFlags_desc();
            if (DvarBoolOr("tu6_ignoreOtherModesDLC", false))
                neededPacks &= ~8;
            neededPacks &= ~0x8000;
        }
        else
        {
            int mapIndex = LuiCodHost.Live_GetMapIndex_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
            if (mapIndex >= 0 && mapIndex < 0x28)
                neededPacks = LuiCodHost.MapRichPresenceMapPack_desc(mapIndex);
        }
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (!(M.U8(member) >= 3 && (M.U8(member + 0x11c) & 2) == 0))
                continue;
            ulong xuid = M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;
            byte[] xuidText = System.Text.Encoding.Latin1.GetBytes(((long)xuid).ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (GameModeIsMode(6))
                throw new HksTrapException(0x005f2f20, "the league division icon (Demonware)");
            uint icon = CL_GetRankIcon_desc(M.I32(member + 0xe4), M.I32(member + 0xe8));
            int rank = M.I32(member + 0xe4) + 1;
            bool isInParty = partyCount > 1 && Party_FindMemberByXUID(g_partyData, xuid) != -1;
            if (party == g_lobbyData)
                subparty = Party_FindSubpartyOfMember_desc(party, i);
            bool isLocal = xuid == E.liveXuid;
            int controller;
            if (isLocal)
            {
                controller = Live_GetControllerFromXUID_desc(xuid);
                isGuest = false;
            }
            else
            {
                controller = -1;
            }
            if (party == g_lobbyData)
                score = LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(M.I32(member + 0x108).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            LuiCStr clanTag = LuiCStr.Copy(Party_MemberClanTag_desc(member));
            LuiCStr gamertag = LuiCStr.Copy(MemCStr(member + 0x40));
            int available = M.I32(member + 0xd8);
            bool isReady = party == g_lobbyData && M.U8(member + 0x29) != 0;
            LUI_CoD_CreateMemberTable(count, i, LuiCStr.Copy(xuidText), LuiCStr.Null, clanTag, gamertag, LuiCStr.Null, rank,
                                      M.I32(member + 0xe8), icon, isLocal ? 1 : 0, controller, HostNum(party) == i ? 1 : 0,
                                      isGuest ? 1 : 0, isInParty, subparty, M.I32(member + 0xf8), isReady, score,
                                      M.I32(member + 0x130), available, ~available & neededPacks);
            ++count;
        }
        if (count == 0)
        {
            if (party == g_lobbyData && Live_IsOnlineModeEnabled())
            {
                LUI_CoD_BuildPartyMemberTables_desc(g_partyData);
                return 0;
            }
            LUI_CoD_CreateSignedInUserMemberTable_desc();
        }
        return count;
    }

    // t6mp 00657e80 = Live_GetPartyTotalMapPackFlags 004ee810 [recomp-unproven]: the OR of availableMapPackFlags (+0xd8) of g_partyData's members with status > 2, bit 1 (value 2, the base pack) forced.
    static int Live_GetPartyTotalMapPackFlags_desc()
    {
        int flags = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(g_partyData, i);
            if (M.U8(member) > 2)
                flags |= M.I32(member + 0xd8);
        }
        return (flags & 2) == 0 ? flags | 2 : flags;
    }

    // t6mp 008780c0: the subparty (of subpartyCount) holding the member, else -1.
    static int Party_FindSubpartyOfMember_desc(uint party, int memberIndex)
    {
        int count = M.I32(party + 0x9324);
        for (int s = 0; s < count; ++s)
        {
            uint sub = party + 0x7a80 + (uint)s * 0x14c;
            int members = M.I32(sub + 0x134);
            for (int j = 0; j < members; ++j)
            {
                if (M.I32(sub + (uint)j * 0x10) == memberIndex)
                    return s;
            }
        }
        return -1;
    }

    // t6mp 00514c20: Live_GetControllerFromXUID: the signed-in Live user (signInState != 0) with the xuid, else -1.
    static int Live_GetControllerFromXUID_desc(ulong xuid) => E.liveSignInState != 0 && E.liveXuid == xuid ? 0 : -1;

    // t6mp 004d4a00 / 00682ab0: the member's clan tag: "" for an empty abbreviation (+0x8c); else "[%s]" (0x2a) copied
    // to the 0x80-byte static 012c2258, replaced by "^7[^3%s^7]%s" for an Elite-validated one (+0x91).
    static readonly byte[] s_clanTagBuffer = new byte[0x80];

    static ReadOnlySpan<byte> Party_MemberClanTag_desc(uint member)
    {
        var abbrev = MemCStr(member + 0x8c);
        if (abbrev.Length == 0)
            return ""u8;
        byte[] local = new byte[0x2c];
        LuiCodSeam.Com_sprintf(local, 0x2a, "[%s]"u8, HksPrintfArg.Str(abbrev));
        LuiCodSeam.I_strncpyz(s_clanTagBuffer, LuiCStr.Copy(local), 0x80);
        if (M.U8(member + 0x91) != 0)
            throw new HksTrapException(0x00682b01, "the Elite-validated clan tag (Demonware)");
        int n = Array.IndexOf(s_clanTagBuffer, (byte)0);
        return s_clanTagBuffer.AsSpan(0, n < 0 ? s_clanTagBuffer.Length : n);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005d5040: CL_GetRankIcon(rank, prestige, &handle): handle = NULL; the core table 9 (mp/rankicontable.csv,
    // 006047d0); the cell (0052ed80) of the row whose column 0 is "%i" rank, column prestige + 1 ("" when missing);
    // Material_RegisterHandle(name, 7, 1, -1); a default material (00733ed0) is NULL.
    // ---------------------------------------------------------------------------------------------------------------
    internal static uint CL_GetRankIcon_desc(int rank, int prestige)
    {
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(LuiCodEngine.Current.ModeProfile.RankIconTable)));
        byte[] key = new byte[4];
        LuiCodSeam.Com_sprintf(key, 4, "%i"u8, rank);
        int n = Array.IndexOf(key, (byte)0);
        int row = table.LookupRowNumForValue(0, System.Text.Encoding.Latin1.GetString(key, 0, n < 0 ? 4 : n));
        byte[] name = row < 0 ? [] : table.GetColumnValueForRow(row, prestige + 1);
        var assets = Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is not set");
        uint material = name.Length == 0 ? assets.DefaultMaterial : assets.FindMaterial(name);
        var db = E.Assets!.Database;
        if (name.Length == 0 || db.IsDefault(Loader.XAssetType.Material, System.Text.Encoding.Latin1.GetString(name)))
            return 0;
        return material;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00451000 (descriptive): the row of the signed-in user of controller 0 when the party has none: its rank
    // icon (CL_GetRankIcon(1, 0)); when its local client is used and the gamertag (03051c82) is not empty:
    // LUI_CoD_CreateMemberTable(0, -1, "%lld" xuid, "", "", gamertag, NULL, 1, PLEVEL (004b9400: 0 without stats), icon,
    // 1, 0, 0, isGuest (0042e800: 0), 0, -1, 0, 0, "", 0, 0, 0).
    // ---------------------------------------------------------------------------------------------------------------
    static void LUI_CoD_CreateSignedInUserMemberTable_desc()
    {
        uint icon = CL_GetRankIcon_desc(1, 0);
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
        int n = Array.IndexOf(E.liveGamertag, (byte)0);
        var gamertag = E.liveGamertag.AsSpan(0, n < 0 ? E.liveGamertag.Length : n);
        if (!LuiCodSeam.Com_LocalClient_IsBeingUsed(lcn) || gamertag.Length == 0)
            return;
        byte[] xuid = System.Text.Encoding.Latin1.GetBytes(((long)E.liveXuid).ToString(System.Globalization.CultureInfo.InvariantCulture));
        int prestige = LiveStats_GetPrestige_desc(0);
        LUI_CoD_CreateMemberTable(0, -1, LuiCStr.Copy(xuid), LuiCStr.Copy(""u8), LuiCStr.Copy(""u8), LuiCStr.Copy(gamertag),
                                  LuiCStr.Null, 1, prestige, icon, 1, 0, 0, 0, false, -1, 0, false, LuiCStr.Copy(""u8), 0, 0, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The "members" sub-table of "partylobby_update" / "gamelobby_update" (008787c0 / 00878870): 0060ddf0 pushes the key
    // and a new table, 006cfac0(party) fills it (Party_IsRunning), 004ccfb0 stores and pops. Returns the builder's
    // count.
    // ---------------------------------------------------------------------------------------------------------------
    public static int LUI_CoD_AddEventMembersTable_desc(uint party)
    {
        uint L = LUI_luaVM;
        hks_pushlstring(L, "members"u8);
        hks_createtable(L, 0, 0);
        int count = Party_IsRunning(party) ? LUI_CoD_BuildPartyMemberTables_desc(party) : 0;
        hks_settable_idx(L, -3);
        return count;
    }
}

internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 00975f60: Engine.IsLivestreamEnabled: pushes the boolean CL_IsWebmCaptureActive() (006ab470). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00975f60)]
    public static int LUI_CoD_LuaCall_IsLivestreamEnabled(uint L)
    {
        lui_t0_pushboolean(L, LuiCodParty.CL_IsWebmCaptureActive() ? 1 : 0);
        return 1;
    }
}
