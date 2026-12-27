"""Unchanged client flash/cooldown/brass emission producers.

Only definition/override queries and final CG bolt submission are controlled.
Real PlayWeaponFx and AnglesToAxis execute for brass. No image code is patched.
Pose/render/audio acceptance remains separate from these source requests.
"""
import os, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EAX, UC_X86_REG_EIP

t = T6mpImage()
definition, cg, snap, ent = [t.alloc(n) for n in (0xa00, 0x70000, 0x3000, 0x200)]
t.w32(0x113f18c, cg); t.w32(cg + 0x28, snap)
for p, values in [(0x7c, (1, 2, 3)), (0x88, (4, 5, 6)),
                  (0x1e0, (7, 8, 9)), (0x1ec, (10, 11, 12)),
                  (0x1f8, (0, 90, 0)), (0x204, (0, 0, 90))]:
    t.wf(definition + p, *values)
t.w32(definition + 0x74, 444)
for p, value in [(0x1d0, 501), (0x1d4, 502), (0x1d8, 503), (0x1dc, 504)]:
    t.w32(definition + p, value)
events = []
selection = {True: 111, False: 222}
def boundary(uc, address, size, _):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address in (0x56e569, 0x42e818, 0x489863):
        assert t.r32(sp) == 7
        uc.reg_write(UC_X86_REG_EAX, definition)
    elif address in (0x56e57f, 0x56e5d1):
        assert t.r32(sp) == 7
        uc.reg_write(UC_X86_REG_EAX, selection[address == 0x56e57f])
    elif address == 0x489817:
        uc.reg_write(UC_X86_REG_EAX, 256)
    elif address == 0x489879:
        assert t.r32(sp) == 7
        uc.reg_write(UC_X86_REG_EAX, 99) # Source retains original definition.
    elif address in (0x56e63a, 0x42e87f, 0x6b2e75):
        args = [t.r32(sp + i * 4) for i in range(6)]
        events.append((args[:4], t.rf(args[4], 3), t.rf(args[5], 9)))
    else:
        return
    assert t.read(address, 1) == b'\xe8'
    uc.reg_write(UC_X86_REG_EIP, address + 5)
t.uc.hook_add(UC_HOOK_CODE, boundary)
identity = [1, 0, 0, 0, 1, 0, 0, 0, 1]
cases = 0
for view in (False, True):
    events.clear(); t.call(0x56e560, [0, 0x700 if view else 5, 7, view, 101])
    expected_flash = [([0, selection[view], 0x700 if view else 5, 101], [1, 2, 3] if view else [4, 5, 6], identity)]
    assert events == expected_flash, ('flash', view, events, expected_flash)
    cases += 1
    old = selection[view]; selection[view] = 0
    events.clear(); t.call(0x56e560, [0, 5, 7, view, 101]); assert not events
    selection[view] = old; cases += 1
events.clear(); t.call(0x42e810, [0, 0x700, 7, 102])
assert events == [([0, 444, 0x700, 102], [1, 2, 3], identity)], ('cooldown', events); cases += 1
t.w32(definition + 0x74, 0)
events.clear(); t.call(0x42e810, [0, 0x700, 7, 102]); assert not events; cases += 1
for other, client, third, last, world_last, left in [
    (2, 5, 0, False, 504, False), (2, 5, 0, True, 504, False),
    (0, 5, 0, True, 504, False), (2, 6, 0, True, 504, False),
    (2, 5, 1, True, 504, False), (2, 5, 0, True, 0, False),
    (0, 5, 0, False, 504, True)]:
    events.clear(); t.w32(ent, 5); t.write(ent + 0xd8, b'\x01\x00')
    t.w32(snap + 0x28, other); t.w32(snap + 0x1b0, client); t.w32(cg + 0x480a0, third)
    t.w32(definition + 0x1dc, world_last)
    t.call(0x4897f0, [0, ent, 7, 104, left, last])
    view = other & 6 and client == 5 and third != 1
    effect = (503 if view else 504) if last and world_last else (501 if view else 502)
    assert len(events) == 1
    args, offset, axis = events[0]
    assert args == [0, effect, 0x700 if view else 5, 104], ('brass', args, view, effect)
    assert offset == ([7, 8, 9] if view else [10, 11, 12])
    expected = [0, 1, 0, -1, 0, 0, 0, 0, 1] if view else [1, 0, 0, 0, 0, 1, 0, -1, 0]
    assert all(abs(a - b) < 1e-6 for a, b in zip(axis, expected)), (axis, expected)
    cases += 1
for weapon, kind in [(0, 1), (0x100, 1), (7, 0x15)]:
    events.clear(); t.write(ent + 0xd8, bytes((kind, 0)))
    t.call(0x4897f0, [0, ent, weapon, 104, False, True]); assert not events
    cases += 1
print('weapon-fx-emitter original-client PASS', cases)
