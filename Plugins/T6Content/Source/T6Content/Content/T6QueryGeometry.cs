using System.Numerics;
using Ferrite.Managed;

namespace T6.Content;

/// <summary>
/// The world's collision as the engine's provider query geometry (CollisionQueryGeometry): the one conversion both the
/// WJ01 world document (T6ContentPlugin.WriteWorldDocument) and a process without an engine world (the server game,
/// which runs the retail CM traces over the zone it loaded itself) use, so the geometry the movement code sees is the
/// same bytes of intent in both. Surfaces carry the raw T6 contents as <c>Contents</c> and the engine object types the
/// contents map to as <c>ObjectTypes</c>; source IDs and edge flags are the CM's.
/// </summary>
internal static class T6QueryGeometry
{
    /// <summary>A collision triangle that survives the degenerate filter, with its provider source IDs (-1: none).</summary>
    internal readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, uint Contents, uint SurfaceFlags,
        int SourcePartition, int SourceTriangle, byte EdgeWalkableMask);

    /// <summary>
    /// The published collision: the world's triangles then the faces of every hull the converter cannot take (fewer
    /// than four points or four non-degenerate faces; published as flat brushes), and the hulls it takes.
    /// </summary>
    internal sealed record Prepared(List<Triangle> Triangles, List<T6CollisionHull> Hulls, int DegenerateSkipped);

    /// <summary>A hull face whose Newell normal length is at most this is dropped (the converter rejects 1e-8).</summary>
    const double DegenerateFaceArea = 1e-6;

    internal static Prepared Prepare(T6World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var triangles = new List<Triangle>(world.Collision.Count);
        int degenerate = 0;
        void Add(Vector3 a, Vector3 b, Vector3 c, uint contents, uint surfaceFlags,
            int sourcePartition = -1, int sourceTriangle = -1, byte edgeWalkableMask = 0)
        {
            if (!Finite(a) || !Finite(b) || !Finite(c))
                throw new InvalidDataException("a collision triangle is not finite");
            if (Degenerate(a, b, c))
            {
                ++degenerate;
                return;
            }
            triangles.Add(new Triangle(a, b, c, contents, surfaceFlags, sourcePartition, sourceTriangle, edgeWalkableMask));
        }
        foreach (T6CollisionTriangle t in world.Collision)
            Add(t.A, t.B, t.C, t.Contents, t.SurfaceFlags, t.PartitionIndex, t.TriangleIndex, t.EdgeWalkableMask);
        var hulls = new List<T6CollisionHull>(world.CollisionHulls.Count);
        foreach (T6CollisionHull hull in world.CollisionHulls)
        {
            var faces = hull.Faces.Where(f => f.Points.Length >= 3 && NewellLength(f.Points) > DegenerateFaceArea).ToList();
            if (hull.Points.Length >= 4 && faces.Count >= 4)
            {
                hulls.Add(hull with { Faces = faces });
                continue;
            }
            foreach (T6CollisionHullFace face in hull.Faces)
                for (int i = 1; i + 1 < face.Points.Length; ++i)
                    Add(face.Points[0], face.Points[i + 1], face.Points[i], hull.Contents, face.SurfaceFlags);
        }
        return new Prepared(triangles, hulls, degenerate);
    }

    /// <summary>The geometry the engine hands a game's scene-query code for this world.</summary>
    internal static CollisionQueryGeometry Build(T6World world)
    {
        Prepared prepared = Prepare(world);
        var triangles = new List<CollisionQueryTriangle>(prepared.Triangles.Count);
        foreach (Triangle t in prepared.Triangles)
        {
            bool sourced = t.SourcePartition >= 0;
            triangles.Add(new CollisionQueryTriangle(t.A, t.B, t.C, (CollisionObjectTypes)T6SurfaceTypes.EngineObjectTypes(t.Contents),
                t.Contents, t.SurfaceFlags,
                sourced ? (uint)t.SourcePartition : uint.MaxValue, sourced ? (uint)t.SourceTriangle : uint.MaxValue,
                sourced ? T6WorldCollision.GenericEdgeFlags(t.EdgeWalkableMask) : 0u));
        }
        var brushes = new List<CollisionQueryBrush>(world.CmBrushes.Count);
        foreach (T6CmBrush brush in world.CmBrushes)
        {
            var planes = new List<CollisionQueryPlane>(brush.AxialPlanes.Length + brush.SidePlanes.Length);
            foreach (T6CmBrushPlane p in brush.AxialPlanes.Concat(brush.SidePlanes))
            {
                if (!Finite(p.Normal) || !float.IsFinite(p.Distance))
                    throw new InvalidDataException($"CM plane of brush {brush.Brush} is not finite");
                planes.Add(new CollisionQueryPlane(p.Normal, p.Distance, p.ContentsFlags, p.SurfaceFlags));
            }
            brushes.Add(new CollisionQueryBrush(brush.Mins, brush.Maxs,
                (CollisionObjectTypes)T6SurfaceTypes.EngineObjectTypes(brush.Contents), brush.Contents,
                (uint)brush.Brush, planes));
        }
        return new CollisionQueryGeometry(triangles, brushes);
    }

    internal static bool Degenerate(Vector3 a, Vector3 b, Vector3 c)
    {
        float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
        float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        float length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        return !(float.IsFinite(length) && length > 1.0e-8f);
    }

    internal static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>A convex polygon's Newell normal length (twice its area).</summary>
    internal static double NewellLength(Vector3[] polygon)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < polygon.Length; ++i)
        {
            Vector3 a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            x += ((double)a.Y - b.Y) * ((double)a.Z + b.Z);
            y += ((double)a.Z - b.Z) * ((double)a.X + b.X);
            z += ((double)a.X - b.X) * ((double)a.Y + b.Y);
        }
        return Math.Sqrt(x * x + y * y + z * z);
    }
}
