"""Actual retail client 007d22a0 deltaTime-driven killcam lifecycle.

The original caller executes unchanged. External FX/cache reset calls are
observed at their CALL instructions; no code bytes are patched. This deliberately
uses KC_NO_ENTITY and zero world entities: specialized camera trajectories and
world entity reset semantics are not claimed by this boundary fixture.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_EAX

t = T6mpImage()
cg = t.alloc(0x70000)
snap = t.alloc(0x3000)
t.w32(0x113f18c, cg)
t.w32(cg + 0x28, snap)
t.w32(snap + 0xc00, 1023)
t.w32(snap + 0xc04, 7)
t.w32(snap + 0x6c, 0x12345678)
t.w32(0x114a300, 0)
t.w32(0x114a304, 0)
calls = []
boundaries = {
    0x7d237e: 0x684370,
    0x7d2384: 0x4b88c0,
    0x7d238a: 0x590e60,
    0x7d2390: 0x4788a0,
    0x7d23fb: 0x4b88c0,
    0x7d2401: 0x590e60,
    0x7d2407: 0x4788a0,
}
def hook(uc, address, size, user):
    if address in boundaries:
        raw = t.read(address, 5)
        assert raw[0] == 0xe8
        target = (address + 5 + int.from_bytes(raw[1:], 'little', signed=True)) & 0xffffffff
        assert target == boundaries[address]
        calls.append(target)
        uc.reg_write(UC_X86_REG_EAX, 0)
        uc.reg_write(UC_X86_REG_EIP, address + 5)
t.uc.hook_add(UC_HOOK_CODE, hook)

def transition(delta):
    calls.clear()
    t.w32(snap + 0xbfc, delta)
    t.call(0x7d22a0, [0])
    return t.r32(cg + 0x69928), t.r32(cg + 0x6992c), list(calls)

assert transition(0) == (0, 0, [])
assert transition(1500) == (1, 0, [0x684370, 0x4b88c0, 0x590e60, 0x4788a0])
assert t.r32(snap + 0x594) == 88
assert t.r32(cg + 0x69938) == 1023
assert t.r32(cg + 0x69940) == 1023
assert t.r32(cg + 0x69960) == 7
assert t.r32(cg + 0x69790) == 0x12345678
assert transition(1450) == (1, 1, [])
assert transition(0) == (0, 1, [0x4b88c0, 0x590e60, 0x4788a0])
assert transition(0) == (0, 0, [])
assert transition(1000) == (1, 0, [0x684370, 0x4b88c0, 0x590e60, 0x4788a0])
print('unchanged killcam transition: deltaTime entry/continuation/exit/reentry + reset CALL order PASS; specialized entity cameras untested')
