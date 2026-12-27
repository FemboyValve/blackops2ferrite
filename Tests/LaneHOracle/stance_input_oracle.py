"""Read-only t6mp force-stance evidence; never launches the game.

CG_EntityEvent's local-player event 8/9/10 blocks call CL_SetStance, which
updates the client's preferred stance unless direct +prone/+movedown is held.
The managed input currently maps togglestance/+stance instead of those keys.
"""
import hashlib
import os
import struct

import pefile
from unicorn import Uc, UC_ARCH_X86, UC_MODE_32
from unicorn.x86_const import UC_X86_REG_ESP

path = os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe')
pe = pefile.PE(path)
base = pe.OPTIONAL_HEADER.ImageBase
assert base == 0x400000

def code(address, size):
    return pe.get_data(address - base, size)

# The event blocks compare the entity client to predictedPlayerState.clientNum,
# then pass stand=0/crouch=1/prone=2 to the same CL_SetStance function.
for event, start, stance in [(8, 0x4ef7e6, 0), (9, 0x4ef80c, 1), (10, 0x4ef832, 2)]:
    block = code(start, 38)
    assert b'\x48\x82\x04\x00' in block
    call = block.index(bytes([0x6a, stance, 0x56, 0xe8])) + 3
    target = start + call + 5 + struct.unpack_from('<i', block, call + 1)[0]
    assert target == 0x60f9b0, (event, hex(target))

uc = Uc(UC_ARCH_X86, UC_MODE_32)
for address, size in [(0x60f000, 4096), (0x1154000, 4096), (0x11c7000, 4096),
                      (0x10000000, 65536), (0x20000000, 0x3000)]:
    uc.mem_map(address, size)
uc.mem_write(0x60f9b0, code(0x60f9b0, 59))
uc.mem_write(0x11c7d6c, struct.pack('<I', 1))
uc.mem_write(0x11c7d74, struct.pack('<I', 0x20000000))
checks = 0
for prone in [False, True]:
    for movedown in [False, True]:
        for stance in [0, 1, 2]:
            uc.mem_write(0x1154860, bytes([prone]))
            uc.mem_write(0x11546c8, bytes([movedown]))
            uc.mem_write(0x20002bd0, struct.pack('<I', 3))
            stack = 0x10008000
            uc.mem_write(stack, struct.pack('<III', 0x10000000, 0, stance))
            uc.reg_write(UC_X86_REG_ESP, stack)
            uc.emu_start(0x60f9b0, 0x10000000, count=100)
            result = struct.unpack('<I', uc.mem_read(0x20002bd0, 4))[0]
            assert result == (3 if prone or movedown else stance)
            checks += 1
print(f't6mp force-stance: PASS (3 local event call targets, {checks} CL_SetStance cases)')
with open(path, 'rb') as source:
    print('t6mp SHA256:', hashlib.file_digest(source, 'sha256').hexdigest())
