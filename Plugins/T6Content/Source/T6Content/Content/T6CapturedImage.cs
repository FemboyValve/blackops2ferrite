using System.Collections.ObjectModel;
using System.Security.Cryptography;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>Owned original 2D subresources; no zone pointers, BC decoding or generated mips.</summary>
public sealed class T6CapturedImage
{
    public sealed class Mip
    {
        readonly byte[] bytes;
        internal Mip(int width, int height, int pitch, ReadOnlySpan<byte> source)
        { Width = width; Height = height; RowPitch = pitch; bytes = source.ToArray(); Sha256 = Convert.ToHexString(SHA256.HashData(bytes)); }
        public int Width { get; }
        public int Height { get; }
        public int RowPitch { get; }
        public int ByteCount => bytes.Length;
        public string Sha256 { get; }
        [System.Text.Json.Serialization.JsonIgnore]
        public ReadOnlySpan<byte> Bytes => bytes;
    }
    internal T6CapturedImage(string name, int format, byte flags, string origin, Mip[] mips)
    { Name = name; Format = format; Flags = flags; Origin = origin; Mips = new ReadOnlyCollection<Mip>(mips); }
    public string Name { get; }
    public int Format { get; } // Original DXGI format, including sRGB variants.
    public bool Srgb => Format is 29 or 72 or 75 or 78 or 91 or 93 or 99;
    public byte Flags { get; }
    public string Origin { get; }
    public IReadOnlyList<Mip> Mips { get; }

    internal static int LinearFormat(int format) => format switch { 29 => 28, 72 => 71, 75 => 74, 78 => 77, _ => format };
    internal static int Pitch(int format, int width) => checked((int)T6ImagePixels.CardMemoryForMip(LinearFormat(format), width, 1));

    // Load_Texture client0074e9a0: mip0-first and tightly packed block rows.
    internal static T6CapturedImage Fastfile(string name, int width, int height, T6TextureLoad load)
    {
        if (width <= 0 || height <= 0) throw new InvalidDataException("Invalid captured image dimensions");
        int count = 1;
        if ((load.Flags & 2) == 0)
            for (int dimension = 1; dimension < width || dimension < height; dimension *= 2) ++count;
        var mips = new Mip[count];
        int offset = 0;
        for (int level = 0; level < count; ++level)
        {
            int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
            int bytes = checked((int)T6ImagePixels.CardMemoryForMip(LinearFormat(load.Format), w, h));
            if (offset > load.Data.Length - bytes) throw new InvalidDataException($"Image '{name}' mip {level} is truncated");
            mips[level] = new(w, h, Pitch(load.Format, w), load.Data.AsSpan(offset, bytes));
            offset += bytes;
        }
        if (offset != load.Data.Length) throw new InvalidDataException($"Image '{name}' mip chain has unaccounted bytes");
        return new(name, load.Format, load.Flags, "Fastfile", mips);
    }

    internal static T6CapturedImage Iwi(string name, byte[] file, string origin)
    {
        var iwi = T6Iwi.Parse(file);
        if (iwi.IsCube || iwi.IsVolume) throw new NotSupportedException($"FX image '{name}' requires a cube/volume publication contract");
        var mips = new Mip[iwi.LevelCount];
        for (int level = 0; level < mips.Length; ++level)
        {
            int w = Math.Max(1, iwi.Width >> level), h = Math.Max(1, iwi.Height >> level);
            // Image_LoadDxtc also handles format 0x13 using 128-byte
            // blocks. Preserve its actual descriptor pitch and bytes;
            // a publisher must validate these against the typed GPU resource.
            int pitch = iwi.Format == 0x13 ? checked(((w + 3) >> 2) * 128) : Pitch(iwi.Dxgi, w);
            mips[level] = new(w, h, pitch, iwi.MipFace(file, level, 0));
        }
        return new(name, iwi.Dxgi, iwi.Flags, origin, mips);
    }
}

public sealed partial class T6ImageSource
{
    /// <summary>Copies every authored mip from the actual material's image pointer before zone retirement.</summary>
    public T6CapturedImage CaptureImage(XAssetDatabase database, uint image)
    {
        var memory = database.Memory;
        string name = memory.CString(memory.U32(image + L.GfxImage.name));
        if (memory.U8(image + L.GfxImage.mapType) != 3)
            throw new NotSupportedException($"FX image '{name}' is not a 2D image");
        var load = database.TextureLoad(image) ?? throw new InvalidDataException($"Image '{name}' has no captured Load_Texture record");
        if (load.Data.Length != 0)
            return T6CapturedImage.Fastfile(name, memory.U16(image + L.GfxImage.width), memory.U16(image + L.GfxImage.height), load);
        byte[]? iwi = ReadIPakIwi(memory, image, out string? pack);
        if (iwi is not null) return T6CapturedImage.Iwi(name, iwi, "IPak " + pack);
        string path = Path.Combine(installRoot_, "images", name.TrimStart(',') + ".iwi");
        if (!File.Exists(path)) throw new InvalidDataException($"Image '{name}' has no source pixels to retain");
        return T6CapturedImage.Iwi(name, File.ReadAllBytes(path), "Loose");
    }
}
