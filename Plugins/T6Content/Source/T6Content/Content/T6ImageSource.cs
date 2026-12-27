using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Resolves T6 GfxImage pixels: pixels embedded in the fastfile, or streamed from the install's IPAK packs
/// (registered by the loaded zones' ipak_read values), decoded to RGBA8 mip 0.
/// </summary>
/// <remarks>
/// Retail evidence (addresses t6mp unless marked "server" = CoDMPServer_s_PC):
/// <list type="bullet">
/// <item>Load_Texture (0x0074e9a0, Game/Client/Executable/modules/r_init_pc/r_image_tex.cpp): loadDef.resourceSize != 0
/// means the pixels are in the fastfile (format = DXGI, data at loadDef+12, face-major, mip 0 first, pitch and size
/// from Image_GetCardMemoryAmountForMipLevel); 0 means the image is delay-loaded.</item>
/// <item>R_DelayLoadImage (server 0x008babd0) -> Image_LoadFromFileInternal (0x00777930) -> Image_LoadFromIPak
/// (0x00777850): the pack slot and offset IPak_BuildAdjacencyInfo (server 0x008265b0) assigned to streamedParts[0];
/// otherwise the loose <c>images/&lt;name&gt;.iwi</c>; when both fail Image_AssignDefaultTexture, i.e. no pixels.</item>
/// <item>IPak_AddPackfilesForZone (0x006fdad0) / IPak_AddPackfile (0x006ddfc0) / IPak_RemovePackfilesForZone
/// (server 0x00826130) / KeyValuePairs_GetNextValue (server 0x00671bf0) for which packs a zone opens and closes.</item>
/// </list>
/// The loose-file fallback reads <c>&lt;install&gt;/images/&lt;name&gt;.iwi</c> only: the recovered FS search path
/// set is not modelled, so a loose image elsewhere on the search path is not found (none exist in the retail install).
/// Cube and 3D images decode to null: TJ01 carries one 2D mip.
/// Retail's pack slots are global (s_loadedPackfiles[16]): every zone registers its packs as it loads and releases
/// them as it unloads, in load order; this source does the same as the database's <see cref="IXZonePackRegistry"/>
/// (the DLC1 maps mp_downhill, mp_hydro, mp_mirage and mp_skate do not list dlc1 themselves and resolve through the
/// packs the resident dlc1_load_mp registered).
/// </remarks>
public sealed partial class T6ImageSource : IXZonePackRegistry, IDisposable
{
    // IPak_AllocPackfile: s_loadedPackfiles has 16 slots (0x6c0 / 0x6c); a slot is live while its refCount > 0.
    const int MaxPacks = 16;

    readonly string installRoot_;
    readonly string language_;
    readonly string languageAbbr_;
    readonly T6IPak?[] slots_ = new T6IPak?[MaxPacks];
    readonly int[] refCounts_ = new int[MaxPacks];
    // The pack table and the pack files are shared by the database's loading thread (registration, as zones load and
    // unload) and the image readers (the UI thread, a capture): every access takes this lock, which never calls
    // into the database (a caller may hold the database's registry section when it registers packs).
    readonly object packLock_ = new();

    /// <param name="installRoot">Retail install root (contains zone/).</param>
    /// <param name="language">Localized zone directory name, e.g. "english".</param>
    public T6ImageSource(string installRoot, string language)
    {
        installRoot_ = installRoot;
        language_ = language;
        languageAbbr_ = T6Languages.Abbr(language);
    }

    public T6ImageSource(string installRoot, string language, T6ModeProfile profile)
        : this(installRoot, language)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Client = profile.ImageClient;
    }

    // Static inspection owns exactly the pack references acquired by each zone, including "base" companions.
    // The gameplay constructors retain the recovered retail removal policy.
    public static T6ImageSource ForStaticInspection(string installRoot, string language, T6ModeProfile profile) =>
        new(installRoot, language, profile) { exactInspectionOwnership_ = true };
    bool exactInspectionOwnership_;
    readonly Dictionary<(XAssetDatabase Database, string Zone), List<(int Slot, T6IPak Pack, int Count)>> inspectionPacks_ = new();

    /// <summary>The retail client whose IPak_AddPackfilesForZone is modelled.</summary>
    public enum ClientExecutable
    {
        /// <summary>t6mp.exe (multiplayer): a "base*" pack also registers mp and so.</summary>
        T6Mp,
        /// <summary>t6zm.exe (zombies): a "base*" pack also registers zm.</summary>
        T6Zm,
    }

    /// <summary>Which client's pack registration to model; t6mp unless set.</summary>
    public ClientExecutable Client { get; init; } = ClientExecutable.T6Mp;

    /// <summary>The live packs, in slot order.</summary>
    internal IReadOnlyList<T6IPak> Packs => [.. slots_.OfType<T6IPak>()];

    /// <summary>The live packs with their reference counts, in slot order.</summary>
    internal IEnumerable<(int Slot, T6IPak Pack, int RefCount)> Slots()
    {
        for (int i = 0; i < MaxPacks; ++i)
        {
            if (slots_[i] is { } pak)
                yield return (i, pak, refCounts_[i]);
        }
    }

    /// <summary>IPak_AddPackfilesForZone for a zone of a database (see <see cref="AddPackfilesForZone"/>).</summary>
    public void AddPacksForZone(LoadedZone zone) => AddPackfilesForZone(zone.Database, zone.Name);

    /// <summary>
    /// IPak_AddPackfilesForZone (t6mp 0x006fdad0, ipak_client.cpp:335): for every <c>ipak_read</c> value of the
    /// zone's namespace (KeyValuePairs_GetNextValue over the database's s_keyValuePairs), zone/all/&lt;v&gt;.ipak,
    /// else zone/&lt;language&gt;/&lt;v&gt;.ipak; when the zone/all open succeeded and v starts with "base"
    /// (case-insensitive), also the game-mode packs ("mp", "so" for t6mp; "zm" for t6zm 0x00447120) from zone/all
    /// and &lt;langAbbr&gt;&lt;v&gt; from zone/&lt;language&gt;.
    /// </summary>
    public void AddPackfilesForZone(XAssetDatabase database, string zoneName)
    {
        string pathAll = Path.Combine(installRoot_, "zone", "all");
        string pathLang = Path.Combine(installRoot_, "zone", language_);
        string[] values = database.IpakReadValues(StripBang(zoneName)).ToArray();
        if (exactInspectionOwnership_)
        {
            lock (packLock_)
            {
                var key = (database, zoneName);
                if (inspectionPacks_.ContainsKey(key))
                    throw new InvalidOperationException($"Inspection pack references for '{zoneName}' were already acquired");
                int[] before = (int[])refCounts_.Clone();
                var owned = new List<(int, T6IPak, int)>();
                inspectionPacks_.Add(key, owned);
                try
                {
                    foreach (string value in values)
                        AddPackfilesForValue(value, pathAll, pathLang);
                }
                finally
                {
                    for (int slot = 0; slot < MaxPacks; ++slot)
                        if (refCounts_[slot] > before[slot])
                            owned.Add((slot, slots_[slot]!, refCounts_[slot] - before[slot]));
                }
            }
            return;
        }
        foreach (string value in values)
        {
            lock (packLock_)
                AddPackfilesForValue(value, pathAll, pathLang);
        }
    }

    void AddPackfilesForValue(string value, string pathAll, string pathLang)
    {
        int result = AddPackfile(value, pathAll);
        if (result < 0)
        {
            AddPackfile(value, pathLang);
        }
        else if (value.StartsWith("base", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string modePack in GameModePacks())
                AddPackfile(modePack, pathAll);
            AddPackfile(languageAbbr_ + value, pathLang);
        }
    }

    /// <summary>
    /// IPak_RemovePackfilesForZone (server 0x00826130, ipak_game.obj:425): every <c>ipak_read</c> value of the
    /// zone's namespace releases one reference of the pack of that name; a pack at zero references is closed and
    /// its slot freed. The game-mode and language packs a "base" value added are not released (retail asymmetry).
    /// </summary>
    public void RemovePackfilesForZone(XAssetDatabase database, string zoneName)
    {
        if (exactInspectionOwnership_)
        {
            lock (packLock_)
            {
                if (!inspectionPacks_.Remove((database, zoneName), out var owned))
                    throw new InvalidOperationException($"No inspection pack owner for '{zoneName}'");
                foreach (var (slot, pack, count) in owned)
                {
                    if (!ReferenceEquals(slots_[slot], pack) || refCounts_[slot] < count)
                        throw new InvalidOperationException($"Inspection pack owner for '{zoneName}' is stale");
                    refCounts_[slot] -= count;
                    if (refCounts_[slot] == 0)
                    { pack.Dispose(); slots_[slot] = null; }
                }
            }
            return;
        }
        foreach (string value in database.IpakReadValues(StripBang(zoneName)))
        {
            lock (packLock_)
            {
                int slot = FindPackfile(value);
                if (slot < 0)
                    continue;
                if (--refCounts_[slot] == 0)
                {
                    slots_[slot]!.Dispose();
                    slots_[slot] = null;
                }
            }
        }
    }

    // IPak_StripBangSuffix.
    static string StripBang(string name)
    {
        int bang = name.IndexOf('!');
        return bang >= 0 ? name[..bang] : name;
    }

    // The two retail clients differ only here (ipak_client.cpp:356-363): t6mp registers mp + so, t6zm (0x00447120)
    // registers zm. It is a property of the executable, not of the zone: every retail map zone (mp_* and zm_*) carries
    // a GameWorldMp and the same "<zone>,base,lowmip,..." ipak_read shape (zm_nuked even reads code_post_gfx_mp), so
    // nothing in zone data selects the client.
    string[] GameModePacks() => Client == ClientExecutable.T6Zm ? ["zm"] : ["mp", "so"];

    // IPak_FindPackfile (server 0x008260e0, CIL74:2509): I_strnicmp over every slot with refCount > 0.
    int FindPackfile(string name)
    {
        for (int i = 0; i < MaxPacks; ++i)
        {
            if (refCounts_[i] > 0 && XAssetDatabase.AsciiEquals(slots_[i]!.Name, name))
                return i;
        }
        return -1;
    }

    // Retail IPak_AddPackfile (t6mp 0x006ddfc0) return codes: 1 already loaded (refCount bumped), 0 loaded, < 0
    // failure (-1 when the file is absent).
    int AddPackfile(string name, string directory)
    {
        int loaded = FindPackfile(name);
        if (loaded >= 0)
        {
            ++refCounts_[loaded];
            return 1;
        }
        var pak = T6IPak.Open(name, Path.Combine(directory, StripBang(name) + ".ipak"));
        if (pak == null)
            return -1;
        // IPak_AllocPackfile (t6mp 0x00935fa0): the first slot whose refCount is 0.
        int slot = Array.IndexOf(refCounts_, 0);
        if (slot < 0)
        {
            pak.Dispose();
            throw new InvalidDataException($"no free ipak slots loading pak {pak.Path}");
        }
        slots_[slot] = pak;
        refCounts_[slot] = 1;
        return 0;
    }

    /// <summary>The <c>ipak_read</c> values of a namespace over the database's KeyValuePairs registry.</summary>
    internal static IEnumerable<string> IpakReadValues(LoadedZone zone, string ns) => zone.Database.IpakReadValues(ns);

    /// <summary>Decodes the named image of the database; null when retail has no pixels (or it is cube/3D).</summary>
    public T6DecodedImage? Decode(XAssetDatabase database, string imageName, ulong maximumTemporaryBytes = ulong.MaxValue) => Load(database, imageName, maximumTemporaryBytes).Image;

    /// <summary>Where a decoded image came from.</summary>
    internal enum Origin { Fastfile, IPak, Loose, Missing, CubeOr3D }

    internal sealed record Loaded(T6DecodedImage? Image, Origin Origin, int Dxgi, string? Pack);

    static readonly Loaded Missing = new(null, Origin.Missing, 0, null);
    static Loaded CubeOr3D(int dxgi, string? pack) => new(null, Origin.CubeOr3D, dxgi, pack);

    /// <summary>
    /// Decoded image plus its provenance; null when retail has no pixels (or the image is cube/3D). The image is the
    /// database's live entry of that name: the defining zone's GfxImage (a ',' reference resolves to it through
    /// DB_LinkXAssetEntry), the active override, or a default stub (a copy of the $white header, so $white's pixels,
    /// which is what retail's renderer draws for it).
    /// </summary>
    internal Loaded Load(XAssetDatabase database, string imageName, ulong maximumTemporaryBytes = ulong.MaxValue)
    {
        string bare = imageName.StartsWith(',') ? imageName[1..] : imageName;
        var asset = database.Find(XAssetType.Image, bare)
            ?? throw new InvalidDataException(
                $"image '{bare}' is not registered (no loaded zone defines it and no reference created its default)");
        var memory = database.Memory;
        uint image = asset.Header;
        byte mapType = memory.U8(image + L.GfxImage.mapType);
        var loadDef = T6ImageLoadDef.Of(database, asset);
        if (loadDef.Data.Length != 0)
            return LoadFromFastfile(memory, image, loadDef, mapType, bare);

        // Delay-loaded (R_DelayLoadImage -> Image_LoadFromFileInternal): the pack first, then the loose file.
        var fromPak = LoadFromIPak(memory, image, bare, maximumTemporaryBytes);
        if (fromPak.Found)
            return fromPak.Image!;
        string loose = Path.Combine(installRoot_, "images", bare + ".iwi");
        if (!File.Exists(loose))
            return Missing; // Image_AssignDefaultTexture
        byte[] file = ReadLooseIwi(loose, maximumTemporaryBytes);
        using var retained = T6ContentLoadingProfile.Retain(file.LongLength);
        return FromIwi(file, Origin.Loose, null, bare);
    }

    // Load_Texture: face 0, mip 0 is the first subresource at loadDef.data (its row pitch is
    // Image_GetCardMemoryAmountForMipLevel(format, width, 1, 1), i.e. tightly packed rows / block rows); the mip
    // dimensions are GfxImage.width/height. mapType 3 = 2D, 4 = 3D, 5 = cube.
    static Loaded LoadFromFastfile(XMemory zone, uint image, T6ImageLoadDef loadDef, byte mapType, string name)
    {
        if (mapType == 4 || mapType == 5)
            return CubeOr3D(loadDef.Format, null);
        if (mapType != 3)
            throw new InvalidDataException($"image '{name}' has fastfile pixels with mapType {mapType}");
        int width = zone.U16(image + L.GfxImage.width);
        int height = zone.U16(image + L.GfxImage.height);
        if (width == 0 || height == 0)
            throw new InvalidDataException($"image '{name}' has fastfile pixels but is {width}x{height}");
        try
        {
            long mip0 = T6ImagePixels.CardMemoryForMip(loadDef.Format, width, height);
            if (mip0 > loadDef.Data.Length)
                throw new InvalidDataException($"mip 0 needs {mip0} bytes, resourceSize is {loadDef.Data.Length}");
            var rgba = T6ImagePixels.ToRgba8(loadDef.Format, loadDef.Data.Span[..(int)mip0], width, height);
            return new Loaded(new T6DecodedImage(width, height, rgba), Origin.Fastfile, loadDef.Format, null);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"image '{name}' (Fastfile): {e.Message}", e);
        }
    }

    /// <summary>
    /// Image_LoadFromIPak (t6mp 0x00777850) with the streamedParts[0] placement IPak_BuildAdjacencyInfo
    /// (server 0x008265b0) computes: only images with GfxImage.streaming != 0 are placed; live packs are visited in
    /// slot order and a pack replaces an earlier placement only if its priority is strictly higher; the INDEX key is
    /// (GfxImage.hash &lt;&lt; 32) | streamedParts[0].hash. Image_LoadFromIPak then needs streamedPartCount != 0 and a
    /// non-zero size and offset, and allocates levelCountAndSize &gt;&gt; 4 bytes for the IWI it rebuilds.
    /// </summary>
    (bool Found, Loaded? Image) LoadFromIPak(XMemory zone, uint image, string name, ulong maximumTemporaryBytes)
    {
        byte[]? file = ReadIPakIwi(zone, image, out string? pack, maximumTemporaryBytes);
        if (file is null) return (false, null);
        using var retained = T6ContentLoadingProfile.Retain(file.LongLength);
        return (true, FromIwi(file, Origin.IPak, pack, name));
    }

    // The IWI file Image_LoadFromIPak rebuilds for the image, or null when no live pack places it.
    // Pins the winning pack under packLock_, then runs the positional read and LZO decode outside packLock_
    // so concurrent asset loads can read from IPAKs in parallel (up to T6IPak.MaximumConcurrentReads).
    byte[]? ReadIPakIwi(XMemory zone, uint image, out string? pack, ulong maximumTemporaryBytes = ulong.MaxValue)
    {
        pack = null;
        if (zone.U8(image + L.GfxImage.streaming) == 0 || zone.U8(image + L.GfxImage.streamedPartCount) == 0)
            return null;
        uint part = image + L.GfxImage.streamedParts;
        uint imageHash = zone.U32(image + L.GfxImage.hash);
        uint partHash = zone.U32(part + L.GfxStreamedPartInfo.hash);
        uint bytes = zone.U32(part + L.GfxStreamedPartInfo.levelCountAndSize) >> 4;

        T6IPak? placed = null;
        T6IPak.SourcePin? pin = null;
        uint offset = 0;
        uint size = 0;
        lock (packLock_)
        {
            foreach (var pak in slots_)
            {
                if (pak == null)
                    continue;
                if (placed != null && placed.Priority >= pak.Priority)
                    continue;
                if (pak.TryFind(imageHash, partHash, out uint o, out uint s))
                {
                    placed = pak;
                    offset = o;
                    size = s;
                }
            }
            if (placed == null || size == 0 || offset == 0)
                return null;
            pin = placed.RetainSelection();
        }
        using (pin)
        {
            if ((ulong)bytes + 0x40000UL > maximumTemporaryBytes)
                throw new T6SourceReadCapacityException((ulong)bytes + 0x40000UL);
            using var retained = T6ContentLoadingProfile.Retain(bytes);
            var file = new byte[bytes];
            // Image_LoadFromIPak returns false on a failed read; the caller then tries the loose file.
            if (!placed.TryReadImageData(offset, file, size, maximumTemporaryBytes - bytes))
                return null;
            pack = placed.Name;
            return file;
        }
    }

    /// <summary>
    /// The six level-0 faces of a cube image (GfxImage.mapType 5) as RGBA8, in D3D face order; null when retail has no
    /// pixels for it. The image is the database's live entry of that name, delay-loaded like
    /// <see cref="Load"/>: the pack's IWI first, then the loose images/&lt;name&gt;.iwi. A cube with fastfile-resident
    /// pixels (loadDef.resourceSize != 0) is not decoded: no retail sky cube is fastfile-resident (all 31 MP skies are
    /// streamed), and its face-major layout is not evidenced here.
    /// </summary>
    public T6DecodedCube? DecodeCube(XAssetDatabase database, string imageName, ulong maximumTemporaryBytes = ulong.MaxValue)
    {
        string bare = imageName.StartsWith(',') ? imageName[1..] : imageName;
        var asset = database.Find(XAssetType.Image, bare)
            ?? throw new InvalidDataException($"image '{bare}' is not registered");
        var memory = database.Memory;
        uint image = asset.Header;
        if (memory.U8(image + L.GfxImage.mapType) != 5)
            throw new InvalidDataException($"image '{bare}' is not a cube (mapType {memory.U8(image + L.GfxImage.mapType)})");
        var recorded = database.TextureLoad(image)
            ?? throw new InvalidDataException($"cube image '{bare}' has no recorded load def");
        if (recorded.Data.Length != 0)
        {
            // Load_Texture client0074e9a0: face-major, mip0-first subresources.
            int size = memory.U16(image + L.GfxImage.width);
            if (size <= 0 || size != memory.U16(image + L.GfxImage.height))
                throw new InvalidDataException($"cube image '{bare}' has invalid face dimensions");
            int count = 1;
            if ((recorded.Flags & 2) == 0) for (int dim = 1; dim < size; dim *= 2) ++count;
            var mips = Enumerable.Range(0, count).Select(_ => new byte[6][]).ToArray();
            int offset = 0;
            for (int face = 0; face < 6; ++face)
                for (int level = 0; level < count; ++level)
                {
                    int dimension = Math.Max(1, size >> level);
                    int bytes = checked((int)T6ImagePixels.CardMemoryForMip(recorded.Format, dimension, dimension));
                    if (offset > recorded.Data.Length - bytes)
                        throw new InvalidDataException($"cube image '{bare}' fastfile mip chain is truncated");
                    mips[level][face] = T6ImagePixels.ToRgba8(recorded.Format,
                        recorded.Data.AsSpan(offset, bytes), dimension, dimension);
                    offset += bytes;
                }
            return new T6DecodedCube(size, mips[0], mips);
        }
        byte[]? file = ReadIPakIwi(memory, image, out string? pack, maximumTemporaryBytes);
        if (file is null)
        {
            string loose = Path.Combine(installRoot_, "images", bare + ".iwi");
            if (!File.Exists(loose))
                return null;
            file = ReadLooseIwi(loose, maximumTemporaryBytes);
        }
        using var retained = T6ContentLoadingProfile.Retain(file.LongLength);
        try
        {
            var iwi = T6Iwi.Parse(file);
            if (!iwi.IsCube)
                throw new InvalidDataException("the IWI of a cube image is not a cube");
            if (iwi.Width != iwi.Height)
                throw new InvalidDataException($"cube faces are {iwi.Width}x{iwi.Height}");
            var mips = Enumerable.Range(0, iwi.LevelCount).Select(_ => new byte[6][]).ToArray();
            for (int level = 0; level < mips.Length; ++level)
                for (int face = 0; face < 6; ++face)
                {
                    int dimension = Math.Max(1, iwi.Width >> level);
                    mips[level][face] = T6ImagePixels.ToRgba8(iwi.Dxgi, iwi.MipFace(file, level, face), dimension, dimension);
                }
            return new T6DecodedCube(iwi.Width, mips[0], mips);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"cube image '{bare}' ({(pack is null ? "loose" : "IPak " + pack)}): {e.Message}", e);
        }
    }

    internal static byte[] ReadLooseIwi(string path, ulong maximumTemporaryBytes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        long bytes = stream.Length;
        if ((ulong)bytes > maximumTemporaryBytes || bytes > Array.MaxLength)
            throw new T6SourceReadCapacityException((ulong)bytes);
        using var retained = T6ContentLoadingProfile.Retain(bytes);
        byte[] file = new byte[checked((int)bytes)];
        int read = 0;
        while (read < file.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count;
            using (T6ContentLoadingProfile.Measure("loose-iwi-read", file.Length - read))
                count = stream.Read(file.AsSpan(read));
            if (count == 0) throw new InvalidDataException($"loose IWI read is short: {path}");
            read += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (stream.Length != bytes) throw new InvalidDataException($"loose IWI changed size during read: {path}");
        return file;
    }

    static Loaded FromIwi(byte[] file, Origin origin, string? pack, string name)
    {
        try
        {
            var iwi = T6Iwi.Parse(file);
            if (iwi.IsCube || iwi.IsVolume)
                return CubeOr3D(iwi.Dxgi, pack);
            if (iwi.Format == 0x13 && ((iwi.Width & 3) != 0 || (iwi.Height & 3) != 0))
                throw new InvalidDataException("R16G16B16A16_FLOAT IWI with a dimension that is not a multiple of 4 has no evidenced row layout");
            var rgba = T6ImagePixels.ToRgba8(iwi.Dxgi, iwi.Mip0(file), iwi.Width, iwi.Height);
            return new Loaded(new T6DecodedImage(iwi.Width, iwi.Height, rgba), origin, iwi.Dxgi, pack);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"image '{name}' ({origin}{(pack != null ? " " + pack : "")}): {e.Message}", e);
        }
    }

    /// <summary>
    /// Snapshot of a texture's source location (fastfile pixels, pinned IPAK span, or loose IWI path) captured
    /// under the provider gate so I/O, LZO decompression, BC decoding, and document encoding can run concurrently
    /// without holding any provider or database lock.
    /// </summary>
    internal sealed class PreparedCapture : IDisposable
    {
        internal required string BareName { get; init; }
        internal required bool Cube { get; init; }
        internal required byte MapType { get; init; }
        internal required int Width { get; init; }
        internal required int Height { get; init; }
        internal ReadOnlyMemory<byte> FastfileData { get; init; }
        internal int FastfileFormat { get; init; }
        internal int FastfileFlags { get; init; }
        internal T6IPak? Pack { get; init; }
        internal T6IPak.SourcePin? Pin { get; set; }
        internal uint Offset { get; init; }
        internal uint CompressedSize { get; init; }
        internal uint IwiBytes { get; init; }
        internal string? LoosePath { get; init; }

        public void Dispose()
        {
            Pin?.Dispose();
            Pin = null;
        }
    }

    /// <summary>
    /// Captures an immutable/pinned source descriptor for <paramref name="imageName"/> while the caller owns
    /// the database view; the returned <see cref="PreparedCapture"/> can then be decoded off-lock on any thread.
    /// </summary>
    internal PreparedCapture PrepareCapture(XAssetDatabase database, string imageName, bool cube)
    {
        string bare = imageName.StartsWith(',') ? imageName[1..] : imageName;
        var asset = database.Find(XAssetType.Image, bare)
            ?? throw new InvalidDataException(
                cube
                    ? $"image '{bare}' is not registered"
                    : $"image '{bare}' is not registered (no loaded zone defines it and no reference created its default)");
        var memory = database.Memory;
        uint image = asset.Header;
        byte mapType = memory.U8(image + L.GfxImage.mapType);
        int width = memory.U16(image + L.GfxImage.width);
        int height = memory.U16(image + L.GfxImage.height);
        if (cube)
        {
            if (mapType != 5)
                throw new InvalidDataException($"image '{bare}' is not a cube (mapType {mapType})");
            var recorded = database.TextureLoad(image)
                ?? throw new InvalidDataException($"cube image '{bare}' has no recorded load def");
            if (recorded.Data.Length != 0)
            {
                return new PreparedCapture
                {
                    BareName = bare, Cube = true, MapType = mapType, Width = width, Height = height,
                    FastfileData = recorded.Data, FastfileFormat = recorded.Format, FastfileFlags = recorded.Flags,
                };
            }
        }
        else
        {
            var loadDef = T6ImageLoadDef.Of(database, asset);
            if (loadDef.Data.Length != 0)
            {
                return new PreparedCapture
                {
                    BareName = bare, Cube = false, MapType = mapType, Width = width, Height = height,
                    FastfileData = loadDef.Data, FastfileFormat = loadDef.Format,
                };
            }
        }

        if (memory.U8(image + L.GfxImage.streaming) != 0 && memory.U8(image + L.GfxImage.streamedPartCount) != 0)
        {
            uint part = image + L.GfxImage.streamedParts;
            uint imageHash = memory.U32(image + L.GfxImage.hash);
            uint partHash = memory.U32(part + L.GfxStreamedPartInfo.hash);
            uint bytes = memory.U32(part + L.GfxStreamedPartInfo.levelCountAndSize) >> 4;
            T6IPak? placed = null;
            uint offset = 0;
            uint size = 0;
            T6IPak.SourcePin? pin = null;
            lock (packLock_)
            {
                foreach (var pak in slots_)
                {
                    if (pak == null) continue;
                    if (placed != null && placed.Priority >= pak.Priority) continue;
                    if (pak.TryFind(imageHash, partHash, out uint o, out uint s))
                    {
                        placed = pak; offset = o; size = s;
                    }
                }
                if (placed != null && size != 0 && offset != 0)
                    pin = placed.RetainSelection();
            }
            if (pin != null)
            {
                return new PreparedCapture
                {
                    BareName = bare, Cube = cube, MapType = mapType, Width = width, Height = height,
                    Pack = placed, Pin = pin, Offset = offset, CompressedSize = size, IwiBytes = bytes,
                    // The fallback when the pack read fails.
                    LoosePath = Path.Combine(installRoot_, "images", bare + ".iwi"),
                };
            }
        }

        return new PreparedCapture
        {
            BareName = bare, Cube = cube, MapType = mapType, Width = width, Height = height,
            LoosePath = Path.Combine(installRoot_, "images", bare + ".iwi"),
        };
    }

    internal static T6DecodedImage? DecodePrepared2D(PreparedCapture source, ulong maximumTemporaryBytes = ulong.MaxValue)
    {
        if (!source.FastfileData.IsEmpty)
        {
            if (source.MapType == 4 || source.MapType == 5)
                return null;
            if (source.MapType != 3)
                throw new InvalidDataException($"image '{source.BareName}' has fastfile pixels with mapType {source.MapType}");
            if (source.Width == 0 || source.Height == 0)
                throw new InvalidDataException($"image '{source.BareName}' has fastfile pixels but is {source.Width}x{source.Height}");
            try
            {
                long mip0 = T6ImagePixels.CardMemoryForMip(source.FastfileFormat, source.Width, source.Height);
                if (mip0 > source.FastfileData.Length)
                    throw new InvalidDataException($"mip 0 needs {mip0} bytes, resourceSize is {source.FastfileData.Length}");
                var rgba = T6ImagePixels.ToRgba8(source.FastfileFormat, source.FastfileData.Span[..(int)mip0], source.Width, source.Height);
                return new T6DecodedImage(source.Width, source.Height, rgba);
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"image '{source.BareName}' (Fastfile): {e.Message}", e);
            }
        }
        if (source.Pack != null)
        {
            if ((ulong)source.IwiBytes + 0x40000UL > maximumTemporaryBytes)
                throw new T6SourceReadCapacityException((ulong)source.IwiBytes + 0x40000UL);
            using var retained = T6ContentLoadingProfile.Retain(source.IwiBytes);
            var file = new byte[source.IwiBytes];
            if (source.Pack.TryReadImageData(source.Offset, file, source.CompressedSize, maximumTemporaryBytes - source.IwiBytes))
                return FromIwi(file, Origin.IPak, source.Pack.Name, source.BareName).Image;
            // Image_LoadFromIPak failed: fall through to the loose file, as Image_LoadFromFileInternal does.
        }
        if (source.LoosePath is null || !File.Exists(source.LoosePath))
            return null;
        byte[] looseFile = ReadLooseIwi(source.LoosePath, maximumTemporaryBytes);
        using var looseRetained = T6ContentLoadingProfile.Retain(looseFile.LongLength);
        return FromIwi(looseFile, Origin.Loose, null, source.BareName).Image;
    }

    internal static T6DecodedCube? DecodePreparedCube(PreparedCapture source, ulong maximumTemporaryBytes = ulong.MaxValue)
    {
        if (!source.FastfileData.IsEmpty)
        {
            int size = source.Width;
            if (size <= 0 || size != source.Height)
                throw new InvalidDataException($"cube image '{source.BareName}' has invalid face dimensions");
            int count = 1;
            if ((source.FastfileFlags & 2) == 0) for (int dim = 1; dim < size; dim *= 2) ++count;
            var mips = Enumerable.Range(0, count).Select(_ => new byte[6][]).ToArray();
            int offset = 0;
            for (int face = 0; face < 6; ++face)
                for (int level = 0; level < count; ++level)
                {
                    int dimension = Math.Max(1, size >> level);
                    int bytes = checked((int)T6ImagePixels.CardMemoryForMip(source.FastfileFormat, dimension, dimension));
                    if (offset > source.FastfileData.Length - bytes)
                        throw new InvalidDataException($"cube image '{source.BareName}' fastfile mip chain is truncated");
                    mips[level][face] = T6ImagePixels.ToRgba8(source.FastfileFormat,
                        source.FastfileData.Span.Slice(offset, bytes), dimension, dimension);
                    offset += bytes;
                }
            return new T6DecodedCube(size, mips[0], mips);
        }
        byte[]? file = null;
        string? pack = null;
        if (source.Pack != null)
        {
            if ((ulong)source.IwiBytes + 0x40000UL > maximumTemporaryBytes)
                throw new T6SourceReadCapacityException((ulong)source.IwiBytes + 0x40000UL);
            using var retained = T6ContentLoadingProfile.Retain(source.IwiBytes);
            var packed = new byte[source.IwiBytes];
            if (source.Pack.TryReadImageData(source.Offset, packed, source.CompressedSize, maximumTemporaryBytes - source.IwiBytes))
            {
                file = packed;
                pack = source.Pack.Name;
            }
        }
        if (file is null)
        {
            // No pack placement, or Image_LoadFromIPak failed: Image_LoadFromFileInternal's loose file.
            if (source.LoosePath is null || !File.Exists(source.LoosePath))
                return null;
            file = ReadLooseIwi(source.LoosePath, maximumTemporaryBytes);
        }
        using var fileRetained = T6ContentLoadingProfile.Retain(file.LongLength);
        try
        {
            var iwi = T6Iwi.Parse(file);
            if (!iwi.IsCube)
                throw new InvalidDataException("the IWI of a cube image is not a cube");
            if (iwi.Width != iwi.Height)
                throw new InvalidDataException($"cube faces are {iwi.Width}x{iwi.Height}");
            var mips = Enumerable.Range(0, iwi.LevelCount).Select(_ => new byte[6][]).ToArray();
            for (int level = 0; level < mips.Length; ++level)
                for (int face = 0; face < 6; ++face)
                {
                    int dimension = Math.Max(1, iwi.Width >> level);
                    mips[level][face] = T6ImagePixels.ToRgba8(iwi.Dxgi, iwi.MipFace(file, level, face), dimension, dimension);
                }
            return new T6DecodedCube(iwi.Width, mips[0], mips);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"cube image '{source.BareName}' ({(pack is null ? "loose" : "IPak " + pack)}): {e.Message}", e);
        }
    }

    public void Dispose()
    {
        lock (packLock_)
            DisposePacks();
    }

    void DisposePacks()
    {
        inspectionPacks_.Clear();
        for (int i = 0; i < MaxPacks; ++i)
        {
            slots_[i]?.Dispose();
            slots_[i] = null;
            refCounts_[i] = 0;
        }
    }
}
