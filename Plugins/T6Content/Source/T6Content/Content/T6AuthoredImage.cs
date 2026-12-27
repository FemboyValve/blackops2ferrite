using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// The authored subresources of one GfxImage, exactly as retail hands them to D3D11: the storage format, the level
/// 0 dimensions, the faces and every published mip level, each subresource a view into the retained source bytes
/// (a fastfile's GfxImageLoadDef data, or the IWI file a pack or the loose images/ directory holds). Nothing is
/// decoded: TJ01 publishes these bytes as they are (T6TextureContainer).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Fastfile pixels (Load_Texture, t6mp 0x0074e9a0, Game/Client/src/PC/r_init_pc/r_image_tex.cpp): the face-major,
/// mip-0-first descriptor walk over the level count the flags and dimensions give (1 with flags &amp; 2, else 1 + the
/// doublings until every dimension is covered), each mip Image_GetCardMemoryAmountForMipLevel bytes; the texture is
/// created with D3D11 MipLevels = loadDef.levelCount (Image_Create2DTexture_PC / Image_CreateCubeTexture_PC).</item>
/// <item>IWI files (Image_LoadFromData / Image_LoadDxtc / Image_LoadBitmap, server 0x008e46a0 / 0x008e44f0 /
/// 0x008e4340): smallest level first, the faces of a level consecutive, descriptors from the computed count down to
/// the image's picmip; Image_Setup (t6mp 0x0077fe30) creates MipLevels = (flags &gt;&gt; 1) &amp; 1. Picmip is runtime
/// state (Image_PicmipForSemantic from the r_picmip dvars, 0 at the highest texture quality): level 0 is published,
/// as the provider always did.</item>
/// <item>D3D11 MipLevels 0 is the full chain, 1 + floor(log2(max(width, height))). The descriptor walk rounds up, so a
/// non-power-of-two image has one more descriptor (a second 1x1 level) than its texture has levels; D3D reads the first
/// MipLevels descriptors of each face, and exactly those levels are published.</item>
/// </list>
/// What has no evidenced or representable form is refused with a reason, never decoded or reinterpreted: volume
/// images; sRGB DXGI formats (TEX0 has no typed colour encoding yet); IWI R16G16B16A16_FLOAT, whose descriptor pitch is
/// 128 bytes per 4 texels of width (Image_LoadDxtc bytesPerBlock 0x80) where the texels are 8 bytes; a fastfile cube
/// whose created level count differs from its descriptor walk (D3D would read another face's descriptors).
/// </remarks>
internal sealed class T6AuthoredImage
{
    // [level][face]: views into the retained source.
    readonly ReadOnlyMemory<byte>[][] subresources_;

    T6AuthoredImage(string name, int dxgi, int width, int height, bool cube, ReadOnlyMemory<byte>[][] subresources)
    {
        Name = name;
        Dxgi = dxgi;
        Width = width;
        Height = height;
        Cube = cube;
        subresources_ = subresources;
    }

    public string Name { get; }
    /// <summary>The DXGI format retail creates the texture with.</summary>
    public int Dxgi { get; }
    public int Width { get; }
    public int Height { get; }
    public bool Cube { get; }
    public int Faces => Cube ? 6 : 1;
    public int Levels => subresources_.Length;

    public ReadOnlyMemory<byte> Subresource(int level, int face) => subresources_[level][face];

    public int LevelWidth(int level) => Math.Max(1, Width >> level);
    public int LevelHeight(int level) => Math.Max(1, Height >> level);

    /// <summary>The bytes of every subresource.</summary>
    public long SourceBytes => subresources_.Sum(level => level.Sum(face => (long)face.Length));

    // DXGI_FORMAT values with an sRGB view (Load_Texture creates the loadDef's format as is).
    internal static bool IsSrgb(int dxgi) => dxgi is 29 or 72 or 75 or 78 or 91 or 93 or 99;

    /// <summary>D3D11's level count for MipLevels 0: 1 + floor(log2(max(width, height))).</summary>
    internal static int FullChain(int width, int height)
    {
        int levels = 1;
        for (int size = Math.Max(width, height); size > 1; size >>= 1)
            ++levels;
        return levels;
    }

    /// <summary>Load_Texture's descriptor level count for a fastfile image (flags &amp; 2: no mips).</summary>
    internal static int DescriptorLevels(byte flags, int width, int height, int depth = 1)
    {
        if ((flags & 2) != 0)
            return 1;
        int levels = 1;
        for (uint dimension = 1; dimension < (uint)width || dimension < (uint)height || dimension < (uint)depth;
             dimension *= 2)
            ++levels;
        return levels;
    }

    /// <summary>
    /// The pixels a fastfile carries (loadDef.resourceSize != 0): <paramref name="mapType"/> 3 is a 2D image, 5 a cube.
    /// <paramref name="data"/> must be exactly the descriptor walk's bytes.
    /// </summary>
    internal static T6AuthoredImage FromFastfile(string name, byte mapType, int width, int height, int format,
        byte flags, int levelCount, ReadOnlyMemory<byte> data)
    {
        if (mapType == 4)
            throw new NotSupportedException($"image '{name}' is a fastfile volume texture; TJ01 has no volume form");
        if (mapType is not (3 or 5))
            throw new InvalidDataException($"image '{name}' has fastfile pixels with mapType {mapType}");
        bool cube = mapType == 5;
        if (width <= 0 || height <= 0 || cube && width != height)
            throw new InvalidDataException($"image '{name}' has fastfile pixels but is {width}x{height}");
        RequireRepresentable(name, format);
        int descriptors = DescriptorLevels(flags, width, height);
        int created = levelCount == 0 ? FullChain(width, height) : levelCount;
        if (created > descriptors)
            throw new InvalidDataException(
                $"image '{name}' creates {created} levels from a {descriptors}-level descriptor walk");
        // D3D reads subresource face * MipLevels + level; the walk lays a face out every `descriptors` levels.
        if (cube && created != descriptors)
            throw new NotSupportedException(
                $"cube image '{name}' creates {created} levels of a {descriptors}-level face-major walk");
        levelCount = created;
        int faces = cube ? 6 : 1;
        var subresources = new ReadOnlyMemory<byte>[levelCount][];
        for (int level = 0; level < levelCount; ++level)
            subresources[level] = new ReadOnlyMemory<byte>[faces];
        int offset = 0;
        for (int face = 0; face < faces; ++face)
        {
            for (int level = 0; level < descriptors; ++level)
            {
                int bytes = checked((int)T6ImagePixels.CardMemoryForMip(format, Math.Max(1, width >> level),
                    Math.Max(1, height >> level)));
                if (offset > data.Length - bytes)
                    throw new InvalidDataException($"image '{name}' fastfile mip {level} of face {face} is truncated");
                if (level < levelCount)
                    subresources[level][face] = data.Slice(offset, bytes);
                offset += bytes;
            }
        }
        if (offset != data.Length)
            throw new InvalidDataException(
                $"image '{name}' fastfile pixels are {data.Length} bytes; the descriptor walk covers {offset}");
        return new T6AuthoredImage(name, format, width, height, cube, subresources);
    }

    /// <summary>An IWI file (a pack's rebuilt file or a loose one) of a 2D or (<paramref name="cube"/>) cube image.</summary>
    internal static T6AuthoredImage FromIwi(string name, ReadOnlyMemory<byte> file, bool cube)
    {
        var iwi = T6Iwi.Parse(file.Span);
        if (iwi.IsVolume)
            throw new NotSupportedException($"image '{name}' is a volume IWI; TJ01 has no volume form");
        if (iwi.IsCube != cube)
            throw new InvalidDataException(cube ? $"the IWI of cube image '{name}' is not a cube"
                : $"the IWI of 2D image '{name}' is a cube");
        if (cube && iwi.Width != iwi.Height)
            throw new InvalidDataException($"cube image '{name}' faces are {iwi.Width}x{iwi.Height}");
        if (iwi.Format == 0x13)
            throw new NotSupportedException($"image '{name}' is an R16G16B16A16_FLOAT IWI: Image_LoadDxtc gives it a " +
                "128-byte-per-4-texel row pitch, which has no evidenced texel layout");
        int descriptors = iwi.LevelCount, faces = cube ? 6 : 1;
        int levels = (iwi.Flags & T6Iwi.FlagNoMips) != 0 ? 1 : FullChain(iwi.Width, iwi.Height);
        if (levels > descriptors)
            throw new InvalidDataException($"image '{name}' creates {levels} levels from {descriptors} IWI levels");
        // As for a fastfile cube: D3D's face stride is its level count, the descriptors' the walk's.
        if (cube && levels != descriptors)
            throw new NotSupportedException($"cube image '{name}' creates {levels} levels of a {descriptors}-level IWI");
        var subresources = new ReadOnlyMemory<byte>[levels][];
        for (int level = 0; level < levels; ++level)
        {
            subresources[level] = new ReadOnlyMemory<byte>[faces];
            for (int face = 0; face < faces; ++face)
            {
                // The range is validated against the whole walk ending at fileSizeForPicmip[0].
                var (offset, length) = iwi.MipFaceRange(level, face);
                subresources[level][face] = file.Slice(offset, length);
            }
        }
        return new T6AuthoredImage(name, iwi.Dxgi, iwi.Width, iwi.Height, cube, subresources);
    }

    static void RequireRepresentable(string name, int format)
    {
        if (IsSrgb(format))
            throw new NotSupportedException($"image '{name}' is authored as sRGB DXGI format {format}; TEX0 has no typed " +
                "colour encoding to sample it as sRGB");
        _ = T6ImagePixels.CardMemoryForMip(format, 1, 1);
    }
}

public sealed partial class T6ImageSource
{
    /// <summary>
    /// The authored image of the database's live entry of that name (the defining zone's GfxImage, the active
    /// override, or a default stub), with the source bytes its subresources view; null when retail has no pixels for
    /// it (Image_AssignDefaultTexture). Resolved exactly as <see cref="Load"/>: fastfile pixels, then the pack that
    /// places it, then the loose images/&lt;name&gt;.iwi.
    /// </summary>
    internal T6AuthoredImage? LoadAuthored(XAssetDatabase database, string imageName, bool cube,
        ulong maximumTemporaryBytes = ulong.MaxValue)
    {
        string bare = imageName.StartsWith(',') ? imageName[1..] : imageName;
        var asset = database.Find(XAssetType.Image, bare)
            ?? throw new InvalidDataException(
                $"image '{bare}' is not registered (no loaded zone defines it and no reference created its default)");
        var memory = database.Memory;
        uint image = asset.Header;
        byte mapType = memory.U8(image + L.GfxImage.mapType);
        if ((mapType == 5) != cube)
            throw new InvalidDataException($"image '{bare}' has mapType {mapType}; a {(cube ? "cube" : "2D")} texture was requested");
        var load = database.TextureLoad(image)
            ?? throw new InvalidDataException($"image '{bare}' has no load def recorded by Load_Texture");
        if (load.Data.Length != 0)
            return T6AuthoredImage.FromFastfile(bare, mapType, memory.U16(image + L.GfxImage.width),
                memory.U16(image + L.GfxImage.height), load.Format, load.Flags, load.LevelCount, load.Data);
        string? pack = null;
        byte[]? file = ReadIPakIwi(memory, image, out pack, maximumTemporaryBytes);
        if (file is null)
        {
            string loose = Path.Combine(installRoot_, "images", bare + ".iwi");
            if (!File.Exists(loose))
                return null; // Image_AssignDefaultTexture
            file = ReadLooseIwi(loose, maximumTemporaryBytes);
        }
        try
        {
            return T6AuthoredImage.FromIwi(bare, file, cube);
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"image '{bare}' ({(pack is null ? "loose" : "IPak " + pack)}): {e.Message}", e);
        }
    }
}
