using System.Numerics;

namespace T6.Content;

/// <summary>
/// CM_TracePointThroughTriangle (server 0x00653400), the terrain path for
/// BG_CheckProne's zero-size sight probes. Winding and intersection branch
/// order follow the recovered source; exact floating-point normalization still
/// needs a retail oracle. CM's post-trace walkability fallback is separate.
/// </summary>
internal static class T6CmPointTriangleTrace
{
    internal readonly record struct Hit(float Fraction, Vector3 Normal,
        int PartitionIndex, int TriangleIndex);

    internal static Hit? Clip(Vector3 start, Vector3 end,
        T6CollisionTriangle triangle, float currentFraction = 1f)
    {
        Vector3 a = triangle.A, b = triangle.B, c = triangle.C;
        float e1x = a.X - b.X, e1y = a.Y - b.Y, e1z = a.Z - b.Z;
        float e2x = a.X - c.X, e2y = a.Y - c.Y, e2z = a.Z - c.Z;
        Vector3 normal = new(
            e2y * e1z - e2z * e1y,
            e2z * e1x - e2x * e1z,
            e2x * e1y - e2y * e1x);
        Vector3 delta = end - start;
        float toward = delta.X * normal.X + normal.Y * delta.Y + normal.Z * delta.Z;
        if (!(toward < 0f))
            return null;
        float dx = a.X - start.X, dy = a.Y - start.Y, dz = a.Z - start.Z;
        float planeDistance = dy * normal.Y + dx * normal.X + dz * normal.Z;
        if (!(planeDistance <= 0f && currentFraction * toward < planeDistance))
            return null;

        float crossX = delta.Y * dz - delta.Z * dy;
        float crossY = delta.Z * dx - delta.X * dz;
        float crossZ = delta.X * dy - delta.Y * dx;
        float edge0 = crossY * e1y + crossX * e1x + crossZ * e1z;
        if (edge0 > 0f)
            return null;
        if (toward > edge0)
            return null;
        float edge1 = crossY * e2y + crossX * e2x + crossZ * e2z;
        if (edge1 < 0f || toward > edge0 - edge1)
            return null;
        return new(planeDistance / toward, Vector3.Normalize(normal),
            triangle.PartitionIndex, triangle.TriangleIndex);
    }
}
