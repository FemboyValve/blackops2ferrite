"""Unchanged client004fade0/006cb340 arithmetic; only native force and CRT rand boundaries hooked."""
import hashlib
import json
import os
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_ECX, UC_X86_REG_EIP, UC_X86_REG_ESP
from t6mp_image import T6mpImage, T6MP


def run():
    rows = []
    for mod in (0, 1, 4, 6, 15, 17, 18):
        for center, point, direction in (((0, 0, 0), (0, 0, 0), (0, 0, 0)),
                                          ((11, -13, 17), (19, 23, -29), (3, 4, -2)),
                                          ((-31, 37, 41), (-43, -47, 53), (-5, 0, 12))):
            image = T6mpImage()
            body, handle, preset = image.alloc(0x200), image.alloc(4), image.alloc(0x80)
            hit, vector = image.alloc(12), image.alloc(12)
            image.w32(handle, body)
            image.wf(body + 0x60, *center)
            image.wf(body + 0xe0, 2, -3, 7)
            image.wf(preset + 0x14, 1.25, 2.5)
            image.wf(hit, *point)
            image.wf(vector, *direction)
            image.w32(0x182db18, image.fake_dvar(2, 7.5))
            image.w32(0x182d870, image.fake_dvar(2, 13.25))
            force_call = []
            random_values = [0, 16384, 32767]
            consumed = []

            def boundary(uc, address, size, user):
                stack = uc.reg_read(UC_X86_REG_ESP)
                if address == 0xa0a9b0:
                    assert uc.reg_read(UC_X86_REG_ECX) == body
                    force_call.append((image.rf(image.r32(stack + 4), 3),
                                       image.rf(image.r32(stack + 8), 3)))
                    assert image.rf(stack + 12)[0] == 1
                    uc.reg_write(UC_X86_REG_EIP, image.r32(stack))
                    uc.reg_write(UC_X86_REG_ESP, stack + 16)  # thiscall three arguments
                elif address == 0xa75028:
                    value = random_values[len(consumed)]
                    consumed.append(value)
                    uc.reg_write(UC_X86_REG_EAX, value)
                    uc.reg_write(UC_X86_REG_EIP, image.r32(stack))
                    uc.reg_write(UC_X86_REG_ESP, stack + 4)

            image.uc.hook_add(UC_HOOK_CODE, boundary)
            image.call(0x4fade0, (handle, hit, vector, mod, preset))
            assert len(force_call) <= 1
            force, applied_point = force_call[0] if force_call else (image.rf(body + 0xd0, 3), [0, 0, 0])
            rows.append(dict(mod=mod, center=center, point=point, direction=direction,
                             force=force, worldPoint=applied_point,
                             angularVelocity=image.rf(body + 0xe0, 3), randoms=consumed))
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_dynent_force.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       originalFunctions=['004fade0', '006cb340'],
                       hooks=['a0a9b0 native add_force boundary', 'a75028 deterministic CRT rand values'],
                       patches=[], cases=rows), out, indent=2)
    print('%d unchanged client force transactions' % len(rows))


if __name__ == '__main__':
    run()
