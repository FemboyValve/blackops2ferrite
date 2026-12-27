using T6.Content.Loader;
using T6.Content.Ui;

namespace T6.Content;

/// <summary>Reduces the zone's Material assets to the render policy Ferrite's MJ01 carries.</summary>
/// <remarks>
/// Layout: <c>Material</c> (ghidra_types.h, Layout.g.cs L.Material): info.name @0, stateBitsEntry[36] @48,
/// textureCount @84, stateBitsCount @86, techniqueSet @92, textureTable @96 (MaterialTextureDef, 16 bytes:
/// nameHash @0, semantic @7, image @12), stateBitsTable @104 (GfxStateBits, 20 bytes: loadBits[2] @0).
/// <para>State bits: R_SetupPass (server 0x008ecbc0) draws pass p of technique t with
/// <c>stateBitsTable[stateBitsEntry[t] + p]</c>. A static port has no per-draw technique choice; the technique is
/// the first present one of 5 (LIT_SUN), 4 (LIT), 6..14, then 3 (EMISSIVE) (T6ExtractionSpec.md section 5), pass 0;
/// with none of them, 2 (UNLIT, the 2D technique) when present.
/// A technique is present when techniqueSet->techniques[t] (MaterialTechniqueSet @8, 4 bytes each) is non-null.</para>
/// <para>loadBits[0] (GFXS0_* enum in the PDB, ghidra_types.h unnamed_tag_00004054): blend enabled iff
/// <c>&amp; 0x700</c> (GFXS0_BLENDOP_RGB_MASK; R_HW_CreateBlendState server 0x008e0ce0 sets BlendEnable =
/// (bits0 &amp; 0x700) != 0); alpha test <c>&amp; 0x1800</c> (GFXS0_ATEST_GT_0 0, GFXS0_ATEST_DISABLE 0x800,
/// GFXS0_ATEST_GE_128 0x1000); cull <c>(bits0 &gt;&gt; 14) &amp; 3</c> indexes s_cullTable (server 0x00ab24ec, read
/// from the retail exe: {1, 1, 3, 2} = D3D11_CULL_NONE, NONE, BACK, FRONT; R_HW_CreateRasterizerState server 0x008e0f20,
/// FrontCounterClockwise 0).</para>
/// <para>loadBits[1] (GFXS1_*): depth write = <c>&amp; 1</c> (GFXS1_DEPTHWRITE; R_HW_CreateDepthStencilState server
/// 0x008e0dd0 sets DepthWriteMask = bits1 &amp; 1).</para>
/// <para>MJ01 mapping: Translucent = blend enabled or no depth write (spec section 5, MEDIUM). AlphaCutoff only for
/// non-translucent alpha-tested materials: GT_0 passes alpha &gt; 0, which on UNORM8 texels is alpha &gt;= 1/255;
/// GE_128 passes alpha &gt;= 128/255. The D3D11 runtime never reads the ATEST bits (R_SetState server 0x008ace50
/// only binds the three state objects), so the test itself is in the technique's pixel shader; the bits are the
/// material's declared test. NoCull = s_cullTable gives D3D11_CULL_NONE.</para>
/// <para>Colour image: the texture whose semantic is 2 (TS_COLOR_MAP); when several have it, the one whose nameHash
/// is R_HashString("colorMap") = 0xA0AB1041 (spec section 5); with none so named, the one the pass samples (SelectColorImage).</para>
/// <para>A material with none of those techniques but with technique 2 (TECHNIQUE_UNLIT) is a 2D material: every
/// R_AddCmdDraw* command draws with RB_SetTessTechnique(material, 2). Its state bits are technique 2's pass 0, and
/// its colour image is the image that pass samples (its material-sampler argument, R_SetPixelSamplerFromMaterial),
/// not the world rule: e.g. the font atlas of fonts/720/gamefonts_pc is sampled under a hash that is not
/// "colorMap" and has no COLOR_MAP semantic.</para>
/// </remarks>
public static class T6MaterialExtractor
{
    public const byte SemanticColorMap = 2;
    public const uint ColorMapNameHash = 0xA0AB1041;

    const uint BlendOpRgbMask = 0x700;
    const uint BlendOpDisabled = 0;
    const uint BlendOpAdd = 1;
    const uint BlendZero = 1;
    const uint BlendOne = 2;
    const uint BlendSrcColor = 3;
    const uint BlendSrcAlpha = 5;
    const uint BlendInvSrcAlpha = 6;
    const uint BlendDstColor = 9;
    const uint AlphaTestMask = 0x1800;
    const uint AlphaTestGt0 = 0;
    const uint AlphaTestDisable = 0x800;
    const uint AlphaTestGe128 = 0x1000;
    const uint DepthWrite = 1;

    const int TechniqueCount = 36;   // Material.stateBitsEntry[36] / MaterialTechniqueSet.techniques[36]
    const byte NoStateBits = 0xff;

    static readonly int[] TechniqueOrder = [5, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 3];
    const int TechniqueUnlit = T6UiMaterial.TechniqueUnlit;

    /// <summary>Cull mode after s_cullTable: what D3D11 culls.</summary>
    public enum CullMode { None, Back, Front }

    /// <summary>One MaterialTextureDef: name hash, semantic, image asset name.</summary>
    internal sealed record Texture(uint NameHash, byte Semantic, string Image);

    /// <summary>Everything the extractor derived for one material (diagnostics and MJ01 inputs).</summary>
    internal sealed record Analysis(
        string Name, int Technique, uint LoadBits0, uint LoadBits1, string? ColorImage, IReadOnlyList<Texture> Textures,
        bool BlendEnabled, bool DepthWrite, uint AlphaTest, CullMode Cull, T6MaterialBlendMode BlendMode,
        bool WaterFallback = false)
    {
        public bool Translucent => WaterFallback || BlendEnabled || !DepthWrite;
        public T6TileBlendMaterial? TileBlend { get; init; }
        public T6LprobeMaterial? Lprobe { get; init; }
    }

    /// <summary>Decodes the exact retail RGB blend mode from <c>GfxStateBits.loadBits[0..1]</c>.</summary>
    internal static T6MaterialBlendMode DecodeBlendMode(uint bits0, uint bits1)
    {
        uint op = (bits0 >> 8) & 7;
        bool depthWrite = (bits1 & DepthWrite) != 0;
        if (op == BlendOpDisabled)
        {
            if (!depthWrite)
                return T6MaterialBlendMode.Translucent;
            return (bits0 & AlphaTestMask) != AlphaTestDisable
                ? T6MaterialBlendMode.Masked
                : T6MaterialBlendMode.Opaque;
        }
        if (op != BlendOpAdd)
            return T6MaterialBlendMode.Translucent;
        uint src = bits0 & 0xf, dst = (bits0 >> 4) & 0xf;
        return (src, dst) switch
        {
            (BlendOne, BlendInvSrcAlpha) => T6MaterialBlendMode.AlphaComposite,
            (BlendSrcAlpha, BlendOne) or (BlendOne, BlendOne) => T6MaterialBlendMode.Additive,
            (BlendDstColor, BlendZero) or (BlendZero, BlendSrcColor) => T6MaterialBlendMode.Modulate,
            _ => T6MaterialBlendMode.Translucent,
        };
    }

    /// <summary>
    /// Every material the zone lists (its definitions and its ',' references, each resolved to the database's live
    /// material) that has one of the selected techniques, keyed by its T6 asset name (case-insensitive).
    /// </summary>
    public static IReadOnlyDictionary<string, T6MaterialInfo> Extract(LoadedZone zone) => Reduce(Analyze(zone));

    /// <summary>
    /// The named materials of the database (e.g. the materials a world's surfaces use), as <see cref="Extract(LoadedZone)"/>.
    /// A name no loaded zone registered is an error.
    /// </summary>
    public static IReadOnlyDictionary<string, T6MaterialInfo> Extract(XAssetDatabase database, IEnumerable<string> names) =>
        Reduce(Analyze(database, names));

    static Dictionary<string, T6MaterialInfo> Reduce(IEnumerable<Analysis> analyses)
    {
        var result = new Dictionary<string, T6MaterialInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in analyses)
        {
            // A material with neither a selected world technique nor technique 2 (only depth/shadow/code
            // techniques, e.g. LUTs) has no draw state to reduce; it is not an MJ01 material.
            if (a.Technique < 0)
                continue;
            result[a.Name] = new T6MaterialInfo(a.Name, a.ColorImage, a.Translucent, AlphaCutoff(a), a.Cull == CullMode.None,
                TileBlend: a.TileBlend, Lprobe: a.Lprobe, Technique: a.Technique, BlendMode: a.BlendMode,
                WaterFallback: a.WaterFallback);
        }
        return result;
    }

    /// <summary>
    /// Whether an untranscribed model material (<c>mc/</c>) should use the T6 light-grid / emissive MJ01 v2 fallback
    /// shader instead of MJ01 v1's fixed DefaultLit path (which ignores <c>FerriteDirectionalLighting</c> and renders
    /// black in shadow under T6's zero world ambient).
    /// </summary>
    public static bool ShouldUseModelFallback(T6MaterialInfo info) =>
        info.Sky is null && info.TileBlend is null && info.Lprobe is null && info.Technique >= 3 &&
        info.Name.StartsWith("mc/", StringComparison.OrdinalIgnoreCase);

    static float? AlphaCutoff(Analysis a)
    {
        if (a.Translucent)
            return null;
        return a.AlphaTest switch
        {
            AlphaTestDisable => null,
            AlphaTestGt0 => 1.0f / 255.0f,
            AlphaTestGe128 => 128.0f / 255.0f,
            _ => throw new InvalidDataException($"material '{a.Name}' alpha test bits 0x{a.AlphaTest:x}"),
        };
    }

    internal static List<Analysis> Analyze(LoadedZone zone)
    {
        // A ',' asset references the asset of that name any zone registered (DB_LinkXAssetEntry server 0x00529d90
        // CIL41:316: the name is looked up without the comma, else DB_CreateDefaultEntry); DB_AddXAsset returned
        // that live header, which the zone's list holds. Each material is analysed once, under its registered name.
        var list = new List<Analysis>();
        var seen = new HashSet<uint>();
        foreach (var asset in zone.OfType(XAssetType.Material))
        {
            if (seen.Add(asset.Header))
                list.Add(AnalyzeOne(zone.Database, asset.Header));
        }
        return list;
    }

    internal static List<Analysis> Analyze(XAssetDatabase database, IEnumerable<string> names)
    {
        var list = new List<Analysis>();
        var seen = new HashSet<uint>();
        foreach (string name in names)
        {
            var asset = database.Find(XAssetType.Material, name)
                ?? throw new InvalidDataException($"material '{name}' is not registered in the database");
            if (seen.Add(asset.Header))
                list.Add(AnalyzeOne(database, asset.Header));
        }
        return list;
    }

    // The image's registered name. An isolated single-zone database keeps a ','-prefixed name-only stub for an
    // image no loaded zone defines; its name is the reference's without the comma.
    static string ImageName(XMemory zone, uint image)
    {
        string name = String(zone, zone.U32(image + (uint)L.GfxImage.name));
        return name.StartsWith(',') ? name[1..] : name;
    }

    static string String(XMemory zone, uint address) => address == 0 ? "" : zone.CString(address);

    static Analysis AnalyzeOne(XAssetDatabase database, uint mat)
    {
        var zone = database.Memory;
        string name = String(zone, zone.U32(mat + (uint)L.Material.info + (uint)L.MaterialInfo.name));
        if (name.StartsWith(','))
            name = name[1..];

        // Textures: every def's (nameHash, semantic, image name); the colour map is chosen from them.
        int textureCount = zone.U8(mat + (uint)L.Material.textureCount);
        uint table = zone.U32(mat + (uint)L.Material.textureTable);
        var textures = new List<Texture>(textureCount);
        for (int i = 0; i < textureCount; ++i)
        {
            uint def = table + (uint)(i * L.MaterialTextureDef.Size);
            uint image = zone.U32(def + (uint)L.MaterialTextureDef.image);
            if (image == 0)
                throw new InvalidDataException($"material '{name}' texture {i} has no image");
            textures.Add(new Texture(zone.U32(def + (uint)L.MaterialTextureDef.nameHash),
                zone.U8(def + (uint)L.MaterialTextureDef.semantic), ImageName(zone, image)));
        }
        // Colour image: see SelectColorImage. The pass-sampler tie-break (several COLOR_MAP textures, none named
        // "colorMap") needs the selected technique, which is chosen below, so the choice is made after it.
        // State bits of the selected technique's pass 0.
        uint techSet = zone.U32(mat + (uint)L.Material.field8_0x5c);
        if (techSet == 0)
            throw new InvalidDataException($"material '{name}' has no technique set");
        // Technique presence. The material's own stateBitsEntry[t] is 0xff for a technique the set lacks, and
        // presence is read from it; the (live) set must agree. A default-stub set (a copy of "default" standing in
        // for a set no zone defined) or an isolated database's name-only stub carries no techniques of its own.
        string techSetName = String(zone, zone.U32(techSet + (uint)L.MaterialTechniqueSet.name));
        bool localSet = !techSetName.StartsWith(',') && !database.IsDefault(XAssetType.TechniqueSet, techSetName);
        for (int t = 0; t < TechniqueCount; ++t)
        {
            bool inEntries = zone.U8(mat + (uint)L.Material.stateBitsEntry + (uint)t) != NoStateBits;
            if (localSet && inEntries != (zone.U32(techSet + (uint)L.MaterialTechniqueSet.techniques + (uint)(t * 4)) != 0))
                throw new InvalidDataException($"material '{name}' stateBitsEntry[{t}] disagrees with its technique set");
        }
        int technique = -1;
        string? colorImage = null;
        foreach (int t in TechniqueOrder)
        {
            if (zone.U8(mat + (uint)L.Material.stateBitsEntry + (uint)t) != NoStateBits)
            {
                technique = t;
                break;
            }
        }
        // The transcribed pixel programs (MJ01 v2): a material drawn by one of them does not use the v1 colour image.
        var tileBlend = localSet ? T6TileBlendShader.Extract(new T6UiAssets(database).MaterialAt(mat), technique) : null;
        var lprobe = localSet ? T6LprobeShader.Extract(new T6UiAssets(database).MaterialAt(mat), technique) : null;
        if (technique < 0 && zone.U8(mat + (uint)L.Material.stateBitsEntry + TechniqueUnlit) != NoStateBits)
        {
            // No world technique: the material is drawn by the 2D path, RB_SetTessTechnique(material, 2), so its
            // state bits are technique 2's pass 0 and its image is the one that pass samples.
            technique = TechniqueUnlit;
            colorImage = UnlitImage(new T6UiAssets(database).MaterialAt(mat), name, localSet);
        }
        else if (technique >= 0)
        {
            // The pass-0 material samplers of the selected technique (R_SetupPass 008ecbc0 binds MaterialPixelSampler
            // arguments by nameHash); only a technique set this zone defines has stable argument tables of its own.
            IReadOnlyCollection<uint>? passSamplers = null;
            if (localSet && textures.Count(t => t.Semantic == SemanticColorMap) > 1 &&
                textures.Count(t => t.NameHash == ColorMapNameHash && t.Semantic == SemanticColorMap) != 1)
            {
                var pass = new T6UiAssets(database).MaterialAt(mat).Technique(technique)?.Passes.FirstOrDefault();
                passSamplers = pass?.MaterialSamplers.Select(a => a.Value).ToHashSet();
            }
            colorImage = SelectColorImage(name, textures, passSamplers, drawnByV1: tileBlend is null && lprobe is null);
        }
        // else: no selected technique and no technique 2 -> not an MJ01 material (Reduce skips it); no colour image.
        uint bits0 = 0;
        uint bits1 = 0;
        if (technique >= 0)
        {
            int entry = zone.U8(mat + (uint)L.Material.stateBitsEntry + (uint)technique);
            int count = zone.U8(mat + (uint)L.Material.stateBitsCount);
            if (entry >= count)
                throw new InvalidDataException($"material '{name}' technique {technique} state bits entry {entry} >= {count}");
            uint bits = zone.U32(mat + (uint)L.Material.stateBitsTable) + (uint)(entry * L.GfxStateBits.Size);
            bits0 = zone.U32(bits + (uint)L.GfxStateBits.loadBits);
            bits1 = zone.U32(bits + (uint)L.GfxStateBits.loadBits + 4);
        }

        var cull = ((bits0 >> 14) & 3) switch
        {
            2 => CullMode.Back,
            3 => CullMode.Front,
            _ => CullMode.None,
        };
        bool waterFallback = colorImage is null && tileBlend is null && lprobe is null &&
            technique >= 3 && techSetName.TrimStart(',').StartsWith("wpc_cod7water", StringComparison.OrdinalIgnoreCase);
        var blendMode = waterFallback
            ? T6MaterialBlendMode.Translucent
            : DecodeBlendMode(bits0, bits1);
        return new Analysis(name, technique, bits0, bits1, colorImage, textures,
            (bits0 & BlendOpRgbMask) != 0, (bits1 & DepthWrite) != 0, bits0 & AlphaTestMask, cull, blendMode, waterFallback)
        {
            TileBlend = tileBlend,
            Lprobe = lprobe,
        };
    }
    /// <summary>
    /// The colour image of a world material (T6ExtractionSpec.md section 5, extended by G-B14c): the texture whose
    /// semantic is 2 (TS_COLOR_MAP); with several, the one named "colorMap" (0xA0AB1041); with several and none so
    /// named, the one COLOR_MAP-semantic texture whose name hash the selected pass 0 binds as a material sampler
    /// (R_SetupPass server 0x008ecbc0 binds MTL_ARG_MATERIAL_PIXEL_SAMPLER arguments by nameHash, so a COLOR_MAP
    /// texture the pass does not sample, e.g. the skin family's rim mask, is not the colour map). No texture with the
    /// semantic: the one named "colorMap". Ambiguous or undetermined (null <paramref name="passSamplers"/>, no or
    /// several matches): no colour image, with the reason logged naming the material.
    /// <para>The rule is complete: a pass that samples two or more COLOR_MAP-semantic images (the thermal, reticle,
    /// optic lens and sparkle-camo programs, G-B14i census) combines them in its own program, so no single image is "the"
    /// colour map and none is chosen; picking one would be a guess about what that program does with it. Those materials
    /// draw correctly only once their program is transcribed (MJ01 v2).</para>
    /// <para>PORT-DIVERGENCE (logged only when <paramref name="drawnByV1"/>, i.e. no transcribed program draws the
    /// material): MJ01 v1 draws it with the chosen image (or untextured), lit by the engine's fixed DefaultLit path,
    /// not by its retail pixel program.</para>
    /// </summary>
    internal static string? SelectColorImage(string materialName, IReadOnlyList<Texture> textures,
        IReadOnlyCollection<uint>? passSamplers, bool drawnByV1 = true)
    {
        var colorMaps = textures.Where(t => t.Semantic == SemanticColorMap).ToList();
        switch (colorMaps.Count)
        {
            case 0:
                return textures.SingleOrDefault(t => t.NameHash == ColorMapNameHash)?.Image;
            case 1:
                return colorMaps[0].Image;
        }
        var named = colorMaps.Where(t => t.NameHash == ColorMapNameHash).ToList();
        if (named.Count == 1)
            return named[0].Image;
        if (passSamplers is null)
        {
            if (drawnByV1)
                Console.Error.WriteLine($"T6Content: material '{materialName}' has {colorMaps.Count} COLOR_MAP textures and no " +
                    "pass-0 sampler table to choose between them: no colour image");
            return null;
        }
        var sampled = colorMaps.Where(t => passSamplers.Contains(t.NameHash)).ToList();
        if (sampled.Count == 1)
        {
            if (drawnByV1)
                Console.Error.WriteLine($"T6Content: PORT-DIVERGENCE material '{materialName}': MJ01 v1, its pixel program is not " +
                    $"transcribed (colour image '{sampled[0].Image}' chosen by pass-0 sampler hash 0x{sampled[0].NameHash:x8})");
            return sampled[0].Image;
        }
        if (drawnByV1)
            Console.Error.WriteLine($"T6Content: material '{materialName}' has {colorMaps.Count} COLOR_MAP textures, " +
                $"{sampled.Count} sampled by pass 0: no colour image");
        return null;
    }

    /// <summary>
    /// The image technique 2's pass 0 samples: its stable MTL_ARG_MATERIAL_PIXEL_SAMPLER arguments, resolved as
    /// R_SetPixelSamplerFromMaterial (server 0x008ec800) resolves them (the textureTable entry of the argument's name
    /// hash). A pass that samples no material texture has no image; one that samples several distinct images has no
    /// single colour image MJ01 can carry and is left without one; so is a material whose technique set is a default
    /// stub.
    /// </summary>
    static string? UnlitImage(T6UiMaterial material, string name, bool localSet)
    {
        // A technique set no loaded zone defines is a default stub (a copy of "default"): its technique 2 samples
        // under the default set's hashes, which need not be in this material's texture table (retail's
        // R_SetPixelSamplerFromMaterial would search past the table), so no image is determined.
        if (!localSet)
            return null;
        var technique = material.Technique(TechniqueUnlit)
            ?? throw new InvalidDataException($"material '{name}' lost technique {TechniqueUnlit}");
        if (technique.Passes.Count == 0)
            return null;
        var images = technique.Passes[0].MaterialSamplers.Select(a => a.Texture!.Value.ImageName)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return images.Count == 1 ? images[0] : null;
    }
}
