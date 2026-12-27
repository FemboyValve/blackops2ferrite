using System.Security.Cryptography;
using T6.Content.Ui;

namespace T6.Content;

// ============================================================================
// The retail afterlife "ghost" character program (PS 8DABBAF5..., technique 5 pass 0 pimp_technique_sw4_3d_char_ghost2_noscript of
// the mc_sw4_3d_char_ghost2_noscript sets; on zm_prison the afterlife view arms mc/mtl_viewarm_zom_ghost). It is GENERATED like the
// cloth program (T6LprobeMaterial.cs header), by Tools/transcribe_sm4.py from the zone's ps_4_0 bytecode
// (`T6ContentTests material-shaders <install> zm_prison <dir> zom_ghost --mode=zombies --inspection --group=zclassic`,
// `fxc /dumpbin /Lx`): one statement per retail instruction, in retail order, the instruction kept as the trailing comment.
//
// Its vertex program is the cloth VS (VS B1BACC64..., same SHA-256; Extract verifies it), and its input signature is the cloth
// program's (TEXCOORD0..5, 7, 8 -> v0..v7, compared field by field). So v0..v7 are bound exactly as the cloth's, and the vertex
// function is LprobeVertex (SH ratio, vertex fog). The front half (normal map, sun specular, reflection probe, light grid) is the
// cloth program's, with the gloss and specular level from constants instead of a specular map. The program has NO colour map:
//   colour = ((Inside_Color + Inside_Add_Intensity) * vertexColour)^2 * (light grid + sun) + specular + reflection;
//   alpha  = min(rim smoothstep(__rim_min, __rim_max, N.V) * saturate(swatch1 * swatch2 * Inside_Detail_Intensity),
//                smoothstep(__inside_hole_min, __inside_hole_max, N.V) * swatch1 * swatch2 * Outside_Detail_Intensity);
//   both are multiplied by Overall_Intensity; o0.w = sqrt(alpha).
// The two swatches (c_gen_target_edgeeffect3_h / 2_h) scroll with gameTime.w. Swatch 2's uv is first rotated about (0.5, 0.5)
// by the program's literal rotation (cos 0.98229, sin 0.18738). Inside_Color (0, 3.75, 5) is the afterlife blue.
//
// Bindings (the program's reflection and the pass arguments):
//   PS t0 Normal_Map (s3, hash 2485960688), t1 Detail_Swatch_1 (s2, 1415073722), t2 Detail_Swatch_2 (s1, 1415073721): the pass's
//      MaterialPixelSampler arguments (Location low byte = t#). The material's fourth texture, sw_radiant_default, is never sampled.
//   PS cb2[5..10] ($Globals bytes 80..167): the 15 MaterialPixelConst arguments, packed by their Location into the six vector
//      parameters GhostRow5..GhostRow10 exactly as retail's buffer holds them (unused bytes 92, 144 and 148 stay 0).
//   PS cb2[4] gameTime (the CodePixelConst argument 0x01000019, $Globals byte 64): only .w (seconds) is read -> FerriteGameTime().
//   PS cb1[23] scriptVector0 -> T6ScriptVector0() (the cloth's source; zero for a primitive that never mapped one).
//   PS cb0[18..20], cb0[56] + t13, t15, cb0[114..116]: as the cloth program (MAPPED light grid, FerritePrimitiveReflection, the
//      T6View hero lighting rows, E1 tail).
//   Output: o0.w = sqrt(alpha) is the Opacity: the pass blends SrcAlpha / InvSrcAlpha (loadBits0 0x19288165: src 5, dst 6, op ADD,
//      back-face culled). The colour is the lit radiance after the fog lerp: EmissiveColor, then E1, as for the cornea.
//   PORT-DIVERGENCE: loadBits1 0xd keeps the retail depth write on, but Ferrite's translucent blend mode does not write depth. The
//      arms are a view model drawn in front of the world, so only the order of their own overlapping faces can differ.
// Shading model: Unlit with `lightingInputs`, as for the cornea: the program lights itself.
// ============================================================================

internal static class T6GhostShader
{
    internal const string PixelSha256 = "8DABBAF5CFEE434F6196581392D7DF8E0178ACC7CAF972C3CAE3C30804C833AB";
    internal const string ClothVertexSha256 = "B1BACC64D083FB8B2A60AB28E346E14BB6F0DD9CBF21930480F7DC647F42DABE";
    internal static readonly uint[] TextureHashes = [2485960688, 1415073722, 1415073721];
    internal static readonly string[] TextureNames = ["NormalMap", "DetailSwatch1", "DetailSwatch2"];
    /// <summary>The $Globals rows the program reads (cb2[5..10]) and their parameter names.</summary>
    internal const int FirstRow = 5;
    internal static readonly string[] RowNames = ["GhostRow5", "GhostRow6", "GhostRow7", "GhostRow8", "GhostRow9", "GhostRow10"];
    /// <summary>The pass's code pixel constants: gameTime (index 0x19) at $Globals byte 64, scriptVector0 (0xa9) at PerObjectConsts 368.</summary>
    const uint GameTimeArgument = 0x01000019, ScriptVector0Argument = 0x010000a9;
    const int MaterialConstantCount = 15;

    /// <summary>The textures and the six packed $Globals rows of a ghost material, or null when the pass is not this program.</summary>
    internal static T6LprobeMaterial? Extract(T6UiMaterial material, int technique, byte[] pixelProgram)
    {
        if (technique != 5 || Convert.ToHexString(SHA256.HashData(pixelProgram)) != PixelSha256) return null;
        if (material.VertexShaderProgram(technique, 0) is not { } vs || Convert.ToHexString(SHA256.HashData(vs)) != ClothVertexSha256)
        {
            Console.Error.WriteLine($"T6Content: PORT-OMITTED material '{material.Name}': ghost program paired with an untranscribed " +
                "vertex program: MJ01 v1");
            return null;
        }
        var tech = material.Technique(technique)!;
        if (tech.Passes.Count != 1 || TextureHashes.Any(hash => material.Textures.Count(t => t.NameHash == hash) != 1))
            throw new InvalidDataException($"ghost material '{material.Name}' has changed pass inputs");
        var textures = TextureHashes.Select(hash => material.Textures.Single(t => t.NameHash == hash)).ToArray();
        for (int i = 0; i < textures.Length; ++i)
        {
            var binding = tech.Passes[0].MaterialSamplers.Single(a => a.Value == TextureHashes[i]);
            if (binding.TextureIndex != i || string.IsNullOrEmpty(textures[i].ImageName))
                throw new InvalidDataException($"ghost material '{material.Name}' texture binding {i} changed");
        }
        var arguments = material.RawArguments(technique, 0)!;
        var code = arguments.Where(a => a.Type == T6MaterialArgumentType.CodePixelConst).ToArray();
        if (tech.Passes[0].MaterialSamplers.Count() != TextureHashes.Length || code.Length != 2 ||
            !code.Any(a => a.Value == GameTimeArgument && a.Buffer == 2 && a.Location == 64) ||
            !code.Any(a => a.Value == ScriptVector0Argument && a.Buffer == 1 && a.Location == 368))
            throw new InvalidDataException($"ghost material '{material.Name}' code arguments changed");
        var rows = new float[RowNames.Length][];
        for (int r = 0; r < rows.Length; ++r) rows[r] = new float[4];
        var constants = arguments.Where(a => a.Type == T6MaterialArgumentType.MaterialPixelConst).ToArray();
        if (constants.Length != MaterialConstantCount)
            throw new InvalidDataException($"ghost material '{material.Name}' has {constants.Length} material constants");
        foreach (var argument in constants)
        {
            // R_SetupPass copies Size bytes of the material constant (x, y, z, w) to the buffer at Location.
            var constant = material.Constants.Single(c => c.NameHash == argument.Value);
            int row = argument.Location / 16 - FirstRow, lane = argument.Location % 16 / 4, count = argument.Size / 4;
            if (argument.Buffer != 2 || argument.Location % 4 != 0 || argument.Size % 4 != 0 || row < 0 || row >= rows.Length ||
                count == 0 || lane + count > 4)
                throw new InvalidDataException($"ghost material '{material.Name}' constant 0x{argument.Value:x8} binding changed");
            float[] values = [constant.X, constant.Y, constant.Z, constant.W];
            for (int k = 0; k < count; ++k)
            {
                if (!float.IsFinite(values[k]))
                    throw new InvalidDataException($"ghost material '{material.Name}' constant 0x{argument.Value:x8} is not finite");
                rows[row][lane + k] = values[k];
            }
        }
        return new(textures, null, T6LprobeProgram.Ghost, GhostRows: rows);
    }

    /// <summary>The ghost program PS 8DABBAF5 (129 instruction slots), the cloth vertex function and the vertex fog.</summary>
    internal static readonly string Hlsl = T6SceneFog.Hlsl + """
// Transcribed retail ghost program PS 8DABBAF5 (T6GhostMaterial.cs header).
float4 T6ScriptVector0() { return FerriteCustomPrimitiveData(0); }

// The sign of the Ferrite tangent frame: the retail TEXCOORD4.w (as for the cloth program).
float T6TangentSign(FerriteMaterialPixelInputs input)
{
    return dot(cross(input.WorldNormal, input.WorldTangent), input.WorldBitangent) < 0.0f ? -1.0f : 1.0f;
}

""" + T6LprobeShader.Vertex + """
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
    r0.x = dot(v1.xyz, v1.xyz);                                                                                                      // dp3 r0.x, v1.xyzx, v1.xyzx
    r0.x = rsqrt(r0.x);                                                                                                              // rsq r0.x, r0.x
    r0.yzw = mad(-v1.xyz, r0.xxx, (float4(FerriteViewSunDirection(), 0.0f)).xyz);                                                    // mad r0.yzw, -v1.xxyz, r0.xxxx, cb0[18].xxyz
    r1.xyz = r0.xxx * v1.xyz;                                                                                                        // mul r1.xyz, r0.xxxx, v1.xyzx
    r0.x = dot(r0.yzw, r0.yzw);                                                                                                      // dp3 r0.x, r0.yzwy, r0.yzwy
    r0.x = rsqrt(r0.x);                                                                                                              // rsq r0.x, r0.x
    r0.xyz = r0.xxx * r0.yzw;                                                                                                        // mul r0.xyz, r0.xxxx, r0.yzwy
    r0.w = dot(v3.xyz, v3.xyz);                                                                                                      // dp3 r0.w, v3.xyzx, v3.xyzx
    r0.w = rsqrt(r0.w);                                                                                                              // rsq r0.w, r0.w
    r2.xyz = r0.www * v3.xyz;                                                                                                        // mul r2.xyz, r0.wwww, v3.xyzx
    r3.xyz = r2.zxy * v4.yzx;                                                                                                        // mul r3.xyz, r2.zxyz, v4.yzxy
    r3.xyz = mad(r2.yzx, v4.zxy, -r3.xyz);                                                                                           // mad r3.xyz, r2.yzxy, v4.zxyz, -r3.xyzx
    r3.xyz = r3.xyz * v4.www;                                                                                                        // mul r3.xyz, r3.xyzx, v4.wwww
    r4.xyzw = NormalMap.Sample(NormalMapSampler, v5.xy).xyzw;                                                                        // sample r4.xyzw, v5.xyxx, t0.xyzw, s3
    r4.xy = mad(r4.xy, float2(4.01574802f, 4.01574802f), float2(-2.01574802f, -2.01574802f));                                        // mad r4.xy, r4.xyxx, l(0x40808102, 0x40808102, 0x00000000, 0x00000000), l(0xc0010204, 0xc0010204, 0x00000000, 0x00000000)
    r4.xzw = mad(r4.xxx, v4.xyz, r2.xyz);                                                                                            // mad r4.xzw, r4.xxxx, v4.xxyz, r2.xxyz
    r3.xyz = mad(r4.yyy, r3.xyz, r4.xzw);                                                                                            // mad r3.xyz, r4.yyyy, r3.xyzx, r4.xzwx
    r0.w = dot(r3.xyz, r3.xyz);                                                                                                      // dp3 r0.w, r3.xyzx, r3.xyzx
    r0.w = rsqrt(r0.w);                                                                                                              // rsq r0.w, r0.w
    r3.xyz = r0.www * r3.xyz;                                                                                                        // mul r3.xyz, r0.wwww, r3.xyzx
    r0.w = saturate(dot(r3.xyz, r0.xyz));                                                                                            // dp3_sat r0.w, r3.xyzx, r0.xyzx
    r0.x = saturate(dot(r0.xyz, (float4(FerriteViewSunDirection(), 0.0f)).xyz));                                                     // dp3_sat r0.x, r0.xyzx, cb0[18].xyzx
    r0.y = log2(r0.w);                                                                                                               // log r0.y, r0.w
    r0.z = (GhostRow8).w * 13.0f;                                                                                                    // mul r0.z, cb2[8].w, l(0x41500000)
    r0.z = exp2(r0.z);                                                                                                               // exp r0.z, r0.z
    r0.y = r0.y * r0.z;                                                                                                              // mul r0.y, r0.y, r0.z
    r0.z = mad(r0.z, 0.125f, 0.25f);                                                                                                 // mad r0.z, r0.z, l(0x3e000000), l(0x3e800000)
    r0.y = exp2(r0.y);                                                                                                               // exp r0.y, r0.y
    r0.y = r0.y * r0.z;                                                                                                              // mul r0.y, r0.y, r0.z
    r0.z = r0.x * r0.x;                                                                                                              // mul r0.z, r0.x, r0.x
    r0.x = r0.x * -10.0f;                                                                                                            // mul r0.x, r0.x, l(0xc1200000)
    r0.x = exp2(r0.x);                                                                                                               // exp r0.x, r0.x
    r0.w = saturate((GhostRow8).w + 0.545000017f);                                                                                   // add_sat r0.w, cb2[8].w, l(0x3f0b851f)
    r0.z = mad(r0.z, r0.w, -r0.w);                                                                                                   // mad r0.z, r0.z, r0.w, -r0.w
    r0.z = r0.z + 1.00999999f;                                                                                                       // add r0.z, r0.z, l(0x3f8147ae)
    r0.w = saturate(dot((float4(FerriteViewSunDirection(), 0.0f)).xyz, r3.xyz));                                                     // dp3_sat r0.w, cb0[18].xyzx, r3.xyzx
    r0.z = r0.w / r0.z;                                                                                                              // div r0.z, r0.w, r0.z
    r0.y = r0.z * r0.y;                                                                                                              // mul r0.y, r0.z, r0.y
    r0.z = saturate((T6ScriptVector0()).x);                                                                                          // mov_sat r0.z, cb1[23].x
    r0.z = -r0.z + 1.0f;                                                                                                             // add r0.z, -r0.z, l(0x3f800000)
    r0.z = r0.z * (GhostRow8).z;                                                                                                     // mul r0.z, r0.z, cb2[8].z
    r1.w = mad(-r0.z, r0.z, 1.0f);                                                                                                   // mad r1.w, -r0.z, r0.z, l(0x3f800000)
    r0.z = r0.z * r0.z;                                                                                                              // mul r0.z, r0.z, r0.z
    r0.x = mad(r1.w, r0.x, r0.z);                                                                                                    // mad r0.x, r1.w, r0.x, r0.z
    r0.x = r0.x * r0.y;                                                                                                              // mul r0.x, r0.x, r0.y
    r4.xyz = v6.www * (float4(FerriteViewSunRadiance(), 0.0f)).xyz;                                                                  // mul r4.xyz, v6.wwww, cb0[19].xyzx
    r5.xyz = r0.xxx * r4.xyz;                                                                                                        // mul r5.xyz, r0.xxxx, r4.xyzx
    r0.x = dot(r1.xyz, r3.xyz);                                                                                                      // dp3 r0.x, r1.xyzx, r3.xyzx
    r0.x = r0.x + r0.x;                                                                                                              // add r0.x, r0.x, r0.x
    r6.xyz = mad(r3.xyz, -r0.xxx, r1.xyz);                                                                                           // mad r6.xyz, r3.xyzx, -r0.xxxx, r1.xyzx
    r0.x = saturate(dot(r3.xyz, -r1.xyz));                                                                                           // dp3_sat r0.x, r3.xyzx, -r1.xyzx
    r0.x = r0.x * -9.27999973f;                                                                                                      // mul r0.x, r0.x, l(0xc1147ae1)
    r0.x = exp2(r0.x);                                                                                                               // exp r0.x, r0.x
    r0.y = mad((GhostRow8).w, -4.0f, 4.0f);                                                                                          // mad r0.y, cb2[8].w, l(0xc0800000), l(0x40800000)
    r1.xyzw = FerritePrimitiveReflection(r6.xyz, r0.y).xyzw;                                                                     // sample_l r1.xyzw, r6.xyzx, t15.xyzw, s15, r0.y
    r0.y = r1.w + 9.99999997e-07f;                                                                                                   // add r0.y, r1.w, l(0x358637bd)
    r0.y = 1.0f / r0.y;                                                                                                              // div r0.y, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r0.y
    r1.xyz = r0.yyy * r1.xyz;                                                                                                        // mul r1.xyz, r0.yyyy, r1.xyzx
    r6.xyzw = mad((GhostRow8).wwww, float4(1.04166675f, 0.474999994f, 0.0182291996f, 0.25f), float4(0.0f, 0.0f, -0.015625f, 0.75f)); // mad r6.xyzw, cb2[8].wwww, l(0x3f855556, 0x3ef33333, 0x3c955567, 0x3e800000), l(0x00000000, 0x00000000, 0xbc800000, 0x3f400000)
    r0.x = min(r0.x, r6.y);                                                                                                          // min r0.x, r0.x, r6.y
    r0.x = mad(r6.x, r0.x, r6.z);                                                                                                    // mad r0.x, r6.x, r0.x, r6.z
    r0.y = -r0.x + r6.w;                                                                                                             // add r0.y, -r0.x, r6.w
    r0.x = saturate(mad(r0.z, r0.y, r0.x));                                                                                          // mad_sat r0.x, r0.z, r0.y, r0.x
    r0.xyz = r0.xxx * r1.xyz;                                                                                                        // mul r0.xyz, r0.xxxx, r1.xyzx
    r0.xyz = r0.xyz * v2.www;                                                                                                        // mul r0.xyz, r0.xyzx, v2.wwww
    r0.xyz = mad(r0.xyz, v7.xyz, r5.xyz);                                                                                            // mad r0.xyz, r0.xyzx, v7.xyzx, r5.xyzx
    r1.xyz = (GhostRow7).www + (GhostRow7).xyz;                                                                                      // add r1.xyz, cb2[7].wwww, cb2[7].xyzx
    r1.xyz = r1.xyz * v2.xyz;                                                                                                        // mul r1.xyz, r1.xyzx, v2.xyzx
    r1.xyz = r1.xyz * r1.xyz;                                                                                                        // mul r1.xyz, r1.xyzx, r1.xyzx
    r3.xyz = FerriteDirectionalLighting(r3.xyz);                                                                                 // MAPPED (T6LprobeShader header): max r1.w, |r3.z|, |r3.y|
                                                                                                                                 // MAPPED: max r1.w, r1.w, |r3.x|
                                                                                                                                 // MAPPED: mul r3.xyz, r3.xyzx, cb0[56].xyzx
                                                                                                                                 // MAPPED: div r3.xyz, r3.xyzx, r1.wwww
                                                                                                                                 // MAPPED: add r3.xyz, r3.xyzx, v6.xyzx
                                                                                                                                 // MAPPED: sample r3.xyzw, r3.xyzx, t13.xyzw, s13
    r3.xyz = r3.xyz * r3.xyz;                                                                                                        // mul r3.xyz, r3.xyzx, r3.xyzx
    r3.xyz = r3.xyz * v2.www;                                                                                                        // mul r3.xyz, r3.xyzx, v2.wwww
    r3.xyz = r3.xyz * float3(32.0f, 32.0f, 32.0f);                                                                                   // mul r3.xyz, r3.xyzx, l(0x42000000, 0x42000000, 0x42000000, 0x00000000)
    r3.xyz = mad(r0.www, r4.xyz, r3.xyz);                                                                                            // mad r3.xyz, r0.wwww, r4.xyzx, r3.xyzx
    r0.xyz = mad(r1.xyz, r3.xyz, r0.xyz);                                                                                            // mad r0.xyz, r1.xyzx, r3.xyzx, r0.xyzx
    r1.x = dot(-v1.xyz, -v1.xyz);                                                                                                    // dp3 r1.x, -v1.xyzx, -v1.xyzx
    r1.x = rsqrt(r1.x);                                                                                                              // rsq r1.x, r1.x
    r1.xyz = r1.xxx * -v1.xyz;                                                                                                       // mul r1.xyz, r1.xxxx, -v1.xyzx
    r1.x = saturate(dot(r2.xyz, r1.xyz));                                                                                            // dp3_sat r1.x, r2.xyzx, r1.xyzx
    r1.y = r1.x + -(GhostRow10).x;                                                                                                   // add r1.y, r1.x, -cb2[10].x
    r1.x = r1.x + -(GhostRow9).z;                                                                                                    // add r1.x, r1.x, -cb2[9].z
    r1.z = -(GhostRow10).x + (GhostRow10).y;                                                                                         // add r1.z, -cb2[10].x, cb2[10].y
    r1.z = 1.0f / r1.z;                                                                                                              // div r1.z, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r1.z
    r1.y = saturate(r1.z * r1.y);                                                                                                    // mul_sat r1.y, r1.z, r1.y
    r1.z = mad(r1.y, -2.0f, 3.0f);                                                                                                   // mad r1.z, r1.y, l(0xc0000000), l(0x40400000)
    r1.y = r1.y * r1.y;                                                                                                              // mul r1.y, r1.y, r1.y
    r1.y = r1.y * r1.z;                                                                                                              // mul r1.y, r1.y, r1.z
    r1.zw = v5.xy + float2(-0.5f, -0.5f);                                                                                            // add r1.zw, v5.xxxy, l(0x00000000, 0x00000000, 0xbf000000, 0xbf000000)
    r2.x = dot(float2(0.982287169f, 0.18738161f), r1.zw);                                                                            // dp2 r2.x, l(0x3f7b772c, 0x3e3fe0f7, 0x00000000, 0x00000000), r1.zwzz
    r2.y = dot(float2(-0.18738161f, 0.982287169f), r1.zw);                                                                           // dp2 r2.y, l(0xbe3fe0f7, 0x3f7b772c, 0x00000000, 0x00000000), r1.zwzz
    r1.zw = r2.xy + float2(0.5f, 0.5f);                                                                                              // add r1.zw, r2.xxxy, l(0x00000000, 0x00000000, 0x3f000000, 0x3f000000)
    r2.xy = (float4(0.0f, 0.0f, 0.0f, FerriteGameTime())).ww * (GhostRow6).xy;                                                       // mul r2.xy, cb2[4].wwww, cb2[6].xyxx
    r2.xy = r2.xy * (GhostRow8).yy;                                                                                                  // mul r2.xy, r2.xyxx, cb2[8].yyyy
    r2.xy = frac(r2.xy);                                                                                                             // frc r2.xy, r2.xyxx
    r1.zw = mad(r1.zw, (GhostRow8).yy, r2.xy);                                                                                       // mad r1.zw, r1.zzzw, cb2[8].yyyy, r2.xxxy
    r2.xyzw = DetailSwatch2.Sample(DetailSwatch2Sampler, r1.zw).xyzw;                                                                // sample r2.xyzw, r1.zwzz, t2.xyzw, s1
    r1.zw = (float4(0.0f, 0.0f, 0.0f, FerriteGameTime())).ww * (GhostRow5).yz;                                                       // mul r1.zw, cb2[4].wwww, cb2[5].yyyz
    r1.zw = r1.zw * (GhostRow5).xx;                                                                                                  // mul r1.zw, r1.zzzw, cb2[5].xxxx
    r1.zw = frac(r1.zw);                                                                                                             // frc r1.zw, r1.zzzw
    r1.zw = mad(v5.xy, (GhostRow5).xx, r1.zw);                                                                                       // mad r1.zw, v5.xxxy, cb2[5].xxxx, r1.zzzw
    r3.xyzw = DetailSwatch1.Sample(DetailSwatch1Sampler, r1.zw).xyzw;                                                                // sample r3.xyzw, r1.zwzz, t1.xyzw, s2
    r1.z = r2.x * r3.x;                                                                                                              // mul r1.z, r2.x, r3.x
    r1.zw = r1.zz * (GhostRow6).wz;                                                                                                  // mul r1.zw, r1.zzzz, cb2[6].wwwz
    r1.z = saturate(r1.z);                                                                                                           // mov_sat r1.z, r1.z
    r1.y = r1.y * r1.z;                                                                                                              // mul r1.y, r1.y, r1.z
    r1.z = -(GhostRow9).z + (GhostRow9).w;                                                                                           // add r1.z, -cb2[9].z, cb2[9].w
    r1.z = 1.0f / r1.z;                                                                                                              // div r1.z, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r1.z
    r1.x = saturate(r1.z * r1.x);                                                                                                    // mul_sat r1.x, r1.z, r1.x
    r1.z = mad(r1.x, -2.0f, 3.0f);                                                                                                   // mad r1.z, r1.x, l(0xc0000000), l(0x40400000)
    r1.x = r1.x * r1.x;                                                                                                              // mul r1.x, r1.x, r1.x
    r1.x = r1.x * r1.z;                                                                                                              // mul r1.x, r1.x, r1.z
    r1.x = r1.x * r1.w;                                                                                                              // mul r1.x, r1.x, r1.w
    r0.w = min(r1.y, r1.x);                                                                                                          // min r0.w, r1.y, r1.x
    r0.xyzw = r0.xyzw * (GhostRow8).xxxx;                                                                                            // mul r0.xyzw, r0.xyzw, cb2[8].xxxx
    o0.w = sqrt(r0.w);                                                                                                               // sqrt o0.w, r0.w
    r0.w = 1.0f;                                                                                                                     // mov r0.w, l(0x3f800000)
    r1.x = dot(r0.xyzw, (heroLightingR).xyzw);                                                                                       // dp4 r1.x, r0.xyzw, cb0[114].xyzw
    r1.y = dot(r0.xyzw, (heroLightingG).xyzw);                                                                                       // dp4 r1.y, r0.xyzw, cb0[115].xyzw
    r1.z = dot(r0.xyzw, (heroLightingB).xyzw);                                                                                       // dp4 r1.z, r0.xyzw, cb0[116].xyzw
    r0.xyz = r1.xyz + -v0.xyz;                                                                                                       // add r0.xyz, r1.xyzx, -v0.xyzx
    r0.xyz = mad(v1.www, r0.xyz, v0.xyz);                                                                                            // mad r0.xyz, v1.wwww, r0.xyzx, v0.xyzx
    /* E1: r0 * SceneColorPreExposure (= hdrControl0.x) */                                                                       // mul r0.xyz, r0.xyzx, cb0[20].xxxx
    /* E1: the Gamma2 transfer */                                                                                                // sqrt o0.xyz, r0.xyzx
    /* ret */                                                                                                                        // ret

    output.EmissiveColor = r0.xyz;
    output.Opacity = o0.w;
}

""";
}
