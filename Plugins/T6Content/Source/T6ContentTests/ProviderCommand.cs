using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ferrite;
using Ferrite.Managed;
using T6.Content;

// provider <install> [map]: drives T6ContentPlugin the way Ferrite does -- every call crosses the same JSON
// transport as managed/Ferrite.ManagedHost/GamePluginEntry.cs (JsonSerializerDefaults.Web) and every reply is read
// with the key names of FerriteEngine/src/application_core/app/managed_external_content_provider_plugin.cpp -- and
// checks each answer against the engine's acceptance rules (engine_runtime_provider.cpp canonical_flat_result,
// FlatExternalContentRecordCollector, CandidateCollector), the WJ01/SJ01/MJ01/TJ01 converter rules
// (ferrite_neutral_asset_converter.cpp) and the runtime's Model flow (captured_raw_world_source.cpp: every world Model
// dependency is an MDL0 root, followed by an ANM0 request of the same identity that must be NotFound). Captures that
// fail only because an extraction layer is still a NotImplementedException stub are reported PENDING instead of FAIL.
internal static partial class ProviderCommand
{
    const uint WJ01 = 0x31304A57, MJ01 = 0x31304A4D, TJ01 = 0x31304A54, SJ01 = 0x31304A53;
    const uint WNP1 = 0x31504E57, MAT0 = 0x3054414D, TEX0 = 0x30584554, MDL0 = 0x304C444D, ANM0 = 0x304D4E41;
    // RuntimeLocalPlayCaptureLimits defaults (local_play_request_resolver.hpp).
    const int MaximumDependencyAssets = 4096, MaximumDependencyEdges = 16384;
    const ulong MiB = 1024 * 1024;

    public static int Run(string[] args)
    {
        bool inspection = args.Contains("--inspection");
        bool deferred = args.Contains("--deferred-world");
        string? deferredReport = args.FirstOrDefault(a => a.StartsWith("--report-dir=", StringComparison.Ordinal))?[13..];
        if (deferred && (!inspection || deferredReport is null))
            throw new ArgumentException("Deferred provider requires inspection and report directory");
        bool allAreas = args.Contains("--all-areas");
        bool zombies = args.Contains("--mode=zombies");
        string? group = args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal))?[8..];
        string? location = args.FirstOrDefault(a => a.StartsWith("--location=", StringComparison.Ordinal))?[11..];
        string? gametype = args.FirstOrDefault(a => a.StartsWith("--gametype=", StringComparison.Ordinal))?[11..];
        args = args.Where(a => a != "--deferred-world" && !a.StartsWith("--report-dir=", StringComparison.Ordinal) && a != "--inspection" && a != "--all-areas" && a != "--mode=zombies" && !a.StartsWith("--group=", StringComparison.Ordinal) &&
            !a.StartsWith("--location=", StringComparison.Ordinal) && !a.StartsWith("--gametype=", StringComparison.Ordinal)).ToArray();
        if ((allAreas && !inspection) || zombies != inspection || (inspection && args.Length != 2) || (!zombies && group is not null) ||
            (args.Length > 1 && args[1].StartsWith("zm_", StringComparison.Ordinal) != zombies))
        {
            Console.Error.WriteLine("Zombies provider probes require <install> <map> --mode=zombies --inspection [--group=<group>]");
            return 2;
        }
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("usage: T6ContentTests provider <install> [map]");
            return 2;
        }
        string install = Path.GetFullPath(args[0]);
        string? map = args.Length == 2 ? args[1].ToLowerInvariant() : null;
        var report = new Report();
        string temp = Path.Combine(Path.GetTempPath(), "t6content-provider-" + Guid.NewGuid().ToString("N"));
        string? savedVariable = Environment.GetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, null);
            Directory.CreateDirectory(temp);
            report.Section("document shapes (WorldImport.cs + converter rules)");
            ShapeChecks(report);
            report.Section("identities");
            IdentityChecks(report);
            report.Section("start / GAME redirect");
            if (!inspection)
            {
                RedirectChecks(report, install, temp);
                InstallDiscoveryChecks(report, install, temp);
            }
            report.Section("provider contract");
            if (!inspection && (location is not null || gametype is not null))
                throw new ArgumentException("Selected-area probes require Zombies inspection");
            var provider = inspection ? new T6ContentPlugin(map!, group, location, gametype, allAreas, deferred) : new T6ContentPlugin();
            try { if (deferred) DeferredWorldChecks(report, install, temp, map!, provider, deferredReport!); else ContractChecks(report, install, temp, map, provider); }
            finally { provider.Stop(); }
        }
        catch (Exception error)
        {
            report.Fail($"unexpected exception escaped the command: {error}");
        }
        finally
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, savedVariable);
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
            }
        }
        return report.Summarize();
    }

    // ---------------------------------------------------------------------------------------------------------
    // Offline document shape checks: the plugin's writers against WorldImport.cs and the converter's rules.

    static void ShapeChecks(Report report)
    {
        var world = new T6World { MapName = "mp_shape" };
        world.Vertices.Add(new(new Vector3(0, 0, 0), Vector3.UnitZ, new Vector2(0, 0)));
        world.Vertices.Add(new(new Vector3(64, 0, 0), Vector3.UnitZ, new Vector2(1, 0)));
        world.Vertices.Add(new(new Vector3(0, 64, 0), Vector3.UnitZ, new Vector2(0, 1)));
        world.Indices.AddRange([0, 1, 2]);
        world.Surfaces.Add(new(0, 3, "Mc/Mtl_Shape.Wall"));
        world.Surfaces.Add(new(3, 0, "empty_surface"));
        world.Collision.Add(new(new(0, 0, 0), new(64, 0, 0), new(0, 64, 0), 0x1, 0xD00000));
        world.Collision.Add(new(new(0, 0, 8), new(64, 0, 8), new(0, 64, 8), 0x20, 0x1400000));
        world.Collision.Add(new(new(0, 0, 0), new(1, 1, 1), new(2, 2, 2), 0x10000));
        // A clip-shot brush (no engine object type) as a hull: its top face is metal (type 13), the rest bark.
        Vector3[] box = [new(0, 0, 0), new(8, 0, 0), new(0, 8, 0), new(8, 8, 0), new(0, 0, 8), new(8, 0, 8),
            new(0, 8, 8), new(8, 8, 8)];
        world.CollisionHulls.Add(new(7, box, 0x2000, 0x100000,
        [
            new([new(0, 0, 8), new(8, 0, 8), new(8, 8, 8), new(0, 8, 8)], 0xD00000),
            new([new(0, 0, 0), new(0, 8, 0), new(8, 8, 0), new(8, 0, 0)], 0x100000),
            new([new(8, 0, 0), new(8, 8, 0), new(8, 8, 8), new(8, 0, 8)], 0x100000),
            new([new(0, 0, 0), new(0, 0, 8), new(0, 8, 8), new(0, 8, 0)], 0x100000),
            new([new(0, 8, 0), new(0, 8, 8), new(8, 8, 8), new(8, 8, 0)], 0x100000),
            new([new(0, 0, 0), new(8, 0, 0), new(8, 0, 8), new(0, 0, 8)], 0x100000),
        ]));
        var axial = new T6CmBrushPlane[6];
        for (int face = 0; face < axial.Length; ++face)
            axial[face] = new(face switch
            {
                0 => -Vector3.UnitX, 1 => -Vector3.UnitY, 2 => -Vector3.UnitZ,
                3 => Vector3.UnitX, 4 => Vector3.UnitY, _ => Vector3.UnitZ
            }, face < 3 ? 0f : 8f, 0x2000U, (uint)(100 + face));
        world.CmBrushes.Add(new(7, Vector3.Zero, new(8f), 0x2000U, axial, []));
        world.Entities.Add(new Dictionary<string, string> { ["classname"] = "worldspawn" });
        world.Entities.Add(new Dictionary<string, string>
            { ["classname"] = "mp_tdm_spawn", ["origin"] = "1 2 3", ["angles"] = "0 90 0" });
        world.Entities.Add(new Dictionary<string, string> { ["classname"] = "static_mesh_object", ["model"] = "x" });
        world.Entities.Add(new Dictionary<string, string> { ["origin"] = "0 0 0" });
        byte[] document = T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1234, 0xDEADBEEF, ulong.MaxValue, out var stats);

        var info = Neutral.World(document);
        DeferredMirrorShapeChecks(report, document);
        DirectionalLightShapeChecks(report, world);
        InstanceLightingShapeChecks(report, world);
        report.Expect(info.LogicalName == "mp_shape" && info.InputByteCount == 1234 && info.InputChecksum == 0xDEADBEEF,
            "WJ01 carries logicalName/inputByteCount/inputChecksum");
        report.Expect(info.Surfaces == 1 && stats.EmptySurfacesSkipped == 1, "WJ01 skips index-less surfaces");
        report.Expect(info.CollisionTriangles == 2 && info.CollisionHulls == 1 && stats.CollisionHulls == 1 &&
            stats.DegenerateTrianglesSkipped == 1 && info.PhysicalSurfaces == 31 && info.Version == 4,
            "WJ01 version 4 keeps collision classes, exact query brushes, hulls, and the 31 surface types");
        report.Expect(stats.EntitiesDropped == 2 && info.Entities == 2 && info.Spawns == 1,
            "WJ01 drops classname-less and model-bound static prop entities");
        report.Expect(info.Materials.SetEquals([T6ContentPlugin.MaterialIdentity("Mc/Mtl_Shape.Wall"),
            T6ContentPlugin.CollisionMaterialIdentity]), "WJ01 material dependencies are the surface + collision identities");

        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var typed = JsonSerializer.Deserialize<WorldImportDocument>(document, web)!;
        report.Expect(typed.Version == 4 && typed.LogicalName == "mp_shape" && typed.Vertices.Count == 3 &&
            typed.Vertices.All(v => v.Length == 8) && typed.Vertices[1][0] == 64f && typed.Vertices[2][7] == 1f &&
            typed.Indices.SequenceEqual([0u, 1u, 2u]) && !typed.RenderCollision,
            "WJ01 round-trips into Ferrite.WorldImportDocument (vertices [x,y,z,nx,ny,nz,u,v], indices)");
        report.Expect(typed.Surfaces is [{ FirstIndex: 0, IndexCount: 3 } s] &&
            s.Material == T6ContentPlugin.MaterialIdentity("Mc/Mtl_Shape.Wall"),
            "WJ01 surfaces round-trip into WorldImportSurface");
        report.Expect(typed.CollisionTriangles is [{ Contents: 1, GameContents: 1, SurfaceFlags: 0xD00000, PhysicalSurface: 13 } c,
                { Contents: 0x20, GameContents: 0x20, SurfaceFlags: 0x1400000, PhysicalSurface: 20 }] &&
            c.Points.Length == 3 && c.Points.All(p => p.Length == 3) && c.Material == T6ContentPlugin.CollisionMaterialIdentity,
            "WJ01 collisionTriangles carry engine object types (SOLID -> Solid, WATER -> Water), T6 contents, sflags and surface type");
        report.Expect(typed.PhysicalSurfaces is { Count: 31 } names && names[0] == "bark" && names[12] == "metal" &&
            names[27] == "paintedmetal" && names[30] == "riotshield",
            "WJ01 physicalSurfaces are infoParms[0..30] (Com_SurfaceTypeToName of types 1..31)");
        report.Expect(typed.CollisionHulls is [{ Contents: 0, GameContents: 0x2000, SurfaceFlags: 0x100000, PhysicalSurface: 1 } h] &&
            h.Points.Length == 8 && h.Faces.Count == 6 && h.Faces[0] is { SurfaceFlags: 0xD00000, PhysicalSurface: 13 } &&
            h.Faces[1] is { PhysicalSurface: 1 },
            "WJ01 collisionHulls carry the brush contents, get_material_from_brush flags and per-face lead-side flags");
        report.Expect(typed.CollisionQueryBrushes is [{ Contents: 0, GameContents: 0x2000, SourcePrimitive: 7 } q] &&
            q.BoundsMin.SequenceEqual([0f, 0f, 0f]) && q.BoundsMax.SequenceEqual([8f, 8f, 8f]) &&
            q.Planes.Count == 6 && q.Planes[5] is { Distance: 8f, SurfaceFlags: 105 },
            "WJ01 collisionQueryBrushes retain exact generic convex planes and provider metadata");
        report.Expect(typed.Entities.Count == 2 && typed.Entities[0]["classname"] == "worldspawn" &&
            typed.Entities[0]["level_name"] == "mp_shape" && typed.Entities[1]["angles"] == "0 90 0",
            "WJ01 entities round-trip (worldspawn gains level_name)");

        // Key spellings: every key the writer emits is a WorldImportDocument key (camelCase, as its Save uses) or a
        // converter-only provenance key.
        var reference = new WorldImportDocument
        {
            LogicalName = "x", Vertices = [[0, 0, 0, 0, 0, 1, 0, 0]], Indices = [0],
            Surfaces = [new() { Material = "m" }], Entities = [new() { ["classname"] = "worldspawn" }],
            CollisionTriangles = [new() { Points = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], Material = "m",
                GameContents = 1, SurfaceFlags = 0, PhysicalSurface = 0 }],
            Materials = [new() { Path = "m", Texture = "t", AlphaCutoff = 0.5f }],
            PhysicalSurfaces = ["x"],
            CollisionHulls = [new() { Points = [[0, 0, 0]], Material = "m", GameContents = 1, SurfaceFlags = 0,
                PhysicalSurface = 0, Faces = [new() { Points = [[0, 0, 0]], SurfaceFlags = 0, PhysicalSurface = 0 }] }],
            CollisionQueryBrushes = [new() { BoundsMin = [0, 0, 0], BoundsMax = [1, 1, 1],
                Planes = [new()] }],
        };
        var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        // The world as WorldImportDocument.Save writes it: camelCase, optional (null) members omitted.
        var worldCamel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        using var referenceJson = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(reference, worldCamel));
        using var written = JsonDocument.Parse(document);
        var referenceKeys = Keys(referenceJson.RootElement);
        var extraKeys = Keys(written.RootElement).Except(referenceKeys).Order().ToArray();
        report.Expect(extraKeys.SequenceEqual(["inputByteCount", "inputChecksum"]),
            $"WJ01 keys are WorldImportDocument keys plus the converter's provenance keys ({string.Join(", ", extraKeys)})");
        report.Expect(Keys(written.RootElement.GetProperty("surfaces")[0])
                .SetEquals(Keys(referenceJson.RootElement.GetProperty("surfaces")[0])) &&
            Keys(written.RootElement.GetProperty("collisionTriangles")[0])
                .SetEquals(Keys(referenceJson.RootElement.GetProperty("collisionTriangles")[0])) &&
            Keys(written.RootElement.GetProperty("collisionHulls")[0])
                .SetEquals(Keys(referenceJson.RootElement.GetProperty("collisionHulls")[0])) &&
            Keys(written.RootElement.GetProperty("collisionHulls")[0].GetProperty("faces")[0])
                .SetEquals(Keys(referenceJson.RootElement.GetProperty("collisionHulls")[0].GetProperty("faces")[0])),
            "WJ01 surface/collision/hull keys equal WorldImportSurface/CollisionTriangle/CollisionHull keys");

        byte[] material = T6ContentPlugin.WriteMaterialDocument("materials/t6content/materials/a.vmt",
            "materials/t6content/images/b", true, 0.5f, true);
        var typedMaterial = JsonSerializer.Deserialize<WorldImportMaterial>(material, web)!;
        report.Expect(typedMaterial is { Path: "materials/t6content/materials/a.vmt",
            Texture: "materials/t6content/images/b", Translucent: true, AlphaCutoff: 0.5f, NoCull: true },
            "MJ01 round-trips into Ferrite.WorldImportMaterial");
        using (var materialJson = JsonDocument.Parse(material))
        {
            var materialReference = Keys(referenceJson.RootElement.GetProperty("materials")[0]);
            var materialExtra = Keys(materialJson.RootElement).Except(materialReference).ToArray();
            report.Expect(materialExtra.SequenceEqual(["version"]),
                $"MJ01 keys are WorldImportMaterial keys plus version ({string.Join(", ", materialExtra)})");
        }
        var materialInfo = Neutral.Material(material);
        report.Expect(materialInfo.Texture == "materials/t6content/images/b", "MJ01 passes the converter rules");
        byte[] untextured = T6ContentPlugin.WriteMaterialDocument("materials/t6content/tools/collision", null, false,
            null, false);
        report.Expect(Neutral.Material(untextured).Texture is null && !Encoding.UTF8.GetString(untextured).Contains("alphaCutoff"),
            "MJ01 omits an absent texture and alpha cutoff");
        report.Expect(!Encoding.UTF8.GetString(material).Contains("appliesOwnFog") && !Encoding.UTF8.GetString(untextured).Contains("appliesOwnFog"),
            "MJ01 v1 documents leave appliesOwnFog unset: the engine fogs them (G-E18b)");
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteMaterialDocument("m", null, false, 1.5f, false),
            "MJ01 refuses an alpha cutoff outside [0, 1]");

        byte[] rgba = [1, 2, 3, 4, 250, 251, 252, 253];
        byte[] texture = T6ContentPlugin.WriteTextureDocument(new T6DecodedImage(2, 1, rgba));
        var textureInfo = Neutral.Texture(texture);
        report.Expect(textureInfo.Width == 2 && textureInfo.Height == 1 && textureInfo.Rgba.SequenceEqual(rgba),
            "TJ01 {version,width,height,rgba base64} passes the converter rules");

        var skyMesh = new T6StaticMesh { Name = "skybox_x" };
        var sky = new T6Sky("skybox_x", "mc/mtl_skybox_x", "skybox_x_ft", 0x02, false, [0.5f, -0.25f, 0.25f, -1],
            [1, 1.75f, 0, 0], 1.0f, skyMesh);
        byte[] skyMaterial = T6ContentPlugin.WriteSkyMaterialDocument("materials/t6content/materials/sky",
            "materials/t6content/images/skybox_x_ft", sky);
        report.Expect(Neutral.Material(skyMaterial) is { Texture: null, TextureCube: "materials/t6content/images/skybox_x_ft",
                IsSky: true } &&
            Encoding.UTF8.GetString(skyMaterial).Contains("\"version\":2"),
            "MJ01 version 2 sky material {shader {domain, shadingModel, blendMode, isSky, hlsl, parameters}} passes the converter rules");
        using (var skyJson = JsonDocument.Parse(skyMaterial))
            report.Expect(skyJson.RootElement.GetProperty("shader").TryGetProperty("appliesOwnFog", out var skyFog) && skyFog.GetBoolean(),
                "MJ01 sky material sets appliesOwnFog (it applies the retail fog itself; G-E18b)");
        byte[][] faces = [.. Enumerable.Range(0, 6).Select(f => new byte[] { (byte)f, 1, 2, 3 })];
        var cubeInfo = Neutral.Texture(T6ContentPlugin.WriteCubeTextureDocument(new T6DecodedCube(1, faces)));
        report.Expect(cubeInfo is { Width: 1, Height: 1, Faces.Length: 6 } && cubeInfo.Faces!.Select((f, i) => f[0] == i).All(b => b),
            "TJ01 version 2 cube {dimension cube, faces[6] base64} passes the converter rules and keeps the face order");

        byte[][] fullFaces = [.. Enumerable.Range(0, 6).Select(f => Enumerable.Repeat(new byte[] { (byte)f, 1, 2, 255 }, 4).SelectMany(x => x).ToArray())];
        byte[][] smallFaces = [.. Enumerable.Range(0, 6).Select(f => new byte[] { (byte)(f + 20), 3, 4, 255 })];
        var mipCube = Neutral.Texture(T6ContentPlugin.WriteCubeTextureDocument(new T6DecodedCube(2, fullFaces, [fullFaces, smallFaces])));
        report.Expect(mipCube.Mips is { Length: 2 } && mipCube.Mips[1].Select((f, i) => f.SequenceEqual(smallFaces[i])).All(x => x),
            "TJ01 v3 carries authored cube mip face order and texels");

        var empty = new T6World { MapName = "mp_empty" };
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteWorldDocument(empty, "mp_empty", 1, 1, ulong.MaxValue, out _),
            "WJ01 refuses a world without surfaces");
        var broken = new T6World { MapName = "mp_broken" };
        broken.Vertices.Add(new(Vector3.Zero, Vector3.UnitZ, Vector2.Zero));
        broken.Indices.AddRange([0, 0, 5]);
        broken.Surfaces.Add(new(0, 3, "m"));
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteWorldDocument(broken, "mp_broken", 1, 1, ulong.MaxValue, out _),
            "WJ01 refuses an out-of-range index");
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, 64, out _),
            "WJ01 serialization stops at its byte bound");
        report.Expect(typed.StaticMeshInstances.Count == 0 && !Encoding.UTF8.GetString(document).Contains("staticMeshInstances"),
            "a world without static mesh instances stays WJ01 version 1");

        StaticMeshShapeChecks(report, world, web, camel);
    }

    // Static meshes: SJ01 documents, WJ01 version 2 staticMeshInstances, and which placements are instanced.
    static void StaticMeshShapeChecks(Report report, T6World world, JsonSerializerOptions web, JsonSerializerOptions camel)
    {
        var mesh = new T6StaticMesh { Name = "P6_Crate.Wood" };
        mesh.Vertices.Add(new(new Vector3(0, 0, 0), Vector3.UnitZ, new Vector2(0, 0)));
        mesh.Vertices.Add(new(new Vector3(8, 0, 0), Vector3.UnitZ, new Vector2(1, 0)));
        mesh.Vertices.Add(new(new Vector3(0, 8, 0), Vector3.UnitZ, new Vector2(0, 1)));
        mesh.Vertices.Add(new(new Vector3(8, 8, 0), Vector3.UnitZ, new Vector2(1, 1)));
        mesh.Vertices.Add(new(new Vector3(0, 0, 8), Vector3.UnitX, new Vector2(0, 0)));
        mesh.Indices.AddRange([0, 1, 2, 2, 1, 3, 4, 4, 4]);
        mesh.Sections.Add(new(0, 6, "mtl_crate"));
        mesh.Sections.Add(new(6, 3, "Mtl_Crate_Decal"));
        mesh.Sections.Add(new(0, 3, "MTL_CRATE"));
        string identity = T6ContentPlugin.StaticMeshIdentity(mesh.Name);
        report.Expect(identity == "models/t6content/xmodels/p6_crate%2ewood" && T6ContentPlugin.CanonicalIdentity(identity) == identity,
            "static mesh identities are canonical, under models/t6content/xmodels/, with '.' escaped");

        byte[] sj01 = T6ContentPlugin.WriteStaticMeshDocument(mesh, identity);
        var info = report.Try(() => Neutral.StaticMesh(sj01), "SJ01 passes the converter rules");
        report.Expect(info is { Path: var path, Sections: 3, Vertices: 5, Indices: 9 } && path == identity &&
            info.MaterialSlots.SequenceEqual([T6ContentPlugin.MaterialIdentity("mtl_crate"), T6ContentPlugin.MaterialIdentity("Mtl_Crate_Decal")]),
            "SJ01 has one section per XSurface and one slot per distinct material (case-insensitive T6 names)");
        report.Expect(info is { NativeLowerBound: > 0 } && info.NativeLowerBound == (4UL + 1 + 3) * 64 + 12 * 4,
            $"SJ01 MDL0 lower bound counts each section's compacted vertices ({info?.NativeLowerBound})");
        var typedMesh = JsonSerializer.Deserialize<StaticMeshImportDocument>(sj01, web)!;
        report.Expect(typedMesh is { Version: 1, RenderCollision: false, CollisionTriangles: null, SurfaceProp: null } &&
            typedMesh.Path == identity && typedMesh.Vertices.Count == 5 && typedMesh.Vertices.All(v => v.Length == 8) &&
            typedMesh.Indices.Count == 9 && typedMesh.Sections is [{ FirstIndex: 0, IndexCount: 6, MaterialSlot: 0 },
                { FirstIndex: 6, IndexCount: 3, MaterialSlot: 1 }, { FirstIndex: 0, IndexCount: 3, MaterialSlot: 0 }] &&
            typedMesh.MaterialSlots.Count == 2,
            "SJ01 round-trips into Ferrite.StaticMeshImportDocument (no collision: static models do not collide)");
        var meshReference = new StaticMeshImportDocument
        {
            Path = "m", Vertices = [[0, 0, 0, 0, 0, 1, 0, 0]], Indices = [0], Sections = [new()], MaterialSlots = ["x"],
            CollisionTriangles = [[[0, 0, 0], [1, 0, 0], [0, 1, 0]]], SurfaceProp = "default",
        };
        using (var referenceJson = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(meshReference, camel)))
        using (var written = JsonDocument.Parse(sj01))
        {
            report.Expect(Keys(written.RootElement).IsSubsetOf(Keys(referenceJson.RootElement)) &&
                Keys(written.RootElement.GetProperty("sections")[0]).SetEquals(Keys(referenceJson.RootElement.GetProperty("sections")[0])),
                "SJ01 keys are StaticMeshImportDocument/StaticMeshImportSection keys");
        }
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteStaticMeshDocument(new T6StaticMesh { Name = "empty" }, "models/x"),
            "SJ01 refuses a mesh without sections");

        // SJ01 v2: a mesh with a retail colour other than opaque white carries vertexColors (one [R,G,B,A]
        // per vertex); an all-white mesh stays v1 with no colour field.
        var tinted = new T6StaticMesh { Name = "P6_Rock.Tinted" };
        tinted.Vertices.Add(new(new Vector3(0, 0, 0), Vector3.UnitZ, new Vector2(0, 0)));
        tinted.Vertices.Add(new(new Vector3(8, 0, 0), Vector3.UnitZ, new Vector2(1, 0), R: 200, G: 100, B: 50, A: 255));
        tinted.Vertices.Add(new(new Vector3(0, 8, 0), Vector3.UnitZ, new Vector2(0, 1)));
        tinted.Indices.AddRange([0, 1, 2]);
        tinted.Sections.Add(new(0, 3, "mtl_rock"));
        byte[] sj02 = T6ContentPlugin.WriteStaticMeshDocument(tinted, T6ContentPlugin.StaticMeshIdentity(tinted.Name));
        report.Try(() => Neutral.StaticMesh(sj02), "SJ01 v2 with vertexColors passes the converter rules");
        using (var tintedJson = JsonDocument.Parse(sj02))
        {
            var root = tintedJson.RootElement;
            report.Expect(root.GetProperty("version").GetUInt32() == 2, "a tinted mesh emits SJ01 version 2");
            var colors = root.GetProperty("vertexColors").EnumerateArray().ToArray();
            report.Expect(colors.Length == 3 && colors[0].EnumerateArray().Select(e => e.GetByte()).SequenceEqual(new byte[] { 255, 255, 255, 255 }) &&
                colors[1].EnumerateArray().Select(e => e.GetByte()).SequenceEqual(new byte[] { 200, 100, 50, 255 }),
                "SJ01 v2 vertexColors round-trip the decoded bytes (white default, tinted sample)");
        }
        using (var whiteJson = JsonDocument.Parse(sj01))
        {
            report.Expect(whiteJson.RootElement.GetProperty("version").GetUInt32() == 1 &&
                !whiteJson.RootElement.TryGetProperty("vertexColors", out _),
                "an all-white mesh stays SJ01 version 1 with no colour field");
        }

        // Source DecN4 is retained without normalisation; paired original static VS/PS uses cross(N,T) * source sign.
        Vector4 decodedTangent = T6WorldGeometry.DecodeStaticTangent(255u | (128u << 10), -1f);
        report.Expect(decodedTangent == new Vector4(255f / 511f, 128f / 511f, 0f, -1f),
            "static tangent retains signed packed components and shader handedness");
        report.Throws<InvalidDataException>(() => T6WorldGeometry.DecodeStaticTangent(511, 0f), "zero source binormal sign is refused");
        report.Throws<InvalidDataException>(() => T6WorldGeometry.DecodeStaticTangent(511, float.NaN), "nonfinite source binormal sign is refused");
        for (int i = 0; i < tinted.Vertices.Count; ++i)
            tinted.Vertices[i] = tinted.Vertices[i] with { Tangent = decodedTangent };
        byte[] sj03 = T6ContentPlugin.WriteStaticMeshDocument(tinted, T6ContentPlugin.StaticMeshIdentity(tinted.Name));
        byte[] sj03Binary = T6ContentPlugin.WriteStaticMeshContainer(tinted, T6ContentPlugin.StaticMeshIdentity(tinted.Name));
        report.Try(() => Neutral.StaticMesh(sj03Binary), "SJ01 v3 binary tangent stream passes the converter rules");
        using (var tangentJson = JsonDocument.Parse(sj03))
        using (var expandedTangentJson = JsonDocument.Parse(Neutral.ExpandStaticMeshContainer(sj03Binary)))
        {
            var root = tangentJson.RootElement;
            report.Expect(root.GetProperty("version").GetInt32() == 3 && root.GetProperty("vertexColors")[1][0].GetByte() == 200 &&
                root.GetProperty("tangents")[0][0].GetSingle() == decodedTangent.X &&
                root.GetProperty("tangents").GetRawText() == expandedTangentJson.RootElement.GetProperty("tangents").GetRawText(),
                "SJ01 v3 preserves authored raw tangents, handedness and existing colour stream in both transports");
        }
        tinted.Vertices[0] = tinted.Vertices[0] with { Tangent = default };
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteStaticMeshDocument(tinted, "models/x"), "partial authored tangent stream is refused");
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteStaticMeshContainer(tinted, "models/x"), "binary partial authored tangent stream is refused");

        // The same WJ01 v4 world plus two placements of the mesh.
        world.StaticMeshes.Add(mesh.Name, mesh);
        var forward = new Vector3(0, 1, 0);
        var left = new Vector3(-1, 0, 0);
        world.StaticMeshInstances.Add(new(mesh.Name, new Vector3(10, 20, 30), forward, left, Vector3.UnitZ, 1.5f));
        world.StaticMeshInstances.Add(new(mesh.Name, new Vector3(-5, 0, 2), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f));
        world.Entities.Add(new Dictionary<string, string> { ["classname"] = "physics_mesh_object", ["model"] = "y" });
        byte[] document = T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, ulong.MaxValue, out var stats);
        var worldInfo = report.Try(() => Neutral.World(document), "WJ01 version 4 passes the converter rules");
        report.Expect(worldInfo is { Version: 4, Instances: 2 } && stats.StaticMeshInstances == 2 &&
            worldInfo.Meshes.SetEquals([identity]) && stats.EntitiesDropped == 3,
            "WJ01 with instances and query brushes has one Model dependency per distinct mesh (model-bearing prop entities dropped)");
        var typed = JsonSerializer.Deserialize<WorldImportDocument>(document, web)!;
        report.Expect(typed.Version == 4 && typed.StaticMeshInstances is [var first, _] && first.Mesh == identity &&
            first.Origin.SequenceEqual([10f, 20f, 30f]) && first.Axes[0].SequenceEqual([0f, 1f, 0f]) &&
            first.Axes[1].SequenceEqual([-1f, 0f, 0f]) && first.Axes[2].SequenceEqual([0f, 0f, 1f]) && first.Scale == 1.5f &&
            !first.Collision && first.Targetname is null,
            "staticMeshInstances round-trip into WorldImportStaticMeshInstance (axes = forward, left, up; collision false)");
        var instanceReference = new WorldImportStaticMeshInstance { Targetname = "t" };
        using (var referenceJson = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(instanceReference, camel)))
        using (var written = JsonDocument.Parse(document))
        {
            report.Expect(Keys(written.RootElement.GetProperty("staticMeshInstances")[0]).IsSubsetOf(Keys(referenceJson.RootElement)),
                "staticMeshInstances keys are WorldImportStaticMeshInstance keys");
        }
        world.StaticMeshInstances.Add(new("not_extracted", Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1));
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, ulong.MaxValue, out _),
            "WJ01 refuses an instance of a mesh it does not carry");

        // R_DrawStaticModelDrawSurfPlacement draws any placement matrix; the instance form takes rigid right-handed
        // placements with a uniform scale in [0.001, 1024], and every other one is baked.
        var cases = new (Vector3 F, Vector3 L, Vector3 U, float Scale, T6WorldGeometry.PlacementForm Form, string What)[]
        {
            (forward, left, Vector3.UnitZ, 1, T6WorldGeometry.PlacementForm.Instance, "a rotation"),
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1024, T6WorldGeometry.PlacementForm.Instance, "scale 1024"),
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.001f, T6WorldGeometry.PlacementForm.Instance, "scale 0.001"),
            (new Vector3(1.0009f, 0, 0), Vector3.UnitY, Vector3.UnitZ, 1, T6WorldGeometry.PlacementForm.Instance, "an axis 1e-3 long"),
            (Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ, 1, T6WorldGeometry.PlacementForm.Mirrored, "a mirror"),
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, -1, T6WorldGeometry.PlacementForm.Mirrored, "a negative scale"),
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1025, T6WorldGeometry.PlacementForm.ScaleOutOfRange, "scale 1025"),
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.0009f, T6WorldGeometry.PlacementForm.ScaleOutOfRange, "scale 0.0009"),
            (new Vector3(2, 0, 0), Vector3.UnitY, Vector3.UnitZ, 1, T6WorldGeometry.PlacementForm.NonRigid, "a stretched axis"),
            (Vector3.Normalize(new Vector3(1, 0.01f, 0)), Vector3.UnitY, Vector3.UnitZ, 1, T6WorldGeometry.PlacementForm.NonRigid, "a shear"),
        };
        foreach (var c in cases)
            report.Expect(T6WorldGeometry.Instanceable(c.F, c.L, c.U, c.Scale) == c.Form, $"{c.What} is {c.Form}");
    }

    static HashSet<string> Keys(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

    static void IdentityChecks(Report report)
    {
        report.Expect(T6ContentPlugin.EncodeName("Mc/Mtl_Test.Wall") == "mc%2fmtl_test%2ewall",
            "material names lowercase and escape '/' and '.'");
        report.Expect(T6ContentPlugin.EncodeName("~$white-X_9") == "~$white-x_9", "[a-z0-9_~$-] pass through");
        report.Expect(T6ContentPlugin.EncodeName("foo_vmt") == "foo%5fvmt" &&
            T6ContentPlugin.EncodeName("a%b:c") == "a%25b%3ac", "'_vmt' endings, '%' and ':' are escaped");
        string identity = T6ContentPlugin.TextureIdentity("~-gTest_Image");
        report.Expect(identity.StartsWith("materials/", StringComparison.Ordinal) &&
            T6ContentPlugin.CanonicalIdentity(identity) == identity && !Path.HasExtension(identity),
            "texture identities are canonical, extensionless and under materials/");
        // Asset identity contract V2: the public asset id, standard FNV-1a 64 offset basis 14695981039346656037
        // (flat_external_content_provider_factory.hpp). Fnv64 below is an independent oracle.
        report.Expect(T6ContentPlugin.AssetIdentity("") == 14695981039346656037UL &&
            T6ContentPlugin.AssetIdentity("mp_raid") == Fnv64("mp_raid") &&
            T6ContentPlugin.AssetIdentity(T6ContentPlugin.CollisionMaterialIdentity) ==
                Fnv64(T6ContentPlugin.CollisionMaterialIdentity),
            "asset ids are runtime_external_content_asset_identity_v2 (standard FNV-1a 64, zero normalized to 1)");
        report.Expect(T6ContentPlugin.SourceChecksum("a"u8) == 0xe40c292cU, "source checksum is FNV-1a 32 (known answer)");
    }

    // ---------------------------------------------------------------------------------------------------------
    // Start and the GAME redirect.

    static string MakeGameRoot(string temp, string name, string? mainRedirect, string? parentRedirect)
    {
        string main = Path.Combine(temp, name, "main");
        Directory.CreateDirectory(main);
        if (mainRedirect is not null)
            File.WriteAllText(Path.Combine(main, T6ContentPlugin.GameDirectoryFile), mainRedirect + Environment.NewLine);
        if (parentRedirect is not null)
            File.WriteAllText(Path.Combine(temp, name, T6ContentPlugin.GameDirectoryFile), parentRedirect);
        return main;
    }

    static void RedirectChecks(Report report, string install, string temp)
    {
        var fresh = new T6ContentPlugin();
        report.Expect(fresh.Enumerate(Request.World("", WNP1)).Count == 0 &&
            fresh.Resolve(Request.World("mp_raid", 0)) == new ExternalContentResolution(2, 1, 0) &&
            fresh.Capture(Request.World("mp_raid", 0), ExternalContentCaptureKind.World, Limits.World).Result ==
                new ExternalContentResolution(2, 1, 0),
            "an unstarted plugin answers empty/NotFound without throwing");
        report.Throws<ArgumentNullException>(() => fresh.Start(null!), "Start(null) throws ArgumentNullException");
        report.Throws<ArgumentNullException>(() => fresh.Enumerate(null!), "Enumerate(null) throws ArgumentNullException");
        report.Throws<ArgumentNullException>(() => fresh.Resolve(null!), "Resolve(null) throws ArgumentNullException");
        report.Throws<ArgumentNullException>(() => fresh.Capture(null!, ExternalContentCaptureKind.World, Limits.World),
            "Capture(null request) throws ArgumentNullException");
        report.Throws<ArgumentNullException>(() => fresh.Capture(Request.World("mp_raid", 0),
            ExternalContentCaptureKind.World, null!), "Capture(null limits) throws ArgumentNullException");

        static (T6ContentPlugin Plugin, Host Host) Started(string main)
        {
            var plugin = new T6ContentPlugin();
            var host = new Host(plugin);
            host.Start(main);
            return (plugin, host);
        }

        var (viaMain, _) = Started(MakeGameRoot(temp, "redirect-main", install, null));
        report.Expect(viaMain.InstallRoot == install && viaMain.MapNames.Count > 0,
            $"main/GameDirectory.txt mounts the install: {viaMain.InstallDiagnostic}");
        report.Expect(viaMain.Language == "english", $"language from localization_mp.txt/localization.txt: '{viaMain.Language}'");
        report.Expect(viaMain.MapNames.All(T6ContentPlugin.IsMapName) &&
            viaMain.MapNames.All(m => File.Exists(Path.Combine(install, "zone", "all", m + ".ff"))),
            $"maps are zone/all/mp_*.ff without *_load ({viaMain.MapNames.Count})");

        var (viaParent, _) = Started(MakeGameRoot(temp, "redirect-parent", null, install));
        report.Expect(viaParent.InstallRoot == install, $"GameDirectory.txt beside main/ mounts: {viaParent.InstallDiagnostic}");

        string relativeMain = MakeGameRoot(temp, "redirect-relative", "", null);
        File.WriteAllText(Path.Combine(relativeMain, T6ContentPlugin.GameDirectoryFile), Path.GetRelativePath(relativeMain, install));
        var (viaRelative, _) = Started(relativeMain);
        report.Expect(viaRelative.InstallRoot == install, $"a relative redirect resolves against its file: {viaRelative.InstallDiagnostic}");

        string bogusMain = MakeGameRoot(temp, "redirect-env", Path.Combine(temp, "no-such-install"), install);
        Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, install);
        var (viaVariable, _) = Started(bogusMain);
        Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, null);
        report.Expect(viaVariable.InstallRoot == install, $"T6_GAME_DIR takes precedence: {viaVariable.InstallDiagnostic}");

        var (bogus, bogusHost) = Started(bogusMain);
        report.Expect(bogus.InstallRoot is null && bogusHost.Enumerate(Request.World("", WNP1)).Count == 0 &&
            bogusHost.Resolve(Request.World("mp_raid", 0)).Status == 2,
            $"a misconfigured redirect starts empty (not faulted): {bogus.InstallDiagnostic}");
        viaMain.Stop();
        report.Expect(viaMain.Enumerate(Request.World("", WNP1)).Count == 0, "Stop releases the mount");
    }

    static void InstallDiscoveryChecks(Report report, string install, string temp)
    {
        // 1. ParseLibraryFoldersVdf: escaped paths, comments, case-insensitive deduplication.
        const string sampleVdf = """
            // Steam library folders
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "label"		""
                    "apps"
                    {
                        "202990"		"12345"
                    }
                }
                "1"
                {
                    "path"		"D:\\Games\\SteamLibrary"
                }
                "2"
                {
                    "path"		"d:\\games\\steamlibrary"
                }
                "3"
                {
                    "path"		""
                }
            }
            """;
        var parsed = T6InstallLocator.ParseLibraryFoldersVdf(sampleVdf);
        report.Expect(parsed.Count == 2 &&
            parsed[0] == @"C:\Program Files (x86)\Steam" &&
            parsed[1] == @"D:\Games\SteamLibrary",
            $"ParseLibraryFoldersVdf unescapes and deduplicates paths ({string.Join(", ", parsed)})");

        // 2. Steam manifest priority: appmanifest_202990.acf beats an earlier manifest-less stray copy.
        string steamTestRoot = Path.Combine(temp, "steam-priority");
        string strayLib = Path.Combine(steamTestRoot, "lib-stray");
        string manifestLib = Path.Combine(steamTestRoot, "lib-manifest");
        string strayInstall = Path.Combine(strayLib, "steamapps", "common", "Call of Duty Black Ops II");
        string manifestInstall = Path.Combine(manifestLib, "steamapps", "common", "Call of Duty Black Ops II");
        Directory.CreateDirectory(Path.Combine(strayInstall, "zone", "all"));
        Directory.CreateDirectory(Path.Combine(manifestInstall, "zone", "all"));
        File.WriteAllText(Path.Combine(manifestLib, "steamapps", "appmanifest_202990.acf"), "\"AppState\" {}");

        string? preferred = T6InstallLocator.FindInstallInLibraries([strayLib, manifestLib]);
        report.Expect(string.Equals(preferred, Path.GetFullPath(manifestInstall), StringComparison.OrdinalIgnoreCase),
            $"Steam discovery prefers appmanifest_202990.acf over stray copy ({preferred})");

        string? fallbackOnly = T6InstallLocator.FindInstallInLibraries([strayLib]);
        report.Expect(string.Equals(fallbackOnly, Path.GetFullPath(strayInstall), StringComparison.OrdinalIgnoreCase),
            $"Steam discovery falls back to manifest-less copy when no manifest exists ({fallbackOnly})");

        // 3. Resolve precedence: UserConfigFile, SteamAutoDetected, and allowAutoDetect: false.
        var savedSteamOverride = T6InstallLocator.TestSteamOverride;
        var savedUserConfigOverride = T6InstallLocator.TestUserConfigPathOverride;
        var savedEngineOverride = T6ContentPlugin.TestEngineAvailableOverride;
        var savedInteractiveOverride = T6ContentPlugin.TestUserInteractiveOverride;
        var savedPickerOverride = T6InstallFolderPicker.TestPickerOverride;
        var savedRetryOverride = T6InstallFolderPicker.TestRetryOverride;
        string[] envVarsToRestore =
        [
            T6ContentPlugin.StaticInspectionMapVariable,
            "T6_NO_INSTALL_PROMPT",
            "CI",
            "GITHUB_ACTIONS",
            "TF_BUILD",
            "T6_UI_SCRIPT",
            "T6_PROFILE_AUTOJOIN",
        ];
        var savedEnv = envVarsToRestore.ToDictionary(v => v, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        try
        {
            string emptyMain = MakeGameRoot(temp, "resolve-auto", null, null);
            string userConfigFile = Path.Combine(temp, "user-config", T6InstallLocator.GameDirectoryFile);
            T6InstallLocator.TestUserConfigPathOverride = userConfigFile;
            T6InstallLocator.TestSteamOverride = () => install;

            var autoResolved = T6InstallLocator.Resolve(emptyMain);
            report.Expect(autoResolved.Kind == T6InstallRedirectKind.SteamAutoDetected &&
                autoResolved.Install == Path.GetFullPath(install),
                $"Resolve falls back to SteamAutoDetected when unconfigured ({autoResolved.Kind})");

            var noAutoResolved = T6InstallLocator.Resolve(emptyMain, allowAutoDetect: false);
            report.Expect(noAutoResolved.Kind == T6InstallRedirectKind.GameRoot,
                $"Resolve(allowAutoDetect: false) skips Steam auto-detection ({noAutoResolved.Kind})");

            T6InstallLocator.WriteUserRedirect(install);
            var userResolved = T6InstallLocator.Resolve(emptyMain);
            report.Expect(userResolved.Kind == T6InstallRedirectKind.UserConfigFile &&
                userResolved.Install == Path.GetFullPath(install),
                $"UserConfigFile takes precedence over SteamAutoDetected ({userResolved.Kind})");

            // 4. ShouldPromptForInstall headless / CI / CLI suppression.
            foreach (string v in envVarsToRestore)
                Environment.SetEnvironmentVariable(v, null);
            var cleanContext = new GamePluginContext([], 1, 0);

            T6ContentPlugin.TestEngineAvailableOverride = null;
            T6ContentPlugin.TestUserInteractiveOverride = () => true;
            report.Expect(!T6ContentPlugin.ShouldPromptForInstall(cleanContext, isStaticInspection: false),
                "ShouldPromptForInstall is false when Engine.IsAvailable is false");

            T6ContentPlugin.TestEngineAvailableOverride = () => true;
            report.Expect(T6ContentPlugin.ShouldPromptForInstall(cleanContext, isStaticInspection: false),
                "ShouldPromptForInstall is true for an interactive engine launch with no suppression flags");
            report.Expect(!T6ContentPlugin.ShouldPromptForInstall(cleanContext, isStaticInspection: true),
                "ShouldPromptForInstall is false for static inspection");

            T6ContentPlugin.TestUserInteractiveOverride = () => false;
            report.Expect(!T6ContentPlugin.ShouldPromptForInstall(cleanContext, isStaticInspection: false),
                "ShouldPromptForInstall is false when not UserInteractive");
            T6ContentPlugin.TestUserInteractiveOverride = () => true;

            foreach (var (envName, envVal) in new (string, string)[]
            {
                (T6ContentPlugin.StaticInspectionMapVariable, "zm_transit"),
                ("T6_NO_INSTALL_PROMPT", "1"),
                ("CI", "true"),
                ("GITHUB_ACTIONS", "true"),
                ("TF_BUILD", "True"),
                ("T6_UI_SCRIPT", "smoke.txt"),
                ("T6_PROFILE_AUTOJOIN", "1"),
            })
            {
                Environment.SetEnvironmentVariable(envName, envVal);
                report.Expect(!T6ContentPlugin.ShouldPromptForInstall(cleanContext, isStaticInspection: false),
                    $"ShouldPromptForInstall is suppressed by {envName}={envVal}");
                Environment.SetEnvironmentVariable(envName, null);
            }

            foreach (string flag in new[]
            {
                "--frames=60", "--screenshot", "--screenshot-path=x.bmp", "--ui-screenshot=x.bmp",
                "--input-script=a.txt", "--headless", "--connect=127.0.0.1", "+map", "--map=mp_raid",
            })
            {
                var flagged = cleanContext with { CommandLine = [flag] };
                report.Expect(!T6ContentPlugin.ShouldPromptForInstall(flagged, isStaticInspection: false),
                    $"ShouldPromptForInstall is suppressed by CLI flag '{flag}'");
            }

            // 5. Interactive folder picker flow via TestPickerOverride / TestRetryOverride.
            T6InstallLocator.TestUserConfigPathOverride = "";
            T6InstallLocator.TestSteamOverride = () => null;
            T6ContentPlugin.TestEngineAvailableOverride = () => true;
            T6ContentPlugin.TestUserInteractiveOverride = () => true;

            // 5a. Cancel leaves InstallRoot null.
            string cancelMain = MakeGameRoot(temp, "picker-cancel", null, null);
            T6InstallFolderPicker.TestPickerOverride = (_, _) => null;
            T6InstallFolderPicker.TestRetryOverride = _ => false;
            var cancelPlugin = new T6ContentPlugin();
            new Host(cancelPlugin).Start(cancelMain);
            report.Expect(cancelPlugin.InstallRoot is null &&
                cancelPlugin.InstallDiagnostic.Contains("cancelled", StringComparison.OrdinalIgnoreCase),
                $"cancelled folder picker leaves InstallRoot null ({cancelPlugin.InstallDiagnostic})");
            cancelPlugin.Stop();

            // 5b. Invalid folder -> retry -> valid folder mounts and persists GameDirectory.txt.
            string retryMain = MakeGameRoot(temp, "picker-retry", null, null);
            string invalidDir = Path.Combine(temp, "picker-invalid");
            Directory.CreateDirectory(invalidDir);
            int pickCalls = 0, retryCalls = 0;
            T6InstallFolderPicker.TestPickerOverride = (_, _) => ++pickCalls == 1 ? invalidDir : install;
            T6InstallFolderPicker.TestRetryOverride = _ => { ++retryCalls; return true; };
            var retryPlugin = new T6ContentPlugin();
            new Host(retryPlugin).Start(retryMain);
            string persistedFile = Path.Combine(retryMain, T6InstallLocator.GameDirectoryFile);
            report.Expect(pickCalls == 2 && retryCalls == 1 &&
                retryPlugin.InstallRoot == Path.GetFullPath(install) &&
                File.Exists(persistedFile) &&
                File.ReadAllText(persistedFile).Trim() == Path.GetFullPath(install),
                $"picker retry mounts valid install and persists {persistedFile} ({retryPlugin.InstallDiagnostic})");
            retryPlugin.Stop();

            // 5c. Misconfigured explicit redirect must NOT invoke folder picker.
            string misconfiguredMain = MakeGameRoot(temp, "picker-misconfigured", Path.Combine(temp, "does-not-exist"), null);
            int unexpectedPickCalls = 0;
            T6InstallFolderPicker.TestPickerOverride = (_, _) => { ++unexpectedPickCalls; return install; };
            var misconfiguredPlugin = new T6ContentPlugin();
            new Host(misconfiguredPlugin).Start(misconfiguredMain);
            report.Expect(unexpectedPickCalls == 0 && misconfiguredPlugin.InstallRoot is null,
                $"misconfigured explicit redirect does not invoke folder picker ({misconfiguredPlugin.InstallDiagnostic})");
            misconfiguredPlugin.Stop();
        }
        finally
        {
            T6InstallLocator.TestSteamOverride = savedSteamOverride;
            T6InstallLocator.TestUserConfigPathOverride = savedUserConfigOverride;
            T6ContentPlugin.TestEngineAvailableOverride = savedEngineOverride;
            T6ContentPlugin.TestUserInteractiveOverride = savedInteractiveOverride;
            T6InstallFolderPicker.TestPickerOverride = savedPickerOverride;
            T6InstallFolderPicker.TestRetryOverride = savedRetryOverride;
            foreach (var (name, value) in savedEnv)
                Environment.SetEnvironmentVariable(name, value);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // The engine's runtime flow for one map, then the negative cases.

    static void ContractChecks(Report report, string install, string temp, string? requestedMap, T6ContentPlugin plugin)
    {
        var host = new Host(plugin);
        host.Start(MakeGameRoot(temp, "contract", install, null));

        // 1. Enumerate Domain 1 / WNP1 / subtype 0 / identity "" (enumerate_world_products).
        var worldQuery = Request.World("", WNP1);
        var candidates = host.Enumerate(worldQuery);
        report.Expect(Engine.Candidates(worldQuery, candidates, report), $"world candidates are canonical ({candidates.Count})");
        string map = requestedMap ?? (candidates.Any(c => c.Identity == "mp_raid") ? "mp_raid" : candidates.FirstOrDefault()?.Identity ?? "");
        report.Expect(candidates.Count(c => c.Identity == map) == 1, $"'{map}' is enumerated exactly once");
        if (candidates.All(c => c.Identity != map))
            return;
        report.Info($"map {map}: {Path.Combine(install, "zone", "all", map + ".ff")}");
        report.Expect(host.Enumerate(worldQuery with { PathId = "OTHER" }).Count == 0, "another PathId enumerates nothing");

        // 2. Source evidence: Domain 1, FourCC 0, representation "".
        var sourceRequest = Request.World(map, 0);
        report.Expect(host.Resolve(sourceRequest, report) == new ExternalContentResolution(1, 2, 2),
            "source evidence resolves Present/Authoritative/Archive");
        var source = host.Capture(sourceRequest, ExternalContentCaptureKind.World, Limits.World, 1, report);
        byte[] fastfile = File.ReadAllBytes(Path.Combine(install, "zone", "all", map + ".ff"));
        uint checksum = Fnv32(fastfile);
        report.Expect(source.Result == new ExternalContentResolution(9, 2, 2, (ulong)fastfile.Length, (ulong)fastfile.Length) &&
            source.Records is [{ Role: 1, Storage: 2, FourCC: 0 } evidence] && evidence.Payload.AsSpan().SequenceEqual(fastfile),
            $"source evidence is Produced (9,2,2), role 1, FourCC 0, the raw fastfile ({fastfile.Length} bytes, fnv32 {checksum:x8})");

        // 3. The world product.
        var worldRequest = Request.World(map, WNP1);
        report.Expect(host.Resolve(worldRequest, report) == new ExternalContentResolution(1, 2, 4),
            "world product resolves Present/Authoritative/Generated");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var worldCapture = host.Capture(worldRequest, ExternalContentCaptureKind.World, Limits.World, 2, report);
        Neutral.WorldInfo? world = null;
        if (report.ExpectProduced(worldCapture, plugin, "world WJ01") &&
            worldCapture.Records is [{ Role: 2, Storage: 4 } worldRecord])
        {
            world = report.Try(() => Neutral.World(worldRecord.Payload), "WJ01 passes the converter rules");
            if (world is not null)
            {
                report.Info($"WJ01 v{world.Version} {worldRecord.Payload.Length / (double)MiB:F1} MiB in {watch.ElapsedMilliseconds} ms: " +
                    $"{world.Vertices} vertices, {world.Indices / 3} triangles, {world.Surfaces} surfaces, " +
                    $"{world.CollisionTriangles} collision triangles, {world.Entities} entities, {world.Spawns} spawns, " +
                    $"{world.Materials.Count} materials, {world.Instances} static mesh instances of {world.Meshes.Count} meshes");
                report.Expect((ulong)worldRecord.Payload.Length < T6ContentPlugin.MaximumTransportPayloadBytes / (plugin.IsStaticInspection ? 1UL : 2UL),
                    plugin.IsStaticInspection ? $"inspection WJ01 fits the actual {T6ContentPlugin.MaximumTransportPayloadBytes}-byte transport budget" :
                    $"WJ01 is below half the managed transport's {T6ContentPlugin.MaximumTransportPayloadBytes} bytes");
                report.Expect(world.LogicalName == map, "WJ01 logicalName is the map name");
                report.Expect(world.InputByteCount == (ulong)fastfile.Length && world.InputChecksum == checksum,
                    "WJ01 inputByteCount/inputChecksum equal the source evidence size and FNV-1a 32");
                report.Expect(plugin.IsStaticInspection ? world.Spawns == 0 : world.Spawns > 0,
                    plugin.IsStaticInspection ? "inspection WJ01 has no gameplay player spawn" : "WJ01 has player spawns");
            }
        }

        // 4. Authored world content (kind 3): identity "", asset id 0, Domain 1, the selected PathId.
        var authored = new Request("", "", "GAME", 1, 0, 0, 0, 0, 0);
        var authoredCapture = host.Capture(authored, ExternalContentCaptureKind.WorldAuthored,
            Limits.Flat(512 * MiB, 512 * MiB, 1024 * MiB, 16384, 16384), 3, report);
        report.Expect(authoredCapture.Result == new ExternalContentResolution(9, 2, 4) && authoredCapture.Records.Count == 0,
            "kind 3 is Produced (9,2,4) with no records and zero sizes");

        // 5. Models (the world's static meshes), then materials, then each material's texture (NotFound textures are
        //    tolerated by the engine). Without a world product the chain runs over every material the plugin indexed
        //    from the map zone instead.
        if (world is not null)
        {
            var meshMaterials = ModelChain(report, plugin, host, world.Meshes, out int modelEdges);
            var materials = new SortedSet<string>(world.Materials, StringComparer.Ordinal);
            materials.UnionWith(meshMaterials);
            var textures = MaterialChain(report, plugin, host, materials, "world or static mesh material");
            // The runtime's capture closure (RuntimeLocalPlayCaptureLimits): Models + Materials + Textures together,
            // and one edge per world dependency, Model material slot and material texture.
            int assets = world.Meshes.Count + materials.Count + textures;
            int edges = world.Meshes.Count + world.Materials.Count + modelEdges + textures;
            report.Info($"dependency closure: {world.Meshes.Count} models + {materials.Count} materials " +
                $"({world.Materials.Count} world, {meshMaterials.Count} static mesh, {materials.Count - world.Materials.Count} only on meshes) + " +
                $"{textures} textures = {assets} assets (limit {MaximumDependencyAssets}); {edges} edges (limit {MaximumDependencyEdges})");
            report.Expect(assets <= MaximumDependencyAssets && edges <= MaximumDependencyEdges,
                "the dependency closure fits the runtime capture limits");
        }
        else
        {
            var indexed = host.Enumerate(Request.Content("", MAT0, 1)).Select(c => c.Identity).ToArray();
            if (indexed.Length > 1)
            {
                report.Info($"no world product: exercising all {indexed.Length} materials indexed from the '{map}' zone");
                MaterialChain(report, plugin, host, indexed, "zone material");
            }
            else
            {
                report.Pending("material/texture chain (the map zone's materials were not indexed)");
            }
        }

        if (map == "mp_raid")
            ReflectionProbeChecks(report, plugin, host);

        // The synthetic collision material is always served, in both spellings.
        foreach (string spelling in new[] { T6ContentPlugin.CollisionMaterialIdentity, T6ContentPlugin.CollisionMaterialIdentity + ".vmt" })
        {
            var request = Request.Content(spelling, MAT0, 1);
            report.Expect(host.Resolve(request, report).Status == 1, $"'{spelling}' resolves Present");
            var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            report.Expect(capture.Result.Status == 9 && capture.Records is [var r] && Neutral.Material(r.Payload) is
                { Texture: null } m && m.Path == spelling, $"'{spelling}' captures an untextured MJ01 whose path echoes the request");
        }

        Negatives(report, plugin, host, map, fastfile.Length, world is not null);
        if (!plugin.IsStaticInspection) SkeletalChecks(report, plugin, host);

        plugin.Stop();
        report.Expect(plugin.Enumerate(worldQuery).Count == 0 && plugin.Resolve(sourceRequest).Status == 2,
            "after Stop nothing is published");
    }

    // Every world Model dependency: Resolve Present, Capture an SJ01 that converts to MDL0 and echoes the request, then
    // the runtime's animation request of the same identity (ANM0, subtype 6), which must be NotFound. Returns the
    // union of the meshes' material slots and, in edges, the sum of each mesh's slot count.
    static SortedSet<string> ModelChain(Report report, T6ContentPlugin plugin, Host host, IReadOnlyCollection<string> meshes,
        out int edges)
    {
        var slots = new SortedSet<string>(StringComparer.Ordinal);
        int produced = 0, animationsNotFound = 0;
        edges = 0;
        long bytes = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (string identity in meshes)
        {
            var request = Request.Content(identity, MDL0, 5);
            var resolved = host.Resolve(request, report);
            if (resolved != new ExternalContentResolution(1, 2, 4))
            {
                report.Fail($"Model '{identity}' resolves ({resolved.Status},{resolved.Ownership},{resolved.Storage}); " +
                    "a world-declared Model must be Present (a missing one is fatal)");
                continue;
            }
            var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (!report.ExpectProduced(capture, plugin, $"Model '{identity}'", quiet: true) ||
                capture.Records is not [{ FourCC: SJ01 } record])
                continue;
            var info = report.Try(() => Neutral.StaticMesh(record.Payload), $"SJ01 '{identity}' passes the converter rules", quiet: true);
            if (info is null)
                continue;
            if (info.Path != identity)
                report.Fail($"SJ01 path '{info.Path}' does not echo '{identity}'");
            slots.UnionWith(info.MaterialSlots);
            edges += info.MaterialSlots.Count;
            bytes += record.Payload.Length;
            ++produced;

            var animation = Request.Content(identity, ANM0, 6);
            var animationCapture = host.Capture(animation, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (host.Resolve(animation, report) == new ExternalContentResolution(2, 1, 0) &&
                animationCapture.Result == new ExternalContentResolution(2, 1, 0) && animationCapture.Records.Count == 0)
                ++animationsNotFound;
            else
                report.Fail($"animation request of '{identity}' is not NotFound (2,1,0)");
        }
        report.Expect(produced == meshes.Count, $"every world Model is Produced as SJ01 -> MDL0 ({produced}/{meshes.Count}, " +
            $"{bytes / (double)MiB:F1} MiB in {watch.ElapsedMilliseconds} ms)");
        report.Expect(animationsNotFound == meshes.Count, $"every Model's ANM0 request is NotFound ({animationsNotFound})");
        if (meshes.FirstOrDefault() is { } some)
        {
            report.Expect(host.Resolve(Request.Content(some, MDL0, 0), report) == new ExternalContentResolution(1, 2, 4),
                "a Model request without a subtype resolves Present");
            report.Expect(host.Resolve(Request.Content(some, MAT0, 1), report).Status == 3 &&
                host.Resolve(Request.Content(some, TEX0, 2), report).Status == 3,
                "a static mesh identity requested as a material or texture is MissingRepresentation");
            report.Expect(host.Resolve(Request.Content(some, ANM0, 0), report) == new ExternalContentResolution(2, 1, 0),
                "an ANM0 request without a subtype is NotFound");
            var noRecords = host.Capture(Request.Content(some, MDL0, 5), ExternalContentCaptureKind.Content,
                Limits.Asset with { MaxRecords = 0 }, 2, report);
            report.Expect(noRecords.Result.Status == 7 && noRecords.Records.Count == 0, "Model with MaxRecords 0 is ResourceCapacityExceeded");
            var tiny = host.Capture(Request.Content(some, MDL0, 5), ExternalContentCaptureKind.Content,
                Limits.Asset with { MaxEncodedBytes = 1 }, 2, report);
            report.Expect(tiny.Result.Status == 6 && tiny.Records.Count == 0 && tiny.Result.RequiredOutputBytes > 1,
                $"Model with MaxEncodedBytes 1 is OutputCapacityExceeded (needs >= {tiny.Result.RequiredOutputBytes})");
            var listed = host.Enumerate(Request.Content("", MDL0, 5));
            report.Expect(Engine.Candidates(Request.Content("", MDL0, 5), listed, report) &&
                meshes.All(m => listed.Any(c => c.Identity == m)), $"Domain 2 MDL0 enumeration lists the world's meshes ({listed.Count})");
        }
        foreach (string identity in new[] { "models/t6content/xmodels/no_such_model", "models/other/thing" })
        {
            report.Expect(host.Resolve(Request.Content(identity, MDL0, 5), report) == new ExternalContentResolution(2, 1, 0) &&
                host.Resolve(Request.Content(identity, ANM0, 6), report) == new ExternalContentResolution(2, 1, 0),
                $"unknown Model '{identity}' is NotFound");
        }
        return slots;
    }

    static void ReflectionProbeChecks(Report report, T6ContentPlugin plugin, Host host)
    {
        const string name = "*reflection_probe23";
        string identity = T6ContentPlugin.TextureIdentity(name);
        report.Expect(identity == "materials/t6content/images/%2areflection_probe23",
            "authored reflection image names publish canonical provider identities");
        var request = Request.Content(identity, TEX0, 3);
        report.Expect(host.Resolve(request, report).Status == 1,
            "the live Raid code-sampler reflection cube resolves independently of material parameters");
        report.Expect(host.Resolve(Request.Content(identity, TEX0, 2), report).Status == 3,
            "the live reflection probe rejects a 2D representation request");
        var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
        if (!report.ExpectProduced(capture, plugin, "Raid reflection probe") || capture.Records is not [var record])
            return;
        var exported = report.Try(() => Neutral.Texture(record.Payload), "authored Raid reflection mip chain validates");
        if (exported?.Mips is not { Length: > 1 } levels)
        {
            report.Fail("the authored Raid reflection cube must retain its authored mip chain");
            return;
        }
        var database = plugin.Database ?? throw new InvalidDataException("live Raid database is unavailable");
        using var source = new T6ImageSource(plugin.InstallRoot!, plugin.Language);
        foreach (var zone in database.Zones) source.AddPacksForZone(zone);
        var authored = source.DecodeCube(database, name) ?? throw new InvalidDataException("authored Raid reflection pixels are unavailable");
        report.Expect(authored.Mips is { } mips && levels.Length == mips.Length &&
            levels.SelectMany((faces, level) => faces.Select((pixels, face) => pixels.AsSpan().SequenceEqual(mips[level][face]))).All(equal => equal),
            "all six reflection faces preserve every authored mip texel through the live provider capture");
        report.Info($"Raid reflection probe '{identity}': {exported.Width}x{exported.Height}, {levels.Length} authored levels");
    }

    // Returns the number of textures the closure captures (NotFound textures are omitted from it).
    static int MaterialChain(Report report, T6ContentPlugin plugin, Host host, IReadOnlyCollection<string> identities,
        string what)
    {
        var textures = new SortedSet<string>(StringComparer.Ordinal);
        var cubes = new SortedSet<string>(StringComparer.Ordinal);
        int materials = 0, legacy = 0;
        foreach (string identity in identities)
        {
            var request = Request.Content(identity, MAT0, 1);
            var resolved = host.Resolve(request, report);
            if (resolved.Status != 1)
            {
                report.Fail($"{what} '{identity}' resolves {resolved.Status} (a world material root must be Present)");
                continue;
            }
            var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (!report.ExpectProduced(capture, plugin, $"material '{identity}'", quiet: true) ||
                capture.Records is not [var record])
                continue;
            var info = report.Try(() => Neutral.Material(record.Payload), $"MJ01 '{identity}' passes the converter rules", quiet: true);
            if (info is null)
                continue;
            if (info.Path != identity)
                report.Fail($"MJ01 path '{info.Path}' does not echo '{identity}'");
            if (info.Texture is { } texture)
            {
                textures.Add(texture);
                if (!texture.StartsWith("materials/", StringComparison.Ordinal))
                    report.Fail($"texture identity '{texture}' is not under materials/ (legacy texture_request spelling)");
            }
            if (info.TextureCube is { } cube)
                cubes.Add(cube);
            ++materials;

            // Legacy world.cpp/material manager spelling: "<identity>.vmt", echoed, with a matching MJ01 path.
            string vmt = identity + ".vmt";
            var legacyRequest = Request.Content(vmt, MAT0, 1);
            var legacyCapture = host.Resolve(legacyRequest, report).Status == 1
                ? host.Capture(legacyRequest, ExternalContentCaptureKind.Content, Limits.Asset, 2, report)
                : null;
            if (legacyCapture is { Result.Status: 9, Records: [var legacyRecord] } &&
                Neutral.Material(legacyRecord.Payload).Path == vmt)
                ++legacy;
            else
                report.Fail($"legacy spelling '{vmt}' is not served with an echoing MJ01 path");
        }
        report.Expect(materials == identities.Count, $"every {what} is Produced as MJ01 ({materials}/{identities.Count})");
        report.Expect(legacy == identities.Count, $"every {what} is served under its legacy .vmt spelling ({legacy})");

        int produced = 0, missing = 0, failed = 0;
        long texels = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (string identity in textures)
        {
            var request = Request.Content(identity, TEX0, 2);
            if (host.Resolve(request, report).Status != 1)
            {
                report.Fail($"texture '{identity}' named by an MJ01 does not resolve Present");
                ++failed;
                continue;
            }
            var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (capture.Result.Status == 2)
            {
                ++missing;
                continue;
            }
            if (!report.ExpectProduced(capture, plugin, $"texture '{identity}'", quiet: true) || capture.Records is not [var record])
            {
                ++failed;
                continue;
            }
            var image = report.Try(() => Neutral.Texture(record.Payload), $"TJ01 '{identity}' passes the converter rules", quiet: true);
            if (image is null)
            {
                ++failed;
                continue;
            }
            texels += image.Rgba.LongLength / 4;
            ++produced;
        }
        report.Info($"textures: {produced} produced ({plugin.DefaultImageSubstitutions.Count} from default stubs), " +
            $"{missing} NotFound (tolerated), {failed} failed, {texels / 1e6:F1} Mtexels in {watch.ElapsedMilliseconds} ms");
        foreach (string name in plugin.DefaultImageSubstitutions.Order(StringComparer.Ordinal))
            report.Info($"  default-stub image (a copy of $white; no loaded zone defines it): {name}");
        if (plugin.Database is { } database)
            report.Info($"database: {database.Zones.Count} zones ({string.Join(", ", database.Zones.Select(z => z.Name))}), " +
                $"{database.AssetEntryCount} entries, {database.DefaultAssetCount} default stubs, " +
                $"{database.MappedBytes / (double)MiB:F0} MiB mapped");
        report.Expect(failed == 0 && produced + missing == textures.Count, $"every material texture is Produced or NotFound ({textures.Count})");
        if (plugin.IsStaticInspection)
            report.Expect(missing == 0 && plugin.DefaultImageSubstitutions.Count == 0,
                "static inspection requires every material texture with no default substitutions");

        // A sky material's TextureCube (MAT0 Environment -> the runtime's TextureCube request, subtype 3).
        int cubesProduced = 0;
        foreach (string identity in cubes)
        {
            var request = Request.Content(identity, TEX0, 3);
            if (host.Resolve(request, report).Status != 1)
            {
                report.Fail($"cube texture '{identity}' named by a sky MJ01 does not resolve Present");
                continue;
            }
            report.Expect(host.Resolve(Request.Content(identity, TEX0, 2), report).Status == 3,
                $"a 2D request of cube texture '{identity}' is MissingRepresentation");
            var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (!report.ExpectProduced(capture, plugin, $"cube texture '{identity}'", quiet: true) || capture.Records is not [var record])
                continue;
            var cube = report.Try(() => Neutral.Texture(record.Payload), $"TJ01 cube '{identity}' passes the converter rules", quiet: true);
            if (cube is { Faces.Length: 6 })
            {
                ++cubesProduced;
                report.Info($"sky cube '{identity}': 6 faces of {cube.Width}x{cube.Height}");
            }
            else
                report.Fail($"cube texture '{identity}' did not produce a six-face TJ01");
        }
        report.Expect(cubesProduced == cubes.Count, $"every sky cube texture is Produced as a TJ01 cube ({cubesProduced}/{cubes.Count})");
        produced += cubesProduced;
        if (textures.FirstOrDefault() is { } first)
            report.Expect(host.Resolve(Request.Content(first, TEX0, 3), report).Status == 3,
                "a cube-texture request of a 2D image is MissingRepresentation");
        if (identities.FirstOrDefault(m => m != T6ContentPlugin.CollisionMaterialIdentity) is { } someMaterial)
        {
            var noRecords = host.Capture(Request.Content(someMaterial, MAT0, 1), ExternalContentCaptureKind.Content,
                Limits.Asset with { MaxRecords = 0 }, 2, report);
            report.Expect(noRecords.Result.Status == 7 && noRecords.Records.Count == 0, "material with MaxRecords 0 is ResourceCapacityExceeded");
            report.Expect(host.Enumerate(Request.Content("", MAT0, 1)).Any(c => c.Identity == someMaterial),
                "Domain 2 MAT0 enumeration lists the loaded map's materials");
        }
        return produced;
    }

    static void Negatives(Report report, T6ContentPlugin plugin, Host host, string map, long fastfileBytes, bool worldProduced)
    {
        var notFound = new ExternalContentResolution(2, 1, 0);
        foreach (string identity in new[] { "mp_doesnotexist", $"maps/{map}.fasset", $"{map}.fasset", $"maps/mp/{map}.d3dbsp", "" })
        {
            var request = Request.World(identity, WNP1);
            var capture = host.Capture(request, ExternalContentCaptureKind.World, Limits.World, 2, report);
            report.Expect(host.Resolve(request, report) == notFound && capture.Result == notFound && capture.Records.Count == 0,
                $"'{identity}' is NotFound (2,1,0) on Resolve and Capture");
        }
        report.Expect(host.Resolve(Request.World($"maps/{map}", WNP1), report).Status == 1,
            $"the legacy extensionless 'maps/{map}' spelling resolves Present");
        report.Expect(host.Resolve(Request.World(map, 0) with { PathId = "OTHER" }, report) == notFound,
            "another PathId is NotFound");

        var wrongFourCC = Request.World(map, MAT0);
        var wrongCapture = host.Capture(wrongFourCC, ExternalContentCaptureKind.World, Limits.World, 2, report);
        report.Expect(host.Resolve(wrongFourCC, report).Status == 3 && wrongCapture.Result.Status == 3 &&
            wrongCapture.Result.Ownership == 2 && wrongCapture.Records.Count == 0, "a map with a wrong FourCC is MissingRepresentation (3)");
        report.Expect(host.Resolve(Request.World(map, WNP1) with { RepresentationSubtype = 2 }, report).Status == 3,
            "a world request with a non-zero subtype is MissingRepresentation");
        var wrongKind = host.Capture(Request.World(map, 0), ExternalContentCaptureKind.Content, Limits.World, 2, report);
        report.Expect(wrongKind.Result == new ExternalContentResolution(4, 2, 0) && wrongKind.Records.Count == 0,
            "a world request captured as content is Failed (4,2,0)");

        foreach (string identity in new[] { "materials/t6content/materials/no_such_material",
                     "materials/t6content/materials/no_such_material.vmt", "materials/t6content/images/no_such_image",
                     "materials/other/thing.vmt" })
            report.Expect(host.Resolve(Request.Content(identity, identity.Contains("/images/") ? TEX0 : MAT0,
                identity.Contains("/images/") ? 2u : 1u), report) == notFound, $"unknown '{identity}' is NotFound");

        // Capacity: statuses 5/6/7 carry no records and report the sizes that were needed.
        ulong size = (ulong)fastfileBytes;
        var source = Request.World(map, 0);
        void Capacity(ExternalContentLimits limits, uint status, ulong input, ulong output, string what, Request? request = null)
        {
            var capture = host.Capture(request ?? source, ExternalContentCaptureKind.World, limits, request?.RepresentationFourCC == WNP1 ? 2u : 1u, report);
            report.Expect(capture.Result.Status == status && capture.Result.Ownership == 2 && capture.Records.Count == 0 &&
                capture.Result.RequiredInputBytes == input && capture.Result.RequiredOutputBytes == output,
                $"{what} -> ({capture.Result.Status}, in {capture.Result.RequiredInputBytes}, out {capture.Result.RequiredOutputBytes})");
        }
        Capacity(Limits.World with { MaxInputBytes = 1 }, 5, size, 0, "source with MaxInputBytes 1 is InputCapacityExceeded");
        Capacity(Limits.World with { MaxEncodedBytes = 1 }, 6, size, size, "source with MaxEncodedBytes 1 is OutputCapacityExceeded");
        Capacity(Limits.World with { MaxRetainedBytes = 1 }, 7, size, size, "source with MaxRetainedBytes 1 is ResourceCapacityExceeded");
        Capacity(Limits.World with { MaxTemporaryBytes = 1 }, 7, size, size, "source with MaxTemporaryBytes 1 is ResourceCapacityExceeded");
        Capacity(Limits.World with { MaxRecords = 0 }, 7, 0, 0, "source with MaxRecords 0 is ResourceCapacityExceeded");
        var world = Request.World(map, WNP1);
        Capacity(Limits.World with { MaxInputBytes = 1 }, 5, size, 0, "world with MaxInputBytes 1 is InputCapacityExceeded", world);
        Capacity(Limits.World with { MaxRecords = 0 }, 7, 0, 0, "world with MaxRecords 0 is ResourceCapacityExceeded", world);
        if (worldProduced)
        {
            var tiny = host.Capture(world, ExternalContentCaptureKind.World, Limits.World with { MaxEncodedBytes = 1 }, 2, report);
            report.Expect(tiny.Result.Status == 6 && tiny.Records.Count == 0 && tiny.Result.RequiredOutputBytes > 1,
                $"world with MaxEncodedBytes 1 is OutputCapacityExceeded (needs >= {tiny.Result.RequiredOutputBytes})");
        }
        else
        {
            report.Pending("world output-capacity check (needs a produced world)");
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Transport + engine acceptance emulation.

    sealed record Request(string Identity, string Representation, string PathId, uint Domain, uint Variant, uint Flags,
        ulong AssetId, uint RepresentationFourCC, uint RepresentationSubtype)
    {
        public static Request World(string identity, uint fourCC) =>
            new(identity, FourCCText(fourCC), "GAME", 1, 1, 0, identity.Length == 0 ? 0 : Fnv64(identity), fourCC, 0);

        public static Request Content(string identity, uint fourCC, uint subtype) =>
            new(identity, FourCCText(fourCC), "GAME", 2, 0, 0, Fnv64(identity), fourCC, subtype);

        public static implicit operator ExternalContentRequest(Request r) => new(r.Identity, r.Representation, r.PathId,
            r.Domain, r.Variant, r.Flags, r.AssetId, r.RepresentationFourCC, r.RepresentationSubtype);

        // managed_external_content_provider_plugin.cpp request_json.
        public JsonObject Json() => new()
        {
            ["identity"] = Identity, ["representation"] = Representation, ["pathId"] = PathId, ["domain"] = Domain,
            ["variant"] = Variant, ["flags"] = Flags, ["assetId"] = AssetId,
            ["representationFourCC"] = RepresentationFourCC, ["representationSubtype"] = RepresentationSubtype,
        };
    }

    static class Limits
    {
        // flat_content_limits(): decoded = retained = output; kUnboundedWorldTranscodeBudgetBytes / kUnboundedTranscodeBudgetBytes.
        public static ExternalContentLimits Flat(ulong input, ulong output, ulong temporary, uint records = 1, uint edges = 1) =>
            new(input, output, output, temporary, output, records, edges);

        public static readonly ExternalContentLimits World = Flat(512 * MiB, 512 * MiB, 512 * MiB);
        public static readonly ExternalContentLimits Asset = Flat(64 * MiB, 64 * MiB, 64 * MiB);
    }

    sealed record Candidate(string Identity, string Representation, string PathId, ulong AssetId, uint FourCC, uint Subtype, uint Flags);

    sealed record Record(uint Role, uint Storage, string Identity, string Representation, string PathId, ulong AssetId,
        uint FourCC, uint Subtype, byte[] Payload);

    sealed record Captured(ExternalContentResolution Result, List<Record> Records);

    sealed record CaptureCall(ExternalContentRequest Request, ExternalContentCaptureKind Kind, ExternalContentLimits Limits);

    sealed class Host(T6ContentPlugin plugin)
    {
        static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        const int MaximumDocumentBytes = 256 * 1024 * 1024;

        public void Start(string main)
        {
            var json = new JsonObject
            {
                ["roots"] = new JsonArray(new JsonObject
                {
                    ["absolutePath"] = main, ["pathId"] = "GAME", ["packageRoot"] = "", ["occurrenceId"] = 1, ["flags"] = 0,
                }),
                ["topologyRevision"] = 1, ["hostMode"] = 0,
            };
            plugin.Start(JsonSerializer.Deserialize<GamePluginContext>(json.ToJsonString(), Web)!);
        }

        static JsonDocument Reply<T>(T value)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Web);
            if (bytes.Length > MaximumDocumentBytes)
                throw new InvalidOperationException("reply exceeds the 256 MiB managed transport");
            return JsonDocument.Parse(bytes);
        }

        static ExternalContentRequest Transport(Request request) =>
            JsonSerializer.Deserialize<ExternalContentRequest>(request.Json().ToJsonString(), Web)!;

        public List<Candidate> Enumerate(Request request)
        {
            using var reply = Reply(plugin.Enumerate(Transport(request)));
            return reply.RootElement.EnumerateArray().Select(item => new Candidate(
                item.GetProperty("identity").GetString()!, item.GetProperty("representation").GetString()!,
                item.GetProperty("pathId").GetString()!, item.GetProperty("assetId").GetUInt64(),
                item.GetProperty("representationFourCC").GetUInt32(), item.GetProperty("representationSubtype").GetUInt32(),
                item.TryGetProperty("flags", out var flags) ? flags.GetUInt32() : 0)).ToList();
        }

        public ExternalContentResolution Resolve(Request request, Report? report = null)
        {
            using var reply = Reply(plugin.Resolve(Transport(request)));
            var result = ReadResult(reply.RootElement);
            if (report is not null)
                foreach (string violation in Engine.Resolve(result))
                    report.Fail($"Resolve '{request.Identity}' ({request.Representation}): {violation}");
            return result;
        }

        public Captured Capture(Request request, ExternalContentCaptureKind kind, ExternalContentLimits limits,
            uint expectedRole, Report report)
        {
            var call = new JsonObject
            {
                ["request"] = request.Json(), ["kind"] = (uint)kind, ["limits"] = new JsonObject
                {
                    ["maxInputBytes"] = limits.MaxInputBytes, ["maxEncodedBytes"] = limits.MaxEncodedBytes,
                    ["maxDecodedBytes"] = limits.MaxDecodedBytes, ["maxTemporaryBytes"] = limits.MaxTemporaryBytes,
                    ["maxRetainedBytes"] = limits.MaxRetainedBytes, ["maxRecords"] = limits.MaxRecords,
                    ["maxEdges"] = limits.MaxEdges,
                },
            };
            var transported = JsonSerializer.Deserialize<CaptureCall>(call.ToJsonString(), Web)!;
            using var reply = Reply(plugin.Capture(transported.Request, transported.Kind, transported.Limits));
            var root = reply.RootElement;
            var result = ReadResult(root.GetProperty("result"));
            var records = new List<Record>();
            // The bridge forwards records only for Produced.
            if (result.Status == 9)
                foreach (var item in root.GetProperty("records").EnumerateArray())
                    records.Add(new(item.GetProperty("role").GetUInt32(), item.GetProperty("storage").GetUInt32(),
                        item.GetProperty("identity").GetString()!, item.GetProperty("representation").GetString()!,
                        item.GetProperty("pathId").GetString()!, item.GetProperty("assetId").GetUInt64(),
                        item.GetProperty("representationFourCC").GetUInt32(),
                        item.GetProperty("representationSubtype").GetUInt32(),
                        Convert.FromBase64String(item.GetProperty("payload").GetString()!)));
            else if (root.GetProperty("records").GetArrayLength() != 0)
                report.Fail($"Capture '{request.Identity}': status {result.Status} carries records");
            foreach (string violation in Engine.Capture(request, kind, limits, expectedRole, result, records))
                report.Fail($"Capture '{request.Identity}' ({request.Representation}, kind {(uint)kind}): {violation}");
            return new(result, records);
        }

        static ExternalContentResolution ReadResult(JsonElement e) => new(e.GetProperty("status").GetUInt32(),
            e.GetProperty("ownership").GetUInt32(), e.GetProperty("storage").GetUInt32(),
            e.TryGetProperty("requiredInputBytes", out var i) ? i.GetUInt64() : 0,
            e.TryGetProperty("requiredOutputBytes", out var o) ? o.GetUInt64() : 0);
    }

    static class Engine
    {
        // CandidateCollector::emit + the enumerate caller.
        public static bool Candidates(Request query, List<Candidate> candidates, Report report)
        {
            bool ok = candidates.Count <= 16384;
            foreach (var c in candidates)
            {
                if (c.Flags != 0 || c.PathId != query.PathId || c.AssetId == 0 || c.AssetId != Fnv64(c.Identity) ||
                    c.FourCC != query.RepresentationFourCC || c.Subtype != query.RepresentationSubtype || c.Identity.Length == 0)
                {
                    report.Fail($"candidate '{c.Identity}' violates the candidate collector rules");
                    ok = false;
                }
            }
            return ok;
        }

        // canonical_flat_result with collector == nullptr.
        public static IEnumerable<string> Resolve(ExternalContentResolution r)
        {
            if (r.Status is 0 or > 10 || r.Storage > 4)
                yield return $"status {r.Status}/storage {r.Storage} out of range";
            bool empty = r.RequiredInputBytes == 0 && r.RequiredOutputBytes == 0;
            if (r.Status == 2 && (r.Ownership != 1 || r.Storage != 0 || !empty))
                yield return "NotFound must be exactly (2,1,0) with zero sizes";
            else if (r.Status == 8 && (r.Ownership != 0 || !empty))
                yield return "UnsupportedBudgeting must be unresolved and empty";
            else if (r.Status is not (2 or 8) && (r.Ownership != 2 || !empty))
                yield return $"({r.Status},{r.Ownership}) must be authoritative with zero required sizes";
        }

        // The bridge's capture() (record count, WJ01/MJ01/TJ01 conversion) + FlatExternalContentRecordCollector::begin
        // + canonical_flat_result with a collector.
        public static IEnumerable<string> Capture(Request request, ExternalContentCaptureKind kind,
            ExternalContentLimits limits, uint expectedRole, ExternalContentResolution r, List<Record> records)
        {
            if (r.Status is 0 or > 10 || r.Storage > 4)
                yield return $"status {r.Status}/storage {r.Storage} out of range";
            if (r.Status == 2 && (r.Ownership != 1 || r.Storage != 0 || r.RequiredInputBytes != 0 || r.RequiredOutputBytes != 0))
                yield return "NotFound must be exactly (2,1,0) with zero sizes";
            if (r.Status is not (2 or 8) && r.Ownership != 2)
                yield return $"status {r.Status} must be authoritative";
            if (r.Status == 1)
                yield return "a capture answers Produced (9), never Present";
            if (r.Status != 9)
                yield break;
            if (kind != ExternalContentCaptureKind.WorldAuthored && records.Count != 1)
                yield return $"kind {(uint)kind} needs exactly one record, got {records.Count}";
            if ((uint)records.Count > limits.MaxRecords)
                yield return $"{records.Count} records exceed MaxRecords {limits.MaxRecords}";
            if (records.Count == 0 && r.RequiredInputBytes != 0)
                yield return "an empty Produced result must carry zero sizes";
            foreach (var record in records)
            {
                uint fourCC = record.FourCC;
                string representation = record.Representation;
                string? conversion = null;
                if (fourCC == WJ01 || fourCC == MJ01 || fourCC == TJ01 || fourCC == SJ01 || fourCC == KJ01 || fourCC == AJ01)
                {
                    try
                    {
                        if (fourCC == WJ01) Neutral.World(record.Payload);
                        else if (fourCC == MJ01) Neutral.Material(record.Payload);
                        else if (fourCC == SJ01) Neutral.StaticMesh(record.Payload);
                        else if (fourCC == KJ01) Neutral.SkeletalMesh(record.Payload);
                        else if (fourCC == AJ01) Neutral.AnimationSet(record.Payload);
                        else Neutral.Texture(record.Payload);
                    }
                    catch (Exception error)
                    {
                        conversion = error.Message;
                    }
                    fourCC = fourCC == WJ01 ? WNP1 : fourCC == MJ01 ? MAT0 : fourCC == SJ01 || fourCC == KJ01 ? MDL0 : fourCC == AJ01 ? ANM0 : TEX0;
                    representation = FourCCText(fourCC);
                }
                if (conversion is not null)
                    yield return $"neutral document conversion fails: {conversion}";
                if (record.Role != expectedRole)
                    yield return $"record role {record.Role}, expected {expectedRole}";
                if (record.Storage > 4 || record.Storage != r.Storage)
                    yield return $"record storage {record.Storage} differs from result storage {r.Storage}";
                if (record.Payload.Length == 0)
                    yield return "record payload is empty";
                if (fourCC == record.FourCC && ((ulong)record.Payload.Length > limits.MaxEncodedBytes ||
                    (ulong)record.Payload.Length > limits.MaxRetainedBytes))
                    yield return "record payload exceeds MaxEncoded/MaxRetained";
                if (record.Role != 3 && (record.AssetId != request.AssetId || fourCC != request.RepresentationFourCC ||
                    record.Subtype != request.RepresentationSubtype || record.Identity != request.Identity ||
                    representation != request.Representation || record.PathId != request.PathId))
                    yield return "record does not echo the request (identity/representation/pathId/assetId/FourCC/subtype)";
                if (record.Role == 3 && (record.Identity.Length == 0 || record.AssetId == 0))
                    yield return "authored record needs an identity and asset id";
            }
        }
    }

    // A C# mirror of ferrite_neutral_asset_converter.cpp's acceptance rules (the native converter itself runs only
    // inside the engine bridge).
    static partial class Neutral
    {
        public sealed record WorldInfo(string LogicalName, ulong InputByteCount, uint InputChecksum, int Vertices,
            int Indices, int Surfaces, int CollisionTriangles, int Entities, int Spawns, SortedSet<string> Materials,
            uint Version, int Instances, SortedSet<string> Meshes, int CollisionHulls = 0, int PhysicalSurfaces = 0,
            int InstanceLighting = 0, SortedSet<string>? LightingCubes = null);

        public sealed record StaticMeshInfo(string Path, int Vertices, int Indices, int Sections, List<string> MaterialSlots,
            ulong NativeLowerBound);

        /// <summary>A material; a material <c>shader</c> sets <see cref="TextureCube"/> to its cube parameter's texture
        /// (with <see cref="Texture"/> null) and <see cref="IsSky"/>.</summary>
        public sealed record MaterialInfo(string Path, string? Texture, string? TextureCube = null, bool IsSky = false);

        /// <summary>A 2D texture's pixels, or a cube's six faces (D3D order) with <see cref="Rgba"/> empty.</summary>
        public sealed record TextureInfo(uint Width, uint Height, byte[] Rgba, byte[][]? Faces = null, byte[][][]? Mips = null);

        static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidDataException(message);
        }

        // asset_identity(): canonicalize, 1..4096 bytes, no control/DEL/':' characters, no empty/./.. segments.
        static string Identity(JsonElement value)
        {
            Require(value.ValueKind == JsonValueKind.String, "asset identity must be a string");
            string identity = T6ContentPlugin.CanonicalIdentity(value.GetString()!);
            Require(identity.Length != 0 && Encoding.UTF8.GetByteCount(identity) <= 4096, "asset identity is empty or too long");
            Require(identity.All(c => c >= 0x20 && c != 0x7F && c != ':'), "asset identity contains an invalid character");
            string body = identity[0] == '/' ? identity[1..] : identity;
            Require(body.Length != 0 && body.Split('/').All(s => s.Length != 0 && s != "." && s != ".."),
                "asset identity contains an invalid path segment");
            return identity;
        }

        static float Float(JsonElement value) => (float)value.GetDouble();

        static Vector3 Vector(JsonElement value)
        {
            Require(value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 3, "expected a three-component vector");
            var v = new Vector3(Float(value[0]), Float(value[1]), Float(value[2]));
            Require(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z), "vector contains a non-finite value");
            return v;
        }

        public static WorldInfo World(byte[] payload)
        {
            Require(payload.Length != 0, "neutral JSON payload is empty");
            payload = ExpandWorldContainer(payload);
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 64 });
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "WJ01 root must be an object");
            uint version = root.GetProperty("version").GetUInt32();
            Require(version is >= 1 and <= 22 and not 5, "unsupported WJ01 version");
            // Version 7 adds providerQueryData (required and non-empty there, rejected below: WNP1 COL9).
            ValidateExtendedWorld(root, version);
            string logicalName = Identity(root.GetProperty("logicalName"));
            ulong inputByteCount = root.TryGetProperty("inputByteCount", out var count) ? count.GetUInt64() : 0;
            uint inputChecksum = root.TryGetProperty("inputChecksum", out var sum) ? sum.GetUInt32() : 0;
            var vertices = root.GetProperty("vertices");
            var positions = new List<Vector3>(vertices.GetArrayLength());
            foreach (var vertex in vertices.EnumerateArray())
            {
                Require(vertex.ValueKind == JsonValueKind.Array && vertex.GetArrayLength() == 8,
                    "vertex must contain position, normal, and UV (8 floats)");
                positions.Add(new Vector3(Float(vertex[0]), Float(vertex[1]), Float(vertex[2])));
                for (int i = 0; i < 8; ++i)
                    Require(float.IsFinite(Float(vertex[i])), "vertex contains a non-finite value");
            }
            if (root.TryGetProperty("lightmap", out var lightmap))
            {
                Require(version >= 6, "WJ01 lightmap requires document version 6 or later");
                int width = lightmap.GetProperty("width").GetInt32();
                int height = lightmap.GetProperty("height").GetInt32();
                Require(width > 0 && width <= 8192 && height > 0 && height <= 8192,
                    "WJ01 lightmap dimensions are invalid");
                Require(lightmap.GetProperty("rgba16f").GetBytesFromBase64().LongLength ==
                    (long)width * height * 8,
                    "WJ01 lightmap RGBA16F byte count does not match its dimensions");
                Require(lightmap.GetProperty("model").GetString() is "diffuse" or "dominantDirection",
                    "WJ01 lightmap model is unsupported");
                Require(lightmap.GetProperty("directionSpace").GetString() is "tangent" or "world",
                    "WJ01 lightmap direction space is unsupported");
                Require(lightmap.GetProperty("directionalUvTransform").GetArrayLength() == 4 &&
                    lightmap.GetProperty("directionUvTransform").GetArrayLength() == 4,
                    "WJ01 lightmap UV transforms must contain four floats");
                var lightVertices = lightmap.GetProperty("vertices");
                Require(lightVertices.ValueKind == JsonValueKind.Array &&
                    lightVertices.GetArrayLength() == positions.Count,
                    "WJ01 lightmap vertices must be parallel to geometry vertices");
                foreach (var vertex in lightVertices.EnumerateArray())
                {
                    Require(vertex.ValueKind == JsonValueKind.Array && vertex.GetArrayLength() == 3,
                        "WJ01 lightmap vertex must contain U, V, and weight");
                    float u = Float(vertex[0]), v = Float(vertex[1]), weight = Float(vertex[2]);
                    Require(float.IsFinite(u) && float.IsFinite(v) && float.IsFinite(weight) &&
                        u >= 0 && u <= 1 && v >= 0 && v <= 1 && weight >= 0 && weight <= 1,
                        "WJ01 lightmap vertex contains an invalid value");
                }
            }
            else
            {
                Require(version != 6, "WJ01 version 6 requires a lightmap");
            }
            var indices = root.GetProperty("indices").EnumerateArray().Select(i => i.GetUInt32()).ToArray();
            Require(indices.All(i => i < positions.Count), "vertex index is out of range");
            var materials = new SortedSet<string>(StringComparer.Ordinal);
            int surfaces = 0;
            foreach (var surface in root.GetProperty("surfaces").EnumerateArray())
            {
                uint first = surface.GetProperty("firstIndex").GetUInt32();
                uint indexCount = surface.GetProperty("indexCount").GetUInt32();
                Require(indexCount > 0 && indexCount % 3 == 0 && (ulong)first + indexCount <= (ulong)indices.Length,
                    "surface has an invalid index range");
                materials.Add(Identity(surface.GetProperty("material")));
                ++surfaces;
            }
            Require(surfaces != 0, "WJ01 world has no surfaces");
            // Version 3 collision metadata (convert_world): physicalSurfaces, per-surface gameContents /
            // surfaceFlags / physicalSurface, collisionHulls.
            int physicalSurfaces = 0;
            if (root.TryGetProperty("physicalSurfaces", out var names))
            {
                Require(version >= 3, "WJ01 physicalSurfaces requires document version 3");
                Require(names.ValueKind == JsonValueKind.Array && names.GetArrayLength() <= 62,
                    "WJ01 physicalSurfaces must be an array of at most 62 names");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var name in names.EnumerateArray())
                {
                    string text = name.GetString()!;
                    Require(text.Length != 0 && Encoding.UTF8.GetByteCount(text) <= 255 && !text.Contains('\0'),
                        "WJ01 physical surface names must be 1..255 bytes without NUL");
                    Require(seen.Add(text), "WJ01 physical surface names must be unique");
                }
                physicalSurfaces = seen.Count;
            }
            void Metadata(JsonElement source, bool allowGameContents)
            {
                bool has = source.TryGetProperty("gameContents", out _) || source.TryGetProperty("surfaceFlags", out _) ||
                    source.TryGetProperty("physicalSurface", out _);
                Require(!has || version >= 3, "WJ01 gameContents, surfaceFlags and physicalSurface require document version 3");
                Require(allowGameContents || !source.TryGetProperty("gameContents", out _),
                    "WJ01 gameContents belongs to the collision hull, not its faces");
                if (source.TryGetProperty("physicalSurface", out var index))
                    Require(index.GetUInt32() <= physicalSurfaces, "WJ01 physicalSurface is outside physicalSurfaces");
            }
            int collision = 0;
            if (root.TryGetProperty("collisionTriangles", out var triangles))
            {
                foreach (var triangle in triangles.EnumerateArray())
                {
                    var points = triangle.GetProperty("points");
                    Require(points.ValueKind == JsonValueKind.Array && points.GetArrayLength() == 3,
                        "collision triangle requires three points");
                    Require(!T6ContentPlugin.Degenerate(Vector(points[0]), Vector(points[1]), Vector(points[2])),
                        "collision triangle is degenerate");
                    materials.Add(Identity(triangle.GetProperty("material")));
                    Metadata(triangle, true);
                    ++collision;
                }
            }
            int hulls = 0;
            if (root.TryGetProperty("collisionHulls", out var hullList))
            {
                Require(version >= 3 || hullList.GetArrayLength() == 0, "WJ01 collisionHulls requires document version 3");
                foreach (var hull in hullList.EnumerateArray())
                {
                    Require(hull.GetProperty("points").GetArrayLength() >= 4, "WJ01 collision hull requires at least four points");
                    foreach (var point in hull.GetProperty("points").EnumerateArray())
                        Vector(point);
                    materials.Add(Identity(hull.GetProperty("material")));
                    Metadata(hull, true);
                    var faces = hull.GetProperty("faces");
                    Require(faces.GetArrayLength() >= 4, "WJ01 collision hull requires at least four faces");
                    foreach (var face in faces.EnumerateArray())
                    {
                        var polygon = face.GetProperty("points").EnumerateArray().Select(Vector).ToArray();
                        Require(polygon.Length >= 3, "WJ01 collision hull face requires at least three points");
                        double x = 0, y = 0, z = 0;
                        for (int i = 0; i < polygon.Length; ++i)
                        {
                            Vector3 a = polygon[i], b = polygon[(i + 1) % polygon.Length];
                            x += ((double)a.Y - b.Y) * ((double)a.Z + b.Z);
                            y += ((double)a.Z - b.Z) * ((double)a.X + b.X);
                            z += ((double)a.X - b.X) * ((double)a.Y + b.Y);
                        }
                        Require(Math.Sqrt(x * x + y * y + z * z) > 1e-8, "WJ01 collision hull face is degenerate");
                        if (face.TryGetProperty("material", out var faceMaterial))
                            materials.Add(Identity(faceMaterial));
                        Metadata(face, false);
                    }
                    ++hulls;
                }
            }
            if (root.TryGetProperty("collisionQueryBrushes", out var queryBrushes))
            {
                Require(version >= 4 || queryBrushes.GetArrayLength() == 0,
                    "WJ01 collisionQueryBrushes requires document version 4");
                foreach (var brush in queryBrushes.EnumerateArray())
                {
                    Vector3 boundsMin = Vector(brush.GetProperty("boundsMin"));
                    Vector3 boundsMax = Vector(brush.GetProperty("boundsMax"));
                    Require(boundsMin.X <= boundsMax.X && boundsMin.Y <= boundsMax.Y &&
                        boundsMin.Z <= boundsMax.Z, "WJ01 collision query brush bounds are inverted");
                    var planes = brush.GetProperty("planes");
                    Require(planes.ValueKind == JsonValueKind.Array && planes.GetArrayLength() >= 4,
                        "WJ01 collision query brush requires at least four planes");
                    foreach (var plane in planes.EnumerateArray())
                    {
                        Vector3 normal = Vector(plane.GetProperty("normal"));
                        float lengthSquared = Vector3.Dot(normal, normal);
                        Require(lengthSquared > 0.999f && lengthSquared < 1.001f,
                            "WJ01 collision query plane normal must be unit length");
                        Require(float.IsFinite(Float(plane.GetProperty("distance"))),
                            "WJ01 collision query plane distance is not finite");
                    }
                }
            }
            int entities = 0, spawns = 0;
            if (root.TryGetProperty("entities", out var list))
            {
                Require(list.ValueKind == JsonValueKind.Array, "WJ01 entities must be an array");
                foreach (var entity in list.EnumerateArray())
                {
                    Require(entity.ValueKind == JsonValueKind.Object, "WJ01 entity must be an object");
                    string classname = entity.GetProperty("classname").GetString()!;
                    foreach (var property in entity.EnumerateObject())
                        Require(property.Value.ValueKind == JsonValueKind.String, "entity values must be strings");
                    Require(!(entity.TryGetProperty("model", out _) && ModelPropClass(classname)),
                        "WJ01 prop entities that carry a model must be authored as staticMeshInstances");
                    string lowered = classname.ToLowerInvariant();
                    if (lowered.StartsWith("info_player_", StringComparison.Ordinal) || lowered.EndsWith("_spawn", StringComparison.Ordinal))
                        ++spawns;
                    ++entities;
                }
            }
            // convert_world: staticMeshInstances (version 2 only), each a static_mesh_instance.
            var meshes = new SortedSet<string>(StringComparer.Ordinal);
            var lightingCubes = new SortedSet<string>(StringComparer.Ordinal);
            int instances = 0, lit = 0;
            if (root.TryGetProperty("staticMeshInstances", out var placed))
            {
                Require(placed.ValueKind == JsonValueKind.Array, "WJ01 staticMeshInstances must be an array");
                Require(version >= 2 || placed.GetArrayLength() == 0, "WJ01 staticMeshInstances requires document version 2");
                foreach (var instance in placed.EnumerateArray())
                {
                    Require(instance.ValueKind == JsonValueKind.Object, "static mesh instance must be an object");
                    string mesh = StaticMeshIdentity(instance.GetProperty("mesh"));
                    Vector(instance.GetProperty("origin"));
                    var axes = instance.GetProperty("axes");
                    Require(axes.ValueKind == JsonValueKind.Array && axes.GetArrayLength() == 3,
                        "static mesh instance axes must be [forward, left, up]");
                    Vector3 f = Vector(axes[0]), l = Vector(axes[1]), u = Vector(axes[2]);
                    static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
                    foreach (Vector3 axis in new[] { f, l, u })
                        Require(MathF.Abs(MathF.Sqrt(Dot(axis, axis)) - 1f) <= 1e-3f, "static mesh instance axes must be unit length");
                    Require(MathF.Abs(Dot(f, l)) <= 1e-3f && MathF.Abs(Dot(f, u)) <= 1e-3f && MathF.Abs(Dot(l, u)) <= 1e-3f,
                        "static mesh instance axes must be orthogonal");
                    var cross = new Vector3(f.Y * l.Z - f.Z * l.Y, f.Z * l.X - f.X * l.Z, f.X * l.Y - f.Y * l.X);
                    Require(Dot(cross, u) > 0, "static mesh instance axes must be right-handed (mirrored instances are not supported)");
                    if (instance.TryGetProperty("scale", out var scaleValue) && scaleValue.ValueKind != JsonValueKind.Null)
                    {
                        float scale = Float(scaleValue);
                        Require(float.IsFinite(scale) && scale >= 0.001f && scale <= 1024f,
                            "static mesh instance scale must be between 0.001 and 1024");
                    }
                    if (instance.TryGetProperty("collision", out var collide))
                        Require(collide.ValueKind is JsonValueKind.True or JsonValueKind.False, "collision must be a boolean");
                    Require(!materials.Contains(mesh), "WJ01 static mesh identity is also used as a material identity");
                    if (InstanceLighting(instance, version) is { } cube)
                        lightingCubes.Add(cube);
                    if (instance.TryGetProperty("lighting", out var hasLighting) && hasLighting.ValueKind != JsonValueKind.Null)
                        ++lit;
                    meshes.Add(mesh);
                    ++instances;
                }
            }
            // Then every reflection cube of a version 13 lighting record is a TextureCube dependency, never also a material
            // or mesh identity.
            foreach (string cube in lightingCubes)
                Require(!materials.Contains(cube) && !meshes.Contains(cube),
                    "WJ01 instance lighting reflectionCube is also used as a material or mesh identity");
            return new(logicalName, inputByteCount, inputChecksum, positions.Count, indices.Length, surfaces, collision,
                entities, spawns, materials, version, instances, meshes, hulls, physicalSurfaces, lit, lightingCubes);
        }

        // is_model_prop_class.
        static bool ModelPropClass(string classname)
        {
            string c = classname.ToLowerInvariant();
            return c is "static_mesh_object" or "skeletal_mesh_object" or "physics_mesh_object" or "detail_mesh_object" or
                    "static_prop" or "prop_static" or "prop_detail" or "physics_prop" or "dynamic_prop" ||
                c.StartsWith("prop_dynamic", StringComparison.Ordinal) || c.StartsWith("prop_physics", StringComparison.Ordinal);
        }

        // static_mesh_identity(): asset_identity() without '.' in the last path segment.
        static string StaticMeshIdentity(JsonElement value)
        {
            string identity = Identity(value);
            Require(!identity[(identity.LastIndexOf('/') + 1)..].Contains('.'),
                "static mesh identity must not contain '.' in its last path segment");
            return identity;
        }

        // kNeutralBinaryMaxMetadataBytes (ferrite_neutral_binary_asset.hpp, 256 MiB since G-B14l; it was 64 MiB, which the
        // zm_transit world's 77 MB metadata exceeded once G-B14j added instance lighting): parse_neutral_binary_asset refuses
        // a container whose metadata is larger (InvalidMetadata) before any family rule runs.
        internal const ulong MaxBinaryMetadataBytes = 256UL * 1024UL * 1024UL;

        // An SJ01 record is the JSON document or its neutral binary container (parse_neutral_binary_asset and the
        // binary branch of convert_static_mesh): the document without its bulk arrays as the metadata, and
        // `vertices` (float32 x 8), `vertexColors` (uint8 x 4) and `indices` (uint32 x 1) as sections the metadata
        // names by index. Returns the equivalent JSON document, so the converter rules below check both forms.
        public static byte[] ExpandStaticMeshContainer(byte[] payload)
        {
            const uint Magic = 0x31424E46; // 'FNB1'
            ReadOnlySpan<byte> bytes = payload;
            if (bytes.Length < 4 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic)
                return payload;
            static ulong U64(ReadOnlySpan<byte> at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(at);
            static uint U32(ReadOnlySpan<byte> at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(at);
            Require(bytes.Length >= 64 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) == 1 &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]) == 64 && U32(bytes[8..]) == SJ01 &&
                U64(bytes[16..]) == (ulong)bytes.Length && U64(bytes[24..]) == 64,
                "SJ01 binary container header is malformed");
            int sectionCount = checked((int)U32(bytes[12..]));
            ulong metadataOffset = U64(bytes[32..]), metadataBytes = U64(bytes[40..]);
            Require(metadataOffset == 64UL + 32UL * (ulong)sectionCount && metadataBytes != 0 &&
                metadataOffset + metadataBytes <= (ulong)bytes.Length, "SJ01 binary container metadata is out of range");
            Require(metadataBytes <= MaxBinaryMetadataBytes,
                $"SJ01 binary container metadata is {metadataBytes} bytes, over kNeutralBinaryMaxMetadataBytes ({MaxBinaryMetadataBytes})");
            ReadOnlySpan<byte> Section(int index, uint format, uint components, int elementBytes, out int items)
            {
                ReadOnlySpan<byte> all = payload;
                Require((uint)index < (uint)sectionCount, "SJ01 binary section index is out of range");
                ReadOnlySpan<byte> entry = all.Slice(64 + index * 32, 32);
                ulong count = U64(entry[8..]), offset = U64(entry[16..]), size = U64(entry[24..]);
                Require(U32(entry) == format && U32(entry[4..]) == components && offset % 16 == 0 &&
                    size == count * components * (ulong)elementBytes && offset >= metadataOffset + metadataBytes &&
                    offset + size <= (ulong)all.Length, "SJ01 binary section does not match its declaration");
                items = checked((int)count);
                return all.Slice(checked((int)offset), checked((int)size));
            }
            using var metadata = JsonDocument.Parse(payload.AsMemory(checked((int)metadataOffset), checked((int)metadataBytes)));
            Require(metadata.RootElement.ValueKind == JsonValueKind.Object, "SJ01 binary metadata must be an object");
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                foreach (JsonProperty property in metadata.RootElement.EnumerateObject())
                {
                    if (property.Name == "vertices")
                    {
                        ReadOnlySpan<float> values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(
                            Section(property.Value.GetInt32(), 4, 8, 4, out int count));
                        json.WriteStartArray("vertices");
                        for (int i = 0; i < count; ++i)
                        {
                            json.WriteStartArray();
                            for (int c = 0; c < 8; ++c) json.WriteNumberValue(values[i * 8 + c]);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                    }
                    else if (property.Name == "vertexColors" && property.Value.ValueKind == JsonValueKind.Number)
                    {
                        ReadOnlySpan<byte> values = Section(property.Value.GetInt32(), 1, 4, 1, out int count);
                        json.WriteStartArray("vertexColors");
                        for (int i = 0; i < count; ++i)
                        {
                            json.WriteStartArray();
                            for (int c = 0; c < 4; ++c) json.WriteNumberValue(values[i * 4 + c]);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                    }
                    else if (property.Name == "tangents")
                    {
                        ReadOnlySpan<float> values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(
                            Section(property.Value.GetInt32(), 4, 4, 4, out int count));
                        json.WriteStartArray("tangents");
                        for (int i = 0; i < count; ++i)
                        {
                            json.WriteStartArray();
                            for (int c = 0; c < 4; ++c) json.WriteNumberValue(values[i * 4 + c]);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                    }
                    else if (property.Name == "indices")
                    {
                        ReadOnlySpan<uint> values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(
                            Section(property.Value.GetInt32(), 3, 1, 4, out int count));
                        json.WriteStartArray("indices");
                        for (int i = 0; i < count; ++i) json.WriteNumberValue(values[i]);
                        json.WriteEndArray();
                    }
                    else
                        property.WriteTo(json);
                }
                json.WriteEndObject();
            }
            return stream.ToArray();
        }

        // A WJ01 record is the JSON document or its neutral binary container (the binary branches of
        // convert_neutral_world_shared): vertices (float32 x 8), indices (uint32), lightmap.rgba16f (uint16 x 4),
        // lightmap.vertices (float32 x 3) and providerQueryData[].data (uint8) are sections the metadata names by
        // index. Returns the equivalent JSON document, so the converter rules below check both forms.
        public static byte[] ExpandWorldContainer(byte[] payload)
        {
            const uint Magic = 0x31424E46; // 'FNB1'
            ReadOnlySpan<byte> bytes = payload;
            if (bytes.Length < 4 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic)
                return payload;
            static ulong U64(ReadOnlySpan<byte> at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(at);
            static uint U32(ReadOnlySpan<byte> at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(at);
            Require(bytes.Length >= 64 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) == 1 &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]) == 64 && U32(bytes[8..]) == WJ01 &&
                U64(bytes[16..]) == (ulong)bytes.Length && U64(bytes[24..]) == 64,
                "WJ01 binary container header is malformed");
            int sectionCount = checked((int)U32(bytes[12..]));
            ulong metadataOffset = U64(bytes[32..]), metadataBytes = U64(bytes[40..]);
            Require(metadataOffset == 64UL + 32UL * (ulong)sectionCount && metadataBytes != 0 &&
                metadataOffset + metadataBytes <= (ulong)bytes.Length, "WJ01 binary container metadata is out of range");
            Require(metadataBytes <= MaxBinaryMetadataBytes,
                $"WJ01 binary container metadata is {metadataBytes} bytes, over kNeutralBinaryMaxMetadataBytes ({MaxBinaryMetadataBytes})");
            byte[] Section(JsonElement reference, uint format, uint components, int elementBytes, out int items)
            {
                ReadOnlySpan<byte> all = payload;
                int index = reference.GetInt32();
                Require((uint)index < (uint)sectionCount, "WJ01 binary section index is out of range");
                ReadOnlySpan<byte> entry = all.Slice(64 + index * 32, 32);
                ulong count = U64(entry[8..]), offset = U64(entry[16..]), size = U64(entry[24..]);
                Require(U32(entry) == format && U32(entry[4..]) == components && offset % 16 == 0 &&
                    size == count * components * (ulong)elementBytes && offset >= metadataOffset + metadataBytes &&
                    offset + size <= (ulong)all.Length, "WJ01 binary section does not match its declaration");
                items = checked((int)count);
                return all.Slice(checked((int)offset), checked((int)size)).ToArray();
            }
            void Floats(Utf8JsonWriter json, string name, byte[] section, int count, int width)
            {
                ReadOnlySpan<float> values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(section);
                json.WriteStartArray(name);
                for (int i = 0; i < count; ++i)
                {
                    json.WriteStartArray();
                    for (int c = 0; c < width; ++c) json.WriteNumberValue(values[i * width + c]);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            using var metadata = JsonDocument.Parse(payload.AsMemory(checked((int)metadataOffset), checked((int)metadataBytes)),
                new JsonDocumentOptions { MaxDepth = 64 });
            Require(metadata.RootElement.ValueKind == JsonValueKind.Object, "WJ01 binary metadata must be an object");
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                foreach (JsonProperty property in metadata.RootElement.EnumerateObject())
                {
                    if (property.Name == "vertices")
                        Floats(json, "vertices", Section(property.Value, 4, 8, 4, out int count), count, 8);
                    else if (property.Name == "indices")
                    {
                        ReadOnlySpan<uint> values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(
                            Section(property.Value, 3, 1, 4, out int count));
                        json.WriteStartArray("indices");
                        for (int i = 0; i < count; ++i) json.WriteNumberValue(values[i]);
                        json.WriteEndArray();
                    }
                    else if (property.Name == "lightmap")
                    {
                        json.WriteStartObject("lightmap");
                        foreach (JsonProperty field in property.Value.EnumerateObject())
                        {
                            if (field.Name == "rgba16f") json.WriteBase64String("rgba16f", Section(field.Value, 2, 4, 2, out _));
                            else if (field.Name == "vertices") Floats(json, "vertices", Section(field.Value, 4, 3, 4, out int count), count, 3);
                            else field.WriteTo(json);
                        }
                        json.WriteEndObject();
                    }
                    else if (property.Name == "providerQueryData")
                    {
                        json.WriteStartArray("providerQueryData");
                        foreach (JsonElement entry in property.Value.EnumerateArray())
                        {
                            json.WriteStartObject();
                            foreach (JsonProperty field in entry.EnumerateObject())
                            {
                                if (field.Name == "data") json.WriteBase64String("data", Section(field.Value, 1, 1, 1, out _));
                                else field.WriteTo(json);
                            }
                            json.WriteEndObject();
                        }
                        json.WriteEndArray();
                    }
                    else
                        property.WriteTo(json);
                }
                json.WriteEndObject();
            }
            return stream.ToArray();
        }

        // convert_static_mesh, plus the MDL0 bytes it at least writes (64-byte VertexRecord per compacted section
        // vertex, 4 bytes per index).
        public static StaticMeshInfo StaticMesh(byte[] payload)
        {
            Require(payload.Length != 0, "neutral JSON payload is empty");
            payload = ExpandStaticMeshContainer(payload);
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "SJ01 root must be an object");
            uint sjVersion = root.GetProperty("version").GetUInt32();
            Require(sjVersion is >= 1 and <= 4, "unsupported SJ01 version");
            // Version 4 adds the optional LOD0 `distance` and the additional `lods`; older versions carry neither.
            Require(sjVersion >= 4 || (!root.TryGetProperty("distance", out var lod0Distance) || lod0Distance.ValueKind == JsonValueKind.Null) &&
                (!root.TryGetProperty("lods", out var extraLods) || extraLods.ValueKind == JsonValueKind.Null ||
                 extraLods.ValueKind == JsonValueKind.Array && extraLods.GetArrayLength() == 0),
                "SJ01 distance and lods require document version 4");
            string path = StaticMeshIdentity(root.GetProperty("path"));
            if (root.TryGetProperty("surfaceProp", out var prop) && prop.ValueKind != JsonValueKind.Null)
                Require(prop.GetString() is { Length: > 0 and <= 256 }, "SJ01 surfaceProp must be a non-empty name");
            var slots = root.GetProperty("materialSlots");
            Require(slots.ValueKind == JsonValueKind.Array && slots.GetArrayLength() is >= 1 and <= 4096,
                "SJ01 materialSlots must list between 1 and 4096 material identities");
            var materialSlots = slots.EnumerateArray().Select(Identity).ToList();
            var vertices = root.GetProperty("vertices");
            int vertexCount = 0;
            foreach (var vertex in vertices.EnumerateArray())
            {
                Require(vertex.ValueKind == JsonValueKind.Array && vertex.GetArrayLength() == 8,
                    "vertex must contain position, normal, and UV (8 floats)");
                for (int i = 0; i < 8; ++i)
                    Require(float.IsFinite(Float(vertex[i])), "vertex contains a non-finite value");
                ++vertexCount;
            }
            var indices = root.GetProperty("indices").EnumerateArray().Select(i => i.GetUInt32()).ToArray();
            Require(indices.All(i => i < vertexCount), "vertex index is out of range");
            if (root.TryGetProperty("vertexColors", out var colors) && colors.ValueKind != JsonValueKind.Null)
            {
                Require(sjVersion >= 2, "SJ01 vertexColors requires document version 2");
                Require(colors.ValueKind == JsonValueKind.Array && colors.GetArrayLength() == vertexCount,
                    "SJ01 vertexColors must hold one colour per vertex");
                foreach (var color in colors.EnumerateArray())
                {
                    Require(color.ValueKind == JsonValueKind.Array && color.GetArrayLength() == 4,
                        "SJ01 vertex colour must be [R, G, B, A]");
                    foreach (var channel in color.EnumerateArray())
                        Require(channel.ValueKind == JsonValueKind.Number && channel.TryGetByte(out _),
                            "SJ01 vertex colour channels must be integers 0..255");
                }
            }
            if (root.TryGetProperty("tangents", out var tangents))
            {
                Require(sjVersion >= 3 && tangents.ValueKind == JsonValueKind.Array && tangents.GetArrayLength() == vertexCount,
                    "SJ01 tangents requires version 3 and one float4 per vertex");
                foreach (var tangent in tangents.EnumerateArray())
                    Require(tangent.GetArrayLength() == 4 && tangent.EnumerateArray().All(t => float.IsFinite(Float(t))) &&
                        Float(tangent[3]) is -1f or 1f, "SJ01 authored tangent is invalid");
            }
            var sections = root.GetProperty("sections");
            Require(sections.ValueKind == JsonValueKind.Array && sections.GetArrayLength() is >= 1 and <= 4096,
                "SJ01 must have between 1 and 4096 sections");
            ulong bound = 0;
            foreach (var section in sections.EnumerateArray())
            {
                uint first = section.GetProperty("firstIndex").GetUInt32();
                uint count = section.GetProperty("indexCount").GetUInt32();
                uint slot = section.GetProperty("materialSlot").GetUInt32();
                Require(count > 0 && count % 3 == 0 && (ulong)first + count <= (ulong)indices.Length,
                    "section has an invalid index range");
                Require(slot < materialSlots.Count, "section materialSlot is out of range");
                bound += (ulong)indices.AsSpan((int)first, (int)count).ToArray().Distinct().Count() * 64 + count * 4UL;
            }
            if (root.TryGetProperty("collisionTriangles", out var triangles) && triangles.ValueKind != JsonValueKind.Null)
            {
                Require(triangles.ValueKind == JsonValueKind.Array, "SJ01 collisionTriangles must be an array");
                foreach (var triangle in triangles.EnumerateArray())
                {
                    Require(triangle.ValueKind == JsonValueKind.Array && triangle.GetArrayLength() == 3,
                        "collision triangle requires three points");
                    Require(!T6ContentPlugin.Degenerate(Vector(triangle[0]), Vector(triangle[1]), Vector(triangle[2])),
                        "collision triangle is degenerate");
                }
            }
            return new(path, vertexCount, indices.Length, sections.GetArrayLength(), materialSlots, bound);
        }

        public static MaterialInfo Material(byte[] payload)
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "MJ01 root must be an object");
            uint version = root.GetProperty("version").GetUInt32();
            Require(version is 1 or 2, "unsupported MJ01 version");
            string path = Identity(root.GetProperty("path"));
            // convert_material version 2 `shader` (docs/material_shaders.md): a material shader carries its own
            // render policy and parameters; `texture`, `translucent`, `alphaCutoff` and `noCull` are not allowed with it.
            if (root.TryGetProperty("shader", out var shader) && shader.ValueKind != JsonValueKind.Null)
            {
                Require(version >= 2, "MJ01 shader requires document version 2");
                foreach (string key in new[] { "texture", "translucent", "alphaCutoff", "noCull" })
                    Require(!root.TryGetProperty(key, out var extra) || extra.ValueKind == JsonValueKind.Null,
                        $"MJ01 {key} is not allowed with a shader");
                Require(shader.GetProperty("domain").GetString() == "surface", "MJ01 shader domain must be surface");
                Require(shader.GetProperty("shadingModel").GetString() is "unlit" or "defaultLit",
                    "MJ01 shader shadingModel must be unlit or defaultLit");
                string blend = shader.GetProperty("blendMode").GetString()!;
                Require(blend is "opaque" or "masked" or "translucent" or "additive" or "modulate" or "alphaComposite",
                    "MJ01 shader blendMode is invalid");
                bool isSky = shader.TryGetProperty("isSky", out var skyFlag) && skyFlag.GetBoolean();
                Require(!isSky || blend is "opaque" or "masked", "MJ01 shader isSky requires an opaque or masked blend mode");
                // G-E18b `appliesOwnFog` (shader.value("appliesOwnFog", false)): a boolean; the domain is surface (checked above).
                Require(!shader.TryGetProperty("appliesOwnFog", out var ownFog) || ownFog.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "MJ01 shader appliesOwnFog must be a boolean");
                Require(!string.IsNullOrWhiteSpace(shader.GetProperty("hlsl").GetString()), "MJ01 shader hlsl is empty");
                Require(!string.IsNullOrEmpty(shader.GetProperty("pixelEntry").GetString()), "MJ01 shader pixelEntry is empty");
                string? cube = null;
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var parameter in shader.GetProperty("parameters").EnumerateArray())
                {
                    string name = parameter.GetProperty("name").GetString()!;
                    Require(names.Add(name), $"MJ01 shader parameter '{name}' is duplicated");
                    string type = parameter.GetProperty("type").GetString()!;
                    Require(type is "scalar" or "vector" or "texture2d" or "textureCube", $"MJ01 shader parameter '{name}' type is invalid");
                    if (type is "texture2d" or "textureCube")
                    {
                        string parameterTexture = Identity(parameter.GetProperty("texture"));
                        if (type == "textureCube")
                            cube ??= parameterTexture;
                    }
                    else if (type == "vector")
                        Require(parameter.GetProperty("value").GetArrayLength() == 4 &&
                            parameter.GetProperty("value").EnumerateArray().All(v => float.IsFinite(Float(v))),
                            $"MJ01 shader vector '{name}' must be four finite floats");
                }
                return new(path, null, cube, isSky);
            }
            if (root.TryGetProperty("alphaCutoff", out var cutoff) && cutoff.ValueKind != JsonValueKind.Null)
            {
                float value = Float(cutoff);
                Require(float.IsFinite(value) && value >= 0 && value <= 1, "MJ01 alphaCutoff must be between zero and one");
            }
            foreach (string flag in new[] { "translucent", "noCull" })
                if (root.TryGetProperty(flag, out var b))
                    Require(b.ValueKind is JsonValueKind.True or JsonValueKind.False, $"MJ01 {flag} must be a boolean");
            string? texture = root.TryGetProperty("texture", out var t) && t.ValueKind != JsonValueKind.Null ? Identity(t) : null;
            return new(path, texture);
        }

        public static TextureInfo Texture(byte[] payload)
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "TJ01 root must be an object");
            uint version = root.GetProperty("version").GetUInt32();
            Require(version is 1 or 2 or 3, "unsupported TJ01 version");
            uint width = root.GetProperty("width").GetUInt32(), height = root.GetProperty("height").GetUInt32();
            // convert_texture version 2: `dimension` "2d" (rgba) or "cube" (six square faces).
            if (version >= 2 && root.GetProperty("dimension").GetString() is var dimension && dimension != "2d")
            {
                Require(dimension == "cube", "TJ01 dimension must be 2d or cube");
                Require(width > 0 && width == height && (ulong)width * height <= 268435456UL,
                    "TJ01 cube faces must be square and within the texel limit");
                Require(!root.TryGetProperty("rgba", out _), "TJ01 cube carries faces, not rgba");
                var faces = root.GetProperty("faces");
                Require(faces.GetArrayLength() == 6, "TJ01 cube requires six faces");
                var decoded = faces.EnumerateArray().Select(f => Convert.FromBase64String(f.GetString()!)).ToArray();
                Require(decoded.All(f => (ulong)f.LongLength == (ulong)width * height * 4),
                    "TJ01 cube face byte count does not match its dimensions");
                var levels = new List<byte[][]> { decoded };
                if (root.TryGetProperty("mips", out var mips))
                {
                    Require(version == 3, "TJ01 mip chain requires version 3");
                    uint size = width;
                    foreach (var level in mips.EnumerateArray())
                    {
                        Require(size > 1, "TJ01 has too many mip levels");
                        size >>= 1;
                        Require(level.GetArrayLength() == 6, "TJ01 mip needs six faces");
                        var mipPixels = level.EnumerateArray().Select(f => Convert.FromBase64String(f.GetString()!)).ToArray();
                        Require(mipPixels.All(f => (ulong)f.LongLength == (ulong)size * size * 4), "TJ01 mip byte count is invalid");
                        levels.Add(mipPixels);
                    }
                }
                return new(width, height, [], decoded, levels.ToArray());
            }
            Require(width > 0 && height > 0 && (ulong)width * height <= 268435456UL, "TJ01 texture dimensions are invalid");
            string rgba = root.GetProperty("rgba").GetString()!;
            Require(rgba.Length % 4 == 0, "TJ01 rgba base64 length is invalid");
            byte[] pixels = Convert.FromBase64String(rgba);
            Require((ulong)pixels.LongLength == (ulong)width * height * 4, "TJ01 RGBA byte count does not match its dimensions");
            return new(width, height, pixels);
        }
    }

    // ---------------------------------------------------------------------------------------------------------

    static string FourCCText(uint value) => value == 0 ? "" :
        new string(new[] { (char)(value & 0xFF), (char)((value >> 8) & 0xFF), (char)((value >> 16) & 0xFF), (char)(value >> 24) });

    static ulong Fnv64(string text)
    {
        ulong value = 14695981039346656037;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
            value = unchecked((value ^ b) * 1099511628211);
        return value == 0 ? 1 : value;
    }

    static uint Fnv32(ReadOnlySpan<byte> bytes)
    {
        uint value = 2166136261;
        foreach (byte b in bytes)
            value = unchecked((value ^ b) * 16777619);
        return value;
    }

    sealed class Report
    {
        int passed_, failed_, pending_;

        public void Section(string name) => Console.WriteLine($"== {name}");

        public void Info(string text) => Console.WriteLine($"   info  {text}");

        public void Pass(string text)
        {
            ++passed_;
            Console.WriteLine($"   ok    {text}");
        }

        public void Fail(string text)
        {
            ++failed_;
            Console.WriteLine($"   FAIL  {text}");
        }

        public void Pending(string text)
        {
            ++pending_;
            Console.WriteLine($"   PEND  {text}");
        }

        public bool Expect(bool condition, string text)
        {
            if (condition)
                Pass(text);
            else
                Fail(text);
            return condition;
        }

        public void Throws<TException>(Action action, string text) where TException : Exception
        {
            try
            {
                action();
                Fail($"{text} (nothing thrown)");
            }
            catch (TException)
            {
                Pass(text);
            }
            catch (Exception error)
            {
                Fail($"{text} ({error.GetType().Name} thrown)");
            }
        }

        public T? Try<T>(Func<T> action, string text, bool quiet = false) where T : class
        {
            try
            {
                T value = action();
                if (!quiet)
                    Pass(text);
                return value;
            }
            catch (Exception error)
            {
                Fail($"{text}: {error.Message}");
                return null;
            }
        }

        // Produced is required; a Failed capture whose cause is a NotImplementedException extraction stub is PENDING.
        public bool ExpectProduced(Captured capture, T6ContentPlugin plugin, string what, bool quiet = false)
        {
            if (capture.Result.Status == 9)
            {
                if (!quiet)
                    Pass($"{what} is Produced");
                return true;
            }
            if (!plugin.IsStaticInspection && capture.Result.Status == 4 && plugin.LastFailure.StartsWith(nameof(NotImplementedException), StringComparison.Ordinal))
                Pending($"{what}: Failed (4,2,0) because an extractor is not implemented yet ({plugin.LastFailure})");
            else
                Fail($"{what}: status {capture.Result.Status} ({plugin.LastFailure})");
            return false;
        }

        public int Summarize()
        {
            Console.WriteLine($"== summary: {passed_} passed, {failed_} failed, {pending_} pending on extractors");
            return failed_ == 0 ? 0 : 1;
        }
    }
}
