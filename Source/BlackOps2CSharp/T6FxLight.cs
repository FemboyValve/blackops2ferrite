using System.Numerics;

namespace T6.Game;

// R_AddOmniLightToScene actual00726240 and R_AddSpotLightToScene actual0088ae40. Authored byte
// colors are converted to linear radiance BEFORE crossing the neutral renderer's light API.
internal static class T6FxLight
{
    internal readonly record struct Publication(Vector3 Origin, float Radius, Vector3 LinearColor);
    internal readonly record struct SpotPublication(Vector3 Origin, Vector3 Direction, float Radius,
        float InnerConeDegrees, float OuterConeDegrees, Vector3 LinearColor);
    // FX_CullElementForDraw_Light0054c550. Source planes use dot(n,p)-d;
    // flag0x800 omits the sixth/far plane, while retaining the first five.
    internal static bool Culled(Vector3 origin, float size, uint flags, ReadOnlySpan<Vector4> planes)
    {
        int count = (flags & 0x800) != 0 ? 5 : planes.Length;
        if (planes.Length < count) throw new ArgumentException("The source light camera requires its first five planes", nameof(planes));
        float negativeSize = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(size) ^ 0x80000000);
        for (int i = 0; i < count; ++i)
        {
            var plane = planes[i];
            if ((plane.X * origin.X + plane.Y * origin.Y + plane.Z * origin.Z) - plane.W <= negativeSize)
                return true;
        }
        return false;
    }
    static float Linear(float value)
    {
        if (value <= BitConverter.UInt32BitsToSingle(0x3d25aee6))
            return value * BitConverter.UInt32BitsToSingle(0x3d9e8391);
        float input = (value + BitConverter.UInt32BitsToSingle(0x3d6147ae)) * BitConverter.UInt32BitsToSingle(0x3f72a76f);
        return (float)Math.Pow(input, BitConverter.Int64BitsToDouble(0x4003333340000000));
    }
    internal static Publication? Evaluate(Vector3 origin, float radius, Vector4 color)
    {
        // COMISS/JAE accepts unordered radius in the original client. The
        // publication adapter validates nonfinite values at the engine boundary.
        if (radius <= 0) return null;
        // Original COMISS/JB takes the clamp for unordered subtraction too.
        if (!(10000 - radius >= 0)) radius = 10000;
        float intensity = color.W * 32;
        return new(origin, radius, new(Linear(color.X) * intensity, Linear(color.Y) * intensity, Linear(color.Z) * intensity));
    }
    // R_AddSpotLightToScene (0088ae40): halfFov = atanf((endRadius - startRadius) / radius),
    // apex shifts backward by startRadius / tanf(halfFov) along -forward, total radius = offset + radius.
    internal static SpotPublication? EvaluateSpot(Vector3 origin, Vector3 forward, float radius,
        T6FxGraph.SpotLight spot, Vector4 color)
    {
        if (radius <= 0) return null;
        if (!(10000 - radius >= 0)) radius = 10000;
        float len = forward.Length();
        Vector3 dir = len > 1e-6f ? forward / len : -Vector3.UnitZ;
        float halfFov = MathF.Atan((spot.EndRadius - spot.StartRadius) / radius);
        float tanHalfFov = MathF.Tan(halfFov);
        float offset = halfFov > 1e-6f && float.IsFinite(tanHalfFov) && tanHalfFov > 1e-6f ? spot.StartRadius / tanHalfFov : 0f;
        Vector3 apex = origin - dir * offset;
        float totalRadius = offset + radius;
        if (totalRadius <= 0) return null;
        if (!(10000 - totalRadius >= 0)) totalRadius = 10000;
        float outerDegrees = Math.Clamp(halfFov * (180f / MathF.PI), 0.1f, 89f);
        float innerDegrees = Math.Clamp(outerDegrees * Math.Clamp(spot.FovInnerFraction, 0f, 1f), 0f, outerDegrees);
        float intensity = color.W * 32;
        return new(apex, dir, totalRadius, innerDegrees, outerDegrees,
            new(Linear(color.X) * intensity, Linear(color.Y) * intensity, Linear(color.Z) * intensity));
    }
}
