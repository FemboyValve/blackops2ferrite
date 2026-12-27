"""Unmodified PC 005d5d40 icon selector and real session/mute-list callees.

Only the material registrar is an observed external boundary. No original
instructions are patched; voice transport is not simulated or accepted here.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
session = 0x2f5d830
user = session + 0x60 + 4 * 0x48
node = t.alloc(16)
xuid = 0x11223344
materials = []

def hook(uc, address, size, data):
    if address not in (0x5d5d7b, 0x5d5d8b, 0x5d5dad, 0x5d5dd6):
        return
    raw = t.read(address, 5)
    assert raw[0] == 0xe8
    assert address + 5 + int.from_bytes(raw[1:], 'little', signed=True) == 0x734000
    stack = uc.reg_read(UC_X86_REG_ESP)
    name = t.read(t.r32(stack), 64).split(b'\0')[0]
    materials.append(name)
    uc.reg_write(UC_X86_REG_EAX, 0x456789)
    uc.reg_write(UC_X86_REG_EIP, address + 5)

t.uc.hook_add(UC_HOOK_CODE, hook)
t.w32(0x304f7f0, 0)
t.w32(0x12a6edc, 0)
t.w32(0x12a6ed8, 0)
t.uc.mem_write(user, bytes(0x48))
assert t.call(0x5d5d40, [0, 4]) == 0 and not materials
t.uc.mem_write(user, b'\1')
t.w32(user + 8, xuid)
t.w32(0x304f7f0, 1)
t.w32(0x304f7f8, xuid)
t.w32(0x304f7fc, 0)
assert t.call(0x5d5d40, [0, 4]) == 0x456789
assert materials.pop() == b'voice_off'
t.w32(0x304f7f0, 0)
t.w32(node, xuid)
t.w32(node + 4, 0)
t.uc.mem_write(node + 8, b'\1')
t.w32(node + 12, 0)
t.w32(0x12a6edc, node)
t.w32(0x12a6ed8, 1)
assert t.call(0x5d5d40, [0, 4]) == 0x456789
assert materials.pop() == b'voice_off'
t.uc.mem_write(user, b'\0')
assert t.call(0x5d5d40, [0, 4]) == 0 and not materials
print('unchanged PC voice icon: unregistered, blocked, party-muted, stale slot PASS; material registration boundary observed')
