using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The signed-in user's stats buffer, NOT RETAIL: retail downloads it from Demonware (the file task mpstatsCompressed / zmstatsCompressed,
// client callback 00922180 / t6zm 00920710) and validates it; the port keeps it in a local file next to the profile (the players
// directory, LuiCodEngine.PlayersFiles) keyed by mode and platform user, "stats_<mp|zm>_<xuid hex>.bin".
//
// What a valid buffer is (the recomp's sources, Engine/src/CIL_library/source_part83.cpp LiveStorage_ReadPlayerStatsSuccessful 007ebe40
// and Engine/src/live_stats/*.cpp; evidence [B], t6mp's 00922180 is not read here):
//   * 0xc400 bytes; header +0 checksum (Com_BlockChecksum32 over +4 .., LiveStats_ChecksumGamerStats 007dbf40), +4 the DDL version (big
//     endian), +8 flags (bit 0 write needed, bit 1 ranked-MP stats, bit 3 Zombies stats), +0xa/+0xc code version / magic 0xbeef
//     (DDL_ResetBufferInternal, LuiCodDdl.cs);
//   * a version mismatch, a failed DDL association or a bad checksum makes retail reset the stats (LiveStats_ResetStats 007e2f10): a
//     fresh buffer (LiveStats_InitStatsBuffer 007e2db0: memset, DDL_ResetAndAssociateBuffer, "exec mp/stats_init.cfg" / zm, the stats
//     version stat), the flags above, the XUID, and (versionChanged false) LiveStats_ClearStatsWarning 007e2060 writing
//     "resetWarningDisplayed" = 1 under CacLoadouts; the class version "loadoutVersion" is compared with the dvar classVersionNumber
//     (LiveStats_CheckClassVersion 007e2180: a mismatch execs mp/reset_classes.cfg).
// The front end shows "Your online stats have been reset." while resetWarningDisplayed reads 0 (hypothesis: the field the retail code
// sets to 1 once the warning was shown; a zero buffer has it 0).
// NOT RETAIL here: the checksum and the PlayerXUID stat are not written (nothing in the port validates them); the stats version stat
// (playerStatKeys[0xe]) is not set (its key is not transcribed).
// ============================================================================

internal static partial class LuiCodParty
{
    const int StatsBufferSize = 0xc400;
    static byte[]? s_statsSavedSnapshot;
    static int s_statsLastSaveCheck;

    static string Live_StatsFileName() => $"stats_{(E.ModeProfile.IsZombies ? "zm" : "mp")}_{E.liveXuid:x16}.bin";

    /// <summary>Loads or creates the user's stats buffer (<see cref="LuiCodEngine.liveStatsBuffer_notRetail"/>); false when the stats DDL is not loaded.</summary>
    internal static bool Live_PrepareLocalStats_NotRetail()
    {
        var e = E;
        if (e.g_statsDDL == 0)
        {
            Live_Log("the stats DDL is not loaded: no local stats");
            return false;
        }
        if (T6RetailWire.Enabled)
            return Live_UseRetailStats_NotRetail();   // retail wire: the account's Demonware stats image, never a local file
        var fresh = new byte[StatsBufferSize];
        DDL_ResetBuffer(fresh, StatsBufferSize, e.g_statsDDL);
        Live_PrepareClassSets_NotRetail();   // before stats_init.cfg: its class set commands write there (LiveClassSets.cs)
        string name = Live_StatsFileName();
        byte[]? saved = e.PlayersFiles.Read(name);
        // The retail validation, as far as the port has it: the size, the DDL version (+4..+7) and the header magic.
        if (saved is { Length: StatsBufferSize } && saved.AsSpan(4, 4).SequenceEqual(fresh.AsSpan(4, 4)) && saved[0xc] == 0xbe && saved[0xd] == 0xef)
        {
            e.liveStatsBuffer_notRetail = saved;
            s_statsSavedSnapshot = (byte[])saved.Clone();
            // A file made before the class warning was cleared at creation: the port never resets a loaded account, so no warning is owed.
            var warn = new LuiCodDdlState();
            if (!e.ModeProfile.IsZombies && DDL_MoveToName(e.s_statsCacLoadoutsState, "classWarningDisplayed"u8, ref warn) && DDL_GetUInt(ref warn, saved) == 0)
                DDL_SetInt(ref warn, 1, saved);
            Live_Log($"local stats loaded ({name})");
            return true;
        }
        if (saved != null)
            Live_Log($"local stats {name} do not match the DDL version: reset (retail LiveStats_ResetStats)");
        e.liveStatsBuffer_notRetail = fresh;
        Live_InitFreshStats_NotRetail(fresh);
        Live_SaveLocalStats_NotRetail(true);
        Live_Log($"local stats created ({name})");
        return true;
    }

    /// <summary>Retail wire (T6RetailWire.Enabled): the in-memory stats are the account's real stats, the Demonware image inflated (T6RetailStats). False while it is not read
    /// (nothing local is created, so the profile shows no stats and the join aborts). The buffer is a copy; the stats are read only: <see cref="Live_SaveLocalStats_NotRetail"/> writes nothing.</summary>
    static bool Live_UseRetailStats_NotRetail()
    {
        var e = E;
        if (T6RetailWire.CurrentStatsMemory is not { Length: StatsBufferSize } memory)
        {
            Live_Log("retail stats: the account's stats are not read yet (no local stats are created on the retail wire)");
            return false;
        }
        Live_PrepareClassSets_NotRetail();
        e.liveStatsBuffer_notRetail = (byte[])memory.Clone();
        s_statsSavedSnapshot = null;
        Live_Log("retail stats: the account's stats image is the in-memory stats (read only)");
        return true;
    }

    // LiveStats_ResetStats(controller, versionChanged false, STATSRESET_NEW_OFFLINE_USER) for a new account (007e2f10).
    static void Live_InitFreshStats_NotRetail(byte[] buffer)
    {
        var e = E;
        // Flags (+8): ranked bit 1 in MP, Zombies bit 3 in ZM, write-needed bit 0 (007e2f10 .. 007e318c).
        if (e.ModeProfile.IsZombies) { buffer[8] = (byte)((buffer[8] & 0xfd) | 8); }
        else { buffer[8] = (byte)((buffer[8] | 2) & 0xf7); }
        buffer[8] |= 1;
        // exec mp/stats_init.cfg / zm/stats_init.cfg (007e2db0): the default stats (its commands write through LiveStats_GetCACRoot etc.).
        string cfg = e.ModeProfile.IsZombies ? "exec zm/stats_init.cfg" : "exec mp/stats_init.cfg";
        // The cfg text is logged once (so every command it uses is visible up front) and the commands the port lacks are recorded, not fatal,
        // for this one run: the log then lists all of them together.
        var rawFile = e.Assets?.FindRawFile(e.ModeProfile.IsZombies ? "zm/stats_init.cfg" : "mp/stats_init.cfg");
        if (rawFile != null)
            Live_Log("stats_init.cfg:\n" + System.Text.Encoding.Latin1.GetString(rawFile.Bytes).TrimEnd('\0'));
        int trapsBefore = LuiCodCallReport.Traps.Count;
        bool wasContinuing = LuiCodCmd.CensusContinueOnMissingCommand;
        LuiCodCmd.CensusContinueOnMissingCommand = true;
        try
        {
            int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0);
            e.Cmd.Cmd_ExecuteSingleCommandInternal(lcn, 0, 0, System.Text.Encoding.Latin1.GetBytes(cfg), false);
        }
        catch (HksTrapException trap)
        {
            Live_Log($"{cfg} stopped at a native trap: {trap.Message}");
        }
        finally
        {
            LuiCodCmd.CensusContinueOnMissingCommand = wasContinuing;
        }
        foreach (var (label, count) in LuiCodCallReport.Traps)
            if (label.StartsWith("console command", StringComparison.Ordinal) && label.Contains("untranscribed", StringComparison.Ordinal))
                Live_Log($"{cfg}: missing {label} x{count}");
        _ = trapsBefore;
        // NOT RETAIL: the local profile's loadouts are the online ones: the exe profile's CacLoadouts copied member by member (by name and
        // array index) into the stats' CacLoadouts; a member the stats DDL lacks, or whose element size differs, is left at its default.
        var local = e.GamerProfile.exeProfileCACState;
        var online = e.s_statsCacLoadoutsState;
        int copied = 0, skipped = 0;
        if (e.ModeProfile.IsZombies)
            Live_Log("Zombies: the stats DDL has no CacLoadouts (no customclass / killstreak / loadoutVersion members): no loadouts to copy");
        else if (local.member != 0 && online.member != 0)
            Live_CopyDdlTree_NotRetail(local, e.GamerProfile.exeSettings, online, buffer, 0, ref copied, ref skipped);
        Live_Log($"the profile's CacLoadouts were copied into the stats: {copied} values, {skipped} members skipped");
        // LiveStats_CheckClassVersion's field and LiveStats_ClearStatsWarning (007e2060): loadoutVersion = classVersionNumber, resetWarningDisplayed = 1.
        var state = new LuiCodDdlState();
        if (DDL_MoveToName(online, "loadoutVersion"u8, ref state))
            DDL_SetInt(ref state, Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("classVersionNumber"u8)), buffer);
        if (DDL_MoveToName(online, "resetWarningDisplayed"u8, ref state))
            DDL_SetInt(ref state, 1, buffer);
        // LiveStats_ClearCustomClassWarning (recomp 007e1f40, [recomp-unproven]): classWarningDisplayed = 1, run by LiveStats_ResetStats for a new
        // account in MP (versionChanged false): it keeps the "custom classes have been reset" notice from showing on the first visit online.
        if (!e.ModeProfile.IsZombies && DDL_MoveToName(online, "classWarningDisplayed"u8, ref state))
            DDL_SetInt(ref state, 1, buffer);
    }

    /// <summary>Writes the stats file when the buffer changed (at most every 3 s unless forced).</summary>
    internal static void Live_SaveLocalStats_NotRetail(bool force)
    {
        if (T6RetailWire.Enabled)
            return;   // retail wire: the account's stats are read only, nothing is written (not a local file, not the platform)
        var e = E;
        var buffer = e.liveStatsBuffer_notRetail;
        if (buffer == null)
            return;
        int now = Now();
        if (!force && now - s_statsLastSaveCheck < 3000)
            return;
        s_statsLastSaveCheck = now;
        Live_SaveClassSets_NotRetail();
        if (s_statsSavedSnapshot != null && s_statsSavedSnapshot.AsSpan().SequenceEqual(buffer))
            return;
        e.PlayersFiles.Write(Live_StatsFileName(), buffer);
        s_statsSavedSnapshot = (byte[])buffer.Clone();
    }


static string Live_DescribeMember(in LuiCodDdlState s) =>        s.member == 0 ? "-" : $"{System.Text.Encoding.Latin1.GetString(LuiCodDdl.MemberName(s.member))}:type{MemberType(s.member)}:{MemberSizeBits(s.member)}b:x{MemberArraySize(s.member)}";
    // Copies the struct / array / leaf tree `from` (in `fromBuffer`) into the same-named tree `to` (in `toBuffer`); every skipped member is logged
    // with its path and both layouts (name, DDL type, bits per element) so a differing layout (ZM) can be mapped.
    static void Live_CopyDdlTree_NotRetail(in LuiCodDdlState from, byte[] fromBuffer, in LuiCodDdlState to, byte[] toBuffer, int depth,
                                           ref int copied, ref int skipped, string path = "CacLoadouts")
    {
        if (depth > 8 || from.member == 0 || to.member == 0)
            return;
        int arraySize = MemberArraySize(from.member);
        if (arraySize > 1 && from.arrayIndex == -1)
        {
            if (MemberArraySize(to.member) <= 1 || to.arrayIndex != -1)
            {
                if (++skipped <= 40) Live_Log($"CAC copy skips {path}: the target is not an array; profile {Live_DescribeMember(from)} / stats {Live_DescribeMember(to)}");
                return;
            }
            // Element-wise up to the smaller count (the profile has 5 custom classes, the stats 10): the other elements keep the stats_init defaults.
            for (int i = 0; i < Math.Min(arraySize, MemberArraySize(to.member)); ++i)
            {
                var f = new LuiCodDdlState();
                var t = new LuiCodDdlState();
                if (DDL_MoveToIndex(from, i, ref f, true) && DDL_MoveToIndex(to, i, ref t, true))
                    Live_CopyDdlTree_NotRetail(f, fromBuffer, t, toBuffer, depth + 1, ref copied, ref skipped, path + "[" + i + "]");
            }
            return;
        }
        if (MemberType(from.member) == DDL_STRUCT_TYPE)
        {
            foreach (byte[] name in DDL_StructMemberNames(from))
            {
                var f = new LuiCodDdlState();
                var t = new LuiCodDdlState();
                string child = path + "." + System.Text.Encoding.Latin1.GetString(name);
                if (DDL_MoveToName(from, name, ref f) && DDL_MoveToName(to, name, ref t))
                    Live_CopyDdlTree_NotRetail(f, fromBuffer, t, toBuffer, depth + 1, ref copied, ref skipped, child);
                else
                {
                    if (++skipped <= 40)
                        Live_Log($"CAC copy skips {child}: the stats DDL has no such member");
                }
            }
            return;
        }
        int bitsFrom = from.arrayIndex >= 0 ? MemberSizeBits(from.member) / Math.Max(1, MemberArraySize(from.member)) : MemberSizeBits(from.member);
        int bitsTo = to.arrayIndex >= 0 ? MemberSizeBits(to.member) / Math.Max(1, MemberArraySize(to.member)) : MemberSizeBits(to.member);
        if (bitsFrom != bitsTo || MemberType(from.member) != MemberType(to.member))
        {
            if (++skipped <= 40) Live_Log($"CAC copy skips {path}: element size or type differs; profile {Live_DescribeMember(from)} / stats {Live_DescribeMember(to)}");
            return;
        }
        for (int done = 0; done < bitsFrom; done += 32)
        {
            int n = Math.Min(32, bitsFrom - done);
            DDL_Buffer_WriteBits(toBuffer, to.absoluteOffset + done, n, DDL_Buffer_ReadBits(fromBuffer, from.absoluteOffset + done, n));
        }
        ++copied;
    }
    // t6mp 00497f70: LiveStats_GetCACRoot(root, controller, 0): {the controller's stats buffer, g_statsCacState (CacLoadouts)}.
    internal static BgCacRoot LiveStats_GetCACRoot_NotRetail(int controller, int kind = 0)
    {
        if (controller != 0)
            throw new HksTrapException(0x00497f70, $"LiveStats_GetCACRoot: controller {controller} (the PC has one stats buffer)");
        // kind 0 CacLoadouts (00497f70), 1 customMatchCacLoadouts (LiveStats_GetCustomMatchCACRoot), 2 leagueCacLoadouts (LiveStats_GetLeagueCACRoot): MP stats DDL only.
        var state = kind == 1 ? E.s_statsCustomMatchCacLoadoutsState : kind == 2 ? E.s_statsLeagueCacLoadoutsState : E.s_statsCacLoadoutsState;
        return new BgCacRoot(E.liveStatsBuffer_notRetail, state);
    }

    // =================================================================================================================
    // The stats readers (the recomp's sources [B]; the t6mp address of each port function is in its banner).
    // =================================================================================================================

    static bool Sess(int bit) => (E.sessionModeState & bit) != 0;
    static bool Game(int bit) => (E.gameModeState & bit) != 0;

    // LiveStats_GetIntPlayerStatFromBuffer (recomp 007db6d0): PlayerStatsList.<key>.statValue of the buffer; 0 when it cannot be read.
    // playerStatKeys[0] "RANKXP", [1] "PLEVEL", [2] "RANK", [3] "SCORE".
    internal static uint LiveStats_GetIntPlayerStatFromBuffer_NotRetail(string key, byte[]? buffer)
    {
        var st = new LuiCodDdlState();
        if (buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "PlayerStatsList"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(key), "StatValue"u8.ToArray()))
            return DDL_GetUInt(ref st, buffer);
        return 0;
    }

    // CL_GetRankForXp (recomp 004e9220 over CL_BuildRankXPTable 004e8fd0: mp/rankTable.csv (zm/ mp/rankTable_zm.csv), column 2 minxp,
    // column 7 maxxp, column 0 rank id; the binary search of the original).
    internal static int CL_GetRankForXp_NotRetail(int xp)
    {
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy(E.ModeProfile.IsZombies ? "mp/rankTable_zm.csv"u8 : "mp/rankTable.csv"u8));
        int rows = table.RowCount;
        if (rows <= 0 || rows >= 0x61)
            return 0;
        int Cell(int row, int column) => LuiCodSeam.atoi(LuiCStr.Copy(table.GetColumnValueForRow(row, column)));
        int topRow = rows - 1, lo = 0, hi = topRow, mid = topRow / 2;
        if (topRow > 0)
        {
            do
            {
                if (xp < Cell(mid, 2)) hi = mid - 1;
                else
                {
                    if (xp < Cell(mid, 7)) break;
                    lo = mid + 1;
                }
                mid = (hi - lo) / 2 + lo;
            } while (lo < hi);
        }
        return Cell(Math.Clamp(mid, 0, topRow), 0);
    }

    // CL_GetMaxPrestige (recomp 004e9170): the "maxprestige" row of the rank icon table (column 1); 0 when it is not found.
    internal static int CL_GetMaxPrestige_NotRetail()
    {
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/rankIconTable.csv"u8));
        int row = table.LookupRowNumForValue(0, "maxprestige");
        return row < 0 ? 0 : LuiCodSeam.atoi(LuiCStr.Copy(table.GetColumnValueForRow(row, 1)));
    }

    // BG_UnlockablesIsItemPermanentlyUnlockedFromBuffer (recomp 008595b0): a prestige token 1 .. min(plevel, max) whose itemUnlocked is the item.
    internal static bool BG_UnlockablesIsItemPermanentlyUnlockedFromBuffer_NotRetail(byte[]? buffer, int item)
    {
        int count = Math.Min((int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", buffer), CL_GetMaxPrestige_NotRetail());
        for (int token = 1; token <= count && buffer != null; ++token)
        {
            var st = new LuiCodDdlState();
            if (!DDL_MoveTo(E.g_statsRootState, ref st, "prestigeTokens"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(token.ToString()), "itemUnlocked"u8.ToArray()))
                continue;
            if (DDL_GetUInt(ref st, buffer) == (uint)item)
                return true;
        }
        return false;
    }

    // BG_UnlockablesIsItemLockedFromBuffer (recomp 008596b0; t6mp 00707a60's stats arm 0056e750 / 006096c0).
    internal static bool BG_UnlockablesIsItemLockedFromBuffer_NotRetail(byte[]? buffer, int item)
    {
        if (Sess(0x10) || Game(0x40))
            return false;
        if (!Sess(4) || Sess(8))
        {
            if (Game(4) || Sess(2))
                return false;
            if (Sess(4) && Sess(8) && !Game(0x20))
                return false;
        }
        if (BG_UnlockablesIsItemPermanentlyUnlockedFromBuffer_NotRetail(buffer, item))
            return false;
        int plevel = (int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", buffer);
        int rank = CL_GetRankForXp_NotRetail((int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("RANKXP", buffer));
        var u = E.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x00707a8e);
        if (info < 0)
            return true;
        int unlockPLevel = (sbyte)u.U8(info + BgUnlockables.item_unlockPLevel);
        int unlockLevel = u.U8(info + BgUnlockables.item_unlockLevel);
        if (unlockPLevel >= 0 || plevel == 0)
            return !(unlockLevel <= rank && unlockPLevel <= plevel);
        return false;
    }

    // BG_UnlockablesIsItemPurchasedFromBuffer (recomp 00859fd0) / IsItemPublicPurchasedFromBuffer (00859ee0).
    internal static bool BG_UnlockablesIsItemPurchasedFromBuffer_NotRetail(byte[]? buffer, int item)
    {
        if (!Sess(0x10) && !Game(0x40))
        {
            bool pub = Sess(4) && !Sess(8);
            if (!pub && !Game(4) && !Sess(2))
                pub = !(Sess(4) && Sess(8)) || Game(0x20);
            if (!pub)
                return true;
            return BG_UnlockablesIsItemPublicPurchased_NotRetail(buffer, item);
        }
        return true;
    }

    internal static bool BG_UnlockablesIsItemPublicPurchased_NotRetail(byte[]? buffer, int item)
    {
        if ((int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", buffer) == CL_GetMaxPrestige_NotRetail() ||
            BG_UnlockablesIsItemPermanentlyUnlockedFromBuffer_NotRetail(buffer, item))
            return true;
        int rank = CL_GetRankForXp_NotRetail((int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("RANKXP", buffer));
        var u = E.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x00859ee0);
        if (info < 0 || u.U8(info + BgUnlockables.item_unlockLevel) > rank)
            return false;
        if ((sbyte)u.U8(info + BgUnlockables.item_cost) < 1)
            return true;
        var st = new LuiCodDdlState();
        return buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "itemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(item.ToString()), "purchased"u8.ToArray())
            && DDL_GetUInt(ref st, buffer) != 0;
    }

    // itemStats.<item>.markedOld (BG_UnlockablesIsItemNew recomp 00859aa0 / BG_UnlockablesClearItemNew): the value, or null when the path is not found.
    internal static bool LiveStats_ItemMarkedOld_NotRetail(byte[]? buffer, int item, bool? set)
    {
        var st = new LuiCodDdlState();
        if (buffer == null || !DDL_MoveTo(E.g_statsRootState, ref st, "itemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(item.ToString()), "markedOld"u8.ToArray()))
            return true;
        if (set is { } value)
            DDL_SetInt(ref st, value ? 1 : 0, buffer);
        return DDL_GetUInt(ref st, buffer) != 0;
    }

    // GetDStat's readers (LiveStats_GetStat 006f1380, GetStatInt64 00423f60, GetStatString 005c0870): the walked state over the local stats buffer.
    internal static void LiveStats_ReadStat_NotRetail(LuiCodDdlState state, int type, out int intValue, out ulong int64Value, out LuiCStr text)
    {
        intValue = 0;
        int64Value = 0;
        text = default;
        var buffer = E.liveStatsBuffer_notRetail;
        if (buffer == null)
            return;
        if (type == DDL_STRING_TYPE)
            text = DDL_GetString(ref state, buffer);
        else if (type == 4)
            int64Value = DDL_Buffer_ReadBits(buffer, state.absoluteOffset, 32) | (ulong)DDL_Buffer_ReadBits(buffer, state.absoluteOffset + 32, 32) << 32;
        else
            intValue = DDL_GetInt(ref state, buffer);
    }

    // GetPermanentUnlockCount's helper (recomp client seam 00587d60 [recomp-unproven]): tokens 1..PLEVEL with itemUnlocked == 0.
    internal static int BG_UnlockablesGetPermanentUnlockCount_NotRetail(byte[]? buffer)
    {
        if (buffer == null)
            return 0;
        int plevel = (int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", buffer), unused = 0;
        for (int token = 1; token <= plevel; ++token)
        {
            var st = new LuiCodDdlState();
            if (DDL_MoveTo(E.g_statsRootState, ref st, "prestigeTokens"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(token.ToString()), "itemUnlocked"u8.ToArray())
                && DDL_GetUInt(ref st, buffer) == 0)
                ++unused;
        }
        return unused;
    }

    // BG_UnlockablesGetGunXPFromBuffer (recomp 0085a3d0): ItemStats.<item>.xp.
    static int BG_UnlockablesGetGunXPFromBuffer_NotRetail(byte[]? buffer, int item)
    {
        var st = new LuiCodDdlState();
        return buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "ItemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(item.ToString()), "xp"u8.ToArray())
            ? (int)DDL_GetUInt(ref st, buffer) : 0;
    }

    // BG_UnlockablesIsItemAttachmentLockedFromBuffer (recomp 0085a4f0; t6mp 0059dd10 -> 00949690): the session gate, then unlocked and purchased
    // items compare the gun's XP with the attachment's gunLevelRows[gunLevelIndex[n]].targetXP (BG_UnlockablesGetItemAttachmentXPInternal 0085a360).
    internal static bool BG_UnlockablesIsItemAttachmentLockedFromBuffer_NotRetail(byte[]? buffer, int item, int n)
    {
        if (Sess(0x10) || Game(0x40))
            return false;
        bool pub = Sess(4) && !Sess(8);
        if (!pub && !Game(4) && !Sess(2))
            pub = !(Sess(4) && Sess(8)) || Game(0x20);
        if (!pub)
            return false;
        if (BG_UnlockablesIsItemLockedFromBuffer_NotRetail(buffer, item) || !BG_UnlockablesIsItemPurchasedFromBuffer_NotRetail(buffer, item))
            return true;
        var u = E.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x0085a4f0);
        if (info < 0 || n >= u.U8(info + BgUnlockables.item_numAttachments))
            return true;
        int xp = BG_UnlockablesGetGunXPFromBuffer_NotRetail(buffer, item);
        int target = 0;
        if (u.U8(info + BgUnlockables.item_attachments + n) != 0)
        {
            int row = u.U8(info + BgUnlockables.item_gunLevelIndex + n);
            target = u.U8(BgUnlockables.gunLevelRowsOffset + row * 8) | u.U8(BgUnlockables.gunLevelRowsOffset + row * 8 + 1) << 8;
        }
        return xp < target;
    }

    // itemStats.<item>.attachmentMarkedOld.<s_attachmentNames[attachment]> (t6mp 004646c0 maps attachment 30 to NULL; recomp client seam [recomp-unproven]).
    internal static bool LiveStats_AttachmentMarkedOld_NotRetail(byte[]? buffer, int item, int n, bool? set)
    {
        var u = E.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x00551621);
        if (buffer == null || info < 0)
            return true;
        int attachment = (sbyte)u.U8(info + BgUnlockables.item_attachments + n);
        if ((uint)attachment >= BgWeaponAttachments.s_attachmentNames.Length)
            return true;
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(E.g_statsRootState, ref st, "itemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(item.ToString()), "attachmentMarkedOld"u8.ToArray(),
                BgWeaponAttachments.s_attachmentNames[attachment]))
            return true;
        if (set is { } value)
            DDL_SetInt(ref st, value ? 1 : 0, buffer);
        return DDL_GetUInt(ref st, buffer) != 0;
    }

    static int s_cacFlagLogs;

    // Diagnostic (the first few Engine.GetPlayerStats calls): the values the class-version / warning checks compare.
    internal static void Live_LogCacFlags_NotRetail()
    {
        if (s_cacFlagLogs++ >= 4 || E.liveStatsBuffer_notRetail is not { } buffer)
            return;
        var st = new LuiCodDdlState();
        string Read(string name) => DDL_MoveToName(E.s_statsCacLoadoutsState, System.Text.Encoding.ASCII.GetBytes(name), ref st) ? DDL_GetUInt(ref st, buffer).ToString() : "(absent)";
        Live_Log($"GetPlayerStats: CacLoadouts.loadoutVersion {Read("loadoutVersion")} (dvar classVersionNumber {Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("classVersionNumber"u8))}), " +
                 $"resetWarningDisplayed {Read("resetWarningDisplayed")}, classWarningDisplayed {Read("classWarningDisplayed")}");
    }

    // BG_UnlockablesGetGunLevelRow (t6mp 00949390, recomp client seam lui_gun_level_row [recomp-unproven]): the item's gun level row for `xp` = the
    // first of its rows whose targetXP exceeds xp, else its last row. The result is the row's byte offset in the unlockable items block (rows are
    // 8 bytes at gunLevelRowsOffset: +0 targetXP, +2 rewardXP, +4 attachment, +5 rankID, +6 itemIndex), or -1 for a bad item / one without rows.
    // The current row of the local stats (ItemStats.<item>.xp, 004620C0); no stats buffer -> -1.
    static int LiveStats_GunCurrentRow_NotRetail(int item)
    {
        var buffer = Live_EnsureLocalStats_NotRetail();   // offline / system link too: the same local stats file
        var u = E.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x00949390);
        if (buffer == null || info < 0)
            return -1;
        uint first = (uint)u.I32(info + BgUnlockables.item_firstGunLevelRow);
        if (first == 0)
            return -1;
        int row = (int)(first - BgUnlockables.s_unlockableItemsAddress);   // firstGunLevelRow is a t6mp address into the block
        int xp = BG_UnlockablesGetGunXPFromBuffer_NotRetail(buffer, item);
        while (u.U8(row + 6) == item && u.U16(row) <= xp)
            row += 8;
        return u.U8(row + 6) == item ? row : row - 8;
    }

    /// <summary>0 current rank, 1 current rank XP, 2 next rank, 3 previous rank XP (t6mp 00975af0 / 00975b60 / 00975bd0 / 00975c40).</summary>
    internal static int LiveStats_GunRank_NotRetail(int what, int item)
    {
        int row = LiveStats_GunCurrentRow_NotRetail(item);
        if (row < 0)
            return 0;
        var u = E.Unlockables;
        return what switch
        {
            0 => u.U8(row + 5),
            1 => u.U16(row),
            2 => u.U8(row + 8 + 6) == item ? u.U8(row + 8 + 5) : u.U8(row + 5),
            _ => u.U8(row + 5) != 0 ? u.U16(row - 8) : 0,
        };
    }

    // stats demonwareFlags[N] [t6mp-runtime via the recomp team]: DSP promotion last shown 21 / opt-out 22, SP reminder last shown 17, Ghost upsell
    // last shown 26 / opt-out 27, voting version 7 / data 8 (0x80 voted, 0x40 opted out) / last shown 12. The member is the stats root's
    // "demonwareFlags" array; the values of the "last shown" flags are UTC seconds (NOT RETAIL: the unit is assumed; the machine's clock is the time).
    internal static uint LiveStats_DemonwareFlag_NotRetail(int index)
    {
        var st = new LuiCodDdlState();
        var buffer = E.liveStatsBuffer_notRetail;
        return buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "demonwareFlags"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(index.ToString()))
            ? DDL_GetUInt(ref st, buffer) : 0;
    }

    internal static void LiveStats_SetDemonwareFlag_NotRetail(int index, uint value)
    {
        var st = new LuiCodDdlState();
        var buffer = E.liveStatsBuffer_notRetail;
        if (buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "demonwareFlags"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(index.ToString())))
            DDL_SetInt(ref st, unchecked((int)value), buffer);
    }

    internal static uint Live_UtcSeconds_Public() => Live_UtcSeconds_NotRetail();
    static uint Live_UtcSeconds_NotRetail() => (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // A promotional popup's gate: its enable dvar is registered and set, the stats are fetched, the opt-out flag (when it has one) is clear and the
    // interval dvar's time has passed since the last-shown flag. An unset enable dvar keeps it false (the recomp team's note).
    internal static bool LivePopup_ShouldShow_NotRetail(string enableDvar, string intervalDvar, int lastShownFlag, int optOutFlag)
    {
        var enable = Dvars.Current.Dvar_FindVar(System.Text.Encoding.ASCII.GetBytes(enableDvar));
        if (enable == null || !Dvars.Dvar_GetBool(enable) || !E.liveStorageHaveAllStats || E.liveStatsBuffer_notRetail == null)
            return false;
        if (optOutFlag >= 0 && LiveStats_DemonwareFlag_NotRetail(optOutFlag) != 0)
            return false;
        var interval = Dvars.Current.Dvar_FindVar(System.Text.Encoding.ASCII.GetBytes(intervalDvar));
        long wait = interval == null ? 0 : Dvars.Dvar_GetInt(interval);
        uint last = LiveStats_DemonwareFlag_NotRetail(lastShownFlag);
        return last == 0 || Live_UtcSeconds_NotRetail() - last >= wait;
    }

    static bool s_ensuringStats;

    /// <summary>The local stats buffer, loaded or created on first use for a client that is not online (the stats file keys on the local Live user's xuid).
    /// Does not change liveStorageHaveAllStats (AreStatsFetched stays what the session says).</summary>
    internal static byte[]? Live_EnsureLocalStats_NotRetail()
    {
        var e = E;
        if (e.liveStatsBuffer_notRetail == null && !s_ensuringStats && e.g_statsDDL != 0)
        {
            s_ensuringStats = true;
            try { Live_PrepareLocalStats_NotRetail(); }
            finally { s_ensuringStats = false; }
        }
        return e.liveStatsBuffer_notRetail;
    }

    // BG_UnlockablesGetGunPLevelFromBuffer (recomp 0085a460 [recomp-unproven]): ItemStats.<item>.pLevel.
    static int BG_UnlockablesGetGunPLevelFromBuffer_NotRetail(byte[]? buffer, int item)
    {
        var st = new LuiCodDdlState();
        return buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "ItemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(item.ToString()), "pLevel"u8.ToArray())
            ? (int)DDL_GetUInt(ref st, buffer) : 0;
    }

    // BG_UnlockablesIsMaxLevelFromBuffer (recomp 00857f20): an invalid item or one without gun level rows is "max level"; a gun below prestige 2 is not;
    // else the gun's XP has passed the targetXP of every one of its rows.
    internal static bool BG_UnlockablesIsMaxLevelFromBuffer_NotRetail(byte[]? buffer, int item)
    {
        var u = E.Unlockables;
        int info = u.BG_UnlockablesGetItemInfo(item, 0x00857f20);
        if (info < 0)
            return true;
        uint first = (uint)u.I32(info + BgUnlockables.item_firstGunLevelRow);
        if (first == 0)
            return true;
        if (BG_UnlockablesGetGunPLevelFromBuffer_NotRetail(buffer, item) < 2)
            return false;
        int xp = BG_UnlockablesGetGunXPFromBuffer_NotRetail(buffer, item);
        for (int row = (int)(first - BgUnlockables.s_unlockableItemsAddress); u.U8(row + 6) == item; row += 8)
        {
            if (xp < u.U16(row))
                return false;
        }
        return true;
    }

    // =================================================================================================================
    // The challenge stat paths (recomp live_stats 007e49e0..007e4dd0 [recomp-unproven]): each moves from the stats DDL's member state to
    // <member>.<names...> and returns false at the first name that does not exist (a NULL name, as an attachment 0x1e or a group above 19, fails).
    // statType null: the path ends at the stat name. In a Zombies session (sessionModeState bit 0x10) the weapon / group / attachment paths go
    // through <...>ByGameTypeGroup.<ui_zm_gamemodegroup>.stats.
    // =================================================================================================================

    static byte[] StatPathAscii(string text) => System.Text.Encoding.ASCII.GetBytes(text);

    // LiveStats_GetGameTypeGroupString (recomp 007e4920): the ui_zm_gamemodegroup dvar's string ("" without the dvar).
    static byte[] LiveStats_GetGameTypeGroupString() => Dvars.Dvar_GetString(Dvars.Current.Dvar_FindVar("ui_zm_gamemodegroup"u8)).ToArray();

    static bool StatPath(in LuiCodDdlState from, ref LuiCodDdlState result, byte[]?[] names, byte[]? statName, byte[]? statType)
    {
        var path = new List<byte[]>(names.Length + 2);
        foreach (var name in names)
        {
            if (name == null)
                return false;
            path.Add(name);
        }
        if (statName == null)
            return false;
        path.Add(statName);
        if (statType != null)
            path.Add(statType);
        return DDL_MoveTo(from, ref result, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(path));
    }

    /// <summary>LiveStats_MoveToPlayerStatPath (recomp 007e49e0): PlayerStatsList.&lt;stat&gt;[.&lt;type&gt;].</summary>
    internal static bool LiveStats_MoveToPlayerStatPath(ref LuiCodDdlState result, byte[] statName, byte[]? statType) =>
        StatPath(E.s_statsPlayerStatsListState, ref result, [], statName, statType);

    /// <summary>LiveStats_MoveToWeaponStatPath (recomp 007e4b70 / ...Zombie 007e4b00): ItemStats.&lt;item&gt;.stats.&lt;stat&gt;[.&lt;type&gt;].</summary>
    internal static bool LiveStats_MoveToWeaponStatPath(ref LuiCodDdlState result, int weaponStatIndex, byte[] statName, byte[]? statType) =>
        StatPath(E.s_statsItemStatsState, ref result, Sess(0x10)
            ? [StatPathAscii(weaponStatIndex.ToString()), "itemStatsByGameTypeGroup"u8.ToArray(), LiveStats_GetGameTypeGroupString(), "stats"u8.ToArray()]
            : [StatPathAscii(weaponStatIndex.ToString()), "stats"u8.ToArray()], statName, statType);

    /// <summary>LiveStats_MoveToGameTypeStatPath (recomp 007e4a10): PlayerStatsByGametype.&lt;game type name&gt;.&lt;stat&gt;[.&lt;type&gt;]; a game type without a name fails.</summary>
    internal static bool LiveStats_MoveToGameTypeStatPath(ref LuiCodDdlState result, byte[] statName, byte[]? statType, int gameTypeIndex) =>
        StatPath(E.s_statsPlayerStatsByGametypeState, ref result, [E.Challenges.LiveStats_GetGameTypeName(gameTypeIndex)], statName, statType);

    /// <summary>LiveStats_MoveToGroupStatPath (recomp 007e4dd0 / ...Zombie 007e4d50): GroupStats.&lt;item group&gt;.stats.&lt;stat&gt;[.&lt;type&gt;]; a group above 19 fails.</summary>
    internal static bool LiveStats_MoveToGroupStatPath(ref LuiCodDdlState result, int groupIndex, byte[] statName, byte[]? statType)
    {
        byte[]? group = (uint)groupIndex < 0x14 ? BgUnlockables.s_itemGroupNames[groupIndex] : null;
        return StatPath(E.s_statsGroupStatsState, ref result, Sess(0x10)
            ? [group, "groupStatsByGameTypeGroup"u8.ToArray(), LiveStats_GetGameTypeGroupString(), "stats"u8.ToArray()]
            : [group, "stats"u8.ToArray()], statName, statType);
    }

    /// <summary>LiveStats_MoveToAttachmentStatPath (recomp 007e4cd0 / ...Zombie 007e4c50): Attachments.&lt;attachment&gt;.stats.&lt;stat&gt;[.&lt;type&gt;]; attachment 0x1e fails.</summary>
    internal static bool LiveStats_MoveToAttachmentStatPath(ref LuiCodDdlState result, int attachmentIndex, byte[] statName, byte[]? statType)
    {
        byte[]? attachment = attachmentIndex is >= 0 and < 0x1e ? BgWeaponAttachments.s_attachmentNames[attachmentIndex] : null;
        return StatPath(E.s_statsAttachmentsState, ref result, Sess(0x10)
            ? [attachment, "attachmentStatsByGameTypeGroup"u8.ToArray(), LiveStats_GetGameTypeGroupString(), "stats"u8.ToArray()]
            : [attachment, "stats"u8.ToArray()], statName, statType);
    }

    /// <summary>The controller's rank and prestige for the challenge tier search (LiveStats_GetRank / LiveStats_GetIntPlayerStat "plevel"): 0 without all stats.</summary>
    internal static (int Rank, int Prestige) Live_RankAndPrestige_NotRetail(int controller) => (LiveStats_GetRank_desc(controller), LiveStats_GetPrestige_desc(controller));

    // Unlock tokens in unlocks[0] (s_statsUnlocksState, t6mp 00973a10 GetCurrentTokens / 00973aa0 PurchaseItem).
    internal static int LiveStats_GetUnlockTokens_NotRetail(byte[]? buffer)
    {
        if (buffer == null || E.s_statsUnlocksState.member == 0)
            return 0;
        var st = E.s_statsUnlocksState;
        if (MemberArraySize(st.member) > 1)
        {
            var elem = new LuiCodDdlState();
            if (!DDL_MoveToIndex(st, 0, ref elem, true))
                return 0;
            st = elem;
        }
        return (int)DDL_GetUInt(ref st, buffer);
    }

    internal static void LiveStats_SetUnlockTokens_NotRetail(byte[]? buffer, int value)
    {
        if (buffer == null || E.s_statsUnlocksState.member == 0)
            return;
        var st = E.s_statsUnlocksState;
        if (MemberArraySize(st.member) > 1)
        {
            var elem = new LuiCodDdlState();
            if (!DDL_MoveToIndex(st, 0, ref elem, true))
                return;
            st = elem;
        }
        DDL_SetInt(ref st, Math.Max(0, value), buffer);
    }

    internal static bool LiveStats_SetItemPurchased_NotRetail(byte[]? buffer, int item, bool purchased)
    {
        if (buffer == null)
            return false;
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(E.g_statsRootState, ref st, "itemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(item.ToString()), "purchased"u8.ToArray()))
            return false;
        DDL_SetInt(ref st, purchased ? 1 : 0, buffer);
        return true;
    }

    // WeaponStats.<item>.optionMarkedAsOld.<option> (t6mp 00488ca0 / 00705ba0): returns true (marked old / not new) when absent.
    internal static bool LiveStats_WeaponOptionMarkedOld_NotRetail(byte[]? buffer, int item, int option, bool? set)
    {
        if (buffer == null)
            return true;
        var st = new LuiCodDdlState();
        if (!DDL_MoveTo(E.g_statsRootState, ref st, "WeaponStats"u8.ToArray(),
                System.Text.Encoding.ASCII.GetBytes(item.ToString()),
                "optionMarkedAsOld"u8.ToArray(),
                System.Text.Encoding.ASCII.GetBytes(option.ToString())))
            return true;
        if (set is { } value)
            DDL_SetInt(ref st, value ? 1 : 0, buffer);
        return DDL_GetUInt(ref st, buffer) != 0;
    }

    // Spend the first available prestige token 1..PLEVEL to permanently unlock `item` (t6mp 009783a0).
    internal static bool BG_UnlockablesSpendPrestigeToken_NotRetail(byte[]? buffer, int item)
    {
        if (buffer == null || item <= 0)
            return false;
        if (BG_UnlockablesIsItemPermanentlyUnlockedFromBuffer_NotRetail(buffer, item))
            return true;
        int plevel = Math.Min((int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", buffer), Math.Max(1, CL_GetMaxPrestige_NotRetail()));
        for (int token = 1; token <= plevel; ++token)
        {
            var st = new LuiCodDdlState();
            if (!DDL_MoveTo(E.g_statsRootState, ref st, "prestigeTokens"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(token.ToString()), "itemUnlocked"u8.ToArray()))
                continue;
            if (DDL_GetUInt(ref st, buffer) == 0)
            {
                DDL_SetInt(ref st, item, buffer);
                LiveStats_SetItemPurchased_NotRetail(buffer, item, true);
                return true;
            }
        }
        return false;
    }

    // Check if a specific prestige token (or all earned prestige tokens when tokenIndex < 0) is spent (t6mp 00978210).
    internal static bool BG_UnlockablesIsPrestigeTokenSpent_NotRetail(byte[]? buffer, int tokenIndex)
    {
        if (buffer == null)
            return false;
        if (tokenIndex >= 0)
        {
            var st = new LuiCodDdlState();
            return DDL_MoveTo(E.g_statsRootState, ref st, "prestigeTokens"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(tokenIndex.ToString()), "itemUnlocked"u8.ToArray())
                && DDL_GetUInt(ref st, buffer) != 0;
        }
        int plevel = (int)LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", buffer);
        return plevel > 0 && BG_UnlockablesGetPermanentUnlockCount_NotRetail(buffer) == 0;
    }
}
