using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

// vertex-colors <install> [map]: authenticates the lit-rock vertex-colour port against retail bytes.
// For every XModel whose LOD 0 draws with one of the five fingerprinted tile-blend rock materials:
//   * every LOD 0 vertex's decoded colour is checked byte-for-byte against the zone's raw GfxPackedVertex
//     colour bytes and packed u32 (R8G8B8A8_UNORM memory order R, G, B, A);
//   * the SJ01 document of the extracted mesh is checked: version 2 with a vertexColors entry per vertex
//     when any vertex is tinted, otherwise version 1 with no colour field, and the entries match the bytes.
// This is data/serialization evidence, not rendered parity (visual acceptance is deferred).
internal static class VertexColorCommand
{
    static readonly string[] RockMaterials =
    [
        "mlv/mtl_p6_rocks_boulder_01_nospec", "mlv/mtl_p6_rocks_boulder_02_nospec",
        "mlv/mtl_p6_rocks_boulder_03_nospec", "mlv/mtl_p6_rocks_cliffside_03_nospec",
        "mlv/mtl_p6_rocks_cluster_03_nospec",
    ];

    public static int Run(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("usage: T6ContentTests vertex-colors <install> [map]");
            return 2;
        }
        string map = args.Length == 2 ? args[1] : "mp_raid";
        using var db = new XAssetDatabase(args[0], TestInstall.Language(args[0]));
        db.LoadMpResidentZones();
        db.LoadMpLevel(map);
        var zone = db.Zones.Last();

        var rocks = new HashSet<string>(RockMaterials, StringComparer.OrdinalIgnoreCase);
        int modelsScanned = 0, rockMeshes = 0, tintedMeshes = 0;
        long verticesChecked = 0, tintedVertices = 0;
        foreach (var entry in db.AssetsOfType(XAssetType.XModel).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (entry.IsDefault)
                continue;
            ++modelsScanned;
            uint header = entry.Header;
            int numSurfs = zone.U16(header + L.XModel.lodInfo + L.XModelLodInfo.numsurfs);
            int surfIndex = zone.U16(header + L.XModel.lodInfo + L.XModelLodInfo.surfIndex);
            uint surfs = zone.U32(header + L.XModel.surfs);
            uint materialHandles = zone.U32(header + L.XModel.materialHandles);
            if (numSurfs == 0 || surfs == 0 || materialHandles == 0)
                continue;
            bool rock = false;
            for (int k = 0; k < numSurfs && !rock; ++k)
            {
                uint materialPtr = zone.U32(materialHandles + (uint)(surfIndex + k) * 4);
                if (materialPtr == 0)
                    continue;
                string material = T6WorldGeometry.MaterialName(zone, materialPtr, $"XModel {entry.Name} surface {surfIndex + k}");
                rock = rocks.Contains(material);
            }
            if (!rock)
                continue;

            var stats = new T6WorldStats();
            T6StaticMesh? mesh = T6WorldGeometry.StaticMesh(zone, header, entry.Name, stats);
            if (mesh is null)
            {
                Console.WriteLine($"SKIP {entry.Name}: LOD 0 draws nothing");
                continue;
            }
            ++rockMeshes;

            // Byte-level authentication: re-walk the same LOD 0 surfaces the extractor decoded and compare
            // each vertex's decoded colour against the raw memory bytes and the packed u32 independently.
            int cursor = 0, meshTinted = 0;
            for (int k = 0; k < numSurfs; ++k)
            {
                uint surf = surfs + (uint)(surfIndex + k) * L.XSurface.Size;
                uint materialPtr = zone.U32(materialHandles + (uint)(surfIndex + k) * 4);
                if (materialPtr == 0 || zone.U8(materialPtr + L.Material.cameraRegion) == 10 ||
                    (zone.U16(surf + L.XSurface.flags) & 0x1) != 0)
                    continue;
                uint verts = zone.U32(surf + L.XSurface.verts0);
                int vertCount = zone.U16(surf + L.XSurface.vertCount);
                if (verts == 0 || zone.U32(surf + L.XSurface.triIndices) == 0 ||
                    zone.U16(surf + L.XSurface.triCount) == 0)
                    continue;
                for (int v = 0; v < vertCount; ++v, ++cursor)
                {
                    uint address = verts + (uint)v * L.GfxPackedVertex.Size;
                    uint packed = zone.U32(address + (uint)L.GfxPackedVertex.color);
                    byte[] raw = zone.Bytes(address + (uint)L.GfxPackedVertex.color, 4).ToArray();
                    if (packed != (uint)(raw[0] | (raw[1] << 8) | (raw[2] << 16) | (raw[3] << 24)))
                        throw new InvalidDataException(
                            $"{entry.Name} vertex {v}: packed 0x{packed:x8} != bytes [{raw[0]}, {raw[1]}, {raw[2]}, {raw[3]}]");
                    T6Vertex decoded = mesh.Vertices[cursor];
                    if (decoded.R != raw[0] || decoded.G != raw[1] || decoded.B != raw[2] || decoded.A != raw[3])
                        throw new InvalidDataException(
                            $"{entry.Name} vertex {v}: decoded [{decoded.R}, {decoded.G}, {decoded.B}, {decoded.A}] != bytes [{raw[0]}, {raw[1]}, {raw[2]}, {raw[3]}]");
                    uint sourceTangent = zone.U32(address + (uint)L.GfxPackedVertex.tangent);
                    float sourceSign = zone.F32(address + (uint)L.GfxPackedVertex.binormalSign);
                    static int Signed10(uint value) => (int)(value & 0x3ff) >= 512 ? (int)(value & 0x3ff) - 1024 : (int)(value & 0x3ff);
                    if (decoded.Tangent.X != Signed10(sourceTangent) / 511f ||
                        decoded.Tangent.Y != Signed10(sourceTangent >> 10) / 511f ||
                        decoded.Tangent.Z != Signed10(sourceTangent >> 20) / 511f || decoded.Tangent.W != sourceSign)
                        throw new InvalidDataException($"{entry.Name} vertex {v}: authored tangent differs from source DecN4/sign");
                    ++verticesChecked;
                    if (decoded.HasColor)
                    {
                        ++meshTinted;
                        ++tintedVertices;
                    }
                }
            }
            if (cursor != mesh.Vertices.Count)
                throw new InvalidDataException($"{entry.Name}: walked {cursor} vertices of {mesh.Vertices.Count}");

            // Authored tangent stream uses SJ01 v3, and a model with extra LODs v4 (a v4 document is a v3
            // document plus `distance`/`lods`); colour presence still depends only on tint.
            byte[] sj01 = T6ContentPlugin.WriteStaticMeshDocument(mesh, T6ContentPlugin.StaticMeshIdentity(mesh.Name));
            using var document = JsonDocument.Parse(sj01);
            var root = document.RootElement;
            uint version = root.GetProperty("version").GetUInt32();
            bool versionOk = version is 3 or 4;
            bool hasColors = root.TryGetProperty("vertexColors", out var colors) && colors.ValueKind != JsonValueKind.Null;
            if (meshTinted > 0)
            {
                if (!versionOk || !hasColors)
                    throw new InvalidDataException($"{entry.Name}: {meshTinted} tinted vertices but SJ01 v{version} without vertexColors");
                var entries = colors.EnumerateArray().ToArray();
                if (entries.Length != mesh.Vertices.Count)
                    throw new InvalidDataException($"{entry.Name}: vertexColors has {entries.Length} entries for {mesh.Vertices.Count} vertices");
                for (int i = 0; i < entries.Length; ++i)
                {
                    byte[] channels = entries[i].EnumerateArray().Select(e => e.GetByte()).ToArray();
                    T6Vertex vertex = mesh.Vertices[i];
                    if (channels.Length != 4 || channels[0] != vertex.R || channels[1] != vertex.G ||
                        channels[2] != vertex.B || channels[3] != vertex.A)
                        throw new InvalidDataException($"{entry.Name} vertex {i}: SJ01 entry disagrees with decoded bytes");
                }
                ++tintedMeshes;
            }
            else if (!versionOk || hasColors)
            {
                throw new InvalidDataException($"{entry.Name}: all-white source mesh must use SJ01 v3 or v4 without vertexColors");
            }
            string firstColor = mesh.Vertices.Count > 0
                ? $"[{mesh.Vertices[0].R}, {mesh.Vertices[0].G}, {mesh.Vertices[0].B}, {mesh.Vertices[0].A}]"
                : "none";
            Console.WriteLine($"PASS {entry.Name}: {mesh.Vertices.Count} vertices byte-exact, {meshTinted} tinted, " +
                $"SJ01 v{version} (first colour {firstColor})");
        }
        Console.WriteLine($"scanned {modelsScanned} XModels: {rockMeshes} rock meshes ({tintedMeshes} tinted), " +
            $"{verticesChecked} vertices byte-exact, {tintedVertices} tinted");
        if (rockMeshes == 0)
            throw new InvalidDataException($"no drawable rock mesh found on '{map}'");
        if (tintedMeshes == 0)
            Console.WriteLine("NOTE no tinted rock vertex on this map: SJ01 v2 emission was exercised only by the synthetic provider check");
        Console.WriteLine("vertex-colour checks passed (data/serialization evidence; no rendered parity)");
        return 0;
    }
}
