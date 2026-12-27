using System.Buffers.Binary;

namespace T6.Content;

/// <summary>A parsed IWI v27 image file (<c>GfxImageFileHeader</c>, 0x40 bytes, then the mip data).</summary>
/// <remarks>
/// Header: char tag[3] "IWi", u8 version (0x1b), u8 format, u8 flags, s16 dimensions[3], float gamma,
/// u8 maxGlossForMip[16], int fileSizeForPicmip[8] (ghidra_types.h GfxImageFileHeader). Version check and the
/// tag test are Image_LoadFromFileInternal's (server 0x008e47a0). Format -> DXGI and bitmap/DXT split are
/// Image_LoadFromData (server 0x008e46a0): 1 R8G8B8A8 (4 bytes/px), 5 A8 (1), 0x0b BC1 (8 bytes/block), 0x0c BC2 (16),
/// 0x0d BC3 (16), 0x0e BC5 (16), 0x13 R16G16B16A16_FLOAT (0x80 bytes per 4x4 block, i.e. DXT-style block rounding).
/// Mip walk: Image_LoadBitmap / Image_LoadDxtc (server 0x008e4340 / 0x008e44f0): levelCount is 1 with flags &amp; 2,
/// else 1 + the doublings until 2^n covers every dimension; face count 6 for flags &amp; 4 (cube), dimensions[2] for
/// flags &amp; 8 (3D), else 1; data runs from the smallest level (levelCount-1) up to level 0, the faces of a level
/// consecutive, each level's size computed from max(1, dim &gt;&gt; level).
/// </remarks>
internal sealed class T6Iwi
{
    public const int HeaderSize = 0x40;
    public const byte Version = 0x1b;
    public const byte FlagNoMips = 2;
    public const byte FlagCube = 4;
    public const byte FlagVolume = 8;

    public required byte Format { get; init; }
    public required byte Flags { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Depth { get; init; }
    public required int FileSize { get; init; }

    public bool IsCube => (Flags & FlagCube) != 0;
    public bool IsVolume => (Flags & FlagVolume) != 0;

    /// <summary>The DXGI format Image_LoadFromData creates for this IWI format.</summary>
    public int Dxgi => DxgiOf(Format);

    public static int DxgiOf(byte format) => format switch
    {
        0x01 => T6ImagePixels.R8G8B8A8Unorm,
        0x05 => T6ImagePixels.A8Unorm,
        0x0b => T6ImagePixels.Bc1Unorm,
        0x0c => T6ImagePixels.Bc2Unorm,
        0x0d => T6ImagePixels.Bc3Unorm,
        0x0e => T6ImagePixels.Bc5Unorm,
        0x13 => T6ImagePixels.R16G16B16A16Float,
        // Image_LoadFromData's switch has no default: any other format creates no texture.
        _ => throw new InvalidDataException($"IWI format 0x{format:x2} is not loaded by Image_LoadFromData"),
    };

    public static T6Iwi Parse(ReadOnlySpan<byte> file) => ParseHeader(file, file.Length);

    /// <summary>The header of an IWI file of <paramref name="fileLength"/> bytes whose pixels are not read yet.</summary>
    public static T6Iwi ParseHeader(ReadOnlySpan<byte> file, int fileLength)
    {
        if (file.Length < HeaderSize)
            throw new InvalidDataException("IWI file is truncated (no header)");
        if (file[0] != 'I' || file[1] != 'W' || file[2] != 'i')
            throw new InvalidDataException("not an IW image");
        if (file[3] != Version)
            throw new InvalidDataException($"IWI version {file[3]} should be {Version}");
        var iwi = new T6Iwi
        {
            Format = file[4],
            Flags = file[5],
            Width = BinaryPrimitives.ReadInt16LittleEndian(file[6..]),
            Height = BinaryPrimitives.ReadInt16LittleEndian(file[8..]),
            Depth = BinaryPrimitives.ReadInt16LittleEndian(file[10..]),
            FileSize = BinaryPrimitives.ReadInt32LittleEndian(file[0x20..]),
        };
        if (iwi.Width <= 0 || iwi.Height <= 0 || iwi.Depth <= 0)
            throw new InvalidDataException($"IWI dimensions {iwi.Width}x{iwi.Height}x{iwi.Depth} are invalid");
        if (iwi.FileSize < HeaderSize || iwi.FileSize > fileLength)
            throw new InvalidDataException($"IWI fileSizeForPicmip[0] {iwi.FileSize} does not fit the {fileLength}-byte file");
        _ = iwi.Dxgi;
        return iwi;
    }

    public int LevelCount
    {
        get
        {
            if ((Flags & FlagNoMips) != 0)
                return 1;
            int levels = 1;
            for (uint dim = 1; dim < (uint)Width || dim < (uint)Height || dim < (uint)Depth; dim *= 2)
                ++levels;
            return levels;
        }
    }

    int FaceCount => IsCube ? 6 : IsVolume ? Depth : 1;

    long LevelBytes(int level)
    {
        int w = Math.Max(1, Width >> level);
        int h = Math.Max(1, Height >> level);
        return Format switch
        {
            0x01 => (long)w * h * 4,
            0x05 => (long)w * h,
            0x0b => (long)((w + 3) >> 2) * ((h + 3) >> 2) * 8,
            0x0c or 0x0d or 0x0e => (long)((w + 3) >> 2) * ((h + 3) >> 2) * 16,
            0x13 => (long)((w + 3) >> 2) * ((h + 3) >> 2) * 0x80,
            _ => throw new InvalidDataException($"IWI format 0x{Format:x2} is not loaded by Image_LoadFromData"),
        };
    }

    /// <summary>
    /// The bytes of level 0, face 0 (the last level in the file). The walk over every level must end exactly at
    /// fileSizeForPicmip[0], which is what the retail packs were verified to satisfy.
    /// </summary>
    public ReadOnlySpan<byte> Mip0(ReadOnlySpan<byte> file) => Level0Face(file, 0);

    /// <summary>
    /// The bytes of level 0 of one face (level 0 is the last level in the file, its faces consecutive). A cube's face f
    /// is D3D11 array slice f (Image_LoadDxtc / Image_LoadBitmap subresource face * levelCount + level), i.e. the D3D
    /// cube face order +X, -X, +Y, -Y, +Z, -Z.
    /// </summary>
    public ReadOnlySpan<byte> Level0Face(ReadOnlySpan<byte> file, int face)
        => MipFace(file, 0, face);

    public ReadOnlySpan<byte> MipFace(ReadOnlySpan<byte> file, int requestedLevel, int face)
    {
        var (offset, length) = MipFaceRange(requestedLevel, face);
        return file.Slice(offset, length);
    }

    /// <summary>The byte range of one level of one face inside the file (see <see cref="MipFace"/>).</summary>
    public (int Offset, int Length) MipFaceRange(int requestedLevel, int face)
    {
        int faces = FaceCount;
        if (face < 0 || face >= faces)
            throw new ArgumentOutOfRangeException(nameof(face), $"IWI has {faces} faces");
        if (requestedLevel < 0 || requestedLevel >= LevelCount)
            throw new ArgumentOutOfRangeException(nameof(requestedLevel));
        long offset = HeaderSize;
        for (int level = LevelCount - 1; level > requestedLevel; --level)
            offset += LevelBytes(level) * faces;
        long mipBytes = LevelBytes(requestedLevel);
        long end = offset;
        for (int level = requestedLevel; level >= 0; --level) end += LevelBytes(level) * faces;
        if (end != FileSize)
            throw new InvalidDataException($"IWI mip chain ends at {end}, fileSizeForPicmip[0] is {FileSize}");
        return (checked((int)(offset + mipBytes * face)), checked((int)mipBytes));
    }
}
