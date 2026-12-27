"""Execute unchanged t6mp00837090 heat-seeking dispatch and its real helpers.

Only weapon-definition lookup is supplied. Target transform, normalization,
DiffTrack and x87 stores execute original authenticated client instructions.
This research oracle does not build C# or modify the installed executable.
"""
import hashlib, struct, sys
import pefile
from unicorn import Uc, UC_ARCH_X86, UC_MODE_32, UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_ESP, UC_X86_REG_EIP

path = sys.argv[1] if len(sys.argv) > 1 else 'E:/GudStuff/t6mp.exe'
with open(path, 'rb') as binary:
    assert hashlib.sha256(binary.read()).hexdigest() == '7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752'
p = pefile.PE(path)
base = p.OPTIONAL_HEADER.ImageBase
cases = [((1000, 200, 100), (900, 0, 0)),
         ((-1000, -200, -100), (900, 0, 0)),
         ((0, 0, 0), (900, -200, 100)),
         ((0, 0, 100), (0, 0, 899.9995)),
         ((1000, 200, 100), (0, 0, 0))]
expected = [(1147029996, 1118808442, 1110419834),
            (1093502144, 3266292090, 3257903482),
            (1138819072, 3267887104, 1112014848),
            (0, 0, 1147207680),
            (1138463706, 1118808442, 1110419834)]
for index, (point, velocity) in enumerate(cases):
    u = Uc(UC_ARCH_X86, UC_MODE_32)
    u.mem_map(base, (p.OPTIONAL_HEADER.SizeOfImage + 4095) & ~4095)
    u.mem_write(base, p.get_memory_mapped_image())
    u.mem_map(0x10000000, 0x20000)
    u.mem_map(0x18000000, 0x100000)
    ent, definition, stop, stack = 0x10000000, 0x10001000, 0x180ff000, 0x18080000
    u.mem_write(definition + 0x770, struct.pack('<i', 8))
    u.mem_write(definition + 0x6c4, struct.pack('<i', 900))
    u.mem_write(definition + 0x6e0, struct.pack('<f', 0))
    u.mem_write(ent + 0x28c, struct.pack('<H', 1))
    u.mem_write(ent + 0x24, struct.pack('<fff', *velocity))
    target = 0x21ef7c0
    u.mem_write(target + 0x134, struct.pack('<fff', *point))
    u.mem_write(target + 0x140, bytes(12))
    u.mem_write(ent + 0x268, bytes(12))
    u.mem_write(0x2367318, struct.pack('<i', 1000))
    u.mem_write(stack, struct.pack('<I', stop))
    u.reg_write(UC_X86_REG_ESP, stack)
    u.reg_write(UC_X86_REG_EAX, ent)
    def hook(uc, address, size, data):
        if address == 0x5846f0:
            uc.reg_write(UC_X86_REG_EAX, definition)
            sp = uc.reg_read(UC_X86_REG_ESP)
            ret = struct.unpack('<I', uc.mem_read(sp, 4))[0]
            uc.reg_write(UC_X86_REG_ESP, sp + 4)
            uc.reg_write(UC_X86_REG_EIP, ret)
    u.hook_add(UC_HOOK_CODE, hook)
    u.emu_start(0x837090, stop, count=200000)
    result = bytes(u.mem_read(ent + 0x24, 12))
    assert struct.unpack('<III', result) == expected[index]
    print(point, velocity, struct.unpack('<III', result), struct.unpack('<fff', result))
