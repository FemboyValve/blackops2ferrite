using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// NOT RETAIL: the online front end's Engine.* queries whose data comes from Demonware / Steam services the port does not have. Each answers the
// retail "nothing available" path: false for a "should show / is available / supports" question, 0 for a count or time, "" for a text, an empty
// table for a list, nil for a row, and nothing for the record-event / request calls (no service to receive them). Evidence C for every body: the
// retail functions are not read (t6mp .text is not readable here); the names, addresses and groups come from the port's registration table,
// and the recomp's MP functions note (lui_cod_functions_mp.cpp: "ShouldShowMOTD ... LiveStorage_DoWeHaveAllStats + MOTD dvars",
// "GetLeague ... league table") [recomp-unproven] for the promotional / league group. A call that needs a real answer later (playlists, leagues,
// leaderboards, content packs) is the follow-up of its own item; these stand-ins only keep the front end from failing on the way in.
// ============================================================================
internal static partial class LuiCodFunctions
{
    static int PushFalse(uint L) { lui_t0_pushboolean(L, 0); return 1; }
    static int PushBool(uint L, bool value) { lui_t0_pushboolean(L, value ? 1 : 0); return 1; }
    static int PushZero(uint L) { lui_t0_pushnumber(L, 0); return 1; }
    static int PushEmptyString(uint L) { lui_t0_pushstring(L, LuiCStr.Copy(""u8)); return 1; }
    static int PushEmptyTable(uint L) { hks_createtable(L, 0, 0); return 1; }
    static int PushNil(uint L) { lui_t0_pushnil(L); return 1; }
    static int Nothing(uint L) => 0;

    [LuiCodFunction(0x009787c0)]
    public static int LUI_CoD_LuaCall_ShouldShowDSPPromotion(uint L) => PushBool(L, LuiCodParty.LivePopup_ShouldShow_NotRetail("ui_enableDSPPromotion", "ui_DSPPromotionInterval", 21, 22));

    [LuiCodFunction(0x00978620)]
    public static int LUI_CoD_LuaCall_ShouldShowVoting(uint L) => PushFalse(L);

    [LuiCodFunction(0x009786e0)]
    public static int LUI_CoD_LuaCall_ShouldShowSPReminder(uint L) => PushBool(L, LuiCodParty.LivePopup_ShouldShow_NotRetail("ui_enableSPReminderPopup", "ui_SPReminderPopupInterval", 17, -1));

    [LuiCodFunction(0x009788a0)]
    public static int LUI_CoD_LuaCall_ShouldShowGhostUpsellPopup(uint L) => PushBool(L, LuiCodParty.LivePopup_ShouldShow_NotRetail("ui_enableGhostUpsellPopup", "ui_ghostUpsellPopupInterval", 26, 27));

    [LuiCodFunction(0x0097d140)]
    public static int LUI_CoD_LuaCall_ERegPopup_ShouldShow(uint L) => PushZero(L);   // recomp 0097d140: pushed as the NUMBER 0 / 1 (offline 0)

    [LuiCodFunction(0x0097d1d0)]
    public static int LUI_CoD_LuaCall_UCDSupportsAutoFill(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097d250)]
    public static int LUI_CoD_LuaCall_PlatformSupportsAutoFill(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097d2d0)]
    public static int LUI_CoD_LuaCall_PlayerRequestedAutoFill(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097d7e0)]
    public static int LUI_CoD_LuaCall_WaitingForSteamTicket(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097b050)]
    public static int LUI_CoD_LuaCall_IsJoiningAnotherParty(uint L)
    {
        LuiCodParty.OnlineTrace("Engine.IsJoiningAnotherParty", "false");
        return PushFalse(L);
    }

    [LuiCodFunction(0x0097dfb0)]
    public static int LUI_CoD_LuaCall_IsMatchMakingImpactedDueToParty(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097e020)]
    public static int LUI_CoD_LuaCall_IsGuestByXuid(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097e070)]
    public static int LUI_CoD_LuaCall_IsXuidPrivatePartyHost(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097c4b0)]
    public static int LUI_CoD_LuaCall_ProbationCheckForQuitWarning(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097c630)]
    public static int LUI_CoD_LuaCall_ProbationCheckForDashboardWarning(uint L)
    {
        LuiCodParty.OnlineTrace("Engine.ProbationCheckForDashboardWarning", "false");
        return PushFalse(L);
    }

    [LuiCodFunction(0x0097c6e0)]
    public static int LUI_CoD_LuaCall_ProbationCheckParty(uint L)
    {
        LuiCodParty.OnlineTrace("Engine.ProbationCheckParty", "false");
        return PushFalse(L);
    }

    [LuiCodFunction(0x0097b130)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_IsRefreshAvailable(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097b180)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_IsRefreshing(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097d0e0)]
    public static int LUI_CoD_LuaCall_EReg_PlayerRefusedOrError(uint L) => PushFalse(L);

    [LuiCodFunction(0x0097c230)]
    public static int LUI_CoD_LuaCall_GetProbationTime(uint L) => PushZero(L);

    [LuiCodFunction(0x00979610)]
    public static int LUI_CoD_LuaCall_GetClanTagFeatureCount(uint L) => PushZero(L);

    // Engine.GetMatchmakingProgress (t6mp 00980610 in the port's image; installed 00949e20 [t6mp-runtime via the recomp team]): ALWAYS three results, each a string: the joining
    // line, the QoS line, the search-stage line ("" while no search runs). The Lua (publicgamelobby.lua) puts them in a table and builds a UIText per line.
    [LuiCodFunction(0x00980610)]
    public static int LUI_CoD_LuaCall_GetMatchmakingProgress(uint L)
    {
        for (int line = 0; line < 3; ++line)
            hks_pushlstring(L, LuiCodParty.PartyMatch_ProgressLine(line));
        return 3;
    }

    [LuiCodFunction(0x00978a10)]
    public static int LUI_CoD_LuaCall_GetMOTDImageFileID(uint L) => PushZero(L);

    [LuiCodFunction(0x0097b1e0)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_BestPing(uint L) => PushZero(L);

    [LuiCodFunction(0x009789d0)]
    public static int LUI_CoD_LuaCall_GetMOTD(uint L) => PushEmptyString(L);

    [LuiCodFunction(0x00981010)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_BestLocation(uint L) => PushEmptyString(L);

    [LuiCodFunction(0x00981050)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_GetProgressText(uint L) => PushEmptyString(L);

    [LuiCodFunction(0x00981310)]
    public static int LUI_CoD_LuaCall_GetLeaderboardToolTipText(uint L) => PushEmptyString(L);

    [LuiCodFunction(0x0097bcf0)]
    public static int LUI_CoD_LuaCall_GetLeaderboardHeaders(uint L) => PushEmptyTable(L);

    [LuiCodFunction(0x0097bed0)]
    public static int LUI_CoD_LuaCall_GetLeaderboardData(uint L) => PushEmptyTable(L);

    [LuiCodFunction(0x0097b1b0)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_GetLocations(uint L) => PushEmptyTable(L);

    [LuiCodFunction(0x0097c7a0)]
    public static int LUI_CoD_LuaCall_GetPartyMembersInProbation(uint L) => PushEmptyTable(L);

    [LuiCodFunction(0x0097bd70)]
    public static int LUI_CoD_LuaCall_GetLeaderboardRow(uint L) => PushEmptyTableOrProxy(L, "GetLeaderboardRow");   // an empty table, not nil: a caller that indexes the result must not fail ("attempt to index a nil value")

    [LuiCodFunction(0x0097bc90)]
    public static int LUI_CoD_LuaCall_LoadLeaderboard(uint L) => Nothing(L);

    [LuiCodFunction(0x0097be30)]
    public static int LUI_CoD_LuaCall_RequestLeaderboardData(uint L) => Nothing(L);

    [LuiCodFunction(0x00981120)]
    public static int LUI_CoD_LuaCall_RequestMultiLeaderboardData(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b1d0)]
    public static int LUI_CoD_LuaCall_DedicatedPingLog_RefreshServers(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b440)]
    public static int LUI_CoD_LuaCall_SendRecordEvent(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b4c0)]
    public static int LUI_CoD_LuaCall_SendDLCMenusViewedRecordEvent(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b5d0)]
    public static int LUI_CoD_LuaCall_SendSPReminderRecordEvent(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b6d0)]
    public static int LUI_CoD_LuaCall_SendDSPPromotionRecordEvent(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b7a0)]
    public static int LUI_CoD_LuaCall_SetUpsellPopupOpenTimestamp(uint L)
    {
        // [t6mp-runtime via the recomp team] writes the last-shown flag: the Ghost upsell popup's (demonwareFlags[26], UTC seconds; the popup is the
        // one this call is named for, evidence C for which flag when more than one upsell exists).
        LuiCodParty.LiveStats_SetDemonwareFlag_NotRetail(26, LuiCodParty.Live_UtcSeconds_Public());
        return 0;
    }

    [LuiCodFunction(0x0097b7b0)]
    public static int LUI_CoD_LuaCall_SendGhostUpsellRecordEvent(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b8b0)]
    public static int LUI_CoD_LuaCall_SendVotingRecordEvent(uint L) => Nothing(L);

    [LuiCodFunction(0x0097b9f0)]
    public static int LUI_CoD_LuaCall_RecordContentAvailable(uint L) => Nothing(L);

    [LuiCodFunction(0x0097bac0)]
    public static int LUI_CoD_LuaCall_RecordOffensiveEmblem(uint L) => Nothing(L);

    [LuiCodFunction(0x0097d760)]
    public static int LUI_CoD_LuaCall_ShowMarketplaceUI(uint L) => Nothing(L);

    [LuiCodFunction(0x0097d7a0)]
    public static int LUI_CoD_LuaCall_ShowSteamStore(uint L) => Nothing(L);


    // ---------------------------------------------------------------------------------------------------------------
    // Challenges (barracks / challenges entry). t6mp 009779a0 Engine.GetChallengeInfoForImages -> 004eb550 (the recomp's T0 note,
    // lui_cod_functions_t0.cpp [recomp-unproven]: "table built by 0094b580 twice, 0x400 and 0x244 challenge rows"). That is all that is known: the
    // recomp has no body for it and the row shape its Lua callers read is not in any source available here, so a "retail-faithful" table cannot be
    // built. NOT RETAIL, evidence C: the NO-DATA path, i.e. no image is challenge-locked / no challenge progress is listed: an empty table
    // for the lists, nil for a single image / background / option, 0 for a progress value. The challenge CSV tables join with the stats'
    // challenge members only when a real row shape is known (follow-up: read the Lua caller's fields from a census dump of the table access).
    // Covered: 00977860 GetChallengeForImage, 00977920 GetChallengeInfoByEmblemOrBackingId, 009779a0 GetChallengeInfoForImages,
    // 00977a10 GetChallengeForBackground, 00977ad0 GetMasteryChallengesList, 00978f70 GetRecentMedals, 00978fe0 GetRecentChallenges,
    // 00979070 GetChallenges, 00979340 GetRecentlyUnlockedItems, 00979380 GetItemOptionChallengeValue, 00979420 GetPreReqChallengeValue,
    // 00980670 GetChallengeForItemOption.
    // ---------------------------------------------------------------------------------------------------------------
    [LuiCodFunction(0x00977ad0)]
    public static int LUI_CoD_LuaCall_GetMasteryChallengesList(uint L) => PushEmptyTableOrProxy(L, "GetMasteryChallengesList");

    [LuiCodFunction(0x00978f70)]
    public static int LUI_CoD_LuaCall_GetRecentMedals(uint L) => PushEmptyTableOrProxy(L, "GetRecentMedals");

    [LuiCodFunction(0x00978fe0)]
    public static int LUI_CoD_LuaCall_GetRecentChallenges(uint L) => PushEmptyTableOrProxy(L, "GetRecentChallenges");

    [LuiCodFunction(0x00979070)]
    public static int LUI_CoD_LuaCall_GetChallenges(uint L) => PushEmptyTableOrProxy(L, "GetChallenges");

    [LuiCodFunction(0x00979340)]
    public static int LUI_CoD_LuaCall_GetRecentlyUnlockedItems(uint L) => PushEmptyTableOrProxy(L, "GetRecentlyUnlockedItems");

    [LuiCodFunction(0x00977860)]
    public static int LUI_CoD_LuaCall_GetChallengeForImage(uint L) => PushEmptyTableOrProxy(L, "GetChallengeForImage");   // an empty table, not nil: a caller that indexes the result must not fail ("attempt to index a nil value")

    [LuiCodFunction(0x00977920)]
    public static int LUI_CoD_LuaCall_GetChallengeInfoByEmblemOrBackingId(uint L) => PushEmptyTableOrProxy(L, "GetChallengeInfoByEmblemOrBackingId");   // an empty table, not nil: a caller that indexes the result must not fail ("attempt to index a nil value")

    [LuiCodFunction(0x00977a10)]
    public static int LUI_CoD_LuaCall_GetChallengeForBackground(uint L) => PushEmptyTableOrProxy(L, "GetChallengeForBackground");   // an empty table, not nil: a caller that indexes the result must not fail ("attempt to index a nil value")

    [LuiCodFunction(0x00980670)]
    public static int LUI_CoD_LuaCall_GetChallengeForItemOption(uint L) => PushEmptyTableOrProxy(L, "GetChallengeForItemOption");   // an empty table, not nil: a caller that indexes the result must not fail ("attempt to index a nil value")

    [LuiCodFunction(0x00979380)]
    public static int LUI_CoD_LuaCall_GetItemOptionChallengeValue(uint L) => PushZero(L);

    [LuiCodFunction(0x00979420)]
    public static int LUI_CoD_LuaCall_GetPreReqChallengeValue(uint L) => PushZero(L);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009719e0 Engine.HasMTX(id | name): whether the player owns a microtransaction item. Recomp T0 note [recomp-unproven]: the id is a number or
    // looked up in the MTX core table (0061b6d0), the answer is boolean 00693970 = (Dvar_GetInt(025eac1c) > 0) and an entitlement bit in the
    // tables at 025eac00.. / 025ee160.. (the Demonware entitlements). NOT RETAIL: the seam has no entitlement query and no Demonware entitlements
    // exist, so nothing is owned: false (evidence C for the body; the "not owned" answer is retail's with the entitlement dvar at 0).
    // ---------------------------------------------------------------------------------------------------------------
    [LuiCodFunction(0x009719e0)]
    public static int LUI_CoD_LuaCall_HasMTX(uint L) => PushFalse(L);

    // ---------------------------------------------------------------------------------------------------------------
    // Gun ranks (HUD / class menu). t6mp 00975af0 GetGunCurrentRank (helper 0062C6E0), 00975b60 GetGunCurrentRankXP (004A91F0), 00975bd0
    // GetGunNextRank (00408C30), 00975c40 GetGunPrevRankXP (006E7AA0): arguments (controller, item); the item's gun level row for the local stats'
    // ItemStats.<item>.xp (LiveStatsLocal.cs): the row's rankID, its targetXP, the next row's rankID (while that row is the item's, else the current),
    // the previous row's targetXP (0 at rank 0). 0 without stats or rows. [recomp client seam, recomp-unproven; row table = the port's BgUnlockables].
    // ---------------------------------------------------------------------------------------------------------------
    static int PushGunRank(uint L, int what)
    {
        lui_t0_pushnumber(L, LuiCodParty.LiveStats_GunRank_NotRetail(what, lui_t0_tointeger(L, 2)));
        return 1;
    }

    [LuiCodFunction(0x00975af0)]
    public static int LUI_CoD_LuaCall_GetGunCurrentRank(uint L) => PushGunRank(L, 0);

    [LuiCodFunction(0x00975b60)]
    public static int LUI_CoD_LuaCall_GetGunCurrentRankXP(uint L) => PushGunRank(L, 1);

    [LuiCodFunction(0x00975bd0)]
    public static int LUI_CoD_LuaCall_GetGunNextRank(uint L) => PushGunRank(L, 2);

    [LuiCodFunction(0x00975c40)]
    public static int LUI_CoD_LuaCall_GetGunPrevRankXP(uint L) => PushGunRank(L, 3);

    // ---------------------------------------------------------------------------------------------------------------
    // Emblems (barracks entry): the real emblem set (Emblems.cs) read against the local stats. t6mp 009744f0 Engine.IsAnyEmblemIconNew(controller) ->
    // 0041a8e0 (recomp lui_cod_functions_mp.cpp [recomp-unproven]): an icon that is not locked (BG_EmblemsIsIconLocked), has cost >= 0, is not hidden
    // and whose emblemStats.icons.<id>.markedOld reads 0. 00974540 IsAnyEmblemBackgroundNew is the backgrounds' twin (path by analogy, evidence C).
    // 009747f0 SetEmblemIconAsOld / 00974850 SetEmblemBackgroundAsOld(controller, id) write markedOld = 1 (the last numeric argument is the id: the
    // argument order is not read, evidence C). 00979e40 EmblemIconIsLocked(controller, id) is BG_EmblemsIsIconLocked. The challenge locks, Elite and DLC
    // hiding of the retail checks are not in the port (never set). The editor's layer / scale / filter getters stay untranscribed.
    // ---------------------------------------------------------------------------------------------------------------
    static int LastIntArg(uint L)
    {
        int count = (int)(L_argbytes(L) / 8);
        return count <= 0 ? 0 : lui_t0_tointeger(L, count);
    }

    [LuiCodFunction(0x009744f0)]
    public static int LUI_CoD_LuaCall_IsAnyEmblemIconNew(uint L) => PushBool(L, LuiCodParty.BG_EmblemsIsAnyIconNew_NotRetail(0));

    [LuiCodFunction(0x00974540)]
    public static int LUI_CoD_LuaCall_IsAnyEmblemBackgroundNew(uint L) => PushBool(L, LuiCodParty.BG_EmblemsIsAnyBackgroundNew_NotRetail(0));

    [LuiCodFunction(0x009747f0)]
    public static int LUI_CoD_LuaCall_SetEmblemIconAsOld(uint L)
    {
        LuiCodParty.BG_EmblemsSetIconOld_NotRetail(LastIntArg(L));
        return 0;
    }

    [LuiCodFunction(0x00974850)]
    public static int LUI_CoD_LuaCall_SetEmblemBackgroundAsOld(uint L)
    {
        LuiCodParty.BG_EmblemsSetBackgroundOld_NotRetail(LastIntArg(L));
        return 0;
    }

    [LuiCodFunction(0x00979e40)]
    public static int LUI_CoD_LuaCall_EmblemIconIsLocked(uint L) => PushBool(L, LuiCodParty.BG_EmblemsIsIconLocked_NotRetail(0, LastIntArg(L)));
}
