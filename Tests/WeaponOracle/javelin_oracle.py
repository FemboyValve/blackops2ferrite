"""Javelin missile steering oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python javelin_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Server/GMissileJavelinOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> mp_raid
missile-javelin-oracle`): JavelinSteering (00834000, ent = eax, weapDef = ecx) run whole on random missile / target /
owner states and dvar values. GetTargetPosition 00832b30, the climb exit 00833f60 / 00833a20, JavelinClimbOffset 00833af0,
JavelinRotateVelocity 00833df0, JavelinRotateDir 00833c10, QuatSlerp 0059b740, vectoangles / AnglesToAxis / AxisToQuat /
UnitQuatToForward and the CRT routines are the image's own; nothing is stubbed (the javelin makes no trace).
The x87 control word is _PC_53 (T6mpImage). The fsincos of AnglesToAxis is unicorn's x87 emulation.
The dvar pointers are named from their registration (0059621f..0059657b).
"""
import os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GMissileJavelinOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 240

image = T6mpImage()
LEVEL_TIME = 0x2367318
ENTITIES, ENTITY_SIZE = 0x21ef7c0, 0x31c
MISSILE, TARGET, OWNER, NONE = 200, 201, 202, 1023
JAVELIN_STEERING = 0x834000
# (name, dvar pointer, retail default) in the order the replay reads them
DVARS = [
    ('missileJavClimbHeightDirect', 0x2422380, 10000.0), ('missileJavClimbHeightTop', 0x2421f64, 15000.0),
    ('missileJavClimbAngleDirect', 0x242237c, 85.0), ('missileJavClimbAngleTop', 0x24223a0, 50.0),
    ('missileJavClimbCeilingDirect', 0x2422398, 0.0), ('missileJavClimbCeilingTop', 0x2421f80, 3000.0),
    ('missileJavTurnRateDirect', 0x2421f68, 60.0), ('missileJavTurnRateTop', 0x2422320, 100.0),
    ('missileJavAccelClimb', 0x2422334, 300.0), ('missileJavAccelDescend', 0x2421f94, 3000.0),
    ('missileJavSpeedLimitClimb', 0x24223b0, 1000.0), ('missileJavSpeedLimitDescend', 0x2421f5c, 6000.0),
    ('missileJavTurnDecel', 0x2421f84, 0.05), ('missileJavClimbToOwner', 0x2422364, 700.0),
]


def ent(n):
    return ENTITIES + n * ENTITY_SIZE


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def vec_bits(address):
    return list(struct.unpack('<3I', image.read(address, 12)))


dvar_storage = {}
for name, pointer, default in DVARS:
    dvar_storage[name] = image.fake_dvar(2, default)
    image.w32(pointer, dvar_storage[name])
weapon_def = image.alloc(0xa00)
r = random.Random(20261012)
# branch coverage: the slerp turn, the target-heading snap, the climb / descend acceleration, the climb offset's two arms
BRANCHES = {0x833d41: 'slerp', 0x833c97: 'snap', 0x833ed1: 'accel-climb', 0x833ebc: 'accel-descend', 0x833f07: 'speed-limit',
            0x833afc: 'offset-top', 0x833b14: 'offset-direct', 0x833fbb: 'climb-exit', 0x833fc3: 'radius-test'}
coverage = {name: 0 for name in BRANCHES.values()}
from unicorn import UC_HOOK_CODE
for address, name in BRANCHES.items():
    image.uc.hook_add(UC_HOOK_CODE, lambda uc, a, size, data, name=name: coverage.__setitem__(name, coverage[name] + 1),
                      begin=address, end=address)


def rf(lo, hi):
    return f32(r.uniform(lo, hi))


def rv(lo, hi):
    return [rf(lo, hi) for _ in range(3)]


def unit():
    while True:
        v = [r.uniform(-1, 1) for _ in range(3)]
        n = sum(x * x for x in v) ** 0.5
        if n > 0.1:
            return [f32(x / n) for x in v]


cases = []
for index in range(CASES):
    for n in (MISSILE, TARGET, OWNER, NONE):
        image.write(ent(n), bytes(ENTITY_SIZE))
    kind = index % 8
    stage = 0 if kind in (0, 1) else (1 if kind in (2, 3, 4, 5) else 2)
    direct = r.choice([0, 1])
    level_time = r.randrange(1000, 200000)
    ignition = r.choice([0, 250, 500, 1000])
    launch = level_time - (r.randrange(0, ignition) if kind == 0 and ignition else r.randrange(ignition, ignition + 2000))
    owner = r.choice([OWNER + 1, OWNER + 1, 0])
    weapon = r.randrange(1, 175)
    tr_type = r.choice([0, 1, 4])
    target_origin = rv(-3000, 3000)
    target_origin[2] = rf(-200, 600)
    missile_base = [target_origin[0] + rf(-4000, 4000), target_origin[1] + rf(-4000, 4000), rf(-300, 6000)]
    if kind == 5:   # nearly overhead: the climb angle and radius tests
        missile_base = [target_origin[0] + rf(-450, 450), target_origin[1] + rf(-450, 450), target_origin[2] + rf(2000, 16000)]
    if kind == 4:   # a top attack above the ceiling but far off: the radius test fails, the angle decides
        direct = 0
        missile_base = [target_origin[0] + rf(-12000, 12000), target_origin[1] + rf(-12000, 12000), target_origin[2] + rf(3100, 6000)]
    if kind == 3:   # a direct attack below the target: the climb offset's lean toward the owner (or ENTITYNUM_NONE's slot)
        direct = 1
        missile_base[2] = target_origin[2] - rf(10, 400)
        if index % 16 == 3:
            owner = 0
    speed = r.choice([0.0, rf(50, 400), rf(400, 2500), rf(900, 7000)])
    direction = unit()
    if kind in (6, 7) and r.random() < 0.6:   # already (nearly) heading at the target: the no-turn / slow-turn arms
        d = [target_origin[i] - missile_base[i] for i in range(3)]
        n = sum(x * x for x in d) ** 0.5 or 1.0
        spread = 1e-3 if kind == 7 else 0.08
        direction = [f32(x / n + r.uniform(-spread, spread)) for x in d]
    delta = [f32(x * speed) for x in direction]
    apos = [rf(-90, 90), rf(0, 360), rf(-45, 45)]
    origin = [f32(x + r.uniform(-5, 5)) for x in missile_base]
    offset = rv(-40, 40) if r.random() < 0.5 else [0.0, 0.0, 0.0]
    target_angles = [rf(-30, 30), rf(0, 360), rf(-10, 10)]
    target_base = [f32(x + r.uniform(-20, 20)) for x in target_origin]
    owner_base = [target_origin[0] + rf(-3000, 3000), target_origin[1] + rf(-3000, 3000), rf(0, 400)]
    dvars = [d[2] for d in DVARS]
    if r.random() < 0.35:   # within each dvar's registered domain
        for i in r.sample(range(len(dvars)), 5):
            name = DVARS[i][0]
            dvars[i] = rf(0, 1) if name == 'missileJavTurnDecel' else rf(0, 360) if 'Rate' in name or 'Angle' in name else rf(0, 16000)
    dvars = [f32(x) for x in dvars]
    m, t, o = ent(MISSILE), ent(TARGET), ent(owner - 1 if owner else NONE)
    image.w32(m, MISSILE)
    image.write(m + 0xc, bytes([tr_type]))
    image.wf(m + 0x18, *missile_base)
    image.wf(m + 0x24, *delta)
    image.wf(m + 0x3c, *apos)
    image.w32(m + 0x54, launch)
    image.w32(m + 0xe4, weapon)
    image.wf(m + 0x134, *origin)
    image.write(m + 0x14c, struct.pack('<H', owner))
    image.wf(m + 0x268, *offset)
    image.w32(m + 0x274, stage)
    image.w32(m + 0x278, direct)
    image.write(m + 0x28c, struct.pack('<H', TARGET + 1))
    image.wf(t + 0x18, *target_base)
    image.wf(t + 0x134, *target_origin)
    image.wf(t + 0x140, *target_angles)
    image.wf(o + 0x18, *owner_base)
    image.w32(LEVEL_TIME, level_time)
    image.w32(weapon_def + 0x778, ignition)
    for (name, pointer, default), value in zip(DVARS, dvars):
        image.wf(dvar_storage[name] + 0x18, value)
    image.call(JAVELIN_STEERING, regs={'eax': m, 'ecx': weapon_def})
    row = [level_time & 0xffffffff, launch & 0xffffffff, ignition, stage, direct, owner, weapon, tr_type]
    row += [bits(x) for x in missile_base + delta + apos + origin + offset + target_origin + target_angles + target_base + owner_base]
    row += [bits(x) for x in dvars]
    row += [image.read(m + 0xc, 1)[0]] + vec_bits(m + 0x18) + vec_bits(m + 0x24) + vec_bits(m + 0x3c) + [image.r32(m + 0x274)]
    cases.append(row)


def block(name, values, per):
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/WeaponOracle/javelin_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    f.write('    static readonly string[] JavelinOracleDvars = [%s];\n\n' % ', '.join('"%s"' % d[0] for d in DVARS))
    f.write('    const int JavelinOracleRow = %d;\n\n' % len(cases[0]))
    f.write(block('JavelinSteeringOracle', [v for row in cases for v in row], 8) + '\n')
    f.write('}\n')
n_in = 8 + 27 + len(DVARS)
changed = sum(1 for c in cases if c[n_in + 4:n_in + 7] != c[11:14])
turned = sum(1 for c in cases if c[n_in + 4:n_in + 7] != c[11:14] and c[3] != 0)
print('wrote', OUT, len(cases), 'javelin cases,', changed, 'with a new trDelta; stages in', sorted(set(c[3] for c in cases)),
      'out', sorted(set(c[-1] for c in cases)))
print('branches', coverage)
