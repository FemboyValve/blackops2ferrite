using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.Lui;
using static T6.Content.LuiCod.LuiCod;

namespace T6.Content.LuiCod;

internal sealed class LuiCodScore
{
    public int ping, statusIcon, place, value, currentStreak;
    public readonly int[] columns = new int[5];
    public LuiCodScore Copy()
    {
        var result = new LuiCodScore { ping = ping, statusIcon = statusIcon, place = place, value = value, currentStreak = currentStreak };
        columns.CopyTo(result.columns, 0);
        return result;
    }
}

internal sealed partial class LuiCodClientInfo
{
    public int rank, prestige;
    public ulong xuid, leagueTeamID;
    public bool clanAbbrevEV;
    public int lastStandStartTime;          // clientInfo_t +0x53c (cg +0x69f9c for client 0)
    public int leagueDivisionID;            // +0x48
    public int leagueSubdivisionRank;       // +0x5c
    public LuiCodScore score = new();
    public uint hStatusIcon;
    public byte[] model = [];               // +0xe0 (char[64])
}

internal sealed partial class LuiCodMatchScoreBoard
{
    public int numAllies;
    public readonly LuiCodClientInfo[] rows = Enumerable.Range(0, 18).Select(_ => new LuiCodClientInfo()).ToArray();
    public readonly int[] clientNums = new int[18];
    readonly int[] byName = new int[18], byClientNum = new int[18];
    bool dirty;

    // Retail snapshot store: cg + 0x688f8 + 4 * place. The scoreboard
    // consumer starts at cg + 0x688fc, so observable row zero is place one.
    // The first sentinel terminates the walk; never replace the authoritative place with a locally sorted score.
    internal static void Update(LuiCodMatchScoreBoard board, LuiCodCgame cg, LuiCodSnapshotMessage message)
    {
        int[] order = Enumerable.Repeat(18, 18).ToArray();
        foreach (var client in message.clients)
        {
            // CG_CopyScoreFromClientState (0049a600) preserves the current score
            // during killcam; CG_SetNextSnap orders the hydrated clientInfo score,
            // not the incoming historical clientState score.
            int place = cg.clientinfo[client.clientIndex].score.place;
            if ((uint)place > 18)
                throw new InvalidDataException($"CG_SetNextSnap score place {place} is outside the retail placement range [0,18]");
            // Place zero writes the preceding field in retail and is excluded
            // from the eighteen rows the scoreboard walks.
            if (place != 0)
                order[place - 1] = client.clientIndex;
        }
        board.numClients = board.numAllies = 0;
        Array.Copy(cg.serverTeamScores, board.teamScores, 10);
        Array.Fill(board.leagueTeamIDs, -1L);
        if (message.matchState.image is { } image)
        {
            cg.serverVisibilityBits = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x34 + 0x24, 4));
            cg.Unsourced.Remove("cg.serverVisibilityBits");
            for (int i = 0; i < 5; ++i)
                board.scoreboardColumnTypes[i] = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x34 + 0x28 + 4 * i, 4));
        }
        int sourceRow = 0;
        Array.Clear(cg.teamPlayers);
        foreach (int slot in order)
        {
            if (slot == 18)
                break;
            var info = cg.clientinfo[slot];
            int row = sourceRow++;
            if (!info.infoValid)
            {
                board.rows[row].infoValid = false;
                continue;
            }
            ++board.numClients;
            ++cg.teamPlayers[info.team];
            board.clientNums[row] = slot;
            board.rows[row] = new LuiCodClientInfo
            {
                infoValid = true, name = info.name.ToArray(), clanAbbrev = info.clanAbbrev.ToArray(),
                team = info.team, rank = info.rank, prestige = info.prestige,
                xuid = info.xuid, leagueTeamID = info.leagueTeamID, clanAbbrevEV = info.clanAbbrevEV,
                score = info.score.Copy(),
            };
            if (info.team == 1)
                ++board.numAllies;
            long id = unchecked((long)info.leagueTeamID);
            board.leagueTeamIDs[info.team] = board.leagueTeamIDs[info.team] == -1 || board.leagueTeamIDs[info.team] == id ? id : 0;
        }
        board.dirty = true;
        cg.numScores = sourceRow;
    }

    // 005fb7a0; the two name/clientNum sorts share the retail dirty flag.
    internal int IndexForTeam(int index, int team, int sortMode)
    {
        if (sortMode is 1 or 2)
        {
            int[] sorted = sortMode == 1 ? byName : byClientNum;
            if (dirty)
            {
                for (int i = 0; i < numClients; ++i) sorted[i] = i;
                Array.Sort(sorted, 0, numClients, Comparer<int>.Create((a, b) => sortMode == 1
                    ? CRuntime.StrnICmp(rows[a].name, rows[b].name, int.MaxValue)
                    : unchecked(clientNums[a] - clientNums[b])));
                dirty = false;
            }
            int found = 0;
            for (int i = 0; i < numClients; ++i)
                if (rows[sorted[i]].team == team && found++ == index)
                    return sorted[i];
            return 0;
        }
        if (team == 10)
        {
            if (index < numAllies) team = 1;
            else index -= numAllies;
        }
        int remaining = index + 1;
        for (int i = 0; i < numClients; ++i)
            if ((rows[i].team == team || (team == 10 && rows[i].team != 1)) && --remaining == 0)
                return i;
        return numClients;
    }

    internal object Column(int row, int column)
    {
        var score = rows[row].score;
        int type = scoreboardColumnTypes[column];
        if (type == 12)
        {
            int killsIndex = Array.IndexOf(scoreboardColumnTypes, 3), deathsIndex = Array.IndexOf(scoreboardColumnTypes, 4);
            float deaths = deathsIndex < 0 ? -1 : score.columns[deathsIndex];
            if (deaths == 0) deaths = 1;
            float ratio = (float)(killsIndex < 0 ? -1 : score.columns[killsIndex]) / deaths;
            return ((double)ratio).ToString("F2", CultureInfo.InvariantCulture);
        }
        return type == 2 ? score.value : type == 17 ? unchecked(score.columns[column] * 10) : score.columns[column];
    }

    // 00479d50 passes char buffers to va("[%s]%s") / va("^7[^3%s^7]%s").
    // Treat each source buffer as a C string before composing the result.
    internal static byte[] FullGamertag(LuiCodClientInfo row)
    {
        static string Text(byte[] bytes)
        {
            int end = Array.IndexOf(bytes, (byte)0);
            return Encoding.Latin1.GetString(bytes, 0, end < 0 ? bytes.Length : end);
        }
        string name = Text(row.name), clan = Text(row.clanAbbrev);
        return Encoding.Latin1.GetBytes(clan.Length == 0 ? name : row.clanAbbrevEV ? $"^7[^3{clan}^7]{name}" : $"[{clan}]{name}");
    }
}

internal static partial class LuiCodFunctions
{
    static LuiCodMatchScoreBoard Board => LuiCodEngine.Current.matchScoreBoardData[LuiCodSeam.Com_LocalClients_GetPrimary()];
    static LuiCodClientInfo ScoreRow(uint L) => Board.rows[lui_t0_tointeger(L, 1)];
    [LuiCodFunction(0x0097a9d0)]
    public static int LUI_CoD_LuaCall_GetMatchScoreboardIndexAndClientNumForTeam(uint L)
    {
        int row = Board.IndexForTeam(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2), lui_t0_tointeger(L, 3));
        lui_t0_pushnumber(L, row);
        lui_t0_pushnumber(L, Board.clientNums[row]);
        return 2;
    }
    [LuiCodFunction(0x0097ab00)]
    public static int LUI_CoD_LuaCall_GetPrestigeForScoreboardIndex(uint L) { lui_t0_pushnumber(L, ScoreRow(L).prestige); return 1; }
    [LuiCodFunction(0x0097ac30)]
    public static int LUI_CoD_LuaCall_GetPingForScoreboardIndex(uint L) { lui_t0_pushnumber(L, ScoreRow(L).score.ping); return 1; }
    [LuiCodFunction(0x00980e70)]
    public static int LUI_CoD_LuaCall_GetFullGamertagForScoreboardIndex(uint L)
    {
        lui_t0_pushstring(L, LuiCStr.Copy(LuiCodMatchScoreBoard.FullGamertag(ScoreRow(L))));
        return 1;
    }
    [LuiCodFunction(0x0097ab60)]
    public static int LUI_CoD_LuaCall_GetScoreboardColumnForScoreboardIndex(uint L)
    {
        object value = Board.Column(lui_t0_tointeger(L, 1), lui_t0_tointeger(L, 2));
        if (value is string text) lui_t0_pushstring(L, LuiCStr.Copy(Encoding.ASCII.GetBytes(text)));
        else lui_t0_pushnumber(L, (int)value);
        return 1;
    }
    [LuiCodFunction(0x0097abd0)]
    public static int LUI_CoD_LuaCall_GetRankIconForScoreboardIndex(uint L)
    {
        var row = ScoreRow(L);
        uint icon = LuiCodParty.CL_GetRankIcon_desc(row.rank, row.prestige);
        if (icon == 0) return 0;
        L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, icon));
        return 1;
    }
    [LuiCodFunction(0x00980df0)]
    public static int LUI_CoD_LuaCall_GetRankForScoreboardIndex(uint L)
    {
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/ranktable.csv"u8));
        int row = table.LookupRowNumForValue(0, ScoreRow(L).rank.ToString(CultureInfo.InvariantCulture));
        lui_t0_pushstring(L, LuiCStr.Copy(row < 0 ? [] : table.GetColumnValueForRow(row, 14)));
        return 1;
    }
    [LuiCodFunction(0x00980d40)]
    public static int LUI_CoD_LuaCall_GetMatchScoreboardClientXuid(uint L)
    {
        int slot = lui_t0_tointeger(L, 1);
        uint session = LuiCodParty.g_lobbySession;
        if (!LuiCodParty.Session_IsUserRegistered(session, slot)) return 0;
        ulong xuid = M.U32(session + 0x68 + (uint)slot * 0x48) | ((ulong)M.U32(session + 0x6c + (uint)slot * 0x48) << 32);
        lui_t0_pushstring(L, LuiCStr.Copy(Encoding.ASCII.GetBytes(unchecked((long)xuid).ToString(CultureInfo.InvariantCulture))));
        return 1;
    }
    [LuiCodFunction(0x0097aaa0)]
    public static int LUI_CoD_LuaCall_GetStatusIconForClient(uint L)
    {
        uint icon = LuiCodEngine.Current.cgArray!.clientinfo[lui_t0_tointeger(L, 1)].hStatusIcon;
        if (icon == 0) return 0;
        L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, icon));
        return 1;
    }
    [LuiCodFunction(0x00972ec0)]
    public static int LUI_CoD_LuaCall_CloseScoreboard(uint L)
    {
        var engine = LuiCodEngine.Current;
        int slot = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(lui_t0_tointeger(L, 1));
        if (slot == -1 || (engine.keyCatchers & 8) == 0 || engine.currentMenuType is not (8 or 9 or 10)) return 0;
        (engine.ScoreboardClose ?? throw new InvalidOperationException("CG_ScoresUp client owner is absent"))(slot);
        return 1;
    }

    // 0097ac90 and 0057eec0: authored in-game player list, one table per source scoreboard row.
    [LuiCodFunction(0x0097ac90)]
    public static int LUI_CoD_LuaCall_GetInGamePlayerList(uint L)
    {
        uint third = lui_t0_arg(L, 3);
        bool byName = L_nargs(L) == 3 && third != 0 && (M.U32(third) & 0xf) == HKS_TBOOLEAN && M.U32(third + 4) != 0;
        uint first = lui_t0_arg(L, 1);
        int controller = first != 0 && lui_cod_isnumber_obj(L, first)
            ? lui_t0_tointeger(L, 1) : LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        int local = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        int team = lui_t0_tointeger(L, 2);
        if ((uint)team > 9) return 0;
        var engine = LuiCodEngine.Current;
        var board = engine.matchScoreBoardData[local];
        var cg = engine.cgArray!;
        int count = CG_GetMatchScoreboardClientCount_desc(local, team);
        hks_createtable(L, count, 0);
        for (int i = 0; i < count; ++i)
        {
            int rowIndex = board.IndexForTeam(i, team, byName ? 1 : 0);
            int clientNum = board.clientNums[rowIndex];
            var row = board.rows[rowIndex];
            var info = cg.clientinfo[clientNum];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 13);
            LUI_SetTableBool("isSelf"u8, clientNum == cg.clientNum, L);
            if (info.hStatusIcon != 0) SetMaterial("statusIcon"u8, info.hStatusIcon, L);
            LUI_SetTableBool("invalidPlayer"u8, clientNum != cg.clientNum && cg.clientEntities[clientNum].nextStateType is not (1 or 2), LUI_luaVM);
            if (info.score.currentStreak != 0) LUI_SetTableInt("currentStreak"u8, info.score.currentStreak, LUI_luaVM);
            var rankTable = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/ranktable.csv"u8));
            int rankRow = rankTable.LookupRowNumForValue(0, row.rank.ToString(CultureInfo.InvariantCulture));
            LUI_SetTableString("rank"u8, rankRow < 0 ? [] : rankTable.GetColumnValueForRow(rankRow, 14), LUI_luaVM);
            var plain = new LuiCodClientInfo { name = row.name, clanAbbrev = row.clanAbbrev }; // list payload has no Elite markup.
            LUI_SetTableString("playerName"u8, LuiCodMatchScoreBoard.FullGamertag(plain), LUI_luaVM);
            LUI_SetTableInt("playerScore"u8, row.score.value, LUI_luaVM);
            for (int column = 0; column < 5; ++column)
            {
                byte[] key = Encoding.ASCII.GetBytes($"scoreBoardColumn{column + 1}");
                object value = board.Column(rowIndex, column);
                if (value is string text) LUI_SetTableString(key, Encoding.ASCII.GetBytes(text), LUI_luaVM);
                else LUI_SetTableInt(key, (int)value, LUI_luaVM);
            }
            uint rankIcon = LuiCodParty.CL_GetRankIcon_desc(row.rank, row.prestige);
            if (rankIcon != 0) SetMaterial("rankIcon"u8, rankIcon, LUI_luaVM);
            LUI_SetTableString("teamName"u8, Encoding.ASCII.GetBytes(s_teamNames[team]), L);
            LUI_SetTableInt("clientNum"u8, clientNum, LUI_luaVM);
            LUI_SetTableInt("ping"u8, info.score.ping, L);
            hks_settable_idx(L, -3);
        }
        return 1;
    }

    static void SetMaterial(ReadOnlySpan<byte> key, uint material, uint L)
    {
        L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, material));
        hks_setfield(L, -2, key);
    }

    static ulong SessionScoreboardXuid(int slot)
    {
        uint session = LuiCodParty.g_lobbySession;
        if (!LuiCodParty.Session_IsUserRegistered(session, slot)) return 0;
        return M.U32(session + 0x68 + (uint)slot * 0x48) | ((ulong)M.U32(session + 0x6c + (uint)slot * 0x48) << 32);
    }

    [LuiCodFunction(0x0097a7c0)]
    public static int LUI_CoD_LuaCall_IsPlayerMuteToggled(uint L)
    {
        int controller = lui_t0_tointeger(L, 1), slot = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (!LuiCodParty.Session_IsUserRegistered(LuiCodParty.g_lobbySession, slot)) return 0;
        int value = LuiCod.CL_IsPlayerMuted_desc(controller, SessionScoreboardXuid(slot));
        if (value is not (0 or 4)) return 0;
        lui_t0_pushboolean(L, value == 4 ? 1 : 0);
        return 1;
    }

    [LuiCodFunction(0x0097a870)]
    public static int LUI_CoD_LuaCall_TogglePlayerMute(uint L)
    {
        int controller = lui_t0_tointeger(L, 1), slot = lui_t0_tointeger(L, 2);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        ulong xuid = SessionScoreboardXuid(slot);
        bool muted = LuiCodParty.Session_IsUserRegistered(LuiCodParty.g_lobbySession, slot) &&
            LuiCod.CL_IsPlayerMuted_desc(controller, xuid) != 0;
        LuiCod.Voice_SetMemberMuted(xuid, !muted);
        return 0;
    }
}

internal sealed partial class LuiCodCgame
{
    public int numScores;
    public ulong selectedGamerXuid;
    public readonly int[] teamPlayers = new int[10], bannerLines = new int[10];

    internal int ScoreboardTotalLines()
    {
        int count = numScores;
        if (teamPlayers[0] != 0) ++count;
        if (teamPlayers[2] != 0) ++count;
        if (teamPlayers[1] != 0) ++count;
        if (teamPlayers[9] == 0) return count;
        if (teamPlayers[2] != 0 && teamPlayers[1] != 0) return count + 1;
        return count + (teamPlayers[1] != 0 || teamPlayers[2] != 0 ? 2 : 1);
    }

    internal void ScoreboardNext()
    {
        ++selectedGamerIndex;
        foreach (int banner in bannerLines)
            if (selectedGamerIndex == banner) ++selectedGamerIndex;
        selectedGamerIndex = Math.Min(selectedGamerIndex, ScoreboardTotalLines());
    }

    internal void ScoreboardPrevious()
    {
        --selectedGamerIndex;
        bool single = (teamPlayers[1] == 0 && teamPlayers[2] != 0 && bannerLines[1] == 1) ||
            (teamPlayers[2] == 0 && teamPlayers[1] != 0 && bannerLines[2] == 1);
        for (int i = 0; i < 10; ++i)
            if (selectedGamerIndex == bannerLines[i])
            {
                if (i != 0) --selectedGamerIndex;
                if (i == 9 && single) --selectedGamerIndex;
            }
        selectedGamerIndex = Math.Max(selectedGamerIndex, single ? 3 : 2);
    }
}

internal sealed partial class LuiCodEngine
{
    public Action<int>? ScoreboardClose;
    public Action<int>? ScoreboardToggle;
}
