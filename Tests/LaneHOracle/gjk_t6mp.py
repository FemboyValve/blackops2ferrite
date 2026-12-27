"""Lane G's GJK core vectors (Tests/GjkOracle/Data, computed on the server image) run on the t6mp counterparts: project 0x0066ea20, gjk_trace_aabb 0x00463b30, sort_gi_list 0x00457940, ___libm_sse2_atan2 0x00a749c8, do_gjk_collide 0x00a101d0 (vtables aabb 0x00c197e4 brush 0x00bd75f4 partition 0x00bdfc8c cylinder 0x00c259c4, setup 0x006d9280(mins,maxs,0.5,this), s_poly_verts 0x02be29c0 init 0x006f2450). Prints the number of differing vectors; all 0."""
import gzip, json, struct, sys
sys.argv = ['x']
sys.path.insert(0, '../ViewOracle')
from t6mp_image import T6mpImage
D = '../GjkOracle/Data/'
t = T6mpImage()
img = t
T6mpImage.wfbits = lambda self, a, *vals: self.write(a, struct.pack('<%dI' % len(vals), *vals))


def load(n):
    return json.load(gzip.open(D + n, 'rt'))

def W(a, vals): img.wfbits(a, *vals) if hasattr(img, 'wfbits') else img.write(a, struct.pack('<%dI' % len(vals), *vals))

# project: t6mp 0x0066ea20
vec = load('project.json.gz')
bad = 0
for v in vec:
    img.reset_heap()
    arr = img.alloc(0x1810)
    for i, p in enumerate(v['planes']):
        a = arr + i * 0x30
        W(a, p['n']); W(a + 0x10, p['arm']); W(a + 0x20, [p['dist'], p['lambda'], p['rs']])
        img.write(a + 0x2c, bytes([p['enabled'], p['walkable'], p['npo'], 0]))
    img.w32(arr + 0x1800, arr); img.w32(arr + 0x1804, len(v['planes']))
    s = img.alloc(16); W(s, v['start'] + [0]); out = img.alloc(16)
    img.call(0x0066ea20, [s, arr, out])
    r = img.rbits(out, 3)
    lam = [img.rbits(arr + i * 0x30 + 0x24)[0] for i in range(len(v['planes']))]
    if r != v['result'] or lam != v['lambdas']:
        bad += 1
print('project', len(vec), 'differ', bad)

# trace_aabb: t6mp 0x00463b30 (p0, d, lo, hi, t)
q = load('query.json.gz')
bad = 0
for p0, d, lo, hi, res, tb in q['trace_aabb']:
    img.reset_heap()
    a = [img.alloc(16) for _ in range(5)]
    W(a[0], p0); W(a[1], d); W(a[2], lo); W(a[3], hi); img.wf(a[4], -7.0)
    r = img.call(0x00463b30, [a[0], a[1], a[2], a[3], a[4]]) & 0xff
    if r != res or img.rbits(a[4])[0] != tb:
        bad += 1
print('trace_aabb', len(q['trace_aabb']), 'differ', bad)

# sort_gi_list: t6mp 0x00457940 (arr, n) -- same stack signature
bad = 0
for times, order in q['sort_gi_list']:
    img.reset_heap()
    infos = []
    for tb in times:
        gi = img.alloc(0x40); img.write(gi + 0x2c, struct.pack('<I', tb)); infos.append(gi)
    arr = img.alloc(4 * max(1, len(infos)))
    for k, gi in enumerate(infos): img.w32(arr + 4 * k, gi)
    img.call(0x00457940, [arr, len(infos)])
    got = [infos.index(img.r32(arr + 4 * k)) for k in range(len(infos))]
    if got != order: bad += 1
print('sort_gi_list', len(q['sort_gi_list']), 'differ', bad)

# atan2: server ___libm_sse2_atan2 vs t6mp 0x00a749c8 (xmm0 = y, xmm1 = x)
from unicorn.x86_const import UC_X86_REG_XMM0
at = load('atan2.json.gz')
bad = 0
for ys, xs, rs in at:
    img.reset_heap()
    img.uc.reg_write(UC_X86_REG_XMM0, int(ys, 16))
    img.uc.reg_write(UC_X86_REG_XMM0 + 1, int(xs, 16))
    # T6mpImage.call does not clear xmm
    img.call(0x00a749c8)
    r = img.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffffffffffff
    if '%016x' % r != rs and not (rs[-15:] == rs[-15:] and ((int(rs, 16) >> 52) & 0x7ff) == 0x7ff and ((r >> 52) & 0x7ff) == 0x7ff and (int(rs, 16) & 0xfffffffffffff) != 0 and (r & 0xfffffffffffff) != 0):
        bad += 1
        if bad < 4: print(ys, xs, rs, '%016x' % r)
print('atan2', len(at), 'differ', bad)

# do_gjk_collide: server 0x00909d50 vs t6mp 0x00a101d0 over lane G's scenarios
VT = {'aabb': 0xc197e4, 'brush': 0xbd75f4, 'partition': 0xbdfc8c, 'cyl': 0xc259c4}
img.call(0x006f2450, regs={'ecx': 0x2be29c0})
sc = load('gjk_collide.json.gz')
F = lambda f: struct.unpack('<I', struct.pack('<f', f))[0]
def mat(w):
    a = img.alloc(64); img.wf(a, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, w[0], w[1], w[2], 1); return a
bad_calls = bad_fields = n = 0
firstbad = None
for s in sc:
    img.reset_heap()
    c = img.alloc(0x80); img.w32(c, VT['cyl'])
    pm, px = img.alloc(16), img.alloc(16)
    img.wfbits(pm, *s['mins']); img.wfbits(px, *s['maxs'])
    img.call(0x006d9280, [pm, px, F(0.5), c])
    img.w32(c + 0x78, s['mode'])
    g = s['geom']
    if g['kind'] == 'aabb':
        o = img.alloc(0x80); img.w32(o, VT['aabb']); img.wfbits(o + 0x50, *g['center']); img.wfbits(o + 0x60, *g['dims']); img.w32(o + 0x70, img.alloc(0x60))
    elif g['kind'] == 'brush':
        o = img.alloc(0x60); img.w32(o, VT['brush']); verts = img.alloc(12 * len(g['verts']))
        for i, v in enumerate(g['verts']): img.wfbits(verts + 12 * i, *v)
        img.w32(o + 0x50, len(g['verts'])); img.w32(o + 0x54, verts); img.w32(o + 0x58, img.alloc(0x60))
    else:
        o = img.alloc(0x70); img.w32(o, VT['partition']); verts = img.alloc(12 * len(g['pool']))
        for i, v in enumerate(g['pool']): img.wfbits(verts + 12 * i, *v)
        inds = img.alloc(2 * len(g['inds'])); img.write(inds, struct.pack('<%dH' % len(g['inds']), *g['inds']))
        img.w32(o + 0x50, len(g['inds'])); img.w32(o + 0x54, verts); img.w32(o + 0x58, inds)
    ci = img.alloc(0x80); img.w32(ci + 0x74, 1); img.w32(ci + 0x78, 2)
    for call in s['calls']:
        info = img.alloc(0x3a0); d = img.alloc(0x50)
        img.wf(d, *[struct.unpack('<f', struct.pack('<I', b))[0] for b in call['move']], 0)
        img.wf(d + 0x10, 0, 0, 0, 0)
        img.wf(d + 0x20, struct.unpack('<f', struct.pack('<I', call['start']))[0], struct.unpack('<f', struct.pack('<I', call['end']))[0])
        img.w32(d + 0x28, c); img.w32(d + 0x2c, o)
        img.w32(d + 0x30, mat([struct.unpack('<f', struct.pack('<I', b))[0] for b in call['origin']]))
        img.w32(d + 0x34, mat([0, 0, 0]))
        img.w32(d + 0x38, ci if s['useCache'] else 0)
        img.wf(d + 0x3c, struct.unpack('<f', struct.pack('<I', s['radius']))[0], 0.0, 0.125)
        img.write(d + 0x48, b'\x00\x01')
        img.wfbits(ci, *call['cacheBefore'])
        r = img.call(0xa101d0, [d], regs={'ecx': info}) & 0xff
        n += 1
        a, b2 = img.rbits(info, 0x3a0 // 4), img.rbits(ci, 0x80 // 4)
        if r != call['result']: bad_calls += 1
        elif a != call['info'] or b2 != call['cacheAfter']:
            bad_fields += 1
            if firstbad is None:
                firstbad = [i for i, (x, y) in enumerate(zip(a, call['info'])) if x != y][:6]
print('do_gjk_collide', n, 'result differs', bad_calls, 'fields differ', bad_fields, firstbad)
