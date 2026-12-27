using System.Text;
using T6.Content.Loader;

namespace T6.Content.Ui;

/// <summary>
/// A live StringTable (20 bytes: name @0, columnCount @4, rowCount @8, values @12 (StringTableCell[rows * columns],
/// 8 bytes each: string @0, hash @4, row-major), cellIndex @16 (short[rows * columns], the cell indices sorted by
/// cell hash)). The lookups are com_stringtable.obj's and the t6mp helpers the LUI bindings and UIExpressions call
/// (references: Engine/Modules/com_stringtable.obj_56d71cf8/source.cpp, Game/Client/Executable/modules/lui_cod_pc/
/// lui_cod_uiexpr_t0.cpp, lui_cod_functions_t0.cpp, lui_cod_functions_local.cpp).
/// </summary>
public sealed class T6StringTable
{
    readonly T6UiAssets assets_;

    internal T6StringTable(T6UiAssets assets, uint header)
    {
        assets_ = assets;
        Header = header;
    }

    XMemory M => assets_.Memory;

    /// <summary>The StringTable header's address in the database's address space.</summary>
    public uint Header { get; }

    public string Name => assets_.CString(M.U32(Header + L.StringTable.name));
    public int ColumnCount => M.I32(Header + L.StringTable.columnCount);
    public int RowCount => M.I32(Header + L.StringTable.rowCount);

    uint Cell(int index) => M.U32(Header + L.StringTable.values) + (uint)index * L.StringTableCell.Size;
    int CellHash(int index) => M.I32(Cell(index) + L.StringTableCell.hash);
    uint CellString(int index) => M.U32(Cell(index) + L.StringTableCell.@string);
    int CellIndexAt(int position) => M.I16(M.U32(Header + L.StringTable.cellIndex) + (uint)position * 2);

    bool CellEquals(int index, byte[] value)
    {
        uint s = CellString(index);
        return s != 0 && T6UiAssets.IStrEqual(value, assets_.CStringBytes(s));
    }

    /// <summary>The cell's stored hash (Com_HashString of its text).</summary>
    public int GetCellHash(int row, int column) => CellHash(row * ColumnCount + column);

    /// <summary>
    /// StringTable_GetColumnValueForRow (t6mp 0069dbd0, server 0x006fb000): the cell's bytes, or empty when the row or
    /// column is out of range or the cell string is null.
    /// </summary>
    public byte[] GetColumnValueForRow(int row, int column)
    {
        int columns = ColumnCount;
        if (columns <= column || RowCount <= row || row < 0 || column < 0)
            return [];
        uint s = CellString(columns * row + column);
        return s == 0 ? [] : assets_.CStringBytes(s);
    }

    /// <summary>Latin-1 view of <see cref="GetColumnValueForRow"/>.</summary>
    public string GetColumnValueForRowText(int row, int column) => Encoding.Latin1.GetString(GetColumnValueForRow(row, column));

    /// <summary>
    /// StringTable_FirstHashIndex (server 0x006fabd0, CIL125:1545-1566): the lower bound of <paramref name="hash"/>
    /// in the hash-sorted cellIndex.
    /// </summary>
    public int FirstHashIndex(int hash)
    {
        int high = RowCount * ColumnCount;
        int low = 0;
        if (0 < high)
        {
            int middle;
            do
            {
                middle = (high + low) / 2;
                if (CellHash(CellIndexAt(middle)) < hash)
                {
                    low = middle + 1;
                    middle = high;
                }
                high = middle;
            } while (low < middle);
        }
        return low;
    }

    /// <summary>
    /// StringTable_LookupRowNumForValue, one key (server 0x006fad40, com_stringtable.obj:719-767; the reference's
    /// t6mp callers use the engine body): from the first cell of Com_HashString(value) in cellIndex, the row of the
    /// first cell of that hash in the comparison column whose string equals the value (I_strnicmp); -1 once the hash
    /// changes, and -1 (with Com_PrintError) for a column outside the table.
    /// </summary>
    public int LookupRowNumForValue(int comparisonColumn, string value)
    {
        int columns = ColumnCount;
        if (columns == 0 || comparisonColumn >= columns)
            return -1;
        byte[] key = T6UiAssets.Latin1(value);
        int hash = T6UiAssets.ComHashString(key);
        int total = RowCount * columns;
        int position = FirstHashIndex(hash);
        if (position < 0)
            return -1;
        for (; position < total; ++position)
        {
            int cell = CellIndexAt(position);
            if (CellHash(cell) != hash)
                return -1;
            if (cell % columns == comparisonColumn && CellEquals(cell, key))
                return cell / columns;
        }
        return -1;
    }

    /// <summary>
    /// StringTable_LookupRowNumForValue, up to three keys (t6mp 006d1330, server 0x006fae20,
    /// com_stringtable.obj:771-840): as the one-key form on (column1, value1); a candidate row must also match
    /// value2 in column2 (when value2 is not null) and value3 in column3 (when value3 is not null), each by stored
    /// hash and I_strnicmp. Every column must be below columnCount (an unused key is passed as column -1, value null).
    /// </summary>
    public int LookupRowNumForValues(int column1, string value1, int column2, string? value2, int column3, string? value3)
    {
        int columns = ColumnCount;
        if (columns == 0 || column1 >= columns || column2 >= columns || column3 >= columns)
            return -1;
        byte[] key1 = T6UiAssets.Latin1(value1);
        byte[]? key2 = value2 is null ? null : T6UiAssets.Latin1(value2);
        byte[]? key3 = value3 is null ? null : T6UiAssets.Latin1(value3);
        int hash1 = T6UiAssets.ComHashString(key1);
        int hash2 = key2 is null ? 0 : T6UiAssets.ComHashString(key2);
        int hash3 = key3 is null ? 0 : T6UiAssets.ComHashString(key3);
        int total = RowCount * columns;
        int position = FirstHashIndex(hash1);
        if (position < 0 || position >= total)
            return -1;
        for (; position < total; ++position)
        {
            int cell = CellIndexAt(position);
            if (CellHash(cell) != hash1)
                return -1;
            if (cell % columns != column1)
                continue;
            int row = cell / columns;
            int cell2 = row * columns + column2;
            int cell3 = row * columns + column3;
            if (CellEquals(cell, key1) &&
                (key2 is null || (CellHash(cell2) == hash2 && CellEquals(cell2, key2))) &&
                (key3 is null || (CellHash(cell3) == hash3 && CellEquals(cell3, key3))))
                return row;
        }
        return -1;
    }

    /// <summary>
    /// The t6mp one-key lookup (0052ed80; StringTable_Lookup1_t6, lui_cod_uiexpr_t0.cpp:194-213): the value column of
    /// <see cref="LookupRowNumForValue"/>'s row, or empty. t6mp's form prints no error (the server's StringTable_Lookup
    /// 0x006fb030 prints one for a null table; a null table is the caller's case here).
    /// </summary>
    public byte[] Lookup(int comparisonColumn, string value, int valueColumn) =>
        GetColumnValueForRow(LookupRowNumForValue(comparisonColumn, value), valueColumn);

    /// <summary>The t6mp two-key lookup (004ebd80: 006d1330 with column3 -1 and value3 null).</summary>
    public byte[] Lookup(int column1, string value1, int column2, string value2, int valueColumn) =>
        GetColumnValueForRow(LookupRowNumForValues(column1, value1, column2, value2, -1, null), valueColumn);

    /// <summary>The t6mp three-key lookup (00633220).</summary>
    public byte[] Lookup(int column1, string value1, int column2, string value2, int column3, string value3, int valueColumn) =>
        GetColumnValueForRow(LookupRowNumForValues(column1, value1, column2, value2, column3, value3), valueColumn);

    /// <summary>
    /// StringTable_FindRows_desc (t6mp 00454620, lui_cod_functions_t0.cpp:242-277; Engine.TableFindRows 009724a0
    /// passes maxResults 0x20): the rows, in table order, whose column1 cell has value1's hash and equals it
    /// (I_stricmp) and, when value2 is not null, whose column2 cell matches value2 the same way. Empty unless the table
    /// has columns and both columns are below columnCount. When more rows match than fit, the result is the first
    /// <paramref name="maxResults"/>.
    /// </summary>
    public IReadOnlyList<int> FindRows(int maxResults, int column1, string value1, int column2 = 0, string? value2 = null)
    {
        int columns = ColumnCount;
        var rows = new List<int>();
        if (columns == 0 || column1 >= columns || column2 >= columns)
            return rows;
        byte[] key1 = T6UiAssets.Latin1(value1);
        byte[]? key2 = value2 is null ? null : T6UiAssets.Latin1(value2);
        int hash1 = T6UiAssets.ComHashString(key1);
        int hash2 = key2 is null ? 0 : T6UiAssets.ComHashString(key2);
        for (int row = 0; row < RowCount; ++row)
        {
            int c1 = column1 + columns * row;
            int c2 = column2 + columns * row;
            if (CellHash(c1) == hash1 && CellEquals(c1, key1) &&
                (key2 is null || (CellHash(c2) == hash2 && CellEquals(c2, key2))))
            {
                if (rows.Count == maxResults)
                    return rows;
                rows.Add(row);
            }
        }
        return rows;
    }

    /// <summary>
    /// t6mp 0064d1e0 (Engine.TableLookupColumnNumForValue 00972350, lui_cod_functions_local.cpp:1333-1370): -1 when
    /// the table has no columns or row &gt;= rowCount (a negative row is not rejected); else the highest column whose
    /// cell in that row has the value's hash and equals it (I_stricmp), else -1.
    /// </summary>
    public int LookupColumnNumForValue(int row, string value)
    {
        int columns = ColumnCount;
        if (columns == 0 || row >= RowCount)
            return -1;
        byte[] key = T6UiAssets.Latin1(value);
        int hash = T6UiAssets.ComHashString(key);
        for (int c = columns - 1; c >= 0; --c)
        {
            int cell = c + row * columns;
            if (CellHash(cell) == hash && CellEquals(cell, key))
                return c;
        }
        return -1;
    }
}

public sealed partial class T6UiAssets
{
    const int StringTableCacheSize = 0x10;

    // s_stringTableCacheData (server 029xxxxx, stringTableCache_t): cacheEntries[16] {nameHash, asset, fileName} and
    // the MRU list cacheEntryList[16] of pointers into them (null = unused).
    sealed class StringTableCacheEntry
    {
        public int NameHash;
        public uint Asset;
    }

    readonly StringTableCacheEntry[] stringTableCacheEntries_ = new StringTableCacheEntry[StringTableCacheSize];
    readonly StringTableCacheEntry?[] stringTableCacheList_ = new StringTableCacheEntry?[StringTableCacheSize];

    /// <summary>
    /// StringTable_GetAsset_FastFile (t6mp 00519f20, server 0x006fb320, com_stringtable.obj:422-540): a name longer
    /// than 0x100 bytes is looked up directly (with a warning); otherwise the 16-entry MRU cache is searched for an
    /// entry whose hash (h = h * 33 + c from 0x1505 over the ASCII-lowercased name) matches and whose asset's name
    /// equals the lowercased name exactly (I_strcmp): a hit moves to the front and returns its cached header. A miss
    /// takes the first unused entry (or the last one), moves it to the front and stores
    /// DB_FindXAssetHeader(ASSET_TYPE_STRINGTABLE, name) (the original name; a missing table becomes a default stub,
    /// a copy of mp/defaultStringTable.csv). The cache is never cleared, as in retail.
    /// </summary>
    public T6StringTable GetStringTable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        byte[] raw = Latin1(name);
        if (raw.Length > 0x100)
            return new T6StringTable(this, db_.FindXAssetHeader(XAssetType.StringTable, name));
        byte[] lower = raw.Length > 0xff ? raw[..0xff] : (byte[])raw.Clone();   // I_strncpyz(local_100, name, 0x100)
        for (int i = 0; i < lower.Length; ++i)
        {
            if (lower[i] - 0x41U < 0x1a)
                lower[i] += 0x20;
        }
        int hash = 0x1505;
        foreach (byte b in lower)
            hash = unchecked(hash * 0x21 + (sbyte)b);

        int index = 0;
        StringTableCacheEntry? entry = null;
        for (; index < StringTableCacheSize; ++index)
        {
            entry = stringTableCacheList_[index];
            if (entry is null)
            {
                entry = stringTableCacheEntries_[index];
                break;
            }
            if (entry.NameHash == hash && entry.Asset != 0 && Memory.U32(entry.Asset + L.StringTable.name) is var n and not 0 &&
                CStringBytes(n).AsSpan().SequenceEqual(lower))
            {
                if (index != 0)
                {
                    Array.Copy(stringTableCacheList_, 0, stringTableCacheList_, 1, index);
                    stringTableCacheList_[0] = entry;
                }
                return new T6StringTable(this, entry.Asset);
            }
        }
        int move = index < 0xf ? index : 0xf;
        if (move != 0)
            Array.Copy(stringTableCacheList_, 0, stringTableCacheList_, 1, move);
        stringTableCacheList_[0] = entry!;
        uint header = db_.FindXAssetHeader(XAssetType.StringTable, name);
        entry!.Asset = header;
        entry.NameHash = hash;
        return new T6StringTable(this, header);
    }

    /// <summary>Every live StringTable, in registry hash order (no in-use mark, no cache use).</summary>
    public IEnumerable<T6StringTable> StringTables =>
        db_.AssetsOfType(XAssetType.StringTable).Select(e => new T6StringTable(this, e.Header));
}
