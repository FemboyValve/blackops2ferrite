using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

// The format-neutral model the T6Content provider publishes to Ferrite. The extraction layers
// (T6WorldExtractor, T6MaterialExtractor, T6ImageSource) fill it from a LoadedZone; the provider
// (T6ContentPlugin) only serialises it into WJ01/SJ01/MJ01/TJ01 documents. Units are T6 world units
// (inches, Z-up), which Ferrite consumes unchanged.

/// <summary>One render vertex: position, unit normal, base-layer texture coordinate, optional baked-light UV,
/// and the retail <c>GfxColor</c> (R8G8B8A8_UNORM bytes R, G, B, A; opaque white when the source has none).</summary>
public readonly record struct T6Vertex(Vector3 Position, Vector3 Normal, Vector2 TexCoord,
    Vector2 LightmapCoord = default, float LightmapWeight = 0,
    byte R = 255, byte G = 255, byte B = 255, byte A = 255, Vector4 Tangent = default, uint SourcePackedTangent = 0, float SourceBinormalSign = 0)
{
    /// <summary>Decoded static-model tangent; raw source packed tangent and binormal sign are retained independently.
    /// Default means no authored stream. World serialization does not publish these fields.</summary>
    public bool HasTangent => Tangent != default;
    /// <summary>Whether the vertex carries a colour other than opaque white (an SJ01 v2 colour stream entry).</summary>
    public bool HasColor => R != 255 || G != 255 || B != 255 || A != 255;
}

/// <summary>
/// A run of global indices drawn with one material (T6 material asset name). <c>CullDistance</c> is the retail draw
/// distance in world units of a baked static-model section (T6WorldGeometry.RetailCullDistance, measured from the
/// section's world bounds); 0 = never distance-culled (a true BSP surface, or a placement retail never draws).
/// <c>PrimaryLight</c> is the stable id (the primary light index, <see cref="T6WorldLight.StableId"/>) of the one
/// published light retail lights the surface with (GfxSurface.primaryLightIndex, or the baked placement's
/// GfxStaticModelDrawInst.primaryLightIndex), resolved by <see cref="T6PrimaryLightAssignment"/>; 0 = none (the
/// lightmap and the engine sun only), written as WJ01 version 21 <c>surfaces[].primaryLight</c>.
/// </summary>
public sealed record T6Surface(uint FirstIndex, uint IndexCount, string Material, float CullDistance = 0f,
    uint PrimaryLight = 0);

/// <summary>
/// Renderer-neutral baked lighting in the engine's LIT1 terms (WJ01 version 24 <c>bakedLightmap</c>), directional:
/// <see cref="AtlasA"/> is RGBA16F little-endian, RGB the mean irradiance E0 = pi * (base + 0.5 * directional * |t|)
/// and A the retail layer 2 baked primary-light / sun visibility in [0, 1]; <see cref="AtlasB"/> is RGBA8 with the
/// world-space luma direction encoded as <c>d * 0.5 + 0.5</c> in RGB and 255 in A. Vertex coordinates address both atlases.
/// </summary>
public sealed record T6LightmapAtlas(int Width, int Height, byte[] AtlasA, byte[] AtlasB);

/// <summary>
/// A collision triangle in world space with its T6 contents bits and surface flags (a terrain partition triangle takes
/// both from its aabb tree's ClipMaterial, as the retail trace reports them). Terrain also retains the source
/// partition/triangle indices and CM's three raw edge-walkability bits (0 B-C, 1 C-A, 2 A-B);
/// -1 indices identify flat-brush fallback triangles. The WJ01 writer permutes these to its generic edge order.
/// </summary>
public readonly record struct T6CollisionTriangle(Vector3 A, Vector3 B, Vector3 C, uint Contents,
    uint SurfaceFlags = 0, int PartitionIndex = -1, int TriangleIndex = -1, byte EdgeWalkableMask = 0);

/// <summary>
/// One face of a <see cref="T6CollisionHull"/>: a convex polygon wound counter-clockwise about its outward normal, and
/// the surface flags a trace reports when it hits that face (CM_TraceThroughBrush's lead side).
/// </summary>
public sealed record T6CollisionHullFace(Vector3[] Points, uint SurfaceFlags);

/// <summary>
/// A brush as a convex hull (T6ExtractionSpec.md section 4): the hull of cbrush_t.verts, the brush contents, the
/// surface flags retail's player trace reports for the whole brush (get_material_from_brush) and its faces.
/// </summary>
public sealed record T6CollisionHull(int Brush, Vector3[] Points, uint Contents, uint SurfaceFlags,
    List<T6CollisionHullFace> Faces);

/// <summary>One original CM brush plane, including the flags used by CM_TraceThroughBrush.</summary>
public readonly record struct T6CmBrushPlane(Vector3 Normal, float Distance,
    uint ContentsFlags, uint SurfaceFlags);

/// <summary>
/// The source cbrush_t planes in retail traversal order: six axial mins/maxs planes,
/// then sides[0..numsides). This is kept separate from Ferrite's convex hull,
/// which is not a replacement for the CM capsule trace.
/// </summary>
public sealed record T6CmBrush(int Brush, Vector3 Mins, Vector3 Maxs, uint Contents,
    T6CmBrushPlane[] AxialPlanes, T6CmBrushPlane[] SidePlanes);

/// <summary>
/// One section of a static mesh: a run of mesh-local indices drawn with one material (one XSurface of LOD 0).
/// </summary>
public sealed record T6MeshSection(uint FirstIndex, uint IndexCount, string Material);

/// <summary>
/// A static model's LOD 0 geometry in model space (R_SkinStaticModelsCameraForLod 0x008b8920): one section per drawn
/// XSurface, with the section's vertices decoded from its GfxPackedVertex array. Published once per XModel and placed
/// by <see cref="T6StaticMeshInstance"/>s.
/// </summary>
public sealed class T6StaticMesh
{
    /// <summary>The XModel asset name.</summary>
    public required string Name { get; init; }
    public List<T6Vertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];
    public List<T6MeshSection> Sections { get; } = [];
    /// <summary>
    /// XModel lodInfo[0].dist, the largest adjusted view distance at which LOD 0 is drawn, or null when the mesh has a
    /// single LOD or the authored distances are not strictly increasing (the engine then derives its own).
    /// </summary>
    public float? Distance { get; set; }
    /// <summary>LODs 1..N (lodInfo[1..numLods)) in order of decreasing detail; empty for a single-LOD model.</summary>
    public List<T6StaticMeshLod> Lods { get; } = [];
    /// <summary>
    /// The largest authored lodInfo[i].dist over every retail LOD (numLods, including any the mesh does not publish):
    /// XModelGetLodForDist 00723750 finds a LOD only while the scaled view distance is below one of them, so beyond it
    /// the model is not drawn (its LOD cull-out). Single-LOD models have one (the default XModel "void": 7560.7).
    /// Not positive when no LOD has a positive distance (never drawn).
    /// </summary>
    public float LodCullOutDistance { get; set; }
}

/// <summary>One additional LOD of a <see cref="T6StaticMesh"/>; <see cref="Distance"/> is lodInfo[i].dist or null.</summary>
public sealed class T6StaticMeshLod
{
    public float? Distance { get; set; }
    public List<T6Vertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];
    public List<T6MeshSection> Sections { get; } = [];
}

/// <summary>
/// A rigid, uniformly scaled placement of a <see cref="T6StaticMesh"/> (GfxStaticModelDrawInst.placement):
/// <c>world = Origin + Scale * (x * Forward + y * Left + z * Up)</c> for a model-space point (x, y, z), where Forward,
/// Left and Up are the placement's axis[0], axis[1] and axis[2] (R_DrawStaticModelDrawSurfPlacement 0x008ee610).
/// </summary>
/// <remarks>
/// The trailing members carry the scene-render data of a placed GfxStaticModelDrawInst: <c>SourceIndex</c> is its
/// index in dpvs.smodelDrawInsts (-1 for an instance that is not one, such as the sky); <c>CullDistance</c> is the
/// retail draw distance in world units, min(cullDist, the placed model's LOD cull-out * max(scale, 1))
/// (T6WorldGeometry.RetailCullDistance; 0 = unset); <c>CastShadow</c> is false when dpvs.smodelCastsShadow clears the
/// model (null = unknown, casting); <c>PlacedStatic</c> marks a placed static model (mobility Static);
/// <c>PrimaryLight</c> is the stable id of the published light the placement is lit by
/// (GfxStaticModelDrawInst.primaryLightIndex through <see cref="T6PrimaryLightAssignment"/>; 0 = none), written as
/// WJ01 version 21 <c>staticMeshInstances[].primaryLight</c>; <c>Lighting</c> is the placement's retail model lighting
/// (<see cref="T6LightGrid.SampleStaticModel"/>; null = none, e.g. the sky), written as WJ01 version 13
/// <c>staticMeshInstances[].lighting</c>.
/// </remarks>
public readonly record struct T6StaticMeshInstance(string Mesh, Vector3 Origin, Vector3 Forward, Vector3 Left,
    Vector3 Up, float Scale, int SourceIndex = -1, float CullDistance = 0f, bool? CastShadow = null,
    bool PlacedStatic = false, uint PrimaryLight = 0, T6InstanceLighting? Lighting = null);

/// <summary>
/// The model lighting retail draws one static-model placement with (G-B14j; <see cref="T6LightGrid.SampleStaticModel"/>:
/// R_SetAllStaticModelLighting 008cd6c0, R_SetStaticModelLightingConsts 008cd120, R_SetReflectionProbe 008e0b70), in the
/// shape of the skeletal SetDirectionalLighting payload and the WJ01 version 13 <c>lighting</c> record:
/// <see cref="Texels"/> the 64 RGBA8 texels of the 4x4x4 model-lighting block (R low byte; the eight interior texels 0),
/// <see cref="PrimaryLightVisibility"/> visibility / 255, <see cref="ReflectionCubeImage"/> the T6 image name of the
/// placement's reflection probe cube (published as its TextureCube identity; null when the probe has no image),
/// <see cref="SphericalHarmonics"/> six rows (0..2 the quantized model SH, 3..5 the probe's lightingSH) and the world sun.
/// </summary>
public sealed record T6InstanceLighting(uint[] Texels, float PrimaryLightVisibility, string? ReflectionCubeImage,
    Vector4[] SphericalHarmonics, Vector3 SunDirection, Vector3 SunRadiance);

/// <summary>
/// A map's world: render geometry (world surfaces plus the static-model placements that cannot be instanced, baked
/// in), the static meshes and their instances, player collision, and the map entity list (first entry is
/// worldspawn).
/// </summary>
public sealed class T6World
{
    public required string MapName { get; init; }
    public List<T6Vertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];
    public List<T6Surface> Surfaces { get; } = [];
    public T6LightmapAtlas? LightmapAtlas { get; set; }
    public List<T6CollisionTriangle> Collision { get; } = [];
    /// <summary>The world model's brushes as convex hulls (every contents class).</summary>
    public List<T6CollisionHull> CollisionHulls { get; } = [];
    /// <summary>Original world-model CM brush planes, including vertex-less brushes.</summary>
    public List<T6CmBrush> CmBrushes { get; } = [];
    /// <summary>The "t6.clipmap" provider query data (T6ClipMapBlob, Docs/T6ClipMapQueryData.md).</summary>
    public byte[]? ClipMapQueryData { get; set; }
    public List<IReadOnlyDictionary<string, string>> Entities { get; } = [];
    /// <summary>The static meshes the instances place, by XModel name (T6 asset names are case-insensitive).</summary>
    public Dictionary<string, T6StaticMesh> StaticMeshes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<T6StaticMeshInstance> StaticMeshInstances { get; } = [];
    /// <summary>Complete retained source placement catalogue, including unresolved assets.</summary>
    public T6WorldPlacementCatalog? PlacementCatalog { get; internal set; }
    /// <summary>Explicit neutral deferred contract: catalogue rows are not resident model products.</summary>
    public bool DeferredStaticPlacements { get; internal set; }
    /// <summary>The map's sky (GfxWorld.skyBoxModel reduced to a world sky material), or null.</summary>
    public T6Sky? Sky { get; set; }
    /// <summary>
    /// The map's sun (GfxWorld.sunParse.initWorldSun through R_InterpretSunLightParseParamsIntoLights, T6WorldSky.ReadSun),
    /// published as the WJ01 version 22 <c>directionalLight</c> unless <see cref="T6WorldSun.Unsupported"/> names why
    /// retail would not take the authored values (then no record is written and the extractor logs it). Null only for
    /// a hand-built world.
    /// </summary>
    public T6WorldSun? Sun { get; set; }
    /// <summary>The map's static visibility (cells, portals, caster cells, occluders) mapped onto <see cref="StaticMeshInstances"/>, or null.</summary>
    public T6WorldVisibility? Visibility { get; set; }
    /// <summary>Where the source world surfaces and baked static models landed in <see cref="Surfaces"/> (set by the extractor, read by the visibility export).</summary>
    internal T6WorldSurfaceOrigins? SurfaceOrigins { get; set; }
    /// <summary>The map's primary lights (T6WorldLights), published as WJ01 version 11 <c>lights</c>.</summary>
    public List<T6WorldLight> Lights { get; } = [];

    /// <summary>Every material the world draws with: its surfaces' and its static meshes' LOD 0 sections'.</summary>
    public IEnumerable<string> DrawnMaterials =>
        Surfaces.Select(s => s.Material).Concat(StaticMeshes.Values.SelectMany(m => m.Sections).Select(s => s.Material))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Materials only the lower static-mesh LODs draw with. Optional: a LOD whose material cannot be published is
    /// dropped (fail open) rather than failing the world.
    /// </summary>
    public IEnumerable<string> LodMaterials =>
        StaticMeshes.Values.SelectMany(m => m.Lods).SelectMany(l => l.Sections).Select(s => s.Material)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(DrawnMaterials, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The map's sky (T6WorldSky): the skybox XModel as a static mesh, its one material, the cube image and sampler state
/// that material samples, whether its pass culls (<see cref="TwoSided"/> when GFXS0_CULL_NONE), and the material
/// constants its retail programs read (skyBoxRotationSize, skyColorParms), and the map's sun exposure (GfxWorld
/// sunParse.initWorldSun.exposure, the refdef exposure outside any exposure volume). Published as a static mesh
/// instance whose material is an Unlit, IsSky Ferrite material running the transcribed retail programs (T6SkyShader).
/// </summary>
public sealed record T6Sky(string Model, string Material, string CubeImage, byte SamplerState, bool TwoSided,
    float[] SkyBoxRotationSize, float[] SkyColorParms, float Exposure, T6StaticMesh Mesh);

/// <summary>
/// The map's world sun (T6WorldSky.ReadSun): the authored GfxWorld.sunParse.initWorldSun values (<see cref="Angles"/>
/// pitch / yaw / roll in degrees, <see cref="SunCd"/> rgb + intensity, <see cref="Exposure"/>) and the sun GfxLight
/// R_InterpretSunLightParseParamsIntoLights (008a8a20) derives from them: <see cref="Direction"/> = (cos p cos y,
/// cos p sin y, -sin p), pointing from the scene toward the sun (GfxLight.dir), and <see cref="Radiance"/> =
/// sunCd.rgb * sunCd.w (GfxLight.diffuseColor.rgb, the lit programs' sunDiffuse). <see cref="Unsupported"/> is null
/// when retail takes the authored values, else why it does not (R_CopyParseParamsToDvars round trip; the world then
/// publishes no sun record).
/// </summary>
public sealed record T6WorldSun(Vector3 Angles, Vector4 SunCd, float Exposure, Vector3 Direction, Vector3 Radiance,
    string? Unsupported);

/// <summary>Retail RGB blend mode decoded from <c>GfxStateBits.loadBits[0]</c> and <c>loadBits[1]</c>.</summary>
public enum T6MaterialBlendMode
{
    Opaque,
    Masked,
    Translucent,
    Additive,
    Modulate,
    AlphaComposite,
}

/// <summary>
/// Render policy of one T6 material (retail state bits reduced to what Ferrite's MJ01 carries). <see cref="Sky"/> is
/// set for the world's sky material, which is published as a sky material over its cube image instead.
/// </summary>
public sealed record T6MaterialInfo(string Name, string? ColorImage, bool Translucent, float? AlphaCutoff, bool NoCull,
    T6Sky? Sky = null, T6TileBlendMaterial? TileBlend = null, T6LprobeMaterial? Lprobe = null, int Technique = -1,
    T6MaterialBlendMode BlendMode = T6MaterialBlendMode.Opaque, bool WaterFallback = false);

/// <summary>Six decoded RGBA8 cube faces (mip 0) in D3D face order +X, -X, +Y, -Y, +Z, -Z.</summary>
public sealed record T6DecodedCube(int Size, byte[][] Faces, byte[][][]? Mips = null);

/// <summary>A decoded RGBA8 image (mip 0, row-major, top row first).</summary>
public sealed record T6DecodedImage(int Width, int Height, byte[] Rgba);
