using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.BgParse;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The emblem challenge links, the challenge locks and Engine.GetChallengeInfoForImages. Behaviour from the installed build's emblem init and image
// query [t6mp-runtime via the recomp team: 008b00a0 (links), 008b1000 (hidden rule), 009779a0 (the query)] and the recomp's
// BG_UnlockablesEmblemLockedByChallenge (0085ad70) / ...OrBacking... (0085abb0) / BG_EmblemsCheckDLCLocked (00834300) / CL_GetChallengeRowByIndex
// (004e56d0) [recomp-unproven]. The challenge table is BgChallenges (BuildChallengeTable, t6mp 00622670), built on first use.
//
// NOT RETAIL / not ported (evidence C):
//   * (the challenge stat paths are ported: BG_UnlockablesGetStatPathForChallenge 0085aab0 below, the LiveStats_MoveTo*StatPath functions in
//     LiveStatsLocal.cs, CL_GetChallengeStatName / ...ByName 004e5a60 / 004e59d0 in BgChallenges.cs; a row with a goal is reached when its stat
//     value is at least maxVal; currChallengeStatValue and currentChallengeRow come from the stats buffer) [recomp-unproven];
//   * LiveStats_GetCurrentChallengeIndex (installed 00860720) is the recomp team's description of the tier walk (BgChallenges.CurrentTierIndex),
//     not read from the installed code (its .text is encrypted);
//   * (BG_UnlockablesIsMaxLevelFromBuffer is ported: LiveStatsLocal.cs);
//   * the controller's active double-XP groups (no double-XP service: none active, LiveDoubleXp.cs).
// ============================================================================
internal static class LuiCodChallenges
{
    static bool s_built, s_buildFailed, s_builtWithDlcDone;

    static LuiCodEngine E => LuiCodEngine.Current;

    static void Log(string text) => LuiCodSeam.Print("T6 challenges: " + text + "\n");

    /// <summary>LiveStats_InitGameTypes (00668630) and BuildChallengeTable (00622670), once, when the zones' tables are loaded; false when it failed.</summary>
    internal static bool EnsureBuilt()
    {
        // The table is rebuilt once when the DLC-ownership verification becomes done (its group masks are parsed only then, as in BuildChallengeTable).
        bool dlcDone = LuiCodParty.Live_DlcOwnershipCheckDone_NotRetail();
        if (s_built && (s_builtWithDlcDone || !dlcDone))
            return true;
        if (s_buildFailed)
            return false;
        try
        {
            E.Challenges.LiveStats_InitGameTypes();
            E.Challenges.BuildChallengeTable();
            s_built = true;
            s_builtWithDlcDone = dlcDone;
            Log($"{E.Challenges.challengeCount} challenges ({E.Challenges.uniqueChallengeCount} unique)");
        }
        catch (Exception error) when (error is HksTrapException or InvalidOperationException or ArgumentException)
        {
            s_buildFailed = true;
            Log("the challenge table did not build: " + error.Message);
        }
        return s_built;
    }

    // The installed emblem-links pass (008b00a0): each icon / background description is matched against the challenges whose unlockImageName is a prefix of
    // it (Com_HashString(name, prefixLen) == unlockImageHash). Type 0 needs an exact length match; the typed challenges hash the remaining suffix and look
    // it up in: the items of the row's weapon group by item nameHash (type 1), the attachments 1..29 (type 4), the item groups 0..19 (type 3), the game
    // types 0..63 (type 2); excluded numbers are skipped. The link stores challengeIndex = row.index and, if above 0, itemIndex.
    internal static void BuildEmblemLinks(LuiCodEmblemSet set)
    {
        Array.Clear(s_linksByTypeIcons);
        Array.Clear(s_linksByTypeBackgrounds);
        Array.Fill(set.IconChallenge, -1);
        Array.Clear(set.IconItem);
        Array.Fill(set.BackgroundChallenge, -1);
        Array.Clear(set.BackgroundItem);
        if (!EnsureBuilt())
            return;
        var challenges = E.Challenges;
        int count = (int)challenges.challengeCount, matches = 0, linkedIcons = 0, linkedBackgrounds = 0;
        for (int id = 0; id < LuiCodEmblemSet.MaxIcons; ++id)
        {
            if (!set.Icons[id].Valid)
                continue;
            int m = LinkOne(challenges, count, System.Text.Encoding.Latin1.GetBytes(set.Icons[id].Description), false, out int challenge, out int item);
            if (m == 0 && s_unlinkedLogs++ < 25)
                Log($"unlinked icon {id}: description '{set.Icons[id].Description}' image '{set.Icons[id].Image}'");
            matches += m;
            if (m > 0)
            {
                set.IconChallenge[id] = challenge;
                set.IconItem[id] = item;
                ++linkedIcons;
            }
        }
        for (int id = 0; id < LuiCodEmblemSet.MaxBackgrounds; ++id)
        {
            if (!set.Backgrounds[id].Valid)
                continue;
            int m = LinkOne(challenges, count, System.Text.Encoding.Latin1.GetBytes(set.Backgrounds[id].Description), true, out int challenge, out int item);
            if (m == 0 && s_unlinkedLogs++ < 50)
                Log($"unlinked background {id}: description '{set.Backgrounds[id].Description}' material '{set.Backgrounds[id].Material}'");
            matches += m;
            if (m > 0)
            {
                set.BackgroundChallenge[id] = challenge;
                set.BackgroundItem[id] = item;
                ++linkedBackgrounds;
            }
        }
        // The installed build, on its data: 316 images link to 853 challenges (the recomp team's figure, to compare).
        Log($"emblem challenge links: {linkedIcons + linkedBackgrounds} images ({linkedIcons} icons, {linkedBackgrounds} backgrounds) link to {matches} challenges (first match wins)");
        Log($"link split by challenge type 0/1/2/3/4/5+ (5+ = any other type value, exact length only): icons {string.Join("/", s_linksByTypeIcons)}, backgrounds {string.Join("/", s_linksByTypeBackgrounds)}");
    }

    // Per-type link counts (icons / backgrounds), and the type 1 links that matched the item's nameHash alone, for the log line.
    static readonly int[] s_linksByTypeIcons = new int[6], s_linksByTypeBackgrounds = new int[6];

    // The recomp team's reading of 008b00a0: the FIRST challenge row (table order) that matches links; later rows never override. Prefix:
    // Com_HashString(description, strlen(unlockImageName)) == unlockImageHash; type 0: the description is exactly the prefix; the others hash the
    // suffix and look it up (type 1: items 1..255 of the row's group by nameHash (the refHash too: the CSV column feeding nameHash is open); type 4:
    // attachments 1..29; type 3: groups 0..19; type 2: game types 0..63, 32..63 hardcore). Excluded numbers are skipped; no DLC filter; itemIndex is stored
    // only when above 0. Returns 1 when linked.
    static int LinkOne(BgChallenges challenges, int count, byte[] description, bool background, out int challengeIndex, out int itemIndex)
    {
        challengeIndex = -1;
        itemIndex = 0;
        var u = E.Unlockables;
        for (int p = 0; p < count; ++p)
        {
            var row = challenges.RowAt(p);
            var name = row.UnlockImageName;
            if (name == null || name.Length == 0 || name.Length > description.Length)
                continue;
            if (HashLower(description.AsSpan(0, name.Length), false) != row.UnlockImageHash)
                continue;
            int found = 0;
            if (row.Type is < 1 or > 4)   // type 0 and any other type value: the description must be exactly the prefix (00556530)
            {
                if (name.Length != description.Length)
                {
                    LogUnresolved(row, description, "type 0 needs an exact length");
                    continue;
                }
            }
            else
            {
                int suffix = HashLower(description.AsSpan(name.Length), false);
                found = -1;
                switch (row.Type)
                {
                    case 1:
                        for (int i = 1; i < 0x100 && found < 0; ++i)
                        {
                            int info = u.BG_UnlockablesGetItemInfo(i, 0x008b00a0);
                            if (info < 0 || u.U8(info + BgUnlockables.item_group) != row.Group || row.IsExcluded(i))
                                continue;
                            // 008d20b0: the item's refHash (dword 9, +0x24; BG_UnlockablesBuildItemInfo sets it from STATSTABLE_REFERENCE): no nameHash match.
                            if (u.I32(info + BgUnlockables.item_refHash) == suffix)
                                found = i;
                        }
                        break;
                    case 4:
                        for (int i = 1; i < 30 && found < 0; ++i)
                            if (HashLower(BgWeaponAttachments.s_attachmentNames[i], false) == suffix && !row.IsExcluded(i))
                                found = i;
                        break;
                    case 3:
                        for (int i = 0; i < 20 && found < 0; ++i)
                            if (HashLower(BgUnlockables.s_itemGroupNames[i], false) == suffix && !row.IsExcluded(i))
                                found = i;
                        break;
                    case 2:
                        for (int i = 0; i < 64 && found < 0; ++i)
                            if (challenges.LiveStats_GetGameTypeRefHash_desc(i) == suffix && !row.IsExcluded(i))
                                found = i;
                        break;
                }
                if (found < 0)
                {
                    LogUnresolved(row, description, "no suffix resolution");
                    continue;
                }
            }
            challengeIndex = row.Index;
            if (found > 0)
                itemIndex = found;
            ++(background ? s_linksByTypeBackgrounds : s_linksByTypeIcons)[Math.Clamp(row.Type, 0, 5)];
            return 1;
        }
        return 0;
    }

    static int s_unresolvedLogs, s_unlinkedLogs;

    static readonly HashSet<int> s_groupDumped = [];

    // DIAGNOSTIC: once per weapon group, the group's first items with the stored nameHash / refHash and the hashes of their column 3 / column 4 strings,
    // to compare with an unresolved suffix hash (the type 1 lookup matches the item's nameHash or refHash).
    static void LogGroupItems(int group)
    {
        if (!s_groupDumped.Add(group))
            return;
        var u = E.Unlockables;
        int shown = 0;
        for (int i = 0; i < 0x100 && shown < 6; ++i)
        {
            int info = u.BG_UnlockablesGetItemInfo(i, 0x008b00a0);
            if (info < 0 || u.U8(info + BgUnlockables.item_group) != group)
                continue;
            ++shown;
            string c3 = System.Text.Encoding.Latin1.GetString(u.BG_UnlockablesGetColStringForItemIndex(i, 3) ?? []);
            string c4 = System.Text.Encoding.Latin1.GetString(u.BG_UnlockablesGetColStringForItemIndex(i, 4) ?? []);
            Log($"group {group} item {i}: col3 '{c3}' nameHash {u.I32(info + BgUnlockables.item_nameHash)} (hash of col3 {HashLower(System.Text.Encoding.Latin1.GetBytes(c3), false)}), col4 '{c4}' refHash {u.I32(info + BgUnlockables.item_refHash)}");
        }
        if (shown == 0)
            Log($"group {group}: no valid item has this group");
    }

    // DIAGNOSTIC: an image whose description starts with a challenge's unlockImageName (the prefix hash matched) but that the type's suffix lookup did not
    // resolve. The first 80 are logged with the challenge row (index, type, group, name), the suffix and its hash, to find what the lookup misses.
    static void LogUnresolved(BgChallenges.ChallengeRow row, byte[] description, string why)
    {
        if (row.Type == 1)
            LogGroupItems(row.Group);
        if (++s_unresolvedLogs > 80)
            return;
        string text = System.Text.Encoding.Latin1.GetString(description);
        string prefix = System.Text.Encoding.Latin1.GetString(row.UnlockImageName ?? []);
        string suffix = prefix.Length <= text.Length ? text[prefix.Length..] : "";
        Log($"unresolved link ({why}): description '{text}' prefix '{prefix}' suffix '{suffix}' (hash {HashLower(System.Text.Encoding.Latin1.GetBytes(suffix), false)}) challenge {row.Index} type {row.Type} group {row.Group}");
    }

    // BG_EmblemsCheckDLCLocked (recomp 00834300): tu6_hideDLCImages and a weapon challenge (type 1) whose item is a disabled DLC weapon.
    internal static bool EmblemDlcLocked(int challengeIndex, int itemIndex)
    {
        if (challengeIndex < 0 || !Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu6_hideDLCImages"u8)) || !EnsureBuilt())
            return false;
        var row = E.Challenges.RowByIndex(challengeIndex);
        return row is { Type: 1 } && LuiCodFunctions.BG_UnlockablesDLCWeaponDisabled(itemIndex);
    }

    // BG_UnlockablesEmblemLockedByChallenge / ...BackingLockedByChallenge (recomp 0085ad70 / 0085aed0): without stats locked; the stats' "unlocked" flag
    // (emblemStats.icons|backgrounds.<id>.unlocked) set -> not locked; else BG_UnlockablesEmblemOrBackingLockedByChallenge; an item-unlocked challenge
    // sets the flag. A background without a link (id >= backgroundCount) has none.
    internal static bool EmblemLockedByChallenge(int controller, bool background, int id)
    {
        var set = E.EmblemSet;
        var buffer = E.liveStatsBuffer_notRetail;
        if (set == null || !E.liveStorageHaveAllStats || buffer == null)
            return true;
        if (id < 0 || id >= (background ? set.BackgroundCount : set.IconCount))
            return false;
        int challenge = background ? set.BackgroundChallenge[id] : set.IconChallenge[id];
        int item = background ? set.BackgroundItem[id] : set.IconItem[id];
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(E.g_statsRootState, ref st, "emblemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(background ? "backgrounds" : "icons"),
                System.Text.Encoding.ASCII.GetBytes(id.ToString()), "unlocked"u8.ToArray()))
            return true;
        if (DDL_GetUInt(ref st, buffer) != 0)
            return false;
        if (LockedByChallengeRow(controller, challenge, item, buffer))
            return true;
        if (challenge >= 0 && E.Challenges.RowByIndex(challenge) is { IsItemUnlocked: true })
            DDL_SetInt(ref st, 1, buffer);
        return false;
    }

    static bool LockedByChallengeRow(int controller, int challenge, int item, byte[] buffer)
    {
        if (challenge < 0 || !EnsureBuilt() || E.Challenges.RowByIndex(challenge) is not { } row)
            return false;
        if (!row.IsMastery && !row.IsMaxLevel)
        {
            if (row.IsItemUnlocked)
                return !LuiCodUiExpr.BG_UnlockablesIsItemAvailable_desc(controller, item) || !LuiCodParty.BG_UnlockablesIsItemPublicPurchased_NotRetail(buffer, item);
        }
        else
        {
            // recomp 0085abb0: a mastery / max-level row is locked until the item is at max level; a max-level row is then unlocked.
            if (!LuiCodParty.BG_UnlockablesIsMaxLevelFromBuffer_NotRetail(buffer, item))
                return true;
            if (row.IsMaxLevel)
                return false;
        }
        // recomp 0085ad70 tail: a goal whose stat path resolves and whose value is below the goal (unsigned) is not reached; an unresolved path falls through.
        if (row.MaxVal != 0 && GetStatPathForChallenge(out var state, row, item) && DDL_GetUInt(ref state, buffer) < row.MaxVal)
            return true;
        // ChallengeLockedByXPGroup (recomp 0085ab90): a group mask none of the controller's active double-XP groups intersects.
        return row.XpGroupMask != 0 && (LuiCodParty.Live_DoubleXPGetGroupMaskForController_NotRetail(controller) & row.XpGroupMask) == 0;
    }

    static byte[] Trimmed(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s : s[..n];
    }

    static int s_pathErrorLogs;

    /// <summary>
    /// BG_UnlockablesGetStatPathForChallenge (recomp 0085aab0): the stats member of the challenge's stat for the item: a lifetime row reads "statValue",
    /// else "challengeValue"; the stat name is the milestone row's challenge stat name (column 10) for a mastery row, else CL_GetChallengeStatName; no name
    /// is an error (logged) and a failing path; by the row's type 0 player, 1 weapon item, 2 game type, 3 item group, 4 attachment. Other types fail.
    /// </summary>
    internal static bool GetStatPathForChallenge(out LuiCodDdlState result, in BgChallenges.ChallengeRow row, int item)
    {
        result = new LuiCodDdlState();
        byte[] statType = System.Text.Encoding.ASCII.GetBytes(row.IsLifeTime ? "statValue" : "challengeValue");
        byte[]? statName = row.IsMastery ? row.ChallengeStatName : E.Challenges.CL_GetChallengeStatName(row, item);
        if (statName == null)
        {
            if (s_pathErrorLogs++ < 20)
                Log($"challenge index {row.Index} has an invalid stat name");
            return false;
        }
        statName = Trimmed(statName);
        return row.Type switch
        {
            0 => LuiCodParty.LiveStats_MoveToPlayerStatPath(ref result, statName, statType),
            1 => LuiCodParty.LiveStats_MoveToWeaponStatPath(ref result, item, statName, statType),
            2 => LuiCodParty.LiveStats_MoveToGameTypeStatPath(ref result, statName, statType, item),
            3 => LuiCodParty.LiveStats_MoveToGroupStatPath(ref result, item, statName, statType),
            4 => LuiCodParty.LiveStats_MoveToAttachmentStatPath(ref result, item, statName, statType),
            _ => false,
        };
    }

    /// <summary>BG_UnlockablesChallengeStatValue (installed 008d0480): the challenge's stat at its path, -1 when the path fails (or there are no stats).</summary>
    internal static int ChallengeStatValue(byte[]? buffer, in BgChallenges.ChallengeRow row, int item) =>
        buffer != null && GetStatPathForChallenge(out var state, row, item) ? DDL_GetInt(ref state, buffer) : -1;

    /// <summary>
    /// The image row's stat fields (installed 008d2180): a mastery / max-level / item-unlocked / expert row (+0x27 &amp; 0x1e) has no stat value (-1) and no current
    /// tier; else the stat value and the row of LiveStats_GetCurrentChallengeIndex's tier (-1 when it does not resolve).
    /// </summary>
    static (int Value, int CurrentRow) ImageStat(int controller, byte[]? buffer, in BgChallenges.ChallengeRow row, int item)
    {
        if ((row.Flags & 0x1e) != 0 || buffer == null || !GetStatPathForChallenge(out var state, row, item))
            return (-1, -1);
        int value = DDL_GetInt(ref state, buffer);
        var (rank, prestige) = LuiCodParty.Live_RankAndPrestige_NotRetail(controller);
        int index = E.Challenges.LiveStats_GetCurrentChallengeIndex(row, item, (uint)value, prestige, rank);
        return (value, index < 0 || E.Challenges.RowByIndex(index) is not { } current ? -1 : current.Row);
    }

    /// <summary>One row of Engine.GetChallengeInfoForImages for an image with a link (CurrentChallengeRow -1: not emitted).</summary>
    internal readonly record struct ImageRow(int TableNum, int ChallengeRow, int Type, int CurrentValue, string StatName, int ItemIndex, int ImageId, bool IsEmblem, bool IsLocked, bool IsDefault,
        int CurrentChallengeRow = -1);

    internal static List<ImageRow> ImageRows(int controller, string filter)
    {
        var rows = new List<ImageRow>();
        var set = E.EmblemSet;
        if (set == null || !EnsureBuilt())
            return rows;
        int filterGameType = E.Challenges.LiveStats_GetGameTypeIndexFromName_desc(System.Text.Encoding.Latin1.GetBytes(filter), false);
        for (int pass = 0; pass < 2; ++pass)
        {
            bool background = pass == 1;
            int limit = background ? LuiCodEmblemSet.MaxBackgrounds : LuiCodEmblemSet.MaxIcons;
            for (int id = 0; id <= limit; ++id)
            {
                // isLocked is computed for every id (the "unlocked" flag side effect), also without a row.
                bool inRange = id < (background ? set.BackgroundCount : set.IconCount);
                bool locked = inRange && EmblemLockedByChallenge(controller, background, id);
                if (!inRange)
                    continue;
                int challenge = background ? set.BackgroundChallenge[id] : set.IconChallenge[id];
                int item = background ? set.BackgroundItem[id] : set.IconItem[id];
                if (challenge < 0 || E.Challenges.RowByIndex(challenge) is not { } row || row.UnlockImageName is not { Length: > 0 })
                    continue;
                var table = E.Unlockables.BG_GetCoreAsset_desc(row.TableNumber + 1);
                if (table.ColumnCount == 0)
                    continue;
                bool match = row.Type == 2
                    ? filterGameType >= 0 && filterGameType == item
                    : string.Equals(System.Text.Encoding.Latin1.GetString(E.Challenges.CellOf(row, 16)), filter, StringComparison.OrdinalIgnoreCase);
                if (!match)
                    continue;
                byte[]? name = E.Challenges.CL_GetChallengeStatName(row, item);
                string statName = name == null ? "" : System.Text.Encoding.Latin1.GetString(Trimmed(name));
                var (value, currentRow) = ImageStat(controller, E.liveStatsBuffer_notRetail, row, item);
                rows.Add(new ImageRow(row.TableNumber, row.Row, row.Type, value, statName, item, id, !background, locked, row.IsItemUnlocked, currentRow));
            }
        }
        return rows;
    }
}

internal static partial class LuiCodFunctions
{
    // t6mp 009779a0 Engine.GetChallengeInfoForImages(controller, filter) -> 004eb550 [t6mp-runtime via the recomp team]: no filter -> nil; else an array
    // over the icons then the backgrounds whose link's challenge matches the filter (a game type index for type 2, else the milestone row's column 16),
    // each row {tableNum, challengeRow, challengeType, currChallengeStatValue, challengeStatName, itemIndex, imageID, isEmblem, isLocked, isDefault}.
    // currChallengeStatValue is -1 for mastery / max-level / item-unlocked / expert rows or a failing stat path; currentChallengeRow is emitted only when the tier resolves.
    [LuiCodFunction(0x009779a0)]
    public static int LUI_CoD_LuaCall_GetChallengeInfoForImages(uint L)
    {
        LuiCStr filter = lui_t0_tostring(L, 2);
        if (filter.IsNull || filter.Bytes.Length == 0)
        {
            lui_t0_pushnil(L);
            return 1;
        }
        int controller = lui_t0_tointeger(L, 1);
        var rows = LuiCodChallenges.ImageRows(controller, System.Text.Encoding.Latin1.GetString(filter.Bytes));
        hks_createtable(L, 0, 0);
        for (int i = 0; i < rows.Count; ++i)
        {
            var r = rows[i];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            PushIntField(L, "tableNum", r.TableNum);
            PushIntField(L, "challengeRow", r.ChallengeRow);
            PushIntField(L, "challengeType", r.Type);
            PushIntField(L, "currChallengeStatValue", r.CurrentValue);
            lui_t0_pushstring(L, LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(r.StatName)));
            hks_setfield(L, -2, "challengeStatName"u8);
            PushIntField(L, "itemIndex", r.ItemIndex);
            PushIntField(L, "imageID", r.ImageId);
            PushBoolField(L, "isEmblem", r.IsEmblem);
            PushBoolField(L, "isLocked", r.IsLocked);
            PushBoolField(L, "isDefault", r.IsDefault);
            if (r.CurrentChallengeRow >= 0)
                PushIntField(L, "currentChallengeRow", r.CurrentChallengeRow);
            uint top = L_top(L);
            hks_settable(L, getobj(top - 24), getobj(top - 16), getobj(top - 8));
            L_settop(L, L_top(L) - 16);
        }
        return 1;
    }

    static void PushIntField(uint L, string name, int value)
    {
        lui_t0_pushnumber(L, value);
        hks_setfield(L, -2, System.Text.Encoding.ASCII.GetBytes(name));
    }

    static void PushBoolField(uint L, string name, bool value)
    {
        lui_t0_pushboolean(L, value ? 1 : 0);
        hks_setfield(L, -2, System.Text.Encoding.ASCII.GetBytes(name));
    }
}
