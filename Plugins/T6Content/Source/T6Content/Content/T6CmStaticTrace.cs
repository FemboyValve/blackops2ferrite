using System.Numerics;

namespace T6.Content;

/// <summary>
/// Static CM candidate composition for a moving box/capsule. It uses original
/// cbrush_t planes and partition triangles, not Ferrite's cooked Jolt hulls.
/// Candidate discovery here is exhaustive; retail BSP/AABB traversal order,
/// entity traces and stationary position tests still require separate ports.
/// </summary>
internal static class T6CmStaticTrace
{
    internal readonly record struct Result(float Fraction, Vector3 Normal,
        uint SurfaceFlags, uint ContentsFlags, bool StartSolid, bool AllSolid,
        bool Walkable, int PartitionIndex, int TriangleIndex);

    internal static Result Clip(T6World world, Vector3 start, Vector3 end,
        Vector3 mins, Vector3 maxs, uint contentsMask)
    {
        ArgumentNullException.ThrowIfNull(world);
        Vector3 centerOffset = (mins + maxs) * 0.5f;
        Vector3 size = maxs - centerOffset;
        float radius = MathF.Min(size.X, size.Z);
        float offsetZ = size.Z - radius;
        Vector3 centerStart = start + centerOffset;
        Vector3 centerEnd = end + centerOffset;
        bool point = size.X + size.Y + size.Z == 0f;
        Result result = new(1f, Vector3.Zero, 0, 0, false, false, false, -1, -1);

        foreach (T6CmBrush brush in world.CmBrushes)
        {
            if ((brush.Contents & contentsMask) == 0)
                continue;
            var prior = new T6CmSphereBrushTrace.Result(result.Fraction,
                result.Normal, result.SurfaceFlags, result.ContentsFlags,
                result.StartSolid, result.AllSolid);
            var hit = T6CmSphereBrushTrace.Clip(centerStart, centerEnd,
                radius, brush, prior, offsetZ);
            if (hit != prior)
                result = new(hit.Fraction, hit.Normal, hit.SurfaceFlags,
                    hit.ContentsFlags, hit.StartSolid, hit.AllSolid, false, -1, -1);
            if (result.Fraction == 0f)
                break;
        }

        if (result.Fraction != 0f)
        {
            foreach (T6CollisionTriangle triangle in world.Collision)
            {
                // Flat brush fallback faces are already represented by CmBrushes.
                if (triangle.TriangleIndex < 0 || (triangle.Contents & contentsMask) == 0)
                    continue;
                if (point)
                {
                    var hit = T6CmPointTriangleTrace.Clip(centerStart, centerEnd,
                        triangle, result.Fraction);
                    if (hit is { } pointHit)
                        result = new(pointHit.Fraction, pointHit.Normal,
                            triangle.SurfaceFlags, triangle.Contents, result.StartSolid, false,
                            false, pointHit.PartitionIndex, pointHit.TriangleIndex);
                }
                else
                {
                    var hit = T6CmSphereTriangleTrace.Clip(centerStart, centerEnd,
                        radius, offsetZ, triangle, result.Fraction);
                    if (hit is { } sphereHit)
                        result = new(sphereHit.Fraction, sphereHit.Normal,
                            triangle.SurfaceFlags, triangle.Contents,
                            sphereHit.WritesStartSolid ? sphereHit.StartSolid : result.StartSolid,
                            false, sphereHit.Walkable,
                            sphereHit.PartitionIndex, sphereHit.TriangleIndex);
                }
                if (result.Fraction == 0f)
                    break;
            }
        }
        // CM_Trace's final fallback after candidate traversal.
        if (!result.Walkable && !result.StartSolid && result.Normal.Z >= 0.7f)
            result = result with { Walkable = true };
        return result;
    }
}
