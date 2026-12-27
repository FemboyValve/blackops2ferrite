namespace T6.Content.LuiCod;

// ============================================================================
// The double-XP groups (live_doublexp, t6mp 00646010 / 00646960; recomp Engine/src/Online/live_doublexp.cpp [recomp-unproven]): mp/doublexpgroups.csv gives
// each group id 0..31 a name (column 1, Com_HashString'd), and a challenge row's / a content's group string is a space separated list of group names that
// Live_DoubleXPGetGroupMaskFromString turns into a bit mask (bit = the group id). The active mask of a controller comes from the double-XP service
// (Live_DoubleXPGetGroupMaskForController): NOT RETAIL, there is no such service here, so no group is ever active: 0.
// ============================================================================
internal static partial class LuiCodParty
{
    static int[]? s_doubleXpGroupHashes;

    // Live_DoubleXPInit's table (00646960) without the FFOTD gate: group id i (a row whose column 0 is i) -> the hash of its column 1; 0 for no group.
    static int[] Live_DoubleXpGroupHashes()
    {
        if (s_doubleXpGroupHashes != null)
            return s_doubleXpGroupHashes;
        var hashes = new int[32];
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/doublexpgroups.csv"u8));
        if (table.ColumnCount == 0 || table.RowCount == 0)
            return hashes;   // not cached: the zone may load later
        for (int id = 0; id < 32; ++id)
        {
            int row = table.LookupRowNumForValue(0, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (row == -1)
                continue;
            byte[] name = table.GetColumnValueForRow(row, 1);
            if (name.Length > 0)
                hashes[id] = BgParse.HashLower(name, false);
        }
        return s_doubleXpGroupHashes = hashes;
    }

    // t6mp 00646010: Live_DoubleXPGetGroupMaskFromString(groupString): NULL / "" -> 0; the string split on spaces (strtok), each name hashed (djb2 over the
    // lower-cased bytes, seed 0x1505) and matched against the groups' name hashes: group i sets bit i (only i < 32).
    internal static uint Live_DoubleXPGetGroupMaskFromString(byte[]? groupString)
    {
        if (groupString == null || groupString.Length == 0 || groupString[0] == 0)
            return 0;
        var hashes = Live_DoubleXpGroupHashes();
        uint mask = 0;
        string text = System.Text.Encoding.Latin1.GetString(groupString);
        int end = text.IndexOf('\0');
        foreach (string name in (end < 0 ? text : text[..end]).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int hash = BgParse.HashLower(System.Text.Encoding.Latin1.GetBytes(name), false);
            for (int i = 0; i < 32; ++i)
            {
                if (hashes[i] == hash && hash != 0)
                {
                    mask |= 1u << i;
                    break;
                }
            }
        }
        return mask;
    }

    // Live_DoubleXPGetGroupMaskForController (the controller's active groups): none without the double-XP service.
    internal static uint Live_DoubleXPGetGroupMaskForController_NotRetail(int controller) => 0;

    // s_doubleXPData.serverXPGroupMask (t6mp 024e9fd0, set by Live_DoubleXPSetServerGroupMasks 00646110): none without the double-XP service.
    internal static uint Live_DoubleXPGetServerXPGroupMask_NotRetail() => 0;
}
