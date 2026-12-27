using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using T6.Content;

internal static partial class ProviderCommand
{
    static void DeferredMirrorShapeChecks(Report report, byte[] baseline)
    {
        var root = JsonNode.Parse(baseline)!.AsObject();
        root["version"] = 9;
        root["vertexColors"] = JsonNode.Parse("[[255,0,1,255],[1,2,3,4],[0,0,0,0]]");
        root["staticPlacementCatalog"] = JsonNode.Parse("""
            {"sourceGeneration":1,"placements":[{"sourceIndex":0,"model":"models/example",
            "origin":[1,2,3],"axis0":[-1,0,0],"axis1":[1,1,0],"axis2":[0,0,1],"scale":-2,
            "sourceDefault":true}],"surfaceIndices":[17],"cells":[{"cellIndex":8,
            "placementIndices":[0],"surfaceIndices":[17]}]}
            """);
        byte[] Bytes(JsonObject value) => JsonSerializer.SerializeToUtf8Bytes(value);
        report.Try(() => Neutral.World(Bytes(root)), "WJ9 mirror retains deferred defaults and raw unsupported transforms");
        void Reject(string label, Action<JsonObject> mutate)
        {
            var copy = root.DeepClone().AsObject(); mutate(copy);
            report.Throws<InvalidDataException>(() => Neutral.World(Bytes(copy)), "WJ mirror refuses " + label);
        }
        Reject("zero source generation", r => r["staticPlacementCatalog"]!["sourceGeneration"] = 0);
        Reject("placement index gaps", r => r["staticPlacementCatalog"]!["placements"]![0]!["sourceIndex"] = 1);
        Reject("noncanonical model text", r => r["staticPlacementCatalog"]!["placements"]![0]!["model"] = "Models/Example");
        Reject("nonboolean source default", r => r["staticPlacementCatalog"]!["placements"]![0]!["sourceDefault"] = 1);
        Reject("foreign surface membership", r => r["staticPlacementCatalog"]!["cells"]![0]!["surfaceIndices"]![0] = 18);
        Reject("duplicate membership", r => r["staticPlacementCatalog"]!["cells"]![0]!["placementIndices"]!.AsArray().Add(0));
        Reject("catalogue before version 9", r => r["version"] = 8);
        Reject("fractional source index", r => r["staticPlacementCatalog"]!["placements"]![0]!["sourceIndex"] = 0.5);
        Reject("infinite float conversion", r => r["staticPlacementCatalog"]!["placements"]![0]!["scale"] = 1e100);
        Reject("vertex color count mismatch", r => r["vertexColors"]!.AsArray().RemoveAt(0));
        Reject("vertex color channel overflow", r => r["vertexColors"]![0]![0] = 256);
        var v8 = root.DeepClone().AsObject(); v8.Remove("staticPlacementCatalog"); v8["version"] = 8;
        report.Try(() => Neutral.World(Bytes(v8)), "WJ8 mirror accepts vertex colors without requiring query data");
    }

    // G-B14e: the WJ01 v22 `directionalLight` the provider publishes for the retail sun (T6WorldSky.ReadSun /
    // InterpretSun, R_InterpretSunLightParseParamsIntoLights 008a8a20), against the converter mirror (G-E19 rules) and the
    // managed WorldImportDirectionalLight. The world's Sun is restored to null afterwards.
    static void DirectionalLightShapeChecks(Report report, T6World world)
    {
        // The retail formula: pitch 0 / yaw 0 is +X, dir.z = -sin p (a negative pitch is a sun above the horizon),
        // radiance = sunCd.rgb * sunCd.w (each lane one float product).
        var (flat, flatRadiance) = T6WorldSky.InterpretSun(new(0, 0, 0), new(0.5f, 0.25f, 1f, 2f));
        report.Expect(flat == System.Numerics.Vector3.UnitX && flatRadiance == new System.Numerics.Vector3(1f, 0.5f, 2f),
            "InterpretSun: angles (0, 0) is +X, radiance sunCd.rgb * sunCd.w");
        var (down, _) = T6WorldSky.InterpretSun(new(-90, 0, 0), new(1, 1, 1, 1));
        report.Expect(MathF.Abs(down.Z - 1f) < 1e-6f && MathF.Abs(down.X) < 1e-6f,
            "InterpretSun: pitch -90 points straight up (dir.z = -sin p: toward a sun overhead)");
        const float degrees = 0.01745329238474369f;
        float p = 37.5f * degrees, y = -112.25f * degrees;
        var (dir, _) = T6WorldSky.InterpretSun(new(37.5f, -112.25f, 0), new(1, 1, 1, 1));
        report.Expect(dir == new System.Numerics.Vector3((float)Math.Cos(p) * (float)Math.Cos(y), (float)Math.Cos(p) * (float)Math.Sin(y),
            -(float)Math.Sin(p)), "InterpretSun: float angle product, double cos/sin rounded to float, float products");

        var sunCd = new System.Numerics.Vector4(0.9f, 0.75f, 0.5f, 1.5f);
        var (direction, radiance) = T6WorldSky.InterpretSun(new(40, 135, 0), sunCd);
        world.Sun = new T6WorldSun(new(40, 135, 0), sunCd, 3f, direction, radiance, null);
        try
        {
            report.Expect(T6ContentPlugin.CarriesDirectionalLight(world), "a world with a taken sun carries version 22");
            byte[] document = T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, ulong.MaxValue, out _);
            var info = report.Try(() => Neutral.World(document), "WJ01 v22 directionalLight passes the converter mirror");
            report.Expect(info?.Version == 22, "the sun makes the document version 22");
            using (var parsed = JsonDocument.Parse(document))
            {
                var light = parsed.RootElement.GetProperty("directionalLight");
                static bool Same(JsonElement array, System.Numerics.Vector3 v) => array.GetArrayLength() == 3 &&
                    BitConverter.SingleToInt32Bits(array[0].GetSingle()) == BitConverter.SingleToInt32Bits(v.X) &&
                    BitConverter.SingleToInt32Bits(array[1].GetSingle()) == BitConverter.SingleToInt32Bits(v.Y) &&
                    BitConverter.SingleToInt32Bits(array[2].GetSingle()) == BitConverter.SingleToInt32Bits(v.Z);
                report.Expect(Same(light.GetProperty("direction"), direction) && Same(light.GetProperty("radiance"), radiance) &&
                    light.GetProperty("ambient").GetSingle() == 0f && light.GetProperty("castShadows").GetBoolean() &&
                    light.GetProperty("csm").GetBoolean(),
                    "directionalLight = { InterpretSun direction, sunCd.rgb * sunCd.w, ambient 0, castShadows, csm } bit exact");
            }
            var typed = JsonSerializer.Deserialize<Ferrite.WorldImportDocument>(document, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            report.Expect(typed.DirectionalLight is { } managed && managed.Direction.SequenceEqual([direction.X, direction.Y, direction.Z]) &&
                managed.Radiance.SequenceEqual([radiance.X, radiance.Y, radiance.Z]) && managed.Ambient == 0f &&
                managed.CastShadows == true && managed.Csm == true && typed.Version == 22,
                "the record reads back as WorldImportDocument.DirectionalLight (version 22)");

            var root = JsonNode.Parse(document)!.AsObject();
            byte[] Bytes(JsonObject value) => JsonSerializer.SerializeToUtf8Bytes(value);
            void Reject(string label, Action<JsonObject> mutate)
            {
                var copy = root.DeepClone().AsObject(); mutate(copy);
                report.Throws<InvalidDataException>(() => Neutral.World(Bytes(copy)), "WJ mirror refuses " + label);
            }
            Reject("directionalLight before version 22", r => r["version"] = 21);
            Reject("a zero sun direction", r => r["directionalLight"]!["direction"] = JsonNode.Parse("[0,0,0]"));
            Reject("a negative sun radiance", r => r["directionalLight"]!["radiance"]![1] = -1);
            Reject("a sun without radiance", r => r["directionalLight"]!.AsObject().Remove("radiance"));
            Reject("a negative sun ambient", r => r["directionalLight"]!["ambient"] = -0.5);
            Reject("a non-boolean csm", r => r["directionalLight"]!["csm"] = 1);

            // A sun retail would not take as authored (outside the dvar domains) publishes no record.
            world.Sun = world.Sun! with { Unsupported = "PORT-OMITTED world sun: test" };
            byte[] without = T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, ulong.MaxValue, out _);
            using (var parsed = JsonDocument.Parse(without))
                report.Expect(!parsed.RootElement.TryGetProperty("directionalLight", out _) &&
                    parsed.RootElement.GetProperty("version").GetInt32() == 4,
                    "an unsupported sun writes no directionalLight and keeps the lower version");
        }
        finally
        {
            world.Sun = null;
        }
    }

    // G-B14j: the WJ01 v13 `staticMeshInstances[].lighting` record the provider publishes for each instanced static-model
    // placement (T6InstanceLighting from T6LightGrid.SampleStaticModel, R_SetAllStaticModelLighting 008cd6c0), against the
    // converter mirror (the G-E8a rules of neutral_world_instance) and the managed WorldImportInstanceLighting. The world's
    // static meshes and instances are restored afterwards.
    static void InstanceLightingShapeChecks(Report report, T6World world)
    {
        var mesh = new T6StaticMesh { Name = "P6_Lit.Crate" };
        mesh.Vertices.Add(new(new System.Numerics.Vector3(0, 0, 0), System.Numerics.Vector3.UnitZ, new System.Numerics.Vector2(0, 0)));
        mesh.Vertices.Add(new(new System.Numerics.Vector3(8, 0, 0), System.Numerics.Vector3.UnitZ, new System.Numerics.Vector2(1, 0)));
        mesh.Vertices.Add(new(new System.Numerics.Vector3(0, 8, 0), System.Numerics.Vector3.UnitZ, new System.Numerics.Vector2(0, 1)));
        mesh.Indices.AddRange([0, 1, 2]);
        mesh.Sections.Add(new(0, 3, "mtl_lit_crate"));
        // The encoded block's shape: the eight interior texels 0, the rest alpha 0xff.
        uint[] texels = new uint[64];
        for (int k = 0, index = 0; k < 4; ++k) for (int j = 0; j < 4; ++j) for (int i = 0; i < 4; ++i, ++index)
            texels[index] = i is 1 or 2 && j is 1 or 2 && k is 1 or 2 ? 0u : 0xff000000u | (uint)(index * 0x030201);
        float quantizedZero = T6LightGrid.QuantizeLightingSH(0f);
        var harmonics = new System.Numerics.Vector4[]
        {
            new(quantizedZero), new(quantizedZero), new(quantizedZero, -0f, quantizedZero, quantizedZero),
            new(0.125f, -1.5f, 3.25f, 0.75f), new(-0f, 0.1f, 0.2f, 0.3f), new(1e-7f, -2f, 0f, 4f),
        };
        float visibility = 128 * BitConverter.UInt32BitsToSingle(0x3b808081u);
        var sunDirection = new System.Numerics.Vector3(-0.41145512f, -0.8075261f, 0.42261833f);
        var sunRadiance = new System.Numerics.Vector3(5.0899167f, 1.7234956f, 0.4200612f);
        var lighting = new T6InstanceLighting(texels, visibility, "reflection_probe3", harmonics, sunDirection, sunRadiance);
        world.StaticMeshes.Add(mesh.Name, mesh);
        int firstInstance = world.StaticMeshInstances.Count;
        world.StaticMeshInstances.Add(new(mesh.Name, new(1, 2, 3), System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY,
            System.Numerics.Vector3.UnitZ, 1f, SourceIndex: 0, PlacedStatic: true, Lighting: lighting));
        // An instance that is no static-model placement (the sky) carries no record.
        world.StaticMeshInstances.Add(new(mesh.Name, new(4, 5, 6), System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY,
            System.Numerics.Vector3.UnitZ, 1f));
        try
        {
            string cubeIdentity = T6ContentPlugin.TextureIdentity("reflection_probe3");
            string meshIdentity = T6ContentPlugin.StaticMeshIdentity(mesh.Name);
            report.Expect(T6ContentPlugin.CarriesInstanceLighting(world), "a world with a lit instance carries version 13 lighting");
            byte[] document = T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, ulong.MaxValue, out _);
            var info = report.Try(() => Neutral.World(document), "WJ01 v13 staticMeshInstances[].lighting passes the converter mirror");
            report.Expect(info is { Version: 13, Instances: 2, InstanceLighting: 1, LightingCubes: { } cubes } && cubes.SetEquals([cubeIdentity]),
                "the lit instance makes the document version 13 with one lighting record and its cube as a TextureCube dependency");
            using (var parsed = JsonDocument.Parse(document))
            {
                var instances = parsed.RootElement.GetProperty("staticMeshInstances");
                var record = instances[0].GetProperty("lighting");
                static bool Bits(JsonElement value, float expected) =>
                    BitConverter.SingleToInt32Bits(value.GetSingle()) == BitConverter.SingleToInt32Bits(expected);
                bool texelsSame = record.GetProperty("texels").EnumerateArray().Select(t => t.GetUInt32()).SequenceEqual(texels);
                var rows = record.GetProperty("sphericalHarmonics");
                bool harmonicsSame = rows.GetArrayLength() == 6;
                for (int row = 0; harmonicsSame && row < 6; ++row)
                    harmonicsSame = rows[row].GetArrayLength() == 4 && Bits(rows[row][0], harmonics[row].X) &&
                        Bits(rows[row][1], harmonics[row].Y) && Bits(rows[row][2], harmonics[row].Z) && Bits(rows[row][3], harmonics[row].W);
                var sun = record.GetProperty("sunDirection");
                var radiance = record.GetProperty("sunRadiance");
                report.Expect(texelsSame && harmonicsSame && Bits(record.GetProperty("primaryLightVisibility"), visibility) &&
                    record.GetProperty("reflectionCube").GetString() == cubeIdentity &&
                    Bits(sun[0], sunDirection.X) && Bits(sun[1], sunDirection.Y) && Bits(sun[2], sunDirection.Z) &&
                    Bits(radiance[0], sunRadiance.X) && Bits(radiance[1], sunRadiance.Y) && Bits(radiance[2], sunRadiance.Z),
                    "lighting = { texels, visibility, cube identity, six SH rows (negative zero kept), sun } bit exact");
                report.Expect(!instances[1].TryGetProperty("lighting", out _), "an instance without a record writes no lighting member");
            }
            var typed = JsonSerializer.Deserialize<Ferrite.WorldImportDocument>(document, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            report.Expect(typed.Version == 13 && typed.StaticMeshInstances is [{ Lighting: { } managed }, { Lighting: null }] &&
                managed.Texels.SequenceEqual(texels) && managed.PrimaryLightVisibility == visibility &&
                managed.ReflectionCube == cubeIdentity && managed.SphericalHarmonics is { Length: 6 } managedRows &&
                managedRows.Select((row, i) => row.SequenceEqual([harmonics[i].X, harmonics[i].Y, harmonics[i].Z, harmonics[i].W])).All(same => same) &&
                managed.SunDirection!.SequenceEqual([sunDirection.X, sunDirection.Y, sunDirection.Z]) &&
                managed.SunRadiance!.SequenceEqual([sunRadiance.X, sunRadiance.Y, sunRadiance.Z]),
                "the record reads back as WorldImportStaticMeshInstance.Lighting (WorldImportDocument version 13)");

            var root = JsonNode.Parse(document)!.AsObject();
            byte[] Bytes(JsonObject value) => JsonSerializer.SerializeToUtf8Bytes(value);
            void Reject(string label, Action<JsonObject> mutate)
            {
                var copy = root.DeepClone().AsObject(); mutate(copy);
                report.Throws<InvalidDataException>(() => Neutral.World(Bytes(copy)), "WJ mirror refuses " + label);
            }
            JsonObject Record(JsonObject r) => r["staticMeshInstances"]![0]!["lighting"]!.AsObject();
            Reject("instance lighting before version 13", r => r["version"] = 12);
            Reject("63 lighting texels", r => Record(r)["texels"]!.AsArray().RemoveAt(0));
            Reject("a texel above 32 bits", r => Record(r)["texels"]![0] = 4294967296UL);
            Reject("a negative texel", r => Record(r)["texels"]![0] = -1);
            Reject("a fractional texel", r => Record(r)["texels"]![0] = 0.5);
            Reject("lighting without texels", r => Record(r).Remove("texels"));
            Reject("a visibility above 1", r => Record(r)["primaryLightVisibility"] = 1.5);
            Reject("a negative visibility", r => Record(r)["primaryLightVisibility"] = -0.25);
            Reject("five SH rows", r => Record(r)["sphericalHarmonics"]!.AsArray().RemoveAt(5));
            Reject("an SH row of three values", r => Record(r)["sphericalHarmonics"]![0]!.AsArray().RemoveAt(3));
            Reject("an infinite SH value", r => Record(r)["sphericalHarmonics"]![3]![0] = 1e100);
            Reject("a two-component sun direction", r => Record(r)["sunDirection"]!.AsArray().RemoveAt(2));
            Reject("a cube that is also a mesh identity", r => Record(r)["reflectionCube"] = meshIdentity);
            Reject("a lighting member that is not an object", r => r["staticMeshInstances"]![0]!["lighting"] = 1);

            // The writer refuses a record the engine would reject.
            void Refuse(string label, T6InstanceLighting bad)
            {
                world.StaticMeshInstances[firstInstance] = world.StaticMeshInstances[firstInstance] with { Lighting = bad };
                report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteWorldDocument(world, "mp_shape", 1, 1, ulong.MaxValue, out _),
                    "the WJ01 writer refuses " + label);
            }
            Refuse("63 texels", lighting with { Texels = texels[1..] });
            Refuse("five SH rows", lighting with { SphericalHarmonics = harmonics[1..] });
            Refuse("a visibility above 1", lighting with { PrimaryLightVisibility = 1.0001f });
            Refuse("a NaN SH value", lighting with { SphericalHarmonics = [.. harmonics[..5], new(float.NaN)] });
            Refuse("an infinite sun", lighting with { SunRadiance = new(float.PositiveInfinity, 0, 0) });
        }
        finally
        {
            world.StaticMeshInstances.RemoveRange(firstInstance, world.StaticMeshInstances.Count - firstInstance);
            world.StaticMeshes.Remove(mesh.Name);
        }
    }

    static partial class Neutral
    {
        static ulong Unsigned(JsonElement value, string label, ulong maximum = ulong.MaxValue)
        {
            Require(value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out _), label + " must be an unsigned integer");
            ulong result = value.GetUInt64(); Require(result <= maximum, label + " exceeds range"); return result;
        }

        /// <summary>WJ01 version 11 <c>lights</c>, the rules of neutral_workspace_world.inc (S-02).</summary>
        internal static void ValidateLights(JsonElement root, uint version)
        {
            if (!root.TryGetProperty("lights", out var lights) || lights.ValueKind == JsonValueKind.Null) return;
            Require(version >= 11, "WJ01 lights requires document version 11");
            Require(lights.ValueKind == JsonValueKind.Array && lights.GetArrayLength() <= 65536, "WJ01 lights must be an array of at most 65536 lights");
            var ids = new HashSet<ulong>();
            float Number(JsonElement source, string key, float fallback, bool required)
            {
                Require(!required || source.TryGetProperty(key, out _), "WJ01 light is missing a required number");
                if (!source.TryGetProperty(key, out var value)) return fallback;
                float number = Float(value); Require(float.IsFinite(number), "WJ01 light number must be finite"); return number;
            }
            foreach (var light in lights.EnumerateArray())
            {
                Require(light.ValueKind == JsonValueKind.Object, "WJ01 light must be an object");
                string kind = light.GetProperty("kind").GetString()!;
                bool spot = kind is "spot" or "Spot";
                Require(spot || kind is "point" or "Point", "WJ01 light kind must be point or spot");
                Vector(light.GetProperty("position"));
                var color = light.TryGetProperty("color", out var c) ? Vector(c) : System.Numerics.Vector3.One;
                Require(color.X >= 0 && color.Y >= 0 && color.Z >= 0, "WJ01 light color must be nonnegative");
                Require(Number(light, "intensity", 1, false) >= 0 && Number(light, "attenuationRadius", 0, true) > 0,
                    "WJ01 light intensity must be nonnegative and attenuationRadius positive");
                string units = light.TryGetProperty("units", out var u) ? u.GetString()! : "unitless";
                Require(units is "unitless" or "Unitless" or "candelas" or "Candelas" or "lumens" or "Lumens", "WJ01 light units");
                string mobility = light.TryGetProperty("mobility", out var m) ? m.GetString()! : "stationary";
                Require(mobility is "static" or "Static" or "stationary" or "Stationary" or "movable" or "Movable", "WJ01 light mobility");
                if (light.TryGetProperty("castShadows", out var casts))
                    Require(casts.ValueKind is JsonValueKind.True or JsonValueKind.False, "WJ01 light castShadows must be boolean");
                ulong resolution = light.TryGetProperty("shadowResolution", out var r) ? Unsigned(r, "shadowResolution", uint.MaxValue) : 0;
                Require(resolution == 0 || (resolution >= 64 && resolution <= (spot ? 4096UL : 256UL) && (resolution & (resolution - 1)) == 0),
                    "WJ01 light shadowResolution must be 0 or a supported power of two");
                ulong id = light.TryGetProperty("stableId", out var s) ? Unsigned(s, "stableId") : 0;
                Require(id != 0, "WJ01 light stableId must be nonzero");
                Require(ids.Add(id), "WJ01 light stableId must be unique in the world");
                if (spot)
                {
                    var direction = Vector(light.GetProperty("direction"));
                    Require(direction.LengthSquared() > 1e-6f, "WJ01 spot light direction must be nonzero");
                    float inner = Number(light, "innerConeAngle", 0, false), outer = Number(light, "outerConeAngle", 0, true);
                    Require(inner >= 0 && outer > 0 && outer <= 89 && inner <= outer, "WJ01 spot light cone angles");
                }
            }
        }

        /// <summary>
        /// WJ01 version 22 <c>directionalLight</c>, the rules of neutral_workspace_world.inc (G-E19): an object with a
        /// nonzero finite <c>direction</c> (normalized by the converter) and a nonnegative finite <c>radiance</c>, an
        /// optional finite nonnegative <c>ambient</c> and optional boolean <c>castShadows</c> / <c>csm</c>; null is absent.
        /// </summary>
        internal static void ValidateDirectionalLight(JsonElement root, uint version)
        {
            if (!root.TryGetProperty("directionalLight", out var light) || light.ValueKind == JsonValueKind.Null) return;
            Require(version >= 22, "WJ01 directionalLight requires document version 22");
            Require(light.ValueKind == JsonValueKind.Object, "WJ01 directionalLight must be an object");
            bool hasDirection = light.TryGetProperty("direction", out var d);
            bool hasRadiance = light.TryGetProperty("radiance", out var r);
            Require(hasDirection && hasRadiance, "WJ01 directionalLight requires direction and radiance");
            var direction = Vector(d);
            var radiance = Vector(r);
            float length = direction.Length();
            Require(float.IsFinite(length) && length > 1e-6f, "WJ01 directionalLight direction must be nonzero");
            Require(radiance.X >= 0 && radiance.Y >= 0 && radiance.Z >= 0, "WJ01 directionalLight radiance must be nonnegative");
            if (light.TryGetProperty("ambient", out var ambient) && ambient.ValueKind != JsonValueKind.Null)
            {
                float value = Float(ambient);
                Require(float.IsFinite(value) && value >= 0, "WJ01 directionalLight ambient must be finite and nonnegative");
            }
            foreach (string flag in new[] { "castShadows", "csm" })
                if (light.TryGetProperty(flag, out var value) && value.ValueKind != JsonValueKind.Null)
                    Require(value.ValueKind is JsonValueKind.True or JsonValueKind.False, $"WJ01 directionalLight {flag} must be a boolean");
        }

        /// <summary>
        /// WJ01 version 13 <c>staticMeshInstances[].lighting</c>, the rules of neutral_workspace_world.inc
        /// neutral_world_instance (G-E8a): an object with exactly 64 unsigned 32-bit <c>texels</c>, an optional
        /// <c>primaryLightVisibility</c> in [0, 1], an optional <c>reflectionCube</c> asset identity, optional six
        /// four-float finite <c>sphericalHarmonics</c> rows and optional <c>sunDirection</c> / <c>sunRadiance</c>; null is
        /// absent. Returns the cube identity (a TextureCube dependency), or null.
        /// </summary>
        internal static string? InstanceLighting(JsonElement instance, uint version)
        {
            if (!instance.TryGetProperty("lighting", out var lighting) || lighting.ValueKind == JsonValueKind.Null) return null;
            Require(version >= 13, "WJ01 static mesh instance lighting requires document version 13");
            Require(lighting.ValueKind == JsonValueKind.Object, "static mesh instance lighting must be an object");
            Require(lighting.TryGetProperty("texels", out var texels) && texels.ValueKind == JsonValueKind.Array &&
                texels.GetArrayLength() == 64, "static mesh instance lighting texels must be an array of 64 RGBA8 values");
            foreach (var texel in texels.EnumerateArray())
                Unsigned(texel, "static mesh instance lighting texel", uint.MaxValue);
            if (lighting.TryGetProperty("primaryLightVisibility", out var visibility) && visibility.ValueKind != JsonValueKind.Null)
            {
                float value = Float(visibility);
                Require(float.IsFinite(value) && value >= 0f && value <= 1f,
                    "static mesh instance lighting primaryLightVisibility must be between 0 and 1");
            }
            string? cube = null;
            if (lighting.TryGetProperty("reflectionCube", out var cubeValue) && cubeValue.ValueKind != JsonValueKind.Null)
                cube = Identity(cubeValue);
            if (lighting.TryGetProperty("sphericalHarmonics", out var rows) && rows.ValueKind != JsonValueKind.Null)
            {
                Require(rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 6,
                    "static mesh instance lighting sphericalHarmonics must be six [x, y, z, w] rows");
                foreach (var row in rows.EnumerateArray())
                {
                    Require(row.ValueKind == JsonValueKind.Array && row.GetArrayLength() == 4,
                        "static mesh instance lighting sphericalHarmonics must be six [x, y, z, w] rows");
                    foreach (var value in row.EnumerateArray())
                        Require(float.IsFinite(Float(value)), "static mesh instance lighting values must be finite");
                }
            }
            foreach (string key in new[] { "sunDirection", "sunRadiance" })
                if (lighting.TryGetProperty(key, out var sun) && sun.ValueKind != JsonValueKind.Null)
                    Vector(sun);
            return cube;
        }

        static void ValidateExtendedWorld(JsonElement root, uint version)
        {
            ValidateDirectionalLight(root, version);
            if (root.TryGetProperty("providerQueryData", out var query))
            {
                Require(query.ValueKind == JsonValueKind.Array && query.GetArrayLength() <= 64, "invalid provider query array");
                Require(version >= 7 || query.GetArrayLength() == 0, "provider query data requires version 7");
                Require(version != 7 || query.GetArrayLength() != 0, "version 7 requires query data");
                var keys = new HashSet<string>(StringComparer.Ordinal); ulong total = 0;
                foreach (var entry in query.EnumerateArray())
                {
                    string key = entry.GetProperty("key").GetString()!;
                    Require(key.Length is >= 3 and <= 128 && key.Contains('.') && key[0] != '.' && key[^1] != '.' &&
                        !key.Contains("..") && key.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-') && keys.Add(key), "invalid or duplicate provider query key");
                    Unsigned(entry.GetProperty("formatVersion"), "query format version", uint.MaxValue);
                    total += (ulong)entry.GetProperty("data").GetBytesFromBase64().Length;
                    Require(total <= 256UL * 1024 * 1024, "provider query byte budget exceeded");
                }
            }
            else Require(version != 7, "version 7 requires query data");
            if (root.TryGetProperty("vertexColors", out var colors) && colors.ValueKind != JsonValueKind.Null)
            {
                Require(version >= 8 && colors.ValueKind == JsonValueKind.Array && colors.GetArrayLength() == root.GetProperty("vertices").GetArrayLength(), "invalid world vertex color array");
                foreach (var color in colors.EnumerateArray())
                {
                    Require(color.ValueKind == JsonValueKind.Array && color.GetArrayLength() == 4, "color requires four channels");
                    foreach (var channel in color.EnumerateArray()) Unsigned(channel, "color channel", 255);
                }
            }
            ValidateLights(root, version);
            if (!root.TryGetProperty("staticPlacementCatalog", out var catalog)) return;
            Require(version >= 9 && catalog.ValueKind == JsonValueKind.Object, "catalogue requires version 9 object");
            Require(Unsigned(catalog.GetProperty("sourceGeneration"), "source generation") != 0, "source generation must be nonzero");
            var placements = catalog.GetProperty("placements"); var surfaces = catalog.GetProperty("surfaceIndices"); var cells = catalog.GetProperty("cells");
            Require(placements.ValueKind == JsonValueKind.Array && placements.GetArrayLength() <= 1048576 &&
                surfaces.ValueKind == JsonValueKind.Array && surfaces.GetArrayLength() <= 4194304 &&
                cells.ValueKind == JsonValueKind.Array && cells.GetArrayLength() <= 65536, "catalogue count limits exceeded");
            ulong modelBytes = 0; uint index = 0;
            foreach (var row in placements.EnumerateArray())
            {
                Require(Unsigned(row.GetProperty("sourceIndex"), "source index", uint.MaxValue) == index++, "catalogue source indices must be contiguous");
                var modelValue = row.GetProperty("model"); Require(modelValue.ValueKind == JsonValueKind.String, "model must be a string");
                string model = modelValue.GetString()!; int bytes = Encoding.UTF8.GetByteCount(model); modelBytes += (ulong)bytes;
                Require(bytes is > 0 and <= 1048576 && !model.Contains('\0') && T6ContentPlugin.CanonicalIdentity(model) == model && modelBytes <= 64UL * 1024 * 1024, "invalid catalogue model identity or budget");
                Vector(row.GetProperty("origin")); Vector(row.GetProperty("axis0")); Vector(row.GetProperty("axis1")); Vector(row.GetProperty("axis2"));
                Require(float.IsFinite(Float(row.GetProperty("scale"))), "catalogue scale must be finite");
                Require(row.GetProperty("sourceDefault").ValueKind is JsonValueKind.True or JsonValueKind.False, "source default must be boolean");
            }
            var surfaceIds = new HashSet<ulong>();
            foreach (var id in surfaces.EnumerateArray()) Require(surfaceIds.Add(Unsigned(id, "surface index", uint.MaxValue)), "duplicate catalogue surface");
            var cellIds = new HashSet<ulong>(); ulong memberships = 0;
            foreach (var cell in cells.EnumerateArray())
            {
                Require(cellIds.Add(Unsigned(cell.GetProperty("cellIndex"), "cell index", uint.MaxValue)), "duplicate catalogue cell");
                var pi = cell.GetProperty("placementIndices"); var si = cell.GetProperty("surfaceIndices");
                Require(pi.ValueKind == JsonValueKind.Array && si.ValueKind == JsonValueKind.Array, "cell memberships must be arrays");
                memberships += (ulong)pi.GetArrayLength() + (ulong)si.GetArrayLength(); Require(memberships <= 16777216, "membership budget exceeded");
                var seen = new HashSet<ulong>();
                foreach (var id in pi.EnumerateArray()) { ulong value = Unsigned(id, "placement membership", uint.MaxValue); Require(value < (ulong)placements.GetArrayLength() && seen.Add(value), "invalid placement membership"); }
                seen.Clear();
                foreach (var id in si.EnumerateArray()) { ulong value = Unsigned(id, "surface membership", uint.MaxValue); Require(surfaceIds.Contains(value) && seen.Add(value), "invalid surface membership"); }
            }
        }
    }
}
