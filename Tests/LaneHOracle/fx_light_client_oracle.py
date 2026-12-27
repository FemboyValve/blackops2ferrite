"""Unchanged t6mp00726240 omni-light publication, including real CRT pow.

Scene gates and inputs are controlled; no native function is replaced. This
authenticates source color/intensity/radius math, not renderer integration.
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
bits = lambda f: struct.unpack('<I', struct.pack('<f', f))[0]
origin = t.alloc(12)
t.wf(origin, 1, 2, 3)
t.write(0x3607551, b'\x01')
t.w32(0x35cf280, 1)
t.w32(0x35cf1e0, 0x12345678)
CASES = [
    (100, .01, .02, .03, .5, 100, [1011541464, 1019930072, 1024994402]),
    (100, .5, .25, 1, .5, 100, [1079717274, 1062232946, 1098907648]),
    (100000, 1, 1, 1, 2, 10000, [1115684864] * 3),
]
for radius, r, g, b, alpha, expected_radius, expected_rgb in CASES:
    t.w32(0x3574bfc, 0)
    t.call(0x726240, [origin, bits(radius), bits(r), bits(g), bits(b), bits(alpha)])
    record = 0x3574aa0 + 0x160
    assert t.r32(0x3574bfc) == 1
    assert t.read(record, 1) == b'\x05'
    assert t.rf(record + 0x20, 3) == [1, 2, 3]
    assert t.rf(record + 0x2c)[0] == expected_radius
    assert t.rbits(record + 0x58, 3) == expected_rgb
    assert t.rf(record + 0x64)[0] == 1
    assert t.r32(record + 0x150) == 0x12345678
    print('actual00726240', radius, r, g, b, alpha,
          'radius=', expected_radius, 'linear_rgb=', t.rf(record + 0x58, 3), 'PASS')
print('omni light native fixtures: 3 PASS (unchanged complete native routine)')
