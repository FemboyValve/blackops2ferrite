using T6.Content.Loader;

namespace T6.Content.Ui;

/// <summary>
/// MaterialShaderArgument.type (the PDB's MTL_ARG_* enum, Engine/Include/ghidra_types.h:23416-23428).
/// </summary>
public enum T6MaterialArgumentType : ushort
{
    MaterialVertexConst = 0,
    LiteralVertexConst = 1,
    MaterialPixelSampler = 2,
    CodeVertexConst = 3,
    CodePixelSampler = 4,
    CodePixelConst = 5,
    MaterialPixelConst = 6,
    LiteralPixelConst = 7,
}

/// <summary>One MaterialConstantDef (32 bytes: nameHash @0, name char[12] @4, literal vec4 @16).</summary>
public readonly record struct T6MaterialConstant(uint NameHash, string Name, float X, float Y, float Z, float W);

/// <summary>One MaterialTextureDef (16 bytes: nameHash @0, nameStart @4, nameEnd @5, samplerState @6, semantic @7,
/// isMatureContent @8, image @12) with its live image.</summary>
public readonly record struct T6MaterialTexture(int Index, uint NameHash, byte NameStart, byte NameEnd, byte SamplerState,
    byte Semantic, byte IsMatureContent, uint Image, string ImageName);

/// <summary>
/// One stable MaterialShaderArgument of a pass (12 bytes: type u16 @0, location u16 @2 (textureIndex u8 @2,
/// samplerIndex u8 @3 for samplers; the constant offset otherwise), size u16 @4, buffer u16 @6, u @8) and what a
/// material argument resolves to: <see cref="Texture"/> for a material sampler, <see cref="Constant"/> for a
/// material constant, <see cref="Literal"/> for a literal constant. <see cref="Value"/> is the raw u (nameHash,
/// codeSampler, codeConst {index u16, firstRow u8, rowCount u8}, or the literal's pointer).
/// </summary>
public readonly record struct T6MaterialArgument(T6MaterialArgumentType Type, ushort Location, ushort Size,
    ushort Buffer, uint Value, T6MaterialTexture? Texture, T6MaterialConstant? Constant, float[]? Literal)
{
    public byte TextureIndex => (byte)Location;
    public byte SamplerIndex => (byte)(Location >> 8);
}

/// <summary>MaterialVertexDeclaration: streamCount, hasOptionalSource and the routing.data[streamCount] {source, dest} pairs.</summary>
public sealed record T6VertexDeclaration(byte StreamCount, byte HasOptionalSource, (byte Source, byte Dest)[] Routing);

/// <summary>GfxImage header facts (see <see cref="T6UiMaterial.ImageInfo"/>). Format is the load def's raw DXGI value.</summary>
public sealed record T6ImageInfo(string Name, byte MapType, byte Semantic, ushort Width, ushort Height, ushort Depth,
    byte LevelCount, uint Format, uint LoadDefFlags, uint LoadDefLevels);

/// <summary>
/// One MaterialPass of a technique (24 bytes: vertexDecl @0, vertexShader @4, pixelShader @8, perPrimArgCount @12,
/// perObjArgCount @13, stableArgCount @14, customSamplerFlags @15, precompiledIndex @16, materialType @17, args @20)
/// with the GfxStateBits R_SetupPass selects for it.
/// </summary>
public sealed record T6MaterialPass(int Index, uint LoadBits0, uint LoadBits1, string VertexShader, string PixelShader,
    byte PerPrimArgCount, byte PerObjArgCount, byte StableArgCount, byte CustomSamplerFlags,
    IReadOnlyList<T6MaterialArgument> StableArguments)
{
    /// <summary>The per-primitive and per-object arguments (the first PerPrimArgCount + PerObjArgCount, retail
    /// order; R_SetupPassPerPrimArgs / R_SetupPassPerObjectArgs bind code constants and code samplers), raw.</summary>
    public IReadOnlyList<T6MaterialArgument> DynamicArguments { get; init; } = [];

    /// <summary>The pass's MaterialVertexDeclaration routing (source stream element -> shader input), null if none.</summary>
    public T6VertexDeclaration? VertexDecl { get; init; }

    /// <summary>MaterialPass.precompiledIndex (+16).</summary>
    public byte PrecompiledIndex { get; init; }

    /// <summary>MaterialPass.materialType (+17; e.g. 3 selects VERTDECL_PACKED_LMAP_VC in R_DrawStaticModelsLit).</summary>
    public byte MaterialType { get; init; }

    /// <summary>The pass's material samplers (stable MTL_ARG_MATERIAL_PIXEL_SAMPLER arguments), in argument order.</summary>
    public IEnumerable<T6MaterialArgument> MaterialSamplers =>
        StableArguments.Where(a => a.Type == T6MaterialArgumentType.MaterialPixelSampler);
}

/// <summary>One technique of a material's technique set (32 bytes + passes: name @0, flags u16 @4, passCount u16 @6,
/// passArray @8).</summary>
public sealed record T6MaterialTechnique(int Type, string Name, ushort Flags, IReadOnlyList<T6MaterialPass> Passes);

/// <summary>
/// A live Material (112 bytes: info {name @0, gameFlags @4, sortKey @9, ...}, stateBitsEntry[36] @48, textureCount
/// @84, constantCount @85, stateBitsCount @86, stateFlags @87, cameraRegion @88, techniqueSet @92, textureTable @96,
/// constantTable @100, stateBitsTable @104), read the way the renderer's 2D path reads it: every 2D draw command
/// (R_AddCmdDrawUIQuads and the other R_AddCmdDraw* forms) draws with RB_SetTessTechnique(material, 2), so
/// technique 2 (TECHNIQUE_UNLIT, ghidra_types.h:22730) is the one the UI uses.
/// </summary>
public sealed class T6UiMaterial
{
    /// <summary>TECHNIQUE_UNLIT: the technique RB_SetTessTechnique(material, 2) selects for every 2D draw.</summary>
    public const int TechniqueUnlit = 2;

    /// <summary>MaterialInfo.gameFlags bit for premultiplied-alpha materials: the 2D draws multiply RGB by alpha.</summary>
    public const uint GameFlagPremultiplied = 0x1000;

    const int TechniqueCount = 36;
    const byte NoStateBits = 0xff;

    readonly T6UiAssets assets_;

    internal T6UiMaterial(T6UiAssets assets, uint header)
    {
        assets_ = assets;
        Header = header;
    }

    XMemory M => assets_.Memory;

    /// <summary>The Material header's address in the database's address space.</summary>
    public uint Header { get; }

    public string Name
    {
        get
        {
            string name = assets_.CString(M.U32(Header + L.Material.info + L.MaterialInfo.name));
            return name.StartsWith(',') ? name[1..] : name;
        }
    }

    public uint GameFlags => M.U32(Header + L.Material.info + L.MaterialInfo.gameFlags);
    public bool Premultiplied => (GameFlags & GameFlagPremultiplied) != 0;
    public byte SortKey => M.U8(Header + L.Material.info + L.MaterialInfo.sortKey);
    public byte CameraRegion => M.U8(Header + L.Material.cameraRegion);
    public byte StateFlags => M.U8(Header + L.Material.stateFlags);

    uint TechniqueSet => M.U32(Header + L.Material.field8_0x5c);

    public string TechniqueSetName => TechniqueSet == 0 ? "" : assets_.CString(M.U32(TechniqueSet + L.MaterialTechniqueSet.name));

    /// <summary>stateBitsEntry[type] (0xff when the material has no such technique).</summary>
    public byte StateBitsEntry(int techniqueType)
    {
        if (techniqueType is < 0 or >= TechniqueCount)
            throw new ArgumentOutOfRangeException(nameof(techniqueType));
        return M.U8(Header + L.Material.stateBitsEntry + (uint)techniqueType);
    }

    public bool HasTechnique(int techniqueType) => StateBitsEntry(techniqueType) != NoStateBits;

    /// <summary>Every MaterialTextureDef of the textureTable, in table order (sorted by nameHash).</summary>
    public IReadOnlyList<T6MaterialTexture> Textures =>
        [.. Enumerable.Range(0, M.U8(Header + L.Material.textureCount)).Select(Texture)];

    T6MaterialTexture Texture(int index)
    {
        uint def = M.U32(Header + L.Material.textureTable) + (uint)(index * L.MaterialTextureDef.Size);
        uint image = M.U32(def + L.MaterialTextureDef.image);
        string imageName = image == 0 ? "" : assets_.Database.AssetName(XAssetType.Image, image);
        if (imageName.StartsWith(','))
            imageName = imageName[1..];
        return new T6MaterialTexture(index, M.U32(def + L.MaterialTextureDef.nameHash),
            M.U8(def + L.MaterialTextureDef.nameStart), M.U8(def + L.MaterialTextureDef.nameEnd),
            M.U8(def + L.MaterialTextureDef.samplerState), M.U8(def + L.MaterialTextureDef.semantic),
            M.U8(def + L.MaterialTextureDef.isMatureContent), image, imageName);
    }

    /// <summary>Every MaterialConstantDef of the constantTable, in table order.</summary>
    public IReadOnlyList<T6MaterialConstant> Constants =>
        [.. Enumerable.Range(0, M.U8(Header + L.Material.constantCount)).Select(Constant)];

    T6MaterialConstant Constant(int index)
    {
        uint def = M.U32(Header + L.Material.field10_0x64) + (uint)(index * L.MaterialConstantDef.Size);
        var nameBytes = M.Span(def + L.MaterialConstantDef.name, 12);
        int n = nameBytes.IndexOf((byte)0);
        string name = System.Text.Encoding.Latin1.GetString(n < 0 ? nameBytes : nameBytes[..n]);
        uint lit = def + L.MaterialConstantDef.literal;
        return new T6MaterialConstant(M.U32(def + L.MaterialConstantDef.nameHash), name,
            M.F32(lit), M.F32(lit + 4), M.F32(lit + 8), M.F32(lit + 12));
    }

    /// <summary>
    /// The technique of that type as the renderer draws it (null when the material lacks it): its passes, each with
    /// R_SetupPass's state bits (server 0x008ecbc0: stateBitsTable[stateBitsEntry[techType] + passIndex]) and its
    /// stable arguments (R_SetupPass: args + perPrimArgCount + perObjArgCount, stableArgCount of them) resolved the way
    /// R_SetPassShaderStableArguments (server 0x008ec880, gfx_d3d_r_shade.obj:55-160) and R_SetPixelSamplerFromMaterial
    /// (server 0x008ec800) resolve them: a material sampler is the textureTable entry whose nameHash equals the
    /// argument's, searched forward from the previous sampler's entry (the arguments are sorted like the table); a
    /// material constant the constantTable entry of that nameHash, searched forward the same way. A search that would
    /// run past the table (retail has no bound) is a loud error.
    /// </summary>
    public T6MaterialTechnique? Technique(int techniqueType)
    {
        byte entry = StateBitsEntry(techniqueType);
        if (entry == NoStateBits)
            return null;
        uint set = TechniqueSet;
        if (set == 0)
            throw new InvalidDataException($"material '{Name}' has no technique set");
        uint technique = M.U32(set + L.MaterialTechniqueSet.techniques + (uint)(techniqueType * 4));
        if (technique == 0)
            throw new InvalidDataException(
                $"material '{Name}' stateBitsEntry[{techniqueType}] is set but technique set '{TechniqueSetName}' lacks technique {techniqueType}");
        int stateBitsCount = M.U8(Header + L.Material.stateBitsCount);
        int passCount = M.U16(technique + L.MaterialTechnique.passCount);
        var passes = new List<T6MaterialPass>(passCount);
        for (int p = 0; p < passCount; ++p)
        {
            if (entry + p >= stateBitsCount)
                throw new InvalidDataException($"material '{Name}' technique {techniqueType} pass {p}: state bits entry {entry + p} >= {stateBitsCount}");
            uint bits = M.U32(Header + L.Material.stateBitsTable) + (uint)((entry + p) * L.GfxStateBits.Size);
            uint pass = technique + L.MaterialTechnique.passArray + (uint)(p * L.MaterialPass.Size);
            passes.Add(ReadPass(p, pass, M.U32(bits + L.GfxStateBits.loadBits), M.U32(bits + L.GfxStateBits.loadBits + 4)));
        }
        return new T6MaterialTechnique(techniqueType, assets_.CString(M.U32(technique + L.MaterialTechnique.name)),
            M.U16(technique + L.MaterialTechnique.flags), passes);
    }

    /// <summary>
    /// The bytecode of a technique pass's pixel shader (MaterialPixelShader.prog.loadDef: program, programSize), or
    /// null when the material lacks the technique or the pass has no pixel shader.
    /// </summary>
    public byte[]? PixelShaderProgram(int techniqueType, int passIndex)
    {
        if (StateBitsEntry(techniqueType) == NoStateBits || TechniqueSet == 0)
            return null;
        uint technique = M.U32(TechniqueSet + L.MaterialTechniqueSet.techniques + (uint)(techniqueType * 4));
        if (technique == 0 || passIndex < 0 || passIndex >= M.U16(technique + L.MaterialTechnique.passCount))
            return null;
        uint pass = technique + L.MaterialTechnique.passArray + (uint)(passIndex * L.MaterialPass.Size);
        uint ps = M.U32(pass + L.MaterialPass.field2_0x8);
        if (ps == 0)
            return null;
        uint loadDef = ps + L.MaterialPixelShader.prog + L.MaterialPixelShaderProgram.loadDef;
        uint program = M.U32(loadDef + L.GfxPixelShaderLoadDef.program);
        uint size = M.U32(loadDef + L.GfxPixelShaderLoadDef.programSize);
        return program == 0 || size == 0 ? null : M.Span(program, (int)size).ToArray();
    }

    /// <summary>
    /// The bytecode of a technique pass's vertex shader (MaterialVertexShader.prog.loadDef: program, programSize), or
    /// null when the material lacks the technique or the pass has no vertex shader.
    /// </summary>
    public byte[]? VertexShaderProgram(int techniqueType, int passIndex)
    {
        if (StateBitsEntry(techniqueType) == NoStateBits || TechniqueSet == 0)
            return null;
        uint technique = M.U32(TechniqueSet + L.MaterialTechniqueSet.techniques + (uint)(techniqueType * 4));
        if (technique == 0 || passIndex < 0 || passIndex >= M.U16(technique + L.MaterialTechnique.passCount))
            return null;
        uint pass = technique + L.MaterialTechnique.passArray + (uint)(passIndex * L.MaterialPass.Size);
        uint vs = M.U32(pass + L.MaterialPass.vertexShader);
        if (vs == 0)
            return null;
        uint loadDef = vs + L.MaterialVertexShader.prog + L.MaterialVertexShaderProgram.loadDef;
        uint program = M.U32(loadDef + L.GfxVertexShaderLoadDef.program);
        uint size = M.U32(loadDef + L.GfxVertexShaderLoadDef.programSize);
        return program == 0 || size == 0 ? null : M.Span(program, (int)size).ToArray();
    }

    /// <summary>
    /// Every argument of a technique pass in retail order (per-primitive, per-object, then stable), raw: type,
    /// location, size, buffer and u (for a literal the four floats it points at). Evidence for the constants and
    /// samplers a shader program reads; null when the material lacks the technique or pass.
    /// </summary>
    public IReadOnlyList<(T6MaterialArgumentType Type, ushort Location, ushort Size, ushort Buffer, uint Value, float[]? Literal)>?
        RawArguments(int techniqueType, int passIndex)
    {
        if (StateBitsEntry(techniqueType) == NoStateBits || TechniqueSet == 0)
            return null;
        uint technique = M.U32(TechniqueSet + L.MaterialTechniqueSet.techniques + (uint)(techniqueType * 4));
        if (technique == 0 || passIndex < 0 || passIndex >= M.U16(technique + L.MaterialTechnique.passCount))
            return null;
        uint pass = technique + L.MaterialTechnique.passArray + (uint)(passIndex * L.MaterialPass.Size);
        int count = M.U8(pass + L.MaterialPass.perPrimArgCount) + M.U8(pass + L.MaterialPass.perObjArgCount) +
            M.U8(pass + L.MaterialPass.stableArgCount);
        uint args = M.U32(pass + L.MaterialPass.field9_0x14);
        var list = new List<(T6MaterialArgumentType, ushort, ushort, ushort, uint, float[]?)>(count);
        for (int i = 0; i < count; ++i)
        {
            uint a = args + (uint)(i * L.MaterialShaderArgument.Size);
            var type = (T6MaterialArgumentType)M.U16(a + L.MaterialShaderArgument.type);
            uint u = M.U32(a + L.MaterialShaderArgument.u);
            float[]? literal = type is T6MaterialArgumentType.LiteralVertexConst or T6MaterialArgumentType.LiteralPixelConst
                ? [M.F32(u), M.F32(u + 4), M.F32(u + 8), M.F32(u + 12)] : null;
            list.Add((type, M.U16(a + L.MaterialShaderArgument.location), M.U16(a + L.MaterialShaderArgument.size),
                M.U16(a + L.MaterialShaderArgument.buffer), u, literal));
        }
        return list;
    }

    T6MaterialPass ReadPass(int index, uint pass, uint bits0, uint bits1)
    {
        uint vs = M.U32(pass + L.MaterialPass.vertexShader);
        uint ps = M.U32(pass + L.MaterialPass.field2_0x8);
        byte perPrim = M.U8(pass + L.MaterialPass.perPrimArgCount);
        byte perObj = M.U8(pass + L.MaterialPass.perObjArgCount);
        byte stable = M.U8(pass + L.MaterialPass.stableArgCount);
        uint first = M.U32(pass + L.MaterialPass.field9_0x14);
        uint args = first + (uint)((perPrim + perObj) * L.MaterialShaderArgument.Size);
        var dynamic = new List<T6MaterialArgument>(perPrim + perObj);
        for (int i = 0; i < perPrim + perObj; ++i)
        {
            uint a = first + (uint)(i * L.MaterialShaderArgument.Size);
            var type = (T6MaterialArgumentType)M.U16(a + L.MaterialShaderArgument.type);
            dynamic.Add(new T6MaterialArgument(type, M.U16(a + L.MaterialShaderArgument.location),
                M.U16(a + L.MaterialShaderArgument.size), M.U16(a + L.MaterialShaderArgument.buffer),
                M.U32(a + L.MaterialShaderArgument.u), null, null, null));
        }

        int textureCount = M.U8(Header + L.Material.textureCount);
        int constantCount = M.U8(Header + L.Material.constantCount);
        int texDef = 0;
        int vertexConst = 0;
        int pixelConst = 0;
        var list = new List<T6MaterialArgument>(stable);
        for (int i = 0; i < stable; ++i)
        {
            uint a = args + (uint)(i * L.MaterialShaderArgument.Size);
            var type = (T6MaterialArgumentType)M.U16(a + L.MaterialShaderArgument.type);
            ushort location = M.U16(a + L.MaterialShaderArgument.location);
            ushort size = M.U16(a + L.MaterialShaderArgument.size);
            ushort buffer = M.U16(a + L.MaterialShaderArgument.buffer);
            uint u = M.U32(a + L.MaterialShaderArgument.u);
            T6MaterialTexture? texture = null;
            T6MaterialConstant? constant = null;
            float[]? literal = null;
            switch (type)
            {
                case T6MaterialArgumentType.MaterialPixelSampler:
                    texDef = Forward(texDef, textureCount, j => Texture(j).NameHash == u, "sampler", u);
                    texture = Texture(texDef);
                    break;
                case T6MaterialArgumentType.MaterialVertexConst:
                    vertexConst = Forward(vertexConst, constantCount, j => Constant(j).NameHash == u, "vertex constant", u);
                    constant = Constant(vertexConst);
                    break;
                case T6MaterialArgumentType.MaterialPixelConst:
                    pixelConst = Forward(pixelConst, constantCount, j => Constant(j).NameHash == u, "pixel constant", u);
                    constant = Constant(pixelConst);
                    break;
                case T6MaterialArgumentType.LiteralVertexConst:
                case T6MaterialArgumentType.LiteralPixelConst:
                    literal = [M.F32(u), M.F32(u + 4), M.F32(u + 8), M.F32(u + 12)];
                    break;
            }
            list.Add(new T6MaterialArgument(type, location, size, buffer, u, texture, constant, literal));
        }
        return new T6MaterialPass(index, bits0, bits1, vs == 0 ? "" : assets_.CString(M.U32(vs + L.MaterialVertexShader.name)),
            ps == 0 ? "" : assets_.CString(M.U32(ps + L.MaterialPixelShader.name)), perPrim, perObj, stable,
            M.U8(pass + L.MaterialPass.customSamplerFlags), list)
        {
            DynamicArguments = dynamic,
            VertexDecl = ReadVertexDecl(M.U32(pass + L.MaterialPass.vertexDecl)),
            PrecompiledIndex = M.U8(pass + L.MaterialPass.precompiledIndex),
            MaterialType = M.U8(pass + L.MaterialPass.materialType),
        };
    }

    // MaterialVertexDeclaration (116 bytes: streamCount @0, hasOptionalSource @1, isLoaded @2, routing @4 with
    // data[16] {source u8, dest u8} first). Null when the pass has no declaration.
    T6VertexDeclaration? ReadVertexDecl(uint decl)
    {
        if (decl == 0 || decl == 0xffffffff)
            return null;
        uint data = decl + L.MaterialVertexDeclaration.routing + L.MaterialVertexStreamRouting.data;
        var routing = new (byte Source, byte Dest)[M.U8(decl + L.MaterialVertexDeclaration.streamCount)];
        if (routing.Length > 16)
            throw new InvalidDataException($"vertex declaration streamCount {routing.Length} exceeds 16 routing entries");
        for (int i = 0; i < routing.Length; ++i)
            routing[i] = (M.U8(data + (uint)(i * 2)), M.U8(data + (uint)(i * 2) + 1));
        return new T6VertexDeclaration(M.U8(decl + L.MaterialVertexDeclaration.streamCount),
            M.U8(decl + L.MaterialVertexDeclaration.hasOptionalSource), routing);
    }

    /// <summary>The technique set's worldVertFormat byte (0 when the material has no technique set).</summary>
    public byte WorldVertFormat => TechniqueSet == 0 ? (byte)0 : M.U8(TechniqueSet + L.MaterialTechniqueSet.worldVertFormat);

    /// <summary>Per-image facts of a material texture as stored in the GfxImage header: mapType, semantic, size, level
    /// count, and the DXGI format, flags and levelCount recorded by Load_Texture (<see cref="XAssetDatabase.TextureLoad"/>).
    /// Null for a texture without an image.</summary>
    public T6ImageInfo? ImageInfo(T6MaterialTexture texture) =>
        texture.Image == 0 ? null : assets_.ImageInfo(texture.Image)! with { Name = texture.ImageName };

    int Forward(int start, int count, Func<int, bool> matches, string what, uint hash)
    {
        for (int j = start; j < count; ++j)
        {
            if (matches(j))
                return j;
        }
        throw new InvalidDataException($"material '{Name}': no {what} of hash 0x{hash:X8} at or after table entry {start} of {count}");
    }
}

public sealed partial class T6UiAssets
{
    /// <summary>
    /// Material_Register_FastFile (server 0x008a10c0, CIL85:899): DB_FindXAssetHeader(ASSET_TYPE_MATERIAL, name); a
    /// missing material becomes a default stub (a copy of $default).
    /// </summary>
    public T6UiMaterial RegisterMaterial(string name) => new(this, db_.FindXAssetHeader(XAssetType.Material, name));

    /// <summary>A material by its header address (e.g. a Font_s or FontIconEntry pointer).</summary>
    public T6UiMaterial MaterialAt(uint header) =>
        header == 0 ? throw new ArgumentException("null material", nameof(header)) : new T6UiMaterial(this, header);

    /// <summary>Per-image facts of a live GfxImage header and its recorded Load_Texture def, or null when image is 0.</summary>
    public T6ImageInfo? ImageInfo(uint image)
    {
        if (image == 0)
            return null;
        string name = db_.AssetName(XAssetType.Image, image);
        if (name.StartsWith(','))
            name = name[1..];
        var load = db_.TextureLoad(image);
        return new T6ImageInfo(name, Memory.U8(image + L.GfxImage.mapType), Memory.U8(image + L.GfxImage.semantic),
            Memory.U16(image + L.GfxImage.width), Memory.U16(image + L.GfxImage.height), Memory.U16(image + L.GfxImage.depth),
            Memory.U8(image + L.GfxImage.levelCount), load is null ? 0u : (uint)load.Format, load?.Flags ?? 0u, load?.LevelCount ?? 0u);
    }
}
