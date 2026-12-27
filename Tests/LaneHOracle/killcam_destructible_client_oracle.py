"""Unchanged client CG_RestartDestructibles 00590e60.

Executes the original loop and replay-time admission. Its actual destructible
rewind callee (005d0920) is an observed boundary, not a destructible simulation.
No image instructions are patched. Authority: shared Misc/destructible.cpp,
CG_RestartDestructibles (reading edition server address 0072c310).
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
cg, snap, objects = t.alloc(0x70000), t.alloc(0x3000), t.alloc(0x70 * 3)
t.w32(0x113f18c, cg)
t.w32(cg + 0x28, snap)
t.w32(cg + 0x4808c, 5000)
t.w32(0x2bbb620, objects)
t.w32(0x2bbb624, 3)
calls = []

def hook(uc, address, size, user):
    if address != 0x590ebc:
        return
    raw = t.read(address, 5)
    assert raw[0] == 0xe8
    assert address + 5 + int.from_bytes(raw[1:], 'little', signed=True) == 0x5d0920
    stack = uc.reg_read(UC_X86_REG_ESP)
    calls.append(tuple(t.r32(stack + i * 4) for i in range(3)))
    uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, hook)
for delay, expected in [(1500, 3500), (0, 5000), (-1, None)]:
    calls.clear()
    t.w32(snap + 0xbfc, delay)
    t.call(0x590e60, [0])
    assert calls == ([] if expected is None else [(0, objects + i * 0x70, expected) for i in range(3)])
calls.clear()
t.w32(cg + 0x28, 0)
t.call(0x590e60, [0])
assert not calls
t.w32(cg + 0x28, snap)
t.w32(0x2bbb624, 0)
t.call(0x590e60, [0])
assert not calls
print('unchanged CG_RestartDestructibles: three objects, replay/live/negative delay, null snapshot and empty pool PASS; rewind callee remains untested')
