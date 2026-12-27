using System.Globalization;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;
using static T6.Content.Gsc.VarType;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Game;

// ============================================================================
// The server's per-client stats (an online public game): the stat path walk, the typed readers / writers over each client's own stats buffer
// (client_t + 0x40298 = ClientCac(slot).StatBuffer: the host's own client holds its live stats buffer, a remote client the buffer its stats
// uplink uploaded), the modification tracking and the "e" stats-change command that returns the changes to the owning client. All from the
// recomp (the shared server sources; t6mp has the same code under other addresses):
//   GScr_MoveToStatPath 005bdd10, SV_GetClientStat 00686730, SV_GetClient{UInt,Int,Int64,FixedPoint,String}Stat 006867f0..00686930,
//   SV_SetClientStat 006865f0, SV_CacheClientStatChange 00686550, SV_AddModifiedStats 0069e030 (+ ..WithinOffset 0069d4d0),
//   GScr_GetDStat 005bde10, GScr_GetDStatArrayCount 005bdff0, GScr_SetDStat 005be0f0, GScr_AddDStat 005c1560, GScr_AddStatFromState 005be3a0,
//   GetStatValueFromParams 005be530, GetUIntValue 005be360, SetStatFromState 005bef40, LiveStats_ShouldSetStats 007db290,
//   GScr_AddRankXPToPlayerEnt 005bfb40, GScr_GetXPScaled 005bfa00, GScr_RankUpCallback 005bec30, LiveStats_MoveToUnlockPath 007e4e50,
//   CL_BuildRankXPTable 004e8fd0 / CL_ParseUnlocks 004e8e60 / CL_GetMaxXP 004e9100, GScr_AddPlayerStatInternal 005c0900 (the stat value part).
// ============================================================================

internal sealed partial class T6ServerGame
{
    static LuiCodEngine StatsEngine => LuiCodEngine.Current;

    /// <summary>The value words of a stat add (statValue_t): an integer, or the bits of a float.</summary>
    readonly record struct StatAdd(uint Original, uint Current, int VarType);

    // ===== 007db290: LiveStats_ShouldSetStats =====
    // A Zombies session (0x10): not with game mode bit 5; then an online public game. Else the online public game test.
    bool LiveStats_ShouldSetStats()
    {
        uint sess = env_.SessionModeState();
        if ((sess & 0x10) != 0 && (env_.GameModeState() & 0x20) != 0)
            return false;
        return (sess & 4) != 0 && (sess & 8) == 0;
    }

    // ===== 00686550: SV_CacheClientStatChange(clientNum, searchState) =====
    // The bytes the state's element covers are marked in modifiedStatBytes and statsModified is set.
    void SV_CacheClientStatChange(int slot, in LuiCodDdlState state)
    {
        ClientCacInputs cac = clientCac_[slot];
        int bits = MemberSizeBits(state.member) / Math.Max(1, MemberArraySize(state.member));
        int first = state.absoluteOffset >> 3;
        int end = state.absoluteOffset + bits;
        int last = (end & 7) == 0 ? end >> 3 : (end >> 3) + 1;
        for (int i = first; i < last && (i >> 5) < cac.ModifiedStatBits.Length; ++i)
            cac.ModifiedStatBits[i >> 5] |= 1u << (i & 31);
        cac.StatsModified = true;
    }

    // ===== 00686730: SV_GetClientStat(clientNum, searchState, result) =====
    // A client below state 2, with no buffer or a state that is not ready for IO reads nothing.
    bool SV_GetClientStat(int slot, ref LuiCodDdlState state, ref LuiCodDdlValue value)
    {
        if (svs_clients[slot].state <= 1)
            return false;
        byte[] buffer = clientCac_[slot].StatBuffer;
        return buffer.Length != 0 && DDL_GetValue(ref state, ref value, buffer);
    }

    // 006867f0 / 00686840 / 006868e0 / 00686890 / 00686930: the typed readers: 0 (0.0, "") until the client's stats are all there.
    bool SV_ReadClientStat(int slot, ref LuiCodDdlState state, out LuiCodDdlValue value)
    {
        value = default;
        return clientCac_[slot].StatsLoaded && SV_GetClientStat(slot, ref state, ref value);
    }

    uint SV_GetClientUIntStat(int slot, LuiCodDdlState state) => SV_ReadClientStat(slot, ref state, out var v) ? v.w0 : 0;
    int SV_GetClientIntStat(int slot, LuiCodDdlState state) => (int)SV_GetClientUIntStat(slot, state);
    ulong SV_GetClientInt64Stat(int slot, LuiCodDdlState state) => SV_ReadClientStat(slot, ref state, out var v) ? (ulong)v.w1 << 32 | v.w0 : 0;
    float SV_GetClientFixedPointStat(int slot, LuiCodDdlState state)
        => SV_ReadClientStat(slot, ref state, out var v) ? BitConverter.UInt32BitsToSingle(v.w0) : 0f;
    byte[] SV_GetClientStringStat(int slot, LuiCodDdlState state) => SV_ReadClientStat(slot, ref state, out var v) ? v.stringValue.Bytes.ToArray() : [];

    // DDL_AreValuesEqual: the member's type decides which words count.
    static bool StatValuesEqual(int type, in LuiCodDdlValue a, in LuiCodDdlValue b) => type switch
    {
        4 => a.w0 == b.w0 && a.w1 == b.w1,
        DDL_STRING_TYPE => a.stringValue.Bytes.SequenceEqual(b.stringValue.Bytes),
        _ => a.w0 == b.w0,
    };

    // ===== 006865f0: SV_SetClientStat(clientNum, searchState, value) =====
    // Only once all the client's stats are here and the client is at least connected: an unchanged value is not written; a changed one is
    // written and cached for the client (SV_CacheClientStatChange).
    void SV_SetClientStat(int slot, LuiCodDdlState state, in LuiCodDdlValue value)
    {
        ClientCacInputs cac = clientCac_[slot];
        if (!cac.StatsLoaded || svs_clients[slot].state <= 1 || cac.StatBuffer.Length == 0)
            return;
        var current = default(LuiCodDdlValue);
        if (DDL_GetValue(ref state, ref current, cac.StatBuffer) && StatValuesEqual(MemberType(state.member), current, value))
            return;
        if (!DDL_SetValue(ref state, value, cac.StatBuffer))
            env_.Print(0x20, "DDL: Could not set stat. DDL set error.\n", 0);
        SV_CacheClientStatChange(slot, state);
    }

    static LuiCodDdlValue StatWords(uint w0, uint w1 = 0) => new() { w0 = w0, w1 = w1 };

    // ===== 005bdd10: GScr_MoveToStatPath(resultState, numParams) =====
    // At most 8 path parameters, each a string or an integer; each element is a DDL_Lookup_MoveTo from the stats root (the first) or the
    // state before. Every failure is a script error and 0.
    bool GScr_MoveToStatPath(out LuiCodDdlState result, int count)
    {
        result = default;
        if (count > 8)
        {
            GscVm.Scr_Error(inst, "get/setdstat: path is too deep.", false);
            return false;
        }
        LuiCodDdlState from = StatsEngine.g_statsRootState;
        for (int i = 0; i < count; ++i)
        {
            if (i >= inst.gScrVmPub.outparamcount)
            {
                GscVm.Scr_Error(inst, $"parameter {i + 1} does not exist", false);
                return false;
            }
            int type = GscVm.Scr_GetType(inst, (uint)i);
            if (type != VAR_STRING && type != VAR_INTEGER)
            {
                GscVm.Scr_Error(inst, "get/setdstat: Expected strings or integers only.", false);
                return false;
            }
            uint name = GscVm.Scr_GetConstString(inst, (uint)i);
            byte[] bytes = name == 0 ? [] : inst.sl.SL_ConvertToString(name).ToArray();
            var next = new LuiCodDdlState();
            if (name == 0 || !DDL_MoveToName(from, bytes, ref next))
            {
                GscVm.Scr_Error(inst, "MoveToStatPath could not build stat path.", false);
                return false;
            }
            from = next;
        }
        result = from;
        return true;
    }

    // ===== 005bde10: GScr_GetDStat / 005bdff0: GScr_GetDStatArrayCount =====
    void GScr_GetDStat(uint ent)
    {
        if ((env_.SessionModeState() & 2) != 0 || (env_.GameModeState() & 4) != 0)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        if (!GScr_MoveToStatPath(out LuiCodDdlState state, (int)inst.gScrVmPub.outparamcount))
        {
            GscVm.Scr_Error(inst, "getdstat: can't find stat path", false);
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        int slot = mem.I32(ent + GE.s_number);
        switch (MemberType(state.member))
        {
            case 0:
            case 1:
            case 2:
                GscVm.Scr_AddInt(inst, (int)SV_GetClientUIntStat(slot, state));
                return;
            case DDL_INT_TYPE:
                GscVm.Scr_AddInt(inst, SV_GetClientIntStat(slot, state));
                return;
            case 4:
                GscVm.Scr_AddString(inst, B(SV_GetClientInt64Stat(slot, state).ToString(CultureInfo.InvariantCulture)));
                return;
            case DDL_FLOAT_TYPE:
            case DDL_FIXEDPOINT_TYPE:
                GscVm.Scr_AddString(inst, B(((double)SV_GetClientFixedPointStat(slot, state)).ToString("F6", CultureInfo.InvariantCulture)));
                return;
            case DDL_STRING_TYPE:
                GscVm.Scr_AddString(inst, SV_GetClientStringStat(slot, state));
                return;
            default:
                GscVm.Scr_Error(inst, "getdstat: stat type undefined", false);
                GscVm.Scr_AddInt(inst, 0);
                return;
        }
    }

    void GScr_GetDStatArrayCount()
    {
        if ((env_.SessionModeState() & 2) == 0 && (env_.GameModeState() & 4) == 0
            && GScr_MoveToStatPath(out LuiCodDdlState state, (int)inst.gScrVmPub.outparamcount))
        {
            GscVm.Scr_AddInt(inst, MemberArraySize(state.member));
            return;
        }
        GscVm.Scr_AddInt(inst, 0);
    }

    // ===== 005be0f0: GScr_SetDStat(path..., value) =====
    void GScr_SetDStat(uint ent)
    {
        if (StatDvar("scr_disableSetDStat") || !LiveStats_ShouldSetStats())
            return;
        uint count = inst.gScrVmPub.outparamcount;
        if (!GScr_MoveToStatPath(out LuiCodDdlState state, (int)count - 1))
            return;
        string? error = null;
        int slot = mem.I32(ent + GE.s_number);
        uint index = count - 1;
        int valueType = GscVm.Scr_GetType(inst, index);
        if (state.member != 0 && MemberArraySize(state.member) > 1 && state.arrayIndex == -1)
            error = "setdstat: trying to set a non leaf member of the ddl";
        else if (valueType == VAR_STRING)
        {
            if (state.member == 0)
                error = "setdstat: Invalid state.";
            else if (MemberType(state.member) == 4)
            {
                long parsed = long.TryParse(Encoding.Latin1.GetString(GscVm.Scr_GetString(inst, index)).Trim(), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out long l) ? l : 0;
                SV_SetClientStat(slot, state, StatWords((uint)parsed, (uint)(parsed >> 32)));
            }
            else if (MemberType(state.member) == DDL_STRING_TYPE)
                SV_SetClientStat(slot, state, new LuiCodDdlValue { stringValue = LuiCStr.Copy(GscVm.Scr_GetString(inst, index)) });
            else
                error = "setdstat: member expects a string or 64 bit integer only. For regular integers, don't use quotes.";
        }
        else if (valueType == VAR_FLOAT)
        {
            if (state.member == 0)
                error = "setdstat: Invalid state.";
            else if (MemberType(state.member) is DDL_FLOAT_TYPE or DDL_FIXEDPOINT_TYPE)
                SV_SetClientStat(slot, state, StatWords(BitConverter.SingleToUInt32Bits((float)GscVm.Scr_GetFloat(inst, index))));
            else
                error = "setdstat: member does not accept float types.";
        }
        else if (valueType != VAR_INTEGER)
            error = "setdstat: Only string, float or integer values are acceptable.";
        else if (state.member == 0)
            error = "setdstat: Invalid state.";
        else if (MemberType(state.member) is >= 0 and <= DDL_INT_TYPE)
            SV_SetClientStat(slot, state, StatWords((uint)GscVm.Scr_GetInt(inst, index)));
        else
            error = "setdstat: member expects a string or a 64 bit integer. Pass the value in quotes.";
        if (error is not null)
            GscVm.Scr_Error(inst, error, false);
    }

    // ===== 005be530: GetStatValueFromParams(numParam) =====
    // The parameter (the last one for 0): a float (its bits) or an integer; else "addweaponstat: Expected floats or integers only.".
    bool GetStatValueFromParams(int numParam, out uint bits)
    {
        bits = 0;
        if (numParam == 0)
            numParam = (int)inst.gScrVmPub.outparamcount;
        uint index = (uint)(numParam - 1);
        if (index >= inst.gScrVmPub.outparamcount)
        {
            GscVm.Scr_Error(inst, $"parameter {numParam} does not exist", false);
            return false;
        }
        int type = GscVm.Scr_GetType(inst, index);
        if (type == VAR_FLOAT)
        {
            bits = BitConverter.SingleToUInt32Bits((float)GscVm.Scr_GetFloat(inst, index));
            return true;
        }
        if (type != VAR_INTEGER)
        {
            GscVm.Scr_Error(inst, "addweaponstat: Expected floats or integers only.", false);
            return false;
        }
        bits = (uint)GscVm.Scr_GetInt(inst, index);
        return true;
    }

    // ===== 005be360: GetUIntValue(original, add) =====
    // With the fixNegativeLosses dvar a negative add above the original gives 0.
    uint GetUIntValue(uint original, int add)
    {
        if (StatDvar("fixNegativeLosses") && add < 0 && original < (uint)Math.Abs((long)add))
            return 0;
        return unchecked(original + (uint)add);
    }

    // ===== 005be3a0: GScr_AddStatFromState(searchState, clientNum, addValue) =====
    // The unsigned types add through GetUIntValue, the integer type adds, the float types add the value's float bits (an integer parameter is
    // reinterpreted, as retail's union does). The result is {original, current, type}.
    StatAdd? AddStatFromState(int slot, LuiCodDdlState state, uint addBits)
    {
        if (state.member == 0)
            return null;
        if (MemberArraySize(state.member) > 1 && state.arrayIndex == -1)
        {
            GscVm.Scr_Error(inst, "AddWeaponStat: trying to set a non leaf member of the ddl", false);
            return null;
        }
        int type = MemberType(state.member);
        switch (type)
        {
            case 0:
            case 1:
            case 2:
            {
                uint original = SV_GetClientUIntStat(slot, state);
                uint current = GetUIntValue(original, (int)addBits);
                SV_SetClientStat(slot, state, StatWords(current));
                return new StatAdd(original, current, type);
            }
            case DDL_INT_TYPE:
            {
                uint original = SV_GetClientUIntStat(slot, state);
                uint current = unchecked(original + addBits);
                SV_SetClientStat(slot, state, StatWords(current));
                return new StatAdd(original, current, type);
            }
            case DDL_FLOAT_TYPE:
            case DDL_FIXEDPOINT_TYPE:
            {
                float original = SV_GetClientFixedPointStat(slot, state);
                float current = original + BitConverter.UInt32BitsToSingle(addBits);
                SV_SetClientStat(slot, state, StatWords(BitConverter.SingleToUInt32Bits(current)));
                return new StatAdd(BitConverter.SingleToUInt32Bits(original), BitConverter.SingleToUInt32Bits(current), type);
            }
            default:
                GscVm.Scr_Error(inst, "AddWeaponStat: stat type undefined", false);
                return null;
        }
    }

    // ===== 005c1560: GScr_AddDStat(path..., delta) =====
    void GScr_AddDStat(uint ent)
    {
        if (StatDvar("scr_disableSetDStat") || !LiveStats_ShouldSetStats())
            return;
        if (!GScr_MoveToStatPath(out LuiCodDdlState state, (int)inst.gScrVmPub.outparamcount - 1))
            return;
        if (!GetStatValueFromParams(0, out uint add))
            return;
        AddStatFromState(mem.I32(ent + GE.s_number), state, add);
    }

    // ===== 005bef40: SetStatFromState(clientNum, searchState, value) =====
    void SetStatFromState(int slot, LuiCodDdlState state, float value)
    {
        switch (MemberType(state.member))
        {
            case 0:
            case 1:
            case 2:
                SV_SetClientStat(slot, state, StatWords((uint)(int)MathF.Round(value, MidpointRounding.ToEven)));
                return;
            case DDL_INT_TYPE:
                SV_SetClientStat(slot, state, StatWords((uint)(int)value));
                return;
            case DDL_FLOAT_TYPE:
            case DDL_FIXEDPOINT_TYPE:
                SV_SetClientStat(slot, state, StatWords(BitConverter.SingleToUInt32Bits(value)));
                return;
            default:
                GscVm.Scr_Error(inst, "SetStatFromState: stat type undefined", false);
                return;
        }
    }

    // ===== 005bfa00: GScr_GetXPScaled(clientNum, add) =====
    // scr_xpscale (0 when the dvar is not there); at or above 1.0 and without a double XP group in common the add is unchanged. The double XP
    // group masks come from the Demonware double XP data (no such data here: no group in common). Else add * scale + 0.5, truncated.
    int GScr_GetXPScaled(int add)
    {
        float scale = Dvar("scr_xpscale") is null ? 0f : DvarFloat("scr_xpscale");
        if (scale >= 1f)
            return add;
        return (int)((float)add * scale + 0.5f);
    }

    // ===== rank table (CL_BuildRankXPTable 004e8fd0): per row the rank id (column 0), minxp (2), maxxp (7) and the unlock token counts (column 17) =====
    sealed class RankData
    {
        public int Rows;
        public readonly int[] RankId = new int[0x60], MinXp = new int[0x60], MaxXp = new int[0x60];
        public readonly byte[][] Unlocks = [.. Enumerable.Range(0, 0x60).Select(_ => new byte[0x14])];
        public int TopRow;
    }

    RankData? rankData_;

    RankData RankTable()
    {
        if (rankData_ is { } cached)
            return cached;
        var data = new RankData();
        T6.Content.Ui.T6StringTable table = env_.StringTable_GetAsset((env_.SessionModeState() & 0x10) != 0 ? "mp/rankTable_zm.csv" : "mp/rankTable.csv");
        data.TopRow = table.RowCount - 1;
        if (table.RowCount < 0x61)
        {
            data.Rows = table.RowCount;
            for (int row = 0; row < table.RowCount; ++row)
            {
                data.MinXp[row] = StatAtoi(table.GetColumnValueForRow(row, 2));
                data.MaxXp[row] = StatAtoi(table.GetColumnValueForRow(row, 7));
                data.RankId[row] = StatAtoi(table.GetColumnValueForRow(row, 0));
                ParseRankUnlocks(table.GetColumnValueForRow(row, 17), data.Unlocks[row]);
            }
        }
        return rankData_ = data;
    }

    // ===== 004e8e60: CL_ParseUnlocks(row, table, unlocks) =====
    // Column 17 is a list of "<unlock name> [count]": the name's index (BG_UnlockablesGetUnlockIndexFromName 0040c5a0: the names of
    // mp/unlockmapping.csv column 2) below 20 gets the count (1 when the count is missing or 0).
    void ParseRankUnlocks(byte[] text, byte[] unlocks)
    {
        string[] tokens = Encoding.Latin1.GetString(text).Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; ++i)
        {
            int index = UnlockIndexFromName(tokens[i]);
            if (index == -1 || index > 0x13)
                continue;
            byte count = 1;
            if (i + 1 < tokens.Length && StatAtoi(Encoding.Latin1.GetBytes(tokens[i + 1])) is var n && n != 0)
            {
                count = (byte)n;
                ++i;
            }
            unlocks[index] = count;
        }
    }

    int UnlockIndexFromName(string name)
    {
        T6.Content.Ui.T6StringTable table = env_.StringTable_GetAsset("mp/unlockmapping.csv");
        for (int i = 0; i < 0x14; ++i)
        {
            int row = table.LookupRowNumForValue(0, i.ToString(CultureInfo.InvariantCulture));
            if (row != -1 && string.Equals(table.GetColumnValueForRowText(row, 2), name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    // The row of a rank id: the search starts at index = rank and runs to 0x60 (an id before its own index is not found); -1 when not found.
    int RankRow(RankData data, int rank)
    {
        for (int i = Math.Max(rank, 0); i < 0x60; ++i)
            if (data.RankId[i] == rank)
                return i;
        return -1;
    }

    // ===== 004e9100: CL_GetMaxXP =====
    int CL_GetMaxXP()
    {
        RankData data = RankTable();
        T6.Content.Ui.T6StringTable table = env_.StringTable_GetAsset((env_.SessionModeState() & 0x10) != 0 ? "mp/rankTable_zm.csv" : "mp/rankTable.csv");
        return data.TopRow < 0 || data.TopRow >= table.RowCount ? 0 : StatAtoi(table.GetColumnValueForRow(data.TopRow, 7));
    }

    // ===== 005bfb40: GScr_AddRankXPToPlayerEnt(playerEnt, clientNum, xp) =====
    // The xp goes onto PlayerStatsList.RANKXP, capped by scr_rankXpCap and the table's maximum; crossing ranks adds each new rank's unlock tokens
    // (the "unlocks" stats), sets minxp / maxxp / rank, the client's session rank and runs the script's rank up callback (not in a league game).
    void GScr_AddRankXPToPlayerEnt(uint ent, int slot, int xp)
    {
        if (StatDvar("scr_disableSetDStat") || !LiveStats_ShouldSetStats())
            return;
        StatAdd? added = AddStatFromState(slot, StatsEngine.s_statsRankXPState, (uint)xp);
        if (added is not { } add)
            return;
        uint original = add.Original, current = add.Current;
        int cap = Dvar("scr_rankXpCap") is null ? 0 : DvarInt("scr_rankXpCap");
        cap = Math.Min(cap, CL_GetMaxXP());
        if ((int)current - cap > 0)
        {
            if (AddStatFromState(slot, StatsEngine.s_statsRankXPState, (uint)(-((int)current - cap))) is { } capped)
                current = capped.Current;
        }
        // BB_Print "mpxp": the black box telemetry line (no consumer here).
        int oldRank = LuiCodParty.CL_GetRankForXp_NotRetail((int)original);
        int newRank = LuiCodParty.CL_GetRankForXp_NotRetail((int)current);
        if (oldRank == newRank)
            return;
        RankData data = RankTable();
        int tokens = 0;
        if (oldRank < newRank)
        {
            for (int r = oldRank + 1; r <= newRank; ++r)
            {
                int row = r < 0x60 ? RankRow(data, r) : -1;
                if (row < 0)
                    continue;
                for (int token = 0; token < 0x14; ++token)
                {
                    byte count = data.Unlocks[row][token];
                    if (count == 0)
                        continue;
                    tokens += count;
                    var state = new LuiCodDdlState();
                    if (DDL_MoveToName(StatsEngine.s_statsUnlocksState, Encoding.ASCII.GetBytes(token.ToString(CultureInfo.InvariantCulture)), ref state))
                        AddStatFromState(slot, state, count);
                }
            }
        }
        int newRow = newRank < 0x60 ? RankRow(data, newRank) : -1;
        SetRankStat(slot, "minxp", newRow < 0 ? 0 : data.MinXp[newRow]);
        SetRankStat(slot, "maxxp", newRow < 0 ? 0 : data.MaxXp[newRow]);
        SetRankStat(slot, "rank", newRank);
        uint client = mem.U32(ent + GE.client);
        if ((uint)(newRank - 1) < 0x100)
            mem.I32(client + GCH.Rank) = newRank;
        if ((env_.GameModeState() & 0x40) == 0)
        {
            // 005bec30 GScr_RankUpCallback(playerEnt, rank, prestige, tokensAdded): CodeCallback_RankUp(rank, prestige, tokens) on the player.
            GscVm.Scr_AddInt(inst, tokens);
            GscVm.Scr_AddInt(inst, mem.I32(client + GCH.Prestige));
            GscVm.Scr_AddInt(inst, newRank);
            Scripts.ExecEntThreadAndFree(this, slot, g_scr_data.rankup_callback, 3);
        }
    }

    void SetRankStat(int slot, string name, int value)
    {
        var named = new LuiCodDdlState();
        var state = new LuiCodDdlState();
        if (!DDL_MoveToName(StatsEngine.s_statsPlayerStatsListState, Encoding.ASCII.GetBytes(name), ref named) || !DDL_MoveToName(named, "StatValue"u8, ref state))
        {
            GscVm.Scr_Error(inst, "GetStatValue: path not found.", false);
            return;
        }
        SetStatFromState(slot, state, value);
    }

    // ===== 005c9570: GScr_TrackWeaponFireNative(weapon, shots, hits, countPlayerStats) =====
    // Behind scr_disableStatTracking / LiveStats_ShouldSetStats: the weapon's shots and hits stats (GScr_AddWeaponStatInternal: the weapon stat
    // table and the weapon challenges, not ported yet), and with the last parameter set the player's total_shots, hits and misses.
    void TrackWeaponFireNative(uint ent)
    {
        int slot = mem.I32(ent + GE.s_number);
        int shots = GscVm.Scr_GetInt(inst, 1), hits = GscVm.Scr_GetInt(inst, 2), countPlayer = GscVm.Scr_GetInt(inst, 3);
        if (StatDvar("scr_disableStatTracking") || !LiveStats_ShouldSetStats())
            return;
        if (!GScr_GetWeaponStatIndex(0, out int item))
            return;
        string weapon = Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(GscVm.Scr_GetConstString(inst, 0)));
        GScr_AddWeaponStatInternal(ent, slot, item, weapon, "shots", (uint)shots, XpNameHash("shots"), -1);
        GScr_AddWeaponStatInternal(ent, slot, item, weapon, "hits", (uint)hits, XpNameHash("hits"), -1);
        if (countPlayer == 0)
            return;
        GScr_AddPlayerStatInternal(ent, slot, "total_shots", (uint)shots);
        GScr_AddPlayerStatInternal(ent, slot, "hits", (uint)hits);
        GScr_AddPlayerStatInternal(ent, slot, "misses", shots - hits < 1 ? 0u : (uint)(shots - hits));
    }

    // ===== 0069e030: SV_AddModifiedStats(clientNum) and 0069d4d0: SV_AddModifiedStatsWithinOffset =====
    // The modified bytes of the client's stats buffer (modifiedStatBytes, one bit per byte, scanned from statsSentIndex) are packed into one
    // 0x40 byte message as runs {short offset (big endian), byte count (up to 0x3d), the bytes} and sent as the reliable server command
    // "e <statsModified> y<YEnc>". A message that is full ends with statsSentIndex at the byte it stopped at (the next call resumes there and wraps);
    // a complete pass clears statsModified. NOT RETAIL: the signed stats hash command "f" that follows the last chunk (SV_StatSign_SetCheckSumForClient,
    // verified by Demonware) is not sent, and a chunk whose encoding does not fit (retail drops it after clearing the bits) keeps its bits set.
    void SV_AddModifiedStats(int slot)
    {
        ClientCacInputs cac = clientCac_[slot];
        if (!cac.StatsModified || cac.StatBuffer.Length == 0)
            return;
        const int MessageSize = 0x40, StatBytes = 0xc400;
        var message = new byte[MessageSize];
        int size = 0;
        var written = new List<(int Start, int Count)>();
        bool full = false;
        if (cac.StatsSentIndex > StatBytes - 1)
            cac.StatsSentIndex = 0;
        bool Modified(int i) => (cac.ModifiedStatBits[i >> 5] & 1u << (i & 31)) != 0;

        // The run [start, end] into the message; false when it did not all fit. The written bytes' bits are cleared.
        bool WriteRun(int start, ref int end)
        {
            int free = MessageSize - size;
            if (free < 4)
                return false;
            int wanted = end - start + 1;
            int room = free - 3;
            bool all = room >= wanted;
            if (!all)
            {
                end = start + free - 4;
                wanted = room;
            }
            message[size++] = (byte)(start >> 8);
            message[size++] = (byte)start;
            message[size++] = (byte)wanted;
            for (int i = start; i <= end; ++i)
            {
                message[size++] = cac.StatBuffer[i];
                cac.ModifiedStatBits[i >> 5] &= ~(1u << (i & 31));
            }
            written.Add((start, wanted));
            return all;
        }

        while (true)
        {
            bool running = false;
            int runStart = 0, last = 0, i = cac.StatsSentIndex;
            for (; i < StatBytes; ++i)
            {
                if (!Modified(i))
                {
                    if (running)
                    {
                        running = false;
                        if (!WriteRun(runStart, ref last))
                        {
                            full = true;
                            break;
                        }
                    }
                }
                else
                {
                    last = i;
                    if (running)
                    {
                        if (i - runStart == 0x3c)
                        {
                            running = false;
                            if (!WriteRun(runStart, ref last))
                            {
                                full = true;
                                break;
                            }
                        }
                    }
                    else
                    {
                        running = true;
                        runStart = i;
                    }
                }
            }
            if (!full && running && !WriteRun(runStart, ref last))
                full = true;
            if (full)
            {
                cac.StatsSentIndex = i;
                break;
            }
            if (cac.StatsSentIndex == 0)
            {
                cac.StatsModified = false;
                break;
            }
            cac.StatsSentIndex = 0;
        }
        string? encoded = size == 0 ? null : ComYEnc.Encode(message.AsSpan(0, size));
        if (encoded is null)
        {
            foreach (var (start, count) in written)
                for (int i = start; i < start + count; ++i)
                    cac.ModifiedStatBits[i >> 5] |= 1u << (i & 31);
            if (written.Count != 0)
                cac.StatsModified = true;
            return;
        }
        SV_SendServerCommand(svs_clients[slot], 1, $"e {(cac.StatsModified ? 1 : 0)} y{encoded}");
    }
}
