using System.Numerics;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Every XModel of a level that has a PhysPreset against what the engine's rigid-body create accepts for a dynamic debris
    // body (valid_policy: mass in kPhysicsMinBodyMass 0.1 .. 50000 kg after PresetMassToKilograms, finite positive inertia). The level is the rig's map, or
    // T6_DEBRIS_CENSUS_MAP (a Zombies level, read with group T6_DEBRIS_CENSUS_GROUP, default zclassic).
    [HudSuite("debris-preset-census")]
    static void DebrisPresetCensus(T6HudRig rig)
    {
        var database = rig.Game.Database;
        XAssetDatabase? own = null;
        string? map = Environment.GetEnvironmentVariable("T6_DEBRIS_CENSUS_MAP");
        try
        {
            if (map is { Length: > 0 })
            {
                own = new XAssetDatabase(database.InstallRoot, database.Language, map.StartsWith("zm_", StringComparison.Ordinal)
                    ? T6.Content.T6ModeProfile.Zombies : T6.Content.T6ModeProfile.Multiplayer);
                own.ConfigureClientSoundAssetRegistration(false);
                own.LoadMpResidentZones();
                if (own.ModeProfile.IsZombies)
                    own.LoadZombiesLevelFastFiles(map, Environment.GetEnvironmentVariable("T6_DEBRIS_CENSUS_GROUP") is { Length: > 0 } g ? g : "zclassic");
                else own.LoadMpLevel(map);
                database = own;
            }
            var memory = database.Memory;
            int models = 0, light = 0, invalid = 0;
            float lightest = float.PositiveInfinity, heaviest = 0;
            foreach (var asset in database.AssetsOfType(XAssetType.XModel).OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                if (database.IsDefault(XAssetType.XModel, asset.Name) || memory.U32(asset.Header + L.XModel.physPreset) == 0) continue;
                ++models;
                try
                {
                    var captured = T6DestructiblePhysicsCapture.CaptureModel(memory, asset.Header);
                    lightest = MathF.Min(lightest, captured.Physics.Mass); heaviest = MathF.Max(heaviest, captured.Physics.Mass);
                    // The debris body's mass in kilograms (T6ClientDebrisBodies.PresetMassToKilograms) must be one the engine creates.
                    float kilograms = captured.Physics.Mass * T6ClientDebrisBodies.PresetMassToKilograms;
                    if (!(kilograms >= 0.1f && kilograms <= 50000f))
                    {
                        ++light;
                        Console.WriteLine($"  out of engine bounds: {asset.Name} preset '{captured.Physics.Name}' mass {captured.Physics.Mass:R} ({kilograms:R} kg)");
                    }
                    if (captured.Geometry.Count != 0) T6DestructiblePhysicsCapture.Properties(captured);
                }
                catch (InvalidDataException error)
                {
                    ++invalid;
                    Console.WriteLine($"  not a debris body: {asset.Name}: {error.Message}");
                }
            }
            Console.WriteLine($"debris preset census ({map ?? "rig map"}): {models} models with a PhysPreset, {light} outside the engine's body mass bounds, {invalid} not capturable; preset masses {lightest:R} .. {heaviest:R}");
            rig.Check(models > 0, "the level has models with physics presets");
            rig.Check(light == 0, "every PhysPreset converts to a debris body mass the engine accepts (0.1 .. 50000 kg)");
        }
        finally { own?.Dispose(); }
    }

    [HudSuite("destructible-physics-capture")]
    static void DestructiblePhysicsCapture(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var memory = database.Memory;
        var models = new HashSet<uint>();
        var entries = new List<object>();
        int cylinders = 0, convex = 0, fallback = 0, failed = 0;
        foreach (var definition in database.AssetsOfType(XAssetType.DestructibleDef).Where(asset => !database.IsDefault(XAssetType.DestructibleDef, asset.Name)))
        {
            uint pieces = memory.U32(definition.Header + L.DestructibleDef.pieces);
            int count = memory.I32(definition.Header + L.DestructibleDef.numPieces);
            if (count is < 0 or > 32) throw new InvalidDataException("Mounted destructible piece count is invalid.");
            for (int piece = 0; piece < count; ++piece)
                for (int stage = 0; stage < 5; ++stage)
                    for (int spawn = 0; spawn < 3; ++spawn)
                    {
                        uint at = pieces + (uint)(piece * L.DestructiblePiece.Size + stage * L.DestructibleStage.Size + L.DestructibleStage.spawnModel + spawn * 4);
                        uint model = memory.U32(at);
                        if (model != 0) models.Add(model);
                    }
        }
        foreach (uint model in models)
        {
            string name = memory.CString(memory.U32(model + L.XModel.name));
            try
            {
                var captured = T6DestructiblePhysicsCapture.CaptureModel(memory, model);
                cylinders += captured.Geometry.Count(geometry => geometry.Type == T6DestructiblePhysicsCapture.Kind.Cylinder);
                convex += captured.Geometry.Count(geometry => geometry.Type == T6DestructiblePhysicsCapture.Kind.Convex);
                fallback += captured.UsedAuthoredBoundsFallback ? 1 : 0;
                entries.Add(new { Name = name, Capture = captured, Body = T6DestructiblePhysicsCapture.Properties(captured), Error = (string?)null });
                if (captured.Geometry.All(geometry => geometry.Type == T6DestructiblePhysicsCapture.Kind.Convex) && captured.Geometry.Count > 0)
                    rig.Check(T6DestructiblePhysicsCapture.ConvexHulls(captured).Count == captured.Geometry.Count, $"{name}: immutable SDK hull capture preserves compound geometry");
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
            {
                ++failed;
                entries.Add(new { Name = name, Capture = (object?)null, Error = error.Message });
                Console.WriteLine($"DESTRUCTIBLE_PHYSICS_CAPTURE_UNAVAILABLE model={name} error={error.Message}");
            }
        }
        Console.WriteLine($"DESTRUCTIBLE_PHYSICS_CENSUS models={models.Count} convex={convex} cylinders={cylinders} fallback={fallback} rejected={failed}");
        // The census is map data, not a property of the port: mp_raid's zones author no destructible stage spawn model at all,
        // mp_nuketown_2020's author 18 (both counted from the retail fast files). The count is pinned for the maps it was read
        // from; another map only reports its census line above.
        string? level = database.LevelZone?.Name;
        int? authored_models = level switch { "mp_raid" => 0, "mp_nuketown_2020" => 18, _ => null };
        if (authored_models is { } expected_models)
            rig.CheckEqual(models.Count, expected_models, $"{level}: the authored destructible spawn model census");
        if (Environment.GetEnvironmentVariable("T6_DESTRUCTIBLE_PHYSICS_CAPTURE") is { Length: > 0 } path)
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, JsonSerializer.Serialize(new { Models = models.Count, Convex = convex, Cylinders = cylinders, Fallback = fallback, Rejected = failed, Entries = entries }, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
        }

        // Source-level transition fixture: skipped stages each break once; final
        // fully destroyed transition is sent only to the last authored show bone.
        var authored = new XMemory();
        const uint pieceAddress = 0x1000;
        authored.Map(pieceAddress, L.DestructiblePiece.Size, "destructible stage transition fixture");
        for (int stage = 0; stage < 3; ++stage)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(authored.Span(pieceAddress + (uint)(stage * L.DestructibleStage.Size), 2), (ushort)(stage + 1));
        var plan = T6DestructiblePhysicsCapture.Transitions(authored, pieceAddress, 0, 5);
        rig.Check(plan.SequenceEqual(new[] { new T6DestructiblePhysicsCapture.Break(0, 1), new T6DestructiblePhysicsCapture.Break(1, 2), new T6DestructiblePhysicsCapture.Break(2, 5) }), "destroyed piece breaks each authored stage and marks only final break complete");
        rig.Check(T6DestructiblePhysicsCapture.Transitions(authored, pieceAddress, 5, 5).Count == 0, "already destroyed piece cannot emit duplicate debris");
        rig.Check(T6DestructiblePhysicsCapture.Transitions(authored, pieceAddress, 1, 3).SequenceEqual(new[] { new T6DestructiblePhysicsCapture.Break(1, 2), new T6DestructiblePhysicsCapture.Break(2, 3) }), "ordinary skipped stages preserve source break order");

        string? oracle = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string candidate = Path.Combine(directory, "Tests", "ViewOracle", "Data", "destructible_inertia.json");
            if (File.Exists(candidate)) { oracle = candidate; break; }
        }
        if (oracle is null) throw new FileNotFoundException("Complete client destructible inertia oracle is required.");
        using var document = JsonDocument.Parse(File.ReadAllText(oracle));
        rig.Check(document.RootElement.GetProperty("completeBody").GetBoolean() && document.RootElement.GetProperty("hooks").GetArrayLength() == 0, "destructible inertia uses full unchanged client helper transactions");
        foreach (var sample in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var dimensions = sample.GetProperty("dimensions").EnumerateArray().Select(value => BitConverter.UInt32BitsToSingle(value.GetUInt32())).ToArray();
            var expected = sample.GetProperty("inertia").EnumerateArray().Select(value => value.GetUInt32()).ToArray();
            var inertia = T6DestructiblePhysicsCapture.Inertia(new(dimensions[0], dimensions[1], dimensions[2]), BitConverter.UInt32BitsToSingle(sample.GetProperty("mass").GetUInt32()));
            rig.Check(BitConverter.SingleToUInt32Bits(inertia.X) == expected[0] && BitConverter.SingleToUInt32Bits(inertia.Y) == expected[1] && BitConverter.SingleToUInt32Bits(inertia.Z) == expected[2], "authored debris diagonal inertia matches complete client transaction bit for bit");
        }
        using var cylindersDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(oracle)!, "destructible_cylinder_bounds.json")));
        rig.Check(cylindersDocument.RootElement.GetProperty("completeBody").GetBoolean() && cylindersDocument.RootElement.GetProperty("hooks").GetArrayLength() == 0, "destructible cylinder bounds use complete unchanged client transactions");
        foreach (var sample in cylindersDocument.RootElement.GetProperty("cases").EnumerateArray())
        {
            float Float(JsonElement value) => BitConverter.UInt32BitsToSingle(value.GetUInt32());
            var rows = sample.GetProperty("rows").EnumerateArray().Select(row => row.EnumerateArray().Select(Float).ToArray()).ToArray();
            var origin = sample.GetProperty("origin").EnumerateArray().Select(Float).ToArray();
            var transform = new Matrix4x4(rows[0][0], rows[0][1], rows[0][2], 0, rows[1][0], rows[1][1], rows[1][2], 0,
                rows[2][0], rows[2][1], rows[2][2], 0, origin[0], origin[1], origin[2], 1);
            var preset = new T6DestructiblePhysicsCapture.Preset("cylinder oracle", 0, 1, .2f, .8f, 1, 1, 0, 0, 0, 1, Vector3.Zero, Vector3.Zero, Vector3.Zero);
            var cylinder = new T6DestructiblePhysicsCapture.Geometry(T6DestructiblePhysicsCapture.Kind.Cylinder, Array.Empty<Vector3>(), transform,
                Float(sample.GetProperty("halfHeight")), Float(sample.GetProperty("radius")), 1);
            var model = new T6DestructiblePhysicsCapture.Model("cylinder oracle", 1, Array.AsReadOnly(new[] { cylinder }), preset, false);
            var properties = T6DestructiblePhysicsCapture.Properties(model);
            var expectedMinimum = sample.GetProperty("minimum").EnumerateArray().Select(value => value.GetUInt32()).ToArray();
            var expectedMaximum = sample.GetProperty("maximum").EnumerateArray().Select(value => value.GetUInt32()).ToArray();
            var actual = new[] { properties.BoundsMinimum.X, properties.BoundsMinimum.Y, properties.BoundsMinimum.Z, properties.BoundsMaximum.X, properties.BoundsMaximum.Y, properties.BoundsMaximum.Z }.Select(BitConverter.SingleToUInt32Bits);
            rig.Check(actual.SequenceEqual(expectedMinimum.Concat(expectedMaximum)), "authored debris cylinder collision bounds match complete client transaction bit for bit");
        }
    }
}
