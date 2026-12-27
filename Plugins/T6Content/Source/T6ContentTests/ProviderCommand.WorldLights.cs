using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

// world-lights <install> [map ...]: the G-B6a round trip of GfxWorld primary lights into WJ01 version 11 `lights`.
// Default maps: mp_raid (MP gameplay extraction) and zm_transit (Zombies inspection, the composed-level path of Town).
// For each map:
//   * the ComPrimaryLight layout constants (Layout.g.cs) equal ghidra_types.h ComPrimaryLight (0xc4 bytes);
//   * the extracted world is written as the WJ01 binary container the provider publishes and read back through the
//     converter mirror (Neutral.World, incl. the S-02 `lights` rules);
//   * every published record equals the raw zone bytes of comWorld.primaryLights[stableId], read here with literal
//     ghidra offsets: kind from type, position = origin, direction = -dir, color = diffuseColor.rgb, radius, cones
//     = acos(cosHalfFov*) in degrees, castShadows = canUseShadowMap, shadowResolution = 512 << sm_spotQuality(0),
//     mobility; and the published set is exactly 1..primaryLightCount-1 minus sunPrimaryLightIndex minus the
//     PORT-OMITTED lights (each named on stderr by the extractor);
//   * the counts are logged (open decision 6: the keyed-light limit is 256; Forward+ admits 1024);
//   * the container's metadata fits kNeutralBinaryMaxMetadataBytes (G-B14l); --dump-container=<dir> writes <dir>/<map>.wj01
//     for the native converter (FerriteNeutralSkeletalConverterTests --world-document-capacity <dir>/<map>.wj01).
internal static partial class ProviderCommand
{
    public static int RunWorldLights(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests world-lights <install> [map ...]");
            return 2;
        }
        string install = Path.GetFullPath(args[0]);
        string? dump = args.FirstOrDefault(a => a.StartsWith("--dump-container=", StringComparison.Ordinal))?["--dump-container=".Length..];
        string[] named = args[1..].Where(a => !a.StartsWith("--dump-container=", StringComparison.Ordinal)).ToArray();
        string[] maps = named.Length > 0 ? named : ["mp_raid", "zm_transit"];
        int failures = 0;
        LayoutCheck(ref failures);
        foreach (string map in maps)
        {
            try { failures += RunWorldLightsMap(install, map.ToLowerInvariant(), dump); }
            catch (Exception error)
            {
                Console.WriteLine($"FAIL {map}: {error}");
                ++failures;
            }
        }
        Console.WriteLine(failures == 0 ? "world-lights checks passed" : $"world-lights: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    // ghidra_types.h ComPrimaryLight (E:/GitHub/BlackOps2/Engine/Include/ghidra_types.h:33414), packed.
    const int RawSize = 0xc4, RawType = 0, RawCanUseShadowMap = 1, RawExponent = 2, RawCullDist = 4, RawColor = 8,
        RawDir = 20, RawOrigin = 32, RawRadius = 44, RawCosOuter = 48, RawCosInner = 52, RawRotationLimit = 60,
        RawTranslationLimit = 64, RawDAttenuation = 72, RawDiffuseColor = 80, RawFalloff = 96;

    static void LayoutCheck(ref int failures)
    {
        bool ok = L.ComPrimaryLight.Size == RawSize && L.ComPrimaryLight.type == RawType &&
            L.ComPrimaryLight.canUseShadowMap == RawCanUseShadowMap && L.ComPrimaryLight.exponent == RawExponent &&
            L.ComPrimaryLight.cullDist == RawCullDist && L.ComPrimaryLight.color == RawColor &&
            L.ComPrimaryLight.dir == RawDir && L.ComPrimaryLight.origin == RawOrigin &&
            L.ComPrimaryLight.radius == RawRadius && L.ComPrimaryLight.cosHalfFovOuter == RawCosOuter &&
            L.ComPrimaryLight.cosHalfFovInner == RawCosInner && L.ComPrimaryLight.rotationLimit == RawRotationLimit &&
            L.ComPrimaryLight.translationLimit == RawTranslationLimit && L.ComPrimaryLight.diffuseColor == RawDiffuseColor;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} ComPrimaryLight layout equals ghidra_types.h (0xc4 bytes)");
        if (!ok) ++failures;
    }

    static int RunWorldLightsMap(string install, string map, string? dump = null)
    {
        bool zombies = map.StartsWith("zm_", StringComparison.Ordinal);
        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(install, profile, out _) ?? "english";
        using var images = zombies ? T6ImageSource.ForStaticInspection(install, language, profile) : new T6ImageSource(install, language, profile);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
        if (zombies) database.ConfigureClientSoundAssetRegistration(false);
        database.LoadMpResidentZones();
        var zone = zombies ? database.LoadZombiesInspectionLevel(map, "zsurvival") : database.LoadMpLevel(map);
        T6WorldStats stats;
        T6World world = zombies ? T6WorldExtractor.ExtractInspection(zone, map, images, out stats)
            : T6WorldExtractor.Extract(zone, map, images, out stats);

        int failures = 0;
        void Check(bool condition, string what)
        {
            if (condition) return;
            Console.WriteLine($"FAIL {map}: {what}");
            ++failures;
        }

        // Raw source: the live GfxWorld / ComWorld (the extractor's composed path takes the registry's winners).
        uint gfx = Live(zone, XAssetType.GfxWorld, zombies);
        uint com = Live(zone, XAssetType.ComWorld, zombies);
        uint count = zone.U32(gfx + L.GfxWorld.primaryLightCount), sun = zone.U32(gfx + L.GfxWorld.sunPrimaryLightIndex);
        uint array = zone.U32(com + 12); // ComWorld.primaryLights (ghidra: name, isInUse, primaryLightCount, primaryLights)
        Check(zone.U32(com + 8) == count, "ComWorld.primaryLightCount equals GfxWorld.primaryLightCount");
        Check(stats.PrimaryLightCount == count && stats.SunPrimaryLightIndex == sun, "stats carry the GfxWorld counts");

        // The provider's binary container, read back through the converter mirror.
        byte[] container = T6ContentPlugin.WriteWorldContainer(world, map, 0, 0, ulong.MaxValue, out _);
        {
            // G-B14l: the engine refuses a container whose metadata exceeds kNeutralBinaryMaxMetadataBytes before any
            // family rule runs (the mirror below enforces it too); log the budget so growth is visible before it breaks.
            ulong metadataBytes = BinaryPrimitives.ReadUInt64LittleEndian(container.AsSpan(40));
            Console.WriteLine($"{map}: WJ01 container {container.Length} bytes, metadata {metadataBytes} bytes " +
                $"({100.0 * metadataBytes / Neutral.MaxBinaryMetadataBytes:F1}% of the {Neutral.MaxBinaryMetadataBytes}-byte limit)");
            Check(metadataBytes <= Neutral.MaxBinaryMetadataBytes, "the WJ01 container metadata fits kNeutralBinaryMaxMetadataBytes");
            if (dump is not null)
            {
                Directory.CreateDirectory(dump);
                File.WriteAllBytes(Path.Combine(dump, map + ".wj01"), container);
            }
        }
        var info = Neutral.World(container);
        byte[] metadata = Neutral.ExpandWorldContainer(container);
        using var document = JsonDocument.Parse(metadata, new JsonDocumentOptions { MaxDepth = 64 });
        var root = document.RootElement;
        int version = root.GetProperty("version").GetInt32();
        var records = root.TryGetProperty("lights", out var lights) ? lights.EnumerateArray().ToArray() : [];
        Check(records.Length == world.Lights.Count && records.Length == stats.PrimaryLightsPublished,
            $"published records {records.Length} == extracted {world.Lights.Count}");
        // G8: a world whose surfaces / instances name a primary light is the version 21 document (explicit lights).
        bool assigned = T6ContentPlugin.CarriesPrimaryLight(world);
        // G-B14e: a world whose retail sun is taken as authored carries the version 22 directionalLight.
        bool sunRecord = T6ContentPlugin.CarriesDirectionalLight(world);
        // G-B14j: instance lighting records (version 13) rank between the lights (11) and the explicit assignment (21).
        bool instanceLighting = T6ContentPlugin.CarriesInstanceLighting(world);
        Check(sunRecord ? version == 22 && info.Version == 22 :
            records.Length == 0 ? version != 11 : version == (assigned ? 21 : instanceLighting ? 13 : 11) && info.Version == version,
            $"WJ01 version {version} for {records.Length} lights ({(assigned ? "explicit light assignment" : "no named light")}, " +
            $"{(sunRecord ? "sun record" : "no sun record")})");
        {
            // The sun record against the raw GfxWorld.sunParse.initWorldSun bytes (GfxWorldSun: angles @4, sunCd @32,
            // exposure @80; ghidra_types.h) through R_InterpretSunLightParseParamsIntoLights (008a8a20).
            uint initial = gfx + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun;
            ReadOnlySpan<byte> rawSun = zone.Bytes(initial, 84);
            Vector3 angles = new(F(rawSun, 4), F(rawSun, 8), F(rawSun, 12));
            Vector4 sunCd = new(F(rawSun, 32), F(rawSun, 36), F(rawSun, 40), F(rawSun, 44));
            var (direction, radiance) = T6WorldSky.InterpretSun(angles, sunCd);
            Console.WriteLine($"{map}: world sun angles ({angles.X:R}, {angles.Y:R}, {angles.Z:R}) sunCd ({sunCd.X:R}, {sunCd.Y:R}, " +
                $"{sunCd.Z:R}, {sunCd.W:R}) exposure {F(rawSun, 80):R} -> direction ({direction.X:R}, {direction.Y:R}, {direction.Z:R}) " +
                $"radiance ({radiance.X:R}, {radiance.Y:R}, {radiance.Z:R}){(world.Sun?.Unsupported is { } why ? "; " + why : "")}");
            Check(world.Sun is { } extracted && Same(extracted.Direction, direction) && Same(extracted.Radiance, radiance) &&
                extracted.Exposure == F(rawSun, 80), "the extracted sun equals InterpretSun of the raw initWorldSun");
            if (sunRecord)
            {
                var sunJson = root.GetProperty("directionalLight");
                Check(Same(J(sunJson.GetProperty("direction")), direction) && Same(J(sunJson.GetProperty("radiance")), radiance) &&
                    sunJson.GetProperty("ambient").GetSingle() == 0f && sunJson.GetProperty("castShadows").GetBoolean() &&
                    sunJson.GetProperty("csm").GetBoolean(),
                    "directionalLight = { dir, sunCd.rgb * sunCd.w, ambient 0, castShadows, csm } bit exact");
            }
            else
                Check(!root.TryGetProperty("directionalLight", out _), "no directionalLight without a taken sun");
        }
        Check(records.All(r => assigned ? r.TryGetProperty("assignment", out var a) && a.GetString() == "explicit" : !r.TryGetProperty("assignment", out _)),
            "lights are explicit exactly when the document is version 21");
        {
            // Each emitted WJ01 surface / instance names the light its extracted record names; every name is a published light.
            var published = records.Select(r => r.GetProperty("stableId").GetUInt32()).ToHashSet();
            var emitted = world.Surfaces.Where(s => s.IndexCount != 0).ToArray();
            var jsonSurfaces = root.GetProperty("surfaces");
            bool surfacesMatch = jsonSurfaces.GetArrayLength() == emitted.Length;
            for (int s = 0; surfacesMatch && s < emitted.Length; ++s)
            {
                uint named = jsonSurfaces[s].TryGetProperty("primaryLight", out var p) ? p.GetUInt32() : 0u;
                surfacesMatch = named == emitted[s].PrimaryLight && (named == 0 || published.Contains(named));
            }
            Check(surfacesMatch, "surfaces[].primaryLight == the extracted GfxSurface.primaryLightIndex mapping");
            bool instancesMatch = true;
            if (root.TryGetProperty("staticMeshInstances", out var jsonInstances))
            {
                instancesMatch = jsonInstances.GetArrayLength() == world.StaticMeshInstances.Count;
                for (int i = 0; instancesMatch && i < world.StaticMeshInstances.Count; ++i)
                {
                    uint named = jsonInstances[i].TryGetProperty("primaryLight", out var p) ? p.GetUInt32() : 0u;
                    instancesMatch = named == world.StaticMeshInstances[i].PrimaryLight && (named == 0 || published.Contains(named));
                }
            }
            Check(instancesMatch, "staticMeshInstances[].primaryLight == the extracted GfxStaticModelDrawInst.primaryLightIndex mapping");
            Console.WriteLine($"{map}: primary light classes: world surfaces [{stats.WorldSurfacePrimaryLights}], " +
                $"instances [{stats.StaticInstancePrimaryLights}], baked placements [{stats.StaticBakedPrimaryLights}]");
            foreach (string line in stats.PrimaryLightAssignmentOmitted)
                Console.WriteLine($"{map}: {line}");
        }
        {
            // G-B14j: every instanced static-model placement carries its retail model lighting (WJ01 v13 `lighting`,
            // R_SetAllStaticModelLighting 008cd6c0), checked against the raw zone bytes with literal ghidra offsets:
            // GfxStaticModelDrawInst (0x98 bytes) colorsIndex +0x46, visibility +0x61, reflectionProbeIndex +0x62;
            // GfxReflectionProbe (0x4c bytes) lightingSH +0xc, reflectionImage +0x3c; GfxImage name +0x48, mapType +4.
            // Texels and the quantized model SH rows equal a fresh T6LightGrid.SampleStaticModel of the same placement
            // (the publication path); visibility, cube and probe SH rows are checked from the raw bytes alone.
            const int RawDrawInstSize = 0x98, RawColorsIndex = 0x46, RawVisibility = 0x61, RawProbeIndex = 0x62;
            const int RawProbeSize = 0x4c, RawProbeSH = 0xc, RawProbeImage = 0x3c, RawImageName = 0x48, RawImageMapType = 4;
            Check(L.GfxStaticModelDrawInst.Size == RawDrawInstSize && L.GfxStaticModelDrawInst.colorsIndex == RawColorsIndex &&
                L.GfxStaticModelDrawInst.visibility == RawVisibility && L.GfxStaticModelDrawInst.reflectionProbeIndex == RawProbeIndex &&
                L.GfxReflectionProbe.Size == RawProbeSize && L.GfxReflectionProbe.lightingSH == RawProbeSH &&
                L.GfxReflectionProbe.reflectionImage == RawProbeImage && L.GfxImage.name == RawImageName,
                "GfxStaticModelDrawInst / GfxReflectionProbe / GfxImage layout constants equal ghidra_types.h");
            uint drawInsts = zone.U32(gfx + L.GfxWorld.dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
            uint probeCount = zone.U32(gfx + L.GfxWorld.draw + L.GfxWorldDraw.reflectionProbeCount);
            uint probes = zone.U32(gfx + L.GfxWorld.draw + L.GfxWorldDraw.field1_0x4);
            var sampler = new T6LightGrid(zone.Database.Memory, gfx);
            var jsonInstances = root.TryGetProperty("staticMeshInstances", out var placedJson) ? placedJson.EnumerateArray().ToArray() : [];
            int placements = 0, lit = 0, mismatched = 0, unexpected = 0, visibilityOne = 0, visibilityZero = 0;
            var cubes = new SortedSet<string>(StringComparer.Ordinal);
            static bool Bits(JsonElement value, float want) =>
                BitConverter.SingleToInt32Bits(value.GetSingle()) == BitConverter.SingleToInt32Bits(want);
            for (int i = 0; i < world.StaticMeshInstances.Count && i < jsonInstances.Length; ++i)
            {
                var instance = world.StaticMeshInstances[i];
                bool hasRecord = jsonInstances[i].TryGetProperty("lighting", out var record);
                if (instance.SourceIndex < 0)
                {
                    if (hasRecord) ++unexpected; // the sky is no static-model placement
                    continue;
                }
                ++placements;
                if (!hasRecord) { ++mismatched; continue; }
                ++lit;
                uint drawInst = drawInsts + (uint)instance.SourceIndex * RawDrawInstSize;
                ReadOnlySpan<byte> raw = zone.Bytes(drawInst, RawDrawInstSize);
                float visibility = raw[RawVisibility] * BitConverter.UInt32BitsToSingle(0x3b808081u);
                bool ok = Bits(record.GetProperty("primaryLightVisibility"), visibility) && raw[RawProbeIndex] < probeCount;
                if (visibility == 1f) ++visibilityOne;
                else if (visibility == 0f) ++visibilityZero;
                var rows = record.GetProperty("sphericalHarmonics");
                if (ok)
                {
                    ReadOnlySpan<byte> probe = zone.Bytes(probes + raw[RawProbeIndex] * (uint)RawProbeSize, RawProbeSize);
                    uint image = BinaryPrimitives.ReadUInt32LittleEndian(probe[RawProbeImage..]);
                    string? imageName = image == 0 ? null : zone.String(zone.U32(image + RawImageName));
                    string? cube = imageName is null ? null : T6ContentPlugin.TextureIdentity(imageName);
                    ok &= record.TryGetProperty("reflectionCube", out var cubeJson) ? cubeJson.GetString() == cube : cube is null;
                    // The published identity must be served as a TextureCube: a mapType 5 (cube) image of the loaded level.
                    ok &= imageName is null || zone.Database.Find(XAssetType.Image, imageName) is { } entry &&
                        zone.U8(entry.Header + RawImageMapType) == 5;
                    if (cube is not null) cubes.Add(cube);
                    for (int row = 0; ok && row < 3; ++row)
                        for (int lane = 0; lane < 4; ++lane)
                            ok &= Bits(rows[row + 3][lane], F(probe, RawProbeSH + row * 16 + lane * 4));
                }
                var sampled = sampler.StaticModelLighting(drawInst);
                ok &= sampled.Texels.Length == 64 && record.GetProperty("texels").EnumerateArray().Select(t => t.GetUInt32()).SequenceEqual(sampled.Texels);
                for (int row = 0; ok && row < 3; ++row)
                    ok &= Bits(rows[row][0], sampled.SphericalHarmonics[row].X) && Bits(rows[row][1], sampled.SphericalHarmonics[row].Y) &&
                        Bits(rows[row][2], sampled.SphericalHarmonics[row].Z) && Bits(rows[row][3], sampled.SphericalHarmonics[row].W);
                ok &= BinaryPrimitives.ReadUInt16LittleEndian(raw[RawColorsIndex..]) == zone.U16(drawInst + L.GfxStaticModelDrawInst.colorsIndex);
                ok &= world.Sun is { } worldSun && Same(J(record.GetProperty("sunDirection")), worldSun.Direction) &&
                    Same(J(record.GetProperty("sunRadiance")), worldSun.Radiance);
                if (!ok) ++mismatched;
            }
            Check(jsonInstances.Length == world.StaticMeshInstances.Count, "one WJ01 instance per extracted instance");
            Check(mismatched == 0 && unexpected == 0 && lit == placements && lit == stats.StaticModelsLit,
                $"instance lighting: {lit} of {placements} placements carry a record equal to the raw draw inst / probe bytes " +
                $"({mismatched} mismatched, {unexpected} on non-placements, stats {stats.StaticModelsLit})");
            Check(lit == 0 || version >= 13, "a lit world document is at least version 13");
            Console.WriteLine($"{map}: instance lighting: {lit} of {placements} instanced placements carry a WJ01 v13 lighting record " +
                $"({stats.StaticModelLightingGrid} light grid; colorsIndex weight 1, visibility 1 on {visibilityOne} / 0 on {visibilityZero}); " +
                $"{cubes.Count} distinct reflection probe cubes of {probeCount} probes; {stats.StaticModelsBaked} baked placements carry none " +
                $"(PORT-OMITTED: WJ01 surfaces have no lighting member)");
        }

        static float F(ReadOnlySpan<byte> raw, int offset) => BinaryPrimitives.ReadSingleLittleEndian(raw[offset..]);
        static Vector3 V(ReadOnlySpan<byte> raw, int offset) => new(F(raw, offset), F(raw, offset + 4), F(raw, offset + 8));
        static Vector3 J(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
        static bool Same(Vector3 a, Vector3 b) =>
            BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X) &&
            BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y) &&
            BitConverter.SingleToInt32Bits(a.Z) == BitConverter.SingleToInt32Bits(b.Z);
        static float Cone(float cosine) => (float)(Math.Acos(Math.Clamp((double)cosine, -1.0, 1.0)) * (180.0 / Math.PI));

        var expected = new SortedSet<int>();
        int spots = 0, omnis = 0, shadowed = 0, movable = 0, colorDiffers = 0, omittedSlots = 0;
        var types = new SortedDictionary<int, int>();
        var exponents = new SortedDictionary<int, int>();
        var cullDists = new SortedDictionary<int, int>();
        float maxChannel = 0f, maxRadius = 0f;
        for (uint i = 0; i < count; ++i)
        {
            ReadOnlySpan<byte> raw = zone.Bytes(array + i * RawSize, RawSize);
            types[raw[RawType]] = types.GetValueOrDefault(raw[RawType]) + 1;
            if (i == 0 || i == sun) continue;
            if (stats.PrimaryLightsOmitted.Any(line => line.StartsWith($"PORT-OMITTED primary light {i}:", StringComparison.Ordinal)))
            {
                ++omittedSlots;
                continue;
            }
            expected.Add((int)i);
        }
        Check(expected.SetEquals(records.Select(r => r.GetProperty("stableId").GetInt32())),
            "published stable ids == 1..count-1 minus the sun minus PORT-OMITTED");
        foreach (var record in records)
        {
            int id = record.GetProperty("stableId").GetInt32();
            if (id <= 0 || (uint)id >= count) { Check(false, $"stable id {id} outside 1..{count - 1}"); continue; }
            ReadOnlySpan<byte> raw = zone.Bytes(array + (uint)id * RawSize, RawSize);
            byte type = raw[RawType];
            bool spot = type is 2 or 3 or 4;
            string kind = record.GetProperty("kind").GetString()!;
            Check(kind == (spot ? "spot" : type == 5 ? "point" : "?"), $"light {id}: kind {kind} for type {type}");
            Check(Same(J(record.GetProperty("position")), V(raw, RawOrigin)), $"light {id}: position == origin");
            Vector3 diffuse = V(raw, RawDiffuseColor);
            Check(Same(J(record.GetProperty("color")), diffuse), $"light {id}: color == diffuseColor.rgb");
            Check(record.GetProperty("intensity").GetSingle() == 1f && record.GetProperty("units").GetString() == "unitless",
                $"light {id}: intensity 1 unitless");
            Check(record.GetProperty("attenuationRadius").GetSingle() == F(raw, RawRadius), $"light {id}: attenuationRadius == radius");
            if (spot)
            {
                Check(Same(J(record.GetProperty("direction")), -V(raw, RawDir)), $"light {id}: direction == -dir");
                Check(record.GetProperty("outerConeAngle").GetSingle() == Cone(F(raw, RawCosOuter)) &&
                    record.GetProperty("innerConeAngle").GetSingle() == Cone(F(raw, RawCosInner)),
                    $"light {id}: cones == acos(cosHalfFovOuter / Inner)");
                ++spots;
            }
            else
            {
                Check(!record.TryGetProperty("direction", out _), $"light {id}: a point light has no direction");
                ++omnis;
            }
            bool shadow = raw[RawCanUseShadowMap] != 0 && spot;
            Check(record.GetProperty("castShadows").GetBoolean() == shadow, $"light {id}: castShadows == canUseShadowMap");
            Check(shadow ? record.GetProperty("shadowResolution").GetInt32() == 512 : !record.TryGetProperty("shadowResolution", out _),
                $"light {id}: shadowResolution 512 << sm_spotQuality 0");
            bool moves = F(raw, RawTranslationLimit) > 0f || F(raw, RawRotationLimit) < 1f;
            Check(record.GetProperty("mobility").GetString() == (moves ? "movable" : "stationary"), $"light {id}: mobility");
            if (shadow) ++shadowed;
            if (moves) ++movable;
            if (!Same(V(raw, RawColor), diffuse)) ++colorDiffers;
            exponents[raw[RawExponent]] = exponents.GetValueOrDefault(raw[RawExponent]) + 1;
            short cull = BinaryPrimitives.ReadInt16LittleEndian(raw[RawCullDist..]);
            cullDists[cull] = cullDists.GetValueOrDefault(cull) + 1;
            maxChannel = MathF.Max(maxChannel, MathF.Max(diffuse.X, MathF.Max(diffuse.Y, diffuse.Z)));
            maxRadius = MathF.Max(maxRadius, F(raw, RawRadius));
            // Evidence for the engine request (no check): the retail distance attenuation the spot (technique 7) and
            // omni (13) pixel programs apply to diffuseColor, against the engine's (1 - d/r)^2, at d = r/4, r/2.
            float radius = F(raw, RawRadius), dAtt = F(raw, RawDAttenuation);
            Vector4 falloff = new(F(raw, RawFalloff), F(raw, RawFalloff + 4), F(raw, RawFalloff + 8), F(raw, RawFalloff + 12));
            string At(float d) => $"{RetailAttenuation(falloff, dAtt, d):0.####}/{MathF.Pow(1f - d / radius, 2f):0.####}";
            Console.WriteLine($"{map}: light {id} {kind} diffuse ({diffuse.X:0.###}, {diffuse.Y:0.###}, {diffuse.Z:0.###}) " +
                $"radius {radius} dAttenuation {dAtt} falloff ({falloff.X}, {falloff.Y}, {falloff.Z}, {falloff.W}) " +
                $"shadow {shadow} retail/engine attenuation at r/4 {At(radius / 4f)} at r/2 {At(radius / 2f)}");
        }
        static string Histogram(SortedDictionary<int, int> h) => string.Join(" ", h.Select(p => $"{p.Key}:{p.Value}"));
        Console.WriteLine($"{map}: primaryLightCount {count} (slot 0 + sun index {sun} + {count - (sun != 0 ? 2u : 1u)} others), " +
            $"published {records.Length} ({spots} spot, {omnis} omni, {shadowed} shadowed, {movable} movable), " +
            $"PORT-OMITTED {omittedSlots}; WJ01 v{version}");
        Console.WriteLine($"{map}: types {Histogram(types)}; exponent {Histogram(exponents)}; cullDist {Histogram(cullDists)}; " +
            $"color != diffuseColor on {colorDiffers}; max diffuse channel {maxChannel}; max radius {maxRadius}");
        Console.WriteLine($"{map}: keyed-light limit 256 (open decision 6): {(records.Length <= 256 ? "within" : "EXCEEDED")}; " +
            $"world-record lights do not use keyed slots (G-B6b overrides by stable id do)");
        foreach (string line in stats.PrimaryLightsOmitted)
            Console.WriteLine($"{map}: {line}");
        if (failures == 0)
            Console.WriteLine($"PASS {map}: {records.Length} lights round-trip against comWorld.primaryLights");
        return failures;
    }

    /// <summary>
    /// The retail distance attenuation of a primary light at distance (spot: projected depth) <paramref name="d"/>:
    /// R_SetLightProperties (t6zm 008f28a0) code constants 5.zw / 6.zw (a fade-in window falloff.x .. max(falloff.z,
    /// falloff.x) and a fade-out window falloff.y .. min(falloff.w, falloff.y), each widened by 2^-12 when narrower),
    /// read by the technique 7 / 13 pixel programs as smoothstep(saturate(a) * saturate(b)) * saturate(dAttenuation /
    /// d^2) (code constant 2.w). The cone window, cookie and baked visibility are not included.
    /// </summary>
    static float RetailAttenuation(Vector4 falloff, float dAttenuation, float d)
    {
        const float Epsilon = 2.44140625e-4f; // __real_39800000
        float near = falloff.Z <= falloff.X ? falloff.X : falloff.Z;
        if (MathF.Abs(near - falloff.X) <= Epsilon) near = falloff.X + Epsilon;
        float far = falloff.Y <= falloff.W ? falloff.Y : falloff.W;
        if (MathF.Abs(falloff.Y - far) <= Epsilon) far = falloff.Y - Epsilon;
        float scaleA = 1f / (near - falloff.X), scaleB = 1f / (far - falloff.Y);
        float a = Math.Clamp(d * scaleA - scaleA * falloff.X, 0f, 1f);
        float b = Math.Clamp(d * scaleB - scaleB * falloff.Y, 0f, 1f);
        float window = a * b;
        window = window * window * (3f - 2f * window);
        return window * Math.Clamp(1f / (d * d) * dAttenuation, 0f, 1f);
    }

    static uint Live(LoadedZone zone, XAssetType type, bool live)
    {
        var headers = zone.OfType(type).ToArray();
        if (headers.Length != 1) throw new InvalidDataException($"zone {zone.Name} has {headers.Length} {type} assets");
        if (!live) return headers[0].Header;
        string name = zone.String(zone.U32(headers[0].Header));
        return zone.Database.Find(type, name)?.Header ?? throw new InvalidDataException($"no live {type} '{name}'");
    }
}
