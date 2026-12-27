namespace T6.Content;

/// <summary>
/// One row of the retail <c>infoParms</c> table (<c>infoParm_t</c>, 20 bytes: name, clearSolid, surfaceFlags,
/// contents, toolFlags).
/// </summary>
public readonly record struct T6InfoParm(string Name, int ClearSolid, uint SurfaceFlags, uint Contents, uint ToolFlags);

/// <summary>
/// T6 surface types and collision classes (T6ExtractionSpec.md section 4). The surface type of a collision surface is
/// the 6-bit field <c>(sflags &gt;&gt; 20) &amp; 0x3f</c> of its <c>surfaceFlags</c>; types 1..31 are named by
/// <c>infoParms[type - 1]</c>, every other value is "default" (<see cref="SurfaceTypeName"/>). The provider publishes
/// these names as the world's physical surfaces (Ferrite's UE EPhysicalSurface table): SurfaceType<i>k</i> is retail
/// type <i>k</i>.
/// </summary>
public static class T6SurfaceTypes
{
    /// <summary>
    /// t6mp <c>infoParms</c> at 0x00d64520 (66 rows and a null terminator; identical in CoDMPServer_s_PC at 0x00bc5770),
    /// transcribed in retail order. Rows 0..30 are the surface types 1..31.
    /// </summary>
    public static readonly T6InfoParm[] InfoParms =
    [
        new("bark", 0, 0x100000, 0x0, 0x0),
        new("brick", 0, 0x200000, 0x0, 0x0),
        new("carpet", 0, 0x300000, 0x0, 0x0),
        new("cloth", 0, 0x400000, 0x0, 0x0),
        new("concrete", 0, 0x500000, 0x0, 0x0),
        new("dirt", 0, 0x600000, 0x0, 0x0),
        new("flesh", 0, 0x700000, 0x0, 0x0),
        new("foliage", 1, 0x800000, 0x2, 0x0),
        new("glass", 1, 0x900000, 0x10, 0x0),
        new("grass", 0, 0xA00000, 0x0, 0x0),
        new("gravel", 0, 0xB00000, 0x0, 0x0),
        new("ice", 0, 0xC00000, 0x0, 0x0),
        new("metal", 0, 0xD00000, 0x0, 0x0),
        new("mud", 0, 0xE00000, 0x0, 0x0),
        new("paper", 0, 0xF00000, 0x0, 0x0),
        new("plaster", 0, 0x1000000, 0x0, 0x0),
        new("rock", 0, 0x1100000, 0x0, 0x0),
        new("sand", 0, 0x1200000, 0x0, 0x0),
        new("snow", 0, 0x1300000, 0x0, 0x0),
        new("water", 1, 0x1400000, 0x20, 0x0),
        new("wood", 0, 0x1500000, 0x0, 0x0),
        new("asphalt", 0, 0x1600000, 0x0, 0x0),
        new("ceramic", 0, 0x1700000, 0x0, 0x0),
        new("plastic", 0, 0x1800000, 0x0, 0x0),
        new("rubber", 0, 0x1900000, 0x0, 0x0),
        new("cushion", 0, 0x1A00000, 0x0, 0x0),
        new("fruit", 0, 0x1B00000, 0x0, 0x0),
        new("paintedmetal", 0, 0x1C00000, 0x0, 0x0),
        new("player", 0, 0x1D00000, 0x0, 0x0),
        new("tallgrass", 0, 0x1E00000, 0x0, 0x0),
        new("riotshield", 0, 0x1F00000, 0x0, 0x0),
        new("opaqueglass", 0, 0x900000, 0x0, 0x0),
        new("clipmissile", 1, 0x0, 0x80, 0x0),
        new("ai_nosight", 1, 0x0, 0x1000, 0x0),
        new("clipshot", 1, 0x0, 0x2000, 0x0),
        new("playerclip", 1, 0x0, 0x10000, 0x0),
        new("monsterclip", 1, 0x0, 0x20000, 0x0),
        new("vehicleclip", 1, 0x0, 0x200, 0x0),
        new("itemclip", 1, 0x0, 0x400, 0x0),
        new("noDrop", 1, 0x0, 0x80000000, 0x0),
        new("nonSolid", 1, 0x4000, 0x0, 0x0),
        new("detail", 0, 0x0, 0x8000000, 0x0),
        new("structural", 0, 0x0, 0x10000000, 0x0),
        new("portal", 1, 0x80000000, 0x0, 0x0),
        new("canShootClip", 0, 0x0, 0x40, 0x0),
        new("origin", 1, 0x0, 0x0, 0x4),
        new("sky", 0, 0x4, 0x800, 0x0),
        new("noCastShadow", 0, 0x40000, 0x0, 0x0),
        new("onlyCastShadow", 0, 0x80000, 0x0, 0x0),
        new("physicsGeom", 0, 0x0, 0x0, 0x400),
        new("lightPortal", 0, 0x0, 0x0, 0x2000),
        new("caulk", 0, 0x1000, 0x0, 0x0),
        new("areaLight", 0, 0x8000, 0x0, 0x0),
        new("slick", 0, 0x2, 0x0, 0x0),
        new("noImpact", 0, 0x10, 0x0, 0x0),
        new("noMarks", 0, 0x20, 0x0, 0x0),
        new("noPenetrate", 0, 0x100, 0x0, 0x0),
        new("ladder", 0, 0x8, 0x0, 0x0),
        new("noDamage", 0, 0x1, 0x0, 0x0),
        new("mantleOn", 0, 0x4000000, 0x1000000, 0x0),
        new("mantleOver", 0, 0x8000000, 0x1000000, 0x0),
        new("mount", 0, 0x10000000, 0x1000000, 0x0),
        new("noSteps", 0, 0x2000, 0x0, 0x0),
        new("noDraw", 0, 0x80, 0x0, 0x0),
        new("noReceiveDynamicShadow", 0, 0x800, 0x0, 0x0),
        new("noDlight", 0, 0x20000, 0x0, 0x0),
    ];

    /// <summary>Surface types 1..31 (Com_SurfaceTypeToName's valid range).</summary>
    public const int NamedSurfaceTypeCount = 31;

    /// <summary>The surface type field of a surface's flags (the <c>sflags &gt;&gt; 0x14 &amp; 0x3f</c> retail callers pass).</summary>
    public static int SurfaceType(uint surfaceFlags) => (int)((surfaceFlags >> 20) & 0x3f);

    // ===== t6mp 0064e8f0: Com_SurfaceTypeToName (server 00708b20) =====
    /// <summary><c>type - 1 &lt; 0x1f ? infoParms[type - 1].name : "default"</c>.</summary>
    public static string SurfaceTypeName(int type) =>
        unchecked((uint)(type - 1)) < 0x1f ? InfoParms[type - 1].Name : "default";

    /// <summary>
    /// The provider's physical surface table: the names of SurfaceType1..SurfaceType31 (retail types 1..31). Retail
    /// type 0 and 32..63 are Ferrite's SurfaceType_Default (physicalSurface 0), as Com_SurfaceTypeToName names them
    /// all "default".
    /// </summary>
    public static IReadOnlyList<string> PhysicalSurfaceNames { get; } =
        Enumerable.Range(1, NamedSurfaceTypeCount).Select(SurfaceTypeName).ToArray();

    /// <summary>The Ferrite physical surface index of a retail surface: its type when named, else 0 (Default).</summary>
    public static int PhysicalSurface(uint surfaceFlags)
    {
        int type = SurfaceType(surfaceFlags);
        return type >= 1 && type <= NamedSurfaceTypeCount ? type : 0;
    }

    // T6 contents bits (infoParms above; T6ExtractionSpec.md section 4).
    public const uint ContentsSolid = 0x1;
    public const uint ContentsGlass = 0x10;
    public const uint ContentsWater = 0x20;
    public const uint ContentsPlayerClip = 0x10000;
    public const uint ContentsMonsterClip = 0x20000;

    // Ferrite engine object types (Ferrite.Managed.CollisionObjectTypes / PhysicsContents).
    const uint FerriteSolid = 0x1, FerriteWindow = 0x2, FerriteWater = 0x20, FerritePlayerClip = 0x10000,
        FerriteMonsterClip = 0x20000;

    /// <summary>
    /// The engine object types of a T6 collision surface: the T6 classes the engine itself simulates (a walking pawn is
    /// blocked by SOLID, GLASS and PLAYERCLIP, retail's player-solid 0x10011; water is a volume; MONSTERCLIP blocks
    /// only non-player pawns). Every other T6 class (clipshot, clipmissile, vehicleclip, itemclip, ai_nosight, foliage,
    /// sky, mantle, ...) has no engine meaning and is carried only by the raw contents word the provider publishes
    /// beside it (gameContents), which queries select with their contents mask.
    /// </summary>
    public static uint EngineObjectTypes(uint contents) =>
        ((contents & ContentsSolid) != 0 ? FerriteSolid : 0) |
        ((contents & ContentsGlass) != 0 ? FerriteWindow : 0) |
        ((contents & ContentsWater) != 0 ? FerriteWater : 0) |
        ((contents & ContentsPlayerClip) != 0 ? FerritePlayerClip : 0) |
        ((contents & ContentsMonsterClip) != 0 ? FerriteMonsterClip : 0);
}
