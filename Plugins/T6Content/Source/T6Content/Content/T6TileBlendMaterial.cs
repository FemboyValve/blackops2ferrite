using System.Security.Cryptography;
using T6.Content.Ui;

namespace T6.Content;

/// <summary>Verified material inputs of the mlv no-spec rock tile-blend shader (retail program pair VS CABB5FF9 / PS 1ED784F3).</summary>
public sealed record T6TileBlendMaterial(IReadOnlyList<T6MaterialTexture> Textures,
    IReadOnlyList<T6MaterialConstant> Constants);

internal static class T6TileBlendShader
{
    internal const string VertexSha256 = "CABB5FF9B9F208485A493010E69487B02882AA4781560F8CE4387A2060ED037E";
    internal const string PixelSha256 = "1ED784F3782572ECFAB4122045BF56098BC46E8239D3C21717EF7891AEB2589B";
    // Slots t0..t5 and cb2 offsets 80,88,92,96,100,104 of the retail pass.
    internal static readonly uint[] TextureHashes = [3976875907, 329745474, 3069501348, 3400726183, 3580385162, 2643103145];
    internal static readonly uint[] ConstantHashes = [404288371, 4005921460, 523422290, 2569221807, 4266698135, 2106384112];
    internal static readonly string[] TextureNames = ["MacroAoMix", "MacroNormal", "MicroNormal1", "MicroNormal2", "MicroColor1", "MicroColor2"];
    internal static readonly string[] ConstantNames = ["MicroScale1", "MicroHeight1", "MacroHeight", "AoDiffuseAdjust", "MicroHeight2", "MicroScale2"];

    internal static T6TileBlendMaterial? Extract(T6UiMaterial material, int technique)
    {
        if (technique != 5)
            return null;
        var textureTable = material.Textures;
        if (textureTable.Count != 6 || !TextureHashes.All(h => textureTable.Any(t => t.NameHash == h)))
            return null;
        byte[]? vs = material.VertexShaderProgram(technique, 0), ps = material.PixelShaderProgram(technique, 0);
        if (vs is null || ps is null || Convert.ToHexString(SHA256.HashData(vs)) != VertexSha256 ||
            Convert.ToHexString(SHA256.HashData(ps)) != PixelSha256)
            return null;
        var pass = material.Technique(technique)!.Passes;
        if (pass.Count != 1)
            throw new InvalidDataException($"tile-blend material '{material.Name}' has more than one pass");
        var textures = TextureHashes.Select(h => textureTable.Single(t => t.NameHash == h)).ToArray();
        var constants = ConstantHashes.Select(h => material.Constants.Single(c => c.NameHash == h)).ToArray();
        var arguments = material.RawArguments(technique, 0)!;
        ushort[] locations = [80, 88, 92, 96, 100, 104];
        for (int i = 0; i < constants.Length; ++i)
        {
            var type = i is 0 or 5 ? T6MaterialArgumentType.MaterialVertexConst : T6MaterialArgumentType.MaterialPixelConst;
            var binding = arguments.Single(a => a.Type == type && a.Value == ConstantHashes[i]);
            if (binding.Buffer != 2 || binding.Location != locations[i] || binding.Size != (i is 0 or 5 ? 8 : 4))
                throw new InvalidDataException($"tile-blend material '{material.Name}' constant slot {i} changed");
        }
        for (int i = 0; i < textures.Length; ++i)
        {
            var binding = pass[0].MaterialSamplers.Single(a => a.Value == TextureHashes[i]);
            if (binding.TextureIndex != i || string.IsNullOrEmpty(textures[i].ImageName))
                throw new InvalidDataException($"tile-blend material '{material.Name}' texture slot {i} changed");
        }
        if (constants.Any(c => !float.IsFinite(c.X) || !float.IsFinite(c.Y) || !float.IsFinite(c.Z) || !float.IsFinite(c.W)))
            throw new InvalidDataException($"tile-blend material '{material.Name}' has non-finite constants");
        return new(textures, constants);
    }

    internal const string VertexEntry = "TileBlendVertex";
    internal const string PixelEntry = "TileBlendPixel";

    // The retail program pair VS CABB5FF9 / PS 1ED784F3 (mlv_sw4_3d_cod7_tile_blend, the five mp_raid rock materials),
    // transcribed from `fxc /dumpbin /Lx` of the zone bytecode in retail order (one statement per instruction, the
    // instruction as the trailing comment, `precise` registers; Tools/transcribe_sm4.py conventions):
    //   VS o0.xyz / o1.w (the vertex fog)   -> Custom[1] = T6SceneFogVertex(position - camera) (T6LprobeMaterial.cs)
    //   VS o8 = uv * (Micro_1_Scale, Micro_2_Scale) (cb2[5].xy, cb2[6].zw) -> Custom[2]
    //   PS cb2[5].z Micro_1_Height, cb2[5].w Macro_Height, cb2[6].x AO_Diffuse_Adj, cb2[6].y Micro_2_Height and
    //   t0..t5 -> the material constants and textures (ConstantNames / TextureNames, slot order)
    // The material kernel (normal blend, AO, albedo) is the retail program's. The lighting between them is not yet
    // retail's: the PS lights with the static model's light-grid lookup (t13 at N * lightingLookupScale / max|N| +
    // gridLightingCoordsAndVis) times the VS's per-vertex ratio TEXCOORD1^2 * 32 / gridLightingSH(N) (the mlv vertex
    // lighting stream) plus N.L * sunDiffuse * the vertex's primary light visibility. Those inputs (the placement's
    // light-grid sample and the vertex lighting stream) are G-B5b / G-E8a / G-B5d; until then the DefaultLit template
    // lights BaseColor (an approximation, not retail parity: docs/material_shaders.md "Lit materials").
    // PORT-DIVERGENCE (lighting, until G-B5d). The retail tail is exact on that lighting: the PS ends
    //   mad r0.xyz, albedo, lighting, -fogColor ; mad r0.xyz, fogWeight, r0, fogColor
    // = fogWeight * albedo * lighting + (fogColor - fogWeight * fogColor), which the DefaultLit output
    // `BaseColor * lighting + EmissiveColor` expresses with BaseColor = fogWeight * albedo and EmissiveColor =
    // fogColor - fogWeight * fogColor (every BaseColor-scaled engine term is fogged; the engine's own range fog is off
    // for the BO2 view). The result is linear radiance before hdrControl0; the template's E1 encoding is the retail
    // `* hdrControl0.x; sqrt` (Docs/T6SceneRadianceContract.md section 3 step 4).
    internal static readonly string Hlsl = T6SceneFog.Hlsl + """
// Transcribed retail tile-blend program pair VS CABB5FF9 / PS 1ED784F3 (T6TileBlendMaterial.cs).
void TileBlendVertex(FerriteMaterialVertexInputs input, inout FerriteMaterialVertexOutputs output)
{
    precise float4 o8 = 0.0f;
    output.Custom[1] = T6SceneFogVertex(input.WorldPosition - FerriteCameraOrigin()); // o0.xyz, o1.w
    o8.xy = input.TexCoord0 * (MicroScale1).xy;                        // mul o8.xy, v2.xyxx, cb2[5].xyxx
    o8.zw = input.TexCoord0 * (MicroScale2).xy;                        // mul o8.zw, v2.xxxy, cb2[6].zzzw
    output.Custom[2] = o8;
}

void TileBlendPixel(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
{
    precise float4 v0 = float4(input.Custom[1].xyz, 0.0f);
    precise float4 v1 = float4(0.0f, 0.0f, 0.0f, input.Custom[1].w);
    precise float4 v2 = input.VertexColor;
    precise float4 v5 = float4(input.TexCoord0, 0.0f, 0.0f);
    precise float4 v8 = input.Custom[2];
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f, r3 = 0.0f;
    r0.xyzw = MicroNormal1.Sample(MicroNormal1Sampler, v8.xy).xyzw;                            // sample r0.xyzw, v8.xyxx, t2.xyzw, s3
    r0.xy = mad(r0.xy, float2(4.01574802f, 4.01574802f), float2(-2.01574802f, -2.01574802f)); // mad r0.xy, r0.xyxx, l(0x40808102, 0x40808102, 0x00000000, 0x00000000), l(0xc0010204, 0xc0010204, 0x00000000, 0x00000000)
    r1.xyzw = MicroNormal2.Sample(MicroNormal2Sampler, v8.zw).xyzw;                            // sample r1.xyzw, v8.zwzz, t3.xyzw, s2
    r0.zw = mad(r1.xy, float2(4.01574802f, 4.01574802f), float2(-2.01574802f, -2.01574802f)); // mad r0.zw, r1.xxxy, l(0x00000000, 0x00000000, 0x40808102, 0x40808102), l(0x00000000, 0x00000000, 0xc0010204, 0xc0010204)
    r1.xyzw = MacroAoMix.Sample(MacroAoMixSampler, v5.xy).xyzw;                                // sample r1.xyzw, v5.xyxx, t0.xyzw, s1
    r1.z = r1.y * r1.y;                                                                        // mul r1.z, r1.y, r1.y
    r1.w = r1.z * (MicroHeight2).x;                                                            // mul r1.w, r1.z, cb2[6].y
    r0.zw = r0.zw * r1.ww;                                                                     // mul r0.zw, r0.zzzw, r1.wwww
    r1.y = mad(-r1.y, r1.y, 1.0f);                                                             // mad r1.y, -r1.y, r1.y, l(0x3f800000)
    r1.x = saturate(mad(r1.x, r1.x, (AoDiffuseAdjust).x));                                     // mad_sat r1.x, r1.x, r1.x, cb2[6].x
    r1.y = r1.y * (MicroHeight1).x;                                                            // mul r1.y, r1.y, cb2[5].z
    r0.xy = mad(r1.yy, r0.xy, r0.zw);                                                          // mad r0.xy, r1.yyyy, r0.xyxx, r0.zwzz
    r2.xyzw = MacroNormal.Sample(MacroNormalSampler, v5.xy).xyzw;                              // sample r2.xyzw, v5.xyxx, t1.xyzw, s4
    r0.zw = mad(r2.xy, float2(4.01574802f, 4.01574802f), float2(-2.01574802f, -2.01574802f)); // mad r0.zw, r2.xxxy, l(0x00000000, 0x00000000, 0x40808102, 0x40808102), l(0x00000000, 0x00000000, 0xc0010204, 0xc0010204)
    r0.xy = mad((MacroHeight).xx, r0.zw, r0.xy);                                               // mad r0.xy, cb2[5].wwww, r0.zwzz, r0.xyxx
    // MAPPED (header): `dp3 r0.z, v3 .. mul r0.xyz, r0.wwww, r0.xyzx` build normalize(N + r0.x * T + r0.y * B): the
    // template's tangent-space Normal transform (T * x + B * y + N * 1, normalized). The lighting instructions
    // `max r0.w, |r0.z|, |r0.y| .. mad r0.xyz, r0.xxxx, r1.xywx, r0.yzwy` are the DefaultLit template's lighting, with
    // r1.x (scaling only the light-grid lookup, never the sun) as AmbientOcclusion: the template's AO split.
    output.Normal = float3(r0.xy, 1.0f);
    output.AmbientOcclusion = r1.x;
    r2.xyzw = MicroColor2.Sample(MicroColor2Sampler, v8.zw).xyzw;                              // sample r2.xyzw, v8.zwzz, t5.xyzw, s5
    r3.xyzw = MicroColor1.Sample(MicroColor1Sampler, v8.xy).xyzw;                              // sample r3.xyzw, v8.xyxx, t4.xyzw, s6
    r1.xyw = r2.xyz + -r3.xyz;                                                                 // add r1.xyw, r2.xyxz, -r3.xyxz
    r1.xyz = mad(r1.zzz, r1.xyw, r3.xyz);                                                      // mad r1.xyz, r1.zzzz, r1.xywx, r3.xyzx
    r1.xyz = r1.xyz * v2.xyz;                                                                  // mul r1.xyz, r1.xyzx, v2.xyzx
    r1.xyz = r1.xyz * r1.xyz;                                                                  // mul r1.xyz, r1.xyzx, r1.xyzx
    // mad r0.xyz, r1.xyzx, r0.xyzx, -v0.xyzx ; mad r0.xyz, v1.wwww, r0.xyzx, v0.xyzx: the fog lerp of the lit colour,
    // distributed over the template's `BaseColor * lighting + EmissiveColor` (header).
    output.BaseColor = r1.xyz * v1.www;
    output.EmissiveColor = mad(-v1.www, v0.xyz, v0.xyz);
    // mul r0.xyz, r0.xyzx, cb0[20].xxxx ; sqrt o0.xyz, r0.xyzx: E1 (SceneColorPreExposure = hdrControl0.x, Gamma2).
    // mov o0.w, l(0x3f800000): opaque.
}
""";
}
