"""Differential vectors for phys_gjk_info::phys_collide_do_gjk_collide (server 0x00909d50).

The retail routine runs in isolation over the mapped server image (retail_image.py) against the
retail geom objects (their vtables point at the retail support / get_simplex / get_center code):
the player polygon cylinder (0x0073cb70 setup) against a gjk_brush_t, gjk_aabb_t or gjk_partition_t.
Each scenario runs several consecutive calls sharing one phys_gjk_cache_info, as successive Pmove
frames do, so the warm-start paths are covered. Writes JSON with every input and output bit pattern.
"""
import gzip
import json
import random
import struct
import sys

from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_ESI

from retail_image import RetailImage

VT_AABB, VT_BRUSH, VT_PARTITION, VT_CYLINDER = 0x00b45720, 0x00b45798, 0x00b457d4, 0x00b45888
DO_GJK_COLLIDE = 0x00909d50
SETUP_CYLINDER = 0x0073cb70


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def bits(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


class Harness:
    def __init__(self):
        self.img = RetailImage()
        # The CRT runs the gjk_polygon_cylinder_t::s_poly_verts dynamic initializer (0x0073bb70) at startup;
        # the isolated image has to run it before any cylinder support.
        self.img.call(0x0073bb70, ecx=0x02927d40)

    def mat(self, w):
        a = self.img.alloc(64)
        self.img.wf(a, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, w[0], w[1], w[2], 1)
        return a

    def cylinder(self, mins, maxs):
        img = self.img
        c = img.alloc(0x80)
        img.w32(c, VT_CYLINDER)
        pmins, pmaxs = img.alloc(16), img.alloc(16)
        img.wf(pmins, *mins)
        img.wf(pmaxs, *maxs)
        img.uc.reg_write(UC_X86_REG_EAX, pmaxs)
        img.uc.reg_write(UC_X86_REG_ESI, c)
        img.call(SETUP_CYLINDER, ecx=pmins)
        return c

    def geom(self, g):
        img = self.img
        if g['kind'] == 'aabb':
            o = img.alloc(0x80)
            img.w32(o, VT_AABB)
            img.wfbits(o + 0x50, *g['center'])
            img.wfbits(o + 0x60, *g['dims'])
            img.w32(o + 0x70, img.alloc(0x60))       # m_brush (non-null: get_brush)
            return o
        if g['kind'] == 'brush':
            o = img.alloc(0x60)
            img.w32(o, VT_BRUSH)
            verts = img.alloc(12 * len(g['verts']))
            for i, v in enumerate(g['verts']):
                img.wfbits(verts + 12 * i, *v)
            img.w32(o + 0x50, len(g['verts']))
            img.w32(o + 0x54, verts)
            img.w32(o + 0x58, img.alloc(0x60))
            return o
        o = img.alloc(0x70)
        img.w32(o, VT_PARTITION)
        verts = img.alloc(12 * len(g['pool']))
        for i, v in enumerate(g['pool']):
            img.wfbits(verts + 12 * i, *v)
        inds = img.alloc(2 * len(g['inds']))
        img.write(inds, struct.pack('<%dH' % len(g['inds']), *g['inds']))
        img.w32(o + 0x50, len(g['inds']))
        img.w32(o + 0x54, verts)
        img.w32(o + 0x58, inds)
        return o


def random_geom(rng):
    kind = rng.choice(['aabb', 'brush', 'partition'])
    center = [rng.uniform(-64, 64), rng.uniform(-64, 64), rng.uniform(-64, 64)]
    if kind == 'aabb':
        dims = [rng.choice([rng.uniform(0.5, 64), 8.0, 16.0, 32.0]) for _ in range(3)]
        return {'kind': kind, 'center': [bits(f32(c)) for c in center], 'dims': [bits(f32(d)) for d in dims]}
    n = rng.randint(4, 16)
    scale = [rng.uniform(1, 60) for _ in range(3)]
    pts = []
    for _ in range(n):
        p = [center[k] + rng.uniform(-1, 1) * scale[k] for k in range(3)]
        if rng.random() < 0.3:
            p = [float(round(x)) for x in p]
        pts.append([bits(f32(x)) for x in p])
    if kind == 'brush':
        return {'kind': kind, 'verts': pts}
    pool = pts + [[bits(f32(rng.uniform(-500, 500))) for _ in range(3)] for _ in range(4)]
    inds = list(range(n))
    rng.shuffle(inds)
    return {'kind': kind, 'pool': pool, 'inds': inds}


def geom_center(g):
    fl = lambda b: struct.unpack('<f', struct.pack('<I', b))[0]
    if g['kind'] == 'aabb':
        return [fl(b) for b in g['center']]
    pts = g['verts'] if g['kind'] == 'brush' else [g['pool'][i] for i in g['inds']]
    return [sum(fl(p[k]) for p in pts) / len(pts) for k in range(3)]


def main():
    rng = random.Random(int(sys.argv[2]) if len(sys.argv) > 2 else 7)
    count = int(sys.argv[3]) if len(sys.argv) > 3 else 400
    h = Harness()
    img = h.img
    scenarios = []
    for s in range(count):
        img.reset_heap()
        stance = rng.choice([70.0, 50.0, 30.0])
        mins, maxs = [-15.0, -15.0, 0.0], [15.0, 15.0, stance]
        cyl = h.cylinder(mins, maxs)
        g = random_geom(rng)
        geom = h.geom(g)
        ci = img.alloc(0x80)
        img.w32(ci + 0x74, 1)
        img.w32(ci + 0x78, 2)
        use_cache = rng.random() < 0.8
        # The retail caller (gjk_collide 0x008531c0) sets the cylinder mode from the other geom's brush.
        mode = 1 if g['kind'] == 'partition' else 0
        img.w32(cyl + 0x78, mode)
        radius = f32(0.5 + struct.unpack('<f', img.read(cyl + 0x64, 4))[0]) if mode else 0.5
        calls = []
        if rng.random() < 0.7:
            # Near the geom so hits, grazes and penetrations dominate.
            c = geom_center(g)
            base = [c[0] + rng.uniform(-50, 50), c[1] + rng.uniform(-50, 50), c[2] + rng.uniform(-90, 30)]
        else:
            base = [rng.uniform(-90, 90), rng.uniform(-90, 90), rng.uniform(-90, 90)]
        for frame in range(rng.randint(1, 4)):
            origin = [f32(base[k] + rng.uniform(-6, 6)) for k in range(3)]
            move = [f32(rng.uniform(-40, 40)) for _ in range(3)]
            if rng.random() < 0.2:
                move = [0.0, 0.0, f32(rng.uniform(-40, 0))]
            if rng.random() < 0.1:
                move = [0.0, 0.0, 0.0]
            start = rng.choice([0.0, 0.0, f32(rng.uniform(0, 0.5))])
            end = 1.0
            info = img.alloc(0x3a0)
            d = img.alloc(0x50)
            img.wf(d, *move, 0)
            img.wf(d + 0x10, 0, 0, 0, 0)
            img.wf(d + 0x20, start, end)
            img.w32(d + 0x28, cyl)
            img.w32(d + 0x2c, geom)
            img.w32(d + 0x30, h.mat(origin))
            img.w32(d + 0x34, h.mat([0, 0, 0]))
            img.w32(d + 0x38, ci if use_cache else 0)
            img.wf(d + 0x3c, radius, 0.0, 0.125)
            img.write(d + 0x48, b'\x00\x01')
            cache_before = img.rfbits(ci, 0x80 // 4)
            result = img.call(DO_GJK_COLLIDE, args=[d], ecx=info) & 0xff
            calls.append({
                'origin': [bits(v) for v in origin], 'move': [bits(v) for v in move],
                'start': bits(start), 'end': bits(end),
                'cacheBefore': cache_before,
                'result': result,
                'info': img.rfbits(info, 0x3a0 // 4),
                'cacheAfter': img.rfbits(ci, 0x80 // 4),
            })
        scenarios.append({'mins': [bits(v) for v in mins], 'maxs': [bits(v) for v in maxs], 'mode': mode,
                          'radius': bits(radius), 'useCache': use_cache, 'geom': g, 'calls': calls})
    with gzip.open(sys.argv[1], 'wt') as out:
        json.dump(scenarios, out)
    print(len(scenarios), sum(len(s['calls']) for s in scenarios))


if __name__ == '__main__':
    main()
