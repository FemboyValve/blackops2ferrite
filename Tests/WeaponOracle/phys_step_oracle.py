"""Physics stepping oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python -I phys_step_oracle.py [out.g.cs]
Writes Source/BlackOps2CSharp/Server/GPhysStepOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> <map> phys-step-oracle`).

The world as phys_body_oracle.py builds it: Phys_Init 005df320 whole (dvar registrars, tlMemAlloc -> BUF 0x60000000, the
InterlockedExchange import and Phys_InitSoundAliases' CRT sprintf stubbed), the PHYS_IDENTITY initializers, __sse2_available
set (the _ftol2 / libm SSE2 arms), the critical sections stubbed. Bodies are made by the retail shape creators and
Phys_ObjCreateAxis 005cfbd0 (the whole creation chain). The stepping runs retail whole: Phys_RunToTime 00551c90 -> auto
rigid bodies, UpdateRigidBody 006c3cd0 (Phys_AddCacheImpulses, the Nitrous loops, phys_frame_advance -> frame_advance ->
time_step -> collision_prolog, solver_priority_sort, generate_partitions_and_stuff, constraint_solver_process, the solver
job 00a150b0 -> execute_constraint_solver -> solve_constraints -> euler_integrate_velocity / add_vel / euler_integrate_pos
(make_rotate with the CRT sinf / cosf, phys_multiply_mat, orthonormalize with _CIsqrt) / update_stability, the transient
allocators on the world's slot pool), the snapshot grab 008e9de0 and the impact eligibility 0063a300, the hit queues,
Ragdoll_Update / XDoll_Update. Stubbed: the QueryPerformanceCounter wrapper 009fe200 (the proftimer), va 00539660 (a TLS
ring buffer), and the jq: the batch add's per-worker push 005001d0 is patched to call the job (00a150b0) inline, the wait
0052bc60 to return. The collision callback (physics_system +8 = 00480dd0) is cleared to 0 after Phys_Init: the port skips
it (PORT-OMITTED until PHYS-BROAD), so the oracle steps the same free-flight world (time_step tests it for null).
Dvars the stepping reads are fake dvar_t records (phys_gravity 02be2df8, phys_gravity_dir 02c02e18,
phys_disableEntsAndDynEntsCollision 02be2c24, phys_impact_distance_cutoff 02be2b30, dedicated 02562bc0); the local client's
clientUIActives[0].flags (011c7840) and cgArray (0113f18c, its refdef.vieworg at +0x4d8c4) are set per step.

Ops (OP_WORDS each): 1 create (as phys_body_oracle's create case), 2 Phys_ObjDestroy of op k, 3 Phys_RunToTime(time) with the
step's dvars / client state / gravityChange byte, 4 poke words into a body (rigid body + offset). Recorded after each op: the
op's id, physGlob's times, the XDoll accumulator, then per live body (create order) Phys_ObjGetPosition, Phys_ObjGetVelocities,
Phys_ObjIsAsleep, the user data flags, the rigid body flags; at the end every dword of the used buffer and physGlob.
Every routine is instruction-identical to its t6zm twin (build/t6-PHYS-STEP-20261011/twin_walk.log).
"""
import math, os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_EDX

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GPhysStepOracle.g.cs')

BUF, BUF_SIZE = 0x60000000, 0x380000
SCRATCH, SCRATCH_MAX = 0x90000000, 0x100000
PHYS_INIT, IDENTITY_INITS = 0x5df320, (0xb4fae0, 0xb4fca0, 0xb4fe00)
REG_FLOAT, REG_VEC3, REG_BOOL, REG_INT, REG_ENUM = 0x5d2910, 0x5f3e40, 0x5cadf0, 0x6a1490, 0x4d84c0
TL_MEM_ALLOC, IAT_INTERLOCKED_EXCHANGE, SPRINTF = 0x9fe0b0, 0xb700e8, 0xa73d89
ENTER_CS, LEAVE_CS, SSE2_AVAILABLE = 0x453100, 0x524a70, 0x43c7bc8
DVAR_GRAVITY, DVAR_GRAVITY_DIR, DVAR_DISABLE, DVAR_IMPACT_CUTOFF, DVAR_DEDICATED = 0x2be2df8, 0x2c02e18, 0x2be2c24, 0x2be2b30, 0x2562bc0
CREATE_AABB, CREATE_BRUSH, CREATE_CYLINDER, CREATE_OBB, CREATE_POLYCYL, EPILOG = 0x41a630, 0x4e9120, 0x64f6b0, 0x415f00, 0x402170, 0x4af9f0
CREATE_AXIS, DESTROY, GET_POSITION, GET_VELOCITIES, IS_ASLEEP = 0x5cfbd0, 0x543820, 0x642e90, 0x685130, 0x513ff0
RUN_TO_TIME, QPC_WRAPPER, VA, JQ_PUSH, JQ_WAIT, SOLVER_JOB = 0x551c90, 0x9fe200, 0x539660, 0x5001d0, 0x52bc60, 0xa150b0
GRAVITY_CHANGE, XDOLL_TIME, CLIENT_UI_ACTIVE, CG_ARRAY = 0x2c02e2a, 0x2c129c4, 0x11c7840, 0x113f18c
VISITOR_VTABLE = 0xc339c4
PHYS_GLOB = 0xd67e58
G_PHYSICS_SYSTEM = 0x3438500
OP_WORDS, GEOM_WORDS, BODY_WORDS, MAX_BODIES = 48, 20, 16, 14
ROW_WORDS = 6 + BODY_WORDS * MAX_BODIES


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

    def ret(value, edx=None):
        sp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
        if edx is not None:
            uc.reg_write(UC_X86_REG_EDX, edx)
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
    hook(ENTER_CS, lambda: ret(0))
    hook(LEAVE_CS, lambda: ret(0))
    hook(QPC_WRAPPER, lambda: ret(0, 0))
    hook(VA, lambda: ret(0))
    image.w32(SSE2_AVAILABLE, 1)
    # The jq: each worker push runs the job inline (mov eax,[esp+4]; push eax; call 00a150b0; add esp,4; ret); no wait.
    rel = SOLVER_JOB - (JQ_PUSH + 10)
    image.write(JQ_PUSH, bytes.fromhex('8b44240450e8') + struct.pack('<i', rel) + bytes.fromhex('83c404c3'))
    image.write(JQ_WAIT, b'\xc3')
    return image


image = build()
uc = image.uc
# Coverage of the arms the ops are meant to reach (printed at the end).
COVER = {0xa16ce0: 'max angular velocity clamp', 0xa16dfe: 'gyroscopic energy correction', 0xa12db0: 'orthonormalize',
         0xa13618: 'stable after 1 s', 0xa1360c: 'stable after 0.5 s with contacts', 0xa135b9: 'unstable (largest vel)',
         0x63a3c1: 'impact eligibility set', 0x63a3b6: 'impact eligibility cleared', 0x6c3d40: 'gravity change',
         0xa1356d: 'add_vel flag 0x80', 0xa18689: 'island stable (flag 8)', 0xa0dd85: 'frame advance count + 1',
         0xa189bd: 'solver step count + 1', 0xa0e391: 'transient slot pool lookup', 0xa0c702: 'island sort swap',
         0xa16e7b: 'translational drag below 0.9', 0xa16e83: 'translational drag clamped to 0.9'}
covered = dict.fromkeys(COVER, 0)
for _a in COVER:
    uc.hook_add(UC_HOOK_CODE, lambda u, a, s, d: covered.__setitem__(a, covered[a] + 1), begin=_a, end=_a)
uc.mem_map(SCRATCH, SCRATCH_MAX)
r = random.Random(0x551c90)
SYS = image.r32(G_PHYSICS_SYSTEM)
assert image.r32(SYS + 8) == 0x480dd0
image.w32(SYS + 8, 0)                     # the collision callback: PORT-OMITTED until PHYS-BROAD


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def fv(v):
    return b''.join(struct.pack('<f', x) for x in v)


# ---- fake dvars, the local client
DV_GRAVITY, DV_DIR, DV_DISABLE, DV_CUTOFF, DV_DEDICATED = (image.alloc(0x60) for _ in range(5))
image.w32(DV_GRAVITY + 0x10, 2)
image.w32(DV_DIR + 0x10, 4)
image.w32(DV_DISABLE + 0x10, 1)
image.w32(DV_CUTOFF + 0x10, 2)
image.w32(DV_DEDICATED + 0x10, 6)
image.w32(DVAR_GRAVITY, DV_GRAVITY)
image.w32(DVAR_GRAVITY_DIR, DV_DIR)
image.w32(DVAR_DISABLE, DV_DISABLE)
image.w32(DVAR_IMPACT_CUTOFF, DV_CUTOFF)
image.w32(DVAR_DEDICATED, DV_DEDICATED)
VIEWORG = image.alloc(16)
image.w32(CG_ARRAY, (VIEWORG - 0x4d8c4) & 0xffffffff)

# ---- the scratch zone region: synthetic brushes and their verts (as phys_body_oracle.py)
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


BRUSHES = [brush(r.choice([0, 6]), r.choice([1, 2, 5, 8, 14])) for _ in range(12)]
image.write(SCRATCH, bytes(scratch))


def quat_axis(q):
    x, y, z, w = q
    n = math.sqrt(x * x + y * y + z * z + w * w) or 1.0
    x, y, z, w = x / n, y / n, z / n, w / n
    return [1 - 2 * (y * y + z * z), 2 * (x * y + w * z), 2 * (x * z - w * y),
            2 * (x * y - w * z), 1 - 2 * (x * x + z * z), 2 * (y * z + w * x),
            2 * (x * z + w * y), 2 * (y * z - w * x), 1 - 2 * (x * x + y * y)]


def rand_quat():
    q = [r.gauss(0, 1) for _ in range(4)]
    n = math.sqrt(sum(c * c for c in q))
    return [f32(c / n) for c in q]


def rand_xform(scale=30):
    axis = quat_axis(rand_quat())
    return [f32(v) for v in axis] + [f32(r.uniform(-scale, scale)) for _ in range(3)]


def rand_geom():
    k = r.random()
    stype = r.randrange(0, 40)
    if k < 0.3:
        w = [1, stype] + [bits(r.uniform(-20, 20)) for _ in range(3)] + [bits(r.uniform(0.5, 25)) for _ in range(3)]
    elif k < 0.45:
        w = [2, stype, r.choice(BRUSHES)]
    elif k < 0.65:
        w = [5, stype, r.randrange(0, 3), bits(r.uniform(1, 30)), bits(r.uniform(1, 15))] + [bits(v) for v in rand_xform()]
    elif k < 0.85:
        w = [6, stype] + [bits(v) for v in rand_xform()] + [bits(r.uniform(1, 25)) for _ in range(3)]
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


POS, QUAT, VEL, PRESET = image.alloc(16), image.alloc(16), image.alloc(16), image.alloc(0x60)
OUT_POS, OUT_QUAT, OUT_T, OUT_A = image.alloc(16), image.alloc(16), image.alloc(16), image.alloc(16)
ops, results, names = [], [], []
live = []          # (op index, user data) in create order
state = {'gravity': -800.0, 'gdir': [0.0, 0.0, 1.0]}


def preset_words():
    mass = r.choice([r.uniform(1, 400), 5.0, 100.0, r.uniform(0.2, 1)])
    w = [r.getrandbits(32), r.choice([0, 2, 6]), bits(mass), bits(r.uniform(0, 1)), bits(r.uniform(0, 2)),
         bits(r.uniform(0, 3)), bits(r.uniform(0, 3)), r.getrandbits(32), bits(r.uniform(0, 1)), bits(r.uniform(0, 300)),
         r.choice([0, 1, 7]), bits(r.uniform(0, 2))]
    w += [bits(r.choice([0.0, r.uniform(-8, 8)])) for _ in range(3)]
    w += [bits(r.uniform(-20, 0)) for _ in range(3)] + [bits(r.uniform(0, 20)) for _ in range(3)]
    return w


def record(op_id):
    sysa = image.r32(G_PHYSICS_SYSTEM)
    row = [op_id, image.r32(PHYS_GLOB + 0x4c), image.r32(PHYS_GLOB + 0x50), image.r32(XDOLL_TIME), image.r32(PHYS_GLOB + 8),
           image.r32(sysa + 0x198)]
    for _, ud in live:
        image.call(GET_POSITION, args=(ud, OUT_POS, OUT_QUAT))
        b = image.rbits(OUT_POS, 3) + image.rbits(OUT_QUAT, 4)
        image.call(GET_VELOCITIES, args=(ud, OUT_T, OUT_A))
        b += image.rbits(OUT_T, 3) + image.rbits(OUT_A, 3)
        b.append(image.call(IS_ASLEEP, args=(ud,)) & 0xff)
        b.append(image.r32(ud + 0xe4))
        b.append(image.r32(image.r32(ud) + 0xfc))
        assert len(b) == BODY_WORDS
        row += b
    assert len(row) <= ROW_WORDS, len(row)
    results.append(row + [0] * (ROW_WORDS - len(row)))


def create(name, n_geoms, ident, pos=None, vel=None, preset=None, owner_type=1):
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
    quat = rand_quat()
    vel = vel or ([0.0, 0.0, 0.0] if r.random() < 0.5 else [r.uniform(-400, 400) for _ in range(3)])
    preset = preset or preset_words()
    image.w32(DV_GRAVITY + 0x18, bits(state['gravity']))
    image.write(DV_DIR + 0x18, fv(state['gdir']))
    image.write(DV_DISABLE + 0x18, bytes([0]))
    image.write(POS, fv(pos))
    image.write(QUAT, struct.pack('<4I', *[bits(c) for c in quat]))
    image.write(VEL, fv(vel))
    image.write(PRESET, struct.pack('<21I', *preset))
    ud = image.call(CREATE_AXIS, args=(POS, QUAT, VEL, PRESET, LIST, 1, ident, ident ^ 0x55, owner_type))
    assert ud
    op = [1, start, n_geoms, bits(state['gravity'])] + [bits(v) for v in state['gdir']] + [0] + [bits(v) for v in pos] + \
        [bits(c) for c in quat] + [bits(v) for v in vel] + preset + [ident & 0xffffffff, (ident ^ 0x55) & 0xffffffff, owner_type, 0, 0]
    assert len(op) == 44
    ops.append(op + [0] * (OP_WORDS - len(op)))
    names.append(name)
    live.append((len(ops) - 1, ud))
    record(len(ops) - 1)


def destroy(k):
    index, ud = live[k]
    image.call(DESTROY, args=(ud,))
    del live[k]
    ops.append([2, index] + [0] * (OP_WORDS - 2))
    names.append('Phys_ObjDestroy of op %d' % index)
    record(len(ops) - 1)


def run(time, gravity=None, gdir=None, change=0, cutoff=800.0, dedicated=0, active=1, vieworg=(0.0, 0.0, 0.0)):
    if gravity is not None:
        state['gravity'] = gravity
    if gdir is not None:
        state['gdir'] = gdir
    image.w32(DV_GRAVITY + 0x18, bits(state['gravity']))
    image.write(DV_DIR + 0x18, fv(state['gdir']))
    image.w32(DV_CUTOFF + 0x18, bits(cutoff))
    image.w32(DV_DEDICATED + 0x18, dedicated)
    image.w32(CLIENT_UI_ACTIVE, active)
    image.write(VIEWORG, fv(vieworg))
    image.write(GRAVITY_CHANGE, bytes([change]))
    image.call(RUN_TO_TIME, args=(time,))
    op = [3, time & 0xffffffff, bits(state['gravity'])] + [bits(v) for v in state['gdir']] + [change, bits(cutoff), dedicated, active] + \
        [bits(v) for v in vieworg]
    ops.append(op + [0] * (OP_WORDS - len(op)))
    names.append('Phys_RunToTime(%d)' % time)
    record(len(ops) - 1)


def poke(k, offset, values):
    index, ud = live[k]
    rb = image.r32(ud)
    image.write(rb + offset, struct.pack('<%dI' % len(values), *values))
    op = [4, index, offset, len(values)] + list(values)
    ops.append(op + [0] * (OP_WORDS - len(op)))
    names.append('poke op %d +%x' % (index, offset))
    record(len(ops) - 1)


T = [1000]


def step(ms, **kw):
    T[0] += ms
    run(T[0], **kw)


# 1. bodies of every shape, launched and at rest; frames of 16 / 17 / 33 / 50 ms, the clamp (0, 1, >= 100, backwards)
for t in range(6):
    create('body %d' % t, r.randrange(1, 4), 100 + t)
run(T[0])                                          # timeLastUpdate 0 -> 1000: clamp to 100
for ms in [16, 17, 33, 50, 0, 1, 2, 99, 100, 101, 250, -5, 16, 16, 16, 51, 49, 7, 16, 16]:
    step(ms)
# 2. spin: angular velocities (the gyroscopic term, the max angular velocity clamp, orthonormalize every 6 ticks), forces and
#    torques (scaled by 1 / delta), velocity pokes
for k in range(len(live)):
    poke(k, 0xa0, [bits(r.uniform(-20, 20)) for _ in range(3)])
poke(0, 0xa0, [bits(40.0), bits(-30.0), bits(25.0)])
poke(1, 0xd0, [bits(r.uniform(-5000, 5000)) for _ in range(3)] + [0] + [bits(r.uniform(-9000, 9000)) for _ in range(3)])
poke(2, 0x90, [bits(r.uniform(-900, 900)) for _ in range(3)])
for i in range(30):
    step(r.choice([16, 16, 17, 33, 50, 8]))
# 3. the impact eligibility (every 2 s): near / far views, an inactive client, a dedicated server
for i in range(40):
    index, ud = live[r.randrange(len(live))]
    rb = image.r32(ud)
    p = struct.unpack('<3f', image.read(rb + 0x60, 12))
    near = [p[0] + r.uniform(-200, 200), p[1] + r.uniform(-200, 200), p[2] + r.uniform(-200, 200)]
    far = [p[0] + 5000, p[1], p[2]]
    step(r.choice([50, 100, 33]), vieworg=r.choice([near, far]), active=r.choice([1, 1, 0]), dedicated=r.choice([0, 0, 0, 1]),
         cutoff=r.choice([800.0, 300.0, 50.0]))
# 4. gravity change (the flag, other gravities / directions), bodies created and destroyed between steps
step(16, gravity=-400.0, gdir=[0.3, -0.2, 0.9], change=1)
step(16)
create('late body', 2, 300)
step(33, gravity=-1234.5, gdir=[0.0, 0.0, 1.0], change=1)
destroy(1)
step(16)
create('late body 2', 1, 301)
create('late body 3', 3, 302)
destroy(0)
for i in range(30):
    step(r.choice([16, 17, 33, 50, 100]))
# 5. long free fall: stability after 1 s (flag 4), several bodies (island sort), a body far below (z < -10000)
for t in range(6):
    create('fall %d' % t, r.randrange(1, 3), 400 + t, pos=[r.uniform(-500, 500), r.uniform(-500, 500), r.uniform(0, 2000)])
poke(len(live) - 1, 0x60, [bits(0.0), bits(0.0), bits(-9990.0)])
for i in range(60):
    step(r.choice([16, 17, 33]))
# 6. the remaining arms: a minimum contact count of 0 (stable after 0.5 s), a velocity past add_vel's 1e10 energy (flag 0x80),
#    drags clamped to 0.9 (poked before the step; the snapshot grab rewrites them after it), the identity rotation (|w| < 1e-5)
while len(live) > 4:
    destroy(0)
create('min contacts 0', 1, 500)
poke(len(live) - 1, 0x110, [0])
create('too fast', 1, 501)
poke(len(live) - 1, 0x90, [bits(2.0e5), bits(-1.5e5), bits(3.0e4)])
create('drag clamp', 2, 502)
create('tiny spin', 1, 503)
poke(len(live) - 1, 0xa0, [bits(3e-6), bits(-2e-6), bits(1e-6)])
for i in range(45):
    if i % 3 == 0:
        poke(len(live) - 2, 0x11c, [bits(r.choice([50.0, 1000.0, 0.5])), bits(r.choice([90.0, 1e4, 0.2]))])
    step(r.choice([16, 17, 33]))
while live:
    destroy(len(live) - 1)
step(16)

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
    out.write('// Generated by Tests/WeaponOracle/phys_step_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    out.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    out.write('    const uint PhysStepOracleScratch = 0x%x;\n' % SCRATCH)
    out.write('    const int PhysStepOracleOpWords = %d, PhysStepOracleGeomWords = %d, PhysStepOracleRowWords = %d, PhysStepOracleBodyWords = %d;\n'
              % (OP_WORDS, GEOM_WORDS, ROW_WORDS, BODY_WORDS))
    out.write('    const int PhysStepOracleUsedFinal = 0x%x;\n\n' % (end - BUF))
    out.write('    static readonly string[] PhysStepOracleNames =\n    [\n')
    for n in names:
        out.write('        "%s",\n' % n)
    out.write('    ];\n\n')
    out.write('    /// <summary>Ops: 1 create (as phys-body-oracle\'s create case), 2 Phys_ObjDestroy of op k[1], 3 Phys_RunToTime(k[1]) with\n'
              '    /// phys_gravity k[2], phys_gravity_dir k[3..5], gravityChange k[6], phys_impact_distance_cutoff k[7], dedicated k[8], the\n'
              '    /// local client active k[9], cg vieworg k[10..12]; 4 poke k[3] words k[4..] at rigid body + k[2] of op k[1].</summary>\n')
    out.write(block('PhysStepOracleOps', [v for c in ops for v in c], 16) + '\n\n')
    out.write(block('PhysStepOracleGeoms', [v for g in geoms_table for v in g], 10) + '\n\n')
    out.write('    /// <summary>Per op: op, physGlob timeLastSnapshot / timeLastUpdate, the XDoll accumulator, objects, rigid bodies; per\n'
              '    /// live body: position, quat, velocities (6), asleep, user data flags, rigid body flags.</summary>\n')
    out.write(block('PhysStepOracleResults', [v for row in results for v in row], 10) + '\n\n')
    out.write(block('PhysStepOracleScratchWords', words, 8) + '\n\n')
    out.write(block('PhysStepOracleFinal', [v for row in final_rows for v in row], 8) + '\n\n')
    out.write(block('PhysStepOracleGlob', glob, 7) + '\n')
    out.write('}\n')
print('wrote', OUT, len(ops), 'ops,', len(geoms_table), 'shapes,', len(final_rows), 'final dwords (0x%x used)' % (end - BUF),
      'xdoll', image.r32(XDOLL_TIME))
for _a, _n in COVER.items():
    print('  %08x %-40s %d' % (_a, _n, covered[_a]))
