using System.Numerics;
using T6.Content.Loader;
using T6.Content.Ui;

namespace T6.Content;

/// <summary>
/// The map's sky (T6ExtractionSpec.md section 8): the XModel GfxWorld.skyBoxModel names, which retail draws around the
/// eye at infinity with its sky material. Ferrite gets exactly that: the model as a static mesh placed in the world,
/// and its material as an Unlit, IsSky Ferrite material whose shader is the retail sky vertex and pixel program
/// transcribed 1:1 (<see cref="T6SkyShader"/>), with the retail material's constants and cube image as its
/// parameters. The engine draws any IsSky material in its sky pass after the opaque world, at the far plane, so no
/// sky-specific engine code is involved.
/// </summary>
/// <remarks>
/// <para>Retail: R_LoadWorld (server 0x008ba400) precaches <c>g_skyboxModel</c> from GfxWorld.skyBoxModel;
/// R_AddSkyboxModel (0x008cdb10) places it every frame at the eye with scale 1 and the rotation r_skyRotation (default
/// 0) about +Z; R_AddSceneEntSurfs_SceneModels (0x008838f0) draws it as a scene model. Its material (cameraRegion 3,
/// EMISSIVE_OPAQUE) draws technique 3 (TECHNIQUE_EMISSIVE) with the program pair
/// <c>pimp_shader_skycubemaphdr_2306aa25.hlsl</c>.</para>
/// <para>Because the vertex program transforms the model-space position as a direction (w = 0), the image does not
/// depend on where the model is placed or how it is scaled, only on its orientation (identity at the default
/// r_skyRotation). The instance is therefore placed at the centre of the world bounds, scaled to enclose them, like a
/// UE BP_Sky_Sphere: its bounds then contain every eye inside the world, so bounds culling never drops it.</para>
/// </remarks>
internal static class T6WorldSky
{
    /// <summary>The program pair the transcription (<see cref="T6SkyShader"/>) is taken from.</summary>
    internal const string SkyShader = "pimp_shader_skycubemaphdr_2306aa25.hlsl";
    /// <summary>TECHNIQUE_EMISSIVE: what the EMISSIVE_OPAQUE camera region draws.</summary>
    internal const int TechniqueEmissive = 3;
    /// <summary>R_HashString("skyBoxRotationSize"), the vertex constant of the lookup rotation.</summary>
    internal const uint SkyBoxRotationSizeHash = 0xD8E38A65;
    /// <summary>R_HashString("skyColorParms"), the pixel constant of decode selection and scale.</summary>
    internal const uint SkyColorParmsHash = 0x1471F5E1;
    const byte MapTypeCube = 5;
    // GfxStateBits loadBits[0] cull field (ghidra_types.h GFXS0_CULL_*).
    const uint CullMask = 0xC000, CullNone = 0x4000;

    /// <summary>The single GfxWorld header of a loaded map zone.</summary>
    public static uint GfxWorldOf(LoadedZone zone)
    {
        var headers = zone.OfType(XAssetType.GfxWorld).ToArray();
        if (headers.Length != 1)
            throw new InvalidDataException($"zone {zone.Name} has {headers.Length} GfxWorld assets");
        return headers[0].Header;
    }

    // R_LoadWorld (server 0x008ba400) runs R_CopyParseParamsToDvars (008ba1a0) and R_UpdateLightsFromDvars (008ba080):
    // the world's sunParse goes through three dvars and back (R_CopyParseParamsFromDvars 008b9fb0) before
    // R_InterpretSunLightParseParamsIntoLights (008a8a20) builds GfxWorld.sunLight. Dvar_SetVariant (007005f0) keeps a
    // dvar's previous value when the new one is outside its registered domain (Dvar_ValueInDomain 006ffb60: rejected
    // when min > v or v > max, per component; an unordered NaN compare passes). Registered domains (server binary):
    // r_lightTweakSunDirection FLOAT_3 [-360, 360] (0xb867bc / 0xabb4cc), r_lightTweakSunColor LINEAR_COLOR_RGB [0, 1]
    // (registration 00701d30), r_lightTweakSunLight FLOAT [0, 32] (0xad8e5c).
    const float SunAngleMin = -360f, SunAngleMax = 360f, SunColorMin = 0f, SunColorMax = 1f, SunLightMin = 0f, SunLightMax = 32f;
    // __real_3c8efa35, the degrees-to-radians factor of R_InterpretSunLightParseParamsIntoLights.
    const float DegreesToRadians = 0.01745329238474369f;

    /// <summary>
    /// The world sun of the map, read once from GfxWorld.sunParse.initWorldSun (angles, sunCd, exposure), with the light
    /// R_InterpretSunLightParseParamsIntoLights derives from it (<see cref="InterpretSun"/>).
    /// <see cref="T6WorldSun.Unsupported"/> is set when a value is outside the dvar domain of the R_LoadWorld round trip
    /// (retail would keep the dvar's previous value, which depends on what ran before: PORT-OMITTED) or the derived
    /// light is not finite.
    /// </summary>
    public static T6WorldSun ReadSun(LoadedZone zone, uint gfxWorld)
    {
        uint sun = gfxWorld + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun;
        var angles = new Vector3(zone.F32(sun + L.GfxWorldSun.angles), zone.F32(sun + L.GfxWorldSun.angles + 4),
            zone.F32(sun + L.GfxWorldSun.angles + 8));
        var sunCd = new Vector4(zone.F32(sun + L.GfxWorldSun.sunCd), zone.F32(sun + L.GfxWorldSun.sunCd + 4),
            zone.F32(sun + L.GfxWorldSun.sunCd + 8), zone.F32(sun + L.GfxWorldSun.sunCd + 12));
        float exposure = zone.F32(sun + L.GfxWorldSun.exposure);
        var (direction, radiance) = InterpretSun(angles, sunCd);

        static bool Outside(float v, float min, float max) => min > v || v > max;
        string? unsupported = null;
        if (Outside(angles.X, SunAngleMin, SunAngleMax) || Outside(angles.Y, SunAngleMin, SunAngleMax) ||
            Outside(angles.Z, SunAngleMin, SunAngleMax))
            unsupported = $"PORT-OMITTED world sun: initWorldSun.angles {angles} outside r_lightTweakSunDirection [-360, 360] " +
                "(Dvar_SetVariant 007005f0 keeps the previous value)";
        else if (Outside(sunCd.X, SunColorMin, SunColorMax) || Outside(sunCd.Y, SunColorMin, SunColorMax) ||
            Outside(sunCd.Z, SunColorMin, SunColorMax))
            unsupported = $"PORT-OMITTED world sun: initWorldSun.sunCd.rgb {sunCd} outside r_lightTweakSunColor [0, 1] " +
                "(Dvar_SetVariant 007005f0 keeps the previous value)";
        else if (Outside(sunCd.W, SunLightMin, SunLightMax))
            unsupported = $"PORT-OMITTED world sun: initWorldSun.sunCd.w {sunCd.W} outside r_lightTweakSunLight [0, 32] " +
                "(Dvar_SetVariant 007005f0 keeps the previous value)";
        else if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z) ||
            !float.IsFinite(radiance.X) || !float.IsFinite(radiance.Y) || !float.IsFinite(radiance.Z))
            unsupported = $"world sun: derived direction {direction} / radiance {radiance} is not finite";
        return new T6WorldSun(angles, sunCd, exposure, direction, radiance, unsupported);
    }

    /// <summary>
    /// R_InterpretSunLightParseParamsIntoLights (server 008a8a20; gfx_d3d_r_bsp_load_obj.cpp:252-301), the sun GfxLight
    /// it writes: each angle is a float product (mulss) with __real_3c8efa35, fsincos'd and stored as float; dir =
    /// (cos p * cos y, cos p * sin y, -sin p) (the sign flip is xorps NegFloat), which points from the scene toward the
    /// sun; diffuseColor.rgb = sunCd.rgb * sunCd.w. The one formula of the world record (T6ContentPlugin
    /// directionalLight) and of the dynamic-model sunlight (T6LightGrid.ReadSunlight), so the two agree bit for bit.
    /// </summary>
    internal static (Vector3 Direction, Vector3 Radiance) InterpretSun(Vector3 angles, Vector4 sunCd)
    {
        float pitch = angles.X * DegreesToRadians, yaw = angles.Y * DegreesToRadians;
        float cp = (float)Math.Cos(pitch), sp = (float)Math.Sin(pitch);
        float cy = (float)Math.Cos(yaw), sy = (float)Math.Sin(yaw);
        float intensity = sunCd.W;
        return (new Vector3(cp * cy, cp * sy, -sp),
            new Vector3(sunCd.X * intensity, sunCd.Y * intensity, sunCd.Z * intensity));
    }

    /// <summary>
    /// The sky of the map (null when GfxWorld.skyBoxModel is empty); <paramref name="unsupported"/> names why a sky
    /// retail draws could not be published (then null as well), and is null otherwise. <paramref name="sun"/> is the
    /// map's world sun (<see cref="ReadSun"/>): its exposure is the sky's.
    /// </summary>
    public static T6Sky? Extract(LoadedZone zone, uint gfxWorld, T6WorldSun sun, out string? unsupported)
    {
        unsupported = null;
        uint namePtr = zone.U32(gfxWorld + L.GfxWorld.skyBoxModel);
        string modelName = zone.String(namePtr);
        if (modelName.Length == 0)
            return null;
        if (zone.Database.Find(XAssetType.XModel, modelName) is not { } entry)
        {
            unsupported = $"skyBoxModel '{modelName}' is not a loaded XModel";
            return null;
        }
        var mesh = T6WorldGeometry.StaticMesh(zone, entry.Header, modelName, new T6WorldStats());
        if (mesh is null)
        {
            unsupported = $"skyBoxModel '{modelName}' LOD 0 draws nothing";
            return null;
        }
        var materials = mesh.Sections.Select(s => s.Material).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (materials.Count != 1)
        {
            unsupported = $"skyBoxModel '{modelName}' draws {materials.Count} materials (the transcription covers one)";
            return null;
        }

        var ui = new T6UiAssets(zone.Database);
        uint materialHeader = zone.Database.Find(XAssetType.Material, materials[0])?.Header
            ?? throw new InvalidDataException($"sky material '{materials[0]}' is not registered");
        var material = ui.MaterialAt(materialHeader);
        var technique = material.Technique(TechniqueEmissive);
        if (technique is null || technique.Passes.Count != 1)
        {
            unsupported = $"sky material '{materials[0]}' has no single-pass emissive technique";
            return null;
        }
        var pass = technique.Passes[0];
        if (pass.VertexShader != SkyShader || pass.PixelShader != SkyShader)
        {
            unsupported = $"sky material '{materials[0]}' draws with '{pass.VertexShader}'/'{pass.PixelShader}', not {SkyShader}";
            return null;
        }
        var rotation = pass.StableArguments.SingleOrDefault(a =>
            a.Type == T6MaterialArgumentType.MaterialVertexConst && a.Value == SkyBoxRotationSizeHash).Constant;
        var colorParms = pass.StableArguments.SingleOrDefault(a =>
            a.Type == T6MaterialArgumentType.MaterialPixelConst && a.Value == SkyColorParmsHash).Constant;
        var sampler = pass.MaterialSamplers.SingleOrDefault();
        if (rotation is not { } r || colorParms is not { } p || sampler.Texture is not { } texture)
        {
            unsupported = $"sky material '{materials[0]}' lacks skyBoxRotationSize, skyColorParms or its sampler";
            return null;
        }
        if (zone.U8(texture.Image + L.GfxImage.mapType) != MapTypeCube)
        {
            unsupported = $"sky material '{materials[0]}' samples '{texture.ImageName}', which is not a cube image";
            return null;
        }
        // The retail programs must be the ones transcribed (container checksums, see T6SkyShader).
        byte[]? vs = material.VertexShaderProgram(TechniqueEmissive, 0);
        byte[]? ps = material.PixelShaderProgram(TechniqueEmissive, 0);
        if (vs is null || ps is null || Checksum(vs) != T6SkyShader.VertexChecksum ||
            Checksum(ps) != T6SkyShader.PixelChecksum)
        {
            unsupported = $"sky material '{materials[0]}' programs differ from the transcribed {SkyShader}";
            return null;
        }
        // R_SetViewExposure (refdef->exposure): the world sun's exposure outside every exposure volume.
        float exposure = sun.Exposure;
        if (!float.IsFinite(exposure))
        {
            unsupported = $"GfxWorld sun exposure {exposure} is not finite";
            return null;
        }
        return new T6Sky(modelName, materials[0], texture.ImageName, texture.SamplerState,
            (pass.LoadBits0 & CullMask) == CullNone, [r.X, r.Y, r.Z, r.W], [p.X, p.Y, p.Z, p.W], exposure, mesh);
    }

    /// <summary>
    /// The placement of the sky mesh: centred on the world bounds and uniformly scaled so the mesh encloses them
    /// (the scale is clamped to what WJ01 accepts). The image does not depend on it (see the class remarks).
    /// </summary>
    public static T6StaticMeshInstance Placement(T6Sky sky, Vector3 worldMin, Vector3 worldMax)
    {
        Vector3 centre = (worldMin + worldMax) * 0.5f;
        float halfDiagonal = (worldMax - worldMin).Length() * 0.5f;
        // The largest sphere centred on the model origin that the mesh encloses is at least its nearest vertex.
        float inner = sky.Mesh.Vertices.Min(v => v.Position.Length());
        float scale = inner > 0 ? Math.Clamp(halfDiagonal * 1.5f / inner, 1.0f, 1024.0f) : 1.0f;
        return new T6StaticMeshInstance(sky.Model, centre, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, scale);
    }

    /// <summary>The DXBC container checksum (bytes 4..19) as lowercase hex.</summary>
    internal static string Checksum(byte[] program) =>
        program.Length < 20 ? "" : Convert.ToHexString(program.AsSpan(4, 16)).ToLowerInvariant();
}
