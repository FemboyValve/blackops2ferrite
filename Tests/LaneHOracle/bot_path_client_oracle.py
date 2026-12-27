"""Unchanged client Path_TrimCompletedPath00900fb0 (source0079e270).

The actual function has no calls and no interception. Inputs use source reverse
path order and authored elevated nav points. Fixtures prove projected ground
progression, retained partial-segment state, flying projection and negotiation
boundary. They do not prove prediction traces, graph search or live combat.
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
path = t.alloc(0x414)
origin = t.alloc(12)


def setup(x, z, flying=False, negotiation=0):
    t.write(path, bytes(0x414))
    for index, px in enumerate([300, 200, 100, 0]):
        point = path + index * 28
        t.wf(point, px, 0, 34)
        t.wf(point + 12, 1, 0, 100)
        t.w32(point + 24, index)
    t.write(path + 0x380, struct.pack('<hhhh', 4, 4, 0, negotiation))
    t.wf(path + 0x3a8, 1, 0, 1)
    t.wf(path + 0x3e0, 100)
    t.wf(path + 0x3e4, 0, 0, 34)
    t.w32(path + 0x3d0, 0x10000 if flying else 0)
    t.wf(origin, x, 0, z)


CASES = [
    ((10, 0, False, 0), (4, [1092616287, 0, 1107820544], 1119092724)),
    ((110, 0, False, 0), (3, [1121714188, 0, 1107820544], 1119092724)),
    ((110, 0, True, 0), (4, [1117257731, 0, 1107820544], 1103101940)),
    ((110, 34, True, 0), (3, [1121714188, 0, 1107820544], 1119092724)),
    ((210, 0, False, 2), (4, [0, 0, 1107820544], 1120403456)),
]
for case, expected in CASES:
    setup(*case)
    t.call(0x900fb0, regs={'ecx': path, 'edi': origin})
    result = (struct.unpack('<h', t.read(path + 0x380, 2))[0],
              t.rbits(path + 0x3e4, 3), t.r32(path + 0x3e0))
    assert result == expected, (case, result, expected)

# Actual client Path_CalcLookahead00902330: capture its outgoing position at
# the real Path_UpdateLookaheadAmount00901cb0 boundary, skipping that external
# callback only. No collision/retained-position behavior is claimed by this case.
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

setup(10, 0)
t.w32(0x2349844, t.fake_dvar(6, 0))
for index, xyz in enumerate([(200, 200, 34), (200, 0, 34), (100, 0, 34), (0, 0, 34)]):
    t.wf(path + index * 28, *xyz)
for index, metadata in enumerate([(0, 1, 200), (1, 0, 100), (1, 0, 100)]):
    t.wf(path + index * 28 + 12, *metadata)
t.wf(path + 0x3c4, 32768)
t.wf(origin, 10, 20, 0)
captured = []


def capture_amount_boundary(uc, address, size, user):
    if address not in (0x9025d9, 0x90260a):
        return
    assert t.read(address, 1) == b'\xe8'
    assert address + 5 + struct.unpack('<i', t.read(address + 1, 4))[0] == 0x901cb0
    stack = uc.reg_read(UC_X86_REG_ESP)
    captured.append((t.rbits(uc.reg_read(UC_X86_REG_EAX), 3), t.r32(stack + 12), t.r32(stack + 8)))
    # External callee is ret0x18. Skip it with the same argument cleanup.
    uc.reg_write(UC_X86_REG_ESP, stack + 24)
    uc.reg_write(UC_X86_REG_EIP, address + 5)


t.uc.hook_add(UC_HOOK_CODE, capture_amount_boundary)
t.call(0x902330, [origin, 0, 0], regs={'esi': path})
assert captured == [([1128792064, 1125607704, 1107820544], 0, 1111645087)], captured
print('unchanged client path: 5 full trim fixtures + 1 area-lookahead boundary fixture PASS; collision/graph/combat untested')
