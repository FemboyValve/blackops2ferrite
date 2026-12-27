"""Retail differential for CG_PrimaryLight (Source/BlackOps2CSharp/Client/T6ClientScriptLights.cs EvaluatePrimaryLight).

Usage: python client_primary_light_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Client/T6ClientPrimaryLightOracle.g.cs (replayed by the `client-script-lights` HudSuite).

The unchanged t6mp.exe routine runs whole in unicorn, nothing stubbed or patched:
  CG_PrimaryLight 0x0079fa80 (t6zm 0x0079dd50, instruction-identical; build/t6-G-B6b-20261011/twin.log), centity_t in edi.
  It reaches AngleVectors 0x0056bdc0 (forward only), BG_EvaluateTrajectory 0x0047f7a0 (for a moving trajectory) and
  SpotLightViewMatrix 0x00472920 (the light's view matrix, not compared: no consumer in the port).
What is the harness's: the cg_t (cgArray, 0x0113f18c) holding frameInterpolation (+0x48084), time (+0x4808c) and
refdef.primaryLights (+0x4e750, 0x160 each), and the comWorld.primaryLights array (0x02560790, ComPrimaryLight 0xc4 each).
centity_t: prevState (LerpEntityState) at +0x160, nextState (entityState_s) at +0x1dc.

Trajectories are the stationary family (0 / 1 / 10 / 14: trBase read directly) and the gravity-free moving types 3
(linear) and 4 (linear stop): no dvar is read. The GfxLight dir / origin words are pre-filled with a sentinel so a row
records whether retail wrote them (rotationLimit < 1 / translationLimit > 0). Floats are compared as bit patterns.
"""
import os
import random
import struct
import sys

from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Client',
                                                         'T6ClientPrimaryLightOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 600

CG_PRIMARY_LIGHT = 0x0079fa80
CG_ARRAY, COM_PRIMARY_LIGHTS = 0x0113f18c, 0x02560790
CG_FRAME_INTERPOLATION, CG_TIME, CG_PRIMARY_LIGHTS = 0x48084, 0x4808c, 0x4e750
GFX_LIGHT, COM_LIGHT = 0x160, 0xc4
PREV, NEXT = 0x160, 0x1dc                      # centity_t.prevState / nextState
ES_LERP, ES_INDEX = 4, 220                     # entityState_s
LERP_POS, LERP_APOS, LERP_U = 8, 44, 80        # LerpEntityState
SENTINEL = 0x7fa5a5a5
LIGHTS = 4

image = T6mpImage()
r = random.Random(0x79fa80)
cg = image.alloc(CG_PRIMARY_LIGHTS + LIGHTS * GFX_LIGHT + 0x100)
com = image.alloc(LIGHTS * COM_LIGHT)
cent = image.alloc(0x400)
image.w32(CG_ARRAY, cg)
image.w32(COM_PRIMARY_LIGHTS, com)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', f32(x)))[0]


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def unit():
    while True:
        v = [r.uniform(-1, 1) for _ in range(3)]
        n = sum(x * x for x in v) ** 0.5
        if n > 0.1:
            return [f32(x / n) for x in v]


def trajectory(angles):
    kind = r.choice([0, 0, 1, 10, 14, 3, 4])
    time = r.randrange(0, 60000)
    duration = r.choice([0, r.randrange(1, 5000)])
    if angles:
        base = [r.choice([0.0, 90.0, -90.0, 180.0, rf(-180, 180), rf(-720, 720)]) for _ in range(3)]
        delta = [rf(-90, 90) for _ in range(3)]
    else:
        base = [rf(-4000, 4000) for _ in range(3)]
        delta = [rf(-200, 200) for _ in range(3)]
    return [kind, time & 0xffffffff, duration] + [bits(x) for x in base] + [bits(x) for x in delta]


def write_trajectory(at, words):
    data = bytearray(36)
    data[0] = words[0]
    struct.pack_into('<ii', data, 4, words[1], words[2])
    struct.pack_into('<6I', data, 12, *words[3:9])
    image.write(at, data)


def light_state():
    """LerpEntityStatePrimaryLight's first 0x14 bytes: colorAndExp, intensity, radius, cosHalfFovOuter, cosHalfFovInner."""
    color = bytes(r.choice([0, 255, r.randrange(256)]) for _ in range(3)) + bytes([r.choice([0, r.randrange(101)])])
    outer = rf(-0.2, 0.99)
    return [struct.unpack('<I', color)[0], bits(r.choice([0.0, 1.0, rf(0, 4), rf(0, 90)])), bits(r.choice([0.0, rf(0, 2000)])),
            bits(outer), bits(r.choice([outer, rf(outer, 1.0)]))]


rows = []
for case in range(CASES):
    index = case % LIGHTS
    k = case % 5
    rotation = [1.0, -1.0, rf(-0.99, 0.99), r.choice([0.5, 0.0, 0.9999]), rf(0.99, 1.2)][k]
    translation = r.choice([0.0, 0.0, rf(0, 300), r.choice([1.0, 64.0, 512.0]), -5.0])
    compiled = [bits(x) for x in unit()] + [bits(rf(-3000, 3000)) for _ in range(3)] + [bits(rotation), bits(translation)]
    prev, nxt = light_state(), light_state()
    if r.random() < 0.2:
        nxt = list(prev)
    apos, pos = trajectory(True), trajectory(False)
    fraction = r.choice([0.0, 1.0, 0.5, rf(0, 1), rf(0, 1), rf(-0.5, 0), rf(1, 1.5)])
    time = (apos[1] + r.randrange(-100, 5000)) & 0xffffffff

    light = com + index * COM_LIGHT
    # ComPrimaryLight: dir +0x14, origin +0x20, rotationLimit +0x3c, translationLimit +0x40 (the only fields read).
    image.write(light, b'\0' * COM_LIGHT)
    image.write(light + 0x14, struct.pack('<6I', *compiled[:6]))
    image.write(light + 0x3c, struct.pack('<2I', *compiled[6:8]))

    image.write(cent, b'\0' * 0x400)
    image.write(cent + PREV + LERP_U, struct.pack('<5I', *prev))
    image.write(cent + NEXT + ES_LERP + LERP_U, struct.pack('<5I', *nxt))
    write_trajectory(cent + NEXT + ES_LERP + LERP_APOS, apos)
    write_trajectory(cent + NEXT + ES_LERP + LERP_POS, pos)
    image.write(cent + NEXT + ES_INDEX, struct.pack('<h', index))

    image.write(cg + CG_FRAME_INTERPOLATION, struct.pack('<f', fraction))
    image.write(cg + CG_TIME, struct.pack('<I', time))
    out = cg + CG_PRIMARY_LIGHTS + index * GFX_LIGHT
    image.write(out, struct.pack('<%dI' % (GFX_LIGHT // 4), *([SENTINEL] * (GFX_LIGHT // 4))))
    image.call(CG_PRIMARY_LIGHT, regs={'edi': cent})
    # GfxLight: color +8, dir +0x14, origin +0x20, radius +0x2c, cosHalfFovOuter +0x30, cosHalfFovInner +0x34,
    # exponent +0x38, diffuseColor +0x58.
    result = image.rbits(out + 8, 13) + image.rbits(out + 0x58, 4)
    rows.append(compiled + prev + nxt + apos + pos + [bits(fraction), time] + result)

with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/ViewOracle/client_primary_light_oracle.py (unicorn over t6mp.exe CG_PrimaryLight 0x0079fa80).\n')
    f.write('// Row: compiled dir[3] origin[3] rotationLimit translationLimit | prev u[5] | next u[5] | apos[9] | pos[9] |\n')
    f.write('// frameInterpolation time | GfxLight color[3] dir[3] origin[3] radius cosOuter cosInner exponent diffuseColor[4].\n')
    f.write('// dir / origin words still 0x%08x were not written by retail.\n' % SENTINEL)
    f.write('namespace T6.Game;\n')
    f.write('internal static class T6ClientPrimaryLightOracle\n{\n')
    f.write('    internal const uint NotWritten = 0x%08xu;\n' % SENTINEL)
    f.write('    internal static readonly uint[][] Rows = [\n')
    for row in rows:
        f.write('        [' + ', '.join('0x%08xu' % (v & 0xffffffff) for v in row) + '],\n')
    f.write('    ];\n}\n')
print('client primary light oracle: %d rows -> %s' % (len(rows), OUT))
