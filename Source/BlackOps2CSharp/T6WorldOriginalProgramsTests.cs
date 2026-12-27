using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

internal static class T6WorldOriginalProgramsTests
{
    [HudSuite("world-original-programs")]
    static void CheckWorldOriginalPrograms(T6HudRig rig)
    {
        CheckConfigParsingAndEnvOverride(rig);
        CheckProductDigestAndWj01ModeSensitivity(rig);
        CheckLiveMpRaidOriginalHostHeadlessPreparation(rig);
    }

    static void CheckConfigParsingAndEnvOverride(T6HudRig rig)
    {
        string? priorEnv = Environment.GetEnvironmentVariable(T6WorldProgramsConfig.EnvironmentVariable);
        string tempDir = Path.Combine(Path.GetTempPath(), $"t6_world_programs_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string originalFemproj = Path.Combine(tempDir, "original.femproj");
        string convertedFemproj = Path.Combine(tempDir, "converted.femproj");
        string emptyFemproj = Path.Combine(tempDir, "empty.femproj");

        try
        {
            File.WriteAllText(originalFemproj, """{"T6Rendering":{"WorldPrograms":"Original"}}""");
            File.WriteAllText(convertedFemproj, """{"T6Rendering":{"WorldPrograms":"Converted"}}""");
            File.WriteAllText(emptyFemproj, """{"FileVersion":2}""");

            Environment.SetEnvironmentVariable(T6WorldProgramsConfig.EnvironmentVariable, null);
            T6WorldProgramsConfig.SetDefaultDescriptorPath(null);

            rig.CheckEqual(T6WorldProgramsConfig.Resolve(null), T6WorldProgramsMode.Original,
                "T6WorldProgramsConfig defaults to Original when env var and descriptor are absent");
            rig.Check(T6WorldProgramsConfig.IsOriginal,
                "T6WorldProgramsConfig.IsOriginal is true by default when env var and descriptor are absent");
            rig.CheckEqual(T6WorldProgramsConfig.Resolve(emptyFemproj), T6WorldProgramsMode.Original,
                "T6WorldProgramsConfig defaults to Original when T6Rendering block is absent");
            rig.CheckEqual(T6WorldProgramsConfig.Resolve(convertedFemproj), T6WorldProgramsMode.Converted,
                "T6WorldProgramsConfig reads Converted from .femproj T6Rendering.WorldPrograms");
            rig.CheckEqual(T6WorldProgramsConfig.Resolve(originalFemproj), T6WorldProgramsMode.Original,
                "T6WorldProgramsConfig reads Original from .femproj T6Rendering.WorldPrograms");

            // Case-insensitive env override takes precedence over .femproj in both directions.
            Environment.SetEnvironmentVariable(T6WorldProgramsConfig.EnvironmentVariable, "original");
            rig.CheckEqual(T6WorldProgramsConfig.Resolve(convertedFemproj), T6WorldProgramsMode.Original,
                "T6_WORLD_PROGRAMS=original overrides Converted .femproj (case-insensitive)");

            Environment.SetEnvironmentVariable(T6WorldProgramsConfig.EnvironmentVariable, "CONVERTED");
            rig.CheckEqual(T6WorldProgramsConfig.Resolve(originalFemproj), T6WorldProgramsMode.Converted,
                "T6_WORLD_PROGRAMS=CONVERTED overrides Original .femproj (case-insensitive)");
            rig.CheckEqual(T6WorldProgramsConfig.Resolve(null), T6WorldProgramsMode.Converted,
                "T6_WORLD_PROGRAMS=CONVERTED overrides default Original mode");

            // Invalid env var value is rejected explicitly.
            Environment.SetEnvironmentVariable(T6WorldProgramsConfig.EnvironmentVariable, "bogus_mode");
            bool rejectedInvalid = false;
            try
            {
                _ = T6WorldProgramsConfig.Resolve(convertedFemproj);
            }
            catch (ArgumentException)
            {
                rejectedInvalid = true;
            }
            rig.Check(rejectedInvalid, "T6WorldProgramsConfig rejects invalid T6_WORLD_PROGRAMS values");
        }
        finally
        {
            Environment.SetEnvironmentVariable(T6WorldProgramsConfig.EnvironmentVariable, priorEnv);
            T6WorldProgramsConfig.SetDefaultDescriptorPath(null);
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static void CheckProductDigestAndWj01ModeSensitivity(T6HudRig rig)
    {
        // 1. ProductDigest sensitivity to Converted vs Original.
        ExternalContentDigest convertedDigestA = T6ContentPlugin.ComputeModeDigestPrefix(
            "MJ01", T6ContentPlugin.FourCC.MAT0, T6ContentPlugin.SubtypeMaterial, T6WorldProgramsMode.Converted);
        ExternalContentDigest convertedDigestB = T6ContentPlugin.ComputeModeDigestPrefix(
            "MJ01", T6ContentPlugin.FourCC.MAT0, T6ContentPlugin.SubtypeMaterial, T6WorldProgramsMode.Converted);
        ExternalContentDigest originalDigest = T6ContentPlugin.ComputeModeDigestPrefix(
            "MJ01", T6ContentPlugin.FourCC.MAT0, T6ContentPlugin.SubtypeMaterial, T6WorldProgramsMode.Original);

        rig.Check(convertedDigestA == convertedDigestB,
            "ProductDigest prefix is deterministic for Converted mode");
        rig.Check(convertedDigestA != originalDigest,
            "ProductDigest prefix differs between Converted and Original modes");

        // 2. WJ01 invariants in Original mode vs Converted mode.
        var world = new T6World { MapName = "mp_synthetic" };
        world.Vertices.Add(new T6Vertex(new Vector3(-100f, -200f, -50f), Vector3.UnitZ, Vector2.Zero));
        world.Vertices.Add(new T6Vertex(new Vector3(300f, -200f, -50f), Vector3.UnitZ, new Vector2(1f, 0f)));
        world.Vertices.Add(new T6Vertex(new Vector3(300f, 400f, 500f), Vector3.UnitZ, new Vector2(1f, 1f)));
        world.Indices.Add(0u);
        world.Indices.Add(1u);
        world.Indices.Add(2u);
        world.Surfaces.Add(new T6Surface(0u, 3u, "mtl_wall", 0f, 0u));

        var skyMesh = new T6StaticMesh { Name = "sky_model" };
        skyMesh.Vertices.AddRange([
            new T6Vertex(Vector3.Zero, Vector3.UnitZ, Vector2.Zero),
            new T6Vertex(Vector3.UnitX, Vector3.UnitZ, Vector2.UnitX),
            new T6Vertex(Vector3.UnitY, Vector3.UnitZ, Vector2.UnitY),
        ]);
        skyMesh.Indices.AddRange([0u, 1u, 2u]);
        skyMesh.Sections.Add(new T6MeshSection(0u, 3u, "mtl_sky"));

        var propMesh = new T6StaticMesh { Name = "prop_model" };
        propMesh.Vertices.AddRange([
            new T6Vertex(Vector3.Zero, Vector3.UnitZ, Vector2.Zero),
            new T6Vertex(Vector3.UnitX, Vector3.UnitZ, Vector2.UnitX),
            new T6Vertex(Vector3.UnitY, Vector3.UnitZ, Vector2.UnitY),
        ]);
        propMesh.Indices.AddRange([0u, 1u, 2u]);
        propMesh.Sections.Add(new T6MeshSection(0u, 3u, "mtl_prop"));
        world.StaticMeshes["sky_model"] = skyMesh;
        world.StaticMeshes["prop_model"] = propMesh;
        world.Sky = new T6Sky("sky_model", "mtl_sky", "sky_cube", 0, false, [0, 0, 0, 0], [0, 0, 0, 0], 0f, skyMesh);
        world.StaticMeshInstances.Add(new T6StaticMeshInstance("prop_model", Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f, PlacedStatic: true));
        world.StaticMeshInstances.Add(new T6StaticMeshInstance("sky_model", Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1000f, PlacedStatic: false));
        world.Visibility = new T6WorldVisibility(
            [new T6VisibilityCell(new Vector3(-100, -200, -50), new Vector3(300, 400, 500), [0u, 1u], [], [0u], null)],
            null);

        byte[] convertedBytes = T6ContentPlugin.WriteWorldDocument(
            world, "mp_synthetic", 1024UL, 0x1234u, 1024UL * 1024UL, out var convertedStats, T6WorldProgramsMode.Converted);
        byte[] originalBytes = T6ContentPlugin.WriteWorldDocument(
            world, "mp_synthetic", 1024UL, 0x1234u, 1024UL * 1024UL, out var originalStats, T6WorldProgramsMode.Original);

        using JsonDocument convertedDoc = JsonDocument.Parse(convertedBytes);
        using JsonDocument originalDoc = JsonDocument.Parse(originalBytes);

        rig.Check(convertedStats.Surfaces == 1 && convertedStats.StaticMeshInstances == 2 &&
                  convertedDoc.RootElement.TryGetProperty("visibility", out _),
            "Converted WJ01 retains surfaces, all staticMeshInstances, and visibility");

        rig.Check(originalStats.Surfaces == 1 && originalStats.StaticMeshInstances == 1 &&
                  !originalDoc.RootElement.TryGetProperty("visibility", out _) &&
                  !originalDoc.RootElement.TryGetProperty("bakedLightmap", out _),
            "Original WJ01 omits visibility/bakedLightmap, keeps only sky staticMeshInstance, and emits 1 degenerate surface");

        JsonElement origVerts = originalDoc.RootElement.GetProperty("vertices");
        rig.CheckEqual(origVerts.GetArrayLength(), 4,
            "Original WJ01 emits 4 vertices preserving [worldMin, worldMax] bounds");
        rig.Check(origVerts[0][0].GetSingle() == -100f && origVerts[0][1].GetSingle() == -200f && origVerts[0][2].GetSingle() == -50f &&
                  origVerts[3][0].GetSingle() == 300f && origVerts[3][1].GetSingle() == 400f && origVerts[3][2].GetSingle() == 500f,
            "Original WJ01 vertices preserve exact full world bounds");
    }

    static void CheckLiveMpRaidOriginalHostHeadlessPreparation(T6HudRig rig)
    {
        XAssetDatabase db = rig.Game.Database;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld)
            .First(e => !db.IsDefault(XAssetType.GfxWorld, e.Name))
            .Header;

        var logs = new List<string>();
        PreparedOriginalWorldHostResult prepared = T6WorldOriginalProgramsHost.PrepareHeadless(
            db, gfxWorld, db.PackRegistry as T6ImageSource, logs.Add);

        // Census counted 240 lit PSO keys; adding emissive BSP/static-model + water distortion PSOs keeps total well bounded.
        rig.Check(prepared.UniquePsoCount > 0 && prepared.UniquePsoCount <= 340,
            $"mp_raid original host UniquePsoCount={prepared.UniquePsoCount} is within <= 340 budget");
        rig.Check(prepared.BspDrawCount > 0,
            $"mp_raid original host prepares BSP draws ({prepared.BspDrawCount}; t3={prepared.Bsp.Technique3Count}, t4={prepared.Bsp.Technique4Count}, t5={prepared.Bsp.Technique5Count})");
        rig.Check(prepared.Bsp.Technique3Count > 0,
            $"mp_raid original host prepares emissive BSP surfaces (t3={prepared.Bsp.Technique3Count})");
        rig.Check(prepared.Bsp.RequiresFloatZ && prepared.Bsp.RequiresResolvedScene,
            "mp_raid original host detects FloatZ and ResolvedScene AfterOpaque view-texture requirements");
        rig.Check(prepared.StaticModelDrawCount > 0 && prepared.PreparedStaticModelPlacementCount > 0,
            $"mp_raid original host prepares static-model draws ({prepared.StaticModelDrawCount} draws across {prepared.PreparedStaticModelPlacementCount} placements; t3={prepared.StaticModels.Technique3SectionCount}, t4={prepared.StaticModels.Technique4SectionCount}, t5={prepared.StaticModels.Technique5SectionCount})");
        rig.Check(prepared.StaticModels.Technique3SectionCount > 0,
            $"mp_raid original host prepares emissive static-model sections (t3={prepared.StaticModels.Technique3SectionCount})");

        rig.CheckEqual(prepared.RefusedBspSurfaces.Count, 0,
            $"mp_raid original host refuses 0 BSP surfaces (refused={prepared.RefusedBspSurfaces.Count}; reasons: {string.Join("; ", prepared.Bsp.RefusalReasons.Take(3))})");
        rig.CheckEqual(prepared.RefusedStaticModelPlacements.Count, 0,
            $"mp_raid original host refuses 0 static-model placements (reasons: {string.Join("; ", prepared.StaticModelRefusalReasons.Take(3))})");

        var waterDraws = prepared.Bsp.Draws.Where(d =>
            d.MaterialName.Contains("water_pool_mp_raid", StringComparison.OrdinalIgnoreCase) ||
            d.MaterialName.Contains("water_pool_mp_la", StringComparison.OrdinalIgnoreCase)).ToList();
        rig.Check(waterDraws.Count > 0 &&
                  waterDraws.All(d => d.Composition == WorldIndexedComposition.WorldTransparency &&
                                      d.Program.UsesFloatZ && d.Program.UsesResolvedScene),
            $"mp_raid original host water pool draws ({waterDraws.Count}) route to WorldTransparency with FloatZ and ResolvedScene ViewInput slots");
        rig.Check(waterDraws.All(d =>
            {
                int psCb0Index = Array.FindIndex(d.Program.ConstantLayout,
                    static c => c.Stage == WorldProgramStage.Pixel && c.ShaderRegister == 0);
                if (psCb0Index < 0)
                    return false;
                WorldProgramConstantData psCb0 = d.Constants[psCb0Index];
                if (psCb0.RenderTargetSizeOffset < 0 || psCb0.Bytes.Length < 96 * 16)
                    return false;
                float zNearX = BitConverter.ToSingle(psCb0.Bytes.Span.Slice(58 * 16, 4));
                float hdrControl0X = BitConverter.ToSingle(psCb0.Bytes.Span.Slice(20 * 16, 4));
                return float.IsFinite(zNearX) && zNearX > 0f &&
                       float.IsFinite(hdrControl0X) && hdrControl0X > 0f &&
                       d.GameTimeSlots.Length > 0;
            }),
            "mp_raid water pool draws carry RenderTargetSize patch, positive cb0[58].x (CodeZNear), positive cb0[20].x (CodeHdrControl0), and cb2 GameTime slots");

        // Verify BuildSceneCodeConstants populates non-zero windDirection (1, 0, 0, 0) so treecanopy VS rsq(dot(cb0[0].xyz, cb0[0].xyz)) is finite.
        T6CodeConstants sceneConstants = T6WorldOriginalProgramsHost.BuildSceneCodeConstants(db.Memory, gfxWorld);
        rig.Check(sceneConstants.TryGetSceneCode(T6CodeConstants.CodeWindDirection, out Vector4 sceneWind) &&
                  sceneWind == T6CodeConstants.DefaultWindDirectionAndSpeed,
            "BuildSceneCodeConstants sets CodeWindDirection to (1, 0, 0, 0) so swaying foliage shaders never produce NaN");

        CheckPerCellBspBatchingBoundsReduction(rig, prepared);
        CheckSceneConstantBufferDeduplicationAndDynamicUpdates(rig, prepared);
        CheckMultithreadedPrewarmAndDeterminism(rig, db, gfxWorld, prepared);
    }

    static void CheckPerCellBspBatchingBoundsReduction(T6HudRig rig, PreparedOriginalWorldHostResult prepared)
    {
        IReadOnlyList<PreparedPassDraw> bspDraws = prepared.Bsp.Draws;
        rig.Check(bspDraws.Count > 0, "mp_raid per-cell BSP batching emitted non-zero draws");

        var distinctClusters = new HashSet<int>();
        int gfxCellDraws = 0;
        double sumPerCellVolume = 0.0;
        double sumPerCellExtent = 0.0;

        // Re-aggregate by map-wide key (MaterialName, Technique, PassIndex, LightmapIndex, ReflectionProbeIndex)
        // to measure how much per-cell batching shrinks batch AABBs compared to map-wide batching.
        var mapWideBounds = new Dictionary<(string Material, int Technique, int Pass, byte Lmap, byte Probe), (Vector3 Min, Vector3 Max)>();

        for (int i = 0; i < bspDraws.Count; ++i)
        {
            PreparedPassDraw d = bspDraws[i];
            distinctClusters.Add(d.CellOrClusterId);
            if (d.CellOrClusterId >= 0)
                ++gfxCellDraws;

            Vector3 size = Vector3.Max(Vector3.Zero, d.BoundsMax - d.BoundsMin);
            sumPerCellVolume += (double)size.X * size.Y * size.Z;
            sumPerCellExtent += size.Length();

            var wideKey = (d.MaterialName, d.Technique, d.PassIndex, d.LightmapIndex, d.ReflectionProbeIndex);
            if (mapWideBounds.TryGetValue(wideKey, out var existing))
            {
                mapWideBounds[wideKey] = (Vector3.Min(existing.Min, d.BoundsMin), Vector3.Max(existing.Max, d.BoundsMax));
            }
            else
            {
                mapWideBounds[wideKey] = (d.BoundsMin, d.BoundsMax);
            }
        }

        double sumMapWideVolume = 0.0;
        double sumMapWideExtent = 0.0;
        foreach (var (_, (min, max)) in mapWideBounds)
        {
            Vector3 size = Vector3.Max(Vector3.Zero, max - min);
            sumMapWideVolume += (double)size.X * size.Y * size.Z;
            sumMapWideExtent += size.Length();
        }

        double avgPerCellVolume = sumPerCellVolume / bspDraws.Count;
        double avgMapWideVolume = sumMapWideVolume / mapWideBounds.Count;
        double avgPerCellExtent = sumPerCellExtent / bspDraws.Count;
        double avgMapWideExtent = sumMapWideExtent / mapWideBounds.Count;

        rig.Check(distinctClusters.Count > 1 && gfxCellDraws > 0,
            $"mp_raid per-cell BSP batching partitions draws across {distinctClusters.Count} cells/clusters ({gfxCellDraws}/{bspDraws.Count} in GfxWorld cells)");
        rig.Check(bspDraws.Count > mapWideBounds.Count &&
                  avgPerCellVolume < avgMapWideVolume * 0.75 &&
                  avgPerCellExtent < avgMapWideExtent * 0.8,
            $"mp_raid per-cell BSP batching reduces average batch AABB volume ({avgPerCellVolume:E2} vs map-wide {avgMapWideVolume:E2}) and extent ({avgPerCellExtent:F1}u vs {avgMapWideExtent:F1}u; {bspDraws.Count} per-cell draws vs {mapWideBounds.Count} map-wide draws)");
    }

    static void CheckMultithreadedPrewarmAndDeterminism(
        T6HudRig rig,
        XAssetDatabase db,
        uint gfxWorld,
        PreparedOriginalWorldHostResult firstPrepared)
    {
        T6ImageSource? imageSource = db.PackRegistry as T6ImageSource;

        // 1. Verify T6WorldCodeImages.PrepareForWorld populates TryGetModelLightingSh for mp_raid static models.
        using T6WorldCodeImages codeImages = T6WorldCodeImages.PrepareForWorld(db, gfxWorld, imageSource);
        int handleCount = codeImages.StaticModelLightingHandles.Count;
        int finiteShCount = 0;
        foreach (ushort colorsIndex in codeImages.StaticModelLightingHandles.Keys)
        {
            if (codeImages.TryGetModelLightingSh(colorsIndex, out T6ShLightingInput sh) &&
                IsFiniteVec4(sh.Sh0) && IsFiniteVec4(sh.Sh1) && IsFiniteVec4(sh.Sh2))
            {
                ++finiteShCount;
            }
        }
        rig.Check(handleCount > 0 && finiteShCount == handleCount,
            $"T6WorldCodeImages.TryGetModelLightingSh populated finite SH for all {finiteShCount}/{handleCount} mp_raid static-model colorsIndex entries");

        // 2. Verify PrewarmImages populates material images cleanly and is idempotent.
        var seenMatTech = new HashSet<(uint MaterialPtr, int Technique)>();
        var seenImages = new HashSet<uint>();
        var imageHeaders = new List<uint>();
        for (int i = 0; i < firstPrepared.StaticModels.Sections.Count; ++i)
        {
            StaticModelSectionPlan section = firstPrepared.StaticModels.Sections[i];
            if (!seenMatTech.Add((section.MaterialPtr, section.Technique)))
                continue;
            T6MaterialTechnique? techObj = section.Material.Technique(section.Technique);
            if (techObj is null)
                continue;
            for (int p = 0; p < techObj.Passes.Count; ++p)
            {
                T6MaterialPass pass = techObj.Passes[p];
                foreach (T6MaterialArgument arg in pass.DynamicArguments.Concat(pass.StableArguments))
                {
                    if (arg.Type == T6MaterialArgumentType.MaterialPixelSampler &&
                        arg.Texture is { Image: > 0 } texDef &&
                        seenImages.Add(texDef.Image))
                    {
                        imageHeaders.Add(texDef.Image);
                    }
                }
            }
        }

        int preparedBefore = codeImages.PreparedCount;
        codeImages.PrewarmImages(db, imageHeaders, imageSource);
        int preparedAfterFirst = codeImages.PreparedCount;
        long bytesAfterFirst = codeImages.TotalPreparedBytes;
        codeImages.PrewarmImages(db, imageHeaders, imageSource);
        rig.Check(imageHeaders.Count > 0 && preparedAfterFirst > preparedBefore,
            $"T6WorldCodeImages.PrewarmImages populated static-model material images ({preparedBefore} -> {preparedAfterFirst} from {imageHeaders.Count} headers)");
        rig.Check(codeImages.PreparedCount == preparedAfterFirst && codeImages.TotalPreparedBytes == bytesAfterFirst,
            "T6WorldCodeImages.PrewarmImages is idempotent on repeat calls");

        // 3. Verify repeated PrepareHeadless produces identical batch/section/program/refusal counts and PSO ordering.
        PreparedOriginalWorldHostResult secondPrepared = T6WorldOriginalProgramsHost.PrepareHeadless(
            db, gfxWorld, imageSource);
        rig.CheckEqual(secondPrepared.UniquePsoCount, firstPrepared.UniquePsoCount,
            "Repeated PrepareHeadless produces identical UniquePsoCount");
        rig.CheckEqual(secondPrepared.BspDrawCount, firstPrepared.BspDrawCount,
            "Repeated PrepareHeadless produces identical BspDrawCount");
        rig.CheckEqual(secondPrepared.StaticModelDrawCount, firstPrepared.StaticModelDrawCount,
            "Repeated PrepareHeadless produces identical StaticModelDrawCount");
        rig.CheckEqual(secondPrepared.PreparedStaticModelPlacementCount, firstPrepared.PreparedStaticModelPlacementCount,
            "Repeated PrepareHeadless produces identical PreparedStaticModelPlacementCount");
        rig.CheckEqual(secondPrepared.StaticModels.DrawnSectionCount, firstPrepared.StaticModels.DrawnSectionCount,
            "Repeated PrepareHeadless produces identical static-model DrawnSectionCount");
        rig.CheckEqual(secondPrepared.RefusedBspSurfaces.Count, firstPrepared.RefusedBspSurfaces.Count,
            "Repeated PrepareHeadless produces identical RefusedBspSurfaces count");
        rig.CheckEqual(secondPrepared.RefusedStaticModelPlacements.Count, firstPrepared.RefusedStaticModelPlacements.Count,
            "Repeated PrepareHeadless produces identical RefusedStaticModelPlacements count");
        rig.Check(
            secondPrepared.Bsp.UniquePrograms.Select(static p => p.PsoKey)
                .SequenceEqual(firstPrepared.Bsp.UniquePrograms.Select(static p => p.PsoKey)),
            "Repeated PrepareHeadless produces identical BSP PSO key ordering");

        static bool IsFiniteVec4(Vector4 v) =>
            float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
    }

    static void CheckSceneConstantBufferDeduplicationAndDynamicUpdates(T6HudRig rig, PreparedOriginalWorldHostResult prepared)
    {
        using var programs = new T6MaterialPrograms();
        int registeredCb0Slots = 0;
        for (int i = 0; i < prepared.Bsp.Draws.Count; ++i)
        {
            PreparedPassDraw draw = prepared.Bsp.Draws[i];
            WorldProgramConstantLayout[] layout = draw.Program.ConstantLayout;
            for (int c = 0; c < layout.Length; ++c)
            {
                if (layout[c].ShaderRegister == 0 && layout[c].ByteCount >= 512)
                {
                    programs.RegisterSceneBufferHeadless(layout[c].Stage, draw.Constants[c]);
                    ++registeredCb0Slots;
                }
            }
        }

        rig.Check(registeredCb0Slots > 50 && programs.DynamicSceneBufferCount > 0 && programs.DynamicSceneBufferCount <= 16,
            $"shared cb0 deduplication collapses {registeredCb0Slots} mp_raid BSP cb0 bindings into {programs.DynamicSceneBufferCount} <= 16 WorldConstantBuffers");

        var fogA = new T6ClientFog.Constants(
            FogColor: new(0.25f, 0.35f, 0.45f, 0.85f),
            FogConsts: new(-100f, 0.001f, 0.002f, 64f),
            FogConsts2: new(0.5f, 0.1f, 0.2f, 0.3f),
            SunFogDirection: new(0.4f, 0.3f, 0.866f, 0f),
            SunFogColor: new(1.0f, 0.9f, 0.7f, 0.5f),
            SunFog: new(0.8f, 0.2f, 0.6f, 0.9f));
        var fogB = new T6ClientFog.Constants(
            FogColor: new(0.6f, 0.5f, 0.4f, 0.75f),
            FogConsts: new(-250f, 0.003f, 0.004f, 128f),
            FogConsts2: new(0.25f, 0.2f, 0.3f, 0.4f),
            SunFogDirection: new(-0.5f, 0.5f, 0.707f, 0f),
            SunFogColor: new(0.95f, 0.85f, 0.65f, 0.4f),
            SunFog: new(0.7f, 0.3f, 0.5f, 0.8f));

        static Vector4 ReadVec4(ReadOnlySpan<byte> bytes, int offset) => new(
            BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 4, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 8, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset + 12, 4)));

        static bool AllBuffersMatch(IReadOnlyList<T6MaterialPrograms.DynamicSceneBuffer> buffers, in T6ClientFog.Constants fog, float exposureRemap)
        {
            Vector4 expectedHdr0 = T6CodeConstants.EncodeHdrControl0(exposureRemap);
            for (int i = 0; i < buffers.Count; ++i)
            {
                ReadOnlySpan<byte> span = buffers[i].BackingBytes;
                if (ReadVec4(span, T6CodeConstants.Cb0HdrControl0Offset) != expectedHdr0 ||
                    ReadVec4(span, T6CodeConstants.Cb0FogColorOffset) != fog.FogColor ||
                    ReadVec4(span, T6CodeConstants.Cb0FogConstsOffset) != fog.FogConsts ||
                    ReadVec4(span, T6CodeConstants.Cb0FogConsts2Offset) != fog.FogConsts2 ||
                    ReadVec4(span, T6CodeConstants.Cb0SunFogDirOffset) != fog.SunFogDirection ||
                    ReadVec4(span, T6CodeConstants.Cb0SunFogColorOffset) != fog.SunFogColor ||
                    ReadVec4(span, T6CodeConstants.Cb0SunFogOffset) != fog.SunFog)
                    return false;
            }
            return true;
        }

        programs.UpdateSceneConstants(fogA, exposureRemap: 0.5f);
        rig.Check(programs.SceneConstantUpdateCount == 1 &&
                  AllBuffersMatch(programs.DynamicSceneBuffers, fogA, 0.5f),
            "UpdateSceneConstants writes fog (cb0+416..511) and hdrControl0 (cb0+320..335) across all shared cb0 buffers");

        // Bit-identical call must skip redundant GPU updates.
        programs.UpdateSceneConstants(fogA, exposureRemap: 0.5f);
        rig.CheckEqual(programs.SceneConstantUpdateCount, 1,
            "UpdateSceneConstants skips redundant GPU update when fog and exposureRemap are bit-identical");

        // Updating fog without exposureRemap updates 416..511 and preserves prior hdrControl0 at 320..335.
        programs.UpdateSceneConstants(fogB);
        rig.Check(programs.SceneConstantUpdateCount == 2 &&
                  AllBuffersMatch(programs.DynamicSceneBuffers, fogB, 0.5f),
            "UpdateSceneConstants updates fog offsets 416..511 while preserving hdrControl0 when exposureRemap is null");

        // Updating exposureRemap alone triggers an update to 320..335.
        programs.UpdateSceneConstants(fogB, exposureRemap: 2.0f);
        rig.Check(programs.SceneConstantUpdateCount == 3 &&
                  AllBuffersMatch(programs.DynamicSceneBuffers, fogB, 2.0f),
            "UpdateSceneConstants updates hdrControl0 at cb0+320..335 when exposureRemap changes");
    }
}
