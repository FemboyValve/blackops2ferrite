using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// DIAGNOSTIC (the flow harness's --trap-report): the list-returning Engine queries whose row shape is not known (GetChallengeInfoForImages,
// GetChallenges, GetRecentMedals, ...) answer a LOGGING PROXY table instead of an empty one: every key the Lua reads from it is logged with its
// path ("GetChallenges().1.name") and a proxy is returned for it too, so one run shows the fields the callers expect. A normal run answers the empty
// table (LuiCodFunctions.OnlineStubs.cs). The proxy's __index is a C closure at a private address; no retail function is involved.
// ============================================================================
internal static partial class LuiCodFunctions
{
    /// <summary>DIAGNOSTIC: answer logging proxy tables for the unknown-shape lists (set by --trap-report).</summary>
    public static bool CensusProxyTables;

    const uint CensusProxyIndexAddress = 0x0fe50001;
    static bool s_censusProxyRegistered;
    static readonly byte[] s_censusProxyDebugName = "( lua_CFunction )CensusProxyIndex"u8.ToArray();

    static int PushEmptyTableOrProxy(uint L, string name)
    {
        if (!CensusProxyTables)
            return PushEmptyTable(L);
        PushCensusProxy(L, name + "()");
        return 1;
    }

    static void PushCensusProxy(uint L, string path)
    {
        if (!s_censusProxyRegistered)
        {
            s_censusProxyRegistered = true;
            HksNatives.Register(CensusProxyIndexAddress, CensusProxyIndex, "CensusProxyIndex");
        }
        hks_createtable(L, 0, 0);
        hks_pushstring(L, System.Text.Encoding.Latin1.GetBytes(path));
        hks_setfield(L, -2, "__path"u8);
        hks_createtable(L, 0, 0);
        hks_pushcclosure(L, CensusProxyIndexAddress, 0, s_censusProxyDebugName, 0);
        hks_setfield(L, -2, "__index"u8);
        if (L_base(L) <= L_top(L) - 16)
        {
            hks_setmetatable(L, L_top(L) - 16, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
        }
    }

    static int CensusProxyIndex(uint L)
    {
        uint b = L_base(L);
        hks_getfield(L, 1, "__path"u8);
        uint pathAddress = hks_tolstring(L, L_top(L) - 8, out _);
        string path = pathAddress == 0 ? "?" : System.Text.Encoding.Latin1.GetString(M.CString(pathAddress));
        L_settop(L, L_top(L) - 8);
        uint keyAddress = hks_tolstring(L, b + 8, out _);
        string key = keyAddress == 0 ? "?" : System.Text.Encoding.Latin1.GetString(M.CString(keyAddress));
        string child = path + "." + key;
        LuiCodCallReport.Call("proxy " + child);
        LuiCodSeam.Print("T6 census proxy: " + child + "\n");
        PushCensusProxy(L, child);
        return 1;
    }
}
