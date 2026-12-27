using System.Numerics;

namespace T6.Content;

/// <summary>
/// Source-order capsule versus cbrush_t clipping from CM_TraceThroughBrush
/// (server 0x006570a0). Its offsetZ is the half-height minus the radius;
/// prone's body/waist hulls use zero offsetZ. This does not perform BSP
/// traversal, terrain tracing or entity tracing.
/// </summary>
internal static class T6CmSphereBrushTrace
{
    internal readonly record struct Result(float Fraction, Vector3 Normal,
        uint SurfaceFlags, uint ContentsFlags, bool StartSolid, bool AllSolid);

    const float Epsilon = 0.125f; // PT_AC_EPS, retail server VA 0x00ab6c2c.

    internal static Result Clip(Vector3 start, Vector3 end, float radius,
        T6CmBrush brush, Result previous, float offsetZ = 0f)
    {
        Vector3 direction = end - start;
        Vector3 invNegativeDirection = new(
            direction.X == 0f ? 0f : 1f / -direction.X,
            direction.Y == 0f ? 0f : 1f / -direction.Y,
            direction.Z == 0f ? 0f : 1f / -direction.Z);
        float enter = 0f;
        float leave = previous.Fraction;
        bool allSolid = true;
        T6CmBrushPlane? lead = null;

        for (int side = 0; side < 2; ++side)
        {
            float sign = side == 0 ? -1f : 1f;
            for (int axis = 0; axis < 3; ++axis)
            {
                float bound = Axis(side == 0 ? brush.Mins : brush.Maxs, axis);
                float radiusOffset = axis == 2 ? radius + offsetZ : radius;
                float d0 = (Axis(start, axis) - bound) * sign - radiusOffset;
                float d1 = (Axis(end, axis) - bound) * sign - radiusOffset;
                if (d0 <= 0f)
                {
                    if (d1 > 0f)
                    {
                        float fraction = Axis(invNegativeDirection, axis) * d0 * sign;
                        if (fraction <= enter)
                            return previous;
                        allSolid = false;
                        if (fraction < leave)
                            leave = fraction;
                    }
                }
                else
                {
                    float epsilon = Epsilon;
                    if (0f <= Epsilon - d0)
                        epsilon = d0;
                    if (epsilon <= d1)
                        return previous;
                    float fraction = (d0 - Epsilon) * Axis(invNegativeDirection, axis) * sign;
                    if (leave <= fraction)
                        return previous;
                    if (d1 > 0f)
                        allSolid = false;
                    if (enter < fraction)
                        enter = fraction;
                    else if (lead is not null)
                        continue;
                    lead = brush.AxialPlanes[side * 3 + axis];
                }
            }
        }

        foreach (T6CmBrushPlane side in brush.SidePlanes)
        {
            float distance = side.Distance + radius + MathF.Abs(offsetZ * side.Normal.Z);
            float d0 = ((side.Normal.Y * start.Y + side.Normal.X * start.X) +
                side.Normal.Z * start.Z) - distance;
            float d1 = ((side.Normal.Y * end.Y + side.Normal.X * end.X) +
                side.Normal.Z * end.Z) - distance;
            if (d0 <= 0f)
            {
                if (d1 > 0f)
                {
                    if ((d0 - d1) * leave < d0)
                    {
                        leave = d0 / (d0 - d1);
                        if (leave <= enter)
                            return previous;
                    }
                    allSolid = false;
                }
            }
            else
            {
                float epsilon = Epsilon;
                if (0f <= Epsilon - d0)
                    epsilon = d0;
                if (epsilon <= d1)
                    return previous;
                if (d1 > 0f)
                    allSolid = false;
                float denominator = d0 - d1;
                float numerator = d0 - Epsilon;
                if (numerator <= denominator * enter)
                {
                    if (lead is null)
                        lead = side;
                }
                else
                {
                    enter = numerator / denominator;
                    if (leave <= enter)
                        return previous;
                    lead = side;
                }
            }
        }

        if (lead is T6CmBrushPlane plane)
            return new(enter, plane.Normal, plane.SurfaceFlags,
                brush.Contents, previous.StartSolid, previous.AllSolid);
        return new(allSolid ? 0f : previous.Fraction, previous.Normal,
            brush.AxialPlanes[5].SurfaceFlags, brush.AxialPlanes[5].ContentsFlags,
            true, previous.AllSolid || allSolid);
    }

    static float Axis(Vector3 value, int axis) => axis switch
    {
        0 => value.X,
        1 => value.Y,
        _ => value.Z
    };
}
