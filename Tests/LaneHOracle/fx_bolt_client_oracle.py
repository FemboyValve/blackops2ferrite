"""Unchanged t6mp FX_UpdateEffectBolt00818c00 and CanKillImmediate00818b10.

Only external pose/temporal inputs and allocator Stop/Kill calls are intercepted
at caller instructions; the actual lifecycle body and orientation math execute.
No retail image bytes are replaced. This does not authenticate those external
boundaries or renderer/session integration.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESI, UC_X86_REG_EDI

t = T6mpImage()
system, effect, remote, definition = [t.alloc(0x400) for _ in range(4)]
elements = t.alloc(3 * 0x124)
t.w32(definition + 0x1c, elements)

def configure(loops, shots, emissions, types, flags=0):
    t.write(definition + 4, struct.pack('<H', flags))
    t.write(definition + 8, struct.pack('<hhh', loops, shots, emissions))
    t.write(elements, bytes(3 * 0x124))
    for index, kind in enumerate(types):
        t.write(elements + index * 0x124 + 0xb8, bytes([kind]))

for loops, shots, emissions, types, expected in [
    (0, 0, 0, [], True), (1, 1, 0, [0, 1], True),
    (1, 1, 0, [0, 5], False), (0, 1, 1, [0, 0], False),
    (0, 1, 0, [0, 5], True),  # trailing emission storage is outside the scanned range
]:
    configure(loops, shots, emissions, types)
    actual = t.call(0x818b10, regs={'edx': definition}) & 0xff
    assert bool(actual) == expected
    print('actual00818b10', loops, shots, emissions, types, bool(actual), 'PASS')

# Client inlines FX_NeedsBoltUpdate in SpawnBoltedEffectBoltRelative.
# Execute exactly the unchanged scan and bone substitution, not a reconstructed
# helper or patched entry point. The surrounding spawn/allocation is untested.
for flags, kind, expected_bone in [(0, 0, 0x1ff), (0x40, 0, 0x1ff),
        (0x80, 0, 12), (0xc0, 0, 0x1ff), (0x180, 0, 0x1ff), (0, 5, 12)]:
    configure(0, 1, 0, [kind])
    t.w32(elements, flags)
    t.uc.reg_write(UC_X86_REG_ESI, definition)
    t.uc.reg_write(UC_X86_REG_EDI, 12)
    t.uc.emu_start(0x44150f, 0x44154a, count=1000)
    assert t.uc.reg_read(UC_X86_REG_EIP) == 0x44154a
    assert t.uc.reg_read(UC_X86_REG_EDI) == expected_bone
    print('actual0044150f inline NeedsBoltUpdate', flags, kind, expected_bone, 'PASS')

state = {}
def boundary(uc, address, size, _):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x818d0d:
        assert t.r32(sp + 8) == (state['flags'] & 0x800)
        temporal = 0 if state['flags'] & 0x800 else state['temporal']
        uc.reg_write(UC_X86_REG_EAX, temporal)
        uc.reg_write(UC_X86_REG_EIP, 0x818d12)
    elif address == 0x818d3e:
        state['pose_calls'] += 1
        assert t.r32(sp + 4) == 17
        assert t.r32(sp + 8) == state['bone']
        output = t.r32(sp + 12)
        t.wf(output, 10, 20, 30, 0, 1, 0, -1, 0, 0, 0, 0, 1)
        uc.reg_write(UC_X86_REG_EAX, int(state['available']))
        uc.reg_write(UC_X86_REG_EIP, 0x818d43)
    elif address in (0x818dad, 0x818dbd):
        state['calls'].append('kill' if address == 0x818dad else 'stop')
        uc.reg_write(UC_X86_REG_EIP, address + 5)

hook = t.uc.hook_add(UC_HOOK_CODE, boundary)
cases = [
    (0, 0, True, 0, 0, 12, []),
    (0, 0, False, 0, 0, 12, ['kill']),
    (0, 0, False, 0, 1, 12, ['stop']),
    (0, 0, False, 5, 0, 12, ['stop']),
    (0, 1, True, 0, 0, 12, ['kill']),
    (0, 1, True, 5, 0, 12, ['stop']),
    (0x800, 1, True, 0, 0, 12, []),
    (0, 0, True, 0, 0, 0x1ff, []),
]
for flags, temporal, available, kind, emissions, bone, expected in cases:
    configure(0, 1, emissions, [kind], flags)
    t.write(effect, bytes(0x200)); t.write(remote, bytes(0x200))
    t.write(effect + 0xf6, b'\xff\xff')  # no ground entity
    t.wf(effect, 1, 2, 3, 1, 0, 0, 0, 1, 0, 0, 0, 1)
    packed = 0x100 | (17 << 10) | (bone << 22) | 0x80000000
    t.w32(effect + 0xb4, packed)
    state.update(flags=flags, temporal=temporal, available=available, bone=bone, calls=[], pose_calls=0)
    result = t.call(0x818c00, [system, remote, definition], regs={'eax': effect})
    assert state['calls'] == expected
    assert result == int(bool(expected))
    if expected:
        assert t.r32(effect + 0xb4) == ((packed & 0xfffffcff) | 0x7fdffc00)
        assert t.r32(remote + 0x100) == 1
    else:
        assert t.rf(effect + 0x5c, 3) == [8, 21, 33]
        assert t.r32(effect + 0xb4) == packed
    if temporal and not flags & 0x800:
        assert state['pose_calls'] == 0
    print('actual00818c00', flags, temporal, available, kind, emissions, bone, state['calls'], 'PASS')
t.uc.hook_del(hook)
print('FX bolt lifecycle native fixtures: 19 PASS')
