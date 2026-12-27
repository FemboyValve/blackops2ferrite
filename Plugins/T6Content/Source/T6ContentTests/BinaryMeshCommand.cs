using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

// binary-static-meshes <install> [map ...]: the binary SJ01 container the provider publishes for a static mesh
// (T6ContentPlugin.WriteStaticMeshContainer) against the SJ01 JSON document of the same mesh. Every static mesh of
// each map's world is written both ways; the container's metadata must be the document without its bulk arrays, and
// its sections must hold what the arrays say: every vertex (position, normal, texture coordinate as the same float
// bits), every colour, every index. The engine converts both forms with one converter (its own tests prove the same
// MDL0 from equal content), so equal content here is an equal model. Exits non-zero on any mismatch.
internal static class BinaryMeshCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests binary-static-meshes <install> [map ...]");
            return 2;
        }
        string install = args[0];
        string[] maps = args.Length > 1 ? args[1..] : WorldCommand.Maps(install);
        string language = TestInstall.Language(install);
        var failed = new List<string>();
        int meshes = 0, coloured = 0;
        long containerBytes = 0, documentBytes = 0;
        TimeSpan containerTime = TimeSpan.Zero, documentTime = TimeSpan.Zero;
        foreach (string map in maps)
        {
            using var images = new T6ImageSource(install, language);
            using var database = new XAssetDatabase(install, language) { PackRegistry = images };
            database.LoadMpResidentZones();
            var zone = database.LoadMpLevel(map);
            T6World world = T6WorldExtractor.Extract(zone, map, images);
            foreach (var (name, mesh) in world.StaticMeshes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                byte[] document, container;
                try
                {
                    var watch = Stopwatch.StartNew();
                    document = T6ContentPlugin.WriteStaticMeshDocument(mesh, "models/binary_mesh_check");
                    documentTime += watch.Elapsed;
                    watch.Restart();
                    container = T6ContentPlugin.WriteStaticMeshContainer(mesh, "models/binary_mesh_check");
                    containerTime += watch.Elapsed;
                }
                catch (Exception error) { failed.Add($"{name} ({map}): {error.Message}"); continue; }
                string? difference = Compare(document, container);
                if (difference != null) failed.Add($"{name} ({map}): {difference}");
                ++meshes;
                if (mesh.Vertices.Any(v => v.HasColor)) ++coloured;
                containerBytes += container.Length;
                documentBytes += document.Length;
            }
            Console.WriteLine($"{map}: {meshes} static meshes so far, {failed.Count} failures");
        }
        Console.WriteLine($"{meshes} static meshes ({coloured} tinted): containers {containerBytes / 1048576.0:0.0} MiB written in " +
            $"{containerTime.TotalMilliseconds:0} ms; JSON documents {documentBytes / 1048576.0:0.0} MiB written in {documentTime.TotalMilliseconds:0} ms");
        foreach (string failure in failed.Take(40)) Console.WriteLine($"FAILED: {failure}");
        bool pass = failed.Count == 0 && meshes != 0;
        Console.WriteLine(pass ? "binary-static-meshes: PASS" : $"binary-static-meshes: {failed.Count} FAILED ({meshes} meshes)");
        return pass ? 0 : 1;
    }

    // Null when the container says what the document says.
    static string? Compare(byte[] documentBytes, byte[] container)
    {
        using JsonDocument document = JsonDocument.Parse(documentBytes);
        JsonElement root = document.RootElement;
        ReadOnlySpan<byte> bytes = container;
        // FNB1 header: magic, version, header bytes, family, section count, total, table offset, metadata offset and size.
        if (bytes.Length < 64 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x31424E46u ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) != T6ContentPlugin.FourCC.SJ01 ||
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]) != (ulong)bytes.Length)
            return "not an SJ01 binary container of its own size";
        int sectionCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
        int table = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]);
        int metadataOffset = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes[32..]);
        int metadataBytes = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes[40..]);
        using JsonDocument metadataDocument = JsonDocument.Parse(container.AsMemory(metadataOffset, metadataBytes));
        JsonElement metadata = metadataDocument.RootElement;
        ReadOnlySpan<byte> Section(int index, uint format, uint components, out long items)
        {
            ReadOnlySpan<byte> all = container;
            ReadOnlySpan<byte> entry = all.Slice(table + index * 32, 32);
            items = (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            if ((uint)index >= (uint)sectionCount || BinaryPrimitives.ReadUInt32LittleEndian(entry) != format ||
                BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) != components)
                throw new InvalidDataException($"section {index} is not the declared element type");
            return all.Slice((int)BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]), (int)BinaryPrimitives.ReadUInt64LittleEndian(entry[24..]));
        }
        bool coloured = root.TryGetProperty("vertexColors", out JsonElement colours);
        // Everything that is not a bulk array is the same JSON value in both.
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (property.Name is "vertices" or "vertexColors" or "tangents" or "indices" or "lods") continue;
            if (!metadata.TryGetProperty(property.Name, out JsonElement value) || value.GetRawText() != property.Value.GetRawText())
                return $"metadata field '{property.Name}' differs from the document";
        }
        if (metadata.EnumerateObject().Count() != root.EnumerateObject().Count()) return "the metadata has fields the document has not";
        try
        {
            ReadOnlySpan<float> vertices = MemoryMarshal.Cast<byte, float>(Section(metadata.GetProperty("vertices").GetInt32(), 4, 8, out long vertexCount));
            JsonElement documentVertices = root.GetProperty("vertices");
            if (vertexCount != documentVertices.GetArrayLength()) return "vertex count differs";
            int at = 0;
            foreach (JsonElement vertex in documentVertices.EnumerateArray())
            {
                for (int c = 0; c < 8; ++c)
                {
                    float written = vertices[at * 8 + c], text = vertex[c].GetSingle();
                    if (BitConverter.SingleToUInt32Bits(written) != BitConverter.SingleToUInt32Bits(text) && !(written == 0f && text == 0f))
                        return $"vertex {at} component {c} differs";
                }
                ++at;
            }
            if (coloured != metadata.TryGetProperty("vertexColors", out JsonElement colourSection)) return "only one form has vertex colours";
            if (coloured)
            {
                ReadOnlySpan<byte> written = Section(colourSection.GetInt32(), 1, 4, out long colourCount);
                if (colourCount != vertexCount) return "colour count differs";
                at = 0;
                foreach (JsonElement colour in colours.EnumerateArray())
                {
                    for (int c = 0; c < 4; ++c)
                        if (written[at * 4 + c] != colour[c].GetByte()) return $"vertex {at} colour differs";
                    ++at;
                }
            }
            bool hasTangents = root.TryGetProperty("tangents", out JsonElement authoredTangents);
            if (hasTangents != metadata.TryGetProperty("tangents", out JsonElement tangentSection)) return "only one form has tangents";
            if (hasTangents)
            {
                ReadOnlySpan<float> written = MemoryMarshal.Cast<byte, float>(Section(tangentSection.GetInt32(), 4, 4, out long tangentCount));
                if (tangentCount != vertexCount || authoredTangents.GetArrayLength() != vertexCount) return "tangent count differs";
                at = 0;
                foreach (JsonElement tangent in authoredTangents.EnumerateArray())
                {
                    for (int c = 0; c < 4; ++c)
                        if (BitConverter.SingleToUInt32Bits(written[at * 4 + c]) != BitConverter.SingleToUInt32Bits(tangent[c].GetSingle()) &&
                            !(written[at * 4 + c] == 0f && tangent[c].GetSingle() == 0f)) return $"vertex {at} tangent differs";
                    ++at;
                }
            }
            ReadOnlySpan<uint> indices = MemoryMarshal.Cast<byte, uint>(Section(metadata.GetProperty("indices").GetInt32(), 3, 1, out long indexCount));
            JsonElement documentIndices = root.GetProperty("indices");
            if (indexCount != documentIndices.GetArrayLength()) return "index count differs";
            at = 0;
            foreach (JsonElement index in documentIndices.EnumerateArray())
                if (indices[at++] != index.GetUInt32()) return $"index {at - 1} differs";
            // Additional LODs (SJ01 v4): the metadata names each LOD's bulk sections like the top level does.
            bool lods = root.TryGetProperty("lods", out JsonElement documentLods);
            if (lods != metadata.TryGetProperty("lods", out JsonElement metadataLods)) return "only one form has lods";
            if (lods)
            {
                if (documentLods.GetArrayLength() != metadataLods.GetArrayLength()) return "lod count differs";
                for (int l = 0; l < documentLods.GetArrayLength(); ++l)
                {
                    JsonElement lod = documentLods[l], lodMetadata = metadataLods[l];
                    if (lod.TryGetProperty("distance", out JsonElement d) != lodMetadata.TryGetProperty("distance", out JsonElement md) ||
                        (d.ValueKind != JsonValueKind.Undefined && d.GetRawText() != md.GetRawText()) ||
                        lod.GetProperty("sections").GetRawText() != lodMetadata.GetProperty("sections").GetRawText())
                        return $"lod {l + 1} metadata differs";
                    ReadOnlySpan<float> lodVertices = MemoryMarshal.Cast<byte, float>(Section(lodMetadata.GetProperty("vertices").GetInt32(), 4, 8, out long lodVertexCount));
                    JsonElement lodDocumentVertices = lod.GetProperty("vertices");
                    if (lodVertexCount != lodDocumentVertices.GetArrayLength()) return $"lod {l + 1} vertex count differs";
                    at = 0;
                    foreach (JsonElement vertex in lodDocumentVertices.EnumerateArray())
                    {
                        for (int c = 0; c < 8; ++c)
                        {
                            float written = lodVertices[at * 8 + c], text = vertex[c].GetSingle();
                            if (BitConverter.SingleToUInt32Bits(written) != BitConverter.SingleToUInt32Bits(text) && !(written == 0f && text == 0f))
                                return $"lod {l + 1} vertex {at} component {c} differs";
                        }
                        ++at;
                    }
                    ReadOnlySpan<uint> lodIndices = MemoryMarshal.Cast<byte, uint>(Section(lodMetadata.GetProperty("indices").GetInt32(), 3, 1, out long lodIndexCount));
                    JsonElement lodDocumentIndices = lod.GetProperty("indices");
                    if (lodIndexCount != lodDocumentIndices.GetArrayLength()) return $"lod {l + 1} index count differs";
                    at = 0;
                    foreach (JsonElement index in lodDocumentIndices.EnumerateArray())
                        if (lodIndices[at++] != index.GetUInt32()) return $"lod {l + 1} index {at - 1} differs";
                }
            }
        }
        catch (InvalidDataException error) { return error.Message; }
        return null;
    }
}
