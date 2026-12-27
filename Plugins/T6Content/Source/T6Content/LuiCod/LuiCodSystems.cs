using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// LUI_CoD_Systems.obj: the MP bodies of s_systemUpdateFunctions (t6mp 00d527d4) that the LuiCod layer owns, installed
// into LUI core's LUI_CoD_UpdateSystems table (Lui.LUI_CoD_SetSystemUpdateFunction) when the natives register:
// "party" (0) 008787c0, "lobby" (1) 00878870 (the reference's lui_cod_systems_mp.cpp) and "hud_refresh" (5)
// 00878740 (lui_cod_hud_force_helpers_b.cpp:221-235). LUI_CoD_UpdateSystems runs update i while bit i of the
// controller's pending mask is set and clears the bit only when the update returns true; the front end requests
// "party" when MainLobby is created (Engine.SystemNeedsUpdate).
//
// Offline at the front end no party / lobby runs (party_systemActive 0: Party_IsRunning false), so both return false
// and the request bit stays set and is retried every frame, exactly as retail; with no cgame (cgArray NULL)
// hud_refresh returns false the same way. The running arms send the member tables of g_partyData / g_lobbyData
// (LuiCodParty.LUI_CoD_AddEventMembersTable_desc); the public online map vote is a loud trap.
// ============================================================================
internal static partial class LuiCod
{
    // t6mp 0048c410: Party_IsRunning (the project name): party_systemActive (+0x9590) == 1. 0 = g_lobbyData (012a7000),
    // 1 = g_partyData (012b2308).
    static bool Party_IsRunning_desc(int party) =>
        LuiCodParty.Party_IsRunning(party == 0 ? LuiCodParty.g_lobbyData : LuiCodParty.g_partyData);

    // ===========================================================================================================
    // t6mp 008787c0: the "party" system update (descriptive LUI_CoD_UpdatePartySystem). Not running (0048c410
    // (g_partyData)): false. Running: "partylobby_update" on the controller's root (0057bcc0, 004d0cd0) {controller,
    // members = the member tables of g_partyData (0060ddf0 / 00878110 / 004ccfb0; the builder's count when the party
    // still runs, else 0), actualPartyMemberCount = that count}, then true (also when the event did not begin).
    // ===========================================================================================================
    static bool LUI_CoD_UpdatePartySystem(int controllerIndex)
    {
        if (!Party_IsRunning_desc(1))
            return false;
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controllerIndex)), "partylobby_update"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            int count = LuiCodParty.LUI_CoD_AddEventMembersTable_desc(LuiCodParty.g_partyData);
            LUI_SetTableInt("actualPartyMemberCount"u8, count, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        return true;
    }

    // ===========================================================================================================
    // t6mp 00878870: the "lobby" system update. Not running (0048c410(g_lobbyData)): false. Running: by
    // hostData.votePossible (012b0558): 1 in a public online session (0040ca80) with both vote maps chosen (005286b0 /
    // 004770e0 not 0xff) -> "map_vote_set_votes_and_maps" (the online playlists' map vote: a loud trap); 2 ->
    // "map_vote_map_chosen" {} . Then "gamelobby_update" {controller, members = g_lobbyData's member tables}; game mode
    // 5 (theater, 005b44c0) requests system 2 ("theater") for the controller; true.
    // ===========================================================================================================
    static bool LUI_CoD_UpdateLobbySystem(int controllerIndex)
    {
        if (!Party_IsRunning_desc(0))
            return false;
        var m = Hks.HksVm.Current.Memory;
        byte votePossible = m.U8(LuiCodParty.g_lobbyData + 0x9558);
        uint root = LUI_CoD_GetRootNameForController(controllerIndex);
        if (votePossible == 1)
        {
            if (LuiCodSeam.LUI_CoD_MPSeam_SessionModeIsMode(2) && !LuiCodSeam.LUI_CoD_MPSeam_SessionModeIsMode(3))
                _ = LuiCodParty.Playlist_MapVoteEvent_desc(controllerIndex, CStr(root));   // O2b [I]: both vote maps chosen
        }
        else if (votePossible == 2)
        {
            if (LUI_BeginEvent(CStr(root), "map_vote_map_chosen"u8, LUI_luaVM) != 0)
                LUI_EndEvent(LUI_luaVM);
        }
        if (LUI_BeginEvent(CStr(root), "gamelobby_update"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            _ = LuiCodParty.LUI_CoD_AddEventMembersTable_desc(LuiCodParty.g_lobbyData);
            LUI_EndEvent(LUI_luaVM);
        }
        if (LuiCodParty.GameModeIsMode(5))
            LUI_CoD_SystemNeedsUpdate(controllerIndex, 2);
        return true;
    }

    // ===========================================================================================================
    // t6mp 00878740: the "hud_refresh" system update. Com_ControllerIndex_GetLocalClientNum(controller) (result
    // unused); cgArray (0113f18c) NULL or cgArray->nextSnap (+0x28) NULL: false. Otherwise "hud_update_refresh"
    // {controller = controller, immediate = true} on the controller's root; true when the event began, else false.
    // ===========================================================================================================
    static bool LUI_CoD_UpdateHUDRefresh(int controllerIndex)
    {
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        var host = RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set");
        if (!host.CgHasSnapshot)
            return false;
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controllerIndex)), "hud_update_refresh"u8, LUI_luaVM) == 0)
            return false;
        LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
        LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
        return true;
    }

    // ===========================================================================================================
    // t6mp 00878060: the "matchmaking_progress" system update (system 6; requested by every matchmaking progress event, Party.Matchmaking.cs). The body is not readable (encrypted .text); the
    // consumer is: CoD.PublicGameLobby.MatchmakingProgress (publicgamelobby.lua of the install) is the handler of "matchmaking_progress" and, with ui_detailedMM on, does
    // detailedStatusText[i]:setText(event[i]) for i = 1..3 -- so the event carries the three progress lines (Engine.GetMatchmakingProgress's strings) as array entries 1..3 [I].
    // Returns true (the request is consumed); the lines are "" while no search runs.
    // ===========================================================================================================
    static bool LUI_CoD_UpdateMatchmakingProgress(int controllerIndex)
    {
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controllerIndex)), "matchmaking_progress"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            uint L = LUI_luaVM;
            for (int line = 0; line < 3; ++line)
            {
                uint top = L_top(L);
                setobj(top, HksObject.Number(line + 1));
                L_settop(L, top + 8);
                LUI_PushStringOrNil(L, LuiCodParty.PartyMatch_ProgressLine(line));
                uint value = L_top(L) - 8;
                hks_settable(L, getobj(top - 8), getobj(top), getobj(value));
                L_settop(L, top);
            }
            LUI_EndEvent(LUI_luaVM);
        }
        return true;
    }

    /// <summary>Installs the LuiCod layer's system updates into LUI core's table (process-wide, like the natives).</summary>
    static void LUI_CoD_InstallSystemUpdates()
    {
        LUI_CoD_SetSystemUpdateFunction(0, LUI_CoD_UpdatePartySystem);
        LUI_CoD_SetSystemUpdateFunction(1, LUI_CoD_UpdateLobbySystem);
        LUI_CoD_SetSystemUpdateFunction(5, LUI_CoD_UpdateHUDRefresh);
        LUI_CoD_SetSystemUpdateFunction(6, LUI_CoD_UpdateMatchmakingProgress);
    }
}
