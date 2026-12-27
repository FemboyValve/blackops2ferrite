"""Retail-client DObj model-collision trace oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python dobj_geom_trace_oracle.py <output.json.gz> [case-count]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>   (rows "dobjGeomTrace", T6DObjGeomTrace.cs)

Runs DObjGeomTraceline (004432d0) and through it XModelTraceLineAnimated (00616500), ConvertQuatToInverseMat (00632450) and
MatrixMultiply43 (006bf3e0) over fake DObjs: 1..3 models of 1..6 bones, collision surfaces built from real triangles (plane,
s / t vectors of the triangle), base matrices and posed bone matrices (some equal to the base matrix, the untransformed
branch), hidden part bits, content masks and a starting fraction. The segments aim at a triangle through the bone's
inverse transform so most cases hit.
"""
import sys, os, struct, json, random, gzip, math
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

image = T6mpImage()
r = random.Random(4432)
n = int(sys.argv[2]) if len(sys.argv) > 2 else 400


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def sub(a, b): return [a[0] - b[0], a[1] - b[1], a[2] - b[2]]
def dot(a, b): return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
def cross(a, b): return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]
def scale(a, k): return [a[0] * k, a[1] * k, a[2] * k]
def add(a, b): return [a[0] + b[0], a[1] + b[1], a[2] + b[2]]


def rand_quat(normalized):
    q = [r.uniform(-1, 1) for _ in range(4)]
    length = math.sqrt(sum(c * c for c in q)) or 1.0
    k = 1.0 / length if normalized else r.uniform(0.6, 1.4) / length
    return [f32(c * k) for c in q]


def mat(q, t):
    """DObjAnimMat: quat, trans, transWeight 2 / |q|^2."""
    norm = sum(c * c for c in q)
    return {'quat': q, 'trans': [f32(c) for c in t], 'tw': f32(2.0 / norm)}


def quat_matrix(q, tw):
    x, y, z, w = q
    sx, sy, sz = x * tw, y * tw, z * tw
    return [[1 - (z * sz + y * sy), w * sz + y * sx, z * sx - w * sy],
            [y * sx - w * sz, 1 - (z * sz + x * sx), z * sy + w * sx],
            [w * sy + z * sx, z * sy - w * sx, 1 - (y * sy + x * sx)]]


def bind_to_world(base, bone, p):
    """Inverts the function's world -> bind map b = A (w - axis3) (float64 is enough to aim at a triangle)."""
    x, y, z, w = base['quat']; tw = base['tw']
    sx, sy, sz = x * tw, y * tw, z * tw
    inv = [[1 - (z * sz + y * sy), y * sx - w * sz, w * sy + z * sx],
           [w * sz + y * sx, 1 - (z * sz + x * sx), z * sy - w * sx],
           [z * sx - w * sy, z * sy + w * sx, 1 - (y * sy + x * sx)]]
    t = base['trans']
    inv.append([-(t[0] * inv[0][c] + t[1] * inv[1][c] + inv[2][c] * t[2]) for c in range(3)])
    rp = quat_matrix(bone['quat'], bone['tw'])
    rp.append(bone['trans'])
    axis = [[sum(inv[i][k] * rp[k][j] for k in range(3)) + (rp[3][j] if i == 3 else 0) for j in range(3)] for i in range(4)]
    a = axis[:3]
    det = (a[0][0] * (a[1][1] * a[2][2] - a[1][2] * a[2][1]) - a[0][1] * (a[1][0] * a[2][2] - a[1][2] * a[2][0]) +
           a[0][2] * (a[1][0] * a[2][1] - a[1][1] * a[2][0]))
    if abs(det) < 1e-9:
        return list(p)
    cof = [[(a[(i + 1) % 3][(j + 1) % 3] * a[(i + 2) % 3][(j + 2) % 3] - a[(i + 1) % 3][(j + 2) % 3] * a[(i + 2) % 3][(j + 1) % 3])
            for j in range(3)] for i in range(3)]
    ainv = [[cof[j][i] / det for j in range(3)] for i in range(3)]
    return add([sum(ainv[i][k] * p[k] for k in range(3)) for i in range(3)], axis[3])

rows = []
for case in range(n):
    image.reset_heap()
    model_count = r.randrange(1, 4)
    models = []
    total_bones = 0
    aims = []
    for m in range(model_count):
        nb = r.randrange(1, 7)
        base = [mat(rand_quat(True), [r.uniform(-30, 30) for _ in range(3)]) for _ in range(nb)]
        bones = []
        for b in range(nb):
            if r.random() < 0.3:
                bone = {'quat': list(base[b]['quat']), 'trans': list(base[b]['trans']),
                        'tw': base[b]['tw'] if r.random() < 0.5 else f32(r.uniform(1.5, 2.5))}
            else:
                bone = mat(rand_quat(r.random() < 0.5), [r.uniform(-200, 200) for _ in range(3)])
            bones.append(bone)
        surfaces = []
        for s in range(r.randrange(0, 4)):
            bone = r.randrange(0, nb)
            centre = [r.uniform(-20, 20) for _ in range(3)]
            tris = []
            lo, hi = [1e9] * 3, [-1e9] * 3
            for t in range(r.randrange(1, 7)):
                v = [add(centre, [r.uniform(-12, 12) for _ in range(3)]) for _ in range(3)]
                normal = cross(sub(v[1], v[0]), sub(v[2], v[0]))
                length = math.sqrt(dot(normal, normal))
                if length < 1e-3:
                    continue
                normal = scale(normal, 1.0 / length)
                e1, e2 = sub(v[1], v[0]), sub(v[2], v[0])
                svec = cross(normal, e2)
                svec = scale(svec, 1.0 / dot(svec, e1))
                tvec = cross(e1, normal)
                tvec = scale(tvec, 1.0 / dot(tvec, e2))
                tris.append({'plane': [f32(c) for c in normal] + [f32(dot(normal, v[0]))],
                             'svec': [f32(c) for c in svec] + [f32(dot(svec, v[0]))],
                             'tvec': [f32(c) for c in tvec] + [f32(dot(tvec, v[0]))]})
                for p in v:
                    lo = [min(lo[k], p[k]) for k in range(3)]
                    hi = [max(hi[k], p[k]) for k in range(3)]
                aims.append((m, bone, scale(add(add(v[0], v[1]), v[2]), 1.0 / 3.0), normal))
            if not tris:
                continue
            pad = r.choice([0.0, 0.5, 2.0])
            surfaces.append({'bone': bone, 'contents': r.choice([1, 0x2000, 0x800000, 0x8000, 0x1 | 0x2000]),
                             'surfFlags': r.randrange(0, 0x7fffffff), 'mins': [f32(c - pad) for c in lo],
                             'maxs': [f32(c + pad) for c in hi], 'tris': tris})
        names = [r.randrange(1, 0xffff) for _ in range(nb)]
        models.append({'numBones': nb, 'collLod': -1 if r.random() < 0.08 else 0, 'base': base, 'bones': bones,
                       'surfaces': surfaces, 'names': names})
        total_bones += nb
    hidden = [0] * 5
    for _ in range(r.randrange(0, 3)):
        bit = r.randrange(0, total_bones)
        hidden[bit >> 5] |= 0x80000000 >> (bit & 31)
    if aims and r.random() < 0.85:
        m, bone, point, normal = r.choice(aims)
        world = bind_to_world(models[m]['base'][bone], models[m]['bones'][bone], point)
        direction = [r.uniform(-1, 1) for _ in range(3)]
        length = math.sqrt(dot(direction, direction)) or 1.0
        direction = scale(direction, r.uniform(20, 120) / length)
        start, end = sub(world, direction), add(world, direction)
    else:
        start = [r.uniform(-250, 250) for _ in range(3)]
        end = [r.uniform(-250, 250) for _ in range(3)]
    start, end = [f32(c) for c in start], [f32(c) for c in end]
    mask = r.choice([0xffffffff, 0xffffffff, 0x806833, 0x2000, 0x8000])
    fraction = f32(r.choice([1.0, 1.0, r.uniform(0.1, 1.0)]))

    # ---- the fake DObj / XModels ----
    headers = []
    for model in models:
        x = image.alloc(0xf8)
        image.write(x + 4, bytes([model['numBones']]))
        image.write(x + 0xc6, struct.pack('<h', model['collLod']))
        base = image.alloc(32 * model['numBones'])
        for b, m in enumerate(model['base']):
            image.wf(base + 32 * b, *(m['quat'] + m['trans'] + [m['tw']]))
        image.w32(x + 0x1c, base)
        names = image.alloc(2 * model['numBones'] + 2)
        image.write(names, struct.pack('<%dH' % model['numBones'], *model['names']))
        image.w32(x + 8, names)
        surfs = image.alloc(0x2c * max(1, len(model['surfaces'])))
        for s, surface in enumerate(model['surfaces']):
            tris = image.alloc(0x30 * len(surface['tris']))
            for t, tri in enumerate(surface['tris']):
                image.wf(tris + 0x30 * t, *(tri['plane'] + tri['svec'] + tri['tvec']))
            at = surfs + 0x2c * s
            image.w32(at, tris)
            image.w32(at + 4, len(surface['tris']))
            image.wf(at + 8, *surface['mins'])
            image.wf(at + 0x14, *surface['maxs'])
            image.w32(at + 0x20, surface['bone'])
            image.w32(at + 0x24, surface['contents'])
            image.w32(at + 0x28, surface['surfFlags'])
        image.w32(x + 0x98, surfs)
        image.w32(x + 0x9c, len(model['surfaces']))
        headers.append(x)
    dobj = image.alloc(0x80)
    array = image.alloc(4 * model_count + model_count + 4)
    for k, x in enumerate(headers):
        image.w32(array + 4 * k, x)
    image.write(dobj + 9, bytes([model_count]))
    image.w32(dobj + 0x78, array)
    skeleton = image.alloc(32 * total_bones)
    at = skeleton
    for model in models:
        for m in model['bones']:
            image.wf(at, *(m['quat'] + m['trans'] + [m['tw']]))
            at += 32
    image.w32(dobj + 0x54, skeleton)
    for word in range(5):
        image.w32(dobj + 0x5c + 4 * word, hidden[word])
    a, b, results = image.alloc(16), image.alloc(16), image.alloc(0x20)
    image.wf(a, *start)
    image.wf(b, *end)
    image.wf(results, fraction)
    image.call(0x4432d0, [dobj, a, b, mask, results])
    out = image.read(results, 0x20)
    rows.append({
        'models': models, 'hidden': hidden, 'start': start, 'end': end, 'mask': mask, 'fraction': bits(fraction),
        'out': {'fraction': struct.unpack_from('<I', out, 0)[0], 'sflags': struct.unpack_from('<I', out, 4)[0],
                'normal': list(struct.unpack_from('<3I', out, 8)), 'modelIndex': struct.unpack_from('<H', out, 0x14)[0],
                'partName': struct.unpack_from('<H', out, 0x16)[0], 'partGroup': struct.unpack_from('<H', out, 0x18)[0],
                'bone': struct.unpack_from('<i', out, 0x1c)[0]}})
hits = sum(1 for row in rows if row['out']['bone'] != 0xfe)
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'dobjGeomTrace': rows}, f, separators=(',', ':'))
print('retail DObjGeomTraceline cases', len(rows), 'hits', hits)
