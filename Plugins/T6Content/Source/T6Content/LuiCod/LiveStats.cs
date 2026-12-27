using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// live_stats as t6mp's front end uses it without a Demonware stats buffer: the stats DDL and its cached member states
// (LiveStats_SetupStates, the first call of LiveStats_Init in the server compile; t6mp's LiveStats_Init is
// CEG-encrypted and 0057e1a0 has no plain caller) and the stat getters' offline gate. Transcribed from the decrypted
// t6mp image (an address banner above every function).
//
// Globals (t6mp .bss): g_statsDDL 02f5ef1c, g_statsRootState 02f615d4 and the member states below, the class-sets DDL
// 02f615fc. The stats buffers themselves (LiveStorage, 02fbd37d + controller * 0x284e0 ...) are Demonware's and are
// not modelled: every reader past the offline gate is a loud trap.
// ============================================================================

internal sealed partial class LuiCodEngine
{
    public uint g_statsDDL;                                   // 02f5ef1c
    public LuiCodDdlState g_statsRootState;                   // 02f615d4
    public LuiCodDdlState s_statsPlayerStatsListState;        // 02f61598 "playerstatslist"
    public LuiCodDdlState s_statsUnlocksState;                // 02f61558 "unlocks"
    public LuiCodDdlState s_statsEmblemStatsState;            // 02f5ef84 "emblemstats"
    public LuiCodDdlState s_statsWeaponStatsState;            // 02f5efc4 "weaponstats"
    public LuiCodDdlState s_statsPlayerStatsByGametypeState;  // 02f61504 "playerstatsbygametype"
    public LuiCodDdlState s_statsPlayerStatsByGametypeGroupState; // t6zm 02f36eac "playerstatsbygametypegroup"
    public LuiCodDdlState s_statsItemStatsState;              // 02f5ef9c "ItemStats"
    public LuiCodDdlState s_statsAttachmentsState;            // 02f6156c "Attachments"
    public LuiCodDdlState s_statsGroupStatsState;             // 02f614e8 "GroupStats"
    public LuiCodDdlState s_statsClanTagStatsState;           // 02f5ef40 "clantagstats"
    public LuiCodDdlState s_statsConsoleInfoState;            // 02f5ef68 "consoleinfo"
    public LuiCodDdlState s_statsCustomMatchCacLoadoutsState; // 02f61520 "customMatchCacLoadouts"
    public LuiCodDdlState s_statsLeagueCacLoadoutsState;      // 02f614c0 "leagueCacLoadouts"
    public LuiCodDdlState s_statsRankXPState;                 // 02f615c0 PlayerStatsList.RANKXP.StatValue
    public LuiCodDdlState s_statsCacLoadoutsState;            // 02f6029c "CacLoadouts"
    public uint s_classSetsDDL;                               // 02f615fc

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0057e1a0: LiveStats_SetupStates: g_statsDDL = DDL_LoadAsset("ddl_mp/stats.ddl") (004ca0d0);
    // DDL_GetRootState(&g_statsRootState, g_statsDDL) (004770c0); DDL_MoveToName(&g_statsRootState, name, &state)
    // (004b3940) for "playerstatslist", "unlocks", "emblemstats", "weaponstats", "playerstatsbygametype", "ItemStats",
    // "Attachments", "GroupStats", "clantagstats", "consoleinfo", "customMatchCacLoadouts", "leagueCacLoadouts" in
    // that order; DDL_MoveTo(&g_statsRootState, &rankXP, 3, "PlayerStatsList", *01020d38 ("RANKXP", 00c47f68),
    // "StatValue") (005f3ae0); "CacLoadouts"; s_classSetsDDL = DDL_LoadAsset("ddl_mp/class_sets.ddl").
    // ---------------------------------------------------------------------------------------------------------------
    public void LiveStats_SetupStates()
    {
        // Paired t6zm 00556b40..00556c83 (zm_stats_writer_audit.txt): only the
        // stats definition and the gametype-group/cache branch change product.
        // The class-sets asset below keeps its authenticated MP path in Zombies.
        // Shared recovered LiveStats_SetupStates (server 007e5870) selects this
        // definition and cache branch with the session product bit 0x10.
        g_statsDDL = DDL_LoadAsset(ModeProfile.IsZombies ? "ddl_zm/stats.ddl" : "ddl_mp/stats.ddl");
        DDL_GetRootState(ref g_statsRootState, g_statsDDL);
        DDL_MoveToName(g_statsRootState, "playerstatslist"u8, ref s_statsPlayerStatsListState);
        DDL_MoveToName(g_statsRootState, "unlocks"u8, ref s_statsUnlocksState);
        DDL_MoveToName(g_statsRootState, "emblemstats"u8, ref s_statsEmblemStatsState);
        DDL_MoveToName(g_statsRootState, "weaponstats"u8, ref s_statsWeaponStatsState);
        DDL_MoveToName(g_statsRootState, "playerstatsbygametype"u8, ref s_statsPlayerStatsByGametypeState);
        DDL_MoveToName(g_statsRootState, "ItemStats"u8, ref s_statsItemStatsState);
        DDL_MoveToName(g_statsRootState, "Attachments"u8, ref s_statsAttachmentsState);
        DDL_MoveToName(g_statsRootState, "GroupStats"u8, ref s_statsGroupStatsState);
        DDL_MoveToName(g_statsRootState, "clantagstats"u8, ref s_statsClanTagStatsState);
        DDL_MoveToName(g_statsRootState, "consoleinfo"u8, ref s_statsConsoleInfoState);
        if (ModeProfile.IsZombies)
            DDL_MoveToName(g_statsRootState, "playerstatsbygametypegroup"u8, ref s_statsPlayerStatsByGametypeGroupState);
        else
        {
            DDL_MoveToName(g_statsRootState, "customMatchCacLoadouts"u8, ref s_statsCustomMatchCacLoadoutsState);
            DDL_MoveToName(g_statsRootState, "leagueCacLoadouts"u8, ref s_statsLeagueCacLoadoutsState);
        }
        DDL_MoveTo(g_statsRootState, ref s_statsRankXPState, "PlayerStatsList"u8.ToArray(), "RANKXP"u8.ToArray(),
                   "StatValue"u8.ToArray());
        DDL_MoveToName(g_statsRootState, "CacLoadouts"u8, ref s_statsCacLoadoutsState);
        s_classSetsDDL = DDL_LoadAsset("ddl_mp/class_sets.ddl");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004c5a70: LiveStorage_UploadStats_f ("uploadStats", registered by LiveStorage_Init 00484510): controller 0
    // signed in (004c7c40: signInState 2) and in a Demonware lobby (00672f20) and the stats fetched (02fbd37b; with the
    // dvar 02f64b30 set also 02fd9387) -> the stats upload 006f7590(0): Demonware (a loud trap). Offline: nothing.
    // ---------------------------------------------------------------------------------------------------------------
    public void LiveStorage_UploadStats_f()
    {
        if (liveSignInState != 2 || !demonwareLobbyConnected)
        {
            // Offline / local profile: flush local stats buffer if present.
            LuiCodParty.Live_SaveLocalStats_NotRetail(true);
            return;
        }
        if (!liveStorageHaveAllStats)
            return;
        // 006f7590(0): the Demonware stats upload. NOT RETAIL: flush the local stats file immediately.
        LuiCodParty.Live_SaveLocalStats_NotRetail(true);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004244d0: LiveStats_CanPerformStatOperation_desc(controller): 0042e800(controller, 0) is constant false in
    // the PC build (the splitscreen remap 00968300 is skipped); not signed in to a Demonware lobby (00672f20) -> 0.
    // The signed-in arms (the stats-fetched test 006d5720, the "popup_gettingdata" popup, 0058e530 / 00447580) need
    // Demonware: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public bool LiveStats_CanPerformStatOperation_desc(int controller)
    {
        if (controller != 0)
            throw new Hks.HksTrapException(0x00672f20, $"s_winUserData[{controller}]: PC has one Live user record");
        if (!(liveSignInState == 2 && demonwareLobbyConnected))
            return false;
        // Retail (server 007db2e0): connected, the lobby service connected, the stats fetched and validated against the DDL -> 1 (else 0, a
        // print "Tried to perform a stats operation before the stats have been fetched"). NOT RETAIL: the stats are the local stats file
        // (LiveStatsLocal.cs), fetched and DDL-checked when the connection came up.
        return liveStorageHaveAllStats && liveStatsBuffer_notRetail != null;
    }
}
