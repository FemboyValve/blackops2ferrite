using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>Serialized description of a single engine render-thread view patch applied to a constant buffer.</summary>
internal sealed record SurfaceCbViewPatch(
    int ByteOffset,
    string Semantic,
    bool Transpose);

/// <summary>
/// Deterministic per-draw <c>cb0..cb3</c> constant-buffer snapshot for one named lit BSP surface pass (B11b).
/// </summary>
internal sealed record SurfaceCbDump(
    string MaterialName,
    int Technique,
    int PassIndex,
    uint SurfaceIndex,
    byte ReflectionProbeIndex,
    WorldProgramStage Stage,
    int Register,
    int ByteLength,
    float[] Floats,
    string HexBytes,
    SurfaceCbViewPatch[] ViewPatches);

/// <summary>Exact per-register constant-buffer discrepancy against a retail frame capture.</summary>
internal sealed record CbRegisterMismatch(
    string MaterialName,
    int Technique,
    int PassIndex,
    WorldProgramStage Stage,
    int Register,
    int FloatIndex,
    int ByteOffset,
    float Expected,
    float Actual,
    float AbsDelta,
    string Reason);

/// <summary>Result of comparing dumped <c>cb0..cb3</c> constant buffers against a retail capture JSON.</summary>
internal sealed record CbComparisonResult(
    int MatchedBuffers,
    int ExpectedBuffers,
    IReadOnlyList<CbRegisterMismatch> Mismatches)
{
    public bool Passed => ExpectedBuffers > 0 && Mismatches.Count == 0;
}

/// <summary>
/// Per-draw <c>cb0..cb3</c> constant-buffer dumper and retail-capture comparator for Original-mode
/// world programs (task B11b).
/// </summary>
internal static class T6WorldProgramsCbOracle
{
    const byte SurfaceFlagSky = 0x4;
    const byte SurfaceFlagNoDraw = 0x8;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    readonly record struct DumpKey(
        string MaterialName,
        int Technique,
        int PassIndex,
        WorldProgramStage Stage,
        int Register);

    readonly record struct PassIdentity(
        string MaterialName,
        int Technique);

    /// <summary>
    /// Extracts deterministic per-draw <c>cb0..cb3</c> constant-buffer dumps for lit BSP surfaces in
    /// <paramref name="gfxWorld"/>. When <paramref name="materialFilter"/> is non-null and non-empty,
    /// only matching material names (case-insensitive) are dumped.
    /// </summary>
    public static IReadOnlyList<SurfaceCbDump> DumpNamedSurfaces(
        XAssetDatabase db,
        uint gfxWorld,
        T6CodeConstants constants,
        T6WorldCodeImages images,
        IReadOnlyCollection<string>? materialFilter = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(constants);
        ArgumentNullException.ThrowIfNull(images);
        if (gfxWorld == 0)
            throw new ArgumentException("GfxWorld address must be non-zero.", nameof(gfxWorld));

        HashSet<string>? filterSet = materialFilter is { Count: > 0 }
            ? new HashSet<string>(materialFilter, StringComparer.OrdinalIgnoreCase)
            : null;

        XMemory mem = db.Memory;
        uint sunPrimaryLightIndex = mem.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint surfacesPtr = mem.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        if (surfacesPtr == 0)
            throw new InvalidDataException("GfxWorld.dpvs.surfaces is null.");

        var assets = new T6UiAssets(db);
        var materialCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMaterial(uint ptr) =>
            materialCache.TryGetValue(ptr, out var m) ? m : (materialCache[ptr] = assets.MaterialAt(ptr));

        // Pick the canonical (lowest-index) drawable lit BSP surface for each (MaterialName, Technique).
        var canonicalSurfaces = new Dictionary<PassIdentity, (uint SurfaceIndex, uint MaterialPtr, byte LightmapIndex, byte ProbeIndex)>();
        foreach (uint s in T6MaterialPrograms.EnumerateLitBspSurfaceIndices(mem, gfxWorld))
        {
            uint surf = surfacesPtr + s * L.GfxSurface.Size;
            byte flags = mem.U8(surf + L.GfxSurface.flags);
            if ((flags & (SurfaceFlagNoDraw | SurfaceFlagSky)) != 0)
                continue;
            if (mem.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;

            uint matPtr = mem.U32(surf + L.GfxSurface.material);
            if (matPtr == 0)
                continue;

            byte primaryLight = mem.U8(surf + L.GfxSurface.primaryLightIndex);
            int tech = T6MaterialPrograms.SelectLitTechnique(mem, matPtr, primaryLight, sunPrimaryLightIndex);
            if (tech < 0)
                continue;

            T6UiMaterial mat = GetMaterial(matPtr);
            if (filterSet is not null && !filterSet.Contains(mat.Name))
                continue;

            var identity = new PassIdentity(mat.Name, tech);
            if (!canonicalSurfaces.ContainsKey(identity))
            {
                byte lmapIdx = mem.U8(surf + L.GfxSurface.lightmapIndex);
                byte probeIdx = mem.U8(surf + L.GfxSurface.reflectionProbeIndex);
                canonicalSurfaces.Add(identity, (s, matPtr, lmapIdx, probeIdx));
            }
        }

        // Order deterministically by (MaterialName, Technique, SurfaceIndex).
        var orderedTargets = canonicalSurfaces
            .OrderBy(kv => kv.Key.MaterialName, StringComparer.Ordinal)
            .ThenBy(kv => kv.Key.Technique)
            .ThenBy(kv => kv.Value.SurfaceIndex)
            .ToArray();

        using var programs = new T6MaterialPrograms();
        var dumps = new List<SurfaceCbDump>(orderedTargets.Length * 4);

        foreach (var (identity, target) in orderedTargets)
        {
            T6UiMaterial mat = GetMaterial(target.MaterialPtr);
            T6MaterialTechnique? techObj = mat.Technique(identity.Technique);
            if (techObj is null || techObj.Passes.Count == 0)
                continue;

            T6VertexDeclType declType = T6WorldProgramGeometry.ResolveBspDeclType(mat.WorldVertFormat);
            T6ShLightingInput probeSh = T6MaterialPrograms.ReadReflectionProbeSh(mem, gfxWorld, target.ProbeIndex);
            T6ObjectCodeInputs objInputs = T6CodeConstants.CreateRetailWorldObjectInputs(Matrix4x4.Identity, probeSh);

            for (int passIdx = 0; passIdx < techObj.Passes.Count; ++passIdx)
            {
                PreparedPassDraw draw;
                try
                {
                    draw = programs.PreparePass(
                        database: db,
                        material: mat,
                        techniqueType: identity.Technique,
                        passIndex: passIdx,
                        declType: declType,
                        codeConstants: constants,
                        objectInputs: objInputs,
                        codeImages: images,
                        lightmapIndex: target.LightmapIndex,
                        reflectionProbeIndex: target.ProbeIndex,
                        geometry: null,
                        surfaceIndices: [target.SurfaceIndex]);
                }
                catch (Exception) when (filterSet is null)
                {
                    // Out-of-scope M1 passes (e.g. water distortion using floatz/resolvedPostSun) are skipped
                    // during unfiltered map-wide dumps; explicitly filtered surfaces propagate failures.
                    continue;
                }

                WorldProgramConstantLayout[] layouts = draw.Program.ConstantLayout;
                WorldProgramConstantData[] datas = draw.Constants;
                int count = Math.Min(layouts.Length, datas.Length);

                var passBuffers = new List<(WorldProgramConstantLayout Layout, WorldProgramConstantData Data)>(count);
                for (int i = 0; i < count; ++i)
                {
                    if (layouts[i].ShaderRegister is >= 0 and <= 3)
                        passBuffers.Add((layouts[i], datas[i]));
                }

                passBuffers.Sort(static (a, b) =>
                {
                    int stageCmp = a.Layout.Stage.CompareTo(b.Layout.Stage);
                    return stageCmp != 0 ? stageCmp : a.Layout.ShaderRegister.CompareTo(b.Layout.ShaderRegister);
                });

                foreach (var (layout, data) in passBuffers)
                {
                    ReadOnlySpan<byte> bytes = data.Bytes.Span;
                    if ((bytes.Length & 3) != 0)
                        throw new InvalidDataException(
                            $"Constant buffer '{mat.Name}' t{identity.Technique} p{passIdx} {layout.Stage} cb{layout.ShaderRegister} length {bytes.Length} is not 4-byte aligned.");

                    float[] floats = new float[bytes.Length / 4];
                    for (int f = 0; f < floats.Length; ++f)
                        floats[f] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(f * 4, 4));

                    string hex = Convert.ToHexString(bytes);
                    SurfaceCbViewPatch[] patches = CollectViewPatches(data);

                    dumps.Add(new SurfaceCbDump(
                        MaterialName: mat.Name,
                        Technique: identity.Technique,
                        PassIndex: passIdx,
                        SurfaceIndex: target.SurfaceIndex,
                        ReflectionProbeIndex: target.ProbeIndex,
                        Stage: layout.Stage,
                        Register: layout.ShaderRegister,
                        ByteLength: bytes.Length,
                        Floats: floats,
                        HexBytes: hex,
                        ViewPatches: patches));
                }
            }
        }

        return dumps;
    }

    /// <summary>Serializes dumped constant buffers to deterministic indented JSON.</summary>
    public static string SerializeToJson(IReadOnlyList<SurfaceCbDump> dumps)
    {
        ArgumentNullException.ThrowIfNull(dumps);
        return JsonSerializer.Serialize(dumps, JsonOptions);
    }

    /// <summary>
    /// Compares <paramref name="actual"/> constant-buffer dumps against a retail capture JSON payload,
    /// returning every per-register float discrepancy exceeding <paramref name="floatTolerance"/>.
    /// </summary>
    public static CbComparisonResult CompareAgainstRetailCapture(
        IReadOnlyList<SurfaceCbDump> actual,
        string retailJson,
        float floatTolerance = 1e-3f)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentException.ThrowIfNullOrWhiteSpace(retailJson);
        if (!float.IsFinite(floatTolerance) || floatTolerance < 0f)
            throw new ArgumentOutOfRangeException(nameof(floatTolerance), "floatTolerance must be finite and >= 0.");

        SurfaceCbDump[] expected = DeserializeRetailCapture(retailJson);

        var actualByKey = new Dictionary<DumpKey, SurfaceCbDump>(actual.Count);
        foreach (SurfaceCbDump entry in actual)
        {
            var key = new DumpKey(entry.MaterialName, entry.Technique, entry.PassIndex, entry.Stage, entry.Register);
            actualByKey[key] = entry;
        }

        var mismatches = new List<CbRegisterMismatch>();
        int matchedBuffers = 0;

        foreach (SurfaceCbDump exp in expected)
        {
            var key = new DumpKey(exp.MaterialName, exp.Technique, exp.PassIndex, exp.Stage, exp.Register);
            if (!actualByKey.TryGetValue(key, out SurfaceCbDump? act))
            {
                mismatches.Add(new CbRegisterMismatch(
                    exp.MaterialName, exp.Technique, exp.PassIndex, exp.Stage, exp.Register,
                    FloatIndex: -1, ByteOffset: -1,
                    Expected: 0f, Actual: 0f, AbsDelta: 0f,
                    Reason: "missing_in_actual"));
                continue;
            }

            ++matchedBuffers;

            if (act.ByteLength != exp.ByteLength || act.Floats.Length != exp.Floats.Length)
            {
                mismatches.Add(new CbRegisterMismatch(
                    exp.MaterialName, exp.Technique, exp.PassIndex, exp.Stage, exp.Register,
                    FloatIndex: -1, ByteOffset: -1,
                    Expected: exp.ByteLength, Actual: act.ByteLength,
                    AbsDelta: MathF.Abs(act.ByteLength - exp.ByteLength),
                    Reason: "byte_length_mismatch"));
                continue;
            }

            for (int i = 0; i < exp.Floats.Length; ++i)
            {
                float e = exp.Floats[i];
                float a = act.Floats[i];
                if (float.IsNaN(e) && float.IsNaN(a))
                    continue;
                if (!float.IsFinite(e) || !float.IsFinite(a))
                {
                    if (BitConverter.SingleToUInt32Bits(e) != BitConverter.SingleToUInt32Bits(a))
                    {
                        mismatches.Add(new CbRegisterMismatch(
                            exp.MaterialName, exp.Technique, exp.PassIndex, exp.Stage, exp.Register,
                            FloatIndex: i, ByteOffset: i * 4,
                            Expected: e, Actual: a, AbsDelta: float.PositiveInfinity,
                            Reason: "non_finite_mismatch"));
                    }
                    continue;
                }

                float delta = MathF.Abs(a - e);
                if (delta > floatTolerance)
                {
                    mismatches.Add(new CbRegisterMismatch(
                        exp.MaterialName, exp.Technique, exp.PassIndex, exp.Stage, exp.Register,
                        FloatIndex: i, ByteOffset: i * 4,
                        Expected: e, Actual: a, AbsDelta: delta,
                        Reason: "float_delta"));
                }
            }
        }

        return new CbComparisonResult(matchedBuffers, expected.Length, mismatches);
    }

    static SurfaceCbViewPatch[] CollectViewPatches(WorldProgramConstantData data)
    {
        var patches = new List<SurfaceCbViewPatch>(data.ViewPatches.Count + 2);
        if (data.ViewProjectionOffset >= 0)
            patches.Add(new SurfaceCbViewPatch(data.ViewProjectionOffset, "ViewProjection", data.TransposeViewProjection));
        if (data.RenderTargetSizeOffset >= 0)
            patches.Add(new SurfaceCbViewPatch(data.RenderTargetSizeOffset, "RenderTargetSize", false));
        for (int i = 0; i < data.ViewPatches.Count; ++i)
        {
            WorldViewConstantPatch vp = data.ViewPatches[i];
            patches.Add(new SurfaceCbViewPatch(vp.ByteOffset, vp.Semantic.ToString(), vp.Transpose));
        }
        patches.Sort(static (a, b) =>
        {
            int offCmp = a.ByteOffset.CompareTo(b.ByteOffset);
            return offCmp != 0 ? offCmp : string.CompareOrdinal(a.Semantic, b.Semantic);
        });
        return patches.ToArray();
    }

    static SurfaceCbDump[] DeserializeRetailCapture(string retailJson)
    {
        using JsonDocument doc = JsonDocument.Parse(retailJson);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return JsonSerializer.Deserialize<SurfaceCbDump[]>(retailJson, JsonOptions) ?? [];

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("surfaces", out JsonElement surfaces) && surfaces.ValueKind == JsonValueKind.Array)
                return surfaces.Deserialize<SurfaceCbDump[]>(JsonOptions) ?? [];
            if (root.TryGetProperty("dumps", out JsonElement dumps) && dumps.ValueKind == JsonValueKind.Array)
                return dumps.Deserialize<SurfaceCbDump[]>(JsonOptions) ?? [];
        }

        throw new InvalidDataException("Retail capture JSON must be an array of SurfaceCbDump or an object with a 'surfaces'/'dumps' array.");
    }
}

internal static class T6WorldProgramsOracleTests
{
    [HudSuite("world-programs-cb-oracle")]
    static void CheckWorldProgramsCbOracle(T6HudRig rig)
    {
        XAssetDatabase db = rig.Game.Database;
        XMemory mem = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld)
            .First(e => !db.IsDefault(XAssetType.GfxWorld, e.Name))
            .Header;

        // Discover 5 distinct non-water lit BSP material names on live mp_raid.
        var selectedMaterials = DiscoverNamedLitMaterials(db, gfxWorld, maxCount: 5);
        rig.Check(selectedMaterials.Count >= 3,
            $"discovered {selectedMaterials.Count} named lit BSP materials on live mp_raid ({string.Join(", ", selectedMaterials)})");

        var codeConstants = new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = T6CodeConstants.CreateRetailWorldDefaults(gameTimeSeconds: 12.5f),
            CameraOrigin = new Vector3(128f, -64f, 48f),
            AllowEngineViewPatches = true,
        });
        using var codeImages = T6WorldCodeImages.PrepareForWorld(db, gfxWorld);

        // 1. Deterministic cb0..cb3 dumps on live mp_raid named surfaces.
        IReadOnlyList<SurfaceCbDump> firstDump = T6WorldProgramsCbOracle.DumpNamedSurfaces(
            db, gfxWorld, codeConstants, codeImages, selectedMaterials);
        IReadOnlyList<SurfaceCbDump> secondDump = T6WorldProgramsCbOracle.DumpNamedSurfaces(
            db, gfxWorld, codeConstants, codeImages, selectedMaterials);

        rig.Check(firstDump.Count > 0,
            $"DumpNamedSurfaces produced {firstDump.Count} cb0..cb3 buffer dumps across {selectedMaterials.Count} named surfaces");
        rig.CheckEqual(firstDump.Count, secondDump.Count,
            "DumpNamedSurfaces produces identical buffer count across repeated runs");

        bool deterministicIdentical = true;
        bool allRegistersAndSizesValid = true;
        for (int i = 0; i < firstDump.Count; ++i)
        {
            SurfaceCbDump a = firstDump[i];
            SurfaceCbDump b = secondDump[i];
            if (a.MaterialName != b.MaterialName ||
                a.Technique != b.Technique ||
                a.PassIndex != b.PassIndex ||
                a.SurfaceIndex != b.SurfaceIndex ||
                a.Stage != b.Stage ||
                a.Register != b.Register ||
                a.ByteLength != b.ByteLength ||
                a.HexBytes != b.HexBytes ||
                !a.Floats.SequenceEqual(b.Floats) ||
                !a.ViewPatches.SequenceEqual(b.ViewPatches))
            {
                deterministicIdentical = false;
            }

            if (a.Register is < 0 or > 3 ||
                a.ByteLength <= 0 ||
                a.ByteLength > T6ShaderTables.ConstantBufferSizes[a.Register] ||
                a.Floats.Length * 4 != a.ByteLength ||
                a.HexBytes.Length != a.ByteLength * 2)
            {
                allRegistersAndSizesValid = false;
            }
        }
        rig.Check(deterministicIdentical,
            "DumpNamedSurfaces is deterministic across repeated calls (names, stages, registers, floats, hex, view patches)");
        rig.Check(allRegistersAndSizesValid,
            "all dumped buffers stay within retail cb0..cb3 registers and s_cbufferSizes bounds");

        // 2. JSON round-trip & zero-mismatch self-comparison.
        string serializedJson = T6WorldProgramsCbOracle.SerializeToJson(firstDump);
        rig.Check(!string.IsNullOrWhiteSpace(serializedJson) && serializedJson.Contains("MaterialName", StringComparison.Ordinal),
            "SerializeToJson produces structured JSON containing MaterialName fields");

        CbComparisonResult selfCompare = T6WorldProgramsCbOracle.CompareAgainstRetailCapture(
            firstDump, serializedJson, floatTolerance: 1e-3f);
        rig.Check(selfCompare.Passed && selfCompare.MatchedBuffers == firstDump.Count && selfCompare.Mismatches.Count == 0,
            $"self-comparison against serialized JSON passes with 0 mismatches ({selfCompare.MatchedBuffers}/{selfCompare.ExpectedBuffers} buffers matched)");

        // 3. Perturb a single float beyond tolerance -> exact single mismatch reported.
        SurfaceCbDump targetBuffer = firstDump.First(d => d.Floats.Length > 0);
        int targetFloatIdx = Math.Min(4, targetBuffer.Floats.Length - 1);
        float originalVal = targetBuffer.Floats[targetFloatIdx];
        const float bigDelta = 0.05f;
        float perturbedVal = originalVal + bigDelta;

        SurfaceCbDump[] perturbedRetail = firstDump
            .Select(d =>
            {
                if (!ReferenceEquals(d, targetBuffer))
                    return d;
                float[] copy = (float[])d.Floats.Clone();
                copy[targetFloatIdx] = perturbedVal;
                return d with { Floats = copy };
            })
            .ToArray();

        string perturbedJson = T6WorldProgramsCbOracle.SerializeToJson(perturbedRetail);
        CbComparisonResult perturbedCompare = T6WorldProgramsCbOracle.CompareAgainstRetailCapture(
            firstDump, perturbedJson, floatTolerance: 1e-3f);

        rig.Check(!perturbedCompare.Passed && perturbedCompare.Mismatches.Count == 1,
            $"perturbing one float by {bigDelta} reports exactly 1 mismatch (got {perturbedCompare.Mismatches.Count})");
        if (perturbedCompare.Mismatches.Count == 1)
        {
            CbRegisterMismatch m = perturbedCompare.Mismatches[0];
            rig.Check(
                m.MaterialName == targetBuffer.MaterialName &&
                m.Technique == targetBuffer.Technique &&
                m.PassIndex == targetBuffer.PassIndex &&
                m.Stage == targetBuffer.Stage &&
                m.Register == targetBuffer.Register &&
                m.FloatIndex == targetFloatIdx &&
                m.ByteOffset == targetFloatIdx * 4 &&
                MathF.Abs(m.Expected - perturbedVal) < 1e-6f &&
                MathF.Abs(m.Actual - originalVal) < 1e-6f &&
                MathF.Abs(m.AbsDelta - bigDelta) < 1e-4f &&
                m.Reason == "float_delta",
                $"mismatch accurately identifies {m.MaterialName} t{m.Technique} p{m.PassIndex} {m.Stage} cb{m.Register}+0x{m.ByteOffset:X} (delta={m.AbsDelta:F4})");
        }

        // 4. Perturb within tolerance -> still passes with 0 mismatches.
        SurfaceCbDump[] withinTolRetail = firstDump
            .Select(d =>
            {
                if (!ReferenceEquals(d, targetBuffer))
                    return d;
                float[] copy = (float[])d.Floats.Clone();
                copy[targetFloatIdx] = originalVal + 1e-4f;
                return d with { Floats = copy };
            })
            .ToArray();
        CbComparisonResult withinTolCompare = T6WorldProgramsCbOracle.CompareAgainstRetailCapture(
            firstDump, T6WorldProgramsCbOracle.SerializeToJson(withinTolRetail), floatTolerance: 1e-3f);
        rig.Check(withinTolCompare.Passed && withinTolCompare.Mismatches.Count == 0,
            "float perturbation within tolerance (1e-4 < 1e-3) passes with 0 mismatches");

        // 5. Missing buffer in actual is reported cleanly as missing_in_actual.
        CbComparisonResult missingCompare = T6WorldProgramsCbOracle.CompareAgainstRetailCapture(
            firstDump.Skip(1).ToArray(), serializedJson, floatTolerance: 1e-3f);
        rig.Check(!missingCompare.Passed &&
                  missingCompare.Mismatches.Count == 1 &&
                  missingCompare.Mismatches[0].Reason == "missing_in_actual",
            "missing constant buffer in actual dump is reported with reason 'missing_in_actual'");
    }

    static List<string> DiscoverNamedLitMaterials(XAssetDatabase db, uint gfxWorld, int maxCount)
    {
        XMemory mem = db.Memory;
        uint sunPrimaryLightIndex = mem.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint surfacesPtr = mem.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        var assets = new T6UiAssets(db);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(maxCount);

        foreach (uint s in T6MaterialPrograms.EnumerateLitBspSurfaceIndices(mem, gfxWorld))
        {
            uint surf = surfacesPtr + s * L.GfxSurface.Size;
            if ((mem.U8(surf + L.GfxSurface.flags) & 0xc) != 0)
                continue;
            if (mem.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;
            uint matPtr = mem.U32(surf + L.GfxSurface.material);
            if (matPtr == 0)
                continue;
            byte primaryLight = mem.U8(surf + L.GfxSurface.primaryLightIndex);
            if (T6MaterialPrograms.SelectLitTechnique(mem, matPtr, primaryLight, sunPrimaryLightIndex) < 0)
                continue;

            T6UiMaterial mat = assets.MaterialAt(matPtr);
            if (mat.Name.Contains("water_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (seen.Add(mat.Name))
            {
                names.Add(mat.Name);
                if (names.Count >= maxCount)
                    break;
            }
        }
        return names;
    }
}
