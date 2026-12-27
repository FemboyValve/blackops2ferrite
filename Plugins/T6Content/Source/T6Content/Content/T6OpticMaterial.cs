using System.Security.Cryptography;
using T6.Content.Ui;

namespace T6.Content;

// ============================================================================
// Transcribed retail viewmodel optic lens, viewmodel transparent glass, and 3D reticle shaders
// (mp_raid zone DXBC, disassembled with fxc /dumpbin /Lx and transcribed with Tools/transcribe_sm4.py):
//
// 1. Optic lens glass (mc_sw4_3d_optic_lens_4w47028j, e.g. mc/mtl_t6_attach_optic_reflex_lens):
//    VS 128C220C... (pimp_shader_sw4_3d_viewmodel_transparent_1a1ccc66.hlsl; same inputs/outputs as cloth VS)
//    PS 18898D8E... (pimp_shader_sw4_3d_optic_lens_9511e3ca.hlsl; 97 instructions, technique 5/4 pass 0)
//    Blend: SrcAlpha / InvSrcAlpha / Add, depth write off (loadBits0 0x19288165 or 0x19284165 two-sided, loadBits1 0xc).
//    Textures: t0 NormalMap (2485960688), t1 ColorMap (3053961470), t2 GlossMap (3548237271), t3 SpecularMap (2940931118).
//    Constants ($Globals cb2[5]): Specular_Amount (1307013020, offset 80), Reflection_Amount (211931156, offset 84),
//      Specular_Decay_Threshold (994574754, offset 88).
//    Output: Unlit + lightingInputs, Translucent, appliesOwnFog, E1 linear radiance in EmissiveColor, sqrt(r1.w) in Opacity.
//
// 2. Viewmodel transparent glass (mc_sw4_3d_viewmodel_transparent_z9z0z75f, e.g. mc/mtl_t6_wpn_briefcase_bomb_lens):
//    VS 128C220C... (same VS as optic lens)
//    PS C6FEED7D... (pimp_shader_sw4_3d_viewmodel_transparent_d3851d22.hlsl; 85 instructions, technique 5/4 pass 0)
//    Blend: SrcAlpha / InvSrcAlpha / Add, depth write off (loadBits0 0x19288165 / 0x09288165 / 0x19284165, loadBits1 0xc/0x1c).
//    Textures: t0 NormalMap (2485960688), t1 ColorMap (3053961470), t2 SpecularMap (2351529600).
//    Constants ($Globals cb2[5]): Specular_Amount (1307013020, offset 80), Reflection_Amount (211931156, offset 84).
//    Output: Unlit + lightingInputs, Translucent, appliesOwnFog, E1 linear radiance in EmissiveColor, sqrt(r1.w) in Opacity.
//
// 3. 3D Reticles (technique 3 TECHNIQUE_EMISSIVE, loadBits0 0x19288962 = One / InvSrcAlpha / Add -> AlphaComposite,
//    loadBits1 0xc, Unlit, appliesOwnFog, no lighting inputs):
//    - ReticleDynamic (mc_sw4_3d_reticle_dynamic_9820jqfj, 157 materials on mp_raid):
//      VS EE7BDFAD..., PS 31A354E6... (33 instructions; floatZSampler depth test handled by hardware depth test).
//      Parallax UV: u = dot(T, V) * Color_Map_Scale + 0.5, v = -dot(B, V) * Color_Map_Scale + 0.5, with V = normalize(WorldPos - CameraOrigin).
//      Reads weaponParam0 (cb1[31]) from FerriteCustomPrimitiveData(6): .y = EMP fade, .w = ADS fade saturate(2 * adsRatio).
//    - ReticleDynamic2Colors (mc_sw4_3d_reticle_dynamic_2colors_5f888f0w, target finder reticle):
//      VS C4D33235..., PS 3B69146F... (24 instructions). Same parallax UV; lerps Glow/Reticle colors by weaponParam0.z (rangefinder).
//    - ReticleStatic (mc_sw4_3d_reticle_static_35866wj0, launcher HUD reticles):
//      VS B1E84283..., PS 5566D8EC... (20 instructions). Uses TexCoord0 and ScreenUV * Noise_Scale; EMP fade via weaponParam0.y.
// ============================================================================

public enum T6OpticFamily
{
    OpticLens,
    ViewmodelTransparent,
    ReticleDynamic,
    ReticleDynamic2Colors,
    ReticleStatic,
}

internal static class T6OpticShader
{
    internal const string GlassVertexSha256 = "128C220C489795F5A3A44FCE625F6642C150C8382CFBC2BAF3E891F110610E5A";
    internal const string OpticLensPixelSha256 = "18898D8EAA784F6112F4B1C2F305E396FEF8A0A195065BE401429269B1FF33FD";
    internal const string ViewmodelTransparentPixelSha256 = "C6FEED7DC04625723B5D8FDF4BBA166468C9C40EC41D0C5EFB44AFA9470D9800";

    internal const string ReticleDynamicVertexSha256 = "EE7BDFAD270AB6CF72AE7BF4E9B044DF24B48AD1EAB2FCE2489997A22DC3105F";
    internal const string ReticleDynamicPixelSha256 = "31A354E6302E62D0A4437AF8DA90C3520B6DB38062461D195C2ABCEA097E3185";
    internal const string ReticleDynamic2ColorsVertexSha256 = "C4D332359248447CFAC5D5A25305F44195BD1F1DC38EDA7EDDEA9B0BDFD9729E";
    internal const string ReticleDynamic2ColorsPixelSha256 = "3B69146FC839F5FE8BB910A34787A9F572E9F32FE4D6991682260085102AB421";
    internal const string ReticleStaticVertexSha256 = "B1E842830A99D4C40F0CE511744F0A162D6E655DD99CF8FFE0B03565B1E762AF";
    internal const string ReticleStaticPixelSha256 = "5566D8EC9A3C0EAEC5357E64F33C1F4CDE5C0ACD517E99CEB657A3D62DED27CC";

    /// <summary>CodePixelConst argument for weaponParam0 (source 0xb3 = 179, 1 row) at PerObjectConsts byte 496 (cb1[31]).</summary>
    internal const uint WeaponParam0Argument = 0x010000B3;

    /// <summary>Custom primitive data slot carrying weaponParam0 (published by T6ClientShaderConstantPublication).</summary>
    internal const int WeaponParam0CustomDataSlot = 6;

    internal static readonly (uint Hash, int TextureIndex, string Name)[] OpticLensTextures =
    [
        (2485960688, 0, "NormalMap"),
        (3053961470, 1, "ColorMap"),
        (3548237271, 2, "GlossMap"),
        (2940931118, 3, "SpecularMap"),
    ];

    internal static readonly (uint Hash, int TextureIndex, string Name)[] ViewmodelTransparentTextures =
    [
        (2485960688, 0, "NormalMap"),
        (3053961470, 1, "ColorMap"),
        (2351529600, 2, "SpecularMap"),
    ];

    internal static readonly (uint Hash, int TextureIndex, string Name)[] ReticleDynamicTextures =
    [
        (1436567410, 1, "DetailMap"),
        (3053961470, 2, "ColorMap"),
    ];

    internal static readonly (uint Hash, int TextureIndex, string Name)[] ReticleDynamic2ColorsTextures =
    [
        (1436567410, 0, "DetailMap"),
        (3053961470, 1, "ColorMap"),
    ];

    internal static readonly (uint Hash, int TextureIndex, string Name)[] ReticleStaticTextures =
    [
        (3053961470, 0, "ColorMap"),
        (1436567410, 1, "DetailMap"),
    ];

    internal static readonly (uint Hash, string Name, ushort Offset, ushort Size, bool Vertex)[] OpticLensConstants =
    [
        (1307013020, "SpecularAmount", 80, 4, false),
        (211931156, "ReflectionAmount", 84, 4, false),
        (994574754, "SpecularDecayThreshold", 88, 4, false),
    ];

    internal static readonly (uint Hash, string Name, ushort Offset, ushort Size, bool Vertex)[] ViewmodelTransparentConstants =
    [
        (1307013020, "SpecularAmount", 80, 4, false),
        (211931156, "ReflectionAmount", 84, 4, false),
    ];

    internal static readonly (uint Hash, string Name, ushort Offset, ushort Size, bool Vertex)[] ReticleDynamicConstants =
    [
        (3237798641, "GlowColor", 80, 12, false),
        (2875883048, "EmissiveAmount", 92, 4, false),
        (1689032953, "NoiseScale", 96, 4, false),
        (4000797241, "ColorMapScale", 100, 4, true),
        (746727556, "GlowFalloff", 104, 4, false),
        (3994589023, "ColorMapNoise", 108, 4, false),
        (3752577006, "Background", 112, 4, false),
        (701365634, "ReticleColor", 116, 12, false),
    ];

    internal static readonly (uint Hash, string Name, ushort Offset, ushort Size, bool Vertex)[] ReticleDynamic2ColorsConstants =
    [
        (3237798641, "GlowColor", 80, 12, false),
        (2875883048, "EmissiveAmount", 92, 4, false),
        (1689032953, "NoiseScale", 96, 4, false),
        (4000797241, "ColorMapScale", 100, 4, true),
        (746727556, "GlowFalloff", 104, 4, false),
        (3994589023, "ColorMapNoise", 108, 4, false),
        (3752577006, "Background", 112, 4, false),
        (701365634, "ReticleColor", 116, 12, false),
        (3943878052, "ReticleAltColor", 128, 12, false),
        (2900146391, "GlowAltColor", 144, 12, false),
    ];

    internal static readonly (uint Hash, string Name, ushort Offset, ushort Size, bool Vertex)[] ReticleStaticConstants =
    [
        (3237798641, "GlowColor", 80, 12, false),
        (2875883048, "EmissiveAmount", 92, 4, false),
        (1689032953, "NoiseScale", 96, 4, false),
        (746727556, "GlowFalloff", 104, 4, false),
        (3994589023, "ColorMapNoise", 108, 4, false),
        (3752577006, "Background", 112, 4, false),
        (701365634, "ReticleColor", 116, 12, false),
    ];

    internal static bool IsGlass(T6OpticFamily family) =>
        family is T6OpticFamily.OpticLens or T6OpticFamily.ViewmodelTransparent;

    internal static bool IsReticle(T6OpticFamily family) => !IsGlass(family);

    internal static T6OpticFamily? FamilyOf(string pixelSha256) => pixelSha256 switch
    {
        OpticLensPixelSha256 => T6OpticFamily.OpticLens,
        ViewmodelTransparentPixelSha256 => T6OpticFamily.ViewmodelTransparent,
        ReticleDynamicPixelSha256 => T6OpticFamily.ReticleDynamic,
        ReticleDynamic2ColorsPixelSha256 => T6OpticFamily.ReticleDynamic2Colors,
        ReticleStaticPixelSha256 => T6OpticFamily.ReticleStatic,
        _ => null,
    };

    internal static string VertexSha256Of(T6OpticFamily family) => family switch
    {
        T6OpticFamily.OpticLens or T6OpticFamily.ViewmodelTransparent => GlassVertexSha256,
        T6OpticFamily.ReticleDynamic => ReticleDynamicVertexSha256,
        T6OpticFamily.ReticleDynamic2Colors => ReticleDynamic2ColorsVertexSha256,
        T6OpticFamily.ReticleStatic => ReticleStaticVertexSha256,
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    internal static string HlslOf(T6OpticFamily family) => family switch
    {
        T6OpticFamily.OpticLens => OpticLensHlsl,
        T6OpticFamily.ViewmodelTransparent => ViewmodelTransparentHlsl,
        T6OpticFamily.ReticleDynamic => ReticleDynamicHlsl,
        T6OpticFamily.ReticleDynamic2Colors => ReticleDynamic2ColorsHlsl,
        T6OpticFamily.ReticleStatic => ReticleStaticHlsl,
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    internal static (uint Hash, int TextureIndex, string Name)[] TextureSpecOf(T6OpticFamily family) => family switch
    {
        T6OpticFamily.OpticLens => OpticLensTextures,
        T6OpticFamily.ViewmodelTransparent => ViewmodelTransparentTextures,
        T6OpticFamily.ReticleDynamic => ReticleDynamicTextures,
        T6OpticFamily.ReticleDynamic2Colors => ReticleDynamic2ColorsTextures,
        T6OpticFamily.ReticleStatic => ReticleStaticTextures,
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    internal static string[] TextureNamesOf(T6OpticFamily family) =>
        TextureSpecOf(family).Select(t => t.Name).ToArray();

    internal static (uint Hash, string Name, ushort Offset, ushort Size, bool Vertex)[] ConstantSpecOf(T6OpticFamily family) => family switch
    {
        T6OpticFamily.OpticLens => OpticLensConstants,
        T6OpticFamily.ViewmodelTransparent => ViewmodelTransparentConstants,
        T6OpticFamily.ReticleDynamic => ReticleDynamicConstants,
        T6OpticFamily.ReticleDynamic2Colors => ReticleDynamic2ColorsConstants,
        T6OpticFamily.ReticleStatic => ReticleStaticConstants,
        _ => throw new ArgumentOutOfRangeException(nameof(family)),
    };

    internal static IEnumerable<string> ConstantNamesOf(T6OpticFamily family) =>
        ConstantSpecOf(family).Select(c => c.Name);

    internal static T6LprobeMaterial? Extract(T6UiMaterial material, int technique, byte[] pixelProgram)
    {
        if (FamilyOf(Convert.ToHexString(SHA256.HashData(pixelProgram))) is not { } family) return null;
        bool reticle = IsReticle(family);
        if (reticle ? technique != 3 : technique is not (5 or 4)) return null;
        if (material.VertexShaderProgram(technique, 0) is not { } vertexProgram ||
            Convert.ToHexString(SHA256.HashData(vertexProgram)) != VertexSha256Of(family))
            throw new InvalidDataException($"optic material '{material.Name}' ({family}) has a changed vertex program");

        var passes = material.Technique(technique)!.Passes;
        var texSpec = TextureSpecOf(family);
        if (passes.Count != 1 || passes[0].MaterialSamplers.Count() != texSpec.Length)
            throw new InvalidDataException($"optic material '{material.Name}' ({family}) has changed pass samplers");
        var textures = new T6MaterialTexture[texSpec.Length];
        for (int i = 0; i < texSpec.Length; ++i)
        {
            var (hash, texIndex, texName) = texSpec[i];
            var binding = passes[0].MaterialSamplers.Single(a => a.Value == hash);
            textures[i] = material.Textures.Single(t => t.NameHash == hash);
            if (binding.TextureIndex != texIndex || string.IsNullOrEmpty(textures[i].ImageName))
                throw new InvalidDataException($"optic material '{material.Name}' ({family}) texture {texName} binding changed");
        }

        var arguments = material.RawArguments(technique, 0)!;
        if (reticle && arguments.Count(a => a.Type == T6MaterialArgumentType.CodePixelConst &&
                a.Value == WeaponParam0Argument && a.Buffer == 1 && a.Location == 496 && a.Size == 16) != 1)
            throw new InvalidDataException($"reticle material '{material.Name}' ({family}) does not bind weaponParam0 at cb1 byte 496");

        var constSpec = ConstantSpecOf(family);
        var constants = new T6MaterialConstant[constSpec.Length];
        for (int i = 0; i < constSpec.Length; ++i)
        {
            var (hash, name, offset, size, vertex) = constSpec[i];
            var constant = material.Constants.Single(c => c.NameHash == hash);
            var type = vertex ? T6MaterialArgumentType.MaterialVertexConst : T6MaterialArgumentType.MaterialPixelConst;
            var binding = arguments.Single(a => a.Type == type && a.Value == hash);
            if (binding.Buffer != 2 || binding.Location != offset || binding.Size != size ||
                !float.IsFinite(constant.X) || !float.IsFinite(constant.Y) || !float.IsFinite(constant.Z) || !float.IsFinite(constant.W))
                throw new InvalidDataException($"optic material '{material.Name}' ({family}) constant {name} binding changed");
            constants[i] = constant;
        }
        return new(textures, null, LitConstants: constants, Optic: family);
    }

    const string TangentSignHelper = """
float T6TangentSign(FerriteMaterialPixelInputs input)
{
    return dot(cross(input.WorldNormal, input.WorldTangent), input.WorldBitangent) < 0.0f ? -1.0f : 1.0f;
}

""";

    const string ReticleHelpers = """
// cb1[31] weaponParam0: (ammoCounter, emp, rangeFinderActive, adsRatio) from custom primitive data slot 6.
float4 T6WeaponParam0() { return FerriteCustomPrimitiveData(6); }

void LprobeVertex(FerriteMaterialVertexInputs input, inout FerriteMaterialVertexOutputs output)
{
}

""";

    /// <summary>Optic lens glass PS 18898D8E (97 instruction slots) with VS 128C220C fog + SH ratio.</summary>
    internal static readonly string OpticLensHlsl = T6SceneFog.Hlsl + """
// Transcribed retail optic lens glass program PS 18898D8E (T6OpticMaterial.cs header).

""" + TangentSignHelper + T6LprobeShader.Vertex + """
void LprobePixel(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
{
    precise float4 v0 = float4(input.Custom[1].xyz, 0.0f);
    precise float4 v1 = float4(input.WorldPosition - FerriteCameraOrigin(), input.Custom[1].w);
    precise float4 v2 = input.VertexColor;
    precise float4 v3 = float4(input.WorldNormal, 0.0f);
    precise float4 v4 = float4(input.WorldTangent, T6TangentSign(input));
    precise float4 v5 = float4(input.TexCoord0, 0.0f, 0.0f);
    precise float4 v6 = float4(0.0f, 0.0f, 0.0f, FerritePrimaryLightVisibility());
    precise float4 v7 = input.Custom[0];
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f, r3 = 0.0f, r4 = 0.0f, r5 = 0.0f, r6 = 0.0f;
    precise float4 o0 = 0.0f;
    r0.x = dot(v1.xyz, v1.xyz);                                                                                             // dp3 r0.x, v1.xyzx, v1.xyzx
    r0.x = rsqrt(r0.x);                                                                                                     // rsq r0.x, r0.x
    r0.yzw = mad(-v1.xyz, r0.xxx, (float4(FerriteViewSunDirection(), 0.0f)).xyz);                                           // mad r0.yzw, -v1.xxyz, r0.xxxx, cb0[18].xxyz
    r1.xyz = r0.xxx * v1.xyz;                                                                                               // mul r1.xyz, r0.xxxx, v1.xyzx
    r0.x = dot(r0.yzw, r0.yzw);                                                                                             // dp3 r0.x, r0.yzwy, r0.yzwy
    r0.x = rsqrt(r0.x);                                                                                                     // rsq r0.x, r0.x
    r0.xyz = r0.xxx * r0.yzw;                                                                                               // mul r0.xyz, r0.xxxx, r0.yzwy
    r0.w = dot(v3.xyz, v3.xyz);                                                                                             // dp3 r0.w, v3.xyzx, v3.xyzx
    r0.w = rsqrt(r0.w);                                                                                                     // rsq r0.w, r0.w
    r2.xyz = r0.www * v3.xyz;                                                                                               // mul r2.xyz, r0.wwww, v3.xyzx
    r3.xyz = r2.zxy * v4.yzx;                                                                                               // mul r3.xyz, r2.zxyz, v4.yzxy
    r3.xyz = mad(r2.yzx, v4.zxy, -r3.xyz);                                                                                  // mad r3.xyz, r2.yzxy, v4.zxyz, -r3.xyzx
    r3.xyz = r3.xyz * v4.www;                                                                                               // mul r3.xyz, r3.xyzx, v4.wwww
    r4.xyzw = NormalMap.Sample(NormalMapSampler, v5.xy).xyzw;                                                               // sample r4.xyzw, v5.xyxx, t0.xyzw, s1
    r4.xy = mad(r4.xy, float2(4.01574802f, 4.01574802f), float2(-2.01574802f, -2.01574802f));                               // mad r4.xy, r4.xyxx, l(0x40808102, 0x40808102, 0x00000000, 0x00000000), l(0xc0010204, 0xc0010204, 0x00000000, 0x00000000)
    r4.xzw = mad(r4.xxx, v4.xyz, r2.xyz);                                                                                   // mad r4.xzw, r4.xxxx, v4.xxyz, r2.xxyz
    r3.xyz = mad(r4.yyy, r3.xyz, r4.xzw);                                                                                   // mad r3.xyz, r4.yyyy, r3.xyzx, r4.xzwx
    r0.w = dot(r3.xyz, r3.xyz);                                                                                             // dp3 r0.w, r3.xyzx, r3.xyzx
    r0.w = rsqrt(r0.w);                                                                                                     // rsq r0.w, r0.w
    r3.xyz = r0.www * r3.xyz;                                                                                               // mul r3.xyz, r0.wwww, r3.xyzx
    r0.w = saturate(dot(r3.xyz, r0.xyz));                                                                                   // dp3_sat r0.w, r3.xyzx, r0.xyzx
    r0.x = saturate(dot(r0.xyz, (float4(FerriteViewSunDirection(), 0.0f)).xyz));                                            // dp3_sat r0.x, r0.xyzx, cb0[18].xyzx
    r0.y = log2(r0.w);                                                                                                      // log r0.y, r0.w
    r4.xyzw = GlossMap.Sample(GlossMapSampler, v5.xy).xyzw;                                                                 // sample r4.xyzw, v5.xyxx, t2.xyzw, s3
    r0.z = r4.x * 13.0f;                                                                                                    // mul r0.z, r4.x, l(0x41500000)
    r0.z = exp2(r0.z);                                                                                                      // exp r0.z, r0.z
    r0.y = r0.y * r0.z;                                                                                                     // mul r0.y, r0.y, r0.z
    r0.z = mad(r0.z, 0.125f, 0.25f);                                                                                        // mad r0.z, r0.z, l(0x3e000000), l(0x3e800000)
    r0.y = exp2(r0.y);                                                                                                      // exp r0.y, r0.y
    r0.y = r0.y * r0.z;                                                                                                     // mul r0.y, r0.y, r0.z
    r0.z = r0.x * r0.x;                                                                                                     // mul r0.z, r0.x, r0.x
    r0.x = r0.x * -10.0f;                                                                                                   // mul r0.x, r0.x, l(0xc1200000)
    r0.x = exp2(r0.x);                                                                                                      // exp r0.x, r0.x
    r0.w = saturate(r4.x + 0.545000017f);                                                                                   // add_sat r0.w, r4.x, l(0x3f0b851f)
    r0.z = mad(r0.z, r0.w, -r0.w);                                                                                          // mad r0.z, r0.z, r0.w, -r0.w
    r0.z = r0.z + 1.00999999f;                                                                                              // add r0.z, r0.z, l(0x3f8147ae)
    r0.w = saturate(dot((float4(FerriteViewSunDirection(), 0.0f)).xyz, r3.xyz));                                            // dp3_sat r0.w, cb0[18].xyzx, r3.xyzx
    r0.z = r0.w / r0.z;                                                                                                     // div r0.z, r0.w, r0.z
    r0.y = r0.z * r0.y;                                                                                                     // mul r0.y, r0.z, r0.y
    r5.xyzw = SpecularMap.Sample(SpecularMapSampler, v5.xy).xyzw;                                                           // sample r5.xyzw, v5.xyxx, t3.xyzw, s2
    r4.yzw = mad(-r5.xyz, r5.xyz, float3(1.0f, 1.0f, 1.0f));                                                                // mad r4.yzw, -r5.xxyz, r5.xxyz, l(0x00000000, 0x3f800000, 0x3f800000, 0x3f800000)
    r5.xyz = r5.xyz * r5.xyz;                                                                                               // mul r5.xyz, r5.xyzx, r5.xyzx
    r4.yzw = mad(r4.yzw, r0.xxx, r5.xyz);                                                                                   // mad r4.yzw, r4.yyzw, r0.xxxx, r5.xxyz
    r0.xyz = r0.yyy * r4.yzw;                                                                                               // mul r0.xyz, r0.yyyy, r4.yzwy
    r1.w = dot(-v1.xyz, -v1.xyz);                                                                                           // dp3 r1.w, -v1.xyzx, -v1.xyzx
    r1.w = rsqrt(r1.w);                                                                                                     // rsq r1.w, r1.w
    r4.yzw = r1.www * -v1.xyz;                                                                                              // mul r4.yzw, r1.wwww, -v1.xxyz
    r1.w = dot(r2.xyz, r4.yzw);                                                                                             // dp3 r1.w, r2.xyzx, r4.yzwy
    r1.w = -r1.w + 1.0f;                                                                                                    // add r1.w, -r1.w, l(0x3f800000)
    r2.x = 1.0f / max((float4(SpecularAmount.x, ReflectionAmount.x, SpecularDecayThreshold.x, 0.0f)).z, 1.0e-6f);             // div r2.x, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), cb2[5].z
    r1.w = saturate(r1.w * r2.x);                                                                                           // mul_sat r1.w, r1.w, r2.x
    r2.x = mad(r1.w, -2.0f, 3.0f);                                                                                          // mad r2.x, r1.w, l(0xc0000000), l(0x40400000)
    r1.w = r1.w * r1.w;                                                                                                     // mul r1.w, r1.w, r1.w
    r1.w = r1.w * r2.x;                                                                                                     // mul r1.w, r1.w, r2.x
    r2.xy = r1.ww * (float4(SpecularAmount.x, ReflectionAmount.x, SpecularDecayThreshold.x, 0.0f)).xy;                      // mul r2.xy, r1.wwww, cb2[5].xyxx
    r0.xyz = r0.xyz * r2.xxx;                                                                                               // mul r0.xyz, r0.xyzx, r2.xxxx
    r2.xzw = v6.www * (float4(FerriteViewSunRadiance(), 0.0f)).xyz;                                                         // mul r2.xzw, v6.wwww, cb0[19].xxyz
    r0.xyz = r0.xyz * r2.xzw;                                                                                               // mul r0.xyz, r0.xyzx, r2.xzwx
    r1.w = dot(r1.xyz, r3.xyz);                                                                                             // dp3 r1.w, r1.xyzx, r3.xyzx
    r1.w = r1.w + r1.w;                                                                                                     // add r1.w, r1.w, r1.w
    r4.yzw = mad(r3.xyz, -r1.www, r1.xyz);                                                                                  // mad r4.yzw, r3.xxyz, -r1.wwww, r1.xxyz
    r1.x = saturate(dot(r3.xyz, -r1.xyz));                                                                                  // dp3_sat r1.x, r3.xyzx, -r1.xyzx
    r1.x = r1.x * -9.27999973f;                                                                                             // mul r1.x, r1.x, l(0xc1147ae1)
    r1.x = exp2(r1.x);                                                                                                      // exp r1.x, r1.x
    r1.y = mad(r4.x, -4.0f, 4.0f);                                                                                          // mad r1.y, r4.x, l(0xc0800000), l(0x40800000)
    r6.xyzw = mad(r4.xxxx, float4(1.04166675f, 0.474999994f, 0.0182291996f, 0.25f), float4(0.0f, 0.0f, -0.015625f, 0.75f)); // mad r6.xyzw, r4.xxxx, l(0x3f855556, 0x3ef33333, 0x3c955567, 0x3e800000), l(0x00000000, 0x00000000, 0xbc800000, 0x3f400000)
    r4.xyzw = FerritePrimitiveReflection(r4.yzw, r1.y).xyzw;                                                                // sample_l r4.xyzw, r4.yzwy, t15.xyzw, s15, r1.y
    r1.y = r4.w + 9.99999997e-07f;                                                                                          // add r1.y, r4.w, l(0x358637bd)
    r1.y = 1.0f / r1.y;                                                                                                     // div r1.y, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r1.y
    r1.yzw = r1.yyy * r4.xyz;                                                                                               // mul r1.yzw, r1.yyyy, r4.xxyz
    r1.x = min(r1.x, r6.y);                                                                                                 // min r1.x, r1.x, r6.y
    r1.x = mad(r6.x, r1.x, r6.z);                                                                                           // mad r1.x, r6.x, r1.x, r6.z
    r3.w = -r1.x + r6.w;                                                                                                    // add r3.w, -r1.x, r6.w
    r4.xyz = saturate(mad(r5.xyz, r3.www, r1.xxx));                                                                         // mad_sat r4.xyz, r5.xyzx, r3.wwww, r1.xxxx
    r1.xyz = r1.yzw * r4.xyz;                                                                                               // mul r1.xyz, r1.yzwy, r4.xyzx
    r1.xyz = r2.yyy * r1.xyz;                                                                                               // mul r1.xyz, r2.yyyy, r1.xyzx
    r0.xyz = mad(r1.xyz, v7.xyz, r0.xyz);                                                                                   // mad r0.xyz, r1.xyzx, v7.xyzx, r0.xyzx
    r1.xyzw = ColorMap.Sample(ColorMapSampler, v5.xy).xyzw;                                                                 // sample r1.xyzw, v5.xyxx, t1.xyzw, s4
    r1.xyzw = r1.xyzw * v2.xyzw;                                                                                            // mul r1.xyzw, r1.xyzw, v2.xyzw
    r0.xyz = r0.xyz / max(r1.www, 1.0e-6f);                                                                                 // div r0.xyz, r0.xyzx, r1.wwww
    r3.xyz = FerriteDirectionalLighting(r3.xyz);                                                                            // MAPPED (light-grid lookup on r3.xyz, t13)
    r3.xyz = r3.xyz * r3.xyz;                                                                                               // mul r3.xyz, r3.xyzx, r3.xyzx
    r3.xyz = r3.xyz * float3(32.0f, 32.0f, 32.0f);                                                                          // mul r3.xyz, r3.xyzx, l(0x42000000, 0x42000000, 0x42000000, 0x00000000)
    r2.xyz = mad(r0.www, r2.xzw, r3.xyz);                                                                                   // mad r2.xyz, r0.wwww, r2.xzwx, r3.xyzx
    r1.xyz = r1.xyz * r1.xyz;                                                                                               // mul r1.xyz, r1.xyzx, r1.xyzx
    o0.w = sqrt(r1.w);                                                                                                      // sqrt o0.w, r1.w
    r0.xyz = mad(r1.xyz, r2.xyz, r0.xyz);                                                                                   // mad r0.xyz, r1.xyzx, r2.xyzx, r0.xyzx
    r0.xyz = r0.xyz + -v0.xyz;                                                                                              // add r0.xyz, r0.xyzx, -v0.xyzx
    r0.xyz = mad(v1.www, r0.xyz, v0.xyz);                                                                                   // mad r0.xyz, v1.wwww, r0.xyzx, v0.xyzx
    /* E1: r0 * SceneColorPreExposure (= hdrControl0.x) */                                                                  // mul r0.xyz, r0.xyzx, cb0[20].xxxx
    /* E1: the Gamma2 transfer */                                                                                           // sqrt o0.xyz, r0.xyzx
    /* ret */                                                                                                               // ret
    output.EmissiveColor = r0.xyz;
    output.Opacity = o0.w;
}

""";

    /// <summary>Viewmodel transparent glass PS C6FEED7D (85 instruction slots) with VS 128C220C fog + SH ratio.</summary>
    internal static readonly string ViewmodelTransparentHlsl = T6SceneFog.Hlsl + """
// Transcribed retail viewmodel transparent glass program PS C6FEED7D (T6OpticMaterial.cs header).

""" + TangentSignHelper + T6LprobeShader.Vertex + """
void LprobePixel(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
{
    precise float4 v0 = float4(input.Custom[1].xyz, 0.0f);
    precise float4 v1 = float4(input.WorldPosition - FerriteCameraOrigin(), input.Custom[1].w);
    precise float4 v2 = input.VertexColor;
    precise float4 v3 = float4(input.WorldNormal, 0.0f);
    precise float4 v4 = float4(input.WorldTangent, T6TangentSign(input));
    precise float4 v5 = float4(input.TexCoord0, 0.0f, 0.0f);
    precise float4 v6 = float4(0.0f, 0.0f, 0.0f, FerritePrimaryLightVisibility());
    precise float4 v7 = input.Custom[0];
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f, r3 = 0.0f, r4 = 0.0f, r5 = 0.0f, r6 = 0.0f;
    precise float4 o0 = 0.0f;
    r0.x = dot(v1.xyz, v1.xyz);                                                                                             // dp3 r0.x, v1.xyzx, v1.xyzx
    r0.x = rsqrt(r0.x);                                                                                                     // rsq r0.x, r0.x
    r0.yzw = mad(-v1.xyz, r0.xxx, (float4(FerriteViewSunDirection(), 0.0f)).xyz);                                           // mad r0.yzw, -v1.xxyz, r0.xxxx, cb0[18].xxyz
    r1.xyz = r0.xxx * v1.xyz;                                                                                               // mul r1.xyz, r0.xxxx, v1.xyzx
    r0.x = dot(r0.yzw, r0.yzw);                                                                                             // dp3 r0.x, r0.yzwy, r0.yzwy
    r0.x = rsqrt(r0.x);                                                                                                     // rsq r0.x, r0.x
    r0.xyz = r0.xxx * r0.yzw;                                                                                               // mul r0.xyz, r0.xxxx, r0.yzwy
    r0.w = dot(v3.xyz, v3.xyz);                                                                                             // dp3 r0.w, v3.xyzx, v3.xyzx
    r0.w = rsqrt(r0.w);                                                                                                     // rsq r0.w, r0.w
    r2.xyz = r0.www * v3.xyz;                                                                                               // mul r2.xyz, r0.wwww, v3.xyzx
    r3.xyz = r2.zxy * v4.yzx;                                                                                               // mul r3.xyz, r2.zxyz, v4.yzxy
    r3.xyz = mad(r2.yzx, v4.zxy, -r3.xyz);                                                                                  // mad r3.xyz, r2.yzxy, v4.zxyz, -r3.xyzx
    r3.xyz = r3.xyz * v4.www;                                                                                               // mul r3.xyz, r3.xyzx, v4.wwww
    r4.xyzw = NormalMap.Sample(NormalMapSampler, v5.xy).xyzw;                                                               // sample r4.xyzw, v5.xyxx, t0.xyzw, s1
    r4.xy = mad(r4.xy, float2(4.01574802f, 4.01574802f), float2(-2.01574802f, -2.01574802f));                               // mad r4.xy, r4.xyxx, l(0x40808102, 0x40808102, 0x00000000, 0x00000000), l(0xc0010204, 0xc0010204, 0x00000000, 0x00000000)
    r2.xyz = mad(r4.xxx, v4.xyz, r2.xyz);                                                                                   // mad r2.xyz, r4.xxxx, v4.xyzx, r2.xyzx
    r2.xyz = mad(r4.yyy, r3.xyz, r2.xyz);                                                                                   // mad r2.xyz, r4.yyyy, r3.xyzx, r2.xyzx
    r0.w = dot(r2.xyz, r2.xyz);                                                                                             // dp3 r0.w, r2.xyzx, r2.xyzx
    r0.w = rsqrt(r0.w);                                                                                                     // rsq r0.w, r0.w
    r2.xyz = r0.www * r2.xyz;                                                                                               // mul r2.xyz, r0.wwww, r2.xyzx
    r0.w = saturate(dot(r2.xyz, r0.xyz));                                                                                   // dp3_sat r0.w, r2.xyzx, r0.xyzx
    r0.x = saturate(dot(r0.xyz, (float4(FerriteViewSunDirection(), 0.0f)).xyz));                                            // dp3_sat r0.x, r0.xyzx, cb0[18].xyzx
    r0.y = log2(r0.w);                                                                                                      // log r0.y, r0.w
    r3.xyzw = SpecularMap.Sample(SpecularMapSampler, v5.xy).xyzw;                                                           // sample r3.xyzw, v5.xyxx, t2.xyzw, s2
    r0.z = r3.w * 13.0f;                                                                                                    // mul r0.z, r3.w, l(0x41500000)
    r0.z = exp2(r0.z);                                                                                                      // exp r0.z, r0.z
    r0.y = r0.y * r0.z;                                                                                                     // mul r0.y, r0.y, r0.z
    r0.z = mad(r0.z, 0.125f, 0.25f);                                                                                        // mad r0.z, r0.z, l(0x3e000000), l(0x3e800000)
    r0.y = exp2(r0.y);                                                                                                      // exp r0.y, r0.y
    r0.y = r0.y * r0.z;                                                                                                     // mul r0.y, r0.y, r0.z
    r0.z = r0.x * r0.x;                                                                                                     // mul r0.z, r0.x, r0.x
    r0.x = r0.x * -10.0f;                                                                                                   // mul r0.x, r0.x, l(0xc1200000)
    r0.x = exp2(r0.x);                                                                                                      // exp r0.x, r0.x
    r0.w = saturate(r3.w + 0.545000017f);                                                                                   // add_sat r0.w, r3.w, l(0x3f0b851f)
    r0.z = mad(r0.z, r0.w, -r0.w);                                                                                          // mad r0.z, r0.z, r0.w, -r0.w
    r0.z = r0.z + 1.00999999f;                                                                                              // add r0.z, r0.z, l(0x3f8147ae)
    r0.w = saturate(dot((float4(FerriteViewSunDirection(), 0.0f)).xyz, r2.xyz));                                            // dp3_sat r0.w, cb0[18].xyzx, r2.xyzx
    r0.z = r0.w / r0.z;                                                                                                     // div r0.z, r0.w, r0.z
    r0.y = r0.z * r0.y;                                                                                                     // mul r0.y, r0.z, r0.y
    r4.xyz = mad(-r3.xyz, r3.xyz, float3(1.0f, 1.0f, 1.0f));                                                                // mad r4.xyz, -r3.xyzx, r3.xyzx, l(0x3f800000, 0x3f800000, 0x3f800000, 0x00000000)
    r3.xyz = r3.xyz * r3.xyz;                                                                                               // mul r3.xyz, r3.xyzx, r3.xyzx
    r4.xyz = mad(r4.xyz, r0.xxx, r3.xyz);                                                                                   // mad r4.xyz, r4.xyzx, r0.xxxx, r3.xyzx
    r0.xyz = r0.yyy * r4.xyz;                                                                                               // mul r0.xyz, r0.yyyy, r4.xyzx
    r0.xyz = r0.xyz * (float4(SpecularAmount.x, ReflectionAmount.x, 0.0f, 0.0f)).xxx;                                       // mul r0.xyz, r0.xyzx, cb2[5].xxxx
    r4.xyz = v6.www * (float4(FerriteViewSunRadiance(), 0.0f)).xyz;                                                         // mul r4.xyz, v6.wwww, cb0[19].xyzx
    r0.xyz = r0.xyz * r4.xyz;                                                                                               // mul r0.xyz, r0.xyzx, r4.xyzx
    r1.w = dot(r1.xyz, r2.xyz);                                                                                             // dp3 r1.w, r1.xyzx, r2.xyzx
    r1.w = r1.w + r1.w;                                                                                                     // add r1.w, r1.w, r1.w
    r5.xyz = mad(r2.xyz, -r1.www, r1.xyz);                                                                                  // mad r5.xyz, r2.xyzx, -r1.wwww, r1.xyzx
    r1.x = saturate(dot(r2.xyz, -r1.xyz));                                                                                  // dp3_sat r1.x, r2.xyzx, -r1.xyzx
    r1.x = r1.x * -9.27999973f;                                                                                             // mul r1.x, r1.x, l(0xc1147ae1)
    r1.x = exp2(r1.x);                                                                                                      // exp r1.x, r1.x
    r1.y = mad(r3.w, -4.0f, 4.0f);                                                                                          // mad r1.y, r3.w, l(0xc0800000), l(0x40800000)
    r6.xyzw = mad(r3.wwww, float4(1.04166675f, 0.474999994f, 0.0182291996f, 0.25f), float4(0.0f, 0.0f, -0.015625f, 0.75f)); // mad r6.xyzw, r3.wwww, l(0x3f855556, 0x3ef33333, 0x3c955567, 0x3e800000), l(0x00000000, 0x00000000, 0xbc800000, 0x3f400000)
    r5.xyzw = FerritePrimitiveReflection(r5.xyz, r1.y).xyzw;                                                                // sample_l r5.xyzw, r5.xyzx, t15.xyzw, s15, r1.y
    r1.y = r5.w + 9.99999997e-07f;                                                                                          // add r1.y, r5.w, l(0x358637bd)
    r1.y = 1.0f / r1.y;                                                                                                     // div r1.y, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r1.y
    r1.yzw = r1.yyy * r5.xyz;                                                                                               // mul r1.yzw, r1.yyyy, r5.xxyz
    r1.x = min(r1.x, r6.y);                                                                                                 // min r1.x, r1.x, r6.y
    r1.x = mad(r6.x, r1.x, r6.z);                                                                                           // mad r1.x, r6.x, r1.x, r6.z
    r2.w = -r1.x + r6.w;                                                                                                    // add r2.w, -r1.x, r6.w
    r3.xyz = saturate(mad(r3.xyz, r2.www, r1.xxx));                                                                         // mad_sat r3.xyz, r3.xyzx, r2.wwww, r1.xxxx
    r1.xyz = r1.yzw * r3.xyz;                                                                                               // mul r1.xyz, r1.yzwy, r3.xyzx
    r1.xyz = r1.xyz * (float4(SpecularAmount.x, ReflectionAmount.x, 0.0f, 0.0f)).yyy;                                       // mul r1.xyz, r1.xyzx, cb2[5].yyyy
    r0.xyz = mad(r1.xyz, v7.xyz, r0.xyz);                                                                                   // mad r0.xyz, r1.xyzx, v7.xyzx, r0.xyzx
    r1.xyzw = ColorMap.Sample(ColorMapSampler, v5.xy).xyzw;                                                                 // sample r1.xyzw, v5.xyxx, t1.xyzw, s3
    r1.xyzw = r1.xyzw * v2.xyzw;                                                                                            // mul r1.xyzw, r1.xyzw, v2.xyzw
    r0.xyz = r0.xyz / max(r1.www, 1.0e-6f);                                                                                 // div r0.xyz, r0.xyzx, r1.wwww
    r2.xyz = FerriteDirectionalLighting(r2.xyz);                                                                            // MAPPED (light-grid lookup on r2.xyz, t13)
    r2.xyz = r2.xyz * r2.xyz;                                                                                               // mul r2.xyz, r2.xyzx, r2.xyzx
    r2.xyz = r2.xyz * float3(32.0f, 32.0f, 32.0f);                                                                          // mul r2.xyz, r2.xyzx, l(0x42000000, 0x42000000, 0x42000000, 0x00000000)
    r2.xyz = mad(r0.www, r4.xyz, r2.xyz);                                                                                   // mad r2.xyz, r0.wwww, r4.xyzx, r2.xyzx
    r1.xyz = r1.xyz * r1.xyz;                                                                                               // mul r1.xyz, r1.xyzx, r1.xyzx
    o0.w = sqrt(r1.w);                                                                                                      // sqrt o0.w, r1.w
    r0.xyz = mad(r1.xyz, r2.xyz, r0.xyz);                                                                                   // mad r0.xyz, r1.xyzx, r2.xyzx, r0.xyzx
    r0.xyz = r0.xyz + -v0.xyz;                                                                                              // add r0.xyz, r0.xyzx, -v0.xyzx
    r0.xyz = mad(v1.www, r0.xyz, v0.xyz);                                                                                   // mad r0.xyz, v1.wwww, r0.xyzx, v0.xyzx
    /* E1: r0 * SceneColorPreExposure (= hdrControl0.x) */                                                                  // mul r0.xyz, r0.xyzx, cb0[20].xxxx
    /* E1: the Gamma2 transfer */                                                                                           // sqrt o0.xyz, r0.xyzx
    /* ret */                                                                                                               // ret
    output.EmissiveColor = r0.xyz;
    output.Opacity = o0.w;
}

""";

    /// <summary>Dynamic collimated 3D reticle PS 31A354E6 + VS EE7BDFAD parallax UV.</summary>
    internal static readonly string ReticleDynamicHlsl = """
// Transcribed retail dynamic 3D reticle program VS EE7BDFAD / PS 31A354E6 (T6OpticMaterial.cs header).

""" + ReticleHelpers + """
void LprobePixel(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
{
    precise float3 viewVec = input.WorldPosition - FerriteCameraOrigin();
    precise float3 viewDir = viewVec * rsqrt(max(dot(viewVec, viewVec), 1.0e-12f));
    precise float3 worldT = input.WorldTangent * rsqrt(max(dot(input.WorldTangent, input.WorldTangent), 1.0e-12f));
    precise float3 worldB = input.WorldBitangent * rsqrt(max(dot(input.WorldBitangent, input.WorldBitangent), 1.0e-12f));
    precise float2 reticleUv = float2(
        mad(dot(worldT, viewDir), ColorMapScale.x, 0.5f),
        mad(-dot(worldB, viewDir), ColorMapScale.x, 0.5f));
    precise float4 v1 = float4(input.TexCoord0, reticleUv);
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f, r3 = 0.0f;
    bool oob = (v1.z < 0.0f) || (v1.w < 0.0f) || (1.0f < v1.z) || (1.0f < v1.w);                                            // lt + or bounds check on v1.zw
    r1.xyzw = ColorMap.Sample(ColorMapSampler, v1.zw).xyzw;                                                                 // sample r1.xyzw, v1.zwzz, t2.xyzw, s3
    r0.yz = oob ? float2(0.0f, 0.0f) : r1.xy;                                                                               // movc r0.yz, r0.xxxx, l(0,0,0,0), r1.xxyx
    r0.w = r1.z * Background.x;                                                                                             // mul r0.w, r1.z, cb2[7].x
    r1.w = oob ? 0.0f : r0.w;                                                                                               // movc r1.w, r0.x, l(0), r0.w
    r0.x = r0.z > 0.0f ? exp2(log2(r0.z) * GlowFalloff.x) : 0.0f;                                                           // log r0.x, r0.z; mul r0.x, r0.x, cb2[6].z; exp r0.x, r0.x
    r0.yzw = r0.yyy * ReticleColor.xyz;                                                                                     // mul r0.yzw, r0.yyyy, cb2[7].yyzw
    r2.xyz = r0.xxx * GlowColor.xyz;                                                                                        // mul r2.xyz, r0.xxxx, cb2[5].xyzx
    r3.xy = v1.xy * NoiseScale.xx;                                                                                          // mul r3.xy, v1.xyxx, cb2[6].xxxx
    r3.xyzw = DetailMap.Sample(DetailMapSampler, r3.xy).xyzw;                                                               // sample r3.xyzw, r3.xyxx, t1.xyzw, s2
    r2.xyz = r2.xyz * r3.xxx;                                                                                               // mul r2.xyz, r2.xyzx, r3.xxxx
    r0.x = mad(-ColorMapNoise.x, r3.x, 1.0f);                                                                               // mad r0.x, -cb2[6].w, r3.x, l(0x3f800000)
    r0.xyz = mad(r0.yzw, r0.xxx, r2.xyz);                                                                                   // mad r0.xyz, r0.yzwy, r0.xxxx, r2.xyzx
    r0.xyz = r0.xyz * EmissiveAmount.xxx;                                                                                   // mul r0.xyz, r0.xyzx, cb2[5].wwww
    r1.xyz = r0.xyz * r0.xyz;                                                                                               // mul r1.xyz, r0.xyzx, r0.xyzx
    r0.x = -(T6WeaponParam0()).y + 1.0f;                                                                                    // add r0.x, -cb1[31].y, l(0x3f800000)
    r0.xyzw = r0.xxxx * r1.xyzw;                                                                                            // mul r0.xyzw, r0.xxxx, r1.xyzw
    r1.x = saturate((T6WeaponParam0()).w + (T6WeaponParam0()).w);                                                           // add_sat r1.x, cb1[31].w, cb1[31].w
    r0.xyzw = r0.xyzw * r1.xxxx;                                                                                            // mul r0.xyzw, r0.xyzw, r1.xxxx
    /* E1: r0 * SceneColorPreExposure (= hdrControl0.x); sqrt */                                                            // mul r0.xyz, r0.xyzx, cb0[20].xxxx; sqrt o0.xyz, r0.xyzx
    output.EmissiveColor = r0.xyz;
    output.Opacity = r0.w;
}

""";

    /// <summary>Dynamic 2-color target-finder 3D reticle PS 3B69146F + VS C4D33235 parallax UV.</summary>
    internal static readonly string ReticleDynamic2ColorsHlsl = """
// Transcribed retail dynamic 2-color 3D reticle program VS C4D33235 / PS 3B69146F (T6OpticMaterial.cs header).

""" + ReticleHelpers + """
void LprobePixel(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
{
    precise float3 viewVec = input.WorldPosition - FerriteCameraOrigin();
    precise float3 viewDir = viewVec * rsqrt(max(dot(viewVec, viewVec), 1.0e-12f));
    precise float3 worldT = input.WorldTangent * rsqrt(max(dot(input.WorldTangent, input.WorldTangent), 1.0e-12f));
    precise float3 worldB = input.WorldBitangent * rsqrt(max(dot(input.WorldBitangent, input.WorldBitangent), 1.0e-12f));
    precise float2 reticleUv = float2(
        mad(dot(worldT, viewDir), ColorMapScale.x, 0.5f),
        mad(-dot(worldB, viewDir), ColorMapScale.x, 0.5f));
    precise float4 v1 = float4(input.TexCoord0, reticleUv);
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f;
    r0.xyz = -GlowColor.xyz + GlowAltColor.xyz;                                                                             // add r0.xyz, -cb2[5].xyzx, cb2[9].xyzx
    r0.xyz = mad((T6WeaponParam0()).zzz, r0.xyz, GlowColor.xyz);                                                            // mad r0.xyz, cb1[31].zzzz, r0.xyzx, cb2[5].xyzx
    r1.xyzw = ColorMap.Sample(ColorMapSampler, v1.zw).xyzw;                                                                 // sample r1.xyzw, v1.zwzz, t1.xyzw, s2
    r0.w = r1.y > 0.0f ? exp2(log2(r1.y) * GlowFalloff.x) : 0.0f;                                                           // log r0.w, r1.y; mul r0.w, r0.w, cb2[6].z; exp r0.w, r0.w
    r0.xyz = r0.xyz * r0.www;                                                                                               // mul r0.xyz, r0.xyzx, r0.wwww
    r1.yw = v1.xy * NoiseScale.xx;                                                                                          // mul r1.yw, v1.xxxy, cb2[6].xxxx
    r2.xyzw = DetailMap.Sample(DetailMapSampler, r1.yw).xyzw;                                                               // sample r2.xyzw, r1.ywyy, t0.xyzw, s1
    r0.xyz = r0.xyz * r2.xxx;                                                                                               // mul r0.xyz, r0.xyzx, r2.xxxx
    r0.w = mad(-ColorMapNoise.x, r2.x, 1.0f);                                                                               // mad r0.w, -cb2[6].w, r2.x, l(0x3f800000)
    r2.xyz = -ReticleColor.xyz + ReticleAltColor.xyz;                                                                       // add r2.xyz, -cb2[7].yzwy, cb2[8].xyzx
    r2.xyz = mad((T6WeaponParam0()).zzz, r2.xyz, ReticleColor.xyz);                                                         // mad r2.xyz, cb1[31].zzzz, r2.xyzx, cb2[7].yzwy
    r1.xyw = r1.xxx * r2.xyz;                                                                                               // mul r1.xyw, r1.xxxx, r2.xyxz
    r2.w = r1.z * Background.x;                                                                                             // mul r2.w, r1.z, cb2[7].x
    r0.xyz = mad(r1.xyw, r0.www, r0.xyz);                                                                                   // mad r0.xyz, r1.xywx, r0.wwww, r0.xyzx
    r0.xyz = r0.xyz * EmissiveAmount.xxx;                                                                                   // mul r0.xyz, r0.xyzx, cb2[5].wwww
    r2.xyz = r0.xyz * r0.xyz;                                                                                               // mul r2.xyz, r0.xyzx, r0.xyzx
    r0.x = -(T6WeaponParam0()).y + 1.0f;                                                                                    // add r0.x, -cb1[31].y, l(0x3f800000)
    r0.xyzw = r0.xxxx * r2.xyzw;                                                                                            // mul r0.xyzw, r0.xxxx, r2.xyzw
    /* E1: r0 * SceneColorPreExposure (= hdrControl0.x); sqrt */                                                            // mul r0.xyz, r0.xyzx, cb0[20].xxxx; sqrt o0.xyz, r0.xyzx
    output.EmissiveColor = r0.xyz;
    output.Opacity = r0.w;
}

""";

    /// <summary>Static 3D reticle PS 5566D8EC (20 instruction slots).</summary>
    internal static readonly string ReticleStaticHlsl = """
// Transcribed retail static 3D reticle program VS B1E84283 / PS 5566D8EC (T6OpticMaterial.cs header).

""" + ReticleHelpers + """
void LprobePixel(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
{
    precise float4 v1 = float4(input.TexCoord0, 0.0f, 0.0f);
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f;
    r0.xyzw = ColorMap.Sample(ColorMapSampler, v1.xy).xyzw;                                                                 // sample r0.xyzw, v1.xyxx, t0.xyzw, s2
    r1.xyzw = r0.xxxz * float4(ReticleColor.xyz, Background.x);                                                             // mul r1.xyzw, r0.xxxz, cb2[7].yzwx
    r0.x = r0.y > 0.0f ? exp2(log2(r0.y) * GlowFalloff.x) : 0.0f;                                                           // log r0.y, r0.y; mul r0.x, r0.y, cb2[6].z; exp r0.x, r0.x
    r0.xyz = r0.xxx * GlowColor.xyz;                                                                                        // mul r0.xyz, r0.xxxx, cb2[5].xyzx
    r2.xy = input.ScreenUV * NoiseScale.xx;                                                                                 // div r2.xy, v2.xyxx, cb0[95].xyxx; mul r2.xy, r2.xyxx, cb2[6].xxxx
    r2.xyzw = DetailMap.Sample(DetailMapSampler, r2.xy).xyzw;                                                               // sample r2.xyzw, r2.xyxx, t1.xyzw, s1
    r0.xyz = r0.xyz * r2.xxx;                                                                                               // mul r0.xyz, r0.xyzx, r2.xxxx
    r0.w = mad(-ColorMapNoise.x, r2.x, 1.0f);                                                                               // mad r0.w, -cb2[6].w, r2.x, l(0x3f800000)
    r0.xyz = mad(r1.xyz, r0.www, r0.xyz);                                                                                   // mad r0.xyz, r1.xyzx, r0.wwww, r0.xyzx
    r0.xyz = r0.xyz * EmissiveAmount.xxx;                                                                                   // mul r0.xyz, r0.xyzx, cb2[5].wwww
    r1.xyz = r0.xyz * r0.xyz;                                                                                               // mul r1.xyz, r0.xyzx, r0.xyzx
    r0.x = -(T6WeaponParam0()).y + 1.0f;                                                                                    // add r0.x, -cb1[31].y, l(0x3f800000)
    r0.xyzw = r0.xxxx * r1.xyzw;                                                                                            // mul r0.xyzw, r0.xxxx, r1.xyzw
    /* E1: r0 * SceneColorPreExposure (= hdrControl0.x); sqrt */                                                            // mul r0.xyz, r0.xyzx, cb0[20].xxxx; sqrt o0.xyz, r0.xyzx
    output.EmissiveColor = r0.xyz;
    output.Opacity = r0.w;
}

""";
}
