using System.Numerics;
using System.Text.Json;

namespace T6.Content;

// WJ01/SJ01/MJ01/TJ01 writers. The field names and validity rules are those of Ferrite's converter
// (FerriteEngine/src/asset_content/ferrite_neutral_asset_converter.cpp convert_world/convert_static_mesh/
// convert_material/convert_texture) and the camelCase shape of Ferrite.WorldImportDocument and
// Ferrite.StaticMeshImportDocument (managed/Ferrite.Managed.Abstractions/WorldImport.cs; the instancing contract is
// docs/neutral_static_mesh_instancing.md). The documents are streamed with Utf8JsonWriter: a map's world is tens of
// MB of JSON.
public sealed partial class T6ContentPlugin
{
    /// <summary>T6 contents that block player movement: SOLID | GLASS | PLAYERCLIP (T6ExtractionSpec.md section 4).</summary>
    internal const uint T6PlayerSolidContents = 0x10011;

    internal sealed record WorldDocumentStats(int Surfaces, int EmptySurfacesSkipped, int CollisionTriangles,
        int CollisionHulls, int DegenerateTrianglesSkipped, int Entities, int EntitiesDropped,
        int StaticMeshInstances);

    /// <summary>
    /// A convex polygon's Newell normal length (twice its area): the converter rejects a hull face whose length is at
    /// most 1e-8, so faces this small are dropped.
    /// </summary>
    const double DegenerateFaceArea = 1e-6;

    static double NewellLength(Vector3[] polygon)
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

    /// <summary>
    /// The WJ01 version 3 collision metadata of a T6 surface: the engine object types T6SurfaceTypes maps its contents
    /// to, the raw contents as gameContents, the raw surface flags, and its surface type as physicalSurface.
    /// </summary>
    static void WriteCollisionMetadata(Utf8JsonWriter json, uint contents, uint surfaceFlags)
    {
        json.WriteNumber("contents", T6SurfaceTypes.EngineObjectTypes(contents));
        json.WriteNumber("gameContents", contents);
        json.WriteNumber("surfaceFlags", surfaceFlags);
        json.WriteNumber("physicalSurface", T6SurfaceTypes.PhysicalSurface(surfaceFlags));
    }

    /// <summary>
    /// The converter's model-bearing prop classes (is_model_prop_class): such an entity carrying a <c>model</c> key
    /// rejects the whole WJ01, since only <c>staticMeshInstances</c> author a Model binding. Never emitted as entities;
    /// static models are published as instances.
    /// </summary>
    internal static bool IsModelPropClass(string classname) =>
        classname.Equals("static_mesh_object", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("skeletal_mesh_object", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("physics_mesh_object", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("detail_mesh_object", StringComparison.OrdinalIgnoreCase) ||
        // Source-style names, still accepted from older source data.
        classname.Equals("static_prop", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("prop_static", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("prop_detail", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("physics_prop", StringComparison.OrdinalIgnoreCase) ||
        classname.Equals("dynamic_prop", StringComparison.OrdinalIgnoreCase) ||
        classname.StartsWith("prop_dynamic", StringComparison.OrdinalIgnoreCase) ||
        classname.StartsWith("prop_physics", StringComparison.OrdinalIgnoreCase);

    /// <param name="maximumBytes">Serialization stops with <see cref="InvalidDataException"/> past this size.</param>
    internal static byte[] WriteWorldDocument(T6World world, string logicalName, ulong inputByteCount,
        uint inputChecksum, ulong maximumBytes, out WorldDocumentStats stats,
        T6WorldProgramsMode worldProgramsMode = T6WorldProgramsMode.Converted) =>
        WriteWorldDocumentCore(world, logicalName, inputByteCount, inputChecksum, maximumBytes, null, out stats, worldProgramsMode);

    /// <summary>
    /// The same world as <see cref="WriteWorldDocument"/> in the neutral binary container
    /// (docs/ferrite_binary_capture_transport.md), with the same document version: the vertex stream, the index stream, the
    /// lightmap texels and per-vertex lightmap coordinates and the provider query blob are typed sections the
    /// metadata names by index; everything else stays in the metadata document. The engine converts both
    /// forms to the same WNP1 product.
    /// </summary>
    internal static byte[] WriteWorldContainer(T6World world, string logicalName, ulong inputByteCount,
        uint inputChecksum, ulong maximumBytes, out WorldDocumentStats stats,
        T6WorldProgramsMode worldProgramsMode = T6WorldProgramsMode.Converted)
    {
        var sections = new WorldBinarySections(new Ferrite.Managed.NeutralBinaryAssetLayout(FourCC.WJ01));
        byte[] metadata = WriteWorldDocumentCore(world, logicalName, inputByteCount, inputChecksum, maximumBytes, sections, out stats, worldProgramsMode);
        sections.Layout.SetMetadata(System.Text.Encoding.UTF8.GetString(metadata));
        if ((ulong)sections.Layout.TotalBytes > maximumBytes)
            throw new InvalidDataException($"the WJ01 container of '{logicalName}' exceeds {maximumBytes} bytes");
        var container = new byte[sections.Layout.TotalBytes];
        sections.Layout.Write(container);
        if (sections.Fills.Count >= 4)
            Parallel.ForEach(sections.Fills, fill => fill(container));
        else
            foreach (var fill in sections.Fills) fill(container);
        return container;
    }

    /// <summary>Bulk streams of a world container: section layout plus the writers that fill them.</summary>
    sealed class WorldBinarySections(Ferrite.Managed.NeutralBinaryAssetLayout layout)
    {
        public Ferrite.Managed.NeutralBinaryAssetLayout Layout { get; } = layout;
        public List<Action<byte[]>> Fills { get; } = [];
    }

    /// <summary>
    /// WJ01 version 24 <c>bakedLightmap</c>: atlas A (RGBA16F), atlas B (RGBA8) and the per-vertex coordinates as binary
    /// sections, plus one UV range per lightmapped surface in the written <c>surfaces</c> index space.
    /// </summary>
    static void WriteBakedLightmap(Utf8JsonWriter json, WorldBinarySections? binary, T6World world,
        T6LightmapAtlas lightmap, int vertexCount, int[] surfaceOutput)
    {
        if (binary is null)
            throw new InvalidDataException("the world lightmap needs the WJ01 binary container");
        long texels = (long)lightmap.Width * lightmap.Height;
        if (lightmap.Width <= 0 || lightmap.Height <= 0 || lightmap.Width > 8192 || lightmap.Height > 8192 ||
            lightmap.AtlasA.LongLength != texels * 8 || lightmap.AtlasB.LongLength != texels * 4)
            throw new InvalidDataException("world lightmap atlas has invalid dimensions or pixels");
        for (int i = 0; i < vertexCount; ++i)
        {
            T6Vertex vertex = world.Vertices[i];
            if (!float.IsFinite(vertex.LightmapCoord.X) || !float.IsFinite(vertex.LightmapCoord.Y) ||
                !float.IsFinite(vertex.LightmapWeight))
                throw new InvalidDataException($"world vertex {i} lightmap data is not finite");
        }
        json.WriteStartObject("bakedLightmap");
        json.WriteNumber("width", lightmap.Width);
        json.WriteNumber("height", lightmap.Height);
        json.WriteBoolean("sunVisibility", true);
        int atlasA = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt16, 4, texels);
        json.WriteNumber("atlasA", atlasA);
        binary.Fills.Add(container => lightmap.AtlasA.CopyTo(binary.Layout.SectionBytes(container, atlasA)));
        int atlasB = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt8, 4, texels);
        json.WriteNumber("atlasB", atlasB);
        binary.Fills.Add(container => lightmap.AtlasB.CopyTo(binary.Layout.SectionBytes(container, atlasB)));
        int lightVertices = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 3, vertexCount);
        json.WriteNumber("vertices", lightVertices);
        binary.Fills.Add(container =>
        {
            Span<float> output = binary.Layout.Section<float>(container, lightVertices);
            for (int i = 0; i < vertexCount; ++i)
            {
                T6Vertex vertex = world.Vertices[i];
                output[i * 3] = vertex.LightmapCoord.X;
                output[i * 3 + 1] = vertex.LightmapCoord.Y;
                output[i * 3 + 2] = vertex.LightmapWeight;
            }
        });
        json.WriteStartArray("surfaces");
        for (int source = 0; source < world.Surfaces.Count; ++source)
        {
            T6Surface surface = world.Surfaces[source];
            if (surfaceOutput[source] < 0)
                continue;
            float minU = float.MaxValue, minV = float.MaxValue, maxU = float.MinValue, maxV = float.MinValue;
            bool lit = false;
            for (uint i = 0; i < surface.IndexCount; ++i)
            {
                T6Vertex vertex = world.Vertices[(int)world.Indices[(int)(surface.FirstIndex + i)]];
                if (vertex.LightmapWeight <= 0f)
                    continue;
                lit = true;
                minU = Math.Min(minU, vertex.LightmapCoord.X);
                maxU = Math.Max(maxU, vertex.LightmapCoord.X);
                minV = Math.Min(minV, vertex.LightmapCoord.Y);
                maxV = Math.Max(maxV, vertex.LightmapCoord.Y);
            }
            if (!lit)
                continue;
            json.WriteStartObject();
            json.WriteNumber("surface", surfaceOutput[source]);
            json.WriteStartArray("uvMin");
            json.WriteNumberValue(minU);
            json.WriteNumberValue(minV);
            json.WriteEndArray();
            json.WriteStartArray("uvMax");
            json.WriteNumberValue(maxU);
            json.WriteNumberValue(maxV);
            json.WriteEndArray();
            json.WriteEndObject();
            FlushLarge(json);
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    static byte[] WriteWorldDocumentCore(T6World world, string logicalName, ulong inputByteCount,
        uint inputChecksum, ulong maximumBytes, WorldBinarySections? binary, out WorldDocumentStats stats,
        T6WorldProgramsMode worldProgramsMode = T6WorldProgramsMode.Converted)
    {
        ArgumentNullException.ThrowIfNull(world);
        bool originalPrograms = worldProgramsMode == T6WorldProgramsMode.Original;
        IReadOnlyList<T6StaticMeshInstance> emittedInstances = originalPrograms
            ? (world.Sky is { } sky
                ? world.StaticMeshInstances.Where(i => i.Mesh == sky.Model).ToArray()
                : Array.Empty<T6StaticMeshInstance>())
            : world.StaticMeshInstances;
        int vertexCount = originalPrograms ? 4 : world.Vertices.Count;
        // Version 21: the published lights are explicit lights and the surfaces / instances name theirs. Every named
        // light must be a published one (the importer rejects an unknown id), so the writer rejects it first.
        bool explicitLights = originalPrograms
            ? emittedInstances.Any(i => i.PrimaryLight != 0)
            : CarriesPrimaryLight(world);
        if (explicitLights)
            ValidatePrimaryLights(world);
        using var stream = new BoundedStream(maximumBytes, $"the WJ01 document of '{logicalName}' ({vertexCount} vertices, " +
            $"{(originalPrograms ? 3 : world.Indices.Count)} indices, {world.Collision.Count} collision triangles, " +
            $"{emittedInstances.Count} static mesh instances)");
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            // Version 24 adds `bakedLightmap`, the retail lightmaps as a LIT1-compatible, non-directional baked lightmap.
            // Version 7 adds the provider query data ("t6.clipmap").
            // Version 10 adds instance scene-render data (mobility, cull distance, shadow flag) and the static
            // visibility block; a deferred world carries no instances, so it stays at 9.
            // Version 11 adds the primary lights (`lights`, T6WorldLights); a world without one keeps its version.
            // Version 14 adds light attenuation / shadowMaxDrawDistance (CarriesLightAttenuation).
            // Version 15 adds spot superellipse cone (CarriesLightCone).
            // Version 17 adds spot light cookie (CarriesLightCookie).
            // Version 18 adds the visibility cells' world `surfaces` (CarriesCellSurfaces).
            // Version 19 adds the visibility `cellBsp`, the exact camera-cell lookup tree (CarriesCellBsp).
            // Version 20 adds the per-surface `cullDistance` of baked static models (CarriesSurfaceCullDistance).
            // Version 21 adds the explicit light assignment (G8): `lights[].assignment`, `surfaces[].primaryLight` and
            // `staticMeshInstances[].primaryLight` (CarriesPrimaryLight).
            // Version 22 adds the world `directionalLight`, the retail sun (CarriesDirectionalLight, G-B14e).
            // Version 13 adds `staticMeshInstances[].lighting`, each placement's retail model lighting
            // (CarriesInstanceLighting, G-B14j).
            int documentVersion = originalPrograms
                ? (CarriesDirectionalLight(world) ? 22 : explicitLights ? 21 : 20)
                : (world.LightmapAtlas is not null ? 24 : CarriesDirectionalLight(world) ? 22 : explicitLights ? 21 : CarriesSurfaceCullDistance(world) ? 20 : CarriesCellBsp(world) ? 19 : CarriesCellSurfaces(world) ? 18 : CarriesLightCookie(world) ? 17 : CarriesLightCone(world) ? 15 : CarriesLightAttenuation(world) ? 14 : CarriesInstanceLighting(world) ? 13 : world.Lights.Count != 0 ? 11 : world.DeferredStaticPlacements ? 9 :
                    CarriesSceneRenderData(world) ? 10 : world.ClipMapQueryData is not null ? 7 :
                    4);
            json.WriteNumber("version", documentVersion);
            json.WriteString("logicalName", logicalName);
            json.WriteNumber("inputByteCount", inputByteCount);
            json.WriteNumber("inputChecksum", inputChecksum);

            if (world.DeferredStaticPlacements)
            {
                var catalog = world.PlacementCatalog ?? throw new InvalidDataException("Deferred world has no catalogue");
                if (catalog.Generation <= 0) throw new InvalidDataException("Invalid catalogue generation");
                json.WriteStartObject("staticPlacementCatalog");
                json.WriteNumber("sourceGeneration", catalog.Generation);
                json.WriteStartArray("placements");
                for (int i = 0; i < catalog.Placements.Count; ++i)
                {
                    var row = catalog.Placements[i];
                    if (row.SourceIndex != i || !float.IsFinite(row.Scale))
                        throw new InvalidDataException("Invalid catalogue source index or scale");
                    json.WriteStartObject();
                    json.WriteNumber("sourceIndex", row.SourceIndex);
                    json.WriteString("model", StaticMeshIdentity(row.Model));
                    void Vector(string name, IReadOnlyList<float> values)
                    {
                        if (values.Count != 3 || values.Any(v => !float.IsFinite(v)))
                            throw new InvalidDataException($"Invalid catalogue {name}");
                        json.WriteStartArray(name);
                        foreach (float value in values) json.WriteNumberValue(value);
                        json.WriteEndArray();
                    }
                    Vector("origin", row.Origin); Vector("axis0", row.Axis0);
                    Vector("axis1", row.Axis1); Vector("axis2", row.Axis2);
                    json.WriteNumber("scale", row.Scale);
                    json.WriteBoolean("sourceDefault", row.InitialDependency.IsDefault);
                    json.WriteEndObject(); FlushLarge(json);
                }
                json.WriteEndArray();
                json.WriteStartArray("surfaceIndices");
                foreach (int index in catalog.SurfaceIndices) json.WriteNumberValue(index);
                json.WriteEndArray();
                json.WriteStartArray("cells");
                foreach (var cell in catalog.CellMembership)
                {
                    json.WriteStartObject(); json.WriteNumber("cellIndex", cell.CellIndex);
                    json.WriteStartArray("placementIndices");
                    foreach (int index in cell.PlacementIndices) json.WriteNumberValue(index);
                    json.WriteEndArray(); json.WriteStartArray("surfaceIndices");
                    foreach (int index in cell.SurfaceIndices) json.WriteNumberValue(index);
                    json.WriteEndArray(); json.WriteEndObject(); FlushLarge(json);
                }
                json.WriteEndArray(); json.WriteEndObject();
            }

            int surfaces = 0, emptySurfaces = 0;
            int[] surfaceOutput;
            if (originalPrograms)
            {
                // Original retail shader mode: BSP surfaces are drawn by T6MaterialPrograms and static models by
                // T6WorldStaticModelPrograms. Preserve full world bounds across [worldMin, worldMax] and emit a single
                // culled zero-area degenerate triangle at worldMin so WJ01 satisfies the non-empty surfaces invariant.
                Vector3 worldMin = Vector3.Zero, worldMax = Vector3.Zero;
                if (world.Vertices.Count != 0)
                {
                    worldMin = new Vector3(float.MaxValue);
                    worldMax = new Vector3(float.MinValue);
                    for (int i = 0; i < world.Vertices.Count; ++i)
                    {
                        Vector3 p = world.Vertices[i].Position;
                        if (!Finite(p))
                            throw new InvalidDataException($"world vertex {i} is not finite");
                        worldMin = Vector3.Min(worldMin, p);
                        worldMax = Vector3.Max(worldMax, p);
                    }
                }

                T6Vertex[] minimalVertices =
                [
                    new(worldMin, Vector3.UnitZ, Vector2.Zero),
                    new(worldMin, Vector3.UnitZ, Vector2.Zero),
                    new(worldMin, Vector3.UnitZ, Vector2.Zero),
                    new(worldMax, Vector3.UnitZ, Vector2.Zero),
                ];
                uint[] minimalIndices = [0u, 1u, 2u];

                if (binary is not null)
                {
                    int vertexSection = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 8, minimalVertices.Length);
                    int indexSection = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt32, 1, minimalIndices.Length);
                    json.WriteNumber("vertices", vertexSection);
                    json.WriteNumber("indices", indexSection);
                    binary.Fills.Add(container =>
                    {
                        Span<float> vertices = binary.Layout.Section<float>(container, vertexSection);
                        for (int i = 0; i < minimalVertices.Length; ++i)
                        {
                            T6Vertex v = minimalVertices[i];
                            Span<float> element = vertices.Slice(i * 8, 8);
                            element[0] = v.Position.X; element[1] = v.Position.Y; element[2] = v.Position.Z;
                            element[3] = v.Normal.X; element[4] = v.Normal.Y; element[5] = v.Normal.Z;
                            element[6] = v.TexCoord.X; element[7] = v.TexCoord.Y;
                        }
                        Span<uint> indices = binary.Layout.Section<uint>(container, indexSection);
                        for (int i = 0; i < minimalIndices.Length; ++i) indices[i] = minimalIndices[i];
                    });
                }
                else
                {
                    json.WriteStartArray("vertices");
                    for (int i = 0; i < minimalVertices.Length; ++i)
                    {
                        T6Vertex v = minimalVertices[i];
                        json.WriteStartArray();
                        WriteExactFloat(json, v.Position.X);
                        WriteExactFloat(json, v.Position.Y);
                        WriteExactFloat(json, v.Position.Z);
                        WriteExactFloat(json, v.Normal.X);
                        WriteExactFloat(json, v.Normal.Y);
                        WriteExactFloat(json, v.Normal.Z);
                        WriteExactFloat(json, v.TexCoord.X);
                        WriteExactFloat(json, v.TexCoord.Y);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();

                    json.WriteStartArray("indices");
                    for (int i = 0; i < minimalIndices.Length; ++i)
                        json.WriteNumberValue(minimalIndices[i]);
                    json.WriteEndArray();
                }

                surfaceOutput = [];
                json.WriteStartArray("surfaces");
                json.WriteStartObject();
                json.WriteNumber("firstIndex", 0);
                json.WriteNumber("indexCount", 3);
                json.WriteString("material", CollisionMaterialIdentity);
                json.WriteNumber("cullDistance", 0.001f);
                json.WriteEndObject();
                surfaces = 1;
                json.WriteEndArray();
            }
            else
            {
                for (int i = 0; i < vertexCount; ++i)
                {
                    T6Vertex v = world.Vertices[i];
                    if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) ||
                        !float.IsFinite(v.TexCoord.Y))
                        throw new InvalidDataException($"world vertex {i} is not finite");
                }
                foreach (uint index in world.Indices)
                    if (index >= (uint)vertexCount)
                        throw new InvalidDataException($"world index {index} is out of range ({vertexCount} vertices)");
                if (binary is not null)
                {
                    int vertexSection = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 8, vertexCount);
                    int indexSection = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt32, 1, world.Indices.Count);
                    json.WriteNumber("vertices", vertexSection);
                    json.WriteNumber("indices", indexSection);
                    binary.Fills.Add(container =>
                    {
                        Span<float> vertices = binary.Layout.Section<float>(container, vertexSection);
                        for (int i = 0; i < vertexCount; ++i)
                        {
                            T6Vertex v = world.Vertices[i];
                            Span<float> element = vertices.Slice(i * 8, 8);
                            element[0] = v.Position.X; element[1] = v.Position.Y; element[2] = v.Position.Z;
                            element[3] = v.Normal.X; element[4] = v.Normal.Y; element[5] = v.Normal.Z;
                            element[6] = v.TexCoord.X; element[7] = v.TexCoord.Y;
                        }
                        Span<uint> indices = binary.Layout.Section<uint>(container, indexSection);
                        for (int i = 0; i < world.Indices.Count; ++i) indices[i] = world.Indices[i];
                    });
                }
                else
                {
                json.WriteStartArray("vertices");
                for (int i = 0; i < vertexCount; ++i)
                {
                    T6Vertex v = world.Vertices[i];
                    json.WriteStartArray();
                    WriteExactFloat(json, v.Position.X);
                    WriteExactFloat(json, v.Position.Y);
                    WriteExactFloat(json, v.Position.Z);
                    WriteExactFloat(json, v.Normal.X);
                    WriteExactFloat(json, v.Normal.Y);
                    WriteExactFloat(json, v.Normal.Z);
                    WriteExactFloat(json, v.TexCoord.X);
                    WriteExactFloat(json, v.TexCoord.Y);
                    json.WriteEndArray();
                    FlushLarge(json);
                }
                json.WriteEndArray();

                json.WriteStartArray("indices");
                foreach (uint index in world.Indices)
                {
                    json.WriteNumberValue(index);
                    FlushLarge(json);
                }
                json.WriteEndArray();
                }

                // Surfaces keep the extractor's order and IW index order (winding passes through unchanged).
                // surfaceOutput maps a T6World.Surfaces index to its WJ01 `surfaces` index (-1: dropped as empty), which
                // is the index space of the visibility cells' `surfaces`.
                surfaceOutput = new int[world.Surfaces.Count];
                json.WriteStartArray("surfaces");
                foreach (T6Surface surface in world.Surfaces)
                {
                    int surfaceSource = surfaces + emptySurfaces;
                    if ((ulong)surface.FirstIndex + surface.IndexCount > (ulong)world.Indices.Count ||
                        surface.IndexCount % 3 != 0)
                        throw new InvalidDataException(
                            $"surface [{surface.FirstIndex}, +{surface.IndexCount}) of '{surface.Material}' is not a triangle range");
                    if (surface.IndexCount == 0)
                    {
                        surfaceOutput[surfaceSource] = -1;
                        ++emptySurfaces;
                        continue;
                    }
                    surfaceOutput[surfaceSource] = surfaces;
                    json.WriteStartObject();
                    json.WriteNumber("firstIndex", surface.FirstIndex);
                    json.WriteNumber("indexCount", surface.IndexCount);
                    json.WriteString("material", MaterialIdentity(surface.Material));
                    if (surface.CullDistance > 0f)
                    {
                        if (!float.IsFinite(surface.CullDistance))
                            throw new InvalidDataException($"surface of '{surface.Material}' has a non-finite cull distance");
                        json.WriteNumber("cullDistance", surface.CullDistance);
                    }
                    if (surface.PrimaryLight != 0)
                        json.WriteNumber("primaryLight", surface.PrimaryLight);
                    json.WriteEndObject();
                    ++surfaces;
                }
                json.WriteEndArray();
                if (surfaces == 0)
                    throw new InvalidDataException("the world has no drawable surface (WJ01 requires at least one)");

                if (world.LightmapAtlas is { } lightmap)
                    WriteBakedLightmap(json, binary, world, lightmap, vertexCount, surfaceOutput);
            }

            // Collision (T6ExtractionSpec.md section 4): every contents class, each surface with its engine object
            // types, its raw T6 contents (gameContents), surface flags and surface type. The physical surfaces are
            // retail surface types 1..31 (T6SurfaceTypes.PhysicalSurfaceNames). A degenerate triangle or hull face
            // would reject the whole document.
            json.WriteStartArray("physicalSurfaces");
            foreach (string name in T6SurfaceTypes.PhysicalSurfaceNames)
                json.WriteStringValue(name);
            json.WriteEndArray();

            T6QueryGeometry.Prepared collisionSet = T6QueryGeometry.Prepare(world);
            int collision = collisionSet.Triangles.Count, degenerate = collisionSet.DegenerateSkipped;
            json.WriteStartArray("collisionTriangles");
            foreach (T6QueryGeometry.Triangle triangle in collisionSet.Triangles)
            {
                json.WriteStartObject();
                json.WriteStartArray("points");
                WritePoint(json, triangle.A);
                WritePoint(json, triangle.B);
                WritePoint(json, triangle.C);
                json.WriteEndArray();
                json.WriteString("material", CollisionMaterialIdentity);
                WriteCollisionMetadata(json, triangle.Contents, triangle.SurfaceFlags);
                // Provider-defined source IDs and edge bits survive neutral WJ01/COL7 cooking.
                // The engine stores them opaquely; BO2 interprets edge bits as CM walkability.
                if (triangle.SourcePartition >= 0)
                {
                    json.WriteNumber("sourceGroup", triangle.SourcePartition);
                    json.WriteNumber("sourcePrimitive", triangle.SourceTriangle);
                    // Generic WJ01 edges are A-B, B-C, C-A. Retail CM stores B-C, C-A, A-B.
                    json.WriteNumber("edgeFlags", T6WorldCollision.GenericEdgeFlags(triangle.EdgeWalkableMask));
                }
                json.WriteEndObject();
                FlushLarge(json);
            }
            json.WriteEndArray();
            json.WriteBoolean("renderCollision", false);

            var hulls = collisionSet.Hulls;
            json.WriteStartArray("collisionHulls");
            foreach (T6CollisionHull hull in hulls)
            {
                json.WriteStartObject();
                json.WriteStartArray("points");
                foreach (Vector3 point in hull.Points)
                {
                    if (!Finite(point))
                        throw new InvalidDataException($"collision hull of brush {hull.Brush} is not finite");
                    WritePoint(json, point);
                }
                json.WriteEndArray();
                json.WriteString("material", CollisionMaterialIdentity);
                WriteCollisionMetadata(json, hull.Contents, hull.SurfaceFlags);
                json.WriteStartArray("faces");
                foreach (T6CollisionHullFace face in hull.Faces)
                {
                    json.WriteStartObject();
                    json.WriteStartArray("points");
                    foreach (Vector3 point in face.Points)
                        WritePoint(json, point);
                    json.WriteEndArray();
                    json.WriteNumber("surfaceFlags", face.SurfaceFlags);
                    json.WriteNumber("physicalSurface", T6SurfaceTypes.PhysicalSurface(face.SurfaceFlags));
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
                FlushLarge(json);
            }
            json.WriteEndArray();

            // Exact source-format convex planes are query data, separate from Ferrite's physics hull cook.
            // The engine preserves these generically; T6 gameplay applies CM trace semantics to them.
            if (world.ClipMapQueryData is { } clipMapData)
            {
                json.WriteStartArray("providerQueryData");
                json.WriteStartObject();
                json.WriteString("key", T6ClipMapBlob.Key);
                json.WriteNumber("formatVersion", T6ClipMapBlob.FormatVersion);
                if (binary is not null)
                {
                    int blob = binary.Layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt8, 1, clipMapData.Length);
                    json.WriteNumber("data", blob);
                    binary.Fills.Add(container => clipMapData.CopyTo(binary.Layout.SectionBytes(container, blob)));
                }
                else
                    json.WriteBase64String("data", clipMapData);
                json.WriteEndObject();
                json.WriteEndArray();
                FlushLarge(json);
            }

            json.WriteStartArray("collisionQueryBrushes");
            foreach (T6CmBrush brush in world.CmBrushes)
            {
                json.WriteStartObject();
                json.WritePropertyName("boundsMin");
                WritePoint(json, brush.Mins);
                json.WritePropertyName("boundsMax");
                WritePoint(json, brush.Maxs);
                json.WriteNumber("contents", T6SurfaceTypes.EngineObjectTypes(brush.Contents));
                json.WriteNumber("gameContents", brush.Contents);
                json.WriteNumber("sourcePrimitive", brush.Brush);
                json.WriteStartArray("planes");
                foreach (T6CmBrushPlane plane in brush.AxialPlanes.Concat(brush.SidePlanes))
                {
                    if (!Finite(plane.Normal) || !float.IsFinite(plane.Distance))
                        throw new InvalidDataException($"CM plane of brush {brush.Brush} is not finite");
                    json.WriteStartObject();
                    json.WritePropertyName("normal");
                    WritePoint(json, plane.Normal);
                    json.WriteNumber("distance", plane.Distance);
                    json.WriteNumber("gameContents", plane.ContentsFlags);
                    json.WriteNumber("surfaceFlags", plane.SurfaceFlags);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
                FlushLarge(json);
            }
            json.WriteEndArray();

            int entities = 0, dropped = 0;
            bool hasWorldspawn = world.Entities.Any(e => e.GetValueOrDefault("classname") == "worldspawn");
            json.WriteStartArray("entities");
            if (!hasWorldspawn)
            {
                json.WriteStartObject();
                json.WriteString("classname", "worldspawn");
                json.WriteString("level_name", logicalName);
                json.WriteEndObject();
            }
            foreach (var entity in world.Entities)
            {
                string classname = entity.GetValueOrDefault("classname") ?? "";
                if (classname.Length == 0 || (entity.ContainsKey("model") && IsModelPropClass(classname)))
                {
                    ++dropped;
                    continue;
                }
                json.WriteStartObject();
                foreach (var (key, value) in entity)
                    json.WriteString(key, value);
                if (classname == "worldspawn" && !entity.ContainsKey("level_name"))
                    json.WriteString("level_name", logicalName);
                json.WriteEndObject();
                ++entities;
            }
            json.WriteEndArray();

            // Static models: each placement of a shared mesh. Collision stays with the clipMap (static models do not
            // collide with player movement, T6ExtractionSpec.md section 3), so every instance is collision false.
            int instances = 0;
            if (emittedInstances.Count != 0)
            {
                json.WriteStartArray("staticMeshInstances");
                foreach (T6StaticMeshInstance instance in emittedInstances)
                {
                    if (!world.StaticMeshes.ContainsKey(instance.Mesh))
                        throw new InvalidDataException($"a static mesh instance places '{instance.Mesh}', which has no extracted mesh");
                    if (!Finite(instance.Origin) || !Finite(instance.Forward) || !Finite(instance.Left) ||
                        !Finite(instance.Up) || !float.IsFinite(instance.Scale))
                        throw new InvalidDataException($"static mesh instance {instances} of '{instance.Mesh}' is not finite");
                    json.WriteStartObject();
                    json.WriteString("mesh", StaticMeshIdentity(instance.Mesh));
                    json.WritePropertyName("origin");
                    WritePoint(json, instance.Origin);
                    json.WriteStartArray("axes");
                    WritePoint(json, instance.Forward);
                    WritePoint(json, instance.Left);
                    WritePoint(json, instance.Up);
                    json.WriteEndArray();
                    json.WriteNumber("scale", instance.Scale);
                    json.WriteBoolean("collision", false);
                    WriteInstanceSceneRenderData(json, instance);
                    WriteInstanceLighting(json, instance);
                    json.WriteEndObject();
                    ++instances;
                    FlushLarge(json);
                }
                json.WriteEndArray();
            }
            if (!originalPrograms && world.Visibility is { } visibility && !world.DeferredStaticPlacements)
                WriteVisibility(json, visibility, world.StaticMeshInstances.Count, surfaceOutput);
            if (world.Lights.Count != 0)
                WriteLights(json, world.Lights, explicitLights);
            if (CarriesDirectionalLight(world))
                WriteDirectionalLight(json, world.Sun!);
            json.WriteEndObject();
            stats = new(surfaces, emptySurfaces, collision, hulls.Count, degenerate, entities, dropped, instances);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// A float whose JSON token keeps its exact value: Utf8JsonWriter writes negative zero as the integer token
    /// "-0", which a JSON reader takes as integer zero, so it is written as "-0.0" (the binary container stores
    /// the float itself; both forms then convert to identical bytes).
    /// </summary>
    /// <summary>
    /// WJ01 version 11 <c>lights</c> (docs/managed_world_lights.md "World record lights"): one record per published
    /// primary light, in primary light index order, stableId = the index. Colour is the retail diffuseColor in
    /// linear radiance (intensity 1, unitless: the engine applies pre-exposure like the lightmap's radiance).
    /// <paramref name="explicitAssignment"/> (version 21) marks every light <c>"assignment": "explicit"</c>: retail lights
    /// each surface with ONE primary light (GfxSurface.primaryLightIndex), so a primary light reaches only the surfaces,
    /// static models and (through the light grid) entities that name it, never every primitive in range.
    /// </summary>
    static bool CarriesLightAttenuation(T6World world) =>
        world.Lights.Any(l => l.Exponent > 0 || l.Attenuation is not null || (l.CastShadows && l.CullDist > 0));

    static bool CarriesLightCone(T6World world) =>
        world.Lights.Any(l => l.Spot && l.Cone is not null);

    static bool CarriesLightCookie(T6World world) =>
        world.Lights.Any(l => l.Spot && l.Cookie is not null);

    static void WriteLights(Utf8JsonWriter json, IReadOnlyList<T6WorldLight> lights, bool explicitAssignment)
    {
        void Vector(string name, System.Numerics.Vector3 v)
        {
            json.WriteStartArray(name);
            WriteExactFloat(json, v.X); WriteExactFloat(json, v.Y); WriteExactFloat(json, v.Z);
            json.WriteEndArray();
        }
        void Pair(string name, float a, float b)
        {
            json.WriteStartArray(name);
            WriteExactFloat(json, a); WriteExactFloat(json, b);
            json.WriteEndArray();
        }
        var ids = new HashSet<int>();
        json.WriteStartArray("lights");
        foreach (T6WorldLight light in lights)
        {
            if (light.StableId <= 0 || !ids.Add(light.StableId))
                throw new InvalidDataException($"world light stable id {light.StableId} is not a unique positive index");
            json.WriteStartObject();
            json.WriteString("kind", light.Spot ? "spot" : "point");
            Vector("position", light.Position);
            if (light.Spot)
                Vector("direction", light.Direction);
            Vector("color", light.Color);
            json.WriteNumber("intensity", 1);
            json.WriteString("units", "unitless");
            json.WriteNumber("attenuationRadius", light.Radius);
            if (light.Spot)
            {
                json.WriteNumber("innerConeAngle", light.InnerConeAngle);
                json.WriteNumber("outerConeAngle", light.OuterConeAngle);
            }
            json.WriteString("mobility", light.Movable ? "movable" : "stationary");
            json.WriteBoolean("castShadows", light.CastShadows);
            if (light.CastShadows)
            {
                json.WriteNumber("shadowResolution", light.ShadowResolution);
                if (light.CullDist > 0)
                    json.WriteNumber("shadowMaxDrawDistance", light.CullDist);
            }
            if (light.Exponent > 0)
            {
                json.WriteStartObject("attenuation");
                json.WriteString("model", "exponent");
                json.WriteString("distance", light.Spot ? "spotAxis" : "radial");
                json.WritePropertyName("falloffExponent");
                WriteExactFloat(json, Math.Clamp((float)light.Exponent, 1f, 64f));
                json.WriteEndObject();
            }
            else if (light.Attenuation is { } atten)
            {
                json.WriteStartObject("attenuation");
                json.WriteString("model", "windowed");
                json.WriteString("distance", atten.SpotAxis ? "spotAxis" : "radial");
                json.WritePropertyName("inverseSquareScale");
                WriteExactFloat(json, atten.InverseSquareScale);
                Pair("fadeIn", atten.FadeInStart, atten.FadeInEnd);
                Pair("fadeOut", atten.FadeOutStart, atten.FadeOutEnd);
                json.WriteEndObject();
            }
            if (light.Spot && light.Cone is { } cone)
            {
                json.WriteStartObject("cone");
                json.WriteString("shape", "superellipse");
                json.WritePropertyName("innerWidth"); WriteExactFloat(json, cone.InnerWidth);
                json.WritePropertyName("outerWidth"); WriteExactFloat(json, cone.OuterWidth);
                json.WritePropertyName("innerHeight"); WriteExactFloat(json, cone.InnerHeight);
                json.WritePropertyName("outerHeight"); WriteExactFloat(json, cone.OuterHeight);
                json.WritePropertyName("roundness"); WriteExactFloat(json, cone.Roundness);
                json.WriteEndObject();
            }
            if (light.Spot && light.Cookie is { } cookie)
            {
                json.WriteStartObject("cookie");
                json.WriteString("texture", cookie.Texture);
                Pair("scale", cookie.Scale.X, cookie.Scale.Y);
                Pair("shear", cookie.Shear.X, cookie.Shear.Y);
                Pair("offset", cookie.Offset.X, cookie.Offset.Y);
                Pair("scrollRate", cookie.ScrollRate.X, cookie.ScrollRate.Y);
                Pair("rotationPivot", cookie.RotationPivot.X, cookie.RotationPivot.Y);
                json.WritePropertyName("rotation"); WriteExactFloat(json, cookie.Rotation);
                json.WritePropertyName("rotationRate"); WriteExactFloat(json, cookie.RotationRate);
                json.WriteEndObject();
            }
            json.WriteNumber("stableId", light.StableId);
            if (explicitAssignment)
                json.WriteString("assignment", "explicit");
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    static void WriteExactFloat(Utf8JsonWriter json, float value)
    {
        if (value == 0f && float.IsNegative(value)) json.WriteRawValue("-0.0", skipInputValidation: true);
        else json.WriteNumberValue(value);
    }

    /// <summary>
    /// Whether the world document carries the version 22 <c>directionalLight</c>: the world has a retail sun that retail
    /// takes as authored (<see cref="T6WorldSun.Unsupported"/> null).
    /// </summary>
    internal static bool CarriesDirectionalLight(T6World world) => world.Sun is { Unsupported: null };

    /// <summary>
    /// WJ01 version 22 <c>directionalLight</c> (docs/world_directional_light.md; G-E19 / G-B14e): the retail sun GfxLight
    /// R_InterpretSunLightParseParamsIntoLights (008a8a20) builds from GfxWorld.sunParse.initWorldSun. <c>direction</c> is
    /// GfxLight.dir (from the scene toward the sun, the lit programs' sunPosition), <c>radiance</c> is diffuseColor.rgb =
    /// sunCd.rgb * sunCd.w (the lit programs' sunDiffuse, code constant 0x2a, linear radiance in the lightmap's units),
    /// <c>ambient</c> 0 (GfxWorldSun.ambientColor is no lit-program term: the lightmap carries the ambient),
    /// <c>castShadows</c> and <c>csm</c> true (retail draws sun shadows with its cascaded sun shadow map; sm_enable and
    /// sm_sunEnable are runtime dvars, not world data). The world is then lit by this sun alone (no engine fallback sun).
    /// </summary>
    static void WriteDirectionalLight(Utf8JsonWriter json, T6WorldSun sun)
    {
        Vector3 direction = sun.Direction, radiance = sun.Radiance;
        if (!Finite(direction) || !Finite(radiance) || direction.LengthSquared() <= 1e-12f)
            throw new InvalidDataException($"world sun direction {direction} / radiance {radiance} is not a valid directional light");
        if (radiance.X < 0 || radiance.Y < 0 || radiance.Z < 0)
            throw new InvalidDataException($"world sun radiance {radiance} is negative");
        json.WriteStartObject("directionalLight");
        json.WriteStartArray("direction");
        WriteExactFloat(json, direction.X); WriteExactFloat(json, direction.Y); WriteExactFloat(json, direction.Z);
        json.WriteEndArray();
        json.WriteStartArray("radiance");
        WriteExactFloat(json, radiance.X); WriteExactFloat(json, radiance.Y); WriteExactFloat(json, radiance.Z);
        json.WriteEndArray();
        json.WriteNumber("ambient", 0);
        json.WriteBoolean("castShadows", true);
        json.WriteBoolean("csm", true);
        json.WriteEndObject();
    }

    /// <summary>Whether the eager world document carries version 10 scene-render data.</summary>
    internal static bool CarriesSceneRenderData(T6World world) =>
        !world.DeferredStaticPlacements && (world.Visibility is not null ||
            world.StaticMeshInstances.Any(i => i.PlacedStatic || i.CullDistance > 0f || i.CastShadow is not null));

    /// <summary>
    /// The version 10 per-instance fields. A placed static model is mobility Static; a cull distance is written only
    /// when authored (more than zero, in world units, the unit of the origin) and castShadow only when it is false.
    /// No shadow cull distance exists in the source, so it is left for the engine to fill in.
    /// </summary>
    static void WriteInstanceSceneRenderData(Utf8JsonWriter json, T6StaticMeshInstance instance)
    {
        if (instance.PlacedStatic)
            json.WriteString("mobility", "Static");
        if (instance.CullDistance > 0f)
        {
            if (!float.IsFinite(instance.CullDistance))
                throw new InvalidDataException($"static mesh instance of '{instance.Mesh}' has a non-finite cull distance");
            json.WriteNumber("cullDistance", instance.CullDistance);
        }
        if (instance.CastShadow == false)
            json.WriteBoolean("castShadow", false);
        if (instance.PrimaryLight != 0)
            json.WriteNumber("primaryLight", instance.PrimaryLight);
    }

    /// <summary>Whether the eager world document carries version 13 <c>staticMeshInstances[].lighting</c> (G-B14j).</summary>
    internal static bool CarriesInstanceLighting(T6World world) =>
        !world.DeferredStaticPlacements && world.StaticMeshInstances.Any(i => i.Lighting is not null);

    /// <summary>
    /// WJ01 version 13 <c>staticMeshInstances[].lighting</c> (G-E8a, docs/neutral_static_mesh_instancing.md "Per-instance
    /// lighting"; the members of neutral_workspace_world.inc neutral_world_instance and Ferrite.WorldImportInstanceLighting):
    /// the placement's retail model lighting (<see cref="T6InstanceLighting"/>, T6LightGrid.SampleStaticModel) in exactly the
    /// shape the skeletal SetDirectionalLighting payload has: 64 RGBA8 <c>texels</c>, <c>primaryLightVisibility</c>, the
    /// probe cube as its TextureCube identity (<see cref="TextureIdentity"/>, the identity the dynamic models publish and
    /// LoadZone indexes every cube image under), six <c>sphericalHarmonics</c> rows and the sun. Floats are written exactly
    /// (WriteExactFloat). The engine applies it in place of its own model lighting (world.cpp project_captured_props).
    /// </summary>
    static void WriteInstanceLighting(Utf8JsonWriter json, T6StaticMeshInstance instance)
    {
        if (instance.Lighting is not { } lighting)
            return;
        if (lighting.Texels is not { Length: 64 } || lighting.SphericalHarmonics is not { Length: 6 })
            throw new InvalidDataException($"the lighting of a static mesh instance of '{instance.Mesh}' needs 64 texels and 6 SH rows");
        if (!float.IsFinite(lighting.PrimaryLightVisibility) || lighting.PrimaryLightVisibility < 0f || lighting.PrimaryLightVisibility > 1f)
            throw new InvalidDataException($"static mesh instance of '{instance.Mesh}': primary light visibility {lighting.PrimaryLightVisibility} is outside [0, 1]");
        if (!Finite(lighting.SunDirection) || !Finite(lighting.SunRadiance) ||
            lighting.SphericalHarmonics.Any(row => !float.IsFinite(row.X) || !float.IsFinite(row.Y) || !float.IsFinite(row.Z) || !float.IsFinite(row.W)))
            throw new InvalidDataException($"the lighting of a static mesh instance of '{instance.Mesh}' is not finite");
        json.WriteStartObject("lighting");
        json.WriteStartArray("texels");
        foreach (uint texel in lighting.Texels)
            json.WriteNumberValue(texel);
        json.WriteEndArray();
        json.WritePropertyName("primaryLightVisibility");
        WriteExactFloat(json, lighting.PrimaryLightVisibility);
        if (lighting.ReflectionCubeImage is { } cube)
            json.WriteString("reflectionCube", TextureIdentity(cube));
        json.WriteStartArray("sphericalHarmonics");
        foreach (Vector4 row in lighting.SphericalHarmonics)
        {
            json.WriteStartArray();
            WriteExactFloat(json, row.X); WriteExactFloat(json, row.Y); WriteExactFloat(json, row.Z); WriteExactFloat(json, row.W);
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.WriteStartArray("sunDirection");
        WriteExactFloat(json, lighting.SunDirection.X); WriteExactFloat(json, lighting.SunDirection.Y); WriteExactFloat(json, lighting.SunDirection.Z);
        json.WriteEndArray();
        json.WriteStartArray("sunRadiance");
        WriteExactFloat(json, lighting.SunRadiance.X); WriteExactFloat(json, lighting.SunRadiance.Y); WriteExactFloat(json, lighting.SunRadiance.Z);
        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>
    /// Whether the eager or deferred world document carries version 21 explicit light assignment: at least one drawn
    /// surface or static-mesh instance names a primary light (T6PrimaryLightAssignment already mapped the sun, the
    /// "no light" slot and every omitted light to 0). A world where nothing names a light keeps its lower version and its
    /// lights stay grid lights, exactly the pre-G8 document.
    /// </summary>
    internal static bool CarriesPrimaryLight(T6World world) =>
        world.Surfaces.Any(s => s.PrimaryLight != 0 && s.IndexCount != 0) ||
        world.StaticMeshInstances.Any(i => i.PrimaryLight != 0);

    /// <summary>Every surface / instance <c>primaryLight</c> must be the stable id of a published light.</summary>
    static void ValidatePrimaryLights(T6World world)
    {
        var ids = world.Lights.Select(light => (uint)light.StableId).ToHashSet();
        for (int i = 0; i < world.Surfaces.Count; ++i)
            if (world.Surfaces[i].PrimaryLight != 0 && !ids.Contains(world.Surfaces[i].PrimaryLight))
                throw new InvalidDataException(
                    $"surface {i} of '{world.Surfaces[i].Material}' names primary light {world.Surfaces[i].PrimaryLight}, which is not a published light");
        for (int i = 0; i < world.StaticMeshInstances.Count; ++i)
            if (world.StaticMeshInstances[i].PrimaryLight != 0 && !ids.Contains(world.StaticMeshInstances[i].PrimaryLight))
                throw new InvalidDataException(
                    $"static mesh instance {i} of '{world.StaticMeshInstances[i].Mesh}' names primary light {world.StaticMeshInstances[i].PrimaryLight}, which is not a published light");
    }

    /// <summary>Whether the eager world document carries version 18 cell surfaces (visibility cells with world surface membership).</summary>
    internal static bool CarriesCellSurfaces(T6World world) =>
        !world.DeferredStaticPlacements && world.Visibility is { } visibility &&
        visibility.Cells.Any(cell => cell.Surfaces is not null);

    /// <summary>
    /// Whether the eager world document carries version 20 surface <c>cullDistance</c> (a baked static-model section
    /// with a retail draw distance). Written only for a surface that has one, so a world without any keeps its version.
    /// </summary>
    internal static bool CarriesSurfaceCullDistance(T6World world) =>
        !world.DeferredStaticPlacements && world.Surfaces.Any(s => s.CullDistance > 0f && s.IndexCount != 0);

    /// <summary>Whether the eager world document carries version 19 <c>cellBsp</c> (the cell lookup tree of the visibility block).</summary>
    internal static bool CarriesCellBsp(T6World world) =>
        !world.DeferredStaticPlacements && world.Visibility is { CellBsp: not null };

    /// <summary>
    /// The visibility block. <paramref name="surfaceOutput"/> maps a <see cref="T6World.Surfaces"/> index to its WJ01
    /// <c>surfaces</c> index (-1: the surface is dropped as empty and leaves its cells' lists).
    /// </summary>
    static void WriteVisibility(Utf8JsonWriter json, T6WorldVisibility visibility, int instanceCount,
        IReadOnlyList<int> surfaceOutput)
    {
        json.WriteStartObject("visibility");
        json.WriteStartArray("cells");
        foreach (T6VisibilityCell cell in visibility.Cells)
        {
            json.WriteStartObject();
            json.WritePropertyName("boundsMin");
            WritePoint(json, cell.Mins);
            json.WritePropertyName("boundsMax");
            WritePoint(json, cell.Maxs);
            json.WriteStartArray("instances");
            foreach (uint instance in cell.Instances)
            {
                if (instance >= (uint)instanceCount)
                    throw new InvalidDataException($"visibility cell lists instance {instance} outside {instanceCount}");
                json.WriteNumberValue(instance);
            }
            json.WriteEndArray();
            if (cell.Surfaces is { } cellSurfaces)
            {
                json.WriteStartArray("surfaces");
                foreach (uint surface in cellSurfaces)
                {
                    if (surface >= (uint)surfaceOutput.Count)
                        throw new InvalidDataException($"visibility cell lists surface {surface} outside {surfaceOutput.Count}");
                    int output = surfaceOutput[(int)surface];
                    if (output >= 0)
                        json.WriteNumberValue(output);
                }
                json.WriteEndArray();
            }
            if (cell.Portals.Length != 0)
            {
                json.WriteStartArray("portals");
                foreach (T6VisibilityPortal portal in cell.Portals)
                {
                    json.WriteStartObject();
                    json.WriteStartArray("vertices");
                    foreach (Vector3 vertex in portal.Vertices)
                        WritePoint(json, vertex);
                    json.WriteEndArray();
                    json.WriteNumber("targetCell", portal.TargetCell);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            if (cell.CasterCells is { } casters)
            {
                json.WriteStartArray("casterCells");
                foreach (uint caster in casters)
                    json.WriteNumberValue(caster);
                json.WriteEndArray();
            }
            json.WriteEndObject();
            FlushLarge(json);
        }
        json.WriteEndArray();
        if (visibility.Occluders is { Length: > 0 } occluders)
        {
            json.WriteStartArray("occluders");
            foreach (Vector3[] quad in occluders)
            {
                json.WriteStartObject();
                json.WriteStartArray("corners");
                foreach (Vector3 corner in quad)
                    WritePoint(json, corner);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        if (visibility.CellBsp is { } bsp)
        {
            // The retail R_CellForPoint tree: planes are [nx, ny, nz, distance] (a point is in front when
            // dot(n, p) - distance > 0), nodes are [plane, front, back] with a child >= 0 a node and a child < 0 the
            // cell -child - 2 (-1: outside every cell).
            json.WriteStartObject("cellBsp");
            json.WriteStartArray("planes");
            foreach (Vector4 plane in bsp.Planes)
            {
                json.WriteStartArray();
                json.WriteNumberValue(plane.X);
                json.WriteNumberValue(plane.Y);
                json.WriteNumberValue(plane.Z);
                json.WriteNumberValue(plane.W);
                json.WriteEndArray();
            }
            json.WriteEndArray();
            json.WriteStartArray("nodes");
            foreach (T6VisibilityCellBspNode node in bsp.Nodes)
            {
                json.WriteStartArray();
                json.WriteNumberValue(node.Plane);
                json.WriteNumberValue(node.Front);
                json.WriteNumberValue(node.Back);
                json.WriteEndArray();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        json.WriteEndObject();
    }

    /// <summary>SJ01 section and material-slot bound (convert_static_mesh; MDL0 kMaxMeshes / kMaxMaterials).</summary>
    internal const int MaximumStaticMeshSections = 4096;

    /// <summary>
    /// The SJ01 document of a static mesh: model-space vertices, one section per drawn XSurface with its material's
    /// slot, the distinct materials as slots in first-use order, and no collision (static models do not collide with
    /// player movement). Meshes whose vertices carry a retail colour other than opaque white are published as
    /// version 2 with <c>vertexColors</c> (one [R, G, B, A] 0..255 per vertex, <c>convert_static_mesh</c>'s
    /// <c>FColorVertexBuffer</c>). Authored tangent meshes use version 3 with a float4 <c>tangents</c>
    /// stream, retaining the raw DecN4 components and renderer handedness. Legacy meshes without tangents
    /// retain versions 1/2; all-white meshes omit the colour stream.
    /// </summary>
    /// <param name="path">The Model identity the runtime requested (SJ01 <c>path</c> must equal it).</param>
    internal static byte[] WriteStaticMeshDocument(T6StaticMesh mesh, string path)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Sections.Count is 0 or > MaximumStaticMeshSections)
            throw new InvalidDataException(
                $"static mesh '{mesh.Name}' has {mesh.Sections.Count} sections (SJ01 takes 1 to {MaximumStaticMeshSections})");
        bool coloured = mesh.Vertices.Any(v => v.HasColor);
        bool tangentStream = ValidateStaticTangents(mesh);
        List<T6StaticMeshLod> lods = PublishableLods(mesh, tangentStream);
        var slots = new List<string>();
        var slotOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // One material slot list for the whole document: the union over every LOD's sections, first use first.
        foreach (T6MeshSection section in mesh.Sections.Concat(lods.SelectMany(l => l.Sections)))
        {
            if (slotOf.TryAdd(section.Material, slots.Count))
                slots.Add(MaterialIdentity(section.Material));
        }
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", lods.Count != 0 ? 4 : tangentStream ? 3 : coloured ? 2 : 1);
            json.WriteString("path", path);
            if (lods.Count != 0 && mesh.Distance is { } distance0)
                json.WriteNumber("distance", distance0);
            json.WriteStartArray("vertices");
            for (int i = 0; i < mesh.Vertices.Count; ++i)
            {
                T6Vertex v = mesh.Vertices[i];
                if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) ||
                    !float.IsFinite(v.TexCoord.Y))
                    throw new InvalidDataException($"static mesh '{mesh.Name}' vertex {i} is not finite");
                json.WriteStartArray();
                WriteExactFloat(json, v.Position.X);
                WriteExactFloat(json, v.Position.Y);
                WriteExactFloat(json, v.Position.Z);
                WriteExactFloat(json, v.Normal.X);
                WriteExactFloat(json, v.Normal.Y);
                WriteExactFloat(json, v.Normal.Z);
                WriteExactFloat(json, v.TexCoord.X);
                WriteExactFloat(json, v.TexCoord.Y);
                json.WriteEndArray();
                FlushLarge(json);
            }
            json.WriteEndArray();
            if (coloured)
            {
                json.WriteStartArray("vertexColors");
                for (int i = 0; i < mesh.Vertices.Count; ++i)
                {
                    T6Vertex v = mesh.Vertices[i];
                    json.WriteStartArray();
                    json.WriteNumberValue(v.R);
                    json.WriteNumberValue(v.G);
                    json.WriteNumberValue(v.B);
                    json.WriteNumberValue(v.A);
                    json.WriteEndArray();
                    FlushLarge(json);
                }
                json.WriteEndArray();
            }
            if (tangentStream)
            {
                json.WriteStartArray("tangents");
                foreach (T6Vertex v in mesh.Vertices)
                {
                    json.WriteStartArray();
                    json.WriteNumberValue(v.Tangent.X); json.WriteNumberValue(v.Tangent.Y);
                    json.WriteNumberValue(v.Tangent.Z); json.WriteNumberValue(v.Tangent.W);
                    json.WriteEndArray();
                    FlushLarge(json);
                }
                json.WriteEndArray();
            }
            json.WriteStartArray("indices");
            WriteNeutralTriangleIndices(json, mesh.Indices, mesh.Vertices.Count, $"static mesh '{mesh.Name}'");
            json.WriteEndArray();
            json.WriteStartArray("sections");
            foreach (T6MeshSection section in mesh.Sections)
            {
                if (section.IndexCount == 0 || section.IndexCount % 3 != 0 ||
                    (ulong)section.FirstIndex + section.IndexCount > (ulong)mesh.Indices.Count)
                    throw new InvalidDataException(
                        $"static mesh '{mesh.Name}' section [{section.FirstIndex}, +{section.IndexCount}) is not a triangle range");
                json.WriteStartObject();
                json.WriteNumber("firstIndex", section.FirstIndex);
                json.WriteNumber("indexCount", section.IndexCount);
                json.WriteNumber("materialSlot", slotOf[section.Material]);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("materialSlots");
            foreach (string slot in slots)
                json.WriteStringValue(slot);
            json.WriteEndArray();
            if (lods.Count != 0)
            {
                json.WriteStartArray("lods");
                foreach (T6StaticMeshLod lod in lods)
                {
                    json.WriteStartObject();
                    if (lod.Distance is { } lodDistance)
                        json.WriteNumber("distance", lodDistance);
                    json.WriteStartArray("vertices");
                    foreach (T6Vertex v in lod.Vertices)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(v.Position.X); json.WriteNumberValue(v.Position.Y); json.WriteNumberValue(v.Position.Z);
                        json.WriteNumberValue(v.Normal.X); json.WriteNumberValue(v.Normal.Y); json.WriteNumberValue(v.Normal.Z);
                        json.WriteNumberValue(v.TexCoord.X); json.WriteNumberValue(v.TexCoord.Y);
                        json.WriteEndArray();
                        FlushLarge(json);
                    }
                    json.WriteEndArray();
                    if (tangentStream)
                    {
                        json.WriteStartArray("tangents");
                        foreach (T6Vertex v in lod.Vertices)
                        {
                            json.WriteStartArray();
                            json.WriteNumberValue(v.Tangent.X); json.WriteNumberValue(v.Tangent.Y);
                            json.WriteNumberValue(v.Tangent.Z); json.WriteNumberValue(v.Tangent.W);
                            json.WriteEndArray();
                            FlushLarge(json);
                        }
                        json.WriteEndArray();
                    }
                    json.WriteStartArray("indices");
                    WriteNeutralTriangleIndices(json, lod.Indices, lod.Vertices.Count, $"static mesh '{mesh.Name}'");
                    json.WriteEndArray();
                    json.WriteStartArray("sections");
                    foreach (T6MeshSection section in lod.Sections)
                    {
                        json.WriteStartObject();
                        json.WriteNumber("firstIndex", section.FirstIndex);
                        json.WriteNumber("indexCount", section.IndexCount);
                        json.WriteNumber("materialSlot", slotOf[section.Material]);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            json.WriteBoolean("renderCollision", false);
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>
    /// The same static mesh as <see cref="WriteStaticMeshDocument"/> in the neutral binary container
    /// (docs/ferrite_binary_capture_transport.md): the document without its bulk arrays is the metadata, and
    /// <c>vertices</c> (float32 x 8: position, normal, texture coordinate), <c>vertexColors</c> (uint8 x 4, only for a
    /// tinted mesh) and <c>indices</c> (uint32) are typed sections the metadata names by index. The engine's
    /// converter reads both forms with the same code after the element decode, so the product is the same model.
    /// </summary>
    internal static byte[] WriteStaticMeshContainer(T6StaticMesh mesh, string path)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Sections.Count is 0 or > MaximumStaticMeshSections)
            throw new InvalidDataException(
                $"static mesh '{mesh.Name}' has {mesh.Sections.Count} sections (SJ01 takes 1 to {MaximumStaticMeshSections})");
        bool coloured = mesh.Vertices.Any(v => v.HasColor);
        bool tangentStream = ValidateStaticTangents(mesh);
        List<T6StaticMeshLod> lods = PublishableLods(mesh, tangentStream);
        var slots = new List<string>();
        var slotOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // One material slot list for the whole document: the union over every LOD's sections, first use first.
        foreach (T6MeshSection section in mesh.Sections.Concat(lods.SelectMany(l => l.Sections)))
        {
            if (slotOf.TryAdd(section.Material, slots.Count))
                slots.Add(MaterialIdentity(section.Material));
        }
        var layout = new Ferrite.Managed.NeutralBinaryAssetLayout(FourCC.SJ01);
        int vertexSection = layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 8, mesh.Vertices.Count);
        int colourSection = coloured ? layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt8, 4, mesh.Vertices.Count) : -1;
        int tangentSection = tangentStream ? layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 4, mesh.Vertices.Count) : -1;
        int indexSection = layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt32, 1, mesh.Indices.Count);
        // Each additional LOD: its own vertex, optional tangent and index sections, named by the lod metadata.
        var lodSections = new List<(int Vertex, int Tangent, int Index)>();
        foreach (T6StaticMeshLod lod in lods)
        {
            int lodVertex = layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 8, lod.Vertices.Count);
            int lodTangent = tangentStream ? layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.Float32, 4, lod.Vertices.Count) : -1;
            int lodIndex = layout.AddSection(Ferrite.Managed.NeutralBinaryElementFormat.UInt32, 1, lod.Indices.Count);
            lodSections.Add((lodVertex, lodTangent, lodIndex));
        }
        using (var stream = new MemoryStream())
        {
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("version", lods.Count != 0 ? 4 : tangentStream ? 3 : coloured ? 2 : 1);
                json.WriteString("path", path);
                if (lods.Count != 0 && mesh.Distance is { } distance0)
                    json.WriteNumber("distance", distance0);
                json.WriteNumber("vertices", vertexSection);
                if (coloured)
                    json.WriteNumber("vertexColors", colourSection);
                if (tangentStream)
                    json.WriteNumber("tangents", tangentSection);
                json.WriteNumber("indices", indexSection);
                json.WriteStartArray("sections");
                foreach (T6MeshSection section in mesh.Sections)
                {
                    if (section.IndexCount == 0 || section.IndexCount % 3 != 0 ||
                        (ulong)section.FirstIndex + section.IndexCount > (ulong)mesh.Indices.Count)
                        throw new InvalidDataException(
                            $"static mesh '{mesh.Name}' section [{section.FirstIndex}, +{section.IndexCount}) is not a triangle range");
                    json.WriteStartObject();
                    json.WriteNumber("firstIndex", section.FirstIndex);
                    json.WriteNumber("indexCount", section.IndexCount);
                    json.WriteNumber("materialSlot", slotOf[section.Material]);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteStartArray("materialSlots");
                foreach (string slot in slots)
                    json.WriteStringValue(slot);
                json.WriteEndArray();
                if (lods.Count != 0)
                {
                    json.WriteStartArray("lods");
                    for (int l = 0; l < lods.Count; ++l)
                    {
                        json.WriteStartObject();
                        if (lods[l].Distance is { } lodDistance)
                            json.WriteNumber("distance", lodDistance);
                        json.WriteNumber("vertices", lodSections[l].Vertex);
                        if (tangentStream)
                            json.WriteNumber("tangents", lodSections[l].Tangent);
                        json.WriteNumber("indices", lodSections[l].Index);
                        json.WriteStartArray("sections");
                        foreach (T6MeshSection section in lods[l].Sections)
                        {
                            json.WriteStartObject();
                            json.WriteNumber("firstIndex", section.FirstIndex);
                            json.WriteNumber("indexCount", section.IndexCount);
                            json.WriteNumber("materialSlot", slotOf[section.Material]);
                            json.WriteEndObject();
                        }
                        json.WriteEndArray();
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                }
                json.WriteBoolean("renderCollision", false);
                json.WriteEndObject();
            }
            layout.SetMetadata(System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length));
        }
        var container = new byte[layout.TotalBytes];
        layout.Write(container);
        Span<float> vertices = layout.Section<float>(container, vertexSection);
        Span<float> tangents = tangentStream ? layout.Section<float>(container, tangentSection) : default;
        Span<byte> colours = coloured ? layout.SectionBytes(container, colourSection) : default;
        for (int i = 0; i < mesh.Vertices.Count; ++i)
        {
            T6Vertex v = mesh.Vertices[i];
            if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) ||
                !float.IsFinite(v.TexCoord.Y))
                throw new InvalidDataException($"static mesh '{mesh.Name}' vertex {i} is not finite");
            Span<float> element = vertices.Slice(i * 8, 8);
            element[0] = v.Position.X; element[1] = v.Position.Y; element[2] = v.Position.Z;
            element[3] = v.Normal.X; element[4] = v.Normal.Y; element[5] = v.Normal.Z;
            element[6] = v.TexCoord.X; element[7] = v.TexCoord.Y;
            if (tangentStream)
            {
                Span<float> tangent = tangents.Slice(i * 4, 4);
                tangent[0] = v.Tangent.X; tangent[1] = v.Tangent.Y;
                tangent[2] = v.Tangent.Z; tangent[3] = v.Tangent.W;
            }
            if (coloured)
            {
                colours[i * 4] = v.R; colours[i * 4 + 1] = v.G; colours[i * 4 + 2] = v.B; colours[i * 4 + 3] = v.A;
            }
        }
        Span<uint> indices = layout.Section<uint>(container, indexSection);
        WriteNeutralTriangleIndices(indices, mesh.Indices, mesh.Vertices.Count, $"static mesh '{mesh.Name}'");
        for (int l = 0; l < lods.Count; ++l)
        {
            T6StaticMeshLod lod = lods[l];
            Span<float> lodVertices = layout.Section<float>(container, lodSections[l].Vertex);
            Span<float> lodTangents = tangentStream ? layout.Section<float>(container, lodSections[l].Tangent) : default;
            for (int i = 0; i < lod.Vertices.Count; ++i)
            {
                T6Vertex v = lod.Vertices[i];
                Span<float> element = lodVertices.Slice(i * 8, 8);
                element[0] = v.Position.X; element[1] = v.Position.Y; element[2] = v.Position.Z;
                element[3] = v.Normal.X; element[4] = v.Normal.Y; element[5] = v.Normal.Z;
                element[6] = v.TexCoord.X; element[7] = v.TexCoord.Y;
                if (tangentStream)
                {
                    Span<float> tangent = lodTangents.Slice(i * 4, 4);
                    tangent[0] = v.Tangent.X; tangent[1] = v.Tangent.Y;
                    tangent[2] = v.Tangent.Z; tangent[3] = v.Tangent.W;
                }
            }
            Span<uint> lodIndices = layout.Section<uint>(container, lodSections[l].Index);
            WriteNeutralTriangleIndices(lodIndices, lod.Indices, lod.Vertices.Count, $"static mesh '{mesh.Name}'");
        }
        return container;
    }

    // T6 XSurface.triIndices are authored clockwise (D3D11 FrontCounterClockwise = 0, s_cullTable[2] = BACK),
    // while Ferrite's neutral SJ01/KJ01 and MeshRuntimeDesc index streams expect counter-clockwise front faces
    // (gltf_model_geometry.hpp place_primitive swaps corners 1 and 2 to Ferrite's clockwise runtime winding).
    static void WriteNeutralTriangleIndices(Utf8JsonWriter json, IReadOnlyList<uint> indices, int vertexCount, string label)
    {
        if (indices.Count % 3 != 0)
            throw new InvalidDataException($"{label} index count {indices.Count} is not a multiple of 3");
        for (int i = 0; i < indices.Count; i += 3)
        {
            uint i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            if (i0 >= (uint)vertexCount || i1 >= (uint)vertexCount || i2 >= (uint)vertexCount)
                throw new InvalidDataException($"{label} index is out of range ({vertexCount} vertices)");
            json.WriteNumberValue(i0);
            json.WriteNumberValue(i2);
            json.WriteNumberValue(i1);
        }
    }

    static void WriteNeutralTriangleIndices(Span<uint> destination, IReadOnlyList<uint> indices, int vertexCount, string label)
    {
        if (indices.Count % 3 != 0)
            throw new InvalidDataException($"{label} index count {indices.Count} is not a multiple of 3");
        for (int i = 0; i < indices.Count; i += 3)
        {
            uint i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            if (i0 >= (uint)vertexCount || i1 >= (uint)vertexCount || i2 >= (uint)vertexCount)
                throw new InvalidDataException($"{label} index is out of range ({vertexCount} vertices)");
            destination[i] = i0;
            destination[i + 1] = i2;
            destination[i + 2] = i1;
        }
    }

    /// <summary>
    /// The additional LODs of a static mesh that can be published with it, in order. A LOD that is not a valid
    /// self-contained mesh (non-finite vertex, index out of range, section not a triangle range, section count past the
    /// SJ01 bound) or whose tangents disagree with LOD 0 ends the chain: it and the LODs after it are dropped, so a
    /// bad LOD never costs the model. A LOD carries tangents exactly when LOD 0 does.
    /// </summary>
    internal static List<T6StaticMeshLod> PublishableLods(T6StaticMesh mesh, bool tangentStream)
    {
        var result = new List<T6StaticMeshLod>();
        foreach (T6StaticMeshLod lod in mesh.Lods)
        {
            if (!ValidLod(lod, tangentStream))
                break;
            result.Add(lod);
        }
        return result;
    }

    static bool ValidLod(T6StaticMeshLod lod, bool tangentStream)
    {
        if (lod.Sections.Count is 0 or > MaximumStaticMeshSections || lod.Vertices.Count == 0)
            return false;
        foreach (T6Vertex v in lod.Vertices)
        {
            if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) || !float.IsFinite(v.TexCoord.Y))
                return false;
            if (tangentStream)
            {
                Vector3 tangent = new(v.Tangent.X, v.Tangent.Y, v.Tangent.Z);
                if (!v.HasTangent || !Finite(tangent) || v.Tangent.W is not (-1f or 1f) ||
                    tangent == Vector3.Zero || Vector3.Cross(v.Normal, tangent) == Vector3.Zero)
                    return false;
            }
        }
        if (lod.Indices.Any(index => index >= (uint)lod.Vertices.Count))
            return false;
        return lod.Sections.All(section => section.IndexCount != 0 && section.IndexCount % 3 == 0 &&
            (ulong)section.FirstIndex + section.IndexCount <= (ulong)lod.Indices.Count);
    }

    static bool ValidateStaticTangents(T6StaticMesh mesh)
    {
        bool present = mesh.Vertices.Any(v => v.HasTangent);
        if (!present) return false;
        for (int i = 0; i < mesh.Vertices.Count; ++i)
        {
            T6Vertex v = mesh.Vertices[i];
            Vector3 tangent = new(v.Tangent.X, v.Tangent.Y, v.Tangent.Z);
            if (!v.HasTangent || !Finite(tangent) || v.Tangent.W is not (-1f or 1f) ||
                tangent == Vector3.Zero || Vector3.Cross(v.Normal, tangent) == Vector3.Zero)
                throw new InvalidDataException($"static mesh '{mesh.Name}' vertex {i} has an invalid or missing authored tangent");
        }
        return true;
    }

    internal static byte[] WriteMaterialDocument(string path, string? texture, bool translucent, float? alphaCutoff,
        bool noCull)
    {
        if (alphaCutoff is { } cutoff && !(float.IsFinite(cutoff) && cutoff >= 0f && cutoff <= 1f))
            throw new InvalidDataException($"material '{path}' alpha cutoff {cutoff} is outside [0, 1]");
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("path", path);
            if (texture is not null)
                json.WriteString("texture", texture);
            json.WriteBoolean("translucent", translucent);
            if (alphaCutoff is { } value)
                json.WriteNumber("alphaCutoff", value);
            json.WriteBoolean("noCull", noCull);
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static string BlendModeName(T6MaterialBlendMode mode) => mode switch
    {
        T6MaterialBlendMode.Opaque => "opaque",
        T6MaterialBlendMode.Masked => "masked",
        T6MaterialBlendMode.Translucent => "translucent",
        T6MaterialBlendMode.Additive => "additive",
        T6MaterialBlendMode.Modulate => "modulate",
        T6MaterialBlendMode.AlphaComposite => "alphaComposite",
        _ => "opaque",
    };

    internal static byte[] WriteLprobeMaterialDocument(string path, T6LprobeMaterial material, T6MaterialInfo policy)
    {
        // The gore program's alpha test (GFXS0_ATEST_GE_128) is in the program itself: Masked, clipped at OpacityMask 0.
        // The eye cornea is a translucent family: SrcAlpha / InvSrcAlpha without a depth write (loadBits0 0x19288165,
        // loadBits1 0xc, verified by the extractor's state-bit reduction), Unlit with the lighting inputs (it lights itself).
        // The zombie eye glow is Unlit and opaque (no lighting inputs: its program does no lighting; G-B7b).
        // Optic lens / viewmodel transparent glass are Unlit + lightingInputs, Translucent (SrcAlpha / InvSrcAlpha).
        // 3D reticles are Unlit (no lightingInputs, no world fog), AlphaComposite (One / InvSrcAlpha).
        bool masked = material.Lit == T6LitModelFamily.Gore, cornea = material.Lit == T6LitModelFamily.Cornea,
            eye = material.Lit == T6LitModelFamily.Eye, ghost = material.Ghost;
        bool opticGlass = material.Optic is { } og && T6OpticShader.IsGlass(og);
        bool opticReticle = material.Optic is { } orf && T6OpticShader.IsReticle(orf);
        // The afterlife ghost program (T6GhostMaterial.cs) is translucent the same way (SrcAlpha / InvSrcAlpha) and Unlit with the
        // lighting inputs. It keeps retail's depth write on (loadBits1 0xd), which the translucent blend mode does not reproduce.
        bool translucent = cornea || ghost || opticGlass || opticReticle;
        bool lightingInputs = cornea || ghost || opticGlass;
        string blendMode = opticReticle
            ? BlendModeName(policy.BlendMode)
            : translucent ? "translucent" : masked ? "masked" : "opaque";
        // A pass whose cull bits index D3D11_CULL_NONE (s_cullTable, T6MaterialExtractor) draws both faces: twoSided. The
        // transcribed programs read the interpolated normal unflipped (no SV_IsFrontFace in any of them), and the template's
        // two-sided normal flip only reaches its own lighting terms, which these documents neutralise (BaseColor / Specular /
        // AO 0) or do not evaluate (Unlit): the back faces get retail's value (G-B14i: 12 mc_lit_sm_r0c0n0s0 materials).
        if (policy.Translucent != translucent || (policy.AlphaCutoff is not null && !masked))
            throw new InvalidDataException($"lprobe material '{policy.Name}' has unsupported render state");
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 2);
            json.WriteString("path", path);
            json.WriteStartObject("shader");
            json.WriteString("domain", "surface");
            json.WriteString("shadingModel", translucent || eye ? "unlit" : "defaultLit");
            json.WriteString("blendMode", blendMode);
            json.WriteBoolean("twoSided", policy.NoCull);
            // Every lprobe / lit model / optic kernel either applies the retail fog itself (T6SceneFogVertex + fog lerp)
            // or (reticles) omits world fog in retail: opt out of the engine view fog.
            json.WriteBoolean("appliesOwnFog", true);
            if (masked) json.WriteNumber("opacityMaskClipValue", 0.0f);
            if (lightingInputs) json.WriteBoolean("lightingInputs", true);
            json.WriteString("hlsl", material.Optic is { } opticFamily ? T6OpticShader.HlslOf(opticFamily) :
                material.Lit is { } lit ? T6LitModelShader.Hlsl(lit) : T6LprobeShader.HlslOf(material.Program));
            json.WriteString("vertexEntry", T6LprobeShader.VertexEntry);
            json.WriteString("pixelEntry", T6LprobeShader.PixelEntry);
            json.WriteStartArray("parameters");
            if (material.ColorDetailScale is { } detail)
            {
                json.WriteStartObject();
                json.WriteString("name", "ColorDetailScale");
                json.WriteString("type", "vector");
                json.WriteStartArray("value");
                json.WriteNumberValue(detail.X); json.WriteNumberValue(detail.Y);
                json.WriteNumberValue(detail.Z); json.WriteNumberValue(detail.W);
                json.WriteEndArray(); json.WriteEndObject();
            }
            if (material.OcclusionAmount is { } occlusion)
            {
                json.WriteStartObject();
                json.WriteString("name", "OcclusionAmount");
                json.WriteString("type", "vector");
                json.WriteStartArray("value");
                json.WriteNumberValue(occlusion.X); json.WriteNumberValue(occlusion.Y);
                json.WriteNumberValue(occlusion.Z); json.WriteNumberValue(occlusion.W);
                json.WriteEndArray(); json.WriteEndObject();
            }
            if (material.DetailScale is { } detailScale)
            {
                // G-B14k: the detail model program's detailScale (cb1[53]: .xy detail uv scale, .z detail normal weight).
                json.WriteStartObject();
                json.WriteString("name", "DetailScale");
                json.WriteString("type", "vector");
                json.WriteStartArray("value");
                json.WriteNumberValue(detailScale.X); json.WriteNumberValue(detailScale.Y);
                json.WriteNumberValue(detailScale.Z); json.WriteNumberValue(detailScale.W);
                json.WriteEndArray(); json.WriteEndObject();
            }
            for (int i = 0; material.GhostRows is { } ghostRows && i < ghostRows.Count; ++i)
            {
                // The ghost program's $Globals rows cb2[5..10], packed by the pass's constant Locations (T6GhostShader.Extract).
                json.WriteStartObject();
                json.WriteString("name", T6GhostShader.RowNames[i]);
                json.WriteString("type", "vector");
                json.WriteStartArray("value");
                foreach (float lane in ghostRows[i]) json.WriteNumberValue(lane);
                json.WriteEndArray(); json.WriteEndObject();
            }
            for (int i = 0; material.LitConstants is { } litConstants && i < litConstants.Count; ++i)
            {
                var constant = litConstants[i];
                string paramName = material.Optic is { } opticConstFamily
                    ? T6OpticShader.ConstantNamesOf(opticConstFamily).ElementAt(i)
                    : T6LitModelShader.ConstantNamesOf(material.Lit!.Value).ElementAt(i);
                json.WriteStartObject();
                json.WriteString("name", paramName);
                json.WriteString("type", "vector");
                json.WriteStartArray("value");
                json.WriteNumberValue(constant.X); json.WriteNumberValue(constant.Y);
                json.WriteNumberValue(constant.Z); json.WriteNumberValue(constant.W);
                json.WriteEndArray(); json.WriteEndObject();
            }
            for (int i = 0; i < material.Textures.Count; ++i)
            {
                var texture = material.Textures[i];
                var sampler = FerriteUi.LuiSpecialBinding.SamplerOf(texture.SamplerState,
                    FerriteUi.LuiSpecialBinding.TexFilterQualityDefault, out string? problem)
                    ?? throw new InvalidDataException($"lprobe sampler 0x{texture.SamplerState:x2}: {problem}");
                json.WriteStartObject();
                json.WriteString("name", (material.Optic is { } opticTexFamily ? T6OpticShader.TextureNamesOf(opticTexFamily) :
                    material.Lit is { } family ? T6LitModelShader.TextureNamesOf(family) :
                    T6LprobeShader.TextureNamesOf(material.Program))[i]);
                json.WriteString("type", "texture2d");
                json.WriteString("texture", TextureIdentity(texture.ImageName));
                json.WriteStartObject("sampler");
                json.WriteString("filter", sampler.Filter switch {
                    Ferrite.Managed.TextureFilter.Point => "point", Ferrite.Managed.TextureFilter.Bilinear => "bilinear",
                    Ferrite.Managed.TextureFilter.Trilinear => "trilinear", _ => "anisotropic" });
                json.WriteString("addressU", (texture.SamplerState & 0x20) != 0 ? "clamp" : "wrap");
                json.WriteString("addressV", (texture.SamplerState & 0x40) != 0 ? "clamp" : "wrap");
                json.WriteString("addressW", (texture.SamplerState & 0x80) != 0 ? "clamp" : "wrap");
                json.WriteNumber("maxAnisotropy", sampler.MaxAnisotropy);
                json.WriteEndObject(); json.WriteEndObject();
            }
            if (!opticReticle)
            {
                WriteCollectionParameters(json, T6LprobeShader.CollectionParameters(
                    material.Cloth || ghost || material.Lit is T6LitModelFamily.Skin or T6LitModelFamily.Gore, cornea));
            }
            json.WriteEndArray(); json.WriteEndObject(); json.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static byte[] WriteModelFallbackMaterialDocument(string path, string? texture, T6MaterialInfo policy)
    {
        if (policy.AlphaCutoff is { } cutoff && !(float.IsFinite(cutoff) && cutoff >= 0f && cutoff <= 1f))
            throw new InvalidDataException($"material '{path}' alpha cutoff {cutoff} is outside [0, 1]");
        bool emissive = policy.Technique == 3;
        bool masked = !policy.Translucent && policy.AlphaCutoff is not null;
        bool textured = !string.IsNullOrEmpty(texture);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 2);
            json.WriteString("path", path);
            json.WriteStartObject("shader");
            json.WriteString("domain", "surface");
            json.WriteString("shadingModel", emissive ? "unlit" : "defaultLit");
            json.WriteString("blendMode", policy.Translucent ? BlendModeName(policy.BlendMode == T6MaterialBlendMode.Opaque ? T6MaterialBlendMode.Translucent : policy.BlendMode) : masked ? "masked" : "opaque");
            json.WriteBoolean("twoSided", policy.NoCull);
            json.WriteBoolean("appliesOwnFog", true);
            if (masked)
                json.WriteNumber("opacityMaskClipValue", policy.AlphaCutoff!.Value);
            json.WriteString("hlsl", T6ModelFallbackShader.Hlsl(textured, emissive, masked, policy.Translucent));
            json.WriteString("vertexEntry", T6ModelFallbackShader.VertexEntry);
            json.WriteString("pixelEntry", T6ModelFallbackShader.PixelEntry);
            json.WriteStartArray("parameters");
            if (textured)
            {
                json.WriteStartObject();
                json.WriteString("name", "ColorMap");
                json.WriteString("type", "texture2d");
                json.WriteString("texture", texture);
                json.WriteStartObject("sampler");
                json.WriteString("filter", "anisotropic");
                json.WriteString("addressU", "wrap");
                json.WriteString("addressV", "wrap");
                json.WriteString("addressW", "wrap");
                json.WriteNumber("maxAnisotropy", 8);
                json.WriteEndObject();
                json.WriteEndObject();
            }
            WriteCollectionParameters(json, T6SceneFog.Parameters());
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static byte[] WriteWaterFallbackMaterialDocument(string path, T6MaterialInfo policy)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 2);
            json.WriteString("path", path);
            json.WriteStartObject("shader");
            json.WriteString("domain", "surface");
            json.WriteString("shadingModel", "unlit");
            json.WriteString("blendMode", "translucent");
            json.WriteBoolean("twoSided", policy.NoCull);
            json.WriteBoolean("appliesOwnFog", true);
            json.WriteString("hlsl", T6WaterFallbackShader.Hlsl);
            json.WriteString("vertexEntry", T6WaterFallbackShader.VertexEntry);
            json.WriteString("pixelEntry", T6WaterFallbackShader.PixelEntry);
            json.WriteStartArray("parameters");
            WriteCollectionParameters(json, T6SceneFog.Parameters());
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static byte[] WriteTileBlendMaterialDocument(string path, T6TileBlendMaterial material, T6MaterialInfo policy)
    {
        // The verified retail program is opaque and back-face culled. Refuse state
        // changes rather than invent a blend policy for a different material.
        if (policy.Translucent || policy.AlphaCutoff is not null || policy.NoCull ||
            material.Constants.Count != 6 || material.Textures.Count != 6)
            throw new InvalidDataException($"tile-blend material '{policy.Name}' has unsupported render state");
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 2);
            json.WriteString("path", path);
            json.WriteStartObject("shader");
            json.WriteString("domain", "surface");
            json.WriteString("shadingModel", "defaultLit");
            json.WriteString("blendMode", "opaque");
            json.WriteBoolean("twoSided", false);
            json.WriteBoolean("appliesOwnFog", true); // the transcribed vertex fog + fog tail (T6WorldFog), G-E18b
            json.WriteString("hlsl", T6TileBlendShader.Hlsl);
            json.WriteString("vertexEntry", T6TileBlendShader.VertexEntry);
            json.WriteString("pixelEntry", T6TileBlendShader.PixelEntry);
            json.WriteStartArray("parameters");
            for (int i = 0; i < material.Constants.Count; ++i)
            {
                var c = material.Constants[i];
                json.WriteStartObject();
                json.WriteString("name", T6TileBlendShader.ConstantNames[i]);
                json.WriteString("type", "vector");
                json.WriteStartArray("value");
                json.WriteNumberValue(c.X); json.WriteNumberValue(c.Y);
                json.WriteNumberValue(c.Z); json.WriteNumberValue(c.W);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            for (int i = 0; i < material.Textures.Count; ++i)
            {
                var t = material.Textures[i];
                var sampler = FerriteUi.LuiSpecialBinding.SamplerOf(t.SamplerState,
                    FerriteUi.LuiSpecialBinding.TexFilterQualityDefault, out string? problem)
                    ?? throw new InvalidDataException($"tile-blend sampler 0x{t.SamplerState:x2}: {problem}");
                json.WriteStartObject();
                json.WriteString("name", T6TileBlendShader.TextureNames[i]);
                json.WriteString("type", "texture2d");
                json.WriteString("texture", TextureIdentity(t.ImageName));
                json.WriteStartObject("sampler");
                json.WriteString("filter", sampler.Filter switch {
                    Ferrite.Managed.TextureFilter.Point => "point", Ferrite.Managed.TextureFilter.Bilinear => "bilinear",
                    Ferrite.Managed.TextureFilter.Trilinear => "trilinear", _ => "anisotropic" });
                json.WriteString("addressU", (t.SamplerState & 0x20) != 0 ? "clamp" : "wrap");
                json.WriteString("addressV", (t.SamplerState & 0x40) != 0 ? "clamp" : "wrap");
                json.WriteString("addressW", (t.SamplerState & 0x80) != 0 ? "clamp" : "wrap");
                json.WriteNumber("maxAnisotropy", sampler.MaxAnisotropy);
                json.WriteEndObject();
                json.WriteEndObject();
            }
            WriteCollectionParameters(json, T6SceneFog.Parameters());
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Per-view vector parameters read from a material parameter collection (docs/material_shaders.md
    /// "Material parameter collections"): name, the collection, the default value until the game sets one.</summary>
    static void WriteCollectionParameters(Utf8JsonWriter json, IEnumerable<T6SkyShaderParameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.Collection is not { } collection || parameter.Value is not { Length: 4 } value)
                throw new InvalidDataException($"material parameter '{parameter.Name}' is not a collection vector");
            json.WriteStartObject();
            json.WriteString("name", parameter.Name);
            json.WriteString("type", "vector");
            json.WriteString("collection", collection);
            json.WriteStartArray("value");
            foreach (float component in value)
                json.WriteNumberValue(component);
            json.WriteEndArray();
            json.WriteEndObject();
        }
    }

    /// <summary>
    /// The MJ01 version 2 document of the world's sky material: a material <c>shader</c> (docs/material_shaders.md)
    /// in the Surface domain, Unlit, Opaque and IsSky, whose HLSL is the retail sky program pair transcribed 1:1
    /// (<see cref="T6SkyShader"/>) and whose parameters are the retail material's constants and its cube image.
    /// </summary>
    internal static byte[] WriteSkyMaterialDocument(string path, string textureCube, T6Sky sky)
    {
        if (sky.SkyBoxRotationSize.Length != 4 || sky.SkyColorParms.Length != 4 ||
            !sky.SkyBoxRotationSize.All(float.IsFinite) || !sky.SkyColorParms.All(float.IsFinite))
            throw new InvalidDataException($"sky material '{sky.Material}' has non-finite constants");
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 2);
            json.WriteString("path", path);
            json.WriteStartObject("shader");
            json.WriteString("domain", "surface");
            json.WriteString("shadingModel", "unlit");
            json.WriteString("blendMode", "opaque");
            json.WriteBoolean("twoSided", sky.TwoSided);
            json.WriteBoolean("isSky", true);
            json.WriteBoolean("appliesOwnFog", true); // the sky's own retail fog (T6WorldFog), G-E18b
            json.WriteString("hlsl", T6SkyShader.Hlsl);
            json.WriteString("vertexEntry", T6SkyShader.VertexEntry);
            json.WriteString("pixelEntry", T6SkyShader.PixelEntry);
            json.WriteStartArray("parameters");
            foreach (var parameter in T6SkyShader.Parameters(sky))
            {
                json.WriteStartObject();
                json.WriteString("name", parameter.Name);
                if (parameter.Texture is { } sampler)
                {
                    json.WriteString("type", "textureCube");
                    json.WriteString("texture", textureCube);
                    json.WriteStartObject("sampler");
                    json.WriteString("filter", sampler.Filter);
                    json.WriteString("addressU", sampler.AddressU);
                    json.WriteString("addressV", sampler.AddressV);
                    json.WriteString("addressW", sampler.AddressW);
                    json.WriteNumber("maxAnisotropy", sampler.MaxAnisotropy);
                    json.WriteEndObject();
                }
                else
                {
                    json.WriteString("type", "vector");
                    if (parameter.Collection is { } collection)
                        json.WriteString("collection", collection);
                    json.WriteStartArray("value");
                    foreach (float value in parameter.Value!)
                        json.WriteNumberValue(value);
                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>A TJ01 version 2 cube: six square RGBA8 faces in D3D face order (+X, -X, +Y, -Y, +Z, -Z).</summary>
    internal static byte[] WriteCubeTextureDocument(T6DecodedCube cube)
    {
        using var stream = new MemoryStream(checked((int)Math.Min(int.MaxValue,
            (long)cube.Size * cube.Size * 4 * 6 / 3 * 4 + 512)));
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", cube.Mips is { Length: > 1 } ? 3 : 2);
            json.WriteString("dimension", "cube");
            json.WriteNumber("width", cube.Size);
            json.WriteNumber("height", cube.Size);
            json.WriteStartArray("faces");
            foreach (byte[] face in cube.Faces)
                json.WriteBase64StringValue(face);
            json.WriteEndArray();
            if (cube.Mips is { Length: > 1 } mips)
            {
                json.WriteStartArray("mips");
                for (int level = 1; level < mips.Length; ++level)
                {
                    json.WriteStartArray();
                    foreach (byte[] face in mips[level]) json.WriteBase64StringValue(face);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static byte[] WriteTextureDocument(T6DecodedImage image)
    {
        using var stream = new MemoryStream(checked((int)Math.Min(int.MaxValue, image.Rgba.LongLength / 3 * 4 + 256)));
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteNumber("width", image.Width);
            json.WriteNumber("height", image.Height);
            json.WriteBase64String("rgba", image.Rgba);
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>The converter's triangle_normal rejection, in the same single-precision arithmetic.</summary>
    internal static bool Degenerate(Vector3 a, Vector3 b, Vector3 c)
    {
        float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
        float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        float length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        return !(float.IsFinite(length) && length > 1.0e-8f);
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    static void WritePoint(Utf8JsonWriter json, Vector3 p)
    {
        json.WriteStartArray();
        json.WriteNumberValue(p.X);
        json.WriteNumberValue(p.Y);
        json.WriteNumberValue(p.Z);
        json.WriteEndArray();
    }

    /// <summary>A MemoryStream that refuses to grow past a bound (the managed transport's payload limit).</summary>
    sealed class BoundedStream(ulong maximumBytes, string what) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            Reserve(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Reserve(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            Reserve(1);
            base.WriteByte(value);
        }

        void Reserve(int count)
        {
            if ((ulong)Position + (ulong)count > maximumBytes)
                throw new InvalidDataException(
                    $"{what} exceeds the managed transport's {maximumBytes}-byte payload bound " +
                    "(GamePluginEntry.cs caps a reply document at 256 MiB and the payload travels base64-encoded)");
        }
    }

    static void FlushLarge(Utf8JsonWriter json)
    {
        if (json.BytesPending > 1 << 20)
            json.Flush();
    }
}
