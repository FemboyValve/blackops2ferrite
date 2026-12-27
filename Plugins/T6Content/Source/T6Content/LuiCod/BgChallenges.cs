using System.Buffers.Binary;
using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.LuiCod.BgParse;

namespace T6.Content.LuiCod;

// ============================================================================
// The MP challenge table (cl_milestone as t6mp compiles it) and the gametypes table it reads, transcribed from the
// decrypted t6mp image (an address banner above every function); the dedicated server's recovered cl_milestone.obj
// (Game/Client/Modules/cl_milestone.obj_e775e67d: BuildChallengeTable 004e5b00, a different build) and live_stats.obj
// (LiveStats_Init: `LiveStats_SetupStates(); BG_UnlockableItemsInit(); if (!(sSessionModeState & 0x10)) {
// LiveStats_InitGameTypes(); LiveStats_CheckScoreInfoTable(); Live_DoubleXPInit(); BuildChallengeTable(); ... }`)
// were read for the names and the call order: t6mp's LiveStats_Init is CEG-encrypted, which is why neither
// BuildChallengeTable (00622670) nor LiveStats_InitGameTypes (00668630) has a visible caller.
//
// The tables keep t6mp's layouts byte for byte (s_challengeTableInfo 01278840, 0x17f94 bytes; s_gameTypesTable
// 02f60118, 0x184 bytes) in managed buffers, so the CRT qsort (00a730f0) sorts the same bytes. A char * field holds a
// string handle of this class (0 = NULL; the port's stand-in for the pointer into the string table's cell; readers
// only dereference it), the .rdata name tables' pointers hold their t6mp addresses.
//
// challengeTableRow_t (0x48): +0 challengeStatName, +4 statNameHash, +8 maxVal, +0xc index, +0xe row, +0x10 rewardXP,
// +0x12 unlockLevel, +0x13 unlockItem, +0x14 unlockPLevel:4 tableNumber:3, +0x15 type, +0x18 unlockImageName,
// +0x1c unlockImageHash, +0x20 xPGroupMask, +0x24 prerequisite, +0x26 group, +0x27 isLifeTime:1 isMastery:1
// isMaxLevel:1 isItemUnlocked:1 isExpert:1 resetOnPrestige:1 setGlobalStat:1, +0x28 excludeItemsMask[8].
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>The challenge table and the gametypes table (cl_milestone / live_stats).</summary>
    public readonly BgChallenges Challenges = new();
}

internal sealed class BgChallenges
{
    // ---- s_challengeTableInfo (t6mp 01278840) ----------------------------------------------------------------------
    public const int TABLE_SIZE = 0x17f94;
    public const int ROW_SIZE = 0x48;
    const int row_challengeStatName = 0x0, row_statNameHash = 0x4, row_maxVal = 0x8, row_index = 0xc, row_row = 0xe,
        row_rewardXP = 0x10, row_unlockLevel = 0x12, row_unlockItem = 0x13, row_bits14 = 0x14, row_type = 0x15,
        row_unlockImageName = 0x18, row_unlockImageHash = 0x1c, row_xPGroupMask = 0x20, row_prerequisite = 0x24,
        row_group = 0x26, row_flags27 = 0x27, row_excludeItemsMask = 0x28;
    const int off_startIndices = 0x12000, off_numEntries = 0x120c8, off_challengeRowIndices = 0x12190,
        off_uniqueChallengeIndices = 0x12990, off_challengeCount = 0x13190, off_uniqueChallengeCount = 0x13194,
        off_itemHashNames = 0x13198, off_attachmentHashNames = 0x16198, off_groupHashNames = 0x16738,
        off_gametypeHashNames = 0x16af8, off_weaponStatHash = 0x17ef8, off_gametypeStatHash = 0x17f24,
        off_weaponChallengeHashLookup = 0x17f6c, off_gametypeChallengeHashLookup = 0x17f80;

    public readonly byte[] s_challengeTableInfo = new byte[TABLE_SIZE];

    // ---- s_gameTypesTable (t6mp 02f60118: 32 rows {refHash, hardcoreRefHash, flags} + count 02f60298) --------------
    public readonly byte[] s_gameTypesTable = new byte[0x184];
    const int GAMETYPE_ROW_SIZE = 0xc, off_gameTypeCount = 0x180;

    // ---- the .rdata name tables (t6mp addresses; ids of the pointer words) -------------------------------------------
    const uint s_weaponStatNames_Address = 0x00d49860, s_gametypeStatNames_Address = 0x00d49890;
    const uint s_challengeStatNames_Address = 0x00d498d8, s_challengeGametypeStatNames_Address = 0x00d498f0;

    /// <summary>s_weaponStatNames (t6mp 00d49860, 11).</summary>
    static readonly byte[][] s_weaponStatNames =
    [
        "kills"u8.ToArray(), "deaths"u8.ToArray(), "deathsDuringUse"u8.ToArray(), "shots"u8.ToArray(), "hits"u8.ToArray(),
        "headshots"u8.ToArray(), "timeUsed"u8.ToArray(), "used"u8.ToArray(), "challenges"u8.ToArray(), "assists"u8.ToArray(),
        "combatRecordStat"u8.ToArray(),
    ];

    /// <summary>s_gametypeStatNames (t6mp 00d49890, 18).</summary>
    static readonly byte[][] s_gametypeStatNames =
    [
        "ASSISTS"u8.ToArray(), "CUR_WIN_STREAK"u8.ToArray(), "CRUSH"u8.ToArray(), "DEATHS"u8.ToArray(), "DEFENDS"u8.ToArray(),
        "KDRATIO"u8.ToArray(), "KILL_STREAK"u8.ToArray(), "LOSSES"u8.ToArray(), "OFFENDS"u8.ToArray(), "SCORE"u8.ToArray(),
        "TIES"u8.ToArray(), "TIME_PLAYED_TOTAL"u8.ToArray(), "TOP3"u8.ToArray(), "TOP3TEAM"u8.ToArray(), "TOPPLAYER"u8.ToArray(),
        "WINS"u8.ToArray(), "WIN_STREAK"u8.ToArray(), "WLRATIO"u8.ToArray(),
    ];

    // ---- the string handles (the char * fields) ---------------------------------------------------------------------
    readonly List<byte[]> strings_ = [];

    int StringHandle(byte[]? s)
    {
        if (s == null)
            return 0;
        strings_.Add(s);
        return strings_.Count;
    }

    /// <summary>The string a char * field of the tables holds (null for NULL).</summary>
    public byte[]? StringAt(int handle) => handle == 0 ? null : strings_[handle - 1];

    static LuiCodEngine E => LuiCodEngine.Current;
    static BgUnlockables Unlockables => E.Unlockables;

    int I32(int off) => BinaryPrimitives.ReadInt32LittleEndian(s_challengeTableInfo.AsSpan(off));
    uint U32(int off) => BinaryPrimitives.ReadUInt32LittleEndian(s_challengeTableInfo.AsSpan(off));
    void W32(int off, int v) => BinaryPrimitives.WriteInt32LittleEndian(s_challengeTableInfo.AsSpan(off), v);
    ushort U16(int off) => BinaryPrimitives.ReadUInt16LittleEndian(s_challengeTableInfo.AsSpan(off));
    short I16(int off) => BinaryPrimitives.ReadInt16LittleEndian(s_challengeTableInfo.AsSpan(off));
    void W16(int off, int v) => BinaryPrimitives.WriteInt16LittleEndian(s_challengeTableInfo.AsSpan(off), (short)v);
    byte U8(int off) => s_challengeTableInfo[off];
    void W8(int off, int v) => s_challengeTableInfo[off] = (byte)v;

    public uint challengeCount => U32(off_challengeCount);                     // 0128b9d0
    public uint uniqueChallengeCount => U32(off_uniqueChallengeCount);         // 0128b9d4

    int GT_I32(int off) => BinaryPrimitives.ReadInt32LittleEndian(s_gameTypesTable.AsSpan(off));
    void GT_W32(int off, int v) => BinaryPrimitives.WriteInt32LittleEndian(s_gameTypesTable.AsSpan(off), v);

    static byte[] Cell(T6StringTable table, int row, int column) => table.GetColumnValueForRow(row, column);

    static int Strlen(byte[] s)
    {
        int n = Array.IndexOf(s, (byte)0);
        return n < 0 ? s.Length : n;
    }

    // ===========================================================================================================
    // t6mp 00668630: LiveStats_InitGameTypes: s_gameTypesTable zeroed (0x184); table = the core asset 11
    // (mp/gametypesTable.csv, 006047d0). For every row i: column 0 (0069dbd0) empty or "0" (strcmp 00555a80): skipped.
    // Else the next entry (count): refHash = Com_HashString(column 1, 0) (005baac0); column 10 I_stricmp "yes"
    // (005b9a00) equal -> flags |= 1 and hardcoreRefHash = Com_HashString(va("hc%s", column 1)); else
    // hardcoreRefHash 0. Column 9 I_stricmp "party" equal -> flags |= 4, else &= ~4. flags = (flags & ~0x3f8) |
    // ((i << 3) & 0x3f8) | 2; count++.
    // ===========================================================================================================
    public void LiveStats_InitGameTypes()
    {
        Array.Clear(s_gameTypesTable);
        var table = Unlockables.BG_GetCoreAsset_desc(11);
        for (int i = 0; i < table.RowCount; ++i)
        {
            byte[] id = Cell(table, i, 0);
            if (Strlen(id) == 0 || StrCmp(id, "0"u8) == 0)
                continue;
            int entry = GT_I32(off_gameTypeCount) * GAMETYPE_ROW_SIZE;
            byte[] name = Cell(table, i, 1);
            GT_W32(entry + 0, HashLower(name, false));
            int flags = GT_I32(entry + 8);
            if (I_stricmp(Cell(table, i, 10), "yes"u8) == 0)
            {
                flags |= 1;
                GT_W32(entry + 8, flags);
                byte[] hc = [.. "hc"u8, .. name.AsSpan(0, Strlen(name))];
                GT_W32(entry + 4, HashLower(hc, false));
            }
            else
            {
                GT_W32(entry + 4, 0);
            }
            flags = GT_I32(entry + 8);
            if (I_stricmp(Cell(table, i, 9), "party"u8) == 0)
                flags |= 4;
            else
                flags &= ~4;
            flags = (((i << 3) ^ flags) & 0x3f8) ^ flags;
            GT_W32(entry + 8, flags | 2);
            GT_W32(off_gameTypeCount, GT_I32(off_gameTypeCount) + 1);
        }
    }

    // t6mp 00555a80: strcmp (signed chars; 0 when equal).
    static int StrCmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int ca = i < a.Length ? (sbyte)a[i] : 0;
            int cb = i < b.Length ? (sbyte)b[i] : 0;
            if (ca != cb)
                return ca < cb ? -1 : 1;
            if (ca == 0)
                return 0;
        }
    }

    // ===========================================================================================================
    // t6mp 006d7360: LiveStats_GetGameTypeRefHash_desc(index): above 0x3f -> 0; 0x20..0x3f are the hardcore variants
    // of rows index - 0x20. A row without flag 2 -> 0; else its hardcoreRefHash / refHash. (No bound against the count:
    // rows past it are zero.)
    // ===========================================================================================================
    public int LiveStats_GetGameTypeRefHash_desc(int index)
    {
        if ((uint)index > 0x3f)
            return 0;
        bool hardcore = false;
        if (index >= 0x20)
        {
            hardcore = true;
            index -= 0x20;
        }
        int entry = index * GAMETYPE_ROW_SIZE;
        if ((GT_I32(entry + 8) & 2) == 0)
            return 0;
        return hardcore ? GT_I32(entry + 4) : GT_I32(entry + 0);
    }

    // ===========================================================================================================
    // t6mp 0048f3c0: LiveStats_GetGameTypeIndexFromName_desc(name): hash = Com_HashString (the tolower loop; NULL ->
    // 0); the first of the count rows whose refHash is the hash -> its index, or whose hardcoreRefHash is -> index +
    // 0x20; else -1.
    // ===========================================================================================================
    public int LiveStats_GetGameTypeIndexFromName_desc(ReadOnlySpan<byte> name, bool isNull)
    {
        int hash = HashLower(name, isNull);
        int count = GT_I32(off_gameTypeCount);
        for (int i = 0; i < count; ++i)
        {
            int entry = i * GAMETYPE_ROW_SIZE;
            if (GT_I32(entry + 0) == hash)
                return i;
            if (GT_I32(entry + 4) == hash)
                return i + 0x20;
        }
        return -1;
    }

    // ===========================================================================================================
    // t6mp 007ed4a0: CL_GetMilestoneRowNum(&table, &tableNumber, column, key): a NULL key -> -1. For n = 0..3: table =
    // the core asset n + 1 (mp/statsmilestones1..4.csv, 006047d0); a table: row = StringTable_LookupRowNumForValue(
    // table, column, key) (0048ae20); a row other than -1 -> *tableNumber = n, return it. Else -1 (the last table
    // stays in *table).
    // ===========================================================================================================
    static int CL_GetMilestoneRowNum(ref T6StringTable? table, ref int tableNumber, int column, byte[]? key)
    {
        int row = -1;
        if (key == null)
            return -1;
        for (int n = 0; n < 4; ++n)
        {
            table = Unlockables.BG_GetCoreAsset_desc(n + 1);
            if (table != null)
            {
                row = table.LookupRowNumForValue(column, System.Text.Encoding.Latin1.GetString(key, 0, Strlen(key)));
                if (row != -1)
                {
                    tableNumber = n;
                    return row;
                }
            }
        }
        return row;
    }

    // ===========================================================================================================
    // t6mp 00539c70: CL_GetChallengeType(statsType): NULL -> 5 (MILESTONE_COUNT); strcmp "global" -> 0, "group" -> 3,
    // "attachment" -> 4, "gamemode" -> 2; anything else -> 1 (a weapon challenge: the type names the item group).
    // ===========================================================================================================
    static int CL_GetChallengeType(byte[]? statsType)
    {
        if (statsType == null)
            return 5;
        if (StrCmp(statsType, "global"u8) == 0)
            return 0;
        if (StrCmp(statsType, "group"u8) == 0)
            return 3;
        if (StrCmp(statsType, "attachment"u8) == 0)
            return 4;
        return StrCmp(statsType, "gamemode"u8) == 0 ? 2 : 1;
    }

    // ===========================================================================================================
    // t6mp 00609ce0: BG_GetWeaponOptionFromName(name): hash = the tolower hash (NULL -> 0); the first valid weapon
    // option (+0x24) of s_numWeaponTableWeaponOptions whose referenceHash (+0x20) is the hash and whose referenceName
    // (+0xc) I_stricmp's equal -> its weaponOptionIndex (+0, a short); else -1.
    // ===========================================================================================================
    static int BG_GetWeaponOptionFromName(byte[] name)
    {
        int hash = HashLower(name, false);
        var t = E.WeaponAttachments;
        for (int i = 0; i < t.s_numWeaponTableWeaponOptions; ++i)
        {
            var e = t.s_weaponTableWeaponOptions[i];
            if (e.isValid && e.values.referenceHash == hash &&
                I_stricmp(e.values.referenceName ?? throw new HksTrapException(0x00609d3f, "a weapon option with a NULL referenceName"), name) == 0)
                return e.weaponOptionIndex;
        }
        return -1;
    }

    // ===========================================================================================================
    // t6mp 005a5280: StringBeginsWith_desc(prefix, s): both non-NULL, prefix non-empty and not longer than s, and
    // I_strnicmp(prefix, s, strlen(prefix)) (006977b0) == 0.
    // ===========================================================================================================
    static bool StringBeginsWith_desc(ReadOnlySpan<byte> prefix, byte[] s)
    {
        int n = prefix.Length;
        if (n == 0 || n > Strlen(s))
            return false;
        return Gsc.GscQShared.I_strnicmp(prefix, s, n) == 0;
    }

    // "true" / "yes" (I_stricmp 005b9a00) or atoi > 0 (00a7300a), for a non-empty cell.
    static bool CellIsTrue(byte[] s)
    {
        if (Strlen(s) == 0)
            return false;
        if (I_stricmp(s, "true"u8) == 0 || I_stricmp(s, "yes"u8) == 0)
            return true;
        return CRuntime.Atoi(s) > 0;
    }

    // ===========================================================================================================
    // The Steam DLC-ownership verification state (t6mp byte 0301e424, read by 00515050). Written only by the
    // verification state machine (00922970 / 00922b00, installed by 006d36d0, which also resets it to 0), started only
    // from 005724a0 (a per-frame step, after sign-in and the stats state) through 00430eb0. The port has no Steam user
    // (IT6SteamUser), so the machine never starts: the byte keeps its .bss 0.
    // ===========================================================================================================
    static bool LiveSteam_IsDlcOwnershipCheckDone_desc() => LuiCodParty.Live_DlcOwnershipCheckDone_NotRetail();   // the same state the DLC availability test reads (LiveOnline.cs)

    // ===========================================================================================================
    // t6mp 00622670: BuildChallengeTable (the call order is the server's LiveStats_Init; t6mp's is CEG-encrypted).
    //   * s_challengeTableInfo zeroed (0x17f94). weaponStatHash[i] = the tolower hash of s_weaponStatNames[i] (11;
    //     NULL -> 0); weaponChallengeHashLookup = {s_weaponStatNames, 11, weaponStatHash, s_challengeStatNames, 6}; the
    //     same for the 18 gametype stat names and {s_gametypeStatNames, 18, gametypeStatHash,
    //     s_challengeGametypeStatNames, 10}.
    //   * flag = 00515050 (the DLC-ownership check done).
    //   * For index = 0 .. 0x3ff: row = CL_GetMilestoneRowNum(&table, &tableNumber (-1), 0, va("%d", index)); no table,
    //     row -1 or tableNumber -1: skipped. type = CL_GetChallengeType(column 3); 5: skipped. The next record:
    //     index, type; statNameHash = the tolower hash of column 4; challengeStatName = column 10 (NULL when empty);
    //     unlockLevel = atoi(column 11); unlockPLevel = atoi(column 14) & 0xf; maxVal = atoi(column 2); rewardXP =
    //     atoi(column 6); row; tableNumber (bits 4..6 of +0x14); prerequisite = atoi(column 7); a non-empty column 9 ->
    //     unlockItem = BG_GetWeaponOptionFromName (00609ce0); a non-empty column 12 -> unlockImageName and its hash;
    //     with the flag, a non-empty column 22 -> xPGroupMask = Live_DoubleXPGetGroupMaskFromString (006c34f0); the
    //     flag bits (+0x27) from columns 15 (bit 5), 18 (1), 17 (2), 19 (3), 20 (4), 21 (6); column 4 starting
    //     "lifetime_" (005a5280) -> bit 0. By type: 3: ParseChallengeExceptions (007edaf0), CheckStatNames (007edce0)
    //     over the 20 groups into groupHashNames; 1: group = BG_UnlockablesGetItemGroupFromName(column 3) (0064fab0),
    //     exceptions, CheckStatNames over the group's items (006467e0, at most 0x100) into itemHashNames; 4:
    //     exceptions, the 30 attachments into attachmentHashNames; 2: exceptions, the gametype indices 0..63 with a
    //     refHash (006d7360) into gametypeHashNames; 0 with an unlockItem: exceptions; anything else: group = -1.
    //     challengeCount++.
    //   * qsort(records, challengeCount, 0x48, CompareChallengeEntries 007ed510) (00a730f0); the per-type start / count
    //     (CountWeaponChallenges 007ed630 for type 1, CountNonWeaponChallenges 007ed5b0 for 0, 2, 3, 4);
    //     challengeRowIndices all -1, then [record.index] = its position; the unique challenges (a record differing
    //     from the last unique one in statNameHash, type, group or excludeItemsMask; the first compare is against
    //     {0, type 5, group -1, zero masks}).
    // ===========================================================================================================
    public void BuildChallengeTable()
    {
        Array.Clear(s_challengeTableInfo);
        strings_.Clear();
        for (int i = 0; i < s_weaponStatNames.Length; ++i)
            W32(off_weaponStatHash + i * 4, HashLower(s_weaponStatNames[i], false));
        W32(off_weaponChallengeHashLookup + 0x0, unchecked((int)s_weaponStatNames_Address));
        W32(off_weaponChallengeHashLookup + 0x4, 0xb);
        W32(off_weaponChallengeHashLookup + 0x8, unchecked((int)(0x01278840u + off_weaponStatHash)));
        W32(off_weaponChallengeHashLookup + 0xc, unchecked((int)s_challengeStatNames_Address));
        W32(off_weaponChallengeHashLookup + 0x10, 6);
        for (int i = 0; i < s_gametypeStatNames.Length; ++i)
            W32(off_gametypeStatHash + i * 4, HashLower(s_gametypeStatNames[i], false));
        W32(off_gametypeChallengeHashLookup + 0x0, unchecked((int)s_gametypeStatNames_Address));
        W32(off_gametypeChallengeHashLookup + 0x4, 0x12);
        W32(off_gametypeChallengeHashLookup + 0x8, unchecked((int)(0x01278840u + off_gametypeStatHash)));
        W32(off_gametypeChallengeHashLookup + 0xc, unchecked((int)s_challengeGametypeStatNames_Address));
        W32(off_gametypeChallengeHashLookup + 0x10, 10);

        bool dlcCheckDone = LiveSteam_IsDlcOwnershipCheckDone_desc();
        int rec = 0;
        for (int index = 0; index < 0x400; ++index)
        {
            T6StringTable? table = null;
            int tableNumber = -1;
            byte[] key = System.Text.Encoding.ASCII.GetBytes(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            int row = CL_GetMilestoneRowNum(ref table, ref tableNumber, 0, key);
            if (table == null || row == -1 || tableNumber == -1)
                continue;
            byte[] statsType = Cell(table, row, 3);
            int type = CL_GetChallengeType(statsType);
            if (type == 5)
                continue;
            W16(rec + row_index, index);
            W8(rec + row_type, type);
            byte[] statName = Cell(table, row, 4);
            byte[] challengeStatName = Cell(table, row, 10);
            W32(rec + row_challengeStatName, Strlen(challengeStatName) == 0 ? 0 : StringHandle(challengeStatName));
            W32(rec + row_statNameHash, HashLower(statName, false));
            W8(rec + row_unlockLevel, CRuntime.Atoi(Cell(table, row, 11)));
            int pLevel = CRuntime.Atoi(Cell(table, row, 14));
            W8(rec + row_bits14, U8(rec + row_bits14) ^ ((U8(rec + row_bits14) ^ pLevel) & 0xf));
            W32(rec + row_maxVal, CRuntime.Atoi(Cell(table, row, 2)));
            W16(rec + row_rewardXP, CRuntime.Atoi(Cell(table, row, 6)));
            W16(rec + row_row, row);
            W8(rec + row_bits14, U8(rec + row_bits14) ^ (((tableNumber << 4) ^ U8(rec + row_bits14)) & 0x70));
            W16(rec + row_prerequisite, CRuntime.Atoi(Cell(table, row, 7)));
            byte[] unlockItem = Cell(table, row, 9);
            if (Strlen(unlockItem) != 0)
                W8(rec + row_unlockItem, BG_GetWeaponOptionFromName(unlockItem));
            byte[] unlockImage = Cell(table, row, 12);
            if (Strlen(unlockImage) != 0)
            {
                W32(rec + row_unlockImageName, StringHandle(unlockImage));
                W32(rec + row_unlockImageHash, HashLower(unlockImage, false));
            }
            if (dlcCheckDone)
            {
                byte[] groups = Cell(table, row, 0x16);
                if (Strlen(groups) != 0)
                    W32(rec + row_xPGroupMask, unchecked((int)LuiCodParty.Live_DoubleXPGetGroupMaskFromString(groups)));   // 00622670 -> 00646010
            }
            int flags = U8(rec + row_flags27);
            flags ^= ((CellIsTrue(Cell(table, row, 0xf)) ? 1 : 0) << 5 ^ flags) & 0x20;
            flags ^= ((CellIsTrue(Cell(table, row, 0x12)) ? 1 : 0) << 1 ^ flags) & 0x2;
            flags ^= ((CellIsTrue(Cell(table, row, 0x11)) ? 1 : 0) << 2 ^ flags) & 0x4;
            flags ^= ((CellIsTrue(Cell(table, row, 0x13)) ? 1 : 0) << 3 ^ flags) & 0x8;
            flags ^= ((CellIsTrue(Cell(table, row, 0x14)) ? 1 : 0) << 4 ^ flags) & 0x10;
            flags ^= ((CellIsTrue(Cell(table, row, 0x15)) ? 1 : 0) << 6 ^ flags) & 0x40;
            if (StringBeginsWith_desc("lifetime_"u8, statName))
                flags |= 1;
            W8(rec + row_flags27, flags);

            switch ((sbyte)U8(rec + row_type))
            {
                case 3:
                {
                    ParseChallengeExceptions(rec);
                    byte[] list = new byte[0x14];
                    for (int i = 0; i < 0x14; ++i)
                        list[i] = (byte)i;
                    CheckStatNames(rec, off_groupHashNames, list, 0x14);
                    break;
                }
                case 1:
                {
                    W8(rec + row_group, BgUnlockables.BG_UnlockablesGetItemGroupFromName(statsType));
                    ParseChallengeExceptions(rec);
                    byte[] list = new byte[0x100];
                    int n = BG_UnlockablesGetItemsByGroup((sbyte)U8(rec + row_group), list, 0x100);
                    CheckStatNames(rec, off_itemHashNames, list, n);
                    break;
                }
                case 4:
                {
                    ParseChallengeExceptions(rec);
                    byte[] list = new byte[0x1e];
                    for (int i = 0; i < 0x1e; ++i)
                        list[i] = (byte)i;
                    CheckStatNames(rec, off_attachmentHashNames, list, 0x1e);
                    break;
                }
                case 2:
                {
                    ParseChallengeExceptions(rec);
                    byte[] list = new byte[0x40];
                    int n = 0;
                    for (int i = 0; i < 0x40; ++i)
                    {
                        if (LiveStats_GetGameTypeRefHash_desc(i) != 0)
                            list[n++] = (byte)i;
                    }
                    CheckStatNames(rec, off_gametypeHashNames, list, n);
                    break;
                }
                case 0 when U8(rec + row_unlockItem) != 0:
                    ParseChallengeExceptions(rec);
                    break;
                default:
                    W8(rec + row_group, 0xff);
                    break;
            }
            rec += ROW_SIZE;
            W32(off_challengeCount, I32(off_challengeCount) + 1);
        }

        int count = I32(off_challengeCount);
        qsort(s_challengeTableInfo, 0, count, ROW_SIZE, CompareChallengeEntries);
        for (int t = 0; t < 5; ++t)
        {
            if (t == 1)
                CountWeaponChallenges(1);
            else
                CountNonWeaponChallenges(t);
        }
        for (int i = 0; i < 0x400; ++i)
            W16(off_challengeRowIndices + i * 2, -1);
        for (int i = 0; (uint)i < U32(off_challengeCount); i = (ushort)(i + 1))
            W16(off_challengeRowIndices + I16(i * ROW_SIZE + row_index) * 2, i);

        // The unique challenges: the previous unique record's statNameHash / type / group / masks (the zeroed local
        // with type 5 and group -1 first).
        int prevHash = 0, prevType = 5, prevGroup = 0xff;
        var prevMasks = new uint[8];
        uint total = U32(off_challengeCount);
        for (int i = 0; (uint)i < total; i = (ushort)(i + 1))
        {
            int r = i * ROW_SIZE;
            bool same = I32(r + row_statNameHash) == prevHash && U8(r + row_type) == prevType && U8(r + row_group) == prevGroup;
            if (same)
            {
                for (int m = 0; m < 8; ++m)
                {
                    if (prevMasks[m] != U32(r + row_excludeItemsMask + m * 4))
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (same)
                continue;
            int u = I32(off_uniqueChallengeCount);
            W16(off_uniqueChallengeIndices + u * 2, i);
            W32(off_uniqueChallengeCount, u + 1);
            prevHash = I32(r + row_statNameHash);
            prevType = U8(r + row_type);
            prevGroup = U8(r + row_group);
            for (int m = 0; m < 8; ++m)
                prevMasks[m] = U32(r + row_excludeItemsMask + m * 4);
            total = U32(off_challengeCount);
        }
    }

    // ===========================================================================================================
    // t6mp 007edc80: CL_GetChallengeRowStatName_desc (row in ESI): NULL row -> NULL; column 4 of the row's table (the
    // core asset tableNumber + 1; NULL without it); an isLifeTime row whose name is longer than 9 skips 9 characters.
    // ===========================================================================================================
    byte[]? CL_GetChallengeRowStatName_desc(int rec)
    {
        int tableNumber = (U8(rec + row_bits14) >> 4) & 7;
        var table = Unlockables.BG_GetCoreAsset_desc(tableNumber + 1);
        byte[]? name = table == null ? null : Cell(table, U16(rec + row_row), 4);
        if ((U8(rec + row_flags27) & 1) == 0 || name == null)
            return name;
        return Strlen(name) > 9 ? name[9..] : name;
    }

    // ===========================================================================================================
    // t6mp 007edaf0: ParseChallengeExceptions (row in ESI): exclude = column 8, include = column 13 of the row's table
    // (NULL without the table). Either NULL, both empty or both non-empty: nothing. Else the list is the non-empty one:
    // an exclude list starts from all-zero masks and sets bits, an include list from all-one masks and clears them.
    // Com_BeginParseSession("items") (005b7060), Com_SetSpaceDelimited(0) (005952f0); tokens (Com_ParseOnLine
    // 00530eb0) until the list pointer or the token is NULL: by the row's type (jump table 007edc6c) 0 / 1 ->
    // BG_UnlockablesGetItemIndexFromRef (00636430), 2 -> LiveStats_GetGameTypeIndexFromName_desc (0048f3c0), 3 ->
    // BG_UnlockablesGetItemGroupFromName (0064fab0), 4 -> BG_GetAttachmentIndex (00618240), other types nothing; an
    // index other than -1 sets / clears its bit (mask[index >> 5], arithmetic). Com_EndParseSession (00436bb0).
    // ===========================================================================================================
    void ParseChallengeExceptions(int rec)
    {
        int tableNumber = (U8(rec + row_bits14) >> 4) & 7;
        var table = Unlockables.BG_GetCoreAsset_desc(tableNumber + 1);
        byte[]? exclude = table == null ? null : Cell(table, U16(rec + row_row), 8);
        var table2 = Unlockables.BG_GetCoreAsset_desc(tableNumber + 1);
        byte[]? include = table2 == null ? null : Cell(table2, U16(rec + row_row), 0xd);
        if (exclude == null || include == null)
            return;
        bool excludeEmpty = Strlen(exclude) == 0, includeEmpty = Strlen(include) == 0;
        if (excludeEmpty == includeEmpty)
            return;
        byte fill = 0;
        byte[] list = exclude;
        bool set = true;
        if (!includeEmpty)
        {
            fill = 0xff;
            list = include;
            set = false;
        }
        for (int m = 0; m < 0x20; ++m)
            W8(rec + row_excludeItemsMask + m, fill);
        Com_BeginParseSession("items"u8.ToArray());
        Com_SetSpaceDelimited(false);
        var data = BgCharPtr.Of(list);
        var token = Com_ParseOnLine(ref data);
        while (!data.IsNull)
        {
            ReadOnlySpan<byte> name = token.Token;
            int index = (sbyte)U8(rec + row_type) switch
            {
                0 or 1 => Unlockables.BG_UnlockablesGetItemIndexFromRef(name),
                2 => LiveStats_GetGameTypeIndexFromName_desc(name, false),
                3 => BgUnlockables.BG_UnlockablesGetItemGroupFromName(name),
                4 => E.WeaponAttachments.BG_GetAttachmentIndex(name, false),
                _ => -1,
            };
            if (index != -1)
            {
                int word = rec + row_excludeItemsMask + (index >> 5) * 4;
                int bit = 1 << (index & 0x1f);
                W32(word, set ? I32(word) | bit : I32(word) & ~bit);
            }
            token = Com_ParseOnLine(ref data);
        }
        Com_EndParseSession();
    }

    // ===========================================================================================================
    // t6mp 007edce0: CheckStatNames(row, hashNames, list, count): a mastery / max-level / item-unlocked row (+0x27 &
    // 0xe): nothing. The stat set: gametype rows (type 2) the 18 gametype stats with 10 challenge slots, else the 11
    // weapon stats with 6. A base stat: for a lifetime row, the name (007edc80) I_stricmp's a base stat name -> done;
    // otherwise a base stat hash equal to the row's statNameHash -> 007edc80 (result unused), done. Else for each
    // listed entry e whose excludeItemsMask bit is clear: hashNames[e * slots + c] for c < slots: the row's hash already
    // there -> the table cell (00649dbd0 of column 4, unused), next entry; an empty slot (hash 0) -> {hash,
    // 007edc80(row)}, next entry.
    // ===========================================================================================================
    void CheckStatNames(int rec, int hashNames, byte[] list, int count)
    {
        if ((U8(rec + row_flags27) & 0xe) != 0)
            return;
        bool gametype = U8(rec + row_type) == 2;
        byte[][] baseNames = gametype ? s_gametypeStatNames : s_weaponStatNames;
        int hashes = gametype ? off_gametypeStatHash : off_weaponStatHash;
        int slots = gametype ? 10 : 6;
        int hash = I32(rec + row_statNameHash);
        for (int i = 0; i < baseNames.Length; ++i)
        {
            if ((U8(rec + row_flags27) & 1) != 0)
            {
                byte[] name = CL_GetChallengeRowStatName_desc(rec) ??
                              throw new HksTrapException(0x007edd56, "CheckStatNames: a NULL stat name reaches I_stricmp");
                if (I_stricmp(baseNames[i], name) == 0)
                    return;
            }
            else if (I32(hashes + i * 4) == hash)
            {
                _ = CL_GetChallengeRowStatName_desc(rec);
                return;
            }
        }
        for (uint k = 0; k < (uint)count; ++k)
        {
            int e = list[k];
            if ((I32(rec + row_excludeItemsMask + (e >> 5) * 4) & (1 << (e & 0x1f))) != 0)
                continue;
            for (int c = 0; c < slots; ++c)
            {
                int slot = hashNames + (e * slots + c) * 8;
                int h = I32(slot);
                if (h == hash)
                {
                    int tableNumber = (U8(rec + row_bits14) >> 4) & 7;
                    var table = Unlockables.BG_GetCoreAsset_desc(tableNumber + 1);
                    if (table != null)
                        _ = Cell(table, U16(rec + row_row), 4);
                    break;
                }
                if (h == 0)
                {
                    W32(slot, hash);
                    W32(slot + 4, StringHandle(CL_GetChallengeRowStatName_desc(rec)));
                    break;
                }
            }
        }
    }

    // ===========================================================================================================
    // t6mp 006467e0: BG_UnlockablesGetItemsByGroup(group, list, max): NULL list or max 0 -> 0. Items 1 .. 0xff that
    // are valid (+0xb bit 2) with group (+0x18) == group are appended while fewer than max; the count.
    // ===========================================================================================================
    static int BG_UnlockablesGetItemsByGroup(int group, byte[] list, int max)
    {
        int n = 0;
        if (max == 0)
            return 0;
        var u = Unlockables;
        for (int i = 1; i < BgUnlockables.MAX_ITEMS; ++i)
        {
            int item = BgUnlockables.ItemOffset(i);
            if (u.ItemIsValid(item) && u.I32(item + BgUnlockables.item_group) == group)
            {
                list[n++] = (byte)i;
                if ((uint)n >= (uint)max)
                    break;
            }
        }
        return n;
    }

    // ===========================================================================================================
    // t6mp 007ed510: CompareChallengeEntries(a, b): type (signed char) a - b; then group a - b; then statNameHash
    // (signed) -> -1 / 1; equal hashes of 0 -> 0; then the first differing excludeItemsMask dword (unsigned): b < a ->
    // 1, else -1; all equal: maxVal equal -> 0, b < a (unsigned) -> 1, else -1.
    // ===========================================================================================================
    int CompareChallengeEntries(int a, int b)
    {
        sbyte ta = (sbyte)U8(a + row_type), tb = (sbyte)U8(b + row_type);
        if (ta != tb)
            return ta - tb;
        sbyte ga = (sbyte)U8(a + row_group), gb = (sbyte)U8(b + row_group);
        if (ga != gb)
            return ga - gb;
        int ha = I32(a + row_statNameHash), hb = I32(b + row_statNameHash);
        if (ha != hb)
            return ha > hb ? 1 : -1;
        if (ha == 0)
            return 0;
        for (int m = 0; m < 8; ++m)
        {
            uint ma = U32(a + row_excludeItemsMask + m * 4), mb = U32(b + row_excludeItemsMask + m * 4);
            if (ma != mb)
                return mb < ma ? 1 : -1;
        }
        uint xa = U32(a + row_maxVal), xb = U32(b + row_maxVal);
        if (xa == xb)
            return 0;
        return xb < xa ? 1 : -1;
    }

    // ===========================================================================================================
    // t6mp 007ed5b0: CountNonWeaponChallenges (type in EDI; above 4: nothing): the first record of the type ->
    // startIndices[type][0] (not written when there is none); the run of records of that type from there ->
    // numEntries[type][0].
    // ===========================================================================================================
    void CountNonWeaponChallenges(int type)
    {
        if ((uint)type > 4)
            return;
        uint count = U32(off_challengeCount);
        int i = 0;
        for (; (uint)(ushort)i < count; i = (ushort)(i + 1))
        {
            if ((sbyte)U8(i * ROW_SIZE + row_type) == type)
            {
                W16(off_startIndices + type * 0x28, i);
                count = U32(off_challengeCount);
                break;
            }
        }
        int n = 0;
        for (; (uint)(ushort)i < count; i = (ushort)(i + 1), ++n)
        {
            if ((sbyte)U8(i * ROW_SIZE + row_type) != type)
                break;
        }
        W16(off_numEntries + type * 0x28, n);
    }

    // ===========================================================================================================
    // t6mp 007ed630: CountWeaponChallenges(type) (above 4: nothing): for each group g = 0..19, the first record of the
    // type with group g (searched from 0) -> startIndices[type][g] (not written when none); the run from there ->
    // numEntries[type][g].
    // ===========================================================================================================
    void CountWeaponChallenges(int type)
    {
        if ((uint)type > 4)
            return;
        for (int g = 0; g < 0x14; ++g)
        {
            uint count = U32(off_challengeCount);
            int i = 0;
            for (; (uint)(ushort)i < count; i = (ushort)(i + 1))
            {
                int r = i * ROW_SIZE;
                if ((sbyte)U8(r + row_type) == type && (sbyte)U8(r + row_group) == g)
                {
                    W16(off_startIndices + type * 0x28 + g * 2, i);
                    count = U32(off_challengeCount);
                    break;
                }
            }
            int n = 0;
            for (; (uint)(ushort)i < count; i = (ushort)(i + 1), ++n)
            {
                int r = i * ROW_SIZE;
                if ((sbyte)U8(r + row_type) != type || (sbyte)U8(r + row_group) != g)
                    break;
            }
            W16(off_numEntries + type * 0x28 + g * 2, n);
        }
    }

    // ===========================================================================================================
    // t6mp 00539b00: BG_UnlockablesGetItemGroup_desc(item): a valid item (< 0x100, != -1, +0xb bit 2) -> its group
    // (+0x18); else -1.
    // ===========================================================================================================
    static int BG_UnlockablesGetItemGroup_desc(int item)
    {
        int info = Unlockables.BG_UnlockablesGetItemInfo(item, 0x00539b10);
        return info < 0 ? -1 : Unlockables.I32(info + BgUnlockables.item_group);
    }

    // ===========================================================================================================
    // t6mp 0057d870: CL_FindChallengeForItemOption_desc(item, option): the first record (0 .. challengeCount) whose
    // unlockItem (+0x13) is the option. The item's group (00539b00) is computed for a type 1 or 3 record and kept for
    // the later ones (initially -1). A type 1 record of that group, a type 4 or a type 0: returned when the item's bit
    // of excludeItemsMask is clear; a type 3: returned when the group's bit is clear (mask word index = value >> 5,
    // arithmetic: -1 reads the dword before the masks, as retail). None: NULL (-1 here).
    // ===========================================================================================================
    public int CL_FindChallengeForItemOption_desc(int item, int option)
    {
        int group = -1;
        uint count = U32(off_challengeCount);
        for (uint i = 0; i < count; ++i)
        {
            int r = (int)i * ROW_SIZE;
            if (U8(r + row_unlockItem) != option)
                continue;
            byte type = U8(r + row_type);
            if (type == 1 || type == 3)
                group = BG_UnlockablesGetItemGroup_desc(item);
            if ((type == 1 && (sbyte)U8(r + row_group) == group) || type == 4 || type == 0)
            {
                if ((I32(r + row_excludeItemsMask + (item >> 5) * 4) & (1 << (item & 0x1f))) == 0)
                    return r;
            }
            if (type == 3 && (I32(r + row_excludeItemsMask + (group >> 5) * 4) & (1 << (group & 0x1f))) == 0)
                return r;
        }
        return -1;
    }

    // ---- read access for the server's stat / challenge code (the game assembly: GStatsChallenges.cs) ------------------------

    /// <summary>challengeTableRow_t.rewardXP (+0x10) of the record at a sorted position.</summary>
    public int RewardXp(int position) => U16(position * ROW_SIZE + row_rewardXP);

    /// <summary>challengeTableRow_t.prerequisite (+0x24): the challenge index that must be complete first, 0 for none.</summary>
    public int Prerequisite(int position) => U16(position * ROW_SIZE + row_prerequisite);

    /// <summary>challengeTableRow_t.setGlobalStat (+0x27 bit 6).</summary>
    public bool SetGlobalStat(int position) => (U8(position * ROW_SIZE + row_flags27) & 0x40) != 0;

    /// <summary>s_challengeTableInfo.challengeRowIndices[index]: the sorted position of challenge <paramref name="index"/> (below 0x400), -1 for none.</summary>
    public int PositionOfIndex(int index) => (uint)index >= 0x400 ? -1 : I16(off_challengeRowIndices + index * 2);

    /// <summary>The game type table's entry count (s_gameTypesTable.numGameTypes).</summary>
    public int GameTypeCount => GT_I32(off_gameTypeCount);

    // CL_GetChallengeStatNameByName (recomp 004e59d0) with each kind's name tables (the arms of CL_GetChallengeStatName).
    public byte[]? StatNameForWeapon(byte[]? name, int item) => StatNameByName(s_challengeTableInfo, name, item, off_itemHashNames, off_weaponStatHash, 11, 6, 0x100, (E.sessionModeState & 0x10) != 0);
    public byte[]? StatNameForAttachment(byte[]? name, int attachment) => StatNameByName(s_challengeTableInfo, name, attachment, off_attachmentHashNames, off_weaponStatHash, 11, 6, 0x1e, (E.sessionModeState & 0x10) != 0);
    public byte[]? StatNameForGroup(byte[]? name, int group) => StatNameByName(s_challengeTableInfo, name, group, off_groupHashNames, off_weaponStatHash, 11, 6, 0x14, (E.sessionModeState & 0x10) != 0);
    public byte[]? StatNameForGameType(byte[]? name, int gameType) => StatNameByName(s_challengeTableInfo, name, gameType, off_gametypeHashNames, off_gametypeStatHash, 18, 10, 0x40, (E.sessionModeState & 0x10) != 0);

    /// <summary>A record's type (+0x15) and maxVal (+8) for the lock test.</summary>
    public int RowType(int rec) => (sbyte)U8(rec + row_type);
    public uint RowMaxVal(int rec) => U32(rec + row_maxVal);

    // ---- read access for the emblem challenge links / images (Emblems.cs, Challenges.cs) ---------------------------------

    /// <summary>One challengeTableRow_t (+0x48 each, sorted by CompareChallengeEntries): the fields the emblem code reads.</summary>
    public readonly record struct ChallengeRow(int Position, int Index, int Row, int TableNumber, int Type, int Group, uint MaxVal,
        byte[]? UnlockImageName, int UnlockImageHash, int Flags, int UnlockItem, uint[] ExcludeItemsMask, uint XpGroupMask = 0,
        byte[]? ChallengeStatName = null, int StatNameHash = 0, int UnlockLevel = 0, int UnlockPLevel = 0)
    {
        public bool IsLifeTime => (Flags & 1) != 0;
        public bool IsMastery => (Flags & 2) != 0;
        public bool IsMaxLevel => (Flags & 4) != 0;
        public bool IsItemUnlocked => (Flags & 8) != 0;
        public bool IsExpert => (Flags & 0x10) != 0;
        public bool IsExcluded(int number) => (uint)number < 256 && (ExcludeItemsMask[number >> 5] & (1u << (number & 0x1f))) != 0;
    }

    /// <summary>The record at sorted position <paramref name="position"/> (0 .. challengeCount).</summary>
    public ChallengeRow RowAt(int position)
    {
        int r = position * ROW_SIZE;
        var mask = new uint[8];
        for (int i = 0; i < 8; ++i)
            mask[i] = U32(r + row_excludeItemsMask + i * 4);
        return new ChallengeRow(position, U16(r + row_index), U16(r + row_row), (U8(r + row_bits14) >> 4) & 7, (sbyte)U8(r + row_type), (sbyte)U8(r + row_group),
            U32(r + row_maxVal), StringAt(I32(r + row_unlockImageName)), I32(r + row_unlockImageHash), U8(r + row_flags27), U8(r + row_unlockItem), mask, U32(r + row_xPGroupMask),
            StringAt(I32(r + row_challengeStatName)), I32(r + row_statNameHash), U8(r + row_unlockLevel), U8(r + row_bits14) & 0xf);
    }

    /// <summary>CL_GetChallengeRowByIndex (recomp 004e56d0): the record of challenge <paramref name="index"/> (below 0x400), or null.</summary>
    public ChallengeRow? RowByIndex(int index)
    {
        if ((uint)index >= 0x400)
            return null;
        short position = I16(off_challengeRowIndices + index * 2);
        return position == -1 ? null : RowAt(position);
    }

    /// <summary>The milestone table cell (column 4: the stat name) of a record.</summary>
    public byte[] StatNameOf(in ChallengeRow row)
    {
        var table = Unlockables.BG_GetCoreAsset_desc(row.TableNumber + 1);
        return table.GetColumnValueForRow(row.Row, 4);
    }

    /// <summary>The milestone table cell of a record.</summary>
    public byte[] CellOf(in ChallengeRow row, int column) => Unlockables.BG_GetCoreAsset_desc(row.TableNumber + 1).GetColumnValueForRow(row.Row, column);

    // ===========================================================================================================
    // The challenge stat names and the current tier (the recomp's cl_milestone / live_stats [recomp-unproven]; the
    // names challenge1..challenge10 are the strings of the installed t6mp's .rdata, the pointer arrays that list
    // them are relocated at load: s_challengeStatNames = challenge1..6, s_challengeGametypeStatNames = challenge1..10).
    // ===========================================================================================================

    static readonly byte[][] s_challengeSlotNames =
    [
        "challenge1"u8.ToArray(), "challenge2"u8.ToArray(), "challenge3"u8.ToArray(), "challenge4"u8.ToArray(), "challenge5"u8.ToArray(),
        "challenge6"u8.ToArray(), "challenge7"u8.ToArray(), "challenge8"u8.ToArray(), "challenge9"u8.ToArray(), "challenge10"u8.ToArray(),
    ];

    /// <summary>
    /// CL_GetChallengeStatNameByName (recomp 004e59d0), over a table laid out like s_challengeTableInfo: a Zombies session (bit 0x10) returns the
    /// name; a name whose hash is one of the base stats (weapon 11 / gametype 18) is returned as is; else, for an item other than -1 and a
    /// non-empty name, the item's slots (hashNames + (item * slots + c) * 8, {hash, name handle}) are searched for the name's hash and the
    /// c-th challenge stat name (challenge1..) is returned; else null.
    /// </summary>
    internal static byte[]? StatNameByName(ReadOnlySpan<byte> table, byte[]? statName, int itemIndex, int hashNamesOffset, int baseHashOffset,
        int baseCount, int slots, int itemCount, bool zombies)
    {
        if (zombies)
            return statName;
        int hash = HashLower(statName ?? [], statName == null);
        for (int i = 0; i < baseCount; ++i)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(table[(baseHashOffset + i * 4)..]) == hash)
                return statName;
        }
        if (itemIndex != -1 && statName != null && statName.Length != 0 && statName[0] != 0 && (uint)itemIndex < (uint)itemCount)
        {
            for (int c = 0; c < slots; ++c)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(table[(hashNamesOffset + (itemIndex * slots + c) * 8)..]) == hash)
                    return s_challengeSlotNames[c];
            }
        }
        return null;
    }

    /// <summary>
    /// CL_GetChallengeStatName (recomp 004e5a60): the row's column 4 stat name; a weapon (1), attachment (4), group (3) or gametype (2) row
    /// maps it through the per-item name tables (StatNameByName); a lifetime row with a "lifetime_" prefix and a name longer than 9 drops
    /// the prefix. Null when a typed row has no name for the item.
    /// </summary>
    public byte[]? CL_GetChallengeStatName(in ChallengeRow row, int itemIndex)
    {
        byte[]? name = StatNameOf(row);
        int sessionBit = E.sessionModeState & 0x10;
        switch (row.Type)
        {
            case 1:
                name = StatNameByName(s_challengeTableInfo, name, itemIndex, off_itemHashNames, off_weaponStatHash, 11, 6, 0x100, sessionBit != 0);
                break;
            case 4:
                name = StatNameByName(s_challengeTableInfo, name, itemIndex, off_attachmentHashNames, off_weaponStatHash, 11, 6, 0x1e, sessionBit != 0);
                break;
            case 3:
                name = StatNameByName(s_challengeTableInfo, name, itemIndex, off_groupHashNames, off_weaponStatHash, 11, 6, 0x14, sessionBit != 0);
                break;
            case 2:
                name = StatNameByName(s_challengeTableInfo, name, itemIndex, off_gametypeHashNames, off_gametypeStatHash, 18, 10, 0x40, sessionBit != 0);
                break;
        }
        if (row.IsLifeTime && name != null && Strlen(name) > 9 && StringBeginsWith_desc("lifetime_"u8, name))
            name = name[9..];
        return name;
    }

    /// <summary>LiveStats_GetGameTypeName (recomp 007e5cc0): "hc" + the table's column 1 for a hardcore index (0x20..0x3f), else the column; null for an invalid / non-hardcore-capable game type.</summary>
    public byte[]? LiveStats_GetGameTypeName(int index)
    {
        if ((uint)index > 0x3f)
            return null;
        bool normal = index < 0x20;
        int i = normal ? index : index - 0x20;
        int flags = GT_I32(i * GAMETYPE_ROW_SIZE + 8);
        if ((flags & 2) == 0 || (!normal && (flags & 1) == 0))
            return null;
        var table = Unlockables.BG_GetCoreAsset_desc(11);
        int row = (flags >> 3) & 0x7f;
        byte[] cell = table.ColumnCount < 2 || table.RowCount <= row ? [] : Cell(table, row, 1);
        cell = cell.AsSpan(0, Strlen(cell)).ToArray();
        return normal ? cell : [.. "hc"u8, .. cell];
    }

    // FindFirstChallengeRowBSearch (recomp 004e5490): the first record of [start, start + num] (inclusive, as the search's bounds) whose statNameHash is the hash; -1 for none.
    int FindFirstChallengeRowBSearch(int start, int num, int hash)
    {
        for (int p = start; p <= start + num && p < 0x400; ++p)
        {
            if (I32(p * ROW_SIZE + row_statNameHash) == hash)
                return p;
        }
        return -1;
    }

    /// <summary>CL_FindFirstChallengeRow (recomp 004e5520): the sorted position of the first record of the type's stat hash that does not exclude the item; -1 for none.</summary>
    public int CL_FindFirstChallengeRow(int type, int statNameHash, int itemIndex)
    {
        if ((uint)type > 4)
            return -1;
        int p = FindFirstChallengeRowBSearch(I16(off_startIndices + type * 0x28) & 0xffff, I16(off_numEntries + type * 0x28) & 0xffff, statNameHash);
        if (p < 0 || itemIndex == -1)
            return p;
        for (; p < 0x400 && U16(p * ROW_SIZE + row_index) != 0 && (sbyte)U8(p * ROW_SIZE + row_type) == type && I32(p * ROW_SIZE + row_statNameHash) == statNameHash; ++p)
        {
            if (!ExcludesItem(p * ROW_SIZE, itemIndex))
                return p;
        }
        return -1;
    }

    /// <summary>CL_FindFirstWeaponChallengeRow (recomp 004e5590): the same for the weapon rows (type 1) of the item's group; -1 for none or an invalid item.</summary>
    public int CL_FindFirstWeaponChallengeRow(int statNameHash, int itemIndex)
    {
        if (itemIndex is < 1 or >= 0x100)
            return -1;
        int group = BG_UnlockablesGetItemGroup_desc(itemIndex);
        if (group is < 0 or >= 0x14)
            return -1;
        int p = FindFirstChallengeRowBSearch(I16(off_startIndices + 0x28 + group * 2) & 0xffff, I16(off_numEntries + 0x28 + group * 2) & 0xffff, statNameHash);
        if (p < 0)
            return -1;
        for (; p < 0x400 && (sbyte)U8(p * ROW_SIZE + row_group) == group && (sbyte)U8(p * ROW_SIZE + row_type) == 1 && I32(p * ROW_SIZE + row_statNameHash) == statNameHash; ++p)
        {
            if (!ExcludesItem(p * ROW_SIZE, itemIndex))
                return p;
        }
        return -1;
    }

    bool ExcludesItem(int rec, int item) => (uint)item < 256 && (U32(rec + row_excludeItemsMask + (item >> 5) * 4) & (1u << (item & 0x1f))) != 0;

    /// <summary>One record as the tier search reads it.</summary>
    internal readonly record struct Tier(int Index, int Type, int Group, int StatNameHash, uint MaxVal, int UnlockLevel, int UnlockPLevel, uint[] ExcludeItemsMask);

    /// <summary>
    /// The tier walk of LiveStats_GetCurrentChallengeIndex (installed 00860720, behaviour from the recomp team [recomp-unproven]) over the sorted
    /// records <paramref name="rows"/> from <paramref name="first"/>: a tier is allowed when the prestige is above its unlockPLevel or equal with the
    /// rank at least its unlockLevel, and it does not exclude the item; the first allowed tier, then, while its maxVal is at most the stat value, the next
    /// allowed tier with a larger maxVal (the last when there is none). Returns that tier's challenge index, or -1 for no allowed tier.
    /// </summary>
    internal static int CurrentTierIndex(IReadOnlyList<Tier> rows, int first, uint statValue, int prestige, int rank, int itemIndex)
    {
        var head = rows[first];
        int Next(int from, uint above)
        {
            for (int p = from; p < rows.Count; ++p)
            {
                var t = rows[p];
                if (t.StatNameHash != head.StatNameHash || t.Type != head.Type || t.Group != head.Group)
                    break;
                bool rankAllows = prestige > t.UnlockPLevel || (prestige == t.UnlockPLevel && rank >= t.UnlockLevel);
                bool excluded = itemIndex != -1 && (uint)itemIndex < 256 && (t.ExcludeItemsMask[itemIndex >> 5] & (1u << (itemIndex & 31))) != 0;
                if (rankAllows && !excluded && t.MaxVal > above)
                    return p;
            }
            return -1;
        }
        int tier = Next(first, 0);
        if (tier < 0)
            return -1;
        while (rows[tier].MaxVal <= statValue)
        {
            int next = Next(tier, rows[tier].MaxVal);
            if (next < 0)
                break;
            tier = next;
        }
        return rows[tier].Index;
    }

    /// <summary>The tier search from the first record of the challenge's stat (weapon rows by the item's group); -1 for none. The stat value is the one at the challenge's path.</summary>
    public int LiveStats_GetCurrentChallengeIndex(in ChallengeRow row, int itemIndex, uint statValue, int prestige, int rank)
    {
        int first = row.Type == 1 ? CL_FindFirstWeaponChallengeRow(row.StatNameHash, itemIndex) : CL_FindFirstChallengeRow(row.Type, row.StatNameHash, itemIndex);
        if (first < 0)
            return -1;
        var tiers = new List<Tier>();
        for (int p = first; p < (int)challengeCount; ++p)
        {
            var r = RowAt(p);
            tiers.Add(new Tier(r.Index, r.Type, r.Group, r.StatNameHash, r.MaxVal, r.UnlockLevel, r.UnlockPLevel, r.ExcludeItemsMask));
        }
        return CurrentTierIndex(tiers, 0, statValue, prestige, rank, itemIndex);
    }
}
