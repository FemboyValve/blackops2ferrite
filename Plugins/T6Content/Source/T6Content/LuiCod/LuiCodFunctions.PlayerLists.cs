using System.Globalization;
using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The frontend player lists: Engine.GetPlayerCount / GetPlayerInfoByIndex / GetPlayerIndexByXuid / GetPlayerInfoByXuid (t6mp 00972600, 00982410,
// 009728a0, 00972a00). Reference: the recomp's Game/Client/src/PC/lui_cod_pc/lui_cod_player_count_client.cpp [recomp-unproven; written against the
// t6mp binding 0093bc60 .. 0094bc80]. The data model (list types, sorting, status text) is in Party.FriendsList.cs.
//
// Arguments: the controller is the primary one unless argument 1 is a number; GetPlayerCount(controller, listType), GetPlayerInfoByIndex(controller,
// index, listType), GetPlayerIndexByXuid(controller, xuid[, listType]), GetPlayerInfoByXuid(controller, xuid).
//
// NOT RETAIL: lists without data in this client (recent players 1, party 2, facebook 4, elite 5, clan 7, request 8, league 9) report 0 rows; the
// retail "profile cache miss" values fill rank / prestige / kills / wins / emblem (see Party.FriendsList.cs).
// ============================================================================
internal static partial class LuiCodFunctions
{

    static byte[] MissRankIcon()
    {
        try
        {
            var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(Encoding.Latin1.GetBytes(LuiCodEngine.Current.ModeProfile.RankIconTable)));
            int row = table.LookupRowNumForValue(0, "0");
            return row < 0 ? [] : table.GetColumnValueForRow(row, 1);
        }
        catch (Exception)
        {
            return [];
        }
    }

    // Engine.GetPlayerCount: 0 unified friends (sorted), 1 recent, 3 Steam friends, 6 pending invites, 4 / 8 / 5 / 9: 0; other: an error text.
    [LuiCodFunction(0x00972600)]
    public static int LUI_CoD_LuaCall_GetPlayerCount(uint L)
    {
        int listType = lui_t0_tointeger(L, 2);
        int count = 0;
        switch (listType)
        {
            case 0: case 1: case 3: case 6:
                count = LuiCodParty.PlayerList_Rows(listType)?.Count ?? 0;
                break;
            case 2: case 4: case 5: case 7: case 8: case 9:
                break;
            default:
                LuiCodSeam.Print("Invalid playerListType given to GetPlayerCount()\n");
                break;
        }
        LuiCodParty.PlayerList_LogCount(listType, count);
        lui_t0_pushnumber(L, count);
        return 1;
    }

    // Engine.GetPlayerIndexByXuid -> { index = n }: 6 the invite slot, 1 recent (-1 when absent), 2 .. 5 / 9 no lookup (0), else the unified friends (0 when absent).
    [LuiCodFunction(0x009728a0)]
    public static int LUI_CoD_LuaCall_GetPlayerIndexByXuid(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 2);
        ulong xuid = text.IsNull ? 0 : (ulong)CRuntime_atoi64(text.Bytes);
        int index = 0;
        if (L_nargs(L) == 3)
        {
            switch (lui_t0_tointeger(L, 3))
            {
                case 1: index = -1; break;
                case 2: case 3: case 4: case 5: case 9: break;
                case 6: index = Math.Max(0, IndexOf(LuiCodParty.PlayerList_Invites(), xuid)); break;
                default: index = Math.Max(0, IndexOf(LuiCodParty.PlayerList_Friends(), xuid)); break;
            }
        }
        else
        {
            index = Math.Max(0, IndexOf(LuiCodParty.PlayerList_Friends(), xuid));
        }
        hks_createtable(L, 0, 0);
        Lui.Lui.LUI_SetTableInt("index"u8, index, L);
        return 1;
    }

    static int IndexOf(IReadOnlyList<T6PlayerListRow> rows, ulong xuid)
    {
        for (int i = 0; i < rows.Count; ++i)
            if (rows[i].Xuid == xuid)
                return i;
        return -1;
    }

    // Engine.GetPlayerInfoByIndex(controller, index, listType): one row table (name, xuid, rank, rankIcon, prestige, kills, wins, emblemBackground, status,
    // clan*, socialPlatform, socialFacebook, socialElite, socialName). A pending-invite index past the end pushes nothing (retail returns 0).
    [LuiCodFunction(0x00982410)]
    public static int LUI_CoD_LuaCall_GetPlayerInfoByIndex(uint L)
    {
        int index = lui_t0_tointeger(L, 2);
        int listType = lui_t0_tointeger(L, 3);
        ulong xuid = 0;
        string? name = "";
        string status = "";
        bool socialPlatform = false;
        switch (listType)
        {
            case 0:
            {
                var rows = LuiCodParty.PlayerList_Friends();
                name = null;
                if (index >= 0 && index < rows.Count)
                {
                    var row = rows[index];
                    xuid = row.Xuid;
                    name = row.Name;
                    status = row.Presence;
                    socialPlatform = true;
                }
                break;
            }
            case 3:
            case 6:
            {
                var rows = LuiCodParty.PlayerList_Rows(listType)!;
                if (index >= 0 && index < rows.Count)
                {
                    var row = rows[index];
                    xuid = row.Xuid;
                    name = row.Name;
                    status = row.Presence;
                }
                else if (listType == 6)
                {
                    return 0;
                }
                break;
            }
            case 1: case 5: case 9:
                break;
            default:
                LuiCodSeam.Print("Invalid playerListType given to GetOnlinePlayerInfoByIndex()\n");
                break;
        }
        hks_createtable(L, 0, 0);
        PushPlayerCard(L, name, xuid.ToString(CultureInfo.InvariantCulture), status);
        Lui.Lui.LUI_SetTableString("clanname"u8, "NONE"u8, L);
        Lui.Lui.LUI_SetTableString("clanmotto"u8, "NONE"u8, L);
        Lui.Lui.LUI_SetTableString("clanmotd"u8, "NONE"u8, L);
        Lui.Lui.LUI_SetTableInt("clanlevel"u8, 1, L);
        Lui.Lui.LUI_SetTableInt("clanxp"u8, 0, L);
        Lui.Lui.LUI_SetTableBool("socialPlatform"u8, socialPlatform, L);
        Lui.Lui.LUI_SetTableBool("socialFacebook"u8, false, L);
        Lui.Lui.LUI_SetTableBool("socialElite"u8, false, L);
        Lui.Lui.LUI_SetTableString("socialName"u8, ""u8, L);
        return 1;
    }

    static void PushPlayerCard(uint L, string? name, string xuid, string status)
    {
        // The common tail: the remote profile cache misses (rank "0", prestige 0, kills 0, wins 0, the default emblem background).
        if (name != null)
            Lui.Lui.LUI_SetTableString("name"u8, Encoding.UTF8.GetBytes(name), L);
        Lui.Lui.LUI_SetTableString("xuid"u8, Encoding.Latin1.GetBytes(xuid), L);
        Lui.Lui.LUI_SetTableString("rank"u8, "0"u8, L);
        Lui.Lui.LUI_SetTableString("rankIcon"u8, MissRankIcon(), L);
        Lui.Lui.LUI_SetTableInt("prestige"u8, 0, L);
        Lui.Lui.LUI_SetTableInt("kills"u8, 0, L);
        Lui.Lui.LUI_SetTableInt("wins"u8, 0, L);
        Lui.Lui.LUI_SetTableString("emblemBackground"u8, "emblem_bg_default"u8, L);
        Lui.Lui.LUI_SetTableString("status"u8, Encoding.UTF8.GetBytes(status), L);
    }

    // Engine.GetPlayerInfoByXuid(controller, xuid): the player card (t6mp 0093c060 shape: name "", xuid, emblemFileID, rank "0", prestige, kills, wins,
    // emblemBackground, status, url). The status line: "" for the local player, a friend's line, else MENU_OFFLINE (0083f740; recent players not transcribed).
    [LuiCodFunction(0x00972a00)]
    public static int LUI_CoD_LuaCall_GetPlayerInfoByXuid(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 2);
        ulong xuid = text.IsNull ? 0 : (ulong)CRuntime_atoi64(text.Bytes);
        string status;
        if (xuid != 0 && xuid == LuiCodParty.Live_UserGetXuid_desc(0))
            status = "";
        else if (LuiCodParty.PlayerList_Friends().FirstOrDefault(r => r.Xuid == xuid) is { Xuid: not 0 } friend)
            status = friend.Presence;
        else
            status = Encoding.UTF8.GetString(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy("MENU_OFFLINE"u8)).Bytes);
        hks_createtable(L, 0, 0);
        Lui.Lui.LUI_SetTableString("name"u8, ""u8, L);
        Lui.Lui.LUI_SetTableString("xuid"u8, text.IsNull ? [] : text.Bytes.ToArray(), L);
        Lui.Lui.LUI_SetTableString("emblemFileID"u8, "0"u8, L);
        Lui.Lui.LUI_SetTableString("rank"u8, "0"u8, L);
        Lui.Lui.LUI_SetTableInt("prestige"u8, 0, L);
        Lui.Lui.LUI_SetTableInt("kills"u8, 0, L);
        Lui.Lui.LUI_SetTableInt("wins"u8, 0, L);
        Lui.Lui.LUI_SetTableString("emblemBackground"u8, "emblem_bg_default"u8, L);
        Lui.Lui.LUI_SetTableString("status"u8, Encoding.UTF8.GetBytes(status), L);
        Lui.Lui.LUI_SetTableString("url"u8, "http://callofduty.com/elite"u8, L);
        return 1;
    }
}
