"""Server glass predict-touch oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python glass_predict_oracle.py [out.g.cs] [helper-case-count] [predict-case-count]
Writes Source/BlackOps2CSharp/Server/GGlassPredictTouchOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> <map>
glass-predict-oracle`). Each routine runs whole from the image, nothing stubbed:
  * ExpandBoundsToWidth        00466c90(mins, maxs)
  * MatrixInverseOrthogonal43  004a93d0(source, destination)
  * GlassSv_PredictTouch       004a8520(ent): GlassSv_AreaGlasses 00473840, SV_EntityContact 004d8fc0 (the cylinder arms:
    svFlags 0x20 / 0x40), G_IsSpeciesDog 00426cf0, GlassSv_Touch 005853e0 (vehicle and dog arms; Vec3NormalizeTo 006d1f00,
    the glassDamageMultiplier read 005be6f0 of a NULL dvar, Scr_GlassSmash 00642630 without a callback), over a synthetic
    svGlasses (numGlasses 030e6c34, records 030e6c38) and Glass table at GLASS_BASE.
Every routine is instruction-identical to its t6zm twin (00547f00, 005333d0, 0061b1c0; build/t6-PHYS-GLASS-20261011).
Not covered here: a physics body (physObjId != 0: Phys_ObjGetVelocities 00685130 is the physics system, a trap in the port),
SV_EntityContact's clip-model / trigger_box arms (oracle-free here; ported and tested with GTouch.cs).
"""
import math, os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GGlassPredictTouchOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 400
PREDICT_CASES = int(sys.argv[3]) if len(sys.argv) > 3 else 320

EXPAND_BOUNDS, INVERSE_43, PREDICT_TOUCH = 0x466c90, 0x4a93d0, 0x4a8520
NUM_GLASSES, SV_GLASSES, LEVEL_TIME = 0x30e6c34, 0x30e6c38, 0x2367318
GLASS_DVAR, GLASS_SMASH = 0x30f1818, 0x24311fc
GLASS_BASE, GLASS_SIZE, NG = 0x7a400000, 0x8c, 8
RECORD = 0x2c

image = T6mpImage()
image.uc.mem_map(GLASS_BASE, 0x1000)
assert image.r32(GLASS_DVAR) == 0 and image.r32(GLASS_SMASH) == 0
r = random.Random(0x4a8520)
args = image.alloc(0x100)
ent = image.alloc(0x31c)
veh = image.alloc(0x2260)
actor = image.alloc(0x2720)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def wbits(address, values):
    image.write(address, struct.pack('<%dI' % len(values), *values))


SPECIAL = [0x00000000, 0x80000000, 0x7f800000, 0xff800000, 0x7fc00000, 0xffc12345, 0x00000001, 0x80400000, 0x7f7fffff]


def maybe_special(values, chance):
    if r.random() < chance:
        values[r.randrange(len(values))] = r.choice(SPECIAL)
    return values


# ---- ExpandBoundsToWidth: mins, maxs in; mins, maxs out
expand_rows = []
for i in range(CASES):
    lo = [rf(-500, 500) for _ in range(3)]
    size = [rf(0, 300) for _ in range(3)] if i % 5 else [rf(-50, 50) for _ in range(3)]
    if i % 7 == 1:
        size[1] = size[0]
    box = maybe_special([bits(lo[k]) for k in range(3)] + [bits(f32(lo[k] + size[k])) for k in range(3)], 0.15)
    wbits(args, box)
    image.call(EXPAND_BOUNDS, args=(args, args + 12))
    expand_rows.append(box + image.rbits(args, 6))

# ---- MatrixInverseOrthogonal43: 12 in, 12 out (no signalling NaN: unicorn's fld m32 does not quiet one)
inverse_rows = []
for i in range(CASES):
    m = [bits(rf(-1.5, 1.5)) for _ in range(9)] + [bits(rf(-4000, 4000)) for _ in range(3)]
    m = maybe_special(m, 0.2)
    wbits(args, m)
    wbits(args + 0x30, [0xdeadbeef] * 12)
    image.call(INVERSE_43, args=(args, args + 0x30))
    inverse_rows.append(m + image.rbits(args + 0x30, 12))


# ---- GlassSv_PredictTouch over a synthetic glass table
def unit(v):
    n = math.sqrt(sum(x * x for x in v))
    return [x / n for x in v]


def cross(a, b):
    return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]


def glass_frame():
    k = r.random()
    if k < 0.5:
        n = r.choice([[1, 0, 0], [-1, 0, 0], [0, 1, 0], [0, -1, 0]])
    elif k < 0.6:
        n = r.choice([[0, 0, 1], [0, 0, -1]])
    else:
        n = unit([r.uniform(-1, 1), r.uniform(-1, 1), r.uniform(-0.5, 0.5)])
    up = [0, 0, 1] if abs(n[2]) < 0.9 else [1, 0, 0]
    a0 = unit(cross(up, n))
    a1 = cross(n, a0)
    rows = [a0, a1, n]
    if r.random() < 0.1:   # not orthonormal: the routine does not care
        rows = [[r.uniform(-1.2, 1.2) for _ in range(3)] for _ in range(3)]
    return rows, n


predict_rows = []
for c in range(PREDICT_CASES):
    kind = r.choice([0, 0, 0, 1, 1, 1, 2, 3]) if c % 25 else 4
    # kind 0 vehicle, 1 dog actor (species 0 / 3), 2 actor of another species, 3 neither, 4 no glass (count 0)
    if kind in (0, 3, 4):
        eType = r.choice([0xc, 0xd, 0xe, 0xf, 0xc, 0xe, 6, 3])
    else:
        eType = r.choice([0x10, 0x11, 5, 6])
    svFlags = r.choice([0x20, 0x40, 0x60, 0x21, 0x44, 0xe0, 0x30])
    species = r.choice([0, 3]) if kind == 1 else r.choice([1, 2, 4, 5])
    origin = [rf(-600, 600), rf(-600, 600), rf(-100, 300)]
    half = rf(4, 64)
    height = rf(8, 96)
    mins = [-half, -half, rf(-20, 0)]
    maxs = [half, half, height]
    absmin = [f32(origin[k] + mins[k] - 1) for k in range(3)]
    absmax = [f32(origin[k] + maxs[k] + 1) for k in range(3)]
    if r.random() < 0.5:
        direction = unit([r.uniform(-1, 1), r.uniform(-1, 1), r.uniform(-0.6, 0.6)])
    else:
        direction = r.choice([[1, 0, 0], [-1, 0, 0], [0, 1, 0], [0, -1, 0], [0.7071, 0.7071, 0]])
    speed = r.choice([r.uniform(0, 120), r.uniform(80, 400), r.uniform(300, 1500)])
    velocity = [f32(speed * x) for x in direction]
    velocity = [bits(x) for x in velocity]
    if r.random() < 0.04:
        velocity = maybe_special(velocity, 1.0)
    source_origin = [rf(-600, 600) for _ in range(3)]
    level_time = r.randrange(0, 1 << 20)

    count = 0 if kind == 4 else (NG if c % 9 else r.randrange(1, NG))
    d = [f32(struct.unpack('<f', struct.pack('<I', v))[0] * 0.15) if not math.isnan(struct.unpack('<f', struct.pack('<I', v))[0]) else 0.0 for v in velocity]
    predicted = [origin[k] + (d[k] if math.isfinite(d[k]) else 0.0) for k in range(3)]
    order = list(range(NG))
    r.shuffle(order)
    glasses, records = [], []
    for g in range(NG):
        rows, n = glass_frame()
        center = [predicted[k] + r.gauss(0, half * 1.5 + 8) for k in range(3)]
        w, h, t = r.uniform(10, 100), r.uniform(10, 100), r.uniform(0.25, 4)
        corners = []
        for sx in (-1, 1):
            for sy in (-1, 1):
                for sz in (-1, 1):
                    corners.append([center[k] + sx * w * rows[0][k] + sy * h * rows[1][k] + sz * t * n[k] for k in range(3)])
        gmin = [f32(min(p[k] for p in corners)) for k in range(3)]
        gmax = [f32(max(p[k] for p in corners)) for k in range(3)]
        oo = [f32(center[k] + r.uniform(-w, w) * rows[0][k] + r.uniform(-h, h) * rows[1][k]) for k in range(3)]
        axis = [bits(f32(x)) for row in rows for x in row]
        glass = [order[g]] + [bits(x) for x in gmin + gmax] + axis + [bits(x) for x in oo] + [bits(rf(-600, 600)) for _ in range(3)]
        glasses.append(glass)
        state = (g << 4) | r.choice([0, 0, 0, 1, 2])
        health = r.choice([0.0, -1.0, 25.0, 100.0, 250.0, 1.0])
        records.append([state, r.getrandbits(32), bits(health)] + [r.getrandbits(32) for _ in range(6)])

    # the image's state
    image.w32(NUM_GLASSES, count)
    image.w32(LEVEL_TIME, level_time)
    for g in range(NG):
        a = GLASS_BASE + g * GLASS_SIZE
        image.write(a, b'\0' * GLASS_SIZE)
        gl = glasses[g]
        image.w32(a + 0x14, gl[0])
        wbits(a + 0x34, gl[1:7])
        wbits(a + 0x54, gl[7:19])
        wbits(a + 0x1c, gl[19:22])
        rec = SV_GLASSES + g * RECORD
        st = records[g]
        wbits(rec, [st[0], a, st[1], st[2], 0x3f800000] + st[3:9])
    image.write(ent, b'\0' * 0x31c)
    image.write(veh, b'\0' * 0x2260)
    image.write(actor, b'\0' * 0x2720)
    struct_fields = [(0xd8, '<H', eType), (0xfa, '<B', svFlags)]
    for off, fmt, v in struct_fields:
        image.write(ent + off, struct.pack(fmt, v))
    image.wf(ent + 0x100, *mins)
    image.wf(ent + 0x10c, *maxs)
    wbits(ent + 0x11c, [bits(x) for x in absmin])
    wbits(ent + 0x128, [bits(x) for x in absmax])
    image.wf(ent + 0x134, *origin)
    if kind in (0, 4):
        image.w32(ent + 0x168, veh)
        wbits(veh + 0x20c, velocity)
        image.wf(veh + 0x1b0, *source_origin)
    elif kind in (1, 2):
        image.w32(ent + 0x158, actor)
        image.w32(actor + 0xc, species)
        wbits(actor + 0x1b9c, velocity)
        image.wf(actor + 0x1b90, *source_origin)
    image.call(PREDICT_TOUCH, args=(ent,))
    out = []
    for g in range(NG):
        rec = image.rbits(SV_GLASSES + g * RECORD, 11)
        out += [rec[0], rec[2], rec[3]] + rec[5:11]
    ent_row = [kind, eType, svFlags, species, count, level_time] + [bits(f32(x)) for x in mins + maxs] + \
        [bits(x) for x in absmin + absmax] + [bits(x) for x in origin] + velocity + [bits(x) for x in source_origin]
    flat_glass = [v for gl in glasses for v in gl]
    flat_rec = [v for st in records for v in st]
    predict_rows.append(ent_row + flat_glass + flat_rec + out)

ENT_ROW = 6 + 6 + 6 + 3 + 3 + 3
GLASS_ROW = 22
RECORD_IN, RECORD_OUT = 9, 9
assert all(len(row) == ENT_ROW + NG * (GLASS_ROW + RECORD_IN + RECORD_OUT) for row in predict_rows)
touched = sum(1 for row in predict_rows if any(
    row[ENT_ROW + NG * (GLASS_ROW + RECORD_IN) + g * 9] != row[ENT_ROW + NG * GLASS_ROW + g * 9] or
    row[ENT_ROW + NG * (GLASS_ROW + RECORD_IN) + g * 9 + 2] != row[ENT_ROW + NG * GLASS_ROW + g * 9 + 2] for g in range(NG)))


def block(name, rows, per=8):
    values = [v for row in rows for v in row]
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/WeaponOracle/glass_predict_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    f.write('    const uint GlassPredictOracleGlassBase = 0x%x;\n' % GLASS_BASE)
    f.write('    const int GlassPredictOracleGlassSize = 0x%x, GlassPredictOracleGlasses = %d;\n' % (GLASS_SIZE, NG))
    f.write('    const int GlassPredictOracleEntRow = %d, GlassPredictOracleGlassRow = %d, GlassPredictOracleRecordRow = %d;\n'
            % (ENT_ROW, GLASS_ROW, RECORD_IN))
    f.write('    const int GlassPredictOracleTouchedCases = %d;\n\n' % touched)
    f.write(block('GlassExpandBoundsOracle', expand_rows, 12) + '\n\n')
    f.write(block('GlassInverseOrthogonal43Oracle', inverse_rows, 12) + '\n\n')
    f.write(block('GlassPredictTouchOracle', predict_rows, 12) + '\n')
    f.write('}\n')
print('wrote', OUT, len(expand_rows), 'ExpandBoundsToWidth', len(inverse_rows), 'MatrixInverseOrthogonal43',
      len(predict_rows), 'GlassSv_PredictTouch (%d with a touched glass)' % touched)
