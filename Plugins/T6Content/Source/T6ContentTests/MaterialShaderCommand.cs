using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;

// material-shaders <install> <map> <dump-dir> [name-fragment]: reproducible shader and
// argument evidence for a world-material port, without reducing multilayer materials
// to their first colour texture. Does not claim that the dumped shaders are ported.
internal static class MaterialShaderCommand
{
    public static int Run(string[] args)
    {
        if (args.Contains("--world-techniques"))
            return RunWorldTechniques(args.Where(a => a != "--world-techniques").ToArray());
        bool zombies = args.Contains("--mode=zombies");
        bool inspection = args.Contains("--inspection");
        string? group = args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal))?[8..];
        string? techniqueList = args.FirstOrDefault(a => a.StartsWith("--techniques=", StringComparison.Ordinal))?[13..];
        args = args.Where(a => a != "--mode=zombies" && a != "--inspection" &&
            !a.StartsWith("--group=", StringComparison.Ordinal) &&
            !a.StartsWith("--techniques=", StringComparison.Ordinal)).ToArray();
        int[]? techniques = techniqueList?.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        if (args.Length is < 3 or > 4)
        {
            Console.Error.WriteLine("usage: T6ContentTests material-shaders <install> <map> <dump-dir> [name-fragment] [--mode=zombies --inspection] [--group=<group>] [--techniques=0,4,5]");
            return 2;
        }
        if ((zombies && !inspection) || (!zombies && group is not null) ||
            args.Any(a => a.StartsWith("--", StringComparison.Ordinal)) ||
            args[1].StartsWith("zm_", StringComparison.Ordinal) != zombies)
        {
            Console.Error.WriteLine("Zombies shader evidence requires an explicit physical map and --mode=zombies --inspection [--group=<group>].");
            return 2;
        }
        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(args[0], profile, out _) ?? "english";
        using var imageSource = inspection
            ? T6ImageSource.ForStaticInspection(args[0], language, profile)
            : new T6ImageSource(args[0], language, profile);
        using var database = new XAssetDatabase(args[0], language, profile) { PackRegistry = imageSource };
        if (inspection) database.ConfigureClientSoundAssetRegistration(false);
        database.LoadMpResidentZones();
        if (zombies) database.LoadZombiesInspectionLevel(args[1], group);
        else database.LoadMpLevel(args[1]);
        var assets = new T6UiAssets(database, imageSource);
        Directory.CreateDirectory(args[2]);
        int count = 0, failures = 0;
        // --techniques: census of every listed technique (not just the first world one). Counts code constant /
        // code sampler usage, depth states, vertex declarations and DXGI formats across all dumped passes.
        var codeConstUse = new SortedDictionary<(int Index, int FirstRow, int RowCount), int>();
        var codeSamplerUse = new SortedDictionary<int, int>();
        var perTechnique = new SortedDictionary<int, int>();
        var depthStatesPerTechnique = new SortedDictionary<int, SortedDictionary<string, int>>();
        var customSamplerFlagUse = new SortedDictionary<int, int>();
        var declUse = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var imageUse = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var imageDimensions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var distinctImages = new Dictionary<uint, T6ImageInfo>();
        var worldVertFormatUse = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int withoutRequested = 0;
        foreach (var entry in database.AssetsOfType(XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var material = assets.MaterialAt(entry.Header);
            if (args.Length == 4 && !material.Name.Contains(args[3], StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                // Select exactly the extractor's world technique order; omit UI-only assets.
                if (database.IsDefault(XAssetType.TechniqueSet, material.TechniqueSetName)) continue;
                if (techniques is not null)
                {
                    var present = techniques.Where(material.HasTechnique).ToArray();
                    if (present.Length == 0) { ++withoutRequested; continue; }
                    DumpTechniques(material, present, args, profile.Mode.ToString(), codeConstUse, codeSamplerUse,
                        perTechnique, depthStatesPerTechnique, customSamplerFlagUse, declUse, imageUse,
                        imageDimensions, distinctImages, worldVertFormatUse);
                    Console.WriteLine($"{material.Name}: {material.TechniqueSetName} techniques {string.Join(",", present)}");
                    ++count;
                    continue;
                }
                int technique = new[] { 5, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 3 }
                    .FirstOrDefault(material.HasTechnique, -1);
                if (technique < 0)
                    continue;
                var tech = material.Technique(technique)!;
                // Names are evidence metadata; use a digest as the filesystem identity so
                // asset names containing slashes or platform-reserved characters stay safe.
                string key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(material.Name)))[..16];
                var passes = new List<object>();
                foreach (var pass in tech.Passes)
                {
                    byte[] vs = material.VertexShaderProgram(technique, pass.Index)
                        ?? throw new InvalidDataException("missing vertex program");
                    byte[] ps = material.PixelShaderProgram(technique, pass.Index)
                        ?? throw new InvalidDataException("missing pixel program");
                    string stem = $"{key}.{pass.Index}";
                    File.WriteAllBytes(Path.Combine(args[2], stem + ".vs.dxbc"), vs);
                    File.WriteAllBytes(Path.Combine(args[2], stem + ".ps.dxbc"), ps);
                    passes.Add(new { pass.Index, pass.VertexShader, pass.PixelShader, pass.LoadBits0, pass.LoadBits1,
                        VertexFile = stem + ".vs.dxbc", PixelFile = stem + ".ps.dxbc",
                        VertexSha256 = Convert.ToHexString(SHA256.HashData(vs)),
                        PixelSha256 = Convert.ToHexString(SHA256.HashData(ps)),
                        Arguments = material.RawArguments(technique, pass.Index)!.Select(a => new {
                            Type = a.Type.ToString(), a.Location, a.Size, a.Buffer, a.Value, a.Literal }) });
                }
                File.WriteAllText(Path.Combine(args[2], key + ".json"), JsonSerializer.Serialize(new {
                    Map = args[1], Mode = profile.Mode.ToString(), Purpose = "shader-evidence", GameplayStarted = false,
                    material.Name, material.TechniqueSetName, Technique = technique,
                    TechniqueName = tech.Name, Textures = material.Textures, Constants = material.Constants, Passes = passes
                }, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"{key} {material.Name}: {material.TechniqueSetName}, {tech.Passes.Count} passes, {material.Textures.Count} textures");
                ++count;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"FAIL {material.Name}: {error.Message}");
                ++failures;
            }
        }
        if (techniques is not null)
        {
            var distinctImageFormats = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var distinctImageDimensions = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var info in distinctImages.Values)
            {
                string fmtKey = FormatImageKey(info);
                distinctImageFormats[fmtKey] = distinctImageFormats.GetValueOrDefault(fmtKey) + 1;
                string dimKey = MapTypeName(info.MapType);
                distinctImageDimensions[dimKey] = distinctImageDimensions.GetValueOrDefault(dimKey) + 1;
            }
            var lightmapPrimaries = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var lightmapSecondaries = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var reflectionProbes = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var worldEntry in database.AssetsOfType(XAssetType.GfxWorld))
            {
                if (database.IsDefault(XAssetType.GfxWorld, worldEntry.Name)) continue;
                uint draw = worldEntry.Header + L.GfxWorld.draw;
                int lmapCount = database.Memory.I32(draw + L.GfxWorldDraw.lightmapCount);
                uint lmaps = database.Memory.U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.lightmaps);
                if (lmapCount > 0 && lmaps != 0)
                {
                    for (int i = 0; i < lmapCount; ++i)
                    {
                        uint primary = database.Memory.U32(lmaps + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.primary);
                        if (assets.ImageInfo(primary) is { } pInfo)
                        {
                            string pk = $"{FormatImageKey(pInfo)} size={pInfo.Width}x{pInfo.Height}x{pInfo.Depth}";
                            lightmapPrimaries[pk] = lightmapPrimaries.GetValueOrDefault(pk) + 1;
                        }
                        uint secondary = database.Memory.U32(lmaps + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.secondary);
                        if (assets.ImageInfo(secondary) is { } sInfo)
                        {
                            string sk = $"{FormatImageKey(sInfo)} size={sInfo.Width}x{sInfo.Height}x{sInfo.Depth}";
                            lightmapSecondaries[sk] = lightmapSecondaries.GetValueOrDefault(sk) + 1;
                        }
                    }
                }
                int probeCount = database.Memory.I32(draw + L.GfxWorldDraw.reflectionProbeCount);
                uint probes = database.Memory.U32(draw + L.GfxWorldDraw.field1_0x4);
                if (probeCount > 0 && probes != 0)
                {
                    for (int i = 0; i < probeCount; ++i)
                    {
                        uint rImg = database.Memory.U32(probes + (uint)i * L.GfxReflectionProbe.Size + L.GfxReflectionProbe.reflectionImage);
                        if (assets.ImageInfo(rImg) is { } rInfo)
                        {
                            string rk = $"{FormatImageKey(rInfo)} size={rInfo.Width}x{rInfo.Height}x{rInfo.Depth} mips={rInfo.LevelCount}";
                            reflectionProbes[rk] = reflectionProbes.GetValueOrDefault(rk) + 1;
                        }
                    }
                }
            }
            var decodedCodeConsts = new Dictionary<string, int>(codeConstUse.Count);
            foreach (var (k, v) in codeConstUse)
                decodedCodeConsts[$"{k.Index} (first={k.FirstRow}, rows={k.RowCount})"] = v;

            File.WriteAllText(Path.Combine(args[2], "census.json"), JsonSerializer.Serialize(new {
                Map = args[1], Techniques = techniques, Materials = count, MaterialsWithoutRequested = withoutRequested,
                PassesPerTechnique = perTechnique,
                DepthStatesPerTechnique = depthStatesPerTechnique,
                CodeConstantUse = decodedCodeConsts,
                CodeSamplerUse = codeSamplerUse,
                CustomSamplerFlags = customSamplerFlagUse,
                VertexDeclarations = declUse,
                ImageFormats = imageUse,
                ImageDimensions = imageDimensions,
                DistinctImageFormats = distinctImageFormats,
                DistinctImageDimensions = distinctImageDimensions,
                WorldLightmapPrimaries = lightmapPrimaries,
                WorldLightmapSecondaries = lightmapSecondaries,
                WorldReflectionProbes = reflectionProbes,
                WorldVertFormats = worldVertFormatUse
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"dumped {count} materials; {failures} failed");
        return count > 0 && failures == 0 ? 0 : 1;
    }

    // Writes every pass of each requested technique: DXBC, state bits, flags, customSamplerFlags, raw arguments.
    static void DumpTechniques(T6UiMaterial material, int[] present, string[] args, string mode,
        SortedDictionary<(int Index, int FirstRow, int RowCount), int> codeConst,
        SortedDictionary<int, int> codeSampler,
        SortedDictionary<int, int> perTechnique,
        SortedDictionary<int, SortedDictionary<string, int>> depthStatesPerTechnique,
        SortedDictionary<int, int> customFlags,
        SortedDictionary<string, int> declUse,
        SortedDictionary<string, int> imageUse,
        SortedDictionary<string, int> imageDimensions,
        Dictionary<uint, T6ImageInfo> distinctImages,
        SortedDictionary<string, int> worldVertFormatUse)
    {
        string key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(material.Name)))[..16];
        var techniqueRecords = new List<object>();
        foreach (int technique in present)
        {
            var tech = material.Technique(technique)!;
            if (!depthStatesPerTechnique.TryGetValue(technique, out var depthMap))
                depthStatesPerTechnique[technique] = depthMap = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var passes = new List<object>();
            foreach (var pass in tech.Passes)
            {
                byte[] vs = material.VertexShaderProgram(technique, pass.Index) ?? throw new InvalidDataException("missing vertex program");
                byte[] ps = material.PixelShaderProgram(technique, pass.Index) ?? throw new InvalidDataException("missing pixel program");
                string stem = $"{key}.t{technique}.{pass.Index}";
                File.WriteAllBytes(Path.Combine(args[2], stem + ".vs.dxbc"), vs);
                File.WriteAllBytes(Path.Combine(args[2], stem + ".ps.dxbc"), ps);
                var arguments = material.RawArguments(technique, pass.Index)!;
                foreach (var a in arguments)
                {
                    // MaterialArgumentCodeConst (ghidra_types.h:33805): index u16 @0, firstRow u8 @2, rowCount u8 @3.
                    if (a.Type is T6MaterialArgumentType.CodeVertexConst or T6MaterialArgumentType.CodePixelConst)
                    {
                        var ccKey = ((int)(a.Value & 0xFFFF), (int)((a.Value >> 16) & 0xFF), (int)((a.Value >> 24) & 0xFF));
                        codeConst[ccKey] = codeConst.GetValueOrDefault(ccKey) + 1;
                    }
                    else if (a.Type == T6MaterialArgumentType.CodePixelSampler)
                    {
                        codeSampler[(int)a.Value] = codeSampler.GetValueOrDefault((int)a.Value) + 1;
                    }
                }
                perTechnique[technique] = perTechnique.GetValueOrDefault(technique) + 1;
                string depthKey = FormatDepthState(pass.LoadBits0, pass.LoadBits1);
                depthMap[depthKey] = depthMap.GetValueOrDefault(depthKey) + 1;
                if (pass.VertexDecl is { } vd)
                {
                    string sig = $"streams={vd.StreamCount} optional={vd.HasOptionalSource} " +
                        string.Join(",", vd.Routing.Select(r => $"{r.Source}>{r.Dest}"));
                    declUse[sig] = declUse.GetValueOrDefault(sig) + 1;
                }
                customFlags[pass.CustomSamplerFlags] = customFlags.GetValueOrDefault(pass.CustomSamplerFlags) + 1;
                passes.Add(new { pass.Index, pass.VertexShader, pass.PixelShader, pass.LoadBits0, pass.LoadBits1,
                    pass.PerPrimArgCount, pass.PerObjArgCount, pass.StableArgCount, pass.CustomSamplerFlags,
                    VertexDecl = pass.VertexDecl is null ? null : new { pass.VertexDecl.StreamCount, pass.VertexDecl.HasOptionalSource,
                        Routing = pass.VertexDecl.Routing.Select(r => new { r.Source, r.Dest }) },
                    VertexFile = stem + ".vs.dxbc", PixelFile = stem + ".ps.dxbc",
                    VertexSha256 = Convert.ToHexString(SHA256.HashData(vs)),
                    PixelSha256 = Convert.ToHexString(SHA256.HashData(ps)),
                    Arguments = arguments.Select(a => new { Type = a.Type.ToString(), a.Location, a.Size, a.Buffer, a.Value, a.Literal }) });
            }
            techniqueRecords.Add(new { Technique = technique, tech.Name, tech.Flags, Passes = passes });
        }
        foreach (var t in material.Textures)
            if (material.ImageInfo(t) is { } info)
            {
                string k = FormatImageKey(info);
                imageUse[k] = imageUse.GetValueOrDefault(k) + 1;
                string dim = MapTypeName(info.MapType);
                imageDimensions[dim] = imageDimensions.GetValueOrDefault(dim) + 1;
                distinctImages.TryAdd(t.Image, info);
            }
        string worldFmt = $"worldVertFormat={material.WorldVertFormat}";
        worldVertFormatUse[worldFmt] = worldVertFormatUse.GetValueOrDefault(worldFmt) + 1;
        File.WriteAllText(Path.Combine(args[2], key + ".json"), JsonSerializer.Serialize(new {
            Map = args[1], Mode = mode, Purpose = "shader-census", GameplayStarted = false,
            material.Name, material.TechniqueSetName, WorldVertFormat = material.WorldVertFormat,
            Textures = material.Textures.Select(t => new { t.Index, t.NameHash, t.SamplerState, t.Semantic, t.ImageName,
                Image = material.ImageInfo(t) }),
            Constants = material.Constants, Techniques = techniqueRecords
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    // R_HW_CreateDepthStencilState (008e0dd0) & R_HW_CreateBlendState (008e0ce0):
    // loadBits1 bit 0 = depthWrite, bit 1 = !depthEnable, bits 2..3 = reversed-Z compare (0 Always, 1 Greater, 2 Equal, 3 GreaterEqual),
    // bits 4..5 = polygon offset, bits 6..7 = stencil enable; loadBits0 bits 8..10 = blend op.
    static string FormatDepthState(uint loadBits0, uint loadBits1)
    {
        bool depthTest = (loadBits1 & 2) == 0;
        bool depthWrite = (loadBits1 & 1) != 0;
        var (revCmp, fwdCmp) = ((loadBits1 >> 2) & 3) switch
        {
            0 => ("Always", "Always"),
            1 => ("Greater", "Less"),
            2 => ("Equal", "Equal"),
            _ => ("GreaterEqual", "LessEqual"),
        };
        bool blend = (loadBits0 & 0x700) != 0;
        uint polyOffset = (loadBits1 >> 4) & 3;
        bool stencil = (loadBits1 & 0xc0) != 0;
        string extra = "";
        if (polyOffset != 0) extra += $" polyOffset={polyOffset}";
        if (stencil) extra += $" stencil=0x{loadBits1 >> 6:X}";
        return $"test={(depthTest ? 1 : 0)} write={(depthWrite ? 1 : 0)} cmp={revCmp} (forward={fwdCmp}) blend={(blend ? 1 : 0)}{extra}";
    }

    static string FormatImageKey(T6ImageInfo info) =>
        $"fmt={info.Format} ({DxgiName(info.Format)}) dim={MapTypeName(info.MapType)} flags=0x{info.LoadDefFlags:X}";

    static string MapTypeName(byte mapType) => mapType switch
    {
        0 => "Generated(0)",
        3 => "2D",
        4 => "3D",
        5 => "Cube",
        _ => $"MapType({mapType})",
    };

    static string DxgiName(uint fmt) => fmt switch
    {
        0 => "UNKNOWN",
        2 => "R32G32B32A32_FLOAT",
        6 => "R32G32B32_FLOAT",
        10 => "R16G16B16A16_FLOAT",
        11 => "R16G16B16A16_UNORM",
        16 => "R32G32_FLOAT",
        24 => "R10G10B10A2_UNORM",
        26 => "R11G11B10_FLOAT",
        27 => "R8G8B8A8_TYPELESS",
        28 => "R8G8B8A8_UNORM",
        29 => "R8G8B8A8_UNORM_SRGB",
        34 => "R16G16_FLOAT",
        35 => "R16G16_UNORM",
        40 => "D32_FLOAT",
        41 => "R32_FLOAT",
        45 => "D24_UNORM_S8_UINT",
        55 => "D16_UNORM",
        65 => "A8_UNORM",
        71 => "BC1_UNORM",
        72 => "BC1_UNORM_SRGB",
        74 => "BC2_UNORM",
        75 => "BC2_UNORM_SRGB",
        77 => "BC3_UNORM",
        78 => "BC3_UNORM_SRGB",
        83 => "BC5_UNORM",
        84 => "BC5_SNORM",
        85 => "B5G6R5_UNORM",
        87 => "B8G8R8A8_UNORM",
        91 => "B8G8R8A8_UNORM_SRGB",
        _ => $"DXGI_{fmt}",
    };

    // =========================================================================
    // B0b: Drawn-Only World/Static-Model Census & Corpus Export
    // =========================================================================

    static readonly int[] CBufferSizes = [2448, 1040, 512, 192];

    // Engine/Data/ghidra_data_definitions.cpp:47790,100886 (37 entries)
    static readonly (ushort Buffer, ushort DestOffset, ushort CodeIndex, byte FirstRow, byte RowCount)[] VsCustomCodeMappings =
    [
        (0, 1616, 59, 0, 1), (3, 128, 73, 0, 1), (3, 144, 74, 0, 1), (3, 160, 75, 0, 1),
        (0, 0, 76, 0, 1), (0, 16, 157, 0, 1), (0, 1872, 201, 0, 1),
        (0, 32, 90, 0, 1), (0, 48, 91, 0, 1), (0, 64, 92, 0, 1), (0, 80, 93, 0, 1),
        (0, 96, 94, 0, 1), (0, 112, 95, 0, 1), (0, 128, 96, 0, 1), (0, 144, 97, 0, 1),
        (0, 160, 98, 0, 1), (0, 176, 99, 0, 1), (0, 192, 100, 0, 1), (0, 208, 101, 0, 1),
        (0, 224, 102, 0, 1), (0, 240, 103, 0, 1), (0, 256, 104, 0, 1), (0, 272, 105, 0, 1),
        (0, 288, 41, 0, 1), (0, 304, 42, 0, 1), (0, 320, 123, 0, 1), (0, 336, 124, 0, 1),
        (0, 352, 142, 0, 1), (0, 368, 143, 0, 1), (0, 384, 144, 0, 1), (0, 400, 145, 0, 1),
        (0, 416, 49, 0, 1), (0, 432, 47, 0, 1), (0, 448, 48, 0, 1), (0, 464, 51, 0, 1),
        (0, 480, 52, 0, 1), (0, 496, 50, 0, 1),
    ];

    // Engine/Data/ghidra_data_definitions.cpp:47783,100882 (41 entries)
    static readonly (ushort Buffer, ushort DestOffset, ushort CodeIndex, byte FirstRow, byte RowCount)[] PsCustomCodeMappings =
    [
        (0, 912, 154, 0, 1), (0, 1632, 168, 0, 1), (0, 896, 43, 0, 1), (0, 1616, 59, 0, 1),
        (0, 1136, 136, 0, 1), (0, 1152, 137, 0, 1), (0, 1168, 138, 0, 1), (0, 1184, 139, 0, 1),
        (0, 928, 40, 0, 1), (0, 944, 58, 0, 1),
        (0, 960, 125, 0, 1), (0, 976, 126, 0, 1), (0, 992, 127, 0, 1), (0, 1008, 128, 0, 1),
        (0, 1024, 129, 0, 1), (0, 1040, 130, 0, 1), (0, 1056, 131, 0, 1), (0, 1072, 132, 0, 1),
        (0, 1088, 133, 0, 1), (0, 1104, 134, 0, 1), (0, 1120, 135, 0, 1),
        (0, 1200, 140, 0, 1), (0, 1216, 141, 0, 1),
        (0, 1824, 151, 0, 1), (0, 1840, 152, 0, 1), (0, 1856, 153, 0, 1), (0, 1872, 201, 0, 1),
        (0, 288, 41, 0, 1), (0, 304, 42, 0, 1), (0, 320, 123, 0, 1), (0, 336, 124, 0, 1),
        (0, 352, 142, 0, 1), (0, 368, 143, 0, 1), (0, 384, 144, 0, 1), (0, 400, 145, 0, 1),
        (0, 416, 49, 0, 1), (0, 432, 47, 0, 1), (0, 448, 48, 0, 1), (0, 464, 51, 0, 1),
        (0, 480, 52, 0, 1), (0, 496, 50, 0, 1),
    ];

    // Engine/Data/ghidra_data_definitions.cpp:53370,102609,142468-142487 (20 entries)
    static readonly (string Semantic, byte Index)[] StreamDestInfo =
    [
        ("POSITION", 0), ("NORMAL", 0), ("COLOR", 0), ("COLOR", 1), ("DEPTH", 0),
        ("TEXCOORD", 0), ("TEXCOORD", 1), ("TEXCOORD", 2), ("TEXCOORD", 3), ("TEXCOORD", 4),
        ("TEXCOORD", 5), ("TEXCOORD", 6), ("TEXCOORD", 7), ("TEXCOORD", 8), ("TEXCOORD", 9),
        ("TEXCOORD", 10), ("TEXCOORD", 11), ("TEXCOORD", 12), ("TEXCOORD", 13), ("BLENDWEIGHT", 0),
    ];

    // Engine/Data/ghidra_data_definitions.cpp:53371,102610 (20 x 11 entries)
    static readonly (byte Stream, byte Offset, byte Dxgi)[][] StreamSourceInfo =
    [
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 16), (0x00, 28, 24), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x02, 0, 28), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 16), (0x00, 28, 24), (0x00, 32, 24), (0x00, 36, 16), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 34), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 34), (0xff, 0, 0), (0x01, 4, 28), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0xff, 0, 0), (0x01, 8, 28), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0xff, 0, 0), (0x01, 8, 28), (0x01, 12, 28), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0x01, 8, 34), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0x01, 8, 34), (0x01, 12, 28), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0x01, 8, 34), (0x01, 12, 28), (0x01, 16, 28), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0x01, 8, 10), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0x01, 8, 10), (0x01, 16, 28), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 2), (0x00, 16, 28), (0x00, 20, 34), (0x00, 24, 24), (0x00, 28, 24), (0x00, 32, 35), (0x01, 0, 10), (0x01, 8, 10), (0x01, 16, 28), (0x01, 20, 28), (0xff, 0, 0)],
        [(0x00, 0, 2), (0xff, 0, 0), (0x00, 12, 16), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 13), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 6), (0x00, 12, 28), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
        [(0x00, 0, 6), (0xff, 0, 0), (0x00, 12, 34), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0), (0xff, 0, 0)],
    ];

    // Game/Client/src/PC/r_init_pc/r_init.cpp:188-334 (RB_InitCodeImageNamesForRenderTargets + RB_InitBackendGlobalStructs)
    static byte CodeImageSamplerState(int codeSampler) => codeSampler switch
    {
        0 or 1 or 2 => 0x01,
        3 or 8 => 0xe2,
        6 or 7 => 0x65, // comparison sampler (filter 5)
        9 or 10 or 11 or 12 or 13 or 14 or 17 or 22 or 23 or 24 or 25 or 28 or 29 or 30 or 31 => 0x62,
        18 or 32 => 0x61,
        >= 33 and <= 38 or >= 40 and <= 54 => 0x72,
        _ => 0x00,
    };

    public static int RunWorldTechniques(string[] args)
    {
        bool zombies = args.Contains("--mode=zombies");
        bool inspection = args.Contains("--inspection");
        string? group = args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal))?[8..];
        args = args.Where(a => a != "--mode=zombies" && a != "--inspection" &&
            !a.StartsWith("--group=", StringComparison.Ordinal)).ToArray();
        if (args.Length != 3)
        {
            Console.Error.WriteLine("usage: T6ContentTests world-techniques <install> <map> <dump-dir> [--mode=zombies --inspection] [--group=<group>]");
            return 2;
        }
        if ((zombies && !inspection) || (!zombies && group is not null) ||
            args.Any(a => a.StartsWith("--", StringComparison.Ordinal)) ||
            args[1].StartsWith("zm_", StringComparison.Ordinal) != zombies)
        {
            Console.Error.WriteLine("Zombies world-techniques requires an explicit physical map and --mode=zombies --inspection [--group=<group>].");
            return 2;
        }

        string install = args[0], mapName = args[1], dumpDir = args[2];
        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(install, profile, out _) ?? "english";
        using var imageSource = inspection
            ? T6ImageSource.ForStaticInspection(install, language, profile)
            : new T6ImageSource(install, language, profile);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = imageSource };
        if (inspection) database.ConfigureClientSoundAssetRegistration(false);
        database.LoadMpResidentZones();
        if (zombies) database.LoadZombiesInspectionLevel(mapName, group);
        else database.LoadMpLevel(mapName);

        var assets = new T6UiAssets(database, imageSource);
        var M = database.Memory;

        Directory.CreateDirectory(dumpDir);
        foreach (string old in Directory.EnumerateFiles(dumpDir))
        {
            string ext = Path.GetExtension(old);
            if (ext.Equals(".dxbc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
                File.Delete(old);
        }

        var worldEntries = database.AssetsOfType(XAssetType.GfxWorld)
            .Where(e => !database.IsDefault(XAssetType.GfxWorld, e.Name))
            .ToArray();
        if (worldEntries.Length != 1)
            throw new InvalidDataException($"Expected 1 non-default GfxWorld for '{mapName}', found {worldEntries.Length}.");
        uint gfxWorld = worldEntries[0].Header;
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint draw = gfxWorld + L.GfxWorld.draw;
        uint sunPrimaryLightIndex = M.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);

        var materialCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMaterial(uint ptr)
        {
            if (!materialCache.TryGetValue(ptr, out var mat))
                materialCache[ptr] = mat = assets.MaterialAt(ptr);
            return mat;
        }

        // ---- 1. Walk actual drawn non-sky BSP surfaces ----
        uint models = M.U32(gfxWorld + L.GfxWorld.models);
        if (models == 0 || M.I32(gfxWorld + L.GfxWorld.modelCount) < 1)
            throw new InvalidDataException("GfxWorld has no world brush model.");
        uint worldSurfaceCount = M.U32(models + L.GfxBrushModel.surfaceCount);
        uint surfaces = M.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);

        uint litBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin);
        uint litEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd);
        uint litTransBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin);
        uint litTransEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd);
        uint emOpaqueBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsBegin);
        uint emOpaqueEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsEnd);
        uint emTransBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsBegin);
        uint emTransEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsEnd);

        int bspOutsideRanges = 0, bspSkippedNoDraw = 0, bspSkippedSky = 0, bspSkippedEmptyTris = 0;
        int bspDrawnCount = 0, bspSkippedWithoutLitCount = 0;
        var bspDrawnByRange = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var bspDrawnByCameraRegion = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var bspDrawnByTech = new SortedDictionary<int, int>();
        var skippedWithoutLit = new SortedDictionary<string, (string Kind, int Count, string TechniquesPresent, string CameraRegion, byte SortKey)>(StringComparer.Ordinal);

        // Drawn invocations: (MaterialPtr, Technique, IsBsp, LightmapIndex, ProbeIndex)
        var drawnInvocations = new List<(uint MatPtr, T6UiMaterial Mat, int Tech, bool IsBsp, byte LightmapIndex, byte ProbeIndex)>();
        var bspLightmappedWith31 = new List<string>();
        int bspCustomFlag2Count = 0, bspCustomFlag2WithLightmap31Count = 0;

        for (uint s = 0; s < worldSurfaceCount; ++s)
        {
            string? rangeName =
                (s >= litBegin && s < litEnd) ? "litSurfs" :
                (s >= litTransBegin && s < litTransEnd) ? "litTransSurfs" :
                (s >= emOpaqueBegin && s < emOpaqueEnd) ? "emissiveOpaqueSurfs" :
                (s >= emTransBegin && s < emTransEnd) ? "emissiveTransSurfs" : null;
            if (rangeName is null)
            {
                ++bspOutsideRanges;
                continue;
            }
            uint surf = surfaces + s * L.GfxSurface.Size;
            byte flags = M.U8(surf + L.GfxSurface.flags);
            if ((flags & 0x8) != 0) { ++bspSkippedNoDraw; continue; }
            if ((flags & 0x4) != 0) { ++bspSkippedSky; continue; }
            ushort triCount = M.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount);
            if (triCount == 0) { ++bspSkippedEmptyTris; continue; }

            uint matPtr = M.U32(surf + L.GfxSurface.material);
            var mat = GetMaterial(matPtr);
            byte primaryLight = M.U8(surf + L.GfxSurface.primaryLightIndex);
            byte lmapIdx = M.U8(surf + L.GfxSurface.lightmapIndex);
            byte probeIdx = M.U8(surf + L.GfxSurface.reflectionProbeIndex);

            bool isLitRange = rangeName is "litSurfs" or "litTransSurfs";
            int tech = !isLitRange ? -1
                     : (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                     : mat.HasTechnique(4) ? 4 : -1;
            if (tech < 0)
            {
                ++bspSkippedWithoutLitCount;
                RecordSkippedWithoutLit(skippedWithoutLit, mat, $"bsp:{rangeName}");
                continue;
            }

            ++bspDrawnCount;
            bspDrawnByRange[rangeName] = bspDrawnByRange.GetValueOrDefault(rangeName) + 1;
            string camReg = FormatCameraRegion(mat.CameraRegion);
            bspDrawnByCameraRegion[camReg] = bspDrawnByCameraRegion.GetValueOrDefault(camReg) + 1;
            bspDrawnByTech[tech] = bspDrawnByTech.GetValueOrDefault(tech) + 1;
            drawnInvocations.Add((matPtr, mat, tech, true, lmapIdx, probeIdx));

            var techObj = mat.Technique(tech)!;
            foreach (var pass in techObj.Passes)
            {
                if ((pass.CustomSamplerFlags & 2) != 0)
                {
                    ++bspCustomFlag2Count;
                    if (lmapIdx == 31)
                    {
                        ++bspCustomFlag2WithLightmap31Count;
                        if (bspLightmappedWith31.Count < 32)
                            bspLightmappedWith31.Add($"surf={s} mat={mat.Name} tech={tech} pass={pass.Index}");
                    }
                }
            }
        }

        // ---- 2. Walk actual static-model placements (LOD 0) ----
        uint smodelCount = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);

        int staticSkippedCull = 0, staticWithoutDrawableLod0 = 0;
        int staticDrawnPlacements = 0, staticDrawnDefaultVoidPlacements = 0;
        int staticDrawnSectionPlacements = 0, staticSectionsSkippedCameraRegion10 = 0;
        int staticSectionsSkippedQuantizedOrEmpty = 0, staticSkippedWithoutLitCount = 0;
        int staticCustomFlag2SectionCount = 0;
        var staticDrawnByTech = new SortedDictionary<int, int>();

        var modelLod0Cache = new Dictionary<uint, (string Name, bool IsDefault, float LodCullOut, List<(uint MatPtr, T6UiMaterial Mat)> DrawableSections, int SkippedCam10, int SkippedQuantOrEmpty)>();

        for (uint i = 0; i < smodelCount; ++i)
        {
            uint inst = smodelDrawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint model = M.U32(inst + L.GfxStaticModelDrawInst.model);
            if (model == 0)
                throw new InvalidDataException($"static model {i} has null XModel");

            if (!modelLod0Cache.TryGetValue(model, out var mInfo))
            {
                string modelName = M.CString(M.U32(model + L.XModel.name));
                bool isDefault = database.IsDefault(XAssetType.XModel, modelName);
                int numLods = Math.Clamp((int)M.I16(model + L.XModel.numLods), 0, 4);
                var authoredDists = new float[numLods];
                for (int lv = 0; lv < numLods; ++lv)
                    authoredDists[lv] = M.F32(model + L.XModel.lodInfo + (uint)lv * L.XModelLodInfo.Size + L.XModelLodInfo.dist);
                float lodCullOut = T6WorldGeometry.LodCullOutDistance(authoredDists);

                uint lod0 = model + L.XModel.lodInfo;
                int numSurfs = M.U16(lod0 + L.XModelLodInfo.numsurfs);
                int surfIndex = M.U16(lod0 + L.XModelLodInfo.surfIndex);
                uint xsurfs = M.U32(model + L.XModel.surfs);
                uint matHandles = M.U32(model + L.XModel.materialHandles);

                var sections = new List<(uint MatPtr, T6UiMaterial Mat)>();
                int skCam10 = 0, skQuant = 0;
                if (numSurfs > 0 && xsurfs != 0 && matHandles != 0)
                {
                    for (int k = 0; k < numSurfs; ++k)
                    {
                        uint mPtr = M.U32(matHandles + (uint)(surfIndex + k) * 4);
                        if (mPtr == 0) continue;
                        if (M.U8(mPtr + L.Material.cameraRegion) == 10) { ++skCam10; continue; }
                        uint xs = xsurfs + (uint)(surfIndex + k) * L.XSurface.Size;
                        if ((M.U16(xs + L.XSurface.flags) & 1) != 0 ||
                            M.U32(xs + L.XSurface.verts0) == 0 ||
                            M.U32(xs + L.XSurface.triIndices) == 0 ||
                            M.U16(xs + L.XSurface.triCount) == 0)
                        {
                            ++skQuant;
                            continue;
                        }
                        sections.Add((mPtr, GetMaterial(mPtr)));
                    }
                }
                mInfo = (modelName, isDefault, lodCullOut, sections, skCam10, skQuant);
                modelLod0Cache[model] = mInfo;
            }

            if (mInfo.DrawableSections.Count == 0)
            {
                ++staticWithoutDrawableLod0;
                staticSectionsSkippedCameraRegion10 += mInfo.SkippedCam10;
                staticSectionsSkippedQuantizedOrEmpty += mInfo.SkippedQuantOrEmpty;
                continue;
            }

            float cullDist = M.F32(inst + L.GfxStaticModelDrawInst.cullDist);
            float scale = M.F32(inst + L.GfxStaticModelDrawInst.placement + L.GfxPackedPlacement.scale);
            float publishedCull = T6WorldGeometry.RetailCullDistance(cullDist, mInfo.LodCullOut, scale);
            if (publishedCull <= 0f)
            {
                ++staticSkippedCull;
                continue;
            }

            staticSectionsSkippedCameraRegion10 += mInfo.SkippedCam10;
            staticSectionsSkippedQuantizedOrEmpty += mInfo.SkippedQuantOrEmpty;

            byte primaryLight = M.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            byte probeIdx = M.U8(inst + L.GfxStaticModelDrawInst.reflectionProbeIndex);
            bool anyLitSection = false;
            foreach (var (mPtr, mat) in mInfo.DrawableSections)
            {
                int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                         : mat.HasTechnique(4) ? 4 : -1;
                if (tech < 0)
                {
                    ++staticSkippedWithoutLitCount;
                    RecordSkippedWithoutLit(skippedWithoutLit, mat, "staticModelLod0");
                    continue;
                }
                anyLitSection = true;
                ++staticDrawnSectionPlacements;
                staticDrawnByTech[tech] = staticDrawnByTech.GetValueOrDefault(tech) + 1;
                drawnInvocations.Add((mPtr, mat, tech, false, 31, probeIdx));
                foreach (var pass in mat.Technique(tech)!.Passes)
                {
                    if ((pass.CustomSamplerFlags & 2) != 0)
                        ++staticCustomFlag2SectionCount;
                }
            }
            if (anyLitSection)
            {
                ++staticDrawnPlacements;
                if (mInfo.IsDefault)
                    ++staticDrawnDefaultVoidPlacements;
            }
        }

        // ---- 3. Export clean drawn-only corpus & analyze unique drawn passes ----
        var drawnTechniquesByMat = new Dictionary<uint, SortedSet<int>>();
        var matUsedOnBsp = new HashSet<uint>();
        var matUsedOnStatic = new HashSet<uint>();
        foreach (var inv in drawnInvocations)
        {
            if (!drawnTechniquesByMat.TryGetValue(inv.MatPtr, out var set))
                drawnTechniquesByMat[inv.MatPtr] = set = [];
            set.Add(inv.Tech);
            if (inv.IsBsp) matUsedOnBsp.Add(inv.MatPtr);
            else matUsedOnStatic.Add(inv.MatPtr);
        }

        var vsShaCache = new Dictionary<string, (byte[] Bytes, string Sha256)>(StringComparer.Ordinal);
        var psShaCache = new Dictionary<string, (byte[] Bytes, string Sha256)>(StringComparer.Ordinal);
        var uniqueVsShas = new HashSet<string>(StringComparer.Ordinal);
        var uniquePsShas = new HashSet<string>(StringComparer.Ordinal);
        var uniqueShaderPairs = new HashSet<(string VsSha, string PsSha)>();

        // Unique PSO keys & (materialPass, technique, lightmap, probe) tuples across drawn invocations
        var uniquePsoKeys = new HashSet<(string VsSha, string PsSha, string DeclSig, byte MeshVertDeclType, uint LoadBits0, uint LoadBits1, byte CustomSamplerFlags)>();
        var uniqueMatPassTuples = new HashSet<(string MatName, int Tech, int PassIdx, byte LightmapIdx, byte ProbeIdx)>();
        var uniquePsoEnvTuples = new HashSet<(string VsSha, string PsSha, string DeclSig, byte MeshVertDeclType, uint LoadBits0, uint LoadBits1, byte CustomSamplerFlags, byte LightmapIdx, byte ProbeIdx)>();

        // SortKey, CameraRegion, and PolyOffset histograms
        var sortKeyByBucketUniquePass = NewNestedCountMap();
        var sortKeyByBucketDrawnInstance = NewNestedCountMap();
        var cameraRegionByBucketUniquePass = NewNestedCountMap();
        var polyOffsetByBucketUniquePass = NewNestedCountMap();
        var polyOffsetByBucketDrawnInstance = NewNestedCountMap();

        // Distinct material images referenced by MaterialPixelSampler on drawn M1 passes (and all textures on drawn materials)
        var drawnPassSamplerImages = new Dictionary<uint, T6ImageInfo>();
        var allDrawnMaterialTableImages = new Dictionary<uint, T6ImageInfo>();

        // Code constant usage tracking
        var usedCodeConsts = new SortedDictionary<int, UsedCodeConstRecord>();
        var passArgCodeConsts = new SortedDictionary<int, HashSet<string>>();
        var unwrittenUsedVarErrors = new List<string>();

        // Vertex decl / ISGN audit
        int nullVertexDeclPasses = 0, invalidStream0xFFPasses = 0, optionalStream0xFEPasses = 0, hasOptionalSourceFlagPasses = 0;
        int unmatchedVsIsgnInputPasses = 0, staticMaterialType3Passes = 0;
        var unmatchedVsIsgnDetails = new List<string>();
        var invalidStreamDetails = new List<string>();
        var uniqueVertTriples = new HashSet<(byte VertDeclType, string RoutingSig, string VsIsgnSig)>();

        // Resource & output checks
        var modelLightingRdefDims = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var filter5Passes = new List<object>();
        var svDepthPasses = new List<string>();
        int o0RgbDirectSatPasses = 0, o0RgbTempSatPasses = 0, o0RgbUnclampedPasses = 0;
        int o0AlphaDirectSatPasses = 0, o0AlphaTempSatPasses = 0, o0AlphaUnclampedPasses = 0;
        var o0RgbFinalOpCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var o0AlphaFinalOpCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);

        int exportedMaterials = 0, exportedPasses = 0;
        var passMetaCache = new Dictionary<(uint MatPtr, int Tech, int PassIdx), (string VsSha, string PsSha, string DeclSig, T6MaterialPass Pass)>();

        foreach (var (matPtr, techSet) in drawnTechniquesByMat.OrderBy(kv => GetMaterial(kv.Key).Name, StringComparer.Ordinal))
        {
            var material = GetMaterial(matPtr);
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material.Name)))[..16];
            var techniqueRecords = new List<object>();

            foreach (var t in material.Textures)
            {
                if (material.ImageInfo(t) is { } tInfo)
                    allDrawnMaterialTableImages.TryAdd(t.Image, tInfo);
            }

            foreach (int technique in techSet)
            {
                var tech = material.Technique(technique)
                    ?? throw new InvalidDataException($"Material '{material.Name}' missing technique {technique}.");
                var passesJson = new List<object>(tech.Passes.Count);

                foreach (var pass in tech.Passes)
                {
                    if (!vsShaCache.TryGetValue(pass.VertexShader, out var vsEntry))
                    {
                        byte[] vb = material.VertexShaderProgram(technique, pass.Index)
                            ?? throw new InvalidDataException($"Missing VS on '{material.Name}' t{technique} p{pass.Index}");
                        vsEntry = (vb, Convert.ToHexString(SHA256.HashData(vb)));
                        vsShaCache[pass.VertexShader] = vsEntry;
                    }
                    if (!psShaCache.TryGetValue(pass.PixelShader, out var psEntry))
                    {
                        byte[] pb = material.PixelShaderProgram(technique, pass.Index)
                            ?? throw new InvalidDataException($"Missing PS on '{material.Name}' t{technique} p{pass.Index}");
                        psEntry = (pb, Convert.ToHexString(SHA256.HashData(pb)));
                        psShaCache[pass.PixelShader] = psEntry;
                    }

                    uniqueVsShas.Add(vsEntry.Sha256);
                    uniquePsShas.Add(psEntry.Sha256);
                    uniqueShaderPairs.Add((vsEntry.Sha256, psEntry.Sha256));

                    string stem = $"{key}.t{technique}.{pass.Index}";
                    File.WriteAllBytes(Path.Combine(dumpDir, stem + ".vs.dxbc"), vsEntry.Bytes);
                    File.WriteAllBytes(Path.Combine(dumpDir, stem + ".ps.dxbc"), psEntry.Bytes);

                    string declSig = pass.VertexDecl is { } vd
                        ? $"s={vd.StreamCount}:opt={vd.HasOptionalSource}:" + string.Join(",", vd.Routing.Select(r => $"{r.Source}>{r.Dest}"))
                        : "null";
                    passMetaCache[(matPtr, technique, pass.Index)] = (vsEntry.Sha256, psEntry.Sha256, declSig, pass);

                    // Classify pass state bucket
                    string bucket = StateBucketName(pass.LoadBits0, pass.LoadBits1);
                    IncrementNested(sortKeyByBucketUniquePass, bucket, $"sortKey={material.SortKey:D2}");
                    IncrementNested(cameraRegionByBucketUniquePass, bucket, FormatCameraRegion(material.CameraRegion));
                    uint polyOffset = (pass.LoadBits1 >> 4) & 3;
                    IncrementNested(polyOffsetByBucketUniquePass, bucket, $"polyOffset={polyOffset}");

                    // Material textures actually bound by MaterialPixelSampler on this drawn pass
                    foreach (var ms in pass.MaterialSamplers)
                    {
                        if (ms.Texture is { Image: not 0 } tex && material.ImageInfo(tex) is { } imgInfo)
                            drawnPassSamplerImages.TryAdd(tex.Image, imgInfo);
                    }

                    // Parse RDEF, ISGN, OSGN, and PS bytecode
                    var vsRdef = ParseDxbcRdef(vsEntry.Bytes);
                    var psRdef = ParseDxbcRdef(psEntry.Bytes);
                    AuditUsedCodeConstants(material.Name, technique, pass, vsRdef, psRdef, usedCodeConsts, passArgCodeConsts, unwrittenUsedVarErrors);

                    var vsIsgn = ParseDxbcSignature(vsEntry.Bytes, "ISGN");
                    var psOsgn = ParseDxbcSignature(psEntry.Bytes, "OSGN");
                    var psOps = AnalyzePixelBytecode(psEntry.Bytes);

                    // Vertex decl audit across the geometry domains this material is actually drawn on
                    if (pass.VertexDecl is null)
                    {
                        ++nullVertexDeclPasses;
                    }
                    else
                    {
                        if (pass.VertexDecl.HasOptionalSource != 0)
                            ++hasOptionalSourceFlagPasses;

                        var vertTypesToCheck = new List<(byte DeclType, string Domain)>(2);
                        if (matUsedOnBsp.Contains(matPtr))
                            vertTypesToCheck.Add(((byte)(4 + material.WorldVertFormat), "BSP"));
                        if (matUsedOnStatic.Contains(matPtr))
                        {
                            if (pass.MaterialType == 3) ++staticMaterialType3Passes;
                            vertTypesToCheck.Add((pass.MaterialType == 3 ? (byte)2 : (byte)1, "StaticModel"));
                        }

                        string vsIsgnSig = string.Join(",", vsIsgn.Where(s => s.SystemValue == 0).Select(s => $"{s.Semantic}{s.Index}"));
                        foreach (var (vType, domain) in vertTypesToCheck)
                        {
                            uniqueVertTriples.Add((vType, declSig, vsIsgnSig));
                            var routedSemantics = new HashSet<(string Semantic, uint Index)>();
                            bool has0xFF = false, has0xFE = false;
                            foreach (var (src, dst) in pass.VertexDecl.Routing)
                            {
                                if (src >= 11 || dst >= 20)
                                {
                                    has0xFF = true;
                                    continue;
                                }
                                var srcInfo = StreamSourceInfo[vType][src];
                                if (srcInfo.Stream == 0xff) has0xFF = true;
                                else if (srcInfo.Stream == 0xfe) has0xFE = true;
                                else routedSemantics.Add((StreamDestInfo[dst].Semantic, StreamDestInfo[dst].Index));
                            }
                            if (has0xFF)
                            {
                                ++invalidStream0xFFPasses;
                                if (invalidStreamDetails.Count < 32)
                                    invalidStreamDetails.Add($"{domain} {material.Name} t{technique} p{pass.Index} vType={vType} vs={pass.VertexShader}");
                            }
                            if (has0xFE)
                                ++optionalStream0xFEPasses;

                            var missingInputs = vsIsgn
                                .Where(s => s.SystemValue == 0 && !routedSemantics.Contains((s.Semantic, s.Index)))
                                .Select(s => $"{s.Semantic}{s.Index}")
                                .ToArray();
                            if (missingInputs.Length > 0)
                            {
                                ++unmatchedVsIsgnInputPasses;
                                if (unmatchedVsIsgnDetails.Count < 32)
                                    unmatchedVsIsgnDetails.Add($"{domain} {material.Name} t{technique} p{pass.Index} vType={vType}: missing [{string.Join(",", missingInputs)}]");
                            }
                        }
                    }

                    // $model_lighting (code sampler 3) RDEF resource dimension
                    foreach (var dyn in pass.DynamicArguments.Concat(pass.StableArguments))
                    {
                        if (dyn.Type == T6MaterialArgumentType.CodePixelSampler && dyn.Value == 3)
                        {
                            byte texSlot = dyn.TextureIndex;
                            var texBind = psRdef.Bindings.FirstOrDefault(b => b.Type == 2 && b.BindPoint == texSlot);
                            string dimLabel = texBind is null ? "UnboundInRdef" : RdefDimensionName(texBind.Dimension);
                            modelLightingRdefDims[dimLabel] = modelLightingRdefDims.GetValueOrDefault(dimLabel) + 1;
                        }
                    }

                    // Sampler filter 5 (comparison filter, e.g. 0x65=101, 0x95=149) check
                    foreach (var arg in pass.DynamicArguments.Concat(pass.StableArguments))
                    {
                        byte? sampState = arg.Type switch
                        {
                            T6MaterialArgumentType.MaterialPixelSampler when arg.Texture is { } tx => tx.SamplerState,
                            T6MaterialArgumentType.CodePixelSampler => CodeImageSamplerState((int)arg.Value),
                            _ => null,
                        };
                        if (sampState is { } ss && (ss & 7) == 5)
                        {
                            byte sampSlot = arg.SamplerIndex;
                            var rdefSamp = psRdef.Bindings.FirstOrDefault(b => b.Type == 3 && b.BindPoint == sampSlot);
                            filter5Passes.Add(new
                            {
                                Material = material.Name,
                                Technique = technique,
                                Pass = pass.Index,
                                ArgumentType = arg.Type.ToString(),
                                SamplerSlot = sampSlot,
                                SamplerState = ss,
                                RdefComparisonFlag = rdefSamp is not null && (rdefSamp.Flags & 2) != 0,
                                PsUsesSampleC = psOps.HasSampleC,
                                PsUsesRegularSample = psOps.HasRegularSample,
                            });
                        }
                    }

                    // SV_Depth check
                    if (psOps.WritesOutputDepth || psOsgn.Any(o => o.SystemValue == 65 ||
                        o.Semantic.Equals("SV_Depth", StringComparison.OrdinalIgnoreCase) ||
                        o.Semantic.Equals("DEPTH", StringComparison.OrdinalIgnoreCase)))
                    {
                        svDepthPasses.Add($"{material.Name} t{technique} p{pass.Index} ({pass.PixelShader})");
                    }

                    // PS o0.rgb & o0.a saturate check
                    if (psOps.O0RgbDirectSat) ++o0RgbDirectSatPasses;
                    else if (psOps.O0RgbTempSat) ++o0RgbTempSatPasses;
                    else ++o0RgbUnclampedPasses;
                    o0RgbFinalOpCounts[psOps.O0RgbFinalOp] = o0RgbFinalOpCounts.GetValueOrDefault(psOps.O0RgbFinalOp) + 1;

                    if (psOps.O0AlphaDirectSat) ++o0AlphaDirectSatPasses;
                    else if (psOps.O0AlphaTempSat) ++o0AlphaTempSatPasses;
                    else ++o0AlphaUnclampedPasses;
                    o0AlphaFinalOpCounts[psOps.O0AlphaFinalOp] = o0AlphaFinalOpCounts.GetValueOrDefault(psOps.O0AlphaFinalOp) + 1;

                    var rawArgs = material.RawArguments(technique, pass.Index)!;
                    passesJson.Add(new
                    {
                        pass.Index,
                        pass.VertexShader,
                        pass.PixelShader,
                        pass.LoadBits0,
                        pass.LoadBits1,
                        pass.PerPrimArgCount,
                        pass.PerObjArgCount,
                        pass.StableArgCount,
                        pass.CustomSamplerFlags,
                        pass.PrecompiledIndex,
                        pass.MaterialType,
                        VertexDecl = pass.VertexDecl is null ? null : new
                        {
                            pass.VertexDecl.StreamCount,
                            pass.VertexDecl.HasOptionalSource,
                            Routing = pass.VertexDecl.Routing.Select(r => new { r.Source, r.Dest }),
                        },
                        VertexFile = stem + ".vs.dxbc",
                        PixelFile = stem + ".ps.dxbc",
                        VertexSha256 = vsEntry.Sha256,
                        PixelSha256 = psEntry.Sha256,
                        Arguments = rawArgs.Select(a => new
                        {
                            Type = a.Type.ToString(),
                            a.Location,
                            a.Size,
                            a.Buffer,
                            a.Value,
                            a.Literal,
                        }),
                    });
                    ++exportedPasses;
                }

                techniqueRecords.Add(new { Technique = technique, tech.Name, tech.Flags, Passes = passesJson });
            }

            File.WriteAllText(Path.Combine(dumpDir, key + ".json"), JsonSerializer.Serialize(new
            {
                Map = mapName,
                Mode = profile.Mode.ToString(),
                Purpose = "world-techniques-drawn",
                GameplayStarted = false,
                material.Name,
                material.TechniqueSetName,
                material.SortKey,
                material.CameraRegion,
                WorldVertFormat = material.WorldVertFormat,
                Textures = material.Textures.Select(t => new
                {
                    t.Index,
                    t.NameHash,
                    t.SamplerState,
                    t.Semantic,
                    t.ImageName,
                    Image = material.ImageInfo(t),
                }),
                Constants = material.Constants,
                Techniques = techniqueRecords,
            }, new JsonSerializerOptions { WriteIndented = true }));
            ++exportedMaterials;
        }

        // Accumulate per-invocation PSO keys, tuples, and instance histograms
        int totalDrawnPassInvocations = 0;
        foreach (var inv in drawnInvocations)
        {
            var techObj = inv.Mat.Technique(inv.Tech)!;
            foreach (var pass in techObj.Passes)
            {
                ++totalDrawnPassInvocations;
                var meta = passMetaCache[(inv.MatPtr, inv.Tech, pass.Index)];
                byte meshVertDeclType = inv.IsBsp
                    ? (byte)(4 + inv.Mat.WorldVertFormat)
                    : (pass.MaterialType == 3 ? (byte)2 : (byte)1);
                byte effectiveLmap = (pass.CustomSamplerFlags & 2) != 0 ? inv.LightmapIndex : (byte)255;
                byte effectiveProbe = (pass.CustomSamplerFlags & 1) != 0 ? inv.ProbeIndex : (byte)255;

                uniquePsoKeys.Add((meta.VsSha, meta.PsSha, meta.DeclSig, meshVertDeclType, pass.LoadBits0, pass.LoadBits1, pass.CustomSamplerFlags));
                uniqueMatPassTuples.Add((inv.Mat.Name, inv.Tech, pass.Index, inv.LightmapIndex, inv.ProbeIndex));
                uniquePsoEnvTuples.Add((meta.VsSha, meta.PsSha, meta.DeclSig, meshVertDeclType, pass.LoadBits0, pass.LoadBits1, pass.CustomSamplerFlags, effectiveLmap, effectiveProbe));

                string bucket = StateBucketName(pass.LoadBits0, pass.LoadBits1);
                IncrementNested(sortKeyByBucketDrawnInstance, bucket, $"sortKey={inv.Mat.SortKey:D2}");
                IncrementNested(polyOffsetByBucketDrawnInstance, bucket, $"polyOffset={(pass.LoadBits1 >> 4) & 3}");
            }
        }

        // ---- 4. Exact CPU & GPU texture memory sizing ----
        var matTexByFormat = new SortedDictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
        long matTexTotalBytes = 0;
        int matTexMissingDefaultCount = 0;
        foreach (var (imgPtr, info) in drawnPassSamplerImages)
        {
            long bytes = MeasureAuthoredImageBytes(database, imageSource, info, out bool missingDefault);
            if (missingDefault) { ++matTexMissingDefaultCount; continue; }
            matTexTotalBytes += bytes;
            string fmtKey = $"{DxgiName(info.Format)} {MapTypeName(info.MapType)}";
            var prev = matTexByFormat.GetValueOrDefault(fmtKey);
            matTexByFormat[fmtKey] = (prev.Count + 1, prev.Bytes + bytes);
        }

        long allMatTableTotalBytes = 0;
        foreach (var (_, info) in allDrawnMaterialTableImages)
            allMatTableTotalBytes += MeasureAuthoredImageBytes(database, imageSource, info, out _);

        var distinctLmapSecondaries = new Dictionary<uint, (T6ImageInfo Info, long Bytes)>();
        var distinctLmapPrimaries = new Dictionary<uint, (T6ImageInfo Info, long Bytes)>();
        int lmapArrayCount = M.I32(draw + L.GfxWorldDraw.lightmapCount);
        uint lmapsPtr = M.U32(draw + L.GfxWorldDraw.field4_0x10 + L.GfxWorldDraw_u_16.lightmaps);
        if (lmapArrayCount > 0 && lmapsPtr != 0)
        {
            for (int i = 0; i < lmapArrayCount; ++i)
            {
                uint sec = M.U32(lmapsPtr + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.secondary);
                if (sec != 0 && !distinctLmapSecondaries.ContainsKey(sec) && assets.ImageInfo(sec) is { } sInfo)
                    distinctLmapSecondaries[sec] = (sInfo, MeasureAuthoredImageBytes(database, imageSource, sInfo, out _));
                uint pri = M.U32(lmapsPtr + (uint)i * L.GfxLightmapArray.Size + L.GfxLightmapArray.primary);
                if (pri != 0 && !distinctLmapPrimaries.ContainsKey(pri) && assets.ImageInfo(pri) is { } pInfo)
                    distinctLmapPrimaries[pri] = (pInfo, MeasureAuthoredImageBytes(database, imageSource, pInfo, out _));
            }
        }
        long lmapSecondaryBytes = distinctLmapSecondaries.Values.Sum(x => x.Bytes);
        long lmapPrimaryBytes = distinctLmapPrimaries.Values.Sum(x => x.Bytes);

        var distinctProbes = new Dictionary<uint, (T6ImageInfo Info, long Bytes)>();
        int probeCount = M.I32(draw + L.GfxWorldDraw.reflectionProbeCount);
        uint probesPtr = M.U32(draw + L.GfxWorldDraw.field1_0x4);
        if (probeCount > 0 && probesPtr != 0)
        {
            for (int i = 0; i < probeCount; ++i)
            {
                uint rImg = M.U32(probesPtr + (uint)i * L.GfxReflectionProbe.Size + L.GfxReflectionProbe.reflectionImage);
                if (rImg != 0 && !distinctProbes.ContainsKey(rImg) && assets.ImageInfo(rImg) is { } rInfo)
                    distinctProbes[rImg] = (rInfo, MeasureAuthoredImageBytes(database, imageSource, rInfo, out _));
            }
        }
        long probeTotalBytes = distinctProbes.Values.Sum(x => x.Bytes);

        // $model_lighting: 512 x 256 x 4 R8G8B8A8_UNORM 3D volume (r_gpu_init.cpp:270-277, gfx_d3d_r_model_lighting.cpp:292)
        const long modelLightingBytes = 512L * 256L * 4L * 4L;

        long builtinCodeImageBytes = 0;
        foreach (string builtinName in new[] { "$white", "$black", "$identitynormalmap" })
        {
            if (database.Find(XAssetType.Image, builtinName) is { } bEntry && assets.ImageInfo(bEntry.Header) is { } bInfo)
                builtinCodeImageBytes += MeasureAuthoredImageBytes(database, imageSource, bInfo, out _);
        }

        long totalDeduplicatedM1TextureBytes = matTexTotalBytes + lmapSecondaryBytes + probeTotalBytes + modelLightingBytes + builtinCodeImageBytes;
        const long defaultCaptureBudgetBytes = 128L * 1024L * 1024L;

        // Format code-constant audit output
        var usedCodeConstsFormatted = usedCodeConsts.ToDictionary(
            kv => $"{kv.Key:D3}_{CodeConstantName(kv.Key)}",
            kv => new
            {
                Code = kv.Key,
                Name = CodeConstantName(kv.Key),
                PassCount = kv.Value.PassCount,
                Stages = kv.Value.Stages.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                Sources = kv.Value.Sources.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                RdefVariables = kv.Value.RdefVars.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            });
        var passArgUnusedInRdef = passArgCodeConsts
            .Where(kv => !usedCodeConsts.ContainsKey(kv.Key))
            .ToDictionary(
                kv => $"{kv.Key:D3}_{CodeConstantName(kv.Key)}",
                kv => kv.Value.OrderBy(s => s, StringComparer.Ordinal).ToArray());

        int[] spotlightCheckCodes =
        [
            17, 25, 40, 41, 42, 43, 47, 48, 49, 50, 51, 52, 58, 59, 62, 63,
            69, 70, 71, 72, 73, 74, 75, 76,
            90, 91, 92, 93, 94, 95, 96, 97, 98, 99, 100, 101, 102, 103, 104, 105,
            123, 124,
            125, 126, 127, 128, 129, 130, 131, 132, 133, 134, 135, 136, 137, 138, 139, 140, 141, 142, 143, 144, 145,
            151, 152, 153, 154, 157, 168, 169, 181, 185, 201,
            211, 212, 213, 214, 215, 216, 217, 218, 219, 220, 221, 222,
            223, 224, 225, 226, 227, 228, 229, 230, 231, 232, 233, 234, 235, 236, 237, 238, 239, 240, 241, 242,
        ];
        var spotlightCodeChecks = spotlightCheckCodes.ToDictionary(
            c => $"{c:D3}_{CodeConstantName(c)}",
            c => new
            {
                D3dSvfUsedPasses = usedCodeConsts.TryGetValue(c, out var rec) ? rec.PassCount : 0,
                InPassArguments = passArgCodeConsts.ContainsKey(c),
                RdefVariables = usedCodeConsts.TryGetValue(c, out var rec2) ? rec2.RdefVars.OrderBy(s => s, StringComparer.Ordinal).ToArray() : [],
            });

        var censusReport = new
        {
            Map = mapName,
            Mode = profile.Mode.ToString(),
            SunPrimaryLightIndex = sunPrimaryLightIndex,
            Counts = new
            {
                WorldBrushSurfaceTotal = worldSurfaceCount,
                BspOutsideDrawRanges = bspOutsideRanges,
                BspSkippedNoDraw = bspSkippedNoDraw,
                BspSkippedSky = bspSkippedSky,
                BspSkippedEmptyTris = bspSkippedEmptyTris,
                DrawnBspSurfaces = bspDrawnCount,
                DrawnBspByRange = bspDrawnByRange,
                DrawnBspByCameraRegion = bspDrawnByCameraRegion,
                DrawnBspByTechnique = bspDrawnByTech,
                BspSkippedWithoutLit = bspSkippedWithoutLitCount,

                StaticModelPlacementsTotal = smodelCount,
                StaticPlacementsSkippedCullNotPositive = staticSkippedCull,
                StaticPlacementsWithoutDrawableLod0 = staticWithoutDrawableLod0,
                StaticSectionsSkippedCameraRegion10 = staticSectionsSkippedCameraRegion10,
                StaticSectionsSkippedQuantizedOrEmpty = staticSectionsSkippedQuantizedOrEmpty,
                DrawnStaticModelPlacements = staticDrawnPlacements,
                DrawnStaticModelDefaultVoidPlacements = staticDrawnDefaultVoidPlacements,
                DrawnStaticSectionPlacements = staticDrawnSectionPlacements,
                DrawnStaticSectionsByTechnique = staticDrawnByTech,
                StaticSectionsSkippedWithoutLit = staticSkippedWithoutLitCount,

                TotalSkippedWithoutLit = bspSkippedWithoutLitCount + staticSkippedWithoutLitCount,
                SkippedWithoutLitMaterials = skippedWithoutLit.ToDictionary(
                    kv => kv.Key,
                    kv => new { kv.Value.Kind, kv.Value.Count, kv.Value.TechniquesPresent, kv.Value.CameraRegion, kv.Value.SortKey }),

                UniqueDrawnMaterials = exportedMaterials,
                UniqueDrawnMaterialsBspOnly = matUsedOnBsp.Except(matUsedOnStatic).Count(),
                UniqueDrawnMaterialsStaticOnly = matUsedOnStatic.Except(matUsedOnBsp).Count(),
                UniqueDrawnMaterialsShared = matUsedOnBsp.Intersect(matUsedOnStatic).Count(),
                UniqueDrawnMaterialTechniques = drawnTechniquesByMat.Values.Sum(s => s.Count),
                ExportedUniqueMaterialPasses = exportedPasses,
                TotalDrawnPassInvocations = totalDrawnPassInvocations,
                UniqueVertexShaders = uniqueVsShas.Count,
                UniquePixelShaders = uniquePsShas.Count,
                UniqueShaderPairs = uniqueShaderPairs.Count,
                UniquePsoKeys = uniquePsoKeys.Count,
                UniqueMaterialPassTechLightmapProbeTuples = uniqueMatPassTuples.Count,
                UniquePsoLightmapProbeTuples = uniquePsoEnvTuples.Count,
            },
            SortKeyAndPolyOffset = new
            {
                SortKeyByStateBucketUniquePasses = sortKeyByBucketUniquePass,
                SortKeyByStateBucketDrawnInstances = sortKeyByBucketDrawnInstance,
                CameraRegionByStateBucketUniquePasses = cameraRegionByBucketUniquePass,
                PolyOffsetByStateBucketUniquePasses = polyOffsetByBucketUniquePass,
                PolyOffsetByStateBucketDrawnInstances = polyOffsetByBucketDrawnInstance,
            },
            TextureMemorySizing = new
            {
                DistinctDrawnPassSamplerTexturesCount = drawnPassSamplerImages.Count,
                DistinctDrawnPassSamplerTexturesMissingDefault = matTexMissingDefaultCount,
                DistinctDrawnPassSamplerTexturesBytes = matTexTotalBytes,
                DistinctDrawnPassSamplerTexturesMiB = Math.Round(matTexTotalBytes / 1048576.0, 3),
                DistinctDrawnPassSamplerTexturesByFormat = matTexByFormat.ToDictionary(
                    kv => kv.Key,
                    kv => new { kv.Value.Count, kv.Value.Bytes, MiB = Math.Round(kv.Value.Bytes / 1048576.0, 3) }),
                AllDrawnMaterialTableTexturesCount = allDrawnMaterialTableImages.Count,
                AllDrawnMaterialTableTexturesBytes = allMatTableTotalBytes,
                WorldLightmapSecondariesCount = distinctLmapSecondaries.Count,
                WorldLightmapSecondariesBytes = lmapSecondaryBytes,
                WorldLightmapSecondariesMiB = Math.Round(lmapSecondaryBytes / 1048576.0, 3),
                WorldLightmapPrimariesCount = distinctLmapPrimaries.Count,
                WorldLightmapPrimariesBytes = lmapPrimaryBytes,
                WorldReflectionProbesCount = distinctProbes.Count,
                WorldReflectionProbesBytes = probeTotalBytes,
                WorldReflectionProbesMiB = Math.Round(probeTotalBytes / 1048576.0, 3),
                ModelLighting3DVolume = new { Width = 512, Height = 256, Depth = 4, Format = "R8G8B8A8_UNORM", Bytes = modelLightingBytes, MiB = 2.0 },
                BuiltinFallbackImagesBytes = builtinCodeImageBytes,
                TotalDeduplicatedM1GpuAndCpuBytes = totalDeduplicatedM1TextureBytes,
                TotalDeduplicatedM1GpuAndCpuMiB = Math.Round(totalDeduplicatedM1TextureBytes / 1048576.0, 3),
                CurrentEngineDefaultOwnerBudgetBytes = defaultCaptureBudgetBytes,
                CurrentEngineDefaultOwnerBudgetMiB = 128.0,
                Exceeds128MiBEvenOnceDeduplicated = totalDeduplicatedM1TextureBytes > defaultCaptureBudgetBytes,
            },
            CodeConstantsAudit = new
            {
                UnwrittenD3dSvfUsedVariableCount = unwrittenUsedVarErrors.Count,
                UnwrittenD3dSvfUsedVariables = unwrittenUsedVarErrors,
                D3dSvfUsedCodeConstantsCount = usedCodeConsts.Count,
                D3dSvfUsedCodeConstants = usedCodeConstsFormatted,
                PassArgumentCodeConstantsUnusedInRdef = passArgUnusedInRdef,
                SpotlightCodeChecks = spotlightCodeChecks,
            },
            VertexDeclarationAudit = new
            {
                UniqueVertDeclTypeRoutingIsgnTriples = uniqueVertTriples.Count,
                NullVertexDeclPasses = nullVertexDeclPasses,
                PassesWithHasOptionalSourceFlag = hasOptionalSourceFlagPasses,
                StaticModelMaterialType3LmapVcPasses = staticMaterialType3Passes,
                InvalidStream0xFFPasses = invalidStream0xFFPasses,
                InvalidStream0xFFDetails = invalidStreamDetails,
                OptionalStream0xFEPasses = optionalStream0xFEPasses,
                UnmatchedVsIsgnInputPasses = unmatchedVsIsgnInputPasses,
                UnmatchedVsIsgnInputDetails = unmatchedVsIsgnDetails,
            },
            ResourceAndOutputChecks = new
            {
                ModelLightingCodeSampler3RdefDimensions = modelLightingRdefDims,
                BspSurfacesWithCustomSamplerFlag2 = bspCustomFlag2Count,
                BspSurfacesWithCustomSamplerFlag2AndLightmap31 = bspCustomFlag2WithLightmap31Count,
                BspLightmap31Details = bspLightmappedWith31,
                StaticModelSectionsWithCustomSamplerFlag2 = staticCustomFlag2SectionCount,
                ComparisonFilter5SamplerPassCount = filter5Passes.Count,
                ComparisonFilter5SamplerPasses = filter5Passes,
                PixelShadersExportingSvDepthCount = svDepthPasses.Count,
                PixelShadersExportingSvDepth = svDepthPasses,
                PixelShaderO0OutputClamping = new
                {
                    TotalExportedPasses = exportedPasses,
                    O0RgbDirectSaturatePasses = o0RgbDirectSatPasses,
                    O0RgbTempPropagatedSaturatePasses = o0RgbTempSatPasses,
                    O0RgbUnclampedPasses = o0RgbUnclampedPasses,
                    O0RgbFinalOpcodes = o0RgbFinalOpCounts,
                    O0AlphaDirectSaturatePasses = o0AlphaDirectSatPasses,
                    O0AlphaTempPropagatedSaturatePasses = o0AlphaTempSatPasses,
                    O0AlphaUnclampedPasses = o0AlphaUnclampedPasses,
                    O0AlphaFinalOpcodes = o0AlphaFinalOpCounts,
                },
            },
        };

        string reportPath = Path.Combine(dumpDir, "world-census.json");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(censusReport, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(
            $"world-techniques {mapName}: bspDrawn={bspDrawnCount} staticPlacementsDrawn={staticDrawnPlacements} " +
            $"staticSectionsDrawn={staticDrawnSectionPlacements} skippedNoLit={bspSkippedWithoutLitCount + staticSkippedWithoutLitCount} " +
            $"materials={exportedMaterials} passes={exportedPasses} psoKeys={uniquePsoKeys.Count} " +
            $"tuples={uniqueMatPassTuples.Count} texMiB={totalDeduplicatedM1TextureBytes / 1048576.0:F2} " +
            $"usedCodeConsts={usedCodeConsts.Count} unmatchedIsgn={unmatchedVsIsgnInputPasses}");
        return unwrittenUsedVarErrors.Count == 0 ? 0 : 1;
    }

    sealed class UsedCodeConstRecord
    {
        public int PassCount;
        public readonly HashSet<string> Stages = new(StringComparer.Ordinal);
        public readonly HashSet<string> Sources = new(StringComparer.Ordinal);
        public readonly HashSet<string> RdefVars = new(StringComparer.Ordinal);
    }

    sealed record RdefVarInfo(string Name, int Offset, int Size, bool Used);
    sealed record RdefCbInfo(int Register, int DeclaredSize, List<RdefVarInfo> Vars);
    sealed record RdefBindInfo(string Name, uint Type, uint ReturnType, uint Dimension, uint BindPoint, uint BindCount, uint Flags);
    sealed record ParsedRdef(List<RdefCbInfo> Buffers, List<RdefBindInfo> Bindings);
    sealed record SigElem(string Semantic, uint Index, uint SystemValue, uint ComponentType, uint Register, byte Mask);
    sealed record PsBytecodeAnalysis(
        bool HasSampleC,
        bool HasRegularSample,
        bool WritesOutputDepth,
        bool O0RgbDirectSat,
        bool O0RgbTempSat,
        string O0RgbFinalOp,
        bool O0AlphaDirectSat,
        bool O0AlphaTempSat,
        string O0AlphaFinalOp);

    static void RecordSkippedWithoutLit(
        SortedDictionary<string, (string Kind, int Count, string TechniquesPresent, string CameraRegion, byte SortKey)> map,
        T6UiMaterial mat,
        string kind)
    {
        string key = $"{kind}:{mat.Name}";
        if (map.TryGetValue(key, out var prev))
        {
            map[key] = prev with { Count = prev.Count + 1 };
            return;
        }
        string techs = string.Join(",", Enumerable.Range(0, 36).Where(mat.HasTechnique));
        map[key] = (kind, 1, techs, FormatCameraRegion(mat.CameraRegion), mat.SortKey);
    }

    static string StateBucketName(uint loadBits0, uint loadBits1)
    {
        bool depthWrite = (loadBits1 & 1) != 0;
        bool blend = (loadBits0 & 0x700) != 0;
        return (depthWrite, blend) switch
        {
            (true, false) => "Opaque_DepthWrite1_Blend0",
            (true, true) => "Decal_DepthWrite1_Blend1",
            (false, true) => "TranslucentOrDecal_DepthWrite0_Blend1",
            (false, false) => "UnblendedNoDepthWrite_DepthWrite0_Blend0",
        };
    }

    static SortedDictionary<string, SortedDictionary<string, int>> NewNestedCountMap() =>
        new(StringComparer.Ordinal);

    static void IncrementNested(SortedDictionary<string, SortedDictionary<string, int>> outer, string k1, string k2)
    {
        if (!outer.TryGetValue(k1, out var inner))
            outer[k1] = inner = new SortedDictionary<string, int>(StringComparer.Ordinal);
        inner[k2] = inner.GetValueOrDefault(k2) + 1;
    }

    static string FormatCameraRegion(byte cr) => cr switch
    {
        0 => "0_LIT_OPAQUE",
        1 => "1_LIT_TRANS",
        2 => "2_LIT_QUASI_OPAQUE",
        3 => "3_EMISSIVE_OPAQUE",
        4 => "4_EMISSIVE_TRANS",
        5 => "5_EMISSIVE_FX",
        6 => "6_LIGHT_MAP_OPAQUE",
        7 => "7_DEPTH_HACK",
        8 => "8_UNUSED",
        9 => "9_SONAR",
        10 => "10_NONE",
        _ => $"{cr}_UNKNOWN",
    };

    static long MeasureAuthoredImageBytes(XAssetDatabase database, T6ImageSource imageSource, T6ImageInfo info, out bool missingDefault)
    {
        missingDefault = false;
        if (info.MapType is not (3 or 5))
            throw new InvalidDataException($"Unexpected drawn GfxImage '{info.Name}' mapType={info.MapType} (fmt={info.Format}).");
        var authored = imageSource.LoadAuthored(database, info.Name, info.MapType == 5);
        if (authored is null)
        {
            missingDefault = true;
            return 0;
        }
        return authored.SourceBytes;
    }

    static ReadOnlySpan<byte> FindDxbcChunk(ReadOnlySpan<byte> dxbc, ReadOnlySpan<byte> tag)
    {
        if (dxbc.Length < 32 || !dxbc[..4].SequenceEqual("DXBC"u8))
            return default;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(28, 4));
        for (int i = 0; i < count && 32 + i * 4 + 4 <= dxbc.Length; ++i)
        {
            int off = (int)BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(32 + i * 4, 4));
            if (off < 0 || off + 8 > dxbc.Length) continue;
            int sz = (int)BinaryPrimitives.ReadUInt32LittleEndian(dxbc.Slice(off + 4, 4));
            if (sz < 0 || off + 8 + sz > dxbc.Length) continue;
            if (dxbc.Slice(off, 4).SequenceEqual(tag))
                return dxbc.Slice(off + 8, sz);
        }
        return default;
    }

    static string ReadChunkCString(ReadOnlySpan<byte> chunk, uint offset)
    {
        if (offset >= chunk.Length) return "";
        var slice = chunk[(int)offset..];
        int nul = slice.IndexOf((byte)0);
        return Encoding.UTF8.GetString(nul < 0 ? slice : slice[..nul]);
    }

    static ParsedRdef ParseDxbcRdef(ReadOnlySpan<byte> dxbc)
    {
        var rdef = FindDxbcChunk(dxbc, "RDEF"u8);
        if (rdef.Length < 28)
            throw new InvalidDataException("Missing RDEF chunk.");
        uint cbCount = BinaryPrimitives.ReadUInt32LittleEndian(rdef[..4]);
        uint cbTable = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(4, 4));
        uint bindCount = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(8, 4));
        uint bindTable = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(12, 4));
        uint target = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(16, 4)) & 0xffffu;
        int varStride = target >= 0x500 ? 40 : 24;
        int bindStride = target >= 0x501 ? 40 : 32;

        var bindings = new List<RdefBindInfo>((int)bindCount);
        var cbRegByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < bindCount; ++i)
        {
            int b = (int)bindTable + i * bindStride;
            string name = ReadChunkCString(rdef, BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b, 4)));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b + 4, 4));
            uint retType = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b + 8, 4));
            uint dim = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b + 12, 4));
            uint point = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b + 20, 4));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b + 24, 4));
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(b + 28, 4));
            bindings.Add(new RdefBindInfo(name, type, retType, dim, point, count, flags));
            if (type == 0 && count == 1)
                cbRegByName[name] = (int)point;
        }

        var buffers = new List<RdefCbInfo>((int)cbCount);
        for (int i = 0; i < cbCount; ++i)
        {
            int c = (int)cbTable + i * 24;
            string cbName = ReadChunkCString(rdef, BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(c, 4)));
            if (!cbRegByName.TryGetValue(cbName, out int reg))
                continue;
            uint varCount = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(c + 4, 4));
            uint varTable = BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(c + 8, 4));
            int declSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(c + 12, 4));
            var vars = new List<RdefVarInfo>((int)varCount);
            for (int v = 0; v < varCount; ++v)
            {
                int ve = (int)varTable + v * varStride;
                string vName = ReadChunkCString(rdef, BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(ve, 4)));
                int vOff = (int)BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(ve + 4, 4));
                int vSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(ve + 8, 4));
                bool used = (BinaryPrimitives.ReadUInt32LittleEndian(rdef.Slice(ve + 12, 4)) & 2u) != 0;
                vars.Add(new RdefVarInfo(vName, vOff, vSize, used));
            }
            buffers.Add(new RdefCbInfo(reg, declSize, vars));
        }
        return new ParsedRdef(buffers, bindings);
    }

    static List<SigElem> ParseDxbcSignature(ReadOnlySpan<byte> dxbc, string tagStr)
    {
        Span<byte> tag = stackalloc byte[4];
        Encoding.ASCII.GetBytes(tagStr, tag);
        var chunk = FindDxbcChunk(dxbc, tag);
        var list = new List<SigElem>();
        if (chunk.Length < 8) return list;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(chunk[..4]);
        for (int i = 0; i < count; ++i)
        {
            int e = 8 + i * 24;
            if (e + 24 > chunk.Length) break;
            list.Add(new SigElem(
                ReadChunkCString(chunk, BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(e, 4))),
                BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(e + 4, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(e + 8, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(e + 12, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(e + 16, 4)),
                chunk[e + 20]));
        }
        return list;
    }

    static void AuditUsedCodeConstants(
        string matName,
        int technique,
        T6MaterialPass pass,
        ParsedRdef vsRdef,
        ParsedRdef psRdef,
        SortedDictionary<int, UsedCodeConstRecord> usedCodeConsts,
        SortedDictionary<int, HashSet<string>> passArgCodeConsts,
        List<string> unwrittenErrors)
    {
        for (int stageIdx = 0; stageIdx < 2; ++stageIdx)
        {
            string stageName = stageIdx == 0 ? "VS" : "PS";
            var rdef = stageIdx == 0 ? vsRdef : psRdef;

            // Record every pass-argument code constant for this stage even if the RDEF buffer wasn't bound or marked used
            foreach (var a in pass.DynamicArguments.Concat(pass.StableArguments))
            {
                bool stageMatch = stageIdx == 0
                    ? a.Type == T6MaterialArgumentType.CodeVertexConst
                    : a.Type == T6MaterialArgumentType.CodePixelConst;
                if (!stageMatch) continue;
                int code = (int)(a.Value & 0xffff);
                int firstRow = (int)((a.Value >> 16) & 0xff);
                int rowCount = (int)((a.Value >> 24) & 0xff);
                if (code < 211)
                {
                    for (int r = 0; r < rowCount; ++r)
                    {
                        int slot = code + firstRow + r;
                        if (!passArgCodeConsts.TryGetValue(slot, out var set))
                            passArgCodeConsts[slot] = set = new HashSet<string>(StringComparer.Ordinal);
                        set.Add($"{stageName}:b{a.Buffer}+{a.Location + r * 16}");
                    }
                }
                else
                {
                    if (!passArgCodeConsts.TryGetValue(code, out var set))
                        passArgCodeConsts[code] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add($"{stageName}:b{a.Buffer}+{a.Location}(first={firstRow},rows={rowCount})");
                }
            }

            var passUsedCodes = new Dictionary<int, (HashSet<string> Sources, HashSet<string> Vars)>();

            foreach (var cb in rdef.Buffers)
            {
                int bufSize = CBufferSizes[cb.Register];
                var byteWriterCode = new int[bufSize];
                var byteWriterSource = new string?[bufSize];
                Array.Fill(byteWriterCode, -2); // -2 = unwritten, -1 = non-code writer (material/literal/probeSH), >=0 = code constant

                foreach (var customMappings in new[] { VsCustomCodeMappings, PsCustomCodeMappings })
                {
                    foreach (var m in customMappings)
                    {
                        if (m.Buffer != cb.Register) continue;
                        for (int r = 0; r < m.RowCount; ++r)
                        {
                            int cIdx = m.CodeIndex + m.FirstRow + r;
                            for (int b = 0; b < 16; ++b)
                            {
                                byteWriterCode[m.DestOffset + r * 16 + b] = cIdx;
                                byteWriterSource[m.DestOffset + r * 16 + b] = "CustomMapping";
                            }
                        }
                    }
                }

                if (cb.Register == 3 && (pass.CustomSamplerFlags & 1) != 0)
                {
                    for (int b = 0x80; b < 0xb0; ++b)
                    {
                        byteWriterCode[b] = -1;
                        byteWriterSource[b] = "ReflectionProbeSideChannel";
                    }
                }

                foreach (var a in pass.DynamicArguments.Concat(pass.StableArguments))
                {
                    if (a.Buffer != cb.Register) continue;
                    bool belongs = stageIdx == 0
                        ? a.Type is T6MaterialArgumentType.MaterialVertexConst or T6MaterialArgumentType.LiteralVertexConst or T6MaterialArgumentType.CodeVertexConst
                        : a.Type is T6MaterialArgumentType.MaterialPixelConst or T6MaterialArgumentType.LiteralPixelConst or T6MaterialArgumentType.CodePixelConst;
                    if (!belongs) continue;

                    if (a.Type is T6MaterialArgumentType.CodeVertexConst or T6MaterialArgumentType.CodePixelConst)
                    {
                        int code = (int)(a.Value & 0xffff);
                        int firstRow = (int)((a.Value >> 16) & 0xff);
                        int rowCount = (int)((a.Value >> 24) & 0xff);
                        for (int r = 0; r < rowCount; ++r)
                        {
                            int cIdx = code < 211 ? code + firstRow + r : code;
                            for (int b = 0; b < 16; ++b)
                            {
                                byteWriterCode[a.Location + r * 16 + b] = cIdx;
                                byteWriterSource[a.Location + r * 16 + b] = "PassArgument";
                            }
                        }
                    }
                    else
                    {
                        for (int b = 0; b < a.Size; ++b)
                        {
                            byteWriterCode[a.Location + b] = -1;
                            byteWriterSource[a.Location + b] = "MaterialOrLiteral";
                        }
                    }
                }

                foreach (var v in cb.Vars)
                {
                    if (!v.Used) continue;
                    bool anyUnwritten = false;
                    for (int b = v.Offset; b < v.Offset + v.Size; ++b)
                    {
                        int writer = byteWriterCode[b];
                        if (writer == -2)
                        {
                            anyUnwritten = true;
                        }
                        else if (writer >= 0)
                        {
                            if (!passUsedCodes.TryGetValue(writer, out var entry))
                                passUsedCodes[writer] = entry = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                            entry.Sources.Add(byteWriterSource[b]!);
                            entry.Vars.Add($"{stageName}:b{cb.Register}.{v.Name}@{v.Offset}");
                        }
                    }
                    if (anyUnwritten && unwrittenErrors.Count < 32)
                        unwrittenErrors.Add($"{matName} t{technique} p{pass.Index} {stageName} b{cb.Register}.{v.Name}@{v.Offset}+{v.Size}");
                }
            }

            foreach (var (code, info) in passUsedCodes)
            {
                if (!usedCodeConsts.TryGetValue(code, out var rec))
                    usedCodeConsts[code] = rec = new UsedCodeConstRecord();
                if (!rec.Stages.Contains($"{matName}:{technique}:{pass.Index}"))
                {
                    // Count unique drawn passes where this code constant is D3D_SVF_USED (across either or both stages)
                }
                rec.Stages.Add(stageName);
                foreach (string src in info.Sources) rec.Sources.Add(src);
                foreach (string vr in info.Vars) rec.RdefVars.Add(vr);
            }
            // Mark per-pass count cleanly below by collecting stage union
            if (stageIdx == 0)
            {
                _scratchVsUsedCodes.Clear();
                foreach (int c in passUsedCodes.Keys) _scratchVsUsedCodes.Add(c);
            }
            else
            {
                foreach (int c in passUsedCodes.Keys) _scratchVsUsedCodes.Add(c);
                foreach (int c in _scratchVsUsedCodes)
                    usedCodeConsts[c].PassCount++;
            }
        }
    }
    static readonly HashSet<int> _scratchVsUsedCodes = [];

    static PsBytecodeAnalysis AnalyzePixelBytecode(ReadOnlySpan<byte> dxbc)
    {
        var code = FindDxbcChunk(dxbc, "SHDR"u8);
        if (code.IsEmpty) code = FindDxbcChunk(dxbc, "SHEX"u8);
        if (code.Length < 8)
            return new PsBytecodeAnalysis(false, false, false, false, false, "none", false, false, "none");

        int dwordCount = Math.Min(code.Length / 4, (int)BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(4, 4)));
        static uint ReadDw(ReadOnlySpan<byte> s, int idx) => BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(idx * 4, 4));

        bool hasSampleC = false, hasRegularSample = false, writesOutputDepth = false;
        bool o0RgbDirectSat = false, o0RgbTempSat = false;
        bool o0AlphaDirectSat = false, o0AlphaTempSat = false;
        string o0RgbFinalOp = "unwritten", o0AlphaFinalOp = "unwritten";
        var tempSat = new bool[64, 4];

        int pos = 2;
        while (pos < dwordCount)
        {
            uint token0 = ReadDw(code, pos);
            uint op = token0 & 0x7ffu;
            if (op == 53) // CustomData
            {
                int customLen = pos + 1 < dwordCount ? (int)ReadDw(code, pos + 1) : 2;
                pos += Math.Max(2, customLen);
                continue;
            }
            int len = (int)((token0 >> 24) & 0x7fu);
            if (len <= 0) { ++pos; continue; }
            int end = Math.Min(dwordCount, pos + len);
            bool sat = ((token0 >> 13) & 1u) != 0;

            if (op is 70 or 71 or 126 or 128 or 220 or 222 or 229 or 233) hasSampleC = true;
            else if (op is 69 or 72 or 73 or 74 or 109 or 127 or 219 or 221 or 228 or 230 or 231 or 232) hasRegularSample = true;

            int cur = pos + 1;
            uint extCheck = token0;
            while ((extCheck & 0x80000000u) != 0 && cur < end)
                extCheck = ReadDw(code, cur++);

            // Skip declarations and non-destination control-flow ops
            if (cur < end && !IsNonDestOpcode(op))
            {
                if (TryReadOperand(code, ref cur, end, out uint dstType, out int dstIdx, out byte dstMask, out _, out uint dstMods))
                {
                    _ = dstMods;
                    if (dstType is 12 or 38 or 39)
                        writesOutputDepth = true;

                    bool srcIsPureTempMove = false;
                    int srcTempIdx = -1;
                    uint srcSwizzle = 0;
                    if (op == 54 && cur < end) // Mov dst, src0
                    {
                        int save = cur;
                        if (TryReadOperand(code, ref save, end, out uint sType, out int sIdx, out _, out uint sSwiz, out uint sMods) &&
                            sType == 0 && sIdx is >= 0 and < 64 && sMods == 0)
                        {
                            srcIsPureTempMove = true;
                            srcTempIdx = sIdx;
                            srcSwizzle = sSwiz;
                        }
                    }

                    if (dstType == 0 && dstIdx is >= 0 and < 64) // r[dstIdx]
                    {
                        for (int lane = 0; lane < 4; ++lane)
                        {
                            if ((dstMask & (1 << lane)) == 0) continue;
                            if (sat)
                            {
                                tempSat[dstIdx, lane] = true;
                            }
                            else if (srcIsPureTempMove)
                            {
                                int srcLane = (int)((srcSwizzle >> (lane * 2)) & 3u);
                                tempSat[dstIdx, lane] = tempSat[srcTempIdx, srcLane];
                            }
                            else
                            {
                                tempSat[dstIdx, lane] = false;
                            }
                        }
                    }
                    else if (dstType == 2 && dstIdx == 0) // o0
                    {
                        string opName = DxbcOpName(op) + (sat ? "_sat" : "");
                        if ((dstMask & 0x7) != 0)
                        {
                            o0RgbDirectSat = sat;
                            o0RgbTempSat = !sat && srcIsPureTempMove &&
                                Enumerable.Range(0, 3)
                                    .Where(l => (dstMask & (1 << l)) != 0)
                                    .All(l => tempSat[srcTempIdx, (int)((srcSwizzle >> (l * 2)) & 3u)]);
                            o0RgbFinalOp = opName;
                        }
                        if ((dstMask & 0x8) != 0)
                        {
                            o0AlphaDirectSat = sat;
                            o0AlphaTempSat = !sat && srcIsPureTempMove &&
                                tempSat[srcTempIdx, (int)((srcSwizzle >> 6) & 3u)];
                            o0AlphaFinalOp = opName;
                        }
                    }
                }
            }

            pos = end;
        }

        return new PsBytecodeAnalysis(
            hasSampleC, hasRegularSample, writesOutputDepth,
            o0RgbDirectSat, o0RgbTempSat, o0RgbFinalOp,
            o0AlphaDirectSat, o0AlphaTempSat, o0AlphaFinalOp);
    }

    static bool IsNonDestOpcode(uint op) =>
        op is 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 13 or 18 or 19 or 20 or 21 or 22 or 23
           or 31 or 44 or 48 or 58 or 62 or 63 or 76 or (>= 88 and <= 107) or (>= 112 and <= 120)
           or (>= 143 and <= 162) or 190 or 206 or 207 or 208;

    static bool TryReadOperand(
        ReadOnlySpan<byte> code,
        ref int cur,
        int end,
        out uint regType,
        out int immIndex0,
        out byte writeMask,
        out uint swizzle,
        out uint modifiers)
    {
        regType = 0; immIndex0 = -1; writeMask = 0; swizzle = 0xE4; modifiers = 0;
        if (cur >= end) return false;
        uint tok = BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(cur++ * 4, 4));
        uint compCount = tok & 3u;
        uint compMode = (tok >> 2) & 3u;
        regType = (tok >> 12) & 0xffu;
        uint idxDim = (tok >> 20) & 3u;

        if (compCount == 2)
        {
            if (compMode == 0) writeMask = (byte)((tok >> 4) & 0xfu);
            else if (compMode == 1) swizzle = (tok >> 4) & 0xffu;
            else if (compMode == 2)
            {
                uint sel = (tok >> 4) & 3u;
                writeMask = (byte)(1 << (int)sel);
                swizzle = sel | (sel << 2) | (sel << 4) | (sel << 6);
            }
        }
        else if (compCount == 1)
        {
            writeMask = 1;
            swizzle = 0;
        }

        uint ext = tok;
        while ((ext & 0x80000000u) != 0)
        {
            if (cur >= end) return false;
            ext = BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(cur++ * 4, 4));
            if ((ext & 0x3fu) == 1u)
                modifiers = (ext >> 6) & 0xffu;
        }

        if (regType is 4 or 5) // Imm32 / Imm64
        {
            int immWords = compCount == 2 ? 4 : compCount == 1 ? 1 : 0;
            if (regType == 5) immWords *= 2;
            cur += immWords;
            return cur <= end;
        }

        for (int d = 0; d < idxDim; ++d)
        {
            uint repr = (tok >> (22 + d * 3)) & 7u;
            if (repr == 0) // Imm32
            {
                if (cur >= end) return false;
                int v = (int)BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(cur++ * 4, 4));
                if (d == 0) immIndex0 = v;
            }
            else if (repr == 2) // Relative
            {
                if (!TryReadOperand(code, ref cur, end, out _, out _, out _, out _, out _))
                    return false;
            }
            else if (repr == 3) // Imm32 + Relative
            {
                if (cur >= end) return false;
                cur++;
                if (!TryReadOperand(code, ref cur, end, out _, out _, out _, out _, out _))
                    return false;
            }
            else
            {
                return false;
            }
        }
        return cur <= end;
    }

    static string DxbcOpName(uint op) => op switch
    {
        0 => "add", 14 => "div", 15 => "dp2", 16 => "dp3", 17 => "dp4",
        25 => "exp", 26 => "frc", 47 => "log", 50 => "mad", 51 => "min", 52 => "max",
        54 => "mov", 55 => "movc", 56 => "mul", 68 => "rsq",
        69 => "sample", 70 => "sample_c", 71 => "sample_c_lz", 72 => "sample_l", 73 => "sample_d", 74 => "sample_b",
        75 => "sqrt", 129 => "rcp",
        _ => $"op_{op}",
    };

    static string RdefDimensionName(uint dim) => dim switch
    {
        0 => "Unknown",
        1 => "Buffer",
        2 => "Texture1D",
        4 => "Texture2D",
        5 => "Texture2DMS",
        8 => "Texture3D",
        9 => "TextureCube",
        _ => $"D3dSrvDim({dim})",
    };

    static string CodeConstantName(int code) => code switch
    {
        15 => "SHADOW_PARMS",
        16 => "SHADOWMAP_POLYGON_OFFSET",
        17 => "RENDER_TARGET_SIZE",
        18 => "UPSCALED_TARGET_SIZE",
        24 => "PARTICLE_CLOUD_COLOR",
        25 => "GAMETIME",
        37 => "SHADOWMAP_SWITCH_PARTITION",
        38 => "SUNSHADOWMAP_PIXEL_SIZE",
        39 => "SHADOWMAP_SCALE",
        40 => "ZNEAR",
        41 => "SUN_POSITION",
        42 => "SUN_DIFFUSE",
        43 => "LIGHTING_LOOKUP_SCALE",
        44 => "DEBUG_BUMPMAP",
        45 => "DEBUG_PERFORMANCE",
        46 => "MATERIAL_COLOR",
        47 => "FOG",
        48 => "FOG2",
        49 => "FOG_COLOR",
        50 => "SUN_FOG",
        51 => "SUN_FOG_DIR",
        52 => "SUN_FOG_COLOR",
        58 => "OUTDOOR_FEATHER_PARMS",
        59 => "SKY_TRANSITION",
        60 => "SPOT_SHADOWMAP_PIXEL_ADJUST",
        61 => "DLIGHT_SPOT_SHADOWMAP_PIXEL_ADJUST",
        62 => "CLIP_SPACE_LOOKUP_SCALE",
        63 => "CLIP_SPACE_LOOKUP_OFFSET",
        69 => "GRID_LIGHTING_COORDS_AND_VIS",
        70 => "GRID_LIGHTING_SH_0",
        71 => "GRID_LIGHTING_SH_1",
        72 => "GRID_LIGHTING_SH_2",
        73 => "REFLECTION_LIGHTING_SH_0",
        74 => "REFLECTION_LIGHTING_SH_1",
        75 => "REFLECTION_LIGHTING_SH_2",
        76 => "WIND_DIRECTION",
        85 => "VIEWPORT_DIMENSIONS",
        86 => "FRAMEBUFFER_READ",
        >= 90 and <= 105 => $"VARIANT_WIND_SPRING_{code - 90}",
        106 => "CHARACTER_CHARRED_AMOUNT",
        >= 107 and <= 122 => $"POSTFX_CONTROL_{code - 107:X}",
        123 => "HDRCONTROL_0",
        124 => "HDRCONTROL_1",
        125 => "GLIGHT_POSXS",
        126 => "GLIGHT_POSYS",
        127 => "GLIGHT_POSZS",
        128 => "GLIGHT_FALLOFFS",
        129 => "GLIGHT_REDS",
        130 => "GLIGHT_GREENS",
        131 => "GLIGHT_BLUES",
        132 => "DLIGHT_POSITION",
        133 => "DLIGHT_DIFFUSE",
        134 => "DLIGHT_ATTENUATION",
        135 => "DLIGHT_FALLOFF",
        >= 136 and <= 139 => $"DLIGHT_SPOT_MATRIX_{code - 136}",
        140 => "DLIGHT_SPOT_DIR",
        141 => "DLIGHT_SPOT_FACTORS",
        >= 142 and <= 145 => $"DLIGHT_SHADOW_LOOKUP_MATRIX_{code - 142}",
        >= 146 and <= 150 => $"CLOUD_LAYER_CONTROL{code - 146}",
        151 => "HERO_LIGHTING_R",
        152 => "HERO_LIGHTING_G",
        153 => "HERO_LIGHTING_B",
        154 => "LIGHT_HERO_SCALE",
        157 => "ADSZSCALE",
        >= 158 and <= 163 => $"UI3D_UV_SETUP_{code - 158}",
        164 => "CHARACTER_DISSOLVE_COLOR",
        165 => "CAMERA_LOOK",
        166 => "CAMERA_UP",
        167 => "CAMERA_SIDE",
        168 => "RIMINTENSITY",
        >= 169 and <= 176 => $"GENERIC_PARAM{code - 169}",
        177 => "GENERIC_EYEOFFSET",
        178 => "GENERIC_QUADINTENSITY",
        >= 179 and <= 188 => $"WEAPON_PARAM{code - 179}",
        201 => "EYEOFFSET",
        202 => "SKY_COLOR_MULTIPLIER",
        203 => "EXTRA_CAM_PARAM",
        204 => "EMBLEM_LUT_SELECTOR",
        205 => "DEBUG_COLOR_OVERRIDE",
        206 => "DEBUG_ALPHA_OVERRIDE",
        207 => "DEBUG_NORMAL_OVERRIDE",
        208 => "DEBUG_SPECULAR_OVERRIDE",
        209 => "DEBUG_GLOSS_OVERRIDE",
        210 => "DEBUG_OCCLUSION_OVERRIDE",
        211 => "WORLD_MATRIX",
        212 => "INVERSE_WORLD_MATRIX",
        213 => "TRANSPOSE_WORLD_MATRIX",
        214 => "INVERSE_TRANSPOSE_WORLD_MATRIX",
        215 => "VIEW_MATRIX",
        216 => "INVERSE_VIEW_MATRIX",
        217 => "TRANSPOSE_VIEW_MATRIX",
        218 => "INVERSE_TRANSPOSE_VIEW_MATRIX",
        219 => "PROJECTION_MATRIX",
        220 => "INVERSE_PROJECTION_MATRIX",
        221 => "TRANSPOSE_PROJECTION_MATRIX",
        222 => "INVERSE_TRANSPOSE_PROJECTION_MATRIX",
        223 => "WORLD_VIEW_MATRIX",
        224 => "INVERSE_WORLD_VIEW_MATRIX",
        225 => "TRANSPOSE_WORLD_VIEW_MATRIX",
        226 => "INVERSE_TRANSPOSE_WORLD_VIEW_MATRIX",
        227 => "VIEW_PROJECTION_MATRIX",
        228 => "INVERSE_VIEW_PROJECTION_MATRIX",
        229 => "TRANSPOSE_VIEW_PROJECTION_MATRIX",
        230 => "INVERSE_TRANSPOSE_VIEW_PROJECTION_MATRIX",
        231 => "WORLD_VIEW_PROJECTION_MATRIX",
        232 => "INVERSE_WORLD_VIEW_PROJECTION_MATRIX",
        233 => "TRANSPOSE_WORLD_VIEW_PROJECTION_MATRIX",
        234 => "INVERSE_TRANSPOSE_WORLD_VIEW_PROJECTION_MATRIX",
        235 => "SHADOW_LOOKUP_MATRIX",
        236 => "INVERSE_SHADOW_LOOKUP_MATRIX",
        237 => "TRANSPOSE_SHADOW_LOOKUP_MATRIX",
        238 => "INVERSE_TRANSPOSE_SHADOW_LOOKUP_MATRIX",
        239 => "WORLD_OUTDOOR_LOOKUP_MATRIX",
        240 => "INVERSE_WORLD_OUTDOOR_LOOKUP_MATRIX",
        241 => "TRANSPOSE_WORLD_OUTDOOR_LOOKUP_MATRIX",
        242 => "INVERSE_TRANSPOSE_WORLD_OUTDOOR_LOOKUP_MATRIX",
        _ => $"CODE_{code}",
    };
}
