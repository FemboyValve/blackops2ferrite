"""Rigid body creation / destruction / query oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python -I phys_body_oracle.py [out.g.cs]
Writes Source/BlackOps2CSharp/Server/GPhysBodyOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> <map> phys-body-oracle`).

The world: Phys_Init 005df320 whole, as phys_world_oracle.py runs it (dvar registrars, tlMemAlloc -> BUF 0x60000000, the
InterlockedExchange import and Phys_InitSoundAliases' CRT sprintf stubbed), the PHYS_IDENTITY initializers (00b4fae0,
00b4fca0, 00b4fe00), __sse2_available (043c7bc8) set as on any SSE2 machine (the _ftol2 arm), and the critical sections
(Sys_Enter / LeaveCriticalSection 00453100 / 00524a70: the Win32 imports) stubbed to a bare return. The three dvar handles the
body code reads (phys_gravity 02be2df8 FLOAT, phys_gravity_dir 02c02e18 vec3, phys_disableEntsAndDynEntsCollision 02be2c24 BOOL)
point at fake dvar_t records whose values every case sets.
Each case runs retail routines whole:
  kind 1 (create): the case's shapes made by the retail creators (gjk_aabb_t 0041a630, gjk_brush_t 004e9120 over synthetic
    brushes in the scratch zone region, gjk_cylinder_t 0064f6b0, gjk_obb_t 00415f00, create_polygon_cylinder_gjk_geom 00402170)
    with a create_gjk_geom_collision_visitor (vtable 00c339c4) and its epilog 004af9f0, then Phys_ObjCreateAxis 005cfbd0
    (position, quat, velocity, preset, &list, 1, id, owner, owner type) -- the whole creation chain; then the queries:
    Phys_ObjGetPosition 00642e90, Phys_ObjGetVelocities 00685130, Phys_ObjIsAsleep 00513ff0 and G_UpdatePhysicsPose 00837d40
    over a fake gentity (physObjId +0x308; r.currentOrigin +0x134, pos.trBase +0x18, r.currentAngles +0x140).
  kind 2 (destroy): Phys_ObjDestroy 00543820 of an earlier case's body (shared bodies: the refcount).
  kind 3 (asleep): the body's flags (+0xfc) and position z (+0x68) set, Phys_ObjIsAsleep.
Recorded per case: the result id, the world's counts (physGlob objects, rigid bodies, broad phase infos / groups, g_list_bpb,
the sweep and prune nodes), the unique id counter, the seven shape pool counts and the query results; at the end every dword
of the used buffer and physGlob.
Every routine is instruction-identical to its t6zm twin (build/t6-PHYS-BODY-20261011/twin_walk.log).
"""
import math, os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GPhysBodyOracle.g.cs')

BUF, BUF_SIZE = 0x60000000, 0x380000
SCRATCH, SCRATCH_MAX = 0x90000000, 0x100000
PHYS_INIT, IDENTITY_INITS = 0x5df320, (0xb4fae0, 0xb4fca0, 0xb4fe00)
REG_FLOAT, REG_VEC3, REG_BOOL, REG_INT, REG_ENUM = 0x5d2910, 0x5f3e40, 0x5cadf0, 0x6a1490, 0x4d84c0
TL_MEM_ALLOC, IAT_INTERLOCKED_EXCHANGE, SPRINTF = 0x9fe0b0, 0xb700e8, 0xa73d89
ENTER_CS, LEAVE_CS, SSE2_AVAILABLE = 0x453100, 0x524a70, 0x43c7bc8
DVAR_GRAVITY, DVAR_GRAVITY_DIR, DVAR_DISABLE = 0x2be2df8, 0x2c02e18, 0x2be2c24
CREATE_AABB, CREATE_BRUSH, CREATE_CYLINDER, CREATE_OBB, CREATE_POLYCYL, EPILOG = 0x41a630, 0x4e9120, 0x64f6b0, 0x415f00, 0x402170, 0x4af9f0
CREATE_AXIS, DESTROY, GET_POSITION, GET_VELOCITIES, IS_ASLEEP, UPDATE_POSE = 0x5cfbd0, 0x543820, 0x642e90, 0x685130, 0x513ff0, 0x837d40
VISITOR_VTABLE = 0xc339c4
PHYS_GLOB = 0xd67e58
UNIQUE_ID = 0x1051528
POOLS = [0x2c02f10, 0x2c02ec4, 0x2c02ec8, 0x2c02ebc, 0x2c02e50, 0x2c02f18, 0x2c02eb8]   # get_type 1..7
G_PHYSICS_SYSTEM, G_BPM, G_SAP = 0x3438500, 0x3438318, 0x343831c
CASE_WORDS, GEOM_WORDS, ROW_WORDS = 48, 20, 44


def build():
    image = T6mpImage()
    uc = image.uc
    uc.mem_map(BUF, BUF_SIZE)
    stub = image.alloc(16)
    image.write(stub, bytes.fromhex('8b4c24048b4424088701c20800'))   # InterlockedExchange
    image.w32(IAT_INTERLOCKED_EXCHANGE, stub)
    count = [0]

    def arg(i):
        return image.r32(uc.reg_read(UC_X86_REG_ESP) + 4 + 4 * i)

    def cstr(a):
        out = b''
        while True:
            c = image.read(a, 1)
            if c == b'\0':
                return out.decode('latin1')
            out += c
            a += 1

    def ret(value):
        sp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    def hook(address, body):
        uc.hook_add(UC_HOOK_CODE, lambda u, a, s, d: body(), begin=address, end=address)

    def reg():
        count[0] += 1
        ret(0x0d000000 + 0x60 * count[0])
    for address in (REG_FLOAT, REG_VEC3, REG_BOOL, REG_INT, REG_ENUM):
        hook(address, reg)

    def sprintf():
        fmt = cstr(arg(1))
        assert fmt == 'phy_impact_%s_%s', fmt
        text = (fmt % (cstr(arg(2)), cstr(arg(3)))).encode('latin1') + b'\0'
        image.write(arg(0), text)
        ret(len(text) - 1)
    hook(SPRINTF, sprintf)
    hook(TL_MEM_ALLOC, lambda: ret(BUF))
    for init in IDENTITY_INITS:
        image.call(init)
    image.call(PHYS_INIT)
    # Only now: Phys_Init's own critical sections are not called; the body code's are the Win32 imports.
    hook(ENTER_CS, lambda: ret(0))
    hook(LEAVE_CS, lambda: ret(0))
    image.w32(SSE2_AVAILABLE, 1)
    return image


image = build()
uc = image.uc
uc.mem_map(SCRATCH, SCRATCH_MAX)
r = random.Random(0x4e7a70)


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def fv(v):
    return b''.join(struct.pack('<f', x) for x in v)


# ---- fake dvars
DV_GRAVITY, DV_DIR, DV_DISABLE = image.alloc(0x60), image.alloc(0x60), image.alloc(0x60)
image.w32(DV_GRAVITY + 0x10, 2)
image.w32(DV_DIR + 0x10, 4)
image.w32(DV_DISABLE + 0x10, 1)
image.w32(DVAR_GRAVITY, DV_GRAVITY)
image.w32(DVAR_GRAVITY_DIR, DV_DIR)
image.w32(DVAR_DISABLE, DV_DISABLE)

# ---- the scratch zone region: synthetic brushes and their verts
scratch = bytearray()


def put(data, align=16):
    global scratch
    o = (len(scratch) + align - 1) & ~(align - 1)
    scratch += bytes(o - len(scratch)) + bytes(data)
    return SCRATCH + o


def rand_box(lo=-64, hi=64):
    a = [r.uniform(lo, hi) for _ in range(3)]
    b = [x + r.uniform(0.5, 40) for x in a]
    return a, b


def brush(numsides, numverts):
    mn, mx = rand_box()
    verts = put(fv([r.uniform(mn[k % 3], mx[k % 3]) for k in range(3 * max(numverts, 1))]), 4)
    b = bytearray(0x60)
    b[0:12] = fv(mn)
    b[12:16] = struct.pack('<i', r.choice([0x1, 0x2000000, 0x10000, 0x8001]))
    b[16:28] = fv(mx)
    b[0x1c:0x20] = struct.pack('<I', numsides)
    b[0x20:0x24] = struct.pack('<I', 0x0badf00d if numsides else 0)
    b[0x3c:0x40] = struct.pack('<I', r.getrandbits(32))
    b[0x54:0x58] = struct.pack('<I', numverts)
    b[0x58:0x5c] = struct.pack('<I', verts)
    return put(b)


BRUSHES = [brush(r.choice([0, 6, 8]), r.choice([0, 1, 2, 5, 8, 14, 30])) for _ in range(40)]
assert len(scratch) <= SCRATCH_MAX
image.write(SCRATCH, bytes(scratch))


def quat_axis(q):
    x, y, z, w = q
    n = math.sqrt(x * x + y * y + z * z + w * w) or 1.0
    x, y, z, w = x / n, y / n, z / n, w / n
    return [1 - 2 * (y * y + z * z), 2 * (x * y + w * z), 2 * (x * z - w * y),
            2 * (x * y - w * z), 1 - 2 * (x * x + z * z), 2 * (y * z + w * x),
            2 * (x * z + w * y), 2 * (y * z - w * x), 1 - 2 * (x * x + y * y)]


def rand_quat(unit=True):
    q = [r.gauss(0, 1) for _ in range(4)]
    if unit:
        n = math.sqrt(sum(c * c for c in q))
        q = [c / n for c in q]
    else:
        q = [c * r.uniform(0.2, 3) for c in q]
    return [f32(c) for c in q]


def rand_xform(scale=30):
    axis = quat_axis(rand_quat())
    if r.random() < 0.2:
        axis = [1, 0, 0, 0, 1, 0, 0, 0, 1]
    return [f32(v) for v in axis] + [f32(r.uniform(-scale, scale)) for _ in range(3)]


def rand_geom():
    """One shape spec (GEOM_WORDS): type, stype, then per type its words."""
    k = r.random()
    stype = r.randrange(0, 40)
    if k < 0.25:
        w = [1, stype] + [bits(r.uniform(-20, 20)) for _ in range(3)] + [bits(r.uniform(0.05, 25)) for _ in range(3)]
    elif k < 0.45:
        w = [2, stype, r.choice(BRUSHES)]
    elif k < 0.65:
        w = [5, stype, r.randrange(0, 3), bits(r.uniform(0.1, 30)), bits(r.uniform(0.1, 15))] + [bits(v) for v in rand_xform()]
    elif k < 0.85:
        w = [6, stype] + [bits(v) for v in rand_xform()] + [bits(r.uniform(0.1, 25)) for _ in range(3)]
    else:
        mn, mx = rand_box(-30, 30)
        w = [7, stype] + [bits(v) for v in mn] + [bits(v) for v in mx]
    return w + [0] * (GEOM_WORDS - len(w))


geoms_table = []
LIST = image.alloc(16)
VISITOR = image.alloc(16)
MAT = image.alloc(64)
V0, V1 = image.alloc(16), image.alloc(16)


def make_geom(w):
    t, stype = w[0], w[1]
    if t == 1:
        image.write(V0, struct.pack('<3I', *w[2:5]))
        image.write(V1, struct.pack('<3I', *w[5:8]))
        g = image.call(CREATE_AABB, args=(V0, V1, stype, VISITOR))
    elif t == 2:
        g = image.call(CREATE_BRUSH, args=(w[2], stype, VISITOR))
    elif t == 5:
        rows = w[5:17]
        image.write(MAT, struct.pack('<16I', *(rows[0:3] + [0] + rows[3:6] + [0] + rows[6:9] + [0] + rows[9:12] + [0])))
        g = image.call(CREATE_CYLINDER, args=(w[2], w[3], w[4], MAT, stype, VISITOR))
    elif t == 6:
        rows = w[2:14]
        image.write(MAT, struct.pack('<16I', *(rows[0:3] + [0] + rows[3:6] + [0] + rows[6:9] + [0] + rows[9:12] + [0])))
        image.write(V1, struct.pack('<3I', *w[14:17]))
        g = image.call(CREATE_OBB, args=(MAT, V1, stype, VISITOR))
    else:
        image.write(V0, struct.pack('<3I', *w[2:5]))
        image.write(V1, struct.pack('<3I', *w[5:8]))
        g = image.call(CREATE_POLYCYL, args=(V0, V1, stype, VISITOR))
    image.call(EPILOG, args=(g,), regs={'ecx': VISITOR})


GENT = image.alloc(0x400)
POS, QUAT, VEL, PRESET = image.alloc(16), image.alloc(16), image.alloc(16), image.alloc(0x60)
OUT_POS, OUT_QUAT, OUT_T, OUT_A = image.alloc(16), image.alloc(16), image.alloc(16), image.alloc(16)
cases, results, names, created = [], [], [], []


def counts():
    sysa, bpm, sap = image.r32(G_PHYSICS_SYSTEM), image.r32(G_BPM), image.r32(G_SAP)
    return [image.r32(PHYS_GLOB + 8), image.r32(sysa + 0x198), image.r32(bpm + 0x40), image.r32(bpm + 0x4c),
            image.r32(bpm + 0x74), image.r32(sap), image.r32(UNIQUE_ID)] + [image.r32(p) for p in POOLS]


def preset_words():
    mass = r.choice([r.uniform(0.001, 1), r.uniform(1, 1000), 0.0, -0.0, r.uniform(-5, -0.1), 5.0, 1000.0])
    w = [r.getrandbits(32), r.choice([0, 2, 6]), bits(mass), bits(r.uniform(0, 1)), bits(r.uniform(0, 2)),
         bits(r.uniform(0, 3)), bits(r.uniform(0, 3)), r.getrandbits(32), bits(r.uniform(0, 1)), bits(r.uniform(0, 300)),
         r.choice([0, 1, 7]), bits(r.uniform(0, 2))]
    w += [bits(r.choice([0.0, r.uniform(-8, 8)])) for _ in range(3)]
    w += [bits(r.uniform(-20, 0)) for _ in range(3)] + [bits(r.uniform(0, 20)) for _ in range(3)]
    return w


def create_case(name, n_geoms, ident, owner_type=1, pos=None, quat=None, vel=None, gravity=None, gdir=None, disable=0,
                sys_flags=0, dt=0.0, preset=None):
    start = len(geoms_table)
    for _ in range(n_geoms):
        geoms_table.append(rand_geom())
    image.w32(LIST, 0)
    image.w32(LIST + 4, 0)
    image.w32(VISITOR, VISITOR_VTABLE)
    image.w32(VISITOR + 4, LIST)
    for w in geoms_table[start:]:
        make_geom(w)
    pos = pos or [r.uniform(-2000, 2000), r.uniform(-2000, 2000), r.uniform(-500, 800)]
    quat = quat or rand_quat(r.random() < 0.8)
    vel = vel or ([0.0, 0.0, 0.0] if r.random() < 0.6 else [r.uniform(-900, 900) for _ in range(3)])
    gravity = r.choice([-800.0, -800.0, -400.0, 0.0, -1234.5]) if gravity is None else gravity
    gdir = gdir or r.choice([[0.0, 0.0, 1.0], [0.0, 0.0, 1.0], [0.3, -0.2, 0.9], [0.0, 0.0, -1.0]])
    preset = preset or preset_words()
    image.w32(DV_GRAVITY + 0x18, bits(gravity))
    image.write(DV_DIR + 0x18, fv(gdir))
    image.write(DV_DISABLE + 0x18, bytes([disable]))
    sysa = image.r32(G_PHYSICS_SYSTEM)
    image.w32(sysa, sys_flags)
    image.w32(sysa + 4, bits(dt))
    image.write(POS, fv(pos))
    image.write(QUAT, struct.pack('<4I', *[bits(c) for c in quat]))
    image.write(VEL, fv(vel))
    image.write(PRESET, struct.pack('<21I', *preset))
    ud = image.call(CREATE_AXIS, args=(POS, QUAT, VEL, PRESET, LIST, 1, ident, ident ^ 0x55, owner_type))
    row = [ud] + counts()
    if ud:
        image.call(GET_POSITION, args=(ud, OUT_POS, OUT_QUAT))
        row += image.rbits(OUT_POS, 3) + image.rbits(OUT_QUAT, 4)
        image.call(GET_VELOCITIES, args=(ud, OUT_T, OUT_A))
        row += image.rbits(OUT_T, 3) + image.rbits(OUT_A, 3)
        row.append(image.call(IS_ASLEEP, args=(ud,)) & 0xff)
        image.write(GENT, bytes(0x400))
        image.w32(GENT + 0x308, ud)
        image.call(UPDATE_POSE, regs={'eax': GENT})
        row += image.rbits(GENT + 0x134, 3) + image.rbits(GENT + 0x18, 3) + image.rbits(GENT + 0x140, 3)
    image.w32(sysa, 0)
    image.w32(sysa + 4, 0)
    case = [1, start, n_geoms, bits(gravity)] + [bits(v) for v in gdir] + [disable] + [bits(v) for v in pos] + \
        [bits(c) for c in quat] + [bits(v) for v in vel] + preset + [ident & 0xffffffff, (ident ^ 0x55) & 0xffffffff,
                                                                     owner_type, sys_flags, bits(dt)]
    assert len(case) == 44, len(case)
    cases.append(case + [0] * (CASE_WORDS - len(case)))
    assert len(row) <= ROW_WORDS
    results.append(row + [0] * (ROW_WORDS - len(row)))
    names.append(name)
    created.append((len(cases) - 1, ud))
    return len(cases) - 1


def destroy_case(index):
    ud = results[index][0]
    image.call(DESTROY, args=(ud,))
    cases.append([2, index] + [0] * (CASE_WORDS - 2))
    row = [ud] + counts()
    results.append(row + [0] * (ROW_WORDS - len(row)))
    names.append('Phys_ObjDestroy of case %d' % index)


def asleep_case(index, flags, z):
    ud = results[index][0]
    body = image.r32(ud)
    image.w32(body + 0xfc, flags)
    image.w32(body + 0x68, bits(z))
    asleep = image.call(IS_ASLEEP, args=(ud,)) & 0xff
    cases.append([3, index, flags, bits(z)] + [0] * (CASE_WORDS - 4))
    row = [ud] + counts() + [asleep]
    results.append(row + [0] * (ROW_WORDS - len(row)))
    names.append('Phys_ObjIsAsleep of case %d (flags %x, z %g)' % (index, flags, z))


# 1. one shape of each type, unit quats, the default dvars
for t in range(30):
    create_case('single shape %d' % t, 1, 100 + t)
# 2. groups (2..6 shapes), every owner type, the disable dvar
for t in range(60):
    create_case('group %d' % t, r.randrange(2, 7), 200 + t, owner_type=r.choice([1, 1, 2, 3, 4, 5]), disable=r.choice([0, 1]))
# 3. id -1 (no sharing), non-unit quats, odd gravities, the sub-step pose (physics_system m_flags & 1)
for t in range(25):
    create_case('id -1 %d' % t, r.randrange(1, 4), -1, quat=rand_quat(False), gravity=r.uniform(-2000, 2000),
                gdir=[r.uniform(-1, 1) for _ in range(3)], sys_flags=r.choice([0, 1, 1]), dt=r.uniform(0.001, 0.05))
# 4. a live id again: the shapes are dropped and the body shared (refcount)
for index in [1, 5, 31, 40, 41]:
    ident = cases[index][39]
    create_case('shared id %d' % ident, r.randrange(1, 4), ident)
# 5. asleep: flags 0x80 / 0x4 / others, z below -10000, NaN z
for index, flags, z in [(0, 0x80, 0.0), (2, 0x4, 0.0), (3, 0x20, 5.0), (4, 0, -20000.0), (6, 0, -10000.0), (7, 0, float('nan')),
                        (8, 0x100, -9999.0), (9, 0x84, 1e9)]:
    asleep_case(index, flags, z)
# 6. destroy: shared bodies twice (refcount), groups, singles, then create again into the freed slots
for index in [1, 1, 5, 31, 40, 41, 40, 41] + list(range(10, 30, 2)) + [i for i in range(32, 90, 3) if i not in (31, 40, 41)]:
    destroy_case(index)
for t in range(40):
    create_case('after destroy %d' % t, r.randrange(1, 6), 400 + t, owner_type=r.choice([1, 4, 2]), disable=r.choice([0, 1]))
# 7. degenerate inputs: zero / denormal / huge positions, zero quaternion components, -0
create_case('zero pose', 1, 500, pos=[0.0, -0.0, 0.0], quat=[0.0, 0.0, 0.0, 1.0], vel=[-0.0, 0.0, 0.0])
create_case('denormal pose', 2, 501, pos=[1e-40, -1e-39, 3e-41], quat=[1e-20, 0.0, 0.0, 1.0])
create_case('far pose', 3, 502, pos=[1e30, -1e30, -20000.0], quat=[0.0, 0.0, 0.70710677, 0.70710677])
create_case('gravity inf', 1, 503, gravity=float('inf'))
create_case('gravity huge', 1, 504, gravity=3e9)
for index in range(len(cases) - 5, len(cases)):
    destroy_case(index)

manager = image.r32(0x34382a8)
end = image.r32(manager + 8)
final = image.read(BUF, end - BUF)
final_rows = []
for o in range(0, len(final), 4):
    v = struct.unpack('<I', final[o:o + 4])[0]
    if v:
        final_rows.append([o, v])
glob = list(struct.unpack('<21I', image.read(PHYS_GLOB, 0x54)))


def block(name, values, per=8):
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


words = list(struct.unpack('<%dI' % (len(scratch) // 4), bytes(scratch) + bytes((-len(scratch)) % 4)))
with open(OUT, 'w', newline='\n') as out:
    out.write('// Generated by Tests/WeaponOracle/phys_body_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    out.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    out.write('    const uint PhysBodyOracleScratch = 0x%x;\n' % SCRATCH)
    out.write('    const int PhysBodyOracleCaseWords = %d, PhysBodyOracleGeomWords = %d, PhysBodyOracleRowWords = %d;\n' % (CASE_WORDS, GEOM_WORDS, ROW_WORDS))
    out.write('    const int PhysBodyOracleUsedFinal = 0x%x;\n\n' % (end - BUF))
    out.write('    static readonly string[] PhysBodyOracleNames =\n    [\n')
    for n in names:
        out.write('        "%s",\n' % n)
    out.write('    ];\n\n')
    out.write('    /// <summary>Per case: kind 1 create (first shape, shape count, phys_gravity, phys_gravity_dir, the disable bool,\n'
              '    /// position, quat, velocity, the 21 preset words, id, owner, owner type, physics_system m_flags, its sub delta_t);\n'
              '    /// kind 2 Phys_ObjDestroy of case k[1]; kind 3 IsAsleep of case k[1] with body flags k[2] and z k[3].</summary>\n')
    out.write(block('PhysBodyOracleCases', [v for c in cases for v in c], 16) + '\n\n')
    out.write('    /// <summary>Shapes: type (1 aabb, 2 brush, 5 cylinder, 6 obb, 7 polygon cylinder), stype, then per type: center, half\n'
              '    /// dims / the cbrush_t / axis, half height, radius, xform (12) / xform (12), dims / mins, maxs.</summary>\n')
    out.write(block('PhysBodyOracleGeoms', [v for g in geoms_table for v in g], 10) + '\n\n')
    out.write('    /// <summary>Per case: the id, physGlob objects, rigid bodies, broad phase infos / groups, g_list_bpb, sap nodes,\n'
              '    /// unique id, the 7 pool counts; create: position, quat, velocities (6), asleep, the gentity\'s r.currentOrigin, pos.trBase,\n'
              '    /// r.currentAngles; asleep: the result.</summary>\n')
    out.write(block('PhysBodyOracleResults', [v for row in results for v in row], 10) + '\n\n')
    out.write(block('PhysBodyOracleScratchWords', words, 8) + '\n\n')
    out.write('    /// <summary>The used buffer at the end: (offset, value) of each non-zero dword.</summary>\n')
    out.write(block('PhysBodyOracleFinal', [v for row in final_rows for v in row], 8) + '\n\n')
    out.write('    /// <summary>physGlob (0x54 bytes) at the end.</summary>\n')
    out.write(block('PhysBodyOracleGlob', glob, 7) + '\n')
    out.write('}\n')
print('wrote', OUT, len(cases), 'cases,', len(geoms_table), 'shapes,', len(words), 'scratch words,', len(final_rows),
      'final dwords (0x%x used)' % (end - BUF), 'objects', image.r32(PHYS_GLOB + 8))
