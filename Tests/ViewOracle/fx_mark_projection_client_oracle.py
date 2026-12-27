"""Complete unchanged client mark clipping and clip-plane construction.

Actual 007530d0 uses ECX output, EDX plane and stack count/input. Actual
00754850 uses EAX planes, ECX axes and stack origin/radius. No hooks.
"""
import hashlib
import json
import os
import random
import struct
import sys
from pathlib import Path
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP


def run():
    t = T6mpImage(); rng = random.Random(0x7530d0)
    inputs, outputs, plane = t.alloc(15 * 24), t.alloc(15 * 24), t.alloc(16)
    origin, axes, planes = t.alloc(12), t.alloc(36), t.alloc(0xb4)
    rows = []
    for index in range(128):
        vertices = [[rng.randrange(-128, 128) / 16 for _ in range(6)] for _ in range(3 + index % 8)]
        p = [1, 0, 0, 0] if index < 64 else [rng.randrange(-10, 11) / 8 for _ in range(4)]
        if index < 16:
            for i, vertex in enumerate(vertices): vertex[0] = [-.501, -.5, -.499, 0, .499, .5, .501, 1][(i + index) % 8]
        t.wf(inputs, *(value for v in vertices for value in v)); t.wf(plane, *p)
        count = t.call(0x7530d0, [len(vertices), inputs], regs={'ecx': outputs, 'edx': plane})
        rows.append(dict(vertices=vertices, plane=p, output=t.rbits(outputs, count * 6), count=count))
    plane_rows = []
    for index in range(48):
        center = [rng.randrange(-1000, 1001) / 32 for _ in range(3)]
        basis = [[rng.randrange(-16, 17) / 16 for _ in range(3)] for _ in range(3)]
        radius = [0, .01, .5, 1, 17, 512][index % 6]
        t.wf(origin, *center); t.wf(axes, *(value for row in basis for value in row))
        radius_bits = struct.unpack('<I', struct.pack('<f', radius))[0]
        t.call(0x754850, [origin, radius_bits], regs={'eax': planes, 'ecx': axes})
        plane_rows.append(dict(origin=center, axes=basis, radius=radius, output=t.rbits(planes, 24), count=t.r32(planes + 0xb0)))
    target = Path(__file__).parent / 'Data/fx_mark_projection_client.json'
    target.write_text(json.dumps(dict(imageSha256=hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),
        routines=['007530d0', '00754850'], hooks=[], completeBodies=True, clipping=rows, planes=plane_rows), indent=2))
    print(f'{len(rows)} clipping and {len(plane_rows)} clip-plane complete unchanged client transactions; no hooks.')


if __name__ == '__main__': run()
