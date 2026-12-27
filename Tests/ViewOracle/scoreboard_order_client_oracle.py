"""Execute unchanged retail score-copy and order-pointer instructions.

The snapshot store and consumer-base blocks are bounded instruction slices,
not whole CG_SetNextSnap/CG_UpdateMatchScoreboard emulation. The score-copy
routine and its Dvar_GetInt callee execute completely without hooks.
"""
import hashlib
import json
import os
import sys

sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP, STACK
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EDX, UC_X86_REG_ESI, UC_X86_REG_ESP


def run():
    t = T6mpImage()
    cg, state, info = t.alloc(0x74000), t.alloc(0x120), t.alloc(0x808)
    t.w32(0x113f18c, cg)
    dvar = t.alloc(0x60)
    t.w32(dvar + 0x10, 6)
    t.w32(dvar + 0x18, 100)
    t.w32(0x2a1ac20, dvar)
    t.w32(info + 0xd4, 1)  # Existing status image avoids an unrelated identity lookup.
    records = []
    for killcam in (False, True):
        for place in (0, 1, 2, 17, 18):
            t.w32(cg + 0x69928, int(killcam))
            t.w32(state + 0xcc, 3)
            t.w32(state + 0xd4, place)
            t.w32(info + 8, 7)
            t.w32(info + 0x90, 18)
            t.w32(info + 0x88, 777)
            t.call(0x7d27e0, regs={'eax': state, 'esi': info})
            hydrated = 18 if killcam else place
            assert t.r32(info + 0x90) == hydrated
            assert t.r32(info + 0x88) == (777 if killcam else 300)
            t.write(cg + 0x688f8, b'\x12\0\0\0' * 19)
            sp = STACK - 0x100
            t.w32(sp + 0x14, cg)
            t.uc.reg_write(UC_X86_REG_ESP, sp)
            t.uc.reg_write(UC_X86_REG_ESI, info)
            t.uc.emu_start(0x649d2a, 0x649d3e, count=4)
            assert t.r32(cg + 0x688f8 + hydrated * 4) == 7
            t.uc.reg_write(UC_X86_REG_ESI, cg)
            t.uc.emu_start(0x42a71e, 0x42a724, count=1)
            cursor = t.uc.reg_read(UC_X86_REG_EAX)
            assert cursor == cg + 0x688fc
            observed = t.rbits(cursor, 18)
            expected = [18] * 18
            if hydrated:
                expected[hydrated - 1] = 7
            assert observed == expected
            records.append(dict(killcam=killcam, incoming_place=place,
                                hydrated_place=hydrated, observable_rows=observed))
    with open(T6MP, 'rb') as source:
        digest = hashlib.file_digest(source, 'sha256').hexdigest()
    return dict(binary_sha256=digest, copy_function='007d27e0',
                store_slice=['00649d2a', '00649d3e'],
                consumer_pointer_slice=['0042a71e', '0042a724'], records=records)


if __name__ == '__main__':
    result = run()
    if len(sys.argv) > 1:
        with open(sys.argv[1], 'w', encoding='utf-8') as output:
            json.dump(result, output, indent=2)
            output.write('\n')
    print('retail scoreboard: 10 complete score-copy calls and unchanged order/pointer slices PASS')
