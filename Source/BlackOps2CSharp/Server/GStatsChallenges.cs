using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Game;

// ============================================================================
// The server's stat families and the challenge system over each client's own stats (an online public game), from the recomp:
//   GScr_AddPlayerStatInternal 005c0900, GScr_AddGameTypeStatInternal 005c0f40 / ...MoreInternal 005c0cd0, GScr_AddGroupStatInternal 005c18b0,
//   GScr_AddAttachmentStatInternal 005c1640, GScr_AddWeaponStatMoreInternal 005c1c50, GScr_AddChallengeStat 005be970, GScr_CallChallengeCallback
//   005beac0, FindNextCompletedChallenge 004e5640, CheckChallengeForStatValue 005be760, CheckPrerequisiteChallengeComplete 005be640,
//   IsChallengeCompleted 005be7a0, GScr_ChallengesEnabled 005c08b0, GScr_IsChallengeLocked 005c0880, SetStatAddValueToChallengeMax 005bea80,
//   GetPlayerStatValue 005bee40 / GetGameTypeStatValue 005beea0 / SetGameTypeStatValue 005bf060 / GetStatFromState 005bed70,
//   LiveStats_GetGameTypeString 007e4830, GScr_UpdateStatRatio 005c9... (source_part71). The challenge table is BgChallenges (T6Content).
// ============================================================================

internal sealed partial class T6ServerGame
{
    static BgChallenges Chal => StatsEngine.Challenges;

    // ===== 005c08b0: GScr_ChallengesEnabled =====
    bool GScr_ChallengesEnabled() => (env_.GameModeState() & 0x40) == 0 && !StatDvar("scr_disableChallenges");

    // The table is built once from the zones' milestone tables; without it no challenge can complete (logged once).
    bool ChallengeTableReady()
    {
        if (LuiCodChallenges.EnsureBuilt())
            return true;
        OnlineGap(0x005be760, "the challenge table did not build: no challenge can complete");
        return false;
    }

    int ClientRank(int slot) => mem.I32(mem.U32(T6GameMemory.Ent(slot) + GE.client) + GCH.Rank);
    int ClientPrestige(int slot) => mem.I32(mem.U32(T6GameMemory.Ent(slot) + GE.client) + GCH.Prestige);

    // ===== 005c0880: GScr_IsChallengeLocked(row, rank, pLevel): the row's unlock level / prestige not reached (or no row) =====
    bool IsChallengeLocked(int pos, int rank, int pLevel)
    {
        if (pos < 0)
            return true;
        BgChallenges.ChallengeRow row = Chal.RowAt(pos);
        return !(row.UnlockPLevel < pLevel || (pLevel == row.UnlockPLevel && row.UnlockLevel <= rank));
    }

    // ===== 004e5640: FindNextCompletedChallenge(row, nameHash, oldValue, currentValue, rank, pLevel, itemIndex) =====
    // From the row on, the rows of the same stat, type and group: the first one that is unlocked, does not exclude the item, was not reached by the
    // old value and is reached by the current one. The position, -1 for none.
    int FindNextCompletedChallenge(int pos, int nameHash, int oldValue, int currentValue, int rank, int pLevel, int item)
    {
        if (pos < 0 || Chal.RowAt(pos).MaxVal > (uint)currentValue)
            return -1;
        BgChallenges.ChallengeRow first = Chal.RowAt(pos);
        for (int p = pos; p < 0x400 && p < Chal.challengeCount; ++p)
        {
            BgChallenges.ChallengeRow row = p == pos ? first : Chal.RowAt(p);
            if (row.StatNameHash != nameHash || row.Type != first.Type || row.Group != first.Group)
                break;
            if ((row.UnlockPLevel < pLevel || (pLevel == row.UnlockPLevel && row.UnlockLevel <= rank))
                && (item == -1 || !row.IsExcluded(item)) && (uint)oldValue < row.MaxVal && row.MaxVal <= (uint)currentValue)
                return p;
        }
        return -1;
    }

    // ===== 005be760: CheckChallengeForStatValue(statValue, rank, pLevel, row, itemIndex) =====
    // Only unsigned and signed integer stats complete a challenge.
    int CheckChallengeForStatValue(StatAdd value, int rank, int pLevel, int pos, int item)
    {
        if (value.VarType != 2 && value.VarType != DDL_INT_TYPE)
            return -1;
        return FindNextCompletedChallenge(pos, pos < 0 ? 0 : Chal.RowAt(pos).StatNameHash, (int)value.Original, (int)value.Current, rank, pLevel, item);
    }

    // ===== 005bea80: SetStatAddValueToChallengeMax: the original value becomes the completed row's maximum (as a float for the float types) =====
    static StatAdd WithOriginalAtMax(StatAdd value, uint maxVal) => value.VarType switch
    {
        0 or 1 or 2 or DDL_INT_TYPE => value with { Original = maxVal },
        DDL_FLOAT_TYPE or DDL_FIXEDPOINT_TYPE => value with { Original = BitConverter.SingleToUInt32Bits((float)(int)maxVal) },
        _ => value,
    };

    // ===== 005be640: CheckPrerequisiteChallengeComplete(clientNum, itemIndex, row) =====
    // The row's prerequisite challenge must have reached its goal: its stat (statValue for a lifetime row, else challengeValue) on the path of THIS row's type.
    bool CheckPrerequisiteChallengeComplete(int slot, int item, int pos)
    {
        int prerequisite = Chal.Prerequisite(pos);
        if (prerequisite == 0 || prerequisite >= 0x400)
            return true;
        int prereqPos = Chal.PositionOfIndex(prerequisite);
        if (prereqPos == -1)
            return true;
        BgChallenges.ChallengeRow prereq = Chal.RowAt(prereqPos);
        byte[]? statName = Chal.CL_GetChallengeStatName(prereq, item);
        if (statName is null || statName.Length == 0 || statName[0] == 0)
            return true;
        byte[] type = prereq.IsLifeTime ? "statValue"u8.ToArray() : "challengeValue"u8.ToArray();
        var state = new LuiCodDdlState();
        bool found = Chal.RowAt(pos).Type switch
        {
            0 => LuiCodParty.LiveStats_MoveToPlayerStatPath(ref state, statName, type),
            1 => LuiCodParty.LiveStats_MoveToWeaponStatPath(ref state, item, statName, type),
            2 => LuiCodParty.LiveStats_MoveToGameTypeStatPath(ref state, statName, type, CurrentGameTypeIndex(false)),
            3 => LuiCodParty.LiveStats_MoveToGroupStatPath(ref state, item, statName, type),
            4 => LuiCodParty.LiveStats_MoveToAttachmentStatPath(ref state, item, statName, type),
            _ => false,
        };
        return !(found && SV_GetClientUIntStat(slot, state) < prereq.MaxVal);
    }

    // ===== 005be7a0: IsChallengeCompleted(clientNum, state, rank, pLevel, row, itemIndex) =====
    bool IsChallengeCompleted(int slot, LuiCodDdlState state, int rank, int pLevel, int pos, int item)
    {
        BgChallenges.ChallengeRow row = Chal.RowAt(pos);
        if (row.IsExpert)
            return false;
        uint value = SV_GetClientUIntStat(slot, state);
        return FindNextCompletedChallenge(pos, row.StatNameHash, (int)value, 0x7fffffff, rank, pLevel, item) == -1;
    }

    // ===== 005beac0: GScr_CallChallengeCallback(playerEnt, itemIndex, row) =====
    // The reward XP goes onto the player; a challenge that is not a mastery adds 1 to its own challenge stat (GScr_AddChallengeStat); then the script's
    // CodeCallback_ChallengeComplete(index, item, type, table, row, maxVal, rewardXP) runs on the player. Returns 1 + the weapon challenges that
    // completed through the stat add.
    int GScr_CallChallengeCallback(uint ent, int item, int pos)
    {
        BgChallenges.ChallengeRow row = Chal.RowAt(pos);
        int slot = mem.I32(ent + GE.s_number);
        int rewardXp = Chal.RewardXp(pos);
        int result = 1;
        if (rewardXp != 0)
            GScr_AddRankXPToPlayerEnt(ent, slot, GScr_GetXPScaled(rewardXp));
        if (!row.IsMastery)
            result = GScr_AddChallengeStat(ent, item, pos) + 1;
        GscVm.Scr_AddInt(inst, row.Index);
        GscVm.Scr_AddInt(inst, item);
        GscVm.Scr_AddInt(inst, row.Type);
        GscVm.Scr_AddInt(inst, row.TableNumber);
        GscVm.Scr_AddInt(inst, row.Row);
        GscVm.Scr_AddInt(inst, (int)row.MaxVal);
        GscVm.Scr_AddInt(inst, rewardXp);
        Scripts.ExecEntThreadAndFree(this, slot, g_scr_data.challenge_callback, 7);
        return result;
    }

    // ===== 005be970: GScr_AddChallengeStat(playerEnt, itemIndex, row) =====
    // The row's own challenge stat (challengeStatName) goes up by 1 in the stat family of its type.
    int GScr_AddChallengeStat(uint ent, int item, int pos)
    {
        BgChallenges.ChallengeRow row = Chal.RowAt(pos);
        if (row.ChallengeStatName is not { } name || name.Length == 0)
            return 0;
        int slot = mem.I32(ent + GE.s_number);
        string text = Encoding.Latin1.GetString(name.AsSpan(0, Array.IndexOf(name, (byte)0) is var n and >= 0 ? n : name.Length));
        int hash = XpNameHash(text);
        if (!Chal.SetGlobalStat(pos) && (byte)row.Type >= 5)
            return 0;
        switch (row.Type)
        {
            case 1:
                return GScr_AddWeaponStatMoreInternal(ent, slot, item, text, hash, 1, -1);
            case 2:
                GScr_AddGameTypeStatInternal(ent, slot, text, 1);
                return 0;
            case 3:
                GScr_AddGroupStatInternal(ent, slot, item, text, hash, 1);
                return 0;
            case 4:
                GScr_AddAttachmentStatInternal(ent, slot, item, text, hash, 1);
                return 0;
            default:
                GScr_AddPlayerStatInternal(ent, slot, text, 1);
                return 0;
        }
    }

    // The loop every stat family shares once its challenge value is added: each newly completed row (prerequisite met) runs the callback, the
    // original value moves to the row's maximum and the check repeats. Returns the callback results' sum.
    int CompleteChallenges(uint ent, int slot, StatAdd value, int rank, int pLevel, int rowPos, int matchItem, int prerequisiteItem, int callbackItem,
        bool onlyWhileSigned)
    {
        int total = 0;
        int next = CheckChallengeForStatValue(value, rank, pLevel, rowPos, matchItem);
        while (next >= 0 && CheckPrerequisiteChallengeComplete(slot, prerequisiteItem, next))
        {
            total += GScr_CallChallengeCallback(ent, callbackItem, next);
            value = WithOriginalAtMax(value, Chal.RowAt(next).MaxVal);
            if (onlyWhileSigned && value.VarType != 2 && value.VarType != DDL_INT_TYPE)
                break;
            next = CheckChallengeForStatValue(value, rank, pLevel, rowPos, matchItem);
        }
        return total;
    }

    // ===== 005c0900: GScr_AddPlayerStatInternal(playerEnt, clientNum, statName, addValue) =====
    // PlayerStatsList.<name>.StatValue gets the add; the "lifetime_<name>" challenge rows then check the old / new value; with challenges enabled the
    // <name> challenge rows count in ChallengeValue.
    void GScr_AddPlayerStatInternal(uint ent, int slot, string statName, uint addBits)
    {
        var named = new LuiCodDdlState();
        var value = new LuiCodDdlState();
        if (!DDL_MoveToName(StatsEngine.s_statsPlayerStatsListState, Encoding.Latin1.GetBytes(statName), ref named) || !DDL_MoveToName(named, "StatValue"u8, ref value))
        {
            GscVm.Scr_Error(inst, "AddPlayerStat: path not found.", false);
            return;
        }
        if (AddStatFromState(slot, value, addBits) is not { } added)
            return;
        if (!ChallengeTableReady())
            return;
        int rank = ClientRank(slot), pLevel = ClientPrestige(slot);
        int hash = XpNameHash(statName);
        int lifetime = Chal.CL_FindFirstChallengeRow(0, XpNameHash("lifetime_" + statName), -1);
        if (lifetime >= 0 && !IsChallengeLocked(lifetime, rank, pLevel) && (added.VarType == 2 || added.VarType == DDL_INT_TYPE))
        {
            StatAdd walking = added;
            int next = FindNextCompletedChallenge(lifetime, Chal.RowAt(lifetime).StatNameHash, (int)walking.Original, (int)walking.Current, rank, pLevel, -1);
            while (next >= 0)
            {
                GScr_CallChallengeCallback(ent, 0, next);
                walking = WithOriginalAtMax(walking, Chal.RowAt(next).MaxVal);
                if (walking.VarType != 2 && walking.VarType != DDL_INT_TYPE)
                    break;
                next = FindNextCompletedChallenge(lifetime, Chal.RowAt(lifetime).StatNameHash, (int)walking.Original, (int)walking.Current, rank, pLevel, -1);
            }
        }
        if (!GScr_ChallengesEnabled())
            return;
        int pos = Chal.CL_FindFirstChallengeRow(0, hash, -1);
        if (pos < 0 || IsChallengeLocked(pos, rank, pLevel) || !CheckPrerequisiteChallengeComplete(slot, -1, pos))
            return;
        var challengeValue = new LuiCodDdlState();
        if (!DDL_MoveToName(named, "ChallengeValue"u8, ref challengeValue))
            return;
        if (IsChallengeCompleted(slot, challengeValue, rank, pLevel, pos, -1))
            return;
        if (AddStatFromState(slot, challengeValue, addBits) is not { } counted)
            return;
        CompleteChallenges(ent, slot, counted, rank, pLevel, pos, -1, -1, 0, false);
    }

    // ===== 007e4830: LiveStats_GetGameTypeString =====
    // Zombies: the gametype; else "hc" + the gametype when the gametype settings are hardcore (setting 7).
    string GameTypeString()
    {
        string gametype = Encoding.Latin1.GetString(DvarString("g_gametype")).TrimEnd('\0');
        if ((env_.SessionModeState() & 0x10) != 0)
            return gametype;
        return (StatsEngine.GametypeSettings.Com_GametypeSettings_GetSettingUInt(7) != 0 ? "hc" : "") + gametype;
    }

    // The game type table index of the current gametype (the table's refHash row), or of its hardcore variant (index + 0x20); -1 for none.
    int CurrentGameTypeIndex(bool hardcore)
    {
        string gametype = Encoding.Latin1.GetString(DvarString("g_gametype")).TrimEnd('\0');
        return Chal.LiveStats_GetGameTypeIndexFromName_desc(Encoding.Latin1.GetBytes(hardcore ? "hc" + gametype : gametype), false);
    }

    // ===== 005c0f40: GScr_AddGameTypeStatInternal(playerEnt, clientNum, statNameInput, addValue) =====
    // Not Zombies: the current gametype's row (and, in a hardcore game, its hardcore row) of PlayerStatsByGametype gets the stat. Zombies: the
    // gametype string's own stat.
    void GScr_AddGameTypeStatInternal(uint ent, int slot, string statName, uint addBits)
    {
        byte[] input = Encoding.Latin1.GetBytes(statName);
        if ((env_.SessionModeState() & 0x10) == 0)
        {
            int index = CurrentGameTypeIndex(false);
            if (index == -1)
                return;
            AddGameTypeStatFor(ent, slot, input, addBits, index);
            if (StatsEngine.GametypeSettings.Com_GametypeSettings_GetSettingUInt(7) != 0 && CurrentGameTypeIndex(true) is var hc && hc != -1)
                AddGameTypeStatFor(ent, slot, input, addBits, hc);
            return;
        }
        var state = new LuiCodDdlState();
        if (!DDL_MoveTo(StatsEngine.s_statsPlayerStatsByGametypeState, ref state, Encoding.Latin1.GetBytes(GameTypeString()), input, "StatValue"u8.ToArray()))
        {
            GscVm.Scr_Error(inst, "AddPlayerStatWithGameType: path not found.", false);
            return;
        }
        AddStatFromState(slot, state, addBits);
    }

    void AddGameTypeStatFor(uint ent, int slot, byte[] statNameInput, uint addBits, int gameTypeIndex)
    {
        byte[]? mapped = Chal.StatNameForGameType(statNameInput, gameTypeIndex);
        var stat = new LuiCodDdlState();
        if (mapped is null || !LuiCodParty.LiveStats_MoveToGameTypeStatPath(ref stat, mapped, null, gameTypeIndex))
            return;
        GScr_AddGameTypeStatMoreInternal(ent, slot, statNameInput, addBits, stat, gameTypeIndex);
    }

    // ===== 005c0cd0: GScr_AddGameTypeStatMoreInternal =====
    void GScr_AddGameTypeStatMoreInternal(uint ent, int slot, byte[] statNameInput, uint addBits, LuiCodDdlState stat, int gameTypeIndex)
    {
        var value = new LuiCodDdlState();
        if (!DDL_MoveToName(stat, "StatValue"u8, ref value))
        {
            GscVm.Scr_Error(inst, "AddPlayerStatWithGameType: path not found.", false);
            return;
        }
        AddStatFromState(slot, value, addBits);
        if (!GScr_ChallengesEnabled() || !ChallengeTableReady())
            return;
        int rank = ClientRank(slot), pLevel = ClientPrestige(slot);
        int matchItem = (env_.SessionModeState() & 0x10) != 0 ? -1 : gameTypeIndex;
        int pos = Chal.CL_FindFirstChallengeRow(2, XpNameHash(Encoding.Latin1.GetString(statNameInput)), matchItem);
        if (pos < 0 || IsChallengeLocked(pos, rank, pLevel) || !CheckPrerequisiteChallengeComplete(slot, -1, pos))
            return;
        var challengeValue = new LuiCodDdlState();
        if (!DDL_MoveToName(stat, "ChallengeValue"u8, ref challengeValue))
        {
            GscVm.Scr_Error(inst, "AddPlayerStatWithGameMode: path not found.", false);
            return;
        }
        if (IsChallengeCompleted(slot, challengeValue, rank, pLevel, pos, gameTypeIndex))
            return;
        if (AddStatFromState(slot, challengeValue, addBits) is not { } counted)
            return;
        CompleteChallenges(ent, slot, counted, rank, pLevel, pos, matchItem, -1, 0, false);
    }

    // ===== 005c18b0: GScr_AddGroupStatInternal(playerEnt, clientNum, groupIndex, statNameInput, statNameHash, addValue) =====
    void GScr_AddGroupStatInternal(uint ent, int slot, int group, string statName, int hash, uint addBits)
    {
        byte[]? mapped = Chal.StatNameForGroup(Encoding.Latin1.GetBytes(statName), group);
        var state = new LuiCodDdlState();
        if (mapped is null || mapped.Length == 0 || mapped[0] == 0 || !LuiCodParty.LiveStats_MoveToGroupStatPath(ref state, group, mapped, "statValue"u8.ToArray()))
            return;
        if (AddStatFromState(slot, state, addBits) is not { } added || !ChallengeTableReady())
            return;
        int rank = ClientRank(slot), pLevel = ClientPrestige(slot);
        int lifetime = Chal.CL_FindFirstChallengeRow(3, XpNameHash("lifetime_" + statName), group);
        if (lifetime >= 0 && !IsChallengeLocked(lifetime, rank, pLevel))
        {
            StatAdd walking = added;
            int next = CheckChallengeForStatValue(walking, rank, pLevel, lifetime, group);
            while (next >= 0)
            {
                GScr_CallChallengeCallback(ent, 0, next);
                walking = WithOriginalAtMax(walking, Chal.RowAt(next).MaxVal);
                if (walking.VarType != 2 && walking.VarType != DDL_INT_TYPE)
                    break;
                next = FindNextCompletedChallenge(lifetime, Chal.RowAt(lifetime).StatNameHash, (int)walking.Original, (int)walking.Current, rank, pLevel, group);
            }
        }
        if (!GScr_ChallengesEnabled())
            return;
        int pos = Chal.CL_FindFirstChallengeRow(3, hash, group);
        if (IsChallengeLocked(pos, rank, pLevel) || !CheckPrerequisiteChallengeComplete(slot, group, pos))
            return;
        var challengeValue = new LuiCodDdlState();
        if (!LuiCodParty.LiveStats_MoveToGroupStatPath(ref challengeValue, group, mapped, "challengeValue"u8.ToArray())
            || IsChallengeCompleted(slot, challengeValue, rank, pLevel, pos, group))
            return;
        if (AddStatFromState(slot, challengeValue, addBits) is not { } counted)
            return;
        CompleteChallenges(ent, slot, counted, rank, pLevel, pos, group, group, group, false);
    }

    // ===== 005c1640: GScr_AddAttachmentStatInternal(playerEnt, clientNum, attachmentNum, statNameInput, statNameHash, addValue) =====
    void GScr_AddAttachmentStatInternal(uint ent, int slot, int attachment, string statName, int hash, uint addBits)
    {
        byte[]? mapped = Chal.StatNameForAttachment(Encoding.Latin1.GetBytes(statName), attachment);
        if (mapped is null || mapped.Length == 0 || mapped[0] == 0)
            return;
        int rank = ClientRank(slot), pLevel = ClientPrestige(slot);
        var state = new LuiCodDdlState();
        if (LuiCodParty.LiveStats_MoveToAttachmentStatPath(ref state, attachment, mapped, "statValue"u8.ToArray()))
            AddStatFromState(slot, state, addBits);
        if (!GScr_ChallengesEnabled() || !ChallengeTableReady())
            return;
        int pos = Chal.CL_FindFirstChallengeRow(4, hash, attachment);
        if (pos < 0 || IsChallengeLocked(pos, rank, pLevel) || !CheckPrerequisiteChallengeComplete(slot, attachment, pos))
            return;
        var challengeValue = new LuiCodDdlState();
        if (!LuiCodParty.LiveStats_MoveToAttachmentStatPath(ref challengeValue, attachment, mapped, "challengeValue"u8.ToArray())
            || IsChallengeCompleted(slot, challengeValue, rank, pLevel, pos, attachment))
            return;
        if (AddStatFromState(slot, challengeValue, addBits) is not { } counted)
            return;
        CompleteChallenges(ent, slot, counted, rank, pLevel, pos, attachment, attachment, attachment, false);
    }

    // ===== 005c1c50: GScr_AddWeaponStatMoreInternal(playerEnt, clientNum, weaponStatIndex, statNameInput, statNameHash, addValue, challengeRow) =====
    // The weapon's own stat (ItemStats.<item>.stats.<name>.statValue), its challenge rows (a row given by the caller, else the weapon rows of the item's
    // group) counting in challengeValue, and for an item of the base game (no DLC pack) the item group's stat. Returns the challenge callbacks' sum.
    int GScr_AddWeaponStatMoreInternal(uint ent, int slot, int item, string statNameInput, int hash, uint addBits, int givenRow)
    {
        int rank = ClientRank(slot), pLevel = ClientPrestige(slot);
        BgUnlockables items = StatsEngine.Unlockables;
        int info = (uint)item < BgUnlockables.MAX_ITEMS ? items.BG_UnlockablesGetItemInfo(item, 0x005c1c50) : -1;
        int group = info < 0 ? -1 : items.I32(info + BgUnlockables.item_group);
        byte[]? mapped = Chal.StatNameForWeapon(Encoding.Latin1.GetBytes(statNameInput), item);
        int total = 0;
        if (mapped is null)
            return 0;
        var state = new LuiCodDdlState();
        if (LuiCodParty.LiveStats_MoveToWeaponStatPath(ref state, item, mapped, "statValue"u8.ToArray()))
            AddStatFromState(slot, state, addBits);
        if (!GScr_ChallengesEnabled() || group == -1 || !ChallengeTableReady())
            return 0;
        int pos = givenRow >= 0 ? givenRow : Chal.CL_FindFirstWeaponChallengeRow(hash, item);
        var challengeValue = new LuiCodDdlState();
        if (pos >= 0 && !IsChallengeLocked(pos, rank, pLevel) && CheckPrerequisiteChallengeComplete(slot, item, pos)
            && LuiCodParty.LiveStats_MoveToWeaponStatPath(ref challengeValue, item, mapped, "challengeValue"u8.ToArray())
            && !IsChallengeCompleted(slot, challengeValue, rank, pLevel, pos, item)
            && AddStatFromState(slot, challengeValue, addBits) is { } counted)
            total = CompleteChallenges(ent, slot, counted, rank, pLevel, pos, item, item, item, false);
        if (ItemContentPack(item) == 0)
            GScr_AddGroupStatInternal(ent, slot, group, statNameInput, hash, addBits);
        return total;
    }

    // ===== GetStatFromState 005bed70 / GetPlayerStatValue 005bee40 / GetGameTypeStatValue 005beea0 and their setters =====
    float GetStatFromState(int slot, LuiCodDdlState state)
    {
        switch (MemberType(state.member))
        {
            case 0:
            case 1:
            case 2:
                return SV_GetClientUIntStat(slot, state);
            case DDL_INT_TYPE:
                return SV_GetClientIntStat(slot, state);
            case DDL_FLOAT_TYPE:
            case DDL_FIXEDPOINT_TYPE:
                return SV_GetClientFixedPointStat(slot, state);
            default:
                GscVm.Scr_Error(inst, "GetStatValue: stat type undefined", false);
                return 0;
        }
    }

    float GetPlayerStatValue(int slot, string name)
    {
        var named = new LuiCodDdlState();
        var value = new LuiCodDdlState();
        if (!DDL_MoveToName(StatsEngine.s_statsPlayerStatsListState, Encoding.Latin1.GetBytes(name), ref named) || !DDL_MoveToName(named, "StatValue"u8, ref value))
        {
            GscVm.Scr_Error(inst, "GetStatValue: path not found.", false);
            return 0;
        }
        return GetStatFromState(slot, value);
    }

    void SetPlayerStatValue(int slot, string name, float v)
    {
        var named = new LuiCodDdlState();
        var value = new LuiCodDdlState();
        if (!DDL_MoveToName(StatsEngine.s_statsPlayerStatsListState, Encoding.Latin1.GetBytes(name), ref named) || !DDL_MoveToName(named, "StatValue"u8, ref value))
        {
            GscVm.Scr_Error(inst, "GetStatValue: path not found.", false);
            return;
        }
        SetStatFromState(slot, value, v);
    }

    bool GameTypeStatState(string name, out LuiCodDdlState state)
    {
        state = new LuiCodDdlState();
        return DDL_MoveTo(StatsEngine.s_statsPlayerStatsByGametypeState, ref state, Encoding.Latin1.GetBytes(GameTypeString()), Encoding.Latin1.GetBytes(name), "StatValue"u8.ToArray());
    }

    float GetGameTypeStatValue(int slot, string name)
    {
        if (!GameTypeStatState(name, out LuiCodDdlState state))
        {
            GscVm.Scr_Error(inst, "GetGameTypeStatValue: path not found.", false);
            return 0;
        }
        return GetStatFromState(slot, state);
    }

    void SetGameTypeStatValue(int slot, string name, float v)
    {
        if (!GameTypeStatState(name, out LuiCodDdlState state))
        {
            GscVm.Scr_Error(inst, "GetStatValue: path not found.", false);
            return;
        }
        SetStatFromState(slot, state, v);
    }

    // ===== gun XP: 005bfaa0 GScr_GetGunXPScaled, 007e4bf0 LiveStats_MoveToWeaponXPPath, 00857fb0 BG_UnlockablesGetGunLevelRowForChallenge,
    // 005be600 CheckWeaponChallengeForStatValue, 005bebc0 GScr_CallGunChallengeCallback, 005bff00 GScr_CheckWeaponMastery =====

    int GScr_GetGunXPScaled(int xp)
    {
        float scale = Dvar("scr_gunxpscale") is null ? 0f : DvarFloat("scr_gunxpscale");
        return scale >= 1f ? xp : (int)((float)xp * scale + 0.5f);
    }

    // A gun level row is the byte offset of an 8 byte record in the unlockable items block: +0 targetXP, +2 rewardXP, +4 attachment, +5 rank id,
    // +6 item index. The first row of an item whose targetXP is above the XP; -1 for none.
    int GunLevelRowForChallenge(int item, int currentXp)
    {
        BgUnlockables items = StatsEngine.Unlockables;
        int info = (uint)item < BgUnlockables.MAX_ITEMS ? items.BG_UnlockablesGetItemInfo(item, 0x00857fb0) : -1;
        if (info < 0)
            return -1;
        uint first = (uint)items.I32(info + BgUnlockables.item_firstGunLevelRow);
        if (first == 0)
            return -1;
        for (int row = (int)(first - BgUnlockables.s_unlockableItemsAddress); items.U8(row + 6) == item; row += 8)
        {
            if (currentXp < items.U16(row))
                return row;
        }
        return -1;
    }

    // CheckWeaponChallengeForStatValue: only integer stats; the row of the original XP once the current XP reaches its target.
    int CheckWeaponChallengeForStatValue(int item, StatAdd value)
    {
        if (value.VarType != 2 && value.VarType != DDL_INT_TYPE)
            return -1;
        int row = GunLevelRowForChallenge(item, (int)value.Original);
        return row >= 0 && (int)value.Current - StatsEngine.Unlockables.U16(row) >= 0 ? row : -1;
    }

    // ===== GScr_AddRankXP's gun XP arm: the weapon's XP, its gun level rewards and the weapon's mastery =====
    void AddGunXp(uint ent, int slot, int baseXp, int item, uint paramCount)
    {
        if (paramCount <= 1 || item == -1 || IsItemLockedForChallenge(slot, item))
            return;
        BgUnlockables items = StatsEngine.Unlockables;
        int info = (uint)item < BgUnlockables.MAX_ITEMS ? items.BG_UnlockablesGetItemInfo(item, 0x005bfff0) : -1;
        if (info < 0 || items.I32(info + BgUnlockables.item_group) == -1)
            return;
        var state = new LuiCodDdlState();
        bool zombies = (env_.SessionModeState() & 0x10) != 0;
        byte[] itemText = Encoding.ASCII.GetBytes(item.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (zombies
            ? !DDL_MoveTo(StatsEngine.s_statsItemStatsState, ref state, itemText, "itemStatsByGameTypeGroup"u8.ToArray(),
                Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(DvarString("ui_zm_gamemodegroup")).TrimEnd('\0')), "xp"u8.ToArray())
            : !DDL_MoveTo(StatsEngine.s_statsItemStatsState, ref state, itemText, "xp"u8.ToArray()))
            return;
        if (AddStatFromState(slot, state, (uint)GScr_GetGunXPScaled(baseXp)) is not { } added)
            return;
        // MatchRecord_WriteItemStats / BB_Print "mpweaponxp": telemetry.
        int rank = ClientRank(slot);
        int levelRow = CheckWeaponChallengeForStatValue(item, added);
        if (levelRow < 0)
            return;
        while (levelRow >= 0)
        {
            int rewardXp = items.U16(levelRow + 2), attachment = items.U8(levelRow + 4), rankId = items.U8(levelRow + 5);
            if (rewardXp != 0)
                GScr_AddRankXPToPlayerEnt(ent, slot, GScr_GetXPScaled(rewardXp));
            // 005bebc0 GScr_CallGunChallengeCallback: CodeCallback_GunChallengeComplete(rankID, item, attachment, rewardXP)
            GscVm.Scr_AddInt(inst, rankId);
            GscVm.Scr_AddInt(inst, item);
            GscVm.Scr_AddInt(inst, attachment);
            GscVm.Scr_AddInt(inst, rewardXp);
            Scripts.ExecEntThreadAndFree(this, slot, g_scr_data.gunchallenge_callback, 4);
            if (attachment != 0 && item < 0x40)
                clientCac_[slot].UnlockedAttachments[item] |= 1u << attachment;
            added = WithOriginalAtMax(added, (uint)items.U16(levelRow));
            levelRow = CheckWeaponChallengeForStatValue(item, added);
        }
        if (!LuiCodParty.BG_UnlockablesIsMaxLevelFromBuffer_NotRetail(clientCac_[slot].StatBuffer, item) || !ChallengeTableReady())
            return;
        int maxLevelHash = XpNameHash("maxLevel");
        int pos = Chal.CL_FindFirstWeaponChallengeRow(maxLevelHash, item);
        if (pos < 0)
            return;
        pos = FindNextCompletedChallenge(pos, Chal.RowAt(pos).StatNameHash, 0, 0x7fffffff, rank, rank, item);
        if (pos < 0)
            return;
        GScr_CallChallengeCallback(ent, item, pos);
        GScr_CheckWeaponMastery(ent, slot, item);
    }

    // ===== 005bff00: GScr_CheckWeaponMastery(playerEnt, clientNum, itemIndex) =====
    void GScr_CheckWeaponMastery(uint ent, int slot, int item)
    {
        if (!ChallengeTableReady())
            return;
        int pos = Chal.CL_FindFirstWeaponChallengeRow(XpNameHash("mastery"), item);
        if (pos < 0)
            return;
        int rank = ClientRank(slot);
        pos = FindNextCompletedChallenge(pos, Chal.RowAt(pos).StatNameHash, 0, 0x7fffffff, rank, rank, item);
        if (pos < 0)
            return;
        BgChallenges.ChallengeRow row = Chal.RowAt(pos);
        var state = new LuiCodDdlState();
        if (row.ChallengeStatName is not { } name || !LuiCodParty.LiveStats_MoveToWeaponStatPath(ref state, item, name, "challengeValue"u8.ToArray()))
            return;
        if (SV_GetClientUIntStat(slot, state) >= row.MaxVal && LuiCodParty.BG_UnlockablesIsMaxLevelFromBuffer_NotRetail(clientCac_[slot].StatBuffer, item))
            GScr_CallChallengeCallback(ent, item, pos);
    }

    // ===== 005bf2d0: GScr_GetWeaponStatIndex(paramIndex) =====
    // A string parameter is a weapon name (G_GetBaseWeaponItemIndex 0062d3c0; -1 is "addweaponstat: invalid weapon %s passed."); anything else is
    // "addweaponstat: Expected strings or integers only.". Returns false after a script error.
    bool GScr_GetWeaponStatIndex(int index, out int item)
    {
        item = 0;
        if ((uint)index >= inst.gScrVmPub.outparamcount)
        {
            GscVm.Scr_Error(inst, $"parameter {index + 1} does not exist", false);
            return false;
        }
        if (GscVm.Scr_GetType(inst, (uint)index) == T6.Content.Gsc.VarType.VAR_STRING)
        {
            string weapon = S(GscVm.Scr_GetString(inst, (uint)index));
            item = BaseWeaponItemIndex(weapon);
            if (item != -1)
                return true;
            GscVm.Scr_Error(inst, $"addweaponstat: invalid weapon {weapon} passed.", false);
            return false;
        }
        GscVm.Scr_Error(inst, "addweaponstat: Expected strings or integers only.", false);
        return false;
    }

    // ===== 005be8a0 / 005be830: IsItemLockedForChallenge(entity, item, purchaseRequired = true) =====
    // An item the client has not purchased (its stats say so: BG_UnlockablesIsItemPurchasedFromBuffer, which retail caches in client_t.purchasedItems at
    // the stats upload 005d5330; the DLC pack test Party_HasDLCForItem is not modelled: the port's players own their packs).
    bool IsItemLockedForChallenge(int slot, int item)
        => !LuiCodParty.BG_UnlockablesIsItemPurchasedFromBuffer_NotRetail(clientCac_[slot].StatBuffer, item);

    // ===== 005c2080: GScr_AddSpecialWeaponStat / 005c1f60: GScr_AddSpecialWeaponStatInternal =====
    // Only the "kills" stat counts. The stat "<prefix>kills" (prefix "noAtt" / "noPerk" / "" for a bonus card) goes to the item's weapon challenge row of
    // that name (a row exists: the weapon stat family), else -- for an item without a DLC pack -- to the item group's stat.
    int GScr_AddSpecialWeaponStat(uint ent, int slot, int item, string statName, int hash, string prefix, int group, uint addBits)
    {
        if (hash != XpNameHash("kills") || !string.Equals(statName, "kills", StringComparison.OrdinalIgnoreCase))
            return 0;
        string name = prefix + statName;
        int nameHash = XpNameHash(name);
        int row = ChallengeTableReady() ? Chal.CL_FindFirstWeaponChallengeRow(nameHash, item) : -1;
        if (row < 0)
        {
            if (ItemContentPack(item) != 0)
                return 0;
            GScr_AddGroupStatInternal(ent, slot, group, name, nameHash, addBits);
            return 0;
        }
        return GScr_AddWeaponStatMoreInternal(ent, slot, item, name, nameHash, addBits, row);
    }

    // ===== 005c20f0: GScr_AddBonusCardStatInternal(playerEnt, clientNum, addValue, statName, statNameHash, loadoutClass) =====
    // A class with a perk greed / wildcard bonus card active (bonusCardsActive & 0xb8): each of its three bonus card slots whose card is not the
    // gunfighter, overkill or danger close card and is in use adds the stat to the card's item.
    void GScr_AddBonusCardStatInternal(uint ent, int slot, uint addBits, string statName, int hash, int loadoutClass)
    {
        ClientCacInputs cac = clientCac_[slot];
        if (loadoutClass is < 0 or >= 10 || (cac.BonusCardsActive[loadoutClass] & 0xb8) == 0)
            return;
        BgCacRoot root = ClientStatsCacRoot(ClientStatBuffer(slot));
        BgUnlockables items = StatsEngine.Unlockables;
        for (int cardSlot = 37; cardSlot < 0x28; ++cardSlot)
        {
            int card = LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, loadoutClass, cardSlot);
            if (card == 0 || (uint)card >= BgUnlockables.MAX_ITEMS)
                continue;
            byte[]? refName = items.BG_UnlockablesGetColStringForItemIndex(card, 4);
            if (refName is null)
                continue;
            int bonusCard = BonusCardIndexFromName(refName);
            if (bonusCard is 6 or 0 or 1 or 2 || bonusCard < 0)
                continue;
            if (BonusCardActive(bonusCard, loadoutClass, cac.BonusCardsActive, ClientCacInputs.ClassCount))
                GScr_AddSpecialWeaponStat(ent, slot, card, statName, hash, "", BgUnlockables.ITEMGROUP_BONUSCARD, addBits);
        }
    }

    // ===== 005c25d0: GScr_AddBonusCardStat(bonusCard, stat, ..., value, loadoutClass) =====
    void GScr_AddBonusCardStat(uint ent)
    {
        uint sess = env_.SessionModeState();
        int slot = mem.I32(ent + GE.s_number);
        if ((sess & 4) == 0 || ((sess & 8) != 0 && (sess & 0x10) == 0) || svs_clients[slot].bIsTestClient)
            return;
        int bonusCard = GscVm.Scr_GetInt(inst, 0);
        int type = GscVm.Scr_GetType(inst, 1);
        string? error = null;
        if (type != T6.Content.Gsc.VarType.VAR_STRING && type != T6.Content.Gsc.VarType.VAR_INTEGER)
            error = "AddBonusCardStat: Expected strings or integers only.";
        else
        {
            string statName = Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(GscVm.Scr_GetConstString(inst, 1)));
            if (!GetStatValueFromParams(3, out uint add))
                return;
            uint cls = (uint)GscVm.Scr_GetInt(inst, 3);
            if ((uint)bonusCard >= BonusCardCount)
                error = $"AddBonusCardStat: Invalid bonuscard {bonusCard}.";
            else if (cls >= 0xf)
                error = $"AddBonusCardStat: Invalid loadoutClass {(int)cls}.";
            else
            {
                if (cls > 10)
                    return;
                if (!BonusCardActive(bonusCard, (int)cls, clientCac_[slot].BonusCardsActive, ClientCacInputs.ClassCount))
                    return;
                int item = StatsEngine.Unlockables.BG_UnlockablesGetItemIndexFromRef(BgUnlockables.s_bonusCardNames[bonusCard]);
                GScr_AddSpecialWeaponStat(ent, slot, item, statName, XpNameHash(statName), "", BgUnlockables.ITEMGROUP_BONUSCARD, add);
            }
        }
        if (error is not null)
            GscVm.Scr_Error(inst, error, false);
    }

    // ===== 005c2260: GScr_AddWeaponStatInternal(playerEnt, clientNum, weaponStatIndex, attachmentBits, weapName, statName, addValue, statNameHash,
    // loadoutClassNum, forceAds) =====
    // The weapon's own stat and challenges (MoreInternal). NOT PORTED yet: for a weapon that takes attachments, the attachment stats of the attachments
    // on the weapon (unlockedAttachments, the aim-down-sights rules), the "noAtt" / "noPerk" special weapon kills (perks of the player state) and the
    // alternate fire mode stat are logged once as not applied; the bonus card stats are done.
    int GScr_AddWeaponStatInternal(uint ent, int slot, int item, string weaponName, string statName, uint addBits, int hash, int loadoutClass)
    {
        int result = GScr_AddWeaponStatMoreInternal(ent, slot, item, statName, hash, addBits, -1);
        BgUnlockables items = StatsEngine.Unlockables;
        int info = (uint)item < BgUnlockables.MAX_ITEMS ? items.BG_UnlockablesGetItemInfo(item, 0x005c2260) : -1;
        if (info >= 0 && items.U8(info + BgUnlockables.item_numAttachments) != 0)
        {
            if (loadoutClass != -1)
                GScr_AddBonusCardStatInternal(ent, slot, addBits, statName, hash, loadoutClass);
            OnlineGap(0x005c2260, $"AddWeaponStat {weaponName}: the attachment, noAtt / noPerk and alternate mode stats of the weapon");
        }
        return result;
    }

    // ===== 005c27a0: GScr_AddWeaponStat(weapon, stat, ..., value [, loadoutClass [, forceAds]]) =====
    void GScr_AddWeaponStat(uint ent)
    {
        uint sess = env_.SessionModeState();
        if ((sess & 4) == 0)
            return;
        int slot = mem.I32(ent + GE.s_number);
        bool skip = (sess & 8) != 0 && (sess & 0x10) == 0;
        if (!GScr_GetWeaponStatIndex(0, out int item))
            return;
        if (IsItemLockedForChallenge(slot, item))
            skip = true;
        uint count = inst.gScrVmPub.outparamcount;
        if (count < 2)
        {
            GscVm.Scr_Error(inst, "parameter 2 does not exist", false);
            return;
        }
        int type = GscVm.Scr_GetType(inst, 1);
        if (type != T6.Content.Gsc.VarType.VAR_STRING && type != T6.Content.Gsc.VarType.VAR_INTEGER)
        {
            GscVm.Scr_Error(inst, "addweaponstat: Expected strings or integers only.", false);
            return;
        }
        string statName = Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(GscVm.Scr_GetConstString(inst, 1)));
        if (!GetStatValueFromParams(3, out uint add))
            return;
        string weaponName = Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(GscVm.Scr_GetConstString(inst, 0)));
        int loadoutClass = count > 3 ? GscVm.Scr_GetInt(inst, 3) : -1;
        if (!skip && GScr_AddWeaponStatInternal(ent, slot, item, weaponName, statName, add, XpNameHash(statName), loadoutClass) != 0)
            GScr_CheckWeaponMastery(ent, slot, item);
        // MatchRecord_WriteItemStats: match telemetry.
    }

    // ===== GScr_UpdateStatRatio (recomp source_part71 / t6mp 00845e40 arm): ratio = numerator * 1000 / max(denominator, 1) =====
    // Both the player stat and the current gametype's stat. The scale is the constant the recomp calls DCONSTsnd_isbig_distance: 1000.0 (the same
    // constant turns seconds into milliseconds at every other use, and is the +1000 limit of a dvar whose lower limit is -1000).
    void UpdateStatRatioNames(uint ent, string ratio, string numerator, string denominator)
    {
        int slot = mem.I32(ent + GE.s_number);
        float top = GetPlayerStatValue(slot, numerator) * 1000f;
        float bottom = GetPlayerStatValue(slot, denominator);
        if (1f - bottom >= 0f)
            bottom = 1f;
        SetPlayerStatValue(slot, ratio, top / bottom);
        top = GetGameTypeStatValue(slot, numerator) * 1000f;
        bottom = GetGameTypeStatValue(slot, denominator);
        if (1f - bottom >= 0f)
            bottom = 1f;
        SetGameTypeStatValue(slot, ratio, top / bottom);
    }
}
