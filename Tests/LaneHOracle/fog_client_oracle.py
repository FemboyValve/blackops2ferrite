"""Unmodified client game-fog setter/getter and transition owner.

No instruction patches or intercepted calls. R_UpdateFrameFog/world-volume
selection and shader constant publication are not exercised by this fixture.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
base = 0x360c374
bits = lambda f: struct.unpack('<I', struct.pack('<f', f))[0]
out = t.alloc(17 * 4)
# Local client followed by the authentic setter's 17 scalar arguments.
values = [10., .25, .5, .75, .125, .25, 12., 2.,
          .125, .25, .5, 1., 0., 0., 15., 45., .9]
t.call(0x74b580, [0] + [bits(value) for value in values])
t.call(0x74b670, [out])
expected = [10., 8., 12., 4., .25, .5, .75, 2.,
            .125, .25, .5, 1., 0., 0., 15., 45., .9]
assert t.read(out, 68) == struct.pack('<17f', *expected)
target = t.read(base + 0x50, 0x50)
assert struct.unpack('<f', target[0x4c:0x50])[0] == 12.5
for density, transition in [(0., 250), (.2, 250), (.2, 0)]:
    current = bytearray([0xa5] * 0x50)
    struct.pack_into('<f', current, 0x1c, density)
    t.write(base + 0xa0, current)
    t.call(0x74b760, [0, 1, 1000, transition])
    assert t.read(base + 0xf0, 0x50) == (target if density == 0 else bytes(current))
    delivered = bytearray(target)
    times = (0, 0) if density == 0 or transition == 0 else (1000, 1000 + transition)
    struct.pack_into('<2i', delivered, 0, *times)
    assert t.read(base + 0x140, 0x50) == bytes(delivered)
    assert struct.unpack('<i', t.read(base + 0x1e0, 4))[0] == 1
print('original client fog: setter/getter full-image, zero-density snap, retained current transition, zero-duration snap PASS')
