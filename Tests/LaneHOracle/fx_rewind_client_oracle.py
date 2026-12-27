"""Original client FX_RewindTo 00414990 admission and restart policy.

System lookup, cooperative iteration, kill/GC and emission calls are controlled
external boundaries. No image instructions are patched. Effect reconstruction,
reference ownership inside those callees and rendering remain untested.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
system, shared, pool, definition = [t.alloc(n) for n in (0x400, 0x900, 0x110 * 7, 0x100)]
t.w32(system + 0x370, shared)
t.w32(system + 0x2a0, pool)
calls = []
bone_valid = True
boundaries = {0x4149a3: 0x63a6f0, 0x4149e6: 0x6b7230,
              0x414a9d: 0x818ab0, 0x414b1c: 0x66f650,
              0x414b49: 0x682de0, 0x414c76: 0x682de0,
              0x414bae: 0x57dcc0, 0x414c50: 0x57dcc0,
              0x414bec: 0x501830, 0x414c2c: 0x501830,
              0x414bfd: 0x479530, 0x414c3d: 0x479530,
              0x414c04: 0x645b00, 0x414c44: 0x645b00}

def observe(uc, address, size, data):
    callee = boundaries.get(address)
    if callee is None:
        return
    raw = t.read(address, 5)
    assert raw[0] == 0xe8
    assert address + 5 + int.from_bytes(raw[1:], 'little', signed=True) == callee
    sp = uc.reg_read(UC_X86_REG_ESP)
    if callee == 0x63a6f0:
        assert t.r32(sp) == 0
        uc.reg_write(UC_X86_REG_EAX, system)
    elif callee == 0x6b7230:
        assert t.r32(sp) == system
        t.w32(shared + 0x830, t.r32(shared + 0x830) + 1)
    elif callee == 0x818ab0:
        uc.reg_write(UC_X86_REG_EAX, int(bone_valid))
    elif callee == 0x66f650:
        assert t.r32(sp) == system
        calls.append(('kill', t.r32(sp + 4)))
    elif callee == 0x501830:
        assert t.r32(sp) == system
        calls.append(('loop', t.r32(sp + 4), t.r32(sp + 24), t.r32(sp + 28)))
    elif callee == 0x479530:
        calls.append(('oneshot', t.r32(sp + 4), t.r32(sp + 20)))
    elif callee == 0x57dcc0:
        calls.append(('delref', t.r32(sp + 4)))
    uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, observe)
for now, target, lifetime, valid in [(100, 100, 0, True), (100, 120, 0, True),
                                   (100, 50, 0, True), (100, 50, 1000, True),
                                   (100, 50, 0, False)]:
    calls.clear()
    bone_valid = valid
    t.w32(system + 0x2c4, now)
    t.w32(system + 0x2c8, 17)
    t.w32(shared + 0x18, 0)
    t.w32(shared + 0x1c, 7)
    t.w32(shared + 0x830, 0)
    t.w32(definition + 0x14, lifetime)
    for i in range(7):
        effect = pool + i * 0x110
        t.uc.mem_write(effect, bytes(0x110))
        t.uc.mem_write(shared + 0x30 + i * 2, (i * 0x11).to_bytes(2, 'little'))
        t.w32(effect + 0xa0, definition)
        t.w32(effect + 0xb0, i + 1)
        t.w32(effect + 0xd4, i + 1)
        t.w32(effect + 0xbc, 10)
        t.w32(effect + 0xc0, 95)
        t.w32(effect + 0xfc, 1)
    t.w32(pool + 0x110 + 0xbc, 50)       # equal begin is not restarted
    t.w32(pool + 0x220 + 0xb0, 123)      # child is not an independent root
    t.w32(pool + 0x330 + 0x100, 1)       # source restart exclusion bit
    t.w32(pool + 0x440 + 0xfc, 0)        # no active reference
    t.w32(pool + 0x550 + 0xb4, 0x100 | (7 << 10))
    t.w32(pool + 0x660 + 0xfc, 0x4001)   # terminal effect gets no new elems
    t.call(0x414990, [0, target])
    if target >= now:
        assert not calls and t.r32(system + 0x2c8) == 17
    else:
        assert t.r32(system + 0x2c4) == target and t.r32(system + 0x2c8) == 0
        assert [entry[1] for entry in calls if entry[0] == 'kill'] == [pool + i * 0x110 for i in (0, 1, 2, 3, 5, 6)]
        expected = [pool] + ([pool + 0x550] if valid else [])
        assert [entry[1] for entry in calls if entry[0] == 'loop'] == expected
        assert [entry[1] for entry in calls if entry[0] == 'oneshot'] == expected
        assert all(entry[2:] == (10, target) for entry in calls if entry[0] == 'loop')
        assert t.r32(pool + 0xc0) == 10
        assert t.r32(pool + 0x660 + 0xc0) == 10
        assert ('delref', pool + 0x660) in calls
        assert bool(t.r32(pool + 0xfc) & 0x10000) == bool(lifetime)
        assert t.r32(shared + 0x830) == 0
print('unchanged FX rewind caller: no-op, seven admission states, bolt validity, terminal and looping restart PASS; controlled callees untested')
