using T6.Content.Gsc;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;
using static T6.Content.LuiCod.LuiCodParty;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The Engine bindings of the online lobby path that had no body: the search-session content packs, the party / game lobby lists, the online
// player count, the team switching of the local player, the join-failure error string and the match-record / quit-stats calls.
//
// Evidence: the installed Steam t6mp, the runtime snapshot of its decrypted image (I:\github\BlackOps2\Retail\t6mp_steam_runtime.i64, read through a
// COPY with IDA 9.1 / Hex-Rays). The addresses in the banners are "dump XXXXXXXX" = that snapshot's addresses (the binding bodies are registered by
// the unit at 0094c4e0..0094e5xx: `push body; push "Name"; call register`); the [LuiCodFunction] address is the registration table address
// (LuiCodRegister.Table.g.cs) like every other binding. The recomp (I:\github\BlackOps2) has no body for any of these (LUI_COD_TRAP in
// lui_cod_register.cpp), except UpdateStatsForQuit and ShowGamerCard (lui_cod_functions_local.cpp:1556, lui_cod_seam_client.cpp:2337), which were
// compared. Not ported here: StartServer (table 00973b10, dump 0093d190: the legacy "Start Server" menu action, sets the map-rotation dvars and
// runs "wait ; wait ; map <name>"; retail party hosting never calls it), it stays the registration unit's loud trap.
// ============================================================================
internal static partial class LuiCodFunctions
{
    // The controller of a binding whose first argument may be it: the primary controller unless argument 1 is a number
    // (dump 009445d0: `if (arg1 < top && isnumber(arg1)) controller = (int)tonumber(arg1)`).
    static int LobbyListController(uint L)
    {
        int controller = Com_ControllerIndexes_GetPrimary();
        uint arg = lui_t0_arg(L, 1);
        if (arg != 0 && lui_cod_isnumber_obj(L, arg))
            controller = lui_t0_tointeger(L, 1);
        return controller;
    }

    // ===========================================================================================================
    // Engine.GetAvailableContentMapPacks (table 0097b090, dump 00944730): the map packs this client owns (006c8a70 =
    // Content_GetAvailableMapPackFlags: 2, the forced mask's map-pack bits, the pack of every mounted and enabled slot).
    // One number.
    // ===========================================================================================================
    [LuiCodFunction(0x0097b090)]
    public static int LUI_CoD_LuaCall_GetAvailableContentMapPacks(uint L)
    {
        lui_t0_pushnumber(L, LuiCodContent.Content_GetAvailableMapPackFlags());
        return 1;
    }

    // ===========================================================================================================
    // Engine.CycleAvailableContentPacksForSearchSessions(previous) (table 0097b220, dump 009448c0): previous = the integer of
    // argument 1 (0 when absent); pushes 006c8bc0 (SearchSession_CycleMapPacks) of it. One number.
    // ===========================================================================================================
    [LuiCodFunction(0x0097b220)]
    public static int LUI_CoD_LuaCall_CycleAvailableContentPacksForSearchSessions(uint L)
    {
        lui_t0_pushnumber(L, SearchSession_CycleMapPacks_desc(lui_t0_tointeger(L, 1)));
        return 1;
    }

    // ===========================================================================================================
    // Engine.GetPartyLobbyList(controller) (table 0097af30, dump 009445d0) / Engine.GetGameLobbyList(controller) (table 0097afc0, dump
    // 00944660): { controller = c, members = { the member tables } } of g_partyData / g_lobbyData. The controller is the primary one unless argument
    // 1 is a number; the members are the builder of "partylobby_update" / "gamelobby_update" (dump 00696790: Party_IsRunning ? 00696450(party) : none).
    // ===========================================================================================================
    static int LUI_CoD_PushLobbyList_desc(uint L, uint party)
    {
        int controller = LobbyListController(L);
        hks_createtable(L, 0, 0);
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        _ = LuiCodParty.LUI_CoD_AddEventMembersTable_desc(party);
        return 1;
    }

    [LuiCodFunction(0x0097af30)]
    public static int LUI_CoD_LuaCall_GetPartyLobbyList(uint L) => LUI_CoD_PushLobbyList_desc(L, g_partyData);

    [LuiCodFunction(0x0097afc0)]
    public static int LUI_CoD_LuaCall_GetGameLobbyList(uint L) => LUI_CoD_PushLobbyList_desc(L, g_lobbyData);

    // ===========================================================================================================
    // Engine.GetOnlinePlayerCount(controller, playerListType) (table 00972730, dump 0093bd90): the controller as above, the list type = the integer of
    // argument 2 (0 when absent). 0: the unified friends (s_unifiedFriends[c].numFriends, dump 00849fa0); 3: the platform friends that are online
    // (status bit 4) and have neither bit 0x10 nor 0x20 (dump 0084aa10(c, 4, 48), the Steam persona states 1..4); 4: 0; 5: the elite friends (dump
    // 00843150(c, 1)); 9: the league friends (dump 006923b0); other: Com_Error(ERR_DROP, "Invalid playerListType given to GetOnlinePlayerCount()\n").
    // One number. NOT RETAIL: lists without data in this client (elite 5, league 9) count 0, as GetPlayerCount does (LuiCodFunctions.PlayerLists.cs).
    // ===========================================================================================================
    [LuiCodFunction(0x00972730)]
    public static int LUI_CoD_LuaCall_GetOnlinePlayerCount(uint L)
    {
        int controller = LobbyListController(L);
        int count = 0;
        switch (lui_t0_tointeger(L, 2))
        {
            case 0:
                count = LuiCodParty.PlayerList_Rows(0)?.Count ?? 0;
                break;
            case 3:
                if (LuiCodParty.PlayerList_Rows(3) is { } rows)
                {
                    foreach (var row in rows)
                    {
                        if ((row.Status & 4) != 0 && (row.Status & 0x30) == 0)
                            ++count;
                    }
                }
                break;
            case 4:
            case 5:
            case 9:
                break;
            default:
                GscSys.Com_Error(GscSys.ERR_DROP, "Invalid playerListType given to GetOnlinePlayerCount()\n");
                break;
        }
        _ = controller;   // retail indexes its per-controller arrays with it; the port has the one platform user
        lui_t0_pushnumber(L, count);
        return 1;
    }

    // ===========================================================================================================
    // Engine.LocalPlayerPartyNextTeam(controller) (table 0096ff20, dump 00939550) / LocalPlayerPartyPrevTeam(controller) (table 0096ff70, dump
    // 009395a0): controller = the integer of argument 1 (0 when absent); Party_CycleTeam(controller, g_lobbyData, forward). No results.
    // Engine.LocalPlayerIsCyclingTeams(controller) (table 0096ffc0, dump 009395f0): one boolean, Party_IsCyclingTeams(controller, g_lobbyData).
    // ===========================================================================================================
    [LuiCodFunction(0x0096ff20)]
    public static int LUI_CoD_LuaCall_LocalPlayerPartyNextTeam(uint L)
    {
        LuiCodParty.Party_CycleTeam_desc(lui_t0_tointeger(L, 1), g_lobbyData, true);
        return 0;
    }

    [LuiCodFunction(0x0096ff70)]
    public static int LUI_CoD_LuaCall_LocalPlayerPartyPrevTeam(uint L)
    {
        LuiCodParty.Party_CycleTeam_desc(lui_t0_tointeger(L, 1), g_lobbyData, false);
        return 0;
    }

    [LuiCodFunction(0x0096ffc0)]
    public static int LUI_CoD_LuaCall_LocalPlayerIsCyclingTeams(uint L)
    {
        lui_t0_pushboolean(L, LuiCodParty.Party_IsCyclingTeams_desc(lui_t0_tointeger(L, 1), g_lobbyData) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // The join-failure error text (dump 00945300 / 00945370 / 0094a8d0 / 00945380): one 0x4000-byte buffer (dump 03327cd8, empty at start).
    //   Engine.AddToErrorString(text) (table 0097bbe0): text = tolstring(argument 1); when strlen(buffer) + strlen(text) < 0x3ffe the text is
    //     appended (I_strncpyz(buffer + len, text, 0x4000 - len)), else dropped. No results. A missing / non-string argument is retail's
    //     strlen(NULL) (a crash): a loud trap.
    //   Engine.ClearErrorString() (table 0097bc50): buffer[0] = 0. No results.
    //   Engine.GetErrorString() (table 009810c0): nil for an empty buffer, else the buffer as a string. One result.
    //   Engine.GetConnectionType() (table 0097bc60, dump 00945380): pushes the number of 00941ad0, which returns 0 in this build. One number.
    // ===========================================================================================================
    const int ErrorStringSize = 0x4000;

    static int ErrorStringLength(byte[] buffer)
    {
        int n = Array.IndexOf(buffer, (byte)0);
        return n < 0 ? buffer.Length : n;
    }

    [LuiCodFunction(0x0097bbe0)]
    public static int LUI_CoD_LuaCall_AddToErrorString(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 1);
        if (text.IsNull)
            throw new HksTrapException(0x0097bbe0, "Engine.AddToErrorString without a string argument (retail strlen(NULL))");
        var buffer = LuiCodEngine.Current.joinErrorText;
        int length = ErrorStringLength(buffer);
        ReadOnlySpan<byte> add = text.Bytes;
        if (length + add.Length < ErrorStringSize - 2)
        {
            add.CopyTo(buffer.AsSpan(length));
            buffer[length + add.Length] = 0;
        }
        return 0;
    }

    [LuiCodFunction(0x0097bc50)]
    public static int LUI_CoD_LuaCall_ClearErrorString(uint L)
    {
        LuiCodEngine.Current.joinErrorText[0] = 0;
        return 0;
    }

    [LuiCodFunction(0x009810c0)]
    public static int LUI_CoD_LuaCall_GetErrorString(uint L)
    {
        var buffer = LuiCodEngine.Current.joinErrorText;
        if (buffer[0] == 0)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        hks_pushlstring(L, buffer.AsSpan(0, ErrorStringLength(buffer)));
        return 1;
    }

    [LuiCodFunction(0x0097bc60)]
    public static int LUI_CoD_LuaCall_GetConnectionType(uint L)
    {
        lui_t0_pushnumber(L, 0);
        return 1;
    }

    // ===========================================================================================================
    // Engine.GetMatchRecordStats(controller) (table 0097bfc0, dump 009456e0): with exactly one argument, a number, whose integer is 0, and the match
    // record DDL (dump 0174fe5c asset, 01736e50 buffer of 102352 bytes, 0173695c root state) present: a DDL userdata over that buffer
    // (dump 0059c2d0: ddlParentMetatable / ddlArrayMetatable). Otherwise nil (one result).
    // The match-record DDL buffer is not part of the port (LiveSignIn.cs MatchRecordFlush keeps counters only): the userdata path is a loud trap; the
    // argument test is retail's. READ only: nothing is uploaded.
    // ===========================================================================================================
    [LuiCodFunction(0x0097bfc0)]
    public static int LUI_CoD_LuaCall_GetMatchRecordStats(uint L)
    {
        uint arg = lui_t0_arg(L, 1);
        if (L_argbytes(L) == 8 && arg != 0 && lui_cod_isnumber_obj(L, arg) && lui_t0_tointeger(L, 1) == 0)
            throw new HksTrapException(0x0059c2d0, "Engine.GetMatchRecordStats: the match-record DDL userdata over the match record buffer (0173 6e50) is not ported");
        lui_t0_pushnil(L);
        return 1;
    }

    // ===========================================================================================================
    // Engine.UpdateStatsForQuit(controller, completed) (table 0097c060, dump 00945780): only when Live_IsOnlineModeEnabled (dump 0085a2d0 = 006bf860)
    // and game mode 6 (league) or 0 (public) is set and controller 0's local client is in use: dump 0085b410(0, toboolean(argument 2)) increments the
    // game-history completion stats ("hosted" when argument 2 is true, always "played"; PUBLICMATCH / LEAGUEMATCH) and dump 0085cf10(0) finishes the
    // match history as a quit (LiveStats_GameHistory_FinishMatch). No results.
    // NOT RETAIL: both write the Demonware-synced game-history stats (an upload path); the owner's "uploads disabled" rule keeps them refused, so the
    // gate is retail's and the writes are not made (T6RetailWire.NoteStatsUploadSuppressed logs it once).
    // ===========================================================================================================
    [LuiCodFunction(0x0097c060)]
    public static int LUI_CoD_LuaCall_UpdateStatsForQuit(uint L)
    {
        if (Live_IsOnlineModeEnabled() && (GameModeIsMode(6) || GameModeIsMode(0)) &&
            Com_LocalClient_IsBeingUsed(Com_ControllerIndex_GetLocalClientNum(0)))
        {
            _ = lui_lobby_toboolean(L, 2);
            T6RetailWire.NoteStatsUploadSuppressed();
        }
        return 0;
    }

    // ===========================================================================================================
    // Engine.ShowGamerCard(controller, clientNum) (table 0097a8e0, dump 00943f80): the controller / client number are the integers of arguments 1 / 2
    // (0 when absent); when g_serverSession (dump 02e7fdb0) has the client registered, "xshowgamercard %llu" of its XUID is run on the controller's
    // command buffer (the Steam overlay on that user). No results.
    // NOT RETAIL: g_serverSession (the session of a hosting process) is not modelled by the client port (Party.RichPresence.cs), no client is registered
    // in it, so nothing is run; the platform has no overlay seam either.
    // ===========================================================================================================
    [LuiCodFunction(0x0097a8e0)]
    public static int LUI_CoD_LuaCall_ShowGamerCard(uint L)
    {
        _ = lui_t0_tointeger(L, 1);
        _ = lui_t0_tointeger(L, 2);
        return 0;
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The join-failure text of Engine.AddToErrorString / GetErrorString / ClearErrorString (dump 03327cd8, 0x4000 bytes).</summary>
    public readonly byte[] joinErrorText = new byte[0x4000];
}

internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // dump 006c8bc0: SearchSession_CycleMapPacks(previous): the next map-pack combination a search session tries.
    //   available = the packs we own (006c8a70); minimum = the product's base packs | 2 (0055eb80: MP 6, Zombies 2);
    //   limit = available, or, in a party (g_partyData +0x958c > 0: dump 0086f930), the product's base packs | the packs every member has (0055ea80 =
    //   Party_FullPartyMapPackFlags); candidate = available & limit.
    //   previous == -1: "SearchSessionCycleMapPacks starting with mappack: %d" and candidate;
    //   previous == minimum: "... no more mappacks to search for." and 0;
    //   else the entry of the 33 map-pack combinations (s_mapPackNames, flags +0x80, tried from the last) that contains the minimum, is below previous
    //   and is contained in the candidate becomes the candidate ("... for: %s"); a candidate equal to previous ends the cycle ("... finished cycling
    //   all mappacks.", 0); "... cycled mappack from %d to %d". The messages are console channel 28 (Com_Printf).
    // ---------------------------------------------------------------------------------------------------------------
    internal static int SearchSession_CycleMapPacks_desc(int previous)
    {
        int available = Content_GetAvailableMapPackFlags_desc();
        int baseFlags = (E.sessionModeState & 0x10) != 0 ? 2 : 6;
        int minimum = baseFlags | 2;
        int limit = available;
        if (M.I32(g_partyData + 0x958c) > 0)
            limit = baseFlags | Party_FullPartyMapPackFlags_desc(g_partyData);
        int candidate = available & limit;
        if (previous == -1)
        {
            LuiCodSeam.Print($"SearchSessionCycleMapPacks starting with mappack: {candidate}\n");
            return candidate;
        }
        if (previous == minimum)
        {
            LuiCodSeam.Print("SearchSessionCycleMapPacks no more mappacks to search for.\n");
            return 0;
        }
        for (int i = s_mapPackNames.Length - 1; i >= 0; --i)
        {
            int flags = s_mapPackNames[i].Flags;
            if ((minimum & flags) == minimum && previous > flags && (candidate & flags) == flags)
            {
                candidate = flags;
                LuiCodSeam.Print($"SearchSessionCycleMapPacks for: {s_mapPackNames[i].Name}\n");
                break;
            }
        }
        if (candidate == previous)
        {
            LuiCodSeam.Print("SearchSessionCycleMapPacks finished cycling all mappacks.\n");
            candidate = 0;
        }
        LuiCodSeam.Print($"SearchSessionCycleMapPacks cycled mappack from {previous} to {candidate}\n");
        return candidate;
    }

    // dump 006bd4b0: the number of local clients in use (PC: the one, client 0).
    static int Com_LocalClients_CountInUse_desc() => LuiCodSeam.Com_LocalClient_IsBeingUsed(0) ? 1 : 0;

    // ---------------------------------------------------------------------------------------------------------------
    // dump 005600b0: Party_IsCyclingTeams(controller, party): the member of the controller's user (status >= 2, the XUID of dump 008706e0) is
    // cycling when its switchTeam (+0xfc) differs from its team (+0xf8); no member: false.
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool Party_IsCyclingTeams_desc(int controller, uint party)
    {
        int index = Party_FindMemberByXUID(party, Live_UserGetXuid_desc(controller));
        if (index == -1)
            return false;
        uint member = Member(party, index);
        return M.I32(member + 0xfc) != M.I32(member + 0xf8);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // dump 005653f0: Party_CycleMemberTeam(party, memberIndex, forward): the member's switchTeam (+0xfc) moves to the next / previous of the 10 teams
    // (0..9, wrapping) that it may take, until one is found or the start is reached again; a change stores it and the time (+0x100 = Sys_Milliseconds,
    // dump 0077fd10). A team may be taken when:
    //   * autoTeamBalance (gametype setting 3) is on: team 0 (auto), or with allowSpectating (setting 2) the spectator team 9 when one local client is
    //     in use (dump 006bd4b0 == 1); else
    //   * the lobby is not of kind 0x10 (lobbyFlags & 0xfc), and the party's team mask (+0x95a0) is empty: team 0 only; else its bit (1 << team) is
    //     set, the spectator team 9 excluded for a splitscreen member (+0x2b) or in session mode 0.
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_CycleMemberTeam_desc(uint party, int memberIndex, bool forward)
    {
        if ((uint)memberIndex > 0x11)
            return;
        uint member = Member(party, memberIndex);
        int current = M.I32(member + 0xfc);
        bool splitscreen = M.U8(member + 0x2b) != 0;
        var settings = LuiCodEngine.Current.GametypeSettings;
        int team = current;
        do
        {
            if (forward)
                team = (team + 1) % 10;
            else if (--team < 0)
                team = 9;
            if (settings.Com_GametypeSettings_GetSettingUInt(3) != 0)
            {
                if (settings.Com_GametypeSettings_GetSettingUInt(2) != 0 && team == 9)
                {
                    if (Com_LocalClients_CountInUse_desc() == 1)
                        break;
                }
                else if (team == 0)
                {
                    break;
                }
            }
            else
            {
                if ((M.U8(party + 0x9620) & 0xfc) == 0x10)
                    continue;
                uint mask = M.U32(party + 0x95a0);
                if (mask != 0)
                {
                    if ((splitscreen || SessionModeIsMode(0)) && team == 9)
                        continue;
                    if (((1u << team) & mask) != 0)
                        break;
                }
                else if (team == 0)
                {
                    break;
                }
            }
        }
        while (current != team);
        if (team != M.I32(member + 0xfc))
        {
            M.W32(member + 0xfc, (uint)team);
            M.W32(member + 0x100, (uint)Now());
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // dump 00565620: Party_CycleTeam(controller, party, forward): only in session mode online-offline-mixed (modes 2 and 3 both set), 1 or 0, and
    // when the party is in a party (+0x958c): the member of the controller's user (status >= 2, by XUID) cycles its team (005653f0), then the
    // "party_member_team_cycle" event (dump 009333a0: the controller's root, LUI_BeginEvent) { xuid = "%lld" of the member's player, team (+0xf8),
    // cycleTeam (+0xfc) } is raised (dump 0092d640: LUI_EndEvent).
    // NOT RETAIL: with no such member retail still raises the event with the data of partyMembers[-1] (memory before the array); the port raises none.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Party_CycleTeam_desc(int controller, uint party, bool forward)
    {
        if (!((SessionModeIsMode(2) && SessionModeIsMode(3)) || SessionModeIsMode(1) || SessionModeIsMode(0)))
            return;
        if (M.I32(party + 0x958c) == 0)
            return;
        ulong xuid = Live_UserGetXuid_desc(controller);
        int index = Party_FindMemberByXUID(party, xuid);
        Party_CycleMemberTeam_desc(party, index, forward);
        if (index == -1)
            return;
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "party_member_team_cycle"u8, LUI_luaVM) == 0)
            return;
        uint member = Member(party, index);
        ulong player = M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;
        LUI_SetTableString("xuid"u8, System.Text.Encoding.Latin1.GetBytes(((long)player).ToString(System.Globalization.CultureInfo.InvariantCulture)), LUI_luaVM);
        LUI_SetTableInt("team"u8, M.I32(member + 0xf8), LUI_luaVM);
        LUI_SetTableInt("cycleTeam"u8, M.I32(member + 0xfc), LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }
}
