"""Authenticated retail t6mp sound spawn, real queue, and consumer evidence.

00816c50/006da270/00424700/006d8d60/0062c240/004f5430 and
004106d0/004d7930/00535070 execute unchanged. Disabled audio cases have no
interception at all. Enabled audio captures ONLY the final 009151f0 device
submission boundary, after native alias hashing; this proves its ABI, not audio
device playback, renderer integration, or concurrent producer scheduling.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP, UC_X86_REG_EDI

t = T6mpImage()
system, shared = t.alloc(0x380), t.alloc(0x850)
types, actions = t.alloc(128), t.alloc(128 * 16)
definition, frame, alias_array = t.alloc(292), t.alloc(28), t.alloc(16)
aliases = [t.alloc(32) for _ in range(4)]
for i, alias in enumerate(aliases):
    t.write(alias, ('fx_test_alias_%d\0' % i).encode('ascii'))
    t.w32(alias_array + i * 4, alias)
t.w32(system + 0x360, types)
t.w32(system + 0x364, actions)
t.w32(system + 0x370, shared)
t.wf(definition + 0x38, 1, 2, 3, 4, 5, 6)

# Actual CG_SndEntHandle dependencies, with a real typed integer dvar.
cg, centities, dvar = t.alloc(0x70000), t.alloc(0x380 * 1024), t.alloc(0x80)
t.w32(0x0113f18c, cg)
t.w32(0x01140878, centities)
t.w32(0x02562bc0, dvar)
t.w32(dvar + 0x10, 6)
t.w32(0x02e3d884, 0)

def counters():
    return t.rbits(shared + 0x834, 3)

def reset(number=0):
    for offset in (0x834, 0x838, 0x83c):
        t.w32(shared + offset, number)
    t.write(types, bytes(128))
    t.write(actions, bytes(128 * 16))

def spawn(count, seed=0, flags=0, rotation=(0, 0, 0, 1)):
    t.w32(definition, flags)
    t.write(definition + 0xb9, bytes([count]))
    t.w32(definition + 0xc4, aliases[0] if count == 1 else alias_array)
    t.wf(frame, *rotation, 10, 20, 30)
    t.call(0x00816c50, [system, frame], regs={'esi': definition, 'edi': seed})

reset()
spawn(0)
assert counters() == [0, 0, 0] and t.read(actions, 2048) == bytes(2048)
print('actual00816c50 zero visuals: silent no action PASS')

cases = [
    (1, 0, 0, (0, 0, 0, 1), [0x4135df1f, 0x41c13745, 0x421c6845], 0),
    (4, 0, 0, (0, 0, 0, 1), [0x4135df1f, 0x41c13745, 0x421c6845], 3),
    (4, 0, 2, (0, 0, .70710677, .70710677), [0x40bb22ec, 0x41aaef8f, 0x421c6845], 3),
    (4, 17, 0, (0, 0, 0, 1), [0x4143b306, 0x41b8f7ad, 0x420d5f62], 3),
    (4, 255, 2, (.3, .4, .5, .70710677), [0x416a2bfe, 0x41ba75e5, 0x4216a024], 0),
]
for count, seed, flags, rotation, expected, chosen in cases:
    reset()
    spawn(count, seed, flags, rotation)
    assert counters() == [0, 1, 1]
    assert t.rbits(actions, 3) == expected
    assert t.r32(actions + 12) == aliases[chosen]
    assert t.read(types, 1) == b'\0'
    t.call(0x004106d0, [system])
    assert counters() == [1, 1, 1]
    print('actual sound count/seed/flags', count, seed, flags,
          'origin bits', [hex(v) for v in expected], 'alias', chosen, 'PASS')

# Raw alias pointer ownership: queued text observes asset memory, while origin
# was copied. Enabled submission below validates the resulting native hash.
reset()
spawn(1)
saved_origin = t.rbits(actions, 3)
t.wf(frame + 16, 999, 999, 999)
t.write(aliases[0], b'fx_test_alias\0')
assert t.rbits(actions, 3) == saved_origin
assert t.r32(actions + 12) == aliases[0]

submissions = []
def capture_device(uc, address, size, data):
    if address != 0x009151f0:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    submissions.append((uc.reg_read(UC_X86_REG_EDI), t.rbits(sp + 4, 13)))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

t.w32(0x02e3d884, 1)
hook = t.uc.hook_add(UC_HOOK_CODE, capture_device)
t.call(0x004106d0, [system])
t.uc.hook_del(hook)
t.w32(0x02e3d884, 0)
assert counters() == [1, 1, 1] and len(submissions) == 1
hash_value, arguments = submissions[0]
assert hash_value == 0x321df6cb
assert arguments == [0, 0x3f800000, 0x000803fe, actions, 0, 0, 0, 0, 0,
                     0x3f800000, 0x3e800000, 0x3f800000, 0x3dcccccd], arguments
print('actual consumer alias ownership + device boundary hash', hex(hash_value),
      'ABI bits', [hex(v) for v in arguments], 'PASS')

# Full real ring has 128 slots, rejects slot 129 without advancing any counter,
# and admits another producer after consumption. No intercepted queue helpers.
reset()
for _ in range(128):
    spawn(1)
assert counters() == [0, 128, 128]
saved = t.read(actions, 2048)
spawn(1)
assert counters() == [0, 128, 128] and t.read(actions, 2048) == saved
t.call(0x004106d0, [system])
assert counters() == [128, 128, 128]
spawn(1)
assert counters() == [128, 129, 129]
t.call(0x004106d0, [system])
assert counters() == [129, 129, 129]
print('actual 128 capacity/full rollback/reuse PASS')

reset(127)
spawn(1)
spawn(1)
assert counters() == [127, 129, 129]
assert t.r32(actions + 127 * 16 + 12) == aliases[0]
assert t.r32(actions + 12) == aliases[0]
# Unknown action types are consumed but not dispatched.
t.write(types + 127, b'\x7f')
t.call(0x004106d0, [system])
assert counters() == [129, 129, 129]
print('actual ring wrap + unknown action consumption PASS')

# Self-contained numeric fixtures for paired managed sound assertions. Spawn
# ranges: XYZ=(base1,amp2),(base3,amp4),(base5,amp6); offset radius=(7,2),
# height=(3,4); frame origin=(10,20,30). The original random table is untouched.
t.wf(definition + 0x50, 7, 2, 3, 4)
offset_cases = [
    (1, 17, 0, (0, 0, 0, 1), [0x4143b306, 0x41b8f7ad, 0x420d5f62], 0),
    (1, 255, 0, (0, 0, 0, 1), [0x413eecff, 0x41c9a1a1, 0x42170b4c], 0),
    (3, 0, 0, (0, 0, 0, 1), [0x4135df1f, 0x41c13745, 0x421c6845], 2),
    (3, 17, 2, (0, 0, .70710677, .70710677), [0x40dc214c, 0x41b1d983, 0x420d5f62], 2),
    (3, 255, 2, (.3, .4, .5, .70710677), [0x416a2bfe, 0x41ba75e5, 0x4216a024], 0),
    (3, 0, 0x10, (0, 0, 0, 1), [0x4167a7ca, 0x41cd2c40, 0x4238e065], 2),
    (3, 17, 0x10, (0, 0, 0, 1), [0x40faabd4, 0x41838b22, 0x41fd38b6], 2),
    (3, 255, 0x10, (0, 0, 0, 1), [0x419c9e4e, 0x41cee44f, 0x42252fc8], 0),
    (3, 0, 0x20, (0, 0, 0, 1), [0x419154fd, 0x41fa4204, 0x422a1b84], 2),
    (3, 17, 0x22, (0, 0, .70710677, .70710677), [0x413b8fc4, 0x41d3250c, 0x41dfe7d1], 2),
    (3, 255, 0x22, (.3, .4, .5, .70710677), [0x41461abb, 0x41fc1806, 0x422d9f29], 0),
]
for count, seed, flags, rotation, expected, chosen in offset_cases:
    reset()
    spawn(count, seed, flags, rotation)
    assert t.rbits(actions, 3) == expected
    assert t.r32(actions + 12) == aliases[chosen]
    assert counters() == [0, 1, 1]
    t.call(0x004106d0, [system])
    assert counters() == [1, 1, 1]
    print('actual paired sound count/seed/flags', count, seed, hex(flags),
          'origin bits', [hex(v) for v in expected], 'alias', chosen, 'PASS')
