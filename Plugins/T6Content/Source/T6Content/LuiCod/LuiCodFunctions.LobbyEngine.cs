using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;
using static T6.Content.LuiCod.LuiCodParty;

namespace T6.Content.LuiCod;

// ============================================================================
// O6: the Engine.* functions the online lobby menus' Lua calls that were still untranscribed (the registration table's lobby / party group, 0097xxxx..0098xxxx).
// Evidence: [recomp] = lui_cod_functions_local.cpp of the recomp client (exact bodies, "RECOVERY FIX" transcriptions of t6mp); [I] = inferred from the name and the party
// memory (the t6mp bodies are in the encrypted .text and the recomp has registration traps only): said at each function.
// ============================================================================
internal static partial class LuiCodFunctions
{
    static string Lat(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>The cell of a string table, "" for anything outside it (StringTable_GetColumnValueForRow 0069dbd0 / 0052ed80: never NULL).</summary>
    static byte[] TableCell(T6.Content.Ui.T6StringTable table, int row, int column)
    {
        if (column < 0 || row < 0 || column >= table.ColumnCount || row >= table.RowCount)
            return [];
        return table.GetColumnValueForRow(row, column);
    }

    // Engine.GetRankName (t6mp 009800b0) [recomp]: rank = tointeger(arg 1); the column-5 cell of the row of mp/rankTable.csv (zm: mp/rankTable_zm.csv) whose column 0 is "%i" of the rank;
    // "" when there is none. Pushes the string.
    [LuiCodFunction(0x009800b0)]
    public static int LUI_CoD_LuaCall_GetRankName(uint L)
    {
        int rank = lui_t0_tointeger(L, 1);
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(LuiCodEngine.Current.ModeProfile.IsZombies ? "mp/rankTable_zm.csv"u8 : "mp/rankTable.csv"u8));
        int row = table.LookupRowNumForValue(0, rank.ToString(System.Globalization.CultureInfo.InvariantCulture));
        hks_pushlstring(L, TableCell(table, row, 5));
        return 1;
    }

    // Engine.TableGetColumnValueForRow (t6mp 0097f6c0) [recomp]: (table name, row, column); the cell, "" outside the table; nil when the table does not exist.
    [LuiCodFunction(0x0097f6c0)]
    public static int LUI_CoD_LuaCall_TableGetColumnValueForRow(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        int row = lui_t0_tointeger(L, 2);
        int column = lui_t0_tointeger(L, 3);
        if (name.IsNull)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        hks_pushlstring(L, TableCell(LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(name), row, column));
        return 1;
    }

    // Engine.TableLookupColumnNumForValue (t6mp 00972350) [recomp]: (table name, row, value): the highest column of that row whose cell equals the value (case-insensitive), else -1;
    // -1 for a table without columns or a row past the end.
    [LuiCodFunction(0x00972350)]
    public static int LUI_CoD_LuaCall_TableLookupColumnNumForValue(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        int row = lui_t0_tointeger(L, 2);
        LuiCStr value = lui_t0_tostring(L, 3);
        if (name.IsNull)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(name);
        int column = -1;
        if (table.ColumnCount != 0 && row < table.RowCount && row >= 0 && !value.IsNull)
        {
            string wanted = Lat(value.Bytes);
            for (int c = table.ColumnCount - 1; c >= 0; --c)
            {
                if (string.Equals(Lat(TableCell(table, row, c)), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    column = c;
                    break;
                }
            }
        }
        lui_t0_pushnumber(L, column);
        return 1;
    }

    // Engine.IsMenuLevel (t6mp 00973830) [recomp]: DB_IsZoneTypeLoaded(0x2000000).
    [LuiCodFunction(0x00973830)]
    public static int LUI_CoD_LuaCall_IsMenuLevel(uint L) => PushBool(L, LuiCod.DB_IsZoneTypeLoaded?.Invoke(0x2000000u) == true);

    // Engine.IsMemberInParty (t6mp 00979840) [recomp]: a new table is pushed first (below the result), then Party_FindMemberByXUID(g_partyData, _atoi64(arg 2)) != -1.
    [LuiCodFunction(0x00979840)]
    public static int LUI_CoD_LuaCall_IsMemberInParty(uint L)
    {
        hks_createtable(L, 0, 0);
        LuiCStr text = lui_t0_tostring(L, 2);
        long xuid = text.IsNull ? 0 : CRuntime_atoi64(text.Bytes);
        lui_t0_pushboolean(L, Party_FindMemberByXUID(g_partyData, (ulong)xuid) != -1 ? 1 : 0);
        return 1;
    }

    // Engine.IsPlayerInCurrentSession (t6mp 00973630) [recomp]: { inCurrentSession = the xuid (arg 2) is a registered user of g_partyData's session or g_lobbyData's }.
    [LuiCodFunction(0x00973630)]
    public static int LUI_CoD_LuaCall_IsPlayerInCurrentSession(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 2);
        ulong xuid = text.IsNull ? 0 : (ulong)CRuntime_atoi64(text.Bytes);
        bool inSession = Session_FindRegisteredUser(M.U32(g_partyData), xuid) != -1 || Session_FindRegisteredUser(M.U32(g_lobbyData), xuid) != -1;
        hks_createtable(L, 0, 0);
        LUI_SetTableBool("inCurrentSession"u8, inSession, L);
        return 1;
    }

    // ---- the party getters [I]: the party the player is in (the game lobby while it runs in party, else the private party), as Engine.PartyGetHostUIState (00970450) picks it ----

    static uint LobbyUiParty() => Party_IsRunningInParty(g_lobbyData) ? g_lobbyData : Party_IsRunningInParty(g_partyData) ? g_partyData : 0;

    // Engine.PartyGetMemberCount (00970990) [I]: Party_CountMembersEvenIfInactive of that party, 0 without one.
    [LuiCodFunction(0x00970990)]
    public static int LUI_CoD_LuaCall_PartyGetMemberCount(uint L)
    {
        uint party = LobbyUiParty();
        lui_t0_pushnumber(L, party == 0 ? 0 : Party_CountMembersEvenIfInactive(party));
        return 1;
    }

    // Engine.PartyGetMaxPlayerCount (009709c0) [I]: party_maxplayers.
    [LuiCodFunction(0x009709c0)]
    public static int LUI_CoD_LuaCall_PartyGetMaxPlayerCount(uint L)
    {
        lui_t0_pushnumber(L, DvarInt("party_maxplayers"u8));
        return 1;
    }

    // Engine.PartyGetMaxLocalPlayerCount (00970a70) [I]: party_maxlocalplayers.
    [LuiCodFunction(0x00970a70)]
    public static int LUI_CoD_LuaCall_PartyGetMaxLocalPlayerCount(uint L)
    {
        lui_t0_pushnumber(L, DvarInt("party_maxlocalplayers"u8));
        return 1;
    }

    // Engine.PartySetMaxLocalPlayerCount (00970ad0) [I]: party_maxlocalplayers = arg 1.
    [LuiCodFunction(0x00970ad0)]
    public static int LUI_CoD_LuaCall_PartySetMaxLocalPlayerCount(uint L)
    {
        LuiCodParty.SetPartyMaxLocalPlayers(lui_t0_tointeger(L, 1));
        return 0;
    }

    // Engine.PartyIsWaiting (00970530) [I]: the lobby waits for players (lobby state 4).
    [LuiCodFunction(0x00970530)]
    public static int LUI_CoD_LuaCall_PartyIsWaiting(uint L)
    {
        uint party = LobbyUiParty();
        return PushBool(L, party != 0 && (M.U8(party + 0x9620) & 0xfc) == 4);
    }

    // Engine.PartyLockedIn (00970020) [I]: the match is about to begin (lobby state 0x10).
    [LuiCodFunction(0x00970020)]
    public static int LUI_CoD_LuaCall_PartyLockedIn(uint L)
    {
        uint party = LobbyUiParty();
        return PushBool(L, party != 0 && (M.U8(party + 0x9620) & 0xfc) == 0x10);
    }

    // Engine.PartyAreAllClientsACKed (009705f0) [I]: hostData.initialAckComplete (+0x955e).
    [LuiCodFunction(0x009705f0)]
    public static int LUI_CoD_LuaCall_PartyAreAllClientsACKed(uint L)
    {
        uint party = LobbyUiParty();
        return PushBool(L, party != 0 && M.U8(party + 0x955e) != 0);
    }

    // Engine.PartyHostFullyAwake (009706b0) [I]: we host the running party.
    [LuiCodFunction(0x009706b0)]
    public static int LUI_CoD_LuaCall_PartyHostFullyAwake(uint L)
    {
        uint party = LobbyUiParty();
        return PushBool(L, party != 0 && Party_AreWeHost(party));
    }

    // Engine.PartyHostSetUIEvent (009703c0) [I]: hostData.uiState (+0x9544) = arg 1 on the party we host (the value Engine.PartyGetHostUIState reads).
    [LuiCodFunction(0x009703c0)]
    public static int LUI_CoD_LuaCall_PartyHostSetUIEvent(uint L)
    {
        uint party = LobbyUiParty();
        if (party != 0 && Party_AreWeHost(party))
            M.W32(party + 0x9544, (uint)lui_t0_tointeger(L, 1));
        return 0;
    }

    // Engine.GetRankIconZM (00975a40) [I]: (rank, prestige) -> the rank icon material of CL_GetRankIcon (005d5040), nothing when there is none.
    [LuiCodFunction(0x00975a40)]
    public static int LUI_CoD_LuaCall_GetRankIconZM(uint L)
    {
        uint icon = CL_GetRankIcon_desc(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2));
        if (icon == 0)
            return 0;
        L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, icon));
        return 1;
    }

    // Engine.PartyMuteAll / PartyMuteAllButParty / PartyUnmuteAll (00970 5d0 / 00970780 / 009707c0): NOT RETAIL no-ops, the port has no voice.
    [LuiCodFunction(0x009705d0)]
    public static int LUI_CoD_LuaCall_PartyMuteAll(uint L) => 0;

    [LuiCodFunction(0x00970780)]
    public static int LUI_CoD_LuaCall_PartyMuteAllButParty(uint L) => 0;

    [LuiCodFunction(0x009707c0)]
    public static int LUI_CoD_LuaCall_PartyUnmuteAll(uint L) => 0;
}
