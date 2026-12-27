"""Unchanged t6mp Bot_UpdateSteeringInput 0081ea30 boundary fixtures.

Source counterpart: Bot_UpdateSteeringInput00572ba0, source_part14.cpp.
Native eax=bot_steering_t, edi=angles pair, stack=ADS fraction. Real native
Dvar_GetFloat005be6f0 and CRT floor run against controlled input globals.
At the real call instruction0081ecc9 ONLY, capture outgoing arguments and
skip its external Bot_ApplyTurnRates0081e730 call. No image bytes are patched.
This proves the input-axis math/signs through that boundary, not ApplyTurnRates,
navigation, the final command/delta-angle conversion, or natural bot combat.
"""
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP

bits = lambda value: struct.unpack('<I', struct.pack('<f', value))[0]
t = T6mpImage()
for pointer, value in [(0x1065de8, 90), (0x1065894, 55),
                       (0x1065864, 260), (0x1065e08, 90)]:
    t.w32(pointer, t.fake_dvar(2, value))
steer = t.alloc(32)
angles = t.alloc(8)
captured = []


def capture_apply_boundary(uc, address, size, user):
    if address != 0x81ecc9:
        return
    assert t.read(address, 5) == b'\xe8\x62\xfa\xff\xff'
    stack = uc.reg_read(UC_X86_REG_ESP)
    assert t.r32(stack + 20) == angles
    assert t.r32(stack + 24) == angles + 4
    captured.append(t.rbits(stack + 12, 2))
    # No CALL has happened yet, so there is no return address to pop. Resume
    # at the actual post-call instruction, which cleans the existing arguments.
    uc.reg_write(UC_X86_REG_EIP, 0x81ecce)


t.uc.hook_add(UC_HOOK_CODE, capture_apply_boundary)
CASES = [
    # average pitch/yaw, current pitch/yaw, ADS, outgoing pitch/yaw axis bits
    (0, 0, -85, 0, 0, [1065353216, 0]),
    (-85, 0, 0, 0, 0, [3212836864, 0]),
    (0, 0, 0, 0, 0, [0, 0]),
    (10, 45, 0, 0, 1, [1063828014, 1065353216]),
    (0, -179, 0, 179, 0, [0, 1023151931]),
]
for average_pitch, average_yaw, pitch, yaw, ads, expected in CASES:
    t.wf(steer + 8, average_pitch, average_yaw)
    t.wf(angles, pitch, yaw)
    before = len(captured)
    t.call(0x81ea30, [bits(ads)], regs={'eax': steer, 'edi': angles})
    assert len(captured) == before + 1
    assert captured[-1] == expected, (average_pitch, average_yaw, pitch, yaw, ads, captured[-1])
    assert t.rf(angles, 2) == [pitch, yaw], 'the intercepted external turn-rate call must not modify angles'
print('unchanged client bot steering input: 5 boundary fixtures PASS; ApplyTurnRates/navigation/combat untested')
