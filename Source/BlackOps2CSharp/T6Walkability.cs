using System.Numerics;

namespace T6.Game;

/// <summary>
/// The geometry half of T6's GJK is_walkable for player ground traces. A GJK
/// trace must also establish m_is_foot. The separate CM/SV capsule trace used
/// by BG_CheckProne has different edge/vertex walkability rules.
/// </summary>
internal static class T6Walkability
{
    internal readonly record struct Plane(Vector3 Normal, float Distance);
    internal readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C);

    const float WalkableNormalZ = 0.7f; // DCONSTr_portalBevels, initialized server data.
    static readonly float NearPlaneRatio = BitConverter.Int32BitsToSingle(0x3f7fbe77);

    // phys_gjk_collision_detection::is_walkable(cbrush_t*, ...) (server 0x743760).
    // The brush's six axial planes are checked first, then its explicit sides.
    internal static bool Brush(Vector3 mins, Vector3 maxs, ReadOnlySpan<Plane> sides,
        Vector3 hitPoint, Vector3 up)
    {
        float bestDistance = -100000f;
        float bestUp = 0f;
        for (int axis = 0; axis != 3; ++axis)
        {
            float hit = Component(hitPoint, axis);
            float axisUp = Component(up, axis);
            float min = Component(mins, axis);
            float max = Component(maxs, axis);
            float negativeMin = -min;
            float negativeHit = -hit;
            if ((negativeMin * NearPlaneRatio <= negativeHit ||
                 negativeMin <= negativeHit * NearPlaneRatio) && -axisUp >= WalkableNormalZ)
                return true;
            if (bestDistance < negativeHit - negativeMin)
            {
                bestDistance = negativeHit - negativeMin;
                bestUp = -axisUp;
            }
            if ((max * NearPlaneRatio <= hit || max <= hit * NearPlaneRatio) &&
                axisUp >= WalkableNormalZ)
                return true;
            if (bestDistance < hit - max)
            {
                bestDistance = hit - max;
                bestUp = axisUp;
            }
        }
        foreach (Plane side in sides)
        {
            float sideUp = up.Y * side.Normal.Y + up.X * side.Normal.X + up.Z * side.Normal.Z;
            float pointDistance = hitPoint.Y * side.Normal.Y + hitPoint.X * side.Normal.X +
                hitPoint.Z * side.Normal.Z;
            float planeDistance = side.Distance;
            if ((planeDistance * NearPlaneRatio <= pointDistance ||
                 planeDistance <= pointDistance * NearPlaneRatio) && sideUp >= WalkableNormalZ)
                return true;
            if (bestDistance < pointDistance - planeDistance)
            {
                bestDistance = pointDistance - planeDistance;
                bestUp = sideUp;
            }
        }
        return bestUp >= WalkableNormalZ;
    }

    // phys_gjk_collision_detection::is_walkable(CollisionPartition*, ...) (server 0x743930).
    // A partition is evaluated as a group; looking only at the struck triangle loses the
    // retail fallback to the nearest upward-facing plane in that partition.
    internal static bool Partition(ReadOnlySpan<Triangle> triangles, Vector3 hitPoint, Vector3 up)
    {
        float bestDistance = -100000f;
        float bestUp = 0f;
        foreach (Triangle triangle in triangles)
        {
            float acX = triangle.A.X - triangle.C.X;
            float acY = triangle.A.Y - triangle.C.Y;
            float acZ = triangle.A.Z - triangle.C.Z;
            float abX = triangle.A.X - triangle.B.X;
            float abY = triangle.A.Y - triangle.B.Y;
            float abZ = triangle.A.Z - triangle.B.Z;
            float nx = acY * abZ - acZ * abY;
            float ny = acZ * abX - acX * abZ;
            float nz = acX * abY - acY * abX;
            float length = MathF.Sqrt(ny * ny + nx * nx + nz * nz);
            if (length <= 0.0001f)
                continue;
            float inverseLength = 1f / length;
            float distance = (ny * triangle.A.Y + nx * triangle.A.X +
                triangle.A.Z * nz) * inverseLength;
            float pointDistance = (hitPoint.Y * ny + hitPoint.X * nx +
                hitPoint.Z * nz) * inverseLength;
            float planeUp = (up.Y * ny + nx * up.X + up.Z * nz) * inverseLength;
            if ((distance * NearPlaneRatio <= pointDistance ||
                 distance <= pointDistance * NearPlaneRatio) && planeUp >= WalkableNormalZ)
                return true;
            if (bestDistance < pointDistance - distance)
            {
                bestDistance = pointDistance - distance;
                bestUp = planeUp;
            }
        }
        return bestUp >= WalkableNormalZ;
    }

    internal static bool TraceFoot(bool isFoot, Vector3 hitNormal, Func<bool> geometryWalkable) =>
        isFoot && (hitNormal.Z >= WalkableNormalZ || geometryWalkable());

    static float Component(Vector3 vector, int axis) => axis switch
    {
        0 => vector.X,
        1 => vector.Y,
        _ => vector.Z,
    };
}
