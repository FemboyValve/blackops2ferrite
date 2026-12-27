"""Unchanged t6mp avoidance pool, neighbor admission, full velocity solver and brush closest point.

The solver executes its real instructions, with static avoidance disabled (retail image default).
No image byte patches or solver substitutes. Controlled input agents are the fixtures.
This is function evidence, not full-match acceptance.
"""
import os
import sys
import struct
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_ECX

bits = lambda v: struct.unpack('<I', struct.pack('<f', v))[0]
t = T6mpImage()
POOL = 0x21b2a60
assert t.read(0x21b3de0, 1) == b'\0', 'retail static-avoidance initialized value'
t.call(0x6a0d20)
assert t.r32(0x21b2a58) == 0
assert all(t.r32(POOL + i * 52 + 44) == 1023 for i in range(96))
d = t.fake_dvar(1, 0)
t.w32(d + 0x18, 1)
t.w32(0x2366a00, d)
for i in range(96):
    result = t.call(0x485480, [i, bits(i), 0, 0, bits(30), bits(2), bits(100), 0]) & 255
    assert result == i
assert (t.call(0x485480, [96, 0, 0, 0, bits(30), bits(2), bits(100), 0]) & 255) == 97
t.call(0x42ea20, [5])
assert t.r32(0x21b2a58) == 95
assert (t.call(0x485480, [7, 0, 0, 0, bits(50), bits(2), bits(400), 1]) & 255) == 5
t.call(0x6502e0, [5])
assert t.r32(POOL + 5 * 52 + 48) == 3
t.call(0x4f54f0, [5, bits(1), bits(2), bits(3), bits(4), bits(5), bits(6)])
assert t.rf(POOL + 5 * 52, 3) == [1, 2, 3]
assert t.rf(POOL + 5 * 52 + 24, 4) == [4, 5, 4, 5]
assert t.r32(POOL + 5 * 52 + 48) == 1
print('native pool/lifecycle PASS')

def agent(pos, vel, preferred, radius=30, maximum=100, flags=0):
    a = t.alloc(52)
    t.wf(a, *pos, radius, maximum, 2, *vel, *preferred)
    t.w32(a + 40, 1); t.w32(a + 44, 0); t.w32(a + 48, flags)
    return a

cases = [
    ('unconstrained', (0, 0), (70, 40), []),
    ('speed_cap', (0, 0), (200, 0), []),
    ('head_on', (80, 0), (100, 0), [((120, 0, 0), (-80, 0), 0)]),
    ('stubborn', (80, 0), (100, 0), [((120, 0, 0), (-80, 0), 1)]),
    ('crossing', (60, 0), (100, 0), [((80, 80, 0), (0, -60), 0)]),
    ('overlap', (60, 0), (100, 0), [((20, 0, 0), (0, 0), 0)]),
    ('coincident', (60, 0), (100, 0), [((0, 0, 0), (0, 0), 0)]),
    ('two', (80, 0), (100, 0), [((120, 0, 0), (-80, 0), 0), ((0, 80, 0), (0, -60), 1)]),
]
expected = [[1116471296, 1109393408], [1120403456, 0], [1117126656, 1110258816],
            [1113325569, 1117512307], [1109416964, 1096601597], [3253731328, 0],
            [1120403456, 0], [1117126656, 1110258816]]
for case_index, (name, velocity, preferred, others) in enumerate(cases):
    a = agent((0, 0, 0), velocity, preferred)
    entries = [agent(p, v, (0, 0), flags=f) for p, v, f in others]
    pointers = t.alloc(max(4, 4 * len(entries)))
    for i, entry in enumerate(entries): t.w32(pointers + i * 4, entry)
    t.call(0x481180, [a, pointers, len(entries)])
    assert t.rbits(a + 24, 2) == expected[case_index], name
    print(name, t.rf(a + 24, 2), t.rbits(a + 24, 2))

# Actual stored-order side projection, not an analytic nearest-point substitute.
brush = t.alloc(80); sides = t.alloc(24); plane0 = t.alloc(16); plane1 = t.alloc(16)
t.wf(brush, -10, -20, -30); t.wf(brush + 16, 10, 20, 30)
t.w32(brush + 28, 2); t.w32(brush + 32, sides)
t.w32(sides, plane0); t.w32(sides + 12, plane1)
t.wf(plane0, .6, .8, 0, 5); t.wf(plane1, 0, 1, 0, 2)
point = t.alloc(12); result = t.alloc(12)
t.wf(point, 40, 40, -50)
t.call(0x6f4ee0, [point, brush, result])
assert t.rbits(result, 3) == [3192704256, 1073741824, 3253731328]
print('closest_stored_sides', t.rf(result, 3), t.rbits(result, 3))

t.call(0x6a0d20)
mine = agent((0, 0, 0), (0, 0), (100, 0))
t.write(POOL, t.read(mine, 52))
for i in range(1, 41):
    other = agent((10, 0, 0), (0, 0), (0, 0))
    t.write(POOL + i * 52, t.read(other, 52))
    t.w32(POOL + i * 52 + 44, i)
output = t.alloc(128)
assert t.call(0x5c8ad0, [POOL, output, 0x1fe]) == 32
assert [t.r32(output + i * 4) for i in range(32)] == [POOL + i * 52 for i in range(1, 33)]
t.wf(POOL + 52, 200, 0, 0)
t.wf(POOL + 104, 10, 0, 90)
t.w32(POOL + 156 + 48, 2)
t.w32(POOL + 208 + 40, 0)
assert t.call(0x5c8ad0, [POOL, output, 0x1fe]) == 32
assert [t.r32(output + i * 4) for i in range(32)] == [POOL + i * 52 for i in range(5, 37)]
print('native neighbors ordered32 + strict distance/Z + disable + priority PASS')

entity = t.alloc(0x31c); bot = t.alloc(0x510)
t.w32(bot, entity); t.wf(entity + 0x134, 0, 0, 0)
lookahead = t.alloc(12); avoided = t.alloc(12)
trace_calls = []
trace_result = [1, False]
def trace_boundary(uc, address, size, user):
    if address != 0x5cae50: return
    sp = uc.reg_read(UC_X86_REG_ESP)
    result, start, end = [t.r32(sp + offset) for offset in (4, 8, 12)]
    assert t.r32(sp + 24) == 0x20000
    assert t.rf(start + 8) == [18] and t.rf(end + 8) == [27]
    trace_calls.append(1)
    t.write(result, bytes(64)); t.wf(result + 16, trace_result[0])
    t.write(result + 43, bytes([int(trace_result[1])]))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp)); uc.reg_write(UC_X86_REG_ESP, sp + 4)
t.uc.hook_add(UC_HOOK_CODE, trace_boundary)
for x, fraction, solid, expected_result, expected_calls in [(15, 0, True, 1, 0),
    (16, 1, True, 0, 1), (40, .5, False, 0, 1), (60, .5, False, 1, 1), (16, 1, False, 1, 1)]:
    t.wf(lookahead, 0, 0, 0); t.wf(avoided, x, 0, 9)
    trace_result[:] = [fraction, solid]; before = len(trace_calls)
    actual = t.call(0x81f1d0, [lookahead], regs={'edi': bot, 'esi': avoided}) & 255
    assert actual == expected_result and len(trace_calls) - before == expected_calls
print('native avoid trace admission5 boundary fixtures PASS; external CM trace controlled, no image patches')

# Execute actual static ORCA math and its actual nearest-point call. Only supply
# the brush visitor's external collision selection at its call boundary.
static_brush = t.alloc(80)
t.wf(static_brush, 20, -100, -100); t.wf(static_brush + 16, 30, 100, 100)
static_calls = []
def static_visitor_boundary(uc, address, size, user):
    if address != 0x5887d0: return
    sp = uc.reg_read(UC_X86_REG_ESP); visitor = uc.reg_read(UC_X86_REG_ECX)
    minimum, maximum = t.r32(sp + 4), t.r32(sp + 8)
    assert t.rf(minimum, 3) == [-100, -100, -70]
    assert t.rf(maximum, 3) == [100, 100, 130]
    assert t.r32(sp + 12) == 0x211
    t.w32(visitor + 0x884, 1); t.w32(visitor + 0x888, static_brush)
    static_calls.append(1)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp)); uc.reg_write(UC_X86_REG_ESP, sp + 16)
t.uc.hook_add(UC_HOOK_CODE, static_visitor_boundary)
static_agent = agent((0, 0, 0), (0, 0), (100, 0))
planes = t.alloc(512); count = t.alloc(4)
t.call(0x4a26e0, [static_agent, bits(.5), planes, count])
assert static_calls == [1] and t.r32(count) == 1
assert t.rbits(planes, 4) == [bits(25), 0, bits(-0.0), bits(1)]
print('native static ORCA point/direction PASS; external source brush visit controlled')
print('unchanged client avoidance oracle PASS; static visitor publication and gameplay acceptance separate')
