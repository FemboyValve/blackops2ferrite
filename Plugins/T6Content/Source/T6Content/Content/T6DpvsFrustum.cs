using System.Numerics;
using System.Buffers.Binary;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace T6.Content;

/// <summary>Whole original ZM0071aca0 R_FrustumClipPlanes, paired server00881d60.
/// Consumes the real supplied view-projection matrix and clip-space side planes;
/// matrix/camera ownership, portal traversal and occluder production remain separate.</summary>
internal static class T6DpvsFrustum
{
    internal const int PlaneSize = 20;

    // Matrix storage is the original four contiguous vec4 rows, not a transposed
    // System.Numerics camera convention. The original leaves byte19 (pad) untouched.
    internal static void Write(ReadOnlySpan<float> matrix, ReadOnlySpan<Vector4> sidePlanes,
        Span<byte> destination)
    {
        if (matrix.Length != 16) throw new ArgumentException("Original view-projection matrix requires sixteen values", nameof(matrix));
        if (destination.Length < checked(sidePlanes.Length * PlaneSize)) throw new ArgumentException("Frustum output is too short", nameof(destination));
        if (!Sse.IsSupported) throw new PlatformNotSupportedException("Original DPVS frustum arithmetic requires scalar SSE");
        for (int i = 0; i < sidePlanes.Length; ++i)
        {
            Vector4 side = sidePlanes[i];
            float x = FirstRow(matrix[..4], side), y = Row(matrix.Slice(4, 4), side);
            float z = Row(matrix.Slice(8, 4), side), w = Row(matrix.Slice(12, 4), side);
            // Original ADDSS: y*y + x*x, then z*z. No epsilon or degenerate fallback.
            float lengthSquared = Add(Multiply(y, y), Multiply(x, x));
            lengthSquared = Add(lengthSquared, Multiply(z, z));
            float inverseLength = Sse.DivideScalar(Vector128.CreateScalar(1.0f),
                Sse.SqrtScalar(Vector128.CreateScalar(lengthSquared))).ToScalar();
            x = Multiply(x, inverseLength); y = Multiply(y, inverseLength);
            z = Multiply(z, inverseLength); w = Multiply(inverseLength, w);
            Span<byte> output = destination.Slice(i * PlaneSize, PlaneSize);
            Store(output, 0, x); Store(output, 4, y); Store(output, 8, z); Store(output, 12, w);
            output[16] = Side(x, 0); output[17] = Side(y, 4); output[18] = Side(z, 8);
        }
    }

    internal static Vector4[] Planes(ReadOnlySpan<float> matrix, ReadOnlySpan<Vector4> sidePlanes)
    {
        byte[] bytes = new byte[checked(sidePlanes.Length * PlaneSize)];
        Write(matrix, sidePlanes, bytes);
        var planes = new Vector4[sidePlanes.Length];
        for (int i = 0; i < planes.Length; ++i)
        {
            ReadOnlySpan<byte> row = bytes.AsSpan(i * PlaneSize, PlaneSize);
            planes[i] = new Vector4(Read(row, 0), Read(row, 4), Read(row, 8), Read(row, 12));
        }
        return planes;
    }

    static float Row(ReadOnlySpan<float> row, Vector4 side)
    {
        float value = Add(Multiply(row[1], side.Y), Multiply(side.X, row[0]));
        value = Add(value, Multiply(row[2], side.Z));
        value = Add(value, Multiply(row[3], side.W));
        return value;
    }

    static float FirstRow(ReadOnlySpan<float> row, Vector4 side)
    {
        float value = Add(Multiply(row[1], side.Y), Multiply(row[0], side.X));
        value = Add(value, Multiply(side.Z, row[2]));
        value = Add(value, Multiply(side.W, row[3]));
        return value;
    }

    // Scalar SSE intrinsics retain the original destination/source NaN selection;
    // ordinary C# commutative arithmetic permits the JIT to exchange operands.
    static float Multiply(float left, float right) => Sse.MultiplyScalar(Vector128.CreateScalar(left), Vector128.CreateScalar(right)).ToScalar();
    static float Add(float left, float right) => Sse.AddScalar(Vector128.CreateScalar(left), Vector128.CreateScalar(right)).ToScalar();

    // CMP signed integer bits, SETLE/DEC/AND. Includes signed zero and NaN payloads.
    static byte Side(float value, int axisOffset) => (byte)((BitConverter.SingleToInt32Bits(value) > 0 ? 12 : 0) + axisOffset);
    static float Read(ReadOnlySpan<byte> bytes, int offset) => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]));
    static void Store(Span<byte> bytes, int offset, float value) => BinaryPrimitives.WriteInt32LittleEndian(bytes[offset..], BitConverter.SingleToInt32Bits(value));
}
