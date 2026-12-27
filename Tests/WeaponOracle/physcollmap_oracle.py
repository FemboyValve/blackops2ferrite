"""Execute isolated t6mp PhysCollmap collision kernels and compare a float32 Python mirror to them.

  CM_TraceThroughPhysCollmap  008852d0(tw, trace)        moving trace, handle 0x4000 (CM_Trace 00556a39..00556a4b)
  CM_TraceCapsuleThroughBrush 00884870(tw, brush, trace) per PhysGeomInfo.brush
  CM_TestInPhysCollmap        00885170(trace), edi = tw  stationary test, handle 0x4000 (CM_Trace 0055690c..00556927)

No game process and no intercepted nested calls: the image routines run over a PhysGeomList/BrushWrapper/cplane/cbrushside
scene built in scratch memory at the zone struct layouts (PhysGeomList 12, PhysGeomInfo 0x44, BrushWrapper 0x60, cbrushside 12,
cplane 0x14). The mirror (the code BlackOps2CSharp T6PhysCollmapTrace transliterates) must match the image bit for bit.

  python physcollmap_oracle.py <out.json.gz> [cases]
"""
import sys, os, json, gzip, random, struct, hashlib
import numpy as np
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, T6MP

F = np.float32
rng = random.Random(0x8852d0)
f = lambda x: struct.unpack('<f', struct.pack('<f', x))[0]
bits = lambda x: struct.unpack('<I', struct.pack('<f', x))[0]
unbits = lambda x: struct.unpack('<f', struct.pack('<I', x))[0]
n = int(sys.argv[2]) if len(sys.argv) > 2 else 1500
EPS = F(0.125)


# ---------------------------------------------------------------- mirror (float32, the C# transliteration source)
class Brush:  # BrushWrapper
    def __init__(self, mins, maxs, contents, axial_c, axial_s, sides):
        self.mins, self.maxs, self.contents = mins, maxs, contents
        self.axial_c, self.axial_s, self.sides = axial_c, axial_s, sides  # sides: (normal[3], dist, cflags, sflags)


class Trace:
    def __init__(self, fraction, normal, sflags, contents):
        self.fraction, self.normal, self.sflags, self.contents = F(fraction), [F(v) for v in normal], sflags, contents
        self.allsolid = self.startsolid = self.walkable = 0


def brush_trace(tw, brush, trace):  # 00884870
    enter = F(0); leave = trace.fraction; allsolid = True; lead = None
    for side in range(2):
        sign = F(-1) if side == 0 else F(1)
        base = brush.mins if side == 0 else brush.maxs
        for axis in range(3):
            bound = base[axis]; rad = tw['rad3'][axis]
            d0 = F(F(F(tw['start'][axis] - bound) * sign) - rad)
            d1 = F(F(F(tw['end'][axis] - bound) * sign) - rad)
            if d0 <= 0:
                if d1 <= 0:
                    continue
                fraction = F(F(tw['inv'][axis] * d0) * sign)
                if enter >= fraction:
                    return
                allsolid = False
                if F(fraction - leave) < 0:
                    leave = fraction
                continue
            limit = d0 if F(EPS - d0) >= 0 else EPS
            if d1 >= limit:
                return
            fraction = F(F(F(d0 - EPS) * tw['inv'][axis]) * sign)
            if fraction >= leave:
                return
            if d1 > 0:
                allsolid = False
            if fraction > enter:
                enter = fraction
            elif lead is not None:
                continue
            normal = [F(0)] * 3
            normal[axis] = sign
            lead = (normal, brush.axial_c[side * 3 + axis], brush.axial_s[side * 3 + axis])
    for normal, dist, cflags, sflags in brush.sides:
        distance = F(F(abs(F(tw['offset'] * normal[2]))) + F(dist + tw['radius']))
        d0 = F(F(F(F(normal[0] * tw['start'][0]) + F(normal[1] * tw['start'][1])) + F(normal[2] * tw['start'][2])) - distance)
        d1 = F(F(F(F(tw['end'][0] * normal[0]) + F(tw['end'][1] * normal[1])) + F(tw['end'][2] * normal[2])) - distance)
        if d0 > 0:
            limit = d0 if F(EPS - d0) >= 0 else EPS
            if d1 >= limit:
                return
            if d1 > 0:
                allsolid = False
            denominator = F(d0 - d1); numerator = F(d0 - EPS)
            if numerator <= F(denominator * enter):
                if lead is None:
                    lead = (normal, cflags, sflags)
            else:
                enter = F(numerator / denominator)
                if enter >= leave:
                    return
                lead = (normal, cflags, sflags)
        else:
            if d1 <= 0:
                continue
            denominator = F(d0 - d1)
            if d0 > F(denominator * leave):
                leave = F(d0 / denominator)
                if enter >= leave:
                    return
            allsolid = False
    trace.contents = brush.contents
    if lead is None:
        trace.startsolid = 1
        if allsolid:
            trace.allsolid = 1
            trace.fraction = F(0)
        trace.sflags = brush.axial_s[5]
        trace.contents = brush.axial_c[5]
        return
    trace.fraction = enter
    trace.normal = list(lead[0])
    trace.sflags = lead[2]
    trace.walkable = 0


def trace_collmap(tw, geoms, trace):  # 008852d0
    if trace.fraction == 0:
        return
    for brush in geoms:
        if brush is not None and (brush.contents & tw['contents']):
            brush_trace(tw, brush, trace)
            if trace.fraction == 0:
                break


def test_collmap(tw, geoms, trace):  # 00885170
    for brush in geoms:
        if brush is not None and (brush.contents & tw['contents']):
            skip = any(tw['lo'][i] >= brush.maxs[i] for i in range(3)) or any(brush.mins[i] >= tw['hi'][i] for i in range(3))
            if not skip:
                inside = True
                for normal, dist, cflags, sflags in brush.sides:
                    d = F(F(F(F(normal[1] * tw['start'][1]) + F(normal[0] * tw['start'][0])) + F(normal[2] * tw['start'][2])))
                    d = F(d - F(F(abs(F(tw['offset'] * normal[2]))) + F(dist + tw['radius'])))
                    if d > 0:
                        inside = False
                        break
                if inside:
                    trace.allsolid = trace.startsolid = 1
                    trace.fraction = F(0)
                    trace.contents = brush.contents
                    trace.sflags = 0
            if trace.allsolid:
                return


# ---------------------------------------------------------------- scene generation
def vec(lo, hi): return [f(rng.uniform(lo, hi)) for _ in range(3)]

def make_brush():
    mid = vec(-20, 20)
    half = [f(rng.uniform(2, 24)) for _ in range(3)]
    mins = [f(mid[k] - half[k]) for k in range(3)]; maxs = [f(mid[k] + half[k]) for k in range(3)]
    sides = []
    for _ in range(rng.choice([0, 0, 1, 2, 4, 6])):
        nrm = vec(-1, 1)
        if rng.random() < .3:
            nrm = [0., 0., 0.]; nrm[rng.randrange(3)] = rng.choice([-1., 1.])
        length = sum(v * v for v in nrm) ** .5 or 1.
        nrm = [f(v / length) for v in nrm]
        dist = f(sum(nrm[k] * mid[k] for k in range(3)) + rng.uniform(-3, 18))
        sides.append((nrm, dist, rng.getrandbits(24), rng.getrandbits(24)))
    return dict(mins=mins, maxs=maxs, contents=rng.choice([1, 0x2000000, 0x280e833, 0x10000, 0x40000000]),
                axial_c=[rng.getrandbits(24) for _ in range(6)], axial_s=[rng.getrandbits(24) for _ in range(6)], sides=sides)

def make_case(i):
    kind = 'stationary' if i % 5 == 4 else 'moving'
    geoms = [None if rng.random() < .1 else make_brush() for _ in range(rng.choice([0, 1, 1, 2, 3, 5]))]
    radius = f(rng.choice([0, 2, 4, 15])); offset = f(rng.choice([0, 0, 6, 21, 30]))
    start = vec(-70, 70); end = vec(-70, 70)
    if kind == 'stationary':
        end = start[:]
        if i % 2 == 0 and geoms and geoms[0] is not None:  # start inside the first brush
            b = geoms[0]; start = [f((b['mins'][k] + b['maxs'][k]) * .5) for k in range(3)]; end = start[:]
    else:
        if i % 7 == 0: end[1] = start[1]
        if i % 11 == 0: end[0] = start[0]; end[1] = start[1]
        if i % 13 == 0: end[2] = start[2]
        live = [g for g in geoms if g is not None]
        if i % 3 != 2 and live:
            b = rng.choice(live); c = [f((b['mins'][k] + b['maxs'][k]) * .5) for k in range(3)]
            axis = rng.randrange(3); sgn = rng.choice([-1, 1]); jit = [f(rng.uniform(-12, 12)) for _ in range(3)]
            start = [f(c[k] + jit[k]) for k in range(3)]; end = start[:]
            start[axis] = f(c[axis] - sgn * 80); end[axis] = f(c[axis] + sgn * 80)
            if i % 6 == 0: start = [f(v + rng.uniform(-3, 3)) for v in c]  # starts inside / grazing
            if i % 9 == 0: end = [f(v + rng.uniform(-2, 2)) for v in start]  # short move: all-solid candidates
    contents = rng.choice([0xffffffff, 0x2000000, 0x280e833, 1, 0x10000])
    initial = rng.choice([1., 1., .5, .1, 0.0 if i % 40 == 0 else 1.])
    return dict(kind=kind, geoms=geoms, radius=radius, offset=offset, start=start, end=end, contents=contents,
                initial=f(initial), normal=vec(-1, 1), iflags=[rng.getrandbits(24), rng.getrandbits(24)],
                allsolid=1 if kind == 'stationary' and i % 10 == 9 else 0)

def mirror_tw(c):
    radius, offset = F(c['radius']), F(c['offset'])
    start = [F(v) for v in c['start']]; end = [F(v) for v in c['end']]
    inv = []
    for k in range(3):
        d = F(start[k] - end[k])
        inv.append(F(0) if d == 0 else F(F(1) / d))
    return dict(start=start, end=end, inv=inv, radius=radius, offset=offset, contents=c['contents'],
                rad3=[radius, radius, F(offset + radius)],
                lo=[F(start[0] - radius), F(start[1] - radius), F(F(start[2] - offset) - radius)],
                hi=[F(start[0] + radius), F(start[1] + radius), F(F(start[2] + offset) + radius)])

def mirror_geoms(c):
    out = []
    for g in c['geoms']:
        if g is None: out.append(None); continue
        out.append(Brush([F(v) for v in g['mins']], [F(v) for v in g['maxs']], g['contents'], g['axial_c'], g['axial_s'],
                         [([F(v) for v in s[0]], F(s[1]), s[2], s[3]) for s in g['sides']]))
    return out


def run_native(image, c):
    image.reset_heap()
    tw = image.alloc(0x100); trace = image.alloc(0x40); cell = image.alloc(16)
    glist = image.alloc(12); geoms = image.alloc(0x44 * max(1, len(c['geoms'])))
    tw_ = mirror_tw(c)
    image.wf(tw + 0x70, *map(float, tw_['rad3'])); image.wf(tw + 0x80, *c['start']); image.wf(tw + 0x90, *c['end'])
    image.wf(tw + 0xa0, *map(float, tw_['inv']))
    image.wf(tw + 0x50, *map(float, tw_['lo'])); image.wf(tw + 0x60, *map(float, tw_['hi']))
    image.w32(tw + 0xb8, c['contents']); image.wf(tw + 0xc0, c['radius'], c['offset']); image.w32(tw + 0xe0, cell)
    image.w32(cell, glist); image.w32(glist, len(c['geoms'])); image.w32(glist + 4, geoms)
    for gi, g in enumerate(c['geoms']):
        if g is None: continue
        b = image.alloc(0x60); image.w32(geoms + gi * 0x44, b)
        image.wf(b, *g['mins']); image.w32(b + 12, g['contents']); image.wf(b + 16, *g['maxs'])
        image.w32(b + 28, len(g['sides']))
        sides = image.alloc(12 * max(1, len(g['sides']))); image.w32(b + 32, sides)
        for k in range(6):
            image.w32(b + 36 + 4 * k, g['axial_c'][k]); image.w32(b + 60 + 4 * k, g['axial_s'][k])
        for si, (nrm, dist, cf, sf) in enumerate(g['sides']):
            plane = image.alloc(0x14); image.wf(plane, *nrm, dist)
            image.w32(sides + 12 * si, plane); image.w32(sides + 12 * si + 4, cf); image.w32(sides + 12 * si + 8, sf)
    image.wf(trace, *c['normal']); image.wf(trace + 0x10, c['initial']); image.w32(trace + 0x14, c['iflags'][0]); image.w32(trace + 0x18, c['iflags'][1])
    if c['allsolid']: image.write(trace + 0x2a, b'\x01')
    if c['kind'] == 'moving': image.call(0x8852d0, [tw, trace])
    else: image.call(0x885170, [trace], {'edi': tw})
    return dict(normal=image.rbits(trace, 3), fraction=image.r32(trace + 0x10), surface=image.r32(trace + 0x14),
                contents=image.r32(trace + 0x18), allsolid=image.read(trace + 0x2a, 1)[0],
                startsolid=image.read(trace + 0x2b, 1)[0], walkable=image.read(trace + 0x2c, 1)[0])

def run_mirror(c):
    t = Trace(c['initial'], c['normal'], c['iflags'][0], c['iflags'][1])
    t.allsolid = c['allsolid']
    tw, geoms = mirror_tw(c), mirror_geoms(c)
    (trace_collmap if c['kind'] == 'moving' else test_collmap)(tw, geoms, t)
    return dict(normal=[bits(float(v)) for v in t.normal], fraction=bits(float(t.fraction)), surface=t.sflags, contents=t.contents,
                allsolid=t.allsolid, startsolid=t.startsolid, walkable=t.walkable)

def main():
    image = T6mpImage()
    cases, mismatch = [], 0
    for i in range(n):
        c = make_case(i)
        native, mirror = run_native(image, c), run_mirror(c)
        # the walkable byte is untouched by a stationary hit; the native initial is zero (alloc), the mirror's too
        if native != mirror:
            mismatch += 1
            if mismatch <= 8: print('MIRROR MISMATCH', i, c['kind'], native, mirror)
        enc = lambda v: [bits(x) for x in v]
        cases.append(dict(kind=c['kind'], radius=bits(c['radius']), offset=bits(c['offset']), start=enc(c['start']), end=enc(c['end']),
                          contents=c['contents'], initial=bits(c['initial']), normal=enc(c['normal']), iflags=c['iflags'], allsolid=c['allsolid'],
                          geoms=[None if g is None else dict(mins=enc(g['mins']), maxs=enc(g['maxs']), contents=g['contents'],
                                 axial_c=g['axial_c'], axial_s=g['axial_s'],
                                 sides=[dict(normal=enc(s[0]), dist=bits(s[1]), cflags=s[2], sflags=s[3]) for s in g['sides']]) for g in c['geoms']],
                          result=native))
    out = {'kind': 'phys-collmap', 'image_sha256': hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
           'functions': ['008852d0', '00884870', '00885170'], 'cases': cases}
    with gzip.open(sys.argv[1], 'wt', encoding='utf-8') as fh:
        json.dump(out, fh, separators=(',', ':'))
    mv = [c for c in cases if c['kind'] == 'moving']; st = [c for c in cases if c['kind'] == 'stationary']
    print('cases', len(cases), 'moving', len(mv), 'stationary', len(st), 'mirror mismatches', mismatch)
    print('moving fraction changes', sum(c['result']['fraction'] != c['initial'] for c in mv),
          'startsolid', sum(c['result']['startsolid'] for c in mv), 'allsolid', sum(c['result']['allsolid'] for c in mv))
    print('stationary hits', sum(c['result']['fraction'] == 0 for c in st), 'allsolid', sum(c['result']['allsolid'] for c in st))

main()
