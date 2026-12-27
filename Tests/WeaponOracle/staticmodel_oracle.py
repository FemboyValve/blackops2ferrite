"""Retail-client static model collision trace oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python staticmodel_oracle.py <output.json.gz> [case-count] [--merge <other.json.gz>]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>

StaticModelTrace 00623280 runs whole over a synthetic static model (cStaticModel_s at 0x54 bytes: origin, inverse scaled axis, xmodel) whose
xmodel carries random collision surfaces and triangles built like the compiler's (plane, two barycentric edge planes); the nested xmodel trace
006678f0, the extents test 0046a440 and the inverse-delta helper 005772f0 are the image's own. The segment is random, aimed through the model.
"""
import sys, os, struct, json, random, gzip, math
import numpy as np
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

image = T6mpImage()
r = random.Random(77123)
f32 = np.float32


def rf(lo, hi):
    return r.uniform(lo, hi)


def vec(lo, hi):
    return [rf(lo, hi) for _ in range(3)]


def make_triangle(center, size):
    a = np.array(center) + np.array(vec(-size, size))
    b = np.array(center) + np.array(vec(-size, size))
    c = np.array(center) + np.array(vec(-size, size))
    n_raw = np.cross(b - a, c - a)
    area2 = float(np.dot(n_raw, n_raw))
    if area2 < 1e-6:
        return None
    n = n_raw / math.sqrt(area2)
    d = float(np.dot(n, a))
    w1 = np.cross(c - a, n_raw) / area2
    d1 = float(np.dot(w1, a))
    w2 = np.cross(n_raw, b - a) / area2
    d2 = float(np.dot(w2, a))
    return list(n) + [d] + list(w1) + [d1] + list(w2) + [d2]


model = image.alloc(0x54)
xmodel = image.alloc(0xe8)
trace = image.alloc(0x40)
start_v = image.alloc(16)
end_v = image.alloc(16)
n = int(sys.argv[2]) if len(sys.argv) > 2 else 300
cases = []
for i in range(n):
    surfaces = []
    center = vec(-50, 50)
    for _ in range(r.randrange(1, 4)):
        tris = [t for t in (make_triangle(center, rf(5, 60)) for _ in range(r.randrange(1, 7))) if t]
        if not tris:
            continue
        pts = np.array([[t[0], t[1], t[2]] for t in tris])
        surfaces.append({'tris': tris, 'boneIdx': r.randrange(-1, 20), 'contents': r.choice([1, 0x2000, 0x1, 0x3, 0x10000, 0x280e833]),
                         'surfFlags': r.getrandbits(30), 'mins': vec(-100, -20), 'maxs': vec(20, 100)})
    if not surfaces:
        continue
    # an extents box that holds the triangles most of the time
    for s in surfaces:
        if r.random() < 0.85:
            s['mins'] = [center[k] - 120.0 for k in range(3)]
            s['maxs'] = [center[k] + 120.0 for k in range(3)]
    angle = rf(0, 2 * math.pi)
    axis = np.array(vec(-1, 1)); axis = axis / (np.linalg.norm(axis) or 1.0)
    K = np.array([[0, -axis[2], axis[1]], [axis[2], 0, -axis[0]], [-axis[1], axis[0], 0]])
    R = np.eye(3) + math.sin(angle) * K + (1 - math.cos(angle)) * (K @ K)
    scale = r.choice([1.0, 1.0, 0.5, 2.0, rf(0.6, 1.6)])
    A = R / scale                                  # local = A * (p - origin); rows are what the instructions read as columns
    origin = vec(-2000, 2000)
    m = [A[0][0], A[1][0], A[2][0], A[0][1], A[1][1], A[2][1], A[0][2], A[1][2], A[2][2]]   # m0 m1 m2 | m3 m4 m5 | m6 m7 m8
    Ainv = np.linalg.inv(A)
    # a local segment through the cluster
    c = np.array(center)
    dir_local = np.array(vec(-1, 1)); dir_local = dir_local / (np.linalg.norm(dir_local) or 1.0)
    length = rf(30, 400)
    jitter = np.array(vec(-20, 20)) if r.random() < 0.8 else np.array(vec(-200, 200))
    s_local = c + jitter - dir_local * length * 0.5
    e_local = c + jitter + dir_local * length * 0.5
    s_world = list(np.array(origin) + Ainv @ s_local)
    e_world = list(np.array(origin) + Ainv @ e_local)
    contents_mask = r.choice([0xffffffff, 0x280e833, 0x1, 0x2001])
    fraction0 = r.choice([1.0, 1.0, 0.8, rf(0.05, 1.0)])
    collLod = r.choice([0, 0, 0, 2, -1])
    image.write(model, bytes(0x54)); image.write(xmodel, bytes(0xe8)); image.write(trace, bytes(0x40))
    # surfaces array
    surf_mem = image.alloc(0x2c * len(surfaces))
    for k, s in enumerate(surfaces):
        tri_mem = image.alloc(0x30 * len(s['tris']))
        for j, t in enumerate(s['tris']):
            image.wf(tri_mem + 0x30 * j, *t)
        base = surf_mem + 0x2c * k
        image.w32(base, tri_mem); image.w32(base + 4, len(s['tris']))
        image.wf(base + 8, *s['mins']); image.wf(base + 0x14, *s['maxs'])
        image.w32(base + 0x20, s['boneIdx'] & 0xffffffff); image.w32(base + 0x24, s['contents']); image.w32(base + 0x28, s['surfFlags'])
    image.w32(xmodel + 0x98, surf_mem); image.w32(xmodel + 0x9c, len(surfaces))
    image.write(xmodel + 0xc6, struct.pack('<h', collLod))
    image.w32(model + 4, xmodel); image.w32(model + 8, 1)
    image.wf(model + 0xc, *origin); image.wf(model + 0x18, *m)
    image.wf(start_v, *s_world); image.wf(end_v, *e_world)
    image.wf(trace + 0x10, fraction0)
    image.wf(trace, 0.25, 0.5, 0.75)                      # old normal: kept on a miss
    image.w32(trace + 0x14, 0xdead0001); image.w32(trace + 0x18, 0xdead0002)
    image.write(trace + 0x2a, bytes([1, 1]))
    image.call(0x623280, [model, trace, start_v, end_v, contents_mask])
    out = {'normal': image.rbits(trace, 3), 'fraction': image.r32(trace + 0x10), 'sflags': image.r32(trace + 0x14), 'cflags': image.r32(trace + 0x18),
           'hitType': image.r32(trace + 0x1c), 'hitId': struct.unpack('<H', image.read(trace + 0x20, 2))[0],
           'allsolid': image.read(trace + 0x2a, 1)[0], 'startsolid': image.read(trace + 0x2b, 1)[0], 'model': image.r32(trace + 0x30)}
    # Complete sight executes its actual fresh trace, transform and nested XModel
    # body. In particular a negative bone index can leave fraction < 1 while
    # the complete query still reports clear: fraction is not its return contract.
    sight_clear = image.call(0x504bb0, [model, start_v, end_v, contents_mask])
    cases.append({'model': {'origin': origin, 'm': m, 'collLod': collLod}, 'sightClear': bool(sight_clear),
                  'surfaces': [{'tris': s['tris'], 'boneIdx': s['boneIdx'], 'contents': s['contents'], 'surfFlags': s['surfFlags'],
                                'mins': s['mins'], 'maxs': s['maxs']} for s in surfaces],
                  'start': s_world, 'end': e_world, 'mask': contents_mask, 'fraction0': fraction0, 'out': out})

out = {'staticModels': cases}
if '--merge' in sys.argv:
    with gzip.open(sys.argv[sys.argv.index('--merge') + 1], 'rt') as f:
        merged = json.load(f)
    merged.update(out)
    out = merged
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump(out, f, separators=(',', ':'), default=float)
hits = sum(1 for c in cases if c['out']['hitType'] == 1)
print('retail static model trace cases', len(cases), 'hits', hits)
