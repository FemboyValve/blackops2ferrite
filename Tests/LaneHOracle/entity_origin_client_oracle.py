"""Unchanged client origin field callback and all callees, including real link.

The script VM has a real vector parameter. No code hooks, patched instructions,
or replacement callees are used. Contents-zero entities take the authentic
SV_LinkEntity -> CM_UnlinkEntity path; an empty sector record is legitimate.
"""
import base64, json, os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
rows = []
vectors = [(0., -0., 0.), (10.25, -20.5, 30.75), (-100000., .00001, 8192.5),
           (1.401298464324817e-45, -1.401298464324817e-45, -0.)]
for linked in (0, 1, 255):
    for index, vector in enumerate(vectors):
        t.reset_heap()
        ent = t.alloc(0x31c); value = t.alloc(12); top = t.alloc(8)
        image = bytearray((i * 17 + 31) & 255 for i in range(0x31c))
        struct.pack_into('<I', image, 0, 610)
        image[0xf8] = linked; image[0xf9] = 0
        for offset in (0x118, 0x154, 0x158, 0x15c, 0x160):
            struct.pack_into('<I', image, offset, 0)
        # Ordinary non-brush box and integer angles, independent of stale trajectory.
        struct.pack_into('<3f', image, 0x100, -2., -3., -4.)
        struct.pack_into('<3f', image, 0x10c, 2., 3., 4.)
        struct.pack_into('<3f', image, 0x140, 0., 0., 0.)
        t.write(ent, image); t.wf(value, *vector); t.w32(top, 4); t.w32(top + 4, value)
        t.w32(0x2e1a5e0, top); t.w32(0x2e1a5ec, 1)
        t.write(0x28e7d98 + 610 * 32, bytes(32))
        t.call(0x5e0350, [ent, 12345])
        rows.append(dict(linked=linked, vector=t.rbits(value, 3),
            before=base64.b64encode(image).decode(),
            after=base64.b64encode(t.read(ent, 0x31c)).decode()))
with open(sys.argv[1], 'w') as f:
    json.dump(dict(cases=rows), f, separators=(',', ':'))
print('unchanged client origin setter and complete callees:', len(rows))
