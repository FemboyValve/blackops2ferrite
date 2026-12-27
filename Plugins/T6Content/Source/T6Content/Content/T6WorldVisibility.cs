using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>A portal polygon into another visibility cell, in world units.</summary>
public sealed record T6VisibilityPortal(Vector3[] Vertices, int TargetCell);

/// <summary>
/// One visibility cell: its bounds, the emitted static-mesh instances it contains (indices into
/// <see cref="T6World.StaticMeshInstances"/>), its portals, and the cells whose casters can shadow it (null: unknown).
/// <c>Surfaces</c> are the emitted world surfaces the cell's AABB tree draws (indices into
/// <see cref="T6World.Surfaces"/>: GfxSurfaces and the sections of baked static models); null means the surface
/// membership is unknown, which the engine reads as "never cell-culled" (fail open).
/// </summary>
public sealed record T6VisibilityCell(Vector3 Mins, Vector3 Maxs, uint[] Instances, T6VisibilityPortal[] Portals,
    uint[]? CasterCells, uint[]? Surfaces = null);

/// <summary>One node of the cell lookup tree. <c>Front</c> / <c>Back</c> are child node indices (&gt;= 0) or leaves:
/// a negative child is the cell <c>-child - 2</c>, and <see cref="T6VisibilityCellBsp.Outside"/> (-1) is outside every cell.</summary>
public readonly record struct T6VisibilityCellBspNode(int Plane, int Front, int Back);

/// <summary>
/// The BSP that maps a point to its visibility cell (retail <c>GfxWorld.dpvsPlanes</c>, <c>R_CellForPoint</c>). A plane is
/// (normal, distance) with the point in front when <c>dot(normal, point) - distance &gt; 0</c> (or the result is NaN);
/// a point on the plane takes the back child. Node 0 is the root.
/// </summary>
public sealed record T6VisibilityCellBsp(Vector4[] Planes, T6VisibilityCellBspNode[] Nodes)
{
    /// <summary>The leaf value for a point outside every cell.</summary>
    public const int Outside = -1;
}

/// <summary>
/// The map's static visibility mapped onto the emitted static-mesh instances. Occluders are 4-corner quads.
/// <c>CellBsp</c> is the optional exact camera-cell lookup (null: the consumer falls back to the cell bounds).
/// </summary>
public sealed record T6WorldVisibility(T6VisibilityCell[] Cells, Vector3[][]? Occluders, T6VisibilityCellBsp? CellBsp = null);

/// <summary>
/// One source cell as read from GfxWorld: <see cref="Models"/> are source static-model indices (smodelDrawInsts),
/// <see cref="Surfaces"/> source world-surface indices (dpvs.surfaces, the index space of the cell AABB tree's
/// sortedSurfIndex); null when the caller has no surface data.
/// </summary>
internal sealed record T6SourceVisibilityCell(Vector3 Mins, Vector3 Maxs, IReadOnlyList<int> Models,
    IReadOnlyList<T6SourceVisibilityPortal> Portals, IReadOnlyList<int>? Surfaces = null);

/// <summary>
/// Where the source geometry of a world landed in <see cref="T6World.Surfaces"/>. <see cref="GfxSurfaceToEmitted"/>
/// maps a source world-surface index to its emitted surface (-1: not emitted, e.g. NO_DRAW, sky, no triangles or a
/// brush-model surface); <see cref="StaticModelBaked"/> maps a source static-model index to the contiguous run of
/// emitted surfaces its baked sections occupy (Count 0: the model is an instance, or has no geometry).
/// </summary>
internal sealed record T6WorldSurfaceOrigins(int[] GfxSurfaceToEmitted, (int First, int Count)[] StaticModelBaked);

internal sealed record T6SourceVisibilityPortal(IReadOnlyList<Vector3> Vertices, int TargetCell);

/// <summary>
/// BO2 DPVS static visibility (GfxWorld cells, their AABB trees' static-model lists, portals, cellCasterBits and
/// occluders) onto the neutral world visibility block. <see cref="Read"/> is the only part that touches game memory;
/// <see cref="Map"/> is a pure function over plain data. Everything fails open: malformed or oversized data yields no
/// block (null) and a reason, never an exception that would fail the import.
/// </summary>
internal static class T6WorldVisibilityExport
{
    /// <summary>The neutral block takes at most this many cells.</summary>
    internal const int MaximumCells = 16384;
    const int MaximumOccluders = 65536;
    const int MaximumPortalVertices = 128;

    /// <summary>
    /// Read the loaded GfxWorld at <paramref name="gfxWorld"/>. Must run under the database read lock (the extractor
    /// holds it). Returns null with <paramref name="problem"/> set when the data cannot be used.
    /// </summary>
    internal static T6WorldVisibility? Read(LoadedZone zone, uint gfxWorld, IReadOnlyList<int> sourceToInstance,
        T6WorldSurfaceOrigins? origins, out string? problem)
    {
        try
        {
            XMemory memory = zone.Database.Memory;
            uint dpvs = gfxWorld + L.GfxWorld.dpvs;
            int cellCount = zone.I32(gfxWorld + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
            if (cellCount <= 0 || cellCount > MaximumCells)
            {
                problem = cellCount <= 0 ? "no static cells" : $"{cellCount} cells exceed {MaximumCells}";
                return null;
            }
            uint cells = zone.U32(gfxWorld + L.GfxWorld.cells);
            if (cells == 0)
            {
                problem = "GfxWorld.cells is null";
                return null;
            }
            uint modelCount = zone.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
            uint surfaceCount = zone.U32(gfxWorld + L.GfxWorld.surfaceCount);
            if (modelCount > int.MaxValue || surfaceCount > int.MaxValue)
            {
                problem = "static model or surface count out of range";
                return null;
            }

            var source = new List<T6SourceVisibilityCell>(cellCount);
            byte[] models = new byte[modelCount], surfaces = new byte[surfaceCount];
            for (int i = 0; i < cellCount; ++i)
            {
                uint cell = checked(cells + (uint)i * L.GfxCell.Size);
                Array.Clear(models);
                Array.Clear(surfaces);
                // R_AddCellStaticSurfacesInFrustum consumes the first root of the cell's tree; with no clip planes the
                // walk marks every static model of the cell (the same walk InspectDpvsCellResidency uses).
                uint tree = zone.U32(cell + L.GfxCell.aabbTree);
                if (tree != 0)
                    T6DpvsStaticVisibility.MarkTree(memory, dpvs, tree, [], models, surfaces);
                var members = new List<int>();
                for (int m = 0; m < models.Length; ++m)
                    if (models[m] != 0)
                        members.Add(m);
                // The same walk marks the world surfaces the cell draws (dpvs.sortedSurfIndex ranges of its tree).
                List<int>? surfaceMembers = null;
                if (origins is not null)
                {
                    surfaceMembers = [];
                    for (int m = 0; m < surfaces.Length; ++m)
                        if (surfaces[m] != 0)
                            surfaceMembers.Add(m);
                }

                int portalCount = zone.I32(cell + L.GfxCell.portalCount);
                uint portals = zone.U32(cell + L.GfxCell.portals);
                if (portalCount < 0 || (portalCount != 0 && portals == 0))
                {
                    problem = $"cell {i} has an invalid portal array";
                    return null;
                }
                var sourcePortals = new List<T6SourceVisibilityPortal>(portalCount);
                for (int p = 0; p < portalCount; ++p)
                {
                    uint portal = checked(portals + (uint)p * L.GfxPortal.Size);
                    int vertexCount = zone.U8(portal + L.GfxPortal.vertexCount);
                    uint vertices = zone.U32(portal + L.GfxPortal.vertices);
                    uint target = zone.U32(portal + L.GfxPortal.cell);
                    long offset = (long)target - cells;
                    if (vertexCount > MaximumPortalVertices || (vertexCount != 0 && vertices == 0) ||
                        offset < 0 || offset % L.GfxCell.Size != 0 || offset / L.GfxCell.Size >= cellCount)
                    {
                        problem = $"cell {i} portal {p} is malformed";
                        return null;
                    }
                    var winding = new Vector3[vertexCount];
                    for (int v = 0; v < vertexCount; ++v)
                        winding[v] = T6DpvsStaticVisibility.Vec3(memory, checked(vertices + (uint)v * 12));
                    sourcePortals.Add(new T6SourceVisibilityPortal(winding, (int)(offset / L.GfxCell.Size)));
                }
                source.Add(new T6SourceVisibilityCell(T6DpvsStaticVisibility.Vec3(memory, cell + L.GfxCell.mins),
                    T6DpvsStaticVisibility.Vec3(memory, cell + L.GfxCell.maxs), members, sourcePortals, surfaceMembers));
            }

            // cellCasterBits: cellCount rows of ((cellCount + 31) >> 5) words (Load_GfxWorld reads exactly that many).
            uint[]? casterBits = null;
            uint casterAddress = zone.U32(gfxWorld + L.GfxWorld.cellCasterBits);
            if (casterAddress != 0)
            {
                int words = checked(((cellCount + 31) >> 5) * cellCount);
                casterBits = new uint[words];
                for (int w = 0; w < words; ++w)
                    casterBits[w] = zone.U32(checked(casterAddress + (uint)w * 4));
            }

            // GfxWorld.occluders: Occluder { flags, name[16], points[4] }.
            // Retail R_SetupWorldSurfacesDpvs skips occluders without bit 0 set (flags & 1);
            // R_EnableOccluder / GScr_EnableOccluder toggles bit 0 by name at runtime.
            var occluders = new List<Vector3[]>();
            uint occluderCount = zone.U32(gfxWorld + L.GfxWorld.numOccluders);
            uint occluderAddress = zone.U32(gfxWorld + L.GfxWorld.occluders);
            if (occluderCount != 0 && (occluderAddress == 0 || occluderCount > MaximumOccluders))
            {
                occluders = [];
            }
            else
            {
                for (uint o = 0; o < occluderCount; ++o)
                {
                    uint occluder = checked(occluderAddress + o * L.Occluder.Size);
                    if (!IsOccluderActive(zone.U32(occluder + L.Occluder.flags)))
                        continue;
                    uint points = checked(occluder + L.Occluder.points);
                    var quad = new Vector3[4];
                    for (int c = 0; c < 4; ++c)
                        quad[c] = T6DpvsStaticVisibility.Vec3(memory, points + (uint)c * 12);
                    occluders.Add(quad);
                }
            }

            T6WorldVisibility? mapped = Map(source, casterBits, occluders, sourceToInstance, origins, out problem);
            if (mapped is null)
                return null;
            // The cell lookup tree is optional: a malformed one is skipped (the consumer then falls back to the cell
            // bounds) and never fails the block.
            return mapped with { CellBsp = ReadCellBsp(zone, gfxWorld, cellCount) };
        }
        catch (Exception error)
        {
            problem = $"{error.GetType().Name}: {error.Message}";
            return null;
        }
    }

    /// <summary>
    /// Read <c>GfxWorld.dpvsPlanes</c> (the <c>R_CellForPoint</c> tree) into the neutral cell lookup tree, or null when the
    /// world has none or it is malformed.
    /// </summary>
    static T6VisibilityCellBsp? ReadCellBsp(LoadedZone zone, uint gfxWorld, int cellCount)
    {
        try
        {
            XMemory memory = zone.Database.Memory;
            uint dpvsPlanes = gfxWorld + L.GfxWorld.dpvsPlanes;
            uint planeAddress = zone.U32(dpvsPlanes + L.GfxWorldDpvsPlanes.planes);
            uint nodeAddress = zone.U32(dpvsPlanes + L.GfxWorldDpvsPlanes.nodes);
            int planeCount = zone.I32(gfxWorld + L.GfxWorld.planeCount);
            int nodeCount = zone.I32(gfxWorld + L.GfxWorld.nodeCount);
            if (planeAddress == 0 || nodeAddress == 0 || planeCount <= 0 || nodeCount <= 0 ||
                nodeCount > MaximumCellBspEntries || planeCount > MaximumCellBspEntries)
                return null;
            var words = new ushort[nodeCount];
            for (int i = 0; i < words.Length; ++i)
                words[i] = memory.U16(checked(nodeAddress + (uint)i * 2));
            var planes = new Vector4[planeCount];
            for (int i = 0; i < planes.Length; ++i)
            {
                uint plane = checked(planeAddress + (uint)i * L.cplane_s.Size);
                planes[i] = new Vector4(T6DpvsStaticVisibility.Vec3(memory, plane + L.cplane_s.normal),
                    memory.F32(plane + L.cplane_s.dist));
            }
            return ConvertCellBsp(words, planes, cellCount, out _);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The cell lookup tree and plane array are bounded (the node words are 16-bit, the plane count is 32-bit).</summary>
    const int MaximumCellBspEntries = 1 << 20;

    /// <summary>
    /// The pure conversion of the retail packed cell tree. <paramref name="words"/> is <c>dpvsPlanes.nodes</c>: a word
    /// below <c>cellCount + 1</c> is a terminal (0: outside, else cell + 1); any other word is a node whose plane is
    /// <c>word - (cellCount + 1)</c>, followed by the word offset of its back child, with the front child at +2 words
    /// (<c>R_CellForPoint</c>). Returns null with <paramref name="problem"/> set when the tree is malformed (an index
    /// outside the arrays, a non-finite plane, a root that is a terminal): the consumer then fails open.
    /// </summary>
    internal static T6VisibilityCellBsp? ConvertCellBsp(ReadOnlySpan<ushort> words, ReadOnlySpan<Vector4> planes, int cellCount,
        out string? problem)
    {
        problem = null;
        int firstPlane = cellCount + 1;
        if (cellCount <= 0 || words.Length == 0 || planes.Length == 0)
        {
            problem = "no cell lookup tree";
            return null;
        }
        var ids = new Dictionary<int, int>();
        var nodes = new List<T6VisibilityCellBspNode>();
        var usedPlanes = new Dictionary<int, int>();
        var outputPlanes = new List<Vector4>();
        var work = new Stack<int>();
        ushort[] wordArray = words.ToArray(); // a local function cannot capture the ref-like span parameter

        // The child code of the word at <index>, or int.MinValue when the index leaves the array. A terminal is a leaf, a
        // node is its (new or already known) id.
        int Child(int index)
        {
            if ((uint)index >= (uint)wordArray.Length)
                return int.MinValue;
            int value = wordArray[index];
            if (value < firstPlane)
                return -2 - (value - 1); // word 0 -> Outside (-1), word cell + 1 -> -2 - cell
            if (ids.TryGetValue(index, out int known))
                return known;
            int id = nodes.Count;
            ids[index] = id;
            nodes.Add(default);
            work.Push(index);
            return id;
        }

        int root = Child(0);
        if (root < 0)
        {
            problem = "the cell tree root is a terminal";
            return null;
        }
        while (work.Count != 0)
        {
            int index = work.Pop();
            int plane = words[index] - firstPlane;
            if (plane >= planes.Length || index + 1 >= words.Length || words[index + 1] < 2)
            {
                problem = $"cell tree node word {index} names plane {plane} of {planes.Length} or a back offset below 2";
                return null;
            }
            Vector4 value = planes[plane];
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
            {
                problem = $"cell tree plane {plane} is not finite";
                return null;
            }
            if (!usedPlanes.TryGetValue(plane, out int outputPlane))
            {
                outputPlane = outputPlanes.Count;
                usedPlanes[plane] = outputPlane;
                outputPlanes.Add(value);
            }
            int front = Child(index + 2);
            int back = Child(index + words[index + 1]);
            if (front == int.MinValue || back == int.MinValue)
            {
                problem = $"cell tree node word {index} has a child outside the {words.Length} words";
                return null;
            }
            nodes[ids[index]] = new T6VisibilityCellBspNode(outputPlane, front, back);
        }
        return new T6VisibilityCellBsp(outputPlanes.ToArray(), nodes.ToArray());
    }

    /// <summary>
    /// The pure mapping. <paramref name="sourceToInstance"/> maps a source static-model index (smodelDrawInsts) to the
    /// emitted <see cref="T6World.StaticMeshInstances"/> index, or -1 for a model that is not emitted as an instance
    /// (baked into world geometry, or without geometry): those entries are dropped.
    /// <paramref name="casterBits"/> is the cellCasterBits matrix, row = the receiving cell, bit = a casting cell
    /// (null: no caster data; an all-zero matrix is no caster data either). Occluders that are not exactly four finite
    /// corners are dropped without dropping the cells; any malformed cell, portal or index drops the whole block.
    /// </summary>
    internal static T6WorldVisibility? Map(IReadOnlyList<T6SourceVisibilityCell> cells, uint[]? casterBits,
        IReadOnlyList<Vector3[]> occluders, IReadOnlyList<int> sourceToInstance, out string? problem) =>
        Map(cells, casterBits, occluders, sourceToInstance, null, out problem);

    /// <summary>
    /// <see cref="Map(IReadOnlyList{T6SourceVisibilityCell}, uint[], IReadOnlyList{Vector3[]}, IReadOnlyList{int}, out string)"/>
    /// that also maps each cell's source world surfaces and baked static models onto the emitted
    /// <see cref="T6World.Surfaces"/> through <paramref name="origins"/> (a surface or model the world did not emit is
    /// dropped). With null <paramref name="origins"/>, or a cell without source surfaces, the cell's
    /// <see cref="T6VisibilityCell.Surfaces"/> is null (membership unknown).
    /// </summary>
    internal static T6WorldVisibility? Map(IReadOnlyList<T6SourceVisibilityCell> cells, uint[]? casterBits,
        IReadOnlyList<Vector3[]> occluders, IReadOnlyList<int> sourceToInstance, T6WorldSurfaceOrigins? origins,
        out string? problem)
    {
        problem = null;
        int count = cells.Count;
        if (count == 0 || count > MaximumCells)
        {
            problem = count == 0 ? "no static cells" : $"{count} cells exceed {MaximumCells}";
            return null;
        }
        int wordsPerRow = (count + 31) >> 5;
        if (casterBits is not null && casterBits.Length != checked(wordsPerRow * count))
        {
            problem = $"cellCasterBits has {casterBits.Length} words, expected {wordsPerRow * count}";
            return null;
        }
        bool anyCaster = casterBits is not null && casterBits.Any(w => w != 0);

        var result = new T6VisibilityCell[count];
        for (int i = 0; i < count; ++i)
        {
            T6SourceVisibilityCell cell = cells[i];
            if (!Finite(cell.Mins) || !Finite(cell.Maxs) || cell.Mins.X > cell.Maxs.X || cell.Mins.Y > cell.Maxs.Y ||
                cell.Mins.Z > cell.Maxs.Z)
            {
                problem = $"cell {i} has invalid bounds";
                return null;
            }

            var instances = new SortedSet<uint>();
            foreach (int model in cell.Models)
            {
                if (model < 0 || model >= sourceToInstance.Count)
                {
                    problem = $"cell {i} lists static model {model} outside {sourceToInstance.Count}";
                    return null;
                }
                int instance = sourceToInstance[model];
                if (instance >= 0)
                    instances.Add((uint)instance);
            }

            uint[]? emittedSurfaces = null;
            if (origins is not null && cell.Surfaces is not null)
            {
                var emitted = new SortedSet<uint>();
                foreach (int surface in cell.Surfaces)
                {
                    if (surface < 0 || surface >= origins.GfxSurfaceToEmitted.Length)
                    {
                        problem = $"cell {i} lists world surface {surface} outside {origins.GfxSurfaceToEmitted.Length}";
                        return null;
                    }
                    int target = origins.GfxSurfaceToEmitted[surface];
                    if (target >= 0)
                        emitted.Add((uint)target);
                }
                // A baked static model is world geometry too: its emitted sections are drawn with the cell that lists it.
                foreach (int model in cell.Models)
                {
                    if (model >= origins.StaticModelBaked.Length)
                    {
                        problem = $"cell {i} lists static model {model} outside {origins.StaticModelBaked.Length}";
                        return null;
                    }
                    (int firstBaked, int bakedRun) = origins.StaticModelBaked[model];
                    for (int k = 0; k < bakedRun; ++k)
                        emitted.Add((uint)(firstBaked + k));
                }
                emittedSurfaces = emitted.ToArray();
            }

            var portals = new T6VisibilityPortal[cell.Portals.Count];
            for (int p = 0; p < portals.Length; ++p)
            {
                T6SourceVisibilityPortal portal = cell.Portals[p];
                if (portal.Vertices.Count < 3 || portal.TargetCell < 0 || portal.TargetCell >= count ||
                    !portal.Vertices.All(Finite))
                {
                    problem = $"cell {i} portal {p} is degenerate or leads outside the cells";
                    return null;
                }
                portals[p] = new T6VisibilityPortal(portal.Vertices.ToArray(), portal.TargetCell);
            }

            uint[]? casters = null;
            if (anyCaster)
            {
                var list = new List<uint>();
                for (int j = 0; j < count; ++j)
                    if ((casterBits![i * wordsPerRow + (j >> 5)] & (1u << (j & 31))) != 0)
                        list.Add((uint)j);
                casters = list.ToArray();
            }
            result[i] = new T6VisibilityCell(cell.Mins, cell.Maxs, instances.ToArray(), portals, casters, emittedSurfaces);
        }

        Vector3[][]? quads = null;
        if (occluders.Count != 0 && occluders.All(q => q.Length == 4 && q.All(Finite)))
            quads = occluders.Select(q => q.ToArray()).ToArray();
        return new T6WorldVisibility(result, quads);
    }

    /// <summary>The source-model to emitted-instance-index table for <paramref name="instances"/> (-1: not emitted).</summary>
    internal static int[] SourceToInstance(IReadOnlyList<T6StaticMeshInstance> instances, int sourceModelCount)
    {
        var table = new int[sourceModelCount];
        Array.Fill(table, -1);
        for (int i = 0; i < instances.Count; ++i)
        {
            int source = instances[i].SourceIndex;
            if (source >= 0 && source < sourceModelCount)
                table[source] = i;
        }
        return table;
    }

    /// <summary>Retail active bit on <c>Occluder.flags</c> (<c>(flags &amp; 1) != 0</c>).</summary>
    internal static bool IsOccluderActive(uint flags) => (flags & 1u) != 0u;

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
