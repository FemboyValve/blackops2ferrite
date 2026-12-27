using System.Numerics;

namespace T6.Content;

/// <summary>
/// CM_TraceSphereThroughEdge (server 0x00653650). The result distinguishes an
/// edge hit from a possible endpoint hit; callers must run the vertex trace
/// for the latter. This is CM's one-sided triangle path, not a Jolt contact.
/// </summary>
internal static class T6CmSphereEdgeTrace
{
    internal enum Kind { HitsEdge, MissesEdge, MayHitV0, MayHitV1 }
    internal readonly record struct Result(Kind Kind, float Fraction, Vector3 Normal,
        bool StartSolid, bool WritesStartSolid = false);

    internal static Result Clip(Vector3 sphereStart, Vector3 delta, float radius,
        Vector3 v0, Vector3 v0V1, float currentFraction = 1f)
    {
        float z = sphereStart.Z - v0.Z;
        float x = sphereStart.X - v0.X;
        float y = sphereStart.Y - v0.Y;
        float crossX = v0V1.Y * delta.Z - v0V1.Z * delta.Y;
        float crossZ = v0V1.X * delta.Y - delta.X * v0V1.Y;
        float crossY = delta.X * v0V1.Z - v0V1.X * delta.Z;
        float triple = crossY * y + crossX * x + crossZ * z;
        float crossLengthSq = crossY * crossY + crossX * crossX + crossZ * crossZ;
        float expandedRadius = radius + 0.125f; // PT_AC_EPS
        float tripleSq = triple * triple;
        float discriminant = expandedRadius * expandedRadius * crossLengthSq - tripleSq;
        if (!(discriminant > 0f))
            return new(Kind.MissesEdge, currentFraction, default, false);

        float edgeLengthSq = v0V1.X * v0V1.X + v0V1.Y * v0V1.Y + v0V1.Z * v0V1.Z;
        float root = MathF.Sqrt(edgeLengthSq * discriminant) * (1f / crossLengthSq);
        float numerator = ((v0V1.X * z - v0V1.Z * x) * crossY +
            (v0V1.Z * y - v0V1.Y * z) * crossX +
            (v0V1.Y * x - v0V1.X * y) * crossZ);
        float time = (1f / crossLengthSq) * numerator;
        if (!(0f <= time + root))
            return new(Kind.MissesEdge, currentFraction, default, false);
        time -= root;
        if (!(time < currentFraction))
            return new(Kind.MissesEdge, currentFraction, default, false);

        if (0f <= time)
        {
            x = delta.X * time + x;
            y = delta.Y * time + y;
            z = delta.Z * time + z;
            float projection = -(v0V1.X * x + v0V1.Y * y + v0V1.Z * z);
            if (projection > 0f)
            {
                if (edgeLengthSq <= projection)
                    return new(Kind.MayHitV1, currentFraction, default, false);
                projection /= edgeLengthSq;
                float inverseRadius = 1f / expandedRadius;
                return new(Kind.HitsEdge, time,
                    new((projection * v0V1.X + x) * inverseRadius,
                        (projection * v0V1.Y + y) * inverseRadius,
                        (projection * v0V1.Z + z) * inverseRadius), false);
            }
        }
        else
        {
            float projection = -(v0V1.Y * y + v0V1.X * x + v0V1.Z * z);
            if (projection > 0f)
            {
                if (edgeLengthSq <= projection)
                    return new(Kind.MayHitV1, currentFraction, default, false);
                projection /= edgeLengthSq;
                Vector3 closest = new(projection * v0V1.X + x,
                    projection * v0V1.Y + y, projection * v0V1.Z + z);
                if (delta.X * closest.X + delta.Y * closest.Y + delta.Z * closest.Z >= 0f)
                    return new(Kind.MissesEdge, currentFraction, default, false);
                Vector3 normal = Vector3.Normalize(closest);
                // Retail tests the *unexpanded* radius when classifying an
                // initial edge overlap as startsolid.
                bool startSolid = (radius * radius * crossLengthSq - tripleSq) *
                    edgeLengthSq > numerator * numerator;
                return new(Kind.HitsEdge, 0f, normal, startSolid, true);
            }
        }
        return new(Kind.MayHitV0, currentFraction, default, false);
    }
}
