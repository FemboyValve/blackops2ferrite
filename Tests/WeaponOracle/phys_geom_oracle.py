"""Persistent gjk geom oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python -I phys_geom_oracle.py [capture.json] [out.g.cs]
  capture.json: Tests/WeaponOracle/Fixtures/phys_geom_capture.json, written by
                `BlackOps2CSharpTests hud <install> mp_raid phys-geom-oracle` with T6_PHYS_GEOM_CAPTURE=<path>: real XModels
                (the care package crates, collmaps with brushes / boxes / OBBs / cylinders) and real brush models of
                mp_raid, relocated into the scratch region at SCRATCH (their pointers rewritten), cm header values per model.
Writes Source/BlackOps2CSharp/Server/GPhysGeomOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> <map> phys-geom-oracle`).

The world: Phys_Init 005df320 whole, as phys_world_oracle.py runs it (dvar registrars, tlMemAlloc -> BUF 0x60000000, the
InterlockedExchange import and Phys_InitSoundAliases' CRT sprintf stubbed). The scratch region (captured + synthetic zone
data) is mapped at SCRATCH; cm (02531d00) gets each case's header fields (numSubModels +0x90, cmodels +0x94, leafbrushNodes
+0x24, brushes +0x44); scr_const.script_brushmodel (024e5658) / glass (024e57d2) get SCR_BRUSHMODEL / SCR_GLASS; a fake
gentity lives on the heap and a fake server DObj at objBuf (025ef1b8) slot 1 through serverObjMap (025ee1b8).
Each case runs one retail routine whole with a fresh create_gjk_geom_collision_visitor (vtable 00c339c4, list {0, 0}):
  kind 1: create_gjk_geom 00401600(gent, &visitor, 0, mask, fallback) (G_CreatePhysicsObject's call: 0x280ec93, true);
  kind 2: the DObj arm 008e9d50 (EAX dobj, EDI &visitor; mask, fallback, contents);
  kind 3: destroy_gjk_geom 005c6930(&list of an earlier case).
Nothing else is stubbed: PMM_ALLOC, the shape creators, setup_gjk_polygon_cylinder (with its CRT cos static), the brush
walks, Com_GetServerDObj, XModelGetBounds run from the image. Recorded per case: the list (head, count), the unique id
counter (01051528) and the seven pool counts; at the end the whole used buffer (every non-zero dword; tlMemAlloc's buffer is
zero-filled here, as the port's is).
Every routine is instruction-identical to its t6zm twin (build/t6-PHYS-GEOM-20261011/twin_full.log).
"""
import json, os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

HERE = os.path.dirname(os.path.abspath(__file__))
CAPTURE = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, 'Fixtures', 'phys_geom_capture.json')
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GPhysGeomOracle.g.cs')

BUF, BUF_SIZE = 0x60000000, 0x380000
SCRATCH, SCRATCH_MAX = 0x90000000, 0x400000
PHYS_INIT, IDENTITY_INIT = 0x5df320, 0xb4fae0
REG_FLOAT, REG_VEC3, REG_BOOL, REG_INT, REG_ENUM = 0x5d2910, 0x5f3e40, 0x5cadf0, 0x6a1490, 0x4d84c0
TL_MEM_ALLOC, IAT_INTERLOCKED_EXCHANGE, SPRINTF = 0x9fe0b0, 0xb700e8, 0xa73d89
CREATE_GJK_GEOM, DOBJ_ARM, DESTROY = 0x401600, 0x8e9d50, 0x5c6930
VISITOR_VTABLE = 0xc339c4
CM = 0x2531d00
SCR_BRUSHMODEL_ADDR, SCR_GLASS_ADDR = 0x24e5658, 0x24e57d2
SCR_BRUSHMODEL, SCR_GLASS = 0x1234, 0x1235          # the suite writes its own scr_const values into the gent instead
SERVER_OBJ_MAP, OBJ_BUF = 0x25ee1b8, 0x25ef1b8
UNIQUE_ID = 0x1051528
POOLS = [0x2c02f10, 0x2c02ec4, 0x2c02ec8, 0x2c02ebc, 0x2c02e50, 0x2c02f18, 0x2c02eb8]   # get_type 1..7
GENT_NUMBER = 1010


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
    image.call(IDENTITY_INIT)
    image.call(PHYS_INIT)
    return image


image = build()
uc = image.uc
uc.mem_map(SCRATCH, SCRATCH_MAX)
image.write(SCR_BRUSHMODEL_ADDR, struct.pack('<H', SCR_BRUSHMODEL))
image.write(SCR_GLASS_ADDR, struct.pack('<H', SCR_GLASS))

# ---- the scratch region: the capture first, then the synthetic data
scratch = bytearray()
capture = {'segments': [], 'models': [], 'brushmodels': []}
if os.path.exists(CAPTURE):
    with open(CAPTURE) as f:
        capture = json.load(f)
    for address, text in capture['segments']:
        data = bytes.fromhex(text)
        o = address - SCRATCH
        if len(scratch) < o + len(data):
            scratch += bytes(o + len(data) - len(scratch))
        scratch[o:o + len(data)] = data


def put(data, align=16):
    global scratch
    o = (len(scratch) + align - 1) & ~(align - 1)
    scratch += bytes(o - len(scratch)) + bytes(data)
    return SCRATCH + o


def put_at(address, data):
    o = address - SCRATCH
    scratch[o:o + len(data)] = data


r = random.Random(0x401600)


def f(x):
    return struct.pack('<f', x)


def fv(v):
    return b''.join(f(x) for x in v)


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def brush_wrapper(mins, maxs, contents, numsides, sflags, numverts=0, verts=0):
    b = bytearray(0x60)
    b[0:12] = fv(mins)
    b[12:16] = struct.pack('<i', contents)
    b[16:28] = fv(maxs)
    b[0x1c:0x20] = struct.pack('<I', numsides)
    b[0x20:0x24] = struct.pack('<I', 0x0badf00d if numsides else 0)       # sides: not read by the creators
    b[0x3c:0x40] = struct.pack('<I', sflags)
    b[0x54:0x58] = struct.pack('<I', numverts)
    b[0x58:0x5c] = struct.pack('<I', verts)
    return put(b)


def rand_box(lo=-64, hi=64):
    a = [r.uniform(lo, hi) for _ in range(3)]
    b = [x + r.uniform(0.5, 40) for x in a]
    return a, b


def geom_info(brush=0, kind=1, orientation=None, offset=(0, 0, 0), half=(1, 1, 1)):
    g = bytearray(0x44)
    g[0:4] = struct.pack('<I', brush)
    g[4:8] = struct.pack('<i', kind)
    o = orientation or [0.0] * 9
    g[8:0x2c] = fv(o)
    g[0x2c:0x38] = fv(offset)
    g[0x38:0x44] = fv(half)
    return bytes(g)


def rand_rotation():
    import math
    a, b, c = (r.uniform(-math.pi, math.pi) for _ in range(3))
    ca, sa, cb, sb, cc, sc = math.cos(a), math.sin(a), math.cos(b), math.sin(b), math.cos(c), math.sin(c)
    return [ca * cb, sa * cb, -sb, ca * sb * sc - sa * cc, sa * sb * sc + ca * cc, cb * sc,
            ca * sb * cc + sa * sc, sa * sb * cc - ca * sc, cb * cc]


def xmodel(geoms, bounds, surf_flags=None, num_collmaps=1, list_null=False, list_contents=0x1):
    """A synthetic XModel (0xf8 bytes) with collSurfs[0].surfFlags, bounds and collmaps[0].geomList."""
    collsurfs = 0
    if surf_flags is not None:
        cs = bytearray(0x2c)
        cs[0x28:0x2c] = struct.pack('<I', surf_flags)
        collsurfs = put(cs)
    collmaps = 0
    if num_collmaps:
        lst = 0
        if not list_null:
            arr = put(b''.join(geoms)) if geoms else 0
            lst = put(struct.pack('<IIi', len(geoms), arr, list_contents))
        collmaps = put(struct.pack('<I', lst) + bytes(4 * (num_collmaps - 1)))
    m = bytearray(0xf8)
    m[0x98:0x9c] = struct.pack('<I', collsurfs)
    m[0xac:0xb8] = fv(bounds[0])
    m[0xb8:0xc4] = fv(bounds[1])
    m[0xdc] = num_collmaps
    m[0xe0:0xe4] = struct.pack('<I', collmaps)
    return put(m)


MASK = 0x280ec93
synthetic = []          # (name, model)


def mixed_model(n, mask_bits):
    geoms = []
    for _ in range(n):
        k = r.random()
        if k < 0.3:
            mn, mx = rand_box()
            contents = r.choice([mask_bits, 0x1, 0x10000, 0x4, 0x8000000, 0x2000000, 0x100])
            sides = r.choice([0, 0, 6, 8, 12])
            sflags = r.getrandbits(32)
            geoms.append(geom_info(brush=brush_wrapper(mn, mx, contents, sides, sflags, r.randrange(0, 40), 0x0c0ffee0 + r.randrange(0, 0x1000) * 4)))
        elif k < 0.55:
            geoms.append(geom_info(kind=1, orientation=[0.0] * 9 if r.random() < 0.5 else [r.uniform(-0.05, 0.05) for _ in range(9)],
                                   offset=[r.uniform(-30, 30) for _ in range(3)], half=[r.uniform(0.1, 20) for _ in range(3)]))
        elif k < 0.8:
            geoms.append(geom_info(kind=1, orientation=rand_rotation(), offset=[r.uniform(-30, 30) for _ in range(3)],
                                   half=[r.uniform(0.1, 20) for _ in range(3)]))
        else:
            geoms.append(geom_info(kind=r.choice([0, 2, 3]), orientation=rand_rotation(), offset=[r.uniform(-30, 30) for _ in range(3)],
                                   half=[r.uniform(0.1, 20) for _ in range(3)]))
    return geoms


for i in range(14):
    synthetic.append(('mixed %d' % i, xmodel(mixed_model(r.randrange(1, 9), MASK), rand_box(),
                                              surf_flags=r.choice([None, r.getrandbits(32), 0x00d00000, 0xfff00000]))))
# every brush masked out: the fallback; a box with an axis of zero size (the +-5 default); no collmaps; a null geom list
masked = [geom_info(brush=brush_wrapper(*rand_box(), 0x4, 6, 0x123)) for _ in range(3)]
synthetic.append(('masked out', xmodel(masked, rand_box(), surf_flags=0x01500000)))
synthetic.append(('flat bounds', xmodel([geom_info(brush=brush_wrapper(*rand_box(), 0x4, 0, 0))], ([-3, 4, 7], [3, 9, 7]))))
synthetic.append(('no collmaps', xmodel([], ([-10, -20, 0], [10, 20, 48]), surf_flags=0x00700000, num_collmaps=0)))
synthetic.append(('no collmaps, equal x', xmodel([], ([2, -20, 0], [2, 20, 48]), num_collmaps=0)))
synthetic.append(('null geom list', xmodel([], rand_box(), num_collmaps=1, list_null=True)))
synthetic.append(('empty geom list', xmodel([], ([-1.5, -2.5, -3.5], [4.25, 5.5, 6.75]), num_collmaps=1)))
synthetic.append(('NaN bounds', xmodel([], ([float('nan'), 0, 0], [1, 2, 3]), num_collmaps=0)))
synthetic.append(('inf bounds', xmodel([], ([float('-inf'), -1, -1], [float('inf'), 1, 1]), num_collmaps=0)))
# OBB min / max carried from geom to geom; a cylinder between two OBBs
carry = [geom_info(kind=1, orientation=rand_rotation(), offset=[5, 5, 5], half=[1, 2, 3]),
         geom_info(kind=2, orientation=rand_rotation(), offset=[-50, 0, 0], half=[4, 9, 1]),
         geom_info(kind=1, orientation=rand_rotation(), offset=[100, 100, 100], half=[0.5, 0.5, 0.5]),
         geom_info(kind=1, orientation=[0.0] * 9, offset=[1, 2, 3], half=[4, 5, 6]),
         geom_info(kind=1, orientation=rand_rotation(), offset=[-7, 0, 1], half=[2, 2, 2])]
synthetic.append(('carried OBB box', xmodel(carry, rand_box(), surf_flags=0x02a00000)))
# -0 and denormals through the x87 copies (quiet NaNs too; signalling NaNs are not unicorn's: the suite checks them)
odd = [geom_info(kind=1, orientation=[-0.0, 1e-39, 0.3, 0.2, -0.0, 0.9, 0.1, 0.1, 0.1], offset=[-0.0, 1e-40, float('nan')], half=[1e-38, -0.0, 2]),
       geom_info(kind=3, orientation=[1, 0, 0, 0, 1, 0, 0, 0, 1], offset=[float('inf'), -0.0, 3], half=[1e-41, float('nan'), 1])]
synthetic.append(('odd floats', xmodel(odd, rand_box())))


# ---- synthetic brush models: a leaf brush node tree over a brush array, a cmodel; each its own cm header
def brush_model(shape):
    """shape: list of node specs: ('leaf', [brush indices]) / ('split', first, second) / ('neg', first, second)."""
    brushes = []
    for i in range(12):
        mn, mx = rand_box()
        brushes.append(brush_wrapper(mn, mx, 0x4 if i % 3 == 2 else r.choice([MASK, 0x1, 0x80, 0x2000000]), r.choice([0, 6, 8]),
                                     r.getrandbits(32), r.randrange(0, 30), 0x0ddba110))
    # the brushes were placed contiguously (0x60 each, 16-aligned): the array starts at the first
    array = brushes[0]
    assert all(b == array + 0x60 * i for i, b in enumerate(brushes))
    nodes = bytearray()
    for spec in shape:
        n = bytearray(0x14)
        n[0] = r.randrange(0, 3)
        n[4:8] = struct.pack('<i', r.choice([MASK, 0, 0x4]))
        n[8:12] = f(r.uniform(-50, 50))
        if spec[0] == 'leaf':
            lst = put(b''.join(struct.pack('<H', i) for i in spec[1]), 2)
            n[2:4] = struct.pack('<h', len(spec[1]))
            n[8:12] = struct.pack('<I', lst)
        else:
            n[2:4] = struct.pack('<h', 0 if spec[0] == 'split' else -1)
            n[0x10:0x12] = struct.pack('<H', spec[1])
            n[0x12:0x14] = struct.pack('<H', spec[2])
        nodes += n
    node_base = put(nodes)
    leaf_node = 0
    cmodel = bytearray(0x4c)
    cmodel[0x20 + 0x24:0x20 + 0x28] = struct.pack('<i', leaf_node)
    cm_models = put(cmodel)
    return 1, cm_models, node_base, array        # numSubModels, cmodels (index 0), leafbrushNodes, brushes


brushmodels = []
for name, shape in [
    ('synthetic split', [('split', 1, 2), ('leaf', [0, 1, 2]), ('leaf', [3, 4, 5, 6])]),
    ('synthetic negative', [('neg', 2, 3), ('leaf', [7, 8]), ('leaf', [9]), ('split', 1, 2), ('leaf', [10]), ('leaf', [11, 0])]),
    ('synthetic chain', [('split', 1, 2), ('leaf', [1, 3]), ('split', 1, 2), ('leaf', [5, 7]), ('leaf', [9, 11])]),
    ('synthetic empty children', [('split', 0, 0)]),
]:
    num, models, nodes, brushes = brush_model(shape)
    brushmodels.append((name, 0, num, models, nodes, brushes))
for name, idx, num, models, nodes, brushes in capture['brushmodels']:
    brushmodels.append((name, idx, num, models, nodes, brushes))
models = [(name, addr) for addr, name in capture['models']] + synthetic

assert len(scratch) <= SCRATCH_MAX
image.write(SCRATCH, bytes(scratch))

# ---- the cases
GENT = image.alloc(0x400)
LISTS = image.alloc(0x10 * 512)
VISITOR = image.alloc(16)
FAKE_ACTOR = image.alloc(0x40)
image.w32(FAKE_ACTOR + 0xc, 1)
DOBJ = OBJ_BUF + 0x7c                       # serverObjMap value 1
image.write(SERVER_OBJ_MAP + 2 * GENT_NUMBER, struct.pack('<H', 1))
DOBJ_MODELS = image.alloc(16)
cases, results, names, list_addr = [], [], [], []


def set_cm(header):
    num, cmodels, nodes, brushes = header
    image.w32(CM + 0x90, num)
    image.w32(CM + 0x94, cmodels)
    image.w32(CM + 0x24, nodes)
    image.w32(CM + 0x44, brushes)


def set_dobj(model):
    image.w32(DOBJ_MODELS, model)
    image.write(DOBJ + 9, bytes([1 if model else 0]))
    image.w32(DOBJ + 0x78, DOBJ_MODELS)
    image.write(SERVER_OBJ_MAP + 2 * GENT_NUMBER, struct.pack('<H', 1 if model else 0))


def record(name, case):
    n = len(list_addr)
    lst = LISTS + 0x10 * n
    image.w32(lst, 0)
    image.w32(lst + 4, 0)
    image.w32(VISITOR, VISITOR_VTABLE)
    image.w32(VISITOR + 4, lst)
    list_addr.append(lst)
    return lst


def finish(name, case, lst):
    head, count = image.r32(lst), image.r32(lst + 4)
    row = [head, count, image.r32(UNIQUE_ID)] + [image.r32(p) for p in POOLS]
    cases.append(case + [0] * (16 - len(case)))
    results.append(row)
    names.append(name)


def gent_case(name, etype, contents, classname=0, index=0, bigdog=False, model=0, mins=(-15, -15, 0), maxs=(15, 15, 72),
              mask=MASK, fallback=1, header=(0, 0, 0, 0)):
    image.write(GENT, bytes(0x400))
    image.w32(GENT, GENT_NUMBER)
    image.write(GENT + 0xd8, struct.pack('<H', etype))
    image.write(GENT + 0xdc, struct.pack('<H', index))
    image.write(GENT + 0x100, fv(mins) + fv(maxs))
    image.w32(GENT + 0x118, contents)
    image.write(GENT + 0x176, struct.pack('<H', [0, SCR_BRUSHMODEL, SCR_GLASS][classname]))
    image.w32(GENT + 0x158, FAKE_ACTOR if bigdog else 0)
    set_dobj(model)
    set_cm(header)
    lst = record(name, None)
    image.call(CREATE_GJK_GEOM, args=(GENT, VISITOR, 0, mask, fallback))
    finish(name, [1, etype, contents & 0xffffffff, classname, index, int(bigdog), model, mask, fallback,
                  *[bits(x) for x in mins], *[bits(x) for x in maxs], len(brushmodel_headers)], lst)


brushmodel_headers = []


def dobj_case(name, model, mask, fallback, contents):
    set_dobj(model)
    lst = record(name, None)
    image.call(DOBJ_ARM, args=(mask, fallback, contents), regs={'eax': DOBJ if model else 0, 'edi': VISITOR})
    finish(name, [2, model, mask, fallback, contents & 0xffffffff], lst)


def destroy_case(index):
    lst = list_addr[index]
    image.call(DESTROY, args=(lst,))
    row = [image.r32(lst), image.r32(lst + 4), image.r32(UNIQUE_ID)] + [image.r32(p) for p in POOLS]
    cases.append([3, index] + [0] * 14)
    results.append(row)
    names.append('destroy_gjk_geom of case %d' % index)
    list_addr.append(lst)


def header_case(name, header, classname, index, contents):
    gent_case(name, 0, contents, classname=classname, index=index, header=header)
    brushmodel_headers.append(header)


# 1. the hull (eType 1 / 16, not a big dog): polygon cylinders
for mins, maxs in [((-15, -15, 0), (15, 15, 72)), ((-15, -15, 0), (15, 15, 50)), ((-1, -1, 0), (1, 1, 1)),
                   ((-40, -40, -10), (40, 40, 200)), ((0, 0, 0), (0, 0, 0)), ((5, -3, 2), (-4, 8, -9)),
                   ((-0.2, -0.2, 0.1), (0.3, 0.1, 2.9)), ((-15, -15, 0), (float('nan'), 15, 72))]:
    gent_case('hull eType 1 %s %s' % (mins, maxs), 1, r.choice([0x2000000, 0x2010000, 0x8001]), mins=mins, maxs=maxs)
gent_case('hull eType 16', 0x10, 0x2008, mins=(-18, -18, 0), maxs=(18, 18, 64))
# 2. the DObj arm through the gent (a big dog actor with a DObj, a script model with and without one)
gent_case('big dog actor', 0x10, 0x2008, bigdog=True, model=synthetic[0][1])
gent_case('script model, no DObj', 6, 0x1, model=0)
for name, model in models[:6]:
    gent_case('script model %s' % name, 6, r.choice([0x1, 0x2000001, 0x8000]), model=model)
# 3. the brush model arm (script_brushmodel, glass)
for k, (name, idx, num, cms, nodes, brushes) in enumerate(brushmodels):
    header_case('script_brushmodel %s' % name, (num, cms, nodes, brushes), 1, idx, 0x1)
    if k < 2:
        header_case('glass %s' % name, (num, cms, nodes, brushes), 2, idx, 0x1)
# 4. the DObj arm itself: every model, several masks / fallbacks / contents
for name, model in models:
    for mask, fallback in [(MASK, 1), (0x4, 1), (0x1, 0), (0xffffffff, 1)]:
        dobj_case('DObj %s mask %x fallback %d' % (name, mask, fallback), model, mask, fallback, r.getrandbits(32))
dobj_case('no DObj', 0, MASK, 1, 1)
# 5. destroy some lists (slot reuse by the next creates), then more creates
for index in range(0, len(list_addr), 3):
    if image.r32(list_addr[index] + 4):
        destroy_case(index)
for name, model in models[:8]:
    dobj_case('after destroy: %s' % name, model, MASK, 1, 0x1)
for k, (name, idx, num, cms, nodes, brushes) in enumerate(brushmodels[:3]):
    header_case('after destroy: brush model %s' % name, (num, cms, nodes, brushes), 1, idx, 0x1)

manager = image.r32(0x34382a8)
end = image.r32(manager + 8)
final = image.read(BUF, end - BUF)
final_rows = []
for o in range(0, len(final), 4):
    v = struct.unpack('<I', final[o:o + 4])[0]
    if v:
        final_rows.append([o, v])


def block(name, values, per=8):
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


words = list(struct.unpack('<%dI' % (len(scratch) // 4), bytes(scratch) + bytes((-len(scratch)) % 4)))
with open(OUT, 'w', newline='\n') as out:
    out.write('// Generated by Tests/WeaponOracle/phys_geom_oracle.py from t6mp.exe (unicorn) and Fixtures/phys_geom_capture.json; do not edit.\n')
    out.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    out.write('    const uint PhysGeomOracleScratch = 0x%x;\n' % SCRATCH)
    out.write('    const int PhysGeomOracleGent = %d;\n' % GENT_NUMBER)
    out.write('    const int PhysGeomOracleUsedFinal = 0x%x;\n\n' % (end - BUF))
    out.write('    static readonly string[] PhysGeomOracleNames =\n    [\n')
    for n in names:
        out.write('        "%s",\n' % n.replace('\\', '\\\\').replace('"', '\\"'))
    out.write('    ];\n\n')
    out.write('    /// <summary>Per case, 16 words: kind (1 create_gjk_geom over the gent: eType, contents, classname kind (1 script_brushmodel,\n'
              '    /// 2 glass), s.index, big dog, DObj model, mask, fallback, r.mins, r.maxs, cm header row; 2 the DObj arm: model, mask,\n'
              '    /// fallback, contents; 3 destroy_gjk_geom of an earlier case\'s list).</summary>\n')
    out.write(block('PhysGeomOracleCases', [v for c in cases for v in c], 16) + '\n\n')
    out.write('    /// <summary>Per case: the list head and count, g_gjk_unique_id_database, the seven pool counts (get_type 1..7).</summary>\n')
    out.write(block('PhysGeomOracleResults', [v for row in results for v in row], 10) + '\n\n')
    out.write('    /// <summary>cm header rows: numSubModels, cmodels, leafbrushNodes, brushes.</summary>\n')
    out.write(block('PhysGeomOracleHeaders', [v for h in brushmodel_headers for v in h], 4) + '\n\n')
    out.write(block('PhysGeomOracleScratchWords', words, 8) + '\n\n')
    out.write('    /// <summary>The used buffer after every case: (offset, value) of each non-zero dword.</summary>\n')
    out.write(block('PhysGeomOracleFinal', [v for row in final_rows for v in row], 8) + '\n')
    out.write('}\n')
print('wrote', OUT, len(cases), 'cases,', len(models), 'models,', len(brushmodels), 'brush models,', len(words), 'scratch words,',
      len(final_rows), 'final dwords (0x%x used)' % (end - BUF))
geoms = sum(row[1] for row, c in zip(results, cases) if c[0] != 3)
print('shapes created', geoms, 'unique id', image.r32(UNIQUE_ID), 'pools', [image.r32(p) for p in POOLS])
