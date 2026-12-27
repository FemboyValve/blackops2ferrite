using System.Numerics;
using System.Text.Json;
using T6.Content;

internal static class WalkabilityCommand
{
    internal static int Run()
    {
        // Triangle 2 straddles byte 0/1 (bits 6,7,8); retail stores edge bits
        // little-endian within each byte.
        if (T6WorldCollision.EdgeWalkableMask([0b0100_0000, 0b0000_0001], 2) != 0b101 ||
            T6WorldCollision.EdgeWalkableMask([0b0000_0000, 0b0000_0000], 2) != 0)
            throw new Exception("CM triangle-edge bit ordering differs");
        byte[] neutralByCmBit = [0b010, 0b100, 0b001];
        for (int bit = 0; bit < 3; ++bit)
            if (T6WorldCollision.GenericEdgeFlags((byte)(1 << bit)) != neutralByCmBit[bit])
                throw new Exception("CM-to-neutral edge permutation differs");
        var floorTriangle = new T6CollisionTriangle(Vector3.Zero,
            Vector3.UnitY, Vector3.UnitX, 1U, 0U, 17, 42, 0b101);
        var pointHit = T6CmPointTriangleTrace.Clip(new(0.2f, 0.2f, 1f),
            new(0.2f, 0.2f, -1f), floorTriangle);
        if (pointHit is not { Fraction: 0.5f, Normal: { Z: 1f },
                PartitionIndex: 17, TriangleIndex: 42 } ||
            T6CmPointTriangleTrace.Clip(new(0.2f, 0.2f, -1f),
                new(0.2f, 0.2f, 1f), floorTriangle) is not null ||
            T6CmPointTriangleTrace.Clip(new(1.2f, 1.2f, 1f),
                new(1.2f, 1.2f, -1f), floorTriangle) is not null ||
            T6CmPointTriangleTrace.Clip(new(0.2f, 0.2f, 1f),
                new(0.2f, 0.2f, -1f), floorTriangle, 0.4f) is not null)
            throw new Exception("CM point-through-triangle winding, bounds or fraction differs");
        var edgeHit = T6CmSphereEdgeTrace.Clip(new(1f, 1f, 0f), new(0f, -2f, 0f),
            0.5f, Vector3.Zero, new(-2f, 0f, 0f));
        if (edgeHit.Kind != T6CmSphereEdgeTrace.Kind.HitsEdge ||
            MathF.Abs(edgeHit.Fraction - 0.1875f) > 1e-6f ||
            Vector3.Distance(edgeHit.Normal, Vector3.UnitY) > 1e-6f || edgeHit.StartSolid)
            throw new Exception("CM sphere versus triangle edge entry differs");
        var endpoint = T6CmSphereEdgeTrace.Clip(new(2.5f, 1f, 0f), new(0f, -2f, 0f),
            0.5f, Vector3.Zero, new(-2f, 0f, 0f));
        if (endpoint.Kind != T6CmSphereEdgeTrace.Kind.MayHitV1)
            throw new Exception("CM sphere edge-to-vertex classification differs");
        var faceHit = T6CmSphereTriangleTrace.Clip(new(0.2f, 0.2f, 1f),
            new(0.2f, 0.2f, -1f), 0.2f, 0f, floorTriangle);
        if (faceHit is not { Walkable: false, StartSolid: false,
                Normal: { Z: 1f }, PartitionIndex: 17, TriangleIndex: 42 } ||
            MathF.Abs(faceHit.Value.Fraction - 0.3375f) > 1e-6f)
            throw new Exception("CM sphere versus triangle face entry differs");
        var triangleEdgeHit = T6CmSphereTriangleTrace.Clip(new(0.5f, -0.1f, 1f),
            new(0.5f, -0.1f, -1f), 0.2f, 0f,
            floorTriangle with { EdgeWalkableMask = 0b010 });
        if (triangleEdgeHit is not { Walkable: true, StartSolid: false } ||
            triangleEdgeHit.Value.Fraction <= 0.33f ||
            triangleEdgeHit.Value.Fraction >= 0.37f ||
            triangleEdgeHit.Value.Normal.Y >= 0f)
            throw new Exception("CM sphere versus triangle walkable edge differs");
        var initialFaceOverlap = T6CmSphereTriangleTrace.Clip(new(0.2f, 0.2f, 0.1f),
            new(0.2f, 0.2f, -1f), 0.2f, 0f, floorTriangle);
        if (initialFaceOverlap is not { Fraction: 0f, StartSolid: true,
                Normal: { Z: 1f } } ||
            T6CmSphereTriangleTrace.Clip(new(0.2f, 0.2f, -1f),
                new(0.2f, 0.2f, 1f), 0.2f, 0f, floorTriangle) is not null)
            throw new Exception("CM triangle initial overlap or one-sided rejection differs");
        var vertexHit = T6CmSphereVertexTrace.Clip(new(0f, 0f, 1f),
            new(0f, 0f, -2f), 0.5f, Vector3.Zero, true);
        if (vertexHit is not { Walkable: true, StartSolid: false } ||
            MathF.Abs(vertexHit.Value.Fraction - 0.1875f) > 1e-6f ||
            Vector3.Distance(vertexHit.Value.Normal, Vector3.UnitZ) > 1e-6f)
            throw new Exception("CM sphere versus triangle vertex entry differs");
        var world = new T6World { MapName = "walkability_probe" };
        world.Vertices.Add(new T6Vertex(Vector3.Zero, Vector3.UnitZ, Vector2.Zero));
        world.Vertices.Add(new T6Vertex(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero));
        world.Vertices.Add(new T6Vertex(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero));
        world.Indices.AddRange([0, 1, 2]);
        world.Surfaces.Add(new T6Surface(0, 3, "test_surface"));
        world.Collision.Add(new T6CollisionTriangle(Vector3.Zero, Vector3.UnitY, Vector3.UnitX,
            0x10011, 0, 17, 42, 0b101));
        byte[] bytes = T6ContentPlugin.WriteWorldDocument(world, world.MapName, 1, 1, 1024 * 1024,
            out var stats);
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement triangle = document.RootElement.GetProperty("collisionTriangles")[0];
        if (stats.CollisionTriangles != 1 ||
            triangle.GetProperty("sourceGroup").GetInt32() != 17 ||
            triangle.GetProperty("sourcePrimitive").GetInt32() != 42 ||
            triangle.GetProperty("edgeFlags").GetByte() != 0b011)
            throw new Exception("T6 CM source edge provenance was lost while writing WJ01");
        var axial = new T6CmBrushPlane[6];
        for (int face = 0; face < axial.Length; ++face)
            axial[face] = new(face switch
            {
                0 => -Vector3.UnitX, 1 => -Vector3.UnitY, 2 => -Vector3.UnitZ,
                3 => Vector3.UnitX, 4 => Vector3.UnitY, _ => Vector3.UnitZ
            }, 10f, 1U, (uint)(100 + face));
        var brush = new T6CmBrush(3, new(-10f), new(10f), 1U, axial, []);
        var miss = new T6CmSphereBrushTrace.Result(1f, Vector3.Zero, 0U, 0U, false, false);
        var entered = T6CmSphereBrushTrace.Clip(new(30, 0, 0), Vector3.Zero, 6f, brush, miss);
        if (MathF.Abs(entered.Fraction - 0.4625f) > 1e-6f ||
            entered.Normal != Vector3.UnitX || entered.SurfaceFlags != 103U ||
            entered.StartSolid || entered.AllSolid)
            throw new Exception("CM sphere versus axial brush entry differs");
        var capsuleEntered = T6CmSphereBrushTrace.Clip(new(0, 0, 30), Vector3.Zero,
            6f, brush, miss, offsetZ: 4f);
        if (MathF.Abs(capsuleEntered.Fraction - ((30f - 20f - 0.125f) / 30f)) > 1e-6f ||
            capsuleEntered.Normal != Vector3.UnitZ || capsuleEntered.SurfaceFlags != 105U)
            throw new Exception("CM capsule offset versus axial brush entry differs");
        var contained = T6CmSphereBrushTrace.Clip(Vector3.Zero, new(1, 0, 0), 6f, brush, miss);
        if (contained.Fraction != 0f || !contained.StartSolid || !contained.AllSolid ||
            contained.SurfaceFlags != 105U)
            throw new Exception("CM brush allsolid classification differs");
        var leaving = T6CmSphereBrushTrace.Clip(Vector3.Zero, new(30, 0, 0), 6f, brush, miss);
        if (leaving.Fraction != 1f || !leaving.StartSolid || leaving.AllSolid)
            throw new Exception("CM brush startsolid exit classification differs");
        Vector3 diagonal = Vector3.Normalize(new Vector3(1, 1, 0));
        var beveled = brush with
        {
            SidePlanes = [new T6CmBrushPlane(diagonal, 5f, 1U, 999U)]
        };
        var sideHit = T6CmSphereBrushTrace.Clip(new(20, 20, 0), Vector3.Zero,
            0f, beveled, miss);
        if (sideHit.Fraction <= 0.8f || sideHit.Fraction >= 0.85f ||
            sideHit.Normal != diagonal || sideHit.SurfaceFlags != 999U)
            throw new Exception("CM sphere versus authored side plane differs");
        var staticTerrain = T6CmStaticTrace.Clip(world,
            new(0.2f, 0.2f, 1f), new(0.2f, 0.2f, -1f),
            Vector3.Zero, Vector3.Zero, 0x10011U);
        if (staticTerrain.Fraction != 0.5f || !staticTerrain.Walkable ||
            staticTerrain.PartitionIndex != 17 || staticTerrain.TriangleIndex != 42 ||
            staticTerrain.ContentsFlags != 0x10011U)
            throw new Exception("CM static point terrain candidate composition differs");
        var brushWorld = new T6World { MapName = "brush_probe" };
        brushWorld.CmBrushes.Add(brush);
        var staticBrush = T6CmStaticTrace.Clip(brushWorld, new(30, 0, 0),
            Vector3.Zero, new(-6f), new(6f), 1U);
        if (MathF.Abs(staticBrush.Fraction - 0.4625f) > 1e-6f ||
            staticBrush.Normal != Vector3.UnitX || staticBrush.Walkable ||
            staticBrush.PartitionIndex != -1)
            throw new Exception("CM static brush candidate composition differs");
        brushWorld.Collision.Add(new T6CollisionTriangle(
            new(-20, -20, -20), new(-20, 20, -20), new(20, -20, -20),
            1U, 7U, 9, 10, 0));
        var leavingThenTerrain = T6CmStaticTrace.Clip(brushWorld,
            new(-5, -5, 0), new(-5, -5, -30),
            Vector3.Zero, Vector3.Zero, 1U);
        if (!leavingThenTerrain.StartSolid || leavingThenTerrain.AllSolid ||
            leavingThenTerrain.Walkable ||
            MathF.Abs(leavingThenTerrain.Fraction - 2f / 3f) > 1e-6f ||
            leavingThenTerrain.TriangleIndex != 10)
            throw new Exception("CM startsolid must survive a later terrain hit");
        Console.WriteLine("T6 CM source provenance and brush trace vectors passed");
        return 0;
    }
}
