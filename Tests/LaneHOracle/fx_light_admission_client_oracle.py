"""Original complete t6mp00726240 scene gates and shared admission counter.

No function body is replaced. The full-capacity diagnostic is also executed.
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_XMM0, UC_X86_REG_XMM1

t = T6mpImage()
bits = lambda value: struct.unpack('<I', struct.pack('<f', value))[0]
origin = t.alloc(12)
t.wf(origin, 1, 2, 3)
t.w32(0x35cf1e0, 0x12345678)
cases = [(False, True, 10., 0, 0), (True, False, 10., 0, 0),
         (True, True, 0., 0, 0), (True, True, -1., 0, 0),
         (True, True, float('nan'), 0, 1), (True, True, 10., 31, 32),
         (True, True, 10., 32, 32)]
for registered, world, radius, before, expected in cases:
    t.write(0x3607551, bytes([registered]))
    t.w32(0x35cf280, int(world))
    t.w32(0x3574bfc, before)
    t.call(0x726240, [origin, bits(radius), bits(1), bits(1), bits(1), bits(1)])
    assert t.r32(0x3574bfc) == expected
    if radius != radius:
        assert t.r32(0x3574aa0 + 0x160 + 0x2c) == 0x461c4000
    print('actual00726240 admission', registered, world, radius, before, expected, 'PASS')
print('omni light original admission: 7 PASS')

# Authenticate the composed test fixture: color amplitude is the alternate
# endpoint, not an additive delta. Both endpoints must be white to isolate fade.
samples, lerp, inverse = t.alloc(96), t.alloc(4), t.alloc(4)
for offset in (0, 24, 48, 72):
    t.w32(samples + offset, 0xffffffff)
t.wf(lerp, .1)
t.wf(inverse, 1 - struct.unpack('<f', struct.pack('<f', .1))[0])
random = t.rf(0xc70b7c)[0]  # actual randomTable[seed0 +23]
random_inverse = struct.unpack('<f', struct.pack('<f', 1 - random))[0]
t.uc.reg_write(UC_X86_REG_XMM0, sum(bits(random) << (lane * 32) for lane in range(4)))
t.uc.reg_write(UC_X86_REG_XMM1, sum(bits(random_inverse) << (lane * 32) for lane in range(4)))
t.call(0x80e640, [inverse], regs={'eax': samples, 'ecx': lerp})
color = struct.unpack('<4f', t.uc.reg_read(UC_X86_REG_XMM0).to_bytes(16, 'little'))
assert color == (255.,) * 4, color
for label, alpha, expected in [('distance half', 127 / 255, 1098841855),
                               ('unflagged visible', 1., 1107296256),
                               ('occlusion half', 127 / 255, 1098841855)]:
    t.w32(0x3574bfc, 0)
    t.call(0x726240, [origin, bits(100), bits(1), bits(1), bits(1), bits(alpha)])
    assert t.rbits(0x3574aa0 + 0x160 + 0x58, 3) == [expected] * 3
    print('original0080e640/00726240 composed color', label, color, hex(expected), 'PASS')
print('composed light radiance: 3 PASS')
