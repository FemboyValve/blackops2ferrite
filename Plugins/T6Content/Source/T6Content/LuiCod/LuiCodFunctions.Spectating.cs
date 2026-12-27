using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCod;

namespace T6.Content.LuiCod;

internal static partial class LuiCodFunctions
{
    // Unchanged client 009794c0: optional controller conversion, predicted
    // clientNum, unsigned [0,17] admission and five fields in original order.
    [LuiCodFunction(0x009794c0)]
    public static int LUI_CoD_LuaCall_GetSpectatingClientInfo(uint L)
    {
        int local = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        var cg = HudCgame(0x009794ec);
        int client = cg.predictedPlayerState.clientNum;
        Hks.Hks.hks_createtable(L, 0, 0);
        if ((uint)client > 17) return 1;
        Lui.Lui.LUI_SetTableInt("clientNum"u8, client, L);
        var state = SpectatingClientState(cg, local, client);
        Lui.Lui.LUI_SetTableString("name"u8, CleanSpectatingText(state?.name ?? [], 38), L);
        byte[] clan = state?.clanAbbrev ?? [];
        int length = Array.IndexOf(clan, (byte)0);
        if (length < 0) length = clan.Length;
        byte[] bracketed = length == 0 ? [] : [(byte)'[', .. clan.AsSpan(0, length).ToArray(), (byte)']'];
        Lui.Lui.LUI_SetTableString("clanTag"u8, CleanSpectatingText(bracketed, 38), L);
        cg.Read("clientinfo.team", "Engine.GetSpectatingClientInfo (009794c0)");
        Lui.Lui.LUI_SetTableInt("teamID"u8, cg.clientinfo[client].team, L);
        Lui.Lui.LUI_SetTableInt("playerClientNum"u8, client, Lui.Lui.LUI_luaVM);
        return 1;
    }

    // ===== t6mp 00979690: Engine.GetCalloutPlayerData(controller, clientNum) =====
    // The killcam / callout player card. A new table; the controller is the primary one unless argument 1 is a number
    // (its local client is looked up and discarded); clientNum is argument 2 truncated (0 when absent) and indexes
    // cg.bgs.clientinfo unchecked. Fields, in retail's order: playerName (clientInfo.name), clanTag (00682ab0),
    // playerClientNum (set through LUI_luaVM), xuid ("%lld"), rank (007ee3c0: mp/rankTable.csv column 14 of the row whose
    // column 0 is "%i" rank), rankIcon (00444e20: core table 9, mp/rankicontable.csv, column prestige + 1), prestige, and
    // for a league division (clientInfo +0x48 != 0) subdivisionRank and the division icon (005f2f20).
    [LuiCodFunction(0x00979690)]
    public static int LUI_CoD_LuaCall_GetCalloutPlayerData(uint L)
    {
        Hks.Hks.hks_createtable(L, 0, 0);
        int controller = LuiCodSeam.LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (Hks.Hks.hks_gettop(L) >= 1 && Hks.Hks.hks_isnumber_idx(L, 1) != 0)
            controller = lui_t0_tointeger(L, 1);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        int client = lui_t0_tointeger(L, 2);
        var cg = HudCgame(0x0097970a);
        if ((uint)client >= (uint)cg.clientinfo.Length)
            throw new HksTrapException(0x00979717, $"Engine.GetCalloutPlayerData: client {client} (retail indexes clientinfo unchecked)");
        LuiCodClientInfo info = cg.clientinfo[client];
        byte[] rank = CalloutTableCell("mp/rankTable.csv"u8, info.rank, 14);
        byte[] rankIcon = CalloutTableCell("mp/rankicontable.csv"u8, info.rank, info.prestige + 1);
        Lui.Lui.LUI_SetTableString("playerName"u8, CStrBytes(info.name), L);
        Lui.Lui.LUI_SetTableString("clanTag"u8, CalloutClanTag(info), L);
        Lui.Lui.LUI_SetTableInt("playerClientNum"u8, client, Lui.Lui.LUI_luaVM);
        Lui.Lui.LUI_SetTableString("xuid"u8, LuiCodSeam.va("%lld"u8, unchecked((long)info.xuid)).Bytes, L);
        Lui.Lui.LUI_SetTableString("rank"u8, rank, L);
        Lui.Lui.LUI_SetTableString("rankIcon"u8, rankIcon, L);
        Lui.Lui.LUI_SetTableInt("prestige"u8, info.prestige, L);
        if (info.leagueDivisionID != 0)
        {
            Lui.Lui.LUI_SetTableInt("subdivisionRank"u8, info.leagueSubdivisionRank, L);
            throw new HksTrapException(0x005f2f20, "Engine.GetCalloutPlayerData: the league division icon (Demonware)");
        }
        return 1;
    }

    // 007ee3c0 / 00444e20: the cell of the row whose column 0 is "%i" value (0052ed80: "" for a missing row or column).
    static byte[] CalloutTableCell(ReadOnlySpan<byte> tableName, int value, int column)
    {
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(tableName));
        byte[] key = new byte[4];
        LuiCodSeam.Com_sprintf(key, 4, "%i"u8, value);
        int n = Array.IndexOf(key, (byte)0);
        int row = table.LookupRowNumForValue(0, System.Text.Encoding.Latin1.GetString(key, 0, n < 0 ? 4 : n));
        return row < 0 ? [] : table.GetColumnValueForRow(row, column);
    }

    // 00682ab0(0, clanAbbrev, eliteValidated): "" for an empty abbreviation; "[%s]" (0x2a), replaced by
    // "^7[^3%s^7]%s" (with an empty suffix) for an Elite-validated one.
    static byte[] CalloutClanTag(LuiCodClientInfo info)
    {
        ReadOnlySpan<byte> abbrev = CStrBytes(info.clanAbbrev);
        if (abbrev.Length == 0)
            return [];
        byte[] tag = new byte[0x80];
        if (info.clanAbbrevEV)
            LuiCodSeam.Com_sprintf(tag, 0x80, "^7[^3%s^7]%s"u8, HksPrintfArg.Str(abbrev), HksPrintfArg.Str(""u8));
        else
            LuiCodSeam.Com_sprintf(tag, 0x2a, "[%s]"u8, HksPrintfArg.Str(abbrev));
        return CStrBytes(tag).ToArray();
    }

    internal static LuiCodClientStateMessage? SpectatingClientState(LuiCodCgame cg, int local, int client)
    {
        if ((uint)local >= 1) throw new HksTrapException(0x0055d8fd, "CL_GetClientName dereferences an absent local client");
        if (!cg.parseClientSnapshotValid) return null;
        return cg.parseClientSnapshot.FirstOrDefault(state => state.clientIndex == client);
    }

    internal static byte[] CleanSpectatingText(byte[] source, int size)
    {
        int end = Array.IndexOf(source, (byte)0);
        if (end < 0) end = source.Length;
        byte[] bytes = source.AsSpan(0, Math.Min(end, size - 1)).ToArray();
        bool removed;
        do
        {
            removed = false;
            var clean = new List<byte>();
            for (int i = 0; i < bytes.Length; ++i)
                if (bytes[i] == '^' && i + 1 < bytes.Length && bytes[i + 1] is >= (byte)'0' and <= (byte)'9')
                { ++i; removed = true; }
                else if (bytes[i] is >= 32 and <= 126) clean.Add(bytes[i]);
            bytes = clean.ToArray();
        } while (removed);
        return bytes;
    }
}
