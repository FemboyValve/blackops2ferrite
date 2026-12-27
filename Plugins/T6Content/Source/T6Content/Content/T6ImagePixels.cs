using System.Buffers.Binary;

namespace T6.Content;

/// <summary>DXGI pixel formats T6 images use, and their conversion of one mip to RGBA8.</summary>
/// <remarks>
/// The set is exactly the IWI formats Image_LoadFromData (server 0x008e46a0) accepts plus the DXGI values the
/// fastfile-embedded images carry (measured on the retail maps; see ImageCommand). Mip byte sizes are retail's
/// Image_GetCardMemoryAmountForMipLevel (server 0x008eece0) for fastfile images and Image_LoadBitmap /
/// Image_LoadDxtc (server 0x008e4340 / 0x008e44f0) for IWI images.
/// </remarks>
internal static class T6ImagePixels
{
    public const int R16G16B16A16Float = 10;
    public const int R8G8B8A8Unorm = 28;
    public const int A8Unorm = 65;
    public const int Bc1Unorm = 71;
    public const int Bc2Unorm = 74;
    public const int Bc3Unorm = 77;
    public const int Bc5Unorm = 83;

    public static string Name(int dxgi) => dxgi switch
    {
        R16G16B16A16Float => "R16G16B16A16_FLOAT",
        R8G8B8A8Unorm => "R8G8B8A8_UNORM",
        A8Unorm => "A8_UNORM",
        Bc1Unorm => "BC1_UNORM",
        Bc2Unorm => "BC2_UNORM",
        Bc3Unorm => "BC3_UNORM",
        Bc5Unorm => "BC5_UNORM",
        _ => $"DXGI_{dxgi}",
    };

    /// <summary>
    /// Image_GetCardMemoryAmountForMipLevel restricted to the formats decoded here; retail returns 0 for any other
    /// format, which cannot be decoded, so that throws.
    /// </summary>
    public static long CardMemoryForMip(int dxgi, int width, int height) => dxgi switch
    {
        R16G16B16A16Float => (long)width * height * 8,
        R8G8B8A8Unorm => (long)width * height * 4,
        A8Unorm => (long)width * height,
        Bc1Unorm => (long)((width + 3) >> 2) * ((height + 3) >> 2) * 8,
        Bc2Unorm or Bc3Unorm or Bc5Unorm => (long)((width + 3) >> 2) * ((height + 3) >> 2) * 16,
        _ => throw new InvalidDataException($"unsupported image format {Name(dxgi)}"),
    };

    /// <summary>Converts one tightly packed mip (rows top first) of <paramref name="dxgi"/> to RGBA8.</summary>
    public static byte[] ToRgba8(int dxgi, ReadOnlySpan<byte> src, int width, int height)
    {
        long needed = CardMemoryForMip(dxgi, width, height);
        if (src.Length < needed)
            throw new InvalidDataException($"{Name(dxgi)} mip of {width}x{height} needs {needed} bytes, has {src.Length}");
        var rgba = new byte[checked(width * height * 4)];
        ToRgba8(dxgi, src, width, height, rgba);
        return rgba;
    }

    // Retained operations supply genuinely caller-owned decoded storage.
    internal static void ToRgba8(int dxgi, ReadOnlySpan<byte> src, int width, int height,
        Span<byte> rgba, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        long needed = CardMemoryForMip(dxgi, width, height);
        if (src.Length < needed)
            throw new InvalidDataException($"{Name(dxgi)} mip of {width}x{height} needs {needed} bytes, has {src.Length}");
        if (width <= 0 || height <= 0 || rgba.Length != checked(width * height * 4))
            throw new InvalidDataException("RGBA destination does not match image dimensions");
        rgba.Clear();
        switch (dxgi)
        {
            case R8G8B8A8Unorm:
                src[..rgba.Length].CopyTo(rgba);
                break;
            case A8Unorm:
                // D3D11 samples A8_UNORM as (0, 0, 0, A).
                for (int i = 0; i < width * height; ++i)
                {
                    if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    rgba[i * 4 + 3] = src[i];
                }
                break;
            case R16G16B16A16Float:
                // IEEE half per channel; values are saturated to [0, 1] and stored as UNORM8 (XMStoreUByteN4).
                for (int i = 0; i < width * height * 4; ++i)
                {
                    if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    rgba[i] = T6BcDecoder.Store((float)BinaryPrimitives.ReadHalfLittleEndian(src.Slice(i * 2, 2)));
                }
                break;
            case Bc1Unorm:
                T6BcDecoder.DecodeBc1(src, width, height, rgba, cancellation);
                break;
            case Bc2Unorm:
                T6BcDecoder.DecodeBc2(src, width, height, rgba, cancellation);
                break;
            case Bc3Unorm:
                T6BcDecoder.DecodeBc3(src, width, height, rgba, cancellation);
                break;
            case Bc5Unorm:
                T6BcDecoder.DecodeBc5(src, width, height, rgba, cancellation);
                break;
            default:
                throw new InvalidDataException($"unsupported image format {Name(dxgi)}");
        }
    }
}
