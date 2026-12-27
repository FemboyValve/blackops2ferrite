using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Retail distance attenuation profile for WJ01 version 14 <c>attenuation</c> (<c>model: "windowed"</c>):
/// R_SetLightProperties (t6zm 008f28a0) code constants 5.zw / 6.zw and 2.w (<c>falloff</c> and <c>dAttenuation</c>).
/// </summary>
public sealed record T6WorldLightAttenuation(bool SpotAxis, float InverseSquareScale, float FadeInStart,
    float FadeInEnd, float FadeOutStart, float FadeOutEnd);

/// <summary>
/// Retail spot superellipse cone window for WJ01 version 15 <c>cone</c> (<c>shape: "superellipse"</c>):
/// R_SetLightProperties (t6zm 008f28a0) <c>aAbB</c> and <c>roundness</c> (0 for SPOT_SQUARE).
/// </summary>
public sealed record T6WorldLightCone(float InnerWidth, float OuterWidth, float InnerHeight, float OuterHeight,
    float Roundness);

/// <summary>
/// Retail projected light cookie for WJ01 version 17 <c>cookie</c>: <c>defName</c> LightDef attenuation image and
/// <c>cookieControl0..2</c> UV transform (G-ELIGHT2c sign-conjugated for Ferrite's Y = cross(D, X) projection).
/// </summary>
public sealed record T6WorldLightCookie(string Texture, Vector2 Scale, Vector2 Shear, Vector2 Offset,
    Vector2 ScrollRate, Vector2 RotationPivot, float Rotation, float RotationRate);

/// <summary>
/// One retail primary light published as a WJ01 world light (docs/managed_world_lights.md). The values are
/// the ones the retail renderer holds for primary light <see cref="StableId"/> after R_InitPrimaryLights (t6zm
/// 008a8b80): the zone's ComPrimaryLight copied field by field into GfxLight (ghidra_types.h GfxLight, 0x160 bytes).
/// </summary>
/// <param name="StableId">The primary light index (comWorld.primaryLights / refdef.primaryLights slot).</param>
/// <param name="Spot">GfxLight.type 2..4 (SPOT, SPOT_SQUARE, SPOT_ROUND); false is type 5 (OMNI).</param>
/// <param name="Direction">The spot's aim, -GfxLight.dir (GfxLight.dir points from the lit surface to the light:
/// SP_light t6mp 005690d0 takes the entity's angles from -dir and CG_PrimaryLight 00436ff0 rebuilds dir as
/// -AngleVectors(angles)). Zero for an omni light.</param>
/// <param name="Color">GfxLight.diffuseColor.rgb: what R_SetLightProperties (008f28a0) uploads as code constant 1,
/// the light colour the lit techniques read. Linear radiance in the lightmap's units (before hdrControl0).</param>
/// <param name="OuterConeAngle">acos(cosHalfFovOuter) in degrees (a half angle); 0 for an omni light.</param>
/// <param name="InnerConeAngle">acos(cosHalfFovInner) in degrees (a half angle); 0 for an omni light.</param>
/// <param name="Movable">The light can move (CG_PrimaryLight: translationLimit &gt; 0 or rotationLimit &lt; 1).</param>
/// <param name="ShadowResolution">dx.spotShadowPartition = 512 &lt;&lt; sm_spotQuality for a shadowed light, else 0.</param>
public sealed record T6WorldLight(int StableId, bool Spot, Vector3 Position, Vector3 Direction, Vector3 Color,
    float Radius, float OuterConeAngle, float InnerConeAngle, bool Movable, bool CastShadows, int ShadowResolution,
    byte Type, short CullDist, byte Exponent,
    T6WorldLightAttenuation? Attenuation = null, T6WorldLightCone? Cone = null, T6WorldLightCookie? Cookie = null);

/// <summary>How a retail primary light index (GfxSurface / GfxStaticModelDrawInst .primaryLightIndex) maps to WJ01.</summary>
public enum T6PrimaryLightClass
{
    /// <summary>Index 0: the "no light" slot (the lightmap only). Published as primaryLight 0.</summary>
    None,
    /// <summary>The sun's slot (GfxWorld.sunPrimaryLightIndex): the sun is the engine's directional light, not a WJ01 light.
    /// Published as primaryLight 0.</summary>
    Sun,
    /// <summary>A published light: primaryLight = its stable id (the index).</summary>
    Explicit,
    /// <summary>A light index below primaryLightCount that <see cref="T6WorldLights.Read"/> omitted (PORT-OMITTED line).
    /// Published as primaryLight 0.</summary>
    Omitted,
    /// <summary>An index at or beyond GfxWorld.primaryLightCount (retail's 0xff "no light" default). Published as 0.</summary>
    OutOfRange,
}

/// <summary>Per-class tallies of resolved primary light indices (one per surface / baked placement / instance).</summary>
public sealed class T6PrimaryLightClassCounts
{
    readonly int[] counts = new int[Enum.GetValues<T6PrimaryLightClass>().Length];

    public int this[T6PrimaryLightClass @class] => counts[(int)@class];
    public int Total => counts.Sum();
    internal void Add(T6PrimaryLightClass @class) => ++counts[(int)@class];

    /// <summary>"none N, sun N, explicit N, omitted N, out-of-range N" for the export log.</summary>
    public override string ToString() =>
        $"none {this[T6PrimaryLightClass.None]}, sun {this[T6PrimaryLightClass.Sun]}, explicit {this[T6PrimaryLightClass.Explicit]}, " +
        $"omitted {this[T6PrimaryLightClass.Omitted]}, out-of-range {this[T6PrimaryLightClass.OutOfRange]}";
}

/// <summary>
/// Maps a retail per-surface / per-instance primary light index to the WJ01 stable id that surface publishes
/// (version 21 <c>primaryLight</c>, G8). Retail lights each surface with exactly one primary light, chosen offline
/// (R_AddAllBspDrawSurfacesCamera 008d9ae0 copies GfxSurface.primaryLightIndex into the draw-surf key,
/// R_SkinStaticModelsCameraForLod 008b8920 does the same with GfxStaticModelDrawInst.primaryLightIndex; the back end
/// selects the lit technique and light constants from it, R_GetTechType 008ed860 / R_SetShadowableLight 008f2ff0).
/// <list type="bullet">
/// <item>0 -&gt; 0: slot 0 is "no light" (every consumer skips shadowable light index 0).</item>
/// <item>the sun's slot -&gt; 0: the sun is the engine's directional light, published by the sky / view path, not a WJ01
/// light; the surface keeps the lightmap and the engine sun.</item>
/// <item>a published light -&gt; its stable id (T6WorldLights.Read sets stable id = primary light index).</item>
/// <item>a light <see cref="T6WorldLights.Read"/> omitted (non spot/omni type, radius &lt;= 0, bad cone) -&gt; 0 with a
/// PORT-OMITTED line per distinct index (<see cref="OmittedLines"/>).</item>
/// <item>an index at or beyond primaryLightCount (0xff default) -&gt; 0.</item>
/// </list>
/// </summary>
public sealed class T6PrimaryLightAssignment
{
    readonly HashSet<int> published;
    readonly uint primaryLightCount;
    readonly uint sunIndex;
    readonly SortedDictionary<int, int> omittedUses = new();

    /// <param name="primaryLightCount">GfxWorld.primaryLightCount (slot 0 and the sun included).</param>
    /// <param name="sunIndex">GfxWorld.sunPrimaryLightIndex.</param>
    /// <param name="lights">The lights <see cref="T6WorldLights.Read"/> published.</param>
    public T6PrimaryLightAssignment(uint primaryLightCount, uint sunIndex, IEnumerable<T6WorldLight> lights)
    {
        ArgumentNullException.ThrowIfNull(lights);
        this.primaryLightCount = primaryLightCount;
        this.sunIndex = sunIndex;
        published = lights.Select(light => light.StableId).ToHashSet();
    }

    /// <summary>The class of a retail index without recording it.</summary>
    public T6PrimaryLightClass Classify(uint retailIndex)
    {
        if (retailIndex == 0) return T6PrimaryLightClass.None;
        if (retailIndex >= primaryLightCount) return T6PrimaryLightClass.OutOfRange;
        if (retailIndex == sunIndex) return T6PrimaryLightClass.Sun;
        return published.Contains((int)retailIndex) ? T6PrimaryLightClass.Explicit : T6PrimaryLightClass.Omitted;
    }

    /// <summary>The WJ01 stable id for <paramref name="retailIndex"/> (0 = none), tallied into <paramref name="counts"/>.</summary>
    public uint Resolve(uint retailIndex, T6PrimaryLightClassCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        T6PrimaryLightClass @class = Classify(retailIndex);
        counts.Add(@class);
        if (@class == T6PrimaryLightClass.Omitted)
            omittedUses[(int)retailIndex] = omittedUses.GetValueOrDefault((int)retailIndex) + 1;
        return @class == T6PrimaryLightClass.Explicit ? retailIndex : 0u;
    }

    /// <summary>One PORT-OMITTED line per omitted light index that a surface or placement named.</summary>
    public IEnumerable<string> OmittedLines() => omittedUses.Select(use =>
        $"PORT-OMITTED primary light {use.Key} assignment: {use.Value} surface(s)/placement(s) name a light WJ01 cannot express " +
        "(see the light's omission above); they publish no explicit light");
}

/// <summary>
/// GfxWorld primary lights (comWorld.primaryLights[0 .. GfxWorld.primaryLightCount)) as WJ01 world lights.
/// <para>
/// Which lights: R_InitPrimaryLights fills GfxLight[i] for every index; index 0 is the "no light" slot (every
/// consumer skips shadowable light index 0: R_SetShadowableLight 008f2ff0, R_AddPotentiallyShadowedLight 008a7da0)
/// and <c>GfxWorld.sunPrimaryLightIndex</c> is replaced by <c>GfxWorld.sunLight</c> (the sun is the engine's
/// directional light, published by the sky / view path, not here). Every other index is published.
/// </para>
/// <para>
/// Mapping (retail -&gt; WJ01): kind from type (2..4 spot, 5 omni; R_InitPrimaryLights narrows a type-2 light to 3
/// SPOT_SQUARE when roundness == 0 or 4 SPOT_ROUND for a round, symmetric, cookie-less one, both still spots),
/// position = origin, direction = -dir, colour = diffuseColor.rgb with intensity 1 (unitless), attenuationRadius =
/// radius, cones from cosHalfFovOuter / cosHalfFovInner, castShadows = canUseShadowMap (R_AddPotentiallyShadowedLight
/// considers exactly those, sm_spotEnable permitting), shadowResolution = 512 &lt;&lt; sm_spotQuality
/// (R_ResizeSpotShadowmapRenderTarget_PC 008daec0; sm_spotQuality is registered 0, domain 0..2, so 512),
/// mobility movable when CG_PrimaryLight may move or turn the light, else stationary.
/// </para>
/// <para>
/// Extended WJ01 light members (G-ELIGHT / G-ELIGHT2 / G-ELIGHT2c): distance attenuation (<c>falloff</c> and
/// <c>dAttenuation</c> as WJ01 v14 <c>windowed</c> attenuation, or <c>exponent</c> as <c>exponent</c> attenuation when
/// nonzero), spot superellipse cone (<c>aAbB</c> / <c>roundness</c> as WJ01 v15 <c>superellipse</c> cone when valid),
/// spot light cookie (<c>useCookie</c>, <c>defName</c> LightDef image and <c>cookieControl0..2</c> as WJ01 v17
/// <c>cookie</c>), and <c>cullDist</c> as <c>shadowMaxDrawDistance</c>. The per-surface primary light assignment
/// (GfxSurface.primaryLightIndex: retail lights each surface with one primary light) is published as
/// <c>"assignment": "explicit"</c> (WJ01 version 21, <see cref="T6PrimaryLightAssignment"/>).
/// </para>
/// <para>
/// Shadow selection is not a WJ01 field: R_ChooseShadowedLights (008a7f00) keeps at most sm_maxLights lights per
/// frame by <c>cullDist</c>, <c>shadowmapVolume</c> (R_CheckShadowMapVolume) and R_ShadowedSpotLightScore. The client
/// (T6ShadowedLightSelection) reads those GfxLight fields and the GfxWorld volume planes from the same loaded zone
/// and publishes <c>castShadows</c> per frame for the chosen lights only, so this record keeps <c>castShadows</c> =
/// canUseShadowMap (the lights that can be chosen). <c>priority</c> has no reader in the retail renderer
/// (R_InitPrimaryLights does not copy it into GfxLight).
/// </para>
/// </summary>
public static class T6WorldLights
{
    /// <summary>sm_spotQuality's registered value (r_dvars, Dvar_RegisterVariant "sm_spotQuality", 0, domain 0..2).</summary>
    public const int SpotQuality = 0;

    /// <summary>R_ResizeSpotShadowmapRenderTarget_PC (t6zm 008daec0): dx.spotShadowPartition = 0x200 &lt;&lt; sm_spotQuality.</summary>
    public static int SpotShadowResolution(int spotQuality) => 0x200 << (spotQuality & 0x1f);

    /// <summary>The ComWorld whose primaryLights R_InitPrimaryLights reads (the registry's winning definition).</summary>
    internal static uint ComWorldHeader(LoadedZone zone, bool live)
    {
        var headers = zone.OfType(XAssetType.ComWorld).ToArray();
        if (headers.Length != 1)
            throw new InvalidDataException($"zone {zone.Name} has {headers.Length} ComWorld assets (a map zone has exactly one)");
        uint header = headers[0].Header;
        if (!live) return header;
        string name = zone.String(zone.U32(header + L.ComWorld.name));
        return zone.Database.Find(XAssetType.ComWorld, name)?.Header
            ?? throw new InvalidDataException($"No live ComWorld owner for '{name}'");
    }

    /// <summary>Reads every published primary light of <paramref name="gfxWorld"/> / <paramref name="comWorld"/>.
    /// <paramref name="omitted"/> receives one PORT-OMITTED line per light retail draws that WJ01 cannot express.</summary>
    public static List<T6WorldLight> Read(LoadedZone zone, uint gfxWorld, uint comWorld, List<string> omitted)
    {
        uint count = zone.U32(gfxWorld + L.GfxWorld.primaryLightCount);
        uint sun = zone.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint comCount = zone.U32(comWorld + L.ComWorld.primaryLightCount);
        // R_InitPrimaryLights loops rgp.world->primaryLightCount over comWorld.primaryLights.
        if (comCount != count)
            throw new InvalidDataException($"GfxWorld.primaryLightCount {count} != ComWorld.primaryLightCount {comCount}");
        if (count > 255)
            throw new InvalidDataException($"primaryLightCount {count} exceeds the 255 shadowable light slots");
        uint lights = zone.U32(comWorld + L.ComWorld.primaryLights);
        if (count != 0 && lights == 0)
            throw new InvalidDataException("ComWorld has primary lights but no primaryLights array");
        var result = new List<T6WorldLight>();
        for (uint i = 1; i < count; ++i)
        {
            if (i == sun)
                continue;
            uint light = lights + i * L.ComPrimaryLight.Size;
            byte type = zone.U8(light + L.ComPrimaryLight.type);
            Vector3 Vec(int offset) => new(zone.F32(light + (uint)offset), zone.F32(light + (uint)offset + 4),
                zone.F32(light + (uint)offset + 8));
            bool spot = type is 2 or 3 or 4;
            if (!spot && type != 5)
            {
                omitted.Add($"PORT-OMITTED primary light {i}: type {type} is neither spot (2..4) nor omni (5) " +
                    "(R_InitPrimaryLights 008a8b80 / R_UpdateDrawMethod 008da640 lit technique rows)");
                continue;
            }
            Vector3 origin = Vec(L.ComPrimaryLight.origin), dir = Vec(L.ComPrimaryLight.dir);
            Vector3 diffuse = Vec(L.ComPrimaryLight.diffuseColor);
            float radius = zone.F32(light + L.ComPrimaryLight.radius);
            float cosOuter = zone.F32(light + L.ComPrimaryLight.cosHalfFovOuter);
            float cosInner = zone.F32(light + L.ComPrimaryLight.cosHalfFovInner);
            float translationLimit = zone.F32(light + L.ComPrimaryLight.translationLimit);
            float rotationLimit = zone.F32(light + L.ComPrimaryLight.rotationLimit);
            bool shadow = zone.U8(light + L.ComPrimaryLight.canUseShadowMap) != 0;
            if (!Finite(origin) || !Finite(dir) || !Finite(diffuse) || !float.IsFinite(radius) ||
                !float.IsFinite(cosOuter) || !float.IsFinite(cosInner))
                throw new InvalidDataException($"primary light {i} has a non-finite field");
            if (!(radius > 0f))
            {
                omitted.Add($"PORT-OMITTED primary light {i}: radius {radius} (WJ01 requires a positive attenuationRadius)");
                continue;
            }
            if (diffuse.X < 0f || diffuse.Y < 0f || diffuse.Z < 0f)
                throw new InvalidDataException($"primary light {i} has a negative diffuseColor {diffuse}");
            float outer = 0f, inner = 0f;
            Vector3 aim = Vector3.Zero;
            if (spot)
            {
                aim = -dir;
                if (!(aim.LengthSquared() > 1e-6f))
                    throw new InvalidDataException($"primary light {i} is a spot with a zero dir");
                outer = ConeAngle(cosOuter);
                inner = ConeAngle(cosInner);
                if (!(outer > 0f) || outer > 89f || inner > outer)
                {
                    omitted.Add($"PORT-OMITTED primary light {i}: spot cone outer {outer} / inner {inner} degrees " +
                        $"(cosHalfFovOuter {cosOuter}, cosHalfFovInner {cosInner}) is outside WJ01's 0 < inner <= outer <= 89");
                    continue;
                }
            }
            // CG_PrimaryLight (00436ff0): the direction is re-evaluated when rotationLimit < 1, the origin when
            // translationLimit > 0; otherwise only colour, radius and cones change at run time.
            bool movable = translationLimit > 0f || rotationLimit < 1f;
            int resolution = 0;
            if (shadow)
            {
                resolution = SpotShadowResolution(SpotQuality);
                if (!spot)
                {
                    // R_AddSpotShadowsForLight (008d9140) renders a spot shadow view for any chosen light; the
                    // engine's point shadow is a cube of at most 256 per face. Not expressible 1:1.
                    omitted.Add($"PORT-OMITTED primary light {i} shadow: omni light with canUseShadowMap (R_AddSpotShadowsForLight " +
                        "008d9140 draws a spot shadow view); published unshadowed");
                    shadow = false;
                    resolution = 0;
                }
            }
            Vector4 Vec4(int offset) => new(zone.F32(light + (uint)offset), zone.F32(light + (uint)offset + 4),
                zone.F32(light + (uint)offset + 8), zone.F32(light + (uint)offset + 12));
            T6WorldLightAttenuation? attenuation = ReadWindowedAttenuation(spot,
                zone.F32(light + L.ComPrimaryLight.dAttenuation), Vec4(L.ComPrimaryLight.falloff));
            T6WorldLightCone? cone = spot ? ReadSuperellipseCone(type, Vec4(L.ComPrimaryLight.aAbB),
                zone.F32(light + L.ComPrimaryLight.roundness)) : null;
            T6WorldLightCookie? cookie = spot && zone.U8(light + L.ComPrimaryLight.useCookie) != 0
                ? ReadCookie(zone, light, Vec4(L.ComPrimaryLight.cookieControl0),
                    Vec4(L.ComPrimaryLight.cookieControl1), Vec4(L.ComPrimaryLight.cookieControl2))
                : null;
            result.Add(new T6WorldLight((int)i, spot, origin, aim, diffuse, radius, outer, inner, movable, shadow,
                resolution, type, zone.Database.Memory.I16(light + L.ComPrimaryLight.cullDist),
                zone.U8(light + L.ComPrimaryLight.exponent), attenuation, cone, cookie));
        }
        return result;
    }

    static T6WorldLightAttenuation? ReadWindowedAttenuation(bool spot, float dAttenuation, Vector4 falloff)
    {
        if (!float.IsFinite(dAttenuation) || dAttenuation < 0f || !Finite(falloff) || !(falloff.Y > 0f))
            return null;
        // R_SetLightProperties (t6zm 008f28a0): widen degenerate ramps by 2^-12 (0x39800000).
        const float Epsilon = 2.44140625e-4f;
        float fadeInStart = MathF.Max(0f, falloff.X);
        if (!(falloff.Y > fadeInStart))
            return null;
        float near = falloff.Z <= fadeInStart ? fadeInStart : falloff.Z;
        if (MathF.Abs(near - fadeInStart) <= Epsilon) near = fadeInStart + Epsilon;
        float far = falloff.Y <= falloff.W ? falloff.Y : falloff.W;
        if (MathF.Abs(falloff.Y - far) <= Epsilon) far = falloff.Y - Epsilon;
        if (!(fadeInStart >= 0f) || !(fadeInStart < near) || !(far < falloff.Y))
            return null;
        return new T6WorldLightAttenuation(spot, dAttenuation, fadeInStart, near, far, falloff.Y);
    }

    static T6WorldLightCone? ReadSuperellipseCone(byte type, Vector4 aAbB, float roundness)
    {
        if (!Finite(aAbB) || !float.IsFinite(roundness))
            return null;
        float r = type == 3 ? 0f : roundness;
        if (!(aAbB.X > 0f) || !(aAbB.X < aAbB.Y) || !(aAbB.Z > 0f) || !(aAbB.Z < aAbB.W) || r < 0f || r > 16f)
            return null;
        return new T6WorldLightCone(aAbB.X, aAbB.Y, aAbB.Z, aAbB.W, r);
    }

    static T6WorldLightCookie? ReadCookie(LoadedZone zone, uint light, Vector4 c0, Vector4 c1, Vector4 c2)
    {
        if (!Finite(c0) || !Finite(c1) || !Finite(c2))
            return null;
        uint defNamePtr = zone.U32(light + L.ComPrimaryLight.defName);
        if (defNamePtr == 0)
            return null;
        string defName = zone.String(defNamePtr);
        if (string.IsNullOrEmpty(defName) || zone.Database.Find(XAssetType.LightDef, defName) is not { } lightDef)
            return null;
        uint imagePtr = zone.U32(lightDef.Header + L.GfxLightDef.attenuation + L.GfxLightImage.image);
        if (imagePtr == 0)
            return null;
        uint imageNamePtr = zone.U32(imagePtr + L.GfxImage.name);
        if (imageNamePtr == 0)
            return null;
        string imageName = zone.String(imageNamePtr);
        if (string.IsNullOrEmpty(imageName))
            return null;
        string texture = T6ContentPlugin.TextureIdentity(imageName);
        if (System.Text.Encoding.UTF8.GetByteCount(texture) > 255)
            return null;
        // G-ELIGHT2c mapping: Y flip between retail SpotLightViewMatrix (-cross(D, X)) and engine (cross(D, X)).
        return new T6WorldLightCookie(texture, new(c0.Z, -c0.W), new(c0.X, c0.Y), new(c1.X, c1.Y),
            new(c1.Z, c1.W), new(c2.X, -c2.Y), -c2.Z, -c2.W);
    }

    /// <summary>acos of a half-angle cosine in degrees (float, as the cone half angle the engine converts back).</summary>
    static float ConeAngle(float cosine) =>
        (float)(Math.Acos(Math.Clamp((double)cosine, -1.0, 1.0)) * (180.0 / Math.PI));

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    static bool Finite(Vector4 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
}
