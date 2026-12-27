namespace T6.Content.FerriteUi;

internal static partial class LuiSpecialShaders
{
    // Mounted ui_globe_zm technique 2, PS 82 instructions. Every statement is
    // transcribed from the exact zone DXBC by Tools/transcribe_ps4.py.
    // The native Zombies globe draws offline (t6zm 00982830 / 009828f0);
    // scriptVector2 supplies its three rotations; scriptVector0 supplies its
    // two latitude fade thresholds. No population-map source is substituted.
    static LuiSpecialShader CreateZombieGlobe() => new(
        "sw4_2d_globe_game_controlled", "pimp_shader_sw4_2d_globe_game_controlled_b9064e69.hlsl",
        "56ec9a2aeef4553c215742f70f6880ad",
        """
float4 Main(FerriteUiMaterialInput input) : SV_Target
{
    float4 v0 = input.Color;
    float4 v1 = float4(input.UV, 0.0f, 0.0f);
    precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f, r3 = 0.0f;
    precise float4 o0 = 0.0f;
    r0.xy = mad(v1.yx, float2(2.0f, 2.0f), float2(-1.0f, -1.0f)); // mad r0.xy, v1.yxyy, l(0x40000000, 0x40000000, 0x00000000, 0x00000000), l(0xbf800000, 0xbf800000, 0x00000000, 0x00000000)
    r0.z = mad(-r0.y, r0.y, 1.0f);                                // mad r0.z, -r0.y, r0.y, l(0x3f800000)
    r0.z = mad(-r0.x, r0.x, r0.z);                                // mad r0.z, -r0.x, r0.x, r0.z
    r0.w = sqrt(r0.z);                                            // sqrt r0.w, r0.z
    r0.z = asfloat((r0.z >= 0.0f) ? 0xffffffffu : 0u);            // ge r0.z, r0.z, l(0x00000000)
    sincos(scriptVector2.z, r1.x, r2.x);                          // sincos r1.x, r2.x, cb1[25].z
    r1.xy = r0.xy * r1.xx;                                        // mul r1.xy, r0.xyxx, r1.xxxx
    r0.y = mad(r0.y, r2.x, -r1.x);                                // mad r0.y, r0.y, r2.x, -r1.x
    r0.x = mad(r0.x, r2.x, r1.y);                                 // mad r0.x, r0.x, r2.x, r1.y
    sincos(scriptVector2.x, r1.x, r2.x);                          // sincos r1.x, r2.x, cb1[25].x
    r1.y = r0.w * r1.x;                                           // mul r1.y, r0.w, r1.x
    r1.y = mad(r0.x, r2.x, -r1.y);                                // mad r1.y, r0.x, r2.x, -r1.y
    r1.z = r0.w * r2.x;                                           // mul r1.z, r0.w, r2.x
    r0.x = mad(r0.x, r1.x, r1.z);                                 // mad r0.x, r0.x, r1.x, r1.z
    sincos(scriptVector2.y, r1.x, r2.x);                          // sincos r1.x, r2.x, cb1[25].y
    r1.z = r0.x * r1.x;                                           // mul r1.z, r0.x, r1.x
    r1.z = mad(r0.y, r2.x, -r1.z);                                // mad r1.z, r0.y, r2.x, -r1.z
    r0.x = r0.x * r2.x;                                           // mul r0.x, r0.x, r2.x
    r0.x = mad(r0.y, r1.x, r0.x);                                 // mad r0.x, r0.y, r1.x, r0.x
    r0.y = min(abs(r0.x), abs(r1.z));                             // min r0.y, |r0.x|, |r1.z|
    r1.x = max(abs(r0.x), abs(r1.z));                             // max r1.x, |r0.x|, |r1.z|
    r1.x = 1.0f / r1.x;                                           // div r1.x, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r1.x
    r0.y = r0.y * r1.x;                                           // mul r0.y, r0.y, r1.x
    r1.x = r0.y * r0.y;                                           // mul r1.x, r0.y, r0.y
    r1.w = mad(r1.x, 0.0208350997f, -0.0851330012f);              // mad r1.w, r1.x, l(0x3caaae5f), l(0xbdae5a36)
    r1.w = mad(r1.x, r1.w, 0.180141002f);                         // mad r1.w, r1.x, r1.w, l(0x3e3876e2)
    r1.w = mad(r1.x, r1.w, -0.330299497f);                        // mad r1.w, r1.x, r1.w, l(0xbea91d04)
    r1.x = mad(r1.x, r1.w, 0.999866009f);                         // mad r1.x, r1.x, r1.w, l(0x3f7ff738)
    r1.w = r0.y * r1.x;                                           // mul r1.w, r0.y, r1.x
    r2.x = asfloat((abs(r0.x) < abs(r1.z)) ? 0xffffffffu : 0u);   // lt r2.x, |r0.x|, |r1.z|
    r1.w = mad(r1.w, -2.0f, 1.57079637f);                         // mad r1.w, r1.w, l(0xc0000000), l(0x3fc90fdb)
    r1.w = asfloat(asuint(r2.x) & asuint(r1.w));                  // and r1.w, r2.x, r1.w
    r0.y = mad(r0.y, r1.x, r1.w);                                 // mad r0.y, r0.y, r1.x, r1.w
    r1.x = asfloat((r0.x < -r0.x) ? 0xffffffffu : 0u);            // lt r1.x, r0.x, -r0.x
    r1.x = asfloat(asuint(r1.x) & asuint(-3.14159274f));          // and r1.x, r1.x, l(0xc0490fdb)
    r0.y = r0.y + r1.x;                                           // add r0.y, r0.y, r1.x
    r1.x = min(r0.x, r1.z);                                       // min r1.x, r0.x, r1.z
    r0.x = max(r0.x, r1.z);                                       // max r0.x, r0.x, r1.z
    r1.x = asfloat((r1.x < -r1.x) ? 0xffffffffu : 0u);            // lt r1.x, r1.x, -r1.x
    r0.x = asfloat((r0.x >= -r0.x) ? 0xffffffffu : 0u);           // ge r0.x, r0.x, -r0.x
    r0.x = asfloat(asuint(r0.x) & asuint(r1.x));                  // and r0.x, r0.x, r1.x
    r0.x = ((asuint(r0.x) != 0u) ? -r0.y : r0.y);                 // movc r0.x, r0.x, -r0.y, r0.y
    r0.x = mad(r0.x, 0.159154937f, 0.5f);                         // mad r0.x, r0.x, l(0x3e22f983), l(0x3f000000)
    r1.x = -abs(r1.y) + 1.0f;                                     // add r1.x, -|r1.y|, l(0x3f800000)
    r1.x = sqrt(r1.x);                                            // sqrt r1.x, r1.x
    r1.z = mad(abs(r1.y), -0.0187292993f, 0.0742610022f);         // mad r1.z, |r1.y|, l(0xbc996e30), l(0x3d981627)
    r1.z = mad(r1.z, abs(r1.y), -0.212114394f);                   // mad r1.z, r1.z, |r1.y|, l(0xbe593484)
    r1.z = mad(r1.z, abs(r1.y), 1.57072878f);                     // mad r1.z, r1.z, |r1.y|, l(0x3fc90da4)
    r1.w = r1.x * r1.z;                                           // mul r1.w, r1.x, r1.z
    r1.w = mad(r1.w, -2.0f, 3.14159274f);                         // mad r1.w, r1.w, l(0xc0000000), l(0x40490fdb)
    r2.x = asfloat((-r1.y < r1.y) ? 0xffffffffu : 0u);            // lt r2.x, -r1.y, r1.y
    r1.w = asfloat(asuint(r1.w) & asuint(r2.x));                  // and r1.w, r1.w, r2.x
    r1.x = mad(r1.z, r1.x, r1.w);                                 // mad r1.x, r1.z, r1.x, r1.w
    r0.y = r1.x * 0.318309873f;                                   // mul r0.y, r1.x, l(0x3ea2f983)
    r2.xyzw = Mesh.Sample(MeshSampler, r0.xy).xyzw;               // sample r2.xyzw, r0.xyxx, t0.xyzw, s2
    r3.xyzw = DayMap.Sample(DayMapSampler, r0.xy).xyzw;           // sample r3.xyzw, r0.xyxx, t1.xyzw, s1
    if (asuint(r0.z) != 0u) {                                     // if_nz r0.z
    r0.x = r0.w * r0.w;                                           // mul r0.x, r0.w, r0.w
    r0.x = r0.x * 20.0f;                                          // mul r0.x, r0.x, l(0x41a00000)
    r0.x = min(r0.x, 1.0f);                                       // min r0.x, r0.x, l(0x3f800000)
    r0.y = -r1.y + 1.0f;                                          // add r0.y, -r1.y, l(0x3f800000)
    r0.z = mad(r0.y, 0.5f, -scriptVector0.x);                     // mad r0.z, r0.y, l(0x3f000000), -cb1[23].x
    r0.z = saturate(r0.z * 20.0f);                                // mul_sat r0.z, r0.z, l(0x41a00000)
    r0.z = -r0.z + 1.0f;                                          // add r0.z, -r0.z, l(0x3f800000)
    r0.z = r0.z * r0.x;                                           // mul r0.z, r0.z, r0.x
    r0.w = -scriptVector0.y + 1.0f;                               // add r0.w, -cb1[23].y, l(0x3f800000)
    r0.y = mad(r0.y, 0.5f, -r0.w);                                // mad r0.y, r0.y, l(0x3f000000), -r0.w
    r0.y = saturate(r0.y * 20.0f);                                // mul_sat r0.y, r0.y, l(0x41a00000)
    r0.x = r0.y * r0.x;                                           // mul r0.x, r0.y, r0.x
    r2.w = r0.z * r2.w;                                           // mul r2.w, r0.z, r2.w
    r1.w = r0.x * r3.w;                                           // mul r1.w, r0.x, r3.w
    r1.xyz = r3.xyz;                                              // mov r1.xyz, r3.xyzx
    r2.xyzw = r2.wwww * r2.xyzw;                                  // mul r2.xyzw, r2.wwww, r2.xyzw
    r0.x = mad(-r3.w, r0.x, 1.0f);                                // mad r0.x, -r3.w, r0.x, l(0x3f800000)
    r0.xyzw = r0.xxxx * r2.xyzw;                                  // mul r0.xyzw, r0.xxxx, r2.xyzw
    r0.xyzw = mad(r1.wwww, r1.xyzw, r0.xyzw);                     // mad r0.xyzw, r1.wwww, r1.xyzw, r0.xyzw
    r0.xyz = r0.xyz / r0.www;                                     // div r0.xyz, r0.xyzx, r0.wwww
    } else {                                                      // else
    r0.xyzw = float4(0.0f, 0.0f, 0.0f, 0.0f);                     // mov r0.xyzw, l(0x00000000,0x00000000,0x00000000,0x00000000)
    }                                                             // endif
    o0.xyzw = r0.xyzw * v0.xyzw;                                  // mul o0.xyzw, r0.xyzw, v0.xyzw
    return o0;                                                    // ret
}
""",
        [("scriptVector0", 1, 23), ("scriptVector2", 1, 25)],
        [("Mesh", 0, 2), ("DayMap", 1, 1)])
    {
        // The authenticated VS passes through colour and UV; its only remaining
        // operations place positions using world/view/projection. Canvas owns
        // that projection, preserving the element's physical pixel rectangle.
        VertexHlsl = """
void MainVS(FerriteUiMaterialVertex vertex, inout FerriteUiMaterialInput output)
{
    output.Color = vertex.Color; // mov o0.xyzw, v1.xyzw
    output.UV = vertex.UV;       // mov o1.xy, v2.xyxx
}
""",
        VertexZoneName = "pimp_shader_sw4_2d_globe_game_controlled_97e2a068.hlsl",
        VertexChecksum = "41756b09051491e4cb3fd30feefdd08b",
        CustomizedUVs = 0,
    };
}
