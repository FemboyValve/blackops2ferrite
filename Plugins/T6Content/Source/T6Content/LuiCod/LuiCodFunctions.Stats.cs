using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// Engine.GetPlayerStats (t6mp 0097c0e0): the controller's stats DDL view the online menus read (rank, prestige, unlocks, CAC loadouts).
// Evidence: the port's own list (LuiCodFunctions.T0.cs: GetPlayerStats sits in checkclasses.lua behind UIExpression.AreStatsFetched == 1) and
// the way the other DDL bindings hand a buffer out (0097ce30). The retail body is NOT read here (evidence C): it returns a DDL userdata
// (004824b0) over the controller's stats buffer (LiveStorage, 02fbd37d + controller * 0x284e0) with the stats root state (g_statsRootState
// 02f615d4), nil when the controller is out of range or its stats were not fetched.
// NOT RETAIL: the Demonware stats buffer is the local per-user stats file (LiveStatsLocal.cs), loaded or created when the connection comes up;
// reads see the profile's values (a fresh account: the DDL defaults), Lua writes are saved with it.
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the local stats buffer behind Engine.GetPlayerStats (null until first asked).</summary>
    public byte[]? liveStatsBuffer_notRetail;
}

internal static partial class LuiCodFunctions
{
    /// <summary>t6mp 02fbd37d: LiveStorage's stats buffer of controller 0 (the retail address the DDL userdata names).</summary>
    const uint LiveStats_BufferAddress = 0x02fbd37d;

    [LuiCodFunction(0x0097c0e0)]
    public static int LUI_CoD_LuaCall_GetPlayerStats(uint L)
    {
        var e = LuiCodEngine.Current;
        uint @base = L_base(L), top = L_top(L);
        // Retail's stats buffer (LiveStorage_GetStatsBufferWithCaller 007ea140 over controllerNetworkData [recomp-unproven]) is the same persistent buffer in
        // every session mode (an offline account is created with STATSRESET_NEW_OFFLINE_USER): so an offline / system-link client reads the local stats
        // file too (created on first use). Online and not yet fetched (liveStatsStandInReady off): nil.
        bool online = e.liveSignInState == 2;
        LuiCodParty.OnlineTrace("Engine.GetPlayerStats", $"online {online}, haveAllStats {e.liveStorageHaveAllStats}, statsDDL 0x{e.g_statsDDL:x}, args {L_argbytes(L)}");
        if (L_argbytes(L) >= 8 && @base < top && lui_cod_isnumber_obj(L, @base) && e.g_statsDDL != 0 && (!online || e.liveStorageHaveAllStats)
            && LuiCodParty.Live_EnsureLocalStats_NotRetail() is { } statsBuffer)
        {
            int controller = lui_t0_tointeger(L, 1);
            if (controller >= 0 && controller < 1)
            {
                LuiCodParty.Live_LogCacFlags_NotRetail();
                e.ddlBuffers_desc[LiveStats_BufferAddress] = statsBuffer;
                DDL_LUI_CreateUserData_desc(L, e.g_statsRootState, LiveStats_BufferAddress, statsBuffer.Length);
                return 1;
            }
        }
        lui_t0_pushnil(L);
        return 1;
    }
}
