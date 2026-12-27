"""Unchanged client spawn + radius initializer + sentient contents policy.

Only the external world-link boundary is intercepted. Its entity and complete
pre-link byte image are checked; no spawn or initialization logic is replaced.
"""
import os
import struct
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP

t = T6mpImage()
entity = t.alloc(0x31c)
linked = []

def link(uc, address, size, data):
    if address != 0x4090a0:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    linked.append(t.r32(sp + 4))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

t.uc.hook_add(UC_HOOK_CODE, link)
# Expected contents independently captured from the literal source flag policy.
cases = [(0,0x40200000),(8,0x00200000),(1,0x40240000),
         (2,0x40280000),(4,0x40300000),(16,0x40200008),
         (31,0x003c0008),(-1,0x003c0008)]
for flags, contents in cases:
    before = bytearray([0xa5] * 0x31c)
    struct.pack_into('<i', before, 0x184, flags)
    t.write(entity, before)
    expected = bytearray(before)
    struct.pack_into('<6f', expected, 0x100, -128, -128, 0, 128, 128, 96)
    struct.pack_into('<I', expected, 0x118, contents)
    struct.pack_into('<I', expected, 0x238, 1023)
    struct.pack_into('<I', expected, 0xa0, 0)
    struct.pack_into('<H', expected, 0xde, 1023)
    for offset, value in [(0xfa,0x21),(0x172,22),(0x23c,63),(0xf6,255)]:
        expected[offset] = value
    t.call(0x6bd3b0, [entity, 0])
    assert linked[-1] == entity
    assert t.read(entity,0x31c) == bytes(expected), flags
# Verify handler 22's actual touch column and unchanged use body.
assert t.r32(0xd4d300 + 22*0x30 + 12) == 0
assert t.r32(0xd4d300 + 22*0x30 + 16) == 0x909e90
assert t.read(0x909e90,1) == b'\xc3'
print('unchanged client: eight full spawn/initializer images and handler22 touch/use PASS')
