"""Actual t6mp authored trail splitting and basis compression.

The scheduler bytes execute unchanged. Only its allocation/culling boundary is
intercepted to record the requested frame, timestamp and distance. This proves
scheduling math, not allocator, culling, renderer or whole-game acceptance.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
src, dst = t.alloc(24), t.alloc(6)
for values, expected in [
    ((0, 1, -1, .5, -.5, 2), (0, 127, -127, 63, -63, 127)),
    ((-2, .01, -.01, 1.01, -1.01, 0), (-128, 1, -1, 127, -128, 0)),
]:
    t.wf(src, *values)
    t.call(0x8178f0, regs={'eax': dst, 'edx': src})
    actual = struct.unpack('6b', t.read(dst, 6))
    assert actual == expected, (actual, expected)
    print('actual008178f0', values, actual, 'PASS')

definition, topology = t.alloc(292), t.alloc(28)
frame0, frame1 = t.alloc(28), t.alloc(28)
t.w32(definition + 0x100, topology)
t.w32(topology + 8, 10)
t.wf(frame0, 0, 0, 0, 1, 0, 0, 0)
t.wf(frame1, 0, 0, 0, 1, 30, 0, 0)
observed = []

def capture(uc, address, size, data):
    if address != 0x5a6670:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    args = [t.r32(sp + 4 + i * 4) for i in range(9)]
    observed.append((args[7], t.rf(sp + 36)[0], t.rf(args[6] + 16, 3)))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

hook = t.uc.hook_add(UC_HOOK_CODE, capture)
bits = lambda f: struct.unpack('<I', struct.pack('<f', f))[0]
for start, end, duration, expected in [(0, 30, 90, [30, 60]), (5, 10, 10, []), (5, 10.5, 55, [50])]:
    observed.clear()
    t.call(0x817940, [0, 0, 0, 0, 0, definition, 0, bits(start), bits(end)],
           regs={'edi': frame0, 'esi': frame1, 'ecx': duration})
    assert [item[0] for item in observed] == expected, observed
    print('actual00817940', start, end, duration, observed, 'PASS')
t.uc.hook_del(hook)

# Observe the unchanged native trail update after its real SetupUpdate returns.
# Stored ring sequence affects drawing, but this update passes sequence zero.
system, effect, effect_def = t.alloc(0x300), t.alloc(0xc0), t.alloc(64)
trail, ring, elem = t.alloc(12), t.alloc(32), t.alloc(292)
t.write(effect + 0xae, struct.pack('<H', 17))
t.write(effect_def + 8, struct.pack('<h', 1)); t.w32(effect_def + 0x1c, elem)
t.w32(elem + 0x30, 100); t.w32(elem + 0x34, 100)
t.write(elem + 0xb8, b'\x05'); t.w32(ring + 0x10, 1000)
updates = []

def observe_update(uc, address, size, data):
    if address == 0x81a4f3:
        update = t.r32(uc.reg_read(UC_X86_REG_ESP) + 32)
        updates.append((t.r32(update + 0x44), t.r32(update + 0x48),
                        t.rf(update + 0x4c)[0], t.r32(update + 0x54)))

hook = t.uc.hook_add(UC_HOOK_CODE, observe_update)
for sequence in (0, 1, 23, 255):
    updates.clear(); t.write(ring + 0x1e, bytes([sequence]))
    t.call(0x81a4a0, [system, effect, effect_def, 1000], regs={'ecx': trail, 'esi': ring, 'edx': 2000})
    assert updates == [(59, 0, 129.0, 1129)], updates
    print('actual0081a4a0 stored sequence', sequence, updates, 'PASS')
t.uc.hook_del(hook)

# Native authored cross-section expansion (unmodified, including native x87
# sine/cosine and all packed-vertex stores); XYZ is asserted independently.
topology, authored, segment, vertices = t.alloc(28), t.alloc(40), t.alloc(60), t.alloc(64)
t.w32(topology + 12, 2); t.w32(topology + 16, authored)
t.wf(authored, 1, 1, 1, 0, .25); t.wf(authored + 20, -1, -1, 0, 1, .75)
t.w32(segment, topology); t.wf(segment + 4, 10, 20, 30)
t.wf(segment + 16, 0, 1, 0, 0, 0, 1, 0, 2, 3, 1.5)
t.w32(segment + 56, 0xaabbccdd)
t.call(0x80c8b0, regs={'esi': segment, 'eax': vertices})
assert t.rf(vertices, 3) == [10, 22, 27] and t.rf(vertices + 32, 3) == [10, 18, 33]
print('actual0080c8b0 authored vertices', t.rf(vertices, 3), t.rf(vertices + 32, 3), 'PASS')

def capture_loop(uc, address, size, data):
    if address != 0x6958b0:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    args = [t.r32(sp + 4 + i * 4) for i in range(10)]
    observed.append((args[7], args[9], t.rf(args[6] + 16, 3)))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

t.w32(definition + 4, 10)
t.w32(definition + 8, 4)
hook = t.uc.hook_add(UC_HOOK_CODE, capture_loop)
for start, end, expected in [(0, 30, [(10, 1), (20, 2), (30, 3)]),
                             (10, 30, [(20, 2), (30, 3)]), (30, 40, [])]:
    observed.clear()
    t.call(0x817d50, [0, 0, 0, 0, definition, 0, frame1, 0, start, end], regs={'edi': frame0})
    assert [(x[0], x[1]) for x in observed] == expected, observed
    print('actual00817d50', start, end, observed, 'PASS')
t.uc.hook_del(hook)
