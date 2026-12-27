using System.Text;
using T6.Content.Loader;

namespace T6.Content.Ui;

/// <summary>
/// Read access to the UI assets of a live <see cref="XAssetDatabase"/> (the front end, the resident zones and any
/// loaded level), as the retail t6mp client's UI reads them: every lookup is DB_FindXAssetHeader on the live
/// registry, so a name resolves to the active definition (overrides applied, default stubs created as retail
/// creates them). Addresses are t6mp unless marked "server" (CoDMPServer_s_PC.exe, whose bodies the reference
/// transcribes where t6mp's are the same function); paths are relative to E:\GitHub\BlackOps2.
/// </summary>
/// <remarks>
/// Strings that cross this API are the retail byte sequences: asset text (localized strings, string table cells,
/// raw files) is returned as bytes, and the <see cref="string"/> forms are Latin-1 views of those bytes (one char per
/// byte, so no UTF-8 decoding or normalisation happens). Lookup keys are converted back the same way.
/// <para>Client state kept here (not database state): the StringTable_GetAsset_FastFile cache and the rgp.fontIconHandle
/// snapshot R_Init takes. Both persist across zone loads and unloads exactly as retail's globals do.</para>
/// </remarks>
public sealed partial class T6UiAssets
{
    readonly XAssetDatabase db_;
    readonly T6ImageSource? images_;

    /// <param name="database">The live database (the caller owns and loads it).</param>
    /// <param name="images">The database's pack registry, for <see cref="DecodeImage"/>; null to disable decoding.</param>
    public T6UiAssets(XAssetDatabase database, T6ImageSource? images = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        db_ = database;
        images_ = images;
        for (int i = 0; i < StringTableCacheSize; ++i)
            stringTableCacheEntries_[i] = new StringTableCacheEntry();
    }

    public XAssetDatabase Database => db_;

    internal XMemory Memory => db_.Memory;

    // ---- raw files ------------------------------------------------------------------------------------------------

    /// <summary>
    /// DB_FindXAssetHeader(ASSET_TYPE_RAWFILE (0x29), name) (server 0x00529570): the live RawFile, marked in use, or
    /// null (RawFile has no default asset). The name is matched as the registry does (I_strnicmp, '\' as '/').
    /// </summary>
    public T6RawFile? FindRawFile(string name)
    {
        uint header = db_.FindXAssetHeader(XAssetType.RawFile, name);
        return header == 0 ? null : new T6RawFile(this, header);
    }

    /// <summary>
    /// LUI_FindLuaRawFileAsset (t6mp 00579380; Game/Client/Executable/modules/hks_pc/hks_lib_package.cpp:83-95):
    /// the name lowercased byte by byte (tolower, "C" locale: ASCII only) into a 1 KB buffer, then
    /// DB_FindXAssetHeader(rawfile).
    /// </summary>
    public T6RawFile? LuiFindLuaRawFileAsset(string name)
    {
        if (name.Length >= 1024)
            throw new ArgumentException("LUI_FindLuaRawFileAsset copies the name into a 1024-byte buffer", nameof(name));
        var lower = new StringBuilder(name.Length);
        foreach (char c in name)
            lower.Append(c is >= 'A' and <= 'Z' ? (char)(c + 0x20) : c);
        return FindRawFile(lower.ToString());
    }

    /// <summary>A RawFile by its header address (e.g. a zone listing's live header).</summary>
    public T6RawFile RawFileAt(uint header) =>
        header == 0 ? throw new ArgumentException("null rawfile", nameof(header)) : new T6RawFile(this, header);

    /// <summary>Every live RawFile, in registry hash order (no in-use mark).</summary>
    public IEnumerable<T6RawFile> RawFiles =>
        db_.AssetsOfType(XAssetType.RawFile).Select(e => new T6RawFile(this, e.Header));

    // ---- localized strings ----------------------------------------------------------------------------------------

    /// <summary>
    /// SE_GetString_FastFile (server 0x006a0eb0, CIL122:1331; t6mp tail-called from 00677bd0):
    /// DB_FindXAssetHeader(ASSET_TYPE_LOCALIZE_ENTRY, reference) and its value (LocalizeEntry.value, offset 0), or
    /// null when no loaded zone defines it (LocalizeEntry has no default asset in this path). The loaded language is
    /// the database's (its en_/&lt;abbr&gt; zones), which is SEH's current language for zone-backed strings.
    /// </summary>
    public byte[]? SeGetStringFastFile(string reference)
    {
        uint header = db_.FindXAssetHeader(XAssetType.LocalizeEntry, reference);
        if (header == 0)
            return null;
        uint value = Memory.U32(header + L.LocalizeEntry.value);
        return value == 0 ? null : CStringBytes(value);
    }

    /// <summary>
    /// SEH_StringEd_GetString (t6mp 00677bd0, server 0x006a0ed0, stringed_hooks.obj:568-577): a reference that is
    /// empty, one character long or starts with '^' is returned unchanged; any other goes through
    /// <see cref="SeGetStringFastFile"/>, whose null (not found) is returned as null.
    /// </summary>
    public byte[]? StringEdGetString(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.Length != 0 && reference.Length != 1 && reference[0] != '^')
            return SeGetStringFastFile(reference);
        return Latin1(reference);
    }

    /// <summary>Latin-1 view of <see cref="StringEdGetString"/>.</summary>
    public string? StringEdGetStringText(string reference) =>
        StringEdGetString(reference) is { } bytes ? Encoding.Latin1.GetString(bytes) : null;

    /// <summary>Every live LocalizeEntry (name, value bytes), in registry hash order (no in-use mark).</summary>
    public IEnumerable<(string Name, byte[] Value)> LocalizeEntries
    {
        get
        {
            foreach (var e in db_.AssetsOfType(XAssetType.LocalizeEntry))
            {
                uint value = Memory.U32(e.Header + L.LocalizeEntry.value);
                yield return (e.Name, value == 0 ? [] : CStringBytes(value));
            }
        }
    }

    // ---- images ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The named image's mip 0 as RGBA8, through the database's <see cref="T6ImageSource"/> (fastfile pixels, the
    /// registered IPAK packs, or the loose file), or null when retail has none (Image_AssignDefaultTexture) or it is a
    /// cube/3D image.
    /// </summary>
    public T6DecodedImage? DecodeImage(string imageName)
    {
        if (images_ is null)
            throw new InvalidOperationException("this T6UiAssets was created without an image source");
        return images_.Decode(db_, imageName);
    }

    /// <summary>Owns the material image's original format and all authored mip bytes.</summary>
    public T6CapturedImage CaptureImage(uint image) =>
        (images_ ?? db_.PackRegistry as T6ImageSource ?? throw new InvalidOperationException("No registered image source"))
        .CaptureImage(db_, image);

    // ---- helpers --------------------------------------------------------------------------------------------------

    internal byte[] CStringBytes(uint address)
    {
        var tail = Memory.Tail(address);
        int n = tail.IndexOf((byte)0);
        if (n < 0)
            throw new ZoneMemoryException("unterminated zone string");
        return tail[..n].ToArray();
    }

    internal string CString(uint address) => address == 0 ? "" : Memory.CString(address);

    internal static byte[] Latin1(string value)
    {
        foreach (char c in value)
        {
            if (c > 0xff)
                throw new ArgumentException($"'{value}' has a character outside Latin-1; retail strings are byte sequences");
        }
        return Encoding.Latin1.GetBytes(value);
    }

    /// <summary>
    /// Com_HashString(s, 0) as t6mp 0049b6e0 calls it (Game/Client/Executable/modules/lui_cod_pc/
    /// lui_cod_t0_seam_client.cpp:134): null -> 0; else h = h * 33 + tolower(c) from 0x1505 over the signed chars
    /// ("C" locale: only 'A'..'Z' fold).
    /// </summary>
    public static int ComHashString(ReadOnlySpan<byte> value)
    {
        int hash = 0x1505;
        foreach (byte b in value)
        {
            int c = b is >= (byte)'A' and <= (byte)'Z' ? b + 0x20 : (sbyte)b;
            hash = unchecked(hash * 33 + c);
        }
        return hash;
    }

    /// <inheritdoc cref="ComHashString(ReadOnlySpan{byte})"/>
    public static int ComHashString(string? value) => value is null ? 0 : ComHashString(Latin1(value));

    /// <summary>I_strnicmp(a, b, 0x7fffffff) == 0 / I_stricmp == 0 (q_shared.obj, server 0x00706bc0): ASCII folding.</summary>
    internal static bool IStrEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; ++i)
        {
            int x = a[i], y = b[i];
            if (x != y && Lower(x) != Lower(y))
                return false;
        }
        return true;
    }

    static int Lower(int c) => c is >= 'A' and <= 'Z' ? c + 0x20 : c;
}

/// <summary>A live RawFile (name, len, buffer; RawFile is 12 bytes: name @0, len @4, buffer @8).</summary>
public sealed class T6RawFile
{
    readonly T6UiAssets assets_;

    internal T6RawFile(T6UiAssets assets, uint header)
    {
        assets_ = assets;
        Header = header;
    }

    /// <summary>The RawFile header's address in the database's address space (its pool entry).</summary>
    public uint Header { get; }

    public string Name => assets_.CString(assets_.Memory.U32(Header + L.RawFile.name));

    /// <summary>RawFile.len.</summary>
    public int Length => assets_.Memory.I32(Header + L.RawFile.len);

    /// <summary>The <see cref="Length"/> bytes at RawFile.buffer (what hks_RawFileReader hands the undumper).</summary>
    public byte[] Bytes
    {
        get
        {
            int length = Length;
            if (length < 0)
                throw new InvalidDataException($"rawfile '{Name}' has length {length}");
            uint buffer = assets_.Memory.U32(Header + L.RawFile.buffer);
            return length == 0 ? [] : assets_.Memory.Span(buffer, length).ToArray();
        }
    }
}
