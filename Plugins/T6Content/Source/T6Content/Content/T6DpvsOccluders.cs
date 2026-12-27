using System.Numerics;

namespace T6.Content;

/// <summary>Original ZM0075e540/0075e730 consumers of five-plane camera volumes.
/// This does not construct camera volumes or authorize dropping unresolved assets.</summary>
internal static class T6DpvsOccluders
{
    internal static bool Test(Vector3 mins, Vector3 maxs, ReadOnlySpan<Vector4> planes)
    {
        if (planes.Length % 5 != 0) throw new ArgumentException("Occluder plane count must be divisible by five", nameof(planes));
        for (int i = 0; i < planes.Length; i += 5)
            if (Maximum(mins, maxs, planes.Slice(i, 5), far: true) < 0) return true;
        return false;
    }

    // False means the entire tree is occluded; original returns null and sets count zero.
    // Otherwise entries wholly outside the bounds move to the inactive tail by swapping.
    internal static bool Filter(Vector3 mins, Vector3 maxs, Span<Vector4> planes, ref int count)
    {
        if (count < 0 || count > planes.Length / 5) throw new ArgumentOutOfRangeException(nameof(count));
        int i = 0;
        while (i < count)
        {
            Span<Vector4> current = planes.Slice(i * 5, 5);
            if (Maximum(mins, maxs, current, far: true) < 0)
            {
                count = 0;
                return false;
            }
            if (Maximum(mins, maxs, current, far: false) < 0) { ++i; continue; }
            --count;
            Span<Vector4> tail = planes.Slice(count * 5, 5);
            for (int j = 0; j < 5; ++j) (current[j], tail[j]) = (tail[j], current[j]);
        }
        return true;
    }

    static float Maximum(Vector3 mins, Vector3 maxs, ReadOnlySpan<Vector4> planes, bool far)
    {
        float result = Distance(mins, maxs, planes[4], far);
        for (int i = 3; i >= 0; --i)
        {
            float value = Distance(mins, maxs, planes[i], far);
            // MAXPS selects its second operand for equality and either unordered operand.
            result = value > result ? value : result;
        }
        return result;
    }

    static float Distance(Vector3 mins, Vector3 maxs, Vector4 plane, bool far)
    {
        // CMP(LT) zero,coefficient is false for unordered. KeepXYZ forces W to +0.
        float x = (plane.X > 0) == far ? maxs.X : mins.X;
        float y = (plane.Y > 0) == far ? maxs.Y : mins.Y;
        float z = (plane.Z > 0) == far ? maxs.Z : mins.Z;
        float px = x * plane.X, py = y * plane.Y, pz = z * plane.Z;
        float pw = 0.0f * plane.W;
        float xy = py + pw, zw = px + pz;
        float dot = xy + zw;
        return dot - plane.W;
    }
}
