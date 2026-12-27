"""Physics-object math oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python phys_math_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Server/GPhysMathOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> mp_raid
phys-math-oracle`). Each routine runs whole from the image, nothing stubbed:
  * AnglesToQuat      00560430(angles, quat)          (AnglesToAxis 004d01f0, AxisToQuat 005de290)
  * QuatToAxis        0058d740(quat, axis)
  * UnitQuatToAngles  006ade50(quat, angles)          (AxisToAngles 005f4590, vectoangles 005cd2a0, 0051e030, CRT atan2 00a749c8)
  * Phys_CalcPreset   006e6990(preset, dims, surfaceType)   (density 005fa950, can-float 00540340)
  * CM_ModelBounds    00677210(handle, mins, maxs)    over a scratch clip map at cm (02531d00)
  * CM_ModelSurfaceFlags 0056c540(handle)            same clip map
Every routine here is instruction-identical to its t6zm twin (build/t6-PHYS-MATH-20261011/twin_full.log).
The x87 control word is _PC_53 (T6mpImage). The fsincos of AnglesToAxis is unicorn's x87 emulation (sin / cos of the
operand in double precision), the same model as the port (GscBuiltinsCommon.X87SinCos).
"""
import os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GPhysMathOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 1500

ANGLES_TO_QUAT, QUAT_TO_AXIS, UNIT_QUAT_TO_ANGLES = 0x560430, 0x58d740, 0x6ade50
PHYS_CALC_PRESET, CM_MODEL_BOUNDS, CM_MODEL_SURFACE_FLAGS = 0x6e6990, 0x677210, 0x56c540
CM = 0x2531d00                       # clipMap_t cm: numSubModels +0x90, cmodels +0x94, info.leafbrushNodes +0x24, info.brushes +0x44

image = T6mpImage()
r = random.Random(0x6e6990)
args = image.alloc(0x200)
A_IN, A_OUT, A_DIMS = args, args + 0x40, args + 0x80


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def unbits(b):
    return struct.unpack('<f', struct.pack('<I', b & 0xffffffff))[0]


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def write_bits(address, values):
    image.write(address, struct.pack('<%dI' % len(values), *values))


def unit_quat():
    while True:
        q = [r.uniform(-1, 1) for _ in range(4)]
        n = sum(x * x for x in q) ** 0.5
        if n > 0.05:
            return [bits(f32(x / n)) for x in q]


# ---- AnglesToQuat: angles in, quat bits out
special = [0.0, -0.0, 90.0, -90.0, 180.0, -180.0, 270.0, 360.0, 45.0, 89.99999, 90.00001, 179.99999, -179.99999]
angle_rows = []
for i in range(CASES):
    k = i % 6
    if k == 0:
        a = [r.choice(special) for _ in range(3)]
    elif k == 1:
        a = [rf(-180, 180), rf(-180, 180), rf(-180, 180)]
    elif k == 2:
        a = [rf(-720, 720), rf(-720, 720), rf(-720, 720)]
    elif k == 3:   # near the half turns: AxisToQuat's later candidates (trace near -1)
        a = [r.choice([0.0, 180.0, -180.0]) + rf(-2, 2), r.choice([0.0, 180.0, -180.0]) + rf(-2, 2), r.choice([0.0, 180.0, -180.0]) + rf(-2, 2)]
    elif k == 4:   # near the poles
        a = [r.choice([90.0, -90.0]) + rf(-0.01, 0.01), rf(-180, 180), rf(-180, 180)]
    else:          # wide magnitudes up to just below fsincos's range limit (|x * DEG2RAD| < 2^63). Past it the hardware leaves
        # ST0 alone and the second fstp underflows to the indefinite NaN (GscBuiltinsCommon.X87SinCos); unicorn does not
        # model x87 stack underflow (it stores a stale register), so those operands are not an oracle.
        a = [f32(r.choice([1, -1]) * 10 ** r.uniform(-8, 20.5)) for _ in range(3)]
    a = [bits(f32(x)) for x in a]
    write_bits(A_IN, a)
    image.call(ANGLES_TO_QUAT, args=(A_IN, A_OUT))
    angle_rows.append(a + image.rbits(A_OUT, 4))

# ---- QuatToAxis: quat bits in (any length), axis bits out
quat_axis_rows = []
for i in range(CASES):
    k = i % 4
    if k == 0:
        q = unit_quat()
    elif k == 1:
        s = 10 ** r.uniform(-3, 3)
        q = [bits(f32(unbits(x) * s)) for x in unit_quat()]
    elif k == 2:
        q = [bits(rf(-2, 2)) for _ in range(4)]
    else:
        q = [bits(r.choice([0.0, -0.0, 1.0, -1.0, 0.5, f32(0.70710677)])) for _ in range(4)]
    write_bits(A_IN, q)
    image.call(QUAT_TO_AXIS, args=(A_IN, A_OUT))
    quat_axis_rows.append(q + image.rbits(A_OUT, 9))

# ---- UnitQuatToAngles: quat bits in, angle bits out
quat_angle_rows = []
for i in range(CASES):
    k = i % 4
    if k == 0:
        q = unit_quat()
    elif k == 1:   # the quaternion of the AnglesToQuat cases (the round trip the physics pose makes)
        q = angle_rows[i % len(angle_rows)][3:7]
    elif k == 2:   # poles and half turns: vectoangles' vertical arm and AxisToAngles' roll quadrants
        h = f32(0.70710677)
        q = [bits(f32(x)) for x in r.choice([[0, h, 0, h], [0, -h, 0, h], [h, 0, 0, h], [0, 0, h, h], [1, 0, 0, 0], [0, 1, 0, 0],
                                             [0, 0, 1, 0], [0, 0, 0, 1], [0, 0, 0, -1], [0.5, 0.5, 0.5, 0.5], [-0.5, 0.5, -0.5, 0.5]])]
        q = [bits(f32(unbits(x) + r.choice([0.0, r.uniform(-1e-4, 1e-4)]))) for x in q]
    else:
        q = [bits(rf(-1, 1)) for _ in range(4)]
    write_bits(A_IN, q)
    image.call(UNIT_QUAT_TO_ANGLES, args=(A_IN, A_OUT))
    quat_angle_rows.append(q + image.rbits(A_OUT, 3))

# ---- Phys_CalcPreset: 21 preset dwords + 3 dims + surface type in, 21 preset dwords out
preset_rows = []
for i in range(CASES):
    surface = i % 64 if i < 512 else r.randrange(0, 64)
    preset = [r.getrandbits(32) for _ in range(21)]
    for field in (2, 3, 4):        # mass, bounce, friction: zero (both signs), NaN, ordinary
        preset[field] = r.choice([0, 0, 0x80000000, 0x7fc00000, bits(rf(0, 50)), bits(rf(-5, 5))])
    if r.random() < 0.3:
        preset = [0] * 21          # G_CreatePhysicsObject's memset preset
    kind = r.random()
    if kind < 0.5:
        dims = [rf(0, 200), rf(0, 200), rf(0, 200)]
    elif kind < 0.8:
        dims = [rf(0, 2000), rf(0, 4000), rf(0, 4000)]
    elif kind < 0.9:               # the clamp edges: mass * density around 1 and 1000
        d = r.choice([1.0, 1000.0]) / r.choice([0.15, 0.2, 0.25, 0.3, 0.5, 0.6, 1.0])
        dims = [f32(d / 3 + r.uniform(-0.01, 0.01)) for _ in range(3)]
    else:
        dims = [rf(-50, 50), rf(-50, 50), rf(-50, 50)]
    dims = [bits(x) for x in dims]
    write_bits(A_OUT, preset)
    write_bits(A_DIMS, dims)
    image.call(PHYS_CALC_PRESET, args=(A_OUT, A_DIMS, surface))
    preset_rows.append(preset + dims + [surface] + image.rbits(A_OUT, 21))

# ---- the clip map scene for CM_ModelBounds / CM_ModelSurfaceFlags
NUM_MODELS, NUM_NODES, NUM_BRUSHES = 24, 12, 16
models = image.alloc(NUM_MODELS * 0x4c, 4)
nodes = image.alloc(NUM_NODES * 20, 4)
brush_lists = image.alloc(NUM_NODES * 8 * 2, 4)
brushes = image.alloc(NUM_BRUSHES * 0x60, 4)
for b in range(NUM_BRUSHES):
    image.write(brushes + b * 0x60, bytes(r.getrandbits(8) for _ in range(0x60)))
counts = [0, 1, 3, -1, -0x8000, 7, 1, 2, 0, 5, 0x7fff, 1]
for n in range(NUM_NODES):
    node = nodes + n * 20
    image.write(node, bytes(r.getrandbits(8) for _ in range(20)))
    image.write(node + 2, struct.pack('<h', counts[n]))
    image.w32(node + 8, brush_lists + n * 16)
    image.write(brush_lists + n * 16, struct.pack('<8H', *[r.randrange(NUM_BRUSHES) for _ in range(8)]))
for m in range(NUM_MODELS):
    model = models + m * 0x4c
    image.write(model, bytes(r.getrandbits(8) for _ in range(0x4c)))
    box = [bits(rf(-4000, 4000)) for _ in range(6)]
    if m % 7 == 3:                 # quiet NaNs with payloads, infinities, -0: the x87 fld / fstp copy keeps them. (Signalling
        # NaNs are left out: unicorn's fld m32 does not quiet them as the hardware does, see GPhysPreset.cs X87CopyFloat.)
        box[r.randrange(6)] = r.choice([0x7fc00001, 0xffc12345, 0x7fc00000, 0x7f800000, 0xff800000, 0x80000000])
        box[r.randrange(6)] = 0x7fe00000
    write_bits(model, box)
    image.w32(model + 0x44, m % NUM_NODES)
image.w32(CM + 0x90, NUM_MODELS)
image.w32(CM + 0x94, models)
image.w32(CM + 0x24, nodes)
image.w32(CM + 0x44, brushes)
segments = [(models, image.rbits(models, NUM_MODELS * 0x4c // 4)), (nodes, image.rbits(nodes, NUM_NODES * 5)),
            (brush_lists, image.rbits(brush_lists, NUM_NODES * 4)), (brushes, image.rbits(brushes, NUM_BRUSHES * 0x18))]
bounds_rows, flags_rows = [], []
for m in range(NUM_MODELS):
    write_bits(A_IN, [0xdeadbeef] * 6)
    image.call(CM_MODEL_BOUNDS, args=(m, A_IN, A_IN + 12))
    bounds_rows.append([m] + image.rbits(A_IN, 6))
for handle in list(range(NUM_MODELS + 4)) + [0xffffffff, 0xffff8000, 0x7fff, 0x80000000]:
    flags_rows.append([handle, image.call(CM_MODEL_SURFACE_FLAGS, args=(handle,))])


def block(name, rows, per=8):
    values = [v for row in rows for v in row]
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/WeaponOracle/phys_math_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    f.write('    const uint PhysMathOracleClipMap = 0x%x;\n' % CM)
    f.write('    static readonly uint[] PhysMathOracleSegmentStarts = [%s];\n\n' % ', '.join('0x%x' % s for s, _ in segments))
    for index, (_, words) in enumerate(segments):
        f.write(block('PhysMathOracleSegment%d' % index, [words]) + '\n\n')
    f.write(block('PhysMathAnglesToQuatOracle', angle_rows, 7) + '\n\n')
    f.write(block('PhysMathQuatToAxisOracle', quat_axis_rows, 13) + '\n\n')
    f.write(block('PhysMathUnitQuatToAnglesOracle', quat_angle_rows, 7) + '\n\n')
    f.write(block('PhysMathCalcPresetOracle', preset_rows, 8) + '\n\n')
    f.write(block('PhysMathModelBoundsOracle', bounds_rows, 7) + '\n\n')
    f.write(block('PhysMathSurfaceFlagsOracle', flags_rows, 8) + '\n')
    f.write('}\n')
print('wrote', OUT, len(angle_rows), 'AnglesToQuat', len(quat_axis_rows), 'QuatToAxis', len(quat_angle_rows), 'UnitQuatToAngles',
      len(preset_rows), 'Phys_CalcPreset', len(bounds_rows), 'CM_ModelBounds', len(flags_rows), 'CM_ModelSurfaceFlags')
