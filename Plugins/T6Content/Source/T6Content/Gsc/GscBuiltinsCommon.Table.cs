using T6.Content.LuiCod;
using T6.Content.Ui;
using static T6.Content.Gsc.GscVm;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the string-table builtins of common_functions (tablelookup, tablelookupistring, tablelookuprownum,
// tablelookupcolumnforrow, tablelookupfindcoreasset), transcribed from t6mp. Each common_functions entry is a stub
// passing instance 0 to the shared body (0083d6a0..0083d6e0); the tables come from the host
// (IGscHost.StringTable_GetAsset / BG_GetCoreAsset) and the lookups are com_stringtable's (T6StringTable).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    const int CORE_ASSET_COUNT = 17;

    static void RegisterTable()
    {
        GscNatives.Register(0x0083d6d0, GScr_TableLookup);
        GscNatives.Register(0x0083d6e0, GScr_TableLookupIString);
        GscNatives.Register(0x0083d6b0, GScr_TableLookupRowNum);
        GscNatives.Register(0x0083d6c0, GScr_TableLookupColumnForRow);
        GscNatives.Register(0x0083d6a0, GScr_TableLookupFindCoreAsset);
    }

    static IGscHost TableHost(GscInstance inst) =>
        inst.host ?? throw new GscTrapException(0x00519f20, "tablelookup: no IGscHost attached (string tables)");

    static string Latin1(ReadOnlySpan<byte> bytes) => System.Text.Encoding.Latin1.GetString(bytes);

    // ===== t6mp 008c74b0: the table parameter (eax = inst, edi = the table out) =====
    // An int: the core asset of that index (the s_coreAssets cache, unchecked in retail: an index outside 0..16 is a
    // loud trap). A string: StringTable_GetAsset_FastFile(Scr_GetString(0)). Anything else: Scr_AddString("") and
    // false (the builtin returns).
    static T6StringTable? GetTableParam(GscInstance inst)
    {
        int type = Scr_GetType(inst, 0);
        if (type == VAR_INTEGER)
        {
            int index = Scr_GetInt(inst, 0);
            if ((uint)index >= CORE_ASSET_COUNT)
                throw new GscTrapException(0x008c74cb, $"tablelookup: core asset index {index} reads outside s_coreAssets");
            return TableHost(inst).BG_GetCoreAsset(index);
        }
        if (type == VAR_STRING)
            return TableHost(inst).StringTable_GetAsset(Latin1(Scr_GetString(inst, 0)));
        Scr_AddString(inst, ""u8);
        return null;
    }

    // ===== t6mp 0062f4d0: GScr_TableLookup (0083d6d0) =====
    // (table, column1, value1, [column2, value2, [column3, value3,]] valueColumn): 4 parameters: the one-key lookup
    // (0052ed80); 6: two keys (004ebd80); 8: three keys (00633220); any other count: Scr_Error va("Incorrect number of
    // arguments (%d) passed to TableLookup!\n", count) (00bcd230) and "" (when Scr_Error returns). The result is pushed
    // with Scr_AddString.
    static void GScr_TableLookup(GscInstance inst)
    {
        T6StringTable? table = GetTableParam(inst);
        if (table == null)
            return;
        int column1 = Scr_GetInt(inst, 1);
        string value1 = Latin1(Scr_GetString(inst, 2));
        byte[] result;
        switch (Scr_GetNumParam(inst))
        {
            case 4:
                result = table.Lookup(column1, value1, Scr_GetInt(inst, 3));
                break;
            case 6:
            {
                int column2 = Scr_GetInt(inst, 3);
                string value2 = Latin1(Scr_GetString(inst, 4));
                result = table.Lookup(column1, value1, column2, value2, Scr_GetInt(inst, 5));
                break;
            }
            case 8:
            {
                int column2 = Scr_GetInt(inst, 3);
                string value2 = Latin1(Scr_GetString(inst, 4));
                int column3 = Scr_GetInt(inst, 5);
                string value3 = Latin1(Scr_GetString(inst, 6));
                result = table.Lookup(column1, value1, column2, value2, column3, value3, Scr_GetInt(inst, 7));
                break;
            }
            default:
                Scr_Error(inst, GscFormat.va(TableLookupParamCountFormat, (int)Scr_GetNumParam(inst)), false);
                result = [];
                break;
        }
        Scr_AddString(inst, result);
    }

    // t6mp 00bcd230.
    const string TableLookupParamCountFormat = "Incorrect number of arguments (%d) passed to TableLookup!\n";

    // ===== t6mp 00430e00: GScr_TableLookupIString (0083d6e0) =====
    // (table, column, value, valueColumn): the one-key lookup (0052ed80), pushed with Scr_AddIString.
    static void GScr_TableLookupIString(GscInstance inst)
    {
        T6StringTable? table = GetTableParam(inst);
        if (table == null)
            return;
        int column = Scr_GetInt(inst, 1);
        string value = Latin1(Scr_GetString(inst, 2));
        Scr_AddIString(inst, table.Lookup(column, value, Scr_GetInt(inst, 3)));
    }

    // ===== t6mp 006edf10: GScr_TableLookupRowNum (0083d6b0) =====
    // (table, column, value): Scr_AddInt(StringTable_LookupRowNumForValue) (0048ae20).
    static void GScr_TableLookupRowNum(GscInstance inst)
    {
        T6StringTable? table = GetTableParam(inst);
        if (table == null)
            return;
        int column = Scr_GetInt(inst, 1);
        string value = Latin1(Scr_GetString(inst, 2));
        Scr_AddInt(inst, table.LookupRowNumForValue(column, value));
    }

    // ===== t6mp 005bce10: GScr_TableLookupColumnForRow (0083d6c0) =====
    // (table, row, column): the cell (StringTable_GetColumnValueForRow inlined: "" outside the table or for a NULL
    // cell), pushed with Scr_AddString.
    static void GScr_TableLookupColumnForRow(GscInstance inst)
    {
        T6StringTable? table = GetTableParam(inst);
        if (table == null)
            return;
        int row = Scr_GetInt(inst, 1);
        int column = Scr_GetInt(inst, 2);
        Scr_AddString(inst, table.GetColumnValueForRow(row, column));
    }

    // ===== t6mp 00461f70: GScr_TableLookupFindCoreAsset (0083d6a0) =====
    // index = BG_GetCoreAssetIndex(Scr_GetString(0)) (00654ac0); 17 (not a core asset): Scr_AddUndefined (004099d0);
    // else Scr_AddInt(index).
    static void GScr_TableLookupFindCoreAsset(GscInstance inst)
    {
        int index = BG_GetCoreAssetIndex(Scr_GetString(inst, 0));
        if (index >= CORE_ASSET_COUNT)
            Scr_AddUndefined(inst);
        else
            Scr_AddInt(inst, index);
    }

    // ===== t6mp 00654ac0: BG_GetCoreAssetIndex =====
    // The names' hashes (h * 33 + tolower(c) from 0x1505; computed once into 029fbde0 in retail) against the name's;
    // the first index whose hash matches and whose name equals it case-insensitively (I_stricmp 005b9a00); else 17.
    static int BG_GetCoreAssetIndex(ReadOnlySpan<byte> name)
    {
        int hash = CoreAssetHash(name);
        for (int i = 0; i < CORE_ASSET_COUNT; ++i)
        {
            byte[] candidate = System.Text.Encoding.Latin1.GetBytes(BgUnlockables.s_coreAssetNames[i]);
            if (CoreAssetHash(candidate) == hash && GscQShared.I_strnicmp(candidate, name, int.MaxValue) == 0)
                return i;
        }
        return CORE_ASSET_COUNT;
    }

    // h = h * 33 + tolower(c) over the signed chars (the CRT's tolower 00a73d5d in the "C" locale: 'A'..'Z' only).
    static int CoreAssetHash(ReadOnlySpan<byte> s)
    {
        int hash = 0x1505;
        foreach (byte b in s)
        {
            int c = b >= 'A' && b <= 'Z' ? b + 0x20 : (sbyte)b;
            hash = unchecked(hash * 33 + c);
        }
        return hash;
    }
}
