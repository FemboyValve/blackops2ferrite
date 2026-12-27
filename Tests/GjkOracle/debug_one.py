import json, struct, sys
from unicorn import UC_HOOK_CODE
import probe_gjk as P
d = json.load(open('Data/gjk_collide.json'))
idx = int(sys.argv[1])
n = 0
for s in d:
    for c in s['calls']:
        n += 1
        if n == idx: S, C = s, c
h = P.Harness(); img = h.img
f = lambda b: struct.unpack('<f', struct.pack('<I', b))[0]
cyl = h.cylinder([f(b) for b in S['mins']], [f(b) for b in S['maxs']])
geom = h.geom(S['geom'])
img.w32(cyl + 0x78, S['mode'])
ci = img.alloc(0x80)
img.write(ci, struct.pack('<32I', *C['cacheBefore']))
info = img.alloc(0x3a0); dd = img.alloc(0x50)
img.wfbits(dd, *C['move']); img.wfbits(dd + 0x20, C['start'], C['end'])
img.w32(dd + 0x28, cyl); img.w32(dd + 0x2c, geom)
img.w32(dd + 0x30, h.mat([f(b) for b in C['origin']])); img.w32(dd + 0x34, h.mat([0, 0, 0]))
img.w32(dd + 0x38, ci if S['useCache'] else 0)
img.wfbits(dd + 0x3c, S['radius']); img.wf(dd + 0x40, 0.0, 0.125); img.write(dd + 0x48, b'\x00\x01')
def hook(uc, a, sz, u):
    if a == 0x9092b2:
        w = [struct.unpack('<f', uc.mem_read(info + o, 4))[0] for o in (0x1e0, 0x1e4, 0x1e8, 0x214, 0x50)]
        print('loop dir', w[:3], 'lower', w[3], 'lambda', w[4], 'wset', struct.unpack('<I', uc.mem_read(info+0x1fc,4))[0])
img.uc.hook_add(UC_HOOK_CODE, hook, begin=0x9092b2, end=0x9092b2)
print('result', img.call(P.DO_GJK_COLLIDE, args=[dd], ecx=info) & 0xff)
print('A', [struct.unpack('<3f', img.read(info+0xe0+16*i, 12)) for i in range(4)])
print('B', [struct.unpack('<3f', img.read(info+0x120+16*i, 12)) for i in range(4)])
print('M', struct.unpack('<16f', img.read(info, 64)))
print('rel', struct.unpack('<3f', img.read(info+0x40, 12)), 'origin', struct.unpack('<3f', img.read(info+0x90, 12)))
print('geom', S['geom']['kind'], [f(b) for b in S['geom'].get('center',[0,0,0])], [f(b) for b in S['geom'].get('dims',[0,0,0])])
print('origin', [f(b) for b in C['origin']], 'move', [f(b) for b in C['move']])
