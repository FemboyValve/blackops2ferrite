using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace T6.Content.Loader;

/// <summary>Retail <c>XAssetType</c> (PDB enum <c>XAssetType__enumerators</c>).</summary>
public enum XAssetType
{
    XModelPieces = 0, PhysPreset = 1, PhysConstraints = 2, DestructibleDef = 3, XAnimParts = 4, XModel = 5,
    Material = 6, TechniqueSet = 7, Image = 8, Sound = 9, SoundPatch = 10, ClipMap = 11, ClipMapPvs = 12,
    ComWorld = 13, GameWorldSp = 14, GameWorldMp = 15, MapEnts = 16, GfxWorld = 17, LightDef = 18, UiMap = 19,
    Font = 20, FontIcon = 21, MenuList = 22, Menu = 23, LocalizeEntry = 24, Weapon = 25, WeaponDef = 26,
    WeaponVariant = 27, WeaponFull = 28, Attachment = 29, AttachmentUnique = 30, WeaponCamo = 31,
    SndDriverGlobals = 32, Fx = 33, ImpactFx = 34, AiType = 35, MpType = 36, MpBody = 37, MpHead = 38,
    Character = 39, XModelAlias = 40, RawFile = 41, StringTable = 42, Leaderboard = 43, XGlobals = 44, Ddl = 45,
    Glasses = 46, EmblemSet = 47, ScriptParseTree = 48, KeyValuePairs = 49, VehicleDef = 50, MemoryBlock = 51,
    AddonMapEnts = 52, Tracer = 53, SkinnedVerts = 54, Qdb = 55, Slug = 56, FootstepTable = 57,
    FootstepFxTable = 58, ZBarrier = 59, Count = 60,
}

/// <summary>
/// The GfxImageLoadDef Load_Texture consumed for an image: levelCount, flags, DXGI format and the embedded
/// pixel bytes (empty when resourceSize is 0, i.e. the pixels are streamed from IPAK or a loose .iwi).
/// </summary>
public sealed record T6TextureLoad(byte LevelCount, byte Flags, int Format, byte[] Data);

/// <summary>
/// One registered asset: its type, name and the address of its live header (the pool entry DB_AddXAsset returned).
/// In a zone's asset list <see cref="Name"/> is the name as the zone lists it (',' marks a reference to an asset of
/// that name registered by any zone, or its default stub); <see cref="ZoneIndex"/> and <see cref="DefiningZone"/>
/// name the zone that owns the entry (0 / "" for a default stub).
/// </summary>
public sealed record XAssetEntry(XAssetType Type, string Name, uint Header)
{
    public int ZoneIndex { get; init; } = -1;
    public string? DefiningZone { get; init; }
    public bool IsReference => Name.StartsWith(',');
    public bool IsDefault => ZoneIndex == 0;
}

/// <summary>
/// The retail T6 zone loader (db_load.obj / db_stream.obj / db_stream_load.obj) transcribed onto the database's flat
/// address space (<see cref="XAssetDatabase"/>). Every address is a byte address in that one space; 0 is null.
/// The zone's XBlocks and the loader's own globals are laid out in one allocation, so the retail pointer arithmetic
/// (alignment masks, in-place pointer fixups, alias slots) carries over unchanged, and assets registered by other
/// zones are reached through ordinary pointers. Retail pointers are 4 bytes; so are these addresses.
/// </summary>
internal sealed partial class DbLoad
{
    // Retail XFILE_BLOCK_* count on PC, and the size of the file's leading XFile header (0x28 bytes).
    public const int MaxXFileCount = 8;
    const int XFileHeaderSize = 0x28;
    const uint BlockAlignment = 0x1000;
    // The loader's own globals (varXAssetList's target, g_varXAssetList) live in the zone allocation's first page.
    const uint GlobalsOffset = 0x100;

    readonly FastFileStream file_;
    readonly XAssetDatabase db_;
    readonly XMemory mem_;
    readonly byte zoneIndex_;
    readonly uint zoneFlags_;
    uint zoneStart_;
    byte[]? zoneBacking_;
    ulong zoneEnd_;
    readonly uint[] blockBase_ = new uint[MaxXFileCount];
    readonly uint[] blockSize_ = new uint[MaxXFileCount];

    // db_stream.obj globals.
    uint g_streamPos;
    int g_streamPosIndex;
    readonly uint[] g_streamPosArray = new uint[MaxXFileCount];
    readonly (uint pos, int index)[] g_streamPosStack = new (uint, int)[64];
    int g_streamPosStackIndex;
    readonly List<(uint ptr, int size)> g_streamDelayArray = [];

    // The zone's asset list as DB_AddXAsset left it: the zone's own spelling of each name and the returned header.
    readonly List<XAssetEntry> assets_ = [];

    public uint DeclaredSize { get; private set; }

    DbLoad(FastFileStream file, XAssetDatabase db, byte zoneIndex, uint zoneFlags)
    {
        file_ = file;
        db_ = db;
        mem_ = db.Memory;
        zoneIndex_ = zoneIndex;
        zoneFlags_ = zoneFlags;
    }

    /// <summary>
    /// One zone file walked on its own (a database holding only it; see <see cref="XAssetDatabase"/> for the
    /// multi-zone database retail uses). For the loader's stream-walk diagnostics.
    /// </summary>
    public static LoadedZone Load(string path, string? zoneName = null) => XAssetDatabase.LoadIsolated(path, zoneName);

    /// <summary>DB_LoadXFile (t6mp 0069a920) from the XFile header on: blocks, asset list, assets, delay stream.</summary>
    internal static LoadedZone LoadXFile(XAssetDatabase db, FastFileStream file, byte zoneIndex, uint zoneFlags)
    {
        var loader = new DbLoad(file, db, zoneIndex, zoneFlags);
        return loader.LoadXFile();
    }

    LoadedZone LoadXFile()
    {
        Span<byte> header = stackalloc byte[XFileHeaderSize];
        file_.Read(header);
        DeclaredSize = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint[] blockSizes = new uint[MaxXFileCount];
        for (int i = 0; i < MaxXFileCount; ++i)
            blockSizes[i] = BinaryPrimitives.ReadUInt32LittleEndian(header[(8 + i * 4)..]);

        DB_AllocXBlocks(blockSizes);
        DB_InitStreams();
        DB_PushStreamPos(5);

        // varXAssetList = &g_varXAssetList; DB_LoadXFileData(&g_varXAssetList, 0x18).
        varXAssetList = zoneStart_ + GlobalsOffset;
        DB_LoadXFileData(varXAssetList, L.XAssetList.Size);
        uint assetCount = U32(varXAssetList + L.XAssetList.assetCount);

        DB_PushStreamPos(5);
        varScriptStringList = varXAssetList + L.XAssetList.stringList;
        Load_ScriptStringList(false);
        DB_PopStreamPos();

        var depends = new List<string>();
        if (U32(varXAssetList + L.XAssetList.depends) != 0)
        {
            W32(varXAssetList + L.XAssetList.depends, DB_AllocStreamPos(3));
            varXString = U32(varXAssetList + L.XAssetList.depends);
            int dependCount = I32(varXAssetList + L.XAssetList.dependCount);
            Load_XStringArray(true, dependCount);
            uint list = U32(varXAssetList + L.XAssetList.depends);
            for (int i = 0; i < dependCount; ++i)
            {
                uint name = U32(list + (uint)i * 4);
                if (name != 0)
                    depends.Add(CString(name));
            }
        }

        uint loaded = 0;
        string stopped = "";
        if (U32(varXAssetList + L.XAssetList.assets) != 0)
        {
            W32(varXAssetList + L.XAssetList.assets, DB_AllocStreamPos(3));
            varXAsset = U32(varXAssetList + L.XAssetList.assets);
            Load_Stream(true, varXAsset, checked((int)(assetCount * L.XAsset.Size)));
            uint asset = varXAsset;
            for (uint i = 0; i < assetCount; ++i)
            {
                varXAsset = asset;
                uint type = U32(asset + L.XAsset.type);
                T6WindowPump.Service();   // a zone is thousands of assets: the window keeps answering while the engine's thread loads it
                try
                {
                    Load_XAsset(false);
                }
                catch (Exception e) when (e is FastFileException or ZoneMemoryException)
                {
                    stopped = $"{e.Message} (asset {i}, type {(XAssetType)type})";
                    break;
                }
                ++loaded;
                asset += L.XAsset.Size;
            }
        }

        DB_PopStreamPos();
        if (stopped.Length == 0)
        {
            try
            {
                Load_DelayStream();
                if (file_.ConsumedBytes != (long)DeclaredSize + XFileHeaderSize || !file_.AtEnd())
                    stopped = $"zone stream desynchronised: consumed {file_.ConsumedBytes} of {(long)DeclaredSize + XFileHeaderSize} bytes";
            }
            catch (FastFileException e)
            {
                stopped = e.Message;
            }
        }
        var zone = new LoadedZone(db_, file_.ZoneName, zoneIndex_, zoneFlags_, [.. assets_], [.. depends],
            assetCount, loaded, stopped, zoneStart_);
        db_.ZoneLoaded(zoneIndex_, zone);
        return zone;
    }

    // DB_AllocXBlocks: the loader-globals page, then every block 0x1000-aligned, in one database allocation.
    void DB_AllocXBlocks(uint[] sizes)
    {
        if (db_.UsesGumpBlocks(file_.ZoneName) && (zoneFlags_ & 0x200000) != 0)
        {
            // The loader's managed globals keep their own page; source XBlocks are now
            // allocated by the actual GUMP heap owner rather than ordinary snapshot memory.
            db_.ValidateSelectedGumpBlocks(sizes);
            zoneStart_ = db_.AllocZoneMemory(zoneIndex_, BlockAlignment);
            db_.AllocSelectedGumpBlocks(zoneIndex_, file_.ZoneName, sizes, blockBase_, blockSize_);
            return;
        }
        ulong pos = BlockAlignment;
        ulong[] offsets = new ulong[MaxXFileCount];
        for (int i = 0; i < MaxXFileCount; ++i)
        {
            offsets[i] = pos;
            pos = (pos + sizes[i] + BlockAlignment - 1) & ~(ulong)(BlockAlignment - 1);
        }
        if (pos > 1_500_000_000UL)
            throw new FastFileException("Excessive zone allocation");
        zoneStart_ = db_.AllocZoneMemory(zoneIndex_, pos);
        if (mem_.TryGetSegmentBacking(zoneStart_, out byte[] backing, out uint segStart, out ulong segEnd) && segStart == zoneStart_)
        {
            zoneBacking_ = backing;
            zoneEnd_ = segEnd;
        }
        for (int i = 0; i < MaxXFileCount; ++i)
        {
            blockBase_[i] = zoneStart_ + (uint)offsets[i];
            blockSize_[i] = sizes[i];
        }
    }

    // t6mp 006eb7a0 DB_InitStreams (the server folds it into DB_LoadXFile).
    void DB_InitStreams()
    {
        g_streamPos = blockBase_[0];
        g_streamPosIndex = 0;
        g_streamDelayArray.Clear();
        g_streamPosArray[0] = 0;
        for (int i = 1; i < MaxXFileCount; ++i)
            g_streamPosArray[i] = blockBase_[i];
        g_streamPosStackIndex = 0;
    }

    // ===== 0052f7e0: DB_PushStreamPos =====
    void DB_PushStreamPos(int index)
    {
        int current = g_streamPosIndex;
        int slot = g_streamPosStackIndex;
        g_streamPosStack[slot].index = current;
        if (index != current)
        {
            g_streamPosStackIndex = slot + 1;
            g_streamPosArray[current] = g_streamPos;
            uint pos = g_streamPosArray[index];
            g_streamPos = pos;
            g_streamPosIndex = index;
            g_streamPosArray[index] = 0;
            g_streamPosStack[slot].pos = pos;
            return;
        }
        g_streamPosStackIndex = slot + 1;
        g_streamPosStack[slot].pos = g_streamPos;
    }

    // ===== 0052f840: DB_PopStreamPos =====
    void DB_PopStreamPos()
    {
        g_streamPosStackIndex -= 1;
        if (g_streamPosIndex == 0)
            g_streamPos = g_streamPosStack[g_streamPosStackIndex].pos;
        int index = g_streamPosStack[g_streamPosStackIndex].index;
        if (index != g_streamPosIndex)
        {
            g_streamPosArray[g_streamPosIndex] = g_streamPos;
            g_streamPos = g_streamPosArray[index];
            g_streamPosIndex = index;
            g_streamPosArray[index] = 0;
        }
    }

    // ===== 0052f8a0: DB_InsertPointer =====
    uint DB_InsertPointer()
    {
        DB_PushStreamPos(5);
        uint slot = (g_streamPos + 3) & 0xfffffffc;
        g_streamPos = slot + 4;
        DB_PopStreamPos();
        return slot;
    }

    // t6mp 006ba2f0 DB_AllocStreamPos.
    uint DB_AllocStreamPos(uint align)
    {
        g_streamPos = (g_streamPos + align) & ~align;
        return g_streamPos;
    }

    // ===== 0052f8d0: Load_Stream =====
    bool Load_Stream(bool atStreamStart, uint ptr, int size)
    {
        if (!atStreamStart || size == 0)
            return true;
        switch (g_streamPosIndex)
        {
            case 1:
            case 2:
                Bytes(ptr, size).Clear();
                g_streamPos += (uint)size;
                return false;
            case 3:
            case 4:
                g_streamDelayArray.Add((ptr, size));
                g_streamPos += (uint)size;
                return false;
            case 7:
                return false;
            default:
                DB_LoadXFileData(ptr, size);
                g_streamPos += (uint)size;
                return true;
        }
    }

    // ===== 0052f970: Load_DelayStream =====
    void Load_DelayStream()
    {
        foreach (var (ptr, size) in g_streamDelayArray)
            if (size > 0)
                DB_LoadXFileData(ptr, size);
    }

    void DB_LoadXFileData(uint ptr, int size)
    {
        if (size < 0)
            throw new ZoneMemoryException($"negative stream read of {size} bytes");
        file_.Read(Bytes(ptr, size));
    }

    /// <summary>CopyFromDecompressBufferNullTerminal: returns the byte count including the NUL.</summary>
    int CopyFromDecompressBufferNullTerminal(uint ptr)
    {
        Span<byte> dst = zoneBacking_ is not null && ptr >= zoneStart_ && ptr < zoneEnd_
            ? zoneBacking_.AsSpan((int)(ptr - zoneStart_))
            : mem_.WritableTail(ptr);
        return file_.ReadNullTerminated(dst);
    }

    // ===== 0052f9c0: Load_TempStringCustom =====
    void Load_TempStringCustom()
    {
        uint slot = varTempString;
        int length = CopyFromDecompressBufferNullTerminal(U32(slot));
        g_streamPos += (uint)length;
        uint text = U32(slot);
        W32(slot, text == 0 ? 0 : SL_GetStringOfSize(CString(text)));
    }

    // ===== Load_Texture (server 008bac50 / t6mp 0074e9a0) =====
    // The consumer of every GfxImageLoadDef. The load def lives in the TEMP block, which the next pop
    // rewinds, so its pixels only exist while this runs. Retail's renderer-disabled path clears
    // texture.basemap and returns; with the renderer enabled it builds the texture from the load def
    // (resourceSize != 0: embedded pixels; 0: pixels streamed later from IPAK/.iwi). This port's
    // "renderer" is the zone result: it keeps the load def of each image, keyed by image name, for the
    // plugin's image source. Retail stores the created texture in image->texture.basemap; this port stores the
    // handle of the recorded load def there, so the product travels with the header when DB_LinkXAssetEntry copies
    // or swaps header contents (default stubs, overrides).
    void Load_Texture()
    {
        uint loadDef = U32(varGfxTextureLoad + L.GfxTexture.loadDef);
        uint image = varGfxImage;
        int resourceSize = I32(loadDef + L.GfxImageLoadDef.resourceSize);
        var load = new T6TextureLoad(U8(loadDef + L.GfxImageLoadDef.levelCount),
            U8(loadDef + L.GfxImageLoadDef.flags), I32(loadDef + L.GfxImageLoadDef.format),
            resourceSize > 0 ? Bytes(loadDef + L.GfxImageLoadDef.data, resourceSize).ToArray() : []);
        W32(image + L.GfxImage.texture, db_.AddTextureLoad(load));
    }

    // SL_GetStringOfSize (007745c0): interns the string in the database's script-string table, returns its handle.
    uint SL_GetStringOfSize(string value) => db_.ScriptStringHandle(value);

    /// <summary>The fixup of every stored file offset: block = (p-1) &gt;&gt; 29, offset = (p-1) &amp; 0x1fffffff.</summary>
    uint DB_ConvertOffsetToPointer(uint encoded)
    {
        uint value = encoded - 1;
        uint block = value >> 29, offset = value & 0x1fffffff;
        if (offset > blockSize_[block])
            throw new ZoneMemoryException($"zone pointer {encoded:X8} escapes block {block}");
        return blockBase_[block] + offset;
    }

    /// <summary>
    /// DB_AddXAsset (0052a9c0): DB_LinkXAssetEntry in the database; returns the live header (this zone's new pool
    /// entry, the existing entry of that name, or a default stub). The zone's asset list records it.
    /// </summary>
    uint DB_AddXAsset(XAssetType type, uint header)
    {
        string name = db_.AssetName(type, header);
        uint live = db_.AddXAsset(type, header);
        assets_.Add(new XAssetEntry(type, name, live) { ZoneIndex = zoneIndex_ });
        return live;
    }

    /// <summary>
    /// DB_FindXAssetHeader(type, name, allowCreateDefault = true, -1) as the loader calls it for FX references: the
    /// registered asset (any zone), else DB_CreateDefaultEntry.
    /// </summary>
    uint DB_FindXAssetHeader(XAssetType type, uint namePtr) => db_.FindXAssetHeaderForLoad(type, namePtr);

    // ---- flat address space ---------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Span<byte> Bytes(uint address, int count)
    {
        if (zoneBacking_ is not null && address >= zoneStart_ && count >= 0 && (ulong)address + (ulong)count <= zoneEnd_)
            return zoneBacking_.AsSpan((int)(address - zoneStart_), count);
        return mem_.Span(address, count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    byte U8(uint a) => Bytes(a, 1)[0];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    sbyte I8(uint a) => unchecked((sbyte)U8(a));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    ushort U16(uint a) => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(a, 2));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    short I16(uint a) => BinaryPrimitives.ReadInt16LittleEndian(Bytes(a, 2));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    uint U32(uint a) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(a, 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int I32(uint a) => BinaryPrimitives.ReadInt32LittleEndian(Bytes(a, 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    float F32(uint a) => BinaryPrimitives.ReadSingleLittleEndian(Bytes(a, 4));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void W8(uint a, byte v) => Bytes(a, 1)[0] = v;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void W16(uint a, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(Bytes(a, 2), v);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void W32(uint a, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes(a, 4), v);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Copy(uint destination, uint source, int count) => Bytes(source, count).CopyTo(Bytes(destination, count));

    string CString(uint a) => mem_.CString(a);
}

internal sealed class ZoneMemoryException(string message) : Exception(message);
