using System.Numerics;

namespace T6.Content;

/// <summary>
/// CM_TraceCapsuleThroughTriangle (server 0x00653cb0) for the sphere/point
/// portion of CM terrain tracing. CM edge bits remain in retail B-C, C-A,
/// A-B order. Partition traversal and trace result merging are separate.
/// </summary>
internal static class T6CmSphereTriangleTrace
{
    internal readonly record struct Hit(float Fraction, Vector3 Normal, bool StartSolid,
        bool Walkable, int PartitionIndex, int TriangleIndex,
        bool WritesStartSolid = false);

    internal static Hit? Clip(Vector3 start, Vector3 end, float radius, float offsetZ,
        T6CollisionTriangle triangle, float currentFraction = 1f)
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
        float unitZ = nz * inverseLength;
        float unitX = nx * inverseLength;
        float unitY = ny * inverseLength;
        float signedOffsetZ = unitZ < 0f ? -offsetZ : offsetZ;
        Vector3 sphereStart = new(start.X, start.Y, start.Z - signedOffsetZ);
        float negRadius = -radius;
        float shiftedX = (unitX * negRadius + sphereStart.X) - a.X;
        float shiftedY = (unitY * negRadius + sphereStart.Y) - a.Y;
        float shiftedZ = (unitZ * negRadius + sphereStart.Z) - a.Z;
        float planeDistance = shiftedY * unitY + shiftedX * unitX + shiftedZ * unitZ;
        float fraction;
        bool startsInPlane;
        float projectedX, projectedY, projectedZ;
        if (planeDistance >= 0f)
        {
            fraction = -(((planeDistance - 0.125f) * normalLength) / toward);
            if (currentFraction <= fraction)
                return null;
            startsInPlane = false;
            projectedX = shiftedX;
            projectedY = shiftedY;
            projectedZ = shiftedZ;
        }
        else
        {
            float relX = sphereStart.X - a.X;
            float relY = sphereStart.Y - a.Y;
            float relZ = sphereStart.Z - a.Z;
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
            var edge = T6CmSphereEdgeTrace.Clip(sphereStart, delta, radius,
                a, new(abX, abY, abZ), currentFraction);
            if (edge.Kind == T6CmSphereEdgeTrace.Kind.HitsEdge)
                return MakeHit(edge.Fraction, edge.Normal, edge.StartSolid,
                    IsWalkable(triangle, 2), triangle, edge.WritesStartSolid);
            if (edge.Kind != T6CmSphereEdgeTrace.Kind.MissesEdge)
            {
                candidateVertex = edge.Kind == T6CmSphereEdgeTrace.Kind.MayHitV0 ? a : b;
                vertexWalkable = IsWalkable(triangle, 2);
            }
        }
        float edgeAC = crossY * acY + crossX * acX + crossZ * acZ;
        if (edgeAC > 0f)
        {
            outsideFirstEdges = true;
            var edge = T6CmSphereEdgeTrace.Clip(sphereStart, delta, radius,
                a, new(acX, acY, acZ), currentFraction);
            if (edge.Kind == T6CmSphereEdgeTrace.Kind.HitsEdge)
                return MakeHit(edge.Fraction, edge.Normal, edge.StartSolid,
                    IsWalkable(triangle, 1), triangle, edge.WritesStartSolid);
            if (edge.Kind != T6CmSphereEdgeTrace.Kind.MissesEdge)
            {
                candidateVertex = edge.Kind == T6CmSphereEdgeTrace.Kind.MayHitV0 ? a : c;
                vertexWalkable &= IsWalkable(triangle, 1);
            }
        }
        if (toward <= edgeAC - edgeAB)
        {
            if (!outsideFirstEdges)
                return MakeHit(MathF.Max(0f, fraction), new(unitX, unitY, unitZ),
                    startsInPlane, false, triangle, true);
        }
        else
        {
            Vector3 bc = b - c;
            var edge = T6CmSphereEdgeTrace.Clip(sphereStart, delta, radius,
                b, bc, currentFraction);
            if (edge.Kind == T6CmSphereEdgeTrace.Kind.HitsEdge)
                return MakeHit(edge.Fraction, edge.Normal, edge.StartSolid,
                    IsWalkable(triangle, 0), triangle, edge.WritesStartSolid);
            if (edge.Kind != T6CmSphereEdgeTrace.Kind.MissesEdge)
            {
                candidateVertex = edge.Kind == T6CmSphereEdgeTrace.Kind.MayHitV0 ? b : c;
                vertexWalkable &= IsWalkable(triangle, 0);
            }
        }
        if (candidateVertex is Vector3 vertex)
        {
            var hit = T6CmSphereVertexTrace.Clip(sphereStart, delta, radius,
                vertex, vertexWalkable, currentFraction);
            if (hit is { } vertexHit)
                return MakeHit(vertexHit.Fraction, vertexHit.Normal,
                    vertexHit.StartSolid, vertexHit.Walkable, triangle,
                    vertexHit.WritesStartSolid);
        }
        return null;
    }

    static bool IsWalkable(T6CollisionTriangle triangle, int cmEdge) =>
        (triangle.EdgeWalkableMask & (1 << cmEdge)) != 0;

    static Hit MakeHit(float fraction, Vector3 normal, bool startSolid,
        bool walkable, T6CollisionTriangle triangle, bool writesStartSolid) =>
        new(fraction, normal, startSolid, walkable,
            triangle.PartitionIndex, triangle.TriangleIndex, writesStartSolid);
}
