using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.LuiCod.BgParse;

namespace T6.Content.LuiCod;

// ============================================================================
// bg_weapons_attachment as t6mp runs it: the attachment / weapon-option table loaded from mp/attachmenttable.csv
// (BG_LoadWeaponAttachmentTable, run at the head of every BG_UnlockableItemsInit) and the lookups the unlockables
// read. Transcribed from the decrypted t6mp image (an address banner above every function); the engine's recovered
// bg_weapons_attachment.obj (Game/Shared/Modules/bg_weapons_attachment.obj_f4c02c0e, a different build) was read for
// the names and layouts (ghidra_types.h AttachmentTableEntry / WeaponOptionTableEntry / WeaponAttachmentTableEntry).
//
// Globals (t6mp .bss / .data): s_attachmentNames 0104b860 (30), s_attachmentPointNames 0104b8d8 (6),
// s_attachmentGroupName "attachment" 0104b8f0, s_weaponOptionGroupName "weaponoption" 0104b8f4,
// s_weaponOptionGroupNames 0104b8f8 (6), firstTime 0104b91c (.data 1), s_attachmentNameHashes 0326bd78 (30),
// s_weaponOptionGroupCounts 0326bd60 (6), s_weaponOptionGroupIndices 0326bdf0 ([6][100]),
// s_weaponTableAttachments 0326c750 (0x38 each, at most 30), s_weaponTableWeaponOptions 0326cde0 (0x28 each, 100),
// s_numWeaponTableAttachments 0326dd80, s_numWeaponTableWeaponOptions 0326dd84.
// Strings are the table cells (or the .rdata names), kept as byte arrays (null = NULL).
// ============================================================================

/// <summary>WeaponAttachmentTableEntry (0x1c bytes in t6mp: +0 displayName, +4 referenceName, +8 pointName,
/// +0xc imageName, +0x10 description, +0x14 allocationCost, +0x15 count, +0x16 unlockLvl, +0x17 unlockPLevel:7 /
/// isElite:1, +0x18 referenceHash).</summary>
internal sealed class BgWeaponAttachmentTableEntry
{
    public byte[]? displayName, referenceName, pointName, imageName, description;
    public sbyte allocationCost, count, unlockLvl;
    public byte unlockPLevelIsElite;
    public int referenceHash;

    public int unlockPLevel => unlockPLevelIsElite & 0x7f;
    public bool isElite => (unlockPLevelIsElite & 0x80) != 0;

    public void Clear()
    {
        displayName = referenceName = pointName = imageName = description = null;
        allocationCost = count = unlockLvl = 0;
        unlockPLevelIsElite = 0;
        referenceHash = 0;
    }
}

/// <summary>AttachmentTableEntry (0x38 bytes: +0 attachmentIndex, +4 attachmentPointIndex, +8 values,
/// +0x28 compatibleAttachments, +0x30 isValid).</summary>
internal sealed class BgAttachmentTableEntry
{
    public int attachmentIndex;
    public int attachmentPointIndex;
    public readonly BgWeaponAttachmentTableEntry values = new();
    public ulong compatibleAttachments;
    public bool isValid;
}

/// <summary>WeaponOptionTableEntry (0x28 bytes: +0 weaponOptionIndex, +2 subOptionIndex, +4 weaponOptionGroup,
/// +8 values, +0x24 isValid).</summary>
internal sealed class BgWeaponOptionTableEntry
{
    public short weaponOptionIndex;
    public short subOptionIndex;
    public int weaponOptionGroup;
    public readonly BgWeaponAttachmentTableEntry values = new();
    public bool isValid;

    public void Clear()
    {
        weaponOptionIndex = subOptionIndex = 0;
        weaponOptionGroup = 0;
        values.Clear();
        isValid = false;
    }
}

internal sealed class BgWeaponAttachments
{
    public const int ATTACHMENT_COUNT = 0x1e;          // eAttachment: ATTACHMENT_INVALID is 0x1e in t6mp's lookups
    public const int ATTACHMENT_POINT_COUNT = 6;
    public const int WEAPONOPTION_GROUP_COUNT = 6;
    public const int MAX_WEAPON_OPTIONS = 100;

    /// <summary>s_attachmentNames (t6mp 0104b860).</summary>
    public static readonly byte[][] s_attachmentNames =
    [
        "none"u8.ToArray(), "acog"u8.ToArray(), "dualclip"u8.ToArray(), "dualoptic"u8.ToArray(), "dw"u8.ToArray(),
        "extbarrel"u8.ToArray(), "extclip"u8.ToArray(), "extramags"u8.ToArray(), "fastads"u8.ToArray(),
        "fastreload"u8.ToArray(), "fmj"u8.ToArray(), "gl"u8.ToArray(), "grip"u8.ToArray(), "holo"u8.ToArray(),
        "ir"u8.ToArray(), "is"u8.ToArray(), "longbreath"u8.ToArray(), "mk"u8.ToArray(), "mms"u8.ToArray(),
        "rangefinder"u8.ToArray(), "reflex"u8.ToArray(), "rf"u8.ToArray(), "sf"u8.ToArray(), "silencer"u8.ToArray(),
        "stackfire"u8.ToArray(), "stalker"u8.ToArray(), "steadyaim"u8.ToArray(), "swayreduc"u8.ToArray(),
        "tacknife"u8.ToArray(), "vzoom"u8.ToArray(),
    ];

    /// <summary>s_attachmentPointNames (t6mp 0104b8d8).</summary>
    public static readonly byte[][] s_attachmentPointNames =
    [
        "none"u8.ToArray(), "top"u8.ToArray(), "bottom"u8.ToArray(), "trigger"u8.ToArray(), "muzzle"u8.ToArray(),
        "gunperk"u8.ToArray(),
    ];

    /// <summary>s_weaponOptionGroupNames (t6mp 0104b8f8).</summary>
    public static readonly byte[][] s_weaponOptionGroupNames =
    [
        "camo"u8.ToArray(), "tag"u8.ToArray(), "emblem"u8.ToArray(), "reticle"u8.ToArray(), "lens"u8.ToArray(),
        "reticle_color"u8.ToArray(),
    ];

    static readonly byte[] s_attachmentGroupName = "attachment"u8.ToArray();      // 0104b8f0 -> 00c10ad0
    static readonly byte[] s_weaponOptionGroupName = "weaponoption"u8.ToArray();  // 0104b8f4 -> 00c2b4d4
    const string AttachmentTableName = "mp/attachmenttable.csv";                  // 00bed574

    public bool firstTime = true;                                                   // 0104b91c
    public readonly int[] s_attachmentNameHashes = new int[ATTACHMENT_COUNT];       // 0326bd78
    public readonly int[] s_weaponOptionGroupCounts = new int[WEAPONOPTION_GROUP_COUNT];            // 0326bd60
    public readonly int[] s_weaponOptionGroupIndices = new int[WEAPONOPTION_GROUP_COUNT * MAX_WEAPON_OPTIONS]; // 0326bdf0
    public readonly BgAttachmentTableEntry[] s_weaponTableAttachments =
        [.. Enumerable.Range(0, ATTACHMENT_COUNT).Select(_ => new BgAttachmentTableEntry())];   // 0326c750
    public readonly BgWeaponOptionTableEntry[] s_weaponTableWeaponOptions =
        [.. Enumerable.Range(0, MAX_WEAPON_OPTIONS).Select(_ => new BgWeaponOptionTableEntry())]; // 0326cde0
    public int s_numWeaponTableAttachments;                                         // 0326dd80
    public int s_numWeaponTableWeaponOptions;                                       // 0326dd84

    static LuiCodEngine E => LuiCodEngine.Current;

    static T6UiAssets Assets =>
        E.Assets ?? throw new HksTrapException(0x00519f20, "no XAsset database is attached (LuiCodEngine.Assets)");

    static byte[] Cell(T6StringTable table, int row, int column) => table.GetColumnValueForRow(row, column);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005a47b0: BG_LoadWeaponAttachmentTable (the caller's pushed argument is not read): the attachment and
    // weapon-option counts = 0; G_ExitAfterConnectPaths (0043b6d0) returns. The first call hashes s_attachmentNames
    // into s_attachmentNameHashes (tolower loop; NULL -> 0). table = StringTable_GetAsset_FastFile
    // ("mp/attachmenttable.csv") (004976f0); no columns or no rows: Com_Error(ERR_DROP, "\x15Couldn't load file or
    // file is invalid '%s'") (004ecfd0). Every row whose column 2 is "attachment" (I_stricmp) is parsed into the next
    // s_weaponTableAttachments entry (009552d0) until 30 have been counted (the count includes rows whose reference
    // is unknown; such an entry is overwritten by the next row). Then the weapon options (00955430).
    // ---------------------------------------------------------------------------------------------------------------
    public void BG_LoadWeaponAttachmentTable()
    {
        s_numWeaponTableAttachments = 0;
        s_numWeaponTableWeaponOptions = 0;
        if (LuiCodGamerProfile.G_ExitAfterConnectPaths())
            return;
        if (firstTime)
        {
            firstTime = false;
            for (int i = 0; i < ATTACHMENT_COUNT; ++i)
                s_attachmentNameHashes[i] = HashLower(s_attachmentNames[i], false);
        }
        T6StringTable table = Assets.GetStringTable(AttachmentTableName);
        if (table.ColumnCount == 0 || table.RowCount == 0)
            T6.Content.Lui.Lui.Com_Error(1, "\x15" + $"Couldn't load file or file is invalid '{AttachmentTableName}'");
        int count = 0;
        for (int row = 0; row < table.RowCount; ++row)
        {
            if (I_stricmp(Cell(table, row, 2), s_attachmentGroupName) != 0)
                continue;
            if (count >= ATTACHMENT_COUNT)
                break;
            var entry = s_weaponTableAttachments[s_numWeaponTableAttachments];
            BG_ParseAttachmentTableRow_desc(table, row, entry, ref count);
            if (entry.attachmentIndex != ATTACHMENT_COUNT)
                ++s_numWeaponTableAttachments;
        }
        BG_LoadWeaponOptionTable_desc(table);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009551d0 (values in ESI, row in EDI, table on the stack): the shared row fields: referenceName = column 4
    // and referenceHash its tolower hash (NULL -> 0), pointName = column 1, displayName = column 3, imageName =
    // column 6, description = column 7, allocationCost = atoi(column 12), count = atoi(column 5), unlockLvl =
    // atoi(column 13), unlockPLevel (low 7 bits) = atoi(column 14), isElite (bit 7) = atoi(column 18).
    // ---------------------------------------------------------------------------------------------------------------
    static void BG_ParseWeaponAttachmentTableEntry_desc(T6StringTable table, int row, BgWeaponAttachmentTableEntry values)
    {
        values.referenceName = Cell(table, row, 4);
        values.referenceHash = HashLower(values.referenceName, false);
        values.pointName = Cell(table, row, 1);
        values.displayName = Cell(table, row, 3);
        values.imageName = Cell(table, row, 6);
        values.description = Cell(table, row, 7);
        values.allocationCost = (sbyte)Atoi(Cell(table, row, 12));
        values.count = (sbyte)Atoi(Cell(table, row, 5));
        values.unlockLvl = (sbyte)Atoi(Cell(table, row, 13));
        int plevel = Atoi(Cell(table, row, 14));
        values.unlockPLevelIsElite = (byte)((values.unlockPLevelIsElite & 0x80) | (plevel & 0x7f));
        int elite = Atoi(Cell(table, row, 18));
        values.unlockPLevelIsElite = (byte)(((elite << 7) & 0xff) | (values.unlockPLevelIsElite & 0x7f));
    }

    static int Atoi(byte[] s) => LuiCodSeam.atoi(LuiCStr.Copy(s));

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009552d0 (row in EAX; table, entry, &count on the stack): the shared fields (009551d0); attachmentIndex =
    // the s_attachmentNameHashes index of Com_HashString(referenceName) (005baac0; NULL / "" -> 0x1e);
    // attachmentPointIndex = BG_GetAttachmentPointIndex(pointName) (00479080); referenceName / pointName are replaced
    // by the .rdata names (NULL for 0x1e / 6). compatibleAttachments = 0, then column 11 is parsed (Com_BeginParseSession
    // "compatibleAttachments", not space delimited, Com_ParseOnLine): each token's tolower hash (an empty token is
    // 0x1e) found in s_attachmentNameHashes (else 0x1e) sets that bit (__allshl 00a777f0: 1 << index, 64 bits).
    // isValid = 1; (*count)++.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_ParseAttachmentTableRow_desc(T6StringTable table, int row, BgAttachmentTableEntry entry, ref int count)
    {
        BG_ParseWeaponAttachmentTableEntry_desc(table, row, entry.values);
        byte[]? reference = entry.values.referenceName;
        int index = ATTACHMENT_COUNT;
        if (reference != null && reference.Length > 0)
        {
            int hash = HashLower(reference, false);
            for (int i = 0; i < ATTACHMENT_COUNT; ++i)
            {
                if (s_attachmentNameHashes[i] == hash)
                {
                    index = i;
                    break;
                }
            }
        }
        entry.attachmentIndex = index;
        entry.attachmentPointIndex = BG_GetAttachmentPointIndex(entry.values.pointName);
        entry.values.referenceName = index == ATTACHMENT_COUNT ? null : s_attachmentNames[index];
        entry.values.pointName = entry.attachmentPointIndex == ATTACHMENT_POINT_COUNT ? null : s_attachmentPointNames[entry.attachmentPointIndex];
        entry.compatibleAttachments = 0;
        byte[] list = Cell(table, row, 11);
        Com_BeginParseSession("compatibleAttachments"u8.ToArray());
        Com_SetSpaceDelimited(false);
        var data = BgCharPtr.Of(list);
        var token = Com_ParseOnLine(ref data);
        while (!data.IsNull)
        {
            var t = token.Token;
            int a = ATTACHMENT_COUNT;
            if (t.Length > 0)
            {
                int hash = HashLower(t, false);
                for (int i = 0; i < ATTACHMENT_COUNT; ++i)
                {
                    if (s_attachmentNameHashes[i] == hash)
                    {
                        a = i;
                        break;
                    }
                }
            }
            entry.compatibleAttachments |= 1UL << a;
            token = Com_ParseOnLine(ref data);
        }
        Com_EndParseSession();
        entry.isValid = true;
        ++count;
    }

    // t6mp 00479080: BG_GetAttachmentPointIndex(name): NULL / "" -> 6; the s_attachmentPointNames index that strcmp's
    // equal (00555a80, case-sensitive), else 6.
    public static int BG_GetAttachmentPointIndex(byte[]? name)
    {
        if (name == null || name.Length == 0)
            return ATTACHMENT_POINT_COUNT;
        for (int i = 0; i < ATTACHMENT_POINT_COUNT; ++i)
        {
            if (I_strcmp(name, s_attachmentPointNames[i]) == 0)
                return i;
        }
        return ATTACHMENT_POINT_COUNT;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955430 (table on the stack; NULL returns): s_weaponTableWeaponOptions zeroed (0xfa0 bytes). Every row whose
    // column 2 is "weaponoption" (I_stricmp), while fewer than 100 have been taken: the shared fields (009551d0),
    // weaponOptionIndex = the running count, weaponOptionGroup = the s_weaponOptionGroupNames index of pointName
    // (00955160: I_stricmp; NULL / "" / unknown -> 6), isValid when the group is not 6; the count and
    // s_numWeaponTableWeaponOptions + 1. Then s_weaponOptionGroupIndices (0x960 bytes) and s_weaponOptionGroupCounts
    // zeroed; per group the valid options of that group get subOptionIndex = their rank in the group and are listed
    // in s_weaponOptionGroupIndices[group][rank]; the group count is stored.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_LoadWeaponOptionTable_desc(T6StringTable table)
    {
        foreach (var o in s_weaponTableWeaponOptions)
            o.Clear();
        short taken = 0;
        for (int row = 0; row < table.RowCount; ++row)
        {
            if (I_stricmp(Cell(table, row, 2), s_weaponOptionGroupName) != 0)
                continue;
            if (MAX_WEAPON_OPTIONS <= taken)
                break;
            var e = s_weaponTableWeaponOptions[s_numWeaponTableWeaponOptions];
            BG_ParseWeaponAttachmentTableEntry_desc(table, row, e.values);
            e.weaponOptionIndex = taken;
            e.weaponOptionGroup = BG_GetWeaponOptionGroupIndex_desc(e.values.pointName);
            if (e.weaponOptionGroup != WEAPONOPTION_GROUP_COUNT)
                e.isValid = true;
            ++taken;
            ++s_numWeaponTableWeaponOptions;
        }
        Array.Clear(s_weaponOptionGroupIndices);
        Array.Clear(s_weaponOptionGroupCounts);
        for (int g = 0; g < WEAPONOPTION_GROUP_COUNT; ++g)
        {
            short n = 0;
            for (int i = 0; i < s_numWeaponTableWeaponOptions; ++i)
            {
                var e = s_weaponTableWeaponOptions[i];
                if (e.isValid && e.weaponOptionGroup == g)
                {
                    e.subOptionIndex = n;
                    s_weaponOptionGroupIndices[g * MAX_WEAPON_OPTIONS + n] = i;
                    ++n;
                }
            }
            s_weaponOptionGroupCounts[g] = n;
        }
    }

    // t6mp 00955160 (name in EDI): NULL / "" -> 6; the s_weaponOptionGroupNames index that I_stricmp's equal, else 6.
    static int BG_GetWeaponOptionGroupIndex_desc(byte[]? name)
    {
        if (name == null || name.Length == 0)
            return WEAPONOPTION_GROUP_COUNT;
        for (int i = 0; i < WEAPONOPTION_GROUP_COUNT; ++i)
        {
            if (I_stricmp(name, s_weaponOptionGroupNames[i]) == 0)
                return i;
        }
        return WEAPONOPTION_GROUP_COUNT;
    }

    // t6mp 00618240: BG_GetAttachmentIndex(name): NULL / "" -> 0x1e; the s_attachmentNameHashes index of
    // Com_HashString(name) (005baac0), else 0x1e.
    public int BG_GetAttachmentIndex(ReadOnlySpan<byte> name, bool isNull)
    {
        if (isNull || name.Length == 0 || name[0] == 0)
            return ATTACHMENT_COUNT;
        int hash = HashLower(name, false);
        for (int i = 0; i < ATTACHMENT_COUNT; ++i)
        {
            if (s_attachmentNameHashes[i] == hash)
                return i;
        }
        return ATTACHMENT_COUNT;
    }

    // t6mp 006b83c0: BG_GetAttachmentPointIndexFromAttachment_desc(attachment): the attachmentPointIndex of the first
    // valid s_weaponTableAttachments entry (of s_numWeaponTableAttachments) whose attachmentIndex is the attachment,
    // else 6.
    public int BG_GetAttachmentPointIndexFromAttachment(int attachment)
    {
        for (int i = 0; i < s_numWeaponTableAttachments; ++i)
        {
            var e = s_weaponTableAttachments[i];
            if (e.isValid && e.attachmentIndex == attachment)
                return e.attachmentPointIndex;
        }
        return ATTACHMENT_POINT_COUNT;
    }

    // t6mp 006701b0: the attachment's allocationCost (movsx of entry + 0x1c): an index below 0 or at / past
    // s_numWeaponTableAttachments, an invalid entry or an index >= 0x1e -> 0. (Note: t6mp indexes the table by the
    // attachment number itself, not by a search.)
    public int BG_GetAttachmentAllocationCost_desc(int attachment)
    {
        if (attachment < 0 || attachment >= s_numWeaponTableAttachments)
            return 0;
        var e = s_weaponTableAttachments[attachment];
        if (!e.isValid || attachment >= ATTACHMENT_COUNT)
            return 0;
        return e.values.allocationCost;
    }
}
