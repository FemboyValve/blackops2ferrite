"""Z-10a: retail t6zm routines behind CG_ClipMoveToEntity (007e4410) and the aim target bounds, run alone in unicorn.

  * CM_TransformedBoxTrace 005035b0 (zero box, the temp brush model handle 0x4000) with AnglesToAxis 00429360 and
    CM_TransformedBoxTraceRotated 005d2ca0 unchanged. Its one callee CM_Trace 00515250 is the only hook: it records the
    local segment / box / model / mask it receives and writes a chosen fraction and normal into results, so the rows hold
    what the transform hands the collision-map trace and what it does with the normal afterwards.
  * RadiusFromBounds 00498950 (x87 result, stored to float as AimTarget_IsTargetValid 007921dd does).
  * CG_GetEntityBModelBounds 0045f080 with absMins / absMaxs (the non-brush solid encodings, generic and vehicle
    0xc..0xf, and phys_calc_world_aabb 00690a10 under the pose), as CG_LinkEntity 0046cc79 calls it.
Never the game: scratch centity / trace buffers only. Output: Data/clip_entity_bounds.json.
"""
import hashlib, json, math, os, random, struct
from pathlib import Path

os.environ.setdefault('T6MP_EXE', r'E:\GudStuff\t6zm.exe')
from t6mp_image import T6mpImage, T6MP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP

f = lambda v: struct.unpack('<f', struct.pack('<f', v))[0]
bits = lambda v: struct.unpack('<I', struct.pack('<f', v))[0]
NAN = struct.unpack('<f', struct.pack('<I', 0x7fc00000))[0]
rng = random.Random(0x7e4410)
t = T6mpImage()

# ---- CM_TransformedBoxTrace with the CM_Trace callee recorded ----
captured = {}
reply = {}
def cm_trace(uc, address, size, _):
    esp = t.uc.reg_read(UC_X86_REG_ESP)
    ret, results, start, end, mins, maxs, model, mask, context = struct.unpack('<9I', t.read(esp, 36))
    captured.update(start=t.rbits(start, 3), end=t.rbits(end, 3), mins=t.rbits(mins, 3), maxs=t.rbits(maxs, 3),
                    model=model, mask=mask, priorFraction=t.rbits(results + 0x10)[0])
    if reply:
        t.wf(results + 0x10, reply['fraction'])
        t.wf(results, *reply['normal'])
    t.uc.reg_write(UC_X86_REG_EIP, ret)
    t.uc.reg_write(UC_X86_REG_ESP, esp + 4)
t.uc.hook_add(UC_HOOK_CODE, cm_trace, begin=0x515250, end=0x515250)

results = t.alloc(0x40); vstart = t.alloc(12); vend = t.alloc(12); zero = t.alloc(12); origin = t.alloc(12); angles = t.alloc(12)
transforms = []
def angle(): return f(rng.choice([0.0, 90.0, 180.0, -90.0, 270.0, rng.uniform(-360, 360), rng.uniform(-180, 180)]))
for index in range(160):
    p0 = [f(rng.uniform(-2000, 2000)) for _ in range(3)]
    p1 = [f(p0[k] + rng.uniform(-400, 400)) for k in range(3)]
    o = [f(rng.uniform(-2000, 2000)) for _ in range(3)]
    if index < 12: a = [0.0, 0.0, 0.0]
    elif index < 20: a = [0.0, angle(), 0.0]
    elif index < 24: a = [[NAN, 0.0, 0.0], [0.0, -0.0, 0.0], [0.0, 0.0, 1e-30], [-0.0, -0.0, -0.0]][index - 20]
    else: a = [angle(), angle(), angle()]
    prior = f(rng.choice([1.0, rng.uniform(0.2, 1.0)]))
    nearer = rng.random() < 0.7
    newFraction = f(prior * rng.uniform(0.0, 0.999)) if nearer else f(rng.choice([prior, min(1.0, prior * 1.5)]))
    n = [rng.uniform(-1, 1) for _ in range(3)]; length = math.sqrt(sum(v * v for v in n)) or 1.0
    normal = [f(v / length) for v in n]
    t.write(results, bytes(0x40)); t.wf(results + 0x10, prior); t.wf(results, 0.0, 0.0, 1.0)
    t.wf(vstart, *p0); t.wf(vend, *p1); t.wf(zero, 0, 0, 0); t.wf(origin, *o); t.wf(angles, *a)
    captured.clear(); reply.clear(); reply.update(fraction=newFraction, normal=normal)
    t.call(0x5035b0, [results, vstart, vend, zero, zero, 0x4000, 0x803003, origin, angles])
    transforms.append(dict(start=list(map(bits, p0)), end=list(map(bits, p1)), origin=list(map(bits, o)),
        angles=list(map(bits, a)), priorFraction=bits(prior), traceFraction=bits(newFraction),
        traceNormal=list(map(bits, normal)), localStart=captured['start'], localEnd=captured['end'],
        localMins=captured['mins'], localMaxs=captured['maxs'], model=captured['model'], mask=captured['mask'],
        fraction=t.rbits(results + 0x10)[0], normal=t.rbits(results, 3)))

# ---- RadiusFromBounds ----
radii = []
lo = t.alloc(12); hi = t.alloc(12)
special = [[0, 0, 0], [-1, 2, -3], [NAN, 1, 1], [1e30, -1e30, 3], [-0.0, 0.0, -5]]
for index in range(120):
    if index < len(special): mn = special[index]; mx = [f(-v) if v == v else 1.0 for v in mn]
    else:
        mn = [f(rng.uniform(-3000, 3000)) for _ in range(3)]
        mx = [f(mn[k] + rng.uniform(0, 600)) for k in range(3)]
    mn = [f(v) for v in mn]; mx = [f(v) for v in mx]
    t.wf(lo, *mn); t.wf(hi, *mx)
    t.call(0x498950, [lo, hi])
    radii.append(dict(mins=list(map(bits, mn)), maxs=list(map(bits, mx)), radius=bits(f(t.st0()))))

# ---- CG_GetEntityBModelBounds (non-brush) with the world box ----
boxes = []
cent = t.alloc(0x380); bmins = t.alloc(12); bmaxs = t.alloc(12); amin = t.alloc(12); amax = t.alloc(12)
for index in range(120):
    etype = rng.choice([6, 6, 3, 0x10, 0xc, 0xd, 0xe, 0xf, 1])
    solid = rng.randrange(1, 0xffffff) if index % 7 else rng.choice([1, 0x2008001 & 0xffffff, 0x404040, 0xff80ff])
    o = [f(rng.uniform(-3000, 3000)) for _ in range(3)]
    a = [0.0, 0.0, 0.0] if index < 10 else [angle(), angle(), angle()]
    t.write(cent, bytes(0x380)); t.wf(cent + 0x2c, *o); t.wf(cent + 0x38, *a)
    t.w32(cent + 0x264, solid); t.write(cent + 0x2b4, struct.pack('<h', etype))
    t.call(0x45f080, [cent, bmins, bmaxs, amin, amax])
    boxes.append(dict(eType=etype, solid=solid, origin=list(map(bits, o)), angles=list(map(bits, a)),
        mins=t.rbits(bmins, 3), maxs=t.rbits(bmaxs, 3), absmin=t.rbits(amin, 3), absmax=t.rbits(amax, 3)))

path = Path(__file__).parent / 'Data/clip_entity_bounds.json'
path.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(), image=T6MP,
    entries=dict(transformedBoxTrace='005035b0', anglesToAxis='00429360', rotated='005d2ca0', radiusFromBounds='00498950',
                 bmodelBounds='0045f080', worldAabb='00690a10'),
    hooks=['00515250 CM_Trace: records its arguments, writes the chosen fraction and normal'],
    transforms=transforms, radii=radii, boxes=boxes), indent=1))
print(f'{len(transforms)} transformed traces, {len(radii)} radii, {len(boxes)} bmodel boxes -> {path}')
