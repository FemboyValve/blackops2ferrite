using System.Numerics;

namespace T6.Game;

// FX_GenTrail_VertsForSegment source0054a440 and FX_DrawTrail0054ccf0.
// Adjacent-ring indices are authored topology, not a camera-facing ribbon.
internal static class T6FxTrailGeometry
{
    internal readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 UV, uint Color);
    internal readonly record struct Segment(Vector3 Origin, Vector3 Right, Vector3 Up,
        Vector2 Size, float Rotation, float U, uint Color);
    internal sealed record Mesh(Vertex[] Vertices, uint[] Indices);

    internal static float TextureOffset(T6FxGraph.Trail topology, float firstDistance, int now)
    {
        if (topology.RepeatDistance <= 0) throw new InvalidDataException("Authored trail repeat distance must be positive.");
        float offset = -MathF.Floor(firstDistance / topology.RepeatDistance);
        if (topology.ScrollTime > 0) offset -= (float)(now % topology.ScrollTime) / topology.ScrollTime;
        else if (topology.ScrollTime < 0) offset += 1 - (float)(now % topology.ScrollTime) / topology.ScrollTime;
        return offset;
    }

    internal static Vertex[] Ring(T6FxGraph.Trail topology, Segment segment)
    {
        var vertices = new Vertex[topology.Vertices.Length];
        Ring(topology, segment, vertices);
        return vertices;
    }

    /// <summary><see cref="Ring(T6FxGraph.Trail, Segment)"/> written into <paramref name="vertices"/> (at least one ring long).</summary>
    internal static void Ring(T6FxGraph.Trail topology, Segment segment, Span<Vertex> vertices)
    {
        float cosine = MathF.Cos(segment.Rotation), sine = MathF.Sin(segment.Rotation);
        Vector3 basis0 = new(segment.Right.X * cosine + segment.Up.X * sine,
            segment.Up.Y * sine + segment.Right.Y * cosine,
            segment.Up.Z * sine + segment.Right.Z * cosine);
        Vector3 basis1 = new(segment.Up.X * -cosine + segment.Right.X * sine,
            segment.Up.Y * -cosine + segment.Right.Y * sine,
            segment.Up.Z * -cosine + segment.Right.Z * sine);
        if (vertices.Length < topology.Vertices.Length) throw new ArgumentException("Destination is shorter than one ring.", nameof(vertices));
        for (int i = 0; i < topology.Vertices.Length; ++i)
        {
            var authored = topology.Vertices[i];
            float x = authored.Position.X * segment.Size.X, y = authored.Position.Y * segment.Size.Y;
            Vector3 position = new(basis0.X * x + segment.Origin.X + basis1.X * y,
                basis0.Y * x + segment.Origin.Y + basis1.Y * y,
                basis0.Z * x + segment.Origin.Z + basis1.Z * y);
            Vector3 normal = new(basis1.X * authored.Normal.Y + basis0.X * authored.Normal.X,
                basis1.Y * authored.Normal.Y + basis0.Y * authored.Normal.X,
                basis1.Z * authored.Normal.Y + basis0.Z * authored.Normal.X);
            vertices[i] = new(position, normal, new(segment.U, authored.TextureCoordinate), segment.Color);
        }
    }

    // Retail FX_GenTrail_IndsForSegment (0054a3c0 / source_part55.cpp:289-329):
    // FxTrailDef::inds stores indCount/2 edge pairs (u0, u1) into a single ring (0..vertCount-1).
    // Each adjacent-ring segment expands every edge pair into two triangles (6 indices):
    //   (u0 + base0, u1 + base0, u0 + base1) and (u1 + base1, u0 + base1, u1 + base0).
    internal static Mesh Join(T6FxGraph.Trail topology, IReadOnlyList<Segment> segments)
    {
        Vertex[] vertices = [];
        uint[] indices = [];
        JoinInto(topology, segments, ref vertices, ref indices, out int vertexCount, out int indexCount);
        return new(vertices[..vertexCount], indices[..indexCount]);
    }

    /// <summary><see cref="Join"/> into caller-owned buffers: the first <paramref name="vertexCount"/> vertices and
    /// <paramref name="indexCount"/> indices of the buffers are the mesh; a buffer too short is replaced by a larger one
    /// (the caller keeps it for the next trail), so a steady-state frame allocates nothing.</summary>
    internal static void JoinInto(T6FxGraph.Trail topology, IReadOnlyList<Segment> segments,
        ref Vertex[] vertices, ref uint[] indices, out int vertexCount, out int indexCount)
    {
        int count = topology.Vertices.Length;
        int edgeCount = topology.Indices.Length / 2;
        int indicesPerSegment = checked(edgeCount * 6);
        vertexCount = checked(count * segments.Count);
        indexCount = checked(indicesPerSegment * Math.Max(segments.Count - 1, 0));
        if (vertices.Length < vertexCount) vertices = new Vertex[Math.Max(vertexCount, vertices.Length * 2)];
        if (indices.Length < indexCount) indices = new uint[Math.Max(indexCount, indices.Length * 2)];
        for (int ring = 0; ring < segments.Count; ++ring) Ring(topology, segments[ring], vertices.AsSpan(ring * count, count));
        int cursor = 0;
        for (int ring = 0; ring + 1 < segments.Count; ++ring)
        {
            uint base0 = (uint)(ring * count);
            uint base1 = base0 + (uint)count;
            for (int edge = 0; edge < edgeCount; ++edge)
            {
                uint u0 = topology.Indices[edge * 2];
                uint u1 = topology.Indices[edge * 2 + 1];
                if (u0 >= (uint)count || u1 >= (uint)count)
                    throw new InvalidDataException("Trail edge index is outside authored ring.");
                indices[cursor++] = u0 + base0;
                indices[cursor++] = u1 + base0;
                indices[cursor++] = u0 + base1;
                indices[cursor++] = u1 + base1;
                indices[cursor++] = u0 + base1;
                indices[cursor++] = u1 + base0;
            }
        }
    }

    internal static (Vector3 Right, Vector3 Up) Basis(T6FxRuntime.TrailRing ring)
    {
        float scale = BitConverter.UInt32BitsToSingle(0x3c010204);
        return (new(ring.RX * scale, ring.RY * scale, ring.RZ * scale),
            new(ring.UX * scale, ring.UY * scale, ring.UZ * scale));
    }
}
