using System.Numerics;
using T6.Content;
using T6.Content.Loader;

// world <install> [map ...]: loads the retail multiplayer resident zones into one XAssetDatabase, then each map as a
// level on top of them (every level load frees the previous one), extracts its world, checks the result against what
// Ferrite's WJ01 (version 2 with static mesh instances) and SJ01 accept, and serializes the WJ01 document to measure
// it. Without maps: every zone/all/mp_*.ff map (*_load.ff excluded). Exit code 0 only when every map passes.
// --probe: for each spawn, a vertical line through the published collision under GScr_PlaceSpawnPoint's retail mask
// 0x2818011 (the surfaces whose contents intersect it) from 64 above the
// spawn's floor point to 64 below it, printed as `collision-probe` lines in the format BlackOps2CSharp's
// WalkingGameMode logs from the engine's traces (T6_COLLISION_PROBE=1), so the two can be compared line by line.
// --cm-probe: exercise the source-plane/terrain trace composition at the first spawn; this is a
// diagnostic, not retail BSP traversal or a replacement for client/server differential tests.
// --dump-clipmap=<dir>: write each map's "t6.clipmap" provider query data to <dir>/<map>.t6cm for the game's parser
// and traversal tests (Docs/T6ClipMapQueryData.md).
internal static class WorldCommand
{
    static Vector3? cullProbe;
    static bool lightmapCheck;
    static bool collisionExtent;
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests world <install> [map ...]");
            return 2;
        }
        string install = args[0];
        bool zombies = args.Contains("--mode=zombies");
        bool residentOnly = args.Contains("--resident-only");
        bool inspection = args.Contains("--inspection");
        bool deferredWorld = args.Contains("--deferred-world");
        lightmapCheck = args.Contains("--lightmap-check");
        collisionExtent = args.Contains("--collision-extent");
        if (deferredWorld && (!inspection || !args.Any(a => a.StartsWith("--report-dir="))))
            throw new ArgumentException("Deferred catalogue check requires explicit inspection and report directory");
        bool allAreas = args.Contains("--all-areas");
        bool lifecycle = args.Contains("--lifecycle");
        string? group = args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal))?[8..];
        string? location = args.FirstOrDefault(a => a.StartsWith("--location=", StringComparison.Ordinal))?[11..];
        string? gametype = args.FirstOrDefault(a => a.StartsWith("--gametype=", StringComparison.Ordinal))?[11..];
        string? reportDir = args.FirstOrDefault(a => a.StartsWith("--report-dir=", StringComparison.Ordinal))?[13..];
        string? sourceCameraPath = args.FirstOrDefault(a => a.StartsWith("--source-camera=", StringComparison.Ordinal))?[16..];
        var sourceCamera = sourceCameraPath is null ? null : SourceCameraInspection.Read(sourceCameraPath);
        if (sourceCamera is not null && (!inspection || reportDir is null))
            throw new ArgumentException("Source-camera diagnostics require --inspection and --report-dir");
        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        bool probe = args.Contains("--probe");
        bool cmProbe = args.Contains("--cm-probe");
        string? dumpClipMap = args.FirstOrDefault(a => a.StartsWith("--dump-clipmap=", StringComparison.Ordinal))?
            ["--dump-clipmap=".Length..];
        // --cull-probe=x,y,z: how many placements the model LOD cull-out stops drawing from that camera position
        // (baked cullDist would still draw them; no frustum or visibility test).
        cullProbe = args.FirstOrDefault(a => a.StartsWith("--cull-probe=", StringComparison.Ordinal))?["--cull-probe=".Length..]
            .Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray() is [var px, var py, var pz]
            ? new Vector3(px, py, pz) : null;
        args = args.Where(a => a != "--deferred-world" && a != "--lightmap-check" && a != "--collision-extent" && a != "--probe" && a != "--cm-probe" && a != "--mode=zombies" && a != "--resident-only" && a != "--inspection" && a != "--all-areas" && a != "--lifecycle" && !a.StartsWith("--group=", StringComparison.Ordinal) && !a.StartsWith("--report-dir=", StringComparison.Ordinal) &&
            !a.StartsWith("--dump-clipmap=", StringComparison.Ordinal) && !a.StartsWith("--cull-probe=", StringComparison.Ordinal) && !a.StartsWith("--location=", StringComparison.Ordinal) && !a.StartsWith("--gametype=", StringComparison.Ordinal) && !a.StartsWith("--source-camera=", StringComparison.Ordinal)).ToArray();
        string[] maps = args.Length > 1 ? args[1..] : zombies ? [] : Maps(install);
        if ((allAreas && !inspection) || (zombies && !inspection && !residentOnly) || (inspection && (probe || cmProbe)) || (lifecycle && (!zombies || !inspection)) || (!zombies && group is not null) || maps.Any(m => m.StartsWith("--")))
        {
            Console.Error.WriteLine("Use world <install> <map> --mode=zombies --inspection [--group=<group>]; gameplay spawn probes are unavailable in inspection");
            return 2;
        }
        if (maps.Any(m => m.StartsWith("zm_", StringComparison.Ordinal) != zombies) || (zombies && maps.Length == 0 && !residentOnly))
        {
            Console.Error.WriteLine("Zombies inspection needs --mode=zombies and explicit physical maps; MP maps need the MP profile");
            return 2;
        }
        bool verbose = maps.Length == 1;
        if ((location is not null || gametype is not null) && (!inspection || maps.Length == 0))
            throw new ArgumentException("Selected-area requests require an explicit Zombies inspection map");
        foreach (string map in maps)
        {
            XAssetDatabase.ZombiesInspectionArea(map, group, location, gametype);
            XAssetDatabase.ValidateZombiesInspectionAllAreas(map, location, gametype, allAreas);
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string language = T6ContentPlugin.LocalizationLanguage(install, profile, out _) ?? "english";
        using var images = inspection ? T6ImageSource.ForStaticInspection(install, language, profile) : new T6ImageSource(install, language, profile);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
        if (inspection)
        {
            // Decode sound assets normally; this viewer has no sound playback owner or receipt consumer.
            database.ConfigureClientSoundAssetRegistration(false);
            Console.WriteLine("purpose=static-inspection sound-registration=disabled gameplay=disabled");
        }
        database.LoadMpResidentZones();
        Console.WriteLine($"resident zones: {string.Join(", ", database.Zones.Select(z => z.Name))} in {watch.ElapsedMilliseconds} ms, " +
            $"{database.MappedBytes / 1048576.0:F0} MiB mapped");
        if (residentOnly)
        {
            foreach (string name in new[] { "level_dependencies.csv" })
                Console.WriteLine($"rawfile {name}:\n" + System.Text.Encoding.Latin1.GetString(
                    new T6.Content.Ui.T6UiAssets(database).FindRawFile(name)?.Bytes ?? throw new InvalidDataException($"missing {name}")));
            return 0;
        }
        int failures = 0;
        var residentZones = database.Zones.Select(z => z.Name).ToArray();
        var residentPacks = images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).ToArray();
        foreach (string map in maps)
        {
            var previous = lifecycle ? database.Zones.Where(z => (z.Flags & 0x3ff000) != 0).ToArray() : [];
            if (!RunOne(database, images, map, verbose, probe, cmProbe, dumpClipMap, inspection, group, reportDir, location, gametype, allAreas, sourceCamera, deferredWorld))
                ++failures;
            if (lifecycle && previous.Any(z => z.IsLoaded))
            {
                Console.WriteLine("FAIL lifecycle: previous inspection zones are still loaded");
                ++failures;
            }
        }
        if (lifecycle)
        {
            var previous = database.Zones.Where(z => (z.Flags & 0x3ff000) != 0).ToArray();
            database.UnloadZombiesInspectionLevel();
            bool retired = previous.All(z => !z.IsLoaded) && database.Zones.Select(z => z.Name).SequenceEqual(residentZones) &&
                images.Slots().Select(s => (s.Slot, s.Pack.Path, s.RefCount)).SequenceEqual(residentPacks) &&
                database.ZoneMemoryEnd == database.ResidentZoneMemoryEnd;
            bool retiredDemandRejected = sourceCamera?.RetiredDemandRejected() ?? true;
            retired &= retiredDemandRejected;
            foreach (var old in previous)
            {
                try { old.U32(old.MemoryStart); retired = false; }
                catch (InvalidOperationException) { }
            }
            Console.WriteLine($"{(retired ? "OK" : "FAIL")} lifecycle: old handles rejected; resident zones, pack references and zone memory restored={retired}");
            if (reportDir is not null)
                File.WriteAllText(Path.Combine(reportDir, "lifecycle.json"), System.Text.Json.JsonSerializer.Serialize(new
                { purpose = "static-inspection", maps, passed = retired && failures == 0, sourceOwnersRestored = retired,
                    retiredOriginalCatalogueDemandRejected = retiredDemandRejected, engineGpuRetirementVerified = false }));
            if (!retired) ++failures;
        }
        if (maps.Length > 1)
            Console.WriteLine($"{maps.Length - failures}/{maps.Length} worlds extracted and valid");
        return failures == 0 && maps.Length > 0 ? 0 : 1;
    }

    internal static string[] Maps(string install) =>
        [.. Directory.EnumerateFiles(Path.Combine(install, "zone", "all"), "mp_*.ff")
            .Select(p => Path.GetFileNameWithoutExtension(p).ToLowerInvariant())
            .Where(n => !n.EndsWith("_load", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

    static bool RunOne(XAssetDatabase database, T6ImageSource images, string mapName, bool verbose,
        bool probe = false, bool cmProbe = false, string? dumpClipMap = null, bool inspection = false, string? group = null, string? reportDir = null,
        string? location = null, string? gametype = null, bool allAreas = false, SourceCameraInspection? sourceCamera = null, bool deferredWorld = false)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        T6World world;
        T6WorldStats stats;
        long loadMs;
        try
        {
            var zone = database.ModeProfile.IsZombies ? database.LoadZombiesInspectionLevel(mapName, group, location, gametype, allAreas) : database.LoadMpLevel(mapName);
            foreach (var loaded in database.Zones)
                Console.WriteLine($"zone {loaded.Name} flags=0x{loaded.Flags:X} assets={loaded.AssetsLoaded}/{loaded.AssetsDeclared} complete={loaded.Complete} depends=[{string.Join(',', loaded.Depends)}]");
            loadMs = watch.ElapsedMilliseconds;
            world = deferredWorld ? T6WorldExtractor.ExtractDeferredWorld(zone, mapName, images, out stats, inspection) : inspection ? T6WorldExtractor.ExtractInspection(zone, mapName, images, out stats) : T6WorldExtractor.Extract(zone, mapName, images, out stats);
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL {mapName,-24} {e.GetType().Name}: {e.Message}");
            return false;
        }
        long extractMs = watch.ElapsedMilliseconds;
        var problems = Validate(world, out Vector3 min, out Vector3 max, inspection);
        if (collisionExtent)
        {
            // Historical diagnostic: the engine's former floor grid refused a triangle whose coordinate was not finite or whose
            // XY bounds spanned more than 262144 128-unit cells (e.g. 512 x 512). The engine no longer has that grid; only
            // the non-finite count still predicts a load failure.
            var prepared = T6QueryGeometry.Prepare(world);
            int nonFinite = 0, overCells = 0, total = prepared.Triangles.Count;
            var worst = new List<(double Cells, T6QueryGeometry.Triangle Triangle)>();
            foreach (var t in prepared.Triangles)
            {
                Vector3[] p = [t.A, t.B, t.C];
                if (p.Any(v => !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))) { ++nonFinite; continue; }
                double w = Math.Floor(p.Max(v => v.X) / 128.0) - Math.Floor(p.Min(v => v.X) / 128.0) + 1;
                double h = Math.Floor(p.Max(v => v.Y) / 128.0) - Math.Floor(p.Min(v => v.Y) / 128.0) + 1;
                if (w * h > 262144 || w > 262144 || h > 262144) ++overCells;
                worst.Add((w * h, t));
            }
            Console.WriteLine($"collision extent {mapName}: {total} triangles, non-finite {nonFinite}, over the 262144-cell footprint {overCells}");
            foreach (var (cells, t) in worst.OrderByDescending(x => x.Cells).Take(5))
                Console.WriteLine($"  cells={cells:F0} A={t.A} B={t.B} C={t.C} contents=0x{t.Contents:X} partition={t.SourcePartition} triangle={t.SourceTriangle}");
        }
        if (lightmapCheck && world.LightmapAtlas is not null)
        {
            string report = database.ReadSource(database.LevelZone!, () =>
                T6WorldLightmaps.Verify(database.LevelZone!, T6WorldExtractor.GfxWorldHeader(database.LevelZone!), images, world, 4000, out int failed)
                + (failed == 0 ? "  lightmap check OK" : $"  lightmap check FAILED ({failed})"));
            Console.WriteLine($"lightmap check {mapName}:");
            Console.WriteLine(report);
            if (report.Contains("FAILED")) problems.Add("lightmap numeric check failed");
        }
        // Default XModels are the retail void copies of non-resident GUMP models (DB_CreateDefaultEntry
        // 00529060) and publish as such; default materials still reject the static inspection.
        if (inspection && stats.DefaultMaterials.Count != 0)
            problems.Add("static inspection has default material substitutions");
        if (inspection && group is not null && database.AssetsOfType(XAssetType.AddonMapEnts).Any() && stats.SourceAddonName is null)
            problems.Add("selected overlay addon source composition is unavailable");
        if (world.CmBrushes.Count != stats.CollisionBrushes)
            problems.Add($"CM brush count {world.CmBrushes.Count} != reached brush count {stats.CollisionBrushes}");
        // G-B14j: every instanced static-model placement publishes its retail model lighting (WJ01 v13 `lighting`).
        if (stats.StaticModelsLit != stats.StaticModelsInstanced)
            problems.Add($"static lighting: {stats.StaticModelsLit} of {stats.StaticModelsInstanced} instanced placements carry a lighting record");
        // Every retail MP map draws a skyBoxModel; each must publish as the world sky (T6ExtractionSpec.md section 8).
        if (stats.SkyUnsupported is { } skyProblem)
            problems.Add($"sky: {skyProblem}");
        else if (world.Sky is null)
            problems.Add("sky: GfxWorld.skyBoxModel is empty");
        if (world.ClipMapQueryData is null)
            problems.Add("t6.clipmap provider query data missing");
        else if (dumpClipMap is not null)
        {
            Directory.CreateDirectory(dumpClipMap);
            File.WriteAllBytes(Path.Combine(dumpClipMap, mapName + ".t6cm"), world.ClipMapQueryData);
        }
        int materials = world.DrawnMaterials.Count();
        int solid = world.Collision.Count;
        long documentBytes = 0;
        string? documentHash = null;
        try
        {
            // A lightmapped world (WJ01 bakedLightmap) exists only in the binary container, the form the plugin publishes.
            byte[] document = world.LightmapAtlas is not null && !deferredWorld
                ? T6ContentPlugin.WriteWorldContainer(world, mapName, 0, 0, T6ContentPlugin.MaximumTransportPayloadBytes, out _)
                : T6ContentPlugin.WriteWorldDocument(world, mapName, 0, 0,
                T6ContentPlugin.MaximumTransportPayloadBytes, out _);
            if (deferredWorld)
            {
                using var parsed = System.Text.Json.JsonDocument.Parse(document);
                var catalog = world.PlacementCatalog!;
                var wire = parsed.RootElement.GetProperty("staticPlacementCatalog");
                var rows = wire.GetProperty("placements");
                if (rows.GetArrayLength() != catalog.Placements.Count || world.StaticMeshes.Count != (world.Sky is null ? 0 : 1) ||
                    stats.StaticModelsBaked != 0 || stats.StaticModelsInstanced != 0)
                    problems.Add("deferred contract eagerly decoded world statics or lost source rows");
                for (int i = 0; i < rows.GetArrayLength(); ++i)
                {
                    var row = catalog.Placements[i]; var encoded = rows[i];
                    bool Same(string field, IReadOnlyList<float> values) => encoded.GetProperty(field).EnumerateArray()
                        .Select(v => v.GetSingle()).SequenceEqual(values);
                    if (encoded.GetProperty("sourceIndex").GetInt32() != i ||
                        encoded.GetProperty("model").GetString() != T6ContentPlugin.StaticMeshIdentity(row.Model) ||
                        !Same("origin", row.Origin) || !Same("axis0", row.Axis0) || !Same("axis1", row.Axis1) || !Same("axis2", row.Axis2) ||
                        encoded.GetProperty("scale").GetSingle() != row.Scale ||
                        encoded.GetProperty("sourceDefault").GetBoolean() != row.InitialDependency.IsDefault)
                        problems.Add($"deferred source row {i} was not preserved");
                }
                string wirePath = Path.Combine(reportDir!, mapName + "-deferred.wj01");
                Directory.CreateDirectory(reportDir!); File.WriteAllBytes(wirePath, document);
            }
            documentBytes = document.LongLength;
            documentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(document));
        }
        catch (InvalidDataException e)
        {
            problems.Add($"WJ01: {e.Message}");
        }
        long ms = watch.ElapsedMilliseconds;
        Console.WriteLine($"WJ01-sha256 {mapName} {documentHash}");
        if (reportDir is not null)
        {
            string dir = Path.Combine(reportDir, mapName + (group is null ? "" : "_" + group) + (location is null ? "" : "_" + gametype + "_" + location) + (allAreas ? "_all_areas" : ""));
            Directory.CreateDirectory(dir);
            if (inspection)
            {
                File.WriteAllText(Path.Combine(dir, "static-model-residency.json"), System.Text.Json.JsonSerializer.Serialize(
                    T6WorldExtractor.InspectStaticModelResidency(database.LevelZone!), new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                File.WriteAllText(Path.Combine(dir, "dpvs-cell-residency.json"), System.Text.Json.JsonSerializer.Serialize(new
                {
                    purpose = "authored-cell-membership", cameraVisibilityAccepted = false, portalWalkAccepted = false,
                    occluderCount = 0, clipPlaneCount = 0, defaultAssetExclusionAccepted = false,
                    cells = T6WorldExtractor.InspectDpvsCellResidency(database.LevelZone!)
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                if (sourceCamera is not null)
                    sourceCamera.Write(database.LevelZone!, Path.Combine(dir, "source-camera-cell-residency.json"), stats.ComposedSourceEntityText, world.PlacementCatalog);
            }
            File.WriteAllText(Path.Combine(dir, "entities.txt"), stats.SourceEntityText);
            if (stats.SourceAddonName is not null)
                File.WriteAllText(Path.Combine(dir, "composed-entities.txt"), stats.ComposedSourceEntityText);
            foreach (var addon in database.AssetsOfType(XAssetType.AddonMapEnts))
            {
                uint pointer = database.Memory.U32(addon.Header + L.AddonMapEnts.entityString);
                if (pointer != 0)
                    File.WriteAllText(Path.Combine(dir, "addon_" + T6ContentPlugin.EncodeName(addon.Name) + ".txt"), database.Memory.CString(pointer));
            }
            File.WriteAllText(Path.Combine(dir, "report.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                deferredWorld, deferredPlacementCount = world.DeferredStaticPlacements ? world.PlacementCatalog!.Placements.Count : 0,
                deferredDefaultPlacements = world.DeferredStaticPlacements ? world.PlacementCatalog!.Placements.Count(p => p.InitialDependency.IsDefault) : 0,
                purpose = inspection ? "static-inspection" : "mp-world-probe", mode = database.ModeProfile.Mode.ToString(), map = mapName, group, location, gametype, allAreas,
                selectedArea = XAssetDatabase.ZombiesInspectionArea(mapName, group, location, gametype),
                gameplayStarted = false, sourceEntityClassnames = stats.SourceEntityClassnames,
                stats.SourceBaseEntitiesParsed, stats.SourceAddonEntitiesParsed, stats.EntitiesParsed,
                stats.SourceAddonName, stats.SourceAddonDefiningZone,
                composedSourceEntityClassnames = stats.ComposedSourceEntityClassnames,
                zones = database.Zones.Select(z => new { z.Name, z.Flags, z.AssetsLoaded, z.AssetsDeclared, z.Complete, z.Depends }),
                worldAssets = new[] { XAssetType.GfxWorld, XAssetType.ClipMap, XAssetType.ClipMapPvs, XAssetType.MapEnts, XAssetType.AddonMapEnts }
                    .SelectMany(t => database.AssetsOfType(t).Select(a => new { type = t.ToString(), a.Name, a.DefiningZone, a.IsDefault })),
                geometry = new { vertices = world.Vertices.Count, indices = world.Indices.Count, surfaces = world.Surfaces.Count, props = stats.StaticModelInstances, meshes = stats.StaticMeshes },
                stats.Lightmaps, stats.LightmapAtlasWidth, stats.LightmapAtlasHeight, stats.SkyUnsupported,
                sky = world.Sky?.Model, collisionTriangles = world.Collision.Count, hulls = world.CollisionHulls.Count,
                stats.DefaultModels, stats.DefaultMaterials, documentBytes, documentHash, problems,
                elapsedMs = ms, mappedBytes = database.MappedBytes,
                visibleMapAccepted = false, materialTechniquesAccepted = false, lifecycleAccepted = false
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }

        Console.WriteLine($"{(problems.Count == 0 ? "OK  " : "FAIL")} {mapName,-24} v={world.Vertices.Count} i={world.Indices.Count} " +
            $"surf={world.Surfaces.Count} mat={materials} smodel={stats.StaticModelInstances} " +
            $"(instanced {stats.StaticModelsInstanced}, baked {stats.StaticModelsBaked}, no geometry {stats.StaticModelsWithoutGeometry}) " +
            $"meshes={world.StaticMeshes.Count} WJ01={documentBytes / 1048576.0:F1}MiB " +
            $"coll={solid} (terrain {stats.CollisionTerrainTriangles}, flat brush {stats.CollisionBrushTriangles}) " +
            $"hulls={world.CollisionHulls.Count} " +
            $"cmBrushes={world.CmBrushes.Count} " +
            $"ents={world.Entities.Count} spawns={stats.SpawnEntities} start={stats.PlayerStartSource} " +
            $"default-stub models={stats.DefaultModels.Count} materials={stats.DefaultMaterials.Count} load {loadMs} ms, " +
            $"extract {extractMs - loadMs} ms, total {ms} ms");
        foreach (string model in stats.DefaultModels)
            Console.WriteLine($"  default-stub xmodel (a copy of void): {model}");
        foreach (string material in stats.DefaultMaterials)
            Console.WriteLine($"  default-stub material (a copy of $default): {material}");
        if (verbose)
        {
            Console.WriteLine($"  world surfaces   {stats.WorldSurfaceCount}: emitted {stats.WorldSurfacesEmitted}, outside draw ranges {stats.WorldSurfacesOutsideDrawRanges}, " +
                $"no-draw {stats.WorldSurfacesSkippedNoDraw}, sky {stats.WorldSurfacesSkippedSky}, no triangles {stats.WorldSurfacesEmptyTris}");
            Console.WriteLine($"  world vertices   {stats.WorldVertices} unique over {stats.WorldVertexBases} vertexDataOffset0 bases");
            Console.WriteLine($"  lightmaps        {stats.Lightmaps} textures, {stats.LightmappedSurfaces} surfaces, atlas {stats.LightmapAtlasWidth}x{stats.LightmapAtlasHeight}");
            Console.WriteLine($"  static models    {stats.StaticModelInstances} placements: {stats.StaticModelsInstanced} instanced, {stats.StaticModelsBaked} baked " +
                $"(mirrored {stats.StaticModelsBakedMirrored}, non-rigid {stats.StaticModelsBakedNonRigid}, scale out of range {stats.StaticModelsBakedScale}; " +
                $"{stats.StaticVerticesBaked} vertices), {stats.StaticModelsWithoutGeometry} of models whose LOD 0 draws nothing");
            if (world.Visibility is { } worldVisibility)
            {
                long memberships = worldVisibility.Cells.Sum(c => (long)(c.Surfaces?.Length ?? 0));
                int listed = worldVisibility.Cells.Count(c => c.Surfaces is not null);
                int covered = worldVisibility.Cells.Where(c => c.Surfaces is not null).SelectMany(c => c.Surfaces!).Distinct().Count();
                Console.WriteLine($"  cell surfaces    {worldVisibility.Cells.Length} cells ({listed} with a surface list): {memberships} memberships over {covered} of {world.Surfaces.Count} emitted surfaces " +
                    $"(a surface in no cell is never cell-culled)");
            }
            Console.WriteLine($"  static cull      instanced placements culled at: draw-inst cullDist {stats.StaticModelsCullFromDrawInst}, " +
                $"model LOD cull-out {stats.StaticModelsCullFromModelLods} ({stats.StaticModelsCullFromDefaultModelLods} default void entries), never (not positive) {stats.StaticModelsCullNotPositive}");
            Console.WriteLine($"  baked cull       {stats.StaticModelsBaked} baked placements: {stats.StaticModelsBakedCulled} publish a surface cullDistance, " +
                $"never (not positive) {stats.StaticModelsBakedCullNotPositive}");
            // G-B14j: WJ01 v13 staticMeshInstances[].lighting (T6LightGrid.SampleStaticModel, R_SetAllStaticModelLighting 008cd6c0).
            Console.WriteLine($"  static lighting  {stats.StaticModelsLit} of {stats.StaticModelsInstanced} instanced placements carry a lighting record " +
                $"({stats.StaticModelLightingGrid} light grid; visibility 1 on {stats.StaticModelsLitVisibilityOne}, 0 on {stats.StaticModelsLitVisibilityZero}; " +
                $"{stats.StaticModelLightingCubes} distinct probe cubes, {stats.StaticModelsLitWithoutCube} without a cube image); " +
                $"PORT-OMITTED: the {stats.StaticModelsBaked} baked placements carry none (WJ01 surfaces have no lighting member)");
            Console.WriteLine($"  light assignment world surfaces [{stats.WorldSurfacePrimaryLights}], instanced placements " +
                $"[{stats.StaticInstancePrimaryLights}], baked placements [{stats.StaticBakedPrimaryLights}] " +
                $"({stats.PrimaryLightsPublished} published lights, sun slot {stats.SunPrimaryLightIndex}, {stats.PrimaryLightAssignmentOmitted.Count} PORT-OMITTED)");
            foreach (string line in stats.PrimaryLightAssignmentOmitted)
                Console.WriteLine($"  {line}");
            if (cullProbe is { } camera)
            {
                int stopped = stats.StaticModelsCullTightened.Count(t =>
                    Vector3.Distance(t.Origin, camera) is var d && d > t.Published && d <= t.CullDist);
                int within = stats.StaticModelsCullTightened.Count(t => Vector3.Distance(t.Origin, camera) <= t.Published);
                Console.WriteLine($"  cull probe       camera {camera}: of {stats.StaticModelsCullTightened.Count} tightened placements " +
                    $"{stopped} are beyond their model LOD cull-out but inside their baked cullDist (drawn before, culled now), " +
                    $"{within} within both, {stats.StaticModelsCullTightened.Count - stopped - within} beyond both");
            }
            Console.WriteLine($"  static meshes    {stats.StaticMeshes} XModels extracted ({stats.StaticMeshesPublished} published), {stats.StaticMeshSections} sections, " +
                $"{stats.StaticMeshVertices} vertices; skipped surfaces: cameraRegion 10 {stats.StaticSurfacesSkippedCameraRegion}, " +
                $"quantized {stats.StaticSurfacesSkippedQuantized}, no verts {stats.StaticSurfacesSkippedNoVerts}");
            Console.WriteLine($"  vertex decode    {stats.ZeroLengthNormals} zero-length normals, {stats.NaNTexCoords} NaN texcoord components decoded as 0");
            Console.WriteLine($"  collision        {stats.CollisionLeafsReached} leafs; terrain: {stats.CollisionPartitions} partitions, {stats.CollisionTerrainTriangles} triangles, {stats.CollisionTerrainWalkableEdges} walkable edges, " +
                $"{stats.CollisionTerrainDegenerate} degenerate dropped");
            Console.WriteLine($"  collision        brushes: {stats.CollisionBrushes} brushes ({stats.CollisionBrushesWithoutVerts} with numverts 0, {stats.CollisionBrushesEmpty} other without faces), " +
                $"{stats.CollisionBrushHulls} hulls with {stats.CollisionHullFaces} faces ({stats.CollisionHullFacesWithoutPlane} on no brush plane), " +
                $"{stats.CollisionBrushesFlat} flat as {stats.CollisionBrushTriangles} triangles, " +
                $"{stats.CollisionBrushDegenerate} degenerate dropped; verts not on a hull face {stats.CollisionBrushVertsNotOnHull}/{stats.CollisionBrushVerts}");
            Console.WriteLine($"  entities         {stats.EntitiesParsed} parsed; emitted {world.Entities.Count} (worldspawn + {stats.SpawnEntities} spawns + player_start from {stats.PlayerStartSource})");
            Console.WriteLine($"  bounds           ({min.X:F1} {min.Y:F1} {min.Z:F1}) .. ({max.X:F1} {max.Y:F1} {max.Z:F1})");
            if (world.Sky is { } sky)
                Console.WriteLine($"  sky              {sky.Model}: material {sky.Material}, cube {sky.CubeImage}, " +
                    $"skyBoxRotationSize ({string.Join(' ', sky.SkyBoxRotationSize)}), skyColorParms ({string.Join(' ', sky.SkyColorParms)})");
            var contents = world.Collision.Select(c => c.Contents).Concat(world.CollisionHulls.Select(h => h.Contents))
                .GroupBy(c => c).OrderByDescending(g => g.Count()).Select(g => $"0x{g.Key:X}:{g.Count()}");
            Console.WriteLine($"  contents         {string.Join(' ', contents)}");
            var types = world.Collision.Select(c => c.SurfaceFlags)
                .Concat(world.CollisionHulls.SelectMany(h => h.Faces.Select(f => f.SurfaceFlags)))
                .GroupBy(T6SurfaceTypes.SurfaceType).OrderByDescending(g => g.Count())
                .Select(g => $"{T6SurfaceTypes.SurfaceTypeName(g.Key)}:{g.Count()}");
            Console.WriteLine($"  surface types    {string.Join(' ', types)}");
        }
        foreach (var problem in problems.Take(10))
            Console.WriteLine($"  problem: {problem}");
        if (probe)
            Probe(world);
        if (cmProbe)
            ProbeCm(world);
        return problems.Count == 0;
    }

    /// <summary>The spawn floor points, as the provider publishes them (PlayerStart.FromFloorPoint of the origin).</summary>
    static IEnumerable<Vector3> SpawnFloors(T6World world)
    {
        foreach (var entity in world.Entities)
        {
            string classname = entity.GetValueOrDefault("classname") ?? "";
            if (!(classname.EndsWith("_spawn", StringComparison.Ordinal) || classname.StartsWith("info_player_", StringComparison.Ordinal)) ||
                !entity.TryGetValue("origin", out string? origin))
                continue;
            var parts = origin.Split(' ');
            yield return new Vector3(float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
                float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture)) -
                new Vector3(0, 0, Ferrite.Managed.PlayerStart.CapsuleHalfHeight);
        }
    }

    /// <summary>
    /// A line through every published collision surface: the nearest crossing of a two-sided triangle, or the entry
    /// face of a convex hull (the face whose plane the line crosses last on the way in; its flags are the ones the
    /// provider published for that face, CM_TraceThroughBrush's lead side). A start inside a hull is reported as such.
    /// </summary>
    const uint ProbeMask = 0x2818011;

    static void ProbeCm(T6World world)
    {
        Vector3 floor = SpawnFloors(world).First();
        Vector3 start = floor + new Vector3(0, 0, 64);
        Vector3 end = floor - new Vector3(0, 0, 64);
        var result = T6CmStaticTrace.Clip(world, start, end,
            new(-6f), new(6f), ProbeMask);
        Vector3 contact = Vector3.Lerp(start, end, result.Fraction);
        Console.WriteLine($"cm-probe {world.MapName} spawn=({floor.X:F1} {floor.Y:F1} {floor.Z:F1}) " +
            $"fraction={result.Fraction:R} contact=({contact.X:F1} {contact.Y:F1} {contact.Z:F1}) " +
            $"normal=({result.Normal.X:F3} {result.Normal.Y:F3} {result.Normal.Z:F3}) " +
            $"walkable={result.Walkable} startsolid={result.StartSolid} allsolid={result.AllSolid} " +
            $"contents=0x{result.ContentsFlags:X} sflags=0x{result.SurfaceFlags:X} " +
            $"partition={result.PartitionIndex} triangle={result.TriangleIndex}");
    }

    static void Probe(T6World world)
    {
        foreach (Vector3 floor in SpawnFloors(world).Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z))
        {
            Vector3 start = floor + new Vector3(0, 0, 64), end = floor - new Vector3(0, 0, 64);
            Vector3 dir = end - start;
            float best = float.MaxValue;
            uint contents = 0, flags = 0;
            bool startSolid = false;
            foreach (var t in world.Collision.Where(t => (t.Contents & ProbeMask) != 0))
            {
                if (IntersectTriangle(start, dir, t.A, t.B, t.C) is { } time && time < best)
                    (best, contents, flags) = (time, t.Contents, t.SurfaceFlags);
            }
            foreach (var hull in world.CollisionHulls.Where(h => (h.Contents & ProbeMask) != 0))
            {
                float enter = 0, exit = 1;
                uint entryFlags = hull.SurfaceFlags;
                bool inside = true, missed = false;
                foreach (var face in hull.Faces)
                {
                    Vector3 n = Vector3.Normalize(Vector3.Cross(face.Points[1] - face.Points[0], face.Points[2] - face.Points[0]));
                    float d = Vector3.Dot(n, face.Points[0]);
                    float s0 = Vector3.Dot(n, start) - d, dn = Vector3.Dot(n, dir);
                    if (s0 > 0) inside = false;
                    if (MathF.Abs(dn) < 1e-9f)
                    {
                        if (s0 > 0) missed = true;
                        continue;
                    }
                    float time = -s0 / dn;
                    if (dn < 0)
                    {
                        if (time > enter) { enter = time; entryFlags = face.SurfaceFlags; }
                    }
                    else if (time < exit)
                        exit = time;
                }
                if (missed || enter > exit)
                    continue;
                if (inside)
                {
                    if (0 < best) (best, contents, flags, startSolid) = (0, hull.Contents, hull.SurfaceFlags, true);
                    continue;
                }
                if (enter < best)
                    (best, contents, flags, startSolid) = (enter, hull.Contents, entryFlags, false);
            }
            string at = $"({floor.X:F1} {floor.Y:F1} {floor.Z:F1})";
            if (best > 1)
            {
                Console.WriteLine($"collision-probe {at} miss");
                continue;
            }
            float z = start.Z + dir.Z * best;
            int type = T6SurfaceTypes.SurfaceType(flags);
            Console.WriteLine($"collision-probe {at} z={z:F1} type={T6SurfaceTypes.SurfaceTypeName(type)}({type}) " +
                $"sflags=0x{flags:X} contents=0x{contents:X}{(startSolid ? " startsolid" : "")}");
        }
    }

    static float? IntersectTriangle(Vector3 origin, Vector3 dir, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f)
            return null;
        float inv = 1 / det;
        Vector3 s = origin - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return null;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(dir, q) * inv;
        if (v < 0 || u + v > 1) return null;
        float t = Vector3.Dot(e2, q) * inv;
        return t >= 0 && t <= 1 ? t : null;
    }

    static List<string> Validate(T6World world, out Vector3 min, out Vector3 max, bool inspection = false)
    {
        var problems = new List<string>();
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        if (world.Vertices.Count == 0)
            problems.Add("no vertices");
        if (world.Surfaces.Count == 0)
            problems.Add("no surfaces");
        for (int i = 0; i < world.Vertices.Count; ++i)
        {
            var v = world.Vertices[i];
            if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) || !float.IsFinite(v.TexCoord.Y))
            {
                problems.Add($"vertex {i} not finite");
                continue;
            }
            float length = v.Normal.Length();
            if (length != 0 && MathF.Abs(length - 1) > 1e-3f)
                problems.Add($"vertex {i} normal length {length}");
            min = Vector3.Min(min, v.Position);
            max = Vector3.Max(max, v.Position);
        }
        for (int i = 0; i < world.Indices.Count; ++i)
            if (world.Indices[i] >= world.Vertices.Count)
                problems.Add($"index {i} = {world.Indices[i]} >= {world.Vertices.Count}");
        if (world.Indices.Count % 3 != 0)
            problems.Add($"index count {world.Indices.Count} not a multiple of 3");
        foreach (var s in world.Surfaces)
        {
            if (s.IndexCount == 0 || s.IndexCount % 3 != 0 || (ulong)s.FirstIndex + s.IndexCount > (ulong)world.Indices.Count)
                problems.Add($"surface {s} has an invalid index range");
            if (string.IsNullOrEmpty(s.Material))
                problems.Add($"surface {s} has no material");
        }
        for (int i = 0; i < world.Collision.Count; ++i)
        {
            var t = world.Collision[i];
            if (!Finite(t.A) || !Finite(t.B) || !Finite(t.C))
                problems.Add($"collision triangle {i} not finite");
            else if (Vector3.Cross(t.C - t.A, t.B - t.A).Length() <= 1e-6f)
                problems.Add($"collision triangle {i} degenerate");
            if (t.Contents == 0)
                problems.Add($"collision triangle {i} has no contents");
        }
        foreach (T6CmBrush brush in world.CmBrushes)
        {
            if (!Finite(brush.Mins) || !Finite(brush.Maxs) ||
                brush.Mins.X > brush.Maxs.X || brush.Mins.Y > brush.Maxs.Y ||
                brush.Mins.Z > brush.Maxs.Z || brush.AxialPlanes.Length != 6)
                problems.Add($"CM brush {brush.Brush} has invalid axial bounds");
            foreach (T6CmBrushPlane plane in brush.AxialPlanes.Concat(brush.SidePlanes))
                if (!Finite(plane.Normal) || !float.IsFinite(plane.Distance))
                    problems.Add($"CM brush {brush.Brush} has a non-finite plane");
        }
        if (world.Entities.Count == 0 || !world.Entities[0].TryGetValue("classname", out string? first) || first != "worldspawn")
            problems.Add("first entity is not worldspawn");
        else if (!world.Entities[0].TryGetValue("level_name", out string? level) || level != world.MapName)
            problems.Add("worldspawn has no level_name");
        foreach (var e in world.Entities)
        {
            if (!e.TryGetValue("classname", out string? classname) || classname.Length == 0)
                problems.Add("entity without classname");
            else if (e.ContainsKey("model") && T6ContentPlugin.IsModelPropClass(classname))
                problems.Add($"forbidden model-bearing entity {classname}");
        }
        foreach (var (name, mesh) in world.StaticMeshes)
        {
            string identity = T6ContentPlugin.StaticMeshIdentity(name);
            if (identity[(identity.LastIndexOf('/') + 1)..].Contains('.'))
                problems.Add($"static mesh identity '{identity}' has a '.' in its last segment");
            if (mesh.Sections.Count is 0 or > T6ContentPlugin.MaximumStaticMeshSections)
                problems.Add($"static mesh {name} has {mesh.Sections.Count} sections");
            foreach (var section in mesh.Sections)
                if (section.IndexCount == 0 || section.IndexCount % 3 != 0 ||
                    (ulong)section.FirstIndex + section.IndexCount > (ulong)mesh.Indices.Count || section.Material.Length == 0)
                    problems.Add($"static mesh {name} section {section} is invalid");
            if (mesh.Indices.Any(i => i >= mesh.Vertices.Count))
                problems.Add($"static mesh {name} has an out-of-range index");
            if (mesh.Vertices.Any(v => !Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) ||
                    !float.IsFinite(v.TexCoord.Y)))
                problems.Add($"static mesh {name} has a non-finite vertex");
        }
        foreach (var instance in world.StaticMeshInstances)
        {
            if (!world.StaticMeshes.ContainsKey(instance.Mesh))
                problems.Add($"instance of {instance.Mesh} places no mesh");
            // convert_world static_mesh_instance, in double precision as an independent check.
            Vector3[] axes = [instance.Forward, instance.Left, instance.Up];
            if (axes.Any(a => Math.Abs(Math.Sqrt((double)a.X * a.X + (double)a.Y * a.Y + (double)a.Z * a.Z) - 1) > 1.001e-3) ||
                Math.Abs(Vector3.Dot(instance.Forward, instance.Left)) > 1.001e-3f ||
                Math.Abs(Vector3.Dot(instance.Forward, instance.Up)) > 1.001e-3f ||
                Math.Abs(Vector3.Dot(instance.Left, instance.Up)) > 1.001e-3f ||
                Vector3.Dot(Vector3.Cross(instance.Forward, instance.Left), instance.Up) <= 0 ||
                !(instance.Scale >= 0.001f && instance.Scale <= 1024f) || !Finite(instance.Origin))
                problems.Add($"instance of {instance.Mesh} at {instance.Origin} is not a rigid right-handed placement in scale range");
        }
        if (!inspection && world.Entities.Count(e => e.TryGetValue("classname", out string? c) && c == "player_start") != 1)
            problems.Add("expected exactly one player_start");
        return problems;
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
