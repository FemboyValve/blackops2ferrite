using System.Numerics;
using System.Text.Json;
using T6.Content;

// visibility-export: scene-render export checks on a small synthetic fixture (no BO2 game files needed):
//  - the DPVS static visibility mapping (T6WorldVisibilityExport.Map): 2 cells, 1 portal, 3 props of which one is
//    not emitted as an instance, cellCasterBits, one occluder, and every fail-open path;
//  - the lodInfo distance rules (T6WorldGeometry.NeutralLodDistances / LodCullOutDistance / RetailCullDistance);
//  - the SJ01 v4 document of a 3-LOD static mesh (shared material slots, distances);
//  - the WJ01 v10 document of a world carrying per-instance cullDist / no-shadow flag / mobility and the visibility block.
internal static class VisibilityExportChecks
{
    static int checks;

    static void Check(bool condition, string name)
    {
        ++checks;
        if (!condition)
            throw new InvalidDataException($"visibility-export: {name}");
    }

    public static int Run()
    {
        MapsVisibility();
        MapsCellSurfaces();
        ConvertsCellBsp();
        FailOpen();
        LodDistances();
        StaticMeshDocument();
        WorldDocument();
        WorldDocumentCellSurfaces();
        WorldDocumentCellBsp();
        WorldDocumentSurfaceCullDistance();
        PrimaryLightAssignmentMapping();
        WorldDocumentPrimaryLight();
        Console.WriteLine($"visibility-export: {checks} checks passed");
        return 0;
    }

    static Vector3 V(float x, float y, float z) => new(x, y, z);

    // Source static models 0, 1 and 2; model 1 is baked into world geometry, so only 0 and 2 are emitted
    // (instances 0 and 1).
    static readonly int[] SourceToInstance = [0, -1, 1];

    static T6SourceVisibilityCell[] TwoCells() =>
    [
        new(V(0, 0, 0), V(100, 100, 100), [0, 1],
            [new T6SourceVisibilityPortal([V(100, 0, 0), V(100, 100, 0), V(100, 100, 100), V(100, 0, 100)], 1)]),
        new(V(100, 0, 0), V(200, 100, 100), [1, 2], []),
    ];

    static void MapsVisibility()
    {
        // Row = receiving cell, bit = casting cell. Cell 0 is shadowed by cells 0 and 1; cell 1 only by itself.
        uint[] casters = [0b11u, 0b10u];
        Vector3[][] occluders = [[V(0, 0, 0), V(0, 10, 0), V(0, 10, 10), V(0, 0, 10)]];
        T6WorldVisibility? map = T6WorldVisibilityExport.Map(TwoCells(), casters, occluders, SourceToInstance, out string? problem);
        Check(map is not null && problem is null, "a well-formed fixture maps");
        Check(map!.Cells.Length == 2, "two cells");
        Check(map.Cells[0].Mins == V(0, 0, 0) && map.Cells[0].Maxs == V(100, 100, 100), "cell bounds carry over");
        Check(map.Cells[0].Instances.SequenceEqual(new uint[] { 0 }), "cell 0: source model 0 is instance 0, model 1 (not emitted) is dropped");
        Check(map.Cells[1].Instances.SequenceEqual(new uint[] { 1 }), "cell 1: source model 2 is instance 1, model 1 is dropped");
        Check(map.Cells[0].Portals.Length == 1 && map.Cells[0].Portals[0].TargetCell == 1 &&
              map.Cells[0].Portals[0].Vertices.Length == 4, "one portal from cell 0 into cell 1");
        Check(map.Cells[1].Portals.Length == 0, "cell 1 has no portal");
        Check(map.Cells[0].CasterCells!.SequenceEqual(new uint[] { 0, 1 }), "cell 0 caster cells from cellCasterBits row 0");
        Check(map.Cells[1].CasterCells!.SequenceEqual(new uint[] { 1 }), "cell 1 caster cells from cellCasterBits row 1");
        Check(map.Occluders is { Length: 1 } && map.Occluders[0].Length == 4, "one 4-corner occluder");
        Check(T6WorldVisibilityExport.IsOccluderActive(1u) && T6WorldVisibilityExport.IsOccluderActive(3u) &&
              !T6WorldVisibilityExport.IsOccluderActive(0u) && !T6WorldVisibilityExport.IsOccluderActive(2u),
            "occluder active flag tests bit 0");

        // No caster data: null pointer or all-zero matrix gives CasterCells == null on every cell.
        foreach (uint[]? none in new uint[]?[] { null, [0u, 0u] })
        {
            T6WorldVisibility? noCasters = T6WorldVisibilityExport.Map(TwoCells(), none, [], SourceToInstance, out _);
            Check(noCasters is not null && noCasters.Cells.All(c => c.CasterCells is null), "no caster data leaves CasterCells null");
            Check(noCasters!.Occluders is null, "no occluders leaves Occluders null");
        }

        // More than 32 cells: a second word per row, bit 33 reads from word 1.
        var many = new T6SourceVisibilityCell[40];
        for (int i = 0; i < many.Length; ++i)
            many[i] = new(V(i, 0, 0), V(i + 1, 1, 1), [], []);
        var wide = new uint[2 * many.Length];
        wide[5 * 2 + 1] = 1u << 1; // receiver 5, caster 33
        T6WorldVisibility? wideMap = T6WorldVisibilityExport.Map(many, wide, [], [], out _);
        Check(wideMap is not null && wideMap.Cells[5].CasterCells!.SequenceEqual(new uint[] { 33 }) &&
              wideMap.Cells[6].CasterCells!.Length == 0, "caster bits span words");

        // SourceToInstance builds the table from the emitted order; the sky (SourceIndex -1) is not in it.
        var instances = new List<T6StaticMeshInstance>
        {
            new("a", default, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f, SourceIndex: 0, PlacedStatic: true),
            new("c", default, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f, SourceIndex: 2, PlacedStatic: true),
            new("sky", default, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
        };
        Check(T6WorldVisibilityExport.SourceToInstance(instances, 3).SequenceEqual(SourceToInstance),
            "source-to-instance table follows the emitted instance order");
    }

    // Source world surfaces 0..3 (surface 1 is not emitted: NO_DRAW/sky/no triangles) land at emitted 0, -, 1, 2; source model 1
    // is baked as the two emitted surfaces 3 and 4, models 0 and 2 are instances.
    static readonly T6WorldSurfaceOrigins Origins = new([0, -1, 1, 2], [(0, 0), (3, 2), (0, 0)]);

    static void MapsCellSurfaces()
    {
        T6SourceVisibilityCell[] cells =
        [
            new(V(0, 0, 0), V(100, 100, 100), [0, 1], [], [0, 1, 3]),
            new(V(100, 0, 0), V(200, 100, 100), [1, 2], [], [2]),
            new(V(200, 0, 0), V(300, 100, 100), [], [], []),
        ];
        T6WorldVisibility? map = T6WorldVisibilityExport.Map(cells, null, [], SourceToInstance, Origins, out string? problem);
        Check(map is not null && problem is null, "cells with surfaces map");
        Check(map!.Cells[0].Surfaces!.SequenceEqual(new uint[] { 0, 2, 3, 4 }),
            "cell 0: source surfaces 0 and 3 are emitted 0 and 2, 1 is dropped, baked model 1 adds emitted 3 and 4");
        Check(map.Cells[1].Surfaces!.SequenceEqual(new uint[] { 1, 3, 4 }),
            "cell 1: source surface 2 is emitted 1, baked model 1 adds emitted 3 and 4");
        Check(map.Cells[2].Surfaces is { Length: 0 }, "a cell that draws no surface has an empty (not unknown) list");
        Check(map.Cells[0].Instances.SequenceEqual(new uint[] { 0 }), "instances are unaffected by the surface mapping");

        // Fail open: no origins, or a cell without source surfaces, leaves the membership unknown.
        T6WorldVisibility? noOrigins = T6WorldVisibilityExport.Map(cells, null, [], SourceToInstance, out _);
        Check(noOrigins is not null && noOrigins.Cells.All(c => c.Surfaces is null), "without origins every cell's surfaces stay unknown");
        T6WorldVisibility? noSurfaces = T6WorldVisibilityExport.Map(TwoCells(), null, [], SourceToInstance, Origins, out _);
        Check(noSurfaces is not null && noSurfaces.Cells.All(c => c.Surfaces is null), "cells without source surfaces stay unknown");

        // A malformed surface index drops the whole block.
        T6WorldVisibility? bad = T6WorldVisibilityExport.Map(
            [new(V(0, 0, 0), V(1, 1, 1), [], [], [4])], null, [], [], Origins, out string? badProblem);
        Check(bad is null && !string.IsNullOrEmpty(badProblem), "a world surface outside the origins table skips the block");
        T6WorldVisibility? negative = T6WorldVisibilityExport.Map(
            [new(V(0, 0, 0), V(1, 1, 1), [], [], [-1])], null, [], [], Origins, out _);
        Check(negative is null, "a negative world surface index skips the block");
    }

    // Two cells, so a word below 3 is a terminal (0 outside, 1 cell 0, 2 cell 1) and a word of 3 or 4 is a node on plane 0 or 1.
    // Word 0 is the root (plane 0, back child at word 5), its front child is the node at word 2 (plane 1, back child at word
    // 2 + 3 = 5); words 4 and 5 are the terminals cell 0 and cell 1.
    static readonly ushort[] CellTreeWords = [3, 5, 4, 3, 1, 2];
    static readonly Vector4[] CellTreePlanes = [new(1, 0, 0, 100), new(0, 1, 0, 50)];

    static void ConvertsCellBsp()
    {
        T6VisibilityCellBsp? bsp = T6WorldVisibilityExport.ConvertCellBsp(CellTreeWords, CellTreePlanes, 2, out string? problem);
        Check(bsp is not null && problem is null, "a well-formed packed cell tree converts");
        Check(bsp!.Nodes.Length == 2 && bsp.Planes.Length == 2, "two nodes on two planes");
        Check(bsp.Nodes[0] == new T6VisibilityCellBspNode(0, 1, -3), "root: front is node 1, back is the terminal cell 1 (-2 - 1)");
        Check(bsp.Nodes[1] == new T6VisibilityCellBspNode(1, -2, -3), "node 1: front is the terminal cell 0 (-2), back cell 1 (-3)");
        Check(bsp.Planes[0] == new Vector4(1, 0, 0, 100) && bsp.Planes[1] == new Vector4(0, 1, 0, 50), "planes carry normal and distance");

        // An outside terminal (word 0) becomes -1, and unused planes are not exported.
        T6VisibilityCellBsp? withOutside = T6WorldVisibilityExport.ConvertCellBsp([4, 3, 0, 2], CellTreePlanes, 3, out _);
        Check(withOutside is not null && withOutside.Nodes.Length == 1 &&
              withOutside.Nodes[0] == new T6VisibilityCellBspNode(0, T6VisibilityCellBsp.Outside, -3) && withOutside.Planes.Length == 1,
            "word 0 is outside (-1) and only the referenced plane is kept");

        // The second plane only: the plane index is remapped to the compact array.
        T6VisibilityCellBsp? remapped = T6WorldVisibilityExport.ConvertCellBsp([4, 3, 1, 2], CellTreePlanes, 2, out _);
        Check(remapped is not null && remapped.Planes.Length == 1 && remapped.Planes[0] == new Vector4(0, 1, 0, 50) &&
              remapped.Nodes[0].Plane == 0, "the used plane is renumbered");

        // Malformed trees fail open (null + a reason).
        static bool Rejected(ushort[] words, Vector4[] planes, int cells)
        {
            T6VisibilityCellBsp? result = T6WorldVisibilityExport.ConvertCellBsp(words, planes, cells, out string? why);
            return result is null && !string.IsNullOrEmpty(why);
        }
        Check(Rejected([1, 0], CellTreePlanes, 2), "a terminal root is not a tree");
        Check(Rejected([3, 1, 1, 2], CellTreePlanes, 2), "a back offset below 2 would loop");
        Check(Rejected([3, 9, 1, 2], CellTreePlanes, 2), "a back child outside the words");
        Check(Rejected([5, 3, 1, 2], CellTreePlanes, 2), "a plane index outside the planes");
        Check(Rejected([3, 3, 1, 2], [new(1, 0, float.NaN, 0), default], 2), "a non-finite plane");
        Check(Rejected([], CellTreePlanes, 2) && Rejected(CellTreeWords, [], 2) && Rejected(CellTreeWords, CellTreePlanes, 0),
            "an empty tree, plane array or cell count");
    }

    // The WJ01 document of a world with a cell lookup tree: version 19 with planes [nx, ny, nz, distance] and nodes [plane, front, back].
    static void WorldDocumentCellBsp()
    {
        var world = new T6World { MapName = "synthetic" };
        world.Vertices.Add(new(V(0, 0, 0), Vector3.UnitZ, new(0, 0)));
        world.Vertices.Add(new(V(1, 0, 0), Vector3.UnitZ, new(1, 0)));
        world.Vertices.Add(new(V(0, 1, 0), Vector3.UnitZ, new(0, 1)));
        world.Indices.AddRange([0u, 1u, 2u]);
        world.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        // The world has no static mesh instances, so the cells list none (a listed instance outside the table is a writer error).
        T6SourceVisibilityCell[] cells = [new(V(0, 0, 0), V(100, 100, 100), [], []), new(V(100, 0, 0), V(200, 100, 100), [], [])];
        T6WorldVisibility? map = T6WorldVisibilityExport.Map(cells, null, [], [], out _);
        T6VisibilityCellBsp? bsp = T6WorldVisibilityExport.ConvertCellBsp(CellTreeWords, CellTreePlanes, 2, out _);
        Check(map is not null && bsp is not null, "fixture visibility and tree");
        world.Visibility = map! with { CellBsp = bsp };
        Check(T6ContentPlugin.CarriesCellBsp(world), "a world with a cell tree carries version 19");

        using JsonDocument document = JsonDocument.Parse(T6ContentPlugin.WriteWorldDocument(world, "synthetic", 0, 0, 64UL << 20, out _));
        JsonElement root = document.RootElement;
        Check(root.GetProperty("version").GetInt32() == 19, "WJ01 version 19 with a cell tree");
        JsonElement jsonBsp = root.GetProperty("visibility").GetProperty("cellBsp");
        JsonElement planes = jsonBsp.GetProperty("planes"), nodes = jsonBsp.GetProperty("nodes");
        Check(planes.GetArrayLength() == 2 && planes[0].EnumerateArray().Select(e => e.GetSingle()).SequenceEqual(new[] { 1f, 0f, 0f, 100f }),
            "planes are [nx, ny, nz, distance]");
        Check(nodes.GetArrayLength() == 2 && nodes[0].EnumerateArray().Select(e => e.GetInt32()).SequenceEqual(new[] { 0, 1, -3 }) &&
              nodes[1].EnumerateArray().Select(e => e.GetInt32()).SequenceEqual(new[] { 1, -2, -3 }), "nodes are [plane, front, back]");

        world.Visibility = map;
        Check(!T6ContentPlugin.CarriesCellBsp(world), "a block without a tree keeps its lower version");
    }

    static T6WorldLight Light(int id) => new(id, true, V(id, 0, 0), -Vector3.UnitZ, Vector3.One, 100f, 30f, 15f,
        false, false, 0, 2, 0, 0);

    // G8: the retail primary light index -> WJ01 stable id mapping (T6PrimaryLightAssignment). primaryLightCount 8,
    // sun slot 5, published lights 1, 2 and 4; 3, 6 and 7 are lights T6WorldLights.Read omitted.
    static void PrimaryLightAssignmentMapping()
    {
        var assignment = new T6PrimaryLightAssignment(8, 5, [Light(1), Light(2), Light(4)]);
        var counts = new T6PrimaryLightClassCounts();
        Check(assignment.Resolve(0, counts) == 0, "slot 0 is the no-light slot (0)");
        Check(assignment.Resolve(5, counts) == 0, "the sun slot publishes no WJ01 light (0)");
        Check(assignment.Resolve(1, counts) == 1 && assignment.Resolve(4, counts) == 4 && assignment.Resolve(4, counts) == 4,
            "a published light maps to its own index (stable id = primary light index)");
        Check(assignment.Resolve(3, counts) == 0 && assignment.Resolve(3, counts) == 0 && assignment.Resolve(7, counts) == 0,
            "an omitted light maps to 0");
        Check(assignment.Resolve(0xff, counts) == 0 && assignment.Resolve(8, counts) == 0,
            "an index at or beyond primaryLightCount (retail's 0xff default) maps to 0");
        Check(counts[T6PrimaryLightClass.None] == 1 && counts[T6PrimaryLightClass.Sun] == 1 &&
              counts[T6PrimaryLightClass.Explicit] == 3 && counts[T6PrimaryLightClass.Omitted] == 3 &&
              counts[T6PrimaryLightClass.OutOfRange] == 2 && counts.Total == 10, "every resolution is tallied in its class");
        string[] omitted = assignment.OmittedLines().ToArray();
        Check(omitted.Length == 2 && omitted[0].Contains("primary light 3 assignment: 2 ") &&
              omitted[1].Contains("primary light 7 assignment: 1 ") && omitted.All(l => l.StartsWith("PORT-OMITTED")),
            "one PORT-OMITTED line per omitted light a surface named, with its use count");
        Check(assignment.Classify(2) == T6PrimaryLightClass.Explicit && counts.Total == 10, "Classify does not tally");
        Check(new T6Surface(0, 3, "m").PrimaryLight == 0 && new T6StaticMeshInstance().PrimaryLight == 0,
            "a surface and an instance default to no primary light");
    }

    // G8: the WJ01 version 21 document: lights[].assignment "explicit", surfaces[].primaryLight and
    // staticMeshInstances[].primaryLight written only where non-zero; a world with no named light keeps its version.
    static void WorldDocumentPrimaryLight()
    {
        var world = new T6World { MapName = "synthetic" };
        world.Vertices.Add(new(V(0, 0, 0), Vector3.UnitZ, new(0, 0)));
        world.Vertices.Add(new(V(1, 0, 0), Vector3.UnitZ, new(1, 0)));
        world.Vertices.Add(new(V(0, 1, 0), Vector3.UnitZ, new(0, 1)));
        world.Indices.AddRange([0u, 1u, 2u, 0u, 1u, 2u]);
        world.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        world.Surfaces.Add(new T6Surface(3, 3, "mat_lit", PrimaryLight: 2));
        world.Lights.Add(Light(2));
        world.Lights.Add(Light(4));
        Check(T6ContentPlugin.CarriesPrimaryLight(world), "a world with a surface naming a light carries version 21");

        using (JsonDocument document = JsonDocument.Parse(T6ContentPlugin.WriteWorldDocument(world, "synthetic", 0, 0, 64UL << 20, out _)))
        {
            JsonElement root = document.RootElement;
            Check(root.GetProperty("version").GetInt32() == 21, "WJ01 version 21 with an explicit light assignment");
            JsonElement surfaces = root.GetProperty("surfaces");
            Check(surfaces.GetArrayLength() == 2 && !surfaces[0].TryGetProperty("primaryLight", out _) &&
                  surfaces[1].GetProperty("primaryLight").GetUInt32() == 2,
                "primaryLight is written on the surface that names a light only (0 = none is omitted)");
            JsonElement lights = root.GetProperty("lights");
            Check(lights.GetArrayLength() == 2 && lights.EnumerateArray().All(l => l.GetProperty("assignment").GetString() == "explicit"),
                "every published light is an explicit light");
            Check(lights[0].GetProperty("stableId").GetInt32() == 2 && lights[1].GetProperty("stableId").GetInt32() == 4,
                "the surface's primaryLight names the light's stableId");
            Check(!root.TryGetProperty("staticMeshInstances", out _), "no instances in this fixture");
        }

        // A baked placement names its light on every section; an instanced one on staticMeshInstances[].
        world.StaticMeshes["xmodel_a"] = Mesh(false);
        world.StaticMeshInstances.Add(new T6StaticMeshInstance("xmodel_a", V(0, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f,
            PlacedStatic: true, PrimaryLight: 4));
        world.StaticMeshInstances.Add(new T6StaticMeshInstance("xmodel_a", V(5, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f,
            PlacedStatic: true));
        using (JsonDocument document = JsonDocument.Parse(T6ContentPlugin.WriteWorldDocument(world, "synthetic", 0, 0, 64UL << 20, out _)))
        {
            JsonElement instances = document.RootElement.GetProperty("staticMeshInstances");
            Check(instances.GetArrayLength() == 2 && instances[0].GetProperty("primaryLight").GetUInt32() == 4 &&
                  !instances[1].TryGetProperty("primaryLight", out _), "instances write primaryLight only when non-zero");
        }

        // An instance alone raises the version; a dropped empty surface does not.
        var instanceOnly = new T6World { MapName = "synthetic" };
        instanceOnly.StaticMeshInstances.Add(new T6StaticMeshInstance("xmodel_a", V(0, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f, PrimaryLight: 3));
        Check(T6ContentPlugin.CarriesPrimaryLight(instanceOnly), "an instance naming a light carries version 21");
        var empty = new T6World { MapName = "synthetic" };
        empty.Surfaces.Add(new T6Surface(0, 0, "mat_empty", PrimaryLight: 2));
        Check(!T6ContentPlugin.CarriesPrimaryLight(empty), "a dropped empty surface does not raise the version");

        // A world where nothing names a light is the pre-G8 document: lights stay grid lights, no assignment key.
        var unnamed = new T6World { MapName = "synthetic" };
        unnamed.Vertices.AddRange(world.Vertices);
        unnamed.Indices.AddRange([0u, 1u, 2u]);
        unnamed.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        unnamed.Lights.Add(Light(2));
        Check(!T6ContentPlugin.CarriesPrimaryLight(unnamed), "no named light keeps the lower version");
        using (JsonDocument document = JsonDocument.Parse(T6ContentPlugin.WriteWorldDocument(unnamed, "synthetic", 0, 0, 64UL << 20, out _)))
        {
            JsonElement root = document.RootElement;
            Check(root.GetProperty("version").GetInt32() == 11 && !root.GetProperty("lights")[0].TryGetProperty("assignment", out _) &&
                  !root.GetProperty("surfaces")[0].TryGetProperty("primaryLight", out _),
                "a world with lights but no named light is the version 11 document");
        }

        // The importer rejects a primaryLight that names no published light, so the writer does first.
        var dangling = new T6World { MapName = "synthetic" };
        dangling.Vertices.AddRange(world.Vertices);
        dangling.Indices.AddRange([0u, 1u, 2u]);
        dangling.Surfaces.Add(new T6Surface(0, 3, "mat_world", PrimaryLight: 9));
        dangling.Lights.Add(Light(2));
        bool rejected = false;
        try { T6ContentPlugin.WriteWorldDocument(dangling, "synthetic", 0, 0, 64UL << 20, out _); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "a surface naming an unpublished light is rejected");
    }

    // The WJ01 document of a world with a baked static-model section that carries its retail draw distance (G6):
    // version 20 with surfaces[].cullDistance written only on the surface that has one.
    static void WorldDocumentSurfaceCullDistance()
    {
        var world = new T6World { MapName = "synthetic" };
        world.Vertices.Add(new(V(0, 0, 0), Vector3.UnitZ, new(0, 0)));
        world.Vertices.Add(new(V(1, 0, 0), Vector3.UnitZ, new(1, 0)));
        world.Vertices.Add(new(V(0, 1, 0), Vector3.UnitZ, new(0, 1)));
        world.Indices.AddRange([0u, 1u, 2u, 0u, 1u, 2u]);
        world.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        Check(!T6ContentPlugin.CarriesSurfaceCullDistance(world), "a world without a surface cull distance keeps its lower version");
        world.Surfaces.Add(new T6Surface(3, 3, "mat_baked", 2500f));
        Check(T6ContentPlugin.CarriesSurfaceCullDistance(world), "a world with a baked surface cull distance carries version 20");

        using JsonDocument document = JsonDocument.Parse(T6ContentPlugin.WriteWorldDocument(world, "synthetic", 0, 0, 64UL << 20, out _));
        JsonElement root = document.RootElement;
        Check(root.GetProperty("version").GetInt32() == 20, "WJ01 version 20 with a surface cull distance");
        JsonElement surfaces = root.GetProperty("surfaces");
        Check(surfaces.GetArrayLength() == 2 && !surfaces[0].TryGetProperty("cullDistance", out _) &&
              surfaces[1].GetProperty("cullDistance").GetSingle() == 2500f,
            "cullDistance is written on the baked surface only (0 for a true BSP surface)");

        // An empty surface is dropped, so its distance alone does not raise the version.
        var empty = new T6World { MapName = "synthetic" };
        empty.Surfaces.Add(new T6Surface(0, 0, "mat_empty", 100f));
        Check(!T6ContentPlugin.CarriesSurfaceCullDistance(empty), "a dropped empty surface does not raise the version");
        Check(new T6Surface(0, 3, "m").CullDistance == 0f, "a surface defaults to never distance-culled");
    }

    static void FailOpen()
    {
        static bool Rejected(T6SourceVisibilityCell[] cells, uint[]? casters = null)
        {
            T6WorldVisibility? map = T6WorldVisibilityExport.Map(cells, casters, [], SourceToInstance, out string? problem);
            return map is null && !string.IsNullOrEmpty(problem);
        }
        Check(Rejected([]), "no cells skips the block");
        Check(Rejected(Enumerable.Range(0, T6WorldVisibilityExport.MaximumCells + 1)
            .Select(_ => new T6SourceVisibilityCell(V(0, 0, 0), V(1, 1, 1), [], [])).ToArray()), "more than 16384 cells skips the block");
        Check(T6WorldVisibilityExport.Map(Enumerable.Range(0, T6WorldVisibilityExport.MaximumCells)
            .Select(_ => new T6SourceVisibilityCell(V(0, 0, 0), V(1, 1, 1), [], [])).ToArray(), null, [], [], out _) is not null,
            "exactly 16384 cells is allowed");
        Check(Rejected([new(V(0, 0, 0), V(1, 1, 1), [], [new([V(0, 0, 0), V(1, 0, 0), V(0, 1, 0)], 7)])]), "portal into a missing cell");
        Check(Rejected([new(V(0, 0, 0), V(1, 1, 1), [], [new([V(0, 0, 0), V(1, 0, 0)], 0)])]), "portal with fewer than 3 vertices");
        Check(Rejected([new(V(2, 0, 0), V(1, 1, 1), [], [])]), "min above max");
        Check(Rejected([new(V(0, 0, float.NaN), V(1, 1, 1), [], [])]), "non-finite bounds");
        Check(Rejected([new(V(0, 0, 0), V(1, 1, 1), [9], [])]), "static model index outside the table");
        Check(Rejected(TwoCells(), [1u]), "cellCasterBits of the wrong size");

        // A malformed occluder drops only the occluders.
        T6WorldVisibility? map = T6WorldVisibilityExport.Map(TwoCells(), null, [[V(0, 0, 0), V(1, 0, 0), V(1, 1, 0)]],
            SourceToInstance, out _);
        Check(map is not null && map.Occluders is null && map.Cells.Length == 2, "a 3-corner occluder is dropped, the cells stay");
    }

    static void LodDistances()
    {
        Check(T6WorldGeometry.NeutralLodDistances([30f, 90f, 250f]).SequenceEqual(new float?[] { 30f, 90f, 250f }),
            "3-level lodInfo distances pass through");
        Check(T6WorldGeometry.NeutralLodDistances([30f, 90f, 0f]).SequenceEqual(new float?[] { 30f, 90f, null }),
            "an unusable last distance is unset, the others stay");
        Check(T6WorldGeometry.NeutralLodDistances([30f, 90f, 90f]).SequenceEqual(new float?[] { 30f, 90f, null }),
            "a non-increasing last distance is unset");
        Check(T6WorldGeometry.NeutralLodDistances([90f, 30f, 250f]).All(d => d is null), "non-increasing distances before the last drop all of them");
        Check(T6WorldGeometry.NeutralLodDistances([0f, 30f, 250f]).All(d => d is null), "a zero first distance drops all of them");
        Check(T6WorldGeometry.NeutralLodDistances([30f]).SequenceEqual(new float?[] { null }), "a single LOD has no distance");
        Check(T6WorldGeometry.RetailCullDistance(2500f, 3000f, 1f) == 2500f, "cullDist nearer than the LOD cull-out passes through in world units");
        Check(T6WorldGeometry.RetailCullDistance(12000f, 7560.7f, 1f) == 7560.7f,
            "a placed model whose LOD cull-out is nearer than cullDist (a void default entry) culls at its last LOD distance");
        Check(T6WorldGeometry.RetailCullDistance(12000f, 3000f, 2f) == 6000f, "the LOD cull-out scales by a placement scale above 1");
        Check(T6WorldGeometry.RetailCullDistance(12000f, 3000f, 0.5f) == 3000f, "a placement scale below 1 counts as 1 (max(scale, 1))");
        Check(T6WorldGeometry.RetailCullDistance(0f, 3000f, 1f) == 0f && T6WorldGeometry.RetailCullDistance(-5f, 3000f, 1f) == 0f &&
              T6WorldGeometry.RetailCullDistance(float.NaN, 3000f, 1f) == 0f && T6WorldGeometry.RetailCullDistance(float.PositiveInfinity, 3000f, 1f) == 0f &&
              T6WorldGeometry.RetailCullDistance(2500f, 0f, 1f) == 0f,
            "absent, negative and non-finite limits are unset (0)");
        Check(T6WorldGeometry.LodCullOutDistance([7560.7f]) == 7560.7f, "a single LOD culls out at its own distance");
        Check(T6WorldGeometry.LodCullOutDistance([300f, 900f, 0f]) == 900f, "the cull-out is the largest positive LOD distance");
        Check(T6WorldGeometry.LodCullOutDistance([0f, float.NaN]) == 0f && T6WorldGeometry.LodCullOutDistance([]) == 0f,
            "no positive LOD distance has no cull-out");
        // Skeletal LOD thresholds: entry i is the smallest size LOD i is drawn at, R * 2.118672 / dist[i]
        // (R_UpdateLodParms ramp), the last one being the cull-out (KJ01 lodCullOut).
        float[] single = T6ContentPlugin.LodScreenSizes(28.58f, [7560.7f]);
        Check(single.Length == 1 && Math.Abs(single[0] - 28.58f * 2.118672f / 7560.7f) < 1e-7f,
            "a single-LOD model's threshold is its cull-out size");
        float[] three = T6ContentPlugin.LodScreenSizes(50f, [500f, 1000f, 2000f]);
        Check(Math.Abs(three[0] - 50f * 2.118672f / 500f) < 1e-6f && Math.Abs(three[2] - 50f * 2.118672f / 2000f) < 1e-6f,
            "LOD i ends at its own lodInfo dist (not the previous one)");
        float[] unreachable = T6ContentPlugin.LodScreenSizes(50f, [1000f, 500f, 2000f]);
        Check(unreachable[1] < unreachable[0] && unreachable[1] > unreachable[2] && Math.Abs(unreachable[2] - 50f * 2.118672f / 2000f) < 1e-6f,
            "a LOD retail never selects keeps a strictly descending band");
    }

    static T6StaticMesh Mesh(bool lods)
    {
        var mesh = new T6StaticMesh { Name = "xmodel_a" };
        static void Triangle(List<T6Vertex> vertices, List<uint> indices, List<T6MeshSection> sections, string material, float size)
        {
            uint first = (uint)indices.Count, vertex = (uint)vertices.Count;
            vertices.Add(new(V(0, 0, 0), Vector3.UnitZ, new(0, 0)));
            vertices.Add(new(V(size, 0, 0), Vector3.UnitZ, new(1, 0)));
            vertices.Add(new(V(0, size, 0), Vector3.UnitZ, new(0, 1)));
            indices.AddRange([vertex, vertex + 1, vertex + 2]);
            sections.Add(new(first, 3, material));
        }
        Triangle(mesh.Vertices, mesh.Indices, mesh.Sections, "mat_a", 1f);
        if (!lods)
            return mesh;
        mesh.Distance = 30f;
        var lod1 = new T6StaticMeshLod { Distance = 90f };
        Triangle(lod1.Vertices, lod1.Indices, lod1.Sections, "mat_a", 1f);
        Triangle(lod1.Vertices, lod1.Indices, lod1.Sections, "mat_b", 1f);
        var lod2 = new T6StaticMeshLod { Distance = null };
        Triangle(lod2.Vertices, lod2.Indices, lod2.Sections, "mat_c", 1f);
        mesh.Lods.Add(lod1);
        mesh.Lods.Add(lod2);
        return mesh;
    }

    static void StaticMeshDocument()
    {
        using (JsonDocument plain = JsonDocument.Parse(T6ContentPlugin.WriteStaticMeshDocument(Mesh(false), "models/xmodel_a")))
        {
            JsonElement root = plain.RootElement;
            Check(root.GetProperty("version").GetInt32() == 1 && !root.TryGetProperty("lods", out _) &&
                  !root.TryGetProperty("distance", out _), "a single-LOD mesh stays SJ01 version 1 with no lods");
        }
        using JsonDocument document = JsonDocument.Parse(T6ContentPlugin.WriteStaticMeshDocument(Mesh(true), "models/xmodel_a"));
        JsonElement mesh = document.RootElement;
        Check(mesh.GetProperty("version").GetInt32() == 4, "a mesh with LODs is SJ01 version 4");
        Check(mesh.GetProperty("distance").GetSingle() == 30f, "LOD 0 carries lodInfo[0].dist");
        JsonElement lods = mesh.GetProperty("lods");
        Check(lods.GetArrayLength() == 2, "LODs 1 and 2 are listed");
        Check(lods[0].GetProperty("distance").GetSingle() == 90f && !lods[1].TryGetProperty("distance", out _),
            "LOD 1 carries its distance, LOD 2 (unusable distance) none");
        JsonElement slots = mesh.GetProperty("materialSlots");
        Check(slots.GetArrayLength() == 3, "material slots are the union over the LODs (a, b, c)");
        Check(lods[0].GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("materialSlot").GetInt32()).SequenceEqual(new[] { 0, 1 }),
            "LOD 1 sections index the shared list (a=0, b=1)");
        Check(lods[1].GetProperty("sections")[0].GetProperty("materialSlot").GetInt32() == 2, "LOD 2 section uses slot 2 (c)");
        Check(lods[0].GetProperty("vertices").GetArrayLength() == 6 && lods[1].GetProperty("indices").GetArrayLength() == 3,
            "each LOD carries its own vertices and indices");

        // A broken LOD ends the chain rather than failing the mesh.
        T6StaticMesh broken = Mesh(true);
        broken.Lods[0].Indices[0] = 99;
        Check(T6ContentPlugin.PublishableLods(broken, false).Count == 0, "an invalid LOD and the ones after it are dropped");
        using JsonDocument fallback = JsonDocument.Parse(T6ContentPlugin.WriteStaticMeshDocument(broken, "models/xmodel_a"));
        Check(fallback.RootElement.GetProperty("version").GetInt32() == 1 && !fallback.RootElement.TryGetProperty("lods", out _) &&
              !fallback.RootElement.TryGetProperty("distance", out _), "with every LOD dropped the document is the plain LOD 0 mesh");
    }

    // The WJ01 document of a world whose cells list surfaces: version 18, and the indices are the document's `surfaces`
    // indices, so an empty (dropped) surface leaves the list and renumbers the ones after it.
    static void WorldDocumentCellSurfaces()
    {
        var world = new T6World { MapName = "synthetic" };
        world.Vertices.Add(new(V(0, 0, 0), Vector3.UnitZ, new(0, 0)));
        world.Vertices.Add(new(V(1, 0, 0), Vector3.UnitZ, new(1, 0)));
        world.Vertices.Add(new(V(0, 1, 0), Vector3.UnitZ, new(0, 1)));
        world.Indices.AddRange([0u, 1u, 2u]);
        world.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        world.Surfaces.Add(new T6Surface(0, 0, "mat_world"));
        world.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        var origins = new T6WorldSurfaceOrigins([0, 1, 2], []);
        T6SourceVisibilityCell[] cells =
        [
            new(V(0, 0, 0), V(100, 100, 100), [], [], [0, 1, 2]),
            new(V(100, 0, 0), V(200, 100, 100), [], [], [2]),
        ];
        world.Visibility = T6WorldVisibilityExport.Map(cells, null, [], [], origins, out _);
        Check(world.Visibility is not null && T6ContentPlugin.CarriesCellSurfaces(world), "fixture with cell surfaces maps");

        byte[] bytes = T6ContentPlugin.WriteWorldDocument(world, "synthetic", 0, 0, 64UL << 20, out _);
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement root = document.RootElement;
        Check(root.GetProperty("version").GetInt32() == 18, "WJ01 version 18 with cell surfaces");
        Check(root.GetProperty("surfaces").GetArrayLength() == 2, "the empty surface is not written");
        JsonElement jsonCells = root.GetProperty("visibility").GetProperty("cells");
        Check(jsonCells[0].GetProperty("surfaces").EnumerateArray().Select(e => e.GetUInt32()).SequenceEqual(new uint[] { 0, 1 }),
            "cell 0 surfaces are written in the document's surface index space (the empty surface is dropped)");
        Check(jsonCells[1].GetProperty("surfaces").EnumerateArray().Select(e => e.GetUInt32()).SequenceEqual(new uint[] { 1 }),
            "cell 1 surface 2 is document surface 1");

        // Unknown membership writes no `surfaces` and keeps the lower version.
        var unknown = new T6World { MapName = "unknown" };
        unknown.Vertices.AddRange(world.Vertices);
        unknown.Indices.AddRange(world.Indices);
        unknown.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        unknown.Visibility = T6WorldVisibilityExport.Map(TwoCells(), null, [], SourceToInstance, out _);
        Check(!T6ContentPlugin.CarriesCellSurfaces(unknown), "cells with unknown surfaces do not need version 18");
    }

    static void WorldDocument()
    {
        var world = new T6World { MapName = "synthetic" };
        world.Vertices.Add(new(V(0, 0, 0), Vector3.UnitZ, new(0, 0)));
        world.Vertices.Add(new(V(1, 0, 0), Vector3.UnitZ, new(1, 0)));
        world.Vertices.Add(new(V(0, 1, 0), Vector3.UnitZ, new(0, 1)));
        world.Indices.AddRange([0u, 1u, 2u]);
        world.Surfaces.Add(new T6Surface(0, 3, "mat_world"));
        world.StaticMeshes["xmodel_a"] = Mesh(false);
        world.StaticMeshInstances.Add(new("xmodel_a", V(10, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f,
            SourceIndex: 0, CullDistance: 2500f, CastShadow: false, PlacedStatic: true));
        world.StaticMeshInstances.Add(new("xmodel_a", V(20, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f,
            SourceIndex: 2, PlacedStatic: true));
        world.Visibility = T6WorldVisibilityExport.Map(TwoCells(), [0b11u, 0b10u], [], SourceToInstance, out _);
        Check(world.Visibility is not null, "fixture visibility maps");

        byte[] bytes = T6ContentPlugin.WriteWorldDocument(world, "synthetic", 0, 0, 64UL << 20, out _);
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement root = document.RootElement;
        Check(root.GetProperty("version").GetInt32() == 10, "WJ01 version 10 with scene-render data");
        JsonElement instances = root.GetProperty("staticMeshInstances");
        Check(instances[0].GetProperty("mobility").GetString() == "Static" && instances[1].GetProperty("mobility").GetString() == "Static",
            "placed static models are mobility Static");
        Check(instances[0].GetProperty("cullDistance").GetSingle() == 2500f && !instances[1].TryGetProperty("cullDistance", out _),
            "cullDist is written when authored and absent otherwise");
        Check(!instances[0].GetProperty("castShadow").GetBoolean() && !instances[1].TryGetProperty("castShadow", out _),
            "castShadow is written only when false");
        Check(!instances[0].TryGetProperty("shadowCullDistance", out _), "no shadow cull distance is invented");
        JsonElement cells = root.GetProperty("visibility").GetProperty("cells");
        Check(cells.GetArrayLength() == 2, "two visibility cells");
        Check(cells[0].GetProperty("instances").EnumerateArray().Select(e => e.GetUInt32()).SequenceEqual(new uint[] { 0 }) &&
              cells[1].GetProperty("instances").EnumerateArray().Select(e => e.GetUInt32()).SequenceEqual(new uint[] { 1 }),
            "cell instance indices refer to the emitted StaticMeshInstances order");
        Check(cells[0].GetProperty("portals")[0].GetProperty("targetCell").GetUInt32() == 1 &&
              cells[0].GetProperty("portals")[0].GetProperty("vertices").GetArrayLength() == 4, "portal vertices and target cell");
        Check(cells[0].GetProperty("casterCells").GetArrayLength() == 2 && cells[1].GetProperty("casterCells").GetArrayLength() == 1,
            "caster cells");
        Check(!root.GetProperty("visibility").TryGetProperty("occluders", out _), "no occluders when none exist");

        // Without scene-render data the document keeps its previous version.
        var plain = new T6World { MapName = "plain" };
        plain.Vertices.AddRange(world.Vertices);
        plain.Indices.AddRange(world.Indices);
        plain.Surfaces.AddRange(world.Surfaces);
        Check(!T6ContentPlugin.CarriesSceneRenderData(plain), "a world with neither flags nor visibility carries no scene-render data");
    }
}
