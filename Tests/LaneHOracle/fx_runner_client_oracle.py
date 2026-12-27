"""Native t6mp FX_SpawnRunner inputs and final deferred-command outputs.

Actual 00816870 and all its math helpers execute unchanged. Only the final
0055eba0 deferred queue insertion is intercepted. This does not prove renderer
integration or actual animated DObj attachment acceptance.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
system, effect, definition, frame = t.alloc(0x300), t.alloc(0xc0), t.alloc(292), t.alloc(28)
t.wf(frame, 0, 0, 0, 1, 10, 20, 30)
t.write(definition + 0xb9, b'\x01')
t.w32(definition + 0xc4, 0x12345678)
t.w32(effect + 0xb0, 17)
commands = []

def capture(uc, address, size, data):
    if address != 0x55eba0:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    cmd = t.r32(sp + 8)
    commands.append((t.rbits(cmd, 4), t.rf(cmd + 16, 3), t.rbits(cmd + 32, 6)))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)

hook = t.uc.hook_add(UC_HOOK_CODE, capture)
for bolt, expected in [(0x200, [2047, 511, 1023]), (0x7fc05c00, [2047, 511, 23]),
                       (0x01c05c00, [23, 7, 1023])]:
    commands.clear(); t.w32(effect + 0xb4, bolt); t.w32(definition, 0)
    t.call(0x816870, [system, effect, frame, 1000], regs={'ecx': definition, 'eax': 0})
    assert len(commands) == 1
    quat, origin, fields = commands[0]
    assert fields == [0x12345678, 1000, 17, *expected], fields
    print('actual00816870 bolt', hex(bolt), fields, 'PASS')

for rotation, expected in [
    ((0, 0, 0, 1), [0x3dc23b4c, 0, 0, 0x3f7ed89b]),
    ((0, 0, .70710677, .70710677), [0x3d8957ae, 0x3d8957ad, 0x3f343412, 0x3f343414]),
    ((.3, .4, .5, .70710677), [0x3ebb3e48, 0x3ee427e5, 0x3eeb6c45, 0x3f2ceb73]),
]:
    commands.clear(); t.w32(definition, 8); t.w32(effect + 0xb4, 0x200)
    t.wf(frame, *rotation, 10, 20, 30)
    t.call(0x816870, [system, effect, frame, 1000], regs={'ecx': definition, 'eax': 0})
    assert len(commands) == 1 and commands[0][0] == expected, commands
    print('actual00816870 random rotation', rotation, [hex(x) for x in commands[0][0]], 'PASS')
t.uc.hook_del(hook)

# Flag8 clear still performs the native axis/quaternion round trip.
commands.clear(); t.w32(definition, 0); t.w32(effect + 0xb4, 0x200)
t.wf(frame, .3, .4, .5, .70710677, 10, 20, 30)
hook = t.uc.hook_add(UC_HOOK_CODE, capture)
t.call(0x816870, [system, effect, frame, 1000], regs={'ecx': definition, 'eax': 0})
assert commands[0][0] == [0x3e99999a, 0x3ecccccd, 0x3effffff, 0x3f3504f3], commands
print('actual00816870 nonrandom axis round trip', [hex(x) for x in commands[0][0]], 'PASS')
t.uc.hook_del(hook)
