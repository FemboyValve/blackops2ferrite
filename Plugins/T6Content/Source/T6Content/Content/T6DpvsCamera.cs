using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace T6.Content;

/// <summary>Original ZM0050ea60 viewer matrix,00528970 infinite perspective and
/// 004bcc60 matrix product. Inputs belong to the camera owner: resolved near clip,
/// authored axes and FOV. Scene DOF/zoom, inverse matrix and portal walk are separate.</summary>
internal static class T6DpvsCamera
{
    internal static void View(Vector3 origin, ReadOnlySpan<Vector3> axis, Span<float> output)
    {
        if (axis.Length != 3 || output.Length < 16) throw new ArgumentException("Original viewer matrix needs three axes and sixteen output values");
        RequireSse();
        output[0] = Negate(axis[1].X); output[4] = Negate(axis[1].Y); output[8] = Negate(axis[1].Z);
        output[12] = Negate(Add(Add(Multiply(origin.Y, output[4]), Multiply(origin.X, output[0])), Multiply(origin.Z, output[8])));
        // These four original FLD/FSTP copies quiet signaling NaNs; MOVSS copies do not.
        output[1] = X87Copy(axis[2].X); output[5] = X87Copy(axis[2].Y); output[9] = axis[2].Z;
        output[13] = Negate(Add(Add(Multiply(output[5], origin.Y), Multiply(output[1], origin.X)), Multiply(origin.Z, output[9])));
        output[2] = X87Copy(axis[0].X); output[6] = X87Copy(axis[0].Y); output[10] = axis[0].Z;
        output[14] = Negate(Add(Add(Multiply(origin.Y, output[6]), Multiply(origin.X, output[2])), Multiply(origin.Z, output[10])));
        output[3] = output[7] = output[11] = 0; output[15] = 1;
    }

    internal static void Projection(float tanHalfFovX, float tanHalfFovY, float resolvedNearClip, Span<float> output)
    {
        if (output.Length < 16) throw new ArgumentException("Original projection needs sixteen output values");
        RequireSse();
        output[..16].Clear();
        output[0] = Divide(1, tanHalfFovX); output[5] = Divide(1, tanHalfFovY);
        output[11] = 1; output[14] = resolvedNearClip;
    }

    internal static void Multiply44(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> output)
    {
        if (left.Length != 16 || right.Length != 16 || output.Length < 16) throw new ArgumentException("Original matrix product needs sixteen values per matrix");
        RequireSse();
        // The original loads every source row before its first output store, allowing aliasing.
        Span<float> result = stackalloc float[16];
        for (int row = 0; row < 4; ++row)
            for (int column = 0; column < 4; ++column)
                result[row * 4 + column] = Add(
                    Add(Multiply(left[row * 4 + 3], right[12 + column]), Multiply(left[row * 4 + 1], right[4 + column])),
                    Add(Multiply(left[row * 4 + 2], right[8 + column]), Multiply(left[row * 4], right[column])));
        result.CopyTo(output);
    }

    internal static float[] ViewProjection(Vector3 origin, ReadOnlySpan<Vector3> axis,
        float tanHalfFovX, float tanHalfFovY, float resolvedNearClip)
    {
        Span<float> view = stackalloc float[16], projection = stackalloc float[16];
        View(origin, axis, view); Projection(tanHalfFovX, tanHalfFovY, resolvedNearClip, projection);
        float[] product = new float[16]; Multiply44(view, projection, product); return product;
    }

    static void RequireSse() { if (!Sse.IsSupported) throw new PlatformNotSupportedException("Original camera arithmetic requires SSE"); }
    static float Negate(float value) => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value) ^ int.MinValue);
    static float X87Copy(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if ((bits & 0x7f800000) == 0x7f800000 && (bits & 0x007fffff) != 0) bits |= 0x00400000;
        return BitConverter.UInt32BitsToSingle(bits);
    }
    static float Multiply(float a, float b) => Sse.MultiplyScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
    static float Add(float a, float b) => Sse.AddScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
    static float Divide(float a, float b) => Sse.DivideScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
}
