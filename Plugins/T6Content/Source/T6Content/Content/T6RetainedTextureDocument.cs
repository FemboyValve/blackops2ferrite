using System.Buffers;
using System.Buffers.Text;
using Ferrite.Managed;

namespace T6.Content;

// Keeps TJ01's established representation, writing directly into actual native
// capture storage. It creates no payload arrays/base64 strings/MemoryStream copy.
internal static class T6RetainedTextureDocument
{
    internal sealed class Document(IMemoryOwner<byte> allocation, int length) : IDisposable
    {
        IMemoryOwner<byte>? allocation_ = allocation;
        internal ReadOnlyMemory<byte> Bytes =>
            (allocation_ ?? throw new ObjectDisposedException(nameof(Document))).Memory[..length];
        public void Dispose() => Interlocked.Exchange(ref allocation_, null)?.Dispose();
    }

    internal static Document Encode(int width, int height, bool cube,
        ReadOnlyMemory<byte>[][] mips, IExternalContentSourceResource resource,
        CancellationToken cancellation = default)
    {
        if (mips.Length == 0 || mips.Length > 17) throw new InvalidDataException("Texture mip count is invalid");
        // Count the exact wire bytes before allocation, including digits and
        // separators. A constrained caller is charged only the real buffer.
        int length = 0;
        cancellation.ThrowIfCancellationRequested();
        Emit(default, ref length, width, height, cube, mips, true, cancellation);
        IMemoryOwner<byte> owner = resource.Allocate(length, ExternalContentSourceAllocationClass.Encoded);
        try
        {
            int written = 0;
            Emit(owner.Memory.Span[..length], ref written, width, height, cube, mips, false, cancellation);
            if (written != length) throw new InvalidDataException("Texture document length changed");
            return new Document(owner, length);
        }
        catch { owner.Dispose(); throw; }
    }

    static void Emit(Span<byte> output, ref int written, int width, int height, bool cube,
        ReadOnlyMemory<byte>[][] mips, bool count, CancellationToken cancellation)
    {
        if (!cube)
        {
            if (mips.Length != 1 || mips[0].Length != 1) throw new InvalidDataException("2D texture has invalid faces");
            Append("{\"version\":1,\"width\":"u8, output, ref written, count);
        }
        else
        {
            Append(mips.Length > 1 ? "{\"version\":3"u8 : "{\"version\":2"u8, output, ref written, count);
            Append(",\"dimension\":\"cube\",\"width\":"u8, output, ref written, count);
        }
        Number(width, output, ref written, count);
        Append(",\"height\":"u8, output, ref written, count);
        Number(height, output, ref written, count);
        if (!cube)
        {
            Append(",\"rgba\":"u8, output, ref written, count);
            Pixels(mips[0][0].Span, output, ref written, count, cancellation);
        }
        else
        {
            Append(",\"faces\":"u8, output, ref written, count);
            Faces(mips[0], output, ref written, count, cancellation);
            if (mips.Length > 1)
            {
                Append(",\"mips\":["u8, output, ref written, count);
                for (int level = 1; level < mips.Length; ++level)
                {
                    if (level != 1) Append(","u8, output, ref written, count);
                    Faces(mips[level], output, ref written, count, cancellation);
                }
                Append("]"u8, output, ref written, count);
            }
        }
        Append("}"u8, output, ref written, count);
    }

    static void Faces(ReadOnlyMemory<byte>[] faces, Span<byte> output, ref int written, bool count,
        CancellationToken cancellation)
    {
        if (faces.Length != 6) throw new InvalidDataException("Cube texture must have six faces");
        Append("["u8, output, ref written, count);
        for (int face = 0; face < 6; ++face)
        {
            if (face != 0) Append(","u8, output, ref written, count);
            Pixels(faces[face].Span, output, ref written, count, cancellation);
        }
        Append("]"u8, output, ref written, count);
    }

    static void Pixels(ReadOnlySpan<byte> pixels, Span<byte> output, ref int written, bool count,
        CancellationToken cancellation)
    {
        Append("\""u8, output, ref written, count);
        int encoded = Base64.GetMaxEncodedToUtf8Length(pixels.Length);
        if (count) written = checked(written + encoded);
        else
        {
            int initial = written;
            for (int cursor = 0; cursor < pixels.Length;)
            {
                cancellation.ThrowIfCancellationRequested();
                // Every nonfinal input chunk is divisible by three, preserving
                // exact base64 bytes without padding in the middle of a face.
                int bytes = Math.Min(12288, pixels.Length - cursor);
                if (Base64.EncodeToUtf8(pixels.Slice(cursor, bytes), output[written..], out int consumed,
                    out int actual) != OperationStatus.Done || consumed != bytes)
                    throw new InvalidDataException("Texture base64 encoding failed");
                cursor += consumed; written = checked(written + actual);
            }
            if (written - initial != encoded) throw new InvalidDataException("Texture base64 size changed");
        }
        Append("\""u8, output, ref written, count);
    }

    static void Append(ReadOnlySpan<byte> value, Span<byte> output, ref int written, bool count)
    {
        if (!count) value.CopyTo(output[written..]);
        written = checked(written + value.Length);
    }

    static void Number(int value, Span<byte> output, ref int written, bool count)
    {
        Span<byte> digits = stackalloc byte[11];
        if (!Utf8Formatter.TryFormat(value, digits, out int length))
            throw new InvalidDataException("Texture dimension encoding failed");
        Append(digits[..length], output, ref written, count);
    }
}
