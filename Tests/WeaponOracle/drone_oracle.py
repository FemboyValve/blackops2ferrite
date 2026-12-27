"""Drone missile steering oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python drone_oracle.py [out.g.cs] [case-count]
Writes Source/BlackOps2CSharp/Server/GMissileDroneOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> mp_raid
missile-drone-oracle`):
  * "acosf" / "atanf": input / output bit pairs of the CRT's __libm_sse2_acosf (00a75a0c) and __libm_sse2_atanf (00a77c8f),
    the branch edges plus random inputs (SseInverseTrig);
  * "drone": DroneSteering (008338d0, ent = eax, weapDef = ecx) run whole on random missile / target / owner states and dvar
    values: GetTargetPosition 00832b30, the climb test 00833820 / 00832f30, DroneClimbOffset 00833000, DroneRotateVelocity
    00833520, DroneRotateDir 00833120, QuatSlerp 0059b740, vectoangles / AnglesToAxis / AxisToQuat / vectoyaw and the CRT
    routines are the image's own. Only G_MissileTrace (004ac240) is replaced: it records its arguments and returns the
    case's canned results (normal, fraction, hitType, startsolid), so the replay can feed the same results to the port.
The x87 control word is _PC_53 (T6mpImage). The fsincos of AnglesToAxis is unicorn's x87 emulation.
"""
import os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_XMM0

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GMissileDroneOracle.g.cs')
CASES = int(sys.argv[2]) if len(sys.argv) > 2 else 240

image = T6mpImage()
u = image.uc
LEVEL_TIME = 0x2367318
ENTITIES, ENTITY_SIZE = 0x21ef7c0, 0x31c
MISSILE, TARGET, OWNER, NONE = 200, 201, 202, 1023
DRONE_STEERING, MISSILE_TRACE = 0x8338d0, 0x4ac240
# (name, dvar pointer, retail default) in the order the replay reads them
DVARS = [
    ('missileDroneTurnMaxRoll', 0x2421f40, 40.0), ('missileDroneClimbToOwner', 0x2421f44, 700.0),
    ('missileDroneAccelDescend', 0x2421f50, 900.0), ('missileDroneTurnRateDecent', 0x2421f54, 45.0),
    ('missileDroneTurnMaxRollChange', 0x2421f58, 3.0), ('missileDroneTurnDecel', 0x2421f60, 0.02),
    ('missileDroneTurnRateAscent', 0x2421f6c, 25.0), ('missileDroneTurnRateAvoidance', 0x2421f70, 100.0),
    ('missileDroneClimbMaxDist', 0x2421f7c, 400.0), ('missileDroneClimbAngleDirect', 0x2421f88, 90.0),
    ('missileDroneflattenRollRatio', 0x2421f8c, 0.85), ('missileDroneSpeedLimitDescend', 0x2422324, 2000.0),
    ('missileDroneDistanceAvoidance', 0x242232c, 800.0), ('missileDroneClimbCeilingTop', 0x2422338, 3000.0),
    ('missileDroneClimbHeightTop', 0x242233c, 15000.0), ('missileDroneSpeedLimitClimb', 0x2422344, 300.0),
    ('missileDroneTurnRateSmallAdjustments', 0x2422358, 0.9), ('missileDroneAccelClimb', 0x2422360, 1.0),
    ('missileDroneClimbCeilingDirect', 0x2422378, 0.0), ('missileDroneTurnMaxRate', 0x242238c, 300.0),
    ('missileDroneDistanceAvoidanceSec', 0x24223b4, 2.0), ('missileDroneClimbAngleTop', 0x24223bc, 50.0),
    ('missileDroneSpeedMin', 0x24223c0, 100.0), ('missileDroneDistSqTargetAvoidanceDisabled', 0x24223c4, 640000.0),
    ('missileDroneClimbHeightDirect', 0x24223cc, 0.0),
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
trace_state = {'results': [], 'calls': []}


def hook(uc, address, size, data):
    if address != MISSILE_TRACE:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    out, start, end, passent, mask, weapon = [image.r32(sp + 4 + 4 * i) for i in range(6)]
    trace_state['calls'].append(vec_bits(start) + vec_bits(end) + [passent, mask, weapon])
    normal, fraction, hit_type, start_solid = trace_state['results'][min(len(trace_state['calls']), 2) - 1]
    image.write(out, bytes(0x40))
    image.wf(out, *normal)
    image.wf(out + 0x10, fraction)
    image.w32(out + 0x1c, hit_type)
    image.write(out + 0x2b, bytes([start_solid]))
    uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)


u.hook_add(UC_HOOK_CODE, hook, begin=MISSILE_TRACE, end=MISSILE_TRACE)
r = random.Random(20261011)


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


def libm_rows(function, edges, count):
    rows = []
    inputs = [e + d for e in edges for d in (-1, 0, 1)]
    inputs += [r.getrandbits(32) for _ in range(count // 2)]
    inputs += [r.randrange(0x30000000, 0x3f800001) | r.choice([0, 0x80000000]) for _ in range(count // 2)]
    for x in inputs:
        x &= 0xffffffff
        u.reg_write(UC_X86_REG_XMM0, x)
        image.call(function)
        rows.append((x, u.reg_read(UC_X86_REG_XMM0) & 0xffffffff))
    return rows


acos_rows = libm_rows(0xa75a0c, [0, 0x80000000, 0x3f800000, 0xbf800000, 0x7f800000, 0x7fc00000, 0x3d800000, 0xbd800000,
                                 0x3f5db3d7, 0xbf5db3d7, 0x3f7e0000, 0xbf7e0000, 0x37800000, 0xb7800000, 0x3f733333], 2400)
atan_rows = libm_rows(0xa77c8f, [0, 0x80000000, 0x7f800000, 0xff800000, 0x7fc00000, 0x3d000000, 0xbd000000, 0x1f800000,
                                 0x5f800000, 0xdf800000, 0x5ff80000, 0x42800000, 0xc2800000, 0x3f800000], 2400)

cases = []
for index in range(CASES):
    # entity memory starts clean for every case
    for n in (MISSILE, TARGET, OWNER, NONE):
        image.write(ent(n), bytes(ENTITY_SIZE))
    kind = index % 8
    stage = 0 if kind in (0, 1) else (1 if kind in (2, 3, 4, 5) else 2)
    direct = r.choice([0, 1])
    level_time = r.randrange(1000, 200000)
    ignition = r.choice([0, 250, 500, 1000])
    launch = level_time - (r.randrange(0, ignition) if kind == 0 and ignition else r.randrange(ignition, ignition + 2000))
    owner = r.choice([OWNER + 1, OWNER + 1, 0])
    clipmask = r.choice([0x2806891, 0x2806831, 0x0280e833])
    weapon = r.randrange(1, 175)
    tr_type = r.choice([0, 1, 4])
    target_origin = rv(-3000, 3000)
    target_origin[2] = rf(-200, 600)
    missile_base = [target_origin[0] + rf(-4000, 4000), target_origin[1] + rf(-4000, 4000), rf(-300, 6000)]
    if kind == 5:   # nearly overhead: the climb angle and distance tests
        missile_base = [target_origin[0] + rf(-300, 300), target_origin[1] + rf(-300, 300), target_origin[2] + rf(2000, 16000)]
    if kind == 4:   # a top attack above the ceiling but far off: the climb's distance test
        direct = 0
        missile_base = [target_origin[0] + rf(-12000, 12000), target_origin[1] + rf(-12000, 12000), target_origin[2] + rf(3100, 6000)]
    if kind == 3:   # a direct attack below the target: DroneClimbOffset's lean toward the owner (or ENTITYNUM_NONE's slot)
        direct = 1
        missile_base[2] = target_origin[2] - rf(10, 400)
        if index % 16 == 3:
            owner = 0
    speed = r.choice([0.0, rf(50, 400), rf(400, 2500)])
    direction = unit()
    if kind == 7:   # already heading at the target: the small-turn arm
        d = [target_origin[i] - missile_base[i] for i in range(3)]
        n = sum(x * x for x in d) ** 0.5 or 1.0
        direction = [f32(x / n + r.uniform(-1e-3, 1e-3)) for x in d]
    delta = [f32(x * speed) for x in direction]
    roll = rf(-45, 45)
    apos = [rf(-90, 90), rf(0, 360), roll]
    origin = [f32(x + r.uniform(-5, 5)) for x in missile_base]
    offset = rv(-40, 40) if r.random() < 0.5 else [0.0, 0.0, 0.0]
    target_angles = [rf(-30, 30), rf(0, 360), rf(-10, 10)]
    target_base = [f32(x + r.uniform(-20, 20)) for x in target_origin]
    owner_base = [target_origin[0] + rf(-3000, 3000), target_origin[1] + rf(-3000, 3000), rf(0, 400)]
    dvars = [d[2] for d in DVARS]
    if r.random() < 0.35:
        for i in r.sample(range(len(dvars)), 6):
            name = DVARS[i][0]
            dvars[i] = rf(0, 1) if name in ('missileDroneTurnRateSmallAdjustments', 'missileDroneflattenRollRatio', 'missileDroneTurnDecel') \
                else rf(0, 360) if name in ('missileDroneTurnMaxRoll', 'missileDroneTurnMaxRollChange', 'missileDroneTurnMaxRate')                 else (rf(0, 3000) if 'Dist' not in name else rf(0, 1e6))      # within each dvar's registered domain
    if kind == 6:
        dvars[[d[0] for d in DVARS].index('missileDroneDistSqTargetAvoidanceDisabled')] = 0.0
    dvars = [f32(x) for x in dvars]
    results = []
    for _ in range(2):
        choice = r.random()
        if choice < 0.35:
            results.append(([0.0, 0.0, 0.0], 1.0, 0, 0))
        elif choice < 0.70:
            results.append((unit(), rf(0, 1), r.choice([0, 1, 2, 3]), 0))
        elif choice < 0.88:
            results.append((unit(), rf(0, 1), 4, 0))
        else:
            results.append((unit(), 0.0, 0, 1))
    # the image's memory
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
    image.w32(m + 0x198, clipmask)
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
    trace_state['results'] = results
    trace_state['calls'] = []
    image.call(DRONE_STEERING, regs={'eax': m, 'ecx': weapon_def})
    calls = trace_state['calls']
    assert len(calls) <= 2
    row = [level_time & 0xffffffff, launch & 0xffffffff, ignition, stage, direct, owner, clipmask, weapon, tr_type]
    row += [bits(x) for x in missile_base + delta + apos + origin + offset + target_origin + target_angles + target_base + owner_base]
    row += [bits(x) for x in dvars]
    for normal, fraction, hit_type, start_solid in results:
        row += [bits(x) for x in normal] + [bits(fraction), hit_type, start_solid]
    row += [image.read(m + 0xc, 1)[0]] + vec_bits(m + 0x18) + vec_bits(m + 0x24) + vec_bits(m + 0x3c) + [image.r32(m + 0x274)]
    row += [len(calls)]
    for i in range(2):
        row += calls[i] if i < len(calls) else [0] * 9
    cases.append(row)


def block(name, values, per):
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/WeaponOracle/drone_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    f.write('    static readonly string[] DroneOracleDvars = [%s];\n\n' % ', '.join('"%s"' % d[0] for d in DVARS))
    f.write('    const int DroneOracleRow = %d;\n\n' % len(cases[0]))
    f.write(block('DroneAcosfOracle', [v for row in acos_rows for v in row], 8) + '\n\n')
    f.write(block('DroneAtanfOracle', [v for row in atan_rows for v in row], 8) + '\n\n')
    f.write(block('DroneSteeringOracle', [v for row in cases for v in row], 8) + '\n')
    f.write('}\n')
traced = sum(1 for c in cases if c[-19] > 0)
print('wrote', OUT, len(acos_rows), 'acosf', len(atan_rows), 'atanf', len(cases), 'drone cases,', traced, 'with traces,',
      'stages out', sorted(set(c[-20] for c in cases)))
