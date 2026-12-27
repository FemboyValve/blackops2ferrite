"""Execute the unchanged retail CG_InterpolateEntityPosition angle wrap cases.

Only snapshot/cgame/centity inputs are supplied; no code or math helpers replaced.
Run with the existing ViewOracle Python dependencies and T6MP_EXE environment.
"""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
cg, cent, previous, current = t.alloc(0x90000), t.alloc(0x380), t.alloc(0x100), t.alloc(0x100)
t.w32(cg + 0x24, previous)
t.w32(cg + 0x28, current)
t.w32(previous + 8, 1000)
t.w32(current + 8, 1050)
t.wf(cg + 0x48084, .5)
t.w32(cent + 0x1dc, 18)
t.write(cent + 0x2b4, b'\x04\x00')
for a, b, expected in [(350, 10, 0x43b40000), (10, 350, 0x36c00000), (0, 180, 0xc2b40000)]:
    t.wf(cent + 0x198, a, a, a)
    t.wf(cent + 0x218, b, b, b)
    t.call(0x7a0000, [0], regs={'eax': cg, 'esi': cent})
    actual = t.rbits(cent + 0x38, 3)
    assert actual == [expected] * 3, (a, b, actual)
    print(f'{a}->{b}: {actual[0]:08x} PASS')
local, parent, result = t.alloc(48), t.alloc(48), t.alloc(48)
t.wf(local, 1.25,-2.5,3.75,-4.5,5.25,-6.75,7.5,-8.25,9.5,10.25,-11.5,12.75)
t.wf(parent, -13.25,14.5,-15.75,16.25,-17.5,18.75,-19.25,20.5,-21.75,22.25,-23.5,24.75)
t.call(0x6bf3e0, [local, parent, result])
expected = [0xc3016000,0x430ac000,0xc3142000,0x43897000,0xc393c000,0x439e1000,
            0xc3d02800,0x43dff000,0xc3efb800,0xc4087800,0x4412f000,0xc41d6800]
assert t.rbits(result, 12) == expected
print('MatrixMultiply43_6bf3e0: 12 exact source words PASS')
