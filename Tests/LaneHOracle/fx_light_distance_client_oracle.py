"""Unchanged complete client0080dc40 distance fade, real FX camera/definition.

Literal outputs are independent of the managed publication adapter.
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_XMM0

t = T6mpImage()
draw, definition, camera, position = [t.alloc(256) for _ in range(4)]
t.w32(draw + 0x30, definition)
t.w32(draw + 0x38, camera)
cases = [((0, 0), (0, 0), (50, 0, 0), 1.),
         ((10, 20), (0, 0), (20, 0, 0), .5),
         ((0, 0), (10, 20), (20, 0, 0), .5),
         ((10, 20), (0, 0), (10, 0, 0), 1.),
         ((10, 20), (0, 0), (30, 0, 0), 0.),
         ((0, 0), (10, 20), (30, 0, 0), 1.),
         ((10, 20), (0, 0), (12, 16, 0), .5),
         ((10, 20), (10, 20), (20, 0, 0), .5)]
for fade_in, fade_out, delta, expected in cases:
    t.wf(definition + 0x14, *fade_in, *fade_out)
    t.wf(camera, 100, 200, 300)
    t.wf(position, *[value + base for value, base in zip(delta, (100, 200, 300))])
    t.call(0x80dc40, regs={'esi': draw, 'edx': position})
    actual = struct.unpack('<f', struct.pack('<I', t.uc.reg_read(UC_X86_REG_XMM0) & 0xffffffff))[0]
    assert actual == expected, (fade_in, fade_out, actual, expected)
    print('actual0080dc40', fade_in, fade_out, delta, actual, 'PASS')
print('light source distance fade: 8 PASS')
