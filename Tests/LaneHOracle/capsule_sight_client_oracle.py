"""Execute unchanged retail t6mp capsule triangle, edge and vertex routines.

Uses the existing isolated-image harness and its T6MP_EXE override. No native
instructions or callees are replaced. These fixtures authenticate narrow CM
math; they do not establish map traversal or whole-game acceptance.
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

CASES = [
    ('face', (2, 2, 10), (2, 2, -10), 1, 0x3eb00000, False),
    ('back', (2, 2, -10), (2, 2, 10), 1, 0x3f800000, False),
    ('start', (2, 2, 2.5), (2, 2, -10), 1, 0, True),
    ('far', (20, 20, 10), (20, 20, -10), 1, 0x3f800000, False),
    ('edge', (5, -.5, 10), (5, -.5, -10), 1, 0x3eb30032, False),
    ('vertex', (-.5, -.5, 10), (-.5, -.5, -10), 1, 0x3eb66666, False),
    ('clipped', (2, 2, 10), (2, 2, -10), .1, 0x3dcccccd, False),
    ('ceiling', (2, 2, -10), (2, 2, 10), 1, 0x3eb00000, False),
]

t = T6mpImage()
assert t.rf(0xbdd87c)[0] == .125  # PT_AC_EPS
assert t.rf(0xc6bca8)[0] == 1
for name, start, end, limit, expected, start_solid in CASES:
    t.reset_heap()
    work, trace = t.alloc(0x150), t.alloc(0x40)
    verts, indices, walk_bits = t.alloc(36), t.alloc(6), t.alloc(4)
    if name == 'ceiling':
        t.wf(verts, 0, 0, 0, 10, 0, 0, 0, 10, 0)
    else:
        t.wf(verts, 0, 0, 0, 0, 10, 0, 10, 0, 0)
    t.write(indices, struct.pack('<3H', 0, 1, 2))
    t.w32(0x2531d70, verts)  # cm.verts
    t.w32(0x2531d7c, walk_bits)  # cm.triEdgeIsWalkable
    t.w32(walk_bits, 7)
    delta = [end[i] - start[i] for i in range(3)]
    t.wf(work, *delta)
    t.wf(work + 0x80, *start)
    t.wf(work + 0xb4, sum(x * x for x in delta))  # deltaLenSq
    t.wf(work + 0xc0, 1, 2)  # radius, offsetZ
    t.wf(trace + 0x10, limit)
    # Actual client ABI: eax=indices, ecx=trace, stack=(work, triIndex).
    # This also executes actual Edge00881d10 / Vertex00882110 as required.
    t.call(0x882310, [work, 0], regs={'eax': indices, 'ecx': trace})
    actual = t.r32(trace + 0x10)
    assert actual == expected, (name, hex(actual), hex(expected))
    assert bool(t.read(trace + 0x2b, 1)[0]) == start_solid, name
    print('actual00882310', name, 'fraction_bits=%08x' % actual,
          'normal=', t.rf(trace, 3), 'startsolid=', start_solid, 'PASS')
print('capsule sight native fixtures: 8 PASS (unchanged client instructions)')
