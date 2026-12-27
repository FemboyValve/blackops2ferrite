using System.Numerics;

namespace T6.Content;

/// <summary>CM_TraceSphereThroughVertex (server 0x00653a70).</summary>
internal static class T6CmSphereVertexTrace
{
    internal readonly record struct Hit(float Fraction, Vector3 Normal, bool StartSolid,
        bool Walkable, bool WritesStartSolid = false);

    internal static Hit? Clip(Vector3 sphereStart, Vector3 delta, float radius,
        Vector3 vertex, bool isWalkable, float currentFraction = 1f)
    {
        float dx = delta.X;
        float x = sphereStart.X - vertex.X;
        float y = sphereStart.Y - vertex.Y;
        float z = sphereStart.Z - vertex.Z;
        float toward = delta.Y * y + dx * x + delta.Z * z;
        if (!(toward < 0f))
            return null;
        float expandedRadius = radius + 0.125f; // PT_AC_EPS
        float startDistanceSq = y * y + x * x + z * z;
        float outside = startDistanceSq - expandedRadius * expandedRadius;
        if (outside > 0f)
        {
            float deltaLengthSq = delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z;
            float discriminant = toward * toward - deltaLengthSq * outside;
            if (!(toward * toward * 0.001f <= discriminant)) // delta_min
                return null;
            float fraction = (-MathF.Sqrt(discriminant) - toward) / deltaLengthSq;
            if (!(fraction < currentFraction))
                return null;
            float normalX = dx * fraction + x;
            float normalY = delta.Y * fraction + y;
            float normalZ = delta.Z * fraction + z;
            float inverseRadius = 1f / expandedRadius;
            float scaledY = normalY * inverseRadius;
            float scaledX = normalX * inverseRadius;
            float scaledZ = normalZ * inverseRadius;
            float refine = (3f - (scaledY * scaledY + scaledX * scaledX +
                scaledZ * scaledZ)) * 0.5f;
            return new(fraction, new(scaledX * refine, scaledY * refine,
                scaledZ * refine), false, isWalkable);
        }
        float inverseDistance = 1f / MathF.Sqrt(startDistanceSq);
        bool startSolid = startDistanceSq < radius * radius;
        return new(0f, new(x * inverseDistance, y * inverseDistance,
            z * inverseDistance), startSolid, isWalkable, startSolid);
    }
}
