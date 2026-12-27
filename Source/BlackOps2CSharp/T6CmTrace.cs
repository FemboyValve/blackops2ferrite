using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// BO2 CM's static capsule/point trace math over Ferrite's immutable provider geometry.
/// Ferrite owns only the generic geometry transport; all contents, edge and merge semantics here are T6.
/// </summary>
internal static class T6CmTrace
{
    internal readonly record struct Result(float Fraction, Vector3 Normal,
        uint SurfaceFlags, uint Contents, bool StartSolid, bool AllSolid,
        bool Walkable, uint SourceGroup, uint SourcePrimitive);

    /// <summary>
    /// The static half of pmoveHandlers[].trace (G_TraceCapsule without entities): a stationary trace is the CM position
    /// test (BG_CheckProne's clearance, the stance probes), a moving one the clip. Client, server and headless worlds share it.
    /// </summary>
    internal static T6Trace StaticHandlerTrace(CollisionQueryGeometry geometry, Vector3 start, Vector3 mins, Vector3 maxs,
        Vector3 end, uint contentMask) =>
        ToPmoveTrace(start == end
            ? PositionTest(geometry, start, mins, maxs, contentMask)
            : Clip(geometry, start, end, mins, maxs, contentMask));

    /// <summary>ENTITYNUM_WORLD: the entity number a pmove trace reports for a hit on the static world.</summary>
    internal const int WorldEntityNum = 0x3fe;
    /// <summary>ENTITYNUM_NONE: the entity number of a trace that hit nothing.</summary>
    internal const int NoEntityNum = 0x3ff;

    /// <summary>
    /// The pmove-facing trace (<see cref="T6Trace"/>) of a static-world clip: a hit (or a start in solid) is reported against
    /// ENTITYNUM_WORLD, a miss against ENTITYNUM_NONE. The one conversion every pmove world uses (client and server).
    /// </summary>
    internal static T6Trace ToPmoveTrace(in Result r)
    {
        bool hit = r.Fraction < 1f || r.StartSolid;
        return new(r.Fraction, r.Normal, r.SurfaceFlags, hit ? T6TraceHitType.Entity : T6TraceHitType.None,
            hit ? WorldEntityNum : NoEntityNum, r.AllSolid, r.StartSolid, r.Walkable, r.Contents);
    }

    readonly record struct BrushResult(float Fraction, Vector3 Normal,
        uint SurfaceFlags, uint Contents, bool StartSolid, bool AllSolid);
    readonly record struct TriangleHit(float Fraction, Vector3 Normal,
        bool StartSolid, bool Walkable, bool WritesStartSolid);

    enum EdgeHitKind { HitsEdge, MissesEdge, MayHitV0, MayHitV1 }
    readonly record struct EdgeHit(EdgeHitKind Kind, float Fraction,
        Vector3 Normal, bool StartSolid, bool WritesStartSolid = false);

    const float TraceEpsilon = 0.125f; // PT_AC_EPS, retail server 0x00ab6c2c.

    internal static Result Clip(CollisionQueryGeometry geometry, Vector3 start, Vector3 end,
        Vector3 mins, Vector3 maxs, uint contentsMask)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        Vector3 centerOffset = (mins + maxs) * 0.5f;
        Vector3 size = maxs - centerOffset;
        float radius = MathF.Min(size.X, size.Z);
        float offsetZ = size.Z - radius;
        Vector3 centerStart = start + centerOffset;
        Vector3 centerEnd = end + centerOffset;
        bool point = size.X + size.Y + size.Z == 0f;
        Result result = new(1f, Vector3.Zero, 0, 0, false, false, false,
            uint.MaxValue, uint.MaxValue);

        // The broad phase (T6CmTraceIndex): the primitives whose bounds meet the trace's box, in the same order.
        if (T6CmTraceIndex.For(geometry) is { } index && index.Query(
            Vector3.Min(centerStart, centerEnd) - Extent(radius, offsetZ),
            Vector3.Max(centerStart, centerEnd) + Extent(radius, offsetZ), out var brushOrder, out var triangleOrder))
        {
            foreach (int i in brushOrder)
                if (!ClipStep(index.Brushes[i], centerStart, centerEnd, radius, offsetZ, contentsMask, ref result))
                    break;
            if (result.Fraction != 0f)
                foreach (int i in triangleOrder)
                    if (!ClipStep(in index.Triangles[i], centerStart, centerEnd, radius, offsetZ, point, contentsMask, ref result))
                        break;
        }
        else
        {
            foreach (CollisionQueryBrush brush in geometry.Brushes)
                if (!ClipStep(brush, centerStart, centerEnd, radius, offsetZ, contentsMask, ref result))
                    break;
            if (result.Fraction != 0f)
                foreach (CollisionQueryTriangle triangle in geometry.Triangles)
                    if (!ClipStep(in triangle, centerStart, centerEnd, radius, offsetZ, point, contentsMask, ref result))
                        break;
        }
        // CM_Trace's post-candidate walkability fallback.
        if (!result.Walkable && !result.StartSolid && result.Normal.Z >= 0.7f)
            result = result with { Walkable = true };
        return result;
    }

    // The half extents of a trace's capsule box (radius in x / y, radius + offsetZ in z) plus the broad phase's slack.
    static Vector3 Extent(float radius, float offsetZ) =>
        new(radius + T6CmTraceIndex.Reach, radius + T6CmTraceIndex.Reach, radius + offsetZ + T6CmTraceIndex.Reach);

    // One brush of Clip's walk. False ends the walk (the trace is at fraction 0).
    static bool ClipStep(CollisionQueryBrush brush, Vector3 centerStart, Vector3 centerEnd, float radius, float offsetZ,
        uint contentsMask, ref Result result)
    {
        if ((brush.Contents & contentsMask) == 0)
            return true;
        var prior = new BrushResult(result.Fraction, result.Normal,
            result.SurfaceFlags, result.Contents, result.StartSolid, result.AllSolid);
        BrushResult hit = ClipBrush(centerStart, centerEnd, radius, brush, prior, offsetZ);
        if (hit != prior)
            result = new(hit.Fraction, hit.Normal, hit.SurfaceFlags, hit.Contents,
                hit.StartSolid, hit.AllSolid, false, uint.MaxValue, brush.SourcePrimitive);
        return result.Fraction != 0f;
    }

    // One triangle of Clip's walk. False ends the walk.
    static bool ClipStep(in CollisionQueryTriangle triangle, Vector3 centerStart, Vector3 centerEnd, float radius,
        float offsetZ, bool point, uint contentsMask, ref Result result)
    {
        // Provider fallback hull faces have no source IDs and are already represented by exact brushes.
        if (triangle.SourceGroup == uint.MaxValue || triangle.SourcePrimitive == uint.MaxValue ||
            (triangle.Contents & contentsMask) == 0)
            return true;
        if (point)
        {
            var hit = ClipPointTriangle(centerStart, centerEnd, triangle, result.Fraction);
            if (hit is { } pointHit)
                result = new(pointHit.Fraction, pointHit.Normal, triangle.SurfaceFlags,
                    triangle.Contents, result.StartSolid, false, false,
                    triangle.SourceGroup, triangle.SourcePrimitive);
        }
        else
        {
            TriangleHit? hit = ClipSphereTriangle(centerStart, centerEnd, radius,
                offsetZ, triangle, result.Fraction);
            if (hit is { } sphereHit)
                result = new(sphereHit.Fraction, sphereHit.Normal, triangle.SurfaceFlags,
                    triangle.Contents,
                    sphereHit.WritesStartSolid ? sphereHit.StartSolid : result.StartSolid,
                    false, sphereHit.Walkable, triangle.SourceGroup, triangle.SourcePrimitive);
        }
        return result.Fraction != 0f;
    }

    /// <summary>
    /// CM_TransformedBoxTrace's stationary path: CM_TestBoxInBrush plus
    /// CM_PositionTestCapsuleInTriangle.  Unlike a zero-length Jolt sweep this retains
    /// T6's strict touching-is-not-solid comparisons, which PM_CheckDuck relies on.
    /// </summary>
    internal static Result PositionTest(CollisionQueryGeometry geometry, Vector3 origin,
        Vector3 mins, Vector3 maxs, uint contentsMask)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        Vector3 centerOffset = (mins + maxs) * 0.5f;
        Vector3 size = maxs - centerOffset;
        float radius = MathF.Min(size.X, size.Z);
        float offsetZ = size.Z - radius;
        Vector3 center = origin + centerOffset;
        Vector3 boundsMin = center - size;
        Vector3 boundsMax = center + size;

        // The broad phase: a primitive whose bounds do not meet the capsule's box cannot contain it.
        if (T6CmTraceIndex.For(geometry) is { } index && index.Query(boundsMin - new Vector3(T6CmTraceIndex.Reach),
            boundsMax + new Vector3(T6CmTraceIndex.Reach), out var brushOrder, out var triangleOrder))
        {
            foreach (int i in brushOrder)
                if (PositionStep(index.Brushes[i], center, boundsMin, boundsMax, radius, offsetZ, contentsMask) is { } solid)
                    return solid;
            foreach (int i in triangleOrder)
                if (PositionStep(in index.Triangles[i], center, radius, offsetZ, contentsMask) is { } solid)
                    return solid;
        }
        else
        {
            foreach (CollisionQueryBrush brush in geometry.Brushes)
                if (PositionStep(brush, center, boundsMin, boundsMax, radius, offsetZ, contentsMask) is { } solid)
                    return solid;
            foreach (CollisionQueryTriangle triangle in geometry.Triangles)
                if (PositionStep(in triangle, center, radius, offsetZ, contentsMask) is { } solid)
                    return solid;
        }

        return new(1f, Vector3.Zero, 0, 0, false, false, false,
            uint.MaxValue, uint.MaxValue);
    }

    static Result? PositionStep(CollisionQueryBrush brush, Vector3 center, Vector3 boundsMin, Vector3 boundsMax,
        float radius, float offsetZ, uint contentsMask)
    {
        if ((brush.Contents & contentsMask) == 0 ||
            !TestBoxInBrush(center, boundsMin, boundsMax, radius, offsetZ, brush))
            return null;
        uint surfaceFlags = brush.Planes.Count >= 6 ? brush.Planes[5].SurfaceFlags : 0;
        return new(0f, Vector3.Zero, surfaceFlags, brush.Contents, true, true,
            false, uint.MaxValue, brush.SourcePrimitive);
    }

    static Result? PositionStep(in CollisionQueryTriangle triangle, Vector3 center, float radius, float offsetZ,
        uint contentsMask)
    {
        // Hull faces without retail provenance duplicate an exact brush.
        if (triangle.SourceGroup == uint.MaxValue ||
            triangle.SourcePrimitive == uint.MaxValue ||
            (triangle.Contents & contentsMask) == 0 ||
            !PositionTestCapsuleInTriangle(center, radius, offsetZ, triangle))
            return null;
        return new(0f, Vector3.Zero, triangle.SurfaceFlags, triangle.Contents,
            true, true, false, triangle.SourceGroup, triangle.SourcePrimitive);
    }

    // One authored primitive, retaining the caller's source hierarchy visitation order.
    internal static Result OrderedBrush(Vector3 start, Vector3 end, Vector3 size, float radius,
        float offsetZ, CollisionQueryBrush brush, Result prior, bool stationary)
    {
        if (stationary)
            return TestBoxInBrush(start, new(start.X-radius, start.Y-radius, (start.Z-offsetZ)-radius),
                    new(start.X+radius, start.Y+radius, (start.Z+offsetZ)+radius), radius, offsetZ, brush)
                ? new(0, prior.Normal, 0, brush.Contents, true, true,
                    prior.Walkable, uint.MaxValue, brush.SourcePrimitive) : prior;
        var previous = new BrushResult(prior.Fraction, prior.Normal, prior.SurfaceFlags,
            prior.Contents, prior.StartSolid, prior.AllSolid);
        var hit = ClipBrush(start, end, radius, brush, previous, offsetZ);
        return hit == previous ? prior : new(hit.Fraction, hit.Normal, hit.SurfaceFlags, hit.Contents,
            hit.StartSolid, hit.AllSolid, prior.Walkable, uint.MaxValue, brush.SourcePrimitive);
    }
    internal static Result OrderedTriangle(Vector3 start, Vector3 end, float radius, float offsetZ,
        CollisionQueryTriangle triangle, Result prior, bool point, bool stationary)
    {
        if (stationary)
            return PositionTestCapsuleInTriangle(start, radius, offsetZ, triangle)
                ? new(0, prior.Normal, triangle.SurfaceFlags, triangle.Contents, true, true,
                    prior.Walkable, triangle.SourceGroup, triangle.SourcePrimitive) : prior;
        if (point)
        {
            var hit = ClipPointTriangle(start, end, triangle, prior.Fraction);
            return hit is { } h ? new(h.Fraction, h.Normal, triangle.SurfaceFlags, triangle.Contents,
                prior.StartSolid, false, false, triangle.SourceGroup, triangle.SourcePrimitive) : prior;
        }
        var sphere = ClipSphereTriangle(start, end, radius, offsetZ, triangle, prior.Fraction);
        return sphere is { } sh ? new(sh.Fraction, sh.Normal, triangle.SurfaceFlags, triangle.Contents,
            sh.WritesStartSolid ? sh.StartSolid : prior.StartSolid, false, sh.Walkable,
            triangle.SourceGroup, triangle.SourcePrimitive) : prior;
    }

    // CM_TestBoxInBrush (server 0x00656950).  Axial sides are represented by
    // brush bounds; brush->sides begins after the six provider axial planes.
    static bool TestBoxInBrush(Vector3 center, Vector3 boundsMin, Vector3 boundsMax,
        float radius, float offsetZ, CollisionQueryBrush brush)
    {
        if (!(boundsMin.X < brush.BoundsMax.X && boundsMin.Y < brush.BoundsMax.Y &&
              boundsMin.Z < brush.BoundsMax.Z && brush.BoundsMin.X < boundsMax.X &&
              brush.BoundsMin.Y < boundsMax.Y && brush.BoundsMin.Z < boundsMax.Z))
            return false;
        for (int i = Math.Min(6, brush.Planes.Count); i < brush.Planes.Count; ++i)
        {
            CollisionQueryPlane plane = brush.Planes[i];
            float expandedDistance = plane.Distance + radius +
                MathF.Abs(offsetZ * plane.Normal.Z);
            float distance = plane.Normal.Z * center.Z + plane.Normal.X * center.X +
                plane.Normal.Y * center.Y;
            if (0f < distance - expandedDistance)
                return false;
        }
        return true;
    }

    // CM_PositionTestCapsuleInTriangle (server 0x00655210).
    static bool PositionTestCapsuleInTriangle(Vector3 center, float radius, float offsetZ,
        CollisionQueryTriangle triangle)
    {
        float radiusSquared = radius * radius;
        if (offsetZ == 0f)
            return radiusSquared > DistanceSquaredFromPointToTriangle(center, triangle);
        Vector3 top = new(center.X, center.Y, center.Z + offsetZ);
        Vector3 bottom = new(center.X, center.Y, center.Z - offsetZ);
        return DoesCapsuleIntersectTriangle(top, bottom, radiusSquared, triangle);
    }

    // CM_DistanceSquaredFromPointToTriangle / CM_ClosestPointOnTri
    // (server 0x00654560 / 0x006542d0).
    static float DistanceSquaredFromPointToTriangle(Vector3 point,
        CollisionQueryTriangle triangle)
    {
        Vector3 v0 = triangle.A;
        Vector3 e0 = triangle.B - v0;
        Vector3 e1 = triangle.C - v0;
        float a00 = e0.Y * e0.Y + e0.X * e0.X + e0.Z * e0.Z;
        float a01 = e1.Y * e0.Y + e1.X * e0.X + e1.Z * e0.Z;
        float a11 = e1.Y * e1.Y + e1.X * e1.X + e1.Z * e1.Z;
        Vector3 closest = ClosestPointOnTriangle(point, v0, e0, e1, a00, a01, a11);
        float dy = closest.Y - point.Y, dx = closest.X - point.X,
            dz = closest.Z - point.Z;
        return dy * dy + dx * dx + dz * dz;
    }

    static Vector3 ClosestPointOnTriangle(Vector3 point, Vector3 v0, Vector3 e0,
        Vector3 e1, float a00, float a01, float a11)
    {
        float py = point.Y - v0.Y, pz = point.Z - v0.Z, px = point.X - v0.X;
        float b0 = e0.Y * py + e0.X * px + e0.Z * pz;
        float b1 = e1.X * px + py * e1.Y + pz * e1.Z;
        float det = a00 * a11 - a01 * a01;
        float s = b1 * a01 - b0 * a11;
        float t = b0 * a01 - b1 * a00;
        float e0Weight;
        if (det < t + s)
        {
            if (0f <= s && t < 0f && 0f < b0 + a00)
                (e0Weight, t) = ClosestOnE0(b0, a00);
            else if (s < 0f && 0f < b1 + a11)
                (e0Weight, t) = ClosestOnE1(b1, a11);
            else if (0f <= s && t < 0f && b0 + a00 <= b1 + a01)
                (e0Weight, t) = (1f, 0f);
            else if (s < 0f && b1 + a11 <= b0 + a01)
                (e0Weight, t) = (0f, 1f);
            else
            {
                float edge = ((a11 - a01) + b1) - b0;
                float edgeLength = (a00 - a01 * 2f) + a11;
                if (edge < 0f)
                    (e0Weight, t) = (0f, 1f);
                else if (edge < edgeLength)
                {
                    e0Weight = edge / edgeLength;
                    t = 1f - e0Weight;
                }
                else
                    (e0Weight, t) = (1f, 0f);
            }
        }
        else if (0f <= s)
        {
            if (0f <= t)
            {
                float inverse = 1f / det;
                (e0Weight, t) = (inverse * s, inverse * t);
            }
            else
                (e0Weight, t) = ClosestOnE0(b0, a00);
        }
        else if (t < 0f && b0 < 0f)
            (e0Weight, t) = ClosestOnE0(b0, a00);
        else if (t < 0f && 0f <= b1)
            (e0Weight, t) = (0f, 0f);
        else
            (e0Weight, t) = ClosestOnE1(b1, a11);

        return new(e0.X * e0Weight + v0.X + e1.X * t,
            e0.Y * e0Weight + v0.Y + t * e1.Y,
            e0.Z * e0Weight + v0.Z + t * e1.Z);
    }

    static (float E0, float E1) ClosestOnE0(float projection, float lengthSquared)
    {
        if (projection < 0f)
            return (-projection < lengthSquared ? -(projection / lengthSquared) : 1f, 0f);
        return (0f, 0f);
    }

    static (float E0, float E1) ClosestOnE1(float projection, float lengthSquared)
    {
        if (projection < 0f)
            return (0f, -projection < lengthSquared ? -(projection / lengthSquared) : 1f);
        return (0f, 0f);
    }

    // CM_DoesCapsuleIntersectTriangle (server 0x00654a30).  The recovered
    // function deliberately promotes its barycentric work to double precision.
    static bool DoesCapsuleIntersectTriangle(Vector3 start, Vector3 end,
        float radiusSquared, CollisionQueryTriangle triangle)
    {
        Vector3 v0 = triangle.A, v1 = triangle.B, v2 = triangle.C;
        Vector3 e0 = v1 - v0, e1 = v2 - v0;
        float nx = e1.Z * e0.Y - e1.Y * e0.Z;
        float ny = e0.Z * e1.X - e1.Z * e0.X;
        float nz = e1.Y * e0.X - e0.Y * e1.X;
        double plane = ny * v0.Y + nx * v0.X + nz * v0.Z;
        double startDistance = nx * start.X + ny * start.Y + nz * start.Z - plane;
        double endDistance = nx * end.X + ny * end.Y + nz * end.Z - plane;
        double a00 = e0.X * e0.X + e0.Y * e0.Y + e0.Z * e0.Z;
        double a01 = e1.Y * e0.Y + e0.X * e1.X + e1.Z * e0.Z;
        double a11 = e1.Y * e1.Y + e1.X * e1.X + e1.Z * e1.Z;
        double det = a11 * a00 - a01 * a01;
        double normalRadiusSquared = (nx * nx + ny * ny + nz * nz) * radiusSquared;
        bool testStart = startDistance * startDistance < normalRadiusSquared;
        bool testEnd = endDistance * endDistance < normalRadiusSquared;

        if (endDistance * startDistance < 0.0)
        {
            float fraction = (float)(startDistance / (startDistance - endDistance));
            Vector3 point = start + (end - start) * fraction;
            if (PointProjectsInsideTriangle(point, v0, e0, e1, a00, a01, a11, det))
                return true;
        }
        else if (!testStart && !testEnd)
        {
            return false;
        }

        if (testStart && PointProjectsInsideTriangle(start, v0, e0, e1,
                a00, a01, a11, det))
            return true;
        if (testEnd && PointProjectsInsideTriangle(end, v0, e0, e1,
                a00, a01, a11, det))
            return true;

        Vector3 delta = end - start;
        if (radiusSquared > DistanceSquaredBetweenSegments(start, delta, v0, e0) ||
            radiusSquared > DistanceSquaredBetweenSegments(start, delta, v1, e1) ||
            radiusSquared > DistanceSquaredBetweenSegments(start, delta, v1, v2 - v1))
            return true;
        return false;
    }

    static bool PointProjectsInsideTriangle(Vector3 point, Vector3 v0, Vector3 e0,
        Vector3 e1, double a00, double a01, double a11, double det)
    {
        Vector3 fromPoint = v0 - point;
        double b0 = fromPoint.X * e0.X + fromPoint.Y * e0.Y + fromPoint.Z * e0.Z;
        double b1 = fromPoint.Y * e1.Y + fromPoint.X * e1.X + fromPoint.Z * e1.Z;
        double t = b1 * a01 - b0 * a11;
        if (t < 0.0)
            return false;
        double s = b0 * a01 - b1 * a00;
        return 0.0 <= s && s + t <= det;
    }

    // CM_DistanceSquaredBetweenSegments (server 0x006546a0), retaining its
    // double intermediates and branch ordering.
    static float DistanceSquaredBetweenSegments(Vector3 start0, Vector3 delta0,
        Vector3 start1, Vector3 delta1)
    {
        float d0y = delta0.Y, d0x = delta0.X, d0z = delta0.Z;
        float d1y = delta1.Y, d1z = delta1.Z, d1x = delta1.X;
        double a00 = d0x * d0x + d0y * d0y + d0z * d0z;
        double a01 = d1x * d0x + d1y * d0y + d1z * d0z;
        float dx = start0.X - start1.X, dy = start0.Y - start1.Y,
            dz = start0.Z - start1.Z;
        double a11 = d1x * d1x + d1y * d1y + d1z * d1z;
        double det = a11 * a00 - a01 * a01;
        double b0 = d0x * dx + d0y * dy + d0z * dz;
        double b1 = d1x * dx + d1y * dy + d1z * dz;
        double s = b1 * a01 - b0 * a11;
        double originalB1 = b1;
        double c = dy * dy + dx * dx + dz * dz;

        if (0.0 < s)
        {
            if (s < det)
            {
                double t = b1 * a00 - b0 * a01;
                if (0.0 < t)
                {
                    if (t < det)
                    {
                        det = 1.0 / det;
                        s *= det;
                        t *= det;
                        return (float)(((b0 - t * a01) * 2.0 + s * a00) * s +
                            (t * a11 - originalB1 * 2.0) * t + c);
                    }
                    return SegmentDistanceAtT1(a00, a01, a11, b0, originalB1, c);
                }
                return SegmentDistanceAtT0(a00, b0, c);
            }
            double edge = originalB1 + a01;
            if (0.0 < edge)
            {
                if (edge < a11)
                {
                    double t = edge / a11;
                    return (float)((t * a11 - edge * 2.0) * t + a00 + b0 * 2.0 + c);
                }
                return SegmentDistanceAtT1(a00, a01, a11, b0, originalB1, c);
            }
            return SegmentDistanceAtT0(a00, b0, c);
        }
        if (0.0 < originalB1)
        {
            if (a11 <= originalB1)
                return SegmentDistanceAtT1(a00, a01, a11, b0, originalB1, c);
            double t = originalB1 / a11;
            return (float)((t * a11 - originalB1 * 2.0) * t + c);
        }
        return SegmentDistanceAtT0(a00, b0, c);
    }

    static float SegmentDistanceAtT0(double a00, double b0, double c)
    {
        if (0.0 <= b0)
            return (float)c;
        if (a00 <= -b0)
            return (float)(b0 * 2.0 + a00 + c);
        double s = -(b0 / a00);
        return (float)((s * a00 + b0 * 2.0) * s + c);
    }

    static float SegmentDistanceAtT1(double a00, double a01, double a11,
        double b0, double b1, double c)
    {
        if (a01 <= b0)
            return (float)((a11 - b1 * 2.0) + c);
        double s = a01 - b0;
        if (a00 <= s)
        {
            double d = (b0 - b1) - a01;
            return (float)(a11 + a00 + d + d + c);
        }
        s /= a00;
        double d2 = b0 - a01;
        return (float)(((s * a00 + d2 + d2) * s + a11) - b1 * 2.0 + c);
    }

    static BrushResult ClipBrush(Vector3 start, Vector3 end, float radius,
        CollisionQueryBrush brush, BrushResult previous, float offsetZ)
    {
        if (brush.Planes.Count < 6)
            throw new InvalidOperationException("A T6 query brush must retain its six axial planes.");
        Vector3 direction = end - start;
        Vector3 invNegativeDirection = new(
            direction.X == 0f ? 0f : 1f / -direction.X,
            direction.Y == 0f ? 0f : 1f / -direction.Y,
            direction.Z == 0f ? 0f : 1f / -direction.Z);
        float enter = 0f;
        float leave = previous.Fraction;
        bool allSolid = true;
        CollisionQueryPlane? lead = null;

        for (int side = 0; side < 2; ++side)
        {
            float sign = side == 0 ? -1f : 1f;
            for (int axis = 0; axis < 3; ++axis)
            {
                float bound = Axis(side == 0 ? brush.BoundsMin : brush.BoundsMax, axis);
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
                    float epsilon = TraceEpsilon;
                    if (0f <= TraceEpsilon - d0)
                        epsilon = d0;
                    if (epsilon <= d1)
                        return previous;
                    float fraction = (d0 - TraceEpsilon) * Axis(invNegativeDirection, axis) * sign;
                    if (leave <= fraction)
                        return previous;
                    if (d1 > 0f)
                        allSolid = false;
                    if (enter < fraction)
                        enter = fraction;
                    else if (lead is not null)
                        continue;
                    lead = brush.Planes[side * 3 + axis];
                }
            }
        }

        for (int planeIndex = 6; planeIndex < brush.Planes.Count; ++planeIndex)
        {
            CollisionQueryPlane side = brush.Planes[planeIndex];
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
                float epsilon = TraceEpsilon;
                if (0f <= TraceEpsilon - d0)
                    epsilon = d0;
                if (epsilon <= d1)
                    return previous;
                if (d1 > 0f)
                    allSolid = false;
                float denominator = d0 - d1;
                float numerator = d0 - TraceEpsilon;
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

        if (lead is CollisionQueryPlane plane)
            return new(enter, plane.Normal, plane.SurfaceFlags, brush.Contents,
                previous.StartSolid, previous.AllSolid);
        CollisionQueryPlane axialMaxZ = brush.Planes[5];
        return new(allSolid ? 0f : previous.Fraction, previous.Normal,
            axialMaxZ.SurfaceFlags, axialMaxZ.Contents, true, previous.AllSolid || allSolid);
    }

    static (float Fraction, Vector3 Normal)? ClipPointTriangle(Vector3 start, Vector3 end,
        CollisionQueryTriangle triangle, float currentFraction)
    {
        Vector3 a = triangle.A, b = triangle.B, c = triangle.C;
        float e1x = a.X - b.X, e1y = a.Y - b.Y, e1z = a.Z - b.Z;
        float e2x = a.X - c.X, e2y = a.Y - c.Y, e2z = a.Z - c.Z;
        Vector3 normal = new(e2y * e1z - e2z * e1y,
            e2z * e1x - e2x * e1z, e2x * e1y - e2y * e1x);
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
        if (edge0 > 0f || toward > edge0)
            return null;
        float edge1 = crossY * e2y + crossX * e2x + crossZ * e2z;
        if (edge1 < 0f || toward > edge0 - edge1)
            return null;
        return (planeDistance / toward, Vector3.Normalize(normal));
    }

    static TriangleHit? ClipSphereTriangle(Vector3 start, Vector3 end, float radius,
        float offsetZ, CollisionQueryTriangle triangle, float currentFraction)
    {
        Vector3 a = triangle.A, b = triangle.B, c = triangle.C;
        float acX = a.X - c.X, acY = a.Y - c.Y, acZ = a.Z - c.Z;
        float abX = a.X - b.X, abY = a.Y - b.Y, abZ = a.Z - b.Z;
        float nx = acY * abZ - acZ * abY;
        float ny = acZ * abX - acX * abZ;
        float nz = acX * abY - acY * abX;
        Vector3 delta = end - start;
        float toward = delta.X * nx + ny * delta.Y + nz * delta.Z;
        if (!(toward < 0f))
            return null;
        float normalLength = MathF.Sqrt(ny * ny + nx * nx + nz * nz);
        float inverseLength = 1f / (normalLength > 0f ? normalLength : 1f);
        float unitZ = nz * inverseLength, unitX = nx * inverseLength, unitY = ny * inverseLength;
        float signedOffsetZ = unitZ < 0f ? -offsetZ : offsetZ;
        Vector3 sphereStart = new(start.X, start.Y, start.Z - signedOffsetZ);
        float shiftedX = (unitX * -radius + sphereStart.X) - a.X;
        float shiftedY = (unitY * -radius + sphereStart.Y) - a.Y;
        float shiftedZ = (unitZ * -radius + sphereStart.Z) - a.Z;
        float planeDistance = shiftedY * unitY + shiftedX * unitX + shiftedZ * unitZ;
        float fraction;
        bool startsInPlane;
        float projectedX, projectedY, projectedZ;
        if (planeDistance >= 0f)
        {
            fraction = -(((planeDistance - TraceEpsilon) * normalLength) / toward);
            if (currentFraction <= fraction)
                return null;
            startsInPlane = false;
            projectedX = shiftedX; projectedY = shiftedY; projectedZ = shiftedZ;
        }
        else
        {
            float relX = sphereStart.X - a.X, relY = sphereStart.Y - a.Y,
                relZ = sphereStart.Z - a.Z;
            float distance = relY * unitY + relX * unitX + relZ * unitZ;
            if (radius * radius <= distance * distance)
                return null;
            float negDistance = -distance;
            projectedX = unitX * negDistance + relX;
            projectedY = unitY * negDistance + relY;
            projectedZ = unitZ * negDistance + relZ;
            fraction = 0f;
            startsInPlane = true;
        }

        float crossX = delta.Y * projectedZ - delta.Z * projectedY;
        float crossY = delta.Z * projectedX - delta.X * projectedZ;
        float crossZ = delta.X * projectedY - delta.Y * projectedX;
        float edgeAB = crossY * abY + crossX * abX + crossZ * abZ;
        bool outsideFirstEdges = false;
        bool vertexWalkable = true;
        Vector3? candidateVertex = null;
        if (edgeAB < 0f)
        {
            outsideFirstEdges = true;
            EdgeHit edge = ClipEdge(sphereStart, delta, radius, a,
                new(abX, abY, abZ), currentFraction);
            if (edge.Kind == EdgeHitKind.HitsEdge)
                return MakeTriangleHit(edge, IsWalkable(triangle, 2));
            if (edge.Kind != EdgeHitKind.MissesEdge)
            {
                candidateVertex = edge.Kind == EdgeHitKind.MayHitV0 ? a : b;
                vertexWalkable = IsWalkable(triangle, 2);
            }
        }
        float edgeAC = crossY * acY + crossX * acX + crossZ * acZ;
        if (edgeAC > 0f)
        {
            outsideFirstEdges = true;
            EdgeHit edge = ClipEdge(sphereStart, delta, radius, a,
                new(acX, acY, acZ), currentFraction);
            if (edge.Kind == EdgeHitKind.HitsEdge)
                return MakeTriangleHit(edge, IsWalkable(triangle, 1));
            if (edge.Kind != EdgeHitKind.MissesEdge)
            {
                candidateVertex = edge.Kind == EdgeHitKind.MayHitV0 ? a : c;
                vertexWalkable &= IsWalkable(triangle, 1);
            }
        }
        if (toward <= edgeAC - edgeAB)
        {
            if (!outsideFirstEdges)
                return new(MathF.Max(0f, fraction), new(unitX, unitY, unitZ),
                    startsInPlane, false, true);
        }
        else
        {
            EdgeHit edge = ClipEdge(sphereStart, delta, radius, b, b - c, currentFraction);
            if (edge.Kind == EdgeHitKind.HitsEdge)
                return MakeTriangleHit(edge, IsWalkable(triangle, 0));
            if (edge.Kind != EdgeHitKind.MissesEdge)
            {
                candidateVertex = edge.Kind == EdgeHitKind.MayHitV0 ? b : c;
                vertexWalkable &= IsWalkable(triangle, 0);
            }
        }
        if (candidateVertex is Vector3 vertex)
            return ClipVertex(sphereStart, delta, radius, vertex, vertexWalkable, currentFraction);
        return null;
    }

    static EdgeHit ClipEdge(Vector3 sphereStart, Vector3 delta, float radius,
        Vector3 v0, Vector3 v0V1, float currentFraction)
    {
        float z = sphereStart.Z - v0.Z, x = sphereStart.X - v0.X, y = sphereStart.Y - v0.Y;
        float crossX = v0V1.Y * delta.Z - v0V1.Z * delta.Y;
        float crossZ = v0V1.X * delta.Y - delta.X * v0V1.Y;
        float crossY = delta.X * v0V1.Z - v0V1.X * delta.Z;
        float triple = crossY * y + crossX * x + crossZ * z;
        float crossLengthSq = crossY * crossY + crossX * crossX + crossZ * crossZ;
        float expandedRadius = radius + TraceEpsilon;
        float tripleSq = triple * triple;
        float discriminant = expandedRadius * expandedRadius * crossLengthSq - tripleSq;
        if (!(discriminant > 0f))
            return new(EdgeHitKind.MissesEdge, currentFraction, default, false);
        float edgeLengthSq = Vector3.Dot(v0V1, v0V1);
        float root = MathF.Sqrt(edgeLengthSq * discriminant) * (1f / crossLengthSq);
        float numerator = ((v0V1.X * z - v0V1.Z * x) * crossY +
            (v0V1.Z * y - v0V1.Y * z) * crossX +
            (v0V1.Y * x - v0V1.X * y) * crossZ);
        float time = (1f / crossLengthSq) * numerator;
        if (!(0f <= time + root))
            return new(EdgeHitKind.MissesEdge, currentFraction, default, false);
        time -= root;
        if (!(time < currentFraction))
            return new(EdgeHitKind.MissesEdge, currentFraction, default, false);
        if (0f <= time)
        {
            x = delta.X * time + x; y = delta.Y * time + y; z = delta.Z * time + z;
            float projection = -Vector3.Dot(v0V1, new(x, y, z));
            if (projection > 0f)
            {
                if (edgeLengthSq <= projection)
                    return new(EdgeHitKind.MayHitV1, currentFraction, default, false);
                projection /= edgeLengthSq;
                float inverseRadius = 1f / expandedRadius;
                return new(EdgeHitKind.HitsEdge, time,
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
                    return new(EdgeHitKind.MayHitV1, currentFraction, default, false);
                projection /= edgeLengthSq;
                Vector3 closest = new(projection * v0V1.X + x,
                    projection * v0V1.Y + y, projection * v0V1.Z + z);
                if (Vector3.Dot(delta, closest) >= 0f)
                    return new(EdgeHitKind.MissesEdge, currentFraction, default, false);
                Vector3 normal = Vector3.Normalize(closest);
                bool startSolid = (radius * radius * crossLengthSq - tripleSq) *
                    edgeLengthSq > numerator * numerator;
                return new(EdgeHitKind.HitsEdge, 0f, normal, startSolid, true);
            }
        }
        return new(EdgeHitKind.MayHitV0, currentFraction, default, false);
    }

    static TriangleHit? ClipVertex(Vector3 sphereStart, Vector3 delta, float radius,
        Vector3 vertex, bool walkable, float currentFraction)
    {
        float x = sphereStart.X - vertex.X, y = sphereStart.Y - vertex.Y,
            z = sphereStart.Z - vertex.Z;
        float toward = delta.Y * y + delta.X * x + delta.Z * z;
        if (!(toward < 0f))
            return null;
        float expandedRadius = radius + TraceEpsilon;
        float startDistanceSq = y * y + x * x + z * z;
        float outside = startDistanceSq - expandedRadius * expandedRadius;
        if (outside > 0f)
        {
            float deltaLengthSq = Vector3.Dot(delta, delta);
            float discriminant = toward * toward - deltaLengthSq * outside;
            if (!(toward * toward * 0.001f <= discriminant))
                return null;
            float fraction = (-MathF.Sqrt(discriminant) - toward) / deltaLengthSq;
            if (!(fraction < currentFraction))
                return null;
            float normalX = delta.X * fraction + x;
            float normalY = delta.Y * fraction + y;
            float normalZ = delta.Z * fraction + z;
            float inverseRadius = 1f / expandedRadius;
            float scaledY = normalY * inverseRadius, scaledX = normalX * inverseRadius,
                scaledZ = normalZ * inverseRadius;
            float refine = (3f - (scaledY * scaledY + scaledX * scaledX + scaledZ * scaledZ)) * 0.5f;
            return new(fraction, new(scaledX * refine, scaledY * refine,
                scaledZ * refine), false, walkable, false);
        }
        float inverseDistance = 1f / MathF.Sqrt(startDistanceSq);
        bool startSolid = startDistanceSq < radius * radius;
        return new(0f, new(x * inverseDistance, y * inverseDistance,
            z * inverseDistance), startSolid, walkable, startSolid);
    }

    static TriangleHit MakeTriangleHit(EdgeHit hit, bool walkable) =>
        new(hit.Fraction, hit.Normal, hit.StartSolid, walkable, hit.WritesStartSolid);

    // Neutral edge order is A-B, B-C, C-A; CM indices are B-C, C-A, A-B.
    static bool IsWalkable(CollisionQueryTriangle triangle, int cmEdge) =>
        (triangle.EdgeFlags & (1u << (cmEdge switch { 0 => 1, 1 => 2, _ => 0 }))) != 0;

    static float Axis(Vector3 value, int axis) => axis switch
    {
        0 => value.X,
        1 => value.Y,
        _ => value.Z
    };
}
