"""G-B2c / G-B14d / G-B7b oracle: the lprobe (weapon camo), cloth, tile-blend and zombie skin / gore / eye cornea / eye glow material shaders against the retail program pairs.

For every family, at N fixed inputs (seeded, deterministic), two programs run through Tools/transcribe_sm4.py's CPU
evaluator (binary32, one rounding per instruction):
  retail    the zone's vertex program (fed packed POSITION / COLOR / TEXCOORD / NORMAL / TANGENT and the per-object
            constants by reflection name), then its pixel program on the vertex outputs (matched by semantic); the
            stored value is o0.rgb = sqrt(r0 * hdrControl0.x)
  material  the published material HLSL compiled by fxc inside a harness: the material template's own structs and
            input helpers (FerriteBuildPixelInputs, FerriteDefaultPixelOutputs, FerriteEvaluateLightingHarmonics,
            FerriteReflectionCorrection and the DefaultLit tangent-space normal transform, extracted verbatim from
            FerriteEngine/src/renderer/material_shader_template.cpp), the material's vertex then pixel function, and
            DefaultLit's `BaseColor * lighting + EmissiveColor`; the stored value is the template's E1 encoding
            sqrt(max(shaded * preExposure, 0)) with preExposure = hdrControl0.x
Both read the same input values: the material gets the retail vertex program's normalized normal / tangent and the
view-relative position, and the template's lighting helpers are bound to the retail resources they stand for
(FerriteDirectionalLighting -> the modelLightingSampler lookup at N * lightingLookupScale / max|N| + coords,
FerritePrimitiveReflection -> reflectionProbeSampler, FerriteViewSun* -> sunPosition / sunDiffuse,
FerritePrimaryLightVisibility -> gridLightingCoordsAndVis.w, FerriteLightingHarmonics -> grid / reflection SH). Textures
are smooth analytic functions of the coordinate (the same function for the retail slot and the material texture
bound to it). The tile-blend's DefaultLit lighting is bound to the retail lighting function (light-grid lookup^2 *
AO * the vertex ratio * 32 + N.L * sun * vertex visibility): the oracle checks the material kernel and the tail, not
the engine's lighting (T6TileBlendMaterial.cs header).

usage: python -I lprobe_oracle.py <dump dir from the lprobe-oracle suite (T6_LPROBE_ORACLE_DUMP)> [cases]
(skin / gore: the dump of build/t6-G-B14d-20261014 assembled from the zm_transit zsurvival zone's programs; cornea:
build/t6-G-B14d-cornea-20261014/dump, the zone's cornea VS / PS and the HLSL text of T6LitModelShader.CorneaHlsl)
usage: ... [cases [family,family,...]]: with a family list only those run and the others keep their recorded results.
The cornea's vertex program reads the view's inverse transpose view matrix (cb0[40..42], code constant 218): the retail
program is fed numpy's transpose(inverse(R_SetupViewMatrix(origin, axis))) of a random view, the material the rows
T6ViewParameters.InverseViewMatrixRows publishes (-left, up, forward per row), and the two must agree in the stored value.
The cornea is Unlit in the product (the harness shades BaseColor * lighting + EmissiveColor with a zero BaseColor) and its
alpha, the program's o0.w, is the material's Opacity: the stored alpha is compared as well.
The eye glow (G-B7b, technique 3, Unlit, PS B675CB3B / VS 21D1D5B4: the zone's programs, the HLSL text of
T6LitModelShader.EyeHlsl) has no normal / tangent / vertex colour: the material gets the oracle's own unit normal / tangent, and
scriptVector2 (retail cb1[25], the material's FerriteCustomPrimitiveData(2)) is a random vector per case, the same value on both sides.
The lit model program (G-B14i, 'model': PS F47F9FE6 of mc_lit_sm_r0c0n0s0 with the camo VS C435F796; the camo's inputs, normal
TEXCOORD1 / tangent TEXCOORD3) reads occlusionAmount (cb1[42].xyz): a random vector per case, the same value on both sides.
G-B14k: 'model_nospec' (PS 46035921 of mc_lit_sm_r0c0n0x0, no specular map, no material constant) and 'model_detail' (PS
C4E6DF5A of mc_lit_sm_r0c0d0n0, detail normal map, detailScale cb1[53]: a random vector per case, the same value on both sides),
both with the camo VS (normal TEXCOORD1 / tangent TEXCOORD3).
G-B14m: 'model_scroll' (the same PS F47F9FE6 with the uv-scrolling VS 3BF84C38 of mc_lit_sm_r0c0n0s0_4w3wqfe5: `add o2.y, v2.y,
-cb2[0].z`, gameTime). Per case a random game time t (seconds): the retail VS gets R_SetGameTime's binary32 vector
{sin(2 pi f), cos(2 pi f), f, t}, f = t - floor(t), the material FerriteGameTime() = t (FerriteCameraOriginAndTime.w), from
which its T6GameTime() rebuilds f; occlusionAmount varies as for 'model'. Every other family keeps t = 0 and the camo VS inputs.
Writes Tests/LaneHOracle/Data/lprobe_oracle.json (read by the HudSuite lprobe-oracle) and prints one line per family.
"""
import hashlib
import json
import math
import os
import re
import struct
import subprocess
import sys
import tempfile

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, '..', '..', '..', '..'))
sys.path.insert(0, os.path.join(REPO, 'projects', 'BlackOps2CSharp', 'Plugins', 'T6Content', 'Tools'))
from transcribe_sm4 import Evaluator, Program  # noqa: E402

FXC = os.environ.get('FXC', r'C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\fxc.exe')
TEMPLATE = os.path.join(REPO, 'FerriteEngine', 'src', 'renderer', 'material_shader_template.cpp')
FIXTURE = os.path.join(HERE, 'Data', 'lprobe_oracle.json')
TOLERANCE = 1.0 / 4096.0
F = np.float32


def bits(value):
    return struct.unpack('<I', struct.pack('<f', float(value)))[0]


def fxc_listing(args, out_dir, name):
    path = os.path.join(out_dir, name + '.asm')
    result = subprocess.run([FXC, '/nologo', '/Lx'] + args + ['/Fc', path], capture_output=True, text=True)
    if result.returncode != 0:
        raise SystemExit(f'fxc failed for {name}:\n{result.stdout}\n{result.stderr}')
    return open(path, encoding='utf-8', errors='replace').read()


def disassemble(dxbc_path, out_dir, name):
    result = subprocess.run([FXC, '/nologo', '/dumpbin', '/Lx', dxbc_path], capture_output=True, text=True)
    if result.returncode != 0:
        raise SystemExit(f'fxc /dumpbin failed for {dxbc_path}: {result.stderr}')
    open(os.path.join(out_dir, name + '.asm'), 'w', encoding='utf-8').write(result.stdout)
    return result.stdout


# ===== the material template's own HLSL (verbatim) =====

def template_source():
    text = open(TEMPLATE, encoding='utf-8').read()

    def block(header):
        start = text.index(header)
        depth, i = 0, text.index('{', start)
        while True:
            if text[i] == '{':
                depth += 1
            elif text[i] == '}':
                depth -= 1
                if depth == 0:
                    end = i + 1
                    if text[end:end + 1] == ';':
                        end += 1
                    return text[start:end]
            i += 1

    parts = [block(f'struct {name}\n') for name in ('FerriteMaterialVertexInputs', 'FerriteMaterialVertexOutputs',
                                                      'FerriteMaterialPixelInputs', 'FerriteMaterialPixelOutputs')]
    helpers = [block('float3 FerriteEvaluateLightingHarmonics('), block('float3 FerriteReflectionCorrection('),
               block('FerriteMaterialPixelOutputs FerriteDefaultPixelOutputs()'),
               block('FerriteMaterialPixelInputs FerriteBuildPixelInputs(')]
    m = re.search(r'(    float3 shading_normal = pixel\.WorldTangent \* outputs\.Normal\.x \+.*?: geometric_normal;\n)', text, re.S)
    if not m:
        raise SystemExit('template: the DefaultLit normal transform was not found')
    return parts, helpers, m.group(1)


# ===== deterministic analytic textures =====

def _params(key, channel):
    h = hashlib.sha256(f'{key}/{channel}'.encode()).digest()
    a, b, c, p = (struct.unpack('<I', h[i:i + 4])[0] / 2.0 ** 32 for i in (0, 4, 8, 12))
    return 1.0 + 6.0 * a, 1.0 + 6.0 * b, 1.0 + 6.0 * c, 6.283185307 * p


def texel(key, dimension, coordinate, lod):
    x, y, z = (float(coordinate[i]) for i in range(3))
    if dimension == 'cube':
        length = math.sqrt(x * x + y * y + z * z) or 1.0
        x, y, z = x / length, y / length, z / length
    out = []
    for channel in range(4):
        a, b, c, p = _params(key, channel)
        phase = a * x + b * y + (c * z if dimension != '2d' else 0.0) + p + (0.37 * lod if lod is not None else 0.0)
        value = 0.08 + 0.84 * (0.5 + 0.5 * math.sin(phase))
        if dimension == 'cube' and channel == 3:
            value = 0.3 + 0.7 * (0.5 + 0.5 * math.sin(phase))
        out.append(float(F(value)))
    return out


# ===== inputs =====

class Rng:
    def __init__(self, seed):
        self.state = np.random.default_rng(seed)

    def f(self, lo, hi):
        return float(F(self.state.uniform(lo, hi)))

    def unit(self):
        while True:
            v = self.state.normal(size=3)
            n = np.linalg.norm(v)
            if n > 1e-3:
                v = v / n
                if np.max(np.abs(v)) < 0.999:
                    return [float(F(c)) for c in v]


def orthogonal_unit(rng, n):
    while True:
        t = np.array(rng.unit(), dtype=np.float64)
        nn = np.array(n, dtype=np.float64)
        t = t - nn * np.dot(t, nn)
        length = np.linalg.norm(t)
        if length > 0.2:
            t = t / length
            if np.max(np.abs(t)) < 0.999:
                return [float(F(c)) for c in t]


def pack_unit(c):
    """The UNORM value the retail vertex programs' decode (x >= 0.5 ? 2x - 2 : 2x) maps back to c."""
    return [float(F(v * 0.5)) if v >= 0 else float(F(F(v * 0.5) + F(1.0))) for v in c]


def fog_constants(rng):
    density = rng.f(0.0002, 0.002)
    height_density = rng.f(0.0, 0.003)
    term = rng.f(-2.0, 0.5)
    height = term + 1.0 if term >= 0 else math.exp(term)
    c0, c1 = math.cos(math.radians(rng.f(0, 40))), math.cos(math.radians(rng.f(50, 120)))
    return {
        'fogColor': [rng.f(0, 1), rng.f(0, 1), rng.f(0, 1), rng.f(0.3, 1)],
        'fogConsts': [term, -density * math.log(2.0), rng.f(-0.6, 0.0), -height_density * math.log(2.0)],
        'fogConsts2': [height, 0.0, 0.0, 0.0],
        'sunFogDir': rng.unit() + [0.0],
        'sunFogColor': [rng.f(0, 1.5), rng.f(0, 1.5), rng.f(0, 1.5), rng.f(0.3, 1)],
        'sunFog': [-c1 / (c0 - c1), 1.0 / (c0 - c1), 0.0, 0.0],
    }


def random_view(rng, origin):
    """A random view: an orthonormal (forward, left, up) axis with forward x left = up (AnglesToAxis' rows), the retail
    view matrix R_SetupViewMatrix (t6zm 0050ea60) builds from it (row-major memory m[0..15]: column 0 = -left, column 1 = up,
    column 2 = forward, translation m[12..14] = -(origin . column), last column (0, 0, 0, 1)), and the code constant
    CONST_SRC_CODE_INVERSE_TRANSPOSE_VIEW_MATRIX (218) R_GetCodeMatrix (0076fdc0) derives from it: transpose(inverse(view)).
    Returns the register block (16 floats, cb0[40..43]) and the three rows the product publishes (-left, up, forward)."""
    while True:
        q, r = np.linalg.qr(rng.state.normal(size=(3, 3)))
        q = q * np.sign(np.diag(r))
        if np.linalg.det(q) < 0:
            q[:, 2] = -q[:, 2]
        forward, left, up = (np.array([float(F(c)) for c in q[:, i]]) for i in range(3))
        # The binary32-rounded axis is a rotation to ~1e-7 (both programs are fed the same rounded axis).
        if abs(np.dot(forward, left)) < 1e-6 and abs(np.dot(forward, up)) < 1e-6 and abs(np.dot(left, up)) < 1e-6:
            break
    m = np.zeros(16)
    for i in range(3):
        m[4 * i + 0], m[4 * i + 1], m[4 * i + 2] = -left[i], up[i], forward[i]
    o = np.array(origin, dtype=np.float64)
    m[12] = -(o[0] * m[0] + o[1] * m[4] + o[2] * m[8])
    m[13] = -(o[0] * m[1] + o[1] * m[5] + o[2] * m[9])
    m[14] = -(o[0] * m[2] + o[1] * m[6] + o[2] * m[10])
    m[15] = 1.0
    transposed_inverse = np.linalg.inv(m.reshape(4, 4)).T
    return {
        'inverseViewMatrix': [float(F(v)) for v in transposed_inverse.reshape(-1)],
        'rows': [[float(F(-left[i])), float(F(up[i])), float(F(forward[i])), 0.0] for i in range(3)],
    }


def sh(rng):
    return [[rng.f(0.2, 1.0), rng.f(0.2, 1.0), rng.f(0.2, 1.0), rng.f(-0.2, 0.2)],
            [rng.f(-0.3, 0.3), rng.f(-0.3, 0.3), rng.f(-0.3, 0.3), rng.f(0.6, 1.2)],
            [rng.f(-0.2, 0.2), rng.f(-0.2, 0.2), rng.f(-0.2, 0.2), rng.f(-0.2, 0.2)]]


def flat(rows):
    return [v for row in rows for v in row]


# ===== one family =====

HARNESS = r'''
cbuffer OracleInputs : register(b0)
{
    float4 FerriteCameraOriginAndTime;
    float4 FerriteViewportSize;
    float4 FerriteLightingHarmonics[6];
    float4 OracleSunDirection;
    float4 OracleSunRadiance;
    float4 OracleVisibility;
    float4 OracleLookupScale;
    float4 OracleLookupOrigin;
    float4 OracleWorldPosition;
    float4 OracleWorldNormal;
    float4 OracleWorldTangent;
    float4 OracleTexCoord;
    float4 OracleVertexColor;
    float4 OracleTileRatio;
    float4 OracleScriptVector2;
    float4 FerriteViewOrigin;        // the template's camera-relative origin: zero, the absolute path (ViewPosition == WorldPosition)
@@PARAMETERS@@
};
@@TEXTURES@@
Texture3D T6OracleModelLighting : register(t20);
SamplerState T6OracleModelLightingSampler : register(s14);
TextureCube T6OracleReflection : register(t21);
SamplerState T6OracleReflectionSampler : register(s15);

@@STRUCTS@@

struct FerriteVertexToPixel
{
    float4 Position;
    float3 WorldPosition;
    float3 ViewPosition;
    float3 WorldNormal;
    float2 TexCoord0;
    float2 TexCoord1;
    float4 VertexColor;
    float4 Custom0;
    float4 Custom1;
    float4 Custom2;
    float4 Custom3;
    float4 WorldTangent;
};

float3 FerriteCameraOrigin() { return FerriteCameraOriginAndTime.xyz; }
float FerriteGameTime() { return FerriteCameraOriginAndTime.w; }
float3 FerriteViewSunDirection() { return OracleSunDirection.xyz; }
float3 FerriteViewSunRadiance() { return OracleSunRadiance.xyz; }
float FerritePrimaryLightVisibility() { return OracleVisibility.x; }
// The retail modelLightingSampler lookup the published block stands for (T6LprobeMaterial.cs header, MAPPED).
float3 FerriteDirectionalLighting(float3 direction)
{
    precise float m = max(max(abs(direction.z), abs(direction.y)), abs(direction.x));
    precise float3 coordinate = direction * OracleLookupScale.xyz / m + OracleLookupOrigin.xyz;
    return T6OracleModelLighting.Sample(T6OracleModelLightingSampler, coordinate).xyz;
}
float4 FerritePrimitiveReflection(float3 direction, float mip)
{
    return T6OracleReflection.SampleLevel(T6OracleReflectionSampler, direction, mip);
}
// Custom primitive data (G-B7a: T6ScriptVector0 reads register 0): the oracle's primitive never mapped scriptVector0,
// so it is zero, the same value the retail scriptVector0 constant below carries. Register 2 is scriptVector2 (G-B7b,
// the eye glow): the oracle's value, the same one the retail scriptVector2 constant carries.
float4 FerriteCustomPrimitiveData(int index) { return index == 2 ? OracleScriptVector2 : float4(0.0f, 0.0f, 0.0f, 0.0f); }
// The template's lighting inputs without the lighting environment (the zero variant FerriteBuildLightingInputs emits:
// the material's own lighting is the primitive's, bound below).
void FerriteBuildLightingInputs(FerriteVertexToPixel input, out float2 lightmap_uv, out float lightmap_weight, out float4 vertex_lightmap)
{
    lightmap_uv = float2(0.0f, 0.0f);
    lightmap_weight = 0.0f;
    vertex_lightmap = float4(0.0f, 0.0f, 0.0f, 0.0f);
}
@@HELPERS@@
// The tile-blend's DefaultLit lighting bound to the retail lighting function (lprobe_oracle.py header).
float3 OracleLighting(float3 n, float ao)
{
    precise float3 l = FerriteDirectionalLighting(n);
    l = l * l;
    l = ao * l;
    l = l * OracleTileRatio.xyz;
    l = l * 32.0f;
    precise float nl = saturate(dot(OracleSunDirection.xyz, n));
    return mad(nl.xxx, OracleTileRatio.www * OracleSunRadiance.xyz, l);
}

@@MATERIAL@@

void OracleMain(out float4 shaded_out : SV_Target0, out float4 neutral_out : SV_Target1)
{
    FerriteMaterialVertexInputs vertex;
    vertex.LocalPosition = OracleWorldPosition.xyz;
    vertex.LocalNormal = OracleWorldNormal.xyz;
    vertex.LocalTangent = OracleWorldTangent;
    vertex.TexCoord0 = OracleTexCoord.xy;
    vertex.TexCoord1 = OracleTexCoord.xy;
    vertex.VertexColor = OracleVertexColor;
    vertex.WorldPosition = OracleWorldPosition.xyz;
    vertex.ViewPosition = OracleWorldPosition.xyz - FerriteViewOrigin.xyz;
    vertex.WorldNormal = OracleWorldNormal.xyz;
    FerriteMaterialVertexOutputs vertex_out;
    vertex_out.ClipPosition = float4(0.0f, 0.0f, 0.0f, 1.0f);
    vertex_out.Custom[0] = 0.0f; vertex_out.Custom[1] = 0.0f; vertex_out.Custom[2] = 0.0f; vertex_out.Custom[3] = 0.0f;
    @@VERTEX_ENTRY@@(vertex, vertex_out);
    FerriteVertexToPixel input;
    input.Position = float4(0.0f, 0.0f, 0.0f, 1.0f);
    input.WorldPosition = OracleWorldPosition.xyz;
    input.ViewPosition = OracleWorldPosition.xyz - FerriteViewOrigin.xyz;
    input.WorldNormal = OracleWorldNormal.xyz;
    input.TexCoord0 = OracleTexCoord.xy;
    input.TexCoord1 = OracleTexCoord.xy;
    input.VertexColor = OracleVertexColor;
    input.Custom0 = vertex_out.Custom[0];
    input.Custom1 = vertex_out.Custom[1];
    input.Custom2 = vertex_out.Custom[2];
    input.Custom3 = vertex_out.Custom[3];
    input.WorldTangent = OracleWorldTangent;
    const FerriteMaterialPixelInputs pixel = FerriteBuildPixelInputs(input, true);
    FerriteMaterialPixelOutputs outputs = FerriteDefaultPixelOutputs();
    @@PIXEL_ENTRY@@(pixel, outputs);
    float3 geometric_normal = pixel.WorldNormal;
@@NORMAL@@
    const float3 lighting = OracleLighting(shading_normal, saturate(outputs.AmbientOcclusion));
    shaded_out = float4(max(outputs.BaseColor, 0.0f) * lighting + outputs.EmissiveColor, @@ALPHA@@);
    neutral_out = float4(dot(abs(outputs.BaseColor), 1.0f.xxx), outputs.Specular, outputs.AmbientOcclusion, outputs.Metallic);
}
'''


def run_family(name, dump, cases, work):
    meta = json.load(open(os.path.join(dump, name + '.json'), encoding='utf-8'))
    hlsl = open(os.path.join(dump, name + '.hlsl'), encoding='utf-8').read()
    if hashlib.sha256(hlsl.encode('utf-8')).hexdigest().upper() != meta['HlslSha256']:
        raise SystemExit(f'{name}: dumped HLSL does not match its recorded hash')
    retail_ps = Program(disassemble(os.path.join(dump, name + '.ps.dxbc'), work, name + '.retail.ps'))
    retail_vs = Program(disassemble(os.path.join(dump, name + '.vs.dxbc'), work, name + '.retail.vs'))
    ps_sha = hashlib.sha256(open(os.path.join(dump, name + '.ps.dxbc'), 'rb').read()).hexdigest().upper()
    if ps_sha != meta['PixelSha256']:
        raise SystemExit(f'{name}: dumped retail PS {ps_sha} is not the family program {meta["PixelSha256"]}')

    textures = meta['TextureNames']
    parameters = {p['Name']: p for p in meta['Parameters']}
    structs, helpers, normal = template_source()
    harness = HARNESS
    harness = harness.replace('@@PARAMETERS@@', '\n'.join(f'    float4 {n};' for n in parameters))
    harness = harness.replace('@@TEXTURES@@', '\n'.join(
        f'Texture2D {t} : register(t{i});\nSamplerState {t}Sampler : register(s{i});' for i, t in enumerate(textures)))
    harness = harness.replace('@@STRUCTS@@', '\n\n'.join(structs))
    harness = harness.replace('@@HELPERS@@', '\n'.join(helpers))
    harness = harness.replace('@@MATERIAL@@', hlsl)
    harness = harness.replace('@@VERTEX_ENTRY@@', meta['VertexEntry']).replace('@@PIXEL_ENTRY@@', meta['PixelEntry'])
    harness = harness.replace('@@NORMAL@@', normal)
    # The alpha lane: the gore's OpacityMask (its kill decision) or the cornea's Opacity (its o0.w).
    harness = harness.replace('@@ALPHA@@', 'outputs.Opacity' if name == 'cornea' else 'outputs.OpacityMask')
    harness_path = os.path.join(work, name + '.harness.hlsl')
    open(harness_path, 'w', encoding='utf-8').write(harness)
    material = Program(fxc_listing(['/T', 'ps_4_0', '/E', 'OracleMain', harness_path], work, name + '.material'))

    # Canonical texture keys: retail slot t<i> and the material texture i share the function; the template's lighting
    # helpers share the retail light-grid volume and reflection cube.
    def retail_key(texture_name, program):
        slot = next(s for (k, s), n in program.bindings.items() if k == 't' and n == texture_name)
        if texture_name == 'modelLightingSampler':
            return 'lookup'
        if texture_name == 'reflectionProbeSampler':
            return 'cube'
        return f'slot{slot}'

    def material_key(texture_name):
        if texture_name == 'T6OracleModelLighting':
            return 'lookup'
        if texture_name == 'T6OracleReflection':
            return 'cube'
        return f'slot{textures.index(texture_name)}'

    seed = int(hashlib.sha256(name.encode()).hexdigest()[:8], 16)
    rng = Rng(seed)
    view_rng = Rng(seed + 1)   # a separate stream: the other families' inputs do not depend on the cornea's view
    worst, failed, neutral, rows, negative_lanes, discards = 0.0, 0, True, [], 0, 0
    for case in range(cases):
        n = rng.unit()
        t = orthogonal_unit(rng, n)
        sign = 1.0 if rng.f(0, 1) < 0.5 else -1.0
        camera = [float(int(rng.f(-4000, 4000))) for _ in range(3)]
        direction = rng.unit()
        distance = rng.f(40.0, 3000.0)
        rel = [float(F(round(d * distance * 64.0) / 64.0)) for d in direction]
        world = [float(F(F(c) + F(r))) for c, r in zip(camera, rel)]
        uv = [rng.f(-2, 2), rng.f(-2, 2)]
        # Gore's alpha test passes where vertex alpha^2 * colour-map alpha >= 0.502: its vertex alpha spans the passing range.
        color = [rng.f(0.2, 1), rng.f(0.2, 1), rng.f(0.2, 1), rng.f(0.8, 1) if name == 'gore' else rng.f(0, 1)]
        vertex_light = [rng.f(0.05, 1), rng.f(0.05, 1), rng.f(0.05, 1), rng.f(0, 1)]
        remap = float(F(2.0 ** -5.0 if case % 2 == 0 else 2.0 ** -4.5))
        fog = fog_constants(rng)
        if case % 8 == 7:  # no scene fog: the content defaults
            fog = {k: [0.0, 0.0, 0.0, 0.0] for k in fog}
        grid, reflection = sh(rng), sh(rng)
        view = random_view(view_rng, camera)
        coords = [rng.f(0.1, 0.9), rng.f(0.1, 0.9), rng.f(0.1, 0.9), rng.f(0, 1)]
        constants = dict(fog)
        constants.update({
            'sunPosition': rng.unit() + [0.0],
            'sunDiffuse': [rng.f(0, 3), rng.f(0, 3), rng.f(0, 3), 0.0],
            'hdrControl0': [remap, 0.0, float(F(1.0) / F(remap)), float(F(1.0) / F(remap))],
            'lightingLookupScale': [rng.f(0.02, 0.06), rng.f(0.02, 0.06), rng.f(0.02, 0.06), 0.0],
            'viewProjectionMatrix': [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
            'worldMatrix': [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
            'gridLightingCoordsAndVis': coords,
            'gridLightingSH0': grid[0], 'gridLightingSH1': grid[1], 'gridLightingSH2': grid[2],
            'reflectionLightingSH0': reflection[0], 'reflectionLightingSH1': reflection[1],
            'reflectionLightingSH2': reflection[2],
            'heroLightingR': [rng.f(0.6, 1.4), rng.f(-0.2, 0.2), rng.f(-0.2, 0.2), 0.0],
            'heroLightingG': [rng.f(-0.2, 0.2), rng.f(0.6, 1.4), rng.f(-0.2, 0.2), 0.0],
            'heroLightingB': [rng.f(-0.2, 0.2), rng.f(-0.2, 0.2), rng.f(0.6, 1.4), 0.0],
            'inverseViewMatrix': view['inverseViewMatrix'],   # cornea VS cb0[40..43]: transpose(inverse(view matrix))
            'inverseViewMatrixRow0': view['rows'][0], 'inverseViewMatrixRow1': view['rows'][1],
            'inverseViewMatrixRow2': view['rows'][2],        # the published T6View rows (T6ViewParameters.InverseViewMatrixRows)
            'weaponParam2': [0.0, 0.0, 0.0, 0.0],      # CG_WeaponOptionsResetShaderConstants (T6WeaponParam2)
            'scriptVector0': [0.0, 0.0, 0.0, 0.0],     # a living character (T6ScriptVector0)
            # The eye glow's scriptVector2 (a separate stream: the other families' inputs do not depend on it); zero elsewhere.
            'scriptVector2': ([view_rng.f(0.0, 1.0), view_rng.f(0.0, 3.0), view_rng.f(0.0, 1.0), view_rng.f(0.0, 1.0)]
                              if name == 'eye' else [0.0, 0.0, 0.0, 0.0]),
        })
        # The material's own constants: the published values (the map material's), shared with the retail cbuffers.
        own = {p: parameters[p]['Value'] for p in parameters if parameters[p]['Collection'] is None}
        if name == 'cornea':
            # The highlight terms only move the alpha, and the map material's values leave it ~0: vary the constants per case
            # (both programs read the same values) so that the fill directions through the view matrix matter.
            own = dict(own)
            own['FillDirection'] = [float(F(v * 100.0)) for v in view_rng.unit()] + [1.0]
            own['FillDirection2'] = [float(F(v * 100.0)) for v in view_rng.unit()] + [1.0]
            for key, lo, hi in (('Highlight1Size', 0.02, 0.9), ('Highlight1Sharpness', 0.0, 0.9), ('Highlight1Brightness', 0.2, 3.0),
                                ('Highlight2Size', 0.02, 0.9), ('Highlight2Sharpness', 0.0, 0.9), ('Highlight2Brightness', 0.2, 3.0),
                                ('OverallBrightness', 0.3, 1.2)):
                own[key] = [view_rng.f(lo, hi), 0.0, 0.0, 1.0]
        retail_own = {'ColorDetailScale': 'colorDetailScale', 'MicroScale1': 'Micro_1_Scale',
                      'MicroHeight1': 'Micro_1_Height', 'MacroHeight': 'Macro_Height', 'AoDiffuseAdjust': 'AO_Diffuse_Adj',
                      'MicroHeight2': 'Micro_2_Height', 'MicroScale2': 'Micro_2_Scale',
                      'ReflectionAmount': 'Reflection_Amount', 'SpecularAmount': 'Specular_Amount',
                      'DiffuseNormalHeightFacing': 'Diffuse_Normal_Height_Facing',
                      'FillDirection': 'Fill_Direction', 'FillDirection2': 'Fill_Direction2',
                      'Highlight1Size': 'Hightlight_1_Size', 'Highlight1Sharpness': 'Highlight_1_Sharpness',
                      'Highlight1Brightness': 'Highlight_1_Brightness', 'Highlight2Size': 'Highlight_2_Size',
                      'Highlight2Sharpness': 'Highlight_2_Sharpness', 'Highlight2Brightness': 'Highlight_2_Brightness',
                      'OverallBrightness': 'OverallBrightness', 'OcclusionAmount': 'occlusionAmount',
                      'DetailScale': 'detailScale'}
        if name in ('model', 'model_scroll'):
            # The map material's occlusionAmount is (1, 1, 1): vary its three lanes per case (both programs read the same
            # value) so that the sun-specular (.x), reflection (.y) and light-grid (.z) scales are each exercised.
            own = dict(own)
            own['OcclusionAmount'] = [view_rng.f(0.2, 1.5), view_rng.f(0.2, 1.5), view_rng.f(0.2, 1.5), 1.0]
        if name == 'model_detail':
            # detailScale: .xy the detail map's uv scale, .z the detail normal's weight; vary them per case (both programs read
            # the same value) so that the detail uv and the blend are exercised beyond the map material's value.
            own = dict(own)
            own['DetailScale'] = [view_rng.f(0.5, 16.0), view_rng.f(0.5, 16.0), view_rng.f(0.0, 1.5), 0.0]
        for p, value in own.items():
            constants[retail_own[p]] = value
        # The game time (G-B14m, model_scroll only; a separate stream): R_SetGameTime (t6mp 008edab0) in binary32.
        game_time = 0.0
        if name == 'model_scroll':
            game_time = float(F(view_rng.f(0.0, 20000.0)))
            frac = float(F(F(game_time) - F(math.floor(game_time))))
            angle = float(F(F(frac) * F(6.2831855)))
            constants['gameTime'] = [float(F(math.sin(angle))), float(F(math.cos(angle))), frac, game_time]

        # Retail vertex program.
        vs_inputs = {}
        semantic_values = {
            ('POSITION', 0): rel + [sign],
            ('COLOR', 0): color,
            ('TEXCOORD', 0): uv + [0.0, 0.0],
            ('NORMAL', 0): pack_unit(n) + [0.0],
            ('TEXCOORD', 2): pack_unit(t) + [0.0],
            ('TEXCOORD', 1): vertex_light,
        }
        for key, register in retail_vs.inputs.items():
            vs_inputs[f'v{register}'] = semantic_values[key]
        sampler = lambda prog: (lambda tex, dim, coord, lod: texel(retail_key(tex, prog), dim, coord, lod))
        vs_out = Evaluator(retail_vs, sampler(retail_vs)).run(constants, vs_inputs)
        by_semantic = {key: vs_out.get(f'o{register}', [0.0] * 4) for key, register in retail_vs.outputs.items()}
        ps_inputs = {f'v{register}': by_semantic[key] for key, register in retail_ps.inputs.items()
                     if key[0] != 'SV_POSITION'}
        retail_evaluator = Evaluator(retail_ps, sampler(retail_ps))
        retail = retail_evaluator.run(constants, ps_inputs).get('o0', [0.0] * 4)
        retail_discarded = retail_evaluator.discarded

        # The same geometry as the template sees it: the retail program's normalized normal and tangent.
        normal_index, tangent_index = {'camo': (1, 3), 'model': (1, 3), 'model_nospec': (1, 3), 'model_detail': (1, 3),
                                         'model_scroll': (1, 3), 'cornea': (2, 3)}.get(name, (3, 4))
        if name == 'eye':
            normal_out, tangent_out = n + [0.0], t + [sign]   # the eye glow program has no normal / tangent: any unit pair
        else:
            normal_out = next(v for k, v in by_semantic.items() if k == ('TEXCOORD', normal_index))
            tangent_out = next(v for k, v in by_semantic.items() if k == ('TEXCOORD', tangent_index))
        # (skin / gore share the cloth vertex program: normal TEXCOORD3, tangent TEXCOORD4; the cornea's own: TEXCOORD2 / 3)
        harness_constants = {
            'FerriteCameraOriginAndTime': camera + [game_time],
            'FerriteViewportSize': [1280.0, 720.0, 1.0 / 1280.0, 1.0 / 720.0],
            'FerriteLightingHarmonics': flat(grid) + flat(reflection),
            'OracleSunDirection': constants['sunPosition'],
            'OracleSunRadiance': constants['sunDiffuse'],
            'OracleVisibility': [coords[3], 0.0, 0.0, 0.0],
            'OracleLookupScale': constants['lightingLookupScale'],
            'OracleLookupOrigin': coords,
            'OracleWorldPosition': world + [1.0],
            'OracleWorldNormal': normal_out[:3] + [0.0],
            'OracleWorldTangent': tangent_out[:3] + [sign],
            'OracleTexCoord': uv + [0.0, 0.0],
            'OracleVertexColor': color,
            'OracleScriptVector2': constants['scriptVector2'],
            'FerriteViewOrigin': [0.0, 0.0, 0.0, 0.0],
        }
        if name == 'tile':
            harness_constants['OracleTileRatio'] = [by_semantic[('TEXCOORD', 5)][2], by_semantic[('TEXCOORD', 5)][3],
                                                    by_semantic[('TEXCOORD', 8)][3], by_semantic[('TEXCOORD', 7)][3]]
        for p in parameters:
            harness_constants[p] = constants[retail_own[p]] if p in retail_own else constants[p]
        result = Evaluator(material, lambda tex, dim, coord, lod: texel(material_key(tex), dim, coord, lod)).run(
            harness_constants, {})
        shaded = np.asarray(result['o0'][:3], dtype=np.float32)
        # Gore's retail `lt r1.x, r2.x, 0; discard_nz r1.x` is the material's Masked clip at OpacityMask 0 (shaded alpha
        # carries OpacityMask in this harness): the kill decisions must agree, and a killed pixel has no stored value.
        material_discards = name == 'gore' and bool(result['o0'][3] < 0.0)
        if retail_discarded or material_discards:
            if retail_discarded != material_discards:
                failed += 1
                worst = float('inf')
            else:
                discards += 1
            rows.append({'case': case, 'discarded': retail_discarded})
            continue
        stored = np.sqrt(np.maximum(shaded * F(remap), F(0)))
        # Retail writes sqrt(r0 * hdrControl0.x) into an R8G8B8A8_UNORM target, whose float -> UNORM conversion maps
        # NaN (sqrt of a negative radiance) to 0; E1's sqrt(max(x, 0)) stores the same 0.
        retail_stored = np.asarray(retail[:3], dtype=np.float64)
        nan_lanes = int(np.count_nonzero(np.isnan(retail_stored)))
        retail_stored = np.where(np.isnan(retail_stored), 0.0, retail_stored)
        error = float(np.max(np.abs(stored.astype(np.float64) - retail_stored)))
        if not np.all(np.isfinite(stored)) or not np.all(np.isfinite(retail_stored)):
            error = float('inf')
        negative_lanes += nan_lanes
        base, specular, ao, metallic = result['o1']
        if name == 'eye':
            # Unlit in the product: only the harness's BaseColor * lighting term must vanish; the retail alpha is constant 1.
            neutral = neutral and base == 0.0
        elif name == 'cornea':
            # Unlit in the product: only the harness's BaseColor * lighting term must vanish; and the alpha is o0.w.
            neutral = neutral and base == 0.0
            retail_alpha = float(retail[3]) if not math.isnan(retail[3]) else 0.0
            alpha_error = abs(float(result['o0'][3]) - retail_alpha)
            error = max(error, alpha_error) if math.isfinite(alpha_error) else float('inf')
        elif name != 'tile' and (base != 0.0 or specular != 0.0 or ao != 0.0 or metallic != 0.0):
            neutral = False
        worst = max(worst, error)
        if error > TOLERANCE:
            failed += 1
        rows.append({'case': case, 'retail': [bits(v) for v in retail[:3]], 'material': [bits(v) for v in stored],
                     'error': error})
    return {
        'material': meta['Material'],
        'pixelSha256': meta['PixelSha256'],
        'hlslSha256': meta['HlslSha256'],
        'cases': cases,
        'failed': failed,
        'maxError': worst,
        'neutral': neutral,
        'negativeRadianceLanes': negative_lanes,
        'discarded': discards,
        'samples': rows[:8],
    }


def main():
    dump = sys.argv[1]
    cases = int(sys.argv[2]) if len(sys.argv) > 2 else 128
    selected = sys.argv[3].split(',') if len(sys.argv) > 3 else None
    work = tempfile.mkdtemp(prefix='lprobe_oracle_')
    families = {}
    for name in ('camo', 'cloth', 'tile', 'skin', 'gore', 'cornea', 'eye', 'model', 'model_nospec', 'model_detail',
                 'model_scroll'):
        if selected is not None and name not in selected:
            continue
        if not os.path.exists(os.path.join(dump, name + '.json')):
            print(f'{name}: not in the dump (map without the family)')
            continue
        result = run_family(name, dump, cases, work)
        families[name] = result
        print(f"{name} ({result['material']}): {result['cases']} cases, {result['failed']} failed, "
              f"max stored error {result['maxError']:.3g} (tolerance {TOLERANCE:.3g}), neutral {result['neutral']}, "
              f"negative-radiance lanes {result['negativeRadianceLanes']}, discarded {result['discarded']}")
    os.makedirs(os.path.dirname(FIXTURE), exist_ok=True)
    # A dump of one map carries only its families (mp_raid: camo / cloth / tile, zm_transit: skin / gore): the other
    # families keep the recorded results of the dump they came from.
    if os.path.exists(FIXTURE):
        recorded = json.load(open(FIXTURE, encoding='utf-8')).get('families', {})
        families = {**{k: v for k, v in recorded.items() if k not in families}, **families}
    with open(FIXTURE, 'w', encoding='utf-8', newline='\n') as handle:
        json.dump({'tolerance': TOLERANCE, 'families': families}, handle, indent=1)
        handle.write('\n')
    print(f'work files: {work}')
    return 0 if all(f['failed'] == 0 and f['neutral'] for f in families.values()) else 1


if __name__ == '__main__':
    sys.exit(main())
