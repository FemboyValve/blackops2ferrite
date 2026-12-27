using T6.Content.Loader;

namespace T6.Content.Ui;

/// <summary>
/// One FontIconEntry (24 bytes: fontIconName {string @0, hash @4}, fontIconMaterialHandle @8, fontIconSize @12,
/// xScale @16, yScale @20).
/// </summary>
public readonly record struct T6FontIconEntry(uint Address, string Name, int Hash, uint Material, string MaterialName,
    int Size, float XScale, float YScale);

/// <summary>One FontIconAlias (8 bytes: aliasHash @0, buttonHash @4).</summary>
public readonly record struct T6FontIconAlias(int AliasHash, int ButtonHash);

/// <summary>
/// A live FontIcon file (20 bytes: name @0, numEntries @4, numAliasEntries @8, fontIconEntry @12, fontIconAlias @16);
/// the entries are sorted by name hash and the aliases by alias hash (R_GetFontIconEntryByHash / R_GetFontAliasEntry
/// binary-search them).
/// </summary>
public sealed class T6FontIcon
{
    readonly T6UiAssets assets_;

    internal T6FontIcon(T6UiAssets assets, uint header)
    {
        assets_ = assets;
        Header = header;
    }

    XMemory M => assets_.Memory;

    public uint Header { get; }
    public string Name => assets_.CString(M.U32(Header + L.FontIcon.name));
    public int NumEntries => M.I32(Header + L.FontIcon.numEntries);
    public int NumAliasEntries => M.I32(Header + L.FontIcon.numAliasEntries);

    internal uint EntryAddress(int index) => M.U32(Header + L.FontIcon.fontIconEntry) + (uint)(index * L.FontIconEntry.Size);
    internal int EntryHash(int index) => M.I32(EntryAddress(index) + L.FontIconEntry.fontIconName + L.FontIconName.hash);
    internal int EntrySize(int index) => M.I32(EntryAddress(index) + L.FontIconEntry.fontIconSize);

    internal T6FontIconEntry Entry(uint e)
    {
        uint material = M.U32(e + L.FontIconEntry.fontIconMaterialHandle);
        return new T6FontIconEntry(e, assets_.CString(M.U32(e + L.FontIconEntry.fontIconName + L.FontIconName.@string)),
            M.I32(e + L.FontIconEntry.fontIconName + L.FontIconName.hash), material,
            material == 0 ? "" : new T6UiMaterial(assets_, material).Name, M.I32(e + L.FontIconEntry.fontIconSize),
            M.F32(e + L.FontIconEntry.xScale), M.F32(e + L.FontIconEntry.yScale));
    }

    public IReadOnlyList<T6FontIconEntry> Entries => [.. Enumerable.Range(0, NumEntries).Select(i => Entry(EntryAddress(i)))];

    public IReadOnlyList<T6FontIconAlias> Aliases =>
    [
        .. Enumerable.Range(0, NumAliasEntries).Select(i =>
        {
            uint a = M.U32(Header + L.FontIcon.fontIconAlias) + (uint)(i * L.FontIconAlias.Size);
            return new T6FontIconAlias(M.I32(a + L.FontIconAlias.aliasHash), M.I32(a + L.FontIconAlias.buttonHash));
        }),
    ];

    internal int AliasHash(int index) =>
        M.I32(M.U32(Header + L.FontIcon.fontIconAlias) + (uint)(index * L.FontIconAlias.Size) + L.FontIconAlias.aliasHash);

    internal int AliasButtonHash(int index) =>
        M.I32(M.U32(Header + L.FontIcon.fontIconAlias) + (uint)(index * L.FontIconAlias.Size) + L.FontIconAlias.buttonHash);
}

/// <summary>
/// R_GetFontIconEntryInfo's result: the icon material and the width/height scales (of the font's pixel height),
/// plus the entry it came from (null when it fell back to $default with scale 1).
/// </summary>
public readonly record struct T6FontIconInfo(T6UiMaterial Material, float Width, float Height, T6FontIconEntry? Entry);

public sealed partial class T6UiAssets
{
    // rgp.fontIconHandle[4] / rgp.fontIconFilesCount (t6mp 035cf404 / 035cf414).
    uint[] fontIconHandles_ = [];

    /// <summary>
    /// The rgp.fontIconHandle snapshot: the FontIcon headers R_Init (t6mp 007369e0,
    /// Game/Client/Executable/modules/render_thread_pc/render_thread.cpp:209-251) collected with
    /// DB_GetAllXAssetOfType_FastFile(ASSET_TYPE_FONTICON, rgp.fontIconHandle, 4) (server 0x00529b80, REG:382-409:
    /// every live entry of the type in db_hashTable bucket order; the count argument does not bound the copy).
    /// Retail takes it once per renderer start (CL_InitRenderer), after the graphics zones loaded; call
    /// <see cref="InitFontIconHandles"/> at the same point.
    /// </summary>
    public IReadOnlyList<T6FontIcon> FontIconHandles => [.. fontIconHandles_.Select(h => new T6FontIcon(this, h))];

    /// <summary>R_Init's rgp.fontIconFilesCount = DB_GetAllXAssetOfType_FastFile(ASSET_TYPE_FONTICON, ...).</summary>
    public int InitFontIconHandles()
    {
        fontIconHandles_ = [.. db_.AssetsOfType(XAssetType.FontIcon).Select(e => e.Header)];
        if (fontIconHandles_.Length > 4)
            // rgp.fontIconHandle is FontIcon*[4]; DB_GetAllXAssetOfType_FastFile would write past it.
            throw new InvalidDataException($"{fontIconHandles_.Length} FontIcon assets overflow rgp.fontIconHandle[4]");
        return fontIconHandles_.Length;
    }

    /// <summary>
    /// R_GetFontAliasEntry (server 0x008a5e10, gfx_d3d_r_fonticon.obj:10-45): Com_HashString(alias), then a binary
    /// search of each registered file's aliases (in rgp.fontIconHandle order) by aliasHash.
    /// </summary>
    public T6FontIconAlias? GetFontAliasEntry(string fontIconAlias)
    {
        int hash = ComHashString(fontIconAlias);
        foreach (uint handle in fontIconHandles_)
        {
            var file = new T6FontIcon(this, handle);
            int high = file.NumAliasEntries - 1;
            int low = 0;
            if (-1 < high)
            {
                do
                {
                    int middle = (low + high) / 2;
                    int current = file.AliasHash(middle);
                    if (current == hash)
                        return new T6FontIconAlias(current, file.AliasButtonHash(middle));
                    if (current < hash)
                        low = middle + 1;
                    else
                        high = middle - 1;
                } while (low <= high);
            }
        }
        return null;
    }

    /// <summary>
    /// R_GetFontIconEntryByHash (server 0x008a5d70, gfx_d3d_r_fonticon.obj:51-100): per registered file, a binary
    /// search for the FIRST entry of that hash (the one whose predecessor has a smaller hash); from it, the first
    /// entry of the same hash whose fontIconSize &gt;= size, else that first entry.
    /// </summary>
    public T6FontIconEntry? GetFontIconEntryByHash(int hash, int size)
    {
        foreach (uint handle in fontIconHandles_)
        {
            var file = new T6FontIcon(this, handle);
            int high = file.NumEntries - 1;
            int low = 0;
            if (-1 < high)
            {
                do
                {
                    int middle = (low + high) / 2;
                    int current = file.EntryHash(middle);
                    if ((middle == 0 || file.EntryHash(middle - 1) < hash) && current == hash)
                    {
                        int i = middle;
                        do
                        {
                            if (size <= file.EntrySize(i))
                                return file.Entry(file.EntryAddress(i));
                            ++i;
                        } while (file.EntryHash(i) == current);
                        return file.Entry(file.EntryAddress(middle));
                    }
                    if (current < hash)
                        low = middle + 1;
                    else
                        high = middle - 1;
                } while (low <= high);
            }
        }
        return null;
    }

    /// <summary>
    /// R_GetFontIconEntryInfo (t6mp 007384e0, server 0x008a5e90, gfx_d3d_r_fonticon.obj:106-150): the alias's button
    /// hash, or Com_HashString(name) when the name is no alias; the entry R_GetFontIconEntryByHash finds for
    /// <paramref name="size"/> gives the material and xScale/yScale; with none, Material_Register_FastFile("$default")
    /// and both scales 1.0f (server 0x00ad3b7c).
    /// </summary>
    public T6FontIconInfo GetFontIconEntryInfo(string fontIconName, int size)
    {
        int hash = GetFontAliasEntry(fontIconName) is { } alias ? alias.ButtonHash : ComHashString(fontIconName);
        if (GetFontIconEntryByHash(hash, size) is not { } entry)
            return new T6FontIconInfo(RegisterMaterial("$default"), 1.0f, 1.0f, null);
        return new T6FontIconInfo(new T6UiMaterial(this, entry.Material), entry.XScale, entry.YScale, entry);
    }
}
