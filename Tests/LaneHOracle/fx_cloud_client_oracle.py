"""Unchanged t6mp0080dd40 cloud packet assembly, including real placement.

No hooks, patches or intercepted owner calls. A real scratch frontend allocation
is bound at the original frontEndDataOut pointer; the routine writes its genuine
64-byte cloud record. Renderer distribution buffers are outside this contract.
"""
import json
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
draw, state, elem, definition, velocity, frontend = [t.alloc(n) for n in (128, 128, 64, 300, 12, 0xa0000)]
t.w32(0x343e400, frontend)
t.w32(draw + 0x2c, elem)
t.w32(draw + 0x30, definition)
t.w32(draw + 0x48, 3)
t.wf(state, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1)
t.wf(state + 0x4c, 11, 17, 23)
t.wf(state + 0x58, 2, 3)
t.wf(state + 0x64, 1000)
t.w32(state + 0x70, 0x80604020)
t.wf(velocity, .6, 0, .8)
for lane in range(3):
    t.wf(definition + 0x60 + lane * 8, [.1, -.2, .3][lane], [.4, .5, -.6][lane])
    t.wf(definition + 0x78 + lane * 8, [.001, -.002, .003][lane], [.0004, .0005, -.0006][lane])
rows = []
for seed in (0, 31, 200, 478):
    for base, amplitude in ((-10, 0), (1, 0), (40, 160), (1024, 0), (2000, 300), (0, 2147483647)):
        for rest, elapsed, scale, flags in ((255, 250, 2, 0), (32, 600, -2, 0x400000)):
            t.w32(state + 0x60, seed)
            t.wf(state + 0x68, elapsed)
            t.write(elem + 2, bytes([rest]))
            t.w32(definition, flags)
            t.w32(definition + 0x110, base)
            t.w32(definition + 0x114, amplitude)
            t.call(0x80dd40, [draw, velocity, struct.unpack('<I', struct.pack('<f', scale))[0]], regs={'edi': state})
            cloud = frontend + (0x26b0 + 3) * 64
            image = t.read(cloud, 64)
            count, offset = struct.unpack_from('<HH', image, 56)
            assert 1 <= count <= 1024 and offset + count <= 1024
            rows.append(dict(seed=seed, base=base, amplitude=amplitude, rest=rest,
                             elapsed=elapsed, scale=scale, flags=flags,
                             packet=list(struct.unpack('<16I', image))))
path = os.path.join(os.path.dirname(__file__), 'Data', 'fx_cloud_client.json')
with open(path, 'w', encoding='utf-8') as f:
    json.dump(rows, f, indent=2)
print(f'{len(rows)} unchanged client cloud/placement transactions captured: {path}')
