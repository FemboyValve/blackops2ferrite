"""Retail-client DObj hit-location trace oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python dobj_traceline_oracle.py <output.json.gz> [case-count]
Replay: BlackOps2CSharpTests projectile-oracle <output.json.gz>   (rows "dobjTraceline", T6DObjTraceline.cs)

Runs DObjTraceline (00499ce0) and through it MatrixTransformVectorQuatTrans (006bd3f0), InvMatrixTransformVectorQuatTrans
(00419d20), Vec2NormalizeTo (005b7940) and, for the 0x65 confirmation, XModelTraceLineAnimated (00616500) over fake DObjs:
1..3 models of 1..8 bones with part classifications, parent lists, hit boxes (some with radiusSquared 0 or below 4),
model parents, ignore-collision masks, duplicate part pairs, hidden bits, the retail bullet / rifle priority maps or random
ones (0x65 / 0x66 entries), collision surfaces for the confirmation, and segments aimed at a bone's hit box.
"""
import sys, os, struct, json, random, gzip, math
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

image = T6mpImage()
r = random.Random(499)
n = int(sys.argv[2]) if len(sys.argv) > 2 else 400
BULLET = list(image.read(0xd4cff4, 24))
RIFLE = list(image.read(0xd4cff4 + 24, 24))
MT_BUFFER_GLOBAL = 0x2c22aa4


def f32(x):
    return struct.unpack('<f', struct.pack('<f', x))[0]


def bits(x):
    return struct.unpack('<I', struct.pack('<f', x))[0]


def rand_quat():
    q = [r.uniform(-1, 1) for _ in range(4)]
    length = math.sqrt(sum(c * c for c in q)) or 1.0
    k = (1.0 if r.random() < 0.6 else r.uniform(0.7, 1.3)) / length
    return [f32(c * k) for c in q]


def mat(q, t):
    return {'quat': q, 'trans': [f32(c) for c in t], 'tw': f32(2.0 / sum(c * c for c in q))}


def transform(m, v):
    x, y, z, w = m['quat']; tw = m['tw']
    sx, sy, sz = x * tw, y * tw, z * tw
    xx, yy, zz, xy, xz, yz, wx, wy, wz = x * sx, y * sy, z * sz, y * sx, z * sx, z * sy, w * sx, w * sy, w * sz
    t = m['trans']
    return [v[0] * (1 - (zz + yy)) + v[1] * (xy - wz) + v[2] * (wy + xz) + t[0],
            v[0] * (wz + xy) + v[1] * (1 - (zz + xx)) + v[2] * (yz - wx) + t[1],
            v[0] * (xz - wy) + v[1] * (yz + wx) + v[2] * (1 - (yy + xx)) + t[2]]


def triangle_surface(bone):
    centre = [r.uniform(-6, 6) for _ in range(3)]
    tris, lo, hi = [], [1e9] * 3, [-1e9] * 3
    for _ in range(r.randrange(1, 5)):
        v = [[centre[k] + r.uniform(-8, 8) for k in range(3)] for _ in range(3)]
        e1 = [v[1][k] - v[0][k] for k in range(3)]
        e2 = [v[2][k] - v[0][k] for k in range(3)]
        nrm = [e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0]]
        length = math.sqrt(sum(c * c for c in nrm))
        if length < 1e-3:
            continue
        nrm = [c / length for c in nrm]
        sv = [nrm[1] * e2[2] - nrm[2] * e2[1], nrm[2] * e2[0] - nrm[0] * e2[2], nrm[0] * e2[1] - nrm[1] * e2[0]]
        k = sum(sv[i] * e1[i] for i in range(3)); sv = [c / k for c in sv]
        tv = [e1[1] * nrm[2] - e1[2] * nrm[1], e1[2] * nrm[0] - e1[0] * nrm[2], e1[0] * nrm[1] - e1[1] * nrm[0]]
        k = sum(tv[i] * e2[i] for i in range(3)); tv = [c / k for c in tv]
        d = lambda a: sum(a[i] * v[0][i] for i in range(3))
        tris.append({'plane': [f32(c) for c in nrm] + [f32(d(nrm))], 'svec': [f32(c) for c in sv] + [f32(d(sv))],
                     'tvec': [f32(c) for c in tv] + [f32(d(tv))]})
        for p in v:
            lo = [min(lo[i], p[i]) for i in range(3)]
            hi = [max(hi[i], p[i]) for i in range(3)]
    if not tris:
        return None
    return {'bone': bone, 'contents': r.choice([1, 0x2000, 0x8000]), 'surfFlags': r.randrange(0, 0x7fffffff),
            'mins': [f32(c - 0.5) for c in lo], 'maxs': [f32(c + 0.5) for c in hi], 'tris': tris}


rows = []
for case in range(n):
    image.reset_heap()
    model_count = r.randrange(1, 4)
    models, total = [], 0
    for m in range(model_count):
        nb = r.randrange(1, 9)
        roots = r.randrange(1, min(2, nb) + 1)
        parents = [r.randrange(1, b + 1) for b in range(roots, nb)]   # localParentList: bone - parent
        classes = [r.choice([r.randrange(0, 21), 0, 1, 19, 20]) for _ in range(nb)]
        infos = []
        for b in range(nb):
            half = [r.uniform(1.5, 9) for _ in range(3)]
            offset = [r.uniform(-3, 3) for _ in range(3)]
            radius = sum(h * h for h in half) + sum(o * o for o in offset)
            kind = r.random()
            infos.append({'mins': [f32(-h) for h in half], 'maxs': [f32(h) for h in half], 'offset': [f32(o) for o in offset],
                          'radiusSquared': 0.0 if kind < 0.07 else f32(r.uniform(0.5, 3.9)) if kind < 0.12 else f32(radius)})
        surfaces = []
        if r.random() < 0.5:
            for _ in range(r.randrange(1, 3)):
                s = triangle_surface(r.randrange(0, nb))
                if s:
                    surfaces.append(s)
        base = [mat(rand_quat(), [r.uniform(-10, 10) for _ in range(3)]) for _ in range(nb)]
        bones = [mat(rand_quat(), [r.uniform(-60, 60) for _ in range(3)]) for _ in range(nb)]
        names = [r.randrange(1, 0xffff) for _ in range(nb)]
        parent = 0xff if m == 0 or r.random() < 0.4 else r.randrange(0, total)
        models.append({'numBones': nb, 'numRootBones': roots, 'parents': parents, 'classes': classes, 'infos': infos,
                       'surfaces': surfaces, 'collLod': 0, 'base': base, 'bones': bones, 'names': names, 'modelParent': parent})
        total += nb
    ignore = 0
    for m in range(model_count):
        if r.random() < 0.15:
            ignore |= 1 << m
    pairs = []
    for gb in (sorted(r.sample(range(1, total), min(total - 1, r.randrange(0, 3)))) if total > 1 else []):
        pairs += [gb + 1, r.randrange(0, gb) + 1]
    hidden = [0] * 5
    for _ in range(r.randrange(0, 3)):
        bit = r.randrange(0, total)
        hidden[bit >> 5] |= 0x80000000 >> (bit & 31)
    choice = r.random()
    if choice < 0.4:
        priority = BULLET
    elif choice < 0.7:
        priority = RIFLE
    else:
        priority = [r.choice([0, 1, 2, 3, 5, 9, 0x65, 0x66]) for _ in range(24)]
    # aim at one bone's hit box centre
    flat = [(m, b) for m in range(model_count) for b in range(models[m]['numBones'])]
    am, ab = r.choice(flat)
    centre = transform(models[am]['bones'][ab], models[am]['infos'][ab]['offset'])
    direction = [r.uniform(-1, 1) for _ in range(3)]
    length = math.sqrt(sum(c * c for c in direction)) or 1.0
    reach = r.uniform(15, 60)
    direction = [c * reach / length for c in direction]
    if r.random() < 0.08:
        start = [f32(c + r.uniform(-1, 1)) for c in centre]     # inside the box
        end = [f32(start[k] + direction[k] * (0.05 if r.random() < 0.5 else 1.0)) for k in range(3)]
    else:
        start = [f32(centre[k] - direction[k]) for k in range(3)]
        end = [f32(centre[k] + direction[k]) for k in range(3)]
    fraction = f32(r.choice([1.0, 1.0, r.uniform(0.3, 1.0)]))

    headers = []
    for model in models:
        nb = model['numBones']
        x = image.alloc(0xf8)
        image.write(x + 4, bytes([nb, model['numRootBones']]))
        names = image.alloc(2 * nb + 2)
        image.write(names, struct.pack('<%dH' % nb, *model['names']))
        image.w32(x + 8, names)
        plist = image.alloc(max(1, len(model['parents'])) + 4)
        image.write(plist, bytes(model['parents']) or b'\0')
        image.w32(x + 0xc, plist)
        classes = image.alloc(nb + 4)
        image.write(classes, bytes(model['classes']))
        image.w32(x + 0x18, classes)
        basem = image.alloc(32 * nb)
        for b, mm in enumerate(model['base']):
            image.wf(basem + 32 * b, *(mm['quat'] + mm['trans'] + [mm['tw']]))
        image.w32(x + 0x1c, basem)
        infos = image.alloc(0x2c * nb)
        for b, info in enumerate(model['infos']):
            image.wf(infos + 0x2c * b, *(info['mins'] + info['maxs'] + info['offset'] + [info['radiusSquared']]))
        image.w32(x + 0xa4, infos)
        image.write(x + 0xc6, struct.pack('<h', model['collLod']))
        surfs = image.alloc(0x2c * max(1, len(model['surfaces'])))
        for s, surface in enumerate(model['surfaces']):
            tris = image.alloc(0x30 * len(surface['tris']))
            for t, tri in enumerate(surface['tris']):
                image.wf(tris + 0x30 * t, *(tri['plane'] + tri['svec'] + tri['tvec']))
            at = surfs + 0x2c * s
            image.w32(at, tris); image.w32(at + 4, len(surface['tris']))
            image.wf(at + 8, *surface['mins']); image.wf(at + 0x14, *surface['maxs'])
            image.w32(at + 0x20, surface['bone']); image.w32(at + 0x24, surface['contents']); image.w32(at + 0x28, surface['surfFlags'])
        image.w32(x + 0x98, surfs)
        image.w32(x + 0x9c, len(model['surfaces']))
        headers.append(x)
    mt = image.alloc(0x100)
    image.w32(MT_BUFFER_GLOBAL, mt)
    image.write(mt + 0x18 + 4 + 0x14, bytes(pairs + [0]))       # duplicateParts index 1: five bit words, then the pairs
    dobj = image.alloc(0x80)
    image.write(dobj + 4, struct.pack('<H', 1))
    image.write(dobj + 9, bytes([model_count]))
    image.w32(dobj + 0xc, ignore)
    array = image.alloc(4 * model_count + model_count + 4)
    for k, x in enumerate(headers):
        image.w32(array + 4 * k, x)
    image.write(array + 4 * model_count, bytes([model['modelParent'] for model in models]))
    image.w32(dobj + 0x78, array)
    skel = image.alloc(32 * total)
    at = skel
    for model in models:
        for mm in model['bones']:
            image.wf(at, *(mm['quat'] + mm['trans'] + [mm['tw']]))
            at += 32
    image.w32(dobj + 0x54, skel)
    for w in range(5):
        image.w32(dobj + 0x5c + 4 * w, hidden[w])
    a, b, pm, results = image.alloc(16), image.alloc(16), image.alloc(32), image.alloc(0x20)
    image.wf(a, *start); image.wf(b, *end)
    image.write(pm, bytes(priority))
    image.wf(results, fraction)
    image.call(0x499ce0, [dobj, a, b, pm, results])
    out = image.read(results, 0x20)
    rows.append({'models': models, 'ignore': ignore, 'pairs': pairs, 'hidden': hidden, 'priority': priority,
                 'start': start, 'end': end, 'fraction': bits(fraction),
                 'out': {'fraction': struct.unpack_from('<I', out, 0)[0], 'sflags': struct.unpack_from('<I', out, 4)[0],
                         'normal': list(struct.unpack_from('<3I', out, 8)), 'modelIndex': struct.unpack_from('<H', out, 0x14)[0],
                         'partName': struct.unpack_from('<H', out, 0x16)[0], 'partGroup': struct.unpack_from('<H', out, 0x18)[0],
                         'bone': struct.unpack_from('<i', out, 0x1c)[0]}})
hits = sum(1 for row in rows if row['out']['bone'] != 0xfe)
with gzip.open(sys.argv[1], 'wt') as f:
    json.dump({'dobjTraceline': rows}, f, separators=(',', ':'))
print('retail DObjTraceline cases', len(rows), 'hits', hits)
